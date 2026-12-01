using System.Text.Json;

namespace Marquee.Core.Identity;

/// <summary>What Cinemeta says a release is.</summary>
public sealed record CinemetaMatch(string Id, string Type, string Name, int? Year, string? EpisodeTitle, string? Synopsis);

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
                File.WriteAllText(tmp, JsonSerializer.Serialize(entries));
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
            var loaded = File.Exists(path)
                ? JsonSerializer.Deserialize<Dictionary<string, Entry?>>(File.ReadAllText(path)) ?? []
                : [];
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
