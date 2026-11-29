using System.Net;
using System.Net.Http.Headers;

namespace Marquee.Core.Tests.IO;

/// <summary>One scripted response for <see cref="FakeHttpHandler"/>.</summary>
public sealed record FakeStep
{
    public static FakeStep Ok { get; } = new();

    public static FakeStep Refuse { get; } = new() { RefuseConnection = true };

    public static FakeStep HangHeaders { get; } = new() { NeverSendHeaders = true };

    public static FakeStep IgnoreRange { get; } = new() { IgnoresRange = true };

    public static FakeStep NoLength { get; } = new() { OmitLength = true };

    public static FakeStep StallAfter(long bytes) => new() { StallAfterBytes = bytes };

    public static FakeStep Status(HttpStatusCode code) => new() { StatusCode = code };

    public bool RefuseConnection { get; init; }

    public bool NeverSendHeaders { get; init; }

    public bool IgnoresRange { get; init; }

    public bool OmitLength { get; init; }

    public long? StallAfterBytes { get; init; }

    public HttpStatusCode? StatusCode { get; init; }
}

/// <summary>Serves a byte array over a fake HTTP handler; each request consumes the next scripted step (then behaves normally).</summary>
public sealed class FakeHttpHandler(byte[] data, params FakeStep[] script) : HttpMessageHandler
{
    private readonly Queue<FakeStep> _script = new(script);
    private readonly List<long> _rangeStarts = [];
    private readonly object _gate = new();

    /// <summary>Start offset of the Range header of each request, in order.</summary>
    public IReadOnlyList<long> RangeStarts
    {
        get
        {
            lock (_gate)
            {
                return [.. _rangeStarts];
            }
        }
    }

    public int RequestCount => RangeStarts.Count;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        FakeStep step;
        long start = request.Headers.Range?.Ranges.FirstOrDefault()?.From ?? 0;
        lock (_gate)
        {
            _rangeStarts.Add(start);
            step = _script.Count > 0 ? _script.Dequeue() : FakeStep.Ok;
        }

        if (step.RefuseConnection)
        {
            throw new HttpRequestException("connection refused (fake)");
        }

        if (step.NeverSendHeaders)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
        }

        if (step.StatusCode is { } code)
        {
            return new HttpResponseMessage(code) { Content = new ByteArrayContent([]) };
        }

        bool partial = !step.IgnoresRange;
        long from = partial ? start : 0;
        long remaining = data.Length - from;
        var body = new LimitedStallStream(data, (int)from, step.StallAfterBytes);
        var content = new StreamContent(body);
        if (!step.OmitLength)
        {
            content.Headers.ContentLength = remaining;
        }

        var response = new HttpResponseMessage(partial ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = content };
        if (partial)
        {
            content.Headers.ContentRange = step.OmitLength
                ? new ContentRangeHeaderValue(from, data.Length - 1)
                : new ContentRangeHeaderValue(from, data.Length - 1, data.Length);
        }

        return response;
    }

    /// <summary>Non-seekable stream over a slice of the data that can hang forever after N bytes.</summary>
    private sealed class LimitedStallStream(byte[] data, int offset, long? stallAfter) : Stream
    {
        private int _pos = offset;
        private long _served;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int available = data.Length - _pos;
            if (stallAfter is { } limit)
            {
                long untilStall = limit - _served;
                if (untilStall <= 0)
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                }

                available = (int)Math.Min(available, untilStall);
            }

            int n = Math.Min(buffer.Length, available);
            data.AsMemory(_pos, n).CopyTo(buffer);
            _pos += n;
            _served += n;
            return n;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
