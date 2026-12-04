using System.Globalization;
using Marquee.Core.Screen;

namespace Marquee.Core.Update;

/// <summary>The update's words (M10), in one place. The design's copy, verbatim.</summary>
public static class UpdateText
{
    /// <summary>The one-time notice that says the daily check exists and where to turn it off.</summary>
    public const string DisclosureNotice = "Marquee checks GitHub once a day for a new version \u00B7 Setup turns it off";

    /// <summary>
    /// The notice's life: the longest existing notice life (pre-flight U13; the design says "its usual place and timing"). It is
    /// also calm-only, so it clears when playback resumes (<see cref="ScreenModel.ShowCalmNotice"/>).
    /// </summary>
    public static readonly TimeSpan DisclosureLife = Notices.ResumedLife;

    /// <summary>The setup card's switch.</summary>
    public const string SwitchLabel = "Check GitHub for a new version once a day";

    /// <summary>The ready screen's and the Finished card's line: "Marquee 0.10.1 is available" or "... is downloaded".</summary>
    public static string OfferLine(ReleaseVersion v, bool downloaded) =>
        $"Marquee {v} is {(downloaded ? "downloaded" : "available")}";

    /// <summary>The line's link: "Update\u2026", or "Install\u2026" with the installer already downloaded and verified.</summary>
    public static string OfferLink(bool downloaded) => downloaded ? "Install\u2026" : "Update\u2026";

    /// <summary>The right-click menu's item.</summary>
    public static string MenuLabel(ReleaseVersion v) => $"Update to Marquee {v}\u2026";

    /// <summary>The notice on the reopened Marquee once the installer has finished.</summary>
    public static string Updated(ReleaseVersion v) => $"Updated to Marquee {v}";

    /// <summary>How long <see cref="Updated"/> shows.</summary>
    public static readonly TimeSpan UpdatedLife = Notices.ResumedLife;

    /// <summary>
    /// A download size in whole megabytes (1 048 576 bytes), rounded half away from zero, invariant culture: "124 MB". A size
    /// under one megabyte reads "1 MB".
    /// </summary>
    public static string SizeText(long bytes)
    {
        var mb = Math.Max(1m, Math.Round(bytes / 1_048_576m, MidpointRounding.AwayFromZero));
        return mb.ToString("0", CultureInfo.InvariantCulture) + " MB";
    }
}
