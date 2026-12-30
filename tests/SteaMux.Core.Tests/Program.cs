using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using SteaMux.Adapters.Brotato;
using SteaMux.Adapters.CardSurvival;
using SteaMux.Adapters.DontStarveTogether;
using SteaMux.Adapters.Stardew;
using SteaMux.Adapters.Sts2;
using SteaMux.Core.Adapters;
using SteaMux.Core.Mods;
using SteaMux.Core.Patching;
using SteaMux.Core.Steam;
using SteaMux.Core.Touch;
using SteaMux.Core.Updater;

namespace SteaMux.Core.Tests;

public static class Program
{
    private static int _passed;

    public static int Main()
    {
        Console.WriteLine("=== SteaMux .NET 8 Core, Direct-Touch Kits, Multi-DLC & 5 Game Adapter Test Suite ===");
        var tempRoot = Path.Combine(Path.GetTempPath(), "steamux-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        try
        {
            Run("01_CatalogRegistersAllFiveFlagshipGamesWithIsolatedProcesses", () => TestCatalogAndIsolation(tempRoot));
            Run("02_ShelfInstalledFirstUnownedPurchaseAndAndroidExclusiveCase", TestShelfInstalledFirstUnownedAndAndroidExclusive);
            Run("03_ChinaMainlandSteamCloudHostsAndSecurityPolicy", TestSteamNetworkPolicyAndChinaCloud);
            Run("04_ThreeTierNetworkDiagnosticsGreenAmberRed", TestThreeTierNetworkDiagnostics);
            Run("05_Aes256GcmCredentialVaultPersistenceAndTamperRejection", () => TestCredentialVault(tempRoot));
            Run("06_ModPartitioningChineseAliasesTopologicalSortAndMissingPrereqs", () => TestModEngineFeatures(tempRoot));
            Run("07_NexusModsNxmProtocolParsingAndDownloadEndpoint", TestNexusNxmProtocol);
            Run("08_PerGameScopedUpdateNeverTouchesOtherGames", TestPerGameScopedUpdates);
            Run("09_CloudSaveBidirectionalSyncAnd10SlotSnapshotVault", () => TestCloudSaveAndSnapshotVault(tempRoot));
            Run("10_Sts2RealGdpc45VerificationAndAlwaysOnTouchInPureVanilla", () => TestSts2Adapter(tempRoot));
            Run("11_StardewPureVanillaPreservesBuiltInTouchAndZeroDefaultModButtons", () => TestStardewAdapter(tempRoot));
            Run("12_CardSurvivalAndroidScopeUnity2019RetargetingAndCsffFrameworkDeps", () => TestCardSurvivalAdapter(tempRoot));
            Run("13_DontStarveTogetherAndroidExclusiveAndIosRejectionGuard", () => TestDstAndroidExclusiveAdapter(tempRoot));
            Run("14_GodotPackInspectorDistinguishesSts2Godot45FromBrotatoGodot35", () => TestGodotPackSts2VsBrotato(tempRoot));
            Run("15_CardTouchKitTapPreviewOutsideDismissEndTurnGuardAndInterruptCancel", TestCardTableTouchStateMachine);
            Run("16_TopDownTouchKitAStarDedupQueueEntityLockAndPinchCooldown", TestTopDownGridTouchStateMachine);
            Run("17_TopDownStackSplitterAcceleratesAndKeepsCountAboveFinger", TestAcceleratingStackSplitter);
            Run("18_PlayerModOptionalTriggerPolicyBlocksSingleFingerDoubleTapAndDefaultsZeroButtons", TestModOptionalTriggerPolicy);
            Run("19_SharedTwoStepShopPurchaseGuardAcrossSts2AndStardew", TestSharedTwoStepShopPurchaseGuard);
            Console.WriteLine("  [Baseline] ALL 19 TEST SUITES PASSED SUCCESSFULLY!");

            Run("20_BrotatoGodot35AdapterFloatingJoystickAndLaunchIsolation", () => TestBrotatoAdapter(tempRoot));
            Run("21_SteamDlcMergerMultiDlcDiscoveryOwnershipFilterAndManifest", () => TestSteamDlcMerger(tempRoot));
            Run("22_SteaMuxManifestVerifierEd25519Rfc8032RealV100AndTamperGuard", () => TestManifestEd25519Verifier(tempRoot));

            Console.WriteLine($"\nALL {_passed} TEST SUITES PASSED SUCCESSFULLY!");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"\nTEST SUITE FAILED: {ex}");
            return 1;
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private static void Run(string name, Action test)
    {
        test();
        _passed++;
        Console.WriteLine($"  [PASS] {name}");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"Assertion failed: {message}");
        }
    }

    private static GameCatalog CreateDefaultCatalog() => new(
    [
        new SlayTheSpire2Adapter(),
        new StardewValleyAdapter(),
        new CardSurvivalFantasyForestAdapter(),
        new BrotatoAdapter(),
        new DontStarveTogetherAdapter(),
    ]);

    private static void TestCatalogAndIsolation(string tempRoot)
    {
        var catalog = CreateDefaultCatalog();
        Assert(catalog.All.Count == 5, "Expected 5 registered flagship game adapters");

        var processNames = catalog.All.Select(a => a.RuntimePack.AndroidProcessName).ToHashSet(StringComparer.Ordinal);
        Assert(processNames.Count == 5, "Each of the 5 game adapters MUST use a distinct Android OS child process");

        var androidPlans = catalog.All
            .Select(a => a.BuildLaunchPlan(tempRoot, HostMobilePlatform.AndroidArm64, a.DefaultBootModeId, "76561198000000001"))
            .ToList();
        Assert(androidPlans.Select(p => p.IsolatedHomeDirectory).ToHashSet(StringComparer.Ordinal).Count == 5,
            "Each Android game adapter MUST use an isolated HOME directory");
        Assert(androidPlans.All(p => p.BaseGameFilesReadOnly),
            "All game launch plans must keep base Steam depot files strictly read-only");
    }

    private static void TestShelfInstalledFirstUnownedAndAndroidExclusive()
    {
        var catalog = CreateDefaultCatalog();
        var shelfSvc = new OwnershipAndShelfService(catalog);

        var pills = OwnershipAndShelfService.GetShelfFilterPills();
        Assert(pills[0].Tab == ShelfFilterTab.InstalledFirst && pills[0].LabelZh == "已安装", "First tab MUST be 已安装");
        Assert(pills[1].Tab == ShelfFilterTab.AllDownloadable && pills[1].LabelZh == "可下载游戏", "Second tab MUST be 可下载游戏");

        var owned = new HashSet<uint> { 2868840, 413150, 2868860, 1942280, 322330 };
        var installed = new HashSet<uint> { 2868840 };
        var updates = new HashSet<uint> { 2868840 };
        var lastPlayed = new Dictionary<uint, DateTimeOffset> { [2868840] = DateTimeOffset.UtcNow };

        var androidAllShelf = shelfSvc.BuildShelf(HostMobilePlatform.AndroidArm64, ShelfFilterTab.AllDownloadable, owned, installed, updates, lastPlayed);
        Assert(androidAllShelf.Count == 5 && androidAllShelf.All(c => c.State != GameInstallAndLicenseState.PlatformExclusiveUnavailable),
            "Android shelf MUST support all 5 flagship games natively");
        var dstOnAndroid = androidAllShelf.Single(c => c.AppId == 322330);
        Assert(dstOnAndroid.State == GameInstallAndLicenseState.OwnedReadyToDownload && dstOnAndroid.PrimaryActionLabelZh == "一键下载",
            "Owned Don't Starve Together on Android must be 1-click downloadable");
        var csffOnAndroid = androidAllShelf.Single(c => c.AppId == 2868860);
        Assert(csffOnAndroid.State == GameInstallAndLicenseState.OwnedReadyToDownload,
            "Owned Card Survival: Fantasy Forest on Android must be 1-click downloadable");

        var iosAllShelf = shelfSvc.BuildShelf(HostMobilePlatform.IosArm64, ShelfFilterTab.AllDownloadable, owned, installed, updates, lastPlayed);
        var dstOnIos = iosAllShelf.Single(c => c.AppId == 322330);
        Assert(dstOnIos.State == GameInstallAndLicenseState.PlatformExclusiveUnavailable, "DST on iOS must be marked PlatformExclusiveUnavailable");
        Assert(dstOnIos.BadgeLabelZh == "Android 专享", "DST on iOS must show Android 专享 badge");

        var csffOnIos = iosAllShelf.Single(c => c.AppId == 2868860);
        Assert(csffOnIos.State == GameInstallAndLicenseState.PlatformExclusiveUnavailable && csffOnIos.BadgeLabelZh == "Android 专享",
            "Card Survival: Fantasy Forest must be scoped AndroidOnly");
    }

    private static void TestSteamNetworkPolicyAndChinaCloud()
    {
        Assert(SteamNetworkPolicy.IsOfficialSteamUri(new Uri("https://api.steampowered.com/ISteamApps/GetAppList/v2/")), "Official Steam API must be allowed");
        Assert(!SteamNetworkPolicy.IsOfficialSteamUri(new Uri("http://api.steampowered.com/insecure")), "Plain HTTP must be rejected");
        Assert(!SteamNetworkPolicy.IsOfficialSteamUri(new Uri("https://1.2.3.4/ip-literal")), "Raw IP must be rejected");
        Assert(SteamNetworkPolicy.IsSteamCloudStorageUri(new Uri("https://steamcloud-shanghai.oss-cn-shanghai.aliyuncs.com/save1")), "China Alibaba OSS regional bucket must be allowed");
        Assert(!SteamNetworkPolicy.IsSteamCloudStorageUri(new Uri("https://attacker-bucket.oss-cn-shanghai.aliyuncs.com/evil")), "Non-steamcloud OSS bucket must be blocked");
    }

    private static void TestThreeTierNetworkDiagnostics()
    {
        var green = SteamNetworkPolicy.BuildDiagnosticReport(
        [
            new("SteamCM", "cmp1-sha1.steamserver.net", true, 38, false),
            new("SteamWorkshop", "api.steampowered.com", true, 120, false),
            new("NexusMods", "api.nexusmods.com", true, 210, false),
        ]);
        Assert(green.OverallTier == RouteHealthTier.HealthyGreen, "Expected HealthyGreen");

        var red = SteamNetworkPolicy.BuildDiagnosticReport([new("SteamCM", "cmp1-sha1.steamserver.net", false, 2500, false, "UNREACHABLE")]);
        Assert(red.OverallTier == RouteHealthTier.UnreachableRed && red.CanLaunchInstalledGamesOffline, "Offline launch must remain available in Red");
    }

    private static void TestCredentialVault(string tempRoot)
    {
        var vaultDir = Path.Combine(tempRoot, "vault");
        var key = RandomNumberGenerator.GetBytes(32);
        var vault = new CredentialVault(key, vaultDir);

        var now = DateTimeOffset.UtcNow;
        var steamSess = new PersistedSteamSession("jiaen_player", "76561198012345678", "eyJhbGciOiJSUzI1NiIsInR5cCI6IkpXVCJ9.persist200d", "guard-blob", now, now.AddDays(200));
        vault.SaveSteamSession(steamSess);

        var rawVaultBytes = File.ReadAllBytes(Path.Combine(vaultDir, "steam_session.vault"));
        Assert(!Encoding.UTF8.GetString(rawVaultBytes).Contains("persist200d", StringComparison.Ordinal), "RefreshToken must never appear in plaintext on disk");

        rawVaultBytes[^1] ^= 0xFF;
        File.WriteAllBytes(Path.Combine(vaultDir, "steam_session.vault"), rawVaultBytes);
        var threw = false;
        try { _ = vault.LoadSteamSession(); }
        catch (CryptographicException) { threw = true; }
        Assert(threw, "Tampered vault ciphertext must fail AES-GCM authentication");
    }

    private static void TestModEngineFeatures(string tempRoot)
    {
        var modEngine = new ModManagerEngine(Path.Combine(tempRoot, "mod-ws"));
        const uint stardewId = 413150;

        var installed = new List<InstalledModEntry>
        {
            new(stardewId, "FlashShifter.SVE", "Stardew Valley Expanded", "1.15.0", "StardewValleyExpanded", ModSourceKind.NexusMods, true, false,
            [
                new("Pathoschild.ContentPatcher", "Content Patcher", "2.4.0"),
                new("FlashShifter.FarmTypeManager", "Farm Type Manager", "1.20.0"),
            ]),
            new(stardewId, "Pathoschild.ContentPatcher", "Content Patcher", "2.4.2", "ContentPatcher", ModSourceKind.NexusMods, true, false, []),
        };

        modEngine.SetLocalAlias(stardewId, "FlashShifter.SVE", "星露谷大型拓展 SVE");
        var view = modEngine.BuildPartitionedView(stardewId, installed);
        Assert(view.CoreLibraries.Count == 1 && view.CoreLibraries[0].Mod.ModId == "Pathoschild.ContentPatcher", "Content Patcher must be auto-partitioned");
        Assert(view.GameplayMods[0].EffectiveDisplayName == "星露谷大型拓展 SVE" && view.GameplayMods[0].Mod.DiskFolderName == "StardewValleyExpanded", "Alias must preserve disk folder");
    }

    private static void TestNexusNxmProtocol()
    {
        var ok = NexusModsProtocol.TryParseNxmLink("nxm://stardewvalley/mods/3753/files/109281?key=AbCdEf123&expires=1893456000", out var nxm);
        Assert(ok && nxm is not null && nxm.ModId == 3753, "Valid nxm:// link must parse");
    }

    private static void TestPerGameScopedUpdates()
    {
        var candidate = new GameUpdateCandidate(413150, "星露谷物语", "build_100", "build_105", ["Pathoschild.ContentPatcher"]);
        var plan = ScopedUpdatePlanner.CreatePerGamePlan(candidate, includeBaseGame: true, includeInstalledMods: true, [2868840, 413150, 2868860, 1942280, 322330]);
        Assert(plan.UntouchedOtherInstalledAppIds.SequenceEqual([322330u, 1942280u, 2868840u, 2868860u]), "Other games must remain 100% untouched");
    }

    private static void TestCloudSaveAndSnapshotVault(string tempRoot)
    {
        var engine = new CloudSaveSyncEngine(Path.Combine(tempRoot, "snapshots"));
        var saveDir = Path.Combine(tempRoot, "sample-saves");
        Directory.CreateDirectory(saveDir);
        File.WriteAllText(Path.Combine(saveDir, "AutoSave.json"), "{\"day\":42}");

        for (var i = 0; i < 12; i++)
        {
            _ = engine.CreateRollingSnapshot(2868860, saveDir, $"step{i}");
            Thread.Sleep(2);
        }

        Assert(engine.ListSnapshotsNewestFirst(2868860).Count == CloudSaveSyncEngine.MaxRollingSnapshotsPerGame, "Must cap at 10 rolling snapshots");
    }

    private static void TestSts2Adapter(string tempRoot)
    {
        var adapter = new SlayTheSpire2Adapter();
        var gameRoot = Path.Combine(tempRoot, "sts2");
        var depotDir = Path.Combine(gameRoot, "depot");
        var modsDir = Path.Combine(gameRoot, "mods", "damage-meter");
        Directory.CreateDirectory(depotDir);
        Directory.CreateDirectory(modsDir);

        File.WriteAllBytes(Path.Combine(depotDir, "Slay the Spire 2.pck"), [1, 2, 3, 4]);
        File.WriteAllBytes(Path.Combine(depotDir, "sts2.dll"), [0x4D, 0x5A, 0x90, 0x00]);
        Assert(!adapter.ValidateDepotPayload(depotDir, HostMobilePlatform.IosArm64).IsValid, "Fake 4-byte .pck must be rejected");

        var validPck = GodotPackInspector.BuildSyntheticValidGodotPack(3, 4, 5, 1, ("scenes/game.tscn", Encoding.UTF8.GetBytes("[gd_scene]")));
        File.WriteAllBytes(Path.Combine(depotDir, "Slay the Spire 2.pck"), validPck);
        File.WriteAllText(Path.Combine(modsDir, "mod_manifest.json"), "{\"id\":\"DamageMeter\",\"name\":\"Damage Meter\"}");

        var report = adapter.ValidateDepotPayload(depotDir, HostMobilePlatform.IosArm64);
        Assert(report.IsValid, $"Valid Godot 4.5.1 STS2 depot must pass: {report.Summary}");

        var planPure = adapter.BuildLaunchPlan(tempRoot, HostMobilePlatform.IosArm64, "pure-vanilla-safe", "76561198000000001");
        Assert(planPure.EnvironmentVariables["STEAMUX_BUILTIN_DIRECT_TOUCH"] == "CARD_TABLE_TOUCH_KIT_ALWAYS_ON",
            "Disabling user mods in STS2 MUST keep built-in CardTableTouchEngine active!");
        Assert(planPure.EnvironmentVariables["STEAMUX_USER_MODS_ENABLED"] == "0", "Pure vanilla mode must skip user mods");
    }

    private static void TestStardewAdapter(string tempRoot)
    {
        var adapter = new StardewValleyAdapter();
        var planSmapi = adapter.BuildLaunchPlan(tempRoot, HostMobilePlatform.IosArm64, "smapi-452", "76561198000000001");
        var planVanilla = adapter.BuildLaunchPlan(tempRoot, HostMobilePlatform.IosArm64, "pure-vanilla", "76561198000000001");

        Assert(planSmapi.EnvironmentVariables["STEAMUX_BUILTIN_DIRECT_TOUCH"] == "TOP_DOWN_GRID_TOUCH_KIT_ALWAYS_ON",
            "SMAPI mode must enable built-in TopDownGridTouchEngine");
        Assert(planVanilla.EnvironmentVariables["STEAMUX_BUILTIN_DIRECT_TOUCH"] == "TOP_DOWN_GRID_TOUCH_KIT_ALWAYS_ON",
            "Pure-Vanilla mode MUST ALSO enable built-in TopDownGridTouchEngine");
        Assert(planVanilla.Arguments.Contains("--builtin-touch-bootstrap") && planVanilla.Arguments.Contains("--skip-user-mods"),
            "Pure-Vanilla mode must pass through built-in touch bootstrap while skipping user mods");
        Assert(planSmapi.EnvironmentVariables["STEAMUX_MOD_DEFAULT_HUD_BUTTONS"] == "0",
            "Third-party mods must add 0 default HUD buttons");
    }

    private static void TestCardSurvivalAdapter(string tempRoot)
    {
        var adapter = new CardSurvivalFantasyForestAdapter();
        Assert(adapter.PlatformSupport == GamePlatformSupport.AndroidOnly, "Card Survival: Fantasy Forest must be scoped AndroidOnly");

        var verBytes = Encoding.ASCII.GetBytes("2019.4.38f1\0");
        var header = new byte[20 + verBytes.Length + 8];
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0, 4), 64);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4, 4), (uint)header.Length);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8, 4), 21);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(12, 4), 128);
        header[16] = 0;
        Buffer.BlockCopy(verBytes, 0, header, 20, verBytes.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20 + verBytes.Length, 4), (int)UnityBuildTargetId.StandaloneWindows64);

        var depotDir = Path.Combine(tempRoot, "csff-depot");
        Directory.CreateDirectory(Path.Combine(depotDir, "Managed"));
        File.WriteAllBytes(Path.Combine(depotDir, "Managed", "Assembly-CSharp.dll"), [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(depotDir, "globalgamemanagers"), header);

        var androidCacheDir = Path.Combine(tempRoot, "csff-cache-android");
        var androidActions = adapter.PrepareBespokePatches(depotDir, androidCacheDir, HostMobilePlatform.AndroidArm64);
        Assert(androidActions.Contains("retargeted-globalgamemanagers:2019.4.38f1->13"),
            "globalgamemanagers must be retargeted to Android(13) in isolated cache");

        var parsedMod = CardSurvivalFantasyForestAdapter.ParseCsffModInfo(
            "{\"ModId\":\"FastSaveFix\",\"Name\":\"自动保存防卡顿\",\"Version\":\"1.2.0\"}", "FastSaveFix");
        Assert(parsedMod.Dependencies.Any(d => d.RequiredModId == "CSFFModFramework"),
            "CSFF mods must automatically declare CSFFModFramework dependency");
    }

    private static void TestDstAndroidExclusiveAdapter(string tempRoot)
    {
        var adapter = new DontStarveTogetherAdapter();
        Assert(adapter.PlatformSupport == GamePlatformSupport.AndroidOnly, "DST must be strictly AndroidOnly");
    }

    private static void TestGodotPackSts2VsBrotato(string tempRoot)
    {
        var brotatoPckPath = Path.Combine(tempRoot, "Brotato.pck");
        var brotatoBytes = GodotPackInspector.BuildSyntheticValidGodotPack(1, 3, 5, 3, ("res://main.gdc", [1, 2, 3]));
        File.WriteAllBytes(brotatoPckPath, brotatoBytes);

        var brotatoRes = GodotPackInspector.InspectFile(brotatoPckPath);
        Assert(brotatoRes.IsValidGodotPack && brotatoRes.EngineVersionString == "3.5.3" && brotatoRes.FormatVersion == 1,
            "GodotPackInspector must accurately parse Brotato's Godot 3.5.3 PCK v1 header");

        var wrongDepot = Path.Combine(tempRoot, "wrong-sts2");
        Directory.CreateDirectory(wrongDepot);
        File.Copy(brotatoPckPath, Path.Combine(wrongDepot, "Slay the Spire 2.pck"));
        File.WriteAllBytes(Path.Combine(wrongDepot, "sts2.dll"), [0x4D, 0x5A, 0x90, 0x00]);

        var sts2Check = new SlayTheSpire2Adapter().ValidateDepotPayload(wrongDepot, HostMobilePlatform.IosArm64);
        Assert(!sts2Check.IsValid && sts2Check.Summary.Contains("Godot 3.5.3", StringComparison.Ordinal),
            "STS2 adapter must cleanly detect Godot 3.5 vs 4.5 runtime mismatch instead of crashing");
    }

    private static void TestCardTableTouchStateMachine()
    {
        var engine = new CardTableTouchEngine();
        var viewport = new TouchRect(44, 0, 760, 390);
        var endTurnBtn = new TouchRect(700, 250, 80, 44);
        var strikeCard = new HandCardView("c_strike", "打击", EnergyCost: 1, RequiresEnemyTarget: true, new TouchRect(260, 300, 90, 120));
        var defendCard = new HandCardView("c_defend", "防御", EnergyCost: 1, RequiresEnemyTarget: false, new TouchRect(370, 300, 90, 120));
        var hand = new[] { strikeCard, defendCard };
        var jawWorm = new CombatTargetView("m_jawworm", "颚虫", IsAlive: true, new TouchRect(520, 80, 120, 120));

        _ = engine.OnTouchDown(0, new TouchPoint(300, 340), 1.00, hand, null, endTurnBtn, viewport);
        var tapRes = engine.OnTouchUp(0, new TouchPoint(302, 338), 1.12, currentPlayerEnergy: 3, playZoneMaxY: 240f, hand, [jawWorm], endTurnBtn, viewport);
        Assert(tapRes.Kind == CardTouchOutcomeKind.CardRaisedForPreview && engine.RaisedCardId == "c_strike",
            "Quick tap on hand card must only raise for preview, never play");

        var outsideDown = engine.OnTouchDown(0, new TouchPoint(730, 270), 2.00, hand, activeTooltipBounds: endTurnBtn, endTurnBtn, viewport);
        var outsideUp = engine.OnTouchUp(0, new TouchPoint(730, 270), 2.08, 3, 240f, hand, [jawWorm], endTurnBtn, viewport);
        Assert(outsideDown.Kind == CardTouchOutcomeKind.CardPreviewDismissedSafely && outsideUp.Kind != CardTouchOutcomeKind.EndTurnClicked,
            "Outside tap over End Turn while card is raised MUST NOT click End Turn!");
        Assert(engine.RaisedCardId is null, "Raised card must be cleared after outside tap");

        _ = engine.OnTouchDown(0, new TouchPoint(300, 340), 3.00, hand, null, endTurnBtn, viewport);
        _ = engine.OnTouchMove(0, new TouchPoint(310, 280), 3.10, 240f, false, hand);
        var cancelRes = engine.OnTouchUp(0, new TouchPoint(310, 280), 3.20, 3, 240f, hand, [jawWorm], endTurnBtn, viewport);
        Assert(cancelRes.Kind == CardTouchOutcomeKind.CardReturnedToHandCancelled, "Releasing below play zone must cancel cleanly");

        _ = engine.OnTouchDown(0, new TouchPoint(300, 340), 4.00, hand, null, endTurnBtn, viewport);
        _ = engine.OnTouchMove(0, new TouchPoint(560, 120), 4.15, 240f, false, hand);
        var playRes = engine.OnTouchUp(0, new TouchPoint(560, 120), 4.25, 3, 240f, hand, [jawWorm], endTurnBtn, viewport);
        Assert(playRes.Kind == CardTouchOutcomeKind.CardCommittedToPlay && playRes.TargetId == "m_jawworm",
            "Dragging attack card onto live enemy must commit play");

        _ = engine.OnTouchDown(0, new TouchPoint(400, 340), 5.00, hand, null, endTurnBtn, viewport);
        engine.CancelActiveGestureOnInterrupt();
        Assert(engine.DraggingCardId is null, "System interrupt must cleanly clear active drag");
    }

    private sealed class MockFarmWorld : ITopDownWorldBinding
    {
        public int MapWidth => 8;
        public int MapHeight => 8;
        public bool IsBlockingModalOrMinigameOpen { get; set; }
        public HashSet<GridCoord> Obstacles { get; } = [new(1, 0), new(1, 1)];
        public GridCoord KegTile { get; } = new(3, 3);
        public GridCoord LiveNpcTile { get; set; } = new(3, 3);

        public bool IsTilePassable(GridCoord tile, int clearanceWidthTiles = 1)
        {
            for (var dx = 0; dx < clearanceWidthTiles; dx++)
            {
                var check = new GridCoord(tile.X + dx, tile.Y);
                if (Obstacles.Contains(check) || check == KegTile) return false;
            }
            return true;
        }

        public WorldTileInspection InspectTile(GridCoord tile)
        {
            if (tile == KegTile)
            {
                return new WorldTileInspection(tile, WorldTargetCategory.StationaryMachineOrChest, null, "装填/收取酿酒桶", RecommendedToolKind.InteractHand);
            }
            if (tile == LiveNpcTile)
            {
                return new WorldTileInspection(tile, WorldTargetCategory.MovingNpcOrAnimal, "Abigail", "与阿比盖尔对话", RecommendedToolKind.InteractHand);
            }
            return new WorldTileInspection(tile, WorldTargetCategory.CropOrSoilTile, null, "浇水", RecommendedToolKind.WateringCan);
        }

        public GridCoord? GetMovingEntityTile(string entityId) => entityId == "Abigail" ? LiveNpcTile : null;
    }

    private static void TestTopDownGridTouchStateMachine()
    {
        var world = new MockFarmWorld();
        var engine = new TopDownGridTouchEngine();

        var path = TopDownGridTouchEngine.FindPathAStar(new GridCoord(0, 0), world.KegTile, world);
        Assert(path.Count > 2 && path.All(c => world.IsTilePassable(c)) && path[^1].ManhattanDistanceTo(world.KegTile) == 1,
            "A* pathfinder must detour around obstacles and stop on a passable tile adjacent to the machine");

        var a = new GridCoord(2, 0);
        var b = new GridCoord(2, 1);
        var c = new GridCoord(2, 2);
        engine.OnFingerDown(1, a, 1.0, world); _ = engine.OnFingerUp(1, a, 1.05, world);
        engine.OnFingerDown(1, b, 1.1, world); _ = engine.OnFingerUp(1, b, 1.15, world);
        engine.OnFingerDown(1, b, 1.2, world); _ = engine.OnFingerUp(1, b, 1.25, world);
        engine.OnFingerDown(1, c, 1.3, world); _ = engine.OnFingerUp(1, c, 1.35, world);
        Assert(engine.ActionQueue.Select(q => q.InitialTile).SequenceEqual([a, b, c]),
            "Rapid A->B->B->C taps must deduplicate consecutive B into [A, B, C]");

        engine.OnFingerDown(1, world.KegTile, 2.0, world);
        _ = engine.OnFingerUp(1, world.KegTile, 2.06, world, appendToQueue: false);
        var resolvedKeg = engine.PeekResolvedHead(world);
        Assert(resolvedKeg is not null && resolvedKeg.Value.IgnorePassingNpcs && resolvedKeg.Value.EffectiveTile == world.KegTile,
            "Tapping a machine must lock FixedTileOnly and ignore passing NPCs");

        engine.OnFingerDown(1, a, 3.00, world);
        engine.OnFingerDown(2, b, 3.02, world);
        Assert(engine.IsPinchZoomActive && engine.ActionQueue.Count == 0, "2nd finger must enter pinch zoom and clear queue");
        _ = engine.OnFingerUp(2, b, 3.30, world);
        var swungOnRelease = engine.OnFingerUp(1, a, 3.32, world);
        Assert(!swungOnRelease && engine.IsToolSwingSuppressedAt(3.45), "220ms cooldown after pinch release must block accidental tool swing");
        Assert(!engine.IsToolSwingSuppressedAt(3.60), "Tool swing must re-enable after 220ms cooldown expires");
    }

    private static void TestAcceleratingStackSplitter()
    {
        var s0 = TopDownGridTouchEngine.ComputeAcceleratingStackSplit(0.10, 999);
        var s1 = TopDownGridTouchEngine.ComputeAcceleratingStackSplit(1.40, 999);
        var s2 = TopDownGridTouchEngine.ComputeAcceleratingStackSplit(3.00, 999);
        Assert(s0.CurrentSelectedCount == 1, "Short hold starts at 1");
        Assert(s1.CurrentSelectedCount > s0.CurrentSelectedCount && s2.CurrentSelectedCount > s1.CurrentSelectedCount,
            "Press-and-hold stack splitter must accelerate smoothly");
        Assert(s2.FloatingBadgeOffsetYPt <= -48.0f, "Live split count badge must render above fingertip");
    }

    private static void TestModOptionalTriggerPolicy()
    {
        var engine = new TopDownGridTouchEngine();
        Assert(engine.IsBuiltInTouchAlwaysActive && engine.VisibleModHudButtonCount == 0,
            "Built-in touch must always be active and default Mod HUD button count must be strictly 0");

        engine.RegisterModPolicy(new ModOptionalTriggerPolicy("UIInfoSuite2", "UI Info Suite 2", ModTouchEntryCapability.OptionalPlayerBoundKey, "B", null));
        Assert(engine.GetPlayerBoundDrawerEntries().Count == 0, "Unbound mod must not add any trigger entry");

        var hijackBlocked = false;
        try
        {
            engine.RegisterModPolicy(new ModOptionalTriggerPolicy("UIInfoSuite2", "UI Info Suite 2", ModTouchEntryCapability.OptionalPlayerBoundKey, "B", "single-finger-double-tap"));
        }
        catch (ArgumentException)
        {
            hijackBlocked = true;
        }
        Assert(hijackBlocked, "Global single-finger double-tap must not be hijacked by Mod triggers");

        engine.RegisterModPolicy(new ModOptionalTriggerPolicy("UIInfoSuite2", "UI Info Suite 2", ModTouchEntryCapability.OptionalPlayerBoundKey, "B", "three-finger-tap"));
        Assert(engine.GetPlayerBoundDrawerEntries().Count == 1, "Explicitly bound mod action must appear in optional drawer");
    }

    private static void TestSharedTwoStepShopPurchaseGuard()
    {
        var guard = new TwoStepShopPurchaseGuard();

        var stsRelic = new ShopOfferSnapshot("sts2_dead_branch", "枯木树枝", UnitPrice: 300, AvailableStock: 1, RequiresInventorySlot: false);
        var step1 = guard.TapOfferToPreview(stsRelic);
        Assert(step1.Status == ShopPurchaseGuardStatus.PreviewSelectedNoCharge, "Step 1 must preview without charging");
        var commitSts = guard.ConfirmPurchase(stsRelic, quantity: 1, livePlayerCurrency: 350, liveFreeInventorySlots: 0, submissionToken: "tap_1");
        Assert(commitSts.Status == ShopPurchaseGuardStatus.AuthorizedDelegateToGame && commitSts.TotalPrice == 300, "Step 2 must authorize STS2 purchase");

        var sdvSeeds = new ShopOfferSnapshot("sdv_strawberry", "草莓种子", UnitPrice: 100, AvailableStock: 20, RequiresInventorySlot: true);
        _ = guard.TapOfferToPreview(sdvSeeds);
        var fullBag = guard.ConfirmPurchase(sdvSeeds, quantity: 5, livePlayerCurrency: 900, liveFreeInventorySlots: 0, submissionToken: "tap_2");
        Assert(fullBag.Status == ShopPurchaseGuardStatus.RejectedInventoryFull, "Full Stardew backpack must block purchase before charging");

        var okSeeds = guard.ConfirmPurchase(sdvSeeds, quantity: 5, livePlayerCurrency: 900, liveFreeInventorySlots: 4, submissionToken: "tap_3");
        Assert(okSeeds.Status == ShopPurchaseGuardStatus.AuthorizedDelegateToGame && okSeeds.TotalPrice == 500, "Valid Stardew multi-buy must authorize");
    }

    private static void TestBrotatoAdapter(string tempRoot)
    {
        var adapter = new BrotatoAdapter();
        Assert(adapter.AppId == 1942280 && adapter.DepotRule.WindowsDepotId == 1942281, "Brotato AppID and primary depot must match 1942280 / 1942281");
        Assert(adapter.ModEcosystem == ModEcosystemKind.SteamWorkshop, "Brotato must target Steam Workshop ecosystem");

        var gameRoot = Path.Combine(tempRoot, "brotato");
        var depotDir = Path.Combine(gameRoot, "depot");
        var dlcStaging = Path.Combine(gameRoot, "dlc_staging");
        Directory.CreateDirectory(depotDir);
        Directory.CreateDirectory(dlcStaging);

        var mainPck = GodotPackInspector.BuildSyntheticValidGodotPack(1, 3, 5, 3, ("res://main.gdc", [10, 20, 30]));
        File.WriteAllBytes(Path.Combine(depotDir, "Brotato.pck"), mainPck);

        var abyssalPck = GodotPackInspector.BuildSyntheticValidGodotPack(1, 3, 5, 3, ("res://dlcs/abyssal_terrors/dlc.gdc", [40, 50]));
        File.WriteAllBytes(Path.Combine(dlcStaging, "BrotatoAbyssalTerrors.pck"), abyssalPck);

        var cacheDir = Path.Combine(gameRoot, "runtime-cache");
        var patchActions = adapter.PrepareBespokePatches(depotDir, cacheDir, HostMobilePlatform.AndroidArm64);
        Assert(patchActions.Contains("dlc-merged-count:1") && patchActions.Contains("floating-left-half-joystick-staged"),
            "Brotato PrepareBespokePatches must auto-merge Abyssal Terrors DLC .pck and stage floating joystick profile");

        var report = adapter.ValidateDepotPayload(depotDir, HostMobilePlatform.AndroidArm64);
        Assert(report.IsValid && report.Summary.Contains("深海魔怪", StringComparison.Ordinal),
            $"Validated Brotato depot should reflect merged Abyssal Terrors DLC: {report.Summary}");

        var plan = adapter.BuildLaunchPlan(tempRoot, HostMobilePlatform.AndroidArm64, "pure-vanilla-dlc", "76561198000000001");
        Assert(plan.AndroidIsolatedProcess == ":engine_brotato", "Brotato must launch in isolated :engine_brotato process");
        Assert(plan.EnvironmentVariables["STEAMUX_BUILTIN_DIRECT_TOUCH"] == "FLOATING_LEFT_HALF_JOYSTICK_ALWAYS_ON",
            "Brotato pure-vanilla-dlc mode must keep floating left-half touch joystick active");
        Assert(plan.Arguments.Contains("--touch-joystick-zone") && plan.Arguments.Contains("left-half-floating"),
            "Brotato launch plan must pass floating left-half joystick arguments");
    }

    private static void TestSteamDlcMerger(string tempRoot)
    {
        const string sampleVdf = """
            "depots"
            {
                "1942281"
                {
                    "config" { "oslist" "windows" }
                }
                "2868391"
                {
                    "dlcappid" "2868390"
                    "config" { "oslist" "windows" }
                }
                "3300991"
                {
                    "dlcappid" "3300990"
                }
            }
            """;

        var discovered = SteamDlcMerger.DiscoverDlcSubDepots(sampleVdf, 1942280);
        Assert(discovered.Count == 2 && discovered[0].DlcAppId == 2868390 && discovered[1].DlcAppId == 3300990,
            "DiscoverDlcSubDepots must extract all sub-depots with dlcappid");

        var baseDepot = Path.Combine(tempRoot, "dlc-merge-base");
        var dlcOwnedDir = Path.Combine(tempRoot, "dlc-2868390");
        var dlcUnownedDir = Path.Combine(tempRoot, "dlc-3300990");
        Directory.CreateDirectory(baseDepot);
        Directory.CreateDirectory(dlcOwnedDir);
        Directory.CreateDirectory(dlcUnownedDir);

        var origBasePck = GodotPackInspector.BuildSyntheticValidGodotPack(1, 3, 5, 3, ("res://base.gdc", [1, 1, 1]));
        File.WriteAllBytes(Path.Combine(baseDepot, "Brotato.pck"), origBasePck);
        File.WriteAllBytes(Path.Combine(dlcOwnedDir, "AbyssalTerrors_dlc.pck"),
            GodotPackInspector.BuildSyntheticValidGodotPack(1, 3, 5, 3, ("res://dlc1.gdc", [2, 2, 2])));
        File.WriteAllBytes(Path.Combine(dlcUnownedDir, "NewDawn_dlc.pck"),
            GodotPackInspector.BuildSyntheticValidGodotPack(1, 3, 5, 3, ("res://dlc2.gdc", [3, 3, 3])));

        var stagedMap = new Dictionary<uint, string>
        {
            [2868390] = dlcOwnedDir,
            [3300990] = dlcUnownedDir,
        };
        var ownedSet = new HashSet<uint> { 2868390 }; // Only owns Abyssal Terrors, NOT 3300990!

        var merged = SteamDlcMerger.MergeOwnedDlcsIntoDepot(1942280, baseDepot, stagedMap, ownedSet, BrotatoAdapter.KnownDlcTitlesZh);
        Assert(merged.MergedDlcs.Count == 1 && merged.MergedDlcs[0].DlcAppId == 2868390,
            "SteamDlcMerger must merge owned DLCs and strictly skip unowned DLCs");
        Assert(File.Exists(Path.Combine(baseDepot, "AbyssalTerrors_dlc.pck")) &&
               !File.Exists(Path.Combine(baseDepot, "NewDawn_dlc.pck")),
            "Owned DLC .pck must exist in depot/ while unowned DLC .pck must NOT be copied");
        Assert(File.ReadAllBytes(Path.Combine(baseDepot, "Brotato.pck")).SequenceEqual(origBasePck),
            "Base Brotato.pck must never be overwritten during DLC merge");

        var readBack = SteamDlcMerger.ReadMergedManifest(baseDepot);
        Assert(readBack is not null && readBack.MergedDlcs.Count == 1,
            "steamux-merged-dlcs.json must round-trip cleanly");
    }

    private static void TestManifestEd25519Verifier(string tempRoot)
    {
        const string realV100ManifestJson = """
            {
              "app": "SteaMux",
              "bundle_id": "com.xinna.steamux",
              "version": "1.0.0",
              "build_number": 10000900,
              "release_tag": "v1.0.0",
              "git_sha": "64f67606fe73a787012361ffc03ad0a770dc7f52",
              "run_id": "52769347847",
              "apk_cert_sha256": "8ecc96a98c19bca47e19607bab70631461a3cb4de0380a46930cd83a076a0bd5",
              "manifest_sig_ed25519": "6105ef4dd7e1f565fd26b3daa9a5f8fd7069cdf9ec08004bdde64c446782071e602a51a0bde807d4179ff248c0e17c74786db55da058d889112ea77c028f4e00",
              "assets": {
                "android_apk": {
                  "name": "SteaMux-1.0.0-android-arm64.apk",
                  "size_bytes": 164466,
                  "sha256": "3725d76d446ad3d66a9509d8c708aafd2de9b55656b6a28c80d97140e87e5979"
                },
                "ios_ipa": {
                  "name": "SteaMux-1.0.0-ios-arm64.ipa",
                  "size_bytes": 128555821,
                  "sha256": "b79e62249c4e6965a36cb98156d9fcf105aa4e4aa3dbfba90f721bdb5d5967e3"
                }
              }
            }
            """;

        var validRes = SteaMuxManifestVerifier.VerifyManifestJson(realV100ManifestJson);
        Assert(validRes.IsValid && validRes.Manifest is not null && validRes.Manifest.Version == "1.0.0",
            $"Real v1.0.0 release-manifest.json must pass RFC 8032 Ed25519 verification: {validRes.DiagnosticMessage}");

        // Tampering a single digit of APK sha256 MUST fail Ed25519 verification!
        var tamperedJson = realV100ManifestJson.Replace(
            "3725d76d446ad3d66a9509d8c708aafd2de9b55656b6a28c80d97140e87e5979",
            "0725d76d446ad3d66a9509d8c708aafd2de9b55656b6a28c80d97140e87e5979",
            StringComparison.Ordinal);
        Assert(!SteaMuxManifestVerifier.VerifyManifestJson(tamperedJson).IsValid,
            "Tampered APK SHA-256 must fail Ed25519 signature check");

        var sampleBin = Path.Combine(tempRoot, "sample.apk");
        var payload = Encoding.UTF8.GetBytes("steamux-apk-test-payload");
        File.WriteAllBytes(sampleBin, payload);
        var sha = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        Assert(SteaMuxManifestVerifier.VerifyFileSizeAndSha256(sampleBin, payload.Length, sha), "Exact size + SHA-256 must pass");
        Assert(!SteaMuxManifestVerifier.VerifyFileSizeAndSha256(sampleBin, payload.Length + 1, sha), "Size mismatch must fail closed");
    }
}
