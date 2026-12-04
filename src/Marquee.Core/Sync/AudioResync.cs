using Marquee.Core.Playback;

namespace Marquee.Core.Sync;

/// <summary>What <see cref="AudioResync.Check"/> decided. "Disarms" means <see cref="AudioResync.Armed"/> became false.</summary>
public enum ResyncOutcome
{
    /// <summary>Not armed: nothing to do.</summary>
    Idle,
    /// <summary>The wanted offset is already in effect (a seek or switch bound it meanwhile). Disarms.</summary>
    NotNeeded,
    /// <summary>The item has no video lane or no playable audio: the offset is ignored. Disarms.</summary>
    NoVideo,
    /// <summary>The source can't seek: the offset applies from the next item. Disarms.</summary>
    CantSeek,
    /// <summary>The Finished card is up: no seek. Disarms.</summary>
    Finished,
    /// <summary>The keys haven't gone quiet yet. Stays armed.</summary>
    Settling,
    /// <summary>A seek, a switch or a pending start is in progress. Stays armed.</summary>
    Busy,
    /// <summary>Paused: issued after Play. Stays armed.</summary>
    Held,
    /// <summary>No seek target is far enough from the position. Disarms.</summary>
    NoTarget,
    /// <summary>Seek to <see cref="ResyncStep.Target"/> now. Disarms.</summary>
    Issue,
}

/// <summary>Everything <see cref="AudioResync.Check"/> looks at, read by the caller on the UI thread.</summary>
public readonly record struct ResyncInput(TimeSpan Wanted, TimeSpan InEffect, bool CanSyncAudio, bool CanSeek, bool Finished,
    bool SettleRunning, bool SeekOrSwitchBusy, bool StartPending, bool Paused, TimeSpan Position, TimeSpan Duration);

/// <summary>The decision, and for <see cref="ResyncOutcome.Issue"/> the position to seek to.</summary>
public readonly record struct ResyncStep(ResyncOutcome Outcome, TimeSpan Target = default);

/// <summary>
/// The decision behind an audio resync (M9). A new audio offset reaches the pump only at a seek (it is bound to a generation),
/// so after a settled change the app seeks half a second away, which makes the new offset take effect without a visible jump. This
/// class holds whether a resync is wanted (<see cref="Armed"/>) and decides, each time the app asks, whether to issue it now,
/// keep waiting or give up. Pure: the caller reads the state into a <see cref="ResyncInput"/> and acts on the result.
/// </summary>
public sealed class AudioResync
{
    /// <summary>How far from the position the resync seeks.</summary>
    public static readonly TimeSpan BackOff = TimeSpan.FromSeconds(0.5);

    private readonly object _gate = new();
    private bool _armed;

    /// <summary>A resync is wanted and not yet issued or given up.</summary>
    public bool Armed { get { lock (_gate) return _armed; } }

    /// <summary>A settled audio change: a resync is wanted.</summary>
    public void Arm() { lock (_gate) _armed = true; }

    /// <summary>Drops a resync that was wanted (the item is going: the close, a replace, a Retry). Nothing is logged by a later check.</summary>
    public void Disarm() { lock (_gate) _armed = false; }

    /// <summary>
    /// One look at the state. The order decides (each line first):
    /// not armed, Idle; no video or audio, NoVideo; wanted is in effect, NotNeeded; can't seek, CantSeek; Finished; still settling,
    /// Settling; a seek, a switch or a start in progress, Busy; paused, Held; no target, NoTarget; otherwise Issue.
    /// </summary>
    public ResyncStep Check(in ResyncInput input)
    {
        lock (_gate)
        {
            if (!_armed) return new(ResyncOutcome.Idle);
            if (!input.CanSyncAudio) return Disarm(ResyncOutcome.NoVideo);
            if (input.Wanted == input.InEffect) return Disarm(ResyncOutcome.NotNeeded);
            if (!input.CanSeek) return Disarm(ResyncOutcome.CantSeek);
            if (input.Finished) return Disarm(ResyncOutcome.Finished);
            if (input.SettleRunning) return new(ResyncOutcome.Settling);
            if (input.SeekOrSwitchBusy || input.StartPending) return new(ResyncOutcome.Busy);
            if (input.Paused) return new(ResyncOutcome.Held);
            if (Target(input.Position, input.Duration) is not { } target) return Disarm(ResyncOutcome.NoTarget);
            _armed = false;
            return new(ResyncOutcome.Issue, target);
        }
    }

    /// <summary>
    /// The seek target for a resync at <paramref name="position"/>: half a second ahead when the position is under 0.5 s,
    /// else half a second back, through <see cref="SeekClamp.Target"/>. When the clamp leaves it closer than
    /// <see cref="BackOff"/> (near the end, or a very short item), the other side; null when neither side is far enough, or the
    /// duration is unknown. A target must be at least 0.5 s away for Media Foundation to send a Starting with a position.
    /// </summary>
    /// <remarks>
    /// The test here is strict (&lt; 0.5 s). The chapter no-op test (<c>ChapterJump.IsNoOp</c>) is inclusive (≤ 0.5 s). They
    /// answer different questions (is this seek far enough to be a real one, against is this jump close enough to be a no-op),
    /// and exactly 0.5 s apart is harmless either way.
    /// </remarks>
    public static TimeSpan? Target(TimeSpan position, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero) return null;
        bool ahead = position < BackOff;
        var t = SeekClamp.Target(ahead ? position + BackOff : position - BackOff, duration);
        if (Abs(t - position) >= BackOff) return t;
        t = SeekClamp.Target(ahead ? position - BackOff : position + BackOff, duration);
        return Abs(t - position) >= BackOff ? t : null;
    }

    private ResyncStep Disarm(ResyncOutcome outcome)
    {
        _armed = false;
        return new(outcome);
    }

    private static TimeSpan Abs(TimeSpan t) => t < TimeSpan.Zero ? -t : t;
}
