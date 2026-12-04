using System.Text.Json.Nodes;
using Marquee.Core.Tests.IO;
using Marquee.Core.Update;
using Microsoft.Extensions.Time.Testing;

namespace Marquee.Core.Tests.Update;

public sealed class UpdateCheckerTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 10, 30, 0, TimeSpan.Zero);
    private const UpdateKind Installed = UpdateKind.Installed;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "marquee-update-checker-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly FakeGitHub _fake = new();
    private readonly FakeTimeProvider _clock = new(T0);
    private readonly List<string> _log = [];
    private readonly UpdateStore _store;
    private bool? _setting = true;

    public UpdateCheckerTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new UpdateStore(Path.Combine(_dir, "update.json"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static ReleaseVersion V(string v) => ReleaseVersion.TryParse(v, out var r) ? r : throw new ArgumentException(v);

    private static CachedRelease Latest(string version, bool setup = true, bool sums = true) => new(
        version, "v" + version, GitHubReleaseFeed.ReleasePageUrl("v" + version),
        setup ? new ReleaseAsset($"Marquee-{version}-setup.exe", GitHubReleaseFeed.AssetUrl("v" + version, $"Marquee-{version}-setup.exe"), 1000, null) : null,
        sums ? new ReleaseAsset("SHA256SUMS", GitHubReleaseFeed.AssetUrl("v" + version, "SHA256SUMS"), 100, null) : null);

    private static UpdateOffer? Decide(CachedRelease? latest, UpdateKind kind, string current, UpdateState state, Func<string, bool>? exists = null)
        => UpdateChecker.Decide(latest, kind, V(current), state, exists ?? (_ => false));

    private UpdateChecker Checker(UpdateKind kind = Installed, bool devSeam = false, string current = "0.10.0")
        => new(new GitHubReleaseFeed(UpdateHttp.CreateClient(_fake), _clock, _log.Add), _store, () => _setting, _clock, kind, V(current),
            devSeam, Path.Combine(_dir, "updates"), _log.Add);

    private void Serve(string version = "0.10.1")
    {
        var tag = "v" + version;
        var body = new JsonObject
        {
            ["tag_name"] = tag,
            ["draft"] = false,
            ["prerelease"] = false,
            ["html_url"] = GitHubReleaseFeed.ReleasePageUrl(tag),
            ["assets"] = new JsonArray(
                new JsonObject
                {
                    ["name"] = $"Marquee-{version}-setup.exe",
                    ["browser_download_url"] = GitHubReleaseFeed.AssetUrl(tag, $"Marquee-{version}-setup.exe"),
                    ["size"] = 1000,
                },
                new JsonObject
                {
                    ["name"] = "SHA256SUMS",
                    ["browser_download_url"] = GitHubReleaseFeed.AssetUrl(tag, "SHA256SUMS"),
                    ["size"] = 100,
                }),
        };
        _fake.Respond(GitHubReleaseFeed.LatestUrl, 200, body.ToJsonString());
    }

    // ---- Decide: the design's decision table ----

    [Fact]
    public void Newer_is_offered()
    {
        var o = Decide(Latest("0.10.1"), Installed, "0.10.0", new())!;
        Assert.Equal(V("0.10.1"), o.Version);
        Assert.Equal(V("0.10.0"), o.Current);
        Assert.Equal("v0.10.1", o.Tag);
        Assert.False(o.PageOnly);
        Assert.False(o.FailedHere);
        Assert.NotNull(o.Setup);
        Assert.NotNull(o.Sums);
        Assert.Null(o.Ready);
    }

    [Fact]
    public void Nothing_cached_offers_nothing() => Assert.Null(Decide(null, Installed, "0.10.0", new()));

    [Theory]
    [InlineData("0.10.0")]
    [InlineData("0.9.9")]
    public void Equal_or_older_is_not(string latest) => Assert.Null(Decide(Latest(latest), Installed, "0.10.0", new()));

    [Fact]
    public void Skipped_equal_is_not() => Assert.Null(Decide(Latest("0.10.1"), Installed, "0.10.0", new() { SkippedVersion = "0.10.1" }));

    [Fact]
    public void Newer_than_skipped_is() => Assert.NotNull(Decide(Latest("0.10.2"), Installed, "0.10.0", new() { SkippedVersion = "0.10.1" }));

    [Fact]
    public void Installed_without_the_setup_asset_or_sums_is_not()
    {
        Assert.Null(Decide(Latest("0.10.1", setup: false), Installed, "0.10.0", new()));
        Assert.Null(Decide(Latest("0.10.1", sums: false), Installed, "0.10.0", new()));
    }

    [Fact]
    public void Portable_without_assets_is_still_offered_page_only()
    {
        var o = Decide(Latest("0.10.1", setup: false, sums: false), UpdateKind.Portable, "0.10.0", new())!;
        Assert.True(o.PageOnly);
        Assert.False(o.FailedHere);
        Assert.Equal(GitHubReleaseFeed.ReleasePageUrl("v0.10.1"), o.HtmlUrl);
    }

    [Fact]
    public void Two_failed_installs_give_a_release_page_only_offer()
    {
        var twice = Decide(Latest("0.10.1"), Installed, "0.10.0", new() { FailedInstalls = new Dictionary<string, int> { ["0.10.1"] = 2 } })!;
        Assert.True(twice.PageOnly);
        Assert.True(twice.FailedHere);
        var once = Decide(Latest("0.10.1"), Installed, "0.10.0", new() { FailedInstalls = new Dictionary<string, int> { ["0.10.1"] = 1 } })!;
        Assert.False(once.PageOnly);
        Assert.False(once.FailedHere);
        var other = Decide(Latest("0.10.1"), Installed, "0.10.0", new() { FailedInstalls = new Dictionary<string, int> { ["0.10.0"] = 5 } })!;
        Assert.False(other.PageOnly);
    }

    [Fact]
    public void A_valid_ready_installer_gives_an_install_offer()
    {
        var ready = new ReadyInstaller("0.10.1", "Marquee-0.10.1-setup.exe", new string('a', 64), 1000);
        string? asked = null;
        var o = Decide(Latest("0.10.1"), Installed, "0.10.0", new() { Ready = ready }, f => { asked = f; return true; })!;
        Assert.Equal(ready, o.Ready);
        Assert.Equal("Marquee-0.10.1-setup.exe", asked);
    }

    [Fact]
    public void A_ready_installer_whose_file_is_gone_is_ignored()
    {
        var ready = new ReadyInstaller("0.10.1", "Marquee-0.10.1-setup.exe", new string('a', 64), 1000);
        var o = Decide(Latest("0.10.1"), Installed, "0.10.0", new() { Ready = ready }, _ => false)!;
        Assert.Null(o.Ready);
    }

    [Fact]
    public void A_ready_installer_for_another_version_is_ignored()
    {
        var ready = new ReadyInstaller("0.10.0", "Marquee-0.10.0-setup.exe", new string('a', 64), 1000);
        var o = Decide(Latest("0.10.1"), Installed, "0.9.0", new() { Ready = ready }, _ => true)!;
        Assert.Null(o.Ready);
    }

    [Fact]
    public void Packaged_never_offers() => Assert.Null(Decide(Latest("0.10.1"), UpdateKind.Packaged, "0.10.0", new()));

    // ---- CheckAsync ----

    [Fact]
    public async Task A_blocked_gate_sends_nothing()
    {
        Serve();
        var checker = Checker();
        Assert.Null(await Guard.ResultAsync(checker.CheckAsync(false, default), "check"));
        Assert.Empty(_fake.Requests);
        Assert.Null(_store.Load().LastCheckUtc);
        Assert.Contains("update: not disclosed yet, no check this session", _log);
    }

    [Fact]
    public async Task The_switch_is_read_on_every_check()
    {
        Serve();
        var checker = Checker(devSeam: true); // every call is due
        Assert.NotNull(await Guard.ResultAsync(checker.CheckAsync(true, default), "first"));
        Assert.Equal(1, _fake.Count(GitHubReleaseFeed.LatestUrl));

        _setting = false;
        Assert.Null(await Guard.ResultAsync(checker.CheckAsync(true, default), "second"));
        Assert.Equal(1, _fake.Count(GitHubReleaseFeed.LatestUrl));
        Assert.Contains("update: off (turned off in settings)", _log);

        _setting = null; // unreadable fails closed too
        Assert.Null(await Guard.ResultAsync(checker.CheckAsync(true, default), "third"));
        Assert.Equal(1, _fake.Count(GitHubReleaseFeed.LatestUrl));
    }

    [Fact]
    public async Task An_attempt_is_recorded_before_the_request()
    {
        _fake.Respond(GitHubReleaseFeed.LatestUrl, 500, "");
        var checker = Checker();
        Assert.Null(await Guard.ResultAsync(checker.CheckAsync(true, default), "first"));
        Assert.Equal(T0, _store.Load().LastCheckUtc);
        Assert.Null(await Guard.ResultAsync(checker.CheckAsync(true, default), "second")); // still within 24 h
        Assert.Equal(1, _fake.Count(GitHubReleaseFeed.LatestUrl));
    }

    [Fact]
    public async Task Not_due_offers_the_cached_release_without_a_request()
    {
        Serve();
        var checker = Checker();
        var first = await Guard.ResultAsync(checker.CheckAsync(true, default), "first");
        Assert.NotNull(first);
        Assert.Equal(V("0.10.1"), first.Version);
        Assert.NotNull(first.Setup);

        _clock.Advance(TimeSpan.FromHours(1));
        var second = await Guard.ResultAsync(checker.CheckAsync(true, default), "second");
        Assert.Equal(first, second);
        Assert.Equal(1, _fake.Count(GitHubReleaseFeed.LatestUrl));
    }

    [Fact]
    public async Task A_due_check_after_24_hours_asks_again()
    {
        Serve();
        var checker = Checker();
        await Guard.ResultAsync(checker.CheckAsync(true, default), "first");
        _clock.Advance(UpdateSchedule.Interval);
        await Guard.ResultAsync(checker.CheckAsync(true, default), "second");
        Assert.Equal(2, _fake.Count(GitHubReleaseFeed.LatestUrl));
        Assert.Equal(T0 + UpdateSchedule.Interval, _store.Load().LastCheckUtc);
        // A real request's result is written every time, even when it reads the same.
        Assert.Equal(2, _log.Count(l => l == "update: latest v0.10.1, running 0.10.0 → offered"));
    }

    [Fact]
    public void Older_than_skipped_but_newer_than_current_is_offered()
        => Assert.NotNull(Decide(Latest("0.10.1"), Installed, "0.10.0", new() { SkippedVersion = "0.10.2" }));

    [Fact]
    public async Task Older_than_skipped_logs_no_skipped_line()
    {
        _store.Change(s => s with { SkippedVersion = "0.10.2" });
        Serve("0.10.1");
        Assert.NotNull(await Guard.ResultAsync(Checker().CheckAsync(true, default), "check"));
        Assert.DoesNotContain(_log, l => l.Contains("skipped by the user"));
    }

    [Fact]
    public async Task A_due_check_returning_404_clears_the_cache()
    {
        Serve();
        var checker = Checker();
        Assert.NotNull(await Guard.ResultAsync(checker.CheckAsync(true, default), "first"));
        Assert.NotNull(_store.Load().Latest);

        _fake.Respond(GitHubReleaseFeed.LatestUrl, 404, "");
        _clock.Advance(UpdateSchedule.Interval);
        Assert.Null(await Guard.ResultAsync(checker.CheckAsync(true, default), "second"));
        Assert.Null(_store.Load().Latest);

        _clock.Advance(TimeSpan.FromHours(1)); // not due: nothing cached, nothing offered
        Assert.Null(await Guard.ResultAsync(checker.CheckAsync(true, default), "third"));
        Assert.Equal(2, _fake.Count(GitHubReleaseFeed.LatestUrl));
    }

    [Fact]
    public async Task A_due_check_that_fails_keeps_the_cache()
    {
        Serve();
        var checker = Checker();
        var first = await Guard.ResultAsync(checker.CheckAsync(true, default), "first");
        Assert.NotNull(first);

        _fake.Respond(GitHubReleaseFeed.LatestUrl, 500, "");
        _clock.Advance(UpdateSchedule.Interval);
        var second = await Guard.ResultAsync(checker.CheckAsync(true, default), "second");
        Assert.Equal(first, second); // a check that returns nothing never clears an offer
        Assert.Equal(2, _fake.Count(GitHubReleaseFeed.LatestUrl));
        Assert.NotNull(_store.Load().Latest);
    }

    [Fact]
    public async Task A_newer_release_replaces_the_cache_and_clears_an_installer_for_another_version()
    {
        _store.Change(s => s with
        {
            Latest = Latest("0.10.1"),
            Ready = new ReadyInstaller("0.10.1", "Marquee-0.10.1-setup.exe", new string('a', 64), 1000),
        });
        Serve("0.10.2");
        var checker = Checker();
        var offer = await Guard.ResultAsync(checker.CheckAsync(true, default), "check");
        Assert.Equal(V("0.10.2"), offer!.Version);
        Assert.Equal("0.10.2", _store.Load().Latest!.Version);
        Assert.Null(_store.Load().Ready);
        Assert.Null(offer.Ready);
    }

    [Fact]
    public async Task A_ready_installer_for_the_latest_release_is_kept_and_offered()
    {
        var file = "Marquee-0.10.1-setup.exe";
        Directory.CreateDirectory(Path.Combine(_dir, "updates"));
        await File.WriteAllTextAsync(Path.Combine(_dir, "updates", file), "x");
        var ready = new ReadyInstaller("0.10.1", file, new string('a', 64), 1);
        _store.Change(s => s with { Ready = ready });
        Serve();
        var offer = await Guard.ResultAsync(Checker().CheckAsync(true, default), "check");
        Assert.Equal(ready, offer!.Ready);
        Assert.Equal(ready, _store.Load().Ready);
    }

    [Fact]
    public async Task The_seam_skips_the_cadence()
    {
        Serve();
        var checker = Checker(UpdateKind.Debug, devSeam: true);
        await Guard.ResultAsync(checker.CheckAsync(false, default), "first"); // the disclosure is skipped too
        await Guard.ResultAsync(checker.CheckAsync(false, default), "second");
        Assert.Equal(2, _fake.Count(GitHubReleaseFeed.LatestUrl));
    }

    [Theory]
    [InlineData(UpdateKind.Packaged)]
    [InlineData(UpdateKind.Debug)]
    public async Task Packaged_and_unseamed_debug_builds_never_send(UpdateKind kind)
    {
        Serve();
        Assert.Null(await Guard.ResultAsync(Checker(kind).CheckAsync(true, default), "check"));
        Assert.Empty(_fake.Requests);
    }

    [Fact]
    public async Task Only_one_check_runs_at_a_time()
    {
        _fake.Hang(GitHubReleaseFeed.LatestUrl);
        var checker = Checker(devSeam: true); // every call is due, so the second really meets the one in flight
        var first = checker.CheckAsync(true, default);
        await Guard.CompletedAsync(_fake.RequestPending, "pending");
        Assert.Null(await Guard.ResultAsync(checker.CheckAsync(true, default), "second"));
        Assert.Equal(1, _fake.Count(GitHubReleaseFeed.LatestUrl));

        _clock.Advance(GitHubReleaseFeed.Timeout);
        await Guard.ResultAsync(first, "first");

        // The flight is over: the next call may run again.
        Serve();
        Assert.NotNull(await Guard.ResultAsync(checker.CheckAsync(true, default), "third"));
        Assert.Equal(2, _fake.Count(GitHubReleaseFeed.LatestUrl));
    }

    [Fact]
    public async Task A_store_that_cannot_record_the_attempt_sends_nothing()
    {
        Serve();
        Assert.True(_store.Change(s => s with { NoticeShown = true })); // the file exists
        using var hold = new FileStream(_store.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var checker = Checker();
        Assert.Null(await Guard.ResultAsync(checker.CheckAsync(true, default), "first"));
        Assert.Null(await Guard.ResultAsync(checker.CheckAsync(true, default), "second"));
        Assert.Empty(_fake.Requests);
        Assert.Equal(1, _log.Count(l => l == "update: state not saved, no check")); // once
    }

    [Fact]
    public async Task A_store_that_cannot_record_the_attempt_sends_nothing_under_the_seam_too()
    {
        Serve();
        Assert.True(_store.Change(s => s with { NoticeShown = true }));
        using var hold = new FileStream(_store.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Null(await Guard.ResultAsync(Checker(devSeam: true).CheckAsync(true, default), "check"));
        Assert.Empty(_fake.Requests);
    }

    [Fact]
    public async Task Repeated_reasons_are_logged_once()
    {
        Serve();
        var checker = Checker();
        await Guard.ResultAsync(checker.CheckAsync(false, default), "gate 1");
        await Guard.ResultAsync(checker.CheckAsync(false, default), "gate 2");
        await Guard.ResultAsync(checker.CheckAsync(true, default), "real");
        _clock.Advance(TimeSpan.FromHours(1));
        await Guard.ResultAsync(checker.CheckAsync(true, default), "not due 1");
        await Guard.ResultAsync(checker.CheckAsync(true, default), "not due 2");

        Assert.Equal(1, _log.Count(l => l == "update: not disclosed yet, no check this session"));
        Assert.Equal(1, _log.Count(l => l == "update: not due, last check 1 h ago"));
        Assert.Equal(1, _log.Count(l => l.StartsWith("update: latest v0.10.1, running 0.10.0")));
        Assert.Contains("update: latest v0.10.1, running 0.10.0 → offered", _log);

        // The text changes: logged again.
        _clock.Advance(TimeSpan.FromHours(2));
        await Guard.ResultAsync(checker.CheckAsync(true, default), "not due 3");
        Assert.Contains("update: not due, last check 3 h ago", _log);
    }

    [Fact]
    public async Task Up_to_date_and_skipped_are_logged()
    {
        Serve();
        var checker = Checker(current: "0.10.1");
        Assert.Null(await Guard.ResultAsync(checker.CheckAsync(true, default), "up to date"));
        Assert.Contains("update: latest v0.10.1, running 0.10.1 → up to date", _log);

        _store.Change(s => s with { SkippedVersion = "0.10.1" });
        _clock.Advance(TimeSpan.FromHours(1));
        Assert.Null(await Guard.ResultAsync(Checker(current: "0.10.0").CheckAsync(true, default), "skipped"));
        Assert.Contains("update: latest v0.10.1 skipped by the user", _log);
    }
}
