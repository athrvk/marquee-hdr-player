using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using Marquee.Core.Demux;
using Marquee.Core.Native;

namespace Marquee.Core.Subtitles;

/// <summary>
/// Decodes one text subtitle track (SubRip, ASS/SSA, WebVTT, mov_text, plain text) with FFmpeg's subtitle decoder and gives
/// each event's plain text (<see cref="SubtitleText.ToPlain"/>). FFmpeg's text decoders all give ASS-form rects
/// (<c>ReadOrder,Layer,Style,Name,MarginL,MarginR,MarginV,Effect,Text</c>), so a rect's <c>ass</c> field is cut after its
/// 8th comma; a rect with only <c>text</c> is taken as it is. Used from the pump thread only (after construction).
/// </summary>
internal sealed unsafe class SubtitleDecoder : IDisposable
{
    private const long TicksPerSecond = 10_000_000;
    private const int AssFieldsBeforeText = 8;

    private AVCodecContext* _context;
    private AVPacket* _packet;

    /// <summary>Opens the decoder by codec id (not name). Throws <see cref="NotSupportedException"/> when FFmpeg has none.</summary>
    public SubtitleDecoder(StreamInfo stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        FFmpegRuntime.Initialize();
        StreamIndex = stream.Index;
        try
        {
            var descriptor = ffmpeg.avcodec_descriptor_get_by_name(stream.CodecName);
            var codec = descriptor != null ? ffmpeg.avcodec_find_decoder(descriptor->id) : null;
            if (codec == null) throw new NotSupportedException($"FFmpeg has no decoder for subtitle codec '{stream.CodecName}'.");

            _context = ffmpeg.avcodec_alloc_context3(codec);
            _packet = ffmpeg.av_packet_alloc();
            if (_context == null || _packet == null) throw new OutOfMemoryException();
            // Packets carry timestamps in 100 ns ticks (TimeSpan).
            _context->pkt_timebase = new AVRational { num = 1, den = (int)TicksPerSecond };

            // The ASS decoder needs the [Script Info] header, mov_text its sample description.
            if (stream.ExtraData.Length > 0)
            {
                _context->extradata = (byte*)ffmpeg.av_mallocz((ulong)stream.ExtraData.Length + ffmpeg.AV_INPUT_BUFFER_PADDING_SIZE);
                if (_context->extradata == null) throw new OutOfMemoryException();
                _context->extradata_size = stream.ExtraData.Length;
                stream.ExtraData.CopyTo(new Span<byte>(_context->extradata, stream.ExtraData.Length));
            }

            Check(ffmpeg.avcodec_open2(_context, codec, null), "open the subtitle decoder");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public int StreamIndex { get; }

    /// <summary>
    /// The events in one packet: the start (the packet's timestamp plus the event's display delay, in the packet's time
    /// domain), the duration (the packet's, else the event's own end, else null when it has none), and the plain text.
    /// Events with no text left (markup only, mov_text's empty gap samples) are skipped. Throws
    /// <see cref="InvalidDataException"/> for a packet the decoder rejects.
    /// </summary>
    public IEnumerable<(TimeSpan Start, TimeSpan? Duration, string Text)> Decode(DemuxPacket p)
    {
        ObjectDisposedException.ThrowIf(_context == null, this);
        ArgumentNullException.ThrowIfNull(p);
        // Materialised eagerly: native state must not be touched lazily between caller iterations.
        var results = new List<(TimeSpan, TimeSpan?, string)>();

        AVSubtitle subtitle = default;
        int got = 0;
        Check(ffmpeg.av_new_packet(_packet, p.Data.Length), "allocate a packet");
        try
        {
            p.Data.CopyTo(new Span<byte>(_packet->data, p.Data.Length));
            _packet->pts = p.Timestamp.Ticks;
            _packet->dts = p.DecodeTimestamp?.Ticks ?? ffmpeg.AV_NOPTS_VALUE;
            _packet->duration = p.Duration.Ticks;
            _packet->time_base = new AVRational { num = 1, den = (int)TicksPerSecond };
            Check(ffmpeg.avcodec_decode_subtitle2(_context, &subtitle, &got, _packet), "decode a subtitle");
        }
        finally
        {
            ffmpeg.av_packet_unref(_packet);
        }
        if (got == 0) return results;

        try
        {
            // The rects of one event share its timing: one cue, their texts on separate lines.
            var texts = new List<string>();
            for (uint i = 0; i < subtitle.num_rects; i++)
            {
                var rect = subtitle.rects[i];
                if (rect == null) continue;
                string? raw = rect->ass != null
                    ? AssText(Marshal.PtrToStringUTF8((nint)rect->ass))
                    : rect->text != null ? Marshal.PtrToStringUTF8((nint)rect->text) : null; // a bitmap rect has neither
                if (raw is not null) texts.Add(raw);
            }
            if (texts.Count == 0 || SubtitleText.ToPlain(string.Join('\n', texts)) is not { } text) return results;

            var start = p.Timestamp + TimeSpan.FromMilliseconds(subtitle.start_display_time);
            TimeSpan? duration = p.Duration > TimeSpan.Zero
                ? p.Duration
                : subtitle.end_display_time > subtitle.start_display_time && subtitle.end_display_time != uint.MaxValue
                    ? TimeSpan.FromMilliseconds(subtitle.end_display_time - subtitle.start_display_time)
                    : null;
            results.Add((start, duration, text));
            return results;
        }
        finally
        {
            ffmpeg.avsubtitle_free(&subtitle);
        }
    }

    /// <summary>Drops the decoder's state (ASS read-order bookkeeping and the like). Call after a seek.</summary>
    public void Flush()
    {
        ObjectDisposedException.ThrowIf(_context == null, this);
        ffmpeg.avcodec_flush_buffers(_context);
    }

    /// <summary>The Text field of an ASS event line in FFmpeg's packet form: everything after the 8th comma.</summary>
    private static string? AssText(string? ass)
    {
        if (ass is null) return null;
        int at = 0;
        for (int i = 0; i < AssFieldsBeforeText; i++)
        {
            int comma = ass.IndexOf(',', at);
            if (comma < 0) return ass; // not in event form: take it whole
            at = comma + 1;
        }
        return ass[at..];
    }

    private static void Check(int result, string what)
    {
        if (result >= 0) return;
        byte* buf = stackalloc byte[ffmpeg.AV_ERROR_MAX_STRING_SIZE];
        ffmpeg.av_strerror(result, buf, ffmpeg.AV_ERROR_MAX_STRING_SIZE);
        throw new InvalidDataException($"FFmpeg could not {what}: {Marshal.PtrToStringAnsi((nint)buf)}");
    }

    public void Dispose()
    {
        if (_packet != null) { var p = _packet; ffmpeg.av_packet_free(&p); _packet = null; }
        if (_context != null) { var c = _context; ffmpeg.avcodec_free_context(&c); _context = null; }
    }
}
