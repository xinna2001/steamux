using STS2Mobile.Steam.Depot;

namespace STS2Mobile.Steam.Tests;

public sealed class DepotTransferRateTests
{
    private sealed class Clock : TimeProvider
    {
        public override long TimestampFrequency => 1000;
        public long Now { get; set; }
        public override long GetTimestamp() => Now;
    }

    [Fact]
    public void ConcurrentCompletionsAreSampledOnceAndExpireAfterAStall()
    {
        var clock = new Clock();
        var rate = new DepotTransferRate(clock);
        Assert.Equal(0, rate.BytesPerSecond);
        rate.Begin();
        clock.Now = 100;
        Parallel.For(0, 100, _ => rate.Record(1000));
        Assert.Equal(0, rate.BytesPerSecond);
        clock.Now = 500;
        Assert.Equal(200_000, rate.BytesPerSecond);
        clock.Now = 1000;
        Assert.Equal(100_000, rate.BytesPerSecond);
        clock.Now = 4100;
        Assert.Equal(0, rate.BytesPerSecond);
    }

    [Fact]
    public void EstimateUsesRecentChunksAndDoesNotRestartForEachFile()
    {
        var clock = new Clock();
        var rate = new DepotTransferRate(clock);
        rate.Begin();
        clock.Now = 1000;
        rate.Record(100_000);
        for (int second = 2; second <= 5; second++)
        {
            rate.Begin();
            clock.Now = second * 1000;
            rate.Record(200);
        }
        Assert.Equal(200, rate.BytesPerSecond);
    }

    [Fact]
    public void ALongFirstTransferDoesNotLookLikeAFourSecondBurst()
    {
        var clock = new Clock();
        var rate = new DepotTransferRate(clock);
        rate.Begin();
        clock.Now = 10_000;
        rate.Record(5000);
        Assert.Equal(500, rate.BytesPerSecond);
    }

    [Fact]
    public void MissingCompressedLengthIsNotReplacedWithInflatedSize()
    {
        var clock = new Clock();
        var rate = new DepotTransferRate(clock);
        rate.Begin();
        clock.Now = 1000;
        rate.Record(0);
        Assert.Equal(0, rate.BytesPerSecond);
    }

    [Fact]
    public async Task ActualDownloaderCountsOnlySuccessfullyFetchedCompressedChunks()
    {
        string folder = Directory.CreateTempSubdirectory("depot-rate-").FullName;
        try
        {
            string path = Path.Combine(folder, "file.bin");
            byte[] content = Enumerable.Repeat((byte)17, 4000).ToArray();
            var chunks = new FakeChunks(content, 1000);
            var file = new DepotFile(chunks.File(), path, null);
            File.WriteAllBytes(path + DepotDownload.PartialSuffix, content[..2000]);
            var clock = new Clock();
            var rate = new DepotTransferRate(clock);
            chunks.FailWith = (_, attempt) => attempt == 1 ? new IOException("retry") : null;
            var download = new DepotDownload(chunks.Source, [file], workers: 2, delay: (_, _) => Task.CompletedTask, transferRate: rate);
            var result = await download.RunAsync(CancellationToken.None);
            clock.Now = 1000;
            Assert.Equal(2, result.ReusedChunks);
            Assert.Equal(2, result.DownloadedChunks);
            Assert.Equal(4, chunks.Reads.Count);
            Assert.Equal(1000, rate.BytesPerSecond); // Two 500-byte compressed chunks, no local bytes or retries.
            Assert.Equal(content, File.ReadAllBytes(path));

            var local = new DepotTransferRate(clock);
            result = await new DepotDownload(chunks.Source, [file], transferRate: local).RunAsync(CancellationToken.None);
            clock.Now = 2000;
            Assert.Equal(1, result.ReusedFiles);
            Assert.Equal(0, local.BytesPerSecond);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
