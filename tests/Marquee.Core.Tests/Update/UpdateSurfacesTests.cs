using Marquee.Core.Screen;
using Marquee.Core.Update;

namespace Marquee.Core.Tests.Update;

public class UpdateSurfacesTests
{
    private static ScreenState S(Card card = Card.None, string? notice = null, bool setup = false, bool update = false) =>
        new(card, card != Card.None, false, false, false, notice, null, SetupCard: setup, UpdateCard: update);

    private static readonly ScreenState Playing = S();
    private static readonly ScreenState Paused = S(Card.Paused);
    private static readonly ScreenState Finished = S(Card.Finished);

    [Fact]
    public void Calm_spots_are_the_ready_screen_the_paused_card_and_the_finished_card()
    {
        Assert.Equal(UpdateSurface.ReadyScreen, UpdateSurfaces.CalmSpot(Playing, ready: true));
        Assert.Equal(UpdateSurface.PausedCard, UpdateSurfaces.CalmSpot(Paused, ready: false));
        Assert.Equal(UpdateSurface.FinishedCard, UpdateSurfaces.CalmSpot(Finished, ready: false));
    }

    [Fact]
    public void Never_while_an_item_plays() => Assert.Null(UpdateSurfaces.CalmSpot(Playing, ready: false));

    [Fact]
    public void Another_notice_showing_defers_it() =>
        Assert.Null(UpdateSurfaces.CalmSpot(S(Card.Paused, notice: "Muted"), ready: false));

    [Fact]
    public void Not_under_the_error_setup_or_update_card()
    {
        Assert.Null(UpdateSurfaces.CalmSpot(S(Card.Error), ready: false));
        Assert.Null(UpdateSurfaces.CalmSpot(S(setup: true), ready: true));
        Assert.Null(UpdateSurfaces.CalmSpot(S(Card.Paused, setup: true), ready: false));
        Assert.Null(UpdateSurfaces.CalmSpot(S(update: true), ready: true));
        Assert.Null(UpdateSurfaces.CalmSpot(S(Card.Finished, update: true), ready: false));
    }

    [Fact]
    public void The_offer_line_shows_on_ready_and_finished_never_paused_and_not_after_not_now()
    {
        Assert.True(UpdateSurfaces.OfferLineShows(Playing, ready: true, notNow: false));
        Assert.True(UpdateSurfaces.OfferLineShows(Finished, ready: false, notNow: false));
        Assert.False(UpdateSurfaces.OfferLineShows(Paused, ready: false, notNow: false));
        Assert.False(UpdateSurfaces.OfferLineShows(Playing, ready: false, notNow: false));
        Assert.False(UpdateSurfaces.OfferLineShows(S(Card.Error), ready: false, notNow: false));
        Assert.False(UpdateSurfaces.OfferLineShows(Playing, ready: true, notNow: true));
        Assert.False(UpdateSurfaces.OfferLineShows(Finished, ready: false, notNow: true));
    }

    [Fact]
    public void The_offer_line_stays_true_under_the_first_run_card_on_the_ready_screen() =>
        Assert.True(UpdateSurfaces.OfferLineShows(S(setup: true), ready: true, notNow: false)); // the window checks the view's visibility

    [Fact]
    public void The_card_opened_while_playing_stays_until_a_pause_then_closes_when_playback_resumes()
    {
        var w = new UpdateCardWatch();
        w.Opened();
        Assert.False(w.ShouldClose(Playing, false)); // opened from the menu, the pause still pending
        Assert.False(w.ShouldClose(Paused, false));
        Assert.True(w.ShouldClose(Playing, false));
    }

    [Fact]
    public void The_card_opened_on_the_finished_card_closes_when_watch_again_plays()
    {
        var w = new UpdateCardWatch();
        w.Opened();
        Assert.False(w.ShouldClose(Finished, false));
        Assert.True(w.ShouldClose(Playing, false));
    }

    [Fact]
    public void The_card_opened_on_the_ready_screen_stays_open()
    {
        var w = new UpdateCardWatch();
        w.Opened();
        // The ready screen exists (hidden under the card): ready is true, not the view's visibility (U5).
        Assert.False(w.ShouldClose(Playing, ready: true));
        Assert.False(w.ShouldClose(S(update: true), ready: true));
        // A source replaces the ready screen: ready clears, playback follows.
        Assert.True(w.ShouldClose(Playing, ready: false));
    }

    [Fact]
    public void Nothing_closes_before_it_opens_or_after_it_closed()
    {
        var w = new UpdateCardWatch();
        Assert.False(w.ShouldClose(Paused, false));
        Assert.False(w.ShouldClose(Playing, false));
        w.Opened();
        w.ShouldClose(Paused, false);
        Assert.True(w.ShouldClose(Playing, false));
        Assert.False(w.ShouldClose(Paused, false));
        Assert.False(w.ShouldClose(Playing, false)); // it fires once
    }

    [Fact]
    public void An_error_card_between_does_not_reset_the_calm_edge()
    {
        var w = new UpdateCardWatch();
        w.Opened();
        Assert.False(w.ShouldClose(Paused, false));
        Assert.False(w.ShouldClose(S(Card.Error), false));
        Assert.True(w.ShouldClose(Playing, false));
    }
}
