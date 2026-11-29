namespace Marquee.Core.IO;

public sealed record ResilienceOptions(
    TimeSpan StallTimeout,
    IReadOnlyList<TimeSpan> Backoff,
    TimeSpan GiveUpAfter,
    long ReadAheadBytes)
{
    public static ResilienceOptions Default { get; } = new(
        TimeSpan.FromSeconds(8),
        [TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)],
        TimeSpan.FromSeconds(90),
        64L * 1024 * 1024);
}
