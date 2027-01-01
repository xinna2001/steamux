using System.Collections.Concurrent;
using STS2Mobile.Platform;

namespace STS2Mobile.Platform.Tests;

public sealed class InstallProgressTests
{
    [Fact]
    public void TinyIncrementsReachTheUiEvenIfTheTransferThenStalls()
    {
        var clock = new Clock();
        var ui = new Queue<Action>();
        var shown = new List<long>();
        using var progress = new InstallProgress(ui.Enqueue, (done, _) => shown.Add(done), clock);
        progress.Report(0, 10_000);
        ui.Dequeue()();
        progress.Report(1, 10_000);
        clock.Advance(124);
        progress.Report(9, 10_000);
        Assert.Empty(ui);
        clock.Advance(1);
        ui.Dequeue()();
        clock.Advance(500);
        Assert.Empty(ui);
        Assert.Equal([0L, 9L], shown);
    }

    [Fact]
    public void FinalChunkBypassesTheTimerWithoutRepeatingAtCompletion()
    {
        var clock = new Clock();
        var ui = new Queue<Action>();
        var shown = new List<long>();
        using var progress = new InstallProgress(ui.Enqueue, (done, _) => shown.Add(done), clock);
        progress.Report(1, 3);
        ui.Dequeue()();
        progress.Report(2, 3);
        progress.Report(3, 3);
        ui.Dequeue()();
        clock.Advance(125);
        progress.Complete();
        Assert.Empty(ui);
        Assert.Equal([1L, 3L], shown);
    }

    [Fact]
    public void SlowUiReceivesOneLatestSampleForConcurrentOutOfOrderChunks()
    {
        var ui = new ConcurrentQueue<Action>();
        var shown = new List<long>();
        using var progress = new InstallProgress(ui.Enqueue, (done, _) => shown.Add(done));
        Parallel.For(0, 1000, done => progress.Report(done, 1000));
        progress.Report(500, 1000);
        Assert.Single(ui)();
        progress.Report(1000, 1000);
        progress.Complete();
        Assert.Equal([999L, 1000L], shown);
    }

    [Fact]
    public void NextPhaseCannotBeOverwrittenByDeferredWork()
    {
        var ui = new Queue<Action>();
        var shown = new List<long>();
        using var progress = new InstallProgress(ui.Enqueue, (done, _) => shown.Add(done));
        progress.Report(5, 10);
        progress.Report(10, 10);
        progress.Complete();
        Assert.Equal([10L], shown);
        ui.Dequeue()();
        progress.Report(12, 12);
        progress.Complete();
        Assert.Empty(ui);
        Assert.Single(shown);
    }

    [Fact]
    public void CancellationDropsQueuedAndFutureSamples()
    {
        var clock = new Clock();
        var ui = new Queue<Action>();
        var shown = new List<long>();
        var progress = new InstallProgress(ui.Enqueue, (done, _) => shown.Add(done), clock);
        progress.Report(0, 4);
        ui.Dequeue()();
        progress.Report(2, 4);
        progress.Report(4, 4);
        progress.Dispose();
        ui.Dequeue()();
        clock.Advance(200);
        progress.Report(4, 4);
        progress.Complete();
        Assert.Empty(ui);
        Assert.Equal([0L], shown);
    }

    [Fact]
    public void ClosingDoesNotManufactureProgressOrAcceptAChangedTotal()
    {
        var ui = new Queue<Action>();
        var shown = new List<(long, long)>();
        using var progress = new InstallProgress(ui.Enqueue, (done, total) => shown.Add((done, total)));
        progress.Report(2, 10);
        progress.Report(50, 100);
        progress.Report(11, 10);
        progress.Complete();
        Assert.Equal((2L, 10L), Assert.Single(shown));
    }

    [Theory]
    [InlineData(-1, "0.0%")]
    [InlineData(0.0009, "0.1%")]
    [InlineData(0.678, "67.8%")]
    [InlineData(0.99999, "99.9%")]
    [InlineData(1, "100.0%")]
    [InlineData(2, "100.0%")]
    public void PercentOnlyReportsCompletionAtTheEnd(double fraction, string label) =>
        Assert.Equal(label, InstallProgress.FormatPercent(fraction));

    [Fact]
    public void MultiGigabyteSizesRetainSubMegabyteChanges()
    {
        const long LargeFile = 3L << 30;
        Assert.Equal("3072.0 MB", InstallProgress.FormatBytes(LargeFile));
        Assert.Equal("3072.5 MB", InstallProgress.FormatBytes(LargeFile + (1 << 19)));
        Assert.Equal("0 B", InstallProgress.FormatBytes(0));
    }

    // A single one-shot timer, driven by the test without sleeps or thread-pool timing assumptions.
    private sealed class Clock : TimeProvider, ITimer
    {
        private long _now;
        private long? _due;
        private Action? _tick;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _tick = () => callback(state);
            Change(dueTime, period);
            return this;
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            _due = dueTime == Timeout.InfiniteTimeSpan ? null : _now + (long)dueTime.TotalMilliseconds;
            return true;
        }

        public void Advance(int milliseconds)
        {
            _now += milliseconds;
            if (_due is not long due || due > _now) return;
            _due = null;
            _tick!();
        }

        public void Dispose() => _due = null;

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
