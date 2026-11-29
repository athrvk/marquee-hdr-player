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
/// off in the demuxer. No seeking (<c>CanSeek = false</c>). A source failure is logged and ends every stream, so
/// playback ends (null samples) rather than hanging. A bad packet is logged and skipped.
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
    private int _endedRaised;
    private int _started;
    private int _videoSamplesServed;
    private int _audioSamplesServed;
    private long _lastAudioTimestampTicks = -1;
    private Action<int, TimeSpan, TimeSpan?>? _sampleServed;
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
        if (video is not null && plan is not null)
        {
            var videoDts = new DtsPolicy(RaiseLog);
            lanes.Add(new PumpStream(video.Index, VideoQueueCapacity, p => [Compressed(p, plan.ToSample(p), p.IsKeyframe, videoDts)]));
            descriptors.Add(new VideoStreamDescriptor(plan.Properties));
            var rate = plan.Properties.FrameRate;
            _frameDuration = rate.Numerator > 0 && rate.Denominator > 0
                ? TimeSpan.FromTicks(TimeSpan.TicksPerSecond * rate.Denominator / rate.Numerator)
                : TimeSpan.Zero;
        }
        if (audio is not null && audioProperties is not null)
        {
            var audioDts = new DtsPolicy(RaiseLog);
            Func<DemuxPacket, IEnumerable<PumpSample>> convert = pcm is null
                ? p => [Compressed(p, p.Data, isKeyframe: true, audioDts)]
                : p => pcm.Decode(p).Select(f => new PumpSample(f.Samples, f.Timestamp, null, f.Duration, true));
            lanes.Add(new PumpStream(audio.Index, AudioQueueCapacity, convert));
            descriptors.Add(new AudioStreamDescriptor(audioProperties));
        }

        demuxer.SetActiveStreams(lanes.Select(l => l.Index).ToHashSet());

        Mss = new MediaStreamSource(descriptors[0])
        {
            CanSeek = false,
            BufferTime = TimeSpan.FromSeconds(1),
        };
        if (demuxer.Duration > TimeSpan.Zero) Mss.Duration = demuxer.Duration;
        for (int i = 1; i < descriptors.Count; i++) Mss.AddStreamDescriptor(descriptors[i]);
        Mss.Starting += OnStarting;
        Mss.SampleRequested += OnSampleRequested;
        Mss.Closed += OnClosed;

        // The pump thread is the demuxer's (and decoder's) only user from here on, so it frees them when it stops.
        _pump = new PacketPump(demuxer.TryReadPacket, lanes, overflowLimitBytes, overflowCeilingBytes, log: RaiseLog, onExit: () =>
        {
            pcm?.Dispose();
            demuxer.Dispose();
        }, onEnded: RaiseEnded);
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
    /// Raised exactly once, on the pump thread, when the demuxer stops delivering on its own: <see cref="EndReason.EndOfMedia"/>,
    /// or <see cref="EndReason.SourceFailed"/> with the one-line cause. Not raised when <see cref="Dispose"/> stops
    /// playback first (<see cref="EndedWith"/> then stays null), and not replayed to late subscribers: read
    /// <see cref="EndedWith"/> after subscribing. Handlers must be quick; exceptions they throw are swallowed.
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

    /// <summary>How the source ended on its own, or null while running or if it was disposed first.</summary>
    public EndReason? EndedWith => _pump.EndedWith;

    /// <summary>For <see cref="EndReason.SourceFailed"/>, the one-line cause; else null.</summary>
    public string? EndDetail => _pump.EndDetail;

    /// <summary>
    /// Where playback starts: the earliest first timestamp of the played streams (MPEG-TS files start well after 0),
    /// else the container's, else 0. Reported as the actual start position on the first Starting request; Media
    /// Foundation then counts the playback position from it (0 at the first sample, matching <c>Mss.Duration</c>, the
    /// content's length), instead of from 0 in raw timestamps.
    /// </summary>
    internal TimeSpan StartPosition { get; }

    /// <summary>Completes when the pump thread has stopped and freed the demuxer and decoder.</summary>
    internal Task PumpExited => _pump.Exited;

    /// <summary>Samples handed to Media Foundation so far (diagnostics and tests).</summary>
    internal int VideoSamplesServed => Volatile.Read(ref _videoSamplesServed);

    internal int AudioSamplesServed => Volatile.Read(ref _audioSamplesServed);

    /// <summary>The timestamp of the latest audio sample handed to Media Foundation, or null before the first.</summary>
    internal TimeSpan? LastAudioTimestampServed =>
        Interlocked.Read(ref _lastAudioTimestampTicks) is var t and >= 0 ? TimeSpan.FromTicks(t) : null;

    /// <summary>Test seam: called with (stream index, presentation time, decode time) for each sample handed to Media Foundation.</summary>
    internal Action<int, TimeSpan, TimeSpan?>? SampleServed
    {
        get => Volatile.Read(ref _sampleServed);
        set => Volatile.Write(ref _sampleServed, value);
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

    private void RaiseEnded(EndReason reason, string? detail)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (Interlocked.Exchange(ref _endedRaised, 1) != 0) return;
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
        new(data, p.Timestamp, dts.Resolve(p.DecodeTimestamp), p.Duration, isKeyframe);

    /// <summary>
    /// Decode timestamps are never mixed within a stream. If the first packet has no container DTS (MKV has none),
    /// the stream never gets one and Media Foundation reorders by presentation time. Otherwise every sample gets one:
    /// a later missing DTS repeats the previous (so decode times stay non-decreasing; logged once), and a DTS that
    /// goes backwards is held at the previous value. Used from the pump thread only.
    /// </summary>
    private sealed class DtsPolicy(Action<string> log)
    {
        private bool _decided, _useDts, _logged;
        private TimeSpan _last;

        public TimeSpan? Resolve(TimeSpan? dts)
        {
            if (!_decided)
            {
                _decided = true;
                _useDts = dts is not null;
            }
            if (!_useDts) return null;
            if (dts is null && !_logged)
            {
                _logged = true;
                log("a packet had no decode timestamp in a stream that has them; repeating the previous one");
            }
            if (dts is { } d && d > _last) _last = d;
            return _last;
        }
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
    /// The first Starting request (playback beginning) gets <see cref="StartPosition"/>. Later ones are a resume after
    /// a pause; there is no seeking, so the position is left where Media Foundation has it.
    /// </summary>
    private void OnStarting(MediaStreamSource sender, MediaStreamSourceStartingEventArgs args)
    {
        try
        {
            if (Interlocked.Exchange(ref _started, 1) == 0)
                args.Request.SetActualStartPosition(StartPosition);
        }
        catch (Exception ex)
        {
            RaiseLog($"start request failed: 0x{ex.HResult:X8} {ex.Message}");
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
        _ = ServeAsync(request, deferral);
    }

    /// <summary>Answers one request from the pump's queue; never throws (it runs unobserved).</summary>
    private async Task ServeAsync(MediaStreamSourceSampleRequest request, MediaStreamSourceSampleRequestDeferral deferral)
    {
        try
        {
            bool isVideo = request.StreamDescriptor is VideoStreamDescriptor;
            var stream = isVideo ? Video : Audio;
            MediaStreamSample? converted = null;
            PumpSample? served = null;
            while (stream is not null && converted is null)
            {
                var sample = await _pump.ReadAsync(stream.Index).ConfigureAwait(false);
                if (sample is null) break; // the stream ended
                try
                {
                    converted = ToMediaSample(sample, isVideo);
                    served = sample;
                }
                catch (Exception ex)
                {
                    // A null sample would end this stream for Media Foundation: skip this one and serve the next.
                    RaiseLog($"skipped a sample on stream {stream.Index} at {sample.Timestamp}: " +
                        $"{ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}");
                }
            }
            request.Sample = converted;
            if (converted is not null)
            {
                Volatile.Read(ref _sampleServed)?.Invoke(stream!.Index, served!.Timestamp, served.DecodeTimestamp);
                if (isVideo) Interlocked.Increment(ref _videoSamplesServed);
                else
                {
                    Interlocked.Increment(ref _audioSamplesServed);
                    Interlocked.Exchange(ref _lastAudioTimestampTicks, converted.Timestamp.Ticks);
                }
            }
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

    private MediaStreamSample ToMediaSample(PumpSample s, bool isVideo)
    {
        var sample = MediaStreamSample.CreateFromBuffer(s.Data.AsBuffer(), s.Timestamp);
        sample.KeyFrame = s.IsKeyframe;
        if (s.DecodeTimestamp is { } dts) sample.DecodeTimestamp = dts;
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
