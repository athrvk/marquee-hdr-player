namespace Marquee.Core.Update;

/// <summary>One check a day. An attempt counts: the caller records the time before it sends.</summary>
public static class UpdateSchedule
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    /// <summary>True with no record, at exactly 24 h and after it, and when the record is in the future (a clock set back).</summary>
    public static bool IsDue(DateTimeOffset? lastCheckUtc, DateTimeOffset now)
        => lastCheckUtc is not { } last || last > now || now - last >= Interval;
}