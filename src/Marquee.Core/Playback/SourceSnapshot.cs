namespace Marquee.Core.Playback;

/// <summary>
/// What the stats panel reads from a <see cref="MarqueeSource"/> once a second (see <see cref="MarqueeSource.Snapshot"/>).
/// </summary>
/// <param name="VideoAhead">How far the video lane has read ahead of the newest video sample served; null when unknown.</param>
/// <param name="AudioAhead">The same for the live audio lane.</param>
/// <param name="ReadAheadBufferedBytes">The byte read-ahead's buffered bytes; null when the source has none (a local file).</param>
/// <param name="ReadAheadCapacityBytes">The byte read-ahead's capacity; null when the source has none.</param>
/// <param name="VideoSamplesServed">Video samples handed to Media Foundation so far.</param>
public sealed record SourceSnapshot(
    TimeSpan? VideoAhead, TimeSpan? AudioAhead, long? ReadAheadBufferedBytes, long? ReadAheadCapacityBytes, int VideoSamplesServed)
{
    /// <summary>Nothing known: what a disposed source reports.</summary>
    public static SourceSnapshot Empty { get; } = new(null, null, null, null, 0);
}
