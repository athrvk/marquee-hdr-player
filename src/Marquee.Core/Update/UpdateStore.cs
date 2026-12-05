using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Marquee.Core.Update;

/// <summary>One downloadable file of a release. <see cref="Sha256Digest"/> is lowercase hex, or null when the feed gave none.</summary>
public sealed record ReleaseAsset(string Name, string Url, long Size, string? Sha256Digest);

/// <summary>The last validated release, so a launch within 24 h can still offer it without a request.</summary>
public sealed record CachedRelease(string Version, string Tag, string HtmlUrl, ReleaseAsset? Setup, ReleaseAsset? Sums);

/// <summary>A downloaded, verified installer waiting in the updates folder.</summary>
public sealed record ReadyInstaller(string Version, string File, string Sha256, long Size);

/// <summary>An install in flight. Start times are UTC FILETIME (<c>Process.StartTime.ToFileTimeUtc()</c>), compared exactly.</summary>
public sealed record PendingInstall(string Version, string FromVersion, int MarqueePid, long MarqueeStart, int? SetupPid = null, long? SetupStart = null);

/// <summary>The contents of <c>update.json</c>.</summary>
public sealed record UpdateState(
    bool NoticeShown = false,
    DateTimeOffset? LastCheckUtc = null,
    string? SkippedVersion = null,
    CachedRelease? Latest = null,
    ReadyInstaller? Ready = null,
    PendingInstall? Pending = null,
    IReadOnlyDictionary<string, int>? FailedInstalls = null)
{
    /// <summary>How many installs of <paramref name="version"/> have failed.</summary>
    public int FailedCount(string version) => FailedInstalls is not null && FailedInstalls.TryGetValue(version, out var n) ? n : 0;
}

/// <summary>
/// <c>update.json</c>: the update check's state. Thread-safe and never throws. One lock covers <see cref="Load"/> and
/// <see cref="Change"/>; a change re-reads the file, applies the function and replaces the file through a temp file. The parse
/// is field by field: a bad field reads as its default and the rest is kept (the file can be hand-edited, and a hostile
/// <c>readyInstaller.file</c> must never leave the updates folder). An unparsable file reads as the defaults and a change
/// replaces it, but a file that can't be read (a sharing violation) is never overwritten, so a pending install is never wiped.
/// Reads allow other processes to replace the file under them.
/// </summary>
public sealed partial class UpdateStore(string path, Action<string>? log = null)
{
    [GeneratedRegex(@"^Marquee-[0-9]+\.[0-9]+\.[0-9]+-setup\.exe\z", RegexOptions.CultureInvariant)]
    private static partial Regex SetupFilePattern();

    [GeneratedRegex(@"^[0-9a-fA-F]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Pattern();

    private readonly object _gate = new();
    private bool _unreadableRefusalLogged; // under _gate

    /// <summary>Opens the file for reading; a seam for tests, which make it throw odd exception types.</summary>
    internal Func<string, Stream> OpenRead { get; init; } =
        p => new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>When a process started (UTC), or null when it is gone; a seam for tests (the stale-backup sweep's live-pid rule).</summary>
    internal Func<int, DateTime?> ProcessStart { get; init; } = HandoffFile.ProcessStartUtc;

    /// <summary>The file this store reads and writes.</summary>
    public string Path { get; } = path;

    /// <summary>The state; the defaults when the file is missing, unparsable or can't be read.</summary>
    public UpdateState Load()
    {
        lock (_gate) return TryRead(out var state) ? state : new UpdateState();
    }

    /// <summary>
    /// The state, and whether the file could be read: false only when it exists but can't be read (a sharing violation, a
    /// permission error), and <paramref name="state"/> is then the defaults. A missing or unparsable file reads as true, with the
    /// defaults. For a step that must not act on defaults standing in for a file it couldn't see (the startup sweep).
    /// </summary>
    public bool TryLoad(out UpdateState state)
    {
        lock (_gate) return TryRead(out state);
    }

    /// <summary>
    /// Applies <paramref name="change"/> to the current state and saves it. False, and logged, when the file can't be read
    /// (never overwritten; that refusal is logged once per store) or can't be written. Never throws.
    /// </summary>
    public bool Change(Func<UpdateState, UpdateState> change)
    {
        lock (_gate)
        {
            if (!TryRead(out var current))
            {
                // Once per store (one per process): a file held for a whole session would repeat it at every calm moment.
                if (!_unreadableRefusalLogged) log?.Invoke("update: state not saved (unreadable)");
                _unreadableRefusalLogged = true;
                return false;
            }
            // Per process, so two Marquee processes changing the file at once never share a temp file.
            var temp = $"{Path}.{Environment.ProcessId}.tmp";
            try
            {
                var next = change(current);
                var dir = System.IO.Path.GetDirectoryName(Path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(temp, Serialize(next).ToJsonString());
                AtomicFile.Replace(temp, Path);
                // A crash between a replace and its backup's delete leaves "<file>.<pid>.bak"; a dead process's goes now.
                AtomicFile.SweepBackups(Path, ProcessStart);
                return true;
            }
            catch (Exception ex)
            {
                log?.Invoke($"update: state not saved ({ex.GetType().Name})");
                try { File.Delete(temp); } catch (Exception) { }
                return false;
            }
        }
    }

    // Under the lock. False only when the file could not be read (any failure but not-found); an unparsable file reads as the defaults.
    private bool TryRead(out UpdateState state)
    {
        state = new UpdateState();
        string text;
        try
        {
            // Sharing that allows another process's replace (File.Move over the file needs delete access).
            using var stream = OpenRead(Path);
            using var reader = new StreamReader(stream);
            text = reader.ReadToEnd();
        }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception ex)
        {
            // A missing file is caught above. Any other failure (a permission error, or a bad path: ArgumentException,
            // NotSupportedException, PathTooLongException ...) is "could not read", never "missing": a change then refuses
            // instead of overwriting.
            log?.Invoke($"update: state unreadable ({ex.GetType().Name})");
            return false;
        }

        try
        {
            if (JsonNode.Parse(text) is JsonObject root)
            {
                _ = root.Count; // a duplicate key throws at the first look
                state = Parse(root);
                return true;
            }
            log?.Invoke("update: state is not an object, using defaults");
        }
        catch (Exception ex)
        {
            log?.Invoke($"update: state unparsable, using defaults ({ex.GetType().Name})");
        }
        state = new UpdateState();
        return true;
    }

    private static UpdateState Parse(JsonObject root) => new(
        NoticeShown: Get<bool>(root, "updateNoticeShown") ?? false,
        LastCheckUtc: ParseDate(Get(root, "lastCheckUtc")),
        SkippedVersion: Version(Get(root, "skippedVersion")),
        Latest: ParseLatest(root["latestRelease"] as JsonObject),
        Ready: ParseReady(root["readyInstaller"] as JsonObject),
        Pending: ParsePending(root["pendingInstall"] as JsonObject),
        FailedInstalls: ParseFailed(root["failedInstalls"] as JsonObject));

    private static T? Get<T>(JsonObject o, string key) where T : struct
        => o[key] is JsonValue v && v.TryGetValue<T>(out var t) ? t : null;

    private static string? Get(JsonObject o, string key)
        => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static DateTimeOffset? ParseDate(string? s)
        => s is not null && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : null;

    // Normalised through ReleaseVersion, so a hand-edited "v0.10.1" or "00.10.1" compares equal to "0.10.1" later.
    private static string? Version(string? s) => ReleaseVersion.TryParse(s, out var v) ? v.ToString() : null;

    private static string? Hex(string? s) => s is not null && Sha256Pattern().IsMatch(s) ? s.ToLowerInvariant() : null;

    private static ReleaseAsset? ParseAsset(JsonObject? o)
    {
        if (o is null) return null;
        var name = Get(o, "name");
        var url = Get(o, "url");
        var size = Get<long>(o, "size");
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(url) || size is not >= 0) return null;
        var digestText = Get(o, "sha256");
        var digest = Hex(digestText);
        return new ReleaseAsset(name, url, size.Value, digest);
    }

    // The URLs are checked again as the feed checks them: "What's new" and "Open the release page" launch htmlUrl, so a hand-edited
    // or corrupted file must not choose what opens. A URL that isn't this release's drops the whole cache (the next check fetches
    // it again); a malformed asset drops only itself.
    private static CachedRelease? ParseLatest(JsonObject? o)
    {
        if (o is null) return null;
        var version = Version(Get(o, "version"));
        var tag = Get(o, "tag");
        var html = Get(o, "htmlUrl");
        if (version is null || !ReleaseVersion.TryParseTag(tag, out _) || string.IsNullOrEmpty(html)) return null;
        if (!string.Equals(html, GitHubReleaseFeed.ReleasePageUrl(tag!), StringComparison.Ordinal)) return null;
        var setup = ParseAsset(o["setup"] as JsonObject);
        var sums = ParseAsset(o["sums"] as JsonObject);
        if (!FromThisRelease(setup, tag!) || !FromThisRelease(sums, tag!)) return null;
        return new CachedRelease(version, tag!, html, setup, sums);
    }

    private static bool FromThisRelease(ReleaseAsset? asset, string tag) =>
        asset is null || string.Equals(asset.Url, GitHubReleaseFeed.AssetUrl(tag, asset.Name), StringComparison.Ordinal);

    private static ReadyInstaller? ParseReady(JsonObject? o)
    {
        if (o is null) return null;
        var version = Version(Get(o, "version"));
        var file = Get(o, "file");
        var sha = Hex(Get(o, "sha256"));
        var size = Get<long>(o, "size");
        if (version is null || sha is null || size is not >= 0 || file is null) return null;
        if (file != System.IO.Path.GetFileName(file) || !SetupFilePattern().IsMatch(file)) return null;
        return new ReadyInstaller(version, file, sha, size.Value);
    }

    private static PendingInstall? ParsePending(JsonObject? o)
    {
        if (o is null) return null;
        var version = Version(Get(o, "version"));
        var from = Version(Get(o, "fromVersion"));
        var pid = Get<int>(o, "marqueePid");
        var start = Get<long>(o, "marqueeStart");
        if (version is null || from is null || pid is not > 0 || start is null) return null;
        var setupPid = Get<int>(o, "setupPid");
        var setupStart = Get<long>(o, "setupStart");
        if (setupPid is not > 0) { setupPid = null; setupStart = null; }
        return new PendingInstall(version, from, pid.Value, start.Value, setupPid, setupStart);
    }

    private static IReadOnlyDictionary<string, int>? ParseFailed(JsonObject? o)
    {
        if (o is null) return null;
        var map = new Dictionary<string, int>();
        foreach (var (key, node) in o)
            if (Version(key) is { } version && node is JsonValue v && v.TryGetValue<int>(out var n) && n > 0)
                map[version] = map.TryGetValue(version, out var seen) ? Math.Max(seen, n) : n;
        return map.Count == 0 ? null : map;
    }

    private static JsonObject Serialize(UpdateState s)
    {
        var o = new JsonObject { ["updateNoticeShown"] = s.NoticeShown };
        if (s.LastCheckUtc is { } t) o["lastCheckUtc"] = t.ToString("O", CultureInfo.InvariantCulture);
        if (s.SkippedVersion is not null) o["skippedVersion"] = s.SkippedVersion;
        if (s.Latest is { } l)
        {
            var r = new JsonObject { ["version"] = l.Version, ["tag"] = l.Tag, ["htmlUrl"] = l.HtmlUrl };
            if (l.Setup is not null) r["setup"] = SerializeAsset(l.Setup);
            if (l.Sums is not null) r["sums"] = SerializeAsset(l.Sums);
            o["latestRelease"] = r;
        }
        if (s.Ready is { } y)
            o["readyInstaller"] = new JsonObject { ["version"] = y.Version, ["file"] = y.File, ["sha256"] = y.Sha256, ["size"] = y.Size };
        if (s.Pending is { } p)
        {
            var n = new JsonObject
            {
                ["version"] = p.Version, ["fromVersion"] = p.FromVersion, ["marqueePid"] = p.MarqueePid, ["marqueeStart"] = p.MarqueeStart,
            };
            if (p.SetupPid is { } sp) n["setupPid"] = sp;
            if (p.SetupStart is { } ss) n["setupStart"] = ss;
            o["pendingInstall"] = n;
        }
        if (s.FailedInstalls is { Count: > 0 } f)
        {
            var d = new JsonObject();
            foreach (var (k, v) in f) d[k] = v;
            o["failedInstalls"] = d;
        }
        return o;
    }

    private static JsonObject SerializeAsset(ReleaseAsset a)
    {
        var o = new JsonObject { ["name"] = a.Name, ["url"] = a.Url, ["size"] = a.Size };
        if (a.Sha256Digest is not null) o["sha256"] = a.Sha256Digest;
        return o;
    }
}
