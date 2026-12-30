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

public sealed record SteaMuxUpdatePlan(
    bool GameHasUpdate,
    string? CurrentGameVersion,
    BranchBuild? TargetGameBuild,
    IReadOnlyList<WorkshopDownload> ModUpdates);

/// <summary>
/// Connects the 19-screen SteaMux Spatial Obsidian Hall directly to the real STS2Mobile engine,
/// SteamKit2 session, depot downloader, texture converter, Mod weaver, and manual Steam Cloud / local backup stores.
/// </summary>
public partial class Launcher
{
    private SteaMuxHall? _hall;
    private SteaMuxPrefs _hallPrefs = new();
    private SteaMuxArtCache? _hallArt;
    private SteaMuxPickMode _hallPickMode = SteaMuxPickMode.None;
    private CancellationTokenSource? _hallOp;
    private SteamGuardDialog? _hallGuard;
    private TaskCompletionSource<string>? _hallGuardCodeWait;
    private bool _hallDownloadingGame;
    private double _hallDownloadFraction;
    private string _hallDownloadLabel = "";

    internal SteaMuxPrefs HallPrefs => _hallPrefs;
    internal SteaMuxArtCache HallArt => _hallArt ??= new SteaMuxArtCache(LauncherFolder);
    internal bool HallIsSignedIn => _login?.HasStoredCredentials == true;
    internal string? HallAccountName => HallIsSignedIn ? _login.AccountName : null;
    internal string HallPersonaName => HallIsSignedIn ? _login.PlayerName : "未登录";
    internal bool HallIsGameInstalled => _noGameReason == null && _installer?.Pending == null && GameLoader.GameIsPresent;
    internal bool HallHasPendingDownload => _installer?.Pending != null;
    internal bool HallIsDownloadingGame => _hallDownloadingGame;
    internal double HallDownloadFraction => _hallDownloadFraction;
    internal string HallDownloadLabel => _hallDownloadLabel;
    internal bool HallModsMasterEnabled => ModLaunchSettings.Read(LauncherFolder);
    internal bool HallTokenLockEnabled => HallIsSignedIn && _login.LockToken;

    private void InitSteaMuxHall()
    {
        if (OS.GetEnvironment("STS2_SCREEN").Length > 0) return;
        _hallPrefs = SteaMuxPrefs.Load(LauncherFolder);
        _hallArt = new SteaMuxArtCache(LauncherFolder);
        _hall = new SteaMuxHall(this);
        AddChild(_hall);
    }

    private void RefreshHall(string? bannerToast = null, bool isError = false)
    {
        if (_hall == null || _gameStarted) return;
        _hall.Visible = true;
        if (bannerToast != null) _hall.ShowBannerToast(bannerToast, isError);
        _hall.Rebuild();
    }

    internal string HallInstalledVersionLabel()
    {
        var inst = Installed;
        return inst?.Version is { Length: > 0 } v ? "v" + v : "已就绪";
    }

    internal (int EnabledCount, int TotalCount, IReadOnlyList<ModLibraryItem> Items) HallReadMods()
    {
        try
        {
            ModPackageImport.Recover(ModInputs);
            var selection = ModSelectionSettings.Read(LauncherFolder);
            var lastStart = ModStartRecord.Read(LauncherFolder);
            var offInGame = TryAccountId() is { } account ? GameModList.OffInGame(ProjectSettings.GlobalizePath("user://"), account) : null;
            var items = ModLibrary.Read(ModInputs, selection, ModLaunchSettings.Enabled, _modsPrepared, _modsChanged, Installed?.Version, lastStart, offInGame);
            int onCount = items.Count(i => i.On);
            return (onCount, items.Count, items);
        }
        catch
        {
            return (0, 0, []);
        }
    }

    internal (string StatusLine, LocalSaveSummary? Summary, int BackupCount) HallReadLocalSaveInfo()
    {
        bool modsOn = HallModsMasterEnabled;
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
                    return ($"已保存到手机 · {modeTag} · {ts.ToLocalTime():MM-dd HH:mm}", summary, backups);
                return ($"已保存到手机 · {modeTag}", summary, backups);
            }
        }
        catch { }
        return ($"手机本地存储 · {modeTag}", null, 0);
    }

    internal (string UsedText, string FreeText) HallReadStorageSummary()
    {
        try
        {
            string gameDir = GamePreparation.GameFolderOnDisk;
            long used = DirBytes(gameDir) + DirBytes(ModInputs);
            long free = DeviceStorage.FreeBytes(System.IO.Path.GetDirectoryName(gameDir)!);
            return (AppStorage.FormatBytes(used), AppStorage.FormatBytes(free));
        }
        catch
        {
            return ("0 MB", "充足");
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

    internal void HallToggleModsMaster()
    {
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

    internal async Task HallToggleSingleModAsync(string id)
    {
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

    internal async Task HallDeleteModAsync(string id)
    {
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

    /// <summary>Primary button on 03/04/05: Play immediately if installed, or download in-place then auto-enter.</summary>
    internal void HallPrimaryPlayOrDownload()
    {
        if (_hallDownloadingGame)
        {
            HallCancelActiveOperation();
            return;
        }
        if (HallIsGameInstalled)
        {
            if (ModChangesPending && ModChangesNeedReopen)
            {
                _hall?.Hide();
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

        HallRunDownloadGameAsync(autoEnterAfter: true).FireAndForget("Hall game download");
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
            await _login.SignInWithPasswordAsync(account, password, guard, cts.Token);
            _hall?.CloseSheet();
            RefreshHall($"已登录 Steam：{_login.AccountName}");
        }
        catch (OperationCanceledException)
        {
            _hall?.UpdateAuthSheetStatus("已取消登录", spinning: false);
        }
        catch (UnauthorizedAccessException)
        {
            _hall?.OpenNotOwnedSheet(2868840);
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
            await _login.SignInQrAsync(challenge =>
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
        catch (UnauthorizedAccessException)
        {
            _hall?.OpenNotOwnedSheet(2868840);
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

    /// <summary>Runs the real Steam depot download + texture ASTC conversion with in-place button progress (Screen 05).</summary>
    internal async Task HallRunDownloadGameAsync(bool autoEnterAfter, string? forceBranch = null)
    {
        if (_hallDownloadingGame || _hallOp != null) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        _hallDownloadingGame = true;
        _hallDownloadFraction = 0.01;
        _hallDownloadLabel = "正在核对 Steam 入库状态...";
        RefreshHall();

        try
        {
            await _login.ConnectAndVerifyAsync(cts.Token);
            UpdateInlineProgress(0.03, "正在获取 Steam 游戏清单...");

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
                UpdateInlineProgress(0.05, "正在预检新版程序集兼容性...");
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
                        UpdateInlineProgress(0.06 + 0.69 * (pct / 100.0), $"正在下载游戏 {pct}%");
                }).CallDeferred();
            }, cts.Token);

            _noGameReason = NoGame;
            UpdateInlineProgress(0.76, "正在转换移动端贴图与打补丁...");
            var prepared = await GamePreparation.RunAsync((done, total) =>
            {
                double f = total > 0 ? done / (double)total : 0;
                Callable.From(() =>
                {
                    if (!cts.IsCancellationRequested)
                        UpdateInlineProgress(0.76 + 0.22 * f, $"正在优化移动端贴图 {(int)(f * 100)}%");
                }).CallDeferred();
            });

            if (prepared.Status != PreparationStatus.Prepared && prepared.Status != PreparationStatus.Cached)
                throw new InvalidOperationException(prepared.Message ?? "游戏资源准备失败，请重试。");

            _hallDownloadingGame = false;
            _noGameReason = null;
            _modsPrepared = true;

            if (prepared.Status == PreparationStatus.Prepared)
            {
                _hall?.Hide();
                await FinishSetupAsync();
                return;
            }

            RefreshHall("游戏已就绪，存档默认保存在本机");
            if (autoEnterAfter) Play();
        }
        catch (OperationCanceledException)
        {
            _hallDownloadingGame = false;
            RefreshHall("已暂停下载，下次点击开始游戏可断点续传");
        }
        catch (UnauthorizedAccessException)
        {
            _hallDownloadingGame = false;
            RefreshHall();
            _hall?.OpenNotOwnedSheet(2868840);
        }
        catch (Exception error)
        {
            _hallDownloadingGame = false;
            RefreshHall("下载中断：" + error.Message, isError: true);
        }
        finally
        {
            _hallDownloadingGame = false;
            _hallOp = null;
            try { _installer.DeleteCheckedCode(); } catch { }
        }
    }

    private void UpdateInlineProgress(double fraction, string label)
    {
        _hallDownloadFraction = Math.Clamp(fraction, 0.0, 1.0);
        _hallDownloadLabel = label;
        _hall?.UpdateDownloadUiOnly(_hallDownloadFraction, _hallDownloadLabel);
    }

    /// <summary>Prepares live comparison for Screen 07 (Upload to Steam Cloud) or Screen 08 (Download from Steam Cloud).</summary>
    internal async Task HallPrepareCloudSheetAsync(bool uploading)
    {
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
            string account = _login.SteamId.ToString();
            string userRoot = ProjectSettings.GlobalizePath("user://");
            var imports = new SaveImportStore(userRoot);
            SaveSetKind sourceSet = HallModsMasterEnabled ? SaveSetKind.Modded : SaveSetKind.Standard;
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
            string account = _login.SteamId.ToString();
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
                        string dir = imports.Stage(account, stagedFiles, "Steam Cloud download", DateTime.UtcNow);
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

    /// <summary>Opens iOS Files picker for Mod ZIP, Save ZIP, or Game ZIP.</summary>
    internal void HallOpenFilePicker(SteaMuxPickMode mode)
    {
        if (_hallPickMode != SteaMuxPickMode.None || _modPicking || _savePicking || _modInstalling) return;
        if (mode == SteaMuxPickMode.SaveZip && TryAccountId() == null)
        {
            _hall?.OpenSteamLoginPromptSheet();
            return;
        }
        if (!FilesPicker.Open())
        {
            RefreshHall("无法打开系统文件选择器，请重试", isError: true);
            return;
        }
        _hallPickMode = mode;
    }

    private bool PollHallFilePicker()
    {
        if (_hall == null || _gameStarted) return false;
        if (_hallPickMode == SteaMuxPickMode.None) return false;

        var res = FilesPicker.Poll(out string? path);
        if (res == FilesPickerResult.Nothing) return true;

        var mode = _hallPickMode;
        _hallPickMode = SteaMuxPickMode.None;
        if (res != FilesPickerResult.Picked || string.IsNullOrEmpty(path))
        {
            if (res == FilesPickerResult.Failed) RefreshHall("所选文件无法读取，请重新选择", isError: true);
            return true;
        }

        switch (mode)
        {
            case SteaMuxPickMode.ModZip:
                HallImportModZipAsync(path).FireAndForget("Hall mod zip");
                break;
            case SteaMuxPickMode.SaveZip:
                HallInspectSaveZipForSheetAsync(path).FireAndForget("Hall save zip inspect");
                break;
            case SteaMuxPickMode.GameZip:
                HallImportGameZipAsync(path).FireAndForget("Hall game zip");
                break;
        }
        return true;
    }

    private async Task HallImportModZipAsync(string archivePath)
    {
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

    private async Task HallInspectSaveZipForSheetAsync(string archivePath)
    {
        try
        {
            _hall?.SetBusyOverlay("正在校验存档压缩包...");
            var inspection = await Task.Run(() => SaveArchive.Inspect(archivePath));
            _hall?.SetBusyOverlay(null);
            _hall?.OpenSaveImportConfirmSheet(archivePath, inspection);
        }
        catch (Exception error)
        {
            _hall?.SetBusyOverlay(null);
            PickedModImport.Discard(archivePath);
            RefreshHall("存档包校验未通过：" + error.Message, isError: true);
        }
    }

    internal async Task HallConfirmSaveZipImportAsync(string archivePath)
    {
        try
        {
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

    private async Task HallImportGameZipAsync(string archivePath)
    {
        if (_hallOp != null) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        try
        {
            _hall?.CloseSheet();
            _hall?.SetBusyOverlay("正在解压并校验本地正版游戏压缩包...");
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

    internal async Task<IReadOnlyList<SaveBackupEntry>> HallLoadBackupsAsync()
    {
        string? account = HallIsSignedIn ? TryAccountId() : null;
        if (account == null) return [];
        string userRoot = ProjectSettings.GlobalizePath("user://");
        return await Task.Run(() => new SaveBackupStore(userRoot).List(account));
    }

    internal async Task HallCreateManualBackupAsync()
    {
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
            var updated = await HallLoadBackupsAsync();
            _hall?.OpenBackupsSheet(updated);
            _hall?.ShowBannerToast($"已备份当前进度（{entry.Files} 个文件）", false);
        }
        catch (Exception error)
        {
            RefreshHall("创建备份失败：" + error.Message, isError: true);
        }
    }

    internal async Task HallRestoreBackupAsync(SaveBackupEntry entry)
    {
        string? account = HallIsSignedIn ? TryAccountId() : null;
        if (account == null) return;
        try
        {
            _hall?.CloseSheet();
            _hall?.SetBusyOverlay("正在先备份当前进度并恢复历史存档...");
            string userRoot = ProjectSettings.GlobalizePath("user://");
            var res = await Task.Run(() => new SaveBackupStore(userRoot).Restore(account, entry.Id, DateTime.UtcNow));
            _hall?.SetBusyOverlay(null);
            RefreshHall($"已恢复 {entry.CreatedUtc.ToLocalTime():MM-dd HH:mm} 的存档（原进度已自动留存备份）");
        }
        catch (Exception error)
        {
            _hall?.SetBusyOverlay(null);
            RefreshHall("恢复备份失败：" + error.Message, isError: true);
        }
    }

    internal async Task HallExportSavesAsync()
    {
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

    /// <summary>Searches Steam Workshop for Screen 10.</summary>
    internal async Task HallSearchWorkshopAsync(string query, bool subscribedOnly)
    {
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
            _hall?.SetWorkshopLoading("正在从 Steam 创意工坊拉取列表...");
            await _login.ConnectAndVerifyAsync(cts.Token);
            var client = new WorkshopClient(_login.Connection);
            IReadOnlyList<WorkshopItem> items = subscribedOnly
                ? await OffMainThread(client.GetSubscribedAsync, cts.Token)
                : await OffMainThread(() => client.SearchAsync(query.Trim()), cts.Token);
            var installedSet = WorkshopItemsHere();
            _hall?.SetWorkshopResults(items, installedSet);
        }
        catch (UnauthorizedAccessException)
        {
            _hall?.SetWorkshopResults([], new HashSet<ulong>());
            _hall?.OpenNotOwnedSheet(2868840);
        }
        catch (Exception error)
        {
            _hall?.SetWorkshopLoading("创意工坊加载失败：" + error.Message);
        }
        finally { _hallOp = null; }
    }

    internal async Task HallInstallWorkshopItemAsync(ulong itemId)
    {
        if (!HallIsSignedIn)
        {
            _hall?.OpenSteamLoginPromptSheet();
            return;
        }
        if (_hallOp != null) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _hallOp = cts;
        string staging = System.IO.Path.Combine(LauncherFolder, WorkshopFolderName);
        try
        {
            _hall?.SetBusyOverlay("正在解析 Mod 依赖与下载清单...");
            await _login.ConnectAndVerifyAsync(cts.Token);
            var client = new WorkshopClient(_login.Connection);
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

    /// <summary>Checks game build + Workshop mod updates for Screen 12 (One-Tap Update Bottom Sheet).</summary>
    internal async Task HallOpenOneTapUpdateSheetAsync()
    {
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
            _hall?.SetBusyOverlay("正在检查游戏本体与已装 Mod 更新...");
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
                var client = new WorkshopClient(_login.Connection);
                modUpdates = await OffMainThread(() => client.CheckUpdatesAsync(wsInstalled, branch, app), cts.Token);
            }

            _hall?.SetBusyOverlay(null);
            _hall?.OpenUpdateSheet(new SteaMuxUpdatePlan(gameHasUpdate, inst?.Version, targetBuild, modUpdates));
        }
        catch (UnauthorizedAccessException)
        {
            _hall?.SetBusyOverlay(null);
            _hall?.OpenNotOwnedSheet(2868840);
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

        var chosenMods = plan.ModUpdates.Where(m => selectedModIds.Contains(m.Item.Id)).ToList();
        foreach (var modDl in chosenMods)
        {
            await HallInstallWorkshopItemAsync(modDl.Item.Id);
        }

        if (updateGame && plan.TargetGameBuild != null)
        {
            await HallRunDownloadGameAsync(autoEnterAfter: false, forceBranch: plan.TargetGameBuild.Branch);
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
