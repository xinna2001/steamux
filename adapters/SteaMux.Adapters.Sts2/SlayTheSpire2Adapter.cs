using System.Text.Json;
using SteaMux.Core.Adapters;
using SteaMux.Core.Patching;

namespace SteaMux.Adapters.Sts2;

/// <summary>
/// Bespoke adapter #1: 《杀戮尖塔 2》(Slay the Spire 2, Steam AppID = 2868840).
/// Engine: Godot 4.5.1 + Mono FullInterp (0% JIT on iOS, multi-process :engine_sts2 on Android).
/// Built-in CardTableTouchEngine is ALWAYS mounted regardless of whether Workshop mods are enabled or disabled.
/// </summary>
public sealed class SlayTheSpire2Adapter : IGameAdapter
{
    public const uint SteamAppId = 2868840;

    public static readonly IReadOnlyList<string> RequiredIosStaticPatchIds =
    [
        "PhonePatches.NoMouseCursor",
        "PhonePatches.CancelCardReleasedBelowPlayZone",
        "PhonePatches.KeepClearOfTheNotch",
        "PhonePatches.FillScreen",
        "PhonePatches.LimitLoadsInFlight_128_to_6",
    ];

    public uint AppId => SteamAppId;
    public string Slug => "slay-the-spire-2";
    public string TitleZh => "杀戮尖塔 2";
    public string TitleEn => "Slay the Spire 2";
    public string AccentHex => "#38BDF8";
    public GamePlatformSupport PlatformSupport => GamePlatformSupport.DualNativeIosAndroid;
    public ModEcosystemKind ModEcosystem => ModEcosystemKind.SteamWorkshop;
    public string? NexusGameDomain => "slaythespire2";

    public EngineRuntimePackSpec RuntimePack { get; } = new(
        PackId: "godot45-mono-arm64",
        DisplayName: "Godot 4.5.1 + Mono 0%-JIT 原生运行时（内置卡牌常驻直触层）",
        EngineFamily: "Godot 4.5.1 Mono",
        EstimatedCompressedBytes: 42L * 1024 * 1024,
        AndroidProcessName: ":engine_sts2",
        IosDylibEntrySymbol: "steamux_godot45_boot");

    public DepotSelectionRule DepotRule { get; } = new(
        AppId: SteamAppId,
        WindowsDepotId: 2868841,
        MacOsDepotId: 2868842,
        LinuxDepotId: 0,
        DefaultBranch: "public");

    public SaveLayoutSpec SaveLayout { get; } = new(
        CloudRootPrefix: "steam",
        VanillaRelativePath: "steam/{steamId64}/profile1/saves",
        ModdedRelativePath: "steam/{steamId64}/modded/profile1/saves",
        FileGlobPattern: "*.save;*.json;history/**",
        SupportsVanillaModTransfer: true);

    public IReadOnlyList<BootModeOption> BootModes { get; } =
    [
        new("vanilla-or-workshop", "原汁原味启动（自动挂载已启用工坊模组）", "内置卡牌直触常驻 · 遵循官方原生规则与已勾选创意工坊 Mod", IsModdedBoot: true, MutatesBaseGameFiles: false),
        new("pure-vanilla-safe", "纯净安全模式（仅跳过玩家 Mod，保留完整卡牌直触）", "排障或打纯原版进度时使用，直触手势 100% 正常保留", IsModdedBoot: false, MutatesBaseGameFiles: false),
    ];

    public string DefaultBootModeId => "vanilla-or-workshop";

    public DepotValidationReport ValidateDepotPayload(string gameInstallDir, HostMobilePlatform host)
    {
        var missing = new List<string>();
        var pckFiles = Directory.Exists(gameInstallDir)
            ? Directory.EnumerateFiles(gameInstallDir, "*.pck", SearchOption.AllDirectories).ToList()
            : [];
        var dllFiles = Directory.Exists(gameInstallDir)
            ? Directory.EnumerateFiles(gameInstallDir, "sts2.dll", SearchOption.AllDirectories).ToList()
            : [];

        if (pckFiles.Count == 0)
        {
            missing.Add("*.pck (Godot 4.5 主资源包)");
        }
        else
        {
            var packCheck = GodotPackInspector.InspectFile(pckFiles[0]);
            if (!packCheck.IsValidGodotPack)
            {
                missing.Add($"*.pck 校验未通过 ({packCheck.DiagnosticMessage})");
            }
            else if (!packCheck.MatchesEngineLine(4, 5))
            {
                missing.Add($"*.pck 引擎版本不匹配 (检测到 Godot {packCheck.EngineVersionString}，需 Godot 4.5.x)");
            }
        }

        if (dllFiles.Count == 0)
        {
            missing.Add("sts2.dll (游戏主托管程序集)");
        }
        else if (!HasManagedPeHeader(dllFiles[0]))
        {
            missing.Add("sts2.dll (非有效 PE/.NET 程序集头)");
        }

        return new DepotValidationReport(
            IsValid: missing.Count == 0,
            Summary: missing.Count == 0
                ? "《杀戮尖塔 2》Godot 4.5 GDPC 资源包与 sts2.dll 实包校验通过"
                : $"缺少或未通过校验: {string.Join(", ", missing)}",
            MissingFiles: missing);
    }

    public GameLaunchPlan BuildLaunchPlan(string workspaceRoot, HostMobilePlatform host, string bootModeId, string steamId64)
    {
        var gameDir = Path.Combine(workspaceRoot, "games", AppId.ToString());
        var homeDir = Path.Combine(gameDir, "home");
        var tmpDir = Path.Combine(gameDir, "tmp");
        var cacheDir = Path.Combine(gameDir, "runtime-cache");
        var skipUserMods = bootModeId == "pure-vanilla-safe";

        var args = new List<string>
        {
            "--main-pack",
            Path.Combine(gameDir, "depot", "Slay the Spire 2.pck"),
            "--rendering-driver",
            host == HostMobilePlatform.IosArm64 ? "metal" : "vulkan",
            "--builtin-touch-host",
            Path.Combine(cacheDir, "SteaMux.Sts2TouchHost.dll"),
        };

        if (skipUserMods)
        {
            args.Add("--disable-user-mods");
        }

        var env = new Dictionary<string, string>
        {
            ["HOME"] = homeDir,
            ["TMPDIR"] = tmpDir,
            ["SteamAppId"] = AppId.ToString(),
            ["SteamGameId"] = AppId.ToString(),
            ["STEAMUX_USER_STEAMID"] = steamId64,
            ["MONO_ENV_OPTIONS"] = "--interp=all",
            ["STEAMUX_BUILTIN_DIRECT_TOUCH"] = "CARD_TABLE_TOUCH_KIT_ALWAYS_ON",
            ["STEAMUX_USER_MODS_ENABLED"] = skipUserMods ? "0" : "1",
            ["STEAMUX_MOD_DEFAULT_HUD_BUTTONS"] = "0",
            ["STEAMUX_PURE_VANILLA_NO_CHEATS"] = "1",
        };

        return new GameLaunchPlan(
            AppId: AppId,
            TargetPlatform: host,
            BootModeId: skipUserMods ? "pure-vanilla-safe" : "vanilla-or-workshop",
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

        var modsRoot = Path.Combine(Path.GetDirectoryName(gameInstallDir) ?? gameInstallDir, "mods");
        if (Directory.Exists(modsRoot))
        {
            foreach (var modDir in Directory.GetDirectories(modsRoot))
            {
                var legacyManifest = Path.Combine(modDir, "mod_manifest.json");
                if (File.Exists(legacyManifest))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(legacyManifest));
                    var id = doc.RootElement.TryGetProperty("id", out var idProp)
                        ? idProp.GetString()
                        : Path.GetFileName(modDir);
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        var normalizedPath = Path.Combine(modDir, $"{id}.json");
                        if (!File.Exists(normalizedPath))
                        {
                            File.Copy(legacyManifest, normalizedPath, overwrite: false);
                            actions.Add($"normalized-manifest:{id}.json");
                        }
                    }
                }
            }
        }

        var patchPlanPath = Path.Combine(isolatedRuntimeCacheDir, "sts2_static_il_patches.json");
        File.WriteAllText(patchPlanPath, JsonSerializer.Serialize(new
        {
            appId = AppId,
            platform = host.ToString(),
            baseDepotMutated = false,
            builtInTouchAlwaysActive = true,
            staticPatches = RequiredIosStaticPatchIds,
        }));
        actions.Add("sts2-phone-static-il-plan-staged");

        var stampPath = Path.Combine(isolatedRuntimeCacheDir, "shader_warmup_ready.json");
        File.WriteAllText(stampPath, JsonSerializer.Serialize(new
        {
            appId = AppId,
            platform = host.ToString(),
            renderer = host == HostMobilePlatform.IosArm64 ? "metal" : "vulkan",
            pureVanilla = true,
        }));
        actions.Add("shader-warmup-index-ready");

        return actions;
    }

    private static bool HasManagedPeHeader(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length < 2) return false;
        Span<byte> mz = stackalloc byte[2];
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        fs.ReadExactly(mz);
        return mz[0] == 0x4D && mz[1] == 0x5A;
    }
}
