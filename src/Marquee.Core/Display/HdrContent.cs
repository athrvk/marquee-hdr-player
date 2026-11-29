using Marquee.Core.Demux;
using Marquee.Core.Video;

namespace Marquee.Core.Display;

public static class HdrContent
{
    private const int TransferPq = 16;  // AVCOL_TRC_SMPTE2084
    private const int TransferHlg = 18; // AVCOL_TRC_ARIB_STD_B67

    /// <summary>
    /// True when the video needs the display in HDR: a PQ or HLG transfer, or a stream Marquee presents as Dolby Vision
    /// (<see cref="DolbyVisionSupport.PresentsAsDolbyVision"/>). Other DV streams play as their base layer, which carries
    /// its own transfer, so an SDR-base DV file does not switch HDR on.
    /// </summary>
    public static bool IsHdr(StreamInfo? video, bool dolbyVisionInstalled) =>
        video is not null
        && (video.ColorTransfer is TransferPq or TransferHlg
            || DolbyVisionSupport.PresentsAsDolbyVision(video.Dovi, dolbyVisionInstalled));
}
