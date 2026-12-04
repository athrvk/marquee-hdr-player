using System.Net;
using System.Net.Http.Headers;

namespace Marquee.Core.Update;

/// <summary>
/// The Debug-only fake feed (the dev update seam): answers the two kinds of URL the update check uses from a folder, and opens
/// no socket. <see cref="GitHubReleaseFeed.LatestUrl"/> serves <c>latest.json</c>; a release asset URL serves the file of that
/// name, whatever the tag. A missing file, a name that isn't a plain file name, or any other URL is a 404.
/// </summary>
public sealed class FolderFeedHandler(string folder) : HttpMessageHandler
{
    private const string DownloadPrefix = "https://github.com/" + GitHubReleaseFeed.Repository + "/releases/download/";

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Answer(request));
    }

    private HttpResponseMessage Answer(HttpRequestMessage request)
    {
        if (request.Method != HttpMethod.Get || request.RequestUri is not { IsAbsoluteUri: true } uri) return NotFound();
        var url = uri.AbsoluteUri;
        if (url == GitHubReleaseFeed.LatestUrl) return File(System.IO.Path.Combine(folder, "latest.json"), "application/json");
        if (url.StartsWith(DownloadPrefix, StringComparison.Ordinal))
        {
            var parts = url[DownloadPrefix.Length..].Split('/');
            if (parts.Length == 2 && parts[0].Length > 0 && IsPlainName(Uri.UnescapeDataString(parts[1])))
                return File(System.IO.Path.Combine(folder, Uri.UnescapeDataString(parts[1])), "application/octet-stream");
        }
        return NotFound();
    }

    private static bool IsPlainName(string name)
        => name.Length > 0 && name != "." && name != ".."
           && name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) < 0
           && name == System.IO.Path.GetFileName(name);

    // Anything that isn't a plain, seekable, regular file (a device name such as NUL, a failure to open) is a 404, never a throw.
    private static HttpResponseMessage File(string path, string contentType)
    {
        FileStream? stream = null;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!stream.CanSeek) { stream.Dispose(); return NotFound(); }
            var content = new StreamContent(stream);
            content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            content.Headers.ContentLength = stream.Length;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }
        catch (Exception)
        {
            stream?.Dispose();
            return NotFound();
        }
    }

    private static HttpResponseMessage NotFound() => new(HttpStatusCode.NotFound);
}
