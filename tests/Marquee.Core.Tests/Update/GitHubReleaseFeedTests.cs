using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Marquee.Core.Tests.IO;
using Marquee.Core.Update;
using Microsoft.Extensions.Time.Testing;

namespace Marquee.Core.Tests.Update;

public sealed class GitHubReleaseFeedTests
{
    private const string Tag = "v0.10.1";
    private static readonly string Digest = "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("setup"))).ToUpperInvariant();

    private readonly FakeGitHub _fake = new();
    private readonly FakeTimeProvider _clock = new();
    private readonly List<string> _log = [];
    private readonly GitHubReleaseFeed _feed;

    public GitHubReleaseFeedTests() => _feed = new GitHubReleaseFeed(UpdateHttp.CreateClient(_fake), _clock, _log.Add);

    private static JsonObject Body(string tag = Tag) => new()
    {
        ["tag_name"] = tag,
        ["draft"] = false,
        ["prerelease"] = false,
        ["html_url"] = GitHubReleaseFeed.ReleasePageUrl(tag),
        ["assets"] = new JsonArray(
            new JsonObject
            {
                ["name"] = "Marquee-0.10.1-setup.exe",
                ["browser_download_url"] = GitHubReleaseFeed.AssetUrl(tag, "Marquee-0.10.1-setup.exe"),
                ["size"] = 124_200_000,
                ["digest"] = Digest,
            },
            new JsonObject
            {
                ["name"] = "SHA256SUMS",
                ["browser_download_url"] = GitHubReleaseFeed.AssetUrl(tag, "SHA256SUMS"),
                ["size"] = 120,
            },
            new JsonObject
            {
                ["name"] = "Marquee-0.10.1-win-x64.zip",
                ["browser_download_url"] = "https://elsewhere.test/zip",
                ["size"] = 5,
            }),
    };

    private async Task<FeedResult> Get(JsonObject body)
    {
        _fake.Respond(GitHubReleaseFeed.LatestUrl, 200, body.ToJsonString());
        return await Guard.ResultAsync(_feed.GetLatestAsync(default), "latest");
    }

    private static JsonObject SetupAsset(JsonObject body) => (JsonObject)body["assets"]!.AsArray()[0]!;

    [Fact]
    public async Task The_request_is_exactly_the_documented_GET()
    {
        await Get(Body());
        var req = Assert.Single(_fake.Requests);
        Assert.Equal(HttpMethod.Get, req.Method);
        Assert.Equal(GitHubReleaseFeed.LatestUrl, req.RequestUri!.AbsoluteUri);
        Assert.Equal("", req.RequestUri.Query);
        Assert.Equal("application/vnd.github+json", req.Headers.Accept.Single().MediaType);
        Assert.Equal("2022-11-28", req.Headers.GetValues("X-GitHub-Api-Version").Single());
        Assert.Equal("Marquee", req.Headers.UserAgent.ToString()); // no version
        Assert.Null(req.Headers.Authorization);
        Assert.False(req.Headers.Contains("Cookie"));
        Assert.Contains($"update: checking GET {GitHubReleaseFeed.LatestUrl}", _log);
    }

    [Fact]
    public void The_client_never_times_out_by_itself_and_the_handler_never_redirects()
    {
        using var handler = (SocketsHttpHandler)UpdateHttp.CreateHandler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        using var client = UpdateHttp.CreateClient(_fake);
        Assert.Equal(Timeout.InfiniteTimeSpan, client.Timeout);
    }

    [Fact]
    public async Task A_valid_200_parses_the_release_and_both_assets()
    {
        var r = await Get(Body());
        Assert.Equal(FeedOutcome.Release, r.Outcome);
        var rel = r.Release!;
        Assert.Equal(new ReleaseVersion(0, 10, 1), rel.Version);
        Assert.Equal(Tag, rel.Tag);
        Assert.Equal(GitHubReleaseFeed.ReleasePageUrl(Tag), rel.HtmlUrl);
        Assert.Equal("Marquee-0.10.1-setup.exe", rel.Setup!.Name);
        Assert.Equal(GitHubReleaseFeed.AssetUrl(Tag, "Marquee-0.10.1-setup.exe"), rel.Setup.Url);
        Assert.Equal(124_200_000, rel.Setup.Size);
        Assert.Equal(Digest["sha256:".Length..].ToLowerInvariant(), rel.Setup.Sha256Digest);
        Assert.Equal("SHA256SUMS", rel.Sums!.Name);
        Assert.Equal(120, rel.Sums.Size);
        Assert.Null(rel.Sums.Sha256Digest);
    }

    [Fact]
    public async Task A_bad_digest_reads_as_none_and_the_asset_stays()
    {
        var body = Body();
        SetupAsset(body)["digest"] = "sha256:" + new string('a', 63);
        var r = await Get(body);
        Assert.Null(r.Release!.Setup!.Sha256Digest);
    }

    [Theory]
    [InlineData("draft")]
    [InlineData("prerelease")]
    public async Task Draft_or_prerelease_gives_none(string flag)
    {
        var body = Body();
        body[flag] = true;
        var r = await Get(body);
        Assert.Equal(FeedOutcome.NoRelease, r.Outcome);
        Assert.Null(r.Release);
    }

    [Theory]
    [InlineData("v1.2")]
    [InlineData("v1.2.3-rc.1")]
    [InlineData("1.2.3")]
    [InlineData("v1.2.3\n")]
    public async Task A_bad_tag_gives_none(string tag)
    {
        var body = Body();
        body["tag_name"] = tag;
        body["html_url"] = GitHubReleaseFeed.ReleasePageUrl(tag); // so only the tag rule can reject it
        var r = await Get(body);
        Assert.Equal(FeedOutcome.NoRelease, r.Outcome);
        Assert.Equal("bad tag_name", r.Detail);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_forged_asset_name_never_reaches_the_log_or_the_detail(bool urlMatchesTheForgedName)
    {
        const string forged = "Marquee-\nupdate: forged line-setup.exe";
        var body = Body();
        var setup = SetupAsset(body);
        setup["name"] = forged;
        setup["browser_download_url"] = urlMatchesTheForgedName ? GitHubReleaseFeed.AssetUrl(Tag, forged) : "https://elsewhere.test/x";
        var r = await Get(body);

        // A wrong URL rejects the release; a matching one is another version's installer, so no setup asset is taken.
        if (urlMatchesTheForgedName)
        {
            Assert.Equal(FeedOutcome.Release, r.Outcome);
            Assert.Null(r.Release!.Setup);
        }
        else
        {
            Assert.Equal(FeedOutcome.NoRelease, r.Outcome);
        }
        Assert.DoesNotContain("forged", r.Detail);
        Assert.All(_log, line => Assert.DoesNotContain("forged", line));
        Assert.All(_log, line => Assert.DoesNotContain('\n', line));
    }

    [Fact]
    public async Task A_foreign_html_url_gives_none()
    {
        var body = Body();
        body["html_url"] = "https://github.com/someone/else/releases/tag/" + Tag;
        var r = await Get(body);
        Assert.Equal(FeedOutcome.NoRelease, r.Outcome);
        Assert.Contains("html_url", r.Detail);
        Assert.Contains(_log, l => l.StartsWith($"update: release {Tag} rejected: "));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task A_foreign_asset_url_gives_none(int index)
    {
        var body = Body();
        ((JsonObject)body["assets"]!.AsArray()[index]!)["browser_download_url"] = "https://evil.test/Marquee-0.10.1-setup.exe";
        var r = await Get(body);
        Assert.Equal(FeedOutcome.NoRelease, r.Outcome);
    }

    [Fact]
    public async Task Another_versions_installer_is_ignored_but_its_url_is_still_checked()
    {
        var body = Body();
        body["assets"]!.AsArray().Add(new JsonObject
        {
            ["name"] = "Marquee-0.9.0-setup.exe",
            ["browser_download_url"] = GitHubReleaseFeed.AssetUrl(Tag, "Marquee-0.9.0-setup.exe"),
            ["size"] = 9,
        });
        var r = await Get(body);
        Assert.Equal("Marquee-0.10.1-setup.exe", r.Release!.Setup!.Name);

        body["assets"]!.AsArray().Add(new JsonObject
        {
            ["name"] = "Marquee-0.8.0-setup.exe",
            ["browser_download_url"] = "https://evil.test/x",
            ["size"] = 9,
        });
        Assert.Equal(FeedOutcome.NoRelease, (await Get(body)).Outcome);
    }

    [Fact]
    public async Task A_duplicate_setup_asset_gives_none()
    {
        var body = Body();
        body["assets"]!.AsArray().Add(JsonNode.Parse(SetupAsset(body).ToJsonString()));
        var r = await Get(body);
        Assert.Equal(FeedOutcome.NoRelease, r.Outcome);
        Assert.Contains("duplicate", r.Detail);
    }

    [Fact]
    public async Task Missing_assets_are_null_not_a_rejection()
    {
        var body = Body();
        body.Remove("assets");
        var r = await Get(body);
        Assert.Equal(FeedOutcome.Release, r.Outcome);
        Assert.Null(r.Release!.Setup);
        Assert.Null(r.Release.Sums);
    }

    [Fact]
    public async Task A_404_gives_none()
    {
        // Unscripted: the fake answers 404.
        var r = await Guard.ResultAsync(_feed.GetLatestAsync(default), "404");
        Assert.Equal(FeedOutcome.NoRelease, r.Outcome);
    }

    [Theory]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    [InlineData(301)]
    public async Task Other_statuses_are_a_logged_failure(int status)
    {
        _fake.Respond(GitHubReleaseFeed.LatestUrl, status, "");
        var r = await Guard.ResultAsync(_feed.GetLatestAsync(default), "status");
        Assert.Equal(FeedOutcome.Failed, r.Outcome);
        Assert.Contains(_log, l => l.StartsWith("update: check failed: ") && l.Contains($"HTTP {status}"));
        if (status is 403 or 429) Assert.Contains(_log, l => l.Contains("(rate limited)"));
    }

    [Theory]
    [InlineData("{bad")]
    [InlineData("")]
    [InlineData("[1,2]")]
    public async Task Malformed_json_is_a_logged_failure(string text)
    {
        _fake.Respond(GitHubReleaseFeed.LatestUrl, 200, text);
        var r = await Guard.ResultAsync(_feed.GetLatestAsync(default), "malformed");
        Assert.Equal(FeedOutcome.Failed, r.Outcome);
        Assert.Contains(_log, l => l.StartsWith("update: check failed: "));
    }

    [Fact]
    public async Task A_body_over_1_MiB_is_a_failure()
    {
        _fake.Respond(GitHubReleaseFeed.LatestUrl, 200, "{\"pad\":\"" + new string('a', GitHubReleaseFeed.MaxBodyBytes + 1) + "\"}");
        var r = await Guard.ResultAsync(_feed.GetLatestAsync(default), "big");
        Assert.Equal(FeedOutcome.Failed, r.Outcome);
    }

    [Fact]
    public async Task A_body_longer_than_it_declared_is_cut_at_the_cap()
    {
        var big = Encoding.UTF8.GetBytes("{\"pad\":\"" + new string('a', GitHubReleaseFeed.MaxBodyBytes + 1) + "\"}");
        _fake.RespondStream(GitHubReleaseFeed.LatestUrl, new MemoryStream(big), 100);
        var r = await Guard.ResultAsync(_feed.GetLatestAsync(default), "lying length");
        Assert.Equal(FeedOutcome.Failed, r.Outcome);
    }

    [Theory]
    [InlineData("""{"size":0}""", "setup")]
    [InlineData("""{"size":-1}""", "setup")]
    [InlineData("""{"size":1.5}""", "setup")]
    [InlineData("""{"size":"12"}""", "setup")]
    [InlineData("""{"size":null}""", "setup")]
    [InlineData("""{"digest":null}""", "setup")]
    [InlineData("""{"name":null}""", "setup")]
    [InlineData("""{"size":0}""", "root")]
    [InlineData("""{"assets":null}""", "root")]
    [InlineData("""{"assets":{}}""", "root")]
    [InlineData("""{"tag_name":null}""", "root")]
    [InlineData("""{"draft":null}""", "root")]
    [InlineData("""{"html_url":null}""", "root")]
    public async Task Odd_field_values_never_throw(string patch, string target)
    {
        var body = Body();
        var node = target == "root" ? body : SetupAsset(body);
        foreach (var (key, value) in JsonNode.Parse(patch)!.AsObject().ToArray()) node[key] = value?.DeepClone();
        var r = await Get(body);
        Assert.NotEqual(FeedOutcome.Failed, r.Outcome);
        if (target == "setup" && !patch.Contains("digest")) Assert.Null(r.Release?.Setup);
        if (patch.Contains("digest")) Assert.Null(r.Release!.Setup!.Sha256Digest);
        if (target == "root" && patch.Contains("tag_name")) Assert.Equal(FeedOutcome.NoRelease, r.Outcome);
    }

    [Fact]
    public async Task A_request_that_never_answers_times_out_on_the_fake_clock()
    {
        _fake.Hang(GitHubReleaseFeed.LatestUrl);
        var task = _feed.GetLatestAsync(default);
        await Guard.CompletedAsync(_fake.RequestPending, "request pending");
        Assert.False(task.IsCompleted);
        _clock.Advance(GitHubReleaseFeed.Timeout);
        var r = await Guard.ResultAsync(task, "timed out");
        Assert.Equal(FeedOutcome.Failed, r.Outcome);
        Assert.Contains("timeout", r.Detail);
        Assert.Contains(_log, l => l.StartsWith("update: check failed: TaskCanceledException (timeout)"));
    }

    [Fact]
    public async Task A_body_that_stalls_times_out_on_the_fake_clock()
    {
        var stream = new SignalStream(Encoding.UTF8.GetBytes("{\"tag_name\""));
        _fake.RespondStream(GitHubReleaseFeed.LatestUrl, stream, 1000);
        var task = _feed.GetLatestAsync(default);
        await Guard.CompletedAsync(stream.ReadPending(1), "body read pending");
        Assert.False(task.IsCompleted);
        _clock.Advance(GitHubReleaseFeed.Timeout);
        var r = await Guard.ResultAsync(task, "body timed out");
        Assert.Equal(FeedOutcome.Failed, r.Outcome);
        Assert.Contains("timeout", r.Detail);
    }

    [Fact]
    public async Task A_cancelled_caller_is_a_failure_not_a_throw()
    {
        _fake.Hang(GitHubReleaseFeed.LatestUrl);
        using var cts = new CancellationTokenSource();
        var task = _feed.GetLatestAsync(cts.Token);
        await Guard.CompletedAsync(_fake.RequestPending, "request pending");
        cts.Cancel();
        var r = await Guard.ResultAsync(task, "cancelled");
        Assert.Equal(FeedOutcome.Failed, r.Outcome);
        Assert.DoesNotContain("timeout", r.Detail);
    }

    [Fact]
    public void The_helpers_build_the_documented_urls()
    {
        Assert.Equal("https://github.com/athrvk/marquee-hdr-player/releases/tag/v0.10.1", GitHubReleaseFeed.ReleasePageUrl(Tag));
        Assert.Equal("https://github.com/athrvk/marquee-hdr-player/releases/download/v0.10.1/SHA256SUMS", GitHubReleaseFeed.AssetUrl(Tag, "SHA256SUMS"));
        Assert.Equal("Marquee-0.10.1-setup.exe", GitHubReleaseFeed.SetupAssetName(new ReleaseVersion(0, 10, 1)));
    }
}
