using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Marquee.Core.Identity;

/// <summary>
/// Looks a parsed release up in Stremio's public Cinemeta catalogue (search, then meta for the synopsis and
/// episode title), through <see cref="CinemetaCache"/>. Never throws; a failure is one log line and a null match.
/// </summary>
public sealed partial class CinemetaClient(
    CinemetaCache cache, TimeProvider clock, HttpMessageHandler? handler = null, Action<string>? log = null)
{
    public const string BaseUrl = "https://v3-cinemeta.strem.io";
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly HttpClient _http = handler is null
        ? new HttpClient { Timeout = Timeout.InfiniteTimeSpan }
        : new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NonAlphanumeric();

    /// <summary>The match for a release, or null when Cinemeta has none or cannot be reached.</summary>
    public async Task<CinemetaMatch?> LookupAsync(ReleaseInfo release, CancellationToken ct = default)
    {
        string? key = null;
        try
        {
            // A title with no letters or digits (any script) normalizes to nothing: it can't be matched safely, so don't ask.
            if (Normalize(release.Title).Length == 0) return null;
            key = CacheKey(release);
            if (cache.TryGet(key, out var cached)) return cached;

            var match = await FetchAsync(release, ct).ConfigureAwait(false);
            cache.PutAnswer(key, match);
            return match;
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                log?.Invoke($"cinemeta lookup failed: {ex.GetType().Name}");
                if (key is not null) cache.PutFailure(key);
            }

            return null;
        }
    }

    /// <summary>NFKD, no combining marks, lower case, letters and digits of any script kept, "&amp;" as "and", every other symbol a single space.</summary>
    public static string Normalize(string title)
    {
        var sb = new StringBuilder();
        foreach (var c in (title ?? "").Normalize(NormalizationForm.FormKD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.EnclosingMark) continue;
            sb.Append(c == '&' ? " and " : char.ToLowerInvariant(c));
        }

        return NonAlphanumeric().Replace(sb.ToString(), " ").Trim();
    }

    private static bool YearMismatch(int? wanted, int? candidate) =>
        wanted is int w && candidate is int c && Math.Abs(w - c) > 1;

    internal static string CacheKey(ReleaseInfo r) =>
        $"{TypeOf(r)}|{Normalize(r.Title)}|{r.Year?.ToString(CultureInfo.InvariantCulture)}|" +
        (r.IsSeries ? $"S{r.Season}E{r.Episodes.FirstOrDefault()}" : "");

    private static string TypeOf(ReleaseInfo r) => r.IsSeries ? "series" : "movie";

    private async Task<CinemetaMatch?> FetchAsync(ReleaseInfo release, CancellationToken ct)
    {
        var type = TypeOf(release);
        var searchUrl = $"{BaseUrl}/catalog/{type}/top/search={Uri.EscapeDataString(release.Title)}.json";
        using var search = JsonDocument.Parse(await GetAsync(searchUrl, ct).ConfigureAwait(false));
        if (search.RootElement.ValueKind != JsonValueKind.Object
            || !search.RootElement.TryGetProperty("metas", out var metas)
            || metas.ValueKind != JsonValueKind.Array)
            throw new FormatException("no metas array");

        var wanted = Normalize(release.Title);
        // A non-Latin title (a localized release name) can't equal Cinemeta's English name; Cinemeta's search does
        // understand it, so a lone, year-consistent result is trusted (acceptance finding, 2026-12-01).
        var nonLatin = wanted.Any(char.IsLetter) && !wanted.Any(c => c is >= 'a' and <= 'z');
        var candidates = new List<(string Id, int? Year)>();
        string? id = null;
        foreach (var m in metas.EnumerateArray())
        {
            if (m.ValueKind != JsonValueKind.Object) continue;
            var mid = Str(m, "id");
            var name = Str(m, "name");
            if (mid is null || name is null) continue;
            var year = YearOf(Str(m, "releaseInfo"));
            candidates.Add((mid, year));
            var normalized = Normalize(name);
            if (normalized.Length == 0 || normalized != wanted) continue;
            if (YearMismatch(release.Year, year)) continue;
            id = mid;
            break;
        }

        if (id is null && nonLatin && metas.GetArrayLength() == 1 && candidates.Count == 1
            && !YearMismatch(release.Year, candidates[0].Year))
            id = candidates[0].Id;

        if (id is null) return null;

        var metaUrl = $"{BaseUrl}/meta/{type}/{Uri.EscapeDataString(id)}.json";
        using var metaDoc = JsonDocument.Parse(await GetAsync(metaUrl, ct).ConfigureAwait(false));
        if (metaDoc.RootElement.ValueKind != JsonValueKind.Object
            || !metaDoc.RootElement.TryGetProperty("meta", out var meta)
            || meta.ValueKind != JsonValueKind.Object)
            throw new FormatException("no meta object");

        var synopsis = Str(meta, "description");
        string? episodeTitle = null;
        Dictionary<string, string>? episodeNames = null;
        if (release.IsSeries && meta.TryGetProperty("videos", out var videos) && videos.ValueKind == JsonValueKind.Array)
        {
            var ep = release.Episodes.FirstOrDefault();
            var found = false;
            foreach (var v in videos.EnumerateArray())
            {
                if (v.ValueKind != JsonValueKind.Object) continue;
                var vs = Num(v, "season");
                var ve = Num(v, "episode");
                if (vs is null || ve is null) continue;
                if (Str(v, "name") is { } vn) (episodeNames ??= [])[$"S{vs}E{ve}"] = vn;
                if (found || vs != release.Season || ve != ep) continue;
                found = true;
                episodeTitle = Str(v, "name");
                synopsis = Str(v, "overview") ?? synopsis;
            }
        }

        return new CinemetaMatch(
            Str(meta, "id") ?? id, Str(meta, "type") ?? type, Str(meta, "name") ?? release.Title,
            YearOf(Str(meta, "releaseInfo")), episodeTitle, synopsis, episodeNames);
    }

    private async Task<string> GetAsync(string url, CancellationToken ct)
    {
        using var timeout = new CancellationTokenSource(RequestTimeout, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        using var response = await _http.GetAsync(url, linked.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(linked.Token).ConfigureAwait(false);
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String && p.GetString() is { Length: > 0 } s ? s : null;

    private static int? Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var n) ? n : null;

    private static int? YearOf(string? releaseInfo) =>
        releaseInfo is { Length: >= 4 } && int.TryParse(releaseInfo.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var y)
            ? y : null;
}
