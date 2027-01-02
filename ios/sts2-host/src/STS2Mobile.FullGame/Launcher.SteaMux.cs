using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using STS2Mobile.GamePatcher;
using STS2Mobile.Launcher;
using STS2Mobile.Platform;
using STS2Mobile.Steam;
using STS2Mobile.Steam.Auth;
using STS2Mobile.Steam.Cloud;
using STS2Mobile.Steam.Connection;
using STS2Mobile.Steam.Depot;
using STS2Mobile.Steam.Workshop;

namespace STS2Mobile.FullGame;

public enum SteaMuxPickMode
{
    None,
    ModZip,
    SaveZip,
    GameZip,
}

public sealed record SteaMuxCloudPreview(
    string Account,
    bool UploadingToCloud,
    SaveSetKind SourceSet,
    CloudSaveComparison Comparison,
    SaveSetSummary LocalSummary,
    int CloudProfiles,
    int CloudFinishedRuns,
    IReadOnlyList<SaveFileState> LocalStates,
    IReadOnlyList<CloudFileInfo> CloudListed);

public sealed record SteaMuxLocalSaveSnapshot(
    int ActiveFiles,
    DateTimeOffset? LastModified,
    string StatusLine,
    string CardSubtitle,
    int BackupCount);

public sealed record SteaMuxStorageSnapshot(
    int InstalledCount,
    string UsedGamesAndModsText,
    string UsedSavesText,
    string FreeText,
    bool HasError,
    bool BackupExclusionVerified);

public sealed record SteaMuxSaveDeleteTarget(
    bool Verified,
    string? AccountKey,
    string DisplayLabel,
    string? BlockReason);

/// <summary>
/// Connects the SteaMux Spatial Obsidian Hall to the real STS2Mobile engine (2868840),
/// SteaMuxMultiGameManager (413150 Stardew Valley &amp; 1942280 Brotato + automatic Multi-DLC merger),
/// SteamKit2 general &amp; per-app auth, Workshop, Cloud Saves, and dual-origin SideStore self-updates.
/// </summary>
public partial class Launcher
{
    private SteaMuxHall? _hall;
    private SteaMuxPrefs _hallPrefs = new();
    private SteaMuxArtCache? _hallArt;
    private SteaMuxMultiGameManager? _multiGames;
    private readonly SteaMuxSelfUpdater _selfUpdater = new();
    private readonly SteaMuxNexusClient _hallNexus = new();
    private SteaMuxPickMode _hallPickMode = SteaMuxPickMode.None;
    private uint _hallPickingAppId = 2868840;
    private CancellationTokenSource? _hallOp;
    private CancellationTokenSource? _hallBrowseCts;
    private CancellationTokenSource? _hallModDetailCts;
    private CancellationTokenSource? _hallAuthCts;
    private int _hallAuthGeneration;
    private TaskCompletionSource<string>? _hallGuardCodeWait;
    private uint? _hallDownloadingAppId;
    private readonly HashSet<uint> _failedDownloadApps = [];
    private double _hallDownloadFraction;
    private string _hallDownloadTitle = "";
    private string _hallDownloadDetail = "";
    private DepotTransferRate? _hallTransferRate;
    private bool _hallDownloadCanPause = true;
    private bool _hallSpireRollbackAvailable;
    private double _updaterPollElapsed;
    private bool _hallStartupSettled;

    // Background non-blocking caches for save & storage summaries (avoids recursive I/O / SHA-1 on every Rebuild)
    private readonly ConcurrentDictionary<(uint AppId, string AccountKey, bool ModsOn), (int Epoch, SteaMuxLocalSaveSnapshot Data)> _saveSnapshotCache = new();
    private readonly ConcurrentDictionary<(uint AppId, string AccountKey, bool ModsOn), byte> _saveSnapshotRefreshing = new();
    private volatile SteaMuxStorageSnapshot? _storageSnapshotCache;
    private volatile bool _storageSnapshotDirty = true;
    private int _storageRefreshingFlag;
    private int _hallCacheEpoch = 1;

    // Isolated temporary sandbox hooks used exclusively by STEAMUX_TOUR_DIR visual verification
    private string? _tourSandboxUserRoot;
    private string? _tourSandboxLauncherFolder;
    private string? _tourSandboxAccountId;
    private string? _tourSandboxAccountName;
    private SteaMuxMultiGameManager? _tourMultiGames;

    internal SteaMuxPrefs HallPrefs => _hallPrefs;
    internal SteaMuxArtCache HallArt => _hallArt ??= new SteaMuxArtCache(LauncherFolder);
    internal SteaMuxMultiGameManager MultiGames => _tourMultiGames ?? (_multiGames ??= CreateSyncedMultiGameManager(ActiveUserRoot));
    internal SteaMuxSelfUpdater SelfUpdater => _selfUpdater;
    internal SteaMuxNexusClient HallNexus => _hallNexus;
    internal bool IsHallStartupSettled => _hallStartupSettled;

    internal string ActiveUserRoot => _tourSandboxUserRoot ?? ProjectSettings.GlobalizePath("user://");
    internal string ActiveLauncherFolder => _tourSandboxLauncherFolder ?? LauncherFolder;
    internal string ActiveModInputs => _tourSandboxUserRoot != null
        ? System.IO.Path.Combine(_tourSandboxUserRoot, ModPackageImport.FolderName)
        : ModInputs;
    internal string ActiveGameFolder => _tourSandboxUserRoot != null
        ? System.IO.Path.Combine(_tourSandboxUserRoot, "game")
        : GamePreparation.GameFolderOnDisk;

    internal bool HallIsSignedIn => _tourSandboxAccountId != null || _login?.HasStoredCredentials == true;
    internal SteamAuthPersistenceState HallSteamPersistenceState =>
        _tourSandboxAccountId != null
            ? SteamAuthPersistenceState.SavedPersistent
            : (_login?.PersistenceState ?? SteamAuthPersistenceState.SignedOut);
    internal bool HallIsAuthInFlight => _hallAuthCts != null;
    internal bool HallDidDownloadFail(uint appId) => _failedDownloadApps.Contains(appId);
    internal string? HallAccountName => _tourSandboxAccountName ?? (_login?.HasStoredCredentials == true ? _login.AccountName : null);
    internal string? HallRememberedAccountName => _tourSandboxAccountName ?? HallAccountName ?? _login?.LastKnownAccountName;
    internal string HallPersonaName => _tourSandboxAccountName ?? (_login?.HasStoredCredentials == true ? _login.PlayerName : "未登录");
    internal string HallAccountKey => SteaMuxMultiGameManager.SanitizeAccountKey(ActiveAccountId ?? HallAccountName ?? "local");

    internal uint? HallDownloadingAppId => _hallDownloadingAppId;
    internal bool HallHasActiveTransferOrOp => _hallOp != null || _hallDownloadingAppId != null || _modInstalling;
    internal double HallDownloadFraction => _hallDownloadFraction;
    internal string HallDownloadTitle => _hallDownloadTitle;
    internal string HallDownloadDetail =>
        _hallTransferRate?.BytesPerSecond is > 0 and long speed
            ? $"{_hallDownloadDetail}  ·  约 {AppStorage.FormatBytes(speed)}/s"
            : _hallDownloadDetail;
    internal bool HallDownloadCanPause => _hallDownloadCanPause;

    private string? ActiveAccountId => _tourSandboxAccountId ?? (_login?.HasStoredCredentials == true ? TryHallAccountId() : null);

    private string? TryHallAccountId() =>
        _login?.AuthenticatedAccountSteamId is { } sid and > 0
            ? sid.ToString(CultureInfo.InvariantCulture)
            : TryAccountId();

    private SteaMuxMultiGameManager CreateSyncedMultiGameManager(string userRoot)
    {
        var mgr = new SteaMuxMultiGameManager(userRoot);
        mgr.MigrateFallbackAccountAliasIfNeeded(ActiveAccountId, HallAccountName);
        mgr.CurrentAccountKey = HallAccountKey;
        return mgr;
    }

    internal void EnableTourSandbox(string sandboxUserRoot, string? accountId, string? accountName)
    {
        _tourSandboxUserRoot = sandboxUserRoot;
        _tourSandboxLauncherFolder = System.IO.Path.Combine(sandboxUserRoot, "launcher");
        _tourSandboxAccountId = accountId;
        _tourSandboxAccountName = accountName;
        System.IO.Directory.CreateDirectory(_tourSandboxLauncherFolder);
        _tourMultiGames = new SteaMuxMultiGameManager(sandboxUserRoot)
        {
            CurrentAccountKey = SteaMuxMultiGameManager.SanitizeAccountKey(accountId ?? accountName ?? "local"),
        };
        _hallNexus.SetTourSandbox(_tourSandboxLauncherFolder, tourUser: null);
        _saveSnapshotCache.Clear();
        InvalidateHallDiskCaches();
    }

    internal void DisableTourSandbox()
    {
        _tourSandboxUserRoot = null;
        _tourSandboxLauncherFolder = null;
        _tourSandboxAccountId = null;
        _tourSandboxAccountName = null;
        _tourMultiGames = null;
        _hallNexus.SetTourSandbox(null);
        _saveSnapshotCache.Clear();
        SyncHallAccountContext(clearTransientCaches: true);
    }

    private void InitSteaMuxHall()
    {
        if (OS.GetEnvironment("STS2_SCREEN").Length > 0) return;
        Engine.MaxFps = 0;
        DeviceHaptics.SuppressInLauncher = true;
        _hallPrefs = SteaMuxPrefs.Load(LauncherFolder);
        _hallArt = new SteaMuxArtCache(LauncherFolder);
        _multiGames = CreateSyncedMultiGameManager(ProjectSettings.GlobalizePath("user://"));
        _hall = new SteaMuxHall(this);
        AddChild(_hall);
        SetLegacyViewSuspended(true);
        _selfUpdater.StartCheck();
        InvalidateHallDiskCaches();
    }

    internal void SyncHallAccountContext(bool clearTransientCaches)
    {
        MultiGames.MigrateFallbackAccountAliasIfNeeded(ActiveAccountId, HallAccountName);
        string key = HallAccountKey;
        MultiGames.CurrentAccountKey = key;
        if (clearTransientCaches)
        {
            _workshopApp = null;
            _workshopResults = [];
            _workshopItem = null;
            _workshopPlan = null;
            _saveSnapshotCache.Clear();
            InvalidateHallDiskCaches();
            _hall?.OnAccountContextChanged(key);
        }
    }

    internal void InvalidateHallDiskCaches()
    {
        Interlocked.Increment(ref _hallCacheEpoch);
        _storageSnapshotDirty = true;
    }

    private void SetLegacyViewSuspended(bool suspended)
    {
        foreach (Node child in GetChildren())
        {
            if (child == _hall || child == _warmup) continue;
            if (child is CanvasItem ci)
                ci.Visible = !suspended;
            child.ProcessMode = suspended ? ProcessModeEnum.Disabled : ProcessModeEnum.Inherit;
        }
    }

    private void PollHallUpdater(double delta)
    {
        if (_hall == null || !_hall.Visible || _gameStarted) return;
        if (_pendingReloginPrompt && !HallHasActiveTransferOrOp)
            TrySchedulePendingReloginFlush();
        _updaterPollElapsed += delta;
        if (_updaterPollElapsed < 1.0) return;
        _updaterPollElapsed = 0;
        // Expire a stale rate even if the next network chunk has not arrived yet.
        if (_hallTransferRate != null)
            _hall.UpdateDownloadUiOnly(_hallDownloadFraction, _hallDownloadTitle, HallDownloadDetail);
        if (_selfUpdater.Poll())
        {
            _hall.Rebuild();
            _hall.RefreshSelfUpdateSheetIfOpen();
        }
    }

    private void RefreshHall(string? bannerToast = null, bool isError = false)
    {
        if (_hall == null || _gameStarted || _view.Step == SetupStep.Reopen) return;
        SyncHallAccountContext(clearTransientCaches: false);
        SetLegacyViewSuspended(true);
        _hall.Visible = true;
        if (bannerToast != null) _hall.ShowBannerToast(bannerToast, isError);
        _hall.Rebuild();
    }

    internal bool HallIsAppInstalled(uint appId)
    {
        if (appId == 2868840)
        {
            if (_tourSandboxUserRoot != null)
                return InstalledBuild.Read(ActiveGameFolder) != null;
            return _noGameReason == null && _installer?.Pending == null && GameLoader.GameIsPresent;
        }
        return MultiGames.IsInstalled(appId);
    }

    internal bool HallIsSpireAlreadyPrepared() =>
        _tourSandboxUserRoot != null
            ? InstalledBuild.Read(ActiveGameFolder) != null
            : (_noGameReason == null && GameLoader.GameIsPresent);

    internal bool HallIsAppDownloading(uint appId) => _hallDownloadingAppId == appId;

    internal bool HallHasAppPendingDownload(uint appId) =>
        appId == 2868840
            ? (_tourSandboxUserRoot == null && _installer?.Pending != null)
            : MultiGames.HasPartialDownload(appId);

    internal int HallInstalledGamesCount() =>
        SteaMuxCatalog.Games.Count(g => HallIsAppInstalled(g.AppId));

    internal string HallInstalledVersionLabel(uint appId)
    {
        if (appId == 2868840)
        {
            var inst = InstalledBuild.Read(ActiveGameFolder);
            if (inst == null) return "已就绪";
            string branchPrefix = inst.Branch switch
            {
                GameInstaller.BetaBranch => "Beta ",
                GameInstaller.NormalBranch => "正式版 ",
                _ => "",
            };
            return inst.Version is { Length: > 0 } v
                ? $"{branchPrefix}v{v}"
                : (branchPrefix.Length > 0 ? branchPrefix.TrimEnd() : "已就绪");
        }
        return MultiGames.ReadInstalledMeta(appId)?.VersionLabel ?? "已就绪";
    }

    internal (string CurrentBranch, string? BetaBadge, string? StableBadge, string BetaSubtitle, string StableSubtitle) HallReadSpireBranchHints()
    {
        var inst = InstalledBuild.Read(ActiveGameFolder);
        var seen = SteamBuildsSeen.Read(ActiveLauncherFolder);
        string current = inst?.Branch ?? "";
        string stagedPath = ActiveGameFolder.TrimEnd(System.IO.Path.DirectorySeparatorChar) + ".staging";
        var stagedPending = new GameInstaller(stagedPath, GameProfile.Known, () => 0, _ => { }).Pending;

        static string DescribeBranch(BranchBuild? build, InstalledBuild? installed, PendingGameDownload? pendingStage, string branchKey, string baseDesc)
        {
            string pendingNote = pendingStage != null && pendingStage.Branch == branchKey &&
                                 (build == null || pendingStage.Manifest == build.ManifestId)
                ? " · 含待续传进度"
                : "";
            if (build is not { BuildId: > 0 })
                return installed != null && installed.Branch == branchKey && installed.Version.Length > 0
                    ? $"当前 v{installed.Version} · {baseDesc}{pendingNote}"
                    : baseDesc + pendingNote;
            if (installed != null && installed.Branch == branchKey && installed.Manifest == build.ManifestId && installed.Version.Length > 0)
                return $"当前 v{installed.Version} · {baseDesc}{pendingNote}";
            if (GameProfile.ForManifest(build.ManifestId) is { } prof)
                return $"v{prof.Version} · {baseDesc}{pendingNote}";
            return $"Build #{build.BuildId.ToString(CultureInfo.InvariantCulture)} · {baseDesc}{pendingNote}";
        }

        static string? BadgeFor(string branchKey, string currentBranch, InstalledBuild? installed, BranchBuild? branchSeen, BranchBuild? otherSeen)
        {
            if (currentBranch == branchKey)
            {
                bool hasNewer = installed != null && branchSeen is { BuildId: > 0 } && branchSeen.ManifestId != installed.Manifest;
                return hasNewer ? "当前 · 有更新" : "当前已装";
            }
            if (branchSeen is { BuildId: > 0 } && otherSeen is { BuildId: > 0 } && branchSeen.BuildId > otherSeen.BuildId)
                return "较新构建";
            return null;
        }

        return (
            current,
            BadgeFor(GameInstaller.BetaBranch, current, inst, seen?.Beta, seen?.Normal),
            BadgeFor(GameInstaller.NormalBranch, current, inst, seen?.Normal, seen?.Beta),
            DescribeBranch(seen?.Beta, inst, stagedPending, GameInstaller.BetaBranch, "Steam 官方公开测试分支"),
            DescribeBranch(seen?.Normal, inst, stagedPending, GameInstaller.NormalBranch, "Steam 默认稳定分支"));
    }

    internal SteaMuxMergedDlcSummary HallReadMergedDlcs(uint appId) =>
        appId == 2868840 ? SteaMuxMergedDlcSummary.Empty(2868840) : MultiGames.ReadMergedDlcs(appId);

    internal bool HallModsMasterEnabled(uint appId) =>
        appId == 2868840 ? ModLaunchSettings.Read(ActiveLauncherFolder) : MultiGames.IsModsMasterEnabled(appId);

    internal (int EnabledCount, int TotalCount, IReadOnlyList<SteaMuxUnifiedModItem> Items) HallReadUnifiedMods(uint appId)
    {
        if (appId != 2868840)
        {
            var (en, tot, items, _) = MultiGames.ReadMods(appId);
            return (en, tot, items);
        }

        try
        {
            string modInputs = ActiveModInputs;
            string launcherFolder = ActiveLauncherFolder;
            string userRoot = ActiveUserRoot;
            ModPackageImport.Recover(modInputs);
            var selection = ModSelectionSettings.Read(launcherFolder);
            var lastStart = ModStartRecord.Read(launcherFolder);
            var offInGame = ActiveAccountId is { } account ? GameModList.OffInGame(userRoot, account) : null;
            bool masterEnabled = ModLaunchSettings.Read(launcherFolder);
            string? instVer = InstalledBuild.Read(ActiveGameFolder)?.Version;
            var rawItems = ModLibrary.Read(modInputs, selection, masterEnabled, _modsPrepared, _modsChanged, instVer, lastStart, offInGame);
            var manifestsById = ModLibrary.Manifests(modInputs).ToDictionary(m => m.Id, StringComparer.Ordinal);
            var wsRecords = selection.Workshop;

            var mapped = rawItems.Select(i =>
            {
                bool isWs = wsRecords.TryGetValue(i.Id, out var ws);
                string src = isWs ? "创意工坊" : "本地导入";
                string? mVer = manifestsById.TryGetValue(i.Id, out var mf) ? mf.Version : null;
                string ver = isWs && ws != null
                    ? DateTimeOffset.FromUnixTimeSeconds(ws.Updated).ToLocalTime().ToString("MM-dd 更新", CultureInfo.InvariantCulture)
                    : (!string.IsNullOrWhiteSpace(mVer) ? "v" + mVer.TrimStart('v', 'V') : i.Id);
                var status = _skipModsThisStart && i.On && masterEnabled
                    ? new HallModStatus("本次已选择跳过模组", false)
                    : HallModStatus.Describe(i, masterEnabled, _modsSwitchChanged || _modsChanged.Contains(i.Id), lastStart);
                return new SteaMuxUnifiedModItem(i.Id, i.Name, src, ver, i.On, status.Warning ? status.Text : null,
                    isWs ? ws?.Item : null, LoadStatus: status);
            }).ToList();

            return (mapped.Count(m => m.On), mapped.Count, mapped);
        }
        catch
        {
            return (0, 0, []);
        }
    }

    internal (string StatusLine, string CardSubtitle, int BackupCount) HallReadLocalSaveInfo(uint appId)
    {
        var snap = HallReadLocalSaveSnapshot(appId);
        return (snap.StatusLine, snap.CardSubtitle, snap.BackupCount);
    }

    internal SteaMuxLocalSaveSnapshot HallReadLocalSaveSnapshot(uint appId)
    {
        MultiGames.CurrentAccountKey = HallAccountKey;
        bool modsOn = HallModsMasterEnabled(appId);
        var cacheKey = (appId, HallAccountKey, modsOn);
        int epoch = Volatile.Read(ref _hallCacheEpoch);

        if (_saveSnapshotCache.TryGetValue(cacheKey, out var entry))
        {
            if (entry.Epoch != epoch)
                TriggerSaveSnapshotRefresh(cacheKey, epoch);
            return entry.Data;
        }

        TriggerSaveSnapshotRefresh(cacheKey, epoch);
        return new SteaMuxLocalSaveSnapshot(
            ActiveFiles: 0,
            LastModified: null,
            StatusLine: "暂无本机存档",
            CardSubtitle: "游玩或导入存档后，进度默认保存在这台手机",
            BackupCount: 0);
    }

    private void TriggerSaveSnapshotRefresh((uint AppId, string AccountKey, bool ModsOn) cacheKey, int epoch)
    {
        if (!_saveSnapshotRefreshing.TryAdd(cacheKey, 1)) return;
        string userRoot = ActiveUserRoot;
        string? accountId = ActiveAccountId;
        var multiMgr = MultiGames;

        Task.Run(() =>
        {
            try
            {
                var fresh = ComputeLocalSaveSnapshotSync(cacheKey.AppId, cacheKey.AccountKey, cacheKey.ModsOn, userRoot, accountId, multiMgr);
                bool changed = !_saveSnapshotCache.TryGetValue(cacheKey, out var prev) || prev.Data != fresh;
                _saveSnapshotCache[cacheKey] = (epoch, fresh);
                if (changed)
                {
                    Callable.From(() =>
                    {
                        if (_hall != null && GodotObject.IsInstanceValid(_hall) && !_gameStarted)
                            _hall.Rebuild();
                    }).CallDeferred();
                }
            }
            finally
            {
                _saveSnapshotRefreshing.TryRemove(cacheKey, out _);
            }
        }).FireAndForget("Hall save snapshot cache");
    }

    private static SteaMuxLocalSaveSnapshot ComputeLocalSaveSnapshotSync(
        uint appId,
        string accountKey,
        bool modsOn,
        string userRoot,
        string? accountId,
        SteaMuxMultiGameManager multiMgr)
    {
        if (appId != 2868840)
        {
            multiMgr.CurrentAccountKey = accountKey;
            var (files, lastMod, statusLine, cardSub, backups) = multiMgr.ReadLocalSaveDetails(appId);
            return new SteaMuxLocalSaveSnapshot(files, lastMod, statusLine, cardSub, backups);
        }

        string modeTag = modsOn ? "Mod 存档" : "原版存档";
        try
        {
            if (!string.IsNullOrEmpty(accountId) && accountId.All(char.IsAsciiDigit))
            {
                var summary = new SaveImportStore(userRoot).SummarizeLocal(accountId);
                int backups = new SaveBackupStore(userRoot).List(accountId).Count;
                var active = modsOn ? summary.Modded : summary.Standard;
                if (active.Files > 0)
                {
                    if (active.LastChanged is { } ts)
                    {
                        DateTimeOffset local = ts.ToLocalTime();
                        return new SteaMuxLocalSaveSnapshot(
                            active.Files,
                            local,
                            $"已保存到手机 · {local:HH:mm}",
                            $"{modeTag}  ·  {local:MM-dd HH:mm}  ·  {active.Files} 个文件",
                            backups);
                    }
                    return new SteaMuxLocalSaveSnapshot(
                        active.Files,
                        null,
                        "已保存到手机",
                        $"{modeTag}  ·  暂无时间记录  ·  {active.Files} 个文件",
                        backups);
                }
                return new SteaMuxLocalSaveSnapshot(
                    0,
                    null,
                    "暂无本机存档",
                    "游玩或导入存档后，进度默认保存在这台手机",
                    backups);
            }
        }
        catch { }

        return new SteaMuxLocalSaveSnapshot(
            0,
            null,
            "暂无本机存档",
            "游玩或导入存档后，进度默认保存在这台手机",
            0);
    }

    internal (int InstalledCount, string UsedText, string FreeText) HallReadStorageSummary()
    {
        var snap = HallReadStorageSnapshot();
        return (snap.InstalledCount, snap.UsedGamesAndModsText, snap.FreeText);
    }

    internal SteaMuxStorageSnapshot HallReadStorageSnapshot()
    {
        int instCount = HallInstalledGamesCount();
        if (_storageSnapshotDirty)
            TriggerStorageSnapshotRefresh();

        if (_storageSnapshotCache is { } cached)
            return cached with { InstalledCount = instCount };

        return new SteaMuxStorageSnapshot(
            InstalledCount: instCount,
            UsedGamesAndModsText: "统计中...",
            UsedSavesText: "统计中...",
            FreeText: "统计中...",
            HasError: false,
            BackupExclusionVerified: false);
    }

    private void TriggerStorageSnapshotRefresh()
    {
        if (Interlocked.CompareExchange(ref _storageRefreshingFlag, 1, 0) != 0) return;
        string gameDir = ActiveGameFolder;
        string modInputs = ActiveModInputs;
        string userRoot = ActiveUserRoot;
        string launcherFolder = ActiveLauncherFolder;
        var multiMgr = MultiGames;
        int count = HallInstalledGamesCount();

        Task.Run(() =>
        {
            try
            {
                var fresh = ComputeStorageSnapshotSync(count, gameDir, modInputs, userRoot, launcherFolder, multiMgr);
                bool changed = _storageSnapshotCache != fresh;
                _storageSnapshotCache = fresh;
                _storageSnapshotDirty = false;
                if (changed)
                {
                    Callable.From(() =>
                    {
                        if (_hall != null && GodotObject.IsInstanceValid(_hall) && !_gameStarted)
                            _hall.Rebuild();
                    }).CallDeferred();
                }
            }
            finally
            {
                Interlocked.Exchange(ref _storageRefreshingFlag, 0);
            }
        }).FireAndForget("Hall storage snapshot cache");
    }

    private static SteaMuxStorageSnapshot ComputeStorageSnapshotSync(
        int installedCount,
        string gameDir,
        string modInputs,
        string userRoot,
        string launcherFolder,
        SteaMuxMultiGameManager multiMgr)
    {
        bool hasError = false;
        string usedGameModText = "暂时无法获取";
        string usedSaveText = "暂时无法获取";
        string freeText = "暂时无法获取";

        try
        {
            var (multiGameMod, multiSaves) = multiMgr.SplitUsedBytes();
            string cleanGameDir = gameDir.TrimEnd(System.IO.Path.DirectorySeparatorChar);
            long gameModBytes = StrictDirBytes(cleanGameDir)
                              + StrictDirBytes(cleanGameDir + ".staging")
                              + StrictDirBytes(cleanGameDir + ".rollback")
                              + StrictDirBytes(cleanGameDir + GameInstaller.CheckSuffix)
                              + StrictDirBytes(cleanGameDir + ".staging" + GameInstaller.CheckSuffix)
                              + StrictDirBytes(modInputs)
                              + multiGameMod;
            long saveBytes = StrictDirBytes(System.IO.Path.Combine(userRoot, "steam"))
                           + StrictDirBytes(System.IO.Path.Combine(userRoot, "save-backups"))
                           + multiSaves;
            usedGameModText = AppStorage.FormatBytes(gameModBytes);
            usedSaveText = AppStorage.FormatBytes(saveBytes);
        }
        catch
        {
            hasError = true;
        }

        try
        {
            string probePath = System.IO.Directory.Exists(userRoot)
                ? userRoot
                : (System.IO.Path.GetDirectoryName(gameDir) ?? userRoot);
            long free = DeviceStorage.FreeBytes(probePath);
            if (free >= 0)
                freeText = AppStorage.FormatBytes(free);
            else
                hasError = true;
        }
        catch
        {
            hasError = true;
        }

        bool exclusionVerified = false;
        try
        {
            // Enforce and verify BOTH rules:
            // 1. Re-downloadable game/depot/mod folders ARE excluded from iCloud backup;
            // 2. Local save & backup roots (steam/, save-backups/, games/<id>, games/<id>/accounts) are NOT excluded!
            string steamSavesRoot = System.IO.Path.Combine(userRoot, "steam");
            string saveBackupsRoot = System.IO.Path.Combine(userRoot, "save-backups");
            if (System.IO.Directory.Exists(steamSavesRoot)) DeviceStorage.IncludeInBackup(steamSavesRoot);
            if (System.IO.Directory.Exists(saveBackupsRoot)) DeviceStorage.IncludeInBackup(saveBackupsRoot);
            foreach (var g in SteaMuxCatalog.Games.Where(x => x.AppId != 2868840))
            {
                if (System.IO.Directory.Exists(multiMgr.GetGameRoot(g.AppId)))
                    multiMgr.ApplyBackupPolicyForGame(g.AppId);
            }

            bool allSaveRootsIncluded = true;
            foreach (string savePath in new[] { steamSavesRoot, saveBackupsRoot }
                .Concat(SteaMuxCatalog.Games.Where(x => x.AppId != 2868840).SelectMany(x => new[]
                {
                    multiMgr.GetGameRoot(x.AppId),
                    System.IO.Path.Combine(multiMgr.GetGameRoot(x.AppId), "accounts"),
                })))
            {
                if (!System.IO.Directory.Exists(savePath)) continue;
                if (DeviceStorage.IsExcludedFromBackup(savePath) == true)
                {
                    allSaveRootsIncluded = false;
                    break;
                }
            }

            bool anyDepotVerified = false;
            bool allDepotsExcluded = true;
            foreach (string depPath in new[] { gameDir, modInputs }
                .Concat(SteaMuxCatalog.Games.Where(x => x.AppId != 2868840).SelectMany(x => new[]
                {
                    multiMgr.GetDepotFolder(x.AppId),
                    multiMgr.GetModsFolder(x.AppId),
                })))
            {
                if (!System.IO.Directory.Exists(depPath)) continue;
                if (!DeviceStorage.ExcludeFromBackup(depPath) || DeviceStorage.IsExcludedFromBackup(depPath) == false)
                {
                    allDepotsExcluded = false;
                    break;
                }
                anyDepotVerified = true;
            }

            exclusionVerified = allSaveRootsIncluded && allDepotsExcluded && anyDepotVerified;
        }
        catch
        {
            exclusionVerified = false;
        }

        return new SteaMuxStorageSnapshot(
            InstalledCount: installedCount,
            UsedGamesAndModsText: usedGameModText,
            UsedSavesText: usedSaveText,
            FreeText: freeText,
            HasError: hasError,
            BackupExclusionVerified: exclusionVerified);
    }

    internal async Task HallWarmCachesAsync()
    {
        MultiGames.CurrentAccountKey = HallAccountKey;
        int epoch = Volatile.Read(ref _hallCacheEpoch);
        string userRoot = ActiveUserRoot;
        string? accountId = ActiveAccountId;
        string gameDir = ActiveGameFolder;
        string modInputs = ActiveModInputs;
        string launcherFolder = ActiveLauncherFolder;
        var multiMgr = MultiGames;
        int instCount = HallInstalledGamesCount();

        await Task.Run(() =>
        {
            foreach (var g in SteaMuxCatalog.Games)
            {
                bool modsOn = HallModsMasterEnabled(g.AppId);
                var key = (g.AppId, HallAccountKey, modsOn);
                var snap = ComputeLocalSaveSnapshotSync(g.AppId, HallAccountKey, modsOn, userRoot, accountId, multiMgr);
                _saveSnapshotCache[key] = (epoch, snap);
            }
            _storageSnapshotCache = ComputeStorageSnapshotSync(instCount, gameDir, modInputs, userRoot, launcherFolder, multiMgr);
            _storageSnapshotDirty = false;
        });
    }

    private static void EnsureSpirePathWritableOrDeletable(string path, string label, bool directoryOnly = false)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        string full = System.IO.Path.GetFullPath(path.TrimEnd(System.IO.Path.DirectorySeparatorChar));
        if (directoryOnly)
        {
            string probe = full;
            while (!System.IO.Directory.Exists(probe))
            {
                string? parent = System.IO.Path.GetDirectoryName(probe);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, probe, StringComparison.Ordinal)) break;
                probe = parent;
            }
            if (!System.IO.Directory.Exists(probe)) return;
            if ((new System.IO.DirectoryInfo(probe).Attributes & System.IO.FileAttributes.ReadOnly) != 0)
                throw new UnauthorizedAccessException($"{label}受只读保护，无法写入。");
            if (!OperatingSystem.IsWindows())
            {
                const System.IO.UnixFileMode need = System.IO.UnixFileMode.UserWrite | System.IO.UnixFileMode.UserExecute;
                if ((System.IO.File.GetUnixFileMode(probe) & need) != need)
                    throw new UnauthorizedAccessException($"{label}受只读保护，无法写入。");
            }
            return;
        }
        var fi = new System.IO.FileInfo(full);
        bool isLink = fi.LinkTarget != null || new System.IO.DirectoryInfo(full).LinkTarget != null;
        bool isFile = !isLink && System.IO.File.Exists(full);
        bool isDir = !isLink && System.IO.Directory.Exists(full);
        if (!isLink && !isFile && !isDir) return;
        if (System.IO.Path.GetDirectoryName(full) is { Length: > 0 } parentDir && System.IO.Directory.Exists(parentDir))
            EnsureSpirePathWritableOrDeletable(parentDir, label, directoryOnly: true);
        if (isFile)
        {
            if ((fi.Attributes & System.IO.FileAttributes.ReadOnly) != 0)
                throw new UnauthorizedAccessException($"{label}受只读保护，无法删除。");
            return;
        }
        if (!isDir) return;
        EnsureSpirePathWritableOrDeletable(full, label, directoryOnly: true);
        foreach (string child in System.IO.Directory.EnumerateFileSystemEntries(full))
        {
            if (new System.IO.DirectoryInfo(child).LinkTarget == null && System.IO.Directory.Exists(child))
                EnsureSpirePathWritableOrDeletable(child, label);
            else if (new System.IO.FileInfo(child) is { LinkTarget: null } cf && System.IO.File.Exists(child) &&
                     (cf.Attributes & System.IO.FileAttributes.ReadOnly) != 0)
                throw new UnauthorizedAccessException($"{label}受只读保护，无法删除。");
        }
    }

    private static long StrictDirBytes(string path)
    {
        if (!System.IO.Directory.Exists(path)) return 0;
        long sum = 0;
        foreach (var file in SaveBackupStore.EnumerateRegularFiles(path))
        {
            sum += file.Length;
        }
        return sum;
    }

    internal bool ShouldAskBeforeCellular() =>
        HallPrefs.AskBeforeCellular && AppAbout.IsOnCellularNetwork();

    internal void HallToggleModsMaster(uint appId)
    {
        if (appId != 2868840)
        {
            bool nextMulti = !MultiGames.IsModsMasterEnabled(appId);
            MultiGames.SetModsMasterEnabled(appId, nextMulti);
            InvalidateHallDiskCaches();
            RefreshHall(nextMulti ? "已开启 Mod 模式（使用独立 Mod 存档槽）" : "已切回纯净原版存档模式");
            return;
        }

        bool next = !ModLaunchSettings.Read(ActiveLauncherFolder);
        try
        {
            ModLaunchSettings.Write(ActiveLauncherFolder, next);
            _modsSwitchChanged = next != ModLaunchSettings.Enabled;
            _skipModsThisStart = false;
            InvalidateHallDiskCaches();
            RefreshHall(next ? "已开启 Mod 模式（启动游戏时自动加载）" : "已切回原版模式（触控适配依然生效）");
        }
        catch (Exception error)
        {
            RefreshHall("无法保存 Mod 开关：" + error.Message, isError: true);
        }
    }

    internal bool HallIsSingleModUserSelected(uint appId, string id)
    {
        if (appId != 2868840)
            return MultiGames.IsSingleModUserSelected(appId, id);
        try { return ModSelectionSettings.Read(ActiveLauncherFolder).IsEnabled(id); }
        catch { return true; }
    }

    internal async Task HallToggleSingleModAsync(uint appId, string id)
    {
        if (appId != 2868840)
        {
            MultiGames.ToggleSingleMod(appId, id);
            bool nowSelected = MultiGames.IsSingleModUserSelected(appId, id);
            bool masterOn = MultiGames.IsModsMasterEnabled(appId);
            string? warn = MultiGames.ReadMods(appId).Items.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase))?.IssueWarning;
            if (!nowSelected)
                RefreshHall("已关闭该 Mod");
            else if (!masterOn)
                RefreshHall("已记录启用选择，开启上方「启用 Mod」总开关后生效");
            else if (warn != null)
                RefreshHall($"已记录启用选择（{warn}）");
            else
                RefreshHall();
            return;
        }

        if (_modInstalling) return;
        _modInstalling = true;
        try
        {
            var selection = ModSelectionSettings.Read(ActiveLauncherFolder);
            bool on = !selection.IsEnabled(id);
            var next = selection.WithEnabled(id, on);
            if (on && _noGameReason == null && _tourSandboxUserRoot == null)
            {
                string game = GamePreparation.GameFolderOnDisk;
                string? refusal = await Task.Run(() => GameAssemblyPreparation.ForApp(game, includeImportedMods: true, selection: next).CheckMods());
                if (refusal != null)
                {
                    RefreshHall("未开启模组 · " + refusal, isError: true);
                    return;
                }
            }
            next.Write(ActiveLauncherFolder);
            if (on)
                GameModList.EnsureEnabledInGame(ActiveUserRoot, ActiveAccountId, [id]);
            _modsChanged.Add(id);
            InvalidateHallDiskCaches();
            RefreshHall();
        }
        catch (Exception error)
        {
            RefreshHall("切换 Mod 失败：" + error.Message, isError: true);
        }
        finally { _modInstalling = false; }
    }

    internal async Task HallDeleteModAsync(uint appId, string id)
    {
        if (appId != 2868840)
        {
            try
            {
                await Task.Run(() => MultiGames.DeleteSingleMod(appId, id));
                InvalidateHallDiskCaches();
                RefreshHall("已移除 Mod：" + id);
            }
            catch (Exception error)
            {
                bool waitingRecovery = string.Equals(error.Message, SteaMuxMultiGameManager.ModRecoveryPendingMessage, StringComparison.Ordinal);
                RefreshHall(waitingRecovery ? error.Message : "移除 Mod 失败：" + error.Message, isError: !waitingRecovery);
            }
            return;
        }

        if (_modInstalling) return;
        _modInstalling = true;
        try
        {
            string inputs = ActiveModInputs;
            await Task.Run(() => ModPackageImport.Delete(inputs, id));
            ModSelectionSettings.Read(ActiveLauncherFolder).Removed(id).Write(ActiveLauncherFolder);
            _modsChanged.Add(id);
            InvalidateHallDiskCaches();
            RefreshHall("已移除 Mod：" + id);
        }
        catch (Exception error)
        {
            RefreshHall("移除失败：" + error.Message, isError: true);
        }
        finally { _modInstalling = false; }
    }

    internal SteaMuxSaveDeleteTarget HallResolveSaveDeleteTarget(uint appId)
    {
        if (HallSteamPersistenceState == SteamAuthPersistenceState.TemporarilyLocked)
        {
            return new SteaMuxSaveDeleteTarget(
                false,
                null,
                "钥匙串受锁保护",
                "系统钥匙串当前受锁保护，无法确认账号身份，已禁止删除存档以防误删。");
        }

        if (_login.HasUnreadableCredentials)
        {
            return new SteaMuxSaveDeleteTarget(
                false,
                null,
                "凭据读取受限",
                "本机登录凭据当前无法读取或校验，无法确认是否为访客状态，已禁止删除存档以保护数据。");
        }

        if (HallIsSignedIn)
        {
            string? acctId = ActiveAccountId;
            if (string.IsNullOrEmpty(acctId) || !acctId.All(char.IsAsciiDigit))
            {
                return new SteaMuxSaveDeleteTarget(
                    false,
                    null,
                    "账号待核实",
                    "当前无法核实已登录 Steam 账号的数字 ID，已禁止删除存档以保护数据。");
            }
            string label = !string.IsNullOrWhiteSpace(HallAccountName)
                ? $"{HallAccountName} ({acctId})"
                : $"SteamID {acctId}";
            return new SteaMuxSaveDeleteTarget(true, acctId, label, null);
        }

        if (appId == 2868840)
        {
            return new SteaMuxSaveDeleteTarget(
                false,
                null,
                "未登录 Steam",
                "《杀戮尖塔 2》本机存档按 Steam 账号独立存放，未登录状态下无当前账号存档可删。");
        }

        return new SteaMuxSaveDeleteTarget(true, "local", "未登录访客槽位", null);
    }

    internal (long GameBytes, long ModBytes, long SaveBytes) HallMeasureSingleAppBytes(uint appId, string? targetSaveAccountKey = null)
    {
        if (appId != 2868840)
        {
            MultiGames.CurrentAccountKey = HallAccountKey;
            return MultiGames.MeasureAppStorageBytes(appId, targetSaveAccountKey);
        }

        string gameDir = ActiveGameFolder.TrimEnd(System.IO.Path.DirectorySeparatorChar);
        long gBytes = StrictDirBytes(gameDir)
                    + StrictDirBytes(gameDir + ".staging")
                    + StrictDirBytes(gameDir + ".rollback")
                    + StrictDirBytes(gameDir + GameInstaller.CheckSuffix)
                    + StrictDirBytes(gameDir + ".staging" + GameInstaller.CheckSuffix);
        long mBytes = StrictDirBytes(ActiveModInputs);
        long sBytes = 0;
        string? acct = targetSaveAccountKey ?? ActiveAccountId;
        if (!string.IsNullOrEmpty(acct) && acct.All(char.IsAsciiDigit))
        {
            try
            {
                sBytes = new SaveBackupStore(ActiveUserRoot).MeasureAccountCleanupBytes(acct);
            }
            catch { }
        }
        return (gBytes, mBytes, sBytes);
    }

    internal async Task HallClearAllModsAsync(uint appId)
    {
        if (_hallOp != null || _hallDownloadingAppId != null || _modInstalling) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        _modInstalling = true;
        try
        {
            _hall?.CloseSheet();
            var entry = SteaMuxCatalog.Find(appId);
            _hall?.SetBusyOverlay($"正在清空《{entry.TitleZh}》全部已安装 Mod...");
            if (appId != 2868840)
            {
                var (removed, freed) = await Task.Run(() => MultiGames.ClearAllMods(appId), cts.Token);
                _checkLabels.Remove(appId);
                _hall?.SetBusyOverlay(null);
                InvalidateHallDiskCaches();
                await HallWarmCachesAsync();
                RefreshHall(removed > 0
                    ? $"已清空 {removed} 个 Mod，释放 {AppStorage.FormatBytes(freed)}（游戏本体与存档保留不变）"
                    : "已重置模组目录（游戏本体与存档保留不变）");
                return;
            }

            string inputs = ActiveModInputs;
            string launcherFolder = ActiveLauncherFolder;
            var (removedSpire, freedSpire) = await Task.Run(() =>
            {
                ModPackageImport.Recover(inputs);
                long bytes = StrictDirBytes(inputs);
                int count = 0;
                if (System.IO.Directory.Exists(inputs))
                {
                    foreach (string dir in System.IO.Directory.EnumerateDirectories(inputs).ToList())
                    {
                        string name = System.IO.Path.GetFileName(dir);
                        if (!string.IsNullOrEmpty(name) && !name.StartsWith('.')) count++;
                        System.IO.Directory.Delete(dir, recursive: true);
                    }
                    foreach (string file in System.IO.Directory.EnumerateFiles(inputs).ToList())
                    {
                        System.IO.File.Delete(file);
                    }
                }
                ModSelectionSettings.Empty.Write(launcherFolder);
                ModLaunchSettings.Write(launcherFolder, false);
                string? parentRoot = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(inputs));
                if (!string.IsNullOrEmpty(parentRoot))
                {
                    string publishedMods = System.IO.Path.Combine(parentRoot, "mods");
                    if (System.IO.Directory.Exists(publishedMods))
                        ModPackageImport.PublishMods(inputs, publishedMods);
                }
                return (count, bytes);
            }, cts.Token);

            _modsSwitchChanged = ModLaunchSettings.Enabled;
            _skipModsThisStart = false;
            _modsChanged.Clear();
            _modsChanged.Add("*");
            _checkLabels.Remove(2868840);
            _hall?.SetBusyOverlay(null);
            InvalidateHallDiskCaches();
            await HallWarmCachesAsync();
            RefreshHall(removedSpire > 0
                ? $"已清空 {removedSpire} 个 Mod，释放 {AppStorage.FormatBytes(freedSpire)}（游戏本体与存档保留不变）"
                : "已清空模组配置（游戏本体与存档保留不变）");
        }
        catch (Exception error)
        {
            _hall?.SetBusyOverlay(null);
            bool waitingRecovery = string.Equals(error.Message, SteaMuxMultiGameManager.ModRecoveryPendingMessage, StringComparison.Ordinal);
            RefreshHall(waitingRecovery ? error.Message : "清空 Mod 失败：" + error.Message, isError: !waitingRecovery);
        }
        finally
        {
            _modInstalling = false;
            _hallOp = null;
        }
    }

    internal async Task HallUninstallGameAsync(
        uint appId,
        bool alsoClearMods,
        bool alsoDeleteSaves,
        string? confirmedSaveAccountKey)
    {
        if (_hallOp != null || _hallDownloadingAppId != null || _modInstalling) return;
        if (alsoDeleteSaves)
        {
            var preCheck = HallResolveSaveDeleteTarget(appId);
            if (!preCheck.Verified || string.IsNullOrEmpty(confirmedSaveAccountKey) ||
                !string.Equals(preCheck.AccountKey, confirmedSaveAccountKey, StringComparison.Ordinal))
            {
                RefreshHall(preCheck.BlockReason ?? "当前账号状态已变更，已中止卸载与删档操作以保护数据。", isError: true);
                return;
            }
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        var entry = SteaMuxCatalog.Find(appId);
        try
        {
            _hall?.CloseSheet();
            _hall?.SetBusyOverlay($"正在清理《{entry.TitleZh}》本机空间...");
            long totalFreed = 0;

            if (appId != 2868840)
            {
                if (alsoDeleteSaves)
                {
                    var liveBefore = HallResolveSaveDeleteTarget(appId);
                    if (!liveBefore.Verified || !string.Equals(liveBefore.AccountKey, confirmedSaveAccountKey, StringComparison.Ordinal))
                        throw new System.IO.IOException(liveBefore.BlockReason ?? "当前账号已切换，已中止清理以保护数据。");
                    MultiGames.CurrentAccountKey = confirmedSaveAccountKey!;
                }
                else
                {
                    MultiGames.CurrentAccountKey = HallAccountKey;
                }

                totalFreed = await Task.Run(() =>
                {
                    MultiGames.PreflightUninstall(appId, alsoClearMods, alsoDeleteSaves, confirmedSaveAccountKey);
                    if (alsoDeleteSaves)
                    {
                        var liveInWorker = HallResolveSaveDeleteTarget(appId);
                        if (!liveInWorker.Verified || !string.Equals(liveInWorker.AccountKey, confirmedSaveAccountKey, StringComparison.Ordinal))
                            throw new System.IO.IOException(liveInWorker.BlockReason ?? "当前账号已切换，已中止删除存档以保护数据。");
                        MultiGames.CurrentAccountKey = confirmedSaveAccountKey!;
                    }
                    long f = MultiGames.UninstallGameFilesKeepSaves(appId);
                    if (alsoClearMods)
                    {
                        if (alsoDeleteSaves)
                        {
                            var liveBeforeMods = HallResolveSaveDeleteTarget(appId);
                            if (!liveBeforeMods.Verified || !string.Equals(liveBeforeMods.AccountKey, confirmedSaveAccountKey, StringComparison.Ordinal))
                                throw new System.IO.IOException(liveBeforeMods.BlockReason ?? "已卸载游戏本体，但账号状态已变更，Mod 与存档已保留。");
                        }
                        f += MultiGames.ClearAllMods(appId).FreedBytes;
                    }
                    if (alsoDeleteSaves)
                    {
                        var liveBeforeSaves = HallResolveSaveDeleteTarget(appId);
                        if (!liveBeforeSaves.Verified || !string.Equals(liveBeforeSaves.AccountKey, confirmedSaveAccountKey, StringComparison.Ordinal))
                            throw new System.IO.IOException(liveBeforeSaves.BlockReason ?? "当前账号已切换，已保留本机存档与快照。");
                        MultiGames.CurrentAccountKey = confirmedSaveAccountKey!;
                        f += MultiGames.DeleteLocalSavesForAccountVerified(appId, confirmedSaveAccountKey!);
                    }
                    return f;
                }, cts.Token);
                _failedDownloadApps.Remove(appId);
                _checkLabels.Remove(appId);
            }
            int skippedBackupConflicts = 0;
            if (appId == 2868840)
            {
                string gameDir = ActiveGameFolder.TrimEnd(System.IO.Path.DirectorySeparatorChar);
                string inputs = ActiveModInputs;
                string launcherFolder = ActiveLauncherFolder;
                string userRoot = ActiveUserRoot;
                bool isLiveInstaller = _tourSandboxUserRoot == null;

                totalFreed = await Task.Run(() =>
                {
                    if (alsoDeleteSaves)
                    {
                        var liveInWorker = HallResolveSaveDeleteTarget(2868840);
                        if (!liveInWorker.Verified || string.IsNullOrEmpty(confirmedSaveAccountKey) ||
                            !confirmedSaveAccountKey.All(char.IsAsciiDigit) ||
                            !string.Equals(liveInWorker.AccountKey, confirmedSaveAccountKey, StringComparison.Ordinal))
                        {
                            throw new System.IO.IOException(liveInWorker.BlockReason ?? "当前账号已切换，已中止删除存档以保护数据。");
                        }
                    }

                    long f = StrictDirBytes(gameDir)
                           + StrictDirBytes(gameDir + ".staging")
                           + StrictDirBytes(gameDir + ".rollback")
                           + StrictDirBytes(gameDir + GameInstaller.CheckSuffix)
                           + StrictDirBytes(gameDir + ".staging" + GameInstaller.CheckSuffix);

                    // Preflight ALL game, staging, rollback, record, mod-input, and published-mod targets BEFORE deleting a single file!
                    foreach (string target in new[]
                    {
                        gameDir,
                        gameDir + ".staging",
                        gameDir + ".rollback",
                        gameDir + GameInstaller.CheckSuffix,
                        gameDir + ".staging" + GameInstaller.CheckSuffix,
                        gameDir + ".staging" + GameInstaller.RecordSuffix,
                        gameDir + GameInstaller.RecordSuffix,
                    })
                    {
                        EnsureSpirePathWritableOrDeletable(target, "游戏本体或暂存目录");
                    }
                    if (alsoClearMods)
                    {
                        EnsureSpirePathWritableOrDeletable(launcherFolder, "启动器配置目录", directoryOnly: true);
                        EnsureSpirePathWritableOrDeletable(System.IO.Path.Combine(launcherFolder, ModLaunchSettings.FileName + ".partial"), "启动器配置暂存文件");
                        EnsureSpirePathWritableOrDeletable(System.IO.Path.Combine(launcherFolder, "mods-state.json.partial"), "模组配置暂存文件");
                        EnsureSpirePathWritableOrDeletable(inputs, "模组输入目录");
                        EnsureSpirePathWritableOrDeletable(System.IO.Path.Combine(userRoot, "mods"), "已发布模组目录");
                    }

                    if (isLiveInstaller)
                        _installer.Delete();
                    else if (System.IO.Directory.Exists(gameDir))
                        System.IO.Directory.Delete(gameDir, recursive: true);

                    foreach (string extra in new[]
                    {
                        gameDir + ".staging",
                        gameDir + ".rollback",
                        gameDir + GameInstaller.CheckSuffix,
                        gameDir + ".staging" + GameInstaller.CheckSuffix,
                    })
                    {
                        if (System.IO.Directory.Exists(extra))
                            System.IO.Directory.Delete(extra, recursive: true);
                    }
                    foreach (string rec in new[] { gameDir + ".staging" + GameInstaller.RecordSuffix, gameDir + GameInstaller.RecordSuffix })
                    {
                        if (System.IO.File.Exists(rec))
                            System.IO.File.Delete(rec);
                    }

                    if (alsoClearMods)
                    {
                        ModPackageImport.Recover(inputs);
                        f += StrictDirBytes(inputs);
                        if (System.IO.Directory.Exists(inputs))
                            System.IO.Directory.Delete(inputs, recursive: true);
                        ModSelectionSettings.Empty.Write(launcherFolder);
                        ModLaunchSettings.Write(launcherFolder, false);
                        string publishedMods = System.IO.Path.Combine(userRoot, "mods");
                        if (System.IO.Directory.Exists(publishedMods))
                            ModPackageImport.PublishMods(inputs, publishedMods);
                    }

                    if (alsoDeleteSaves && !string.IsNullOrEmpty(confirmedSaveAccountKey) && confirmedSaveAccountKey.All(char.IsAsciiDigit))
                    {
                        var liveBeforeSaves = HallResolveSaveDeleteTarget(2868840);
                        if (!liveBeforeSaves.Verified || !string.Equals(liveBeforeSaves.AccountKey, confirmedSaveAccountKey, StringComparison.Ordinal))
                            throw new System.IO.IOException(liveBeforeSaves.BlockReason ?? "已卸载游戏文件，但账号状态已变更，本机存档与快照已保留。");
                        f += new SaveBackupStore(userRoot).PurgeAccountSavesAndStaging(confirmedSaveAccountKey, out skippedBackupConflicts);
                    }
                    return f;
                }, cts.Token);

                _noGameReason = NoGame;
                _modsPrepared = false;
                if (alsoClearMods)
                {
                    _modsSwitchChanged = ModLaunchSettings.Enabled;
                    _skipModsThisStart = false;
                    _modsChanged.Clear();
                }
                _failedDownloadApps.Remove(2868840);
                _checkLabels.Remove(2868840);
            }

            _hall?.SetBusyOverlay(null);
            _saveSnapshotCache.Clear();
            InvalidateHallDiskCaches();
            await HallWarmCachesAsync();
            string keepNote = alsoDeleteSaves
                ? (skippedBackupConflicts > 0
                    ? $"指定账号存档已清理，另有 {skippedBackupConflicts} 个含其他账号数据的混合目录已安全保留"
                    : "指定账号本机存档与快照已一并清理")
                : "本机存档与快照已完整保留";
            RefreshHall($"已卸载《{entry.TitleZh}》，释放 {AppStorage.FormatBytes(totalFreed)}（{keepNote}）");
        }
        catch (Exception error)
        {
            _hall?.SetBusyOverlay(null);
            _saveSnapshotCache.Clear();
            InvalidateHallDiskCaches();
            await HallWarmCachesAsync();
            RefreshHall("清理未完成：" + error.Message, isError: true);
        }
        finally
        {
            _hallOp = null;
        }
    }

    internal void HallCancelActiveOperation()
    {
        if (_hallDownloadingAppId != 2868840 || _hallDownloadCanPause || _hallSpireRollbackAvailable)
            _hallOp?.Cancel();
        try { _hallBrowseCts?.Cancel(); } catch { }
        try { _hallModDetailCts?.Cancel(); } catch { }
        _attempt?.Cancel();
        HallCancelAuthIfPending();
    }

    private int _hallAccountEpoch;
    private bool _pendingReloginPrompt;
    private int _pendingReloginEpoch;
    private uint? _pendingReloginAppId;
    private string? _pendingReloginAccount;
    private bool _pendingReloginDispatchQueued;

    private void ClearPendingReloginPrompt()
    {
        _pendingReloginPrompt = false;
        _pendingReloginAppId = null;
        _pendingReloginAccount = null;
        _pendingReloginDispatchQueued = false;
    }

    private void AdvanceHallAccountEpochAndClearPendingRelogin()
    {
        Interlocked.Increment(ref _hallAccountEpoch);
        ClearPendingReloginPrompt();
    }

    private void TrySchedulePendingReloginFlush()
    {
        if (!_pendingReloginPrompt || _pendingReloginDispatchQueued) return;
        if (HallHasActiveTransferOrOp) return;
        _pendingReloginDispatchQueued = true;
        Callable.From(FlushPendingReloginPromptIfIdle).CallDeferred();
    }

    private void FlushPendingReloginPromptIfIdle()
    {
        _pendingReloginDispatchQueued = false;
        if (!_pendingReloginPrompt) return;
        if (_pendingReloginEpoch != Volatile.Read(ref _hallAccountEpoch) || HallIsSignedIn || HallIsAuthInFlight)
        {
            ClearPendingReloginPrompt();
            return;
        }
        if (HallHasActiveTransferOrOp)
            return;

        uint? appId = _pendingReloginAppId;
        string? prefill = _pendingReloginAccount ?? HallRememberedAccountName;
        ClearPendingReloginPrompt();
        SyncHallAccountContext(clearTransientCaches: false);
        if (_hall != null && GodotObject.IsInstanceValid(_hall) && !_hall.IsAuthSheetOpen)
            _hall.OpenSteamLoginPromptSheet(appId, prefillAccount: prefill);
    }

    private bool HandleExpiredSteamSessionIfApplicable(Exception error, uint? contextAppId)
    {
        bool expired = error is SteamTokenUnavailableException ||
                       (error is SteamLoginFailedException slf && SteamLoginSession.IsSessionExpiredOrRevoked(slf.Result));
        if (!expired) return false;

        string? lastAccount = HallRememberedAccountName;
        if (!HallHasActiveTransferOrOp && !HallIsSignedIn)
            SyncHallAccountContext(clearTransientCaches: false);
        _pendingReloginPrompt = true;
        _pendingReloginEpoch = Volatile.Read(ref _hallAccountEpoch);
        _pendingReloginAppId ??= contextAppId;
        if (!string.IsNullOrWhiteSpace(lastAccount))
            _pendingReloginAccount = lastAccount;
        RefreshHall("Steam 登录状态已失效，请重新验证登录", isError: true);
        TrySchedulePendingReloginFlush();
        return true;
    }

    internal void HallCancelAuthIfPending()
    {
        Interlocked.Increment(ref _hallAuthGeneration);
        try { _hallAuthCts?.Cancel(); } catch { }
        _hallAuthCts = null;
        try { _hallGuardCodeWait?.TrySetCanceled(); } catch { }
        _hallGuardCodeWait = null;
    }

    /// <summary>Primary button on 03/05: Play (or open Ready &amp; Export sheet for 413150/1942280), or download in-place.</summary>
    internal void HallPrimaryPlayOrDownload(uint appId, bool cellularConfirmed = false)
    {
        if (_hallDownloadingAppId is { } activeDlApp && activeDlApp != 0)
        {
            if (activeDlApp == appId)
            {
                HallCancelActiveOperation();
                return;
            }
            RefreshHall("正在下载另一款游戏，请先等待完成或前往该游戏暂停", isError: false);
            return;
        }

        if (HallIsAppInstalled(appId))
        {
            if (appId != 2868840)
            {
                _hall?.OpenExternalEngineReadySheet(appId);
                return;
            }

            if (_modInstalling || _hallOp != null)
            {
                RefreshHall("当前操作完成后即可启动游戏");
                return;
            }
            if (ModChangesPending && ModChangesNeedReopen)
            {
                ShowReopen(ModChangesReopen, openGameNext: true);
                return;
            }
            if (!HallIsSignedIn)
            {
                _hall?.OpenSteamLoginPromptSheet(appId);
                return;
            }
            Play();
            return;
        }

        if (!HallIsSignedIn)
        {
            _hall?.OpenSteamLoginPromptSheet(appId);
            return;
        }

        if (appId == 2868840 && !HallHasAppPendingDownload(2868840))
        {
            _hall?.OpenSpireBranchSelectSheet(switchingInstalled: false);
            return;
        }

        if (!cellularConfirmed && ShouldAskBeforeCellular())
        {
            var entry = SteaMuxCatalog.Find(appId);
            _hall?.OpenCellularConfirmSheet(
                $"使用移动数据下载《{entry.TitleZh}》？",
                $"当前未连接 Wi-Fi，下载正版游戏文件预计消耗约 {entry.SizeEstimate} 移动数据流量。",
                () => HallPrimaryPlayOrDownload(appId, cellularConfirmed: true));
            return;
        }

        if (appId == 2868840)
            HallRunDownloadSpire2Async(autoEnterAfter: false).FireAndForget("Hall Spire 2 download");
        else
            HallRunDownloadMultiGameAsync(appId).FireAndForget("Hall multi-game download");
    }

    internal void HallStartSpireBranchDownload(string branch, bool switchingInstalled = false, bool cellularConfirmed = false)
    {
        if (_hallDownloadingAppId != null || _hallOp != null)
        {
            RefreshHall("当前已有任务进行中，请稍候");
            return;
        }
        if (!HallIsSignedIn)
        {
            _hall?.OpenSteamLoginPromptSheet(2868840);
            return;
        }
        if (!cellularConfirmed && ShouldAskBeforeCellular())
        {
            var entry = SteaMuxCatalog.Find(2868840);
            string actionTitle = switchingInstalled ? $"使用移动数据切换《{entry.TitleZh}》版本？" : $"使用移动数据下载《{entry.TitleZh}》？";
            _hall?.OpenCellularConfirmSheet(
                actionTitle,
                $"当前未连接 Wi-Fi，下载正版游戏文件预计消耗约 {entry.SizeEstimate} 移动数据流量。",
                () => HallStartSpireBranchDownload(branch, switchingInstalled, cellularConfirmed: true));
            return;
        }

        _hall?.CloseSheet();
        _hall?.NavigateToGameDetailForDownload(2868840);
        if (switchingInstalled && HallIsAppInstalled(2868840))
        {
            HallSwitchSpireBranchAsync(branch).FireAndForget("Hall Spire 2 branch switch");
        }
        else
        {
            HallRunDownloadSpire2Async(autoEnterAfter: false, forceBranch: branch).FireAndForget("Hall Spire 2 branch download");
        }
    }

    private async Task HallSwitchSpireBranchAsync(string branch)
    {
        if (_hallOp != null || _hallDownloadingAppId != null) return;
        string? pinnedAccount = ActiveAccountId;
        if (string.IsNullOrEmpty(pinnedAccount) || !pinnedAccount.All(char.IsAsciiDigit) ||
            (_login != null && (HallSteamPersistenceState == SteamAuthPersistenceState.TemporarilyLocked || _login.HasUnreadableCredentials)))
        {
            RefreshHall("切换版本已中止：当前尚未核实登录的 Steam 账号数字 ID，请先完成账号验证以保护本机存档。", isError: true);
            return;
        }

        using (var backupCts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
        {
            _hallOp = backupCts;
            try
            {
                _hall?.SetBusyOverlay("正在备份本机存档与 Mod 配置...");
                await Task.Run(() =>
                {
                    backupCts.Token.ThrowIfCancellationRequested();
                    if (!string.Equals(ActiveAccountId, pinnedAccount, StringComparison.Ordinal))
                        throw new System.IO.IOException("当前登录账号已变更，已中止切换以保护存档。");
                    CreatePreUpdateBackupFailClosed(2868840, targetBranch: branch);
                    backupCts.Token.ThrowIfCancellationRequested();
                    if (!string.Equals(ActiveAccountId, pinnedAccount, StringComparison.Ordinal))
                        throw new System.IO.IOException("当前登录账号已变更，已中止切换以保护存档。");
                }, backupCts.Token);
                backupCts.Token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException)
            {
                _hall?.SetBusyOverlay(null);
                RefreshHall("已取消版本切换（原版本与本机存档保持不变）", isError: false);
                return;
            }
            catch (Exception error)
            {
                _hall?.SetBusyOverlay(null);
                RefreshHall("切换版本已中止：自动备份未成功（" + error.Message + "）", isError: true);
                return;
            }
            finally
            {
                _hallOp = null;
            }
        }
        _hall?.SetBusyOverlay(null);
        if (_stop.IsCancellationRequested || !string.Equals(ActiveAccountId, pinnedAccount, StringComparison.Ordinal))
        {
            RefreshHall("切换版本已中止：当前账号状态已变更，原版本与本机存档保持不变。", isError: true);
            return;
        }
        string? err = await HallRunDownloadSpire2Async(autoEnterAfter: false, forceBranch: branch, quietSuccess: false, expectedAccountId: pinnedAccount);
        if (err == null && _view.Step != SetupStep.Reopen)
            InvalidateHallDiskCaches();
    }

    internal string HallDescribeExportableDirectory(uint appId)
    {
        if (appId != 2868840)
            return MultiGames.DescribeExportableGameOrMods(appId);

        int count = System.IO.Directory.Exists(ActiveModInputs)
            ? System.IO.Directory.EnumerateDirectories(ActiveModInputs)
                .Count(d => System.IO.Path.GetFileName(d) is { Length: > 0 } nm && !nm.StartsWith('.'))
            : 0;
        return count > 0 ? $"已整理 {count} 个 Mod" : "暂无可导出 Mod";
    }

    internal async Task HallExportMergedDepotAsync(uint appId)
    {
        var entry = SteaMuxCatalog.Find(appId);
        if (_hallOp != null) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        try
        {
            _hall?.CloseSheet();
            _hall?.SetBusyOverlay($"正在打包《{entry.TitleZh}》目录...");
            string zipPath = await Task.Run(() =>
            {
                if (appId != 2868840)
                    return MultiGames.ExportMergedDepotArchive(entry, cts.Token);

                string inputs = ActiveModInputs;
                ModPackageImport.Recover(inputs);
                var dirs = System.IO.Directory.Exists(inputs)
                    ? System.IO.Directory.EnumerateDirectories(inputs)
                        .Where(d => System.IO.Path.GetFileName(d) is { Length: > 0 } nm && !nm.StartsWith('.'))
                        .OrderBy(d => System.IO.Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)
                        .ToList()
                    : [];
                if (dirs.Count == 0)
                    throw new System.IO.DirectoryNotFoundException("当前还没有可导出的模组目录。");
                string outDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "steamux-exported-games");
                System.IO.Directory.CreateDirectory(outDir);
                string outZip = System.IO.Path.Combine(outDir, $"Slay-the-Spire-2-2868840-Mods.zip");
                string partial = outZip + ".partial";
                if (System.IO.File.Exists(partial)) System.IO.File.Delete(partial);
                using (var z = System.IO.Compression.ZipFile.Open(partial, System.IO.Compression.ZipArchiveMode.Create))
                {
                    foreach (string d in dirs)
                    {
                        string id = System.IO.Path.GetFileName(d);
                        foreach (string f in System.IO.Directory.EnumerateFiles(d, "*", System.IO.SearchOption.AllDirectories))
                        {
                            cts.Token.ThrowIfCancellationRequested();
                            string rel = System.IO.Path.GetRelativePath(d, f).Replace('\\', '/');
                            System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(z, f, $"Mods/{id}/{rel}", System.IO.Compression.CompressionLevel.Fastest);
                        }
                    }
                }
                System.IO.File.Move(partial, outZip, overwrite: true);
                return outZip;
            }, cts.Token);
            _hall?.SetBusyOverlay(null);
            if (!ShareSheet.Open(zipPath))
                RefreshHall($"已生成导出文件：{System.IO.Path.GetFileName(zipPath)}", isError: false);
        }
        catch (OperationCanceledException)
        {
            _hall?.SetBusyOverlay(null);
        }
        catch (Exception error)
        {
            _hall?.SetBusyOverlay(null);
            RefreshHall("导出目录失败：" + error.Message, isError: true);
        }
        finally { _hallOp = null; }
    }

    internal async Task HallPrecheckSteamRoutesAsync(bool forceRefresh = true)
    {
        int checkAuthGen = Volatile.Read(ref _hallAuthGeneration);
        try
        {
            var summary = await PolicyServerListProvider.Shared.ProbeAndRankAsync(_stop.Token, forceRefresh: forceRefresh);
            Callable.From(() =>
            {
                if (_hall == null || !GodotObject.IsInstanceValid(_hall)) return;
                if (_hallAuthCts != null || checkAuthGen != Volatile.Read(ref _hallAuthGeneration)) return;
                if (summary.AllUnreachable)
                {
                    _hall.UpdateAuthSheetStatus("连不上 Steam，请检查网络", spinning: false, isError: true, showRetry: true);
                }
                else if (summary.IsSlowOrDegraded)
                {
                    _hall.UpdateAuthSheetStatus("当前网络延迟较高，登录时将自动优选可用节点", spinning: false, isError: false, showRetry: false);
                }
                else
                {
                    _hall.UpdateAuthSheetStatus("", spinning: false, isError: false, showRetry: false);
                }
            }).CallDeferred();
        }
        catch { }
    }

    internal async Task HallSignInPasswordAsync(string account, string password, bool keepSignedIn = true)
    {
        if (_hallOp != null || _hallDownloadingAppId != null)
        {
            _hall?.SetAuthInputsEditable(true);
            _hall?.UpdateAuthSheetStatus("当前有下载或资源准备任务进行中，请等待完成或取消后再切换账号。", spinning: false, isError: true);
            RefreshHall("当前有下载或资源准备任务进行中，已阻止切换 Steam 账号以保护存档。", isError: true);
            return;
        }
        HallCancelAuthIfPending();
        int authGen = Interlocked.Increment(ref _hallAuthGeneration);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallAuthCts = cts;
        try
        {
            _login.DisconnectActiveConnection();
            _hall?.SetAuthInputsEditable(false);
            _hall?.UpdateAuthSheetStatus("正在优选节点连接 Steam...", spinning: true);
            var guard = new HallGuardBridge(this, cts.Token);
            await _login.SignInWithPasswordGeneralAsync(
                account,
                password,
                guard,
                cts.Token,
                msg => Callable.From(() =>
                {
                    if (!cts.IsCancellationRequested && authGen == Volatile.Read(ref _hallAuthGeneration))
                        _hall?.UpdateAuthSheetStatus(msg, spinning: true);
                }).CallDeferred(),
                keepSignedIn: keepSignedIn);
            if (authGen != Volatile.Read(ref _hallAuthGeneration)) return;
            AdvanceHallAccountEpochAndClearPendingRelogin();
            _failedDownloadApps.Clear();
            SyncHallAccountContext(clearTransientCaches: true);
            _hall?.CloseSheet();
            string loginToast = _login.DidPersistenceFallbackToSessionOnly
                ? $"已登录 Steam：{_login.AccountName}（钥匙串受限，仅本次可用）"
                : (!keepSignedIn
                    ? $"已登录 Steam：{_login.AccountName}（仅本次可用）"
                    : $"已登录 Steam：{_login.AccountName}");
            RefreshHall(loginToast);
        }
        catch (OperationCanceledException)
        {
            if (authGen == Volatile.Read(ref _hallAuthGeneration))
            {
                _hall?.SetAuthInputsEditable(true);
                _hall?.UpdateAuthSheetStatus("已取消登录", spinning: false);
            }
        }
        catch (Exception error)
        {
            if (!ReferenceEquals(_hallAuthCts, cts) || authGen != Volatile.Read(ref _hallAuthGeneration))
                return;
            _hallGuardCodeWait = null;
            _hall?.SetAuthInputsEditable(true);
            _hall?.UpdateAuthSheetStatus(
                SignInFailure.DescribeZh(error, "手机"),
                spinning: false,
                isError: true,
                showRetry: error is TimeoutException or System.Net.Http.HttpRequestException);
        }
        finally
        {
            if (ReferenceEquals(_hallAuthCts, cts))
            {
                _hallGuardCodeWait = null;
                _hallAuthCts = null;
            }
        }
    }

    internal void HallSubmitGuardCode(string code)
    {
        var waiter = _hallGuardCodeWait;
        if (waiter == null)
        {
            _hall?.UpdateAuthSheetStatus("本次登录确认已过期，请重新登录。", spinning: false, isError: true);
            return;
        }
        if (waiter.Task.IsCompleted)
        {
            if (_hallAuthCts != null)
            {
                _hall?.UpdateAuthSheetStatus("正在向 Steam 核验安全令...", spinning: true);
                return;
            }
            _hall?.UpdateAuthSheetStatus("本次登录确认已过期，请重新登录。", spinning: false, isError: true);
            return;
        }
        waiter.TrySetResult(code.Trim().ToUpperInvariant());
        _hall?.UpdateAuthSheetStatus("正在向 Steam 核验安全令...", spinning: true);
    }

    internal async Task HallSignOutAsync()
    {
        if (_hallOp != null || _hallDownloadingAppId != null || _modInstalling)
        {
            RefreshHall("当前有下载或资源准备任务进行中，请等待完成或取消后再退出账号。", isError: true);
            return;
        }
        HallCancelAuthIfPending();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        try
        {
            _hall?.SetBusyOverlay("正在退出 Steam 账号...");
            var signOutRes = await _login.SignOutAsync(cts.Token);
            SyncHallAccountContext(clearTransientCaches: true);
            _hall?.SetBusyOverlay(null);
            if (!signOutRes.Forgotten)
            {
                RefreshHall("旧账号仍在（系统钥匙串暂无法清除旧登录态），请解锁设备后重试", isError: true);
                return;
            }
            AdvanceHallAccountEpochAndClearPendingRelogin();
            _hall?.CloseSheet();
            RefreshHall("已退出当前 Steam 账号（各账号本地存档已独立保留）");
        }
        finally { _hallOp = null; }
    }

    internal const string CancelledUpdateSentinel = "已取消下载";

    /// <summary>Runs Spire 2 (2868840) Steam depot download + ASTC texture conversion with in-place button progress (Screen 05).</summary>
    internal async Task<string?> HallRunDownloadSpire2Async(bool autoEnterAfter, string? forceBranch = null, bool quietSuccess = false,
        bool allowInPlaceOverwriteWhenLowSpace = false, string? modWarning = null, string? expectedAccountId = null)
    {
        if (_hallDownloadingAppId != null || _hallOp != null) return "当前已有下载任务进行中";
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        _failedDownloadApps.Remove(2868840);
        _hallDownloadingAppId = 2868840;
        _hallDownloadCanPause = true;
        _hallSpireRollbackAvailable = false;
        _hallDownloadFraction = 0.01;
        _hallDownloadTitle = "正在核验入库状态";
        _hallDownloadDetail = "直连 Steam 验证账号授权...";
        RefreshHall();

        bool hadInstalledPlayableGame = HallIsAppInstalled(2868840);
        bool userConfirmedLowSpaceOverwrite = allowInPlaceOverwriteWhenLowSpace;
        string? targetBranchForRetry = forceBranch;
        string liveGameFolder = ActiveGameFolder.TrimEnd(System.IO.Path.DirectorySeparatorChar);
        string stagedGameFolder = liveGameFolder + ".staging";
        bool swappedWithRollback = false;
        var stagedInstaller = new GameInstaller(
            stagedGameFolder,
            GameProfile.Known,
            () => DeviceStorage.FreeBytes(System.IO.Path.GetDirectoryName(liveGameFolder)!),
            folder => DeviceStorage.ExcludeFromBackup(folder));

        bool steamAuthPhase = false;
        try
        {
            steamAuthPhase = true;
            await _login.ConnectAndVerifyAsync(cts.Token);
            steamAuthPhase = false;
            SyncHallAccountContext(clearTransientCaches: false);
            void EnsureAccountUnchanged()
            {
                if (!string.IsNullOrEmpty(expectedAccountId) &&
                    !string.Equals(ActiveAccountId, expectedAccountId, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("已登录 Steam 账号与切换前备份账号不一致，已中止下载以保护存档。");
                }
            }
            EnsureAccountUnchanged();
            if (string.IsNullOrEmpty(expectedAccountId) && _installer.Pending is { } pendingResume)
            {
                await Task.Run(() => EnsurePendingPreUpdateBackupVerified(pendingResume), cts.Token);
                expectedAccountId = ActiveAccountId;
            }
            UpdateInlineProgress(0.03, "正在读取仓库清单", "正在获取《杀戮尖塔 2》最新构建...");

            GameVersionCheck chosenCheck;
            if (_installer.Pending is { } pending && forceBranch == null)
            {
                chosenCheck = _installer.CheckPending(pending);
            }
            else
            {
                steamAuthPhase = true;
                var builds = await _install.ReadBuildsAsync(cts.Token);
                steamAuthPhase = false;
                try { SteamBuildsSeen.Write(ActiveLauncherFolder, builds); } catch { }
                string branch = (forceBranch ?? Installed?.Branch) is { Length: > 0 } b ? b : GameInstaller.NormalBranch;
                var candidate = forceBranch is { Length: > 0 }
                    ? builds.For(forceBranch)
                    : (builds.For(branch) ?? builds.Normal ?? builds.Beta);
                if (candidate == null)
                    throw new InvalidOperationException("当前所选 Steam 分支暂无可用构建。");

                if (hadInstalledPlayableGame && stagedInstaller.Pending is { } stagedPending)
                {
                    if (stagedPending.Manifest == candidate.ManifestId &&
                        string.Equals(stagedPending.Branch, candidate.Branch, StringComparison.OrdinalIgnoreCase))
                    {
                        chosenCheck = stagedInstaller.CheckPending(stagedPending);
                    }
                    else
                    {
                        stagedInstaller.Delete();
                        chosenCheck = _installer.Check(candidate);
                    }
                }
                else if (!hadInstalledPlayableGame && _installer.Pending is { } livePending)
                {
                    if (livePending.Manifest == candidate.ManifestId &&
                        string.Equals(livePending.Branch, candidate.Branch, StringComparison.OrdinalIgnoreCase))
                    {
                        chosenCheck = _installer.CheckPending(livePending);
                    }
                    else
                    {
                        _installer.Delete();
                        chosenCheck = _installer.Check(candidate);
                    }
                }
                else
                {
                    chosenCheck = _installer.Check(candidate);
                }
                if (chosenCheck.Problem != GameVersionProblem.None)
                    throw new InvalidOperationException("当前所选 Steam 分支暂无可用构建。");
            }

            targetBranchForRetry = forceBranch ?? chosenCheck.Build?.Branch;

            steamAuthPhase = true;
            using var depot = await SteamDepot.OpenAsync(_login.Connection, SteamApp.Id, GameLayout.Depot,
                chosenCheck.Build!.ManifestId, chosenCheck.Build.Branch, cts.Token);
            steamAuthPhase = false;

            var livePlan = _installer.Plan(chosenCheck.Profile, depot.Manifest);
            chosenCheck = _installer.CheckSpace(chosenCheck, livePlan);
            if (chosenCheck.Problem == GameVersionProblem.NotEnoughSpace)
            {
                throw new SteaMuxInsufficientSpaceException($"手机剩余存储空间不足：需要约 {AppStorage.FormatBytes(chosenCheck.RequiredBytes)}。");
            }

            // Prefer staged side-by-side update whenever an existing build is playable and free space can hold staging,
            // so interrupting after Begin or mid-download NEVER removes or breaks the existing playable build!
            bool useStagedInstaller = false;
            if (hadInstalledPlayableGame && _installer.Pending == null)
            {
                var stagedPlanCheck = stagedInstaller.Plan(chosenCheck.Profile, depot.Manifest);
                var stagedSpace = stagedInstaller.CheckSpace(chosenCheck, stagedPlanCheck);
                if (stagedSpace.Problem == GameVersionProblem.None)
                {
                    useStagedInstaller = true;
                }
                else if (!allowInPlaceOverwriteWhenLowSpace)
                {
                    if (_hall == null)
                        throw new OperationCanceledException(cts.Token);

                    var confirmTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    using var cancelReg = cts.Token.Register(() => confirmTcs.TrySetCanceled(cts.Token));
                    _hallDownloadingAppId = null;
                    RefreshHall();
                    _hall.OpenLowSpaceOverwriteConfirmSheet(
                        () => confirmTcs.TrySetResult(true),
                        () => confirmTcs.TrySetResult(false));

                    bool confirmed = await confirmTcs.Task;
                    if (!confirmed)
                        throw new OperationCanceledException(cts.Token);

                    userConfirmedLowSpaceOverwrite = true;
                    _hallDownloadingAppId = 2868840;
                    _hallDownloadCanPause = true;
                    UpdateInlineProgress(0.04, "正在准备覆盖更新", "已确认释放旧版空间，正在校验下载计划...");
                    RefreshHall();
                }
            }

            GameInstaller activeInstaller = useStagedInstaller ? stagedInstaller : _installer;
            var plan = useStagedInstaller ? stagedInstaller.Plan(chosenCheck.Profile, depot.Manifest) : livePlan;

            if (!chosenCheck.Tested)
            {
                UpdateInlineProgress(0.05, "正在预检兼容补丁", "核对新版程序集与移动端触控层...");
                chosenCheck = await activeInstaller.CheckCodeAsync(chosenCheck, plan, depot, GamePreparation.CheckCodeAsync, cts.Token);
                if (chosenCheck.Problem != GameVersionProblem.None)
                    throw new InvalidOperationException("该游戏版本暂不兼容：" + chosenCheck.Reason);
            }

            EnsureAccountUnchanged();
            await Task.Run(() =>
            {
                BindPreUpdateBackupManifest(chosenCheck.Build!.Branch, chosenCheck.Build.ManifestId);
                activeInstaller.Begin(chosenCheck.Build!.Branch, chosenCheck.Build.ManifestId, chosenCheck.Build.BuildId);
                activeInstaller.TakeCheckedCode(chosenCheck.Build.ManifestId, plan);
            }, cts.Token);

            // Queue one UI action per sample, not one per percent or per worker.
            // Dispose/Complete before the next phase so late callbacks cannot rewind the card.
            UpdateInlineProgress(DownloadStart, "正在下载游戏", "正在核对本地文件 · 点按可暂停");
            var rate = new DepotTransferRate();
            _hallTransferRate = rate;
            using (var bytes = new InstallProgress(action => Callable.From(action).CallDeferred(), (done, total) =>
            {
                if (cts.IsCancellationRequested || _hallOp != cts) return;
                double f = done / (double)Math.Max(1, total);
                UpdateInlineProgress(DownloadStart + (DownloadEnd - DownloadStart) * f,
                    "正在下载游戏", $"{InstallProgress.FormatBytes(done)} / {InstallProgress.FormatBytes(total)}  ·  点按可暂停");
            }))
            {
                await activeInstaller.DownloadAsync(plan, depot, bytes.Report, cts.Token, transferRate: rate);
                cts.Token.ThrowIfCancellationRequested();
                bytes.Complete();
            }
            _hallTransferRate = null;

            EnsureAccountUnchanged();
            if (useStagedInstaller)
            {
                SwapStagedSpire2GameFolderWithRollback(liveGameFolder, stagedGameFolder);
                swappedWithRollback = true;
                _hallSpireRollbackAvailable = true;
            }

            _hallDownloadCanPause = false;
            _noGameReason = NoGame;
            UpdateInlineProgress(DownloadEnd, "正在优化贴图", "游戏文件已下载，正在准备本机资源");
            RefreshHall();
            PreparationResult prepared;
            using (var textures = new InstallProgress(action => Callable.From(action).CallDeferred(), (done, total) =>
            {
                if (cts.IsCancellationRequested || _hallOp != cts) return;
                double f = done / (double)Math.Max(1, total);
                UpdateInlineProgress(DownloadEnd + (TexturesEnd - DownloadEnd) * f,
                    done < total ? "正在优化贴图" : "正在整理资源",
                    done < total ? $"已处理 {done} / {total} 张贴图" : "贴图处理完成，正在写入游戏文件");
            }))
            {
                prepared = await GamePreparation.RunAsync((done, total) => textures.Report(done, total));
                textures.Complete();
            }

            if (cts.IsCancellationRequested && swappedWithRollback)
                throw new OperationCanceledException(cts.Token);
            EnsureAccountUnchanged();

            if (prepared.Status != PreparationStatus.Prepared && prepared.Status != PreparationStatus.Cached)
                throw new InvalidOperationException(prepared.Message ?? "游戏资源准备失败，请重试。");

            _noGameReason = null;
            _modsPrepared = true;
            InvalidateHallDiskCaches();

            if (prepared.Status == PreparationStatus.Prepared)
            {
                UpdateInlineProgress(TexturesEnd, "正在检查游戏文件", "检查完成后将准备画面特效");
                bool mounted = await FinishSetupAsync(continueDownload: true, modWarning: modWarning);
                if (!mounted)
                {
                    _hallDownloadingAppId = null;
                    if (swappedWithRollback)
                    {
                        RestoreSpire2RollbackFolder(liveGameFolder);
                        swappedWithRollback = false;
                        _hallSpireRollbackAvailable = false;
                        _noGameReason = null;
                        InvalidateHallDiskCaches();
                        RefreshHall();
                    }
                    RefreshHall("游戏文件校验失败，请重试", isError: true);
                    return "游戏资源包挂载校验未通过，请重试";
                }
                CleanupSpire2RollbackFolder(liveGameFolder);
                swappedWithRollback = false;
                _hallSpireRollbackAvailable = false;
                return null;
            }

            CleanupSpire2RollbackFolder(liveGameFolder);
            swappedWithRollback = false;
            _hallSpireRollbackAvailable = false;
            UpdateInlineProgress(1, "游戏已就绪", "下载和本机准备已完成");
            _hallDownloadingAppId = null;
            _failedDownloadApps.Remove(2868840);
            if (!quietSuccess)
                RefreshHall("《杀戮尖塔 2》已就绪，存档默认保存在本机");
            if (autoEnterAfter) Play();
            return null;
        }
        catch (OperationCanceledException)
        {
            if (swappedWithRollback)
            {
                RestoreSpire2RollbackFolder(liveGameFolder);
                swappedWithRollback = false;
                _hallSpireRollbackAvailable = false;
                _noGameReason = null;
            }
            _hallDownloadingAppId = null;
            InvalidateHallDiskCaches();
            if (!quietSuccess)
            {
                string cancelNote = HallIsAppInstalled(2868840)
                    ? "已暂停更新下载，现有旧版仍可直接游玩，下次更新可断点续传"
                    : "已暂停下载：游戏本体尚未下载完成，存档已保留，请继续下载后再游玩";
                RefreshHall(cancelNote);
            }
            else
            {
                RefreshHall();
            }
            return CancelledUpdateSentinel;
        }
        catch (UnauthorizedAccessException authError) when (steamAuthPhase)
        {
            if (swappedWithRollback)
            {
                RestoreSpire2RollbackFolder(liveGameFolder);
                swappedWithRollback = false;
                _hallSpireRollbackAvailable = false;
                _noGameReason = null;
            }
            _hallDownloadingAppId = null;
            // Distinguish genuine lack of game license from post-ownership depot key / manifest code rejection!
            bool depotAuthRejectedAfterOwnership = authError.Message.Contains("文件清单授权码", StringComparison.Ordinal) ||
                                                   authError.Message.Contains("仓库解密密钥", StringComparison.Ordinal);
            if (depotAuthRejectedAfterOwnership)
            {
                if (!HallIsAppInstalled(2868840))
                    _failedDownloadApps.Add(2868840);
                RefreshHall("下载授权未就绪：" + authError.Message, isError: true);
                string? retryBranch = targetBranchForRetry;
                bool retryLowSpace = userConfirmedLowSpaceOverwrite;
                string? retryAccount = expectedAccountId;
                bool incompleteLocal = !HallIsAppInstalled(2868840) && _installer.Pending != null;
                _hall?.OpenQueryFailureRetrySheet(
                    2868840,
                    authError.Message,
                    () => HallRetrySpire2Download(autoEnterAfter, retryBranch, retryLowSpace, expectedAccountId: retryAccount),
                    incompleteDownloadPending: incompleteLocal);
                return authError.Message;
            }
            RefreshHall();
            _hall?.OpenNotOwnedSheet(2868840);
            return "当前 Steam 账号未拥有《杀戮尖塔 2》";
        }
        catch (Exception error)
        {
            if (swappedWithRollback)
            {
                RestoreSpire2RollbackFolder(liveGameFolder);
                swappedWithRollback = false;
                _hallSpireRollbackAvailable = false;
                _noGameReason = null;
            }
            _hallDownloadingAppId = null;
            if (!HallIsAppInstalled(2868840))
                _failedDownloadApps.Add(2868840);
            InvalidateHallDiskCaches();
            if (HandleExpiredSteamSessionIfApplicable(error, 2868840))
                return "Steam 登录状态已失效";

            if (!quietSuccess)
                RefreshHall("下载中断：" + error.Message, isError: true);
            else
                RefreshHall();

            bool incompleteLocalGame = !HallIsAppInstalled(2868840) && _installer.Pending != null;
            if (error is SteaMuxInsufficientSpaceException)
            {
                _hall?.OpenInsufficientSpaceSheet(2868840, error.Message);
            }
            else if (error is TimeoutException or System.IO.IOException or UnauthorizedAccessException or System.Net.Http.HttpRequestException)
            {
                string? retryBranch = targetBranchForRetry;
                bool retryLowSpace = userConfirmedLowSpaceOverwrite;
                string? retryAccount = expectedAccountId;
                _hall?.OpenQueryFailureRetrySheet(
                    2868840,
                    error.Message,
                    () => HallRetrySpire2Download(autoEnterAfter, retryBranch, retryLowSpace, expectedAccountId: retryAccount),
                    incompleteDownloadPending: incompleteLocalGame);
            }
            return error.Message;
        }
        finally
        {
            _hallDownloadingAppId = null;
            _hallDownloadCanPause = true;
            _hallSpireRollbackAvailable = false;
            _hallTransferRate = null;
            _hallOp = null;
            try { _installer.DeleteCheckedCode(); } catch { }
            try { stagedInstaller.DeleteCheckedCode(); } catch { }
        }
    }

    private void HallRetrySpire2Download(
        bool autoEnterAfter,
        string? retryBranch,
        bool allowInPlaceOverwriteWhenLowSpace,
        bool cellularConfirmed = false,
        string? expectedAccountId = null)
    {
        if (!cellularConfirmed && ShouldAskBeforeCellular())
        {
            var entry = SteaMuxCatalog.Find(2868840);
            _hall?.OpenCellularConfirmSheet(
                $"使用移动数据继续《{entry.TitleZh}》下载？",
                $"当前未连接 Wi-Fi，继续下载预计消耗移动数据流量（约 {entry.SizeEstimate} 以内，已下载分块将自动续传）。",
                () => HallRetrySpire2Download(autoEnterAfter, retryBranch, allowInPlaceOverwriteWhenLowSpace, cellularConfirmed: true, expectedAccountId: expectedAccountId));
            return;
        }

        HallRunDownloadSpire2Async(
            autoEnterAfter,
            retryBranch,
            quietSuccess: false,
            allowInPlaceOverwriteWhenLowSpace: allowInPlaceOverwriteWhenLowSpace,
            expectedAccountId: expectedAccountId)
            .FireAndForget("Retry Spire 2 download");
    }

    internal static void SwapStagedSpire2GameFolderWithRollback(string liveGameFolder, string stagedGameFolder)
    {
        string rollback = liveGameFolder + ".rollback";
        if (System.IO.Directory.Exists(rollback))
            System.IO.Directory.Delete(rollback, recursive: true);
        bool hadLive = System.IO.Directory.Exists(liveGameFolder);
        if (hadLive)
            System.IO.Directory.Move(liveGameFolder, rollback);
        try
        {
            System.IO.Directory.Move(stagedGameFolder, liveGameFolder);
            DeviceStorage.ExcludeFromBackup(liveGameFolder);
        }
        catch
        {
            if (hadLive && System.IO.Directory.Exists(rollback) && !System.IO.Directory.Exists(liveGameFolder))
                System.IO.Directory.Move(rollback, liveGameFolder);
            throw;
        }
    }

    internal static void RestoreSpire2RollbackFolder(string liveGameFolder)
    {
        string rollback = liveGameFolder + ".rollback";
        if (!System.IO.Directory.Exists(rollback))
            return;
        if (System.IO.Directory.Exists(liveGameFolder))
        {
            try { System.IO.Directory.Delete(liveGameFolder, recursive: true); } catch { }
        }
        if (!System.IO.Directory.Exists(liveGameFolder))
        {
            System.IO.Directory.Move(rollback, liveGameFolder);
            DeviceStorage.ExcludeFromBackup(liveGameFolder);
        }
    }

    internal static void CleanupSpire2RollbackFolder(string liveGameFolder)
    {
        string rollback = liveGameFolder + ".rollback";
        if (System.IO.Directory.Exists(rollback))
        {
            try { System.IO.Directory.Delete(rollback, recursive: true); } catch { }
        }
    }

    internal static void CommitStagedSpire2GameFolder(string liveGameFolder, string stagedGameFolder)
    {
        SwapStagedSpire2GameFolderWithRollback(liveGameFolder, stagedGameFolder);
        CleanupSpire2RollbackFolder(liveGameFolder);
    }

    /// <summary>Runs Stardew Valley (413150) or Brotato (1942280) Steam depot + Multi-DLC auto-merge download.</summary>
    internal async Task<string?> HallRunDownloadMultiGameAsync(uint appId, string? forceBranch = null, bool showReadySheetAfter = true, bool quietSuccess = false)
    {
        if (_hallDownloadingAppId != null || _hallOp != null) return "当前已有下载任务进行中";
        var entry = SteaMuxCatalog.Find(appId);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        _failedDownloadApps.Remove(appId);
        _hallDownloadingAppId = appId;
        _hallDownloadFraction = 0.01;
        _hallDownloadTitle = "正在下载游戏文件";
        _hallDownloadDetail = $"正在直连 Steam 核对《{entry.TitleZh}》与所购 DLC...";
        RefreshHall();

        try
        {
            MultiGames.CurrentAccountKey = HallAccountKey;
            var merged = await MultiGames.DownloadFromSteamAsync(
                _login,
                entry,
                forceBranch,
                (frac, title, detail) =>
                {
                    Callable.From(() =>
                    {
                        if (_hallOp == cts && !cts.IsCancellationRequested && _hallDownloadingAppId == appId &&
                            frac >= _hallDownloadFraction)
                            UpdateInlineProgress(frac, title, detail);
                    }).CallDeferred();
                },
                cts.Token);

            _hallDownloadingAppId = null;
            InvalidateHallDiskCaches();
            string dlcToast = merged.MergedDlcCount > 0 ? $"（已自动合并 {merged.MergedDlcCount} 个正版 DLC）" : "";
            if (!quietSuccess)
                RefreshHall($"《{entry.TitleZh}》正版文件已就绪{dlcToast}");
            if (showReadySheetAfter)
                _hall?.OpenExternalEngineReadySheet(appId);
            return null;
        }
        catch (OperationCanceledException)
        {
            _hallDownloadingAppId = null;
            if (!quietSuccess)
                RefreshHall("已暂停下载，已下载分块已保留，下次点击可继续");
            return "已取消下载";
        }
        catch (UnauthorizedAccessException authError)
        {
            _hallDownloadingAppId = null;
            bool depotAuthRejectedAfterOwnership = authError.Message.Contains("文件清单授权码", StringComparison.Ordinal) ||
                                                   authError.Message.Contains("仓库解密密钥", StringComparison.Ordinal);
            if (depotAuthRejectedAfterOwnership)
            {
                if (!MultiGames.IsInstalled(appId))
                    _failedDownloadApps.Add(appId);
                RefreshHall("下载授权未就绪：" + authError.Message, isError: true);
                bool incompleteMultiAuth = !MultiGames.IsInstalled(appId) && MultiGames.HasPartialDownload(appId);
                _hall?.OpenQueryFailureRetrySheet(
                    appId,
                    authError.Message,
                    () => HallRetryMultiGameDownload(appId, forceBranch, showReadySheetAfter),
                    incompleteDownloadPending: incompleteMultiAuth);
                return authError.Message;
            }
            RefreshHall();
            _hall?.OpenNotOwnedSheet(appId);
            return $"当前 Steam 账号未拥有《{entry.TitleZh}》";
        }
        catch (Exception error)
        {
            _hallDownloadingAppId = null;
            if (!MultiGames.IsInstalled(appId))
                _failedDownloadApps.Add(appId);
            if (HandleExpiredSteamSessionIfApplicable(error, appId))
                return "Steam 登录状态已失效";

            if (!quietSuccess)
                RefreshHall("下载未完成：" + error.Message, isError: true);
            else
                RefreshHall();

            bool incompleteMulti = !MultiGames.IsInstalled(appId) && MultiGames.HasPartialDownload(appId);
            if (error is SteaMuxInsufficientSpaceException)
            {
                _hall?.OpenInsufficientSpaceSheet(appId, error.Message);
            }
            else if (error is TimeoutException or System.IO.IOException or System.Net.Http.HttpRequestException)
            {
                _hall?.OpenQueryFailureRetrySheet(
                    appId,
                    error.Message,
                    () => HallRetryMultiGameDownload(appId, forceBranch, showReadySheetAfter),
                    incompleteDownloadPending: incompleteMulti);
            }
            return error.Message;
        }
        finally
        {
            _hallDownloadingAppId = null;
            _hallOp = null;
        }
    }

    private void HallRetryMultiGameDownload(
        uint appId,
        string? forceBranch,
        bool showReadySheetAfter,
        bool cellularConfirmed = false)
    {
        if (!cellularConfirmed && ShouldAskBeforeCellular())
        {
            var entry = SteaMuxCatalog.Find(appId);
            _hall?.OpenCellularConfirmSheet(
                $"使用移动数据继续《{entry.TitleZh}》下载？",
                $"当前未连接 Wi-Fi，继续下载预计消耗移动数据流量（约 {entry.SizeEstimate} 以内，已下载分块将自动续传）。",
                () => HallRetryMultiGameDownload(appId, forceBranch, showReadySheetAfter, cellularConfirmed: true));
            return;
        }

        HallRunDownloadMultiGameAsync(appId, forceBranch, showReadySheetAfter, quietSuccess: false)
            .FireAndForget("Retry multi-game download");
    }

    // Phase weights for total progress. These are not estimates of elapsed time.
    private const double DownloadStart = 0.06, DownloadEnd = 0.75, TexturesEnd = 0.90, EffectsStart = 0.91;

    private void UpdateInlineProgress(double fraction, string title, string detail)
    {
        _hallDownloadFraction = Math.Clamp(fraction, 0.0, 1.0);
        _hallDownloadTitle = title;
        _hallDownloadDetail = detail;
        _hall?.UpdateDownloadUiOnly(_hallDownloadFraction, _hallDownloadTitle, HallDownloadDetail);
    }

    /// <summary>Prepares live comparison for Screen 07 (Upload to Steam Cloud) or Screen 08 (Download from Steam Cloud).</summary>
    internal Task HallPrepareCloudSheetAsync(uint appId, bool uploading) =>
        uploading ? HallPreviewCloudUploadAsync(appId) : HallPreviewCloudDownloadAsync(appId);

    internal Task HallPreviewCloudUploadAsync(uint appId) =>
        HallPrepareCloudPreviewCoreAsync(appId, uploading: true);

    internal Task HallPreviewCloudDownloadAsync(uint appId) =>
        HallPrepareCloudPreviewCoreAsync(appId, uploading: false);

    private async Task HallPrepareCloudPreviewCoreAsync(uint appId, bool uploading)
    {
        if (appId != 2868840)
        {
            var game = SteaMuxCatalog.Find(appId);
            RefreshHall($"《{game.TitleZh}》请使用「导出存档 / 导入存档文件」在不同设备间无损传档", isError: false);
            return;
        }

        if (!HallIsSignedIn)
        {
            _hall?.OpenSteamLoginPromptSheet(appId);
            return;
        }
        if (_hallOp != null) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        try
        {
            _hall?.SetBusyOverlay("正在连接 Steam 云端核对存档进度...");
            await _login.ConnectAndVerifyAsync(cts.Token);
            SyncHallAccountContext(clearTransientCaches: false);

            string account = _login.SteamId.ToString(CultureInfo.InvariantCulture);
            string userRoot = ActiveUserRoot;
            var imports = new SaveImportStore(userRoot);
            // Strictly use the EXACT SAME targetSet across SummarizeLocal, ListSaves, Compare, Download reuse, Stage & Apply!
            SaveSetKind targetSet = HallModsMasterEnabled(2868840) ? SaveSetKind.Modded : SaveSetKind.Standard;

            var (localStates, fullSummary) = await Task.Run(() =>
                (imports.ListSaves(account, targetSet), imports.SummarizeLocal(account)), cts.Token);
            SaveSetSummary activeLocalSummary = targetSet == SaveSetKind.Modded ? fullSummary.Modded : fullSummary.Standard;

            var conn = _login.Connection;
            conn.SuspendIdleTimeout();
            List<CloudFileInfo> cloudListed;
            try
            {
                using var cloud = new CloudClient(conn, GodotSteamLogger.Instance);
                var downloader = new CloudSaveDownloader(cloud);
                var all = await Task.Run(() => downloader.ListAsync(cts.Token, retry: true), cts.Token).WaitAsync(cts.Token);
                cloudListed = all
                    .Where(f => SaveImportStore.IsImportable(f.Name) && (targetSet != SaveSetKind.Modded || SaveImportStore.IsProfileFile(f.Name)))
                    .ToList();
            }
            finally
            {
                conn.ResumeIdleTimeout();
            }

            _hall?.SetBusyOverlay(null);
            if (uploading && localStates.Count == 0)
            {
                RefreshHall("当前所选存档模式下还没有可上传的本地存档", isError: true);
                return;
            }
            if (!uploading && cloudListed.Count == 0)
            {
                RefreshHall("Steam 云端暂无可用存档记录", isError: true);
                return;
            }

            var (cloudProfiles, cloudRuns) = SaveImportStore.Describe(cloudListed.Select(f => f.Name));
            var comparison = CloudSaveComparison.Compare(
                localStates,
                cloudListed.Select(f => new SaveFileState(f.Name, f.Sha1Hex, f.Size, f.Timestamp)));

            _hall?.OpenCloudConfirmSheet(new SteaMuxCloudPreview(
                Account: account,
                UploadingToCloud: uploading,
                SourceSet: targetSet,
                Comparison: comparison,
                LocalSummary: activeLocalSummary,
                CloudProfiles: cloudProfiles,
                CloudFinishedRuns: cloudRuns,
                LocalStates: localStates,
                CloudListed: cloudListed));
        }
        catch (UnauthorizedAccessException)
        {
            _hall?.SetBusyOverlay(null);
            _hall?.OpenNotOwnedSheet(2868840);
        }
        catch (OperationCanceledException)
        {
            _hall?.SetBusyOverlay(null);
        }
        catch (Exception error)
        {
            _hall?.SetBusyOverlay(null);
            if (HandleExpiredSteamSessionIfApplicable(error, 2868840))
                return;
            RefreshHall("连接 Steam 云失败：" + error.Message, isError: true);
        }
        finally { _hallOp = null; }
    }

    internal async Task HallExecuteCloudTransferAsync(SteaMuxCloudPreview preview)
    {
        if (_hallOp != null) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        try
        {
            _hall?.CloseSheet();
            _hall?.SetBusyOverlay("正在核验当前 Steam 账号状态...");
            await _login.ConnectAndVerifyAsync(cts.Token);
            string account = _login.SteamId.ToString(CultureInfo.InvariantCulture);
            if (!string.Equals(account, preview.Account, StringComparison.Ordinal))
                throw new InvalidOperationException("当前登录的 Steam 账号已变更，请重新打开云存档对比后再操作。");

            SaveSetKind targetSet = preview.SourceSet;
            string userRoot = ActiveUserRoot;
            var imports = new SaveImportStore(userRoot);
            var backupStore = new SaveBackupStore(userRoot);

            var conn = _login.Connection;
            conn.SuspendIdleTimeout();
            try
            {
                using var cloud = new CloudClient(conn, GodotSteamLogger.Instance);
                var downloader = new CloudSaveDownloader(cloud);

                if (preview.UploadingToCloud)
                {
                    if (preview.Comparison.NothingToSend)
                    {
                        _hall?.SetBusyOverlay(null);
                        RefreshHall("Steam 云端进度已与本机一致，无需重复上传");
                        return;
                    }

                    // Fail-closed local backup before cloud upload if local saves exist
                    string accountSavesDir = System.IO.Path.Combine(userRoot, "steam", account);
                    if (SaveBackupStore.EnumerateRegularFiles(accountSavesDir).Any())
                    {
                        string? localSafetyId = await Task.Run(() =>
                            backupStore.CreateSafetyBackup(account, DateTime.UtcNow, "-before-send"), cts.Token);
                        if (string.IsNullOrEmpty(localSafetyId))
                            throw new System.IO.IOException("无法创建本机存档备份，已停止上传。");
                    }

                    // Fail-closed backup of replaced/removed Steam Cloud files before overwriting Cloud!
                    var replaced = new HashSet<string>(preview.Comparison.ToSend.Concat(preview.Comparison.ToRemove), StringComparer.Ordinal);
                    var toBackup = preview.CloudListed.Where(f => replaced.Contains(f.Name)).ToList();
                    if (toBackup.Count > 0)
                    {
                        _hall?.SetBusyOverlay($"正在先将云端旧进度备份到本机 ({toBackup.Count} 个文件)...");
                        var copies = await downloader.DownloadAsync(toBackup, null, cts.Token);
                        if (copies.Count != toBackup.Count)
                            throw new System.IO.IOException("未能完整下载云端旧存档进行备份，已中止上传以保护云端进度。");

                        string cloudBackupDir = await Task.Run(() => imports.BackUpCloud(
                            account,
                            copies.Select(f => new StagedSave(f.Name, f.Content, f.Sha1Hex, f.Timestamp.ToUnixTimeSeconds())).ToList(),
                            DateTime.UtcNow), cts.Token);
                        if (!System.IO.Directory.Exists(cloudBackupDir))
                            throw new System.IO.IOException("云端旧存档备份目录未能写入，已中止上传。");
                    }

                    var stateMap = preview.LocalStates.ToDictionary(s => s.Name, StringComparer.Ordinal);
                    var uploads = await Task.Run(() => preview.Comparison.ToSend.Select(name =>
                    {
                        byte[] content = imports.ReadSave(account, name, targetSet);
                        return new CloudUpload(name, content, stateMap[name].Time);
                    }).ToList(), cts.Token);

                    _hall?.SetBusyOverlay($"正在上传存档至 Steam 云 ({uploads.Count} 个文件)...");
                    var res = await new CloudSaveUploader(cloud).SendAsync(uploads, preview.Comparison.ToRemove, null, cts.Token);
                    _hall?.SetBusyOverlay(null);
                    InvalidateHallDiskCaches();
                    RefreshHall($"已备份旧档并上传 {res.Written} 个文件到 Steam 云");
                }
                else
                {
                    var localByName = preview.LocalStates.ToDictionary(s => s.Name, StringComparer.Ordinal);
                    var toFetch = preview.CloudListed.Where(f =>
                        !(localByName.TryGetValue(f.Name, out var m) && m.Size == f.Size && m.Sha1Hex.Equals(f.Sha1Hex, StringComparison.OrdinalIgnoreCase))).ToList();
                    var reused = preview.CloudListed.Except(toFetch).ToList();

                    _hall?.SetBusyOverlay($"正在下载 Steam 云存档 ({toFetch.Count} 个变更文件)...");
                    var downloaded = toFetch.Count > 0
                        ? await downloader.DownloadAsync(toFetch, null, cts.Token)
                        : [];

                    _hall?.SetBusyOverlay("正在先自动备份手机进度并写入所选存档槽...");
                    var stagedFiles = new List<StagedSave>();
                    foreach (var f in downloaded)
                        stagedFiles.Add(new StagedSave(f.Name, f.Content, f.Sha1Hex, f.Timestamp.ToUnixTimeSeconds()));
                    foreach (var f in reused)
                    {
                        // Strictly reuse bytes from targetSet (Modded when targetSet == Modded, NEVER hardcoded Standard)!
                        byte[] b = imports.ReadSave(account, f.Name, targetSet);
                        stagedFiles.Add(new StagedSave(f.Name, b, f.Sha1Hex, f.Timestamp.ToUnixTimeSeconds()));
                    }

                    // Fail-closed pre-transfer SaveBackupStore backup before staging/applying!
                    string accountSavesDir = System.IO.Path.Combine(userRoot, "steam", account);
                    if (SaveBackupStore.EnumerateRegularFiles(accountSavesDir).Any())
                    {
                        string? safetyId = await Task.Run(() =>
                            backupStore.CreateSafetyBackup(account, DateTime.UtcNow, "-before-restore"), cts.Token);
                        if (string.IsNullOrEmpty(safetyId))
                            throw new System.IO.IOException("无法在替换前备份本机存档，已中止云存档写入。");
                    }

                    var pending = await Task.Run(() =>
                    {
                        imports.Stage(account, stagedFiles, "Steam Cloud download", DateTime.UtcNow, targetSet: targetSet);
                        return imports.FindPending(account) ?? throw new System.IO.InvalidDataException("云存档校验未通过");
                    }, cts.Token);

                    string applyBackup = await Task.Run(() => imports.Apply(pending, DateTime.UtcNow, targetSet), cts.Token);
                    if (!System.IO.Directory.Exists(applyBackup))
                        throw new System.IO.IOException("存档原子替换备份校验失败。");

                    InvalidateSpirePreUpdateBackupProof();
                    _hall?.SetBusyOverlay(null);
                    InvalidateHallDiskCaches();
                    string targetName = targetSet == SaveSetKind.Modded ? "Mod 存档" : "原版存档";
                    string untouchedName = targetSet == SaveSetKind.Modded ? "原版存档" : "Mod 存档";
                    RefreshHall($"已备份旧档并更新本机{targetName}（{untouchedName}保持不变）");
                }
            }
            finally
            {
                conn.ResumeIdleTimeout();
            }
        }
        catch (Exception error)
        {
            _hall?.SetBusyOverlay(null);
            RefreshHall("云存档传输未完成：" + error.Message, isError: true);
        }
        finally { _hallOp = null; }
    }

    /// <summary>Opens iOS Files picker for Mod ZIP, Save ZIP, or Game ZIP for a specific appId.</summary>
    internal void HallOpenFilePicker(uint appId, SteaMuxPickMode mode)
    {
        if (_hallPickMode != SteaMuxPickMode.None || _modPicking || _savePicking || _modInstalling) return;
        if (appId == 2868840 && mode == SteaMuxPickMode.SaveZip && ActiveAccountId == null)
        {
            _hall?.OpenSteamLoginPromptSheet(appId);
            return;
        }
        if (!FilesPicker.Open())
        {
            RefreshHall("无法打开系统文件选择器，请重试", isError: true);
            return;
        }
        _hallPickingAppId = appId;
        _hallPickMode = mode;
    }

    private bool PollHallFilePicker()
    {
        PollHallUpdater(GetProcessDeltaTime());
        if (_hall == null || _gameStarted) return false;
        if (_hallPickMode == SteaMuxPickMode.None) return false;

        var res = FilesPicker.Poll(out string? path);
        if (res == FilesPickerResult.Nothing) return true;

        var mode = _hallPickMode;
        uint appId = _hallPickingAppId;
        _hallPickMode = SteaMuxPickMode.None;
        if (res != FilesPickerResult.Picked || string.IsNullOrEmpty(path))
        {
            if (res == FilesPickerResult.Failed) RefreshHall("所选文件无法读取，请重新选择", isError: true);
            return true;
        }

        switch (mode)
        {
            case SteaMuxPickMode.ModZip:
                HallImportModZipAsync(appId, path).FireAndForget("Hall mod zip");
                break;
            case SteaMuxPickMode.SaveZip:
                HallInspectSaveZipForSheetAsync(appId, path).FireAndForget("Hall save zip inspect");
                break;
            case SteaMuxPickMode.GameZip:
                HallImportGameZipAsync(appId, path).FireAndForget("Hall game zip");
                break;
        }
        return true;
    }

    private async Task HallImportModZipAsync(uint appId, string archivePath)
    {
        if (appId != 2868840)
        {
            try
            {
                _hall?.SetBusyOverlay("正在校验并安装本地 Mod 压缩包...");
                var (_, modName) = await Task.Run(() => MultiGames.ImportModZip(appId, archivePath));
                _hall?.SetBusyOverlay(null);
                InvalidateHallDiskCaches();
                RefreshHall(FormatMultiModPostInstallMessage(appId, modName, null));
            }
            catch (Exception error)
            {
                _hall?.SetBusyOverlay(null);
                bool waitingRecovery = string.Equals(error.Message, SteaMuxMultiGameManager.ModRecoveryPendingMessage, StringComparison.Ordinal);
                RefreshHall(waitingRecovery ? error.Message : "导入 Mod 失败：" + error.Message, isError: !waitingRecovery);
            }
            finally
            {
                PickedModImport.Discard(archivePath);
            }
            return;
        }

        _modInstalling = true;
        try
        {
            _hall?.SetBusyOverlay("正在校验并安装本地 Mod 压缩包...");
            var result = await PickedModImport.InstallAsync(archivePath, ActiveModInputs, _ => Task.FromResult(true));
            _hall?.SetBusyOverlay(null);
            if (result is { Status: ModImportStatus.Installed })
            {
                ModSelectionSettings.Read(ActiveLauncherFolder).Added(result.Ids).Write(ActiveLauncherFolder);
                GameModList.EnsureEnabledInGame(ActiveUserRoot, ActiveAccountId, result.Ids);
                ModLaunchSettings.Write(ActiveLauncherFolder, true);
                _modsSwitchChanged = true;
                _modsChanged.UnionWith(result.Ids);
                InvalidateHallDiskCaches();
                RefreshHall(HallModInstallSummary(result.Ids, "已导入"));
            }
            else
            {
                RefreshHall(result?.Message ?? "Mod 压缩包未能导入", isError: true);
            }
        }
        catch (Exception error)
        {
            _hall?.SetBusyOverlay(null);
            RefreshHall("导入 Mod 失败：" + error.Message, isError: true);
        }
        finally
        {
            _modInstalling = false;
            PickedModImport.Discard(archivePath);
        }
    }

    private async Task HallInspectSaveZipForSheetAsync(uint appId, string archivePath)
    {
        if (_hallOp != null) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        try
        {
            _hall?.SetBusyOverlay("正在校验存档压缩包...");
            MultiGames.CurrentAccountKey = HallAccountKey;
            SteaMuxSaveZipInspection unified;
            if (appId == 2868840)
            {
                var ins = await Task.Run(() => SaveArchive.Inspect(archivePath), cts.Token);
                unified = new SteaMuxSaveZipInspection(appId, archivePath, ins.Files, ins.Profiles, ins.UncompressedBytes, ins.HasModded, ins.HasStandard, !ins.HasModded && ins.HasModSidecars);
            }
            else
            {
                unified = await Task.Run(() => MultiGames.InspectSaveZip(appId, archivePath), cts.Token);
            }
            cts.Token.ThrowIfCancellationRequested();
            await HallWarmCachesAsync();
            _hall?.SetBusyOverlay(null);
            _hall?.OpenSaveImportConfirmSheet(unified);
        }
        catch (OperationCanceledException)
        {
            _hall?.SetBusyOverlay(null);
            PickedModImport.Discard(archivePath);
            RefreshHall("已取消存档包校验", isError: false);
        }
        catch (Exception error)
        {
            _hall?.SetBusyOverlay(null);
            PickedModImport.Discard(archivePath);
            RefreshHall("存档包校验未通过：" + error.Message, isError: true);
        }
        finally
        {
            _hallOp = null;
        }
    }

    internal async Task HallConfirmSaveZipImportAsync(SteaMuxSaveZipInspection inspection)
    {
        string archivePath = inspection.ArchivePath;
        if (_hallOp != null) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        string expectedAccountKey = HallAccountKey;
        string? expectedAccountId = ActiveAccountId;
        try
        {
            MultiGames.CurrentAccountKey = expectedAccountKey;
            if (inspection.AppId != 2868840)
            {
                _hall?.CloseSheet();
                _hall?.SetBusyOverlay("正在备份手机当前进度并导入存档...");
                int count = await Task.Run(() => MultiGames.ImportSaveZip(inspection.AppId, archivePath, cts.Token), cts.Token);
                _hall?.SetBusyOverlay(null);
                InvalidateHallDiskCaches();
                RefreshHall($"已备份原进度并成功导入 {count} 个存档文件");
                return;
            }

            if (expectedAccountId == null)
            {
                _hall?.OpenSteamLoginPromptSheet(2868840);
                return;
            }
            _hall?.CloseSheet();
            _hall?.SetBusyOverlay("正在备份手机当前进度并导入存档...");
            string userRoot = ActiveUserRoot;
            var res = await Task.Run(() => SaveArchive.Import(
                userRoot,
                expectedAccountId,
                archivePath,
                DateTime.UtcNow,
                SaveArchive.DefaultMaxEntries,
                SaveArchive.DefaultMaxUncompressedBytes,
                beforeSwap: () =>
                {
                    if (!string.Equals(ActiveAccountId, expectedAccountId, StringComparison.Ordinal))
                        throw new InvalidOperationException("导入期间登录账号已变更，已中止写入以保护当前存档。");
                    Callable.From(() => _hall?.SetBusyOverlay("正在完成存档替换，请勿关闭...", cancellable: false)).CallDeferred();
                },
                cancellationToken: cts.Token), cts.Token);
            InvalidateSpirePreUpdateBackupProof();
            _hall?.SetBusyOverlay(null);
            InvalidateHallDiskCaches();
            RefreshHall($"已备份原进度并成功导入 {res.FilesImported} 个存档文件");
        }
        catch (OperationCanceledException)
        {
            _hall?.SetBusyOverlay(null);
            RefreshHall("已取消导入，当前本机存档保持不变", isError: false);
        }
        catch (Exception error)
        {
            _hall?.SetBusyOverlay(null);
            RefreshHall("导入存档失败：" + error.Message, isError: true);
        }
        finally
        {
            _hallOp = null;
            PickedModImport.Discard(archivePath);
        }
    }

    private async Task HallImportGameZipAsync(uint appId, string archivePath)
    {
        if (_hallOp != null) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        try
        {
            _hall?.CloseSheet();
            var entry = SteaMuxCatalog.Find(appId);
            _hall?.SetBusyOverlay($"正在解压并校验《{entry.TitleZh}》本地正版压缩包...");

            if (appId != 2868840)
            {
                var (okMulti, msgMulti, _) = await Task.Run(() => MultiGames.ImportLocalGameZip(entry, archivePath, cts.Token), cts.Token);
                if (okMulti) _failedDownloadApps.Remove(appId);
                _hall?.SetBusyOverlay(null);
                InvalidateHallDiskCaches();
                RefreshHall(msgMulti, isError: !okMulti);
                return;
            }

            string gameFolder = GamePreparation.GameFolderOnDisk;
            var (ok, msg, _) = await Task.Run(() => SteaMuxGameZipImporter.ImportArchive(archivePath, gameFolder, cts.Token), cts.Token);
            if (!ok)
            {
                _hall?.SetBusyOverlay(null);
                RefreshHall(msg, isError: true);
                return;
            }
            _failedDownloadApps.Remove(2868840);

            cts.Token.ThrowIfCancellationRequested();
            _hall?.SetBusyOverlay("请保持应用开启", cancellable: false, heading: "正在优化贴图");
            PreparationResult prepared;
            using (var textures = new InstallProgress(action => Callable.From(action).CallDeferred(), (done, total) =>
            {
                if (_hallOp != cts || cts.IsCancellationRequested) return;
                _hall?.SetBusyOverlay(done < total ? $"已处理 {done} / {total} 张贴图" : "正在写入游戏文件",
                    cancellable: false, heading: "正在准备本机资源", fraction: done / (double)Math.Max(1, total) * TexturesEnd);
            }))
            {
                prepared = await GamePreparation.RunAsync((done, total) => textures.Report(done, total));
                textures.Complete();
            }
            _hall?.SetBusyOverlay(null);
            InvalidateHallDiskCaches();

            if (prepared.Status == PreparationStatus.Prepared)
            {
                _noGameReason = null;
                _hall?.Hide();
                await FinishSetupAsync(continueDownload: true);
                return;
            }
            if (prepared.Status == PreparationStatus.Cached)
            {
                _noGameReason = null;
                RefreshHall("正版游戏文件导入完成，随时可以开始游戏！");
                return;
            }
            RefreshHall(prepared.Message ?? "游戏文件未能完成准备", isError: true);
        }
        catch (OperationCanceledException)
        {
            _hall?.SetBusyOverlay(null);
            RefreshHall("已取消导入，原有游戏目录保持不变", isError: false);
        }
        catch (Exception error)
        {
            _hall?.SetBusyOverlay(null);
            RefreshHall("导入游戏包失败：" + error.Message, isError: true);
        }
        finally
        {
            _hallOp = null;
            PickedModImport.Discard(archivePath);
        }
    }

    internal async Task<IReadOnlyList<SteaMuxBackupSlot>> HallLoadBackupsAsync(uint appId)
    {
        MultiGames.CurrentAccountKey = HallAccountKey;
        if (appId != 2868840)
            return await Task.Run(() => MultiGames.ListBackups(appId));

        string? account = ActiveAccountId;
        if (account == null) return [];
        string userRoot = ActiveUserRoot;
        var list = await Task.Run(() => new SaveBackupStore(userRoot).List(account));
        return list.Select(b => new SteaMuxBackupSlot(
            b.Id,
            b.Kind == SaveBackupKind.Manual,
            b.CreatedUtc,
            b.Files,
            b.TotalBytes,
            b)).ToList();
    }

    internal async Task HallCreateManualBackupAsync(uint appId)
    {
        MultiGames.CurrentAccountKey = HallAccountKey;
        if (appId != 2868840)
        {
            try
            {
                var slot = await Task.Run(() => MultiGames.CreateBackup(appId, manual: true));
                if (slot == null)
                {
                    RefreshHall("当前暂无可备份的本地存档文件", isError: true);
                    return;
                }
                InvalidateHallDiskCaches();
                var updatedMulti = await HallLoadBackupsAsync(appId);
                _hall?.OpenBackupsSheet(appId, updatedMulti);
                _hall?.ShowBannerToast($"已备份当前进度（{slot.Files} 个文件）", false);
            }
            catch (Exception error)
            {
                RefreshHall("创建备份失败：" + error.Message, isError: true);
            }
            return;
        }

        string? account = ActiveAccountId;
        if (account == null)
        {
            _hall?.OpenSteamLoginPromptSheet(2868840);
            return;
        }
        try
        {
            string userRoot = ActiveUserRoot;
            var entry = await Task.Run(() => new SaveBackupStore(userRoot).CreateManualBackup(account, DateTime.UtcNow));
            if (entry == null)
            {
                RefreshHall("当前暂无可备份的本地存档文件", isError: true);
                return;
            }
            InvalidateHallDiskCaches();
            var updated = await HallLoadBackupsAsync(2868840);
            _hall?.OpenBackupsSheet(2868840, updated);
            _hall?.ShowBannerToast($"已备份当前进度（{entry.CombinedSaveFiles} 个存档文件）", false);
        }
        catch (Exception error)
        {
            RefreshHall("创建备份失败：" + error.Message, isError: true);
        }
    }

    internal async Task HallRestoreBackupAsync(uint appId, SteaMuxBackupSlot slot)
    {
        if (_hallOp != null) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        string expectedAccountKey = HallAccountKey;
        string? expectedAccountId = ActiveAccountId;
        MultiGames.CurrentAccountKey = expectedAccountKey;
        try
        {
            if (appId != 2868840)
            {
                _hall?.CloseSheet();
                _hall?.SetBusyOverlay("正在校验备份并自动保护当前进度...");
                await Task.Run(() => MultiGames.RestoreBackup(appId, slot.Id, cts.Token), cts.Token);
                _hall?.SetBusyOverlay(null);
                InvalidateHallDiskCaches();
                RefreshHall($"已恢复 {slot.CreatedUtc.ToLocalTime():MM-dd HH:mm} 的存档（原进度已自动留存备份）");
                return;
            }

            if (expectedAccountId == null) return;
            _hall?.CloseSheet();
            _hall?.SetBusyOverlay("正在校验备份并自动保护当前进度...");
            string userRoot = ActiveUserRoot;
            await Task.Run(() =>
            {
                if (!string.Equals(ActiveAccountId, expectedAccountId, StringComparison.Ordinal))
                    throw new InvalidOperationException("恢复期间登录账号已切换，已中止写入以保护当前存档。");
                new SaveBackupStore(userRoot).Restore(expectedAccountId, slot.Id, DateTime.UtcNow, cts.Token);
            }, cts.Token);
            InvalidateSpirePreUpdateBackupProof();
            _hall?.SetBusyOverlay(null);
            InvalidateHallDiskCaches();
            RefreshHall($"已恢复 {slot.CreatedUtc.ToLocalTime():MM-dd HH:mm} 的存档（原进度已自动留存备份）");
        }
        catch (OperationCanceledException)
        {
            _hall?.SetBusyOverlay(null);
            RefreshHall("已取消恢复，当前本机存档保持不变", isError: false);
        }
        catch (Exception error)
        {
            _hall?.SetBusyOverlay(null);
            RefreshHall("恢复备份失败：" + error.Message, isError: true);
        }
        finally
        {
            _hallOp = null;
        }
    }

    internal async Task HallExportSavesAsync(uint appId)
    {
        MultiGames.CurrentAccountKey = HallAccountKey;
        if (appId != 2868840)
        {
            var entry = SteaMuxCatalog.Find(appId);
            try
            {
                _hall?.SetBusyOverlay("正在打包手机存档...");
                string? zipPath = await Task.Run(() => MultiGames.ExportSavesZip(entry));
                _hall?.SetBusyOverlay(null);
                if (zipPath == null)
                {
                    RefreshHall("本机暂无存档可导出", isError: true);
                    return;
                }
                if (!ShareSheet.Open(zipPath))
                    RefreshHall("无法唤起系统分享面板", isError: true);
            }
            catch (Exception error)
            {
                _hall?.SetBusyOverlay(null);
                RefreshHall("导出失败：" + error.Message, isError: true);
            }
            return;
        }

        string? account = ActiveAccountId;
        if (account == null)
        {
            _hall?.OpenSteamLoginPromptSheet(2868840);
            return;
        }
        try
        {
            _hall?.SetBusyOverlay("正在打包手机存档...");
            string userRoot = ActiveUserRoot;
            string outFolder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "shared-saves");
            var result = await Task.Run(() => SaveArchive.Export(userRoot, account, outFolder, DateTime.UtcNow));
            _hall?.SetBusyOverlay(null);
            if (result == null)
            {
                RefreshHall("本机暂无存档可导出", isError: true);
                return;
            }
            if (!ShareSheet.Open(result.ArchivePath))
                RefreshHall("无法唤起系统分享面板", isError: true);
        }
        catch (Exception error)
        {
            _hall?.SetBusyOverlay(null);
            RefreshHall("导出失败：" + error.Message, isError: true);
        }
    }

    /// <summary>Searches Steam Workshop for Screen 10, bound to (appId, accountKey, requestToken) so stale responses never leak.</summary>
    internal Task HallSearchWorkshopAsync(uint appId, string query, bool subscribedOnly, int requestToken = 0) =>
        HallSearchWorkshopAsync(
            appId,
            query,
            subscribedOnly ? WorkshopBrowseSort.Subscribed : WorkshopBrowseSort.Trend,
            page: 1,
            append: false,
            requestToken: requestToken);

    internal async Task HallSearchWorkshopAsync(
        uint appId,
        string query,
        WorkshopBrowseSort sort,
        int page = 1,
        bool append = false,
        int requestToken = 0)
    {
        string reqAccountKey = HallAccountKey;
        var game = SteaMuxCatalog.Find(appId);
        if (!game.SupportsWorkshop)
        {
            _hall?.SetWorkshopLoading(appId, reqAccountKey, requestToken, $"《{game.TitleZh}》采用 Nexus Mods 社区生态，请切换到「Nexus 模组」获取。");
            return;
        }
        if (!HallIsSignedIn)
        {
            _hall?.OpenSteamLoginPromptSheet(appId, prefillAccount: HallAccountName);
            return;
        }

        try { _hallBrowseCts?.Cancel(); } catch { }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallBrowseCts = cts;
        try
        {
            if (!append)
                _hall?.SetWorkshopLoading(appId, reqAccountKey, requestToken, $"正在从 Steam 拉取《{game.TitleZh}》创意工坊列表...");
            await _login.ConnectAndVerifyAppAsync(appId, cts.Token);
            SyncHallAccountContext(clearTransientCaches: false);
            reqAccountKey = HallAccountKey;

            var client = new WorkshopClient(_login.Connection, appId);
            string inputs = ActiveModInputs;
            string folder = ActiveLauncherFolder;
            HashSet<ulong> installedSet = appId == 2868840
                ? await Task.Run(() => ModLibrary.CompleteWorkshopItems(inputs, ModSelectionSettings.Read(folder)), cts.Token)
                : MultiGames.ReadMods(appId).WorkshopIds;

            string trimmedQuery = (query ?? "").Trim();
            if (page == 1 && !append && sort != WorkshopBrowseSort.Subscribed && WorkshopClient.ParseId(trimmedQuery) is { } directId)
            {
                var chain = await OffMainThread(() => client.GetRichDetailsWithRequiredAsync(directId), cts.Token);
                var targetItem = chain.Count > 0 ? chain[^1] : null;
                var list = targetItem != null && targetItem.Problem == null ? new List<WorkshopItem> { targetItem } : new List<WorkshopItem>();
                _hall?.SetWorkshopPageResults(appId, reqAccountKey, requestToken, list, page: 1, totalCount: list.Count, append: false, installedSet);
                if (targetItem != null)
                    _hall?.OpenWorkshopModDetailSheet(appId, targetItem, chain, loadingDetails: false);
                return;
            }

            var pageResult = await OffMainThread(() => client.BrowsePageAsync(trimmedQuery, sort, page, WorkshopClient.SearchPageSize), cts.Token);
            int totalCap = (int)Math.Min(int.MaxValue, pageResult.Total);
            _hall?.SetWorkshopPageResults(appId, reqAccountKey, requestToken, pageResult.Items, pageResult.Page, totalCap, append, installedSet);
        }
        catch (UnauthorizedAccessException)
        {
            _hall?.SetWorkshopPageResults(appId, reqAccountKey, requestToken, [], page: 1, totalCount: 0, append: false, new HashSet<ulong>());
            _hall?.OpenNotOwnedSheet(appId);
        }
        catch (OperationCanceledException)
        {
            // Cancelled or superseded by newer tab/search/account switch.
        }
        catch (Exception error)
        {
            if (HandleExpiredSteamSessionIfApplicable(error, appId))
            {
                _hall?.SetWorkshopLoading(appId, reqAccountKey, requestToken, "Steam 登录状态已失效，请重新验证登录");
                return;
            }
            _hall?.SetWorkshopLoading(appId, reqAccountKey, requestToken, "创意工坊加载失败：" + error.Message);
        }
        finally
        {
            if (ReferenceEquals(_hallBrowseCts, cts))
                _hallBrowseCts = null;
        }
    }

    internal async Task HallOpenWorkshopModDetailAsync(uint appId, WorkshopItem previewItem)
    {
        _hall?.OpenWorkshopModDetailSheet(appId, previewItem, chain: null, loadingDetails: HallIsSignedIn);
        if (!HallIsSignedIn) return;

        try { _hallModDetailCts?.Cancel(); } catch { }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallModDetailCts = cts;
        try
        {
            await _login.ConnectAndVerifyAppAsync(appId, cts.Token);
            var client = new WorkshopClient(_login.Connection, appId);
            var chain = await OffMainThread(() => client.GetRichDetailsWithRequiredAsync(previewItem.Id), cts.Token);
            if (!cts.IsCancellationRequested)
                _hall?.UpdateWorkshopModDetailSheetIfOpen(appId, previewItem.Id,
                    chain.Count > 0 ? chain[^1] : previewItem, chain.Count > 0 ? chain : null);
        }
        catch (OperationCanceledException) { }
        catch
        {
            if (!cts.IsCancellationRequested)
                _hall?.UpdateWorkshopModDetailSheetIfOpen(appId, previewItem.Id, previewItem, null);
        }
        finally
        {
            if (ReferenceEquals(_hallModDetailCts, cts))
                _hallModDetailCts = null;
        }
    }

    private string HallModInstallSummary(IReadOnlyList<string> added, string prefix)
    {
        var ids = added.ToHashSet(StringComparer.Ordinal);
        var installed = HallReadUnifiedMods(2868840).Items.Where(m => ids.Contains(m.Id)).ToArray();
        if (installed.Length != ids.Count) return prefix + " · 请在 Mod 配置中核对文件";
        if (_skipModsThisStart && !_modsSwitchChanged) return prefix + " · 本次启动已选择跳过模组";
        if (installed.FirstOrDefault(m => m.LoadStatus?.Warning == true)?.LoadStatus is { } warning)
            return prefix + " · " + warning.Text;
        if (!HallModsMasterEnabled(2868840)) return prefix + " · 模组总开关已关闭";
        if (installed.Any(m => !m.On)) return prefix + " · 已保留关闭的模组，请查看 Mod 配置";
        return prefix + " · 下次启动游戏时加载";
    }

    internal async Task HallInstallWorkshopItemAsync(uint appId, ulong itemId)
    {
        if (!HallIsSignedIn)
        {
            _hall?.OpenSteamLoginPromptSheet(appId);
            return;
        }
        if (_hallOp != null || _modInstalling) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        try
        {
            var (ok, message, isNotOwned) = await HallInstallWorkshopItemCoreAsync(appId, itemId, cts.Token);
            _hall?.SetBusyOverlay(null);
            if (isNotOwned)
            {
                _hall?.OpenNotOwnedSheet(appId);
                return;
            }
            InvalidateHallDiskCaches();
            RefreshHall(message, isError: !ok);
        }
        finally
        {
            _hallOp = null;
        }
    }

    private async Task<(bool Ok, string Message, bool NotOwned)> HallInstallWorkshopItemCoreAsync(uint appId, ulong itemId, CancellationToken ct)
    {
        if (appId != 2868840)
        {
            try
            {
                var addedTitles = await MultiGames.InstallWorkshopModAsync(
                    _login,
                    appId,
                    itemId,
                    msg => Callable.From(() => _hall?.SetBusyOverlay(msg)).CallDeferred(),
                    ct);
                var (_, _, _, wsSet) = MultiGames.ReadMods(appId);
                _hall?.MarkWorkshopInstalledIds(appId, HallAccountKey, wsSet);
                return (true, addedTitles.Count > 0 ? $"已安装创意工坊 Mod：{string.Join(", ", addedTitles)}" : "Mod 已是最新版本", false);
            }
            catch (UnauthorizedAccessException)
            {
                return (false, "当前账号未拥有该游戏", true);
            }
            catch (Exception error)
            {
                return (false, error.Message, false);
            }
        }

        string staging = System.IO.Path.Combine(ActiveLauncherFolder, WorkshopFolderName);
        try
        {
            _hall?.SetBusyOverlay("正在解析 Mod 依赖与下载清单...");
            await _login.ConnectAndVerifyAsync(ct);
            var client = new WorkshopClient(_login.Connection, SteamApp.Id);
            var chain = await OffMainThread(() => client.WithRequiredAsync(itemId), ct);
            var app = await WorkshopAppAsync(ct);
            string inputs = ActiveModInputs;
            var saved = ModSelectionSettings.Read(ActiveLauncherFolder);
            var here = await Task.Run(() => ModLibrary.CompleteWorkshopItems(inputs, saved), ct);
            var (branch, branchName) = GameBranch();
            var plan = WorkshopDownloadPlan.For(chain, here, branch, branchName, app);
            if (plan.Refusal != null)
                return (false, plan.Refusal, false);

            ClearStaging(staging);
            var folders = new List<string>();
            for (int i = 0; i < plan.Downloads.Count; i++)
            {
                var dl = plan.Downloads[i];
                string folder = System.IO.Path.Combine(staging, dl.Item.Id.ToString(CultureInfo.InvariantCulture));
                int index = i + 1;
                string step = $"下载模组  {index} / {plan.Downloads.Count}";
                _hall?.SetBusyOverlay(dl.Item.Title, heading: step);
                using var transfer = new InstallProgress(action => Callable.From(action).CallDeferred(), (done, total) =>
                {
                    if (ct.IsCancellationRequested) return;
                    if (done == total)
                        _hall?.SetBusyOverlay(dl.Item.Title, heading: "正在校验模组");
                    else
                        _hall?.SetBusyOverlay(dl.Item.Title, heading: step, fraction: done / (double)Math.Max(1, total));
                });
                await WorkshopDownloader.DownloadAsync(_login.Connection, SteamApp.Id, app, dl.Manifest, folder,
                    transfer.Report, ct);
                ct.ThrowIfCancellationRequested();
                transfer.Complete();
                folders.Add(folder);
            }

            // Updating an installed item must not turn a disabled mod profile back on.
            bool enableForNewInstall = !saved.Workshop.Values.Any(record => record.Item == itemId) &&
                !ModLaunchSettings.Read(ActiveLauncherFolder);
            var added = new List<string>();
            var newlyInstalledIds = new List<string>();
            for (int i = 0; i < plan.Downloads.Count; i++)
            {
                var dl = plan.Downloads[i];
                bool wasAlreadyInstalled = saved.Workshop.Values.Any(record => record.Item == dl.Item.Id);
                _hall?.SetBusyOverlay(dl.Item.Title, cancellable: false, heading: $"安装模组  {i + 1} / {plan.Downloads.Count}");
                var src = new ModPackageSource(dl.Item.Title,
                    ModSelectionSettings.Read(ActiveLauncherFolder).Workshop.Where(p => p.Value.Item == dl.Item.Id).Select(p => p.Key).ToHashSet());
                var res = await PickedModImport.InstallFolderAsync(folders[i], ActiveModInputs, _ => Task.FromResult(true), src);
                if (res is not { Status: ModImportStatus.Installed })
                    return (false, res?.Message ?? $"{dl.Item.Title} 未能完成安装", false);

                ModSelectionSettings.Read(ActiveLauncherFolder)
                    .Added(res.Ids, new ModWorkshopRecord(dl.Item.Id, dl.Item.TimeUpdated, dl.Manifest))
                    .Write(ActiveLauncherFolder);
                if (!wasAlreadyInstalled)
                    newlyInstalledIds.AddRange(res.Ids);
                _modsChanged.UnionWith(res.Ids);
                added.AddRange(res.Ids);
            }
            if (newlyInstalledIds.Count > 0)
                GameModList.EnsureEnabledInGame(ActiveUserRoot, ActiveAccountId, newlyInstalledIds);
            if (enableForNewInstall && added.Count > 0)
            {
                ModLaunchSettings.Write(ActiveLauncherFolder, true);
                _modsSwitchChanged = true;
            }
            var installedSelection = ModSelectionSettings.Read(ActiveLauncherFolder);
            var onDisk = await Task.Run(() => ModLibrary.CompleteWorkshopItems(inputs, installedSelection));
            _hall?.MarkWorkshopInstalledIds(2868840, HallAccountKey, onDisk);
            if (chain.Any(entry => !onDisk.Contains(entry.Id)))
                return (false, "安装文件不完整，请重新安装此模组及前置", false);
            if (added.Count == 0) return (true, "未发现可更新的模组", false);
            string prefix = plan.RequiredCount > 0 ? $"已安装，含 {plan.RequiredCount} 个前置" : "已安装";
            return (true, HallModInstallSummary(added, prefix), false);
        }
        catch (UnauthorizedAccessException)
        {
            return (false, "当前账号未拥有《杀戮尖塔 2》", true);
        }
        catch (Exception error)
        {
            return (false, error.Message, false);
        }
        finally
        {
            ClearStaging(staging);
        }
    }

    /// <summary>Searches Nexus Mods GraphQL v2 directly inside SteaMux (zero login barrier to browse/search).</summary>
    internal Task HallSearchNexusModsAsync(uint appId, string query, int requestToken = 0) =>
        HallSearchNexusModsAsync(appId, query, NexusBrowseSort.Endorsements, offset: 0, append: false, requestToken: requestToken);

    internal async Task HallSearchNexusModsAsync(
        uint appId,
        string query,
        NexusBrowseSort sort,
        int offset = 0,
        bool append = false,
        int requestToken = 0)
    {
        string reqAccountKey = HallAccountKey;
        var game = SteaMuxCatalog.Find(appId);
        try { _hallBrowseCts?.Cancel(); } catch { }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallBrowseCts = cts;
        try
        {
            if (!append)
                _hall?.SetNexusLoading(appId, reqAccountKey, requestToken, $"正在加载《{game.TitleZh}》热门模组...");
            var (totalCount, items) = await _hallNexus.SearchModsPageAsync(appId, query, sort, offset, count: 24, cts.Token);
            var installedNexus = MultiGames.ReadInstalledNexusIds(appId);
            Callable.From(() => _hall?.SetNexusPageResults(appId, reqAccountKey, requestToken, items, offset, totalCount, append, installedNexus)).CallDeferred();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Callable.From(() => _hall?.SetNexusLoading(appId, reqAccountKey, requestToken, "模组列表加载失败：" + error.Message)).CallDeferred();
        }
        finally
        {
            if (ReferenceEquals(_hallBrowseCts, cts))
                _hallBrowseCts = null;
        }
    }

    private string FormatMultiModPostInstallMessage(uint appId, string displayName, int? nexusModId)
    {
        var (_, _, items, _) = MultiGames.ReadMods(appId);
        bool masterOn = MultiGames.IsModsMasterEnabled(appId);
        var matched = nexusModId is > 0 and int nx
            ? items.Where(i => i.NexusModId == nx).ToList()
            : items.Where(i => string.Equals(i.Name, displayName, StringComparison.OrdinalIgnoreCase)).ToList();
        if (!masterOn)
            return $"已安装 Mod：{displayName}（当前总开关已关闭，开启后生效）";
        string? firstWarn = matched.FirstOrDefault(m => m.IssueWarning != null)?.IssueWarning;
        if (firstWarn != null)
            return $"已安装 Mod：{displayName}（{firstWarn}）";
        if (matched.Count > 0 && matched.All(m => !m.On))
            return $"已更新 Mod：{displayName}（保持未启用状态）";
        return $"已安装并启用：{displayName}";
    }

    internal async Task HallInstallNexusModAsync(uint appId, SteaMuxNexusModEntry mod)
    {
        if (_hallOp != null) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        try
        {
            _hall?.SetBusyOverlay($"正在准备安装「{mod.Name}」...");
            string displayName = await Task.Run(() => _hallNexus.DownloadAndInstallModAsync(
                appId,
                mod,
                MultiGames,
                msg => Callable.From(() => _hall?.SetBusyOverlay(msg)).CallDeferred(),
                () => Callable.From(() => _hall?.SetBusyOverlay(null)).CallDeferred(),
                cts.Token), cts.Token);
            _hall?.SetBusyOverlay(null);
            InvalidateHallDiskCaches();
            var installedNexus = MultiGames.ReadInstalledNexusIds(appId);
            _hall?.MarkNexusInstalledIds(appId, HallAccountKey, installedNexus);
            RefreshHall(FormatMultiModPostInstallMessage(appId, displayName, mod.ModId));
        }
        catch (OperationCanceledException)
        {
            _hall?.SetBusyOverlay(null);
        }
        catch (Exception error)
        {
            _hall?.SetBusyOverlay(null);
            bool waitingRecovery = string.Equals(error.Message, SteaMuxMultiGameManager.ModRecoveryPendingMessage, StringComparison.Ordinal);
            RefreshHall(waitingRecovery ? error.Message : "安装未完成：" + error.Message, isError: !waitingRecovery);
        }
        finally
        {
            AppAbout.CloseNexusWebFlow();
            _hallOp = null;
        }
    }

    internal Task HallAuthorizeNexusSsoAsync(Action<string>? onStatus, bool keepSignedIn = true) =>
        HallAuthorizeNexusSsoAsync(onStatus == null ? null : (msg, _) => onStatus(msg), keepSignedIn);

    internal async Task HallAuthorizeNexusSsoAsync(Action<string, bool>? onStatus, bool keepSignedIn = true)
    {
        if (_hallOp != null)
        {
            onStatus?.Invoke("当前正在执行另一项操作，请稍候重试", true);
            return;
        }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        try
        {
            var (userName, _) = await _hallNexus.AuthorizeViaInAppSsoAsync(
                msg => Callable.From(() => onStatus?.Invoke(msg, false)).CallDeferred(),
                cts.Token,
                keepSignedIn: keepSignedIn);
            _hall?.CloseSheet();
            string toast = _hallNexus.DidPersistenceFallbackToSessionOnly
                ? $"已绑定 Nexus：{userName}（钥匙串受限，仅本次可用）"
                : (!keepSignedIn ? $"已绑定 Nexus：{userName}（仅本次可用）" : $"已绑定 Nexus 账号：{userName}");
            RefreshHall(toast);
        }
        catch (OperationCanceledException)
        {
            onStatus?.Invoke("已取消授权", true);
        }
        catch (Exception error)
        {
            onStatus?.Invoke(error.Message, true);
            if (onStatus == null || _hall?.IsSheetVisible != true)
                Callable.From(() => _hall?.ShowBannerToast(error.Message, isError: true)).CallDeferred();
        }
        finally
        {
            AppAbout.CloseNexusWebFlow();
            _hallOp = null;
        }
    }

    internal Task HallBindNexusApiKeyAsync(string rawKey, Action<string>? onError) =>
        HallBindNexusApiKeyAsync(rawKey, keepSignedIn: true, onError);

    internal async Task HallBindNexusApiKeyAsync(string rawKey, bool keepSignedIn, Action<string>? onError)
    {
        if (_hallOp != null) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        try
        {
            var (userName, _) = await _hallNexus.ValidateAndSaveApiKeyAsync(rawKey, keepSignedIn, cts.Token);
            _hall?.CloseSheet();
            string toast = _hallNexus.DidPersistenceFallbackToSessionOnly
                ? $"已绑定 Nexus：{userName}（钥匙串受限，仅本次可用）"
                : (!keepSignedIn ? $"已绑定 Nexus：{userName}（仅本次可用）" : $"已绑定 Nexus 账号：{userName}");
            RefreshHall(toast);
        }
        catch (Exception error)
        {
            onError?.Invoke(error.Message);
            if (onError == null || _hall?.IsSheetVisible != true)
                _hall?.ShowBannerToast(error.Message, isError: true);
        }
        finally
        {
            _hallOp = null;
        }
    }

    internal bool HallSignOutNexus()
    {
        if (!_hallNexus.SignOut())
        {
            if (_hall?.IsSheetVisible != true)
                RefreshHall("无法清除系统钥匙串中的 Nexus 授权，请解锁设备后重试", isError: true);
            return false;
        }
        _hall?.CloseSheet();
        RefreshHall("已解除 Nexus 账号绑定");
        return true;
    }

    // Results are valid only for the installation and account that requested them.
    private readonly Dictionary<uint, (string Account, int Epoch, string Label)> _checkLabels = new();

    internal string GameCheckLabel(uint appId) =>
        _checkLabels.TryGetValue(appId, out var result) && result.Account == HallAccountKey && result.Epoch == _hallCacheEpoch
            ? result.Label : "检查更新";

    internal async Task HallOpenOneTapUpdateSheetAsync(uint appId)
    {
        if (!HallIsAppInstalled(appId))
        {
            var game = SteaMuxCatalog.Find(appId);
            string ctaHint = game.InProcessNativeReady ? "下载游戏" : "下载游戏文件";
            RefreshHall($"当前游戏尚未安装，点按「{ctaHint}」即可下载", isError: false);
            return;
        }
        if (!HallIsSignedIn)
        {
            _hall?.OpenSteamLoginPromptSheet(appId);
            return;
        }
        if (_hallOp != null) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        string account = HallAccountKey;
        int epoch = _hallCacheEpoch;
        string label = "检查更新";
        void PresentPlan(SteaMuxUpdatePlan plan, bool comparable)
        {
            cts.Token.ThrowIfCancellationRequested();
            if (account != HallAccountKey || epoch != _hallCacheEpoch) return;
            var scopedPlan = plan with { BaseComparable = comparable };
            label = scopedPlan.GameHasUpdate || scopedPlan.ModUpdates.Count > 0
                ? "更新到最新版" : comparable ? "已是最新版" : "本体版本待核实";
            _hall?.OpenUpdateSheet(scopedPlan, comparable);
        }
        try
        {
            var entry = SteaMuxCatalog.Find(appId);
            _checkLabels[appId] = (account, epoch, "正在检查…");
            _hall?.Rebuild();
            _hall?.SetBusyOverlay($"正在检查《{entry.TitleZh}》本体与 Mod 更新...");

            if (appId != 2868840)
            {
                var multiPlan = await MultiGames.CheckUpdatesAsync(_login, entry, cts.Token);
                _hall?.SetBusyOverlay(null);
                PresentPlan(multiPlan, multiPlan.TargetGameBuild != null && multiPlan.CurrentGameVersion != "未安装");
                return;
            }

            await _login.ConnectAndVerifyAsync(cts.Token);
            var builds = await _install.ReadBuildsAsync(cts.Token);
            try { SteamBuildsSeen.Write(ActiveLauncherFolder, builds); } catch { }

            var inst = InstalledBuild.Read(ActiveGameFolder);
            bool gameHasUpdate = VersionScreen.IsUpdateAvailable(inst, builds);
            BranchBuild? targetBuild = inst != null ? builds.For(inst.Branch.Length > 0 ? inst.Branch : GameInstaller.NormalBranch) : builds.Normal;

            var wsInstalled = ModSelectionSettings.Read(ActiveLauncherFolder).Workshop.Values
                .GroupBy(r => r.Item).ToDictionary(g => g.Key, g => g.First().Manifest);
            IReadOnlyList<WorkshopDownload> modUpdates = [];
            if (wsInstalled.Count > 0)
            {
                var app = await WorkshopAppAsync(cts.Token);
                var (branch, _) = GameBranch();
                var client = new WorkshopClient(_login.Connection, SteamApp.Id);
                modUpdates = await OffMainThread(() => client.CheckUpdatesAsync(wsInstalled, branch, app), cts.Token);
            }

            _hall?.SetBusyOverlay(null);
            string curVer = inst?.Version is { Length: > 0 } v ? "v" + v : "当前版本";
            string nextVer = targetBuild != null ? $"Build #{targetBuild.BuildId.ToString(CultureInfo.InvariantCulture)}" : "最新版本";
            PresentPlan(new SteaMuxUpdatePlan(
                AppId: 2868840,
                GameHasUpdate: gameHasUpdate,
                CurrentGameVersion: curVer,
                TargetGameVersion: nextVer,
                EstimatedGameBytes: 0, // No depot transfer plan is available during a version check.
                TargetGameBuild: targetBuild,
                PendingDlcChanges: 0,
                ModUpdates: modUpdates,
                IsEstimatedSize: true), inst is { Branch.Length: > 0, Manifest: > 0 } && targetBuild is { ManifestId: > 0 });
        }
        catch (UnauthorizedAccessException)
        {
            _hall?.SetBusyOverlay(null);
            _hall?.OpenNotOwnedSheet(appId);
        }
        catch (OperationCanceledException)
        {
            _hall?.SetBusyOverlay(null);
        }
        catch (Exception error)
        {
            _hall?.SetBusyOverlay(null);
            if (HandleExpiredSteamSessionIfApplicable(error, appId))
                return;
            label = "检查失败，重试";
            RefreshHall("检查更新失败：" + error.Message, isError: true);
            _hall?.OpenQueryFailureRetrySheet(appId, error.Message, () => HallOpenOneTapUpdateSheetAsync(appId).FireAndForget("Retry updates"));
        }
        finally
        {
            _hallOp = null;
            if (account == HallAccountKey && epoch == _hallCacheEpoch) _checkLabels[appId] = (account, epoch, label);
            else _checkLabels.Remove(appId);
            _hall?.Rebuild();
        }
    }

    internal async Task HallApplySelectedUpdatesAsync(
        SteaMuxUpdatePlan plan,
        bool updateGame,
        HashSet<ulong> selectedModIds,
        bool cellularConfirmed = false)
    {
        var chosenMods = plan.ModUpdates.Where(m => selectedModIds.Contains(m.Item.Id)).ToList();
        bool doGame = updateGame && plan.GameHasUpdate && plan.TargetGameBuild != null;
        if (!doGame && chosenMods.Count == 0)
            return;
        if (_hallOp != null || _hallDownloadingAppId != null)
            return;

        if (!cellularConfirmed && ShouldAskBeforeCellular())
        {
            bool known = (!doGame || plan.EstimatedGameBytes > 0) && chosenMods.All(m => m.Item.Bytes > 0);
            long estBytes = known ? (doGame ? plan.EstimatedGameBytes : 0) + chosenMods.Sum(m => (long)m.Item.Bytes) : 0;
            string sizeDesc = known ? $"（预计 {AppStorage.FormatBytes(estBytes)}）" : "。下载量暂时未知，建议连接 Wi-Fi";
            _hall?.OpenCellularConfirmSheet(
                "使用移动数据执行更新？",
                $"当前未连接 Wi-Fi，本次将通过移动数据下载所选更新项{sizeDesc}。",
                () => HallApplySelectedUpdatesAsync(plan, updateGame, new HashSet<ulong>(selectedModIds), cellularConfirmed: true)
                    .FireAndForget("Apply updates cellular"));
            return;
        }

        _hall?.CloseSheet();
        MultiGames.CurrentAccountKey = HallAccountKey;
        var succeeded = new List<string>();
        var failures = new List<string>();
        bool cancelled = false;

        using (var prepAndModCts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
        {
            _hallOp = prepAndModCts;
            try
            {
                // 1. Fail-closed pre-update backup of BOTH local saves AND mod configuration BEFORE touching any files!
                _hall?.SetBusyOverlay("正在创建更新前存档与 Mod 配置快照...");
                await Task.Run(() =>
                {
                    prepAndModCts.Token.ThrowIfCancellationRequested();
                    CreatePreUpdateBackupFailClosed(
                        plan.AppId,
                        plan.TargetGameBuild?.Branch,
                        plan.TargetGameBuild?.ManifestId ?? 0);
                }, prepAndModCts.Token);

                prepAndModCts.Token.ThrowIfCancellationRequested();

                // 2. Execute ONLY the checked Mod items and check cancellation before proceeding to base-game download!
                foreach (var modDl in chosenMods)
                {
                    prepAndModCts.Token.ThrowIfCancellationRequested();
                    var (ok, msg, notOwned) = await HallInstallWorkshopItemCoreAsync(plan.AppId, modDl.Item.Id, prepAndModCts.Token);
                    if (prepAndModCts.IsCancellationRequested)
                        throw new OperationCanceledException(prepAndModCts.Token);
                    if (ok)
                    {
                        succeeded.Add(modDl.Item.Title);
                    }
                    else
                    {
                        failures.Add($"{modDl.Item.Title}（{msg}）");
                        if (notOwned) break;
                    }
                }

                prepAndModCts.Token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            catch (Exception backupError)
            {
                _hall?.SetBusyOverlay(null);
                RefreshHall("更新已中止：自动备份未成功（" + backupError.Message + "）", isError: true);
                return;
            }
            finally
            {
                _hallOp = null;
            }
        }

        _hall?.SetBusyOverlay(null);
        if (cancelled)
        {
            InvalidateHallDiskCaches();
            string partialNote = $"已取消后续更新，完成 {succeeded.Count} 项";
            if (failures.Count > 0) partialNote += $"，失败 {failures.Count} 项，请重新检查更新";
            RefreshHall(partialNote, isError: failures.Count > 0);
            return;
        }

        if (doGame && plan.TargetGameBuild != null)
        {
            // A rebuilt pack can go straight to the native close screen, bypassing
            // the usual result toast. Carry any earlier mod failures onto that screen.
            string? modWarning = failures.Count == 0 ? null :
                $"本体已准备好，有 {failures.Count} 项模组更新失败。请重新检查更新。\n" + string.Join("\n", failures);
            string? gameErr = plan.AppId == 2868840
                ? await HallRunDownloadSpire2Async(autoEnterAfter: false, forceBranch: plan.TargetGameBuild.Branch,
                    quietSuccess: true, modWarning: modWarning)
                : await HallRunDownloadMultiGameAsync(plan.AppId, forceBranch: plan.TargetGameBuild.Branch, showReadySheetAfter: false, quietSuccess: true);

            if (gameErr == null)
                succeeded.Add("游戏本体");
            else if (string.Equals(gameErr, CancelledUpdateSentinel, StringComparison.Ordinal))
                cancelled = true;
            else
                failures.Add($"游戏本体（{gameErr}）");
        }

        InvalidateHallDiskCaches();
        if (!cancelled && failures.Count == 0)
        {
            int totalAvailable = (plan.GameHasUpdate ? 1 : 0) + plan.ModUpdates.Count;
            int remaining = Math.Max(0, totalAvailable - succeeded.Count);
            string nextLabel = remaining > 0
                ? "更新到最新版"
                : (plan.BaseComparable || doGame ? "已是最新版" : "本体版本待核实");
            _checkLabels[plan.AppId] = (HallAccountKey, _hallCacheEpoch, nextLabel);
        }
        if (_view.Step == SetupStep.Reopen) return;

        if (cancelled && failures.Count == 0)
        {
            if (doGame && !HallIsAppInstalled(plan.AppId))
            {
                RefreshHall("已暂停下载：游戏本体尚未下载完成，存档已保留，请继续下载后再游玩", isError: false);
                return;
            }
            string partialNote = succeeded.Count > 0 ? $"（已完成 {succeeded.Count} 项，游戏本体已停止）" : "（未改动现有可玩版本与存档）";
            RefreshHall("已取消更新" + partialNote, isError: false);
            return;
        }

        if (failures.Count > 0)
        {
            string okPart = succeeded.Count > 0 ? $"已完成 {succeeded.Count} 项；" : "";
            RefreshHall($"{okPart}更新未全部完成：{string.Join("；", failures)}", isError: true);
            return;
        }

        RefreshHall($"已完成所选 {succeeded.Count} 项更新（存档与 Mod 配置已备份）", isError: false);
    }

    private void CreatePreUpdateBackupFailClosed(uint appId, string? targetBranch = null, ulong targetManifest = 0)
    {
        if (appId == 2868840)
        {
            string userRoot = ActiveUserRoot;
            string launcherFolder = ActiveLauncherFolder;
            System.IO.Directory.CreateDirectory(launcherFolder);

            string? account = ActiveAccountId;
            if (string.IsNullOrEmpty(account) || !account.All(char.IsAsciiDigit) ||
                (_login != null && (HallSteamPersistenceState == SteamAuthPersistenceState.TemporarilyLocked || _login.HasUnreadableCredentials)))
            {
                throw new System.IO.IOException("当前无法核实已登录 Steam 账号的数字 ID，无法创建切换前存档备份。");
            }

            EnsureReadableSaveHierarchy(userRoot, account);
            string accountSavesDir = System.IO.Path.Combine(userRoot, "steam", account);
            string liveDigest = ComputeRestorableProgressDigest(accountSavesDir, out int restorableCount);
            bool hasRestorableProgress = restorableCount > 0;
            string? backupId = null;
            if (hasRestorableProgress)
            {
                backupId = new SaveBackupStore(userRoot).CreateSafetyBackup(account, DateTime.UtcNow, "-before-import");
                string backupAcctDir = string.IsNullOrEmpty(backupId)
                    ? ""
                    : System.IO.Path.Combine(userRoot, "save-backups", backupId, "steam", account);
                if (string.IsNullOrEmpty(backupId) ||
                    !System.IO.Directory.Exists(backupAcctDir) ||
                    ComputeRestorableProgressDigest(backupAcctDir, out int snapCount) != liveDigest ||
                    snapCount != restorableCount)
                {
                    throw new System.IO.IOException("无法创建本机存档备份。");
                }
            }
            if (!string.Equals(ActiveAccountId, account, StringComparison.Ordinal))
                throw new System.IO.IOException("备份期间登录账号发生变化，已中止后续操作以保护存档。");

            // Commit ModSelectionSettings + ModLaunchSettings + verified backup proof ONLY AFTER save snapshot & account re-check succeed!
            var selection = ModSelectionSettings.Read(launcherFolder);
            bool masterOn = ModLaunchSettings.Read(launcherFolder);
            var snapObj = new JsonObject
            {
                ["appId"] = 2868840,
                ["accountId"] = account,
                ["targetBranch"] = targetBranch ?? "",
                ["targetManifest"] = targetManifest > 0 ? targetManifest.ToString(CultureInfo.InvariantCulture) : "",
                ["backupId"] = backupId,
                ["verifiedNoSaves"] = !hasRestorableProgress,
                ["progressDigest"] = liveDigest,
                ["capturedUtc"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                ["modsMasterEnabled"] = masterOn,
                ["disabledCount"] = selection.DisabledIds.Count,
                ["disabledIds"] = new JsonArray(selection.DisabledIds.Order(StringComparer.Ordinal).Select(id => (JsonNode)id).ToArray()),
            };
            string modSnapPath = System.IO.Path.Combine(launcherFolder, "mod-config-pre-update.json");
            string modSnapTmp = modSnapPath + ".partial";
            using (var fs = new System.IO.FileStream(modSnapTmp, System.IO.FileMode.Create, System.IO.FileAccess.Write, System.IO.FileShare.None))
            {
                using (var writer = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = true }))
                {
                    snapObj.WriteTo(writer);
                }
                fs.WriteByte((byte)'\n');
            }
            System.IO.File.Move(modSnapTmp, modSnapPath, overwrite: true);
            if (!System.IO.File.Exists(modSnapPath))
                throw new System.IO.IOException("无法写入 Mod 配置备份快照。");
            return;
        }

        // 413150 / 1942280: snapshot mods-settings.json + local saves fail-closed
        string gameRoot = MultiGames.GetGameRoot(appId);
        System.IO.Directory.CreateDirectory(gameRoot);
        string modsFile = System.IO.Path.Combine(gameRoot, "mods-settings.json");
        string modsBackupFile = System.IO.Path.Combine(gameRoot, "mods-settings.pre-update.json");
        if (System.IO.File.Exists(modsFile))
        {
            System.IO.File.Copy(modsFile, modsBackupFile, overwrite: true);
            if (!System.IO.File.Exists(modsBackupFile))
                throw new System.IO.IOException("无法写入 Mod 配置备份快照。");
        }
        else
        {
            System.IO.File.WriteAllText(modsBackupFile, "{\"masterEnabled\":true}\n");
        }

        string stdSaves = MultiGames.GetSavesFolder(appId, modded: false);
        string modSaves = MultiGames.GetSavesFolder(appId, modded: true);
        if (SaveBackupStore.EnumerateRegularFiles(stdSaves).Any() || SaveBackupStore.EnumerateRegularFiles(modSaves).Any())
        {
            var slot = MultiGames.CreateBackup(appId, manual: false);
            if (slot == null)
                throw new System.IO.IOException("无法创建本机存档备份。");
        }
    }

    private void InvalidateSpirePreUpdateBackupProof()
    {
        try
        {
            if (ActiveLauncherFolder is not { Length: > 0 } lf) return;
            string snapPath = System.IO.Path.Combine(lf, "mod-config-pre-update.json");
            if (System.IO.File.Exists(snapPath))
                System.IO.File.Delete(snapPath);
        }
        catch { }
    }

    private void BindPreUpdateBackupManifest(string branch, ulong manifestId)
    {
        if (manifestId == 0 || ActiveLauncherFolder is not { Length: > 0 } lf)
            return;
        string snapPath = System.IO.Path.Combine(lf, "mod-config-pre-update.json");
        if (!System.IO.File.Exists(snapPath))
            return;
        try
        {
            if (JsonNode.Parse(System.IO.File.ReadAllText(snapPath)) is not JsonObject obj)
                return;
            string? acct = obj["accountId"]?.GetValue<string>();
            string? targetBranch = obj["targetBranch"]?.GetValue<string>();
            if (!string.Equals(acct, ActiveAccountId, StringComparison.Ordinal))
                return;
            if (!string.IsNullOrEmpty(targetBranch) && !string.Equals(targetBranch, branch, StringComparison.OrdinalIgnoreCase))
                return;
            string manifestStr = manifestId.ToString(CultureInfo.InvariantCulture);
            if (string.Equals(obj["targetManifest"]?.GetValue<string>(), manifestStr, StringComparison.Ordinal) &&
                string.Equals(targetBranch, branch, StringComparison.OrdinalIgnoreCase))
                return;
            obj["targetBranch"] = branch;
            obj["targetManifest"] = manifestStr;
            string tmp = snapPath + ".partial";
            using (var fs = new System.IO.FileStream(tmp, System.IO.FileMode.Create, System.IO.FileAccess.Write, System.IO.FileShare.None))
            {
                using (var writer = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = true }))
                {
                    obj.WriteTo(writer);
                }
                fs.WriteByte((byte)'\n');
            }
            System.IO.File.Move(tmp, snapPath, overwrite: true);
        }
        catch { }
    }

    private void EnsurePendingPreUpdateBackupVerified(PendingGameDownload pending)
    {
        if (ActiveLauncherFolder is not { Length: > 0 } lf)
            return;
        string preUpdateSnap = System.IO.Path.Combine(lf, "mod-config-pre-update.json");
        bool isSwitchOrUpdate = System.IO.File.Exists(preUpdateSnap) ||
                                SteamBuildsSeen.Read(lf) != null ||
                                GameLoader.GameIsPresent;
        if (!isSwitchOrUpdate)
            return;

        string? account = ActiveAccountId;
        if (string.IsNullOrEmpty(account) || !account.All(char.IsAsciiDigit) ||
            (_login != null && (HallSteamPersistenceState == SteamAuthPersistenceState.TemporarilyLocked || _login.HasUnreadableCredentials)))
        {
            throw new System.IO.IOException("当前无法核实已登录 Steam 账号的数字 ID，无法验证切换前存档备份。");
        }

        string userRoot = ActiveUserRoot;
        if (HasVerifiedPreUpdateBackup(preUpdateSnap, userRoot, account, pending))
            return;

        CreatePreUpdateBackupFailClosed(2868840, pending.Branch, pending.Manifest);
    }

    private static bool HasVerifiedPreUpdateBackup(string snapPath, string userRoot, string account, PendingGameDownload pending)
    {
        if (!System.IO.File.Exists(snapPath))
            return false;
        try
        {
            EnsureReadableSaveHierarchy(userRoot, account);
            var node = JsonNode.Parse(System.IO.File.ReadAllText(snapPath));
            if (node == null)
                return false;
            string? recordedAcct = node["accountId"]?.GetValue<string>();
            if (!string.Equals(recordedAcct, account, StringComparison.Ordinal))
                return false;

            string? recordedBranch = node["targetBranch"]?.GetValue<string>();
            if (string.IsNullOrEmpty(recordedBranch) ||
                !string.Equals(recordedBranch, pending.Branch, StringComparison.OrdinalIgnoreCase))
                return false;

            string? recordedManifest = node["targetManifest"]?.GetValue<string>();
            if (string.IsNullOrEmpty(recordedManifest) ||
                !string.Equals(recordedManifest, pending.Manifest.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
                return false;

            string accountSavesDir = System.IO.Path.Combine(userRoot, "steam", account);
            string liveDigest = ComputeRestorableProgressDigest(accountSavesDir, out int liveRestorableCount);
            if (liveRestorableCount == 0)
                return node["verifiedNoSaves"]?.GetValue<bool>() == true;

            string? backupId = node["backupId"]?.GetValue<string>();
            if (string.IsNullOrEmpty(backupId) || backupId.Contains('/') || backupId.Contains('\\') || backupId.Contains(".."))
                return false;

            string backupAcctDir = System.IO.Path.Combine(userRoot, "save-backups", backupId, "steam", account);
            if (!System.IO.Directory.Exists(backupAcctDir))
                return false;

            string snapDigest = ComputeRestorableProgressDigest(backupAcctDir, out int snapRestorableCount);
            return snapRestorableCount == liveRestorableCount &&
                   string.Equals(snapDigest, liveDigest, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static void EnsureReadableSaveHierarchy(string userRoot, string account)
    {
        static void RequireSearchableDir(string dirPath)
        {
            if (!System.IO.Directory.Exists(dirPath)) return;
            if (!OperatingSystem.IsWindows())
            {
                const System.IO.UnixFileMode need = System.IO.UnixFileMode.UserRead | System.IO.UnixFileMode.UserExecute;
                if ((System.IO.File.GetUnixFileMode(dirPath) & need) != need)
                    throw new UnauthorizedAccessException("存档目录访问权限受限，无法核实本机存档状态。");
            }
            _ = System.IO.Directory.EnumerateFileSystemEntries(dirPath).FirstOrDefault();
        }

        RequireSearchableDir(userRoot);
        string steamDir = System.IO.Path.Combine(userRoot, "steam");
        RequireSearchableDir(steamDir);
        RequireSearchableDir(System.IO.Path.Combine(steamDir, account));
    }

    private static bool IsRestorableProgressRelativePath(string rel)
    {
        if (rel == "import-manifest.json") return false;
        if (rel.StartsWith("modded/", StringComparison.OrdinalIgnoreCase))
        {
            string inner = rel["modded/".Length..];
            return SaveImportStore.IsProfileFile(inner) && SaveImportStore.IsImportable(inner);
        }
        return SaveImportStore.IsImportable(rel);
    }

    private static string ComputeRestorableProgressDigest(string accountDir, out int restorableCount)
    {
        restorableCount = 0;
        var files = new List<(string Rel, System.IO.FileInfo Info)>();
        foreach (var file in SaveBackupStore.EnumerateRegularFiles(accountDir))
        {
            string rel = System.IO.Path.GetRelativePath(accountDir, file.FullName).Replace(System.IO.Path.DirectorySeparatorChar, '/');
            if (IsRestorableProgressRelativePath(rel))
                files.Add((rel, file));
        }
        if (files.Count == 0)
            return "empty";

        files.Sort((a, b) => StringComparer.Ordinal.Compare(a.Rel, b.Rel));
        using var hasher = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        byte[] buffer = new byte[16384];
        foreach (var (rel, info) in files)
        {
            byte[] header = System.Text.Encoding.UTF8.GetBytes($"{rel}\0{info.Length}\0");
            hasher.AppendData(header);
            using var fs = new System.IO.FileStream(info.FullName, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite);
            int read;
            while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
                hasher.AppendData(buffer, 0, read);
            hasher.AppendData([0]);
            restorableCount++;
        }
        return System.Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
    }

    private sealed class HallGuardBridge(Launcher owner, CancellationToken cancel) : ISteamGuardPrompt
    {
        public void AwaitingMobileApproval()
        {
            Callable.From(() => owner._hall?.UpdateAuthSheetStatus(
                "请打开手机 Steam App，在安全令中点击批准本次登录", spinning: true)).CallDeferred();
        }

        public Task<string> RequestCodeAsync(string? sentTo, bool previousCodeWasIncorrect)
        {
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            owner._hallGuardCodeWait = tcs;
            cancel.Register(() => tcs.TrySetCanceled(cancel));
            string hint = sentTo == null
                ? "请输入手机 Steam App 中显示的 5 位安全令验证码"
                : $"请输入发送至 {sentTo} 的邮箱安全令验证码";
            if (previousCodeWasIncorrect) hint = "验证码不正确，请重新输入：" + hint;
            Callable.From(() => owner._hall?.ShowAuthGuardInput(hint)).CallDeferred();
            return tcs.Task;
        }
    }
}
