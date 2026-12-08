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
| `oled: faded (<paused\|finished\|error\|ready\|buffering\|stats>)`, `oled: woke (<mouse\|click\|key\|playback>)`, `oled: care on`, `oled: care off` | OLED care (transitions only): a static screen faded to black after 3 min without input (30 s for a stall, the Buffering line up) (or the stats panel faded, while playing), what woke it, and the setting turning on or off (`care off` is also logged once at launch if the stored setting is off). With `--log`, `oled: shift <x>,<y>` per orbit step and `oled: toggled by <menu>` |
| `settings: oledCare=<true\|false> saved` | The OLED care choice written to the settings file (`settings-dev.json` in a Debug build, `settings.json` otherwise; never in a scripted run or a check mode) |
| `dev script: …` | The `MARQUEE_DEV_SCRIPT` driver's steps, completions, `state` and `stats` lines (Debug only, see "Scripted runs") |
| `sync: audio offset read: <ms> ms`, `sync: audio offset <ms> ms wanted (<key J\|key K\|key Shift+J\|menu\|script>)`, `sync: audio offset <ms> ms saved` | The audio offset: the stored value at the launch's first open (a scripted run or a check mode logs `… 0 ms (a scripted run reads no settings)` or `… 0 ms (a check mode reads no settings)` instead), each change, its save when it settles (a change still unsaved at the close, a replace or a Retry first logs `… change flushed at the close\|replace\|retry`) |
| `sync: audio resync seek to <h:mm:ss.fff> for <ms> ms`, `sync: audio resync not needed (bound by seek\|switch)`, `… after the landing`, `… held (paused)`, `… on Play`, `… skipped (<why>)` | What happened once a change settled, or at the next landing, switch end or Play: the resync seek, or why none was made |
| `sync: generation <g>: audio offset <ms> ms in effect, first audio sample stream <t> served <t> (start <t>)` | The core's proof of the shift: served − stream = the offset |
| `sync: subtitle offset <ms> ms wanted (<key G\|key H\|key Shift+G\|menu\|script>), track <stream:n\|file:name>`, `sync: subtitle offset at the built-in limit (-1000 ms)` | A subtitle offset change on the shown track (each track keeps its own value); a built-in track stepped to its −1 s floor |
| `sync: subtitle offset <ms> ms (<tag>), track <stream:n\|file:name>, epoch <e>: <n> cues re-timed in <ms> ms` | A track's cues moved to its offset, by the settle (`key …`, `menu`, `script`) or at an open, a Retry or a late resume key (`stored`); ends `(superseded)` when a newer change on the track took over. The time is for reading, never a check |
| `sync: subtitle offset <ms> ms saved, track <key>`, `sync: subtitle offsets read: <key> <ms> ms, …`, `sync: subtitle offset changes flushed at the close\|replace\|retry`, `sync: subtitle offsets kept for this session (no resume key)` | Per-title storage in `resume.json`: a change saved once its re-time is done (or at the close, a replace or a Retry), the stored values at the open, and an item with no resume key (a scripted run logs `… (a scripted run reads and writes no store)`) |
| `sync: subtitle offsets for the late key: <n> stored, <n> changed this session (kept, saved)` | The resume key arrived after the open: the session's changes are saved under it, the other tracks take their stored values |
| `chapters: <n> (first "<title>" at <h:mm:ss.fff>)`, `chapters: none` | The chapters read at open (on the 0-based timeline) |
| `chapter: <next\|prev\|menu\|script> -> <n> / <count> "<title>" at <t> (from <t>)`, `… (no seek: within 0.5 s)`, `chapter: last chapter`, `chapter: keys ignored (<why>)` | A chapter jump (PgUp/PgDn, a menu pick, the driver): where it went and from where; a start within 0.5 s of the position with nothing in flight seeks nothing; Next on the last chapter; a key or pick that does nothing (no chapters, the source can't seek, the duration is unknown, a card, before the first chapter, the panel is open), once per reason per item |
| `sync: cue lead <s.f> s (sink read position - playback position)` | **Only with `--log`.** How far ahead of playback the latest subtitle packet was read, while playing: at the first bar tick, then every 10 s of playback; none until a subtitle packet is read after a seek |
| `subtitle cue dropped: <id> (an older offset epoch)` | **Only with `--log`.** A cue a re-time removed or replaced entered or exited; the router ignores it |
| `display: kept awake (playing)`, `display: released (<reason>)` | The display is held awake while playing (any window state, not minimised) and released on pause, the Finished or error card, no item, a minimised window and the close; transitions only, the reason is `paused`, `ended or failed`, `no item`, `minimised` or `closing` |
| `display: screen saver blocked`, `display: keep awake failed (SetThreadExecutionState returned 0)` | A screen saver or monitor-power command swallowed while held (once per held period); a refused hold (retried at the next refresh) |
| `activation:` | A redirected launch (the running instance logs it), or one kept for a relaunch while closing |
| `update: kind=<installed\|portable\|…>`, `update: off (<why>)` | The build kind (`(forced)` and `dev feed` under the fake feed), or why nothing checks: `off (packaged)`, `off (debug build)`, `off (turned off in settings)`, `off (settings unreadable)` |
| `update: checking GET <url>`, `update: latest v<X>, running <Y> → offered\|up to date`, `update: latest v<X> skipped by the user`, `update: not due, last check <h> h ago`, `update: check failed: <why>`, `update: no release (<why>)`, `update: release <tag> rejected: <why>` | The check (one per day in a real run; the fake feed shows the URL it stands in for and opens no socket) |
| `update: disclosure shown (<first-run card\|ready screen\|paused card\|finished card>)`, `update: disclosure not shown (the check is off)`, `update: offer shown on <menu\|ready screen\|finished card>`, `update: notice "<text>" shown (<where>)` | Where the one-time disclosure, the offer and the after-update notice appeared |
| `update: card opened (<from>, <offer\|pageonly\|downloading\|verified\|failed>)`, `update: card closed (<why>)`, `update: card not opened (<from>): <why>` | The update card; `card closed (playback resumed)` is a Play over an open card |
| `update: user chose <update\|install\|skip <X>\|not now\|release page>`, `update: dev: would open <url>`, `update: this copy offers the release page only, nothing downloads` | The card's buttons (the portable kind never downloads) |
| `update: downloading <file> (<MB>)`, `update: verified sha256 <abbrev> (SHA256SUMS, digest)`, `update: checksum mismatch, file deleted`, `update: download failed: <why>`, `update: download cancelled (<reason>)` | The download and its checks |
| `update: starting the installer (update mode), Marquee exits`, `update: dev: would start <setup> /VERYSILENT … /MARQUEEUPDATE=1 /MARQUEEPID=<pid>`, `update: cancelled, a launch arrived while closing (installer kept for later)`, `update: not started, <why>` | The hand-over; a Debug run only logs what it would start |
| `update: installed <X> (was <Y>)`, `update: <X> did not install, still <Y> (attempt <n>, installer log kept)`, `update: install in progress, no verdict yet`, `update: swept <n> file(s), <n> left in use` | The verdict at the next launch, and the sweep of `updates\` |
| `update: a launch arrived during the install, handed to the reopened Marquee`, `update: the redirect failed during an install, handed to the reopened Marquee`, `update: playing a source handed over during the install`, `update: source handed off`, `update: hand-off …`, `activation: a launch that arrived while closing is kept in the hand-off file (the key is still held)` | A Stremio Play during an install, through `update-handoff.json` (the last one: a cancelled update whose key couldn't be released) |
| `update: state unreadable (…)`, `update: state not saved (…)`, `update: settings unreadable, switch not saved`, `update: off for the rest of this session (the switch could not be saved)` | `update.json` or `settings.json` problems; the switch fails closed |

## Keys and mouse (M4)

| Input | What it does |
|---|---|
| Space, or a click on the picture | Pause / play. Space only, on the cards: Retry on the error card; on the Finished card, its primary (Play next when offered, else Watch again) |
| ← / → | Back 5 s / forward 10 s (queued while a seek is in flight) |
| `A` | Next audio track (wraps); queued while an audio switch or a skip is in flight |
| `S` | Next subtitle track, then Off, then wraps |
| `C` | Subtitles off, or back on (the last track shown, else the first) |
| `J` / `K` | Audio sync 50 ms earlier / later (within ±2 s); a notice shows the value. Applied by one resync seek 500 ms after the last press (held while paused until Play), and saved to `settings.json` (never in a scripted run) |
| Shift+`J` (or Shift+`K`) | Audio sync back to 0 |
| `G` / `H` | The shown subtitle track 100 ms earlier / later (files ±30 s, built-in −1 s … +30 s); a notice shows the value, "No subtitles" when off. The track's cues are re-timed 500 ms after the last press, and the value is saved per title and track in `resume.json` (never in a scripted run) |
| Shift+`G` (or Shift+`H`) | The shown subtitle track's sync back to 0 |
| PgUp / PgDn | Previous / next chapter, with the notice `Chapter <n> / <count> · <title>` (`Last chapter` on the last). PgUp more than 3 s into a chapter goes to its start. A start within 0.5 s of the position seeks nothing. Ignored with no chapters, a source that can't seek, an unknown duration, and on the Finished or Error card |
| `T`, or the bar's button | Opens and closes the audio & subtitles panel; ↑ / ↓ move and Enter picks while it's open |
| `F`, or a double-click on the picture | Full screen on and off |
| Esc | Closes the panel, else leaves full screen |
| `M` | Mute on and off |
| ↑ / ↓ (panel closed) | Volume ±5 % on the perceptual curve |
| Enter | Picks in the panel; else Retry (error card), or Play next / Watch again (Finished card; Play next when it is offered) |
| `Ctrl+O` | Windows' file picker at any time; playback keeps going until a file is picked |
| `I`, or the panel's `[×]` | Stats for nerds on and off (top-right, dim, takes no keys; stays across items) |
| Right-click on the picture, Shift+F10, the Menu key | The menu: Play/Pause, Audio ▸ (tracks, then Sync earlier / later / Reset sync), Subtitles ▸ (the same for the shown track), Chapters ▸ (Previous / Next chapter, then one row per chapter with its start, the current one ticked; absent with no chapters or no seeking), Open file…, Full screen, OLED care (checked when on), Copy debug info, Stats for nerds. Not over the Error or Finished cards or the open track panel; while it is open the player's keys go to the menu |
| Home | Undoes a resume (back to 0) for a while |
| Drop a file on the window | Opens the first video or playlist; anything else shows "Marquee can't open that file" |
| Media keys, the Windows media flyout | Play and Pause follow the play intent (also during a held Play); Next is Play next on the Finished card |
| Mouse move | Shows the bar and the cursor; both fade after 2 s still (the bar stays while paused or with the pointer on it) |
| Hover / click / drag on the bar's line | Thicker line with a time label (and, with chapters, the hovered chapter's title above it, trimmed at 320 px); a click seeks at once; a drag seeks on release. Chapter ticks (2 px, the track's colour) mark each chapter after 0; a click never snaps to them |
| Click on the bar's right time | Remaining ↔ total |

Unattended runs can't press keys or move the mouse (no input injection), so the stats panel has a Debug-only hook (and OLED care has two, `MARQUEE_DEV_OLED_IDLE=<n>s` and `MARQUEE_DEV_OLED_STEP=<n>s`: its 3 min idle (and the 30 s stall idle) and 2 min orbit step become `<n>` whole seconds, at least 1, read once; a bad value logs `dev: MARQUEE_DEV_OLED_IDLE ignored ("<value>")`; set by `dev-run.ps1 -OledIdle <n>s -OledStep <n>s`, which also has `-OverlayCheck`; Release ignores both): set `MARQUEE_DEV_STATS=1` in the environment before launching a Debug build and it shows the panel at startup and copies the debug info once after the item opens (read the clipboard afterwards). It is not a flag and doesn't exist in Release. `MARQUEE_DEV_PICTURES=1` is the same kind of hook for picture subtitles (Debug only, not a flag): on the first item it holds the bar up from 2.5 s to 4.5 s, seeks back to 0.5 s, seeks forward to 3.2 s and presses `S` once, logging each step as `dev pictures: <step>` (run with `--log` to also get the `picture:` lines). Use it on an SDR clip with a picture subtitle track; it never runs in a check mode. Everything else is an owner check: hover, clicks, drags and keys are owner checks.

When checking a log entry from the owner's run, redact `DISPLAY#…` monitor paths before quoting it.

## Scripted runs (Debug)

`MARQUEE_DEV_SCRIPT=<script file>` makes a **Debug** build run a small step script on its first item, once it plays, so an agent can
check playback on any file without the mouse or keyboard. It is read once at launch, never runs in a check mode, is not a flag and
doesn't exist in Release. It is independent of `MARQUEE_DEV_STATS` and `MARQUEE_DEV_PICTURES`. Every step takes the path a person's
input takes (the scrub, the skip key, the play intent, the panel's pick, the bar, `AppWindow`, the Esc toggle, the J / K and G / H
presses or their setters, PgUp / PgDn and the menu's chapter pick); nothing is sent as input. The bar's 250 ms tick drives it, and at most one step starts per tick, so a change on screen is drawn before the next step
reads it. The one exception: the step after a `nowait` step starts in the same tick (a local seek lands well within a tick, so
only then does the next step meet it in flight).

One step per line; blank lines and `#` lines are skipped. `at <time> <step>` waits until the position (the bar's: a pending seek's
target) is at least `<time>`; without `at`, a step runs once the previous one completed. `<time>` is seconds (`95`, `95.5`), `mm:ss`
or `hh:mm:ss[.fff]`.

| Step | Effect | Completes when |
|---|---|---|
| `seek <time>` | The bar's scrub path | The seek has landed (logs `dev script: <n> landed, position <s>`) |
| `skip +10` / `skip -10` | One → / ← press (only these two spellings): back is the key's own 5 s | The seek has landed |
| `seek …` / `skip …` / `audio-offset …` / `subtitle-offset …` with a trailing `nowait` | The same step | At once, once issued or staged (`dev script: <n> issued (nowait): in flight <s\|none>, queued <s\|none>`, `… audio offset <±ms> ms staged (nowait[, a seek to <s> in flight])`); the next step starts in the same tick |
| `play` / `pause` | The play intent (as the media keys: never a second Play) | At once |
| `audio <stream>` | The panel's pick of that audio track | At once (the switch may still be landing) |
| `subtitle <stream>` / `subtitle off` | The panel's pick of that subtitle track, or Off | At once |
| `bar hold` / `bar release` | `SetPointerOverBar(true/false)` | At once |
| `window <w>x<h>` | Leaves full screen if needed (one tick), then sets the client area to that size in DIPs | At once |
| `fullscreen on` / `fullscreen off` | The Esc toggle, only if it differs | At once |
| `state` | One `dev script: state …` line (below) | At once |
| `stats` | `dev script: stats <Label>=<Value>` per stats row, then `dev script: stats track <SECTION> "<label>" stream <idx>` per panel row | At once |
| `snap <name>` | Pauses if playing, logs `dev script: snap <name> ready`, waits for `<name>.done` next to the script (20 s at most), resumes, logs `… done` or `… timed out` | That line |
| `wait <seconds>` | Real time | After the wait |
| `audio-offset earlier` / `later` / `reset` | One J / K / Shift+J press (tag `script`) | The change is in effect: `dev script: <n> audio offset <±ms> ms in effect` (its resync landed, or a seek bound it); `… held (paused)` while paused (the resync follows `play`); `… not applied (<why>)` with no video, no audio, a source that can't seek, the Finished card, or no resync target |
| `audio-offset <±ms>` (`+0`, `-150`, `+2000`: the sign is required) | The same setter, rounded to 50 ms and clamped to ±2 s | As above |
| `subtitle-offset earlier` / `later` / `reset` / `<±ms>` | One G / H / Shift+G press, or the set value (100 ms steps; files ±30 s, built-in −1 s … +30 s), on the shown track | The shown track's re-time is done: `dev script: <n> subtitle offset <±ms> ms re-timed`; at once `… not applied (no subtitles)` with subtitles off |
| `chapter next` / `prev` / `<n>` (n ≥ 1, no sign) | PgDn / PgUp, or the menu's pick of chapter n | A seek: its landing (`dev script: <n> landed, position <s>`). Otherwise at once: `dev script: <n> chapter: no seek (within 0.5 s\|last chapter\|<why ignored>)` |
| `update-offer` (M10) | Waits for the offer of the startup check (the check itself runs once at launch under the fake feed, the daily and disclosure gates skipped; the step never starts one) | The offer is in: `dev script: <n> update offered <X.Y.Z>`. Otherwise it goes on, with `dev script: <n> no offer (this build never checks); the script goes on`, or after a 30 s guard `dev script: <n> no offer after 30 s; the script goes on` |
| `update-card` (M10) | Opens the update card, as the menu item does | The card is open and either no item plays or the pause landed: `dev script: <n> update card open (<offer\|pageonly\|…>)`. Waits up to 30 s for the pause (`… update card: no pause after 30 s; the script goes on`). Put `state` after it |
| `update-choose update\|skip\|notnow\|page` (M10) | A button of the open card: Update and restart (or Install and restart), Skip this version, Not now, the release page | At once. `page` logs `update: dev: would open <url>` and opens no browser. `update` ends the run (the window closes for the update) on an installed kind with the assets; the portable kind's card only offers the page |
| `wake mouse\|click\|key` | OLED care's own input (the model's `Input`, as the real hooks call it; nothing is sent to the desktop) | At once. Logs `dev script: <n> wake <kind>: was black <bool>, swallowed <bool>` (a wake from black also logs `oled: woke (<kind>)` before it) |
| `quit` | The window's normal close | — |

Each step logs `dev script: <n> <step text>` as it starts. A parse error logs `dev script: line <n>: <reason>` and nothing runs; the
player keeps playing. A changed item stops the script, and so does a step that throws (`dev script: <n> failed: …`, a held bar is
let go). An `at` time not reached after 120 s of playing, or once the Finished or Error card shows, logs
`dev script: <n> at <time> not reached` and stops the script.

A scripted run never touches the owner's app data: there is no resume (nothing read, nothing saved, as in a check mode) and no
Cinemeta lookup (the cards show the cleaned file name, and the cache is not written). The state line has a fixed form:

```
dev script: state pos=<s.fff> playing=<bool> picture=<none|event <id> stream <s> start <s.fff>> overlay=<none|<id> [x,y,w,h; …]> text=<none|"…"> bar=<bool> fullscreen=<bool> host=<w>x<h> video=<x,y,w,h|none> audio=<idx|none> subtitle=<idx|off> awake=<bool> oled=<dim|awake> shift=<x>,<y> audio_offset=<±ms> audio_offset_in_effect=<±ms> subtitle_offset=<±ms|off> chapter=<n>/<count>|none update=<none|offered:X.Y.Z|downloading:N|verified|failed>
```

`picture` is the router's current picture, `overlay` what `PictureOverlay` draws (host rectangles), `text` the subtitle line (60
characters at most, quotes escaped), `video` the picture's rectangle (`PicturePlacement.PictureRect`), `awake` whether the display is held awake (`DisplayAwake`), `oled` `dim` while the screen is black or the stats panel is faded and `awake` otherwise, `shift` the overlay orbit's whole-DIP offset (`0,0` with care off), `playing` the play intent (no
card up). `audio_offset` is the wanted audio offset and `audio_offset_in_effect` the one the item's audio is served with; both are
always signed (`+0` for zero). `subtitle_offset` is the shown track's (`off` with subtitles off). `chapter` is the current chapter
(the landing hint counts), `0/<count>` before the first one, `none` without chapters shown. `update` is the update offer or the
download phase (`none` with no offer, a skipped version, or a feed that is off).

A scripted run reads and writes no settings: the audio offset starts at 0 (`sync: audio offset 0 ms (a scripted run reads no
settings)`) and subtitle offsets live for the session only.

Run it with `dev-run.ps1` (next to this file). It launches the exe with `--log` and the variable set for that process only, tails
the log, captures each snap with `PrintWindow` into `<OutDir>\<name>.png`, writes the `.done` file, copies the log to `OutDir` at
the end (closing the window at the timeout) and prints the steps, the snaps and the exit code. `OutDir` defaults to a folder under
`%TEMP%`. It refuses a Release exe and a Debug Marquee that is already running (single instance would take the launch).

```powershell
$script = Join-Path $env:TEMP "pictures-check.txt"
@"
# picture-pgs.mkv: track A shows one image at 1 s, two at 3 s
state
at 1.2 state
at 3.3 snap pgs-two
bar hold
state
bar release
seek 0.5
window 1280x720
at 3.3 state
stats
quit
"@ | Set-Content $script
.\.claude\skills\run-marquee\dev-run.ps1 -Exe $exe -Source $clip -Script $script
```

An M9 check on the chapter fixture (`chapters-sync.mkv` from the test clips; its subtitles start off, so its embedded track is
picked first; read the stream indexes from a first `stats`):

```
# chapters at 0, 4, 8, 12 s; a cue "Line two" from 5.0 to 7.0 s
subtitle 2
at 1 chapter next
state
chapter next
chapter prev
at 5.5 state
subtitle-offset +2000
state
at 7.5 state
audio-offset -150
stats
quit
```

Expect `chapter=2/4` after the first jump, `text="Line two"` at 5.5 s, `text=none` after the re-time (the cue moved to 7–9 s) and
`"Line two"` again at 7.5 s, then `sync: audio resync seek to …` and `sync: generation <g>: audio offset -150 ms in effect, first
audio sample stream <t> served <t> …` with served − stream = −0.150 s, and the stats row `Sync=audio −150 ms · subtitles +2.0 s`.
For one resync per burst: `audio-offset earlier nowait` three times, then `audio-offset earlier`.

### OLED care (scripted)

OLED care fades a static screen to black after 3 min without input, so a script shortens the wait with
`dev-run.ps1 -OledIdle 5s` (and `-OledStep 10s` for the orbit). A scripted run starts with care on and never reads or writes
the settings file (`settings-dev.json` in a Debug build); a check mode builds the model off. `wake click` stands in for the real click or key (no input is sent). A fade
or a wake also brings a `screen: … cursor=hidden|shown` line: the cursor hides while the screen is black. Check A, fade, wake and
playback wake (the snap is taken while already paused, as a snap on a playing item pauses it and restarts the count):

```
wait 2
pause
wait 3
state
wait 4
state
wait 1
snap dark
wake click
state
wake click
wait 7
play
state
wait 15
state
quit
```

Expect `oled=awake` at the first `state`, then one `oled: faded (paused)` and `oled=dim` at the second; `dark.png` all black (the
cover is at full opacity); `wake click` logging `oled: woke (click)` then `was black true, swallowed true`, and the next one `was
black false, swallowed false`; after the `wait 7`, a second `oled: faded (paused)`; `play` giving `oled: woke (playback)` and
`oled=awake`; and no `faded` line in the 15 s of playing. For the Finished card, `seek 86`, `wait 12`, `state` on a 90 s clip gives
`oled: faded (finished)`. For the orbit, `-OledStep 10s -OledIdle 600s`, `bar hold`, `pause`, then `state` and `snap` pairs: the
`shift=` moves 1 DIP per step, never more.

### The fake update feed (M10)

M10's update check has a Debug-only seam: a **fake feed** in a folder, served by a `FolderFeedHandler` instead of GitHub (no socket is
ever opened), the dev files (below) and an installer step that only logs what it would start. `dev-update-feed.ps1` (next to this
file) makes a feed folder and `dev-run.ps1` points a run at it.

```powershell
$feed = Join-Path $env:TEMP "marquee-feed"
.\.claude\skills\run-marquee\dev-update-feed.ps1 -Folder $feed -Version 0.0.2
.\.claude\skills\run-marquee\dev-run.ps1 -Exe $exe -Source $clip -Script $script `
  -UpdateFeed $feed -UpdateCurrent 0.0.1 -UpdateKind installed
```

- **`dev-update-feed.ps1 -Folder <outside the repo> -Version X.Y.Z`** writes `latest.json` (a GitHub-shaped latest release with the
  exact URLs and byte counts the feed validates), `Marquee-X.Y.Z-setup.exe` (4 KB of random bytes, never a program) and `SHA256SUMS`.
  `-BadChecksum` writes a wrong sums line (the download then fails its checksum). `-NoAssets` writes `latest.json` with no assets and
  no other file (enough for the portable kind). `-Force` overwrites the files of a feed folder that is not empty.
  **Never put a real installer in a feed folder**: it would run `--register`.
- **`dev-run.ps1 -UpdateFeed <folder> -UpdateCurrent <x.y.z> -UpdateKind installed|portable`** set `MARQUEE_DEV_UPDATE_FEED`,
  `MARQUEE_DEV_UPDATE_CURRENT` and `MARQUEE_DEV_UPDATE_KIND` for that process only; any not given is removed from its environment.
  The feed turns the check on at once (the daily and disclosure gates are skipped). `-UpdateCurrent` pretends to be that version.
  Always give `-UpdateKind`: without it the run classifies the build by reading HKCU, and a machine with no matching entry is
  `portable` (the card then only offers the release page).
- **The dev files** (a Debug run never writes a file the installed copy reads), in `%LOCALAPPDATA%\Marquee`: `update-dev.json`,
  `update-handoff-dev.json`, `updates-dev\` and `settings-dev.json`. Delete the first three before an independent run; a follow-up run
  (the "installed" verdict, "did not install") keeps them.
- **Steps:** `update-offer`, `update-card`, `update-choose update|skip|notnow|page` and the `state` field `update=` (see the tables above).
  `update-choose update` downloads, verifies, writes the pending record, closes the window and logs `update: dev: would start …`; the
  run exits by itself. Every other choice needs a `quit`.
- **The verdict:** run again with `-UpdateCurrent` set to the new version and no reset for `update: installed 0.0.2 (was 0.0.1)` (and the
  "Updated to Marquee 0.0.2" notice, which races the first paused card), or unchanged for `update: 0.0.2 did not install, still 0.0.1
  (attempt 1, installer log kept)`.

A scripted check of the whole flow (installed kind, current 0.0.1, feed 0.0.2):

```
update-offer
update-card
state
snap card
update-choose update
```

Expect the log lines `update: latest v0.0.2, running 0.0.1 → offered`, `card opened (menu, offer)`, `update=offered:0.0.2` with `playing=false`,
`user chose update`, `downloading …`, `verified sha256 …`, then `update: dev: would start …` and exit code 0. A run must never open a
browser or log a socket error; check that no Marquee setup process ran (`Get-Process` after the exit shows no `Marquee-*-setup`).

If the run ends any other way than by the app exiting (the timeout, an error, Ctrl+C), `dev-run.ps1` closes the window; a Marquee
that still won't exit is reported as `dev-run: WARNING Marquee pid <n> is still running`. Delete the PNGs and logs afterwards; never
commit them.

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
| `--overlay-check` | Cycles 13 overlay phases, 10 s each, over the playing video, for the owner's DV-safety check: none, buffering line, subtitle line, bottom bar, bar while scrubbing, notice line, paused, title block (M5: the paused card with an invented title), finished, error, black layer (OLED care's cover at full opacity), near-black layer (0.98), shift (the overlays nudged between the corners) |
| `--volume-check` | After `MediaOpened`, cycles 6 s volume phases (100%, 40%, 100%, muted, unmuted) for the owner's ear; the `core: audio routes:` line says which route each track takes |
| `--seek-test` | Runs 20 seeded-random seeks after `MediaOpened`, logs target, actual, delta and latency, then a summary line. Takes about 2.5 min |

## 5. Close cleanly

```powershell
$p.CloseMainWindow() | Out-Null; $p.WaitForExit(8000) | Out-Null; $p.HasExited
```

The process must exit within a few seconds. Auto-HDR restores on close. If it doesn't exit, that's a bug: investigate the teardown
order in `MainWindow.OnClosed`, which restores HDR first and unbinds the `MediaPlayerElement` before disposing the player.

Delete generated clips and logs afterwards; never commit them.
