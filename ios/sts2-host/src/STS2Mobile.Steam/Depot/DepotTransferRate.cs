namespace STS2Mobile.Steam.Depot;

/// <summary>
/// Estimates recent CDN payload throughput from completed chunks. SteamKit exposes a whole
/// decompressed chunk, so count its checked compressed length once, excluding retries, local
/// reuse and protocol overhead. Use a fresh meter for each download.
/// </summary>
public sealed class DepotTransferRate
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan Resolution = TimeSpan.FromMilliseconds(250);
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private readonly Queue<(long Time, long Bytes)> _samples = new();
    private (long Time, long Bytes) _baseline;
    private long _lastSample, _lastChunk, _bytes;
    private bool _started;

    public DepotTransferRate() : this(TimeProvider.System) { }

    internal DepotTransferRate(TimeProvider clock) => _clock = clock;

    // Start at the first batch of missing chunks, after the initial scan for reusable files.
    internal void Begin()
    {
        lock (_gate)
        {
            if (_started) return;
            _started = true;
            _lastSample = _clock.GetTimestamp();
            _baseline = (_lastSample, 0);
        }
    }

    internal void Record(uint compressedBytes)
    {
        if (compressedBytes == 0) return;
        lock (_gate)
        {
            _bytes += compressedBytes;
            _lastChunk = _clock.GetTimestamp();
            if (_clock.GetElapsedTime(_lastSample, _lastChunk) < Resolution) return;
            _lastSample = _lastChunk;
            _samples.Enqueue((_lastSample, _bytes));
            Trim(_lastSample);
        }
    }

    // Keep one reference point at or before the window start so a slow chunk's full
    // transfer time still counts. At most one snapshot per 250 ms, regardless of worker count.
    private void Trim(long now)
    {
        while (_samples.TryPeek(out var sample) && _clock.GetElapsedTime(sample.Time, now) >= Window)
            _baseline = _samples.Dequeue();
    }

    /// <summary>Approximate compressed bytes per second, or zero before sampling and after a stall.</summary>
    public long BytesPerSecond
    {
        get
        {
            lock (_gate)
            {
                if (_bytes == 0) return 0;
                long now = _clock.GetTimestamp();
                if (_clock.GetElapsedTime(_lastChunk, now) >= Window) return 0;
                Trim(now);
                TimeSpan elapsed = _clock.GetElapsedTime(_baseline.Time, now);
                return elapsed < Resolution ? 0 : (long)((_bytes - _baseline.Bytes) / elapsed.TotalSeconds);
            }
        }
    }
}
