using System.Text.RegularExpressions;

namespace Marquee.Core.Identity;

/// <summary>What a release file name says: the title, the year, the season and episodes, and any edition tags.</summary>
public sealed record ReleaseInfo(
    string Title, int? Year, int? Season, IReadOnlyList<int> Episodes, IReadOnlyList<string> Editions)
{
    public bool IsSeries => Season is not null;
}

/// <summary>Parses a release file name (or a container title) into <see cref="ReleaseInfo"/>. Pure, never throws.</summary>
public static partial class ReleaseName
{
    private static readonly string[] MediaExtensions = [".mkv", ".mp4", ".m4v", ".mov", ".avi", ".ts", ".m2ts", ".webm"];

    private static readonly HashSet<string> Quality = new(StringComparer.OrdinalIgnoreCase)
    {
        "2160p", "1080p", "720p", "480p", "4K", "UHD", "WEB", "WEB-DL", "WEBDL", "WEBRip", "BluRay", "BDRip", "HDTV",
        "DVDRip", "REMUX", "HDR", "HDR10", "HDR10+", "DV", "HEVC", "x265", "x264", "H264", "H265", "DDP5", "DDP7",
        "DD5", "DD2", "Atmos", "TrueHD", "DTS", "DTS-HD", "AAC", "AAC2", "AAC5", "10bit", "PROPER", "REPACK",
    };

    private static readonly HashSet<string> EditionWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "Extended", "Unrated", "Remastered", "IMAX", "Theatrical",
    };

    [GeneratedRegex(@"^S([0-9]{1,2})((?:-?E[0-9]{1,3})+)$", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonEpisode();

    [GeneratedRegex(@"^([0-9]{1,2})x([0-9]{1,3})$", RegexOptions.IgnoreCase)]
    private static partial Regex NxN();

    [GeneratedRegex(@"E([0-9]{1,3})", RegexOptions.IgnoreCase)]
    private static partial Regex EpisodeNumber();

    [GeneratedRegex(@"[._\s\[\]\(\)\{\}]+")]
    private static partial Regex Separators();

    public static ReleaseInfo Parse(string fileName)
    {
        var name = (fileName ?? "").Trim();
        foreach (var ext in MediaExtensions)
        {
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^ext.Length];
                break;
            }
        }

        var tokens = Separators().Split(name).Where(t => t.Length > 0).ToList();

        int? season = null;
        var episodes = new List<int>();
        var editions = new List<string>();
        var firstMarker = tokens.Count;

        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            var se = SeasonEpisode().Match(t);
            var nx = NxN().Match(t);
            var marker = false;
            if (se.Success)
            {
                marker = true;
                if (season is null)
                {
                    season = int.Parse(se.Groups[1].Value);
                    foreach (Match e in EpisodeNumber().Matches(se.Groups[2].Value))
                        episodes.Add(int.Parse(e.Groups[1].Value));
                }
            }
            else if (nx.Success)
            {
                marker = true;
                if (season is null)
                {
                    season = int.Parse(nx.Groups[1].Value);
                    episodes.Add(int.Parse(nx.Groups[2].Value));
                }
            }
            else if (i > 0 && IsDirectorsCut(tokens, i))
            {
                marker = true;
                AddEdition(editions, "Director's Cut");
            }
            else if (i > 0 && EditionWords.Contains(t))
            {
                marker = true;
                AddEdition(editions, Canonical(t));
            }
            else if (i > 0 && (Quality.Contains(t) || IsCodecPair(tokens, i)))
            {
                marker = true;
            }

            if (marker && i > 0 && firstMarker == tokens.Count) firstMarker = i;
        }

        // The year is the last year token before the first marker (never the first token), so "Orbit.2049.2017" keeps 2049 in the title.
        int? year = null;
        var titleEnd = firstMarker;
        for (var i = 1; i < firstMarker; i++)
        {
            if (IsYear(tokens[i]))
            {
                year = int.Parse(tokens[i]);
                titleEnd = i;
            }
        }

        var title = string.Join(' ', tokens.Take(titleEnd).Where(t => t != "-"));
        if (title.Length == 0) title = name;

        return new ReleaseInfo(title, year, season, episodes, editions);
    }

    private static bool IsYear(string t) =>
        t.Length == 4 && int.TryParse(t, out var y) && y is >= 1900 and <= 2099;

    private static bool IsDirectorsCut(List<string> tokens, int i) =>
        (tokens[i].Equals("Directors", StringComparison.OrdinalIgnoreCase)
         || tokens[i].Equals("Director's", StringComparison.OrdinalIgnoreCase))
        && i + 1 < tokens.Count && tokens[i + 1].Equals("Cut", StringComparison.OrdinalIgnoreCase);

    /// <summary>"H.264" and "x.265" split on the dot into a letter and a number.</summary>
    private static bool IsCodecPair(List<string> tokens, int i) =>
        (tokens[i].Equals("H", StringComparison.OrdinalIgnoreCase) || tokens[i].Equals("x", StringComparison.OrdinalIgnoreCase))
        && i + 1 < tokens.Count && (tokens[i + 1] == "264" || tokens[i + 1] == "265");

    private static string Canonical(string word) =>
        word.Equals("IMAX", StringComparison.OrdinalIgnoreCase) ? "IMAX" : char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant();

    private static void AddEdition(List<string> editions, string edition)
    {
        if (!editions.Contains(edition)) editions.Add(edition);
    }
}
