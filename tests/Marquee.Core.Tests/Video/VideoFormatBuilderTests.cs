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

    // HDR10 static metadata attributes (Windows SDK um/mfapi.h).
    private static readonly Guid MaxMastering = new("d6c6b997-272f-4ca1-8d00-8042111a0ff6");
    private static readonly Guid MinMastering = new("839a4460-4e7e-4b4f-ae79-cc08905c7b27");
    private static readonly Guid MaxCll = new("50253128-c110-4de4-98ae-46a324fae6da");
    private static readonly Guid MaxFall = new("58d4bf57-6f52-4733-a195-a9e29ecf9e27");
    private static readonly Guid[] Hdr10Keys = [MaxMastering, MinMastering, MaxCll, MaxFall];

    private static readonly MasteringDisplay Mastering1000 = new(MinLuminance: 0.005, MaxLuminance: 1000);
    private static readonly ContentLight Light1000x400 = new(MaxCll: 1000, MaxFall: 400);

    // avcC: version 1, profile/compat/level, length size 4, one SPS, one PPS.
    private static byte[] AvcC()
    {
        byte[] sps = [0x67, 0x42, 0xC0, 0x0D];
        byte[] pps = [0x68, 0xCE, 0x0F];
        return [1, 0x42, 0xC0, 0x0D, 0xFF, 0xE1, 0, (byte)sps.Length, .. sps, 1, 0, (byte)pps.Length, .. pps];
    }

    [Theory]
    [InlineData("hevc")]
    [InlineData("h264")]
    [InlineData("av1")]
    public void Hdr10_attributes_are_set_without_dv_tags(string codec)
    {
        byte[] extra = codec switch { "h264" => AvcC(), "av1" => [], _ => HvcC() };
        var video = Video(codec, Pq, null, extra) with { Mastering = Mastering1000, Light = Light1000x400 };

        var plan = VideoFormatBuilder.Build(video, dolbyVisionInstalled: true);
        var p = plan.Properties.Properties;

        Assert.Equal(1000u, p[MaxMastering]);
        Assert.Equal(50u, p[MinMastering]); // 0.005 nits in 0.0001-nit units
        Assert.Equal(1000u, p[MaxCll]);
        Assert.Equal(400u, p[MaxFall]);
    }

    [Fact]
    public void A_dv_tagged_stream_gets_no_hdr10_attributes()
    {
        var video = Video("hevc", Pq, P81) with { Mastering = Mastering1000, Light = Light1000x400 };

        var plan = VideoFormatBuilder.Build(video, dolbyVisionInstalled: true);

        Assert.Equal("dvhe.08", plan.DvCodecString);
        foreach (var key in Hdr10Keys) Assert.False(plan.Properties.Properties.ContainsKey(key), key.ToString());
    }

    [Fact]
    public void A_dv_stream_without_the_extensions_gets_them()
    {
        var video = Video("hevc", Pq, P81) with { Mastering = Mastering1000, Light = Light1000x400 };

        var plan = VideoFormatBuilder.Build(video, dolbyVisionInstalled: false);
        var p = plan.Properties.Properties;

        Assert.Null(plan.DvCodecString);
        Assert.Equal(1000u, p[MaxMastering]);
        Assert.Equal(50u, p[MinMastering]);
        Assert.Equal(1000u, p[MaxCll]);
        Assert.Equal(400u, p[MaxFall]);
    }

    [Fact]
    public void Only_known_values_are_set()
    {
        // FFmpeg's has_luminance = 0 gives no mastering luminance at all; a zero is not a known value either.
        var maxOnly = Video("hevc", Pq, null) with { Mastering = new(MinLuminance: null, MaxLuminance: 4000) };
        var p = VideoFormatBuilder.Build(maxOnly, false).Properties.Properties;
        Assert.Equal(4000u, p[MaxMastering]);
        Assert.False(p.ContainsKey(MinMastering));
        Assert.False(p.ContainsKey(MaxCll));
        Assert.False(p.ContainsKey(MaxFall));

        var partial = Video("hevc", Pq, null) with
        {
            Mastering = new(MinLuminance: 0.0001, MaxLuminance: 0),
            Light = new(MaxCll: 0, MaxFall: 180),
        };
        p = VideoFormatBuilder.Build(partial, false).Properties.Properties;
        Assert.False(p.ContainsKey(MaxMastering));
        Assert.Equal(1u, p[MinMastering]);
        Assert.False(p.ContainsKey(MaxCll));
        Assert.Equal(180u, p[MaxFall]);

        var none = VideoFormatBuilder.Build(Video("hevc", Pq, null), false).Properties.Properties;
        foreach (var key in Hdr10Keys) Assert.False(none.ContainsKey(key), key.ToString());
    }

    [Theory]
    [InlineData("hevc")]
    [InlineData("h264")]
    public void Empty_extradata_builds_as_annex_b(string codec)
    {
        // MPEG-TS whose parameter sets FFmpeg never put in the extradata: the packets are Annex-B all the same.
        var plan = VideoFormatBuilder.Build(Video(codec, 0, null, []), false);
        byte[] slice = codec == "hevc" ? [0, 0, 0, 1, 0x26, 0x01, 0xAA] : [0, 0, 0, 1, 0x65, 0x88, 0x84];

        Assert.Equal(slice, plan.ToSample(new DemuxPacket(0, slice, TimeSpan.Zero, null, TimeSpan.Zero, true)));
        Assert.Equal(slice, plan.ToSample(new DemuxPacket(0, slice, TimeSpan.Zero, null, TimeSpan.Zero, false)));
    }

    [Theory]
    [InlineData("hevc")]
    [InlineData("h264")]
    public void The_first_keyframes_parameter_sets_prefix_a_later_keyframe_without_them(string codec)
    {
        bool hevc = codec == "hevc";
        byte[] parameterSets = hevc
            ? [0, 0, 0, 1, 0x40, 0x01, 0x0C, 0, 0, 0, 1, 0x42, 0x01, 0x01, 0, 0, 0, 1, 0x44, 0x01, 0xC1]
            : [0, 0, 0, 1, 0x67, 0x42, 0xC0, 0x0D, 0, 0, 0, 1, 0x68, 0xCE, 0x0F];
        byte[] idr = hevc ? [0, 0, 0, 1, 0x26, 0x01, 0xAA] : [0, 0, 0, 1, 0x65, 0x88, 0x84];
        byte[] aud = hevc ? [0, 0, 0, 1, 0x46, 0x01, 0x50] : [0, 0, 0, 1, 0x09, 0xF0];
        var plan = VideoFormatBuilder.Build(Video(codec, 0, null, []), false);

        // A keyframe before any parameter set has been seen passes through as it is.
        Assert.Equal(idr, plan.ToSample(Key(idr)));

        // Keyframe 1 carries its own: it is not prefixed again.
        byte[] first = [.. parameterSets, .. idr];
        Assert.Equal(first, plan.ToSample(Key(first)));

        // Keyframe 2 carries none: keyframe 1's go in front of it (after its AUD when it has one). A delta frame stays as it is.
        Assert.Equal([.. parameterSets, .. idr], plan.ToSample(Key(idr)));
        Assert.Equal([.. aud, .. parameterSets, .. idr], plan.ToSample(Key([.. aud, .. idr])));
        Assert.Equal(idr, plan.ToSample(new DemuxPacket(0, idr, TimeSpan.Zero, null, TimeSpan.Zero, false)));
    }

    [Fact]
    public void The_prefix_goes_after_a_leading_aud()
    {
        // HEVC, Annex-B extradata (MPEG-TS): the AUD (NAL type 35, header 0x46 0x01) stays first.
        var hevc = VideoFormatBuilder.Build(Video("hevc", 0, null, AnnexBVpsSpsPps), false);
        byte[] hevcAud = [0, 0, 0, 1, 0x46, 0x01, 0x50];
        byte[] hevcIdr = [0, 0, 1, 0x26, 0x01, 0xAA];
        Assert.Equal([.. hevcAud, .. AnnexBVpsSpsPps, .. hevcIdr], hevc.ToSample(Key([.. hevcAud, .. hevcIdr])));

        // H.264 (NAL type 9), from an avcC record: the length-prefixed packet becomes Annex-B first.
        var h264 = VideoFormatBuilder.Build(Video("h264", 0, null, AvcC()), false);
        var header = (byte[])h264.Properties.Properties[SeqHeader];
        byte[] audNal = [0x09, 0xF0];
        byte[] idrNal = [0x65, 0x88, 0x84];
        Assert.Equal(
            [0, 0, 0, 1, .. audNal, .. header, 0, 0, 0, 1, .. idrNal],
            h264.ToSample(Key([0, 0, 0, 2, .. audNal, 0, 0, 0, 3, .. idrNal])));
    }

    [Fact]
    public void Without_an_aud_the_prefix_goes_first()
    {
        var hevc = VideoFormatBuilder.Build(Video("hevc", 0, null, AnnexBVpsSpsPps), false);
        byte[] sei = [0, 0, 0, 1, 0x4E, 0x01, 0x11];
        byte[] idr = [0, 0, 1, 0x26, 0x01, 0xAA];
        Assert.Equal([.. AnnexBVpsSpsPps, .. sei, .. idr], hevc.ToSample(Key([.. sei, .. idr])));

        byte[] extradata = [0, 0, 0, 1, 0x67, 0x42, 0xC0, 0x0D, 0, 0, 0, 1, 0x68, 0xCE, 0x0F];
        var h264 = VideoFormatBuilder.Build(Video("h264", 0, null, extradata), false);
        byte[] avcIdr = [0, 0, 0, 1, 0x65, 0x88, 0x84];
        Assert.Equal([.. extradata, .. avcIdr], h264.ToSample(Key(avcIdr)));
    }

    private static DemuxPacket Key(byte[] data) => new(0, data, TimeSpan.Zero, null, TimeSpan.Zero, true);

    // ---- A Dolby Vision profile 8.1 keyframe, byte for byte (M8 final wave, B1) ----
    // The expected bytes are written by hand, never captured from the code. docs/dolby-vision-and-atmos.md gives Annex-B
    // samples (4-byte start codes), the RPU (NAL type 62, header 0x7C 0x01) left in place, and the stream tagged dvhe.08 + RPU
    // NAL type 62. The parameter sets (VPS 32, SPS 33, PPS 34) in front of each keyframe come from the design (the Annex-B
    // conversion with the VPS/SPS/PPS sequence header) and D3 (m8-picture-subtitles-sweep.md): an access unit delimiter (NAL
    // type 35, header 0x46 0x01) must be the access unit's first NAL unit (the HEVC spec), so the parameter sets go right
    // behind it. Order: AUD, VPS, SPS, PPS, IDR (type 19, header 0x26 0x01), RPU.

    // hvcC with one tiny VPS/SPS/PPS each (see HvcC): 0x40 0x01 0x77, 0x42 0x01 0x77, 0x44 0x01 0x77; NAL lengths in 4 bytes.
    private static readonly byte[] DvKeyframeWithAud =
    [
        0x00, 0x00, 0x00, 0x01, 0x46, 0x01, 0x50,             // AUD
        0x00, 0x00, 0x00, 0x01, 0x40, 0x01, 0x77,             // VPS
        0x00, 0x00, 0x00, 0x01, 0x42, 0x01, 0x77,             // SPS
        0x00, 0x00, 0x00, 0x01, 0x44, 0x01, 0x77,             // PPS
        0x00, 0x00, 0x00, 0x01, 0x26, 0x01, 0xAF, 0x11, 0x22, // IDR_W_RADL
        0x00, 0x00, 0x00, 0x01, 0x7C, 0x01, 0x19, 0x08, 0x09, // Dolby Vision RPU (NAL 62)
    ];

    private static readonly byte[] DvKeyframeWithoutAud =
    [
        0x00, 0x00, 0x00, 0x01, 0x40, 0x01, 0x77,             // VPS
        0x00, 0x00, 0x00, 0x01, 0x42, 0x01, 0x77,             // SPS
        0x00, 0x00, 0x00, 0x01, 0x44, 0x01, 0x77,             // PPS
        0x00, 0x00, 0x00, 0x01, 0x26, 0x01, 0xAF, 0x11, 0x22, // IDR_W_RADL
        0x00, 0x00, 0x00, 0x01, 0x7C, 0x01, 0x19, 0x08, 0x09, // Dolby Vision RPU (NAL 62)
    ];

    private static VideoPlan DvProfile81(byte[]? extradata = null)
    {
        var plan = VideoFormatBuilder.Build(Video("hevc", Pq, P81, extradata), dolbyVisionInstalled: true);
        Assert.Equal("dvhe.08", plan.Properties.Properties[CodecString]);
        Assert.Equal(62u, plan.Properties.Properties[RpuNal]);
        return plan;
    }

    [Fact]
    public void A_dv_profile_81_mkv_keyframe_with_an_aud_is_aud_then_parameter_sets_then_idr_then_rpu()
    {
        // Matroska: length-prefixed NAL units (a disc remux keeps the AUD).
        byte[] packet =
        [
            0x00, 0x00, 0x00, 0x03, 0x46, 0x01, 0x50,
            0x00, 0x00, 0x00, 0x05, 0x26, 0x01, 0xAF, 0x11, 0x22,
            0x00, 0x00, 0x00, 0x05, 0x7C, 0x01, 0x19, 0x08, 0x09,
        ];
        Assert.Equal(DvKeyframeWithAud, DvProfile81().ToSample(Key(packet)));
    }

    [Fact]
    public void A_dv_profile_81_mkv_keyframe_without_an_aud_is_parameter_sets_then_idr_then_rpu()
    {
        byte[] packet =
        [
            0x00, 0x00, 0x00, 0x05, 0x26, 0x01, 0xAF, 0x11, 0x22,
            0x00, 0x00, 0x00, 0x05, 0x7C, 0x01, 0x19, 0x08, 0x09,
        ];
        Assert.Equal(DvKeyframeWithoutAud, DvProfile81().ToSample(Key(packet)));
    }

    [Fact]
    public void A_dv_profile_81_ts_keyframe_with_and_without_an_aud_comes_out_the_same()
    {
        // MPEG-TS: Annex-B extradata (the same VPS/SPS/PPS) and Annex-B packets.
        byte[] extradata =
        [
            0x00, 0x00, 0x00, 0x01, 0x40, 0x01, 0x77,
            0x00, 0x00, 0x00, 0x01, 0x42, 0x01, 0x77,
            0x00, 0x00, 0x00, 0x01, 0x44, 0x01, 0x77,
        ];
        var plan = DvProfile81(extradata);
        byte[] withAud =
        [
            0x00, 0x00, 0x00, 0x01, 0x46, 0x01, 0x50,
            0x00, 0x00, 0x00, 0x01, 0x26, 0x01, 0xAF, 0x11, 0x22,
            0x00, 0x00, 0x00, 0x01, 0x7C, 0x01, 0x19, 0x08, 0x09,
        ];
        byte[] withoutAud =
        [
            0x00, 0x00, 0x00, 0x01, 0x26, 0x01, 0xAF, 0x11, 0x22,
            0x00, 0x00, 0x00, 0x01, 0x7C, 0x01, 0x19, 0x08, 0x09,
        ];
        Assert.Equal(DvKeyframeWithAud, plan.ToSample(Key(withAud)));
        Assert.Equal(DvKeyframeWithoutAud, plan.ToSample(Key(withoutAud)));
    }

    [Fact]
    public void Unsupported_codec_throws()
    {
        Assert.Throws<UnsupportedMediaException>(() => VideoFormatBuilder.Build(Video("vp9", 1, null), true));
    }
}
