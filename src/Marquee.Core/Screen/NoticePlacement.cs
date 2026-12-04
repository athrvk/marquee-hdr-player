namespace Marquee.Core.Screen;

/// <summary>Where the notice line sits in the top-left corner; the view turns it into a top.</summary>
public enum NoticeSpot
{
    /// <summary>The cards' top: nothing else is in the corner.</summary>
    Top,
    /// <summary>Under the paused card.</summary>
    BelowCard,
    /// <summary>Under the buffering line in its own place.</summary>
    BelowBuffering,
    /// <summary>Under the first-run card, or the update card (it places like it; the view picks the open card's bottom).</summary>
    BelowSetupCard,
    /// <summary>Under the buffering line, which is itself under the first-run card.</summary>
    BelowSetupCardAndBuffering,
}

public static class NoticePlacement
{
    /// <summary>
    /// The notice line is not a card: it shows with the first-run card too, below it (and below the buffering line when
    /// that shows there as well). Otherwise it goes under the paused card, else under the buffering line, else at the top.
    /// The opening line takes the buffering line's place (<see cref="ScreenState.WaitLine"/>), so the notice goes under it too.
    /// </summary>
    public static NoticeSpot For(ScreenState state) =>
        state.SetupCard || state.UpdateCard ? state.WaitLine is not null ? NoticeSpot.BelowSetupCardAndBuffering : NoticeSpot.BelowSetupCard
        : state.Card == Card.Paused ? NoticeSpot.BelowCard
        : state.WaitLine is not null ? NoticeSpot.BelowBuffering
        : NoticeSpot.Top;
}
