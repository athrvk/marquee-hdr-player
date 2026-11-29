using Marquee.Core.Display;

namespace Marquee.Core.Tests.Display;

public class WindowsHdrDecodeTests
{
    [Theory]
    [InlineData(0x33u, 2, true, true)]   // HDR on (real reading)
    [InlineData(0x11u, 0, true, false)]  // HDR off (real reading)
    [InlineData(0x31u, 0, true, false)]  // user-enabled flag set, display still SDR (real reading after a refused SET)
    [InlineData(0x33u, 1, true, false)]  // WCG mode is not HDR
    public void DecodeInfo2_enabled_only_when_the_display_is_in_HDR_mode(uint value, int mode, bool supported, bool enabled)
    {
        var (s, e) = WindowsHdrDisplay.DecodeInfo2(value, mode);
        Assert.Equal(supported, s);
        Assert.Equal(enabled, e);
    }
}
