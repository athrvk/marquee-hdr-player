using Marquee.Core.Identity;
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

public class MediaControlsDisplayTests
{
    [Fact]
    public void Nothing_identified_shows_Marquee_alone()
    {
        Assert.Equal(new MediaDisplay("Marquee", null), MediaControlsModel.Display(null));
        Assert.Equal(new MediaDisplay("Marquee", null),
            MediaControlsModel.Display(new TitleInfo("  ", 2021, null, [], null, null)));
    }

    [Fact]
    public void A_series_shows_the_show_and_the_season_episode_and_episode_name()
    {
        var t = new TitleInfo("Northbound", 2019, 1, [3], "The Pass", null);

        Assert.Equal(new MediaDisplay("Northbound", "S1 · E3 · The Pass"), MediaControlsModel.Display(t));
    }

    [Fact]
    public void A_series_without_an_episode_name_shows_the_season_and_episode()
    {
        var t = new TitleInfo("Northbound", null, 1, [3], null, null);

        Assert.Equal(new MediaDisplay("Northbound", "S1 · E3"), MediaControlsModel.Display(t));
    }

    [Fact]
    public void A_multi_episode_file_shows_the_range()
    {
        var t = new TitleInfo("Northbound", null, 2, [5, 6], "", null);

        Assert.Equal(new MediaDisplay("Northbound", "S2 · E5–6"), MediaControlsModel.Display(t));
    }

    [Fact]
    public void A_season_with_no_episode_number_shows_a_question_mark()
    {
        var t = new TitleInfo("Northbound", null, 2, [], null, null);

        Assert.Equal(new MediaDisplay("Northbound", "S2 · E?"), MediaControlsModel.Display(t));
    }

    [Fact]
    public void A_film_shows_the_film_and_its_year()
    {
        Assert.Equal(new MediaDisplay("Glass Orchard", "2021"),
            MediaControlsModel.Display(new TitleInfo("Glass Orchard", 2021, null, [], null, null)));
        Assert.Equal(new MediaDisplay("Glass Orchard", null),
            MediaControlsModel.Display(new TitleInfo("Glass Orchard", null, null, [], null, null)));
    }
}
