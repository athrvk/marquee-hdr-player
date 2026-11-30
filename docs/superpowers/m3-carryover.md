# M3 → M4+ carry-over

Deferred from M3's task reviews, its whole-branch review and the controller's rulings. None of them blocked the M3 merge.

## Decisions (rulings, not bugs)

| Ruling | What it means for the owner |
|---|---|
| **Subtitles after a long forward seek** | A forward seek into territory not yet read doesn't show the cue that began before the landing keyframe, so up to one line is missed. One way to fix it: on each seek, a short read of subtitles only, from before the keyframe. |
| **Paused audio switch** | A switch picked while paused applies on Play. Marquee doesn't force it, because forcing needs a racy paused seek. |
| **A pick after the media ended** | Held until Play, like a paused pick. |
| **Two or three seeks per switch** | Accepted. Media Foundation drives them (Starting, switch, Starting); each costs a network seek. |
| **Picture subtitles (PGS, VobSub)** | Not supported yet. They are counted, not listed. |
| **Styled ASS** | Positioning, signs and karaoke come later. ASS is shown as plain text. |
| **Second-language fallback** | A fallback to the next language in the Windows language list, as Apple TV has it, was offered to the owner and not requested. |

## Subtitles
- **`DecodedCue.Generation` can be mislabelled.** `OnSubtitlePacket` re-reads the pump generation instead of taking the one `Feed`
  checked, so a cue read just before a seek can carry the new generation. Only test checks read it (they can pass vacuously, never fail
  falsely). Fix: pass the read generation into the sink.
- **Cue replay:** it holds the cue lock while it runs, `Dispose` waits for it, and it ignores `_disposed`.
- **The throwing-handler test** covers the replay path only.
- **`CueFeed` class and the sink lane's dummy capacity:** tidy-ups.
- **Cue logging is per track.** `--log` logs every cue on every track, which floods the log with 25 tracks. Log only the presented track.
- **`ClampToOrigin`** belongs with the cue timing, and `SubtitleOverlay.Show`'s doc says "any thread".
- **Open-ended cue re-entry order.** After a seek, if Media Foundation re-enters a track's cues out of order, a cue without a duration
  joins the next cue instead of being replaced by it (`CueRouter.Enter`). Only tracks whose cues have no duration.
- **A cue whose exit never arrives** stays on screen until newer cues push it out or a seek clears it. No path that loses an exit is
  known.
- **The open-ended flag is tested at the factory only** (`SubtitleCue.FromDecoded`); the source's decode path and the App's `:open` id
  suffix aren't.

## Audio switching and skips
- **A third Media Foundation seek can be taken for a queued skip's landing.** If Media Foundation adds a third Starting after
  `AudioSwitched` just as `EndAudioSwitch` issues a queued skip, that landing clears the in-flight flag early, so two seeks can be in
  flight. M2 handles superseding seeks, so this is minor.
- **The in-flight landing timeout also ends a fresh switch hold** (`SkipCoalescer.Clear` drops the switch).
- **`AudioSwitched` is raised even when the swap never ran.** Harmless: it ends the hold.
- **The panel and the subtitle choice aren't reconciled when a switch hold ends without the switch.** The pick runs
  `selection.PickAudio` at once; if no `AudioSwitched` follows (no Play after a pick at the end, or the setter raced), the tick and the
  followed subtitle show the new track while the old one plays. Fix: on `AudioSwitchEnded`, reset the selection's audio to
  `SelectedAudio` and re-run the rule, unless the subtitle pick is explicit.
- **`PickAudio` is silent when `CanSwitchAudio` is false.**
- **Duplicated `Press` branches** in `SkipCoalescer`.

## Tracks and ranking
- **TrueHD Atmos is detected only from the title.** FFmpeg 6.1+ may report the Atmos profile (30) for TrueHD too when stream info is
  decoded. Consider "TrueHD and (profile 30 or title)". Unverified with FFmpeg 8.
- **Norwegian codes don't match each other** (`nb`, `no`, `nn`; `nob`, `nor`). A `nb-NO` user with `nor` tracks gets foreign-language
  behaviour. Fix: an alias table for macrolanguages (the neutral-culture three-letter map).
- **Partial titles:** when only some tracks in a colliding group have titles, the whole group falls back to `#n` (undocumented and
  untested).
- **`AudioOption.Route` is never read.** Remove it.

## App
- **One subtitle-track failure fails the whole playback.** An exception from `new TimedMetadataTrack` or
  `ExternalTimedMetadataTracks.Add` for one track disposes the source. Wrap each track in its own try/catch. Files with 20-30 subtitle
  tracks are common.
- **The media source and the playback item are never disposed** (on close during open, and at teardown), and the cue lambdas are
  never detached. The process exits on close, so this is minor. `Source` isn't cleared either.
- **Space play/pause was brought forward from M4 for M3 acceptance;** click-to-pause and the rest of the M4 keys are still M4.
- **Space before the player has a source** (during the HDR wait) calls `Play()` on an empty player: harmless. Ignored presses log
  nothing.
- **Panel details:** `PanelKey` re-renders, getter side effects, brushes, the glyph and the `MoveFocus` precondition.

## Tests
| Item | Note |
|---|---|
| **`SubtitleCueTests.An_image_subtitle_track_yields_no_cues_and_playback_ends_normally` failed once in a full run and passed on rerun** | "Ended past the clip's length": MediaEnded reported 5.88 s for the 4.021 s clip, about 11 s into the run, under the suite's start-up load. Under CPU load alone it ends at exactly 4.021 s every time, so 5.88 s looks like MediaEnded read off a still-running clock. Not reproduced. Neither the test nor M2's `AssertPlayedToEnd` changed in the M3 fix wave. Watch it. |
| **M2 `SeekTests` tags samples with an epoch counter** | The same race M3 fixed in `TrackOpenTests`: tag by `ServedSample.Generation` and the `SeekReported` generation. |
| **M2 real-time MediaPlayer tests race the clip end** | Offer them the M3 end pin: `StallableSource.PinEnd` (byte level) or the spike rig's `PinVideoAt` (sample level). With Matroska, pin before the last keyframe. |
| **Label tests assume an English UI culture** | `PanelModelTests`, `TrackRankingTests` and `TrackSelectionTests` assert "English · …" without pinning `CurrentUICulture`. Only `LanguageTagTests` pins it. |
| **Missing ranking tests** | An untagged subtitle track, and a track that is both forced and default. |
| **Selection-mismatch guard can pass vacuously** | Also assert that "reading the selected audio descriptor failed" is absent (cheap). |
| **No pump test for a superseding seek or a phantom after a swap** | Correct by construction (the bound swap survives a newer seek and an interrupted callback). Worth a test in M4. |
| **Idle decoder disposal is untested** | |
| **`Guard.ResultAsync` formats its message eagerly** | |
| **`QueuedSamples` after a switch** | A test hook that reports the old lane. |
| **The switch tests' `UntilAsync` polls every 10 ms** | Allowed: a condition wait under the 30 s guard. |
| **Spike rig:** `Rig.Dispose` swallows errors, its lambdas read `Position`, and the spike costs about a minute | |
| **Subtitle fixtures** | The subtitle default flags aren't asserted, and there are two ways to find the temp folder (`SubFile` and `Generate`'s subs argument). |
| **On machines without the Dolby decoder**, the dual-environment switch tests never exercise the compressed route | |

- **Playback tests under a concurrent DV session.** One full run during the owner's 4K Dolby Vision stream had 5 real-pipeline
  playback tests trip their 30 s hang guard; an idle re-run was clean. Likely shared decoder contention; re-run the suite during DV
  playback to confirm.
- **`CueRouterTests.An_exit_of_a_cue_that_is_not_current_leaves_the_text`:** the name predates the multi-cue router.

## Docs
- **`m3-spike.md` overstates the evidence.** "Both Startings carry the same P (asserted)": what is asserted is the same reported start.
  The same applies to its note on the order of the two Startings.
- **The SwitchStreams deferral is documented as "taken or not",** but "take none" is untested.

## To verify (owner)
- `AddCue` from the pump thread inside the WinUI (STA) process. The spike proved it on MTA threads only.

## Also still open from M1 and M2
See [m1-carryover.md](m1-carryover.md) and [m2-carryover.md](m2-carryover.md). M3 closed two M1 items: undecodable default audio falls
through, and impaired and commentary tracks are detected from the title.
