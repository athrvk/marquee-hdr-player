# Marquee: Microsoft Store listing (draft)

Text for the owner to paste into Partner Center. The claims were checked against the code (see the spec's Build notes).

Note (not part of the paste): the Description below, from its first line to the Apache-2.0 line, is 1,556 characters; Partner Center allows 10,000. The links to the codec apps' Store pages go in Additional system requirements.

## Description

Marquee is an independent video player. It is not affiliated with or endorsed by Stremio. To play streams, you need Stremio installed and set to use Marquee as its external player; Marquee plays the streams your own Stremio gives it. It also opens video files on your PC.

Marquee is a clean, minimal player for Dolby Vision, Dolby Atmos and HDR. It plays Dolby Vision profile 8.1, passes Atmos objects to Dolby's decoder, and switches Windows HDR on for HDR and Dolby Vision video and back afterwards, with a restore that survives a crash. It never freezes on a stalled stream: it waits, retries and says so.

It picks audio and subtitles for you, shows text and picture subtitles, remembers where you stopped each file, and keeps to one window that follows Stremio. For local files it plays the next episode. A stats-for-nerds panel shows what is playing.

Codec notes. Marquee uses what Windows has installed, and never bundles these. Get them from the Microsoft Store:
- HEVC Video Extensions, for HEVC video. Most 4K, HDR and Dolby Vision files are HEVC.
- Dolby Vision Extensions, for Dolby Vision (many PCs have it). Without it, Dolby Vision profile 8.1 plays its HDR10 base layer.
- Dolby's "Dolby Digital Plus decoder for PC OEMs", for Atmos objects. Without it, Atmos plays as a 5.1 bed, and Marquee says so once.
- Dolby Access, with Dolby Atmos for Headphones, for spatial audio on headphones.
- An HDR-capable display for HDR and Dolby Vision. Windows 11, x64.

Marquee is open source (Apache-2.0): https://github.com/athrvk/marquee-hdr-player

## Short description

A clean Dolby Vision, Dolby Atmos and HDR player for Windows. Use it as Stremio's external player, or to open your own video files.

## Features (one per line)

- Dolby Vision profile 8.1
- Atmos objects through Dolby's decoder
- Auto-HDR with crash-safe restore
- Never freezes on a stalled stream
- Automatic audio and subtitle picks
- Text and picture subtitles
- Resume per file
- One window that follows Stremio
- Local files, with Play next
- Stats for nerds

## Search terms (7)

`Dolby Vision`, `Dolby Atmos`, `HDR player`, `video player`, `MKV player`, `4K HDR`, `media player`

"Stremio" is never a search term (a third-party brand there invites a keyword-misuse finding; the disclosure already names it).

## Additional system requirements

- Windows 11, x64.
- HEVC Video Extensions, for HEVC video: https://apps.microsoft.com/detail/9NMZLZ57R3T7
- Dolby Vision Extensions, for Dolby Vision (without it, profile 8.1 plays its HDR10 base layer): https://apps.microsoft.com/detail/9PLTG1LWPHLF
- Dolby's "Dolby Digital Plus decoder for PC OEMs", for Atmos objects (without it, a 5.1 bed): https://apps.microsoft.com/detail/9NVJQJBDKN97
- Dolby Access, with Dolby Atmos for Headphones, for spatial audio on headphones: https://apps.microsoft.com/detail/9N0866FS04W8
- An HDR-capable display, for HDR and Dolby Vision.

## Category

The owner picks in Partner Center (closest: Music & video).

## Privacy policy URL

`PRIVACY.md` on `main`: https://github.com/athrvk/marquee-hdr-player/blob/main/PRIVACY.md

## Owner checks

- The Dolby Vision Extensions and Dolby Access links were confirmed by opening their `apps.microsoft.com` pages (names matched). HEVC and the Dolby Digital Plus decoder come from the README.
- What a user sees without HEVC Video Extensions has not been tested here, so the text states the requirement only.
