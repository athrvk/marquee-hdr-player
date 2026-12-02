using System.Text.Json;

namespace Marquee.Core.AppData;

/// <summary>
/// Per-install state: the version the first-run card was dismissed for, the auto-HDR consent toggle, and whether the
/// one-time Dolby decoder hint has been shown (a file written before that field existed reads as not shown).
/// </summary>
public sealed record FirstRunState(string? DismissedForVersion, bool AutoHdr = true, bool DolbyHintShown = false);

/// <summary>Reads and writes <see cref="FirstRunState"/> as JSON. Neither operation ever throws.</summary>
public sealed class FirstRunStore(string path, Action<string>? log = null)
{
    public FirstRunState Load()
    {
        try
        {
            if (!File.Exists(path)) return new FirstRunState(null);
            var state = JsonSerializer.Deserialize<FirstRunState>(File.ReadAllText(path));
            return state ?? new FirstRunState(null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            log?.Invoke($"first-run: could not read state, using defaults ({ex.GetType().Name})");
            return new FirstRunState(null);
        }
    }

    /// <summary>Writes <paramref name="state"/>; false (and logged) when it could not be saved.</summary>
    public bool Save(FirstRunState state)
    {
        var temp = path + ".tmp";
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(temp, JsonSerializer.Serialize(state));
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            log?.Invoke($"first-run: could not save state ({ex.GetType().Name})");
            try { File.Delete(temp); } catch (Exception) { }
            return false;
        }
    }

    /// <summary>
    /// The auto-HDR consent changed (the first-run card's toggle): saved at once, the dismissed version kept. False when it
    /// could not be saved.
    /// </summary>
    public bool SetAutoHdr(bool on) => Save(Load() with { AutoHdr = on });

    /// <summary>
    /// The first-run card's Done: dismissed for <paramref name="version"/>, the auto-HDR choice kept. False when it could
    /// not be saved.
    /// </summary>
    public bool Dismiss(string version) => Save(Load() with { DismissedForVersion = version });

    /// <summary>The one-time Dolby decoder hint was shown: saved, the rest kept. False when it could not be saved.</summary>
    public bool SetDolbyHintShown() => Save(Load() with { DolbyHintShown = true });
}

/// <summary>When the first-run card is shown.</summary>
public static class FirstRun
{
    /// <summary>Shown until Marquee is the default for .m3u, or the card was dismissed for this app version.</summary>
    public static bool ShouldShow(FirstRunState state, bool isM3uDefault, string appVersion) =>
        !isM3uDefault && state.DismissedForVersion != appVersion;
}
