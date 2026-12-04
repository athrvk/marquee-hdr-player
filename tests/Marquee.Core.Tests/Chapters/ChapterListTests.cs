using Marquee.Core.Chapters;
using Marquee.Core.Demux;

namespace Marquee.Core.Tests.Chapters;

public class ChapterListTests
{
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    private static DemuxChapter Raw(double start, double? end, string? title) =>
        new(S(start), end is { } e ? S(e) : null, title);

    private static ChapterList Five() => ChapterList.From(
        [Raw(0, 10, "A"), Raw(10, 20, "B"), Raw(20, 30, "C"), Raw(30, 40, "D"), Raw(40, 50, "E")], TimeSpan.Zero, S(50));

    [Fact]
    public void From_sorts_dedupes_fills_ends_and_names()
    {
        var list = ChapterList.From(
        [
            Raw(30, 20, "Third"),      // an end before its start: the next start
            Raw(0, 10, "One"),
            Raw(10, null, ""),         // no end, a blank title
            Raw(10, 15, "Duplicate"),  // the same start as the one before: the first is kept
            Raw(60, 70, "Four"),
            Raw(100, 110, "Past"),     // at the duration: dropped
            Raw(200, null, "Way past"),
        ], TimeSpan.Zero, S(100));

        Assert.Equal(
        [
            new Chapter(1, S(0), S(10), "One"),
            new Chapter(2, S(10), S(30), "Chapter 2"),
            new Chapter(3, S(30), S(60), "Third"),
            new Chapter(4, S(60), S(70), "Four"),
        ], list.Items);
        Assert.Equal(4, list.Count);
    }

    [Fact]
    public void The_last_chapter_without_an_end_runs_to_the_duration_or_ends_where_it_starts()
    {
        var known = ChapterList.From([Raw(0, 5, "A"), Raw(5, null, "B")], TimeSpan.Zero, S(40));
        Assert.Equal(S(40), known.Items[1].End);

        var unknown = ChapterList.From([Raw(0, 5, "A"), Raw(5, null, "B")], TimeSpan.Zero, TimeSpan.Zero);
        Assert.Equal(S(5), unknown.Items[1].End);
        Assert.Equal(2, unknown.Count); // an unknown duration drops nothing
    }

    [Fact]
    public void From_shifts_by_the_start_position_and_clamps_at_0()
    {
        var list = ChapterList.From(
            [Raw(8, 12, "A"), Raw(14, 20, "B"), Raw(10, 11, "Same start after the shift"), Raw(18, null, "C")],
            S(10), TimeSpan.Zero);

        Assert.Equal(
        [
            new Chapter(1, S(0), S(2), "A"),   // 8 - 10 clamps at 0; the later chapter that lands on 0 is dropped
            new Chapter(2, S(4), S(10), "B"),
            new Chapter(3, S(8), S(8), "C"),
        ], list.Items);
    }

    [Fact]
    public void No_chapters_is_the_empty_list()
    {
        Assert.Same(ChapterList.Empty, ChapterList.From([], TimeSpan.Zero, S(10)));
        Assert.Equal(0, ChapterList.Empty.Count);
        Assert.Null(ChapterList.Empty.Current(S(1), null, ChapterList.DefaultTolerance));
        Assert.Null(ChapterList.Empty.Next(S(1), null, ChapterList.DefaultTolerance));
        Assert.Null(ChapterList.Empty.Previous(S(1), null, ChapterList.DefaultTolerance));
    }

    [Fact]
    public void Current_uses_a_one_frame_tolerance()
    {
        var list = ChapterList.From([Raw(0, 8, "A"), new DemuxChapter(TimeSpan.FromTicks(80_004_000), S(16), "B")], TimeSpan.Zero, S(16));

        Assert.Equal(1, list.Current(S(8.000), null, ChapterList.DefaultTolerance));
        Assert.Equal(0, list.Current(S(8.000), null, TimeSpan.Zero));
    }

    [Fact]
    public void The_landing_case()
    {
        var list = Five();
        const int jumpedTo = 2;                // the chapter starting at 20 s; the seek landed on the keyframe 1.5 s early
        var landed = S(18.5);

        Assert.Equal(1, list.Current(landed, null, ChapterList.DefaultTolerance)); // without the hint, the previous chapter
        Assert.Equal(2, list.Next(landed, null, ChapterList.DefaultTolerance));    // ... and PgDn would repeat the jump
        Assert.Equal(jumpedTo, list.Current(landed, jumpedTo, ChapterList.DefaultTolerance));
        Assert.Equal(jumpedTo + 1, list.Next(landed, jumpedTo, ChapterList.DefaultTolerance));
        Assert.Equal(jumpedTo - 1, list.Previous(landed, jumpedTo, ChapterList.DefaultTolerance));
    }

    [Fact]
    public void Previous_goes_to_the_current_start_after_3_s()
    {
        var list = Five();
        Assert.Equal(1, list.Previous(S(13.001), null, ChapterList.DefaultTolerance));
    }

    [Fact]
    public void Previous_at_exactly_3_s_goes_to_the_previous_chapter()
    {
        var list = Five();
        Assert.Equal(0, list.Previous(S(13.0), null, ChapterList.DefaultTolerance));
        Assert.Equal(S(3), ChapterList.PreviousThreshold);
    }

    [Fact]
    public void Previous_on_the_first_chapter_is_its_start()
    {
        var list = Five();
        Assert.Equal(0, list.Previous(S(1), null, ChapterList.DefaultTolerance));
        Assert.Equal(0, list.Previous(S(7), null, ChapterList.DefaultTolerance));
    }

    [Fact]
    public void Next_on_the_last_is_null()
    {
        var list = Five();
        Assert.Null(list.Next(S(45), null, ChapterList.DefaultTolerance));
        Assert.Null(list.Next(S(30), 4, ChapterList.DefaultTolerance)); // a hinted last chapter too
    }

    [Fact]
    public void Before_the_first_chapter_current_and_previous_are_null_and_next_is_the_first()
    {
        var list = ChapterList.From([Raw(5, 10, "A"), Raw(10, 20, "B")], TimeSpan.Zero, S(20));

        Assert.Null(list.Current(S(2), null, ChapterList.DefaultTolerance));
        Assert.Null(list.Previous(S(2), null, ChapterList.DefaultTolerance));
        Assert.Equal(0, list.Next(S(2), null, ChapterList.DefaultTolerance));
    }

    [Fact]
    public void At_names_the_hovered_chapter()
    {
        var list = Five();
        Assert.Equal(0, list.At(S(0)));
        Assert.Equal(1, list.At(S(10)));
        Assert.Equal(1, list.At(S(19.9)));
        Assert.Equal(4, list.At(S(49)));

        var late = ChapterList.From([Raw(5, 10, "A")], TimeSpan.Zero, S(20));
        Assert.Null(late.At(S(2)));
    }

    [Fact]
    public void StartText_is_h_mm_ss()
    {
        Assert.Equal("0:12:40", ChapterList.StartText(S(760)));
        Assert.Equal("0:00:00", ChapterList.StartText(TimeSpan.Zero));
        Assert.Equal("1:00:05", ChapterList.StartText(S(3605.9)));
    }

    [Fact]
    public void IsNoOp_within_half_a_second()
    {
        Assert.True(ChapterJump.IsNoOp(S(10.5), S(10)));
        Assert.True(ChapterJump.IsNoOp(S(9.5), S(10)));
        Assert.False(ChapterJump.IsNoOp(S(10.501), S(10)));
        Assert.False(ChapterJump.IsNoOp(S(9.499), S(10)));
        Assert.Equal(S(0.5), ChapterJump.NoOpWithin);
    }

    [Theory]
    [InlineData(true, false, true)]    // idle, nothing pending: a no-op seeks nothing
    [InlineData(false, false, false)]  // a skip in flight or queued: the session position is not where the user is going
    [InlineData(true, true, false)]    // a start pending
    public void The_no_op_guard_applies_only_with_nothing_in_flight(bool coalescerIdle, bool startPending, bool expected)
    {
        // At 8.2 s with a skip to 18 s in flight, a pick of the chapter at 8 s must still seek (pre-flight F4).
        Assert.Equal(expected, ChapterJump.MayShortCircuit(S(8), S(8.2), coalescerIdle, startPending));
    }

    [Fact]
    public void A_far_target_is_never_short_circuited()
    {
        Assert.False(ChapterJump.MayShortCircuit(S(20), S(8.2), coalescerIdle: true, startPending: false));
    }
}
