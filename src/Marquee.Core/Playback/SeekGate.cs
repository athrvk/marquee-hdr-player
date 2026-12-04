using System.Globalization;
using Marquee.Core.Demux;

namespace Marquee.Core.Playback;

/// <summary>
/// The pump's per-seek sample policy: what is dropped, held or trimmed between a demuxer seek and the samples
/// Windows gets, so that playback after a seek starts in sync at a known position. Used from the pump thread only
/// (no locking); the pump owns generations, lanes and waiters.
/// <para>
/// After a seek (<see cref="Begin"/>) the actual start is not known until the <i>anchor</i> stream shows it: the first
/// video keyframe, or for a file without video, the first audio sample that does not end at or before the target
/// (audio frames are all sync points, and audio-only Matroska files have sparse cues, so the demuxer can land
/// seconds early). Until then video non-keyframes are dropped and other streams' samples are held. Once the start is
/// known, for the rest of that generation, video before it is dropped, and audio that ends at or before it is dropped
/// and audio that straddles it is trimmed when its stream can trim (PCM) or kept whole when it can't (compressed).
/// </para>
/// <para>
/// Phantom interrupts (an interrupted read with no seek behind it) are recovered without a visible seek: the pump
/// re-seeks to <see cref="ResumePoint"/> and <see cref="Recover"/> arms per-stream markers so packets up to and
/// including the last one handed on are skipped again.
/// </para>
/// <para>
/// The audio floor (M9): audio comes here already shifted by the audio offset (see <see cref="PacketPump"/>'s class notes),
/// so a negative offset could hand on audio below the start of the 0-based timeline: the floor F, the source's start position.
/// In a <i>shifted</i> generation (its offset isn't 0; never without video) audio below F is never handed on:
/// <list type="bullet">
/// <item>Before any seek (the open generation), F is the cut: an audio sample that ends at or before F is dropped, and one
/// that straddles it is trimmed to start at F when its stream can trim (PCM), else <b>dropped</b>.</item>
/// <item>After a seek, the seek's start cuts as usual (a straddling compressed sample is kept whole), except that a
/// straddling compressed sample that starts below F is <b>dropped</b>: a seek to the very start would otherwise serve it at a
/// negative time. That costs at most one frame at time 0.</item>
/// </list>
/// Video is never cut. A generation whose offset is 0 behaves exactly as before M9. A phantom recovery keeps its generation's
/// rule (before the first seek, the open cut).
/// </para>
/// </summary>
internal sealed class SeekGate
{
    /// <summary>Held samples are released at the target if the anchor has not shown up this far past it.</summary>
    public static readonly TimeSpan AnchorWait = PacketPump.LaneEndAfter;

    private PumpStream _anchor;
    private readonly Action<string> _log;
    private readonly List<(PumpStream Stream, PumpSample Sample)> _held = [];
    private readonly Dictionary<int, (TimeSpan Timestamp, int Size)> _lastHanded = [];
    private readonly Dictionary<int, (TimeSpan Timestamp, int Size)> _skipThrough = [];
    private TimeSpan _target;
    private TimeSpan? _start;
    private readonly TimeSpan? _floor; // see the class notes; null for none
    private bool _shifted;             // the current generation's audio is shifted: the floor applies

    /// <param name="audioFloor">The audio floor (see the class notes), or null for none.</param>
    /// <param name="shifted">Whether the open generation's audio is shifted (its offset isn't 0).</param>
    public SeekGate(IReadOnlyList<PumpStream> streams, Action<string> log, TimeSpan? audioFloor = null, bool shifted = false)
    {
        _anchor = streams.FirstOrDefault(s => s.IsVideo) ?? streams[0];
        _log = log;
        _floor = audioFloor;
        _shifted = shifted;
    }

    /// <summary>A seek ran and its actual start is not known yet.</summary>
    public bool Awaiting { get; private set; }

    /// <summary>The target of the latest seek (zero before any).</summary>
    public TimeSpan Target => _target;

    /// <summary>
    /// An audio-lane swap (see <see cref="PacketPump.ReplaceAudioLaneOnNextSeek"/>): <paramref name="replacement"/> takes
    /// <paramref name="old"/>'s place, also as the anchor of a file without video, and nothing of the old stream is held
    /// or remembered any more. The seek the swap is bound to then calls <see cref="Begin"/>.
    /// </summary>
    public void Replace(PumpStream old, PumpStream replacement)
    {
        if (_anchor == old) _anchor = replacement;
        _held.RemoveAll(h => h.Stream == old);
        _lastHanded.Remove(old.Index);
        _skipThrough.Remove(old.Index);
    }

    /// <summary>
    /// A demuxer seek to <paramref name="target"/> succeeded: a new generation starts. <paramref name="shifted"/>: its audio
    /// is shifted (its offset isn't 0), so the audio floor applies (see the class notes).
    /// </summary>
    public void Begin(TimeSpan target, bool shifted)
    {
        _target = target;
        _start = null;
        _shifted = shifted;
        Awaiting = true;
        _held.Clear();
        _lastHanded.Clear();
        _skipThrough.Clear();
    }

    /// <summary>
    /// Whether a packet goes on to its conversion. False for a packet a phantom recovery is skipping again, and,
    /// while the start is unknown, for a video packet that is not a keyframe.
    /// </summary>
    public bool Admit(PumpStream stream, DemuxPacket packet)
    {
        if (_skipThrough.TryGetValue(stream.Index, out var mark))
        {
            if (packet.Timestamp == mark.Timestamp && packet.Data.Length == mark.Size)
            {
                _skipThrough.Remove(stream.Index); // the last one handed on: resume after it
                return false;
            }
            // Video can come out of presentation order (B-frames), so only a packet well past the mark ends the skip;
            // audio is in order, so the first later packet does.
            bool past = stream.IsVideo ? packet.Timestamp > mark.Timestamp + AnchorWait : packet.Timestamp > mark.Timestamp;
            if (!past) return false;
            _skipThrough.Remove(stream.Index);
            if (stream.IsVideo)
                _log(string.Create(CultureInfo.InvariantCulture,
                    $"stream {stream.Index}: the packet at {mark.Timestamp} was not met again after recovering from an interrupt; going on at {packet.Timestamp}"));
        }
        return !(Awaiting && stream == _anchor && stream.IsVideo && !packet.IsKeyframe);
    }

    /// <summary>
    /// Takes a packet's converted samples and returns what to enqueue now, in order (possibly held samples of other
    /// streams too). <paramref name="start"/> is set when this call fixed the actual start.
    /// </summary>
    public List<(PumpStream Stream, PumpSample Sample)> Accept(
        PumpStream stream, DemuxPacket packet, IReadOnlyList<PumpSample> samples, out TimeSpan? start)
    {
        start = null;
        var ready = new List<(PumpStream, PumpSample)>();
        foreach (var sample in samples)
        {
            if (Awaiting)
            {
                if (stream == _anchor)
                {
                    if (stream.IsVideo)
                    {
                        if (!sample.IsKeyframe) continue;
                        Fix(sample.Timestamp, ready);
                    }
                    else
                    {
                        if (EndsBy(sample, _target)) continue;
                        // A straddling sample that can be trimmed starts exactly at the target; else at its own start.
                        Fix(sample.Timestamp < _target && stream.TrimStart is not null ? _target : sample.Timestamp, ready);
                    }
                    start = _start;
                }
                else
                {
                    _held.Add((stream, sample));
                    if (packet.Timestamp > _target + AnchorWait)
                    {
                        _log(string.Create(CultureInfo.InvariantCulture,
                            $"no start after seeking to {_target}: stream {_anchor.Index} had nothing usable up to {packet.Timestamp}; starting at the target"));
                        Fix(_target, ready);
                        start = _start;
                    }
                    continue;
                }
            }
            if (Pass(stream, sample) is { } kept) ready.Add((stream, kept));
        }
        return ready;
    }

    /// <summary>The end of the media while the start is unknown: start at the target with whatever is held.</summary>
    public List<(PumpStream Stream, PumpSample Sample)> FixAtEnd(out TimeSpan start)
    {
        var ready = new List<(PumpStream, PumpSample)>();
        Fix(_target, ready);
        start = _target;
        return ready;
    }

    /// <summary>
    /// Samples a stream's decoder released at the end of the media, after <see cref="FixAtEnd"/> (the start is known):
    /// each dropped, trimmed or kept as any sample after the start is.
    /// </summary>
    public List<(PumpStream Stream, PumpSample Sample)> AtEnd(PumpStream stream, IReadOnlyList<PumpSample> samples)
    {
        var ready = new List<(PumpStream, PumpSample)>();
        foreach (var sample in samples)
            if (Pass(stream, sample) is { } kept) ready.Add((stream, kept));
        return ready;
    }

    /// <summary>Records a packet as handed on to its lane (the phantom recovery's resume point).</summary>
    public void Handed(PumpStream stream, DemuxPacket packet) =>
        _lastHanded[stream.Index] = (packet.Timestamp, packet.Data.Length);

    /// <summary>
    /// Where to re-seek after a phantom interrupt: while the start is unknown, the same target again (nothing has been
    /// handed on); else the last packet handed to the video lane (the anchor), or any lane's; else the actual start.
    /// </summary>
    public TimeSpan ResumePoint()
    {
        if (Awaiting) return _target;
        if (_lastHanded.TryGetValue(_anchor.Index, out var anchor)) return anchor.Timestamp;
        if (_lastHanded.Count > 0) return _lastHanded.Values.Min(v => v.Timestamp);
        return _start ?? _target;
    }

    /// <summary>The re-seek of a phantom recovery succeeded: skip again what was already handed on.</summary>
    public void Recover()
    {
        if (Awaiting)
        {
            Begin(_target, _shifted); // the same generation, so the same offset
            return;
        }
        foreach (var (index, last) in _lastHanded) _skipThrough[index] = last;
    }

    private void Fix(TimeSpan start, List<(PumpStream, PumpSample)> ready)
    {
        _start = start;
        Awaiting = false;
        foreach (var (stream, sample) in _held)
            if (Pass(stream, sample) is { } kept) ready.Add((stream, kept));
        _held.Clear();
    }

    /// <summary>A sample after the start is known (or before any seek): itself, trimmed, or null to drop it.</summary>
    private PumpSample? Pass(PumpStream stream, PumpSample sample)
    {
        var floor = _shifted && !stream.IsVideo ? _floor : null; // see the class notes
        if (_start is not { } start)
        {
            // No seek yet: everything goes, but for shifted audio, cut at the floor.
            if (floor is not { } cut) return sample;
            if (EndsBy(sample, cut)) return null;
            if (sample.Timestamp >= cut) return sample;
            return stream.TrimStart is { } trimAtCut ? trimAtCut(sample, cut) : null; // compressed below the floor: dropped
        }
        if (stream.IsVideo) return sample.Timestamp >= start ? sample : null;
        if (EndsBy(sample, start)) return null;
        if (sample.Timestamp < start && stream.TrimStart is { } trim) return trim(sample, start);
        if (floor is { } f && sample.Timestamp < f) return null; // shifted compressed below the floor: dropped, not kept whole
        return sample;
    }

    /// <summary>Whether a sample is over at <paramref name="time"/> (a sample with no duration counts as an instant).</summary>
    private static bool EndsBy(PumpSample sample, TimeSpan time) =>
        sample.Duration > TimeSpan.Zero ? sample.Timestamp + sample.Duration <= time : sample.Timestamp < time;
}
