using System.Globalization;
using Marquee.Core.Tracks;

namespace Marquee.Core.Sync;

/// <summary>
/// The key a subtitle track's offset is kept under (spec B1): <c>stream:&lt;index&gt;</c> for an embedded track,
/// <c>file:&lt;file name&gt;</c> for a subtitle file (the bare name: titles and file names stay, as in logs).
/// </summary>
public static class SubtitleOffsetKey
{
    private const string FilePrefix = "file:", StreamPrefix = "stream:";

    /// <summary>
    /// The track's key. <paramref name="fileName"/> is the subtitle file's name, required for a file track (never a
    /// <c>stream:</c> key, which would give a file the built-in −1 s floor) and ignored for an embedded one. Only its bare
    /// name is kept: a path given by mistake never reaches the resume store.
    /// </summary>
    public static string For(SubtitleTrack track, string? fileName)
    {
        ArgumentNullException.ThrowIfNull(track);
        if (!track.IsFile) return StreamPrefix + track.StreamIndex.ToString(CultureInfo.InvariantCulture);
        var name = Path.GetFileName(fileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(name, nameof(fileName));
        return FilePrefix + name;
    }

    /// <summary>Whether the key names a subtitle file (its bounds are ±30 s), not an embedded track (−1 s … +30 s).</summary>
    public static bool IsFile(string key) => key.StartsWith(FilePrefix, StringComparison.Ordinal);
}

/// <summary>
/// The subtitle offsets of one item, per track key (ruling 14: each track its own): the value <b>wanted</b> (keys, menu,
/// driver, the store) and the value <b>applied</b> (re-timed on the track). The settle re-times every key in
/// <see cref="Unapplied"/>, whichever track is shown by then. Values are whole steps within the key's bounds
/// (<see cref="SyncOffsets.SetSubtitle"/>). Not thread-safe: the UI thread's.
/// </summary>
public sealed class SubtitleOffsetBook
{
    private readonly Dictionary<string, TimeSpan> _wanted = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TimeSpan> _applied = new(StringComparer.Ordinal);
    // The keys changed this session (a step or a set), whose value wins over a late key's stored one.
    private readonly HashSet<string> _changed = new(StringComparer.Ordinal);

    /// <summary>The track's wanted offset (0 when none).</summary>
    public TimeSpan Wanted(string key) => _wanted.GetValueOrDefault(key);

    /// <summary>One step of the track's offset, within its kind's bounds (<see cref="SubtitleOffsetKey.IsFile"/>).</summary>
    public OffsetStep Step(string key, SyncMove move)
    {
        var step = SyncOffsets.Subtitle(Wanted(key), move, SubtitleOffsetKey.IsFile(key));
        Change(key, step.Value);
        return step;
    }

    /// <summary>Sets the track's offset (a driver's value): rounded to the step, then clamped to its kind's bounds.</summary>
    public OffsetStep Set(string key, TimeSpan wanted)
    {
        var step = SyncOffsets.SetSubtitle(wanted, SubtitleOffsetKey.IsFile(key));
        Change(key, step.Value);
        return step;
    }

    /// <summary>The keys whose wanted value isn't the applied one (applied is 0 until marked), in ordinal order.</summary>
    public IReadOnlyList<string> Unapplied =>
        [.. _wanted.Keys.Union(_applied.Keys).Where(k => Wanted(k) != _applied.GetValueOrDefault(k)).Order(StringComparer.Ordinal)];

    /// <summary>The track was re-timed to <paramref name="value"/>.</summary>
    public void MarkApplied(string key, TimeSpan value) => _applied[key] = value;

    /// <summary>
    /// A new pipeline for the same item (a Retry): nothing on it is re-timed yet, so every applied value goes back to 0 and
    /// each non-zero wanted value is unapplied again. The wanted values, and which of them are this session's changes, stay.
    /// </summary>
    public void Reopened() => _applied.Clear();

    /// <summary>
    /// Takes the stored values (the resume entry's, at open) as wanted: each rounded and clamped for its kind, as a
    /// hand-edited or older file may hold anything. They are not changes of this session, and they are unapplied until
    /// re-timed.
    /// </summary>
    public void Load(IReadOnlyDictionary<string, TimeSpan> stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        foreach (var (key, value) in stored) _wanted[key] = Stored(key, value);
    }

    /// <summary>
    /// A resume key that arrived late (spec B1): a track changed this session keeps its value, every other one takes its
    /// stored value (rounded and clamped, as <see cref="Load"/>). Returns the changed tracks' values, to save under the key;
    /// a 0 among them removes a stored value.
    /// </summary>
    public IReadOnlyDictionary<string, TimeSpan> MergeLate(IReadOnlyDictionary<string, TimeSpan> stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        foreach (var (key, value) in stored)
            if (!_changed.Contains(key)) _wanted[key] = Stored(key, value);
        return _changed.ToDictionary(key => key, Wanted, StringComparer.Ordinal);
    }

    /// <summary>The wanted values that aren't 0: what a Retry carries and what is saved.</summary>
    public IReadOnlyDictionary<string, TimeSpan> NonZero() =>
        _wanted.Where(e => e.Value != TimeSpan.Zero).ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);

    private void Change(string key, TimeSpan value)
    {
        _wanted[key] = value;
        _changed.Add(key);
    }

    private static TimeSpan Stored(string key, TimeSpan value) => SyncOffsets.SetSubtitle(value, SubtitleOffsetKey.IsFile(key)).Value;
}
