using Marquee.Core.Launch;

namespace Marquee.Core.Tests.Launch;

public class PackageIdentityTests
{
    [Fact]
    public void Aumid_is_family_bang_App() =>
        Assert.Equal("Marquee.Placeholder_1abc2def3ghj4!App", PackageIdentity.Aumid("Marquee.Placeholder_1abc2def3ghj4"));

    [Fact]
    public void Unpackaged_has_no_family_name()
    {
        Assert.False(PackageIdentity.HasIdentity());
        Assert.Null(PackageIdentity.FamilyName());
    }
}
