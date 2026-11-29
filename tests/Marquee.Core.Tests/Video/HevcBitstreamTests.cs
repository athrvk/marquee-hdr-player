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
