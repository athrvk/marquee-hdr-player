using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using Marquee.Core.Demux;
using Marquee.Core.Native;

namespace Marquee.Core.Subtitles;

/// <summary>
/// Decodes one picture subtitle track (PGS <c>hdmv_pgs_subtitle</c>, VobSub <c>dvd_subtitle</c>) with FFmpeg's subtitle
/// decoder and gives each event's bitmaps as <see cref="PictureEvent"/>s: palette indices and the palette, copied as FFmpeg
/// gives them (pixels are never altered). Used from the pump thread only (after construction).
/// </summary>
internal sealed unsafe class PictureSubtitleDecoder : IDisposable
{
    private const long TicksPerSecond = 10_000_000;

    private readonly int _fallbackCanvasWidth;
    private readonly int _fallbackCanvasHeight;
    private AVCodecContext* _context;
    private AVPacket* _packet;

    /// <summary>True for the picture subtitle codecs this decoder takes: <c>hdmv_pgs_subtitle</c> and <c>dvd_subtitle</c>.</summary>
    public static bool Handles(string? codecName) => codecName is "hdmv_pgs_subtitle" or "dvd_subtitle";

    /// <summary>
    /// Opens the decoder by codec id (not name). The fallback canvas is used when the decoder reports no size (a VobSub
    /// track whose header has no <c>size:</c> line). Throws <see cref="NotSupportedException"/> when FFmpeg has no decoder.
    /// </summary>
    public PictureSubtitleDecoder(StreamInfo stream, int fallbackCanvasWidth, int fallbackCanvasHeight)
    {
        ArgumentNullException.ThrowIfNull(stream);
        FFmpegRuntime.Initialize();
        StreamIndex = stream.Index;
        _fallbackCanvasWidth = fallbackCanvasWidth;
        _fallbackCanvasHeight = fallbackCanvasHeight;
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

            // VobSub's idx header: the palette and the canvas size. The canvas comes only from what the decoder sets.
            if (stream.ExtraData.Length > 0)
            {
                _context->extradata = (byte*)ffmpeg.av_mallocz((ulong)stream.ExtraData.Length + ffmpeg.AV_INPUT_BUFFER_PADDING_SIZE);
                if (_context->extradata == null) throw new OutOfMemoryException();
                _context->extradata_size = stream.ExtraData.Length;
                stream.ExtraData.CopyTo(new Span<byte>(_context->extradata, stream.ExtraData.Length));
            }

            Check(ffmpeg.avcodec_open2(_context, codec, null), "open the picture subtitle decoder");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public int StreamIndex { get; }

    /// <summary>
    /// The event in one packet, if it completes one (0 or 1 events). Start is the packet's timestamp plus the event's
    /// display delay; the duration is the packet's, else the event's own end, else null (PGS). The canvas is the decoder's
    /// size, or the fallback when it has none. An event with no rects is a clear. Throws <see cref="InvalidDataException"/>
    /// for a packet the decoder rejects.
    /// </summary>
    public IReadOnlyList<PictureEvent> Decode(DemuxPacket p)
    {
        ObjectDisposedException.ThrowIf(_context == null, this);
        ArgumentNullException.ThrowIfNull(p);
        var results = new List<PictureEvent>(1);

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
            Check(ffmpeg.avcodec_decode_subtitle2(_context, &subtitle, &got, _packet), "decode a picture subtitle");
        }
        finally
        {
            ffmpeg.av_packet_unref(_packet);
        }
        if (got == 0) return results;

        try
        {
            var images = new List<PictureImage>((int)subtitle.num_rects);
            for (uint i = 0; i < subtitle.num_rects; i++)
            {
                var rect = subtitle.rects[i];
                if (rect == null || rect->type != AVSubtitleType.SUBTITLE_BITMAP) continue;
                if (CopyImage(rect) is { } image) images.Add(image);
            }
            // Rects that gave no image (none a bitmap, or empty) are not a clear.
            if (subtitle.num_rects > 0 && images.Count == 0) return results;

            var start = p.Timestamp + TimeSpan.FromMilliseconds(subtitle.start_display_time);
            TimeSpan? duration = p.Duration > TimeSpan.Zero
                ? p.Duration
                : subtitle.end_display_time > subtitle.start_display_time && subtitle.end_display_time != uint.MaxValue
                    ? TimeSpan.FromMilliseconds(subtitle.end_display_time - subtitle.start_display_time)
                    : null;
            int width = _context->width, height = _context->height;
            if (width <= 0 || height <= 0) (width, height) = (_fallbackCanvasWidth, _fallbackCanvasHeight);

            results.Add(new PictureEvent(StreamIndex, start, duration, width, height, images));
            return results;
        }
        finally
        {
            ffmpeg.avsubtitle_free(&subtitle);
        }
    }

    /// <summary>Drops the decoder's state (PGS's cached objects and palettes, a half-assembled VobSub packet). Call after a seek.</summary>
    public void Flush()
    {
        ObjectDisposedException.ThrowIf(_context == null, this);
        ffmpeg.avcodec_flush_buffers(_context);
    }

    /// <summary>One bitmap rect: <c>data[0]</c> row by row (<c>linesize[0]</c> apart) and <c>nb_colors</c> entries of <c>data[1]</c>.</summary>
    private static PictureImage? CopyImage(AVSubtitleRect* rect)
    {
        int w = rect->w, h = rect->h, stride = rect->linesize[0];
        byte* pixels = rect->data[0];
        if (w <= 0 || h <= 0 || pixels == null || stride < w) return null;

        var indices = new byte[w * h];
        for (var row = 0; row < h; row++)
            new ReadOnlySpan<byte>(pixels + (long)row * stride, w).CopyTo(indices.AsSpan(row * w, w));

        var colours = rect->data[1] != null ? Math.Clamp(rect->nb_colors, 0, 256) : 0;
        var palette = colours > 0 ? new ReadOnlySpan<uint>(rect->data[1], colours).ToArray() : [];
        return new PictureImage(rect->x, rect->y, w, h, indices, palette);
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
