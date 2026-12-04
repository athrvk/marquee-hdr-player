namespace Marquee.Core.Update;

/// <summary>What became of the last install.</summary>
public enum VerdictKind { InstallRunning, Installed, Failed, Superseded }

/// <summary>A verdict. <see cref="Attempt"/> is the failure count for <see cref="Version"/> after a <see cref="VerdictKind.Failed"/>, else 0.</summary>
public sealed record VerdictResult(VerdictKind Kind, string Version, string FromVersion, int Attempt);

/// <summary>
/// The verdict on the last install, decided at startup from the pending record, and the sweep of the <c>updates\</c> folder.
/// Marquee can't see the installer's exit code, so the running version tells the story. Log lines show versions only, never paths.
/// </summary>
public static class UpdateVerdict
{
    /// <summary>
    /// Null with no pending record, or when the record can't be read. <see cref="VerdictKind.InstallRunning"/> (the record kept,
    /// nothing counted) while the install runs, and also when the outcome could not be saved. Otherwise the outcome is applied:
    /// the record and the ready installer are cleared, and a failure counts.
    /// </summary>
    public static VerdictResult? Decide(UpdateStore store, IInstallProbe probe, ReleaseVersion running, Action<string>? log = null)
    {
        if (store.Load().Pending is not { } pending) return null;

        if (UpdateHandoff.InstallInProgress(pending, probe))
        {
            log?.Invoke("update: install in progress, no verdict yet");
            return new VerdictResult(VerdictKind.InstallRunning, pending.Version, pending.FromVersion, 0);
        }

        var runningText = running.ToString();
        var kind = runningText == pending.Version ? VerdictKind.Installed
            : runningText == pending.FromVersion ? VerdictKind.Failed
            : VerdictKind.Superseded;

        // Decided on the state the change hands us: another decide (the reopened copy's, or the startup one) may have applied
        // this outcome since the look above, and applying it twice would count one failed install twice.
        var attempt = 0;
        var applied = false;
        var saved = store.Change(s =>
        {
            if (s.Pending != pending) return s;
            applied = true;
            var next = s with { Pending = null, Ready = null };
            if (kind != VerdictKind.Failed) return next;
            attempt = s.FailedCount(pending.Version) + 1;
            var failed = new Dictionary<string, int>(s.FailedInstalls ?? new Dictionary<string, int>()) { [pending.Version] = attempt };
            return next with { FailedInstalls = failed };
        });
        if (!saved)
        {
            log?.Invoke("update: verdict not applied (state unreadable), the record is kept");
            return new VerdictResult(VerdictKind.InstallRunning, pending.Version, pending.FromVersion, 0);
        }

        if (!applied) return null;

        switch (kind)
        {
            case VerdictKind.Installed:
                log?.Invoke($"update: installed {pending.Version} (was {pending.FromVersion})");
                break;
            case VerdictKind.Failed:
                log?.Invoke($"update: {pending.Version} did not install, still {runningText} (attempt {attempt}, installer log kept)");
                break;
        }
        return new VerdictResult(kind, pending.Version, pending.FromVersion, attempt);
    }

    /// <summary>
    /// Deletes everything in <paramref name="updatesDir"/> (stray <c>.part</c> and <c>.tmp</c> files too) except the ready
    /// installer while it is newer than <paramref name="running"/> and not skipped, and the newest failed install's log. A delete
    /// that throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> counts as left. Called only at startup,
    /// while no install runs.
    /// </summary>
    public static (int Deleted, int Left) Sweep(string updatesDir, UpdateState state, ReleaseVersion running, Action<string> delete)
    {
        string[] files;
        try { files = Directory.GetFiles(updatesDir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (0, 0); }

        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (state.Ready is { } ready
            && ReleaseVersion.TryParse(ready.Version, out var readyVersion) && readyVersion > running
            && ready.Version != state.SkippedVersion)
            keep.Add(ready.File);
        if (NewestFailed(state) is { } newest) keep.Add(InstallerCommand.LogFileName(newest));

        int deleted = 0, left = 0;
        foreach (var file in files)
        {
            if (keep.Contains(Path.GetFileName(file))) continue;
            try { delete(file); deleted++; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { left++; }
        }
        return (deleted, left);
    }

    private static ReleaseVersion? NewestFailed(UpdateState state)
    {
        ReleaseVersion? best = null;
        if (state.FailedInstalls is null) return null;
        foreach (var key in state.FailedInstalls.Keys)
            if (ReleaseVersion.TryParse(key, out var v) && (best is null || v > best.Value)) best = v;
        return best;
    }
}
