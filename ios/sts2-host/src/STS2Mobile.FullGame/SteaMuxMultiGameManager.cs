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
    ulong? WorkshopItemId,
    int? NexusModId = null,
    HallModStatus? LoadStatus = null);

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
    bool HasModded,
    bool HasStandard = true,
    bool HasModSidecarsOnly = false);

public sealed class SteaMuxInsufficientSpaceException(string message) : System.IO.IOException(message);

public sealed record SteaMuxUpdatePlan(
    uint AppId,
    bool GameHasUpdate,
    string CurrentGameVersion,
    string TargetGameVersion,
    long EstimatedGameBytes,
    BranchBuild? TargetGameBuild,
    int PendingDlcChanges,
    IReadOnlyList<WorkshopDownload> ModUpdates,
    bool IsEstimatedSize = true,
    bool BaseComparable = true);

/// <summary>
/// Isolated multi-game storage, real SteamKit2 chunk-verified depot downloader, automatic owned Multi-DLC merger,
/// 10-slot local save backup/ZIP manager, and Workshop / Nexus Mod manager for open-source engine titles
/// (413150 Stardew Valley &amp; 1942280 Brotato) under Documents/games/&lt;appId&gt;/.
/// </summary>
public sealed class SteaMuxMultiGameManager
{
    private const string InstalledBuildFile = "installed-build.json";
    private const string InstalledMarkerCompatFile = ".steamux_installed.json";
    private const string MergedDlcsFile = "steamux-merged-dlcs.json";
    private const string ModsSettingsFile = "mods-settings.json";
    private const int MaxBackupSlots = 10;
    private const long MaxSaveArchiveBytes = 128L * 1024 * 1024;
    private const long MaxBackupArchiveBytes = 256L * 1024 * 1024;

    private readonly string _gamesRoot;
    private string _currentAccountKey = "local";

    public SteaMuxMultiGameManager(string userRootOnDisk)
    {
        _gamesRoot = System.IO.Path.Combine(userRootOnDisk, "games");
    }

    /// <summary>
    /// Active Steam account key partitioning saves &amp; backups per (appId, accountKey). Defaults to "local".
    /// </summary>
    public string CurrentAccountKey
    {
        get => _currentAccountKey;
        set => _currentAccountKey = SanitizeAccountKey(value);
    }

    public static string SanitizeAccountKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "local";
        var chars = raw.Trim()
            .Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_')
            .ToArray();
        string cleaned = new string(chars).Trim('_');
        return cleaned.Length > 0 ? cleaned : "local";
    }

    public string GetGameRoot(uint appId) =>
        System.IO.Path.Combine(_gamesRoot, appId.ToString(CultureInfo.InvariantCulture));

    public string GetAccountRoot(uint appId)
    {
        string acct = SanitizeAccountKey(_currentAccountKey);
        string acctRoot = System.IO.Path.Combine(GetGameRoot(appId), "accounts", acct);
        if (acct == "local")
            MigrateLegacyLocalDataIfNeeded(appId, acctRoot);
        return acctRoot;
    }

    private string GetSavesRoot(uint appId) =>
        System.IO.Path.Combine(GetAccountRoot(appId), "saves");

    public string GetDepotFolder(uint appId) =>
        System.IO.Path.Combine(GetGameRoot(appId), "depot");

    public string GetSavesFolder(uint appId, bool modded) =>
        System.IO.Path.Combine(GetSavesRoot(appId), modded ? "modded" : "standard");

    public string GetBackupsFolder(uint appId) =>
        System.IO.Path.Combine(GetAccountRoot(appId), "backups");

    public string GetModsFolder(uint appId) =>
        System.IO.Path.Combine(GetGameRoot(appId), "mods");

    public void EnsureIsolatedFolders(uint appId)
    {
        RecoverInterruptedDepotSwap(appId);
        RecoverInterruptedSavesSwap(appId);
        string depot = GetDepotFolder(appId);
        string mods = GetModsFolder(appId);
        System.IO.Directory.CreateDirectory(depot);
        System.IO.Directory.CreateDirectory(GetSavesFolder(appId, modded: false));
        System.IO.Directory.CreateDirectory(GetSavesFolder(appId, modded: true));
        System.IO.Directory.CreateDirectory(GetBackupsFolder(appId));
        System.IO.Directory.CreateDirectory(mods);
        ApplyBackupPolicyForGame(appId);
    }

    public void ApplyBackupPolicyForGame(uint appId)
    {
        string gameRoot = GetGameRoot(appId);
        string accountsRoot = System.IO.Path.Combine(gameRoot, "accounts");
        string acctRoot = GetAccountRoot(appId);
        string depot = GetDepotFolder(appId);
        string mods = GetModsFolder(appId);

        // Keep gameRoot & accounts/saves/backups INCLUDED in backups; exclude ONLY re-downloadable depot & mods!
        if (System.IO.Directory.Exists(_gamesRoot)) DeviceStorage.IncludeInBackup(_gamesRoot);
        if (System.IO.Directory.Exists(gameRoot)) DeviceStorage.IncludeInBackup(gameRoot);
        if (System.IO.Directory.Exists(accountsRoot)) DeviceStorage.IncludeInBackup(accountsRoot);
        if (System.IO.Directory.Exists(acctRoot)) DeviceStorage.IncludeInBackup(acctRoot);
        if (System.IO.Directory.Exists(depot)) DeviceStorage.ExcludeFromBackup(depot);
        if (System.IO.Directory.Exists(mods)) DeviceStorage.ExcludeFromBackup(mods);
    }

    /// <summary>
    /// Migrates any saves/backups previously written under <paramref name="fallbackAccountName"/> (for example,
    /// before stable non-Spire SteamID persistence) into the stable numeric <paramref name="stableSteamId"/> directory
    /// without overwriting newer files in the target account.
    /// </summary>
    public void MigrateFallbackAccountAliasIfNeeded(string? stableSteamId, string? fallbackAccountName)
    {
        if (string.IsNullOrWhiteSpace(stableSteamId) || !stableSteamId.All(char.IsAsciiDigit))
            return;
        if (string.IsNullOrWhiteSpace(fallbackAccountName))
            return;

        string stableKey = SanitizeAccountKey(stableSteamId);
        string aliasKey = SanitizeAccountKey(fallbackAccountName);
        if (aliasKey == "local" || string.Equals(stableKey, aliasKey, StringComparison.OrdinalIgnoreCase))
            return;
        if (!System.IO.Directory.Exists(_gamesRoot))
            return;

        foreach (string appDir in System.IO.Directory.EnumerateDirectories(_gamesRoot))
        {
            try
            {
                string aliasRoot = System.IO.Path.Combine(appDir, "accounts", aliasKey);
                if (!System.IO.Directory.Exists(aliasRoot)) continue;

                string stableRoot = System.IO.Path.Combine(appDir, "accounts", stableKey);
                foreach (string sub in new[] { "saves/standard", "saves/modded", "backups" })
                {
                    string srcSub = System.IO.Path.Combine(aliasRoot, sub.Replace('/', System.IO.Path.DirectorySeparatorChar));
                    if (!System.IO.Directory.Exists(srcSub)) continue;
                    string dstSub = System.IO.Path.Combine(stableRoot, sub.Replace('/', System.IO.Path.DirectorySeparatorChar));
                    foreach (var file in SaveBackupStore.EnumerateRegularFiles(srcSub))
                    {
                        string rel = System.IO.Path.GetRelativePath(srcSub, file.FullName);
                        string dest = System.IO.Path.Combine(dstSub, rel);
                        if (!System.IO.File.Exists(dest))
                        {
                            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest)!);
                            System.IO.File.Copy(file.FullName, dest, overwrite: false);
                            System.IO.File.SetLastWriteTimeUtc(dest, file.LastWriteTimeUtc);
                        }
                    }
                }
                string stableBackupsDir = System.IO.Path.Combine(stableRoot, "backups");
                if (System.IO.Directory.Exists(stableBackupsDir))
                {
                    foreach (string metaPath in System.IO.Directory.EnumerateFiles(stableBackupsDir, "*.zip.json"))
                    {
                        try
                        {
                            string companionZip = metaPath[..^".json".Length];
                            var zipInfo = new System.IO.FileInfo(companionZip);
                            if (!zipInfo.Exists || zipInfo.Length <= 0) continue;
                            var node = JsonNode.Parse(System.IO.File.ReadAllText(metaPath)) as JsonObject;
                            if (node == null) continue;
                            string? recordedAcct = node["account"]?.GetValue<string>();
                            if (string.IsNullOrEmpty(recordedAcct) ||
                                string.Equals(SanitizeAccountKey(recordedAcct), aliasKey, StringComparison.OrdinalIgnoreCase))
                            {
                                node["account"] = stableKey;
                                node["migratedFrom"] = aliasKey;
                                WriteJsonAtomically(metaPath, node);
                            }
                        }
                        catch { }
                    }
                }

                string archivedAlias = aliasRoot + ".migrated";
                if (System.IO.Directory.Exists(archivedAlias))
                    System.IO.Directory.Delete(archivedAlias, recursive: true);
                System.IO.Directory.Move(aliasRoot, archivedAlias);
            }
            catch { }
        }
    }

    public bool IsInstalled(uint appId)
    {
        RecoverInterruptedDepotSwap(appId);
        string depot = GetDepotFolder(appId);
        if (!System.IO.Directory.Exists(depot)) return false;
        if (ReadInstalledMeta(appId) == null) return false;

        if (appId == 413150)
        {
            string dll = System.IO.Path.Combine(depot, "Stardew Valley.dll");
            string content = System.IO.Path.Combine(depot, "Content");
            return SteaMuxGameZipImporter.HasValidPeHeader(dll)
                && System.IO.Directory.Exists(content)
                && System.IO.Directory.EnumerateFiles(content, "*", System.IO.SearchOption.AllDirectories)
                    .Any(f => new System.IO.FileInfo(f).Length > 0);
        }
        if (appId == 1942280)
            return SteaMuxGameZipImporter.HasValidGodotPackHeader(System.IO.Path.Combine(depot, "Brotato.pck"), expectedMajor: 3);

        return System.IO.Directory.EnumerateFiles(depot, "*", System.IO.SearchOption.AllDirectories)
            .Any(f => !f.EndsWith(DepotDownload.PartialSuffix, StringComparison.OrdinalIgnoreCase) && new System.IO.FileInfo(f).Length > 0);
    }

    public bool HasPartialDownload(uint appId)
    {
        RecoverInterruptedDepotSwap(appId);
        if (IsInstalled(appId)) return false;
        foreach (string dir in new[] { GetDepotFolder(appId) + ".staging", GetDepotFolder(appId) })
        {
            if (!System.IO.Directory.Exists(dir)) continue;
            if (System.IO.Directory.EnumerateFiles(dir, "*", System.IO.SearchOption.AllDirectories).Any())
                return true;
        }
        return false;
    }

    public long TotalUsedBytes()
    {
        if (!System.IO.Directory.Exists(_gamesRoot)) return 0;
        return SumDirectoryBytes(_gamesRoot);
    }

    public (long GameAndModBytes, long SaveAndBackupBytes) SplitUsedBytes()
    {
        if (!System.IO.Directory.Exists(_gamesRoot)) return (0, 0);
        long gameMod = 0, saveBak = 0;
        foreach (string appDir in System.IO.Directory.EnumerateDirectories(_gamesRoot))
        {
            gameMod += SumDirectoryBytes(System.IO.Path.Combine(appDir, "depot"));
            gameMod += SumDirectoryBytes(System.IO.Path.Combine(appDir, "depot.staging"));
            gameMod += SumDirectoryBytes(System.IO.Path.Combine(appDir, "mods"));
            saveBak += SumDirectoryBytes(System.IO.Path.Combine(appDir, "accounts"));
            saveBak += SumDirectoryBytes(System.IO.Path.Combine(appDir, "saves"));
            saveBak += SumDirectoryBytes(System.IO.Path.Combine(appDir, "backups"));
        }
        return (gameMod, saveBak);
    }

    public (long GameBytes, long ModBytes, long SaveBytes) MeasureAppStorageBytes(uint appId, string? targetAccountKey = null)
    {
        RecoverInterruptedDepotSwap(appId);
        string appDir = GetGameRoot(appId);
        if (!System.IO.Directory.Exists(appDir)) return (0, 0, 0);
        long gameBytes = SumDirectoryBytes(System.IO.Path.Combine(appDir, "depot"))
                       + SumDirectoryBytes(System.IO.Path.Combine(appDir, "depot.staging"))
                       + SumDirectoryBytes(System.IO.Path.Combine(appDir, "depot.rollback"));
        long modBytes = SumDirectoryBytes(System.IO.Path.Combine(appDir, "mods"));
        long saveBytes;
        if (!string.IsNullOrWhiteSpace(targetAccountKey))
        {
            string acct = SanitizeAccountKey(targetAccountKey);
            saveBytes = SumDirectoryBytes(System.IO.Path.Combine(appDir, "accounts", acct));
            if (acct == "local")
            {
                saveBytes += SumDirectoryBytes(System.IO.Path.Combine(appDir, "saves"))
                           + SumDirectoryBytes(System.IO.Path.Combine(appDir, "backups"));
            }
        }
        else
        {
            saveBytes = SumDirectoryBytes(System.IO.Path.Combine(appDir, "accounts"))
                      + SumDirectoryBytes(System.IO.Path.Combine(appDir, "saves"))
                      + SumDirectoryBytes(System.IO.Path.Combine(appDir, "backups"));
        }
        return (gameBytes, modBytes, saveBytes);
    }

    public static void EnsureDirectoryWritablePreflight(string dirPath, string label)
    {
        if (string.IsNullOrWhiteSpace(dirPath)) return;
        string check = dirPath;
        while (!System.IO.Directory.Exists(check))
        {
            string? parent = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(check));
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, check, StringComparison.Ordinal)) break;
            check = parent;
        }
        if (!System.IO.Directory.Exists(check)) return;
        var info = new System.IO.DirectoryInfo(check);
        if ((info.Attributes & System.IO.FileAttributes.ReadOnly) != 0)
            throw new UnauthorizedAccessException($"{label}受只读保护，无法写入或清理。");
        if (!OperatingSystem.IsWindows())
        {
            const System.IO.UnixFileMode need = System.IO.UnixFileMode.UserWrite | System.IO.UnixFileMode.UserExecute;
            if ((System.IO.File.GetUnixFileMode(check) & need) != need)
                throw new UnauthorizedAccessException($"{label}受只读保护，无法写入或清理。");
        }
    }

    public static void EnsureTreeDeletablePreflight(string path, string label)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        string full = System.IO.Path.GetFullPath(path.TrimEnd(System.IO.Path.DirectorySeparatorChar));
        var fsi = new System.IO.FileInfo(full);
        bool isSymlink = fsi.LinkTarget != null || new System.IO.DirectoryInfo(full).LinkTarget != null;
        bool isFile = !isSymlink && System.IO.File.Exists(full);
        bool isDir = !isSymlink && System.IO.Directory.Exists(full);
        if (!isSymlink && !isFile && !isDir) return;

        if (System.IO.Path.GetDirectoryName(full) is { Length: > 0 } parentDir && System.IO.Directory.Exists(parentDir))
            EnsureDirectoryWritablePreflight(parentDir, label);

        if (isFile)
        {
            if ((fsi.Attributes & System.IO.FileAttributes.ReadOnly) != 0)
                throw new UnauthorizedAccessException($"{label}受只读保护，无法删除。");
            return;
        }
        if (!isDir) return;

        EnsureDirectoryWritablePreflight(full, label);
        foreach (string entry in System.IO.Directory.EnumerateFileSystemEntries(full))
        {
            var childDir = new System.IO.DirectoryInfo(entry);
            if (childDir.LinkTarget == null && System.IO.Directory.Exists(entry))
                EnsureTreeDeletablePreflight(entry, label);
            else if (new System.IO.FileInfo(entry) is { LinkTarget: null } cf && System.IO.File.Exists(entry) &&
                     (cf.Attributes & System.IO.FileAttributes.ReadOnly) != 0)
                throw new UnauthorizedAccessException($"{label}受只读保护，无法删除。");
        }
    }

    public void PreflightUninstall(uint appId, bool alsoClearMods, bool alsoDeleteSaves = false, string? expectedAccountKey = null)
    {
        string gameRoot = GetGameRoot(appId);
        if (alsoClearMods)
        {
            if (IsModRecoveryPending(appId))
                throw new System.IO.IOException(ModRecoveryPendingMessage);
            EnsureTreeDeletablePreflight(GetModsFolder(appId), "模组目录");
            EnsureDirectoryWritablePreflight(gameRoot, "游戏配置目录");
            EnsureTreeDeletablePreflight(System.IO.Path.Combine(gameRoot, ModsSettingsFile + ".partial"), "模组配置暂存文件");
        }
        if (alsoDeleteSaves && !string.IsNullOrWhiteSpace(expectedAccountKey))
        {
            string pinned = SanitizeAccountKey(expectedAccountKey);
            EnsureTreeDeletablePreflight(System.IO.Path.Combine(gameRoot, "accounts", pinned), "存档目录");
            if (pinned == "local")
            {
                EnsureTreeDeletablePreflight(System.IO.Path.Combine(gameRoot, "saves"), "访客存档目录");
                EnsureTreeDeletablePreflight(System.IO.Path.Combine(gameRoot, "backups"), "访客快照目录");
            }
        }
        string depot = GetDepotFolder(appId);
        EnsureTreeDeletablePreflight(depot, "游戏本体目录");
        EnsureTreeDeletablePreflight(depot + ".staging", "下载暂存目录");
        EnsureTreeDeletablePreflight(depot + ".rollback", "版本回滚目录");
        foreach (string metaFile in new[]
        {
            System.IO.Path.Combine(gameRoot, InstalledBuildFile),
            System.IO.Path.Combine(gameRoot, InstalledMarkerCompatFile),
            System.IO.Path.Combine(gameRoot, MergedDlcsFile),
        })
        {
            EnsureTreeDeletablePreflight(metaFile, "游戏安装记录");
        }
    }

    /// <summary>
    /// Deletes the downloaded/imported game depot and staging files for <paramref name="appId"/> while keeping
    /// all local saves, backup snapshots, and installed mods untouched.
    /// </summary>
    public long UninstallGameFilesKeepSaves(uint appId)
    {
        string gameRoot = GetGameRoot(appId);
        if (!System.IO.Directory.Exists(gameRoot)) return 0;

        PreflightUninstall(appId, alsoClearMods: false);

        string depot = GetDepotFolder(appId);
        string staging = depot + ".staging";
        string rollback = depot + ".rollback";
        long freed = SumDirectoryBytes(depot) + SumDirectoryBytes(staging) + SumDirectoryBytes(rollback);

        foreach (string dir in new[] { depot, staging, rollback })
        {
            if (System.IO.Directory.Exists(dir))
                System.IO.Directory.Delete(dir, recursive: true);
        }
        foreach (string metaFile in new[]
        {
            System.IO.Path.Combine(gameRoot, InstalledBuildFile),
            System.IO.Path.Combine(gameRoot, InstalledMarkerCompatFile),
            System.IO.Path.Combine(gameRoot, MergedDlcsFile),
        })
        {
            if (System.IO.File.Exists(metaFile))
                System.IO.File.Delete(metaFile);
        }

        ApplyBackupPolicyForGame(appId);
        return freed;
    }

    /// <summary>
    /// Removes all installed mods and resets mod state for <paramref name="appId"/> while keeping the game depot and saves intact.
    /// </summary>
    public (int RemovedMods, long FreedBytes) ClearAllMods(uint appId)
    {
        lock (_modsTxGate)
        {
            string modsFolder = GetModsFolder(appId);
            if (_activeModImportDepth == 0 && System.IO.Directory.Exists(modsFolder) &&
                RecoverInterruptedModsSwap(appId, modsFolder) == ModSwapRecoveryStatus.WaitingRecovery)
            {
                throw new System.IO.IOException(ModRecoveryPendingMessage);
            }

            EnsureTreeDeletablePreflight(modsFolder, "模组目录");
            EnsureDirectoryWritablePreflight(GetGameRoot(appId), "游戏配置目录");

            int removedCount = 0;
            long freedBytes = SumDirectoryBytes(modsFolder);
            if (System.IO.Directory.Exists(modsFolder))
            {
                removedCount = System.IO.Directory.EnumerateDirectories(modsFolder)
                    .Count(d => System.IO.Path.GetFileName(d) is { Length: > 0 } nm && !nm.StartsWith('.'));
                System.IO.Directory.Delete(modsFolder, recursive: true);
            }
            System.IO.Directory.CreateDirectory(modsFolder);
            DeviceStorage.ExcludeFromBackup(modsFolder);

            var cleanState = new MultiGameModsState { MasterEnabled = false };
            SaveModsSettings(appId, cleanState);
            return (removedCount, freedBytes);
        }
    }

    /// <summary>
    /// Deletes local saves and backup snapshots ONLY for the explicitly pinned <paramref name="expectedAccountKey"/>,
    /// failing closed if the active account changed or is unverified.
    /// </summary>
    public long DeleteLocalSavesForAccountVerified(uint appId, string expectedAccountKey)
    {
        if (string.IsNullOrWhiteSpace(expectedAccountKey))
            throw new System.IO.IOException("未提供经过确认的账号标识，已中止删除存档。");

        string pinned = SanitizeAccountKey(expectedAccountKey);
        string active = SanitizeAccountKey(_currentAccountKey);
        if (!string.Equals(active, pinned, StringComparison.Ordinal))
            throw new System.IO.IOException("当前账号状态已变更，已中止删除存档以保护数据。");

        string acctRoot = System.IO.Path.Combine(GetGameRoot(appId), "accounts", pinned);
        long freed = SumDirectoryBytes(acctRoot);
        if (System.IO.Directory.Exists(acctRoot))
            System.IO.Directory.Delete(acctRoot, recursive: true);

        if (pinned == "local")
        {
            string legacySaves = System.IO.Path.Combine(GetGameRoot(appId), "saves");
            string legacyBackups = System.IO.Path.Combine(GetGameRoot(appId), "backups");
            freed += SumDirectoryBytes(legacySaves) + SumDirectoryBytes(legacyBackups);
            if (System.IO.Directory.Exists(legacySaves)) System.IO.Directory.Delete(legacySaves, recursive: true);
            if (System.IO.Directory.Exists(legacyBackups)) System.IO.Directory.Delete(legacyBackups, recursive: true);
        }

        System.IO.Directory.CreateDirectory(GetSavesFolder(appId, modded: false));
        System.IO.Directory.CreateDirectory(GetSavesFolder(appId, modded: true));
        System.IO.Directory.CreateDirectory(GetBackupsFolder(appId));
        ApplyBackupPolicyForGame(appId);
        return freed;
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
        string stagingFolder = depotFolder + ".staging";
        bool updatingExisting = IsInstalled(entry.AppId);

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
            var baseFiles = MapManifestFiles(baseDepot.Manifest, stagingFolder);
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
                var dlcFiles = MapManifestFiles(dlcDepot.Manifest, stagingFolder);
                long dlcBytes = dlcFiles.Sum(f => (long)f.Source.TotalSize);
                openedDlcDepots.Add((dlc, dlcDepot, dlcFiles, dlcBytes));
            }

            long grandTotal = Math.Max(1L, baseBytes + openedDlcDepots.Sum(d => d.Bytes));
            long freeBytes = DeviceStorage.FreeBytes(GetGameRoot(entry.AppId));
            if (freeBytes > 0 && freeBytes < grandTotal + (64L << 20))
            {
                throw new SteaMuxInsufficientSpaceException($"手机剩余存储空间不足：需要约 {AppStorage.FormatBytes(grandTotal)}。");
            }

            // Stage into depot.staging so an interrupted update NEVER corrupts or mixes files into the live depot!
            PrepareDepotStaging(depotFolder, stagingFolder, baseFiles.Concat(openedDlcDepots.SelectMany(d => d.Files)), updatingExisting, ct);

            long completedPriorBytes = 0;
            // Each depot reports its own verified bytes. Keep the base-game and DLC
            // stages on one scale, even when the callbacks arrive out of order.
            InstallProgress DepotProgress(string title, string note) => new(
                post => post(), (done, _) =>
                {
                    if (ct.IsCancellationRequested) return;
                    long doneAll = Math.Clamp(completedPriorBytes + done, 0L, grandTotal);
                    double frac = 0.06 + 0.92 * (doneAll / (double)grandTotal);
                    string detail = $"{InstallProgress.FormatBytes(doneAll)} / {InstallProgress.FormatBytes(grandTotal)}  ·  {note}";
                    onProgress(frac, title, detail);
                });

            string dlcPlanHint = openedDlcDepots.Count > 0
                ? $"含 {openedDlcDepots.Count} 个正版 DLC 自动合包"
                : "Steam 官方节点直连";

            using (var progress = DepotProgress(updatingExisting ? "正在更新游戏" : "正在下载游戏", dlcPlanHint))
            {
                await new DepotDownload(baseDepot, baseFiles, progress.Report).RunAsync(ct).ConfigureAwait(false);
                progress.Complete();
            }

            completedPriorBytes += baseBytes;

            var mergedItems = new List<SteaMuxMergedDlcItem>();
            var dlcManifestMap = new Dictionary<uint, ulong>();

            for (int i = 0; i < openedDlcDepots.Count; i++)
            {
                var (dlcInfo, dlcDepot, dlcFiles, dlcBytes) = openedDlcDepots[i];
                using (var progress = DepotProgress("正在下载 DLC", $"第 {i + 1} / {openedDlcDepots.Count} 项"))
                {
                    await new DepotDownload(dlcDepot, dlcFiles, progress.Report).RunAsync(ct).ConfigureAwait(false);
                    progress.Complete();
                }

                completedPriorBytes += dlcBytes;
                dlcManifestMap[dlcInfo.DepotId] = dlcInfo.ManifestId;

                var relNames = dlcFiles
                    .Select(f => System.IO.Path.GetRelativePath(stagingFolder, f.Path).Replace('\\', '/'))
                    .Order(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                mergedItems.Add(new SteaMuxMergedDlcItem(dlcInfo.DlcAppId, dlcInfo.DepotId, dlcInfo.ManifestId, relNames));
            }

            // Remove any leftover .partial files in staging before committing the atomic swap.
            foreach (string partialFile in System.IO.Directory.EnumerateFiles(stagingFolder, "*" + DepotDownload.PartialSuffix, System.IO.SearchOption.AllDirectories).ToList())
            {
                try { System.IO.File.Delete(partialFile); } catch { }
            }

            CommitStagedDepotSwap(depotFolder, stagingFolder);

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

            ApplyBackupPolicyForGame(entry.AppId);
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

        ApplyBackupPolicyForGame(entry.AppId);
        return (true, msg, mergedSummary);
    }

    public string DescribeExportableGameOrMods(uint appId)
    {
        lock (_modsTxGate)
        {
            string depotFolder = GetDepotFolder(appId);
            string modsFolder = GetModsFolder(appId);
            if (_activeModImportDepth == 0)
                RecoverInterruptedModsSwap(appId, modsFolder);

            bool hasDepot = System.IO.Directory.Exists(depotFolder) &&
                            System.IO.Directory.EnumerateFiles(depotFolder, "*", System.IO.SearchOption.AllDirectories)
                                .Any(f => !f.EndsWith(DepotDownload.PartialSuffix, StringComparison.OrdinalIgnoreCase));
            int modCount = System.IO.Directory.Exists(modsFolder)
                ? System.IO.Directory.EnumerateDirectories(modsFolder)
                    .Count(d => System.IO.Path.GetFileName(d) is { Length: > 0 } nm && !nm.StartsWith('.'))
                : 0;

            if (hasDepot && modCount > 0) return $"含游戏与 {modCount} 个 Mod";
            if (hasDepot) return "含游戏目录";
            if (modCount > 0) return $"已整理 {modCount} 个 Mod";
            return "暂无可导出目录";
        }
    }

    /// <summary>
    /// Packages the verified &amp; DLC-merged depot directory AND/OR organized Mods directory into a shareable archive for iOS Files / AirDrop.
    /// </summary>
    public string ExportMergedDepotArchive(SteaMuxGameEntry entry, CancellationToken ct)
    {
        lock (_modsTxGate)
        {
        string depotFolder = GetDepotFolder(entry.AppId);
        string modsFolder = GetModsFolder(entry.AppId);
        if (_activeModImportDepth == 0)
            RecoverInterruptedModsSwap(entry.AppId, modsFolder);

        var depotFiles = System.IO.Directory.Exists(depotFolder)
            ? System.IO.Directory.EnumerateFiles(depotFolder, "*", System.IO.SearchOption.AllDirectories)
                .Where(f => !f.EndsWith(DepotDownload.PartialSuffix, StringComparison.OrdinalIgnoreCase))
                .ToList()
            : [];

        var modDirs = System.IO.Directory.Exists(modsFolder)
            ? System.IO.Directory.EnumerateDirectories(modsFolder)
                .Where(d => System.IO.Path.GetFileName(d) is { Length: > 0 } nm && !nm.StartsWith('.'))
                .OrderBy(d => System.IO.Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)
                .ToList()
            : [];

        if (depotFiles.Count == 0 && modDirs.Count == 0)
            throw new System.IO.DirectoryNotFoundException("尚未找到可导出的游戏或模组目录。");

        string outDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "steamux-exported-games");
        System.IO.Directory.CreateDirectory(outDir);
        string safeTitle = entry.TitleEn.Replace(' ', '-');
        string suffix = depotFiles.Count > 0 ? "Merged" : "Mods";
        string outZip = System.IO.Path.Combine(outDir, $"{safeTitle}-{entry.AppId}-{suffix}.zip");
        string partialZip = outZip + ".partial";
        if (System.IO.File.Exists(partialZip)) System.IO.File.Delete(partialZip);

        int writtenCount = 0;
        var seenEntryPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using (var archive = ZipFile.Open(partialZip, ZipArchiveMode.Create))
            {
                foreach (string modDir in modDirs)
                {
                    string modId = System.IO.Path.GetFileName(modDir);
                    foreach (string file in System.IO.Directory.EnumerateFiles(modDir, "*", System.IO.SearchOption.AllDirectories))
                    {
                        ct.ThrowIfCancellationRequested();
                        string fileName = System.IO.Path.GetFileName(file);
                        if (fileName.Equals(".steamux-mod.json", StringComparison.OrdinalIgnoreCase) ||
                            fileName.EndsWith(".partial", StringComparison.OrdinalIgnoreCase))
                            continue;
                        string relInMod = System.IO.Path.GetRelativePath(modDir, file).Replace('\\', '/');
                        string zipEntryPath = $"Mods/{modId}/{relInMod}";
                        if (seenEntryPaths.Add(zipEntryPath))
                        {
                            archive.CreateEntryFromFile(file, zipEntryPath, CompressionLevel.Fastest);
                            writtenCount++;
                        }
                    }
                }

                foreach (string file in depotFiles)
                {
                    ct.ThrowIfCancellationRequested();
                    string rel = System.IO.Path.GetRelativePath(depotFolder, file).Replace('\\', '/');
                    if (seenEntryPaths.Add(rel))
                    {
                        archive.CreateEntryFromFile(file, rel, CompressionLevel.Fastest);
                        writtenCount++;
                    }
                }
            }

            if (writtenCount == 0)
            {
                if (System.IO.File.Exists(partialZip)) System.IO.File.Delete(partialZip);
                throw new System.IO.DirectoryNotFoundException("尚未找到可导出的游戏或模组文件。");
            }

            System.IO.File.Move(partialZip, outZip, overwrite: true);
            return outZip;
        }
        catch
        {
            try { if (System.IO.File.Exists(partialZip)) System.IO.File.Delete(partialZip); } catch { }
            throw;
        }
        }
    }

    // =========================================================================
    // Per-Game Local Saves, 10-Slot Backups & Save ZIP Import/Export
    // =========================================================================

    public (string StatusLine, string CardSubtitle, int BackupCount) ReadLocalSaveInfo(uint appId)
    {
        var (_, _, statusLine, cardSub, backups) = ReadLocalSaveDetails(appId);
        return (statusLine, cardSub, backups);
    }

    public (int ActiveFiles, DateTimeOffset? LastModified, string StatusLine, string CardSubtitle, int BackupCount) ReadLocalSaveDetails(uint appId)
    {
        RecoverInterruptedSavesSwap(appId);
        bool modsOn = IsModsMasterEnabled(appId);
        string modeTag = modsOn ? "Mod 存档" : "原版存档";
        string activeDir = GetSavesFolder(appId, modsOn);
        int backups = ListBackups(appId).Count;
        var merged = ReadMergedDlcs(appId);
        string dlcNote = merged.MergedDlcCount > 0 ? $" · 已合并 {merged.MergedDlcCount} 个 DLC" : "";

        if (System.IO.Directory.Exists(activeDir))
        {
            var files = SaveBackupStore.EnumerateRegularFiles(activeDir).ToList();
            if (files.Count > 0)
            {
                DateTime newestUtc = files.Max(f => f.LastWriteTimeUtc);
                DateTimeOffset newestLocal = new DateTimeOffset(newestUtc, TimeSpan.Zero).ToLocalTime();
                return (
                    files.Count,
                    newestLocal,
                    $"已保存到手机 · {newestLocal:HH:mm}{dlcNote}",
                    $"{modeTag}  ·  {newestLocal:MM-dd HH:mm}  ·  {files.Count} 个文件",
                    backups);
            }
        }

        return (0, null, $"暂无本机存档{dlcNote}", "游玩或导入存档后，进度默认保存在这台手机", backups);
    }

    public IReadOnlyList<SteaMuxBackupSlot> ListBackups(uint appId)
    {
        string folder = GetBackupsFolder(appId);
        if (!System.IO.Directory.Exists(folder)) return [];

        return ReadAllBackupSlots(folder)
            .Take(MaxBackupSlots)
            .Select(s => s.Slot)
            .ToList();
    }

    public SteaMuxBackupSlot? CreateBackup(uint appId, bool manual) =>
        CreateBackupInternal(appId, manual, pruneOld: true);

    internal SteaMuxBackupSlot? CreateBackupInternal(uint appId, bool manual, bool pruneOld, string? lockedAccountKey = null)
    {
        EnsureIsolatedFolders(appId);
        string acct = SanitizeAccountKey(lockedAccountKey ?? _currentAccountKey);
        string acctRoot = System.IO.Path.Combine(GetGameRoot(appId), "accounts", acct);
        if (acct == "local") MigrateLegacyLocalDataIfNeeded(appId, acctRoot);
        string savesRoot = System.IO.Path.Combine(acctRoot, "saves");
        var allFiles = SaveBackupStore.EnumerateRegularFiles(savesRoot).ToList();
        if (allFiles.Count == 0) return null;

        long totalInputBytes = allFiles.Sum(f => f.Length);
        if (totalInputBytes > MaxBackupArchiveBytes)
            throw new System.IO.InvalidDataException("当前存档总体积超出备份上限，请清理异常大文件后重试。");

        DateTimeOffset now = DateTimeOffset.UtcNow;
        string baseId = $"{now:yyyyMMdd-HHmmssfff}-{(manual ? "manual" : "auto")}";
        string backupsDir = System.IO.Path.Combine(acctRoot, "backups");
        System.IO.Directory.CreateDirectory(backupsDir);

        string id = baseId;
        int suffix = 2;
        while (System.IO.File.Exists(System.IO.Path.Combine(backupsDir, id + ".zip")))
        {
            id = $"{baseId}-{suffix++}";
        }

        string zipPath = System.IO.Path.Combine(backupsDir, id + ".zip");
        string partialZip = zipPath + ".partial";
        if (System.IO.File.Exists(partialZip)) System.IO.File.Delete(partialZip);
        long rawBytes = 0;

        try
        {
            using (var zip = ZipFile.Open(partialZip, ZipArchiveMode.Create))
            {
                foreach (var file in allFiles)
                {
                    rawBytes += file.Length;
                    if (rawBytes > MaxBackupArchiveBytes)
                        throw new System.IO.InvalidDataException("当前存档总体积超出备份上限。");
                    string rel = System.IO.Path.GetRelativePath(savesRoot, file.FullName).Replace('\\', '/');
                    zip.CreateEntryFromFile(file.FullName, rel, CompressionLevel.Optimal);
                }
            }
            System.IO.File.Move(partialZip, zipPath, overwrite: true);

            var meta = new JsonObject
            {
                ["id"] = id,
                ["account"] = acct,
                ["manual"] = manual,
                ["createdUtc"] = now.ToString("O", CultureInfo.InvariantCulture),
                ["files"] = allFiles.Count,
                ["totalBytes"] = rawBytes,
            };
            WriteJsonAtomically(zipPath + ".json", meta);
        }
        catch
        {
            try { if (System.IO.File.Exists(partialZip)) System.IO.File.Delete(partialZip); } catch { }
            try { if (System.IO.File.Exists(zipPath)) System.IO.File.Delete(zipPath); } catch { }
            throw;
        }

        if (pruneOld)
            PruneBackupsForAccount(appId, acct, MaxBackupSlots, protectedBackupId: null);

        return new SteaMuxBackupSlot(id, manual, now, allFiles.Count, rawBytes);
    }

    public int RestoreBackup(uint appId, string backupId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(backupId) || backupId.Contains('/') || backupId.Contains('\\') || backupId.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException("无效的备份标识。", nameof(backupId));

        ct.ThrowIfCancellationRequested();
        string lockedAccountKey = SanitizeAccountKey(_currentAccountKey);
        RecoverInterruptedSavesSwap(appId);
        string accountRoot = System.IO.Path.Combine(GetGameRoot(appId), "accounts", lockedAccountKey);
        if (lockedAccountKey == "local") MigrateLegacyLocalDataIfNeeded(appId, accountRoot);
        string backupsFolder = System.IO.Path.Combine(accountRoot, "backups");
        string zipPath = System.IO.Path.Combine(backupsFolder, backupId + ".zip");
        if (!System.IO.File.Exists(zipPath))
            throw new System.IO.FileNotFoundException("未找到该历史备份档位。", zipPath);

        string metaPath = zipPath + ".json";
        if (System.IO.File.Exists(metaPath))
        {
            try
            {
                using var mdoc = JsonDocument.Parse(System.IO.File.ReadAllText(metaPath));
                if (mdoc.RootElement.TryGetProperty("account", out var acctEl)
                    && acctEl.GetString() is { Length: > 0 } recordedAcct
                    && !string.Equals(SanitizeAccountKey(recordedAcct), lockedAccountKey, StringComparison.Ordinal))
                {
                    throw new System.IO.InvalidDataException("该备份属于其他账号，已拒绝跨账号恢复。");
                }
            }
            catch (System.IO.InvalidDataException) { throw; }
            catch { }
        }

        System.IO.Directory.CreateDirectory(accountRoot);
        string stageDir = System.IO.Path.Combine(accountRoot, "restore-stage-" + Guid.NewGuid().ToString("N"));
        string rollbackDir = System.IO.Path.Combine(accountRoot, "rollback-" + Guid.NewGuid().ToString("N"));
        string savesRoot = System.IO.Path.Combine(accountRoot, "saves");

        int count = 0;
        try
        {
            // Step a: Extract and verify 100% of the archive into a fresh temporary staging folder BEFORE
            // creating any pre-restore auto-backup or touching active saves!
            System.IO.Directory.CreateDirectory(System.IO.Path.Combine(stageDir, "standard"));
            System.IO.Directory.CreateDirectory(System.IO.Path.Combine(stageDir, "modded"));
            string rootFull = System.IO.Path.GetFullPath(stageDir).TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
            long extractedBytes = 0;

            using (var zip = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in zip.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    int unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
                    if (unixMode == 0xA000)
                        throw new System.IO.InvalidDataException("备份压缩包包含不安全的符号链接。");
                    if (string.IsNullOrEmpty(entry.Name) && entry.FullName.EndsWith('/')) continue;

                    string norm = entry.FullName.Replace('\\', '/').TrimStart('/');
                    if (norm.Length == 0 || norm.Contains(':') || norm.Contains('\0') || norm.Split('/').Any(p => p is ".." or "." or ""))
                        throw new System.IO.InvalidDataException("备份压缩包路径非法。");

                    string dest = System.IO.Path.GetFullPath(System.IO.Path.Combine(stageDir, norm.Replace('/', System.IO.Path.DirectorySeparatorChar)));
                    if (!dest.StartsWith(rootFull, StringComparison.Ordinal))
                        throw new System.IO.InvalidDataException("备份压缩包路径非法。");

                    System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest)!);
                    ExtractEntryVerified(entry, dest, MaxBackupArchiveBytes, ref extractedBytes);
                    count++;
                }
            }

            if (count == 0)
                throw new System.IO.InvalidDataException("备份压缩包内没有可恢复的存档文件。");

            ct.ThrowIfCancellationRequested();
            if (!string.Equals(SanitizeAccountKey(_currentAccountKey), lockedAccountKey, StringComparison.Ordinal))
                throw new InvalidOperationException("恢复期间账号已切换，已中止写入以保护当前存档。");

            // Step b: If active saves are non-empty, create pre-restore auto-backup with pruneOld: false
            // so backupId is NEVER pruned before swap, and abort fail-closed if backup fails!
            SteaMuxBackupSlot? safetySlot = null;
            if (SaveBackupStore.EnumerateRegularFiles(savesRoot).Any())
            {
                safetySlot = CreateBackupInternal(appId, manual: false, pruneOld: false, lockedAccountKey: lockedAccountKey);
                if (safetySlot == null)
                    throw new System.IO.IOException("无法为当前存档创建恢复前保护备份，已中止恢复。");
            }

            if (ct.IsCancellationRequested || !string.Equals(SanitizeAccountKey(_currentAccountKey), lockedAccountKey, StringComparison.Ordinal))
            {
                if (safetySlot != null)
                {
                    try
                    {
                        System.IO.File.Delete(System.IO.Path.Combine(backupsFolder, safetySlot.Id + ".zip"));
                        System.IO.File.Delete(System.IO.Path.Combine(backupsFolder, safetySlot.Id + ".zip.json"));
                    }
                    catch { }
                }
                ct.ThrowIfCancellationRequested();
                throw new InvalidOperationException("恢复期间账号已切换，已中止写入以保护当前存档。");
            }

            // Step c: Atomic swap via rollback-<guid>, then delete rollback, then prune while protecting backupId!
            bool hadActive = System.IO.Directory.Exists(savesRoot);
            if (hadActive)
                System.IO.Directory.Move(savesRoot, rollbackDir);
            try
            {
                System.IO.Directory.Move(stageDir, savesRoot);
            }
            catch
            {
                if (hadActive && System.IO.Directory.Exists(rollbackDir) && !System.IO.Directory.Exists(savesRoot))
                    System.IO.Directory.Move(rollbackDir, savesRoot);
                throw;
            }

            if (System.IO.Directory.Exists(rollbackDir))
                System.IO.Directory.Delete(rollbackDir, recursive: true);

            PruneBackupsForAccount(appId, lockedAccountKey, maxKeep: MaxBackupSlots, protectedBackupId: backupId);
            return count;
        }
        finally
        {
            try
            {
                if (System.IO.Directory.Exists(stageDir))
                    System.IO.Directory.Delete(stageDir, recursive: true);
            }
            catch { }
        }
    }

    public SteaMuxSaveZipInspection InspectSaveZip(uint appId, string archivePath)
    {
        using var zip = ZipFile.OpenRead(archivePath);
        var parsed = ParseAndValidateMultiGameSaveZip(appId, zip, CancellationToken.None);
        return new SteaMuxSaveZipInspection(
            appId,
            archivePath,
            parsed.Entries.Count,
            Math.Max(1, parsed.TopFolders.Count),
            parsed.TotalBytes,
            parsed.HasModded,
            parsed.HasStandard,
            parsed.HasModSidecarsOnly);
    }

    public int ImportSaveZip(uint appId, string archivePath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        EnsureIsolatedFolders(appId);
        string lockedAccountKey = SanitizeAccountKey(_currentAccountKey);
        string accountRoot = System.IO.Path.Combine(GetGameRoot(appId), "accounts", lockedAccountKey);
        if (lockedAccountKey == "local") MigrateLegacyLocalDataIfNeeded(appId, accountRoot);
        string savesRoot = System.IO.Path.Combine(accountRoot, "saves");
        string backupsFolder = System.IO.Path.Combine(accountRoot, "backups");
        string stageDir = System.IO.Path.Combine(accountRoot, "import-stage-" + Guid.NewGuid().ToString("N"));
        string rollbackDir = System.IO.Path.Combine(accountRoot, "rollback-" + Guid.NewGuid().ToString("N"));

        int imported = 0;
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.Combine(stageDir, "standard"));
            System.IO.Directory.CreateDirectory(System.IO.Path.Combine(stageDir, "modded"));

            using (var zip = ZipFile.OpenRead(archivePath))
            {
                var parsed = ParseAndValidateMultiGameSaveZip(appId, zip, ct);

                // Preserve any save set NOT targeted by this archive so unselected progress is NEVER wiped!
                // When save progress IS being replaced (HasStandard or HasModded), also preserve existing local
                // Mod/config sidecar files (e.g. modded/mod_cfg.json) per Screen 15 ("Mod 附属配置保留").
                if (!parsed.HasStandard)
                    CopySubtreeIfPresent(System.IO.Path.Combine(savesRoot, "standard"), System.IO.Path.Combine(stageDir, "standard"));
                else
                    CopyConfigSidecarsIfPresent(System.IO.Path.Combine(savesRoot, "standard"), System.IO.Path.Combine(stageDir, "standard"));

                if (!parsed.HasModded)
                    CopySubtreeIfPresent(System.IO.Path.Combine(savesRoot, "modded"), System.IO.Path.Combine(stageDir, "modded"));
                else
                    CopyConfigSidecarsIfPresent(System.IO.Path.Combine(savesRoot, "modded"), System.IO.Path.Combine(stageDir, "modded"));

                string stageRootFull = System.IO.Path.GetFullPath(stageDir).TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
                long totalExtractedBytes = 0;

                foreach (var item in parsed.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    string targetRel = item.IsModded
                        ? System.IO.Path.Combine("modded", item.InnerRelative.Replace('/', System.IO.Path.DirectorySeparatorChar))
                        : System.IO.Path.Combine("standard", item.InnerRelative.Replace('/', System.IO.Path.DirectorySeparatorChar));
                    string dest = System.IO.Path.GetFullPath(System.IO.Path.Combine(stageDir, targetRel));
                    if (!dest.StartsWith(stageRootFull, StringComparison.Ordinal))
                        throw new System.IO.InvalidDataException("存档路径越界，已拒绝导入。");
                    if (System.IO.Directory.Exists(dest))
                        throw new System.IO.InvalidDataException($"存档文件与已有目录同名冲突：{item.InnerRelative}");
                    // When importing save progress (Standard or Modded) and target already has its own local config sidecar,
                    // keep target's existing local config sidecar untouched; config-only archives explicitly update sidecars.
                    if (item.IsConfigSidecar && (parsed.HasModded || parsed.HasStandard) && System.IO.File.Exists(dest))
                        continue;
                    System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest)!);
                    ExtractEntryVerified(item.Entry, dest, MaxBackupArchiveBytes, ref totalExtractedBytes);
                    imported++;
                }
            }

            long combinedStagedBytes = SaveBackupStore.EnumerateRegularFiles(stageDir).Sum(f => f.Length);
            if (combinedStagedBytes > MaxBackupArchiveBytes)
                throw new System.IO.InvalidDataException("导入后原版与 Mod 存档总体积超出备份上限，已拒绝导入以保证后续可恢复。");

            ct.ThrowIfCancellationRequested();
            if (!string.Equals(SanitizeAccountKey(_currentAccountKey), lockedAccountKey, StringComparison.Ordinal))
                throw new InvalidOperationException("导入期间账号已切换，已中止写入以保护当前存档。");

            // Fail-closed pre-import safety backup of existing saves BEFORE touching savesRoot!
            SteaMuxBackupSlot? safetySlot = null;
            if (SaveBackupStore.EnumerateRegularFiles(savesRoot).Any())
            {
                safetySlot = CreateBackupInternal(appId, manual: false, pruneOld: false, lockedAccountKey: lockedAccountKey);
                if (safetySlot == null)
                    throw new System.IO.IOException("无法在导入前备份当前存档，已中止导入。");
            }

            if (ct.IsCancellationRequested || !string.Equals(SanitizeAccountKey(_currentAccountKey), lockedAccountKey, StringComparison.Ordinal))
            {
                if (safetySlot != null)
                {
                    try
                    {
                        System.IO.File.Delete(System.IO.Path.Combine(backupsFolder, safetySlot.Id + ".zip"));
                        System.IO.File.Delete(System.IO.Path.Combine(backupsFolder, safetySlot.Id + ".zip.json"));
                    }
                    catch { }
                }
                ct.ThrowIfCancellationRequested();
                throw new InvalidOperationException("导入期间账号已切换，已中止写入以保护当前存档。");
            }

            bool hadActive = System.IO.Directory.Exists(savesRoot);
            if (hadActive)
                System.IO.Directory.Move(savesRoot, rollbackDir);
            try
            {
                System.IO.Directory.Move(stageDir, savesRoot);
            }
            catch
            {
                if (hadActive && System.IO.Directory.Exists(rollbackDir) && !System.IO.Directory.Exists(savesRoot))
                    System.IO.Directory.Move(rollbackDir, savesRoot);
                throw;
            }

            if (System.IO.Directory.Exists(rollbackDir))
                System.IO.Directory.Delete(rollbackDir, recursive: true);

            PruneBackupsForAccount(appId, lockedAccountKey, maxKeep: MaxBackupSlots, protectedBackupId: null);
            return imported;
        }
        finally
        {
            try
            {
                if (System.IO.Directory.Exists(stageDir))
                    System.IO.Directory.Delete(stageDir, recursive: true);
            }
            catch { }
        }
    }

    private sealed record ValidatedMultiSaveEntry(ZipArchiveEntry Entry, string InnerRelative, bool IsModded, bool IsConfigSidecar);

    private sealed record ValidatedMultiSaveArchive(
        List<ValidatedMultiSaveEntry> Entries,
        HashSet<string> TopFolders,
        long TotalBytes,
        bool HasStandard,
        bool HasModded,
        bool HasModSidecarsOnly);

    private static readonly HashSet<string> AllowedMultiSaveExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".save", ".json", ".xml", ".cfg", ".dat", ".sav", ".bak", ".backup", ".tres", ".res", ".old",
    };

    private static readonly HashSet<string> RejectedNonSaveExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".rtf", ".pdf", ".dll", ".exe", ".pck", ".dylib", ".so", ".apk", ".ipa",
        ".sh", ".bat", ".cmd", ".py", ".cs", ".png", ".jpg", ".jpeg", ".webp", ".ogg", ".wav", ".mp3", ".zip",
    };

    private static ValidatedMultiSaveArchive ParseAndValidateMultiGameSaveZip(uint appId, ZipArchive zip, CancellationToken ct)
    {
        var raw = new List<(ZipArchiveEntry Entry, string Norm)>();
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            int unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixMode == 0xA000)
                throw new System.IO.InvalidDataException("存档压缩包包含不安全的符号链接。");
            if (unixMode != 0 && unixMode != 0x8000 && unixMode != 0x4000)
                throw new System.IO.InvalidDataException("存档压缩包包含不支持的特殊文件类型。");
            if (string.IsNullOrEmpty(entry.Name) && entry.FullName.EndsWith('/')) continue;

            string norm = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (norm.Length == 0 || norm.Contains(':') || norm.Contains('\0') || norm.Split('/').Any(p => p is ".." or "." or ""))
                throw new System.IO.InvalidDataException("存档压缩包包含不安全的相对路径。");
            string[] parts = norm.Split('/');
            if (parts[0].Equals("__MACOSX", StringComparison.OrdinalIgnoreCase)
                || parts[^1].Equals(".DS_Store", StringComparison.OrdinalIgnoreCase)
                || parts[^1].StartsWith("._", StringComparison.Ordinal))
                continue;

            raw.Add((entry, norm));
        }

        if (raw.Count == 0)
            throw new System.IO.InvalidDataException("所选存档压缩包内没有任何有效存档文件。");

        bool hasStdPrefix = raw.Any(e => e.Norm.StartsWith("standard/", StringComparison.OrdinalIgnoreCase));
        bool hasModPrefix = raw.Any(e => e.Norm.StartsWith("modded/", StringComparison.OrdinalIgnoreCase));
        bool structured = hasStdPrefix || hasModPrefix;

        var entries = new List<ValidatedMultiSaveEntry>();
        var topFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long stdBytes = 0, modBytes = 0;

        foreach (var (entry, norm) in raw)
        {
            ct.ThrowIfCancellationRequested();
            bool isModded = false;
            string inner = norm;
            if (structured)
            {
                if (norm.StartsWith("modded/", StringComparison.OrdinalIgnoreCase))
                {
                    isModded = true;
                    inner = norm["modded/".Length..];
                }
                else if (norm.StartsWith("standard/", StringComparison.OrdinalIgnoreCase))
                {
                    isModded = false;
                    inner = norm["standard/".Length..];
                }
                else
                {
                    throw new System.IO.InvalidDataException($"存档压缩包结构混杂（{norm} 未位于 standard/ 或 modded/ 下）。");
                }
            }

            if (inner.Length == 0)
                throw new System.IO.InvalidDataException("存档压缩包包含空路径条目。");

            string dedupKey = (isModded ? "modded/" : "standard/") + inner;
            if (!seen.Add(dedupKey))
                throw new System.IO.InvalidDataException($"存档压缩包包含重复路径：{dedupKey}");

            if (isModded)
                ValidateAndDryRunMultiSaveEntry(appId, entry, inner, MaxSaveArchiveBytes, ref modBytes);
            else
                ValidateAndDryRunMultiSaveEntry(appId, entry, inner, MaxSaveArchiveBytes, ref stdBytes);
            bool isConfigSidecar = IsMultiSaveConfigSidecar(inner);
            entries.Add(new ValidatedMultiSaveEntry(entry, inner, isModded, isConfigSidecar));
            int slash = inner.IndexOf('/');
            if (slash > 0) topFolders.Add(inner[..slash]);
        }

        long totalBytes = stdBytes + modBytes;
        if (totalBytes > MaxBackupArchiveBytes)
            throw new System.IO.InvalidDataException("存档压缩包总体积超出备份上限。");

        bool hasStd = entries.Any(e => !e.IsModded && !e.IsConfigSidecar);
        bool hasMod = entries.Any(e => e.IsModded && !e.IsConfigSidecar);
        bool hasModSidecarsOnly = !hasMod && entries.Any(e => e.IsModded && e.IsConfigSidecar);
        return new ValidatedMultiSaveArchive(entries, topFolders, totalBytes, hasStd, hasMod, hasModSidecarsOnly);
    }

    private static bool IsMultiSaveConfigSidecar(string innerRel)
    {
        string fileName = System.IO.Path.GetFileName(innerRel);
        string ext = System.IO.Path.GetExtension(fileName);
        return fileName.Equals("mod_cfg.json", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("mod_config.json", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("mods-settings.json", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("config.json", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".cfg", StringComparison.OrdinalIgnoreCase);
    }

    private static void ValidateAndDryRunMultiSaveEntry(uint appId, ZipArchiveEntry entry, string innerRel, long maxScopeBytes, ref long scopeBytes)
    {
        string fileName = System.IO.Path.GetFileName(innerRel);
        string ext = System.IO.Path.GetExtension(fileName);
        string stem = System.IO.Path.GetFileNameWithoutExtension(fileName);

        if (stem.Equals("readme", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("license", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("changelog", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("notes", StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrEmpty(ext) && RejectedNonSaveExtensions.Contains(ext)))
        {
            throw new System.IO.InvalidDataException($"压缩包包含非游戏存档文件（{innerRel}），已拒绝导入。");
        }

        bool knownExt = !string.IsNullOrEmpty(ext) && AllowedMultiSaveExtensions.Contains(ext);
        bool allowStardewXmlNoExt = string.IsNullOrEmpty(ext) && (appId == 413150 || fileName.Equals("SaveGameInfo", StringComparison.OrdinalIgnoreCase) || fileName.Contains('_'));
        if (!knownExt && !allowStardewXmlNoExt)
        {
            throw new System.IO.InvalidDataException($"不支持的存档文件格式（{innerRel}），已拒绝导入。");
        }

        bool checkJson = ext.Equals(".json", StringComparison.OrdinalIgnoreCase);
        bool checkXmlHead = !knownExt && allowStardewXmlNoExt;
        using var src = entry.Open();
        if (checkJson)
        {
            using var ms = new System.IO.MemoryStream();
            byte[] buf = new byte[16 * 1024];
            while (true)
            {
                int r = src.Read(buf, 0, buf.Length);
                if (r == 0) break;
                if (r > maxScopeBytes - scopeBytes)
                    throw new System.IO.InvalidDataException("存档压缩包解压后体积超出安全上限。");
                ms.Write(buf, 0, r);
                scopeBytes += r;
            }
            if (ms.Length <= 0)
                throw new System.IO.InvalidDataException($"存档文件为空（{innerRel}），已拒绝导入。");
            try
            {
                ms.Position = 0;
                using var _ = JsonDocument.Parse(ms);
            }
            catch (JsonException)
            {
                throw new System.IO.InvalidDataException($"JSON 存档文件已截断或格式损坏（{innerRel}）。");
            }
            return;
        }

        byte[] buffer = new byte[16 * 1024];
        bool checkedHead = !checkXmlHead;
        long entryBytes = 0;
        while (true)
        {
            int read = src.Read(buffer, 0, buffer.Length);
            if (read == 0) break;
            if (read > maxScopeBytes - scopeBytes)
                throw new System.IO.InvalidDataException("存档压缩包解压后体积超出安全上限。");
            if (!checkedHead)
            {
                int idx = 0;
                if (read >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF) idx = 3;
                while (idx < read && (buffer[idx] == ' ' || buffer[idx] == '\t' || buffer[idx] == '\r' || buffer[idx] == '\n')) idx++;
                if (idx >= read || buffer[idx] != '<')
                    throw new System.IO.InvalidDataException($"压缩包包含无法识别的非存档文件（{innerRel}）。");
                checkedHead = true;
            }
            scopeBytes += read;
            entryBytes += read;
        }
        if (entryBytes <= 0 || !checkedHead)
            throw new System.IO.InvalidDataException($"存档文件为空（{innerRel}），已拒绝导入。");
    }

    public string? ExportSavesZip(SteaMuxGameEntry entry)
    {
        RecoverInterruptedSavesSwap(entry.AppId);
        string savesRoot = GetSavesRoot(entry.AppId);
        if (!System.IO.Directory.Exists(savesRoot)) return null;
        var allFiles = SaveBackupStore.EnumerateRegularFiles(savesRoot).ToList();
        if (allFiles.Count == 0) return null;

        string outDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "shared-saves");
        System.IO.Directory.CreateDirectory(outDir);
        string safeTitle = entry.TitleEn.Replace(' ', '-');
        string outPath = System.IO.Path.Combine(outDir, $"{safeTitle}-Saves-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        string partial = outPath + ".partial";
        if (System.IO.File.Exists(partial)) System.IO.File.Delete(partial);

        using (var zip = ZipFile.Open(partial, ZipArchiveMode.Create))
        {
            foreach (var f in allFiles)
            {
                string rel = System.IO.Path.GetRelativePath(savesRoot, f.FullName).Replace('\\', '/');
                zip.CreateEntryFromFile(f.FullName, rel, CompressionLevel.Optimal);
            }
        }
        System.IO.File.Move(partial, outPath, overwrite: true);
        return outPath;
    }

    public void PruneBackups(uint appId, int maxKeep = MaxBackupSlots, string? protectedBackupId = null) =>
        PruneBackupsForAccount(appId, SanitizeAccountKey(_currentAccountKey), maxKeep, protectedBackupId);

    private void PruneBackupsForAccount(uint appId, string accountKey, int maxKeep = MaxBackupSlots, string? protectedBackupId = null)
    {
        string folder = System.IO.Path.Combine(GetGameRoot(appId), "accounts", accountKey, "backups");
        if (!System.IO.Directory.Exists(folder)) return;

        var ordered = ReadAllBackupSlots(folder);
        if (ordered.Count <= maxKeep) return;

        var keepIds = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(protectedBackupId) && ordered.Any(s => string.Equals(s.Slot.Id, protectedBackupId, StringComparison.Ordinal)))
        {
            keepIds.Add(protectedBackupId);
        }

        foreach (var item in ordered)
        {
            if (keepIds.Count >= maxKeep) break;
            keepIds.Add(item.Slot.Id);
        }

        foreach (var item in ordered)
        {
            if (keepIds.Contains(item.Slot.Id)) continue;
            try
            {
                if (System.IO.File.Exists(item.ZipPath)) System.IO.File.Delete(item.ZipPath);
                string meta = item.ZipPath + ".json";
                if (System.IO.File.Exists(meta)) System.IO.File.Delete(meta);
            }
            catch { }
        }
    }

    // =========================================================================
    // Per-Game Mods (SMAPI / Brotato ModLoader / Workshop) & One-Tap Updates
    // =========================================================================

    private const string ModStagingPrefix = ".steamux-tmp-";
    private const string ModStagingSuffix = ".staging";
    private const string ModRollbackPrefix = ".steamux-rb-";
    private const string ModRollbackSuffix = ".rollback";
    private const string SupportedSmapiApiVersion = "4.5.2";
    private readonly object _modsTxGate = new();
    private int _activeModImportDepth;

    public bool IsModsMasterEnabled(uint appId)
    {
        lock (_modsTxGate)
        {
            return LoadModsSettings(appId).MasterEnabled;
        }
    }

    public void SetModsMasterEnabled(uint appId, bool enabled)
    {
        lock (_modsTxGate)
        {
            var state = LoadModsSettings(appId);
            state.MasterEnabled = enabled;
            SaveModsSettings(appId, state);
        }
    }

    public (int EnabledCount, int TotalCount, IReadOnlyList<SteaMuxUnifiedModItem> Items, HashSet<ulong> WorkshopIds) ReadMods(uint appId)
    {
        lock (_modsTxGate)
        {
        string modsDir = GetModsFolder(appId);
        if (System.IO.Directory.Exists(modsDir) && _activeModImportDepth == 0)
        {
            RecoverInterruptedModsSwap(appId, modsDir);
        }

        var state = LoadModsSettings(appId);
        var items = new List<SteaMuxUnifiedModItem>();
        var wsIds = new HashSet<ulong>();

        if (System.IO.Directory.Exists(modsDir))
        {
            var rawMods = new List<(string Id, string Name, string Version, string CleanSemVer, string Source, ulong? WsId, int? NxId, string UniqueId, string? MinApiVer, IReadOnlyList<string> RequiredDeps, bool UserOn)>();

            foreach (string subDir in System.IO.Directory.EnumerateDirectories(modsDir).Order(StringComparer.OrdinalIgnoreCase))
            {
                string id = System.IO.Path.GetFileName(subDir);
                if (string.IsNullOrEmpty(id) || id.StartsWith('.'))
                    continue;

                var (name, version, source, wsId, nxId, uniqueId, minApiVer, reqDeps) = ReadSingleModMeta(subDir, id, state);
                if (wsId is > 0 and ulong validWs) wsIds.Add(validWs);
                bool userOn = !state.DisabledIds.Contains(id);
                string cleanVer = version.Trim().TrimStart('v', 'V');
                rawMods.Add((id, name, version, cleanVer, source, wsId, nxId, uniqueId, minApiVer, reqDeps, userOn));
            }

            // Evaluate dependency readiness from per-mod user selection independent of MasterEnabled,
            // so turning Master OFF disables effective loading WITHOUT falsely reporting missing dependencies!
            var depReadyByModId = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var warningsByModId = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in rawMods)
            {
                depReadyByModId[m.Id] = m.UserOn;
                warningsByModId[m.Id] = null;
            }

            bool changed = true;
            while (changed)
            {
                changed = false;
                var activeVersions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var m in rawMods)
                {
                    if (!depReadyByModId[m.Id]) continue;
                    activeVersions[m.Id] = m.CleanSemVer;
                    if (!string.IsNullOrWhiteSpace(m.UniqueId))
                        activeVersions[m.UniqueId] = m.CleanSemVer;
                }

                foreach (var m in rawMods)
                {
                    string? warn = ComputeModIssueWarning(m.MinApiVer, m.RequiredDeps, activeVersions);
                    warningsByModId[m.Id] = warn;
                    bool shouldBeReady = m.UserOn && warn == null;
                    if (depReadyByModId[m.Id] != shouldBeReady)
                    {
                        depReadyByModId[m.Id] = shouldBeReady;
                        changed = true;
                    }
                }
            }

            // Exclude mutual/cyclic required dependency loops via bottom-up topological grounding (Kahn least fixed point)
            var groundedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool groundedProgress = true;
            while (groundedProgress)
            {
                groundedProgress = false;
                var groundedVersions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var m in rawMods)
                {
                    if (!groundedIds.Contains(m.Id)) continue;
                    groundedVersions[m.Id] = m.CleanSemVer;
                    if (!string.IsNullOrWhiteSpace(m.UniqueId))
                        groundedVersions[m.UniqueId] = m.CleanSemVer;
                }

                foreach (var m in rawMods)
                {
                    if (groundedIds.Contains(m.Id) || !depReadyByModId[m.Id]) continue;
                    if (ComputeModIssueWarning(m.MinApiVer, m.RequiredDeps, groundedVersions) == null)
                    {
                        groundedIds.Add(m.Id);
                        groundedProgress = true;
                    }
                }
            }

            foreach (var m in rawMods)
            {
                if (depReadyByModId[m.Id] && !groundedIds.Contains(m.Id))
                {
                    depReadyByModId[m.Id] = false;
                    warningsByModId[m.Id] = "存在循环前置依赖，无法加载";
                }
                string? warn = warningsByModId[m.Id];
                bool effectiveOn = state.MasterEnabled && depReadyByModId[m.Id];
                items.Add(new SteaMuxUnifiedModItem(m.Id, m.Name, m.Source, m.Version, effectiveOn, warn, m.WsId, m.NxId));
            }
        }

        int enabledCount = items.Count(i => i.On);
        return (enabledCount, items.Count, items, wsIds);
        }
    }

    public bool IsSingleModUserSelected(uint appId, string modId)
    {
        lock (_modsTxGate)
        {
            return !LoadModsSettings(appId).DisabledIds.Contains(modId);
        }
    }

    /// <summary>
    /// Returns Nexus Mod IDs that are currently installed, enabled (including Master switch), and dependency-ready.
    /// Disabled or dependency-broken mods are NOT reported as active enabled shop items!
    /// </summary>
    public HashSet<int> ReadInstalledNexusIds(uint appId)
    {
        var (_, _, items, _) = ReadMods(appId);
        return items
            .Where(i => i.NexusModId is > 0 && i.On && i.IssueWarning == null)
            .Select(i => i.NexusModId!.Value)
            .ToHashSet();
    }

    public Dictionary<int, (bool Active, bool HasWarning)> ReadNexusModStates(uint appId)
    {
        var (_, _, items, _) = ReadMods(appId);
        var map = new Dictionary<int, (bool Active, bool HasWarning)>();
        foreach (var item in items)
        {
            if (item.NexusModId is > 0 and int nxId)
            {
                bool active = item.On && item.IssueWarning == null;
                bool hasWarn = item.IssueWarning != null;
                if (map.TryGetValue(nxId, out var prev))
                    map[nxId] = (prev.Active && active, prev.HasWarning || hasWarn);
                else
                    map[nxId] = (active, hasWarn);
            }
        }
        return map;
    }

    public void ToggleSingleMod(uint appId, string modId)
    {
        lock (_modsTxGate)
        {
            var state = LoadModsSettings(appId);
            if (!state.DisabledIds.Remove(modId))
                state.DisabledIds.Add(modId);
            SaveModsSettings(appId, state);
        }
    }

    public const string ModRecoveryPendingMessage = "正在恢复上次安装，请稍后重试";

    private enum ModSwapRecoveryStatus
    {
        Ready,
        WaitingRecovery,
    }

    public bool IsModRecoveryPending(uint appId)
    {
        lock (_modsTxGate)
        {
            string modsDir = GetModsFolder(appId);
            if (!System.IO.Directory.Exists(modsDir) || _activeModImportDepth > 0)
                return false;
            return RecoverInterruptedModsSwap(appId, modsDir) == ModSwapRecoveryStatus.WaitingRecovery;
        }
    }

    public void DeleteSingleMod(uint appId, string modId)
    {
        lock (_modsTxGate)
        {
            string modsFolder = GetModsFolder(appId);
            if (_activeModImportDepth == 0 && RecoverInterruptedModsSwap(appId, modsFolder) == ModSwapRecoveryStatus.WaitingRecovery)
                throw new System.IO.IOException(ModRecoveryPendingMessage);

            string target = System.IO.Path.Combine(modsFolder, modId);
            if (System.IO.Directory.Exists(target))
                System.IO.Directory.Delete(target, recursive: true);

            var state = LoadModsSettings(appId);
            state.DisabledIds.Remove(modId);
            state.WorkshopRecords.Remove(modId);
            SaveModsSettings(appId, state);
        }
    }

    public (bool Ok, string DisplayName) ImportModZip(uint appId, string archivePath) =>
        ImportModZip(appId, archivePath, sourceOverride: null, nexusModId: null);

    public (bool Ok, string DisplayName) ImportModZip(uint appId, string archivePath, string? sourceOverride, int? nexusModId = null)
    {
        lock (_modsTxGate)
        {
        EnsureIsolatedFolders(appId);
        string modsFolder = GetModsFolder(appId);
        if (_activeModImportDepth == 0 && RecoverInterruptedModsSwap(appId, modsFolder) == ModSwapRecoveryStatus.WaitingRecovery)
            throw new System.IO.IOException(ModRecoveryPendingMessage);

        _activeModImportDepth++;
        try
        {
        using var zip = ZipFile.OpenRead(archivePath);
        var entries = zip.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name))
            .Select(e => (Entry: e, Norm: e.FullName.Replace('\\', '/').TrimStart('/')))
            .Where(e => !e.Norm.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase)
                && !e.Entry.Name.Equals(".DS_Store", StringComparison.OrdinalIgnoreCase)
                && !e.Entry.Name.StartsWith("._", StringComparison.Ordinal))
            .ToList();
        if (entries.Count == 0)
            throw new System.IO.InvalidDataException("Mod 压缩包为空。");

        foreach (var (entry, norm) in entries)
        {
            if (norm.Contains("..", StringComparison.Ordinal) || norm.Contains(':') || norm.Contains('\0'))
                throw new System.IO.InvalidDataException("Mod 压缩包包含越界路径。");
        }

        // Discover 1 or more manifest.json roots (supports multi-mod bundles such as [CP] + [FTM] sibling folders!)
        var manifestCandidates = entries
            .Where(e => string.Equals(System.IO.Path.GetFileName(e.Norm), "manifest.json", StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.Norm.Count(c => c == '/'))
            .ThenBy(e => e.Norm, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (appId == 413150 && manifestCandidates.Count == 0)
            throw new System.IO.InvalidDataException("模组包不完整，已保留旧版（缺少 manifest.json）");

        var claimedRoots = new List<(ZipArchiveEntry? ManifestEntry, string Prefix)>();
        foreach (var mc in manifestCandidates)
        {
            int slashIdx = mc.Norm.LastIndexOf('/');
            string prefix = slashIdx >= 0 ? mc.Norm[..(slashIdx + 1)] : "";
            // Skip nested manifest.json inside an already-claimed parent mod folder
            if (claimedRoots.Any(r => prefix.Length > r.Prefix.Length && prefix.StartsWith(r.Prefix, StringComparison.OrdinalIgnoreCase)))
                continue;
            claimedRoots.Add((mc.Entry, prefix));
        }

        if (claimedRoots.Count == 0)
        {
            claimedRoots.Add((null, ""));
        }

        string fallbackName = System.IO.Path.GetFileNameWithoutExtension(archivePath);
        string effectiveSource = !string.IsNullOrWhiteSpace(sourceOverride) ? sourceOverride! : "本地导入";
        string batchId = Guid.NewGuid().ToString("N");
        var stagedBatch = new List<(string ModId, string ModName, string DestDir, string StagingDir, string RollbackDir, bool HadExisting)>();
        var seenModIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var (manifestEntry, stripPrefix) in claimedRoots)
            {
                var scopedEntries = stripPrefix.Length == 0
                    ? entries
                    : entries.Where(e => e.Norm.StartsWith(stripPrefix, StringComparison.OrdinalIgnoreCase)).ToList();

                string modName = fallbackName;
                string modVersion = "v1.0.0";
                string modId = SanitizeModId(fallbackName);
                string rawUniqueId = modId;
                string? minApiVersion = null;
                string? declaredEntryDll = null;
                bool hasValidContentPackFor = false;
                var requiredDeps = new List<string>();

                if (manifestEntry != null)
                {
                    try
                    {
                        using var stream = manifestEntry.Open();
                        using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions
                        {
                            CommentHandling = JsonCommentHandling.Skip,
                            AllowTrailingCommas = true,
                        });
                        var r = doc.RootElement;
                        if (r.TryGetProperty("Name", out var n) && n.GetString() is { Length: > 0 } ns) modName = ns;
                        else if (r.TryGetProperty("name", out var nl) && nl.GetString() is { Length: > 0 } nls) modName = nls;

                        if (r.TryGetProperty("Version", out var v) && v.GetString() is { Length: > 0 } vs) modVersion = "v" + vs.TrimStart('v', 'V');
                        else if (r.TryGetProperty("version_number", out var vn) && vn.GetString() is { Length: > 0 } vns) modVersion = "v" + vns.TrimStart('v', 'V');

                        string? parsedUid = r.TryGetProperty("UniqueID", out var uid) ? uid.GetString()?.Trim() : null;
                        if (appId == 413150 && string.IsNullOrWhiteSpace(parsedUid))
                            throw new System.IO.InvalidDataException("模组包不完整，已保留旧版（缺少 UniqueID）");
                        if (!string.IsNullOrWhiteSpace(parsedUid))
                        {
                            rawUniqueId = parsedUid;
                            modId = SanitizeModId(parsedUid);
                        }

                        if (r.TryGetProperty("MinimumApiVersion", out var mav) && mav.GetString()?.Trim() is { Length: > 0 } mavStr)
                            minApiVersion = mavStr.TrimStart('v', 'V');

                        if (r.TryGetProperty("EntryDll", out var ed) && ed.GetString()?.Trim() is { Length: > 0 } edStr)
                            declaredEntryDll = edStr.Replace('\\', '/');

                        if (r.TryGetProperty("ContentPackFor", out var cpf) &&
                            cpf.ValueKind == JsonValueKind.Object &&
                            cpf.TryGetProperty("UniqueID", out var cpUid) &&
                            !string.IsNullOrWhiteSpace(cpUid.GetString()))
                        {
                            hasValidContentPackFor = true;
                        }
                        ExtractSmapiRequiredDependencies(r, requiredDeps, ref minApiVersion);
                    }
                    catch (System.IO.InvalidDataException)
                    {
                        throw;
                    }
                    catch (Exception ex) when (appId == 413150)
                    {
                        throw new System.IO.InvalidDataException("模组包不完整，已保留旧版（manifest.json 损坏）", ex);
                    }
                    catch { }
                }

                if (!seenModIds.Add(modId))
                    throw new System.IO.InvalidDataException($"Mod 压缩包内包含重复的 UniqueID：{rawUniqueId}。");

                string destDir = System.IO.Path.Combine(modsFolder, modId);
                string staging = System.IO.Path.Combine(modsFolder, ModStagingPrefix + modId + ModStagingSuffix);
                string rollback = System.IO.Path.Combine(modsFolder, ModRollbackPrefix + modId + ModRollbackSuffix);
                if (System.IO.Directory.Exists(staging))
                    System.IO.Directory.Delete(staging, recursive: true);
                if (System.IO.Directory.Exists(rollback))
                    throw new System.IO.IOException(ModRecoveryPendingMessage);
                System.IO.Directory.CreateDirectory(staging);

                string rootFull = System.IO.Path.GetFullPath(staging) + System.IO.Path.DirectorySeparatorChar;
                int extractedFiles = 0;
                int substantiveContentFiles = 0;
                foreach (var (entry, norm) in scopedEntries)
                {
                    string rel = stripPrefix.Length > 0 && norm.StartsWith(stripPrefix, StringComparison.OrdinalIgnoreCase)
                        ? norm[stripPrefix.Length..]
                        : norm;
                    if (rel.Length == 0) continue;
                    string dest = System.IO.Path.GetFullPath(System.IO.Path.Combine(staging, rel));
                    if (!dest.StartsWith(rootFull, StringComparison.Ordinal))
                        throw new System.IO.InvalidDataException("Mod 压缩包包含越界路径。");
                    System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest)!);
                    entry.ExtractToFile(dest, overwrite: true);
                    extractedFiles++;
                    if (!IsManifestOrDocFilename(System.IO.Path.GetFileName(rel)) && new System.IO.FileInfo(dest).Length > 0)
                        substantiveContentFiles++;
                }
                if (extractedFiles == 0)
                    throw new System.IO.InvalidDataException("Mod 压缩包内没有可解压文件。");

                // Verify SMAPI package type (EntryDll OR ContentPackFor + non-empty payload) BEFORE touching any existing installed mod!
                if (!string.IsNullOrEmpty(declaredEntryDll))
                {
                    if (declaredEntryDll.Contains("..", StringComparison.Ordinal) || declaredEntryDll.Contains(':'))
                        throw new System.IO.InvalidDataException("模组包不完整，已保留旧版（入口路径不合法）");
                    string? matchedDll = FindCaseInsensitiveRelativeFile(staging, declaredEntryDll);
                    if (matchedDll == null || new System.IO.FileInfo(matchedDll).Length <= 0)
                        throw new System.IO.InvalidDataException($"模组包不完整，已保留旧版（缺少 {declaredEntryDll}）");
                }
                else if (appId == 413150)
                {
                    if (!hasValidContentPackFor)
                        throw new System.IO.InvalidDataException("模组包不完整，已保留旧版（缺少 EntryDll 或 ContentPackFor）");
                    if (substantiveContentFiles <= 0)
                        throw new System.IO.InvalidDataException("模组包不完整，已保留旧版（缺少有效内容文件）");
                    string? contentJsonPath = FindCaseInsensitiveRelativeFile(staging, "content.json");
                    if (contentJsonPath != null)
                    {
                        if (new System.IO.FileInfo(contentJsonPath).Length <= 0)
                            throw new System.IO.InvalidDataException("模组包不完整，已保留旧版（content.json 为空）");
                        try
                        {
                            using var cjDoc = JsonDocument.Parse(System.IO.File.ReadAllText(contentJsonPath), new JsonDocumentOptions
                            {
                                CommentHandling = JsonCommentHandling.Skip,
                                AllowTrailingCommas = true,
                            });
                            if (cjDoc.RootElement.ValueKind != JsonValueKind.Object)
                                throw new System.IO.InvalidDataException("模组包不完整，已保留旧版（content.json 格式无效）");
                        }
                        catch (System.IO.InvalidDataException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            throw new System.IO.InvalidDataException("模组包不完整，已保留旧版（content.json 损坏）", ex);
                        }
                    }
                }

                bool hadExisting = System.IO.Directory.Exists(destDir);
                if (hadExisting)
                {
                    PreserveExistingModUserData(destDir, staging);
                }

                var depsArr = new JsonArray();
                foreach (string dep in requiredDeps) depsArr.Add(dep);
                var metaObj = new JsonObject
                {
                    ["name"] = modName,
                    ["version"] = modVersion,
                    ["source"] = effectiveSource,
                    ["uniqueId"] = rawUniqueId,
                    ["requiredDependencies"] = depsArr,
                    ["batchId"] = batchId,
                };
                if (!string.IsNullOrEmpty(minApiVersion))
                    metaObj["minimumApiVersion"] = minApiVersion;
                if (nexusModId is > 0 and int nxId)
                    metaObj["nexusModId"] = nxId;
                WriteJsonAtomically(System.IO.Path.Combine(staging, ".steamux-mod.json"), metaObj);

                stagedBatch.Add((modId, modName, destDir, staging, rollback, hadExisting));
            }

            if (stagedBatch.Count > 1)
            {
                string peersCsv = string.Join(",", stagedBatch.Select(s => s.ModId));
                foreach (var item in stagedBatch)
                {
                    string metaPath = System.IO.Path.Combine(item.StagingDir, ".steamux-mod.json");
                    var node = JsonNode.Parse(System.IO.File.ReadAllText(metaPath))!.AsObject();
                    node["batchPeersCsv"] = peersCsv;
                    WriteJsonAtomically(metaPath, node);
                }
            }
        }
        catch
        {
            foreach (var item in stagedBatch)
            {
                try { if (System.IO.Directory.Exists(item.StagingDir)) System.IO.Directory.Delete(item.StagingDir, recursive: true); } catch { }
            }
            foreach (string tmpDir in System.IO.Directory.EnumerateDirectories(modsFolder, ModStagingPrefix + "*" + ModStagingSuffix).ToList())
            {
                try { System.IO.Directory.Delete(tmpDir, recursive: true); } catch { }
            }
            throw;
        }

        string settingsPath = System.IO.Path.Combine(GetGameRoot(appId), ModsSettingsFile);
        byte[]? prevSettingsBytes = System.IO.File.Exists(settingsPath)
            ? System.IO.File.ReadAllBytes(settingsPath)
            : null;
        var state = LoadModsSettings(appId);
        var movedToRollback = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var movedToLive = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string pendingTxPath = System.IO.Path.Combine(modsFolder, PendingModTxFile);

        try
        {
            WritePendingModTxAtomically(
                pendingTxPath,
                batchId,
                stagedBatch.Where(i => !i.HadExisting).Select(i => i.ModId),
                stagedBatch.Where(i => i.HadExisting).Select(i => i.ModId));

            foreach (var item in stagedBatch)
            {
                if (item.HadExisting && System.IO.Directory.Exists(item.DestDir))
                {
                    System.IO.Directory.Move(item.DestDir, item.RollbackDir);
                    movedToRollback.Add(item.ModId);
                }
                movedToLive.Add(item.ModId);
                System.IO.Directory.Move(item.StagingDir, item.DestDir);

                // Preserve user's explicit per-mod DisabledIds choice on upgrade; only clear stale DisabledIds on fresh install!
                // Never override an explicit user MasterEnabled == false choice!
                if (!item.HadExisting)
                {
                    state.DisabledIds.Remove(item.ModId);
                }
            }

            // Persist settings BEFORE clearing the explicit pending-tx marker and deleting rollback backups!
            SaveModsSettings(appId, state);
            if (System.IO.File.Exists(pendingTxPath))
                System.IO.File.Delete(pendingTxPath);
        }
        catch
        {
            foreach (var item in stagedBatch)
            {
                try { if (System.IO.Directory.Exists(item.StagingDir)) System.IO.Directory.Delete(item.StagingDir, recursive: true); } catch { }
                if (!item.HadExisting)
                {
                    if (movedToLive.Contains(item.ModId))
                    {
                        try { if (System.IO.Directory.Exists(item.DestDir)) System.IO.Directory.Delete(item.DestDir, recursive: true); } catch { }
                    }
                }
                else if (movedToRollback.Contains(item.ModId) && System.IO.Directory.Exists(item.RollbackDir))
                {
                    try { if (movedToLive.Contains(item.ModId) && System.IO.Directory.Exists(item.DestDir)) System.IO.Directory.Delete(item.DestDir, recursive: true); } catch { }
                    try { System.IO.Directory.Move(item.RollbackDir, item.DestDir); } catch { }
                }
            }
            try { if (System.IO.File.Exists(pendingTxPath)) System.IO.File.Delete(pendingTxPath); } catch { }
            RestoreRawFileIfChanged(settingsPath, prevSettingsBytes);
            throw;
        }

        foreach (var item in stagedBatch)
        {
            try
            {
                if (System.IO.Directory.Exists(item.RollbackDir))
                    System.IO.Directory.Delete(item.RollbackDir, recursive: true);
            }
            catch { }
        }

        string summaryName = stagedBatch.Count == 1
            ? stagedBatch[0].ModName
            : $"{stagedBatch[0].ModName} 等 {stagedBatch.Count} 项";
        return (true, summaryName);
        }
        finally
        {
            _activeModImportDepth--;
        }
        }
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
            var downloadedStages = new List<(string ModId, string ItemStage, string FinalDir, string Title, ulong ItemId, ulong ManifestId, uint TimeUpdated)>();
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
                downloadedStages.Add((modId, itemStage, finalDir, dl.Item.Title, dl.Item.Id, dl.Manifest, dl.Item.TimeUpdated));
            }

            lock (_modsTxGate)
            {
                string modsFolder = GetModsFolder(appId);
                if (_activeModImportDepth == 0 && RecoverInterruptedModsSwap(appId, modsFolder) == ModSwapRecoveryStatus.WaitingRecovery)
                    throw new System.IO.IOException(ModRecoveryPendingMessage);
                var state = LoadModsSettings(appId);
                foreach (var st in downloadedStages)
                {
                    if (System.IO.Directory.Exists(st.FinalDir)) System.IO.Directory.Delete(st.FinalDir, recursive: true);
                    System.IO.Directory.Move(st.ItemStage, st.FinalDir);
                    state.MasterEnabled = true;
                    state.DisabledIds.Remove(st.ModId);
                    state.WorkshopRecords[st.ModId] = new MultiGameWorkshopRecord(st.ItemId, st.ManifestId, st.TimeUpdated);
                    installedTitles.Add(st.Title);
                }
                SaveModsSettings(appId, state);
            }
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
            EstimatedGameBytes: 0, // The installed size is not a measurement of the next transfer.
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
        WriteJsonAtomically(System.IO.Path.Combine(GetGameRoot(meta.AppId), InstalledMarkerCompatFile), obj);
    }

    private void MigrateLegacyLocalDataIfNeeded(uint appId, string localAcctRoot)
    {
        try
        {
            string gameRoot = GetGameRoot(appId);
            string legacySaves = System.IO.Path.Combine(gameRoot, "saves");
            string targetSaves = System.IO.Path.Combine(localAcctRoot, "saves");
            if (System.IO.Directory.Exists(legacySaves) &&
                SaveBackupStore.EnumerateRegularFiles(legacySaves).Any() &&
                !SaveBackupStore.EnumerateRegularFiles(targetSaves).Any())
            {
                CopySubtreeIfPresent(legacySaves, targetSaves);
            }

            string legacyBackups = System.IO.Path.Combine(gameRoot, "backups");
            string targetBackups = System.IO.Path.Combine(localAcctRoot, "backups");
            if (System.IO.Directory.Exists(legacyBackups) &&
                System.IO.Directory.EnumerateFiles(legacyBackups, "*.zip").Any() &&
                (!System.IO.Directory.Exists(targetBackups) || !System.IO.Directory.EnumerateFiles(targetBackups, "*.zip").Any()))
            {
                System.IO.Directory.CreateDirectory(targetBackups);
                foreach (string file in System.IO.Directory.EnumerateFiles(legacyBackups))
                {
                    string dest = System.IO.Path.Combine(targetBackups, System.IO.Path.GetFileName(file));
                    if (!System.IO.File.Exists(dest))
                    {
                        System.IO.File.Copy(file, dest);
                        System.IO.File.SetLastWriteTimeUtc(dest, System.IO.File.GetLastWriteTimeUtc(file));
                    }
                }
            }
        }
        catch { }
    }

    private void RecoverInterruptedDepotSwap(uint appId)
    {
        string depot = GetDepotFolder(appId);
        string rollback = depot + ".rollback";
        if (!System.IO.Directory.Exists(depot) && System.IO.Directory.Exists(rollback))
        {
            try { System.IO.Directory.Move(rollback, depot); } catch { }
        }
        else if (System.IO.Directory.Exists(depot) && System.IO.Directory.Exists(rollback))
        {
            try { System.IO.Directory.Delete(rollback, recursive: true); } catch { }
        }
    }

    private void RecoverInterruptedSavesSwap(uint appId)
    {
        string acctRoot = System.IO.Path.Combine(GetGameRoot(appId), "accounts", SanitizeAccountKey(_currentAccountKey));
        if (!System.IO.Directory.Exists(acctRoot)) return;
        string savesRoot = System.IO.Path.Combine(acctRoot, "saves");
        foreach (string dir in System.IO.Directory.EnumerateDirectories(acctRoot, "rollback-*").ToList())
        {
            if (!System.IO.Directory.Exists(savesRoot))
            {
                try { System.IO.Directory.Move(dir, savesRoot); } catch { }
            }
            else
            {
                try { System.IO.Directory.Delete(dir, recursive: true); } catch { }
            }
        }
    }

    private static void PrepareDepotStaging(
        string liveDepotFolder,
        string stagingFolder,
        IEnumerable<DepotFile> manifestFiles,
        bool seedFromLiveDepot,
        CancellationToken ct)
    {
        System.IO.Directory.CreateDirectory(stagingFolder);
        var expectedPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var df in manifestFiles)
        {
            expectedPaths.Add(System.IO.Path.GetFullPath(df.Path));
            expectedPaths.Add(System.IO.Path.GetFullPath(df.Path + DepotDownload.PartialSuffix));
        }

        // Remove any stale files in staging not belonging to the target manifests (preserving valid .partial chunks for resume).
        foreach (string existing in System.IO.Directory.EnumerateFiles(stagingFolder, "*", System.IO.SearchOption.AllDirectories).ToList())
        {
            ct.ThrowIfCancellationRequested();
            if (!expectedPaths.Contains(System.IO.Path.GetFullPath(existing)))
            {
                try { System.IO.File.Delete(existing); } catch { }
            }
        }

        // Seed unchanged files from live depot when updating an existing installation so unchanged bytes are reused locally.
        if (seedFromLiveDepot && System.IO.Directory.Exists(liveDepotFolder))
        {
            foreach (var df in manifestFiles)
            {
                ct.ThrowIfCancellationRequested();
                if (System.IO.File.Exists(df.Path)) continue;
                string rel = System.IO.Path.GetRelativePath(stagingFolder, df.Path);
                string liveCandidate = System.IO.Path.Combine(liveDepotFolder, rel);
                var liveInfo = new System.IO.FileInfo(liveCandidate);
                if (liveInfo.Exists && liveInfo.Length == (long)df.Source.TotalSize)
                {
                    System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(df.Path)!);
                    System.IO.File.Copy(liveCandidate, df.Path, overwrite: false);
                }
            }
        }
    }

    private static void CommitStagedDepotSwap(string depotFolder, string stagingFolder)
    {
        string rollback = depotFolder + ".rollback";
        if (System.IO.Directory.Exists(rollback))
            System.IO.Directory.Delete(rollback, recursive: true);

        bool hadLive = System.IO.Directory.Exists(depotFolder);
        if (hadLive)
            System.IO.Directory.Move(depotFolder, rollback);
        try
        {
            System.IO.Directory.Move(stagingFolder, depotFolder);
        }
        catch
        {
            if (hadLive && System.IO.Directory.Exists(rollback) && !System.IO.Directory.Exists(depotFolder))
                System.IO.Directory.Move(rollback, depotFolder);
            throw;
        }

        if (System.IO.Directory.Exists(rollback))
            System.IO.Directory.Delete(rollback, recursive: true);
    }

    private static List<(SteaMuxBackupSlot Slot, string ZipPath)> ReadAllBackupSlots(string folder)
    {
        var list = new List<(SteaMuxBackupSlot Slot, string ZipPath)>();
        foreach (string zipPath in System.IO.Directory.EnumerateFiles(folder, "*.zip"))
        {
            try
            {
                string metaPath = zipPath + ".json";
                var fi = new System.IO.FileInfo(zipPath);
                string id = System.IO.Path.GetFileNameWithoutExtension(zipPath);
                bool manual = id.Contains("-manual", StringComparison.OrdinalIgnoreCase);
                DateTimeOffset created = new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero);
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

                list.Add((new SteaMuxBackupSlot(id, manual, created, fileCount, totalBytes), zipPath));
            }
            catch { }
        }

        return list
            .OrderByDescending(x => x.Slot.CreatedUtc)
            .ThenByDescending(x => x.Slot.Id, StringComparer.Ordinal)
            .ToList();
    }

    private static void CopySubtreeIfPresent(string fromDir, string toDir)
    {
        foreach (var file in SaveBackupStore.EnumerateRegularFiles(fromDir))
        {
            string rel = System.IO.Path.GetRelativePath(fromDir, file.FullName);
            string dest = System.IO.Path.Combine(toDir, rel);
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest)!);
            System.IO.File.Copy(file.FullName, dest, overwrite: true);
            System.IO.File.SetLastWriteTimeUtc(dest, file.LastWriteTimeUtc);
        }
    }

    private static void CopyConfigSidecarsIfPresent(string fromDir, string toDir)
    {
        foreach (var file in SaveBackupStore.EnumerateRegularFiles(fromDir))
        {
            string rel = System.IO.Path.GetRelativePath(fromDir, file.FullName);
            string normRel = rel.Replace(System.IO.Path.DirectorySeparatorChar, '/');
            if (!IsMultiSaveConfigSidecar(normRel)) continue;
            string dest = System.IO.Path.Combine(toDir, rel);
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest)!);
            System.IO.File.Copy(file.FullName, dest, overwrite: true);
            System.IO.File.SetLastWriteTimeUtc(dest, file.LastWriteTimeUtc);
        }
    }

    private static void ExtractEntryVerified(ZipArchiveEntry entry, string destPath, long maxTotalBytes, ref long runningTotal)
    {
        byte[] buffer = new byte[16 * 1024];
        using var src = entry.Open();
        using var dst = new System.IO.FileStream(destPath, System.IO.FileMode.Create, System.IO.FileAccess.Write, System.IO.FileShare.None);
        while (true)
        {
            int read = src.Read(buffer, 0, buffer.Length);
            if (read == 0) break;
            if (read > maxTotalBytes - runningTotal)
                throw new System.IO.InvalidDataException("存档压缩包解压后体积超出安全上限。");
            dst.Write(buffer, 0, read);
            runningTotal += read;
        }
        if (entry.LastWriteTime.UtcDateTime.Year >= 1980)
            System.IO.File.SetLastWriteTimeUtc(destPath, entry.LastWriteTime.UtcDateTime);
    }

    private static void ExtractEntryDryRun(ZipArchiveEntry entry, long maxTotalBytes, ref long runningTotal)
    {
        byte[] buffer = new byte[16 * 1024];
        using var src = entry.Open();
        while (true)
        {
            int read = src.Read(buffer, 0, buffer.Length);
            if (read == 0) break;
            if (read > maxTotalBytes - runningTotal)
                throw new System.IO.InvalidDataException("存档压缩包解压后体积超出安全上限。");
            runningTotal += read;
        }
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

    private const string PendingModTxFile = ".steamux-pending-tx.txt";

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

    private static void WritePendingModTxAtomically(
        string pendingTxPath,
        string batchId,
        IEnumerable<string> createdIds,
        IEnumerable<string> upgradedIds)
    {
        string? dir = System.IO.Path.GetDirectoryName(pendingTxPath);
        if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
        string tmp = pendingTxPath + ".partial";
        string payload =
            "STATE=PENDING\n" +
            $"BATCH={batchId}\n" +
            $"CREATED={string.Join(",", createdIds)}\n" +
            $"UPGRADED={string.Join(",", upgradedIds)}\n";
        try
        {
            System.IO.File.WriteAllText(tmp, payload);
            System.IO.File.Move(tmp, pendingTxPath, overwrite: true);
        }
        catch
        {
            try { if (System.IO.File.Exists(tmp)) System.IO.File.Delete(tmp); } catch { }
            throw;
        }
    }

    private static (string? BatchId, List<string> Created, List<string> Upgraded) TryReadExplicitPendingModTx(string pendingTxPath)
    {
        if (!System.IO.File.Exists(pendingTxPath)) return (null, [], []);
        try
        {
            bool isPending = false;
            string? batchId = null;
            var created = new List<string>();
            var upgraded = new List<string>();
            foreach (string rawLine in System.IO.File.ReadAllLines(pendingTxPath))
            {
                string line = rawLine.Trim();
                if (line.Equals("STATE=PENDING", StringComparison.Ordinal))
                {
                    isPending = true;
                }
                else if (line.StartsWith("BATCH=", StringComparison.Ordinal))
                {
                    string v = line["BATCH=".Length..].Trim();
                    if (v.Length > 0) batchId = v;
                }
                else if (line.StartsWith("CREATED=", StringComparison.Ordinal))
                {
                    foreach (string p in line["CREATED=".Length..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        created.Add(p);
                }
                else if (line.StartsWith("UPGRADED=", StringComparison.Ordinal))
                {
                    foreach (string p in line["UPGRADED=".Length..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        upgraded.Add(p);
                }
            }
            return isPending && !string.IsNullOrEmpty(batchId)
                ? (batchId, created, upgraded)
                : (null, [], []);
        }
        catch
        {
            return (null, [], []);
        }
    }

    private ModSwapRecoveryStatus RecoverInterruptedModsSwap(uint appId, string modsFolder)
    {
        lock (_modsTxGate)
        {
        _ = appId;
        if (_activeModImportDepth > 0) return ModSwapRecoveryStatus.Ready;
        if (!System.IO.Directory.Exists(modsFolder)) return ModSwapRecoveryStatus.Ready;

        // Probe pending transaction marker readability FIRST before cleaning or mutating anything!
        string pendingTxPath = System.IO.Path.Combine(modsFolder, PendingModTxFile);
        if (System.IO.File.Exists(pendingTxPath))
        {
            try
            {
                using var probeStream = new System.IO.FileStream(
                    pendingTxPath,
                    System.IO.FileMode.Open,
                    System.IO.FileAccess.Read,
                    System.IO.FileShare.ReadWrite);
                _ = probeStream.ReadByte();
            }
            catch
            {
                // Transaction marker file exists on disk but is temporarily unreadable/locked:
                // leave marker and rollback folders untouched and signal WaitingRecovery!
                return ModSwapRecoveryStatus.WaitingRecovery;
            }
        }

        // 1. Clean abandoned staging directories & partial temp files
        foreach (string dir in System.IO.Directory.EnumerateDirectories(modsFolder).ToList())
        {
            string name = System.IO.Path.GetFileName(dir);
            if (name.StartsWith(ModStagingPrefix, StringComparison.OrdinalIgnoreCase) &&
                name.EndsWith(ModStagingSuffix, StringComparison.OrdinalIgnoreCase))
            {
                try { System.IO.Directory.Delete(dir, recursive: true); } catch { }
            }
        }
        foreach (string file in System.IO.Directory.EnumerateFiles(modsFolder, "*.partial").ToList())
        {
            try { System.IO.File.Delete(file); } catch { }
        }

        // 2. Roll back ONLY an explicit, verified in-flight pending transaction (.steamux-pending-tx.txt).
        // Never infer "uncommitted" from missing/evicted/unreadable settings or ledgers!
        var (pendingBatchId, pendingCreated, pendingUpgraded) = TryReadExplicitPendingModTx(pendingTxPath);
        if (pendingBatchId != null)
        {
            bool txResolved = true;
            foreach (string upgId in pendingUpgraded)
            {
                string safeId = System.IO.Path.GetFileName(upgId);
                if (string.IsNullOrEmpty(safeId)) continue;
                string rbDir = System.IO.Path.Combine(modsFolder, ModRollbackPrefix + safeId + ModRollbackSuffix);
                string liveDir = System.IO.Path.Combine(modsFolder, safeId);
                if (IsCompleteModDirectory(rbDir))
                {
                    RestoreRollbackFolder(rbDir, liveDir);
                    if (System.IO.Directory.Exists(rbDir) || !IsCompleteModDirectory(liveDir))
                        txResolved = false;
                }
                else if (IsCompleteModDirectory(liveDir) && System.IO.Directory.Exists(rbDir))
                {
                    try { System.IO.Directory.Delete(rbDir, recursive: true); } catch { }
                    if (System.IO.Directory.Exists(rbDir))
                        txResolved = false;
                }
            }

            foreach (string newId in pendingCreated)
            {
                string safeId = System.IO.Path.GetFileName(newId);
                if (string.IsNullOrEmpty(safeId) || safeId.StartsWith('.')) continue;
                string liveDir = System.IO.Path.Combine(modsFolder, safeId);
                if (!System.IO.Directory.Exists(liveDir)) continue;
                var (liveBid, _) = ReadModBatchInfo(liveDir);
                if (string.Equals(liveBid, pendingBatchId, StringComparison.Ordinal) || !IsCompleteModDirectory(liveDir))
                {
                    try { System.IO.Directory.Delete(liveDir, recursive: true); } catch { }
                    if (System.IO.Directory.Exists(liveDir))
                        txResolved = false;
                }
            }

            if (!txResolved)
                return ModSwapRecoveryStatus.WaitingRecovery;

            try { if (System.IO.File.Exists(pendingTxPath)) System.IO.File.Delete(pendingTxPath); } catch { }
            if (System.IO.File.Exists(pendingTxPath))
                return ModSwapRecoveryStatus.WaitingRecovery;
        }
        else if (System.IO.File.Exists(pendingTxPath))
        {
            // Readable non-pending residue at pendingTxPath: remove if possible; if locked/undeletable, wait for recovery
            try { System.IO.File.Delete(pendingTxPath); } catch { }
            if (System.IO.File.Exists(pendingTxPath))
                return ModSwapRecoveryStatus.WaitingRecovery;
        }

        // 3. Resolve any remaining .steamux-rb-<id>.rollback and legacy <id>.rollback backups with completeness & peer-coherence checks
        foreach (string dir in System.IO.Directory.EnumerateDirectories(modsFolder).ToList())
        {
            if (!System.IO.Directory.Exists(dir)) continue;
            string name = System.IO.Path.GetFileName(dir);
            if (name.StartsWith(ModRollbackPrefix, StringComparison.OrdinalIgnoreCase) &&
                name.EndsWith(ModRollbackSuffix, StringComparison.OrdinalIgnoreCase))
            {
                string liveName = name[ModRollbackPrefix.Length..^ModRollbackSuffix.Length];
                string livePath = System.IO.Path.Combine(modsFolder, liveName);
                bool rbComplete = IsCompleteModDirectory(dir);
                bool liveComplete = IsCompleteModDirectory(livePath);

                if (liveComplete)
                {
                    var (liveBatchId, livePeers) = ReadModBatchInfo(livePath);
                    if (!rbComplete)
                    {
                        // Incomplete .rollback coexisting with intact live mod -> discard incomplete backup and preserve live!
                        try { System.IO.Directory.Delete(dir, recursive: true); } catch { }
                    }
                    else if (liveBatchId != null && AllPeersCompleteWithBatch(modsFolder, liveBatchId, livePeers))
                    {
                        // No pending tx exists and all batch peers completed at liveBatchId -> leftover post-commit .rollback, roll forward!
                        try { System.IO.Directory.Delete(dir, recursive: true); } catch { }
                    }
                    else
                    {
                        RestoreRollbackFolder(dir, livePath);
                    }
                }
                else
                {
                    RestoreRollbackFolder(dir, livePath);
                }
            }
            else if (!name.StartsWith('.') && name.EndsWith(".rollback", StringComparison.OrdinalIgnoreCase))
            {
                string livePath = dir[..^".rollback".Length];
                if (System.IO.Path.GetFileName(livePath).Length == 0 ||
                    string.Equals(ReadManifestUniqueIdOrNull(dir), name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                bool rbComplete = IsCompleteModDirectory(dir);
                bool liveComplete = IsCompleteModDirectory(livePath);
                if (!liveComplete && rbComplete)
                {
                    RestoreRollbackFolder(dir, livePath);
                }
                else if (liveComplete && !rbComplete)
                {
                    try { System.IO.Directory.Delete(dir, recursive: true); } catch { }
                }
            }
        }

        // Wait for recovery if any internal .steamux-rb-*.rollback folder remains unresolved
        foreach (string rem in System.IO.Directory.EnumerateDirectories(modsFolder))
        {
            string remName = System.IO.Path.GetFileName(rem);
            if (remName.StartsWith(ModRollbackPrefix, StringComparison.OrdinalIgnoreCase) &&
                remName.EndsWith(ModRollbackSuffix, StringComparison.OrdinalIgnoreCase))
            {
                return ModSwapRecoveryStatus.WaitingRecovery;
            }
        }
        return ModSwapRecoveryStatus.Ready;
        }
    }

    private static bool AllPeersCompleteWithBatch(string modsFolder, string batchId, IReadOnlyList<string> peers)
    {
        if (peers.Count == 0) return true;
        foreach (string peerId in peers)
        {
            string peerDir = System.IO.Path.Combine(modsFolder, peerId);
            if (!IsCompleteModDirectory(peerDir)) return false;
            var (peerBatch, _) = ReadModBatchInfo(peerDir);
            if (!string.Equals(peerBatch, batchId, StringComparison.Ordinal)) return false;
        }
        return true;
    }

    private static (string? BatchId, IReadOnlyList<string> Peers) ReadModBatchInfo(string modDir)
    {
        string metaPath = System.IO.Path.Combine(modDir, ".steamux-mod.json");
        if (!System.IO.File.Exists(metaPath)) return (null, []);
        try
        {
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(metaPath));
            var r = doc.RootElement;
            string? bid = r.TryGetProperty("batchId", out var b) && b.GetString() is { Length: > 0 } bs ? bs : null;
            var peers = new List<string>();
            if (r.TryGetProperty("batchPeersCsv", out var p) && p.GetString() is { Length: > 0 } csv)
            {
                foreach (string item in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    peers.Add(item);
            }
            return (bid, peers);
        }
        catch
        {
            return (null, []);
        }
    }

    private static bool IsCompleteModDirectory(string modDir)
    {
        if (!System.IO.Directory.Exists(modDir)) return false;
        string metaPath = System.IO.Path.Combine(modDir, ".steamux-mod.json");
        if (!System.IO.File.Exists(metaPath)) return false;
        try
        {
            using var _ = JsonDocument.Parse(System.IO.File.ReadAllText(metaPath));
        }
        catch
        {
            return false;
        }

        string mfPath = System.IO.Path.Combine(modDir, "manifest.json");
        if (System.IO.File.Exists(mfPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(mfPath), new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                });
                if (doc.RootElement.TryGetProperty("EntryDll", out var ed) && ed.GetString()?.Trim() is { Length: > 0 } dllRel)
                {
                    string? matched = FindCaseInsensitiveRelativeFile(modDir, dllRel.Replace('\\', '/'));
                    if (matched == null || new System.IO.FileInfo(matched).Length <= 0)
                        return false;
                }
            }
            catch
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsManifestOrDocFilename(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return true;
        string lower = fileName.ToLowerInvariant();
        if (lower is "manifest.json" or ".steamux-mod.json" or "steamux-mod.json" or ".ds_store" or "thumbs.db")
            return true;
        string stem = System.IO.Path.GetFileNameWithoutExtension(lower);
        return stem is "readme" or "license" or "licence" or "changelog" or "changes" or "credits";
    }

    private static void RestoreRollbackFolder(string rollbackDir, string livePath)
    {
        try
        {
            if (System.IO.Directory.Exists(livePath))
                System.IO.Directory.Delete(livePath, recursive: true);
            System.IO.Directory.Move(rollbackDir, livePath);
        }
        catch { }
    }

    private static string? ReadManifestUniqueIdOrNull(string modDir)
    {
        string mf = System.IO.Path.Combine(modDir, "manifest.json");
        if (!System.IO.File.Exists(mf)) return null;
        try
        {
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(mf), new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
            return doc.RootElement.TryGetProperty("UniqueID", out var u) ? u.GetString()?.Trim() : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? FindCaseInsensitiveRelativeFile(string rootDir, string relSlashPath)
    {
        string direct = System.IO.Path.Combine(rootDir, relSlashPath.Replace('/', System.IO.Path.DirectorySeparatorChar));
        if (System.IO.File.Exists(direct)) return direct;
        foreach (string f in System.IO.Directory.EnumerateFiles(rootDir, "*", System.IO.SearchOption.AllDirectories))
        {
            string rel = System.IO.Path.GetRelativePath(rootDir, f).Replace('\\', '/');
            if (string.Equals(rel, relSlashPath, StringComparison.OrdinalIgnoreCase))
                return f;
        }
        return null;
    }

    private static void PreserveExistingModUserData(string existingModDir, string stagingDir)
    {
        if (!System.IO.Directory.Exists(existingModDir)) return;
        foreach (string file in System.IO.Directory.EnumerateFiles(existingModDir, "*", System.IO.SearchOption.AllDirectories))
        {
            string rel = System.IO.Path.GetRelativePath(existingModDir, file).Replace('\\', '/');
            string fileName = System.IO.Path.GetFileName(rel);
            string ext = System.IO.Path.GetExtension(fileName);
            if (fileName.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) ||
                fileName.Equals(".steamux-mod.json", StringComparison.OrdinalIgnoreCase) ||
                fileName.Equals("steamux-mod.json", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".so", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".dylib", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".pck", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            bool isConfigJson = string.Equals(fileName, "config.json", StringComparison.OrdinalIgnoreCase);
            string[] segments = rel.Split('/');
            bool isUserData = false;
            for (int i = 0; i < segments.Length - 1; i++)
            {
                if (segments[i].Equals("data", StringComparison.OrdinalIgnoreCase) ||
                    segments[i].Equals("appdata", StringComparison.OrdinalIgnoreCase))
                {
                    isUserData = true;
                    break;
                }
            }
            if (!isConfigJson && !isUserData) continue;

            string dest = System.IO.Path.Combine(stagingDir, rel.Replace('/', System.IO.Path.DirectorySeparatorChar));
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest)!);
            // Always preserve player's existing config.json and data/appdata values over incoming template defaults!
            System.IO.File.Copy(file, dest, overwrite: true);
        }
    }

    private static void RestoreRawFileIfChanged(string path, byte[]? previousBytes)
    {
        try
        {
            if (previousBytes == null)
            {
                if (System.IO.File.Exists(path))
                    System.IO.File.Delete(path);
                return;
            }
            if (System.IO.File.Exists(path) && System.IO.File.ReadAllBytes(path).AsSpan().SequenceEqual(previousBytes))
                return;
            System.IO.File.WriteAllBytes(path, previousBytes);
        }
        catch { }
    }

    private static string? ComputeModIssueWarning(
        string? minApiVersion,
        IReadOnlyList<string> requiredDeps,
        Dictionary<string, string> activeVersions)
    {
        if (!string.IsNullOrWhiteSpace(minApiVersion) &&
            CompareModSemVer(SupportedSmapiApiVersion, minApiVersion) < 0)
        {
            return $"需要 SMAPI >= {minApiVersion}（当前兼容规范 {SupportedSmapiApiVersion}）";
        }

        if (requiredDeps.Count == 0) return null;

        var missing = new List<string>();
        var outdated = new List<string>();
        foreach (string spec in requiredDeps)
        {
            string[] parts = spec.Split('|', 2);
            string depUid = parts[0].Trim();
            string? minVer = parts.Length > 1 && parts[1].Trim().Length > 0 ? parts[1].Trim().TrimStart('v', 'V') : null;
            if (depUid.Length == 0) continue;

            if (!activeVersions.TryGetValue(depUid, out string? installedVer) &&
                !activeVersions.TryGetValue(SanitizeModId(depUid), out installedVer))
            {
                missing.Add(minVer != null ? $"{depUid} (>= {minVer})" : depUid);
            }
            else if (minVer != null && CompareModSemVer(installedVer, minVer) < 0)
            {
                outdated.Add($"{depUid} 需要 >= {minVer}（当前 {installedVer}）");
            }
        }

        if (missing.Count > 0)
            return $"缺少前置依赖：{string.Join("、", missing)}";
        if (outdated.Count > 0)
            return $"前置版本过低：{string.Join("；", outdated)}";
        return null;
    }

    private static int CompareModSemVer(string? actualRaw, string? requiredRaw)
    {
        static (int[] Core, string PreRelease) ParseSemVer(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return ([0, 0, 0], "");
            string noBuild = s.Trim().TrimStart('v', 'V').Split('+', 2)[0];
            int dash = noBuild.IndexOf('-');
            string core = dash >= 0 ? noBuild[..dash] : noBuild;
            string pre = dash >= 0 ? noBuild[(dash + 1)..].Trim() : "";
            var segs = core.Split('.');
            int[] res = new int[Math.Max(3, segs.Length)];
            for (int i = 0; i < segs.Length; i++)
            {
                string digits = new string(segs[i].TakeWhile(char.IsDigit).ToArray());
                res[i] = int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;
            }
            return (res, pre);
        }

        var (a, preA) = ParseSemVer(actualRaw);
        var (b, preB) = ParseSemVer(requiredRaw);
        int n = Math.Max(a.Length, b.Length);
        for (int i = 0; i < n; i++)
        {
            int av = i < a.Length ? a[i] : 0;
            int bv = i < b.Length ? b[i] : 0;
            if (av != bv) return av.CompareTo(bv);
        }

        // SemVer 2.0.0: pre-release version has lower precedence than normal release (e.g. 2.0.0-beta.1 < 2.0.0)
        if (preA.Length == 0 && preB.Length == 0) return 0;
        if (preA.Length == 0) return 1;
        if (preB.Length == 0) return -1;

        string[] pa = preA.Split('.');
        string[] pb = preB.Split('.');
        int m = Math.Min(pa.Length, pb.Length);
        for (int i = 0; i < m; i++)
        {
            bool numA = int.TryParse(pa[i], NumberStyles.None, CultureInfo.InvariantCulture, out int ia);
            bool numB = int.TryParse(pb[i], NumberStyles.None, CultureInfo.InvariantCulture, out int ib);
            if (numA && numB)
            {
                if (ia != ib) return ia.CompareTo(ib);
            }
            else if (numA != numB)
            {
                return numA ? -1 : 1;
            }
            else
            {
                int cmp = string.CompareOrdinal(pa[i], pb[i]);
                if (cmp != 0) return cmp;
            }
        }
        return pa.Length.CompareTo(pb.Length);
    }

    private static void ExtractSmapiRequiredDependencies(JsonElement root, List<string> outRequired, ref string? minApiVersion)
    {
        static bool IsSmapiLoaderId(string id) =>
            id.Equals("SMAPI", StringComparison.OrdinalIgnoreCase) ||
            id.Equals("Pathoschild.SMAPI", StringComparison.OrdinalIgnoreCase);

        static void AddSpec(List<string> list, string uid, string? minVer)
        {
            string cleanVer = minVer?.Trim().TrimStart('v', 'V') ?? "";
            string spec = cleanVer.Length > 0 ? $"{uid}|{cleanVer}" : uid;
            int idx = list.FindIndex(x => string.Equals(x.Split('|', 2)[0], uid, StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
            {
                list.Add(spec);
            }
            else if (cleanVer.Length > 0)
            {
                string existingVer = list[idx].Contains('|') ? list[idx].Split('|', 2)[1] : "";
                if (existingVer.Length == 0 || CompareModSemVer(cleanVer, existingVer) > 0)
                    list[idx] = spec;
            }
        }

        if (root.TryGetProperty("ContentPackFor", out var cp) && cp.ValueKind == JsonValueKind.Object)
        {
            string? cpId = cp.TryGetProperty("UniqueID", out var cpUid) ? cpUid.GetString()?.Trim() : null;
            string? cpMin = cp.TryGetProperty("MinimumVersion", out var cpMv) ? cpMv.GetString()?.Trim() : null;
            if (!string.IsNullOrWhiteSpace(cpId))
            {
                if (IsSmapiLoaderId(cpId))
                {
                    if (!string.IsNullOrWhiteSpace(cpMin) && (minApiVersion == null || CompareModSemVer(cpMin, minApiVersion) > 0))
                        minApiVersion = cpMin.TrimStart('v', 'V');
                }
                else
                {
                    AddSpec(outRequired, cpId, cpMin);
                }
            }
        }

        if (root.TryGetProperty("Dependencies", out var deps) && deps.ValueKind == JsonValueKind.Array)
        {
            foreach (var dep in deps.EnumerateArray())
            {
                if (dep.ValueKind != JsonValueKind.Object) continue;
                string? depUid = dep.TryGetProperty("UniqueID", out var u) ? u.GetString()?.Trim() : null;
                if (string.IsNullOrWhiteSpace(depUid)) continue;

                // Per SMAPI manifest specification, IsRequired defaults to true when omitted!
                bool isRequired = true;
                if (dep.TryGetProperty("IsRequired", out var reqProp) && reqProp.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    isRequired = reqProp.GetBoolean();
                if (!isRequired) continue;

                string? depMin = dep.TryGetProperty("MinimumVersion", out var mv) ? mv.GetString()?.Trim() : null;
                if (IsSmapiLoaderId(depUid))
                {
                    if (!string.IsNullOrWhiteSpace(depMin) && (minApiVersion == null || CompareModSemVer(depMin, minApiVersion) > 0))
                        minApiVersion = depMin.TrimStart('v', 'V');
                    continue;
                }

                AddSpec(outRequired, depUid, depMin);
            }
        }
    }

    private static (string Name, string Version, string Source, ulong? WorkshopId, int? NexusModId, string UniqueId, string? MinApiVersion, IReadOnlyList<string> RequiredDeps) ReadSingleModMeta(
        string modFolder,
        string fallbackId,
        MultiGameModsState state)
    {
        string metaFile = System.IO.Path.Combine(modFolder, ".steamux-mod.json");
        string name = fallbackId;
        string ver = "v1.0.0";
        string src = "本地导入";
        string uniqueId = fallbackId;
        string? minApiVer = null;
        var reqDeps = new List<string>();
        ulong? wsId = state.WorkshopRecords.TryGetValue(fallbackId, out var rec) ? rec.ItemId : null;
        int? nxId = null;

        if (System.IO.File.Exists(metaFile))
        {
            try
            {
                using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(metaFile));
                var r = doc.RootElement;
                if (r.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } ns) name = ns;
                if (r.TryGetProperty("version", out var v) && v.GetString() is { Length: > 0 } vs) ver = vs;
                if (r.TryGetProperty("source", out var s) && s.GetString() is { Length: > 0 } ss) src = ss;
                if (r.TryGetProperty("uniqueId", out var uid) && uid.GetString() is { Length: > 0 } uids) uniqueId = uids;
                if (r.TryGetProperty("minimumApiVersion", out var mav) && mav.GetString()?.Trim() is { Length: > 0 } mavs)
                    minApiVer = mavs.TrimStart('v', 'V');
                if (r.TryGetProperty("workshopId", out var w) && ulong.TryParse(w.GetString(), CultureInfo.InvariantCulture, out ulong wu) && wu > 0)
                    wsId = wu;
                if (r.TryGetProperty("nexusModId", out var nx) && nx.TryGetInt32(out int nxi) && nxi > 0)
                    nxId = nxi;
                if (r.TryGetProperty("requiredDependencies", out var rd) && rd.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in rd.EnumerateArray())
                    {
                        if (el.GetString()?.Trim() is { Length: > 0 } d && !reqDeps.Contains(d, StringComparer.OrdinalIgnoreCase))
                            reqDeps.Add(d);
                    }
                }
            }
            catch { }
        }

        string manifestPath = System.IO.Path.Combine(modFolder, "manifest.json");
        if (System.IO.File.Exists(manifestPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(manifestPath), new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                });
                var r = doc.RootElement;
                if (r.TryGetProperty("UniqueID", out var uid) && uid.GetString()?.Trim() is { Length: > 0 } uids)
                    uniqueId = uids;
                if (r.TryGetProperty("Version", out var mvEl) && mvEl.GetString()?.Trim() is { Length: > 0 } mvs)
                    ver = "v" + mvs.TrimStart('v', 'V');
                if (r.TryGetProperty("MinimumApiVersion", out var mav) && mav.GetString()?.Trim() is { Length: > 0 } mavStr)
                {
                    string cleanMav = mavStr.TrimStart('v', 'V');
                    if (minApiVer == null || CompareModSemVer(cleanMav, minApiVer) > 0)
                        minApiVer = cleanMav;
                }
                // Always re-parse manifest.json dependencies so legacy RC8 metadata without MinimumVersion is upgraded!
                ExtractSmapiRequiredDependencies(r, reqDeps, ref minApiVer);
            }
            catch { }
        }

        return (name, ver, src, wsId, nxId, uniqueId, minApiVer, reqDeps);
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
        try
        {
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
        catch
        {
            try { if (System.IO.File.Exists(tmp)) System.IO.File.Delete(tmp); } catch { }
            throw;
        }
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
