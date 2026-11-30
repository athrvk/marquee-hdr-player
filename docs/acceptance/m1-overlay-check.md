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

## Auto-HDR (plan Task 11, after the final-review fix wave)

Finding that motivated it: with Windows HDR off, the DV plugin loads, but the monitor stays out of Dolby Vision mode (tone-mapped, no logo).

| Check | Result |
|---|---|
| HDR on + SDR clip (read-only) | detected `enabled=True` (INFO_2 value 0x33, activeColorMode 2); the setting was left alone; no state file |
| HDR off + DV clip | Marquee switched HDR on before opening, then showed the DV logo + picture (and Atmos patterned noise) |
| Close the window | HDR switched back off; the state file was removed; the process exited in about 0.9 s |
| Force-kill mid-playback, relaunch on an SDR clip | at startup: "restoring … left on by a previous run". HDR was off on the monitor; the state file was removed |

**Result:** auto-HDR switches on, restores on close and recovers after a crash, as the spec requires.

