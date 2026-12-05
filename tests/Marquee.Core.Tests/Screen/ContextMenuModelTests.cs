using Marquee.Core.Chapters;
using Marquee.Core.Screen;
using Marquee.Core.Sync;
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

    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    private static IReadOnlyList<MenuItem> SyncMenu(MenuSync sync, bool hasItem = true) =>
        ContextMenuModel.Build(hasItem, true, TwoTrackRows(), false, false, sync);

    private static IReadOnlyList<MenuItem> SyncItems(IReadOnlyList<MenuItem> menu, MenuAction parent) =>
        menu.Single(m => m.Action == parent && m.Children is not null).Children!.Where(c => c.Action is MenuAction.AudioSync or MenuAction.SubtitleSync).ToArray();

    [Fact]
    public void Audio_and_subtitles_get_sync_items_after_a_separator()
    {
        var menu = SyncMenu(new MenuSync(true, Ms(-150), true, Ms(1300)));

        var audio = menu.Single(m => m.Action == MenuAction.Audio).Children!;
        var subs = menu.Single(m => m.Action == MenuAction.Subtitle).Children!;
        // The two track rows (one per language, plus Off for subtitles), then a separator, then the three sync items.
        Assert.Equal(2, audio.Count(c => c.Action == MenuAction.Audio));
        Assert.Equal(MenuAction.Subtitle, subs[0].Action);

        void Check(IReadOnlyList<MenuItem> children, MenuAction action, string[] accelerators, string reset)
        {
            int separator = children.ToList().FindIndex(c => c.IsSeparator);
            Assert.True(separator > 0);
            var sync = children.Skip(separator + 1).ToArray();
            Assert.Equal(["Sync earlier", "Sync later", reset], sync.Select(c => c.Label));
            Assert.Equal(accelerators, sync.Select(c => c.Accelerator));
            Assert.All(sync, c => Assert.Equal(action, c.Action));
            Assert.Equal([SyncMove.Earlier, SyncMove.Later, SyncMove.Reset], sync.Select(c => (SyncMove)c.Choice!));
            Assert.All(sync, c => Assert.True(c.Enabled));
            Assert.All(children.Take(separator), c => Assert.NotEqual(action, c.Action));
        }
        Check(audio, MenuAction.AudioSync, ["J", "K", "Shift+J"], "Reset sync (\u2212150 ms)");
        Check(subs, MenuAction.SubtitleSync, ["G", "H", "Shift+G"], "Reset sync (+1.3 s)");
    }

    [Fact]
    public void Without_a_sync_argument_the_children_are_the_panel_rows_only()
    {
        var menu = Menu();
        Assert.DoesNotContain(menu.Single(m => m.Action == MenuAction.Audio).Children!, c => c.IsSeparator);
        Assert.DoesNotContain(menu.Single(m => m.Action == MenuAction.Subtitle).Children!, c => c.IsSeparator);
    }

    [Fact]
    public void Reset_names_the_value_and_is_disabled_at_zero()
    {
        var menu = SyncMenu(new MenuSync(true, Ms(0), true, Ms(0)));
        var audio = SyncItems(menu, MenuAction.Audio);
        var subs = SyncItems(menu, MenuAction.Subtitle);
        Assert.Equal("Reset sync", audio[2].Label);
        Assert.False(audio[2].Enabled);
        Assert.Equal("Reset sync", subs[2].Label);
        Assert.False(subs[2].Enabled);
        // The steps stay enabled at zero.
        Assert.True(audio[0].Enabled && audio[1].Enabled && subs[0].Enabled && subs[1].Enabled);

        var moved = SyncMenu(new MenuSync(true, Ms(2000), true, Ms(-500)));
        Assert.Equal("Reset sync (+2000 ms)", SyncItems(moved, MenuAction.Audio)[2].Label);
        Assert.Equal("Reset sync (\u22120.5 s)", SyncItems(moved, MenuAction.Subtitle)[2].Label);
        Assert.True(SyncItems(moved, MenuAction.Audio)[2].Enabled);
    }

    [Fact]
    public void Audio_sync_is_disabled_for_an_audio_only_item_and_subtitle_sync_with_subtitles_off()
    {
        var menu = SyncMenu(new MenuSync(AudioEnabled: false, Ms(-150), SubtitleEnabled: true, Ms(300)));
        Assert.All(SyncItems(menu, MenuAction.Audio), c => Assert.False(c.Enabled));
        Assert.All(SyncItems(menu, MenuAction.Subtitle), c => Assert.True(c.Enabled));

        var off = SyncMenu(new MenuSync(true, Ms(-150), SubtitleEnabled: false, Ms(0)));
        Assert.All(SyncItems(off, MenuAction.Audio), c => Assert.True(c.Enabled));
        Assert.All(SyncItems(off, MenuAction.Subtitle), c => Assert.False(c.Enabled));
    }

    [Fact]
    public void No_item_disables_all_sync_items()
    {
        var menu = ContextMenuModel.Build(false, false, [], false, false, new MenuSync(true, Ms(-150), true, Ms(300)));
        Assert.All(SyncItems(menu, MenuAction.Audio), c => Assert.False(c.Enabled));
        Assert.All(SyncItems(menu, MenuAction.Subtitle), c => Assert.False(c.Enabled));
        Assert.False(menu.Single(m => m.Action == MenuAction.Audio).Enabled);
        Assert.False(menu.Single(m => m.Action == MenuAction.Subtitle).Enabled);
    }

    [Fact]
    public void A_parent_with_only_sync_items_enabled_is_enabled()
    {
        // No track rows at all (an item with one audio track and no subtitles still lists its rows; this is the empty case).
        var menu = ContextMenuModel.Build(true, true, [], false, false, new MenuSync(true, Ms(0), false, Ms(0)));
        Assert.True(menu.Single(m => m.Action == MenuAction.Audio).Enabled);
        Assert.False(menu.Single(m => m.Action == MenuAction.Subtitle).Enabled);
        Assert.False(menu.Single(m => m.Action == MenuAction.Audio).Children![0].IsSeparator); // no separator before nothing
    }

    private static MenuChapters FourChapters(int? current) => new(
    [
        new Chapter(1, TimeSpan.Zero, TimeSpan.FromSeconds(4), "Opening"),
        new Chapter(2, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8), "Chapter 2"),
        new Chapter(3, TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(12), "The Harbour"),
        new Chapter(4, TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(16), "Night Crossing"),
    ], current);

    [Fact]
    public void Chapters_submenu_lists_previous_next_and_each_chapter_with_the_current_ticked()
    {
        var menu = ContextMenuModel.Build(true, true, TwoTrackRows(), false, false, chapters: FourChapters(2));

        Assert.Equal(["Pause", "", "Audio", "Subtitles", "Chapters", "", "Open file…", "Full screen", "", "Copy debug info", "Stats for nerds"],
            menu.Select(m => m.Label));
        var parent = menu.Single(m => m.Label == "Chapters");
        Assert.True(parent.Enabled);
        var kids = parent.Children!;
        Assert.Equal(["Previous chapter", "Next chapter", "", "Opening", "Chapter 2", "The Harbour", "Night Crossing"], kids.Select(k => k.Label));
        Assert.Equal(["PgUp", "PgDn", null, "0:00:00", "0:00:04", "0:00:08", "0:00:12"], kids.Select(k => k.Accelerator));
        Assert.Equal([ChapterMove.Previous, ChapterMove.Next, null, 0, 1, 2, 3], kids.Select(k => k.Choice));
        Assert.All(kids.Where(k => !k.IsSeparator), k => Assert.Equal(MenuAction.Chapter, k.Action));
        Assert.Equal([false, false, false, false, false, true, false], kids.Select(k => k.Checked));
        Assert.All(kids.Where(k => !k.IsSeparator), k => Assert.True(k.Enabled));
    }

    [Fact]
    public void No_chapter_is_ticked_before_the_first()
    {
        var kids = ContextMenuModel.Build(true, true, TwoTrackRows(), false, false, chapters: FourChapters(null))
            .Single(m => m.Label == "Chapters").Children!;
        Assert.DoesNotContain(kids, k => k.Checked);
    }

    [Fact]
    public void No_chapters_means_no_submenu()
    {
        var plain = Menu().Select(m => m.Label).ToList();
        Assert.DoesNotContain("Chapters", plain);
        Assert.Equal(plain, ContextMenuModel.Build(true, true, TwoTrackRows(), false, false, chapters: null).Select(m => m.Label));
        Assert.Equal(plain, ContextMenuModel.Build(true, true, TwoTrackRows(), false, false, chapters: new MenuChapters([], null)).Select(m => m.Label));
    }

    [Fact]
    public void The_chapters_submenu_is_disabled_with_no_item()
    {
        var parent = ContextMenuModel.Build(false, false, [], false, false, chapters: FourChapters(0)).Single(m => m.Label == "Chapters");
        Assert.False(parent.Enabled);
        Assert.All(parent.Children!, k => Assert.False(k.Enabled));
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
    [InlineData(true)]
    [InlineData(false)]
    public void OLED_care_follows_full_screen_with_its_checked_state(bool value)
    {
        var menu = ContextMenuModel.Build(true, true, TwoTrackRows(), false, false, oledCare: value);

        Assert.Equal(["Pause", "", "Audio", "Subtitles", "", "Open file…", "Full screen", "OLED care", "", "Copy debug info", "Stats for nerds"],
            menu.Select(m => m.Label));
        var item = menu.Single(m => m.Action == MenuAction.ToggleOledCare);
        Assert.Null(item.Accelerator);
        Assert.True(item.Enabled);
        Assert.Equal(value, item.Checked);
    }

    [Fact]
    public void OLED_care_is_enabled_with_no_item()
    {
        var menu = ContextMenuModel.Build(false, false, [], false, false, oledCare: true);

        var enabled = menu.Where(m => !m.IsSeparator && m.Enabled).Select(m => m.Action);
        Assert.Equal([MenuAction.OpenFile, MenuAction.Fullscreen, MenuAction.ToggleOledCare, MenuAction.ToggleStats], enabled);
    }

    [Fact]
    public void Without_the_argument_there_is_no_OLED_care_item() =>
        Assert.DoesNotContain(Menu(), m => m.Action == MenuAction.ToggleOledCare);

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

    // ---- M10: the update item ----

    [Fact]
    public void The_update_item_is_last_after_a_separator_with_the_version()
    {
        var m = ContextMenuModel.Build(true, true, [], false, false, updateVersion: "0.10.1");
        Assert.True(m[^2].IsSeparator);
        Assert.Equal("Update to Marquee 0.10.1\u2026", m[^1].Label);
        Assert.Equal(MenuAction.Update, m[^1].Action);
        Assert.True(m[^1].Enabled);
    }

    [Fact]
    public void The_update_item_stays_last_with_sync_and_chapters()
    {
        var m = ContextMenuModel.Build(true, true, TwoTrackRows(), false, false, new MenuSync(true, TimeSpan.Zero, true, TimeSpan.Zero),
            chapters: FourChapters(0), updateVersion: "0.10.1");
        Assert.Equal(MenuAction.Update, m[^1].Action);
        Assert.Equal(MenuAction.ToggleStats, m[^3].Action);
    }

    [Fact]
    public void OLED_care_follows_full_screen_and_the_update_item_stays_last_with_both()
    {
        var menu = ContextMenuModel.Build(true, true, TwoTrackRows(), false, false, oledCare: true, updateVersion: "0.10.1");
        Assert.Equal(["Pause", "", "Audio", "Subtitles", "", "Open file…", "Full screen", "OLED care", "", "Copy debug info",
            "Stats for nerds", "", "Update to Marquee 0.10.1…"], menu.Select(m => m.Label));
    }

    [Fact]
    public void No_update_item_without_a_version()
    {
        Assert.DoesNotContain(Menu(), i => i.Action == MenuAction.Update);
        Assert.DoesNotContain(ContextMenuModel.Build(true, true, [], false, false, updateVersion: null), i => i.Action == MenuAction.Update);
        Assert.Equal(Menu().Select(m => m.Label), ContextMenuModel.Build(true, true, TwoTrackRows(), false, false, updateVersion: "").Select(m => m.Label));
    }
}
