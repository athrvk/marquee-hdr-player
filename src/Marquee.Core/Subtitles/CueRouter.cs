using Marquee.Core.Tracks;

namespace Marquee.Core.Subtitles;

/// <summary>
/// Decides which subtitle text is on screen. Every text track's cues enter and exit (all of them are app-presented); this
/// shows the presented track's active cues (entered, not yet exited), or nothing (Off): joined with <c>\n</c>, oldest
/// first, at most 2 lines on screen. The newest cues win: whole cues are taken newest first while the total stays within 2
/// lines (the newest always shows), and a cue is never cut in half. An exit removes only that cue, so a nested cue's exit
/// leaves the outer one on screen, and an exited cue never comes back unless it enters again (Windows re-enters cues after
/// a backward seek; a re-entered cue counts as newly entered). A cue that came without a duration is entered with
/// <c>replacedByNext</c> (see <see cref="SubtitleCue.MaxOpenDuration"/>): the next cue on its track replaces it on screen
/// instead of joining it.
/// <para>
/// Not thread-safe: use it from one thread, the UI thread (marshal <c>CueEntered</c>/<c>CueExited</c> there first).
/// <see cref="TextChanged"/> is raised on that thread, only when the text changes. <see cref="TrackOrdinal"/> reads only
/// immutable state and is safe from any thread.
/// </para>
/// </summary>
public sealed class CueRouter
{
    /// <summary>The most lines on screen at once.</summary>
    private const int MaxLines = 2;

    private readonly Dictionary<int, int> _ordinals = [];

    // Per track: the entered cues that have not exited yet, in entry order (whether or not the track is presented).
    private readonly Dictionary<int, List<ActiveCue>> _active = [];
    private int? _presented;

    private sealed record ActiveCue(string Id, string Text, int Lines, bool ReplacedByNext);

    /// <param name="tracks">The text subtitle tracks, in the order their timed metadata tracks were added.</param>
    public CueRouter(IReadOnlyList<SubtitleTrack> tracks)
    {
        for (int i = 0; i < tracks.Count; i++) _ordinals.Add(tracks[i].StreamIndex, i);
    }

    /// <summary>The text on screen changed: the new text (lines separated by <c>\n</c>), or null for none.</summary>
    public event Action<string?>? TextChanged;

    /// <summary>The text on screen, or null.</summary>
    public string? Text { get; private set; }

    /// <summary>The presented track's stream index, or null when subtitles are off.</summary>
    public int? Presented => _presented;

    /// <summary>The track's position in the list given at construction. Throws <see cref="ArgumentException"/> for any other stream.</summary>
    public int TrackOrdinal(int streamIndex) =>
        _ordinals.TryGetValue(streamIndex, out int i)
            ? i
            : throw new ArgumentException($"stream {streamIndex} is not a text subtitle track of this source", nameof(streamIndex));

    public bool IsPresented(int streamIndex) => _presented == streamIndex;

    /// <summary>
    /// Presents a track (its active cues, if any are showing, appear at once), or turns subtitles off (null). Throws
    /// <see cref="ArgumentException"/> for a stream that isn't one of the tracks.
    /// </summary>
    public void Show(int? streamIndex)
    {
        if (streamIndex is { } s) TrackOrdinal(s);
        if (_presented == streamIndex) return;
        _presented = streamIndex;
        SetText(streamIndex is { } shown ? Compose(shown) : null);
    }

    /// <summary>
    /// A cue entered (its start was reached). <paramref name="replacedByNext"/>: it came without a duration, so the next cue on
    /// its track replaces it on screen (it is dropped when that cue enters).
    /// </summary>
    public void Enter(int streamIndex, string id, string text, bool replacedByNext = false)
    {
        if (!_ordinals.ContainsKey(streamIndex)) return;
        if (!_active.TryGetValue(streamIndex, out var cues)) _active[streamIndex] = cues = [];
        cues.RemoveAll(c => c.Id == id || c.ReplacedByNext);
        cues.Add(new ActiveCue(id, text, text.Count(ch => ch == '\n') + 1, replacedByNext));
        if (_presented == streamIndex) SetText(Compose(streamIndex));
    }

    /// <summary>A cue exited (its end was reached). Ignored unless it is one of its track's active cues.</summary>
    public void Exit(int streamIndex, string id)
    {
        if (!_active.TryGetValue(streamIndex, out var cues) || cues.RemoveAll(c => c.Id == id) == 0) return;
        if (_presented == streamIndex) SetText(Compose(streamIndex));
    }

    /// <summary>
    /// A seek landed: forgets every track's active cues and blanks the line, so no stale cue stays on screen. The presented
    /// track stays. Media Foundation re-enters the cues that are active at the new position, and those show again; a late
    /// exit of a forgotten cue is ignored.
    /// </summary>
    public void ClearCurrent()
    {
        _active.Clear();
        SetText(null);
    }

    /// <summary>
    /// A cue that started before the 0-based origin: shown from 0 for what is left of it, or null (dropped) when it ended by 0.
    /// Any other cue is returned as it is.
    /// </summary>
    public static SubtitleCue? ClampToOrigin(SubtitleCue cue)
    {
        if (cue.Start >= TimeSpan.Zero) return cue;
        var end = cue.Start + cue.Duration;
        return end > TimeSpan.Zero ? cue with { Start = TimeSpan.Zero, Duration = end } : null;
    }

    /// <summary>The track's active cues, newest first while they fit in <see cref="MaxLines"/> lines, shown oldest first.</summary>
    private string? Compose(int streamIndex)
    {
        if (!_active.TryGetValue(streamIndex, out var cues) || cues.Count == 0) return null;
        int first = cues.Count - 1, lines = cues[first].Lines;
        while (first > 0 && lines + cues[first - 1].Lines <= MaxLines) lines += cues[--first].Lines;
        return string.Join('\n', cues.Skip(first).Select(c => c.Text));
    }

    private void SetText(string? text)
    {
        if (string.Equals(Text, text, StringComparison.Ordinal)) return;
        Text = text;
        TextChanged?.Invoke(text);
    }
}
