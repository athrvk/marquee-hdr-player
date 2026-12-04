namespace Marquee.Core.Sync;

/// <summary>Which way a sync key or menu item moves an offset.</summary>
public enum SyncMove { Earlier, Later, Reset }

/// <summary>An offset after a step: <see cref="AtLimit"/> is true when <see cref="Value"/> equals a bound (never at 0).</summary>
public readonly record struct OffsetStep(TimeSpan Value, bool AtLimit);

/// <summary>
/// The sync offsets' steps, bounds and rounding (M9). Audio: 50 ms steps within ±2 s. Subtitles: 100 ms steps, a file within
/// ±30 s, an embedded track from −1 s (its cues can't be moved earlier than the read-ahead allows) to +30 s.
/// </summary>
public static class SyncOffsets
{
    public static readonly TimeSpan AudioStep = TimeSpan.FromMilliseconds(50), AudioLimit = TimeSpan.FromSeconds(2);

    public static readonly TimeSpan SubtitleStep = TimeSpan.FromMilliseconds(100), SubtitleLimit = TimeSpan.FromSeconds(30),
        SubtitleBuiltInEarliest = TimeSpan.FromSeconds(-1);

    /// <summary>
    /// Rounds a stored offset's milliseconds into a TimeSpan after clamping them to �1,000,000 ms. A store file may hold
    /// anything, and <see cref="TimeSpan.FromMilliseconds(double)"/> and the rounding below throw near the TimeSpan limits.
    /// </summary>
    public static TimeSpan FromStoredMilliseconds(double ms) => TimeSpan.FromMilliseconds(Math.Clamp(ms, -StoredLimitMs, StoredLimitMs));

    private const double StoredLimitMs = 1_000_000;

    /// <summary>The audio offset after <paramref name="move"/> from <paramref name="current"/>.</summary>
    public static OffsetStep Audio(TimeSpan current, SyncMove move) =>
        Move(current, move, AudioStep, -AudioLimit, AudioLimit);

    /// <summary>
    /// A wanted audio offset (a driver's, a hand-edited file's): rounded to the nearest 50 ms, a tie away from zero, then clamped.
    /// </summary>
    public static OffsetStep SetAudio(TimeSpan wanted) => Clamp(RoundTo(wanted, AudioStep), -AudioLimit, AudioLimit);

    /// <summary>The subtitle offset after <paramref name="move"/>; <paramref name="isFile"/> picks the bounds.</summary>
    public static OffsetStep Subtitle(TimeSpan current, SyncMove move, bool isFile)
    {
        var (min, max) = SubtitleBounds(isFile);
        return Move(current, move, SubtitleStep, min, max);
    }

    /// <summary>A wanted subtitle offset: rounded to the nearest 100 ms, a tie away from zero, then clamped.</summary>
    public static OffsetStep SetSubtitle(TimeSpan wanted, bool isFile)
    {
        var (min, max) = SubtitleBounds(isFile);
        return Clamp(RoundTo(wanted, SubtitleStep), min, max);
    }

    /// <summary>A subtitle file: (−30 s, +30 s). An embedded track: (−1 s, +30 s).</summary>
    public static (TimeSpan Min, TimeSpan Max) SubtitleBounds(bool isFile) =>
        (isFile ? -SubtitleLimit : SubtitleBuiltInEarliest, SubtitleLimit);

    private static OffsetStep Move(TimeSpan current, SyncMove move, TimeSpan step, TimeSpan min, TimeSpan max) => move switch
    {
        SyncMove.Reset => new OffsetStep(TimeSpan.Zero, false),
        SyncMove.Earlier => Clamp(RoundTo(current - step, step), min, max),
        _ => Clamp(RoundTo(current + step, step), min, max),
    };

    // Nearest multiple of the step, a tie away from zero (24 ms -> 0, 25 ms -> 50 ms, -25 ms -> -50 ms).
    private static TimeSpan RoundTo(TimeSpan value, TimeSpan step) =>
        TimeSpan.FromMilliseconds(Math.Round(value.TotalMilliseconds / step.TotalMilliseconds, MidpointRounding.AwayFromZero)
            * step.TotalMilliseconds);

    private static OffsetStep Clamp(TimeSpan value, TimeSpan min, TimeSpan max) =>
        value <= min ? new OffsetStep(min, true) : value >= max ? new OffsetStep(max, true) : new OffsetStep(value, false);
}
