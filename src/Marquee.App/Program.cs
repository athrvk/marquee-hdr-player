using System.Runtime.InteropServices;
using Marquee.Core;
using Marquee.Core.AppData;
using Marquee.Core.Display;
using Marquee.Core.Identity;
using Marquee.Core.Launch;
using Marquee.Core.Logging;
using Marquee.Core.Resume;
using Marquee.Core.Update;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;

namespace Marquee.App;

/// <summary>
/// Marquee's own Main (the XAML-generated one is disabled): parse the command line and start the log; run
/// <c>--register</c> / <c>--unregister</c> and exit; otherwise (not in a check mode) hand the launch's source to the reopened
/// Marquee when an update is installing, make sure the per-user registration exists (Release builds) and hand the launch to an
/// already running Marquee, else start the app. After the window, an update the user asked for is committed and its installer
/// started (<see cref="UpdateLaunch"/>).
/// </summary>
static class Program
{
    // Only these differ between Debug and Release; the code that reads them is compiled (and type-checked) in both. The
    // instance key comes from InstanceKeys.For(Dev, packaged): a dev build never swallows the installed player's launches, and a
    // Store copy and a GitHub copy never redirect into each other.
#if DEBUG
    /// <summary>Debug builds never write the per-user registration on launch.</summary>
    static readonly bool AutoRegister = false;
    /// <summary>Session logs are <c>marquee-dev_…</c>, rotated apart from the installed player's.</summary>
    static readonly bool Dev = true;
#else
    static readonly bool AutoRegister = true;
    static readonly bool Dev = false;
#endif

    /// <summary>How long a later launch waits for the running Marquee to take its activation before giving up.</summary>
    const uint RedirectWaitMs = 30_000;

    // Usage: Marquee.exe [<file | http(s) url | .m3u>] [--log] [--overlay-check] [--seek-test] [--volume-check]
    //        [--register] [--unregister], or Marquee.exe -- <url>
    [STAThread]
    static int Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();

        // M11: package identity, read once (after the COM wrappers: the package folder and the activation below call WinRT) and
        // passed down. Every difference between a Store copy and a GitHub copy follows from this flag.
        var packaged = PackageIdentity.HasIdentity();

        // Kept in memory until this process knows it plays (then written first), or dropped (see AppLog). The start line comes
        // first, so a Store copy's "(store)" leads the session's lines.
        var version = AssemblyVersion();
        AppLog.Info(BuildLabel.StartLine(version, packaged, args.Length));

        string? aumid = null;
        string? packageFolder = null;
        if (packaged)
        {
            var family = PackageIdentity.FamilyName();
            aumid = family is null ? null : PackageIdentity.Aumid(family);
            var folder = AppPaths.ResolvePackageFolder(
                () => Windows.Storage.ApplicationData.Current.LocalFolder.Path,
                () => family,
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Path.GetTempPath());
            packageFolder = folder.Path;
            LogPackageFolder(folder);
        }
        // Nothing touches a path before this: a packaged build never reads or writes %LOCALAPPDATA%\Marquee.
        var paths = AppPaths.ForCurrentUser(Dev, packageFolder);

        var argv = packaged ? FirstSource(args) : args;
        LaunchArgs? launch = null;
        string? error = null;
        try
        {
            launch = LaunchArgs.Parse(argv);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or IOException
                                       or UnauthorizedAccessException or NotSupportedException)
        {
            error = ex.Message; // shown on the error card
        }
        var flags = launch is not null ? Flags.From(launch) : Flags.Scan(argv);
        if (error is not null) AppLog.Error($"launch args: {error}");

        var exePath = Environment.ProcessPath;
        var services = new AppServices(
            paths,
            new FirstRunStore(paths.FirstRunState, AppLog.Info),
            new Registration(new CurrentUserRegistry(), exePath ?? "", File.Exists, packaged,
                ShellNotify.AssociationsChanged, AppLog.Info),
            version,
            // One of each per process: each owns an HttpClient. Their log lines come from worker threads (AppLog is locked).
            new TitleChain(TimeProvider.System, log: AppLog.Info),
            new CinemetaClient(new CinemetaCache(paths.CinemetaCache, TimeProvider.System, AppLog.Info), TimeProvider.System,
                log: AppLog.Info),
            // Read on first use (on a worker, when an item opens), never at startup.
            new ResumeStore(paths.ResumeStore, TimeProvider.System, AppLog.Info),
            // The audio offset: read at the first open of the launch (on a worker), written when a change settles. OLED care: read
            // at launch (on a worker), written on a toggle.
            new SettingsStore(paths.Settings, AppLog.Info),
            packaged,
            aumid);

        // Run and exit: no XAML, no window, never redirected. No log file unless --log.
        if (flags.Register || flags.Unregister)
        {
            if (flags.Log) AppLog.Init(paths.Logs, detailed: true, Dev);
            else AppLog.Discard();
            try { return RunRegistrationMode(flags, services, exePath); }
            finally { AppLog.Close(); }
        }

        // Only where it acts (ruling U16): never in a registration mode (above) or a check mode.
        var update = flags.CheckMode ? null : UpdateServices.Create(paths, packaged, Dev, exePath, AssemblyVersionValue(), services.Settings);
        services = services with { Update = update };

        if (flags.CheckMode)
        {
            AppLog.Info("check mode: no registration, no single instance");
        }
        else
        {
            // An install is running (this isn't the copy it reopens): the source goes to the reopened Marquee, before the key is
            // taken and before the registration is checked (ruling R-E: never a registry write from a half-copied install).
            var installing = update is not null
                && UpdateHandoff.AtLaunch(update.Store.Load().Pending, flags.AfterUpdate, update.Probe) == LaunchRoute.HandOffAndExit;
            if (installing && HandOffDuringInstall(update!, launch, paths, flags) is { } handedOff) return handedOff;
            // A failed hand-off write carries on as no install in progress (the design's failure row), but never writes the
            // registration while an install may be copying files (R-E).
            if (AutoRegister && !installing) EnsureRegistered(services.Registration, exePath);
            if (TryRedirect(paths, flags, InstanceKeys.For(Dev, packaged), packaged) is { } exitCode)
            {
                if (exitCode != 0 && update is not null && HandOffAfterFailedRedirect(update, launch, flags)) exitCode = 0;
                AppLog.Close();
                return exitCode;
            }
        }

        // This process plays: it keeps the newest session files and writes its own (detailed with --log).
        // Logging never takes the player down: a failed prune is noted once the session log is open.
        string? pruneFailed = null;
        try { LogRotation.Prune(paths.Logs, Dev, log: AppLog.Warn); }
        catch (Exception ex) { pruneFailed = ex.GetType().Name; }
        AppLog.Init(paths.Logs, detailed: flags.Log, Dev);
        if (pruneFailed is not null) AppLog.Warn($"logs: old session files not pruned: {pruneFailed}");
        try
        {
            Application.Start(p =>
            {
                // Every await in the window resumes on the UI thread.
                var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                _ = new App(launch, error, services);
            });
            // Only the in-process flag the window set starts an installer, never a record on disk. Before the log closes.
            if (update?.InstallRequested is not null)
            {
                UpdateLaunch.AfterWindow(update, Dev);
                // A hand-off write on an activation thread (under the single-instance lock) finishes before the process exits.
                SingleInstance.FinishUpdate();
            }
        }
        finally
        {
            AppLog.Close(); // after the window's teardown lines
        }
        return 0;
    }

    /// <summary>
    /// Which answer gave a packaged build its data folder. The failure text is an exception type name or a short reason, never a
    /// path, and the line goes through the session log's masking like every other.
    /// </summary>
    static void LogPackageFolder(PackageFolder folder)
    {
        switch (folder.Source)
        {
            case PackageFolderSource.ApplicationData:
                AppLog.Info("paths: packaged, LocalState");
                break;
            case PackageFolderSource.FamilyName:
                AppLog.Warn($"paths: packaged, LocalState from the family name (ApplicationData failed: {folder.Failure})");
                break;
            default:
                AppLog.Warn($"paths: packaged, no package folder ({folder.Failure}), using the temp folder");
                break;
        }
    }

    /// <summary>
    /// A packaged cold launch (spec S4): <paramref name="args"/> when they carry a source; otherwise a File activation's first path
    /// (the user opened a file with Marquee, or Stremio's playlist came through the manifest's association), after the flags
    /// given. A launch with no source and no file (the Start menu) keeps <paramref name="args"/> and opens the ready screen. A
    /// failure to read the activation is logged and keeps <paramref name="args"/>.
    /// </summary>
    static string[] FirstSource(string[] args)
    {
        if (FirstLaunch.HasSource(args)) return args;
        try
        {
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            var kind = activation.Kind switch
            {
                ExtendedActivationKind.Launch => LaunchKind.Launch,
                ExtendedActivationKind.File => LaunchKind.File,
                _ => LaunchKind.Other,
            };
            IReadOnlyList<string?> files = [];
            if (kind == LaunchKind.File && activation.Data is IFileActivatedEventArgs file)
            {
                files = SingleInstance.FilePaths(file);
                AppLog.Info($"activation: file, {files.Count} item(s) (first launch)");
            }
            return FirstLaunch.Argv(args, kind, files);
        }
        catch (Exception ex)
        {
            AppLog.Error($"activation: the first launch's activation could not be read: {ex.GetType().Name}: {ex.Message}");
            return args;
        }
    }

    /// <summary><c>--register</c> / <c>--unregister</c>: 0 when done, non-zero when it failed (the installer reads it).</summary>
    static int RunRegistrationMode(Flags flags, AppServices services, string? exePath)
    {
        var mode = flags.Register ? "--register" : "--unregister";
        if (flags.Register && flags.Unregister)
        {
            AppLog.Error("registration: --register and --unregister together, nothing done");
            return 2;
        }
        if (string.IsNullOrEmpty(exePath))
        {
            AppLog.Error($"registration: {mode}: the exe path is unknown, nothing done");
            return 1;
        }
        try
        {
            if (flags.Register)
            {
                services.Registration.Register();
            }
            else
            {
                services.Registration.Unregister(() => HdrSession.RestorePending(
                    new WindowsHdrDisplay(AppLog.Info), services.Paths.HdrRestoreRecord, AppLog.Info));
            }
            return 0;
        }
        catch (Exception ex)
        {
            // Registry access can fail in many ways (access, security, I/O); a failed mode reports it and exits non-zero.
            AppLog.Error($"registration: {mode} failed: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    /// <summary>
    /// A launch during an install: its source (if any) is written for the reopened Marquee, and this process exits (0) without a
    /// window and without the instance key, logged as a redirect is (a file only with <c>--log</c>). Null when the write failed:
    /// the launch then carries on as if no install were in progress (it redirects, or opens), and its log is decided as usual.
    /// </summary>
    static int? HandOffDuringInstall(UpdateServices update, LaunchArgs? launch, AppPaths paths, Flags flags)
    {
        var source = launch?.Source;
        if (!UpdateHandoff.HandOffAtLaunch(source, update.Handoff))
        {
            // HandoffFile has logged why; the line stays in memory until this process knows whether it plays.
            AppLog.Warn("update: a launch arrived during the install, the hand-off failed, carrying on without the registration check");
            return null;
        }
        if (flags.Log) AppLog.Init(paths.Logs, detailed: true, Dev);
        else AppLog.Discard();
        AppLog.Info(source is null
            ? "update: a launch arrived during the install, no source to hand off"
            : "update: a launch arrived during the install, handed to the reopened Marquee");
        AppLog.Close();
        return 0;
    }

    /// <summary>
    /// The redirect failed (its log is already decided): the Marquee it found may have been one that just committed an update and
    /// exited, after this launch read <c>update.json</c> before the pending record was written. The same gate runs again; if an
    /// install is now in progress, the source is written for the reopened Marquee and the launch exits 0. False when no install
    /// runs or the write failed: the redirect's failure stands.
    /// </summary>
    static bool HandOffAfterFailedRedirect(UpdateServices update, LaunchArgs? launch, Flags flags)
    {
        if (UpdateHandoff.AtLaunch(update.Store.Load().Pending, flags.AfterUpdate, update.Probe) != LaunchRoute.HandOffAndExit) return false;
        var source = launch?.Source;
        if (!UpdateHandoff.HandOffAtLaunch(source, update.Handoff))
        {
            AppLog.Warn("update: the redirect failed during an install, and the hand-off failed too");
            return false;
        }
        AppLog.Info(source is null
            ? "update: the redirect failed during an install, no source to hand off"
            : "update: the redirect failed during an install, handed to the reopened Marquee");
        return true;
    }

    /// <summary>Release builds, every normal launch: registers only when missing or dead. Never stops the launch.</summary>
    static void EnsureRegistered(Registration registration, string? exePath)
    {
        if (string.IsNullOrEmpty(exePath))
        {
            AppLog.Warn("registration: the exe path is unknown, not checked");
            return;
        }
        try
        {
            registration.EnsureOnLaunch();
        }
        catch (Exception ex)
        {
            AppLog.Error($"registration: the check on launch failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Single instance: null when this process owns the key (it runs the app); otherwise the exit code after handing
    /// this launch's activation to the running Marquee. A failure to take the key runs this launch on its own. A launch
    /// that redirects writes no log (the running Marquee logs the activation) unless <c>--log</c>, which gives it its own file.
    /// </summary>
    static int? TryRedirect(AppPaths paths, Flags flags, string key, bool packaged)
    {
        AppInstance owner;
        try
        {
            owner = AppInstance.FindOrRegisterForKey(key);
            if (owner.IsCurrent)
            {
                AppLog.Info($"single instance: this process owns \"{key}\"");
                SingleInstance.Listen(AppInstance.GetCurrent(), packaged);
                return null;
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"single instance: the key could not be taken, running on its own: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
        if (flags.Log) AppLog.Init(paths.Logs, detailed: true, Dev);
        else AppLog.Discard();
        return Redirect(owner, key);
    }

    /// <summary>
    /// Hands this launch to <paramref name="owner"/> and waits, as the Windows App SDK single-instance sample does: the
    /// async redirect runs on a worker while the STA thread waits in <c>CoWaitForMultipleObjects</c> (which keeps COM
    /// calls flowing), never blocking on the operation itself.
    /// </summary>
    static int Redirect(AppInstance owner, string key)
    {
        AppLog.Info($"activation: another Marquee (pid {owner.ProcessId}) owns \"{key}\", redirecting");
        try
        {
            // This launch may set the foreground (the user just started it); let the running Marquee take it.
            if (!AllowSetForegroundWindow(owner.ProcessId))
                AppLog.Warn($"activation: AllowSetForegroundWindow failed ({Marshal.GetLastPInvokeError()})");

            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            // Not disposed: after a timeout the worker may still set it, and the process is about to exit anyway.
            var done = new ManualResetEvent(false);
            Exception? failure = null;
            _ = Task.Run(() =>
            {
                try { owner.RedirectActivationToAsync(activation).AsTask().Wait(); }
                catch (Exception ex) { failure = ex; }
                finally { done.Set(); }
            });

            var hr = CoWaitForMultipleObjects(CWMO_DEFAULT, RedirectWaitMs, 1, [done.SafeWaitHandle.DangerousGetHandle()], out _);
            if (hr != 0)
            {
                AppLog.Error($"activation: the redirect did not finish (0x{hr:X8}), exiting");
                return 1;
            }
            if (failure is not null)
            {
                AppLog.Error($"activation: the redirect failed: {failure.GetBaseException().GetType().Name}: {failure.GetBaseException().Message}");
                return 1;
            }
            AppLog.Info("activation: redirected, exiting");
            return 0;
        }
        catch (Exception ex)
        {
            AppLog.Error($"activation: the redirect failed: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    static string AssemblyVersion()
    {
        var v = AssemblyVersionValue();
        return $"{v.Major}.{v.Minor}.{v.Build}";
    }

    static Version AssemblyVersionValue() => typeof(Program).Assembly.GetName().Version ?? new Version(0, 0, 0);

    /// <summary>The flags Main acts on before the window exists.</summary>
    readonly record struct Flags(bool Log, bool Register, bool Unregister, bool CheckMode, bool AfterUpdate)
    {
        public static Flags From(LaunchArgs launch) =>
            new(launch.Log, launch.Register, launch.Unregister, launch.IsCheckMode, launch.AfterUpdate);

        /// <summary>
        /// When <see cref="LaunchArgs.Parse"/> threw (the error card shows why): the same flags, read the same way, so
        /// nothing after <c>--</c> is a flag (<c>Marquee.exe -- --log</c> never logs) and a check mode without a source is
        /// still a check mode (it never redirects).
        /// </summary>
        public static Flags Scan(string[] args)
        {
            bool log = false, register = false, unregister = false, checkMode = false, afterUpdate = false;
            foreach (var arg in args)
            {
                if (arg == "--") break;
                if (Is(arg, "--log")) log = true;
                else if (Is(arg, "--register")) register = true;
                else if (Is(arg, "--unregister")) unregister = true;
                else if (Is(arg, "--overlay-check") || Is(arg, "--seek-test") || Is(arg, "--volume-check")) checkMode = true;
                else if (Is(arg, "--after-update")) afterUpdate = true;
            }
            return new(log, register, unregister, checkMode, afterUpdate);
        }

        static bool Is(string arg, string flag) => arg.Equals(flag, StringComparison.OrdinalIgnoreCase);
    }

    const uint CWMO_DEFAULT = 0;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool AllowSetForegroundWindow(uint dwProcessId);

    [DllImport("ole32.dll")]
    static extern int CoWaitForMultipleObjects(uint dwFlags, uint dwTimeout, uint cHandles, IntPtr[] pHandles, out uint lpdwindex);
}
