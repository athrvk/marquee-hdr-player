using System.Text;
using System.Text.RegularExpressions;

namespace Marquee.Core.Update;

/// <summary>
/// The release's <c>SHA256SUMS</c> file: one <c>&lt;64 hex&gt; [ *]&lt;name&gt;</c> line per file (the text and binary forms of
/// <c>sha256sum</c>), LF or CRLF, blank lines skipped. A duplicate name, a malformed line or a file over <see cref="MaxBytes"/>
/// rejects the whole file.
/// </summary>
public static partial class Sha256Sums
{
    public const int MaxBytes = 65_536;

    [GeneratedRegex(@"^([0-9a-fA-F]{64}) [ *]?(.+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex Line();

    /// <summary>Parses <paramref name="text"/>. The values are lowercase hex; on failure <paramref name="sums"/> is empty.</summary>
    public static bool TryParse(string text, out IReadOnlyDictionary<string, string> sums, out string? error)
    {
        sums = new Dictionary<string, string>();
        if (Encoding.UTF8.GetByteCount(text) > MaxBytes)
        {
            error = $"over {MaxBytes} bytes";
            return false;
        }

        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        var lineNo = 0;
        foreach (var raw in text.Split('\n'))
        {
            lineNo++;
            var line = raw.EndsWith('\r') ? raw[..^1] : raw;
            if (line.Length == 0) continue;
            var m = Line().Match(line);
            if (!m.Success)
            {
                error = $"line {lineNo} is not a SHA-256 entry";
                return false;
            }
            if (string.IsNullOrWhiteSpace(m.Groups[2].Value))
            {
                error = $"line {lineNo} has no file name";
                return false;
            }
            if (!found.TryAdd(m.Groups[2].Value, m.Groups[1].Value.ToLowerInvariant()))
            {
                error = $"line {lineNo} repeats a file name";
                return false;
            }
        }
        sums = found;
        error = null;
        return true;
    }
}
