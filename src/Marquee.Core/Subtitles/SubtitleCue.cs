namespace Marquee.Core.Subtitles;

/// <summary>
/// One subtitle cue: a text cue (plain text, <see cref="SubtitleText.ToPlain"/>: at most 2 lines, separated by <c>\n</c>) or a
/// picture cue (<see cref="IsPicture"/>: no text, it names its event's images by <see cref="PictureId"/>; a clear has no images
/// and shows nothing). <see cref="Start"/> is on Media Foundation's 0-based timeline (the packet timestamp minus the source's
/// start position, the shift video and audio samples get), and <see cref="Duration"/> is never zero: a cue that came without
/// one lasts <see cref="MaxOpenDuration"/> (text) or <see cref="MaxOpenPictureDuration"/> (picture), and the next cue on its
/// track replaces it on screen. <see cref="OpenEnded"/> says so explicitly: it is set only where the missing duration is
/// replaced (never inferred from the length) and survives <see cref="ClampToOrigin"/>.
/// </summary>
public sealed record SubtitleCue(int StreamIndex, TimeSpan Start, TimeSpan Duration, string Text, bool OpenEnded = false,
    long? PictureId = null, bool IsClear = false)
{
    /// <summary>How long a text cue without a duration lasts: until the next cue on its track, capped at this.</summary>
    public static readonly TimeSpan MaxOpenDuration = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long a picture cue without a duration lasts: until the next cue on its track (an event or a clear), capped at this,
    /// so a long sign isn't cut short and a lost clear can't hold an image for ever.
    /// </summary>
    public static readonly TimeSpan MaxOpenPictureDuration = TimeSpan.FromSeconds(60);

    /// <summary>A picture cue (an event or a clear), not a text cue.</summary>
    public bool IsPicture => PictureId is not null;

    /// <summary>A decoded cue: a missing (or zero) duration becomes <see cref="MaxOpenDuration"/> and marks the cue open-ended.</summary>
    public static SubtitleCue FromDecoded(int streamIndex, TimeSpan start, TimeSpan? duration, string text) =>
        duration is { } d && d > TimeSpan.Zero
            ? new SubtitleCue(streamIndex, start, d, text)
            : new SubtitleCue(streamIndex, start, MaxOpenDuration, text, OpenEnded: true);

    /// <summary>
    /// A decoded picture event (or a <paramref name="clear"/>), with no text: a missing (or zero) duration becomes
    /// <see cref="MaxOpenPictureDuration"/> and marks the cue open-ended.
    /// </summary>
    public static SubtitleCue FromPicture(int streamIndex, TimeSpan start, TimeSpan? duration, long pictureId, bool clear) =>
        duration is { } d && d > TimeSpan.Zero
            ? new SubtitleCue(streamIndex, start, d, "", PictureId: pictureId, IsClear: clear)
            : new SubtitleCue(streamIndex, start, MaxOpenPictureDuration, "", OpenEnded: true, PictureId: pictureId, IsClear: clear);

    /// <summary>
    /// A cue that started before the 0-based origin: shown from 0 for what is left of it, or null (dropped) when it ended by 0.
    /// Every other field (text, open-ended mark, picture id, clear) is kept. Any other cue is returned as it is.
    /// </summary>
    public static SubtitleCue? ClampToOrigin(SubtitleCue cue)
    {
        if (cue.Start >= TimeSpan.Zero) return cue;
        var end = cue.Start + cue.Duration;
        return end > TimeSpan.Zero ? cue with { Start = TimeSpan.Zero, Duration = end } : null;
    }
}
