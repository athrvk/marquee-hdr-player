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

    [Fact]
    public void ToAnnexB_rejects_truncated_nal()
    {
        byte[] input = [0, 0, 0, 9, 0x26, 0x01];
        Assert.Throws<InvalidDataException>(() => HevcBitstream.ToAnnexB(input, 4));
    }
}
