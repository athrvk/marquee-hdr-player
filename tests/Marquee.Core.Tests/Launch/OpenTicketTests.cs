using Marquee.Core.Launch;

namespace Marquee.Core.Tests.Launch;

public sealed class OpenTicketTests
{
    [Fact]
    public void The_newest_open_wins()
    {
        var tickets = new OpenTicket();
        var a = tickets.Begin();
        var b = tickets.Begin();

        Assert.False(tickets.IsLatest(a));
        Assert.True(tickets.IsLatest(b));
    }
}
