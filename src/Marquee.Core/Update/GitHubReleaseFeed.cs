using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Marquee.Core.Update;

/// <summary>A release that passed every validation. <see cref="Setup"/> and <see cref="Sums"/> are null when absent or unusable.</summary>
public sealed record GitHubRelease(ReleaseVersion Version, string Tag, string HtmlUrl, ReleaseAsset? Setup, ReleaseAsset? Sums);

public enum FeedOutcome
{
    /// <summary>A valid, published, non-pre-release release.</summary>
    Release,

    /// <summary>Nothing to offer: no release (404) or one that failed validation.</summary>
    NoRelease,

    /// <summary>The request failed (network, timeout, HTTP status, bad body). Worth a log line, never an offer.</summary>
    Failed,
}

public sealed record FeedResult(FeedOutcome Outcome, GitHubRelease? Release, string Detail);

/// <summary>
/// One unauthenticated <c>GET</c> of the repository's latest release, validated hard: the tag, the draft and pre-release flags, the
/// release page URL and the asset URLs must all be exactly what the Release workflow produces for this repository, so a tampered or
/// redirected answer offers nothing. <see cref="GetLatestAsync"/> never throws.
/// </summary>
public sealed class GitHubReleaseFeed(HttpClient http, TimeProvider clock, Action<string>? log = null)
{
    public const string Repository = "athrvk/marquee-hdr-player";
    public const string LatestUrl = "https://api.github.com/repos/" + Repository + "/releases/latest";
    public const string UserAgent = "Marquee";
    public const string ApiVersion = "2022-11-28";
    public const string SumsAssetName = "SHA256SUMS";
    public const int MaxBodyBytes = 1_048_576;

    /// <summary>The whole request, headers and body, is cut after this long (on the injected clock).</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    public static string ReleasePageUrl(string tag) => $"https://github.com/{Repository}/releases/tag/{tag}";

    public static string AssetUrl(string tag, string name) => $"https://github.com/{Repository}/releases/download/{tag}/{name}";

    public static string SetupAssetName(ReleaseVersion v) => $"Marquee-{v}-setup.exe";

    public async Task<FeedResult> GetLatestAsync(CancellationToken ct)
    {
        log?.Invoke($"update: checking GET {LatestUrl}");
        try
        {
            using var timeout = new CancellationTokenSource(Timeout, clock);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            request.Headers.Add("X-GitHub-Api-Version", ApiVersion);
            request.Headers.UserAgent.ParseAdd(UserAgent);

            try
            {
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotFound) return NoRelease("HTTP 404");
                if (response.StatusCode != HttpStatusCode.OK)
                {
                    var status = (int)response.StatusCode;
                    var limited = status is 403 or 429 ? " (rate limited)" : "";
                    return Failed($"HTTP {status}{limited}");
                }

                var body = await ReadCappedAsync(response, linked.Token).ConfigureAwait(false);
                if (body is null) return Failed($"response over {MaxBodyBytes} bytes");
                return Parse(body);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                return Failed("TaskCanceledException (timeout)");
            }
            catch (OperationCanceledException)
            {
                return Failed("cancelled");
            }
        }
        catch (HttpRequestException ex)
        {
            return Failed($"HttpRequestException: {ex.Message}");
        }
        catch (JsonException)
        {
            return Failed("malformed JSON");
        }
        catch (Exception ex)
        {
            return Failed(ex.GetType().Name);
        }
    }

    private static async Task<byte[]?> ReadCappedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength is > MaxBodyBytes) return null;
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        while (true)
        {
            var n = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (n == 0) return buffer.ToArray();
            if (buffer.Length + n > MaxBodyBytes) return null;
            buffer.Write(chunk, 0, n);
        }
    }

    private FeedResult Parse(byte[] body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return Failed("malformed JSON");

        var rawTag = Str(root, "tag_name");
        if (!ReleaseVersion.TryParseTag(rawTag, out var version)) return Rejected("(unparsable tag)", "bad tag_name");
        var tag = rawTag!;
        if (Flag(root, "draft") != false) return Rejected(tag, "draft");
        if (Flag(root, "prerelease") != false) return Rejected(tag, "pre-release");
        var html = Str(root, "html_url");
        if (!string.Equals(html, ReleasePageUrl(tag), StringComparison.Ordinal))
            return Rejected(tag, "html_url is not this repository's release page");

        ReleaseAsset? setup = null, sums = null;
        bool setupSeen = false, sumsSeen = false;
        var setupName = SetupAssetName(version);
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assets.EnumerateArray())
            {
                if (a.ValueKind != JsonValueKind.Object) continue;
                var name = Str(a, "name");
                if (name is null) continue;
                var isSums = name == SumsAssetName;
                var isSetup = name.StartsWith("Marquee-", StringComparison.Ordinal) && name.EndsWith("-setup.exe", StringComparison.Ordinal);
                if (!isSums && !isSetup) continue;

                // Any setup or sums asset, whatever its name, must point at this repository's download URL for this tag.
                if (!string.Equals(Str(a, "browser_download_url"), AssetUrl(tag, name), StringComparison.Ordinal))
                    return Rejected(tag, $"{(isSums ? SumsAssetName : "setup")} asset URL is not this repository's download URL");
                if (!isSums && name != setupName) continue; // another version's installer: ignored

                if (isSums ? sumsSeen : setupSeen) return Rejected(tag, $"duplicate {(isSums ? SumsAssetName : "setup")} asset");
                if (isSums) sumsSeen = true; else setupSeen = true;

                ReleaseAsset? asset = null;
                if (a.TryGetProperty("size", out var sz) && sz.ValueKind == JsonValueKind.Number && sz.TryGetInt64(out var size) && size > 0)
                    asset = new ReleaseAsset(name, AssetUrl(tag, name), size, Digest(Str(a, "digest")));
                if (isSums) sums = asset; else setup = asset;
            }
        }
        return new FeedResult(FeedOutcome.Release, new GitHubRelease(version, tag, html!, setup, sums), "");
    }

    private static string? Str(JsonElement o, string name)
        => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool? Flag(JsonElement o, string name)
        => o.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    // "sha256:<64 hex>" (any case) -> lowercase hex; anything else -> none.
    private static string? Digest(string? text)
    {
        const string prefix = "sha256:";
        if (text is null || !text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var hex = text[prefix.Length..];
        return hex.Length == 64 && hex.All(Uri.IsHexDigit) ? hex.ToLowerInvariant() : null;
    }

    private FeedResult NoRelease(string detail)
    {
        log?.Invoke($"update: no release ({detail})");
        return new FeedResult(FeedOutcome.NoRelease, null, detail);
    }

    private FeedResult Rejected(string tag, string why)
    {
        log?.Invoke($"update: release {tag} rejected: {why}");
        return new FeedResult(FeedOutcome.NoRelease, null, why);
    }

    private FeedResult Failed(string detail)
    {
        log?.Invoke($"update: check failed: {detail}");
        return new FeedResult(FeedOutcome.Failed, null, detail);
    }
}
