using System.Diagnostics.CodeAnalysis;

namespace Marquee.Core.Subtitles;

/// <summary>
/// The decoded picture-subtitle events, by cue id: filled on the pump thread, read on the UI thread, under its own lock.
/// Size-capped; over the cap it drops whole events in a fixed order (see <see cref="Put"/>).
/// </summary>
public sealed class ImageStore
{
    public const long DefaultCapBytes = 64L * 1024 * 1024;

    private readonly object _gate = new();
    private readonly Action<string>? _log;
    private readonly Dictionary<long, PictureEvent> _events = [];
    // Every start ever put per track (events and clears, dropped events too), to find an open event's successor.
    private readonly Dictionary<int, SortedSet<TimeSpan>> _starts = [];
    private TimeSpan _playhead;
    private int? _presented;
    private long _bytes;

    public ImageStore(long capBytes = DefaultCapBytes, Action<string>? log = null)
    {
        CapBytes = capBytes;
        _log = log;
    }

    public long CapBytes { get; }

    public long Bytes { get { lock (_gate) return _bytes; } }

    public int Count { get { lock (_gate) return _events.Count; } }

    /// <summary>
    /// Raised after the lock is released, only when images were added. Each handler is called on its own: one that throws is
    /// logged and skipped, and the handlers after it still get the event.
    /// </summary>
    public event Action<long>? ImagesArrived;

    /// <summary>
    /// Stores <paramref name="picture"/> under <paramref name="id"/> (times on the 0-based cue timeline). A clear only records
    /// its start; a present id changes nothing; an event bigger than the cap is not stored. Over the cap, drops events (never
    /// the one being put): tier 1 ended ones (smallest end first), tier 2 not-ended ones on tracks other than the presented
    /// one (largest start first), tier 3 the presented track's (largest start first).
    /// </summary>
    public void Put(long id, PictureEvent picture)
    {
        List<string>? messages = null;
        var added = false;
        lock (_gate)
        {
            if (!_starts.TryGetValue(picture.StreamIndex, out var starts))
                _starts[picture.StreamIndex] = starts = [];
            starts.Add(picture.Start);

            if (picture.IsClear || _events.ContainsKey(id)) return;

            var size = picture.SizeBytes;
            if (size > CapBytes)
            {
                (messages = []).Add($"picture store: event {id} (stream {picture.StreamIndex}, {picture.Start.TotalSeconds:0.###} s) " +
                    $"is {size} bytes, over the cap of {Megabytes(CapBytes)} MB: not stored");
            }
            else
            {
                _events[id] = picture;
                _bytes += size;
                added = true;
                while (_bytes > CapBytes && PickVictim(id) is { } victim)
                {
                    var dropped = _events[victim];
                    _events.Remove(victim);
                    _bytes -= dropped.SizeBytes;
                    if (dropped.Start > _playhead)
                        (messages ??= []).Add($"picture store: dropped event {victim} (stream {dropped.StreamIndex}, " +
                            $"{dropped.Start.TotalSeconds:0.###} s) ahead of the playhead to stay within {Megabytes(CapBytes)} MB");
                }
            }
        }

        // Outside the lock: a handler (or the log) may call back into the store from any thread.
        if (messages is not null && _log is not null)
            foreach (var m in messages) _log(m);
        if (added && ImagesArrived is { } handlers)
            foreach (Action<long> handler in handlers.GetInvocationList())
            {
                try
                {
                    handler(id);
                }
                catch (Exception ex)
                {
                    _log?.Invoke(
                        $"picture store: an ImagesArrived handler failed for event {id}: {ex.GetType().Name}: {ex.Message}");
                }
            }
    }

    public bool TryGet(long id, [NotNullWhen(true)] out PictureEvent? picture)
    {
        lock (_gate) return _events.TryGetValue(id, out picture);
    }

    public void SetPlayhead(TimeSpan position)
    {
        lock (_gate) _playhead = position;
    }

    public void SetPresented(int? streamIndex)
    {
        lock (_gate) _presented = streamIndex;
    }

    private static string Megabytes(long bytes) => (bytes / (1024.0 * 1024)).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    // Called under the lock.
    private long? PickVictim(long excludeId)
    {
        long? ended = null, other = null, presented = null;
        TimeSpan endedEnd = default, otherStart = default, presentedStart = default;
        foreach (var (id, e) in _events)
        {
            if (id == excludeId) continue;
            var end = EndOf(e);
            if (end <= _playhead)
            {
                if (ended is null || end < endedEnd) { ended = id; endedEnd = end; }
            }
            else if (e.StreamIndex != _presented)
            {
                if (other is null || e.Start > otherStart) { other = id; otherStart = e.Start; }
            }
            else if (presented is null || e.Start > presentedStart) { presented = id; presentedStart = e.Start; }
        }
        return ended ?? other ?? presented;
    }

    private TimeSpan EndOf(PictureEvent e)
    {
        if (e.Duration is { } d) return e.Start + d;
        var end = e.Start + SubtitleCue.MaxOpenPictureDuration;
        if (_starts.TryGetValue(e.StreamIndex, out var starts))
            foreach (var next in starts.GetViewBetween(e.Start + TimeSpan.FromTicks(1), TimeSpan.MaxValue))
            {
                if (next < end) end = next;
                break;
            }
        return end;
    }
}
