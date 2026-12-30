using System.Text.Json;
using SteaMux.Core.Adapters;
using SteaMux.Core.Patching;
using SteaMux.Core.Steam;

namespace SteaMux.Adapters.Brotato;

/// <summary>
/// Bespoke adapter #5: 《土豆兄弟》(Brotato, Steam AppID = 1942280).
/// Engine: Godot 3.5.x GDScript (<c>GDPC v1</c>, primary depot <c>1942281</c>).
/// Supports known DLCs including <c>2868390</c> (Abyssal Terrors / 深海魔怪) + dynamic multi-DLC
/// <c>.pck</c> merge into <c>depot/</c>, Steam Workshop ecosystem, and floating left-half touch joystick.
/// </summary>
public sealed class BrotatoAdapter : IGameAdapter
{
    public const uint SteamAppId = 1942280;
    public const uint PrimaryDepotId = 1942281;
    public const uint AbyssalTerrorsDlcAppId = 2868390;
    public const uint AbyssalTerrorsDepotId = 2868391;

    public static readonly IReadOnlyDictionary<uint, string> KnownDlcTitlesZh = new Dictionary<uint, string>
    {
        [AbyssalTerrorsDlcAppId] = "深海魔怪 (Abyssal Terrors)",
    };

    public uint AppId => SteamAppId;
    public string Slug => "brotato";
    public string TitleZh => "土豆兄弟";
    public string TitleEn => "Brotato";
    public string AccentHex => "#A78BFA";
    public GamePlatformSupport PlatformSupport => GamePlatformSupport.DualNativeIosAndroid;
    public ModEcosystemKind ModEcosystem => ModEcosystemKind.SteamWorkshop;
    public string? NexusGameDomain => "brotato";

    public EngineRuntimePackSpec RuntimePack { get; } = new(
        PackId: "godot35-frt-arm64",
        DisplayName: "Godot 3.5.3 GDScript 原生运行时（内置左半屏浮动摇杆与多 DLC 合包器）",
        EngineFamily: "Godot 3.5.3 (GDPC v1)",
        EstimatedCompressedBytes: 28L * 1024 * 1024,
        AndroidProcessName: ":engine_brotato",
        IosDylibEntrySymbol: "steamux_godot35_brotato_boot");

    public DepotSelectionRule DepotRule { get; } = new(
        AppId: SteamAppId,
        WindowsDepotId: PrimaryDepotId,
        MacOsDepotId: 0,
        LinuxDepotId: 1942282,
        DefaultBranch: "public");

    public SaveLayoutSpec SaveLayout { get; } = new(
        CloudRootPrefix: "Brotato",
        VanillaRelativePath: "user",
        ModdedRelativePath: "user_modded",
        FileGlobPattern: "save*.json;progress*.json;user/**",
        SupportsVanillaModTransfer: true);

    public IReadOnlyList<BootModeOption> BootModes { get; } =
    [
        new("workshop-and-dlc", "创意工坊与全 DLC 合包模式（左半屏浮动摇杆）", "自动加载深海魔怪等已拥有正版 DLC .pck 与勾选工坊模组", IsModdedBoot: true, MutatesBaseGameFiles: false),
        new("pure-vanilla-dlc", "纯净原版 + 正版 DLC（跳过第三方 Mod，保留左半屏摇杆）", "仅挂载本体与正版 DLC 内容包，左半屏任意按压呼出浮动摇杆", IsModdedBoot: false, MutatesBaseGameFiles: false),
    ];

    public string DefaultBootModeId => "workshop-and-dlc";

    public DepotValidationReport ValidateDepotPayload(string gameInstallDir, HostMobilePlatform host)
    {
        var missing = new List<string>();
        var mainPckPath = Path.Combine(gameInstallDir, "Brotato.pck");
        if (!File.Exists(mainPckPath) && Directory.Exists(gameInstallDir))
        {
            mainPckPath = Directory.EnumerateFiles(gameInstallDir, "Brotato.pck", SearchOption.AllDirectories)
                .FirstOrDefault() ?? mainPckPath;
        }

        if (!File.Exists(mainPckPath))
        {
            missing.Add("Brotato.pck (Godot 3.5 主资源包)");
        }
        else
        {
            var packCheck = GodotPackInspector.InspectFile(mainPckPath);
            if (!packCheck.IsValidGodotPack)
            {
                missing.Add($"Brotato.pck 校验未通过 ({packCheck.DiagnosticMessage})");
            }
            else if (packCheck.FormatVersion > 1 || !packCheck.MatchesEngineLine(3, 5))
            {
                missing.Add($"Brotato.pck 引擎版本不匹配 (检测到 Godot {packCheck.EngineVersionString} PCK v{packCheck.FormatVersion}，需 Godot 3.5.x PCK v1)");
            }
        }

        var dlcStatus = SteamDlcMerger.GetMergeStatus(SteamAppId, gameInstallDir);
        var dlcSuffix = dlcStatus.HasMergedDlcs ? $" · {dlcStatus.SummaryZh}" : string.Empty;

        return new DepotValidationReport(
            IsValid: missing.Count == 0,
            Summary: missing.Count == 0
                ? $"《土豆兄弟》Godot 3.5 GDPC v1 主包校验通过{dlcSuffix}"
                : $"缺少或未通过校验: {string.Join(", ", missing)}",
            MissingFiles: missing);
    }

    public GameLaunchPlan BuildLaunchPlan(string workspaceRoot, HostMobilePlatform host, string bootModeId, string steamId64)
    {
        var gameDir = Path.Combine(workspaceRoot, "games", AppId.ToString());
        var depotDir = Path.Combine(gameDir, "depot");
        var homeDir = Path.Combine(gameDir, "home");
        var tmpDir = Path.Combine(gameDir, "tmp");
        var modsDir = Path.Combine(gameDir, "mods");
        var skipUserMods = bootModeId == "pure-vanilla-dlc";

        var args = new List<string>
        {
            "--main-pack",
            Path.Combine(depotDir, "Brotato.pck"),
            "--touch-joystick-zone",
            "left-half-floating",
            "--dlc-manifest",
            Path.Combine(depotDir, SteamDlcMerger.ManifestFileName),
        };

        if (skipUserMods)
        {
            args.Add("--disable-workshop-mods");
        }
        else
        {
            args.Add("--workshop-mods-dir");
            args.Add(modsDir);
        }

        var env = new Dictionary<string, string>
        {
            ["HOME"] = homeDir,
            ["TMPDIR"] = tmpDir,
            ["SteamAppId"] = AppId.ToString(),
            ["SteamGameId"] = AppId.ToString(),
            ["STEAMUX_USER_STEAMID"] = steamId64,
            ["STEAMUX_GODOT35_PACK_FORMAT"] = "GDPC_V1",
            ["STEAMUX_BUILTIN_DIRECT_TOUCH"] = "FLOATING_LEFT_HALF_JOYSTICK_ALWAYS_ON",
            ["STEAMUX_JOYSTICK_ANCHOR"] = "LEFT_HALF_DYNAMIC_ORIGIN",
            ["STEAMUX_DLC_AUTO_MERGE"] = "1",
            ["STEAMUX_USER_MODS_ENABLED"] = skipUserMods ? "0" : "1",
            ["STEAMUX_MOD_DEFAULT_HUD_BUTTONS"] = "0",
        };

        return new GameLaunchPlan(
            AppId: AppId,
            TargetPlatform: host,
            BootModeId: skipUserMods ? "pure-vanilla-dlc" : "workshop-and-dlc",
            AndroidIsolatedProcess: RuntimePack.AndroidProcessName,
            IsolatedHomeDirectory: homeDir,
            IsolatedTmpDirectory: tmpDir,
            EntryAssemblyOrBinary: RuntimePack.IosDylibEntrySymbol,
            Arguments: args,
            EnvironmentVariables: env,
            BaseGameFilesReadOnly: true);
    }

    public IReadOnlyList<string> PrepareBespokePatches(string gameInstallDir, string isolatedRuntimeCacheDir, HostMobilePlatform host)
    {
        Directory.CreateDirectory(isolatedRuntimeCacheDir);
        var actions = new List<string>();

        var parentRoot = Path.GetDirectoryName(gameInstallDir) ?? gameInstallDir;
        var extraDlcStaging = Path.Combine(parentRoot, "dlc_staging");
        var manifest = SteamDlcMerger.ScanAndMergeLocalDlcPacks(
            parentAppId: SteamAppId,
            baseDepotDir: gameInstallDir,
            extraSearchDirs: [extraDlcStaging],
            knownDlcTitlesZh: KnownDlcTitlesZh);

        actions.Add($"dlc-merged-count:{manifest.MergedDlcs.Count}");

        var joystickProfilePath = Path.Combine(isolatedRuntimeCacheDir, "brotato_floating_joystick.json");
        File.WriteAllText(joystickProfilePath, JsonSerializer.Serialize(new
        {
            appId = AppId,
            platform = host.ToString(),
            zone = "left_half_screen",
            floatingOriginOnTouchDown = true,
            autoAimWeaponsPreserved = true,
            mergedDlcs = manifest.MergedDlcs.Select(d => d.FileName).ToArray(),
        }));
        actions.Add("floating-left-half-joystick-staged");

        return actions;
    }
}
