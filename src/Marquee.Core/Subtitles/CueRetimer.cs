namespace Marquee.Core.Subtitles;

/// <summary>
/// One cue as placed on a Media Foundation track: <see cref="Start"/> and <see cref="Duration"/> on its timeline (shifted by
/// the track's subtitle offset Δs, then clamped to the origin), its <see cref="Id"/> (content start, serial, epoch: see
/// <see cref="CueId"/>), and the raw cue (content time) it came from.
/// </summary>
public readonly record struct CuePlacement(string Id, int StreamIndex, TimeSpan Start, TimeSpan Duration, SubtitleCue Raw);

/// <summary>
/// Puts cues on, and takes them off, the timed metadata tracks (the App's Media Foundation side). Called under the
/// retimer's lock, on whichever thread holds it: the pump thread for a new cue, the re-time worker for a run. It may throw;
/// the retimer logs the failure and carries on.
/// </summary>
public interface ICueTrackWriter
{
    void Add(CuePlacement cue);

    void Remove(int streamIndex, string id);
}

/// <summary>
/// One re-time of one track (<see cref="CueRetimer.Begin"/>), stepped in chunks by <see cref="CueRetimer.Step"/>. Its
/// counts and flags change under the retimer's lock and can be read from any thread.
/// </summary>
public sealed class RetimeRun
{
    private int _removed, _added;
    private volatile bool _done, _superseded;

    internal RetimeRun(CueRetimer owner, int streamIndex, int epoch, TimeSpan offset, CueRetimer.Entry[] entries)
    {
        Owner = owner;
        StreamIndex = streamIndex;
        Epoch = epoch;
        Offset = offset;
        Entries = entries;
    }

    public int StreamIndex { get; }

    /// <summary>The track's epoch this run places its cues in.</summary>
    public int Epoch { get; }

    /// <summary>The track's offset Δs this run places its cues at.</summary>
    public TimeSpan Offset { get; }

    /// <summary>Old cues removed from the track so far.</summary>
    public int Removed => Volatile.Read(ref _removed);

    /// <summary>Cues of the snapshot placed again so far (a cue that ends before 0 after the shift isn't placed).</summary>
    public int Added => Volatile.Read(ref _added);

    /// <summary>Every cue of the snapshot was handled.</summary>
    public bool Done => _done;

    /// <summary>A newer <see cref="CueRetimer.Begin"/> on the same track took over; this run stopped where it was.</summary>
    public bool Superseded => _superseded;

    internal CueRetimer Owner { get; }

    // The track's cues when the run began; later cues are placed at this run's epoch already.
    internal CueRetimer.Entry[] Entries { get; }

    internal int Next { get; set; }

    internal void CountRemoved() => Interlocked.Increment(ref _removed);

    internal void CountAdded() => Interlocked.Increment(ref _added);

    internal void MarkDone() => _done = true;

    internal void MarkSuperseded() => _superseded = true;
}

/// <summary>
/// The subtitle re-time (M9, spec B2): places every cue on its track at <c>content start + Δs</c> of that track, and moves a
/// track's cues when its Δs changes, by removing them and adding them again under ids of a new <b>offset epoch</b>.
/// <para>
/// <b>Raw cues.</b> <see cref="Add"/> records every cue it is given in content time (pre-flight F13: the retimer records them,
/// instead of a snapshot of the source's cue history). A run re-times from these, never from what was placed, so a cue that a
/// negative Δs dropped (it ended before 0) or clamped (it straddled 0) comes back at its real start when Δs moves back. The
/// clamp applies <b>after</b> the shift; the id keeps the content start.
/// </para>
/// <para>
/// <b>Runs.</b> <see cref="Begin"/> bumps the track's epoch, sets its Δs and takes a snapshot of its cues, in one short lock
/// section. From then on <see cref="Add"/> places new cues at the new Δs and epoch, so they are not in the snapshot and are
/// never placed twice. <see cref="Step"/> then handles up to <see cref="ChunkSize"/> cues of the snapshot per call, each a pair:
/// remove its old id (when <see cref="RemoveOld"/>), add it at the new placement. A newer <see cref="Begin"/> on the
/// <b>same</b> track supersedes an older run (it stops where it is; the newer run handles every cue, including the ones the
/// older run already moved); a run on another track is left alone.
/// </para>
/// <para>
/// <b>Threads and locks.</b> Thread-safe. The pump adds cues on its thread while it holds the source's cue lock, so the lock
/// order is the source's <c>_cueGate</c>, then this retimer's lock; never the other way round. Every writer call is made under
/// this lock, so the pump's <see cref="Add"/> waits at most one chunk (at most <c>2 × ChunkSize</c> Media Foundation calls,
/// pre-flight F14). Nothing the writer triggers synchronously may take the source's cue lock. The log is written after the
/// lock is released. <see cref="Close"/> takes the lock too: once it returns, no writer call is in progress or will start.
/// <see cref="OffsetOf"/> and <see cref="EpochOf"/> never wait for the lock.
/// </para>
/// </summary>
public sealed class CueRetimer(ICueTrackWriter writer, Action<string>? log = null)
{
    /// <summary>The most cues (remove and add pairs) one <see cref="Step"/> handles.</summary>
    public const int ChunkSize = 32;

    private readonly object _gate = new();
    private readonly Dictionary<int, Track> _tracks = [];
    // Each track's timing, replaced whole under the lock and read without it.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, Timing> _timings = new();
    private int _serial;
    private bool _closed;

    /// <summary>
    /// Whether a run removes a cue's old id before adding the new one (Task 1's finding: removal raises the cue's exit and
    /// nothing else, so it is safe). False leaves the old cues on the track, where their epoch makes the router drop them.
    /// </summary>
    public bool RemoveOld { get; init; } = true;

    /// <summary>
    /// Records <paramref name="raw"/> (content time) and places it at its track's Δs and epoch. Null when it isn't on the
    /// track: it ends at or before 0 after the shift (kept for a later re-time), the writer failed (logged), or the retimer is
    /// closed (nothing recorded). Never throws.
    /// </summary>
    public CuePlacement? Add(SubtitleCue raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        string? failure = null;
        CuePlacement? placed;
        lock (_gate)
        {
            if (_closed) return null;
            var track = TrackOf(raw.StreamIndex);
            var entry = new Entry(raw, ++_serial);
            track.Entries.Add(entry);
            placed = Place(track, entry, ref failure);
        }
        if (failure is not null) log?.Invoke(failure);
        return placed;
    }

    /// <summary>
    /// Starts a re-time of <paramref name="streamIndex"/>'s cues to <paramref name="offset"/>: the track's epoch goes up by one
    /// and its Δs becomes <paramref name="offset"/> at once (for every cue added from now on), and an older run on the track
    /// is superseded. Then call <see cref="Step"/> until it returns false. After <see cref="Close"/> the run does nothing.
    /// </summary>
    public RetimeRun Begin(int streamIndex, TimeSpan offset)
    {
        lock (_gate)
        {
            var track = TrackOf(streamIndex);
            track.Run?.MarkSuperseded();
            track.Epoch++;
            track.Offset = offset;
            _timings[streamIndex] = new Timing(offset, track.Epoch);
            var run = new RetimeRun(this, streamIndex, track.Epoch, offset, [.. track.Entries]);
            track.Run = run;
            return run;
        }
    }

    /// <summary>
    /// Handles one chunk (up to <see cref="ChunkSize"/> cues) of <paramref name="run"/>. True while cues are left; false once
    /// the run is done (possibly by this chunk), superseded, or the retimer is closed (or the run is another retimer's).
    /// Never throws for a writer failure (logged; the run carries on).
    /// </summary>
    public bool Step(RetimeRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        List<string>? failures = null;
        bool more;
        lock (_gate)
        {
            if (_closed || run.Superseded || run.Done || !ReferenceEquals(run.Owner, this)) return false;
            var track = TrackOf(run.StreamIndex);
            int end = Math.Min(run.Next + ChunkSize, run.Entries.Length);
            for (int i = run.Next; i < end; i++)
            {
                var entry = run.Entries[i];
                // Every snapshot entry was placed before the run began, so this never skips; it only guards "never twice".
                if (entry.Epoch == run.Epoch) continue;
                if (RemoveOld && entry.Id is { } old)
                {
                    try
                    {
                        writer.Remove(run.StreamIndex, old);
                        track.Ids.Remove(old);
                        run.CountRemoved();
                    }
                    catch (Exception ex)
                    {
                        // It stays on the track (and in the ids); its epoch makes the router drop its events.
                        (failures ??= []).Add($"subtitle cue {old} not removed: {ex.GetType().Name}: {ex.Message}");
                    }
                }
                string? addFailure = null;
                if (Place(track, entry, ref addFailure) is not null) run.CountAdded();
                if (addFailure is not null) (failures ??= []).Add(addFailure);
            }
            run.Next = end;
            more = end < run.Entries.Length;
            if (!more)
            {
                run.MarkDone();
                if (ReferenceEquals(track.Run, run)) track.Run = null;
            }
        }
        if (failures is not null)
            foreach (var failure in failures) log?.Invoke(failure);
        return more;
    }

    /// <summary>
    /// Stops every run and every later <see cref="Add"/>: once this returns, the writer is never called again. It waits for
    /// a chunk in progress to end. A second call does nothing.
    /// </summary>
    public void Close()
    {
        lock (_gate) _closed = true;
    }

    /// <summary>The track's Δs (0 before any re-time). Any thread; never waits.</summary>
    public TimeSpan OffsetOf(int streamIndex) => _timings.TryGetValue(streamIndex, out var t) ? t.Offset : TimeSpan.Zero;

    /// <summary>The track's epoch (0 before any re-time). Any thread; never waits.</summary>
    public int EpochOf(int streamIndex) => _timings.TryGetValue(streamIndex, out var t) ? t.Epoch : 0;

    /// <summary>The ids on the track now, as this retimer placed them (a test hook).</summary>
    internal IReadOnlyCollection<string> IdsOn(int streamIndex)
    {
        lock (_gate) return _tracks.TryGetValue(streamIndex, out var track) ? [.. track.Ids] : [];
    }

    // Places the entry at the track's Δs and epoch: the writer's Add, then the entry's id and epoch. Under the lock. Null when
    // it isn't placed (dropped by the clamp, or the writer failed: then failure says why).
    private CuePlacement? Place(Track track, Entry entry, ref string? failure)
    {
        entry.Epoch = track.Epoch;
        entry.Id = null;
        var shifted = entry.Raw with { Start = entry.Raw.Start + track.Offset };
        if (SubtitleCue.ClampToOrigin(shifted) is not { } cue) return null;
        var placement = new CuePlacement(
            CueId.Format(entry.Raw, entry.Serial, track.Epoch), entry.Raw.StreamIndex, cue.Start, cue.Duration, entry.Raw);
        try
        {
            writer.Add(placement);
        }
        catch (Exception ex)
        {
            failure = $"subtitle cue {placement.Id} not added: {ex.GetType().Name}: {ex.Message}";
            return null;
        }
        entry.Id = placement.Id;
        track.Ids.Add(placement.Id);
        return placement;
    }

    private Track TrackOf(int streamIndex)
    {
        if (!_tracks.TryGetValue(streamIndex, out var track)) _tracks[streamIndex] = track = new Track();
        return track;
    }

    private sealed record Timing(TimeSpan Offset, int Epoch);

    private sealed class Track
    {
        public int Epoch;
        public TimeSpan Offset;
        public RetimeRun? Run;
        // Every raw cue recorded for the track, in arrival order (the source raises each cue once).
        public readonly List<Entry> Entries = [];
        // The ids on the Media Foundation track now.
        public readonly HashSet<string> Ids = new(StringComparer.Ordinal);
    }

    // A raw cue, its serial (kept across epochs) and where it is placed now: its id (null when not on the track) and the
    // epoch it was last placed in. Changed only under the retimer's lock.
    internal sealed class Entry(SubtitleCue raw, int serial)
    {
        public SubtitleCue Raw { get; } = raw;

        public int Serial { get; } = serial;

        public string? Id { get; set; }

        public int Epoch { get; set; }
    }
}
