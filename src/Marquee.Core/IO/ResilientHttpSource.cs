using System.Buffers;
using System.Net;
using System.Net.Http.Headers;

namespace Marquee.Core.IO;

/// <summary>
/// HTTP byte source that never hangs: every connect, header wait and body read is bounded by
/// <see cref="ResilienceOptions.StallTimeout"/>; on a stall or transient error the request is
/// reissued from the current position with a Range header, with backoff, until
/// <see cref="ResilienceOptions.GiveUpAfter"/> of continuous failure has elapsed. All of that time (stall timeouts,
/// backoff delays, the give-up clock) is measured on the injected <see cref="TimeProvider"/>.
/// <para>
/// A 206 that ends where its Content-Range said is a part, not the end: the rest is asked for at once. End of file is
/// reported only at a known total, at the end of a 200 with no length (the whole body), by a 206 that delivered zero
/// bytes while the total is unknown, or by a 416 for a range past the end of a resource whose total is unknown
/// (<c>bytes a-b/*</c>). A 416 for the first request stays fatal.
/// </para>
/// </summary>
public sealed class ResilientHttpSource : IByteSource, ISourceHealth
{
    private sealed class RetryableException(string reason) : Exception(reason);

    private readonly Uri _uri;
    private readonly ResilienceOptions _options;
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly object _interruptGate = new();
    private CancellationTokenSource? _readCts; // the Read in progress, if any (guarded by _interruptGate)

    private HttpResponseMessage? _response;
    private Stream? _body;
    private long _position;
    private long _length = -1;
    private long _responseStart;      // offset the current response's body starts at
    private long _responseEnd = -1;   // offset just past the current 206's Content-Range, or -1 when unknown (or a 200)
    private bool _canSeek = true;
    private bool _probed;
    private bool _eof;
    private HttpResponseInfo? _firstResponse; // set once by the consuming thread; read from any thread via Volatile
    private bool _disposed;
    private SourceState _state = new SourceState.Streaming();
    private SourceFailedException? _failure;
    private long? _failureStart; // _time timestamp of the first failure in the current run of failures, if any
    private int _attempt;
    private long _bytesDelivered; // Interlocked: read from any thread
    private int _retryCount;      // Interlocked: read from any thread

    /// <param name="timeProvider">The clock for stall timeouts, backoff and giving up; <see cref="TimeProvider.System"/> by default.</param>
    public ResilientHttpSource(
        Uri uri, ResilienceOptions options, HttpMessageHandler? handler = null, TimeProvider? timeProvider = null)
    {
        _uri = uri;
        _options = options;
        _time = timeProvider ?? TimeProvider.System;
        _http = handler is null
            ? new HttpClient { Timeout = Timeout.InfiniteTimeSpan }
            : new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>
    /// Raised on the thread that is executing Read/Seek/Length (a thread-pool thread, never the caller's
    /// synchronization context). Handlers must be quick and thread-safe; exceptions they throw are swallowed.
    /// </summary>
    public event Action<SourceState>? StateChanged;

    public long Length
    {
        get
        {
            Probe();
            return _length;
        }
    }

    /// <summary>
    /// What the first successful response said (total length, Content-Disposition file name, media type): null until
    /// there is one, then set once and never changed (a later reconnect or seek does not replace it). Unlike the rest of
    /// the source, safe to read from any thread.
    /// </summary>
    public HttpResponseInfo? FirstResponse => Volatile.Read(ref _firstResponse);

    public bool CanSeek => _canSeek;

    public long Position => _position;

    /// <summary>
    /// Every byte <see cref="Read"/> has returned since construction (a seek never resets it): the stats panel's speed.
    /// Safe to read from any thread.
    /// </summary>
    public long BytesDelivered => Interlocked.Read(ref _bytesDelivered);

    /// <summary>How many <see cref="SourceState.Retrying"/> states have been raised since construction. Safe from any thread.</summary>
    public int RetryCount => Volatile.Read(ref _retryCount);

    public int Read(Span<byte> buffer)
    {
        ThrowIfUnusable();
        if (buffer.IsEmpty)
        {
            return 0;
        }

        int count = buffer.Length;
        byte[] rented = ArrayPool<byte>.Shared.Rent(count);

        // This read's own token: InterruptRead cancels it, and only while this read is in progress.
        var readCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
        lock (_interruptGate)
        {
            _readCts = readCts;
        }

        try
        {
            CancellationToken token = readCts.Token;

            // Task.Run keeps us off any caller SynchronizationContext, so blocking cannot deadlock.
            int n = Task.Run(() => WithRetryAsync(() => ReadOnceAsync(rented, count, token), token)).GetAwaiter().GetResult();
            rented.AsSpan(0, n).CopyTo(buffer);
            Interlocked.Add(ref _bytesDelivered, n);
            return n;
        }
        finally
        {
            // Under the gate, so a late InterruptRead finds no read and cannot touch a disposed token source.
            lock (_interruptGate)
            {
                _readCts = null;
            }

            readCts.Dispose();
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Ends the <see cref="Read"/> in progress (connecting, waiting for headers or body bytes, or waiting out a backoff)
    /// with <see cref="ReadInterruptedException"/>. The half-read response is dropped, so the next Read reissues the
    /// range from the unchanged <see cref="Position"/>. It is not a failure: no Retrying or Failed state, no retry
    /// attempt, and the give-up clock is neither started nor advanced by it (a clock already running because of real
    /// failures keeps running: the server is still down). With no Read in progress it does nothing. Safe from any thread.
    /// </summary>
    public void InterruptRead()
    {
        lock (_interruptGate)
        {
            _readCts?.Cancel();
        }
    }

    public long Seek(long offset)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ThrowIfUnusable();
        if (offset == _position)
        {
            return offset;
        }

        Probe();
        if (!_canSeek)
        {
            throw new SourceFailedException("server does not support seeking");
        }

        CloseConnection();
        _position = offset;
        _eof = false;
        return offset;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _disposeCts.Cancel();
        CloseConnection();
        _http.Dispose();
        _disposeCts.Dispose();
    }

    private void Probe()
    {
        ThrowIfUnusable();
        if (_probed)
        {
            return;
        }

        // Not interruptible: only a Read is (the token is just the dispose token).
        CancellationToken token = _disposeCts.Token;
        Task.Run(() => WithRetryAsync(async () =>
        {
            await EnsureOpenAsync(token).ConfigureAwait(false);
            return 0;
        }, token)).GetAwaiter().GetResult();
    }

    private async Task<int> ReadOnceAsync(byte[] buffer, int count, CancellationToken token)
    {
        if (_eof || (_length >= 0 && _position >= _length))
        {
            return 0;
        }

        while (true)
        {
            await EnsureOpenAsync(token).ConfigureAwait(false);
            if (_eof)
            {
                return 0; // a 416 past the end of a resource whose total is unknown
            }

            using var cts = StallToken(token);
            int n = await _body!.ReadAsync(buffer.AsMemory(0, count), cts.Token).ConfigureAwait(false);
            if (n > 0)
            {
                _position += n;
                return n;
            }

            if (_length >= 0 && _position >= _length)
            {
                _eof = true; // the known total
                return 0;
            }

            // A clean short 206: the body ended exactly where its Content-Range said, after delivering bytes. That is
            // the server chunking the file (with a known total, or "bytes a-b/*" with none), not a failure and not the
            // end: ask for the rest at once (no backoff, no Retrying, no give-up clock). A 206 that delivered nothing
            // never gets here, so this cannot spin.
            if (_position == _responseEnd && _position > _responseStart)
            {
                CloseConnection();
                continue;
            }

            // Short of a known total, or of the part an unknown-total 206 promised after delivering some of it: the
            // connection dropped.
            if (_length >= 0 || (_responseEnd >= 0 && _position > _responseStart))
            {
                throw new RetryableException("connection closed before end of body");
            }

            // The total is unknown: a 206 with zero bytes, or a 200 (whole body, no length) that ended.
            _eof = true;
            return 0;
        }
    }

    private async Task EnsureOpenAsync(CancellationToken token)
    {
        if (_body is not null)
        {
            return;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, _uri);
        request.Headers.Range = new RangeHeaderValue(_position, null);

        // The stall token covers connect + headers: a server that accepts but never answers is a stall.
        HttpResponseMessage response;
        using (var cts = StallToken(token))
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                .ConfigureAwait(false);
        }

        try
        {
            var status = response.StatusCode;
            if (status == HttpStatusCode.PartialContent)
            {
                var range = response.Content.Headers.ContentRange;
                if (range?.From is { } from && from != _position)
                {
                    throw Fail($"server returned unexpected range start {from}");
                }

                long? contentLength = response.Content.Headers.ContentLength;
                if (range is null)
                {
                    _length = contentLength is { } c ? _position + c : -1; // no Content-Range: assume the body runs to the end
                }
                else if (range.Length is { } total)
                {
                    _length = total;
                }
                // else "bytes a-b/*": the total is unknown. Content-Length is this part's, not the file's, so the length
                // stays as it was (unknown, or a total an earlier response gave) and the end of the part is not the end.

                _responseStart = _position;
                _responseEnd = range?.To is { } to ? to + 1 : contentLength is { } n ? _position + n : -1;
            }
            else if (status == HttpStatusCode.OK)
            {
                _canSeek = false;
                if (_position > 0)
                {
                    throw Fail("server does not support seeking");
                }

                _length = response.Content.Headers.ContentLength ?? -1;
                _responseStart = 0;
                _responseEnd = -1; // a 200 is the whole body: ending early is a failure
            }
            else if (status == HttpStatusCode.RequestedRangeNotSatisfiable && _probed && _length < 0 && _position > 0)
            {
                // Asking past the last byte of a resource whose total no response gave: that is the end of the file,
                // not a failure. (A 416 for the first request, or within a known total, stays fatal.)
                response.Dispose();
                _eof = true;
                return;
            }
            else if (status == HttpStatusCode.NotFound || (int)status >= 500)
            {
                throw new RetryableException($"HTTP {(int)status}");
            }
            else
            {
                throw Fail($"HTTP {(int)status}");
            }

            _body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            _response = response;
            _probed = true;
            if (Volatile.Read(ref _firstResponse) is null)
            {
                Volatile.Write(ref _firstResponse, DescribeResponse(response, _length));
            }
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private static HttpResponseInfo DescribeResponse(HttpResponseMessage response, long length)
    {
        string? fileName = null;
        try
        {
            var disposition = response.Content.Headers.ContentDisposition;
            string? raw = disposition?.FileNameStar ?? disposition?.FileName;
            if (raw is not null)
            {
                raw = raw.Trim().Trim('"');
                int slash = raw.LastIndexOfAny(['/', '\\']);
                if (slash >= 0) raw = raw[(slash + 1)..];
                raw = raw.Trim();
                fileName = raw.Length > 0 ? raw : null;
            }
        }
        catch (FormatException)
        {
            // A malformed Content-Disposition is just no file name.
        }

        return new HttpResponseInfo(length, fileName, response.Content.Headers.ContentType?.MediaType);
    }

    /// <param name="token">Cancelled by Dispose, and for a Read also by <see cref="InterruptRead"/>.</param>
    private async Task<T> WithRetryAsync<T>(Func<Task<T>> operation, CancellationToken token)
    {
        while (true)
        {
            string reason;
            try
            {
                T result = await operation().ConfigureAwait(false);
                if (result is int n && n > 0)
                {
                    OnBytesReceived();
                }

                return result;
            }
            catch (OperationCanceledException) when (_disposeCts.IsCancellationRequested)
            {
                throw new ObjectDisposedException(nameof(ResilientHttpSource));
            }
            catch (Exception e) when (IsInterrupt(e, token))
            {
                // Before the stall and I/O cases: a cancelled read can surface as either, and it is neither.
                // The cancelled response is unusable; the next Read reissues the range from the unchanged position.
                CloseConnection();
                throw new ReadInterruptedException();
            }
            catch (RetryableException e)
            {
                reason = e.Message;
            }
            catch (OperationCanceledException)
            {
                reason = $"stalled: no data for {_options.StallTimeout.TotalMilliseconds:0} ms";
            }
            catch (Exception e) when (e is HttpRequestException or IOException)
            {
                reason = e.Message;
            }

            await BackOffAsync(reason, token).ConfigureAwait(false);
        }
    }

    private bool IsInterrupt(Exception e, CancellationToken token) =>
        token.IsCancellationRequested
        && !_disposeCts.IsCancellationRequested
        && e is OperationCanceledException or HttpRequestException or IOException or RetryableException;

    private async Task BackOffAsync(string reason, CancellationToken token)
    {
        CloseConnection();

        _failureStart ??= _time.GetTimestamp();
        TimeSpan remaining = _options.GiveUpAfter - _time.GetElapsedTime(_failureStart.Value);
        if (remaining <= TimeSpan.Zero)
        {
            throw Fail($"gave up after {_options.GiveUpAfter.TotalSeconds:0.###} s: {reason}");
        }

        _attempt++;
        Interlocked.Increment(ref _retryCount);
        SetState(new SourceState.Retrying(_attempt, reason));

        TimeSpan delay = _options.BackoffFor(_attempt);
        if (delay > remaining)
        {
            delay = remaining;
        }

        try
        {
            await Task.Delay(delay, _time, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_disposeCts.IsCancellationRequested)
        {
            throw new ObjectDisposedException(nameof(ResilientHttpSource));
        }
        catch (OperationCanceledException)
        {
            throw new ReadInterruptedException(); // interrupted while waiting to retry (the connection is already closed)
        }
    }

    private void OnBytesReceived()
    {
        _failureStart = null;
        _attempt = 0;
        if (_state is SourceState.Retrying)
        {
            SetState(new SourceState.Streaming());
        }
    }

    private SourceFailedException Fail(string reason)
    {
        _failure = new SourceFailedException(reason);
        SetState(new SourceState.Failed(reason));
        return _failure;
    }

    private void SetState(SourceState state)
    {
        _state = state;
        var handlers = StateChanged;
        if (handlers is null)
        {
            return;
        }

        // Subscribers must never be able to break reading: isolate each one's exceptions.
        foreach (Action<SourceState> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(state);
            }
            catch (Exception)
            {
                // Intentionally swallowed.
            }
        }
    }

    /// <summary>
    /// Bounds one wait for the server (connect + headers, or one body read) by the stall timeout. While the give-up
    /// clock runs, the wait is cut to what is left of <see cref="ResilienceOptions.GiveUpAfter"/>, so giving up is not
    /// delayed by up to a whole stall timeout.
    /// </summary>
    private StallScope StallToken(CancellationToken token)
    {
        TimeSpan timeout = _options.StallTimeout;
        if (_failureStart is { } start)
        {
            TimeSpan left = _options.GiveUpAfter - _time.GetElapsedTime(start);
            if (left < timeout)
            {
                // Never negative: a negative delay means "never" (-1 ms) or is rejected.
                timeout = left > TimeSpan.Zero ? left : TimeSpan.Zero;
            }
        }

        return new StallScope(token, timeout, _time);
    }

    /// <summary>
    /// A token cancelled by <c>token</c> or when <c>timeout</c> elapses on the given clock (a linked token source alone
    /// cannot take a <see cref="TimeProvider"/>, so the timeout has its own source). A zero timeout is cancelled at once.
    /// </summary>
    private sealed class StallScope : IDisposable
    {
        private readonly CancellationTokenSource _timeout;
        private readonly CancellationTokenSource _linked;

        public StallScope(CancellationToken token, TimeSpan timeout, TimeProvider time)
        {
            _timeout = timeout > TimeSpan.Zero ? new CancellationTokenSource(timeout, time) : new CancellationTokenSource();
            if (timeout <= TimeSpan.Zero)
            {
                _timeout.Cancel();
            }

            _linked = CancellationTokenSource.CreateLinkedTokenSource(token, _timeout.Token);
        }

        public CancellationToken Token => _linked.Token;

        public void Dispose()
        {
            _linked.Dispose();
            _timeout.Dispose();
        }
    }

    private void CloseConnection()
    {
        _body = null;
        _response?.Dispose();
        _response = null;
    }

    private void ThrowIfUnusable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_failure is not null)
        {
            throw _failure;
        }
    }
}
