namespace Marquee.Core.Identity;

/// <summary>
/// What <see cref="TitleIdentifier.ResolveAsync"/> found: the card's title and whether Cinemeta confidently matched it, with
/// the match itself when it did (its series' episode names give the Finished card's "Up next" name).
/// </summary>
public sealed record IdentifiedTitle(TitleInfo Info, bool FromCinemeta, CinemetaMatch? Match = null);

/// <summary>Turns a file name into what the card shows: Cinemeta's answer, else the cleaned file name.</summary>
public static class TitleIdentifier
{
    public static async Task<TitleInfo?> IdentifyAsync(string? fileName, CinemetaClient cinemeta, CancellationToken ct) =>
        (await ResolveAsync(fileName, cinemeta, ct).ConfigureAwait(false))?.Info;

    /// <summary>
    /// <see cref="IdentifyAsync"/>, also telling whether the answer is Cinemeta's (<see cref="IdentifiedTitle.FromCinemeta"/>)
    /// or the cleaned file name (no confident match, a failure, or a title that normalizes to nothing).
    /// </summary>
    public static async Task<IdentifiedTitle?> ResolveAsync(string? fileName, CinemetaClient cinemeta, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        var release = ReleaseName.Parse(fileName);
        var match = await cinemeta.LookupAsync(release, ct).ConfigureAwait(false);
        return match is null
            ? new IdentifiedTitle(TitleInfo.FromRelease(release), false)
            : new IdentifiedTitle(
                new TitleInfo(match.Name, match.Year ?? release.Year, release.Season, release.Episodes, match.EpisodeTitle, match.Synopsis),
                true, match);
    }
}
