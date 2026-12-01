using Marquee.Core;
using Marquee.Core.Launch;
using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;

namespace Marquee.App;

/// <summary>
/// The running Marquee's side of single instance. A later launch's activation, redirected here, arrives on a background
/// thread; it is read into launch args (only the source counts: flags in a redirected launch are ignored) and handed to the
/// window on the UI thread. One that arrives before the window exists is kept and handed over by <see cref="Attach"/>.
/// Every hand-over is queued to the UI thread under <c>Gate</c> (queueing never blocks), so sources reach the window in the
/// order they were taken here: a kept one can never arrive after a newer one. Nothing here may throw: an exception on the
/// activation thread would take the running player down.
/// </summary>
static class SingleInstance
{
    static readonly object Gate = new();
    static DispatcherQueue? _ui;
    static Action<LaunchArgs?>? _receiver;
    static bool _hasPending;
    static LaunchArgs? _pending;
    static int _formatLogged;
    // Unpackaged (no package identity): a redirected Launch activation's arguments are the whole command line, exe first.
    static readonly bool Unpackaged = !PackageIdentity.HasIdentity();

    /// <summary>From Main, once this process owns the instance key.</summary>
    public static void Listen(AppInstance current) => current.Activated += OnActivated;

    /// <summary>
    /// From the UI thread once the window exists: later activations go to <paramref name="receiver"/> (on the UI thread,
    /// with null when the launch gave no source). One kept from before is handed over now.
    /// </summary>
    public static void Attach(DispatcherQueue ui, Action<LaunchArgs?> receiver)
    {
        lock (Gate)
        {
            _ui = ui;
            _receiver = receiver;
            // Under the lock: an activation taken right after this one is queued behind it, never ahead.
            if (_hasPending) Post(ui, receiver, _pending);
            _hasPending = false;
            _pending = null;
        }
    }

    static void OnActivated(object? sender, AppActivationArguments e)
    {
        try
        {
            LaunchArgs? args = null;
            try
            {
                args = Read(e);
            }
            catch (Exception ex)
            {
                // ActivationArgs.Split (Win32Exception) or LaunchArgs.Parse (a playlist that can't be read): the window
                // still comes to the front, with no source.
                AppLog.Error($"activation: the redirected arguments could not be read: {ex.GetType().Name}: {ex.Message}");
            }

            lock (Gate)
            {
                if (_ui is null || _receiver is null)
                {
                    // Before the window: keep the newest, but never let a launch without a source drop one with a source.
                    if (!_hasPending || args is not null) _pending = args;
                    _hasPending = true;
                    AppLog.Info("activation: redirected before the window exists, kept");
                    return;
                }
                // Under the lock, so the UI thread receives sources in the order they were taken here.
                Post(_ui, _receiver, args);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"activation: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>The source a redirected activation carries, or null when it has none.</summary>
    static LaunchArgs? Read(AppActivationArguments e)
    {
        string[] argv;
        switch (e.Kind)
        {
            case ExtendedActivationKind.Launch when e.Data is ILaunchActivatedEventArgs launch:
            {
                // An unpackaged launch's Arguments is the whole command line, the exe included. Never log the URL.
                var raw = launch.Arguments ?? "";
                // Once per process: what the redirected command line looks like (its length, and whether argv[0] ends in .exe;
                // unpackaged, argv[0] is the exe however it was typed, and is dropped either way).
                if (Interlocked.Exchange(ref _formatLogged, 1) == 0)
                {
                    var parts = ActivationArgs.Split(raw);
                    var exeFirst = parts.Length > 0 && parts[0].EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
                    AppLog.Info($"activation: launch arguments, {raw.Length} chars, argv[0] " +
                        $"{(exeFirst ? "ends in .exe" : "does not end in .exe")}{(Unpackaged ? " (unpackaged: dropped)" : "")}");
                }
                argv = ActivationArgs.FromLaunchArguments(raw, Unpackaged);
                break;
            }
            case ExtendedActivationKind.File when e.Data is IFileActivatedEventArgs file:
            {
                var path = file.Files.Count > 0 ? file.Files[0].Path : null;
                AppLog.Info($"activation: file, {file.Files.Count} item(s)");
                // After "--", so a path is never read as a flag.
                argv = string.IsNullOrEmpty(path) ? [] : ["--", path];
                break;
            }
            default:
                AppLog.Info($"activation: {e.Kind}, no source");
                return null;
        }
        var parsed = LaunchArgs.Parse(argv);
        return parsed.Source is null ? null : new LaunchArgs(parsed.Source, Log: false, OverlayCheck: false, FromPlaylist: parsed.FromPlaylist);
    }

    static void Post(DispatcherQueue ui, Action<LaunchArgs?> receiver, LaunchArgs? args)
    {
        var queued = ui.TryEnqueue(() =>
        {
            try { receiver(args); }
            catch (Exception ex) { AppLog.Error($"activation: handling a redirect failed: {ex}"); }
        });
        if (!queued) AppLog.Warn("activation: the window is gone, redirect dropped");
    }
}
