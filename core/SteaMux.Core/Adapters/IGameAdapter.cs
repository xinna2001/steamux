namespace SteaMux.Core.Adapters;

public enum HostMobilePlatform
{
    IosArm64,
    AndroidArm64,
}

public enum GamePlatformSupport
{
    DualNativeIosAndroid,
    AndroidOnly,
}

public enum ModEcosystemKind
{
    SteamWorkshop,
    NexusMods,
    DualWorkshopAndNexus,
}

public sealed record EngineRuntimePackSpec(
    string PackId,
    string DisplayName,
    string EngineFamily,
    long EstimatedCompressedBytes,
    string AndroidProcessName,
    string IosDylibEntrySymbol);

public sealed record BootModeOption(
    string ModeId,
    string Title,
    string Subtitle,
    bool IsModdedBoot,
    bool MutatesBaseGameFiles);

public sealed record DepotSelectionRule(
    uint AppId,
    uint WindowsDepotId,
    uint MacOsDepotId,
    uint LinuxDepotId,
    string DefaultBranch)
{
    public uint SelectOptimalDepotFor(HostMobilePlatform host) =>
        host == HostMobilePlatform.IosArm64 && MacOsDepotId != 0
            ? MacOsDepotId
            : WindowsDepotId;
}

public sealed record SaveLayoutSpec(
    string CloudRootPrefix,
    string VanillaRelativePath,
    string ModdedRelativePath,
    string FileGlobPattern,
    bool SupportsVanillaModTransfer);

public sealed record DepotValidationReport(
    bool IsValid,
    string Summary,
    IReadOnlyList<string> MissingFiles);

public sealed record GameLaunchPlan(
    uint AppId,
    HostMobilePlatform TargetPlatform,
    string BootModeId,
    string AndroidIsolatedProcess,
    string IsolatedHomeDirectory,
    string IsolatedTmpDirectory,
    string EntryAssemblyOrBinary,
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> EnvironmentVariables,
    bool BaseGameFilesReadOnly);

public interface IGameAdapter
{
    uint AppId { get; }
    string Slug { get; }
    string TitleZh { get; }
    string TitleEn { get; }
    string AccentHex { get; }
    GamePlatformSupport PlatformSupport { get; }
    ModEcosystemKind ModEcosystem { get; }
    string? NexusGameDomain { get; }
    EngineRuntimePackSpec RuntimePack { get; }
    DepotSelectionRule DepotRule { get; }
    SaveLayoutSpec SaveLayout { get; }
    IReadOnlyList<BootModeOption> BootModes { get; }
    string DefaultBootModeId { get; }

    DepotValidationReport ValidateDepotPayload(string gameInstallDir, HostMobilePlatform host);
    GameLaunchPlan BuildLaunchPlan(string workspaceRoot, HostMobilePlatform host, string bootModeId, string steamId64);
    IReadOnlyList<string> PrepareBespokePatches(string gameInstallDir, string isolatedRuntimeCacheDir, HostMobilePlatform host);
}
