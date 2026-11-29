using System.Diagnostics;

namespace Marquee.Core.Audio;

public static class ChannelMasks
{
    // FFmpeg AV_CH_* bits 0..17 (FL .. TBR) are the same bits as the WAVE dwChannelMask.
    private const ulong WaveBits = (1UL << 18) - 1;

    /// <summary>Converts an FFmpeg native-order channel mask to a WAVE channel mask. Bits above 17 are dropped and logged.</summary>
    public static uint FromFFmpegLayout(ulong avChannelMask)
    {
        var dropped = avChannelMask & ~WaveBits;
        if (dropped != 0)
            Trace.TraceWarning($"Marquee: dropping channel mask bits with no WAVE equivalent: 0x{dropped:X}.");
        return (uint)(avChannelMask & WaveBits);
    }
}
