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
    Color AccentColor,
    bool IosEngineReady,
    string? PlatformBadge);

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
            if (root.TryGetProperty("lastSelectedAppId", out var a) && a.TryGetUInt32(out uint aid))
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
                ["lastSelectedAppId"] = LastSelectedAppId,
            };
            string path = System.IO.Path.Combine(launcherFolder, FileName);
            string tmp = path + ".partial";
            System.IO.File.WriteAllText(tmp, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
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
    public static readonly IReadOnlyList<SteaMuxGameEntry> Games =
    [
        new(2868840, "杀戮尖塔 2", "Slay the Spire 2", "卡牌构筑 · Roguelike", "2.4 GB", new Color("2ecc8f"), true, null),
        new(413150, "星露谷物语", "Stardew Valley", "农场模拟 · 角色扮演", "680 MB", new Color("34d399"), false, "即将支持"),
        new(2868860, "卡牌生存：奇幻森林", "Card Survival: Fantasy Forest", "硬核生存 · 卡牌模拟", "1.1 GB", new Color("38bdf8"), false, "即将支持"),
        new(1942280, "土豆兄弟", "Brotato", "竞技场射击 · 轻度肉鸽", "260 MB", new Color("a78bfa"), false, "即将支持"),
        new(322330, "饥荒联机版", "Don't Starve Together", "多人联机 · 荒野生存", "3.2 GB", new Color("f59e0b"), false, "安卓专享"),
    ];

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
/// Loads official Steam Store 2:3 posters and hero banners via SteamHttpClient (steamstatic.com is whitelisted)
/// and caches them in user://launcher/steamux-art/ for instant cold startup.
/// </summary>
public sealed class SteaMuxArtCache
{
    private readonly string _cacheFolder;
    private readonly Dictionary<string, Texture2D> _memory = new(StringComparer.Ordinal);
    private readonly HashSet<string> _inflight = new(StringComparer.Ordinal);

    public SteaMuxArtCache(string launcherFolder)
    {
        _cacheFolder = System.IO.Path.Combine(launcherFolder, "steamux-art");
        try { System.IO.Directory.CreateDirectory(_cacheFolder); } catch { }
    }

    public Texture2D? TryGetOrFetch(uint appId, bool hero, Action onLoaded)
    {
        string key = $"{appId}_{(hero ? "hero" : "poster")}";
        if (_memory.TryGetValue(key, out var cached)) return cached;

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

        if (_inflight.Add(key))
        {
            FetchAsync(appId, hero, key, diskPath, onLoaded).FireAndForget("Steam art " + key);
        }
        return null;
    }

    private async Task FetchAsync(uint appId, bool hero, string key, string diskPath, Action onLoaded)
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
                _inflight.Remove(key);
                if (bytes != null)
                {
                    var img = new Image();
                    if (img.LoadJpgFromBuffer(bytes) == Error.Ok)
                    {
                        _memory[key] = ImageTexture.CreateFromImage(img);
                        onLoaded();
                    }
                }
            }).CallDeferred();
        }
    }

    private static Texture2D? DecodeJpg(string path)
    {
        try
        {
            byte[] bytes = System.IO.File.ReadAllBytes(path);
            var img = new Image();
            return img.LoadJpgFromBuffer(bytes) == Error.Ok ? ImageTexture.CreateFromImage(img) : null;
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>
/// Imports a user-provided Steam game ZIP archive into Documents/game using GameLayout.Files
/// without hardcoding any game assembly name.
/// </summary>
public static class SteaMuxGameZipImporter
{
    public static (bool Ok, string Message, int ExtractedCount) ImportArchive(string archivePath, string gameFolder, CancellationToken cancel)
    {
        using var zip = ZipFile.OpenRead(archivePath);
        var entries = zip.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name))
            .Select(e => (Entry: e, Norm: e.FullName.Replace('\\', '/').TrimStart('/')))
            .ToList();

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
                    return (false, $"压缩包中缺少正版游戏文件：{fileName}。请将电脑 Steam 目录下的完整游戏文件夹打包为 ZIP 后重试。", 0);
                continue;
            }
            resolved.Add((match.Entry, spec.GamePath));
        }

        string staging = gameFolder.TrimEnd(System.IO.Path.DirectorySeparatorChar) + ".import-staging";
        if (System.IO.Directory.Exists(staging)) System.IO.Directory.Delete(staging, recursive: true);
        System.IO.Directory.CreateDirectory(staging);

        try
        {
            foreach (var (entry, rel) in resolved)
            {
                cancel.ThrowIfCancellationRequested();
                string dest = System.IO.Path.GetFullPath(System.IO.Path.Combine(staging, rel));
                string rootFull = System.IO.Path.GetFullPath(staging) + System.IO.Path.DirectorySeparatorChar;
                if (!dest.StartsWith(rootFull, StringComparison.Ordinal))
                    throw new System.IO.InvalidDataException("压缩包路径越界，已拒绝导入。");
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest)!);
                entry.ExtractToFile(dest, overwrite: true);
            }

            if (System.IO.Directory.Exists(gameFolder)) System.IO.Directory.Delete(gameFolder, recursive: true);
            System.IO.Directory.Move(staging, gameFolder);
            DeviceStorage.ExcludeFromBackup(gameFolder);
            return (true, $"已校验并导入 {resolved.Count} 个正版游戏核心文件。", resolved.Count);
        }
        catch
        {
            try { if (System.IO.Directory.Exists(staging)) System.IO.Directory.Delete(staging, recursive: true); } catch { }
            throw;
        }
    }
}

public static unsafe class SteaMuxExternalLinks
{
    private static readonly delegate* unmanaged<uint, int> AppStoreFn =
        (delegate* unmanaged<uint, int>)NativeExports.Find("sts2_request_app_store_page");
    private static readonly delegate* unmanaged<uint, int> NexusFn =
        (delegate* unmanaged<uint, int>)NativeExports.Find("sts2_request_nexus_mods_page");
    private static readonly delegate* unmanaged<int> FallbackStoreFn =
        (delegate* unmanaged<int>)NativeExports.Find("sts2_request_store_page");

    public static void OpenSteamStore(uint appId)
    {
        if (AppStoreFn != null) { AppStoreFn(appId); return; }
        if (FallbackStoreFn != null) FallbackStoreFn();
    }

    public static void OpenNexusMods(uint appId)
    {
        if (NexusFn != null) NexusFn(appId);
    }
}
