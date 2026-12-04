using Marquee.Core.Sync;
using Microsoft.Extensions.Time.Testing;

namespace Marquee.Core.Tests.Sync;

/// <summary>
/// The App's settle handling, wired as the App wires it: the settle's timer only queues the UI step (here a queue standing for
/// the dispatcher), and the UI step asks <see cref="AudioSyncChanges.TakeSettled"/> whether it handles the change (save, arm,
/// check). A fake clock drives the timer.
/// </summary>
public class AudioSyncChangesTests
{
    private sealed class Rig : IDisposable
    {
        public readonly FakeTimeProvider Clock = new();
        public readonly SyncSettle Settle;
        public readonly AudioSyncChanges Changes = new();
        public readonly Queue<Action> Ui = new();
        public int Handled;

        public Rig()
        {
            Settle = new SyncSettle(Clock);
            Settle.Settled += () => Ui.Enqueue(OnSettled); // the timer thread only queues, as OnSettleFired does
        }

        void OnSettled()
        {
            if (Changes.TakeSettled(Settle.Running)) Handled++;
        }

        public void Press()
        {
            Changes.Changed();
            Settle.Changed();
        }

        public void RunUi()
        {
            while (Ui.TryDequeue(out var step)) step();
        }

        public void Dispose() => Settle.Dispose();
    }

    [Fact]
    public void A_burst_is_handled_once_by_its_settle()
    {
        using var rig = new Rig();
        rig.Press();
        rig.Clock.Advance(TimeSpan.FromMilliseconds(300));
        rig.Press();
        Assert.True(rig.Changes.ChangedSinceSettle);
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

        rig.Press(); // before A runs: the settle runs again
        rig.RunUi(); // A: a newer change is settling, so A leaves it to that settle
        Assert.Equal(0, rig.Handled);
        Assert.True(rig.Changes.ChangedSinceSettle); // still counts as settling (AudioSyncNow, the resync's SettleRunning)

        rig.Clock.Advance(SyncSettle.Delay); // the second settle (B)
        rig.RunUi();
        Assert.Equal(1, rig.Handled); // handled, so the resync is armed and checked: never stuck at "applying"
        Assert.False(rig.Changes.ChangedSinceSettle);
    }

    [Fact]
    public void A_settle_with_no_change_does_nothing()
    {
        var changes = new AudioSyncChanges();
        Assert.False(changes.TakeSettled(settleRunning: false));
    }

    [Fact]
    public void Unsaved_is_taken_once_per_change()
    {
        var changes = new AudioSyncChanges();
        Assert.False(changes.TakeUnsaved());
        changes.Changed();
        changes.Changed();
        Assert.True(changes.TakeUnsaved());
        Assert.False(changes.TakeUnsaved());
    }

    [Fact]
    public void A_flush_drops_the_pending_settle_but_keeps_the_unsaved_change()
    {
        using var rig = new Rig();
        rig.Press();
        rig.Clock.Advance(SyncSettle.Delay); // fired, UI step queued (a closing or replacing window may never run it)
        rig.Settle.Flush();
        rig.Changes.Flushed();
        Assert.False(rig.Changes.ChangedSinceSettle);
        rig.RunUi();
        Assert.Equal(0, rig.Handled); // the queued step finds nothing: the flush saved it
        Assert.True(rig.Changes.TakeUnsaved());
    }
}
