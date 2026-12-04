using Marquee.Core.Update;

namespace Marquee.Core.Tests.Update;

public sealed class DevUpdateSeamTests
{
    private static readonly string Feed = Path.Combine(Path.GetTempPath(), "feed");

    private static Func<string, string?> Env(string? feed = null, string? current = null, string? kind = null)
        => name => name switch
        {
            DevUpdateSeam.FeedVar => feed,
            DevUpdateSeam.CurrentVar => current,
            DevUpdateSeam.KindVar => kind,
            _ => null,
        };

    [Fact]
    public void A_release_build_ignores_the_variables()
        => Assert.Null(DevUpdateSeam.FromEnvironment(false, Env(feed: Feed, current: "0.0.1", kind: "installed")));

    [Fact]
    public void Debug_without_a_feed_is_no_seam()
    {
        Assert.Null(DevUpdateSeam.FromEnvironment(true, Env()));
        Assert.Null(DevUpdateSeam.FromEnvironment(true, Env(feed: "  ", current: "0.0.1")));
    }

    [Fact]
    public void Debug_with_only_a_feed_has_no_current_or_kind()
        => Assert.Equal(new DevUpdateSeam(Feed, null, null), DevUpdateSeam.FromEnvironment(true, Env(feed: Feed)));

    [Fact]
    public void Debug_with_a_feed_reads_current_and_kind()
    {
        Assert.Equal(new DevUpdateSeam(Feed, new ReleaseVersion(0, 0, 1), UpdateKind.Installed),
            DevUpdateSeam.FromEnvironment(true, Env(Feed, "0.0.1", "installed")));
        Assert.Equal(UpdateKind.Portable, DevUpdateSeam.FromEnvironment(true, Env(Feed, kind: "PORTABLE"))!.Kind);
    }

    [Fact]
    public void Bad_current_or_kind_values_read_as_null()
    {
        var seam = DevUpdateSeam.FromEnvironment(true, Env(Feed, "1.2", "packaged"))!;
        Assert.Null(seam.Current);
        Assert.Null(seam.Kind);
        Assert.Null(DevUpdateSeam.FromEnvironment(true, Env(Feed, kind: "debug"))!.Kind);
    }
}