using System.Net;
using System.Text;

namespace Marquee.Core.Tests.Update;

/// <summary>
/// A scripted <see cref="HttpMessageHandler"/> for the update tests: each URL answers with what the test scripted, an unscripted URL
/// answers 404, and nothing reaches a network. Bodies are never buffered here: a stream is handed out as is.
/// </summary>
public sealed class FakeGitHub : HttpMessageHandler
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _script = [];
    private readonly List<HttpRequestMessage> _requests = [];
    private readonly TaskCompletionSource _pending = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public IReadOnlyList<HttpRequestMessage> Requests
    {
        get { lock (_gate) return _requests.ToArray(); }
    }

    /// <summary>Completes once a <see cref="Hang"/> URL has been requested (inside <c>SendAsync</c>, with the token in hand).</summary>
    public Task RequestPending => _pending.Task;

    public int Count(string url)
    {
        lock (_gate) return _requests.Count(r => r.RequestUri!.AbsoluteUri == url);
    }

    public void Respond(string url, int status, string body) => Respond(url, status, Encoding.UTF8.GetBytes(body));

    public void Respond(string url, int status, byte[] body) => Set(url, (_, _) => Task.FromResult(
        new HttpResponseMessage((HttpStatusCode)status) { Content = new ByteArrayContent(body) }));

    /// <summary>A 200 whose body is <paramref name="body"/>, read as the caller reads it (declared <paramref name="contentLength"/>).</summary>
    public void RespondStream(string url, Stream body, long contentLength) => Set(url, (_, _) =>
    {
        var content = new StreamContent(body);
        content.Headers.ContentLength = contentLength;
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
    });

    public void Redirect(string url, int status, string location) => Set(url, (_, _) =>
    {
        var response = new HttpResponseMessage((HttpStatusCode)status);
        response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return Task.FromResult(response);
    });

    /// <summary>Never answers: waits on the caller's token only.</summary>
    public void Hang(string url) => Set(url, async (_, token) =>
    {
        _pending.TrySetResult();
        await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
        throw new InvalidOperationException("unreachable");
    });

    private void Set(string url, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer)
    {
        lock (_gate) _script[url] = answer;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? answer;
        lock (_gate)
        {
            _requests.Add(request);
            _script.TryGetValue(request.RequestUri!.AbsoluteUri, out answer);
        }
        return answer is null ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)) : answer(request, cancellationToken);
    }
}

/// <summary>
/// A read-only stream the test feeds by hand. The scripted chunks are served first (split across reads when the caller's buffer is
/// smaller; keep chunks small). A read that finds none of them left is a pending read: it is numbered 1, 2, ... in order, completes
/// <see cref="ReadPending"/>, and waits (or returns at once if a chunk was already released) until the test calls
/// <see cref="Release"/> (that read returns the chunk) or <see cref="End"/> (it returns 0, now and for every later read).
/// </summary>
public sealed class SignalStream(params byte[][] chunks) : Stream
{
    private readonly object _gate = new();
    private readonly Queue<byte[]> _scripted = new(chunks);
    private readonly Queue<byte[]> _released = new();
    private readonly List<TaskCompletionSource> _pending = [];
    private int _pendingReads;
    private bool _ended;
    private TaskCompletionSource? _wake;

    /// <summary>Completes when the <paramref name="n"/>-th pending read (1-based) has started waiting.</summary>
    public Task ReadPending(int n)
    {
        lock (_gate) return PendingSource(n).Task;
    }

    /// <summary>The next pending read returns <paramref name="chunk"/> (split if the buffer is smaller).</summary>
    public void Release(byte[] chunk)
    {
        lock (_gate)
        {
            _released.Enqueue(chunk);
            _wake?.TrySetResult();
        }
    }

    /// <summary>Every pending and later read returns 0.</summary>
    public void End()
    {
        lock (_gate)
        {
            _ended = true;
            _wake?.TrySetResult();
        }
    }

    private TaskCompletionSource PendingSource(int n)
    {
        while (_pending.Count < n) _pending.Add(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        return _pending[n - 1];
    }

    private static int Take(Queue<byte[]> queue, Memory<byte> buffer)
    {
        var head = queue.Peek();
        var n = Math.Min(head.Length, buffer.Length);
        head.AsMemory(0, n).CopyTo(buffer);
        queue.Dequeue();
        if (n < head.Length)
        {
            // Put the rest back at the front.
            var rest = head[n..];
            var tail = queue.ToArray();
            queue.Clear();
            queue.Enqueue(rest);
            foreach (var t in tail) queue.Enqueue(t);
        }
        return n;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_scripted.Count > 0) return Take(_scripted, buffer);
            PendingSource(++_pendingReads).TrySetResult();
        }
        while (true)
        {
            TaskCompletionSource wake;
            lock (_gate)
            {
                if (_released.Count > 0) return Take(_released, buffer);
                if (_ended) return 0;
                wake = _wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            using var registration = cancellationToken.Register(() => wake.TrySetCanceled(cancellationToken));
            await wake.Task.ConfigureAwait(false);
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count)
        => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
