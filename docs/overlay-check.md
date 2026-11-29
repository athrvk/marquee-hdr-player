# M1 human checks (2026-11-29)

Setup: Windows 11, an HDR monitor with Dolby Vision, Dolby Vision Extensions installed, and Dolby's "Dolby Digital Plus decoder for PC
OEMs" installed. Headphones were wired through the monitor, with Dolby Atmos for Headphones on. Build: branch `m1-engine` @ 3c00e70,
Debug x64.

## Playback (plan Task 9)

| Source | Loaded | Monitor | Sound |
|---|---|---|---|
| Local MKV: DV profile 8.1 clip + Dolby's JOC "special" test audio | `DolbyVisionPlugin.dll`, `DolbyDDPDecMft.dll` | DV logo + picture | patterned noise, so the Atmos objects were decoded |
| Stremio stream (DV 8.1 + E-AC-3 Atmos, MKV over HTTP) | both | DV logo + picture | clear, in sync |

The log showed `dolbyVisionInstalled=True dolbyDecoderPresent=True`, hevc video and eac3 audio, and MediaOpened at 3840x2160.

## Overlay over Dolby Vision (plan Task 10)

Run: `Marquee.exe <stream> --overlay-check` on the Stremio stream. Each phase lasted 10 s, and at least one full cycle was watched.

| Phase | DV logo stays on (no blink or mode change) | Text brightness |
|---|---|---|
| 1 none | yes | n/a |
| 2 hairline (2 px, bottom) | yes | n/a |
| 3 buffering line ("Buffering…" + bar, top-left) | yes | comfortable |
| 4 subtitle line (white, bottom-centre) | yes | comfortable |
| 5 paused card (45% dim + card text) | yes | comfortable |

**Result:** XAML overlays drawn over the DV `MediaPlayerElement` keep the monitor in Dolby Vision. Plain white XAML text is comfortable on
HDR. The intermission UI design can proceed as specified.
