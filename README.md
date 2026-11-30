# Marquee

A clean, minimal media player for Windows that plays **Dolby Vision** and **Dolby Atmos** properly. It's built on WinUI 3 and Windows
Media Foundation, and it's designed to be the external player for [Stremio](https://www.stremio.com/). Marquee reads the stream itself,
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

## Using it with Stremio

Marquee plays a local file, an http(s) URL, or an `.m3u` / `.m3u8` playlist (it plays the playlist's first http(s) entry):

```powershell
Marquee.exe <file | http(s) URL | .m3u> [--log]
```

To use it from Stremio:

1. In Stremio, choose Settings, Player, External player, **M3U Playlist**. Stremio then writes a small `.m3u` file and opens it with
   whatever app Windows uses for `.m3u`.
2. Make Marquee that app: right-click any `.m3u` file, choose Open with, Choose another app, then "Choose an app on your PC",
   browse to `Marquee.exe` and pick "Always". (Marquee doesn't register itself yet.)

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

Milestones 1 to 4 are built: the engine, resilience and seeking, tracks and subtitles, and the screen states. Still to come
(milestone 5, launch and identity):

- Title, year, episode and synopsis on the cards (from the stream's file name and Cinemeta).
- Resume where you left off, with Home to undo it.
- Registering as an `.m3u` app, and a first-run card that explains the two one-time steps.
- Single instance: a new launch replaces what's playing.
- The one-time hint about Dolby's decoder when it's missing.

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
