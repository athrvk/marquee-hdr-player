using System.Text.Json;

namespace Marquee.Core.Identity;

/// <summary>
/// What Cinemeta says a release is. <see cref="EpisodeTitle"/> is the current episode's name;
/// <see cref="EpisodeNames"/> holds every named episode of a series, keyed "S{season}E{episode}" (null for a film).
/// </summary>
public sealed record CinemetaMatch(
    string Id, string Type, string Name, int? Year, string? EpisodeTitle, string? Synopsis,
    IReadOnlyDictionary<string, string>? EpisodeNames = null)
{
    /// <summary>The name of the given episode, or null when unknown.</summary>
    public string? EpisodeName(int season, int episode) =>
        EpisodeNames is not null && EpisodeNames.TryGetValue($"S{season}E{episode}", out var n) ? n : null;
}

/// <summary>
/// A small JSON file of Cinemeta answers: an answer (a match, or "no match") stays fresh for <see cref="AnswerLife"/>,
/// a failure for <see cref="FailureLife"/>. A corrupt or unreadable file is an empty cache. Never throws.
/// </summary>
public sealed class CinemetaCache(string path, TimeProvider clock, Action<string>? log = null)
{
    public static readonly TimeSpan AnswerLife = TimeSpan.FromDays(30);
    public static readonly TimeSpan FailureLife = TimeSpan.FromHours(1);

    private sealed class Entry
    {
        public bool Failure { get; set; }
        public long At { get; set; }
        public CinemetaMatch? Match { get; set; }
    }

    /// <summary>The on-disk format version; a file with any other version (or none) is an empty cache.</summary>
    private const int FormatVersion = 2;

    private sealed class FileModel
    {
        public int Version { get; set; }
        public Dictionary<string, Entry?>? Entries { get; set; }
    }

    private readonly object _gate = new();
    private Dictionary<string, Entry>? _entries;

    /// <summary>True when <paramref name="key"/> has a fresh entry; a fresh "no match" answer gives a null match.</summary>
    public bool TryGet(string key, out CinemetaMatch? match)
    {
        match = null;
        try
        {
            lock (_gate)
            {
                var entries = Load();
                if (!entries.TryGetValue(key, out var e) || IsExpired(e)) return false;
                match = e.Failure ? null : e.Match;
                return true;
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"cinemeta cache read: {ex.GetType().Name}");
            return false;
        }
    }

    /// <summary>Stores an answer (null = Cinemeta has no match) for 30 days.</summary>
    public void PutAnswer(string key, CinemetaMatch? match) => Put(key, new Entry { Match = match });

    /// <summary>Stores a failure for one hour.</summary>
    public void PutFailure(string key) => Put(key, new Entry { Failure = true });

    private void Put(string key, Entry entry)
    {
        try
        {
            lock (_gate)
            {
                var entries = Load();
                foreach (var stale in entries.Where(kv => IsExpired(kv.Value)).Select(kv => kv.Key).ToList())
                    entries.Remove(stale);
                entry.At = clock.GetUtcNow().ToUnixTimeSeconds();
                entries[key] = entry;
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(
                    new FileModel { Version = FormatVersion, Entries = entries.ToDictionary(kv => kv.Key, kv => (Entry?)kv.Value) }));
                File.Move(tmp, path, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"cinemeta cache write: {ex.GetType().Name}");
        }
    }

    private bool IsExpired(Entry e)
    {
        var age = clock.GetUtcNow() - DateTimeOffset.FromUnixTimeSeconds(e.At);
        return age >= (e.Failure ? FailureLife : AnswerLife);
    }

    private Dictionary<string, Entry> Load()
    {
        if (_entries is not null) return _entries;
        try
        {
            // A file without Version 2 (v0.5.0's bare dictionary included) is an empty cache, overwritten on the next put.
            var file = File.Exists(path) ? JsonSerializer.Deserialize<FileModel>(File.ReadAllText(path)) : null;
            var loaded = file is { Version: FormatVersion, Entries: not null } ? file.Entries : [];
            // A null entry is malformed: drop it so it never blocks a write.
            _entries = loaded.Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => kv.Value!);
        }
        catch (Exception ex)
        {
            log?.Invoke($"cinemeta cache ignored: {ex.GetType().Name}");
            _entries = [];
        }

        return _entries;
    }
}
