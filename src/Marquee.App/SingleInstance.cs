using System.Diagnostics;
using Marquee.Core;
using Marquee.Core.Launch;
using Marquee.Core.Update;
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
/// <para>
/// Closing (design M6 "Hardening"): from <see cref="BeginClosing"/> on, a redirected source is not posted to the window (its
/// teardown runs on the UI thread, so a post would only land after it) but kept here, the newest winning.
/// <see cref="FinishClosing"/>, once the teardown is done, releases the instance key and starts a new Marquee with the kept
/// source. A source that still arrives after that (a launch that found this process just before the key went) starts one at
/// once. Never in a check mode: such a process never listens.
/// </para>
/// <para>
/// Update mode (M10, design "Launch, and why Marquee has exited first"; ruling U16): from <see cref="PrepareUpdate"/> until
/// <see cref="TryCommitUpdate"/> decides, <see cref="FinishClosing"/> neither releases the key nor marks the close done, so a
/// source that arrives at any point before the decision is kept (the newest wins) and cancels the update. Once committed, every
/// source goes to the hand-off route (<c>update-handoff.json</c>) before any drop branch, until the process exits or
/// <see cref="AbandonUpdate"/> releases the key.
/// </para>
/// </summary>
static class SingleInstance
{
    static readonly object Gate = new();
    static DispatcherQueue? _ui;
    static Action<LaunchArgs?>? _receiver;
    static bool _hasPending;
    static LaunchArgs? _pending;
    static int _formatLogged;
    static bool _listening, _closing, _closingDone, _keyReleased, _activatedWhileClosing;
    static string? _closingSource;
    // Update mode: prepared and not yet decided; and, once committed, where a source goes instead of a relaunch.
    static bool _updatePrepared, _keyKeptLogged;
    static Func<string, bool>? _handoff;
    // Package identity, from Main. Unpackaged, a redirected Launch activation's arguments are the whole command line, exe first;
    // packaged (the alias), only the arguments. Set before any activation can arrive; read on the activation thread.
    static volatile bool _packaged;

    /// <summary>From Main, once this process owns the instance key. <paramref name="packaged"/> is Main's one identity read.</summary>
    public static void Listen(AppInstance current, bool packaged)
    {
        lock (Gate)
        {
            _packaged = packaged;
            _listening = true;
        }
        current.Activated += OnActivated;
    }

    /// <summary>A File activation's paths, in order (only the first is ever played).</summary>
    public static IReadOnlyList<string?> FilePaths(IFileActivatedEventArgs file)
    {
        var paths = new string?[file.Files.Count];
        for (var i = 0; i < paths.Length; i++) paths[i] = file.Files[i].Path;
        return paths;
    }

    /// <summary>The window is closing (UI thread, first thing in its teardown): later sources are kept for a relaunch.</summary>
    public static void BeginClosing()
    {
        lock (Gate) _closing = true;
    }

    /// <summary>
    /// A source that reached the window after it closed (UI thread): one posted just before <see cref="BeginClosing"/>, run
    /// once the teardown had finished. Kept, or started at once when the key is already released.
    /// </summary>
    public static void KeepWhileClosing(LaunchArgs? args)
    {
        string? relaunch;
        lock (Gate)
        {
            if (_activatedWhileClosing && args?.Source is not null)
            {
                // Every source taken while closing is newer than one posted before it.
                AppLog.Info("activation: an older redirect reached the closed window, dropped (a newer one is kept)");
                return;
            }
            relaunch = KeepLocked(args);
        }
        if (relaunch is not null) Relaunch(relaunch);
    }

    /// <summary>
    /// The window is about to close for an update (UI thread, just before <c>Close()</c>). From here on a source is kept, never
    /// posted to the window, and <see cref="FinishClosing"/> keeps the key until <see cref="TryCommitUpdate"/> decides.
    /// </summary>
    public static void PrepareUpdate()
    {
        lock (Gate)
        {
            _updatePrepared = true;
            // A source posted to the window now could land after its teardown, or never run once the dispatcher stops.
            _closing = true;
        }
    }

    /// <summary>
    /// The window's teardown is done (UI thread, last thing): the instance key is released, so a new launch owns it rather
    /// than redirecting here; then a kept source is started in a new Marquee. Only when this process owns the key. In update
    /// mode nothing is decided here: the key and any kept source wait for <see cref="TryCommitUpdate"/>.
    /// </summary>
    public static void FinishClosing()
    {
        string? relaunch;
        lock (Gate)
        {
            if (!_listening || _closingDone) return;
            _closing = true;
            if (_updatePrepared)
            {
                // Not done: KeepLocked keeps the newest source until the commit, which then cancels the update and relaunches it.
                if (!_keyKeptLogged) AppLog.Info("single instance: the key is kept for the update");
                _keyKeptLogged = true;
                return;
            }
            _closingDone = true;
            ReleaseKeyLocked();
            relaunch = _closingSource;
            _closingSource = null;
            if (relaunch is not null && !_keyReleased)
            {
                // A new Marquee would only redirect back to this one, which is exiting.
                AppLog.Warn("activation: a launch that arrived while closing is dropped (the key is still held)");
                relaunch = null;
            }
        }
        if (relaunch is not null) Relaunch(relaunch);
    }

    /// <summary>
    /// <c>Main</c>, once the window has closed for an update: the one decision, under <c>Gate</c>. A source kept since
    /// <see cref="PrepareUpdate"/> cancels the update (the key is released and the source relaunched; when the key can't be
    /// released, it and any later source go to <paramref name="handoff"/>, for the next launch with no source). Otherwise the update is
    /// committed: the key stays held until the process exits, and every later source goes to <paramref name="handoff"/> (called
    /// under <c>Gate</c>, so the newest always wins; false when the write failed). <see cref="CommitDecision.NotUpdating"/> when
    /// the window never prepared the update or the key is already gone: an installer must not start while a new launch could own
    /// the key and play. A process that never took the key (it ran on its own) commits at once: nothing redirects to it. Never
    /// throws.
    /// </summary>
    public static CommitDecision TryCommitUpdate(Func<string, bool> handoff)
    {
        string? relaunch = null;
        CommitDecision decision;
        lock (Gate)
        {
            if (!_listening)
            {
                _handoff = handoff;
                AppLog.Info("single instance: the update is committed (this process never owned the key)");
                return CommitDecision.Committed;
            }
            if (!_updatePrepared || _keyReleased)
            {
                AppLog.Warn("single instance: the update was not prepared before the close, nothing committed");
                return CommitDecision.NotUpdating;
            }
            _updatePrepared = false;
            _closingDone = true;
            decision = UpdateHandoff.Commit(installRequested: true, _closingSource);
            if (decision == CommitDecision.Committed)
            {
                _handoff = handoff;
                AppLog.Info("single instance: the update is committed, the key is held until exit and later launches are handed off");
            }
            else
            {
                ReleaseKeyLocked();
                relaunch = _closingSource;
                _closingSource = null;
                if (!_keyReleased)
                {
                    // A new Marquee would only redirect back to this one, which is exiting. The source goes to the hand-off file
                    // instead (no installer runs, so the next launch with no source of its own plays it), and so do later ones.
                    _handoff = handoff;
                    try
                    {
                        if (handoff(relaunch!)) AppLog.Info("activation: a launch that arrived while closing is kept in the hand-off file (the key is still held)");
                        else AppLog.Warn("activation: a launch that arrived while closing is dropped (the key is still held, the hand-off failed)");
                    }
                    catch (Exception ex)
                    {
                        AppLog.Error($"activation: the hand-off failed: {ex.GetType().Name}: {ex.Message}");
                    }
                    relaunch = null;
                }
            }
        }
        if (relaunch is not null) Relaunch(relaunch);
        return decision;
    }

    /// <summary>
    /// <c>Main</c>, last thing after the window closed for an update: takes <c>Gate</c> once, so a hand-off write in flight on an
    /// activation thread (it runs under <c>Gate</c>) completes before the process exits.
    /// </summary>
    public static void FinishUpdate()
    {
        lock (Gate) { }
    }

    /// <summary>
    /// <c>Main</c>, after a commit, when no installer will run (the pending record wasn't saved, or the start failed). Under
    /// <c>Gate</c>: <paramref name="forgetPending"/> runs first (a saved record is cleared before the key goes, so a launch that
    /// finds the key free also finds no install), then the key is released. Once it is released, the hand-off route is cleared
    /// and <paramref name="takeHandedOff"/> read (inside the lock, so no later arrival can be relaunched ahead of it), and its
    /// source, if any, is relaunched; later arrivals relaunch at once. If the key is still held, nothing is taken: a relaunch
    /// would only redirect back here. The hand-off file then stays for the next launch without a source of its own, and the
    /// route stays set, so later arrivals are written there too. Never throws.
    /// </summary>
    public static void AbandonUpdate(Action? forgetPending, Func<string?> takeHandedOff)
    {
        string? relaunch = null;
        lock (Gate)
        {
            _updatePrepared = false;
            try { forgetPending?.Invoke(); }
            catch (Exception ex) { AppLog.Error($"update: the pending install could not be cleared: {ex.GetType().Name}: {ex.Message}"); }
            if (_listening)
            {
                _closing = true;
                _closingDone = true;
                if (!_keyReleased) ReleaseKeyLocked();
                if (!_keyReleased)
                {
                    AppLog.Warn("update: abandoned with the key still held, the hand-off file is kept for the next launch without a source");
                    return;
                }
            }
            _handoff = null;
            try { relaunch = takeHandedOff(); }
            catch (Exception ex) { AppLog.Error($"update: the handed-off source could not be read: {ex.GetType().Name}: {ex.Message}"); }
        }
        if (relaunch is not null) Relaunch(relaunch);
    }

    /// <summary>Under <c>Gate</c>: releases the instance key, so a new launch owns it rather than redirecting here.</summary>
    static void ReleaseKeyLocked()
    {
        try
        {
            AppInstance.GetCurrent().UnregisterKey();
            _keyReleased = true;
            AppLog.Info("single instance: the key is released");
        }
        catch (Exception ex)
        {
            AppLog.Error($"single instance: the key could not be released: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Under <c>Gate</c>, while closing: keeps the newest source; returns it when it is to be started now. After an update's
    /// commit, a source goes to the hand-off route first, before any branch that could drop it.
    /// </summary>
    static string? KeepLocked(LaunchArgs? args)
    {
        if (args?.Source is not { } source)
        {
            AppLog.Info("activation: redirected while closing, no source");
            return null;
        }
        if (_handoff is { } route)
        {
            try
            {
                // A failed write has logged its own line (HandoffFile); a relaunch would only redirect back here.
                if (route(source)) AppLog.Info("activation: redirected during the update, written to the hand-off file");
                else AppLog.Warn("activation: redirected during the update, the hand-off failed (the key is still held)");
            }
            catch (Exception ex)
            {
                AppLog.Error($"activation: the hand-off failed: {ex.GetType().Name}: {ex.Message}");
            }
            return null;
        }
        if (_closingDone)
        {
            if (_keyReleased) return source;
            AppLog.Warn("activation: a launch that arrived while closing is dropped (the key is still held)");
            return null;
        }
        _closingSource = source;
        AppLog.Info("activation: redirected while closing, kept for a relaunch");
        return null;
    }

    /// <summary>Starts a new Marquee on <paramref name="source"/> (after <c>--</c>, so it is never read as a flag).</summary>
    static void Relaunch(string source)
    {
        try
        {
            if (Environment.ProcessPath is not { Length: > 0 } exe)
            {
                AppLog.Warn("activation: the exe path is unknown, a launch that arrived while closing is dropped");
                return;
            }
            // ArgumentList quotes each argument for the new process's argv (quotes and trailing backslashes included).
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            start.ArgumentList.Add("--");
            start.ArgumentList.Add(source);
            using var process = Process.Start(start);
            AppLog.Info("activation: relaunched for a launch that arrived while closing");
        }
        catch (Exception ex)
        {
            AppLog.Error($"activation: the relaunch failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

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

            string? relaunch = null;
            lock (Gate)
            {
                if (_closing)
                {
                    if (args?.Source is not null) _activatedWhileClosing = true;
                    relaunch = KeepLocked(args);
                }
                else if (_ui is null || _receiver is null)
                {
                    // Before the window: keep the newest, but never let a launch without a source drop one with a source.
                    if (!_hasPending || args is not null) _pending = args;
                    _hasPending = true;
                    AppLog.Info("activation: redirected before the window exists, kept");
                }
                else
                {
                    // Under the lock, so the UI thread receives sources in the order they were taken here.
                    Post(_ui, _receiver, args);
                }
            }
            if (relaunch is not null) Relaunch(relaunch);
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
                var unpackaged = !_packaged;
                // Once per process: what the redirected command line looks like (its length, and whether argv[0] ends in .exe;
                // unpackaged, argv[0] is the exe however it was typed, and is dropped either way).
                if (Interlocked.Exchange(ref _formatLogged, 1) == 0)
                {
                    var parts = ActivationArgs.Split(raw);
                    var exeFirst = parts.Length > 0 && parts[0].EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
                    AppLog.Info($"activation: launch arguments, {raw.Length} chars, argv[0] " +
                        $"{(exeFirst ? "ends in .exe" : "does not end in .exe")}{(unpackaged ? " (unpackaged: dropped)" : "")}");
                }
                argv = ActivationArgs.FromLaunchArguments(raw, unpackaged);
                break;
            }
            case ExtendedActivationKind.File when e.Data is IFileActivatedEventArgs file:
            {
                AppLog.Info($"activation: file, {file.Files.Count} item(s)");
                // "--" and the first path, so a path is never read as a flag.
                argv = ActivationArgs.FromFile(FilePaths(file));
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
