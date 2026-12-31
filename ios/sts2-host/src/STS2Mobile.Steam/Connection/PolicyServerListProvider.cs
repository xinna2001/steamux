using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Text.Json;
using SteamKit2;
using SteamKit2.Discovery;
using STS2Mobile.Steam.Network;

namespace STS2Mobile.Steam.Connection;

public sealed record SteamRouteProbeSummary(
    int ReachableCount,
    int TotalProbed,
    int BestRttMs,
    string BestEndpointLabel,
    bool IsSlowOrDegraded)
{
    public bool AllUnreachable => ReachableCount <= 0;
}

/// <summary>
/// Supplies SteamKit with official Valve WebSocket Connection Manager (CM) servers permitted by
/// <see cref="SteamNetworkPolicy"/>, prioritizing low-latency regional Asia/HK/China-adjacent nodes
/// and retaining a verified official seed pool when <c>api.steampowered.com</c> times out on mainland networks.
/// </summary>
public sealed class PolicyServerListProvider : IServerListProvider
{
    public static PolicyServerListProvider Shared { get; } = new();

    private static readonly (string Host, int Port, string RegionLabel)[] SeedEndpoints =
    [
        ("cmp1-hkg1.steamserver.net", 27021, "香港节点 1"),
        ("cmp2-hkg1.steamserver.net", 27025, "香港节点 2"),
        ("cmp3-hkg1.steamserver.net", 27024, "香港节点 3"),
        ("cmp3-hkg1.steamserver.net", 27023, "香港节点 4"),
        ("cmp1-hkg1.steamserver.net", 27024, "香港节点 5"),
        ("cmp2-hkg1.steamserver.net", 443, "香港节点 (443)"),
        ("cmp1-tyo3.steamserver.net", 443, "东京节点 1"),
        ("cmp2-tyo3.steamserver.net", 443, "东京节点 2"),
        ("cmp1-tyo3.steamserver.net", 27018, "东京节点 3"),
        ("cmp2-sgp1.steamserver.net", 27020, "新加坡节点 1"),
        ("cmp1-sgp1.steamserver.net", 443, "新加坡节点 2"),
    ];

    private static readonly int[] PreferredChinaCells = [47, 83, 33]; // Shanghai, Guangzhou, Hong Kong

    private readonly SemaphoreSlim _gate = new(1, 1);
    private IReadOnlyList<ServerRecord> _servers = [];
    private bool _lastProbeHadReachable;
    private SteamRouteProbeSummary? _lastProbe;
    private DateTime _lastProbeUtc;
    private string _lastNetworkFingerprint = "";

    public DateTime LastServerListRefresh { get; private set; }

    public SteamRouteProbeSummary? LastProbeSummary => _lastProbe;

    public static bool IsReachable(ServerRecord server) =>
        server.ProtocolTypes.HasFlag(ProtocolTypes.WebSocket) &&
        SteamNetworkPolicy.IsAllowed(new UriBuilder("wss", server.GetHost(), server.GetPort()).Uri);

    public static IReadOnlyList<ServerRecord> CreateSeedRecords() =>
        SeedEndpoints
            .Select(e => ServerRecord.CreateWebSocketServer($"{e.Host}:{e.Port}"))
            .Where(IsReachable)
            .ToList();

    private static string GetActiveNetworkFingerprint()
    {
        try
        {
            var activeIps = NetworkInterface.GetAllNetworkInterfaces()
                .Where(ni => ni.OperationalStatus == OperationalStatus.Up &&
                             ni.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(ni => ni.GetIPProperties().UnicastAddresses)
                .Where(ua => ua.Address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6 &&
                             !ua.Address.IsIPv6LinkLocal)
                .Select(ua => ua.Address.ToString())
                .OrderBy(s => s, StringComparer.Ordinal);
            return string.Join("|", activeIps);
        }
        catch
        {
            return "unknown";
        }
    }

    public async Task<SteamRouteProbeSummary> ProbeAndRankAsync(CancellationToken cancellationToken = default, bool forceRefresh = false)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string? forcedMode = Environment.GetEnvironmentVariable("STEAMUX_TEST_FORCE_ROUTE_STATE");
        if (forcedMode == "unreachable")
        {
            var simFail = new SteamRouteProbeSummary(0, SeedEndpoints.Length, -1, "", true);
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                _servers = [];
                _lastProbeHadReachable = false;
            }
            finally { _gate.Release(); }
            _lastProbe = simFail;
            _lastProbeUtc = DateTime.UtcNow;
            return simFail;
        }
        if (forcedMode == "slow")
        {
            var simSlow = new SteamRouteProbeSummary(2, SeedEndpoints.Length, 1480, "香港节点 1", true);
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                _servers = CreateSeedRecords().Take(2).ToList();
                _lastProbeHadReachable = true;
                LastServerListRefresh = DateTime.UtcNow;
            }
            finally { _gate.Release(); }
            _lastProbe = simSlow;
            _lastProbeUtc = DateTime.UtcNow;
            return simSlow;
        }

        string netFp = GetActiveNetworkFingerprint();
        if (!forceRefresh &&
            _lastProbe is { ReachableCount: > 0 } cached &&
            netFp.Length > 0 &&
            !string.Equals(netFp, "unknown", StringComparison.Ordinal) &&
            string.Equals(netFp, _lastNetworkFingerprint, StringComparison.Ordinal) &&
            (DateTime.UtcNow - _lastProbeUtc) < TimeSpan.FromSeconds(2))
        {
            return cached;
        }

        var seedTargets = new List<(ServerRecord Record, string Label)>();
        var seenEndpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var seed in SeedEndpoints)
        {
            string ep = $"{seed.Host}:{seed.Port}";
            var rec = ServerRecord.CreateWebSocketServer(ep);
            if (IsReachable(rec) && seenEndpoints.Add(ep))
                seedTargets.Add((rec, seed.RegionLabel));
        }

        // Probe verified low-latency HK/APAC official seed nodes immediately (~85ms on mainland China networks)
        // so blocked api.steampowered.com never stalls login pre-check!
        var seedResults = await Task.WhenAll(
            seedTargets.Select(t => ProbeSingleTlsAsync(t.Record, t.Label, cancellationToken))).ConfigureAwait(false);

        var allResults = seedResults.ToList();
        int initialReachableCount = allResults.Count(r => r.RttMs >= 0);

        // Query Valve's China/HK directory cells only if fewer than 2 seed nodes responded quickly.
        if (initialReachableCount < 2)
        {
            var extraTargets = new List<(ServerRecord Record, string Label)>();
            try
            {
                using var dirCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                dirCts.CancelAfter(TimeSpan.FromMilliseconds(1500));
                using var http = SteamHttpClient.Create(TimeSpan.FromSeconds(2));
                foreach (int cellId in PreferredChinaCells)
                {
                    try
                    {
                        var uri = new Uri($"https://api.steampowered.com/ISteamDirectory/GetCMListForConnect/v1/?format=json&cmtype=websockets&cellid={cellId}&maxcount=8");
                        using var resp = await http.GetAsync(uri, dirCts.Token).ConfigureAwait(false);
                        if (!resp.IsSuccessStatusCode) continue;
                        string json = await resp.Content.ReadAsStringAsync(dirCts.Token).ConfigureAwait(false);
                        using var doc = JsonDocument.Parse(json);
                        if (doc.RootElement.TryGetProperty("response", out var rObj) &&
                            rObj.TryGetProperty("serverlist", out var listEl) &&
                            listEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var item in listEl.EnumerateArray())
                            {
                                if (item.TryGetProperty("endpoint", out var epEl) && epEl.GetString() is { Length: > 3 } ep &&
                                    seenEndpoints.Add(ep))
                                {
                                    var rec = ServerRecord.CreateWebSocketServer(ep);
                                    if (IsReachable(rec))
                                        extraTargets.Add((rec, ClassifyRegionLabel(rec.GetHost())));
                                }
                            }
                        }
                        break;
                    }
                    catch
                    {
                        // Try next cell or rely on verified seed endpoints.
                    }
                }
            }
            catch
            {
                // Directory lookup timed out.
            }

            if (extraTargets.Count > 0)
            {
                var extraResults = await Task.WhenAll(
                    extraTargets.Take(6).Select(t => ProbeSingleTlsAsync(t.Record, t.Label, cancellationToken))).ConfigureAwait(false);
                allResults.AddRange(extraResults);
            }
        }

        var reachable = allResults
            .Where(r => r.RttMs >= 0)
            .OrderBy(r => r.RttMs)
            .ToList();

        int totalProbed = allResults.Count;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Only keep verified reachable nodes in _servers! When all probes fail (offline), empty _servers
            // prevents SteamSignInClient from burning 25 seconds timing out across dead endpoints.
            _servers = reachable.Select(r => r.Record).ToList();
            _lastProbeHadReachable = reachable.Count > 0;
            if (_lastProbeHadReachable)
                LastServerListRefresh = DateTime.UtcNow;
        }
        finally
        {
            _gate.Release();
        }

        SteamRouteProbeSummary summary;
        if (reachable.Count == 0)
        {
            summary = new SteamRouteProbeSummary(0, totalProbed, -1, "", true);
        }
        else
        {
            var best = reachable[0];
            summary = new SteamRouteProbeSummary(
                ReachableCount: reachable.Count,
                TotalProbed: totalProbed,
                BestRttMs: best.RttMs,
                BestEndpointLabel: best.Label,
                IsSlowOrDegraded: best.RttMs > 1200);
        }

        _lastProbe = summary;
        _lastProbeUtc = DateTime.UtcNow;
        _lastNetworkFingerprint = netFp;
        return summary;
    }

    public async Task<IReadOnlyList<ServerRecord>> GetRankedCandidatesAsync(CancellationToken cancellationToken = default)
    {
        var summary = await ProbeAndRankAsync(cancellationToken).ConfigureAwait(false);
        if (summary.AllUnreachable)
            return [];

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _lastProbeHadReachable ? _servers.ToList() : [];
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IEnumerable<ServerRecord>> FetchServerListAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_servers.Count > 0 && (DateTime.UtcNow - LastServerListRefresh) < TimeSpan.FromMinutes(10))
                return _servers;
        }
        finally
        {
            _gate.Release();
        }

        await ProbeAndRankAsync().ConfigureAwait(false);

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_servers.Count == 0)
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                    var directory = SteamConfiguration.Create(builder => builder
                        .WithProtocolTypes(ProtocolTypes.WebSocket)
                        .WithHttpClientFactory(_ => SteamHttpClient.Create(TimeSpan.FromSeconds(4))));
                    Store(await SteamDirectory.LoadAsync(directory, cts.Token).ConfigureAwait(false));
                }
                catch
                {
                    // Fall back to official policy-approved Valve WebSocket seeds when api.steampowered.com is blocked.
                }
                if (_servers.Count == 0)
                    Store(CreateSeedRecords());
                if (_servers.Count == 0)
                    throw new NetworkPolicyException(NetworkPolicyFailure.InvalidDestination);
            }
            return _servers;
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task UpdateServerListAsync(IEnumerable<ServerRecord> endpoints)
    {
        Store(endpoints);
        return Task.CompletedTask;
    }

    private void Store(IEnumerable<ServerRecord> endpoints)
    {
        var valid = endpoints.Where(IsReachable).ToList();
        if (valid.Count > 0)
        {
            _servers = valid;
            LastServerListRefresh = DateTime.UtcNow;
        }
    }

    private static async Task<(ServerRecord Record, string Label, int RttMs)> ProbeSingleTlsAsync(
        ServerRecord record,
        string label,
        CancellationToken outerCt)
    {
        string host = record.GetHost();
        int port = record.GetPort();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
        cts.CancelAfter(TimeSpan.FromMilliseconds(1650));
        var sw = Stopwatch.StartNew();
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
            using var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = host,
            }, cts.Token).ConfigureAwait(false);
            sw.Stop();
            return (record, label, Math.Max(1, (int)sw.ElapsedMilliseconds));
        }
        catch
        {
            return (record, label, -1);
        }
    }

    private static string ClassifyRegionLabel(string host)
    {
        string low = host.ToLowerInvariant();
        if (low.Contains("sha") || low.Contains("pek") || low.Contains("ctu") || low.Contains("can") || low.Contains("pw"))
            return "国内直连节点";
        if (low.Contains("hkg"))
            return "香港直连节点";
        if (low.Contains("tyo"))
            return "东京节点";
        if (low.Contains("sgp"))
            return "新加坡节点";
        return "Steam 官方节点";
    }
}
