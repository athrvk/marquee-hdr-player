using System.Globalization;
using Marquee.Core.Screen;

namespace Marquee.Core.Dev;

/// <summary>What a dev script step does (see <see cref="DevScript"/>).</summary>
public enum DevStepKind
{
    Seek, Skip, Play, Pause, Audio, Subtitle, Bar, Window, Fullscreen, State, Stats, Snap, Wait, Quit,
    /// <summary><c>audio-offset</c> (M9): a J / K / Shift+J press, or a set value.</summary>
    AudioOffset,
    /// <summary><c>subtitle-offset</c> (M9): a G / H / Shift+G press on the shown track, or a set value.</summary>
    SubtitleOffset,
    /// <summary><c>chapter</c> (M9): PgDn / PgUp, or the menu's pick of a chapter.</summary>
    Chapter,
    /// <summary><c>update-offer</c> (M10): the dev feed's offer is checked for now (the window's check, as the daily one).</summary>
    UpdateOffer,
    /// <summary><c>update-card</c> (M10): opens the update card, as the menu item does.</summary>
    UpdateCard,
    /// <summary><c>update-choose</c> (M10): picks a button of the open update card (<see cref="DevStep.Pick"/>).</summary>
    UpdateChoose,
    /// <summary><c>wake</c> (OLED care): the model's input of a kind (<see cref="DevStep.Wake"/>), with no real input sent.</summary>
    Wake,
}

/// <summary>Which button an <c>update-choose</c> step picks: "Update and restart" or "Install and restart", Skip this version, Not now, the release page.</summary>
public enum DevUpdatePick { None, Update, Skip, NotNow, Page }

/// <summary>
/// What an <c>audio-offset</c>, <c>subtitle-offset</c> or <c>chapter</c> step does: a step (<see cref="Earlier"/>,
/// <see cref="Later"/>, <see cref="Reset"/>), a <see cref="Set"/> value, the <see cref="Next"/> or <see cref="Prev"/>
/// chapter, or chapter <see cref="Number"/> n (1-based).
/// </summary>
public enum DevMove { None, Earlier, Later, Reset, Set, Next, Prev, Number }

/// <summary>
/// One step of a dev script: its line in the file, its <c>at</c> position (null: it runs once the previous step completed),
/// its kind, its text as written (trimmed; the driver logs it) and its arguments. Only the arguments of its kind are set:
/// <list type="bullet">
/// <item><see cref="Time"/>: <c>seek</c>'s target, <c>wait</c>'s length.</item>
/// <item><see cref="Forward"/>: <c>skip</c>'s direction (<c>+10</c> or <c>-10</c>: one key press, so the key decides the size).</item>
/// <item><see cref="Stream"/>: <c>audio</c>'s and <c>subtitle</c>'s stream index (null for <c>subtitle off</c>).</item>
/// <item><see cref="On"/>: <c>bar hold</c>, <c>fullscreen on</c>.</item>
/// <item><see cref="Width"/> x <see cref="Height"/>: <c>window</c>'s size in DIPs.</item>
/// <item><see cref="Name"/>: <c>snap</c>'s name (a plain file name).</item>
/// <item><see cref="Move"/> and <see cref="Value"/>: the offsets' and <c>chapter</c>'s move; for <see cref="DevMove.Set"/>
/// the signed offset in milliseconds, for <see cref="DevMove.Number"/> the 1-based chapter.</item>
/// <item><see cref="Wake"/>: <c>wake</c>'s kind of input (<c>mouse</c>, <c>click</c> or <c>key</c>).</item>
/// <item><see cref="NoWait"/>: a trailing <c>nowait</c> on <c>seek</c>, <c>skip</c>, <c>audio-offset</c> and
/// <c>subtitle-offset</c>: the step completes once issued or staged, without waiting for the landing, the resync or the
/// re-time (pre-flight F2: so a burst, or a change during a skip in flight, can be scripted).</item>
/// </list>
/// </summary>
public sealed record DevStep(int Line, TimeSpan? At, DevStepKind Kind, string Text, TimeSpan Time = default,
    bool Forward = false, int? Stream = null, bool On = false, int Width = 0, int Height = 0, string? Name = null,
    DevMove Move = DevMove.None, int Value = 0, bool NoWait = false, DevUpdatePick Pick = DevUpdatePick.None,
    InputKind Wake = InputKind.Mouse);

/// <summary>The first error in a dev script: its line (1-based) and why.</summary>
public sealed record DevScriptError(int Line, string Reason);

/// <summary>A parsed dev script: its steps, or (with no steps) the first error.</summary>
public sealed record DevScriptParse(IReadOnlyList<DevStep> Steps, DevScriptError? Error);

/// <summary>
/// The Debug-only dev driver's script format (the app reads it from <c>MARQUEE_DEV_SCRIPT</c> in a Debug build; the parser
/// itself is inert). One step per line; blank lines and lines starting with <c>#</c> are skipped; keywords ignore case. A
/// step may start with <c>at &lt;time&gt;</c>: it then waits until the playback position is at least that time.
/// <para>
/// Steps: <c>seek &lt;time&gt;</c>, <c>skip +10</c> / <c>skip -10</c>, <c>play</c>, <c>pause</c>, <c>audio &lt;stream&gt;</c>,
/// <c>subtitle &lt;stream&gt;</c> / <c>subtitle off</c>, <c>bar hold</c> / <c>bar release</c>, <c>window &lt;w&gt;x&lt;h&gt;</c>,
/// <c>fullscreen on</c> / <c>fullscreen off</c>, <c>state</c>, <c>stats</c>, <c>snap &lt;name&gt;</c>, <c>wait &lt;seconds&gt;</c>,
/// <c>quit</c>; and (M9) <c>audio-offset</c> / <c>subtitle-offset</c> with <c>earlier</c>, <c>later</c>, <c>reset</c> or a
/// signed whole number of milliseconds (<c>+0</c>, <c>-150</c>, <c>+2000</c>), and <c>chapter next</c> / <c>prev</c> /
/// <c>&lt;n&gt;</c> (n ≥ 1, no sign). <c>seek</c>, <c>skip</c> and the offsets take a trailing <c>nowait</c>. And (M10)
/// <c>update-offer</c>, <c>update-card</c> and <c>update-choose &lt;update|skip|notnow|page&gt;</c>. And (OLED care)
/// <c>wake &lt;mouse|click|key&gt;</c>: the OLED care model's input, with nothing sent to the desktop.
/// </para>
/// <para>
/// A time is seconds (<c>95</c>, <c>95.5</c>), <c>mm:ss</c> or <c>hh:mm:ss[.fff]</c> (the last part may have a fraction;
/// seconds and, with hours, minutes are below 60). Invariant culture: no sign, no exponent, a point for the fraction.
/// </para>
/// </summary>
public static class DevScript
{
    /// <summary>Parses <paramref name="text"/>: every step, or the first error with its line number (and no steps).</summary>
    public static DevScriptParse Parse(string text)
    {
        var steps = new List<DevStep>();
        var lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var (step, error) = ParseLine(i + 1, line);
            if (error is not null) return new DevScriptParse([], error);
            steps.Add(step!);
        }
        return new DevScriptParse(steps, null);
    }

    /// <summary>One line's step, or its error.</summary>
    private readonly record struct LineResult(DevStep? Step, DevScriptError? Error);

    private static LineResult ParseLine(int number, string line)
    {
        LineResult Fail(string reason) => new(null, new DevScriptError(number, reason));
        static LineResult Ok(DevStep step) => new(step, null);

        var words = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int next = 0;
        TimeSpan? at = null;
        if (Is(words[0], "at"))
        {
            if (words.Length < 3) return Fail("missing argument: at needs a time and a step");
            if (!TryParseTime(words[1], out var when)) return Fail($"bad time \"{words[1]}\"");
            at = when;
            next = 2;
        }

        var keyword = words[next].ToLowerInvariant();
        var args = words[(next + 1)..];
        var step = new DevStep(number, at, default, line);
        // A trailing nowait (F2), on the steps that wait for a landing, a resync or a re-time; anywhere else it is unexpected.
        if (keyword is "seek" or "skip" or "audio-offset" or "subtitle-offset" && args.Length > 0 && Is(args[^1], "nowait"))
        {
            args = args[..^1];
            step = step with { NoWait = true };
        }

        // The arguments a step takes: exactly `count`, else a missing or an unexpected argument.
        LineResult? Arity(int count, string what)
        {
            if (args.Length < count) return Fail($"missing argument: {keyword} needs {what}");
            if (args.Length > count) return Fail($"unexpected \"{args[count]}\" after {keyword}");
            return null;
        }

        switch (keyword)
        {
            case "seek" or "wait":
            {
                if (Arity(1, keyword == "seek" ? "a time" : "seconds") is { } f) return f;
                if (!TryParseTime(args[0], out var time)) return Fail($"bad time \"{args[0]}\"");
                return Ok(step with { Kind = keyword == "seek" ? DevStepKind.Seek : DevStepKind.Wait, Time = time });
            }
            case "skip":
            {
                if (Arity(1, "+10 or -10") is { } f) return f;
                var arg = args[0];
                if (arg[0] is not ('+' or '-')) return Fail($"bad sign: skip takes +10 or -10, not \"{arg}\"");
                // One key press: the sign picks the key (back is the key's own 5 s), so only the one spelling of each.
                if (arg is not ("+10" or "-10")) return Fail($"bad skip \"{arg}\": skip takes +10 or -10");
                return Ok(step with { Kind = DevStepKind.Skip, Forward = arg[0] == '+' });
            }
            case "play" or "pause" or "state" or "stats" or "quit":
            {
                if (Arity(0, "") is { } f) return f;
                return Ok(step with
                {
                    Kind = keyword switch
                    {
                        "play" => DevStepKind.Play,
                        "pause" => DevStepKind.Pause,
                        "state" => DevStepKind.State,
                        "stats" => DevStepKind.Stats,
                        _ => DevStepKind.Quit,
                    },
                });
            }
            case "audio" or "subtitle":
            {
                if (Arity(1, "a stream index") is { } f) return f;
                bool off = keyword == "subtitle" && Is(args[0], "off");
                int? stream = null;
                if (!off)
                {
                    if (!int.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                        return Fail($"bad stream index \"{args[0]}\"");
                    stream = index;
                }
                return Ok(step with { Kind = keyword == "audio" ? DevStepKind.Audio : DevStepKind.Subtitle, Stream = stream });
            }
            case "bar" or "fullscreen":
            {
                var (yes, no) = keyword == "bar" ? ("hold", "release") : ("on", "off");
                if (Arity(1, $"{yes} or {no}") is { } f) return f;
                if (!Is(args[0], yes) && !Is(args[0], no)) return Fail($"bad argument \"{args[0]}\": {keyword} takes {yes} or {no}");
                return Ok(step with { Kind = keyword == "bar" ? DevStepKind.Bar : DevStepKind.Fullscreen, On = Is(args[0], yes) });
            }
            case "window":
            {
                if (Arity(1, "a size <w>x<h>") is { } f) return f;
                if (!TryParseSize(args[0], out var width, out var height)) return Fail($"bad size \"{args[0]}\" (<w>x<h> in DIPs)");
                return Ok(step with { Kind = DevStepKind.Window, Width = width, Height = height });
            }
            case "snap":
            {
                if (Arity(1, "a name") is { } f) return f;
                if (!IsPlainName(args[0])) return Fail($"bad snap name \"{args[0]}\" (letters, digits, '-', '_' and '.' only)");
                return Ok(step with { Kind = DevStepKind.Snap, Name = args[0] });
            }
            case "audio-offset" or "subtitle-offset":
            {
                if (Arity(1, "earlier, later, reset or a signed value in ms") is { } f) return f;
                var kind = keyword == "audio-offset" ? DevStepKind.AudioOffset : DevStepKind.SubtitleOffset;
                var arg = args[0];
                DevMove move = Is(arg, "earlier") ? DevMove.Earlier : Is(arg, "later") ? DevMove.Later : Is(arg, "reset") ? DevMove.Reset : DevMove.None;
                if (move != DevMove.None) return Ok(step with { Kind = kind, Move = move });
                // A set value needs its sign, so a bare number is never mistaken for a time or a step count.
                if (AllDigits(arg)) return Fail($"bad offset \"{arg}\": a set value needs its sign (+0, -150)");
                if (arg[0] is not ('+' or '-') || !AllDigits(arg[1..])
                    || !int.TryParse(arg[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var ms))
                    return Fail($"bad offset \"{arg}\": {keyword} takes earlier, later, reset or a signed value in ms (+0, -150)");
                return Ok(step with { Kind = kind, Move = DevMove.Set, Value = arg[0] == '-' ? -ms : ms });
            }
            case "chapter":
            {
                if (Arity(1, "next, prev or a chapter number") is { } f) return f;
                var arg = args[0];
                if (Is(arg, "next")) return Ok(step with { Kind = DevStepKind.Chapter, Move = DevMove.Next });
                if (Is(arg, "prev")) return Ok(step with { Kind = DevStepKind.Chapter, Move = DevMove.Prev });
                // A chapter number is 1-based, with no sign.
                if (!AllDigits(arg) || !int.TryParse(arg, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < 1)
                    return Fail($"bad chapter \"{arg}\": chapter takes next, prev or a number from 1 (no sign)");
                return Ok(step with { Kind = DevStepKind.Chapter, Move = DevMove.Number, Value = n });
            }
            case "update-offer" or "update-card":
            {
                if (Arity(0, "") is { } f) return f;
                return Ok(step with { Kind = keyword == "update-offer" ? DevStepKind.UpdateOffer : DevStepKind.UpdateCard });
            }
            case "update-choose":
            {
                if (Arity(1, "update, skip, notnow or page") is { } f) return f;
                DevUpdatePick pick = Is(args[0], "update") ? DevUpdatePick.Update : Is(args[0], "skip") ? DevUpdatePick.Skip
                    : Is(args[0], "notnow") ? DevUpdatePick.NotNow : Is(args[0], "page") ? DevUpdatePick.Page : DevUpdatePick.None;
                if (pick == DevUpdatePick.None) return Fail($"bad choice \"{args[0]}\": update-choose takes update, skip, notnow or page");
                return Ok(step with { Kind = DevStepKind.UpdateChoose, Pick = pick });
            }
            case "wake":
            {
                if (Arity(1, "mouse, click or key") is { } f) return f;
                InputKind? kind = Is(args[0], "mouse") ? InputKind.Mouse : Is(args[0], "click") ? InputKind.Click : Is(args[0], "key") ? InputKind.Key : null;
                if (kind is not { } k) return Fail($"bad argument \"{args[0]}\": wake takes mouse, click or key");
                return Ok(step with { Kind = DevStepKind.Wake, Wake = k });
            }
            default:
                return Fail($"unknown step \"{words[next]}\"");
        }
    }

    /// <summary>
    /// A whole number of seconds with an <c>s</c> (<c>5s</c>, <c>180s</c>; at least 1, no sign, no fraction, no space): the
    /// dev env vars' time (<c>MARQUEE_DEV_OLED_IDLE</c> and <c>_STEP</c>). Anything else is false.
    /// </summary>
    public static bool TryParseEnvSeconds(string? text, out TimeSpan value)
    {
        value = default;
        if (text is not { Length: > 1 } || text[^1] != 's' || !AllDigits(text[..^1])
            || !int.TryParse(text[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds < 1)
            return false;
        value = TimeSpan.FromSeconds(seconds);
        return true;
    }

    /// <summary>
    /// A time: seconds (<c>95</c>, <c>95.5</c>), <c>mm:ss</c> or <c>hh:mm:ss[.fff]</c>. Only the last part may have a
    /// fraction; the seconds, and with hours the minutes, are below 60. No sign, no exponent; invariant culture.
    /// </summary>
    public static bool TryParseTime(string text, out TimeSpan time)
    {
        time = default;
        var parts = text.Split(':');
        if (parts.Length > 3) return false;
        if (!TryParseSeconds(parts[^1], out var seconds)) return false;
        if (parts.Length > 1 && seconds >= 60) return false;
        decimal total = seconds;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (!TryParseWhole(parts[i], out var whole)) return false;
            bool isMinutes = i == parts.Length - 2;
            // With hours the minutes are below 60; mm:ss alone may run past an hour.
            if (isMinutes && parts.Length == 3 && whole >= 60) return false;
            total += whole * (isMinutes ? 60m : 3600m);
        }
        try { time = TimeSpan.FromTicks(decimal.ToInt64(total * TimeSpan.TicksPerSecond)); }
        catch (OverflowException) { return false; }
        return true;
    }

    /// <summary>Digits with an optional fraction (<c>1</c>, <c>1.25</c>; not <c>1.</c> or <c>.5</c>).</summary>
    private static bool TryParseSeconds(string text, out decimal seconds)
    {
        seconds = 0;
        int dot = text.IndexOf('.');
        var whole = dot < 0 ? text : text[..dot];
        var fraction = dot < 0 ? "0" : text[(dot + 1)..];
        if (!AllDigits(whole) || !AllDigits(fraction)) return false;
        return decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out seconds);
    }

    private static bool TryParseWhole(string text, out decimal value)
    {
        value = 0;
        return AllDigits(text) && decimal.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParseSize(string text, out int width, out int height)
    {
        width = height = 0;
        int x = text.IndexOfAny(['x', 'X']);
        if (x < 0) return false;
        var (w, h) = (text[..x], text[(x + 1)..]);
        return AllDigits(w) && AllDigits(h)
            && int.TryParse(w, NumberStyles.None, CultureInfo.InvariantCulture, out width)
            && int.TryParse(h, NumberStyles.None, CultureInfo.InvariantCulture, out height)
            && width > 0 && height > 0;
    }

    private static bool AllDigits(string text) => text.Length > 0 && text.All(char.IsAsciiDigit);

    /// <summary>A snap name is a plain file name (it names a PNG and a <c>.done</c> file): no separators, no <c>..</c>.</summary>
    private static bool IsPlainName(string name) =>
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') && name.Trim('.').Length > 0 && !name.Contains("..");

    private static bool Is(string word, string keyword) => string.Equals(word, keyword, StringComparison.OrdinalIgnoreCase);
}
