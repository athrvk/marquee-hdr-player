using Marquee.Core.Update;

namespace Marquee.Core.Tests.Update;

public sealed class ReleaseVersionTests
{
    [Theory, InlineData("v0.10.1", 0, 10, 1), InlineData("0.10.1", 0, 10, 1)]
    public void Parses(string s, int a, int b, int c)
    {
        Assert.True(ReleaseVersion.TryParse(s, out var v));
        Assert.Equal(new ReleaseVersion(a, b, c), v);
    }

    [Theory]
    [InlineData("v1.2")]
    [InlineData("1.2.3.4")]
    [InlineData("v1.2.3-rc.1")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("v1.x.3")]
    [InlineData("v1.2.\u0663")] // an Arabic-Indic digit: ASCII digits only
    [InlineData("v99999999999.0.0")] // overflows int
    [InlineData("v1.2.3\n")] // a trailing newline is not a version
    public void Rejects(string? s) => Assert.False(ReleaseVersion.TryParse(s, out _));

    [Fact]
    public void Tag_needs_its_v()
    {
        Assert.False(ReleaseVersion.TryParseTag("0.10.1", out _));
        Assert.True(ReleaseVersion.TryParseTag("v0.10.1", out var v));
        Assert.Equal(new ReleaseVersion(0, 10, 1), v);
        Assert.False(ReleaseVersion.TryParseTag(null, out _));
    }

    [Fact]
    public void Compares_numerically()
    {
        Assert.True(new ReleaseVersion(0, 10, 0) > new ReleaseVersion(0, 9, 9));
        Assert.True(new ReleaseVersion(0, 9, 9) < new ReleaseVersion(0, 10, 0));
        Assert.True(new ReleaseVersion(1, 0, 0) >= new ReleaseVersion(1, 0, 0));
        Assert.True(new ReleaseVersion(1, 0, 0) <= new ReleaseVersion(1, 0, 0));
        Assert.False(new ReleaseVersion(1, 0, 1) <= new ReleaseVersion(1, 0, 0));
        Assert.True(new ReleaseVersion(2, 0, 0) > new ReleaseVersion(1, 99, 99));
    }

    [Fact]
    public void From_assembly_reads_major_minor_build()
        => Assert.Equal(new ReleaseVersion(0, 10, 1), ReleaseVersion.FromAssembly(new Version(0, 10, 1, 0)));

    [Fact]
    public void A_negative_part_reads_zero()
        => Assert.Equal(new ReleaseVersion(0, 10, 0), ReleaseVersion.FromAssembly(new Version(0, 10)));

    [Fact]
    public void Prints_without_a_v() => Assert.Equal("0.10.1", new ReleaseVersion(0, 10, 1).ToString());
}