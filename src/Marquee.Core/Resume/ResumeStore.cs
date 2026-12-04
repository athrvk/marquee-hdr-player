using Marquee.Core.Sync;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Marquee.Core.Resume;

/// <summary>
/// Where a file was left, and (M9) its subtitle offsets per track key (<c>stream:3</c>, <c>file:&lt;name&gt;</c>), only the
/// non-zero ones: null when there are none. A map handed out never changes.
/// </summary>
public sealed record ResumeEntry(string FileName, long Length, TimeSpan Position, TimeSpan Duration, DateTimeOffset LastPlayed,
    IReadOnlyDictionary<string, TimeSpan>? SubtitleOffsets = null);

/// <summary>
/// Remembers where each file was left, and its subtitle offsets. Thread-safe, never throws; keeps the 500 most recent (by
/// <see cref="ResumeEntry.LastPlayed"/>, which <see cref="Clear"/> leaves as it was, so a kept entry ages normally).
/// </summary>
public sealed class ResumeStore(string path, TimeProvider clock, Action<string>? log = null)
{
    public const int Capacity = 500;

    private readonly object _gate = new();
    private readonly Dictionary<ResumeKey, ResumeEntry> _entries = new();
    private bool _loaded;

    public ResumeEntry? Get(ResumeKey key)
    {
        lock (_gate)
        {
            EnsureLoaded();
            return _entries.GetValueOrDefault(key);
        }
    }

    /// <summary>Saves the position; the entry's subtitle offsets are kept.</summary>
    public void Save(ResumeKey key, TimeSpan position, TimeSpan duration)
    {
        lock (_gate)
        {
            EnsureLoaded();
            var offsets = _entries.GetValueOrDefault(key)?.SubtitleOffsets;
            _entries[key] = new ResumeEntry(key.FileName, key.Length, position, duration, clock.GetUtcNow(), offsets);
            Trim();
            Persist();
        }
    }

    /// <summary>
    /// Forgets the position (the title was finished). An entry with subtitle offsets is kept, at position 0 with its
    /// <see cref="ResumeEntry.LastPlayed"/> as it was (the resume policy never resumes at 0); any other is removed.
    /// </summary>
    public void Clear(ResumeKey key)
    {
        lock (_gate)
        {
            EnsureLoaded();
            if (!_entries.TryGetValue(key, out var entry)) return;
            if (entry.SubtitleOffsets is { Count: > 0 }) _entries[key] = entry with { Position = TimeSpan.Zero };
            else _entries.Remove(key);
            Persist();
        }
    }

    /// <summary>
    /// Sets one track's subtitle offset (<paramref name="track"/> is its key). A missing entry is created at position 0 and
    /// duration 0. Zero removes the track's value; an entry left with no offsets and at position 0 is removed. The entry
    /// counts as just played.
    /// </summary>
    public void SetSubtitleOffset(ResumeKey key, string track, TimeSpan offset)
    {
        ArgumentException.ThrowIfNullOrEmpty(track);
        lock (_gate)
        {
            EnsureLoaded();
            var entry = _entries.GetValueOrDefault(key);
            var map = new Dictionary<string, TimeSpan>(
                entry?.SubtitleOffsets ?? ReadOnlyDictionary<string, TimeSpan>.Empty, StringComparer.Ordinal);
            if (offset == TimeSpan.Zero)
            {
                if (!map.Remove(track)) return;
            }
            else map[track] = offset;

            if (map.Count == 0 && (entry is null || entry.Position == TimeSpan.Zero)) _entries.Remove(key);
            else
            {
                var offsets = map.Count == 0 ? null : map.AsReadOnly();
                _entries[key] = entry is null
                    ? new ResumeEntry(key.FileName, key.Length, TimeSpan.Zero, TimeSpan.Zero, clock.GetUtcNow(), offsets)
                    : entry with { SubtitleOffsets = offsets, LastPlayed = clock.GetUtcNow() };
            }
            Trim();
            Persist();
        }
    }

    private void Trim()
    {
        if (_entries.Count <= Capacity) return;
        foreach (var old in _entries.OrderBy(e => e.Value.LastPlayed).Take(_entries.Count - Capacity).Select(e => e.Key).ToList())
            _entries.Remove(old);
    }

    // A file that cannot be read now (locked) is retried later; entries made meanwhile win over the file's.
    private void EnsureLoaded()
    {
        if (_loaded) return;
        try
        {
            if (File.Exists(path))
            {
                try
                {
                    var doc = JsonSerializer.Deserialize<FileModel>(File.ReadAllText(path));
                    foreach (var e in doc?.Entries ?? [])
                    {
                        var key = ResumeKey.TryCreate(e.FileName, e.Length);
                        if (key is null) continue;
                        _entries.TryAdd(key, new ResumeEntry(key.FileName, key.Length,
                            TimeSpan.FromTicks(e.PositionTicks), TimeSpan.FromTicks(e.DurationTicks), e.LastPlayed,
                            ReadOffsets(e.SubtitleOffsets)));
                    }
                    Trim();
                }
                catch (JsonException ex)
                {
                    log?.Invoke($"resume store unreadable, starting empty: {ex.Message}");
                }
            }
            _loaded = true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"resume store busy: {ex.Message}");
        }
    }

    private void Persist()
    {
        if (!_loaded) return; // never overwrite a file we could not read
        var temp = path + ".tmp";
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var model = new FileModel
            {
                Entries = _entries.Values.OrderByDescending(e => e.LastPlayed)
                    .Select(e => new FileEntry
                    {
                        FileName = e.FileName, Length = e.Length, PositionTicks = e.Position.Ticks,
                        DurationTicks = e.Duration.Ticks, LastPlayed = e.LastPlayed,
                        SubtitleOffsets = e.SubtitleOffsets is { Count: > 0 } offsets
                            ? offsets.ToDictionary(o => o.Key, o => o.Value.Ticks, StringComparer.Ordinal)
                            : null,
                    }).ToList(),
            };
            File.WriteAllText(temp, JsonSerializer.Serialize(model));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            log?.Invoke($"resume store not saved: {ex.Message}");
            try { File.Delete(temp); } catch { /* best effort */ }
        }
    }

    // A file's map (track key -> ticks), without zeros: null when empty or missing (a file from before M9).
    private static ReadOnlyDictionary<string, TimeSpan>? ReadOffsets(Dictionary<string, long>? stored)
    {
        var map = stored?.Where(o => !string.IsNullOrEmpty(o.Key) && o.Value != 0)
            .ToDictionary(o => o.Key, o => SyncOffsets.FromStoredMilliseconds(TimeSpan.FromTicks(o.Value).TotalMilliseconds), StringComparer.Ordinal);
        return map is { Count: > 0 } ? map.AsReadOnly() : null;
    }

    private sealed class FileModel
    {
        public List<FileEntry> Entries { get; set; } = [];
    }

    private sealed class FileEntry
    {
        public string FileName { get; set; } = "";
        public long Length { get; set; }
        public long PositionTicks { get; set; }
        public long DurationTicks { get; set; }
        public DateTimeOffset LastPlayed { get; set; }

        // Track key -> offset in ticks; left out when there are none.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, long>? SubtitleOffsets { get; set; }
    }
}
