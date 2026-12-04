using Marquee.Core.Chapters;
using Marquee.Core.Demux;
using Marquee.Core.Screen;

namespace Marquee.Core.Tests.Chapters;

/// <summary><see cref="ChapterJump.Decide"/>: the window's PgUp / PgDn / menu decision, without the window.</summary>
public class ChapterJumpDecideTests
{
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    // Chapters at 0, 4, 8 and 12 s of a 16 s item (the chapters-sync fixture's layout).
    private static readonly ChapterList Four = ChapterList.From(
        [new DemuxChapter(S(0), S(4), "Opening"), new DemuxChapter(S(4), S(8), null),
         new DemuxChapter(S(8), S(12), "The Harbour"), new DemuxChapter(S(12), S(16), "Night Crossing")],
        TimeSpan.Zero, S(16));

    private static ChapterJumpInput Input(double position, double? session = null, int? hint = null, ChapterList? chapters = null,
        bool canSeek = true, Card card = Card.None, double duration = 16, bool idle = true, bool startPending = false) =>
        new(chapters ?? Four, canSeek, card, S(position), S(duration), S(session ?? position), hint,
            ChapterList.DefaultTolerance, idle, startPending);

    [Fact]
    public void Next_seeks_to_the_next_chapters_start()
    {
        var d = ChapterJump.Decide(Input(1), ChapterMove.Next, null);
        Assert.Equal(ChapterJumpResult.Seeked, d.Result);
        Assert.Equal(1, d.Index);
        Assert.Equal(S(4), d.Start);
        Assert.Equal(S(4), d.Clamped);
        Assert.Null(d.IgnoredWhy);
    }

    [Fact]
    public void Next_follows_the_hint_not_the_keyframe_before_it()
    {
        // Landed on the keyframe at 7.9 s after a jump to chapter 3 (index 2): Next is chapter 4.
        var d = ChapterJump.Decide(Input(7.9, hint: 2), ChapterMove.Next, null);
        Assert.Equal(3, d.Index);
    }

    [Fact]
    public void Next_on_the_last_chapter_is_LastChapter()
    {
        var d = ChapterJump.Decide(Input(13), ChapterMove.Next, null);
        Assert.Equal(ChapterJumpResult.LastChapter, d.Result);
    }

    [Fact]
    public void Previous_more_than_3_s_in_goes_to_the_current_start()
    {
        var d = ChapterJump.Decide(Input(7.5), ChapterMove.Previous, null);
        Assert.Equal(ChapterJumpResult.Seeked, d.Result);
        Assert.Equal(1, d.Index);
    }

    [Fact]
    public void Previous_at_0_is_a_no_op_jump_to_the_first_chapter()
    {
        var d = ChapterJump.Decide(Input(0.2), ChapterMove.Previous, null);
        Assert.Equal(ChapterJumpResult.NoOp, d.Result);
        Assert.Equal(0, d.Index);
    }

    [Fact]
    public void A_target_near_the_session_position_still_seeks_with_a_seek_in_flight()
    {
        // F4: the shown position is a skip's target in flight; the session position is near chapter 3's start.
        var d = ChapterJump.Decide(Input(18, session: 8.2, idle: false), null, 2);
        Assert.Equal(ChapterJumpResult.Seeked, d.Result);
        var pending = ChapterJump.Decide(Input(8.2, startPending: true), null, 2);
        Assert.Equal(ChapterJumpResult.Seeked, pending.Result);
        var idle = ChapterJump.Decide(Input(8.2), null, 2);
        Assert.Equal(ChapterJumpResult.NoOp, idle.Result);
    }

    [Fact]
    public void The_target_is_clamped_with_the_seek_clamp()
    {
        // A chapter in the last second is landed 1 s before the end.
        var late = ChapterList.From([new DemuxChapter(S(0), null, "A"), new DemuxChapter(S(15.5), null, "B")], TimeSpan.Zero, S(16));
        var d = ChapterJump.Decide(Input(2, chapters: late), ChapterMove.Next, null);
        Assert.Equal(S(15.5), d.Start);
        Assert.Equal(S(15), d.Clamped);
    }

    [Fact]
    public void Previous_before_the_first_chapter_is_ignored_and_Next_goes_to_it()
    {
        var later = ChapterList.From([new DemuxChapter(S(5), null, "A"), new DemuxChapter(S(10), null, "B")], TimeSpan.Zero, S(16));
        var prev = ChapterJump.Decide(Input(2, chapters: later), ChapterMove.Previous, null);
        Assert.Equal(ChapterJumpResult.Ignored, prev.Result);
        Assert.Equal("before the first chapter", prev.IgnoredWhy);

        var next = ChapterJump.Decide(Input(2, chapters: later), ChapterMove.Next, null);
        Assert.Equal(ChapterJumpResult.Seeked, next.Result);
        Assert.Equal(0, next.Index);
    }

    [Theory]
    [InlineData("no chapters")]
    [InlineData("the source can't seek")]
    [InlineData("the Finished card shows")]
    [InlineData("the Error card shows")]
    [InlineData("the duration is unknown")]
    [InlineData("no chapter 5")]
    public void The_ignored_reasons(string why)
    {
        var input = why switch
        {
            "no chapters" => Input(1, chapters: ChapterList.Empty),
            "the source can't seek" => Input(1, canSeek: false),
            "the Finished card shows" => Input(1, card: Card.Finished),
            "the Error card shows" => Input(1, card: Card.Error),
            "the duration is unknown" => Input(1, duration: 0),
            _ => Input(1),
        };
        var d = ChapterJump.Decide(input, why == "no chapter 5" ? null : ChapterMove.Next, why == "no chapter 5" ? 4 : null);
        Assert.Equal(ChapterJumpResult.Ignored, d.Result);
        Assert.Equal(why, d.IgnoredWhy);
    }

    [Fact]
    public void The_ignored_reasons_come_in_order()
    {
        // No chapters wins over a card and an unknown duration.
        var d = ChapterJump.Decide(Input(1, chapters: ChapterList.Empty, canSeek: false, card: Card.Error, duration: 0), ChapterMove.Next, null);
        Assert.Equal("no chapters", d.IgnoredWhy);
        var e = ChapterJump.Decide(Input(1, card: Card.Finished, duration: 0), ChapterMove.Next, null);
        Assert.Equal("the Finished card shows", e.IgnoredWhy);
    }

    [Fact]
    public void The_paused_card_does_not_block_a_jump()
    {
        var d = ChapterJump.Decide(Input(1, card: Card.Paused), ChapterMove.Next, null);
        Assert.Equal(ChapterJumpResult.Seeked, d.Result);
    }
}
