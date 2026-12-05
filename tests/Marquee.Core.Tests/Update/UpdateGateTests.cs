using Marquee.Core.Update;

namespace Marquee.Core.Tests.Update;

public sealed class UpdateGateTests
{
    [Fact]
    public void Packaged_and_debug_never_check()
    {
        Assert.Equal("off (packaged)", UpdateGate.WhyNot(UpdateKind.Packaged, true, true, false));
        Assert.Equal("off (debug build)", UpdateGate.WhyNot(UpdateKind.Debug, true, true, false));
    }

    [Fact]
    public void Packaged_never_checks_even_under_the_seam()
        => Assert.Equal("off (packaged)", UpdateGate.WhyNot(UpdateKind.Packaged, true, true, devSeam: true));

    [Fact]
    public void Unreadable_settings_fail_closed()
        => Assert.Equal("off (settings unreadable)", UpdateGate.WhyNot(UpdateKind.Installed, null, true, false));

    [Fact]
    public void Turned_off_means_off_even_under_the_seam()
        => Assert.Equal("off (turned off in settings)", UpdateGate.WhyNot(UpdateKind.Portable, false, true, devSeam: true));

    [Fact]
    public void Not_disclosed_at_startup_means_no_check()
        => Assert.Equal("not disclosed yet, no check this session", UpdateGate.WhyNot(UpdateKind.Installed, true, false, false));

    [Fact]
    public void The_seam_skips_the_disclosure()
        => Assert.Null(UpdateGate.WhyNot(UpdateKind.Installed, true, false, devSeam: true));

    [Fact]
    public void Disclosed_and_on_checks()
        => Assert.Null(UpdateGate.WhyNot(UpdateKind.Portable, true, true, false));
}