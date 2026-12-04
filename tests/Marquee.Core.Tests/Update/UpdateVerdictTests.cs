using Marquee.Core.Update;

namespace Marquee.Core.Tests.Update;

public sealed class UpdateVerdictTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "marquee-update-verdict-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly FakeInstallProbe _probe = new();
    private readonly List<string> _log = [];
    private readonly UpdateStore _store;

    public UpdateVerdictTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new UpdateStore(Path.Combine(_dir, "update.json"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static ReleaseVersion V(string s) => ReleaseVersion.TryParse(s, out var v) ? v : throw new ArgumentException(s);

    private static string Hex() => new('a', 64);

    private static ReadyInstaller Ready(string version) => new(version, $"Marquee-{version}-setup.exe", Hex(), 10);

    private void Record(string version = "0.10.1", string from = "0.10.0", ReadyInstaller? ready = null,
        IReadOnlyDictionary<string, int>? failed = null)
        => Assert.True(_store.Change(s => s with
        {
            Pending = new PendingInstall(version, from, 4242, 133000000000000000L),
            Ready = ready ?? Ready(version),
            FailedInstalls = failed ?? s.FailedInstalls,
        }));

    private VerdictResult? Decide(string running) => UpdateVerdict.Decide(_store, _probe, V(running), _log.Add);

    [Fact]
    public void No_record_no_verdict() => Assert.Null(Decide("0.10.0"));

    [Fact]
    public void While_setup_runs_no_verdict_and_the_record_stays()
    {
        Record();
        _probe.Mutex = true;
        Assert.Equal(VerdictKind.InstallRunning, Decide("0.10.0")!.Kind);
        var state = _store.Load();
        Assert.NotNull(state.Pending);
        Assert.NotNull(state.Ready);
        Assert.Null(state.FailedInstalls?.GetValueOrDefault("0.10.1"));
        Assert.Contains("update: install in progress, no verdict yet", _log);
    }

    [Fact]
    public void A_process_from_the_record_still_running_is_no_verdict_either()
    {
        Record();
        _probe.Running.Add((4242, 133000000000000000L));
        Assert.Equal(VerdictKind.InstallRunning, Decide("0.10.0")!.Kind);
        Assert.NotNull(_store.Load().Pending);
    }

    [Fact]
    public void Ended_and_running_the_new_version_is_installed()
    {
        Record();
        var r = Decide("0.10.1")!;
        Assert.Equal(new VerdictResult(VerdictKind.Installed, "0.10.1", "0.10.0", 0), r);
        var state = _store.Load();
        Assert.Null(state.Pending);
        Assert.Null(state.Ready);
        Assert.Null(state.FailedInstalls);
        Assert.Contains("update: installed 0.10.1 (was 0.10.0)", _log);
    }

    [Fact]
    public void Ended_and_running_the_old_version_failed_and_counts()
    {
        Record();
        var first = Decide("0.10.0")!;
        Assert.Equal(new VerdictResult(VerdictKind.Failed, "0.10.1", "0.10.0", 1), first);
        var state = _store.Load();
        Assert.Null(state.Pending);
        Assert.Null(state.Ready);
        Assert.Equal(1, state.FailedCount("0.10.1"));
        Assert.Contains("update: 0.10.1 did not install, still 0.10.0 (attempt 1, installer log kept)", _log);

        Record();
        var second = Decide("0.10.0")!;
        Assert.Equal(2, second.Attempt);
        Assert.Equal(2, _store.Load().FailedCount("0.10.1"));
    }

    [Fact]
    public void Anything_else_is_superseded_quietly()
    {
        Record();
        var r = Decide("0.11.0")!;
        Assert.Equal(VerdictKind.Superseded, r.Kind);
        var state = _store.Load();
        Assert.Null(state.Pending);
        Assert.Null(state.Ready);
        Assert.Null(state.FailedInstalls);
    }

    [Fact]
    public void A_state_file_that_cannot_be_read_applies_nothing()
    {
        Record();
        var path = _store.Path;
        var before = File.ReadAllBytes(path);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Null(Decide("0.10.0"));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(0, _store.Load().FailedCount("0.10.1"));
    }

    [Fact]
    public void A_change_that_is_refused_returns_no_verdict_and_keeps_the_record()
    {
        Record();
        var reads = 0;
        var flaky = new UpdateStore(_store.Path, _log.Add)
        {
            // The first read (the look at the record) works; the read inside the change fails.
            OpenRead = p => ++reads == 1
                ? new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)
                : throw new UnauthorizedAccessException(),
        };
        var r = UpdateVerdict.Decide(flaky, _probe, V("0.10.0"), _log.Add)!;
        Assert.Equal(VerdictKind.InstallRunning, r.Kind);
        var state = _store.Load();
        Assert.NotNull(state.Pending);
        Assert.NotNull(state.Ready);
        Assert.Equal(0, state.FailedCount("0.10.1"));
        Assert.Single(_log, l => l.StartsWith("update: verdict not applied", StringComparison.Ordinal));
    }

    [Fact]
    public void A_second_decide_after_a_failure_finds_nothing_and_does_not_count_again()
    {
        Record();
        Assert.Equal(1, Decide("0.10.0")!.Attempt);
        _log.Clear();
        Assert.Null(Decide("0.10.0"));
        Assert.Equal(1, _store.Load().FailedCount("0.10.1"));
        Assert.Empty(_log);
    }

    [Fact]
    public void A_record_cleared_between_the_look_and_the_change_is_not_counted()
    {
        Record();
        var reads = 0;
        var racing = new UpdateStore(_store.Path, _log.Add)
        {
            // The first read is the look at the record. Before the change's read, the other decide finishes its work.
            OpenRead = p =>
            {
                if (++reads == 2) Assert.True(_store.Change(s => s with { Pending = null, Ready = null }));
                return new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            },
        };
        _log.Clear();
        Assert.Null(UpdateVerdict.Decide(racing, _probe, V("0.10.0"), _log.Add));
        Assert.Equal(0, _store.Load().FailedCount("0.10.1"));
        Assert.DoesNotContain(_log, l => l.Contains("did not install", StringComparison.Ordinal));
    }

    [Fact]
    public void A_different_record_in_place_at_the_change_is_left_alone()
    {
        Record();
        var reads = 0;
        var racing = new UpdateStore(_store.Path, _log.Add)
        {
            OpenRead = p =>
            {
                if (++reads == 2) Record("0.10.2");
                return new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            },
        };
        Assert.Null(UpdateVerdict.Decide(racing, _probe, V("0.10.0"), _log.Add));
        Assert.Equal("0.10.2", _store.Load().Pending!.Version);
        Assert.Null(_store.Load().FailedInstalls);
    }

    [Fact]
    public void The_log_lines_show_versions_and_no_paths()
    {
        Record();
        Decide("0.10.0");
        Assert.All(_log, l => Assert.DoesNotContain(Path.DirectorySeparatorChar, l));
    }

    private string Updates => Path.Combine(_dir, "updates");

    private void Touch(string name) => File.WriteAllText(Path.Combine(Updates, name), "x");

    private IEnumerable<string> Names() => Directory.GetFiles(Updates).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal)!;

    [Fact]
    public void The_sweep_keeps_the_ready_installer_and_the_newest_failed_log_and_leaves_a_file_in_use()
    {
        Directory.CreateDirectory(Updates);
        foreach (var n in new[] { "Marquee-0.10.1-setup.exe", "setup-0.10.0.log", "setup-0.10.1.log", "x.part", "old.exe" }) Touch(n);
        var state = new UpdateState(
            Ready: Ready("0.10.1"),
            FailedInstalls: new Dictionary<string, int> { ["0.10.0"] = 1, ["0.10.1"] = 1 });

        var result = UpdateVerdict.Sweep(Updates, state, V("0.10.0"), p =>
        {
            if (Path.GetFileName(p) == "old.exe") throw new IOException("in use");
            File.Delete(p);
        });

        Assert.Equal((2, 1), result);
        Assert.Equal(["Marquee-0.10.1-setup.exe", "old.exe", "setup-0.10.1.log"], Names());
    }

    [Fact]
    public void A_file_that_is_denied_counts_as_left()
    {
        Directory.CreateDirectory(Updates);
        Touch("a.tmp");
        var result = UpdateVerdict.Sweep(Updates, new UpdateState(), V("0.10.0"), _ => throw new UnauthorizedAccessException());
        Assert.Equal((0, 1), result);
    }

    [Fact]
    public void The_sweep_drops_a_ready_installer_that_is_no_longer_newer()
    {
        Directory.CreateDirectory(Updates);
        Touch("Marquee-0.10.1-setup.exe");
        var state = new UpdateState(Ready: Ready("0.10.1"));
        Assert.Equal((1, 0), UpdateVerdict.Sweep(Updates, state, V("0.10.1"), File.Delete));
        Assert.Empty(Names());
    }

    [Fact]
    public void The_sweep_drops_a_ready_installer_whose_version_is_skipped()
    {
        Directory.CreateDirectory(Updates);
        Touch("Marquee-0.10.1-setup.exe");
        var state = new UpdateState(Ready: Ready("0.10.1"), SkippedVersion: "0.10.1");
        Assert.Equal((1, 0), UpdateVerdict.Sweep(Updates, state, V("0.10.0"), File.Delete));
    }

    [Fact]
    public void The_newest_failed_version_is_the_highest_not_the_last_listed()
    {
        Directory.CreateDirectory(Updates);
        foreach (var n in new[] { "setup-0.9.0.log", "setup-0.10.2.log", "setup-0.10.10.log" }) Touch(n);
        var failed = new Dictionary<string, int> { ["0.10.10"] = 1, ["0.9.0"] = 1, ["0.10.2"] = 1, ["junk"] = 1 };
        var result = UpdateVerdict.Sweep(Updates, new UpdateState(FailedInstalls: failed), V("0.10.0"), File.Delete);
        Assert.Equal((2, 0), result);
        Assert.Equal(["setup-0.10.10.log"], Names());
    }

    [Fact]
    public void A_missing_updates_folder_sweeps_nothing()
        => Assert.Equal((0, 0), UpdateVerdict.Sweep(Path.Combine(_dir, "missing"), new UpdateState(), V("0.10.0"), File.Delete));
}
