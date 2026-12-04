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

    /// <summary>
    /// The pump generation it was queued in (set by the pump). A consumer compares it with
    /// <see cref="PacketPump.Generation"/> right before serving: a sample from before a seek must never be served.
    /// </summary>
    public int Generation { get; init; }

    /// <summary>
    /// The stream it was queued for (set by the pump): the lane's stream at the time, which an audio-lane swap changes
    /// (see <see cref="PacketPump.ReplaceAudioLaneOnNextSeek"/>).
    /// </summary>
    public int StreamIndex { get; init; }

    /// <summary>
    /// The sample's own time, before the audio offset moved it (M9, see <see cref="PacketPump.Shift"/>); null when it was
    /// not shifted (video, and audio while the offset in effect is 0). <see cref="Timestamp"/> minus this is the offset.
    /// </summary>
    public TimeSpan? StreamTimestamp { get; init; }
}

/// <summary>A read for a consumer of one generation: a sample, null at the end, or stale (a seek moved on).</summary>
internal readonly record struct PumpRead(PumpSample? Sample, bool Stale);

/// <summary>
/// A seek's actual start (see <see cref="PacketPump.SeekAsync"/>) and its read position: the latest timestamp of a packet
/// handed to a sink (a subtitle track) in the generation the seek left, or null when the sinks got none there. Both are in
/// the streams' timestamps. See the pump's class notes.
/// </summary>
internal readonly record struct PumpStart(TimeSpan Start, TimeSpan? ReadTo);

/// <summary>See <see cref="PacketPump.Snapshot"/>.</summary>
internal sealed record PumpSnapshot(TimeSpan? VideoAhead, TimeSpan? AudioAhead, long OverflowBytes);

/// <summary>
/// A selected stream: its queue capacity (in samples) and the conversion from a demuxed packet to the samples
/// Windows gets. The conversion runs on the pump thread; an <see cref="InvalidDataException"/> from it skips
/// that packet only.
/// </summary>
internal sealed record PumpStream(int Index, int Capacity, Func<DemuxPacket, IEnumerable<PumpSample>> Convert)
{
    /// <summary>The video stream: its first keyframe after a seek is the actual start (see <see cref="SeekGate"/>).</summary>
    public bool IsVideo { get; init; }

    /// <summary>
    /// Cuts a sample that straddles a seek's start so it begins there (PCM can be; null for compressed audio, which is
    /// then kept whole). Returns null to drop it. Runs on the pump thread.
    /// </summary>
    public Func<PumpSample, TimeSpan, PumpSample?>? TrimStart { get; init; }

    /// <summary>
    /// Makes this a sink lane (a subtitle track, text or picture): each packet of the stream goes straight to it, on the pump
    /// thread, instead of to a queue (<see cref="Capacity"/> and <see cref="Convert"/> are then unused), with the generation
    /// the pump checked it in (the one it was read in, still current when it was handed on). Build one with
    /// <see cref="ForSink"/>. See the pump's class notes.
    /// </summary>
    public Action<DemuxPacket, int>? Sink { get; init; }

    /// <summary>A sink lane for stream <paramref name="index"/> (see <see cref="Sink"/>): no queue, no conversion.</summary>
    public static PumpStream ForSink(int index, Action<DemuxPacket, int> sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        return new PumpStream(index, 0, static _ => []) { Sink = sink };
    }

    /// <summary>
    /// The samples the stream's decoder still holds at the end of the media (PCM: the frames a decoder with a delay keeps
    /// back), or null for a stream with nothing to drain. Called on the pump thread when the reader reaches the end, once
    /// per run to the end and before the lane ends; never for an ended lane. The seek callback must reset the decoder, so
    /// that the next end drains again. An <see cref="InvalidDataException"/> from it drains nothing (logged).
    /// </summary>
    public Func<IEnumerable<PumpSample>>? Drain { get; init; }
}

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
/// Timestamp jumps: one corrupt packet far in the future (hours ahead, in a damaged file) would otherwise move the demux
/// position there for good, so every other lane would look hours stale and be ended at the first pressure. So a packet more
/// than <see cref="TimestampJumpCap"/> past both its lane's last timestamp and the demux position (for a lane's first packet
/// since a seek, past the demux position) is delivered as usual but moves neither (logged once per lane per generation).
/// Only the very first packet of a generation, with nothing to measure from, is never a jump.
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
/// <para>
/// Seeking (when a <c>seek</c> callback is given): <see cref="SeekAsync"/> starts a new generation at once (queues
/// emptied, lanes and the end reopened), records the pending seek and calls <c>interrupt</c>, all under the pump's
/// lock; a read blocked behind a stall then throws <see cref="ReadInterruptedException"/>, which the pump catches.
/// The pump thread takes the pending seek and calls <c>clearInterrupt</c> under that same lock (lock order: the pump's,
/// then the source's), runs the callback (demuxer seek, decoder flush) and keeps the seek pending until a callback
/// succeeds. A held sample, a packet's remaining samples and a packet whose timestamps were recorded are all checked
/// against the generation before they are queued, so nothing from before a seek is ever queued after it, and every
/// queued sample carries its generation. <see cref="SeekGate"/> decides the actual start and keeps audio in sync. An
/// interrupted read with no seek pending (a phantom) is recovered by re-seeking to the resume point, without a new
/// generation. At the end of the media a seekable pump parks instead of exiting, so a later seek can play on:
/// <c>onEnded</c>(EndOfMedia) is raised once per run to the end. A reader failure stays terminal: the pump exits.
/// </para>
/// <para>
/// Replacing a seek: a newer <see cref="SeekAsync"/> before a seek's start is known replaces it (stalled in its callback,
/// interrupted and waiting to be retried, or stalled in a read after its demuxer seek): only the pending-seek slot
/// changes, in a new generation, with the same interrupt under the same lock, and the pump lands once, on the newest
/// target, whose start completes every waiting task. <see cref="TryRetarget"/> (M4, for scrubbing) does the same without
/// a task of its own, so the seek's own task gets the new target's start; it is refused (changing nothing) once the start
/// is known, and for a phantom re-seek, a resume seek or a seek with an audio-lane swap bound to it.
/// </para>
/// <para>
/// A failed seek (M4): when the callback of a requested seek throws anything but <see cref="ReadInterruptedException"/>,
/// the pump logs <c>seek to &lt;target&gt; failed (&lt;message&gt;); staying at &lt;resume&gt;</c> and replaces the
/// pending seek with a resume seek to the old position (the newest sample the video lane, or for an audio-only file the
/// audio lane, served before the seek was asked for; see <see cref="StayAtOldPosition"/>), in the same generation; the
/// seek's task completes with the resume seek's actual start. That is recovered once: a failing resume seek, like a
/// failing phantom re-seek, ends the pump (SourceFailed), so a byte source that has given up still ends playback.
/// </para>
/// <para>
/// Switching audio (M3): the pump has at most one audio lane, and <see cref="ReplaceAudioLaneOnNextSeek"/> stages another
/// track's <see cref="PumpStream"/> for it. The next <see cref="SeekAsync"/> binds the staged stream to its generation,
/// under the pump's lock; the pump thread applies it when it takes that seek (with the pending seek and the interrupt
/// clear, under the same lock), before the seek callback runs: the lane's stream is replaced and the lane reset, packets
/// are routed by the new index, the <see cref="SeekGate"/> follows, and <c>laneReplaced</c> runs (the demuxer's active
/// streams), then the seek callback (the demuxer seek and the new track's decoder flush). So every sample of that
/// generation and later is the new track's, and none of the old track's is queued after it. The lane keeps the key it was
/// created with: <see cref="ReadAsync(int, int?)"/> and <see cref="QueuedCount"/> take the key, not the stream it plays.
/// </para>
/// <para>
/// Sink lanes (subtitles: text since M3, picture since M8): a stream given with <see cref="PumpStream.Sink"/> is not a lane at
/// all. Its packets go to the sink on the pump thread as they are read, so it never queues, is never waited on or read, never
/// ends, and plays no part in overflow, starvation, the per-stream end, EOF parking, idleness, the demux position or the
/// <see cref="SeekGate"/>: a sparse subtitle track can't hold up playback, and the lanes behave exactly as they would without
/// it. Only a packet read in the current generation is handed on (one read before a seek is dropped), and with that
/// generation, the one checked: a seek requested while the sink runs bumps the pump's, never the packet's. After a seek the
/// sink is fed from wherever the demuxer landed (the seek callback flushes its decoder); after a phantom recovery it sees
/// packets again, so its consumer de-duplicates. An exception from a sink skips that packet only (logged): a sink never
/// fails or ends playback. Sinks are fixed for the pump's life: an audio-lane swap never touches them.
/// </para>
/// <para>
/// The read position (M8, <see cref="SeekToAsync"/>): the pump keeps the latest timestamp of a packet handed to a sink in the
/// current generation (one dropped as read before a seek never counts). A requested seek takes it, under the pump's lock in
/// the same step as its generation bump, and hands it out with its start. A seek that replaces one whose start is still
/// unknown (a newer seek, a retarget) keeps the later of the two: everything read before it lands counts. With no sink
/// packet in the generation it left, it is null. The app uses it to tell a landing past what was read (a picture
/// subtitle's clear may lie in the unread gap).
/// </para>
/// <para>
/// The audio offset (M9, docs/design/m9-sync-chapters.md A3): audio sample times are shifted by an offset bound to a
/// generation, so no generation serves audio with two offsets. The pump keeps the offset <i>wanted</i>
/// (<see cref="SetAudioOffset"/>, any thread, under the pump's lock) and the one <i>in effect</i> for the current generation.
/// A requested seek's generation bump (<see cref="SeekAsync"/>, <see cref="TryRetarget"/>, and so both Startings of an audio
/// switch) copies wanted into in effect in the same lock section; nothing else does. A phantom recovery and a failed seek's
/// resume keep their generation, so they keep its offset. The constructor's offset is both wanted and in effect from the
/// start, with no seek. The pump thread snapshots the offset in the lock section that reads the generation at the top of its
/// loop, and shifts with that snapshot: a non-video lane's converted samples right after <see cref="PumpStream.Convert"/>
/// and its drained samples right after <see cref="PumpStream.Drain"/>, both before the <see cref="SeekGate"/>, which then
/// cuts and trims on shifted times (<see cref="Shift"/>: presentation and decode times move; the unshifted time stays in
/// <see cref="PumpSample.StreamTimestamp"/>). Video and sinks are never shifted, and an offset of 0 shifts nothing. Packet
/// times (a lane's last timestamp, the demux position, the phantom marks, the read position) are never shifted. Without a
/// video lane there is nothing to sync against: the offset stays 0 (one log line, <c>audio offset ignored: no video lane</c>).
/// The constructor's <c>openAudioCut</c> (the start position) is the audio floor: in a generation whose offset isn't 0 the
/// gate never hands on audio below it (see <see cref="SeekGate"/>: the open generation is cut there, and after a seek a
/// straddling compressed sample below it is dropped). Each seek tells the gate whether its generation is shifted.
/// <see cref="Snapshot"/> reports the audio lane's read-ahead in packet time (the served time minus the offset in effect).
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

    /// <summary>
    /// How far past both its lane's last timestamp and the demux position a packet may jump and still count: one further
    /// ahead is a bogus timestamp (see the class notes), delivered but not recorded.
    /// </summary>
    public static readonly TimeSpan TimestampJumpCap = TimeSpan.FromMinutes(10);

    private readonly PacketReader _reader;
    private readonly Dictionary<int, Lane> _lanes; // by the index each lane was created with; never changes
    private readonly Lane _anchorLane; // the video lane, else the first (the audio lane); the SeekGate's anchor at creation
    private readonly Dictionary<int, Lane> _routes; // pump thread only: by the stream each lane plays now
    private readonly Dictionary<int, PumpStream> _sinks; // by stream; never changes (see the class notes)
    private readonly Action<PumpStream>? _laneReplaced;
    private readonly long _overflowLimit;
    private readonly long _overflowCeiling;
    private readonly Action<string>? _log;
    private readonly Action? _onExit;
    private readonly Action<EndReason, string?>? _onEnded;
    private readonly Action<TimeSpan>? _seek;
    private readonly Action? _interrupt;
    private readonly Action? _clearInterrupt;
    private readonly SeekGate _seekGate; // pump thread only
    private readonly Thread _thread;
    private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _gate = new();

    private long _overflowBytes; // guarded by _gate
    private bool _ended;         // guarded by _gate: EOF or failure, no more samples will be added (until a seek)
    private bool _stopping;      // guarded by _gate: disposed
    private bool _terminated;    // guarded by _gate: the pump thread has stopped for good
    private bool _parked;        // guarded by _gate: at the end of the media, waiting for a seek
    // Guarded by _gate; for the per-stream end, and (with each lane's Reset) what a seek resets.
    private TimeSpan? _firstTimestamp; // the first packet timestamp of any selected lane
    private TimeSpan? _demuxPosition;  // the newest packet timestamp of any selected lane (bogus jumps aside)
    private bool _softBudgetExceeded;  // in a soft-budget episode: overflow past the budget, logged once
    private int _generation;           // written under _gate; bumped by each SeekAsync
    private PendingSeek? _pending;     // guarded by _gate: kept until a demuxer seek for it succeeds
    private TimeSpan _latestTarget;    // guarded by _gate: the newest SeekAsync target
    private readonly List<TaskCompletionSource<PumpStart>> _startWaiters = []; // guarded by _gate
    private AwaitedSeek? _awaited;     // guarded by _gate: the seek the start waiters await; null once they are taken
    private PumpStream? _laneForNextSeek; // guarded by _gate: staged by ReplaceAudioLaneOnNextSeek, for the next SeekAsync
    private PumpStream? _laneToApply;     // guarded by _gate: bound to a SeekAsync's generation; the pump thread applies it
    private TimeSpan? _sinkReadTo;        // guarded by _gate: the latest timestamp handed to a sink in this generation
    private TimeSpan? _seekReadTo;        // guarded by _gate: the newest requested seek's read position (see the class notes)
    private int _started;
    private int _endReason = -1; // an EndReason, or -1; set before the streams end; -1 if Dispose cut the pump short or a seek reopened it
    private string? _endDetail;
    private long _wakes;       // guarded by _gate: every pulse of the gate (see IsIdle)
    private long _waitingFrom; // guarded by _gate: _wakes when the pump thread began its current wait
    private bool _inWait;      // guarded by _gate: the pump thread is inside Monitor.Wait
    private readonly bool _hasVideo;     // the audio offset needs a video lane to sync against
    private TimeSpan _audioOffsetWanted;   // guarded by _gate: set by SetAudioOffset, bound by the next BeginSeek
    private TimeSpan _audioOffsetInEffect; // guarded by _gate: the current generation's, written only with its bump
    private bool _offsetIgnoredLogged;     // guarded by _gate: "audio offset ignored" is logged once per pump

    /// <summary>
    /// A seek for the pump thread to run. A phantom recovery keeps the generation (see the class notes); so does a resume
    /// seek, which replaces a requested seek whose callback failed (see <see cref="StayAtOldPosition"/>).
    /// <see cref="Served"/> is the old position for a requested seek: the newest sample the anchor lane served before it
    /// was asked for (null if none; always null for a phantom).
    /// </summary>
    private sealed record PendingSeek(TimeSpan Target, bool Phantom, bool Resume = false, TimeSpan? Served = null);

    /// <summary>
    /// The seek whose start the start waiters await, from <see cref="SeekAsync"/> until its start is known (or the pump
    /// stops). It outlives the <see cref="PendingSeek"/>, which is cleared once the demuxer seek succeeded, while the start
    /// is still unknown (a read after the seek can stall too). <see cref="Served"/> is that seek's old position (as on
    /// <see cref="PendingSeek"/>); <see cref="Resume"/> is set once a resume seek replaced it (see
    /// <see cref="StayAtOldPosition"/>); <see cref="SwapBound"/> when an audio-lane swap is bound to it. The last two
    /// refuse a <see cref="TryRetarget"/>.
    /// </summary>
    private sealed record AwaitedSeek(TimeSpan? Served, bool Resume, bool SwapBound);

    private enum PushResult { Added, Stale, Stopped }

    /// <param name="seek">
    /// Runs on the pump thread for each seek: the demuxer seek (backward to a keyframe), then decoder flushes. A
    /// <see cref="ReadInterruptedException"/> from it is retried. Any other exception from a requested seek is logged and
    /// playback stays at the old position (a resume seek, once); from that resume seek or a phantom re-seek, it fails the
    /// pump (see the class notes). Without it the pump can't seek and exits at the end of the stream.
    /// </param>
    /// <param name="interrupt">Wakes a blocked reader call (the byte source's <c>InterruptRead</c>); called under the pump's lock.</param>
    /// <param name="clearInterrupt">Drops a kept interrupt (the source's <c>ClearInterrupt</c>); called on the pump thread under the pump's lock.</param>
    /// <param name="laneReplaced">
    /// Runs on the pump thread when an audio-lane swap is applied, before that seek's callback (see the class notes): where
    /// the demuxer's active streams follow. An exception from it fails the pump.
    /// </param>
    /// <param name="audioOffset">
    /// The audio offset (M9) wanted and in effect from the start, with no seek (see the class notes). Ignored without a video
    /// lane (logged once when not 0).
    /// </param>
    /// <param name="openAudioCut">
    /// The audio floor (in the streams' timestamps; the source's start position): shifted audio is never queued below it.
    /// The open generation's audio is cut there, and after a seek a straddling compressed sample below it is dropped. Applied
    /// only in a generation whose offset isn't 0, so never without a video lane (see <see cref="SeekGate"/>).
    /// </param>
    public PacketPump(
        PacketReader reader,
        IReadOnlyList<PumpStream> streams,
        long overflowLimitBytes = DefaultOverflowLimitBytes,
        long overflowCeilingBytes = DefaultOverflowCeilingBytes,
        Action<string>? log = null,
        Action? onExit = null,
        Action<EndReason, string?>? onEnded = null,
        Action<TimeSpan>? seek = null,
        Action? interrupt = null,
        Action? clearInterrupt = null,
        Action<PumpStream>? laneReplaced = null,
        TimeSpan audioOffset = default,
        TimeSpan? openAudioCut = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(streams);
        var lanes = streams.Where(s => s.Sink is null).ToList();
        if (lanes.Count == 0) throw new ArgumentException("at least one stream that is not a sink is needed", nameof(streams));
        if (streams.Select(s => s.Index).Distinct().Count() != streams.Count)
            throw new ArgumentException("each stream can be given once", nameof(streams));
        _reader = reader;
        _lanes = lanes.ToDictionary(s => s.Index, s => new Lane(s));
        _anchorLane = _lanes[(lanes.FirstOrDefault(s => s.IsVideo) ?? lanes[0]).Index]; // an audio swap keeps the Lane
        _routes = new Dictionary<int, Lane>(_lanes);
        _sinks = streams.Where(s => s.Sink is not null).ToDictionary(s => s.Index);
        ArgumentOutOfRangeException.ThrowIfLessThan(overflowCeilingBytes, overflowLimitBytes);
        _overflowLimit = overflowLimitBytes;
        _overflowCeiling = overflowCeilingBytes;
        _log = log;
        _onExit = onExit;
        _onEnded = onEnded;
        _seek = seek;
        _interrupt = interrupt;
        _clearInterrupt = clearInterrupt;
        _laneReplaced = laneReplaced;
        _hasVideo = lanes.Any(s => s.IsVideo);
        if (_hasVideo)
        {
            _audioOffsetWanted = _audioOffsetInEffect = audioOffset;
        }
        else if (audioOffset != TimeSpan.Zero)
        {
            _offsetIgnoredLogged = true;
            Log(OffsetIgnored);
        }
        // Sinks are not gated. The open cut only for an offset that is in effect.
        _seekGate = new SeekGate(lanes, Log, openAudioCut, shifted: _audioOffsetInEffect != TimeSpan.Zero);
        _thread = new Thread(Run) { IsBackground = true, Name = "Marquee packet pump" };
    }

    /// <summary>Completes when the pump thread has stopped and <c>onExit</c> has run.</summary>
    public Task Exited => _exited.Task;

    /// <summary>
    /// How the pump ended on its own: end of stream or the reader failing. Null while running, after a seek reopened
    /// it, and for good if <see cref="Dispose"/> stopped it first. Set before the streams end, so a consumer that gets a
    /// null sample can read it.
    /// </summary>
    public EndReason? EndedWith => Volatile.Read(ref _endReason) is var r and >= 0 ? (EndReason)r : null;

    /// <summary>For <see cref="EndReason.SourceFailed"/>, why; else null.</summary>
    public string? EndDetail => Volatile.Read(ref _endDetail);

    /// <summary>The current generation: bumped by every <see cref="SeekAsync"/>. See <see cref="PumpSample.Generation"/>.</summary>
    public int Generation => Volatile.Read(ref _generation);

    /// <summary>The log line for an audio offset on an item with nothing to sync against (M9).</summary>
    internal const string OffsetIgnored = "audio offset ignored: no video lane";

    /// <summary>
    /// Sets the audio offset wanted (see the class notes): the next requested seek's generation binds it. It changes nothing
    /// served before then. Callable from any thread. Ignored without a video lane (logged once per pump).
    /// </summary>
    public void SetAudioOffset(TimeSpan wanted)
    {
        bool log = false;
        lock (_gate)
        {
            if (_hasVideo) _audioOffsetWanted = wanted;
            else if (wanted != TimeSpan.Zero && !_offsetIgnoredLogged) log = _offsetIgnoredLogged = true;
        }
        if (log) Log(OffsetIgnored);
    }

    /// <summary>The audio offset wanted: the last <see cref="SetAudioOffset"/>, else the constructor's (0 without video).</summary>
    public TimeSpan AudioOffsetWanted
    {
        get { lock (_gate) return _audioOffsetWanted; }
    }

    /// <summary>The audio offset of the current generation: what its audio samples are shifted by (see the class notes).</summary>
    public TimeSpan AudioOffsetInEffect
    {
        get { lock (_gate) return _audioOffsetInEffect; }
    }

    /// <summary>
    /// <paramref name="s"/> moved by <paramref name="offset"/>: its presentation and decode times, with the time it had kept in
    /// <see cref="PumpSample.StreamTimestamp"/>. Its bytes, duration, generation and stream are unchanged.
    /// </summary>
    internal static PumpSample Shift(PumpSample s, TimeSpan offset) => s with
    {
        Timestamp = s.Timestamp + offset,
        DecodeTimestamp = s.DecodeTimestamp + offset,
        StreamTimestamp = s.Timestamp,
    };

    /// <summary>
    /// Test hook: the pump thread is waiting (for room in a queue, or parked at the end) and nothing has woken it since
    /// it began. It then reads, queues and seeks nothing until a consumer, a seek or <see cref="Dispose"/> wakes it, so a
    /// test can assert exact counts without waiting for "long enough". Not true while the pump is inside the reader.
    /// </summary>
    internal bool IsIdle
    {
        get
        {
            lock (_gate) return _inWait && _waitingFrom == _wakes;
        }
    }

    /// <summary>
    /// The latest packet timestamp handed to a sink (a subtitle lane) in the current generation, in the streams' timestamps:
    /// null after each seek until a sink packet is handed on (M9, the cue lead). Any thread.
    /// </summary>
    internal TimeSpan? SinkReadTo
    {
        get
        {
            lock (_gate) return _sinkReadTo;
        }
    }

    /// <summary>Test hook: the samples queued for a lane (regular and overflow), by the key it was created with.</summary>
    internal int QueuedCount(int streamIndex)
    {
        lock (_gate) return _lanes[streamIndex].Count;
    }

    /// <summary>
    /// What the stats panel shows of the pump: how far the video lane and the audio lane have read ahead of what was served
    /// (a lane's newest packet timestamp minus its newest served sample; null before either is known, for an ended lane,
    /// and for a lane the pump doesn't have), and the overflow bytes queued. Sinks are not lanes, so never counted. Both are
    /// in packet time: the audio lane's served time is shifted by the offset in effect (M9), which is taken off it here. Taken
    /// briefly under the pump's lock; safe from any thread, also after <see cref="Dispose"/>.
    /// </summary>
    internal PumpSnapshot Snapshot()
    {
        lock (_gate)
        {
            Lane? video = null, audio = null;
            foreach (var lane in _lanes.Values)
            {
                if (lane.Stream.IsVideo) video ??= lane;
                else audio ??= lane;
            }
            return new PumpSnapshot(Ahead(video, TimeSpan.Zero), Ahead(audio, _audioOffsetInEffect), _overflowBytes);
        }

        static TimeSpan? Ahead(Lane? lane, TimeSpan offset)
        {
            if (lane is not { Ended: false, LastTimestamp: { } last, Served: { } shifted }) return null;
            var served = shifted - offset;
            return last > served ? last - served : TimeSpan.Zero; // a conversion can move a sample past its packet
        }
    }

    public void Start()
    {
        lock (_gate) ObjectDisposedException.ThrowIf(_stopping, this);
        if (Interlocked.Exchange(ref _started, 1) != 0) throw new InvalidOperationException("already started");
        _thread.Start();
    }

    /// <summary>
    /// Seeks to <paramref name="target"/> (in the stream's timestamps) and returns the actual start: the timestamp of
    /// the first video keyframe after the demuxer's backward seek, or, without video, of the first audio sample that
    /// does not end at or before the target. From the moment this is called nothing queued before it is handed out
    /// (see the class notes); consumers reading for an older generation get <see cref="PumpRead.Stale"/>, the others
    /// (also those already waiting) get the samples after the seek. A newer seek (or a <see cref="TryRetarget"/>) before the
    /// start is known supersedes this one, and both tasks get the newer start. If the seek itself fails, playback stays
    /// at the old position and the task gets that resume seek's start (see the class notes). The task never faults: if
    /// the pump stops first (Dispose, a failure) or the media ends before a start shows, it completes with the target.
    /// </summary>
    public Task<TimeSpan> SeekAsync(TimeSpan target) =>
        SeekToAsync(target).ContinueWith(
            t => t.Result.Start, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    /// <summary>
    /// <see cref="SeekAsync"/> with the seek's read position (see <see cref="PumpStart"/> and the class notes): the latest
    /// timestamp a sink got before the seek. When the pump stops first, the start is the target and the read position the
    /// one taken by the newest seek.
    /// </summary>
    internal Task<PumpStart> SeekToAsync(TimeSpan target)
    {
        if (_seek is null) throw new NotSupportedException("this pump has no seek callback");
        var start = new TaskCompletionSource<PumpStart>(TaskCreationOptions.RunContinuationsAsynchronously);
        List<TaskCompletionSource> waiters;
        lock (_gate)
        {
            if (_stopping || _terminated) return Task.FromResult(new PumpStart(target, null));
            if (_laneForNextSeek is { } staged)
            {
                // This generation is the new track's: the pump thread applies the swap when it takes this seek (or a newer one).
                _laneToApply = staged;
                _laneForNextSeek = null;
            }
            _startWaiters.Add(start);
            waiters = BeginSeek(target, swapBound: _laneToApply is not null);
        }
        foreach (var w in waiters) w.TrySetResult();
        return start.Task;
    }

    /// <summary>
    /// Retargets the seek whose start is still unknown to <paramref name="target"/> (in the stream's timestamps), as a newer
    /// <see cref="SeekAsync"/> would, but adding no task: the seek's own task (and any it superseded) completes with the
    /// new target's start. Callable from any thread. Under the pump's lock it succeeds only when a seek's start is still
    /// unknown (it may be stalled in its callback, interrupted and waiting to be retried, or stalled in a read after its
    /// demuxer seek succeeded), the pump isn't stopping or stopped, no phantom re-seek is pending, the seek isn't a resume
    /// seek (see <see cref="StayAtOldPosition"/>), and no audio-lane swap is bound to it (staged for it, or already applied
    /// by it: that generation is the new track's). Then, in that one lock section, it starts a new generation, replaces the
    /// pending seek and calls <c>interrupt</c>, exactly as <see cref="SeekAsync"/> does (the interrupt protocol is
    /// unchanged), carrying the seek's old position forward for a later failure. A lane staged by
    /// <see cref="ReplaceAudioLaneOnNextSeek"/> stays staged for the next <see cref="SeekAsync"/>. Otherwise it returns
    /// false and changes nothing (no generation, no interrupt): the caller then seeks anew once the seek has landed.
    /// </summary>
    public bool TryRetarget(TimeSpan target)
    {
        if (_seek is null) return false;
        List<TaskCompletionSource> waiters;
        lock (_gate)
        {
            if (_stopping || _terminated || _startWaiters.Count == 0) return false;
            if (_pending is { Phantom: true } || _awaited is not { Resume: false, SwapBound: false }) return false;
            waiters = BeginSeek(target, swapBound: false);
        }
        foreach (var w in waiters) w.TrySetResult();
        return true;
    }

    /// <summary>
    /// Starts a requested seek's generation (<see cref="SeekAsync"/>, <see cref="TryRetarget"/>): the queues emptied, the
    /// lanes and the end reopened, the audio offset wanted bound to it, the pending seek replaced and <c>interrupt</c> called,
    /// all in the caller's section of the pump's lock. Returns the consumers' waiters, to release outside it. Called under the gate.
    /// </summary>
    private List<TaskCompletionSource> BeginSeek(TimeSpan target, bool swapBound)
    {
        // The old position, before the lanes are reset: what the anchor lane served in this generation, else (a seek
        // replaced before anything was served after it) what the seek it replaces carried, while pending or after.
        var served = _anchorLane.Served ?? _pending?.Served ?? _awaited?.Served;
        // The read position, in the same step as the generation bump (see the class notes): what the sinks got in the
        // generation this seek leaves, or, replacing a seek whose start is still unknown, the later of that and its own.
        var readTo = _sinkReadTo;
        if (_awaited is not null && _seekReadTo is { } carried && (readTo is not { } r || carried > r)) readTo = carried;
        _seekReadTo = readTo;
        _sinkReadTo = null;
        Volatile.Write(ref _generation, _generation + 1);
        _audioOffsetInEffect = _audioOffsetWanted; // the new generation's offset, in the same step as its bump (M9)
        foreach (var lane in _lanes.Values) lane.Reset();
        _overflowBytes = 0;
        _softBudgetExceeded = false;
        _firstTimestamp = null;
        _demuxPosition = null;
        _ended = false;
        _parked = false;
        Volatile.Write(ref _endReason, -1);
        Volatile.Write(ref _endDetail, null);
        _latestTarget = target;
        _pending = new PendingSeek(target, Phantom: false, Served: served);
        _awaited = new AwaitedSeek(served, Resume: false, SwapBound: swapBound);
        // With the pending seek, under the pump's lock (protocol (a)): the pump takes both, or neither, in one step.
        _interrupt?.Invoke();
        Wake(); // wakes the pump waiting for room or parked at the end
        return TakeWaiters(); // so consumers of the old position find out (the rest wait again)
    }

    /// <summary>
    /// Stages <paramref name="newLane"/> (another audio track) as the audio lane's stream from the next
    /// <see cref="SeekAsync"/> on (see the class notes); null drops a staged one. A swap already bound to a seek is not
    /// undone. Callable from any thread. Throws <see cref="NotSupportedException"/> without a seek callback,
    /// <see cref="InvalidOperationException"/> unless the pump has exactly one audio lane, and
    /// <see cref="ArgumentException"/> for a video stream, a sink, or a stream another lane or a sink plays.
    /// </summary>
    public void ReplaceAudioLaneOnNextSeek(PumpStream? newLane)
    {
        if (_seek is null) throw new NotSupportedException("this pump has no seek callback");
        lock (_gate)
        {
            var audio = AudioLane();
            if (newLane is not null)
            {
                if (newLane.IsVideo) throw new ArgumentException("the audio lane can't play a video stream", nameof(newLane));
                if (newLane.Sink is not null) throw new ArgumentException("the audio lane can't be a sink", nameof(newLane));
                if (_sinks.ContainsKey(newLane.Index) || _lanes.Values.Any(l => l != audio && l.Stream.Index == newLane.Index))
                    throw new ArgumentException($"stream {newLane.Index} is played by another lane", nameof(newLane));
            }
            _laneForNextSeek = newLane;
        }
    }

    /// <summary>The one audio lane. Called under the gate.</summary>
    private Lane AudioLane()
    {
        var audio = _lanes.Values.Where(l => !l.Stream.IsVideo).ToList();
        return audio.Count == 1 ? audio[0] : throw new InvalidOperationException($"the pump has {audio.Count} audio lanes, not one");
    }

    /// <summary>The next sample of a selected stream, or null when the stream has ended, failed or the pump is disposed.</summary>
    public async Task<PumpSample?> ReadAsync(int streamIndex) => (await ReadAsync(streamIndex, generation: null).ConfigureAwait(false)).Sample;

    /// <summary>
    /// The next sample of a lane (by the key it was created with) for a consumer that belongs to <paramref name="generation"/>: once a seek
    /// has moved the pump past it, the result is <see cref="PumpRead.Stale"/> without taking a sample (it is left for
    /// the consumers of the new position), also for a consumer already waiting when the seek comes. Null generation:
    /// any.
    /// </summary>
    public async Task<PumpRead> ReadAsync(int streamIndex, int? generation)
    {
        if (!_lanes.TryGetValue(streamIndex, out var lane))
            throw new ArgumentOutOfRangeException(nameof(streamIndex), streamIndex, "not a selected stream");

        while (true)
        {
            Task signal;
            lock (_gate)
            {
                if (generation is { } g && g != _generation) return new PumpRead(null, Stale: true);
                if (lane.TryDequeue(ref _overflowBytes, out var sample))
                {
                    if (lane.Served is not { } served || sample!.Timestamp > served) lane.Served = sample!.Timestamp;
                    if (_overflowBytes <= _overflowLimit) _softBudgetExceeded = false; // the episode is over
                    Wake(); // room in this queue, budget back, or this queue now empty
                    return new PumpRead(sample, Stale: false);
                }
                if (_ended || _stopping || lane.Ended) return default;

                lane.Waiter ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                signal = lane.Waiter.Task;
                Wake(); // this queue is empty with a consumer waiting: the pump may overflow another
            }
            await signal.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Stops the pump: wakes it if it is waiting for room or parked, ends every stream and completes pending seeks with
    /// their target. A reader call in progress is not interrupted (dispose the byte source for that); the thread exits
    /// when it returns.
    /// </summary>
    public void Dispose()
    {
        List<TaskCompletionSource> waiters;
        List<TaskCompletionSource<PumpStart>> starts;
        PumpStart start;
        lock (_gate)
        {
            if (_stopping) return;
            _stopping = true;
            foreach (var lane in _lanes.Values) lane.Clear();
            _overflowBytes = 0;
            waiters = TakeWaiters();
            starts = TakeStartWaiters();
            start = new PumpStart(_latestTarget, _seekReadTo);
            Wake();
        }
        foreach (var w in waiters) w.TrySetResult();
        foreach (var s in starts) s.TrySetResult(start);
        if (Volatile.Read(ref _started) == 0) Exit();
    }

    private void Run()
    {
        EndReason? reason = null;
        string? detail = null;
        try
        {
            while (true)
            {
                // Take a pending seek together with clearing its interrupt, or park at the end until one comes.
                PendingSeek? seek;
                int generation;
                TimeSpan offset;
                (PumpStream Old, Lane Lane)? swapped = null;
                lock (_gate)
                {
                    while (!_stopping && _pending is null && _parked) WaitForWake();
                    if (_stopping) return;
                    seek = _pending;
                    if (seek is not null)
                    {
                        _clearInterrupt?.Invoke();
                        swapped = ApplyLaneSwap(); // with the seek it is bound to, in one step
                    }
                    generation = _generation;
                    offset = _audioOffsetInEffect; // that generation's (see the class notes); stale only with it
                }
                if (swapped is { } swap) CompleteLaneSwap(swap.Old, swap.Lane);
                if (seek is not null && !RunSeek(seek, generation, offset)) continue;

                DemuxPacket packet;
                try
                {
                    if (!_reader(out packet))
                    {
                        if (_seek is null)
                        {
                            if (DrainLanes(generation, offset) == PushResult.Stopped) return;
                            Log("end of stream");
                            reason = EndReason.EndOfMedia;
                            return;
                        }
                        if (ParkAtEnd(generation, offset) == PushResult.Stopped) return;
                        continue;
                    }
                }
                catch (ReadInterruptedException)
                {
                    // Without a seek callback there is no way to resume (and nothing should interrupt such a source).
                    if (_seek is null) throw new SourceFailedException("a read was interrupted, and this source can't seek to resume");
                    OnInterrupted();
                    continue;
                }

                if (_sinks.TryGetValue(packet.StreamIndex, out var sink))
                {
                    Feed(sink, packet, generation);
                    continue;
                }
                if (!_routes.TryGetValue(packet.StreamIndex, out var lane)) continue; // not selected
                if (!_seekGate.Admit(lane.Stream, packet)) continue;
                if (!Arrived(lane, packet, generation)) continue; // stale, or a late packet for an ended lane: dropped

                List<PumpSample> samples;
                try
                {
                    samples = lane.Stream.Convert(packet).ToList();
                }
                catch (InvalidDataException ex)
                {
                    Log($"skipped a bad packet on stream {packet.StreamIndex} at {packet.Timestamp}: {ex.Message}");
                    continue;
                }
                samples = ShiftAudio(lane.Stream, samples, offset); // before the gate, which cuts on shifted times

                var ready = _seekGate.Accept(lane.Stream, packet, samples, out var start);
                _seekGate.Handed(lane.Stream, packet);
                if (start is { } actual) CompleteStart(actual, generation);
                if (PushAll(ready, generation) == PushResult.Stopped) return;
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
            List<TaskCompletionSource<PumpStart>> starts;
            PumpStart start;
            lock (_gate)
            {
                _terminated = true;
                // Disposed first is not an ending: nobody is listening. Otherwise record it before the streams end.
                if (reason is not null && !_stopping)
                {
                    Volatile.Write(ref _endDetail, detail);
                    Volatile.Write(ref _endReason, (int)reason.Value);
                    announce = true;
                }
                starts = TakeStartWaiters();
                start = new PumpStart(_latestTarget, _seekReadTo);
            }

            foreach (var s in starts) s.TrySetResult(start);
            EndAll();
            if (announce) RaiseEnded(reason!.Value, detail); // outside the gate, and before onExit so Exited implies it
            Exit();
        }
    }

    /// <summary>
    /// Hands a sink lane's packet on (see the class notes): only if no seek has moved the pump past the generation it was
    /// read in, and with that generation (a seek may bump the pump's while the sink runs); a packet handed on moves the read
    /// position. A sink's exception skips the packet (logged); it never fails the pump.
    /// </summary>
    private void Feed(PumpStream sink, DemuxPacket packet, int generation)
    {
        lock (_gate)
        {
            // Checked and counted in one step with a seek's bump (BeginSeek): a packet is counted and handed on, or neither.
            if (generation != _generation) return; // read before a seek
            if (_sinkReadTo is not { } read || packet.Timestamp > read) _sinkReadTo = packet.Timestamp;
        }
        try
        {
            sink.Sink!(packet, generation);
        }
        catch (Exception ex)
        {
            Log($"skipped a packet on sink stream {packet.StreamIndex} at {packet.Timestamp}: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Takes a swap bound to a seek and replaces the audio lane's stream (the lane was emptied by that seek's
    /// <see cref="SeekAsync"/>, and is reset again here). Null if none is bound. Called on the pump thread under the gate.
    /// </summary>
    private (PumpStream Old, Lane Lane)? ApplyLaneSwap()
    {
        if (_laneToApply is not { } replacement) return null;
        _laneToApply = null;
        var lane = AudioLane();
        var old = lane.Stream;
        lane.Stream = replacement;
        lane.Reset();
        return (old, lane);
    }

    /// <summary>The pump thread's side of a swap, outside the gate: packet routing, the seek gate, then <c>laneReplaced</c>.</summary>
    private void CompleteLaneSwap(PumpStream old, Lane lane)
    {
        var replacement = lane.Stream; // only the pump thread writes it
        _routes.Remove(old.Index);
        _routes[replacement.Index] = lane;
        _seekGate.Replace(old, replacement);
        Log($"audio lane: stream {old.Index} replaced by stream {replacement.Index}");
        _laneReplaced?.Invoke(replacement);
    }

    /// <summary>
    /// Runs a seek's callback on the pump thread. False to go round again: the callback was interrupted (the seek stays
    /// pending and is retried), a requested seek failed (see <see cref="StayAtOldPosition"/>), or a newer seek replaced
    /// it meanwhile. Any other exception (from a phantom re-seek or a resume seek) fails the pump.
    /// </summary>
    private bool RunSeek(PendingSeek seek, int generation, TimeSpan offset)
    {
        try
        {
            _seek!(seek.Target);
        }
        catch (ReadInterruptedException)
        {
            return false; // still pending (or replaced by a newer one): taken again, its interrupt cleared again
        }
        catch (Exception ex) when (!seek.Phantom && !seek.Resume)
        {
            StayAtOldPosition(seek, ex);
            return false;
        }

        lock (_gate)
        {
            if (ReferenceEquals(_pending, seek)) _pending = null;
            if (generation != _generation) return false;
        }
        if (seek.Phantom) _seekGate.Recover();
        else _seekGate.Begin(seek.Target, shifted: offset != TimeSpan.Zero); // the generation's offset (its snapshot)
        return true;
    }

    /// <summary>
    /// A requested seek's callback failed (not interrupted): playback stays where it was instead of ending. The seek is
    /// replaced by a resume seek to the old position: the newest sample the anchor lane (video, else audio) served,
    /// snapshotted by <see cref="SeekAsync"/> before it reset the lanes (so an audio-lane swap applied since can't lose
    /// it), not the read-ahead edge, which can be tens of seconds further on. If nothing was served since the seek before
    /// (or ever), it falls back to <see cref="SeekGate.ResumePoint"/>, read now, before any <see cref="SeekGate.Begin"/> for
    /// the failed seek: the target of an earlier seek whose start is still unknown, else the last video packet handed to a
    /// queue (the read-ahead edge), else the actual start or the media's beginning. The resume seek keeps the failed seek's
    /// generation (whose queues <see cref="SeekAsync"/> emptied) and is not a phantom: it begins that generation afresh
    /// (<see cref="SeekGate.Begin"/>), so its first video sample is a keyframe at the start it reports, which completes
    /// the failed seek's task. A phantom recovery could do neither (its skip markers would drop packets never served, and
    /// it fixes no start). An audio-lane swap bound to the failed seek has already been applied and stays applied. It
    /// is recovered once: if the resume seek fails too (as it does once the byte source has given up), the pump ends
    /// (SourceFailed). If a newer seek came in meanwhile, it simply runs instead. Pump thread only.
    /// </summary>
    private void StayAtOldPosition(PendingSeek seek, Exception ex)
    {
        var resume = seek.Served ?? _seekGate.ResumePoint();
        bool stopping, replaced;
        lock (_gate)
        {
            stopping = _stopping;
            replaced = !stopping && ReferenceEquals(_pending, seek);
            // Still the old position, for a newer seek that supersedes the resume before anything is served.
            if (replaced)
            {
                _pending = new PendingSeek(resume, Phantom: false, Resume: true, Served: seek.Served);
                if (_awaited is not null) _awaited = _awaited with { Resume = true }; // never retargeted
            }
        }
        if (stopping) return; // disposed: the loop exits
        Log(replaced
            ? $"seek to {seek.Target} failed ({ex.Message}); staying at {resume}"
            : $"seek to {seek.Target} failed ({ex.Message}); a newer seek replaces it");
    }

    /// <summary>
    /// A read was interrupted. With a seek pending that is expected (it runs next); with none it is a phantom, which
    /// must not end playback: the pump re-seeks to the resume point, since reading on without a seek would only throw
    /// again (the demuxer's must-seek guard).
    /// </summary>
    private void OnInterrupted()
    {
        var resume = _seekGate.ResumePoint();
        bool phantom;
        lock (_gate)
        {
            phantom = _pending is null && !_stopping;
            if (phantom) _pending = new PendingSeek(resume, Phantom: true);
        }
        if (phantom) Log($"a read was interrupted with no seek pending; re-seeking to {resume} to resume");
    }

    /// <summary>
    /// End of the media on a seekable pump: fixes a start still unknown (at the seek's target), ends the streams,
    /// records and announces the end, and parks (the loop then waits for a seek). Nothing ends if a seek came in first.
    /// <paramref name="offset"/> is the generation's audio offset, for the drain (held samples were shifted when converted).
    /// </summary>
    private PushResult ParkAtEnd(int generation, TimeSpan offset)
    {
        if (_seekGate.Awaiting)
        {
            var held = _seekGate.FixAtEnd(out var start);
            CompleteStart(start, generation);
            var pushed = PushAll(held, generation);
            if (pushed != PushResult.Added) return pushed;
        }
        var drained = DrainLanes(generation, offset);
        if (drained != PushResult.Added) return drained;

        List<TaskCompletionSource> waiters;
        lock (_gate)
        {
            if (_stopping) return PushResult.Stopped;
            if (generation != _generation || _pending is not null) return PushResult.Stale; // a seek: not an end
            _ended = true;
            _parked = true;
            Volatile.Write(ref _endDetail, null);
            Volatile.Write(ref _endReason, (int)EndReason.EndOfMedia);
            waiters = TakeWaiters();
            Wake();
        }
        Log("end of stream"); // before the waiters see null
        foreach (var w in waiters) w.TrySetResult();
        RaiseEnded(EndReason.EndOfMedia, null);
        return PushResult.Added;
    }

    /// <summary>
    /// The end of the media: queues what each open lane's decoder still holds (see <see cref="PumpStream.Drain"/>), after
    /// the start is known, through the seek gate like any other sample. Stale (nothing drained) when a seek came in first:
    /// its callback resets the decoders, and the end after it drains again. The drained audio is shifted by the generation's
    /// <paramref name="offset"/> like converted audio, so its times don't go back at the end. Pump thread only.
    /// </summary>
    private PushResult DrainLanes(int generation, TimeSpan offset)
    {
        foreach (var lane in _routes.Values)
        {
            if (lane.Stream.Drain is not { } drain) continue;
            lock (_gate)
            {
                if (_stopping) return PushResult.Stopped;
                if (generation != _generation || _pending is not null) return PushResult.Stale;
                if (lane.Ended) continue; // its late packets are dropped too
            }

            List<PumpSample> samples;
            try
            {
                samples = drain().ToList();
            }
            catch (InvalidDataException ex)
            {
                Log($"could not drain stream {lane.Stream.Index} at the end: {ex.Message}");
                continue;
            }
            if (samples.Count == 0) continue;

            var pushed = PushAll(_seekGate.AtEnd(lane.Stream, ShiftAudio(lane.Stream, samples, offset)), generation);
            if (pushed != PushResult.Added) return pushed;
        }
        return PushResult.Added;
    }

    /// <summary>
    /// A lane's samples shifted by its generation's audio offset (see <see cref="Shift"/>): only for a non-video lane, and
    /// only when the offset isn't 0 (without a video lane it always is). Pump thread only.
    /// </summary>
    private static List<PumpSample> ShiftAudio(PumpStream stream, List<PumpSample> samples, TimeSpan offset) =>
        stream.IsVideo || offset == TimeSpan.Zero ? samples : samples.ConvertAll(s => Shift(s, offset));

    /// <summary>Completes the seeks waiting for this generation's start. Waiters of a newer generation stay waiting.</summary>
    private void CompleteStart(TimeSpan start, int generation)
    {
        List<TaskCompletionSource<PumpStart>> starts;
        TimeSpan? readTo;
        lock (_gate)
        {
            if (generation != _generation) return;
            starts = TakeStartWaiters();
            readTo = _seekReadTo;
        }
        foreach (var s in starts) s.TrySetResult(new PumpStart(start, readTo));
    }

    /// <summary>Takes the seeks waiting for a start (and so ends the awaited seek). Called under the gate.</summary>
    private List<TaskCompletionSource<PumpStart>> TakeStartWaiters()
    {
        var starts = new List<TaskCompletionSource<PumpStart>>(_startWaiters);
        _startWaiters.Clear();
        _awaited = null;
        return starts;
    }

    /// <summary>Queues samples in order; stops at the first that is stale (a seek came in), or when stopping.</summary>
    private PushResult PushAll(List<(PumpStream Stream, PumpSample Sample)> ready, int generation)
    {
        foreach (var (stream, sample) in ready)
        {
            if (!_routes.TryGetValue(stream.Index, out var lane)) continue; // a stream a swap replaced: never queued again
            var result = Push(lane, sample, generation);
            if (result != PushResult.Added) return result;
        }
        return PushResult.Added;
    }

    /// <summary>
    /// Records a packet of a selected lane as soon as it is read, before its conversion (which may yield no samples):
    /// the lane's last timestamp and the demux position. A bogus jump (more than <see cref="TimestampJumpCap"/> past both,
    /// or past the demux position for a lane with no packet yet; never the generation's first packet) records neither but
    /// is still delivered; the first per lane per generation is logged.
    /// False when the packet is from before a seek (nothing is recorded) or the lane has been ended: the packet is
    /// dropped, and the first such drop per lane is logged.
    /// </summary>
    private bool Arrived(Lane lane, DemuxPacket packet, int generation)
    {
        var t = packet.Timestamp;
        string? jumpLog = null;
        lock (_gate)
        {
            if (generation != _generation) return false;
            _firstTimestamp ??= t;
            // Measured from the lane's last timestamp (and then also past the demux position), else, for the lane's first
            // packet in this generation, from the demux position; the generation's very first packet has no reference.
            bool jump = lane.LastTimestamp is { } laneLast
                ? t - laneLast > TimestampJumpCap && (_demuxPosition is not { } demux || t - demux > TimestampJumpCap)
                : _demuxPosition is { } reference && t - reference > TimestampJumpCap;
            if (!jump && (_demuxPosition is not { } position || t > position)) _demuxPosition = t;
            if (lane.Ended)
            {
                if (lane.LateDropLogged) return false;
                lane.LateDropLogged = true;
            }
            else if (!jump)
            {
                if (lane.LastTimestamp is not { } last || t > last) lane.LastTimestamp = t;
                return true;
            }
            else if (lane.JumpLogged)
            {
                return true;
            }
            else
            {
                lane.JumpLogged = true;
                jumpLog = string.Create(CultureInfo.InvariantCulture,
                    $"stream {lane.Stream.Index}: a packet at {t} jumps more than {TimestampJumpCap.TotalMinutes:0} min " +
                    $"past its last one at {(lane.LastTimestamp is { } l ? l.ToString() : "none")} (demux at {_demuxPosition}); " +
                    $"delivered, but neither the " +
                    $"stream's last timestamp nor the demux position moves (further ones are not logged)");
            }
        }
        if (jumpLog is not null)
        {
            Log(jumpLog);
            return true;
        }
        Log($"dropped a late packet for stream {lane.Stream.Index} at {t}: the stream was already ended " +
            "(further ones are dropped silently)");
        return false;
    }

    /// <summary>
    /// Adds a sample (stamped with its generation), waiting while its queue is full unless the anti-deadlock rule
    /// allows overflow. Stale when a seek started a new generation (the sample is dropped), Stopped once disposed.
    /// Waiting while another lane starves means the overflow budget is spent: the one way playback can hang here. In
    /// that state, in order (see the class notes):
    /// <list type="number">
    /// <item>a starving lane more than <see cref="LaneEndAfter"/> stale is ended;</item>
    /// <item>else, if a starving lane's consumer is waiting, the sample goes past the budget (the soft budget, logged
    /// once per episode) up to the ceiling; at the ceiling, those waiting lanes are ended;</item>
    /// <item>else the stall is logged, once per stall (one call of this method) and not during a soft-budget episode,
    /// and the pump waits.</item>
    /// </list>
    /// Every wake-up (a consumer taking a sample or starting to wait, a seek) re-checks. Logs are written, then
    /// waiters released, outside the gate.
    /// </summary>
    private PushResult Push(Lane lane, PumpSample sample, int generation)
    {
        sample = sample with { Generation = generation, StreamIndex = lane.Stream.Index };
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
                    if (_stopping) return PushResult.Stopped;
                    if (generation != _generation) return PushResult.Stale;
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
                    if (starving && !stallReported && !_softBudgetExceeded)
                    {
                        stallReported = true;
                        stall = DescribeStall(lane, sample);
                        break;
                    }
                    WaitForWake();
                }
            }

            if (endedLanes is not null)
            {
                foreach (var (_, message) in endedLanes) Log(message); // before a consumer can see the null
                foreach (var (w, _) in endedLanes) w?.TrySetResult();
                continue;
            }
            if (stall is not null)
            {
                Log(stall);
                continue;
            }
            if (soft is not null) Log(soft);
            waiter?.TrySetResult();
            return PushResult.Added;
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
            Wake();
        }
        foreach (var w in waiters) w.TrySetResult();
    }

    /// <summary>Wakes the pump thread if it is waiting on the gate. Called under the gate.</summary>
    private void Wake()
    {
        _wakes++;
        Monitor.PulseAll(_gate);
    }

    /// <summary>The pump thread's only wait on the gate, until <see cref="Wake"/>. Called under the gate.</summary>
    private void WaitForWake()
    {
        _waitingFrom = _wakes;
        _inWait = true;
        try
        {
            Monitor.Wait(_gate);
        }
        finally
        {
            _inWait = false;
        }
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

        /// <summary>What the lane plays; replaced (under the gate, on the pump thread) by an audio-lane swap.</summary>
        public PumpStream Stream { get; set; } = stream;
        public TaskCompletionSource? Waiter { get; set; }

        /// <summary>The newest packet timestamp seen for this lane (bogus jumps aside), or null before its first packet.</summary>
        public TimeSpan? LastTimestamp { get; set; }

        /// <summary>
        /// The newest timestamp of a sample served (dequeued) from this lane since it was last reset (a seek), or null.
        /// Newest rather than last: video is served in decode order. A failed seek resumes there.
        /// </summary>
        public TimeSpan? Served { get; set; }

        /// <summary>Ended on its own (see the class notes): nothing more is added, and reads return null once drained.</summary>
        public bool Ended { get; set; }

        /// <summary>Whether a late packet for this ended lane has been logged.</summary>
        public bool LateDropLogged { get; set; }

        /// <summary>Whether a bogus timestamp jump (see <see cref="TimestampJumpCap"/>) has been logged for this lane.</summary>
        public bool JumpLogged { get; set; }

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
            Served = null;
            Ended = false;
            LateDropLogged = false;
            JumpLogged = false;
        }
    }
}
