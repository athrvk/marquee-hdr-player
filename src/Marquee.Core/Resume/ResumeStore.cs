using System.Text.Json;

namespace Marquee.Core.Resume;

public sealed record ResumeEntry(string FileName, long Length, TimeSpan Position, TimeSpan Duration, DateTimeOffset LastPlayed);

/// <summary>Remembers where each file was left. Thread-safe, never throws; keeps the 500 most recent.</summary>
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

    public void Save(ResumeKey key, TimeSpan position, TimeSpan duration)
    {
        lock (_gate)
        {
            EnsureLoaded();
            _entries[key] = new ResumeEntry(key.FileName, key.Length, position, duration, clock.GetUtcNow());
            Trim();
            Persist();
        }
    }

    public void Clear(ResumeKey key)
    {
        lock (_gate)
        {
            EnsureLoaded();
            if (_entries.Remove(key)) Persist();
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
                            TimeSpan.FromTicks(e.PositionTicks), TimeSpan.FromTicks(e.DurationTicks), e.LastPlayed));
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
    }
}
