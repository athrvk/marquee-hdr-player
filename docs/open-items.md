# Open items

Known gaps and deferred work, collected from the milestone reviews (M1 to M6). None of them blocked a milestone. Each line is one
item; the code names point into `src/` and `tests/`.

## M5 follow-ups (launch and identity)

M5 landed: titles on the cards, resume with Home to undo, per-user registration with the first-run card, single instance, and the
release pipeline. Left over:

- Not covered by the M5 acceptance (`docs/acceptance/m5.md`): two DV items handed over within about 2 s, uninstall while
  playing (Marquee closes, HDR off, no entries left), and a clean-account install.
- Single instance: elevated launch is untested. Windows can refuse to hand a launch from a normal-rights process to an elevated
  Marquee (or the other way round); check what the user sees.
- Releases are unsigned (SmartScreen and Smart App Control warn). Options when the owner is ready: Certum's open-source certificate
  or SignPath; the workflow has an empty signing step waiting. See `docs/research/distribution.md`.
- winget, once the first release is published (`wingetcreate new`, by the owner); the Microsoft Store and auto-update are later.
- TMDB is the fallback title source if Cinemeta (Stremio's undocumented metadata add-on, with no stated terms or rate limits) ever changes or throttles. TMDB is a documented API, but it needs an API key (one shipped in an open-source binary, or per-user keys) and an attribution line. Owner decision 2026-12-01: keep Cinemeta for M5.
- The give-up freeze (resume tracker, Retry's start point) runs at the first failure signal: `SourceState.Failed` for an HTTP
  source, which is strictly before the pump ends the streams. A source with no such state (a failed local file read) and a
  pipeline that had already failed when it was attached only have the `Ended` callback, the attach or (last) the `MediaEnded`
  handler, after the streams ended. There a Paused save or a timer tick before the freeze can already have stored Media
  Foundation's jump to the duration (the resume policy then refuses the point, so the next launch starts from 0), and the
  bar's times can read about 0 after its teardown seek.
- Installer: the checkbox on the Inno Setup wizard's tasks page sits out of line with its label (owner screenshot).
- Release workflow: pin the Inno Setup version on the runner (the version check only warns), and move `actions/checkout` and
  `actions/setup-dotnet` off Node 20.
- Later, as its own milestone: thumbnails while scrubbing (network cost of fetching keyframes ahead, a software decoder kept apart from the DV path, previews from already-downloaded parts first).

## M6 follow-ups (local files and hardening)

M6 landed: local files (Open with, drop, Open file, `Ctrl+O`), subtitle files, Play next, the always-on masked log, and Windows' media
keys driven from the play intent, plus the hardening list. Acceptance is in `docs/acceptance/m6.md`. Left over:

### Engine

- HDR10 static metadata reaches Media Foundation only in-band: the keyframe prefix keeps a prefix SEI from hvcC when it holds only
  mastering-display (137) and content-light-level (144) messages. Follow-up: also set Media Foundation's mastering-display and
  content-light-level attributes from FFmpeg's side data.
- A real forward timestamp discontinuity of more than 10 minutes that persists (a concatenated or broadcast `.ts`) freezes the pump's
  positions until a seek, and track ends then fall to the 256 MiB ceiling path. Fix later with a pump-wide baseline shift.
- Jumped packets still reach `SeekGate` (which can fix a start without a keyframe), and `Served` follows a bogus sample, so a later failed
  seek resumes there.
- A server that answers `206 bytes 0-N/*` with the whole body gives an unknown length: no resume key and no size hint for FFmpeg, and the end
  of such a file depends on a 416 (a server that answers 200 at the end gives a fatal error).

### Subtitle files

- Two files with the same language get the same label.
- A Retry restores a file track by its index only, so it shifts if the folder changes meanwhile.
- One bad packet empties a file.
- UTF-16 without a BOM and UTF-32 fail (safely). On a Windows set to a UTF-8 locale (code page 65001) the ANSI fallback is
  UTF-8, so a legacy Windows-1252 file shows replacement characters.

### Opening and Play next

- Picking a non-media file through "All files" shows "Playback stopped unexpectedly" with a Retry that can't help.
- Play next: a scan result that lands after the Finished card is up adds Play next to it. The folder is listed for films too.

### Media controls

- The previous item's timeline lingers after a replace that fails.
- The flyout may offer a seek bar that does nothing (owner check pending).

### Single instance and logs

- A launch posted just before the close can still be lost if the dispatcher stops. The relaunch can race a later launch for the instance
  key. A failed HDR restore plus the early relaunch can leave HDR on until the next launch.
- The Dolby decoder hint is deferred while another notice shows, and is not checked again after an audio switch.
- Stall lines are kept at Info only for a pipeline's first stall, and a failed redirect leaves no trace without `--log`.
- Log rotation counts only the new file names (`marquee_<date>_<time>_<pid>.log`). Logs written by 0.5.0 with `--log`
  (`marquee_<date>_<time>.log`) are never pruned; count them with the Release kind (seen in the M6 acceptance).

### Tests

- `SyntheticClips.Generate` waits for the ffmpeg CLI without a hang guard (a starved encode can take minutes).

## Engine

### Seeking and the pump

- `SeekGate`'s 10 s fallback can admit a non-keyframe first; add a per-generation "video keyframe seen" flag.
- Starvation is counted on any lane: audio that ends early on a stream read at about 1x can show "Buffering…" over moving video for up to about 10 s.
- A throw before the seek deferral raises neither `SeekLanded` nor `SeekFailed`, so the keys recover only through the 100 s timeout; the two raise sites also pass different positions.
- If `_interrupt` throws in `PacketPump.SeekAsync` / `BeginSeek`, a start waiter is orphaned and `Wake`/`TakeWaiters` are skipped; wrap it in try/finally.
- A failing resume or phantom seek ends the pump even when a newer user seek is already pending.
- A failed seek during `Dispose` isn't logged.
- The retarget refusal is logged on every refused call, which is noisy during a scrub storm.
- If a Matroska file's first seek fails and no resume succeeds, retargets stay refused for the session (safe: the seeks queue).
- Two clamp margins (0.5 s in the coalescer, 1 s in the source) mean the retarget's exact-match property holds only for `SeekTo` targets; `TryRetargetSeek(target, expectedGeneration)` is an option.
- `OnRetargeted` after a later scrub is a no-op and leaves `InFlight` stale; the next scrub queues (safe).
- Matroska files without Cues seek by FFmpeg's linear search, which is impractical over the network.
- The read-ahead window is forward-only: every backward seek costs a reconnect and a re-download.
- Pump queue caps count samples, not time: 400 TrueHD frames is only about 0.33 s.

### Resilience

- The stall message says "8000 ms" when the give-up budget cut the stall short.
- Every `HttpRequestException` is retried, DNS and TLS failures included.
- A stall on a server that ignores Range requests is fatal; revisit.
- With `--log`, the stall line repeats once per drained sample while a lane stays empty (without it, only the first is written).

### Containers, codecs and tracks

- MPEG-TS: HEVC/H.264 with empty extradata fails at open; H.264 in TS has unit coverage only; the parameter-set prefix lands before the AUD.
- AV1 has no av1C sequence header handling and no fixture; unverified.
- ADTS detection uses the "empty extradata" heuristic; sniff the 0xFFF sync word instead.
- The format whitelist limits the containers Marquee opens; extend it deliberately.
- TrueHD Atmos is detected only from the track title; consider "TrueHD and (profile 30 or title)" (unverified with FFmpeg 8).
- Norwegian language codes don't match each other (`nb`, `no`, `nn`; `nob`, `nor`); add a macrolanguage alias table.
- When only some tracks in a colliding group have titles, the whole group falls back to `#n` labels (undocumented and untested).

### Subtitles

- A forward seek into unread territory misses the cue that began before the landing keyframe (up to one line); a short subtitle-only read from before the keyframe would fix it.
- Picture subtitles (PGS, VobSub) aren't supported yet; they are counted, not listed.
- Styled ASS (positioning, signs, karaoke) is shown as plain text.
- `DecodedCue.Generation` can be mislabelled because `OnSubtitlePacket` re-reads the pump generation; pass the generation `Feed` checked into the sink.
- Cue replay holds the cue lock while it runs, `Dispose` waits for it, and it ignores `_disposed`.
- After a seek, if Media Foundation re-enters cues out of order, a cue without a duration joins the next cue instead of being replaced (`CueRouter.Enter`).
- A cue whose exit never arrives stays on screen until newer cues or a seek clear it (no path that loses an exit is known).
- `--log` logs every cue on every track (now a detailed line, so only with `--log`); log only the presented track.

### Audio switching

- A third Media Foundation Starting after `AudioSwitched` can be taken for a queued skip's landing, so two seeks can be in flight.
- The in-flight landing timeout also ends a fresh switch hold (`SkipCoalescer.Clear` drops the switch).
- `AudioSwitched` is raised even when the swap never ran (harmless: it ends the hold).
- `PickAudio` is silent when `CanSwitchAudio` is false.

### Tidy-ups

- `MediaDemuxer.FormatName` and `LoadsIndexOnFirstSeek` could be internal; `AudioOption.Route` is never read.
- Dead code: `AvioBridge.LastSeekError`, `AppLog.FilePath`, `LaunchArgs.Log`.
- `VolumeCurve.Volume()` is unclamped (its callers clamp); `ScreenModel._userPaused` stays set until the next opening.
- `AudioCycle` keeps an inert pending track on a one-track non-seekable source; `TrackCycle.NextSubtitle` has a nested ternary and `TrackCycle.cs` a redundant `using`.
- `SkipCoalescer` has duplicated `Press` branches; `CueFeed` and the sink lane's dummy capacity want tidying.
- `ClampToOrigin` belongs with the cue timing; `SubtitleOverlay.Show`'s doc says "any thread".

## App

- When a switch hold ends without the switch, the panel and the followed subtitle show the new audio track while the old one plays; on `AudioSwitchEnded`, reset to `SelectedAudio` and re-run the subtitle rule unless the pick is explicit.
- Watch again can be swallowed while a skip is in flight or a paused audio switch is held at the end; release the coalescer on MediaEnded, or let Watch again cancel it.
- `VolumeKeys` re-reads `MediaPlayer.Volume` each step, and 5 % cubed may read back as 0 and pin ↑; hold the shown percent instead.
- The `A` notice shows before `PickAudio` and stays if the pick bails.
- `SeekTo`'s catch-all release should wrap only the position set; its log misleads when the old seek lands between `Scrub` and `TryRetargetSeek`.
- `PlayRetried` via `SeekTo` swallows a position-set exception, and `Play()` still runs.
- Retry: `_seekTest` keeps the first pipeline's source; the old `MediaSource` is left for the GC instead of closed (a single-instance replacement should be checked in the log for the same gap); a failed start seek never calls `StartLanded`; Space during a Retry's opening is overridden by `PlayRetried`.
- The media source and playback item aren't disposed on close during open or at teardown, and the cue handlers are never detached (minor: the process exits).
- A stale MediaFailed delivered after the new item's `_onPlayer` is set passes the gate (small window).
- If a Retry's new media fails with the same line within one render, the window title and the log's `error card:` line aren't refreshed (cosmetic).
- Bottom bar: a double-click on the line raises `ScrubCommit` twice (absorbed); `ResetLine` drops a drag without the cancel log; a hover highlight can stick when the bar fades under the pointer; the subtitle lift jumps while the bar fades.
- Layout: the notice line sits at x 72 and the buffering line at x 48; in the overlay check the buffering line draws above the subtitle line.
- Space before the player has a source (during the HDR wait) calls `Play()` on an empty player (harmless), and ignored presses log nothing.
- Auto-HDR: the restore file's read-modify-write isn't locked across processes and its `.tmp` path is shared (single instance removes the race).
- Auto-HDR: kept restore entries never expire, so a monitor that never returns is logged at every launch.
- Auto-HDR: the "set enabled" log doesn't confirm that the display mode actually became HDR.
- Hardening: the `LaunchArgs` catch should also cover `UnauthorizedAccessException` and `NotSupportedException`.
- Logs: starvation and buffering-line lines can come out in reverse order; "buffering line: hidden" is also logged on error; "queued" is logged for null skips.
- "Playback failed" can flash before the clean source error.
- `DispatcherQueue` use is inconsistent (the cached `_ui` versus the property).
- Seek-test mode: buffering is true on every seek (low signal), one seek can count as both a pass and a stall, and `RaiseSeekLanded` has no disposed check.
- Overlay-check mode: the timer starts before the first frame, and the overlays are hit-testable.
- Tidy-ups: the panel (`PanelKey` re-renders, getter side effects, brushes, the glyph, the `MoveFocus` precondition); `CursorGrid` makes a cursor per show; ruling numbers in comments; `StatusOverlay`'s name (it no longer draws).
- Single instance: a relative path in a redirected launch resolves against the running Marquee's working directory, not the launching shell's (Stremio passes absolute paths; a typed relative path from another folder fails to open).

## Tests

- `Decode_timestamps_are_monotonic_per_stream` failed once in a full run with no message captured; suspect the presented-frame count in `AssertPlayedToEnd`, capture the message if it recurs, and re-anchor that check in content.
- One full run during a concurrent 4K Dolby Vision session had 5 real-pipeline playback tests trip their hang guard; re-run the suite during DV playback to confirm decoder contention.
- `SeekTests` tags samples with an epoch counter; tag by `ServedSample.Generation` and the `SeekReported` generation instead.
- The real-time MediaPlayer seek tests can race the clip end; use the end pin (`StallableSource.PinEnd` or `PinVideoAt`), before the last keyframe for Matroska.
- Label tests (`PanelModelTests`, `TrackRankingTests`, `TrackSelectionTests`) assume an English UI culture without pinning `CurrentUICulture`.
- Missing ranking tests: an untagged subtitle track, and a track that is both forced and default.
- The selection-mismatch guard can pass vacuously; also assert that "reading the selected audio descriptor failed" is absent.
- No pump test for a superseding seek or a phantom after an audio swap.
- Idle decoder disposal is untested.
- `Guard.ResultAsync` formats its message eagerly.
- `QueuedSamples` after an audio switch reports the old lane.
- The MF behaviour spike rig: `Rig.Dispose` swallows errors, its lambdas read `Position`, and it costs about a minute.
- Subtitle fixtures: the default flags aren't asserted, and there are two ways to find the temp folder.
- On machines without the Dolby decoder, the dual-environment tests never exercise the compressed audio route.
- `CueRouterTests.An_exit_of_a_cue_that_is_not_current_leaves_the_text` has a name that predates the multi-cue router.
- The throwing-handler subtitle test covers the replay path only.
- The open-ended cue flag is tested at `SubtitleCue.FromDecoded` only, not the source's decode path or the app's `:open` id suffix.
- The SwitchStreams deferral is documented as "taken or not", but "take none" is untested.
- `ScreenModel`: `Changed` raised outside the lock isn't proven by a test; no tests for a second pending player error, or a source error replacing a shown player error.
- `CardModel.Remaining`'s clamp is untested.
- `Retry_start_captured_before_the_skips_release_is_the_seek_in_flight` has a misleading name.
- The resume test throws `IOException("503")`, a read error that is sticky in production; its message should name the FFmpeg seek-failure case.
- Retarget tests: a tautological `Assert.False(hold.Released)`, a weak starvation check, the end-to-end read-ahead precondition, and no source-level refusal test for an audio switch's seeks.
- Coalescer gaps: `Scrub`'s expiry branch, `OnLanded` leaving a different queued target, and a vacuous red step for the unknown duration.
- `StallableSource.Gate`'s wait has no hang guard (every test releases it), and its long doc line wants wrapping.
- A seek during a stall while the source is already Retrying isn't covered (the existing test seeks while it is still Streaming).
- Interrupting Matroska's first deferred Cues read may lose the index; it is contained by the retarget refusal, but the loss itself is untested.
- No playback-level test of the soft overflow budget (unit tests only).
- Coverage to add: `ReadAheadSource`'s stale-generation path and `Length = -1`; `ParseHvcC` / `ParseAvcC` on malformed input; a DV keyframe test (prefix plus RPU); the guarded stored-pair fallback in `HdrSession`.

## M7 follow-ups (right-click menu and stats)

- The stats panel's `Frames` row shows the viewport only: `MediaPlayer` exposes no rendered or dropped frame counts, so there are no dropped-frame figures.
- Reserved, not shown yet: `SourceSnapshot.AudioAhead` and `VideoSamplesServed`, and `PumpSnapshot.OverflowBytes`. The probes exist; no panel row reads them.
- The `Colour` row reads the user's own Windows HDR state once per item, at its display preparation. A change made in Windows Settings mid-playback isn't shown until the next item.
- Owner acceptance: the panel's brightness over Dolby Vision, and its figures against the monitor's OSD.
- Narrow windows with the panel open: only the top-left text keeps left of the panel. The paused card's chips row (below about
  800 px wide), the Finished and error cards' buttons (below about 720 px), the first-run card (its 680 px backing, switch and
  buttons) and the ready screen's links run under the panel's rows instead: whole and clickable, but over its text. A wrapping
  chips row, or a panel that steps aside on a narrow window, would remove the overlap.
- The panel's width share is 47 % (raised from 45 % so a 49-character row fits a window about 1027 px wide); a longer value
  still ends in `…`.

## Docs

- Confirm that the Flaticon free licence's redistribution terms allow the app icon file in a public repository.
- The M3 audio-switch spike notes overstate the evidence: "Both Startings carry the same P (asserted)" is really the same reported start, and likewise for the order of the two Startings.
- Narrow the `SeekFailed` doc to match the throw-before-deferral case above.

## Owner acceptance

- The full-screen toggle hitch (under investigation).
- A stall while paused, never run in M2 because there was no pause key yet.
- Not yet run: a PGS-only file, a file with 20+ subtitle tracks, `--overlay-check` with the panel open, and a non-seekable source.
