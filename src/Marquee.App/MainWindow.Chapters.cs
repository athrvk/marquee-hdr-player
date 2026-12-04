using Marquee.Core.Chapters;
using Marquee.Core.Playback;
using Marquee.Core.Screen;
using Marquee.Core.Stats;
using Marquee.Core.Sync;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Marquee.App;

/// <summary>What a chapter jump did (<see cref="MainWindow.JumpChapter"/>).</summary>
enum ChapterJumpResult
{
    /// <summary>The chapter's start was sought (set now, retargeted or queued, as a scrub).</summary>
    Seeked,
    /// <summary>The start is within 0.5 s of the playback position with nothing in flight: the hint and the notice only.</summary>
    NoOp,
    /// <summary>Nothing happened: no chapters, no seeking, no known duration, a card, before the first chapter (logged once per reason).</summary>
    Ignored,
    /// <summary>Next on the last chapter: the notice "Last chapter", nothing sought.</summary>
    LastChapter,
}

/// <summary>
/// Chapters (design M9, D): PgUp / PgDn, the menu's Chapters ▸, the bar's ticks and the hovered chapter's title, the stats'
/// Chapter row. A jump is a user seek to the chapter's start through <see cref="SeekTo"/> (not <see cref="ScrubTo"/>, whose
/// <see cref="UserSeek"/> would clear the hint just set), and the window keeps a <see cref="ChapterHint"/> so the position
/// landing on the keyframe before the start still counts as the chapter jumped to. UI thread only.
/// </summary>
public sealed partial class MainWindow
{
    // The chapter a jump went to, until the position has passed its start (new per item and per Retry).
    ChapterHint _chapterHint = new();
    // The "keys ignored" reasons already logged for this item (once each; reset with the hint).
    HashSet<string> _chapterIgnoredLogged = new(StringComparer.Ordinal);

    /// <summary>A new item or a Retry: no hint, the reasons may be logged again, and no ticks until the item has opened.</summary>
    void ResetChapters()
    {
        _chapterHint = new ChapterHint();
        _chapterIgnoredLogged = new HashSet<string>(StringComparer.Ordinal);
        _view.SetChapters([]);
    }

    /// <summary>
    /// The item's chapters when they are shown (ticks, keys, menu, stats): there are some, the source can seek and the
    /// duration is known. Else null, and everything chapter-related is hidden.
    /// </summary>
    static ChapterList? ShownChapters(MediaPipeline? pipeline) =>
        pipeline?.Source is { Chapters.Count: > 0, Mss.CanSeek: true } source && source.Mss.Duration > TimeSpan.Zero
            ? source.Chapters
            : null;

    /// <summary>About one frame: the video's frame duration, else 40 ms.</summary>
    static TimeSpan ChapterTolerance(MediaPipeline pipeline) =>
        pipeline.Source.FrameDuration > TimeSpan.Zero ? pipeline.Source.FrameDuration : ChapterList.DefaultTolerance;

    /// <summary>The current chapter's index for the shown position (a pending seek's target) and the hint, or null.</summary>
    int? CurrentChapter(MediaPipeline pipeline, ChapterList chapters) =>
        ShownTimes() is { Position: var position } ? chapters.Current(position, _chapterHint.Index, ChapterTolerance(pipeline)) : null;

    /// <summary>The item has opened (UI thread): its ticks on the bar, at start / duration for each chapter after 0.</summary>
    void ShowChapterTicks(MediaPipeline pipeline)
    {
        if (ShownChapters(pipeline) is not { } chapters)
        {
            _view.SetChapters([]);
            return;
        }
        TimeSpan duration;
        try { duration = _player.PlaybackSession.NaturalDuration; }
        catch (Exception ex)
        {
            AppLog.Warn($"chapters: reading the duration failed: {ex.Message}");
            return;
        }
        if (duration <= TimeSpan.Zero)
        {
            _view.SetChapters([]);
            return;
        }
        var fractions = chapters.Items
            .Where(c => c.Start > TimeSpan.Zero && c.Start < duration)
            .Select(c => c.Start.TotalSeconds / duration.TotalSeconds)
            .ToArray();
        _view.SetChapters(fractions);
    }

    /// <summary>The title of the chapter at <paramref name="time"/> on the bar (hover), or null (no chapters shown, before the first).</summary>
    string? ChapterTitleAt(TimeSpan time) =>
        ShownChapters(_pipeline) is { } chapters && chapters.At(time) is { } i ? chapters.Items[i].Title : null;

    /// <summary>
    /// The bar's 250 ms tick (UI thread): the hint clears once the session's playback position (never the shown, pending-seek
    /// time) is past the chapter's start after its own landing.
    /// </summary>
    void ChapterHintTick()
    {
        if (_closed || _pipeline is null || _chapterHint.Index is null) return;
        try { _chapterHint.OnPosition(_player.PlaybackSession.Position); }
        catch (Exception ex) { AppLog.Warn($"chapter: reading the position failed: {ex.Message}"); }
    }

    /// <summary>
    /// PgUp (previous chapter) and PgDn (next chapter). No-ops before an item has opened, in check modes and while the menu
    /// owns the keys (all three unhandled), and while the track panel is open (it keeps its keys).
    /// </summary>
    void OnChapterKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (!PlaybackReady || _launch is { IsCheckMode: true } || MenuOwnsKeys) return;
        e.Handled = true;
        if (_panel.IsOpen) return;
        bool next = sender.Key == VirtualKey.PageDown;
        JumpChapter(next ? ChapterMove.Next : ChapterMove.Previous, null, next ? "next" : "prev");
    }

    /// <summary>
    /// A chapter jump (UI thread): <paramref name="move"/> (Previous / Next, from the position and the hint), or the 0-based
    /// <paramref name="index"/> (a menu row, the driver). <paramref name="tag"/> names it in the log: <c>next</c>, <c>prev</c>,
    /// <c>menu</c> or <c>script</c>.
    /// <list type="number">
    /// <item>Ignored (logged once per reason per item): no item, no chapters, the source can't seek, the duration is unknown,
    /// the Finished or Error card shows, or Previous before the first chapter.</item>
    /// <item>Next on the last chapter: "Last chapter".</item>
    /// <item>A start within 0.5 s of the session's position with nothing in flight or queued (pre-flight F4) seeks nothing: the
    /// hint counts as landed (F35) and the notice shows. No <see cref="UserSeek"/> then (F18): nothing seeks.</item>
    /// <item>Otherwise <see cref="UserSeek"/> (which clears any hint), the hint for the exact clamped target the source will
    /// report back, then <see cref="SeekTo"/>.</item>
    /// </list>
    /// </summary>
    internal ChapterJumpResult JumpChapter(ChapterMove? move, int? index, string tag)
    {
        if (!PlaybackReady || _pipeline is not { } pipeline) return IgnoreChapterKeys("no item");
        var source = pipeline.Source;
        var chapters = source.Chapters;
        if (chapters.Count == 0) return IgnoreChapterKeys("no chapters");
        if (!source.Mss.CanSeek) return IgnoreChapterKeys("the source can't seek");
        var card = _screen.State.Card;
        if (card is Card.Finished or Card.Error) return IgnoreChapterKeys($"the {card} card shows");
        if (ShownTimes() is not { } times || times.Duration <= TimeSpan.Zero) return IgnoreChapterKeys("the duration is unknown");
        TimeSpan sessionPosition;
        try { sessionPosition = _player.PlaybackSession.Position; }
        catch (Exception ex)
        {
            AppLog.Warn($"chapter: reading the position failed: {ex.Message}");
            return ChapterJumpResult.Ignored;
        }

        var (position, duration) = times;
        var tolerance = ChapterTolerance(pipeline);
        var hint = _chapterHint.Index;
        int i;
        if (index is { } wanted)
        {
            if (wanted < 0 || wanted >= chapters.Count) return IgnoreChapterKeys($"no chapter {wanted + 1}");
            i = wanted;
        }
        else if (move == ChapterMove.Next)
        {
            if (chapters.Next(position, hint, tolerance) is not { } n)
            {
                _screen.ShowNotice(Notices.LastChapter);
                AppLog.Info("chapter: last chapter");
                return ChapterJumpResult.LastChapter;
            }
            i = n;
        }
        else if (move == ChapterMove.Previous)
        {
            if (chapters.Previous(position, hint, tolerance) is not { } p) return IgnoreChapterKeys("before the first chapter");
            i = p;
        }
        else return ChapterJumpResult.Ignored;

        var chapter = chapters.Items[i];
        var start = chapter.Start;
        // The source reports ClampSeekTarget(start) back at the landing: the hint matches it exactly, with SeekTo's duration.
        var clamped = SeekClamp.Target(start, duration);
        var line = $"chapter: {tag} -> {chapter.Number} / {chapters.Count} \"{chapter.Title}\" at {SyncText.Clock(start)} (from {SyncText.Clock(position)})";
        if (ChapterJump.MayShortCircuit(clamped, sessionPosition, _skips.IsIdle, startPending: _pendingStart is not null))
        {
            _chapterHint.Jumped(i, start, clamped, landed: true);
            _screen.ShowNotice(Notices.Chapter(chapter, chapters.Count));
            AppLog.Info(line + " (no seek: within 0.5 s)");
            return ChapterJumpResult.NoOp;
        }
        UserSeek(); // ends the Home window and any late jump, and clears the hint: set again just below
        _chapterHint.Jumped(i, start, clamped);
        _screen.ShowNotice(Notices.Chapter(chapter, chapters.Count));
        AppLog.Info(line);
        SeekTo(start, "chapter");
        return ChapterJumpResult.Seeked;
    }

    /// <summary>A chapter key or pick that does nothing: <c>chapter: keys ignored (&lt;why&gt;)</c>, once per reason per item.</summary>
    ChapterJumpResult IgnoreChapterKeys(string why)
    {
        if (_chapterIgnoredLogged.Add(why)) AppLog.Info($"chapter: keys ignored ({why})");
        return ChapterJumpResult.Ignored;
    }

    /// <summary>The menu's Chapters ▸ (the rows and the current one), or null when chapters are hidden (no submenu at all).</summary>
    MenuChapters? MenuChaptersNow() =>
        _pipeline is { } p && ShownChapters(p) is { } chapters ? new MenuChapters(chapters.Items, CurrentChapter(p, chapters)) : null;

    /// <summary>The stats' Chapter row: the current chapter, or null ("—") when hidden or before the first chapter.</summary>
    ChapterStats? ChapterStatsNow(MediaPipeline? p)
    {
        if (p is null || ShownChapters(p) is not { } chapters || CurrentChapter(p, chapters) is not { } i) return null;
        var chapter = chapters.Items[i];
        return new ChapterStats(chapter.Number, chapters.Count, chapter.Title);
    }
}
