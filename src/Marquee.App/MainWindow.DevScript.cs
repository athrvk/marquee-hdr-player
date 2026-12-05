#if DEBUG
using System.Globalization;
using Marquee.Core;
using Marquee.Core.Chapters;
using Marquee.Core.Dev;
using Marquee.Core.Playback;
using Marquee.Core.Screen;
using Marquee.Core.Stats;
using Marquee.Core.Subtitles;
using Marquee.Core.Sync;
using Marquee.Core.Tracks;
using Marquee.Core.Update;
using Microsoft.UI.Windowing;
using AudioTrack = Marquee.Core.Tracks.AudioTrack;

namespace Marquee.App;

/// <summary>
/// Debug builds only: the scripted dev driver. <c>MARQUEE_DEV_SCRIPT=&lt;script file&gt;</c> in the environment (read once, at
/// launch; never in a check mode; no flag) runs a <see cref="DevScript"/> on the first item once it plays, so an agent can
/// check playback on a real file without the owner's mouse or keyboard. Each step takes the path a person's input takes:
/// seeks the bar's scrub (<see cref="ScrubTo"/>), skips the ← / → press (<see cref="SkipPress"/>), play and pause the play
/// intent (as Windows' media keys), track picks the panel's pick (<see cref="OnPanelPicked"/>), the bar
/// <see cref="ScreenModel.SetPointerOverBar"/>, the window <c>AppWindow</c>, full screen the toggle Esc uses, the sync offsets
/// the J / K and G / H presses (<see cref="AudioSyncPress"/>, <see cref="SubtitleSyncPress"/>, or their setters), chapters
/// PgUp / PgDn and the menu's pick (<see cref="JumpChapter"/>). Nothing is sent as input.
/// <para>
/// It is driven by the bar's 250 ms times tick (<see cref="ScreenView.DevTick"/>) and reads the bar's position (a pending
/// seek's target), so <c>at</c> steps are deterministic with respect to the position. One step starts per tick at most, so
/// what a step changed on screen (the bar, a resize) is drawn before the next one reads it. The one exception is a step
/// after a <c>nowait</c> one, which starts in the same tick: a seek on a local file lands well within a tick, and only then
/// does the next step meet it in flight (a change during a skip in flight). Only <c>wait</c>, the <c>at</c> limit and the
/// <c>snap</c> timeout use real time (and the offsets' hang limit). Every step logs <c>dev script: &lt;n&gt; &lt;step text&gt;</c>
/// as it starts, and an asynchronous one (seek, skip, a chapter seek, the offsets, snap, wait) logs its completion; with
/// <c>nowait</c> (pre-flight F2) a seek, a skip or an offset completes once issued or staged. It stops if the item changes.
/// </para>
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>How long a snap waits for the capturer's <c>&lt;name&gt;.done</c> file.</summary>
    static readonly TimeSpan DevSnapTimeout = TimeSpan.FromSeconds(20);

    /// <summary>How long an <c>at</c> step waits, in real time while playing, before the script stops.</summary>
    static readonly TimeSpan DevAtLimit = TimeSpan.FromSeconds(120);

    /// <summary>
    /// How long an offset step waits for its resync or re-time, in real time, before it is logged as not done and the script
    /// moves on (a hang guard for the driver only: nothing here measures time).
    /// </summary>
    static readonly TimeSpan DevOffsetLimit = TimeSpan.FromSeconds(30);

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
        // After a nowait step the next one starts in this same tick (still on the UI thread, before anything it issued
        // could land or settle).
        if (step.NoWait && !run.Done) DevScriptAdvance(run);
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
                return step.NoWait ? DevSeekIssued(run) : DevSeekIgnored(run);
            case DevStepKind.Skip:
                run.LandingsBefore = Volatile.Read(ref _seeksLanded);
                SkipPress(step.Forward ? SkipCoalescer.ForwardStep : -SkipCoalescer.BackStep);
                return step.NoWait ? DevSeekIssued(run) : DevSeekIgnored(run);
            case DevStepKind.AudioOffset:
                return DevAudioOffsetBegin(run, step);
            case DevStepKind.SubtitleOffset:
                return DevSubtitleOffsetBegin(run, step);
            case DevStepKind.Chapter:
                return DevChapterBegin(run, step);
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
            case DevStepKind.UpdateOffer:
                run.Deadline = Environment.TickCount64 + (long)DevOffsetLimit.TotalMilliseconds;
                return DevUpdateOfferDone(run);
            case DevStepKind.UpdateCard:
                return DevUpdateCardBegin(run);
            case DevStepKind.UpdateChoose:
                DevUpdateChoose(run, step);
                return true;
            case DevStepKind.Wake:
            {
                // The model's own input, as a real one would give it; nothing is sent to the desktop.
                var w = _oled.Input(step.Wake);
                AppLog.Info($"dev script: {run.Number} wake {step.Wake.ToString().ToLowerInvariant()}: was black {(w.WasBlack ? "true" : "false")}, swallowed {(w.Swallow ? "true" : "false")}");
                return true;
            }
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
            case DevStepKind.AudioOffset:
                return DevAudioOffsetDone(run);
            case DevStepKind.SubtitleOffset:
                return DevSubtitleOffsetDone(run);
            case DevStepKind.Seek or DevStepKind.Skip or DevStepKind.Chapter:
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
            case DevStepKind.UpdateOffer:
                return DevUpdateOfferDone(run);
            case DevStepKind.UpdateCard:
                return DevUpdateCardDone(run);
            default:
                return true;
        }
    }

    // ---- The update steps (M10) ----

    /// <summary><c>update-offer</c>: complete once a check has offered a version, or after <see cref="DevOffsetLimit"/> (a hang guard).</summary>
    bool DevUpdateOfferDone(DevScriptRun run)
    {
        if (_offer is { } offer)
        {
            AppLog.Info($"dev script: {run.Number} update offered {offer.Version}");
            return true;
        }
        if (Updates is null)
        {
            AppLog.Info($"dev script: {run.Number} no offer (this build never checks); the script goes on");
            return true;
        }
        if (Environment.TickCount64 < run.Deadline) return false;
        AppLog.Warn(string.Create(CultureInfo.InvariantCulture,
            $"dev script: {run.Number} no offer after {DevOffsetLimit.TotalSeconds:0} s; the script goes on"));
        return true;
    }

    /// <summary>
    /// <c>update-card</c>: the menu's path (<see cref="OnMenuInvoked"/>), which pauses a playing item. Complete once the card is
    /// open and nothing plays (the menu's pause has landed: pre-flight U7), or at once when the card did not open.
    /// </summary>
    bool DevUpdateCardBegin(DevScriptRun run)
    {
        OnMenuInvoked(MenuAction.Update, null);
        if (!_updateCardOpen)
        {
            AppLog.Info($"dev script: {run.Number} update card: not opened; the script goes on");
            return true;
        }
        run.Deadline = Environment.TickCount64 + (long)DevOffsetLimit.TotalMilliseconds;
        return DevUpdateCardDone(run);
    }

    bool DevUpdateCardDone(DevScriptRun run)
    {
        if (!_updateCardOpen)
        {
            AppLog.Info($"dev script: {run.Number} update card: closed before the pause; the script goes on");
            return true;
        }
        if (!PlaybackReady || _screen.State.Card == Card.Paused)
        {
            AppLog.Info($"dev script: {run.Number} update card open ({_cardPhase.ToString().ToLowerInvariant()})");
            return true;
        }
        if (Environment.TickCount64 < run.Deadline) return false;
        AppLog.Warn(string.Create(CultureInfo.InvariantCulture,
            $"dev script: {run.Number} update card: no pause after {DevOffsetLimit.TotalSeconds:0} s; the script goes on"));
        return true;
    }

    /// <summary>
    /// <c>update-choose</c>: the open card's button, as a click picks it (<see cref="OnUpdateChoice"/>): update is "Install and
    /// restart" when the offer's installer is kept, else "Update and restart". Under the script, page only logs the URL.
    /// </summary>
    void DevUpdateChoose(DevScriptRun run, DevStep step)
    {
        if (!_updateCardOpen || _offer is not { } offer)
        {
            AppLog.Info($"dev script: {run.Number} update choose: no card is open");
            return;
        }
        var choice = step.Pick switch
        {
            DevUpdatePick.Update => offer.Ready is not null ? UpdateChoice.Install : UpdateChoice.Update,
            DevUpdatePick.Skip => UpdateChoice.Skip,
            DevUpdatePick.NotNow => UpdateChoice.NotNow,
            _ => UpdateChoice.ReleasePage,
        };
        AppLog.Info($"dev script: {run.Number} update choose {choice}");
        OnUpdateChoice(choice);
    }

    /// <summary>The <c>state</c> line's <c>update=</c> field (ruling R-G: <c>offered:X.Y.Z</c>, <c>downloading:N</c>, no spaces).</summary>
    string DevUpdateState() =>
        _download is { Done: false, CancelReason: null } download ? string.Create(CultureInfo.InvariantCulture, $"downloading:{download.Percent}")
        : _updateCardOpen && _cardPhase is UpdateCardPhase.DownloadFailed or UpdateCardPhase.ChecksumFailed ? "failed"
        : _offer is { Ready: not null } ? "verified"
        : _offer is { } offer ? $"offered:{offer.Version}"
        : "none";

    /// <summary>The seek or press just made started nothing (no seek in flight or queued, none landed): logged, complete.</summary>
    bool DevSeekIgnored(DevScriptRun run)
    {
        if (_skips.InFlight is not null || _skips.Queued is not null || Volatile.Read(ref _seeksLanded) != run.LandingsBefore) return false;
        AppLog.Info($"dev script: {run.Number} started no seek");
        return true;
    }

    /// <summary>
    /// A <c>nowait</c> seek or skip (F2): complete once issued, with what the coalescer holds now (the seek in flight and the
    /// queued one), so a step that follows at once is known to have met them.
    /// </summary>
    bool DevSeekIssued(DevScriptRun run)
    {
        string Time(TimeSpan? t) => t is { } v ? v.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture) : "none";
        AppLog.Info($"dev script: {run.Number} issued (nowait): in flight {Time(_skips.InFlight)}, queued {Time(_skips.Queued)}");
        return true;
    }

    // ---- The sync offsets and chapters (design M9, E) ----

    static SyncMove DevSyncMove(DevMove move) => move switch
    {
        DevMove.Earlier => SyncMove.Earlier,
        DevMove.Later => SyncMove.Later,
        _ => SyncMove.Reset,
    };

    /// <summary>An offset in whole milliseconds, always signed (<c>+0</c> for zero): the <c>state</c> line's form.</summary>
    static string DevSigned(TimeSpan v) => SyncText.SignedMs(v) is var ms && ms == "0" ? "+0" : ms;

    /// <summary>
    /// <c>audio-offset</c>: one J / K / Shift+J press, or the set value through the same setter (<c>script</c>). With
    /// <c>nowait</c> it completes once staged on the source (with the seek in flight, if any); else it waits for
    /// <see cref="AudioSyncNow"/> to leave Settling and Applying.
    /// </summary>
    bool DevAudioOffsetBegin(DevScriptRun run, DevStep step)
    {
        var inFlight = _skips.InFlight;
        if (step.Move == DevMove.Set) AudioSyncSet(TimeSpan.FromMilliseconds(step.Value), "script");
        else AudioSyncPress(DevSyncMove(step.Move), "script");
        if (step.NoWait)
        {
            string during = inFlight is { } t ? string.Create(CultureInfo.InvariantCulture, $", a seek to {t.TotalSeconds:0.000} in flight") : "";
            AppLog.Info($"dev script: {run.Number} audio offset {DevSigned(_audioWanted)} ms staged (nowait{during})");
            return true;
        }
        run.Deadline = Environment.TickCount64 + (long)DevOffsetLimit.TotalMilliseconds;
        return DevAudioOffsetDone(run);
    }

    /// <summary>The audio offset step's completion: in effect, held while paused, or not applied (and why).</summary>
    bool DevAudioOffsetDone(DevScriptRun run)
    {
        var phase = AudioSyncNow();
        var p = _pipeline;
        string wanted = DevSigned(_audioWanted);
        switch (phase)
        {
            case AudioSyncPhase.Settling or AudioSyncPhase.Applying:
                if (Environment.TickCount64 < run.Deadline) return false;
                AppLog.Warn(string.Create(CultureInfo.InvariantCulture,
                    $"dev script: {run.Number} audio offset {wanted} ms not in effect after {DevOffsetLimit.TotalSeconds:0} s ({phase}); the script goes on"));
                return true;
            case AudioSyncPhase.Settled:
                AppLog.Info($"dev script: {run.Number} audio offset {DevSigned(p?.Source.AudioOffsetInEffect ?? TimeSpan.Zero)} ms in effect");
                return true;
            case AudioSyncPhase.Held:
                AppLog.Info($"dev script: {run.Number} audio offset {wanted} ms held (paused)");
                return true;
            case AudioSyncPhase.Pending:
                AppLog.Info($"dev script: {run.Number} audio offset {wanted} ms not applied (no resync target; the next seek applies it)");
                return true;
            default:
                AppLog.Info($"dev script: {run.Number} audio offset {wanted} ms not applied ({DevAudioNotApplicableWhy(p)})");
                return true;
        }
    }

    /// <summary>Why <see cref="AudioSyncNow"/> is NotApplicable, in its own order.</summary>
    string DevAudioNotApplicableWhy(MediaPipeline? p) =>
        _closed || p is null ? "no item"
        : p.Source.Video is null ? "no video"
        : !p.Source.CanSyncAudio ? "no audio"
        : !p.Source.Mss.CanSeek ? "the source can't seek"
        : _screen.State.Card == Card.Finished ? "the Finished card"
        : "not applicable";

    /// <summary>
    /// <c>subtitle-offset</c>: one G / H / Shift+G press on the shown track, or the set value (clamped per track). With
    /// subtitles off it completes at once (the press shows "No subtitles"); with <c>nowait</c> once staged; else when the
    /// shown track's re-time is done (<see cref="SubtitleSyncBusy"/> false: no change waiting for its settle step, the F6
    /// gap included, and no re-time running).
    /// </summary>
    bool DevSubtitleOffsetBegin(DevScriptRun run, DevStep step)
    {
        var p = _pipeline;
        var shown = p?.Selection.Subtitle;
        if (step.Move == DevMove.Set) SubtitleSyncSet(TimeSpan.FromMilliseconds(step.Value), "script");
        else SubtitleSyncPress(DevSyncMove(step.Move), "script");
        if (p is null || shown is null)
        {
            AppLog.Info($"dev script: {run.Number} subtitle offset not applied (no subtitles)");
            return true;
        }
        if (p.OffsetKeyOf(shown) is null)
        {
            AppLog.Info($"dev script: {run.Number} subtitle offset not applied (the track has no offset key)");
            return true;
        }
        if (step.NoWait)
        {
            AppLog.Info($"dev script: {run.Number} subtitle offset {DevSigned(ShownSubtitleOffset(p))} ms staged (nowait)");
            return true;
        }
        run.Deadline = Environment.TickCount64 + (long)DevOffsetLimit.TotalMilliseconds;
        return DevSubtitleOffsetDone(run);
    }

    /// <summary>The subtitle offset step's completion: the shown track's re-time is done.</summary>
    bool DevSubtitleOffsetDone(DevScriptRun run)
    {
        var p = _pipeline;
        string wanted = p is null ? "+0" : DevSigned(ShownSubtitleOffset(p));
        if (SubtitleSyncBusy)
        {
            if (Environment.TickCount64 < run.Deadline) return false;
            AppLog.Warn(string.Create(CultureInfo.InvariantCulture,
                $"dev script: {run.Number} subtitle offset {wanted} ms not re-timed after {DevOffsetLimit.TotalSeconds:0} s; the script goes on"));
            return true;
        }
        AppLog.Info($"dev script: {run.Number} subtitle offset {wanted} ms re-timed");
        return true;
    }

    /// <summary>
    /// <c>chapter</c>: PgDn / PgUp, or the menu's pick of chapter n (index n − 1), through <see cref="JumpChapter"/>
    /// (<c>script</c>). A seek completes at its landing, as <c>seek</c>; a no-op, the last chapter or an ignored jump at once,
    /// logged with why.
    /// </summary>
    bool DevChapterBegin(DevScriptRun run, DevStep step)
    {
        run.LandingsBefore = Volatile.Read(ref _seeksLanded);
        var decision = step.Move switch
        {
            DevMove.Next => JumpChapter(ChapterMove.Next, null, "script"),
            DevMove.Prev => JumpChapter(ChapterMove.Previous, null, "script"),
            _ => JumpChapter(null, step.Value - 1, "script"),
        };
        string? why = decision.Result switch
        {
            ChapterJumpResult.Seeked => null,
            ChapterJumpResult.NoOp => "within 0.5 s",
            ChapterJumpResult.LastChapter => "last chapter",
            _ => decision.IgnoredWhy ?? "ignored",
        };
        if (why is null) return DevSeekIgnored(run);
        AppLog.Info($"dev script: {run.Number} chapter: no seek ({why})");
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
        var oled = _oled.State; // dim: black or a faded stats panel
        string audio = p?.Selection.Audio?.StreamIndex.ToString(inv) ?? "none";
        string subtitle = p?.Selection.Subtitle?.StreamIndex.ToString(inv) ?? "off";
        // M9: the window's wanted audio offset, the one the item's audio is served with, the shown subtitle track's offset,
        // and the current chapter (0 before the first; none without shown chapters).
        string inEffect = DevSigned(p?.Source.AudioOffsetInEffect ?? TimeSpan.Zero);
        string subtitleOffset = p is null || p.Selection.Subtitle is null ? "off" : DevSigned(ShownSubtitleOffset(p));
        string chapter = p is not null && ShownChapters(p) is { } chapters
            ? string.Create(inv, $"{(CurrentChapter(p, chapters) is { } i ? i + 1 : 0)}/{chapters.Count}")
            : "none";
        return string.Create(inv,
            $"dev script: state pos={DevPosition()} playing={Bool(playing)} picture={picture} overlay={drawn} text={text} " +
            $"bar={Bool(_view.BarShown)} fullscreen={Bool(fullscreen)} host={hostWidth:0.##}x{hostHeight:0.##} video={video} " +
            $"audio={audio} subtitle={subtitle} awake={Bool(_awake.Held)} oled={(oled.Dim is OledDim.None ? "awake" : "dim")} shift={oled.X},{oled.Y} " +
            $"audio_offset={DevSigned(_audioWanted)} audio_offset_in_effect={inEffect} subtitle_offset={subtitleOffset} chapter={chapter} " +
            $"update={DevUpdateState()}");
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
