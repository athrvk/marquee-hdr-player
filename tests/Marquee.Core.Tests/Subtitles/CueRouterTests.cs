using Marquee.Core.Subtitles;
using Marquee.Core.Tracks;

namespace Marquee.Core.Tests.Subtitles;

public class CueRouterTests
{
    private const int A = 3, B = 5, C = 8;

    private static (CueRouter Router, List<string?> Raised) Make()
    {
        var router = new CueRouter([Track(A, "eng"), Track(B, "rus"), Track(C, "fre")]);
        var raised = new List<string?>();
        router.TextChanged += t => raised.Add(t);
        return (router, raised);
    }

    private static SubtitleTrack Track(int stream, string lang) => new(stream, lang, lang, false, false, false);

    [Fact]
    public void The_presented_tracks_enter_and_exit_change_the_text_another_tracks_enter_does_not()
    {
        var (router, raised) = Make();
        router.Show(A);
        Assert.True(router.IsPresented(A));
        Assert.False(router.IsPresented(B));

        router.Enter(A, "a1", "Hello");
        Assert.Equal("Hello", router.Text);

        router.Enter(B, "b1", "Privet");
        Assert.Equal("Hello", router.Text);

        router.Exit(A, "a1");
        Assert.Null(router.Text);
        Assert.Equal(new string?[] { "Hello", null }, raised);
    }

    [Fact]
    public void Switching_to_another_track_while_a_cue_shows_clears_the_text()
    {
        var (router, raised) = Make();
        router.Show(A);
        router.Enter(A, "a1", "Hello");

        router.Show(B);

        Assert.Null(router.Text);
        Assert.True(router.IsPresented(B));
        Assert.False(router.IsPresented(A));
        Assert.Equal(new string?[] { "Hello", null }, raised);
    }

    [Fact]
    public void Switching_to_a_track_mid_cue_shows_its_current_cue()
    {
        var (router, raised) = Make();
        router.Show(A);
        router.Enter(B, "b1", "Privet"); // entered while B is not presented

        router.Show(B);

        Assert.Equal("Privet", router.Text);
        router.Exit(B, "b1");
        Assert.Null(router.Text);
        Assert.Equal(new string?[] { "Privet", null }, raised);
    }

    [Fact]
    public void An_exit_of_a_cue_that_is_not_current_leaves_the_text()
    {
        var (router, raised) = Make();
        router.Show(A);
        router.Enter(A, "a1", "First", replacedByNext: true); // no duration of its own: the next cue replaces it
        router.Enter(A, "a2", "Second");

        router.Exit(A, "a1");
        Assert.Equal("Second", router.Text);
        router.Exit(A, "never-entered");
        Assert.Equal("Second", router.Text);
        router.Exit(B, "a2"); // same id, other track
        Assert.Equal("Second", router.Text);

        router.Exit(A, "a2");
        Assert.Null(router.Text);
        Assert.Equal(new string?[] { "First", "Second", null }, raised);
    }

    [Fact]
    public void Two_cues_entered_together_on_the_presented_track_show_both_in_entry_order()
    {
        var (router, raised) = Make();
        router.Show(A);
        router.Enter(A, "ann", "- Ann");
        router.Enter(A, "bob", "- Bob");
        Assert.Equal("- Ann\n- Bob", router.Text);
        Assert.Equal(new string?[] { "- Ann", "- Ann\n- Bob" }, raised);
    }

    [Fact]
    public void A_nested_cues_exit_leaves_the_outer_cue_and_an_exited_cue_does_not_come_back()
    {
        var (router, _) = Make();
        router.Show(A);
        router.Enter(A, "outer", "Outer");
        router.Enter(A, "inner", "Inner");
        router.Exit(A, "inner");
        Assert.Equal("Outer", router.Text);
        router.Exit(A, "outer");
        Assert.Null(router.Text);
    }

    [Fact]
    public void Three_one_line_cues_show_only_the_newest_two_oldest_first()
    {
        var (router, _) = Make();
        router.Show(A);
        router.Enter(A, "1", "one");
        router.Enter(A, "2", "two");
        router.Enter(A, "3", "three");
        Assert.Equal("two\nthree", router.Text);
        router.Exit(A, "3");
        Assert.Equal("one\ntwo", router.Text);
    }

    [Fact]
    public void An_older_two_line_cue_does_not_fit_beside_a_newer_one_line_cue_and_a_two_line_newest_shows_alone()
    {
        var (router, _) = Make();
        router.Show(A);
        router.Enter(A, "old", "top\nbottom");
        router.Enter(A, "new", "new");
        Assert.Equal("new", router.Text);
        router.Enter(A, "wide", "w1\nw2");
        Assert.Equal("w1\nw2", router.Text);
    }

    [Fact]
    public void Cues_entering_on_another_track_change_nothing_until_that_track_is_presented()
    {
        var (router, raised) = Make();
        router.Show(A);
        router.Enter(B, "b1", "Privet");
        router.Enter(B, "b2", "Poka");
        Assert.Null(router.Text);
        Assert.Empty(raised);

        router.Show(B);
        Assert.Equal("Privet\nPoka", router.Text);
    }

    [Fact]
    public void A_reentered_cue_counts_as_newly_entered()
    {
        var (router, _) = Make();
        router.Show(A);
        router.Enter(A, "1", "one");
        router.Enter(A, "2", "two");
        router.Enter(A, "1", "one");
        Assert.Equal("two\none", router.Text);
    }

    [Fact]
    public void A_cue_without_a_duration_is_replaced_by_the_next_cue_not_joined_with_it()
    {
        var (router, _) = Make();
        router.Show(A);
        router.Enter(A, "open", "Open ended", replacedByNext: true);
        router.Enter(A, "timed", "Timed");
        Assert.Equal("Timed", router.Text);
        router.Exit(A, "open"); // its late exit is ignored
        Assert.Equal("Timed", router.Text);
    }

    [Fact]
    public void Show_null_clears_the_text_and_later_cues_change_nothing()
    {
        var (router, raised) = Make();
        router.Show(A);
        router.Enter(A, "a1", "Hello");

        router.Show(null);
        Assert.Null(router.Text);
        Assert.False(router.IsPresented(A));

        router.Enter(A, "a2", "Again");
        Assert.Null(router.Text);
        Assert.Equal(new string?[] { "Hello", null }, raised);
    }

    [Fact]
    public void A_cue_entering_again_after_a_backward_seek_shows_again()
    {
        var (router, raised) = Make();
        router.Show(A);
        router.Enter(A, "a1", "Hello");
        router.Exit(A, "a1");

        router.Enter(A, "a1", "Hello"); // Windows re-enters cues already shown after a seek back

        Assert.Equal("Hello", router.Text);
        Assert.Equal(new string?[] { "Hello", null, "Hello" }, raised);
    }

    [Fact]
    public void Track_ordinal_is_the_position_in_the_list_and_unknown_streams_throw()
    {
        var (router, _) = Make();
        Assert.Equal(0, router.TrackOrdinal(A));
        Assert.Equal(1, router.TrackOrdinal(B));
        Assert.Equal(2, router.TrackOrdinal(C));
        Assert.Throws<ArgumentException>(() => router.TrackOrdinal(4));
        Assert.Throws<ArgumentException>(() => router.Show(4));
        Assert.False(router.IsPresented(4));
    }

    [Fact]
    public void Showing_the_presented_track_again_changes_nothing()
    {
        var (router, raised) = Make();
        router.Show(A);
        router.Enter(A, "a1", "Hello");
        router.Show(A);
        Assert.Equal("Hello", router.Text);
        Assert.Equal(new string?[] { "Hello" }, raised);
    }

    [Fact]
    public void A_cue_starting_before_the_origin_is_shown_from_zero_or_dropped_when_it_ends_by_then()
    {
        var spanning = new SubtitleCue(A, TimeSpan.FromSeconds(-1), TimeSpan.FromSeconds(3), "spans");
        Assert.Equal(spanning with { Start = TimeSpan.Zero, Duration = TimeSpan.FromSeconds(2) }, CueRouter.ClampToOrigin(spanning));

        Assert.Null(CueRouter.ClampToOrigin(new SubtitleCue(A, TimeSpan.FromSeconds(-2), TimeSpan.FromSeconds(2), "ends at 0")));
        Assert.Null(CueRouter.ClampToOrigin(new SubtitleCue(A, TimeSpan.FromSeconds(-3), TimeSpan.FromSeconds(1), "over")));

        var ordinary = new SubtitleCue(A, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), "fine");
        Assert.Same(ordinary, CueRouter.ClampToOrigin(ordinary));
        var atZero = new SubtitleCue(A, TimeSpan.Zero, TimeSpan.FromSeconds(1), "at zero");
        Assert.Same(atZero, CueRouter.ClampToOrigin(atZero));
    }

    [Fact]
    public void Clearing_after_a_seek_blanks_the_line_keeps_the_presented_track_and_a_reentered_cue_shows_again()
    {
        var (router, raised) = Make();
        router.Show(A);
        router.Enter(A, "a1", "Hello");
        router.Enter(B, "b1", "Privet");

        router.ClearCurrent();
        Assert.Null(router.Text);
        Assert.True(router.IsPresented(A));
        Assert.Equal(new string?[] { "Hello", null }, raised);

        router.Exit(A, "a1"); // the old cue's late exit: nothing to clear
        router.ClearCurrent(); // nothing showing: no event
        Assert.Equal(new string?[] { "Hello", null }, raised);

        router.Show(B); // B's cue was cleared too
        Assert.Null(router.Text);
        router.Show(A);
        router.Enter(A, "a1", "Hello"); // Media Foundation re-enters the cue active at the new position
        Assert.Equal("Hello", router.Text);
        Assert.Equal(new string?[] { "Hello", null, "Hello" }, raised);
    }

    [Fact]
    public void A_cue_decoded_without_a_duration_is_open_ended_and_stays_so_through_the_origin_clamp()
    {
        foreach (TimeSpan? none in new TimeSpan?[] { null, TimeSpan.Zero })
        {
            var open = SubtitleCue.FromDecoded(A, TimeSpan.FromSeconds(4), none, "no duration");
            Assert.True(open.OpenEnded);
            Assert.Equal(SubtitleCue.MaxOpenDuration, open.Duration);

            var clamped = CueRouter.ClampToOrigin(SubtitleCue.FromDecoded(A, TimeSpan.FromSeconds(-3), none, "began before 0"));
            Assert.NotNull(clamped);
            Assert.True(clamped!.OpenEnded);
            Assert.Equal(TimeSpan.FromSeconds(7), clamped.Duration); // shortened, still open-ended
        }
    }

    [Fact]
    public void A_cue_with_a_duration_is_not_open_ended_even_when_it_lasts_as_long_as_the_open_limit()
    {
        var timed = SubtitleCue.FromDecoded(A, TimeSpan.FromSeconds(4), SubtitleCue.MaxOpenDuration, "ten seconds");
        Assert.False(timed.OpenEnded);
        Assert.False(CueRouter.ClampToOrigin(timed with { Start = TimeSpan.FromSeconds(-1) })!.OpenEnded);
        Assert.False(SubtitleCue.FromDecoded(A, TimeSpan.Zero, TimeSpan.FromSeconds(2), "short").OpenEnded);
    }
}
