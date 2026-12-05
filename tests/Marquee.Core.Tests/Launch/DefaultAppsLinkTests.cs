using Marquee.Core.Launch;

namespace Marquee.Core.Tests.Launch;

public class DefaultAppsLinkTests
{
    [Fact]
    public void Unpackaged_is_registeredAppUser() =>
        Assert.Equal("ms-settings:defaultapps?registeredAppUser=Marquee", DefaultAppsLink.For(packaged: false, aumid: "Ignored_1!App"));

    [Fact]
    public void Packaged_escapes_the_AUMID() =>
        Assert.Equal("ms-settings:defaultapps?registeredAUMID=Marquee.Placeholder_1abc2def3ghj4%21App",
            DefaultAppsLink.For(packaged: true, aumid: "Marquee.Placeholder_1abc2def3ghj4!App"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Packaged_without_an_AUMID_opens_the_plain_page(string? aumid) =>
        Assert.Equal("ms-settings:defaultapps", DefaultAppsLink.For(packaged: true, aumid: aumid));
}
