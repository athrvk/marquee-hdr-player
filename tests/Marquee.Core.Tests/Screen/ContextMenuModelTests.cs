using Marquee.Core.Screen;
using Marquee.Core.Tests.Tracks;
using Marquee.Core.Tracks;
using static Marquee.Core.Tracks.PanelModel;

namespace Marquee.Core.Tests.Screen;

public class ContextMenuModelTests
{
    private static IReadOnlyList<PanelRow> TwoTrackRows()
    {
        var catalog = TrackCatalog.From(
        [
            TrackTestData.Aud(1, "eng"), TrackTestData.Aud(2, "rus"),
            TrackTestData.Sub(3, "eng"), TrackTestData.Sub(4, "rus"),
        ], dolbyDecoderPresent: false);
        var selection = new TrackSelection(catalog, "en", catalog.Audio[0]);
        return Rows(catalog, selection, canSwitchAudio: true);
    }

    private static IReadOnlyList<MenuItem> Menu(bool hasItem = true, bool playing = true, IReadOnlyList<PanelRow>? rows = null,
        bool statsShown = false, bool fullscreen = false) =>
        ContextMenuModel.Build(hasItem, playing, rows ?? TwoTrackRows(), statsShown, fullscreen);

    [Fact]
    public void Order_and_labels_with_separators()
    {
        var menu = Menu();

        Assert.Equal(["Pause", "", "Audio", "Subtitles", "", "Open file…", "Full screen", "", "Copy debug info", "Stats for nerds"],
            menu.Select(m => m.Label));
        Assert.Equal(["Space", null, null, null, null, "Ctrl+O", "F", null, null, "I"], menu.Select(m => m.Accelerator));
        Assert.Equal([MenuAction.PlayPause, null, MenuAction.Audio, MenuAction.Subtitle, null, MenuAction.OpenFile,
            MenuAction.Fullscreen, null, MenuAction.CopyDebugInfo, MenuAction.ToggleStats], menu.Select(m => m.Action));
        Assert.Equal([false, true, false, false, true, false, false, true, false, false], menu.Select(m => m.IsSeparator));
        Assert.All(menu.Where(m => m.IsSeparator), m => Assert.Equal(new MenuItem("", null, null, false, IsSeparator: true), m));
    }

    [Fact]
    public void With_no_item_only_open_full_screen_and_stats_are_enabled()
    {
        var menu = Menu(hasItem: false, rows: []);

        var enabled = menu.Where(m => !m.IsSeparator && m.Enabled).Select(m => m.Action);
        Assert.Equal([MenuAction.OpenFile, MenuAction.Fullscreen, MenuAction.ToggleStats], enabled);
    }

    [Fact]
    public void Play_reads_Pause_while_playing()
    {
        Assert.Equal("Pause", Menu(playing: true)[0].Label);
        Assert.Equal("Play", Menu(playing: false)[0].Label);
    }

    [Fact]
    public void Full_screen_reads_Exit_full_screen_while_fullscreen()
    {
        Assert.Equal("Exit full screen", Menu(fullscreen: true)[6].Label);
        Assert.Equal("Full screen", Menu(fullscreen: false)[6].Label);
    }

    [Fact]
    public void Audio_and_subtitle_children_mirror_the_panel_rows()
    {
        var rows = TwoTrackRows();
        var menu = Menu(rows: rows);

        var audio = menu.Single(m => m.Action == MenuAction.Audio);
        var subs = menu.Single(m => m.Action == MenuAction.Subtitle);
        Assert.True(audio.Enabled);
        Assert.True(subs.Enabled);

        var audioRows = rows.Where(r => r.Section == AudioSection).ToArray();
        Assert.Equal(audioRows.Select(r => r.Label), audio.Children!.Select(c => c.Label));
        Assert.Equal(audioRows.Select(r => r.Ticked), audio.Children!.Select(c => c.Checked));
        Assert.Equal(audioRows.Select(r => r.Enabled), audio.Children!.Select(c => c.Enabled));
        Assert.Equal(audioRows.Select(r => r.Choice), audio.Children!.Select(c => c.Choice));
        Assert.Equal([true, false], audio.Children!.Select(c => c.Checked));

        var subRows = rows.Where(r => r.Section == SubtitlesSection).ToArray();
        Assert.Equal(OffLabel, subs.Children![0].Label);
        Assert.Equal(subRows.Select(r => r.Label), subs.Children!.Select(c => c.Label));
        Assert.Equal(subRows.Select(r => r.Ticked), subs.Children!.Select(c => c.Checked));
        Assert.Equal(subRows.Select(r => r.Choice), subs.Children!.Select(c => c.Choice));
        Assert.Null(audio.Accelerator);
        Assert.Null(subs.Accelerator);
    }

    [Fact]
    public void A_parent_with_no_enabled_child_is_disabled()
    {
        var rows = TwoTrackRows().Select(r => r.Section == AudioSection ? r with { Enabled = false } : r).ToArray();

        var menu = Menu(rows: rows);

        Assert.False(menu.Single(m => m.Action == MenuAction.Audio).Enabled);
        Assert.True(menu.Single(m => m.Action == MenuAction.Subtitle).Enabled);
    }

    [Fact]
    public void Stats_is_checked_while_shown()
    {
        Assert.True(Menu(statsShown: true).Single(m => m.Action == MenuAction.ToggleStats).Checked);
        Assert.False(Menu(statsShown: false).Single(m => m.Action == MenuAction.ToggleStats).Checked);
    }

    [Theory]
    [InlineData(Card.None, false, true)]
    [InlineData(Card.Paused, false, true)]
    [InlineData(Card.Finished, false, false)]
    [InlineData(Card.Error, false, false)]
    [InlineData(Card.None, true, false)]
    [InlineData(Card.Paused, true, false)]
    [InlineData(Card.Finished, true, false)]
    [InlineData(Card.Error, true, false)]
    public void OpensOn_truth_table(Card card, bool panelOpen, bool expected) =>
        Assert.Equal(expected, ContextMenuModel.OpensOn(card, panelOpen));
}
