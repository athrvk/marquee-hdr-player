using Microsoft.Extensions.Time.Testing;
using Marquee.Core.Resume;

namespace Marquee.Core.Tests.Resume;

public class ResumeTrackerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "marquee-tracker-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly ResumeKey _key = new("Northbound.S01E03.mkv", 1234);
    private readonly ResumeStore _store;
    private (TimeSpan Position, TimeSpan Duration)? _playback = (new TimeSpan(0, 42, 10), new TimeSpan(1, 50, 41));
    private int _calls;

    public ResumeTrackerTests() => _store = new ResumeStore(Path.Combine(_dir, "resume.json"), _clock);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private ResumeTracker Tracker() => new(_store, _clock, () => { _calls++; return _playback; });
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    [Fact]
    public void Nothing_is_saved_before_playback_has_started()
    {
        using var t = Tracker();
        t.StartFor(_key);
        t.OnPaused();
        t.SaveNow();
        Assert.Null(_store.Get(_key));
        Assert.Equal(0, _calls);
    }

    [Fact]
    public void TrySaveNow_tells_whether_a_point_was_saved()
    {
        using var t = Tracker();
        Assert.Null(t.TrySaveNow()); // not played, no identity
        t.StartFor(_key);
        Assert.Null(t.TrySaveNow()); // not played
        t.OnPlaying();
        Assert.Equal(new TimeSpan(0, 42, 10), t.TrySaveNow());
        Assert.Equal(new TimeSpan(0, 42, 10), _store.Get(_key)?.Position);

        _playback = null; // no times (the item is gone)
        Assert.Null(t.TrySaveNow());
        t.OnEnded();
        _playback = (new TimeSpan(0, 50, 0), new TimeSpan(1, 50, 41));
        Assert.Null(t.TrySaveNow()); // ended
    }

    [Fact]
    public void Start_comes_from_the_store_through_the_policy()
    {
        _store.Save(_key, new TimeSpan(0, 42, 10), new TimeSpan(1, 50, 41));
        using var t = Tracker();
        Assert.Equal(new TimeSpan(0, 42, 10), t.StartFor(_key));
        Assert.Equal(_key, t.Key);
    }

    [Fact]
    public void Saves_every_30_s_while_playing()
    {
        using var t = Tracker();
        t.StartFor(_key);
        t.OnPlaying();
        _clock.Advance(S(29));
        Assert.Null(_store.Get(_key));
        _clock.Advance(S(1));
        Assert.Equal(new TimeSpan(0, 42, 10), _store.Get(_key)?.Position);

        _playback = (new TimeSpan(0, 43, 0), new TimeSpan(1, 50, 41));
        _clock.Advance(S(30));
        Assert.Equal(new TimeSpan(0, 43, 0), _store.Get(_key)?.Position);
    }

    [Fact]
    public void Pause_saves_now_and_stops_the_timer()
    {
        using var t = Tracker();
        t.StartFor(_key);
        t.OnPlaying();
        t.OnPaused();
        Assert.Equal(new TimeSpan(0, 42, 10), _store.Get(_key)?.Position);
        var calls = _calls;
        _clock.Advance(S(60));
        Assert.Equal(calls, _calls);
    }

    [Fact]
    public void Unknown_playback_or_duration_saves_nothing()
    {
        using var t = Tracker();
        t.StartFor(_key);
        t.OnPlaying();
        _playback = null;
        _clock.Advance(S(30));
        _playback = (new TimeSpan(0, 5, 0), TimeSpan.Zero);
        _clock.Advance(S(30));
        Assert.Null(_store.Get(_key));
    }

    [Fact]
    public void Ended_clears_the_entry()
    {
        using var t = Tracker();
        t.StartFor(_key);
        t.OnPlaying();
        t.SaveNow();
        Assert.NotNull(_store.Get(_key));
        t.OnEnded();
        Assert.Null(_store.Get(_key));
        _clock.Advance(S(60));
        t.SaveNow();
        Assert.Null(_store.Get(_key));
    }

    [Fact]
    public void Late_identity_within_30_s_jumps_once()
    {
        _store.Save(_key, new TimeSpan(0, 42, 10), new TimeSpan(1, 50, 41));
        using var t = Tracker();
        t.OnOpened();
        _clock.Advance(S(29));
        Assert.Equal(new TimeSpan(0, 42, 10), t.OnLateIdentity(_key));
        Assert.Null(t.OnLateIdentity(_key));
    }

    [Fact]
    public void Late_identity_reads_the_stored_point_before_saves_can_use_the_key()
    {
        _store.Save(_key, new TimeSpan(0, 42, 10), new TimeSpan(1, 50, 41));
        using var t = Tracker();
        t.OnOpened();
        t.OnPlaying(); // playing from 0, the identity still unknown
        _playback = (S(25), new TimeSpan(1, 50, 41));
        // A save (a timer tick or a pause) lands between the read and the key: it finds no key yet and writes nothing.
        t.AfterLateRead = t.SaveNow;
        _clock.Advance(S(25));
        Assert.Equal(new TimeSpan(0, 42, 10), t.OnLateIdentity(_key));
        Assert.Equal(new TimeSpan(0, 42, 10), _store.Get(_key)?.Position);
    }

    [Fact]
    public void Late_identity_after_30_s_does_not_jump()
    {
        _store.Save(_key, new TimeSpan(0, 42, 10), new TimeSpan(1, 50, 41));
        using var t = Tracker();
        t.OnOpened();
        _clock.Advance(S(31));
        Assert.Null(t.OnLateIdentity(_key));
        Assert.Equal(_key, t.Key);
        t.OnPlaying();
        _clock.Advance(S(30));
        Assert.NotNull(_store.Get(_key)); // saves continue under the late key
    }

    [Fact]
    public void Late_identity_after_a_user_seek_does_not_jump()
    {
        _store.Save(_key, new TimeSpan(0, 42, 10), new TimeSpan(1, 50, 41));
        using var t = Tracker();
        t.OnOpened();
        t.OnUserSeek();
        _clock.Advance(S(5));
        Assert.Null(t.OnLateIdentity(_key));
    }

    [Fact]
    public void Home_undoes_until_60_s()
    {
        using (var t = Tracker())
        {
            t.OnResumed();
            _clock.Advance(S(59));
            Assert.True(t.TryUndo());
        }
        using var late = Tracker();
        late.OnResumed();
        _clock.Advance(S(60));
        Assert.False(late.TryUndo());
    }

    [Fact]
    public void Home_undo_ends_at_the_first_user_seek_and_works_once()
    {
        using (var t = Tracker())
        {
            t.OnResumed();
            Assert.True(t.TryUndo());
            Assert.False(t.TryUndo());
        }
        using var seeked = Tracker();
        seeked.OnResumed();
        seeked.OnUserSeek();
        Assert.False(seeked.TryUndo());
    }

    [Fact]
    public void The_resume_seek_itself_does_not_end_the_undo_window()
    {
        using var t = Tracker();
        t.OnResumed();
        Assert.True(t.TryUndo());
    }

    [Fact]
    public void Undo_without_a_resume_is_false()
    {
        using var t = Tracker();
        Assert.False(t.TryUndo());
    }
}
