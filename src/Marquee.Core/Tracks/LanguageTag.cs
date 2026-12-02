using System.Globalization;

namespace Marquee.Core.Tracks;

/// <summary>
/// Language tags compared on their ISO 639 primary language. Two-letter (639-1), three-letter terminology (639-2/T)
/// and three-letter bibliographic (639-2/B) codes all name the same language.
/// </summary>
public static class LanguageTag
{
    // 639-2/B codes that differ from the 639-2/T code that CultureInfo knows.
    private static readonly Dictionary<string, string> Bibliographic = new(StringComparer.Ordinal)
    {
        ["alb"] = "sq", ["arm"] = "hy", ["baq"] = "eu", ["bur"] = "my", ["chi"] = "zh", ["cze"] = "cs", ["dut"] = "nl",
        ["fre"] = "fr", ["geo"] = "ka", ["ger"] = "de", ["gre"] = "el", ["ice"] = "is", ["mac"] = "mk", ["mao"] = "mi",
        ["may"] = "ms", ["per"] = "fa", ["rum"] = "ro", ["slo"] = "sk", ["tib"] = "bo", ["wel"] = "cy",
        // Norwegian: the Bokmål, Nynorsk and macrolanguage codes, for when the culture list lacks them.
        ["nob"] = "nb", ["nno"] = "nn", ["nor"] = "no",
    };

    private static readonly Lazy<(HashSet<string> TwoLetter, Dictionary<string, string> ThreeToTwo)> Cultures = new(BuildCultures);

    private static (HashSet<string>, Dictionary<string, string>) BuildCultures()
    {
        var two = new HashSet<string>(StringComparer.Ordinal);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var c in CultureInfo.GetCultures(CultureTypes.NeutralCultures))
        {
            var t = c.TwoLetterISOLanguageName;
            if (t.Length != 2) continue;
            two.Add(t);
            var three = c.ThreeLetterISOLanguageName;
            if (three.Length == 3) map.TryAdd(three, t);
        }
        return (two, map);
    }

    /// <summary>The 2-letter lower-case primary language, or null for "und", empty or unknown tags.</summary>
    public static string? Primary(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var s = tag.Trim();
        var cut = s.IndexOfAny(['-', '_']);
        if (cut >= 0) s = s[..cut];
        s = s.ToLowerInvariant();
        if (s == "und" || s == "zxx" || s == "mul" || s == "mis") return null;

        var (two, threeToTwo) = Cultures.Value;
        if (s.Length == 2) return two.Contains(s) ? s : null;
        if (s.Length != 3) return null;
        if (Bibliographic.TryGetValue(s, out var b)) return b;
        return threeToTwo.TryGetValue(s, out var t) ? t : null;
    }

    public static bool Same(string? a, string? b)
    {
        var pa = Primary(a);
        var pb = Primary(b);
        if (pa is null || pb is null) return false;
        return pa == pb || (IsNorwegian(pa) && IsNorwegian(pb));
    }

    // Norwegian is written as Bokmål (nb), Nynorsk (nn) or the macrolanguage (no), and files carry any of them.
    private static bool IsNorwegian(string primary) => primary is "nb" or "nn" or "no";

    /// <summary>The language's name in the display language, or "Unknown".</summary>
    public static string DisplayName(string? tag)
    {
        var p = Primary(tag);
        if (p is null) return "Unknown";
        try
        {
            var name = CultureInfo.GetCultureInfo(p).DisplayName;
            return string.IsNullOrWhiteSpace(name) ? "Unknown" : name;
        }
        catch (CultureNotFoundException)
        {
            return "Unknown";
        }
    }
}
