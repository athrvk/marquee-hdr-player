#if DEBUG
using System.Globalization;
using Marquee.Core;
using Marquee.Core.Dev;
using Marquee.Core.Playback;
using Marquee.Core.Screen;
using Marquee.Core.Stats;
using Marquee.Core.Subtitles;
using Marquee.Core.Tracks;
using Microsoft.UI.Windowing;
using AudioTrack = Marquee.Core.Tracks.AudioTrack;

namespace Marquee.App;

/// <summary>
/// Debug builds only: the scripted dev driver. <c>MARQUEE_DEV_SCRIPT=&lt;script file&gt;</c> in the environment (read once, at
/// launch; never in a check mode; no flag) runs a <see cref="DevScript"/> on the first item once it plays, so an agent can
/// check playback on a real file without the owner's mouse or keyboard. Each step takes the path a person's input takes:
/// seeks the bar's scrub (<see cref="ScrubTo"/>), skips the ← / → press (<see cref="SkipPress"/>), play and pause the play
/// intent (as Windows' media keys), track picks the panel's pick (<see cref="OnPanelPicked"/>), the bar
/// <see cref="ScreenModel.SetPointerOverBar"/>, the window <c>AppWindow</c>, full screen the toggle Esc uses. Nothing is sent
/// as input.
/// <para>
/// It is driven by the bar's 250 ms times tick (<see cref="ScreenView.DevTick"/>) and reads the bar's position (a pending
/// seek's target), so <c>at</c> steps are deterministic with respect to the position. One step starts per tick at most, so
/// what a step changed on screen (the bar, a resize) is drawn before the next one reads it. Only <c>wait</c>, the <c>at</c> limit and the
/// <c>snap</c> timeout use real time. Every step logs <c>dev script: &lt;n&gt; &lt;step text&gt;</c> as it starts, and an
/// asynchronous one (seek, skip, snap, wait) logs its completion. It stops if the item changes.
/// </para>
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>How long a snap waits for the capturer's <c>&lt;name&gt;.done</c> file.</summary>
    static readonly TimeSpan DevSnapTimeout = TimeSpan.FromSeconds(20);

    /// <summary>How long an <c>at</c> step waits, in real time while playing, before the script stops.</summary>
    static readonly TimeSpan DevAtLimit = TimeSpan.FromSeconds(120);

    /// <summary>
    /// <c>MARQUEE_DEV_SCRIPT</c> is set (read once). Such a run never touches the owner's app data: no resume tracker (as in a
    /// check mode: nothing read, nothing saved) and no Cinemeta lookup (so no cache write; the cards show the cleaned file name).
    /// </summary>
    static readonly bool DevScriptSet = Environment.GetEnvironmentVariable("MARQUEE_DEV_SCRIPT") is { Length: > 0 };

    DevScriptRun? _devScript;

    /// <summary>A running script's state (UI thread).</summary>
    sealed class DevScriptRun(string scriptPath, IReadOnlyList<DevStep> steps)
    {
        public string ScriptPath { get; } = scriptPath;
        public IReadOnlyList<DevStep> Steps { get; } = steps;
        /// <summary>The step to start, or the one in progress (<see cref="Started"/>).</summary>
        public int Index;
        public bool Started;
        /// <summary>A step's progress over several ticks (window: full screen left; snap: paused, ready).</summary>
        public int Phase;
        public MediaPipeline? Pipeline;
        /// <summary>The item's landed seeks when a seek or skip was issued: a higher count is its landing.</summary>
        public int LandingsBefore;
        public long Deadline;
        public bool SnapPaused, BarHeld, Done;
        /// <summary>An <c>at</c> step's wait: real time counted while playing, and the tick it was last counted at.</summary>
        public long AtWaitedMs, AtLastTick;
        public int Number => Index + 1;
    }

    void DevScriptAtLaunch(LaunchArgs? launch)
    {
        if (launch is { IsCheckMode: true } || !DevScriptSet || Environment.GetEnvironmentVariable("MARQUEE_DEV_SCRIPT") is not { } path)
            return;
        string text;
        try
        {
            path = Path.GetFullPath(path);
            text = File.ReadAllText(path);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"dev script: the script can't be read: {ex.Message}");
            return;
        }
        var parse = DevScript.Parse(text);
        if (parse.Error is { } error)
        {
            AppLog.Warn($"dev script: line {error.Line}: {error.Reason}");
            return;
        }
        AppLog.Info($"dev script: read {parse.Steps.Count} step(s) from {Path.GetFileName(path)}; they start once the item plays");
        _devScript = new DevScriptRun(path, parse.Steps);
        _view.DevTick += DevScriptTick;
    }

    /// <summary>The tick: one step's progress. The driver never takes the player down: a failure stops the script.</summary>
    void DevScriptTick()
    {
        if (_closed || _devScript is not { Done: false } run) return;
        try { DevScriptAdvance(run); }
        catch (Exception ex)
        {
            AppLog.Warn($"dev script: {run.Number} failed: {ex.GetType().Name}: {ex.Message}");
            DevStop(run);
        }
    }

    /// <summary>Ends the script; a bar it holds is released, and a player a snap paused is resumed (through the play intent).</summary>
    void DevStop(DevScriptRun run)
    {
        run.Done = true;
        if (run.SnapPaused)
        {
            run.SnapPaused = false;
            try { DevPlayIntent(play: true); }
            catch (Exception ex) { AppLog.Warn($"dev script: resuming after the snap failed: {ex.GetType().Name}: {ex.Message}"); }
        }
        if (!run.BarHeld) return;
        run.BarHeld = false;
        try { _screen.SetPointerOverBar(false); }
        catch (Exception ex) { AppLog.Warn($"dev script: releasing the bar failed: {ex.GetType().Name}: {ex.Message}"); }
    }

    void DevScriptAdvance(DevScriptRun run)
    {
        var pipeline = _pipeline;
        if (run.Pipeline is null)
        {
            if (pipeline is null || !_playedOnce) return; // the first item isn't playing yet
            run.Pipeline = pipeline;
            AppLog.Info("dev script: the item plays, the script starts");
        }
        else if (!ReferenceEquals(pipeline, run.Pipeline))
        {
            // A replace's gap (no pipeline) is an item change too. The paused player is gone: nothing to resume.
            run.SnapPaused = false;
            DevStop(run);
            AppLog.Info("dev script: stopped, the item changed");
            return;
        }
        if (run.Index >= run.Steps.Count)
        {
            DevStop(run); // a bar the script still holds is let go
            AppLog.Info("dev script: finished");
            return;
        }
        var step = run.Steps[run.Index];
        bool complete;
        if (!run.Started)
        {
            if (step.At is { } at && (ShownTimes() is not { Position: var position } || position < at))
            {
                DevAtWait(run, at);
                return;
            }
            run.Started = true;
            AppLog.Info($"dev script: {run.Number} {step.Text}");
            complete = DevStepBegin(run, step);
        }
        else complete = DevStepContinue(run, step);
        if (!complete) return;
        run.Index++;
        run.Started = false;
        run.Phase = 0;
        run.AtWaitedMs = run.AtLastTick = 0;
    }

    /// <summary>
    /// An <c>at</c> step not reached yet: the script stops when the Finished or Error card shows (the position won't get
    /// there), or after <see cref="DevAtLimit"/> of real time spent playing (paused time doesn't count).
    /// </summary>
    void DevAtWait(DevScriptRun run, TimeSpan at)
    {
        var card = _screen.State.Card;
        long now = Environment.TickCount64;
        if (card == Card.None && run.AtLastTick != 0) run.AtWaitedMs += now - run.AtLastTick;
        run.AtLastTick = now;
        bool ended = card is Card.Finished or Card.Error;
        if (!ended && run.AtWaitedMs < (long)DevAtLimit.TotalMilliseconds) return;
        AppLog.Warn(string.Create(CultureInfo.InvariantCulture,
            $"dev script: {run.Number} at {at.TotalSeconds:0.###} not reached " +
            $"({(ended ? $"the {card} card shows" : $"{DevAtLimit.TotalSeconds:0} s of playing")}); the script stops"));
        DevStop(run);
    }

    /// <summary>Starts a step; true when it completed at once.</summary>
    bool DevStepBegin(DevScriptRun run, DevStep step)
    {
        switch (step.Kind)
        {
            case DevStepKind.Seek:
                run.LandingsBefore = Volatile.Read(ref _seeksLanded);
                ScrubTo(step.Time, "scrub (dev script)");
                return DevSeekIgnored(run);
            case DevStepKind.Skip:
                run.LandingsBefore = Volatile.Read(ref _seeksLanded);
                SkipPress(step.Forward ? SkipCoalescer.ForwardStep : -SkipCoalescer.BackStep);
                return DevSeekIgnored(run);
            case DevStepKind.Play or DevStepKind.Pause:
                DevPlayIntent(step.Kind == DevStepKind.Play);
                return true;
            case DevStepKind.Audio or DevStepKind.Subtitle:
                DevPickTrack(run, step);
                return true;
            case DevStepKind.Bar:
                _screen.SetPointerOverBar(step.On);
                run.BarHeld = step.On;
                return true;
            case DevStepKind.Window:
                if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
                {
                    // Left first; the size is set on the next tick, once the window presenter is back.
                    AppLog.Info("dev script: leave full screen");
                    ToggleFullscreen();
                    run.Phase = 1;
                    return false;
                }
                DevResize(step);
                return true;
            case DevStepKind.Fullscreen:
                bool full = AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
                if (full == step.On) AppLog.Info($"dev script: full screen is {(full ? "on" : "off")} already");
                else
                {
                    AppLog.Info($"dev script: {(step.On ? "enter" : "leave")} full screen");
                    ToggleFullscreen();
                }
                return true;
            case DevStepKind.State:
                AppLog.Info(DevStateLine());
                return true;
            case DevStepKind.Stats:
                DevLogStats();
                return true;
            case DevStepKind.Snap:
                // A stale answer from an earlier run would end the wait at once.
                try { File.Delete(DevSnapDone(run, step)); }
                catch (Exception ex) { AppLog.Warn($"dev script: snap {step.Name}: the old .done file can't be removed: {ex.Message}"); }
                run.SnapPaused = PlaybackReady && _screen.State.Card == Card.None;
                if (run.SnapPaused) DevPlayIntent(play: false);
                run.Phase = 1; // ready on the next tick, once the pause is drawn
                return false;
            case DevStepKind.Wait:
                run.Deadline = Environment.TickCount64 + (long)step.Time.TotalMilliseconds;
                return false;
            case DevStepKind.Quit:
                run.Done = true;
                AppLog.Info("dev script: closing the window");
                _ui.TryEnqueue(Close); // the normal close path, outside the tick
                return true;
            default:
                return true;
        }
    }

    /// <summary>A step still in progress, on a later tick; true when it completed now.</summary>
    bool DevStepContinue(DevScriptRun run, DevStep step)
    {
        switch (step.Kind)
        {
            case DevStepKind.Seek or DevStepKind.Skip:
                // OnSeekLanded counts the landing before the coalescer lets go of the seek: idle with no landing is a release.
                if (_skips.InFlight is not null || _skips.Queued is not null) return false;
                bool landed = Volatile.Read(ref _seeksLanded) != run.LandingsBefore;
                AppLog.Info(string.Create(CultureInfo.InvariantCulture,
                    $"dev script: {run.Number} {(landed ? "landed" : "released without a landing")}, position {DevPosition()}"));
                return true;
            case DevStepKind.Window:
                DevResize(step);
                return true;
            case DevStepKind.Snap when run.Phase == 1:
                AppLog.Info($"dev script: snap {step.Name} ready");
                run.Deadline = Environment.TickCount64 + (long)DevSnapTimeout.TotalMilliseconds;
                run.Phase = 2;
                return false;
            case DevStepKind.Snap:
                bool done = File.Exists(DevSnapDone(run, step));
                if (!done && Environment.TickCount64 < run.Deadline) return false;
                if (run.SnapPaused) { run.SnapPaused = false; DevPlayIntent(play: true); }
                AppLog.Info($"dev script: snap {step.Name} {(done ? "done" : "timed out")}");
                return true;
            case DevStepKind.Wait:
                if (Environment.TickCount64 < run.Deadline) return false;
                AppLog.Info(string.Create(CultureInfo.InvariantCulture, $"dev script: {run.Number} waited {step.Time.TotalSeconds:0.###} s"));
                return true;
            default:
                return true;
        }
    }

    /// <summary>The seek or press just made started nothing (no seek in flight or queued, none landed): logged, complete.</summary>
    bool DevSeekIgnored(DevScriptRun run)
    {
        if (_skips.InFlight is not null || _skips.Queued is not null || Volatile.Read(ref _seeksLanded) != run.LandingsBefore) return false;
        AppLog.Info($"dev script: {run.Number} started no seek");
        return true;
    }

    static string DevSnapDone(DevScriptRun run, DevStep step) =>
        Path.Combine(Path.GetDirectoryName(run.ScriptPath) ?? ".", step.Name + ".done");

    /// <summary>
    /// Play or pause through the play intent, as Windows' media keys do (<see cref="OnMediaKey"/>): idempotent, never a second
    /// Play while one is held; nothing on the error or Finished card.
    /// </summary>
    void DevPlayIntent(bool play)
    {
        if (!PlaybackReady) return;
        var card = _screen.State.Card;
        try
        {
            if (card is Card.Error or Card.Finished || (play ? card != Card.Paused : card == Card.Paused))
                AppLog.Info($"dev script: {(play ? "play" : "pause")}: nothing to do (the card is {card})");
            else if (play)
            {
                AppLog.Info("dev script -> play");
                RequestPlay();
            }
            else
            {
                AppLog.Info("dev script -> pause");
                RequestPause();
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"dev script: pause/play failed: {ex.Message}");
        }
    }

    /// <summary>The panel's row for the step's stream (or Off), picked as the panel picks it; logged when there is none.</summary>
    void DevPickTrack(DevScriptRun run, DevStep step)
    {
        bool audio = step.Kind == DevStepKind.Audio;
        var section = audio ? PanelModel.AudioSection : PanelModel.SubtitlesSection;
        var row = PanelRows()?.FirstOrDefault(r => r.Section == section && (step.Stream is { } stream
            ? DevRowStream(r) == stream
            : r.Choice is null && r.Label == PanelModel.OffLabel));
        if (row is null)
        {
            AppLog.Info($"dev script: {run.Number} no {(audio ? "audio" : "subtitle")} row for {step.Stream?.ToString(CultureInfo.InvariantCulture) ?? "off"}");
            return;
        }
        AppLog.Info($"dev script: pick {section} {row.Label}");
        OnPanelPicked(row);
    }

    static int? DevRowStream(PanelRow row) => row.Choice switch
    {
        AudioTrack a => a.StreamIndex,
        SubtitleTrack s => s.StreamIndex,
        _ => null,
    };

    /// <summary>The window's client area to the step's size in DIPs (physical pixels at the window's scale).</summary>
    void DevResize(DevStep step)
    {
        double scale = Root.XamlRoot?.RasterizationScale is > 0 and var s ? s : 1;
        int width = (int)Math.Round(step.Width * scale), height = (int)Math.Round(step.Height * scale);
        AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(width, height));
        AppLog.Info(string.Create(CultureInfo.InvariantCulture,
            $"dev script: window client {step.Width}x{step.Height} DIPs ({width}x{height} px at scale {scale:0.##})"));
    }

    string DevPosition() =>
        ShownTimes() is { Position: var p } ? p.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture) : "none";

    /// <summary>The <c>state</c> line, in its fixed form (see the run-marquee skill).</summary>
    string DevStateLine()
    {
        var inv = CultureInfo.InvariantCulture;
        var p = _pipeline;
        static string Bool(bool b) => b ? "true" : "false";

        string picture = "none";
        if (p?.Router.Picture is { } shown)
        {
            // The cue timeline's start, as ShowPicture logs it: an event that began before the origin entered at 0.
            string start = p.Source.Pictures.TryGet(shown.PictureId, out var ev)
                ? (ev.Start < TimeSpan.Zero ? TimeSpan.Zero : ev.Start).TotalSeconds.ToString("0.000", inv)
                : "?";
            picture = string.Create(inv, $"event {shown.PictureId} stream {shown.StreamIndex} start {start}");
        }
        var overlay = _view.Pictures;
        string drawn = overlay.Id is { } id
            ? string.Create(inv, $"{id} [{string.Join("; ", overlay.Placed.Select(DevRect))}]")
            : "none";
        string text = _subtitleOverlay.Text is { Length: > 0 } line ? $"\"{DevEscape(line)}\"" : "none";
        double hostWidth = VideoHost.ActualWidth, hostHeight = VideoHost.ActualHeight;
        string video = "none";
        try
        {
            var session = _player.PlaybackSession;
            if (PicturePlacement.PictureRect(hostWidth, hostHeight, session.NaturalVideoWidth, session.NaturalVideoHeight) is { } rect)
                video = DevRect(rect);
        }
        catch (Exception) { /* the session is gone: none */ }
        bool playing = PlaybackReady && _screen.State.Card == Card.None;
        bool fullscreen = AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
        string audio = p?.Selection.Audio?.StreamIndex.ToString(inv) ?? "none";
        string subtitle = p?.Selection.Subtitle?.StreamIndex.ToString(inv) ?? "off";
        return string.Create(inv,
            $"dev script: state pos={DevPosition()} playing={Bool(playing)} picture={picture} overlay={drawn} text={text} " +
            $"bar={Bool(_view.BarShown)} fullscreen={Bool(fullscreen)} host={hostWidth:0.##}x{hostHeight:0.##} video={video} " +
            $"audio={audio} subtitle={subtitle} awake={Bool(_awake.Held)}");
    }

    static string DevRect(PixelRect r) =>
        string.Create(CultureInfo.InvariantCulture, $"{r.X:0.##},{r.Y:0.##},{r.Width:0.##},{r.Height:0.##}");

    /// <summary>The subtitle line for the state line: cut to 60 characters (then "…"), quotes, backslashes and line breaks escaped.</summary>
    static string DevEscape(string text)
    {
        var cut = text.Length > 60 ? text[..60] + "…" : text;
        return cut.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "\\n");
    }

    /// <summary>
    /// The stats panel's rows as of now (one tick of a fresh model, so the panel's own rings and speed baseline are left
    /// alone), then the panel's audio and subtitle rows with their stream indexes.
    /// </summary>
    void DevLogStats()
    {
        var model = new StatsModel(TimeProvider.System);
        try { model.Tick(StatsNow()); }
        catch (Exception ex)
        {
            AppLog.Warn($"dev script: stats: the tick failed: {ex.GetType().Name}: {ex.Message}");
        }
        foreach (var row in model.Rows) AppLog.Info($"dev script: stats {row.Label}={row.Value}");
        foreach (var row in PanelRows() ?? [])
        {
            string stream = DevRowStream(row)?.ToString(CultureInfo.InvariantCulture) ?? (row.Label == PanelModel.OffLabel ? "off" : "-");
            AppLog.Info($"dev script: stats track {row.Section} \"{row.Label}\" stream {stream}" +
                $"{(row.Ticked ? " [ticked]" : "")}{(row.Enabled ? "" : " (disabled)")}");
        }
    }
}
#endif
