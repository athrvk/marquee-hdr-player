using System.Text.Json;
using System.Text.Json.Nodes;
using Marquee.Core.Sync;

namespace Marquee.Core.AppData;

/// <summary>
/// The user's global settings, as <c>{ "audioOffsetMs": -150, "updateCheck": false, "oledCare": true }</c>: the audio sync
/// offset (M9), the update-check switch (M10) and the OLED care switch. Thread-safe and never throws. A file it can't read (missing is fine; corrupt, not an object or
/// locked is not) reads as the defaults and is never overwritten, like <c>ResumeStore</c>. Every load and every save reads the
/// file again under the lock, so a hand edit made while the app runs is never overwritten by a stale copy; a save sets one key
/// and refuses when the file can't be read. Fields it doesn't know are kept.
/// </summary>
public sealed class SettingsStore(string path, Action<string>? log = null)
{
    private const string AudioOffsetKey = "audioOffsetMs";
    private const string OledCareKey = "oledCare";

    /// <summary>The key of the update-check switch in the file.</summary>
    public const string UpdateCheckKey = "updateCheck";

    private readonly object _gate = new();

    /// <summary>
    /// The saved audio offset: 0 when the file is missing or unreadable, else the value rounded to 50 ms and clamped to ±2 s
    /// (a hand-edited file can hold anything).
    /// </summary>
    public TimeSpan LoadAudioOffset()
    {
        lock (_gate)
        {
            if (!TryRead(out var root)) return TimeSpan.Zero;
            try { return ReadOffset(root); }
            catch (Exception) { return TimeSpan.Zero; } // never throws, whatever the value holds
        }
    }

    /// <summary>
    /// Saves the audio offset (rounded and clamped like <see cref="LoadAudioOffset"/>). False, and logged, when it could not be
    /// saved: the file is unreadable (never overwritten) or the write failed.
    /// </summary>
    public bool SaveAudioOffset(TimeSpan v) =>
        SaveKey(AudioOffsetKey, JsonValue.Create((long)Math.Round(SyncOffsets.SetAudio(v).Value.TotalMilliseconds)));

    /// <summary>
    /// Whether the update check is on. Null when the file is unreadable (the caller treats that as off: privacy fails closed).
    /// True when the file or the key is missing. A key that is present but not a JSON boolean reads false.
    /// </summary>
    public bool? LoadUpdateCheck()
    {
        lock (_gate)
        {
            if (!TryRead(out var root)) return null;
            try
            {
                if (!root.TryGetPropertyValue(UpdateCheckKey, out var node)) return true;
                return node is JsonValue v && v.TryGetValue<bool>(out var on) && on;
            }
            catch (Exception) { return false; } // never throws, whatever the value holds
        }
    }

    /// <summary>Saves the update-check switch. False, and logged, when the file is unreadable (never overwritten) or the write failed.</summary>
    public bool SaveUpdateCheck(bool on) => SaveKey(UpdateCheckKey, JsonValue.Create(on));

    /// <summary>
    /// Whether OLED care is on: true when the file is missing or unreadable, or <c>"oledCare"</c> is absent or not a JSON
    /// boolean (on is the default); else its value.
    /// </summary>
    public bool LoadOledCare()
    {
        lock (_gate)
        {
            if (!TryRead(out var root)) return true;
            try { return root[OledCareKey] is JsonValue node && node.TryGetValue<bool>(out var on) ? on : true; }
            catch (Exception) { return true; } // never throws, whatever the value holds
        }
    }

    /// <summary>Saves the OLED care switch. False, and logged, when it could not be saved, as <see cref="SaveAudioOffset"/>.</summary>
    public bool SaveOledCare(bool on) => SaveKey(OledCareKey, JsonValue.Create(on));

    // Reads the file again, sets one key and writes through a temp file. Refuses when the file can't be read.
    private bool SaveKey(string key, JsonNode? value)
    {
        lock (_gate)
        {
            if (!TryRead(out var root))
            {
                log?.Invoke("settings: not saved, the file could not be read");
                return false;
            }
            var temp = path + ".tmp";
            try
            {
                root[key] = value;
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(temp, root.ToJsonString());
                File.Move(temp, path, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                log?.Invoke($"settings: could not save ({ex.GetType().Name})");
                try { File.Delete(temp); } catch (Exception) { }
                return false;
            }
        }
    }

    // Under the lock. True when the file was read (or does not exist), and root holds its object.
    private bool TryRead(out JsonObject root)
    {
        root = new JsonObject();
        try
        {
            if (!File.Exists(path)) return true;
            if (JsonNode.Parse(File.ReadAllText(path)) is JsonObject parsed)
            {
                // The object is built lazily: a hand-edited duplicate key throws (ArgumentException) at the first look, so
                // look here, inside the try.
                _ = parsed.Count;
                root = parsed;
                return true;
            }
            log?.Invoke("settings: unreadable (not an object), using defaults");
            return false;
        }
        catch (Exception ex)
        {
            // Never throws (the class's contract), whatever the file holds, as ResumeStore does.
            log?.Invoke($"settings: unreadable, using defaults ({ex.GetType().Name})");
            return false;
        }
    }

    private static TimeSpan ReadOffset(JsonObject root)
    {
        if (root[AudioOffsetKey] is not JsonValue node || !node.TryGetValue<double>(out var ms) || double.IsNaN(ms))
            return TimeSpan.Zero;
        // Clamp in milliseconds first: TimeSpan.FromMilliseconds throws for a value out of its range.
        return SyncOffsets.SetAudio(SyncOffsets.FromStoredMilliseconds(ms)).Value;
    }
}
