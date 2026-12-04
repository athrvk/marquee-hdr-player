namespace Marquee.Core.Playback;

/// <summary>
/// Where a seek requested on Media Foundation's timeline actually lands: clamped to [0, duration − 1 s]. One place, so the
/// source (<c>MarqueeSource</c>), the chapter jumps and the audio resync (M9) agree on the same target.
/// </summary>
public static class SeekClamp
{
    /// <summary>How far before the end a seek may land.</summary>
    public static readonly TimeSpan EndMargin = TimeSpan.FromSeconds(1);

    /// <summary>
    /// <paramref name="requested"/> clamped to [0, max(0, <paramref name="duration"/> − <see cref="EndMargin"/>)]. A duration
    /// that is unknown (zero or less) clamps to 0.
    /// </summary>
    public static TimeSpan Target(TimeSpan requested, TimeSpan duration)
    {
        var last = duration - EndMargin;
        if (last < TimeSpan.Zero) last = TimeSpan.Zero;
        return requested < TimeSpan.Zero ? TimeSpan.Zero : requested > last ? last : requested;
    }
}
