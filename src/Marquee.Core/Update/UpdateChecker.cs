namespace Marquee.Core.Update;

/// <summary>
/// A release worth telling the user about. <see cref="PageOnly"/> is true for a portable build, and for an installed one after
/// <see cref="UpdateChecker.MaxFailedInstalls"/> failed installs of this version (then <see cref="FailedHere"/> is true too): the
/// offer is the release page, never a download.
/// </summary>
public sealed record UpdateOffer(
    ReleaseVersion Version,
    ReleaseVersion Current,
    UpdateKind Kind,
    string HtmlUrl,
    ReleaseAsset? Setup,
    ReleaseAsset? Sums,
    ReadyInstaller? Ready,
    bool PageOnly,
    bool FailedHere)
{
    /// <summary>The release tag, <c>v</c> plus the version (the Release workflow's rule).</summary>
    public string Tag => "v" + Version;
}

/// <summary>
/// The daily update check. One at a time; the gate and the settings switch are read on every check, and the attempt time is
/// saved before the request, so one install never sends more than one request a day. A check that returns nothing never clears an
/// existing offer.
/// </summary>
public sealed class UpdateChecker(
    GitHubReleaseFeed feed, UpdateStore store, Func<bool?> updateCheckSetting, TimeProvider clock, UpdateKind kind,
    ReleaseVersion current, bool devSeam, string updatesDir, Action<string>? log = null)
{
    public const int MaxFailedInstalls = 2;

    private int _running;

    // Repeated reasons (the gate, not due, up to date, skipped) are logged once, or again when their text changes (U15).
    // Touched only inside the single flight.
    private readonly Dictionary<string, string> _logged = [];

    /// <summary>
    /// Runs one check, or answers from the cached release when the next one isn't due. Null when there is nothing to offer, when
    /// the gate says no, and when another check is already running. Never throws.
    /// </summary>
    public async Task<UpdateOffer?> CheckAsync(bool disclosedAtStartup, CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return null;
        try
        {
            return await RunAsync(disclosedAtStartup, ct).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    private async Task<UpdateOffer?> RunAsync(bool disclosedAtStartup, CancellationToken ct)
    {
        bool? setting;
        try { setting = updateCheckSetting(); }
        catch (Exception) { setting = null; } // privacy fails closed
        if (UpdateGate.WhyNot(kind, setting, disclosedAtStartup, devSeam) is { } reason)
        {
            LogOnce("gate", $"update: {reason}");
            return null;
        }

        var now = clock.GetUtcNow();
        var state = store.Load();
        if (!devSeam && !UpdateSchedule.IsDue(state.LastCheckUtc, now))
        {
            var hours = state.LastCheckUtc is { } last && now >= last ? (int)(now - last).TotalHours : 0;
            LogOnce("due", $"update: not due, last check {hours} h ago");
            return Offer(state.Latest, state);
        }

        // An attempt counts, and a cadence that can't be recorded fails closed: no request (U1).
        if (!store.Change(s => s with { LastCheckUtc = now }))
        {
            LogOnce("due", "update: state not saved, no check");
            state = store.Load();
            return Offer(state.Latest, state);
        }

        var result = await feed.GetLatestAsync(ct).ConfigureAwait(false);
        switch (result.Outcome)
        {
            case FeedOutcome.Release when result.Release is { } r:
                var cached = new CachedRelease(r.Version.ToString(), r.Tag, r.HtmlUrl, r.Setup, r.Sums);
                // An installer waiting for another version than the latest is stale; the sweep removes its file.
                store.Change(s => s with
                {
                    Latest = cached,
                    Ready = s.Ready is { } y && y.Version != cached.Version ? null : s.Ready,
                });
                break;
            case FeedOutcome.NoRelease:
                store.Change(s => s with { Latest = null });
                break;
            // Failed: the cache stays, and so does any offer made from it.
        }

        state = store.Load();
        return Offer(state.Latest, state, always: true);
    }

    // Decide, and say what came of it (once per distinct line, unless this follows a real request).
    private UpdateOffer? Offer(CachedRelease? latest, UpdateState state, bool always = false)
    {
        var offer = Decide(latest, kind, current, state, file => File.Exists(Path.Combine(updatesDir, file)));
        if (latest is null) return null;
        if (ReleaseVersion.TryParse(latest.Version, out var v))
        {
            if (state.SkippedVersion is { } skipped && ReleaseVersion.TryParse(skipped, out var s) && v == s && v > current)
                Say("result", $"update: latest v{v} skipped by the user", always);
            else
            {
                var outcome = offer is not null ? "offered" : v <= current ? "up to date" : "nothing installable";
                Say("result", $"update: latest v{v}, running {current} → {outcome}", always);
            }
        }
        return offer;
    }

    /// <summary>
    /// The decision table. Null when there is nothing to offer: no release, not newer than this build, skipped, or (for an
    /// installed build) no usable setup and sums asset. A portable build, and an installed one after two failed installs, get a
    /// release-page-only offer. A ready installer counts only for this version and only while its file is still there.
    /// </summary>
    public static UpdateOffer? Decide(
        CachedRelease? latest, UpdateKind kind, ReleaseVersion current, UpdateState state, Func<string, bool> readyFileExists)
    {
        if (latest is null || kind == UpdateKind.Packaged) return null;
        if (!ReleaseVersion.TryParse(latest.Version, out var version)) return null;
        if (version <= current) return null;
        if (state.SkippedVersion is { } skipped && ReleaseVersion.TryParse(skipped, out var s) && version == s) return null;

        if (kind == UpdateKind.Portable)
            return new UpdateOffer(version, current, kind, latest.HtmlUrl, null, null, null, PageOnly: true, FailedHere: false);

        if (latest.Setup is null || latest.Sums is null) return null;
        if (state.FailedCount(version.ToString()) >= MaxFailedInstalls)
            return new UpdateOffer(version, current, kind, latest.HtmlUrl, null, null, null, PageOnly: true, FailedHere: true);

        var ready = state.Ready is { } y && y.Version == version.ToString() && readyFileExists(y.File) ? y : null;
        return new UpdateOffer(version, current, kind, latest.HtmlUrl, latest.Setup, latest.Sums, ready, PageOnly: false, FailedHere: false);
    }

    // A real request's result is always written; it is still recorded, so later not-due calls deduplicate against it.
    private void Say(string category, string line, bool always)
    {
        if (!always) { LogOnce(category, line); return; }
        _logged[category] = line;
        log?.Invoke(line);
    }

    private void LogOnce(string category, string line)
    {
        if (_logged.TryGetValue(category, out var last) && last == line) return;
        _logged[category] = line;
        log?.Invoke(line);
    }
}
