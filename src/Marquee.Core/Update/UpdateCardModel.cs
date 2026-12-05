using System.Globalization;

namespace Marquee.Core.Update;

/// <summary>Which face the update card shows.</summary>
public enum UpdateCardPhase { Offer, Downloading, DownloadFailed, ChecksumFailed, Ready, PageOnly }

/// <summary>What a card button does; the window maps each to an action.</summary>
public enum UpdateChoice { Update, Install, WhatsNew, ReleasePage, Skip, NotNow, Cancel, TryAgain }

/// <summary>One card button. <paramref name="External"/>: it opens the browser (the view adds the arrow).</summary>
public sealed record UpdateButton(string Label, UpdateChoice Choice, bool Primary, bool External);

/// <summary>
/// What the card draws: a caption, the text lines, the buttons in order (the first <see cref="UpdateButton.Primary"/> one is
/// the lit one) and, while downloading, the progress percent (0 to 100), else null.
/// </summary>
public sealed record UpdateCardContent(string Caption, IReadOnlyList<string> Lines, IReadOnlyList<UpdateButton> Buttons, int? Percent);

/// <summary>The update card's content as data. Pure: the window draws it and does the picks.</summary>
public static class UpdateCardModel
{
    private const string Available = "UPDATE AVAILABLE";

    /// <summary>
    /// The face a card opens on: <see cref="UpdateCardPhase.Ready"/> with a verified installer, <see cref="UpdateCardPhase.PageOnly"/>
    /// for a portable copy or after two failed installs here, else <see cref="UpdateCardPhase.Offer"/>.
    /// </summary>
    public static UpdateCardPhase InitialPhase(UpdateOffer offer) =>
        offer.Ready is not null ? UpdateCardPhase.Ready
        : offer.PageOnly ? UpdateCardPhase.PageOnly
        : UpdateCardPhase.Offer;

    public static UpdateCardContent For(UpdateOffer offer, UpdateCardPhase phase, int percent = 0)
    {
        var version = offer.Version;
        var outLine = $"Marquee {version} is out. You have {offer.Current}.";
        UpdateButton Skip() => new("Skip this version", UpdateChoice.Skip, false, false);
        UpdateButton NotNow() => new("Not now", UpdateChoice.NotNow, false, false);
        UpdateButton WhatsNew() => new("What's new", UpdateChoice.WhatsNew, false, true);
        UpdateButton Page(bool primary) => new("Open the release page", UpdateChoice.ReleasePage, primary, true);

        switch (phase)
        {
            case UpdateCardPhase.Downloading:
            {
                var p = Math.Clamp(percent, 0, 100);
                return new UpdateCardContent(Available,
                    [$"Downloading Marquee {version} \u2026 {p.ToString(CultureInfo.InvariantCulture)} %"],
                    [new("Cancel", UpdateChoice.Cancel, true, false)], p);
            }
            case UpdateCardPhase.DownloadFailed:
                return Failed("The download didn't finish. Nothing was changed.");
            case UpdateCardPhase.ChecksumFailed:
                return Failed("The download didn't match its checksum, so it was deleted. Nothing was changed.");
            case UpdateCardPhase.Ready:
                return new UpdateCardContent("UPDATE READY",
                    [$"Marquee {version} is downloaded and checked. You have {offer.Current}.",
                     "Marquee closes, updates and opens again. Where you are in the video is saved."],
                    [new("Install and restart", UpdateChoice.Install, true, false), WhatsNew(), Skip(), NotNow()], null);
            case UpdateCardPhase.PageOnly:
                return new UpdateCardContent(Available,
                    [outLine, offer.FailedHere
                        ? "The update didn't install here. You can install it from the release page."
                        : "This copy runs from a folder, so it can't update itself. Close Marquee, then unzip the new version in place of this folder."],
                    [Page(true), Skip(), NotNow()], null);
            default:
            {
                var size = offer.Setup is { } setup ? $" ({UpdateText.SizeText(setup.Size)})" : "";
                return new UpdateCardContent(Available,
                    [outLine,
                     $"Marquee downloads it from GitHub{size}, checks it, then closes, updates and opens again. Where you are in the video is saved."],
                    [new("Update and restart", UpdateChoice.Update, true, false), WhatsNew(), Skip(), NotNow()], null);
            }
        }

        UpdateCardContent Failed(string line) => new(Available, [line],
            [new("Try again", UpdateChoice.TryAgain, true, false), Page(false), NotNow()], null);
    }
}
