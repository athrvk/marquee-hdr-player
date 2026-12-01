# Marquee M4: UI states design

Date: 2026-11-30. **Status: approved by the owner (2026-11-30)**, with approach A, the owner rulings below, and the picks marked in
"Settled questions" at the end. It refines the binding spec [playback-design.md](playback-design.md) ("UI
(intermission design)", "Keys", milestone 4). Where they differ, the binding spec wins unless this document records an owner ruling.

## Intent

Marquee shows nothing but the picture until you need something (G3). M1–M3 built the engine, resilience, seeking, tracks, subtitles and
the panel. Today the only on-screen states are the "Buffering…" line, the subtitle line, the panel, and a plain centred error text.
Pausing shows nothing, the end of a film shows nothing, an error has no way out but closing the window, and the cursor never hides.

M4 makes every state of the playback screen look and behave the way Netflix and Apple's TV app do: minimal and simple, with the
functions people expect. Success is the owner watching a film start to finish, pausing, scrubbing, switching tracks from the keyboard,
losing the network and recovering, and reaching the end, without ever seeing clutter, a frozen screen, or a state with no way forward.
Dolby Vision must stay on throughout.

## Owner rulings (2026-11-30)

These change the binding spec; they are the owner's decisions.

1. **Approach A**: one screen model in Core, thin views in the app.
2. **Netflix and Apple's TV app are the standard** for look and behaviour. When the mouse moves, a bottom bar shows the progress line,
   the current time, the remaining (or total) time, and one button for the audio & subtitles panel. The bar stays up while paused.
   This relaxes the binding spec's anti-goal "nothing beyond a hairline while playing": like the hairline, the bar shows only after a
   mouse move and fades after 2 s still.
3. **Common player keys** instead of the spec's own: `A` cycles audio tracks (as in MPC-HC), `S` cycles subtitle tracks (MPC-HC),
   `C` turns subtitles on and off (YouTube). So `A` no longer opens the panel.
4. **Uneven skips:** → goes forward 10 s, ← goes back 5 s. The binding spec and M2 had ±10 s.
5. **The subtitles button sits before the remaining time** on the bar (owner at the DV gate, 2026-11-30: "the bottom bar cc should be
   before the remaining time").

## Goals

| State or input | What M4 delivers |
|---|---|
| Playing | Picture only (and subtitles). The cursor hides after 2 s still |
| Mouse moved | The bottom bar (progress line, current time, remaining time, panel button) and the cursor. All fade after 2 s still |
| Scrubbing | Hovering the progress line thickens it and shows a time label; click or drag on it to seek |
| Paused | The frame dims to about 45%. The intermission card (top-left) shows "PAUSED" and the chips; the bottom bar stays up |
| Buffering | Unchanged from M2: the "Buffering…" line and thin bar in the card's position, no dim while playing |
| Finished | A dimmed last frame with "Finished" and two actions: Watch again, Close. No up-next, no autoplay |
| Error | A card in the same style: a one-line cause, Retry and Close. Technical detail goes to the log |
| Track keys | `A` / `S` cycle audio / subtitle tracks, `C` turns subtitles on and off; a short notice line names the new choice |
| Other keys | Space or click: pause/play. ←: back 5 s, →: forward 10 s. F or double-click: full screen. Esc: leave full screen. T: panel. M: mute. ↑ / ↓: volume |

## Non-goals

- **M5 items:** the title, year, episode and synopsis (title chain, Cinemeta), resume and Home ("undo resume"), the first-run card, M3U
  registration and single instance.
- **Thumbnails while scrubbing:** held for a later milestone of their own (owner, 2026-11-30). Open points for that design: the
  network cost of fetching keyframes far ahead on a torrent-backed stream, a second software decoder kept apart from the DV path,
  and the cheap first step of previews only from already-downloaded parts.
- Settings of any kind, volume that persists between runs, chapter marks, up-next or autoplay, skip intro,
  playback speed, frame stepping, a previous-track key (Shift+A / Shift+S).

## Anti-goals

- Anything that knocks the monitor out of Dolby Vision mode. Every new element goes through the overlay check over DV before it ships.
- Clutter: no permanent control bar, and the bottom bar holds one button, no more. With the mouse still, a playing film shows only the
  picture and subtitles.
- A state with no way out, or a UI thread that waits on the network (G2: never freeze).
- Timing-sensitive tests (AGENTS.md hard rule). Every timed rule (the 2 s hides, the notice line) takes an injected `TimeProvider`.

## Where things stand (recon)

- **Overlays today:** `StatusOverlay` (buffering line, top-left), `SubtitleOverlay`, `TrackPanel` (the only one with a fade), and a
  centred `ErrorText` with no buttons. All are built in code over `MediaPlayerElement`.
- **The paused card exists only as mock-up data** in `OverlayCheck` (phase 4), which the owner already passed over DV in M1.
- **Keys today:** Space, ←/→ (±10 s through `SkipCoalescer.Step`), Esc (toggles full screen), `A` (panel), ↑/↓/Enter (panel only). A
  single click only closes the panel; double-click toggles full screen. Missing: click-to-pause, F, M, ↑/↓ volume, track cycling.
- **Errors today:** `PlaybackStatus.Error` with `ErrorMessages.From` friendly lines; `MediaFailed` can flash "Playback failed" before
  the cleaner source error; open failures can show an exception type name. No Retry exists, and a `MarqueeSource` is never re-created.
- **End:** `MediaEnded` only logs.
- **Resolution chip (owner request, 2026-12-01):** the chips list starts with a resolution chip from the coded video width: ≥ 7680 `8K`, ≥ 3200 `4K`, ≥ 2048 `2K`, ≥ 1280 `HD`, otherwise `SD`; no video or unknown width, no chip. Order: resolution, picture, audio, language.
- **Data for the card:** elapsed and total come from the player. Chips come from `source.Video` (`Dovi`, colour transfer), the selected
  audio (`Profile` 30 is E-AC-3 Atmos, channels, title) and the selected subtitle. There's no title data until M5.
- **Pattern:** UI-free logic lives in Core with tests (`PlaybackStatus`, `SkipCoalescer`, `CueRouter`, `PanelModel`); the app project
  has no tests.
- **Key conventions elsewhere:** Netflix: Space/Enter play/pause, ←/→ 10 s, ↑/↓ volume, F, Esc, M, S skips the intro. YouTube: K or
  Space, ←/→ 5 s, J/L 10 s, C captions on/off, F, M. VLC: B / V cycle audio / subtitles. MPC-HC: A / S cycle audio / subtitles. None
  has a common key for an audio & subtitles panel.

## Approaches

**A. One screen-state model in Core, thin views in the app.** *(Chosen by the owner.)*
- A UI-free `ScreenModel` takes the inputs (playback state, buffering line, error, ended, pointer moves, pointer over the bar, panel
  open) and the clock, and says what's on screen: dim or not, which card (none, paused, finished, error), the bottom bar, the cursor,
  the line thickened, the time label, and the notice line.
- A `CardModel` builds the card's chips and the bar's times from the source and the selection.
- A `TrackCycle` decides what `A`, `S` and `C` pick.
- The views only render. Every rule, including the 2 s hides and the click/double-click handling, is unit-tested with
  `FakeTimeProvider`.
- Trade-off: a few more Core types and some plumbing, but it follows `PlaybackStatus` and `PanelModel` and keeps the hard rule.

**B. Logic in each view, like `StatusOverlay` today.**
- Fastest to write, but the 2 s timers and the state precedence (error over finished over paused over buffering) would be scattered
  across views and untestable. It breaks the `TimeProvider` rule for timed logic.

**C. XAML visual states (`VisualStateManager`).**
- Declarative, but the rules still live in the app, untested, and they'd mix with today's code-built overlays.

## Design

### The screen

```
 ┌──────────────────────────────────────────────────────────────────────┐
 │ PAUSED                         ← card: only while paused             │
 │ 4K  DOLBY VISION  ATMOS  EN · CC  ← chips; the language chip: panel  │
 │ Volume 60%                     ← notice line (fades after 1.5 s)     │
 │                                                                      │
 │                              (picture)                               │
 │                                                                      │
 │                 English, second speaker   ← subtitles move up while  │
 │                                             the bar is showing       │
 │ ░░░░░░░░░░░░░░░░░░░░░░ soft dark gradient ░░░░░░░░░░░░░░░░░░░░░░░░░░ │
 │ ━━━━━━━━━━━━━━━━━━━━━━━━━━━●──────────────────────────────────────── │
 │ 0:42:10                                          [ ▤ ]    −1:08:31 │
 └──────────────────────────────────────────────────────────────────────┘
   current time                          panel button   remaining (click: total 1:50:41)
```

### State precedence

```mermaid
stateDiagram-v2
    [*] --> Playing
    Playing --> Paused: Space / click
    Paused --> Playing: Space / click
    Playing --> Buffering: 1 s of real starvation
    Buffering --> Playing: samples flow
    Playing --> Finished: MediaEnded
    Paused --> Finished: MediaEnded
    Finished --> Playing: Watch again
    Playing --> Error: source failed / MediaFailed
    Buffering --> Error: gave up (90 s)
    Error --> Playing: Retry succeeds
    Error --> Error: Retry fails
```

At most one card shows. Precedence: Error > Finished > Paused > Buffering line. The panel stays above everything and closes on Esc or
a click outside it, as in M3.

### Bottom bar, cursor and scrubbing
- **Showing:** any pointer move shows the cursor and the bar. After 2 s still, both fade (200 ms). The bar stays while paused, while
  the pointer is over it, and while the panel is open. In the finished and error states the bar hides and the cursor stays, because
  those cards have buttons. *(My call.)*
- **Look:** a soft dark gradient along the bottom edge (no solid band), the progress line, and small text in the card's type style.
  Subtitles move up while the bar shows, so they never sit under it. *(My call: Netflix and Apple do the same.)*
- **Times:** current time on the left. On the right, the remaining time as "−1:08:31"; a click on it switches to the total
  ("1:50:41") and back, for this playback only. *(My call: the owner asked for current, remaining and total; this shows all three
  without a second number on screen.)* Times under an hour drop the hour ("−8:31").
- **Panel button:** one icon button just before the remaining time (owner ruling 5; the Segoe Fluent subtitles glyph). A click opens
  and closes the panel. It's the only button on the bar.
- **Scrubbing:** hovering the progress line thickens it (about 3 px to 6 px) and shows a time label above the pointer. A click seeks
  there. A drag moves the label and the thumb, and seeks on release. *(My call: seek on release, so a drag never floods the network
  with seeks.)*
- **Engine prerequisite: seek retargeting** (M2 carry-over), its own task with its own review:
  - Only the pending-seek slot changes. The interrupt protocol in AGENTS.md stays as it is: the new target is set and `InterruptRead`
    is called under the one pump lock, and the seek is taken with `ClearInterrupt` under the same lock.
  - A seek issued while an earlier one hasn't landed (stalled in its read, or interrupted and waiting for its `Seek`) replaces the
    pending target. The pump lands once, on the newest target. The superseded seek's waiters complete with that landing.
  - It's proven causally: the source stays stalled for the whole test, and the landing is on the second target, never the first.
  - With `SkipCoalescer`: a scrub is an absolute target. It replaces any queued skip, and during an audio switch it queues like ←/→.
- While a seek is pending, the line shows the target position; the "Buffering…" line follows its usual 1 s starvation rule.
- Paused beats buffering, as today (AGENTS.md: buffering shows only "while not paused").
- **A held Play is not a pause** (M5 acceptance fix, 2026-12-01). Media Foundation holds a Play while a start waits on the network
  and keeps reporting Paused. After Play the paused card goes and the buffering line follows its 1 s rule; a second press pauses;
  the start landing plays by itself. See `PlayIntent` and architecture.md "The 1 s buffering rule".

### Paused (intermission card)
- The 45% dim layer plus the card at top-left, as approved in the M1 overlay check, now reading "PAUSED" and the chips. The times live
  on the bar, which stays up while paused, so the card doesn't repeat them. *(My call.)*
- Chips:
  - Picture: DOLBY VISION, HDR10 or none, from `source.Video`.
  - Audio: ATMOS, 7.1, 5.1 or STEREO, from the selected audio.
  - Language: "EN" plus "· CC" when subtitles are on. A click on it opens the panel, as the binding spec says.
- The title block (title, episode, synopsis) is left out until M5 (settled question 1).

### Finished
- On `MediaEnded` with no error: the dim and a card reading "Finished", with Watch again and Close. Enter or Space picks Watch again;
  a click on the card's background does nothing. *(My call.)* The title part of "Finished · Northbound · S1 E3" waits for M5
  (settled question 1).
- **Watch again is an ordinary seek to 0 on the same source, then Play.** The pump already supports a seek after EOF (M3's
  `Seeking_back_to_the_start_after_the_end` test). The generation rules keep any pre-seek sample from being shown. The dim and card
  stay until the player reports Playing. *(My call.)*

### Error card and Retry
- A card in the same style: the friendly cause line (`ErrorMessages`), with Retry and Close. No exception type names reach the screen,
  ever.
- **Retry** *(my design; where it starts is settled question 2)*:
  - It rebuilds the media pipeline below the player: the `MarqueeSource`, its `MediaStreamSource` and the `MediaPlaybackItem`. The
    `MediaPlayer`, the window and the auto-HDR session stay, so Windows HDR stays on. The DV decoder re-initialises with the new
    source; whether that blanks the picture for a moment is an owner check over DV.
  - The start position is the player's position when the error was raised. If a seek was in flight, it is that seek's target.
  - **A Retry's start seek goes through the skip coalescer.** *(Ruling at the M4 review: so a scrub during a stalled start
    retargets it instead of queueing behind it.)*
  - The track choice (audio, subtitles, explicit pick) carries over by stream index.
  - While the new pipeline opens (it can retry the network for up to 90 s), the error card stays up and reads "Reconnecting…", with
    Retry disabled and Close live. It is never the "Buffering…" line, which AGENTS.md keeps for real starvation. *(Final review:
    a blank screen here would break G2.)*
  - Once the new pipeline attaches, a start seek that stalls shows the "Buffering…" line after 1 s, not a blank screen: Retry's
    Play counts as a held Play (M5 acceptance fix, 2026-12-01).
  - Retry can fail again: then the error card comes back with Retry and Close. There's no cap; the owner decides when to stop. A
    Stremio URL whose stream the server has dropped fails again quickly, which is the honest answer.
  - With nothing to reopen (a bad launch argument), the error card has Close only.
- A click on the error card's background does nothing; the picture behind the dim is whatever frame the player last showed, or black.
- It fixes these carry-overs:
  - the "Playback failed" flash before the clean source error;
  - a failed non-interrupt seek being terminal: it now stays at the old position and logs.

### Track keys (`A`, `S`, `C`)
- **`A`** moves to the next audio track in the panel's order, wrapping at the end. It is the same as picking that track in the panel:
  the M3 switch path (re-seek in place, a switch while paused applies on Play), and the subtitle rule re-runs for the new audio
  unless subtitles were picked explicitly.
- **Presses during a switch** *(my call)*: a press while an audio switch is still in flight moves a queued target and shows it on the
  notice line. When the switch lands, the queued track is applied as one more switch. So pressing `A` three times fast ends on the
  third track with at most two switches, never three overlapping ones. This mirrors how `SkipCoalescer` queues skips.
- **A panel audio pick drops a queued `A`.** *(Ruling at the M4 review: the pick is the newest intent, also when it is the current
  track.)*
- **Audio waits for a skip seek:** while a skip or scrub seek is in flight, the panel's audio rows are disabled and `A` waits; both
  come back when the seek lands or is released. *(Ruling at the M4 review: a switch is itself a seek, so it never starts on top of
  one that hasn't landed.)*
- **`A` on a non-seekable source with several tracks** is ignored and logged. *(Ruling at the M4 review: a switch needs a seek, so
  a queued target could never apply.)*
- **`S`** moves to the next subtitle track in the panel's order, then Off, then wraps to the first track. Instant, no seek.
- **`C`** turns subtitles off when a track is on. When they're off, it turns on the last track shown in this playback, or, if none
  was, the first track in the panel's order. *(My call.)*
- `S` and `C` count as an explicit subtitle pick (M3: it sticks through later audio switches), the same as a panel pick.
- **Notice line:** each press shows a short line in the card's position, for example "Audio · English · Atmos 5.1",
  "Subtitles · English (SDH)" or "Subtitles · Off", using the panel's labels. It fades after 1.5 s; a new notice replaces it at
  once. When the paused card or the buffering line is showing, the notice sits just under it. *(My call.)*
- **Edge cases:** with one audio track, `A` shows "Audio · English · Atmos 5.1 (only track)". With no subtitle tracks, `S` and `C`
  show "No subtitles". The keys also work while the panel is open, and its ticks follow.

### Other keys and mouse
- **Click:** a single click on the picture toggles pause/play. A double-click toggles full screen and undoes the single click's
  toggle, so it doesn't pause. *(My call: no click delay, so pausing feels instant. The cost: a double-click while paused plays for a
  split second, and the dim may blink. The owner judges it at acceptance; the fallback is waiting the system double-click time before
  a single click acts.)* `ScreenModel` takes tap and double-tap events, so both behaviours are testable. Clicks on the bar, its
  button, a card or the panel never toggle pause. A click while the panel is open only closes the panel, as in M3.
- **← / →:** ← goes back 5 s, → forward 10 s (owner ruling 4). `SkipCoalescer.Step` becomes `BackStep` (5 s) and `ForwardStep`
  (10 s); `Press` already takes a signed delta, so queuing and clamping don't change.
- **T** opens and closes the panel. While the panel is open, ↑/↓ move and Enter picks, as in M3. *(My call: no common key exists
  for a panel, the owner gave `A` to audio, and T ("tracks") clashes with no common binding.)*
- **F** toggles full screen. **Esc** only leaves full screen (today it toggles), and still closes the panel first.
- **F, Esc and double-click work before the media opens.** *(Ruling at the M4 review: a slow or failed open must never trap the
  user in full screen.)*
- **M** mutes and unmutes. **↑ / ↓** change volume in 5% steps when the panel is closed. The steps are on a perceptual curve: the
  player's volume is the shown percentage cubed, as mpv does, because `MediaPlayer.Volume` is linear in amplitude and the owner heard
  0.4 as "just 70%" at the gate. *(My call; judged at the final acceptance.)* The notice line shows "Volume 60%" or
  "Muted". *(My call: the spec has no volume readout, but silent volume keys feel broken.)* Volume isn't saved between runs.
- **Volume on the Atmos path is unverified.** With Dolby's decoder present, compressed E-AC-3 goes to Windows. M4's first task is a
  short check that `MediaPlayer.Volume` and `IsMuted` work on both audio routes (compressed and FFmpeg PCM). It needs the owner's ear.
  If the compressed route ignores them, M and ↑/↓ change the Windows volume of the output device instead. *(My call.)*
- **Full screen without a video surface rebuild.** *(Owner request, after M4's polish.)* Full screen stays
  `AppWindow.SetPresenter`. The toggle used to freeze the picture: with `Stretch=Uniform`, `MediaPlayerElement` sizes the video
  swap chain to itself, so every change of its size makes WinUI call `MediaPlayer.SetSurfaceSize`, and Media Foundation rebuilds its
  output. Now the element always has the current monitor's pixel size (in DIPs at the window's scale). In a window, a render
  transform scales it uniformly and centres it, so the picture is letterboxed exactly as `Stretch=Uniform` would place it in the
  window. In full screen the transform is the identity. The size is recomputed only when the window moves to a monitor with another
  resolution or scale, or the scale changes; that is the one case where the surface is still resized. The bar, cards, subtitles,
  panel and notice line lay out against the window, not the scaled element. The canvas that holds the element takes the clicks, so
  clicks on the picture and its letterbox work as before. Measured (Fable): frozen 100-175 ms per toggle before, about 40-60 ms after (about one
  frame). The cost: in a window the compositor scales the picture down, so it is slightly softer than a window-sized surface.
- Home is left for M5 (resume).

### DV safety
`--overlay-check` gains phases for every new element: the bottom bar (gradient, line, times, button), the thick line with its time
label, the notice line, the finished dim and card, and the error card. **This is a hard gate early in the plan.** The views and the
overlay-check phases are built first, and the owner runs the check over DV before Retry, retargeting, scrubbing and track cycling are
built. If anything drops DV, the work stops there, as the binding spec says.

## Testing

- **Core unit tests** (`FakeTimeProvider`, no real time):
  - `ScreenModel`: precedence, the 2 s hides, when the bar stays, the cursor rules, click versus double-click, clicks on the bar,
    panel interplay, the notice line's fade and replacement.
  - `CardModel`: the chips for DV, HDR10, SDR, Atmos, 5.1 and stereo; current, remaining and total times, with and without hours.
  - `TrackCycle`: audio wrap, subtitle cycle through Off, `C` restoring the last track or the first, explicit-pick marking, queued
    presses during a switch, one track and no tracks.
  - `SkipCoalescer`: the 5 s back and 10 s forward steps, with the existing clamping.
  - Retry-at-position logic.
- **Engine:** seek retargeting, proven causally with a stalled source.
- **Owner acceptance:** the overlay check over DV; pause, finished and error cards; the stall-then-give-up path to the error card and
  Retry against the real Stremio server; scrubbing on a long DV stream; `A`, `S`, `C` on a multi-track DV + Atmos stream; every key.

## Settled questions (owner, 2026-11-30: "my picks")

1. **No title on the cards before M5.** The paused card reads "PAUSED" plus chips, and the finished card reads plain "Finished". The
   title slot stays empty until M5 fills it. Nothing is guessed from file names.
2. **Retry starts where playback failed** (or at the in-flight seek's target), as described under "Error card and Retry".
3. **Scrubbing stays in M4, as its last task**, after seek retargeting.
