using Marquee.Core.Screen;

namespace Marquee.Core.Update;

/// <summary>Where an update offer may show.</summary>
public enum UpdateSurface { ReadyScreen, PausedCard, FinishedCard }

/// <summary>
/// Where an offer may show (M10). An offer never shows while an item plays. <c>ready</c> in every method means the ready screen
/// exists (it mirrors <see cref="ScreenModel.SetReady"/>, which only a source replacing it clears), not that it is visible: the
/// update card hides the ready screen while it is open (pre-flight U5).
/// </summary>
public static class UpdateSurfaces
{
    /// <summary>
    /// The calm spot the offer may use now: the ready screen (<paramref name="ready"/>, no card), the Paused card or the Finished
    /// card. Null while an item plays, under the error, setup or update card, or while another notice shows.
    /// </summary>
    public static UpdateSurface? CalmSpot(ScreenState state, bool ready)
    {
        if (state.Notice is not null || state.SetupCard || state.UpdateCard) return null;
        return state.Card switch
        {
            Card.Paused => UpdateSurface.PausedCard,
            Card.Finished => UpdateSurface.FinishedCard,
            Card.None when ready => UpdateSurface.ReadyScreen,
            _ => null,
        };
    }

    /// <summary>
    /// The quiet offer line shows on the ready screen and on the Finished card only: never on Paused, never while playing, and
    /// not after "Not now" this session (<paramref name="notNow"/>).
    /// </summary>
    public static bool OfferLineShows(ScreenState state, bool ready, bool notNow) =>
        !notNow && (state.Card == Card.Finished || (state.Card == Card.None && ready));
}

/// <summary>
/// Closes an open update card when playback starts. Edge-triggered: <see cref="ShouldClose"/> is true only on a change from calm
/// (the ready screen, Paused or Finished) to playing (no card, no ready screen) after <see cref="Opened"/>. A card opened from
/// the menu while the film still plays sees None, then Paused (the pause intent lands), and closes on the next Paused to None.
/// The caller feeds every state change, including the one at the moment it opens the card.
/// </summary>
public sealed class UpdateCardWatch
{
    private bool _open, _wasCalm;

    /// <summary>The card opened.</summary>
    public void Opened() { _open = true; _wasCalm = false; }

    /// <summary>The card closed some other way: nothing more to watch.</summary>
    public void Closed() { _open = false; _wasCalm = false; }

    /// <summary>True once, on the calm-to-playing change after <see cref="Opened"/>; the watch then stops until the next open.</summary>
    public bool ShouldClose(ScreenState state, bool ready)
    {
        if (!_open) return false;
        bool playing = state.Card == Card.None && !ready;
        bool calm = state.Card is Card.Paused or Card.Finished || (state.Card == Card.None && ready);
        if (playing && _wasCalm)
        {
            Closed();
            return true;
        }
        if (calm) _wasCalm = true;
        else if (playing) _wasCalm = false;
        return false;
    }
}
