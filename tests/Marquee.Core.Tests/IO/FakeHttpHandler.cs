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

/// <summary>
/// Serves a byte array (e.g. a media file's bytes) over a fake HTTP handler with Range support; each request consumes
/// the next scripted step (then behaves normally). The handler-wide behaviours (<see cref="MaxResponseBytes"/>,
/// <see cref="PauseAt"/>, <see cref="DieAt"/>) apply to every request. Their offsets fire only when a response body
/// crosses the offset from below, so a read that starts past it (e.g. a demuxer probing the file's tail) doesn't.
/// </summary>
public sealed class FakeHttpHandler(byte[] data, params FakeStep[] script) : HttpMessageHandler
{
    private readonly byte[] _data = data;
    private readonly Queue<FakeStep> _script = new(script);
    private readonly List<long> _rangeStarts = [];
    private readonly object _gate = new();
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _pauseTriggered;
    private bool _dead;
    private int _hangs;
    private int _pauseWaits;

    /// <summary>Caps every 206 response at this many bytes: a clean short 206 whose Content-Range ends early.</summary>
    public long? MaxResponseBytes { get; init; }

    /// <summary>
    /// Every 206 says <c>Content-Range: bytes a-b/*</c> (the total unknown) while still sending the part's
    /// Content-Length, as some streaming servers do.
    /// </summary>
    public bool UnknownTotal { get; init; }

    /// <summary>
    /// When a body first reaches this offset, the server stops responding until the test calls <see cref="Release"/>,
    /// like a suspended process: the body in flight and every new request's headers hang until then (or until the
    /// client cancels). Held by a signal, never by a clock, so how long it lasts is up to the test, not the machine.
    /// </summary>
    public long? PauseAt { get; init; }

    /// <summary>When a body reaches this offset the server dies: that connection is reset, every later request refused.</summary>
    public long? DieAt { get; init; }

    /// <summary>Content-Disposition header sent on every 200/206 response (null: none).</summary>
    public string? ContentDisposition { get; init; }

    /// <summary>Content-Type sent on every 200/206 response (null: none).</summary>
    public string? MediaType { get; init; }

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

    /// <summary>Whether a body has reached <see cref="PauseAt"/> (the pause began; it holds until <see cref="Release"/>).</summary>
    public bool PauseTriggered
    {
        get
        {
            lock (_gate)
            {
                return _pauseTriggered;
            }
        }
    }

    /// <summary>Whether <see cref="Release"/> was called.</summary>
    public bool Released => _released.Task.IsCompleted;

    /// <summary>
    /// How many times a request's headers or a body read has started waiting on the pause, counted just before it
    /// waits: a deterministic "the client is now blocked on the paused server" signal (separate from
    /// <see cref="HangsEntered"/>, which counts the scripted hangs that never end).
    /// </summary>
    public int PauseWaitsEntered => Volatile.Read(ref _pauseWaits);

    /// <summary>Ends the <see cref="PauseAt"/> pause: everything waiting on it goes on, and nothing waits on it again.</summary>
    public void Release() => _released.TrySetResult();

    /// <summary>
    /// How many times a request has started hanging for good (headers never sent, or a body stalled), counted just
    /// before it waits: a deterministic "the client is now blocked on the server" signal.
    /// </summary>
    public int HangsEntered => Volatile.Read(ref _hangs);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        FakeStep step;
        bool dead;
        long start = request.Headers.Range?.Ranges.FirstOrDefault()?.From ?? 0;
        lock (_gate)
        {
            _rangeStarts.Add(start);
            step = _script.Count > 0 ? _script.Dequeue() : FakeStep.Ok;
            dead = _dead;
        }

        if (dead || step.RefuseConnection)
        {
            throw new HttpRequestException("connection refused (fake)");
        }

        await WaitWhilePausedAsync(cancellationToken).ConfigureAwait(false);

        if (step.NeverSendHeaders)
        {
            Interlocked.Increment(ref _hangs);
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
        }

        if (step.StatusCode is { } code)
        {
            return new HttpResponseMessage(code) { Content = new ByteArrayContent([]) };
        }

        bool partial = !step.IgnoresRange;
        if (partial && start >= _data.Length)
        {
            // A range that starts at or past the end: 416 with the total, as a real server answers.
            var unsatisfiable = new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable) { Content = new ByteArrayContent([]) };
            unsatisfiable.Content.Headers.ContentRange = new ContentRangeHeaderValue(_data.Length);
            return unsatisfiable;
        }

        long from = partial ? start : 0;
        long remaining = _data.Length - from;
        if (partial && MaxResponseBytes is { } cap)
        {
            remaining = Math.Min(remaining, cap);
        }

        var body = new LimitedStallStream(this, (int)from, (int)(from + remaining), step.StallAfterBytes);
        var content = new StreamContent(body);
        if (!step.OmitLength)
        {
            content.Headers.ContentLength = remaining;
        }

        if (MediaType is { } mediaType)
        {
            content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        }

        if (ContentDisposition is { } disposition)
        {
            content.Headers.TryAddWithoutValidation("Content-Disposition", disposition);
        }

        var response = new HttpResponseMessage(partial ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = content };
        if (partial)
        {
            content.Headers.ContentRange = step.OmitLength || UnknownTotal
                ? new ContentRangeHeaderValue(from, from + remaining - 1)
                : new ContentRangeHeaderValue(from, from + remaining - 1, _data.Length);
        }

        return response;
    }

    private async Task WaitWhilePausedAsync(CancellationToken cancellationToken)
    {
        bool paused;
        lock (_gate)
        {
            paused = _pauseTriggered && !_released.Task.IsCompleted;
        }

        if (paused)
        {
            Interlocked.Increment(ref _pauseWaits);
            await _released.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Non-seekable stream over <c>[offset, end)</c> of the data that can hang forever after N bytes, and that applies
    /// the handler's pause and death offsets.
    /// </summary>
    private sealed class LimitedStallStream(FakeHttpHandler owner, int offset, int end, long? stallAfter) : Stream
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
            int available = end - _pos;
            if (stallAfter is { } limit)
            {
                long untilStall = limit - _served;
                if (untilStall <= 0)
                {
                    Interlocked.Increment(ref owner._hangs);
                    await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                }

                available = (int)Math.Min(available, untilStall);
            }

            await owner.WaitWhilePausedAsync(cancellationToken).ConfigureAwait(false);

            long? pauseAt;
            long? dieAt = owner.DieAt;
            lock (owner._gate)
            {
                if (owner._dead)
                {
                    throw new IOException("connection reset (fake)");
                }

                pauseAt = owner._pauseTriggered ? null : owner.PauseAt;
            }

            // Stop exactly at a trigger offset ahead of us, so the trigger fires as the body reaches it.
            if (pauseAt is { } p && _pos < p)
            {
                available = (int)Math.Min(available, p - _pos);
            }

            if (dieAt is { } d && _pos < d)
            {
                available = (int)Math.Min(available, d - _pos);
            }

            int n = Math.Min(buffer.Length, available);
            int before = _pos;
            owner._data.AsMemory(_pos, n).CopyTo(buffer);
            _pos += n;
            _served += n;

            lock (owner._gate)
            {
                if (pauseAt is { } pause && before < pause && _pos >= pause && !owner._pauseTriggered)
                {
                    owner._pauseTriggered = true;
                }

                if (dieAt is { } die && before < die && _pos >= die)
                {
                    owner._dead = true;
                }
            }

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
