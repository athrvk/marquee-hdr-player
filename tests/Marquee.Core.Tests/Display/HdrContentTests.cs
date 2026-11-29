using Marquee.Core.Demux;
using Marquee.Core.Display;

namespace Marquee.Core.Tests.Display;

public class HdrContentTests
{
    private const int Bt709 = 1;
    private const int Pq = 16;  // AVCOL_TRC_SMPTE2084
    private const int Hlg = 18; // AVCOL_TRC_ARIB_STD_B67

    private static StreamInfo Video(int transfer, DoviConfig? dovi) => new(
        0, StreamKind.Video, "hevc", null, null, true, false, false, false, false,
        0, 0, 0, 0, 0, 3840, 2160, 23.976, transfer, 9, 9, 1, [], dovi);

    public static TheoryData<string, StreamInfo?, bool, bool> Cases => new()
    {
        { "PQ", Video(Pq, null), false, true },
        { "HLG", Video(Hlg, null), false, true },
        { "DV with DV installed", Video(Bt709, new DoviConfig(5, 6, 0, true, false)), true, true },
        { "DV without DV installed, SDR transfer", Video(Bt709, new DoviConfig(5, 6, 0, true, false)), false, false },
        { "SDR", Video(Bt709, null), true, false },
        { "no video", null, true, false },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void IsHdr(string name, StreamInfo? video, bool dolbyVisionInstalled, bool expected)
    {
        Assert.True(HdrContent.IsHdr(video, dolbyVisionInstalled) == expected, name);
    }
}
