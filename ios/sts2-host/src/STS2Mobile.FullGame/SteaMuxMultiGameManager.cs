using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using SteamKit2;
using STS2Mobile.Launcher;
using STS2Mobile.Platform;
using STS2Mobile.Steam.Depot;
using STS2Mobile.Steam.Workshop;

namespace STS2Mobile.FullGame;

public sealed record SteaMuxInstalledGameMeta(
    uint AppId,
    string Branch,
    uint BuildId,
    uint BaseDepotId,
    ulong BaseManifestId,
    string VersionLabel,
    DateTimeOffset InstalledAtUtc,
    long TotalBytes,
    string Source,
    IReadOnlyDictionary<uint, ulong> DlcManifests);

public sealed record SteaMuxMergedDlcItem(
    uint DlcAppId,
    uint DepotId,
    ulong ManifestId,
    IReadOnlyList<string> Files);

public sealed record SteaMuxMergedDlcSummary(
    uint AppId,
    int MergedDlcCount,
    DateTimeOffset MergedAtUtc,
    IReadOnlyList<SteaMuxMergedDlcItem> Dlcs,
    IReadOnlyList<string> AllMergedFiles)
{
    public static SteaMuxMergedDlcSummary Empty(uint appId) =>
        new(appId, 0, DateTimeOffset.MinValue, [], []);
}

public sealed record SteaMuxUnifiedModItem(
    string Id,
    string Name,
    string SourceLabel,
    string VersionLabel,
    bool On,
    string? IssueWarning,
    ulong? WorkshopItemId);

public sealed record SteaMuxBackupSlot(
    string Id,
    bool IsManual,
    DateTimeOffset CreatedUtc,
    int Files,
    long TotalBytes,
    SaveBackupEntry? NativeEntry = null);

public sealed record SteaMuxSaveZipInspection(
    uint AppId,
    string ArchivePath,
    int Files,
    int Profiles,
    long UncompressedBytes,
    bool HasModded);

public sealed record SteaMuxUpdatePlan(
    uint AppId,
    bool GameHasUpdate,
    string CurrentGameVersion,
    string TargetGameVersion,
    long EstimatedGameBytes,
    BranchBuild? TargetGameBuild,
    int PendingDlcChanges,
    IReadOnlyList<WorkshopDownload> ModUpdates);

/// <summary>
/// Isolated multi-game storage, real SteamKit2 chunk-verified depot downloader, automatic owned Multi-DLC merger,
/// 10-slot local save backup/ZIP manager, and Workshop / Nexus Mod manager for open-source engine titles
/// (413150 Stardew Valley &amp; 1942280 Brotato) under Documents/games/&lt;appId&gt;/.
/// </summary>
public sealed class SteaMuxMultiGameManager
{
    private const string InstalledBuildFile = "installed-build.json";
    private const string MergedDlcsFile = "steamux-merged-dlcs.json";
    private const string ModsSettingsFile = "mods-settings.json";
    private const int MaxBackupSlots = 10;

    private readonly string _gamesRoot;

    public SteaMuxMultiGameManager(string userRootOnDisk)
    {
        _gamesRoot = System.IO.Path.Combine(userRootOnDisk, "games");
    }

    public string GetGameRoot(uint appId) =>
        System.IO.Path.Combine(_gamesRoot, appId.ToString(CultureInfo.InvariantCulture));

    public string GetDepotFolder(uint appId) =>
        System.IO.Path.Combine(GetGameRoot(appId), "depot");

    public string GetSavesFolder(uint appId, bool modded) =>
        System.IO.Path.Combine(GetGameRoot(appId), "saves", modded ? "modded" : "standard");

    public string GetBackupsFolder(uint appId) =>
        System.IO.Path.Combine(GetGameRoot(appId), "backups");

    public string GetModsFolder(uint appId) =>
        System.IO.Path.Combine(GetGameRoot(appId), "mods");

    public void EnsureIsolatedFolders(uint appId)
    {
        string root = GetGameRoot(appId);
        System.IO.Directory.CreateDirectory(GetDepotFolder(appId));
        System.IO.Directory.CreateDirectory(GetSavesFolder(appId, modded: false));
        System.IO.Directory.CreateDirectory(GetSavesFolder(appId, modded: true));
        System.IO.Directory.CreateDirectory(GetBackupsFolder(appId));
        System.IO.Directory.CreateDirectory(GetModsFolder(appId));
        DeviceStorage.ExcludeFromBackup(root);
    }

    public bool IsInstalled(uint appId)
    {
        string depot = GetDepotFolder(appId);
        if (!System.IO.Directory.Exists(depot)) return false;
        if (ReadInstalledMeta(appId) == null) return false;

        if (appId == 413150)
            return System.IO.File.Exists(System.IO.Path.Combine(depot, "Stardew Valley.dll"));
        if (appId == 1942280)
            return System.IO.File.Exists(System.IO.Path.Combine(depot, "Brotato.pck"));

        return System.IO.Directory.EnumerateFiles(depot, "*", System.IO.SearchOption.AllDirectories).Any();
    }

    public bool HasPartialDownload(uint appId)
    {
        if (IsInstalled(appId)) return false;
        string depot = GetDepotFolder(appId);
        if (!System.IO.Directory.Exists(depot)) return false;
        return System.IO.Directory.EnumerateFiles(depot, "*" + DepotDownload.PartialSuffix, System.IO.SearchOption.AllDirectories).Any();
    }

    public long TotalUsedBytes()
    {
        if (!System.IO.Directory.Exists(_gamesRoot)) return 0;
        return SumDirectoryBytes(_gamesRoot);
    }

    public SteaMuxInstalledGameMeta? ReadInstalledMeta(uint appId)
    {
        string path = System.IO.Path.Combine(GetGameRoot(appId), InstalledBuildFile);
        if (!System.IO.File.Exists(path)) return null;
        try
        {
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(path));
            var r = doc.RootElement;
            string branch = r.TryGetProperty("branch", out var b) ? b.GetString() ?? "public" : "public";
            uint buildId = r.TryGetProperty("buildId", out var bi) && bi.TryGetUInt32(out uint bu) ? bu : 0;
            uint baseDepot = r.TryGetProperty("baseDepotId", out var bd) && bd.TryGetUInt32(out uint bdu) ? bdu : appId + 1;
            ulong baseManifest = r.TryGetProperty("baseManifestId", out var bm) && ulong.TryParse(bm.GetString(), CultureInfo.InvariantCulture, out ulong bmu) ? bmu : 0;
            string ver = r.TryGetProperty("versionLabel", out var vl) ? vl.GetString() ?? "已就绪" : "已就绪";
            DateTimeOffset at = r.TryGetProperty("installedAtUtc", out var ia) && DateTimeOffset.TryParse(ia.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto)
                ? dto : DateTimeOffset.UtcNow;
            long totalBytes = r.TryGetProperty("totalBytes", out var tb) && tb.TryGetInt64(out long tbi) ? tbi : 0;
            string src = r.TryGetProperty("source", out var s) ? s.GetString() ?? "steam" : "steam";

            var dlcMap = new Dictionary<uint, ulong>();
            if (r.TryGetProperty("dlcManifests", out var dm) && dm.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in dm.EnumerateObject())
                {
                    if (uint.TryParse(prop.Name, CultureInfo.InvariantCulture, out uint did) &&
                        ulong.TryParse(prop.Value.GetString(), CultureInfo.InvariantCulture, out ulong mid))
                    {
                        dlcMap[did] = mid;
                    }
                }
            }

            return new SteaMuxInstalledGameMeta(appId, branch, buildId, baseDepot, baseManifest, ver, at, totalBytes, src, dlcMap);
        }
        catch
        {
            return null;
        }
    }

    public SteaMuxMergedDlcSummary ReadMergedDlcs(uint appId)
    {
        string path = System.IO.Path.Combine(GetGameRoot(appId), MergedDlcsFile);
        if (!System.IO.File.Exists(path)) return SteaMuxMergedDlcSummary.Empty(appId);
        try
        {
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(path));
            var r = doc.RootElement;
            int count = r.TryGetProperty("mergedDlcCount", out var mc) && mc.TryGetInt32(out int mci) ? mci : 0;
            DateTimeOffset mergedAt = r.TryGetProperty("mergedAtUtc", out var ma) && DateTimeOffset.TryParse(ma.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto)
                ? dto : DateTimeOffset.UtcNow;

            var dlcs = new List<SteaMuxMergedDlcItem>();
            var allFiles = new List<string>();
            if (r.TryGetProperty("dlcs", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in arr.EnumerateArray())
                {
                    uint dlcApp = el.TryGetProperty("dlcAppId", out var da) && da.TryGetUInt32(out uint dau) ? dau : 0;
                    uint depotId = el.TryGetProperty("depotId", out var di) && di.TryGetUInt32(out uint diu) ? diu : 0;
                    ulong manId = el.TryGetProperty("manifestId", out var mi) && ulong.TryParse(mi.GetString(), CultureInfo.InvariantCulture, out ulong miu) ? miu : 0;
                    var files = new List<string>();
                    if (el.TryGetProperty("files", out var fa) && fa.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var f in fa.EnumerateArray())
                        {
                            if (f.GetString() is { Length: > 0 } fn)
                            {
                                files.Add(fn);
                                allFiles.Add(fn);
                            }
                        }
                    }
                    dlcs.Add(new SteaMuxMergedDlcItem(dlcApp, depotId, manId, files));
                }
            }

            return new SteaMuxMergedDlcSummary(
                appId,
                Math.Max(count, dlcs.Count),
                mergedAt,
                dlcs,
                allFiles.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        }
        catch
        {
            return SteaMuxMergedDlcSummary.Empty(appId);
        }
    }

    /// <summary>
    /// Downloads the base Steam depot AND discovers/merges all owned DLC depots directly into Documents/games/&lt;appId&gt;/depot/
    /// using chunk-verified resumable DepotDownload.
    /// </summary>
    public async Task<SteaMuxMergedDlcSummary> DownloadFromSteamAsync(
        SteamLoginSession login,
        SteaMuxGameEntry entry,
        string? forceBranch,
        Action<double, string, string> onProgress,
        CancellationToken ct)
    {
        EnsureIsolatedFolders(entry.AppId);
        string depotFolder = GetDepotFolder(entry.AppId);

        onProgress(0.02, "正在核验 Steam 入库", $"正在确认账号拥有《{entry.TitleZh}》...");
        await login.ConnectAndVerifyAppAsync(entry.AppId, ct).ConfigureAwait(false);

        onProgress(0.04, "正在获取游戏与 DLC 清单", "正在读取 Steam PICS 仓库构建信息...");
        var depotsKv = await SteamBuilds.ReadDepotsAsync(login.Connection, entry.AppId, ct).ConfigureAwait(false);

        string branch = !string.IsNullOrWhiteSpace(forceBranch)
            ? forceBranch
            : (ReadInstalledMeta(entry.AppId)?.Branch is { Length: > 0 } prevBranch ? prevBranch : "public");

        var (baseDepotId, baseBuild) = await ResolveBaseDepotAndBuildAsync(login, entry, depotsKv, branch, ct).ConfigureAwait(false);
        var ownedDlcs = await SteamBuilds.DiscoverOwnedDlcDepotsAsync(
            login.Connection,
            entry.AppId,
            baseDepotId,
            depotsKv,
            branch,
            ct).ConfigureAwait(false);

        var openedDlcDepots = new List<(OwnedDlcDepot Info, SteamDepot Depot, List<DepotFile> Files, long Bytes)>();
        using var baseDepot = await SteamDepot.OpenAsync(
            login.Connection,
            entry.AppId,
            baseDepotId,
            baseBuild.ManifestId,
            branch,
            ct).ConfigureAwait(false);

        try
        {
            var baseFiles = MapManifestFiles(baseDepot.Manifest, depotFolder);
            long baseBytes = baseFiles.Sum(f => (long)f.Source.TotalSize);

            foreach (var dlc in ownedDlcs)
            {
                ct.ThrowIfCancellationRequested();
                var dlcDepot = await SteamDepot.OpenAsync(
                    login.Connection,
                    entry.AppId,
                    dlc.DepotId,
                    dlc.ManifestId,
                    dlc.Branch,
                    ct).ConfigureAwait(false);
                var dlcFiles = MapManifestFiles(dlcDepot.Manifest, depotFolder);
                long dlcBytes = dlcFiles.Sum(f => (long)f.Source.TotalSize);
                openedDlcDepots.Add((dlc, dlcDepot, dlcFiles, dlcBytes));
            }

            long grandTotal = Math.Max(1L, baseBytes + openedDlcDepots.Sum(d => d.Bytes));
            long freeBytes = DeviceStorage.FreeBytes(GetGameRoot(entry.AppId));
            if (freeBytes > 0 && freeBytes < grandTotal + (64L << 20))
            {
                throw new System.IO.IOException($"手机剩余存储空间不足：需要约 {AppStorage.FormatBytes(grandTotal)}。");
            }

            long completedPriorBytes = 0;
            int lastPct = -1;

            void ReportChunkProgress(long currentDepotDone, string titlePrefix, string suffixNote)
            {
                long doneAll = Math.Clamp(completedPriorBytes + currentDepotDone, 0L, grandTotal);
                int pct = (int)(doneAll * 100L / grandTotal);
                if (Interlocked.Exchange(ref lastPct, pct) == pct && pct is > 0 and < 100) return;
                double frac = 0.06 + 0.92 * (doneAll / (double)grandTotal);
                string detail = $"{AppStorage.FormatBytes(doneAll)} / {AppStorage.FormatBytes(grandTotal)}  ·  {suffixNote}";
                onProgress(frac, titlePrefix, detail);
            }

            string dlcPlanHint = openedDlcDepots.Count > 0
                ? $"含 {openedDlcDepots.Count} 个正版 DLC 自动合包"
                : "Steam 官方节点直连";

            await new DepotDownload(
                baseDepot,
                baseFiles,
                (done, _) => ReportChunkProgress(done, "正在下载游戏", dlcPlanHint)).RunAsync(ct).ConfigureAwait(false);

            completedPriorBytes += baseBytes;

            var mergedItems = new List<SteaMuxMergedDlcItem>();
            var dlcManifestMap = new Dictionary<uint, ulong>();

            for (int i = 0; i < openedDlcDepots.Count; i++)
            {
                var (dlcInfo, dlcDepot, dlcFiles, dlcBytes) = openedDlcDepots[i];
                lastPct = -1;
                string mergeHint = $"正在自动合并 DLC ({i + 1}/{openedDlcDepots.Count})";
                await new DepotDownload(
                    dlcDepot,
                    dlcFiles,
                    (done, _) => ReportChunkProgress(done, "正在合并正版 DLC", mergeHint)).RunAsync(ct).ConfigureAwait(false);

                completedPriorBytes += dlcBytes;
                dlcManifestMap[dlcInfo.DepotId] = dlcInfo.ManifestId;

                var relNames = dlcFiles
                    .Select(f => System.IO.Path.GetRelativePath(depotFolder, f.Path).Replace('\\', '/'))
                    .Order(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                mergedItems.Add(new SteaMuxMergedDlcItem(dlcInfo.DlcAppId, dlcInfo.DepotId, dlcInfo.ManifestId, relNames));
            }

            var mergedSummary = new SteaMuxMergedDlcSummary(
                entry.AppId,
                mergedItems.Count,
                DateTimeOffset.UtcNow,
                mergedItems,
                mergedItems.SelectMany(m => m.Files).Distinct(StringComparer.OrdinalIgnoreCase).ToList());

            WriteMergedDlcs(entry.AppId, mergedSummary);
            WriteInstalledMeta(new SteaMuxInstalledGameMeta(
                AppId: entry.AppId,
                Branch: branch,
                BuildId: baseBuild.BuildId,
                BaseDepotId: baseDepotId,
                BaseManifestId: baseBuild.ManifestId,
                VersionLabel: baseBuild.BuildId > 0 ? $"Build #{baseBuild.BuildId.ToString(CultureInfo.InvariantCulture)}" : "已就绪",
                InstalledAtUtc: DateTimeOffset.UtcNow,
                TotalBytes: grandTotal,
                Source: "steam",
                DlcManifests: dlcManifestMap));

            DeviceStorage.ExcludeFromBackup(GetGameRoot(entry.AppId));
            onProgress(1.0, "下载与合包完成", mergedSummary.MergedDlcCount > 0
                ? $"本体 + {mergedSummary.MergedDlcCount} 个正版 DLC 已就绪"
                : "正版游戏本体已就绪");
            return mergedSummary;
        }
        finally
        {
            foreach (var (_, dlcDepot, _, _) in openedDlcDepots)
            {
                try { dlcDepot.Dispose(); } catch { }
            }
        }
    }

    public (bool Ok, string Message, SteaMuxMergedDlcSummary MergedDlcs) ImportLocalGameZip(
        SteaMuxGameEntry entry,
        string archivePath,
        CancellationToken ct)
    {
        EnsureIsolatedFolders(entry.AppId);
        string depotFolder = GetDepotFolder(entry.AppId);
        var (ok, msg, _, mergedPacks) = SteaMuxGameZipImporter.ImportArchive(entry.AppId, archivePath, depotFolder, ct);
        if (!ok)
            return (false, msg, SteaMuxMergedDlcSummary.Empty(entry.AppId));

        long totalBytes = SumDirectoryBytes(depotFolder);
        var dlcItems = mergedPacks
            .Select((pack, idx) => new SteaMuxMergedDlcItem(0, (uint)(idx + 1), 0, [pack]))
            .ToList();
        var mergedSummary = new SteaMuxMergedDlcSummary(
            entry.AppId,
            dlcItems.Count,
            DateTimeOffset.UtcNow,
            dlcItems,
            mergedPacks.ToList());

        WriteMergedDlcs(entry.AppId, mergedSummary);
        WriteInstalledMeta(new SteaMuxInstalledGameMeta(
            AppId: entry.AppId,
            Branch: "public",
            BuildId: 0,
            BaseDepotId: entry.PrimaryDepotId,
            BaseManifestId: 0,
            VersionLabel: "本地正版包",
            InstalledAtUtc: DateTimeOffset.UtcNow,
            TotalBytes: totalBytes,
            Source: "zip",
            DlcManifests: new Dictionary<uint, ulong>()));

        DeviceStorage.ExcludeFromBackup(GetGameRoot(entry.AppId));
        return (true, msg, mergedSummary);
    }

    /// <summary>
    /// Packages the verified &amp; DLC-merged depot directory into a shareable archive for iOS Files / AirDrop.
    /// </summary>
    public string ExportMergedDepotArchive(SteaMuxGameEntry entry, CancellationToken ct)
    {
        string depotFolder = GetDepotFolder(entry.AppId);
        if (!System.IO.Directory.Exists(depotFolder))
            throw new System.IO.DirectoryNotFoundException("尚未找到已下载的游戏目录。");

        string outDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "steamux-exported-games");
        System.IO.Directory.CreateDirectory(outDir);
        string safeTitle = entry.TitleEn.Replace(' ', '-');
        string outZip = System.IO.Path.Combine(outDir, $"{safeTitle}-{entry.AppId}-Merged.zip");
        if (System.IO.File.Exists(outZip)) System.IO.File.Delete(outZip);

        using var archive = ZipFile.Open(outZip, ZipArchiveMode.Create);
        foreach (string file in System.IO.Directory.EnumerateFiles(depotFolder, "*", System.IO.SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            if (file.EndsWith(DepotDownload.PartialSuffix, StringComparison.OrdinalIgnoreCase)) continue;
            string rel = System.IO.Path.GetRelativePath(depotFolder, file).Replace('\\', '/');
            archive.CreateEntryFromFile(file, rel, CompressionLevel.Fastest);
        }
        return outZip;
    }

    // =========================================================================
    // Per-Game Local Saves, 10-Slot Backups & Save ZIP Import/Export
    // =========================================================================

    public (string StatusLine, string CardSubtitle, int BackupCount) ReadLocalSaveInfo(uint appId)
    {
        bool modsOn = IsModsMasterEnabled(appId);
        string modeTag = modsOn ? "Mod 存档" : "原版存档";
        string activeDir = GetSavesFolder(appId, modsOn);
        int backups = ListBackups(appId).Count;
        var merged = ReadMergedDlcs(appId);
        string dlcNote = merged.MergedDlcCount > 0 ? $" · 已合并 {merged.MergedDlcCount} 个 DLC" : "";

        if (System.IO.Directory.Exists(activeDir))
        {
            var files = System.IO.Directory.EnumerateFiles(activeDir, "*", System.IO.SearchOption.AllDirectories)
                .Select(f => new System.IO.FileInfo(f))
                .ToList();
            if (files.Count > 0)
            {
                DateTime newest = files.Max(f => f.LastWriteTime);
                return ($"已保存到手机 · {newest:HH:mm}{dlcNote}", $"{modeTag}  ·  {newest:MM-dd HH:mm}  ·  {files.Count} 个文件", backups);
            }
        }

        if (IsInstalled(appId))
            return ($"已保存到手机{dlcNote}", $"{modeTag}  ·  独立沙盒存储就绪", backups);

        return ($"手机本地独立存储", $"{modeTag}  ·  与原版互不覆盖", backups);
    }

    public IReadOnlyList<SteaMuxBackupSlot> ListBackups(uint appId)
    {
        string folder = GetBackupsFolder(appId);
        if (!System.IO.Directory.Exists(folder)) return [];

        var list = new List<SteaMuxBackupSlot>();
        foreach (string zipPath in System.IO.Directory.EnumerateFiles(folder, "*.zip"))
        {
            try
            {
                string metaPath = zipPath + ".json";
                var fi = new System.IO.FileInfo(zipPath);
                string id = System.IO.Path.GetFileNameWithoutExtension(zipPath);
                bool manual = id.EndsWith("-manual", StringComparison.OrdinalIgnoreCase);
                DateTimeOffset created = fi.CreationTimeUtc;
                int fileCount = 1;
                long totalBytes = fi.Length;

                if (System.IO.File.Exists(metaPath))
                {
                    using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(metaPath));
                    var r = doc.RootElement;
                    if (r.TryGetProperty("manual", out var m) && m.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        manual = m.GetBoolean();
                    if (r.TryGetProperty("createdUtc", out var c) && DateTimeOffset.TryParse(c.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
                        created = dto;
                    if (r.TryGetProperty("files", out var fc) && fc.TryGetInt32(out int fci))
                        fileCount = fci;
                    if (r.TryGetProperty("totalBytes", out var tb) && tb.TryGetInt64(out long tbi))
                        totalBytes = tbi;
                }

                list.Add(new SteaMuxBackupSlot(id, manual, created, fileCount, totalBytes));
            }
            catch { }
        }

        return list.OrderByDescending(b => b.CreatedUtc).Take(MaxBackupSlots).ToList();
    }

    public SteaMuxBackupSlot? CreateBackup(uint appId, bool manual)
    {
        EnsureIsolatedFolders(appId);
        string savesRoot = System.IO.Path.Combine(GetGameRoot(appId), "saves");
        var allFiles = System.IO.Directory.Exists(savesRoot)
            ? System.IO.Directory.EnumerateFiles(savesRoot, "*", System.IO.SearchOption.AllDirectories).ToList()
            : [];
        if (allFiles.Count == 0) return null;

        DateTimeOffset now = DateTimeOffset.UtcNow;
        string id = $"{now:yyyyMMdd-HHmmssfff}-{(manual ? "manual" : "auto")}";
        string zipPath = System.IO.Path.Combine(GetBackupsFolder(appId), id + ".zip");
        long rawBytes = 0;

        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            foreach (string file in allFiles)
            {
                rawBytes += new System.IO.FileInfo(file).Length;
                string rel = System.IO.Path.GetRelativePath(savesRoot, file).Replace('\\', '/');
                zip.CreateEntryFromFile(file, rel, CompressionLevel.Optimal);
            }
        }

        var meta = new JsonObject
        {
            ["id"] = id,
            ["manual"] = manual,
            ["createdUtc"] = now.ToString("O", CultureInfo.InvariantCulture),
            ["files"] = allFiles.Count,
            ["totalBytes"] = rawBytes,
        };
        System.IO.File.WriteAllText(zipPath + ".json", meta.ToJsonString() + "\n");

        PruneOldBackups(appId);
        return new SteaMuxBackupSlot(id, manual, now, allFiles.Count, rawBytes);
    }

    public int RestoreBackup(uint appId, string backupId)
    {
        string zipPath = System.IO.Path.Combine(GetBackupsFolder(appId), backupId + ".zip");
        if (!System.IO.File.Exists(zipPath))
            throw new System.IO.FileNotFoundException("未找到该历史备份档位。");

        // Always snapshot current progress before replacing
        CreateBackup(appId, manual: false);

        string savesRoot = System.IO.Path.Combine(GetGameRoot(appId), "saves");
        string staging = savesRoot + ".restore-staging";
        if (System.IO.Directory.Exists(staging)) System.IO.Directory.Delete(staging, recursive: true);
        System.IO.Directory.CreateDirectory(System.IO.Path.Combine(staging, "standard"));
        System.IO.Directory.CreateDirectory(System.IO.Path.Combine(staging, "modded"));

        int count = 0;
        string rootFull = System.IO.Path.GetFullPath(staging) + System.IO.Path.DirectorySeparatorChar;
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            foreach (var entry in zip.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                string norm = entry.FullName.Replace('\\', '/').TrimStart('/');
                string dest = System.IO.Path.GetFullPath(System.IO.Path.Combine(staging, norm));
                if (!dest.StartsWith(rootFull, StringComparison.Ordinal))
                    throw new System.IO.InvalidDataException("备份压缩包路径非法。");
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest)!);
                entry.ExtractToFile(dest, overwrite: true);
                count++;
            }
        }

        if (System.IO.Directory.Exists(savesRoot)) System.IO.Directory.Delete(savesRoot, recursive: true);
        System.IO.Directory.Move(staging, savesRoot);
        return count;
    }

    public SteaMuxSaveZipInspection InspectSaveZip(uint appId, string archivePath)
    {
        using var zip = ZipFile.OpenRead(archivePath);
        int files = 0;
        long bytes = 0;
        bool hasModded = false;
        var topFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            string norm = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (norm.Length == 0 || norm.Contains("..", StringComparison.Ordinal) || norm.Contains(':'))
                throw new System.IO.InvalidDataException("存档压缩包包含不安全的相对路径。");
            files++;
            bytes += entry.Length;
            if (norm.StartsWith("modded/", StringComparison.OrdinalIgnoreCase)) hasModded = true;
            int slash = norm.IndexOf('/');
            if (slash > 0) topFolders.Add(norm[..slash]);
        }

        if (files == 0)
            throw new System.IO.InvalidDataException("所选存档压缩包内没有任何文件。");

        return new SteaMuxSaveZipInspection(appId, archivePath, files, Math.Max(1, topFolders.Count), bytes, hasModded);
    }

    public int ImportSaveZip(uint appId, string archivePath)
    {
        EnsureIsolatedFolders(appId);
        CreateBackup(appId, manual: false);

        bool targetModded = IsModsMasterEnabled(appId);
        string savesRoot = System.IO.Path.Combine(GetGameRoot(appId), "saves");
        string activeTarget = GetSavesFolder(appId, targetModded);

        using var zip = ZipFile.OpenRead(archivePath);
        var validEntries = zip.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name))
            .Select(e => (Entry: e, Norm: e.FullName.Replace('\\', '/').TrimStart('/')))
            .ToList();

        bool structured = validEntries.Any(e =>
            e.Norm.StartsWith("standard/", StringComparison.OrdinalIgnoreCase) ||
            e.Norm.StartsWith("modded/", StringComparison.OrdinalIgnoreCase));

        string baseDest = structured ? savesRoot : activeTarget;
        string baseFull = System.IO.Path.GetFullPath(baseDest) + System.IO.Path.DirectorySeparatorChar;
        int imported = 0;

        foreach (var (entry, norm) in validEntries)
        {
            if (norm.Contains("..", StringComparison.Ordinal) || norm.Contains(':'))
                throw new System.IO.InvalidDataException("存档路径越界，已拒绝导入。");
            string dest = System.IO.Path.GetFullPath(System.IO.Path.Combine(baseDest, norm));
            if (!dest.StartsWith(baseFull, StringComparison.Ordinal))
                throw new System.IO.InvalidDataException("存档路径越界，已拒绝导入。");
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest, overwrite: true);
            imported++;
        }

        return imported;
    }

    public string? ExportSavesZip(SteaMuxGameEntry entry)
    {
        string savesRoot = System.IO.Path.Combine(GetGameRoot(entry.AppId), "saves");
        if (!System.IO.Directory.Exists(savesRoot)) return null;
        var allFiles = System.IO.Directory.EnumerateFiles(savesRoot, "*", System.IO.SearchOption.AllDirectories).ToList();
        if (allFiles.Count == 0) return null;

        string outDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "shared-saves");
        System.IO.Directory.CreateDirectory(outDir);
        string safeTitle = entry.TitleEn.Replace(' ', '-');
        string outPath = System.IO.Path.Combine(outDir, $"{safeTitle}-Saves-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        if (System.IO.File.Exists(outPath)) System.IO.File.Delete(outPath);

        using var zip = ZipFile.Open(outPath, ZipArchiveMode.Create);
        foreach (string f in allFiles)
        {
            string rel = System.IO.Path.GetRelativePath(savesRoot, f).Replace('\\', '/');
            zip.CreateEntryFromFile(f, rel, CompressionLevel.Optimal);
        }
        return outPath;
    }

    private void PruneOldBackups(uint appId)
    {
        string folder = GetBackupsFolder(appId);
        if (!System.IO.Directory.Exists(folder)) return;
        var zips = System.IO.Directory.EnumerateFiles(folder, "*.zip")
            .Select(p => new System.IO.FileInfo(p))
            .OrderByDescending(f => f.CreationTimeUtc)
            .ToList();
        for (int i = MaxBackupSlots; i < zips.Count; i++)
        {
            try
            {
                zips[i].Delete();
                string meta = zips[i].FullName + ".json";
                if (System.IO.File.Exists(meta)) System.IO.File.Delete(meta);
            }
            catch { }
        }
    }

    // =========================================================================
    // Per-Game Mods (SMAPI / Brotato ModLoader / Workshop) & One-Tap Updates
    // =========================================================================

    public bool IsModsMasterEnabled(uint appId) => LoadModsSettings(appId).MasterEnabled;

    public void SetModsMasterEnabled(uint appId, bool enabled)
    {
        var state = LoadModsSettings(appId);
        state.MasterEnabled = enabled;
        SaveModsSettings(appId, state);
    }

    public (int EnabledCount, int TotalCount, IReadOnlyList<SteaMuxUnifiedModItem> Items, HashSet<ulong> WorkshopIds) ReadMods(uint appId)
    {
        var state = LoadModsSettings(appId);
        string modsDir = GetModsFolder(appId);
        var items = new List<SteaMuxUnifiedModItem>();
        var wsIds = new HashSet<ulong>();

        if (System.IO.Directory.Exists(modsDir))
        {
            foreach (string subDir in System.IO.Directory.EnumerateDirectories(modsDir).Order(StringComparer.OrdinalIgnoreCase))
            {
                string id = System.IO.Path.GetFileName(subDir);
                if (string.IsNullOrEmpty(id) || id.StartsWith('.')) continue;

                var (name, version, source, wsId) = ReadSingleModMeta(subDir, id, state);
                if (wsId is > 0 and ulong validWs) wsIds.Add(validWs);
                bool on = !state.DisabledIds.Contains(id);
                items.Add(new SteaMuxUnifiedModItem(id, name, source, version, on, null, wsId));
            }
        }

        int enabledCount = items.Count(i => i.On);
        return (enabledCount, items.Count, items, wsIds);
    }

    public void ToggleSingleMod(uint appId, string modId)
    {
        var state = LoadModsSettings(appId);
        if (!state.DisabledIds.Remove(modId))
            state.DisabledIds.Add(modId);
        SaveModsSettings(appId, state);
    }

    public void DeleteSingleMod(uint appId, string modId)
    {
        string target = System.IO.Path.Combine(GetModsFolder(appId), modId);
        if (System.IO.Directory.Exists(target))
            System.IO.Directory.Delete(target, recursive: true);

        var state = LoadModsSettings(appId);
        state.DisabledIds.Remove(modId);
        state.WorkshopRecords.Remove(modId);
        SaveModsSettings(appId, state);
    }

    public (bool Ok, string DisplayName) ImportModZip(uint appId, string archivePath)
    {
        EnsureIsolatedFolders(appId);
        using var zip = ZipFile.OpenRead(archivePath);
        var entries = zip.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name))
            .Select(e => (Entry: e, Norm: e.FullName.Replace('\\', '/').TrimStart('/')))
            .ToList();
        if (entries.Count == 0)
            throw new System.IO.InvalidDataException("Mod 压缩包为空。");

        string fallbackName = System.IO.Path.GetFileNameWithoutExtension(archivePath);
        string modName = fallbackName;
        string modVersion = "v1.0.0";
        string modId = SanitizeModId(fallbackName);

        // Parse SMAPI or Brotato manifest.json if present
        var manifestEntry = entries.FirstOrDefault(e =>
            string.Equals(System.IO.Path.GetFileName(e.Norm), "manifest.json", StringComparison.OrdinalIgnoreCase));
        if (manifestEntry.Entry != null)
        {
            try
            {
                using var stream = manifestEntry.Entry.Open();
                using var doc = JsonDocument.Parse(stream);
                var r = doc.RootElement;
                if (r.TryGetProperty("Name", out var n) && n.GetString() is { Length: > 0 } ns) modName = ns;
                else if (r.TryGetProperty("name", out var nl) && nl.GetString() is { Length: > 0 } nls) modName = nls;

                if (r.TryGetProperty("Version", out var v) && v.GetString() is { Length: > 0 } vs) modVersion = "v" + vs.TrimStart('v', 'V');
                else if (r.TryGetProperty("version_number", out var vn) && vn.GetString() is { Length: > 0 } vns) modVersion = "v" + vns.TrimStart('v', 'V');

                if (r.TryGetProperty("UniqueID", out var uid) && uid.GetString() is { Length: > 0 } uids) modId = SanitizeModId(uids);
            }
            catch { }
        }

        string destDir = System.IO.Path.Combine(GetModsFolder(appId), modId);
        string staging = destDir + ".staging";
        if (System.IO.Directory.Exists(staging)) System.IO.Directory.Delete(staging, recursive: true);
        System.IO.Directory.CreateDirectory(staging);

        string rootFull = System.IO.Path.GetFullPath(staging) + System.IO.Path.DirectorySeparatorChar;
        foreach (var (entry, norm) in entries)
        {
            if (norm.Contains("..", StringComparison.Ordinal) || norm.Contains(':'))
                throw new System.IO.InvalidDataException("Mod 压缩包包含越界路径。");
            string dest = System.IO.Path.GetFullPath(System.IO.Path.Combine(staging, norm));
            if (!dest.StartsWith(rootFull, StringComparison.Ordinal))
                throw new System.IO.InvalidDataException("Mod 压缩包包含越界路径。");
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest, overwrite: true);
        }

        var metaObj = new JsonObject
        {
            ["name"] = modName,
            ["version"] = modVersion,
            ["source"] = appId == 413150 ? "Nexus Mods" : "本地导入",
        };
        System.IO.File.WriteAllText(System.IO.Path.Combine(staging, ".steamux-mod.json"), metaObj.ToJsonString() + "\n");

        if (System.IO.Directory.Exists(destDir)) System.IO.Directory.Delete(destDir, recursive: true);
        System.IO.Directory.Move(staging, destDir);

        var state = LoadModsSettings(appId);
        state.DisabledIds.Remove(modId);
        SaveModsSettings(appId, state);
        return (true, modName);
    }

    public async Task<IReadOnlyList<string>> InstallWorkshopModAsync(
        SteamLoginSession login,
        uint appId,
        ulong itemId,
        Action<string> onBusyStatus,
        CancellationToken ct)
    {
        EnsureIsolatedFolders(appId);
        onBusyStatus("正在连接 Steam 核验创意工坊依赖...");
        await login.ConnectAndVerifyAppAsync(appId, ct).ConfigureAwait(false);

        var client = new WorkshopClient(login.Connection, appId);
        var chain = await Task.Run(() => client.WithRequiredAsync(itemId), ct).WaitAsync(ct).ConfigureAwait(false);
        var appInfo = await WorkshopAppInfo.ReadAsync(login.Connection, appId, ct).ConfigureAwait(false);
        var (_, _, _, installedWs) = ReadMods(appId);
        string branch = ReadInstalledMeta(appId)?.Branch is { Length: > 0 } b ? b : "public";

        var plan = WorkshopDownloadPlan.For(chain, installedWs, branch, branch, appInfo);
        if (plan.Refusal != null)
            throw new System.IO.InvalidDataException(plan.Refusal);

        string stagingRoot = System.IO.Path.Combine(GetGameRoot(appId), "workshop-staging");
        if (System.IO.Directory.Exists(stagingRoot)) System.IO.Directory.Delete(stagingRoot, recursive: true);
        System.IO.Directory.CreateDirectory(stagingRoot);

        var installedTitles = new List<string>();
        try
        {
            var state = LoadModsSettings(appId);
            for (int i = 0; i < plan.Downloads.Count; i++)
            {
                var dl = plan.Downloads[i];
                string itemStage = System.IO.Path.Combine(stagingRoot, dl.Item.Id.ToString(CultureInfo.InvariantCulture));
                onBusyStatus($"正在下载 {dl.Item.Title} ({i + 1}/{plan.Downloads.Count})...");

                await WorkshopDownloader.DownloadAsync(
                    login.Connection,
                    appId,
                    appInfo,
                    dl.Manifest,
                    itemStage,
                    (done, total) =>
                    {
                        int pct = (int)(done * 100 / Math.Max(total, 1));
                        onBusyStatus($"正在下载 {dl.Item.Title} {pct}%...");
                    },
                    ct).ConfigureAwait(false);

                string modId = "ws_" + dl.Item.Id.ToString(CultureInfo.InvariantCulture);
                string finalDir = System.IO.Path.Combine(GetModsFolder(appId), modId);
                string updatedDate = DateTimeOffset.FromUnixTimeSeconds(dl.Item.TimeUpdated).ToLocalTime().ToString("MM-dd", CultureInfo.InvariantCulture);
                var metaObj = new JsonObject
                {
                    ["name"] = dl.Item.Title,
                    ["version"] = $"工坊 {updatedDate}",
                    ["source"] = "创意工坊",
                    ["workshopId"] = dl.Item.Id.ToString(CultureInfo.InvariantCulture),
                };
                System.IO.File.WriteAllText(System.IO.Path.Combine(itemStage, ".steamux-mod.json"), metaObj.ToJsonString() + "\n");

                if (System.IO.Directory.Exists(finalDir)) System.IO.Directory.Delete(finalDir, recursive: true);
                System.IO.Directory.Move(itemStage, finalDir);

                state.DisabledIds.Remove(modId);
                state.WorkshopRecords[modId] = new MultiGameWorkshopRecord(dl.Item.Id, dl.Manifest, dl.Item.TimeUpdated);
                installedTitles.Add(dl.Item.Title);
            }
            SaveModsSettings(appId, state);
            return installedTitles;
        }
        finally
        {
            try { if (System.IO.Directory.Exists(stagingRoot)) System.IO.Directory.Delete(stagingRoot, recursive: true); } catch { }
        }
    }

    public async Task<SteaMuxUpdatePlan> CheckUpdatesAsync(
        SteamLoginSession login,
        SteaMuxGameEntry entry,
        CancellationToken ct)
    {
        await login.ConnectAndVerifyAppAsync(entry.AppId, ct).ConfigureAwait(false);
        var depotsKv = await SteamBuilds.ReadDepotsAsync(login.Connection, entry.AppId, ct).ConfigureAwait(false);
        var meta = ReadInstalledMeta(entry.AppId);
        string branch = meta?.Branch is { Length: > 0 } b ? b : "public";

        var (baseDepotId, latestBuild) = await ResolveBaseDepotAndBuildAsync(login, entry, depotsKv, branch, ct).ConfigureAwait(false);
        var ownedDlcs = await SteamBuilds.DiscoverOwnedDlcDepotsAsync(
            login.Connection,
            entry.AppId,
            baseDepotId,
            depotsKv,
            branch,
            ct).ConfigureAwait(false);

        int dlcDiffs = 0;
        if (meta != null)
        {
            foreach (var dlc in ownedDlcs)
            {
                if (!meta.DlcManifests.TryGetValue(dlc.DepotId, out ulong curMan) || curMan != dlc.ManifestId)
                    dlcDiffs++;
            }
        }

        bool baseChanged = meta != null && (meta.BaseManifestId == 0
            ? latestBuild.BuildId > 0 && meta.BuildId != latestBuild.BuildId
            : meta.BaseManifestId != latestBuild.ManifestId);

        bool gameHasUpdate = meta != null && (baseChanged || dlcDiffs > 0);
        string curVer = meta?.VersionLabel ?? "未安装";
        string targetVer = dlcDiffs > 0 && !baseChanged
            ? $"同步 {dlcDiffs} 个新增/更新 DLC"
            : $"Build #{latestBuild.BuildId.ToString(CultureInfo.InvariantCulture)}";

        IReadOnlyList<WorkshopDownload> modUpdates = [];
        if (entry.SupportsWorkshop)
        {
            var state = LoadModsSettings(entry.AppId);
            var wsMap = state.WorkshopRecords.Values
                .GroupBy(r => r.ItemId)
                .ToDictionary(g => g.Key, g => g.First().ManifestId);
            if (wsMap.Count > 0)
            {
                var appInfo = WorkshopAppInfo.Read(depotsKv, entry.AppId);
                var client = new WorkshopClient(login.Connection, entry.AppId);
                modUpdates = await Task.Run(() => client.CheckUpdatesAsync(wsMap, branch, appInfo), ct).WaitAsync(ct).ConfigureAwait(false);
            }
        }

        return new SteaMuxUpdatePlan(
            AppId: entry.AppId,
            GameHasUpdate: gameHasUpdate,
            CurrentGameVersion: curVer,
            TargetGameVersion: targetVer,
            EstimatedGameBytes: meta?.TotalBytes > 0 ? Math.Max(12L << 20, meta.TotalBytes / 5) : 0,
            TargetGameBuild: latestBuild,
            PendingDlcChanges: dlcDiffs,
            ModUpdates: modUpdates);
    }

    // =========================================================================
    // Internal Helpers
    // =========================================================================

    private static async Task<(uint DepotId, BranchBuild Build)> ResolveBaseDepotAndBuildAsync(
        SteamLoginSession login,
        SteaMuxGameEntry entry,
        KeyValue depotsKv,
        string branch,
        CancellationToken ct)
    {
        if (BranchBuild.Read(depotsKv, entry.PrimaryDepotId, branch) is { } primaryBuild)
        {
            var keyCheck = await login.Connection.Apps.GetDepotDecryptionKey(entry.PrimaryDepotId, entry.AppId).ToTask().WaitAsync(ct).ConfigureAwait(false);
            if (keyCheck.Result == EResult.OK)
                return (entry.PrimaryDepotId, primaryBuild);
        }

        foreach (var child in depotsKv.Children)
        {
            if (!uint.TryParse(child.Name, CultureInfo.InvariantCulture, out uint candidateId) || candidateId == 0)
                continue;
            if (child["dlcappid"].AsUnsignedInteger() != 0)
                continue;
            if (BranchBuild.Read(depotsKv, candidateId, branch) is not { } candidateBuild)
                continue;

            var keyRes = await login.Connection.Apps.GetDepotDecryptionKey(candidateId, entry.AppId).ToTask().WaitAsync(ct).ConfigureAwait(false);
            if (keyRes.Result == EResult.OK && keyRes.DepotKey is { Length: > 0 })
                return (candidateId, candidateBuild);
        }

        throw new System.IO.InvalidDataException($"未能在 Steam 分支 {branch} 上找到《{entry.TitleZh}》的可用主仓库清单。");
    }

    private static List<DepotFile> MapManifestFiles(DepotManifest manifest, string targetFolder)
    {
        var files = new List<DepotFile>();
        string rootFull = System.IO.Path.GetFullPath(targetFolder) + System.IO.Path.DirectorySeparatorChar;

        foreach (var entry in manifest.Files ?? [])
        {
            if (entry.Flags.HasFlag(EDepotFileFlag.Directory)) continue;
            if (entry.Flags.HasFlag(EDepotFileFlag.Symlink) || !string.IsNullOrEmpty(entry.LinkTarget)) continue;

            string rel = entry.FileName.Replace('\\', '/').TrimStart('/');
            if (rel.Length == 0 || rel.Contains(':') || rel.Contains('\0')) continue;
            if (rel.Split('/').Any(part => part is ".." or "." or "")) continue;

            string dest = System.IO.Path.GetFullPath(System.IO.Path.Combine(targetFolder, rel));
            if (!dest.StartsWith(rootFull, StringComparison.Ordinal))
                throw new System.IO.InvalidDataException($"Steam 仓库文件路径越界：{rel}");

            files.Add(new DepotFile(entry, dest, null));
        }

        return files;
    }

    private void WriteInstalledMeta(SteaMuxInstalledGameMeta meta)
    {
        var dlcObj = new JsonObject();
        foreach (var (did, mid) in meta.DlcManifests)
            dlcObj[did.ToString(CultureInfo.InvariantCulture)] = mid.ToString(CultureInfo.InvariantCulture);

        var obj = new JsonObject
        {
            ["appId"] = meta.AppId,
            ["branch"] = meta.Branch,
            ["buildId"] = meta.BuildId,
            ["baseDepotId"] = meta.BaseDepotId,
            ["baseManifestId"] = meta.BaseManifestId.ToString(CultureInfo.InvariantCulture),
            ["versionLabel"] = meta.VersionLabel,
            ["installedAtUtc"] = meta.InstalledAtUtc.ToString("O", CultureInfo.InvariantCulture),
            ["totalBytes"] = meta.TotalBytes,
            ["source"] = meta.Source,
            ["dlcManifests"] = dlcObj,
        };
        WriteJsonAtomically(System.IO.Path.Combine(GetGameRoot(meta.AppId), InstalledBuildFile), obj);
    }

    private void WriteMergedDlcs(uint appId, SteaMuxMergedDlcSummary summary)
    {
        var arr = new JsonArray();
        foreach (var d in summary.Dlcs)
        {
            var filesArr = new JsonArray();
            foreach (string f in d.Files) filesArr.Add(f);
            arr.Add(new JsonObject
            {
                ["dlcAppId"] = d.DlcAppId,
                ["depotId"] = d.DepotId,
                ["manifestId"] = d.ManifestId.ToString(CultureInfo.InvariantCulture),
                ["files"] = filesArr,
            });
        }

        var obj = new JsonObject
        {
            ["appId"] = appId,
            ["mergedDlcCount"] = summary.MergedDlcCount,
            ["mergedAtUtc"] = summary.MergedAtUtc.ToString("O", CultureInfo.InvariantCulture),
            ["dlcs"] = arr,
        };
        WriteJsonAtomically(System.IO.Path.Combine(GetGameRoot(appId), MergedDlcsFile), obj);
    }

    private sealed record MultiGameWorkshopRecord(ulong ItemId, ulong ManifestId, uint TimeUpdated);

    private sealed class MultiGameModsState
    {
        public bool MasterEnabled { get; set; } = true;
        public HashSet<string> DisabledIds { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, MultiGameWorkshopRecord> WorkshopRecords { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private MultiGameModsState LoadModsSettings(uint appId)
    {
        var state = new MultiGameModsState();
        string path = System.IO.Path.Combine(GetGameRoot(appId), ModsSettingsFile);
        if (!System.IO.File.Exists(path)) return state;
        try
        {
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(path));
            var r = doc.RootElement;
            if (r.TryGetProperty("masterEnabled", out var me) && me.ValueKind is JsonValueKind.True or JsonValueKind.False)
                state.MasterEnabled = me.GetBoolean();
            if (r.TryGetProperty("disabledIds", out var di) && di.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in di.EnumerateArray())
                    if (el.GetString() is { Length: > 0 } id) state.DisabledIds.Add(id);
            }
            if (r.TryGetProperty("workshop", out var ws) && ws.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in ws.EnumerateObject())
                {
                    var v = prop.Value;
                    ulong item = v.TryGetProperty("itemId", out var ii) && ulong.TryParse(ii.GetString(), CultureInfo.InvariantCulture, out ulong iiu) ? iiu : 0;
                    ulong man = v.TryGetProperty("manifestId", out var mi) && ulong.TryParse(mi.GetString(), CultureInfo.InvariantCulture, out ulong miu) ? miu : 0;
                    uint tu = v.TryGetProperty("timeUpdated", out var t) && t.TryGetUInt32(out uint tuu) ? tuu : 0;
                    if (item > 0) state.WorkshopRecords[prop.Name] = new MultiGameWorkshopRecord(item, man, tu);
                }
            }
        }
        catch { }
        return state;
    }

    private void SaveModsSettings(uint appId, MultiGameModsState state)
    {
        EnsureIsolatedFolders(appId);
        var disArr = new JsonArray();
        foreach (string id in state.DisabledIds.Order(StringComparer.OrdinalIgnoreCase)) disArr.Add(id);

        var wsObj = new JsonObject();
        foreach (var (modId, rec) in state.WorkshopRecords)
        {
            wsObj[modId] = new JsonObject
            {
                ["itemId"] = rec.ItemId.ToString(CultureInfo.InvariantCulture),
                ["manifestId"] = rec.ManifestId.ToString(CultureInfo.InvariantCulture),
                ["timeUpdated"] = rec.TimeUpdated,
            };
        }

        var obj = new JsonObject
        {
            ["masterEnabled"] = state.MasterEnabled,
            ["disabledIds"] = disArr,
            ["workshop"] = wsObj,
        };
        WriteJsonAtomically(System.IO.Path.Combine(GetGameRoot(appId), ModsSettingsFile), obj);
    }

    private static (string Name, string Version, string Source, ulong? WorkshopId) ReadSingleModMeta(
        string modFolder,
        string fallbackId,
        MultiGameModsState state)
    {
        string metaFile = System.IO.Path.Combine(modFolder, ".steamux-mod.json");
        string name = fallbackId;
        string ver = "v1.0.0";
        string src = "本地导入";
        ulong? wsId = state.WorkshopRecords.TryGetValue(fallbackId, out var rec) ? rec.ItemId : null;

        if (System.IO.File.Exists(metaFile))
        {
            try
            {
                using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(metaFile));
                var r = doc.RootElement;
                if (r.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } ns) name = ns;
                if (r.TryGetProperty("version", out var v) && v.GetString() is { Length: > 0 } vs) ver = vs;
                if (r.TryGetProperty("source", out var s) && s.GetString() is { Length: > 0 } ss) src = ss;
                if (r.TryGetProperty("workshopId", out var w) && ulong.TryParse(w.GetString(), CultureInfo.InvariantCulture, out ulong wu) && wu > 0)
                    wsId = wu;
            }
            catch { }
        }
        return (name, ver, src, wsId);
    }

    private static string SanitizeModId(string raw)
    {
        var chars = raw.Trim()
            .Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.' ? c : '_')
            .ToArray();
        string cleaned = new string(chars).Trim('_', '.');
        return cleaned.Length > 0 ? cleaned : "mod_" + Guid.NewGuid().ToString("N")[..8];
    }

    private static void WriteJsonAtomically(string path, JsonObject obj)
    {
        string? dir = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
        string tmp = path + ".partial";
        System.IO.File.WriteAllText(tmp, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        System.IO.File.Move(tmp, path, overwrite: true);
    }

    private static long SumDirectoryBytes(string path)
    {
        if (!System.IO.Directory.Exists(path)) return 0;
        long sum = 0;
        foreach (string f in System.IO.Directory.EnumerateFiles(path, "*", System.IO.SearchOption.AllDirectories))
        {
            try { sum += new System.IO.FileInfo(f).Length; } catch { }
        }
        return sum;
    }
}
