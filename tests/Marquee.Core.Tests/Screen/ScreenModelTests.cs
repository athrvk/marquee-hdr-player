using Marquee.Core.Playback;
using Marquee.Core.Screen;
using Marquee.Core.Update;
using Microsoft.Extensions.Time.Testing;

namespace Marquee.Core.Tests.Screen;

public class ScreenModelTests
{
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    /// <param name="started">
    /// True (most tests): playback has been Playing once, so a Paused state is a pause. False: still opening.
    /// </param>
    private static (ScreenModel Model, FakeTimeProvider Clock, List<ScreenState> Seen) Create(bool started = true)
    {
        var clock = new FakeTimeProvider();
        var model = new ScreenModel(clock);
        if (started) model.OnPlaying(); // before subscribing: it changes no visible state
        var seen = new List<ScreenState>();
        model.Changed += () => seen.Add(model.State);
        return (model, clock, seen);
    }

    // ---- precedence ----

    [Fact]
    public void Starts_clean()
    {
        var (m, _, _) = Create();
        Assert.Equal(new ScreenState(Card.None, false, false, false, false, null, null, Retrying: false), m.State);
    }

    // ---- the ready screen and the first-run card (M5) ----

    [Fact]
    public void The_ready_screen_never_shows_the_bar_and_keeps_the_cursor()
    {
        var (m, clock, _) = Create(started: false);
        m.SetReady(true);
        Assert.True(m.State.CursorVisible);
        m.PointerMoved();
        Assert.False(m.State.BarVisible);
        clock.Advance(ScreenModel.IdleHide * 2);
        Assert.True(m.State.CursorVisible); // nothing plays: the cursor never hides
        Assert.Equal(Card.None, m.State.Card);
        m.SetReady(false); // a source opens from the ready screen
        m.PointerMoved();
        Assert.True(m.State.BarVisible);
    }

    [Fact]
    public void The_first_run_card_keeps_the_cursor_and_leaves_the_playback_card_as_it_is()
    {
        var (m, clock, seen) = Create();
        m.SetPaused(true);
        m.SetSetupCardOpen(true);
        Assert.True(m.State.SetupCard);
        Assert.Equal(Card.Paused, m.State.Card); // the keys still act on the paused card under it
        Assert.True(m.State.CursorVisible);
        m.SetPaused(false);
        m.PointerMoved();
        clock.Advance(ScreenModel.IdleHide * 2);
        Assert.True(m.State.CursorVisible); // the card's buttons stay reachable
        m.SetSetupCardOpen(false);
        Assert.False(m.State.SetupCard);
        Assert.False(m.State.CursorVisible);
        Assert.Contains(seen, s => s.SetupCard);
    }

    [Fact]
    public void Error_outranks_the_setup_card()
    {
        var (m, _, _) = Create();
        m.SetSetupCardOpen(true);
        m.OnSourceError("The stream stopped");
        Assert.Equal(Card.Error, m.State.Card);
        Assert.False(m.State.SetupCard); // one card: the error card, with its own dim only
        Assert.True(m.State.CursorVisible);
        m.Retrying(true); // reconnecting is the error card too
        Assert.False(m.State.SetupCard);
        m.Retrying(false); // the new media attached: the first-run card comes back
        Assert.Equal(Card.None, m.State.Card);
        Assert.True(m.State.SetupCard);
        m.OnSourceError("The stream stopped");
        m.ClearError();
        Assert.True(m.State.SetupCard);
    }

    [Fact]
    public void The_setup_card_outranks_the_finished_and_paused_cards_without_changing_them()
    {
        var (m, _, _) = Create();
        m.SetSetupCardOpen(true);
        m.SetPaused(true);
        Assert.True(m.State.SetupCard);
        Assert.Equal(Card.Paused, m.State.Card); // Space still plays, Enter still acts on it
        m.OnEnded();
        Assert.True(m.State.SetupCard);
        Assert.Equal(Card.Finished, m.State.Card);
    }

    [Fact]
    public void The_buffering_line_still_shows_with_the_setup_card()
    {
        var (m, _, _) = Create();
        m.SetSetupCardOpen(true);
        m.SetBufferingLine(true);
        Assert.True(m.State.SetupCard);
        Assert.True(m.State.BufferingLine); // the view places it below the first-run card
    }

    [Fact]
    public void The_notice_still_shows_with_the_setup_card()
    {
        var (m, clock, _) = Create();
        m.SetSetupCardOpen(true);
        m.ShowNotice(Notices.Resumed(new TimeSpan(0, 42, 10), new TimeSpan(1, 50, 41)), Notices.ResumedLife);
        Assert.True(m.State.SetupCard);
        Assert.Equal("Resumed from 0:42:10 · Home to start over", m.State.Notice); // the view places it below the card
        Assert.Equal(NoticeSpot.BelowSetupCard, NoticePlacement.For(m.State));
        clock.Advance(Notices.ResumedLife - TimeSpan.FromTicks(1));
        Assert.NotNull(m.State.Notice);
        clock.Advance(TimeSpan.FromTicks(1));
        Assert.Null(m.State.Notice);
    }

    [Fact]
    public void Paused_shows_the_paused_card_and_dims()
    {
        var (m, _, _) = Create();
        m.SetPaused(true);
        Assert.Equal(Card.Paused, m.State.Card);
        Assert.True(m.State.Dim);
    }

    [Fact]
    public void PlayIntentPaused_is_paused_with_no_Play_pending()
    {
        var (m, _, _) = Create();
        Assert.False(m.PlayIntentPaused);
        m.SetPaused(true);
        Assert.True(m.PlayIntentPaused);
        m.PlayRequested(); // the player still reports Paused while it holds the Play
        Assert.False(m.PlayIntentPaused);
        m.UserPaused(); // the pending Play is dropped
        Assert.True(m.PlayIntentPaused);
        m.OnPlaying();
        Assert.False(m.PlayIntentPaused);
    }

    // ---- the opening's own Paused ----

    [Fact]
    public void The_openings_paused_state_before_the_first_playing_shows_no_card()
    {
        var (m, _, seen) = Create(started: false);
        m.SetPaused(true); // Opening → Paused → Buffering → Paused → Playing, as Media Foundation reports a start
        Assert.Equal(Card.None, m.State.Card);
        Assert.False(m.State.Dim);
        Assert.False(m.State.BarVisible);
        m.SetPaused(false);
        m.SetPaused(true);
        m.SetPaused(false); // Playing: the window reports not-paused, then OnPlaying
        m.OnPlaying();
        Assert.Equal(Card.None, m.State.Card);
        Assert.Empty(seen); // nothing ever flashed
    }

    [Fact]
    public void A_user_pause_during_the_opening_shows_the_paused_card()
    {
        var (m, c, _) = Create(started: false);
        m.UserPaused(); // Space or a click while the stream is still opening
        m.SetPaused(true);
        Assert.Equal(Card.Paused, m.State.Card);
        Assert.True(m.State.Dim);
        Assert.True(m.State.BarVisible);
        c.Advance(S(5));
        Assert.True(m.State.BarVisible); // the bar stays while paused
        Assert.True(m.State.CursorVisible);
    }

    [Fact]
    public void A_user_pause_already_reported_paused_during_the_opening_shows_at_once()
    {
        var (m, _, _) = Create(started: false);
        m.SetPaused(true); // the opening's Paused, then the user pauses
        Assert.Equal(Card.None, m.State.Card);
        m.UserPaused();
        Assert.Equal(Card.Paused, m.State.Card);
    }

    [Fact]
    public void After_the_first_playing_a_paused_state_is_a_pause()
    {
        var (m, _, _) = Create(started: false);
        m.OnPlaying();
        m.SetPaused(true);
        Assert.Equal(Card.Paused, m.State.Card);
        Assert.True(m.State.Dim);
    }

    [Fact]
    public void A_reopen_after_an_error_starts_the_opening_rule_again()
    {
        // Retry: the new item passes through Paused before its first Playing, like the first opening. That is no pause.
        var (m, _, _) = Create(started: true);
        m.UserPaused();
        m.OnSourceError("Stream stopped responding");
        Assert.Equal(Card.Error, m.State.Card);

        m.ClearError();
        m.Reopening();
        m.SetPaused(true);
        Assert.Equal(Card.None, m.State.Card);
        Assert.False(m.State.Dim);

        m.SetPaused(false);
        m.OnPlaying();
        m.SetPaused(true); // a pause again once the new item has played
        Assert.Equal(Card.Paused, m.State.Card);
    }

    [Fact]
    public void Finished_beats_paused_and_dims()
    {
        var (m, _, _) = Create();
        m.SetPaused(true);
        m.OnEnded();
        Assert.Equal(Card.Finished, m.State.Card);
        Assert.True(m.State.Dim);
    }

    [Fact]
    public void Error_after_the_end_wins_over_finished()
    {
        var (m, _, _) = Create();
        m.OnEnded();
        m.OnSourceError("Stream stopped responding");
        Assert.Equal(Card.Error, m.State.Card);
        Assert.True(m.State.Dim);
        m.ClearError();
        Assert.Equal(Card.Finished, m.State.Card);
    }

    [Fact]
    public void Error_while_paused_shows_the_error_card_and_hides_the_bar()
    {
        var (m, _, _) = Create();
        m.SetPaused(true);
        Assert.True(m.State.BarVisible);
        m.OnSourceError("Stream stopped responding");
        Assert.Equal(Card.Error, m.State.Card);
        Assert.False(m.State.BarVisible);
        Assert.True(m.State.CursorVisible);
        m.ClearError();
        Assert.Equal(Card.Paused, m.State.Card);
        Assert.True(m.State.BarVisible);
    }

    [Fact]
    public void Buffering_line_shows_only_with_no_card()
    {
        var (m, _, _) = Create();
        m.SetBufferingLine(true);
        Assert.True(m.State.BufferingLine);
        m.SetPaused(true);
        Assert.False(m.State.BufferingLine);
        m.SetPaused(false);
        Assert.True(m.State.BufferingLine);
        m.OnSourceError("x");
        Assert.False(m.State.BufferingLine);
        m.ClearError();
        m.SetBufferingLine(false);
        Assert.False(m.State.BufferingLine);
    }

    // ---- a play the player holds (its start is waiting on the network) ----

    [Fact]
    public void The_toggle_pauses_a_running_player_and_plays_a_paused_one()
    {
        var (m, _, _) = Create();
        Assert.Equal(PlayToggle.Pause, m.TogglePlay(playerRunning: true));
        m.SetPaused(true);
        Assert.Equal(Card.Paused, m.State.Card);
        Assert.Equal(PlayToggle.Play, m.TogglePlay(playerRunning: false));
    }

    [Fact]
    public void A_play_the_player_holds_drops_the_paused_card_and_lets_the_buffering_line_show()
    {
        // The owner's stall: Media Foundation keeps reporting Paused after Play while a start of its own waits on the
        // stalled network. The screen follows the user's Play: no paused card, no dim, and the buffering line may show.
        var (m, _, _) = Create();
        m.TogglePlay(playerRunning: true);
        m.SetPaused(true);
        m.SetBufferingLine(true); // starved, but paused: PlaybackStatus keeps it off; here the model's own rule is tested
        Assert.Equal(Card.Paused, m.State.Card);
        Assert.False(m.State.BufferingLine);

        Assert.Equal(PlayToggle.Play, m.TogglePlay(playerRunning: false));
        Assert.Equal(Card.None, m.State.Card); // the player still reports Paused
        Assert.False(m.State.Dim);
        Assert.True(m.State.BufferingLine);
    }

    [Fact]
    public void A_second_toggle_while_the_play_is_held_pauses_again()
    {
        var (m, _, _) = Create();
        m.TogglePlay(playerRunning: true);
        m.SetPaused(true);
        m.TogglePlay(playerRunning: false); // held: the player still reports Paused
        Assert.Equal(PlayToggle.Pause, m.TogglePlay(playerRunning: false));
        Assert.Equal(Card.Paused, m.State.Card);
        Assert.Equal(PlayToggle.Play, m.TogglePlay(playerRunning: false));
        Assert.Equal(Card.None, m.State.Card);
    }

    [Fact]
    public void A_held_play_shows_no_card_through_the_landing_and_ends_at_playing()
    {
        // When the start lands, Media Foundation reports Buffering, Paused, then Playing: the passing Paused is no pause.
        var (m, _, seen) = Create();
        m.TogglePlay(playerRunning: true);
        m.SetPaused(true);
        m.TogglePlay(playerRunning: false);
        seen.Clear();
        m.SetPaused(false);
        m.SetPaused(true);
        m.SetPaused(false);
        m.OnPlaying();
        Assert.DoesNotContain(seen, s => s.Card != Card.None || s.Dim);
        m.SetPaused(true); // a later Paused (Windows' media keys, say) is a pause again
        Assert.Equal(Card.Paused, m.State.Card);
    }

    [Fact]
    public void A_play_the_app_asks_for_counts_like_the_users()
    {
        // A Retry's or a resumed open's start: the app's own Play after a seek, held while the seek waits on the network.
        var (m, _, _) = Create();
        m.SetPaused(true);
        Assert.Equal(Card.Paused, m.State.Card);
        m.PlayRequested();
        Assert.Equal(Card.None, m.State.Card);
        Assert.Equal(PlayToggle.Pause, m.TogglePlay(playerRunning: false));
    }

    [Fact]
    public void Reopening_and_the_end_drop_a_held_play()
    {
        var (m, _, _) = Create();
        m.SetPaused(true);
        m.PlayRequested();
        m.OnEnded();
        Assert.Equal(Card.Finished, m.State.Card);
        Assert.Equal(PlayToggle.Play, m.TogglePlay(playerRunning: false)); // the held play went with the end
        m.Reopening();
        m.OnPlaying();
        m.SetPaused(true);
        Assert.Equal(Card.Paused, m.State.Card);
        m.PlayRequested();
        m.Reopening(); // a Retry: the new item's opening rule, with no held play from the old one
        Assert.Equal(PlayToggle.Play, m.TogglePlay(playerRunning: false));
    }

    [Fact]
    public void A_media_key_pause_while_a_play_is_held_shows_the_paused_card()
    {
        // Windows' media keys go through the same paths: Pause is UserPaused, Play is PlayRequested.
        var (m, _, _) = Create();
        m.SetPaused(true);
        m.PlayRequested(); // media-key Play while the player holds it
        Assert.Equal(Card.None, m.State.Card);
        m.UserPaused(); // media-key Pause
        Assert.Equal(Card.Paused, m.State.Card);
        Assert.Equal(PlayToggle.Play, m.TogglePlay(playerRunning: false));
    }

    [Fact]
    public void The_toggle_does_nothing_once_disposed()
    {
        var (m, _, _) = Create();
        m.Dispose();
        Assert.Equal(PlayToggle.None, m.TogglePlay(playerRunning: true));
        Assert.Equal(PlayToggle.None, m.TogglePlay(playerRunning: false));
    }

    [Fact]
    public void The_error_card_wins_over_a_held_play()
    {
        var (m, _, _) = Create();
        m.SetPaused(true);
        m.TogglePlay(playerRunning: false);
        m.SetBufferingLine(true);
        m.OnSourceError("Stream stopped responding");
        Assert.Equal(Card.Error, m.State.Card);
        Assert.False(m.State.BufferingLine);
    }

    // ---- finished ----

    [Fact]
    public void Finished_stays_through_unpause_and_only_playing_clears_it()
    {
        var (m, _, _) = Create();
        m.OnEnded();
        Assert.Equal(Card.Finished, m.State.Card);
        m.SetPaused(false);
        Assert.Equal(Card.Finished, m.State.Card);
        m.OnPlaying();
        Assert.Equal(Card.None, m.State.Card);
        Assert.False(m.State.Dim);
    }

    // ---- bar and cursor ----

    [Fact]
    public void Bar_and_cursor_are_hidden_at_start_and_show_on_pointer_move()
    {
        var (m, _, _) = Create();
        Assert.False(m.State.BarVisible);
        Assert.False(m.State.CursorVisible);
        m.PointerMoved();
        Assert.True(m.State.BarVisible);
        Assert.True(m.State.CursorVisible);
    }

    [Fact]
    public void Bar_and_cursor_hide_after_exactly_2s()
    {
        var (m, c, _) = Create();
        m.PointerMoved();
        c.Advance(S(1.999));
        Assert.True(m.State.BarVisible);
        Assert.True(m.State.CursorVisible);
        c.Advance(S(0.001));
        Assert.False(m.State.BarVisible);
        Assert.False(m.State.CursorVisible);
    }

    [Fact]
    public void A_move_restarts_the_2s()
    {
        var (m, c, _) = Create();
        m.PointerMoved();
        c.Advance(S(1.5));
        m.PointerMoved();
        c.Advance(S(1.5));
        Assert.True(m.State.BarVisible);
        c.Advance(S(0.5));
        Assert.False(m.State.BarVisible);
    }

    [Fact]
    public void Bar_stays_while_paused()
    {
        var (m, c, _) = Create();
        m.SetPaused(true);
        m.PointerMoved();
        c.Advance(S(5));
        Assert.True(m.State.BarVisible);
        Assert.True(m.State.CursorVisible);
    }

    [Fact]
    public void Bar_stays_while_over_the_bar()
    {
        var (m, c, _) = Create();
        m.PointerMoved();
        m.SetPointerOverBar(true);
        c.Advance(S(5));
        Assert.True(m.State.BarVisible);
        m.SetPointerOverBar(false);
        Assert.False(m.State.BarVisible);
    }

    [Fact]
    public void Bar_stays_while_a_panel_is_open()
    {
        var (m, c, _) = Create();
        m.PointerMoved();
        m.SetPanelOpen(true);
        c.Advance(S(5));
        Assert.True(m.State.BarVisible);
        m.SetPanelOpen(false);
        Assert.False(m.State.BarVisible);
    }

    [Fact]
    public void Cursor_stays_while_the_panel_is_open()
    {
        var (m, c, _) = Create();
        m.PointerMoved();
        m.SetPanelOpen(true);
        c.Advance(S(5));
        Assert.True(m.State.CursorVisible);
        m.SetPanelOpen(false);
        Assert.False(m.State.CursorVisible);
    }

    [Fact]
    public void Cursor_stays_while_over_the_bar()
    {
        var (m, c, _) = Create();
        m.PointerMoved();
        m.SetPointerOverBar(true);
        c.Advance(S(5));
        Assert.True(m.State.CursorVisible);
        m.SetPointerOverBar(false);
        Assert.False(m.State.CursorVisible);
    }

    [Fact]
    public void In_finished_and_error_the_bar_is_hidden_and_the_cursor_stays()
    {
        var (m, c, _) = Create();
        m.PointerMoved();
        m.OnEnded();
        Assert.False(m.State.BarVisible);
        Assert.True(m.State.CursorVisible);
        c.Advance(S(5));
        Assert.False(m.State.BarVisible);
        Assert.True(m.State.CursorVisible);
        m.OnPlaying();
        m.OnSourceError("x");
        Assert.False(m.State.BarVisible);
        Assert.True(m.State.CursorVisible);
    }

    [Fact]
    public void Cursor_stays_while_paused()
    {
        var (m, c, _) = Create();
        m.SetPaused(true);
        c.Advance(S(10));
        Assert.True(m.State.CursorVisible);
    }

    // ---- notice ----

    [Fact]
    public void Notice_shows_and_is_gone_at_1_5s()
    {
        var (m, c, _) = Create();
        m.ShowNotice("Volume 60%");
        Assert.Equal("Volume 60%", m.State.Notice);
        c.Advance(S(1.499));
        Assert.Equal("Volume 60%", m.State.Notice);
        c.Advance(S(0.001));
        Assert.Null(m.State.Notice);
    }

    [Fact]
    public void A_second_notice_replaces_the_first_and_lives_a_full_1_5s()
    {
        var (m, c, _) = Create();
        m.ShowNotice("Volume 60%");
        c.Advance(S(1));
        m.ShowNotice("Volume 70%");
        c.Advance(S(1.4));
        Assert.Equal("Volume 70%", m.State.Notice);
        c.Advance(S(0.1));
        Assert.Null(m.State.Notice);
    }

    [Fact]
    public void A_notice_with_its_own_life_stays_exactly_that_long()
    {
        var (m, c, _) = Create();
        m.ShowNotice("Resumed", S(3));
        c.Advance(S(2.9));
        Assert.Equal("Resumed", m.State.Notice);
        c.Advance(S(0.1));
        Assert.Null(m.State.Notice);
    }

    // ---- errors ----

    [Fact]
    public void Source_error_shows_at_once()
    {
        var (m, _, _) = Create();
        m.OnSourceError("Stream stopped responding");
        Assert.Equal(Card.Error, m.State.Card);
        Assert.Equal("Stream stopped responding", m.State.ErrorMessage);
    }

    [Fact]
    public void Player_error_shows_only_after_1s()
    {
        var (m, c, _) = Create();
        m.OnPlayerError("Playback failed");
        Assert.Equal(Card.None, m.State.Card);
        Assert.Null(m.State.ErrorMessage);
        c.Advance(S(0.999));
        Assert.Equal(Card.None, m.State.Card);
        c.Advance(S(0.001));
        Assert.Equal(Card.Error, m.State.Card);
        Assert.Equal("Playback failed", m.State.ErrorMessage);
    }

    [Fact]
    public void A_source_error_within_the_second_replaces_the_player_error()
    {
        var (m, c, seen) = Create();
        m.OnPlayerError("Playback failed");
        c.Advance(S(0.5));
        m.OnSourceError("Stream stopped responding");
        c.Advance(S(5));
        Assert.Equal("Stream stopped responding", m.State.ErrorMessage);
        Assert.DoesNotContain(seen, s => s.ErrorMessage == "Playback failed");
    }

    [Fact]
    public void A_showing_source_error_is_not_replaced_by_a_later_player_error()
    {
        var (m, c, _) = Create();
        m.OnSourceError("Stream stopped responding");
        m.OnPlayerError("Playback failed");
        c.Advance(S(5));
        Assert.Equal("Stream stopped responding", m.State.ErrorMessage);
    }

    [Fact]
    public void ClearError_returns_to_the_state_underneath_and_cancels_a_pending_player_error()
    {
        var (m, c, _) = Create();
        m.OnSourceError("x");
        m.ClearError();
        Assert.Equal(Card.None, m.State.Card);
        Assert.Null(m.State.ErrorMessage);

        m.OnPlayerError("Playback failed");
        m.ClearError();
        c.Advance(S(5));
        Assert.Equal(Card.None, m.State.Card);
        Assert.Null(m.State.ErrorMessage);
    }

    [Fact]
    public void An_error_while_the_panel_is_open_shows_the_error_card_and_a_click_still_only_closes_the_panel()
    {
        var (m, _, _) = Create();
        m.PointerMoved();
        m.SetPanelOpen(true);
        Assert.True(m.State.BarVisible);
        m.OnSourceError("Stream stopped responding");
        Assert.Equal(Card.Error, m.State.Card);
        Assert.True(m.State.Dim);
        Assert.False(m.State.BarVisible);
        Assert.True(m.State.CursorVisible);
        Assert.Equal(TapResult.ClosePanel, m.Tap()); // the click outside the panel closes it, nothing else
        m.SetPanelOpen(false);
        Assert.Equal(TapResult.None, m.Tap()); // then, on the error card, a click does nothing
    }

    // ---- Retry's reconnecting state ----

    [Fact]
    public void Retrying_keeps_the_error_card_with_the_reconnecting_line_and_no_bar_or_click()
    {
        var (m, _, _) = Create();
        m.OnSourceError("Stream stopped responding");
        m.Retrying(true);
        var s = m.State;
        Assert.Equal(Card.Error, s.Card);
        Assert.True(s.Retrying);
        Assert.Equal(ScreenModel.ReconnectingLine, s.ErrorMessage);
        Assert.Equal("Reconnecting…", s.ErrorMessage);
        Assert.True(s.Dim);
        Assert.False(s.BarVisible);
        Assert.True(s.CursorVisible); // Close stays clickable
        Assert.False(s.BufferingLine);
        Assert.Equal(TapResult.None, m.Tap());
    }

    [Fact]
    public void Retrying_stays_however_long_the_open_takes_and_never_shows_the_buffering_line()
    {
        var (m, c, _) = Create();
        m.OnSourceError("Stream stopped responding");
        m.Retrying(true);
        m.ClearError(); // the window's clean slate: the reconnecting card stays
        m.Reopening();
        m.SetBufferingLine(true); // network retries while the server is down
        c.Advance(S(120)); // past the 90 s give-up: no timer ends it
        Assert.Equal(Card.Error, m.State.Card);
        Assert.True(m.State.Retrying);
        Assert.Equal(ScreenModel.ReconnectingLine, m.State.ErrorMessage);
        Assert.False(m.State.BufferingLine);
    }

    [Fact]
    public void The_new_media_attaching_ends_retrying_and_the_card_goes()
    {
        var (m, _, seen) = Create();
        m.OnSourceError("Stream stopped responding");
        m.Retrying(true);
        m.Reopening();
        m.Retrying(false);
        Assert.Equal(Card.None, m.State.Card);
        Assert.False(m.State.Retrying);
        Assert.Null(m.State.ErrorMessage);
        Assert.False(m.State.Dim);
        // Never a blank screen in between: from the error, to the reconnecting card, to the opening (no card).
        Assert.Equal([(Card.Error, false), (Card.Error, true), (Card.None, false)], seen.Select(s => (s.Card, s.Retrying)));
    }

    [Fact]
    public void A_source_error_while_retrying_shows_that_error_with_retry_enabled()
    {
        var (m, _, _) = Create();
        m.OnSourceError("Stream stopped responding");
        m.Retrying(true);
        m.OnSourceError("Stream stopped responding"); // the reopen failed the same way
        Assert.Equal(Card.Error, m.State.Card);
        Assert.False(m.State.Retrying);
        Assert.Equal("Stream stopped responding", m.State.ErrorMessage);
        m.Retrying(false); // the window's safety clear afterwards keeps the error
        Assert.Equal(Card.Error, m.State.Card);
        Assert.Equal("Stream stopped responding", m.State.ErrorMessage);
    }

    [Fact]
    public void An_error_already_raised_before_attach_survives_the_attach()
    {
        // The new source failed before the window subscribed: Attach ends retrying first, then catches up on the failure.
        var (m, _, _) = Create();
        m.OnSourceError("x");
        m.Retrying(true);
        m.Retrying(false);
        m.OnSourceError("Stream stopped responding");
        Assert.Equal(Card.Error, m.State.Card);
        Assert.False(m.State.Retrying);
        Assert.Equal("Stream stopped responding", m.State.ErrorMessage);
    }

    [Fact]
    public void A_player_error_while_retrying_shows_after_its_second_with_retry_enabled()
    {
        var (m, c, _) = Create();
        m.OnSourceError("x");
        m.Retrying(true);
        m.OnPlayerError("Playback failed");
        c.Advance(S(0.999));
        Assert.True(m.State.Retrying);
        c.Advance(S(0.001));
        Assert.Equal(Card.Error, m.State.Card);
        Assert.False(m.State.Retrying);
        Assert.Equal("Playback failed", m.State.ErrorMessage);
    }

    [Fact]
    public void Retrying_cancels_a_pending_player_error()
    {
        var (m, c, _) = Create();
        m.OnSourceError("x");
        m.ClearError();
        m.OnPlayerError("Playback failed"); // the old item's, a moment before the Retry
        m.Retrying(true);
        c.Advance(S(5));
        Assert.True(m.State.Retrying);
        Assert.Equal(ScreenModel.ReconnectingLine, m.State.ErrorMessage);
        m.Retrying(false);
        c.Advance(S(5));
        Assert.Equal(Card.None, m.State.Card);
    }

    // ---- the opening line (after M6 acceptance) ----

    [Fact]
    public void No_opening_line_before_a_second_then_Opening()
    {
        var (m, c, _) = Create(started: false);
        m.OpenStarted();
        Assert.Null(m.State.OpeningLine);
        c.Advance(ScreenModel.OpeningLineDelay - TimeSpan.FromTicks(1));
        Assert.Null(m.State.OpeningLine);
        c.Advance(TimeSpan.FromTicks(1));
        Assert.Equal(ScreenModel.OpeningText, m.State.OpeningLine);
        Assert.Equal(ScreenModel.OpeningText, m.State.WaitLine);
        Assert.False(m.State.BufferingLine); // it is not the Buffering… line
    }

    [Fact]
    public void A_stall_before_the_second_shows_Waiting_for_the_stream_at_the_second()
    {
        var (m, c, _) = Create(started: false);
        m.OpenStarted();
        c.Advance(S(0.5));
        m.OpenStalled();
        Assert.Null(m.State.OpeningLine); // the 1 s still holds
        c.Advance(S(0.5));
        Assert.Equal(ScreenModel.WaitingForStreamText, m.State.OpeningLine);
    }

    [Fact]
    public void A_stall_after_the_second_switches_the_text_at_once()
    {
        var (m, c, _) = Create(started: false);
        m.OpenStarted();
        c.Advance(S(5));
        Assert.Equal(ScreenModel.OpeningText, m.State.OpeningLine);
        m.OpenStalled();
        Assert.Equal(ScreenModel.WaitingForStreamText, m.State.OpeningLine);
    }

    [Fact]
    public void Opened_clears_the_line_and_a_later_stall_shows_nothing()
    {
        var (m, c, _) = Create(started: false);
        m.OpenStarted();
        c.Advance(S(2));
        m.OpenStalled();
        m.Opened();
        Assert.Null(m.State.OpeningLine);
        Assert.Null(m.State.WaitLine);
        m.OpenStalled(); // a retry while it plays is no opening (and never the Buffering… line on its own)
        c.Advance(S(5));
        Assert.Null(m.State.OpeningLine);
        Assert.False(m.State.BufferingLine);
    }

    [Fact]
    public void Opened_before_the_second_never_shows_the_line()
    {
        var (m, c, seen) = Create(started: false);
        m.OpenStarted();
        c.Advance(S(0.5));
        m.Opened();
        c.Advance(S(5));
        Assert.Null(m.State.OpeningLine);
        Assert.DoesNotContain(seen, s => s.OpeningLine is not null);
    }

    [Fact]
    public void A_stall_with_no_open_under_way_shows_nothing()
    {
        var (m, c, seen) = Create();
        m.OpenStalled();
        c.Advance(S(5));
        Assert.Null(m.State.OpeningLine);
        Assert.Empty(seen);
    }

    [Fact]
    public void A_source_error_outranks_the_opening_line_and_ends_the_opening()
    {
        var (m, c, _) = Create(started: false);
        m.OpenStarted();
        c.Advance(S(2));
        m.OpenStalled();
        m.OnSourceError("The stream stopped");
        Assert.Equal(Card.Error, m.State.Card);
        Assert.Null(m.State.OpeningLine);
        m.ClearError(); // the open is over: the line doesn't come back under it
        Assert.Null(m.State.OpeningLine);
    }

    [Fact]
    public void A_player_error_ends_the_opening_once_it_shows()
    {
        var (m, c, _) = Create(started: false);
        m.OpenStarted();
        c.Advance(S(2));
        m.OnPlayerError("Playback failed");
        Assert.Equal(ScreenModel.OpeningText, m.State.OpeningLine); // pending: not shown yet
        c.Advance(ScreenModel.PlayerErrorDelay);
        Assert.Equal(Card.Error, m.State.Card);
        Assert.Null(m.State.OpeningLine);
        m.ClearError();
        Assert.Null(m.State.OpeningLine);
    }

    [Fact]
    public void The_paused_card_outranks_the_opening_line()
    {
        var (m, c, _) = Create(started: false);
        m.OpenStarted();
        c.Advance(S(2));
        m.UserPaused();
        m.SetPaused(true);
        Assert.Equal(Card.Paused, m.State.Card);
        Assert.Null(m.State.OpeningLine);
        m.SetPaused(false);
        Assert.Equal(ScreenModel.OpeningText, m.State.OpeningLine); // still opening: back when the card goes
    }

    [Fact]
    public void A_new_open_restarts_the_phase_and_a_stale_timer_does_nothing()
    {
        var (m, c, _) = Create(started: false);
        m.OpenStarted();
        c.Advance(S(0.5));
        m.OpenStalled();
        m.OpenStarted(); // a replacement: afresh, the stall was the old item's
        c.Advance(S(0.6)); // the first open's second has passed: its timer must not show the line
        Assert.Null(m.State.OpeningLine);
        c.Advance(S(0.4));
        Assert.Equal(ScreenModel.OpeningText, m.State.OpeningLine);
    }

    [Fact]
    public void A_replacement_after_the_item_opened_shows_the_line_again()
    {
        var (m, c, _) = Create();
        m.OpenStarted();
        m.Opened();
        m.Reopening();
        m.OpenStarted();
        c.Advance(S(1));
        Assert.Equal(ScreenModel.OpeningText, m.State.OpeningLine);
    }

    [Fact]
    public void A_Retrys_reopen_keeps_the_Reconnecting_line_and_never_shows_Opening_under_it()
    {
        var (m, c, seen) = Create();
        m.OnSourceError("The stream stopped");
        m.Retrying(true);
        m.Reopening();
        m.OpenStarted();
        c.Advance(S(3));
        m.OpenStalled();
        Assert.Equal(Card.Error, m.State.Card);
        Assert.Equal(ScreenModel.ReconnectingLine, m.State.ErrorMessage);
        Assert.True(m.State.Retrying);
        Assert.Null(m.State.OpeningLine);
        Assert.DoesNotContain(seen, s => s.OpeningLine is not null);
    }

    [Fact]
    public void When_the_Retry_card_leaves_before_the_item_opens_the_second_starts_again()
    {
        var (m, c, seen) = Create();
        m.OnSourceError("The stream stopped");
        m.Retrying(true);
        m.Reopening();
        m.OpenStarted();
        c.Advance(S(3));
        m.OpenStalled();
        m.Retrying(false); // the new pipeline attached: the card goes, the item is not opened yet
        Assert.Equal(Card.None, m.State.Card);
        Assert.Null(m.State.OpeningLine); // no flash of a line between the card and the opened item
        m.Opened();
        c.Advance(S(5));
        Assert.DoesNotContain(seen, s => s.OpeningLine is not null);
    }

    [Fact]
    public void After_the_Retry_card_leaves_a_slow_open_shows_Opening_after_a_second()
    {
        var (m, c, _) = Create();
        m.OnSourceError("The stream stopped");
        m.Retrying(true);
        m.OpenStarted();
        c.Advance(S(3));
        m.Retrying(false);
        c.Advance(S(1));
        Assert.Equal(ScreenModel.OpeningText, m.State.OpeningLine);
    }

    [Fact]
    public void A_stall_during_the_Retrys_reopen_still_reads_Waiting_for_the_stream_after_the_card_leaves()
    {
        var (m, c, _) = Create();
        m.OnSourceError("The stream stopped");
        m.Retrying(true);
        m.OpenStarted();
        c.Advance(S(3));
        m.OpenStalled(); // the stall the card's line covered: still this open's
        m.Retrying(false);
        Assert.Null(m.State.OpeningLine); // the second counts again: no flash
        c.Advance(S(1));
        Assert.Equal(ScreenModel.WaitingForStreamText, m.State.OpeningLine);
    }

    [Fact]
    public void The_Buffering_line_outranks_the_opening_line_and_keeps_its_rule()
    {
        var (m, c, _) = Create(started: false);
        m.OpenStarted();
        c.Advance(S(2));
        m.SetBufferingLine(true);
        Assert.True(m.State.BufferingLine);
        Assert.Null(m.State.OpeningLine); // never both
        Assert.Equal(ScreenModel.BufferingText, m.State.WaitLine);
        m.SetBufferingLine(false);
        Assert.Equal(ScreenModel.OpeningText, m.State.WaitLine);
    }

    [Fact]
    public void The_ready_screen_shows_no_opening_line()
    {
        var (m, c, _) = Create(started: false);
        m.SetReady(true);
        m.OpenStarted();
        c.Advance(S(2));
        Assert.Null(m.State.OpeningLine);
    }

    [Fact]
    public void The_notice_sits_under_the_opening_line()
    {
        var (m, c, _) = Create(started: false);
        m.OpenStarted();
        c.Advance(S(2));
        m.ShowNotice("n");
        Assert.Equal(NoticeSpot.BelowBuffering, NoticePlacement.For(m.State));
    }

    [Fact]
    public void Opening_timers_after_dispose_do_nothing()
    {
        var (m, c, seen) = Create(started: false);
        m.OpenStarted();
        m.Dispose();
        c.Advance(S(5));
        Assert.Null(m.State.OpeningLine);
        Assert.Empty(seen);
    }

    // ---- clicks ----

    [Fact]
    public void Tap_toggles_play_normally()
    {
        var (m, _, _) = Create();
        Assert.Equal(TapResult.TogglePlay, m.Tap());
        m.SetPaused(true);
        Assert.Equal(TapResult.TogglePlay, m.Tap());
    }

    [Fact]
    public void Tap_with_a_panel_open_closes_it()
    {
        var (m, _, _) = Create();
        m.SetPanelOpen(true);
        Assert.Equal(TapResult.ClosePanel, m.Tap());
    }

    [Fact]
    public void Tap_does_nothing_in_finished_and_error()
    {
        var (m, _, _) = Create();
        m.OnEnded();
        Assert.Equal(TapResult.None, m.Tap());
        m.OnPlaying();
        m.OnSourceError("x");
        Assert.Equal(TapResult.None, m.Tap());
    }

    [Fact]
    public void Double_tap_after_a_toggling_tap_undoes_it_once()
    {
        var (m, _, _) = Create();
        Assert.Equal(TapResult.TogglePlay, m.Tap());
        Assert.Equal(new DoubleTapResult(true, true), m.DoubleTap());
        Assert.Equal(new DoubleTapResult(true, false), m.DoubleTap());
    }

    [Fact]
    public void Double_tap_after_a_close_panel_tap_does_not_undo()
    {
        var (m, _, _) = Create();
        m.SetPanelOpen(true);
        Assert.Equal(TapResult.ClosePanel, m.Tap());
        Assert.Equal(new DoubleTapResult(true, false), m.DoubleTap());
    }

    // ---- Changed ----

    [Fact]
    public void Changed_is_raised_once_per_real_change_only()
    {
        var (m, c, seen) = Create();
        m.SetPaused(false);
        m.SetBufferingLine(false);
        m.OnPlaying();
        m.ClearError();
        m.SetPointerOverBar(false);
        m.SetPanelOpen(false);
        Assert.Empty(seen);

        m.SetPaused(true);
        Assert.Single(seen);
        m.SetPaused(true);
        Assert.Single(seen);

        m.PointerMoved(); // paused: bar already visible; cursor already visible, so nothing changes
        Assert.Single(seen);

        m.SetPaused(false); // bar and cursor stay (pointer active), card clears
        Assert.Equal(2, seen.Count);
        c.Advance(S(2)); // bar and cursor hide
        Assert.Equal(3, seen.Count);
        c.Advance(S(10));
        Assert.Equal(3, seen.Count);
    }

    [Fact]
    public void Inputs_after_dispose_do_nothing()
    {
        var (m, c, seen) = Create();
        m.PointerMoved();
        var before = m.State;
        seen.Clear();
        m.Dispose();
        m.SetPaused(true);
        m.ShowNotice("x");
        c.Advance(S(10));
        Assert.Equal(before, m.State);
        Assert.Empty(seen);
    }

    // ---- M10: the update card and the calm notice ----

    [Fact]
    public void A_calm_notice_clears_when_playback_resumes()
    {
        var (s, _, _) = Create();
        s.OnPlaying();
        s.UserPaused();
        s.SetPaused(true);
        s.ShowCalmNotice(UpdateText.DisclosureNotice, UpdateText.DisclosureLife);
        Assert.Equal(UpdateText.DisclosureNotice, s.State.Notice);
        s.SetPaused(false);
        s.OnPlaying();
        Assert.Null(s.State.Notice);
    }

    [Fact]
    public void A_calm_notice_stays_on_the_ready_screen_for_its_life()
    {
        var (s, clock, _) = Create(started: false);
        s.SetReady(true);
        s.ShowCalmNotice("Calm", S(6));
        Assert.Equal("Calm", s.State.Notice);
        clock.Advance(S(5));
        Assert.Equal("Calm", s.State.Notice);
        clock.Advance(S(1));
        Assert.Null(s.State.Notice);
    }

    [Fact]
    public void A_calm_notice_clears_when_the_ready_screen_gives_way_to_an_item()
    {
        var (s, _, _) = Create(started: false);
        s.SetReady(true);
        s.ShowCalmNotice("Calm", S(60));
        s.SetReady(false);
        Assert.Null(s.State.Notice);
    }

    [Fact]
    public void A_calm_notice_stays_through_the_finished_card_and_pointer_moves()
    {
        var (s, _, _) = Create();
        s.OnEnded();
        s.ShowCalmNotice("Calm", S(60));
        s.PointerMoved();
        Assert.Equal("Calm", s.State.Notice);
    }

    [Fact]
    public void An_ordinary_notice_is_not_dropped_when_playback_runs()
    {
        var (s, _, _) = Create();
        s.ShowCalmNotice("Calm", S(60));
        s.ShowNotice("Muted");
        s.PointerMoved();
        Assert.Equal("Muted", s.State.Notice);
    }

    [Fact]
    public void The_update_card_is_shown_like_the_setup_card()
    {
        var (s, _, _) = Create();
        s.SetPaused(true);
        s.SetUpdateCardOpen(true);
        Assert.True(s.State.UpdateCard);
        Assert.Equal(Card.Paused, s.State.Card);
        Assert.True(s.State.CursorVisible);
        s.OnSourceError("The stream stopped");
        Assert.False(s.State.UpdateCard);
        s.ClearError();
        Assert.True(s.State.UpdateCard);
        s.SetUpdateCardOpen(false);
        Assert.False(s.State.UpdateCard);
    }

    // ---- OLED care: a dark screen ----

    [Fact]
    public void A_dark_screen_hides_the_cursor()
    {
        var (m, _, _) = Create();
        m.SetReady(true);
        Assert.True(m.State.CursorVisible);
        m.SetDark(true);
        Assert.False(m.State.CursorVisible);
        m.PointerMoved();
        Assert.False(m.State.CursorVisible);
        m.SetDark(false);
        Assert.True(m.State.CursorVisible);
    }

    [Fact]
    public void A_dark_screen_hides_the_update_cards_cursor()
    {
        var (m, _, _) = Create();
        m.SetUpdateCardOpen(true);
        Assert.True(m.State.CursorVisible);
        m.SetDark(true);
        Assert.False(m.State.CursorVisible);
        m.SetDark(false);
        Assert.True(m.State.CursorVisible);
    }
}
