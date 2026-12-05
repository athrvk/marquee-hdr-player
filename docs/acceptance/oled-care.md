# OLED care acceptance

Branch `oled-care`, Debug build, on the owner's OLED monitor with the owner at the screen. Titles and stream addresses stay
outside the repo. Logs were read, then deleted.

## 1. DV under the black cover

`--overlay-check`, 13 phases of 10 s. The three OLED phases are `black layer` (the cover at full opacity), `near-black layer`
(0.98) and `shift` (the picture nudged a few pixels between the corners).

| Run | Title (described) | Check | Result | Notes |
|---|---|---|---|---|
| 1 | A 4K Dolby Vision stream from Stremio's local server, with Atmos | DV logo during and after `black layer` | ✅ | The monitor's DV logo stayed on during the phase and after the next one started |
| 1 | | DV logo during and after `near-black layer` | ✅ | |
| 1 | | DV logo during and after `shift` | ✅ | |
| 1 | | Auto-HDR | ✅ | The log shows Windows HDR switched on at open and back off at close |
| 2 | HDR10 title | The picture returns cleanly after each phase | Skipped | The owner had no HDR10 title at hand. DV (run 1) and SDR (run 3) cover both ends |
| 3 | A generated 1080p SDR test clip | The picture returns cleanly after each phase | ✅ | No leftover dimming, offset or flicker |

**Ruling (plan Task 3, Step 3):** DV holds at full opacity, so the cover keeps its full-opacity hold. No 0.98 fallback is
needed.

## 2. Mouse input with the overlay layer

The overlay layer has no background, so empty areas must not take clicks. A normal Debug run on the SDR clip:

| Input | Result |
|---|---|
| A click on the picture pauses, and a second click plays | ✅ |
| A double-click toggles full screen | ✅ |
| A right-click opens the menu | ✅ |
