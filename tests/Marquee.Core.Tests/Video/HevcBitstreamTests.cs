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

    [Fact]
    public void The_hevc_prefix_keeps_only_parameter_sets()
    {
        // An hvcC with 4 arrays: VPS, a prefix SEI (between VPS and SPS, so a filter that only drops a trailing array
        // fails), SPS, PPS. Only types 32, 33, 34 may reach the keyframe prefix.
        static byte[] Nal(int type, params byte[] payload) => [(byte)(type << 1), 0x01, .. payload];
        static byte[] Array(int type, params byte[][] nals)
        {
            var bytes = new List<byte> { (byte)(0x80 | type), 0, (byte)nals.Length };
            foreach (var nal in nals) bytes.AddRange([(byte)(nal.Length >> 8), (byte)nal.Length, .. nal]);
            return [.. bytes];
        }
        var header = new byte[23];
        header[0] = 1;       // configurationVersion
        header[21] = 0x03;   // lengthSizeMinusOne = 3
        header[22] = 4;      // numOfArrays
        byte[] hvcc =
        [
            .. header,
            .. Array(32, Nal(32, 0xA1)),
            .. Array(39, Nal(39, 0x05, 0x10, 0x20), Nal(39, 0x89, 0x01)),
            .. Array(33, Nal(33, 0xB1, 0xB2)),
            .. Array(34, Nal(34, 0xC1)),
        ];

        var (lengthSize, prefix) = HevcBitstream.ParseHvcC(hvcc);

        Assert.Equal(4, lengthSize);
        byte[] expected =
        [
            0, 0, 0, 1, .. Nal(32, 0xA1),
            0, 0, 0, 1, .. Nal(33, 0xB1, 0xB2),
            0, 0, 0, 1, .. Nal(34, 0xC1),
        ];
        Assert.Equal(expected, prefix);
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
    public void ToAnnexB_rejects_truncated_nal()
    {
        byte[] input = [0, 0, 0, 9, 0x26, 0x01];
        Assert.Throws<InvalidDataException>(() => HevcBitstream.ToAnnexB(input, 4));
    }
}
