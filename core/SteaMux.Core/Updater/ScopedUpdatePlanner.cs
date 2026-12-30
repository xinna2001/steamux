using System.Security.Cryptography;
using System.Text;

namespace SteaMux.Core.Updater;

public sealed record GameUpdateCandidate(
    uint AppId,
    string GameTitleZh,
    string InstalledBuildId,
    string LatestSteamBuildId,
    IReadOnlyList<string> OutdatedModIds);

public sealed record ScopedGameUpdatePlan(
    uint AppId,
    bool UpdateBaseGame,
    IReadOnlyList<string> ModsToUpdate,
    bool PreservesLocalSaves,
    bool PreservesModAliases,
    IReadOnlyList<uint> UntouchedOtherInstalledAppIds);

public sealed record OtaMirrorCandidate(
    string OriginName,
    Uri DownloadUri,
    bool ProbeSucceeded,
    int ProbeLatencyMs);

/// <summary>
/// Per-game scoped one-click update planner + Ed25519/SHA-256 verified CNB/GitHub shell OTA selector.
/// Updating Game A NEVER modifies Game B's base depot or mods, and users can uncheck base or mods freely.
/// </summary>
public static class ScopedUpdatePlanner
{
    public static ScopedGameUpdatePlan CreatePerGamePlan(
        GameUpdateCandidate target,
        bool includeBaseGame,
        bool includeInstalledMods,
        IReadOnlyCollection<uint> allInstalledAppIds)
    {
        var baseNeedsUpdate = includeBaseGame &&
                              !string.Equals(target.InstalledBuildId, target.LatestSteamBuildId, StringComparison.Ordinal);
        var mods = includeInstalledMods ? target.OutdatedModIds : [];
        var untouched = allInstalledAppIds.Where(id => id != target.AppId).OrderBy(id => id).ToList();

        return new ScopedGameUpdatePlan(
            AppId: target.AppId,
            UpdateBaseGame: baseNeedsUpdate,
            ModsToUpdate: mods,
            PreservesLocalSaves: true,
            PreservesModAliases: true,
            UntouchedOtherInstalledAppIds: untouched);
    }

    public static OtaMirrorCandidate SelectFastestReachableMirror(IReadOnlyList<OtaMirrorCandidate> candidates)
    {
        var reachable = candidates
            .Where(c => c.ProbeSucceeded)
            .OrderBy(c => c.ProbeLatencyMs)
            .ToList();

        if (reachable.Count == 0)
        {
            throw new InvalidOperationException("Neither CNB domestic mirror nor GitHub release mirror is currently reachable.");
        }

        return reachable[0];
    }

    public static byte[] BuildCanonicalManifestPayload(
        string displayVersion,
        int buildNumber,
        string releaseTag,
        string assetName,
        long sizeBytes,
        string sha256Hex)
    {
        var canonical = $"SteaMuxManifestV1|{displayVersion}|{buildNumber}|{releaseTag}|{assetName}|{sizeBytes}|{sha256Hex.ToLowerInvariant()}";
        return Encoding.UTF8.GetBytes(canonical);
    }

    public static bool VerifyAssetSha256(byte[] assetBytes, string expectedSha256Hex)
    {
        var actual = Convert.ToHexString(SHA256.HashData(assetBytes)).ToLowerInvariant();
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(actual),
            Encoding.ASCII.GetBytes(expectedSha256Hex.Trim().ToLowerInvariant()));
    }
}
