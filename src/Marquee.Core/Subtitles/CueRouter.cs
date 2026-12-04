using Marquee.Core.Tracks;

namespace Marquee.Core.Subtitles;

/// <summary>The picture on screen: a picture track's event, named by its <see cref="SubtitleCue.PictureId"/>.</summary>
public readonly record struct ShownPicture(int StreamIndex, long PictureId);

/// <summary>What <see cref="CueRouter.EnterPicture"/> did with a picture cue (see the <see cref="CueRouter"/> class notes).</summary>
public enum PictureEntry
{
    /// <summary>It entered as usual.</summary>
    Entered,

    /// <summary>Skipped: read before a seek that landed past the read position.</summary>
    SkippedPastRead,

    /// <summary>Skipped: a suspect, an event skipped before whose end was never read.</summary>
    SkippedEndUnread,

    /// <summary>Dropped: its id is of an older offset epoch than its track's (a cue a re-time removed or is replacing).</summary>
    StaleEpoch,
}

/// <summary>
/// Decides which subtitle is on screen: the presented track's text (<see cref="Text"/>) or picture (<see cref="Picture"/>), or
/// nothing (Off). Every track's cues enter and exit (all of them are app-presented), whether or not the track is presented. A
/// track only ever gets one kind of cue, so one of <see cref="Text"/> and <see cref="Picture"/> is always null.
/// <para>
/// <b>Text cues</b> (<see cref="Enter"/>): the presented track's active cues (entered, not yet exited), joined with <c>\n</c>,
/// oldest first, at most 2 lines on screen. The newest cues win: whole cues are taken newest first while the total stays within
/// 2 lines (the newest always shows), and a cue is never cut in half. An exit removes only that cue, so a nested cue's exit
/// leaves the outer one on screen, and an exited cue never comes back unless it enters again (Windows re-enters cues after a
/// backward seek; a re-entered cue counts as newly entered). A cue that came without a duration is entered with
/// <c>replacedByNext</c> (see <see cref="SubtitleCue.MaxOpenDuration"/>): the next cue on its track replaces it on screen
/// instead of joining it.
/// </para>
/// <para>
/// <b>Picture cues</b> (<see cref="EnterPicture"/>): of the track's active picture cues, the one with the latest start wins
/// (Media Foundation can re-enter cues out of order after a seek, so entry order could leave an old image up). On equal starts
/// the higher <see cref="SubtitleCue.PictureId"/> wins, never the one entered last: ids follow read order, and Media
/// Foundation's enter order at equal times is unspecified. (Picture cues are still clamped to the origin, so M8's case, an event and its clear both
/// at the origin, can still tie; the higher picture id breaks it, and the clear, read later, has the higher id.) A winning clear shows nothing.
/// Entering a cue drops the same id and every open-ended cue with an earlier start; an open-ended cue that enters with an
/// earlier start than an active cue is dropped at once. An event replaces the previous one, never joins it.
/// </para>
/// <para>
/// <b>A landing past what was read</b> (<see cref="ClearCurrent(TimeSpan, TimeSpan?)"/>, M8): a PGS event read before a seek
/// is open-ended (its clear is a cue of its own), and when the seek lands past the read position its clear may lie in the
/// unread gap. Media Foundation re-enters the event there (its window covers the landing), so it would stay up until the
/// track's next event. Until the next landing (or <see cref="ClearCurrent()"/>, <see cref="DisarmSkip"/>), an open-ended
/// event (not a clear) that starts at or before the read position is then skipped: a missed line instead of a stale one. The
/// last event read starts at the read position (a PGS event starts at its packet's time), and its clear is unread; an event
/// whose clear was read is harmless to skip, as that clear starts later and wins. Clears, timed events, text cues and events
/// after the read position enter as usual.
/// </para>
/// <para>
/// <b>Suspects</b> (<see cref="NotePictureAdded"/>): a skipped event stays on Media Foundation's track with its 60 s window and
/// re-enters on later landings, which may arm nothing (no subtitle packet was read before them, or they land within what was
/// read). So when the rule above skips an event and no picture cue on its track with a start in (its start, the landing] has
/// been added, its end lies in a gap that was never read: it becomes a suspect until such a cue is added (a later read of the
/// gap, say after a seek back), which resolves it. A suspect is skipped (<see cref="PictureEntry.SkippedEndUnread"/>) only
/// when a later seek's landing re-enters it, that is when it starts before the latest landing; never when playback reaches
/// it (it starts at or after the latest landing, or there was none), since that generation reads from at or before its start,
/// so what ends it is already on the track or read ahead of playback. With a cue in that span already added its successor
/// is known: it is skipped this once, no suspect.
/// Suspects and the added starts live as long as the router (replace and Retry build a new one); a landing never clears
/// them. With no suspect, nothing changes. A suspect is its event, keyed by (track, picture id), not by its cue id: a
/// re-time re-adds every cue under a new id, and the suspect must stay one.
/// </para>
/// <para>
/// <b>Subtitle offsets and epochs</b> (M9, spec B2 and B4). Each track has an offset Δs and an offset epoch
/// (<see cref="SetTrackTiming"/>, set by the UI step of a re-time, which also clears the track with <see cref="ClearTrack"/>).
/// <see cref="Enter"/>, <see cref="EnterPicture"/> and <see cref="Exit"/> drop a cue whose id is of an older epoch than its
/// track's (an id that doesn't parse counts as epoch 0): a cue the re-time removed may still enter once, and its removal
/// raises its exit. Cue starts, as the ids carry them, are in <b>content time</b> (before Δs), and so are the landings and
/// the read position (the demuxer reads from the video landing whatever Δs is). So the arm (landing past the read position),
/// the skip (<c>start &lt;= R</c>) and a suspect's span (start, landing] compare content times. Only a suspect's re-entry
/// asks what Media Foundation did, on its clock: <c>start + Δs &lt; latest landing</c>. A switch never re-times: each track
/// keeps its own Δs and epoch.
/// </para>
/// <para>
/// Not thread-safe: use it from one thread, the UI thread (marshal <c>CueEntered</c>/<c>CueExited</c> there first).
/// <see cref="TextChanged"/>, <see cref="PictureChanged"/> and <see cref="PresentedChanged"/> are raised on that thread, only
/// on a change, after every property already has its new value. <see cref="TrackOrdinal"/> reads only immutable state and
/// is safe from any thread.
/// </para>
/// </summary>
public sealed class CueRouter
{
    /// <summary>The most lines on screen at once.</summary>
    private const int MaxLines = 2;

    private readonly Dictionary<int, int> _ordinals = [];

    // Per track: the entered text cues that have not exited yet, in entry order (whether or not the track is presented).
    private readonly Dictionary<int, List<ActiveCue>> _active = [];
    // Per track: the entered picture cues that have not exited yet (and were not dropped), in entry order.
    private readonly Dictionary<int, List<ActivePicture>> _pictures = [];
    private int? _presented;
    // Armed by a landing past the read position: open-ended events that start at or before this are skipped (see the class notes).
    private TimeSpan? _skipReadBefore;
    // The landing that armed it.
    private TimeSpan _skipLanding;
    // The latest landing, armed or not (null before the first): a suspect that starts before it is a re-entry, skipped.
    private TimeSpan? _latestLanding;
    // Per track: the start of every picture cue added to its timed track. The source raises each cue once, so this is bounded
    // by the track's cues (a few thousand for a feature).
    private readonly Dictionary<int, SortedSet<TimeSpan>> _added = [];
    // Events skipped by a landing past the read position whose end was never read, by (track, picture id) (see the class notes).
    private readonly Dictionary<(int Stream, long PictureId), Suspect> _suspects = [];
    // Per track: its offset epoch and its offset Δs (see the class notes); absent means 0 and zero.
    private readonly Dictionary<int, int> _epochs = [];
    private readonly Dictionary<int, TimeSpan> _offsets = [];

    private sealed record ActiveCue(string Id, string Text, int Lines, bool ReplacedByNext);

    private sealed record ActivePicture(string Id, TimeSpan Start, long PictureId, bool IsClear, bool OpenEnded);

    private sealed record Suspect(TimeSpan Start, TimeSpan Landing);

    /// <param name="tracks">The subtitle tracks, in the order their timed metadata tracks were added.</param>
    public CueRouter(IReadOnlyList<SubtitleTrack> tracks)
    {
        for (int i = 0; i < tracks.Count; i++) _ordinals.Add(tracks[i].StreamIndex, i);
    }

    /// <summary>The text on screen changed: the new text (lines separated by <c>\n</c>), or null for none.</summary>
    public event Action<string?>? TextChanged;

    /// <summary>The picture on screen changed: the new one, or null for none.</summary>
    public event Action<ShownPicture?>? PictureChanged;

    /// <summary>The presented track changed (raised by <see cref="Show"/>): its stream index, or null when subtitles are off.</summary>
    public event Action<int?>? PresentedChanged;

    /// <summary>The text on screen, or null.</summary>
    public string? Text { get; private set; }

    /// <summary>The picture on screen, or null.</summary>
    public ShownPicture? Picture { get; private set; }

    /// <summary>The presented track's stream index, or null when subtitles are off.</summary>
    public int? Presented => _presented;

    /// <summary>The track's position in the list given at construction. Throws <see cref="ArgumentException"/> for any other stream.</summary>
    public int TrackOrdinal(int streamIndex) =>
        _ordinals.TryGetValue(streamIndex, out int i)
            ? i
            : throw new ArgumentException($"stream {streamIndex} is not a subtitle track of this source", nameof(streamIndex));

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
        if (streamIndex is { } shown) Update(Compose(shown), Winner(shown), presentedChanged: true);
        else Update(null, null, presentedChanged: true);
    }

    /// <summary>
    /// A text cue entered (its start was reached). <paramref name="replacedByNext"/>: it came without a duration, so the next
    /// cue on its track replaces it on screen (it is dropped when that cue enters).
    /// </summary>
    public void Enter(int streamIndex, string id, string text, bool replacedByNext = false)
    {
        if (!_ordinals.ContainsKey(streamIndex) || IsStale(streamIndex, id)) return;
        if (!_active.TryGetValue(streamIndex, out var cues)) _active[streamIndex] = cues = [];
        cues.RemoveAll(c => c.Id == id || c.ReplacedByNext);
        cues.Add(new ActiveCue(id, text, text.Count(ch => ch == '\n') + 1, replacedByNext));
        if (_presented == streamIndex) Update(Compose(streamIndex), Picture);
    }

    /// <summary>
    /// A picture cue entered (its start was reached): event <paramref name="pictureId"/>, or a <paramref name="clear"/>.
    /// <paramref name="replacedByNext"/>: it came without a duration (open-ended), so a cue with a later start replaces it (it
    /// is dropped when that cue enters, and dropped at once when one is already active). A skipped cue changes nothing; the
    /// result says whether and why it was skipped (see the class notes). <paramref name="start"/> is the id's content start.
    /// </summary>
    public PictureEntry EnterPicture(int streamIndex, string id, TimeSpan start, long pictureId, bool clear, bool replacedByNext)
    {
        if (!_ordinals.ContainsKey(streamIndex)) return PictureEntry.Entered;
        if (IsStale(streamIndex, id)) return PictureEntry.StaleEpoch;
        // The re-entry test is on Media Foundation's clock: the cue entered at start + Δs.
        var suspect = (streamIndex, pictureId);
        if (_suspects.ContainsKey(suspect) && _latestLanding is { } landed && start + OffsetOf(streamIndex) < landed)
            return PictureEntry.SkippedEndUnread;
        if (!clear && replacedByNext && ReadBeforeTheSeek(start))
        {
            if (!AddedAfter(streamIndex, start, _skipLanding)) _suspects[suspect] = new Suspect(start, _skipLanding);
            return PictureEntry.SkippedPastRead;
        }
        if (!_pictures.TryGetValue(streamIndex, out var cues)) _pictures[streamIndex] = cues = [];
        cues.RemoveAll(c => c.Id == id || (c.OpenEnded && c.Start < start));
        if (!(replacedByNext && cues.Any(c => c.Start > start)))
            cues.Add(new ActivePicture(id, start, pictureId, clear, replacedByNext));
        if (_presented == streamIndex) Update(Text, Winner(streamIndex));
        return PictureEntry.Entered;
    }

    /// <summary>
    /// A picture cue (an event or a clear) starting at <paramref name="start"/> (content time) was added to the track's timed
    /// track: it resolves the track's suspects whose span (start, landing] holds it (see the class notes).
    /// </summary>
    public void NotePictureAdded(int streamIndex, TimeSpan start)
    {
        if (!_ordinals.ContainsKey(streamIndex)) return;
        if (!_added.TryGetValue(streamIndex, out var starts)) _added[streamIndex] = starts = [];
        starts.Add(start);
        if (_suspects.Count == 0) return;
        foreach (var (key, suspect) in _suspects.ToList())
            if (key.Stream == streamIndex && suspect.Start < start && start <= suspect.Landing) _suspects.Remove(key);
    }

    /// <summary>
    /// A cue (text or picture) exited (its end was reached, or it was removed). Ignored unless it is one of its track's active
    /// cues, and for an id of an older epoch than its track's.
    /// </summary>
    public void Exit(int streamIndex, string id)
    {
        if (IsStale(streamIndex, id)) return;
        bool removed = _active.TryGetValue(streamIndex, out var texts) && texts.RemoveAll(c => c.Id == id) > 0;
        removed |= _pictures.TryGetValue(streamIndex, out var pictures) && pictures.RemoveAll(c => c.Id == id) > 0;
        if (removed && _presented == streamIndex) Update(Compose(streamIndex), Winner(streamIndex));
    }

    /// <summary>
    /// A seek landed at <paramref name="landing"/>: <see cref="ClearCurrent()"/>, then, when the landing is past
    /// <paramref name="readPosition"/>, the skip for this landing is armed (see the class notes). The landing is also the
    /// latest one, which tells a suspect's re-entry from its playback entry. Both are on the 0-based timeline, unshifted by any
    /// subtitle offset: content time, as the cue ids' starts. <paramref name="readPosition"/> is the latest subtitle packet
    /// time read before the seek (<see cref="Playback.MarqueeSource.SeekLanded"/>), or null when none was: nothing is skipped
    /// then.
    /// </summary>
    public void ClearCurrent(TimeSpan landing, TimeSpan? readPosition)
    {
        ClearCurrent();
        _latestLanding = landing;
        if (readPosition is { } read && landing > read) (_skipReadBefore, _skipLanding) = (read, landing);
    }

    /// <summary>
    /// A seek landed: forgets every track's active cues and blanks the screen (text and picture), so no stale cue stays on
    /// screen. The presented track stays. Media Foundation re-enters the cues that are active at the new position, and those
    /// show again; a late exit of a forgotten cue is ignored. Disarms the skip of an earlier landing past the read position.
    /// </summary>
    public void ClearCurrent()
    {
        DisarmSkip();
        _active.Clear();
        _pictures.Clear();
        Update(null, null);
    }

    /// <summary>
    /// Disarms the skip of a landing past the read position (see the class notes) without clearing anything: for a seek that
    /// failed, which has no landing to judge.
    /// </summary>
    public void DisarmSkip() => _skipReadBefore = null;

    /// <summary>
    /// A re-time of the track began (its UI step, before the first cue is removed): records its new
    /// <paramref name="epoch"/> and offset <paramref name="offset"/>, then <see cref="ClearTrack"/>. From now on the track's
    /// cues of older epochs are dropped. An offset change is not a landing: the skip, the latest landing and the suspects stay.
    /// A stream that isn't one of the tracks is ignored.
    /// </summary>
    public void SetTrackTiming(int streamIndex, int epoch, TimeSpan offset)
    {
        if (!_ordinals.ContainsKey(streamIndex)) return;
        _epochs[streamIndex] = epoch;
        _offsets[streamIndex] = offset;
        ClearTrack(streamIndex);
    }

    /// <summary>
    /// Forgets the track's active text and pictures only (the screen blanks when it is presented). Unlike
    /// <see cref="ClearCurrent()"/>, other tracks, the skip, the latest landing and the suspects are untouched.
    /// </summary>
    public void ClearTrack(int streamIndex)
    {
        bool had = _active.Remove(streamIndex) | _pictures.Remove(streamIndex);
        if (had && _presented == streamIndex) Update(null, null);
    }

    /// <summary>The track's offset Δs (zero before any re-time, and for a stream that isn't a track).</summary>
    public TimeSpan OffsetOf(int streamIndex) => _offsets.GetValueOrDefault(streamIndex);

    /// <summary>Whether <paramref name="id"/> is of an older epoch than its track's (an id that doesn't parse is epoch 0).</summary>
    private bool IsStale(int streamIndex, string id) =>
        _epochs.TryGetValue(streamIndex, out int epoch) && epoch > 0 && (CueId.Parse(id)?.Epoch ?? 0) < epoch;

    /// <summary>
    /// Whether a picture cue starting at <paramref name="start"/> was read before a seek that landed past the read position
    /// (the one place this boundary is decided).
    /// </summary>
    private bool ReadBeforeTheSeek(TimeSpan start) => _skipReadBefore is { } read && start <= read;

    /// <summary>Whether a picture cue on the track with a start in (<paramref name="start"/>, <paramref name="landing"/>] was added.</summary>
    private bool AddedAfter(int streamIndex, TimeSpan start, TimeSpan landing) =>
        landing > start && _added.TryGetValue(streamIndex, out var starts)
        && starts.GetViewBetween(start + TimeSpan.FromTicks(1), landing).Count > 0;

    /// <summary>The track's active text cues, newest first while they fit in <see cref="MaxLines"/> lines, shown oldest first.</summary>
    private string? Compose(int streamIndex)
    {
        if (!_active.TryGetValue(streamIndex, out var cues) || cues.Count == 0) return null;
        int first = cues.Count - 1, lines = cues[first].Lines;
        while (first > 0 && lines + cues[first - 1].Lines <= MaxLines) lines += cues[--first].Lines;
        return string.Join('\n', cues.Skip(first).Select(c => c.Text));
    }

    /// <summary>
    /// The track's active picture cue with the latest start (the higher picture id on a tie), or null when that is a clear.
    /// </summary>
    private ShownPicture? Winner(int streamIndex)
    {
        if (!_pictures.TryGetValue(streamIndex, out var cues) || cues.Count == 0) return null;
        var winner = cues[0];
        foreach (var c in cues)
            if (c.Start > winner.Start || (c.Start == winner.Start && c.PictureId > winner.PictureId)) winner = c;
        return winner.IsClear ? null : new ShownPicture(streamIndex, winner.PictureId);
    }

    /// <summary>Sets the text and the picture, then raises the events for what changed.</summary>
    private void Update(string? text, ShownPicture? picture, bool presentedChanged = false)
    {
        bool textChanged = !string.Equals(Text, text, StringComparison.Ordinal);
        bool pictureChanged = Picture != picture;
        Text = text;
        Picture = picture;
        if (presentedChanged) PresentedChanged?.Invoke(_presented);
        if (textChanged) TextChanged?.Invoke(text);
        if (pictureChanged) PictureChanged?.Invoke(picture);
    }
}
