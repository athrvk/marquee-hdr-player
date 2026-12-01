using Marquee.Core.IO;
using Marquee.Core.Playback;
using Microsoft.Extensions.Time.Testing;

namespace Marquee.Core.Tests.Playback;

public class PlaybackStatusTests
{
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    private static (PlaybackStatus Status, FakeTimeProvider Clock, List<bool> Shown) Create()
    {
        var clock = new FakeTimeProvider();
        var status = new PlaybackStatus(clock);
        var shown = new List<bool>();
        status.Changed += () => shown.Add(status.ShowBuffering);
        return (status, clock, shown);
    }

    [Fact]
    public void Buffering_shows_only_after_1s_of_starvation()
    {
        var (status, clock, _) = Create();
        status.OnBufferingStarted();
        clock.Advance(TimeSpan.FromSeconds(0.9));
        Assert.False(status.ShowBuffering);
        clock.Advance(TimeSpan.FromSeconds(0.1));
        Assert.True(status.ShowBuffering);
        status.OnBufferingEnded();
        Assert.False(status.ShowBuffering);
    }

    [Fact]
    public void Short_buffering_blips_never_show()
    {
        var (status, clock, shown) = Create();
        status.OnBufferingStarted();
        clock.Advance(TimeSpan.FromSeconds(0.9));
        status.OnBufferingEnded();
        clock.Advance(Second * 5);
        Assert.False(status.ShowBuffering);
        Assert.DoesNotContain(true, shown);
    }

    [Fact]
    public void Source_retrying_alone_never_shows_the_line()
    {
        // The read-ahead keeps playing through an outage: a retrying source is not starvation.
        var (status, clock, shown) = Create();
        status.OnSourceState(new SourceState.Retrying(1, "stalled"));
        clock.Advance(Second * 30);
        Assert.False(status.ShowBuffering);
        status.OnSourceState(new SourceState.Streaming());
        Assert.Empty(shown);
    }

    [Fact]
    public void Starvation_for_1s_shows_and_a_served_sample_clears_it()
    {
        var (status, clock, _) = Create();
        status.OnStarvation(true);
        clock.Advance(TimeSpan.FromSeconds(0.9));
        Assert.False(status.ShowBuffering);
        clock.Advance(TimeSpan.FromSeconds(0.1));
        Assert.True(status.ShowBuffering);
        status.OnStarvation(false);
        Assert.False(status.ShowBuffering);
    }

    [Fact]
    public void Starvation_while_paused_never_shows_and_resuming_while_starved_starts_the_wait()
    {
        var (status, clock, shown) = Create();
        status.OnPaused(true);
        status.OnStarvation(true);
        status.OnBufferingStarted();
        clock.Advance(Second * 10);
        Assert.False(status.ShowBuffering);
        Assert.Empty(shown);

        status.OnPaused(false);
        clock.Advance(TimeSpan.FromSeconds(0.9));
        Assert.False(status.ShowBuffering);
        clock.Advance(TimeSpan.FromSeconds(0.1));
        Assert.True(status.ShowBuffering);
        status.OnPaused(true);
        Assert.False(status.ShowBuffering);
    }

    [Fact]
    public void A_play_the_player_holds_is_not_a_pause_and_starts_the_wait()
    {
        // The owner's stall: after Play, Media Foundation keeps reporting Paused while a start of its own waits on the
        // stalled network. The user is no longer paused, so the 1 s rule applies from the Play.
        var (status, clock, shown) = Create();
        status.OnPaused(true);
        status.OnStarvation(true);
        clock.Advance(Second * 10);
        Assert.Empty(shown);

        status.OnPlayRequested(); // the player still reports Paused
        clock.Advance(TimeSpan.FromSeconds(0.9));
        Assert.False(status.ShowBuffering);
        clock.Advance(TimeSpan.FromSeconds(0.1));
        Assert.True(status.ShowBuffering);

        status.OnPauseRequested(); // the user pauses again before the start lands
        Assert.False(status.ShowBuffering);
        clock.Advance(Second * 10);
        Assert.False(status.ShowBuffering);
    }

    [Fact]
    public void A_held_play_counts_through_the_landing_and_ends_at_playing()
    {
        // When the start lands, Media Foundation reports Buffering, Paused, then Playing: the passing Paused is no pause.
        var (status, clock, _) = Create();
        status.OnPaused(true);
        status.OnPlayRequested();
        status.OnStarvation(true);
        status.OnPaused(false);
        status.OnPaused(true);
        clock.Advance(Second);
        Assert.True(status.ShowBuffering);

        status.OnPaused(false);
        status.OnPlaying();
        status.OnPaused(true); // a later Paused is a pause again
        Assert.False(status.ShowBuffering);
        clock.Advance(Second * 10);
        Assert.False(status.ShowBuffering);
    }

    [Fact]
    public void The_media_ending_drops_a_held_play()
    {
        var (status, clock, _) = Create();
        status.OnPaused(true);
        status.OnPlayRequested();
        status.OnMediaEnded(); // as the screen model's OnEnded: the item's held Play goes with it
        status.OnStarvation(true);
        clock.Advance(Second * 10);
        Assert.False(status.ShowBuffering);
    }

    [Fact]
    public void Reset_drops_a_held_play()
    {
        var (status, clock, _) = Create();
        status.OnPaused(true);
        status.OnPlayRequested();
        status.Reset(); // a Retry: the new item's start asks again
        status.OnStarvation(true);
        clock.Advance(Second * 10);
        Assert.False(status.ShowBuffering);
    }

    [Fact]
    public void Source_failed_end_sets_one_line_error()
    {
        var (status, clock, _) = Create();
        status.OnStarvation(true);
        clock.Advance(Second * 2);
        Assert.True(status.ShowBuffering);

        status.OnSourceState(new SourceState.Failed("gave up"));
        status.OnEnded(EndReason.SourceFailed, null);

        Assert.Equal(ErrorMessages.Stalled, status.Error);
        Assert.False(status.ShowBuffering);
    }

    [Fact]
    public void Source_failed_wins_over_a_retrying_just_before_it()
    {
        var (status, clock, _) = Create();
        status.OnStarvation(true);
        status.OnSourceState(new SourceState.Failed("gave up"));
        status.OnEnded(EndReason.SourceFailed, "SocketException: Connection refused (10.0.0.5:8080)");
        clock.Advance(Second * 5);
        Assert.False(status.ShowBuffering);
        Assert.Equal("Playback stopped unexpectedly", status.Error);
        Assert.Contains("10.0.0.5", status.RawErrorDetail); // raw detail is for the log only
    }

    [Fact]
    public void End_of_media_sets_no_error()
    {
        var (status, clock, _) = Create();
        status.OnEnded(EndReason.EndOfMedia, null);
        clock.Advance(Second * 5);
        Assert.Null(status.Error);
        Assert.False(status.ShowBuffering);
    }

    [Fact]
    public void Overlapping_starvation_causes_clear_only_when_both_end()
    {
        var (status, clock, _) = Create();
        status.OnBufferingStarted();
        status.OnStarvation(true);
        clock.Advance(Second);
        Assert.True(status.ShowBuffering);
        status.OnBufferingEnded();
        Assert.True(status.ShowBuffering);
        status.OnStarvation(false);
        Assert.False(status.ShowBuffering);
    }

    [Fact]
    public void Seeks_during_starvation_do_not_delay_the_line()
    {
        // ← / → pressed during a freeze: a seek doesn't end starvation (its pending Starting deferral counts as starved),
        // so the line still shows 1 s after the freeze began, however many seeks come meanwhile.
        var (status, clock, _) = Create();
        status.OnBufferingStarted();
        for (int i = 0; i < 4; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(0.2));
            Seek(status);
        }
        Assert.False(status.ShowBuffering);
        clock.Advance(TimeSpan.FromSeconds(0.2));
        Assert.True(status.ShowBuffering);
        Seek(status);
        clock.Advance(Second * 5);
        Assert.True(status.ShowBuffering);
    }

    /// <summary>What a seek stuck behind the network produces: its deferral is starvation, and Media Foundation's buffering churns.</summary>
    private static void Seek(PlaybackStatus status)
    {
        status.OnStarvation(true);
        status.OnBufferingEnded();
        status.OnBufferingStarted();
    }

    [Fact]
    public void Reset_after_a_failure_clears_the_error_and_shows_buffering_again_after_1_s_of_starvation()
    {
        // Retry: the failure flag was sticky (a failed source ends starvation for good); Reset starts afresh for the new
        // pipeline, and the cleared error raises Changed so the view hears of it.
        var (status, clock, _) = Create();
        int changes = 0;
        status.Changed += () => changes++;
        status.OnStarvation(true);
        status.OnSourceState(new SourceState.Failed("gave up"));
        status.OnEnded(EndReason.SourceFailed, "gave up after 90 s");
        Assert.Equal(ErrorMessages.Stalled, status.Error);
        int before = changes;

        status.Reset();

        Assert.Null(status.Error);
        Assert.Null(status.RawErrorDetail);
        Assert.False(status.ShowBuffering);
        Assert.True(changes > before, "Reset raised no Changed for the cleared error");
        // The old starvation was cleared too: nothing shows until the new pipeline starves.
        clock.Advance(Second * 5);
        Assert.False(status.ShowBuffering);

        status.OnStarvation(true);
        clock.Advance(TimeSpan.FromSeconds(0.9));
        Assert.False(status.ShowBuffering);
        clock.Advance(TimeSpan.FromSeconds(0.1));
        Assert.True(status.ShowBuffering);

        // And a second failure shows its error again.
        status.OnEnded(EndReason.SourceFailed, "HTTP 503");
        Assert.Equal("Server returned an error (HTTP 503)", status.Error);
        Assert.False(status.ShowBuffering);
    }

    [Fact]
    public void Reset_cancels_a_pending_buffering_line()
    {
        var (status, clock, shown) = Create();
        status.OnBufferingStarted();
        clock.Advance(TimeSpan.FromSeconds(0.9));
        status.Reset();
        clock.Advance(Second * 5);
        Assert.False(status.ShowBuffering);
        Assert.DoesNotContain(true, shown);
    }

    [Fact]
    public void Nothing_happens_after_dispose()
    {
        var (status, clock, shown) = Create();
        status.OnBufferingStarted();
        status.Dispose();
        clock.Advance(Second * 5);
        status.OnBufferingStarted();
        status.OnEnded(EndReason.SourceFailed, null);
        clock.Advance(Second * 5);
        Assert.False(status.ShowBuffering);
        Assert.Null(status.Error);
        Assert.Empty(shown);
    }
}
