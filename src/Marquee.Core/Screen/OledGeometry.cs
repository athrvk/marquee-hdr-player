namespace Marquee.Core.Screen;

/// <summary>
/// OLED care's geometry (design docs/design/oled-care.md, R6): the overlay shift is whole DIPs in the model, drawn as whole
/// physical pixels at the window's scale, or text blurs.
/// </summary>
public static class OledGeometry
{
    /// <summary>The positions on the orbit's ring: the 7 x 7 DIP square's edge, 24 of them.</summary>
    public const int RingLength = 24;

    /// <summary>The steps from home (0,0) onto the ring's top centre: (0,0), (0,-1), (0,-2), then the ring from (0,-3).</summary>
    public const int LeadIn = 3;

    // Clockwise from the top centre.
    private static readonly (int X, int Y)[] Ring =
    [
        (0, -3), (1, -3), (2, -3), (3, -3),
        (3, -2), (3, -1), (3, 0), (3, 1), (3, 2), (3, 3),
        (2, 3), (1, 3), (0, 3), (-1, 3), (-2, 3), (-3, 3),
        (-3, 2), (-3, 1), (-3, 0), (-3, -1), (-3, -2), (-3, -3),
        (-2, -3), (-1, -3),
    ];

    /// <summary>
    /// The overlay's shift in DIPs after <paramref name="step"/> orbit steps (design R6): a lead-in from home, then the ring
    /// forever. Every step moves one DIP in one axis, so turning care on never jumps.
    /// </summary>
    public static (int X, int Y) PositionAt(long step)
    {
        if (step < LeadIn) return (0, -(int)Math.Max(step, 0));
        return Ring[(step - LeadIn) % RingLength];
    }

    /// <summary>
    /// The DIP offset nearest <paramref name="dip"/> that is a whole number of physical pixels at <paramref name="scale"/>
    /// (the window's rasterization scale): within half a pixel of it. A scale of 0 or less, or NaN, counts as 1.
    /// </summary>
    public static double SnapToPixels(int dip, double scale)
    {
        if (!(scale > 0)) scale = 1;
        return Math.Round(dip * scale) / scale;
    }
}
