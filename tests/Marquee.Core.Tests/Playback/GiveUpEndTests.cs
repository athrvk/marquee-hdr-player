using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Resume;
using Marquee.Core.Screen;
using Microsoft.Extensions.Time.Testing;

namespace Marquee.Core.Tests.Playback;

/// <summary>
/// An end after a source failure is not an end: at the 90 s give-up Media Foundation can raise MediaEnded with the position
/// jumped to the duration. These wire the status, the screen and the resume tracker as the window's handlers do.
/// </summary>
public class GiveUpEndTests : IDisposable
{
    private static readonly TimeSpan Duration = new(1, 50, 41);
    private static readonly TimeSpan GoodPoint = new(0, 42, 10);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "marquee-giveup-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly ResumeKey _key = new("Northbound.S01E03.mkv", 1234);
    private readonly ResumeStore _store;
    private readonly PlaybackStatus _status;
    private readonly ScreenModel _screen;
    private readonly ResumeTracker _tracker;
    private TimeSpan _position = GoodPoint;

    public GiveUpEndTests()
    {
        _store = new ResumeStore(Path.Combine(_dir, "resume.json"), _clock);
        _status = new PlaybackStatus(_clock);
        _screen = new ScreenModel(_clock);
        _tracker = new ResumeTracker(_store, _clock, () => (_position, Duration));
        _tracker.StartFor(_key);
        _tracker.OnPlaying();
        _screen.OnPlaying();
    }

    public void Dispose()
    {
        _tracker.Dispose();
        _status.Dispose();
        _screen.Dispose();
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    /// <summary>The window's MediaEnded handler.</summary>
    private void MediaEnded()
    {
        if (!_status.OnMediaEnded()) return;
        _screen.OnEnded();
        _tracker.OnEnded();
    }

    /// <summary>The window's source Ended handler (SourceFailed).</summary>
    private void SourceFailed()
    {
        _status.OnEnded(EndReason.SourceFailed, "gave up");
        _tracker.OnSourceFailed((_position, Duration))?.Invoke(); // the bar's times at the failure signal
        _screen.OnSourceError(_status.Error!);
    }

    [Fact]
    public void An_end_after_a_source_failure_keeps_the_resume_entry_and_the_error_card()
    {
        SourceFailed();
        _position = Duration; // Media Foundation's jump
        MediaEnded();
        _tracker.OnPaused();
        _clock.Advance(ResumeTracker.SaveEvery * 2);

        Assert.Equal(GoodPoint, _store.Get(_key)?.Position);
        Assert.Equal(Card.Error, _screen.State.Card);
    }

    [Fact]
    public void The_last_good_point_is_saved_when_the_source_fails()
    {
        SourceFailed();
        Assert.Equal(GoodPoint, _store.Get(_key)?.Position);
    }

    [Fact]
    public void A_normal_end_still_clears_the_entry_and_shows_Finished()
    {
        _tracker.SaveNow();
        Assert.NotNull(_store.Get(_key));
        MediaEnded();
        Assert.Null(_store.Get(_key));
        Assert.Equal(Card.Finished, _screen.State.Card);
    }

    [Fact]
    public void After_a_retry_a_real_end_clears_normally()
    {
        SourceFailed();
        MediaEnded(); // ignored
        Assert.Equal(GoodPoint, _store.Get(_key)?.Position);

        // Retry: a clean slate, the new item plays.
        _screen.Retrying(true);
        _status.Reset();
        _screen.Reopening();
        _screen.Retrying(false);
        _tracker.OnRetry();
        _tracker.OnPlaying();
        _screen.OnPlaying();
        _position = new TimeSpan(0, 50, 0);
        _tracker.SaveNow();
        Assert.Equal(_position, _store.Get(_key)?.Position);

        MediaEnded();
        Assert.Null(_store.Get(_key));
        Assert.Equal(Card.Finished, _screen.State.Card);
    }

    [Fact]
    public void The_status_says_whether_an_end_is_real()
    {
        Assert.True(_status.OnMediaEnded());
        _status.OnEnded(EndReason.SourceFailed, "gave up");
        Assert.False(_status.OnMediaEnded());
        _status.Reset();
        Assert.True(_status.OnMediaEnded());
    }

    [Fact]
    public void A_source_failure_seen_only_in_the_source_state_also_makes_the_end_not_real()
    {
        _status.OnSourceState(new SourceState.Failed("gave up"));
        Assert.False(_status.OnMediaEnded());
    }

    [Fact]
    public void The_container_ending_normally_does_not_make_a_later_end_not_real()
    {
        _status.OnEnded(EndReason.EndOfMedia, null);
        Assert.True(_status.OnMediaEnded());
    }

    [Fact]
    public void A_pause_save_before_the_failure_signal_is_overwritten_by_the_last_good_point()
    {
        _tracker.SaveNow();
        _position = Duration; // Media Foundation ended its streams: the position jumped
        _tracker.OnPaused(); // the end's Paused saves the jumped position
        _tracker.OnSourceFailed((GoodPoint, Duration))?.Invoke(); // the bar's times read at the earliest failure signal
        Assert.Equal(GoodPoint, _store.Get(_key)?.Position);
    }

    [Fact]
    public void After_the_failure_signal_no_save_can_store_the_jumped_position()
    {
        _tracker.SaveNow();
        var write = _tracker.OnSourceFailed((GoodPoint, Duration));
        _position = Duration;
        _tracker.OnPaused();
        _tracker.SaveNow();
        _clock.Advance(ResumeTracker.SaveEvery * 3); // the timer is stopped
        write?.Invoke();
        Assert.Equal(GoodPoint, _store.Get(_key)?.Position);
    }

    [Fact]
    public void A_second_failure_signal_of_the_same_failure_does_nothing()
    {
        Assert.NotNull(_tracker.OnSourceFailed((GoodPoint, Duration)));
        Assert.Null(_tracker.OnSourceFailed((Duration, Duration)));
    }

    [Fact]
    public void A_failure_signal_with_the_position_at_the_duration_writes_nothing()
    {
        _tracker.SaveNow();
        Assert.Null(_tracker.OnSourceFailed((Duration, Duration)));
        Assert.Equal(GoodPoint, _store.Get(_key)?.Position);
    }

    [Fact]
    public void Playing_after_a_retry_unfreezes_the_tracker_for_the_next_failure()
    {
        _tracker.OnSourceFailed((GoodPoint, Duration))?.Invoke();
        _tracker.OnRetry();
        _tracker.OnPlaying(); // the retried item plays
        _position = new TimeSpan(0, 50, 0);
        _tracker.SaveNow();
        Assert.Equal(_position, _store.Get(_key)?.Position);
        Assert.NotNull(_tracker.OnSourceFailed((_position, Duration)));
    }

    [Fact]
    public void The_failed_items_own_Playing_does_not_unfreeze_the_tracker()
    {
        _tracker.SaveNow();
        _tracker.OnSourceFailed((GoodPoint, Duration))?.Invoke();
        _tracker.OnPlaying(); // a held start lands as the pump ends; no Retry
        _position = Duration; // the end's jump
        _clock.Advance(ResumeTracker.SaveEvery * 3); // the save timer OnPlaying re-created ticks while frozen
        _tracker.OnPaused();
        _tracker.SaveNow();
        Assert.Equal(GoodPoint, _store.Get(_key)?.Position);
    }

    [Fact]
    public void A_freeze_with_no_times_writes_nothing_and_keeps_what_the_store_holds()
    {
        _tracker.SaveNow();
        Assert.Null(_tracker.OnSourceFailed(null)); // the MediaEnded handler's last fallback
        _position = Duration;
        _tracker.OnPaused();
        Assert.Equal(GoodPoint, _store.Get(_key)?.Position);
    }

    [Fact]
    public void A_media_end_the_source_already_calls_a_failure_is_not_real_even_before_its_callbacks()
    {
        Assert.False(_status.OnMediaEnded(sourceFailed: true));
        Assert.True(_status.OnMediaEnded(sourceFailed: false));
    }
}
