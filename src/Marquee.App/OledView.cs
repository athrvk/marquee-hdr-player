using Marquee.Core.Screen;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace Marquee.App;

/// <summary>
/// OLED care's applier (design docs/design/oled-care.md, "App: OledView"): it draws, it decides nothing.
/// <list type="bullet">
/// <item>The black cover: a full-window black <see cref="Border"/>, the root's last child at z 1000, above the picture, the
/// dims and the overlay layer. Collapsed and not hit-testable while awake; <see cref="FadeToBlack"/> fades it in over 2 s and
/// makes it take the pointer, so a click on a dark screen lands on it and goes no further; <see cref="Wake"/> lifts it at
/// once, with no fade.</item>
/// <item>The stats panel's fade (<see cref="SetStatsFaded"/>).</item>
/// <item>The overlay shift: the overlay layer's translate, in whole DIPs, drawn as whole physical pixels at the window's
/// scale (<see cref="OledGeometry.SnapToPixels"/>) and re-placed when the scale changes. Never the video or the dims.</item>
/// </list>
/// The fills attached to a window edge (the bar's gradient, the track panel's sheet) reach <see cref="EdgeBleed"/> past it,
/// more than the shift's ±3 DIP, so a shift never opens a gap. UI thread only.
/// </summary>
sealed class OledView
{
    /// <summary>How far the fills attached to a window edge reach past it (the shift's ring is ±3 DIP).</summary>
    public const double EdgeBleed = 4;
    /// <summary>Above everything on the root: the video, the dims and the overlay layer (whose own z-indexes are inside it).</summary>
    const int CoverZIndex = 1000;
    static readonly Duration FadeLength = new(TimeSpan.FromSeconds(2));

    readonly Grid _root;
    readonly TranslateTransform _shift;
    readonly StatsPanel _stats;
    readonly Border _cover;
    readonly Storyboard _fade;
    readonly DoubleAnimation _fadeAnimation;
    // A press on the cover is held (captured): a wake keeps the cover up, transparent, until it ends, so the release and the
    // Tapped stay on it and never reach the picture under it.
    bool _pressHeld;
    XamlRoot? _scaleSource;

    /// <param name="root">The window's root: the cover goes on it as its last child.</param>
    /// <param name="layer">The overlay layer, whose translate is <paramref name="shift"/>.</param>
    /// <param name="shift">The overlay layer's translate.</param>
    /// <param name="stats">The stats panel (in the layer), for its fade.</param>
    public OledView(Grid root, Grid layer, TranslateTransform shift, StatsPanel stats)
    {
        // The shift is the layer's own transform; the layer itself is never touched.
        System.Diagnostics.Debug.Assert(ReferenceEquals(layer.RenderTransform, shift), "the shift is the overlay layer's transform");
        _root = root;
        _shift = shift;
        _stats = stats;
        _cover = new Border
        {
            Background = new SolidColorBrush(Colors.Black),
            Opacity = 0,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        Canvas.SetZIndex(_cover, CoverZIndex);
        // A press on the cover is captured and handled, so its release and its Tapped stay on the cover too.
        _cover.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            _pressHeld = _cover.CapturePointer(e.Pointer);
        };
        _cover.PointerReleased += (_, e) =>
        {
            e.Handled = true;
            EndPress();
        };
        _cover.PointerCaptureLost += (_, _) => EndPress();
        _cover.PointerCanceled += (_, _) => EndPress();
        _cover.Tapped += (_, e) => e.Handled = true;
        _cover.DoubleTapped += (_, e) => e.Handled = true;
        _cover.RightTapped += (_, e) => e.Handled = true;
        root.Children.Add(_cover);

        _fadeAnimation = new DoubleAnimation { Duration = FadeLength, EnableDependentAnimation = false };
        Storyboard.SetTarget(_fadeAnimation, _cover);
        Storyboard.SetTargetProperty(_fadeAnimation, "Opacity");
        _fade = new Storyboard();
        _fade.Children.Add(_fadeAnimation);

        // The scale is the window's: unknown before the root has loaded (XamlRoot is null then), so a shift set before it is
        // placed at scale 1 and re-placed on Loaded, and again on every XamlRoot change (a move to a monitor of another scale).
        if (root.IsLoaded) WatchScale();
        root.Loaded += (_, _) => WatchScale();
    }

    /// <summary>The cover is fading in or held: from <see cref="FadeToBlack"/> until <see cref="Wake"/>.</summary>
    public bool IsBlack { get; private set; }

    /// <summary>The shift asked for, in whole DIPs (drawn snapped to whole pixels).</summary>
    public (int X, int Y) Shift { get; private set; }

    /// <summary>
    /// The cover fades in over 2 s to <paramref name="opacity"/> (1: black) and holds there, taking the pointer from now on.
    /// </summary>
    public void FadeToBlack(double opacity = 1.0)
    {
        IsBlack = true;
        _cover.Visibility = Visibility.Visible;
        _cover.IsHitTestVisible = true;
        var from = _cover.Opacity; // 0 from awake; a fade asked again midway starts where it is
        _fade.Stop();
        _cover.Opacity = from;
        _fadeAnimation.From = from;
        _fadeAnimation.To = opacity;
        _fade.Begin();
    }

    /// <summary>
    /// The cover goes at once, with no fade: transparent now, and collapsed and not hit-testable now, unless a press on it
    /// is held, then at its release (or a lost capture, or a cancel).
    /// </summary>
    public void Wake()
    {
        IsBlack = false;
        // A finished storyboard holds its end value over the local one: stop it before the opacity is set.
        _fade.Stop();
        _cover.Opacity = 0;
        if (!_pressHeld) Collapse();
    }

    /// <summary>
    /// Applies the model's state: <see cref="OledDim.Black"/> fades the cover in (once: a fade under way or held is left
    /// alone, and the stats panel is left as it is under it); <see cref="OledDim.Stats"/> fades the stats panel;
    /// <see cref="OledDim.None"/> lifts the cover at once and brings the panel back. Then the shift. Repeats are no-ops.
    /// </summary>
    public void Apply(OledState state)
    {
        switch (state.Dim)
        {
            case OledDim.Black:
                if (!IsBlack) FadeToBlack();
                break;
            case OledDim.Stats:
                if (IsBlack) Wake(); // not reachable from the model today (black wakes to None first), kept safe
                SetStatsFaded(true);
                break;
            default:
                if (IsBlack) Wake();
                SetStatsFaded(false);
                break;
        }
        SetShift(state.X, state.Y);
    }

    /// <summary>The stats panel fades (true) or is back at once (false); it never opens or closes.</summary>
    public void SetStatsFaded(bool faded) => _stats.SetFaded(faded);

    /// <summary>The overlay layer's shift, in whole DIPs; drawn snapped to whole physical pixels at the window's scale.</summary>
    public void SetShift(int x, int y)
    {
        Shift = (x, y);
        ApplyShift();
    }

    void ApplyShift()
    {
        double scale = _root.XamlRoot?.RasterizationScale ?? 1;
        _shift.X = OledGeometry.SnapToPixels(Shift.X, scale);
        _shift.Y = OledGeometry.SnapToPixels(Shift.Y, scale);
    }

    /// <summary>The root has loaded: follow its XamlRoot's changes (once per XamlRoot), and place the shift at its scale.</summary>
    void WatchScale()
    {
        if (_root.XamlRoot is { } xamlRoot && !ReferenceEquals(xamlRoot, _scaleSource))
        {
            _scaleSource = xamlRoot;
            xamlRoot.Changed += (sender, _) =>
            {
                if (ReferenceEquals(sender, _scaleSource)) ApplyShift();
            };
        }
        ApplyShift();
    }

    void EndPress()
    {
        if (!_pressHeld) return;
        _pressHeld = false;
        if (!IsBlack) Collapse(); // a fade asked for during the press keeps the cover
    }

    void Collapse()
    {
        _cover.IsHitTestVisible = false;
        _cover.Visibility = Visibility.Collapsed;
    }
}
