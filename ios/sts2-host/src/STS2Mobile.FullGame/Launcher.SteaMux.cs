using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using STS2Mobile.GamePatcher;
using STS2Mobile.Launcher;
using STS2Mobile.Platform;
using STS2Mobile.Steam;
using STS2Mobile.Steam.Cloud;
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
    bool UploadingToCloud,
    SaveSetKind SourceSet,
    CloudSaveComparison Comparison,
    IReadOnlyList<SaveFileState> LocalStates,
    IReadOnlyList<CloudFileInfo> CloudListed);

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
    private SteaMuxPickMode _hallPickMode = SteaMuxPickMode.None;
    private uint _hallPickingAppId = 2868840;
    private CancellationTokenSource? _hallOp;
    private TaskCompletionSource<string>? _hallGuardCodeWait;
    private uint? _hallDownloadingAppId;
    private double _hallDownloadFraction;
    private string _hallDownloadTitle = "";
    private string _hallDownloadDetail = "";
    private double _updaterPollElapsed;
    private bool _hallStartupSettled;

    internal SteaMuxPrefs HallPrefs => _hallPrefs;
    internal SteaMuxArtCache HallArt => _hallArt ??= new SteaMuxArtCache(LauncherFolder);
    internal SteaMuxMultiGameManager MultiGames => _multiGames ??= new SteaMuxMultiGameManager(ProjectSettings.GlobalizePath("user://"));
    internal SteaMuxSelfUpdater SelfUpdater => _selfUpdater;
    internal bool IsHallStartupSettled => _hallStartupSettled;

    internal bool HallIsSignedIn => _login?.HasStoredCredentials == true;
    internal string? HallAccountName => HallIsSignedIn ? _login.AccountName : null;
    internal string HallPersonaName => HallIsSignedIn ? _login.PlayerName : "未登录";
    internal bool HallTokenLockEnabled => HallIsSignedIn && _login.LockToken;

    internal uint? HallDownloadingAppId => _hallDownloadingAppId;
    internal double HallDownloadFraction => _hallDownloadFraction;
    internal string HallDownloadTitle => _hallDownloadTitle;
    internal string HallDownloadDetail => _hallDownloadDetail;

    private void InitSteaMuxHall()
    {
        if (OS.GetEnvironment("STS2_SCREEN").Length > 0) return;
        Engine.MaxFps = 0;
        DeviceHaptics.SuppressInLauncher = true;
        _hallPrefs = SteaMuxPrefs.Load(LauncherFolder);
        _hallArt = new SteaMuxArtCache(LauncherFolder);
        _multiGames = new SteaMuxMultiGameManager(ProjectSettings.GlobalizePath("user://"));
        _hall = new SteaMuxHall(this);
        AddChild(_hall);
        SetLegacyViewSuspended(true);
        _selfUpdater.StartCheck();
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
        _updaterPollElapsed += delta;
        if (_updaterPollElapsed < 1.0) return;
        _updaterPollElapsed = 0;
        if (_selfUpdater.Poll())
            _hall.Rebuild();
    }

    private void RefreshHall(string? bannerToast = null, bool isError = false)
    {
        if (_hall == null || _gameStarted) return;
        SetLegacyViewSuspended(true);
        _hall.Visible = true;
        if (bannerToast != null) _hall.ShowBannerToast(bannerToast, isError);
        _hall.Rebuild();
    }

    internal bool HallIsAppInstalled(uint appId) =>
        appId == 2868840
            ? (_noGameReason == null && _installer?.Pending == null && GameLoader.GameIsPresent)
            : MultiGames.IsInstalled(appId);

    internal bool HallIsAppDownloading(uint appId) => _hallDownloadingAppId == appId;

    internal bool HallHasAppPendingDownload(uint appId) =>
        appId == 2868840 ? _installer?.Pending != null : MultiGames.HasPartialDownload(appId);

    internal int HallInstalledGamesCount() =>
        SteaMuxCatalog.Games.Count(g => HallIsAppInstalled(g.AppId));

    internal string HallInstalledVersionLabel(uint appId)
    {
        if (appId == 2868840)
        {
            var inst = Installed;
            return inst?.Version is { Length: > 0 } v ? "v" + v : "已就绪";
        }
        return MultiGames.ReadInstalledMeta(appId)?.VersionLabel ?? "已就绪";
    }

    internal SteaMuxMergedDlcSummary HallReadMergedDlcs(uint appId) =>
        appId == 2868840 ? SteaMuxMergedDlcSummary.Empty(2868840) : MultiGames.ReadMergedDlcs(appId);

    internal bool HallModsMasterEnabled(uint appId) =>
        appId == 2868840 ? ModLaunchSettings.Read(LauncherFolder) : MultiGames.IsModsMasterEnabled(appId);

    internal (int EnabledCount, int TotalCount, IReadOnlyList<SteaMuxUnifiedModItem> Items) HallReadUnifiedMods(uint appId)
    {
        if (appId != 2868840)
        {
            var (en, tot, items, _) = MultiGames.ReadMods(appId);
            return (en, tot, items);
        }

        try
        {
            ModPackageImport.Recover(ModInputs);
            var selection = ModSelectionSettings.Read(LauncherFolder);
            var lastStart = ModStartRecord.Read(LauncherFolder);
            var offInGame = TryAccountId() is { } account ? GameModList.OffInGame(ProjectSettings.GlobalizePath("user://"), account) : null;
            var rawItems = ModLibrary.Read(ModInputs, selection, ModLaunchSettings.Enabled, _modsPrepared, _modsChanged, Installed?.Version, lastStart, offInGame);
            var wsRecords = selection.Workshop;

            var mapped = rawItems.Select(i =>
            {
                bool isWs = wsRecords.TryGetValue(i.Id, out var ws);
                string src = isWs ? "创意工坊" : "本地导入";
                string ver = isWs && ws != null
                    ? DateTimeOffset.FromUnixTimeSeconds(ws.Updated).ToLocalTime().ToString("MM-dd 更新", CultureInfo.InvariantCulture)
                    : i.Id;
                string? warn = i.Issues.Count > 0 ? i.Issues[0].Text : null;
                return new SteaMuxUnifiedModItem(i.Id, i.Name, src, ver, i.On, warn, isWs ? ws?.Item : null);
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
        if (appId != 2868840)
            return MultiGames.ReadLocalSaveInfo(appId);

        bool modsOn = HallModsMasterEnabled(2868840);
        string modeTag = modsOn ? "Mod 存档" : "原版存档";
        try
        {
            string userRoot = ProjectSettings.GlobalizePath("user://");
            string? account = HallIsSignedIn ? TryAccountId() : null;
            if (account != null)
            {
                var summary = new SaveImportStore(userRoot).SummarizeLocal(account);
                int backups = new SaveBackupStore(userRoot).List(account).Count;
                var active = modsOn ? summary.Modded : summary.Standard;
                if (active.Files > 0 && active.LastChanged is { } ts)
                {
                    DateTimeOffset local = ts.ToLocalTime();
                    return ($"已保存到手机 · {local:HH:mm}", $"{modeTag}  ·  {local:MM-dd HH:mm}  ·  {active.Files} 个文件", backups);
                }
                return ($"已保存到手机", $"{modeTag}  ·  原版 {summary.Standard.Files} 个 / Mod {summary.Modded.Files} 个文件", backups);
            }
        }
        catch { }

        return (HallIsAppInstalled(2868840) ? "已保存到手机" : "手机本地独立存储", $"{modeTag}  ·  默认保存在这台手机", 0);
    }

    internal (int InstalledCount, string UsedText, string FreeText) HallReadStorageSummary()
    {
        int count = HallInstalledGamesCount();
        try
        {
            string gameDir = GamePreparation.GameFolderOnDisk;
            long used = DirBytes(gameDir) + DirBytes(ModInputs) + MultiGames.TotalUsedBytes();
            long free = DeviceStorage.FreeBytes(System.IO.Path.GetDirectoryName(gameDir)!);
            return (count, AppStorage.FormatBytes(used), AppStorage.FormatBytes(free));
        }
        catch
        {
            return (count, "0 MB", "充足");
        }
    }

    private static long DirBytes(string path)
    {
        if (!System.IO.Directory.Exists(path)) return 0;
        long sum = 0;
        foreach (string f in System.IO.Directory.EnumerateFiles(path, "*", System.IO.SearchOption.AllDirectories))
        {
            try { sum += new System.IO.FileInfo(f).Length; } catch { }
        }
        return sum;
    }

    internal void HallToggleModsMaster(uint appId)
    {
        if (appId != 2868840)
        {
            bool nextMulti = !MultiGames.IsModsMasterEnabled(appId);
            MultiGames.SetModsMasterEnabled(appId, nextMulti);
            RefreshHall(nextMulti ? "已开启 Mod 模式（使用独立 Mod 存档槽）" : "已切回纯净原版存档模式");
            return;
        }

        bool next = !ModLaunchSettings.Read(LauncherFolder);
        try
        {
            ModLaunchSettings.Write(LauncherFolder, next);
            _modsSwitchChanged = true;
            RefreshHall(next ? "已开启 Mod 模式（启动游戏时自动加载）" : "已切回原版模式（触控适配依然生效）");
        }
        catch (Exception error)
        {
            RefreshHall("无法保存 Mod 开关：" + error.Message, isError: true);
        }
    }

    internal async Task HallToggleSingleModAsync(uint appId, string id)
    {
        if (appId != 2868840)
        {
            MultiGames.ToggleSingleMod(appId, id);
            RefreshHall();
            return;
        }

        if (_modInstalling) return;
        _modInstalling = true;
        try
        {
            var selection = ModSelectionSettings.Read(LauncherFolder);
            bool on = !selection.IsEnabled(id);
            selection.WithEnabled(id, on).Write(LauncherFolder);
            _modsChanged.Add(id);
            if (on && _noGameReason == null)
            {
                string game = GamePreparation.GameFolderOnDisk;
                string? refusal = await Task.Run(() => GameAssemblyPreparation.ForApp(game, includeImportedMods: true, selection: selection).CheckMods());
                if (refusal != null)
                {
                    RefreshHall(refusal, isError: true);
                    return;
                }
            }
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
            await Task.Run(() => MultiGames.DeleteSingleMod(appId, id));
            RefreshHall("已移除 Mod：" + id);
            return;
        }

        if (_modInstalling) return;
        _modInstalling = true;
        try
        {
            string inputs = ModInputs;
            await Task.Run(() => ModPackageImport.Delete(inputs, id));
            ModSelectionSettings.Read(LauncherFolder).Removed(id).Write(LauncherFolder);
            _modsChanged.Add(id);
            RefreshHall("已移除 Mod：" + id);
        }
        catch (Exception error)
        {
            RefreshHall("移除失败：" + error.Message, isError: true);
        }
        finally { _modInstalling = false; }
    }

    internal void HallCancelActiveOperation()
    {
        _hallOp?.Cancel();
        _attempt?.Cancel();
    }

    /// <summary>Primary button on 03/05: Play (or open Ready &amp; Export sheet for 413150/1942280), or download in-place.</summary>
    internal void HallPrimaryPlayOrDownload(uint appId)
    {
        if (_hallDownloadingAppId != null)
        {
            HallCancelActiveOperation();
            return;
        }

        if (HallIsAppInstalled(appId))
        {
            if (appId != 2868840)
            {
                _hall?.OpenExternalEngineReadySheet(appId);
                return;
            }

            if (ModChangesPending && ModChangesNeedReopen)
            {
                ShowReopen("Mod 变更已就绪。\n请上滑关闭 SteaMux 后重新打开，即可进入游戏。", openGameNext: true);
                return;
            }
            if (!HallIsSignedIn)
            {
                _hall?.OpenSteamLoginPromptSheet();
                return;
            }
            _hall?.SetBusyOverlay("正在启动《杀戮尖塔 2》...");
            Play();
            return;
        }

        if (!HallIsSignedIn)
        {
            _hall?.OpenSteamLoginPromptSheet();
            return;
        }

        if (appId == 2868840)
            HallRunDownloadSpire2Async(autoEnterAfter: true).FireAndForget("Hall Spire 2 download");
        else
            HallRunDownloadMultiGameAsync(appId).FireAndForget("Hall multi-game download");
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
            _hall?.SetBusyOverlay($"正在打包《{entry.TitleZh}》已合包正版目录...");
            string zipPath = await Task.Run(() => MultiGames.ExportMergedDepotArchive(entry, cts.Token), cts.Token);
            _hall?.SetBusyOverlay(null);
            if (!ShareSheet.Open(zipPath))
                RefreshHall($"已生成合包文件：{System.IO.Path.GetFileName(zipPath)}", isError: false);
        }
        catch (OperationCanceledException)
        {
            _hall?.SetBusyOverlay(null);
        }
        catch (Exception error)
        {
            _hall?.SetBusyOverlay(null);
            RefreshHall("导出合包目录失败：" + error.Message, isError: true);
        }
        finally { _hallOp = null; }
    }

    internal async Task HallSignInPasswordAsync(string account, string password)
    {
        if (_hallOp != null) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        try
        {
            _hall?.UpdateAuthSheetStatus("正在连接 Steam 验证账号...", spinning: true);
            var guard = new HallGuardBridge(this, cts.Token);
            await _login.SignInWithPasswordGeneralAsync(account, password, guard, cts.Token);
            _hall?.CloseSheet();
            RefreshHall($"已登录 Steam：{_login.AccountName}");
        }
        catch (OperationCanceledException)
        {
            _hall?.UpdateAuthSheetStatus("已取消登录", spinning: false);
        }
        catch (Exception error)
        {
            _hall?.UpdateAuthSheetStatus(SignInFailure.Describe(error, LauncherTheme.DeviceNoun()), spinning: false, isError: true);
        }
        finally
        {
            _hallGuardCodeWait = null;
            _hallOp = null;
        }
    }

    internal async Task HallSignInQrAsync()
    {
        if (_hallOp != null) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        try
        {
            _hall?.UpdateAuthSheetStatus("正在生成 Steam 扫码挑战...", spinning: true);
            await _login.SignInQrGeneralAsync(challenge =>
            {
                Callable.From(() =>
                {
                    if (cts.IsCancellationRequested || _hall == null) return;
                    using Image qrImg = LauncherView.RenderChallenge(challenge);
                    _hall.UpdateAuthSheetQr(ImageTexture.CreateFromImage(qrImg), "请使用手机 Steam App 扫码确认登录");
                }).CallDeferred();
            }, cts.Token);
            _hall?.CloseSheet();
            RefreshHall($"已扫码登录 Steam：{_login.AccountName}");
        }
        catch (OperationCanceledException)
        {
            _hall?.UpdateAuthSheetStatus("已停止扫码", spinning: false);
        }
        catch (Exception error)
        {
            _hall?.UpdateAuthSheetStatus(SignInFailure.Describe(error, LauncherTheme.DeviceNoun()), spinning: false, isError: true);
        }
        finally
        {
            _hallOp = null;
        }
    }

    internal void HallSubmitGuardCode(string code)
    {
        _hallGuardCodeWait?.TrySetResult(code.Trim().ToUpperInvariant());
        _hall?.UpdateAuthSheetStatus("正在向 Steam 核验安全令...", spinning: true);
    }

    internal async Task HallSignOutAsync()
    {
        if (_hallOp != null) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        try
        {
            _hall?.SetBusyOverlay("正在退出 Steam 账号...");
            await _login.SignOutAsync(cts.Token);
            _hall?.SetBusyOverlay(null);
            _hall?.CloseSheet();
            RefreshHall("已退出当前 Steam 账号（本地游戏与存档保留）");
        }
        finally { _hallOp = null; }
    }

    internal async Task HallToggleTokenLockAsync()
    {
        if (!HallIsSignedIn || _hallOp != null) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        try
        {
            bool wanted = !_login.LockToken;
            bool ok = await _login.SetTokenLockAsync(wanted, cts.Token);
            RefreshHall(ok ? (wanted ? "已开启面容 / 密码锁保护" : "已关闭登录凭证锁") : "系统钥匙串状态未变更", isError: !ok);
        }
        catch (Exception error)
        {
            RefreshHall("切换失败：" + error.Message, isError: true);
        }
        finally { _hallOp = null; }
    }

    /// <summary>Runs Spire 2 (2868840) Steam depot download + ASTC texture conversion with in-place button progress (Screen 05).</summary>
    internal async Task HallRunDownloadSpire2Async(bool autoEnterAfter, string? forceBranch = null)
    {
        if (_hallDownloadingAppId != null || _hallOp != null) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        _hallDownloadingAppId = 2868840;
        _hallDownloadFraction = 0.01;
        _hallDownloadTitle = "正在核验入库状态";
        _hallDownloadDetail = "直连 Steam 验证账号授权...";
        RefreshHall();

        try
        {
            await _login.ConnectAndVerifyAsync(cts.Token);
            UpdateInlineProgress(0.03, "正在读取仓库清单", "正在获取《杀戮尖塔 2》最新构建...");

            GameVersionCheck chosenCheck;
            if (_installer.Pending is { } pending && forceBranch == null)
            {
                chosenCheck = _installer.CheckPending(pending);
            }
            else
            {
                var builds = await _install.ReadBuildsAsync(cts.Token);
                try { SteamBuildsSeen.Write(LauncherFolder, builds); } catch { }
                string branch = (forceBranch ?? Installed?.Branch) is { Length: > 0 } b ? b : GameInstaller.NormalBranch;
                var candidate = builds.For(branch) ?? builds.Normal ?? builds.Beta;
                chosenCheck = _installer.Check(candidate);
                if (chosenCheck.Problem != GameVersionProblem.None)
                    throw new InvalidOperationException("当前 Steam 分支暂无可用构建。");
            }

            using var depot = await SteamDepot.OpenAsync(_login.Connection, SteamApp.Id, GameLayout.Depot,
                chosenCheck.Build!.ManifestId, chosenCheck.Build.Branch, cts.Token);
            var plan = _installer.Plan(chosenCheck.Profile, depot.Manifest);
            chosenCheck = _installer.CheckSpace(chosenCheck, plan);
            if (chosenCheck.Problem == GameVersionProblem.NotEnoughSpace)
            {
                throw new System.IO.IOException($"手机剩余空间不足：需要约 {AppStorage.FormatBytes(chosenCheck.RequiredBytes)}。");
            }

            if (!chosenCheck.Tested)
            {
                UpdateInlineProgress(0.05, "正在预检兼容补丁", "核对新版程序集与移动端触控层...");
                chosenCheck = await _installer.CheckCodeAsync(chosenCheck, plan, depot, GamePreparation.CheckCodeAsync, cts.Token);
                if (chosenCheck.Problem != GameVersionProblem.None)
                    throw new InvalidOperationException("该游戏版本暂不兼容：" + chosenCheck.Reason);
            }

            await Task.Run(() =>
            {
                _installer.Begin(chosenCheck.Build!.Branch, chosenCheck.Build.ManifestId, chosenCheck.Build.BuildId);
                _installer.TakeCheckedCode(chosenCheck.Build.ManifestId, plan);
            }, cts.Token);

            int lastPct = -1;
            await _installer.DownloadAsync(plan, depot, (done, total) =>
            {
                int pct = (int)(done * 100 / Math.Max(total, 1));
                if (Interlocked.Exchange(ref lastPct, pct) == pct) return;
                Callable.From(() =>
                {
                    if (!cts.IsCancellationRequested)
                    {
                        string bytesText = $"{AppStorage.FormatBytes(done)} / {AppStorage.FormatBytes(total)}  ·  点按卡片可暂停";
                        UpdateInlineProgress(0.06 + 0.69 * (pct / 100.0), "正在下载游戏", bytesText);
                    }
                }).CallDeferred();
            }, cts.Token);

            _noGameReason = NoGame;
            UpdateInlineProgress(0.76, "正在优化移动端贴图", "首次运行 ASTC 贴图转码与补丁编织...");
            var prepared = await GamePreparation.RunAsync((done, total) =>
            {
                double f = total > 0 ? done / (double)total : 0;
                Callable.From(() =>
                {
                    if (!cts.IsCancellationRequested)
                        UpdateInlineProgress(0.76 + 0.22 * f, "正在优化移动端贴图", $"已完成 {done} / {total} 张贴图");
                }).CallDeferred();
            });

            if (prepared.Status != PreparationStatus.Prepared && prepared.Status != PreparationStatus.Cached)
                throw new InvalidOperationException(prepared.Message ?? "游戏资源准备失败，请重试。");

            _hallDownloadingAppId = null;
            _noGameReason = null;
            _modsPrepared = true;

            if (prepared.Status == PreparationStatus.Prepared)
            {
                _hall?.Hide();
                await FinishSetupAsync();
                return;
            }

            RefreshHall("《杀戮尖塔 2》已就绪，存档默认保存在本机");
            if (autoEnterAfter) Play();
        }
        catch (OperationCanceledException)
        {
            _hallDownloadingAppId = null;
            RefreshHall("已暂停下载，下次点击开始游戏可断点续传");
        }
        catch (UnauthorizedAccessException)
        {
            _hallDownloadingAppId = null;
            RefreshHall();
            _hall?.OpenNotOwnedSheet(2868840);
        }
        catch (Exception error)
        {
            _hallDownloadingAppId = null;
            RefreshHall("下载中断：" + error.Message, isError: true);
        }
        finally
        {
            _hallDownloadingAppId = null;
            _hallOp = null;
            try { _installer.DeleteCheckedCode(); } catch { }
        }
    }

    /// <summary>Runs Stardew Valley (413150) or Brotato (1942280) Steam depot + Multi-DLC auto-merge download.</summary>
    internal async Task HallRunDownloadMultiGameAsync(uint appId, string? forceBranch = null, bool showReadySheetAfter = true)
    {
        if (_hallDownloadingAppId != null || _hallOp != null) return;
        var entry = SteaMuxCatalog.Find(appId);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        _hallDownloadingAppId = appId;
        _hallDownloadFraction = 0.01;
        _hallDownloadTitle = "正在下载游戏";
        _hallDownloadDetail = $"正在直连 Steam 核对《{entry.TitleZh}》与所购 DLC...";
        RefreshHall();

        try
        {
            var merged = await MultiGames.DownloadFromSteamAsync(
                _login,
                entry,
                forceBranch,
                (frac, title, detail) =>
                {
                    Callable.From(() =>
                    {
                        if (!cts.IsCancellationRequested)
                            UpdateInlineProgress(frac, title, detail);
                    }).CallDeferred();
                },
                cts.Token);

            _hallDownloadingAppId = null;
            string dlcToast = merged.MergedDlcCount > 0 ? $"（已自动合并 {merged.MergedDlcCount} 个正版 DLC）" : "";
            RefreshHall($"《{entry.TitleZh}》正版资源已就绪{dlcToast}");
            if (showReadySheetAfter)
                _hall?.OpenExternalEngineReadySheet(appId);
        }
        catch (OperationCanceledException)
        {
            _hallDownloadingAppId = null;
            RefreshHall("已暂停下载，已下载分块已保留，下次点击可继续");
        }
        catch (UnauthorizedAccessException)
        {
            _hallDownloadingAppId = null;
            RefreshHall();
            _hall?.OpenNotOwnedSheet(appId);
        }
        catch (Exception error)
        {
            _hallDownloadingAppId = null;
            RefreshHall("下载未完成：" + error.Message, isError: true);
        }
        finally
        {
            _hallDownloadingAppId = null;
            _hallOp = null;
        }
    }

    private void UpdateInlineProgress(double fraction, string title, string detail)
    {
        _hallDownloadFraction = Math.Clamp(fraction, 0.0, 1.0);
        _hallDownloadTitle = title;
        _hallDownloadDetail = detail;
        _hall?.UpdateDownloadUiOnly(_hallDownloadFraction, _hallDownloadTitle, _hallDownloadDetail);
    }

    /// <summary>Prepares live comparison for Screen 07 (Upload to Steam Cloud) or Screen 08 (Download from Steam Cloud).</summary>
    internal async Task HallPrepareCloudSheetAsync(uint appId, bool uploading)
    {
        if (appId != 2868840)
        {
            var game = SteaMuxCatalog.Find(appId);
            RefreshHall($"《{game.TitleZh}》建议使用下方「导出存档 / 导入存档文件」在不同设备间无损传档", isError: false);
            return;
        }

        if (!HallIsSignedIn)
        {
            _hall?.OpenSteamLoginPromptSheet();
            return;
        }
        if (_hallOp != null) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        try
        {
            _hall?.SetBusyOverlay("正在连接 Steam 云端核对存档进度...");
            await _login.ConnectAndVerifyAsync(cts.Token);
            string account = _login.SteamId.ToString(CultureInfo.InvariantCulture);
            string userRoot = ProjectSettings.GlobalizePath("user://");
            var imports = new SaveImportStore(userRoot);
            SaveSetKind sourceSet = HallModsMasterEnabled(2868840) ? SaveSetKind.Modded : SaveSetKind.Standard;
            var localStates = await Task.Run(() => imports.ListSaves(account, uploading ? sourceSet : SaveSetKind.Standard), cts.Token);

            var conn = _login.Connection;
            conn.SuspendIdleTimeout();
            List<CloudFileInfo> cloudListed;
            try
            {
                using var cloud = new CloudClient(conn, GodotSteamLogger.Instance);
                var downloader = new CloudSaveDownloader(cloud);
                var all = await Task.Run(() => downloader.ListAsync(cts.Token, retry: true), cts.Token).WaitAsync(cts.Token);
                cloudListed = all.Where(f => SaveImportStore.IsImportable(f.Name)).ToList();
            }
            finally
            {
                conn.ResumeIdleTimeout();
            }

            _hall?.SetBusyOverlay(null);
            if (uploading && localStates.Count == 0)
            {
                RefreshHall("这台手机还没有可上传的本地存档", isError: true);
                return;
            }
            if (!uploading && cloudListed.Count == 0)
            {
                RefreshHall("Steam 云端暂无存档记录", isError: true);
                return;
            }

            var comparison = CloudSaveComparison.Compare(localStates,
                cloudListed.Select(f => new SaveFileState(f.Name, f.Sha1Hex, f.Size, f.Timestamp)));
            _hall?.OpenCloudConfirmSheet(new SteaMuxCloudPreview(uploading, sourceSet, comparison, localStates, cloudListed));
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
            string account = _login.SteamId.ToString(CultureInfo.InvariantCulture);
            string userRoot = ProjectSettings.GlobalizePath("user://");
            var imports = new SaveImportStore(userRoot);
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
                        RefreshHall("Steam 云端进度已与本机一致，无需重复上传");
                        return;
                    }
                    var replaced = new HashSet<string>(preview.Comparison.ToSend.Concat(preview.Comparison.ToRemove), StringComparer.Ordinal);
                    var toBackup = preview.CloudListed.Where(f => replaced.Contains(f.Name)).ToList();
                    if (toBackup.Count > 0)
                    {
                        _hall?.SetBusyOverlay($"正在先将云端旧进度备份到本机 ({toBackup.Count} 个文件)...");
                        var copies = await downloader.DownloadAsync(toBackup, null, cts.Token);
                        await Task.Run(() => imports.BackUpCloud(account,
                            copies.Select(f => new StagedSave(f.Name, f.Content, f.Sha1Hex, f.Timestamp.ToUnixTimeSeconds())).ToList(),
                            DateTime.UtcNow), cts.Token);
                    }
                    var stateMap = preview.LocalStates.ToDictionary(s => s.Name, StringComparer.Ordinal);
                    var uploads = await Task.Run(() => preview.Comparison.ToSend.Select(name =>
                    {
                        byte[] content = imports.ReadSave(account, name, preview.SourceSet);
                        return new CloudUpload(name, content, stateMap[name].Time);
                    }).ToList(), cts.Token);

                    _hall?.SetBusyOverlay($"正在上传存档至 Steam 云 ({uploads.Count} 个文件)...");
                    var res = await new CloudSaveUploader(cloud).SendAsync(uploads, preview.Comparison.ToRemove, null, cts.Token);
                    _hall?.SetBusyOverlay(null);
                    RefreshHall($"已备份旧档并上传 {res.Written} 个存档文件到 Steam 云");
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

                    _hall?.SetBusyOverlay("正在先自动备份手机进度并写入云档...");
                    var stagedFiles = new List<StagedSave>();
                    foreach (var f in downloaded)
                        stagedFiles.Add(new StagedSave(f.Name, f.Content, f.Sha1Hex, f.Timestamp.ToUnixTimeSeconds()));
                    foreach (var f in reused)
                    {
                        byte[] b = imports.ReadSave(account, f.Name);
                        stagedFiles.Add(new StagedSave(f.Name, b, f.Sha1Hex, f.Timestamp.ToUnixTimeSeconds()));
                    }
                    var pending = await Task.Run(() =>
                    {
                        imports.Stage(account, stagedFiles, "Steam Cloud download", DateTime.UtcNow);
                        return imports.FindPending(account) ?? throw new System.IO.InvalidDataException("云存档校验未通过");
                    }, cts.Token);
                    await Task.Run(() => imports.Apply(pending, DateTime.UtcNow), cts.Token);
                    _hall?.SetBusyOverlay(null);
                    RefreshHall("已自动备份手机原进度，并换上 Steam 云端存档");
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
        if (appId == 2868840 && mode == SteaMuxPickMode.SaveZip && TryAccountId() == null)
        {
            _hall?.OpenSteamLoginPromptSheet();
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
                RefreshHall($"已导入 Mod：{modName}");
            }
            catch (Exception error)
            {
                _hall?.SetBusyOverlay(null);
                RefreshHall("导入 Mod 失败：" + error.Message, isError: true);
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
            var result = await PickedModImport.InstallAsync(archivePath, ModInputs, _ => Task.FromResult(true));
            _hall?.SetBusyOverlay(null);
            if (result is { Status: ModImportStatus.Installed })
            {
                ModSelectionSettings.Read(LauncherFolder).Added(result.Ids).Write(LauncherFolder);
                _modsChanged.UnionWith(result.Ids);
                RefreshHall($"已导入 Mod：{string.Join(", ", result.Ids)}");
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
        try
        {
            _hall?.SetBusyOverlay("正在校验存档压缩包...");
            SteaMuxSaveZipInspection unified;
            if (appId == 2868840)
            {
                var ins = await Task.Run(() => SaveArchive.Inspect(archivePath));
                unified = new SteaMuxSaveZipInspection(appId, archivePath, ins.Files, ins.Profiles, ins.UncompressedBytes, ins.HasModded);
            }
            else
            {
                unified = await Task.Run(() => MultiGames.InspectSaveZip(appId, archivePath));
            }
            _hall?.SetBusyOverlay(null);
            _hall?.OpenSaveImportConfirmSheet(unified);
        }
        catch (Exception error)
        {
            _hall?.SetBusyOverlay(null);
            PickedModImport.Discard(archivePath);
            RefreshHall("存档包校验未通过：" + error.Message, isError: true);
        }
    }

    internal async Task HallConfirmSaveZipImportAsync(SteaMuxSaveZipInspection inspection)
    {
        string archivePath = inspection.ArchivePath;
        try
        {
            if (inspection.AppId != 2868840)
            {
                _hall?.CloseSheet();
                _hall?.SetBusyOverlay("正在备份手机当前进度并导入存档...");
                int count = await Task.Run(() => MultiGames.ImportSaveZip(inspection.AppId, archivePath));
                _hall?.SetBusyOverlay(null);
                RefreshHall($"已备份原进度并成功导入 {count} 个存档文件");
                return;
            }

            string? account = TryAccountId();
            if (account == null)
            {
                _hall?.OpenSteamLoginPromptSheet();
                return;
            }
            _hall?.CloseSheet();
            _hall?.SetBusyOverlay("正在备份手机当前进度并导入存档...");
            string userRoot = ProjectSettings.GlobalizePath("user://");
            var res = await Task.Run(() => SaveArchive.Import(userRoot, account, archivePath, DateTime.UtcNow));
            _hall?.SetBusyOverlay(null);
            RefreshHall($"已备份原进度并成功导入 {res.FilesImported} 个存档文件");
        }
        catch (Exception error)
        {
            _hall?.SetBusyOverlay(null);
            RefreshHall("导入存档失败：" + error.Message, isError: true);
        }
        finally
        {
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
                _hall?.SetBusyOverlay(null);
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

            _hall?.SetBusyOverlay("正在转换移动端贴图与构建游戏包（仅首次执行）...");
            var prepared = await GamePreparation.RunAsync((done, total) =>
            {
                int pct = total > 0 ? done * 100 / total : 0;
                Callable.From(() => _hall?.SetBusyOverlay($"正在转换移动端贴图 {pct}% ({done}/{total})...")).CallDeferred();
            });
            _hall?.SetBusyOverlay(null);

            if (prepared.Status == PreparationStatus.Prepared)
            {
                _noGameReason = null;
                _hall?.Hide();
                await FinishSetupAsync();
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
        if (appId != 2868840)
            return await Task.Run(() => MultiGames.ListBackups(appId));

        string? account = HallIsSignedIn ? TryAccountId() : null;
        if (account == null) return [];
        string userRoot = ProjectSettings.GlobalizePath("user://");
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

        string? account = HallIsSignedIn ? TryAccountId() : null;
        if (account == null)
        {
            _hall?.OpenSteamLoginPromptSheet();
            return;
        }
        try
        {
            string userRoot = ProjectSettings.GlobalizePath("user://");
            var entry = await Task.Run(() => new SaveBackupStore(userRoot).CreateManualBackup(account, DateTime.UtcNow));
            if (entry == null)
            {
                RefreshHall("当前暂无可备份的本地存档文件", isError: true);
                return;
            }
            var updated = await HallLoadBackupsAsync(2868840);
            _hall?.OpenBackupsSheet(2868840, updated);
            _hall?.ShowBannerToast($"已备份当前进度（{entry.Files} 个文件）", false);
        }
        catch (Exception error)
        {
            RefreshHall("创建备份失败：" + error.Message, isError: true);
        }
    }

    internal async Task HallRestoreBackupAsync(uint appId, SteaMuxBackupSlot slot)
    {
        if (appId != 2868840)
        {
            try
            {
                _hall?.CloseSheet();
                _hall?.SetBusyOverlay("正在先备份当前进度并恢复历史存档...");
                await Task.Run(() => MultiGames.RestoreBackup(appId, slot.Id));
                _hall?.SetBusyOverlay(null);
                RefreshHall($"已恢复 {slot.CreatedUtc.ToLocalTime():MM-dd HH:mm} 的存档（原进度已自动留存备份）");
            }
            catch (Exception error)
            {
                _hall?.SetBusyOverlay(null);
                RefreshHall("恢复备份失败：" + error.Message, isError: true);
            }
            return;
        }

        string? account = HallIsSignedIn ? TryAccountId() : null;
        if (account == null) return;
        try
        {
            _hall?.CloseSheet();
            _hall?.SetBusyOverlay("正在先备份当前进度并恢复历史存档...");
            string userRoot = ProjectSettings.GlobalizePath("user://");
            await Task.Run(() => new SaveBackupStore(userRoot).Restore(account, slot.Id, DateTime.UtcNow));
            _hall?.SetBusyOverlay(null);
            RefreshHall($"已恢复 {slot.CreatedUtc.ToLocalTime():MM-dd HH:mm} 的存档（原进度已自动留存备份）");
        }
        catch (Exception error)
        {
            _hall?.SetBusyOverlay(null);
            RefreshHall("恢复备份失败：" + error.Message, isError: true);
        }
    }

    internal async Task HallExportSavesAsync(uint appId)
    {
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

        string? account = HallIsSignedIn ? TryAccountId() : null;
        if (account == null)
        {
            _hall?.OpenSteamLoginPromptSheet();
            return;
        }
        try
        {
            _hall?.SetBusyOverlay("正在打包手机存档...");
            string userRoot = ProjectSettings.GlobalizePath("user://");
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

    /// <summary>Searches Steam Workshop for Screen 10 (supports both 2868840 Spire 2 and 1942280 Brotato).</summary>
    internal async Task HallSearchWorkshopAsync(uint appId, string query, bool subscribedOnly)
    {
        var game = SteaMuxCatalog.Find(appId);
        if (!game.SupportsWorkshop)
        {
            _hall?.SetWorkshopLoading($"《{game.TitleZh}》采用 Nexus Mods 社区生态，请切换到右侧「Nexus Mods」标签页获取模组。");
            return;
        }
        if (!HallIsSignedIn)
        {
            _hall?.OpenSteamLoginPromptSheet();
            return;
        }
        if (_hallOp != null) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        try
        {
            _hall?.SetWorkshopLoading($"正在从 Steam 拉取《{game.TitleZh}》创意工坊列表...");
            await _login.ConnectAndVerifyAppAsync(appId, cts.Token);
            var client = new WorkshopClient(_login.Connection, appId);
            IReadOnlyList<WorkshopItem> items = subscribedOnly
                ? await OffMainThread(client.GetSubscribedAsync, cts.Token)
                : await OffMainThread(() => client.SearchAsync(query.Trim()), cts.Token);
            HashSet<ulong> installedSet = appId == 2868840
                ? WorkshopItemsHere()
                : MultiGames.ReadMods(appId).WorkshopIds;
            _hall?.SetWorkshopResults(items, installedSet);
        }
        catch (UnauthorizedAccessException)
        {
            _hall?.SetWorkshopResults([], new HashSet<ulong>());
            _hall?.OpenNotOwnedSheet(appId);
        }
        catch (Exception error)
        {
            _hall?.SetWorkshopLoading("创意工坊加载失败：" + error.Message);
        }
        finally { _hallOp = null; }
    }

    internal async Task HallInstallWorkshopItemAsync(uint appId, ulong itemId)
    {
        if (!HallIsSignedIn)
        {
            _hall?.OpenSteamLoginPromptSheet();
            return;
        }
        if (_hallOp != null) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;

        if (appId != 2868840)
        {
            try
            {
                var addedTitles = await MultiGames.InstallWorkshopModAsync(
                    _login,
                    appId,
                    itemId,
                    msg => Callable.From(() => _hall?.SetBusyOverlay(msg)).CallDeferred(),
                    cts.Token);
                _hall?.SetBusyOverlay(null);
                var (_, _, _, wsSet) = MultiGames.ReadMods(appId);
                _hall?.MarkWorkshopInstalledIds(wsSet);
                RefreshHall(addedTitles.Count > 0 ? $"已安装创意工坊 Mod：{string.Join(", ", addedTitles)}" : "Mod 已是最新版本");
            }
            catch (UnauthorizedAccessException)
            {
                _hall?.SetBusyOverlay(null);
                _hall?.OpenNotOwnedSheet(appId);
            }
            catch (Exception error)
            {
                _hall?.SetBusyOverlay(null);
                RefreshHall("创意工坊下载失败：" + error.Message, isError: true);
            }
            finally { _hallOp = null; }
            return;
        }

        string staging = System.IO.Path.Combine(LauncherFolder, WorkshopFolderName);
        try
        {
            _hall?.SetBusyOverlay("正在解析 Mod 依赖与下载清单...");
            await _login.ConnectAndVerifyAsync(cts.Token);
            var client = new WorkshopClient(_login.Connection, SteamApp.Id);
            var chain = await OffMainThread(() => client.WithRequiredAsync(itemId), cts.Token);
            var app = await WorkshopAppAsync(cts.Token);
            var here = WorkshopItemsHere();
            var (branch, branchName) = GameBranch();
            var plan = WorkshopDownloadPlan.For(chain, here, branch, branchName, app);
            if (plan.Refusal != null)
            {
                _hall?.SetBusyOverlay(null);
                RefreshHall(plan.Refusal, isError: true);
                return;
            }

            ClearStaging(staging);
            var folders = new List<string>();
            for (int i = 0; i < plan.Downloads.Count; i++)
            {
                var dl = plan.Downloads[i];
                string folder = System.IO.Path.Combine(staging, dl.Item.Id.ToString(CultureInfo.InvariantCulture));
                _hall?.SetBusyOverlay($"正在下载 {dl.Item.Title} ({i + 1}/{plan.Downloads.Count})...");
                await WorkshopDownloader.DownloadAsync(_login.Connection, SteamApp.Id, app, dl.Manifest, folder, (done, total) =>
                {
                    int pct = (int)(done * 100 / Math.Max(total, 1));
                    Callable.From(() => _hall?.SetBusyOverlay($"正在下载 {dl.Item.Title} {pct}%...")).CallDeferred();
                }, cts.Token);
                folders.Add(folder);
            }

            var added = new List<string>();
            for (int i = 0; i < plan.Downloads.Count; i++)
            {
                var dl = plan.Downloads[i];
                _hall?.SetBusyOverlay($"正在安装 {dl.Item.Title}...");
                var src = new ModPackageSource(dl.Item.Title,
                    ModSelectionSettings.Read(LauncherFolder).Workshop.Where(p => p.Value.Item == dl.Item.Id).Select(p => p.Key).ToHashSet());
                var res = await PickedModImport.InstallFolderAsync(folders[i], ModInputs, _ => Task.FromResult(true), src);
                if (res is { Status: ModImportStatus.Installed })
                {
                    ModSelectionSettings.Read(LauncherFolder)
                        .Added(res.Ids, new ModWorkshopRecord(dl.Item.Id, dl.Item.TimeUpdated, dl.Manifest))
                        .Write(LauncherFolder);
                    _modsChanged.UnionWith(res.Ids);
                    added.AddRange(res.Ids);
                }
            }
            _hall?.SetBusyOverlay(null);
            _hall?.MarkWorkshopInstalledIds(WorkshopItemsHere());
            RefreshHall(added.Count > 0 ? $"已安装创意工坊 Mod：{string.Join(", ", added)}" : "Mod 已是最新版本");
        }
        catch (Exception error)
        {
            _hall?.SetBusyOverlay(null);
            RefreshHall("创意工坊下载失败：" + error.Message, isError: true);
        }
        finally
        {
            ClearStaging(staging);
            _hallOp = null;
        }
    }

    /// <summary>Checks game build + DLC manifests + Workshop mod updates for Screen 12 (One-Tap Update Bottom Sheet).</summary>
    internal async Task HallOpenOneTapUpdateSheetAsync(uint appId)
    {
        if (!HallIsAppInstalled(appId))
        {
            RefreshHall("当前游戏尚未下载，点按「开始游戏」即可直接安装", isError: false);
            return;
        }
        if (!HallIsSignedIn)
        {
            _hall?.OpenSteamLoginPromptSheet();
            return;
        }
        if (_hallOp != null) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        try
        {
            var entry = SteaMuxCatalog.Find(appId);
            _hall?.SetBusyOverlay($"正在检查《{entry.TitleZh}》本体与 Mod 更新...");

            if (appId != 2868840)
            {
                var multiPlan = await MultiGames.CheckUpdatesAsync(_login, entry, cts.Token);
                _hall?.SetBusyOverlay(null);
                _hall?.OpenUpdateSheet(multiPlan);
                return;
            }

            await _login.ConnectAndVerifyAsync(cts.Token);
            var builds = await _install.ReadBuildsAsync(cts.Token);
            try { SteamBuildsSeen.Write(LauncherFolder, builds); } catch { }

            var inst = Installed;
            bool gameHasUpdate = inst != null && VersionScreen.IsUpdateAvailable(inst, SteamBuildsSeen.Read(LauncherFolder));
            BranchBuild? targetBuild = inst != null ? builds.For(inst.Branch.Length > 0 ? inst.Branch : GameInstaller.NormalBranch) : builds.Normal;

            var wsInstalled = ModSelectionSettings.Read(LauncherFolder).Workshop.Values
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
            _hall?.OpenUpdateSheet(new SteaMuxUpdatePlan(
                AppId: 2868840,
                GameHasUpdate: gameHasUpdate,
                CurrentGameVersion: curVer,
                TargetGameVersion: nextVer,
                EstimatedGameBytes: gameHasUpdate ? (96L << 20) : 0,
                TargetGameBuild: targetBuild,
                PendingDlcChanges: 0,
                ModUpdates: modUpdates));
        }
        catch (UnauthorizedAccessException)
        {
            _hall?.SetBusyOverlay(null);
            _hall?.OpenNotOwnedSheet(appId);
        }
        catch (Exception error)
        {
            _hall?.SetBusyOverlay(null);
            RefreshHall("检查更新失败：" + error.Message, isError: true);
        }
        finally { _hallOp = null; }
    }

    internal async Task HallApplySelectedUpdatesAsync(SteaMuxUpdatePlan plan, bool updateGame, HashSet<ulong> selectedModIds)
    {
        _hall?.CloseSheet();
        if (plan.AppId == 2868840)
        {
            string? account = TryAccountId();
            if (account != null)
            {
                try
                {
                    string userRoot = ProjectSettings.GlobalizePath("user://");
                    await Task.Run(() => new SaveBackupStore(userRoot).CreateManualBackup(account, DateTime.UtcNow));
                }
                catch { }
            }
        }
        else
        {
            try { await Task.Run(() => MultiGames.CreateBackup(plan.AppId, manual: false)); } catch { }
        }

        var chosenMods = plan.ModUpdates.Where(m => selectedModIds.Contains(m.Item.Id)).ToList();
        foreach (var modDl in chosenMods)
        {
            await HallInstallWorkshopItemAsync(plan.AppId, modDl.Item.Id);
        }

        if (updateGame && plan.TargetGameBuild != null)
        {
            if (plan.AppId == 2868840)
                await HallRunDownloadSpire2Async(autoEnterAfter: false, forceBranch: plan.TargetGameBuild.Branch);
            else
                await HallRunDownloadMultiGameAsync(plan.AppId, forceBranch: plan.TargetGameBuild.Branch, showReadySheetAfter: false);
            return;
        }

        RefreshHall("所选更新已完成（已自动备份存档与 Mod 配置）");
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
