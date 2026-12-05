namespace Marquee.Core.Update;

/// <summary>
/// The startup work of a process that plays (design "Afterwards: the verdict", "A Stremio Play during an update"), run once on a
/// worker before any check: the reopened copy's hand-off reads, the verdict on the last install, the sweep of the updates folder,
/// and a launch's own reading of the hand-off file. Never throws, apart from <paramref name="play"/> and the log.
/// </summary>
public static class UpdateStartup
{
    /// <summary>
    /// <list type="number">
    /// <item><c>--after-update</c> (<paramref name="afterUpdate"/>): <see cref="UpdateHandoff.AfterUpdateAsync"/> plays the newest
    /// handed-off source, waits for Setup to exit and reads once more. A cancelled wait (the window closed) stops here: null.</item>
    /// <item><see cref="UpdateVerdict.Decide"/>. While the install still runs (<see cref="VerdictKind.InstallRunning"/>), the
    /// hand-off file and the updates folder belong to the install: nothing is taken, deleted or swept.</item>
    /// <item>The sweep, on the state read again after the verdict (so a failure just counted keeps its installer log). Skipped
    /// when the state can't be read: the defaults would delete a ready installer. A sweep that throws is logged.</item>
    /// <item>Any other launch: with no source of its own it plays the newest handed-off source (an update that never reopened
    /// Marquee, or one abandoned with the key held); with one, the file is deleted. Either way the file goes.</item>
    /// </list>
    /// Returns the verdict (null with none). <paramref name="delete"/> is a seam for tests (the sweep's file delete).
    /// </summary>
    public static async Task<VerdictResult?> RunAsync(
        UpdateStore store, IInstallProbe probe, HandoffFile handoff, ReleaseVersion running, string updatesDir, bool afterUpdate,
        bool hasSource, Action<string> play, Action<string>? log, CancellationToken ct, Action<string>? delete = null)
    {
        if (afterUpdate)
        {
            await UpdateHandoff.AfterUpdateAsync(store.Load().Pending, probe, handoff, play, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return null; // the window closed while Setup ran: the next launch decides
        }

        var verdict = UpdateVerdict.Decide(store, probe, running, log);
        if (verdict?.Kind == VerdictKind.InstallRunning) return verdict;

        if (!store.TryLoad(out var state))
        {
            log?.Invoke("update: sweep skipped (state unreadable)");
        }
        else
        {
            try
            {
                var (deleted, left) = UpdateVerdict.Sweep(updatesDir, state, running, delete ?? File.Delete);
                if (deleted > 0 || left > 0) log?.Invoke($"update: swept {deleted} file(s), {left} left in use");
            }
            catch (Exception ex)
            {
                log?.Invoke($"update: sweep failed ({ex.GetType().Name})");
            }
        }

        if (!afterUpdate)
        {
            if (hasSource) handoff.Delete();
            else if (handoff.Take() is { } source) play(source);
        }
        return verdict;
    }
}
