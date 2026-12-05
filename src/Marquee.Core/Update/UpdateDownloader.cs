using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Marquee.Core.Update;

public enum DownloadOutcome { Verified, Cancelled, Failed, ChecksumMismatch, Busy }

/// <summary><see cref="Ready"/> is set only for <see cref="DownloadOutcome.Verified"/>. <see cref="Detail"/> is for the log (no URLs).</summary>
public sealed record DownloadResult(DownloadOutcome Outcome, ReadyInstaller? Ready, string Detail);

/// <summary>
/// Downloads the installer for an offer and keeps it only when it is the file the release published: both start URLs must be this
/// repository's download URLs for the tag, <c>SHA256SUMS</c> is read first (at most 64 KB), then the installer is streamed into a
/// <c>.part</c> file while it is hashed. The byte count, the sums line and the API digest (when there is one) must all agree, or
/// everything is deleted. Redirects are followed by hand (https only, at most <see cref="MaxRedirects"/>); every timeout runs on
/// the injected clock. One download at a time. Never throws.
/// </summary>
public sealed class UpdateDownloader
{
    public static readonly TimeSpan HeadersTimeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);
    public const long MaxInstallerBytes = 512L * 1024 * 1024;
    public const int MaxRedirects = 5;

    private const int BufferSize = 81_920;

    private readonly HttpClient _http;
    private readonly TimeProvider _clock;
    private readonly UpdateStore _store;
    private readonly string _updatesDir;
    private readonly Action<string>? _log;
    private readonly Func<string, Stream> _createFile;
    private int _running;

    public UpdateDownloader(HttpClient http, TimeProvider clock, UpdateStore store, string updatesDir, Action<string>? log = null)
        : this(http, clock, store, updatesDir, log, null)
    {
    }

    /// <summary>Tests only: <paramref name="createFile"/> opens the <c>.part</c> file for writing.</summary>
    internal UpdateDownloader(
        HttpClient http, TimeProvider clock, UpdateStore store, string updatesDir, Action<string>? log, Func<string, Stream>? createFile)
    {
        _http = http;
        _clock = clock;
        _store = store;
        _updatesDir = updatesDir;
        _log = log;
        _createFile = createFile ?? (p => new FileStream(p, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, useAsync: true));
    }

    public static string PartPath(string updatesDir, ReleaseVersion v)
        => Path.Combine(updatesDir, GitHubReleaseFeed.SetupAssetName(v) + ".part");

    /// <summary>A failure with its outcome, thrown inside the download and turned into the result at the top.</summary>
    private sealed class Failure(DownloadOutcome outcome, string detail) : Exception(detail)
    {
        public DownloadOutcome Outcome { get; } = outcome;
    }

    public async Task<DownloadResult> DownloadAsync(UpdateOffer offer, Action<int>? progress, CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return new DownloadResult(DownloadOutcome.Busy, null, "another download is running");
        try
        {
            return await RunAsync(offer, progress, ct).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    private async Task<DownloadResult> RunAsync(UpdateOffer offer, Action<int>? progress, CancellationToken ct)
    {
        try
        {
            return await DownloadCoreAsync(offer, progress, ct).ConfigureAwait(false);
        }
        catch (Failure f)
        {
            if (f.Outcome == DownloadOutcome.ChecksumMismatch) _log?.Invoke("update: checksum mismatch, file deleted");
            else _log?.Invoke($"update: download failed: {f.Message}");
            return new DownloadResult(f.Outcome, null, f.Message);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Not logged here: the caller cancelled, and it logs the one line with its reason (design "The log").
            return new DownloadResult(DownloadOutcome.Cancelled, null, "cancelled");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            var detail = ex is HttpRequestException ? "request failed (HttpRequestException)" : $"file error ({ex.GetType().Name})";
            _log?.Invoke($"update: download failed: {detail}");
            return new DownloadResult(DownloadOutcome.Failed, null, detail);
        }
    }

    private async Task<DownloadResult> DownloadCoreAsync(UpdateOffer offer, Action<int>? progress, CancellationToken ct)
    {
        var (setup, sums) = Validate(offer);
        var setupName = setup.Name;

        var sumsText = await FetchSumsAsync(sums.Url, ct).ConfigureAwait(false);
        if (!Sha256Sums.TryParse(sumsText, out var table, out var parseError))
            throw new Failure(DownloadOutcome.Failed, $"{GitHubReleaseFeed.SumsAssetName} is not usable: {parseError}");
        if (!table.TryGetValue(setupName, out var expected))
            throw new Failure(DownloadOutcome.Failed, $"{GitHubReleaseFeed.SumsAssetName} has no entry for {setupName}");

        Directory.CreateDirectory(_updatesDir);
        var part = PartPath(_updatesDir, offer.Version);
        var final = Path.Combine(_updatesDir, setupName);
        var moved = false;
        try
        {
            _log?.Invoke($"update: downloading {setupName} ({(setup.Size / 1_000_000.0).ToString("F1", CultureInfo.InvariantCulture)} MB)");
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long count = 0;
            var overLong = false;
            var truncated = false;

            using (var response = await OpenAsync(setup.Url, ct).ConfigureAwait(false))
            {
                var declared = response.Content.Headers.ContentLength;
                await using var file = _createFile(part);
                var lastPercent = 0;
                string Stalled() => $"stalled {StallTimeout.TotalSeconds:F0} s at {(int)Math.Min(100, count * 100 / setup.Size)} %";

                await PumpAsync(response, async (chunk, token) =>
                {
                    if (count + chunk.Length > setup.Size)
                    {
                        overLong = true;
                        return false;
                    }
                    hash.AppendData(chunk.Span);
                    await file.WriteAsync(chunk, token).ConfigureAwait(false);
                    count += chunk.Length;
                    var percent = (int)(count * 100 / setup.Size);
                    if (percent != lastPercent)
                    {
                        lastPercent = percent;
                        progress?.Invoke(percent);
                    }
                    return true;
                }, Stalled, ct).ConfigureAwait(false);

                await file.FlushAsync(ct).ConfigureAwait(false);
                truncated = !overLong && declared is { } d && count < d;
            }

            if (truncated) throw new Failure(DownloadOutcome.Failed, $"ended early at {count * 100 / setup.Size} %");
            if (overLong || count != setup.Size) throw new Failure(DownloadOutcome.ChecksumMismatch, "size differs from the release's");

            var actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            if (!string.Equals(actual, expected, StringComparison.Ordinal))
                throw new Failure(DownloadOutcome.ChecksumMismatch, "SHA-256 differs from SHA256SUMS");
            if (setup.Sha256Digest is { } digest && !string.Equals(actual, digest, StringComparison.OrdinalIgnoreCase))
                throw new Failure(DownloadOutcome.ChecksumMismatch, "SHA-256 differs from the release digest");

            // A file left from an earlier run for this version is ours: replace it.
            if (File.Exists(final)) File.Delete(final);
            File.Move(part, final);
            moved = true;

            var ready = new ReadyInstaller(offer.Version.ToString(), setupName, actual, count);
            if (!_store.Change(s => s with { Ready = ready }))
                throw new Failure(DownloadOutcome.Failed, "state not saved");
            moved = false; // recorded: the final file stays
            _log?.Invoke($"update: verified sha256 {Abbreviate(actual)} (SHA256SUMS{(setup.Sha256Digest is null ? "" : ", digest")})");
            return new DownloadResult(DownloadOutcome.Verified, ready, "");
        }
        finally
        {
            DeleteQuietly(part);
            if (moved) DeleteQuietly(final);
        }
    }

    /// <summary>
    /// Re-hashes a kept installer. False means it is not usable: it was missing or no longer matches, the file is deleted and
    /// <see cref="UpdateState.Ready"/> is cleared. A cancelled check throws <see cref="OperationCanceledException"/> and touches nothing.
    /// </summary>
    public async Task<bool> VerifyKeptAsync(ReadyInstaller ready, CancellationToken ct)
    {
        var path = Path.Combine(_updatesDir, ready.File);
        string? actual = null;
        long length = -1;
        try
        {
            if (File.Exists(path))
            {
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);
                length = stream.Length;
                actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false)).ToLowerInvariant();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.Invoke($"update: kept installer unreadable ({ex.GetType().Name})");
        }

        if (actual is not null && length == ready.Size && string.Equals(actual, ready.Sha256, StringComparison.OrdinalIgnoreCase)) return true;

        _log?.Invoke(actual is null ? "update: kept installer missing, record cleared" : "update: kept installer no longer matches, file deleted");
        DeleteQuietly(path);
        _store.Change(s => s.Ready is { } r && r.File == ready.File && r.Version == ready.Version ? s with { Ready = null } : s);
        return false;
    }

    private static (ReleaseAsset Setup, ReleaseAsset Sums) Validate(UpdateOffer offer)
    {
        if (offer.PageOnly || offer.Setup is not { } setup || offer.Sums is not { } sums)
            throw new Failure(DownloadOutcome.Failed, "this release offers no download");
        var setupName = GitHubReleaseFeed.SetupAssetName(offer.Version);
        if (setup.Name != setupName || setup.Url != GitHubReleaseFeed.AssetUrl(offer.Tag, setupName)
            || sums.Name != GitHubReleaseFeed.SumsAssetName || sums.Url != GitHubReleaseFeed.AssetUrl(offer.Tag, GitHubReleaseFeed.SumsAssetName))
            throw new Failure(DownloadOutcome.Failed, "an asset is not this repository's download URL");
        if (setup.Size <= 0 || setup.Size > MaxInstallerBytes)
            throw new Failure(DownloadOutcome.Failed, $"installer size {setup.Size} is outside 1..{MaxInstallerBytes}");
        return (setup, sums);
    }

    private async Task<string> FetchSumsAsync(string url, CancellationToken ct)
    {
        using var response = await OpenAsync(url, ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        await PumpAsync(response, async (chunk, token) =>
        {
            if (buffer.Length + chunk.Length > Sha256Sums.MaxBytes)
                throw new Failure(DownloadOutcome.Failed, $"{GitHubReleaseFeed.SumsAssetName} is over {Sha256Sums.MaxBytes} bytes");
            await buffer.WriteAsync(chunk, token).ConfigureAwait(false);
            return true;
        }, () => $"stalled {StallTimeout.TotalSeconds:F0} s reading {GitHubReleaseFeed.SumsAssetName}", ct).ConfigureAwait(false);
        try
        {
            return new UTF8Encoding(false, true).GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
        catch (ArgumentException)
        {
            throw new Failure(DownloadOutcome.Failed, $"{GitHubReleaseFeed.SumsAssetName} is not valid UTF-8");
        }
    }

    /// <summary>
    /// Reads the body into <paramref name="sink"/> (which returns false to stop early). The stall timer is armed before every
    /// read, so a read that has not returned 30 s later fails the download.
    /// </summary>
    private async Task PumpAsync(
        HttpResponseMessage response, Func<ReadOnlyMemory<byte>, CancellationToken, Task<bool>> sink, Func<string> stalled, CancellationToken ct)
    {
        using var stall = new CancellationTokenSource(Timeout.InfiniteTimeSpan, _clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, stall.Token);
        var buffer = new byte[BufferSize];
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
            while (true)
            {
                stall.CancelAfter(StallTimeout);
                var n = await body.ReadAsync(buffer.AsMemory(), linked.Token).ConfigureAwait(false);
                if (n == 0) return;
                if (!await sink(buffer.AsMemory(0, n), ct).ConfigureAwait(false)) return;
            }
        }
        catch (OperationCanceledException) when (stall.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new Failure(DownloadOutcome.Failed, stalled());
        }
    }

    /// <summary>
    /// GETs <paramref name="url"/>, following redirects by hand: https only, at most <see cref="MaxRedirects"/>. The headers timeout
    /// covers each <c>SendAsync</c> only, never the body. The caller disposes the 200 response. A redirect target is never logged.
    /// </summary>
    private async Task<HttpResponseMessage> OpenAsync(string url, CancellationToken ct)
    {
        var uri = new Uri(url);
        var hops = 0;
        while (true)
        {
            using var headers = new CancellationTokenSource(HeadersTimeout, _clock);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, headers.Token);
            HttpResponseMessage response;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (headers.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                throw new Failure(DownloadOutcome.Failed, $"no response within {HeadersTimeout.TotalSeconds:F0} s");
            }

            var status = (int)response.StatusCode;
            if (status is 301 or 302 or 303 or 307 or 308)
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (location is null) throw new Failure(DownloadOutcome.Failed, $"HTTP {status} without a Location");
                if (hops >= MaxRedirects) throw new Failure(DownloadOutcome.Failed, $"more than {MaxRedirects} redirects");
                hops++;
                var next = location.IsAbsoluteUri ? location : new Uri(uri, location);
                if (next.Scheme != Uri.UriSchemeHttps) throw new Failure(DownloadOutcome.Failed, "a redirect to a non-https URL was refused");
                uri = next;
                continue;
            }
            if (response.StatusCode != HttpStatusCode.OK)
            {
                response.Dispose();
                throw new Failure(DownloadOutcome.Failed, $"HTTP {status}");
            }
            return response;
        }
    }

    /// <summary>The first 4 and last 4 hex digits joined by an ellipsis.</summary>
    private static string Abbreviate(string hex) => $"{hex[..4]}\u2026{hex[^4..]}";

    private static void DeleteQuietly(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
