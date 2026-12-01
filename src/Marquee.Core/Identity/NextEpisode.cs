using System.Text.RegularExpressions;
using Marquee.Core.Launch;

namespace Marquee.Core.Identity;

/// <summary>The file chosen as the next episode, with its season and first episode number.</summary>
public sealed record NextEpisodeFile(string FileName, int Season, int Episode);

/// <summary>
/// Finds the next episode of the same show among the files of one folder. It offers a file only when that file is clearly
/// the next one: the same show, the smallest later episode, and exactly one file for it.
/// </summary>
public static partial class NextEpisode
{
    [GeneratedRegex(@"[._\s\-\[\]\(\)\{\}]+")]
    private static partial Regex Separators();

    public static NextEpisodeFile? Find(string currentFileName, IEnumerable<string> folderFileNames)
    {
        var current = ReleaseName.Parse(currentFileName ?? "");
        if (!current.IsSeries || current.Season is not int curSeason || current.Episodes.Count == 0) return null;

        var show = CinemetaClient.Normalize(current.Title);
        var curEpisode = current.Episodes.Max();
        var candidates = new List<NextEpisodeFile>();

        foreach (var name in folderFileNames)
        {
            if (string.IsNullOrEmpty(name) || string.Equals(name, currentFileName, StringComparison.OrdinalIgnoreCase)) continue;
            if (!IsVideo(name) || IsSample(name)) continue;

            var info = ReleaseName.Parse(name);
            if (!info.IsSeries || info.Season is not int season || info.Episodes.Count == 0) continue;
            if (CinemetaClient.Normalize(info.Title) != show) continue;
            if (info.Year is int y && current.Year is int cy && y != cy) continue;

            var episode = info.Episodes[0];
            if (season < curSeason || (season == curSeason && episode <= curEpisode)) continue;
            candidates.Add(new NextEpisodeFile(name, season, episode));
        }

        if (candidates.Count == 0) return null;
        var best = candidates.MinBy(c => (c.Season, c.Episode))!;
        var ties = candidates.Count(c => c.Season == best.Season && c.Episode == best.Episode);
        return ties == 1 ? best : null;
    }

    /// <summary>Lists the video's folder (top level only) and returns the full path of the next episode, or null.</summary>
    public static string? FindOnDisk(string videoPath, Action<string>? log = null)
    {
        try
        {
            var dir = Path.GetDirectoryName(videoPath);
            if (string.IsNullOrEmpty(dir)) return null;
            var names = Directory.EnumerateFiles(dir).Select(Path.GetFileName).OfType<string>().ToList();
            var next = Find(Path.GetFileName(videoPath), names);
            return next is null ? null : Path.Combine(dir, next.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            log?.Invoke($"next episode lookup failed: {ex.GetType().Name}");
            return null;
        }
    }

    private static bool IsVideo(string name) =>
        RegistrationEntries.VideoTypes.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    private static bool IsSample(string name) =>
        Separators().Split(Path.GetFileNameWithoutExtension(name))
            .Any(t => t.Equals("sample", StringComparison.OrdinalIgnoreCase));
}
