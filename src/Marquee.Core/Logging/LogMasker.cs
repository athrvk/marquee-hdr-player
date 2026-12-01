using System.Text.RegularExpressions;

namespace Marquee.Core.Logging;

/// <summary>
/// Removes what must not reach a log file: stream ids and query strings in URLs, the user's profile folder,
/// other local paths, and monitor device ids.
/// </summary>
public static partial class LogMasker
{
    private const string Ellipsis = "…";

    [GeneratedRegex(@"https?://[^\s'""<>]+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"^(?:[0-9a-fA-F]{16,}|[A-Za-z0-9_-]{24,})$")]
    private static partial Regex IdSegmentRegex();

    [GeneratedRegex(@"DISPLAY#([^#\s'""]+)#[^\s'""]*")]
    private static partial Regex DisplayRegex();

    // Rooted local path: drive-rooted (<letter>:\...) or UNC (\\server\...). If the path follows a quote character it
    // runs to the matching quote (or end of line); otherwise it runs to the next whitespace, minus trailing punctuation.
    [GeneratedRegex(@"(?<=(?<q>['""]))(?<quoted>(?:[A-Za-z]:\\|\\\\)[^\r\n]*?)(?=\k<q>)|(?<![\w\\])(?<bare>(?:[A-Za-z]:\\|\\\\)\S*)")]
    private static partial Regex LocalPathRegex();

    public static string Mask(string line, string? userProfile)
    {
        if (string.IsNullOrEmpty(line)) return line;

        line = UrlRegex().Replace(line, m => MaskUrl(m.Value));
        line = DisplayRegex().Replace(line, "DISPLAY#$1#" + Ellipsis);
        line = MaskProfile(line, userProfile);
        line = LocalPathRegex().Replace(line, m => MaskLocalPath(m));
        return line;
    }

    private static string MaskUrl(string url)
    {
        var tail = "";
        var q = url.IndexOf('?');
        if (q >= 0)
        {
            url = url[..q];
            tail = "?" + Ellipsis;
        }

        var schemeEnd = url.IndexOf("://", StringComparison.Ordinal) + 3;
        var pathStart = url.IndexOf('/', schemeEnd);
        if (pathStart < 0) return url + tail;

        var segments = url[(pathStart + 1)..].Split('/');
        for (int i = 0; i < segments.Length; i++)
            if (IdSegmentRegex().IsMatch(segments[i])) segments[i] = "<id>";
        return url[..(pathStart + 1)] + string.Join('/', segments) + tail;
    }

    private static string MaskProfile(string line, string? userProfile)
    {
        var profile = userProfile?.TrimEnd('\\', '/');
        if (string.IsNullOrEmpty(profile)) return line;
        return Regex.Replace(line, Regex.Escape(profile) + @"(?=$|[\\/\s'""])", "~", RegexOptions.IgnoreCase);
    }

    private static string MaskLocalPath(Match m)
    {
        var quoted = m.Groups["quoted"];
        if (quoted.Success) return Reduce(quoted.Value);

        var path = m.Groups["bare"].Value;
        var trimmed = path.TrimEnd('.', ',', ';', ':', ')', ']');
        return Reduce(trimmed) + path[trimmed.Length..];
    }

    private static string Reduce(string path)
    {
        var name = path[(path.TrimEnd('\\').LastIndexOf('\\') + 1)..].TrimEnd('\\');
        return Ellipsis + "\\" + name;
    }
}
