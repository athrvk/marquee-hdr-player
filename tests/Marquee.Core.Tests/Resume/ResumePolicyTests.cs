using Marquee.Core.Resume;

namespace Marquee.Core.Tests.Resume;

public class ResumePolicyTests
{
    [Theory]
    [InlineData("0:00:30", "1:00:00", null)]
    [InlineData("0:00:30.0000001", "1:00:00", "0:00:30.0000001")]
    [InlineData("0:01:12", "0:45:00", "0:01:12")]
    [InlineData("0:02:00", "1:00:00", "0:02:00")]
    [InlineData("0:57:00", "1:00:00", null)]
    [InlineData("0:56:59", "1:00:00", "0:56:59")]
    [InlineData("0:10:00", "0:00:00", null)]
    public void Start_follows_the_thirty_second_and_95_percent_rules(string position, string duration, string? expected)
    {
        var entry = new ResumeEntry("a.mkv", 10, TimeSpan.Parse(position), TimeSpan.Parse(duration), DateTimeOffset.UnixEpoch);
        Assert.Equal(expected is null ? null : TimeSpan.Parse(expected), ResumePolicy.StartFor(entry));
    }

    [Fact]
    public void No_entry_gives_no_start() => Assert.Null(ResumePolicy.StartFor(null));
}
