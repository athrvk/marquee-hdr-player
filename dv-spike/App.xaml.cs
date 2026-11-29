using Microsoft.UI.Xaml;

namespace DvSpike;

public partial class App : Application
{
    Window? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => Log.Error($"unhandled: {e.Exception}");
    }

    // Usage: DvSpike.exe <file path or http(s) url> [--fullscreen]
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Log.Init();
        var options = SpikeOptions.Parse(Environment.GetCommandLineArgs().Skip(1));
        Log.Info($"args: {string.Join(" ", Environment.GetCommandLineArgs().Skip(1))}");
        _window = new MainWindow(options);
        _window.Activate();
    }
}
