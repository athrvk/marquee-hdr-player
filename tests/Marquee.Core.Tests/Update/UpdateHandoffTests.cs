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

    private static readonly DateTime WrittenAt = new(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);

    private HandoffFile Handoff(Func<int, DateTime?> processStart) => new(HandoffPath, _log.Add) { ProcessStart = processStart };

    // A temp "written" at WrittenAt, as another launch's write in flight would leave it.
    private string TempOf(int pid, string kind = "")
    {
        var f = HandoffPath + $".{pid}{kind}.tmp";
        File.WriteAllText(f, "{\"source\":\"w\"}");
        File.SetLastWriteTimeUtc(f, WrittenAt);
        return f;
    }

    [Fact]
    public void Take_and_Delete_remove_stray_temp_and_backup_files_of_dead_processes_but_not_the_other_variants()
    {
        var other = Path.Combine(_dir, "update-handoff-dev.json.5.tmp");
        File.WriteAllText(other, "x");
        File.WriteAllText(HandoffPath + $".{DeadPid}.tmp", "{\"source\":\"s\"}");
        File.WriteAllText(HandoffPath + $".{DeadPid}.take.tmp", "{\"source\":\"s\"}");
        File.WriteAllText(HandoffPath + $".{DeadPid}.bak", "{\"source\":\"s\"}");
        File.WriteAllText(HandoffPath + ".bak", "{\"source\":\"s\"}");
        Assert.Null(Handoff(_ => null).Take());
        Assert.Equal([other], Directory.GetFiles(_dir));

        File.WriteAllText(HandoffPath, "{\"source\":\"s\"}");
        File.WriteAllText(HandoffPath + $".{DeadPid}.tmp", "{\"source\":\"s\"}");
        File.WriteAllText(HandoffPath + $".{DeadPid}.bak", "{\"source\":\"s\"}");
        Handoff(_ => null).Delete();
        Assert.Equal([other], Directory.GetFiles(_dir));
    }

    [Fact]
    public void A_backup_follows_the_live_pid_rule_of_the_temps()
    {
        // Per-process backups: a dead process's is a crash leftover holding a source; a live writer's (started before the
        // file's last write) is left for that writer, which deletes its own.
        var dead = HandoffPath + $".{DeadPid}.bak";
        var live = HandoffPath + $".{LiveOtherPid}.bak";
        var own = AtomicFile.BackupOf(HandoffPath);
        foreach (var f in new[] { dead, live, own })
        {
            File.WriteAllText(f, "{\"source\":\"s\"}");
            File.SetLastWriteTimeUtc(f, WrittenAt);
        }
        Func<int, DateTime?> started = pid => pid == LiveOtherPid || pid == Environment.ProcessId ? WrittenAt.AddHours(-1) : null;
        Assert.Null(Handoff(started).Take());
        Assert.False(File.Exists(dead));
        Assert.True(File.Exists(live));
        Assert.False(File.Exists(own)); // this process's own backup is never a write in flight once Take runs
    }

    [Fact]
    public void Two_writers_use_their_own_backup_names()
    {
        // Another launch's backup, held open by a reader of the old content, never blocks this launch's write.
        var h = Handoff(_ => null);
        Assert.True(h.Write("a"));
        var theirs = HandoffPath + $".{LiveOtherPid}.bak";
        using (new FileStream(theirs, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        using (new FileStream(HandoffPath + ".bak", FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.True(h.Write("b"));
        }
        Assert.Equal("b", h.Take());
    }


    [Fact]
    public void A_temp_of_a_process_that_started_before_it_was_written_survives_Take_and_Delete()
    {
        // Another launch's write in flight: its temp is written, not yet put in place.
        var inFlight = TempOf(LiveOtherPid);
        Func<int, DateTime?> started = pid => pid == LiveOtherPid ? WrittenAt.AddHours(-1) : null;
        Assert.Null(Handoff(started).Take());
        Assert.True(File.Exists(inFlight));
        Handoff(started).Delete();
        Assert.True(File.Exists(inFlight));

        // The same file once its process is gone is a crash leftover.
        Handoff(_ => null).Take();
        Assert.False(File.Exists(inFlight));
    }

    [Fact]
    public void A_temp_of_a_process_that_started_after_it_was_written_is_swept()
    {
        // A crash left the temp; its pid now belongs to a newer process, which may run until reboot.
        var stale = TempOf(LiveOtherPid);
        var staleTake = TempOf(LiveOtherPid, ".take");
        Assert.Null(Handoff(_ => WrittenAt.AddHours(1)).Take());
        Assert.False(File.Exists(stale));
        Assert.False(File.Exists(staleTake));
    }

    [Fact]
    public void A_temp_of_a_process_whose_start_cannot_be_read_is_swept()
    {
        // A protected process: running, but its start time is unreadable (the seam's null).
        var stale = TempOf(4);
        Handoff(_ => null).Delete();
        Assert.False(File.Exists(stale));
    }

    [Fact]
    public void The_default_start_time_is_real_for_this_process_and_null_for_a_missing_one()
    {
        using var me = Process.GetCurrentProcess();
        Assert.Equal(me.StartTime.ToUniversalTime(), HandoffFile.ProcessStartUtc(me.Id));
        Assert.Null(HandoffFile.ProcessStartUtc(int.MaxValue));
        var dead = HandoffPath + $".{int.MaxValue}.tmp";
        File.WriteAllText(dead, "x");
        Assert.Null(Handoff().Take());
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
    public void A_launch_that_hands_off_exits_once_its_source_is_written()
    {
        Assert.True(UpdateHandoff.HandOffAtLaunch("https://example.test/a.mkv", Handoff()));
        Assert.Equal("https://example.test/a.mkv", Handoff().Take());
    }

    [Fact]
    public void A_launch_with_no_source_exits_and_writes_nothing()
    {
        Assert.True(UpdateHandoff.HandOffAtLaunch(null, Handoff()));
        Assert.False(File.Exists(HandoffPath));
    }

    [Fact]
    public void A_failed_hand_off_write_launches_normally()
    {
        // The design's failure row: a hand-off that can't be written is treated as no install in progress.
        Directory.CreateDirectory(HandoffPath); // the target is a directory, so the write fails
        Assert.False(UpdateHandoff.HandOffAtLaunch("https://example.test/a.mkv", Handoff()));
        Assert.Contains(_log, l => l.StartsWith("update: hand-off not written (", StringComparison.Ordinal));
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
    public async Task After_update_with_no_pending_record_takes_once_and_plays()
    {
        var h = Handoff();
        h.Write("a");
        var played = new List<string>();
        void Play(string s) { played.Add(s); if (played.Count == 1) h.Write("b"); }
        await Guard.CompletedAsync(UpdateHandoff.AfterUpdateAsync(null, _probe, h, Play, default), "after update");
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
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait!.WaitAsync(Guard.HangGuard));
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

    // A failed start, as UpdateLaunch.Abandon composes it through SingleInstance.AbandonUpdate: ForgetPending first (before the
    // key is released), then Take (once it is released).
    [Fact]
    public void A_failed_start_clears_the_record_then_takes_the_newest_source()
    {
        var store = Store();
        Assert.True(store.Change(s => s with { Pending = Pending(setupPid: 200), NoticeShown = true }));
        var h = Handoff();
        h.Write("old");
        h.Write("s");
        Assert.True(UpdateHandoff.ForgetPending(store));
        Assert.Equal("s", h.Take());
        var after = store.Load();
        Assert.Null(after.Pending);
        Assert.True(after.NoticeShown);
        Assert.False(File.Exists(HandoffPath));
    }

    [Fact]
    public void A_failed_start_with_no_source_takes_nothing()
    {
        var store = Store();
        store.Change(s => s with { Pending = Pending() });
        Assert.True(UpdateHandoff.ForgetPending(store));
        Assert.Null(Handoff().Take());
        Assert.Null(store.Load().Pending);
    }

    [Fact]
    public void Forgetting_the_record_keeps_the_ready_installer_and_the_hand_off()
    {
        // An abandon that can't release the key clears the record but never takes: the source waits on disk for the next launch.
        var store = Store();
        var ready = new ReadyInstaller("0.10.1", "Marquee-0.10.1-setup.exe", new string('a', 64), 5);
        Assert.True(store.Change(s => s with { Pending = Pending(setupPid: 200), Ready = ready }));
        var h = Handoff();
        Assert.True(h.Write("s"));
        Assert.True(UpdateHandoff.ForgetPending(store));
        var after = store.Load();
        Assert.Null(after.Pending);
        Assert.Equal(ready, after.Ready);
        Assert.Equal("s", h.Take());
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
