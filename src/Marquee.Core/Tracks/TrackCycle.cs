namespace Marquee.Core.Tracks;

/// <summary>Pure next-track choices for the A, S and C keys. The order is the catalog's (the panel's) order.</summary>
public static class TrackCycle
{
    /// <summary>The next audio track, wrapping; with one track that track, with none null. No current starts at the first.</summary>
    public static AudioTrack? NextAudio(IReadOnlyList<AudioTrack> tracks, AudioTrack? current)
    {
        if (tracks.Count == 0) return null;
        var at = current is null ? -1 : IndexOf(tracks, t => t.StreamIndex == current.StreamIndex);
        return tracks[(at + 1) % tracks.Count];
    }

    /// <summary>The tracks in order, then Off (null), then the first again. With no tracks, null (Off).</summary>
    public static SubtitleTrack? NextSubtitle(IReadOnlyList<SubtitleTrack> tracks, SubtitleTrack? current)
    {
        if (tracks.Count == 0) return null;
        if (current is null) return tracks[0];
        var at = IndexOf(tracks, t => t.StreamIndex == current.StreamIndex);
        if (at < 0) return tracks[0];
        return at + 1 < tracks.Count ? tracks[at + 1] : null;
    }

    /// <summary>On goes to Off; Off goes to the last track shown, else the first. Null with no tracks.</summary>
    public static SubtitleTrack? ToggleCaptions(
        IReadOnlyList<SubtitleTrack> tracks, SubtitleTrack? current, SubtitleTrack? last)
    {
        if (tracks.Count == 0 || current is not null) return null;
        return last ?? tracks[0];
    }

    private static int IndexOf<T>(IReadOnlyList<T> list, Func<T, bool> match)
    {
        for (var i = 0; i < list.Count; i++) if (match(list[i])) return i;
        return -1;
    }
}

/// <summary>The outcome of an A press: the track, and whether to switch to it now (else it is pending).</summary>
public sealed record AudioPress(AudioTrack? Target, bool ApplyNow);

/// <summary>
/// The A key's queue (UI thread only). A press while a switch can't start moves a pending target on from the previous
/// pending one; when the switch lands, the pending track is applied as one more switch.
/// </summary>
public sealed class AudioCycle
{
    public AudioTrack? Pending { get; private set; }

    /// <summary>Nothing overlaps: an A switch starts only when audio can switch and no skip seek is in flight.</summary>
    public static bool CanSwitchNow(bool canSwitchAudio, bool skipSeekInFlight) => canSwitchAudio && !skipSeekInFlight;

    public AudioPress Press(IReadOnlyList<AudioTrack> tracks, AudioTrack? selected, bool canSwitchNow)
    {
        var target = TrackCycle.NextAudio(tracks, Pending ?? selected);
        if (target is null) return new AudioPress(null, false);
        if (canSwitchNow)
        {
            Pending = null;
            return new AudioPress(target, true);
        }
        // Pressing round onto the selected track queues nothing: a pending track equal to it would be applied as no switch.
        Pending = target.StreamIndex == selected?.StreamIndex ? null : target;
        return new AudioPress(target, false);
    }

    /// <summary>Drops the pending track (a panel audio pick is the newest intent: an older A press must not override it).</summary>
    public void Clear() => Pending = null;

    /// <summary>The pending track unless it is the selected one already; clears it.</summary>
    public AudioTrack? TakePending(AudioTrack? selected)
    {
        var p = Pending;
        Pending = null;
        return p is not null && p.StreamIndex != selected?.StreamIndex ? p : null;
    }
}
