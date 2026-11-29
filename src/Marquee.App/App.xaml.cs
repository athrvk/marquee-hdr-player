using Marquee.Core;
using Microsoft.UI.Xaml;

namespace Marquee.App;

public partial class App : Application
{
    Window? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => AppLog.Error($"unhandled: {e.Exception}");
    }

    // Usage: Marquee.exe <file | http(s) url | .m3u> [--log] [--overlay-check]
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var raw = Environment.GetCommandLineArgs().Skip(1).ToArray();
        AppLog.Init(enabled: raw.Contains("--log", StringComparer.OrdinalIgnoreCase));
        AppLog.Info($"args: {raw.Length} argument(s)");

        LaunchArgs? launch = null;
        string? error = null;
        try { launch = LaunchArgs.Parse(raw); }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or IOException)
        {
            error = ex.Message;
            AppLog.Error($"launch args: {ex.Message}");
        }

        _window = new MainWindow(launch, error);
        _window.Activate();
    }
}
