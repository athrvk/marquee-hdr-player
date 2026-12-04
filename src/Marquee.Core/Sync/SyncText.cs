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
