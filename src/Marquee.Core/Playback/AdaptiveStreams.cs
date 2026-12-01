namespace Marquee.Core.Playback;

/// <summary>Spots HLS and DASH streams, which Marquee doesn't play yet (a playlist is not a media file).</summary>
public static class AdaptiveStreams
{
    private static readonly string[] MediaTypes =
    [
        "application/vnd.apple.mpegurl",
        "application/x-mpegurl",
        "audio/mpegurl",
        "application/dash+xml",
    ];

    /// <summary>
    /// True when the URL's path ends in <c>.m3u8</c> or <c>.mpd</c> (query ignored, case-insensitive), or the media type
    /// is an HLS or DASH one.
    /// </summary>
    public static bool IsAdaptive(string location, string? mediaType)
    {
        if (!string.IsNullOrWhiteSpace(mediaType))
        {
            string bare = mediaType.Split(';')[0].Trim();
            if (MediaTypes.Contains(bare, StringComparer.OrdinalIgnoreCase)) return true;
        }

        if (string.IsNullOrWhiteSpace(location)) return false;
        string path = location;
        int cut = path.IndexOfAny(['?', '#']);
        if (cut >= 0) path = path[..cut];
        return path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase);
    }
}
