using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Marquee.App;

/// <summary>
/// The one interaction look for every clickable control on the screen: the bar's buttons and its time toggle, the card's
/// buttons and its language chip, and the panel's rows. The card's buttons set the shape (the owner's reference): a 4 px
/// rounded rectangle, the M1 chip's corner, filled with a soft white tint under the pointer; the bar brought the rest. At rest
/// the tint is clear and the content sits at 88%; under the pointer the tint eases to 14% white and the content comes up to
/// full white; a press deepens the tint to 22% white (the brightest it ever gets: white no brighter than SDR reference white,
/// never a coloured fill, so it stays DV-safe). A disabled control is dimmed to 45% as a whole and takes no click. Every change
/// eases over the same 140 ms implicit transition.
/// <para>
/// The controls are Borders, not Buttons, so they never take keyboard focus (the window's accelerators keep Space and
/// Enter). The handlers here only draw: they never mark an event handled, so <c>Tapped</c> still comes, and each control
/// wires its own click. The content is the Border's <see cref="Border.Child"/>. UI thread only.
/// </para>
/// </summary>
static class HoverStyle
{
    public enum Look { Rest, Hover, Press }

    /// <summary>The corner of every control's backing (and of the card's static chips, which share the shape).</summary>
    public static readonly CornerRadius Corner = new(4);

    /// <summary>The content's opacity at rest; full white only under the pointer.</summary>
    public const double RestOpacity = 0.88;

    /// <summary>A disabled control's opacity, as a whole (its content stays at full white inside it).</summary>
    public const double DisabledOpacity = 0.45;

    /// <summary>Hover, press and their release: one duration for every control.</summary>
    public static readonly TimeSpan Ease = TimeSpan.FromMilliseconds(140);

    // Transparent white at rest, so the eased change to the tint has no grey cast (and the box stays hit-testable).
    static Brush Tint(Look look) => new SolidColorBrush(look switch
    {
        Look.Hover => Color.FromArgb(0x24, 255, 255, 255), // 14% white
        Look.Press => Color.FromArgb(0x38, 255, 255, 255), // 22% white: the peak
        _ => Color.FromArgb(0x00, 255, 255, 255),
    });

    /// <summary>Gives <paramref name="box"/> the shape, the eased transitions and the rest look, with no pointer wiring.</summary>
    public static void Prepare(Border box)
    {
        box.CornerRadius = Corner;
        box.BackgroundTransition = new BrushTransition { Duration = Ease };
        if (box.Child is UIElement content) content.OpacityTransition = new ScalarTransition { Duration = Ease };
        Draw(box, Look.Rest);
    }

    /// <summary>
    /// Prepares <paramref name="box"/> and draws it from the pointer: hover on enter, press while pressed, rest on exit. While
    /// <paramref name="live"/> says no (an inert control, such as the bar's "--:--"), it stays at rest.
    /// </summary>
    public static void Attach(Border box, Func<bool>? live = null)
    {
        Prepare(box);
        bool Live() => live is null || live();
        box.PointerEntered += (_, _) => { if (Live()) Draw(box, Look.Hover); };
        box.PointerPressed += (_, _) => { if (Live()) Draw(box, Look.Press); };
        box.PointerReleased += (_, _) => { if (Live()) Draw(box, Look.Hover); };
        box.PointerExited += (_, _) => Draw(box, Look.Rest);
        box.PointerCanceled += (_, _) => Draw(box, Look.Rest);
    }

    public static void Draw(Border box, Look look)
    {
        box.Background = Tint(look);
        if (box.Child is UIElement content) content.Opacity = look == Look.Rest ? RestOpacity : 1;
    }

    /// <summary>Back to rest (the control hid, or collapsed, under the pointer: no exit comes).</summary>
    public static void Reset(Border box) => Draw(box, Look.Rest);

    /// <summary>Drawn disabled: the whole control at 45% with its content at full white inside, taking no click.</summary>
    public static void Disable(Border box)
    {
        box.CornerRadius = Corner;
        box.Background = Tint(Look.Rest);
        if (box.Child is UIElement content) content.Opacity = 1;
        box.Opacity = DisabledOpacity;
        box.IsHitTestVisible = false;
    }
}
