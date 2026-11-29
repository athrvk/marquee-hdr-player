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
/// End of stream, a reader failure (logged) or <see cref="Dispose"/> make every <see cref="ReadAsync"/> return
/// null once the queued samples are taken (Dispose drops them at once). <c>onExit</c> runs on the pump thread when
/// it stops, after the last reader call, so it is where the reader's native state is freed.
/// </para>
/// </summary>
internal sealed class PacketPump : IDisposable
{
    public const long DefaultOverflowLimitBytes = 64L * 1024 * 1024;

    private readonly PacketReader _reader;
    private readonly Dictionary<int, Lane> _lanes;
    private readonly long _overflowLimit;
    private readonly Action<string>? _log;
    private readonly Action? _onExit;
    private readonly Action<EndReason, string?>? _onEnded;
    private readonly Thread _thread;
    private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _gate = new();

    private long _overflowBytes; // guarded by _gate
    private bool _ended;         // guarded by _gate: EOF or failure, no more samples will be added
    private bool _stopping;      // guarded by _gate: disposed
    private int _started;
    private int _endReason = -1; // an EndReason, or -1; set once, before the streams end; stays null if Dispose cut the pump short
    private string? _endDetail;

    public PacketPump(
        PacketReader reader,
        IReadOnlyList<PumpStream> streams,
        long overflowLimitBytes = DefaultOverflowLimitBytes,
        Action<string>? log = null,
        Action? onExit = null,
        Action<EndReason, string?>? onEnded = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(streams);
        if (streams.Count == 0) throw new ArgumentException("at least one stream is needed", nameof(streams));
        _reader = reader;
        _lanes = streams.ToDictionary(s => s.Index, s => new Lane(s));
        _overflowLimit = overflowLimitBytes;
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
                    Monitor.PulseAll(_gate); // room in this queue, budget back, or this queue now empty
                    return sample;
                }
                if (_ended || _stopping) return null;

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
    /// Adds a sample, waiting while its queue is full unless the anti-deadlock rule allows overflow. False once disposed.
    /// Waiting while another lane starves means the overflow budget is spent: the one way playback can hang here, so
    /// it is logged, once per stall (one call of this method), outside the gate.
    /// </summary>
    private bool Push(Lane lane, PumpSample sample)
    {
        bool stallReported = false;
        while (true)
        {
            TaskCompletionSource? waiter = null;
            string? stall = null;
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
                    if (starving && !stallReported)
                    {
                        stallReported = true;
                        stall = DescribeStall(lane, sample);
                        break;
                    }
                    Monitor.Wait(_gate);
                }
            }

            if (stall is null)
            {
                waiter?.TrySetResult();
                return true;
            }
            Log(stall);
        }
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

    private bool OtherLaneStarving(Lane lane)
    {
        foreach (var other in _lanes.Values)
            if (other != lane && other.Count == 0) return true;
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
    /// overflow bytes are tracked exactly in O(1). All members are guarded by the pump's gate.
    /// </summary>
    private sealed class Lane(PumpStream stream)
    {
        private readonly Queue<PumpSample> _regular = new();
        private readonly Queue<PumpSample> _overflow = new();

        public PumpStream Stream { get; } = stream;
        public TaskCompletionSource? Waiter { get; set; }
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
    }
}
