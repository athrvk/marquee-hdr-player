namespace Marquee.Core.Identity;

/// <summary>Turns a file name into what the card shows: Cinemeta's answer, else the cleaned file name.</summary>
public static class TitleIdentifier
{
    public static async Task<TitleInfo?> IdentifyAsync(string? fileName, CinemetaClient cinemeta, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        var release = ReleaseName.Parse(fileName);
        var match = await cinemeta.LookupAsync(release, ct).ConfigureAwait(false);
        return match is null
            ? TitleInfo.FromRelease(release)
            : new TitleInfo(match.Name, match.Year ?? release.Year, release.Season, release.Episodes, match.EpisodeTitle, match.Synopsis);
    }
}
