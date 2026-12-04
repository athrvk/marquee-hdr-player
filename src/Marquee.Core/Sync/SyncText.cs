using System.Globalization;

namespace Marquee.Core.Sync;

/// <summary>
/// How the sync offsets (M9) write times and offsets in log lines, plain ASCII and culture-invariant, so an agent can parse
/// them back: <c>sync: generation 7: audio offset -150 ms in effect, first audio sample stream 0:12:02.112 served 0:12:01.962 …</c>.
/// </summary>
public static class SyncText
{
    /// <summary>
    /// An offset in whole milliseconds with its sign: "-150", "+150", and "0" (no sign). Rounded to the nearest millisecond,
    /// a tie away from zero.
    /// </summary>
    public static string SignedMs(TimeSpan v)
    {
        long ms = (long)Math.Round(v.TotalMilliseconds, MidpointRounding.AwayFromZero);
        return ms switch
        {
            > 0 => "+" + ms.ToString(CultureInfo.InvariantCulture),
            _ => ms.ToString(CultureInfo.InvariantCulture), // "0", or "-150" with the minus sign as ASCII
        };
    }

    /// <summary>
    /// An audio offset as the screen shows it: whole milliseconds, a sign, the Unicode minus (U+2212): "−150 ms", "+2000 ms",
    /// "0 ms". (The log's <see cref="SignedMs"/> is ASCII.)
    /// </summary>
    public static string AudioDisplay(TimeSpan v)
    {
        long ms = (long)Math.Round(v.TotalMilliseconds, MidpointRounding.AwayFromZero);
        return Signed(ms) + ms.ToString(CultureInfo.InvariantCulture)[(ms < 0 ? 1 : 0)..] + " ms";
    }

    /// <summary>
    /// A subtitle offset as the screen shows it: seconds with one decimal, a sign, the Unicode minus: "−0.5 s", "+1.3 s", "0.0 s".
    /// Subtitle offsets are multiples of 100 ms, so one decimal is exact.
    /// </summary>
    public static string SubtitleDisplay(TimeSpan v)
    {
        long tenths = (long)Math.Round(v.TotalMilliseconds / 100, MidpointRounding.AwayFromZero);
        long abs = Math.Abs(tenths);
        return string.Create(CultureInfo.InvariantCulture, $"{Signed(tenths)}{abs / 10}.{abs % 10} s");
    }

    private static string Signed(long n) => n > 0 ? "+" : n < 0 ? "\u2212" : "";

    /// <summary>
    /// A time as <c>h:mm:ss.fff</c> ("0:12:03.400"), at the millisecond at or below it, so two times a whole number of
    /// milliseconds apart print exactly that far apart. A negative time gets a leading "-" ("-0:00:00.022" for −21.5 ms).
    /// </summary>
    public static string Clock(TimeSpan t)
    {
        long ms = Math.DivRem(t.Ticks, TimeSpan.TicksPerMillisecond, out long rest);
        if (rest < 0) ms--; // floor, not toward zero
        string sign = ms < 0 ? "-" : "";
        ulong abs = (ulong)Math.Abs(ms);
        return string.Create(CultureInfo.InvariantCulture,
            $"{sign}{abs / 3_600_000}:{abs / 60_000 % 60:00}:{abs / 1000 % 60:00}.{abs % 1000:000}");
    }
}
