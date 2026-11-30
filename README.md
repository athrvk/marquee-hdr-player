# Marquee

A clean, minimal media player for Windows that plays **Dolby Vision** and **Dolby Atmos**. It's built on WinUI 3 and Windows Media Foundation,
and it's designed to be the external player for [Stremio](https://www.stremio.com/).

> Status: early. The player itself isn't built yet. This repo holds the spike that proved the hard parts and the research behind it.

## What works so far (spike, `dv-spike/`)

- **Dolby Vision from MKV** in an unpackaged (non-Store) WinUI 3 app: the monitor switches to Dolby Vision. MKV packets go to a
  `MediaStreamSource` with two extra media-type attributes. The recipe is in [FINDINGS](dv-spike/FINDINGS.md).
- **Dolby Atmos with objects (E-AC-3 JOC) on headphones**: the compressed track goes to Windows' Dolby Digital Plus decoder, and
  Dolby Atmos for Headphones renders it. FFmpeg-based players (VLC and others) decode only the 5.1 bed.
- Both together from a real MKV stream, in sync.

## Requirements (Windows 11)

- [HEVC Video Extensions](https://apps.microsoft.com/detail/9NMZLZ57R3T7) and Dolby Vision support for DV
- For Atmos objects: Dolby's free "Dolby Digital Plus decoder for PC OEMs" Store package (9NVJQJBDKN97). Without it, audio falls back to 5.1.
- Dolby Access with Dolby Atmos for Headphones, for spatial audio on headphones

## Research

- [Dolby Atmos playback on Windows](reports/Dolby%20Atmos%20playback%20on%20Windows.md): why most players only get the 5.1 bed, and the options

## Principles

Convention over configuration: the player picks the right track, subtitles and output on its own, and settings come later only where needed.

## License

[Apache-2.0](LICENSE). Not affiliated with Dolby Laboratories or Stremio. Dolby, Dolby Vision and Dolby Atmos are trademarks of
Dolby Laboratories.

The app icon is ["Movie" by Magnific from Flaticon](https://www.flaticon.com/free-icon/movie_4831192), used under the
[Flaticon license](https://www.flaticon.com/legal) (free with attribution). It is not covered by the Apache-2.0 license.
