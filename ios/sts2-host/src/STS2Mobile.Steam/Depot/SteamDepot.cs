using SteamKit2;
using SteamKit2.CDN;
using STS2Mobile.Steam.Connection;
using STS2Mobile.Steam.Network;

namespace STS2Mobile.Steam.Depot;

public enum SteamContentUnavailableReason
{
    EmptyDirectory,
    NoCompatibleHttpsServer,
}

public sealed class SteamContentUnavailableException : IOException
{
    public SteamContentUnavailableReason Reason { get; }

    public SteamContentUnavailableException(SteamContentUnavailableReason reason)
        : base(reason == SteamContentUnavailableReason.EmptyDirectory
            ? "暂时未获取到 Steam 下载节点列表，请检查网络后点击重试。"
            : "Steam 当前未返回适用于本游戏的安全直连下载节点，请点击重试或切换网络。")
    {
        Reason = reason;
    }
}

/// <summary>
/// One depot manifest and its chunks from Steam's content servers, for the signed-in owner: the game's files or a Workshop upload. Every request goes through the
/// connection's <see cref="SteamOnlyHandler"/>, so <c>NETWORK.md</c> holds: a server the policy would refuse is never tried.
/// </summary>
public sealed class SteamDepot : IDepotChunkSource, IDisposable
{
    private const int MaxServers = 8;

    /// <summary>
    /// Official Valve APAC / global SteamPipe cells queried when the geo-default cell (such as Mainland China cell 0/46/47)
    /// returns only plain-HTTP or non-<c>steamcontent.com</c> edge hosts.
    /// </summary>
    public static readonly IReadOnlyList<uint> FallbackCellIds = [33u, 32u, 45u, 94u, 65u, 14u];

    private readonly Client _cdn;
    private readonly uint _depotId;
    private readonly byte[] _key;
    private readonly IReadOnlyList<Server> _servers;
    private int _next;

    private SteamDepot(Client cdn, uint depotId, byte[] key, IReadOnlyList<Server> servers, DepotManifest manifest)
    {
        _cdn = cdn;
        _depotId = depotId;
        _key = key;
        _servers = servers;
        Manifest = manifest;
    }

    public DepotManifest Manifest { get; }

    public static Task<SteamDepot> OpenAsync(SteamConnection connection, uint appId, uint depotId, ulong manifestId, string branch, CancellationToken cancellationToken) =>
        // The connection's first sign-in blocks its caller.
        Task.Run(async () =>
        {
            var keyResult = await connection.Apps.GetDepotDecryptionKey(depotId, appId).ToTask().WaitAsync(cancellationToken).ConfigureAwait(false);
            if (keyResult.Result != EResult.OK)
                throw new UnauthorizedAccessException($"Steam 拒绝下发仓库解密密钥（{keyResult.Result}），请确认当前账号拥有该内容。");

            var content = connection.Content;
            Task<IReadOnlyCollection<Server>> FetchDirectoryAsync(uint? cellId, CancellationToken ct) =>
                cellId is { } cid
                    ? content.GetServersForSteamPipe(cellId: cid).WaitAsync(ct)
                    : content.GetServersForSteamPipe().WaitAsync(ct);

            var servers = await SelectContentServersAsync(FetchDirectoryAsync, appId, cancellationToken).ConfigureAwait(false);
            ulong code = await connection.Content.GetManifestRequestCode(depotId, appId, manifestId, branch).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (code == 0)
                throw new UnauthorizedAccessException("Steam 拒绝下发仓库文件清单授权码，请稍后重试。");

            var cdn = new Client(connection.Client);
            try
            {
                DepotManifest manifest;
                try
                {
                    manifest = await DownloadManifestAsync(cdn, depotId, manifestId, code, servers, keyResult.DepotKey, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    // Refresh directory candidates once if every initial server failed on manifest download.
                    var failedHosts = servers.Select(s => s.Host ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var refreshed = await SelectContentServersAsync(FetchDirectoryAsync, appId, cancellationToken).ConfigureAwait(false);
                    var unseen = refreshed.Where(s => !failedHosts.Contains(s.Host ?? "")).ToList();
                    if (unseen.Count == 0 && refreshed.Count < MaxServers)
                    {
                        foreach (uint cid in FallbackCellIds)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            try
                            {
                                var alt = await FetchDirectoryAsync(cid, cancellationToken).ConfigureAwait(false);
                                if (alt != null)
                                {
                                    foreach (var s in alt.Where(server => IsUsable(server, appId)).OrderBy(server => server.WeightedLoad))
                                    {
                                        string hk = (s.Host ?? "").Trim();
                                        if (hk.Length > 0 && !failedHosts.Contains(hk) && unseen.All(u => !string.Equals(u.Host, hk, StringComparison.OrdinalIgnoreCase)))
                                            unseen.Add(s);
                                    }
                                }
                                if (unseen.Count >= 2) break;
                            }
                            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                            {
                                throw;
                            }
                            catch
                            {
                                // Continue probing next fallback cell.
                            }
                        }
                    }
                    var freshCandidates = unseen.Concat(refreshed)
                        .DistinctBy(s => (s.Host ?? "").ToLowerInvariant())
                        .Take(MaxServers)
                        .ToList();
                    if (freshCandidates.Count == 0) throw;
                    servers = freshCandidates;
                    manifest = await DownloadManifestAsync(cdn, depotId, manifestId, code, servers, keyResult.DepotKey, cancellationToken).ConfigureAwait(false);
                }
                return new SteamDepot(cdn, depotId, keyResult.DepotKey, servers, manifest);
            }
            catch
            {
                cdn.Dispose();
                throw;
            }
        }, cancellationToken);

    public static async Task<List<Server>> SelectContentServersAsync(
        Func<uint?, CancellationToken, Task<IReadOnlyCollection<Server>>> fetchDirectory,
        uint appId,
        CancellationToken cancellationToken,
        IReadOnlyList<uint>? fallbackCellIds = null)
    {
        var collected = new List<Server>(MaxServers);
        var seenHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int totalRawOffered = 0;

        void MergeUsable(IEnumerable<Server> batch)
        {
            foreach (var s in batch.Where(server => IsUsable(server, appId)).OrderBy(server => server.WeightedLoad))
            {
                string hostKey = (s.Host ?? "").Trim();
                if (hostKey.Length == 0 || !seenHosts.Add(hostKey)) continue;
                collected.Add(s);
                if (collected.Count >= MaxServers) break;
            }
        }

        // 1. Query default cell first; if empty or transiently unreachable, refresh once before probing fallback cells.
        for (int attempt = 0; attempt < 2 && collected.Count == 0; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var initial = await fetchDirectory(null, cancellationToken).ConfigureAwait(false);
                if (initial != null)
                {
                    totalRawOffered += initial.Count;
                    MergeUsable(initial);
                }
                // If default cell returned non-empty servers (even if all unusable HTTP China nodes), no need to repeat cell=null.
                if (initial is { Count: > 0 })
                    break;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Retry default cell once, then fall through to explicit APAC/global official cells.
            }
        }

        // 2. When default cell offered 0 usable HTTPS *.steamcontent.com servers (or only 1 server without failover headroom),
        //    query official APAC / global SteamPipe cells in priority order (HK -> TYO -> SGP -> ICN -> US -> EU).
        if (collected.Count < 2)
        {
            foreach (uint cellId in fallbackCellIds ?? FallbackCellIds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (collected.Count >= MaxServers) break;
                try
                {
                    var cellBatch = await fetchDirectory(cellId, cancellationToken).ConfigureAwait(false);
                    if (cellBatch != null)
                    {
                        totalRawOffered += cellBatch.Count;
                        MergeUsable(cellBatch);
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // Try the next official cell.
                }
            }
        }

        if (collected.Count == 0)
        {
            throw new SteamContentUnavailableException(
                totalRawOffered == 0
                    ? SteamContentUnavailableReason.EmptyDirectory
                    : SteamContentUnavailableReason.NoCompatibleHttpsServer);
        }

        return collected;
    }

    private static async Task<DepotManifest> DownloadManifestAsync(Client cdn, uint depotId, ulong manifestId, ulong code, List<Server> servers, byte[] key, CancellationToken cancellationToken)
    {
        for (int index = 0; ; index++)
        {
            try
            {
                var manifest = await cdn.DownloadManifestAsync(depotId, manifestId, code, servers[index], key).WaitAsync(cancellationToken).ConfigureAwait(false);
                if (manifest.FilenamesEncrypted && !manifest.DecryptFilenames(key))
                    throw new InvalidDataException("无法解密 Steam 仓库文件清单，请重试下载。");
                return manifest;
            }
            catch (Exception) when (index + 1 < servers.Count && !cancellationToken.IsCancellationRequested) { }
        }
    }

    /// <summary>Round the servers, so a retried chunk goes to another one and the load spreads while they all work.</summary>
    public Task<int> ReadAsync(DepotManifest.ChunkData chunk, byte[] destination, CancellationToken cancellationToken)
    {
        var server = _servers[(int)((uint)Interlocked.Increment(ref _next) % _servers.Count)];
        return _cdn.DownloadDepotChunkAsync(_depotId, chunk, server, destination, _key).WaitAsync(cancellationToken);
    }

    /// <summary>A server Steam offers for this app that the network policy allows, reached directly.</summary>
    public static bool IsUsable(Server server, uint appId) =>
        IsUsable(server.Protocol == Server.ConnectionProtocol.HTTPS, server.Host, server.Port, server.UseAsProxy, server.SteamChinaOnly, server.AllowedAppIds, appId);

    public static bool IsUsable(bool https, string? host, int port, bool proxy, bool chinaOnly, uint[]? allowedApps, uint appId) =>
        https && port == 443 && !proxy && !chinaOnly && SteamNetworkPolicy.IsAllowedHost(host)
        && (allowedApps is not { Length: > 0 } || allowedApps.Contains(appId));

    public void Dispose() => _cdn.Dispose();
}
