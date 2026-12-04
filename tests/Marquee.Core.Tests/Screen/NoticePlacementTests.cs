using Marquee.Core.Screen;

namespace Marquee.Core.Tests.Screen;

public class NoticePlacementTests
{
    private static ScreenState State(Card card = Card.None, bool buffering = false, bool setup = false, string? notice = "n") =>
        new(card, Dim: false, BarVisible: false, CursorVisible: false, BufferingLine: buffering, Notice: notice,
            ErrorMessage: null, SetupCard: setup);

    [Fact]
    public void Alone_it_sits_at_the_cards_top() => Assert.Equal(NoticeSpot.Top, NoticePlacement.For(State()));

    [Fact]
    public void Under_the_paused_card() => Assert.Equal(NoticeSpot.BelowCard, NoticePlacement.For(State(Card.Paused)));

    [Fact]
    public void Under_the_buffering_line() =>
        Assert.Equal(NoticeSpot.BelowBuffering, NoticePlacement.For(State(buffering: true)));

    [Fact]
    public void The_notice_is_not_a_card_it_shows_below_the_setup_card() =>
        Assert.Equal(NoticeSpot.BelowSetupCard, NoticePlacement.For(State(setup: true)));

    [Fact]
    public void Below_the_setup_card_it_stacks_under_the_buffering_line() =>
        Assert.Equal(NoticeSpot.BelowSetupCardAndBuffering, NoticePlacement.For(State(buffering: true, setup: true)));

    [Fact]
    public void The_setup_card_outranks_the_paused_card_it_hides() =>
        Assert.Equal(NoticeSpot.BelowSetupCard, NoticePlacement.For(State(Card.Paused, setup: true)));

    [Fact]
    public void Under_the_update_card_like_the_setup_card()
    {
        var plain = new ScreenState(Card.None, false, false, false, false, "n", null, UpdateCard: true);
        Assert.Equal(NoticeSpot.BelowSetupCard, NoticePlacement.For(plain));
        Assert.Equal(NoticeSpot.BelowSetupCard, NoticePlacement.For(plain with { Card = Card.Paused }));
        Assert.Equal(NoticeSpot.BelowSetupCardAndBuffering, NoticePlacement.For(plain with { BufferingLine = true }));
    }
}
