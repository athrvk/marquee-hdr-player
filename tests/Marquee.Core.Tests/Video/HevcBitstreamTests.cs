using Marquee.Core.Demux;
using Marquee.Core.IO;
using Marquee.Core.Tests.Fixtures;
using Marquee.Core.Video;

namespace Marquee.Core.Tests.Video;

public class HevcBitstreamTests
{
    [FfmpegFact]
    public void ParseHvcC_returns_length_size_and_vps_sps_pps()
    {
        using var source = new FileByteSource(SyntheticClips.HevcEac3Mkv());
        using var demuxer = MediaDemuxer.Open(source);
        var video = demuxer.Streams[0];

        var (lengthSize, header) = HevcBitstream.ParseHvcC(video.ExtraData);

        Assert.Equal(4, lengthSize);
        Assert.Equal(new byte[] { 0, 0, 0, 1 }, header[..4]);
        var types = new List<int>();
        for (int i = 0; i + 4 < header.Length; i++)
        {
            if (header[i] == 0 && header[i + 1] == 0 && header[i + 2] == 0 && header[i + 3] == 1)
                types.Add((header[i + 4] >> 1) & 0x3F);
        }
        Assert.Contains(32, types);
        Assert.Contains(33, types);
        Assert.Contains(34, types);
    }

    // hvcC building blocks: a NAL (2-byte header), an array of NALs, a record header, an SEI NAL from its messages.

    private static byte[] Nal(int type, params byte[] payload) => [(byte)(type << 1), 0x01, .. payload];

    private static byte[] NalArray(int type, params byte[][] nals)
    {
        var bytes = new List<byte> { (byte)(0x80 | type), 0, (byte)nals.Length };
        foreach (var nal in nals) bytes.AddRange([(byte)(nal.Length >> 8), (byte)nal.Length, .. nal]);
        return [.. bytes];
    }

    private static byte[] HvcC(params byte[][] arrays)
    {
        var header = new byte[23];
        header[0] = 1;                    // configurationVersion
        header[21] = 0x03;                // lengthSizeMinusOne = 3
        header[22] = (byte)arrays.Length; // numOfArrays
        return [.. header, .. arrays.SelectMany(a => a)];
    }

    /// <summary>One SEI message: payload type and size in the 0xFF-extension coding, then the payload.</summary>
    private static byte[] SeiMessage(int type, byte[] payload)
    {
        var bytes = new List<byte>();
        static void Coded(List<byte> to, int value)
        {
            for (; value >= 255; value -= 255) to.Add(0xFF);
            to.Add((byte)value);
        }
        Coded(bytes, type);
        Coded(bytes, payload.Length);
        bytes.AddRange(payload);
        return [.. bytes];
    }

    /// <summary>An SEI NAL of <paramref name="type"/> (39 prefix, 40 suffix): its messages, rbsp trailing bits, then emulation prevention.</summary>
    private static byte[] Sei(int type, params byte[][] messages) =>
        Nal(type, Escape([.. messages.SelectMany(m => m), 0x80]));

    /// <summary>Inserts an emulation-prevention byte (03) after two zero bytes followed by a byte of 00 to 03.</summary>
    private static byte[] Escape(byte[] rbsp)
    {
        var output = new List<byte>();
        int zeros = 0;
        foreach (var b in rbsp)
        {
            if (zeros >= 2 && b <= 3) { output.Add(3); zeros = 0; }
            output.Add(b);
            zeros = b == 0 ? zeros + 1 : 0;
        }
        return [.. output];
    }

    // Mastering display colour volume (SEI 137, 24 bytes): BT.2020 primaries (G, B, R) and D65 white point, max 1000 nits,
    // min 0.0001 nits. The min luminance 00 00 00 01 needs an emulation-prevention byte, so a parser that counts the escaped
    // bytes misreads the size.
    private static readonly byte[] MasteringDisplay =
    [
        0x21, 0x34, 0x9B, 0xAA, 0x19, 0x96, 0x08, 0xFC, 0x8A, 0x48, 0x39, 0x08,
        0x3D, 0x13, 0x40, 0x42,
        0x00, 0x98, 0x96, 0x80,
        0x00, 0x00, 0x00, 0x01,
    ];

    // Content light level (SEI 144, 4 bytes): MaxCLL 1000, MaxFALL 400.
    private static readonly byte[] ContentLightLevel = [0x03, 0xE8, 0x01, 0x90];

    private static byte[] Prefix(params byte[][] nals) => [.. nals.SelectMany(n => (byte[])[0, 0, 0, 1, .. n])];

    [Fact]
    public void The_hevc_prefix_keeps_parameter_sets_and_only_static_HDR_prefix_SEI()
    {
        byte[] vps = Nal(32, 0xA1), sps = Nal(33, 0xB1, 0xB2), pps = Nal(34, 0xC1);
        var hdr = Sei(39, SeiMessage(137, MasteringDisplay), SeiMessage(144, ContentLightLevel));
        var userData = Sei(39, SeiMessage(5, [.. Enumerable.Range(1, 20).Select(i => (byte)i)]));
        var mixed = Sei(39, SeiMessage(137, MasteringDisplay), SeiMessage(5, [1, 2, 3]));
        var suffix = Sei(40, SeiMessage(137, MasteringDisplay), SeiMessage(144, ContentLightLevel));

        var hvcc = HvcC(NalArray(32, vps), NalArray(33, sps), NalArray(34, pps), NalArray(39, hdr, userData, mixed), NalArray(40, suffix));
        var (lengthSize, prefix) = HevcBitstream.ParseHvcC(hvcc);

        Assert.Equal(4, lengthSize);
        Assert.Equal(Prefix(vps, sps, pps, hdr), prefix);
        // The SEI is kept byte for byte, emulation-prevention byte included.
        Assert.Contains(prefix.Select((_, i) => i).Where(i => i + 3 < prefix.Length), i =>
            prefix[i] == 0 && prefix[i + 1] == 0 && prefix[i + 2] == 3 && prefix[i + 3] == 0);
    }

    [Fact]
    public void A_prefix_SEI_between_parameter_sets_keeps_its_place()
    {
        byte[] vps = Nal(32, 0xA1), sps = Nal(33, 0xB1, 0xB2), pps = Nal(34, 0xC1);
        var cll = Sei(39, SeiMessage(144, ContentLightLevel));

        var (_, prefix) = HevcBitstream.ParseHvcC(HvcC(NalArray(32, vps), NalArray(39, cll), NalArray(33, sps), NalArray(34, pps)));

        Assert.Equal(Prefix(vps, cll, sps, pps), prefix);
    }

    [Fact]
    public void SEI_payload_sizes_use_the_FF_extension_coding()
    {
        // A 300-byte 137 message (size coded FF 2D) followed by a 144 message: read right, both are static HDR metadata.
        var big = Sei(39, SeiMessage(137, new byte[300].Select((_, i) => (byte)(i % 7 + 1)).ToArray()), SeiMessage(144, ContentLightLevel));
        // A payload type coded FF 05 (260) is not 137 or 144, whatever its low byte.
        var extendedType = Sei(39, SeiMessage(260, [1, 2, 3, 4]));

        var (_, prefix) = HevcBitstream.ParseHvcC(HvcC(NalArray(32, Nal(32, 0xA1)), NalArray(39, big, extendedType)));

        Assert.Equal(Prefix(Nal(32, 0xA1), big), prefix);
    }

    [Theory]
    [InlineData(new byte[] { 0x80 })]                         // no message at all
    [InlineData(new byte[] { 137, 24, 1, 2, 3, 0x80 })]       // a size past the end
    [InlineData(new byte[] { 144, 4, 3, 0xE8, 1, 0x90, 0x55 })] // something other than trailing bits after the last message
    [InlineData(new byte[] { 0xFF })]                         // a type that never ends
    public void A_malformed_prefix_SEI_is_dropped(byte[] rbsp)
    {
        var (_, prefix) = HevcBitstream.ParseHvcC(HvcC(NalArray(32, Nal(32, 0xA1)), NalArray(39, Nal(39, Escape(rbsp)))));

        Assert.Equal(Prefix(Nal(32, 0xA1)), prefix);
    }

    [Fact]
    public void ToAnnexB_converts_and_preserves_payload()
    {
        byte[] nal1 = [0x26, 0x01, 0xAA, 0xBB, 0xCC];
        byte[] nal2 = [0x4E, 0x01, 0x11];
        byte[] input = [0, 0, 0, 5, .. nal1, 0, 0, 0, 3, .. nal2];

        var output = HevcBitstream.ToAnnexB(input, 4);

        byte[] expected = [0, 0, 0, 1, .. nal1, 0, 0, 0, 1, .. nal2];
        Assert.Equal(expected, output);
    }

    [Fact]
    public void ToAnnexB_supports_two_byte_length_and_drops_requested_types()
    {
        byte[] slice = [0x26, 0x01, 0xAA];
        byte[] rpu = [62 << 1, 0x01, 0x55];
        byte[] input = [0, 3, .. slice, 0, 3, .. rpu];

        var output = HevcBitstream.ToAnnexB(input, 2, new HashSet<int> { 62, 63 });

        byte[] expected = [0, 0, 0, 1, .. slice];
        Assert.Equal(expected, output);
    }

    [Theory]
    [InlineData(new byte[] { 0, 0, 0, 1, 0x40, 0x01 }, true)]
    [InlineData(new byte[] { 0, 0, 1, 0x40, 0x01 }, true)]
    [InlineData(new byte[] { 1, 0x01, 0x60, 0, 0, 0 }, false)] // hvcC: configurationVersion 1
    [InlineData(new byte[] { 1, 0x42, 0xC0, 0x0D, 0xFF }, false)] // avcC
    [InlineData(new byte[] { 0, 0, 2, 1 }, false)]
    [InlineData(new byte[] { 0, 0 }, false)]
    [InlineData(new byte[0], false)]
    public void IsAnnexB_detects_a_leading_start_code(byte[] data, bool expected) =>
        Assert.Equal(expected, HevcBitstream.IsAnnexB(data));

    [FfmpegFact]
    public void Mpegts_extradata_is_annexb_and_mkv_extradata_is_not()
    {
        using var ts = new FileByteSource(SyntheticClips.HevcAacTs());
        using var tsDemuxer = MediaDemuxer.Open(ts);
        using var mkv = new FileByteSource(SyntheticClips.HevcEac3Mkv());
        using var mkvDemuxer = MediaDemuxer.Open(mkv);

        Assert.True(HevcBitstream.IsAnnexB(tsDemuxer.Streams.First(s => s.Kind == StreamKind.Video).ExtraData));
        Assert.False(HevcBitstream.IsAnnexB(mkvDemuxer.Streams.First(s => s.Kind == StreamKind.Video).ExtraData));
    }

    [Fact]
    public void FilterAnnexB_drops_requested_types_across_3_and_4_byte_start_codes()
    {
        byte[] slice = [0x26, 0x01, 0xAA];
        byte[] rpu = [62 << 1, 0x01, 0x55];
        byte[] sei = [0x4E, 0x01, 0x11];
        byte[] input = [0, 0, 1, .. rpu, 0, 0, 0, 1, .. slice, 0, 0, 1, .. sei, 0, 0, 0, 1, .. rpu];

        var output = HevcBitstream.FilterAnnexB(input, new HashSet<int> { 62, 63 });

        Assert.Equal([0, 0, 0, 1, .. slice, 0, 0, 1, .. sei], output);
        Assert.Same(input, HevcBitstream.FilterAnnexB(input, null));
    }

    [Fact]
    public void ParameterSets_keeps_only_vps_sps_pps()
    {
        // HEVC: AUD (35), VPS (32), SPS (33), PPS (34), prefix SEI (39), IDR (19); mixed 3- and 4-byte start codes.
        byte[] aud = [0x46, 0x01, 0x50];
        byte[] vps = [0x40, 0x01, 0x0C];
        byte[] sps = [0x42, 0x01, 0x01];
        byte[] pps = [0x44, 0x01, 0xC1];
        byte[] sei = [0x4E, 0x01, 0x11];
        byte[] idr = [0x26, 0x01, 0xAA];
        byte[] hevc = [0, 0, 1, .. aud, 0, 0, 0, 1, .. vps, 0, 0, 1, .. sps, 0, 0, 1, .. pps, 0, 0, 0, 1, .. sei, 0, 0, 1, .. idr];

        Assert.Equal([0, 0, 0, 1, .. vps, 0, 0, 0, 1, .. sps, 0, 0, 0, 1, .. pps], HevcBitstream.ParameterSets(hevc, hevc: true));
        Assert.Empty(HevcBitstream.ParameterSets([0, 0, 0, 1, .. idr], hevc: true));
        Assert.Empty(HevcBitstream.ParameterSets([], hevc: true));

        // H.264: AUD (9), SPS (7), PPS (8), SEI (6), IDR (5).
        byte[] avcAud = [0x09, 0xF0];
        byte[] avcSps = [0x67, 0x42, 0xC0, 0x0D];
        byte[] avcPps = [0x68, 0xCE, 0x0F];
        byte[] avcSei = [0x06, 0x05, 0x01];
        byte[] avcIdr = [0x65, 0x88, 0x84];
        byte[] h264 = [0, 0, 0, 1, .. avcAud, 0, 0, 1, .. avcSps, 0, 0, 0, 1, .. avcPps, 0, 0, 1, .. avcSei, 0, 0, 1, .. avcIdr];

        Assert.Equal([0, 0, 0, 1, .. avcSps, 0, 0, 0, 1, .. avcPps], HevcBitstream.ParameterSets(h264, hevc: false));
    }

    [Fact]
    public void AfterLeadingAud_is_zero_without_one()
    {
        byte[] idr = [0x26, 0x01, 0xAA];
        byte[] aud = [0x46, 0x01, 0x50];
        Assert.Equal(0, HevcBitstream.AfterLeadingAud([0, 0, 0, 1, .. idr], hevc: true));
        Assert.Equal(0, HevcBitstream.AfterLeadingAud([], hevc: true));
        Assert.Equal(0, HevcBitstream.AfterLeadingAud([0, 0, 0, 1, .. idr, 0, 0, 1, .. aud], hevc: true)); // not leading

        // A leading AUD: the offset is where the next NAL's start code begins (3 or 4 bytes), or the end when it is alone.
        Assert.Equal(7, HevcBitstream.AfterLeadingAud([0, 0, 0, 1, .. aud, 0, 0, 0, 1, .. idr], hevc: true));
        Assert.Equal(6, HevcBitstream.AfterLeadingAud([0, 0, 1, .. aud, 0, 0, 1, .. idr], hevc: true));
        Assert.Equal(7, HevcBitstream.AfterLeadingAud([0, 0, 0, 1, .. aud], hevc: true));

        // H.264's AUD is NAL type 9; HEVC's AUD header read as H.264 is not one, and the reverse.
        byte[] avcAud = [0x09, 0xF0];
        byte[] avcIdr = [0x65, 0x88, 0x84];
        Assert.Equal(6, HevcBitstream.AfterLeadingAud([0, 0, 0, 1, .. avcAud, 0, 0, 0, 1, .. avcIdr], hevc: false));
        Assert.Equal(0, HevcBitstream.AfterLeadingAud([0, 0, 0, 1, .. avcIdr], hevc: false));
        Assert.Equal(0, HevcBitstream.AfterLeadingAud([0, 0, 0, 1, .. aud, 0, 0, 0, 1, .. idr], hevc: false));
        Assert.Equal(0, HevcBitstream.AfterLeadingAud([0, 0, 0, 1, .. avcAud, 0, 0, 0, 1, .. avcIdr], hevc: true));
    }

    [Fact]
    public void ToAnnexB_rejects_truncated_nal()
    {
        byte[] input = [0, 0, 0, 9, 0x26, 0x01];
        Assert.Throws<InvalidDataException>(() => HevcBitstream.ToAnnexB(input, 4));
    }
}
