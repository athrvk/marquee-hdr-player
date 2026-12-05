namespace Marquee.Core.Update;

/// <summary>What a click on the update switch came to: the state to draw (what is in effect), the log line, and whether the
/// click put a session hold on.</summary>
public sealed record UpdateSwitchChange(bool Shown, string Line, bool HeldOff);

/// <summary>
/// The first-run card's update switch over the settings file (M10). Privacy fails closed:
/// <list type="bullet">
/// <item>after a failed save the switch shows what is in effect, never the state the click asked for;</item>
/// <item>an "off" that could not be saved holds for the rest of the process (<see cref="OffForSession"/>): <see cref="Read"/>,
/// the checker's setting, then answers false whatever the file says, so nothing reaches GitHub. A saved change lifts it.</item>
/// </list>
/// Thread-safe: the window toggles on the UI thread, the checker reads on a worker.
/// </summary>
/// <param name="load">The file's setting: null when unreadable, else on or off (<c>SettingsStore.LoadUpdateCheck</c>).</param>
/// <param name="save">Saves the setting; false when it could not be saved (<c>SettingsStore.SaveUpdateCheck</c>).</param>
public sealed class UpdateSwitch(Func<bool?> load, Func<bool, bool> save)
{
    /// <summary>The line logged once a click put the session hold on.</summary>
    public const string HeldOffLine = "update: off for the rest of this session (the switch could not be saved)";

    private volatile bool _offForSession;

    /// <summary>An "off" could not be saved: the check stays off for the rest of the process.</summary>
    public bool OffForSession => _offForSession;

    /// <summary>The setting the checker reads: false under the session hold, else the file's (null when unreadable).</summary>
    public bool? Read() => _offForSession ? false : load();

    /// <summary>The state in effect, as the switch draws it: unreadable settings read off.</summary>
    public bool InEffect() => Read() ?? false;

    /// <summary>A click asked for <paramref name="on"/>: saves it, and says what to draw and log.</summary>
    public UpdateSwitchChange Toggle(bool on)
    {
        if (save(on))
        {
            _offForSession = false;
            return new UpdateSwitchChange(on, $"update: check switched {(on ? "on" : "off")} (saved)", false);
        }
        bool held = !on && !_offForSession;
        if (!on) _offForSession = true;
        var shown = InEffect();
        var line = load() is null
            ? "update: settings unreadable, switch not saved"
            : $"update: settings not saved (write failed), switch shows {(shown ? "on" : "off")}";
        return new UpdateSwitchChange(shown, line, held);
    }
}
