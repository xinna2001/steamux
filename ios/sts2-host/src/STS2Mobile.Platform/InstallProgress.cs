using System.Globalization;

namespace STS2Mobile.Platform;

/// <summary>
/// One phase with a fixed total. Workers report verified bytes, and the UI receives the latest
/// high-water mark at most eight times a second, except for the first and last samples.
/// </summary>
public sealed class InstallProgress : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(125);
    private readonly object _gate = new();
    private readonly Action<Action> _post;
    private readonly Action<long, long> _show;
    private readonly TimeProvider _clock;
    private readonly ITimer _timer;
    private long _done = -1, _shown = -1, _total, _lastShown;
    private bool _posted, _waiting, _closed;

    public InstallProgress(Action<Action> post, Action<long, long> show) : this(post, show, TimeProvider.System) { }

    internal InstallProgress(Action<Action> post, Action<long, long> show, TimeProvider clock)
    {
        _post = post;
        _show = show;
        _clock = clock;
        _timer = clock.CreateTimer(OnTimer, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public void Report(long done, long total)
    {
        lock (_gate)
        {
            // Parallel writers can finish invoking their callbacks out of order.
            if (_closed || done <= _done || done > total || (_done >= 0 && total != _total)) return;
            _done = done;
            _total = total;
            if (!QueueNow()) return;
        }
        _post(Flush);
    }

    // Called under the gate. Keep one outstanding UI action even if the main thread is busy.
    private bool QueueNow()
    {
        if (_closed || _posted || _done == _shown) return false;
        if (_shown >= 0 && _done != _total)
        {
            TimeSpan remaining = Interval - _clock.GetElapsedTime(_lastShown);
            if (remaining > TimeSpan.Zero)
            {
                // A final partial batch must still reach the UI if the next chunk stalls.
                if (!_waiting)
                {
                    _waiting = true;
                    _timer.Change(TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds)), Timeout.InfiniteTimeSpan);
                }
                return false;
            }
        }
        _posted = true;
        return true;
    }

    private void OnTimer(object? state)
    {
        lock (_gate)
        {
            _waiting = false;
            if (!QueueNow()) return;
        }
        _post(Flush);
    }

    private void Flush()
    {
        lock (_gate)
        {
            _posted = false;
            if (_closed || _shown == _done) return;
            _lastShown = _clock.GetTimestamp();
            _shown = _done;
            _show(_done, _total);
        }
    }

    /// <summary>Call on the UI thread before changing phase. Never invent missing bytes.</summary>
    public void Complete() => Close(flush: true);

    /// <summary>Cancel the phase, including any UI action still in the queue.</summary>
    public void Dispose() => Close(flush: false);

    private void Close(bool flush)
    {
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
            _timer.Dispose();
            if (flush && _shown != _done) _show(_done, _total);
        }
    }

    // Keep tenths of a megabyte visible on multi-gigabyte installs.
    public static string FormatBytes(long bytes) => bytes < 1L << 20
        ? AppStorage.FormatBytes(bytes)
        : (bytes / (double)(1L << 20)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";

    public static string FormatPercent(double fraction)
    {
        double percent = fraction >= 1 ? 100 : fraction > 0 ? Math.Min(99.9, fraction * 100) : 0;
        return percent.ToString("0.0", CultureInfo.InvariantCulture) + "%";
    }
}
