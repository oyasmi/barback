using System.Buffers;
using System.Threading.Channels;
using System.Text;
namespace Barback.Core;

/// <summary>Raw byte capture; bounded memory, one file writer, independent pipe drainer.</summary>
public sealed class LogCollector : IAsyncDisposable
{
    private const int ChunkSize = 16384;
    private readonly record struct LogChunk(byte[] Buffer, int Length);
    private readonly Channel<LogChunk> queue = Channel.CreateBounded<LogChunk>(new BoundedChannelOptions(64) { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly string path;
    private readonly long segmentBytes;
    private readonly int segments;
    private readonly Action<long> loss;
    private readonly LogQuota? globalQuota, runQuota;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task reader;
    private readonly Task writer;
    private long dropped;
    private long notified;
    private bool disposed;
    public long DroppedBytes => Interlocked.Read(ref dropped);
    public LogCollector(Stream input, string path, long segmentBytes, int segments, Action<long> loss, LogQuota? globalQuota = null, LogQuota? runQuota = null)
    {
        this.globalQuota = globalQuota; this.runQuota = runQuota; this.path = path; this.segmentBytes = segmentBytes; this.segments = segments; this.loss = loss;
        // Probe before process creation. Write failure during a run cannot stop pipe draining.
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { }
        writer = WriteAsync(); reader = ReadAsync(input);
    }
    private void Drop(long count)
    {
        var total = Interlocked.Add(ref dropped, count);
        if (Interlocked.CompareExchange(ref notified, total, 0) == 0) loss(total);
    }
    private async Task ReadAsync(Stream stream)
    {
        byte[]? rented = null;
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                rented ??= ArrayPool<byte>.Shared.Rent(ChunkSize);
                var n = await stream.ReadAsync(rented.AsMemory(0, ChunkSize), lifetime.Token).ConfigureAwait(false);
                if (n == 0) break;
                if (queue.Writer.TryWrite(new(rented, n))) rented = null; // ownership transferred to writer
                else Drop(n); // reuse buffer without allocating when disk cannot keep up
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
            queue.Writer.TryComplete();
            await stream.DisposeAsync().ConfigureAwait(false);
        }
    }
    private FileStream Open(out long currentLength)
    {
        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.Asynchronous);
        currentLength = stream.Length;
        return stream;
    }
    private void Rotate()
    {
        if (segments == 0) { DeleteSegment(path); return; }
        DeleteSegment(path + "." + segments);
        for (int i = segments - 1; i >= 1; i--) if (File.Exists(path + "." + i)) File.Move(path + "." + i, path + "." + (i + 1), true);
        if (File.Exists(path)) File.Move(path, path + ".1", true);
    }
    private void ReleaseReservation(long bytes) { globalQuota?.Release(bytes); runQuota?.Release(bytes); }
    private void DeleteSegment(string file)
    {
        // Deleting a rotated segment frees global disk quota, but must not refund the per-run
        // output limit (Oneshot 50 MiB is a cumulative cap per run, design.md §7).
        if (!File.Exists(file)) return; long bytes = new FileInfo(file).Length; File.Delete(file); globalQuota?.Release(bytes);
    }
    private enum ReserveResult { Ok, RunLimit, GlobalLimit }
    /// <summary>The global budget is only reported as pressured by the caller once it knows rotating its own segments cannot help.</summary>
    private ReserveResult Reserve(long bytes)
    {
        if (globalQuota?.TryReserve(bytes, reportPressure: false) == false) return ReserveResult.GlobalLimit;
        if (runQuota?.TryReserve(bytes, reportPressure: false) == false) { globalQuota?.Release(bytes); return ReserveResult.RunLimit; }
        return ReserveResult.Ok;
    }
    private static async Task AppendGapAsync(string gapsPath, string line)
    {
        using var stream = new FileStream(gapsPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
        await stream.WriteAsync(Encoding.UTF8.GetBytes(line)).ConfigureAwait(false);
    }
    private async Task WriteAsync()
    {
        FileStream? output = null; long segmentWritten = 0; long retryAt = 0; long marked = 0; bool runLimited = false; // retry uses the monotonic tick count: a clock change must not stall recovery
        try
        {
            await foreach (var chunk in queue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                try
                {
                    if (runLimited || Environment.TickCount64 < retryAt) { Drop(chunk.Length); continue; }
                    bool reserved = false;
                    try
                    {
                        output ??= Open(out segmentWritten);
                        if (segmentWritten + chunk.Length > segmentBytes)
                        {
                            await output.DisposeAsync().ConfigureAwait(false); output = null;
                            Rotate();
                            output = Open(out segmentWritten);
                        }
                        var reservation = Reserve(chunk.Length);
                        if (reservation == ReserveResult.GlobalLimit)
                        {
                            // Free this stream's own rotated segments first, oldest first.
                            for (int segment = segments; segment >= 1 && reservation == ReserveResult.GlobalLimit; segment--)
                            {
                                var old = path + "." + segment;
                                if (!File.Exists(old)) continue;
                                DeleteSegment(old); reservation = Reserve(chunk.Length);
                            }
                            if (reservation == ReserveResult.GlobalLimit)
                            {
                                // Nothing of ours left to free: ask for maintenance and drop this chunk; later chunks retry.
                                globalQuota?.ReportPressure(); Drop(chunk.Length); continue;
                            }
                        }
                        if (reservation == ReserveResult.RunLimit)
                        {
                            // One-shot history is truncated, not rotated: stop writing and leave a single marker.
                            runLimited = true; Drop(chunk.Length);
                            try { await AppendGapAsync(path + ".gaps", $"{DateTimeOffset.UtcNow:O} run-output-limit reached at {runQuota?.UsedBytes}\n").ConfigureAwait(false); }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                            continue;
                        }
                        reserved = true;
                        if (DroppedBytes > marked)
                        {
                            // Separate sidecar preserves arbitrary byte encodings in business output.
                            var gapsPath = path + ".gaps";
                            if (File.Exists(gapsPath) && new FileInfo(gapsPath).Length > 65536) File.Delete(gapsPath);
                            await AppendGapAsync(gapsPath, $"{DateTimeOffset.UtcNow:O} dropped-total={DroppedBytes}\n").ConfigureAwait(false);
                            marked = DroppedBytes;
                        }
                        await output.WriteAsync(chunk.Buffer.AsMemory(0, chunk.Length)).ConfigureAwait(false);
                        segmentWritten += chunk.Length;
                        // Flush user-space buffer to OS page cache once a burst drains so quiet services' output is immediately visible to LogView.
                        if (!queue.Reader.TryPeek(out _)) await output.FlushAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        if (reserved) ReleaseReservation(chunk.Length);
                        Drop(chunk.Length);
                        if (output is not null) { try { await output.DisposeAsync().ConfigureAwait(false); } catch (IOException) { } output = null; segmentWritten = 0; }
                        retryAt = Environment.TickCount64 + 30_000;
                    }
                }
                finally { ArrayPool<byte>.Shared.Return(chunk.Buffer); }
            }
        }
        finally { if (output is not null) await output.DisposeAsync().ConfigureAwait(false); }
    }
    public async ValueTask DisposeAsync()
    {
        if (disposed) return; disposed = true;
        // Usually EOF after Job cleanup; cancellation also bounds inherited-output-handle faults.
        if (await Task.WhenAny(reader, Task.Delay(1000)).ConfigureAwait(false) != reader) lifetime.Cancel();
        await reader.ConfigureAwait(false); await writer.ConfigureAwait(false); lifetime.Dispose();
    }
}
public sealed class IncrementalLogDecoder
{
    static IncrementalLogDecoder() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    private readonly Encoding encoding;
    private readonly Decoder decoder;
    private readonly Encoding? fallbackEncoding;
    private readonly Decoder? fallbackDecoder;
    private char[] buffer = [];
    private byte[] scratch = [];
    private readonly byte[] pending = new byte[4];
    private int pendingLength;
    private bool lineIsFallback;
    public IncrementalLogDecoder(int codePage, int? fallbackCodePage = null)
    {
        encoding = Encoding.GetEncoding(codePage);
        decoder = encoding.GetDecoder();
        if (codePage == 65001 && fallbackCodePage is int fb && fb > 0 && fb != 65001)
        {
            try
            {
                fallbackEncoding = Encoding.GetEncoding(fb);
                fallbackDecoder = fallbackEncoding.GetDecoder();
            }
            catch (ArgumentException) { }
            catch (NotSupportedException) { }
        }
    }
    public string Decode(ReadOnlySpan<byte> bytes, bool flush = false)
    {
        if (bytes.IsEmpty && !flush && pendingLength == 0) return "";
        if (fallbackDecoder is null)
        {
            if (bytes.IsEmpty && !flush) return "";
            int needed = encoding.GetMaxCharCount(bytes.Length) + 8;
            if (buffer.Length < needed) buffer = new char[needed];
            decoder.Convert(bytes, buffer, flush, out _, out var used, out _);
            return used == 0 ? "" : new string(buffer, 0, used);
        }
        ReadOnlySpan<byte> input;
        if (pendingLength > 0)
        {
            int total = pendingLength + bytes.Length;
            if (scratch.Length < total) scratch = new byte[total];
            pending.AsSpan(0, pendingLength).CopyTo(scratch);
            bytes.CopyTo(scratch.AsSpan(pendingLength));
            pendingLength = 0;
            input = scratch.AsSpan(0, total);
        }
        else input = bytes;
        if (input.IsEmpty && !flush) return "";
        var output = new StringBuilder(input.Length);
        int pos = 0;
        while (pos < input.Length || (flush && pos == input.Length && lineIsFallback))
        {
            if (pos >= input.Length)
            {
                DecodeFallback(ReadOnlySpan<byte>.Empty, flush: true, output);
                lineIsFallback = false;
                fallbackDecoder.Reset();
                break;
            }
            int nl = input[pos..].IndexOf((byte)'\n');
            bool endsLine = nl >= 0;
            int segLen = endsLine ? nl + 1 : input.Length - pos;
            var segment = input.Slice(pos, segLen);
            pos += segLen;
            bool isFinal = endsLine || flush;
            if (lineIsFallback)
            {
                DecodeFallbackLine(segment, endsLine, isFinal, output);
                if (isFinal) { lineIsFallback = false; fallbackDecoder.Reset(); }
                continue;
            }
            int needed = Math.Max(segment.Length * 2, fallbackEncoding!.GetMaxCharCount(segment.Length)) + 8;
            if (buffer.Length < needed) buffer = new char[needed];
            var status = System.Text.Unicode.Utf8.ToUtf16(segment, buffer, out int bytesRead, out int charsWritten, replaceInvalidSequences: false, isFinalBlock: isFinal);
            if (status == OperationStatus.Done)
            {
                if (charsWritten > 0) output.Append(buffer, 0, charsWritten);
            }
            else if (status == OperationStatus.NeedMoreData)
            {
                if (charsWritten > 0) output.Append(buffer, 0, charsWritten);
                int rem = segment.Length - bytesRead;
                segment.Slice(bytesRead, rem).CopyTo(pending);
                pendingLength = rem;
            }
            else
            {
                // Invalid UTF-8 anywhere in this line: decode the whole segment with the fallback code page so
                // DBCS bytes that happen to form a valid UTF-8 prefix (e.g. GBK "一" = D2 BB) are not corrupted.
                DecodeFallbackLine(segment, endsLine, isFinal, output);
                if (!isFinal) lineIsFallback = true;
                else fallbackDecoder.Reset();
            }
        }
        return output.ToString();
    }
    private void DecodeFallbackLine(ReadOnlySpan<byte> segment, bool endsLine, bool flush, StringBuilder output)
    {
        if (!endsLine) { DecodeFallback(segment, flush, output); return; }
        // Never let a dangling DBCS lead byte consume the line terminator (CR/LF) during fallback decoding.
        bool crlf = segment.Length >= 2 && segment[^2] == (byte)'\r';
        var body = segment[..^(crlf ? 2 : 1)];
        if (!body.IsEmpty || flush) DecodeFallback(body, flush: true, output);
        output.Append(crlf ? "\r\n" : "\n");
    }
    private void DecodeFallback(ReadOnlySpan<byte> segment, bool flush, StringBuilder output)
    {
        int needed = fallbackEncoding!.GetMaxCharCount(segment.Length) + 8;
        if (buffer.Length < needed) buffer = new char[needed];
        fallbackDecoder!.Convert(segment, buffer, flush, out _, out int used, out _);
        if (used > 0) output.Append(buffer, 0, used);
    }
}
