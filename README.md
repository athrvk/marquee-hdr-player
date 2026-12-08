# Marquee

A clean, minimal **Dolby Vision, Dolby Atmos and HDR player** for Windows. It's built on WinUI 3 and Windows Media Foundation.
You use it as the external player for [Stremio](https://www.stremio.com/), or to open the video files you already have. Marquee reads the stream itself,
uses FFmpeg (LGPL) only to demux and to decode audio Windows can't, and hands the video and Dolby audio straight to Windows, so the
monitor switches to Dolby Vision and Atmos keeps its objects. It never freezes when the stream stalls.

## What works

- **Dolby Vision.** Profile 8.1 plays as Dolby Vision: the monitor shows its DV logo. Profile 7 plays its HDR10 base layer. Profile 5
  is **experimental and unverified**.
- **Auto-HDR.** For HDR and DV content, Marquee turns Windows HDR on before the video opens and puts it back when you close it,
  and after a crash, the next launch restores it.
- **Atmos with objects.** With Dolby's decoder installed, E-AC-3 Atmos goes to Windows compressed, and Dolby Atmos for Headphones
  renders the objects. Without it, FFmpeg decodes the 5.1 bed. TrueHD, DTS, FLAC and the rest are decoded by FFmpeg.
- **Never freezes.** A stalled or dropped stream is retried in the background with a 64 MB read-ahead. "Buffering…" only shows
  when playback really runs dry, and after 90 s of failure you get an error card with Retry. A slow start says "Opening…", or
  "Waiting for the stream…" when the server doesn't answer.
- **Picks tracks for you.** The audio in your Windows language, the best format (Atmos with objects first), and subtitles only when
  the audio isn't in your language. One key switches when it guesses wrong.
- **Text subtitles:** SubRip, ASS/SSA (as plain text), WebVTT and MP4 timed text, from inside the video or from a file next to it.
- **Picture subtitles:** PGS (Blu-ray) and VobSub (DVD) tracks inside the video, drawn where the disc put them and lifted above the bar.
- **Local files.** Double-click a video in Explorer, drop it on the window, or press `Ctrl+O`. Subtitle files next to it join the
  track list, and at the end of an episode the Finished card offers **Play next**.
- **Knows what it's playing.** The pause and finished cards show the title, episode and synopsis, looked up from the stream's file
  name on Cinemeta (Stremio's metadata service). If the lookup fails you get the cleaned file name, and playback never waits for it.
- **Resumes where you left off,** per file. Past 30 seconds and before the end, it picks up silently and says so for a moment;
  Home starts over.
- **One window.** Pick another episode in Stremio, or open another file, and it replaces the one playing, in the same window.
- **A minimal screen.** It opens full screen, with nothing but the picture while playing. Move the mouse for a thin bar. Pause for a small card. Finished and
  error cards have one clear way forward.

## Requirements

Windows 11, x64.

- [HEVC Video Extensions](https://apps.microsoft.com/detail/9NMZLZ57R3T7), for HEVC video.
- Dolby Vision Extensions (`DolbyLaboratories.DolbyVisionAccess`), for Dolby Vision. Without it, DV files play their base layer (HDR10 for profile 8.1).
- For Atmos objects: Dolby's free "Dolby Digital Plus decoder for PC OEMs" Store package (9NVJQJBDKN97). Without it, audio falls
  back to 5.1.
- Dolby Access with Dolby Atmos for Headphones, for spatial audio on headphones.
- An HDR-capable display for HDR and Dolby Vision. Marquee switches Windows HDR on by itself when the content needs it.

**Tested on** a Dolby Vision monitor with wired headphones. Non-DV displays, SDR-only PCs and Bluetooth Atmos through Marquee are
**untested** so far.

## Install

Marquee comes three ways. Install **one** copy, not two.

- **Microsoft Store** (once it is public). The Store signs and updates it, so there is no SmartScreen or Smart App Control prompt.
  It needs the same codec packages as the other copies (see Requirements).
- **GitHub Releases.** The project's [GitHub Releases](https://github.com/athrvk/marquee-hdr-player/releases) page has two builds of the same app, plus a `SHA256SUMS` file to check them:

  - **`Marquee-X.Y.Z-setup.exe`**, a per-user installer. It needs no administrator rights and installs to
    `%LOCALAPPDATA%\Programs\Marquee`. Uninstalling removes the app but keeps your resume points and logs in `%LOCALAPPDATA%\Marquee`.
  - **`Marquee-X.Y.Z-win-x64.zip`**, portable. Unzip it anywhere and run `Marquee.exe`. If you move the folder later, run
    `Marquee.exe --register` once from its new place.

**With both the Store copy and a GitHub copy,** each keeps its own resume points, settings and logs, and Windows sends Stremio's
"Play" to whichever you chose in Default apps. If both play at once, each switches and restores Windows HDR on its own record, so
one can switch it off under the other. Run one copy at a time, or better, keep only one.

**Uninstalling the Store copy removes its data** (resume points, settings, logs). If Marquee crashed with Windows HDR on, open
Marquee once before you uninstall, because it puts HDR back at the next start. Uninstalling runs no code, so otherwise switch HDR
off in Settings, System, Display.

The installed copy can update itself after asking you; the zip copy tells you when a new version is out and links to the release
page. The Store copy is updated by the Store. See [Updates and privacy](#updates-and-privacy).

**The GitHub builds are not code-signed yet,** so Windows warns about them (the Store copy is signed by the Store):

- **SmartScreen** ("Windows protected your PC"): choose **More info**, then **Run anyway**.
- **Smart App Control**, if it is on (enforcement mode), blocks unsigned apps and has no way to allow a single one. Your options are
  to turn Smart App Control off in Windows Security or to wait for a signed release.

## Updates and privacy

GitHub builds (the installer and the zip) check for a newer release. Nothing else in Marquee talks to GitHub. Debug builds never check, and neither does the Store copy. The [privacy page](PRIVACY.md) covers all copies.

- **What is sent:** once a day at most, Marquee sends one unauthenticated HTTPS `GET` to `api.github.com` for the latest release.
  GitHub sees your IP address and the request time, as it does for any download from the releases page. The request carries no
  version, no identifier, no cookie and nothing about what you watch; the only thing that names the app is the User-Agent, `Marquee`. Nothing is sent to Marquee's authors, and there is no telemetry.
- **When it starts:** only after Marquee has told you, and from the next launch.
- **What isn't sent:** anything else, unless you choose to update. Then the installer and `SHA256SUMS` are downloaded from the same
  release, and Marquee checks the installer against them before it runs it.
- **How to turn it off:** the "Check GitHub for a new version once a day" switch on the setup card (the ready screen's Setup link), or
  `"updateCheck": false` in `%LOCALAPPDATA%\Marquee\settings.json` (the GitHub copies' file; the Store copy has no update switch).
- **Zip and Store copies:** the zip copy only tells you a new version exists and points to the release page; it never downloads or
  installs anything. The Store copy never checks and never downloads, because the Store updates it.

## Opening local files

Marquee plays `.mkv .mp4 .m4v .mov .webm .ts .m2ts .avi`. It registers itself for them for your user only, so there are five ways in:

- **Explorer:** right-click a video, **Open with**, **Marquee video**. Windows doesn't let an app make itself the default, so if you want
  double-click, choose Marquee for that file type in **Settings, Apps, Default apps** (Marquee never asks).
- **Drop** a video (or an `.m3u`) on the window. Only the first suitable file is opened. If you drag something Marquee can't open, the
  window says "Marquee can't open that file".
- **Open file**, the link on the ready screen.
- **`Ctrl+O`**, the same file picker at any time. Playback keeps going while it is open, and Cancel changes nothing.
- The command line, as below.

Each way replaces what is playing, as a Stremio hand-off does. A file that is missing or can't be read shows "Marquee can't open this
file", with just Close. An `.m3u` plays its first playable entry, a URL or a local file.

**Subtitle files.** In the video's folder, a file named like the video and ending in `.srt`, `.ass`, `.ssa` or `.vtt` joins the
subtitle list, labelled with " · file" (for `Northbound.S01E03.mkv`: `Northbound.S01E03.srt`, `Northbound.S01E03.en.srt`,
`Northbound.S01E03.English.SDH.srt`). Tags between the name and the extension set the label: a language (`en`, `eng`, `English`),
`forced`, and `sdh` or `cc` for hearing impaired (`hi` too, after a language tag: `.en.hi.srt`). Up to 20 files, 5 MB each.

Marquee picks one the way it does for subtitles inside the video: with audio in your language, none turn on (a forced track
excepted); with foreign audio, a track in your language turns on. **A file with no language tag counts as your language**, so a foreign
film with a plain `Film.srt` next to it shows subtitles, and an English show with `Show.en.srt` doesn't. When an embedded track and a file
tie, the embedded one wins. `S` cycles through file tracks too. Picture subtitles (PGS, VobSub) work from inside the video, not as files next to it.

**Play next.** When an episode ends and the next one sits in the same folder, the Finished card says "Up next: S1 · E5" (with its name when
Marquee knows it) and offers **Play next**, **Watch again** and **Close**. It is never automatic. Marquee offers it only when the file is
clearly the same show's next episode. Stremio streams don't get it, since choosing the next stream stays in Stremio.

## First run and Stremio setup

Start Marquee once. With nothing to play it shows a ready screen and a **setup card**. Marquee registers itself for `.m3u` and
`.m3u8` files, for your user only, but Windows doesn't let any app make itself the default, so two steps are yours:

1. In Stremio 5, open Settings, Player, and under Advanced set **Play in external player** to **M3U playlist**. Stremio then
   writes a small `.m3u` file and opens it with whatever app Windows uses for `.m3u`.
2. In Windows, make Marquee that app. The card's **Open Default apps** button opens Marquee's own page in Settings; pick Marquee
   for `.m3u` there. The card shows a tick when it's done, and stops appearing once Marquee is the default. If you only dismiss it, it can return after an update.

The card also has one switch: **Switch Windows HDR on automatically** for HDR and Dolby Vision videos (on by default). Turn it off
and Marquee never touches your display setting. The ready screen's "Setup" link brings the card back.

After that, every Play in Stremio opens in Marquee.

For a beginner-friendly walkthrough, with the Store add-ons and an FAQ, see the
[step-by-step guide to Dolby Vision on Windows with Stremio](https://gist.github.com/athrvk/ec833feb067b5d67242190ef7383f312).

**Known limits**

- Unsigned, as above.
- Stremio's "Continue watching" doesn't update when you watch in Marquee: Stremio gets nothing back from an external player.
  Marquee remembers where you stopped on its own.
- HLS and DASH streams aren't supported yet; the error card says so.

## Using it from a command line

Marquee plays a local file, an http(s) URL, or an `.m3u` / `.m3u8` playlist (it plays the playlist's first playable entry):

```powershell
Marquee.exe <file | http(s) URL | .m3u> [--log]
Marquee.exe -- <http(s) URL>
```

Everything after `--` is the source, so a URL is never mistaken for a flag. Only one Marquee runs: a second launch hands its
source to the running one, which replaces what's playing. `--register` and `--unregister` write or remove Marquee's per-user
registry entries and exit (the installer runs them).

**The Store copy** answers to `Marquee.exe` through an app execution alias, so the commands above work from a terminal and from
Run. `--register` does nothing there, and `--unregister` only puts back a display Marquee left in HDR. Windows registers the Store copy's file types itself.

Other flags are for development checks: `--overlay-check`, `--seek-test` and `--volume-check`.

## Logs

Marquee always writes a log, so a Stremio launch that goes wrong leaves something to look at. It's in `%LOCALAPPDATA%\Marquee\logs\`
(`marquee_<date>_<time>_<pid>.log`): one file per session, the newest 10 kept, 10 MB at most each. Lines are masked as they're written:
stream ids and query strings are cut out of URLs, your user folder shows as `~`, and other folders are hidden. **File names and titles
stay**, so **read a log before you attach it to a public issue**. `--log` adds detail (per subtitle line, per sample, repeated stall
lines) for when a developer asks.

**The Store copy** keeps its logs in its own package folder, `%LOCALAPPDATA%\Packages\<Marquee's package folder>\LocalState\logs\`,
with the same file names and the same masking. Its start line (the first line after the log's two header lines) says `(store)` after the version.

## Keys

| Key | Action |
|---|---|
| Space, or click | Pause / play |
| ← / → | Back 5 s / forward 10 s |
| F, or double-click | Full screen |
| Esc | Close the panel, else leave full screen |
| T | Audio & subtitles panel |
| A | Next audio track |
| S | Next subtitle track (then Off) |
| C | Subtitles on / off |
| J / K | Audio sync: 50 ms earlier / later (within ±2 s). Remembered across titles and launches |
| Shift+J | Audio sync back to 0 |
| G / H | Subtitle sync, on the subtitles shown: 0.1 s earlier / later (subtitle files ±30 s; built-in subtitles −1 s to +30 s). Remembered per title and per subtitle track |
| Shift+G | Subtitle sync back to 0 |
| PgUp / PgDn | Previous / next chapter (PgUp more than 3 s into a chapter goes back to its start) |
| M | Mute |
| ↑ / ↓ | Volume (or move in the panel) |
| Enter | Pick in the panel; Retry on the error card; Play next (when offered) or Watch again on the Finished card |
| Ctrl+O | Open a file |
| I | Stats for nerds on / off |
| Right-click, Shift+F10 or the Menu key | The menu: Play/Pause, Audio and Subtitles (tracks and sync), Chapters (when the video has them), Open file, Full screen, Copy debug info, Stats for nerds |
| Home | Undo a resume (start over) |
| Media keys | Play / pause, and Next for Play next. The Windows media flyout shows the title |

Click or drag on the bottom bar's line to seek. Click the remaining time to see the total. A video with chapters shows a small mark
on the line at each chapter, and hovering the line shows the chapter's title above the time.

### Stats for nerds

Press `I` (or pick it in the right-click menu) to show a small readout at the top-right: the video format, Dolby Vision, the colour
path, the audio, the source, the read-ahead and buffer, and the position. It is dim and has no backing, it never pauses or dims the
picture, and it takes no keys. Press `I` again or click its `[×]` to hide it. It stays across items. A value Marquee doesn't know
shows `—`. The Frames row shows the viewport only: Windows doesn't report dropped frames to the player.

**Copy debug info** (in the menu) puts the same rows on the clipboard, with the version and the time, ready for a bug report. It is
masked like the log (no stream link, no profile path), but read it before you post it.

The menu opens on a right-click over the picture, or with Shift+F10 or the Menu key. It doesn't open over the Error or Finished
cards or the open track panel. While it is open, the player's keys go to the menu.

## Build and test

You need the .NET 10 SDK. The tests also need the ffmpeg CLI, from the `MARQUEE_FFMPEG` environment variable or from PATH; they
generate their own tiny test clips with it.

```powershell
dotnet build Marquee.sln -c Debug
dotnet test tests/Marquee.Core.Tests -c Debug
```

The app builds to `src/Marquee.App/bin/x64/Debug/net10.0-windows10.0.26100.0/win-x64/Marquee.exe`. It's unpackaged and
self-contained, and the LGPL FFmpeg 8 DLLs are copied next to it.

## Status

Milestones 1 to 8 are built: the engine, resilience and seeking, tracks and subtitles, the screen states, launch, identity and
release (registration, the first-run card, single instance, titles, resume, and the GitHub Actions release build), local files
(Open with and drop, subtitle files, Play next, always-on logs and Windows media keys), the right-click menu and stats for nerds,
and picture subtitles (PGS and VobSub) with an engine sweep. M8's SDR, Dolby Vision and HDR10 checks have passed; picture
subtitles over Dolby Vision are still to be checked. The first public release,
[v0.5.0](https://github.com/athrvk/marquee-hdr-player/releases/tag/v0.5.0), is out. Still to come is on the
[open items](docs/open-items.md) list; the big one is code signing.

## Documentation

- [Architecture](docs/architecture.md): how Marquee works, with diagrams.
- [Design](docs/design/): the binding [playback design](docs/design/playback-design.md), and the milestone designs that refine it.
- [Dolby Vision and Atmos findings](docs/dolby-vision-and-atmos.md): the recipe the player follows.
- [Research](docs/research/): [Dolby Atmos playback on Windows](docs/research/atmos-on-windows.md), why most players only get the
  5.1 bed, and the notes behind it.
- [Acceptance](docs/acceptance/): the hands-on check results for each milestone (Dolby Vision, Atmos, overlays, seeking, stalls).
- [Open items](docs/open-items.md): known gaps and deferred work.
- [CONTRIBUTING.md](CONTRIBUTING.md): build, test and commit rules. [AGENTS.md](AGENTS.md) has the full rulebook (human or AI).

## Principles

Convention over configuration: the player picks the right track, subtitles and output on its own, and settings come later only where needed.

## License

[Apache-2.0](LICENSE). Not affiliated with Dolby Laboratories or Stremio. Dolby, Dolby Vision and Dolby Atmos are trademarks of
Dolby Laboratories.

The app icon is ["Movie" by Magnific from Flaticon](https://www.flaticon.com/free-icon/movie_4831192), used under the
[Flaticon license](https://www.flaticon.com/legal) (free with attribution). It is not covered by the Apache-2.0 license.

Third-party software: Marquee ships the FFmpeg 8 shared libraries, licensed under the LGPL. Their licence texts (FFmpeg's and
those of the libraries it is built with) ship in each release under `THIRD-PARTY/FFmpeg/`, beside Marquee's own `LICENSE.txt`.
