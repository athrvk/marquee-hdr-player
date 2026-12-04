using Marquee.Core.Update;

namespace Marquee.Core.Tests.Update;

public sealed class FolderFeedHandlerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "marquee-feed-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly HttpClient _http;

    public FolderFeedHandlerTests()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "latest.json"), "{\"tag_name\":\"v0.0.2\"}");
        File.WriteAllBytes(Path.Combine(_dir, "Marquee-0.0.2-setup.exe"), [1, 2, 3, 4, 5]);
        _http = UpdateHttp.CreateClient(new FolderFeedHandler(_dir));
    }

    public void Dispose()
    {
        _http.Dispose();
        try { Directory.Delete(_dir, true); } catch (Exception) { }
    }

    [Fact]
    public async Task Serves_latest_and_assets_and_404s_everything_else()
    {
        using var latest = await _http.GetAsync(GitHubReleaseFeed.LatestUrl);
        Assert.Equal(System.Net.HttpStatusCode.OK, latest.StatusCode);
        Assert.Equal("{\"tag_name\":\"v0.0.2\"}", await latest.Content.ReadAsStringAsync());

        using var asset = await _http.GetAsync(GitHubReleaseFeed.AssetUrl("v0.0.2", "Marquee-0.0.2-setup.exe"));
        Assert.Equal(System.Net.HttpStatusCode.OK, asset.StatusCode);
        Assert.Equal(5, asset.Content.Headers.ContentLength);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, await asset.Content.ReadAsByteArrayAsync());

        // Any tag serves the same file.
        using (var other = await _http.GetAsync(GitHubReleaseFeed.AssetUrl("v9.9.9", "Marquee-0.0.2-setup.exe")))
            Assert.Equal(System.Net.HttpStatusCode.OK, other.StatusCode);

        foreach (var url in new[]
        {
            GitHubReleaseFeed.AssetUrl("v0.0.2", "..\\x"),
            GitHubReleaseFeed.AssetUrl("v0.0.2", "..%5Clatest.json"),
            GitHubReleaseFeed.AssetUrl("v0.0.2", "sub%2Ffile"),
            GitHubReleaseFeed.AssetUrl("v0.0.2", "missing.exe"),
            GitHubReleaseFeed.AssetUrl("v0.0.2", "NUL"),
            GitHubReleaseFeed.AssetUrl("v0.0.2", "CON"),
            GitHubReleaseFeed.AssetUrl("v0.0.2", ""),
            "https://github.com/athrvk/marquee-hdr-player/releases/download/Marquee-0.0.2-setup.exe",
            "https://example.com/",
            GitHubReleaseFeed.LatestUrl + "?x=1",
        })
        {
            using var response = await _http.GetAsync(url);
            Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Fact]
    public async Task Only_GET_is_answered_and_a_missing_latest_is_404()
    {
        using (var post = await _http.PostAsync(GitHubReleaseFeed.LatestUrl, null))
            Assert.Equal(System.Net.HttpStatusCode.NotFound, post.StatusCode);
        File.Delete(Path.Combine(_dir, "latest.json"));
        using var missing = await _http.GetAsync(GitHubReleaseFeed.LatestUrl);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, missing.StatusCode);
    }
}
