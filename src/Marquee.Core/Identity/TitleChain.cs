using System.Text.Json;

namespace Marquee.Core.Identity;

/// <summary>Which step of the title chain gave the file name (see <see cref="TitleChain.PickWithStep"/>).</summary>
public enum TitleStep { None, LocalFile, StremioStats, Url, ContentDisposition, ContainerTitle }

/// <summary>
/// Where a playing item's file name comes from. Steps 1-2 are local and fast
/// (<see cref="LocalFileNameAsync"/>): a local path's file name, Stremio's local server
/// <c>stats.json</c> <c>streamName</c> (the only field ever read), or the URL's last segment.
/// Steps 3-4 (Content-Disposition, container title) arrive later from the stream and are merged by <see cref="Pick"/>.
/// </summary>
public sealed class TitleChain(TimeProvider clock, HttpMessageHandler? handler = null, Action<string>? log = null)
{
    /// <summary>The whole budget for naming the file from stats.json, covering every attempt.</summary>
    public static readonly TimeSpan StatsTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The wait between stats.json attempts while Stremio has not yet named the stream.</summary>
    public static readonly TimeSpan StatsRetryInterval = TimeSpan.FromSeconds(1);

    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".mov", ".avi", ".webm", ".ts", ".m2ts", ".mts", ".wmv", ".mpg", ".mpeg", ".flv", ".ogv", ".3gp",
    };

    private readonly HttpClient _http = handler is null
        ? new HttpClient { Timeout = Timeout.InfiniteTimeSpan }
        : new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>
    /// Chain steps 1-2: a local path gives its file name; a Stremio local-server URL gives its
    /// <c>streamName</c>; any other URL gives its decoded last segment when it has a media extension. Never throws.
    /// </summary>
    public async Task<string?> LocalFileNameAsync(string location, CancellationToken ct = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(location)) return null;
            if (!IsHttpUrl(location))
            {
                var local = Path.GetFileName(location);
                return string.IsNullOrWhiteSpace(local) ? null : local;
            }

            var stats = StatsUrl(location);
            if (stats is not null)
            {
                var name = await ReadStreamNameAsync(stats, ct).ConfigureAwait(false);
                if (name is not null) return name;
            }

            return UrlFileName(location);
        }
        catch (Exception ex)
        {
            log?.Invoke($"title chain: {ex.GetType().Name}");
            return null;
        }
    }

    /// <summary>
    /// <c>http://127.0.0.1:11470/{id}/{fileIdx}/stats.json</c>, only for exactly that host and port and a
    /// two-segment path with a numeric <c>fileIdx</c>; otherwise null.
    /// </summary>
    public static Uri? StatsUrl(string location)
    {
        if (!Uri.TryCreate(location, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp || uri.Host != "127.0.0.1" || uri.Port != 11470) return null;
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || parts[0].Length == 0) return null;
        if (parts[1].Length == 0 || !parts[1].All(char.IsAsciiDigit)) return null;
        return new Uri($"http://127.0.0.1:11470/{parts[0]}/{parts[1]}/stats.json");
    }

    /// <summary>The URL's last path segment, percent-decoded, only when it carries a media extension.</summary>
    public static string? UrlFileName(string location)
    {
        if (!Uri.TryCreate(location, UriKind.Absolute, out var uri)) return null;
        var segment = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        if (segment is null) return null;
        var decoded = Uri.UnescapeDataString(segment);
        return MediaExtensions.Contains(Path.GetExtension(decoded)) ? decoded : null;
    }

    /// <summary>The first non-blank of the local name (steps 1-2), Content-Disposition name (3), container title (4).</summary>
    public static string? Pick(string? localName, string? contentDispositionName, string? containerTitle)
    {
        foreach (var candidate in new[] { localName, contentDispositionName, containerTitle })
        {
            if (!string.IsNullOrWhiteSpace(candidate)) return candidate;
        }

        return null;
    }

    /// <summary>
    /// <see cref="Pick"/>, also naming the chain step the name came from (for the log): a local path's
    /// <see cref="TitleStep.LocalFile"/>, Stremio's <see cref="TitleStep.StremioStats"/>, the <see cref="TitleStep.Url"/>'s
    /// last segment, then <see cref="TitleStep.ContentDisposition"/> and <see cref="TitleStep.ContainerTitle"/>;
    /// <see cref="TitleStep.None"/> with a null name when every step is blank.
    /// </summary>
    public static (string? Name, TitleStep Step) PickWithStep(
        string location, string? localName, string? contentDispositionName, string? containerTitle)
    {
        if (!string.IsNullOrWhiteSpace(localName))
        {
            var step = !IsHttpUrl(location) ? TitleStep.LocalFile
                : StatsUrl(location) is not null ? TitleStep.StremioStats
                : TitleStep.Url;
            return (localName, step);
        }

        if (!string.IsNullOrWhiteSpace(contentDispositionName)) return (contentDispositionName, TitleStep.ContentDisposition);
        if (!string.IsNullOrWhiteSpace(containerTitle)) return (containerTitle, TitleStep.ContainerTitle);
        return (null, TitleStep.None);
    }

    /// <summary>The words for a step in the log: "local file", "stremio stats", "url", "content-disposition", "container title", "none".</summary>
    public static string Describe(TitleStep step) => step switch
    {
        TitleStep.LocalFile => "local file",
        TitleStep.StremioStats => "stremio stats",
        TitleStep.Url => "url",
        TitleStep.ContentDisposition => "content-disposition",
        TitleStep.ContainerTitle => "container title",
        _ => "none",
    };

    private static bool IsHttpUrl(string location) =>
        Uri.TryCreate(location, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>
    /// Asks stats.json until it gives a usable <c>streamName</c> (a cold stream is unnamed until Stremio has the torrent
    /// metadata), waiting <see cref="StatsRetryInterval"/> between attempts, within the <see cref="StatsTimeout"/> budget.
    /// Null when the budget runs out or the caller cancels.
    /// </summary>
    private async Task<string?> ReadStreamNameAsync(Uri stats, CancellationToken ct)
    {
        using var timeout = new CancellationTokenSource(StatsTimeout, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            var logged = false;
            while (true)
            {
                var name = await TryReadStreamNameAsync(stats, linked.Token, logFailure: !logged, () => logged = true).ConfigureAwait(false);
                if (name is not null) return name;
                await Task.Delay(StatsRetryInterval, clock, linked.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>One stats.json request: the file part of <c>streamName</c>, or null for any answer without a usable one.</summary>
    private async Task<string?> TryReadStreamNameAsync(Uri stats, CancellationToken token, bool logFailure, Action failed)
    {
        try
        {
            using var response = await _http.GetAsync(stats, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            await using var body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(body, cancellationToken: token).ConfigureAwait(false);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("streamName", out var prop)
                || prop.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var raw = prop.GetString();
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var file = raw[(raw.LastIndexOfAny(['/', '\\']) + 1)..].Trim();
            return file.Length == 0 ? null : file;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException)
        {
            // Logged once per item: the first failed attempt only.
            if (logFailure) log?.Invoke($"title chain: stats request failed ({ex.GetType().Name})");
            failed();
            return null;
        }
    }
}
