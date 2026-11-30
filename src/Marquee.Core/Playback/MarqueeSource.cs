using System.Runtime.InteropServices.WindowsRuntime;
using Marquee.Core.Audio;
using Marquee.Core.Demux;
using Marquee.Core.IO;
using Marquee.Core.Video;
using Windows.Media.Core;
using Windows.Media.MediaProperties;

namespace Marquee.Core.Playback;

/// <summary>
/// Plays an <see cref="IByteSource"/> through Windows: FFmpeg demuxes it, a <see cref="PacketPump"/> thread fills
/// per-stream queues, and a <see cref="MediaStreamSource"/> hands the samples to Media Foundation. Video goes
/// compressed (with Dolby Vision tags when available); audio goes compressed or is decoded to PCM by FFmpeg,
/// per <see cref="AudioRouter"/>.
/// <para>
/// M1 plays the first video stream and the default audio stream (else the first); every other stream is turned
/// off in the demuxer. A source failure is logged and ends every stream, so playback ends (null samples) rather than
/// hanging. A bad packet is logged and skipped.
/// </para>
/// <para>
/// Seeking (<c>Mss.CanSeek</c> when the byte source can seek and the duration is known): a Starting request with a
/// position seeks through the pump (<see cref="PacketPump.SeekAsync"/>: the demuxer seek and decoder flushes run on
/// the pump thread, and a read stuck behind a network stall is interrupted) and reports the actual start, the
/// keyframe the video starts from. A sample from before a seek is never served, also not to a request that was
/// pending across it: samples carry their pump generation, checked under <c>_serveGate</c>, the lock the seek's
/// generation bump is taken under.
/// </para>
/// <para>
/// Threading: only the pump thread calls the demuxer and decoders. <see cref="Open"/> reads the container header
/// on the calling thread and can block on the network, so don't call it on the UI thread.
/// </para>
/// </summary>
public sealed class MarqueeSource : IDisposable
{
    internal const int VideoQueueCapacity = 120;
    internal const int AudioQueueCapacity = 400;
    private static readonly TimeSpan PumpExitWait = TimeSpan.FromSeconds(2);

    private readonly IByteSource _source;
    private readonly PacketPump _pump;
    private readonly TimeSpan _frameDuration;
    private int _disposed;
    private readonly ISourceHealth? _health;
    private SourceState _sourceState = new SourceState.Streaming();
    private Action<SourceState>? _sourceStateChanged;
    private Action<EndReason, string?>? _ended;
    private Action<bool>? _starvationChanged;
    private readonly object _starveGate = new();
    private int _waiting; // requests waiting on the pump; guarded by _starveGate
    private Action<TimeSpan, TimeSpan>? _seekLanded;
    private Action<TimeSpan>? _seekFailed;
    private int _started;
    private int _videoSamplesServed;
    private int _audioSamplesServed;
    private long _lastAudioTimestampTicks = -1;
    private Action<ServedSample>? _sampleServed;
    private Action<TimeSpan>? _startReported;
    private readonly bool _canSeek;
    private readonly TimeSpan _duration;

    // Pairs the pump generation check with serving a sample, and a seek's generation bump with it (see the class notes).
    private readonly object _serveGate = new();

    // Completes when the latest seek's start was reported: samples of the new generation wait for it, so none is
    // served before Media Foundation has the start position. Guarded by _serveGate.
    private Task _startReportedTask = Task.CompletedTask;
    private readonly IReadOnlyList<string> _openNotes;
    private readonly object _logGate = new();
    private Action<string>? _log;

    private MarqueeSource(
        IByteSource source, MediaDemuxer demuxer, StreamInfo? video, VideoPlan? plan,
        StreamInfo? audio, AudioEncodingProperties? audioProperties, PcmDecoder? pcm, IReadOnlyList<string> openNotes,
        long overflowLimitBytes, long overflowCeilingBytes)
    {
        _source = source;
        if (source is ISourceHealth health)
        {
            _health = health;
            health.StateChanged += OnSourceState;
        }
        _openNotes = openNotes;
        Video = video;
        Audio = audio;
        StartPosition = FirstTimestamp(demuxer, video, audio);

        var lanes = new List<PumpStream>();
        var descriptors = new List<IMediaStreamDescriptor>();
        DtsPolicy? videoDts = null, audioDts = null;
        if (video is not null && plan is not null)
        {
            var dts = videoDts = new DtsPolicy(RaiseLog);
            lanes.Add(new PumpStream(video.Index, VideoQueueCapacity, p => [Compressed(p, plan.ToSample(p), p.IsKeyframe, dts)])
            {
                IsVideo = true,
            });
            descriptors.Add(new VideoStreamDescriptor(plan.Properties));
            var rate = plan.Properties.FrameRate;
            _frameDuration = rate.Numerator > 0 && rate.Denominator > 0
                ? TimeSpan.FromTicks(TimeSpan.TicksPerSecond * rate.Denominator / rate.Numerator)
                : TimeSpan.Zero;
        }
        if (audio is not null && audioProperties is not null)
        {
            var dts = audioDts = new DtsPolicy(RaiseLog);
            Func<DemuxPacket, IEnumerable<PumpSample>> convert = pcm is null
                ? p => [Compressed(p, p.Data, isKeyframe: true, dts)]
                : p => pcm.Decode(p).Select(f => new PumpSample(f.Samples, f.Timestamp, null, f.Duration, true));
            int channels = (int)audioProperties.ChannelCount, rate = (int)audioProperties.SampleRate;
            lanes.Add(new PumpStream(audio.Index, AudioQueueCapacity, convert)
            {
                TrimStart = pcm is null ? null : (s, start) => TrimPcm(s, start, channels, rate),
            });
            descriptors.Add(new AudioStreamDescriptor(audioProperties));
        }

        demuxer.SetActiveStreams(lanes.Select(l => l.Index).ToHashSet());

        _duration = demuxer.Duration;
        _canSeek = source.CanSeek && _duration > TimeSpan.Zero;
        Mss = new MediaStreamSource(descriptors[0])
        {
            CanSeek = _canSeek,
            BufferTime = TimeSpan.FromSeconds(1),
        };
        if (_duration > TimeSpan.Zero) Mss.Duration = _duration;
        for (int i = 1; i < descriptors.Count; i++) Mss.AddStreamDescriptor(descriptors[i]);
        Mss.Starting += OnStarting;
        Mss.SampleRequested += OnSampleRequested;
        Mss.Closed += OnClosed;

        // The pump thread is the demuxer's (and decoder's) only user from here on, so it frees them when it stops, and it
        // runs the seek callback. A source that can't seek is never interrupted (it could never seek back after one).
        _pump = new PacketPump(
            demuxer.TryReadPacket, lanes, overflowLimitBytes, overflowCeilingBytes, log: RaiseLog,
            onExit: () =>
            {
                pcm?.Dispose();
                demuxer.Dispose();
            },
            onEnded: RaiseEnded,
            seek: _canSeek
                ? target =>
                {
                    demuxer.Seek(target);
                    pcm?.Flush();
                    videoDts?.Reset();
                    audioDts?.Reset();
                }
                : null,
            interrupt: _canSeek ? source.InterruptRead : null,
            clearInterrupt: _canSeek ? source.ClearInterrupt : null);
        _pump.Start();
    }

    public MediaStreamSource Mss { get; }

    /// <summary>The video stream being played, or null for an audio-only file.</summary>
    public StreamInfo? Video { get; }

    /// <summary>The audio stream being played, or null for a video-only file.</summary>
    public StreamInfo? Audio { get; }

    /// <summary>
    /// Diagnostics: skipped packets, source failures, stalls, end of stream. Raised on the pump or a Media Foundation
    /// thread. What <see cref="Open"/> noted (e.g. an audio stream dropped as undecodable) is replayed to each new
    /// subscriber when it subscribes, since nobody can subscribe before <see cref="Open"/> returns.
    /// </summary>
    public event Action<string>? Log
    {
        add
        {
            if (value is null) return;
            lock (_logGate) _log += value;
            foreach (var note in _openNotes) Invoke(value, note);
        }
        remove
        {
            lock (_logGate) _log -= value;
        }
    }

    /// <summary>
    /// The byte source's health, forwarded when it implements <see cref="ISourceHealth"/> (never raised otherwise).
    /// Raised on a background thread (the one doing the network I/O), not the caller's; handlers must be quick and
    /// thread-safe, and exceptions they throw are swallowed. A Retrying can be followed at once by Failed. Nothing is
    /// raised after <see cref="Dispose"/>. States before anyone could subscribe are not replayed: read <see cref="SourceState"/>.
    /// </summary>
    public event Action<SourceState>? SourceStateChanged
    {
        add { lock (_logGate) _sourceStateChanged += value; }
        remove { lock (_logGate) _sourceStateChanged -= value; }
    }

    /// <summary>The latest source state (Streaming until the source says otherwise).</summary>
    public SourceState SourceState => Volatile.Read(ref _sourceState);

    /// <summary>
    /// Raised on the pump thread when the demuxer stops delivering on its own: <see cref="EndReason.EndOfMedia"/> once
    /// per run to the end (a seek after the end plays on, and a later end raises it again), or
    /// <see cref="EndReason.SourceFailed"/> with the one-line cause (terminal: at most once, and nothing after it). Not
    /// raised when <see cref="Dispose"/> stops playback first (<see cref="EndedWith"/> then stays null), and not
    /// replayed to late subscribers: read <see cref="EndedWith"/> after subscribing. Handlers must be quick;
    /// exceptions they throw are swallowed.
    /// <para>
    /// EndOfMedia means the demuxer finished, which can be seconds before the queued samples finish playing: "finished"
    /// UI must use the player's MediaEnded. SourceFailed is what drives the error line.
    /// </para>
    /// </summary>
    public event Action<EndReason, string?>? Ended
    {
        add { lock (_logGate) _ended += value; }
        remove { lock (_logGate) _ended -= value; }
    }

    /// <summary>
    /// Raised once per real seek (never for the initial start or a resume), right after the actual start was reported to
    /// Media Foundation, with the requested target (clamped to [0, Duration - 1 s]) and the actual start, both on
    /// Media Foundation's 0-based timeline. Raised on a background thread; handlers must be quick, and exceptions they
    /// throw are swallowed.
    /// </summary>
    public event Action<TimeSpan, TimeSpan>? SeekLanded
    {
        add { lock (_logGate) _seekLanded += value; }
        remove { lock (_logGate) _seekLanded -= value; }
    }

    /// <summary>
    /// Raised instead of <see cref="SeekLanded"/> when a seek's Starting request failed: its start was never reported (the
    /// deferral is completed anyway, so Media Foundation goes on from the requested position). Raised at most once per seek,
    /// with the requested position on Media Foundation's timeline, on a Media Foundation or background thread; handlers must
    /// be quick, and exceptions they throw are swallowed. Every real seek raises exactly one of SeekLanded and SeekFailed.
    /// </summary>
    public event Action<TimeSpan>? SeekFailed
    {
        add { lock (_logGate) _seekFailed += value; }
        remove { lock (_logGate) _seekFailed -= value; }
    }

    /// <summary>
    /// Raised with true when a sample request starts waiting on the pump (Media Foundation is asking and nothing is queued: the
    /// picture or sound would run dry) and with false when none is waiting any more. Only transitions are raised, on a background
    /// thread, in order; every short wait counts, so the consumer applies its own threshold (PlaybackStatus: 1 s). Handlers must
    /// be quick and thread-safe; exceptions they throw are swallowed. Nothing is raised after <see cref="Dispose"/>.
    /// </summary>
    public event Action<bool>? StarvationChanged
    {
        add { lock (_logGate) _starvationChanged += value; }
        remove { lock (_logGate) _starvationChanged -= value; }
    }

    /// <summary>True while at least one sample request is waiting on the pump.</summary>
    public bool IsStarved { get { lock (_starveGate) return _waiting > 0; } }

    /// <summary>How the source ended on its own (the latest end), or null while running, after a seek, or if it was disposed first.</summary>
    public EndReason? EndedWith => _pump.EndedWith;

    /// <summary>For <see cref="EndReason.SourceFailed"/>, the one-line cause; else null.</summary>
    public string? EndDetail => _pump.EndDetail;

    /// <summary>
    /// Where playback starts: the earliest first timestamp of the played streams (MPEG-TS files start well after 0),
    /// else the container's, else 0. Media Foundation's timeline is the streams' timestamps minus this, so the playback
    /// position is 0 at the first sample and runs to <c>Mss.Duration</c> (the content's length) whether or not the
    /// source can seek. (M1 reported this as the actual start instead, which only gives 0-based positions while
    /// <c>CanSeek</c> is false; with seeking on, Media Foundation reports raw positions then.) The first Starting
    /// request, when it asks for 0 or nothing, reports this start (0 on that timeline) without seeking, which also spares
    /// a network Matroska file the Cues fetch a seek costs. The pump, the demuxer and the test seams use raw timestamps.
    /// </summary>
    internal TimeSpan StartPosition { get; }

    /// <summary>Completes when the pump thread has stopped and freed the demuxer and decoder.</summary>
    internal Task PumpExited => _pump.Exited;

    /// <summary>Test hook: see <see cref="PacketPump.IsIdle"/>.</summary>
    internal bool IsPumpIdle => _pump.IsIdle;

    /// <summary>Test hook: the samples the pump has queued for a played stream and not yet handed out.</summary>
    internal int QueuedSamples(int streamIndex) => _pump.QueuedCount(streamIndex);

    /// <summary>Samples handed to Media Foundation so far (diagnostics and tests).</summary>
    internal int VideoSamplesServed => Volatile.Read(ref _videoSamplesServed);

    internal int AudioSamplesServed => Volatile.Read(ref _audioSamplesServed);

    /// <summary>The timestamp (the stream's) of the latest audio sample handed to Media Foundation, or null before the first.</summary>
    internal TimeSpan? LastAudioTimestampServed =>
        Interlocked.Read(ref _lastAudioTimestampTicks) is var t and >= 0 ? TimeSpan.FromTicks(t) : null;

    /// <summary>
    /// A sample as handed to Media Foundation (for the test seam): the streams' timestamps, and
    /// <paramref name="MediaTimestamp"/>, the time the Media Foundation sample itself carries (its 0-based timeline).
    /// </summary>
    internal readonly record struct ServedSample(
        int Stream, TimeSpan Timestamp, TimeSpan? DecodeTimestamp, TimeSpan Duration, bool IsKeyframe, TimeSpan MediaTimestamp = default);

    /// <summary>Test seam: called for each sample handed to Media Foundation (with the streams' timestamps), right after it is handed over.</summary>
    internal Action<ServedSample>? SampleServed
    {
        get => Volatile.Read(ref _sampleServed);
        set => Volatile.Write(ref _sampleServed, value);
    }

    /// <summary>
    /// Test seam: called with the actual start a seek reported (in the streams' timestamps, as the samples in
    /// <see cref="SampleServed"/>), after <c>SetActualStartPosition</c> and before any sample of the new position is served.
    /// </summary>
    internal Action<TimeSpan>? StartReported
    {
        get => Volatile.Read(ref _startReported);
        set => Volatile.Write(ref _startReported, value);
    }

    /// <summary>
    /// Opens the container, picks the streams and starts reading ahead. Takes ownership of <paramref name="source"/>:
    /// it is disposed with this object, or before <see cref="Open"/> throws.
    /// Throws <see cref="UnsupportedMediaException"/> for a video codec Windows can't be handed, or a file with
    /// nothing playable (no video or audio, or only audio FFmpeg can't decode); source and container errors propagate
    /// as they are. Audio FFmpeg can't decode next to playable video is dropped (logged): the video plays alone.
    /// </summary>
    public static MarqueeSource Open(IByteSource source, PlaybackEnvironment env) =>
        Open(source, env, audio => new PcmDecoder(audio));

    /// <summary>
    /// <see cref="Open(IByteSource, PlaybackEnvironment)"/> with the PCM decoder factory and the pump's overflow budget
    /// and ceiling replaceable, for tests (a small clip needs a small budget to reproduce what 64 MB does to a large one).
    /// </summary>
    internal static MarqueeSource Open(
        IByteSource source, PlaybackEnvironment env, Func<StreamInfo, PcmDecoder> createPcmDecoder,
        long overflowLimitBytes = PacketPump.DefaultOverflowLimitBytes,
        long overflowCeilingBytes = PacketPump.DefaultOverflowCeilingBytes)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(env);
        ArgumentNullException.ThrowIfNull(createPcmDecoder);

        MediaDemuxer? demuxer = null;
        PcmDecoder? pcm = null;
        try
        {
            demuxer = MediaDemuxer.Open(source);
            var streams = demuxer.Streams;
            var video = streams.FirstOrDefault(s => s.Kind == StreamKind.Video && !s.IsAttachedPicture);
            var audio = streams.FirstOrDefault(s => s.Kind == StreamKind.Audio && s.IsDefault)
                ?? streams.FirstOrDefault(s => s.Kind == StreamKind.Audio);
            if (video is null && audio is null)
                throw new UnsupportedMediaException("The file has no video or audio stream.");

            var plan = video is null ? null : VideoFormatBuilder.Build(video, env.DolbyVisionInstalled);

            var notes = new List<string>();
            AudioEncodingProperties? audioProperties = null;
            if (audio is not null)
            {
                switch (AudioRouter.Decide(audio, env.DolbyDecoderPresent))
                {
                    case AudioRoute.Compressed compressed:
                        audioProperties = compressed.Properties;
                        break;
                    default:
                        try
                        {
                            pcm = createPcmDecoder(audio);
                            audioProperties = pcm.OutputProperties;
                        }
                        catch (Exception ex) when (ex is NotSupportedException or InvalidDataException)
                        {
                            if (video is null)
                                throw new UnsupportedMediaException(
                                    $"Audio codec '{audio.CodecName}' can't be decoded and there is no video: {ex.Message}");
                            notes.Add($"audio stream {audio.Index} ({audio.CodecName}) can't be decoded, playing video only: {ex.Message}");
                            audio = null; // not a lane, so SetActiveStreams discards it
                        }
                        break;
                }
            }

            return new MarqueeSource(source, demuxer, video, plan, audio, audioProperties, pcm, notes, overflowLimitBytes, overflowCeilingBytes);
        }
        catch
        {
            pcm?.Dispose();
            demuxer?.Dispose();
            source.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Stops the pump, ends any pending sample request with a null sample, and disposes the source (which aborts a
    /// blocked read). The pump thread then frees the demuxer and decoder; this waits briefly for it.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_health is not null) _health.StateChanged -= OnSourceState;
        _pump.Dispose();
        try
        {
            _source.Dispose();
        }
        catch (Exception ex)
        {
            RaiseLog($"disposing the source failed: {ex.GetType().Name}: {ex.Message}");
        }
        _pump.Exited.Wait(PumpExitWait);
    }

    private void OnSourceState(SourceState state)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        Volatile.Write(ref _sourceState, state);
        Action<SourceState>? handlers;
        lock (_logGate) handlers = _sourceStateChanged;
        if (handlers is null) return;
        foreach (Action<SourceState> handler in handlers.GetInvocationList())
        {
            try { handler(state); }
            catch { /* a subscriber must not break the network thread */ }
        }
    }

    private void RaiseSeekFailed(TimeSpan requested)
    {
        Action<TimeSpan>? handlers;
        lock (_logGate) handlers = _seekFailed;
        if (handlers is null) return;
        foreach (Action<TimeSpan> handler in handlers.GetInvocationList())
        {
            try { handler(requested); }
            catch { /* a subscriber must not break the start request */ }
        }
    }

    private void RaiseSeekLanded(TimeSpan target, TimeSpan actual)
    {
        Action<TimeSpan, TimeSpan>? handlers;
        lock (_logGate) handlers = _seekLanded;
        if (handlers is null) return;
        foreach (Action<TimeSpan, TimeSpan> handler in handlers.GetInvocationList())
        {
            try { handler(target, actual); }
            catch { /* a subscriber must not break the seek */ }
        }
    }

    private void AdjustWaiting(int delta)
    {
        lock (_starveGate)
        {
            _waiting += delta;
            bool transition = delta > 0 ? _waiting == 1 : _waiting == 0;
            if (!transition || Volatile.Read(ref _disposed) != 0) return;
            Action<bool>? handlers;
            lock (_logGate) handlers = _starvationChanged;
            if (handlers is null) return;
            // Raised under the gate so the true/false order is the order of the transitions.
            foreach (Action<bool> handler in handlers.GetInvocationList())
            {
                try { handler(_waiting > 0); }
                catch { /* a subscriber must not break serving */ }
            }
        }
    }

    private void RaiseEnded(EndReason reason, string? detail)
    {
        if (Volatile.Read(ref _disposed) != 0) return; // the pump raises it once per run to the end
        Action<EndReason, string?>? handlers;
        lock (_logGate) handlers = _ended;
        if (handlers is null) return;
        foreach (Action<EndReason, string?> handler in handlers.GetInvocationList())
        {
            try { handler(reason, detail); }
            catch { /* a subscriber must not break the pump thread */ }
        }
    }

    private static PumpSample Compressed(DemuxPacket p, byte[] data, bool isKeyframe, DtsPolicy dts) =>
        new(data, p.Timestamp, dts.Resolve(p.DecodeTimestamp, p.Timestamp), p.Duration, isKeyframe);

    /// <summary>
    /// Decode timestamps are never mixed within a stream. If the first packet has no container DTS (MKV has none),
    /// the stream never gets one and Media Foundation reorders by presentation time. Otherwise every sample gets one:
    /// the first real DTS (after opening or a seek) is taken as it is, even if negative; a later missing DTS repeats
    /// the previous (so decode times stay non-decreasing; logged once), and a DTS that goes backwards is held at the
    /// previous value (logged once). Used from the pump thread only.
    /// </summary>
    internal sealed class DtsPolicy(Action<string> log)
    {
        private bool _decided, _useDts, _loggedMissing, _loggedBackward;
        private TimeSpan? _last;

        /// <summary>After a seek: decode times start afresh (whether the stream has them does not change).</summary>
        public void Reset() => _last = null;

        public TimeSpan? Resolve(TimeSpan? dts, TimeSpan pts)
        {
            if (!_decided)
            {
                _decided = true;
                _useDts = dts is not null;
            }
            if (!_useDts) return null;
            if (dts is not { } d)
            {
                if (!_loggedMissing)
                {
                    _loggedMissing = true;
                    log("a packet had no decode timestamp in a stream that has them; repeating the previous one");
                }
                return _last ??= pts; // nothing to repeat right after a seek: its presentation time is the best guess
            }
            if (_last is { } last && d < last)
            {
                if (!_loggedBackward)
                {
                    _loggedBackward = true;
                    log($"a decode timestamp went backwards ({d} after {last}); holding the previous one");
                }
                return last;
            }
            _last = d;
            return d;
        }
    }

    /// <summary>
    /// Cuts an interleaved 32-bit float PCM sample so it starts at <paramref name="start"/>: the frames before it are
    /// dropped and the timestamp and duration follow. Null when nothing is left.
    /// </summary>
    internal static PumpSample? TrimPcm(PumpSample sample, TimeSpan start, int channels, int sampleRate)
    {
        if (start <= sample.Timestamp) return sample;
        int frameBytes = channels * sizeof(float);
        if (frameBytes <= 0 || sampleRate <= 0) return sample;
        int frames = sample.Data.Length / frameBytes;
        long skip = (long)Math.Round((double)(start - sample.Timestamp).Ticks * sampleRate / TimeSpan.TicksPerSecond);
        if (skip <= 0) return sample;
        if (skip >= frames) return null;
        int kept = frames - (int)skip;
        return sample with
        {
            Data = sample.Data.AsSpan((int)skip * frameBytes, kept * frameBytes).ToArray(),
            Timestamp = sample.Timestamp + TimeSpan.FromTicks(skip * TimeSpan.TicksPerSecond / sampleRate),
            Duration = TimeSpan.FromTicks(kept * TimeSpan.TicksPerSecond / sampleRate),
        };
    }

    /// <summary>
    /// Called from the constructor before the pump starts, and reads only values the demuxer computed at Open.
    /// Clamped at 0 (MP4 audio priming can give a slightly negative start).
    /// </summary>
    private static TimeSpan FirstTimestamp(MediaDemuxer demuxer, StreamInfo? video, StreamInfo? audio)
    {
        TimeSpan? first = null;
        foreach (var s in new[] { video, audio })
        {
            if (s?.StartTime is { } t && (first is null || t < first)) first = t;
        }
        first ??= demuxer.StartTime;
        return first is { } value && value > TimeSpan.Zero ? value : TimeSpan.Zero;
    }

    /// <summary>
    /// Starting requests:
    /// <list type="bullet">
    /// <item>the first, for 0 or no position (playback beginning): reports the container start, <see cref="StartPosition"/>
    /// (0 on Media Foundation's timeline);</item>
    /// <item>no position (a resume after a pause): reports nothing, so playback carries on where it was;</item>
    /// <item>a position (a seek, when <c>CanSeek</c>): takes a deferral, clamps the target to [0, Duration − 1 s] (so a
    /// seek to or past the end still shows something), seeks through the pump, reports the actual start and completes
    /// the deferral.</item>
    /// </list>
    /// </summary>
    private void OnStarting(MediaStreamSource sender, MediaStreamSourceStartingEventArgs args)
    {
        MediaStreamSourceStartingRequestDeferral? deferral = null;
        TaskCompletionSource? reported = null;
        TimeSpan requestedSeek = default;
        bool waiting = false, handedOff = false;
        try
        {
            var request = args.Request;
            var requested = request.StartPosition;
            bool first = Interlocked.Exchange(ref _started, 1) == 0;
            if (first && (requested is null || requested.Value <= TimeSpan.Zero || !_canSeek))
            {
                request.SetActualStartPosition(TimeSpan.Zero); // StartPosition, on Media Foundation's timeline
                return;
            }
            if (requested is not { } position) return; // a resume
            if (!_canSeek) return;

            requestedSeek = position;
            deferral = request.GetDeferral();
            var target = ClampSeekTarget(position) + StartPosition; // in the streams' timestamps
            reported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            // Media Foundation asks for no samples while this deferral is open: a seek stuck behind the network is starvation too.
            AdjustWaiting(+1);
            waiting = true;
            Task<TimeSpan> seek;
            lock (_serveGate)
            {
                // From the generation bump on nothing older is served, and the new generation waits for `reported`.
                _startReportedTask = reported.Task;
                seek = _pump.SeekAsync(target);
            }
            handedOff = true; // ReportStartAsync releases all three from here on
            _ = ReportStartAsync(request, deferral, target, seek, reported);
        }
        catch (Exception ex)
        {
            RaiseLog($"start request failed: 0x{ex.HResult:X8} {ex.Message}");
            if (!handedOff)
            {
                // Never leave the samples waiting on a start that is never reported, nor Media Foundation on the deferral.
                reported?.TrySetResult();
                if (waiting) AdjustWaiting(-1);
                try { deferral?.Complete(); } catch { /* the source was closed meanwhile */ }
                if (deferral is not null) RaiseSeekFailed(requestedSeek); // a seek: its start will never be reported
            }
        }
    }

    /// <summary>Clamps a requested position (Media Foundation's timeline) to [0, Duration − 1 s].</summary>
    internal TimeSpan ClampSeekTarget(TimeSpan requested)
    {
        var last = _duration - TimeSpan.FromSeconds(1);
        if (last < TimeSpan.Zero) last = TimeSpan.Zero;
        return requested < TimeSpan.Zero ? TimeSpan.Zero : requested > last ? last : requested;
    }

    /// <summary>Waits for the pump's actual start and reports it; never throws (it runs unobserved).</summary>
    private async Task ReportStartAsync(
        MediaStreamSourceStartingRequest request, MediaStreamSourceStartingRequestDeferral deferral, TimeSpan target,
        Task<TimeSpan> seek, TaskCompletionSource reported)
    {
        bool landed = false;
        try
        {
            var actual = await seek.ConfigureAwait(false); // never faults (PacketPump.SeekAsync)
            var onTimeline = actual - StartPosition;
            request.SetActualStartPosition(onTimeline < TimeSpan.Zero ? TimeSpan.Zero : onTimeline);
            RaiseLog($"seek to {target}: starting at {actual}");
            Volatile.Read(ref _startReported)?.Invoke(actual);
            landed = true;
            RaiseSeekLanded(target - StartPosition, onTimeline < TimeSpan.Zero ? TimeSpan.Zero : onTimeline);
        }
        catch (Exception ex)
        {
            RaiseLog($"seek to {target}: reporting the start failed: 0x{ex.HResult:X8} {ex.Message}");
        }
        finally
        {
            reported.TrySetResult();
            AdjustWaiting(-1);
            try { deferral.Complete(); } catch { /* the source was closed meanwhile */ }
            if (!landed) RaiseSeekFailed(target - StartPosition);
        }
    }

    private void OnClosed(MediaStreamSource sender, MediaStreamSourceClosedEventArgs args)
    {
        try
        {
            RaiseLog($"media stream source closed: {args.Request.Reason}");
        }
        catch
        {
            // Diagnostics only.
        }
    }

    private void OnSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
    {
        MediaStreamSourceSampleRequest request;
        MediaStreamSourceSampleRequestDeferral deferral;
        int generation = _pump.Generation; // the position this request is for: a seek moves the pump past it
        try
        {
            request = args.Request;
            deferral = request.GetDeferral();
        }
        catch (Exception ex)
        {
            RaiseLog($"sample request failed: 0x{ex.HResult:X8} {ex.Message}");
            return;
        }
        _ = ServeAsync(request, deferral, generation);
    }

    /// <summary>
    /// Answers one request from the pump's queue; never throws (it runs unobserved). A request made before a seek
    /// (<paramref name="generation"/> older than the pump's) is answered with no sample and takes none: Media Foundation
    /// has dropped it and asks again for the new position, and a sample handed to it (the keyframe the new position
    /// starts from) would be lost. A sample of a seek's generation waits until that seek's start has been reported.
    /// </summary>
    private async Task ServeAsync(
        MediaStreamSourceSampleRequest request, MediaStreamSourceSampleRequestDeferral deferral, int generation)
    {
        try
        {
            bool isVideo = request.StreamDescriptor is VideoStreamDescriptor;
            var stream = isVideo ? Video : Audio;
            bool answered = false, stale = false;
            while (stream is not null && !answered && !stale)
            {
                var readTask = _pump.ReadAsync(stream.Index, generation);
                bool waiting = !readTask.IsCompleted; // a sample already queued is not starvation
                if (waiting) AdjustWaiting(+1);
                PumpRead read;
                try { read = await readTask.ConfigureAwait(false); }
                finally { if (waiting) AdjustWaiting(-1); }
                stale = read.Stale;
                if (read.Sample is not { } sample) break; // stale, or the stream ended
                MediaStreamSample converted;
                TimeSpan mediaTime;
                try
                {
                    converted = ToMediaSample(sample, isVideo);
                    mediaTime = converted.Timestamp;
                }
                catch (Exception ex)
                {
                    // A null sample would end this stream for Media Foundation: skip this one and serve the next.
                    RaiseLog($"skipped a sample on stream {stream.Index} at {sample.Timestamp}: " +
                        $"{ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}");
                    continue;
                }

                while (true)
                {
                    Task startReported;
                    lock (_serveGate)
                    {
                        // The sample is of the request's generation; a seek since then makes both stale.
                        if (sample.Generation != _pump.Generation)
                        {
                            stale = true;
                            break;
                        }
                        startReported = _startReportedTask;
                        if (startReported.IsCompleted)
                        {
                            request.Sample = converted;
                            answered = true;
                            break;
                        }
                    }
                    await startReported.ConfigureAwait(false); // then check the generation again
                }
                if (!answered) continue;

                Volatile.Read(ref _sampleServed)?.Invoke(new ServedSample(
                    stream.Index, sample.Timestamp, sample.DecodeTimestamp, sample.Duration, sample.IsKeyframe, mediaTime));
                if (isVideo) Interlocked.Increment(ref _videoSamplesServed);
                else
                {
                    Interlocked.Increment(ref _audioSamplesServed);
                    Interlocked.Exchange(ref _lastAudioTimestampTicks, sample.Timestamp.Ticks);
                }
            }
            if (stale) RaiseLog($"a stream {stream!.Index} request from before a seek was answered with no sample");
            if (!answered) request.Sample = null; // the stream ended, or the request is stale
        }
        catch (Exception ex)
        {
            RaiseLog($"sample request failed: {ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}");
            try { request.Sample = null; } catch { /* the request is already gone */ }
        }
        finally
        {
            try { deferral.Complete(); } catch { /* the source was closed meanwhile */ }
        }
    }

    /// <summary>A Media Foundation sample, on its timeline: the streams' timestamps minus <see cref="StartPosition"/>.</summary>
    private MediaStreamSample ToMediaSample(PumpSample s, bool isVideo)
    {
        var sample = MediaStreamSample.CreateFromBuffer(s.Data.AsBuffer(), s.Timestamp - StartPosition);
        sample.KeyFrame = s.IsKeyframe;
        if (s.DecodeTimestamp is { } dts) sample.DecodeTimestamp = dts - StartPosition;
        var duration = s.Duration > TimeSpan.Zero ? s.Duration : isVideo ? _frameDuration : TimeSpan.Zero;
        if (duration > TimeSpan.Zero) sample.Duration = duration;
        return sample;
    }

    private void RaiseLog(string message) => Invoke(Volatile.Read(ref _log), message);

    private static void Invoke(Action<string>? handler, string message)
    {
        try
        {
            handler?.Invoke(message);
        }
        catch
        {
            // A throwing subscriber must not break playback.
        }
    }
}
