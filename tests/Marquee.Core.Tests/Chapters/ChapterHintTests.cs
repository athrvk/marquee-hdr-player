using Marquee.Core.Chapters;

namespace Marquee.Core.Tests.Chapters;

public class ChapterHintTests
{
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    private static ChapterHint Hinted(int index = 2, double start = 20, double clamped = 20)
    {
        var hint = new ChapterHint();
        hint.Jumped(index, S(start), S(clamped));
        return hint;
    }

    [Fact]
    public void A_failed_seek_to_its_own_target_clears_the_hint()
    {
        var hint = Hinted(clamped: 20);
        hint.OnSeekFailed(S(20)); // the jump's own seek failed: the chapter was never reached
        Assert.Null(hint.Index);
    }

    [Fact]
    public void A_failed_seek_to_another_target_leaves_the_hint()
    {
        var hint = Hinted(clamped: 20);
        hint.OnSeekFailed(S(35)); // a resync's or an older seek's failure
        Assert.Equal(2, hint.Index);

        hint.OnLanded(S(20), S(18.5)); // the jump still lands and clears as before
        hint.OnPosition(S(20.5));
        Assert.Null(hint.Index);
    }

    [Fact]
    public void A_failed_seek_with_no_hint_does_nothing()
    {
        var hint = new ChapterHint();
        hint.OnSeekFailed(S(0));
        Assert.Null(hint.Index);
    }

    [Fact]
    public void A_jump_sets_the_hint()
    {
        var hint = new ChapterHint();
        Assert.Null(hint.Index);
        hint.Jumped(3, S(30), S(30));
        Assert.Equal(3, hint.Index);
    }

    [Fact]
    public void Another_jump_replaces_the_hint()
    {
        var hint = Hinted();
        hint.OnLanded(S(20), S(18.5));
        hint.Jumped(3, S(30), S(30));

        Assert.Equal(3, hint.Index);
        hint.OnPosition(S(31)); // the new jump has not landed yet
        Assert.Equal(3, hint.Index);
    }

    [Fact]
    public void The_hint_survives_a_stale_read_of_exactly_the_start()
    {
        var hint = Hinted();
        hint.OnLanded(S(20), S(18.5)); // its own landing, before the start

        hint.OnPosition(S(20));        // the session still reports the requested start: strict, so kept
        Assert.Equal(2, hint.Index);
    }

    [Fact]
    public void The_hint_clears_after_its_own_landing_once_past_the_start()
    {
        var hint = Hinted();
        hint.OnLanded(S(20), S(18.5));
        hint.OnPosition(S(19));
        Assert.Equal(2, hint.Index);

        hint.OnPosition(S(20.001));
        Assert.Null(hint.Index);
    }

    [Fact]
    public void Before_its_own_landing_the_position_never_clears_it()
    {
        var hint = Hinted();
        hint.OnPosition(S(25)); // an old position read while the jump is still queued
        Assert.Equal(2, hint.Index);
    }

    [Fact]
    public void A_switch_landing_does_not_count()
    {
        var hint = Hinted();
        hint.OnLanded(S(5), S(4));  // an audio switch's own seek, with another target
        hint.OnPosition(S(21));     // the position is past the start, but the jump has not landed
        Assert.Equal(2, hint.Index);

        hint.OnLanded(S(20), S(18.5));
        hint.OnPosition(S(21));
        Assert.Null(hint.Index);
    }

    [Fact]
    public void A_switch_landing_past_the_start_does_not_clear_it()
    {
        var hint = Hinted();
        hint.OnLanded(S(30), S(30)); // another target: not its own, whatever the actual is
        Assert.Equal(2, hint.Index);
    }

    [Fact]
    public void It_clears_at_once_when_the_landing_is_past_the_start()
    {
        var hint = Hinted();
        hint.OnLanded(S(20), S(20.5)); // a keyframe after the chapter's start
        Assert.Null(hint.Index);
    }

    [Fact]
    public void Clear_drops_it()
    {
        var hint = Hinted();
        hint.Clear();
        Assert.Null(hint.Index);

        hint.OnLanded(S(20), S(18.5)); // nothing hinted: nothing to count
        hint.OnPosition(S(25));
        Assert.Null(hint.Index);
    }

    [Fact]
    public void A_chapter_in_the_last_second_is_landed_by_its_clamped_target()
    {
        // Duration 16 s, a chapter at 15.6 s: the seek clamp reports 15.0 s back.
        var list = ChapterList.From(
            [new(TimeSpan.Zero, S(15.6), "A"), new(S(15.6), S(16), "B")], TimeSpan.Zero, S(16));
        var hint = new ChapterHint();
        hint.Jumped(1, S(15.6), Marquee.Core.Playback.SeekClamp.Target(S(15.6), S(16)));

        hint.OnLanded(S(15.0), S(14.9));
        Assert.Equal(1, hint.Index);      // its own landing, but the actual is before the start

        hint.OnPosition(S(15.5));         // the position stays below 15.6
        Assert.Equal(1, hint.Index);
        Assert.Null(list.Next(S(15.5), hint.Index, ChapterList.DefaultTolerance)); // the last chapter: nothing after it
    }

    [Fact]
    public void A_no_op_jump_counts_as_its_own_landing()
    {
        // PgUp at 0 seeks nothing, so no landing comes (pre-flight F35): it clears once the position passes the start.
        var hint = new ChapterHint();
        hint.Jumped(0, TimeSpan.Zero, TimeSpan.Zero, landed: true);

        hint.OnPosition(TimeSpan.Zero);   // strict: still at the start
        Assert.Equal(0, hint.Index);

        hint.OnPosition(S(0.2));
        Assert.Null(hint.Index);
    }

    [Fact]
    public void A_no_op_jump_to_a_chapter_the_playhead_sits_on_clears_when_it_moves_on()
    {
        var hint = new ChapterHint();
        hint.Jumped(2, S(20), S(20), landed: true); // paused on the keyframe at 20 s; picked the current chapter
        hint.OnPosition(S(20));
        Assert.Equal(2, hint.Index);

        hint.OnPosition(S(35));                     // after Play, well past the next boundary
        Assert.Null(hint.Index);
    }
}
