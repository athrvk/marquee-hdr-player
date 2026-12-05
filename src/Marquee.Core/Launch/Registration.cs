namespace Marquee.Core.Launch;

public enum RegistrationState
{
    /// <summary>No Marquee registration at all.</summary>
    Missing,
    /// <summary>Registered to this exe.</summary>
    Ours,
    /// <summary>Registered to another copy that still exists.</summary>
    OtherValid,
    /// <summary>Registered to an exe that no longer exists.</summary>
    Dead,
}

/// <summary>
/// Per-user (HKCU) registration of Marquee as a .m3u and video-file handler. Never touches <c>UserChoice</c> or <c>UserChoiceLatest</c> (read only) or any
/// other app's values. A packaged build is registered by its manifest, so it writes nothing, and its default check compares AUMIDs.
/// </summary>
public sealed class Registration(
    IRegistryWriter registry,
    string exePath,
    Func<string, bool> fileExists,
    bool packaged,
    Action notifyAssociationsChanged,
    Action<string>? log = null)
{
    private static readonly string[] OwnedTrees =
    [
        RegistrationEntries.ProgIdKey,
        RegistrationEntries.VideoProgIdKey,
        RegistrationEntries.AppKey,
        RegistrationEntries.AppPathsKey,
        RegistrationEntries.ApplicationsKey,
    ];

    /// <summary>Who owns the registration: the exe in the open command, else the App Paths default.</summary>
    private string? Owner()
    {
        var command = registry.GetString(RegistrationEntries.CommandKey, null);
        var fromCommand = FirstToken(command);
        if (fromCommand is not null) return fromCommand;
        var appPath = registry.GetString(RegistrationEntries.AppPathsKey, null);
        return string.IsNullOrWhiteSpace(appPath) ? null : appPath.Trim();
    }

    private static string? FirstToken(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        command = command.TrimStart();
        if (command[0] == '"')
        {
            var end = command.IndexOf('"', 1);
            var quoted = end < 0 ? command[1..] : command[1..end];
            return quoted.Length == 0 ? null : quoted;
        }
        var space = command.IndexOf(' ');
        return space < 0 ? command : command[..space];
    }

    private bool IsOurs(string owner) => string.Equals(owner, exePath, StringComparison.OrdinalIgnoreCase);

    public RegistrationState Check()
    {
        var owner = Owner();
        if (owner is null) return RegistrationState.Missing;
        if (IsOurs(owner)) return RegistrationState.Ours;
        return fileExists(owner) ? RegistrationState.OtherValid : RegistrationState.Dead;
    }

    /// <summary>Writes only when Missing or Dead, or when ours with a changed row. True when it wrote.</summary>
    public bool EnsureOnLaunch()
    {
        if (packaged) return false;
        var state = Check();
        if (state == RegistrationState.OtherValid) return false;

        var wrote = 0;
        foreach (var row in RegistrationEntries.For(exePath))
        {
            // Missing and Dead rewrite the whole set; Ours repairs only the rows that differ.
            if (state == RegistrationState.Ours
                && string.Equals(registry.GetString(row.SubKey, row.Name), row.Value, StringComparison.Ordinal))
                continue;
            registry.SetString(row.SubKey, row.Name, row.Value);
            wrote++;
        }
        if (wrote == 0) return false;
        log?.Invoke($"registration: {state}, wrote {wrote} row(s)");
        notifyAssociationsChanged();
        return true;
    }

    /// <summary><c>--register</c>: writes every row, taking over from any other copy.</summary>
    public void Register()
    {
        if (packaged) return;
        foreach (var row in RegistrationEntries.For(exePath))
            registry.SetString(row.SubKey, row.Name, row.Value);
        log?.Invoke("registration: registered");
        notifyAssociationsChanged();
    }

    /// <summary><c>--unregister</c>: restores a pending HDR change first, then removes only Marquee's own entries.</summary>
    public void Unregister(Action restorePendingHdr)
    {
        ArgumentNullException.ThrowIfNull(restorePendingHdr);
        restorePendingHdr();
        if (packaged) return;

        var state = Check();
        if (state != RegistrationState.Ours)
        {
            log?.Invoke($"registration: {state}, not ours, left alone");
            return;
        }
        foreach (var tree in OwnedTrees) registry.DeleteTree(tree);
        foreach (var type in RegistrationEntries.FileTypes)
            registry.DeleteValue(RegistrationEntries.OpenWithProgidsKey(type), RegistrationEntries.ProgId);
        foreach (var type in RegistrationEntries.VideoTypes)
            registry.DeleteValue(RegistrationEntries.OpenWithProgidsKey(type), RegistrationEntries.VideoProgId);
        registry.DeleteValue(RegistrationEntries.RegisteredApplicationsKey, "Marquee");
        log?.Invoke("registration: removed");
        notifyAssociationsChanged();
    }

    /// <summary>
    /// True when Windows' chosen .m3u handler is Marquee. Reads (never writes) <c>UserChoiceLatest\ProgId</c> first
    /// (Windows 11 24H2+), and <c>UserChoice</c>'s ProgId only when UserChoiceLatest has none.
    /// <para>Unpackaged: the choice names our ProgId (<c>Marquee.m3u</c>). Packaged: the chosen ProgId's
    /// <c>Application\AppUserModelID</c> must be <paramref name="ownAumid"/>; with no AUMID the answer is false, and the GitHub
    /// copy's <c>Marquee.m3u</c> choice is never taken for ours.</para>
    /// </summary>
    public bool IsM3uDefault(string? ownAumid = null)
    {
        var progId = registry.GetString(RegistrationEntries.UserChoiceLatestKey, "ProgId")
            ?? registry.GetString(RegistrationEntries.UserChoiceKey, "ProgId");
        if (packaged)
        {
            if (string.IsNullOrWhiteSpace(ownAumid) || string.IsNullOrWhiteSpace(progId)) return false;
            var chosen = registry.GetString(RegistrationEntries.ProgIdApplicationKey(progId), "AppUserModelID");
            return string.Equals(chosen, ownAumid, StringComparison.OrdinalIgnoreCase);
        }
        return string.Equals(progId, RegistrationEntries.ProgId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(progId, @"Applications\Marquee.exe", StringComparison.OrdinalIgnoreCase);
    }
}
