using System.Collections.Concurrent;
using System.Net;
using System.Text;

namespace Marquee.Core.Tests.Identity;

/// <summary>
/// A small scripted HTTP handler: per-URL status and body, a request log, and an optional
/// "hang until cancelled" per URL that raises <see cref="Entered"/> when the request arrives.
/// </summary>
public sealed class StubHttpHandler : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, (HttpStatusCode Status, string Body)> _responses = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _hangs = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _requests = new();
    private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Every requested absolute URL, in order.</summary>
    public IReadOnlyList<string> Requests => [.. _requests];

    /// <summary>Completes when a request reaches a URL set to hang.</summary>
    public Task Entered => _entered.Task;

    /// <summary>Answers a GET for <paramref name="url"/> with the status and body (a 404 when never set).</summary>
    public StubHttpHandler Respond(string url, int status, string body)
    {
        _responses[url] = ((HttpStatusCode)status, body);
        return this;
    }

    /// <summary>Makes a GET for <paramref name="url"/> wait until its request is cancelled.</summary>
    public StubHttpHandler Hang(string url)
    {
        _hangs[url] = true;
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.AbsoluteUri;
        _requests.Enqueue(url);
        if (_hangs.ContainsKey(url))
        {
            _entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
        }

        var (status, body) = _responses.TryGetValue(url, out var r) ? r : (HttpStatusCode.NotFound, "");
        return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
