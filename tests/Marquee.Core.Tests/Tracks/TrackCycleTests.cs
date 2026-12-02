using Marquee.Core.Tracks;
using static Marquee.Core.Tests.Tracks.TrackTestData;

namespace Marquee.Core.Tests.Tracks;

public class TrackCycleTests
{
    static TrackCatalog Cat() => TrackCatalog.From(
        [Aud(1, "eng"), Aud(2, "fra"), Aud(3, "deu"), Sub(4, "eng"), Sub(5, "fra")], false);

    [Fact]
    public void NextAudio_moves_on_and_wraps()
    {
        var a = Cat().Audio;
        Assert.Equal(a[1], TrackCycle.NextAudio(a, a[0]));
        Assert.Equal(a[0], TrackCycle.NextAudio(a, a[2]));
    }

    [Fact]
    public void NextAudio_with_one_track_returns_it_and_with_none_null()
    {
        var a = TrackCatalog.From([Aud(1, "eng")], false).Audio;
        Assert.Equal(a[0], TrackCycle.NextAudio(a, a[0]));
        Assert.Null(TrackCycle.NextAudio([], null));
    }

    [Fact]
    public void NextAudio_with_no_current_starts_at_the_first()
    {
        var a = Cat().Audio;
        Assert.Equal(a[0], TrackCycle.NextAudio(a, null));
    }

    [Fact]
    public void NextSubtitle_goes_through_the_tracks_then_off_then_the_first()
    {
        var s = Cat().Subtitles;
        Assert.Equal(s[0], TrackCycle.NextSubtitle(s, null));
        Assert.Equal(s[1], TrackCycle.NextSubtitle(s, s[0]));
        Assert.Null(TrackCycle.NextSubtitle(s, s[1]));
    }

    [Fact]
    public void NextSubtitle_with_no_tracks_is_null()
    {
        Assert.Null(TrackCycle.NextSubtitle([], null));
    }

    [Fact]
    public void ToggleCaptions_off_then_last_else_first()
    {
        var s = Cat().Subtitles;
        Assert.Null(TrackCycle.ToggleCaptions(s, s[1], s[1]));
        Assert.Equal(s[1], TrackCycle.ToggleCaptions(s, null, s[1]));
        Assert.Equal(s[0], TrackCycle.ToggleCaptions(s, null, null));
        Assert.Null(TrackCycle.ToggleCaptions([], null, null));
    }

    [Fact]
    public void C_after_the_rule_picked_english_turns_off_then_english_again()
    {
        var cat = TrackCatalog.From([Aud(1, "fra"), Sub(2, "eng"), Sub(3, "fra")], false);
        var sel = new TrackSelection(cat, "en", cat.Audio[0]);
        Assert.Equal(2, sel.Subtitle?.StreamIndex);
        var off = TrackCycle.ToggleCaptions(cat.Subtitles, sel.Subtitle, sel.LastSubtitle);
        Assert.Null(off);
        sel.PickSubtitle(off);
        var on = TrackCycle.ToggleCaptions(cat.Subtitles, sel.Subtitle, sel.LastSubtitle);
        Assert.Equal(2, on?.StreamIndex);
    }

    [Fact]
    public void Three_presses_during_a_switch_queue_the_third_track()
    {
        var a = Cat().Audio;
        var cycle = new AudioCycle();
        foreach (var expected in new[] { a[1], a[2] })
        {
            var p = cycle.Press(a, a[0], canSwitchNow: false);
            Assert.False(p.ApplyNow);
            Assert.Equal(expected, p.Target);
            Assert.Equal(expected, cycle.Pending);
        }
        Assert.Equal(a[2], cycle.Pending);
        var third = cycle.Press(a, a[0], canSwitchNow: false);
        Assert.Equal(a[0], third.Target); // a third press wraps back to the selected track
    }

    [Fact]
    public void TakePending_returns_the_pending_track_unless_it_is_already_selected_and_clears_it()
    {
        var a = Cat().Audio;
        var cycle = new AudioCycle();
        cycle.Press(a, a[0], false);
        cycle.Press(a, a[0], false); // pending G
        Assert.Equal(a[2], cycle.TakePending(a[1]));
        Assert.Null(cycle.Pending);
        Assert.Null(cycle.TakePending(a[1]));

        cycle.Press(a, a[0], false); // pending F
        Assert.Null(cycle.TakePending(a[1])); // already selected
        Assert.Null(cycle.Pending);
    }

    [Fact]
    public void A_press_that_can_switch_now_applies_and_leaves_nothing_pending()
    {
        var a = Cat().Audio;
        var cycle = new AudioCycle();
        var p = cycle.Press(a, a[0], canSwitchNow: true);
        Assert.True(p.ApplyNow);
        Assert.Equal(a[1], p.Target);
        Assert.Null(cycle.Pending);
    }

    [Fact]
    public void A_press_with_one_track_that_cannot_switch_now_leaves_no_pending_track()
    {
        var one = Cat().Audio.Take(1).ToList();
        var cycle = new AudioCycle();
        var p = cycle.Press(one, one[0], canSwitchNow: false);
        Assert.False(p.ApplyNow);
        Assert.Null(cycle.Pending);
    }

    [Fact]
    public void Pressing_back_onto_the_selected_track_is_pending_and_taken_as_nothing()
    {
        var a = Cat().Audio;
        var cycle = new AudioCycle();
        cycle.Press(a, a[0], false); // F
        cycle.Press(a, a[0], false); // G
        cycle.Press(a, a[0], false); // E (the selected one)
        Assert.Null(cycle.TakePending(a[0]));
    }

    [Fact]
    public void No_tracks_means_no_target()
    {
        var p = new AudioCycle().Press([], null, true);
        Assert.Null(p.Target);
        Assert.False(p.ApplyNow);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public void An_audio_switch_starts_only_when_no_skip_seek_is_in_flight(bool can, bool skipInFlight, bool expected) =>
        Assert.Equal(expected, AudioCycle.CanSwitchNow(can, skipInFlight));

    [Fact]
    public void A_panel_audio_pick_clears_the_pending_A_so_an_older_press_never_overrides_it()
    {
        var a = Cat().Audio;
        var cycle = new AudioCycle();
        cycle.Press(a, a[0], canSwitchNow: false); // A during a switch: F queued
        Assert.Equal(a[1], cycle.Pending);
        cycle.Clear(); // then the user picks G in the panel: the newest intent wins
        Assert.Null(cycle.Pending);
        Assert.Null(cycle.TakePending(a[2])); // the landing finds nothing to apply over the pick
        var next = cycle.Press(a, a[2], canSwitchNow: true); // and a later A moves on from the pick, not from F
        Assert.Equal(a[0], next.Target);
    }

    [Fact]
    public void A_press_during_a_skip_seek_queues_and_applies_once_after_it()
    {
        var a = Cat().Audio;
        var cycle = new AudioCycle();
        var p = cycle.Press(a, a[0], AudioCycle.CanSwitchNow(true, skipSeekInFlight: true));
        Assert.False(p.ApplyNow);
        Assert.Equal(a[1], cycle.TakePending(a[0]));
        Assert.Null(cycle.TakePending(a[0]));
    }
}