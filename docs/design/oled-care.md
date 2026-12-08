# OLED care: design

Date: 2026-12-04. **Status: built and accepted** (the owner checks passed on 2026-12-07, `acceptance/oled-care.md`). The owner approved the direction (idle fade to black, a stats fade, a pixel shift, one setting, on by
default). The rulings below are the orchestrator's reading of it, and the owner may override any of them. It refines
[playback-design.md](playback-design.md) and follows [m4-ui-states.md](m4-ui-states.md), whose rule that overlays keep Dolby Vision on
(M4 "Anti-goals", line 59; "DV safety", lines 269-273) governs here. **Build after M9 merges:** the setting lives in M9's `settings.json`.

## Intent

The owner watches on an OLED monitor and wants cheap protection against burn-in, as general caution. Marquee's own static pixels are the
risk: the paused card, the Finished card, the error card, the ready screen, the bar and the stats panel. OLED care does two things:
it fades a screen that has sat static for 3 minutes to black, and it moves Marquee's own overlays a few DIPs over time. Playback is never
touched. Success is that the owner never notices it, except a dark screen after a long pause.

## Goals, non-goals, anti-goals

**Goals**
- A static screen (paused, Finished, error, ready) with no input for 3 minutes fades, picture included, to black; any input wakes it at once.
- The stats panel, while playing, fades after 3 minutes without input.
- All of Marquee's overlay content drifts within ±3 DIP, one DIP at a time, so it is never in exactly one place for long.
- One setting, on by default, in the context menu.

**Non-goals**
- Moving or dimming the video. Detecting the monitor type, or reading Windows' own display-off timeout.
- A dim level or timeouts the owner can set (the times are constants; a Debug-only override exists for the dev driver).
- A screen saver, a clock or a "still here?" prompt.

**Anti-goals**
- **Never dim during playback.** Not the picture, not the bar, not the subtitles. Only the stats panel fades while playing.
- **Never steal the first key press in a way that surprises.** A key always does what it normally does; a mouse move or click never acts on a dark screen.
- Never knock the monitor out of Dolby Vision (see the check below). Never toggle Windows HDR.
- A timing-sensitive test (AGENTS.md hard rule). Every time rule takes the injected `TimeProvider`.

## Where things stand (checked against the code)

- **One idle rule exists.** `ScreenModel.IdleHide` is 2 s (`ScreenModel.cs:48`); the bar and cursor hide with it (`ScreenModel.cs:322`, `:325`).
  It is the active-playback hide, not this feature.
- **The static screens are the card, or the ready flag.** `Card` is `None | Paused | Finished | Error` (`ScreenModel.cs:5`); ready is a
  separate flag set by `SetReady` (`ScreenModel.cs:253`) from `MainWindow.xaml.cs:392` and `:598`, and is not in `ScreenState`.
- **Keep-awake is already released** when paused, ended or failed, or with no item (`DisplayAwake.cs:27-33`; merged in PR 14). So Windows'
  screen saver and display-off still work over a faded Marquee. OLED care never touches the hold.
- **The stats panel opens with `I`** (`MainWindow.xaml:18`, `OnStatsKey` at `MainWindow.xaml.cs:1505`, `ToggleStats` at `:1517`) or from the
  menu; it stays open across items.
- **There is no shared overlay layer.** Every overlay is added straight to the one root grid, ordered by `Canvas.SetZIndex` (the
  comment at `MainWindow.xaml:7-10`; `NoticeLine.cs:48`, `StatsPanel.cs:118`, `ReadyScreen.cs:75`, `TrackPanel.cs:59`). One translate on
  "the overlay root" therefore needs a new container.
- **The two dims are full-window and sit just above the picture** (`IntermissionCard.cs:55-58`, `FirstRunCard.cs:79`). They must not be
  inside a shifted layer, or a strip of the picture would show undimmed at one edge.
- **Two fills are attached to a window edge:** the bar's gradient (`BottomBar.cs:95`) and the track panel's 72% sheet
  (`TrackPanel.cs:51-58`). A shift could open a gap beside them, so they extend 4 DIP past the edge.
- **Input today.** Keys are accelerators on the root (`MainWindow.xaml:13-30`), so a key with no accelerator reaches nothing. A pointer
  move counts only if it really moved (`ScreenView.cs:242-253`). The menu has `MenuOwnsKeys` (`MainWindow.xaml.cs:1643`). The bar tracks
  an active drag (`BottomBar.cs:78`).
- **The menu** is `ContextMenuModel.Build` (`ContextMenuModel.cs:25-37`): Play, then Audio and Subtitles, then Open file and Full screen,
  then Copy debug info and Stats for nerds (a checked item).
- **Dev driver.** The `state` line is built at `MainWindow.DevScript.cs:400-403`; the steps are at `:188-243`. The driver sends no input
  (`MainWindow.DevScript.cs:16-24`), and Debug env vars are read once (`DevStatsAtLaunch`, `MainWindow.xaml.cs:1845-1850`).

## Approaches

**Fade.** The picture is a `MediaPlayerElement` that Media Foundation drives for Dolby Vision, with overlays laid above it.

| | A. A black layer above everything | B. Lower the video's brightness | C. Leave it to Windows |
|---|---|---|---|
| How | A full-window black `Border`, opacity 0 to 1 over about 2 s | Dim the player element or its tone mapping | Rely on the display-off timeout |
| Pros | Covers overlays and picture alike; pure XAML; no change to the video path | Keeps the video surface as it is | Nothing to build |
| Cons | A fully opaque cover over the video plane might change how DWM composes it, so it needs the DV check | No supported brightness control on the DV path; would not dim overlays | The user's timeout is often 10 minutes or never; no protection in between |
| | **Chosen** | Rejected | Rejected |

**Pixel shift.**

| | A. One translate on a new overlay layer | B. A translate per element | C. Shift the video too |
|---|---|---|---|
| Pros | One transform, one place, tested once. Everything inside moves together | No new container | Whole screen moves |
| Cons | Every overlay's constructor takes the layer; the two dims stay on the root | About 10 transforms to keep in step; easy to miss one | The video surface is sized to the monitor (`MainWindow.xaml:33-35`); moving it risks the DV path |
| | **Chosen** | Rejected | Rejected |

Chosen for the layer: `OverlayLayer`, a `Grid` on the root above the video. The dims stay on the root, as today, below it. Z-order is
unchanged: video, dims, the layer (holding everything else with its z-indexes).

## Rulings (orchestrator, owner may override)

| # | Ruling |
|---|---|
| R1 | **Static** means the Paused, Finished or Error card, or the ready screen (the first-run card sits on one of these). Anything else never fades the screen: playing, opening, retrying while playing. (Changed by buffering-fade-resume.md, 2026-12-08: a stall, the "Buffering…" line up with no card, is now a static `Buffering` scene, so it fades; see R2.) |
| R2 | **3 min** with no input in a static scene: the black layer fades in over about 2 s. A scene change (pause, Finished, error, ready) restarts the 3 min, so a pause never dims at once. (Changed by buffering-fade-resume.md, 2026-12-08: the `Buffering` scene takes **30 s** (`OledCare.BufferingIdle`) instead of 3 min, and wakes with `woke (playback)` when the line goes.) |
| R3 | **Wake:** any real mouse move, click, key or touch lifts the layer at once, with no fade out. A **move or click only wakes**: the click that wakes is swallowed, so it cannot press Close or Retry blind. A **key wakes and then does its normal action** |
| R4 | A scene that stops being static (Play from Windows' media keys, Watch again, a Retry, a dropped file) wakes it too (`playback`) |
| R5 | **Stats panel:** while playing with the panel open, 3 min with no input fades only the panel (about 1 s); any input restores it at once. It never closes the panel. A static scene covers it with the black layer instead |
| R6 | **Pixel shift:** all overlay content in `OverlayLayer`, never the video. A square ring of 24 whole-DIP positions between (-3,-3) and (3,3), one position every 2 min, so 1 DIP per step and 48 min a lap. Rounded to whole physical pixels |
| R7 | **A step is deferred, never skipped or doubled,** while a scrub or drag is in progress, and is taken when it ends. A step due while the screen is black is taken at once, unseen |
| R8 | **Setting:** "OLED care", on by default, a checked item in the context menu after Full screen, no accelerator. Stored in M9's `settings.json` as `"oledCare": true`. Off: no fade, no orbit, the shift returns to 0,0 at once |
| R9 | **Never fades while a menu is open** (`MenuOwnsKeys`). Opening or closing it is input |
| R10 | **Dolby Vision:** the black layer is built and checked over DV first. If it drops DV, the work stops there (the M4 rule) |
| R11 | The idle times, the step time and the fade length are constants; Debug builds may override the idle and step times from env vars |

**Why a key acts while a click only wakes (R3).** A key is deliberate: the person pressing Space on a dark screen knows what Space does,
and swallowing it would make the first press do nothing. The cost of acting is small and reversible (Space resumes, Esc leaves full
screen). A click is different: the screen shows no buttons, so the click's target is a guess, and a click on a dark Finished card would
close the player. A better rule would need a per-key list ("keys that are safe to act on") that rots as keys are added. The one rule
stays. **Open for the owner:** if the owner would rather every first press only wake, it is a one-line change in the model.

## States

```mermaid
stateDiagram-v2
    [*] --> Awake
    Awake --> Counting: scene is static, or stats open while playing
    Counting --> Counting: input, scene change (restart 3 min)
    Counting --> Black: 3 min, static scene (faded: reason)
    Counting --> StatsHidden: 3 min, playing with stats open (faded: stats)
    Black --> Awake: input (woke: mouse, click, key)
    Black --> Awake: scene no longer static (woke: playback)
    StatsHidden --> Awake: input (woke: any)
    StatsHidden --> Black: pause or end, then 3 min
    Awake --> Awake: care off (shift back to 0,0)
    note right of Black
        Black: the layer fades in over about 2 s,
        the model reports Dim at its start.
        Wake is instant.
    end note
```

The orbit runs beside it, on its own 2 min clock, in every state while care is on (R6, R7).

## Design

**Core: `Marquee.Core/Screen/OledCare.cs`, pure, no UI types.** It follows `ScreenModel`'s shape (`ScreenModel.cs:48-90`: one lock, timers
from the injected clock, a per-timer epoch, `Changed` raised outside the lock).

- Inputs: `SetEnabled(bool)`, `SetScene(Scene)` with `Scene` = `Playing | Paused | Finished | Error | Ready | Buffering | None`, `SetStatsOpen(bool)`,
  `SetMenuOpen(bool)`, `SetScrubbing(bool)`, and `Input(InputKind)` for `Mouse | Click | Key`.
- `Input` returns `Wake { WasBlack, Swallow }`. `Swallow` is true for a `Click` or `Mouse` that woke from black, never for a `Key`.
- Output, `OledState(Dim, X, Y)`, with `Dim` = `None | Black | Stats` and the shift in DIP. `Changed` fires when it changes.
- A log callback (`Action<string>`, as `DisplayAwake` takes) gets the lines below, transitions only.
- Constants: `IdleToDim` 3 min, `BufferingIdle` 30 s (added by buffering-fade-resume.md), `StatsIdle` 3 min, `OrbitStep` 2 min, `RingHalf` 3.

**App: `OledView`, a thin applier.** It owns the black `Border` (top z-order on the root, hit-testable only while black, so a click lands
on it and is swallowed) and the `TranslateTransform` on `OverlayLayer`, and applies the model's state: the 2 s opacity animation, the
instant wake, the stats panel's opacity, the shift (rounded to whole physical pixels at the window's scale, or text blurs).

**Input hooks.** The same real-move filter as `ScreenView.cs:242-253` on the root; a root `PreviewKeyDown` for any key (it runs before the
accelerators, so the wake comes before the action); `PointerPressed` for clicks and touch. `SetScrubbing` follows `BottomBar`'s drag.

**Log lines.** `oled: faded (<paused|finished|error|ready|buffering|stats>)`, `oled: woke (<mouse|click|key|playback>)`, `oled: care on`,
`oled: care off`. The orbit is not logged per step; steps appear only in the detailed `--log` lines. The launch logs `oled: care off` once
if the stored setting is off (an addition for bug reports, not in the rulings).

## Dev driver additions (Debug only)

- The `state` line gains `oled=<dim|awake> shift=<x,y>` (`dim` for either fade; `x,y` as `0,0`), after `awake=` at `MainWindow.DevScript.cs:403`.
- `MARQUEE_DEV_OLED_IDLE=<n>s` (default 3 min; it sets the 30 s stall idle too) and `MARQUEE_DEV_OLED_STEP=<n>s` (default 2 min), read once in Debug builds like
  `MARQUEE_DEV_STATS`, so a script does not wait 3 minutes. Release ignores both.
- A script step `wake <mouse|click|key>` calls the model's `Input`, the same call the hooks make (the driver sends no real input).
- `dev-run.ps1` keeps SDR clips for unattended runs. Nothing here touches Windows HDR.

## Tests (xUnit, `FakeTimeProvider`; no sleeps, no elapsed-time asserts)

`tests/Marquee.Core.Tests/Screen/OledCareTests.cs`:
- A static scene dims after exactly 3 min and not one tick before; Playing never dims after a day of fake time.
- Input restarts the count; each of `Mouse`, `Click`, `Key` wakes from Black. A scene change restarts the count (a pause at minute 10 of
  stillness does not dim at once).
- A `Click` that woke is swallowed, a `Key` is not, and a click when awake is not.
- Paused, Finished, Error and Ready each fade with their own log reason; a scene that turns non-static wakes with `playback`.
- Stats: playing with stats open gives `Dim.Stats` at 3 min; input clears it; with stats closed there is none; a pause turns it into
  a Black countdown; closing the panel clears it.
- An open menu blocks the fade; closing it restarts the count.
- Care off: no dim, shift 0,0, a fresh count when turned on again. A stale timer callback does nothing after a restart.
- Orbit: one step per 2 min exactly; every step moves at most 1 DIP in each axis, including the lap's wrap; the shift stays within ±3;
  a step during a scrub is deferred and taken once on `SetScrubbing(false)`, with no catch-up of several missed steps.
- The log lines, exactly, in order, and no per-step line.
- `ContextMenuModelTests`: the item is after Full screen and shows its checked state. The `SettingsStore` tests (M9) gain: `oledCare`
  defaults to true when the file is missing or unreadable, and a round trip.

The App has no tests (as M4 notes); `OledView` is covered by the dev run and the owner checks.

## Owner checks (acceptance-checks skill; results in `docs/acceptance/`)

1. **DV, the main one.** Add the black layer and the shift as `--overlay-check` phases first (the M4 pattern). Over a DV title: pause, wait
   for the fade, confirm the monitor's DV logo stays on, then wake and confirm it is still on. Repeat on HDR10 and SDR. If the layer
   drops DV, stop; a fallback to consider with the owner is a layer that stops just short of full opacity.
2. The fade looks even (no banding, no flash), and the wake is instant. The Finished and error cards fade the same way.
3. A 10-minute playback with the stats panel open and the mouse still: the panel fades, comes back on a move, and the picture never changes.
4. A key on a dark screen acts (Space resumes); a click only wakes.
5. Windows' own display-off still happens with Marquee faded (the hold is released).
6. The orbit: a bar or card left up across several steps never visibly jumps; the track panel and bar edges show no gap. The setting
   survives a restart, and turning it off returns the overlays to place.

## Files it will touch

- New: `src/Marquee.Core/Screen/OledCare.cs`, `src/Marquee.App/OledView.cs`, `tests/Marquee.Core.Tests/Screen/OledCareTests.cs`.
- `src/Marquee.Core/Screen/ContextMenuModel.cs` (the item and a `MenuAction`), and M9's `SettingsStore` (the `OledCare` key).
- `src/Marquee.App/MainWindow.xaml` and `.xaml.cs`: the `OverlayLayer`, the hooks, the toggle, wiring the scene and the menu.
- The overlay constructors that take the root: `ScreenView`, `BottomBar`, `NoticeLine`, `StatsPanel`, `TrackPanel`, `ReadyScreen`,
  `SubtitleOverlay`, `PictureOverlay`, `IntermissionCard` and `FirstRunCard` (their cards go in the layer, their dims stay on the root, and the
  dims look for the video there); `BottomBar` and `TrackPanel` for the edge fills.
- `src/Marquee.App/OverlayCheck.cs` (the new phases) and `MainWindow.DevScript.cs` (the state line, the `wake` step, the env vars).
- Docs: `docs/architecture.md`, `docs/open-items.md`, the `run-marquee` skill's dev-run notes, and the acceptance record.

## Build decisions

Built on the branch `oled-care`, after M9 and rebased over M10 and M11. These are the rulings the plan and its pre-flight settled,
and what the build found.

- **Dolby Vision gate (R10, owner, passed).** The black cover over a Dolby Vision stream (4K, with Atmos) kept the monitor's DV logo
  on during and after `black layer`, `near-black layer` and `shift`, with Windows HDR switched on at open and back off at close. An
  SDR clip returned cleanly after each phase. **HDR10 was skipped** (the owner had no title at hand); DV and SDR cover both ends.
  The cover therefore holds at **full opacity**: the 0.98 fallback was never needed (`acceptance/oled-care.md`, section 1).
- **Orbit start:** home (0,0), then a 3-step lead-in to (0,-3) and the clockwise ring. The ring excludes (0,0), so starting on it
  would jump up to 3 DIP.
- **Step timing:** each step re-arms the 2 min clock, so a deferred step is followed by a full 2 min.
- **Retry's reconnecting card is not static** (`SceneOf` gives `Playing`): R1 lists retrying as never fading, R4 lists a Retry as waking.
- **Static to static while black stays black** (a Paused card turning into the error card after a give-up): no one is watching, and
  waking would only show static pixels again.
- **A stats fade survives a scene change** until input or black (the design's `StatsHidden` to `Black` edge). No stats fade outside
  `Playing` (no item).
- **The cursor hides while black** (`ScreenModel.SetDark`; the design was silent): a still cursor is the static pixel OLED care is for.
- **Check modes: OLED care off and the setting untouched; scripted runs: on, setting untouched** (M9's `SettingsUntouchedWhy`), so
  a fade never lands in the middle of an owner check. A Debug build's own file is `settings-dev.json`.
- **The first-run card over a playing stream never fades** (R1 read literally; only the orbit moves it).
- **The update card (M10) is treated like the first-run card:** it sits on the scene under it and fades with it, even with a download
  under way, and any input wakes it. Its panel is in `OverlayLayer` (so it orbits and stays under the stats panel); its dim stays on
  the root.
- **The menu item is an optional `Build` argument** (the M9 pattern), so existing order tests stand; the App renders it as a
  toggle item whether it is ticked or not.
- **The setting is read on a worker at launch, and a toggle before the read wins;** saves run on the UI thread, in order.
- **One env var sets each time:** `MARQUEE_DEV_OLED_IDLE` sets both the static-scene idle and the stats idle; `MARQUEE_DEV_OLED_STEP`
  the orbit step.
- **A key wakes through two hooks:** a root `PreviewKeyDown` (never handled), and each root accelerator's `Invoked` as a fallback
  should `PreviewKeyDown` not reach the root with nothing focused. A second `Input(Key)` only restarts the count. The log cannot tell
  the two hooks apart: a key that acts (Space) changes the screen model first, but the scene change is only queued, so the
  accelerator's `Input(Key)` still finds the screen black and the log reads `woke (key)` either way. The real gap, were
  `PreviewKeyDown` not to reach the root, is a key with no accelerator (Shift, Ctrl, Alt, a letter): it would not wake the screen.
  Owner check 7 therefore presses Shift on a dark paused screen with nothing clicked.
- **Every press counts, handled or not** (`PointerPressed` with `handledEventsToo`); the press that wakes a black screen lands on the
  cover, which keeps it. A move that wakes still reaches the bar and the cursor.
- **The dev driver:** `wake <mouse|click|key>`, the two env vars (`<n>s`, whole seconds, at least 1; Debug only, never in a check
  mode) and the `oled=<dim|awake> shift=<x>,<y>` state fields, as in the section above. The scripted checks on an SDR clip (idle 5 s):
  paused fades once (`faded (paused)`), `wake click` swallows the click that lifts the black and the next one is a normal click, Play
  wakes (`woke (playback)`), playing adds no fade, the Finished card fades (`faded (finished)`), and with a 10 s step the shift moves
  1 DIP per step with the bar's gradient reaching every edge.
