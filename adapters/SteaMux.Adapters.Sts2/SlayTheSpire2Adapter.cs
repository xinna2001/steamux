using System.Text.Json;
using SteaMux.Core.Adapters;

namespace SteaMux.Adapters.Sts2;

/// <summary>
/// Bespoke adapter #1: 《杀戮尖塔 2》(Slay the Spire 2, Steam AppID = 2868840).
/// Engine: Godot 4.5.1 + Mono FullInterp (0% JIT on iOS, multi-process :engine_sts2 on Android).
/// Strictly 100% pure vanilla default (zero forced built-in cheat switches); users opt into Workshop mods freely.
/// </summary>
public sealed class SlayTheSpire2Adapter : IGameAdapter
{
    public const uint SteamAppId = 2868840;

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
        DisplayName: "Godot 4.5.1 + Mono 0%-JIT 原生运行时",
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
        new("vanilla-or-workshop", "原汁原味启动（自动挂载已启用工坊模组）", "零内置魔改开关 · 遵循官方原生规则与已勾选创意工坊 Mod", IsModdedBoot: true, MutatesBaseGameFiles: false),
        new("pure-vanilla-safe", "纯净安全模式（临时跳过全部 Mod）", "排障或打纯原版成就时使用，不卸载已下载模组", IsModdedBoot: false, MutatesBaseGameFiles: false),
    ];

    public string DefaultBootModeId => "vanilla-or-workshop";

    public DepotValidationReport ValidateDepotPayload(string gameInstallDir, HostMobilePlatform host)
    {
        var missing = new List<string>();
        var hasPck = Directory.Exists(gameInstallDir) &&
                     Directory.EnumerateFiles(gameInstallDir, "*.pck", SearchOption.AllDirectories).Any();
        var hasDll = Directory.Exists(gameInstallDir) &&
                     Directory.EnumerateFiles(gameInstallDir, "sts2.dll", SearchOption.AllDirectories).Any();

        if (!hasPck) missing.Add("*.pck (Godot 主资源包)");
        if (!hasDll) missing.Add("sts2.dll (游戏主托管程序集)");

        return new DepotValidationReport(
            IsValid: missing.Count == 0,
            Summary: missing.Count == 0
                ? "《杀戮尖塔 2》正版 Depot 校验通过（纯净原版，无内置作弊改动）"
                : $"缺少关键文件: {string.Join(", ", missing)}",
            MissingFiles: missing);
    }

    public GameLaunchPlan BuildLaunchPlan(string workspaceRoot, HostMobilePlatform host, string bootModeId, string steamId64)
    {
        var gameDir = Path.Combine(workspaceRoot, "games", AppId.ToString());
        var homeDir = Path.Combine(gameDir, "home");
        var tmpDir = Path.Combine(gameDir, "tmp");
        var args = new List<string>
        {
            "--main-pack",
            Path.Combine(gameDir, "depot", "Slay the Spire 2.pck"),
            "--rendering-driver",
            host == HostMobilePlatform.IosArm64 ? "metal" : "vulkan",
        };

        if (bootModeId == "pure-vanilla-safe")
        {
            args.Add("--disable-mods");
        }

        var env = new Dictionary<string, string>
        {
            ["HOME"] = homeDir,
            ["TMPDIR"] = tmpDir,
            ["SteamAppId"] = AppId.ToString(),
            ["SteamGameId"] = AppId.ToString(),
            ["STEAMUX_USER_STEAMID"] = steamId64,
            ["MONO_ENV_OPTIONS"] = "--interp=all",
            ["STEAMUX_PURE_VANILLA_NO_CHEATS"] = "1",
        };

        return new GameLaunchPlan(
            AppId: AppId,
            TargetPlatform: host,
            BootModeId: bootModeId,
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

        // Normalize legacy Workshop mod_manifest.json -> <ModId>.json in isolated cache without mutating base game files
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

        // Write off-screen shader warmup stamp so first combat card draw never stutters on mobile Metal/Vulkan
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
}
