using Marquee.Core.Tracks;

namespace Marquee.Core.Screen;

/// <summary>What a menu entry does when picked.</summary>
public enum MenuAction { PlayPause, Audio, Subtitle, OpenFile, Fullscreen, CopyDebugInfo, ToggleStats }

/// <summary>
/// One entry of the right-click menu. A parent (Audio, Subtitles) carries <see cref="Children"/>; a child's
/// <see cref="Choice"/> is the panel row's choice (an audio or subtitle track, null for Off).
/// </summary>
public sealed record MenuItem(string Label, string? Accelerator, MenuAction? Action, bool Enabled, bool Checked = false,
    bool IsSeparator = false, IReadOnlyList<MenuItem>? Children = null, object? Choice = null);

/// <summary>The right-click menu as data. Pure: the app draws the flyout and does the picks.</summary>
public static class ContextMenuModel
{
    private static MenuItem Separator() => new("", null, null, false, IsSeparator: true);

    /// <summary>
    /// Play/Pause, Audio, Subtitles, Open file, Full screen, Copy debug info and Stats for nerds, in groups. With no item
    /// loaded Play/Pause, Audio, Subtitles and Copy debug info are disabled (Open file, Full screen and Stats for nerds stay
    /// enabled). Audio and Subtitles list the panel's rows and are disabled when none of their children is enabled.
    /// </summary>
    public static IReadOnlyList<MenuItem> Build(bool hasItem, bool playing, IReadOnlyList<PanelRow> panelRows, bool statsShown, bool fullscreen) =>
    [
        new(playing ? "Pause" : "Play", "Space", MenuAction.PlayPause, hasItem),
        Separator(),
        Parent("Audio", MenuAction.Audio, PanelModel.AudioSection, hasItem, panelRows),
        Parent("Subtitles", MenuAction.Subtitle, PanelModel.SubtitlesSection, hasItem, panelRows),
        Separator(),
        new("Open file…", "Ctrl+O", MenuAction.OpenFile, true),
        new(fullscreen ? "Exit full screen" : "Full screen", "F", MenuAction.Fullscreen, true),
        Separator(),
        new("Copy debug info", null, MenuAction.CopyDebugInfo, hasItem),
        new("Stats for nerds", "I", MenuAction.ToggleStats, true, Checked: statsShown),
    ];

    private static MenuItem Parent(string label, MenuAction action, string section, bool hasItem, IReadOnlyList<PanelRow> rows)
    {
        var children = rows.Where(r => r.Section == section)
            .Select(r => new MenuItem(r.Label, null, action, hasItem && r.Enabled, r.Ticked, Choice: r.Choice))
            .ToArray();
        return new MenuItem(label, null, action, children.Any(c => c.Enabled), Children: children);
    }

    /// <summary>The menu opens over the picture and the paused card, never over the Error or Finished cards or the open track panel.</summary>
    public static bool OpensOn(Card card, bool panelOpen) => !panelOpen && card is not (Card.Error or Card.Finished);
}
