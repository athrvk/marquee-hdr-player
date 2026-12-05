using Marquee.Core.Screen;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using MenuItem = Marquee.Core.Screen.MenuItem;

namespace Marquee.App;

/// <summary>
/// The right-click menu (design M7 "The menu"): a WinUI <see cref="MenuFlyout"/> drawn from
/// <see cref="ContextMenuModel.Build"/>, rebuilt each time it opens. Dark theme always (never a bright box over Dolby
/// Vision): the presenter's style asks for <see cref="ElementTheme.Dark"/>, whatever the Windows apps theme. The accelerator
/// column is text only (<c>KeyboardAcceleratorTextOverride</c>): the keys themselves are the window's, so nothing fires
/// twice. Audio and Subtitles are submenus of radio items (one group each, Off included). It only draws and reports: a pick
/// raises <see cref="Invoked"/> with the action and, for a track, the panel row's choice (null for Off); the window acts on
/// it. UI thread only.
/// </summary>
sealed class ContextMenu
{
    /// <summary>The menu's backing: the dark theme's flyout colour, opaque.</summary>
    static readonly Color MenuBackground = Color.FromArgb(0xFF, 0x2C, 0x2C, 0x2C);

    readonly MenuFlyout _flyout;

    public ContextMenu()
    {
        _flyout = new MenuFlyout { MenuFlyoutPresenterStyle = DarkPresenterStyle() };
        _flyout.Opened += (_, _) => OpenChanged?.Invoke(true);
        _flyout.Closed += (_, _) => OpenChanged?.Invoke(false);
    }

    /// <summary>An actionable entry was picked: its action, and the track row's choice (null for Off, and for the rest).</summary>
    public event Action<MenuAction, object?>? Invoked;

    /// <summary>The menu opened (true) or closed (false).</summary>
    public event Action<bool>? OpenChanged;

    public bool IsOpen => _flyout.IsOpen;

    public void Hide() => _flyout.Hide();

    /// <summary>Builds the entries from <paramref name="items"/> and shows them at <paramref name="at"/> on <paramref name="target"/>.</summary>
    public void Show(IReadOnlyList<MenuItem> items, FrameworkElement target, Point at)
    {
        _flyout.Items.Clear();
        foreach (var item in items) _flyout.Items.Add(Build(item));
        _flyout.ShowAt(target, new FlyoutShowOptions
        {
            Position = at,
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            ShowMode = FlyoutShowMode.Standard, // takes focus: the arrows, Enter and Esc work in it
        });
    }

    /// <summary>Drops the entries and every listener (the window is closing).</summary>
    public void Shutdown()
    {
        Invoked = null;
        OpenChanged = null;
        _flyout.Hide();
        _flyout.Items.Clear();
    }

    MenuFlyoutItemBase Build(MenuItem item)
    {
        if (item.IsSeparator) return new MenuFlyoutSeparator();
        if (item.Children is { } children)
        {
            var sub = new MenuFlyoutSubItem { Text = item.Label, IsEnabled = item.Enabled };
            string group = $"marquee-{item.Action}";
            foreach (var child in children)
            {
                var radio = new RadioMenuFlyoutItem
                {
                    Text = child.Label,
                    GroupName = group,
                    IsChecked = child.Checked,
                    IsEnabled = child.Enabled,
                };
                Wire(radio, child);
                sub.Items.Add(radio);
            }
            return sub;
        }
        // The two on/off entries, Stats for nerds and OLED care, are toggle items, ticked while on (and unticked, with the
        // same check column, while off).
        MenuFlyoutItem entry = item.Action is MenuAction.ToggleStats or MenuAction.ToggleOledCare || item.Checked
            ? new ToggleMenuFlyoutItem { IsChecked = item.Checked }
            : new MenuFlyoutItem();
        entry.Text = item.Label;
        entry.IsEnabled = item.Enabled;
        if (item.Accelerator is { } accelerator) entry.KeyboardAcceleratorTextOverride = accelerator;
        Wire(entry, item);
        return entry;
    }

    void Wire(MenuFlyoutItem entry, MenuItem item)
    {
        if (item.Action is not { } action) return;
        var choice = item.Choice;
        entry.Click += (_, _) => Invoked?.Invoke(action, choice);
    }

    /// <summary>
    /// The Fluent presenter style with <see cref="ElementTheme.Dark"/>: the menu and its submenus resolve the dark theme's
    /// brushes even when Windows' apps theme is light.
    /// </summary>
    static Style DarkPresenterStyle()
    {
        var style = new Style(typeof(MenuFlyoutPresenter));
        if (Application.Current.Resources.TryGetValue("DefaultMenuFlyoutPresenterStyle", out var fluent) && fluent is Style basedOn)
            style.BasedOn = basedOn;
        style.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, ElementTheme.Dark));
        // Opaque: the Fluent presenter is transparent over a system backdrop whose tint needn't follow the presenter's
        // theme, and an acrylic would let a bright HDR picture glow through. The dark theme's flyout fallback colour.
        style.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(MenuBackground)));
        return style;
    }
}
