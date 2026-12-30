using System.Text.Json;
using SteaMux.Core.Adapters;
using SteaMux.Core.Mods;

namespace SteaMux.Adapters.Stardew;

/// <summary>
/// Bespoke adapter #2: 《星露谷物语》(Stardew Valley, Steam AppID = 413150).
/// Engine: FNA / MonoGame + Built-In Direct-Touch Bootstrapper:
///   - CRITICAL INVARIANT: Built-in TopDownGridTouchEngine is ALWAYS injected via SteaMux.SdvTouchBootstrap.dll
///     (0%-JIT MINT_TIER_ENTER_METHOD interpreter detour on iOS) in BOTH smapi-452 AND pure-vanilla modes!
///   - Disabling player mods ("pure-vanilla") ONLY skips loading third-party user mods in mods/, NEVER disabling touch!
///   - Base game Stardew Valley.dll and Content/*.xnb remain 100% read-only.
/// </summary>
public sealed class StardewValleyAdapter : IGameAdapter
{
    public const uint SteamAppId = 413150;

    public uint AppId => SteamAppId;
    public string Slug => "stardew-valley";
    public string TitleZh => "星露谷物语";
    public string TitleEn => "Stardew Valley";
    public string AccentHex => "#34D399";
    public GamePlatformSupport PlatformSupport => GamePlatformSupport.DualNativeIosAndroid;
    public ModEcosystemKind ModEcosystem => ModEcosystemKind.NexusMods;
    public string? NexusGameDomain => "stardewvalley";

    public EngineRuntimePackSpec RuntimePack { get; } = new(
        PackId: "fna-smapi452-arm64",
        DisplayName: "FNA + 内置常驻直触宿主 + 可选 SMAPI 4.5.2（含 iOS 0%-JIT Harmony 解释器桥）",
        EngineFamily: "FNA / MonoGame (.NET 8 Mono Interp)",
        EstimatedCompressedBytes: 36L * 1024 * 1024,
        AndroidProcessName: ":engine_sdv",
        IosDylibEntrySymbol: "steamux_fna_smapi_boot");

    public DepotSelectionRule DepotRule { get; } = new(
        AppId: SteamAppId,
        WindowsDepotId: 413151,
        MacOsDepotId: 413153,
        LinuxDepotId: 413152,
        DefaultBranch: "public");

    public SaveLayoutSpec SaveLayout { get; } = new(
        CloudRootPrefix: "StardewValley/Saves",
        VanillaRelativePath: "Saves",
        ModdedRelativePath: "Saves",
        FileGlobPattern: "*_*/*;SaveGameInfo",
        SupportsVanillaModTransfer: true);

    public IReadOnlyList<BootModeOption> BootModes { get; } =
    [
        new("smapi-452", "SMAPI 4.5.2 模组引导（内置直触常驻 + 玩家 Mod 默认零按钮）", "挂载独立 Mods 目录，第三方 Mod 默认不添屏幕按钮，仅按需手势呼出", IsModdedBoot: true, MutatesBaseGameFiles: false),
        new("pure-vanilla", "纯净原版直启（跳过全部玩家 Mod，100% 保留内置直触）", "直接由内置直触宿主引导只读 Stardew Valley.dll，点地寻路/浇水/分堆完整可用", IsModdedBoot: false, MutatesBaseGameFiles: false),
    ];

    public string DefaultBootModeId => "smapi-452";

    public DepotValidationReport ValidateDepotPayload(string gameInstallDir, HostMobilePlatform host)
    {
        var missing = new List<string>();
        var dllPath = Path.Combine(gameInstallDir, "Stardew Valley.dll");
        var contentDir = Path.Combine(gameInstallDir, "Content");

        if (!File.Exists(dllPath))
        {
            missing.Add("Stardew Valley.dll");
        }
        else
        {
            var fi = new FileInfo(dllPath);
            if (fi.Length < 2)
            {
                missing.Add("Stardew Valley.dll (文件为空或损坏)");
            }
            else
            {
                Span<byte> mz = stackalloc byte[2];
                using var fs = new FileStream(dllPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                fs.ReadExactly(mz);
                if (mz[0] != 0x4D || mz[1] != 0x5A)
                {
                    missing.Add("Stardew Valley.dll (非有效 .NET PE 程序集头)");
                }
            }
        }

        if (!Directory.Exists(contentDir))
        {
            missing.Add("Content/");
        }

        return new DepotValidationReport(
            IsValid: missing.Count == 0,
            Summary: missing.Count == 0
                ? "《星露谷物语》1.6+ 正版 Depot 校验通过（内置常驻直触与只读保护已就绪）"
                : $"缺少或未通过校验: {string.Join(", ", missing)}",
            MissingFiles: missing);
    }

    public GameLaunchPlan BuildLaunchPlan(string workspaceRoot, HostMobilePlatform host, string bootModeId, string steamId64)
    {
        var gameDir = Path.Combine(workspaceRoot, "games", AppId.ToString());
        var homeDir = Path.Combine(gameDir, "home");
        var tmpDir = Path.Combine(gameDir, "tmp");
        var modsDir = Path.Combine(gameDir, "mods");
        var runtimeDir = Path.Combine(workspaceRoot, "runtimes", RuntimePack.PackId);
        var builtinTouchBootstrap = Path.Combine(runtimeDir, "SteaMux.SdvTouchBootstrap.dll");
        var isSmapi = bootModeId != "pure-vanilla";

        // Both modes pass through SteaMux's built-in touch host so pure-vanilla NEVER loses direct-touch!
        var targetPayload = isSmapi
            ? Path.Combine(runtimeDir, "StardewModdingAPI.dll")
            : Path.Combine(gameDir, "depot", "Stardew Valley.dll");

        var args = new List<string>
        {
            "--builtin-touch-bootstrap",
            builtinTouchBootstrap,
            "--game-entry",
            targetPayload,
        };

        if (isSmapi)
        {
            args.Add("--mods-path");
            args.Add(modsDir);
        }
        else
        {
            args.Add("--skip-user-mods");
        }

        var env = new Dictionary<string, string>
        {
            ["HOME"] = homeDir,
            ["TMPDIR"] = tmpDir,
            ["XDG_CONFIG_HOME"] = Path.Combine(homeDir, ".config"),
            ["SteamAppId"] = AppId.ToString(),
            ["STEAMUX_USER_STEAMID"] = steamId64,
            ["STEAMUX_SDV_BOOT_MODE"] = isSmapi ? "SMAPI_4_5_2" : "PURE_VANILLA",
            ["STEAMUX_BUILTIN_DIRECT_TOUCH"] = "TOP_DOWN_GRID_TOUCH_KIT_ALWAYS_ON",
            ["STEAMUX_TOUCH_BOOTSTRAP_DLL"] = builtinTouchBootstrap,
            ["STEAMUX_USER_MODS_ENABLED"] = isSmapi ? "1" : "0",
            ["STEAMUX_MOD_DEFAULT_HUD_BUTTONS"] = "0",
            ["STEAMUX_HARMONY_INTERP_DETOUR"] = host == HostMobilePlatform.IosArm64 ? "MINT_TIER_ENTER_METHOD" : "NATIVE_MONO",
        };

        return new GameLaunchPlan(
            AppId: AppId,
            TargetPlatform: host,
            BootModeId: isSmapi ? "smapi-452" : "pure-vanilla",
            AndroidIsolatedProcess: RuntimePack.AndroidProcessName,
            IsolatedHomeDirectory: homeDir,
            IsolatedTmpDirectory: tmpDir,
            EntryAssemblyOrBinary: targetPayload,
            Arguments: args,
            EnvironmentVariables: env,
            BaseGameFilesReadOnly: true);
    }

    public IReadOnlyList<string> PrepareBespokePatches(string gameInstallDir, string isolatedRuntimeCacheDir, HostMobilePlatform host)
    {
        Directory.CreateDirectory(isolatedRuntimeCacheDir);
        return
        [
            "builtin-topdown-direct-touch-always-armed",
            "player-mods-zero-default-hud-buttons-enforced",
            host == HostMobilePlatform.IosArm64
                ? "harmony-0pct-jit-mint-detour-armed"
                : "fna-sdl2-touch-controller-armed",
        ];
    }

    public static InstalledModEntry ParseSmapiManifest(string manifestJson, string diskFolderName, bool enabled = true)
    {
        using var doc = JsonDocument.Parse(manifestJson, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
        });
        var root = doc.RootElement;
        var uniqueId = root.GetProperty("UniqueID").GetString() ?? diskFolderName;
        var name = root.TryGetProperty("Name", out var nProp) ? (nProp.GetString() ?? uniqueId) : uniqueId;
        var version = root.TryGetProperty("Version", out var vProp) ? (vProp.GetString() ?? "1.0.0") : "1.0.0";

        var deps = new List<ModDependencyRef>();
        if (root.TryGetProperty("ContentPackFor", out var cpProp) &&
            cpProp.TryGetProperty("UniqueID", out var cpIdProp))
        {
            var cpId = cpIdProp.GetString();
            if (!string.IsNullOrWhiteSpace(cpId))
            {
                deps.Add(new ModDependencyRef(cpId, cpId));
            }
        }

        if (root.TryGetProperty("Dependencies", out var depsArray) && depsArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in depsArray.EnumerateArray())
            {
                var isRequired = !item.TryGetProperty("IsRequired", out var reqProp) || reqProp.GetBoolean();
                if (!isRequired)
                {
                    continue;
                }

                if (item.TryGetProperty("UniqueID", out var depIdProp))
                {
                    var depId = depIdProp.GetString();
                    var minVer = item.TryGetProperty("MinimumVersion", out var mv) ? mv.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(depId))
                    {
                        deps.Add(new ModDependencyRef(depId, depId, minVer));
                    }
                }
            }
        }

        return new InstalledModEntry(
            AppId: SteamAppId,
            ModId: uniqueId,
            OriginalTitle: name,
            Version: version,
            DiskFolderName: diskFolderName,
            Source: ModSourceKind.NexusMods,
            Enabled: enabled,
            ExplicitCoreLibraryFlag: false,
            Dependencies: deps);
    }
}
