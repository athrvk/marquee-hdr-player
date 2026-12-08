# A long stall fades, and resume starts at 30 s: design

Date: 2026-12-08. **Status: approved by the owner** (both rulings below are theirs, given after using the Store copy). It changes two
rules: R1 and R2 of [oled-care.md](oled-care.md), and the resume rule of [playback-design.md](playback-design.md) (line 184) and
[m5-launch-identity.md](m5-launch-identity.md).

## Intent

The owner watched a Stremio stream on the Store copy of 0.9.0 and saw two things they didn't want:

- **A stall stays lit.** While the stream stalled, the frozen frame and the "Buffering…" line stayed on screen. OLED care never fades
  while buffering (R1 lists buffering as "never fades"). Both stalls they saw were short anyway: 57 s, and about 20 s.
- **A short watch restarts at 0.** An episode stopped at 1:12 (the stream gave up), then at about 1:40 (the owner closed it). Both
  times the next launch started at 0:00, because resume needs more than 2 minutes.

## Owner rulings (2026-12-08)

1. **A stall fades after 30 seconds.** While the "Buffering…" line is up, 30 s with no input fades the screen to black, like a pause.
2. **Resume past 30 s.** A title left more than 30 s in (and under 95 %) resumes. Home still goes back to the start.

## The design

```mermaid
stateDiagram-v2
  direction LR
  Playing --> Buffering: Buffering… line shown
  Buffering --> Playing: line hidden (woke (playback) if black)
  Buffering --> Black: 30 s with no input (faded (buffering))
  Black --> Playing: the stream moves again
  Black --> Buffering: any input (a move or click is swallowed)
```

**OLED care**

- A new scene, `Buffering`: no card, no ready screen, an item open, and `ScreenState.BufferingLine` on. In `SceneOf` it ranks below
  Error, Finished, Paused and Ready, and above Playing.
- `Buffering` is static: it counts toward the black fade, after **30 s** (`OledCare.BufferingIdle`), where the other static scenes still
  take 3 min. The Debug idle override (`MARQUEE_DEV_OLED_IDLE`) sets it too.
- It fades with the log line `oled: faded (buffering)`. When the line goes (the stream moves again), the scene becomes `Playing`, so
  the screen wakes at once with `oled: woke (playback)`, as when Play is pressed on a black pause. Input wakes it as on any static
  scene: a key acts, and a move or click is swallowed.
- Paused, Finished or Error coming up during a stall is a scene change: the count restarts at 3 min, as today.
- Since the line itself shows only after 1 s of real starvation while not paused, the earliest fade is about 31 s into a stall.
- **Accepted side effects:** a buffering blip restarts the stats-panel count (the scene changes), and a faded stats panel comes back at
  full opacity when a stall that went black ends (the playback wake clears the dim).
- **Unchanged:** playing is never dimmed. The Retry card's "Reconnecting…" and the opening line ("Waiting for the stream…") still count as
  playing. The ruling names the buffering line; widening it is a later call.
- **Dolby Vision:** the black layer is the same one a paused fade uses, which the owner checked over Dolby Vision
  (`acceptance/oled-care.md`).

**Resume**

- `ResumePolicy`'s minimum goes from 2 min to **30 s**. The rule reads: resume when the saved position is more than 30 s in and under
  95 % of the duration. Nothing else changes: the tracker still saves every 30 s and on close, and the notice and Home's undo are the same.

## Tests (fake clock only)

- A buffering scene dims at exactly 30 s, not one tick before. Input at 20 s restarts the 30 s.
- Buffering, then black, then Playing: it wakes with `woke (playback)`. Buffering, then Paused: the 3 min count starts fresh.
- `SceneOf`: the buffering line gives `Buffering`; a Paused, Finished or Error card outranks it; Retrying stays `Playing`; ready
  outranks it.
- Resume: exactly 30 s gives none, 30 s plus a tick resumes, 1:12 resumes, and 95 % still gives none.

## Left to the builder

The names of the constant and the scene, and where the docs (oled-care.md R1 and R2, architecture.md, README, playback-design.md,
m5-launch-identity.md) record the change. Each gets a short "changed by buffering-fade-resume.md" note, not a rewrite.

## Owner check, after the build

On a real stalled stream: the screen goes black about 30 s after "Buffering…" shows, wakes by itself when the picture moves, and
Dolby Vision stays on. Then leave a title at about 1:00, close, reopen: it resumes with the "Resumed from" line.
A stall that gives up (90 s) brings the error card up under the black (static to static stays black), so the first move or click only
wakes it.
