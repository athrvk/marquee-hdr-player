using Marquee.Core.Sync;
using Microsoft.Extensions.Time.Testing;

namespace Marquee.Core.Tests.Sync;

/// <summary>
/// The App's subtitle offset bookkeeping (M9, Task 7 fix round 1): the settle step's flag, wired as the App wires it (the
/// settle's timer only queues the UI step; a fake clock drives it), and the save permits that keep a re-time run's save from
/// landing over a newer value. The interleavings are driven step by step, never by timing.
/// </summary>
public class SubtitleSyncChangesTests
{
    private const string Track = "stream:2", Other = "file:Northbound.S01E03.en.srt";

    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    private sealed class Rig : IDisposable
    {
        public readonly FakeTimeProvider Clock = new();
        public readonly SyncSettle Settle;
        public readonly SubtitleSyncChanges Changes = new();
        public readonly Queue<Action> Ui = new();
        public int Handled;

        public Rig()
        {
            Settle = new SyncSettle(Clock);
            Settle.Settled += () => Ui.Enqueue(OnSettled); // the timer thread only queues, as the App's OnSettleFired does
        }

        void OnSettled()
        {
            if (Changes.TakeSettled(Settle.Running)) Handled++;
        }

        public void Press(string track = Track)
        {
            Changes.Changed(track);
            Settle.Changed();
        }

        public void RunUi()
        {
            while (Ui.TryDequeue(out var step)) step();
        }

        public void Dispose() => Settle.Dispose();
    }

    /// <summary>The resume store, as far as these saves go: the last value written per track.</summary>
    private sealed class Store
    {
        public readonly Dictionary<string, TimeSpan> Values = [];

        public void Save(string track, TimeSpan value) => Values[track] = value;
    }

    [Fact]
    public void A_burst_is_handled_once_by_its_settle()
    {
        using var rig = new Rig();
        rig.Press();
        rig.Clock.Advance(Ms(300));
        rig.Press();
        rig.Clock.Advance(SyncSettle.Delay);
        rig.RunUi();
        Assert.Equal(1, rig.Handled);
        Assert.False(rig.Changes.ChangedSinceSettle);
    }

    [Fact]
    public void A_press_between_the_settle_firing_and_its_UI_step_is_handled_by_the_next_settle()
    {
        using var rig = new Rig();
        rig.Press();
        rig.Clock.Advance(SyncSettle.Delay); // fired: the UI step (A) is queued, not run
        Assert.Single(rig.Ui);
        Assert.False(rig.Settle.Running);
        Assert.True(rig.Changes.ChangedSinceSettle); // the F6 gap still reads as busy

        rig.Press(); // before A runs: the settle runs again
        rig.RunUi(); // A leaves the change to the running settle
        Assert.Equal(0, rig.Handled);
        Assert.True(rig.Changes.ChangedSinceSettle);

        rig.Clock.Advance(SyncSettle.Delay);
        rig.RunUi();
        Assert.Equal(1, rig.Handled); // re-timed once, by the newer settle
        Assert.False(rig.Changes.ChangedSinceSettle);
    }

    [Fact]
    public void A_flush_drops_the_pending_settle_step()
    {
        using var rig = new Rig();
        rig.Press();
        rig.Clock.Advance(SyncSettle.Delay); // fired, UI step queued (a closing or replacing window may never run it)
        rig.Settle.Flush();
        rig.Changes.Flushed();
        Assert.False(rig.Changes.ChangedSinceSettle);
        rig.RunUi();
        Assert.Equal(0, rig.Handled); // the flush saved it
    }

    [Fact]
    public void A_run_that_ends_after_a_flush_never_saves_over_the_flushed_value()
    {
        // The review's sequence: A settles and its run starts; the user presses B during the run; a close, replace or Retry
        // flushes and saves B; then run A ends done, and its save must not write A over B.
        var changes = new SubtitleSyncChanges();
        var store = new Store();
        changes.Changed(Track);
        var runA = changes.Permit(Track, Ms(500)); // the settle's step, as it starts run A

        changes.Changed(Track); // B, during run A
        changes.Flushed(); // the flush, then its own save of B
        store.Save(Track, Ms(600));

        Assert.False(changes.TrySave(runA, store.Save)); // run A ends done after the flush
        Assert.Equal(Ms(600), store.Values[Track]);
    }

    [Fact]
    public void A_newer_press_on_the_track_makes_the_running_save_stale_and_its_own_settle_saves()
    {
        var changes = new SubtitleSyncChanges();
        var store = new Store();
        changes.Changed(Track);
        var runA = changes.Permit(Track, Ms(500));
        changes.Changed(Track); // B, before run A is done
        var runB = changes.Permit(Track, Ms(600)); // B's settle supersedes run A

        Assert.True(changes.TrySave(runB, store.Save));
        Assert.False(changes.TrySave(runA, store.Save)); // A ends after B (it would not be done; nor may it save)
        Assert.Equal(Ms(600), store.Values[Track]);
    }

    [Fact]
    public void A_press_on_another_track_leaves_the_running_save_valid()
    {
        var changes = new SubtitleSyncChanges();
        var store = new Store();
        changes.Changed(Track);
        var run = changes.Permit(Track, Ms(-300));
        changes.Changed(Other); // each track its own value (ruling 14)

        Assert.True(changes.TrySave(run, store.Save));
        Assert.Equal(Ms(-300), store.Values[Track]);
    }

    [Fact]
    public void A_permit_taken_after_the_flush_saves()
    {
        // A late key's save, or a Retry's next settle: the flush only stales what came before it.
        var changes = new SubtitleSyncChanges();
        var store = new Store();
        changes.Changed(Track);
        changes.Flushed();
        var late = changes.Permit(Track, Ms(200));

        Assert.True(changes.TrySave(late, store.Save));
        Assert.Equal(Ms(200), store.Values[Track]);
    }
}
