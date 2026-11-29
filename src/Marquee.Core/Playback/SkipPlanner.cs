namespace Marquee.Core.Playback;

/// <summary>Where a ← / → skip goes.</summary>
public static class SkipPlanner
{
    public static readonly TimeSpan Step = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan PendingWindow = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan EndMargin = TimeSpan.FromSeconds(0.5);

    /// <summary>
    /// The skip target, or null when the duration is unknown. A skip within <see cref="PendingWindow"/> of the previous one
    /// builds on that target (the player's position lags behind a seek in flight); otherwise on <paramref name="position"/>.
    /// Clamped to [0, duration - 0.5 s].
    /// </summary>
    public static TimeSpan? Next(TimeSpan position, TimeSpan delta, TimeSpan duration, TimeSpan? pendingTarget, TimeSpan pendingAge)
    {
        if (duration <= TimeSpan.Zero) return null;
        var from = pendingTarget is { } p && pendingAge >= TimeSpan.Zero && pendingAge < PendingWindow ? p : position;
        var last = duration - EndMargin;
        if (last < TimeSpan.Zero) last = TimeSpan.Zero;
        var target = from + delta;
        return target < TimeSpan.Zero ? TimeSpan.Zero : target > last ? last : target;
    }
}
