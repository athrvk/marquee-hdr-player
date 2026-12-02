using Marquee.Core.Tracks;

namespace Marquee.Core.Subtitles;

/// <summary>
/// A subtitle file sitting next to the video. <see cref="Language"/> is the tag as written (lower-cased, <c>_</c> as <c>-</c>),
/// the tag of an OpenSubtitles code (<c>pob</c> is <c>pt-br</c>) or a 2-letter code. <see cref="HasLanguageTag"/>: the name has
/// a language-like tag, recognised or not, so an unknown language is not mistaken for an untagged file (ruling 4).
/// </summary>
public sealed record SidecarFile(
    string Path, string? Language, bool IsForced, bool IsSdh, string Label, long Length, bool HasLanguageTag = false);

/// <summary>Finds <c>&lt;video base name&gt;[.tag…].srt|ass|ssa|vtt</c> files in the video's folder.</summary>
public static partial class SidecarFiles
{
    /// <summary>What every file track's label ends with.</summary>
    private const string FileMark = " · file";

    public const int MaxFiles = 20;
    public const long MaxBytes = 5 * 1024 * 1024;
    public static readonly string[] Extensions = [".srt", ".ass", ".ssa", ".vtt"];

    /// <summary>Pure: matches file names (the folder is the video's) against the video's base name. Sorted by name.</summary>
    public static IReadOnlyList<SidecarFile> Find(string videoPath, IEnumerable<(string Name, long Length)> folder, Action<string>? log = null)
    {
        var dir = System.IO.Path.GetDirectoryName(videoPath) ?? "";
        var baseName = System.IO.Path.GetFileNameWithoutExtension(videoPath);
        var result = new List<SidecarFile>();
        var extra = 0;

        foreach (var (name, length) in folder.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            var ext = System.IO.Path.GetExtension(name);
            if (!Extensions.Contains(ext, StringComparer.OrdinalIgnoreCase)) continue;
            var stem = name[..^ext.Length];
            string[] tags;
            if (string.Equals(stem, baseName, StringComparison.OrdinalIgnoreCase)) tags = [];
            else if (stem.Length > baseName.Length && stem.StartsWith(baseName + ".", StringComparison.OrdinalIgnoreCase))
                tags = stem[(baseName.Length + 1)..].Split('.', StringSplitOptions.RemoveEmptyEntries);
            else continue;

            if (length > MaxBytes) { log?.Invoke($"Subtitle file skipped (over {MaxBytes / (1024 * 1024)} MB): {name}"); continue; }
            if (result.Count >= MaxFiles) { extra++; continue; }
            result.Add(Parse(System.IO.Path.Combine(dir, name), tags, length));
        }

        // Files that would read the same get the file's tail (its name minus "<base name>.") before the file mark.
        var collide = result.GroupBy(f => f.Label, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        for (var i = 0; i < result.Count && collide.Count > 0; i++)
        {
            var f = result[i];
            if (!collide.Contains(f.Label)) continue;
            var fileName = System.IO.Path.GetFileName(f.Path);
            var tail = fileName.Length > baseName.Length + 1 ? fileName[(baseName.Length + 1)..] : fileName;
            var stem = f.Label.EndsWith(FileMark, StringComparison.Ordinal) ? f.Label[..^FileMark.Length] : f.Label;
            result[i] = f with { Label = stem + " · " + tail + FileMark };
        }

        if (extra > 0) log?.Invoke($"Subtitle files: kept {MaxFiles}, ignored {extra} more");
        return result;
    }

    /// <summary>Lists the video's folder (top level only). Any IO error gives an empty list and a log line.</summary>
    public static IReadOnlyList<SidecarFile> FindOnDisk(string videoPath, Action<string>? log = null)
    {
        try
        {
            var dir = System.IO.Path.GetDirectoryName(videoPath);
            if (string.IsNullOrEmpty(dir)) return [];
            var entries = new List<(string, long)>();
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                var name = System.IO.Path.GetFileName(file);
                if (!Extensions.Contains(System.IO.Path.GetExtension(name), StringComparer.OrdinalIgnoreCase)) continue;
                try { entries.Add((name, new FileInfo(file).Length)); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return Find(videoPath, entries, log);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            log?.Invoke($"Subtitle files: can't list the folder ({e.GetType().Name})");
            return [];
        }
    }

    private static SidecarFile Parse(string path, string[] tags, long length)
    {
        string? lang = null;
        bool forced = false, sdh = false, languageTag = false;
        var unknown = new List<string>();

        foreach (var tag in tags)
        {
            var t = tag.ToLowerInvariant();
            if (t == "forced") forced = true;
            else if (t == "sdh" || t == "cc") sdh = true;
            else if (t == "hi" && lang is not null) sdh = true;
            else if (lang is null && IsLanguage(t, out var code)) { lang = code; languageTag = true; }
            else
            {
                if (LanguageLike().IsMatch(t)) languageTag = true;
                unknown.Add(tag);
            }
        }

        var label = lang is null ? "Subtitles" : DisplayName(lang);
        if (forced) label += " (Forced)";
        else if (sdh) label += " (SDH)";
        foreach (var u in unknown) label += " · " + u;
        label += FileMark;
        return new SidecarFile(path, lang, forced, sdh, label, length, languageTag);
    }

    // OpenSubtitles' own codes for Brazilian Portuguese and Simplified/Traditional Chinese.
    private static readonly Dictionary<string, string> OpenSubtitlesCodes = new(StringComparer.Ordinal)
    {
        ["pob"] = "pt-br", ["chs"] = "zh-hans", ["cht"] = "zh-hant",
    };

    /// <summary>
    /// A tag shaped like a language: 2 or 3 letters, optionally with a region or script subtag (<c>pt-BR</c>, <c>zh-Hans</c>,
    /// <c>es-419</c>, also with <c>_</c>). Such a tag marks the file as tagged even when the language isn't recognised.
    /// </summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"^[a-z]{2,3}(?:[-_](?:[a-z]{2}|[a-z]{4}|[0-9]{3}))?$")]
    private static partial System.Text.RegularExpressions.Regex LanguageLike();

    /// <summary>The tag as a language: a 639 code (with its subtags, <c>_</c> as <c>-</c>), an OpenSubtitles code, or an English name.</summary>
    private static bool IsLanguage(string tag, out string? code)
    {
        if (OpenSubtitlesCodes.TryGetValue(tag, out var mapped)) { code = mapped; return true; }
        if (LanguageLike().IsMatch(tag) && LanguageTag.Primary(tag) is not null) { code = tag.Replace('_', '-'); return true; }
        code = LanguageNames.ToCode(tag);
        return code is not null;
    }

    /// <summary>A region or script tag's own name when the framework knows it ("Portuguese (Brazil)"), else the language's.</summary>
    private static string DisplayName(string lang)
    {
        if (lang.Contains('-'))
        {
            try
            {
                var culture = System.Globalization.CultureInfo.GetCultureInfo(lang, predefinedOnly: true);
                if (!string.IsNullOrWhiteSpace(culture.DisplayName)) return culture.DisplayName;
            }
            catch (System.Globalization.CultureNotFoundException) { }
        }
        return LanguageTag.DisplayName(lang);
    }
}
