using SteamKit2;
using SteamKit2.Discovery;
using STS2Mobile.Steam.Connection;

namespace STS2Mobile.Launcher;

/// <summary>
/// A short-lived, not yet authenticated Steam connection used only while the player signs in.
/// Before any password or credential is transmitted, <see cref="EnsureConnectedAsync"/> probes and steps
/// across official policy-approved Valve WebSocket CM servers so unreachable nodes never stall sign-in.
/// </summary>
internal sealed class SteamSignInClient : IDisposable
{
    private static readonly TimeSpan PerNodeConnectTimeout = TimeSpan.FromSeconds(2.8);
    private static readonly TimeSpan CallbackWait = TimeSpan.FromMilliseconds(80);
    private static readonly TimeSpan PumpStopTimeout = TimeSpan.FromSeconds(2);
    private readonly SteamClient _client = new(SteamClientConfiguration.Create());
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _pump;
    private TaskCompletionSource<bool> _connected = NewSignal();
    private ServerRecord? _activeServer;

    public SteamSignInClient()
    {
        var callbacks = new CallbackManager(_client);
        callbacks.Subscribe<SteamClient.ConnectedCallback>(_ => Volatile.Read(ref _connected).TrySetResult(true));
        callbacks.Subscribe<SteamClient.DisconnectedCallback>(_ => Volatile.Read(ref _connected).TrySetResult(false));
        _pump = Task.Run(() =>
        {
            while (!_stop.IsCancellationRequested) callbacks.RunWaitCallbacks(CallbackWait);
        });
    }

    public SteamClient Client => _client;

    public Task EnsureConnectedAsync(CancellationToken cancellationToken) =>
        EnsureConnectedAsync(null, cancellationToken);

    /// <summary>
    /// Connects to the fastest reachable official Valve CM server, automatically failing over across up to 5
    /// ranked official nodes strictly BEFORE submitting user credentials.
    /// </summary>
    public async Task EnsureConnectedAsync(Action<string>? onRouteProgress, CancellationToken cancellationToken)
    {
        if (_client.IsConnected) return;

        IReadOnlyList<ServerRecord> candidates = await PolicyServerListProvider.Shared
            .GetRankedCandidatesAsync(cancellationToken)
            .ConfigureAwait(false);

        if (_activeServer != null)
        {
            // During post-approval Guard polling, prefer reconnecting to the same server first, then fallback.
            candidates = new[] { _activeServer }
                .Concat(candidates.Where(c => !Equals(c.EndPoint, _activeServer.EndPoint)))
                .ToList();
        }

        if (candidates.Count == 0)
        {
            throw new TimeoutException("连不上 Steam，请检查网络。");
        }

        int maxTries = Math.Min(3, candidates.Count);
        Exception? lastErr = null;

        for (int i = 0; i < maxTries; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ServerRecord target = candidates[i];
            if (i > 0)
            {
                onRouteProgress?.Invoke($"正在自动切换官方备用节点 ({i + 1}/{maxTries})...");
            }

            TaskCompletionSource<bool> signal = NewSignal();
            Volatile.Write(ref _connected, signal);
            try
            {
                _client.Connect(target);
                bool ok = await signal.Task.WaitAsync(PerNodeConnectTimeout, cancellationToken).ConfigureAwait(false);
                if (ok && _client.IsConnected)
                {
                    _activeServer = target;
                    return;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastErr = ex;
            }

            try { _client.Disconnect(); } catch { }
            await Task.Delay(120, cancellationToken).ConfigureAwait(false);
        }

        throw lastErr ?? new TimeoutException("当前网络无法连接任何 Steam 官方节点，请检查网络或开启加速后重试。");
    }

    private static TaskCompletionSource<bool> NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Dispose()
    {
        _stop.Cancel();
        _client.Disconnect();
        try { _pump.Wait(PumpStopTimeout); }
        catch (AggregateException) { }
        _stop.Dispose();
    }
}
