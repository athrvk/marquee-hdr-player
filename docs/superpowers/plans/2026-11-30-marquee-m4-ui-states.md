# Marquee M4: UI States Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans
> to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Every state of the playback screen looks and behaves the way Netflix and Apple's TV app do: a bottom bar on mouse move,
paused / finished / error cards, a Retry that rebuilds the stream, track keys (`A` / `S` / `C`), and scrubbing. Dolby Vision stays on
throughout.

**Architecture:**
- The rules live in UI-free Core types, tested with `FakeTimeProvider`:
  - `ScreenModel`: what is on screen;
  - `CardModel` and `Notices`: the text;
  - `TrackCycle` / `AudioCycle`: what the track keys pick;
  - `SkipCoalescer`: where seeks go, now with scrubs.
- The app's views only render a `ScreenState`. `MainWindow` routes inputs into the models and acts on their answers.
- Two engine changes: a pending seek can be **retargeted** before its start is known, and a failed non-interrupt seek **recovers** at
  the old position instead of ending playback.

**Tech Stack:** .NET 10, WinUI 3 (Windows App SDK 1.8), Media Foundation `MediaStreamSource` and `MediaPlaybackItem`, FFmpeg 8 via
FFmpeg.AutoGen, and xUnit with `FakeTimeProvider`.

**Spec:**
- M4 design (approved): `docs/superpowers/specs/2026-11-30-marquee-m4-ui-states-design.md`. Read its "Owner rulings" first.
- Binding design: `docs/superpowers/specs/2026-11-29-marquee-playback-design.md` ("UI (intermission design)", "Keys"). The M4
  design's owner rulings override it on keys, the bottom bar and the skip steps. Elsewhere the binding design wins.

## Global Constraints

- **The repo's rules** (`AGENTS.md`) bind every task, especially:
  - the engine invariants (threads, interrupt protocol, generations, 0-based timeline, starvation);
  - **no timing-sensitive tests (HARD RULE)**. Every timed rule takes an injected `TimeProvider`, and tests drive it with
    `FakeTimeProvider`. "Promptly" is proven causally. Waits get a hang guard of ≥ 30 s that is never what's measured.
- **Commits:**
  - Work on branch `m4-ui-states`, with local commits per task.
  - No `Co-Authored-By` or AI-attribution lines, ever.
  - Never push. Run the repo-hygiene check (`.claude/skills/repo-hygiene`) before committing.
- **.NET SDK:** use the .NET 10 SDK's `dotnet.exe` by its full path if the one on PATH has no SDK (see AGENTS.md).
  - Build: `dotnet build Marquee.sln -c Debug`, with 0 warnings.
  - Test: `dotnet test tests/Marquee.Core.Tests -c Debug`.
- **Test runs:**
  - A task passes only with **0 skipped**.
  - Never run two test runs at once.
- **Display safety:**
  - Never toggle Windows HDR.
  - Unattended app launches use SDR clips only (`.claude/skills/run-marquee`).
  - No implementer runs `--overlay-check` or `--volume-check` on DV. Those checks are the owner's.
- **Timing values (exact):**
  - the bar and cursor hide after **2 s** still, with a **200 ms** fade;
  - the notice line lasts **1.5 s**;
  - a player-only error waits **1 s** for a source error before it shows;
  - **← = −5 s, → = +10 s**;
  - volume steps are **5%**.
- **Copy (exact):**
  - `PAUSED`, `Finished`, `Watch again`, `Close`, `Retry`;
  - chips `DOLBY VISION`, `HDR10`, `HLG`, `ATMOS`, `7.1`, `5.1`, `STEREO`, and the language chip `EN`, `EN · CC` or `CC`;
  - notices `Audio · <label>`, `Audio · <label> (only track)`, `Subtitles · <label>`, `Subtitles · Off`, `No subtitles`,
    `Volume 60%`, `Muted`;
  - the remaining time uses U+2212 (`−1:08:31`).
- **Look:**
  - the type is the M1 overlay check's (14 px semi-bold caption, white no brighter than SDR reference white);
  - the dim layer is 45% black (`0x73`);
  - the bottom bar is a soft dark gradient with no solid band;
  - the progress line is about 3 px, and 6 px under the pointer;
  - the bar's only button is the Segoe Fluent Icons subtitles glyph.
- **No title text** on any card before M5 (owner: "my picks"). Nothing is guessed from file names.

## Review Focus

1. **Unknown duration** (a non-seekable stream, `NaturalDuration` 0). The bar shows the current time only: no remaining or total, no
   filled line, and no scrubbing. ←/→ and scrubs do nothing. Pinned in Task 1 (`CardModel` returns null) and Task 10 (`Scrub` with
   duration 0).
2. **An Atmos track whose objects aren't played** (TrueHD Atmos, or E-AC-3 JOC without Dolby's decoder, both decoded to PCM). The chip
   says the channels, never `ATMOS`. Pinned in Task 1.
3. **Keys or clicks before the media opens, after teardown, or with no tracks.** Nothing happens, nothing throws, and at most a notice
   shows. Pinned in Task 6 (`TrackCycle` with empty lists) and Task 5 (guards).
4. **An error while paused, at the end, or with the panel open.** The error card wins, the bar hides, and the panel stays above.
   Pinned in Task 2 (precedence tests).
5. **Track keys and scrubs during a stalled seek or an audio switch.** `A` queues, and a scrub queues or retargets. Nothing overlaps,
   and nothing lands on a stale target. Pinned in Task 6 (`AudioCycle`) and Task 10 (`Scrub`, `OnLanded(target)`).

---

### Task 1: Card text, times and notices (Core)

**Files:**
- Create: `src/Marquee.Core/Screen/CardModel.cs`, `src/Marquee.Core/Screen/Notices.cs`
- Test: `tests/Marquee.Core.Tests/Screen/CardModelTests.cs`, `tests/Marquee.Core.Tests/Screen/NoticesTests.cs`

**Interfaces:**
- Consumes: `StreamInfo` (`ColorTransfer`, `Dovi`), `DolbyVisionSupport.PresentsAsDolbyVision(DoviConfig?, bool)`, `AudioTrack`,
  `SubtitleTrack`, `LanguageTag.Primary(string?)`.
- Produces (namespace `Marquee.Core.Screen`):
  - `public sealed record Chip(string Text, bool OpensPanel);`
  - `public static class CardModel`:
    - `IReadOnlyList<Chip> Chips(StreamInfo? video, bool dolbyVisionInstalled, AudioTrack? audio, SubtitleTrack? subtitle)`;
    - `string Elapsed(TimeSpan position, TimeSpan total)`;
    - `string? Remaining(TimeSpan position, TimeSpan total)`;
    - `string? Total(TimeSpan total)`.
  - `public static class Notices`:
    - `string Audio(AudioTrack track, bool onlyTrack)`;
    - `string Subtitles(SubtitleTrack? track)`;
    - `const string NoSubtitles = "No subtitles"`;
    - `string Volume(double volume)` (0..1, rounded to a whole percent);
    - `const string Muted = "Muted"`.

- [ ] **Step 1: Write the failing tests**
  - **Chips, in this order:** picture, audio, language. A part that has nothing to show is left out.
    - **Picture:** `DOLBY VISION` when `PresentsAsDolbyVision(video.Dovi, installed)`; `HDR10` for transfer 16; `HLG` for 18; else
      none.
      - Test DV 8.1 installed → `DOLBY VISION`.
      - Test DV 8.1 not installed with PQ → `HDR10`.
      - Test DV 7 with PQ → `HDR10`.
      - Test SDR → no picture chip.
    - **Audio:** `ATMOS` only when `audio.PlaysObjects`, else by channels: 8 → `7.1`, 6 → `5.1`, ≤ 2 → `STEREO`, others none.
      - Test `IsAtmos: true, PlaysObjects: false, Channels: 8` → `7.1` (Review Focus 2).
    - **Language:** `LanguageTag.Primary(audio.Language)` upper-cased, plus ` · CC` when a subtitle is on, and only that chip has
      `OpensPanel: true`.
      - Untagged audio with subtitles on → `CC`.
      - Untagged audio with subtitles off → no language chip.
  - **Times:** whole seconds, truncated. `h:mm:ss` when `total` ≥ 1 h, else `m:ss`. Both labels use the format chosen by `total`.
    - `Elapsed(42:10.9, 1:50:41)` = `0:42:10`.
    - `Remaining(42:10.9, 1:50:41)` = `−1:08:31` (remaining = floor(total) − floor(position)).
    - `Remaining(0:00.4, 0:10)` = `−0:10`.
    - `Total(1:50:41)` = `1:50:41`.
    - `Elapsed(0:05, 8:31)` = `0:05`.
    - `Remaining` and `Total` are null when `total` ≤ 0 (Review Focus 1). Then `Elapsed` uses `m:ss` below 1 h, else `h:mm:ss`, by
      position.
  - **Notices:**
    - `Audio(track "English · Dolby Atmos", false)` = `Audio · English · Dolby Atmos`, with suffix ` (only track)` when only.
    - `Subtitles(null)` = `Subtitles · Off`.
    - `Volume(0.6)` = `Volume 60%`.
    - `Volume(0.025)` = `Volume 3%` (away-from-zero rounding).
- [ ] **Step 2:** Run `dotnet test tests/Marquee.Core.Tests -c Debug --filter "FullyQualifiedName~Screen"`. Expected: FAIL (types
  missing).
- [ ] **Step 3:** Implement `CardModel` and `Notices` as above. They are pure static functions.
- [ ] **Step 4:** Run the same filter. Expected: PASS. Then run the full suite: 0 failed, 0 skipped.
- [ ] **Step 5:** Commit `M4: card chips, times and notices`.

### Task 2: ScreenModel (Core)

**Files:**
- Create: `src/Marquee.Core/Screen/ScreenModel.cs`
- Test: `tests/Marquee.Core.Tests/Screen/ScreenModelTests.cs`

**Interfaces:**
- Produces (namespace `Marquee.Core.Screen`):
  - `public enum Card { None, Paused, Finished, Error }`
  - `public sealed record ScreenState(Card Card, bool Dim, bool BarVisible, bool CursorVisible, bool BufferingLine, string? Notice, string? ErrorMessage);`
  - `public enum TapResult { None, TogglePlay, ClosePanel }`
  - `public sealed record DoubleTapResult(bool ToggleFullscreen, bool UndoPlayToggle);`
  - `public sealed class ScreenModel(TimeProvider clock) : IDisposable`:
    - constants `IdleHide = 2 s`, `NoticeLife = 1.5 s`, `PlayerErrorDelay = 1 s`;
    - `ScreenState State { get; }`, and `event Action? Changed` (raised outside the lock, only when `State` changes);
    - inputs:
      - `SetPaused(bool)`, `SetBufferingLine(bool)`;
      - `OnEnded()`, `OnPlaying()`;
      - `OnSourceError(string message)`, `OnPlayerError(string message)`, `ClearError()`;
      - `PointerMoved()`, `SetPointerOverBar(bool)`, `SetPanelOpen(bool)`;
      - `ShowNotice(string text)`;
      - `TapResult Tap()`, `DoubleTapResult DoubleTap()`.
  - Thread-safe the way `PlaybackStatus` is: one lock, timers from `clock.CreateTimer`, and an epoch so stale timer callbacks do
    nothing.

- [ ] **Step 1: Write the failing tests** (all on `FakeTimeProvider`; advance it, never sleep):
  - **Precedence:**
    - Card = Error > Finished > Paused > None.
    - `Dim` is true for Paused, Finished and Error.
    - `BufferingLine` shows only when `SetBufferingLine(true)` and Card is None.
    - `Error_while_paused_shows_the_error_card_and_hides_the_bar`: Review Focus 4.
    - `Error_after_the_end_wins_over_finished`.
  - **Finished:**
    - `OnEnded` → Finished.
    - It stays through `SetPaused(false)`, and only `OnPlaying()` clears it (Watch again keeps the card until Playing).
  - **Bar and cursor:**
    - Hidden at start.
    - `PointerMoved` shows both.
    - Advancing 1.999 s keeps them; advancing to 2 s hides both.
    - A move at 1.5 s restarts the 2 s.
    - The bar stays while paused, while `SetPointerOverBar(true)`, and while `SetPanelOpen(true)`.
    - In Finished and Error the bar is hidden and the cursor stays visible. While Paused the cursor stays visible.
  - **Notice:**
    - `ShowNotice("Volume 60%")` shows it.
    - It's gone at 1.5 s.
    - A second notice at 1 s replaces it, and lives a full 1.5 s from then.
  - **Errors:**
    - `OnSourceError("Stream stopped responding")` shows at once.
    - `OnPlayerError("Playback failed")` shows only after 1 s.
    - A source error within that second replaces it, so the player text never appears (it fixes the "Playback failed" flash).
    - A source error that is already showing is not replaced by a later player error.
    - `ClearError()` returns to the state underneath and cancels a pending player error.
  - **Clicks:**
    - With the panel open, `Tap()` → ClosePanel.
    - With Finished or Error, `Tap()` → None.
    - Otherwise `Tap()` → TogglePlay.
    - `DoubleTap()` after a toggling tap → `(true, true)`, and a second `DoubleTap()` → `(true, false)`.
    - `DoubleTap()` after a ClosePanel tap → `(true, false)`.
  - **Changed:** raised once per real change, and not for an input that changes nothing.
- [ ] **Step 2:** Run the `~ScreenModelTests` filter. Expected: FAIL.
- [ ] **Step 3:** Implement `ScreenModel`. Bar visible = (pointer active, or paused, or over the bar, or panel open) and Card is not
  Finished or Error. Cursor visible = pointer active, or Card is not None.
- [ ] **Step 4:** Run the filter, then the full suite. Expected: PASS, 0 skipped.
- [ ] **Step 5:** Commit `M4: screen model`.

### Task 3: The views, the overlay-check phases and `--volume-check`

**Files:**
- Create in `src/Marquee.App/`:
  - `BottomBar.cs`: gradient, line, times, panel button, and scrub hover with time label (visual only here);
  - `IntermissionCard.cs`: dim plus the top-left card, in Paused, Finished and Error variants;
  - `NoticeLine.cs`;
  - `VolumeCheck.cs`.
- Modify:
  - `src/Marquee.App/OverlayCheck.cs` (the phases);
  - `src/Marquee.Core/LaunchArgs.cs`, plus `tests/Marquee.Core.Tests/App/LaunchArgsTests.cs` (`--volume-check`);
  - `src/Marquee.App/MainWindow.xaml.cs` (start the check mode only).

**Interfaces:**
- Consumes: `Chip`, `CardModel`, `Notices` (Task 1); `ScreenState`, `Card` (Task 2).
- Produces (app, UI thread only):
  - `BottomBar(Grid root)`:
    - `Show(bool visible)` (200 ms fade);
    - `SetTimes(string elapsed, string? right, double fraction)`, where a null `right` and a `NaN` fraction mean an unknown
      duration;
    - `SetScrubPreview(double? fraction, string? label)`;
    - events `PanelButtonClicked`, `RightTimeClicked`, `ScrubHover(double? fraction)`, `ScrubCommit(double fraction)` (raised from
      Task 10 on);
    - `double Height` (for the subtitle offset).
  - `IntermissionCard(Grid root)`:
    - `ShowPaused(IReadOnlyList<Chip> chips)`, `ShowFinished()`, `ShowError(string message)`, `Hide()`;
    - events `ChipClicked`, `WatchAgainClicked`, `RetryClicked`, `CloseClicked`.
  - `NoticeLine(Grid root)`: `Show(string? text, bool belowCard)`.
  - `LaunchArgs` gains `bool VolumeCheck = false`, parsed from `--volume-check`, and named in the usage text.

- [ ] **Step 1:** Write a failing test, `LaunchArgsTests.Parses_volume_check`, and run it. Expected: FAIL.
- [ ] **Step 2:** Add `VolumeCheck` to `LaunchArgs`, and make it pass.
- [ ] **Step 3:** Build the three views to the design's sketch ("The screen") and the Look constraints.
  - Z-order, from the bottom: card dim, buffering line, subtitle line, notice line, bar, card text and buttons, panel (z 100).
  - The bar and the card's buttons are hit-testable; the dim and the notice are not.
- [ ] **Step 4:** Rework `OverlayCheck` phases, 10 s each, using the **real view classes** with sample data:
  1. none;
  2. buffering line;
  3. subtitle line;
  4. bottom bar (times `0:42:10` and `−1:08:31`, 38% filled);
  5. bar while scrubbing (6 px line, label `1:02:30`);
  6. notice line `Audio · English · Dolby Atmos`;
  7. paused (dim, `PAUSED`, chips `DOLBY VISION` `ATMOS` `EN · CC`, bar);
  8. finished;
  9. error `Stream stopped responding`.

  Keep the M1 behaviour: pause during the paused phase, and log each phase name.
- [ ] **Step 5:** Add `VolumeCheck`.
  - With `--volume-check`, after MediaOpened, it cycles 6 s phases: `100%`, `40%`, `100%`, `muted`, `unmuted`. It sets
    `MediaPlayer.Volume` and `IsMuted`, and logs and titles each phase like `OverlayCheck`.
  - It also logs each audio track's route (compressed or PCM) at open, adding that log line in `MarqueeSource` if none exists.
- [ ] **Step 6:** Build with 0 warnings and run the full suite.
  - Launch once on an SDR clip with `--overlay-check --log` (run-marquee skill).
  - Read the log for all 9 phase lines, close cleanly, and delete the clip and the log.
- [ ] **Step 7:** Commit `M4: views, overlay-check phases and volume check`.

### Task 4: OWNER GATE: overlay check over DV and volume by ear

Not an implementer task. The controller stops here and asks the owner (acceptance-checks skill).
- `--overlay-check` on a DV stream. Pass: DV stays on in all 9 phases, and the text is comfortable.
- `--volume-check` on an E-AC-3 Atmos stream (the compressed route), then on a file whose log shows a PCM route. Pass: the volume
  drops at 40%, and mute silences, on both routes.
- Record the results in `docs/m4-acceptance.md`.
- **If DV drops:** stop. Bring it to the owner (binding spec).
- **If the compressed route ignores volume:** Task 5 adds `EndpointVolume` (below). Otherwise `PlayerVolume` alone.

### Task 5: Screen wiring, keys, volume and Finished (app)

**Files:**
- Create:
  - `src/Marquee.App/ScreenView.cs`: applies a `ScreenState` to the views and the cursor;
  - `src/Marquee.App/VolumeControl.cs`.
- Modify:
  - `src/Marquee.App/MainWindow.xaml` and `MainWindow.xaml.cs`;
  - `src/Marquee.App/SubtitleOverlay.cs` (`SetBottomOffset(double)`);
  - `src/Marquee.Core/Playback/SkipCoalescer.cs` (steps).
- Test: `tests/Marquee.Core.Tests/Playback/SkipAndErrorTests.cs` (or the coalescer's existing test file).

**Interfaces:**
- Consumes: Tasks 1–3.
- Produces:
  - `SkipCoalescer.BackStep = 5 s` and `ForwardStep = 10 s`, replacing `Step`.
  - `interface IVolumeControl { double Volume { get; set; } bool IsMuted { get; set; } }`, with `PlayerVolume(MediaPlayer)`
    always. Add `EndpointVolume` (the default render endpoint's `IAudioEndpointVolume`) only if Task 4 failed on the compressed
    route.
  - `MainWindow.SeekTo(TimeSpan target)`: the one absolute-seek path, used by Watch again now and by scrubs in Task 10. Until Task 10
    it sets `PlaybackSession.Position` when the coalescer is idle, and otherwise does nothing (logged).

- [ ] **Step 1:** Write a failing coalescer test, `Back_is_5_s_and_forward_is_10_s`, using the existing clamp tests' pattern, and
  run it. Expected: FAIL.
- [ ] **Step 2:** Split `Step`, wire ← to `-BackStep` and → to `ForwardStep`, and make the test pass.
- [ ] **Step 3:** One `ScreenModel` (`TimeProvider.System`) in `MainWindow`, rendered by `ScreenView` on the UI thread.
  - **Inputs:**
    - `PlaybackStateChanged` → `SetPaused`, and `OnPlaying` on Playing;
    - `PlaybackStatus.Changed` → `SetBufferingLine(ShowBuffering)`, and `OnSourceError` when `Error` is set;
    - `MediaEnded` → `OnEnded`;
    - `MediaFailed` → `OnPlayerError("Playback failed")`;
    - `Root.PointerMoved` → `PointerMoved`;
    - bar `PointerEntered` and `PointerExited` → `SetPointerOverBar`;
    - panel open and close → `SetPanelOpen`.
  - **Remove** `ErrorText` and `ShowError`'s direct path. Errors reach the screen only through `ScreenModel`. The window title still
    gets the message.
  - **Cursor:** hide it over the window only. Use a `Grid` subclass setting `ProtectedCursor`; a global `ShowCursor` counter is
    not allowed.
  - **Subtitles** move up by the bar's height while it's visible.
  - **Times:** refresh every 250 ms while the bar is visible. Show `_skips.Queued ?? _skips.InFlight ?? session.Position`, so a
    pending seek shows its target. `RightTimeClicked` toggles remaining and total for this playback.
  - **Paused card:** chips from `CardModel.Chips` with the current selection. A chip with `OpensPanel` opens the panel, and so does
    the bar's button.
- [ ] **Step 4: Clicks and keys** (`MainWindow.xaml` accelerators; every handler is a no-op before the source opens and after
  `_closed`, as `OnPlayPause` is):
  - **`Player.Tapped`** → `Tap()`:
    - TogglePlay → the Space path;
    - ClosePanel → close it.
  - **`Player.DoubleTapped`** → `DoubleTap()`: toggle full screen, then toggle play again when `UndoPlayToggle`.
  - **F** toggles full screen.
  - **Esc** closes the panel, else leaves full screen if in it, else nothing.
  - **T** toggles the panel. `A` no longer opens it.
  - **M** toggles mute.
  - **↑ / ↓** move in the panel when it's open, else volume ±5% (clamped 0–100%). They unmute and show `Notices.Volume`.
    - M shows `Notices.Muted`, or the volume when unmuting.
  - **Enter** picks in the panel. When the Finished card is up, Enter and Space pick Watch again.
- [ ] **Step 5: Finished.**
  - Watch again → `SeekTo(0)`, then `Play()`. The card stays until Playing (`ScreenModel` already holds it).
  - Close → `Close()`.
- [ ] **Step 6:** Build with 0 warnings and run the full suite (0 skipped).
  - Smoke-run on an SDR clip with `--log`: pause, unpause, F, Esc, ←, →, M, ↑, T.
  - Read the log, close cleanly, and delete the clip and the log.
- [ ] **Step 7:** Commit `M4: bottom bar, cards, clicks, keys and volume`.

### Task 6: Track keys `A`, `S`, `C`

**Files:**
- Create: `src/Marquee.Core/Tracks/TrackCycle.cs`
- Modify:
  - `src/Marquee.Core/Tracks/TrackSelection.cs` (`LastSubtitle`);
  - `src/Marquee.App/MainWindow.xaml`, `MainWindow.xaml.cs`.
- Test: `tests/Marquee.Core.Tests/Tracks/TrackCycleTests.cs`, `TrackSelectionTests.cs`

**Interfaces:**
- Consumes: `TrackCatalog`, `TrackSelection`, `PanelModel` order (the catalog's list order), `Notices`.
- Produces:
  - `TrackSelection.LastSubtitle`: the last non-null `Subtitle`, from the rule or a pick.
  - `public static class TrackCycle`:
    - `AudioTrack? NextAudio(IReadOnlyList<AudioTrack> tracks, AudioTrack? current)`: the next one, wrapping; with one track it
      returns that track, and with none, null.
    - `SubtitleTrack? NextSubtitle(IReadOnlyList<SubtitleTrack> tracks, SubtitleTrack? current)`: the tracks in order, then Off
      (null), then the first again. With no tracks it returns null.
    - `SubtitleTrack? ToggleCaptions(IReadOnlyList<SubtitleTrack> tracks, SubtitleTrack? current, SubtitleTrack? last)`: on → null;
      off → `last ?? tracks[0]`; null when there are no tracks.
  - `public sealed class AudioCycle` (UI thread only):
    - `AudioTrack? Pending { get; }`;
    - `AudioPress Press(IReadOnlyList<AudioTrack> tracks, AudioTrack? selected, bool canSwitchNow)`, with
      `record AudioPress(AudioTrack? Target, bool ApplyNow)`. The target is the next after `Pending ?? selected`. When it can't
      switch now, it becomes `Pending`.
    - `AudioTrack? TakePending(AudioTrack? selected)`: returns `Pending` unless it equals `selected`, and clears it.

- [ ] **Step 1: Write the failing tests.**
  - The `TrackCycle` cases above, including empty lists (Review Focus 3).
  - `C` after the rule had picked English → off, then English again.
  - `LastSubtitle` survives `PickSubtitle(null)`.
  - **AudioCycle:**
    - Three presses during a switch on tracks [E, F, G] with E selected → Pending G, `ApplyNow` false each time.
    - `TakePending(F)` → G.
    - A press when `canSwitchNow` → `ApplyNow` true, and `Pending` stays null.
- [ ] **Step 2:** Run the filter. Expected: FAIL. Then implement, and run it again. Expected: PASS.
- [ ] **Step 3: Wire the keys.**
  - **`A`** shows `Notices.Audio(target, onlyTrack: tracks.Count == 1)`.
    - `ApplyNow` → the panel's `PickAudio` path.
    - Otherwise it waits: `TakePending` runs in `OnAudioSwitched`, in `OnAudioSwitchHoldEnded`, and at the first Playing.
    - `canSwitchNow` = `CanSwitchAudio`.
  - **`S`** → `selection.PickSubtitle(next)`, `router.Show`, and `Notices.Subtitles`.
  - **`C`** does the same with `ToggleCaptions`. With no tracks, both show `NoSubtitles`.
  - An open panel refreshes its ticks.
  - The keys are ignored in overlay-check mode, as the panel's subtitle picks are.
- [ ] **Step 4:** Build, run the full suite, and smoke-run on a generated SDR clip with two audio tracks and two subtitle tracks
  (`SyntheticClips` has a multi-track builder). Read the log for the picks.
- [ ] **Step 5:** Commit `M4: A / S / C track keys`.

### Task 7: Error card and Retry

**Files:**
- Modify:
  - `src/Marquee.Core/Playback/PlaybackStatus.cs` (`Reset()`);
  - `src/Marquee.Core/Playback/ErrorMessages.cs` (`ForOpen(Exception)`);
  - `src/Marquee.Core/Playback/MarqueeSource.cs` (`Open(..., int? preferredAudioStream)`);
  - `src/Marquee.Core/Tracks/TrackSelection.cs` (restore);
  - `src/Marquee.App/MainWindow.xaml.cs`.
- Create: `src/Marquee.App/MediaPipeline.cs`. This is the per-source state `MainWindow` holds today: source, item, cue tracks and
  handler, router, selection, subscriptions, `Open` / `Dispose`.
- Test: `PlaybackStatusTests.cs`, `SkipAndErrorTests.cs`, `TrackOpenTests.cs`, `TrackSelectionTests.cs`, `MarqueeSourceTests.cs`

**Interfaces:**
- Produces:
  - `PlaybackStatus.Reset()` clears the failure, the error and starvation, and cancels the timer.
  - `ErrorMessages.ForOpen(Exception ex)`:
    - `UnsupportedMediaException` → its message;
    - `SourceFailedException` → `From(ex.Message)`;
    - anything else → `Unexpected`.

    It never returns a type name.
  - `MarqueeSource.Open(IByteSource, PlaybackEnvironment, int? preferredAudioStream)` puts that stream first among the playable
    tracks (so it's `SelectedAudio`) when it's playable, else it ranks as before. The existing overloads keep working.
  - `TrackSelection(TrackCatalog, string userLanguage, AudioTrack? audio, SubtitleTrack? subtitle, bool subtitleExplicit)` restores
    a carried choice. Its tracks are matched by stream index against the new catalog, and fall back to the rule when missing.

- [ ] **Step 1: Write the failing tests.**
  - `Reset_after_a_failure_clears_the_error_and_shows_buffering_again_after_1_s_of_starvation` (FakeTimeProvider).
  - `ForOpen_never_shows_a_type_name`.
  - `Open_with_a_preferred_audio_stream_selects_it` (a two-audio synthetic clip, ranked order reversed).
  - `Restored_selection_keeps_an_explicit_off`.
  - `Playback_from_a_start_time_begins_at_the_keyframe_at_or_before_it`. Build the item with
    `new MediaPlaybackItem(media, start)` on a seekable clip; the first served video sample is a keyframe ≤ start, within one GOP.
    If Media Foundation doesn't send that start in the first Starting request, record that in the report. Then the app sets
    `Position` after MediaOpened instead, and the test covers that path.
- [ ] **Step 2:** Run the tests (FAIL), implement the Core parts, and run them again (PASS).
- [ ] **Step 3:** Extract `MediaPipeline` from `MainWindow`, with no behaviour change, and run the suite.
- [ ] **Step 4: Retry.** The error card's Retry, or Enter or Space while it shows *(planning call, mirroring Finished)*, does this:
  1. Capture the start: `_skips.Queued ?? _skips.InFlight ?? session.Position`, taken when the error was first raised (store it
     then, before `_skips.Release`).
  2. Dispose the old pipeline: unsubscribe, set `_player.Source = null`, then dispose the source.
  3. Call `_status.Reset()` and `screen.ClearError()`.
  4. Open a new pipeline on a worker with the carried audio stream and subtitle state.
  5. Set `_player.Source` to the new item from that start, then `Play()`.

  The `MediaPlayer`, window and `HdrSession` are untouched, so there's no HDR toggle. A failure shows the error card again, and
  there's no cap. Close → `Close()`.
- [ ] **Step 5:** Run the suite. Then smoke-run an SDR clip served by a local server that is stopped mid-play. Use the
  `HttpPlaybackTests` rig pattern; never the owner's Stremio. Check that the error card and Retry recover at the position, and read
  the log.
- [ ] **Step 6:** Commit `M4: error card and Retry`.

### Task 8: A failed seek stays at the old position (engine)

**Files:**
- Modify: `src/Marquee.Core/Playback/PacketPump.cs` (`RunSeek`)
- Test: `tests/Marquee.Core.Tests/Playback/PacketPumpTests.cs`

**Interfaces:**
- Behaviour: when the seek callback throws anything but `ReadInterruptedException` for a non-phantom seek, the pump logs
  `seek to <target> failed (<message>); staying at <resume>`. The resume point is `SeekGate.ResumePoint()`, read before `Begin`.
  The pump replaces the pending seek with a phantom-style seek there, and the seek's start task completes with that start. A second
  failure, on the resume seek, ends the pump as today (`SourceFailed`).

- [ ] **Step 1: Write the failing tests.**
  - `A_seek_that_fails_once_resumes_at_the_old_position_and_keeps_playing`: the fake seek callback throws `IOException` for target
    T only. Assert that the start task's result is ≤ the old position, the pump isn't ended, and samples keep coming.
  - `A_failed_resume_seek_ends_the_pump`.
- [ ] **Step 2:** Run (FAIL), implement, and run again (PASS). Then run the full suite.
- [ ] **Step 3:** Update `docs/superpowers/m2-carryover.md`: mark "A failed non-interrupt seek is terminal" as done in M4.
- [ ] **Step 4:** Commit `M4: a failed seek stays at the old position`.

### Task 9: Seek retargeting (engine)

**Files:**
- Modify: `src/Marquee.Core/Playback/PacketPump.cs`, `src/Marquee.Core/Playback/MarqueeSource.cs`
- Test: `PacketPumpTests.cs`, `SeekTests.cs`, `tests/Marquee.Core.Tests/Playback/StallableSource.cs` (a hold that is never released)

**Interfaces:**
- **`bool PacketPump.TryRetarget(TimeSpan target)`** (any thread):
  - Under the pump's lock it succeeds only when a non-phantom seek's start is still unknown (start waiters pending), the pump isn't
    stopping or terminated, and no lane swap is bound to that seek.
  - Then it does what `SeekAsync` does: a new generation, a pending seek at the target, and an interrupt under the same lock. It
    adds no new waiter, so the existing waiters complete with the new start.
  - Otherwise it returns false and changes nothing.
- **`bool MarqueeSource.TryRetargetSeek(TimeSpan position)`** (Media Foundation's timeline, clamped like `ClampSeekTarget`):
  - Under `_serveGate` it succeeds only while a Starting deferral is open, its start isn't reported, and it isn't a switch's seek.
    Then it calls `_pump.TryRetarget`.
  - On success, the open seek's report uses the new target and generation: `SeekLanded(newTarget, actual)` and `_seekReported` with
    the new generation.
  - The starvation count doesn't change, and Media Foundation sees one deferral and one start.
- The AGENTS.md protocol holds: the pending seek and `InterruptRead` under one lock; the take and `ClearInterrupt` under the same
  lock.

- [ ] **Step 1: Write the failing tests.**
  - **Pump, causal:** `A_retarget_while_the_first_seek_is_stalled_lands_on_the_second_target`.
    - The seek callback for T1 blocks in a held read that is **never released** (it throws `ReadInterruptedException` on interrupt,
      then blocks again for T1).
    - `TryRetarget(T2)` returns true.
    - The `SeekAsync(T1)` task completes with T2's start (the keyframe at or before T2, within one GOP).
    - The T1 hold is still held at the end.
  - **Pump:** `Retarget_after_the_start_is_known_returns_false_and_keeps_the_generation`.
  - **Pump:** `Retarget_is_refused_for_a_seek_bound_to_a_lane_swap`.
  - **Source, end to end** (real `MediaPlayer`, `SeekTests` pattern):
    - Set `Position` to T1 in a region whose reads hold forever.
    - `TryRetargetSeek(T2)` is true.
    - `SeekLanded` reports target T2, and the first video sample is a keyframe at the reported start.
    - Nothing from T1's generation is served.
    - Pick a container whose index isn't read from the held region (for example an MP4 with the index up front), and say which in
      the report.
- [ ] **Step 2:** Run (FAIL), implement, and run again (PASS). Then run the full suite.
- [ ] **Step 3:** Update the `IByteSource` / `MediaDemuxer` / `PacketPump` docs where they describe seeks, and mark the M2 carry-over
  "Seek retargeting" done.
- [ ] **Step 4:** Commit `M4: seek retargeting`.

### Task 10: Scrubbing (last)

**Files:**
- Modify:
  - `src/Marquee.Core/Playback/SkipCoalescer.cs`;
  - `src/Marquee.App/BottomBar.cs`, `src/Marquee.App/MainWindow.xaml.cs`;
  - `.claude/skills/acceptance-checks/SKILL.md`, `.claude/skills/run-marquee/SKILL.md` (keys);
  - `docs/superpowers/specs/2026-11-29-marquee-playback-design.md` (a one-line pointer under "Keys" to the M4 owner rulings).
- Test: the coalescer's test file.

**Interfaces:**
- `public enum ScrubAction { None, SetNow, TryRetarget, Queued }`
- `ScrubAction SkipCoalescer.Scrub(TimeSpan target, TimeSpan duration)`:
  - clamps like `Press`;
  - `None` when the duration is ≤ 0;
  - idle → `SetNow` (now in flight);
  - a seek in flight and no switch → `TryRetarget`, and the target replaces `Queued`;
  - during an audio switch → `Queued` (replaces any queued skip).
- `void SkipCoalescer.OnRetargeted(TimeSpan target)`: when `Queued == target`, it becomes `InFlight` and `Queued` is null.
- `TimeSpan? SkipCoalescer.OnLanded(TimeSpan landedTarget)` replaces `OnLanded()`. A queued target equal to the landed one is
  dropped, not re-issued. This closes the race where the retargeted seek lands before `OnRetargeted` runs.
- `MainWindow.SeekTo(target)`:
  - `SetNow` → set `Position`;
  - `TryRetarget` → `source.TryRetargetSeek(target)`, then `OnRetargeted` on success; on failure it stays queued for the landing;
  - `Queued` → nothing more.

- [ ] **Step 1: Write the failing tests.**
  - `Scrub_with_unknown_duration_does_nothing` (Review Focus 1).
  - `Scrub_while_idle_sets_now`.
  - `Scrub_during_a_seek_asks_to_retarget_and_replaces_a_queued_skip`.
  - `Scrub_during_an_audio_switch_queues`.
  - `A_landing_on_the_queued_target_does_not_issue_it_again`.
  - `Retargeted_scrub_becomes_the_seek_in_flight`.
  - Update every existing `OnLanded()` call to pass the landed target.
- [ ] **Step 2:** Run (FAIL), implement, and run again (PASS).
- [ ] **Step 3: BottomBar scrubbing.**
  - Hovering the line thickens it and shows the time label (`CardModel.Elapsed` of the hovered fraction).
  - A click commits at once.
  - A drag moves the label and the thumb, and commits **on release**.
  - No scrubbing when the duration is unknown.
  - Commits go through `SeekTo`.
- [ ] **Step 4: Docs.**
  - `acceptance-checks` SKILL: add the M4 rows:
    - overlay phases 1–9;
    - volume by ear on both routes;
    - the cards;
    - Retry against the real server after a give-up;
    - scrubbing on a long DV stream;
    - `A` / `S` / `C` on a multi-track DV + Atmos stream;
    - every key.
  - `run-marquee` SKILL: the keys table.
  - The binding spec pointer.
- [ ] **Step 5:** Build with 0 warnings and run the full suite (0 skipped).
  - Smoke-run an SDR clip: hover, click, drag-release, and a drag during a stalled local-server seek.
  - Read the `core: seek to` lines for exactly one landing per scrub.
- [ ] **Step 6:** Commit `M4: scrubbing`.
