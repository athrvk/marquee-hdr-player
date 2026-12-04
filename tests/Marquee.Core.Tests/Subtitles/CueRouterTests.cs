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
        Assert.Equal(spanning with { Start = TimeSpan.Zero, Duration = TimeSpan.FromSeconds(2) }, SubtitleCue.ClampToOrigin(spanning));

        Assert.Null(SubtitleCue.ClampToOrigin(new SubtitleCue(A, TimeSpan.FromSeconds(-2), TimeSpan.FromSeconds(2), "ends at 0")));
        Assert.Null(SubtitleCue.ClampToOrigin(new SubtitleCue(A, TimeSpan.FromSeconds(-3), TimeSpan.FromSeconds(1), "over")));

        var ordinary = new SubtitleCue(A, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), "fine");
        Assert.Same(ordinary, SubtitleCue.ClampToOrigin(ordinary));
        var atZero = new SubtitleCue(A, TimeSpan.Zero, TimeSpan.FromSeconds(1), "at zero");
        Assert.Same(atZero, SubtitleCue.ClampToOrigin(atZero));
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

            var clamped = SubtitleCue.ClampToOrigin(SubtitleCue.FromDecoded(A, TimeSpan.FromSeconds(-3), none, "began before 0"));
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
        Assert.False(SubtitleCue.ClampToOrigin(timed with { Start = TimeSpan.FromSeconds(-1) })!.OpenEnded);
        Assert.False(SubtitleCue.FromDecoded(A, TimeSpan.Zero, TimeSpan.FromSeconds(2), "short").OpenEnded);
    }

    [Fact]
    public void FromPicture_without_a_duration_is_open_ended_for_60_s()
    {
        foreach (TimeSpan? none in new TimeSpan?[] { null, TimeSpan.Zero })
        {
            var cue = SubtitleCue.FromPicture(A, TimeSpan.FromSeconds(4), none, 17, clear: false);
            Assert.True(cue.OpenEnded);
            Assert.Equal(SubtitleCue.MaxOpenPictureDuration, cue.Duration);
            Assert.Equal(TimeSpan.FromSeconds(60), cue.Duration);
            Assert.Equal(17, cue.PictureId);
            Assert.True(cue.IsPicture);
            Assert.False(cue.IsClear);
            Assert.Equal("", cue.Text);
        }
        Assert.True(SubtitleCue.FromPicture(A, TimeSpan.Zero, null, 18, clear: true).IsClear);
    }

    [Fact]
    public void FromPicture_with_a_duration_keeps_it()
    {
        var cue = SubtitleCue.FromPicture(A, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(2.5), 17, clear: false);
        Assert.False(cue.OpenEnded);
        Assert.Equal(TimeSpan.FromSeconds(2.5), cue.Duration);
        Assert.Equal(TimeSpan.FromSeconds(4), cue.Start);
        Assert.False(SubtitleCue.FromDecoded(A, TimeSpan.Zero, TimeSpan.FromSeconds(1), "text").IsPicture);
    }

    [Fact]
    public void ClampToOrigin_keeps_the_picture_id_and_flags()
    {
        foreach (bool clear in new[] { false, true })
        {
            var cue = SubtitleCue.FromPicture(A, TimeSpan.FromSeconds(-1), null, 42, clear);
            var clamped = SubtitleCue.ClampToOrigin(cue);
            Assert.NotNull(clamped);
            Assert.Equal(TimeSpan.Zero, clamped!.Start);
            Assert.Equal(TimeSpan.FromSeconds(59), clamped.Duration);
            Assert.Equal(42, clamped.PictureId);
            Assert.True(clamped.OpenEnded);
            Assert.Equal(clear, clamped.IsClear);
            Assert.Equal(A, clamped.StreamIndex);
        }
    }

    private static (CueRouter Router, List<ShownPicture?> Pictures, List<string?> Texts) MakePictures()
    {
        var (router, texts) = Make();
        var pictures = new List<ShownPicture?>();
        router.PictureChanged += p => pictures.Add(p);
        return (router, pictures, texts);
    }

    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public void A_picture_cue_shows_its_picture_on_the_presented_track()
    {
        var (router, pictures, texts) = MakePictures();
        router.Show(A);
        Assert.Empty(pictures); // nothing to show yet: no null event either

        router.EnterPicture(A, "p1", S(1), 7, clear: false, replacedByNext: true);

        Assert.Equal(new ShownPicture(A, 7), router.Picture);
        Assert.Equal(new ShownPicture?[] { new ShownPicture(A, 7) }, pictures);
        Assert.Null(router.Text);
        Assert.Empty(texts);
    }

    [Fact]
    public void A_later_picture_replaces_the_earlier_one()
    {
        var (router, pictures, _) = MakePictures();
        router.Show(A);
        router.EnterPicture(A, "p1", S(1), 1, clear: false, replacedByNext: false);
        router.EnterPicture(A, "p2", S(3), 2, clear: false, replacedByNext: false);
        Assert.Equal(new ShownPicture(A, 2), router.Picture);

        router.EnterPicture(A, "p3", S(4), 3, clear: false, replacedByNext: true);
        Assert.Equal(new ShownPicture(A, 3), router.Picture);
        Assert.Equal(new ShownPicture?[] { new(A, 1), new(A, 2), new(A, 3) }, pictures);
    }

    [Fact]
    public void A_clear_shows_nothing()
    {
        var (router, pictures, _) = MakePictures();
        router.Show(A);
        router.EnterPicture(A, "p1", S(1), 1, clear: false, replacedByNext: true);
        router.EnterPicture(A, "c2", S(3), 2, clear: true, replacedByNext: true);

        Assert.Null(router.Picture);
        Assert.Equal(new ShownPicture?[] { new(A, 1), null }, pictures);

        router.EnterPicture(A, "p3", S(5), 3, clear: false, replacedByNext: true);
        Assert.Equal(new ShownPicture(A, 3), router.Picture);
    }

    [Fact]
    public void Out_of_order_entries_leave_the_latest_start_on_screen()
    {
        var (router, pictures, _) = MakePictures();
        router.Show(A);
        router.EnterPicture(A, "b", S(5), 2, clear: false, replacedByNext: false);
        router.EnterPicture(A, "a", S(3), 1, clear: false, replacedByNext: true); // re-entered late, after a seek

        Assert.Equal(new ShownPicture(A, 2), router.Picture);
        router.Exit(A, "a"); // a was dropped: its exit changes nothing
        Assert.Equal(new ShownPicture(A, 2), router.Picture);
        router.Exit(A, "b"); // and a does not come back
        Assert.Null(router.Picture);
        Assert.Equal(new ShownPicture?[] { new(A, 2), null }, pictures);
    }

    [Fact]
    public void An_exit_of_the_winner_shows_the_next_latest_active()
    {
        var (router, pictures, _) = MakePictures();
        router.Show(A);
        router.EnterPicture(A, "late", S(3), 2, clear: false, replacedByNext: false);
        router.EnterPicture(A, "early", S(1), 1, clear: false, replacedByNext: false); // out of order, with a duration: kept
        Assert.Equal(new ShownPicture(A, 2), router.Picture);

        router.Exit(A, "late");
        Assert.Equal(new ShownPicture(A, 1), router.Picture);
        router.Exit(A, "early");
        Assert.Null(router.Picture);
        Assert.Equal(new ShownPicture?[] { new(A, 2), new(A, 1), null }, pictures);
    }

    [Fact]
    public void An_open_ended_picture_is_dropped_when_a_later_one_enters()
    {
        var (router, pictures, _) = MakePictures();
        router.Show(A);
        router.EnterPicture(A, "open", S(1), 1, clear: false, replacedByNext: true);
        router.EnterPicture(A, "timed", S(3), 2, clear: false, replacedByNext: false);
        Assert.Equal(new ShownPicture(A, 2), router.Picture);

        router.Exit(A, "timed");
        Assert.Null(router.Picture);
        router.Exit(A, "open"); // its late exit raises nothing
        Assert.Equal(new ShownPicture?[] { new(A, 1), new(A, 2), null }, pictures);
    }

    [Fact]
    public void An_open_ended_cue_with_an_earlier_start_than_an_active_cue_is_dropped_at_once()
    {
        var (router, pictures, _) = MakePictures();
        router.Show(A);
        router.EnterPicture(A, "late", S(5), 3, clear: false, replacedByNext: false);
        router.EnterPicture(A, "first", S(1), 1, clear: false, replacedByNext: true); // dropped at once: 5 s is active
        router.EnterPicture(A, "second", S(3), 2, clear: false, replacedByNext: true); // dropped at once, too

        router.Exit(A, "late");
        Assert.Null(router.Picture);
        Assert.Equal(new ShownPicture?[] { new(A, 3), null }, pictures);
    }

    [Fact]
    public void A_picture_entering_again_with_the_same_id_replaces_itself()
    {
        var (router, pictures, _) = MakePictures();
        router.Show(A);
        router.EnterPicture(A, "p1", S(1), 1, clear: false, replacedByNext: false);
        router.EnterPicture(A, "p1", S(1), 1, clear: false, replacedByNext: false);
        router.Exit(A, "p1");
        Assert.Null(router.Picture);
        Assert.Equal(new ShownPicture?[] { new(A, 1), null }, pictures);
    }

    [Fact]
    public void Two_pictures_with_the_same_start_show_the_higher_id()
    {
        var (router, _, _) = MakePictures();
        router.Show(A);
        router.EnterPicture(A, "x", S(2), 1, clear: false, replacedByNext: false);
        router.EnterPicture(A, "y", S(2), 2, clear: false, replacedByNext: false);
        Assert.Equal(new ShownPicture(A, 2), router.Picture);
        router.Exit(A, "y");
        Assert.Equal(new ShownPicture(A, 1), router.Picture);
    }

    [Fact]
    public void An_equal_start_is_won_by_the_higher_id_whatever_the_entry_order()
    {
        var (router, _, _) = MakePictures();
        router.Show(A);
        router.EnterPicture(A, "y", S(2), 2, clear: false, replacedByNext: false);
        router.EnterPicture(A, "x", S(2), 1, clear: false, replacedByNext: false); // entered last, read first
        Assert.Equal(new ShownPicture(A, 2), router.Picture);
        router.Exit(A, "y");
        Assert.Equal(new ShownPicture(A, 1), router.Picture);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_event_and_its_clear_both_clamped_to_the_origin_show_nothing_in_either_entry_order(bool eventFirst)
    {
        // A PGS event open from -30 s (id 1) and its clear at -10 s (id 2, read later): both start at 0 after the clamp, and
        // Media Foundation's enter order at equal times is unspecified. The clear wins by its higher id.
        var (router, pictures, _) = MakePictures();
        router.Show(A);
        void Event() => router.EnterPicture(A, "0:0:1:pic1:open", S(0), 1, clear: false, replacedByNext: true);
        void Clear() => router.EnterPicture(A, "0:0:2:clear2:open", S(0), 2, clear: true, replacedByNext: true);
        if (eventFirst) { Event(); Clear(); }
        else { Clear(); Event(); }

        Assert.Null(router.Picture);
        Assert.Equal(eventFirst ? new ShownPicture?[] { new(A, 1), null } : [], pictures);
    }

    [Fact]
    public void Switching_between_a_picture_track_and_a_text_track_swaps_what_shows()
    {
        var (router, pictures, texts) = MakePictures();
        router.Show(A);
        router.EnterPicture(A, "p1", S(1), 7, clear: false, replacedByNext: true);
        router.Enter(B, "b1", "Privet");

        router.Show(B);
        Assert.Equal("Privet", router.Text);
        Assert.Null(router.Picture);

        router.Show(A);
        Assert.Null(router.Text);
        Assert.Equal(new ShownPicture(A, 7), router.Picture);

        Assert.Equal(new ShownPicture?[] { new(A, 7), null, new(A, 7) }, pictures);
        Assert.Equal(new string?[] { "Privet", null }, texts);
    }

    [Fact]
    public void Picture_cues_on_a_track_not_presented_change_nothing_on_screen()
    {
        var (router, pictures, texts) = MakePictures();
        router.Show(A);
        router.Enter(A, "a1", "Hello");
        router.EnterPicture(B, "p1", S(1), 7, clear: false, replacedByNext: true);
        router.EnterPicture(B, "p2", S(2), 8, clear: false, replacedByNext: false);
        router.Exit(B, "p2");

        Assert.Equal("Hello", router.Text);
        Assert.Null(router.Picture);
        Assert.Empty(pictures);
        Assert.Equal(new string?[] { "Hello" }, texts);

        router.EnterPicture(4, "unknown", S(1), 9, clear: false, replacedByNext: false); // not a track of this source
        Assert.Empty(pictures);
    }

    [Fact]
    public void ClearCurrent_blanks_the_picture()
    {
        var (router, pictures, _) = MakePictures();
        router.Show(A);
        router.EnterPicture(A, "p1", S(1), 7, clear: false, replacedByNext: false);

        router.ClearCurrent();
        Assert.Null(router.Picture);
        Assert.True(router.IsPresented(A));

        router.Exit(A, "p1"); // the forgotten cue's late exit
        router.ClearCurrent(); // nothing showing: no event
        Assert.Equal(new ShownPicture?[] { new(A, 7), null }, pictures);

        router.EnterPicture(A, "p1", S(1), 7, clear: false, replacedByNext: false); // re-entered at the new position
        Assert.Equal(new ShownPicture(A, 7), router.Picture);
    }

    [Fact]
    public void PresentedChanged_fires_only_on_a_change()
    {
        var (router, _, _) = MakePictures();
        var presented = new List<int?>();
        router.PresentedChanged += s => presented.Add(s);

        router.Show(A);
        router.Show(A);
        router.Show(B);
        router.ClearCurrent();
        router.Show(null);
        router.Show(null);
        Assert.Throws<ArgumentException>(() => router.Show(4));

        Assert.Equal(new int?[] { A, B, null }, presented);
    }

    [Fact]
    public void PresentedChanged_is_raised_after_the_text_and_picture_are_updated()
    {
        var (router, _, _) = MakePictures();
        router.EnterPicture(A, "p1", S(1), 7, clear: false, replacedByNext: false);
        router.Enter(B, "b1", "Privet");
        var seen = new List<(int?, string?, ShownPicture?)>();
        router.PresentedChanged += s => seen.Add((s, router.Text, router.Picture));

        router.Show(A);
        router.Show(B);

        Assert.Equal(new (int?, string?, ShownPicture?)[] { (A, null, new ShownPicture(A, 7)), (B, "Privet", null) }, seen);
    }

    // ---- A seek that lands past what was read (M8 final wave, item A) ----
    // The landing and the read position R are on the cue timeline (0-based). A PGS event read before the seek may have its
    // clear in the unread gap between R and the landing, and Media Foundation re-enters it there (its 60 s window covers the
    // landing): it would stay up until the track's next event. So after such a landing an open-ended event read by R is
    // skipped (a missed line instead of a stale one).

    [Fact]
    public void After_a_landing_past_the_read_position_an_open_ended_event_read_before_it_is_skipped()
    {
        var (router, pictures, _) = MakePictures();
        router.Show(A);
        router.ClearCurrent(landing: S(110), readPosition: S(104));

        var entry = router.EnterPicture(A, "l1", S(99), 1, clear: false, replacedByNext: true);

        Assert.Equal(PictureEntry.SkippedPastRead, entry);
        Assert.Null(router.Picture);
        Assert.Empty(pictures);
    }

    [Fact]
    public void A_landing_within_the_read_position_skips_nothing()
    {
        var (router, _, _) = MakePictures();
        router.Show(A);
        router.ClearCurrent(landing: S(103), readPosition: S(104));
        Assert.Equal(PictureEntry.Entered, router.EnterPicture(A, "l1", S(99), 1, clear: false, replacedByNext: true));
        Assert.Equal(new ShownPicture(A, 1), router.Picture);

        // Landing exactly at the read position is within it too.
        router.ClearCurrent(landing: S(104), readPosition: S(104));
        Assert.Equal(PictureEntry.Entered, router.EnterPicture(A, "l1", S(99), 1, clear: false, replacedByNext: true));
        Assert.Equal(new ShownPicture(A, 1), router.Picture);

        // No read position (no subtitle packet was read before the seek): nothing to skip.
        router.ClearCurrent(landing: S(110), readPosition: null);
        Assert.Equal(PictureEntry.Entered, router.EnterPicture(A, "l1", S(99), 1, clear: false, replacedByNext: true));
        Assert.Equal(new ShownPicture(A, 1), router.Picture);
    }

    [Fact]
    public void Clears_timed_events_and_text_are_never_skipped()
    {
        var (router, _, _) = MakePictures();
        router.Show(A);
        router.ClearCurrent(landing: S(110), readPosition: S(104));

        // A timed event (VobSub: it came with a duration, so its end is known) shows.
        Assert.Equal(PictureEntry.Entered, router.EnterPicture(A, "t", S(98), 1, clear: false, replacedByNext: false));
        Assert.Equal(new ShownPicture(A, 1), router.Picture);
        // A clear read before the read position enters (and wins over the earlier event).
        Assert.Equal(PictureEntry.Entered, router.EnterPicture(A, "c", S(100), 2, clear: true, replacedByNext: true));
        Assert.Null(router.Picture);
        // A text cue on another track is untouched.
        router.Enter(B, "b1", "Privet");
        router.Show(B);
        Assert.Equal("Privet", router.Text);
    }

    [Fact]
    public void An_event_at_the_read_position_is_skipped_one_after_it_is_not()
    {
        var (router, _, _) = MakePictures();
        router.Show(A);
        router.ClearCurrent(landing: S(110), readPosition: S(104));

        // At R: it was the last packet read before the seek (a PGS event starts at its packet's time), so it was read too.
        Assert.Equal(PictureEntry.SkippedPastRead, router.EnterPicture(A, "at", S(104), 1, clear: false, replacedByNext: true));
        Assert.Null(router.Picture);
        // After R: read after the seek, so its clear comes in reading order.
        Assert.Equal(PictureEntry.Entered, router.EnterPicture(A, "after", S(108), 2, clear: false, replacedByNext: true));
        Assert.Equal(new ShownPicture(A, 2), router.Picture);
    }

    [Fact]
    public void The_last_event_read_before_the_seek_with_its_clear_unread_is_not_left_stale()
    {
        // Read before the seek: L1 at 99, its clear at 103, then L2 at 104, the last packet (R = 104); L2's clear is unread. The
        // skip lands at 110, and Media Foundation re-enters all three (their 60 s windows cover the landing).
        var (router, pictures, _) = MakePictures();
        router.Show(A);
        router.ClearCurrent(landing: S(110), readPosition: S(104));

        Assert.Equal(PictureEntry.SkippedPastRead, router.EnterPicture(A, "l1", S(99), 1, clear: false, replacedByNext: true));
        Assert.Equal(PictureEntry.Entered, router.EnterPicture(A, "c1", S(103), 2, clear: true, replacedByNext: true));
        Assert.Equal(PictureEntry.SkippedPastRead, router.EnterPicture(A, "l2", S(104), 3, clear: false, replacedByNext: true));

        Assert.Null(router.Picture); // a missed line, not L2 left up
        Assert.DoesNotContain(pictures, p => p is not null); // nothing was shown at any point
    }

    [Fact]
    public void The_skip_is_scoped_to_its_landing()
    {
        var (router, _, _) = MakePictures();
        router.Show(A);
        // l1's clear was read, so l1 is no suspect: the seek back below lands at 100, after l1's start, so l1's entry there is a
        // re-entry, which would skip a suspect (see the suspect tests below).
        router.NotePictureAdded(A, S(103));
        router.ClearCurrent(landing: S(110), readPosition: S(104));
        Assert.Equal(PictureEntry.SkippedPastRead, router.EnterPicture(A, "l1", S(99), 1, clear: false, replacedByNext: true));

        // The next landing (here a seek back, within what was read) replaces the skip: the event shows again.
        router.ClearCurrent(landing: S(100), readPosition: S(120));
        Assert.Equal(PictureEntry.Entered, router.EnterPicture(A, "l1", S(99), 1, clear: false, replacedByNext: true));
        Assert.Equal(new ShownPicture(A, 1), router.Picture);

        // A plain clear (no landing to judge) disarms it too.
        router.ClearCurrent(landing: S(110), readPosition: S(104));
        router.ClearCurrent();
        Assert.Equal(PictureEntry.Entered, router.EnterPicture(A, "l1", S(99), 1, clear: false, replacedByNext: true));
        Assert.Equal(new ShownPicture(A, 1), router.Picture);

        // So does a failed seek's disarm, which leaves the screen as it is.
        router.ClearCurrent(landing: S(110), readPosition: S(104));
        Assert.Equal(PictureEntry.Entered, router.EnterPicture(A, "l2", S(105), 2, clear: false, replacedByNext: true));
        router.DisarmSkip();
        Assert.Equal(new ShownPicture(A, 2), router.Picture);
        Assert.Equal(PictureEntry.Entered, router.EnterPicture(A, "l1", S(99), 1, clear: false, replacedByNext: true));
    }

    // ---- An event whose end was never read (M8 final wave, item A follow-up) ----
    // A skipped event stays on Media Foundation's track with its 60 s window and re-enters on later landings, which may arm
    // nothing (no subtitle packet read: R is none; or read past the landing: landing <= R). So an event skipped by the rule
    // above with no picture cue added on its track in (its start, the landing] is a suspect: its end lies in a gap that was
    // never read. Until a cue in that span is added, a suspect is skipped when a later seek's landing re-enters it (it started
    // before that landing), never when playback reaches it (that generation reads from at or before its start, so what ends it
    // is on the track or read ahead of playback).

    /// <summary>The skip at landing 110 with R = 104 of L2 at 104 (its clear unread): it becomes a suspect.</summary>
    private static CueRouter SkipL2(out List<ShownPicture?> pictures)
    {
        var (router, shown, _) = MakePictures();
        router.Show(A);
        router.NotePictureAdded(A, S(104));
        router.ClearCurrent(landing: S(110), readPosition: S(104));
        Assert.Equal(PictureEntry.SkippedPastRead, router.EnterPicture(A, "l2", S(104), 2, clear: false, replacedByNext: true));
        pictures = shown;
        return router;
    }

    [Fact]
    public void A_suspect_is_skipped_after_a_later_landing_with_nothing_read()
    {
        var router = SkipL2(out var pictures);

        // A second skip to 120 after a generation that delivered no subtitle packet: nothing is armed.
        router.ClearCurrent(landing: S(120), readPosition: null);

        Assert.Equal(PictureEntry.SkippedEndUnread, router.EnterPicture(A, "l2", S(104), 2, clear: false, replacedByNext: true));
        Assert.Null(router.Picture);
        Assert.DoesNotContain(pictures, p => p is not null);
    }

    [Fact]
    public void A_suspect_is_skipped_after_a_later_landing_within_what_was_read()
    {
        var router = SkipL2(out var pictures);

        // The generation after 110 read past 120 with no later cue on the track: landing <= R, nothing is armed.
        router.ClearCurrent(landing: S(120), readPosition: S(125));

        Assert.Equal(PictureEntry.SkippedEndUnread, router.EnterPicture(A, "l2", S(104), 2, clear: false, replacedByNext: true));
        Assert.Null(router.Picture);
        Assert.DoesNotContain(pictures, p => p is not null);
    }

    [Fact]
    public void A_cue_added_in_the_gap_later_resolves_the_suspect()
    {
        var router = SkipL2(out _);

        // A seek back read the gap: L2's clear at 107 was added, so L2's end is known again, and a landing at 105 (L2 already
        // started: a re-entry) lets it in.
        router.NotePictureAdded(A, S(107));
        router.ClearCurrent(landing: S(105), readPosition: S(120));

        Assert.Equal(PictureEntry.Entered, router.EnterPicture(A, "l2", S(104), 2, clear: false, replacedByNext: true));
        Assert.Equal(new ShownPicture(A, 2), router.Picture);
        // Its clear then wins as usual.
        Assert.Equal(PictureEntry.Entered, router.EnterPicture(A, "c2", S(107), 3, clear: true, replacedByNext: true));
        Assert.Null(router.Picture);
    }

    [Fact]
    public void An_event_whose_successor_was_already_added_is_skipped_but_no_suspect()
    {
        var (router, _, _) = MakePictures();
        router.Show(A);
        router.NotePictureAdded(A, S(104));
        router.NotePictureAdded(A, S(110)); // its successor, at the landing itself (the span includes the landing)
        router.ClearCurrent(landing: S(110), readPosition: S(104));
        Assert.Equal(PictureEntry.SkippedPastRead, router.EnterPicture(A, "l2", S(104), 2, clear: false, replacedByNext: true));

        router.ClearCurrent(landing: S(120), readPosition: null);

        Assert.Equal(PictureEntry.Entered, router.EnterPicture(A, "l2", S(104), 2, clear: false, replacedByNext: true));
        Assert.Equal(new ShownPicture(A, 2), router.Picture);
    }

    [Fact]
    public void Only_a_cue_on_its_track_within_its_start_and_the_landing_resolves_a_suspect()
    {
        var router = SkipL2(out _);

        router.NotePictureAdded(A, S(104)); // at its own start: not after it
        router.NotePictureAdded(A, S(112)); // past the landing (110): the gap is still unread
        router.NotePictureAdded(C, S(107)); // in the span, but on another track
        router.ClearCurrent(landing: S(120), readPosition: null);

        Assert.Equal(PictureEntry.SkippedEndUnread, router.EnterPicture(A, "l2", S(104), 2, clear: false, replacedByNext: true));
        Assert.Null(router.Picture);

        // Unresolved, but a seek back to before its start lets playback reach it: it shows, and the cue past the landing (its
        // clear at 112) ends it.
        router.ClearCurrent(landing: S(100), readPosition: S(125));
        Assert.Equal(PictureEntry.Entered, router.EnterPicture(A, "l2", S(104), 2, clear: false, replacedByNext: true));
        Assert.Equal(new ShownPicture(A, 2), router.Picture);
        Assert.Equal(PictureEntry.Entered, router.EnterPicture(A, "c2", S(112), 3, clear: true, replacedByNext: true));
        Assert.Null(router.Picture);
    }

    [Fact]
    public void A_suspect_whose_end_lies_past_the_landing_shows_when_playback_reaches_it()
    {
        // The re-review's trace: E at 104 read (R = 104), its clear C at 115 unread; → lands at 110, so E is a suspect. C is read
        // later (past the landing: it resolves nothing). A seek back to 100 then plays into E: it shows, and C clears it.
        var router = SkipL2(out _);
        router.NotePictureAdded(A, S(115)); // read by the generation after the skip

        router.ClearCurrent(landing: S(100), readPosition: S(116));

        Assert.Equal(PictureEntry.Entered, router.EnterPicture(A, "l2", S(104), 2, clear: false, replacedByNext: true));
        Assert.Equal(new ShownPicture(A, 2), router.Picture);
        Assert.Equal(PictureEntry.Entered, router.EnterPicture(A, "c2", S(115), 3, clear: true, replacedByNext: true));
        Assert.Null(router.Picture);
    }

    [Fact]
    public void A_suspect_shows_on_a_rewind_whose_reread_is_all_duplicates()
    {
        // An earlier pass played through: E at 104 and its clear C at 115 were added then. A seek back to 50 re-reads up to 104
        // (duplicates: nothing is added again), and → lands at 110 with R = 104. Nothing on the track lies in (104, 110], so E is
        // a suspect though C is on the track. A seek back to 100 re-reads only duplicates (no note arrives), yet E shows when
        // playback reaches it, and C clears it.
        var (router, _, _) = MakePictures();
        router.Show(A);
        router.NotePictureAdded(A, S(104));
        router.NotePictureAdded(A, S(115));
        router.ClearCurrent(landing: S(50), readPosition: S(120));
        router.ClearCurrent(landing: S(110), readPosition: S(104));
        Assert.Equal(PictureEntry.SkippedPastRead, router.EnterPicture(A, "l2", S(104), 2, clear: false, replacedByNext: true));

        router.ClearCurrent(landing: S(100), readPosition: S(104));

        Assert.Equal(PictureEntry.Entered, router.EnterPicture(A, "l2", S(104), 2, clear: false, replacedByNext: true));
        Assert.Equal(new ShownPicture(A, 2), router.Picture);
        Assert.Equal(PictureEntry.Entered, router.EnterPicture(A, "c2", S(115), 3, clear: true, replacedByNext: true));
        Assert.Null(router.Picture);
    }

    [Fact]
    public void A_suspect_entered_at_a_landing_on_its_start_is_a_playback_entry()
    {
        var router = SkipL2(out _);

        // A landing exactly at its start: it had not started yet, so playback reaches it.
        router.ClearCurrent(landing: S(104), readPosition: S(125));

        Assert.Equal(PictureEntry.Entered, router.EnterPicture(A, "l2", S(104), 2, clear: false, replacedByNext: true));
        Assert.Equal(new ShownPicture(A, 2), router.Picture);
    }

    [Fact]
    public void Other_events_are_unaffected_by_a_suspect()
    {
        var router = SkipL2(out _);
        router.ClearCurrent(landing: S(120), readPosition: null);

        Assert.Equal(PictureEntry.Entered, router.EnterPicture(A, "l3", S(119), 3, clear: false, replacedByNext: true));
        Assert.Equal(new ShownPicture(A, 3), router.Picture);
        // The suspect entering after it changes nothing (it would have lost to the later start anyway).
        Assert.Equal(PictureEntry.SkippedEndUnread, router.EnterPicture(A, "l2", S(104), 2, clear: false, replacedByNext: true));
        Assert.Equal(new ShownPicture(A, 3), router.Picture);
        // The same event start under another id (another cue) is not the suspect.
        Assert.Equal(PictureEntry.Entered, router.EnterPicture(A, "l2b", S(104), 4, clear: false, replacedByNext: true));
    }

    [Fact]
    public void A_suspect_is_known_by_its_track_and_picture_id_not_its_cue_id()
    {
        // M9: a re-time re-adds every cue under a new id (spec B2), so a suspect is its event (track, picture id), whatever id
        // the cue carries.
        var router = SkipL2(out _);
        router.ClearCurrent(landing: S(120), readPosition: null);

        Assert.Equal(PictureEntry.SkippedEndUnread, router.EnterPicture(A, "l2-readded", S(104), 2, clear: false, replacedByNext: true));
        // The same picture id on another track is another event.
        Assert.Equal(PictureEntry.Entered, router.EnterPicture(B, "b2", S(104), 2, clear: false, replacedByNext: true));
    }
}
