using System.Threading.Channels;
using Barback.Core;

namespace Barback.Core.Tests;

public class LogCollectorTests
{
    [Fact]
    public async Task RotationKeepsBoundedSegmentsWithoutChangingRawBytes()
    {
        var root = TempDir();
        try
        {
            var data = Enumerable.Repeat((byte)0xFE, 4 * 16384).ToArray();
            var file = Path.Combine(root, "stdout.log");
            await using (var collector = new LogCollector(new MemoryStream(data), file, 16384, 2, _ => { })) { }
            var files = Directory.GetFiles(root, "*.log*").Where(f => !f.EndsWith(".gaps")).ToArray();
            Assert.Equal(3, files.Length);
            foreach (var path in files)
            {
                Assert.Equal(16384, new FileInfo(path).Length);
                Assert.All(await File.ReadAllBytesAsync(path), b => Assert.Equal(0xFE, b));
            }
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task QuotaRejectsAdditionalBytesAndRetainsRawEvidence()
    {
        var root = TempDir();
        try
        {
            var quota = new LogQuota(16384);
            var file = Path.Combine(root, "stdout.log");
            var collector = new LogCollector(new MemoryStream(new byte[65536]), file, 65536, 1, _ => { }, quota);
            await collector.DisposeAsync();
            Assert.Equal(16384, new FileInfo(file).Length);
            Assert.Equal(16384, quota.UsedBytes);
            Assert.Equal(49152, collector.DroppedBytes);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task LargeOutputIsDrainedWithBoundedQueueAndVisibleLoss()
    {
        var root = TempDir();
        try
        {
            bool signaled = false;
            var collector = new LogCollector(new MemoryStream(new byte[8 * 1024 * 1024]), Path.Combine(root, "stdout.log"), 1024 * 1024, 1, _ => signaled = true);
            await collector.DisposeAsync();
            Assert.True(collector.DroppedBytes > 0);
            Assert.True(signaled);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ServiceWithoutRunLimitKeepsRotatingPastFiftyMiBAndNeverStopsWriting()
    {
        var root = TempDir();
        try
        {
            var file = Path.Combine(root, "stdout.log");
            var data = new byte[60 * 1024 * 1024];
            for (int i = 0; i < data.Length; i += 1024 * 1024) Array.Fill(data, (byte)(i / (1024 * 1024) + 1), i, 1024 * 1024);
            var input = new ThrottledStream(data);
            var collector = new LogCollector(input, file, 1024 * 1024, 2, _ => { }, new LogQuota(1024L * 1024 * 1024));
            await WaitAsync(() => input.Eof, 30);
            await collector.DisposeAsync();
            Assert.Equal(3, Directory.GetFiles(root, "stdout.log*").Count(f => !f.EndsWith(".gaps")));
            Assert.Equal(0, collector.DroppedBytes);
            Assert.Equal((byte)60, (await File.ReadAllBytesAsync(file))[^1]);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task OneShotRunLimitTruncatesOnceAndMarksGaps()
    {
        var root = TempDir();
        try
        {
            var file = Path.Combine(root, "stdout.log");
            var run = new LogQuota(32768);
            var input = new ThrottledStream(new byte[65536]);
            var collector = new LogCollector(input, file, 1024 * 1024, 3, _ => { }, new LogQuota(1024L * 1024 * 1024), run);
            await WaitAsync(() => input.Eof);
            await collector.DisposeAsync();
            Assert.Equal(32768, new FileInfo(file).Length);
            Assert.Equal(32768, collector.DroppedBytes);
            var gaps = await File.ReadAllLinesAsync(file + ".gaps");
            Assert.Single(gaps);
            Assert.Contains("run-output-limit reached at 32768", gaps[0]);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task OneShotRunLimitIsNotBypassedBySegmentRotation()
    {
        var root = TempDir();
        try
        {
            var file = Path.Combine(root, "stdout.log");
            // Segment capacity across active + 2 rotated segments is 48 KiB (3 x 16 KiB chunks),
            // smaller than the 64 KiB (4 x 16 KiB) run cap; rotating out .2 must free global quota
            // without refunding runQuota, so the 5th chunk hits the run output limit.
            var global = new LogQuota(1024L * 1024 * 1024);
            var run = new LogQuota(65536);
            var input = new ThrottledStream(new byte[81920]);
            var collector = new LogCollector(input, file, 16384, 2, _ => { }, global, run);
            await WaitAsync(() => input.Eof);
            await collector.DisposeAsync();
            Assert.Equal(65536, run.UsedBytes);
            Assert.Equal(16384, collector.DroppedBytes);
            Assert.True(global.UsedBytes <= 49152);
            var gaps = await File.ReadAllLinesAsync(file + ".gaps");
            Assert.Single(gaps);
            Assert.Contains("run-output-limit reached at 65536", gaps[0]);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task GlobalLimitWithNothingToRotateDropsRaisesPressureAndRecoversAfterRelease()
    {
        var root = TempDir();
        try
        {
            long now = 0;
            var global = new LogQuota(16384, tickSource: () => now);
            int pressure = 0;
            global.Pressure += () => pressure++;
            var file = Path.Combine(root, "stdout.log");
            var input = new GatedStream();
            var collector = new LogCollector(input, file, 1024 * 1024, 1, _ => { }, global);
            await input.PushAsync(new byte[16384]);
            await input.PushAsync(new byte[16384]);
            await WaitAsync(() => collector.DroppedBytes == 16384);
            Assert.Equal(1, pressure);
            global.Release(16384);
            await input.PushAsync(new byte[16384]);
            input.Complete();
            await collector.DisposeAsync();
            Assert.Equal(32768, new FileInfo(file).Length);
            Assert.Equal(16384, collector.DroppedBytes);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task SmallWriteFlushesImmediatelySoReaderSeesQuietServiceOutput()
    {
        var root = TempDir();
        try
        {
            var file = Path.Combine(root, "stdout.log");
            var input = new GatedStream();
            await using var collector = new LogCollector(input, file, 1024 * 1024, 1, _ => { });
            var banner = System.Text.Encoding.UTF8.GetBytes("Listening on http://127.0.0.1:3000\n");
            await input.PushAsync(banner);
            await WaitAsync(() => new FileInfo(file).Length == banner.Length);
            input.Complete();
        }
        finally { Directory.Delete(root, true); }
    }

    private static string TempDir()
    {
        var root = Path.Combine(Path.GetTempPath(), "barback-log-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        return root;
    }

    private static async Task WaitAsync(Func<bool> condition, int seconds = 5)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException();
            await Task.Delay(10);
        }
    }

    private sealed class GatedStream : Stream
    {
        private readonly Channel<byte[]> chunks = Channel.CreateUnbounded<byte[]>();
        private byte[] current = [];
        private int offset;
        public async Task PushAsync(byte[] data)
        {
            await chunks.Writer.WriteAsync(data);
            await Task.Delay(100);
        }
        public void Complete() => chunks.Writer.TryComplete();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (offset >= current.Length)
            {
                if (!await chunks.Reader.WaitToReadAsync(token)) return 0;
                current = await chunks.Reader.ReadAsync(token);
                offset = 0;
            }
            var n = Math.Min(buffer.Length, current.Length - offset);
            current.AsMemory(offset, n).CopyTo(buffer);
            offset += n;
            return n;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class ThrottledStream(byte[] data) : Stream
    {
        private int position, reads;
        public bool Eof { get; private set; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (position >= data.Length) { Eof = true; return 0; }
            if (++reads % 2 == 0) await Task.Delay(1, token);
            else await Task.Yield();
            var n = Math.Min(buffer.Length, data.Length - position);
            data.AsMemory(position, n).CopyTo(buffer);
            position += n;
            return n;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
