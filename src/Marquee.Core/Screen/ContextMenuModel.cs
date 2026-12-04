using Marquee.Core.Chapters;
using Marquee.Core.Sync;
using Marquee.Core.Tracks;

namespace Marquee.Core.Screen;

/// <summary>What a menu entry does when picked.</summary>
public enum MenuAction { PlayPause, Audio, Subtitle, OpenFile, Fullscreen, CopyDebugInfo, ToggleStats, AudioSync, SubtitleSync, Chapter, Update, ToggleOledCare }

/// <summary>
/// One entry of the right-click menu. A parent (Audio, Subtitles) carries <see cref="Children"/>; a child's
/// <see cref="Choice"/> is the panel row's choice (an audio or subtitle track, null for Off).
/// </summary>
public sealed record MenuItem(string Label, string? Accelerator, MenuAction? Action, bool Enabled, bool Checked = false,
    bool IsSeparator = false, IReadOnlyList<MenuItem>? Children = null, object? Choice = null);

/// <summary>
/// What the sync items of the Audio and Subtitles submenus need: whether each pair of items is enabled (audio: an item with video
/// and audio; subtitles: a shown track) and the current offsets, for the Reset items' labels.
/// </summary>
public sealed record MenuSync(bool AudioEnabled, TimeSpan AudioOffset, bool SubtitleEnabled, TimeSpan SubtitleOffset);

/// <summary>
/// The chapters submenu's input (M9): the item's chapters and the current one (the hint's, else by position), null before the first.
/// </summary>
public sealed record MenuChapters(IReadOnlyList<Chapter> Items, int? Current);

/// <summary>The right-click menu as data. Pure: the app draws the flyout and does the picks.</summary>
public static class ContextMenuModel
{
    private static MenuItem Separator() => new("", null, null, false, IsSeparator: true);

    /// <summary>
    /// Play/Pause, Audio, Subtitles, Open file, Full screen, Copy debug info and Stats for nerds, in groups. With no item
    /// loaded Play/Pause, Audio, Subtitles and Copy debug info are disabled (Open file, Full screen and Stats for nerds stay
    /// enabled). Audio and Subtitles list the panel's rows and are disabled when none of their children is enabled. With
    /// <paramref name="sync"/> (M9), each also gets a separator and the three sync items (earlier, later, reset), disabled with no
    /// item or when <see cref="MenuSync"/> says so; Reset is disabled at 0 and names the value otherwise. With
    /// <paramref name="oledCare"/>, "OLED care" follows Full screen, always enabled and ticked when on; null leaves it out.
    /// </summary>
    public static IReadOnlyList<MenuItem> Build(bool hasItem, bool playing, IReadOnlyList<PanelRow> panelRows, bool statsShown, bool fullscreen,
        MenuSync? sync = null, MenuChapters? chapters = null, string? updateVersion = null, bool? oledCare = null) =>
    [
        new(playing ? "Pause" : "Play", "Space", MenuAction.PlayPause, hasItem),
        Separator(),
        Parent("Audio", MenuAction.Audio, PanelModel.AudioSection, hasItem, panelRows,
            sync is null ? null : SyncItems(MenuAction.AudioSync, hasItem && sync.AudioEnabled, sync.AudioOffset, SyncText.AudioDisplay, "J", "K")),
        Parent("Subtitles", MenuAction.Subtitle, PanelModel.SubtitlesSection, hasItem, panelRows,
            sync is null ? null : SyncItems(MenuAction.SubtitleSync, hasItem && sync.SubtitleEnabled, sync.SubtitleOffset, SyncText.SubtitleDisplay, "G", "H")),
        .. ChaptersParent(hasItem, chapters),
        Separator(),
        new("Open file…", "Ctrl+O", MenuAction.OpenFile, true),
        new(fullscreen ? "Exit full screen" : "Full screen", "F", MenuAction.Fullscreen, true),
        .. OledCareItem(oledCare),
        Separator(),
        new("Copy debug info", null, MenuAction.CopyDebugInfo, hasItem),
        new("Stats for nerds", "I", MenuAction.ToggleStats, true, Checked: statsShown),
        .. UpdateItem(updateVersion),
    ];

    /// <summary>
    /// "Update to Marquee X…" after its own separator, the last entries (M10; pre-flight U19: callers pass the optional
    /// arguments by name). Present only with a version: an offer pending and not skipped. "Not now" doesn't remove it.
    /// </summary>
    private static MenuItem[] UpdateItem(string? updateVersion) =>
        string.IsNullOrEmpty(updateVersion) ? [] : [Separator(), new($"Update to Marquee {updateVersion}…", null, MenuAction.Update, true)];

    private static MenuItem Parent(string label, MenuAction action, string section, bool hasItem, IReadOnlyList<PanelRow> rows,
        MenuItem[]? syncItems)
    {
        var children = rows.Where(r => r.Section == section)
            .Select(r => new MenuItem(r.Label, null, action, hasItem && r.Enabled, r.Ticked, Choice: r.Choice))
            .ToList();
        if (syncItems is not null)
        {
            if (children.Count > 0) children.Add(Separator());
            children.AddRange(syncItems);
        }
        return new MenuItem(label, null, action, children.Any(c => c.Enabled), Children: children.ToArray());
    }

    private static MenuItem[] OledCareItem(bool? oledCare) =>
        oledCare is { } on ? [new MenuItem("OLED care", null, MenuAction.ToggleOledCare, true, Checked: on)] : [];

    /// <summary>
    /// "Chapters ▸": Previous chapter (PgUp), Next chapter (PgDn), a separator and one row per chapter, the current ticked and
    /// its start in the accelerator column. Absent (no entry at all) when <paramref name="chapters"/> is null or empty: the
    /// caller passes null for an item that can't seek or has no known duration.
    /// </summary>
    private static MenuItem[] ChaptersParent(bool hasItem, MenuChapters? chapters)
    {
        if (chapters is null || chapters.Items.Count == 0) return [];
        var children = new List<MenuItem>
        {
            new("Previous chapter", "PgUp", MenuAction.Chapter, hasItem, Choice: ChapterMove.Previous),
            new("Next chapter", "PgDn", MenuAction.Chapter, hasItem, Choice: ChapterMove.Next),
            Separator(),
        };
        for (var i = 0; i < chapters.Items.Count; i++)
        {
            var c = chapters.Items[i];
            children.Add(new MenuItem(c.Title, ChapterList.StartText(c.Start), MenuAction.Chapter, hasItem, Checked: chapters.Current == i, Choice: i));
        }
        return [new MenuItem("Chapters", null, MenuAction.Chapter, hasItem, Children: children.ToArray())];
    }

    /// <summary>Sync earlier (the left key), Sync later (the right key) and Reset sync (Shift + the left key), as <see cref="SyncMove"/> choices.</summary>
    private static MenuItem[] SyncItems(MenuAction action, bool enabled, TimeSpan offset, Func<TimeSpan, string> display,
        string earlierKey, string laterKey) =>
    [
        new("Sync earlier", earlierKey, action, enabled, Choice: SyncMove.Earlier),
        new("Sync later", laterKey, action, enabled, Choice: SyncMove.Later),
        new(offset == TimeSpan.Zero ? "Reset sync" : $"Reset sync ({display(offset)})", "Shift+" + earlierKey, action,
            enabled && offset != TimeSpan.Zero, Choice: SyncMove.Reset),
    ];

    /// <summary>The menu opens over the picture and the paused card, never over the Error or Finished cards or the open track panel.</summary>
    public static bool OpensOn(Card card, bool panelOpen) => !panelOpen && card is not (Card.Error or Card.Finished);
}
