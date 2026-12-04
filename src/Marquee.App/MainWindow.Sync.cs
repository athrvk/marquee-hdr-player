using Marquee.Core.Playback;
using Marquee.Core.Screen;
using Marquee.Core.Stats;
using Marquee.Core.Sync;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

namespace Marquee.App;

/// <summary>Where the window's audio sync offset stands against what the current item serves (<see cref="MainWindow.AudioSyncNow"/>).</summary>
enum AudioSyncPhase
{
    /// <summary>The wanted offset is in effect.</summary>
    Settled,
    /// <summary>A change is waiting for the keys to go quiet (the settle), or its settle has fired and is not handled yet.</summary>
    Settling,
    /// <summary>Wanted is not in effect, and a seek, a switch, a pending start or the resync itself is on its way.</summary>
    Applying,
    /// <summary>Wanted is not in effect, paused: the resync is issued at the next Play.</summary>
    Held,
    /// <summary>Wanted is not in effect and nothing will apply it before the next seek (the check found no target).</summary>
    Pending,
    /// <summary>No item, no video or no audio, the source can't seek, or the Finished card shows: no resync is coming.</summary>
    NotApplicable,
}

/// <summary>
/// The audio sync offset (design M9, A): J / K (and Shift for the reset), the menu's Audio ▸ sync items and the dev driver
/// change the window's value <see cref="_audioWanted"/>, which is staged on the source at once; the change settles 500 ms after
/// the last press (<see cref="SyncSettle"/>), is then saved (<c>settings.json</c>) and applied by one resync seek
/// (<see cref="AudioResync"/>), unless another seek or switch has bound it meanwhile. Everything here runs on the UI thread.
/// </summary>
public sealed partial class MainWindow
{
    // The window's audio offset: read once per launch (the first open of any kind), carried to every later open (Retry,
    // replace), changed by the keys, the menu and the driver.
    TimeSpan _audioWanted;
    // The launch's stored value was read (or, in a scripted run or a check mode, deliberately not).
    bool _audioOffsetLoaded;
    // A change waiting for its settle's UI step (pre-flight F15: that step arms the resync, so "not needed" is logged), and a
    // change not saved yet (F7: saved at its settle, or at the close, a replace or a Retry if those come first).
    readonly AudioSyncChanges _audioChanges = new();
    readonly SyncSettle _settle = new(TimeProvider.System);
    readonly AudioResync _audioResync = new();

    /// <summary>
    /// A scripted run (Debug, <c>MARQUEE_DEV_SCRIPT</c>) reads and writes no settings: its offset starts at 0 and lives in
    /// memory (design M9, B1 "Scripted runs").
    /// </summary>
    static bool ScriptedRun =>
#if DEBUG
        DevScriptSet;
#else
        false;
#endif

    /// <summary>
    /// Why this launch never reads or writes the stored audio offset, or null when it does: a scripted run, or a check mode
    /// (<c>--seek-test</c>, <c>--overlay-check</c>, <c>--volume-check</c>), whose owner runs must not depend on the stored value
    /// (orchestrator ruling, Task 6 fix round 1). Both open at 0.
    /// </summary>
    string? SettingsUntouchedWhy =>
        ScriptedRun ? "a scripted run" : _launch is { IsCheckMode: true } ? "a check mode" : null;

    /// <summary>The constructor's part: the settle's callback (on the timer's thread) is marshalled to the UI thread.</summary>
    void InitSync() => _settle.Settled += OnSettleFired;

    void OnSettleFired() => _ui.TryEnqueue(OnSyncSettled);

    /// <summary>
    /// The audio offset the item opens with, at the launch's first open of any kind (a source given at launch, or the first
    /// one handed to the ready screen): the stored value, read on a worker. A scripted run and a check mode read nothing (0).
    /// False when the open must stop (closed, or a newer open took over during the read).
    /// </summary>
    async Task<bool> ReadAudioOffsetOnce(int ticket)
    {
        if (_audioOffsetLoaded) return true;
        var untouched = SettingsUntouchedWhy;
        var stored = untouched is not null ? TimeSpan.Zero : await Task.Run(_services.Settings.LoadAudioOffset);
        if (!_audioOffsetLoaded) // another open may have read it meanwhile: the first read wins, once
        {
            _audioOffsetLoaded = true;
            _audioWanted = stored;
            AppLog.Info(untouched is not null
                ? $"sync: audio offset 0 ms ({untouched} reads no settings)"
                : $"sync: audio offset read: {SyncText.SignedMs(stored)} ms");
        }
        return !_closed && !Superseded(ticket);
    }

    // ---- Keys: J earlier, K later, Shift+J or Shift+K reset (design M9, C "Keys") ----

    /// <summary>
    /// J, K, Shift+J and Shift+K. No-ops before an item has opened, in check modes and while the menu owns the keys (all three
    /// unhandled), and while the track panel is open (it keeps its keys). A plain J or K with Shift down returns unhandled: the
    /// Shift accelerator resets, and a reset must never also step.
    /// </summary>
    void OnAudioSyncKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        bool reset = sender.Modifiers.HasFlag(VirtualKeyModifiers.Shift);
        if (!reset && ShiftDown()) return;
        if (!PlaybackReady || _launch is { IsCheckMode: true } || MenuOwnsKeys) return;
        e.Handled = true;
        if (_panel.IsOpen) return;
        var key = sender.Key == VirtualKey.J ? "J" : "K";
        AudioSyncPress(reset ? SyncMove.Reset : key == "J" ? SyncMove.Earlier : SyncMove.Later, reset ? $"key Shift+{key}" : $"key {key}");
    }

    static bool ShiftDown()
    {
        try { return InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down); }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// One step of the audio offset (keys, menu, driver; <paramref name="tag"/> is <c>key J</c>, <c>key K</c>,
    /// <c>key Shift+J</c>, <c>menu</c> or <c>script</c>). An audio-only item shows "No video to sync audio to" and an item
    /// with no audio logs it; neither changes anything.
    /// </summary>
    internal void AudioSyncPress(SyncMove move, string tag)
    {
        if (_closed || _pipeline is not { } p || !AudioSyncApplies(p)) return;
        ApplyAudioOffset(p, SyncOffsets.Audio(_audioWanted, move), tag);
    }

    /// <summary>The driver's set: <paramref name="wanted"/> rounded to 50 ms and clamped to ±2 s, then as a press.</summary>
    internal void AudioSyncSet(TimeSpan wanted, string tag)
    {
        if (_closed || _pipeline is not { } p || !AudioSyncApplies(p)) return;
        ApplyAudioOffset(p, SyncOffsets.SetAudio(wanted), tag);
    }

    bool AudioSyncApplies(MediaPipeline p)
    {
        if (p.Source.Video is null)
        {
            _screen.ShowNotice(Notices.NoVideoToSync);
            AppLog.Info("sync: audio keys ignored (no video)");
            return false;
        }
        if (!p.Source.CanSyncAudio)
        {
            AppLog.Info("sync: audio keys ignored (no audio)");
            return false;
        }
        return true;
    }

    /// <summary>
    /// The value now (wanted on the source; the next seek binds it), the notice, the line, then the settle. A source that
    /// can't seek has no resync: its notice says the value applies from the next item.
    /// </summary>
    void ApplyAudioOffset(MediaPipeline p, OffsetStep step, string tag)
    {
        _audioWanted = step.Value;
        p.Source.SetAudioOffset(step.Value);
        _audioChanges.Changed();
        _screen.ShowNotice(Notices.AudioOffset(step, fromNextItem: !p.Source.Mss.CanSeek));
        AppLog.Info($"sync: audio offset {SyncText.SignedMs(step.Value)} ms wanted ({tag})");
        _settle.Changed();
    }

    /// <summary>
    /// The keys went quiet (UI thread, queued from the settle's timer): the audio change is saved (never in a scripted run or
    /// a check mode), the resync is armed (every settle that carried an audio change: F15, so a change another seek already
    /// bound is logged as not needed) and checked at once. A press that came after the timer fired and before this step ran
    /// has started the settle again: this step leaves the change to that settle (<see cref="AudioSyncChanges.TakeSettled"/>),
    /// which then arms and checks, so a change is never left armed with nothing to check it (fix round 1).
    /// </summary>
    void OnSyncSettled()
    {
        if (_closed || !_audioChanges.TakeSettled(_settle.Running)) return;
        SaveAudioOffset();
        _audioResync.Arm();
        CheckResync("settle");
    }

    /// <summary>
    /// Saves an unsaved change (the store logs a failure); a scripted run or a check mode only forgets it. A flush (the close,
    /// a replace, a Retry) logs <paramref name="flushedAt"/> first.
    /// </summary>
    void SaveAudioOffset(string? flushedAt = null)
    {
        if (!_audioChanges.TakeUnsaved()) return;
        if (flushedAt is not null) AppLog.Info($"sync: audio offset change flushed at the {flushedAt}");
        if (SettingsUntouchedWhy is not null) return;
        var value = _audioWanted;
        if (_services.Settings.SaveAudioOffset(value)) AppLog.Info($"sync: audio offset {SyncText.SignedMs(value)} ms saved");
    }

    /// <summary>
    /// The close, a replace or a Retry (F7): a change still settling is not lost. The settle stops (no resync: the item is
    /// going, and an armed resync is dropped, so the next item logs nothing for it), and an unsaved change is saved now. The
    /// settle may already have fired with its UI step still queued: the unsaved marker, not the settle's answer, decides.
    /// </summary>
    void FlushAudioSync(string why)
    {
        bool settling = _settle.Flush();
        _audioChanges.Flushed();
        _audioResync.Disarm();
        SaveAudioOffset(settling ? $"{why} (it was still settling)" : why); // "saved" only when it was
    }

    // ---- The resync (design M9, A3) ----

    /// <summary>
    /// One look at whether the armed resync goes now (UI thread). <paramref name="why"/> is where the check comes from:
    /// <c>settle</c>, <c>seek</c> (a landing or a release: <see cref="AfterSeekIdle"/>), <c>switch</c> (an audio switch's
    /// end) or <c>play</c> (a Play through the intent). Each outcome is logged; Idle and Settling are silent.
    /// </summary>
    internal void CheckResync(string why)
    {
        if (_closed || _pipeline is not { } p) return;
        var source = p.Source;
        TimeSpan position, duration;
        try
        {
            var session = _player.PlaybackSession;
            position = session.Position;
            duration = session.NaturalDuration;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"sync: reading the position for the resync failed: {ex.Message}");
            return;
        }
        var wanted = source.AudioOffsetWanted;
        var step = _audioResync.Check(new ResyncInput(
            Wanted: wanted,
            InEffect: source.AudioOffsetInEffect,
            CanSyncAudio: source.CanSyncAudio,
            CanSeek: source.Mss.CanSeek,
            Finished: _screen.State.Card == Card.Finished,
            // A settle that fired but whose UI step is still queued counts as running: that step arms and checks itself.
            SettleRunning: _settle.Running || _audioChanges.ChangedSinceSettle,
            SeekOrSwitchBusy: !_skips.IsIdle,
            StartPending: _pendingStart is not null,
            Paused: _screen.PlayIntentPaused,
            Position: position,
            Duration: duration));
        switch (step.Outcome)
        {
            case ResyncOutcome.Issue:
                IssueResync(step.Target, duration, wanted, why);
                break;
            case ResyncOutcome.NotNeeded:
                AppLog.Info($"sync: audio resync not needed (bound by {(why == "switch" ? "switch" : "seek")})");
                break;
            case ResyncOutcome.Busy:
                AppLog.Info("sync: audio resync after the landing");
                break;
            case ResyncOutcome.Held:
                AppLog.Info("sync: audio resync held (paused)");
                break;
            case ResyncOutcome.Finished:
                AppLog.Info("sync: audio resync skipped (finished; the next seek applies it)");
                break;
            case ResyncOutcome.CantSeek:
                AppLog.Info("sync: audio resync skipped (the source can't seek; from the next item)");
                break;
            case ResyncOutcome.NoTarget:
                AppLog.Info("sync: audio resync skipped (no seek target 0.5 s away; the next seek applies it)");
                break;
        }
    }

    /// <summary>
    /// The resync seek, through the coalescer (only when idle: never a retarget, never queued) and not a user seek (the Home
    /// window stays). Refused (something started since the check: F19), it is armed again for the next landing. A position
    /// that can't be set releases the coalescer: idle again, and the check finds it disarmed (no loop on a failing source).
    /// </summary>
    void IssueResync(TimeSpan target, TimeSpan duration, TimeSpan wanted, string why)
    {
        if (!_skips.Resync(target, duration))
        {
            _audioResync.Arm();
            AppLog.Info("sync: audio resync after the landing");
            return;
        }
        if (why == "play") AppLog.Info("sync: audio resync on Play");
        try
        {
            _player.PlaybackSession.Position = target;
            AppLog.Info($"sync: audio resync seek to {SyncText.Clock(target)} for {SyncText.SignedMs(wanted)} ms");
            RefreshPanel(); // its audio rows are disabled while a seek is in flight
        }
        catch (Exception ex)
        {
            AppLog.Warn($"sync: audio resync seek to {SyncText.Clock(target)} failed: {ex.Message}");
            _skips.Release("setting the resync position failed");
            _ui.TryEnqueue(AfterSeekIdle); // idle again, as the other failure paths: queued, never re-entered from a check
        }
    }

    /// <summary>
    /// Where the audio offset stands (the driver's completion, the stats). NotApplicable: no item, no video or no audio, the
    /// source can't seek, or the Finished card. Settling: the settle runs, or fired and its UI step is queued. Settled: wanted is
    /// in effect. Applying: a seek, a switch, a pending start or the resync is on its way (or the resync is armed while
    /// playing). Held: armed while paused. Pending: nothing will apply it before the next seek (F6).
    /// </summary>
    internal AudioSyncPhase AudioSyncNow()
    {
        if (_closed || _pipeline is not { } p || !p.Source.CanSyncAudio || !p.Source.Mss.CanSeek
            || _screen.State.Card == Card.Finished)
            return AudioSyncPhase.NotApplicable;
        if (_settle.Running || _audioChanges.ChangedSinceSettle) return AudioSyncPhase.Settling;
        if (p.Source.AudioOffsetWanted == p.Source.AudioOffsetInEffect) return AudioSyncPhase.Settled;
        if (!_skips.IsIdle || _pendingStart is not null) return AudioSyncPhase.Applying;
        if (_audioResync.Armed) return _screen.PlayIntentPaused ? AudioSyncPhase.Held : AudioSyncPhase.Applying;
        return AudioSyncPhase.Pending;
    }

    /// <summary>
    /// The stats' Sync row: the wanted audio offset (null with no video or no audio) and its state, and the shown subtitle
    /// track's offset (0 for now; null with subtitles off). Null with no item.
    /// </summary>
    SyncStats? SyncStatsNow(MediaPipeline? p)
    {
        if (p is null) return null;
        var source = p.Source;
        TimeSpan? audio = source.CanSyncAudio ? _audioWanted : null;
        bool notInEffect = source.AudioOffsetWanted != source.AudioOffsetInEffect;
        var state = AudioSyncNow() switch
        {
            AudioSyncPhase.Settling or AudioSyncPhase.Applying when notInEffect => AudioSyncState.Applying,
            AudioSyncPhase.Held => AudioSyncState.OnPlay,
            AudioSyncPhase.Pending => AudioSyncState.NextSeek,
            AudioSyncPhase.NotApplicable when notInEffect && source.CanSyncAudio =>
                !source.Mss.CanSeek ? AudioSyncState.NextItem : AudioSyncState.NextSeek, // can't seek, else Finished
            _ => AudioSyncState.Applied,
        };
        return new SyncStats(audio, state, p.Selection.Subtitle is null ? null : TimeSpan.Zero);
    }

    /// <summary>
    /// The menu's sync items: audio for an item with video and audio. The subtitle items stay disabled until the subtitle
    /// offset is wired (they would do nothing yet).
    /// </summary>
    MenuSync MenuSyncNow() =>
        new(AudioEnabled: _pipeline?.Source.CanSyncAudio == true, AudioOffset: _audioWanted, SubtitleEnabled: false,
            SubtitleOffset: TimeSpan.Zero);
}
