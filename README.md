# Marquee

A clean, minimal **Dolby Vision, Dolby Atmos and HDR player** for Windows. It's built on WinUI 3 and Windows Media Foundation.
Today you use it as the external player for [Stremio](https://www.stremio.com/); opening local files comes later. Marquee reads the stream itself,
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
  when playback really runs dry, and after 90 s of failure you get an error card with Retry.
- **Picks tracks for you.** The audio in your Windows language, the best format (Atmos with objects first), and subtitles only when
  the audio isn't in your language. One key switches when it guesses wrong.
- **Text subtitles:** SubRip, ASS/SSA (as plain text), WebVTT and MP4 timed text.
- **Knows what it's playing.** The pause and finished cards show the title, episode and synopsis, looked up from the stream's file
  name on Cinemeta (Stremio's metadata service). If the lookup fails you get the cleaned file name, and playback never waits for it.
- **Resumes where you left off,** per file. Past 2 minutes and before the end, it picks up silently and says so for a moment;
  Home starts over.
- **One window.** Pick another episode in Stremio and it replaces the one playing, in the same window.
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

Download from the project's [GitHub Releases](https://github.com/athrvk/marquee-hdr-player/releases) page. Each release has two builds of the same app, plus a `SHA256SUMS` file to check them:

- **`Marquee-X.Y.Z-setup.exe`**, a per-user installer. It needs no administrator rights and installs to
  `%LOCALAPPDATA%\Programs\Marquee`. Uninstalling removes the app but keeps your resume points and logs in `%LOCALAPPDATA%\Marquee`.
- **`Marquee-X.Y.Z-win-x64.zip`**, portable. Unzip it anywhere and run `Marquee.exe`. If you move the folder later, run
  `Marquee.exe --register` once from its new place.

**Marquee is not code-signed yet,** so Windows warns about it:

- **SmartScreen** ("Windows protected your PC"): choose **More info**, then **Run anyway**.
- **Smart App Control**, if it is on (enforcement mode), blocks unsigned apps and has no way to allow a single one. Your options are
  to turn Smart App Control off in Windows Security or to wait for a signed release.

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

Marquee plays a local file, an http(s) URL, or an `.m3u` / `.m3u8` playlist (it plays the playlist's first http(s) entry):

```powershell
Marquee.exe <file | http(s) URL | .m3u> [--log]
Marquee.exe -- <http(s) URL>
```

Everything after `--` is the source, so a URL is never mistaken for a flag. Only one Marquee runs: a second launch hands its
source to the running one, which replaces what's playing. `--register` and `--unregister` write or remove Marquee's per-user
registry entries and exit (the installer runs them).

`--log` writes a log to `%LOCALAPPDATA%\Marquee\logs\`. Other flags are for development checks: `--overlay-check`, `--seek-test` and
`--volume-check`.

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
| M | Mute |
| ↑ / ↓ | Volume (or move in the panel) |
| Enter | Pick in the panel; Retry or Watch again on those cards |

Click or drag on the bottom bar's line to seek. Click the remaining time to see the total.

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

Milestones 1 to 5 are built: the engine, resilience and seeking, tracks and subtitles, the screen states, and launch, identity and
release (registration, the first-run card, single instance, titles, resume, and the GitHub Actions release build). The first
public release, [v0.5.0](https://github.com/athrvk/marquee-hdr-player/releases/tag/v0.5.0), is out. Still to come is on the
[open items](docs/open-items.md) list; the big ones are opening local files and code signing.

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
