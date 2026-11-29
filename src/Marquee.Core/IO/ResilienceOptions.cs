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

    /// <summary>
    /// The wait before retry number <paramref name="attempt"/> (1-based): the matching <see cref="Backoff"/> entry,
    /// then the last entry repeating. Zero when <see cref="Backoff"/> is empty.
    /// </summary>
    public TimeSpan BackoffFor(int attempt)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(attempt, 1);
        return Backoff.Count == 0 ? TimeSpan.Zero : Backoff[Math.Min(attempt - 1, Backoff.Count - 1)];
    }
}
