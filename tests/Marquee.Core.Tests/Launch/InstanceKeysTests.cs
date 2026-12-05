using Marquee.Core.Launch;

namespace Marquee.Core.Tests.Launch;

public class InstanceKeysTests
{
    [Fact]
    public void The_four_keys()
    {
        Assert.Equal("Marquee", InstanceKeys.For(debug: false, packaged: false));
        Assert.Equal("Marquee-Dev", InstanceKeys.For(debug: true, packaged: false));
        Assert.Equal("Marquee-Store", InstanceKeys.For(debug: false, packaged: true));
        Assert.Equal("Marquee-Store-Dev", InstanceKeys.For(debug: true, packaged: true));
        var all = new[] { false, true }.SelectMany(d => new[] { false, true }.Select(p => InstanceKeys.For(d, p)));
        Assert.Equal(4, all.Distinct().Count());
    }
}
