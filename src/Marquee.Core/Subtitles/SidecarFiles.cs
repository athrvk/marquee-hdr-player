using Marquee.Core.Tracks;

namespace Marquee.Core.Subtitles;

/// <summary>A subtitle file sitting next to the video. <see cref="Language"/> is the tag as written (lower-cased) or a 2-letter code.</summary>
public sealed record SidecarFile(string Path, string? Language, bool IsForced, bool IsSdh, string Label, long Length);

/// <summary>Finds <c>&lt;video base name&gt;[.tag…].srt|ass|ssa|vtt</c> files in the video's folder.</summary>
public static class SidecarFiles
{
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
        bool forced = false, sdh = false;
        var unknown = new List<string>();

        foreach (var tag in tags)
        {
            var t = tag.ToLowerInvariant();
            if (t == "forced") forced = true;
            else if (t == "sdh" || t == "cc") sdh = true;
            else if (t == "hi" && lang is not null) sdh = true;
            else if (lang is null && IsLanguage(t, out var code)) lang = code;
            else unknown.Add(tag);
        }

        var label = lang is null ? "Subtitles" : LanguageTag.DisplayName(lang);
        if (forced) label += " (Forced)";
        else if (sdh) label += " (SDH)";
        foreach (var u in unknown) label += " · " + u;
        label += " · file";
        return new SidecarFile(path, lang, forced, sdh, label, length);
    }

    private static bool IsLanguage(string tag, out string? code)
    {
        if ((tag.Length == 2 || tag.Length == 3) && LanguageTag.Primary(tag) is not null) { code = tag; return true; }
        code = LanguageNames.ToCode(tag);
        return code is not null;
    }
}
