# Marquee M7: right-click menu and stats for nerds

Date: 2026-12-02. **Status: approved by the owner (2026-12-02)** in conversation: "looks good, maybe refer YouTube's version as well",
then "yes" to the YouTube-informed version below. It extends [m4-ui-states.md](m4-ui-states.md) (screen states, overlays over DV)
and [m6-local-files.md](m6-local-files.md). Where they differ, the binding [playback-design.md](playback-design.md) wins unless this
document records an owner ruling.

## Intent

Two things people expect from a serious player:

- a **right-click menu** on the picture with the everyday actions, so nothing needs a key to be remembered;
- **stats for nerds**: a live readout of what Marquee is actually doing (codec, Dolby Vision profile, HDR, the Atmos route, the
  stream's speed and buffer), the way YouTube offers one. For a DV/Atmos-first player this is also the quickest way to answer "am I
  really getting Dolby Vision and Atmos objects?" and "why did it buffer?".

Success: right-click shows the menu; `I` (or the menu) toggles a dim stats panel whose figures match the log and the monitor's OSD;
"Copy debug info" puts a masked text version on the clipboard, safe to paste into a public issue.

## Owner rulings (2026-12-02)

1. **The menu**, in this order: Play/Pause (Space); Audio ▸; Subtitles ▸; Open file… (Ctrl+O); Full screen (F); Copy debug info;
   Stats for nerds (I).
2. **The stats panel** follows YouTube's model: labelled rows, a close button, small live graphs for the stream's speed and the
   buffer, a frames row, and "Copy debug info" in the menu.

## Goals

| Area | What M7 delivers |
|---|---|
| Menu | A dark context menu on right-click over the picture (and Shift+F10 / the Menu key), with the ruling-1 items; submenus list the same tracks as the panel, with ticks |
| Stats panel | Top-right (24 px in from the top and right edges), dim, monospace rows refreshed once a second; a close button; toggled by `I` or the menu; stays across items until closed |
| Graphs | The last 60 s of download speed and video buffer (seconds), as small dimmed sparklines |
| Copy debug info | The panel's text plus the version and a timestamp, masked with the log's `LogMasker`, to the clipboard; a notice "Debug info copied" |

## Non-goals

- Settings, playback speed, loop, A-B repeat, screenshots, "copy stream URL" (a stream URL is exactly what must never be shared).
- A dropped-frames figure that Media Foundation can't supply reliably (see the Frames row).
- GPU or decoder names that need extra Windows queries.

## Anti-goals

- **A bright element over Dolby Vision.** The menu is dark theme; the panel has no light backing; text and graphs use the
  subtitle line's dimmed white. The owner checks brightness over DV, as for every overlay.
- **Leaking private data.** Nothing on the panel or the clipboard carries a stream id, a query string, the user's name or a local
  folder: the text goes through `LogMasker` (file names stay, as in the log).
- **Costing playback.** Gathering stats must never block the pump or the UI thread: snapshots of figures Marquee already keeps,
  read once a second.
- Timing-sensitive tests (AGENTS.md hard rule).

## The panel

```
                                                          [×]
Video      HEVC Main 10 · 3840×2160 · 23.976 fps · 18.4 Mb/s
Frames     viewport 2560×1440 · 0 dropped of 60 312
Dolby      Vision 8.1 (level 6), HDR10-compatible · tags on
Colour     PQ · BT.2020 · Windows HDR on (auto)
Audio      E-AC-3 5.1 Atmos (JOC) · 768 kb/s · Dolby decoder
Volume     80 % · not muted
Subtitles  English (SDH) · SRT · embedded
Source     Stremio · 0 retries                 Speed    12.3 MB/s  ▁▃▅▇▆▅▆▇
Read-ahead 41.2 / 64 MB                        Buffer   7.4 s      ▅▆▆▇▇▆▅▆
Position   0:42:10 / 1:50:41 · seeks 3
```

- **Rows** come from what Marquee already knows: the demuxer's streams, the DV recipe's decision, `HdrSession`, the audio route,
  the track selection, the read-ahead, the pump's lanes, the window's position and duration. A value that isn't known shows `—`.
- **Source**: "Stremio" for Stremio's local server, "Web" for another http(s) source, "File" for a local path (then Speed and
  Read-ahead read `—`).
- **Speed**: bytes delivered by the network source per second, averaged over the last second. **Buffer**: seconds of video the pump
  holds ahead of what Media Foundation has taken (the figure that predicts a "Buffering…" line). Each keeps 60 one-second samples.
- **The sparklines** (fix after the owner's check, 2026-12-02): a 120×14 box centred on its row's text, the newest sample at the
  right. The line is scaled to the ring's own maximum; a flat series (a steady buffer: its spread at most 3 % of its maximum, so 7.40 / 7.41 / 7.39 s is flat) is drawn at mid-height, and all zero on
  the bottom. A faint baseline (white, 0.21 in all) runs the box's full width, so a ring that is still filling reads as a graph,
  not as a stray dash.
- **Frames**: the viewport is the video's on-screen size. Dropped/total frames show only if Media Foundation reports them for this
  player; otherwise the row shows the viewport alone (no invented number).
- **Close**: `[×]`, `I` again, or the menu item. The panel isn't a card: it doesn't pause, dim, or take keys, and the bar, cards and
  panel (`T`) keep their own rules. It sits under the cards and the track panel.
- **Place**: the top-right corner, 24 px in from the top and right edges, with `[×]` at its top-right. The top-left already holds
  the buffering line, the notice line, the cards and the ready screen, none with a backing, so the panel there would print over
  them (ruling at the Task 4 review, 2026-12-02). The track panel's sheet covers it while open.
- **The top-left keeps left of it** (ruling after the owner's check, 2026-12-02: the paused card's 56 px title and synopsis ran
  under the rows). While the panel shows, the **text** of the cards (Paused, Finished, Error), the first-run card, the ready
  screen, the notice line and the Buffering or opening line stops 48 px short of the panel's laid-out left edge: each text line
  is at most `panel's left edge − 48 − its own left` wide (the panel's left edge is the window's width less its 24 px margin
  and its width). The card's title and the Finished line wrap to at most two lines, then trim; the synopsis and the first-run
  card's lines already wrap; other lines trim. Recomputed when the panel shows, hides or changes width, and when the window
  resizes; a notice below the ready block follows the block as its line wraps. Hidden, every one of them is exactly as before.
- **Narrow windows** (ruling at the fix review, 2026-12-02): only text is held. The chips row, the buttons (Play next, Watch
  again, Close, Retry, Done, Not now, Open Default apps), the ready screen's links, the first-run card's backing and switch, and
  the buffering line's progress bar keep their sizes: on a window narrow enough (the paused card's chips below about 800 px, the
  Finished card's buttons below about 720 px, at the panel's full share) they run under the panel's rows, but they always draw
  whole and take their clicks. Holding them too clipped them and lost their clicks, and below about 470 px hid the card.

## The menu

- Right-click on the picture, Shift+F10, or the Menu key. Not on the cards or the track panel (they keep their own clicks).
- Items are disabled when they can't act (no item: Play/Pause, Audio, Subtitles, Copy debug info are disabled).
- Audio and Subtitles act exactly like picking in the panel (same switch rules, same notice line).
- Opening the menu doesn't pause. A right-click never toggles play (it isn't a click).

## Testing

Core tests (FakeTimeProvider, no timing): the stats model's formatting of every row (known and unknown values, units), the 60-sample
rings, the speed/buffer computation from injected counters, Source kinds, and that the copied text is masked (a stream URL, a
profile path and a local folder in, masked text out). App: a Debug run on an SDR clip (the panel, the menu, copy to the clipboard)
with the log checked. Owner: the menu and panel over DV (brightness, DV stays on), and figures against the monitor's OSD.

## What's left to the builder

The exact layout metrics, the sparkline drawing, where each counter is read (thread-safe snapshots), and how Media Foundation's
frame statistics are probed.
