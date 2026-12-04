using System.Globalization;
using Marquee.Core.Demux;
using Marquee.Core.Playback;
using Marquee.Core.Screen;

namespace Marquee.Core.Chapters;

/// <summary>One chapter on the 0-based timeline. <see cref="Number"/> is 1-based; <see cref="Title"/> is never blank.</summary>
public sealed record Chapter(int Number, TimeSpan Start, TimeSpan End, string Title);

public enum ChapterMove { Previous, Next }

/// <summary>
/// The cleaned chapters of one item and the pure functions that navigate them (design M9 D). <c>Current</c>, <c>Next</c>
/// and <c>Previous</c> take the position and the <see cref="ChapterHint"/>'s index, so they are functions of those alone.
/// Indices are 0-based; <see cref="Chapter.Number"/> is index + 1.
/// </summary>
public sealed class ChapterList
{
    public static readonly ChapterList Empty = new([]);

    /// <summary>Previous goes to the current chapter's start when more than this far into it, else to the chapter before.</summary>
    public static readonly TimeSpan PreviousThreshold = TimeSpan.FromSeconds(3);

    /// <summary>About one frame: a chapter may sit a fraction of a millisecond after its keyframe.</summary>
    public static readonly TimeSpan DefaultTolerance = TimeSpan.FromMilliseconds(40);

    private ChapterList(IReadOnlyList<Chapter> items) => Items = items;

    public IReadOnlyList<Chapter> Items { get; }

    public int Count => Items.Count;

    /// <summary>
    /// Cleans the container's chapters. Each start becomes stream time minus <paramref name="startPosition"/>, clamped at 0; the
    /// list is sorted by start (the first of equal starts is kept); a chapter at or past a known <paramref name="duration"/> is
    /// dropped (0 means unknown: none dropped); an end at or before its start, or missing, becomes the next start, or the
    /// duration (the start itself when the duration is unknown and it is the last); a blank title becomes "Chapter N".
    /// </summary>
    public static ChapterList From(IReadOnlyList<DemuxChapter> raw, TimeSpan startPosition, TimeSpan duration)
    {
        ArgumentNullException.ThrowIfNull(raw);
        if (raw.Count == 0) return Empty;

        var shifted = raw
            .Select((c, i) => (Index: i, Start: Max0(c.Start - startPosition), End: c.End is { } e ? (TimeSpan?)Max0(e - startPosition) : null, c.Title))
            .OrderBy(c => c.Start).ThenBy(c => c.Index)
            .ToList();

        var kept = new List<(TimeSpan Start, TimeSpan? End, string? Title)>();
        foreach (var c in shifted)
        {
            if (duration > TimeSpan.Zero && c.Start >= duration) continue;
            if (kept.Count > 0 && kept[^1].Start == c.Start) continue;
            kept.Add((c.Start, c.End, c.Title));
        }

        var items = new List<Chapter>(kept.Count);
        for (var i = 0; i < kept.Count; i++)
        {
            var (start, end, title) = kept[i];
            var next = i + 1 < kept.Count ? kept[i + 1].Start : duration > TimeSpan.Zero ? duration : start;
            var fixedEnd = end is { } e && e > start ? e : next;
            items.Add(new Chapter(i + 1, start, fixedEnd, string.IsNullOrWhiteSpace(title) ? $"Chapter {i + 1}" : title.Trim()));
        }
        return items.Count == 0 ? Empty : new ChapterList(items);
    }

    private static TimeSpan Max0(TimeSpan t) => t < TimeSpan.Zero ? TimeSpan.Zero : t;

    /// <summary>
    /// The chapter the position is in: the hint's, if set (a jump that landed on the keyframe before the chapter), else the last
    /// chapter whose start is at most <paramref name="position"/> + <paramref name="tolerance"/>. Null before the first chapter.
    /// </summary>
    public int? Current(TimeSpan position, int? hint, TimeSpan tolerance)
    {
        if (Count == 0) return null;
        if (hint is { } h && h >= 0 && h < Count) return h;
        int? found = null;
        for (var i = 0; i < Count; i++)
        {
            if (Items[i].Start <= position + tolerance) found = i;
            else break;
        }
        return found;
    }

    /// <summary>The chapter after the current one; null on the last, and null with no chapters. Before the first chapter it is the first.</summary>
    public int? Next(TimeSpan position, int? hint, TimeSpan tolerance)
    {
        if (Count == 0) return null;
        var current = Current(position, hint, tolerance);
        var next = current is { } c ? c + 1 : 0;
        return next < Count ? next : null;
    }

    /// <summary>
    /// The current chapter when more than <see cref="PreviousThreshold"/> into it, else the one before it (the first chapter's
    /// own start on the first). Null before the first chapter.
    /// </summary>
    public int? Previous(TimeSpan position, int? hint, TimeSpan tolerance)
    {
        if (Current(position, hint, tolerance) is not { } c) return null;
        if (position - Items[c].Start > PreviousThreshold) return c;
        return c == 0 ? 0 : c - 1;
    }

    /// <summary>The chapter whose span holds <paramref name="time"/> (hover): the last whose start is at most the time. Null before the first.</summary>
    public int? At(TimeSpan time) => Current(time, null, TimeSpan.Zero);

    /// <summary>The start as h:mm:ss, e.g. <c>0:12:40</c>.</summary>
    public static string StartText(TimeSpan start)
    {
        var t = start < TimeSpan.Zero ? TimeSpan.Zero : start;
        var seconds = (long)t.TotalSeconds;
        return string.Create(CultureInfo.InvariantCulture, $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}");
    }
}

/// <summary>The no-op guard of a chapter jump (design M9 D "The no-op guard").</summary>
public static class ChapterJump
{
    public static readonly TimeSpan NoOpWithin = TimeSpan.FromSeconds(0.5);

    /// <summary>
    /// A target within 0.5 s (inclusive) of the session position seeks nothing. The caller applies it only when the skip
    /// coalescer is idle and no start is pending (pre-flight F4): with a seek in flight or queued the session position is not
    /// where the user is going, so use <see cref="MayShortCircuit"/>.
    /// </summary>
    public static bool IsNoOp(TimeSpan target, TimeSpan sessionPosition) =>
        (target - sessionPosition).Duration() <= NoOpWithin;

    /// <summary>
    /// Whether the jump to <paramref name="target"/> seeks nothing: <see cref="IsNoOp"/>, and only with nothing in flight or
    /// queued (<paramref name="coalescerIdle"/> and no <paramref name="startPending"/>). Otherwise it must go through
    /// <c>SeekTo</c>, which retargets or queues.
    /// </summary>
    public static bool MayShortCircuit(TimeSpan target, TimeSpan sessionPosition, bool coalescerIdle, bool startPending) =>
        coalescerIdle && !startPending && IsNoOp(target, sessionPosition);

    /// <summary>
    /// What a chapter jump does (design M9 D; the App's <c>JumpChapter</c> carries it out): <paramref name="move"/> (Previous /
    /// Next, from the shown position and the hint) or the 0-based <paramref name="index"/> (a menu row, the driver).
    /// <list type="number">
    /// <item>Ignored, with the reason, in this order: no chapters, the source can't seek, the Finished or Error card shows, the
    /// duration is unknown, an index out of range (<c>no chapter n</c>), Previous before the first chapter.</item>
    /// <item>Next on the last chapter: <see cref="ChapterJumpResult.LastChapter"/>.</item>
    /// <item>The start, clamped by <see cref="SeekClamp.Target"/> (the target the source reports back), within 0.5 s of the
    /// session position with nothing in flight or queued (<see cref="MayShortCircuit"/>): <see cref="ChapterJumpResult.NoOp"/>.
    /// Otherwise <see cref="ChapterJumpResult.Seeked"/>.</item>
    /// </list>
    /// </summary>
    public static ChapterJumpDecision Decide(ChapterJumpInput input, ChapterMove? move, int? index)
    {
        ArgumentNullException.ThrowIfNull(input);
        var chapters = input.Chapters;
        if (chapters.Count == 0) return ChapterJumpDecision.Ignore("no chapters");
        if (!input.CanSeek) return ChapterJumpDecision.Ignore("the source can't seek");
        if (input.Card is Card.Finished or Card.Error) return ChapterJumpDecision.Ignore($"the {input.Card} card shows");
        if (input.Duration <= TimeSpan.Zero) return ChapterJumpDecision.Ignore("the duration is unknown");

        int i;
        if (index is { } wanted)
        {
            if (wanted < 0 || wanted >= chapters.Count)
                return ChapterJumpDecision.Ignore(string.Create(CultureInfo.InvariantCulture, $"no chapter {wanted + 1}"));
            i = wanted;
        }
        else if (move == ChapterMove.Next)
        {
            if (chapters.Next(input.Position, input.Hint, input.Tolerance) is not { } n)
                return new ChapterJumpDecision(ChapterJumpResult.LastChapter);
            i = n;
        }
        else if (move == ChapterMove.Previous)
        {
            if (chapters.Previous(input.Position, input.Hint, input.Tolerance) is not { } p)
                return ChapterJumpDecision.Ignore("before the first chapter");
            i = p;
        }
        else return ChapterJumpDecision.Ignore("no move");

        var start = chapters.Items[i].Start;
        var clamped = SeekClamp.Target(start, input.Duration);
        var result = MayShortCircuit(clamped, input.SessionPosition, input.CoalescerIdle, input.StartPending)
            ? ChapterJumpResult.NoOp
            : ChapterJumpResult.Seeked;
        return new ChapterJumpDecision(result, i, start, clamped);
    }
}

/// <summary>What a chapter jump did (or will do).</summary>
public enum ChapterJumpResult
{
    /// <summary>The chapter's start is sought (set now, retargeted or queued, as a scrub).</summary>
    Seeked,
    /// <summary>The start is within 0.5 s of the playback position with nothing in flight: the hint and the notice only.</summary>
    NoOp,
    /// <summary>Nothing happens (see <see cref="ChapterJumpDecision.IgnoredWhy"/>).</summary>
    Ignored,
    /// <summary>Next on the last chapter: the notice "Last chapter", nothing sought.</summary>
    LastChapter,
}

/// <summary>
/// The window's state for one chapter jump: the item's <see cref="Chapters"/>, whether it can seek, the card showing, the shown
/// <see cref="Position"/> (a pending seek's target, else the playback position) and the <see cref="Duration"/> (0: unknown),
/// the session's own playback position, the hint's index, the tolerance (about one frame), and whether the skip coalescer is
/// idle and a start is pending.
/// </summary>
public sealed record ChapterJumpInput(
    ChapterList Chapters, bool CanSeek, Card Card, TimeSpan Position, TimeSpan Duration, TimeSpan SessionPosition, int? Hint,
    TimeSpan Tolerance, bool CoalescerIdle, bool StartPending);

/// <summary>
/// <see cref="ChapterJump.Decide"/>'s answer: the result, and for <see cref="ChapterJumpResult.Seeked"/> and
/// <see cref="ChapterJumpResult.NoOp"/> the 0-based chapter, its start and the clamped target the hint must match; for
/// <see cref="ChapterJumpResult.Ignored"/> the reason (<c>chapter: keys ignored (&lt;why&gt;)</c>).
/// </summary>
public sealed record ChapterJumpDecision(
    ChapterJumpResult Result, int Index = -1, TimeSpan Start = default, TimeSpan Clamped = default, string? IgnoredWhy = null)
{
    internal static ChapterJumpDecision Ignore(string why) => new(ChapterJumpResult.Ignored, IgnoredWhy: why);
}
