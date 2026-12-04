using System.Text.Json;
using System.Text.Json.Nodes;
using Marquee.Core.Sync;

namespace Marquee.Core.AppData;

/// <summary>
/// The user's global settings (M9: the audio sync offset), as <c>{ "audioOffsetMs": -150 }</c>. Thread-safe and never throws.
/// A file it can't read (missing is fine; corrupt, not an object or locked is not) reads as the defaults and is never
/// overwritten, like <c>ResumeStore</c>: a save reads the file first when nothing has been read yet, and refuses when that fails.
/// Fields it doesn't know are kept.
/// </summary>
public sealed class SettingsStore(string path, Action<string>? log = null)
{
    private const string AudioOffsetKey = "audioOffsetMs";

    private readonly object _gate = new();
    private JsonObject _root = new();
    private bool _loaded;

    /// <summary>
    /// The saved audio offset: 0 when the file is missing or unreadable, else the value rounded to 50 ms and clamped to ±2 s
    /// (a hand-edited file can hold anything).
    /// </summary>
    public TimeSpan LoadAudioOffset()
    {
        lock (_gate)
        {
            if (!TryRead()) return TimeSpan.Zero;
            try { return ReadOffset(_root); }
            catch (Exception) { return TimeSpan.Zero; } // never throws, whatever the value holds
        }
    }

    /// <summary>
    /// Saves the audio offset (rounded and clamped like <see cref="LoadAudioOffset"/>). False, and logged, when it could not be
    /// saved: the file is unreadable (never overwritten) or the write failed.
    /// </summary>
    public bool SaveAudioOffset(TimeSpan v)
    {
        lock (_gate)
        {
            if (!_loaded && !TryRead())
            {
                log?.Invoke("settings: not saved, the file could not be read");
                return false;
            }
            var value = SyncOffsets.SetAudio(v).Value;
            var temp = path + ".tmp";
            try
            {
                _root[AudioOffsetKey] = (long)Math.Round(value.TotalMilliseconds);
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(temp, _root.ToJsonString());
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

    // Under the lock. True when the file was read (or does not exist), and _root holds its object. A failed read clears
    // _loaded, so a later save reads again and refuses rather than overwrite a file that has become unreadable since.
    private bool TryRead()
    {
        _loaded = false;
        try
        {
            if (!File.Exists(path))
            {
                _root = new JsonObject();
                _loaded = true;
                return true;
            }
            if (JsonNode.Parse(File.ReadAllText(path)) is JsonObject root)
            {
                // The object is built lazily: a hand-edited duplicate key throws (ArgumentException) at the first look, so
                // look here, inside the try.
                _ = root.Count;
                _root = root;
                _loaded = true;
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
        return SyncOffsets.SetAudio(TimeSpan.FromMilliseconds(Math.Clamp(ms, -1_000_000, 1_000_000))).Value;
    }
}
