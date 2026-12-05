using System.Security.Cryptography;
using Marquee.Core.Tests.IO;
using Marquee.Core.Update;

namespace Marquee.Core.Tests.Update;

public sealed class UpdateStoreTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 10, 30, 0, TimeSpan.Zero);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "marquee-update-store-" + Guid.NewGuid().ToString("N")[..8]);
    private string File_ => Path.Combine(_dir, "update.json");
    private readonly List<string> _log = [];

    public UpdateStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private UpdateStore Store() => new(File_, _log.Add);

    private static string Hex(string seed) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(seed))).ToLowerInvariant();

    [Fact]
    public void Round_trips_every_field()
    {
        var full = new UpdateState(
            NoticeShown: true,
            LastCheckUtc: T0,
            SkippedVersion: "0.10.1",
            Latest: new CachedRelease("0.10.2", "v0.10.2", GitHubReleaseFeed.ReleasePageUrl("v0.10.2"),
                new ReleaseAsset("Marquee-0.10.2-setup.exe", GitHubReleaseFeed.AssetUrl("v0.10.2", "Marquee-0.10.2-setup.exe"), 1234, Hex("a")),
                new ReleaseAsset("SHA256SUMS", GitHubReleaseFeed.AssetUrl("v0.10.2", "SHA256SUMS"), 99, null)),
            Ready: new ReadyInstaller("0.10.2", "Marquee-0.10.2-setup.exe", Hex("b"), 1234),
            Pending: new PendingInstall("0.10.2", "0.10.1", 4242, 133000000000000000L, 77, 133000000000000001L),
            FailedInstalls: new Dictionary<string, int> { ["0.10.0"] = 2 });
        var store = Store();
        Assert.True(store.Change(_ => full));
        var back = store.Load();
        Assert.Equal(full with { FailedInstalls = null }, back with { FailedInstalls = null });
        Assert.Equal(full.FailedInstalls, back.FailedInstalls);
        Assert.Equal(2, back.FailedCount("0.10.0"));
        Assert.Equal(0, back.FailedCount("0.10.9"));
    }

    [Fact]
    public void Missing_reads_defaults()
        => Assert.Equal(new UpdateState(), new UpdateStore(Path.Combine(_dir, "missing.json")).Load() with { FailedInstalls = null });

    [Fact]
    public void Corrupt_reads_defaults_never_throws_and_a_change_replaces_it()
    {
        File.WriteAllText(File_, "{bad");
        var store = Store();
        Assert.False(store.Load().NoticeShown);
        Assert.True(store.Change(s => s with { NoticeShown = true }));
        Assert.True(store.Load().NoticeShown);
    }

    [Fact]
    public void A_non_object_root_reads_defaults_and_a_change_replaces_it()
    {
        File.WriteAllText(File_, "[1,2]");
        var store = Store();
        Assert.False(store.Load().NoticeShown);
        Assert.True(store.Change(s => s with { NoticeShown = true }));
        Assert.True(store.Load().NoticeShown);
    }

    [Fact]
    public void A_locked_file_reads_defaults_and_a_change_refuses()
    {
        // An I/O failure (a sharing violation) is not corruption: never overwrite.
        var store = Store();
        Assert.True(store.Change(s => s with { NoticeShown = true }));
        var before = File.ReadAllBytes(File_);
        using (new FileStream(File_, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.False(store.Load().NoticeShown);
            Assert.False(store.Change(s => s with { SkippedVersion = "0.10.1" }));
        }
        Assert.Equal(before, File.ReadAllBytes(File_));
        Assert.True(store.Load().NoticeShown);
    }

    [Fact]
    public void A_reader_that_allows_the_replace_never_blocks_a_change()
    {
        var store = Store();
        Assert.True(store.Change(s => s with { NoticeShown = true }));
        using (new FileStream(File_, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            Assert.True(store.Change(s => s with { SkippedVersion = "0.10.1" }));
        Assert.Equal("0.10.1", store.Load().SkippedVersion);
    }

    [Fact]
    public void The_save_is_atomic_via_tmp()
    {
        var store = Store();
        Assert.True(store.Change(s => s with { NoticeShown = true }));
        Assert.True(File.Exists(File_));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        Assert.True(store.Change(s => s with { SkippedVersion = "0.10.1" }));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        Assert.Empty(Directory.GetFiles(_dir, "*.bak"));
    }

    [Fact]
    public void A_change_sweeps_stale_backups_of_dead_processes_and_keeps_a_live_writers()
    {
        var writtenAt = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);
        var dead = File_ + ".123.bak";
        var live = File_ + ".777.bak";
        foreach (var f in new[] { dead, live })
        {
            File.WriteAllText(f, "{}");
            File.SetLastWriteTimeUtc(f, writtenAt);
        }
        var store = new UpdateStore(File_, _log.Add) { ProcessStart = pid => pid == 777 ? writtenAt.AddHours(-1) : null };
        Assert.True(store.Change(s => s with { NoticeShown = true }));
        Assert.False(File.Exists(dead));
        Assert.True(File.Exists(live));
    }

    [Fact]
    public async Task Concurrent_writers_both_land()
    {
        var store = Store();
        using var barrier = new Barrier(2);
        var a = Task.Run(() =>
        {
            Assert.True(barrier.SignalAndWait(Guard.HangGuard));
            return store.Change(s => s with { SkippedVersion = "0.10.1" });
        });
        var b = Task.Run(() =>
        {
            Assert.True(barrier.SignalAndWait(Guard.HangGuard));
            return store.Change(s => s with { LastCheckUtc = T0 });
        });
        Assert.True(await Guard.ResultAsync(a, "skip"));
        Assert.True(await Guard.ResultAsync(b, "lastCheck"));
        var s = store.Load();
        Assert.Equal("0.10.1", s.SkippedVersion);
        Assert.Equal(T0, s.LastCheckUtc);
    }

    [Theory]
    [InlineData("..\\\\evil.exe")]
    [InlineData("ABSOLUTE")]
    [InlineData("Marquee-0.10.1-setup.exe:ads")]
    [InlineData("other.exe")]
    [InlineData("Marquee-0.10.1-setup.exe\\n")]
    public void A_hostile_ready_file_is_dropped_on_load(string file)
    {
        if (file == "ABSOLUTE") file = Path.Combine(Path.GetTempPath(), "Marquee-0.10.1-setup.exe").Replace("\\", "\\\\");
        File.WriteAllText(File_,
            "{\"updateNoticeShown\":true,\"readyInstaller\":{\"version\":\"0.10.1\",\"file\":\"" + file + "\",\"sha256\":\"" + Hex("x") + "\",\"size\":5}}");
        var s = Store().Load();
        Assert.Null(s.Ready);
        Assert.True(s.NoticeShown);
    }

    [Fact]
    public void A_good_ready_record_loads_and_the_hash_is_lowercased()
    {
        File.WriteAllText(File_,
            "{\"readyInstaller\":{\"version\":\"0.10.1\",\"file\":\"Marquee-0.10.1-setup.exe\",\"sha256\":\"" + Hex("x").ToUpperInvariant() + "\",\"size\":5}}");
        var r = Store().Load().Ready;
        Assert.NotNull(r);
        Assert.Equal(Hex("x"), r!.Sha256);
    }

    [Fact]
    public void A_bad_hash_or_version_drops_only_that_record()
    {
        File.WriteAllText(File_,
            "{\"updateNoticeShown\":true,"
            + "\"readyInstaller\":{\"version\":\"0.10.1\",\"file\":\"Marquee-0.10.1-setup.exe\",\"sha256\":\"" + new string('a', 63) + "\",\"size\":5},"
            + "\"pendingInstall\":{\"version\":\"0.10.1\",\"fromVersion\":\"0.10.0\",\"marqueePid\":0,\"marqueeStart\":5}}");
        var s = Store().Load();
        Assert.Null(s.Ready);
        Assert.Null(s.Pending);
        Assert.True(s.NoticeShown);
    }

    [Fact]
    public void A_pending_record_with_a_bad_version_is_dropped()
    {
        File.WriteAllText(File_,
            "{\"pendingInstall\":{\"version\":\"x\",\"fromVersion\":\"0.10.0\",\"marqueePid\":3,\"marqueeStart\":5}}");
        Assert.Null(Store().Load().Pending);
    }

    [Fact]
    public void An_unparsable_date_reads_as_no_last_check()
    {
        File.WriteAllText(File_, "{\"lastCheckUtc\":\"yesterday\",\"updateNoticeShown\":true,\"skippedVersion\":\"0.10.1\"}");
        var s = Store().Load();
        Assert.Null(s.LastCheckUtc);
        Assert.True(s.NoticeShown);
        Assert.Equal("0.10.1", s.SkippedVersion);
    }

    [Fact]
    public void A_bad_skipped_version_and_bad_failed_entries_are_dropped()
    {
        File.WriteAllText(File_, "{\"skippedVersion\":\"soon\",\"failedInstalls\":{\"0.10.0\":2,\"junk\":3,\"0.9.0\":\"x\"}}");
        var s = Store().Load();
        Assert.Null(s.SkippedVersion);
        Assert.Equal(2, s.FailedCount("0.10.0"));
        Assert.Equal(0, s.FailedCount("junk"));
        Assert.Equal(0, s.FailedCount("0.9.0"));
    }

    [Fact]
    public void A_bad_cached_release_is_dropped_and_a_bad_asset_only_itself()
    {
        File.WriteAllText(File_,
            "{\"latestRelease\":{\"version\":\"nope\",\"tag\":\"v0.10.2\",\"htmlUrl\":\"" + Page + "\"}}");
        Assert.Null(Store().Load().Latest);
        File.WriteAllText(File_, CachedJson(Page,
            "\"setup\":{\"name\":\"Marquee-0.10.2-setup.exe\",\"url\":\"" + SetupUrl + "\",\"size\":-4},"
            + "\"sums\":{\"name\":\"SHA256SUMS\",\"url\":\"" + SumsUrl + "\",\"size\":9}"));
        var l = Store().Load().Latest;
        Assert.NotNull(l);
        Assert.Null(l!.Setup);
        Assert.NotNull(l.Sums);
    }

    private const string Tag = "v0.10.2";
    private static readonly string Page = GitHubReleaseFeed.ReleasePageUrl(Tag);
    private static readonly string SetupUrl = GitHubReleaseFeed.AssetUrl(Tag, "Marquee-0.10.2-setup.exe");
    private static readonly string SumsUrl = GitHubReleaseFeed.AssetUrl(Tag, "SHA256SUMS");

    private static string CachedJson(string htmlUrl, string assets) =>
        "{\"latestRelease\":{\"version\":\"0.10.2\",\"tag\":\"" + Tag + "\",\"htmlUrl\":\"" + htmlUrl + "\""
        + (assets.Length > 0 ? "," + assets : "") + "}}";

    [Fact]
    public void A_cached_release_with_this_repositorys_urls_loads()
    {
        File.WriteAllText(File_, CachedJson(Page,
            "\"setup\":{\"name\":\"Marquee-0.10.2-setup.exe\",\"url\":\"" + SetupUrl + "\",\"size\":4},"
            + "\"sums\":{\"name\":\"SHA256SUMS\",\"url\":\"" + SumsUrl + "\",\"size\":9}"));
        var l = Store().Load().Latest;
        Assert.NotNull(l);
        Assert.Equal(Page, l!.HtmlUrl);
        Assert.Equal(SetupUrl, l.Setup!.Url);
        Assert.Equal(SumsUrl, l.Sums!.Url);
    }

    [Theory]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("ms-settings:privacy")]
    [InlineData("https://example.test/releases/tag/v0.10.2")]
    [InlineData("https://github.com/someone-else/marquee-hdr-player/releases/tag/v0.10.2")]
    [InlineData("https://github.com/athrvk/marquee-hdr-player/releases/tag/v0.10.1")]
    public void A_cached_release_page_that_is_not_this_releases_page_drops_the_cache(string htmlUrl)
    {
        // "What's new" and "Open the release page" launch this URL: a hand-edited or corrupted file must not choose it.
        File.WriteAllText(File_, CachedJson(htmlUrl, ""));
        Assert.Null(Store().Load().Latest);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_cached_asset_url_that_is_not_this_releases_download_url_drops_the_cache(bool setup)
    {
        var elsewhere = "https://example.test/download/x";
        File.WriteAllText(File_, CachedJson(Page,
            "\"setup\":{\"name\":\"Marquee-0.10.2-setup.exe\",\"url\":\"" + (setup ? elsewhere : SetupUrl) + "\",\"size\":4},"
            + "\"sums\":{\"name\":\"SHA256SUMS\",\"url\":\"" + (setup ? SumsUrl : elsewhere) + "\",\"size\":9}"));
        Assert.Null(Store().Load().Latest);
    }

    [Fact]
    public void A_cached_asset_url_for_another_asset_name_drops_the_cache()
    {
        // The URL is this repository's, but for a different file than the asset claims to be.
        File.WriteAllText(File_, CachedJson(Page,
            "\"setup\":{\"name\":\"Marquee-0.10.2-setup.exe\",\"url\":\"" + SumsUrl + "\",\"size\":4}"));
        Assert.Null(Store().Load().Latest);
    }

    [Theory]
    [InlineData(typeof(ArgumentException))]
    [InlineData(typeof(NotSupportedException))]
    [InlineData(typeof(PathTooLongException))]
    [InlineData(typeof(InvalidOperationException))]
    public void An_unexpected_read_exception_is_unreadable_never_missing(Type type)
    {
        var store = Store();
        Assert.True(store.Change(s => s with { NoticeShown = true }));
        var before = File.ReadAllBytes(File_);
        var odd = new UpdateStore(File_, _log.Add) { OpenRead = _ => throw (Exception)Activator.CreateInstance(type)! };
        Assert.False(odd.Load().NoticeShown);
        Assert.False(odd.Change(s => s with { SkippedVersion = "0.10.1" }));
        Assert.Equal(before, File.ReadAllBytes(File_));
        Assert.Contains(_log, l => l.StartsWith("update: state unreadable ("));
    }

    [Fact]
    public void TryLoad_is_false_when_the_file_cannot_be_read()
    {
        Assert.True(Store().Change(s => s with { NoticeShown = true }));
        var odd = new UpdateStore(File_, _log.Add) { OpenRead = _ => throw new UnauthorizedAccessException() };
        Assert.False(odd.TryLoad(out var state));
        Assert.Equal(new UpdateState(), state);
    }

    [Fact]
    public void TryLoad_is_true_for_a_missing_or_unparsable_file()
    {
        var store = Store();
        Assert.True(store.TryLoad(out var missing));
        Assert.Equal(new UpdateState(), missing);
        File.WriteAllText(File_, "{ not json");
        Assert.True(store.TryLoad(out var unparsable));
        Assert.Equal(new UpdateState(), unparsable);
        Assert.True(store.Change(s => s with { SkippedVersion = "0.10.1" }));
        Assert.True(store.TryLoad(out var read));
        Assert.Equal("0.10.1", read.SkippedVersion);
    }

    [Fact]
    public void A_bad_path_never_throws_on_load_or_change()
    {
        var store = new UpdateStore(Path.Combine(_dir, "bad\0name.json"), _log.Add);
        Assert.False(store.Load().NoticeShown);
        Assert.False(store.Change(s => s with { NoticeShown = true }));
        // The read itself failed (reached the catch-all), it was not read as "missing".
        Assert.Contains(_log, l => l.StartsWith("update: state unreadable ("));
    }

    [Fact]
    public void The_temp_file_is_per_process()
    {
        // Another process's in-flight temp under the old shared name would block this one; the per-process name never collides.
        using var theirs = new FileStream(File_ + ".tmp", FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        var other = File_ + "." + (Environment.ProcessId + 1) + ".tmp";
        File.WriteAllText(other, "theirs");
        Assert.True(Store().Change(s => s with { NoticeShown = true }));
        Assert.Equal("theirs", File.ReadAllText(other));
        Assert.True(Store().Load().NoticeShown);
    }

    [Fact]
    public void Stored_versions_are_normalised_on_load()
    {
        File.WriteAllText(File_,
            "{\"skippedVersion\":\"v0.10.1\",\"failedInstalls\":{\"00.10.2\":2,\"v0.10.2\":1},"
            + "\"readyInstaller\":{\"version\":\"v0.10.1\",\"file\":\"Marquee-0.10.1-setup.exe\",\"sha256\":\"" + Hex("x") + "\",\"size\":5},"
            + "\"pendingInstall\":{\"version\":\"00.10.1\",\"fromVersion\":\"v0.10.0\",\"marqueePid\":3,\"marqueeStart\":5}}");
        var s = Store().Load();
        Assert.Equal("0.10.1", s.SkippedVersion);
        Assert.Equal(2, s.FailedCount("0.10.2"));
        Assert.Equal("0.10.1", s.Ready!.Version);
        Assert.Equal("0.10.1", s.Pending!.Version);
        Assert.Equal("0.10.0", s.Pending.FromVersion);
    }

    [Fact]
    public void A_refused_change_on_an_unreadable_file_is_logged_once()
    {
        var store = Store();
        Assert.True(store.Change(s => s with { NoticeShown = true }));
        using (new FileStream(File_, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.False(store.Change(s => s with { SkippedVersion = "0.10.1" }));
            Assert.False(store.Change(s => s with { SkippedVersion = "0.10.2" }));
            Assert.False(store.Change(s => s with { SkippedVersion = "0.10.3" }));
        }
        // The app logs every store line: a file held for a whole session must not repeat it at each calm moment.
        Assert.Equal(1, _log.Count(l => l == "update: state not saved (unreadable)"));
    }

    [Fact]
    public void A_failed_save_returns_false_and_logs_the_type_only()
    {
        // The target path is a directory, so the replace fails.
        Directory.CreateDirectory(File_);
        var store = Store();
        Assert.False(store.Change(s => s with { NoticeShown = true }));
        Assert.Contains(_log, l => l.StartsWith("update: state not saved ("));
    }
}
