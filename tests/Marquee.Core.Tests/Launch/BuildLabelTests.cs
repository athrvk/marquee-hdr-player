using Marquee.Core.Launch;

namespace Marquee.Core.Tests.Launch;

public class BuildLabelTests
{
    [Fact]
    public void Version_marks_the_store_build()
    {
        Assert.Equal("1.2.3", BuildLabel.Version("1.2.3", packaged: false));
        Assert.Equal("1.2.3 Store", BuildLabel.Version("1.2.3", packaged: true));
    }

    [Fact]
    public void StartLine_names_the_store_build_first()
    {
        Assert.Equal("marquee 1.2.3 (store), args: 2 argument(s)", BuildLabel.StartLine("1.2.3", packaged: true, 2));
        Assert.Equal("marquee 1.2.3, args: 2 argument(s)", BuildLabel.StartLine("1.2.3", packaged: false, 2));
    }
}
