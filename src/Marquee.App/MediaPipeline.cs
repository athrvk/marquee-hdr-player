using System.Globalization;
using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Subtitles;
using Marquee.Core.Tracks;
using Marquee.Core.Video;
using Microsoft.UI.Dispatching;
using Windows.Media.Core;
using Windows.Media.Playback;
using AudioTrack = Marquee.Core.Tracks.AudioTrack;

namespace Marquee.App;

/// <summary>The window's handlers for one source's events (see <see cref="MediaPipeline.Subscribe"/>).</summary>
sealed record SourceHandlers(
    Action<string> Log,
    Action<SourceState> SourceStateChanged,
    Action<bool> StarvationChanged,
    Action<TimeSpan, TimeSpan, TimeSpan?> SeekLanded,
    Action<TimeSpan> SeekFailed,
    Action<AudioTrack> AudioSwitched,
    Action<EndReason, string?> Ended);

/// <summary>A track choice carried from one pipeline to the next (Retry), matched by stream index in the new one.</summary>
sealed record TrackCarry(AudioTrack? Audio, SubtitleTrack? Subtitle, bool SubtitleExplicit, SubtitleTrack? LastSubtitle)
{
    public static TrackCarry From(TrackSelection selection) =>
        new(selection.Audio, selection.Subtitle, selection.SubtitleExplicit, selection.LastSubtitle);
}

/// <summary>
/// Everything below the <see cref="MediaPlayer"/> for one open of the media: the <see cref="MarqueeSource"/> (with its
/// <c>MediaStreamSource</c>), the <see cref="MediaPlaybackItem"/> with its subtitle cue tracks, the cue router and the
/// track selection, and the subscriptions to the source. The window keeps the player, the screen and the HDR session;
/// Retry throws a pipeline away and opens a new one.
/// <para>
/// Threads: <see cref="Open"/> runs on a worker (MTA) thread. The router and the selection are used on the UI thread only
/// (they are handed over by the await that follows the open). Cues come from the pump thread; cue enter and exit from
/// Media Foundation threads, which only queue to the UI thread.
/// </para>
/// </summary>
sealed class MediaPipeline : IDisposable
{
    readonly DispatcherQueue _ui;
    readonly Func<MediaPipeline, bool> _isCurrent;
    readonly Action<SubtitleCue> _cueHandler;
    SourceHandlers? _handlers;
    Action<string?>? _textShown;
    Action<ShownPicture?>? _pictureShown;
    // The store's ImagesArrived handler (pump thread), kept to unwire it.
    Action<long>? _imagesArrived;
    int _cueCount;
    int _disposed;

    MediaPipeline(
        MarqueeSource source, TrackCatalog tracksSeen, MediaPlaybackItem item, Dictionary<int, TimedMetadataTrack> tracks,
        CueRouter router, TrackSelection selection, DispatcherQueue ui, Func<MediaPipeline, bool> isCurrent,
        ResilientHttpSource? http, long? contentLength, IReadOnlyDictionary<int, string> fileCodecs)
    {
        Source = source;
        Tracks = tracksSeen;
        _http = http;
        _fileCodecs = fileCodecs;
        ContentLength = contentLength;
        Item = item;
        Router = router;
        Selection = selection;
        _ui = ui;
        _isCurrent = isCurrent;
        _cueHandler = cue => AddCue(tracks, cue);
        // The store's eviction follows the presented track (thread-safe): wired before the window's first Router.Show.
        router.PresentedChanged += source.Pictures.SetPresented;
    }

    public MarqueeSource Source { get; }

    /// <summary>
    /// The tracks every consumer sees (selection, router, panel, keys): the source's catalog with the embedded subtitle tracks
    /// that could be added, then the subtitle files next to a local video. Use it, not <c>Source.Tracks</c>.
    /// </summary>
    public TrackCatalog Tracks { get; }

    // The http source under the read-ahead (the outer byte source), kept for what its first response said.
    readonly ResilientHttpSource? _http;

    /// <summary>
    /// What the first successful HTTP response said (Content-Disposition name, media type, length); null for a file, or before
    /// a response. Safe to read from any thread (see <see cref="ResilientHttpSource.FirstResponse"/>).
    /// </summary>
    public HttpResponseInfo? FirstResponse => _http?.FirstResponse;

    /// <summary>
    /// The http source under the read-ahead, for the stats panel's counters (<see cref="ResilientHttpSource.BytesDelivered"/>,
    /// <see cref="ResilientHttpSource.RetryCount"/>: thread-safe reads, never a read of the bytes); null for a file.
    /// </summary>
    internal ResilientHttpSource? Http => _http;

    // The codec of each subtitle file track (by stream index), from the file's extension.
    readonly IReadOnlyDictionary<int, string> _fileCodecs;

    /// <summary>
    /// A subtitle track's codec name, for the stats panel: a file track's from its extension (<c>subrip</c>, <c>ass</c>,
    /// <c>ssa</c>, <c>webvtt</c>), an embedded track's as the demuxer reported it; null for none or unknown.
    /// </summary>
    public string? SubtitleCodec(SubtitleTrack? track) => track switch
    {
        null => null,
        { IsFile: true } => _fileCodecs.TryGetValue(track.StreamIndex, out var codec) ? codec : null,
        _ => Source.SubtitleCodec(track.StreamIndex),
    };

    /// <summary>
    /// The media's size in bytes: the first response's length when known (&gt; 0) for http, the file's length for a file;
    /// null when unknown. Taken once, on the worker that opened the pipeline.
    /// </summary>
    public long? ContentLength { get; }

    /// <summary>The <see cref="RetryPoint"/> epoch this pipeline was opened in: its failures are captured with it.</summary>
    public int RetryEpoch { get; set; }

    public MediaPlaybackItem Item { get; }

    /// <summary>Which subtitle track's cues reach the screen (UI thread).</summary>
    public CueRouter Router { get; }

    /// <summary>The audio and subtitle choice (UI thread).</summary>
    public TrackSelection Selection { get; }

    /// <summary>
    /// On a worker (MTA) thread: opens the source, builds the media source with one subtitle track per text subtitle track
    /// (app-presented once opened), then the playback item, then subscribes to the cues. That is the order, and the kind of
    /// thread, the M3 spike proved: tracks added to <c>ExternalTimedMetadataTracks</c> before the item is built, and
    /// <c>AddCue</c> from MTA threads other than the creating one. Tracks created on the UI (STA) thread instead could make
    /// <c>AddCue</c> marshal to the UI thread from the pump while it holds the source's cue lock. The cues raised so far are
    /// replayed to the handler here, on this thread; later ones come on the pump thread.
    /// <para>
    /// For a local file, the subtitle files next to it (<see cref="ReadSubtitleFiles"/>) join as tracks after the embedded
    /// ones, before the item is built, with all their cues added once the pipeline exists. <see cref="Tracks"/> is the
    /// catalog with them, which the selection and the router are built on.
    /// </para>
    /// <para>
    /// <paramref name="carry"/> (Retry) puts the carried audio stream first and restores the subtitle choice; without it the
    /// audio is the ranked pick and the subtitles follow the rule. <paramref name="audioOffset"/> (M9) is the window's audio
    /// sync offset, wanted and in effect from the first sample (ignored by an item it can't apply to). <paramref name="isCurrent"/>
    /// tells a cue that reaches the UI thread whether this pipeline is still the window's.
    /// </para>
    /// <para>
    /// HLS and DASH (<see cref="AdaptiveStreams"/>) throw <see cref="UnsupportedMediaException"/> with
    /// <see cref="ErrorMessages.UnsupportedStreamType"/>: by the URL before any request, or by the first response's media type
    /// when the open fails (the original failure is logged first).
    /// </para>
    /// <para>
    /// <paramref name="sourceState"/> hears an HTTP source's every state change from its creation, before any pipeline exists
    /// (the demuxer's probe reading the first bytes can stall inside this call), and for the source's life after. It is
    /// raised on the source's threads: the handler must be quick and marshal to the UI itself. A local file raises nothing.
    /// </para>
    /// </summary>
    public static MediaPipeline Open(
        string location, PlaybackEnvironment env, TrackCarry? carry, TimeSpan audioOffset, DispatcherQueue ui,
        Func<MediaPipeline, bool> isCurrent, Action<SourceState>? sourceState = null)
    {
        if (AdaptiveStreams.IsAdaptive(location, null))
        {
            AppLog.Info("open: an HLS or DASH address, not opened (no request made)");
            throw new UnsupportedMediaException(ErrorMessages.UnsupportedStreamType);
        }
        // A file that is missing, a folder, empty or unreadable fails here with its own line ("Marquee can't open this file",
        // no Retry), before the byte source (whose full-path step would otherwise fail as "unexpected").
        if (LocalSource.IsLocal(location)) LocalSource.Check(location);
        var (bytes, http, file) = CreateByteSource(location, sourceState);
        MarqueeSource source;
        try
        {
            // Takes ownership of the byte source: it is disposed before Open throws (its first response stays readable).
            // The audio offset (M9) is in effect from the first sample, with no seek.
            source = MarqueeSource.Open(bytes, env, carry?.Audio?.StreamIndex, audioOffset);
        }
        catch (Exception ex) when (AdaptiveStreams.IsAdaptive(location, http?.FirstResponse?.MediaType))
        {
            AppLog.Info($"open: the server answered with an HLS or DASH media type ({http?.FirstResponse?.MediaType}); " +
                $"the open failed with {ex.GetType().Name}: {ex.Message}");
            throw new UnsupportedMediaException(ErrorMessages.UnsupportedStreamType);
        }
        catch (Exception ex) when (LocalSource.IsUnopenableMedia(location, ex))
        {
            // A local file that isn't media (or is corrupt): "Marquee can't open this file", no Retry, like a missing one.
            AppLog.Info($"open: the file isn't playable media: {ex.Message}");
            throw new UnopenableFileException(location, ex);
        }
        long? contentLength = http is not null
            ? http.FirstResponse is { Length: > 0 } response ? response.Length : null
            : FileLength(file);
        try
        {
            // Set below, before any cue can enter (cues enter only once the item plays).
            MediaPipeline? pipeline = null;
            var media = MediaSource.CreateFromMediaStreamSource(source.Mss);
            var tracks = new Dictionary<int, TimedMetadataTrack>();

            // Every subtitle track, embedded or file, is added on its own: one that fails is left out of the catalog.
            bool AddTrack(SubtitleTrack sub)
            {
                try
                {
                    var track = new TimedMetadataTrack(
                        sub.StreamIndex.ToString(CultureInfo.InvariantCulture), LanguageTag.Primary(sub.Language) ?? "und", TimedMetadataKind.Subtitle)
                    {
                        Label = sub.Label,
                    };
                    int stream = sub.StreamIndex;
                    track.CueEntered += (_, e) => pipeline?.OnCueEntered(stream, e.Cue);
                    track.CueExited += (_, e) => pipeline?.OnCueExited(stream, e.Cue);
                    media.ExternalTimedMetadataTracks.Add(track);
                    tracks.Add(stream, track);
                    return true;
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"subtitles: track {sub.Label} skipped: {ex.GetType().Name}");
                    return false;
                }
            }

            var embedded = source.Tracks.Subtitles.Where(AddTrack).ToList();
            // Subtitle files next to a local video (file is its full path): read whole, before the item is built (the M3 rule).
            var files = file is null ? [] : ReadSubtitleFilesGuarded(file);
            var withFiles = files.Where(f => AddTrack(f.Track)).ToList();
            var catalog = (source.Tracks with { Subtitles = embedded }).WithFiles([.. withFiles.Select(f => f.Track)]);

            var item = new MediaPlaybackItem(media);
            var selection = carry is null
                ? new TrackSelection(catalog, env.PreferredLanguage, source.SelectedAudio)
                : new TrackSelection(
                    catalog, env.PreferredLanguage, source.SelectedAudio, carry.Subtitle, carry.SubtitleExplicit, carry.LastSubtitle);
            pipeline = new MediaPipeline(
                source, catalog, item, tracks, new CueRouter(catalog.Subtitles), selection, ui, isCurrent, http, contentLength,
                withFiles.ToDictionary(f => f.Track.StreamIndex, f => f.Codec));
            // A file track's cues are all added up front, through the path the embedded cues take (no per-cue lines).
            foreach (var f in withFiles)
            {
                foreach (var cue in f.Cues) pipeline.AddCue(tracks, cue, detail: false);
                AppLog.Info($"subtitles: file track {f.Track.Label} (stream {f.Track.StreamIndex}): {f.Cues.Count} cues");
            }
            source.SubtitleCueReady += pipeline._cueHandler;
            return pipeline;
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    /// <summary>Subscribes the window's handlers to the source's events (UI thread); <see cref="Dispose"/> unsubscribes them.</summary>
    public void Subscribe(SourceHandlers handlers)
    {
        _handlers = handlers;
        Source.Log += handlers.Log;
        Source.SourceStateChanged += handlers.SourceStateChanged;
        Source.StarvationChanged += handlers.StarvationChanged;
        Source.SeekLanded += handlers.SeekLanded;
        Source.SeekFailed += handlers.SeekFailed;
        Source.AudioSwitched += handlers.AudioSwitched;
        Source.Ended += handlers.Ended;
    }

    /// <summary>Draws the router's text with <paramref name="show"/> (the subtitle line); unwired by <see cref="Dispose"/>.</summary>
    public void ShowSubtitlesWith(Action<string?> show)
    {
        _textShown = show;
        Router.TextChanged += show;
    }

    /// <summary>
    /// Draws the router's picture with <paramref name="show"/> (the window's store lookup and the picture overlay), and hands
    /// <paramref name="imagesArrived"/> each event id whose images reach the store (<see cref="ImageStore.ImagesArrived"/>:
    /// raised on the pump thread, queued here to the UI thread, dropped once this pipeline is no longer the window's; a
    /// handler's exception is logged, never thrown). Both are raised on the UI thread and unwired by <see cref="Unsubscribe"/>.
    /// </summary>
    public void ShowPicturesWith(Action<ShownPicture?> show, Action<long> imagesArrived)
    {
        _pictureShown = show;
        Router.PictureChanged += show;
        _imagesArrived = id =>
        {
            // The pump's put must go on whatever happens here: the store would log and swallow it, but nothing is thrown.
            try
            {
                _ui.TryEnqueue(() =>
                {
                    try
                    {
                        if (_isCurrent(this)) imagesArrived(id);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn($"picture: drawing the late images of event {id} failed: {ex.Message}");
                    }
                });
            }
            catch (Exception)
            {
                // The dispatcher is gone (the window closed): nothing to draw.
            }
        };
        Source.Pictures.ImagesArrived += _imagesArrived;
    }

    /// <summary>
    /// Unsubscribes what this pipeline wired: the window's handlers but the log (so the source's teardown is still logged;
    /// <see cref="Dispose"/> drops it after), the cue handler, the subtitle line, the picture overlay, the store's late
    /// images and its presented track. The source stays open (<see cref="Dispose"/> closes it); a second call does nothing.
    /// </summary>
    public void Unsubscribe()
    {
        if (_handlers is { } h)
        {
            Source.SourceStateChanged -= h.SourceStateChanged;
            Source.StarvationChanged -= h.StarvationChanged;
            Source.SeekLanded -= h.SeekLanded;
            Source.SeekFailed -= h.SeekFailed;
            Source.AudioSwitched -= h.AudioSwitched;
            Source.Ended -= h.Ended;
        }
        Source.SubtitleCueReady -= _cueHandler;
        if (_textShown is { } show)
        {
            Router.TextChanged -= show;
            _textShown = null;
        }
        if (_pictureShown is { } picture)
        {
            Router.PictureChanged -= picture;
            _pictureShown = null;
        }
        if (_imagesArrived is { } arrived)
        {
            Source.Pictures.ImagesArrived -= arrived;
            _imagesArrived = null;
        }
        Router.PresentedChanged -= Source.Pictures.SetPresented;
    }

    /// <summary>
    /// Unsubscribes (<see cref="Unsubscribe"/>), then disposes the source, which stops the pump and ends any pending sample
    /// request. Take the item off the player first (<c>Source = null</c>), so Media Foundation stops asking for samples.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Unsubscribe();
        Source.Dispose();
        if (_handlers is { } h) Source.Log -= h.Log;
        _handlers = null;
    }

    /// <summary>
    /// At MediaOpened (on a Media Foundation thread): every subtitle track becomes app-presented, so every track's cues enter
    /// and exit, and switching is only <see cref="CueRouter.Show"/>. The spike set the mode after MediaOpened.
    /// </summary>
    public void PresentSubtitleTracks()
    {
        try
        {
            var list = Item.TimedMetadataTracks;
            for (uint i = 0; i < list.Count; i++)
                list.SetPresentationMode(i, TimedMetadataTrackPresentationMode.ApplicationPresented);
            var modes = Enumerable.Range(0, list.Count).Select(i => list.GetPresentationMode((uint)i));
            AppLog.Info($"subtitle tracks: {list.Count} presented by the app [{string.Join(", ", modes)}]");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"subtitle tracks: setting the presentation mode failed: {ex.Message}");
        }
    }

    /// <summary>
    /// A cue from the source, on the pump thread (or the subscribing worker, for the replay), under the source's cue lock: it
    /// must be quick and do no file I/O (its log lines are queued to the UI thread). A cue that began before the 0-based origin
    /// is shown from 0, or dropped when it ended by then.
    /// </summary>
    void AddCue(IReadOnlyDictionary<int, TimedMetadataTrack> tracks, SubtitleCue raw, bool detail = true)
    {
        if (SubtitleCue.ClampToOrigin(raw) is not { } cue)
        {
            if (detail) DetailLater($"subtitle cue dropped: stream {raw.StreamIndex} ended before the start ({raw.Start.TotalSeconds:0.###} s +{raw.Duration.TotalSeconds:0.###} s)");
            return;
        }
        if (!tracks.TryGetValue(cue.StreamIndex, out var track)) return;
        var id = CueId.Format(cue, Interlocked.Increment(ref _cueCount));
        try
        {
            var timed = new TimedTextCue { Id = id, StartTime = cue.Start, Duration = cue.Duration };
            // A picture cue has no lines: its id names its event in Source.Pictures.
            if (!cue.IsPicture)
                foreach (var line in cue.Text.Split('\n')) timed.Lines.Add(new TimedTextLine { Text = line });
            track.AddCue(timed);
            // The router learns of every added picture cue (for its suspects; UI thread only). This pipeline owns the router, so
            // the note is queued whether or not the pipeline is current yet (the replay runs before it is).
            if (cue.IsPicture)
            {
                var (stream, start) = (cue.StreamIndex, cue.Start);
                _ui.TryEnqueue(() => Router.NotePictureAdded(stream, start));
            }
            if (detail) DetailLater($"subtitle cue added: {id} ({cue.Start.TotalSeconds:0.###} s +{cue.Duration.TotalSeconds:0.###} s)");
        }
        catch (Exception ex)
        {
            LogLater($"subtitle cue {id} not added: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// On a Media Foundation thread: reads the cue here, then hands plain values to the UI thread (never waits for it). A
    /// picture cue (its id says so) moves the store's playhead to its start here (thread-safe), then enters the router as a
    /// picture.
    /// </summary>
    void OnCueEntered(int stream, IMediaCue cue)
    {
        var id = cue.Id;
        var info = CueId.Parse(id);
        if (info is { PictureId: { } pictureId } picture)
        {
            Source.Pictures.SetPlayhead(picture.Start);
            _ui.TryEnqueue(() =>
            {
                if (!_isCurrent(this)) return;
                switch (Router.EnterPicture(stream, id, picture.Start, pictureId, picture.IsClear, picture.OpenEnded))
                {
                    case PictureEntry.SkippedPastRead:
                        AppLog.Detail($"picture: skipped event {pictureId} after a seek past the read position");
                        return;
                    case PictureEntry.SkippedEndUnread:
                        AppLog.Detail($"picture: skipped event {pictureId} (its end was never read)");
                        return;
                }
                AppLog.Detail($"subtitle cue entered: {id}{(Router.IsPresented(stream) ? " (shown)" : "")}");
            });
            return;
        }
        var text = cue is TimedTextCue timed ? string.Join("\n", timed.Lines.Select(l => l.Text)) : "";
        _ui.TryEnqueue(() =>
        {
            if (!_isCurrent(this)) return;
            Router.Enter(stream, id, text, replacedByNext: info?.OpenEnded ?? false);
            AppLog.Detail($"subtitle cue entered: {id}{(Router.IsPresented(stream) ? " (shown)" : "")}");
        });
    }

    void OnCueExited(int stream, IMediaCue cue)
    {
        var id = cue.Id;
        _ui.TryEnqueue(() =>
        {
            if (!_isCurrent(this)) return;
            Router.Exit(stream, id);
            AppLog.Detail($"subtitle cue exited: {id}");
        });
    }

    /// <summary>Logs from a thread that must not do file I/O (it holds a lock): queued to the UI thread, stamped now.</summary>
    void LogLater(string message)
    {
        var at = DateTime.Now;
        try { _ui.TryEnqueue(() => AppLog.Info($"{message} (at {at:HH:mm:ss.fff})")); }
        catch { /* diagnostics only */ }
    }

    /// <summary>A per-cue line, as <see cref="LogLater"/> but detailed (<c>--log</c> only): nothing is queued without it.</summary>
    void DetailLater(string message)
    {
        if (!AppLog.Detailed) return;
        var at = DateTime.Now;
        try { _ui.TryEnqueue(() => AppLog.Detail($"{message} (at {at:HH:mm:ss.fff})")); }
        catch { /* diagnostics only */ }
    }

    /// <summary>A subtitle file's codec name, as FFmpeg would name it, from its extension (<see cref="SidecarFiles.Extensions"/>).</summary>
    static string FileCodec(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".srt" => "subrip",
        ".vtt" => "webvtt",
        ".ass" => "ass",
        ".ssa" => "ssa",
        var other => other.TrimStart('.'),
    };

    /// <summary>
    /// <see cref="ReadSubtitleFiles"/>, which never fails the open: anything it throws is logged by type (a message may carry a
    /// path) and gives no file tracks.
    /// </summary>
    static List<(SubtitleTrack Track, IReadOnlyList<SubtitleCue> Cues, string Codec)> ReadSubtitleFilesGuarded(string videoPath)
    {
        try { return ReadSubtitleFiles(videoPath); }
        catch (Exception ex)
        {
            AppLog.Warn($"subtitles: files not read: {ex.GetType().Name}");
            return [];
        }
    }

    /// <summary>
    /// The subtitle files next to the video at <paramref name="videoPath"/> (a full path), each read whole into cues, as file
    /// tracks (stream 1000 + its place in the found list, so a Retry finds the same index). A file with no cues is dropped;
    /// a file that fails is skipped. Both are logged; neither fails the open.
    /// <para>
    /// The cue times are used as they are, not shifted by the source's start position as embedded cues are: a subtitle
    /// file's 0 is the video's first frame (it knows nothing of the container's clock), and Media Foundation's 0-based
    /// timeline puts its 0 at the first sample too. An MPEG-TS file that starts at 1.4 s still shows a file cue at 00:00:05
    /// five seconds in, where the position reads 0:05.
    /// </para>
    /// </summary>
    static List<(SubtitleTrack Track, IReadOnlyList<SubtitleCue> Cues, string Codec)> ReadSubtitleFiles(string videoPath)
    {
        var result = new List<(SubtitleTrack, IReadOnlyList<SubtitleCue>, string)>();
        var found = SidecarFiles.FindOnDisk(videoPath, m => AppLog.Info($"subtitles: {m}"));
        for (int i = 0; i < found.Count; i++)
        {
            var file = found[i];
            try
            {
                var track = TrackCatalog.FileTrack(file, i);
                var cues = SidecarReader.Read(file, track.StreamIndex, m => AppLog.Info($"subtitles: {m}"));
                if (cues.Count == 0)
                {
                    AppLog.Info($"subtitles: file {Path.GetFileName(file.Path)} dropped: no cues");
                    continue;
                }
                result.Add((track, cues, FileCodec(file.Path)));
            }
            catch (Exception ex)
            {
                AppLog.Warn($"subtitles: track {file.Label} skipped: {ex.GetType().Name}");
            }
        }
        if (found.Count > 0) AppLog.Info($"subtitles: {found.Count} file(s) next to the video, {result.Count} with cues");
        return result;
    }

    /// <summary>The byte source for <paramref name="source"/>, with the http source under its read-ahead, or the file's full path.</summary>
    static (IByteSource Bytes, ResilientHttpSource? Http, string? File) CreateByteSource(
        string source, Action<SourceState>? sourceState)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            var path = Path.GetFullPath(source);
            return (new FileByteSource(path), null, path);
        }

        var http = new ResilientHttpSource(uri, ResilienceOptions.Default);
        // Raised on the read-ahead thread: AppLog is lock-protected, and the source swallows a throwing handler.
        http.StateChanged += state => AppLog.Info($"source: {Describe(state)}");
        // Subscribed before the first read: a stall during the open (inside MarqueeSource.Open) reaches the window too.
        if (sourceState is not null) http.StateChanged += sourceState;
        return (new ReadAheadSource(http, ResilienceOptions.Default.ReadAheadBytes), http, null);
    }

    /// <summary>The file's length in bytes, or null when it is empty or can't be read.</summary>
    static long? FileLength(string? path)
    {
        if (path is null) return null;
        try
        {
            var length = new FileInfo(path).Length;
            return length > 0 ? length : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            AppLog.Warn($"open: the file's length could not be read: {ex.GetType().Name}");
            return null;
        }
    }

    internal static string Describe(SourceState state) => state switch
    {
        SourceState.Retrying r => $"retrying (attempt {r.Attempt}): {r.Reason}",
        SourceState.Failed f => $"gave up: {f.Reason}",
        SourceState.Streaming => "streaming again",
        _ => state.ToString(),
    };
}
