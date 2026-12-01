using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using Marquee.Core.Demux;
using Marquee.Core.Native;
using Windows.Media.MediaProperties;

namespace Marquee.Core.Audio;

/// <summary>One decoded frame: interleaved 32-bit float PCM, its timestamp and its duration.</summary>
public readonly record struct PcmFrame(byte[] Samples, TimeSpan Timestamp, TimeSpan Duration);

/// <summary>
/// Decodes any audio track FFmpeg understands to interleaved 32-bit float PCM at the source rate and
/// channel layout, for tracks Windows cannot decode itself.
/// </summary>
public sealed unsafe class PcmDecoder : IDisposable
{
    private static readonly Guid ChannelMaskAttribute = new("55fb5765-644a-4caf-8479-938983bb1588");
    private const long TicksPerSecond = 10_000_000;

    private AVCodecContext* _context;
    private AVPacket* _packet;
    private AVFrame* _frame;
    private SwrContext* _swr;
    private readonly int _channels;
    private readonly int _sampleRate;
    private AVChannelLayout _outLayout;
    private TimeSpan? _expected;

    public PcmDecoder(StreamInfo audio)
    {
        ArgumentNullException.ThrowIfNull(audio);
        FFmpegRuntime.Initialize();

        try
        {
            var codec = FindDecoder(audio.CodecName);
            if (codec == null) throw new NotSupportedException($"FFmpeg has no decoder for '{audio.CodecName}'.");

            _context = ffmpeg.avcodec_alloc_context3(codec);
            _packet = ffmpeg.av_packet_alloc();
            _frame = ffmpeg.av_frame_alloc();
            if (_context == null || _packet == null || _frame == null) throw new OutOfMemoryException();

            _channels = audio.Channels;
            _sampleRate = audio.SampleRate;

            // Native-order layout from the container's mask; otherwise FFmpeg's default for the channel count.
            if (audio.ChannelLayoutMask != 0)
                Check(ffmpeg.av_channel_layout_from_mask(&_context->ch_layout, audio.ChannelLayoutMask), "set channel layout");
            else
                ffmpeg.av_channel_layout_default(&_context->ch_layout, audio.Channels);
            _context->sample_rate = audio.SampleRate;
            // Packets carry timestamps in 100 ns ticks (TimeSpan), so frames come back in the same unit.
            _context->pkt_timebase = new AVRational { num = 1, den = (int)TicksPerSecond };

            if (audio.ExtraData.Length > 0)
            {
                _context->extradata = (byte*)ffmpeg.av_mallocz((ulong)audio.ExtraData.Length + ffmpeg.AV_INPUT_BUFFER_PADDING_SIZE);
                if (_context->extradata == null) throw new OutOfMemoryException();
                _context->extradata_size = audio.ExtraData.Length;
                audio.ExtraData.CopyTo(new Span<byte>(_context->extradata, audio.ExtraData.Length));
            }

            Check(ffmpeg.avcodec_open2(_context, codec, null), "open the decoder");

            fixed (AVChannelLayout* outLayout = &_outLayout)
            {
                Check(ffmpeg.av_channel_layout_copy(outLayout, &_context->ch_layout), "copy the channel layout");
                if (outLayout->order != AVChannelOrder.AV_CHANNEL_ORDER_NATIVE)
                {
                    ffmpeg.av_channel_layout_uninit(outLayout);
                    ffmpeg.av_channel_layout_default(outLayout, _channels);
                }
            }

            var mask = ChannelMasks.FromFFmpegLayout(_outLayout.u.mask);
            var props = new AudioEncodingProperties
            {
                Subtype = "Float",
                ChannelCount = (uint)_channels,
                SampleRate = (uint)_sampleRate,
                BitsPerSample = 32,
                Bitrate = (uint)(_channels * _sampleRate * 32),
            };
            props.Properties[ChannelMaskAttribute] = mask;
            OutputProperties = props;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public AudioEncodingProperties OutputProperties { get; }

    public IEnumerable<PcmFrame> Decode(DemuxPacket packet)
    {
        ObjectDisposedException.ThrowIf(_context == null, this);
        ArgumentNullException.ThrowIfNull(packet);
        // Materialised eagerly: native state must not be touched lazily between caller iterations.
        var results = new List<PcmFrame>();

        Check(ffmpeg.av_new_packet(_packet, packet.Data.Length), "allocate a packet");
        try
        {
            packet.Data.CopyTo(new Span<byte>(_packet->data, packet.Data.Length));
            _packet->pts = packet.Timestamp.Ticks;
            _packet->dts = packet.DecodeTimestamp?.Ticks ?? ffmpeg.AV_NOPTS_VALUE;
            _packet->duration = packet.Duration.Ticks;
            _packet->time_base = new AVRational { num = 1, den = (int)TicksPerSecond };

            Check(ffmpeg.avcodec_send_packet(_context, _packet), "send a packet");
        }
        finally
        {
            ffmpeg.av_packet_unref(_packet);
        }

        while (true)
        {
            int ret = ffmpeg.avcodec_receive_frame(_context, _frame);
            if (ret == ffmpeg.AVERROR(ffmpeg.EAGAIN) || ret == ffmpeg.AVERROR_EOF) break;
            Check(ret, "receive a frame");
            try
            {
                results.Add(Convert(packet.Timestamp));
            }
            finally
            {
                ffmpeg.av_frame_unref(_frame);
            }
        }

        return results;
    }

    /// <summary>
    /// The end of the stream: sends the decoder a null packet and returns the frames it still held (often none; a
    /// decoder with a delay holds the last ones back until told the stream is over). A second drain returns nothing.
    /// The decoder then takes no more packets until <see cref="Flush"/> (a seek), after which it decodes, and drains at
    /// the next end, as before.
    /// </summary>
    public IReadOnlyList<PcmFrame> Drain()
    {
        ObjectDisposedException.ThrowIf(_context == null, this);
        var results = new List<PcmFrame>();

        int sent = ffmpeg.avcodec_send_packet(_context, null);
        if (sent == ffmpeg.AVERROR_EOF) return results; // drained already
        Check(sent, "start draining");

        while (true)
        {
            int ret = ffmpeg.avcodec_receive_frame(_context, _frame);
            if (ret == ffmpeg.AVERROR_EOF) break;
            Check(ret, "receive a held frame");
            try
            {
                results.Add(Convert(_expected ?? TimeSpan.Zero));
            }
            finally
            {
                ffmpeg.av_frame_unref(_frame);
            }
        }

        return results;
    }

    /// <summary>Drops all buffered decoder and resampler state. Call after a seek.</summary>
    public void Flush()
    {
        ObjectDisposedException.ThrowIf(_context == null, this);
        ffmpeg.avcodec_flush_buffers(_context);
        FreeSwr();
        _expected = null;
    }

    /// <summary>
    /// The decoder for a codec named as <see cref="StreamInfo.CodecName"/> (FFmpeg's codec name, from
    /// <c>avcodec_get_name</c>). That is the codec's name, not its decoder's: DTS is "dts", but its decoder is "dca".
    /// So the lookup goes by codec id, falling back to a decoder of that name.
    /// </summary>
    private static AVCodec* FindDecoder(string codecName)
    {
        var descriptor = ffmpeg.avcodec_descriptor_get_by_name(codecName);
        var codec = descriptor != null ? ffmpeg.avcodec_find_decoder(descriptor->id) : null;
        return codec != null ? codec : ffmpeg.avcodec_find_decoder_by_name(codecName);
    }

    private PcmFrame Convert(TimeSpan packetTimestamp)
    {
        int samples = _frame->nb_samples;
        if (_swr == null) CreateSwr();

        int capacity = samples + (int)Math.Max(0, ffmpeg.swr_get_delay(_swr, _sampleRate)) + 32;
        var buffer = new byte[capacity * _channels * sizeof(float)];
        int produced;
        fixed (byte* outPtr = buffer)
        {
            byte* outData = outPtr;
            produced = ffmpeg.swr_convert(_swr, &outData, capacity, _frame->extended_data, samples);
        }
        Check(produced, "resample");
        if (produced != capacity) Array.Resize(ref buffer, produced * _channels * sizeof(float));

        long ts = _frame->best_effort_timestamp;
        if (ts == ffmpeg.AV_NOPTS_VALUE) ts = _frame->pts;
        var timestamp = ts != ffmpeg.AV_NOPTS_VALUE ? TimeSpan.FromTicks(ts) : _expected ?? packetTimestamp;
        var duration = TimeSpan.FromTicks(produced * TicksPerSecond / _sampleRate);
        _expected = timestamp + duration;
        return new PcmFrame(buffer, timestamp, duration);
    }

    private void CreateSwr()
    {
        // Input layout as the decoder produced it; fall back to the stream's layout when unspecified.
        AVChannelLayout inLayout = default;
        try
        {
            if (_frame->ch_layout.order != AVChannelOrder.AV_CHANNEL_ORDER_UNSPEC && _frame->ch_layout.nb_channels == _channels)
                Check(ffmpeg.av_channel_layout_copy(&inLayout, &_frame->ch_layout), "copy the input layout");
            else
                Check(ffmpeg.av_channel_layout_copy(&inLayout, &_context->ch_layout), "copy the input layout");

            SwrContext* swr = null;
            fixed (AVChannelLayout* outLayout = &_outLayout)
            {
                Check(ffmpeg.swr_alloc_set_opts2(
                    &swr, outLayout, AVSampleFormat.AV_SAMPLE_FMT_FLT, _sampleRate,
                    &inLayout, (AVSampleFormat)_frame->format, _frame->sample_rate > 0 ? _frame->sample_rate : _sampleRate,
                    0, null), "allocate the resampler");
            }

            int ret = ffmpeg.swr_init(swr);
            if (ret < 0)
            {
                ffmpeg.swr_free(&swr);
                Check(ret, "initialise the resampler");
            }
            _swr = swr;
        }
        finally
        {
            ffmpeg.av_channel_layout_uninit(&inLayout);
        }
    }

    private void FreeSwr()
    {
        if (_swr == null) return;
        var swr = _swr;
        ffmpeg.swr_free(&swr);
        _swr = null;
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
        FreeSwr();
        if (_frame != null) { var f = _frame; ffmpeg.av_frame_free(&f); _frame = null; }
        if (_packet != null) { var p = _packet; ffmpeg.av_packet_free(&p); _packet = null; }
        if (_context != null) { var c = _context; ffmpeg.avcodec_free_context(&c); _context = null; }
        fixed (AVChannelLayout* outLayout = &_outLayout) ffmpeg.av_channel_layout_uninit(outLayout);
    }
}
