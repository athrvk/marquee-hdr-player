using System.Diagnostics;
using Marquee.Core.Update;

namespace Marquee.App;

/// <summary>
/// <c>Main</c>'s last step when the window closed for an update (design "Launch, and why Marquee has exited first"): commit under
/// the single-instance lock, save the pending record, then start the installer and return, so this process exits. A Debug build
/// never starts anything: it only logs what it would start.
/// </summary>
static class UpdateLaunch
{
    /// <summary>
    /// Runs once, after <c>Application.Start</c> has returned, only when <see cref="UpdateServices.InstallRequested"/> is set.
    /// <paramref name="dev"/> is the build flavour (<c>Program</c>'s compile-time Debug flag), never a variable or the dev seam.
    /// Never throws.
    /// </summary>
    public static void AfterWindow(UpdateServices update, bool dev)
    {
        if (update.InstallRequested is not { } ready) return;

        var decision = SingleInstance.TryCommitUpdate(update.Handoff.Write);
        if (decision == CommitDecision.Cancelled)
        {
            AppLog.Info("update: cancelled, a launch arrived while closing (installer kept for later)");
            return;
        }
        if (decision != CommitDecision.Committed)
        {
            AppLog.Warn("update: not started, the update was not prepared (installer kept for later)");
            return;
        }

        // Committed: from here until a successful start, any failure abandons the update (the key is released and a handed-off
        // source relaunched); readyInstaller is never touched, so the installer stays offered.
        string installer;
        IReadOnlyList<string> args;
        try
        {
            if (!ReleaseVersion.TryParse(ready.Version, out var version))
                throw new InvalidDataException("the ready installer's version is unreadable");
            long start;
            using (var self = Process.GetCurrentProcess()) start = self.StartTime.ToFileTimeUtc();
            var pending = new PendingInstall(ready.Version, update.Current.ToString(), Environment.ProcessId, start);
            if (!update.Store.Change(s => s with { Pending = pending }))
            {
                // Without a record the next launch can't tell an install from a crash, so nothing starts (ruling R-H).
                SingleInstance.AbandonUpdate(forgetPending: null, update.Handoff.Take);
                AppLog.Warn("update: not started, the pending install could not be recorded (installer kept for later)");
                return;
            }
            installer = Path.Combine(update.UpdatesDir, ready.File);
            args = InstallerCommand.For(Path.Combine(update.UpdatesDir, InstallerCommand.LogFileName(version)), Environment.ProcessId);
        }
        catch (Exception ex)
        {
            Abandon(update, ex);
            return;
        }

        if (dev)
        {
            // The record stays without a setupPid: the next Debug launch's verdict reads it. Nothing is started, ever.
            AppLog.Info($"update: dev: would start {InstallerCommand.Describe(installer, args)}");
            return;
        }

        Process setup;
        try
        {
            var info = new ProcessStartInfo(installer) { UseShellExecute = false };
            foreach (var a in args) info.ArgumentList.Add(a);
            setup = Process.Start(info) ?? throw new InvalidOperationException("no process was started");
        }
        catch (Exception ex)
        {
            Abandon(update, ex);
            return;
        }

        // The installer runs: never abandon from here (that would release the key and relaunch mid-install). Its pid and start
        // time close the gap before Setup's mutex exists; without them the record's own pid and the mutex still route launches.
        using (setup)
        {
            try
            {
                var setupPid = setup.Id;
                var setupStart = setup.StartTime.ToFileTimeUtc();
                if (!update.Store.Change(s => s with { Pending = s.Pending is { } p ? p with { SetupPid = setupPid, SetupStart = setupStart } : null }))
                    AppLog.Warn("update: the installer's pid could not be recorded");
            }
            catch (Exception ex)
            {
                AppLog.Warn($"update: the installer's pid could not be recorded: {ex.GetType().Name}");
            }
        }
        AppLog.Info("update: starting the installer (update mode), Marquee exits");
    }

    static void Abandon(UpdateServices update, Exception ex)
    {
        // The record is cleared whether or not the key can be released; the hand-off file is taken only once it is.
        SingleInstance.AbandonUpdate(() => UpdateHandoff.ForgetPending(update.Store), update.Handoff.Take);
        AppLog.Error($"update: the installer could not be started: {ex.GetType().Name}: {ex.Message} (installer kept for later)");
    }
}
