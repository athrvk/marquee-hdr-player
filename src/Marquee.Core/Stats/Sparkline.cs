namespace Marquee.Core.Stats;

/// <summary>
/// The stats panel's sparkline geometry (design M7 "Graphs"): a ring's samples as points in a box of
/// <c>width</c> × <c>height</c>, inset by half a 1 px stroke. The newest sample sits at the right edge, one slot per second
/// back to the ring's length, so a ring that is still filling draws only its right part. Pure logic.
/// <list type="bullet">
/// <item>The series is scaled so its maximum touches the top, from zero at the bottom.</item>
/// <item>A flat series (above zero, every sample within <see cref="FlatTolerance"/> of the maximum: a steady buffer that
/// reads 7.40, 7.41, 7.39 s) is drawn at mid-height, so it reads as a level, not as a line on the box's top edge.</item>
/// <item>All zero (no speed, an empty buffer): on the bottom, which is zero.</item>
/// </list>
/// A sample that is not finite, or below zero, counts as zero.
/// </summary>
public static class Sparkline
{
    public const double Inset = 0.5;

    /// <summary>A series whose spread (max − min) is at most this share of its maximum counts as flat.</summary>
    public const double FlatTolerance = 0.03;

    /// <param name="values">The ring's samples, oldest first.</param>
    /// <param name="slots">The ring's length: the box's width holds this many samples.</param>
    public static IReadOnlyList<(double X, double Y)> Points(IReadOnlyList<double> values, double width, double height, int slots)
    {
        if (values.Count == 0) return [];
        double min = double.PositiveInfinity, max = 0;
        foreach (var raw in values)
        {
            var v = Clean(raw);
            if (v > max) max = v;
            if (v < min) min = v;
        }
        double step = (width - 2 * Inset) / Math.Max(1, slots - 1);
        double right = width - Inset, bottom = height - Inset, span = height - 2 * Inset;
        bool flat = max > 0 && max - min <= FlatTolerance * max;
        var points = new (double X, double Y)[values.Count];
        for (int i = 0; i < values.Count; i++)
        {
            double x = right - (values.Count - 1 - i) * step;
            double y = max <= 0 ? bottom
                : flat ? height / 2
                : bottom - Clean(values[i]) / max * span;
            points[i] = (x, y);
        }
        return points;
    }

    static double Clean(double v) => double.IsFinite(v) && v > 0 ? v : 0;
}
