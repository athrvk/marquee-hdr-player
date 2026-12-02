using System.Globalization;

namespace Marquee.Core.Tracks;

/// <summary>English language names ("English", "french") to ISO 639-1 codes, built once from the framework's neutral cultures.</summary>
public static class LanguageNames
{
    private static readonly Lazy<Dictionary<string, string>> Names = new(Build);

    private static Dictionary<string, string> Build()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in CultureInfo.GetCultures(CultureTypes.NeutralCultures))
        {
            var code = c.TwoLetterISOLanguageName;
            if (code.Length != 2) continue;
            var name = c.EnglishName;
            if (string.IsNullOrWhiteSpace(name)) continue;
            map.TryAdd(name, code);
            var paren = name.IndexOf(" (", StringComparison.Ordinal);
            if (paren > 0) map.TryAdd(name[..paren], code);
        }
        return map;
    }

    /// <summary>The 2-letter code for an English language name (case-insensitive), or null when unknown.</summary>
    public static string? ToCode(string word)
    {
        if (string.IsNullOrWhiteSpace(word)) return null;
        return Names.Value.TryGetValue(word.Trim(), out var code) ? code : null;
    }
}
