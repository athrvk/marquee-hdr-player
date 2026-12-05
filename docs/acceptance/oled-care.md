# OLED care acceptance

Branch `oled-care`, Debug build, on the owner's OLED monitor with the owner at the screen. Titles and stream addresses stay
outside the repo. Logs were read, then deleted.

## 1. DV under the black cover

`--overlay-check`, 13 phases of 10 s. The three OLED phases are `black layer` (the cover at full opacity), `near-black layer`
(0.98) and `shift` (the overlays, the paused card and the bar, nudged a few DIPs between the ring's corners; the video never moves).

| Run | Title (described) | Check | Result | Notes |
|---|---|---|---|---|
| 1 | A 4K Dolby Vision stream from Stremio's local server, with Atmos | DV logo during and after `black layer` | ✅ | The monitor's DV logo stayed on during the phase and after the next one started |
| 1 | | DV logo during and after `near-black layer` | ✅ | |
| 1 | | DV logo during and after `shift` | ✅ | |
| 1 | | Auto-HDR | ✅ | The log shows Windows HDR switched on at open and back off at close |
| 2 | HDR10 title | The picture returns cleanly after each phase | Skipped | The owner had no HDR10 title at hand. DV (run 1) and SDR (run 3) cover both ends |
| 3 | A generated 1080p SDR test clip | The picture returns cleanly after each phase | ✅ | No leftover dimming, offset or flicker |

**Note:** today's run recorded only the three OLED phases and auto-HDR. Since then every overlay sits in the shifted layer
(preflight ruling O6), and the branch was rebased onto M10 and M11. Owner check 1 in section 3 therefore repeats the full
13-phase cycle on DV, on the merged build.

**Ruling (plan Task 3, Step 3):** DV holds at full opacity, so the cover keeps its full-opacity hold. No 0.98 fallback is
needed.

## 2. Mouse input with the overlay layer

The overlay layer has no background, so empty areas must not take clicks. A normal Debug run on the SDR clip:

| Input | Result |
|---|---|
| A click on the picture pauses, and a second click plays | ✅ |
| A double-click toggles full screen | ✅ |
| A right-click opens the menu | ✅ |

## 3. Owner checks (Task 9, pending)

To run on the owner's monitor with the owner at the screen, through the `acceptance-checks` skill. A Debug build writes
`settings-dev.json`, never the installed player's `settings.json`; a Release build writes the real file, so leave OLED care on (or
as wanted) when done.

| # | Check | Result |
|---|---|---|
| 1 | **The full 13-phase `--overlay-check` on a DV title, on the merged build:** the DV logo holds in every phase (one row per phase: none, buffering line, subtitle line, bottom bar, bar while scrubbing, notice line, paused, title block, finished, error, black layer, near-black layer, shift). Then Dolby Vision over the real fade: a DV title paused; after 3 min the fade; the DV logo stays on; wake; still on. The same on HDR10 and SDR | |
| 2 | The fade looks even (no banding, no flash) and the wake is instant. The Finished and error cards fade the same way; the cursor is gone while black and back on the first move | |
| 3 | 10 min of playback with the stats panel open and the mouse still: the panel fades, returns on a move, and the picture never changes | |
| 4 | On a dark paused screen, Space resumes (the key wakes and acts); on a dark Finished card, a click only wakes and nothing closes | |
| 5 | Windows' own display-off still happens over a faded Marquee (the keep-awake hold is released) | |
| 6 | The orbit: a bar or card left up across several steps never visibly jumps; the track panel's and the bar's edges show no gap; the ready screen also fades; turning OLED care off in the menu puts the overlays back at once | |
| 7 | **A key with no accelerator reaches the root with nothing focused.** On a dark paused screen with nothing clicked yet, press **Shift** (or Ctrl), a key with no accelerator. If the screen wakes (`oled: woke (key)`) and stays paused, `PreviewKeyDown` reaches the root. If it stays black, only the accelerator fallback works, so only keys with an accelerator wake the screen, and the hook needs a fix. Space is no test: the log reads `woke (key)` whichever hook fired (check 4 covers Space) | |
| 8 | **A click on a black screen only wakes it, on real hardware.** Click on a dark Finished card where Close sits: the screen wakes, the card stays, nothing closes. Also a touch, if the monitor has one. **Owner's question (double-click):** on a dark Finished card with the pointer over Close, double-click. The first click wakes and is swallowed; the second lands on the now-visible Close and can close the player before the card has been seen. Is that acceptable, or should the cover stay hit-testable for the system double-click time after a wake? | |
| 9 | **A stored "off" survives a restart.** Turn OLED care off in the menu, close, and open Marquee again: the menu item is unticked, the log has `oled: care off` exactly once at launch, and nothing fades or moves | |
