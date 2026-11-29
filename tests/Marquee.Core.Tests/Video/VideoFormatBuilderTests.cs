using Marquee.Core.Demux;
using Marquee.Core.Video;

namespace Marquee.Core.Tests.Video;

public class VideoFormatBuilderTests
{
    private const int Pq = 16; // AVCOL_TRC_SMPTE2084
    private static readonly Guid CodecString = new("8437d4b9-d448-4fcd-9b6b-839bf96c7798");
    private static readonly Guid RpuNal = new("ed336efd-244f-428d-9153-28f399458890");
    private static readonly Guid Transfer = new("5fb0fce9-be5c-4935-a811-ec838f8eed93");
    private static readonly Guid Primaries = new("dbfbe4d7-0740-4ee0-8192-850ab0e21935");
    private static readonly Guid Matrix = new("3e23d450-2c75-4d25-a00e-b91670d12327");
    private static readonly Guid Range = new("c21b8ee5-b956-4071-8daf-325edf5cab11");
    private static readonly Guid SeqHeader = new("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3");

    // Minimal hvcC: 22-byte header (length size 4), then VPS/SPS/PPS arrays with one tiny NAL each.
    private static byte[] HvcC()
    {
        var b = new List<byte>(new byte[21]) { 0xFF, 3 };
        foreach (var type in new[] { 32, 33, 34 })
        {
            b.AddRange(new byte[] { (byte)(0x80 | type), 0, 1, 0, 3, (byte)(type << 1), 1, 0x77 });
        }
        return [.. b];
    }

    private static StreamInfo Video(string codec, int transfer, DoviConfig? dovi, byte[]? extra = null) => new(
        0, StreamKind.Video, codec, null, null, true, false, false, false, false,
        0, 0, 0, 0, 0, 3840, 2160, 23.976, transfer, 9, 9, 1, extra ?? HvcC(), dovi);

    private static readonly DoviConfig P81 = new(8, 6, 1, true, false);

    [Fact]
    public void Profile81_sets_dvhe08_rpu62_and_hdr10()
    {
        var plan = VideoFormatBuilder.Build(Video("hevc", Pq, P81), dolbyVisionInstalled: true);
        var p = plan.Properties.Properties;

        Assert.Equal("HEVC", plan.Properties.Subtype);
        Assert.Equal("dvhe.08", plan.DvCodecString);
        Assert.Equal("dvhe.08", p[CodecString]);
        Assert.Equal(62u, p[RpuNal]);
        Assert.Equal(15u, p[Transfer]);
        Assert.Equal(9u, p[Primaries]);
        Assert.Equal(4u, p[Matrix]);
        Assert.Equal(2u, p[Range]);
        Assert.NotEmpty((byte[])p[SeqHeader]);
        Assert.Equal(3840u, plan.Properties.Width);
        Assert.Equal(2160u, plan.Properties.Height);
    }

    [Fact]
    public void Profile81_without_dv_extension_has_no_dv_tags_but_hdr10()
    {
        var plan = VideoFormatBuilder.Build(Video("hevc", Pq, P81), dolbyVisionInstalled: false);
        var p = plan.Properties.Properties;

        Assert.Null(plan.DvCodecString);
        Assert.False(p.ContainsKey(CodecString));
        Assert.False(p.ContainsKey(RpuNal));
        Assert.Equal(15u, p[Transfer]);
        Assert.Equal("HEVC", plan.Properties.Subtype);
    }

    [Fact]
    public void Profile5_sets_dvhe05()
    {
        var plan = VideoFormatBuilder.Build(Video("hevc", Pq, new DoviConfig(5, 6, 0, true, false)), true);

        Assert.Equal("dvhe.05", plan.DvCodecString);
        Assert.Equal("dvhe.05", plan.Properties.Properties[CodecString]);
        Assert.Equal(62u, plan.Properties.Properties[RpuNal]);
    }

    [Fact]
    public void Profile7_has_no_dv_tags_and_drops_nal_62_63()
    {
        var plan = VideoFormatBuilder.Build(Video("hevc", Pq, new DoviConfig(7, 6, 6, true, true)), true);

        Assert.Null(plan.DvCodecString);
        Assert.False(plan.Properties.Properties.ContainsKey(CodecString));

        byte[] slice = [0x26, 0x01, 0xAA];
        byte[] rpu = [62 << 1, 1, 0x55];
        byte[] el = [63 << 1, 1, 0x66];
        byte[] data = [0, 0, 0, 3, .. slice, 0, 0, 0, 3, .. rpu, 0, 0, 0, 3, .. el];
        var sample = plan.ToSample(new DemuxPacket(0, data, TimeSpan.Zero, null, TimeSpan.Zero, false));

        byte[] expected = [0, 0, 0, 1, .. slice];
        Assert.Equal(expected, sample);
    }

    [Fact]
    public void Hevc_keyframes_carry_the_parameter_sets_in_band()
    {
        // Media Foundation's decoder behind a MediaStreamSource ignores MF_MT_MPEG_SEQUENCE_HEADER; MP4/MKV keyframes
        // usually lack in-band VPS/SPS/PPS, so without this prefix nothing is ever decoded.
        var plan = VideoFormatBuilder.Build(Video("hevc", 0, null), false);
        var header = (byte[])plan.Properties.Properties[SeqHeader];
        byte[] slice = [0x26, 0x01, 0xAA];

        var key = plan.ToSample(new DemuxPacket(0, [0, 0, 0, 3, .. slice], TimeSpan.Zero, null, TimeSpan.Zero, true));
        var delta = plan.ToSample(new DemuxPacket(0, [0, 0, 0, 3, .. slice], TimeSpan.Zero, null, TimeSpan.Zero, false));

        Assert.Equal([.. header, 0, 0, 0, 1, .. slice], key);
        Assert.Equal([0, 0, 0, 1, .. slice], delta);
    }

    [Fact]
    public void H264_keyframes_carry_the_parameter_sets_in_band()
    {
        // avcC: version 1, profile/compat/level, length size 4, one SPS, one PPS.
        byte[] sps = [0x67, 0x42, 0xC0, 0x0D];
        byte[] pps = [0x68, 0xCE, 0x0F];
        byte[] avcc = [1, 0x42, 0xC0, 0x0D, 0xFF, 0xE1, 0, (byte)sps.Length, .. sps, 1, 0, (byte)pps.Length, .. pps];
        var plan = VideoFormatBuilder.Build(Video("h264", 0, null, avcc), false);
        byte[] idr = [0x65, 0x88, 0x84];

        var key = plan.ToSample(new DemuxPacket(0, [0, 0, 0, 3, .. idr], TimeSpan.Zero, null, TimeSpan.Zero, true));

        Assert.Equal([0, 0, 0, 1, .. sps, 0, 0, 0, 1, .. pps, 0, 0, 0, 1, .. idr], key);
    }

    // MPEG-TS (and AVI) extradata is already Annex-B parameter sets, not hvcC/avcC.
    private static readonly byte[] AnnexBVpsSpsPps =
        [0, 0, 0, 1, 0x40, 0x01, 0x0C, 0, 0, 0, 1, 0x42, 0x01, 0x01, 0, 0, 1, 0x44, 0x01, 0xC1];

    [Fact]
    public void Hevc_with_annexb_extradata_uses_it_as_the_header_and_passes_packets_through()
    {
        var plan = VideoFormatBuilder.Build(Video("hevc", 0, null, AnnexBVpsSpsPps), false);
        byte[] slice = [0, 0, 0, 1, 0x26, 0x01, 0xAA, 0, 0, 1, 0x02, 0x01, 0xBB];

        Assert.Equal(AnnexBVpsSpsPps, (byte[])plan.Properties.Properties[SeqHeader]);
        var key = plan.ToSample(new DemuxPacket(0, slice, TimeSpan.Zero, null, TimeSpan.Zero, true));
        var delta = plan.ToSample(new DemuxPacket(0, slice, TimeSpan.Zero, null, TimeSpan.Zero, false));

        Assert.Equal([.. AnnexBVpsSpsPps, .. slice], key);
        Assert.Equal(slice, delta);
    }

    [Fact]
    public void H264_with_annexb_extradata_uses_it_as_the_header_and_passes_packets_through()
    {
        byte[] extradata = [0, 0, 0, 1, 0x67, 0x42, 0xC0, 0x0D, 0, 0, 0, 1, 0x68, 0xCE, 0x0F];
        var plan = VideoFormatBuilder.Build(Video("h264", 0, null, extradata), false);
        byte[] idr = [0, 0, 0, 1, 0x65, 0x88, 0x84];

        Assert.Equal(extradata, (byte[])plan.Properties.Properties[SeqHeader]);
        Assert.Equal([.. extradata, .. idr], plan.ToSample(new DemuxPacket(0, idr, TimeSpan.Zero, null, TimeSpan.Zero, true)));
        Assert.Equal(idr, plan.ToSample(new DemuxPacket(0, idr, TimeSpan.Zero, null, TimeSpan.Zero, false)));
    }

    [Fact]
    public void Profile7_annexb_packets_drop_nal_62_63()
    {
        var plan = VideoFormatBuilder.Build(Video("hevc", Pq, new DoviConfig(7, 6, 6, true, true), AnnexBVpsSpsPps), true);
        byte[] slice = [0x26, 0x01, 0xAA];
        byte[] rpu = [62 << 1, 1, 0x55];
        byte[] el = [63 << 1, 1, 0x66];

        var sample = plan.ToSample(new DemuxPacket(
            0, [0, 0, 0, 1, .. slice, 0, 0, 1, .. rpu, 0, 0, 0, 1, .. el], TimeSpan.Zero, null, TimeSpan.Zero, false));

        Assert.Equal([0, 0, 0, 1, .. slice], sample);
    }

    [Fact]
    public void Profile84_hlg_has_no_dv_tags()
    {
        // 8.4 (BL compatibility 4, HLG) plays as HLG in v1.
        var plan = VideoFormatBuilder.Build(Video("hevc", 18, new DoviConfig(8, 6, 4, true, false)), dolbyVisionInstalled: true);

        Assert.Null(plan.DvCodecString);
        Assert.False(plan.Properties.Properties.ContainsKey(CodecString));
        Assert.False(plan.Properties.Properties.ContainsKey(RpuNal));
    }

    [Fact]
    public void Profile5_without_dv_extension_has_no_dv_tags()
    {
        var plan = VideoFormatBuilder.Build(Video("hevc", Pq, new DoviConfig(5, 6, 0, true, false)), dolbyVisionInstalled: false);

        Assert.Null(plan.DvCodecString);
        Assert.False(plan.Properties.Properties.ContainsKey(CodecString));
        Assert.False(plan.Properties.Properties.ContainsKey(RpuNal));
    }

    [Fact]
    public void Profile81_keeps_rpu_nal_in_samples()
    {
        var plan = VideoFormatBuilder.Build(Video("hevc", Pq, P81), true);
        byte[] rpu = [62 << 1, 1, 0x55];
        var sample = plan.ToSample(new DemuxPacket(0, [0, 0, 0, 3, .. rpu], TimeSpan.Zero, null, TimeSpan.Zero, false));

        byte[] expected = [0, 0, 0, 1, .. rpu];
        Assert.Equal(expected, sample);
    }

    [Fact]
    public void Sdr_hevc_has_no_hdr10_or_dv_tags()
    {
        var plan = VideoFormatBuilder.Build(Video("hevc", 1, null), true);

        Assert.False(plan.Properties.Properties.ContainsKey(Transfer));
        Assert.False(plan.Properties.Properties.ContainsKey(CodecString));
    }

    [Fact]
    public void Av1_is_passed_through()
    {
        var plan = VideoFormatBuilder.Build(Video("av1", 1, null, []), true);
        byte[] data = [1, 2, 3];

        Assert.Equal(data, plan.ToSample(new DemuxPacket(0, data, TimeSpan.Zero, null, TimeSpan.Zero, true)));
    }

    [Fact]
    public void Unsupported_codec_throws()
    {
        Assert.Throws<UnsupportedMediaException>(() => VideoFormatBuilder.Build(Video("vp9", 1, null), true));
    }
}
