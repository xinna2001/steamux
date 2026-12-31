using SteamKit2;

namespace STS2Mobile.Steam.Depot;

/// <summary>What Steam says one branch of the game holds for one depot.</summary>
/// <param name="Branch">Steam's branch name.</param>
/// <param name="BuildId">Steam's build of the whole app. It moves when any depot changes.</param>
/// <param name="ManifestId">The depot's files on this branch, which is what decides whether they changed.</param>
public sealed record BranchBuild(string Branch, uint BuildId, ulong ManifestId)
{
    /// <summary>The branch in the app's product information, or null if it is not there or needs a password.</summary>
    public static BranchBuild? Read(KeyValue depots, uint depotId, string branch)
    {
        var details = depots["branches"][branch];
        if (details["pwdrequired"].AsBoolean()) return null;
        var entry = depots[depotId.ToString()]["manifests"][branch];
        // Steam's older form has the manifest as the branch's value, not under "gid".
        string? manifest = entry["gid"].Value ?? entry.Value;
        if (!ulong.TryParse(manifest, out ulong manifestId) || manifestId == 0) return null;
        return new BranchBuild(branch, details["buildid"].AsUnsignedInteger(), manifestId);
    }
}

/// <summary>Represents an owned DLC depot attached to a base Steam game (e.g. Brotato: Abyssal Terrors + New Dawn).</summary>
public sealed record OwnedDlcDepot(uint BaseAppId, uint DlcAppId, uint DepotId, string Branch, ulong ManifestId);

/// <summary>Reads the game's branches and owned DLC sub-depots from Steam PICS.</summary>
public static class SteamBuilds
{
    public static async Task<Dictionary<string, BranchBuild?>> ReadAsync(Connection.SteamConnection connection, uint appId, uint depotId, IEnumerable<string> branches, CancellationToken cancellationToken)
    {
        var depots = await ReadDepotsAsync(connection, appId, cancellationToken).ConfigureAwait(false);
        return branches.ToDictionary(branch => branch, branch => BranchBuild.Read(depots, depotId, branch), StringComparer.Ordinal);
    }

    /// <summary>The <c>depots</c> section of the app's product information, which holds its branches and DLC sub-depots.</summary>
    public static Task<KeyValue> ReadDepotsAsync(Connection.SteamConnection connection, uint appId, CancellationToken cancellationToken) =>
        // The connection's first sign-in blocks its caller.
        Task.Run(async () =>
        {
            var apps = connection.Apps;
            var tokens = await apps.PICSGetAccessTokens(appId, null).ToTask().WaitAsync(cancellationToken).ConfigureAwait(false);
            tokens.AppTokens.TryGetValue(appId, out ulong token);
            var info = await apps.PICSGetProductInfo(new SteamApps.PICSRequest(appId, token), null).ToTask().WaitAsync(cancellationToken).ConfigureAwait(false);
            var app = info.Results?.SelectMany(result => result.Apps.Values).FirstOrDefault(found => found.ID == appId)
                ?? throw new InvalidDataException("Steam returned no information about the game.");
            return app.KeyValues["depots"];
        }, cancellationToken);

    /// <summary>
    /// Scans the base game's PICS <c>depots</c> tree for all child depots tagged with <c>dlcappid</c> (and optional explicit DLC apps),
    /// verifies real Steam ownership + depot decryption key availability for each, and returns all owned DLC depots so they are
    /// automatically downloaded and merged right into the base game folder in one pass.
    /// </summary>
    public static List<(uint DlcAppId, uint DepotId, ulong ManifestId)> ExtractDlcDepotCandidates(KeyValue depots, uint primaryDepotId, string branch = "public")
    {
        var found = new List<(uint DlcAppId, uint DepotId, ulong ManifestId)>();
        foreach (var child in depots.Children)
        {
            if (!uint.TryParse(child.Name, out uint depotId) || depotId == 0 || depotId == primaryDepotId)
                continue;
            uint dlcAppId = child["dlcappid"].AsUnsignedInteger();
            if (dlcAppId == 0)
                continue;
            // Skip OS-restricted binary-only depots for incompatible desktop OS if OS list excludes windows/all
            string? oslist = child["config"]["oslist"].Value;
            if (!string.IsNullOrEmpty(oslist) &&
                !oslist.Contains("windows", StringComparison.OrdinalIgnoreCase) &&
                !oslist.Contains("macos", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var manifestEntry = child["manifests"][branch];
            string? gid = manifestEntry["gid"].Value ?? manifestEntry.Value;
            if ((!ulong.TryParse(gid, out ulong manifestId) || manifestId == 0) && branch != "public")
            {
                var pubEntry = child["manifests"]["public"];
                gid = pubEntry["gid"].Value ?? pubEntry.Value;
                ulong.TryParse(gid, out manifestId);
            }
            if (manifestId > 0)
                found.Add((dlcAppId, depotId, manifestId));
        }
        return found;
    }

    public static async Task<IReadOnlyList<OwnedDlcDepot>> DiscoverOwnedDlcDepotsAsync(
        Connection.SteamConnection connection,
        uint baseAppId,
        uint primaryDepotId,
        KeyValue depots,
        string branch,
        CancellationToken cancellationToken)
    {
        var candidates = ExtractDlcDepotCandidates(depots, primaryDepotId, branch);
        var owned = new List<OwnedDlcDepot>();
        foreach (var (dlcAppId, depotId, manifestId) in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SteamApps.DepotKeyCallback? keyRes = null;
            Exception? lastQueryError = null;
            for (int attempt = 1; attempt <= 2; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    keyRes = await connection.Apps.GetDepotDecryptionKey(depotId, baseAppId).ToTask().WaitAsync(cancellationToken).ConfigureAwait(false);
                    if (keyRes.Result is EResult.Timeout or EResult.ServiceUnavailable or EResult.TryAnotherCM or EResult.Busy)
                    {
                        lastQueryError = new TimeoutException($"Steam DLC key check returned transient status {keyRes.Result} for depot {depotId}.");
                        keyRes = null;
                        if (attempt < 2)
                            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
                        continue;
                    }
                    lastQueryError = null;
                    break;
                }
                catch (Exception ex) when (ex is not OperationCanceledException && !cancellationToken.IsCancellationRequested)
                {
                    lastQueryError = ex;
                    if (attempt < 2)
                        await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
                }
            }

            if (lastQueryError != null || keyRes == null)
            {
                // Never treat a network/timeout DLC query failure as "player lost DLC ownership", which could overwrite a merged-DLC depot!
                throw new IOException($"查询 DLC (#{dlcAppId}) 授权超时或连接中断，已中止覆盖以保护现有 DLC 数据，请稍后重试。", lastQueryError);
            }

            if (keyRes.Result == EResult.OK && keyRes.DepotKey is { Length: > 0 })
            {
                owned.Add(new OwnedDlcDepot(baseAppId, dlcAppId, depotId, branch, manifestId));
            }
        }
        return owned;
    }
}
