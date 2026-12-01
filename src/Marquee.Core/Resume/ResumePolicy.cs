namespace Marquee.Core.Resume;

public static class ResumePolicy
{
    private static readonly TimeSpan MinPosition = TimeSpan.FromMinutes(2);

    /// <summary>The saved position when it is past 2 minutes and under 95 % of a known duration; otherwise null.</summary>
    public static TimeSpan? StartFor(ResumeEntry? entry)
    {
        if (entry is null || entry.Duration <= TimeSpan.Zero) return null;
        if (entry.Position <= MinPosition) return null;
        return entry.Position.Ticks * 100 < entry.Duration.Ticks * 95 ? entry.Position : null;
    }
}
