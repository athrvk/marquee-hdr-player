using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using Marquee.Core.IO;
using Marquee.Core.Native;

namespace Marquee.Core.Demux;

/// <summary>
/// Demuxes a container (MKV, MP4, ...) with libavformat, reading only through an <see cref="IByteSource"/>
/// via a custom AVIO context; FFmpeg never opens a file or the network itself.
/// <para>
/// Ownership: the caller owns the source and must keep it alive until this demuxer is disposed.
/// Threading: one thread (the demux thread) calls every member, including <see cref="Dispose"/>.
/// To wake a blocked read from elsewhere without ending playback (e.g. for a seek), call the source's
/// <see cref="IByteSource.InterruptRead"/>: the blocked call throws <see cref="ReadInterruptedException"/> and the
/// demuxer stays usable. To abort for good, dispose the source; the blocked call then throws, and the
/// demux thread disposes the demuxer afterwards.
/// </para>
/// <para>
/// Interrupts: after a <see cref="ReadInterruptedException"/> the demuxer reads nothing until a <see cref="Seek"/>
/// succeeds (every <see cref="TryReadPacket"/> throws it again). With a sticky source (<see cref="ReadAheadSource"/>),
/// follow the consumer protocol on <see cref="IByteSource.InterruptRead"/>:
/// <list type="number">
/// <item>the requester records its reason (e.g. the pending seek) and calls <c>InterruptRead</c> under one consumer
/// lock; the demux thread calls <c>ClearInterrupt</c> and takes the reason under that same lock (lock order: the
/// consumer's lock, then the source's), so no interrupt outlives its reason; a newer reason replacing one not yet taken
/// (a retargeted seek) is recorded and interrupted the same way, and an interrupted <see cref="Seek"/> is then simply
/// followed by the newer one;</item>
/// <item>if <see cref="TryReadPacket"/> throws <see cref="ReadInterruptedException"/> with no reason pending (a phantom),
/// recover by seeking to the current resume point; reading again would only throw again, forever.</item>
/// </list>
/// Never interrupt a source that cannot seek (<see cref="IByteSource.CanSeek"/> false): the required Seek then fails
/// (<c>ESPIPE</c>), so an interrupted demuxer could never read again.
/// </para>
/// <para>
/// Source failures surface from <see cref="Open"/>, <see cref="TryReadPacket"/> and <see cref="Seek"/>
/// as the source's own exception (typically <see cref="SourceFailedException"/>).
/// </para>
/// </summary>
public sealed unsafe class MediaDemuxer : IDisposable
{
    private const int EAGAIN = 11;
    private const int EPERM = 1;
    private const long TicksPerSecond = TimeSpan.TicksPerSecond;

    /// <summary>
    /// Demuxers allowed to open a Marquee source: single-file containers and raw audio that read only from
    /// their own I/O context. Playlist or reference formats (concat, hls, dash, ...) are refused.
    /// </summary>
    internal const string FormatWhitelist =
        "matroska,webm,mov,mp4,m4a,mpegts,avi,flv,ogg,wav,flac,mp3,aac,ac3,eac3,truehd,dts";

    /// <summary>Matches no FFmpeg protocol, so any protocol open (in this or a nested context) is refused.</summary>
    private const string NoProtocols = "none";

    // Rooted for the process lifetime: every format context points at it.
    private static readonly AVFormatContext_io_open DenyIoOpen = RefuseNestedOpen;

    private readonly AvioBridge _bridge;
    private AVFormatContext* _format;
    private AVPacket* _packet;
    private bool _eof;

    // Set when a read was interrupted mid-parse (the demuxer's state is then undefined, e.g. matroska's resync can
    // mark itself done, which would read as a false EOF); cleared only by a successful Seek.
    private bool _mustSeek;

    // Packets PeekFirstPacket read ahead, or an MPEG-TS seek probe kept (see Seek), replayed first by TryReadPacket and
    // dropped by the next Seek; and their total size.
    private readonly Queue<DemuxPacket> _kept = new();
    private long _keptBytes;

    // MPEG-TS: a seek probes for its landing keyframe (see Seek).
    private readonly bool _isMpegTs;

    // The last error FFmpeg gave for a packet read that no source failure explained (a probe pass ends on it; see ReadPass).
    private InvalidDataException? _unparseable;

    private MediaDemuxer(AvioBridge bridge, AVFormatContext* format)
    {
        _bridge = bridge;
        _format = format;
        _packet = ffmpeg.av_packet_alloc();
        if (_packet == null) throw new OutOfMemoryException("av_packet_alloc failed");

        var streams = new StreamInfo[format->nb_streams];
        for (int i = 0; i < streams.Length; i++) streams[i] = DescribeStream(format->streams[i]);
        Streams = streams;

        Duration = format->duration != ffmpeg.AV_NOPTS_VALUE && format->duration > 0
            ? TimeSpan.FromTicks(Rescale(format->duration, 1, ffmpeg.AV_TIME_BASE))
            : TimeSpan.Zero;

        StartTime = format->start_time != ffmpeg.AV_NOPTS_VALUE
            ? TimeSpan.FromTicks(Rescale(format->start_time, 1, ffmpeg.AV_TIME_BASE))
            : null;

        Title = Tag(format->metadata, "title")?.Trim() is { Length: > 0 } title ? title : null;
        Chapters = ReadChapters(format); // here, on the opening thread, before the pump exists: nothing else ever reads them

        FormatName = format->iformat == null ? "" : Marshal.PtrToStringAnsi((IntPtr)format->iformat->name) ?? "";
        LoadsIndexOnFirstSeek = FormatName.Split(',').Contains("matroska", StringComparer.Ordinal);
        _isMpegTs = FormatName.Split(',').Contains("mpegts", StringComparer.Ordinal);
    }

    /// <summary>The container's own title tag (e.g. Matroska's), trimmed; null when absent or blank. Set at <see cref="Open"/>, never changes.</summary>
    public string? Title { get; }

    /// <summary>
    /// The container's chapters in stream time (the packets' time domain), as written: unsorted if the file is, ends and titles
    /// possibly missing. Read once in the constructor and immutable, so no thread reads the demuxer for them later.
    /// </summary>
    public IReadOnlyList<DemuxChapter> Chapters { get; }

    private static DemuxChapter[] ReadChapters(AVFormatContext* format)
    {
        var count = (int)format->nb_chapters;
        if (count <= 0 || format->chapters == null) return [];
        var chapters = new DemuxChapter[count];
        for (var i = 0; i < count; i++)
        {
            var chapter = format->chapters[i];
            var title = Tag(chapter->metadata, "title")?.Trim();
            chapters[i] = new DemuxChapter(
                ToTime(chapter->start, chapter->time_base),
                chapter->end != ffmpeg.AV_NOPTS_VALUE ? ToTime(chapter->end, chapter->time_base) : null,
                string.IsNullOrEmpty(title) ? null : title);
        }
        return chapters;
    }

    /// <summary>The FFmpeg input format's name, e.g. <c>matroska,webm</c> or <c>mov,mp4,m4a,3gp,3g2,mj2</c>.</summary>
    internal string FormatName { get; }

    /// <summary>
    /// The container's seek index is read by the first <see cref="Seek"/>, not at <see cref="Open"/>: Matroska and WebM,
    /// whose Cues usually sit at the tail (FFmpeg defers reading them to the first seek). Interrupting that first seek can
    /// lose the index for the session, so a caller must not interrupt it on purpose (a retargeted seek waits for it).
    /// </summary>
    internal bool LoadsIndexOnFirstSeek { get; }

    public IReadOnlyList<StreamInfo> Streams { get; }

    /// <summary>Container duration, or <see cref="TimeSpan.Zero"/> when unknown.</summary>
    public TimeSpan Duration { get; }

    /// <summary>
    /// The container's first timestamp over all streams (same time domain as <see cref="DemuxPacket.Timestamp"/>),
    /// or null when unknown. See <see cref="StreamInfo.StartTime"/> for one stream's.
    /// </summary>
    public TimeSpan? StartTime { get; }

    /// <summary>
    /// Opens the container and reads its stream info. Throws <see cref="ReadInterruptedException"/> if the source's
    /// <see cref="IByteSource.InterruptRead"/> ended a read during the open (nothing is left open),
    /// <see cref="InvalidDataException"/> for unreadable input, or the source's own failure exception.
    /// <para>
    /// To retry after <see cref="ReadInterruptedException"/>, first call <c>source.ClearInterrupt()</c> (a sticky
    /// interrupt may still be pending) and <c>source.Seek(0)</c>: the open read part of the source, and a new open
    /// assumes the source is at offset 0.
    /// </para>
    /// </summary>
    public static MediaDemuxer Open(IByteSource source) => Open(source, FormatWhitelist);

    /// <summary>
    /// <see cref="Open(IByteSource)"/> with another demuxer whitelist (FFmpeg's comma-separated input format names), e.g. the
    /// subtitle-file reader's text formats. Only formats in it can open the source; the other safeguards are the same.
    /// </summary>
    internal static MediaDemuxer Open(IByteSource source, string formatWhitelist)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(formatWhitelist);
        FFmpegRuntime.Initialize();

        var bridge = new AvioBridge(source);
        AVFormatContext* format = null;
        try
        {
            format = ffmpeg.avformat_alloc_context();
            if (format == null) throw new OutOfMemoryException("avformat_alloc_context failed");
            format->pb = bridge.Context;
            format->flags |= ffmpeg.AVFMT_FLAG_CUSTOM_IO;

            // FFmpeg reads only through the source. Three layers:
            // - io_open refuses nested opens a demuxer makes through this context (hls/dash segments, mov drefs);
            // - the protocol whitelist matches nothing; it is copied into nested format contexts (e.g. concat's,
            //   which use their own default io_open), so no protocol handler can open there either;
            // - only self-contained demuxers are accepted at all.
            // avformat_free_context frees the whitelist strings.
            format->io_open = DenyIoOpen;
            format->protocol_whitelist = ffmpeg.av_strdup(NoProtocols);
            format->format_whitelist = ffmpeg.av_strdup(formatWhitelist);
            if (format->protocol_whitelist == null || format->format_whitelist == null)
                throw new OutOfMemoryException("av_strdup failed");

            // On failure avformat_open_input frees the format context and nulls the pointer (not our pb).
            int ret = ffmpeg.avformat_open_input(&format, null, null, null);
            bridge.ThrowIfInterrupted();
            if (ret < 0)
            {
                bridge.ThrowIfFailed();
                throw new InvalidDataException($"FFmpeg could not open the input: {ErrorText(ret)}");
            }

            ret = ffmpeg.avformat_find_stream_info(format, null);
            bridge.ThrowIfInterrupted();
            bridge.ThrowIfReadFailed();
            if (ret < 0)
            {
                bridge.ThrowIfFailed();
                throw new InvalidDataException($"FFmpeg could not read stream info: {ErrorText(ret)}");
            }

            bridge.ClearSeekError();
            return new MediaDemuxer(bridge, format);
        }
        catch
        {
            if (format != null) ffmpeg.avformat_close_input(&format);
            bridge.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Makes only the given streams return packets: every other stream gets <c>AVDISCARD_ALL</c>, so FFmpeg
    /// skips its data, and <see cref="TryReadPacket"/> also drops any of its packets FFmpeg had already buffered
    /// (while probing). Throws <see cref="ArgumentOutOfRangeException"/> for an index that is not in <see cref="Streams"/>.
    /// </summary>
    public void SetActiveStreams(IReadOnlySet<int> streamIndices)
    {
        ObjectDisposedException.ThrowIf(_format == null, this);
        ArgumentNullException.ThrowIfNull(streamIndices);
        foreach (int index in streamIndices)
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)Streams.Count, nameof(streamIndices));

        // Streams that appear after Open (not in Streams) are turned off too.
        for (int i = 0; i < _format->nb_streams; i++)
            _format->streams[i]->discard = streamIndices.Contains(i) ? AVDiscard.AVDISCARD_DEFAULT : AVDiscard.AVDISCARD_ALL;
    }

    /// <summary>
    /// Reads the next packet that has a timestamp (packets with neither PTS nor DTS are skipped, and so are packets
    /// of streams turned off by <see cref="SetActiveStreams"/>).
    /// Returns false at the end of the stream, and keeps returning false afterwards. Packets a
    /// <see cref="PeekFirstPacket"/> kept come first, in order (those of streams turned off since are skipped).
    /// <para>
    /// Throws <see cref="ReadInterruptedException"/> when the source's <see cref="IByteSource.InterruptRead"/> ended a
    /// read during this call. That is not a failure and not the end of the stream: the demuxer stays usable, but it was
    /// stopped mid-packet, so it must <see cref="Seek"/> before reading on. Until a Seek succeeds, every call throws
    /// <see cref="ReadInterruptedException"/> again without reading (never a false end of stream).
    /// </para>
    /// </summary>
    public bool TryReadPacket(out DemuxPacket packet)
    {
        ObjectDisposedException.ThrowIf(_format == null, this);
        packet = null!;
        if (_mustSeek) throw new ReadInterruptedException();

        // Packets a peek read ahead come first, in order, before the end of the stream is honoured.
        while (_kept.TryDequeue(out var kept))
        {
            _keptBytes -= kept.Data.Length;
            if (_format->streams[kept.StreamIndex]->discard >= AVDiscard.AVDISCARD_ALL) continue;
            packet = kept;
            return true;
        }

        return ReadNext(out packet);
    }

    /// <summary>
    /// The guard on <see cref="PeekFirstPacket"/>: it stops reading ahead once the packets it keeps hold this many bytes.
    /// </summary>
    internal const long PeekLimitBytes = 16 * 1024 * 1024;

    /// <summary>
    /// The data of <paramref name="streamIndex"/>'s first packet, read before the playback pump starts (e.g. to tell ADTS
    /// from raw AAC by its first bytes), or null when the stream ends, or the packets kept hold
    /// <paramref name="maxBytes"/> or more, before one comes. Reads forward only (no seek, so it works on a source that
    /// can't seek): every packet it reads is kept, the stream's own included, and <see cref="TryReadPacket"/> returns
    /// them first, in order, so each packet is still read exactly once. A packet already kept (an earlier peek's) is
    /// found without reading. <see cref="Seek"/> drops what is kept, also when it fails. Same exceptions as
    /// <see cref="TryReadPacket"/>.
    /// </summary>
    internal byte[]? PeekFirstPacket(int streamIndex, long maxBytes = PeekLimitBytes)
    {
        ObjectDisposedException.ThrowIf(_format == null, this);
        if (_mustSeek) throw new ReadInterruptedException();
        foreach (var kept in _kept)
            if (kept.StreamIndex == streamIndex) return kept.Data;

        while (_keptBytes < maxBytes && ReadNext(out var packet))
        {
            _kept.Enqueue(packet);
            _keptBytes += packet.Data.Length;
            if (packet.StreamIndex == streamIndex) return packet.Data;
        }
        return null;
    }

    /// <summary>The next packet from FFmpeg (the body of <see cref="TryReadPacket"/>, without the kept packets).</summary>
    private bool ReadNext(out DemuxPacket packet)
    {
        packet = null!;
        if (_eof) return false;

        while (true)
        {
            _bridge.ClearSeekError();
            int ret = ffmpeg.av_read_frame(_format, _packet);
            if (ReadFaultForTests?.Invoke() == true)
            {
                if (ret >= 0) ffmpeg.av_packet_unref(_packet);
                ret = ffmpeg.AVERROR_INVALIDDATA;
            }

            // First, whatever ret is: an interrupted read can surface as any error, as EOF, or even with a packet.
            if (_bridge.TakeInterrupt())
            {
                if (ret >= 0) ffmpeg.av_packet_unref(_packet);
                _mustSeek = true;
                throw new ReadInterruptedException();
            }

            if (ret == ffmpeg.AVERROR(EAGAIN)) continue;
            if (ret < 0)
            {
                // An I/O failure can surface as AVERROR_EOF, so check the source first. Only a read failure
                // turns EOF into an exception: a failed probe seek must not break a normal end of stream.
                _bridge.ThrowIfReadFailed();
                if (ret == ffmpeg.AVERROR_EOF)
                {
                    _eof = true;
                    return false;
                }

                // Other errors may come from a failed seek inside the demuxer (mov seeks to each sample).
                _bridge.ThrowIfFailed();
                _unparseable = new InvalidDataException($"FFmpeg could not read a packet: {ErrorText(ret)}");
                throw _unparseable;
            }

            try
            {
                var stream = _format->streams[_packet->stream_index];
                if (stream->discard >= AVDiscard.AVDISCARD_ALL) continue;
                var created = CreatePacket(
                    _packet->stream_index,
                    new ReadOnlySpan<byte>(_packet->data, _packet->size),
                    _packet->pts,
                    _packet->dts,
                    _packet->duration,
                    (_packet->flags & ffmpeg.AV_PKT_FLAG_KEY) != 0,
                    stream->time_base);
                if (created is null) continue;
                packet = created;
                return true;
            }
            finally
            {
                ffmpeg.av_packet_unref(_packet);
            }
        }
    }

    /// <summary>
    /// Seeks backward to the keyframe at or before <paramref name="target"/>. A seek may read (e.g. a container's index);
    /// if such a read is interrupted it throws <see cref="ReadInterruptedException"/> (the demuxer then needs a Seek,
    /// as after an interrupted <see cref="TryReadPacket"/>), and the seek can simply be retried. Only a successful seek
    /// lets <see cref="TryReadPacket"/> read again after an interrupt. A negative target counts as 0.
    /// <para>
    /// The keyframe comes from the container's index, so how far before the target it is depends on the file: for
    /// video, up to a GOP. Audio-only Matroska files index only their cluster starts (FFmpeg's muxer writes a cluster
    /// about every 5 s, and with no video it adds a cue per cluster), so a seek can land up to a cluster early; trim to
    /// the target after reading (the playback pump does).
    /// </para>
    /// <para>
    /// MPEG-TS has no index: FFmpeg finds a byte position by timestamp and reading starts at whatever packet is there,
    /// so the first video keyframe can be well after the target. With an active video stream (not an attached picture),
    /// the seek probes (fix 0.8.1, F1). It reads ahead through the lowest-index such stream (the one the playback pump
    /// anchors on), keeping what it reads, while that stream's packets decode at or before the target, and lands on the
    /// last of its keyframes at or before the target (the stream's packets before that keyframe are dropped). A pass with
    /// no such keyframe (the first one is after the target, a packet decodes after the target before any, or the stream
    /// ends first) is too late: it drops its packets and the seek starts again from 2 s earlier, the step doubling each
    /// pass; a step that reaches the media's <see cref="StartTime"/> goes to the data start instead.
    /// </para>
    /// <para>
    /// A pass is taken as it is once it has landed, it started at the data start, it was
    /// the 6th pass, it has read about 64 MiB (it stops after the read that reaches <see cref="SeekProbeMaxBytes"/>), or
    /// FFmpeg could not parse the data. If a retried pass's FFmpeg seek fails (not an interrupt), the seek goes back to
    /// the previous pass's point and reads on from there, as without the probe. The accepted pass's packets are served
    /// first by <see cref="TryReadPacket"/>, as a peek's are, so each packet is still read once; until then they sit
    /// outside the playback pump's byte accounting (the pump drains them at once). An interrupted probe throws
    /// <see cref="ReadInterruptedException"/> like an interrupted seek, with nothing kept. Other containers and audio-only
    /// MPEG-TS read nothing more than FFmpeg's own seek does.
    /// </para>
    /// </summary>
    public void Seek(TimeSpan target)
    {
        ObjectDisposedException.ThrowIf(_format == null, this);
        // Read from the old position: dropped first, so a seek that fails or is interrupted can't serve them after it either.
        _kept.Clear();
        _keptBytes = 0;
        LastSeekProbePasses = 0;
        _bridge.ThrowIfReadFailed();
        _bridge.ClearSeekError();
        if (target < TimeSpan.Zero) target = TimeSpan.Zero;

        SeekFrame(target);
        if (ProbeStream() is { } video)
        {
            try
            {
                ProbeToKeyframe(target, video);
            }
            catch
            {
                // Interrupted (ReadNext has set _mustSeek) or failed: nothing read on a probe pass may be served.
                _kept.Clear();
                _keptBytes = 0;
                throw;
            }
        }

        _mustSeek = false;
    }

    /// <summary>
    /// One FFmpeg seek, backward from <paramref name="target"/>; on success the demuxer is no longer at the end of the
    /// stream. Throws <see cref="ReadInterruptedException"/> (and sets <see cref="_mustSeek"/>) if a read it made was
    /// interrupted, the source's failure, or <see cref="NotSupportedException"/>.
    /// </summary>
    private void SeekFrame(TimeSpan target)
    {
        // Same time domain as DemuxPacket.Timestamp (raw stream timestamps), in AV_TIME_BASE units.
        long ts = target.Ticks / (TicksPerSecond / ffmpeg.AV_TIME_BASE);

        int ret = ffmpeg.av_seek_frame(_format, -1, ts, ffmpeg.AVSEEK_FLAG_BACKWARD);
        if (_bridge.TakeInterrupt())
        {
            _mustSeek = true;
            throw new ReadInterruptedException();
        }

        if (ret < 0)
        {
            _bridge.ThrowIfFailed();
            throw new NotSupportedException($"FFmpeg could not seek to {target}: {ErrorText(ret)}");
        }

        _bridge.ClearSeekError();
        _eof = false;
    }

    /// <summary>
    /// The video stream a seek probes for its landing keyframe: MPEG-TS only, the lowest-index video stream that is
    /// active and not an attached picture; null when there is none (no probe).
    /// </summary>
    private int? ProbeStream()
    {
        if (!_isMpegTs) return null;
        for (int i = 0; i < _format->nb_streams; i++)
        {
            var stream = _format->streams[i];
            if (stream->codecpar->codec_type == AVMediaType.AVMEDIA_TYPE_VIDEO
                && stream->discard < AVDiscard.AVDISCARD_ALL
                && (stream->disposition & ffmpeg.AV_DISPOSITION_ATTACHED_PIC) == 0)
                return i;
        }
        return null;
    }

    /// <summary>
    /// The MPEG-TS landing probe (see <see cref="Seek"/>), after the first FFmpeg seek to <paramref name="target"/>
    /// succeeded. Leaves the accepted pass's packets kept; a pass that is retried drops its own.
    /// </summary>
    private void ProbeToKeyframe(TimeSpan target, int video)
    {
        const int MaxPasses = 6;
        // The media's first timestamp, in the target's time domain. Stepping back to it or below goes to 0, which FFmpeg's
        // timestamp search turns into the data start: seeking to the start time itself can land after the first keyframe,
        // whose DTS can be below the start (a B-frame stream's PTS-based start).
        var floor = StartTime is { } start && start > TimeSpan.Zero ? start : TimeSpan.Zero;
        var seekPoint = target;
        var previous = target;
        var step = TimeSpan.FromSeconds(2);
        for (int pass = 1; ; pass++)
        {
            if (pass > 1)
            {
                SeekProbeHook?.Invoke(SeekProbeStep.BeforeSeek, pass);
                try
                {
                    SeekFrame(seekPoint);
                }
                catch (Exception ex) when (ex is not ReadInterruptedException)
                {
                    // Never worse than without the probe: read on from the previous pass's landing.
                    LastSeekProbePasses = pass;
                    SeekProbeHook?.Invoke(SeekProbeStep.Fallback, pass);
                    _bridge.ClearSeekError();
                    SeekFrame(previous);
                    return;
                }
            }
            LastSeekProbePasses = pass;
            SeekProbeHook?.Invoke(SeekProbeStep.AfterSeek, pass);

            bool ends = ReadPass(target, video);
            SeekProbeHook?.Invoke(SeekProbeStep.AfterRead, pass);
            if (ends || seekPoint == TimeSpan.Zero || pass == MaxPasses) return;

            _kept.Clear();
            _keptBytes = 0;
            previous = seekPoint;
            seekPoint = seekPoint - step > floor ? seekPoint - step : TimeSpan.Zero;
            step *= 2;
        }
    }

    /// <summary>
    /// One probe pass's read; its packets are kept. It reads on while the packets of <paramref name="video"/> decode at or
    /// before <paramref name="target"/>, and lands on the last keyframe of that stream at or before the target: it stops at
    /// the first of the stream's keyframes after the target, or at the first of its packets whose DTS (else PTS) is after the
    /// target (any later keyframe's PTS is at least that DTS, so it would be after the target too). The stream's packets before
    /// the landing are dropped; the other streams' are kept from the pass's start (an audio packet's place in the file is not
    /// its time, and a subtitle display set can span the landing; the pump drops what ends before the start).
    /// <para>
    /// True when the pass ends the probe: it landed, or it hit a bound (it has read <see cref="SeekProbeLimitBytes"/> or more,
    /// or FFmpeg could not parse the data; with no landing, everything read is kept). False when the pass is too late: no
    /// keyframe at or before the target before it stopped, or before the stream ended. Interrupts and source failures throw,
    /// as from <see cref="TryReadPacket"/>, with nothing kept.
    /// </para>
    /// </summary>
    private bool ReadPass(TimeSpan target, int video)
    {
        long start = _bridge.BytesRead;
        var read = new List<DemuxPacket>();
        int landing = -1;
        bool ends;
        while (true)
        {
            DemuxPacket packet;
            try
            {
                if (!ReadNext(out packet))
                {
                    ends = landing >= 0;
                    break;
                }
            }
            catch (InvalidDataException ex) when (ReferenceEquals(ex, _unparseable))
            {
                ends = true;
                break;
            }

            read.Add(packet);
            if (packet.StreamIndex == video)
            {
                if (packet.IsKeyframe && packet.Timestamp <= target)
                {
                    landing = read.Count - 1;
                }
                else if (packet.IsKeyframe || (packet.DecodeTimestamp ?? packet.Timestamp) > target)
                {
                    ends = landing >= 0;
                    break;
                }
            }

            if (_bridge.BytesRead - start >= SeekProbeLimitBytes)
            {
                ends = true;
                break;
            }
        }

        for (int i = 0; i < read.Count; i++)
        {
            if (i < landing && read[i].StreamIndex == video) continue;
            _kept.Enqueue(read[i]);
            _keptBytes += read[i].Data.Length;
        }
        return ends;
    }

    /// <summary>
    /// The bound on the bytes one MPEG-TS seek probe pass reads (fix 0.8.1, F1): a pass stops after the read that reaches
    /// it, so it can go past it by one packet read.
    /// </summary>
    internal const long SeekProbeMaxBytes = 64L * 1024 * 1024;

    /// <summary>For tests: the probe pass byte bound (<see cref="SeekProbeMaxBytes"/> unless a test lowers it).</summary>
    internal long SeekProbeLimitBytes { get; set; } = SeekProbeMaxBytes;

    /// <summary>For tests: how many probe passes the last <see cref="Seek"/> ran (a retry whose seek failed included); 0 when it did not probe.</summary>
    internal int LastSeekProbePasses { get; private set; }

    /// <summary>For tests: the points of a seek probe that <see cref="SeekProbeHook"/> reports.</summary>
    internal enum SeekProbeStep
    {
        /// <summary>Before a retried pass's FFmpeg seek (pass 2 on; pass 1's is the seek itself).</summary>
        BeforeSeek,

        /// <summary>After a pass's FFmpeg seek succeeded, before it reads.</summary>
        AfterSeek,

        /// <summary>After a pass's read, before its packets are kept or dropped.</summary>
        AfterRead,

        /// <summary>A retried pass's FFmpeg seek failed: before the seek back to the previous pass's point.</summary>
        Fallback,
    }

    /// <summary>For tests: called at each <see cref="SeekProbeStep"/> with the pass number (from 1).</summary>
    internal Action<SeekProbeStep, int>? SeekProbeHook { get; set; }

    /// <summary>For tests: while it returns true, FFmpeg packet reads fail as data FFmpeg can't parse.</summary>
    internal Func<bool>? ReadFaultForTests { get; set; }

    /// <summary>For tests: how many packets are kept for replay (a peek's, or a seek probe's accepted pass).</summary>
    internal int KeptCount => _kept.Count;

    /// <summary>For tests: the AVIO context is flagged at end of file or failed (would stop or fail later reads).</summary>
    internal bool IoAtEndOrFailed
    {
        get
        {
            ObjectDisposedException.ThrowIf(_format == null, this);
            return _format->pb->eof_reached != 0 || _format->pb->error != 0;
        }
    }

    /// <summary>The PTS, else the DTS, as a time; null when both are <c>AV_NOPTS_VALUE</c>.</summary>
    internal static TimeSpan? ResolveTimestamp(long pts, long dts, AVRational timeBase)
    {
        long value = pts != ffmpeg.AV_NOPTS_VALUE ? pts : dts;
        if (value == ffmpeg.AV_NOPTS_VALUE) return null;
        return ToTime(value, timeBase);
    }

    /// <summary>Builds a packet, or returns null when it has no timestamp (such packets are skipped).</summary>
    internal static DemuxPacket? CreatePacket(
        int streamIndex, ReadOnlySpan<byte> data, long pts, long dts, long duration, bool isKeyframe, AVRational timeBase)
    {
        var timestamp = ResolveTimestamp(pts, dts, timeBase);
        if (timestamp is null) return null;

        TimeSpan? decodeTimestamp = dts != ffmpeg.AV_NOPTS_VALUE ? ToTime(dts, timeBase) : null;
        var packetDuration = duration > 0 ? ToTime(duration, timeBase) : TimeSpan.Zero;
        return new DemuxPacket(streamIndex, data.ToArray(), timestamp.Value, decodeTimestamp, packetDuration, isKeyframe);
    }

    public void Dispose()
    {
        if (_format == null) return;

        var packet = _packet;
        _packet = null;
        if (packet != null) ffmpeg.av_packet_free(&packet);

        // With AVFMT_FLAG_CUSTOM_IO, avformat_close_input leaves pb alone; the bridge frees it afterwards.
        var format = _format;
        _format = null;
        ffmpeg.avformat_close_input(&format);
        _bridge.Dispose();
    }

    private static TimeSpan ToTime(long value, AVRational timeBase)
    {
        if (timeBase.den == 0) return TimeSpan.Zero;
        return TimeSpan.FromTicks(Rescale(value, timeBase.num, timeBase.den));
    }

    /// <summary>value * num / den seconds, in ticks, without overflow and without native calls.</summary>
    private static long Rescale(long value, int num, int den)
    {
        var ticks = (Int128)value * num * TicksPerSecond / den;
        return ticks > long.MaxValue ? long.MaxValue : ticks < long.MinValue ? long.MinValue : (long)ticks;
    }

    private static StreamInfo DescribeStream(AVStream* stream)
    {
        var par = stream->codecpar;
        var kind = par->codec_type switch
        {
            AVMediaType.AVMEDIA_TYPE_VIDEO => StreamKind.Video,
            AVMediaType.AVMEDIA_TYPE_AUDIO => StreamKind.Audio,
            AVMediaType.AVMEDIA_TYPE_SUBTITLE => StreamKind.Subtitle,
            _ => StreamKind.Other,
        };

        var title = Tag(stream->metadata, "title");
        int disposition = stream->disposition;
        bool isCommentary = (disposition & ffmpeg.AV_DISPOSITION_COMMENT) != 0
            || (title?.Contains("commentary", StringComparison.OrdinalIgnoreCase) ?? false);

        var rate = stream->avg_frame_rate.num > 0 && stream->avg_frame_rate.den > 0
            ? stream->avg_frame_rate
            : stream->r_frame_rate;
        double frameRate = kind == StreamKind.Video && rate.num > 0 && rate.den > 0
            ? (double)rate.num / rate.den
            : 0;

        var layout = par->ch_layout;
        ulong mask = layout.order == AVChannelOrder.AV_CHANNEL_ORDER_NATIVE ? layout.u.mask : 0;

        var extraData = par->extradata != null && par->extradata_size > 0
            ? new ReadOnlySpan<byte>(par->extradata, par->extradata_size).ToArray()
            : [];

        return new StreamInfo(
            Index: stream->index,
            Kind: kind,
            CodecName: ffmpeg.avcodec_get_name(par->codec_id) ?? "unknown",
            Language: Tag(stream->metadata, "language"),
            Title: title,
            IsDefault: (disposition & ffmpeg.AV_DISPOSITION_DEFAULT) != 0,
            IsForced: (disposition & ffmpeg.AV_DISPOSITION_FORCED) != 0,
            IsCommentary: isCommentary,
            IsHearingImpaired: (disposition & ffmpeg.AV_DISPOSITION_HEARING_IMPAIRED) != 0,
            IsVisualImpaired: (disposition & ffmpeg.AV_DISPOSITION_VISUAL_IMPAIRED) != 0,
            Channels: layout.nb_channels,
            ChannelLayoutMask: mask,
            SampleRate: par->sample_rate,
            BitRate: par->bit_rate,
            Profile: par->profile,
            Width: par->width,
            Height: par->height,
            FrameRate: frameRate,
            ColorTransfer: (int)par->color_trc,
            ColorPrimaries: (int)par->color_primaries,
            ColorSpace: (int)par->color_space,
            ColorRange: (int)par->color_range,
            ExtraData: extraData,
            Dovi: ReadDovi(par),
            IsAttachedPicture: (disposition & ffmpeg.AV_DISPOSITION_ATTACHED_PIC) != 0,
            StartTime: stream->start_time != ffmpeg.AV_NOPTS_VALUE ? ToTime(stream->start_time, stream->time_base) : null,
            Mastering: ReadMastering(par),
            Light: ReadContentLight(par),
            DiscardedAtOpen: stream->discard >= AVDiscard.AVDISCARD_ALL);
    }

    /// <summary>
    /// The mastering display luminance from AVMasteringDisplayMetadata (libavutil/mastering_display_metadata.h); null when
    /// the stream has none. Both values are null when has_luminance is 0, and either is null when its rational is invalid.
    /// </summary>
    private static MasteringDisplay? ReadMastering(AVCodecParameters* par)
    {
        var side = ffmpeg.av_packet_side_data_get(
            par->coded_side_data, par->nb_coded_side_data, AVPacketSideDataType.AV_PKT_DATA_MASTERING_DISPLAY_METADATA);
        if (side == null || side->data == null || side->size < (ulong)sizeof(AVMasteringDisplayMetadata)) return null;
        var metadata = (AVMasteringDisplayMetadata*)side->data;
        if (metadata->has_luminance == 0) return new MasteringDisplay(null, null);
        return new MasteringDisplay(ToDouble(metadata->min_luminance), ToDouble(metadata->max_luminance));
    }

    /// <summary>MaxCLL and MaxFALL from AVContentLightMetadata (libavutil/mastering_display_metadata.h); null when absent.</summary>
    private static ContentLight? ReadContentLight(AVCodecParameters* par)
    {
        var side = ffmpeg.av_packet_side_data_get(
            par->coded_side_data, par->nb_coded_side_data, AVPacketSideDataType.AV_PKT_DATA_CONTENT_LIGHT_LEVEL);
        if (side == null || side->data == null || side->size < (ulong)sizeof(AVContentLightMetadata)) return null;
        var light = (AVContentLightMetadata*)side->data;
        return new ContentLight((int)Math.Min(light->MaxCLL, int.MaxValue), (int)Math.Min(light->MaxFALL, int.MaxValue));
    }

    private static double? ToDouble(AVRational value) => value.den == 0 ? null : (double)value.num / value.den;

    /// <summary>
    /// Parses AVDOVIDecoderConfigurationRecord (libavutil/dovi_meta.h): all uint8 fields, in order
    /// dv_version_major, dv_version_minor, dv_profile, dv_level, rpu_present_flag, el_present_flag,
    /// bl_present_flag, dv_bl_signal_compatibility_id.
    /// </summary>
    private static DoviConfig? ReadDovi(AVCodecParameters* par)
    {
        var side = ffmpeg.av_packet_side_data_get(
            par->coded_side_data, par->nb_coded_side_data, AVPacketSideDataType.AV_PKT_DATA_DOVI_CONF);
        if (side == null || side->data == null) return null;
        return ParseDovi(new ReadOnlySpan<byte>(side->data, (int)side->size));
    }

    /// <summary>Parses the record bytes; null when shorter than the 8 bytes it needs.</summary>
    internal static DoviConfig? ParseDovi(ReadOnlySpan<byte> record) =>
        record.Length < 8
            ? null
            : new(Profile: record[2], Level: record[3], BlCompatibilityId: record[7],
                RpuPresent: record[4] != 0, ElPresent: record[5] != 0);

    private static int RefuseNestedOpen(AVFormatContext* s, AVIOContext** pb, string url, int flags, AVDictionary** options)
    {
        if (pb != null) *pb = null;
        return ffmpeg.AVERROR(EPERM);
    }

    private static string? Tag(AVDictionary* metadata, string key)
    {
        var entry = ffmpeg.av_dict_get(metadata, key, null, 0);
        if (entry == null || entry->value == null) return null;
        var value = Marshal.PtrToStringUTF8((IntPtr)entry->value);
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static string ErrorText(int error)
    {
        const int size = 256;
        var buffer = stackalloc byte[size];
        ffmpeg.av_strerror(error, buffer, size);
        return $"{Marshal.PtrToStringUTF8((IntPtr)buffer)} ({error})";
    }
}
