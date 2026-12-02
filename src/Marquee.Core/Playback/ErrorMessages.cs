using System.Text.RegularExpressions;
using Marquee.Core.IO;
using Marquee.Core.Video;

namespace Marquee.Core.Playback;

/// <summary>Turns a source failure's raw detail (exception text, hosts, ports) into one friendly line for the UI.</summary>
public static partial class ErrorMessages
{
    public const string Stalled = "Stream stopped responding";
    public const string Unexpected = "Playback stopped unexpectedly";
    public const string NoSeeking = "Server doesn't support seeking";

    /// <summary>The line for an HLS or DASH stream (thrown as <see cref="Marquee.Core.Video.UnsupportedMediaException"/>, shown verbatim).</summary>
    public const string UnsupportedStreamType = "This stream type isn't supported yet";

    /// <summary>
    /// The line for a local file that is missing, a folder, empty, unreadable or not playable media (<see cref="UnopenableFileException"/>).
    /// </summary>
    public const string CantOpenFile = "Marquee can't open this file";

    [GeneratedRegex(@"\bHTTP (\d{3})\b")]
    private static partial Regex HttpStatus();

    // "stall", "stalled", "stalls", "stalling" as a word: not "install(ed)".
    [GeneratedRegex(@"\bstall(?:ed|s|ing)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Stall();

    /// <summary>Never returns the detail itself: no host:port, no exception type names. Log the raw detail separately.</summary>
    public static string From(string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail)) return Stalled;
        if (detail.Contains("does not support seeking", StringComparison.OrdinalIgnoreCase)) return NoSeeking;
        if (HttpStatus().Match(detail) is { Success: true } http) return $"Server returned an error (HTTP {http.Groups[1].Value})";
        if (detail.Contains("gave up", StringComparison.OrdinalIgnoreCase) ||
            Stall().IsMatch(detail)) return Stalled;
        return Unexpected;
    }

    /// <summary>
    /// The line for a failed open: an unsupported file's own message (written for the user), a source failure's friendly
    /// line (<see cref="From"/>), anything else <see cref="Unexpected"/>. Never a type name: log the exception separately.
    /// </summary>
    public static string ForOpen(Exception ex) => ex switch
    {
        UnsupportedMediaException => ex.Message,
        UnopenableFileException => CantOpenFile,
        SourceFailedException => From(ex.Message),
        _ => Unexpected,
    };
}
