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
13-phase cycle on DV, on the merged build. Asked afterwards, the owner confirmed that phases 1 to 10 also held in this run
(2026-12-05).

**Ruling (plan Task 3, Step 3):** DV holds at full opacity, so the cover keeps its full-opacity hold. No 0.98 fallback is
needed.

## 2. Mouse input with the overlay layer

The overlay layer has no background, so empty areas must not take clicks. A normal Debug run on the SDR clip:

| Input | Result |
|---|---|
| A click on the picture pauses, and a second click plays | ✅ |
| A double-click toggles full screen | ✅ |
| A right-click opens the menu | ✅ |

## 3. Owner checks (Task 9)

Run on 2026-12-07, on `main` at the OLED care merge, as a Debug build on the owner's OLED monitor, with the owner at the screen,
through the `acceptance-checks` skill. A Debug build writes `settings-dev.json`, never the installed player's `settings.json`.
The idle time was shortened with the Debug-only `MARQUEE_DEV_OLED_IDLE` (15 to 30 s instead of 3 min; the orbit step to 10 s in
one run) so each fade came in seconds; the fade itself, the wake and the cover are the same code at any length. Every result
below was also read from the run's log (`oled: faded (…)`, `oled: woke (…)`, `display: …`, `menu: …`, `settings: …`), and the
logs were then deleted. Section 3b lists the runs.

**Result: all 9 checks pass.** HDR10 (check 1's "same on HDR10") was not run, as in section 1: the owner had no HDR10 title; DV
and SDR cover both ends.

| # | Check | Result |
|---|---|---|
| 1 | **The full 13-phase `--overlay-check` on a DV title, on the merged build:** the DV logo holds in every phase (one row per phase: none, buffering line, subtitle line, bottom bar, bar while scrubbing, notice line, paused, title block, finished, error, black layer, near-black layer, shift). Then Dolby Vision over the real fade: a DV title paused; after 3 min the fade; the DV logo stays on; wake; still on. The same on HDR10 and SDR | ✅ DV logo held in all 13 phases (run D1; HDR switched on at open, back off at close). Over the real fade on DV (run D2): paused, black after 30 s, the DV logo stayed on; woken by the mouse, still on. SDR: run S1. HDR10 not run (no title) |
| 2 | The fade looks even (no banding, no flash) and the wake is instant. The Finished and error cards fade the same way; the cursor is gone while black and back on the first move | ✅ Even, no banding or flash, instant wake (owner), on the paused card (D2), the Finished card (S1) and the error card (E1). The log shows `cursor=hidden` while black and `cursor=shown` at each wake |
| 3 | 10 min of playback with the stats panel open and the mouse still: the panel fades, returns on a move, and the picture never changes | ✅ Agent part in 3a (run A). Owner run S2: `stats: shown (I)`, `oled: faded (stats)` 15 s later while playing, `oled: woke (mouse)` on a real move; the picture kept playing |
| 4 | On a dark paused screen, Space resumes (the key wakes and acts); on a dark Finished card, a click only wakes and nothing closes | ✅ On DV (D3): black paused screen, Space logged `oled: woke (key)` and playback resumed at once. The Finished-card click: check 8 |
| 5 | Windows' own display-off still happens over a faded Marquee (the keep-awake hold is released) | ✅ Agent part in 3a (run A). On mains power this PC never turns the display off; its Blank screen saver (60 s) is what blanks it. Run E1: the error card faded at 15 s and the screen saver started 72 s after the last input (read with `SPI_GETSCREENSAVERRUNNING`), over the faded Marquee |
| 6 | The orbit: a bar or card left up across several steps never visibly jumps; the track panel's and the bar's edges show no gap; the ready screen also fades; turning OLED care off in the menu puts the overlays back at once | ✅ No visible jump across 4 orbit steps on a paused DV card and bar (D3, owner). The ready screen faded (R1: `oled: faded (ready)`). The menu toggle logged `oled: care off` at once (R1); that the shift returns to 0,0 is pinned by the model's tests and run B2 in 3a. The edges were checked by the scripted snaps during the build |
| 7 | **A key with no accelerator reaches the root with nothing focused.** On a dark paused screen with nothing clicked yet, press **Shift** (or Ctrl), a key with no accelerator. If the screen wakes (`oled: woke (key)`) and stays paused, `PreviewKeyDown` reaches the root. If it stays black, only the accelerator fallback works, so only keys with an accelerator wake the screen, and the hook needs a fix. Space is no test: the log reads `woke (key)` whichever hook fired (check 4 covers Space) | ✅ Run S3, with no click or double-click at all (only F and Space): the paused screen went black, Shift logged `oled: woke (key)` and it stayed paused. Shift has no accelerator, so `PreviewKeyDown` reaches the root. Two earlier runs (S1, S2) passed too, but each had a click first |
| 8 | **A click on a black screen only wakes it, on real hardware.** Click on a dark Finished card where Close sits: the screen wakes, the card stays, nothing closes. Also a touch, if the monitor has one. **Owner's question (double-click):** on a dark Finished card with the pointer over Close, double-click. The first click wakes and is swallowed; the second lands on the now-visible Close and can close the player before the card has been seen. Is that acceptable, or should the cover stay hit-testable for the system double-click time after a wake? | ✅ Run S1: a click where Close sits on a black Finished card logged `oled: woke (click)`; the card stayed and the player stayed open (owner and log). **Owner's answer (2026-12-05):** the double-click behaviour is acceptable, so the cover keeps no extra hit-test window |
| 9 | **A stored "off" survives a restart.** Turn OLED care off in the menu, close, and open Marquee again: the menu item is unticked, the log has `oled: care off` exactly once at launch, and nothing fades or moves | ✅ Agent part in 3a (runs B and C). Owner runs R1 and R2: the menu turned it off (`settings: oledCare=false saved`); after the restart `oled: care off` was logged once at launch, nothing faded in 30 s on the ready screen, and the menu item was unticked. The owner then turned it back on from the menu (`oledCare=true saved`) |

### 3a. Unattended parts (2026-12-07)

On `main` at the OLED care merge, as a Debug build on a generated 720p SDR test clip (3 min). Nothing was sent as input,
and the owner's Windows HDR setting was never touched. OLED care's timings were shortened with the Debug-only
`MARQUEE_DEV_OLED_IDLE` and `MARQUEE_DEV_OLED_STEP`. The logs were read, then deleted.

| Run | Setup | What the log showed | Result |
|---|---|---|---|
| A | Scripted (`MARQUEE_DEV_SCRIPT`), stats panel open at start (`MARQUEE_DEV_STATS=1`), idle 10 s, step 3 s; playing to 50 s, then paused | While playing: `oled: faded (stats)` three times, each after 10 s with no input; each scripted `wake mouse` (the model's own input) brought the panel back (`oled: woke (mouse)`, `was black false`). Every `state` line kept `playing=true` and `awake=true` with the same `video=` rectangle, and the position kept advancing. Paused: `display: released (paused)`, then `oled: faded (paused)`; the `state` lines while black read `awake=false oled=dim`. `wake key` woke it (`was black true, swallowed false`) and left it paused; `play` held the display again (`display: kept awake (playing)`). 30 orbit steps were logged; the picture rectangle never moved | ✅ |
| B1 | `settings-dev.json` holding `"oledCare": false`, no script, no source (ready screen), idle 5 s, step 2 s, 20 s | `oled: care off` exactly once at launch; no `oled: faded`; no `oled: shift`; no `settings:` line (nothing was rewritten) | ✅ |
| B2 | The same stored off, with the clip playing, 15 s | `oled: care off` exactly once; no fade, no orbit step | ✅ |
| C | Control: no settings file (care on by default), no source, 20 s | `oled: faded (ready)` after 5 s and 9 orbit steps, so B1's silence is the stored setting at work | ✅ |

`powercfg /requests` needs an elevated prompt, so it was not run; the released hold is read from the log and the `state` line.

### 3b. The owner runs (2026-12-07)

| Run | Source | Setup | What it covered |
|---|---|---|---|
| D1 | A 4K Dolby Vision stream with Atmos, from Stremio's local server | `--overlay-check`, the 13 phases of 10 s | Check 1: the DV logo in every phase |
| D2 | The same stream | A normal launch, idle 30 s | Check 1 over the real fade; check 2 on the paused card |
| D3 | The same stream | Idle 30 s, orbit step 10 s | Check 4 (Space), check 6 (the orbit by eye) |
| S1 | A generated 1080p SDR test clip (75 s) | Idle 20 s, orbit step 10 s | The Finished card's fade (check 2), the click on Close (check 8) |
| S2 | A generated 720p SDR test clip (6 min) | Idle 15 s | The stats panel by key and mouse (check 3) |
| S3 | The same clip | Idle 15 s, no clicks | Shift on a dark paused screen (check 7) |
| R1 | No source (ready screen) | Idle 15 s | The ready screen's fade and the menu toggle (checks 6, 9) |
| R2 | No source | Idle 15 s, OLED care stored off | The restart (check 9) |
| E1 | A missing local file (error card) | Idle 15 s | The error card's fade (check 2), Windows' screen saver over it (check 5) |