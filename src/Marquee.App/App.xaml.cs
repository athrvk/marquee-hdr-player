using Marquee.Core;
using Marquee.Core.Display;
using Microsoft.UI.Xaml;

namespace Marquee.App;

public partial class App : Application
{
    Window? _window;
    HdrSession? _hdr;

    /// <summary>Where Auto-HDR records a display it switched on, so a crashed run is undone at the next launch.</summary>
    static string HdrStateFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Marquee", "hdr-restore.json");

    public App()
    {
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

    // Usage: Marquee.exe <file | http(s) url | .m3u> [--log] [--overlay-check] [--seek-test] [--volume-check]
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var raw = Environment.GetCommandLineArgs().Skip(1).ToArray();
        AppLog.Init(enabled: raw.Contains("--log", StringComparer.OrdinalIgnoreCase));
        AppLog.Info($"args: {raw.Length} argument(s)");

        AppLog.Info($"hdr: struct sizes {WindowsHdrDisplay.StructSizes()}");
        var display = new WindowsHdrDisplay(AppLog.Info);
        HdrSession.RestorePending(display, HdrStateFile, AppLog.Info);
        _hdr = new HdrSession(display, HdrStateFile, AppLog.Info);

        LaunchArgs? launch = null;
        string? error = null;
        try
        {
            launch = LaunchArgs.Parse(raw);
            // The ready screen replaces this card later; until then a launch without a source is the old error.
            if (launch.Source is null)
            {
                launch = null;
                error = "No source given. Usage: Marquee.exe <file | http(s) url | .m3u> [--log] [--overlay-check] [--seek-test] [--volume-check]";
                AppLog.Error($"launch args: {error}");
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or IOException)
        {
            error = ex.Message;
            AppLog.Error($"launch args: {ex.Message}");
        }

        _window = new MainWindow(launch, error, display, _hdr);
        _window.Activate();
    }

    /// <summary>Best effort, from crash and exit handlers: put back any display Marquee switched to HDR.</summary>
    void RestoreHdr()
    {
        try { _hdr?.Restore(); }
        catch { /* never make a crash worse */ }
    }
}
