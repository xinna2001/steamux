using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace STS2Mobile.Platform;

/// <summary>Stores mod inputs separately from loader files. Code is read here, never loaded.</summary>
public static class ModPackageImport
{
    public const string FolderName = "mod-inputs";

    /// <summary>The name a mod's pack is stored under once it is prepared for mounting, beside the mod's own files.</summary>
    public const string PreparedPack = "prepared.pck";

    /// <summary>What the player is told before mods with code are added: they run with the app's access, as on a desktop, what each
    /// one's assemblies reach, and which Face ID prompts can only come from a mod.</summary>
    public static string CodeWarning(IReadOnlyList<(string Id, ModCodeReach Reach)> mods) => CodeWarning(mods, "", new Dictionary<string, string[]>());

    /// <summary>The code question, which first names what each update in <paramref name="added"/> has that the installed copy's code
    /// did not, and where it came from.</summary>
    internal static string CodeWarning(IReadOnlyList<(string Id, ModCodeReach Reach)> mods, string source, IReadOnlyDictionary<string, string[]> added)
    {
        bool one = mods.Count == 1;
        var text = new StringBuilder();
        foreach (var (id, _) in mods)
            if (added.TryGetValue(id, out var news) && news.Length > 0)
                text.Append($"The update of {id} from {source} now {Join(news)}, which the installed copy did not. ");
        text.Append($"{Join([.. mods.Select(mod => mod.Id)])} {(one ? "contains" : "contain")} code. A code mod runs inside "
            + "the app with the same access the app has, as code mods do on a desktop.");
        foreach (var (id, reach) in mods)
        {
            string[] reached = [.. ReachText.Where(item => reach.HasFlag(item.Reach)).Select(item => item.Text)];
            foreach (string action in reached)
                text.Append($"\n{(one ? "Its" : id + "'s")} code {action}.");
            if (reach.HasFlag(ModCodeReach.TooLarge)) text.Append($"\nPart of {(one ? "its" : id + "'s")} code is too large to check.");
        }
        if (mods.Any(mod => mod.Reach.HasFlag(ModCodeReach.Network)))
            text.Append("\n\nThe app turns away a mod's connections to sites other than Steam and Mega Crit, but it cannot stop code written to get around that.");
        text.Append("\n\nPlaying with code mods needs your Steam sign-in behind Face ID or the passcode. The app asks for it only when you press Play "
            + "with Steam multiplayer on.\nCancel any Face ID or passcode prompt after the game starts. It can only come from a mod."
            + "\n\nA code mod can change the app's copy of the game and keep running after you turn it off or delete it, even with code mods off. "
            + "Only deleting the app removes it for certain.");
        return text.Append($"\nOnly add {(one ? "it" : "them")} if you trust where {(one ? "it" : "they")} came from.").ToString();
    }

    internal static readonly (ModCodeReach Reach, string Text)[] ReachText = [
        (ModCodeReach.Network, "uses the network"), (ModCodeReach.Listens, "listens for connections"), (ModCodeReach.NativeCode, "calls native code"),
        (ModCodeReach.AppCode, "uses the app's own code"), (ModCodeReach.OtherApps, "opens links in other apps")];

    /// <summary>Checks and stores a mod's zip, which may hold several mods. Mods with code need <paramref name="codeConfirmed"/>, and
    /// ones that replace installed mods need <paramref name="replaceConfirmed"/>; each missing answer returns its question instead.</summary>
    public static ModImportResult Install(string archivePath, string inputsDirectory, bool replaceConfirmed, bool codeConfirmed) =>
        Install(archivePath, inputsDirectory, replaceConfirmed, codeConfirmed, [], RelayPermissions.Device);

    internal static ModImportResult Install(string archivePath, string inputsDirectory, bool replaceConfirmed, bool codeConfirmed,
        IReadOnlyCollection<RelayDecision> relayDecisions, IRelayPermissions permissions, long maxBytes = ModImport.MaxUncompressedBytes,
        ModPackageSource? source = null) => Refusing(() =>
    {
        using var zip = ZipFile.OpenRead(archivePath);
        return Store(ZipSources(archivePath, zip), inputsDirectory, replaceConfirmed, codeConfirmed, relayDecisions, permissions, maxBytes, source ?? ModPackageSource.Zip);
    });

    /// <summary>Checks and stores an unpacked mod folder, such as a Steam Workshop download, with the same rules and questions as
    /// <see cref="Install(string, string, bool, bool)"/>.</summary>
    public static ModImportResult InstallFromDirectory(string directory, string inputsDirectory, bool replaceConfirmed, bool codeConfirmed) =>
        InstallFromDirectory(directory, inputsDirectory, replaceConfirmed, codeConfirmed, [], RelayPermissions.Device);

    internal static ModImportResult InstallFromDirectory(string directory, string inputsDirectory, bool replaceConfirmed, bool codeConfirmed,
        IReadOnlyCollection<RelayDecision> relayDecisions, IRelayPermissions permissions, long maxBytes = ModImport.MaxUncompressedBytes,
        ModPackageSource? source = null) =>
        Refusing(() => Store(DirectorySources(directory), inputsDirectory, replaceConfirmed, codeConfirmed, relayDecisions, permissions, maxBytes,
            source ?? ModPackageSource.Folder));

    internal const string TooLarge = "The mod is larger than 1 GB.";

    private static ModImportResult Refusing(Func<ModImportResult> install)
    {
        try { return install(); }
        catch (Exception error) when (error is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
        {
            return new(ModImportStatus.Refused, [], error.Message);
        }
    }

    private static List<PackageSource> ZipSources(string archivePath, ZipArchive zip)
    {
        if (zip.Entries.Count > ModImport.MaxArchiveEntries) throw new InvalidDataException("The zip has too many files for one mod.");
        var rawSlices = TryReadStandardCentralDirectory(archivePath, zip.Entries.Count);
        var sources = new List<PackageSource>();
        for (int idx = 0; idx < zip.Entries.Count; idx++)
        {
            var entry = zip.Entries[idx];
            string path = entry.FullName.Replace('\\', '/');
            if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000) throw new InvalidDataException("The zip contains a link.");
            if (path.EndsWith('/')) { CheckPath(path[..^1]); continue; }
            CheckPath(path);
            Func<Stream> opener = rawSlices != null && rawSlices[idx] is { } slice
                ? () => OpenRawZipSlice(archivePath, slice.LocalHeaderOffset, slice.CompressedSize, slice.Method)
                : entry.Open;
            sources.Add(new(path, entry.Length, opener, entry.CompressedLength));
        }
        return sources;
    }

    private readonly record struct RawZipEntrySlice(ushort Method, long LocalHeaderOffset, long CompressedSize);

    // Reads raw Stored/Deflate payload slices directly by compressed size so .NET 10.0.16+ ZipArchiveEntry.Open()
    // never truncates or masks forged uncompressed-size headers before ModCode.Scan and CopyBounded inspect all bytes.
    private static RawZipEntrySlice?[]? TryReadStandardCentralDirectory(string archivePath, int expectedEntries)
    {
        using var fs = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        long len = fs.Length;
        if (len < 22) return null;
        int tailLen = (int)Math.Min(len, 65557L);
        byte[] tail = new byte[tailLen];
        fs.Position = len - tailLen;
        if (fs.ReadAtLeast(tail, tailLen, throwOnEndOfStream: false) != tailLen) return null;

        int eocdIdx = -1;
        for (int i = tailLen - 22; i >= 0; i--)
        {
            if (BitConverter.ToUInt32(tail, i) == 0x06054b50u)
            {
                ushort commentLen = BitConverter.ToUInt16(tail, i + 20);
                if (i + 22 + commentLen == tailLen) { eocdIdx = i; break; }
            }
        }
        if (eocdIdx < 0) return null;
        ushort cdCount = BitConverter.ToUInt16(tail, eocdIdx + 10);
        uint cdSize = BitConverter.ToUInt32(tail, eocdIdx + 12);
        uint cdOffset = BitConverter.ToUInt32(tail, eocdIdx + 16);
        if (cdCount == 0xFFFF || cdSize == 0xFFFFFFFFu || cdOffset == 0xFFFFFFFFu || cdCount != expectedEntries)
            return null;
        if ((long)cdOffset + cdSize > len || cdSize > 64 * 1024 * 1024)
            return null;

        byte[] cd = new byte[cdSize];
        fs.Position = cdOffset;
        if (fs.ReadAtLeast(cd, (int)cdSize, throwOnEndOfStream: false) != (int)cdSize) return null;

        var result = new RawZipEntrySlice?[expectedEntries];
        int pos = 0;
        for (int idx = 0; idx < expectedEntries; idx++)
        {
            if (pos + 46 > cd.Length || BitConverter.ToUInt32(cd, pos) != 0x02014b50u) return null;
            ushort flags = BitConverter.ToUInt16(cd, pos + 8);
            ushort method = BitConverter.ToUInt16(cd, pos + 10);
            uint compSize = BitConverter.ToUInt32(cd, pos + 20);
            ushort nameLen = BitConverter.ToUInt16(cd, pos + 28);
            ushort extraLen = BitConverter.ToUInt16(cd, pos + 30);
            ushort commentLen = BitConverter.ToUInt16(cd, pos + 32);
            uint lfhOffset = BitConverter.ToUInt32(cd, pos + 42);
            int nextPos = pos + 46 + nameLen + extraLen + commentLen;
            if (nextPos > cd.Length) return null;
            if ((flags & 0x0001) == 0 && compSize != 0xFFFFFFFFu && lfhOffset != 0xFFFFFFFFu && method is 0 or 8)
                result[idx] = new RawZipEntrySlice(method, lfhOffset, compSize);
            pos = nextPos;
        }
        return result;
    }

    private static Stream OpenRawZipSlice(string archivePath, long localHeaderOffset, long compressedSize, ushort method)
    {
        var fs = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (localHeaderOffset < 0 || localHeaderOffset + 30 > fs.Length)
                throw new InvalidDataException("Corrupt zip local header offset.");
            fs.Position = localHeaderOffset;
            Span<byte> lfh = stackalloc byte[30];
            if (fs.ReadAtLeast(lfh, 30, throwOnEndOfStream: false) != 30 || BitConverter.ToUInt32(lfh) != 0x04034b50u)
                throw new InvalidDataException("Corrupt zip local file header.");
            ushort nameLen = BitConverter.ToUInt16(lfh.Slice(26, 2));
            ushort extraLen = BitConverter.ToUInt16(lfh.Slice(28, 2));
            long dataStart = localHeaderOffset + 30L + nameLen + extraLen;
            if (dataStart < 0 || compressedSize < 0 || dataStart + compressedSize > fs.Length)
                throw new InvalidDataException("Corrupt zip entry data bounds.");
            var slice = new BoundedFileSliceStream(fs, dataStart, compressedSize);
            return method == 8 ? new DeflateStream(slice, CompressionMode.Decompress, leaveOpen: false) : slice;
        }
        catch
        {
            fs.Dispose();
            throw;
        }
    }

    private sealed class BoundedFileSliceStream : Stream
    {
        private readonly FileStream _inner;
        private long _remaining;

        public BoundedFileSliceStream(FileStream inner, long startOffset, long length)
        {
            _inner = inner;
            _inner.Position = startOffset;
            _remaining = length;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_remaining <= 0 || buffer.IsEmpty) return 0;
            int toRead = (int)Math.Min(buffer.Length, _remaining);
            int n = _inner.Read(buffer[..toRead]);
            if (n > 0) _remaining -= n;
            return n;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private static List<PackageSource> DirectorySources(string directory)
    {
        var root = new DirectoryInfo(directory);
        if (!root.Exists) throw new InvalidDataException("The mod folder does not exist.");
        if (IsLink(root)) throw new InvalidDataException("The mod folder is a link.");
        var sources = new List<PackageSource>();
        int count = 0;
        // The link check runs on each entry as it is listed, before the enumeration would recurse into a linked folder.
        foreach (var item in root.EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
        {
            if (++count > ModImport.MaxArchiveEntries) throw new InvalidDataException("The folder has too many files for one mod.");
            string path = Path.GetRelativePath(root.FullName, item.FullName).Replace('\\', '/');
            if (IsLink(item)) throw new InvalidDataException($"The mod folder contains a link ({path}).");
            CheckPath(path);
            if (item is FileInfo file)
                sources.Add(new(path, file.Length, () => new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read)));
        }
        return sources;
    }

    private static bool IsLink(FileSystemInfo item) => item.LinkTarget != null || item.Attributes.HasFlag(FileAttributes.ReparsePoint);

    private static void CheckPath(string path)
    {
        if (path.StartsWith('/') || path.Contains(':') || path.Contains('\0') || path.Split('/').Any(p => p is ".." or "." or ""))
            throw new InvalidDataException($"The mod contains a path outside its own folder ({path}).");
    }

    /// <param name="Decision">The relay answer to record for the mod, or null when nothing new was asked.</param>
    private sealed record Placement(PackageMod Mod, string Target, bool Replacing, bool KeepInstalledRelay, string? Decision)
    {
        public string Incoming { get; } = Path.Combine(Path.GetDirectoryName(Target)!, ".incoming-" + Guid.NewGuid().ToString("N"));
        public string Backup => Path.Combine(Path.GetDirectoryName(Target)!, ".previous-" + Mod.Id);
    }

    /// <summary>Installs every mod of the package or none: each question is asked once for the whole package, and each mod goes
    /// to its own folder. A mod with code is asked about unless it updates an installed mod of <paramref name="origin"/> and has
    /// nothing the installed copy's code did not, and replacing an installed mod is asked about unless it is one of <paramref name="origin"/>'s.</summary>
    private static ModImportResult Store(List<PackageSource> sources, string inputsDirectory, bool replaceConfirmed, bool codeConfirmed,
        IReadOnlyCollection<RelayDecision> relayDecisions, IRelayPermissions permissions, long maxBytes, ModPackageSource origin)
    {
        Recover(inputsDirectory);
        long declared = 0;
        foreach (var source in sources)
        {
            if (source.Length > maxBytes - declared) throw new InvalidDataException(TooLarge);
            declared += source.Length;
        }
        var mods = ModPackageLayout.Split(sources);

        Directory.CreateDirectory(inputsDirectory);
        string[] installed = [.. Directory.EnumerateDirectories(inputsDirectory).Select(folder => Path.GetFileName(folder))];
        // Case aliases must not replace another id on the phone's case-insensitive filesystem.
        if (mods.Any(mod => installed.Any(name => name.Equals(mod.Id, StringComparison.OrdinalIgnoreCase) && name != mod.Id)))
            throw new InvalidDataException("A mod with the same name but different capitalization is already installed.");
        var codes = new Dictionary<string, ModCode>();
        var scannedAssemblies = new Dictionary<string, ModCodeReach>(StringComparer.OrdinalIgnoreCase);
        long scanBudget = maxBytes;
        ModCode Code(PackageMod mod)
        {
            if (!codes.TryGetValue(mod.Id, out var code))
                codes[mod.Id] = code = new(mod.HasDll, false, mod.HasDll
                    ? ModCode.Scan(mod.Files.Where(file => ModCode.IsAssembly(file.Key)).Select(file => file.Value), scannedAssemblies, ref scanBudget) : ModCodeReach.None);
            return code;
        }
        var before = new Dictionary<string, ModCode?>();
        ModCode? Before(string id)
        {
            if (!installed.Contains(id)) return null;
            if (!before.TryGetValue(id, out var code)) before[id] = code = ModCode.Installed(Path.Combine(inputsDirectory, id), id);
            return code;
        }
        bool Unchanged(PackageMod mod) => origin.Updates.Contains(mod.Id) && Before(mod.Id) is { } installedCode && Code(mod).AddedTo(installedCode).Length == 0;
        ModImportResult CodeQuestion(IReadOnlyList<PackageMod> asked) => new(ModImportStatus.NeedsCodeConfirmation, [.. asked.Select(mod => mod.Id)],
            CodeWarning([.. asked.Select(mod => (mod.Id, Code(mod).Reach))], origin.Name,
                asked.ToDictionary(mod => mod.Id, mod => Before(mod.Id) is { } installedCode ? Code(mod).AddedTo(installedCode) : [])));

        if (!codeConfirmed && mods.Where(mod => mod.HasDll && !Unchanged(mod)).ToArray() is { Length: > 0 } code)
            return CodeQuestion(code);
        string[] replaced = [.. mods.Select(mod => mod.Id).Where(id => installed.Contains(id))];
        string[] unasked = [.. replaced.Where(id => !origin.Updates.Contains(id))];
        if (unasked.Length > 0 && !replaceConfirmed)
            return new(ModImportStatus.NeedsReplaceConfirmation, unasked, unasked.Length == 1
                ? $"A mod named {unasked[0]} is already installed. Replace it?" : $"{Join(unasked)} are already installed. Replace them?");

        var placements = new List<Placement>();
        foreach (var mod in mods)
        {
            string id = mod.Id, target = Path.Combine(inputsDirectory, id), relayConfig = id + ".cfg";
            bool replacing = replaced.Contains(id);
            string? host = null;
            if (mod.HasDll && mod.Files.TryGetValue(relayConfig, out var config))
            {
                byte[] bytes = ModPackageLayout.ReadSmall(config) ?? throw new InvalidDataException($"The relay config of {id} is too large.");
                mod.Files[relayConfig] = config with { Open = () => new MemoryStream(bytes) };
                var problems = new List<string>();
                host = RelaySettings.ParseHost(ModPackageLayout.Text(bytes), problems.Add);
                if (problems.Count > 0) throw new InvalidDataException(problems[0]);
            }
            string installedConfig = Path.Combine(target, relayConfig);
            bool keepInstalledRelay = false;
            if (replacing && File.Exists(installedConfig))
            {
                string? installedHost = RelaySettings.ParseHost(File.ReadAllText(installedConfig), _ => { });
                keepInstalledRelay = host == null || host == installedHost;
                if (keepInstalledRelay) host = installedHost;
            }
            string? decision = null;
            if (mod.HasDll && host != null)
            {
                string? previous = permissions.Read(id);
                if (previous != "+" + host && previous != "-" + host)
                {
                    if (relayDecisions.FirstOrDefault(answer => answer.ModId == id && answer.Host == host) is not { } answer)
                        return new(ModImportStatus.NeedsRelayConfirmation, [id],
                            $"Allow {id} to connect to {host} for multiplayer? You can add the mod with its relay turned off.", host);
                    decision = (answer.Allow ? "+" : "-") + host;
                }
            }
            placements.Add(new(mod, target, replacing, keepInstalledRelay, decision));
        }

        try
        {
            long budget = maxBytes;
            int omitted = 0;
            var scripted = new List<PackageMod>();
            foreach (var placement in placements)
            {
                var mod = placement.Mod;
                Directory.CreateDirectory(placement.Incoming);
                foreach (var (relative, source) in mod.Files)
                {
                    string destination = Path.Combine(placement.Incoming, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    using (var input = source.Open())
                    using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write))
                        budget = CopyBounded(input, output, budget);
                    if (placement.Replacing) File.SetLastWriteTimeUtc(destination, DateTime.UtcNow);
                }
                if (placement.Replacing) KeepConfigs(placement.Target, placement.Incoming, placement.KeepInstalledRelay ? null : mod.Id + ".cfg");
                if (mod.HasPack)
                {
                    var prepared = ModPackPreparation.Prepare(Path.Combine(placement.Incoming, mod.Id + ".pck"), Path.Combine(placement.Incoming, PreparedPack));
                    omitted += prepared.Omitted.Count;
                    if (prepared.Scripts.Count > 0 && !codeConfirmed)
                    {
                        codes[mod.Id] = Code(mod) with { Scripts = true };
                        if (!Unchanged(mod)) scripted.Add(mod);
                    }
                    if (!mod.HasDll && prepared.Scripts.Count == 0) KeepManifestAndPacks(placement.Incoming, mod.Id);
                }
            }
            // A pack is read only once staged, so a mod whose pack holds a script is asked about here; one with a DLL was asked first.
            if (scripted.Count > 0)
                return CodeQuestion(scripted);
            Publish(placements);
            foreach (var placement in placements)
                if (placement.Decision != null) permissions.Write(placement.Mod.Id, placement.Decision);
            string[] ids = [.. placements.Select(placement => placement.Mod.Id)];
            return new(ModImportStatus.Installed, ids, (ids.Length == 1
                ? $"{ids[0]} was added. It is prepared when the game next starts." : $"{Join(ids)} were added. They are prepared when the game next starts.")
                + (omitted > 0 ? $" Removed {omitted} known export-only files from {(ids.Length == 1 ? "its prepared pack" : "their prepared packs")}." : ""));
        }
        finally
        {
            foreach (var placement in placements)
                if (Directory.Exists(placement.Incoming)) Directory.Delete(placement.Incoming, recursive: true);
        }
    }

    /// <summary>Moves each staged mod into place, the old folder aside first so a failure can put every mod back as it was.</summary>
    private static void Publish(List<Placement> placements)
    {
        var moved = new List<Placement>();
        try
        {
            foreach (var placement in placements)
            {
                if (placement.Replacing) Directory.Move(placement.Target, placement.Backup);
                moved.Add(placement);
                Directory.Move(placement.Incoming, placement.Target);
            }
        }
        catch
        {
            foreach (var placement in Enumerable.Reverse(moved))
            {
                if (!Directory.Exists(placement.Incoming) && Directory.Exists(placement.Target)) Directory.Delete(placement.Target, recursive: true);
                if (placement.Replacing) Directory.Move(placement.Backup, placement.Target);
            }
            throw;
        }
        foreach (var placement in placements.Where(placement => placement.Replacing)) Directory.Delete(placement.Backup, recursive: true);
    }

    private static string Join(IReadOnlyList<string> items) => items.Count == 1 ? items[0] : string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1];

    // Counts what is actually decompressed: a zip header's size can be forged.
    private static long CopyBounded(Stream input, Stream output, long budget)
    {
        var buffer = new byte[81920];
        int read;
        while ((read = input.Read(buffer)) > 0)
        {
            budget -= read;
            if (budget < 0) throw new InvalidDataException(TooLarge);
            output.Write(buffer, 0, read);
        }
        return budget;
    }

    /// <summary>Carries the installed mod's .cfg files over the incoming ones, since the player may have edited them; the relay
    /// config named by <paramref name="replacedRelayConfig"/> is the incoming one instead.</summary>
    private static void KeepConfigs(string installed, string incoming, string? replacedRelayConfig)
    {
        foreach (string file in Directory.EnumerateFiles(installed, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(installed, file);
            if (!Path.GetExtension(file).Equals(".cfg", StringComparison.OrdinalIgnoreCase)
                || string.Equals(relative, replacedRelayConfig, StringComparison.OrdinalIgnoreCase)) continue;
            string destination = Path.Combine(incoming, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }

    /// <summary>A stored mod has code when it has a DLL or its prepared pack holds scripts: the import asked about either as code.</summary>
    internal static bool HasCode(string folder, bool hasDll, bool hasPack)
    {
        if (hasDll) return true;
        if (!hasPack) return false;
        using var pack = File.OpenRead(Path.Combine(folder, PreparedPack));
        return ModImport.CheckPack(pack).Count > 0;
    }

    public static (string Id, bool HasDll, bool HasPack) ReadManifest(string manifest)
    {
        using var document = JsonDocument.Parse(manifest);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("id", out var idValue) || idValue.ValueKind != JsonValueKind.String || !ModFiles.IsValidId(idValue.GetString()!))
            throw new InvalidDataException("The manifest has no usable id.");
        bool Flag(string name)
        {
            if (!root.TryGetProperty(name, out var value)) return false;
            if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new InvalidDataException($"The manifest's {name} must be true or false.");
            return value.GetBoolean();
        }
        bool dll = Flag("has_dll"), pack = Flag("has_pck");
        if (!dll && !pack) throw new InvalidDataException("The mod declares neither code nor a pack.");
        return (idValue.GetString()!, dll, pack);
    }

    /// <summary>Finishes or rolls back a folder replacement interrupted between its two renames, and removes abandoned staging folders.</summary>
    public static void Recover(string inputsDirectory)
    {
        if (!Directory.Exists(inputsDirectory)) return;
        foreach (string previous in Directory.EnumerateDirectories(inputsDirectory, ".previous-*"))
        {
            string id = Path.GetFileName(previous)[".previous-".Length..];
            if (!ModFiles.IsValidId(id)) continue;
            string target = Path.Combine(inputsDirectory, id);
            if (Directory.Exists(target)) Directory.Delete(previous, recursive: true);
            else Directory.Move(previous, target);
        }
        foreach (string incoming in Directory.EnumerateDirectories(inputsDirectory, ".incoming-*"))
            Directory.Delete(incoming, recursive: true);
    }

    private static readonly HashSet<string> ReservedIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "sts2", "sts2.unmodded", "Sentry", "Sentry.Godot", "Steamworks.NET", "SmartFormat", "SmartFormat.ZString",
        "GodotSharp", "GodotSharpEditor", "mscorlib", "netstandard", "0Harmony", "Mono.Cecil",
    };

    public static bool IsReservedId(string id) =>
        ReservedIds.Contains(id)
        || id.StartsWith("System", StringComparison.OrdinalIgnoreCase) || id.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)
        || id.StartsWith("STS2Mobile.", StringComparison.OrdinalIgnoreCase);

    public static void Delete(string inputsDirectory, string id)
    {
        Recover(inputsDirectory);
        if (!ModFiles.IsValidId(id)) throw new InvalidDataException("Invalid mod id.");
        string path = Path.Combine(inputsDirectory, id);
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }

    /// <summary>
    /// Publishes each imported mod the player has on for the game's loader: a copy of its stored folder with its pack as prepared
    /// for mounting. A code mod woven into the game (<paramref name="wovenIds"/>) is published from the woven catalog instead.
    /// What the game loads is made the stored copy's byte for byte: the manifest, every assembly and every pack is copied again
    /// when it differs, and one the stored copy does not have is removed. Any other file is copied when it is missing or older
    /// than the stored one, so the settings and data a mod writes into its own folder are kept until the mod is replaced. A mod
    /// without code (no assembly, and no script in its pack) gets its manifest and pack only. A mod turned off loses its
    /// manifest, so the loader skips it; a deleted one loses its folder. Returns the mods published, each with whether it has
    /// an assembly.
    /// </summary>
    public static IReadOnlyList<(string Id, bool HasDll)> PublishMods(string inputsDirectory, string modsDirectory, IReadOnlyCollection<string>? wovenIds = null, IReadOnlySet<string>? disabledIds = null)
    {
        Recover(inputsDirectory);
        Directory.CreateDirectory(modsDirectory);
        bool Woven(string id) => wovenIds?.Contains(id, StringComparer.OrdinalIgnoreCase) == true;
        var published = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<(string Id, bool HasDll)>();
        var stored = new HashSet<string>(StringComparer.Ordinal);
        if (Directory.Exists(inputsDirectory))
            foreach (string folder in Directory.EnumerateDirectories(inputsDirectory).Order(StringComparer.Ordinal))
            {
                string id = Path.GetFileName(folder);
                if (!ModFiles.IsValidId(id)) continue;
                stored.Add(id);
                if (disabledIds?.Contains(id) == true) continue;
                var info = ReadManifest(File.ReadAllText(Path.Combine(folder, id + ".json")));
                if (info.Id != id) throw new InvalidDataException("Imported mod folder and manifest differ.");
                if (Woven(id))
                {
                    if (info.HasDll) continue;
                    throw new InvalidDataException($"{id}: a resource mod conflicts with a prepared code mod.");
                }
                string target = Path.Combine(modsDirectory, id), pack = Path.Combine(folder, PreparedPack);
                bool code = HasCode(folder, info.HasDll, info.HasPack);
                // A mod without code gets its manifest and pack only, so no file beside them is there for the pack to load as a script.
                bool Kept(string relative) => code || relative == id + ".json";
                foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                {
                    string relative = Path.GetRelativePath(folder, file);
                    if (info.HasPack && (relative == PreparedPack || relative == id + ".pck") || !Kept(relative)) continue;
                    Publish(file, Path.Combine(target, relative), IsLoaded(relative, id));
                }
                if (info.HasPack) Publish(pack, Path.Combine(target, id + ".pck"), exact: true);
                foreach (string file in Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories))
                {
                    string relative = Path.GetRelativePath(target, file);
                    bool shipped = info.HasPack && relative == id + ".pck"
                        || Kept(relative) && File.Exists(Path.Combine(folder, relative)) && !(info.HasPack && relative == PreparedPack);
                    if ((IsLoaded(relative, id) || !code) && !shipped) File.Delete(file);
                }
                published.Add(id);
                result.Add((id, info.HasDll));
            }
        // Lists the folders this method made, so it removes only those.
        string record = Path.Combine(modsDirectory, ".imported-resources");
        string[] previous = File.Exists(record) ? [.. File.ReadAllLines(record).Where(ModFiles.IsValidId).Where(id => !published.Contains(id) && !Woven(id))] : [];
        foreach (string id in previous)
        {
            string folder = Path.Combine(modsDirectory, id);
            if (!stored.Contains(id)) { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
            else File.Delete(Path.Combine(folder, id + ".json"));
        }
        string partialRecord = record + ".partial";
        try
        {
            File.WriteAllLines(partialRecord, published.Concat(previous.Where(stored.Contains)).Order(StringComparer.Ordinal));
            File.Move(partialRecord, record, overwrite: true);
        }
        finally
        {
            if (File.Exists(partialRecord)) File.Delete(partialRecord);
        }
        return result;
    }

    // A mod without code is stored as its manifest and packs, so the app holds no other file of it that a path could load as a script.
    private static void KeepManifestAndPacks(string folder, string id)
    {
        string[] kept = [id + ".json", id + ".pck", PreparedPack];
        foreach (string file in Directory.GetFiles(folder))
            if (!kept.Contains(Path.GetFileName(file), StringComparer.OrdinalIgnoreCase)) File.Delete(file);
        foreach (string directory in Directory.GetDirectories(folder)) Directory.Delete(directory, recursive: true);
    }

    /// <summary>A file the game's loader or a mod's own code loads: the mod's manifest, an assembly or a pack.</summary>
    private static bool IsLoaded(string relative, string id) =>
        relative == id + ".json" || Path.GetExtension(relative).ToLowerInvariant() is ".dll" or ".pck";

    private static void Publish(string source, string destination, bool exact)
    {
        var stamp = File.GetLastWriteTimeUtc(source);
        if (File.Exists(destination) && (exact ? SameBytes(source, destination) : File.GetLastWriteTimeUtc(destination) >= stamp)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string partial = destination + ".partial";
        File.Copy(source, partial, overwrite: true);
        File.SetLastWriteTimeUtc(partial, stamp);
        File.Move(partial, destination, overwrite: true);
    }

    private static bool SameBytes(string first, string second)
    {
        using var a = File.OpenRead(first);
        using var b = File.OpenRead(second);
        if (a.Length != b.Length) return false;
        byte[] left = new byte[81920], right = new byte[81920];
        int read;
        while ((read = a.ReadAtLeast(left, left.Length, throwOnEndOfStream: false)) > 0)
            if (b.ReadAtLeast(right.AsSpan(0, read), read, throwOnEndOfStream: false) != read || !left.AsSpan(0, read).SequenceEqual(right.AsSpan(0, read))) return false;
        return true;
    }
}
