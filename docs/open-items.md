# Open items

Known gaps and deferred work, collected from the milestone reviews (M1 to M9). None of them blocked a milestone. Each line is one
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
- winget, once the first release is published (`wingetcreate new`, by the owner); the Microsoft Store is M11 (see "M11 follow-ups"). (Auto-update is closed by M10: GitHub builds get an update check and the installed copy an in-place update. See "M10 follow-ups".)
- TMDB is the fallback title source if Cinemeta (Stremio's undocumented metadata add-on, with no stated terms or rate limits) ever changes or throttles. TMDB is a documented API, but it needs an API key (one shipped in an open-source binary, or per-user keys) and an attribution line. Owner decision 2026-12-01: keep Cinemeta for M5.
- The give-up freeze (resume tracker, Retry's start point) runs at the first failure signal: `SourceState.Failed` for an HTTP
  source, which is strictly before the pump ends the streams. A source with no such state (a failed local file read) and a
  pipeline that had already failed when it was attached only have the `Ended` callback, the attach or (last) the `MediaEnded`
  handler, after the streams ended. There a Paused save or a timer tick before the freeze can already have stored Media
  Foundation's jump to the duration (the resume policy then refuses the point, so the next launch starts from 0), and the
  bar's times can read about 0 after its teardown seek.
- Later, as its own milestone: thumbnails while scrubbing (network cost of fetching keyframes ahead, a software decoder kept apart from the DV path, previews from already-downloaded parts first).

## M6 follow-ups (local files and hardening)

M6 landed: local files (Open with, drop, Open file, `Ctrl+O`), subtitle files, Play next, the always-on masked log, and Windows' media
keys driven from the play intent, plus the hardening list. Acceptance is in `docs/acceptance/m6.md`. Left over:

### Engine

- A real forward timestamp discontinuity of more than 10 minutes that persists (a concatenated or broadcast `.ts`) freezes the pump's
  positions until a seek, and track ends then fall to the 256 MiB ceiling path. Fix later with a pump-wide baseline shift.
- Jumped packets still reach `SeekGate` (which can fix a start without a keyframe), and `Served` follows a bogus sample, so a later failed
  seek resumes there.
- A server that answers `206 bytes 0-N/*` with the whole body gives an unknown length: no resume key and no size hint for FFmpeg, and the end
  of such a file depends on a 416 (a server that answers 200 at the end gives a fatal error).

### Subtitle files

- A Retry restores a file track by its index only, so it shifts if the folder changes meanwhile.

### Opening and Play next

- Play next: a scan result that lands after the Finished card is up adds Play next to it. The folder is listed for films too.

### Media controls

- The previous item's timeline lingers after a replace that fails.
- The flyout may offer a seek bar that does nothing (owner check pending).

### Single instance and logs

- A launch posted just before the close can still be lost if the dispatcher stops. The relaunch can race a later launch for the instance
  key. A failed HDR restore plus the early relaunch can leave HDR on until the next launch.
- The Dolby decoder hint is deferred while another notice shows, and is not checked again after an audio switch.
- Stall lines are kept at Info only for a pipeline's first stall, and a failed redirect leaves no trace without `--log`.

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
- Pump queue caps count samples, not time: 400 TrueHD frames is only about 0.33 s. A time-based audio queue would close it (see
  M9 follow-ups).

### Resilience

- The stall message says "8000 ms" when the give-up budget cut the stall short.
- Every `HttpRequestException` is retried, DNS and TLS failures included.
- A stall on a server that ignores Range requests is fatal; revisit.
- With `--log`, the stall line repeats once per drained sample while a lane stays empty (without it, only the first is written).

### Containers, codecs and tracks

- MPEG-TS: H.264 in TS has unit coverage only.
- MPEG-TS seeks landing on the keyframe after the target (found in the M8 agent runs, there since M1): **resolved in 0.8.1**
  (`docs/design/fix-0.8.1.md`, F1, with its build notes). `MediaDemuxer.Seek` now probes ahead and steps the seek point back
  until a pass meets a video keyframe at or before the target, and lands on the last such keyframe. What remains:
  - Past the probe's bounds (6 passes, so about 62 s back; about 64 MiB read in one pass; data FFmpeg can't parse) the last pass
    is taken as it is, so a TS whose GOP is longer than that, or whose keyframes are damaged, can still land after the target.
  - Each retried pass is another FFmpeg seek (a timestamp search) plus a read up to about the target, so a TS seek over the network
    makes more range requests than before, and each backward pass drops the read-ahead buffer. FFmpeg's seek lands just before
    the target, so TS seeks often take two passes even with short GOPs. Owner check on real TS streams from the Stremio server
    pending.
  - Only `mpegts` probes. The other whitelisted formats that can lack a keyframe index (FLV, Ogg, an AVI without one) keep
    FFmpeg's landing.
- AV1 has no av1C sequence header handling and no fixture; unverified.
- The format whitelist limits the containers Marquee opens; extend it deliberately.
- When only some tracks in a colliding group have titles, the whole group falls back to `#n` labels (undocumented and untested).

### Subtitles

- A forward seek into unread territory misses the cue that began before the landing keyframe (up to one line); a short subtitle-only read from before the keyframe would fix it. Since M8, after a seek that lands past the read position, a PGS event that starts at or before it is skipped when Media Foundation re-enters it, and one whose end was never read is skipped again when a later seek's landing re-enters it, until a cue in its gap is read, but never when playback reaches it: a missed line until the track's next event instead of a stale one. The read position can be optimistic in MPEG-TS (below), so there a stale line can still appear.
- Styled ASS (positioning, signs, karaoke) is shown as plain text.
- Cue replay holds the cue lock while it runs, `Dispose` waits for it, and it ignores `_disposed`.
- After a seek, if Media Foundation re-enters cues out of order, a cue without a duration joins the next cue instead of being replaced (`CueRouter.Enter`).
- A cue whose exit never arrives stays on screen until newer cues or a seek clear it (no path that loses an exit is known).
- `--log` logs every cue on every track (now a detailed line, so only with `--log`); log only the presented track.

### Audio switching

- A third Media Foundation Starting after `AudioSwitched` can be taken for a queued skip's landing, so two seeks can be in flight.
- The in-flight landing timeout also ends a fresh switch hold (`SkipCoalescer.Clear` drops the switch).
- `AudioSwitched` is raised even when the swap never ran (harmless: it ends the hold).
- `PickAudio` is silent when `CanSwitchAudio` is false.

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
- One full run during a concurrent 4K Dolby Vision session had 5 real-pipeline playback tests trip their hang guard; re-run the suite during DV playback to confirm decoder contention. A second case (0.8.2): one test failed in a Release run while the owner played Dolby Vision in the installed app (the test's name wasn't kept). Fifteen re-runs passed: six with half the CPU cores busy, three beside a Debug Marquee playing an SDR clip on a loop. So CPU load and a second SDR player don't cause it; DV playback with Windows HDR switching is the remaining suspect, and agents can't toggle HDR to test it. Keep the full test output of every gate run so the next failure is named.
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

## M8 follow-ups (picture subtitles and the sweep)

M8 landed: PGS and VobSub tracks, drawn by Marquee (`docs/design/m8-picture-subtitles-sweep.md`, architecture section 13), and the
engine sweep (D1 to D9). Owner acceptance is pending (see below). Left over:

### Picture subtitles

- Picture subtitle **files** next to a video (`.sup`, `.idx` + `.sub`) aren't read; M6's subtitle files stay text-only.
- DVB and teletext subtitles, and OCR of pictures into text, aren't supported: those tracks are counted and the panel shows the muted
  "Some subtitle formats aren't supported" row.
- A "forced only" view of a full track isn't offered: every object of the picked track shows (forced tracks are found by their flags
  and titles, as in M3).
- A VobSub event is one merged bitmap, so its sign and its dialogue are lifted, or not, together. It is lifted only when its top is
  in the lower half of the canvas, so a merged event that starts in the upper half is not lifted and the bar can cover its lower line.
  Owner check pending.
- After a seek into the middle of a PGS epoch, a re-read of an event whose images were evicted can come back with only some of its
  objects.
- Cue-entered events that arrive late after a seek can move the image store's eviction playhead back. This affects eviction order only.
- A display set whose rectangles are all unusable gives no event, so a stale image can stay until the next one.
- An event's duration is the packet's, so when a packet also has a display delay the end overshoots by that delay.
- The read position behind the stale-line skip after a forward seek is the latest subtitle packet's time. In MPEG-TS a PGS packet can
  sit in the file behind video with a later time, so the read position can be slightly optimistic, and in rare cases the stale line
  can still appear.
- On a seek back into a suspect's gap (a PGS event skipped after a forward seek, its end never read), the event can enter before
  the cue in the gap is read and added, so it is skipped and the line is missed once.
- A VobSub event that came open-ended (no duration) with a `start_display_time` above 0 starts after its packet's time, so it can
  start after the read position and is not skipped after a forward seek past what was read: it can stay stale until the track's
  next event. Rare: VobSub events normally come with a duration.
- Placement uses the video's natural size, as `PlaceVideo` does; whether an anamorphic DVD lines up is an owner check.
- The late-image draw and the held-until-sized path have no run-time check; the code was read, not run.
- A local item whose decoder fails after `Open` but before its first frame also reads "can't open" with no Retry (`_openedOnce` counts
  `MediaOpened`). A UNC path counts as local too, so a transient read failure on a network share before `MediaOpened` loses Retry.
- **PGS fades:** a palette-only update (a fade step) rebuilds every bitmap of the event. A performance item; reusing the drawn
  elements and changing only the palette would fix it.
- **Upscaled anamorphic DVD:** an encode that keeps a 720×480 VobSub canvas on 1920×1080 video takes the cropped-encode branch of
  `PicturePlacement` and is placed too low. An owner check.

### The sweep

- A TS stream whose SPS/PPS change mid-stream: D3's cache keeps the first parameter set.
- A corrupt range inside the AAC peek at open now fails Open (the peek reads ahead at open to tell ADTS from raw AAC).
- D3's prefix after the AUD applies to Dolby Vision streams too; a DV stream that played before is an owner check (an exact-bytes
  DV profile 8.1 keyframe test covers the order: AUD, VPS/SPS/PPS, IDR, RPU).

### Tests

- `SyntheticClips` regenerates the clip cache in every test process, so parallel suite runs in several checkouts need a private
  `TEMP` each (otherwise the cache races: `UnauthorizedAccessException` on the file move).

## M9 follow-ups (sync offsets and chapters)

M9 adds an audio offset, applied by one resync seek per settled change, and a subtitle offset and chapters
(`docs/design/m9-sync-chapters.md`, architecture section 14). Left over:

### The audio offset

- **A1, a live shift (a follow-up spike).** Shift the next audio sample served, with no seek, and let the renderer absorb the jump.
  Nobody knows how the audio renderer, or Dolby's DD+ decoder behind it, handles a timestamp gap (later) or overlap (earlier). It
  needs characterization tests and the owner's ears, and a stream with two offsets in one generation breaks M9's anti-goal 1.
- **A2, a seamless splice (PCM first).** Keep served times contiguous: insert silence for later, drop samples for earlier. It is
  sample-accurate on PCM. The compressed route would need whole-frame drops with a carried remainder, and filler frames that may
  disturb Atmos objects. A follow-up if the owner finds the resync jump annoying (spec, Approaches).
- **A time-based audio queue (at least 5 s).** The audio queue counts samples (400), not time. With one sized in time:
  - ruling 17's −1 s clamp on embedded subtitle tracks could go (the cue lead would no longer be audio-bound);
  - the TrueHD item under "Seeking and the pump" would close (400 TrueHD frames are only about 0.33 s);
  - a positive audio offset on TrueHD would get video slack. Today `Push` overflows audio only while the video lane is empty, so
    with Δa > 0 the video lane runs at 0 to 1 queued frames (spec A3 edges).
- **The video queue sized in time.** 120 samples is 5 s at 24 fps but 2 s at 60 fps. So a negative audio offset at 60 fps runs about
  1 s on overflow (about 12.5 MB at 100 Mbit/s, within the 64 MiB budget). A queue sized in time would cover −2 s without overflow.
- **The audio queue counts samples, so the cue lead is audio-bound on TrueHD.** Measured on synthetic SDR clips (320×240, 24 fps,
  stereo, an embedded SRT, 20 s of playback, `--log`): `sync: cue lead` read **1.2 s and 1.0 s** on TrueHD (decoded to PCM) and
  **5.2 s and 7.0 s** on E-AC-3 (compressed). The spec's estimate (about 1.3 s and about 6 s) holds. The time-based queue above is
  what would raise the TrueHD figure.
- **M8's read-ahead figure was wrong (corrected in M9).** M8 said the pump reads "about half a minute ahead". Picture packets are
  decoded on the pump thread as it demuxes them, and the pump stops at the first full queue, so the store holds only the cue lead's
  worth of upcoming events (the measurements above). The M8 design and architecture section 13 now say so; the 64 MB cap is ample
  for that. Nothing in the code changed.
- **A change during a skip in flight is bound by the skip on a local file.** With the driver's `skip +10 nowait` then
  `audio-offset +200` in the same tick, the change is staged before Media Foundation's Starting reaches the pump, so the skip's own
  generation binds it (`sync: audio resync not needed (bound by seek)`, no resync). A local seek lands within about 25 ms, so the
  other branch (the change after the skip's generation bump and before its landing: one resync after the landing) can't be timed
  from the driver. The Core tests cover it (`SkipCoalescerResyncTests`, `AudioResyncTests`); on a stream it is part of owner check 8.

### The subtitle offset

- **B4's forward-seek miss, widened by Δs > 0.** A forward seek lands at the video keyframe K, and the demuxer reads from there.
  The cues with a content start in `[K − Δs, K)` should be on screen at Media Foundation time K but are never read. That is the
  missed line under "Subtitles" above, widened by the track's positive offset. A short subtitle-only read from `K − Δs` would fix
  both.
- **The −1 s floor on embedded tracks (ruling 17).** An embedded track's cues reach Media Foundation only as far ahead as the pump
  reads (the cue lead: about 1.3 s on TrueHD). A larger negative offset would show lines late, or lose short ones, so
  `SyncOffsets.SubtitleBuiltInEarliest` is −1 s. Subtitle files are added whole at open and keep −30 s. The time-based audio queue
  above (at least 5 s) would lift the floor. The measured TrueHD lead (1.0 to 1.2 s) leaves the floor almost no margin: at −1 s, a
  line can reach Media Foundation just as it should show, so the start of a short line may be cut. This is owner check 5.

- **Small subtitle-offset edges (M9 final review).** None is worth a change now:
  - Suspect re-entry of a cue at 0 with a negative offset ignores the origin clamp; the effect is one picture line at 0 at most.
  - A G/H press that leaves the value unchanged (at a limit) cancels a pending save. The value is saved at the next close, replace
    or Retry, so it is lost only if the process is killed. `TrySave` also writes `resume.json` under the lock a press needs, so the
    UI waits for one small file write at worst.
  - PCM can be served below 0 when a seek lands on a negative-start keyframe before a start clamped to 0 (`SeekGate`). This predates
    M9: video is already served below 0 there.
  - A picture cue that an earlier negative Δs dropped and a later run re-adds doesn't call `NotePictureAdded` again, so the image
    store's eviction playhead doesn't know it (eviction order only; the same class as the M8 note on late cue-entered events).

### Chapters

- **A start-offset Matroska file's duration includes the start offset.** Matroska stores the last timestamp, so a file whose
  packets start at 10 s reports 26 s for 16 s of content, and the bar's total time reads long. Chapters, seeks and `SeekClamp` all
  use the same duration, so they agree. This was there before M9 (MPEG-TS already reports end − start); found in M9 Task 5 and
  left alone.
- **An MP4's untitled chapter.** FFmpeg's QuickTime chapter track drops an untitled chapter's own entry, so the four-chapter MP4
  fixture shows three chapters (Matroska keeps all four). `ChapterList` names a blank title `Chapter N` when one comes through.

### The driver and the scripted checks

- One scripted run on the MP4 chapter fixture had the UI thread silent for about 2.4 s after the first chapter seek landed (no
  ticks, then Media Foundation's Buffering and Playing in the same millisecond). A second run with a plain seek and two chapter
  seeks on the same file landed each within a tick. Not reproduced; if it recurs, it is worth a look at what the UI thread waits on
  after an MP4's first landing.

### Tests

- **Gaps in the M9 tests.** There is no MPEG-TS source test with a non-zero `StartPosition` for the audio shift. The open cut on a
  phantom (before the first seek) is untested. Nothing asserts that `ChapterList.From`'s duration equals `Mss.Duration` (they are
  equal by construction today).
- **A lead on the unnamed flakes above.** Two full suites run at once (for example in two worktrees) share the `%TEMP%` synthetic-clip
  folder, and one fails with access denied on `File.Move` (M9 Task 5; the "Tests" note under M8). Run one suite at a time; a
  failure on a lone run is a real finding.
- **The pump's `AddCue` may wait one re-time chunk** (pre-flight F14): the retimer holds its lock across one chunk of 32 cues (at
  most 64 Media Foundation calls). The `sync: subtitle offset` line logs the time per re-time; if a track with thousands of cues makes it noticeable, shrink
  `CueRetimer.ChunkSize`.

## M10 follow-ups (the update check)

M10 adds a daily update check for GitHub builds and an in-place update for the installed copy (`docs/design/m10-update-check.md`,
architecture section 15). winget submission and the Store are unchanged. Left over:

- **A Play during a manual or winget install** (the Setup mutex held, no pending record) is handed off and plays only at the next
  launch without a source.
- **The abandon race.** If an update is abandoned while another launch has already read the pending record, that launch's source
  waits in the hand-off file until the next launch without a source. This is inherent to the file-based gate.
- **Real-world checks.** `WindowsInstallProbe.WaitForExitAsync` waiting on a real Setup that the reopened copy didn't start is
  verified only in owner checks 3 and 14 (the real update: the old Marquee starts Setup, and the reopened copy waits on it).
- **When the installer's pid can't be recorded** (the second `update.json` write fails right after the first succeeded), the
  reopened copy doesn't wait for Setup: no "Updated to" notice that session, a Play handed off during Setup's tail waits for the
  next launch without a source, and a launch between Marquee's exit and Setup creating its mutex can play from the install
  folder. The fix would be to wait on the `MarqueeSetup` mutex itself when `setupPid` is missing.
- **An activation after `FinishUpdate`.** A source that reaches the committed Marquee after `FinishUpdate` has released the
  single-instance lock, as the process exits, can still be lost. Whether the launcher's redirect then fails, so that it hands
  off instead, depends on the Windows App SDK and is unverified. It has the shape of the pre-M10 close race.
- **Signing, then an Authenticode check.** Once releases are signed, the updater should require the installer's signer to match the
  running exe's.
- **A Stremio launch whose exe Windows can't start while Setup copies it is lost;** the user presses Play again (owner check 12).
  So is one that does start, on a mix of replaced and not-yet-replaced files of the self-contained app (the apphost, the runtime,
  `Marquee.dll`, `Marquee.Core.dll`), and fails before `Main` reaches the hand-off gate. The outcome is the same: Play again.
- **The repository name `athrvk/marquee-hdr-player` is hard-coded** in the feed's validation. A rename or transfer would quietly stop
  every update until a release with the new name is installed by hand.
- **Deltas and background installs** (Velopack), if the full-installer update ever proves too heavy.
- **The zip copy can't update itself.** Turning a zip copy into an installed one is not offered.
- **The first M10 release can't be checked end to end** until the next one is published (owner checks 3 to 7 and 11 to 14; the
  end-to-end check is 3).
- **The relaunch's foreground behaviour** after an update (owner check 5).
- **A Debug build's M9 audio offset now lives in `settings-dev.json`,** apart from the installed copy's (a side effect of keeping
  every Debug file separate).

## M11 follow-ups (the Microsoft Store)

M11 builds the Store edition: the same project, packaged as an MSIX with its own data folder, instance key, file associations and
listing text (`docs/design/m11-store-msix.md`, architecture section 9 "Packaged (Store)"). The package is built by CI as a workflow
artifact only; the owner submits it in Partner Center. Left over:

- **Importing a GitHub copy's resume points** into the Store copy. The two copies keep separate data, and a user who moves over
  starts with no resume points.
- **Two copies playing at once** each switch and restore Windows HDR on their own record, so one can restore SDR under the other.
  README says to run one copy at a time.
- **An uninstall after a crash with HDR on** leaves HDR on, because an MSIX uninstall runs no code. README says to open Marquee once
  before uninstalling, or to switch HDR off in Settings. Owner check 11 covers it.
- **A vector or 1024 px icon master,** for scale-200 tiles and the listing's 300x300 logo. The logos are drawn from the 256 px frame
  of the ICO (`installer/msix/New-PackageAssets.ps1`).
- **WACK's 2 optional failures** (WinUI winmd GUIDs; "cmd" or "reg" strings in third-party DLLs). Nothing to fix unless the Store
  flags them.
- **ARM64 and a bundle.** The package is x64 only, with no bundle.
- **WACK in CI is best effort** (`continue-on-error`). Drop it once a first real run shows the kit is on the `windows-2025` runner,
  the report parses, and the two known failures are matched by name (that matching is unverified until then).
- **The relaunch through the alias.** `SingleInstance.Relaunch` (a Play that arrives while the window closes) starts
  `Environment.ProcessPath` as it always did. If owner check 5 shows that a child started from the package's exe path loses package
  identity (no `LocalState`, no `Marquee-Store` key, no `(store)` on its start line), start it through the `Marquee.exe` alias when
  packaged. Until then it is unchanged.
- **The plain Settings link.** The "Open Default apps" link is `ms-settings:defaultapps?registeredAUMID=<AUMID>`. If owner check 4
  shows it lands on a blank page, `DefaultAppsLink.For` should return the plain `ms-settings:defaultapps` for a packaged build.
- **What a user sees without HEVC Video Extensions** has not been tested, so the listing and README state the requirement only. Test it
  and word the listing's codec note to match.
- **Screenshots are taken by hand.** Only the paused card (shot 3) comes from the dev driver, and its PNG isn't exactly 16:9; the
  owner takes the rest (`docs/store/screenshots.md`). A scripted 16:9 capture and a driver step that opens the stats panel would
  remove the hand work.
- **A packaged default check that finds no `Application\AppUserModelID`** counts as "not the default". A probe of other apps' ProgIds
  found 2 of 5 packaged defaults without that key. If the card's step 2 never shows a tick for Marquee after the user chose it,
  fall back to `AssocQueryString` with `ASSOCSTR_APPID`.
- **A packaged Launch activation with no file** (the Start menu) writes no `activation:` log line on the first launch, and
  `GetActivatedEventArgs()` is read twice when a launch redirects. Both are expected to be harmless, and unverified until owner
  check 4.

## Windows App SDK AI/ML removal follow-ups

The release after 0.9.0 ships without the Windows App SDK's AI and ML runtime (onnxruntime, DirectML, `Microsoft.Windows.AI.*`:
49 files, 44 MB; `docs/design/winappsdk-ai-ml-removal.md`). Left over:

- **The installer's `[InstallDelete]` list is checked only by a dry reading.** It removes the 49 files on an update over 0.9.0
  (owner-approved, design note item 4). Not yet seen on a real update: after the first installer update from 0.9.0, check that
  the install folder has no `onnxruntime.dll`, `DirectML.dll`, `Microsoft.Windows.AI.*` or `NpuDetect\`. The portable zip has no
  such step: unzipping over a 0.9.0 folder keeps the old files.
- **A Windows App SDK update** needs the component pins copied from the new metapackage's nuspec, and the AI/ML list checked
  against the new AI and ML packages (a file they add would ship again until it is listed). The trim hooks a private SDK target:
  `Test-Package.ps1` fails the MSIX job if the main AI/ML files come back, but the zip and the installer have no such check.
- **A local MSIX built after a zip publish in the same `obj`** has a `resources.pri` without the logos' scale and target-size
  qualifiers (seen with the 0.9.0 csproj too). CI builds clean; locally, delete `obj\x64\Release` before an MSIX build you'll keep.

## OLED care follow-ups

OLED care fades a static screen to black after 3 min without input, fades the stats panel while playing, and orbits the overlays
a few DIPs (`docs/design/oled-care.md`, architecture section 16). Left over:

- **The stats fade and the ready and error scenes are not scriptable.** The driver can reach the paused and Finished scenes
  (check A and B); the 3 min stats fade needs a real stats panel left alone while playing, and the ready screen and the error
  card need a run with no source or a failing one. Covered by the owner checks on 2026-12-07 (acceptance record, section 3).
- **A key acts and a click only wakes** (design R3) is open for the owner: if every first press should only wake, it is a
  one-line change in `OledCare.Input`.
- **A second click right after a wake click is a normal click.** Only the click that lifts the black is swallowed.
- **A move that wakes still shows the bar and the cursor** as the cover lifts: a move has no target to press.
- **An open update card fades with its scene** (even with a download under way, like the first-run card), and any input wakes it.
- **The cover's held opacity** stays at full: the Dolby Vision check passed at 1.0, so the 0.98 fallback was never needed.
- **Not yet run:** HDR10 under the cover (the owner had no title). Shift on a dark paused screen with nothing clicked (so
  `PreviewKeyDown` reaches the root) and a click on a black screen on real hardware both passed on 2026-12-07 (acceptance record,
  checks 7 and 8).

## Auto-release follow-ups

From [auto-release.md](design/auto-release.md) (2026-12-08).

- **Expiry.** The Entra client secret (`STORE_CLIENT_SECRET`) and the winget PAT (`WINGET_TOKEN`) lapse. Renew each before it does,
  or `store` or `winget` fails. Note both expiry dates when they are made.
- **Concurrency.** Each surface has its own group (`marquee-publish-release`, `-store`, `-winget`) and publishes one run at a
  time. GitHub keeps one pending job per group, so a third tag queued while two wait replaces the pending one, which then needs
  "Re-run failed jobs".
- **Artifact retention.** The Store upload is kept 30 days and `marquee-dist` 3 days. A `store` re-run must come within 30 days
  of its run, a `release` re-run within 3.
- **Pinned tools.** `wingetcreate` is pinned to the v1.28.1.0 release asset and its SHA-256, and the
  `microsoft/microsoft-store-apppublisher` action to the commit of its `v1.4` tag (CLI v0.4.4). Moving either is a deliberate
  edit of `release.yml`. `msstore`'s telemetry is turned off right after sign-in, so `reconfigure` and the `settings` call that turns it off
  are counted (the CLI defaults it on at startup and has no environment opt-out in v0.4.4). wingetcreate's own telemetry is left as is.
- **Store IDs in the log.** The tenant, client and seller IDs show once in the Sign in step's env header before they are masked,
  like the MSIX identity (S6).
- **"Blocked right after commit".** Before Partner Center has processed a committed package, a `store` re-run can read the
  submission as blocked and fail red, submitting nothing. Re-run after a few minutes.
- **First preflight.** Run the manual `Release` workflow once the settings are in. Its output confirms the real `msstore` status
  strings and JSON fields the scripts assume.
- **M11 owner checks, waived on 2026-12-08.** Passed that day: check 1 (the Dolby Vision logo), check 4 (default app set through
  the card, a cold Stremio Play, no open-with prompt), check 6 (no update row, `update: off (packaged)`), check 7 (logs in
  `LocalState`), the first part of check 3 (HDR on, then back off), and part of check 5 (the `Marquee-Store` instance key).
  Waived by the owner: check 2, the rest of checks 3 and 5, and checks 8, 9, 10 and 11.

## Docs

- Confirm that the Flaticon free licence's redistribution terms allow the app icon file in a public repository.
- The M3 audio-switch spike notes overstate the evidence: "Both Startings carry the same P (asserted)" is really the same reported start, and likewise for the order of the two Startings.
- Narrow the `SeekFailed` doc to match the throw-before-deferral case above.

## Owner acceptance

- **M9, pending (the SDR checks were run by agents with the scripted driver; see the spec's Build notes):**
  - perceived sync on the flash-and-beep clips, AAC and E-AC-3, both signs (the Δa > 0 start gap), and paused then Play (owner
    checks 1 and 2); Atmos objects and the DV logo after a resync; the stored value across titles (3);
  - per-title subtitle offsets on a real file and an embedded track at the −1 s floor on a TrueHD remux (4, 5);
  - chapters over DV, on a stream after a stall, and a J / K burst on a Stremio stream (6, 7, 8);
  - the keys themselves: J / K / G / H with and without Shift (whether a plain accelerator fires with Shift held is unverified;
    the guard makes either answer safe), PgUp / PgDn;
  - the hover title's look, the ticks over the played part (about 48 % white on the line), and the Chapters ▸ flyout with 40
    chapters (does it scroll; 60+ rows or long titles are unbounded).
- Owner check (display awake): with the screen saver at 1 min, play past 1 min full screen and windowed; minimise and restore while playing (expect `display: released (minimised)` then `display: kept awake (playing)`). Note whether the log shows `display: screen saver blocked`: if it doesn't, `ES_DISPLAY_REQUIRED` alone kept the screen on. The block covers only Marquee as the foreground window.
- The full-screen toggle hitch (under investigation).
- A stall while paused, never run in M2 because there was no pause key yet.
- Not yet run: a file with 20+ subtitle tracks, `--overlay-check` with the panel open, and a non-seekable source.
- **M8, pending (the SDR checks were run by agents with the scripted driver; the owner checked Dolby Vision and HDR10 on 0.8.1;
  see `docs/acceptance/m8.md`).** Still needs the owner: picture subtitles over Dolby Vision (the DV logo stays on; brightness),
  and a disc remux whose keyframes carry AUDs. No local file had these, so they are still open: a PGS fade; a VobSub event with
  top and bottom text in one bitmap while the bar is up; an upscaled anamorphic DVD encode (placement).
