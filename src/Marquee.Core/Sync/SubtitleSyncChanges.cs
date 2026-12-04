namespace Marquee.Core.Sync;

/// <summary>
/// A right to save one track's subtitle offset (<see cref="SubtitleSyncChanges.Permit"/>): the track key, the value, and the
/// track's change count and the flush count it was taken at.
/// </summary>
public readonly record struct SubtitleSavePermit(string Track, TimeSpan Value, long Change, long Flush);

/// <summary>
/// The app's bookkeeping between a subtitle offset change (M9) and its settle and save, per item.
/// <para>
/// <b>The settle step</b> (UI thread only), the rule <see cref="AudioSyncChanges"/> has: whether a change waits for its
/// settle's UI step, and <see cref="TakeSettled"/> leaves a change to a newer settle that is already running.
/// </para>
/// <para>
/// <b>Save permits</b> (any thread). A re-time run saves its value on its worker once it is done, which can be after a newer
/// press on the track, or after a flush (the close, a replace, a Retry) has saved a newer value. So the settle takes a
/// <see cref="Permit"/> when it starts the run, and the run saves through <see cref="TrySave"/>, which writes only while no
/// press on that track (<see cref="Changed"/>) and no flush (<see cref="Flushed"/>) has come since. The check and the write
/// happen under one lock, which <see cref="Changed"/> and <see cref="Flushed"/> also take: a flush that comes during a save
/// waits for it, so the flush's own save (after <see cref="Flushed"/>) always lands last.
/// </para>
/// </summary>
public sealed class SubtitleSyncChanges
{
    private readonly object _gate = new();
    private readonly Dictionary<string, long> _changes = new(StringComparer.Ordinal); // under _gate
    private long _flushes; // under _gate
    private bool _changedSinceSettle; // the UI thread's

    /// <summary>A change waits for its settle's UI step (also after the settle fired, until that step runs). UI thread.</summary>
    public bool ChangedSinceSettle => _changedSinceSettle;

    /// <summary>A change of <paramref name="track"/>'s offset (a key, the menu, the driver): earlier permits for it go stale. UI thread.</summary>
    public void Changed(string track)
    {
        _changedSinceSettle = true;
        lock (_gate) _changes[track] = _changes.GetValueOrDefault(track) + 1;
    }

    /// <summary>
    /// A settle's UI step: true when it handles the change (re-times the tracks). False when no change waits, or when a newer
    /// change is settling already (<paramref name="settleRunning"/>): that settle handles it. UI thread.
    /// </summary>
    public bool TakeSettled(bool settleRunning)
    {
        if (!_changedSinceSettle || settleRunning) return false;
        _changedSinceSettle = false;
        return true;
    }

    /// <summary>The right to save <paramref name="value"/> for <paramref name="track"/> later, as of now. Any thread.</summary>
    public SubtitleSavePermit Permit(string track, TimeSpan value)
    {
        lock (_gate) return new(track, value, _changes.GetValueOrDefault(track), _flushes);
    }

    /// <summary>
    /// Runs <paramref name="save"/> with the permit's track and value, under the lock, unless a press on the track or a flush
    /// came after the permit was taken (then false, nothing saved). Any thread. <paramref name="save"/> must not call back
    /// into this object.
    /// </summary>
    public bool TrySave(SubtitleSavePermit permit, Action<string, TimeSpan> save)
    {
        ArgumentNullException.ThrowIfNull(save);
        lock (_gate)
        {
            if (permit.Flush != _flushes || permit.Change != _changes.GetValueOrDefault(permit.Track)) return false;
            save(permit.Track, permit.Value);
            return true;
        }
    }

    /// <summary>
    /// The settle was flushed (the close, a replace, a Retry): no settle step handles a change any more, and every permit
    /// taken before is stale; a save in progress is waited for. The caller then saves the unsaved values itself. UI thread.
    /// </summary>
    public void Flushed()
    {
        _changedSinceSettle = false;
        lock (_gate) _flushes++;
    }
}
