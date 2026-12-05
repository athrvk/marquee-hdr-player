using Marquee.Core.Tests.IO;
using Marquee.Core.Update;

namespace Marquee.Core.Tests.Update;

public sealed class UpdateStartupTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "marquee-update-startup-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly FakeInstallProbe _probe = new();
    private readonly List<string> _log = [];
    private readonly List<string> _played = [];
    private readonly UpdateStore _store;
    private readonly HandoffFile _handoff;

    public UpdateStartupTests()
    {
        Directory.CreateDirectory(Updates);
        _store = new UpdateStore(Path.Combine(_dir, "update.json"), _log.Add);
        _handoff = new HandoffFile(HandoffPath, _log.Add);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private string Updates => Path.Combine(_dir, "updates");
    private string HandoffPath => Path.Combine(_dir, "update-handoff.json");
    private string InUpdates(string name) => Path.Combine(Updates, name);

    private static ReleaseVersion V(string s) => ReleaseVersion.TryParse(s, out var v) ? v : throw new ArgumentException(s);

    private void Record(string version = "0.10.1", string from = "0.10.0", int? setupPid = null)
        => Assert.True(_store.Change(s => s with
        {
            Pending = new PendingInstall(version, from, 4242, 1000, setupPid, setupPid is null ? null : 2000),
            Ready = new ReadyInstaller(version, $"Marquee-{version}-setup.exe", new string('a', 64), 10),
        }));

    private void Put(string name) => File.WriteAllText(InUpdates(name), "x");

    private Task<VerdictResult?> Run(string running, bool afterUpdate = false, StartupLaunch launch = StartupLaunch.NoSource, UpdateStore? store = null,
        Action<string>? delete = null, CancellationToken ct = default)
        => UpdateStartup.RunAsync(store ?? _store, _probe, _handoff, V(running), Updates, afterUpdate, launch, _played.Add, _log.Add,
            ct, delete);

    [Fact]
    public async Task While_the_install_runs_nothing_is_taken_deleted_or_swept()
    {
        Record();
        Put("Marquee-0.10.1-setup.exe");
        Put("stray.part");
        Assert.True(_handoff.Write("https://example.invalid/film"));
        _probe.Mutex = true;

        var r = await Guard.ResultAsync(Run("0.10.0"), "startup");

        Assert.Equal(VerdictKind.InstallRunning, r!.Kind);
        Assert.Empty(_played);
        Assert.True(File.Exists(HandoffPath));
        Assert.True(File.Exists(InUpdates("stray.part")));
        Assert.NotNull(_store.Load().Pending);
        Assert.DoesNotContain(_log, l => l.StartsWith("update: swept", StringComparison.Ordinal));
    }

    [Fact]
    public async Task While_the_install_runs_a_launch_with_a_source_leaves_the_hand_off_alone()
    {
        Record();
        Assert.True(_handoff.Write("https://example.invalid/film"));
        _probe.Mutex = true;

        await Guard.ResultAsync(Run("0.10.0", launch: StartupLaunch.WithSource), "startup");

        Assert.True(File.Exists(HandoffPath));
    }

    [Fact]
    public async Task A_failed_install_keeps_its_log_and_the_sweep_deletes_the_rest()
    {
        Record();
        Put("Marquee-0.10.1-setup.exe");
        Put("setup-0.10.1.log");
        Put("Marquee-0.10.1-setup.exe.part");

        var r = await Guard.ResultAsync(Run("0.10.0"), "startup");

        Assert.Equal(VerdictKind.Failed, r!.Kind);
        // The sweep read the state after the verdict: the failure counted, the ready installer cleared.
        Assert.Equal(["setup-0.10.1.log"], Directory.GetFiles(Updates).Select(Path.GetFileName));
        Assert.Contains("update: swept 2 file(s), 0 left in use", _log);
    }

    [Fact]
    public async Task An_installed_verdict_is_returned_and_the_installer_swept()
    {
        Record();
        Put("Marquee-0.10.1-setup.exe");

        var r = await Guard.ResultAsync(Run("0.10.1"), "startup");

        Assert.Equal(new VerdictResult(VerdictKind.Installed, "0.10.1", "0.10.0", 0), r);
        Assert.Empty(Directory.GetFiles(Updates));
        Assert.Contains("update: swept 1 file(s), 0 left in use", _log);
    }

    [Fact]
    public async Task A_kept_ready_installer_survives_the_sweep()
    {
        Assert.True(_store.Change(s => s with { Ready = new ReadyInstaller("0.10.1", "Marquee-0.10.1-setup.exe", new string('a', 64), 10) }));
        Put("Marquee-0.10.1-setup.exe");

        var r = await Guard.ResultAsync(Run("0.10.0"), "startup");

        Assert.Null(r);
        Assert.True(File.Exists(InUpdates("Marquee-0.10.1-setup.exe")));
        Assert.DoesNotContain(_log, l => l.StartsWith("update: swept", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_unreadable_state_skips_the_sweep()
    {
        Assert.True(_store.Change(s => s with { Ready = new ReadyInstaller("0.10.1", "Marquee-0.10.1-setup.exe", new string('a', 64), 10) }));
        Put("Marquee-0.10.1-setup.exe");
        var locked = new UpdateStore(_store.Path, _log.Add) { OpenRead = _ => throw new IOException("sharing violation") };

        var r = await Guard.ResultAsync(Run("0.10.0", store: locked), "startup");

        Assert.Null(r);
        Assert.True(File.Exists(InUpdates("Marquee-0.10.1-setup.exe")));
        Assert.Contains("update: sweep skipped (state unreadable)", _log);
    }

    [Fact]
    public async Task A_sweep_that_throws_is_logged_and_the_startup_goes_on()
    {
        Put("stray.part");
        Assert.True(_handoff.Write("https://example.invalid/film"));

        var r = await Guard.ResultAsync(Run("0.10.0", delete: _ => throw new InvalidOperationException()), "startup");

        Assert.Null(r);
        Assert.Contains("update: sweep failed (InvalidOperationException)", _log);
        Assert.Equal(["https://example.invalid/film"], _played);
    }

    [Fact]
    public async Task Files_in_use_are_counted_as_left()
    {
        Put("stray.part");
        Put("other.tmp");

        await Guard.ResultAsync(Run("0.10.0", delete: p =>
        {
            if (p.EndsWith(".part", StringComparison.Ordinal)) throw new IOException("in use");
            File.Delete(p);
        }), "startup");

        Assert.Contains("update: swept 1 file(s), 1 left in use", _log);
    }

    [Fact]
    public async Task A_launch_with_no_source_plays_the_handed_off_one()
    {
        Assert.True(_handoff.Write("https://example.invalid/film"));

        await Guard.ResultAsync(Run("0.10.0"), "startup");

        Assert.Equal(["https://example.invalid/film"], _played);
        Assert.False(File.Exists(HandoffPath));
    }

    [Fact]
    public async Task A_launch_with_no_source_and_no_hand_off_plays_nothing()
    {
        await Guard.ResultAsync(Run("0.10.0"), "startup");

        Assert.Empty(_played);
    }

    [Fact]
    public async Task A_launch_with_its_own_source_deletes_the_hand_off()
    {
        Assert.True(_handoff.Write("https://example.invalid/film"));

        await Guard.ResultAsync(Run("0.10.0", launch: StartupLaunch.WithSource), "startup");

        Assert.Empty(_played);
        Assert.False(File.Exists(HandoffPath));
    }

    [Fact]
    public async Task A_launch_whose_arguments_failed_keeps_the_hand_off_for_the_next_sourceless_launch()
    {
        Assert.True(_handoff.Write("https://example.invalid/film"));
        var before = File.ReadAllBytes(HandoffPath);

        await Guard.ResultAsync(Run("0.10.0", launch: StartupLaunch.ArgumentError), "error launch");

        // Neither taken nor deleted: the film pressed Play on during the install is never lost (O1).
        Assert.Empty(_played);
        Assert.True(File.Exists(HandoffPath));
        Assert.Equal(before, File.ReadAllBytes(HandoffPath));

        await Guard.ResultAsync(Run("0.10.0"), "sourceless launch");

        Assert.Equal(["https://example.invalid/film"], _played);
        Assert.False(File.Exists(HandoffPath));
    }

    [Fact]
    public async Task After_an_update_the_hand_off_plays_then_the_verdict_comes_once_setup_has_exited()
    {
        Record(setupPid: 77);
        _probe.Running.Add((77, 2000));
        Assert.True(_handoff.Write("https://example.invalid/first"));

        var t = Run("0.10.1", afterUpdate: true);
        // Setup still runs: the first source has played, and no verdict yet (the record stays).
        await Guard.WaitUntilAsync(() => _played.Count == 1, "first play");
        Assert.False(t.IsCompleted);
        Assert.NotNull(_store.Load().Pending);
        Assert.True(_handoff.Write("https://example.invalid/second"));
        _probe.Exit(77);

        var r = await Guard.ResultAsync(t, "startup");

        Assert.Equal(VerdictKind.Installed, r!.Kind);
        Assert.Equal(["https://example.invalid/first", "https://example.invalid/second"], _played);
        Assert.Null(_store.Load().Pending);
    }

    [Fact]
    public async Task After_an_update_a_cancelled_wait_decides_nothing()
    {
        Record(setupPid: 77);
        _probe.Running.Add((77, 2000));
        using var cts = new CancellationTokenSource();

        var t = Run("0.10.1", afterUpdate: true, ct: cts.Token);
        cts.Cancel();
        var r = await Guard.ResultAsync(t, "startup");

        Assert.Null(r);
        Assert.NotNull(_store.Load().Pending);
    }
}
