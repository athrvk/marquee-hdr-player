namespace Marquee.Core.Update;

/// <summary>
/// The Debug-only fake feed: <see cref="FeedFolder"/> holds <c>latest.json</c> and the assets. <see cref="Current"/> pretends to be
/// that version and <see cref="Kind"/> forces the kind (installed or portable only); a bad value reads as null.
/// </summary>
public sealed record DevUpdateSeam(string FeedFolder, ReleaseVersion? Current, UpdateKind? Kind)
{
    public const string FeedVar = "MARQUEE_DEV_UPDATE_FEED", CurrentVar = "MARQUEE_DEV_UPDATE_CURRENT", KindVar = "MARQUEE_DEV_UPDATE_KIND";

    /// <summary>Null for a release build (whatever the variables say) and for a Debug build with no feed.</summary>
    public static DevUpdateSeam? FromEnvironment(bool debugBuild, Func<string, string?> env)
    {
        if (!debugBuild) return null;
        var feed = env(FeedVar);
        if (string.IsNullOrWhiteSpace(feed)) return null;

        ReleaseVersion? current = ReleaseVersion.TryParse(env(CurrentVar)?.Trim(), out var v) ? v : null;
        UpdateKind? kind = env(KindVar)?.Trim().ToLowerInvariant() switch
        {
            "installed" => UpdateKind.Installed,
            "portable" => UpdateKind.Portable,
            _ => null,
        };
        return new DevUpdateSeam(feed, current, kind);
    }
}