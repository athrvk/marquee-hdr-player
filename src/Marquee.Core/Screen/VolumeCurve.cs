namespace Marquee.Core.Screen;

/// <summary>
/// The volume keys' perceptual curve (design "Other keys and mouse"): ↑ / ↓ step the shown percentage (0–100) and the
/// player's volume is that fraction cubed, as mpv does. <c>MediaPlayer.Volume</c> is linear in amplitude, so a linear 0.4
/// sounds like about 70%.
/// </summary>
public static class VolumeCurve
{
    /// <summary>The player volume (0..1) for a shown percentage, clamped to 0–100.</summary>
    public static double ToPlayer(int percent)
    {
        double f = Math.Clamp(percent, 0, 100) / 100.0;
        return f * f * f;
    }

    /// <summary>The shown percentage (0–100, nearest) for a player volume, clamped to 0..1 (NaN counts as 0).</summary>
    public static int FromPlayer(double volume)
    {
        if (double.IsNaN(volume)) return 0;
        return (int)Math.Round(Math.Cbrt(Math.Clamp(volume, 0, 1)) * 100, MidpointRounding.AwayFromZero);
    }
}
