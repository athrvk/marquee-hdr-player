namespace Marquee.Core.Sync;

/// <summary>
/// The app's bookkeeping between an audio offset change (M9) and its settle: whether a change waits for its settle's UI step,
/// and whether it is saved yet. The settle's timer only queues that UI step, so a press can land after the timer fired and
/// before the step runs; <see cref="TakeSettled"/> then leaves the change to the newer settle, which handles everything once.
/// Not thread-safe: the app uses it on the UI thread only.
/// </summary>
public sealed class AudioSyncChanges
{
    private bool _changedSinceSettle, _unsaved;

    /// <summary>A change waits for its settle's UI step: it counts as settling (the phase, the resync's check).</summary>
    public bool ChangedSinceSettle => _changedSinceSettle;

    /// <summary>A change was made (a key, the menu, the driver).</summary>
    public void Changed()
    {
        _changedSinceSettle = true;
        _unsaved = true;
    }

    /// <summary>
    /// A settle's UI step: true when it handles the change (the caller saves, arms the resync and checks it). False when no
    /// change waits, or when a newer change is settling already (<paramref name="settleRunning"/>): its own settle handles it.
    /// </summary>
    public bool TakeSettled(bool settleRunning)
    {
        // A newer change is settling: leave the flag set, so the change still counts as settling and the newer settle takes it.
        if (!_changedSinceSettle || settleRunning) return false;
        _changedSinceSettle = false;
        return true;
    }

    /// <summary>True once per unsaved change: the caller saves it now.</summary>
    public bool TakeUnsaved()
    {
        bool unsaved = _unsaved;
        _unsaved = false;
        return unsaved;
    }

    /// <summary>The settle was flushed (the close, a replace, a Retry): no settle step handles the change any more.</summary>
    public void Flushed() => _changedSinceSettle = false;
}
