using Marquee.Core.AppData;
using Marquee.Core.Launch;
using Marquee.Core.Update;

namespace Marquee.App;

/// <summary>
/// The update check's pieces for this process (M10), built once by <c>Main</c> after the registration modes and only outside the
/// check modes. Null for a packaged build and for a Debug build without the dev feed: such a process reads and writes none of
/// M10's files. One <see cref="HttpClient"/> serves the feed and the downloader.
/// </summary>
sealed class UpdateServices
{
    UpdateServices(
        UpdateKind kind, ReleaseVersion current, bool devSeam, string updatesDir, UpdateStore store, HandoffFile handoff,
        IInstallProbe probe, UpdateChecker checker, UpdateDownloader downloader, bool disclosedAtStartup, UpdateSwitch updateSwitch)
    {
        Kind = kind;
        Current = current;
        DevSeam = devSeam;
        UpdatesDir = updatesDir;
        Store = store;
        Handoff = handoff;
        Probe = probe;
        Checker = checker;
        Downloader = downloader;
        DisclosedAtStartup = disclosedAtStartup;
        Switch = updateSwitch;
    }

    public UpdateKind Kind { get; }

    /// <summary>The running version (the dev seam's pretend version under the dev feed).</summary>
    public ReleaseVersion Current { get; }

    /// <summary>Whether the Debug-only dev feed is on (it skips the cadence and the disclosure gates).</summary>
    public bool DevSeam { get; }

    /// <summary>The <c>updates\</c> folder (<c>updates-dev\</c> for a Debug build).</summary>
    public string UpdatesDir { get; }

    public UpdateStore Store { get; }
    public HandoffFile Handoff { get; }
    public IInstallProbe Probe { get; }
    public UpdateChecker Checker { get; }
    public UpdateDownloader Downloader { get; }

    /// <summary>
    /// The first-run card's switch over the settings file. The checker reads its setting through it, so an "off" that could
    /// not be saved holds for the rest of the process.
    /// </summary>
    public UpdateSwitch Switch { get; }

    /// <summary>
    /// Whether the disclosure had been shown when this process started, read once and never again: the session that tells the
    /// user never checks. The settings switch is not cached here (the checker reads it through <see cref="Switch"/> at every check).
    /// </summary>
    public bool DisclosedAtStartup { get; }

    /// <summary>
    /// The in-process install flag: set by the window (UI thread) just before it closes for an update, read by <c>Main</c> once
    /// <c>Application.Start</c> has returned (the same thread). Only this flag ever starts an installer, never a record on disk.
    /// </summary>
    public ReadyInstaller? InstallRequested { get; set; }

    /// <summary>
    /// The services, or null (logged as <c>update: off (packaged)</c> or <c>update: off (debug build)</c>) when this build never
    /// checks. Otherwise logs <c>update: kind=…</c>. Nothing is read or created before that decision.
    /// </summary>
    /// <param name="packaged">Package identity, as <c>Main</c> read it once (M11).</param>
    public static UpdateServices? Create(
        AppPaths paths, bool packaged, bool debugBuild, string? exePath, Version assembly, SettingsStore settings)
    {
        // The dev feed exists only in a Debug build: a Release build never reads its variables or builds its handler.
        DevUpdateSeam? seam = null;
        HttpMessageHandler? devHandler = null;
#if DEBUG
        seam = DevUpdateSeam.FromEnvironment(debugBuild, Environment.GetEnvironmentVariable);
        if (seam is not null) devHandler = new FolderFeedHandler(seam.FeedFolder);
#endif
        // The packaged rule comes first, under the seam too (the seam never makes a packaged build check).
        var kind = !packaged && seam?.Kind is { } forced
            ? forced
            : BuildKind.Classify(packaged, debugBuild && seam is null, exePath, new CurrentUserRegistry());
        if (kind is UpdateKind.Packaged or UpdateKind.Debug)
        {
            AppLog.Info(kind == UpdateKind.Packaged ? "update: off (packaged)" : "update: off (debug build)");
            devHandler?.Dispose();
            return null;
        }
        AppLog.Info(seam is null
            ? $"update: kind={BuildKind.Describe(kind)}"
            : $"update: kind={(seam.Kind is null ? BuildKind.Describe(kind) : kind.ToString().ToLowerInvariant() + " (forced)")}, dev feed");

        var current = seam?.Current ?? ReleaseVersion.FromAssembly(assembly);
        var clock = TimeProvider.System;
        var http = UpdateHttp.CreateClient(devHandler ?? UpdateHttp.CreateHandler());
        var store = new UpdateStore(paths.UpdateState, AppLog.Info);
        var feed = new GitHubReleaseFeed(http, clock, AppLog.Info);
        var updateSwitch = new UpdateSwitch(settings.LoadUpdateCheck, settings.SaveUpdateCheck);
        var checker = new UpdateChecker(
            feed, store, updateSwitch.Read, clock, kind, current, devSeam: seam is not null, paths.Updates, AppLog.Info);
        return new UpdateServices(
            kind, current, seam is not null, paths.Updates, store,
            new HandoffFile(paths.UpdateHandoff, AppLog.Info),
            new WindowsInstallProbe(ignoreMutex: seam is not null),
            checker,
            new UpdateDownloader(http, clock, store, paths.Updates, AppLog.Info),
            store.Load().NoticeShown,
            updateSwitch);
    }
}
