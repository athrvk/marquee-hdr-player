using Marquee.Core.Playback;
using Marquee.Core.Screen;

namespace Marquee.Core.Tests.Playback;

public class MediaControlsModelTests
{
    [Theory]
    [InlineData(Card.None, false, false)]
    [InlineData(Card.None, true, true)]
    [InlineData(Card.Paused, false, true)]
    [InlineData(Card.Finished, true, false)]
    [InlineData(Card.Error, false, false)]
    public void No_item_is_closed_with_everything_disabled(Card card, bool paused, bool nextAvailable)
    {
        var state = MediaControlsModel.From(hasItem: false, card, paused, nextAvailable);

        Assert.Equal(MediaStatus.Closed, state.Status);
        Assert.False(state.PlayEnabled);
        Assert.False(state.PauseEnabled);
        Assert.False(state.NextEnabled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Error_card_is_stopped_with_play_pause_and_next_disabled(bool nextAvailable)
    {
        var state = MediaControlsModel.From(hasItem: true, Card.Error, paused: false, nextAvailable);

        Assert.Equal(MediaStatus.Stopped, state.Status);
        Assert.False(state.PlayEnabled);
        Assert.False(state.PauseEnabled);
        Assert.False(state.NextEnabled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Finished_card_is_stopped_with_play_enabled_pause_disabled_and_next_from_availability(bool nextAvailable)
    {
        var state = MediaControlsModel.From(hasItem: true, Card.Finished, paused: false, nextAvailable);

        Assert.Equal(MediaStatus.Stopped, state.Status);
        Assert.True(state.PlayEnabled);
        Assert.False(state.PauseEnabled);
        Assert.Equal(nextAvailable, state.NextEnabled);
    }

    [Theory]
    [InlineData(Card.None, false, MediaStatus.Playing)]
    [InlineData(Card.None, true, MediaStatus.Paused)]
    [InlineData(Card.Paused, false, MediaStatus.Playing)]
    [InlineData(Card.Paused, true, MediaStatus.Paused)]
    public void Otherwise_reports_playing_or_paused_with_play_and_pause_enabled_and_next_disabled(
        Card card, bool paused, MediaStatus expected)
    {
        var state = MediaControlsModel.From(hasItem: true, card, paused, nextAvailable: true);

        Assert.Equal(expected, state.Status);
        Assert.True(state.PlayEnabled);
        Assert.True(state.PauseEnabled);
        Assert.False(state.NextEnabled);
    }

    [Fact]
    public void A_held_play_reports_Playing()
    {
        // The caller passes the intent-aware paused flag: a Play is pending, so the player's Paused is not the user's state.
        var state = MediaControlsModel.From(hasItem: true, Card.None, paused: false, nextAvailable: false);

        Assert.Equal(MediaStatus.Playing, state.Status);
    }
}
