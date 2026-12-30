using System.Text.Json;
using SteaMux.Core.Adapters;
using SteaMux.Core.Mods;
using SteaMux.Core.Patching;

namespace SteaMux.Adapters.CardSurvival;

/// <summary>
/// Bespoke adapter #3: 《卡牌生存：奇幻森林》(Card Survival: Fantasy Forest, Steam AppID = 2868860).
/// Scoped to Android (<see cref="GamePlatformSupport.AndroidOnly"/>) per dual-platform product matrix:
///   - Reuses CardTableTouchEngine (tap-to-read, drag-to-slot, scroll-vs-drag disambiguation, 2-step confirm).
///   - Uses UnityAssetHeaderSurgeon to retarget Unity 2019.4.38f1 globalgamemanagers -> Android(13) in isolated cache.
///   - Supports CSFFModFramework &amp; BepInEx 5.4 plugins/ Mod ZIP installation + .json save backup/import/export.
/// </summary>
public sealed class CardSurvivalFantasyForestAdapter : IGameAdapter
{
    public const uint SteamAppId = 2868860;

    public uint AppId => SteamAppId;
    public string Slug => "card-survival-fantasy-forest";
    public string TitleZh => "卡牌生存：奇幻森林";
    public string TitleEn => "Card Survival: Fantasy Forest";
    public string AccentHex => "#A78BFA";
    public GamePlatformSupport PlatformSupport => GamePlatformSupport.AndroidOnly;
    public ModEcosystemKind ModEcosystem => ModEcosystemKind.NexusMods;
    public string? NexusGameDomain => "cardsurvivalfantasyforest";

    public EngineRuntimePackSpec RuntimePack { get; } = new(
        PackId: "unity2019-hybridclr-arm64",
        DisplayName: "Unity 2019.4.38 + HybridCLR 零 JIT 解释器与 Metal/Vulkan 重定向包",
        EngineFamily: "Unity 2019.4.38f1 LTS + HybridCLR + BepInEx 5.4",
        EstimatedCompressedBytes: 48L * 1024 * 1024,
        AndroidProcessName: ":engine_csff",
        IosDylibEntrySymbol: "steamux_unity2019_hybridclr_boot");

    public DepotSelectionRule DepotRule { get; } = new(
        AppId: SteamAppId,
        WindowsDepotId: 2868861,
        MacOsDepotId: 2868862,
        LinuxDepotId: 0,
        DefaultBranch: "public");

    public SaveLayoutSpec SaveLayout { get; } = new(
        CloudRootPrefix: "WinterSpring Games/Card Survival - Fantasy Forest/Games",
        VanillaRelativePath: "Games",
        ModdedRelativePath: "Games",
        FileGlobPattern: "*.json;AutoSave.json",
        SupportsVanillaModTransfer: true);

    public IReadOnlyList<BootModeOption> BootModes { get; } =
    [
        new("bepinex-54", "BepInEx 5.4 模组引导（内置卡牌直触常驻）", "支持 CSFFModFramework / 防自动保存卡顿等 N 网模组，默认零多余悬浮键", IsModdedBoot: true, MutatesBaseGameFiles: false),
        new("pure-vanilla", "纯净原版直启（跳过 BepInEx 插件，保留完整卡牌直触）", "纯原版卡牌生存体验，卡牌预览/拖拽/滚动防误触完整保留", IsModdedBoot: false, MutatesBaseGameFiles: false),
    ];

    public string DefaultBootModeId => "bepinex-54";

    public DepotValidationReport ValidateDepotPayload(string gameInstallDir, HostMobilePlatform host)
    {
        var missing = new List<string>();
        var managedDlls = Directory.Exists(gameInstallDir)
            ? Directory.EnumerateFiles(gameInstallDir, "Assembly-CSharp.dll", SearchOption.AllDirectories).ToList()
            : [];
        var ggmFiles = Directory.Exists(gameInstallDir)
            ? Directory.EnumerateFiles(gameInstallDir, "globalgamemanagers", SearchOption.AllDirectories).ToList()
            : [];

        if (managedDlls.Count == 0) missing.Add("Managed/Assembly-CSharp.dll");
        if (ggmFiles.Count == 0) missing.Add("globalgamemanagers");

        return new DepotValidationReport(
            IsValid: missing.Count == 0,
            Summary: missing.Count == 0
                ? "《卡牌生存：奇幻森林》Unity 2019.4 正版仓库校验通过（iOS 直启需同步就绪 unity2019-hybridclr-arm64 运行库）"
                : $"缺少关键文件: {string.Join(", ", missing)}",
            MissingFiles: missing);
    }

    public GameLaunchPlan BuildLaunchPlan(string workspaceRoot, HostMobilePlatform host, string bootModeId, string steamId64)
    {
        var gameDir = Path.Combine(workspaceRoot, "games", AppId.ToString());
        var homeDir = Path.Combine(gameDir, "home");
        var tmpDir = Path.Combine(gameDir, "tmp");
        var pluginsDir = Path.Combine(gameDir, "mods", "BepInEx", "plugins");
        var enableBepInEx = bootModeId != "pure-vanilla";

        var env = new Dictionary<string, string>
        {
            ["HOME"] = homeDir,
            ["TMPDIR"] = tmpDir,
            ["SteamAppId"] = AppId.ToString(),
            ["STEAMUX_USER_STEAMID"] = steamId64,
            ["STEAMUX_UNITY_INTERPRETER"] = "HYBRIDCLR_2019_4_REG_INTERP",
            ["STEAMUX_GRAPHICS_API"] = host == HostMobilePlatform.IosArm64 ? "Metal" : "Vulkan",
            ["STEAMUX_BUILTIN_DIRECT_TOUCH"] = "CARD_TABLE_TOUCH_KIT_ALWAYS_ON",
            ["STEAMUX_USER_MODS_ENABLED"] = enableBepInEx ? "1" : "0",
            ["STEAMUX_MOD_DEFAULT_HUD_BUTTONS"] = "0",
            ["BEPINEX_PLUGINS_PATH"] = pluginsDir,
            ["DOORSTOP_ENABLE"] = enableBepInEx ? "TRUE" : "FALSE",
            ["WINEDLLOVERRIDES"] = enableBepInEx ? "winhttp=n,b" : string.Empty,
        };

        return new GameLaunchPlan(
            AppId: AppId,
            TargetPlatform: host,
            BootModeId: enableBepInEx ? "bepinex-54" : "pure-vanilla",
            AndroidIsolatedProcess: RuntimePack.AndroidProcessName,
            IsolatedHomeDirectory: homeDir,
            IsolatedTmpDirectory: tmpDir,
            EntryAssemblyOrBinary: RuntimePack.IosDylibEntrySymbol,
            Arguments: ["--touch-card-drag-remap", "--target-fps=60"],
            EnvironmentVariables: env,
            BaseGameFilesReadOnly: true);
    }

    public IReadOnlyList<string> PrepareBespokePatches(string gameInstallDir, string isolatedRuntimeCacheDir, HostMobilePlatform host)
    {
        Directory.CreateDirectory(isolatedRuntimeCacheDir);
        var actions = new List<string>();
        var desiredTarget = host == HostMobilePlatform.IosArm64
            ? UnityBuildTargetId.iOS
            : UnityBuildTargetId.Android;

        if (Directory.Exists(gameInstallDir))
        {
            foreach (var ggm in Directory.EnumerateFiles(gameInstallDir, "globalgamemanagers", SearchOption.AllDirectories))
            {
                var copyBytes = File.ReadAllBytes(ggm);
                var result = UnityAssetHeaderSurgeon.InspectAndOptionallyRetarget(copyBytes, desiredTarget);
                if (result.IsValidHeader)
                {
                    var stagedPath = Path.Combine(isolatedRuntimeCacheDir, "globalgamemanagers.retargeted");
                    File.WriteAllBytes(stagedPath, copyBytes);
                    actions.Add($"retargeted-globalgamemanagers:{result.EngineVersion}->{(int)desiredTarget}");
                }
            }
        }

        actions.Add("builtin-card-touch-kit-reused");
        actions.Add("hybridclr-dhe-interpreter-ready");
        return actions;
    }

    public static InstalledModEntry ParseCsffModInfo(string modInfoJson, string diskFolderName, bool enabled = true)
    {
        using var doc = JsonDocument.Parse(modInfoJson, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
        });
        var root = doc.RootElement;
        var name = root.TryGetProperty("Name", out var n) ? (n.GetString() ?? diskFolderName) : diskFolderName;
        var modId = root.TryGetProperty("ModId", out var id) ? (id.GetString() ?? name) : name;
        var ver = root.TryGetProperty("Version", out var v) ? (v.GetString() ?? "1.0.0") : "1.0.0";
        var needsFramework = !modId.Equals("CSFFModFramework", StringComparison.OrdinalIgnoreCase) &&
                             (!root.TryGetProperty("RequiresFramework", out var rf) || rf.GetBoolean());

        var deps = new List<ModDependencyRef>();
        if (needsFramework)
        {
            deps.Add(new ModDependencyRef("CSFFModFramework", "CSFFModFramework 前置框架", "2.0.0"));
        }

        return new InstalledModEntry(
            AppId: SteamAppId,
            ModId: modId,
            OriginalTitle: name,
            Version: ver,
            DiskFolderName: diskFolderName,
            Source: ModSourceKind.NexusMods,
            Enabled: enabled,
            ExplicitCoreLibraryFlag: modId.Equals("CSFFModFramework", StringComparison.OrdinalIgnoreCase),
            Dependencies: deps);
    }
}
