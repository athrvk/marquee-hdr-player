using Marquee.Core.Subtitles;
using Marquee.Core.Tests.IO;

namespace Marquee.Core.Tests.Subtitles;

/// <summary>
/// A fake Media Foundation side for <see cref="CueRetimer"/>: it records every call and keeps the placements on each track,
/// the way a timed metadata track would hold them. Its calls come under the retimer's lock, but it locks itself too, so a
/// test thread may read it while a run is going.
/// </summary>
internal sealed class RecordingCueWriter : ICueTrackWriter
{
    private readonly object _gate = new();
    private readonly List<string> _calls = [];
    private readonly Dictionary<string, CuePlacement> _placed = [];
    private readonly List<string> _failures = [];

    /// <summary>Runs first in every <see cref="Add"/> (a test hook: block, count, or throw).</summary>
    public Action<CuePlacement>? BeforeAdd { get; set; }

    /// <summary>Runs first in every <see cref="Remove"/>.</summary>
    public Action<int, string>? BeforeRemove { get; set; }

    public void Add(CuePlacement cue)
    {
        BeforeAdd?.Invoke(cue);
        lock (_gate)
        {
            _calls.Add($"add {cue.Id}");
            if (!_placed.TryAdd(cue.Id, cue)) _failures.Add($"added {cue.Id} twice");
        }
    }

    public void Remove(int streamIndex, string id)
    {
        BeforeRemove?.Invoke(streamIndex, id);
        lock (_gate)
        {
            _calls.Add($"remove {id}");
            // Not an Assert: the retimer calls the writer under its own catch, which would swallow a failure here.
            if (!_placed.Remove(id)) _failures.Add($"removed {id}, which is not on track {streamIndex}");
        }
    }

    /// <summary>Records a failure from inside a writer callback, for <see cref="AssertNoFailures"/> to report in the test body.</summary>
    public void Fail(string what)
    {
        lock (_gate) _failures.Add(what);
    }

    /// <summary>Fails the test (from the test body) if a writer callback saw something wrong.</summary>
    public void AssertNoFailures()
    {
        lock (_gate) Assert.Empty(_failures);
    }

    public int Calls
    {
        get { lock (_gate) return _calls.Count; }
    }

    public int Removes
    {
        get { lock (_gate) return _calls.Count(c => c.StartsWith("remove ", StringComparison.Ordinal)); }
    }

    public int RemovesOn(int streamIndex)
    {
        lock (_gate) return _calls.Count(c => c.StartsWith($"remove {streamIndex}:", StringComparison.Ordinal));
    }

    /// <summary>What sits on the track now, by start.</summary>
    public List<CuePlacement> On(int streamIndex)
    {
        lock (_gate) return [.. _placed.Values.Where(p => p.StreamIndex == streamIndex).OrderBy(p => p.Raw.Start)];
    }
}

public class CueRetimerTests
{
    private const int T = 3, U = 5;

    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    private static SubtitleCue Cue(double start, double duration = 1, int stream = T) =>
        SubtitleCue.FromDecoded(stream, S(start), S(duration), $"line at {start}");

    private static CueIdInfo Info(string id) => CueId.Parse(id) ?? throw new InvalidOperationException($"bad id {id}");

    /// <summary>Steps <paramref name="run"/> until it stops; the number of steps taken.</summary>
    private static int RunToEnd(CueRetimer retimer, RetimeRun run)
    {
        int steps = 1;
        while (retimer.Step(run)) steps++;
        return steps;
    }

    /// <summary>The retimer's ids on the track equal what the writer holds there, and each raw cue is placed once.</summary>
    private static void AssertConsistent(CueRetimer retimer, RecordingCueWriter writer, int stream)
    {
        writer.AssertNoFailures();
        Assert.Equal(writer.On(stream).Select(p => p.Id).Order(), retimer.IdsOn(stream).Order());
    }

    [Fact]
    public void Add_before_any_Begin_places_at_offset_0_and_epoch_0()
    {
        // Pre-flight F10: the offset can only be set by Begin, which bumps the epoch, so the brief's case is split in two.
        var writer = new RecordingCueWriter();
        var retimer = new CueRetimer(writer);

        var placed = retimer.Add(Cue(5));

        Assert.NotNull(placed);
        Assert.Equal(S(5), placed.Value.Start);
        Assert.Equal(S(1), placed.Value.Duration);
        Assert.DoesNotContain(":e", placed.Value.Id);
        Assert.Equal(new CueIdInfo(T, S(5), false, null, false, 0), Info(placed.Value.Id));
        Assert.Equal(Cue(5), placed.Value.Raw);
        Assert.Equal(0, retimer.EpochOf(T));
        Assert.Equal(TimeSpan.Zero, retimer.OffsetOf(T));
        AssertConsistent(retimer, writer, T);
    }

    [Fact]
    public void Add_places_at_the_tracks_offset_and_epoch()
    {
        var writer = new RecordingCueWriter();
        var retimer = new CueRetimer(writer);
        var run = retimer.Begin(T, S(2));
        RunToEnd(retimer, run);

        var placed = retimer.Add(Cue(5));

        Assert.NotNull(placed);
        Assert.Equal(S(7), placed.Value.Start);
        Assert.Equal(S(1), placed.Value.Duration);
        var info = Info(placed.Value.Id);
        Assert.Equal(S(5), info.Start); // the id keeps the content start
        Assert.Equal(1, info.Epoch);
        Assert.Equal((1, S(2)), (retimer.EpochOf(T), retimer.OffsetOf(T)));
        // Another track keeps its own timing.
        Assert.Equal((0, TimeSpan.Zero), (retimer.EpochOf(U), retimer.OffsetOf(U)));
        Assert.Equal(S(5), retimer.Add(Cue(5, stream: U))!.Value.Start);
    }

    [Fact]
    public void A_run_removes_every_old_id_and_re_adds_each_raw_cue_once()
    {
        var writer = new RecordingCueWriter();
        var retimer = new CueRetimer(writer);
        for (int i = 0; i < 100; i++) retimer.Add(Cue(i));
        var old = retimer.IdsOn(T).ToHashSet();

        var run = retimer.Begin(T, S(1));
        RunToEnd(retimer, run);

        var ids = retimer.IdsOn(T);
        Assert.Equal(100, ids.Count);
        Assert.All(ids, id => Assert.EndsWith(":e1", id));
        Assert.Empty(ids.Intersect(old));
        Assert.Equal(100, writer.Removes);
        Assert.Equal(Enumerable.Range(0, 100).Select(i => S(i)), ids.Select(id => Info(id).Start).Order());
        Assert.All(writer.On(T), p => Assert.Equal(p.Raw.Start + S(1), p.Start));
        Assert.True(run.Done);
        Assert.False(run.Superseded);
        Assert.Equal((100, 100), (run.Removed, run.Added));
        Assert.Equal((T, 1, S(1)), (run.StreamIndex, run.Epoch, run.Offset));
        AssertConsistent(retimer, writer, T);
    }

    [Fact]
    public void Re_time_from_raw_cues_restores_clamped_and_dropped_ones()
    {
        // A file track: 0.5 s (+1 s) and 3 s (+1 s).
        var writer = new RecordingCueWriter();
        var retimer = new CueRetimer(writer);
        retimer.Add(Cue(0.5));
        retimer.Add(Cue(3));

        RunToEnd(retimer, retimer.Begin(T, S(-2)));
        var placed = writer.On(T);
        Assert.Equal(new[] { S(3) }, placed.Select(p => p.Raw.Start)); // 0.5 s ended at -0.5 s: dropped
        Assert.Equal(S(1), placed[0].Start);
        Assert.Single(retimer.IdsOn(T));

        RunToEnd(retimer, retimer.Begin(T, TimeSpan.Zero));
        placed = writer.On(T);
        Assert.Equal(new[] { (S(0.5), S(1)), (S(3), S(1)) }, placed.Select(p => (p.Start, p.Duration)));
        Assert.All(retimer.IdsOn(T), id => Assert.Equal(2, Info(id).Epoch));
        AssertConsistent(retimer, writer, T);
    }

    [Fact]
    public void The_clamp_applies_after_the_shift()
    {
        var writer = new RecordingCueWriter();
        var retimer = new CueRetimer(writer);
        retimer.Add(Cue(0.5));

        RunToEnd(retimer, retimer.Begin(T, S(-1)));

        var placed = Assert.Single(writer.On(T));
        Assert.Equal((TimeSpan.Zero, S(0.5)), (placed.Start, placed.Duration));
        Assert.Equal(S(0.5), Info(placed.Id).Start);
        Assert.Equal(S(0.5), placed.Raw.Start);
        writer.AssertNoFailures();

        // A picture cue straddling the origin keeps its content start, picture id and open-ended mark in its id too.
        var picture = SubtitleCue.FromPicture(U, S(-2), null, 7, clear: false);
        var p = retimer.Add(picture);
        Assert.NotNull(p);
        Assert.Equal((TimeSpan.Zero, S(58)), (p.Value.Start, p.Value.Duration));
        Assert.Equal(new CueIdInfo(U, S(-2), true, 7, false, 0), Info(p.Value.Id));
    }

    [Fact]
    public void A_pump_cue_added_during_a_chunked_run_is_not_doubled()
    {
        var writer = new RecordingCueWriter();
        var retimer = new CueRetimer(writer);
        for (int i = 0; i < 70; i++) retimer.Add(Cue(i));

        var run = retimer.Begin(T, S(2));
        Assert.True(retimer.Step(run));
        var added = retimer.Add(Cue(70));
        while (retimer.Step(run)) { }

        Assert.Equal(S(72), added!.Value.Start);
        var ids = retimer.IdsOn(T);
        Assert.Equal(71, ids.Count);
        Assert.Equal(Enumerable.Range(0, 71).Select(i => S(i)), ids.Select(id => Info(id).Start).Order());
        Assert.All(ids, id => Assert.Equal(1, Info(id).Epoch));
        Assert.All(writer.On(T), p => Assert.Equal(p.Raw.Start + S(2), p.Start));
        Assert.Equal(70, run.Added); // the pump's cue is not the run's
        AssertConsistent(retimer, writer, T);
    }

    [Fact]
    public void A_newer_run_supersedes_an_older_one_mid_way()
    {
        var writer = new RecordingCueWriter();
        var retimer = new CueRetimer(writer);
        for (int i = 0; i < 100; i++) retimer.Add(Cue(i));

        var a = retimer.Begin(T, S(1));
        Assert.True(retimer.Step(a)); // one chunk at +1 s, epoch 1
        var b = retimer.Begin(T, S(2));

        Assert.False(retimer.Step(a));
        Assert.True(a.Superseded);
        Assert.False(a.Done);
        Assert.Equal(CueRetimer.ChunkSize, a.Added);

        RunToEnd(retimer, b);
        Assert.True(b.Done);
        Assert.False(b.Superseded);
        var ids = retimer.IdsOn(T);
        Assert.Equal(100, ids.Count);
        Assert.Equal(Enumerable.Range(0, 100).Select(i => S(i)), ids.Select(id => Info(id).Start).Order());
        Assert.All(ids, id => Assert.Equal(2, Info(id).Epoch));
        Assert.All(writer.On(T), p => Assert.Equal(p.Raw.Start + S(2), p.Start));
        Assert.Equal((2, S(2)), (retimer.EpochOf(T), retimer.OffsetOf(T)));
        Assert.False(retimer.Step(a)); // still stopped
        AssertConsistent(retimer, writer, T);
    }

    [Fact]
    public void A_run_on_another_track_supersedes_nothing()
    {
        var writer = new RecordingCueWriter();
        var retimer = new CueRetimer(writer);
        for (int i = 0; i < 40; i++)
        {
            retimer.Add(Cue(i));
            retimer.Add(Cue(i, stream: U));
        }

        var onT = retimer.Begin(T, S(1));
        Assert.True(retimer.Step(onT));
        var onU = retimer.Begin(U, S(-1));
        RunToEnd(retimer, onU);
        RunToEnd(retimer, onT);

        Assert.True(onT.Done && onU.Done);
        Assert.False(onT.Superseded);
        Assert.All(writer.On(T), p => Assert.Equal(p.Raw.Start + S(1), p.Start));
        Assert.All(writer.On(U).Where(p => p.Raw.Start >= S(1)), p => Assert.Equal(p.Raw.Start - S(1), p.Start));
        AssertConsistent(retimer, writer, T);
        AssertConsistent(retimer, writer, U);
    }

    [Fact]
    public void Close_stops_a_run_and_further_adds()
    {
        var writer = new RecordingCueWriter();
        var retimer = new CueRetimer(writer);
        for (int i = 0; i < 100; i++) retimer.Add(Cue(i));
        var run = retimer.Begin(T, S(1));
        Assert.True(retimer.Step(run));
        int calls = writer.Calls;

        retimer.Close();

        Assert.False(retimer.Step(run));
        Assert.Null(retimer.Add(Cue(200)));
        Assert.False(retimer.Step(retimer.Begin(T, S(2))));
        Assert.Equal(calls, writer.Calls);
        Assert.False(run.Done);
        retimer.Close(); // a second close does nothing
        writer.AssertNoFailures();
    }

    [Fact]
    public async Task Close_waits_for_a_chunk_in_progress_and_no_writer_call_follows_it()
    {
        // The worker's chunk is held inside the writer; Close is called on another thread meanwhile. Whatever the order the
        // threads then run in, no writer call may start after Close has returned (Task 7 disposes the tracks right after it).
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        bool closeReturned = false;
        var late = new List<string>();
        var writer = new RecordingCueWriter();
        var retimer = new CueRetimer(writer);
        for (int i = 0; i < 100; i++) retimer.Add(Cue(i));
        void Check(string what)
        {
            if (Volatile.Read(ref closeReturned)) lock (late) late.Add(what);
        }
        writer.BeforeAdd = p =>
        {
            Check($"add {p.Id}");
            if (!entered.IsSet)
            {
                entered.Set();
                // Recorded, not asserted: the retimer swallows what the writer throws. Checked in the test body below.
                if (!release.Wait(Guard.HangGuard)) writer.Fail("hung: the test never released the writer");
            }
        };
        writer.BeforeRemove = (_, id) => Check($"remove {id}");

        var run = retimer.Begin(T, S(1));
        var worker = Task.Run(() => { while (retimer.Step(run)) { } });
        Assert.True(entered.Wait(Guard.HangGuard), "hung: the run never reached the writer");
        var closer = Task.Run(() =>
        {
            retimer.Close();
            Volatile.Write(ref closeReturned, true);
        });
        release.Set();
        await Guard.CompletedAsync(Task.WhenAll(worker, closer), "the run or the close");

        retimer.Add(Cue(500));
        Assert.False(retimer.Step(run));
        Assert.Empty(late);
        writer.AssertNoFailures();
    }

    [Fact]
    public void With_RemoveOld_false_old_cues_stay()
    {
        var writer = new RecordingCueWriter();
        var retimer = new CueRetimer(writer) { RemoveOld = false };
        for (int i = 0; i < 10; i++) retimer.Add(Cue(i));

        var run = retimer.Begin(T, S(1));
        RunToEnd(retimer, run);

        Assert.Equal(0, writer.Removes);
        Assert.Equal((0, 10), (run.Removed, run.Added));
        var ids = retimer.IdsOn(T);
        Assert.Equal(20, ids.Count);
        Assert.Equal(10, ids.Count(id => Info(id).Epoch == 0));
        Assert.Equal(10, ids.Count(id => Info(id).Epoch == 1));
        AssertConsistent(retimer, writer, T);

        // A second run re-adds each raw cue once more, at its own epoch: the stale ones are the router's to drop.
        RunToEnd(retimer, retimer.Begin(T, S(2)));
        Assert.Equal(10, retimer.IdsOn(T).Count(id => Info(id).Epoch == 2));
        Assert.Equal(30, retimer.IdsOn(T).Count);
    }

    [Fact]
    public void A_chunk_is_at_most_32_pairs()
    {
        Assert.Equal(32, CueRetimer.ChunkSize);
        var writer = new RecordingCueWriter();
        var retimer = new CueRetimer(writer);
        for (int i = 0; i < 100; i++) retimer.Add(Cue(i));
        var run = retimer.Begin(T, S(1));

        var perStep = new List<int>();
        bool more;
        do
        {
            int before = writer.Calls;
            more = retimer.Step(run);
            perStep.Add(writer.Calls - before);
        }
        while (more);

        Assert.All(perStep, n => Assert.InRange(n, 1, 2 * CueRetimer.ChunkSize));
        Assert.Equal(new[] { 64, 64, 64, 8 }, perStep);
        writer.AssertNoFailures();
    }

    [Fact]
    public void An_empty_track_finishes_in_one_step()
    {
        var retimer = new CueRetimer(new RecordingCueWriter());
        var run = retimer.Begin(T, S(1));
        Assert.False(retimer.Step(run));
        Assert.True(run.Done);
        Assert.Equal((0, 0), (run.Removed, run.Added));
    }

    [Fact]
    public void A_writer_failure_is_logged_and_never_thrown()
    {
        var lines = new List<string>();
        var writer = new RecordingCueWriter();
        var retimer = new CueRetimer(writer, line => { lock (lines) lines.Add(line); });
        writer.BeforeAdd = p =>
        {
            if (Info(p.Id).Start == S(1)) throw new InvalidOperationException("no track");
        };

        Assert.NotNull(retimer.Add(Cue(0)));
        Assert.Null(retimer.Add(Cue(1))); // not placed: no id kept for it
        Assert.Single(retimer.IdsOn(T));
        Assert.Contains(lines, l => l.Contains("not added", StringComparison.Ordinal) && l.Contains("no track", StringComparison.Ordinal));

        // The run carries on past a failure, and a failed remove leaves the cue (and its id) on the track.
        writer.BeforeAdd = null;
        writer.BeforeRemove = (_, _) => throw new InvalidOperationException("busy");
        var run = retimer.Begin(T, S(1));
        RunToEnd(retimer, run);
        Assert.True(run.Done);
        Assert.Equal((0, 2), (run.Removed, run.Added)); // the cue at 1 s comes back from its raw cue
        Assert.Equal(3, retimer.IdsOn(T).Count);
        Assert.Contains(lines, l => l.Contains("not removed", StringComparison.Ordinal));
        AssertConsistent(retimer, writer, T);
    }

    [Fact]
    public async Task Pump_adds_racing_a_worker_run_leave_each_raw_cue_once_at_the_newest_epoch()
    {
        // The pump thread adds while a worker steps a run, and a second Begin lands somewhere in between. The interleaving is
        // whatever the threads make of it; the outcome is the same for every one.
        var writer = new RecordingCueWriter();
        var retimer = new CueRetimer(writer);
        for (int i = 0; i < 300; i++) retimer.Add(Cue(i));

        using var go = new ManualResetEventSlim();
        var first = retimer.Begin(T, S(1));
        var pump = Task.Run(() =>
        {
            Assert.True(go.Wait(Guard.HangGuard), "hung: the start signal");
            for (int i = 300; i < 600; i++) retimer.Add(Cue(i));
        });
        var worker = Task.Run(() =>
        {
            Assert.True(go.Wait(Guard.HangGuard), "hung: the start signal");
            while (retimer.Step(first)) { }
        });
        go.Set();
        var second = retimer.Begin(T, S(3));
        while (retimer.Step(second)) { }
        await Guard.CompletedAsync(Task.WhenAll(pump, worker), "the pump or the worker");

        var ids = retimer.IdsOn(T);
        Assert.Equal(600, ids.Count);
        Assert.Equal(Enumerable.Range(0, 600).Select(i => S(i)), ids.Select(id => Info(id).Start).Order());
        Assert.All(ids, id => Assert.Equal(2, Info(id).Epoch));
        Assert.All(writer.On(T), p => Assert.Equal(p.Raw.Start + S(3), p.Start));
        Assert.True(second.Done);
        AssertConsistent(retimer, writer, T);
    }
}
