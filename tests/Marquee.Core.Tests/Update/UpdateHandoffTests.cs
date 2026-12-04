using System.Diagnostics;
using Marquee.Core.Tests.IO;
using Marquee.Core.Update;

namespace Marquee.Core.Tests.Update;

public sealed class UpdateHandoffTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "marquee-handoff-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly FakeInstallProbe _probe = new();
    private readonly List<string> _log = [];

    public UpdateHandoffTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private string HandoffPath => Path.Combine(_dir, "update-handoff.json");
    private HandoffFile Handoff() => new(HandoffPath, _log.Add);
    private UpdateStore Store() => new(Path.Combine(_dir, "update.json"), _log.Add);

    private static PendingInstall Pending(int? setupPid = null) =>
        new("0.10.1", "0.10.0", MarqueePid: 100, MarqueeStart: 1000, SetupPid: setupPid, SetupStart: setupPid is null ? null : 2000);

    [Fact] public void Commit_with_no_kept_source_commits() => Assert.Equal(CommitDecision.Committed, UpdateHandoff.Commit(true, null));
    [Fact] public void Commit_with_a_kept_source_cancels() => Assert.Equal(CommitDecision.Cancelled, UpdateHandoff.Commit(true, "kept"));
    [Fact] public void No_install_requested_is_not_updating() => Assert.Equal(CommitDecision.NotUpdating, UpdateHandoff.Commit(false, null));
    [Fact] public void No_install_requested_stays_not_updating_with_a_kept_source() => Assert.Equal(CommitDecision.NotUpdating, UpdateHandoff.Commit(false, "kept"));

    [Fact]
    public void Several_sources_keep_the_newest()
    {
        var h = Handoff();
        Assert.True(h.Write("a"));
        Assert.True(h.Write("b"));
        Assert.Equal("b", h.Take());
        Assert.Null(h.Take());
        Assert.False(File.Exists(HandoffPath));
        Assert.Empty(Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public void A_source_with_quotes_and_non_ascii_survives()
    {
        var source = "https://x.invalid/a b?q=\"1\"&n=\u00e9";
        var h = Handoff();
        h.Write(source);
        Assert.Equal(source, h.Take());
    }

    [Fact]
    public void Write_replaces_a_file_another_process_has_open()
    {
        var h = Handoff();
        h.Write("a");
        using (var reader = new FileStream(HandoffPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            Assert.True(h.Write("b"));
        }
        Assert.Equal("b", h.Take());
        Assert.Empty(Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public void An_unreadable_file_is_deleted_and_reads_as_nothing()
    {
        File.WriteAllText(HandoffPath, "{ not json");
        Assert.Null(Handoff().Take());
        Assert.False(File.Exists(HandoffPath));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"source\": 5}")]
    [InlineData("{\"source\": \"  \"}")]
    [InlineData("[\"a\"]")]
    public void A_file_without_a_usable_source_is_deleted_and_reads_as_nothing(string json)
    {
        File.WriteAllText(HandoffPath, json);
        Assert.Null(Handoff().Take());
        Assert.False(File.Exists(HandoffPath));
    }

    [Fact]
    public void Take_with_no_file_reads_nothing()
    {
        Assert.Null(Handoff().Take());
    }

    private const int DeadPid = 123;
    private const int LiveOtherPid = 777;

    private HandoffFile Handoff(Func<int, bool> isAlive) => new(HandoffPath, _log.Add) { IsAlive = isAlive };

    [Fact]
    public void Take_and_Delete_remove_stray_temp_and_backup_files_of_dead_processes_but_not_the_other_variants()
    {
        var other = Path.Combine(_dir, "update-handoff-dev.json.5.tmp");
        File.WriteAllText(other, "x");
        File.WriteAllText(HandoffPath + $".{DeadPid}.tmp", "{\"source\":\"s\"}");
        File.WriteAllText(HandoffPath + $".{DeadPid}.take.tmp", "{\"source\":\"s\"}");
        File.WriteAllText(HandoffPath + ".bak", "{\"source\":\"s\"}");
        Assert.Null(Handoff(_ => false).Take());
        Assert.Equal([other], Directory.GetFiles(_dir));

        File.WriteAllText(HandoffPath, "{\"source\":\"s\"}");
        File.WriteAllText(HandoffPath + $".{DeadPid}.tmp", "{\"source\":\"s\"}");
        File.WriteAllText(HandoffPath + ".bak", "{\"source\":\"s\"}");
        Handoff(_ => false).Delete();
        Assert.Equal([other], Directory.GetFiles(_dir));
    }

    [Fact]
    public void A_live_other_process_temp_survives_Take_and_Delete()
    {
        // Another launch's write in flight: its temp is written, not yet put in place.
        var inFlight = HandoffPath + $".{LiveOtherPid}.tmp";
        File.WriteAllText(inFlight, "{\"source\":\"w\"}");
        Assert.Null(Handoff(pid => pid == LiveOtherPid).Take());
        Assert.True(File.Exists(inFlight));
        Handoff(pid => pid == LiveOtherPid).Delete();
        Assert.True(File.Exists(inFlight));

        // The same file once its process is gone is a crash leftover.
        Handoff(_ => false).Take();
        Assert.False(File.Exists(inFlight));
    }

    [Fact]
    public void The_default_liveness_check_keeps_a_running_process_and_sweeps_a_missing_one()
    {
        // pid 4 is the System process, which always runs; the largest pid is never in use.
        var live = HandoffPath + ".4.tmp";
        var dead = HandoffPath + $".{int.MaxValue}.tmp";
        File.WriteAllText(live, "x");
        File.WriteAllText(dead, "x");
        Assert.Null(Handoff().Take());
        Assert.True(File.Exists(live));
        Assert.False(File.Exists(dead));
    }

    [Fact]
    public void A_write_in_flight_survives_a_take_in_the_same_process()
    {
        // Take runs between Write's temp file and its replace: the temp is not swept, the source lands, the next Take gets it.
        var h = new HandoffFile(HandoffPath, _log.Add) { AfterTempWritten = () => Assert.Null(Handoff().Take()) };
        Assert.True(h.Write("w"));
        Assert.Equal("w", Handoff().Take());
    }


    [Fact]
    public void The_log_never_holds_the_source()
    {
        var h = Handoff();
        h.Write("https://x.invalid/secret-stream");
        h.Take();
        Assert.DoesNotContain(_log, l => l.Contains("secret-stream"));
    }

    [Fact]
    public void In_progress_when_the_mutex_exists()
    {
        _probe.Mutex = true;
        Assert.True(UpdateHandoff.InstallInProgress(Pending(), _probe));
        Assert.True(UpdateHandoff.InstallInProgress(null, _probe));
    }

    [Fact]
    public void In_progress_when_marquee_or_setup_runs_with_a_matching_start()
    {
        _probe.Running.Add((100, 1000));
        Assert.True(UpdateHandoff.InstallInProgress(Pending(), _probe));

        _probe.Running.Clear();
        _probe.Running.Add((200, 2000));
        Assert.True(UpdateHandoff.InstallInProgress(Pending(setupPid: 200), _probe));
        Assert.False(UpdateHandoff.InstallInProgress(Pending(), _probe));
    }

    [Fact]
    public void Not_in_progress_for_a_reused_pid_or_when_all_is_gone()
    {
        Assert.False(UpdateHandoff.InstallInProgress(Pending(setupPid: 200), _probe));
        Assert.False(UpdateHandoff.InstallInProgress(null, _probe));

        _probe.Running.Add((100, 1001));
        _probe.Running.Add((200, 2001));
        Assert.False(UpdateHandoff.InstallInProgress(Pending(setupPid: 200), _probe));
    }

    [Fact]
    public void A_launch_during_an_install_hands_off_and_after_update_does_not()
    {
        _probe.Running.Add((100, 1000));
        Assert.Equal(LaunchRoute.HandOffAndExit, UpdateHandoff.AtLaunch(Pending(), afterUpdate: false, _probe));
        Assert.Equal(LaunchRoute.Normal, UpdateHandoff.AtLaunch(Pending(), afterUpdate: true, _probe));
    }

    [Fact]
    public void A_launch_with_no_install_in_progress_is_normal()
    {
        Assert.Equal(LaunchRoute.Normal, UpdateHandoff.AtLaunch(Pending(setupPid: 200), afterUpdate: false, _probe));
        Assert.Equal(LaunchRoute.Normal, UpdateHandoff.AtLaunch(null, afterUpdate: false, _probe));
    }

    [Fact]
    public void The_mutex_still_routes_a_launch_when_the_store_reads_no_record()
    {
        // update.json unreadable: Load() gives Pending null, and the mutex alone decides.
        _probe.Mutex = true;
        Assert.Equal(LaunchRoute.HandOffAndExit, UpdateHandoff.AtLaunch(null, false, _probe));
    }

    [Fact]
    public async Task After_update_plays_the_newest_then_reads_again_after_setup_exits()
    {
        _probe.Running.Add((200, 2000));
        var h = Handoff();
        h.Write("a");
        var played = new List<string>();
        var t = UpdateHandoff.AfterUpdateAsync(Pending(setupPid: 200), _probe, h, played.Add, default);
        await Guard.WaitUntilAsync(() => played.Count == 1, "first");
        Assert.False(t.IsCompleted);
        h.Write("b");
        _probe.Exit(200);
        await Guard.CompletedAsync(t, "after update");
        Assert.Equal(new[] { "a", "b" }, played);
        Assert.False(File.Exists(HandoffPath));
    }

    [Fact]
    public async Task After_update_with_nothing_handed_off_plays_nothing()
    {
        _probe.Running.Add((200, 2000));
        var played = new List<string>();
        var t = UpdateHandoff.AfterUpdateAsync(Pending(setupPid: 200), _probe, Handoff(), played.Add, default);
        _probe.Exit(200);
        await Guard.CompletedAsync(t, "after update");
        Assert.Empty(played);
    }

    [Fact]
    public async Task After_update_with_no_setup_pid_reads_once()
    {
        var h = Handoff();
        h.Write("a");
        var played = new List<string>();
        // A source arrives while the first one is being played: with no setup process there is no second read.
        void Play(string s) { played.Add(s); if (played.Count == 1) h.Write("b"); }
        await Guard.CompletedAsync(UpdateHandoff.AfterUpdateAsync(Pending(), _probe, h, Play, default), "after update");
        Assert.Equal(new[] { "a" }, played);
        Assert.Equal("b", h.Take());
    }

    [Fact]
    public async Task After_update_when_setup_is_already_gone_still_reads_again()
    {
        var h = Handoff();
        h.Write("a");
        var played = new List<string>();
        void Play(string s) { played.Add(s); if (played.Count == 1) h.Write("b"); }
        // Setup is not running (the wait is null): the second read still happens.
        await Guard.CompletedAsync(UpdateHandoff.AfterUpdateAsync(Pending(setupPid: 200), _probe, h, Play, default), "after update");
        Assert.Equal(new[] { "a", "b" }, played);
    }

    [Fact]
    public async Task After_update_reads_again_when_the_wait_fails()
    {
        _probe.Running.Add((200, 2000));
        _probe.WaitFault = new InvalidOperationException("no handle");
        var h = Handoff();
        h.Write("a");
        var played = new List<string>();
        void Play(string s) { played.Add(s); if (played.Count == 1) h.Write("b"); }
        await Guard.CompletedAsync(UpdateHandoff.AfterUpdateAsync(Pending(setupPid: 200), _probe, h, Play, default), "after update");
        Assert.Equal(new[] { "a", "b" }, played);
    }

    [Fact]
    public async Task The_real_probe_wait_stays_cancelled_for_a_cancelled_token()
    {
        // The current process never exits, so only a
        // pre-cancelled token is safe here: a cancellation is not an exit, so it stays cancelled.
        using var me = Process.GetCurrentProcess();
        var probe = new WindowsInstallProbe(ignoreMutex: true);
        var wait = probe.WaitForExitAsync(me.Id, me.StartTime.ToFileTimeUtc(), new CancellationToken(true));
        Assert.NotNull(wait);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait!);
    }

    [Fact]
    public async Task After_update_stops_waiting_when_cancelled_and_does_not_read_again()
    {
        _probe.Running.Add((200, 2000));
        var h = Handoff();
        var played = new List<string>();
        using var cts = new CancellationTokenSource();
        var t = UpdateHandoff.AfterUpdateAsync(Pending(setupPid: 200), _probe, h, played.Add, cts.Token);
        h.Write("b");
        cts.Cancel();
        await Guard.CompletedAsync(t, "after update");
        Assert.Empty(played);
        Assert.Equal("b", h.Take());
    }

    [Fact]
    public void A_failed_start_clears_the_record_and_returns_the_newest_source()
    {
        var store = Store();
        Assert.True(store.Change(s => s with { Pending = Pending(setupPid: 200), NoticeShown = true }));
        var h = Handoff();
        h.Write("old");
        h.Write("s");
        Assert.Equal("s", UpdateHandoff.OnStartFailed(store, h));
        var after = store.Load();
        Assert.Null(after.Pending);
        Assert.True(after.NoticeShown);
        Assert.False(File.Exists(HandoffPath));
    }

    [Fact]
    public void A_failed_start_with_no_source_returns_null()
    {
        var store = Store();
        store.Change(s => s with { Pending = Pending() });
        Assert.Null(UpdateHandoff.OnStartFailed(store, Handoff()));
        Assert.Null(store.Load().Pending);
    }

    // The real probe, limited to facts that touch no mutex and no other process: this one.
    [Fact]
    public void The_real_probe_reads_a_missing_process_as_not_running()
    {
        var probe = new WindowsInstallProbe(ignoreMutex: true);
        Assert.False(probe.IsRunning(int.MaxValue, 1));
        Assert.Null(probe.WaitForExitAsync(int.MaxValue, 1, default));
        Assert.False(probe.SetupMutexExists());
    }

    [Fact]
    public void The_real_probe_matches_a_process_by_its_start_time()
    {
        using var me = Process.GetCurrentProcess();
        var start = me.StartTime.ToFileTimeUtc();
        var probe = new WindowsInstallProbe(ignoreMutex: true);
        Assert.True(probe.IsRunning(me.Id, start));
        Assert.False(probe.IsRunning(me.Id, start + 1));
        Assert.Null(probe.WaitForExitAsync(me.Id, start + 1, default));
        Assert.NotNull(probe.WaitForExitAsync(me.Id, start, new CancellationToken(true)));
    }
}
