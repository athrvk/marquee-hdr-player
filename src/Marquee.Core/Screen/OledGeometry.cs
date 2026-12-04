namespace Marquee.Core.Screen;

/// <summary>
/// OLED care's geometry (design docs/design/oled-care.md, R6): the overlay shift is whole DIPs in the model, drawn as whole
/// physical pixels at the window's scale, or text blurs.
/// </summary>
public static class OledGeometry
{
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
