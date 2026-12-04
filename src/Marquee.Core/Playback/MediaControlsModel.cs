using System.Globalization;
using Marquee.Core.Identity;
using Marquee.Core.Screen;

namespace Marquee.Core.Playback;

/// <summary>What the system media controls report: the playback status and which transport buttons are enabled.</summary>
public enum MediaStatus { Closed, Playing, Paused, Stopped }

public sealed record MediaControlsState(MediaStatus Status, bool PlayEnabled, bool PauseEnabled, bool NextEnabled);

/// <summary>The media flyout's two lines: the title, and the line under it (null for none).</summary>
public sealed record MediaDisplay(string Title, string? Subtitle);

/// <summary>Maps the screen state to the system media controls. Pure: no player or Windows types.</summary>
public static class MediaControlsModel
{
    /// <summary>The flyout's title when nothing is identified.</summary>
    public const string DefaultTitle = "Marquee";

    /// <summary>The same from the screen's state: Paused is the paused card (the intent-aware flag).</summary>
    public static MediaControlsState From(bool hasItem, ScreenState state, bool nextAvailable) =>
        From(hasItem, state.Card, paused: state.Card == Card.Paused, nextAvailable);

    /// <param name="paused">The screen's intent-aware Paused flag (a Play pending counts as playing).</param>
    public static MediaControlsState From(bool hasItem, Card card, bool paused, bool nextAvailable)
    {
        if (!hasItem) return new(MediaStatus.Closed, false, false, false);
        if (card == Card.Error) return new(MediaStatus.Stopped, false, false, false);
        if (card == Card.Finished) return new(MediaStatus.Stopped, true, false, nextAvailable);
        return new(paused ? MediaStatus.Paused : MediaStatus.Playing, true, true, false);
    }

    /// <summary>
    /// The flyout's lines for the cards' title (design M6 "Media keys and the media flyout"): a series shows the show and
    /// "S1 · E3 · Episode name" ("S2 · E5–6" for a multi-episode file, "S1 · E?" with no episode number); a film shows the
    /// film and its year (no second line without one). The title is the identified one or, with no confident match, the
    /// cleaned file name; with nothing identified, <see cref="DefaultTitle"/>.
    /// </summary>
    public static MediaDisplay Display(TitleInfo? title)
    {
        if (title is null || string.IsNullOrWhiteSpace(title.Title)) return new(DefaultTitle, null);
        var name = title.Title.Trim();
        var inv = CultureInfo.InvariantCulture;
        if (title.Season is { } season)
        {
            var line = string.Create(inv, $"S{season} · E") + title.Episodes.Count switch
            {
                0 => "?",
                1 => title.Episodes[0].ToString(inv),
                _ => title.Episodes[0].ToString(inv) + "–" + title.Episodes[^1].ToString(inv),
            };
            if (!string.IsNullOrWhiteSpace(title.EpisodeTitle)) line += " · " + title.EpisodeTitle.Trim();
            return new(name, line);
        }
        return new(name, title.Year?.ToString(inv));
    }
}
