---
name: run-marquee
description: Build and launch the Marquee player on a file, stream URL or .m3u; read its log; close it cleanly. Use to smoke-test a change in the real app, reproduce a playback bug, or prepare an owner check. Covers the --log, --overlay-check and --seek-test modes and generating a safe SDR test clip.
---

# Run Marquee

## 1. Build

```powershell
dotnet build Marquee.sln -c Debug
```

Use an SDK-bearing `dotnet.exe` by its full path if the PATH one has no SDK. Expect 0 errors and 0 warnings.

## 2. Pick a source

- **Unattended runs: always use an SDR clip.** HDR or DV content makes auto-HDR switch the owner's display. Generate one into the temp folder:
  ```powershell
  $clip = Join-Path $env:TEMP "marquee_sdr.mp4"
  ffmpeg -hide_banner -loglevel error -y -f lavfi -i testsrc2=size=1280x720:rate=24 -f lavfi -i sine=frequency=440 -t 90 -g 48 -c:v libx264 -pix_fmt yuv420p -c:a aac $clip
  ```
  `-g 48` gives keyframes every 2 s at 24 fps, which matters for seek tests.
- **Owner-attended runs:** use a local DV/Atmos file or a Stremio URL (`http://127.0.0.1:11470/<id>/<fileIdx>`) that the owner supplies.
  **Never write those URLs into the repo.**

## 3. Launch and read the log

The playing instance always writes a masked session log, so a run without `--log` still leaves one. `--log` adds the detailed lines (per cue,
per sample, repeated stall lines). Files are `marquee-dev_yyyyMMdd_HHmmss_<pid>.log` for a Debug build (`marquee_…` for Release), newest 10 kept,
10 MB each. The mask hides stream ids and query strings, turns the profile folder into `~`, hides other local folders (file names and titles stay)
and keeps only the first segment of `DISPLAY#…`. Read a log before attaching it anywhere public.

```powershell
$exe = "src\Marquee.App\bin\x64\Debug\net10.0-windows10.0.26100.0\win-x64\Marquee.exe"
$p = Start-Process -FilePath $exe -ArgumentList "`"$clip`" --log" -PassThru
$log = Get-ChildItem "$env:LOCALAPPDATA\Marquee\logs\marquee-dev_*.log" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
Get-Content $log.FullName -Tail 40
```

What to look for in the log:

| Lines | What they tell you |
|---|---|
| `environment:` | Whether DV and the Dolby decoder were detected |
| `streams:` | The codecs |
| `hdr:` | Auto-HDR decisions |
| `MediaOpened` | Playback opened |
| `state=` | Playback state changes |
| `source:` | Network retries |
| `starvation: on/off`, `buffering line: shown/hidden` | Starvation and the buffering line |
| `opening line: Opening…`, `opening line: Waiting for the stream…`, `opening line: hidden` | The opening line: 1 s into an open that hasn't opened, the source stalled during it, and gone (MediaOpened, a card replaced it, or "Buffering…" took its place) |
| `core: seek to …` | Seeks (`… retargeted to …` when a scrub moved a seek in flight) |
| `skip -5 s`, `skip +10 s` | Skip-key presses (and `queued` while a seek or an audio switch is in flight) |
| `scrub: seek to …`, `watch again: seek to …` | Scrubs on the bar's line and Watch again: set now, retargeted, or queued |
| `key A:`, `key S:`, `key C:`, `key: m`, `key: up/down` | Track and volume keys |
| `screen:` | The card, the bar, the cursor and the notice line |
| `menu: opened (right-click)`, `menu: closed, <why>`, `menu: <action>` | The menu opening, closing and what was picked; `menu: not opened (...)` says why not; `menu: ... ignored` is a pick on a changed item |
| `stats: shown (<why>)`, `stats: hidden (<why>)`, `stats: the tick failed` | The panel toggled (key, button or menu); a failed tick is logged once. With `--log`, a `stats:` line per second lists the rows |
| `subtitles: picture tracks=N` | How many of the item's subtitle tracks are picture tracks (PGS, VobSub); written once per item |
| `picture: shown event …`, `picture: re-placed event …`, `picture: held event …`, `picture: images arrived …`, `picture: cleared (stream n)` | **Only with `--log`.** The picture on screen: the images' host rectangles (`[x,y,w,h; …]`), the host size and the bar's height (`bar 0` hidden); `re-placed … for the bar (shown\|hidden[, unmoved])` is the lift; `held` means no video size yet; `no images in the store` means the store dropped the event |
| `dev pictures: <step>` | The `MARQUEE_DEV_PICTURES=1` script's steps (Debug only, see below) |
| `activation:` | A redirected launch (the running instance logs it), or one kept for a relaunch while closing |

## Keys and mouse (M4)

| Input | What it does |
|---|---|
| Space, or a click on the picture | Pause / play. Space only, on the cards: Retry on the error card; on the Finished card, its primary (Play next when offered, else Watch again) |
| ← / → | Back 5 s / forward 10 s (queued while a seek is in flight) |
| `A` | Next audio track (wraps); queued while an audio switch or a skip is in flight |
| `S` | Next subtitle track, then Off, then wraps |
| `C` | Subtitles off, or back on (the last track shown, else the first) |
| `T`, or the bar's button | Opens and closes the audio & subtitles panel; ↑ / ↓ move and Enter picks while it's open |
| `F`, or a double-click on the picture | Full screen on and off |
| Esc | Closes the panel, else leaves full screen |
| `M` | Mute on and off |
| ↑ / ↓ (panel closed) | Volume ±5 % on the perceptual curve |
| Enter | Picks in the panel; else Retry (error card), or Play next / Watch again (Finished card; Play next when it is offered) |
| `Ctrl+O` | Windows' file picker at any time; playback keeps going until a file is picked |
| `I`, or the panel's `[×]` | Stats for nerds on and off (top-right, dim, takes no keys; stays across items) |
| Right-click on the picture, Shift+F10, the Menu key | The menu: Play/Pause, Audio ▸, Subtitles ▸, Open file…, Full screen, Copy debug info, Stats for nerds. Not over the Error or Finished cards or the open track panel; while it is open the player's keys go to the menu |
| Home | Undoes a resume (back to 0) for a while |
| Drop a file on the window | Opens the first video or playlist; anything else shows "Marquee can't open that file" |
| Media keys, the Windows media flyout | Play and Pause follow the play intent (also during a held Play); Next is Play next on the Finished card |
| Mouse move | Shows the bar and the cursor; both fade after 2 s still (the bar stays while paused or with the pointer on it) |
| Hover / click / drag on the bar's line | Thicker line with a time label; a click seeks at once; a drag seeks on release |
| Click on the bar's right time | Remaining ↔ total |

Unattended runs can't press keys or move the mouse (no input injection), so the stats panel has a Debug-only hook: set `MARQUEE_DEV_STATS=1` in the environment before launching a Debug build and it shows the panel at startup and copies the debug info once after the item opens (read the clipboard afterwards). It is not a flag and doesn't exist in Release. `MARQUEE_DEV_PICTURES=1` is the same kind of hook for picture subtitles (Debug only, not a flag): on the first item it holds the bar up from 2.5 s to 4.5 s, seeks back to 0.5 s, seeks forward to 3.2 s and presses `S` once, logging each step as `dev pictures: <step>` (run with `--log` to also get the `picture:` lines). Use it on an SDR clip with a picture subtitle track; it never runs in a check mode. Everything else is an owner check: hover, clicks, drags and keys are owner checks.

When checking a log entry from the owner's run, redact `DISPLAY#…` monitor paths before quoting it.

## Single instance, registration and the `--` contract (M5)

- **One Marquee at a time.** A second Debug launch hands its source to the running Debug Marquee (instance key `Marquee-Dev`), which
  saves the resume point and replaces the item in the same window, and the new process exits. A launch with no source only brings
  the window forward. **Check modes (`--overlay-check`, `--seek-test`, `--volume-check`) never redirect**, so they run even while
  another Marquee is open. A Debug build never touches the installed player (key `Marquee`).
- **No source** shows the ready screen (with **Open file**), and the first-run card on top of it until Marquee is the `.m3u` default.
  A launch that opens a local file path skips the first-run card.
- **`--`:** `Marquee.exe -- <url>` takes everything after it as the source, so a URL is never read as a flag.
- **`--register` / `--unregister`** write or remove the per-user registration (`.m3u`, plus the video types under `Marquee.video`) and exit without a window.
- **Never run a Release build, or `--register` / `--unregister`, unattended.** Each rewrites the owner's live Stremio hand-off.
  Debug builds don't auto-register, so Debug smoke runs are safe. Registration and Release behaviour are owner checks.
- **Never run `--register` from a Debug build on a machine with an installed Marquee.** The dev build takes over the hand-off and
  the installed copy, seeing another valid registration, never takes it back. `--register` from the installed copy (or a
  reinstall) takes it back.
- Resume points are saved per file in `%LOCALAPPDATA%\Marquee`, so a repeat run of the same clip can resume. Delete the resume file
  (or use a fresh clip) when you need to start from 0.

## 4. Check modes

| Flag | What it does |
|---|---|
| `--overlay-check` | Cycles 10 overlay phases, 10 s each, over the playing video, for the owner's DV-safety check: none, buffering line, subtitle line, bottom bar, bar while scrubbing, notice line, paused, title block (M5: the paused card with an invented title), finished, error |
| `--volume-check` | After `MediaOpened`, cycles 6 s volume phases (100%, 40%, 100%, muted, unmuted) for the owner's ear; the `core: audio routes:` line says which route each track takes |
| `--seek-test` | Runs 20 seeded-random seeks after `MediaOpened`, logs target, actual, delta and latency, then a summary line. Takes about 2.5 min |

## 5. Close cleanly

```powershell
$p.CloseMainWindow() | Out-Null; $p.WaitForExit(8000) | Out-Null; $p.HasExited
```

The process must exit within a few seconds. Auto-HDR restores on close. If it doesn't exit, that's a bug: investigate the teardown
order in `MainWindow.OnClosed`, which restores HDR first and unbinds the `MediaPlayerElement` before disposing the player.

Delete generated clips and logs afterwards; never commit them.
