using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using STS2Mobile.GamePatcher;
using STS2Mobile.Platform;
using STS2Mobile.Steam.Network;

namespace STS2Mobile.FullGame;

public enum SteaMuxLibraryLayout
{
    PosterWall = 0,
    BannerAndIcons = 1,
}

public sealed record SteaMuxGameEntry(
    uint AppId,
    string TitleZh,
    string TitleEn,
    string GenreSubtitle,
    string SizeEstimate,
    uint PrimaryDepotId,
    bool SupportsWorkshop,
    Color AccentColor,
    bool InProcessNativeReady,
    string EngineSummary);

public sealed class SteaMuxPrefs
{
    private const string FileName = "steamux-prefs.json";
    public SteaMuxLibraryLayout Layout { get; set; } = SteaMuxLibraryLayout.PosterWall;
    public bool FilterInstalledOnly { get; set; }
    public bool AskBeforeCellular { get; set; } = true;
    public uint LastSelectedAppId { get; set; } = 2868840;

    public static SteaMuxPrefs Load(string launcherFolder)
    {
        var prefs = new SteaMuxPrefs();
        string path = System.IO.Path.Combine(launcherFolder, FileName);
        if (!System.IO.File.Exists(path)) return prefs;
        try
        {
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(path));
            var root = doc.RootElement;
            if (root.TryGetProperty("layout", out var l) && l.TryGetInt32(out int li))
                prefs.Layout = li == 1 ? SteaMuxLibraryLayout.BannerAndIcons : SteaMuxLibraryLayout.PosterWall;
            if (root.TryGetProperty("filterInstalledOnly", out var f) && (f.ValueKind is JsonValueKind.True or JsonValueKind.False))
                prefs.FilterInstalledOnly = f.GetBoolean();
            if (root.TryGetProperty("askBeforeCellular", out var c) && (c.ValueKind is JsonValueKind.True or JsonValueKind.False))
                prefs.AskBeforeCellular = c.GetBoolean();
            if (root.TryGetProperty("lastSelectedAppId", out var a) && a.TryGetUInt32(out uint aid) && SteaMuxCatalog.Contains(aid))
                prefs.LastSelectedAppId = aid;
        }
        catch (Exception)
        {
            // Keep clean defaults if corrupt.
        }
        return prefs;
    }

    public void Save(string launcherFolder)
    {
        try
        {
            System.IO.Directory.CreateDirectory(launcherFolder);
            var obj = new JsonObject
            {
                ["layout"] = (int)Layout,
                ["filterInstalledOnly"] = FilterInstalledOnly,
                ["askBeforeCellular"] = AskBeforeCellular,
                ["lastSelectedAppId"] = SteaMuxCatalog.Contains(LastSelectedAppId) ? LastSelectedAppId : 2868840u,
            };
            string path = System.IO.Path.Combine(launcherFolder, FileName);
            string tmp = path + ".partial";
            using (var fs = new System.IO.FileStream(tmp, System.IO.FileMode.Create, System.IO.FileAccess.Write, System.IO.FileShare.None))
            {
                using (var writer = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = true }))
                {
                    obj.WriteTo(writer);
                }
                fs.WriteByte((byte)'\n');
            }
            System.IO.File.Move(tmp, path, overwrite: true);
        }
        catch (Exception error)
        {
            GD.PushWarning("Could not save SteaMuxPrefs: " + error.Message);
        }
    }
}

public static class SteaMuxCatalog
{
    /// <summary>
    /// iOS Open-Source Engine Game Roster (strictly open-source engine titles; closed-source Unity and Android-only titles excluded).
    /// </summary>
    public static readonly IReadOnlyList<SteaMuxGameEntry> Games =
    [
        new(
            AppId: 2868840,
            TitleZh: "杀戮尖塔 2",
            TitleEn: "Slay the Spire 2",
            GenreSubtitle: "卡牌构筑 · Roguelike",
            SizeEstimate: "2.4 GB",
            PrimaryDepotId: 2868841,
            SupportsWorkshop: true,
            AccentColor: new Color("2ecc8f"),
            InProcessNativeReady: true,
            EngineSummary: "Godot 4.5 Mono 原生内嵌引擎"),
        new(
            AppId: 413150,
            TitleZh: "星露谷物语",
            TitleEn: "Stardew Valley",
            GenreSubtitle: "农场模拟 · 角色扮演",
            SizeEstimate: "680 MB",
            PrimaryDepotId: 413151,
            SupportsWorkshop: false,
            AccentColor: new Color("38bdf8"),
            InProcessNativeReady: false,
            EngineSummary: "FNA / MonoGame 开源引擎"),
        new(
            AppId: 1942280,
            TitleZh: "土豆兄弟",
            TitleEn: "Brotato",
            GenreSubtitle: "竞技场射击 · 轻度肉鸽",
            SizeEstimate: "260 MB",
            PrimaryDepotId: 1942281,
            SupportsWorkshop: true,
            AccentColor: new Color("a78bfa"),
            InProcessNativeReady: false,
            EngineSummary: "Godot 3.5 开源引擎 · 自动合并 DLC"),
    ];

    public static bool Contains(uint appId) => Games.Any(g => g.AppId == appId);

    public static SteaMuxGameEntry Find(uint appId) =>
        Games.FirstOrDefault(g => g.AppId == appId) ?? Games[0];

    public static string PosterUrl(uint appId, bool fallback = false) =>
        fallback
            ? $"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/{appId.ToString(CultureInfo.InvariantCulture)}/library_600x900.jpg"
            : $"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/{appId.ToString(CultureInfo.InvariantCulture)}/library_600x900_2x.jpg";

    public static string HeroUrl(uint appId, bool fallback = false) =>
        fallback
            ? $"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/{appId.ToString(CultureInfo.InvariantCulture)}/header.jpg"
            : $"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/{appId.ToString(CultureInfo.InvariantCulture)}/library_hero.jpg";
}

/// <summary>
/// Loads and caches the genuine sculpted Titanium 'S' SteaMux brand icon from res://assets/steamux-brand-icon.png,
/// falling back cleanly to res://icon.png.
/// </summary>
public static class SteaMuxBrandLogo
{
    private static bool _attempted;
    private static Texture2D? _cached;

    public static Texture2D? GetTexture()
    {
        if (_attempted) return _cached;
        _attempted = true;

        try
        {
            const string brandPath = "res://assets/steamux-brand-icon.png";
            if (FileAccess.FileExists(brandPath))
            {
                byte[] pngBytes = FileAccess.GetFileAsBytes(brandPath);
                if (pngBytes is { Length: > 64 })
                {
                    var img = new Image();
                    if (img.LoadPngFromBuffer(pngBytes) == Error.Ok)
                    {
                        _cached = ImageTexture.CreateFromImage(img);
                        return _cached;
                    }
                }
            }
        }
        catch
        {
            // Fall through to res://icon.png.
        }

        try
        {
            if (ResourceLoader.Exists("res://icon.png"))
                _cached = ResourceLoader.Load<Texture2D>("res://icon.png");
        }
        catch
        {
            _cached = null;
        }

        return _cached;
    }
}

/// <summary>
/// Dual-origin (CNB + GitHub) Ed25519-verified self-updater bridge backed by native AppAbout updater exports,
/// enabling ARMux-style one-tap SideStore installation on iOS.
/// </summary>
public sealed class SteaMuxSelfUpdater
{
    private string _lastRawJson = "";

    public string State { get; private set; } = "idle";
    public bool HasUpdate { get; private set; }
    public string CurrentVersion { get; private set; } = AppAbout.Version()?.Version ?? "1.0.5";
    public string LatestVersion { get; private set; } = "";
    public string ReleaseTag { get; private set; } = "";
    public string RouteLabel { get; private set; } = "待检测（优先 CNB 国内源）";
    public bool PreferCnb { get; set; } = true;
    public string Message { get; private set; } = "";

    public void StartCheck()
    {
        if (State == "checking") return;
        try
        {
            _lastRawJson = "";
            HasUpdate = false;
            State = "checking";
            RouteLabel = "正在探测双源...";
            AppAbout.StartUpdateCheck();
            Poll();
        }
        catch
        {
            State = "error";
        }
    }

    public bool Poll()
    {
        string raw;
        try
        {
            raw = AppAbout.PollUpdateStatusJson();
        }
        catch
        {
            return false;
        }

        if (string.IsNullOrEmpty(raw) || string.Equals(raw, _lastRawJson, StringComparison.Ordinal))
            return false;

        _lastRawJson = raw;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            string nextState = ReadStr(root, "state") ?? State;
            bool nextHasUpdate = root.TryGetProperty("hasUpdate", out var hu) && hu.ValueKind == JsonValueKind.True;
            string nextCur = ReadStr(root, "currentVersion") ?? CurrentVersion;
            string nextLatest = ReadStr(root, "latestVersion") ?? "";
            string nextTag = ReadStr(root, "releaseTag") ?? "";
            string nextRoute = ReadStr(root, "routeLabel") ?? RouteLabel;
            bool nextPreferCnb = !root.TryGetProperty("preferCnb", out var pc) || pc.ValueKind != JsonValueKind.False;
            string nextMsg = ReadStr(root, "message") ?? "";

            bool changed =
                !string.Equals(State, nextState, StringComparison.Ordinal) ||
                HasUpdate != nextHasUpdate ||
                !string.Equals(LatestVersion, nextLatest, StringComparison.Ordinal) ||
                !string.Equals(ReleaseTag, nextTag, StringComparison.Ordinal) ||
                !string.Equals(RouteLabel, nextRoute, StringComparison.Ordinal) ||
                !string.Equals(Message, nextMsg, StringComparison.Ordinal);

            State = nextState;
            HasUpdate = nextState == "ready" && nextHasUpdate;
            if (!string.IsNullOrEmpty(nextCur)) CurrentVersion = nextCur;
            LatestVersion = nextLatest;
            ReleaseTag = nextTag;
            if (nextState == "idle")
                RouteLabel = "待检测（优先 CNB 国内源）";
            else if (nextState == "checking")
                RouteLabel = "正在探测双源...";
            else if (nextState == "error")
                RouteLabel = "更新源连接失败";
            else if (!string.IsNullOrEmpty(nextRoute))
                RouteLabel = nextRoute;
            PreferCnb = nextPreferCnb;
            Message = nextMsg;
            return changed;
        }
        catch
        {
            return false;
        }
    }

    public bool InstallViaSideStore()
    {
        string tag = !string.IsNullOrWhiteSpace(ReleaseTag)
            ? ReleaseTag
            : (!string.IsNullOrWhiteSpace(LatestVersion) ? "v" + LatestVersion.TrimStart('v', 'V') : "");
        if (string.IsNullOrWhiteSpace(tag)) return false;
        return AppAbout.InstallUpdateViaSideStore(tag, PreferCnb) != 0;
    }

    private static string? ReadStr(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;
}

/// <summary>
/// Loads official Steam Store 2:3 posters and hero banners via SteamHttpClient (steamstatic.com is whitelisted)
/// and caches them in user://launcher/steamux-art/ for instant cold startup.
/// </summary>
public sealed class SteaMuxArtCache
{
    private readonly string _cacheFolder;
    private readonly Dictionary<string, Texture2D> _memory = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Action>> _inflightWaiters = new(StringComparer.Ordinal);

    public SteaMuxArtCache(string launcherFolder)
    {
        _cacheFolder = System.IO.Path.Combine(launcherFolder, "steamux-art");
        try { System.IO.Directory.CreateDirectory(_cacheFolder); } catch { }
        WarmBundled();
    }

    public bool HasInflight => _inflightWaiters.Count > 0;

    /// <summary>
    /// Pre-decodes all bundled official store posters and hero banners into GPU textures at startup
    /// so opening the Library or any Game Detail screen renders in 0ms even completely offline.
    /// </summary>
    public void WarmBundled()
    {
        foreach (var g in SteaMuxCatalog.Games)
        {
            TryLoadBundled(g.AppId, hero: false);
            TryLoadBundled(g.AppId, hero: true);
        }
    }

    private Texture2D? TryLoadBundled(uint appId, bool hero)
    {
        string key = $"{appId}_{(hero ? "hero" : "poster")}";
        if (_memory.TryGetValue(key, out var existing)) return existing;

        try
        {
            string resPath = $"res://assets/store-art/{key}.jpg";
            if (FileAccess.FileExists(resPath))
            {
                byte[] bytes = FileAccess.GetFileAsBytes(resPath);
                if (bytes is { Length: > 512 })
                {
                    var img = new Image();
                    if (img.LoadJpgFromBuffer(bytes) == Error.Ok)
                    {
                        var tex = ImageTexture.CreateFromImage(img);
                        _memory[key] = tex;
                        return tex;
                    }
                }
            }
        }
        catch { }

        // Fallback for desktop/macOS Godot preview runs before pack injection
        try
        {
            string projRoot = ProjectSettings.GlobalizePath("res://");
            string repoArt = System.IO.Path.GetFullPath(System.IO.Path.Combine(projRoot, "..", "..", "..", "..", "assets", "store-art", key + ".jpg"));
            if (System.IO.File.Exists(repoArt))
            {
                var tex = DecodeJpg(repoArt);
                if (tex != null)
                {
                    _memory[key] = tex;
                    return tex;
                }
            }
        }
        catch { }

        return null;
    }

    public Texture2D? TryGetOrFetch(uint appId, bool hero, Action onLoaded)
    {
        string key = $"{appId}_{(hero ? "hero" : "poster")}";
        if (_memory.TryGetValue(key, out var cached)) return cached;

        var bundled = TryLoadBundled(appId, hero);
        if (bundled != null) return bundled;

        string diskPath = System.IO.Path.Combine(_cacheFolder, key + ".jpg");
        if (System.IO.File.Exists(diskPath))
        {
            var fromDisk = DecodeJpg(diskPath);
            if (fromDisk != null)
            {
                _memory[key] = fromDisk;
                return fromDisk;
            }
        }

        if (_inflightWaiters.TryGetValue(key, out var waiters))
        {
            waiters.Add(onLoaded);
        }
        else
        {
            _inflightWaiters[key] = [onLoaded];
            FetchAsync(appId, hero, key, diskPath).FireAndForget("Steam art " + key);
        }
        return null;
    }

    private async Task FetchAsync(uint appId, bool hero, string key, string diskPath)
    {
        byte[]? bytes = null;
        try
        {
            using var http = SteamHttpClient.Create(TimeSpan.FromSeconds(15));
            foreach (bool fallback in new[] { false, true })
            {
                string url = hero ? SteaMuxCatalog.HeroUrl(appId, fallback) : SteaMuxCatalog.PosterUrl(appId, fallback);
                try
                {
                    using var resp = await http.GetAsync(new Uri(url)).ConfigureAwait(false);
                    if (resp.IsSuccessStatusCode)
                    {
                        byte[] candidate = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        if (candidate.Length > 512)
                        {
                            bytes = candidate;
                            break;
                        }
                    }
                }
                catch
                {
                    // Try fallback URL or fail quietly offline.
                }
            }
            if (bytes != null)
            {
                try
                {
                    string tmp = diskPath + ".tmp";
                    await System.IO.File.WriteAllBytesAsync(tmp, bytes).ConfigureAwait(false);
                    System.IO.File.Move(tmp, diskPath, overwrite: true);
                }
                catch { }
            }
        }
        finally
        {
            Callable.From(() =>
            {
                _inflightWaiters.Remove(key, out var callbacks);
                if (bytes != null)
                {
                    var tex = DecodeTextureFromBytes(bytes, maxDimension: 0);
                    if (tex != null)
                    {
                        _memory[key] = tex;
                        if (callbacks != null)
                        {
                            foreach (var cb in callbacks)
                            {
                                try { cb(); } catch { }
                            }
                        }
                    }
                }
            }).CallDeferred();
        }
    }

    public Texture2D? TryGetOrFetchPreviewUrl(string? rawUrl, Action onLoaded)
    {
        if (string.IsNullOrWhiteSpace(rawUrl)) return null;
        string trimmed = rawUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            uri.Scheme != "https" ||
            uri.Port != 443 ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            return null;
        }

        bool isSteamAllowed = SteamNetworkPolicy.IsAllowed(uri) ||
                              SteamNetworkPolicy.IsCloudStorage(uri) ||
                              SteamNetworkPolicy.IsWorkshopPreviewStorage(uri);
        bool isNexusAllowed = !isSteamAllowed && SteaMuxNexusClient.IsAllowedNexusHost(uri.IdnHost);
        if (!isSteamAllowed && !isNexusAllowed)
            return null;

        string hashHex = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(trimmed))).ToLowerInvariant();
        string key = "modprev_" + hashHex[..20];
        if (_memory.TryGetValue(key, out var cached))
            return cached;

        string diskPath = System.IO.Path.Combine(_cacheFolder, key + ".img");
        if (System.IO.File.Exists(diskPath))
        {
            try
            {
                byte[] diskBytes = System.IO.File.ReadAllBytes(diskPath);
                var fromDisk = DecodeTextureFromBytes(diskBytes, maxDimension: 384);
                if (fromDisk != null)
                {
                    _memory[key] = fromDisk;
                    return fromDisk;
                }
            }
            catch { }
        }

        if (_inflightWaiters.TryGetValue(key, out var previewWaiters))
        {
            previewWaiters.Add(onLoaded);
        }
        else
        {
            _inflightWaiters[key] = [onLoaded];
            FetchPreviewUrlAsync(uri, isSteamAllowed, key, diskPath).FireAndForget("Mod preview " + key);
        }
        return null;
    }

    private async Task FetchPreviewUrlAsync(Uri uri, bool useSteamHandler, string key, string diskPath)
    {
        const int maxPreviewBytes = 4 * 1024 * 1024;
        byte[]? bytes = null;
        try
        {
            using var http = useSteamHandler
                ? SteamHttpClient.CreateForCloudDownloads(TimeSpan.FromSeconds(10))
                : new System.Net.Http.HttpClient(new System.Net.Http.SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    AutomaticDecompression = System.Net.DecompressionMethods.All,
                    ConnectTimeout = TimeSpan.FromSeconds(6),
                })
                {
                    Timeout = TimeSpan.FromSeconds(10),
                };

            using var resp = await http.GetAsync(uri, System.Net.Http.HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode && resp.Content.Headers.ContentLength is null or <= maxPreviewBytes)
            {
                await using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using var ms = new System.IO.MemoryStream();
                byte[] buf = new byte[16 * 1024];
                int total = 0;
                while (true)
                {
                    int n = await stream.ReadAsync(buf.AsMemory(0, buf.Length)).ConfigureAwait(false);
                    if (n <= 0) break;
                    total += n;
                    if (total > maxPreviewBytes)
                    {
                        total = -1;
                        break;
                    }
                    ms.Write(buf, 0, n);
                }
                if (total > 64)
                    bytes = ms.ToArray();
            }

            if (bytes != null)
            {
                try
                {
                    string tmp = diskPath + ".tmp";
                    await System.IO.File.WriteAllBytesAsync(tmp, bytes).ConfigureAwait(false);
                    System.IO.File.Move(tmp, diskPath, overwrite: true);
                }
                catch { }
            }
        }
        catch
        {
            // Ignore transient preview thumbnail network errors silently.
        }
        finally
        {
            Callable.From(() =>
            {
                _inflightWaiters.Remove(key, out var callbacks);
                if (bytes != null)
                {
                    var tex = DecodeTextureFromBytes(bytes, maxDimension: 384);
                    if (tex != null)
                    {
                        _memory[key] = tex;
                        if (callbacks != null)
                        {
                            foreach (var cb in callbacks)
                            {
                                try { cb(); } catch { }
                            }
                        }
                    }
                }
            }).CallDeferred();
        }
    }

    public static Texture2D? DecodeTextureFromBytes(byte[]? bytes, int maxDimension = 0)
    {
        if (bytes is not { Length: > 32 }) return null;
        try
        {
            var img = new Image();
            Error err;
            if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            {
                err = img.LoadPngFromBuffer(bytes);
            }
            else if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xD8)
            {
                err = img.LoadJpgFromBuffer(bytes);
            }
            else if (bytes.Length >= 12 &&
                     bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F' &&
                     bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P')
            {
                err = img.LoadWebpFromBuffer(bytes);
            }
            else
            {
                err = img.LoadJpgFromBuffer(bytes);
                if (err != Error.Ok) err = img.LoadPngFromBuffer(bytes);
                if (err != Error.Ok) err = img.LoadWebpFromBuffer(bytes);
            }

            if (err != Error.Ok || img.IsEmpty())
                return null;

            if (maxDimension > 0)
            {
                int w = img.GetWidth(), h = img.GetHeight();
                int largest = Math.Max(w, h);
                if (largest > maxDimension && w > 0 && h > 0)
                {
                    float scale = maxDimension / (float)largest;
                    int nw = Math.Max(1, (int)MathF.Round(w * scale));
                    int nh = Math.Max(1, (int)MathF.Round(h * scale));
                    img.Resize(nw, nh, Image.Interpolation.Bilinear);
                }
            }
            return ImageTexture.CreateFromImage(img);
        }
        catch
        {
            return null;
        }
    }

    private static Texture2D? DecodeJpg(string path)
    {
        try
        {
            byte[] bytes = System.IO.File.ReadAllBytes(path);
            return DecodeTextureFromBytes(bytes, maxDimension: 0);
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>
/// Generalized Steam game ZIP archive importer for all 3 open-source engine games:
/// - 2868840 (Slay the Spire 2): validates against GameLayout.Files without hardcoding any game assembly name.
/// - 413150 (Stardew Valley): validates Stardew Valley.dll + Content/ tree and strips outer wrapper folder.
/// - 1942280 (Brotato): validates Brotato.pck and automatically merges any bundled DLC .pck files (e.g. *Abyssal*.pck).
/// </summary>
public static class SteaMuxGameZipImporter
{
    public static (bool Ok, string Message, int ExtractedCount) ImportArchive(string archivePath, string gameFolder, CancellationToken cancel)
    {
        var (ok, msg, count, _) = ImportArchive(2868840, archivePath, gameFolder, cancel);
        return (ok, msg, count);
    }

    public static (bool Ok, string Message, int ExtractedCount, IReadOnlyList<string> MergedDlcPacks) ImportArchive(
        uint appId,
        string archivePath,
        string targetFolder,
        CancellationToken cancel)
    {
        using var zip = ZipFile.OpenRead(archivePath);
        var entries = zip.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name))
            .Select(e => (Entry: e, Norm: NormalizeArchivePath(e.FullName)))
            .Where(e => e.Norm != null)
            .Select(e => (e.Entry, Norm: e.Norm!))
            .ToList();

        if (entries.Count == 0)
            return (false, "所选压缩包为空或路径格式无效。", 0, []);

        try
        {
            if (appId == 2868840)
                return ImportSpire2(entries, targetFolder, cancel);
            if (appId == 413150)
                return ImportStardewValley(entries, targetFolder, cancel);
            if (appId == 1942280)
                return ImportBrotato(entries, targetFolder, cancel);
        }
        catch (System.IO.InvalidDataException ex)
        {
            return (false, ex.Message, 0, []);
        }

        return (false, "暂不支持该游戏的压缩包结构。", 0, []);
    }

    private static (bool Ok, string Message, int ExtractedCount, IReadOnlyList<string> MergedDlcPacks) ImportSpire2(
        List<(ZipArchiveEntry Entry, string Norm)> entries,
        string gameFolder,
        CancellationToken cancel)
    {
        var resolved = new List<(ZipArchiveEntry Entry, string TargetRelative)>();
        foreach (var spec in GameLayout.Files)
        {
            string fileName = System.IO.Path.GetFileName(spec.DepotPath);
            var match = entries.FirstOrDefault(e => e.Norm.EndsWith(spec.DepotPath, StringComparison.OrdinalIgnoreCase));
            if (match.Entry == null)
            {
                match = entries.FirstOrDefault(e =>
                    string.Equals(System.IO.Path.GetFileName(e.Norm), fileName, StringComparison.OrdinalIgnoreCase));
            }
            if (match.Entry == null)
            {
                if (!spec.Optional)
                    return (false, $"压缩包中缺少正版游戏文件：{fileName}。请将电脑 Steam 目录下的完整游戏文件夹打包为 ZIP 后重试。", 0, []);
                continue;
            }
            if (match.Entry.Length <= 0)
                return (false, $"压缩包中的核心文件为空：{fileName}，已拒绝替换现有游戏目录。", 0, []);
            resolved.Add((match.Entry, spec.GamePath));
        }

        ExtractAtomically(resolved, gameFolder, cancel, dir =>
        {
            foreach (var (_, rel) in resolved)
            {
                string f = System.IO.Path.Combine(dir, rel);
                var fi = new System.IO.FileInfo(f);
                if (!fi.Exists || fi.Length <= 0)
                    throw new System.IO.InvalidDataException($"核心文件缺失或为空：{rel}");
                if (rel.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !HasValidPeHeader(f))
                    throw new System.IO.InvalidDataException($"程序集文件头无效：{rel}");
                if (rel.EndsWith(".pck", StringComparison.OrdinalIgnoreCase) && !HasValidGodotPackHeader(f, expectedMajor: 4))
                    throw new System.IO.InvalidDataException($"资源包文件头无效：{rel}");
            }
        });
        return (true, $"已校验并导入 {resolved.Count} 个正版游戏核心文件。", resolved.Count, []);
    }

    private static (bool Ok, string Message, int ExtractedCount, IReadOnlyList<string> MergedDlcPacks) ImportStardewValley(
        List<(ZipArchiveEntry Entry, string Norm)> entries,
        string depotFolder,
        CancellationToken cancel)
    {
        var dllMatch = entries.FirstOrDefault(e =>
            string.Equals(System.IO.Path.GetFileName(e.Norm), "Stardew Valley.dll", StringComparison.OrdinalIgnoreCase));
        if (dllMatch.Entry == null)
        {
            return (false, "压缩包中未找到 Stardew Valley.dll。请将电脑 Steam 目录下完整的 Stardew Valley 文件夹打包为 ZIP 后重试。", 0, []);
        }
        if (dllMatch.Entry.Length < 64)
        {
            return (false, "压缩包中的 Stardew Valley.dll 为空或文件头不完整，已拒绝替换现有游戏目录。", 0, []);
        }

        string rootPrefix = GetParentPrefix(dllMatch.Norm);
        bool hasNonEmptyContent = entries.Any(e =>
        {
            string rel = StripPrefix(e.Norm, rootPrefix);
            return rel.StartsWith("Content/", StringComparison.OrdinalIgnoreCase) && e.Entry.Length > 0;
        });
        if (!hasNonEmptyContent)
        {
            return (false, "压缩包中缺少有效的 Content/ 游戏资源文件。请打包完整的《星露谷物语》正版目录后重试。", 0, []);
        }

        var resolved = entries
            .Where(e => rootPrefix.Length == 0 || e.Norm.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            .Select(e => (e.Entry, StripPrefix(e.Norm, rootPrefix)))
            .Where(pair => pair.Item2.Length > 0)
            .ToList();

        ExtractAtomically(resolved, depotFolder, cancel, dir =>
        {
            string dllPath = System.IO.Path.Combine(dir, "Stardew Valley.dll");
            if (!HasValidPeHeader(dllPath))
                throw new System.IO.InvalidDataException("Stardew Valley.dll 非有效的 .NET/PE 程序集文件，已拒绝导入。");
            string contentDir = System.IO.Path.Combine(dir, "Content");
            if (!System.IO.Directory.Exists(contentDir) ||
                !System.IO.Directory.EnumerateFiles(contentDir, "*", System.IO.SearchOption.AllDirectories).Any(f => new System.IO.FileInfo(f).Length > 0))
            {
                throw new System.IO.InvalidDataException("Content/ 目录缺少有效资源文件，已拒绝导入。");
            }
        });
        return (true, $"已校验并导入《星露谷物语》正版目录（共 {resolved.Count} 个文件）。", resolved.Count, []);
    }

    private static (bool Ok, string Message, int ExtractedCount, IReadOnlyList<string> MergedDlcPacks) ImportBrotato(
        List<(ZipArchiveEntry Entry, string Norm)> entries,
        string depotFolder,
        CancellationToken cancel)
    {
        var pckMatch = entries.FirstOrDefault(e =>
            string.Equals(System.IO.Path.GetFileName(e.Norm), "Brotato.pck", StringComparison.OrdinalIgnoreCase));
        if (pckMatch.Entry == null)
        {
            return (false, "压缩包中未找到 Brotato.pck。请将电脑 Steam 目录下完整的 Brotato 文件夹打包为 ZIP 后重试。", 0, []);
        }
        if (pckMatch.Entry.Length < 88)
        {
            return (false, "压缩包中的 Brotato.pck 为空或已截断损坏，已拒绝替换现有游戏目录。", 0, []);
        }

        string rootPrefix = GetParentPrefix(pckMatch.Norm);
        var resolved = new List<(ZipArchiveEntry Entry, string TargetRelative)>();
        var dlcPacks = new List<string>();

        foreach (var (entry, norm) in entries)
        {
            string rel = StripPrefix(norm, rootPrefix);
            string fileName = System.IO.Path.GetFileName(norm);
            if (rootPrefix.Length == 0 || norm.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                if (rel.Length == 0) continue;
                resolved.Add((entry, rel));
                if (fileName.EndsWith(".pck", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(fileName, "Brotato.pck", StringComparison.OrdinalIgnoreCase))
                {
                    dlcPacks.Add(fileName);
                }
            }
            else if (fileName.EndsWith(".pck", StringComparison.OrdinalIgnoreCase) &&
                     (fileName.Contains("Abyssal", StringComparison.OrdinalIgnoreCase) ||
                      fileName.Contains("dlc", StringComparison.OrdinalIgnoreCase) ||
                      fileName.Contains("Brotato", StringComparison.OrdinalIgnoreCase)))
            {
                resolved.Add((entry, fileName));
                if (!string.Equals(fileName, "Brotato.pck", StringComparison.OrdinalIgnoreCase))
                    dlcPacks.Add(fileName);
            }
        }

        var distinctDlc = dlcPacks.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        ExtractAtomically(resolved, depotFolder, cancel, dir =>
        {
            string basePck = System.IO.Path.Combine(dir, "Brotato.pck");
            if (!HasValidGodotPackHeader(basePck, expectedMajor: 3))
                throw new System.IO.InvalidDataException("Brotato.pck 非有效的 Godot 3.5 (GDPC) 资源包，已拒绝替换现有目录。");
            foreach (string pck in System.IO.Directory.EnumerateFiles(dir, "*.pck", System.IO.SearchOption.AllDirectories))
            {
                if (!HasValidGodotPackHeader(pck, expectedMajor: 3))
                    throw new System.IO.InvalidDataException($"压缩包内包含损坏的扩展资源包（{System.IO.Path.GetFileName(pck)}），已拒绝导入。");
            }
        }, preserveExistingValidatedBrotatoDlcs: true);
        if (System.IO.Directory.Exists(depotFolder))
        {
            foreach (string existingPck in System.IO.Directory.EnumerateFiles(depotFolder, "*.pck", System.IO.SearchOption.AllDirectories))
            {
                string fn = System.IO.Path.GetFileName(existingPck);
                if (!string.Equals(fn, "Brotato.pck", StringComparison.OrdinalIgnoreCase) &&
                    !distinctDlc.Contains(fn, StringComparer.OrdinalIgnoreCase) &&
                    HasValidGodotPackHeader(existingPck, expectedMajor: 3))
                {
                    distinctDlc.Add(fn);
                }
            }
            distinctDlc.Sort(StringComparer.OrdinalIgnoreCase);
        }
        string dlcSuffix = distinctDlc.Count > 0 ? $"，并自动合入 {distinctDlc.Count} 个 DLC 扩展包" : "";
        return (true, $"已校验并导入《土豆兄弟》正版资源（共 {resolved.Count} 个文件{dlcSuffix}）。", resolved.Count, distinctDlc);
    }

    private static void ExtractAtomically(
        List<(ZipArchiveEntry Entry, string TargetRelative)> resolved,
        string destinationFolder,
        CancellationToken cancel,
        Action<string>? validateDirectory = null,
        bool preserveExistingValidatedBrotatoDlcs = false)
    {
        string staging = destinationFolder.TrimEnd(System.IO.Path.DirectorySeparatorChar) + ".import-staging";
        if (System.IO.Directory.Exists(staging)) System.IO.Directory.Delete(staging, recursive: true);
        System.IO.Directory.CreateDirectory(staging);

        try
        {
            string rootFull = System.IO.Path.GetFullPath(staging) + System.IO.Path.DirectorySeparatorChar;
            foreach (var (entry, rel) in resolved)
            {
                cancel.ThrowIfCancellationRequested();
                string dest = System.IO.Path.GetFullPath(System.IO.Path.Combine(staging, rel));
                if (!dest.StartsWith(rootFull, StringComparison.Ordinal))
                    throw new System.IO.InvalidDataException("压缩包路径越界，已拒绝导入。");
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest)!);
                entry.ExtractToFile(dest, overwrite: true);
            }

            if (preserveExistingValidatedBrotatoDlcs && System.IO.Directory.Exists(destinationFolder))
            {
                var stagedPckNames = new HashSet<string>(
                    System.IO.Directory.EnumerateFiles(staging, "*.pck", System.IO.SearchOption.AllDirectories)
                        .Select(f => System.IO.Path.GetFileName(f)),
                    StringComparer.OrdinalIgnoreCase);
                foreach (string existingPck in System.IO.Directory.EnumerateFiles(destinationFolder, "*.pck", System.IO.SearchOption.AllDirectories))
                {
                    string fn = System.IO.Path.GetFileName(existingPck);
                    if (string.Equals(fn, "Brotato.pck", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!stagedPckNames.Contains(fn) && HasValidGodotPackHeader(existingPck, expectedMajor: 3))
                    {
                        string relExisting = System.IO.Path.GetRelativePath(destinationFolder, existingPck);
                        string stagedCopy = System.IO.Path.GetFullPath(System.IO.Path.Combine(staging, relExisting));
                        if (stagedCopy.StartsWith(rootFull, StringComparison.Ordinal) && !System.IO.File.Exists(stagedCopy))
                        {
                            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(stagedCopy)!);
                            System.IO.File.Copy(existingPck, stagedCopy, overwrite: false);
                            stagedPckNames.Add(fn);
                        }
                    }
                }
            }

            // Validate extracted staging directory BEFORE touching destinationFolder!
            validateDirectory?.Invoke(staging);

            string? parent = System.IO.Path.GetDirectoryName(destinationFolder);
            if (!string.IsNullOrEmpty(parent)) System.IO.Directory.CreateDirectory(parent);
            string rollback = destinationFolder.TrimEnd(System.IO.Path.DirectorySeparatorChar) + ".import-rollback";
            if (System.IO.Directory.Exists(rollback)) System.IO.Directory.Delete(rollback, recursive: true);
            bool hadExisting = System.IO.Directory.Exists(destinationFolder);
            if (hadExisting) System.IO.Directory.Move(destinationFolder, rollback);
            try
            {
                System.IO.Directory.Move(staging, destinationFolder);
                // Keep rollback alive until post-swap verification also succeeds!
                validateDirectory?.Invoke(destinationFolder);
            }
            catch
            {
                if (System.IO.Directory.Exists(destinationFolder))
                {
                    try { System.IO.Directory.Delete(destinationFolder, recursive: true); } catch { }
                }
                if (hadExisting && System.IO.Directory.Exists(rollback) && !System.IO.Directory.Exists(destinationFolder))
                    System.IO.Directory.Move(rollback, destinationFolder);
                throw;
            }
            if (System.IO.Directory.Exists(rollback)) System.IO.Directory.Delete(rollback, recursive: true);
            DeviceStorage.ExcludeFromBackup(destinationFolder);
        }
        catch
        {
            try { if (System.IO.Directory.Exists(staging)) System.IO.Directory.Delete(staging, recursive: true); } catch { }
            throw;
        }
    }

    internal static bool HasValidPeHeader(string path)
    {
        try
        {
            var fi = new System.IO.FileInfo(path);
            if (!fi.Exists || fi.Length < 64) return false;
            Span<byte> hdr = stackalloc byte[2];
            using var fs = System.IO.File.OpenRead(path);
            return fs.Read(hdr) == 2 && hdr[0] == 0x4D && hdr[1] == 0x5A;
        }
        catch
        {
            return false;
        }
    }

    private static bool ReadExactBytes(System.IO.Stream stream, Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = stream.Read(buffer[total..]);
            if (n <= 0) return false;
            total += n;
        }
        return true;
    }

    internal static bool HasValidGodotPackHeader(string path, int expectedMajor)
    {
        try
        {
            var fi = new System.IO.FileInfo(path);
            long fileLen = fi.Length;
            if (!fi.Exists || fileLen < 88) return false;
            using var fs = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read, bufferSize: 32768);
            Span<byte> hdr = stackalloc byte[88];
            if (!ReadExactBytes(fs, hdr)) return false;
            uint magic = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(hdr[..4]);
            if (magic != 0x43504447u) return false;
            int fmtVer = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(hdr.Slice(4, 4));
            int major = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(hdr.Slice(8, 4));
            if (major != expectedMajor) return false;

            if (fmtVer <= 1)
            {
                int entryCount = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(hdr.Slice(84, 4));
                if (entryCount < 0 || entryCount > 500_000) return false;
                long pos = 88L;
                Span<byte> lenBuf = stackalloc byte[4];
                Span<byte> tailBuf = stackalloc byte[32];
                for (int i = 0; i < entryCount; i++)
                {
                    if (pos + 4L > fileLen || !ReadExactBytes(fs, lenBuf)) return false;
                    int pathLen = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
                    if (pathLen <= 0 || pathLen > 16384 || pos + 36L + pathLen > fileLen) return false;
                    if (fs.Seek(pathLen, System.IO.SeekOrigin.Current) != pos + 4L + pathLen) return false;
                    if (!ReadExactBytes(fs, tailBuf)) return false;
                    long entryOffset = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(tailBuf[..8]);
                    long entrySize = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(tailBuf.Slice(8, 8));
                    if (entryOffset < 0L || entrySize < 0L || entryOffset > fileLen || entrySize > fileLen - entryOffset)
                        return false;
                    pos += 36L + pathLen;
                }
                return true;
            }

            long fileBase = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(hdr.Slice(24, 8));
            long dirOffset = fmtVer >= 3 ? System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(hdr.Slice(32, 8)) : 0L;
            if (fileBase < 0L || fileBase > fileLen || dirOffset < 0L || (dirOffset > 0L && dirOffset + 4L > fileLen))
                return false;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string? NormalizeArchivePath(string raw)
    {
        string norm = raw.Replace('\\', '/').TrimStart('/');
        if (norm.Length == 0 || norm.Contains(':') || norm.Contains('\0')) return null;
        string[] parts = norm.Split('/');
        if (parts.Any(p => p is ".." or "." or "")) return null;
        return norm;
    }

    private static string GetParentPrefix(string normPath)
    {
        int slash = normPath.LastIndexOf('/');
        return slash >= 0 ? normPath[..(slash + 1)] : "";
    }

    private static string StripPrefix(string normPath, string prefix) =>
        prefix.Length > 0 && normPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? normPath[prefix.Length..]
            : normPath;
}

public static class SteaMuxExternalLinks
{
    public static void OpenSteamStore(uint appId) => AppAbout.RequestAppStorePage(appId);

    public static void OpenNexusMods(uint appId) => AppAbout.RequestNexusModsPage(appId);

    public static void OpenReleases() => AppAbout.RequestReleasesPage();
}
