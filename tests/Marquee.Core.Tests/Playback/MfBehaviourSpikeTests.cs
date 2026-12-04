using System.Collections.Concurrent;
using System.Runtime.InteropServices.WindowsRuntime;
using Marquee.Core.Audio;
using Marquee.Core.Demux;
using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Tests.Fixtures;
using Marquee.Core.Tests.IO;
using Marquee.Core.Video;
using Windows.Media.Core;
using Windows.Media.Playback;
using Xunit.Abstractions;

namespace Marquee.Core.Tests.Playback;

/// <summary>
/// M3 spike (docs/design/m3-audio-switch-spike.md): how Media Foundation switches audio tracks on a <see cref="MediaStreamSource"/>
/// with two audio descriptors, and how app-presented <see cref="TimedMetadataTrack"/> cues behave. A hand-built source
/// serves preloaded packets of <see cref="SyntheticClips.ManyTracksMkv"/> (video + its two AAC tracks, which go to
/// Windows compressed on every machine). Each test records a timeline (written to the test output) and asserts only
/// the facts the M3 switching recipe relies on. Every wait is a condition under the hang guard, bounded by content
/// (video samples requested, the media ending), never by time.
/// <para>
/// Each test pins the end of the media (<see cref="Rig.PinVideoAt"/>) until its last action is done: video requests from
/// <see cref="EndPin"/> on are held, so playback starves there instead of ending. A selection, pause or seek made after
/// MediaEnded behaves differently (the player holds it until Play), so without the pin a slow machine could change what a
/// test sees; with it, the media can't end before the test is ready.
/// </para>
/// <para>
/// Kept since Task 5 (M3): only the characterizations nothing else asserts. The initial selection, switching while
/// playing (and back), while paused, and the ranked pick added first are asserted end to end through
/// <see cref="MarqueeSource"/> in <see cref="AudioSwitchTests"/>, so the rig's versions of those were removed.
/// </para>
/// </summary>
[Trait("Category", "Playback")]
public class MfBehaviourSpikeTests(ITestOutputHelper output)
{
    /// <summary>
    /// Where the tests pin the end of the 8 s clip. Media Foundation asks for samples about 1 s ahead, so playback stops
    /// near 6.5 s: past every position the tests wait for (5.5 s at most).
    /// </summary>
    private static readonly TimeSpan EndPin = TimeSpan.FromSeconds(7.5);

    /// <summary>
    /// An old-descriptor request still pending across the switch doesn't hold it up, and answering it late with no
    /// sample (as MarqueeSource answers a request from before a seek) doesn't end that descriptor: switching back plays it.
    /// </summary>
    [FfmpegFact]
    public async Task A_held_request_on_the_old_descriptor_across_the_switch()
    {
        using var rig = await Rig.CreateAsync();
        try
        {
            await rig.OpenAsync();
            rig.PinVideoAt(EndPin);
            // Held by content, not by when the test gets to it: the first request for audio at 2.3 s or later.
            rig.HoldNextFrom(Rig.AudioA, TimeSpan.FromSeconds(2.3));
            rig.Play();
            await rig.UntilAsync(() => rig.IsHolding, "an old-descriptor request at 2.3 s being held");
            rig.Select(1);
            await rig.SwitchedAsync(Rig.AudioA, Rig.AudioB); // while the old request is still held
            Assert.True(rig.IsHolding, rig.ToString());
            rig.ReleaseHeld(withSample: false);

            await rig.UntilAsync(() => rig.Position >= TimeSpan.FromSeconds(4.5), "playback reaching 4.5 s");
            rig.Select(0);
            await rig.SwitchedAsync(Rig.AudioB, Rig.AudioA);

            rig.ReleasePin();
            await rig.UntilAsync(() => rig.Ended || rig.Failure is not null, "the media ending");
            Assert.True(rig.Failure is null, rig.ToString());
            Assert.True(rig.Ended, rig.ToString());
            rig.AssertNoErrors(); // includes: answering and completing the held request late threw nothing
        }
        finally
        {
            rig.ReleaseHeld();
            output.WriteLine(rig.ToString());
        }
    }

    /// <summary>
    /// Re-setting the unchanged position (paused, so it is frozen) completes with no Starting: none came before its
    /// SeekCompleted, nor before the Starting of the resume that follows (Media Foundation's next start request). A seek
    /// 0.5 s away is a normal Starting with a position, before its SeekCompleted.
    /// </summary>
    [FfmpegFact]
    public async Task Reseeking_to_the_unchanged_position_is_a_no_op()
    {
        using var rig = await Rig.CreateAsync();
        try
        {
            await rig.OpenAsync();
            rig.PinVideoAt(EndPin); // to the end of the test (disposal releases)
            rig.Play();
            await rig.UntilAsync(() => rig.Position >= TimeSpan.FromSeconds(1.2), "playback reaching 1.2 s");
            await rig.PauseAsync();

            int seek = rig.Mark("re-set the unchanged position");
            await rig.SeekAsync(rig.Position);
            int completed = rig.FirstEventAfter(seek, "seekdone");
            Assert.True(completed > seek, rig.ToString());
            int play = rig.Play();
            await rig.UntilAsync(() => rig.FirstEventAfter(play, "start-none") > 0 || rig.Ended, "the resume's Starting");
            int resume = rig.FirstEventAfter(play, "start-none");
            Assert.True(resume > 0, $"no resume Starting: {rig}");
            Assert.Equal(0, rig.CountEventsBetween(seek, resume, "start+pos"));

            int real = rig.Mark("a seek 0.5 s back");
            await rig.SeekAsync(rig.Position - TimeSpan.FromSeconds(0.5));
            int start = rig.FirstEventAfter(real, "start+pos");
            Assert.True(start > 0 && start < rig.FirstEventAfter(real, "seekdone"), $"no Starting before SeekCompleted: {rig}");
            rig.AssertNoErrors();
        }
        finally { output.WriteLine(rig.ToString()); }
    }

    /// <summary>
    /// App-presented cues: added from other threads, they enter and exit in media order on MTA threads, also in
    /// frame-server mode. Every cue is placed relative to a frozen position (paused, after a seek that lands on a
    /// keyframe), so how fast the machine runs changes nothing: C is already running when added and enters, D is
    /// already over and doesn't (until a backward seek plays past it again), and E, added after that seek, enters.
    /// </summary>
    [FfmpegFact]
    public async Task App_presented_cues_enter_and_exit()
    {
        using var rig = await Rig.CreateAsync(withCueTrack: true);
        try
        {
            var track = rig.Cues!;
            rig.AddCue("A", 1.0, 1.0); // on the test thread, before playing
            await rig.OpenAsync();
            rig.Mark($"timed metadata tracks after open: {rig.Item.TimedMetadataTracks.Count}");
            Assert.Single(rig.Item.TimedMetadataTracks);
            rig.Try("SetPresentationMode(0, ApplicationPresented)",
                () => rig.Item.TimedMetadataTracks.SetPresentationMode(0, TimedMetadataTrackPresentationMode.ApplicationPresented));
            Assert.Equal(TimedMetadataTrackPresentationMode.ApplicationPresented, rig.Item.TimedMetadataTracks.GetPresentationMode(0));

            // B from a dedicated thread (not the one that created the track).
            var worker = new Thread(() => rig.AddCue("B", 3.0, 1.0)) { IsBackground = true, Name = "cue worker" };
            worker.Start();
            Assert.True(worker.Join(Guard.HangGuard), "hung: adding a cue on a worker thread");

            rig.PinVideoAt(EndPin);
            rig.Play();
            await rig.UntilAsync(() => rig.Exited("B") || rig.Ended, "cue B ending or the media ending");

            // Frozen at a keyframe: paused, then a seek that lands on the keyframe before 5 s.
            await rig.PauseAsync();
            await rig.SeekAsync(TimeSpan.FromSeconds(5));
            var p = rig.Position.TotalSeconds;
            await Task.Run(() =>
            {
                rig.AddCue("C", p - 0.5, 2.0); // already started when added
                rig.AddCue("D", p - 0.8, 0.4); // already over when added
            });
            rig.Play();
            await rig.UntilAsync(() => rig.Exited("C") || rig.Ended, "cue C ending or the media ending");
            Assert.True(rig.Entered("C"), $"a cue added after its start (before its end) never entered: {rig}");
            Assert.False(rig.Entered("D"), $"a cue added after its end entered: {rig}");

            await rig.PauseAsync();
            int back = rig.Mark("seek back to 0.5 s");
            await rig.SeekAsync(TimeSpan.FromSeconds(0.5));
            var q = rig.Position.TotalSeconds;
            await Task.Run(() => rig.AddCue("E", q + 2.2, 0.5)); // ahead of the position, added after the seek
            rig.ReleasePin();
            rig.Play();
            await rig.UntilAsync(() => rig.Ended || rig.Failure is not null, "the media ending");
            rig.Mark($"cues on the track: {track.Cues.Count}, active: {track.ActiveCues.Count}");

            Assert.Equal(new[] { "A", "B", "C" }, rig.CuesEntered(0, back));
            Assert.Equal(new[] { "A", "E", "B", "D", "C" }, rig.CuesEntered(back, int.MaxValue)); // media order, A-C re-entered
            foreach (var id in new[] { "A", "B", "C", "D", "E" })
                Assert.True(rig.Exited(id), $"cue {id} never exited: {rig}");
            Assert.Equal(5, track.Cues.Count);
            rig.AssertNoErrors(); // includes: every cue event came on an MTA thread
        }
        finally { output.WriteLine(rig.ToString()); }
    }

    /// <summary>
    /// A rig with a cue track, open and frozen: paused on the keyframe a seek to 5 s lands on (4 s: the clip's GOP is 2 s).
    /// Every cue of the removal tests is placed relative to the returned position, so how fast the machine runs changes nothing.
    /// </summary>
    private static async Task<double> OpenFrozenAsync(Rig rig)
    {
        await rig.OpenAsync();
        Assert.Single(rig.Item.TimedMetadataTracks);
        rig.Try("SetPresentationMode(0, ApplicationPresented)",
            () => rig.Item.TimedMetadataTracks.SetPresentationMode(0, TimedMetadataTrackPresentationMode.ApplicationPresented));
        rig.PinVideoAt(EndPin);
        rig.Play();
        await rig.UntilAsync(() => rig.Position >= TimeSpan.FromSeconds(1.2) || rig.Ended, "playback reaching 1.2 s");
        await rig.PauseAsync();
        await rig.SeekAsync(TimeSpan.FromSeconds(5));
        return rig.Position.TotalSeconds;
    }

    /// <summary>
    /// X spans the position and lasts 20 s, so it can't exit on its own whatever the machine's speed. X enters, [paused: the
    /// player pauses], X is removed [paused: and the player plays on], then the sentinel Z exits: the content bound for
    /// everything X could still do. Returns the rig's view of what X did after the removal.
    /// </summary>
    private async Task<(bool ExitedAfterRemoval, bool EnteredAfterRemoval)> RemoveActiveCueAsync(bool paused)
    {
        using var rig = await Rig.CreateAsync(withCueTrack: true);
        try
        {
            var p = await OpenFrozenAsync(rig);
            rig.AddCue("X", p - 0.5, 20.0);
            rig.AddCue("Z", p + 1.6, 0.3);
            rig.Play();
            await rig.UntilAsync(() => rig.Entered("X") || rig.Ended, "cue X entering");
            Assert.True(rig.Entered("X"), $"a cue spanning the position never entered: {rig}");
            if (paused) await rig.PauseAsync();

            int mark = rig.Mark("remove X");
            rig.RemoveCue("X");
            rig.Mark($"cues on the track: {rig.Cues!.Cues.Count}, active: {rig.Cues.ActiveCues.Count}");
            if (paused) rig.Play();
            await rig.UntilAsync(() => rig.Exited("Z") || rig.Ended, "the sentinel cue Z exiting");
            Assert.True(rig.Exited("Z"), $"the sentinel cue never exited: {rig}");
            rig.AssertNoErrors();
            return (rig.ExitedAfter(mark, "X"), rig.EnteredAfter(mark, "X"));
        }
        finally { output.WriteLine(rig.ToString()); }
    }

    /// <summary>X entered, then it is removed and X2 (the same window) is added; X2 enters, X does not enter again.</summary>
    private async Task ReAddActiveCueAsync(bool paused)
    {
        using var rig = await Rig.CreateAsync(withCueTrack: true);
        try
        {
            var p = await OpenFrozenAsync(rig);
            rig.AddCue("X", p - 0.5, 20.0);
            rig.AddCue("Z", p + 1.6, 0.3);
            rig.Play();
            await rig.UntilAsync(() => rig.Entered("X") || rig.Ended, "cue X entering");
            Assert.True(rig.Entered("X"), $"a cue spanning the position never entered: {rig}");
            if (paused) await rig.PauseAsync();

            int mark = rig.Mark("remove X, add X2");
            rig.RemoveCue("X");
            rig.AddCue("X2", p - 0.5, 20.0); // the same window
            if (paused) rig.Play();
            // Paused or playing, X2 enters once the player plays: Z (p + 1.6) exits later.
            await rig.UntilAsync(() => rig.Exited("Z") || rig.Ended, "the sentinel cue Z exiting");
            Assert.True(rig.Exited("Z"), $"the sentinel cue never exited: {rig}");
            Assert.True(rig.EnteredAfter(mark, "X2"), $"a cue re-added over the position never entered: {rig}");
            Assert.False(rig.EnteredAfter(mark, "X"), $"the removed cue entered again: {rig}");
            rig.AssertNoErrors();
        }
        finally { output.WriteLine(rig.ToString()); }
    }

    /// <summary>
    /// Observed: removing the active cue raises its CueExited (right after the removal, on an MTA thread), and it never
    /// enters again. The retimer may therefore remove the old cues and rely on that exit (CueRetimer.RemoveOld = true).
    /// </summary>
    [FfmpegFact]
    public async Task Removing_an_active_cue_while_playing_raises_its_exit()
    {
        var (exited, entered) = await RemoveActiveCueAsync(paused: false);
        Assert.True(exited, "removing the active cue raised no CueExited before the sentinel exited");
        Assert.False(entered, "the removed cue entered again");
    }

    /// <summary>The same with the player paused when the cue is removed, and playing on afterwards.</summary>
    [FfmpegFact]
    public async Task Removing_an_active_cue_while_paused_raises_its_exit()
    {
        var (exited, entered) = await RemoveActiveCueAsync(paused: true);
        Assert.True(exited, "removing the active cue raised no CueExited before the sentinel exited");
        Assert.False(entered, "the removed cue entered again");
    }

    /// <summary>
    /// A cue removed before it enters: while paused at p, Y spans p and is removed before Play. Observed: Media Foundation
    /// does NOT reliably forget it. Added over the position, Y's entry is already queued, so it usually still enters at
    /// Play (9 runs in 10; once it never entered) and then exits at once, before a later cue Z (p + 1.0) exits. The
    /// app's epochs (a handler ignores a cue of an old epoch) must cover that entry. This pins only what holds either way:
    /// if Y entered, it also exited. That bound assumes Media Foundation exits a removed cue at once, as observed in the
    /// active-cue tests. Only the paused form exists: a cue can only be placed relative to a frozen position while paused.
    /// </summary>
    [FfmpegFact]
    public async Task A_cue_removed_before_it_enters_may_still_enter_and_then_exits()
    {
        using var rig = await Rig.CreateAsync(withCueTrack: true);
        try
        {
            var p = await OpenFrozenAsync(rig);
            rig.AddCue("Y", p - 0.5, 2.0);
            rig.RemoveCue("Y");
            rig.AddCue("Z", p + 1.0, 0.3);
            rig.Play();
            await rig.UntilAsync(() => rig.Exited("Z") || rig.Ended, "the sentinel cue Z exiting");
            Assert.True(rig.Exited("Z"), $"the sentinel cue never exited: {rig}");
            Assert.True(!rig.Entered("Y") || rig.Exited("Y"), $"a removed cue entered and never exited: {rig}");
            rig.AssertNoErrors();
        }
        finally { output.WriteLine(rig.ToString()); }
    }

    [FfmpegFact]
    public Task A_re_added_cue_spanning_the_position_enters_while_playing() => ReAddActiveCueAsync(paused: false);

    [FfmpegFact]
    public Task A_re_added_cue_spanning_the_position_enters_while_paused() => ReAddActiveCueAsync(paused: true);

    /// <summary>The spike's source, player and timeline.</summary>
    private sealed class Rig : IDisposable
    {
        public const string AudioA = "a-first";
        public const string AudioB = "a-second";

        private sealed record Packet(byte[] Data, TimeSpan Time, TimeSpan Duration, bool Key);

        private readonly object _gate = new();
        private readonly Dictionary<string, List<Packet>> _packets;
        private readonly Dictionary<string, int> _cursor = new();
        private readonly Dictionary<string, int> _requests = new();
        private readonly Dictionary<string, int> _requestsSinceStart = new();
        private readonly Dictionary<string, int> _servedSinceStart = new();
        private readonly HashSet<string> _loggedSinceMark = new();
        private readonly ConcurrentQueue<string> _timeline = new();
        private readonly ConcurrentDictionary<string, int> _entered = new(), _exited = new();
        private readonly List<(int Seq, string Kind)> _events = new(); // guarded by _gate
        private readonly ConcurrentQueue<string> _errors = new();
        private readonly ConcurrentDictionary<string, TimedTextCue> _cueObjects = new();
        private readonly MediaPlayer _player;
        private readonly TaskCompletionSource _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource? _seekCompleted;
        private int _seq, _ended, _starts;
        private string? _failure;
        private (string Name, TimeSpan From)? _holdFor;
        private TimeSpan? _pinAt; // video requests from here on are held until ReleasePin (or answered empty by a Starting)
        private (MediaStreamSourceSampleRequest Request, MediaStreamSourceSampleRequestDeferral Deferral)? _pinned;
        private (MediaStreamSourceSampleRequest Request, MediaStreamSourceSampleRequestDeferral Deferral, string Name)? _held;
        private TimeSpan _lastAudioEnd;
        private readonly List<(string, string)> _switches = new();
        private readonly HashSet<string> _positioned = ["v", AudioA]; // cursors a Starting (or the beginning) placed

        private Rig(Dictionary<string, List<Packet>> packets, VideoStreamDescriptor video,
            AudioStreamDescriptor a, AudioStreamDescriptor b, bool withCueTrack)
        {
            _packets = packets;
            foreach (var name in packets.Keys) _cursor[name] = _requests[name] = _requestsSinceStart[name] = _servedSinceStart[name] = 0;

            Mss = new MediaStreamSource(video) { CanSeek = true, BufferTime = TimeSpan.FromSeconds(1), Duration = MarqueeSourceTests.ClipLength };
            Mss.AddStreamDescriptor(a); // added first
            Mss.AddStreamDescriptor(b);
            _descriptors = [video, a, b];
            Mss.Starting += OnStarting;
            Mss.SampleRequested += OnSampleRequested;
            Mss.SwitchStreamsRequested += OnSwitchStreams;
            Mss.Closed += (_, e) => Note($"MSS Closed {Safe(() => e.Request.Reason.ToString())}");

            var source = MediaSource.CreateFromMediaStreamSource(Mss);
            if (withCueTrack)
            {
                Cues = new TimedMetadataTrack("s", "en", TimedMetadataKind.Subtitle);
                Cues.CueEntered += (t, e) => OnCue(e.Cue.Id, entered: true);
                Cues.CueExited += (t, e) => OnCue(e.Cue.Id, entered: false);
                Cues.TrackFailed += (_, e) => Error($"TrackFailed 0x{e.Error.ExtendedError?.HResult ?? 0:X8} {e.Error.ErrorCode}");
                Try("ExternalTimedMetadataTracks.Add", () => source.ExternalTimedMetadataTracks.Add(Cues));
            }
            Item = new MediaPlaybackItem(source);
            Item.AudioTracksChanged += (i, e) => Note($"AudioTracksChanged {e.CollectionChange} {e.Index}: {DescribeTracks()}");
            Item.AudioTracks.SelectedIndexChanged += (l, _) => Note($"AudioTracks.SelectedIndexChanged -> {l.SelectedIndex}");
            Item.TimedMetadataTracksChanged += (i, e) => Note($"TimedMetadataTracksChanged {e.CollectionChange} {e.Index} count={i.TimedMetadataTracks.Count}");
            Item.TimedMetadataTracks.PresentationModeChanged += (_, e) => Note($"PresentationModeChanged {e.Track?.Id} {e.OldPresentationMode}->{e.NewPresentationMode}");

            _player = new MediaPlayer { IsMuted = true, AutoPlay = false, IsVideoFrameServerEnabled = true };
            _player.MediaOpened += (_, _) => { Note("MediaOpened"); _opened.TrySetResult(); };
            _player.MediaEnded += (_, _) => { Note("MediaEnded"); Volatile.Write(ref _ended, 1); };
            _player.MediaFailed += (_, e) =>
            {
                Volatile.Write(ref _failure, $"{e.Error} 0x{e.ExtendedErrorCode?.HResult ?? 0:X8} {e.ErrorMessage}");
                Note($"MediaFailed {_failure}");
            };
            _player.PlaybackSession.PlaybackStateChanged += (s, _) => Note($"state {s.PlaybackState}");
            _player.PlaybackSession.SeekCompleted += (s, _) =>
            {
                Event("seekdone", $"SeekCompleted at {s.Position}");
                Volatile.Read(ref _seekCompleted)?.TrySetResult();
            };
        }

        public MediaStreamSource Mss { get; }
        public MediaPlaybackItem Item { get; }
        public TimedMetadataTrack? Cues { get; }
        public TimeSpan Position => _player.PlaybackSession.Position;
        public bool Ended => Volatile.Read(ref _ended) != 0;
        public string? Failure => Volatile.Read(ref _failure);
        public bool IsHolding { get { lock (_gate) return _held is not null; } }
        public IReadOnlyList<(string Old, string New)> Switches { get { lock (_gate) return _switches.ToArray(); } }

        /// <summary>Waits until Media Foundation switched from one descriptor to the other and the new one was served.</summary>
        public async Task SwitchedAsync(string from, string to)
        {
            await UntilAsync(() => (Switches.Contains((from, to)) && ServedSinceStart(to) > 0) || Ended, $"the switch {from} -> {to}");
            Mark($"switched {from} -> {to}: {Counts()}");
            Assert.Contains((from, to), Switches);
            Assert.True(ServedSinceStart(to) > 0, ToString());
        }

        public void Select(int index)
        {
            Mark($"select index {index}");
            Try($"AudioTracks.SelectedIndex = {index}", () => Item.AudioTracks.SelectedIndex = index);
        }

        public static async Task<Rig> CreateAsync(bool withCueTrack = false)
        {
            var env = await PlaybackEnvironment.DetectAsync();
            var path = SyntheticClips.ManyTracksMkv();
            var load = Task.Run(() =>
            {
                using var demuxer = MediaDemuxer.Open(new FileByteSource(path));
                var video = demuxer.Streams.Single(s => s.Kind == StreamKind.Video);
                var aac = demuxer.Streams.Where(s => s.Kind == StreamKind.Audio && s.CodecName == "aac").ToArray();
                Assert.Equal(2, aac.Length); // tracks 2 and 6 of the clip
                var plan = VideoFormatBuilder.Build(video, env.DolbyVisionInstalled);
                var names = new Dictionary<int, string> { [video.Index] = "v", [aac[0].Index] = AudioA, [aac[1].Index] = AudioB };
                demuxer.SetActiveStreams(names.Keys.ToHashSet());
                var packets = names.Values.ToDictionary(n => n, _ => new List<Packet>());
                while (demuxer.TryReadPacket(out var p))
                {
                    var data = p.StreamIndex == video.Index ? plan.ToSample(p) : p.Data;
                    packets[names[p.StreamIndex]].Add(new Packet(data, p.Timestamp, p.Duration, p.IsKeyframe || p.StreamIndex != video.Index));
                }
                var start = packets.Values.Where(l => l.Count > 0).Min(l => l[0].Time);
                foreach (var list in packets.Values)
                {
                    for (int i = 0; i < list.Count; i++) list[i] = list[i] with { Time = list[i].Time - start };
                    list.Sort((x, y) => x.Time.CompareTo(y.Time));
                }

                var vd = new VideoStreamDescriptor(plan.Properties) { Name = "v" };
                AudioStreamDescriptor Audio(StreamInfo s, string name, string language)
                {
                    var route = Assert.IsType<AudioRoute.Compressed>(AudioRouter.Decide(s, env.DolbyDecoderPresent));
                    return new AudioStreamDescriptor(route.Properties) { Name = name, Language = language };
                }
                return (packets, vd, Audio(aac[0], AudioA, "en"), Audio(aac[1], AudioB, "fr"));
            });
            Assert.True(Task.WaitAny([load], Guard.HangGuard) == 0, "hung: loading the clip");
            var (pk, v, a, b) = await load;
            return new Rig(pk, v, a, b, withCueTrack);
        }

        public async Task OpenAsync()
        {
            _player.Source = Item;
            await Guard.CompletedAsync(_opened.Task, $"the media opening: {this}");
        }

        /// <summary>Plays; returns the timeline sequence number of the call (see <see cref="FirstEventAfter"/>).</summary>
        public int Play()
        {
            int seq = Mark("Play");
            _player.Play();
            return seq;
        }

        /// <summary>The sequence number of the first event of a kind after <paramref name="after"/>, or 0.</summary>
        public int FirstEventAfter(int after, string kind)
        {
            lock (_gate) return _events.FirstOrDefault(e => e.Seq > after && e.Kind == kind).Seq;
        }

        public int CountEventsBetween(int after, int before, string kind)
        {
            lock (_gate) return _events.Count(e => e.Seq > after && e.Seq < before && e.Kind == kind);
        }

        /// <summary>The ids of the cues entered between two sequence numbers, in the order they entered.</summary>
        public string[] CuesEntered(int after, int before)
        {
            lock (_gate) return _events.Where(e => e.Seq > after && e.Seq < before && e.Kind.StartsWith("cue+ "))
                .Select(e => e.Kind[5..]).ToArray();
        }

        /// <summary>Every WinRT call and handler of the rig ran without throwing, and nothing else went wrong.</summary>
        public void AssertNoErrors() => Assert.True(_errors.IsEmpty, $"errors: {string.Join(" | ", _errors)}: {this}");

        private void OnCue(string id, bool entered)
        {
            (entered ? _entered : _exited).AddOrUpdate(id, 1, (_, n) => n + 1);
            Event($"cue{(entered ? '+' : '-')} {id}", $"Cue{(entered ? "Entered" : "Exited")} {id} at {Position}");
            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.MTA) Error($"cue event {id} on a non-MTA thread");
        }

        public MediaPlaybackState State => _player.PlaybackSession.PlaybackState;

        public async Task PauseAsync()
        {
            Mark("Pause");
            _player.Pause();
            await UntilAsync(() => State == MediaPlaybackState.Paused, "the player pausing");
        }

        public int Requests(string name) { lock (_gate) return _requests[name]; }
        public int ServedSinceStart(string name) { lock (_gate) return _servedSinceStart[name]; }
        public bool Entered(string id) => _entered.ContainsKey(id);
        public bool Exited(string id) => _exited.ContainsKey(id);

        public string Counts()
        {
            lock (_gate)
                return string.Join(", ", _requests.Keys.Select(n =>
                    $"{n}: requests {_requests[n]} (since the last Starting {_requestsSinceStart[n]}, served {_servedSinceStart[n]})")) +
                    $", position {Position}";
        }

        public string DescribeTracks()
        {
            var parts = new List<string>();
            for (int i = 0; i < Item.AudioTracks.Count; i++)
            {
                var t = Item.AudioTracks[i];
                parts.Add($"[{i}] id={t.Id} name={Safe(() => t.Name)} label={t.Label} lang={t.Language} -> {TrackDescriptorName(i)}");
            }
            return $"selected={Item.AudioTracks.SelectedIndex} {string.Join(" ", parts)}";
        }

        /// <summary>The descriptor behind an audio track, by its language (each descriptor has its own).</summary>
        public string TrackDescriptorName(int index) => Item.AudioTracks[index].Language switch
        {
            "en" => AudioA,
            "fr" => AudioB,
            var other => $"? ({other})",
        };

        public async Task SeekAsync(TimeSpan target)
        {
            var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _seekCompleted, completed);
            Mark($"Position = {target}");
            Try($"Position = {target}", () => _player.PlaybackSession.Position = target);
            await Guard.CompletedAsync(completed.Task, $"the seek completing: {this}");
        }

        public TimedTextCue AddCue(string id, double start, double duration)
        {
            var cue = new TimedTextCue
            {
                Id = id,
                StartTime = TimeSpan.FromSeconds(start),
                Duration = TimeSpan.FromSeconds(duration),
            };
            cue.Lines.Add(new TimedTextLine { Text = $"cue {id}" });
            _cueObjects[id] = cue; // RemoveCue takes the cue object
            Try($"AddCue {id} [{start}-{start + duration}] at position {Position}", () => Cues!.AddCue(cue));
            return cue;
        }

        /// <summary>Removes the cue added under <paramref name="id"/> (any thread). A throw is recorded as an error.</summary>
        public void RemoveCue(string id)
        {
            Event($"remove {id}", $"remove {id} at position {Position}");
            Try($"RemoveCue {id}", () => Cues!.RemoveCue(_cueObjects[id]));
        }

        /// <summary>Whether cue <paramref name="id"/> entered after timeline sequence number <paramref name="mark"/>.</summary>
        public bool EnteredAfter(int mark, string id)
        {
            lock (_gate) return _events.Any(e => e.Seq > mark && e.Kind == $"cue+ {id}");
        }

        /// <summary>Whether cue <paramref name="id"/> exited after timeline sequence number <paramref name="mark"/>.</summary>
        public bool ExitedAfter(int mark, string id)
        {
            lock (_gate) return _events.Any(e => e.Seq > mark && e.Kind == $"cue- {id}");
        }

        /// <summary>Holds the first request on descriptor <paramref name="name"/> whose next sample is at or after <paramref name="from"/>.</summary>
        public void HoldNextFrom(string name, TimeSpan from) { lock (_gate) _holdFor = (name, from); }

        /// <summary>
        /// Pins the end of the media: a video request whose next sample is at or after <paramref name="at"/> is held (playback
        /// starves there instead of ending) until <see cref="ReleasePin"/>. A Starting answers a held one with no sample, as
        /// MarqueeSource answers a request from before a seek, and the new position plays on up to the pin again.
        /// </summary>
        public void PinVideoAt(TimeSpan at) { lock (_gate) _pinAt = at; }

        /// <summary>Unpins the end, and answers a held video request with its sample.</summary>
        public void ReleasePin()
        {
            (MediaStreamSourceSampleRequest Request, MediaStreamSourceSampleRequestDeferral Deferral)? pinned;
            lock (_gate)
            {
                _pinAt = null;
                pinned = _pinned;
                _pinned = null;
            }
            if (pinned is not { } p) return;
            Mark("release the end pin");
            Try("answering the pinned video request", () => p.Request.Sample = Next("v"));
            Try("completing the pinned video deferral", () => p.Deferral.Complete());
        }

        /// <summary>Answers a pinned video request with no sample: a Starting made it a request from before the seek.</summary>
        private void AnswerPinnedEmpty()
        {
            (MediaStreamSourceSampleRequest Request, MediaStreamSourceSampleRequestDeferral Deferral)? pinned;
            lock (_gate)
            {
                pinned = _pinned;
                _pinned = null;
            }
            if (pinned is not { } p) return;
            Try("answering the pinned video request from before the seek with no sample", () => p.Request.Sample = null);
            Try("completing the pinned video deferral", () => p.Deferral.Complete());
        }

        /// <summary>
        /// Answers the held request, with its sample or with none (what MarqueeSource does with a request from before a
        /// seek), and records what completing it did.
        /// </summary>
        public void ReleaseHeld(bool withSample = true)
        {
            (MediaStreamSourceSampleRequest Request, MediaStreamSourceSampleRequestDeferral Deferral, string Name) held;
            lock (_gate)
            {
                if (_held is not { } h) return;
                held = h;
                _held = null;
            }
            Try($"answering the held {held.Name} request with {(withSample ? "a sample" : "no sample")}",
                () => held.Request.Sample = withSample ? Next(held.Name) : null);
            Try($"completing the held {held.Name} deferral", () => held.Deferral.Complete());
        }

        public async Task UntilAsync(Func<bool> condition, string what)
        {
            var deadline = DateTime.UtcNow + Guard.HangGuard;
            while (!condition())
            {
                if (DateTime.UtcNow >= deadline) Assert.Fail($"hung: {what}: {this}");
                await Task.Delay(10);
            }
        }

        public int Mark(string what)
        {
            lock (_gate) _loggedSinceMark.Clear();
            return Note($"--- {what} (position {Position})");
        }

        public void Try(string what, Action action)
        {
            try
            {
                action();
                Note($"{what}: ok");
            }
            catch (Exception ex)
            {
                Error($"{what}: threw {ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}");
            }
        }

        private int Note(string what)
        {
            var t = Thread.CurrentThread;
            int seq = Interlocked.Increment(ref _seq);
            _timeline.Enqueue($"{seq,4} [t{Environment.CurrentManagedThreadId} {t.GetApartmentState()}] {what}");
            return seq;
        }

        /// <summary>A timeline entry the tests can order against (by its sequence number).</summary>
        private void Event(string kind, string what)
        {
            lock (_gate) _events.Add((Note(what), kind));
        }

        private void Error(string what)
        {
            _errors.Enqueue(what);
            Note($"ERROR {what}");
        }

        private static string Safe(Func<string> f)
        {
            try { return f(); }
            catch (Exception ex) { return $"(threw 0x{ex.HResult:X8})"; }
        }

        private void OnStarting(MediaStreamSource sender, MediaStreamSourceStartingEventArgs args)
        {
            try
            {
                var request = args.Request;
                var requested = request.StartPosition;
                Interlocked.Increment(ref _starts);
                if (requested is not { } position)
                {
                    Event("start-none", $"Starting (no position) {Selection()}");
                    if (Volatile.Read(ref _starts) == 1) request.SetActualStartPosition(TimeSpan.Zero);
                    return;
                }
                // As MarqueeSource does: a deferral, answered from another thread (there, once the pump has sought).
                Event("start+pos", $"Starting at {position} {Selection()}");
                bool deferred = Volatile.Read(ref _starts) > 1;
                var deferral = deferred ? request.GetDeferral() : null;
                if (deferred)
                {
                    Note($"Starting at {position}: deferred {Selection()}");
                    _ = Task.Run(() => Start(request, deferral, position));
                }
                else Start(request, null, position);
            }
            catch (Exception ex)
            {
                Error($"Starting threw 0x{ex.HResult:X8} {ex.Message}");
            }
        }

        private void Start(MediaStreamSourceStartingRequest request, MediaStreamSourceStartingRequestDeferral? deferral, TimeSpan position)
        {
            try
            {
                TimeSpan actual;
                lock (_gate)
                {
                    var video = _packets["v"];
                    int key = video.FindLastIndex(p => p.Key && p.Time <= position);
                    if (key < 0) key = 0;
                    actual = video[key].Time;
                    _cursor["v"] = key;
                    foreach (var name in new[] { AudioA, AudioB })
                    {
                        int i = _packets[name].FindIndex(p => p.Time + p.Duration > actual);
                        _cursor[name] = i < 0 ? _packets[name].Count : i;
                    }
                    foreach (var name in _packets.Keys)
                    {
                        _requestsSinceStart[name] = _servedSinceStart[name] = 0;
                        _positioned.Add(name);
                    }
                    _loggedSinceMark.Clear();
                }
                AnswerPinnedEmpty();
                request.SetActualStartPosition(actual);
                Note($"Starting at {position} -> actual {actual} {Selection()}");
            }
            catch (Exception ex)
            {
                Error($"Starting threw 0x{ex.HResult:X8} {ex.Message}");
            }
            finally
            {
                try { deferral?.Complete(); }
                catch (Exception ex) { Error($"completing the Starting deferral threw 0x{ex.HResult:X8} {ex.Message}"); }
            }
        }

        private void OnSwitchStreams(MediaStreamSource sender, MediaStreamSourceSwitchStreamsRequestedEventArgs args)
        {
            try
            {
                var r = args.Request;
                lock (_gate)
                {
                    _switches.Add((r.OldStreamDescriptor?.Name ?? "null", r.NewStreamDescriptor?.Name ?? "null"));
                }
                Event("switch", $"SwitchStreamsRequested old={r.OldStreamDescriptor?.Name} new={r.NewStreamDescriptor?.Name} " +
                    $"at {Position} {Selection()}");
                var deferral = r.GetDeferral();
                deferral.Complete();
            }
            catch (Exception ex)
            {
                Error($"SwitchStreamsRequested handler threw 0x{ex.HResult:X8} {ex.Message}");
            }
        }

        private string Selection() =>
            Safe(() => $"(selected: {string.Join(",", MssDescriptors().Where(d => d.IsSelected).Select(d => d.Name))})");

        private IEnumerable<IMediaStreamDescriptor> MssDescriptors() => _descriptors;

        private readonly IMediaStreamDescriptor[] _descriptors;

        private void OnSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
        {
            try
            {
                var request = args.Request;
                var descriptor = request.StreamDescriptor;
                var name = descriptor.Name;
                bool first, hold = false, pin = false;
                lock (_gate)
                {
                    _requests[name]++;
                    _requestsSinceStart[name]++;
                    first = _loggedSinceMark.Add(name);
                    if (_holdFor is { } h && h.Name == name && _held is null &&
                        _cursor[name] < _packets[name].Count && _packets[name][_cursor[name]].Time >= h.From)
                    {
                        _holdFor = null;
                        hold = true;
                    }
                    else if (name == "v" && _pinAt is { } at && _pinned is null &&
                             _cursor[name] < _packets[name].Count && _packets[name][_cursor[name]].Time >= at)
                    {
                        pin = true;
                    }
                }
                if (first) Note($"SampleRequested {name} (first since the last mark) at {Position} {Selection()}");
                if (hold)
                {
                    var deferral = request.GetDeferral();
                    lock (_gate) _held = (request, deferral, name);
                    Note($"holding a {name} request");
                    return;
                }
                if (pin)
                {
                    var deferral = request.GetDeferral();
                    lock (_gate) _pinned = (request, deferral);
                    Note($"holding a video request at the end pin, at {Position}");
                    return;
                }
                request.Sample = Next(name);
            }
            catch (Exception ex)
            {
                Error($"SampleRequested handler threw 0x{ex.HResult:X8} {ex.Message}");
            }
        }

        /// <summary>
        /// The descriptor's next sample, or null at its end. An audio descriptor no Starting has placed, asked for the first
        /// time while another one played (a switch without a seek), is first moved to where the audio served so far ends.
        /// </summary>
        private MediaStreamSample? Next(string name)
        {
            Packet p;
            lock (_gate)
            {
                var list = _packets[name];
                if (_positioned.Add(name) && _lastAudioEnd > TimeSpan.Zero)
                {
                    int i = list.FindIndex(x => x.Time + x.Duration > _lastAudioEnd);
                    _cursor[name] = i < 0 ? list.Count : i;
                    _timeline.Enqueue($"     ({name} aligned to {_lastAudioEnd} on its first request)");
                }
                if (_cursor[name] >= list.Count)
                {
                    _timeline.Enqueue($"     ({name} at its end: null sample)");
                    return null;
                }
                p = list[_cursor[name]++];
                _servedSinceStart[name]++;
                if (name != "v") _lastAudioEnd = p.Time + p.Duration;
            }
            var sample = MediaStreamSample.CreateFromBuffer(p.Data.AsBuffer(), p.Time);
            sample.KeyFrame = p.Key;
            if (p.Duration > TimeSpan.Zero) sample.Duration = p.Duration;
            else if (name == "v") sample.Duration = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 24);
            return sample;
        }

        public override string ToString() =>
            $"failure={Failure ?? "none"} ended={Ended} {Counts()}\n{string.Join("\n", _timeline)}";

        public void Dispose()
        {
            ReleaseHeld();
            ReleasePin();
            try
            {
                _player.Pause();
                _player.Source = null;
                _player.Dispose();
            }
            catch
            {
                // Spike teardown.
            }
        }
    }
}
