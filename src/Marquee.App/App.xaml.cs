using Marquee.Core;
using Marquee.Core.Display;
using Microsoft.UI.Xaml;

namespace Marquee.App;

public partial class App : Application
{
    readonly LaunchArgs? _launch;
    readonly string? _launchError;
    readonly AppServices _services;
    MainWindow? _window;
    HdrSession? _hdr;

    /// <summary>From <see cref="Program"/>: the parsed command line (or why it failed) and the app-wide services.</summary>
    internal App(LaunchArgs? launch, string? launchError, AppServices services)
    {
        _launch = launch;
        _launchError = launchError;
        _services = services;
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            AppLog.Error($"unhandled: {e.Exception}");
            RestoreHdr(); // a WinUI exception may never reach AppDomain.UnhandledException
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            AppLog.Error($"unhandled (domain): {e.ExceptionObject}");
            RestoreHdr();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => RestoreHdr();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        AppLog.Info($"hdr: struct sizes {WindowsHdrDisplay.StructSizes()}");
        var display = new WindowsHdrDisplay(AppLog.Info);
        // Before anything reads the auto-HDR consent: a crashed run's display is put back whatever the consent says.
        HdrSession.RestorePending(display, _services.Paths.HdrRestoreRecord, AppLog.Info);
        _hdr = new HdrSession(display, _services.Paths.HdrRestoreRecord, AppLog.Info);

        var launch = _launch;
        var error = _launchError;
        // The ready screen replaces this card later; until then a launch without a source is the old error.
        if (error is null && launch?.Source is null)
        {
            launch = null;
            error = "No source given. Usage: Marquee.exe <file | http(s) url | .m3u> [--log] [--overlay-check] [--seek-test] [--volume-check]";
            AppLog.Error($"launch args: {error}");
        }

        _window = new MainWindow(launch, error, display, _hdr, _services);
        // Redirected launches reach the window from here on (only when this process owns the instance key).
        SingleInstance.Attach(_window.DispatcherQueue, _window.OnRedirected);
        _window.Activate();
    }

    /// <summary>Best effort, from crash and exit handlers: put back any display Marquee switched to HDR.</summary>
    void RestoreHdr()
    {
        try { _hdr?.Restore(); }
        catch { /* never make a crash worse */ }
    }
}
