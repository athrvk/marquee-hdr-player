using Marquee.Core.Audio;
using Marquee.Core.Demux;
using Marquee.Core.IO;
using Marquee.Core.Tests.Fixtures;

namespace Marquee.Core.Tests.Audio;

public class PcmDecoderTests
{
    private static readonly Guid ChannelMaskAttribute = new("55fb5765-644a-4caf-8479-938983bb1588");

    [Fact]
    public void Layout_5_1_side_maps_to_0x60F() =>
        Assert.Equal(0x60Fu, ChannelMasks.FromFFmpegLayout(0x60F));

    [Fact]
    public void Layout_5_1_back_maps_to_0x3F() =>
        Assert.Equal(0x3Fu, ChannelMasks.FromFFmpegLayout(0x3F));

    [Fact]
    public void Layout_7_1_maps_to_0x63F() =>
        Assert.Equal(0x63Fu, ChannelMasks.FromFFmpegLayout(0x63F));

    [Fact]
    public void Bits_above_17_are_dropped()
    {
        // 0x40000 (bit 18) is a top-surround position in FFmpeg and has no WAVE equivalent here.
        Assert.Equal(0x3Fu, ChannelMasks.FromFFmpegLayout(0x3F | (1UL << 18) | (1UL << 40)));
    }

    [FfmpegFact]
    public void Decodes_eac3_51_to_6ch_float()
    {
        using var source = new FileByteSource(SyntheticClips.Eac3OnlyMkv());
        using var demuxer = MediaDemuxer.Open(source);
        var audio = demuxer.Streams.Single(s => s.Kind == StreamKind.Audio);
        using var decoder = new PcmDecoder(audio);

        var props = decoder.OutputProperties;
        Assert.Equal(6u, props.ChannelCount);
        Assert.Equal(48000u, props.SampleRate);
        Assert.Equal(32u, props.BitsPerSample);
        Assert.Equal("Float", props.Subtype);
        Assert.Equal(0x60Fu, (uint)props.Properties[ChannelMaskAttribute]);

        var total = TimeSpan.Zero;
        long bytes = 0;
        var first = TimeSpan.MaxValue;
        while (demuxer.TryReadPacket(out var packet))
        {
            if (packet.StreamIndex != audio.Index) continue;
            foreach (var (samples, timestamp, duration) in decoder.Decode(packet))
            {
                Assert.Equal(0, samples.Length % (6 * sizeof(float)));
                bytes += samples.Length;
                total += duration;
                if (timestamp < first) first = timestamp;
            }
        }

        Assert.Equal(total.TotalSeconds, bytes / (6.0 * sizeof(float)) / 48000.0, 3);
        Assert.InRange(total.TotalSeconds, 7.95, 8.05);
        Assert.InRange(first.TotalSeconds, -0.1, 0.1);
    }

    [FfmpegFact]
    public void Decodes_dts_51_to_6ch_float()
    {
        // StreamInfo.CodecName is FFmpeg's codec name ("dts"), but FFmpeg's DTS decoder is called "dca".
        using var source = new FileByteSource(SyntheticClips.HevcDtsMkv());
        using var demuxer = MediaDemuxer.Open(source);
        var audio = demuxer.Streams.Single(s => s.Kind == StreamKind.Audio);
        Assert.Equal("dts", audio.CodecName);
        using var decoder = new PcmDecoder(audio);

        var props = decoder.OutputProperties;
        Assert.Equal(6u, props.ChannelCount);
        Assert.Equal(48000u, props.SampleRate);
        Assert.Equal("Float", props.Subtype);

        var total = TimeSpan.Zero;
        while (demuxer.TryReadPacket(out var packet))
        {
            if (packet.StreamIndex != audio.Index) continue;
            foreach (var (samples, _, duration) in decoder.Decode(packet))
            {
                Assert.Equal(0, samples.Length % (6 * sizeof(float)));
                total += duration;
            }
        }
        Assert.InRange(total.TotalSeconds, 7.9, 8.1);
    }

    [FfmpegFact]
    public void Flush_after_seek_produces_no_stale_samples()
    {
        using var source = new FileByteSource(SyntheticClips.Eac3OnlyMkv());
        using var demuxer = MediaDemuxer.Open(source);
        var audio = demuxer.Streams.Single(s => s.Kind == StreamKind.Audio);
        var packets = new List<DemuxPacket>();
        while (demuxer.TryReadPacket(out var p)) if (p.StreamIndex == audio.Index) packets.Add(p);
        Assert.True(packets.Count > 60);

        static List<byte[]> DecodeAll(PcmDecoder d, IEnumerable<DemuxPacket> ps) =>
            ps.SelectMany(p => d.Decode(p)).Select(c => c.Samples).ToList();

        var replay = packets.Take(40).ToList();
        using var fresh = new PcmDecoder(audio);
        var expected = DecodeAll(fresh, replay);

        // Dirty the decoder mid-stream (E-AC-3 keeps overlap-add state), flush as a seek would, then replay from the start.
        using var reused = new PcmDecoder(audio);
        _ = DecodeAll(reused, packets.Skip(20).Take(10));
        reused.Flush();
        var actual = DecodeAll(reused, replay);

        Assert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++)
            Assert.True(expected[i].AsSpan().SequenceEqual(actual[i]), $"chunk {i} differs from a fresh decoder");
    }
}
