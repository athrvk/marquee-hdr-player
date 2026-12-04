namespace Marquee.Core.Update;

/// <summary>
/// The update check's HTTP plumbing. The client has no timeout of its own: every timeout runs on the injected
/// <see cref="TimeProvider"/> (a request that never answers is cut by the caller's token, never by <see cref="HttpClient.Timeout"/>).
/// The handler never follows redirects and keeps no cookies, so a redirect is only ever followed by the downloader itself
/// (https only, at most 5), and the feed reads a 3xx as a failure.
/// </summary>
public static class UpdateHttp
{
    /// <summary>A client over <paramref name="handler"/>, which the caller owns (it is not disposed with the client).</summary>
    public static HttpClient CreateClient(HttpMessageHandler handler)
        => new(handler, disposeHandler: false) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

    /// <summary>The real handler: no automatic redirects, no cookies.</summary>
    public static HttpMessageHandler CreateHandler()
        => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false };
}
