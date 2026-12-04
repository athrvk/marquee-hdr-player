namespace Marquee.Core.Chapters;

/// <summary>
/// The chapter a jump went to, kept until the position has really reached it (design M9 D). A seek lands on the keyframe at or
/// before the chapter's start, so the position then sits in the chapter before; the hint keeps <c>Current</c> on the chapter the
/// user jumped to, so the next PgDn does not repeat the jump and PgUp's 3 s rule does not misfire. UI thread only.
/// </summary>
public sealed class ChapterHint
{
    private TimeSpan _start;
    private TimeSpan _clampedTarget;
    private bool _landed;

    /// <summary>The hinted chapter's 0-based index, or null.</summary>
    public int? Index { get; private set; }

    /// <summary>
    /// A chapter jump to <paramref name="index"/>, starting at <paramref name="chapterStart"/>, which the source will report back as
    /// <paramref name="clampedTarget"/> (the seek clamp: a chapter in the last second is landed 1 s before the end). A jump that
    /// seeks nothing (the no-op guard) passes <paramref name="landed"/>: no landing will come, so it counts as its own (pre-flight
    /// F35) and the hint clears once the position passes the start.
    /// </summary>
    public void Jumped(int index, TimeSpan chapterStart, TimeSpan clampedTarget, bool landed = false)
    {
        Index = index;
        _start = chapterStart;
        _clampedTarget = clampedTarget;
        _landed = landed;
    }

    /// <summary>
    /// A seek landed. Only a landing whose <paramref name="target"/> is the jump's own clamped target counts; any other (an audio
    /// switch's seek, a resync) leaves the hint as it was. An own landing past the start clears at once.
    /// </summary>
    public void OnLanded(TimeSpan target, TimeSpan actual)
    {
        if (Index is null || target != _clampedTarget) return;
        _landed = true;
        if (actual > _start) Clear();
    }

    /// <summary>
    /// The session's playback position, read on the bar's tick (never the shown, pending-seek time). After its own landing, strictly
    /// past the start clears: right after a landing the session may still report exactly the requested start.
    /// </summary>
    public void OnPosition(TimeSpan sessionPosition)
    {
        if (Index is null || !_landed) return;
        if (sessionPosition > _start) Clear();
    }

    /// <summary>
    /// A seek failed (its start was never reported; or setting the position threw). A failure of the jump's own clamped
    /// <paramref name="target"/> clears the hint: no landing will come, and the chapter was never reached. Any other failure
    /// (a resync's, an older seek's) leaves it.
    /// </summary>
    public void OnSeekFailed(TimeSpan target)
    {
        if (Index is not null && target == _clampedTarget) Clear();
    }

    /// <summary>Another user seek, Home, a late resume jump, a new item or a retry.</summary>
    public void Clear()
    {
        Index = null;
        _landed = false;
    }
}
