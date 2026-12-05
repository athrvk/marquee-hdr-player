# Marquee: Store screenshots (plan)

The Store wants at least 1366x768. Nothing here shows a real title or a copyrighted frame, and no shot claims Dolby Vision or Atmos on screen (an SDR clip can't show a DV badge; the features text carries those claims).

## The clip

Generate SDR clips with the ffmpeg CLI (as `SyntheticClips` does), never into the repo:

- sources `testsrc2`, `mandelbrot` and `gradients`, H.264 at 1920x1080, `yuv420p`;
- audio: E-AC-3 5.1 and AAC stereo, with language tags;
- an SRT sidecar next to the clip, and optionally an embedded text subtitle track;
- the invented name `Lanternfield.S01E02.Glass.Harbour.mkv`.

A scripted run (`dev-run.ps1`) does no Cinemeta lookup, so the cards show the cleaned file name. A shot taken by hand does look up the name: the owner checks the card shows the cleaned file name, not a matched title or synopsis. If the invented name ever matches, change it.

## The six shots

| # | Shot | Caption (one line) | Who takes it |
|---|---|---|---|
| 1 | The ready screen with the first-run card (start with no source) | Set up once, then Stremio plays in Marquee. | Owner, by hand |
| 2 | The bar while playing | A minimal screen: the picture, and a thin bar when you move the mouse. | Owner, by hand |
| 3 | The paused card: title, episode line, track badges | Pause for a small card with the details. | The dev driver (`snap` pauses) |
| 4 | The audio and subtitles panel with several tracks | Pick audio and subtitle tracks, or let Marquee choose. | Owner, by hand |
| 5 | The stats-for-nerds panel (the stats key on a playing SDR clip) | Stats for nerds, one key away. | Owner, by hand |
| 6 | The right-click menu | Everything within reach of a right-click. | Owner, by hand |

Shot 5 can't be taken by the driver: `dev-run.ps1` strips `MARQUEE_DEV_STATS`, and no script step opens the panel.

## The driver run (shot 3)

Debug build, SDR clip under `%TEMP%`, through `.claude/skills/run-marquee/dev-run.ps1`, one run, with this script:

```
window 1920x1080
at 5 snap paused-card
quit
```

The PNG is never committed. Open it and check that it shows the paused card with the invented title, then hand it to the owner with the others.

The driver's PNG is the whole window (the title bar included) and has the clip's timecode burned in, so it is not exactly 16:9 (the first draft was 2902x1676). It meets the 1366x768 minimum. For a tidier listing, the owner may retake shot 3 by hand at 16:9.
