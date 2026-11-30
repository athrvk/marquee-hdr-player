# M4 acceptance (owner checks)

Branch `m4-ui-states`. Owner at the PC, Dolby Atmos for Headphones as the default output.

## Gate (plan Task 4), 2026-11-30

### Overlay check over Dolby Vision

`--overlay-check` on a DV 8.1 + E-AC-3 Atmos stream from Stremio's local server. Auto-HDR switched HDR on at start and back off on
close.

| Phase | DV stayed on | Text comfortable |
|---|---|---|
| 1 nothing | ✅ | ✅ |
| 2 buffering line | ✅ | ✅ |
| 3 subtitle line | ✅ | ✅ |
| 4 bottom bar | ✅ | ✅ |
| 5 bar while scrubbing | ✅ | ✅ |
| 6 notice line | ✅ | ✅ |
| 7 paused (dim, card, chips, bar) | ✅ | ✅ |
| 8 finished card | ✅ | ✅ |
| 9 error card | ✅ | ✅ |

Owner: "i like the minimal UI". One change asked: the subtitles button goes **before** the remaining time on the bar (owner ruling,
recorded in the design).

### Volume by ear

`--volume-check` (6 s each: 100%, 40%, 100%, muted, unmuted).

| Route | Source | 40% quieter | Mute silent |
|---|---|---|---|
| Compressed (Dolby's decoder) | the same E-AC-3 Atmos stream | ✅ | ✅ |
| PCM (FFmpeg decodes) | a generated SDR clip with FLAC audio | ✅ | ✅ |

`MediaPlayer.Volume` and `IsMuted` work on both routes, so M4 uses them; no output-device fallback is needed.

Owner: 40% "felt like just 70%". `MediaPlayer.Volume` is linear in amplitude, so the volume keys use a perceptual curve (see the
design's "Other keys and mouse"). To be judged at the final M4 acceptance.

## Final acceptance, 2026-12-01

On the same DV 8.1 + E-AC-3 Atmos title (3 audio tracks, 6 text subtitle tracks), at the PC.

| Check | Result |
|---|---|
| Bar on mouse move, fade after 2 s still, remaining ↔ total | ✅ |
| Space, click, double-click (no pause left behind), F, Esc | ✅ |
| ← 5 s, → 10 s; ↑/↓ volume (cubic curve); M | ✅ |
| Panel (T and the bar's button), click outside closes only | ✅ |
| A / S / C with notices | ✅ (the forced Russian track has 12 lines in 30 min; not judged, owner waived) |
| Hover, click, drag-and-release scrubbing; Finished and Watch again | ✅ |
| Retry after a real give-up (Stremio suspended): "Reconnecting…", Retry greyed, Close live; recovers at the failure point on resume | ✅ DV stayed on, first frame was the right scene |
| "Esc" tooltip gone; tooltips on the bar buttons | ✅ |
| Premium polish of the bar and cards, one hover style for every control, the 4K chip | ✅ |
| Overlay check over DV with the polished visuals (all 9 phases) | ✅ |
| Full screen without rebuilding the video surface (stall ~100–175 ms → ~40–60 ms, measured in SDR); DV logo in a window | ✅ |
