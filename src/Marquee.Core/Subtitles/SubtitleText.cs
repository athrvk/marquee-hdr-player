using System.Text.RegularExpressions;

namespace Marquee.Core.Subtitles;

/// <summary>
/// The plain-text rule for subtitles (the M3 plan's "Plain-text subtitles"): ASS <c>{…}</c> blocks are stripped; <c>\N</c> and
/// <c>\n</c> become a line break and <c>\h</c> a space; <c>&lt;i&gt;</c>, <c>&lt;b&gt;</c>, <c>&lt;u&gt;</c> and
/// <c>&lt;font …&gt;</c> tags are stripped; runs of whitespace within a line collapse, and empty lines go. At most 2 lines
/// are kept, and a cue that ends up empty is dropped (null).
/// </summary>
public static partial class SubtitleText
{
    /// <summary>The most lines a cue shows.</summary>
    public const int MaxLines = 2;

    [GeneratedRegex(@"\{[^}]*\}")]
    private static partial Regex OverrideBlock();

    [GeneratedRegex(@"</?(?:i|b|u)\s*>|</?font\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StyleTag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    /// <summary>
    /// The plain text of an ASS event's text field or of a plain subtitle text (SRT, WebVTT and mov_text come through FFmpeg's
    /// decoders in ASS form). Lines are separated by <c>\n</c>. Null when nothing is left.
    /// </summary>
    public static string? ToPlain(string assOrText)
    {
        ArgumentNullException.ThrowIfNull(assOrText);
        var text = assOrText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        text = OverrideBlock().Replace(text, "");
        text = text.Replace(@"\N", "\n", StringComparison.Ordinal)
            .Replace(@"\n", "\n", StringComparison.Ordinal)
            .Replace(@"\h", " ", StringComparison.Ordinal);
        text = StyleTag().Replace(text, "");

        var lines = text.Split('\n')
            .Select(line => Whitespace().Replace(line, " ").Trim())
            .Where(line => line.Length > 0)
            .Take(MaxLines)
            .ToArray();
        return lines.Length == 0 ? null : string.Join('\n', lines);
    }
}
