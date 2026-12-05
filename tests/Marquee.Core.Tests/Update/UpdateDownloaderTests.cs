using System.Security.Cryptography;
using System.Text;
using Marquee.Core.Tests.IO;
using Marquee.Core.Update;
using Microsoft.Extensions.Time.Testing;

namespace Marquee.Core.Tests.Update;

public sealed class UpdateDownloaderTests : IDisposable
{
    private const string Tag = "v0.10.1";
    private const string SetupName = "Marquee-0.10.1-setup.exe";
    private static readonly ReleaseVersion V = new(0, 10, 1);
    private static readonly string SetupUrl = GitHubReleaseFeed.AssetUrl(Tag, SetupName);
    private static readonly string SumsUrl = GitHubReleaseFeed.AssetUrl(Tag, GitHubReleaseFeed.SumsAssetName);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "marquee-update-dl-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly FakeGitHub _fake = new();
    private readonly FakeTimeProvider _clock = new();
    private readonly List<string> _log = [];
    private readonly UpdateStore _store;
    private readonly UpdateDownloader _dl;

    public UpdateDownloaderTests()
    {
        Directory.CreateDirectory(_root);
        _store = new UpdateStore(Path.Combine(_root, "update.json"));
        _dl = new UpdateDownloader(UpdateHttp.CreateClient(_fake), _clock, _store, Dir, _log.Add);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private string Dir => Path.Combine(_root, "updates");

    private string[] Files() => Directory.Exists(Dir) ? Directory.GetFiles(Dir) : [];

    private static string Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static byte[] Bytes(int n, int seed = 7)
    {
        var b = new byte[n];
        for (var i = 0; i < n; i++) b[i] = (byte)((i * seed + 3) % 251);
        return b;
    }

    private static UpdateOffer Offer(long size, string? digest = null, string? setupUrl = null, long sumsSize = 120) => new(
        V, new ReleaseVersion(0, 10, 0), UpdateKind.Installed, GitHubReleaseFeed.ReleasePageUrl(Tag),
        new ReleaseAsset(SetupName, setupUrl ?? SetupUrl, size, digest),
        new ReleaseAsset(GitHubReleaseFeed.SumsAssetName, SumsUrl, sumsSize, null),
        Ready: null, PageOnly: false, FailedHere: false);

    private void Sums(string hex, string name = SetupName) => _fake.Respond(SumsUrl, 200, $"{hex}  {name}\n");

    private void Serve(byte[] body)
    {
        Sums(Hex(body));
        _fake.Respond(SetupUrl, 200, body);
    }

    private Task<DownloadResult> Run(UpdateOffer offer, Action<int>? progress = null, CancellationToken ct = default)
        => Guard.ResultAsync(_dl.DownloadAsync(offer, progress, ct), "download");

    [Fact]
    public async Task Matching_bytes_are_verified_kept_and_recorded()
    {
        var body = Bytes(5000);
        Serve(body);
        var hex = Hex(body);
        var r = await Run(Offer(body.Length, hex));
        Assert.Equal(DownloadOutcome.Verified, r.Outcome);
        Assert.True(File.Exists(Path.Combine(Dir, SetupName)));
        Assert.False(File.Exists(UpdateDownloader.PartPath(Dir, V)));
        Assert.Equal(body, File.ReadAllBytes(Path.Combine(Dir, SetupName)));
        Assert.Equal(new ReadyInstaller("0.10.1", SetupName, hex, body.Length), r.Ready);
        Assert.Equal(r.Ready, _store.Load().Ready);
        Assert.Contains($"update: verified sha256 {hex[..4]}\u2026{hex[^4..]} (SHA256SUMS, digest)", _log);
        Assert.Contains(_log, l => l.StartsWith("update: downloading " + SetupName + " (", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Every_asset_request_carries_exactly_one_user_agent()
    {
        var body = Bytes(300);
        Serve(body);
        await Run(Offer(body.Length));
        var requests = _fake.Requests;
        Assert.Equal(2, requests.Count);
        foreach (var req in requests)
        {
            Assert.Equal("Marquee", req.Headers.UserAgent.ToString()); // the shared client's default, no version
            Assert.Single(req.Headers.GetValues("User-Agent"));
        }
    }

    [Fact]
    public async Task Without_a_digest_the_log_names_only_the_sums()
    {
        var body = Bytes(300);
        Serve(body);
        var hex = Hex(body);
        await Run(Offer(body.Length));
        Assert.Contains($"update: verified sha256 {hex[..4]}\u2026{hex[^4..]} (SHA256SUMS)", _log);
    }

    [Fact]
    public async Task A_name_left_from_an_earlier_run_is_replaced()
    {
        var body = Bytes(400);
        Serve(body);
        Directory.CreateDirectory(Dir);
        File.WriteAllBytes(Path.Combine(Dir, SetupName), Bytes(10, 3));
        var r = await Run(Offer(body.Length));
        Assert.Equal(DownloadOutcome.Verified, r.Outcome);
        Assert.Equal(body, File.ReadAllBytes(Path.Combine(Dir, SetupName)));
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("size")]
    [InlineData("digest")]
    public async Task A_mismatch_leaves_no_final_file_and_no_part(string what)
    {
        var body = Bytes(2000);
        var other = Bytes(2000, 11);
        _fake.Respond(SetupUrl, 200, body);
        Sums(what == "hash" ? Hex(other) : Hex(body));
        var offer = what switch
        {
            "size" => Offer(body.Length + 1),
            "digest" => Offer(body.Length, Hex(other)),
            _ => Offer(body.Length),
        };
        var r = await Run(offer);
        Assert.Equal(DownloadOutcome.ChecksumMismatch, r.Outcome);
        Assert.Null(r.Ready);
        Assert.Empty(Files());
        Assert.Null(_store.Load().Ready);
        Assert.Contains("update: checksum mismatch, file deleted", _log);
    }

    [Fact]
    public async Task A_body_longer_than_the_size_is_cut_off_and_is_a_mismatch()
    {
        var body = Bytes(3000);
        Serve(body);
        var written = 0L;
        var dl = new UpdateDownloader(UpdateHttp.CreateClient(_fake), _clock, _store, Dir, _log.Add,
            path => new CountingStream(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None), n => written += n, int.MaxValue));
        var r = await Guard.ResultAsync(dl.DownloadAsync(Offer(1000), null, default), "download");
        Assert.Equal(DownloadOutcome.ChecksumMismatch, r.Outcome);
        Assert.True(written <= 1000, $"wrote {written}");
        Assert.Empty(Files());
        Assert.Null(_store.Load().Ready);
    }

    [Fact]
    public async Task Sums_without_an_entry_for_the_setup_exe_fail_before_the_download()
    {
        var body = Bytes(100);
        _fake.Respond(SetupUrl, 200, body);
        Sums(Hex(body), "something-else.zip");
        var r = await Run(Offer(body.Length));
        Assert.Equal(DownloadOutcome.Failed, r.Outcome);
        Assert.Equal(0, _fake.Count(SetupUrl));
        Assert.Empty(Files());
    }

    [Fact]
    public async Task Unparsable_sums_fail_before_the_download()
    {
        _fake.Respond(SumsUrl, 200, "not a sums file\n");
        _fake.Respond(SetupUrl, 200, Bytes(100));
        var r = await Run(Offer(100));
        Assert.Equal(DownloadOutcome.Failed, r.Outcome);
        Assert.Equal(0, _fake.Count(SetupUrl));
    }

    [Fact]
    public async Task A_stall_fails_after_30_s_on_the_fake_clock_and_deletes_the_part()
    {
        var chunk1 = Bytes(1000);
        var body = new SignalStream(chunk1);
        Sums(Hex(Bytes(2000)));
        _fake.RespondStream(SetupUrl, body, 2000);
        var t = _dl.DownloadAsync(Offer(2000), null, default);
        await Guard.CompletedAsync(body.ReadPending(1), "read pending");
        _clock.Advance(UpdateDownloader.StallTimeout);
        var r = await Guard.ResultAsync(t, "stalled");
        Assert.Equal(DownloadOutcome.Failed, r.Outcome);
        Assert.Contains("stalled", r.Detail);
        Assert.Contains("50 %", r.Detail);
        Assert.Empty(Files());
        Assert.Null(_store.Load().Ready);
    }

    [Fact]
    public async Task The_stall_timer_is_rearmed_after_each_chunk()
    {
        var chunk1 = Bytes(1000);
        var chunk2 = Bytes(1000, 5);
        var last = Bytes(500, 9);
        var all = chunk1.Concat(chunk2).Concat(last).ToArray();
        var body = new SignalStream(chunk1);
        Sums(Hex(all));
        _fake.RespondStream(SetupUrl, body, all.Length);
        var t = _dl.DownloadAsync(Offer(all.Length), null, default);
        await Guard.CompletedAsync(body.ReadPending(1), "read pending 1");
        _clock.Advance(TimeSpan.FromSeconds(20));
        body.Release(chunk2);
        await Guard.CompletedAsync(body.ReadPending(2), "read pending 2");
        _clock.Advance(TimeSpan.FromSeconds(20));
        body.Release(last);
        await Guard.CompletedAsync(body.ReadPending(3), "read pending 3");
        body.End();
        var r = await Guard.ResultAsync(t, "rearm");
        Assert.Equal(DownloadOutcome.Verified, r.Outcome);
        Assert.Equal(all, File.ReadAllBytes(Path.Combine(Dir, SetupName)));
    }

    [Fact]
    public async Task Headers_that_never_come_time_out_after_15_s()
    {
        Sums(Hex(Bytes(10)));
        _fake.Hang(SetupUrl);
        var t = _dl.DownloadAsync(Offer(10), null, default);
        await Guard.CompletedAsync(_fake.RequestPending, "request pending");
        _clock.Advance(UpdateDownloader.HeadersTimeout);
        var r = await Guard.ResultAsync(t, "headers");
        Assert.Equal(DownloadOutcome.Failed, r.Outcome);
        Assert.Contains("15 s", r.Detail);
        Assert.Empty(Files());
    }

    [Fact]
    public async Task Cancel_mid_stream_leaves_a_clean_state()
    {
        var body = new SignalStream(Bytes(500));
        Sums(Hex(Bytes(1000)));
        _fake.RespondStream(SetupUrl, body, 1000);
        using var cts = new CancellationTokenSource();
        var t = _dl.DownloadAsync(Offer(1000), null, cts.Token);
        await Guard.CompletedAsync(body.ReadPending(1), "read pending");
        cts.Cancel();
        var r = await Guard.ResultAsync(t, "cancel");
        Assert.Equal(DownloadOutcome.Cancelled, r.Outcome);
        Assert.Empty(Files());
        Assert.Null(_store.Load().Ready);
        // The caller logs the one line, with the reason it cancelled for (design "The log").
        Assert.DoesNotContain(_log, l => l.StartsWith("update: download cancelled", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_write_failure_mid_download_deletes_the_part_and_records_nothing()
    {
        var c1 = Bytes(400);
        var c2 = Bytes(400, 5);
        var c3 = Bytes(400, 9);
        var all = c1.Concat(c2).Concat(c3).ToArray();
        Sums(Hex(all));
        _fake.RespondStream(SetupUrl, new SignalStream(c1, c2, c3), all.Length);
        var existed = false;
        var dl = new UpdateDownloader(UpdateHttp.CreateClient(_fake), _clock, _store, Dir, _log.Add, path =>
        {
            var real = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            existed = File.Exists(path);
            return new CountingStream(real, _ => { }, failOnWrite: 2);
        });
        var r = await Guard.ResultAsync(dl.DownloadAsync(Offer(all.Length), null, default), "write failure");
        Assert.True(existed, "the part file was never created, so the test pins nothing");
        Assert.Equal(DownloadOutcome.Failed, r.Outcome);
        Assert.Empty(Files());
        Assert.Null(_store.Load().Ready);
    }

    [Fact]
    public async Task An_https_to_http_redirect_is_refused()
    {
        Sums(Hex(Bytes(10)));
        _fake.Redirect(SetupUrl, 302, "http://objects.test/x");
        var r = await Run(Offer(10));
        Assert.Equal(DownloadOutcome.Failed, r.Outcome);
        Assert.Equal(0, _fake.Count("http://objects.test/x"));
        Assert.Empty(Files());
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(6, false)]
    public async Task Https_redirects_are_followed_up_to_5(int hops, bool ok)
    {
        var body = Bytes(700);
        Sums(Hex(body));
        var url = SetupUrl;
        for (var i = 1; i <= hops; i++)
        {
            var next = $"https://objects.test/hop{i}";
            _fake.Redirect(url, i % 2 == 0 ? 307 : 302, next);
            url = next;
        }
        _fake.Respond(url, 200, body);
        var r = await Run(Offer(body.Length));
        Assert.Equal(ok ? DownloadOutcome.Verified : DownloadOutcome.Failed, r.Outcome);
        if (!ok)
        {
            Assert.Equal(0, _fake.Count(url));
            Assert.Empty(Files());
            Assert.DoesNotContain(_log, l => l.Contains("objects.test", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task A_relative_redirect_resolves_against_the_request()
    {
        var body = Bytes(200);
        Sums(Hex(body));
        _fake.Redirect(SetupUrl, 301, "/moved/setup.bin");
        _fake.Respond("https://github.com/moved/setup.bin", 200, body);
        var r = await Run(Offer(body.Length));
        Assert.Equal(DownloadOutcome.Verified, r.Outcome);
    }

    [Fact]
    public async Task A_start_url_outside_the_validated_set_is_refused()
    {
        var r = await Run(Offer(100, setupUrl: "https://elsewhere.test/" + SetupName));
        Assert.Equal(DownloadOutcome.Failed, r.Outcome);
        Assert.Empty(_fake.Requests);
        Assert.Empty(Files());
    }

    [Fact]
    public async Task A_size_over_512_MB_is_refused_before_any_request()
    {
        var r = await Run(Offer(UpdateDownloader.MaxInstallerBytes + 1));
        Assert.Equal(DownloadOutcome.Failed, r.Outcome);
        Assert.Empty(_fake.Requests);
    }

    [Fact]
    public async Task Progress_is_whole_percent_monotonic_and_ends_at_100()
    {
        int[] sizes = [137, 911, 53, 2004, 700, 1, 1194];
        var chunks = sizes.Select((n, i) => Bytes(n, i + 2)).ToArray();
        var all = chunks.SelectMany(c => c).ToArray();
        Sums(Hex(all));
        var body = new SignalStream(chunks);
        body.End();
        _fake.RespondStream(SetupUrl, body, all.Length);
        var seen = new List<int>();
        var r = await Run(Offer(all.Length), seen.Add);
        Assert.Equal(DownloadOutcome.Verified, r.Outcome);
        Assert.NotEmpty(seen);
        for (var i = 1; i < seen.Count; i++) Assert.True(seen[i] > seen[i - 1], string.Join(",", seen));
        Assert.Equal(100, seen[^1]);
        Assert.All(seen, p => Assert.InRange(p, 0, 100));
    }

    [Fact]
    public async Task A_second_download_while_one_runs_is_busy_and_touches_nothing()
    {
        var body = new SignalStream(Bytes(300));
        Sums(Hex(Bytes(600)));
        _fake.RespondStream(SetupUrl, body, 600);
        using var cts = new CancellationTokenSource();
        var first = _dl.DownloadAsync(Offer(600), null, cts.Token);
        await Guard.CompletedAsync(body.ReadPending(1), "read pending");
        var before = _fake.Requests.Count;
        var files = Files();
        var second = await Run(Offer(600));
        Assert.Equal(DownloadOutcome.Busy, second.Outcome);
        Assert.Equal(before, _fake.Requests.Count);
        Assert.Equal(files, Files());
        cts.Cancel();
        Assert.Equal(DownloadOutcome.Cancelled, (await Guard.ResultAsync(first, "first")).Outcome);
        // The flag is released: a new download runs.
        Serve(Bytes(600));
        var again = await Run(Offer(600));
        Assert.Equal(DownloadOutcome.Verified, again.Outcome);
    }

    [Fact]
    public async Task A_kept_installer_whose_hash_no_longer_matches_is_deleted_before_start()
    {
        var body = Bytes(1500);
        Directory.CreateDirectory(Dir);
        var path = Path.Combine(Dir, SetupName);
        File.WriteAllBytes(path, body);
        var ready = new ReadyInstaller("0.10.1", SetupName, Hex(body), body.Length);
        Assert.True(_store.Change(s => s with { Ready = ready }));

        Assert.True(await Guard.ResultAsync(_dl.VerifyKeptAsync(ready, default), "intact"));
        Assert.True(File.Exists(path));
        Assert.Equal(ready, _store.Load().Ready);

        var tampered = (byte[])body.Clone();
        tampered[700] ^= 0xFF;
        File.WriteAllBytes(path, tampered);
        Assert.False(await Guard.ResultAsync(_dl.VerifyKeptAsync(ready, default), "tampered"));
        Assert.False(File.Exists(path));
        Assert.Null(_store.Load().Ready);
    }

    [Fact]
    public async Task A_missing_kept_installer_clears_the_record()
    {
        var ready = new ReadyInstaller("0.10.1", SetupName, Hex(Bytes(10)), 10);
        Assert.True(_store.Change(s => s with { Ready = ready }));
        Assert.False(await Guard.ResultAsync(_dl.VerifyKeptAsync(ready, default), "missing"));
        Assert.Null(_store.Load().Ready);
    }

    /// <summary>Wraps a real file; counts bytes written, and throws "disk full" on the <c>failOnWrite</c>-th write.</summary>
    private sealed class CountingStream(Stream inner, Action<int> counted, int failOnWrite) : Stream
    {
        private int _writes;

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (++_writes == failOnWrite) throw new IOException("disk full");
            counted(buffer.Length);
            return inner.WriteAsync(buffer, cancellationToken);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override void Flush() => inner.Flush();
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }
}
