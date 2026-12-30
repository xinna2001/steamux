using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SteaMux.Core.Patching;

namespace SteaMux.Core.Steam;

public sealed record SteamDlcSubDepotBinding(
    uint ParentAppId,
    uint DepotId,
    uint DlcAppId);

public sealed record MergedDlcArchiveEntry(
    uint DlcAppId,
    string TitleZh,
    string FileName,
    long SizeBytes,
    string Sha256Hex,
    string EngineVersion,
    DateTimeOffset MergedAtUtc);

public sealed record MergedDlcManifest(
    uint ParentAppId,
    DateTimeOffset UpdatedAtUtc,
    IReadOnlyList<MergedDlcArchiveEntry> MergedDlcs);

public sealed record SteamDlcMergeStatus(
    uint ParentAppId,
    bool HasMergedDlcs,
    IReadOnlyList<MergedDlcArchiveEntry> ActiveDlcs,
    IReadOnlyList<uint> UnmergedOwnedDlcAppIds,
    string SummaryZh);

/// <summary>
/// Discovers Steam DLC sub-depots (<c>dlcappid</c>), validates Godot <c>.pck</c> / DLC content archives,
/// merges owned DLC archives into a game's isolated <c>depot/</c> directory without mutating base game packs,
/// and persists <c>steamux-merged-dlcs.json</c>.
/// </summary>
public static class SteamDlcMerger
{
    public const string ManifestFileName = "steamux-merged-dlcs.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>
    /// Parses Steam KeyValues / VDF <c>depots</c> blocks (handling arbitrary nested <c>config</c>/<c>manifests</c>
    /// brace blocks) that declare <c>"dlcappid" "&lt;id&gt;"</c>.
    /// </summary>
    public static IReadOnlyList<SteamDlcSubDepotBinding> DiscoverDlcSubDepots(string vdfText, uint parentAppId)
    {
        if (string.IsNullOrWhiteSpace(vdfText))
        {
            return [];
        }

        var tokens = TokenizeVdf(vdfText);
        var results = new List<SteamDlcSubDepotBinding>();
        var seenDepots = new HashSet<uint>();
        var idx = 0;

        while (idx < tokens.Count)
        {
            var tok = tokens[idx++];
            if (tok == "{" || tok == "}")
            {
                continue;
            }

            if (idx < tokens.Count && tokens[idx] == "{")
            {
                idx++; // consume '{'
                var blockStart = idx;
                var depth = 1;
                while (idx < tokens.Count && depth > 0)
                {
                    if (tokens[idx] == "{") depth++;
                    else if (tokens[idx] == "}") depth--;
                    idx++;
                }
                var blockEnd = idx - 1; // index of matching '}'

                if (uint.TryParse(tok, out var depotId) && depotId != 0)
                {
                    var dlcAppId = FindDirectDlcAppIdInBlock(tokens, blockStart, blockEnd);
                    if (dlcAppId != 0 && dlcAppId != parentAppId && seenDepots.Add(depotId))
                    {
                        results.Add(new SteamDlcSubDepotBinding(parentAppId, depotId, dlcAppId));
                    }
                }
                else
                {
                    // Recurse into outer container sections such as "depots" { ... }
                    var innerText = ReconstructSlice(tokens, blockStart, blockEnd);
                    foreach (var sub in DiscoverDlcSubDepots(innerText, parentAppId))
                    {
                        if (seenDepots.Add(sub.DepotId))
                        {
                            results.Add(sub);
                        }
                    }
                }
            }
        }

        return results.OrderBy(r => r.DepotId).ToList();
    }

    private static uint FindDirectDlcAppIdInBlock(List<string> tokens, int start, int endExclusive)
    {
        var depth = 0;
        for (var i = start; i < endExclusive; i++)
        {
            var t = tokens[i];
            if (t == "{") { depth++; continue; }
            if (t == "}") { depth--; continue; }
            if (depth == 0 && t.Equals("dlcappid", StringComparison.OrdinalIgnoreCase) && i + 1 < endExclusive)
            {
                var val = tokens[i + 1];
                if (val != "{" && val != "}" && uint.TryParse(val, out var dlcId))
                {
                    return dlcId;
                }
            }
        }
        return 0;
    }

    private static string ReconstructSlice(List<string> tokens, int start, int endExclusive)
    {
        var sb = new StringBuilder();
        for (var i = start; i < endExclusive; i++)
        {
            var t = tokens[i];
            if (t is "{" or "}") sb.Append(' ').Append(t).Append(' ');
            else sb.Append('"').Append(t).Append("\" ");
        }
        return sb.ToString();
    }

    private static List<string> TokenizeVdf(string text)
    {
        var list = new List<string>();
        var i = 0;
        while (i < text.Length)
        {
            var ch = text[i];
            if (char.IsWhiteSpace(ch)) { i++; continue; }
            if (ch == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                while (i < text.Length && text[i] != '\n') i++;
                continue;
            }
            if (ch is '{' or '}')
            {
                list.Add(ch.ToString());
                i++;
                continue;
            }
            if (ch == '"')
            {
                i++;
                var sb = new StringBuilder();
                while (i < text.Length && text[i] != '"')
                {
                    if (text[i] == '\\' && i + 1 < text.Length) i++;
                    sb.Append(text[i++]);
                }
                if (i < text.Length && text[i] == '"') i++;
                list.Add(sb.ToString());
                continue;
            }
            var start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != '{' && text[i] != '}' && text[i] != '"')
            {
                i++;
            }
            list.Add(text[start..i]);
        }
        return list;
    }

    /// <summary>
    /// Merges staged DLC directories into <paramref name="baseDepotDir"/> strictly for DLCs present in
    /// <paramref name="ownedDlcAppIds"/>, validates <c>.pck</c> headers, never overwrites base main packs,
    /// and writes <c>steamux-merged-dlcs.json</c>.
    /// </summary>
    public static MergedDlcManifest MergeOwnedDlcsIntoDepot(
        uint parentAppId,
        string baseDepotDir,
        IReadOnlyDictionary<uint, string> stagedDlcDirsByDlcAppId,
        IReadOnlySet<uint> ownedDlcAppIds,
        IReadOnlyDictionary<uint, string>? knownDlcTitlesZh = null,
        IReadOnlySet<string>? protectedBaseFileNames = null)
    {
        Directory.CreateDirectory(baseDepotDir);
        var protectedNames = BuildProtectedBaseSet(parentAppId, protectedBaseFileNames);
        var mergedByFile = new Dictionary<string, MergedDlcArchiveEntry>(StringComparer.OrdinalIgnoreCase);

        var existing = ReadMergedManifest(baseDepotDir);
        if (existing is not null)
        {
            foreach (var prev in existing.MergedDlcs)
            {
                if (ownedDlcAppIds.Contains(prev.DlcAppId) &&
                    File.Exists(Path.Combine(baseDepotDir, prev.FileName)))
                {
                    mergedByFile[prev.FileName] = prev;
                }
            }
        }

        foreach (var (dlcAppId, stagedDir) in stagedDlcDirsByDlcAppId.OrderBy(kv => kv.Key))
        {
            if (!ownedDlcAppIds.Contains(dlcAppId) || string.IsNullOrWhiteSpace(stagedDir) || !Directory.Exists(stagedDir))
            {
                continue;
            }

            var titleZh = ResolveDlcTitleZh(dlcAppId, null, knownDlcTitlesZh);
            foreach (var candidateFile in EnumerateDlcArchiveCandidates(stagedDir))
            {
                var fileName = Path.GetFileName(candidateFile);
                if (protectedNames.Contains(fileName))
                {
                    continue;
                }

                var engineVer = ValidateCandidateArchiveOrNull(candidateFile);
                if (engineVer is null)
                {
                    continue;
                }

                var destPath = Path.Combine(baseDepotDir, fileName);
                if (!PathsReferToSameFile(candidateFile, destPath))
                {
                    File.Copy(candidateFile, destPath, overwrite: true);
                }

                var fi = new FileInfo(destPath);
                var sha = ComputeFileSha256Lower(destPath);
                mergedByFile[fileName] = new MergedDlcArchiveEntry(
                    DlcAppId: dlcAppId,
                    TitleZh: titleZh,
                    FileName: fileName,
                    SizeBytes: fi.Length,
                    Sha256Hex: sha,
                    EngineVersion: engineVer,
                    MergedAtUtc: DateTimeOffset.UtcNow);
            }
        }

        var manifest = new MergedDlcManifest(
            ParentAppId: parentAppId,
            UpdatedAtUtc: DateTimeOffset.UtcNow,
            MergedDlcs: mergedByFile.Values.OrderBy(e => e.DlcAppId).ThenBy(e => e.FileName, StringComparer.OrdinalIgnoreCase).ToList());

        WriteMergedManifest(baseDepotDir, manifest);
        return manifest;
    }

    /// <summary>
    /// Discovers DLC <c>.pck</c> packs already placed in <paramref name="baseDepotDir"/> or sibling staging folders
    /// (e.g. <c>*Abyssal*.pck</c>, <c>*NewDawn*.pck</c>, <c>*dlc*.pck</c>), merges them into <paramref name="baseDepotDir"/>,
    /// and updates <c>steamux-merged-dlcs.json</c>.
    /// </summary>
    public static MergedDlcManifest ScanAndMergeLocalDlcPacks(
        uint parentAppId,
        string baseDepotDir,
        IEnumerable<string>? extraSearchDirs = null,
        IReadOnlyDictionary<uint, string>? knownDlcTitlesZh = null,
        IReadOnlySet<string>? protectedBaseFileNames = null)
    {
        Directory.CreateDirectory(baseDepotDir);
        var protectedNames = BuildProtectedBaseSet(parentAppId, protectedBaseFileNames);
        var searchDirs = new List<string> { baseDepotDir };
        if (extraSearchDirs is not null)
        {
            searchDirs.AddRange(extraSearchDirs.Where(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d)));
        }

        var mergedByFile = new Dictionary<string, MergedDlcArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in searchDirs)
        {
            foreach (var file in EnumerateDlcArchiveCandidates(dir))
            {
                var fileName = Path.GetFileName(file);
                if (protectedNames.Contains(fileName) || !LooksLikeDlcPackName(fileName))
                {
                    continue;
                }

                var engineVer = ValidateCandidateArchiveOrNull(file);
                if (engineVer is null)
                {
                    continue;
                }

                var destPath = Path.Combine(baseDepotDir, fileName);
                if (!PathsReferToSameFile(file, destPath))
                {
                    File.Copy(file, destPath, overwrite: true);
                }

                var inferredDlcId = InferKnownDlcAppId(parentAppId, fileName);
                var titleZh = ResolveDlcTitleZh(inferredDlcId, fileName, knownDlcTitlesZh);
                var fi = new FileInfo(destPath);
                mergedByFile[fileName] = new MergedDlcArchiveEntry(
                    DlcAppId: inferredDlcId,
                    TitleZh: titleZh,
                    FileName: fileName,
                    SizeBytes: fi.Length,
                    Sha256Hex: ComputeFileSha256Lower(destPath),
                    EngineVersion: engineVer,
                    MergedAtUtc: DateTimeOffset.UtcNow);
            }
        }

        var manifest = new MergedDlcManifest(
            ParentAppId: parentAppId,
            UpdatedAtUtc: DateTimeOffset.UtcNow,
            MergedDlcs: mergedByFile.Values.OrderBy(e => e.DlcAppId).ThenBy(e => e.FileName, StringComparer.OrdinalIgnoreCase).ToList());

        WriteMergedManifest(baseDepotDir, manifest);
        return manifest;
    }

    public static MergedDlcManifest? ReadMergedManifest(string baseDepotDir)
    {
        var path = Path.Combine(baseDepotDir, ManifestFileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            return JsonSerializer.Deserialize<MergedDlcManifest>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public static void WriteMergedManifest(string baseDepotDir, MergedDlcManifest manifest)
    {
        Directory.CreateDirectory(baseDepotDir);
        var path = Path.Combine(baseDepotDir, ManifestFileName);
        File.WriteAllText(path, JsonSerializer.Serialize(manifest, JsonOptions), Encoding.UTF8);
    }

    public static SteamDlcMergeStatus GetMergeStatus(
        uint parentAppId,
        string baseDepotDir,
        IReadOnlySet<uint>? ownedDlcAppIds = null)
    {
        var manifest = ReadMergedManifest(baseDepotDir);
        var active = manifest?.MergedDlcs
            .Where(d => File.Exists(Path.Combine(baseDepotDir, d.FileName)))
            .ToList() ?? [];

        var mergedIds = active.Select(d => d.DlcAppId).ToHashSet();
        var pendingOwned = ownedDlcAppIds is null
            ? []
            : ownedDlcAppIds.Where(id => id != 0 && !mergedIds.Contains(id)).OrderBy(id => id).ToList();

        var summary = active.Count > 0
            ? $"已合并 {active.Count} 个正版 DLC（{string.Join("、", active.Select(a => a.TitleZh).Distinct())}）"
            : pendingOwned.Count > 0
                ? $"检测到 {pendingOwned.Count} 个已入库 DLC 待合并"
                : "尚未合并额外 DLC 扩展包";

        return new SteamDlcMergeStatus(
            ParentAppId: parentAppId,
            HasMergedDlcs: active.Count > 0,
            ActiveDlcs: active,
            UnmergedOwnedDlcAppIds: pendingOwned,
            SummaryZh: summary);
    }

    private static HashSet<string> BuildProtectedBaseSet(uint parentAppId, IReadOnlySet<string>? customProtected)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Brotato.pck",
            "Slay the Spire 2.pck",
            "sts2.pck",
        };
        if (parentAppId == 1942280)
        {
            set.Add("Brotato.exe");
            set.Add("Brotato.x86_64");
        }
        if (customProtected is not null)
        {
            foreach (var item in customProtected)
            {
                set.Add(item);
            }
        }
        return set;
    }

    private static IEnumerable<string> EnumerateDlcArchiveCandidates(string dir)
    {
        if (!Directory.Exists(dir))
        {
            yield break;
        }

        foreach (var path in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            var ext = Path.GetExtension(path);
            if (ext.Equals(".pck", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".pak", StringComparison.OrdinalIgnoreCase))
            {
                yield return path;
            }
        }
    }

    private static bool LooksLikeDlcPackName(string fileName)
    {
        var lower = fileName.ToLowerInvariant();
        return lower.Contains("abyssal", StringComparison.Ordinal) ||
               lower.Contains("newdawn", StringComparison.Ordinal) ||
               lower.Contains("new_dawn", StringComparison.Ordinal) ||
               lower.Contains("dlc", StringComparison.Ordinal) ||
               lower.Contains("expansion", StringComparison.Ordinal);
    }

    private static uint InferKnownDlcAppId(uint parentAppId, string fileName)
    {
        var lower = fileName.ToLowerInvariant();
        if (parentAppId == 1942280 && lower.Contains("abyssal", StringComparison.Ordinal))
        {
            return 2868390u; // Brotato: Abyssal Terrors
        }
        return parentAppId * 10u + 1u;
    }

    private static string ResolveDlcTitleZh(
        uint dlcAppId,
        string? fallbackFileName,
        IReadOnlyDictionary<uint, string>? knownDlcTitlesZh)
    {
        if (knownDlcTitlesZh is not null && knownDlcTitlesZh.TryGetValue(dlcAppId, out var configured) && !string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }
        if (dlcAppId == 2868390u)
        {
            return "深海魔怪 (Abyssal Terrors)";
        }
        if (!string.IsNullOrWhiteSpace(fallbackFileName))
        {
            return Path.GetFileNameWithoutExtension(fallbackFileName);
        }
        return $"DLC #{dlcAppId}";
    }

    private static string? ValidateCandidateArchiveOrNull(string path)
    {
        var ext = Path.GetExtension(path);
        if (ext.Equals(".pck", StringComparison.OrdinalIgnoreCase))
        {
            var check = GodotPackInspector.InspectFile(path);
            return check.IsValidGodotPack ? $"Godot {check.EngineVersionString} (PCK v{check.FormatVersion})" : null;
        }

        var fi = new FileInfo(path);
        return fi.Exists && fi.Length >= 16 ? "Archive" : null;
    }

    private static bool PathsReferToSameFile(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.Ordinal);

    private static string ComputeFileSha256Lower(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }
}
