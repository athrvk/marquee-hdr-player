using System.Runtime.InteropServices.WindowsRuntime;
using Marquee.Core.Audio;
using Marquee.Core.Chapters;
using Marquee.Core.Demux;
using Marquee.Core.IO;
using Marquee.Core.Subtitles;
using Marquee.Core.Sync;
using Marquee.Core.Tracks;
using Marquee.Core.Video;
using AudioTrack = Marquee.Core.Tracks.AudioTrack;
using Windows.Media.Core;
using Windows.Media.MediaProperties;

namespace Marquee.Core.Playback;

/// <summary>
/// Plays an <see cref="IByteSource"/> through Windows: FFmpeg demuxes it, a <see cref="PacketPump"/> thread fills
/// per-stream queues, and a <see cref="MediaStreamSource"/> hands the samples to Media Foundation. Video goes
/// compressed (with Dolby Vision tags when available); audio goes compressed or is decoded to PCM by FFmpeg,
/// per <see cref="AudioRouter"/>.
/// <para>
/// It plays the first video stream and one audio track: at open the best by <see cref="TrackRanking.RankAudio"/> among
/// the playable ones (M3). Every playable audio track has its own descriptor (the one selected at open first), but the
/// pump has one audio lane, the selected track's. Every other stream is turned off in the demuxer. A source failure is logged
/// and ends every stream, so playback ends (null samples) rather than hanging. A bad packet is logged and skipped.
/// </para>
/// <para>
/// Subtitles: every listed subtitle track is read, whichever one the app shows, each through a pump sink lane (no queue, no
/// back-pressure) whose packets its decoder turns into cues on the pump thread, raised as <see cref="SubtitleCueReady"/>. A
/// text track (M3) gives text cues. A picture track (M8: PGS, VobSub) gives picture cues, which carry no pixels: each names
/// its event by id, and the event's images go into <see cref="Pictures"/> under that id before the cue is raised (a clear is
/// a cue with no images and no store entry). Each cue is raised once per playback; one read again after a seek back is
/// dropped, but a picture event read again still refills the store under its first id (the cap may have dropped it).
/// </para>
/// <para>
/// Switching audio (M3 recipe (b), docs/design/m3-audio-switch-spike.md): the app sets <c>AudioTracks.SelectedIndex</c> and Media
/// Foundation drives the rest. Starting #1 is an ordinary seek on the current lane; SwitchStreamsRequested records the new
/// track for the next seek (<see cref="SelectAudioForNextSeek"/>); Starting #2 is the seek that swaps the lane: the
/// selection changes under <c>_serveGate</c> with that seek's generation bump, and the pump applies the swap on its thread
/// inside the seek (<see cref="PacketPump.ReplaceAudioLaneOnNextSeek"/>). Both are ordinary seeks in every other way.
/// <see cref="AudioSwitched"/> follows once the swapping seek has landed. A request on an audio descriptor that isn't the
/// selected track's is answered with no sample (safe for a deselected descriptor, per the spike).
/// </para>
/// <para>
/// Seeking (<c>Mss.CanSeek</c> when the byte source can seek and the duration is known): a Starting request with a
/// position seeks through the pump (<see cref="PacketPump.SeekAsync"/>: the demuxer seek and decoder flushes run on
/// the pump thread, and a read stuck behind a network stall is interrupted) and reports the actual start, the
/// keyframe the video starts from. A sample from before a seek is never served, also not to a request that was
/// pending across it: samples carry their pump generation, checked under <c>_serveGate</c>, the lock the seek's
/// generation bump is taken under. A seek still waiting for its start can be retargeted (<see cref="TryRetargetSeek"/>,
/// M4): the same deferral then reports the new target's start, under the new generation.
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
    private Action<TimeSpan, TimeSpan, TimeSpan?>? _seekLanded;
    private Action<TimeSpan>? _seekFailed;
    private int _started;
    private int _videoSamplesServed;
    private int _audioSamplesServed;
    private long _lastAudioTimestampTicks; // valid once _audioServed is 1 (a served time can be negative)
    private int _audioServed;
    private Action<ServedSample>? _sampleServed;
    private Action<TimeSpan>? _startReported;
    private readonly bool _canSeek;

    // False until the first demuxer seek has returned, for a container that reads its index then (Matroska's Cues at the
    // tail): interrupting that seek can lose the index for the session, so no retarget interrupts it. Written once, false
    // to true, on the pump thread; read anywhere.
    private volatile bool _indexReady;
    private readonly TimeSpan _duration;

    // Pairs the pump generation check with serving a sample, and a seek's generation bump with it (see the class notes).
    private readonly object _serveGate = new();

    // Completes when the latest seek's start was reported: samples of the new generation wait for it, so none is
    // served before Media Foundation has the start position. Guarded by _serveGate.
    private Task _startReportedTask = Task.CompletedTask;

    // The newest reported start (in the streams' timestamps) with its pump generation, for the sync log line (M9): written
    // before that seek's samples may be served. Guarded by _serveGate.
    private (int Generation, TimeSpan Start) _reportedStart;

    // The sync log line (M9): the newest generation whose first audio sample was served, and the offset last logged.
    private readonly object _syncLogGate = new();
    private int _syncLogGeneration = -1;  // guarded by _syncLogGate
    private TimeSpan _syncLoggedOffset;   // guarded by _syncLogGate

    /// <summary>
    /// A seek whose Starting deferral is open: the target (in the streams' timestamps) and pump generation its report uses,
    /// which <see cref="TryRetargetSeek"/> moves, and whether its start has been taken for the report. All fields are
    /// guarded by <c>_serveGate</c>.
    /// </summary>
    private sealed class OpenSeek(TimeSpan target, int generation, bool switches)
    {
        public TimeSpan Target = target;
        public int Generation = generation;
        public readonly bool Switches = switches; // a switch's seek (Starting #2): never retargeted
        public bool Reported;
    }

    // The latest seek whose Starting deferral is open, until its start is taken for the report. Guarded by _serveGate.
    private OpenSeek? _openSeek;
    private readonly IReadOnlyList<string> _openNotes;
    private readonly object _logGate = new();
    private Action<string>? _log;

    /// <summary>
    /// A playable audio track as <see cref="Open"/> prepared it: how it is routed and, for PCM, its decoder (created at
    /// Open, then used and freed by the pump thread only).
    /// </summary>
    private sealed record AudioOption(
        AudioTrack Track, StreamInfo Stream, AudioRoute Route, AudioEncodingProperties Properties, PcmDecoder? Pcm);

    /// <summary>
    /// A playable audio track with its descriptor and the pump stream it plays as when selected (its conversion, trim and
    /// decode-time policy; the pump plays one at a time in its single audio lane).
    /// </summary>
    private sealed record AudioEntry(AudioOption Option, AudioStreamDescriptor Descriptor, PumpStream Lane, DtsPolicy Dts);

    /// <summary>The selected audio track and its stream, swapped as one reference so the pair is never mixed.</summary>
    private sealed record AudioSelection(AudioTrack Track, StreamInfo Stream);

    /// <summary>What a descriptor stands for: the video stream, or an audio track (by stream index).</summary>
    private readonly record struct DescribedStream(bool IsVideo, int StreamIndex);

    // The live audio lane's track: written under _serveGate together with the generation bump of the seek that swaps it.
    private AudioSelection? _selection;

    // Every playable audio track, in descriptor order (ranked, the one selected at open first). Read-only after construction.
    private readonly IReadOnlyList<AudioEntry> _audioEntries;
    private readonly Dictionary<int, int> _audioDescriptorIndex = [];
    private readonly Dictionary<int, AudioEntry> _audioByStream = [];

    // The pump's audio lane is keyed by the stream it was created with, whatever it plays after a switch.
    private readonly int _audioLaneKey = -1;

    // Guarded by _serveGate: the track SwitchStreamsRequested recorded, for the next seek (Starting #2) to swap in.
    private AudioEntry? _pendingSwitch;

    // Pump thread only: the track the audio lane plays, whose decoder a seek flushes.
    private AudioEntry? _pumpAudio;

    private Action<AudioTrack>? _audioSwitched;
    private Action<ReportedStart>? _seekReported;

    // Subtitles: one decoder per listed track (text since M3, picture since M8), created at Open, then used (and freed) by the
    // pump thread only.
    private readonly IReadOnlyList<SubtitleDecoder> _subtitleDecoders;
    private readonly IReadOnlyList<PictureSubtitleDecoder> _pictureDecoders;

    /// <summary>
    /// What a cue is raised once per: its track, its start (the 0-based timeline, before any clamp) and its text for a text cue;
    /// for a picture cue no text, and whether it is a clear.
    /// </summary>
    private readonly record struct CueKey(int Stream, TimeSpan Start, string? Text, bool Clear);

    // Serialises raising, replaying and subscribing to SubtitleCueReady; guards the three below and the handler. The keys map
    // to the picture id (0 for a text cue). The history holds cues only, never pixels.
    private readonly object _cueGate = new();
    private readonly Dictionary<CueKey, long> _cueKeys = [];
    private long _nextPictureId;
    private readonly List<SubtitleCue> _cueHistory = [];
    private Action<SubtitleCue>? _subtitleCueReady;
    private Action<DecodedCue>? _subtitleCueDecoded;

    // Keyed by the descriptor's Name, set uniquely at construction: a request's StreamDescriptor comes back through the
    // WinRT projection and need not be the object that was added (the M3 spike matched descriptors by name too).
    private readonly Dictionary<string, DescribedStream> _describedStreams = new(StringComparer.Ordinal);
    private const string VideoDescriptorName = "video";

    private static string AudioDescriptorName(int streamIndex) => $"audio {streamIndex}";

    private MarqueeSource(
        IByteSource source, MediaDemuxer demuxer, StreamInfo? video, VideoPlan? plan, TrackCatalog tracks,
        IReadOnlyList<AudioOption> audio, IReadOnlyList<SubtitleDecoder> subtitles, IReadOnlyList<PictureSubtitleDecoder> pictures,
        IReadOnlyList<string> openNotes, long overflowLimitBytes, long overflowCeilingBytes, long pictureStoreCapBytes,
        TimeSpan audioOffset)
    {
        _source = source;
        _subtitleDecoders = subtitles;
        _pictureDecoders = pictures;
        Pictures = new ImageStore(pictureStoreCapBytes, RaiseLog); // before the pump starts: its sinks fill it
        if (source is ISourceHealth health)
        {
            _health = health;
            health.StateChanged += OnSourceState;
        }
        _offsetIgnoredLogged = openNotes.Contains(PacketPump.OffsetIgnored) ? 1 : 0; // noted at open: never again
        Video = video;
        Tracks = tracks;
        _subtitleCodecs = demuxer.Streams
            .Where(s => s.Kind == StreamKind.Subtitle && !string.IsNullOrEmpty(s.CodecName))
            .ToDictionary(s => s.Index, s => s.CodecName);
        DvCodecString = plan?.DvCodecString;
        DvLayersDropped = plan is not null && video?.Dovi is { Profile: 7 }; // as VideoFormatBuilder decides the drop
        var selected = audio.Count > 0 ? audio[0] : null;
        _selection = selected is null ? null : new AudioSelection(selected.Track, selected.Stream);
        StartPosition = FirstTimestamp(demuxer, video, selected?.Stream);
        _reportedStart = (0, StartPosition); // the first Starting reports it without a seek
        Chapters = ChapterList.From(demuxer.Chapters, StartPosition, demuxer.Duration);
        _openNotes = [.. openNotes, ChaptersNote(Chapters)];
        CanSyncAudio = video is not null && audio.Count > 0;

        var lanes = new List<PumpStream>();
        var descriptors = new List<IMediaStreamDescriptor>();
        DtsPolicy? videoDts = null;
        if (video is not null && plan is not null)
        {
            var dts = videoDts = new DtsPolicy(RaiseLog);
            lanes.Add(new PumpStream(video.Index, VideoQueueCapacity, p => [Compressed(p, plan.ToSample(p), p.IsKeyframe, dts)])
            {
                IsVideo = true,
            });
            descriptors.Add(new VideoStreamDescriptor(plan.Properties) { Name = VideoDescriptorName });
            _describedStreams[VideoDescriptorName] = new DescribedStream(true, video.Index);
            var rate = plan.Properties.FrameRate;
            _frameDuration = rate.Numerator > 0 && rate.Denominator > 0
                ? TimeSpan.FromTicks(TimeSpan.TicksPerSecond * rate.Denominator / rate.Numerator)
                : TimeSpan.Zero;
        }
        // One descriptor per playable track, in ranked order: Media Foundation selects the first-added audio descriptor
        // at open (the M3 spike), and AudioTracks lists them in this order. Each track's pump stream is built now; the
        // pump's one audio lane starts with the selected track's (a switch swaps it), so the seek gate, lane ending,
        // overflow, EOF parking, idleness and starvation never see an idle lane.
        var entries = new List<AudioEntry>();
        foreach (var option in audio)
        {
            var name = AudioDescriptorName(option.Stream.Index);
            var descriptor = new AudioStreamDescriptor(option.Properties) { Name = name };
            _audioDescriptorIndex[option.Stream.Index] = entries.Count;
            _describedStreams[name] = new DescribedStream(false, option.Stream.Index);
            var entry = new AudioEntry(option, descriptor, AudioLane(option, out var dts), dts);
            _audioByStream[option.Stream.Index] = entry;
            entries.Add(entry);
            descriptors.Add(descriptor);
        }
        _audioEntries = entries;
        if (entries.Count > 0)
        {
            _pumpAudio = entries[0];
            _audioLaneKey = entries[0].Lane.Index;
            lanes.Add(entries[0].Lane);
        }
        // Every subtitle track is read, whichever one is shown: each is a sink lane (no queue, no back-pressure, never starving),
        // its packets decoded on the pump thread into cues, with the generation the pump checked them in.
        foreach (var decoder in subtitles)
            lanes.Add(PumpStream.ForSink(decoder.StreamIndex, (p, generation) => OnSubtitlePacket(decoder, p, generation)));
        foreach (var decoder in pictures)
            lanes.Add(PumpStream.ForSink(decoder.StreamIndex, (p, generation) => OnPictureSubtitlePacket(decoder, p, generation)));

        demuxer.SetActiveStreams(lanes.Select(l => l.Index).ToHashSet());

        ContainerTitle = demuxer.Title;
        _duration = demuxer.Duration;
        _canSeek = CanSeekWith(source, demuxer);
        _indexReady = !demuxer.LoadsIndexOnFirstSeek;
        Mss = new MediaStreamSource(descriptors[0])
        {
            CanSeek = _canSeek,
            BufferTime = TimeSpan.FromSeconds(1),
        };
        if (_duration > TimeSpan.Zero) Mss.Duration = _duration;
        for (int i = 1; i < descriptors.Count; i++) Mss.AddStreamDescriptor(descriptors[i]);
        Mss.Starting += OnStarting;
        Mss.SampleRequested += OnSampleRequested;
        Mss.SwitchStreamsRequested += OnSwitchStreamsRequested;
        Mss.Closed += OnClosed;

        // The pump thread is the demuxer's (and decoders') only user from here on, so it frees them when it stops, and it
        // runs the seek callback and the lane swap. A source that can't seek is never interrupted (it could never seek back
        // after one), and never switches.
        _pump = new PacketPump(
            demuxer.TryReadPacket, lanes, overflowLimitBytes, overflowCeilingBytes, log: RaiseLog,
            onExit: () =>
            {
                foreach (var entry in _audioEntries) entry.Option.Pcm?.Dispose();
                foreach (var decoder in _subtitleDecoders) decoder.Dispose();
                foreach (var decoder in _pictureDecoders) decoder.Dispose();
                demuxer.Dispose();
            },
            onEnded: RaiseEnded,
            seek: _canSeek
                ? target =>
                {
                    demuxer.Seek(target);
                    _indexReady = true; // the index (if this seek had to read it) is loaded: a retarget may interrupt now
                    _pumpAudio?.Option.Pcm?.Flush(); // the track the lane plays now (after a swap, the new one)
                    foreach (var decoder in _subtitleDecoders) decoder.Flush();
                    foreach (var decoder in _pictureDecoders) decoder.Flush();
                    videoDts?.Reset();
                    _pumpAudio?.Dts.Reset();
                }
                : null,
            interrupt: _canSeek ? source.InterruptRead : null,
            clearInterrupt: _canSeek ? source.ClearInterrupt : null,
            laneReplaced: lane =>
            {
                // Inside the swapping seek, before its demuxer seek and decoder flush (PacketPump's class notes).
                var entry = _audioByStream[lane.Index];
                _pumpAudio = entry;
                var active = new HashSet<int> { lane.Index };
                if (video is not null) active.Add(video.Index);
                foreach (var decoder in _subtitleDecoders) active.Add(decoder.StreamIndex); // the subtitles stay on
                foreach (var decoder in _pictureDecoders) active.Add(decoder.StreamIndex);
                demuxer.SetActiveStreams(active);
            },
            // M9: the stored audio offset is in effect from the first sample; the open cut keeps shifted audio at or after
            // the start (0 on the timeline). With nothing to sync, the pump gets none.
            audioOffset: CanSyncAudio ? audioOffset : TimeSpan.Zero,
            openAudioCut: StartPosition);
        _pump.Start();
    }

    /// <summary>
    /// Whether the audio offset (M9) applies to this item: it has video, to sync against, and a playable audio track. When
    /// false, <see cref="SetAudioOffset"/> changes nothing. Never changes.
    /// </summary>
    public bool CanSyncAudio { get; }

    /// <summary>
    /// Sets the audio offset wanted (positive: the sound later; negative: earlier). The next seek binds it: until then nothing
    /// served changes (see <see cref="PacketPump"/>'s class notes; the app issues a resync seek). Callable from any thread.
    /// False, changing nothing, when <see cref="CanSyncAudio"/> is false.
    /// </summary>
    public bool SetAudioOffset(TimeSpan wanted)
    {
        if (!CanSyncAudio)
        {
            // Without video, the line is written once per item: at open (a note) or at the first refused non-zero change.
            if (Video is null && wanted != TimeSpan.Zero && Interlocked.Exchange(ref _offsetIgnoredLogged, 1) == 0)
                RaiseLog(PacketPump.OffsetIgnored);
            return false;
        }
        _pump.SetAudioOffset(wanted);
        return true;
    }

    // 1 once "audio offset ignored: no video lane" was written for this item (at open, or by SetAudioOffset).
    private int _offsetIgnoredLogged;

    /// <summary>The audio offset wanted: the last <see cref="SetAudioOffset"/>, else the one opened with (0 when it can't sync).</summary>
    public TimeSpan AudioOffsetWanted => _pump.AudioOffsetWanted;

    /// <summary>The audio offset the current pump generation serves its audio with (see <see cref="SetAudioOffset"/>).</summary>
    public TimeSpan AudioOffsetInEffect => _pump.AudioOffsetInEffect;

    public MediaStreamSource Mss { get; }

    /// <summary>The video stream being played, or null for an audio-only file.</summary>
    public StreamInfo? Video { get; }

    /// <summary>
    /// The audio stream being played (the selected track's), or null when no audio plays. A switch changes it at the seek
    /// that swaps the lane (Starting #2), not when the selection is made.
    /// </summary>
    public StreamInfo? Audio => Volatile.Read(ref _selection)?.Stream;

    /// <summary>The selected audio track (as <see cref="Audio"/>), or null when no audio plays. Safe to read from any thread.</summary>
    public AudioTrack? SelectedAudio => Volatile.Read(ref _selection)?.Track;

    /// <summary>
    /// The Dolby Vision codec string the video was tagged with at <see cref="Open"/> (<c>dvhe.08…</c>, <c>dvhe.05…</c>), or
    /// null when it wasn't tagged as Dolby Vision. Never changes.
    /// </summary>
    public string? DvCodecString { get; }

    /// <summary>True for Dolby Vision profile 7, whose enhancement layer and RPU (NAL 62/63) are dropped. Never changes.</summary>
    public bool DvLayersDropped { get; }

    // Every subtitle stream's codec name (FFmpeg's: subrip, ass, webvtt, mov_text, hdmv_pgs_subtitle…), taken at construction.
    private readonly Dictionary<int, string> _subtitleCodecs;

    /// <summary>
    /// The codec name of subtitle stream <paramref name="streamIndex"/> as the demuxer reported it at <see cref="Open"/>
    /// (<c>subrip</c>, <c>ass</c>…), or null for an index that isn't a subtitle stream of this file. Never changes; safe to read
    /// from any thread.
    /// </summary>
    public string? SubtitleCodec(int streamIndex) => _subtitleCodecs.GetValueOrDefault(streamIndex);

    /// <summary>
    /// True when the selected audio track (<see cref="SelectedAudio"/>) goes to Windows compressed, false when FFmpeg decodes
    /// it to PCM or no audio plays. Follows an audio switch when it lands. Safe to read from any thread.
    /// </summary>
    public bool SelectedAudioCompressed =>
        Volatile.Read(ref _selection) is { } s && _audioByStream[s.Stream.Index].Option.Route is AudioRoute.Compressed;

    /// <summary>
    /// The stats panel's live values: how far the pump has read ahead per lane, the byte read-ahead's fill (when the source
    /// is a <see cref="ReadAheadSource"/>; null for a local file) and the video samples served. Callable from any thread
    /// (the UI's) at any time: it takes the pump's and the read-ahead's locks briefly, one after the other, never reads,
    /// and after <see cref="Dispose"/> returns <see cref="SourceSnapshot.Empty"/>.
    /// </summary>
    public SourceSnapshot Snapshot()
    {
        if (Volatile.Read(ref _disposed) != 0) return SourceSnapshot.Empty;
        var pump = _pump.Snapshot(); // the pump's lock, released before the read-ahead's is taken
        var readAhead = _source as ReadAheadSource;
        return new SourceSnapshot(
            pump.VideoAhead, pump.AudioAhead, readAhead?.BufferedBytes, readAhead?.CapacityBytes, VideoSamplesServed);
    }

    /// <summary>
    /// The file's tracks, with only the playable audio: tracks Windows takes compressed, or whose PCM decoder opened at
    /// <see cref="Open"/>. A source that can't seek lists only the selected track (switching needs a seek). In stream
    /// order. The subtitle tracks, text and picture (PGS, VobSub), are the catalog's whose decoder opened (all of them,
    /// normally); any other subtitle format is only counted (<see cref="TrackCatalog.UnsupportedSubtitleCount"/>).
    /// </summary>
    public TrackCatalog Tracks { get; }

    /// <summary>
    /// The picture subtitle events' images, by the id their picture cues carry (<see cref="SubtitleCue.PictureId"/>): filled on
    /// the pump thread as picture tracks are read (an event before its cue is raised; refilled when one is read again), read
    /// by the app under the store's own lock. Size-capped (<see cref="ImageStore.CapBytes"/>), so an event's images may be
    /// gone (or not back yet) when its cue enters. <see cref="ImageStore.ImagesArrived"/> is raised on the pump thread, from
    /// the put: its handlers must be quick, must not throw (an exception is logged and swallowed; the other handlers still
    /// get the event), and must hand the id to the UI thread rather than touch the UI.
    /// </summary>
    public ImageStore Pictures { get; }

    /// <summary>The container's own title tag, trimmed; null when absent or blank. Set at <see cref="Open(IByteSource, PlaybackEnvironment)"/>, never changes.</summary>
    public string? ContainerTitle { get; }

    /// <summary>
    /// The item's chapters, cleaned and on the 0-based timeline (<see cref="ChapterList.From"/>), read at open. Empty when the
    /// container has none. Never changes. Whether the app shows them (it needs seeking and a known duration) is its call.
    /// </summary>
    public ChapterList Chapters { get; }

    /// <summary>One video frame (the plan's frame rate), or <see cref="TimeSpan.Zero"/> without video: the chapter lookup's tolerance.</summary>
    public TimeSpan FrameDuration => _frameDuration;

    /// <summary>The open note: <c>chapters: 4 (first "Opening" at 0:00:00.000)</c>, or <c>chapters: none</c>.</summary>
    private static string ChaptersNote(ChapterList chapters) =>
        chapters.Count == 0
            ? "chapters: none"
            : $"chapters: {chapters.Count} (first \"{chapters.Items[0].Title}\" at {SyncText.Clock(chapters.Items[0].Start)})";

    /// <summary>
    /// The audio track's position among the audio descriptors, which is its index in <c>MediaPlaybackItem.AudioTracks</c>
    /// (they come in the order the descriptors were added; the track selected at open is 0). Throws <see cref="ArgumentException"/>
    /// for a stream that has no audio descriptor (not audio, not playable, or not exposed).
    /// </summary>
    public int AudioDescriptorIndex(int streamIndex) =>
        _audioDescriptorIndex.TryGetValue(streamIndex, out int i)
            ? i
            : throw new ArgumentException($"stream {streamIndex} is not a playable audio track of this source", nameof(streamIndex));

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
    /// Media Foundation, with the requested target (clamped to [0, Duration - 1 s]; after a <see cref="TryRetargetSeek"/>,
    /// the retargeted one), the actual start and the read position, all on Media Foundation's 0-based timeline (the cues'
    /// timeline: the streams' timestamps minus <see cref="StartPosition"/>, clamped at 0). The read position (M8) is the
    /// latest timestamp of a subtitle packet the subtitle decoders got before the seek, in the generation it left, or null
    /// when they got none there (also for a file without subtitle tracks); see <see cref="PacketPump"/>'s class notes. A
    /// landing past it may have left a picture event's clear unread. Raised on a background thread; handlers must be quick,
    /// and exceptions they throw are swallowed.
    /// </summary>
    public event Action<TimeSpan, TimeSpan, TimeSpan?>? SeekLanded
    {
        add { lock (_logGate) _seekLanded += value; }
        remove { lock (_logGate) _seekLanded -= value; }
    }

    /// <summary>
    /// Raised instead of <see cref="SeekLanded"/> when a seek's Starting request failed: its start was never reported (the
    /// deferral is completed anyway, so Media Foundation goes on from the requested position). Raised at most once per seek,
    /// with the requested position on Media Foundation's timeline (after a <see cref="TryRetargetSeek"/>, the retargeted
    /// one), on a Media Foundation or background thread; handlers must be quick, and exceptions they throw are swallowed.
    /// Every real seek raises exactly one of SeekLanded and SeekFailed.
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

    /// <summary>
    /// Raised with the new track once an audio switch is in effect: after the seek that swapped the lane (Media
    /// Foundation's Starting #2, see the class notes) reported its start and raised <see cref="SeekLanded"/>; if that
    /// seek failed (<see cref="SeekFailed"/>), after that, since the lane was swapped all the same. Raised on a background
    /// thread; handlers must be quick, and exceptions they throw are swallowed. While paused, Media Foundation holds the
    /// switch until playback resumes, so this comes after <c>Play</c>.
    /// </summary>
    public event Action<AudioTrack>? AudioSwitched
    {
        add { lock (_logGate) _audioSwitched += value; }
        remove { lock (_logGate) _audioSwitched -= value; }
    }

    /// <summary>
    /// A subtitle cue from any subtitle track of <see cref="Tracks"/> (all of them are read, whichever one the app shows), its
    /// start on Media Foundation's 0-based timeline:
    /// <list type="bullet">
    /// <item>a text cue (M3): plain text and its duration (one that came without a duration gets
    /// <see cref="SubtitleCue.MaxOpenDuration"/>; the next cue on its track replaces it on screen);</item>
    /// <item>a picture cue (M8, <see cref="SubtitleCue.IsPicture"/>): no text and no pixels, just the id of its event in
    /// <see cref="Pictures"/> (put there before the cue is raised), or a clear (<see cref="SubtitleCue.IsClear"/>: nothing to
    /// show, no store entry). One that came without a duration (PGS) gets <see cref="SubtitleCue.MaxOpenPictureDuration"/>.
    /// An event that ended before the 0-based origin is never raised; one that began before it is raised from 0
    /// (<see cref="SubtitleCue.ClampToOrigin"/>), with its id.</item>
    /// </list>
    /// Each cue is raised once per playback, by (track, start, text) for a text cue and (track, start, clear or not) for a picture
    /// cue: the cues read again after a seek back are dropped (a picture event's images still go back into the store).
    /// <para>
    /// Raised on the pump thread as the demuxer reads ahead, so cues arrive before they are due. The pump starts reading at
    /// <see cref="Open"/>, before anyone can subscribe, so the cues raised so far are replayed, in order, to each new subscriber
    /// when it subscribes, on the subscribing thread. Delivery and replay are serialised: each handler gets each cue exactly
    /// once and in order. Handlers must be quick and must not wait on another thread that may be subscribing (hand the cue to
    /// the UI thread without waiting for it); an exception from a handler is logged and swallowed.
    /// </para>
    /// </summary>
    public event Action<SubtitleCue>? SubtitleCueReady
    {
        add
        {
            if (value is null) return;
            lock (_cueGate)
            {
                _subtitleCueReady += value;
                foreach (var cue in _cueHistory) InvokeCue(value, cue);
            }
        }
        remove
        {
            lock (_cueGate) _subtitleCueReady -= value;
        }
    }

    /// <summary>
    /// A cue as decoded (for the test seam), before de-duplication: the pump generation its packet was read in (the one the pump
    /// checked it in, D4) and whether it was dropped as already raised. A picture duplicate carries the id first given to its
    /// event.
    /// </summary>
    internal readonly record struct DecodedCue(SubtitleCue Cue, int Generation, bool Duplicate);

    /// <summary>
    /// Test seam: called on the pump thread for each cue decoded, right after it was raised (or dropped as a duplicate); for a
    /// picture cue, after its event was put in (or refilled into) <see cref="Pictures"/>. Not called for a picture event that
    /// ended before the 0-based origin.
    /// </summary>
    internal Action<DecodedCue>? SubtitleCueDecoded
    {
        get => Volatile.Read(ref _subtitleCueDecoded);
        set => Volatile.Write(ref _subtitleCueDecoded, value);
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

    /// <summary>
    /// The latest subtitle packet time the pump has handed to a subtitle sink in the current generation, on Media
    /// Foundation's 0-based timeline (clamped at 0 like the cues); null after each seek until a subtitle packet is read, and
    /// for an item with no subtitle stream. Any thread. With the playback position it gives the cue lead (M9, spec B3).
    /// </summary>
    public TimeSpan? SinkReadPosition => OnTimeline(_pump.SinkReadTo);

    /// <summary>Test hook: see <see cref="PacketPump.IsIdle"/>.</summary>
    internal bool IsPumpIdle => _pump.IsIdle;

    /// <summary>Test hook: the pump's generation (see <see cref="PacketPump.Generation"/>).</summary>
    internal int PumpGeneration => _pump.Generation;

    /// <summary>Test hook: the samples the pump has queued for a played stream (video, or the live audio track) and not yet handed out.</summary>
    internal int QueuedSamples(int streamIndex) =>
        _pump.QueuedCount(streamIndex != Video?.Index && streamIndex == Audio?.Index ? _audioLaneKey : streamIndex);

    /// <summary>
    /// Test hook: takes the next sample the pump queued for a played stream (keyed as <see cref="QueuedSamples"/>), or
    /// null at its end. Only for a source nobody plays: Media Foundation's requests take the same samples.
    /// </summary>
    internal Task<PumpSample?> TakeQueuedAsync(int streamIndex) =>
        _pump.ReadAsync(streamIndex != Video?.Index && streamIndex == Audio?.Index ? _audioLaneKey : streamIndex);

    /// <summary>Samples handed to Media Foundation so far (diagnostics and tests).</summary>
    internal int VideoSamplesServed => Volatile.Read(ref _videoSamplesServed);

    internal int AudioSamplesServed => Volatile.Read(ref _audioSamplesServed);

    /// <summary>
    /// The timestamp of the latest audio sample handed to Media Foundation, or null before the first: in the streams'
    /// timestamps, shifted by the audio offset its generation served with (M9; <see cref="PumpSample.StreamTimestamp"/> has
    /// the unshifted time).
    /// </summary>
    internal TimeSpan? LastAudioTimestampServed =>
        Volatile.Read(ref _audioServed) != 0 ? TimeSpan.FromTicks(Interlocked.Read(ref _lastAudioTimestampTicks)) : null;

    /// <summary>
    /// A sample as handed to Media Foundation (for the test seam): the streams' timestamps (audio shifted by the audio offset,
    /// M9), and <paramref name="MediaTimestamp"/>, the time the Media Foundation sample itself carries (its 0-based timeline).
    /// <paramref name="Stream"/> is the stream the sample was queued for, and <paramref name="Generation"/> the pump
    /// generation it was queued in: tests tell samples before and after a seek apart by it, never by when the seam ran.
    /// <paramref name="StreamTimestamp"/> is the audio sample's unshifted time, or null when it wasn't shifted.
    /// </summary>
    internal readonly record struct ServedSample(
        int Stream, TimeSpan Timestamp, TimeSpan? DecodeTimestamp, TimeSpan Duration, bool IsKeyframe, TimeSpan MediaTimestamp = default,
        int Generation = 0, TimeSpan? StreamTimestamp = null);

    /// <summary>
    /// A seek's reported start (for the test seam): the actual start (in the streams' timestamps), the pump generation the
    /// seek started, and the track it switched the audio lane to, or null for a seek without a switch.
    /// </summary>
    internal readonly record struct ReportedStart(TimeSpan Start, int Generation, AudioTrack? SwitchedTo);

    /// <summary>Test seam: called with each seek's reported start, right after <see cref="StartReported"/>.</summary>
    internal Action<ReportedStart>? SeekReported
    {
        get => Volatile.Read(ref _seekReported);
        set => Volatile.Write(ref _seekReported, value);
    }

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
    /// <see cref="Open(IByteSource, PlaybackEnvironment)"/> with a carried audio choice (Retry): the audio stream
    /// <paramref name="preferredAudioStream"/> goes first among the playable tracks, so it is <see cref="SelectedAudio"/>
    /// (the first descriptor, which Media Foundation selects). When it isn't playable (missing, not audio, or its decoder
    /// can't open), the tracks rank as before.
    /// </summary>
    public static MarqueeSource Open(IByteSource source, PlaybackEnvironment env, int? preferredAudioStream) =>
        Open(source, env, audio => new PcmDecoder(audio), preferredAudioStream: preferredAudioStream);

    /// <summary>
    /// <see cref="Open(IByteSource, PlaybackEnvironment, int?)"/> with the audio offset (M9) the item starts with: wanted and
    /// in effect from the first sample, with no seek (see <see cref="SetAudioOffset"/>). Ignored, as 0, when
    /// <see cref="CanSyncAudio"/> is false.
    /// </summary>
    public static MarqueeSource Open(IByteSource source, PlaybackEnvironment env, int? preferredAudioStream, TimeSpan audioOffset) =>
        Open(source, env, audio => new PcmDecoder(audio), preferredAudioStream: preferredAudioStream, audioOffset: audioOffset);

    /// <summary>
    /// <see cref="Open(IByteSource, PlaybackEnvironment, int?, TimeSpan)"/> with the PCM decoder factory and the pump's overflow
    /// budget and ceiling replaceable, for tests (a small clip needs a small budget to reproduce what 64 MB does to a large one),
    /// and the picture store's cap (<see cref="Pictures"/>).
    /// </summary>
    internal static MarqueeSource Open(
        IByteSource source, PlaybackEnvironment env, Func<StreamInfo, PcmDecoder> createPcmDecoder,
        long overflowLimitBytes = PacketPump.DefaultOverflowLimitBytes,
        long overflowCeilingBytes = PacketPump.DefaultOverflowCeilingBytes,
        int? preferredAudioStream = null,
        long pictureStoreCapBytes = ImageStore.DefaultCapBytes,
        TimeSpan audioOffset = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(env);
        ArgumentNullException.ThrowIfNull(createPcmDecoder);

        MediaDemuxer? demuxer = null;
        var decoders = new List<PcmDecoder>();
        var subtitleDecoders = new List<SubtitleDecoder>();
        var pictureDecoders = new List<PictureSubtitleDecoder>();
        try
        {
            demuxer = MediaDemuxer.Open(source);
            var streams = demuxer.Streams;
            var video = streams.FirstOrDefault(s => s.Kind == StreamKind.Video && !s.IsAttachedPicture);
            var catalog = TrackCatalog.From(streams, env.DolbyDecoderPresent);
            if (video is null && catalog.Audio.Count == 0)
                throw new UnsupportedMediaException(UnsupportedMediaException.NoStreamsMessage);

            var plan = video is null ? null : VideoFormatBuilder.Build(video, env.DolbyVisionInstalled);

            // Best first. Each PCM-routed track gets its decoder now (this thread, as before; the pump thread owns them
            // from then on), and a track whose decoder can't open is left out. A source that can't seek can never switch,
            // so it takes only the first playable track.
            bool canSeek = CanSeekWith(source, demuxer);
            var notes = new List<string>();
            if (plan is { DvCodecString: null } && Hdr10Values.From(video!) is { Any: true } hdr10) notes.Add(hdr10.Note());
            var playable = new List<AudioOption>();
            (StreamInfo Stream, Exception Error)? topFailure = null;
            var ranked = TrackRanking.RankAudio(catalog.Audio, env.PreferredLanguage);
            // A carried choice (Retry) goes first; the rest keep their ranked order. If it can't be played, the loop
            // leaves it out and the ranked order decides, as without it.
            if (preferredAudioStream is { } preferred && ranked.FirstOrDefault(a => a.StreamIndex == preferred) is { } carried)
                ranked = [carried, .. ranked.Where(a => a.StreamIndex != preferred)];
            foreach (var track in ranked)
            {
                if (!canSeek && playable.Count > 0) break;
                var stream = streams.First(s => s.Index == track.StreamIndex);
                // AAC is ADTS or raw by its first packet's bytes: read ahead (forward only, before the pump starts; the
                // demuxer replays what it read). A read failure here fails the open, as one in the demuxer's open does.
                var firstPacket = stream.CodecName == "aac" ? demuxer.PeekFirstPacket(stream.Index) : null;
                var route = AudioRouter.Decide(stream, env.DolbyDecoderPresent, firstPacket);
                if (route is AudioRoute.Compressed compressed)
                {
                    playable.Add(new AudioOption(track, stream, route, compressed.Properties, null));
                    continue;
                }
                try
                {
                    var pcm = createPcmDecoder(stream);
                    decoders.Add(pcm);
                    playable.Add(new AudioOption(track, stream, route, pcm.OutputProperties, pcm));
                }
                catch (Exception ex) when (ex is NotSupportedException or InvalidDataException)
                {
                    topFailure ??= (stream, ex);
                    notes.Add($"audio stream {stream.Index} ({stream.CodecName}) can't be decoded, leaving it out: {ex.Message}");
                }
            }

            if (playable.Count == 0 && topFailure is { } failure)
            {
                if (video is null)
                    throw new UnsupportedMediaException(
                        $"Audio codec '{failure.Stream.CodecName}' can't be decoded and there is no video: {failure.Error.Message}");
                notes.Add("no audio stream can be decoded, playing video only");
            }
            if (playable.Count > 0)
                notes.Add("audio routes: " + string.Join(", ", playable.Select(o =>
                    $"stream {o.Stream.Index} ({o.Stream.CodecName}) {(o.Pcm is null ? "compressed" : "PCM")}")));
            // M9: a stored offset meets nothing to sync against. A note, not a pump log: nobody can subscribe before Open returns.
            if (video is null && audioOffset != TimeSpan.Zero) notes.Add(PacketPump.OffsetIgnored);

            // Every listed subtitle track gets its decoder now (this thread; the pump thread owns them from then on): a picture
            // track's falls back to the video's size for a canvas its stream doesn't give. A track whose decoder can't open is
            // left out.
            foreach (var track in catalog.Subtitles)
            {
                var stream = streams.First(s => s.Index == track.StreamIndex);
                try
                {
                    if (track.IsPicture) pictureDecoders.Add(new PictureSubtitleDecoder(stream, video?.Width ?? 0, video?.Height ?? 0));
                    else subtitleDecoders.Add(new SubtitleDecoder(stream));
                }
                catch (Exception ex) when (ex is NotSupportedException or InvalidDataException)
                {
                    notes.Add($"subtitle stream {stream.Index} ({stream.CodecName}) can't be decoded, leaving it out: {ex.Message}");
                }
            }

            var playableIndices = playable.Select(o => o.Stream.Index).ToHashSet();
            var decodableSubtitles = subtitleDecoders.Select(d => d.StreamIndex)
                .Concat(pictureDecoders.Select(d => d.StreamIndex)).ToHashSet();
            var tracks = catalog with
            {
                Audio = catalog.Audio.Where(a => playableIndices.Contains(a.StreamIndex)).ToList(),
                Subtitles = catalog.Subtitles.Where(s => decodableSubtitles.Contains(s.StreamIndex)).ToList(),
            };
            return new MarqueeSource(
                source, demuxer, video, plan, tracks, playable, subtitleDecoders, pictureDecoders, notes, overflowLimitBytes,
                overflowCeilingBytes, pictureStoreCapBytes, audioOffset);
        }
        catch
        {
            foreach (var pcm in decoders) pcm.Dispose();
            foreach (var subtitle in subtitleDecoders) subtitle.Dispose();
            foreach (var picture in pictureDecoders) picture.Dispose();
            demuxer?.Dispose();
            source.Dispose();
            throw;
        }
    }

    /// <summary>Seeking needs a source that can seek and a known duration (<c>Mss.CanSeek</c>); so does switching audio.</summary>
    private static bool CanSeekWith(IByteSource source, MediaDemuxer demuxer) =>
        source.CanSeek && demuxer.Duration > TimeSpan.Zero;

    /// <summary>
    /// Stops the pump, ends any pending sample request with a null sample, and disposes the source (which aborts a
    /// blocked read). The pump thread then frees the demuxer and decoders; this waits briefly for it.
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

    private void RaiseSeekLanded(TimeSpan target, TimeSpan actual, TimeSpan? readTo)
    {
        Action<TimeSpan, TimeSpan, TimeSpan?>? handlers;
        lock (_logGate) handlers = _seekLanded;
        if (handlers is null) return;
        foreach (Action<TimeSpan, TimeSpan, TimeSpan?> handler in handlers.GetInvocationList())
        {
            try { handler(target, actual, readTo); }
            catch { /* a subscriber must not break the seek */ }
        }
    }

    private void RaiseAudioSwitched(AudioTrack track)
    {
        Action<AudioTrack>? handlers;
        lock (_logGate) handlers = _audioSwitched;
        if (handlers is null) return;
        foreach (Action<AudioTrack> handler in handlers.GetInvocationList())
        {
            try { handler(track); }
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

    /// <summary>
    /// A text subtitle track's sink (on the pump thread): decodes the packet and raises its cues, on the 0-based timeline (the
    /// shift samples get). A cue without a duration gets <see cref="SubtitleCue.MaxOpenDuration"/> and is raised at once: held
    /// for the next cue, it could be raised after its start. An exception from the decoder skips the packet (the pump logs it).
    /// <paramref name="generation"/> is the one the pump checked the packet in (D4).
    /// </summary>
    private void OnSubtitlePacket(SubtitleDecoder decoder, DemuxPacket packet, int generation)
    {
        foreach (var (start, duration, text) in decoder.Decode(packet))
        {
            var cue = SubtitleCue.FromDecoded(decoder.StreamIndex, start - StartPosition, duration, text);
            RaiseCue(new CueKey(cue.StreamIndex, cue.Start, cue.Text, Clear: false), _ => cue, generation);
        }
    }

    /// <summary>
    /// A picture subtitle track's sink (on the pump thread): decodes the packet and, per event (or clear), shifts it to the
    /// 0-based timeline and keys it by (track, start, clear). The first time a key is seen it gets the next picture id; the
    /// event goes into <see cref="Pictures"/> under its id (a clear only records its start there), then its cue is raised. Seen
    /// before (read again after a seek back), the event is put again under the same id, refilling what the cap may have
    /// dropped, and its cue is not raised again. An event that ended before the origin (<see cref="SubtitleCue.ClampToOrigin"/>)
    /// is keyed, so it is never raised later, but neither stored nor raised; one that began before it is raised from 0. An
    /// exception from the decoder skips the packet (the pump logs it).
    /// </summary>
    private void OnPictureSubtitlePacket(PictureSubtitleDecoder decoder, DemuxPacket packet, int generation)
    {
        foreach (var decoded in decoder.Decode(packet))
        {
            var picture = decoded with { Start = decoded.Start - StartPosition };
            RaiseCue(new CueKey(picture.StreamIndex, picture.Start, Text: null, picture.IsClear), id =>
            {
                var cue = SubtitleCue.ClampToOrigin(
                    SubtitleCue.FromPicture(picture.StreamIndex, picture.Start, picture.Duration, id, picture.IsClear));
                if (cue is not null) PutPicture(id, picture);
                return cue;
            }, generation);
        }
    }

    /// <summary>
    /// Puts a picture event in the store, unless disposed (as <see cref="RaiseCue"/> raises nothing then). The put raises
    /// <see cref="ImageStore.ImagesArrived"/> on this thread (the store logs and swallows a handler's exception); anything
    /// else the put throws is logged and swallowed too, so the event's cue is still raised.
    /// </summary>
    private void PutPicture(long id, PictureEvent picture)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        try
        {
            Pictures.Put(id, picture);
        }
        catch (Exception ex)
        {
            RaiseLog($"putting picture event {id} in the store failed (the store or a handler): " +
                $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Raises a cue once per <paramref name="key"/> (see <see cref="SubtitleCueReady"/>). The first time the key is seen it is
    /// recorded with its id (the next picture id for a picture key, whose text is null; 0 for a text key). Then
    /// <paramref name="make"/> builds the cue for that id, outside the cue gate (a picture's put raises the store's event), or
    /// returns null for one never to be raised. A new cue is added to the history and handed to the handlers under the gate;
    /// one seen before is dropped. Both go to the test seam. Pump thread only: it is the only one raising, so nothing comes
    /// between the key and the delivery.
    /// </summary>
    private void RaiseCue(CueKey key, Func<long, SubtitleCue?> make, int generation)
    {
        long id;
        bool duplicate;
        lock (_cueGate)
        {
            duplicate = _cueKeys.TryGetValue(key, out id);
            if (!duplicate) _cueKeys.Add(key, id = key.Text is null ? ++_nextPictureId : 0);
        }
        if (make(id) is not { } cue) return;
        if (!duplicate)
        {
            lock (_cueGate)
            {
                _cueHistory.Add(cue);
                if (_subtitleCueReady is { } handlers && Volatile.Read(ref _disposed) == 0)
                    foreach (Action<SubtitleCue> handler in handlers.GetInvocationList()) InvokeCue(handler, cue);
            }
        }
        Volatile.Read(ref _subtitleCueDecoded)?.Invoke(new DecodedCue(cue, generation, duplicate));
    }

    /// <summary>Calls one handler; its exception is logged and swallowed (it must not break the pump thread).</summary>
    private void InvokeCue(Action<SubtitleCue> handler, SubtitleCue cue)
    {
        try
        {
            handler(cue);
        }
        catch (Exception ex)
        {
            RaiseLog($"a subtitle cue handler failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// A track's pump stream: compressed packets as they are, or PCM frames from its decoder (trimmed at a seek's start,
    /// and drained at the end of the media).
    /// </summary>
    private PumpStream AudioLane(AudioOption option, out DtsPolicy dts)
    {
        var policy = dts = new DtsPolicy(RaiseLog); // per track: whether a stream has decode times is decided on its first packet
        var pcm = option.Pcm;
        Func<DemuxPacket, IEnumerable<PumpSample>> convert = pcm is null
            ? p => [Compressed(p, p.Data, isKeyframe: true, policy)]
            : p => pcm.Decode(p).Select(f => new PumpSample(f.Samples, f.Timestamp, null, f.Duration, true));
        int channels = (int)option.Properties.ChannelCount, rate = (int)option.Properties.SampleRate;
        return new PumpStream(option.Stream.Index, AudioQueueCapacity, convert)
        {
            TrimStart = pcm is null ? null : (s, start) => TrimPcm(s, start, channels, rate),
            // The frames the decoder holds at the end of the media; the seek callback's Flush lets the next end drain again.
            Drain = pcm is null ? null : () => pcm.Drain().Select(f => new PumpSample(f.Samples, f.Timestamp, null, f.Duration, true)),
        };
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
    /// dropped and the timestamp and duration follow. A shifted sample's <see cref="PumpSample.StreamTimestamp"/> moves with
    /// the timestamp (M9), so the two still differ by the audio offset. Null when nothing is left.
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
        var skipped = TimeSpan.FromTicks(skip * TimeSpan.TicksPerSecond / sampleRate);
        return sample with
        {
            Data = sample.Data.AsSpan((int)skip * frameBytes, kept * frameBytes).ToArray(),
            Timestamp = sample.Timestamp + skipped,
            StreamTimestamp = sample.StreamTimestamp + skipped, // null stays null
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
    /// A seek after SwitchStreamsRequested (Starting #2 of a switch) also swaps the audio lane: the selection changes in the
    /// same <c>_serveGate</c> section as the pump's generation bump, and the pump applies the swap inside the seek.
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
                LogSwitchWaiting();
                return;
            }
            if (requested is not { } position)
            {
                LogSwitchWaiting(); // a resume
                return;
            }
            if (!_canSeek) return;

            requestedSeek = position;
            deferral = request.GetDeferral();
            var target = ClampSeekTarget(position) + StartPosition; // in the streams' timestamps
            reported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            // Media Foundation asks for no samples while this deferral is open: a seek stuck behind the network is starvation too.
            AdjustWaiting(+1);
            waiting = true;
            Task<PumpStart> seek;
            OpenSeek open;
            AudioEntry? switching;
            lock (_serveGate)
            {
                // A recorded switch is this seek's: the pump bound the staged lane to the generation SeekAsync starts, and the
                // selection changes before that bump, so a request that sees the new generation sees the new track.
                switching = _pendingSwitch;
                _pendingSwitch = null;
                if (switching is not null)
                    Volatile.Write(ref _selection, new AudioSelection(switching.Option.Track, switching.Option.Stream));
                // From the generation bump on nothing older is served, and the new generation waits for `reported`.
                _startReportedTask = reported.Task;
                seek = _pump.SeekToAsync(target);
                // Only once the seek is under way: TryRetargetSeek may move it from now until its start is taken.
                _openSeek = open = new OpenSeek(target, _pump.Generation, switches: switching is not null);
            }
            handedOff = true; // ReportStartAsync releases all three from here on
            CheckSelectedDescriptor(position, switching);
            _ = ReportStartAsync(request, deferral, open, seek, reported, switching?.Option.Track);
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

    /// <summary>
    /// Moves the seek in flight to <paramref name="position"/> (Media Foundation's timeline, clamped like a Starting
    /// request's) instead of letting it land on its old target first: for a scrub while a seek is stuck behind the
    /// network. It succeeds only while a seek's Starting deferral is open, its start not yet taken for the report, and it
    /// isn't a switch's seek (Starting #2), and then only if the pump can retarget it (<see cref="PacketPump.TryRetarget"/>:
    /// its start still unknown, not a resume seek). It is also refused until the session's first demuxer seek has returned
    /// on a container that reads its index then (Matroska, WebM: <see cref="MediaDemuxer.LoadsIndexOnFirstSeek"/>):
    /// interrupting that seek could lose the index for the session. Then the same deferral reports the new target's start: Media Foundation
    /// sees one Starting and one start, <see cref="SeekLanded"/> (or <see cref="SeekFailed"/>) carries the new target, and
    /// nothing of the old target's generation is served. The starvation state is untouched (the deferral stays open
    /// throughout). False changes nothing: the caller seeks anew once the seek in flight has landed. Callable from any
    /// thread; never throws.
    /// <para>
    /// <paramref name="expectedFrom"/> is the target the caller believes is in flight (Media Foundation's timeline, clamped
    /// like <paramref name="position"/>): the open seek is moved only when it is that seek. A seek the caller didn't issue
    /// (a Retry's start, a Starting of Media Foundation's own) is refused, logged, and left alone, so a retarget never moves
    /// a seek whose landing the caller isn't waiting for while its own seek still waits behind it.
    /// </para>
    /// </summary>
    public bool TryRetargetSeek(TimeSpan position, TimeSpan expectedFrom)
    {
        if (!_canSeek || Volatile.Read(ref _disposed) != 0) return false;
        if (!_indexReady)
        {
            RaiseLog("a retarget was refused: the first seek is still reading the container's index");
            return false;
        }
        var target = ClampSeekTarget(position) + StartPosition; // in the streams' timestamps
        var expected = ClampSeekTarget(expectedFrom) + StartPosition;
        TimeSpan from;
        bool retargeted = false, notTheCallers;
        Exception? error = null;
        lock (_serveGate)
        {
            if (_openSeek is not { Reported: false, Switches: false } open) return false;
            from = open.Target;
            notTheCallers = from != expected; // not the seek the caller issued: left alone (logged below, outside the lock)
            if (!notTheCallers)
            {
                int before = _pump.Generation;
                try
                {
                    // Under _serveGate, like a seek's generation bump: a request that sees the new generation sees the new target.
                    retargeted = _pump.TryRetarget(target);
                }
                catch (Exception ex)
                {
                    // Only the source's interrupt can throw, after the pending seek was replaced: the report must follow it.
                    error = ex;
                    retargeted = _pump.Generation != before;
                }
                if (retargeted)
                {
                    open.Target = target;
                    open.Generation = _pump.Generation;
                }
            }
        }
        if (notTheCallers) RaiseLog($"a retarget to {target} was refused: the open seek is to {from}, not the expected {expected}");
        if (error is not null) RaiseLog($"retargeting the seek to {from}: {error.GetType().Name}: {error.Message}");
        if (retargeted) RaiseLog($"seek to {from} retargeted to {target}");
        return retargeted;
    }

    /// <summary>Clamps a requested position (Media Foundation's timeline) to [0, Duration − 1 s].</summary>
    internal TimeSpan ClampSeekTarget(TimeSpan requested) => SeekClamp.Target(requested, _duration);

    /// <summary>
    /// Waits for the pump's actual start and reports it, for the seek's latest target and generation (a retarget moves them:
    /// <see cref="TryRetargetSeek"/>); never throws (it runs unobserved).
    /// </summary>
    private async Task ReportStartAsync(
        MediaStreamSourceStartingRequest request, MediaStreamSourceStartingRequestDeferral deferral, OpenSeek open,
        Task<PumpStart> seek, TaskCompletionSource reported, AudioTrack? switchedTo)
    {
        bool landed = false;
        TimeSpan target = default;
        try
        {
            var (actual, readTo) = await seek.ConfigureAwait(false); // never faults (PacketPump.SeekToAsync)
            // The task has the start of the seek's latest target: a retarget that came too late found no start waiting.
            (target, int generation) = TakeOpenSeek(open);
            lock (_serveGate)
            {
                // For the sync log line, before `reported` lets this generation's samples be served. A superseded seek's
                // report (an older generation, with the newer start) never replaces a newer one's.
                if (generation >= _reportedStart.Generation) _reportedStart = (generation, actual);
            }
            var onTimeline = actual - StartPosition;
            request.SetActualStartPosition(onTimeline < TimeSpan.Zero ? TimeSpan.Zero : onTimeline);
            RaiseLog(switchedTo is null
                ? $"seek to {target}: starting at {actual}"
                : $"seek to {target}: starting at {actual}, switching audio to stream {switchedTo.StreamIndex}");
            Volatile.Read(ref _startReported)?.Invoke(actual);
            Volatile.Read(ref _seekReported)?.Invoke(new ReportedStart(actual, generation, switchedTo));
            landed = true;
            RaiseSeekLanded(target - StartPosition, onTimeline < TimeSpan.Zero ? TimeSpan.Zero : onTimeline, OnTimeline(readTo));
        }
        catch (Exception ex)
        {
            RaiseLog($"seek to {target}: reporting the start failed: 0x{ex.HResult:X8} {ex.Message}");
        }
        finally
        {
            (target, _) = TakeOpenSeek(open); // already taken, unless the wait itself failed
            reported.TrySetResult();
            AdjustWaiting(-1);
            try { deferral.Complete(); } catch { /* the source was closed meanwhile */ }
            if (!landed) RaiseSeekFailed(target - StartPosition);
            if (switchedTo is not null) RaiseAudioSwitched(switchedTo); // the lane was swapped either way
        }
    }

    /// <summary>A time in the streams' timestamps on Media Foundation's 0-based timeline, clamped at 0 like the cues.</summary>
    private TimeSpan? OnTimeline(TimeSpan? streamTime) =>
        streamTime is { } t ? (t - StartPosition < TimeSpan.Zero ? TimeSpan.Zero : t - StartPosition) : null;

    /// <summary>
    /// Takes an open seek's target and generation for its report, and closes it to <see cref="TryRetargetSeek"/>. Idempotent.
    /// </summary>
    private (TimeSpan Target, int Generation) TakeOpenSeek(OpenSeek open)
    {
        lock (_serveGate)
        {
            open.Reported = true;
            if (ReferenceEquals(_openSeek, open)) _openSeek = null;
            return (open.Target, open.Generation);
        }
    }

    /// <summary>
    /// Diagnostics: a start without a seek can't swap the lane, so a recorded switch waits for the next seek. Recipe (b)
    /// never does this (Starting #2 carries a position), so a line here explains audio that didn't switch.
    /// </summary>
    private void LogSwitchWaiting()
    {
        if (Volatile.Read(ref _pendingSwitch) is { } pending)
            RaiseLog($"a start without a seek: the switch to audio stream {pending.Option.Stream.Index} waits for the next seek");
    }

    /// <summary>
    /// Diagnostics, the spike's second way to choose the lane: at a seek, the audio descriptor Media Foundation has selected
    /// should be the track the lane plays from this seek on. A mismatch is logged and changes nothing (the recorded
    /// switch is the one source of truth; see the class notes).
    /// </summary>
    private void CheckSelectedDescriptor(TimeSpan position, AudioEntry? switching)
    {
        try
        {
            var selected = _audioEntries.Where(e => e.Descriptor.IsSelected).ToList();
            var plays = switching?.Option.Stream.Index ?? Audio?.Index;
            if (selected.Count == 1 && selected[0].Option.Stream.Index == plays) return;
            RaiseLog($"seek to {position}: Media Foundation has audio [{string.Join(", ", selected.Select(e => e.Descriptor.Name))}] " +
                $"selected, the audio lane plays stream {plays}");
        }
        catch (Exception ex)
        {
            RaiseLog($"reading the selected audio descriptor failed: 0x{ex.HResult:X8} {ex.Message}");
        }
    }

    /// <summary>
    /// Records <paramref name="streamIndex"/>'s track as the audio lane's from the next seek on (the core of
    /// SwitchStreamsRequested, recipe (b): Media Foundation's Starting #2 is that seek). A no-op for the track the next seek
    /// will play anyway; selecting the live track again drops a switch not yet taken by a seek. Throws
    /// <see cref="ArgumentException"/> for a stream that isn't a playable audio track of this source (unknown, not audio,
    /// undecodable, or not exposed because the source can't seek).
    /// </summary>
    internal void SelectAudioForNextSeek(int streamIndex)
    {
        if (!_audioByStream.TryGetValue(streamIndex, out var entry))
            throw new ArgumentException($"stream {streamIndex} is not a playable audio track of this source", nameof(streamIndex));
        string? note = null;
        lock (_serveGate)
        {
            var live = Volatile.Read(ref _selection) is { } s ? _audioByStream[s.Stream.Index] : null;
            if (ReferenceEquals(_pendingSwitch ?? live, entry)) return;
            if (ReferenceEquals(entry, live))
            {
                _pendingSwitch = null;
                _pump.ReplaceAudioLaneOnNextSeek(null);
                note = $"audio switch dropped: stream {streamIndex} plays already";
            }
            else
            {
                _pendingSwitch = entry;
                _pump.ReplaceAudioLaneOnNextSeek(entry.Lane);
                note = $"audio switch to stream {streamIndex} ({entry.Option.Stream.CodecName}, " +
                    $"{(entry.Option.Pcm is null ? "compressed" : "PCM")}) recorded for the next seek";
            }
        }
        RaiseLog(note);
    }

    /// <summary>
    /// Media Foundation switches the selected audio descriptor (step 3 of recipe (b)): records the new track for the next
    /// seek. Takes no deferral and never throws (an unexpected descriptor is logged).
    /// </summary>
    private void OnSwitchStreamsRequested(MediaStreamSource sender, MediaStreamSourceSwitchStreamsRequestedEventArgs args)
    {
        try
        {
            var request = args.Request;
            var name = request.NewStreamDescriptor?.Name;
            if (name is not null && _describedStreams.TryGetValue(name, out var described) && !described.IsVideo)
                SelectAudioForNextSeek(described.StreamIndex);
            else
                RaiseLog($"a stream switch from '{request.OldStreamDescriptor?.Name}' to '{name}' was not an audio track of this source; ignored");
        }
        catch (Exception ex)
        {
            RaiseLog($"switching streams failed: {ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}");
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
        int generation;
        AudioSelection? live;
        lock (_serveGate)
        {
            // The position this request is for (a seek moves the pump past it), and the track the audio lane plays in it.
            generation = _pump.Generation;
            live = _selection;
        }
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
        _ = ServeAsync(request, deferral, generation, live);
    }

    /// <summary>
    /// Answers one request from the pump's queue; never throws (it runs unobserved). A request made before a seek
    /// (<paramref name="generation"/> older than the pump's) is answered with no sample and takes none: Media Foundation
    /// has dropped it and asks again for the new position, and a sample handed to it (the keyframe the new position
    /// starts from) would be lost. A sample of a seek's generation waits until that seek's start has been reported.
    /// Every audio descriptor reads the one audio lane, and only the descriptor of the track it plays in the request's
    /// generation (<paramref name="live"/>) is served; a sample is served only to the stream it was queued for.
    /// </summary>
    private async Task ServeAsync(
        MediaStreamSourceSampleRequest request, MediaStreamSourceSampleRequestDeferral deferral, int generation, AudioSelection? live)
    {
        try
        {
            var stream = StreamFor(request.StreamDescriptor, live, out bool isVideo);
            int lane = stream is null ? -1 : isVideo ? stream.Index : _audioLaneKey;
            bool answered = false, stale = false;
            while (stream is not null && !answered && !stale)
            {
                var readTask = _pump.ReadAsync(lane, generation);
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

                (int Generation, TimeSpan Start) reportedStart = default;
                while (true)
                {
                    Task startReported;
                    lock (_serveGate)
                    {
                        // The sample is of the request's generation; a seek since then makes both stale. (Of the request's
                        // generation, the lane plays the request's stream, so the second check holds by construction.)
                        if (sample.Generation != _pump.Generation || sample.StreamIndex != stream.Index)
                        {
                            stale = true;
                            break;
                        }
                        startReported = _startReportedTask;
                        if (startReported.IsCompleted)
                        {
                            request.Sample = converted;
                            answered = true;
                            reportedStart = _reportedStart; // the sample's generation's, unless a seek reports nothing
                            break;
                        }
                    }
                    await startReported.ConfigureAwait(false); // then check the generation again
                }
                if (!answered) continue;

                Volatile.Read(ref _sampleServed)?.Invoke(new ServedSample(
                    sample.StreamIndex, sample.Timestamp, sample.DecodeTimestamp, sample.Duration, sample.IsKeyframe, mediaTime,
                    sample.Generation, sample.StreamTimestamp));
                if (isVideo) Interlocked.Increment(ref _videoSamplesServed);
                else
                {
                    Interlocked.Increment(ref _audioSamplesServed);
                    Interlocked.Exchange(ref _lastAudioTimestampTicks, sample.Timestamp.Ticks);
                    Volatile.Write(ref _audioServed, 1); // after the time, so a reader that sees it sees a time
                    LogSyncOnFirstAudio(sample, reportedStart.Generation == sample.Generation ? reportedStart.Start : null);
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

    /// <summary>
    /// The stream a request's descriptor is served from, through the map built at construction: the video stream, or for
    /// an audio descriptor its track while the one audio lane plays it (<paramref name="live"/>, the selection of the
    /// request's generation). Null (the request is answered with no sample, which is safe for a deselected descriptor, per
    /// the M3 spike) for a descriptor of another audio track (Media Foundation asks only the selected one, but an old
    /// descriptor's request can come between the two Startings of a switch), or one this source never added; both are logged.
    /// </summary>
    private StreamInfo? StreamFor(IMediaStreamDescriptor descriptor, AudioSelection? live, out bool isVideo)
    {
        isVideo = false;
        var name = descriptor.Name;
        if (name is null || !_describedStreams.TryGetValue(name, out var described))
        {
            RaiseLog($"a sample request for an unknown stream descriptor '{name}' was answered with no sample");
            return null;
        }
        if (described.IsVideo)
        {
            isVideo = true;
            return Video;
        }
        if (live?.Stream.Index == described.StreamIndex) return live.Stream;
        RaiseLog($"a sample request for audio stream {described.StreamIndex}, not the live audio lane (stream {live?.Stream.Index}), " +
            "was answered with no sample");
        return null;
    }

    /// <summary>
    /// The sync log line (M9), after the first audio sample of a generation was answered, when its offset (its time minus its
    /// stream time) isn't 0 or isn't the one last logged: <c>sync: generation 7: audio offset -150 ms in effect, first audio
    /// sample stream 0:12:02.112 served 0:12:01.962 (start 0:12:01.960)</c>. All three times are on the 0-based timeline;
    /// served minus stream is the offset. <paramref name="start"/> is the generation's reported start (in the streams'
    /// timestamps), or null if it is unknown.
    /// </summary>
    private void LogSyncOnFirstAudio(PumpSample sample, TimeSpan? start)
    {
        var offset = sample.StreamTimestamp is { } streamTime ? sample.Timestamp - streamTime : TimeSpan.Zero;
        lock (_syncLogGate)
        {
            if (sample.Generation <= _syncLogGeneration) return; // not the generation's first
            _syncLogGeneration = sample.Generation;
            if (offset == TimeSpan.Zero && offset == _syncLoggedOffset) return;
            _syncLoggedOffset = offset;
        }
        var stream = (sample.StreamTimestamp ?? sample.Timestamp) - StartPosition;
        var startText = start is { } s ? SyncText.Clock(s - StartPosition) : "unknown";
        RaiseLog($"sync: generation {sample.Generation}: audio offset {SyncText.SignedMs(offset)} ms in effect, " +
            $"first audio sample stream {SyncText.Clock(stream)} served {SyncText.Clock(sample.Timestamp - StartPosition)} " +
            $"(start {startText})");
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
