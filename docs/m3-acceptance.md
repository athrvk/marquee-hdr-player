# M3 acceptance: tracks and subtitles

Owner-in-the-loop checks for milestone 3, run on 2026-11-30 with the owner at the PC. Sources:
- a generated 90 s SDR clip (H.264, 4 audio tracks, 5 text subtitle tracks including a forced ASS and a two-speaker ASS track);
- a Dolby Vision + Dolby Atmos stream from the local Stremio server, with English Atmos, Russian Atmos and Ukrainian 5.1 audio and
  6 text subtitle tracks.

Each result is the owner's report, cross-checked against the `--log` output.

## Dolby Vision and Atmos

| Check | Result | Evidence |
|---|---|---|
| Auto pick | ✅ English Dolby Atmos, subtitles off | Log: `initial=off (audio English · Dolby Atmos)` |
| Dolby Vision | ✅ DV logo on the monitor | Owner |
| Atmos | ✅ Atmos in the headphones | Owner |
| Auto-HDR | ✅ HDR switched on at open, back off on close | Log: `switched … on`, `switched … back off` |
| Audio switch while playing | ✅ English Atmos → Russian Atmos → Ukrainian 5.1 → English Atmos; DV stays on | Log: three `audio switched to stream N` |
| Subtitles over DV | ✅ Readable and comfortable | Owner |
| Panel over DV | ✅ Comfortable; DV stays on | Owner |
| Close | ✅ Every teardown step `done` | Log |

## Panel and subtitles (SDR clip)

| Step | Result | Notes |
|---|---|---|
| Auto pick on the clip | ✅ English DD+ 5.1 with the forced English track | Log: `initial=English (Forced)` |
| 1. `A` opens and closes the sheet; ←/→ swallowed while open; holding `A` | ✅ | |
| 2. ↑/↓/Enter with the panel closed do nothing | ✅ | |
| 3. Audio switch; subtitles follow the audio | ✅ | |
| 4. An explicit subtitle pick sticks across a later audio switch | ✅ | Log: `the user's pick sticks` |
| 5. Switch while a line is showing | ✅ | |
| 6. Seek while a line is showing: clears, then the right line returns | ✅ | Log: `current cues cleared` |
| 7. Skip pressed during a switch | ✅ | The local switch took about 0.15 s, so the skip landed right after it. The queue itself was seen in another run (`queued behind the audio switch`) |
| 8. Paused pick, then a skip, then play | ✅ | Log: the switch applied on Play, then `queued seek -> …` |
| 9. Mouse: hover, click to pick, click outside to close; Esc | ✅ | |
| 10. Two speakers at once | ❌ → fixed | Only the newer line showed. Fixed before merge: the router shows every active cue, oldest first, at most 2 lines. **Owner recheck pending** |
| 11. Look of the sheet and text | ✅ | |
| 12. Close mid-playback | ✅ | Every teardown step `done` |

## Paused switch on the DV stream

The paused audio switch applied on Play each time. Pausing itself was unreliable: Marquee had no pause key, and Windows' media controls
(media key, the Quick Settings media card, the headset) delivered play/pause pairs 1–2 s apart, with Stremio open as well. Marquee never
pauses by itself outside `--overlay-check`.

The owner asked for **Space: play/pause**, brought forward from M4. It's in, and the **owner recheck is pending**: pause with Space, pick
an audio track, press Space again.

## Owner notes

- After a paused pick, the subtitle line only changes on resume. That's the paused-switch ruling: a switch made while paused takes effect
  on Play. A plain ←/→ while paused updates the line straight away.

## Pending

| Check | Status |
|---|---|
| Two speakers show both lines | Owner recheck after the fix |
| Space pauses and plays; a paused pick applies on Space | Owner recheck |
| PGS-only file, a 20+ subtitle-track file, `--overlay-check` with the panel, a non-seekable source | Not run this session; clips are easy to regenerate |
