using Marquee.Core.Screen;

namespace Marquee.Core.Playback;

/// <summary>What the system media controls report: the playback status and which transport buttons are enabled.</summary>
public enum MediaStatus { Closed, Playing, Paused, Stopped }

public sealed record MediaControlsState(MediaStatus Status, bool PlayEnabled, bool PauseEnabled, bool NextEnabled);

/// <summary>Maps the screen state to the system media controls. Pure: no player or Windows types.</summary>
public static class MediaControlsModel
{
    /// <param name="paused">The screen's intent-aware Paused flag (a Play pending counts as playing).</param>
    public static MediaControlsState From(bool hasItem, Card card, bool paused, bool nextAvailable)
    {
        if (!hasItem) return new(MediaStatus.Closed, false, false, false);
        if (card == Card.Error) return new(MediaStatus.Stopped, false, false, false);
        if (card == Card.Finished) return new(MediaStatus.Stopped, true, false, nextAvailable);
        return new(paused ? MediaStatus.Paused : MediaStatus.Playing, true, true, false);
    }
}
