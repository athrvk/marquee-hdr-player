namespace Marquee.Core.Identity;

/// <summary>What the card shows about a title: from Cinemeta, or the cleaned file name when Cinemeta has nothing.</summary>
public sealed record TitleInfo(
    string Title, int? Year, int? Season, IReadOnlyList<int> Episodes, string? EpisodeTitle, string? Synopsis)
{
    /// <summary>The fallback: the parsed title and season/episodes, with no episode title and no synopsis.</summary>
    public static TitleInfo FromRelease(ReleaseInfo r) =>
        new(r.Title, r.Year, r.Season, r.Episodes, null, null);
}
