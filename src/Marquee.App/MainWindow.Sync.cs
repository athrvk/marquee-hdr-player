using System.Globalization;
using Marquee.Core.Playback;
using Marquee.Core.Resume;
using Marquee.Core.Screen;
using Marquee.Core.Stats;
using Marquee.Core.Subtitles;
using Marquee.Core.Sync;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Input;
using Windows.Media.Playback;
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
/// (<see cref="AudioResync"/>), unless another seek or switch has bound it meanwhile.
/// <para>
/// The subtitle offset (design M9, B): G / H (and Shift for the reset), the menu's Subtitles ▸ sync items and the driver
/// change the shown track's value in the item's <see cref="_subtitleOffsets"/>; the same settle then re-times every
/// unapplied track of the pipeline (<see cref="MediaPipeline.Retime"/>) and saves each change in the resume entry, on the
/// re-time's worker once it is done. Everything else here runs on the UI thread.
/// </para>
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

    // The item's subtitle offsets per track key (wanted and applied): new for a new item (a replace), the same across a
    // Retry (its session changes still win over a late key's stored values).
    SubtitleOffsetBook _subtitleOffsets = new();
    // The subtitle changes of this item not saved yet (track key -> value): set by each press, cleared once a save has
    // run (the re-time's worker, a late key) or at a flush (the close, a replace, a Retry: pre-flight F7). A new instance per item.
    Dictionary<string, TimeSpan> _subtitleUnsaved = new(StringComparer.Ordinal);
    // The last press's tag per track key, for the re-time line.
    readonly Dictionary<string, string> _subtitleTags = new(StringComparer.Ordinal);
    // The item's subtitle settle flag (its own: a subtitle-only settle never arms the audio resync) and the save permits
    // that keep a re-time run's save from landing over a newer press or a flush (fix round 1). A new instance per item.
    SubtitleSyncChanges _subtitleChanges = new();
    // "kept for this session (no resume key)" is logged once per item.
    bool _subtitleNoKeyLogged;
    // The cue lead line (--log): the pipeline and playback position of the last one.
    (MediaPipeline Pipeline, TimeSpan Position)? _cueLeadAt;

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

    /// <summary>
    /// The constructor's part: the settle's callback (on the timer's thread) is marshalled to the UI thread, and the cue lead
    /// rides the bar's timeline tick.
    /// </summary>
    void InitSync()
    {
        _settle.Settled += OnSettleFired;
        _view.TimelineTick += LogCueLead;
    }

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
    /// The keys went quiet (UI thread, queued from the settle's timer). Each kind of change has its own flag:
    /// <list type="bullet">
    /// <item>Subtitles: every unapplied track of the pipeline is re-timed (<see cref="ApplySubtitleChanges"/>).</item>
    /// <item>Audio: the change is saved (never in a scripted run or a check mode), the resync is armed (every settle that
    /// carried an audio change: F15, so a change another seek already bound is logged as not needed) and checked at once.
    /// A subtitle-only settle never arms it, but checks a resync already armed.</item>
    /// </list>
    /// A press that came after the timer fired and before this step ran has started the settle again: this step leaves
    /// that kind's change to the running settle (<see cref="AudioSyncChanges.TakeSettled"/>, and the same rule for
    /// subtitles), which then handles it once (fix round 1).
    /// </summary>
    void OnSyncSettled()
    {
        if (_closed) return;
        bool audio = _audioChanges.TakeSettled(_settle.Running);
        if (_subtitleChanges.TakeSettled(_settle.Running)) ApplySubtitleChanges();
        if (audio)
        {
            SaveAudioOffset();
            _audioResync.Arm();
        }
        // A subtitle-only settle never arms, but it checks a resync already armed: a landing during that settle found it
        // "settling" (silent) and left the check to this step.
        if (audio || _audioResync.Armed) CheckResync("settle");
    }

    /// <summary>
    /// A subtitle offset change is not yet in effect on the pipeline: a change waits for its settle's UI step (while the
    /// settle runs, and in the F6 gap after it fired, when the settle reads not running and nothing is re-timing yet), or a
    /// re-time worker runs. For the driver (Task 9).
    /// </summary>
    internal bool SubtitleSyncBusy => _subtitleChanges.ChangedSinceSettle || _pipeline?.RetimesInFlight > 0;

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
    /// track's wanted offset (null with subtitles off). Null with no item.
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
        return new SyncStats(audio, state, p.Selection.Subtitle is null ? null : ShownSubtitleOffset(p));
    }

    /// <summary>
    /// The menu's sync items: audio for an item with video and audio; subtitles for a shown track (one with an offset key),
    /// with its wanted offset.
    /// </summary>
    MenuSync MenuSyncNow()
    {
        var p = _pipeline;
        bool subtitles = p?.Selection.Subtitle is { } shown && p.OffsetKeyOf(shown) is not null;
        return new(AudioEnabled: p?.Source.CanSyncAudio == true, AudioOffset: _audioWanted, SubtitleEnabled: subtitles,
            SubtitleOffset: p is null ? TimeSpan.Zero : ShownSubtitleOffset(p));
    }

    // ---- The subtitle offset (design M9, B): G earlier, H later, Shift+G or Shift+H reset ----

    /// <summary>
    /// G, H, Shift+G and Shift+H, with the J / K rules: no-ops before an item has opened, in check modes and while the menu
    /// owns the keys (unhandled), and while the track panel is open. A plain G or H with Shift down returns unhandled.
    /// </summary>
    void OnSubtitleSyncKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        bool reset = sender.Modifiers.HasFlag(VirtualKeyModifiers.Shift);
        if (!reset && ShiftDown()) return;
        if (!PlaybackReady || _launch is { IsCheckMode: true } || MenuOwnsKeys) return;
        e.Handled = true;
        if (_panel.IsOpen) return;
        var key = sender.Key == VirtualKey.G ? "G" : "H";
        SubtitleSyncPress(reset ? SyncMove.Reset : key == "G" ? SyncMove.Earlier : SyncMove.Later, reset ? $"key Shift+{key}" : $"key {key}");
    }

    /// <summary>
    /// One step of the shown subtitle track's offset (keys, menu, driver; <paramref name="tag"/> is <c>key G</c>,
    /// <c>key H</c>, <c>key Shift+G</c>, <c>menu</c> or <c>script</c>). With subtitles off the notice reads "No subtitles" and
    /// nothing changes.
    /// </summary>
    internal void SubtitleSyncPress(SyncMove move, string tag)
    {
        if (_closed || _pipeline is not { } p || ShownSubtitleKey(p) is not { } key) return;
        ApplySubtitleOffset(key, _subtitleOffsets.Step(key, move), tag);
    }

    /// <summary>The driver's set: <paramref name="wanted"/> rounded to 100 ms and clamped to the track's bounds, then as a press.</summary>
    internal void SubtitleSyncSet(TimeSpan wanted, string tag)
    {
        if (_closed || _pipeline is not { } p || ShownSubtitleKey(p) is not { } key) return;
        ApplySubtitleOffset(key, _subtitleOffsets.Set(key, wanted), tag);
    }

    /// <summary>The shown track's offset key; null (with the notice and a line) when subtitles are off or it has none.</summary>
    string? ShownSubtitleKey(MediaPipeline p)
    {
        if (p.Selection.Subtitle is not { } shown)
        {
            _screen.ShowNotice(Notices.NoSubtitles);
            AppLog.Info("sync: subtitle keys ignored (subtitles off)");
            return null;
        }
        if (p.OffsetKeyOf(shown) is { } key) return key;
        AppLog.Warn($"sync: subtitle keys ignored (the track {shown.Label} has no offset key)");
        return null;
    }

    /// <summary>The shown track's wanted offset (0 with none, or with no offset key).</summary>
    TimeSpan ShownSubtitleOffset(MediaPipeline p) =>
        p.Selection.Subtitle is { } shown && p.OffsetKeyOf(shown) is { } key ? _subtitleOffsets.Wanted(key) : TimeSpan.Zero;

    /// <summary>The new wanted value (the book has it), the notice, the lines, then the settle.</summary>
    void ApplySubtitleOffset(string key, OffsetStep step, string tag)
    {
        bool isFile = SubtitleOffsetKey.IsFile(key);
        _subtitleUnsaved[key] = step.Value;
        _subtitleTags[key] = tag;
        _subtitleChanges.Changed(key);
        _screen.ShowNotice(Notices.SubtitleOffset(step, isFile));
        AppLog.Info($"sync: subtitle offset {SyncText.SignedMs(step.Value)} ms wanted ({tag}), track {key}");
        if (step.AtLimit && !isFile && step.Value == SyncOffsets.SubtitleBuiltInEarliest)
            AppLog.Info("sync: subtitle offset at the built-in limit (-1000 ms)");
        _settle.Changed();
    }

    /// <summary>
    /// The settle's subtitle step: every unapplied track of the pipeline is re-timed to its wanted value (whichever track is
    /// shown by now), then marked applied. Each change of this session is saved in the resume entry by the re-time's worker
    /// once the run is done, through a permit taken now: a newer press on the track or a flush stales it, so an older run
    /// never saves over a newer value (fix round 1). With no resume key (yet) it is kept for the session, logged once per
    /// item. With no pipeline (the error card) the values stay unapplied, and the next open re-times them.
    /// </summary>
    void ApplySubtitleChanges()
    {
        if (_pipeline is not { } p) return;
        var tracker = _resume;
        var unsaved = _subtitleUnsaved;
        var syncChanges = _subtitleChanges;
        bool changes = false;
        foreach (var trackKey in _subtitleOffsets.Unapplied)
        {
            if (p.StreamOfOffsetKey(trackKey) is not { } stream) continue;
            var value = _subtitleOffsets.Wanted(trackKey);
            bool changed = unsaved.TryGetValue(trackKey, out var pending) && pending == value;
            changes |= changed;
            var permit = syncChanges.Permit(trackKey, value);
            Action<RetimeRun>? save = changed && tracker is not null
                ? run =>
                {
                    // On the worker, once the run is done (a superseded run's newer one saves; a closed one's is saved at
                    // the flush). The key is read now: one that arrived during the run is used.
                    if (run.Done && tracker.Key is { } key) SaveSubtitleOffsets(key, unsaved, syncChanges, [permit]);
                }
                : null;
            p.Retime(stream, value, _subtitleTags.GetValueOrDefault(trackKey, "stored"), save);
            _subtitleOffsets.MarkApplied(trackKey, value);
        }
        if (changes && tracker?.Key is null && !_subtitleNoKeyLogged)
        {
            _subtitleNoKeyLogged = true;
            AppLog.Info(ScriptedRun
                ? "sync: subtitle offsets kept for this session (a scripted run reads and writes no store)"
                : "sync: subtitle offsets kept for this session (no resume key)");
        }
    }

    /// <summary>
    /// Saves subtitle offsets under <paramref name="key"/> (any thread; the store is thread-safe and never throws), each
    /// logged, through its permit: one a newer press on its track or a flush has made stale saves nothing (that press's
    /// settle, or the flush, saves the newer value). Then clears the saved ones from <paramref name="unsaved"/> on the UI
    /// thread (the item's map, unless a newer press changed a value meanwhile).
    /// </summary>
    void SaveSubtitleOffsets(ResumeKey key, Dictionary<string, TimeSpan> unsaved, SubtitleSyncChanges changes,
        IReadOnlyList<SubtitleSavePermit> permits)
    {
        var saved = new List<SubtitleSavePermit>(permits.Count);
        foreach (var permit in permits)
        {
            if (changes.TrySave(permit, (track, value) => SaveSubtitleOffset(key, track, value))) saved.Add(permit);
            else AppLog.Info($"sync: subtitle offset {SyncText.SignedMs(permit.Value)} ms not saved, track {permit.Track} (a newer change or a flush saves)");
        }
        if (saved.Count == 0) return;
        _ui.TryEnqueue(() =>
        {
            foreach (var permit in saved)
                if (unsaved.TryGetValue(permit.Track, out var now) && now == permit.Value) unsaved.Remove(permit.Track);
        });
    }

    /// <summary>
    /// The close, a replace or a Retry (pre-flight F7): a subtitle change still settling, or settled with its save not yet
    /// run, is not lost. A queued settle step does nothing for it any more, and every unsaved change is saved now under
    /// <paramref name="tracker"/>'s key (the item's; read before a replace swaps the tracker). With no key: a scripted run or
    /// a check mode saves nothing; a Retry keeps them for a late key; the close and a replace drop them. Call it after the
    /// settle is flushed (<see cref="FlushAudioSync"/>). Every save permit taken before is stale from here on
    /// (<see cref="SubtitleSyncChanges.Flushed"/>, which waits for a save in progress): a re-time run that ends later never
    /// saves over what this saves (fix round 1).
    /// </summary>
    void FlushSubtitleSync(string why, ResumeTracker? tracker)
    {
        bool settling = _subtitleChanges.ChangedSinceSettle;
        _subtitleChanges.Flushed();
        if (_subtitleUnsaved.Count == 0) return;
        if (tracker?.Key is not { } key)
        {
            if (why != "retry") _subtitleUnsaved.Clear();
            return;
        }
        AppLog.Info($"sync: subtitle offset changes flushed at the {why}{(settling ? " (they were still settling)" : "")}");
        foreach (var (track, value) in _subtitleUnsaved) SaveSubtitleOffset(key, track, value);
        _subtitleUnsaved.Clear();
    }

    /// <summary>One track's offset into the resume entry, logged (any thread). Never throws.</summary>
    void SaveSubtitleOffset(ResumeKey key, string track, TimeSpan value)
    {
        try
        {
            _services.Resume.SetSubtitleOffset(key, track, value);
            AppLog.Info($"sync: subtitle offset {SyncText.SignedMs(value)} ms saved, track {track}");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"sync: subtitle offset save failed, track {track}: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>A replace: the new item starts with no subtitle offsets of its own (its first open loads them).</summary>
    void ResetSubtitleSync()
    {
        _subtitleOffsets = new SubtitleOffsetBook();
        _subtitleUnsaved = new Dictionary<string, TimeSpan>(StringComparer.Ordinal);
        _subtitleTags.Clear();
        _subtitleChanges = new SubtitleSyncChanges();
        _subtitleNoKeyLogged = false;
        _cueLeadAt = null;
    }

    /// <summary>
    /// A new pipeline has attached (UI thread, before the player gets its item: pre-flight F23). Nothing on it is re-timed
    /// yet (<see cref="SubtitleOffsetBook.Reopened"/>). A first open with its key known loads the entry's
    /// <paramref name="stored"/> offsets; a Retry keeps the window's book (carried). Then every unapplied track of the
    /// pipeline is re-timed once (<c>stored</c>), and nothing is saved.
    /// </summary>
    void ApplySubtitleOffsetsAtOpen(MediaPipeline p, IReadOnlyDictionary<string, TimeSpan>? stored)
    {
        _subtitleOffsets.Reopened();
        if (stored is { Count: > 0 })
        {
            _subtitleOffsets.Load(stored);
            AppLog.Info($"sync: subtitle offsets read: {string.Join(", ", stored.Select(e => $"{e.Key} {SyncText.SignedMs(e.Value)} ms"))}");
        }
        RetimeUnapplied(p, except: null);
    }

    /// <summary>Re-times each unapplied track of <paramref name="p"/> (but <paramref name="except"/>'s keys) to its wanted value, as <c>stored</c>.</summary>
    void RetimeUnapplied(MediaPipeline p, IReadOnlyDictionary<string, TimeSpan>? except)
    {
        foreach (var trackKey in _subtitleOffsets.Unapplied)
        {
            if (except?.ContainsKey(trackKey) == true || p.StreamOfOffsetKey(trackKey) is not { } stream) continue;
            var value = _subtitleOffsets.Wanted(trackKey);
            p.Retime(stream, value, "stored");
            _subtitleOffsets.MarkApplied(trackKey, value);
        }
    }

    /// <summary>
    /// The resume key arrived late (UI thread; <paramref name="stored"/> was read on the worker, whether or not a jump
    /// follows): the tracks changed this session keep their values, which are saved under the key now; every other track
    /// takes its stored value and is re-timed (<c>stored</c>). Nothing once a replace has made the item another one's.
    /// </summary>
    void MergeLateSubtitleOffsets(ResumeTracker tracker, ResumeKey key, IReadOnlyDictionary<string, TimeSpan> stored)
    {
        if (_closed || !ReferenceEquals(_resume, tracker)) return;
        var changed = _subtitleOffsets.MergeLate(stored);
        if (stored.Count > 0 || changed.Count > 0)
            AppLog.Info($"sync: subtitle offsets for the late key: {stored.Count} stored, {changed.Count} changed this session (kept, saved)");
        if (changed.Count > 0)
        {
            var unsaved = _subtitleUnsaved;
            var syncChanges = _subtitleChanges;
            var permits = changed.Select(e => syncChanges.Permit(e.Key, e.Value)).ToList();
            _ = Task.Run(() => SaveSubtitleOffsets(key, unsaved, syncChanges, permits));
        }
        if (_pipeline is { } p) RetimeUnapplied(p, except: changed);
    }

    /// <summary>
    /// The cue lead (<c>--log</c>, a detail line; spec F): on the bar's timeline tick while playing, at the first tick and
    /// then every 10 s of playback, how far the latest subtitle packet read is ahead of playback. None while nothing was
    /// read since the last seek (or the item has no subtitle stream).
    /// </summary>
    void LogCueLead()
    {
        if (!AppLog.Detailed || _closed || _pipeline is not { } p || p.Source.SinkReadPosition is not { } read) return;
        TimeSpan position;
        try
        {
            var session = _player.PlaybackSession;
            if (session.PlaybackState != MediaPlaybackState.Playing) return;
            position = session.Position;
        }
        catch (Exception)
        {
            return; // the bar logs a failing position read
        }
        if (_cueLeadAt is { } last && ReferenceEquals(last.Pipeline, p) && position >= last.Position
            && position - last.Position < TimeSpan.FromSeconds(10))
            return;
        _cueLeadAt = (p, position);
        AppLog.Detail(string.Create(CultureInfo.InvariantCulture,
            $"sync: cue lead {(read - position).TotalSeconds:0.0} s (sink read position \u2212 playback position)"));
    }
}
