using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using SteaMux.Adapters.CardSurvival;
using SteaMux.Adapters.DontStarveTogether;
using SteaMux.Adapters.Stardew;
using SteaMux.Adapters.Sts2;
using SteaMux.Core.Adapters;
using SteaMux.Core.Mods;
using SteaMux.Core.Patching;
using SteaMux.Core.Steam;
using SteaMux.Core.Updater;

namespace SteaMux.Core.Tests;

public static class Program
{
    private static int _passed;

    public static int Main()
    {
        Console.WriteLine("=== SteaMux .NET 8 Core & 4-Game Adapter Test Suite ===");
        var tempRoot = Path.Combine(Path.GetTempPath(), "steamux-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        try
        {
            Run("01_CatalogRegistersAllFourFlagshipGamesWithIsolatedProcesses", () => TestCatalogAndIsolation(tempRoot));
            Run("02_ShelfInstalledFirstUnownedPurchaseAndAndroidExclusiveCase", TestShelfInstalledFirstUnownedAndAndroidExclusive);
            Run("03_ChinaMainlandSteamCloudHostsAndSecurityPolicy", TestSteamNetworkPolicyAndChinaCloud);
            Run("04_ThreeTierNetworkDiagnosticsGreenAmberRed", TestThreeTierNetworkDiagnostics);
            Run("05_Aes256GcmCredentialVaultPersistenceAndTamperRejection", () => TestCredentialVault(tempRoot));
            Run("06_ModPartitioningChineseAliasesTopologicalSortAndMissingPrereqs", () => TestModEngineFeatures(tempRoot));
            Run("07_NexusModsNxmProtocolParsingAndDownloadEndpoint", TestNexusNxmProtocol);
            Run("08_PerGameScopedUpdateNeverTouchesOtherGames", TestPerGameScopedUpdates);
            Run("09_CloudSaveBidirectionalSyncAnd10SlotSnapshotVault", () => TestCloudSaveAndSnapshotVault(tempRoot));
            Run("10_Sts2PureVanillaAndWorkshopManifestNormalization", () => TestSts2Adapter(tempRoot));
            Run("11_StardewSmapiDualBootNonDestructiveAndManifestParsing", () => TestStardewAdapter(tempRoot));
            Run("12_CardSurvivalUnity2019MetalRetargetingAndCsffFrameworkDeps", () => TestCardSurvivalAdapter(tempRoot));
            Run("13_DontStarveTogetherAndroidExclusiveAndIosRejectionGuard", () => TestDstAndroidExclusiveAdapter(tempRoot));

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
        new DontStarveTogetherAdapter(),
    ]);

    private static void TestCatalogAndIsolation(string tempRoot)
    {
        var catalog = CreateDefaultCatalog();
        Assert(catalog.All.Count == 4, "Expected 4 registered flagship game adapters");

        var processNames = catalog.All.Select(a => a.RuntimePack.AndroidProcessName).ToHashSet(StringComparer.Ordinal);
        Assert(processNames.Count == 4, "Each game adapter MUST use a distinct Android OS child process");

        var androidPlans = catalog.All
            .Select(a => a.BuildLaunchPlan(tempRoot, HostMobilePlatform.AndroidArm64, a.DefaultBootModeId, "76561198000000001"))
            .ToList();
        Assert(androidPlans.Select(p => p.IsolatedHomeDirectory).ToHashSet(StringComparer.Ordinal).Count == 4,
            "Each Android game adapter MUST use an isolated HOME directory");
        Assert(androidPlans.All(p => p.BaseGameFilesReadOnly),
            "All game launch plans must keep base Steam depot files strictly read-only");

        var iosDualAdapters = catalog.All.Where(a => a.PlatformSupport == GamePlatformSupport.DualNativeIosAndroid).ToList();
        Assert(iosDualAdapters.Count == 3, "Expected 3 DualNativeIosAndroid games (STS2, Stardew, Card Survival) and 1 AndroidOnly (DST)");
    }

    private static void TestShelfInstalledFirstUnownedAndAndroidExclusive()
    {
        var catalog = CreateDefaultCatalog();
        var shelfSvc = new OwnershipAndShelfService(catalog);

        var pills = OwnershipAndShelfService.GetShelfFilterPills();
        Assert(pills[0].Tab == ShelfFilterTab.InstalledFirst && pills[0].LabelZh == "已安装", "First tab MUST be 已安装");
        Assert(pills[1].Tab == ShelfFilterTab.AllDownloadable && pills[1].LabelZh == "可下载游戏", "Second tab MUST be 可下载游戏");

        var owned = new HashSet<uint> { 2868840, 413150, 322330 };
        var installed = new HashSet<uint> { 2868840 };
        var updates = new HashSet<uint> { 2868840 };
        var lastPlayed = new Dictionary<uint, DateTimeOffset>
        {
            [2868840] = DateTimeOffset.UtcNow,
        };

        // Android host: DST (322330) is OwnedReadyToDownload ("一键下载")
        var androidAllShelf = shelfSvc.BuildShelf(HostMobilePlatform.AndroidArm64, ShelfFilterTab.AllDownloadable, owned, installed, updates, lastPlayed);
        var dstOnAndroid = androidAllShelf.Single(c => c.AppId == 322330);
        Assert(dstOnAndroid.State == GameInstallAndLicenseState.OwnedReadyToDownload && dstOnAndroid.PrimaryActionLabelZh == "一键下载",
            "Owned Don't Starve Together on Android must be 1-click downloadable");

        // iOS host: DST (322330) must be PlatformExclusiveUnavailable ("Android 专享") even when owned on Steam!
        var iosAllShelf = shelfSvc.BuildShelf(HostMobilePlatform.IosArm64, ShelfFilterTab.AllDownloadable, owned, installed, updates, lastPlayed);
        var dstOnIos = iosAllShelf.Single(c => c.AppId == 322330);
        Assert(dstOnIos.State == GameInstallAndLicenseState.PlatformExclusiveUnavailable, "DST on iOS must be marked PlatformExclusiveUnavailable");
        Assert(dstOnIos.BadgeLabelZh == "Android 专享", "DST on iOS must show Android 专享 badge");

        // Unowned Card Survival (2868860) on iOS must prompt Steam purchase + live refresh!
        var unownedCsff = iosAllShelf.Single(c => c.AppId == 2868860);
        Assert(unownedCsff.State == GameInstallAndLicenseState.UnownedRequiresPurchase, "Unowned game must be marked UnownedRequiresPurchase");
        Assert(unownedCsff.BadgeLabelZh == "未入库", "Unowned badge must be 未入库");
        Assert(unownedCsff.PrimaryActionLabelZh == "前往 Steam 商店购买正版", "Unowned CTA must prompt Steam purchase");
        Assert(unownedCsff.SecondaryActionLabelZh == "刚买完？点击刷新入库状态", "Unowned secondary CTA must allow instant ownership refresh");
        Assert(unownedCsff.SteamStoreNativeDeepLink == "steam://store/2868860", "Native Steam deep link mismatch");
        Assert(unownedCsff.SteamStoreWebFallbackUrl == "https://store.steampowered.com/app/2868860/", "Web Steam store fallback mismatch");
    }

    private static void TestSteamNetworkPolicyAndChinaCloud()
    {
        Assert(SteamNetworkPolicy.IsOfficialSteamUri(new Uri("https://api.steampowered.com/ISteamApps/GetAppList/v2/")), "Official Steam API must be allowed");
        Assert(!SteamNetworkPolicy.IsOfficialSteamUri(new Uri("http://api.steampowered.com/insecure")), "Plain HTTP must be rejected");
        Assert(!SteamNetworkPolicy.IsOfficialSteamUri(new Uri("https://1.2.3.4/ip-literal")), "Raw IP must be rejected");

        Assert(SteamNetworkPolicy.IsSteamCloudStorageUri(new Uri("https://steamcloud-shanghai.oss-cn-shanghai.aliyuncs.com/save1")), "China Alibaba OSS regional bucket must be allowed");
        Assert(SteamNetworkPolicy.IsSteamCloudStorageUri(new Uri("https://steamcloud-hkg.oss-accelerate.aliyuncs.com/save2")), "Alibaba OSS accelerate bucket must be allowed");
        Assert(SteamNetworkPolicy.IsSteamCloudStorageUri(new Uri("https://steamcloud-gz.cos.ap-guangzhou.myqcloud.com/save3")), "Tencent COS China bucket must be allowed");
        Assert(SteamNetworkPolicy.IsSteamCloudStorageUri(new Uri("https://cdn.steamusercontent.com/ugc/123")), "cdn.steamusercontent.com must be allowed");
        Assert(!SteamNetworkPolicy.IsSteamCloudStorageUri(new Uri("https://attacker-bucket.oss-cn-shanghai.aliyuncs.com/evil")), "Non-steamcloud OSS bucket must be blocked");

        var sanitized = SteamNetworkPolicy.SanitizeUriForDiagnostics(new Uri("https://steamcloud-shanghai.oss-cn-shanghai.aliyuncs.com/secret/path?OSSAccessKeyId=AKIA&Signature=SECRET"));
        Assert(!sanitized.Contains("SECRET", StringComparison.Ordinal) && !sanitized.Contains("secret", StringComparison.Ordinal), "Signed cloud URL tokens must never leak into diagnostics");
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

        var amber = SteamNetworkPolicy.BuildDiagnosticReport(
        [
            new("SteamCM", "cmp1-sha1.steamserver.net", true, 41, false),
            new("SteamWorkshop", SteamNetworkPolicy.DomesticCommunityMirrorHost, true, 95, UsedDomesticFallback: true),
            new("NexusMods", "api.nexusmods.com", false, 2500, false, "TIMEOUT"),
        ]);
        Assert(amber.OverallTier == RouteHealthTier.DomesticFallbackAmber, "Expected DomesticFallbackAmber");
        Assert(amber.CanLaunchInstalledGamesOffline, "Offline launch must remain available in Amber");

        var red = SteamNetworkPolicy.BuildDiagnosticReport(
        [
            new("SteamCM", "cmp1-sha1.steamserver.net", false, 2500, false, "UNREACHABLE"),
        ]);
        Assert(red.OverallTier == RouteHealthTier.UnreachableRed, "Expected UnreachableRed");
        Assert(red.CanLaunchInstalledGamesOffline, "Offline launch must ALWAYS remain available in Red");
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

        var loaded = vault.LoadSteamSession();
        Assert(loaded is not null && loaded.RefreshToken == steamSess.RefreshToken && loaded.AccountName == "jiaen_player", "Decrypted Steam session mismatch");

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

        Assert(view.CoreLibraries.Count == 1 && view.CoreLibraries[0].Mod.ModId == "Pathoschild.ContentPatcher",
            "Content Patcher must be auto-partitioned into 前置核心库");
        Assert(view.GameplayMods.Count == 1 && view.GameplayMods[0].EffectiveDisplayName == "星露谷大型拓展 SVE",
            "Gameplay mod must use Chinese alias while keeping DiskFolderName='StardewValleyExpanded'");
        Assert(view.GameplayMods[0].Mod.DiskFolderName == "StardewValleyExpanded", "Disk folder name must remain untouched across alias edits");
        Assert(view.GameplayMods[0].HasWarningBorder, "Missing FarmTypeManager prerequisite must trigger yellow warning border");
        Assert(view.OneClickMissingPrerequisites.Count == 1 && view.OneClickMissingPrerequisites[0].RequiredModId == "FlashShifter.FarmTypeManager",
            "One-click missing prerequisite list must surface FarmTypeManager");
        Assert(view.CoreLibraries[0].LoadOrderIndex < view.GameplayMods[0].LoadOrderIndex,
            "Topological sort must load ContentPatcher before SVE");

        var crossGameThrew = false;
        try { _ = modEngine.BuildPartitionedView(2868840, installed); }
        catch (InvalidOperationException) { crossGameThrew = true; }
        Assert(crossGameThrew, "Engine must block mixing Stardew mods into Slay the Spire 2");
    }

    private static void TestNexusNxmProtocol()
    {
        var ok = NexusModsProtocol.TryParseNxmLink(
            "nxm://stardewvalley/mods/3753/files/109281?key=AbCdEf123&expires=1893456000",
            out var nxm);
        Assert(ok && nxm is not null, "Valid nxm:// link must parse");
        Assert(nxm!.GameDomain == "stardewvalley" && nxm.ModId == 3753 && nxm.FileId == 109281 && nxm.Key == "AbCdEf123", "Parsed nxm fields mismatch");

        var endpoint = NexusModsProtocol.BuildDownloadLinkEndpoint(nxm);
        Assert(SteamNetworkPolicy.IsAllowedEcosystemUri(endpoint), "Generated Nexus API download_link endpoint must pass network policy");
    }

    private static void TestPerGameScopedUpdates()
    {
        var candidate = new GameUpdateCandidate(413150, "星露谷物语", "build_100", "build_105", ["Pathoschild.ContentPatcher", "CJBCheatsMenu"]);
        var planBoth = ScopedUpdatePlanner.CreatePerGamePlan(candidate, includeBaseGame: true, includeInstalledMods: true, [2868840, 413150, 2868860, 322330]);
        Assert(planBoth.UpdateBaseGame && planBoth.ModsToUpdate.Count == 2, "Expected both base game and mods in update plan");
        Assert(planBoth.UntouchedOtherInstalledAppIds.SequenceEqual([322330u, 2868840u, 2868860u]), "Other 3 games must remain 100% untouched");

        var planModsOnly = ScopedUpdatePlanner.CreatePerGamePlan(candidate, includeBaseGame: false, includeInstalledMods: true, [2868840, 413150]);
        Assert(!planModsOnly.UpdateBaseGame && planModsOnly.ModsToUpdate.Count == 2, "User must be able to update only mods without touching base game");
    }

    private static void TestCloudSaveAndSnapshotVault(string tempRoot)
    {
        var engine = new CloudSaveSyncEngine(Path.Combine(tempRoot, "snapshots"));
        var saveDir = Path.Combine(tempRoot, "sample-saves");
        Directory.CreateDirectory(saveDir);
        File.WriteAllText(Path.Combine(saveDir, "AutoSave.json"), "{\"day\":42}");

        for (var i = 0; i < 14; i++)
        {
            _ = engine.CreateRollingSnapshot(2868860, saveDir, $"step{i}");
            Thread.Sleep(2);
        }

        var snaps = engine.ListSnapshotsNewestFirst(2868860);
        Assert(snaps.Count == CloudSaveSyncEngine.MaxRollingSnapshotsPerGame, "Snapshot vault must prune cleanly to 10 rolling backups");

        var targetModSaveDir = Path.Combine(tempRoot, "modded-saves");
        _ = engine.TransferSaveDirectoryWithBackup(2868860, saveDir, targetModSaveDir, "vanilla-to-mod");
        Assert(File.Exists(Path.Combine(targetModSaveDir, "AutoSave.json")), "Transferred save file must exist in target slot");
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
        File.WriteAllBytes(Path.Combine(depotDir, "sts2.dll"), [5, 6, 7, 8]);
        File.WriteAllText(Path.Combine(modsDir, "mod_manifest.json"), "{\"id\":\"DamageMeter\",\"name\":\"Damage Meter\"}");

        var report = adapter.ValidateDepotPayload(depotDir, HostMobilePlatform.IosArm64);
        Assert(report.IsValid, "STS2 depot validation should pass");

        var actions = adapter.PrepareBespokePatches(depotDir, Path.Combine(gameRoot, "cache"), HostMobilePlatform.IosArm64);
        Assert(actions.Contains("normalized-manifest:DamageMeter.json"), "Legacy mod_manifest.json must be normalized to DamageMeter.json");
        Assert(File.Exists(Path.Combine(modsDir, "DamageMeter.json")), "DamageMeter.json must exist on disk");
    }

    private static void TestStardewAdapter(string tempRoot)
    {
        var adapter = new StardewValleyAdapter();
        var planSmapi = adapter.BuildLaunchPlan(tempRoot, HostMobilePlatform.IosArm64, "smapi-452", "76561198000000001");
        var planVanilla = adapter.BuildLaunchPlan(tempRoot, HostMobilePlatform.IosArm64, "pure-vanilla", "76561198000000001");

        Assert(planSmapi.EntryAssemblyOrBinary.EndsWith("StardewModdingAPI.dll", StringComparison.Ordinal), "SMAPI mode must boot StardewModdingAPI.dll");
        Assert(planVanilla.EntryAssemblyOrBinary.EndsWith("Stardew Valley.dll", StringComparison.Ordinal), "Vanilla mode must boot Stardew Valley.dll directly");
        Assert(planSmapi.EnvironmentVariables["STEAMUX_HARMONY_INTERP_DETOUR"] == "MINT_TIER_ENTER_METHOD", "iOS Stardew must arm 0%-JIT MINT interpreter detour");

        var parsed = StardewValleyAdapter.ParseSmapiManifest("""
        {
          "Name": "Tractor Mod",
          "UniqueID": "Pathoschild.TractorMod",
          "Version": "4.20.0",
          "Dependencies": [
            { "UniqueID": "spacechase0.GenericModConfigMenu", "IsRequired": false },
            { "UniqueID": "Pathoschild.ContentPatcher", "MinimumVersion": "2.0.0" }
          ]
        }
        """, "TractorMod");
        Assert(parsed.Dependencies.Count == 1 && parsed.Dependencies[0].RequiredModId == "Pathoschild.ContentPatcher",
            "Optional SMAPI dependencies (IsRequired:false) must not block launch, while required dependencies are captured");
    }

    private static void TestCardSurvivalAdapter(string tempRoot)
    {
        var adapter = new CardSurvivalFantasyForestAdapter();
        Assert(adapter.DepotRule.SelectOptimalDepotFor(HostMobilePlatform.IosArm64) == 2868862,
            "iOS must select macOS Steam depot (2868862) to leverage native MetalVS/MetalFS shaders");

        var verBytes = Encoding.ASCII.GetBytes("2019.4.38f1\0");
        var header = new byte[20 + verBytes.Length + 8];
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0, 4), 64);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4, 4), (uint)header.Length);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8, 4), 21);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(12, 4), 128);
        header[16] = 0;
        Buffer.BlockCopy(verBytes, 0, header, 20, verBytes.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20 + verBytes.Length, 4), (int)UnityBuildTargetId.StandaloneOSX);

        var depotDir = Path.Combine(tempRoot, "csff-depot");
        Directory.CreateDirectory(Path.Combine(depotDir, "Managed"));
        File.WriteAllBytes(Path.Combine(depotDir, "Managed", "Assembly-CSharp.dll"), [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(depotDir, "globalgamemanagers"), header);

        var cacheDir = Path.Combine(tempRoot, "csff-cache");
        var actions = adapter.PrepareBespokePatches(depotDir, cacheDir, HostMobilePlatform.IosArm64);
        Assert(actions.Contains("retargeted-globalgamemanagers:2019.4.38f1->9"), "globalgamemanagers must be retargeted from StandaloneOSX(2) to iOS(9)");

        var retargeted = UnityAssetHeaderSurgeon.InspectAndOptionallyRetarget(File.ReadAllBytes(Path.Combine(cacheDir, "globalgamemanagers.retargeted")));
        Assert(retargeted.TargetPlatform == (int)UnityBuildTargetId.iOS, "Retargeted binary platform ID must equal 9 (iOS)");

        var orig = UnityAssetHeaderSurgeon.InspectAndOptionallyRetarget(File.ReadAllBytes(Path.Combine(depotDir, "globalgamemanagers")));
        Assert(orig.TargetPlatform == (int)UnityBuildTargetId.StandaloneOSX, "Original Steam depot globalgamemanagers must remain untouched");
    }

    private static void TestDstAndroidExclusiveAdapter(string tempRoot)
    {
        var adapter = new DontStarveTogetherAdapter();
        Assert(adapter.PlatformSupport == GamePlatformSupport.AndroidOnly, "DST must be strictly AndroidOnly");

        var dstDir = Path.Combine(tempRoot, "dst");
        Directory.CreateDirectory(Path.Combine(dstDir, "data"));
        Directory.CreateDirectory(Path.Combine(dstDir, "bin64"));
        File.WriteAllText(Path.Combine(dstDir, "data", "version.txt"), "770015");
        File.WriteAllBytes(Path.Combine(dstDir, "bin64", "dontstarve_steam_x64.exe"), [0x4D, 0x5A]);

        var androidValid = adapter.ValidateDepotPayload(dstDir, HostMobilePlatform.AndroidArm64);
        Assert(androidValid.IsValid, "Android DST validation must pass with Steam PC x64 depot");

        var iosValid = adapter.ValidateDepotPayload(dstDir, HostMobilePlatform.IosArm64);
        Assert(!iosValid.IsValid, "iOS DST validation must cleanly report Android-exclusive status");

        var iosLaunchThrew = false;
        try { _ = adapter.BuildLaunchPlan(tempRoot, HostMobilePlatform.IosArm64, adapter.DefaultBootModeId, "76561198000000001"); }
        catch (PlatformNotSupportedException) { iosLaunchThrew = true; }
        Assert(iosLaunchThrew, "iOS DST BuildLaunchPlan must throw PlatformNotSupportedException");
    }
}
