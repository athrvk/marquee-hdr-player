using Marquee.Core.Demux;

namespace Marquee.Core.Display;

public static class HdrContent
{
    private const int TransferPq = 16;  // AVCOL_TRC_SMPTE2084
    private const int TransferHlg = 18; // AVCOL_TRC_ARIB_STD_B67

    /// <summary>
    /// True when the video needs the display in HDR: a PQ or HLG transfer, or a Dolby Vision stream when the DV plugin is
    /// installed (without it, DV is played as its base layer, which carries its own transfer).
    /// </summary>
    public static bool IsHdr(StreamInfo? video, bool dolbyVisionInstalled) =>
        video is not null
        && (video.ColorTransfer is TransferPq or TransferHlg || (video.Dovi is not null && dolbyVisionInstalled));
}
