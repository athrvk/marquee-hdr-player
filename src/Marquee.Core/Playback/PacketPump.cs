using System.Globalization;
using Marquee.Core.Demux;
using Marquee.Core.IO;

namespace Marquee.Core.Playback;

/// <summary>Reads the next packet; false at the end of the stream. Same contract as <see cref="MediaDemuxer.TryReadPacket"/>.</summary>
internal delegate bool PacketReader(out DemuxPacket packet);

/// <summary>One unit handed to Windows: a compressed packet, or one decoded PCM frame.</summary>
internal sealed record PumpSample(byte[] Data, TimeSpan Timestamp, TimeSpan? DecodeTimestamp, TimeSpan Duration, bool IsKeyframe)
{
    public static PumpSample From(DemuxPacket p) => new(p.Data, p.Timestamp, p.DecodeTimestamp, p.Duration, p.IsKeyframe);
}

/// <summary>
/// A selected stream: its queue capacity (in samples) and the conversion from a demuxed packet to the samples
/// Windows gets. The conversion runs on the pump thread; an <see cref="InvalidDataException"/> from it skips
/// that packet only.
/// </summary>
internal sealed record PumpStream(int Index, int Capacity, Func<DemuxPacket, IEnumerable<PumpSample>> Convert);

/// <summary>
/// Runs the packet reader on a dedicated thread and fills one bounded queue per selected stream; consumers take
/// samples with <see cref="ReadAsync"/>. Only the pump thread ever calls the reader (and the conversions).
/// <para>
/// Anti-deadlock rule: Windows asks for each stream separately, so if the file has a long run of one stream
/// (poor interleaving), blocking on that stream's full queue would starve the other, whose consumer then never
/// drains the full one. So when the target queue is full while another selected queue is empty (and not ended),
/// the pump overflows the full queue instead of blocking, up to <c>overflowLimitBytes</c> in all.
/// </para>
/// <para>
/// Per-stream end: a track that simply stops early (audio ending well before the video) would otherwise count as
/// starving forever, so the other lane overflows to the budget and the pump then blocks, hanging playback. A lane is
/// ended on its own only when both hold: it has had no packet while the demux position (the newest packet timestamp
/// of any lane) moved more than <see cref="LaneEndAfter"/> past its last one, and it is causing pressure (it is empty
/// while the pump can't place a sample in a full lane because the budget is spent: the stall state). Media
/// Foundation never asks for a stream again after a null sample, so this is deliberately conservative: a track merely
/// muxed late keeps receiving packets, and without pressure nothing is ended. An ended lane's <see cref="ReadAsync"/>
/// returns null once drained, it no longer counts as starving, and late packets for it are dropped (logged once).
/// </para>
/// <para>
/// Soft budget: at high bitrates the budget can run out before the demux is 10 s past an ended track, and the pump
/// would then wait forever. So in exactly that stall state, when the starving lane's consumer is waiting and the
/// lane is not yet 10 s stale, the pump goes past the budget (logged once per episode, which lasts until the overflow
/// is back within the budget) up to <c>overflowCeilingBytes</c> in all. It keeps doing so for as long as that holds,
/// including for a lagging track that keeps receiving packets but is never 10 s stale: such a track is never ended
/// by the soft budget itself. Reaching the ceiling in that state is terminal (only a seek could resolve it), so the
/// waiting lanes are then ended, however stale (logged distinctly): picture without sound beats a frozen picture.
/// Outside that state (no consumer waiting) the plain budget, backpressure and once-per-stall log apply unchanged.
/// </para>
/// <para>
/// End of stream, a reader failure (logged) or <see cref="Dispose"/> make every <see cref="ReadAsync"/> return
/// null once the queued samples are taken (Dispose drops them at once). <c>onExit</c> runs on the pump thread when
/// it stops, after the last reader call, so it is where the reader's native state is freed.
/// </para>
/// </summary>
internal sealed class PacketPump : IDisposable
{
    public const long DefaultOverflowLimitBytes = 64L * 1024 * 1024;

    /// <summary>
    /// The hard limit on overflow bytes when the soft budget is exceeded for a waiting consumer (see the class notes).
    /// </summary>
    public const long DefaultOverflowCeilingBytes = 256L * 1024 * 1024;

    /// <summary>How far the demux position must move past a lane's last packet before that lane may be ended.</summary>
    public static readonly TimeSpan LaneEndAfter = TimeSpan.FromSeconds(10);

    private readonly PacketReader _reader;
    private readonly Dictionary<int, Lane> _lanes;
    private readonly long _overflowLimit;
    private readonly long _overflowCeiling;
    private readonly Action<string>? _log;
    private readonly Action? _onExit;
    private readonly Action<EndReason, string?>? _onEnded;
    private readonly Thread _thread;
    private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _gate = new();

    private long _overflowBytes; // guarded by _gate
    private bool _ended;         // guarded by _gate: EOF or failure, no more samples will be added
    private bool _stopping;      // guarded by _gate: disposed
    // Guarded by _gate; for the per-stream end, and (with each lane's Reset) what a seek must reset.
    private TimeSpan? _firstTimestamp; // the first packet timestamp of any selected lane
    private TimeSpan? _demuxPosition;  // the newest packet timestamp of any selected lane
    private bool _softBudgetExceeded;  // in a soft-budget episode: overflow past the budget, logged once
    private int _started;
    private int _endReason = -1; // an EndReason, or -1; set once, before the streams end; stays null if Dispose cut the pump short
    private string? _endDetail;

    public PacketPump(
        PacketReader reader,
        IReadOnlyList<PumpStream> streams,
        long overflowLimitBytes = DefaultOverflowLimitBytes,
        long overflowCeilingBytes = DefaultOverflowCeilingBytes,
        Action<string>? log = null,
        Action? onExit = null,
        Action<EndReason, string?>? onEnded = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(streams);
        if (streams.Count == 0) throw new ArgumentException("at least one stream is needed", nameof(streams));
        _reader = reader;
        _lanes = streams.ToDictionary(s => s.Index, s => new Lane(s));
        ArgumentOutOfRangeException.ThrowIfLessThan(overflowCeilingBytes, overflowLimitBytes);
        _overflowLimit = overflowLimitBytes;
        _overflowCeiling = overflowCeilingBytes;
        _log = log;
        _onExit = onExit;
        _onEnded = onEnded;
        _thread = new Thread(Run) { IsBackground = true, Name = "Marquee packet pump" };
    }

    /// <summary>Completes when the pump thread has stopped and <c>onExit</c> has run.</summary>
    public Task Exited => _exited.Task;

    /// <summary>
    /// How the pump ended on its own: end of stream or the reader failing. Null while running, and for good if
    /// <see cref="Dispose"/> stopped it first. Set before the streams end, so a consumer that gets a null sample can read it.
    /// </summary>
    public EndReason? EndedWith => Volatile.Read(ref _endReason) is var r and >= 0 ? (EndReason)r : null;

    /// <summary>For <see cref="EndReason.SourceFailed"/>, why; else null.</summary>
    public string? EndDetail => Volatile.Read(ref _endDetail);

    /// <summary>
    /// Returns the queues and the per-stream end state to how they were at opening, for a seek: drops every queued
    /// sample, zeroes the overflow, ends the soft-budget episode, forgets the timestamps and opens every ended lane
    /// again. Waiting consumers stay waiting (for the samples after the seek). It does not touch a sample the pump
    /// thread is holding in <see cref="Push"/>, nor the end of the whole pump: the seek itself must deal with those.
    /// </summary>
    internal void ResetForSeek()
    {
        lock (_gate)
        {
            foreach (var lane in _lanes.Values) lane.Reset();
            _overflowBytes = 0;
            _softBudgetExceeded = false;
            _firstTimestamp = null;
            _demuxPosition = null;
            Monitor.PulseAll(_gate); // a pump waiting for room has it now
        }
    }

    public void Start()
    {
        lock (_gate) ObjectDisposedException.ThrowIf(_stopping, this);
        if (Interlocked.Exchange(ref _started, 1) != 0) throw new InvalidOperationException("already started");
        _thread.Start();
    }

    /// <summary>The next sample of a selected stream, or null when the stream has ended, failed or the pump is disposed.</summary>
    public async Task<PumpSample?> ReadAsync(int streamIndex)
    {
        if (!_lanes.TryGetValue(streamIndex, out var lane))
            throw new ArgumentOutOfRangeException(nameof(streamIndex), streamIndex, "not a selected stream");

        while (true)
        {
            Task signal;
            lock (_gate)
            {
                if (lane.TryDequeue(ref _overflowBytes, out var sample))
                {
                    if (_overflowBytes <= _overflowLimit) _softBudgetExceeded = false; // the episode is over
                    Monitor.PulseAll(_gate); // room in this queue, budget back, or this queue now empty
                    return sample;
                }
                if (_ended || _stopping || lane.Ended) return null;

                lane.Waiter ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                signal = lane.Waiter.Task;
                Monitor.PulseAll(_gate); // this queue is empty with a consumer waiting: the pump may overflow another
            }
            await signal.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Stops the pump: wakes it if it is waiting for room and ends every stream. A reader call in progress is not
    /// interrupted (dispose the byte source for that); the thread exits when it returns.
    /// </summary>
    public void Dispose()
    {
        List<TaskCompletionSource> waiters;
        lock (_gate)
        {
            if (_stopping) return;
            _stopping = true;
            foreach (var lane in _lanes.Values) lane.Clear();
            _overflowBytes = 0;
            waiters = TakeWaiters();
            Monitor.PulseAll(_gate);
        }
        foreach (var w in waiters) w.TrySetResult();
        if (Volatile.Read(ref _started) == 0) Exit();
    }

    private void Run()
    {
        EndReason? reason = null;
        string? detail = null;
        try
        {
            while (!IsStopping())
            {
                if (!_reader(out var packet))
                {
                    Log("end of stream");
                    reason = EndReason.EndOfMedia;
                    break;
                }
                if (!_lanes.TryGetValue(packet.StreamIndex, out var lane)) continue; // not selected
                if (!Arrived(lane, packet)) continue; // a late packet for an ended lane: dropped

                IEnumerable<PumpSample> samples;
                try
                {
                    samples = lane.Stream.Convert(packet).ToList();
                }
                catch (InvalidDataException ex)
                {
                    Log($"skipped a bad packet on stream {packet.StreamIndex} at {packet.Timestamp}: {ex.Message}");
                    continue;
                }

                foreach (var sample in samples)
                    if (!Push(lane, sample)) return;
            }
        }
        catch (Exception ex)
        {
            if (!IsStopping())
            {
                Log($"playback source failed: {ex.GetType().Name}: {ex.Message}");
                reason = EndReason.SourceFailed;
                detail = ex is SourceFailedException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}";
            }
        }
        finally
        {
            bool announce = false;
            lock (_gate)
            {
                // Disposed first is not an ending: nobody is listening. Otherwise record it before the streams end.
                if (reason is not null && !_stopping)
                {
                    Volatile.Write(ref _endDetail, detail);
                    Volatile.Write(ref _endReason, (int)reason.Value);
                    announce = true;
                }
            }

            EndAll();
            if (announce) RaiseEnded(reason!.Value, detail); // outside the gate, and before onExit so Exited implies it
            Exit();
        }
    }

    /// <summary>
    /// Records a packet of a selected lane as soon as it is read, before its conversion (which may yield no samples):
    /// the lane's last timestamp and the demux position. False when the lane has been ended: the packet is dropped,
    /// and the first such drop per lane is logged.
    /// </summary>
    private bool Arrived(Lane lane, DemuxPacket packet)
    {
        var t = packet.Timestamp;
        lock (_gate)
        {
            _firstTimestamp ??= t;
            if (_demuxPosition is not { } position || t > position) _demuxPosition = t;
            if (!lane.Ended)
            {
                if (lane.LastTimestamp is not { } last || t > last) lane.LastTimestamp = t;
                return true;
            }
            if (lane.LateDropLogged) return false;
            lane.LateDropLogged = true;
        }
        Log($"dropped a late packet for stream {lane.Stream.Index} at {t}: the stream was already ended " +
            "(further ones are dropped silently)");
        return false;
    }

    /// <summary>
    /// Adds a sample, waiting while its queue is full unless the anti-deadlock rule allows overflow. False once disposed.
    /// Waiting while another lane starves means the overflow budget is spent: the one way playback can hang here. In
    /// that state, in order (see the class notes):
    /// <list type="number">
    /// <item>a starving lane more than <see cref="LaneEndAfter"/> stale is ended;</item>
    /// <item>else, if a starving lane's consumer is waiting, the sample goes past the budget (the soft budget, logged
    /// once per episode) up to the ceiling; at the ceiling, those waiting lanes are ended;</item>
    /// <item>else the stall is logged, once per stall (one call of this method), and the pump waits.</item>
    /// </list>
    /// Every wake-up (a consumer taking a sample or starting to wait) re-checks. Waiters are released and logs written
    /// outside the gate.
    /// </summary>
    private bool Push(Lane lane, PumpSample sample)
    {
        bool stallReported = false;
        while (true)
        {
            TaskCompletionSource? waiter = null;
            string? stall = null;
            string? soft = null;
            List<(TaskCompletionSource? Waiter, string Message)>? endedLanes = null;
            lock (_gate)
            {
                while (true)
                {
                    if (_stopping) return false;
                    bool starving = OtherLaneStarving(lane);
                    if (lane.HasRoom || (starving && _overflowBytes + sample.Data.Length <= _overflowLimit))
                    {
                        lane.Enqueue(sample, ref _overflowBytes);
                        waiter = lane.Waiter;
                        lane.Waiter = null;
                        break;
                    }
                    if (starving && EndStaleStarvingLanes(lane) is { } stale)
                    {
                        endedLanes = stale; // then re-evaluate: the ended lanes no longer count as starving
                        break;
                    }
                    if (starving && HasWaitingStarvingLane(lane))
                    {
                        if (_overflowBytes + sample.Data.Length <= _overflowCeiling)
                        {
                            if (!_softBudgetExceeded)
                            {
                                _softBudgetExceeded = true;
                                soft = DescribeSoftBudget(lane, sample);
                            }
                            lane.Enqueue(sample, ref _overflowBytes); // no room, so into the overflow part
                            waiter = lane.Waiter;
                            lane.Waiter = null;
                            break;
                        }
                        endedLanes = EndWaitingStarvingLanesAtCeiling(lane); // terminal: only a seek could resolve it
                        break;
                    }
                    if (starving && !stallReported)
                    {
                        stallReported = true;
                        stall = DescribeStall(lane, sample);
                        break;
                    }
                    Monitor.Wait(_gate);
                }
            }

            if (endedLanes is not null)
            {
                foreach (var (w, message) in endedLanes)
                {
                    w?.TrySetResult();
                    Log(message);
                }
                continue;
            }
            if (stall is not null)
            {
                Log(stall);
                continue;
            }
            waiter?.TrySetResult();
            if (soft is not null) Log(soft);
            return true;
        }
    }

    /// <summary>Whether another lane is starving with its consumer waiting on it. Called under the gate.</summary>
    private bool HasWaitingStarvingLane(Lane full)
    {
        foreach (var other in _lanes.Values)
            if (other != full && !other.Ended && other.Count == 0 && other.Waiter is not null) return true;
        return false;
    }

    /// <summary>
    /// The ceiling is reached while a consumer waits on an empty lane that is not stale enough to end by time. Nothing
    /// but a seek can resolve that (the pump can't read on, the consumer can't get its sample), so those lanes are
    /// ended: a picture without sound beats a frozen one. Called under the gate.
    /// </summary>
    private List<(TaskCompletionSource? Waiter, string Message)> EndWaitingStarvingLanesAtCeiling(Lane full)
    {
        var position = _demuxPosition ?? TimeSpan.Zero;
        var ended = new List<(TaskCompletionSource?, string)>();
        foreach (var other in _lanes.Values)
        {
            if (other == full || other.Ended || other.Count != 0 || other.Waiter is null) continue;
            var last = other.LastTimestamp ?? _firstTimestamp ?? position;
            var lastText = other.LastTimestamp is { } t ? t.ToString() : "none";
            var message = string.Create(CultureInfo.InvariantCulture,
                $"stream {other.Stream.Index} ended at the overflow ceiling: its consumer is waiting, but stream " +
                $"{full.Stream.Index} is full with {_overflowBytes:N0} of {_overflowCeiling:N0} bytes of overflow " +
                $"({(position - last).TotalSeconds:0.###} s since its last packet at {lastText}, demux at {position}); " +
                $"playing on without it");
            ended.Add(EndLane(other, message));
        }
        return ended;
    }

    /// <summary>Marks a lane ended and takes its waiter (to release outside the gate). Called under the gate.</summary>
    private static (TaskCompletionSource? Waiter, string Message) EndLane(Lane lane, string message)
    {
        lane.Ended = true;
        var w = lane.Waiter;
        lane.Waiter = null;
        return (w, message);
    }

    /// <summary>The soft-budget log line. Called under the gate.</summary>
    private string DescribeSoftBudget(Lane full, PumpSample sample)
    {
        var waiting = string.Join(", ", _lanes.Values
            .Where(l => l != full && !l.Ended && l.Count == 0 && l.Waiter is not null)
            .Select(l => l.Stream.Index));
        return string.Create(CultureInfo.InvariantCulture,
            $"read-ahead going past the soft overflow budget ({_overflowBytes:N0} of {_overflowLimit:N0} bytes, next " +
            $"sample {sample.Data.Length:N0} bytes; ceiling {_overflowCeiling:N0}): stream {full.Stream.Index} is full and " +
            $"the consumer of stream {waiting} is waiting on it, not yet {LaneEndAfter.TotalSeconds:0} s behind the demux");
    }

    /// <summary>
    /// Called under the gate when the pump can't place a sample in the full lane <paramref name="full"/> although
    /// another lane starves, i.e. the overflow budget is spent: the pressure condition. Ends every other open lane
    /// that is empty and has had no packet while the demux position moved more than <see cref="LaneEndAfter"/> past
    /// its last one (a lane that never had a packet counts from the first packet of any lane). Returns the ended
    /// lanes' waiters (to release) and log lines, or null if none was ended.
    /// </summary>
    private List<(TaskCompletionSource? Waiter, string Message)>? EndStaleStarvingLanes(Lane full)
    {
        if (_demuxPosition is not { } position) return null;
        List<(TaskCompletionSource?, string)>? ended = null;
        foreach (var other in _lanes.Values)
        {
            if (other == full || other.Ended || other.Count != 0) continue;
            var last = other.LastTimestamp ?? _firstTimestamp ?? position;
            if (position - last <= LaneEndAfter) continue;

            var lastText = other.LastTimestamp is { } t ? t.ToString() : "none";
            var message = string.Create(CultureInfo.InvariantCulture,
                $"stream {other.Stream.Index} ended: no packet while the demux position moved " +
                $"{(position - last).TotalSeconds:0.###} s past its last one (last packet at {lastText}, demux at {position}), " +
                $"and stream {full.Stream.Index} is full with the overflow budget spent");
            (ended ??= []).Add(EndLane(other, message));
        }
        return ended;
    }

    /// <summary>Lane states for the stall log. Called under the gate.</summary>
    private string DescribeStall(Lane lane, PumpSample sample)
    {
        var lanes = string.Join(", ", _lanes.Values.Select(l =>
            $"stream {l.Stream.Index}: {l.Count}/{l.Stream.Capacity}{(l.Waiter is null ? "" : " (consumer waiting)")}"));
        return string.Create(CultureInfo.InvariantCulture,
            $"read-ahead stalled: stream {lane.Stream.Index} is full and another stream is empty, but the overflow " +
            $"budget is spent ({_overflowBytes:N0} of {_overflowLimit:N0} bytes, next sample {sample.Data.Length:N0} bytes); " +
            $"queues: {lanes}");
    }

    /// <summary>Whether another lane is empty and still open (an ended lane waits for nothing). Called under the gate.</summary>
    private bool OtherLaneStarving(Lane lane)
    {
        foreach (var other in _lanes.Values)
            if (other != lane && !other.Ended && other.Count == 0) return true;
        return false;
    }

    private void EndAll()
    {
        List<TaskCompletionSource> waiters;
        lock (_gate)
        {
            _ended = true;
            waiters = TakeWaiters();
            Monitor.PulseAll(_gate);
        }
        foreach (var w in waiters) w.TrySetResult();
    }

    private List<TaskCompletionSource> TakeWaiters()
    {
        var waiters = new List<TaskCompletionSource>();
        foreach (var lane in _lanes.Values)
        {
            if (lane.Waiter is { } w) waiters.Add(w);
            lane.Waiter = null;
        }
        return waiters;
    }

    private bool IsStopping()
    {
        lock (_gate) return _stopping;
    }

    private void Exit()
    {
        if (_exited.Task.IsCompleted) return;
        try
        {
            _onExit?.Invoke();
        }
        catch (Exception ex)
        {
            Log($"cleanup failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            _exited.TrySetResult();
        }
    }

    private void RaiseEnded(EndReason reason, string? detail)
    {
        try
        {
            _onEnded?.Invoke(reason, detail);
        }
        catch
        {
            // A throwing subscriber must not take the pump thread down.
        }
    }

    private void Log(string message)
    {
        try
        {
            _log?.Invoke(message);
        }
        catch
        {
            // A throwing subscriber must not take the pump thread (and the process) down.
        }
    }

    /// <summary>
    /// One stream's queue, split into the regular part (up to the capacity) and the overflow part beyond it, so the
    /// overflow bytes are tracked exactly in O(1), plus its per-stream end state. All members are guarded by the
    /// pump's gate. <see cref="Reset"/> returns it to its opening state, as a seek needs (emptied and open again).
    /// </summary>
    private sealed class Lane(PumpStream stream)
    {
        private readonly Queue<PumpSample> _regular = new();
        private readonly Queue<PumpSample> _overflow = new();

        public PumpStream Stream { get; } = stream;
        public TaskCompletionSource? Waiter { get; set; }

        /// <summary>The newest packet timestamp seen for this lane, or null before its first packet.</summary>
        public TimeSpan? LastTimestamp { get; set; }

        /// <summary>Ended on its own (see the class notes): nothing more is added, and reads return null once drained.</summary>
        public bool Ended { get; set; }

        /// <summary>Whether a late packet for this ended lane has been logged.</summary>
        public bool LateDropLogged { get; set; }

        public int Count => _regular.Count + _overflow.Count;
        public bool HasRoom => Count < Stream.Capacity;

        public void Enqueue(PumpSample sample, ref long overflowBytes)
        {
            if (_overflow.Count == 0 && _regular.Count < Stream.Capacity)
            {
                _regular.Enqueue(sample);
            }
            else
            {
                _overflow.Enqueue(sample);
                overflowBytes += sample.Data.Length;
            }
        }

        public bool TryDequeue(ref long overflowBytes, out PumpSample? sample)
        {
            if (!_regular.TryDequeue(out sample)) return false;
            if (_overflow.TryDequeue(out var promoted))
            {
                _regular.Enqueue(promoted);
                overflowBytes -= promoted.Data.Length;
            }
            return true;
        }

        public void Clear()
        {
            _regular.Clear();
            _overflow.Clear();
        }

        /// <summary>Empties the queues (the caller zeroes the shared overflow bytes) and opens the lane again.</summary>
        public void Reset()
        {
            Clear();
            LastTimestamp = null;
            Ended = false;
            LateDropLogged = false;
        }
    }
}
