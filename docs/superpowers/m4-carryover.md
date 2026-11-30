# M4 → M5+ carry-over

Deferred from M4's task reviews, its whole-branch review and the controller's rulings. None of them blocked the M4 merge. The final
review's fix wave closed: the blank screen during a Retry (the reconnecting card), panel audio picks against a queued `A` and a skip
seek in flight, a queued `A` after a released seek, the late-subscribe test races, the held range's unguarded wait, the STEREO chip
for unknown layouts, the error-with-panel-open test, Retry with nothing to reopen, and the XAML file's trailing newline.

## Decisions (rulings, not bugs)

| Ruling | What it means for the owner |
|---|---|
| **Retry keeps the card up** | While a Retry reopens, the error card stays with "Reconnecting…" and a dimmed Retry; Close stays live. It ends when the new media attaches or fails (then the error returns with Retry live). It never uses the "Buffering…" line. |
| **A panel audio pick drops a queued `A`** | The pick is the newest intent, also when it is the current track. |
| **Audio rows wait for a skip seek** | The panel's audio rows (and `A`) are disabled while a skip or scrub seek is in flight, and come back when it lands or is released. |
| **No Retry without media** | A launch-argument error (no source, an `.m3u` with no http(s) entry) shows Close only. |
| **F, Esc and double-click work before the media opens** | A slow or failed open never traps the user in full screen. |
| **Volume on a cubic curve** | Player volume = shown % cubed, as mpv. The owner judges the feel at acceptance. |
| **`A` on a non-seekable source with several tracks** | Ignored and logged: a queued target could never apply. |
| **A Retry's start goes through the skip coalescer** | So a scrub during a stalled start retargets it instead of queueing behind it. |

## Engine
- **A failing resume or phantom seek ends the pump** even when a newer user seek is already pending (`PacketPump`, the resume paths).
- **A failed seek during Dispose isn't logged.**
- **An `_interrupt` throw in `BeginSeek` skips `Wake`/`TakeWaiters`.** Wrap it in try/finally.
- **The retarget refusal log fires on every refused call:** noisy during a scrub storm.
- **`MediaDemuxer.FormatName` and `LoadsIndexOnFirstSeek` are public;** they could be internal.
- **If a Matroska file's first seek fails and no resume succeeds,** retargets stay refused for the session (safe, the seeks queue).
- **Optional:** `TryRetargetSeek(target, expectedGeneration)` instead of matching the target.
- **Two clamp margins** (0.5 s in the coalescer, 1 s in the source): the exact-match property holds only for `SeekTo` targets.
- **`OnRetargeted` after a later scrub is a no-op** and leaves `InFlight` stale: the next scrub queues (safe).
- **`ScreenModel._userPaused` is sticky** until the next opening; optionally clear it in `SetPaused(false)`.
- **`VolumeCurve.Volume()` is unclamped** (its callers clamp).
- **`AudioCycle`:** a pending track on a one-track non-seekable source is inert. `TrackCycle.NextSubtitle` has a nested ternary,
  `TrackCycle.cs` a redundant `using`.

## App
- **Watch again can be swallowed** while a skip is in flight or a paused audio switch is held at the end. Release the coalescer on
  MediaEnded, or let Watch again cancel it. With an unknown duration it is still dropped behind a held switch.
- **`VolumeKeys` re-reads `MediaPlayer.Volume` each step:** 5 % cubed (1.25e-4) may read back as 0 and pin ↑. Hold the shown
  percent instead.
- **The `A` notice shows before `PickAudio`** and stays if the pick bails (a descriptor that can't be selected).
- **`SeekTo`'s catch-all release:** wrap only the position set. Its log is misleading when the old seek lands between `Scrub` and
  `TryRetargetSeek`.
- **`PlayRetried` via `SeekTo`** swallows a position-set exception, and `Play()` still runs.
- **Retry:** `_seekTest` keeps the first pipeline's source; the old `MediaSource`/`MediaPlaybackItem` is left for the GC on each Retry
  (close the old `MediaSource`); a failed start seek never calls `StartLanded`; Space during a Retry's opening is overridden by
  `PlayRetried`'s `Play`; a redundant `StartLanded` in the first-open branch; the extraction also unsubscribes the state, starvation
  and end events on close (benign).
- **A stale MediaFailed delivered after the new item's `_onPlayer` is set passes the gate** (MediaFailed carries no item; small
  window).
- **The title can miss a repeated error:** if a Retry's new media attaches and fails with the same line within one render, the card
  is right but the title and the log's `error card:` line aren't refreshed (cosmetic).
- **Bar:** a double-click on the line raises `ScrubCommit` twice (the coalescer absorbs it); `ResetLine` drops a drag without the
  cancel log; `SetTimes` can collapse a hovered control without `PointerExited`; the over-bar state lasts until the bar hides; a hover
  highlight can stick when the bar fades under the pointer; the subtitle lift jumps while the bar fades.
- **Layout:** the notice line sits at x 72, the buffering line at x 48; PAUSED's letter-spacing (80) and the 22 px semi-bold lines
  differ from M1 (the owner saw them in the overlay check); in the overlay check the buffering line draws above the subtitle line
  (never shown together).
- **Tidy-ups:** `CursorGrid` makes a cursor per show; `_tick.Start()` on every render; ruling numbers in comments; `StatusOverlay`'s
  name (it no longer draws).

## Tests
| Item | Note |
|---|---|
| **`Decode_timestamps_are_monotonic_per_stream` failed once** | One full-suite run on the final branch failed it (no message captured); the next full run and 3 runs alone with every core busy passed. That run may have overlapped a reviewer's focused test run (shared clip folder). Suspect `FramesAtEnd > FramesAtLastVideoServed` in `AssertPlayedToEnd`, which counts presented frames. Capture the message if it recurs; if that check is the cause, re-anchor it in content (hard rule) |
| **`ScreenModel`** | `Changed` raised outside the lock isn't proven by a test; no tests for a second pending player error, or a source error replacing a shown player error |
| **`CardModel.Remaining`'s clamp** | Untested |
| **`Retry_start_captured_before_the_skips_release_is_the_seek_in_flight`** | Misleading name |
| **The resume test throws `IOException("503")`** | In production that read error is sticky and never recovers; the message should name the FFmpeg seek-failure case |
| **Retarget tests** | A tautological `Assert.False(hold.Released)`; a weak starvation check (wait for a false transition after the landing); the end-to-end read-ahead precondition; no source-level refusal test for an audio switch's seeks |
| **Coalescer gaps** | `Scrub`'s expiry branch; `OnLanded` leaving a different queued target; a vacuous RED for the unknown duration |
| **`StallableSource.Gate`'s wait** | Unguarded like the held range's was; every test releases it, but it could take the hang guard too. Its long doc line wants wrapping |
| **Closed: the M3 flake row** | `SubtitleCueTests.An_image_subtitle_track_yields_no_cues_and_playback_ends_normally` (and `MarqueeSourceHealthTests.Ended_reports_EndOfMedia_at_eof`) subscribed to `Ended` after the pump could already have read the short clip to its end. They now also count the source's recorded end |

## Docs
- **Flaticon licence:** the owner reads the free licence's redistribution terms once, to confirm the icon file may sit in a
  public repo (the reviewer couldn't open the pages).

## To verify (owner acceptance)
- Every key and mouse input in the real app (the run-marquee skill's keys table), with the panel open and closed.
- Cursor hiding during playback; the cursor stays over the Finished and error cards.
- Finished, and Watch again.
- `A`, `S`, `C` (notices, `A` three times fast).
- Retry click-through against the real Stremio server: give-up, then Retry; and Retry while the server is still down
  ("Reconnecting…", then the error returns; Close works).
- The frame shown right after a Retry over DV (the new item may show its frame at 0 before the start seek lands).
- Scrubbing: hover, click, drag; one landing per scrub; `retargeted` in the log on a stalled seek.
- The volume curve's feel.

## Also still open from M1 to M3
See [m1-carryover.md](m1-carryover.md), [m2-carryover.md](m2-carryover.md) and [m3-carryover.md](m3-carryover.md).
