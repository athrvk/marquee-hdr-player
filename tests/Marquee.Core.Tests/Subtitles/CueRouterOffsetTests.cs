using Marquee.Core.Subtitles;
using Marquee.Core.Tracks;

namespace Marquee.Core.Tests.Subtitles;

/// <summary>
/// The router with per-track offsets and epochs (M9, spec B2 and B4). Cue starts, the read position and landings stay in
/// content time; only a suspect's re-entry test (<c>E.start + Δs &lt; latest landing</c>) is on Media Foundation's clock.
/// </summary>
public class CueRouterOffsetTests
{
    // P: a picture track; T and U: text tracks.
    private const int P = 2, T = 3, U = 5;

    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    private static SubtitleTrack Track(int stream) => new(stream, "eng", $"track {stream}", false, false, false);

    private static (CueRouter Router, List<ShownPicture?> Pictures) Make()
    {
        var router = new CueRouter([Track(P), Track(T), Track(U)]);
        var pictures = new List<ShownPicture?>();
        router.PictureChanged += p => pictures.Add(p);
        return (router, pictures);
    }

    /// <summary>A router whose every track was re-timed once (epoch 1) to <paramref name="offsetMs"/>, track P presented.</summary>
    private static (CueRouter Router, List<ShownPicture?> Pictures) MakeAt(int offsetMs)
    {
        var (router, pictures) = Make();
        foreach (var stream in new[] { P, T, U }) router.SetTrackTiming(stream, 1, TimeSpan.FromMilliseconds(offsetMs));
        router.Show(P);
        return (router, pictures);
    }

    /// <summary>A picture cue's real id (epoch 1 by default): content start, serial = picture id.</summary>
    private static string PicId(double start, long pictureId, bool clear = false, bool open = true, int epoch = 1, int stream = P) =>
        CueId.Format(SubtitleCue.FromPicture(stream, S(start), open ? null : S(1), pictureId, clear), (int)pictureId, epoch);

    /// <summary>Enters a picture cue with its real id, the way <c>MediaPipeline.OnCueEntered</c> does.</summary>
    private static PictureEntry Enter(
        CueRouter router, double start, long pictureId, bool clear = false, bool open = true, int epoch = 1, int stream = P)
    {
        var id = PicId(start, pictureId, clear, open, epoch, stream);
        var info = CueId.Parse(id)!.Value;
        return router.EnterPicture(stream, id, info.Start, pictureId, info.IsClear, info.OpenEnded);
    }

    private static string TextId(int stream, double start, int serial, int epoch = 1) =>
        CueId.Format(SubtitleCue.FromDecoded(stream, S(start), S(2), "x"), serial, epoch);

    // ---- Epochs, ClearTrack and suspects across a re-time ----

    [Fact]
    public void Stale_epoch_enter_and_exit_are_dropped()
    {
        var (router, pictures) = Make();
        router.Show(T);
        var old = TextId(T, 4, 1, epoch: 0);
        router.Enter(T, old, "Old");
        Assert.Equal("Old", router.Text);

        router.SetTrackTiming(P, 1, S(2));
        router.SetTrackTiming(T, 1, S(2));
        Assert.Null(router.Text); // ClearTrack(T) blanked it

        // The old cue's late entry (Media Foundation may still raise it after the removal) and its exit change nothing.
        router.Enter(T, old, "Old");
        Assert.Null(router.Text);
        router.Enter(T, "not-an-id", "Unparsed"); // a parse failure counts as epoch 0
        Assert.Null(router.Text);

        var fresh = TextId(T, 4, 2);
        router.Enter(T, fresh, "New");
        Assert.Equal("New", router.Text);
        router.Exit(T, old); // the exit its own removal raises
        Assert.Equal("New", router.Text);
        router.Exit(T, fresh);
        Assert.Null(router.Text);

        // Pictures: a stale entry says so and shows nothing.
        router.Show(P);
        Assert.Equal(PictureEntry.StaleEpoch, Enter(router, 1, 7, epoch: 0));
        Assert.Null(router.Picture);
        Assert.Equal(PictureEntry.Entered, Enter(router, 1, 7));
        Assert.Equal(new ShownPicture(P, 7), router.Picture);
        router.Exit(P, PicId(1, 7, epoch: 0));
        Assert.Equal(new ShownPicture(P, 7), router.Picture);
        Assert.Equal(new ShownPicture?[] { new(P, 7) }, pictures);
    }

    [Fact]
    public void A_newer_epoch_than_the_tracks_is_not_stale()
    {
        // The retimer bumps its epoch before the UI step records it; nothing of the new epoch enters before that step, but
        // the filter drops only what is older.
        var (router, _) = Make();
        router.Show(T);
        router.Enter(T, TextId(T, 1, 1, epoch: 3), "Ahead");
        Assert.Equal("Ahead", router.Text);
    }

    [Fact]
    public void ClearTrack_keeps_the_skip_armed_and_other_tracks()
    {
        var (router, pictures) = Make();
        router.Show(P);
        router.ClearCurrent(landing: S(10), readPosition: S(6));
        Assert.Equal(PictureEntry.Entered, Enter(router, 9, 4, epoch: 0)); // after R: enters
        router.Enter(T, TextId(T, 9, 5, epoch: 0), "Other track");
        Assert.Equal(new ShownPicture(P, 4), router.Picture);

        router.ClearTrack(P);

        Assert.Null(router.Picture);
        Assert.Equal(PictureEntry.SkippedPastRead, Enter(router, 5, 6, epoch: 0)); // still armed
        Assert.Null(router.Picture);
        router.Show(T);
        Assert.Equal("Other track", router.Text);
        Assert.Equal(new ShownPicture?[] { new(P, 4), null }, pictures);
    }

    [Fact]
    public void ClearTrack_of_a_track_not_presented_changes_nothing_on_screen()
    {
        var (router, pictures) = Make();
        router.Show(T);
        router.Enter(T, TextId(T, 1, 1, epoch: 0), "Shown");
        Enter(router, 1, 2, epoch: 0);
        var texts = new List<string?>();
        router.TextChanged += t => texts.Add(t);

        router.ClearTrack(P);
        Assert.Equal("Shown", router.Text);
        Assert.Empty(texts);

        router.Show(P); // its picture was forgotten
        Assert.Null(router.Picture);
        Assert.Empty(pictures);
    }

    [Fact]
    public void Suspects_survive_a_re_time()
    {
        // The suspect is event 7 at 104 s, skipped at landing 110 with R = 104 under its epoch-0 id "2:…:1:pic7:open".
        var (router, _) = Make();
        router.Show(P);
        router.NotePictureAdded(P, S(104));
        router.ClearCurrent(landing: S(110), readPosition: S(104));
        var old = CueId.Format(SubtitleCue.FromPicture(P, S(104), null, 7, clear: false), 1);
        Assert.Equal("2:1040000000:1:pic7:open", old);
        Assert.Equal(PictureEntry.SkippedPastRead, router.EnterPicture(P, old, S(104), 7, clear: false, replacedByNext: true));

        router.SetTrackTiming(P, 1, S(2));
        router.ClearCurrent(landing: S(120), readPosition: null);

        // Re-added under a new id at epoch 1, it re-enters after the later landing (104 + 2 < 120): still a suspect.
        var fresh = CueId.Format(SubtitleCue.FromPicture(P, S(104), null, 7, clear: false), 9, epoch: 1);
        Assert.EndsWith(":e1:pic7:open", fresh);
        Assert.Equal(PictureEntry.SkippedEndUnread, router.EnterPicture(P, fresh, S(104), 7, clear: false, replacedByNext: true));
        Assert.Null(router.Picture);
    }

    [Fact]
    public void A_re_time_after_an_armed_landing_keeps_the_skip_and_the_suspects()
    {
        var (router, _) = Make();
        router.Show(P);
        router.ClearCurrent(landing: S(110), readPosition: S(104));
        Assert.Equal(PictureEntry.SkippedPastRead, Enter(router, 104, 2, epoch: 0)); // a suspect: nothing added after it

        router.SetTrackTiming(P, 1, S(-1));

        // The re-added stale events read before the seek are still skipped (the M8 bug would leave them up) ...
        Assert.Equal(PictureEntry.SkippedPastRead, Enter(router, 99, 1));
        // ... the suspect stays one (it re-enters under its new id: 104 - 1 < 110) ...
        Assert.Equal(PictureEntry.SkippedEndUnread, Enter(router, 104, 2));
        // ... and what was read after the landing shows.
        Assert.Equal(PictureEntry.Entered, Enter(router, 111, 3));
        Assert.Equal(new ShownPicture(P, 3), router.Picture);
    }

    [Fact]
    public void Per_track_offsets_never_retime_on_a_switch()
    {
        var (router, _) = Make();
        router.SetTrackTiming(T, 1, S(2));
        router.SetTrackTiming(U, 2, S(-1));

        router.Show(T);
        router.Enter(T, TextId(T, 1, 1), "T at epoch 1");
        router.Enter(U, TextId(U, 1, 2, epoch: 2), "U at epoch 2");
        router.Show(U);

        Assert.Equal("U at epoch 2", router.Text);
        Assert.Equal((S(2), S(-1), TimeSpan.Zero), (router.OffsetOf(T), router.OffsetOf(U), router.OffsetOf(P)));
        // No epoch moved: each track's current-epoch cues still enter, and its older ones are still stale.
        router.Enter(U, TextId(U, 2, 3, epoch: 1), "U at epoch 1");
        Assert.Equal("U at epoch 2", router.Text);
        router.Show(T);
        Assert.Equal("T at epoch 1", router.Text);
        router.Enter(T, TextId(T, 3, 4, epoch: 0), "T at epoch 0");
        Assert.Equal("T at epoch 1", router.Text);
    }

    [Fact]
    public void The_M8_origin_tie_still_shows_the_clear()
    {
        // A PGS event open from -30 s and its clear at -10 s: both placed at 0 at Δs 0 (the clamp), their ids keep the
        // content starts, and the clear wins in either entry order.
        foreach (bool eventFirst in new[] { true, false })
        {
            var (router, _) = Make();
            router.Show(P);
            PictureEntry Event() => Enter(router, -30, 1, epoch: 0);
            PictureEntry Clear() => Enter(router, -10, 2, clear: true, epoch: 0);
            if (eventFirst) { Event(); Clear(); }
            else { Clear(); Event(); }
            Assert.Null(router.Picture);
        }
    }

    [Fact]
    public void SetTrackTiming_on_an_unknown_stream_changes_nothing()
    {
        var (router, _) = Make();
        router.SetTrackTiming(42, 1, S(2)); // not a track of this source
        Assert.Equal(TimeSpan.Zero, router.OffsetOf(42));
        Assert.Equal(TimeSpan.Zero, router.OffsetOf(T));
    }

    // ---- M8's skip and suspect rules with Δs = +2 s and -1 s (spec B4; pre-flight F11: one theory per scenario) ----
    // The arm (landing > R), the skip (E.start <= R) and the suspect's span (E.start, landing] are in content time, so their
    // outcomes are the same at both offsets. Only the re-entry test moves: E.start + Δs < latest landing.

    /// <summary>The skip at landing 110 with R = 104 of event 2 at 104 (its clear unread): it becomes a suspect.</summary>
    private static CueRouter SkipL2(int offsetMs)
    {
        var (router, _) = MakeAt(offsetMs);
        router.NotePictureAdded(P, S(104));
        router.ClearCurrent(landing: S(110), readPosition: S(104));
        Assert.Equal(PictureEntry.SkippedPastRead, Enter(router, 104, 2));
        return router;
    }

    [Theory]
    [InlineData(2000)]
    [InlineData(-1000)]
    public void After_a_landing_past_the_read_position_an_open_ended_event_read_before_it_is_skipped(int offsetMs)
    {
        var (router, pictures) = MakeAt(offsetMs);
        router.ClearCurrent(landing: S(110), readPosition: S(104));

        Assert.Equal(PictureEntry.SkippedPastRead, Enter(router, 99, 1));
        Assert.Null(router.Picture);
        Assert.Empty(pictures);
    }

    [Theory]
    [InlineData(2000)]
    [InlineData(-1000)]
    public void The_skip_compares_content_starts_with_the_read_position(int offsetMs)
    {
        // Half a second either side of R: shifted by +2 s, 103.5 would pass R, and shifted by -1 s, 104.5 would fall under it.
        var (router, _) = MakeAt(offsetMs);
        router.ClearCurrent(landing: S(110), readPosition: S(104));

        Assert.Equal(PictureEntry.SkippedPastRead, Enter(router, 103.5, 1));
        Assert.Equal(PictureEntry.Entered, Enter(router, 104.5, 2));
        Assert.Equal(new ShownPicture(P, 2), router.Picture);
    }

    [Theory]
    [InlineData(2000)]
    [InlineData(-1000)]
    public void A_landing_within_the_read_position_skips_nothing(int offsetMs)
    {
        var (router, _) = MakeAt(offsetMs);
        router.ClearCurrent(landing: S(103), readPosition: S(104));
        Assert.Equal(PictureEntry.Entered, Enter(router, 99, 1));
        Assert.Equal(new ShownPicture(P, 1), router.Picture);

        router.ClearCurrent(landing: S(104), readPosition: S(104));
        Assert.Equal(PictureEntry.Entered, Enter(router, 99, 1));
        Assert.Equal(new ShownPicture(P, 1), router.Picture);

        router.ClearCurrent(landing: S(110), readPosition: null);
        Assert.Equal(PictureEntry.Entered, Enter(router, 99, 1));
        Assert.Equal(new ShownPicture(P, 1), router.Picture);
    }

    [Theory]
    [InlineData(2000)]
    [InlineData(-1000)]
    public void Clears_timed_events_and_text_are_never_skipped(int offsetMs)
    {
        var (router, _) = MakeAt(offsetMs);
        router.ClearCurrent(landing: S(110), readPosition: S(104));

        Assert.Equal(PictureEntry.Entered, Enter(router, 98, 1, open: false));
        Assert.Equal(new ShownPicture(P, 1), router.Picture);
        Assert.Equal(PictureEntry.Entered, Enter(router, 100, 2, clear: true));
        Assert.Null(router.Picture);
        router.Enter(T, TextId(T, 99, 3), "Privet");
        router.Show(T);
        Assert.Equal("Privet", router.Text);
    }

    [Theory]
    [InlineData(2000)]
    [InlineData(-1000)]
    public void An_event_at_the_read_position_is_skipped_one_after_it_is_not(int offsetMs)
    {
        var (router, _) = MakeAt(offsetMs);
        router.ClearCurrent(landing: S(110), readPosition: S(104));

        Assert.Equal(PictureEntry.SkippedPastRead, Enter(router, 104, 1));
        Assert.Null(router.Picture);
        Assert.Equal(PictureEntry.Entered, Enter(router, 108, 2));
        Assert.Equal(new ShownPicture(P, 2), router.Picture);
    }

    [Theory]
    [InlineData(2000)]
    [InlineData(-1000)]
    public void The_last_event_read_before_the_seek_with_its_clear_unread_is_not_left_stale(int offsetMs)
    {
        var (router, pictures) = MakeAt(offsetMs);
        router.ClearCurrent(landing: S(110), readPosition: S(104));

        Assert.Equal(PictureEntry.SkippedPastRead, Enter(router, 99, 1));
        Assert.Equal(PictureEntry.Entered, Enter(router, 103, 2, clear: true));
        Assert.Equal(PictureEntry.SkippedPastRead, Enter(router, 104, 3));

        Assert.Null(router.Picture);
        Assert.DoesNotContain(pictures, p => p is not null);
    }

    [Theory]
    [InlineData(2000)]
    [InlineData(-1000)]
    public void The_skip_is_scoped_to_its_landing(int offsetMs)
    {
        var (router, _) = MakeAt(offsetMs);
        router.NotePictureAdded(P, S(103)); // event 1's clear was read: no suspect
        router.ClearCurrent(landing: S(110), readPosition: S(104));
        Assert.Equal(PictureEntry.SkippedPastRead, Enter(router, 99, 1));

        router.ClearCurrent(landing: S(100), readPosition: S(120));
        Assert.Equal(PictureEntry.Entered, Enter(router, 99, 1));
        Assert.Equal(new ShownPicture(P, 1), router.Picture);

        router.ClearCurrent(landing: S(110), readPosition: S(104));
        router.ClearCurrent();
        Assert.Equal(PictureEntry.Entered, Enter(router, 99, 1));
        Assert.Equal(new ShownPicture(P, 1), router.Picture);

        router.ClearCurrent(landing: S(110), readPosition: S(104));
        Assert.Equal(PictureEntry.Entered, Enter(router, 105, 2));
        router.DisarmSkip();
        Assert.Equal(new ShownPicture(P, 2), router.Picture);
        Assert.Equal(PictureEntry.Entered, Enter(router, 99, 1));
    }

    [Theory]
    [InlineData(2000)]
    [InlineData(-1000)]
    public void A_suspect_is_skipped_after_a_later_landing_with_nothing_read(int offsetMs)
    {
        var router = SkipL2(offsetMs);
        router.ClearCurrent(landing: S(120), readPosition: null);

        Assert.Equal(PictureEntry.SkippedEndUnread, Enter(router, 104, 2));
        Assert.Null(router.Picture);
    }

    [Theory]
    [InlineData(2000)]
    [InlineData(-1000)]
    public void A_suspect_is_skipped_after_a_later_landing_within_what_was_read(int offsetMs)
    {
        var router = SkipL2(offsetMs);
        router.ClearCurrent(landing: S(120), readPosition: S(125));

        Assert.Equal(PictureEntry.SkippedEndUnread, Enter(router, 104, 2));
        Assert.Null(router.Picture);
    }

    [Theory]
    [InlineData(2000)]
    [InlineData(-1000)]
    public void A_cue_added_in_the_gap_later_resolves_the_suspect(int offsetMs)
    {
        var router = SkipL2(offsetMs);
        router.NotePictureAdded(P, S(107));
        router.ClearCurrent(landing: S(105), readPosition: S(120));

        Assert.Equal(PictureEntry.Entered, Enter(router, 104, 2));
        Assert.Equal(new ShownPicture(P, 2), router.Picture);
        Assert.Equal(PictureEntry.Entered, Enter(router, 107, 3, clear: true));
        Assert.Null(router.Picture);
    }

    [Theory]
    [InlineData(2000)]
    [InlineData(-1000)]
    public void An_event_whose_successor_was_already_added_is_skipped_but_no_suspect(int offsetMs)
    {
        var (router, _) = MakeAt(offsetMs);
        router.NotePictureAdded(P, S(104));
        router.NotePictureAdded(P, S(110));
        router.ClearCurrent(landing: S(110), readPosition: S(104));
        Assert.Equal(PictureEntry.SkippedPastRead, Enter(router, 104, 2));

        router.ClearCurrent(landing: S(120), readPosition: null);

        Assert.Equal(PictureEntry.Entered, Enter(router, 104, 2));
        Assert.Equal(new ShownPicture(P, 2), router.Picture);
    }

    [Theory]
    [InlineData(2000)]
    [InlineData(-1000)]
    public void Only_a_cue_on_its_track_within_its_start_and_the_landing_resolves_a_suspect(int offsetMs)
    {
        var router = SkipL2(offsetMs);
        router.NotePictureAdded(P, S(104));
        router.NotePictureAdded(P, S(112));
        router.NotePictureAdded(T, S(107));
        router.ClearCurrent(landing: S(120), readPosition: null);

        Assert.Equal(PictureEntry.SkippedEndUnread, Enter(router, 104, 2));
        Assert.Null(router.Picture);

        router.ClearCurrent(landing: S(100), readPosition: S(125));
        Assert.Equal(PictureEntry.Entered, Enter(router, 104, 2));
        Assert.Equal(new ShownPicture(P, 2), router.Picture);
        Assert.Equal(PictureEntry.Entered, Enter(router, 112, 3, clear: true));
        Assert.Null(router.Picture);
    }

    [Theory]
    [InlineData(2000)]
    [InlineData(-1000)]
    public void A_suspect_whose_end_lies_past_the_landing_shows_when_playback_reaches_it(int offsetMs)
    {
        var router = SkipL2(offsetMs);
        router.NotePictureAdded(P, S(115));

        router.ClearCurrent(landing: S(100), readPosition: S(116));

        Assert.Equal(PictureEntry.Entered, Enter(router, 104, 2));
        Assert.Equal(new ShownPicture(P, 2), router.Picture);
        Assert.Equal(PictureEntry.Entered, Enter(router, 115, 3, clear: true));
        Assert.Null(router.Picture);
    }

    [Theory]
    [InlineData(2000)]
    [InlineData(-1000)]
    public void A_suspect_shows_on_a_rewind_whose_reread_is_all_duplicates(int offsetMs)
    {
        var (router, _) = MakeAt(offsetMs);
        router.NotePictureAdded(P, S(104));
        router.NotePictureAdded(P, S(115));
        router.ClearCurrent(landing: S(50), readPosition: S(120));
        router.ClearCurrent(landing: S(110), readPosition: S(104));
        Assert.Equal(PictureEntry.SkippedPastRead, Enter(router, 104, 2));

        router.ClearCurrent(landing: S(100), readPosition: S(104));

        Assert.Equal(PictureEntry.Entered, Enter(router, 104, 2));
        Assert.Equal(new ShownPicture(P, 2), router.Picture);
        Assert.Equal(PictureEntry.Entered, Enter(router, 115, 3, clear: true));
        Assert.Null(router.Picture);
    }

    [Theory]
    [InlineData(2000)]
    [InlineData(-1000)]
    public void A_suspect_entered_at_a_landing_on_its_start_is_a_playback_entry(int offsetMs)
    {
        // "Its start" is on Media Foundation's clock: 104 s + Δs. At -1 s a landing at 104 s is past it: a re-entry.
        var shifted = S(104) + TimeSpan.FromMilliseconds(offsetMs);
        var router = SkipL2(offsetMs);
        router.ClearCurrent(landing: shifted, readPosition: S(125));

        Assert.Equal(PictureEntry.Entered, Enter(router, 104, 2));
        Assert.Equal(new ShownPicture(P, 2), router.Picture);

        // One tick past it, it had started: the landing re-entered it.
        router.ClearCurrent(landing: shifted + TimeSpan.FromTicks(1), readPosition: S(125));
        Assert.Equal(PictureEntry.SkippedEndUnread, Enter(router, 104, 2));
        Assert.Null(router.Picture);

        // And the content-time landing on its start: a playback entry only when Δs > 0.
        router.ClearCurrent(landing: S(104), readPosition: S(125));
        Assert.Equal(offsetMs > 0 ? PictureEntry.Entered : PictureEntry.SkippedEndUnread, Enter(router, 104, 2));
    }

    [Theory]
    [InlineData(2000)]
    [InlineData(-1000)]
    public void Other_events_are_unaffected_by_a_suspect(int offsetMs)
    {
        var router = SkipL2(offsetMs);
        router.ClearCurrent(landing: S(120), readPosition: null);

        Assert.Equal(PictureEntry.Entered, Enter(router, 119, 3));
        Assert.Equal(new ShownPicture(P, 3), router.Picture);
        Assert.Equal(PictureEntry.SkippedEndUnread, Enter(router, 104, 2));
        Assert.Equal(new ShownPicture(P, 3), router.Picture);
        // The same start on another event (another picture id) is not the suspect.
        Assert.Equal(PictureEntry.Entered, Enter(router, 104, 4));
    }
}
