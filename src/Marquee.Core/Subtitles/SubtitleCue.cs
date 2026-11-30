namespace Marquee.Core.Subtitles;

/// <summary>
/// One text subtitle cue, as plain text (<see cref="SubtitleText.ToPlain"/>: at most 2 lines, separated by <c>\n</c>).
/// <see cref="Start"/> is on Media Foundation's 0-based timeline (the packet timestamp minus the source's start position,
/// the shift video and audio samples get), and <see cref="Duration"/> is never zero: a cue that came without one lasts
/// <see cref="MaxOpenDuration"/> (the next cue on its track replaces it on screen).
/// <see cref="OpenEnded"/> says so explicitly: it is set only where the missing duration is replaced (never inferred from the
/// length) and survives <see cref="CueRouter.ClampToOrigin"/>.
/// </summary>
public sealed record SubtitleCue(int StreamIndex, TimeSpan Start, TimeSpan Duration, string Text, bool OpenEnded = false)
{
    /// <summary>How long a cue without a duration lasts: until the next cue on its track, capped at this.</summary>
    public static readonly TimeSpan MaxOpenDuration = TimeSpan.FromSeconds(10);

    /// <summary>A decoded cue: a missing (or zero) duration becomes <see cref="MaxOpenDuration"/> and marks the cue open-ended.</summary>
    public static SubtitleCue FromDecoded(int streamIndex, TimeSpan start, TimeSpan? duration, string text) =>
        duration is { } d && d > TimeSpan.Zero
            ? new SubtitleCue(streamIndex, start, d, text)
            : new SubtitleCue(streamIndex, start, MaxOpenDuration, text, OpenEnded: true);
}
