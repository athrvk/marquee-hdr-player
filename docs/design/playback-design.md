# Marquee v1: playback design

Date: 2026-11-29. Status: draft for approval. Scope: the playback screen only. Browsing is a later project.

**Calls made by the designer rather than the owner** (check these):
- The automatic-choice details: track ranking, untagged languages, resume thresholds, keys.
- The resilience numbers (8 s stall timeout, 64 MB read-ahead, 90 s error limit).
- The stall acceptance test: suspending the server process.
- Treating profile 5 as a test task.
- Text-only subtitles in v1.
- The UI timings.

## Intent

Marquee is a clean, minimal Windows player for Stremio streams that plays **Dolby Vision** and **Dolby Atmos (with objects)** properly.
It replaces the closed-source player used today, which has three problems:

1. It freezes when Stremio's local streaming server stalls mid-request. It has no timeout and no retry. This is the main reason the
   project exists.
2. Subtitles from Stremio add-ons are lost when Stremio hands the stream over.
3. Its UI is cluttered.

The look follows Apple TV's player: nothing on screen but the picture until you need something. **Convention over configuration**:
Marquee picks the audio track, subtitles, picture mode and output by itself. Settings may come later, and only where a convention
proves wrong.

The Dolby Vision spike proved the hard parts. [Dolby Vision and Atmos: findings](../dolby-vision-and-atmos.md) is the **normative recipe** for Dolby Vision
and Atmos. Follow it exactly.

## Goals

- **G1:** play a Stremio stream handed over as an M3U playlist, with Dolby Vision (monitor switches to DV) and Atmos objects (through
  Dolby's DD+ decoder when it's installed).
- **G2:** never freeze on a stalled network read. Show a buffering state, keep retrying, and recover by itself.
- **G3:** a clean "intermission" playback UI (below).
- **G4:** pick the audio and subtitle tracks automatically and correctly, including on multi-language files.
- **G5:** seek reliably (scrubbing and ±10 s).
- **G6:** show the title, episode and synopsis without any setup or sign-in.
- **G7:** resume where you left off.

## Non-goals (v1)

- Browsing, a library, or catalogs. That's a later project.
- Choosing streams. Stremio always does that (see constraints).
- External subtitle fetching and Stremio account sign-in. Those are "option B", later.
- Image-based subtitles (PGS, VobSub). Text subtitles only in v1.
- Software video decoding. Video must be decodable by Windows (HEVC incl. DV, H.264, AV1).
- Dolby Vision profile 7 enhancement layers (see the DV scope below).
- A settings screen.

## Anti-goals

- Any UI that sits on the picture while it plays, beyond a hairline progress line on mouse move.
- Freezing silently. Every wait must be visible and recoverable.
- Any torrent search, download or source handling.
- Becoming a front-end for mpv or VLC: the reason to exist is native DV and Atmos through Windows.

## Constraints

- **Stream choice stays in Stremio.** In this setup stream sources come from torrent add-ons, and this project builds no torrent tooling.
  Marquee only plays the URL it's given and reads that stream's file name.
- **The Stremio hand-off passes only a URL** (confirmed in `Stremio/stremio-shell-ng` `src/stremio_app/external_player.rs`). On Windows,
  Stremio offers two outside players. "VLC" spawns `vlc.exe` from VLC's App Paths entry. "M3U Playlist" writes
  `%USERPROFILE%\Downloads\Stremio\playlist.m3u` containing exactly `#EXTM3U`, `#EXTINF:0`, and one http(s) URL, then opens it with
  `cmd /C start`. There's no title, no episode and no subtitles.
- **Dolby Atmos objects** need Dolby's free Store package "Dolby Digital Plus decoder for PC OEMs" (9NVJQJBDKN97). Without it, Windows
  has no E-AC-3 decoder at all.
- **Windows 11, x64.** Unpackaged, self-contained .NET 10 and Windows App SDK (WinUI 3), as in the spike.
- **Public repo, Apache-2.0.** Ship FFmpeg as LGPL shared DLLs (dynamic linking).

## Approaches considered

| Decision | Options | Picked | Why |
|---|---|---|---|
| Scope | (a) playback only, (b) playback + Netflix-style browsing | **(a)** | Browsing later. The main win now is the player. |
| Look | (A) Apple TV bar, (B) Netflix control row, (C) "intermission" | **C** | Cleanest: the picture stays bare while playing, and pause becomes an info card. |
| Launch and metadata | (A) M3U handler + identify the title from the file name, (B) Stremio account link, (C) pose as VLC | **A now, B later** | No sign-in and works on day one. B adds exact metadata and add-on subtitles later. C hijacks VLC and is fragile. |
| Engine | (A) own C# MKV parser, (B) FFmpeg demuxes through our network reader and we steer what goes to Windows, (C) patch FFmpegInteropX | **B** | FFmpeg ships anyway for audio Windows can't decode. B covers every container, seeking and subtitle tracks, and keeps network reads (the stall fix) and the DV/Atmos hand-off in our code. A is a big parser job and MKV-only. C means maintaining a C++ fork, and DV would depend on a fragile hook. |

## Architecture

```mermaid
flowchart LR
  S[Stremio] -->|playlist.m3u| W[Windows .m3u handler]
  W --> M[Marquee]
  M --> ID[Identify title]
  ID -->|file name| C[Cinemeta]
  M --> R[Resilient reader]
  R -->|AVIO| F[FFmpeg demux]
  F -->|compressed HEVC + DV tags| MSS[MediaStreamSource]
  F -->|compressed E-AC-3 when Dolby MFT present| MSS
  F -->|other audio| D[FFmpeg decode to PCM] --> MSS
  F -->|text subtitle packets| T[TimedMetadataTrack cues]
  MSS --> MP[MediaPlayer + MediaPlayerElement]
  T --> MP
```

- **Resilient reader.** HTTP range reads with a per-read stall timeout, retry with backoff, and read-ahead. FFmpeg reads only through
  it, via a custom `AVIOContext` with read and seek callbacks. FFmpeg never opens the network itself.
  - **A server that ignores Range requests:** a stall on it is fatal. *(Ruling at the M1 review: without Range the read can't resume
    where it stalled. Open to revisit; see [open items](../open-items.md).)*
- **Demux.** libavformat via C# bindings (FFmpeg.AutoGen or equivalent), with the FFmpeg 7/8 LGPL shared DLLs. The demuxer produces packets, timestamps,
  codec parameters and side data (DOVI config record, HDR mastering metadata).
- **One `MediaStreamSource`** carries video and audio, as in the spike (`MssSpike.cs`, `AudioFeed.cs`):
  - Video: compressed HEVC/H.264/AV1 to Windows. HEVC is converted to Annex-B with the VPS/SPS/PPS sequence header.
  - DV attributes are set on the descriptor at creation, using the minimal recipe from the DV and Atmos findings.
  - Audio: compressed E-AC-3/AC-3 when the Dolby decoder MFT is present (checked with `CodecQuery`), otherwise decoded by FFmpeg to
    float PCM with the correct channel mask. AAC and MP3 go to Windows compressed. Everything else is decoded by FFmpeg.
- **Subtitles.** Text subtitle packets go to a `TimedMetadataTrack` (`TimedTextCue`) on the `MediaPlaybackItem`. They're rendered by
  `MediaPlayerElement`, or by our own overlay if that renders better on HDR. Text is white at roughly SDR reference white, never HDR peak.

### Dolby Vision scope

| Profile | v1 behaviour |
|---|---|
| 8.1 (HDR10-compatible) | Supported and verified. Codec string `dvhe.08`, RPU NAL type 62 |
| 5 | Attempted with `dvhe.05` + 62 and logged. **Unverified**: the app can't detect DV success (only the monitor's OSD shows it), so this is a **test task** for whoever has a profile 5 file, not runtime behaviour. Until it's verified, the README lists profile 5 as experimental |
| 7 (BD remux, enhancement layer) | Play the HDR10 base layer: no DV tags, with the RPU (NAL 62) and enhancement-layer (NAL 63) units dropped |
| 8.4 (HLG), AV1 DV (`dav1.10`) | HDR/HLG as Windows plays it. No DV tags in v1 |

Profile and compatibility ID come from FFmpeg's `AV_PKT_DATA_DOVI_CONF` stream side data.

**Who v1 is for (owner's decision):** the owner's setup first, meaning a DV-capable display with Dolby's Windows extensions installed.
- Marquee sets the DV tags only when the Dolby Vision Extensions package (`DolbyLaboratories.DolbyVisionAccess`, with
  `DolbyVisionPlugin.dll`) is installed. Otherwise it plays the HDR10 base layer without DV tags.
- Behaviour on non-DV displays, with Windows HDR off, on SDR-only PCs, and with Bluetooth Atmos through the engine is **untested**.
  The README says so. Broader testing comes after v1.

### Audio codec matrix

| Codec | Dolby MFT present | Dolby MFT absent |
|---|---|---|
| E-AC-3 (incl. Atmos JOC), AC-3 | compressed to Windows: objects on Atmos for Headphones | FFmpeg → PCM 5.1 (bed only). One-time hint about the Store package |
| AAC, MP3 | compressed to Windows | compressed to Windows |
| TrueHD (incl. Atmos), DTS/DTS-HD, FLAC, Opus, Vorbis, PCM | FFmpeg → PCM | FFmpeg → PCM |

The Dolby package hint shows once, as a line on the intermission card: "For Dolby Atmos with height, install Dolby's free decoder".
It links to the Store page.

## Conventions (automatic choices)

**Your language:** the Windows display language (for example, en-IN gives `en`/`eng`). Language tags are compared on ISO 639 primary language.
Untagged tracks (`und` or missing):
- In audio ranking rule 1 they're **neutral**: they don't match, but they're kept when nothing matches.
- In the subtitle rule, untagged chosen audio **counts as your language**, so subtitles stay off on an ordinary single-track file.
- If that's wrong, the panel is one key away. *(My call: the wrong default here would show subtitles on most ordinary files.)*

**Audio track ranking:** the first rule that separates the candidates wins.

1. The track's language matches your language. If none match, keep all candidates.
2. Not commentary and not audio description: drop tracks whose disposition flag or title says commentary, description or AD.
3. Playable with objects, then Atmos, then more channels, then higher bitrate. "Playable with objects" means E-AC-3 JOC **while the
   Dolby decoder is present**, because TrueHD Atmos only plays its bed through FFmpeg. So with the decoder, E-AC-3 JOC 5.1 beats
   TrueHD Atmos 7.1. Without it, neither keeps objects, and channels decide. *(Builder-check answer, owner's convention extended: G1's
   point is objects.)*
4. The default-flagged track.
5. Lowest stream index.

Test case: a file with six Russian AC-3 tracks (2 ch and 6 ch, the first flagged default) and an English E-AC-3 Atmos track at stream
index 7, played on an English system. Marquee picks the English Atmos track.

**Subtitles:**
- If the chosen audio is in your language, subtitles are off, except a **forced** subtitle track in your language, which is on.
- Otherwise, turn on a subtitle track in your language: prefer a regular track over SDH, and never pick a forced-only track. If none
  exists, subtitles stay off.

**Picture:** Dolby Vision when the file and system support it, otherwise HDR10, otherwise SDR.

**Auto-HDR** (owner decision, 2026-11-29). Tested: with Windows HDR off, the DV plugin still loads, but the monitor stays out of Dolby
Vision mode and shows a tone-mapped picture. So:
- **When Marquee switches HDR on:** for HDR or DV content (PQ, HLG, or Dolby Vision), on an HDR-capable monitor where Windows HDR is off.
  It switches the window's monitor to HDR **before** the video opens, using the documented `DisplayConfigGetDeviceInfo` /
  `DisplayConfigSetDeviceInfo` advanced-colour state. Kodi uses the same approach.
- **When it leaves the setting alone:** SDR content, or a monitor where HDR is already on. Marquee then never touches the setting, on open
  or on close.
- **Restoring:**
  - The original state is saved to local app data before the switch.
  - Marquee restores it when the window closes.
  - If Marquee crashes, the next launch restores it.
- **Moving monitors:** the old monitor is restored, and the new one is switched if it qualifies.
- **If Windows refuses:** playback continues, and the log records why.

**Resume:** remember the position per stream identity (file name + size) in local app data. On the next open, resume if the saved
position is more than 30 s in and less than 95% through (was 2 min; changed by buffering-fade-resume.md, 2026-12-08). No prompt. A brief "Resumed from 0:42:10" line shows for 3 s with an Undo key
(Home).

**Window:** opens full screen on the current monitor. Esc leaves full screen, and closing the window exits Marquee. A new launch
while Marquee is playing replaces the current item, after saving its resume position (single instance).

## Launch and identification

- **Registration (first run, per user, under HKCU only):**
  - A ProgID `Marquee.m3u` with an open command.
  - `.m3u` and `.m3u8` `OpenWithProgids` entries.
  - `Capabilities` + `RegisteredApplications`, so Marquee appears in Windows' Default apps.
  - Windows doesn't let apps make themselves the default, so the first-run screen explains the one-time steps: in Stremio choose
    Settings, Player, External player, "M3U Playlist"; in Windows set Marquee as the app for `.m3u`. Never touch VLC's registration.
- **Playlist parsing:** play the first `http(s)` entry. Ignore extra entries in v1. A non-http entry gets an error card.
- **Title identification chain.** The first source that gives a file name wins:
  1. For `http://127.0.0.1:11470/{id}/{fileIdx}` URLs: `GET http://127.0.0.1:11470/{id}/{fileIdx}/stats.json` and read **only**
     `streamName`.
  2. The URL's last path segment, percent-decoded, if it looks like a file name.
  3. The `Content-Disposition` filename.
  4. The container title (MKV segment title).
- **Parse** the file name into title, year, `SxxEyy` and edition hints (example: `Northbound.S01E03.The.Pass.2160p.WEB-DL.DDP5.1.Atmos.DV.HEVC.mkv`
  becomes "Northbound", S1 E3).
- **Look up** the title in Cinemeta (public, no key):
  - `https://v3-cinemeta.strem.io/catalog/{movie|series}/top/search={query}.json`
  - then `meta/{type}/{id}.json` for the episode title and synopsis.
  - Accept a match only if the normalized title is equal, and the year is within ±1 when present.
- **Fallback:** if nothing matches confidently, the card shows the cleaned file name with no synopsis.
- **Caching:** cache lookups. A lookup failure never blocks playback.

## Resilience (G2)

- Per-read **stall timeout: 8 s** without receiving bytes. Cancel the request and reissue it from the same offset.
- **Backoff:** 0.5, 1, 2, 4, then 4 s repeating.
- **Read-ahead:** a background reader keeps up to 64 MB buffered ahead of the demuxer. Seeks outside the buffer drop it.
- **Buffering state:** show it once playback has been starved for 1 s.
- **Retryable:** stalls, connection refused or reset, and HTTP 5xx and 404 (Stremio's server can briefly return those while it
  re-attaches a stream). They're all retried with the same backoff, and they all count toward the 90 s limit. HTTP 416 and other 4xx
  are fatal straight away (M6 records one exception: a 416 past the end of a resource whose total is unknown means end of file; see
  [m6-local-files.md](m6-local-files.md), "Decisions during the build").
- **Error card:** after 90 s of failed retries, show an error card with Retry and Close.
- Retries **never block the UI thread**, and FFmpeg's read callback is the only blocking point.

**Acceptance (required): stalled connection, the real failure mode.**
- Start a stream, then **suspend** Stremio's streaming server process for 20 s (Resource Monitor, "Suspend process") and resume it.
  Sockets stay open but no bytes arrive, which is the freeze seen in the old player.
- Marquee shows the buffering state and recovers by itself, with picture and sound in sync. It never freezes or needs a restart.
- Repeat while paused and right after a seek.

**Acceptance (best effort): server restart.** Quit and restart Stremio. Marquee retries within the 90 s limit:
- If the server serves the same URL again, playback resumes.
- If not, the error card appears.
- Marquee never re-creates the stream itself.

*(My call on the builder-check question: the stall is what the project exists to fix; a full restart is outside Marquee's control.)*

## Seeking (G5)

- Use `av_seek_frame` backward to a keyframe (Matroska Cues).
- Flush the decoder and MSS state, then report the actual start position to the MSS.
- ±10 s with the ← / → keys.
- Scrubbing on the bottom strip.

**Acceptance:** 20 random seeks across a 2-hour DV + Atmos stream. Each lands within one GOP of the target, with DV kept on and audio in
sync within 1 frame by eye.

## UI (intermission design)

Visual reference: mockup C from the 2026-11-29 session. All text is white at roughly SDR reference brightness on HDR. Animations are
150–250 ms fades.

| State | What's on screen |
|---|---|
| Playing | Picture only. The cursor hides after 2 s still |
| Mouse moved | A 2 px hairline progress line on the bottom edge, plus the cursor. It fades after 2 s still |
| Scrubbing | Hovering the bottom 10% of the window thickens the line and shows a time label. Click or drag there to seek |
| Paused | The frame dims to roughly 45%. The intermission card (top-left) shows "PAUSED · elapsed of total", the title, "S1 · E3 "Episode title"", a two-line synopsis, chips (DOLBY VISION / HDR10, ATMOS / 5.1, language · CC), and the hairline progress |
| Audio & subtitles panel | Opened by the language chip or the `A` key. A sheet on the right lists audio tracks (language, format, channels) and subtitle tracks plus Off. The current choice is ticked. A choice applies to this title only (no settings) |
| Buffering | The picture holds the last frame, with a small "Buffering…" line and a thin indeterminate bar in the card's position. No dim while playing |
| Finished | A dimmed last frame with "Finished · Northbound · S1 E3" and two actions: Watch again, Close. No up-next and no autoplay |
| Error | A card in the same style: a one-line cause (for example "Stream stopped responding"), with Retry and Close. Technical detail goes to the log |
| First run | A one-screen card explaining the two one-time steps (Stremio setting, Windows .m3u default), with "Open Default apps" |

**Keys:**
- Space or click: pause/play.
- ← / →: ±10 s.
- F or double-click: full screen.
- Esc: leave full screen.
- `A`: audio & subtitles panel.
- M: mute.
- ↑ / ↓: volume.
- Home: undo resume.

M4 changed these keys by owner ruling (`A` / `S` / `C` cycle tracks, `T` opens the panel, ← 5 s / → 10 s): see "Owner rulings" in
[the M4 design](m4-ui-states.md).

**Milestone 1 risk check:** check every kind of drawing over DV video:
- the paused dim layer and card;
- **subtitles during playback**;
- the hairline line;
- the buffering line.

For each one, confirm the monitor stays in DV mode (the OSD logo stays) and the text isn't uncomfortably bright. If anything drops DV,
stop and bring the result to the owner before building the UI. Whether DV or on-picture text wins is the owner's call, made once the
facts are known. *(Builder-check answer.)*

## Milestones

1. **Engine:**
   - Resilient reader, then FFmpeg demux, then MSS, with DV + compressed E-AC-3 + FFmpeg PCM fallback.
   - Plays a local MKV and a Stremio URL from the command line.
   - Includes the overlay risk check.
2. **Resilience + seeking**, with both acceptance tests passing.
3. **Tracks + subtitles:** ranking conventions, text subtitles, and the audio & subtitles panel.
4. **UI states:** intermission card, buffering, finished, error, cursor, keys.
5. **Launch + identity:** M3U registration, single instance, title chain, Cinemeta, resume, first-run card.

## Verification

- **Automated:**
  - Unit tests: track ranking (including the Russian/English case above), file-name parsing, M3U parsing, and the resilient reader
    against a local fake HTTP server that stalls, drops and resumes.
  - Demux tests on tiny synthetic clips that ffmpeg generates during test setup (colour bars + tones, MKV and MP4, laced audio).
- **Human-only:** these can't be automated.
  - The DV logo on the monitor's OSD.
  - The Atmos object check by ear (Dolby's JOC test file: patterned noise vs flat static, see the DV and Atmos findings).
  - The stall test against the real Stremio server.
  - The overlay brightness check.
- **Never commit** Dolby's test files, stream content, logs, stream URLs, infohashes or release names.

## Rules for whoever builds this (including subagents)

- **Commits:** no `Co-Authored-By` or AI attribution lines. This overrides any default attribution guidance. The repo's local git
  config already uses the GitHub noreply email; don't change it.
- **Commit only when the owner asks.** Never push without asking.
- **No personal info, local user paths, stream URLs, infohashes or real release names** in code, tests, docs or commit messages.
- **No torrent search, download or source tooling.** From Stremio's local server, only `stats.json` `streamName` may be read.
- **Ask before installing** SDKs, tools or Store apps on the owner's machine. NuGet package references in the project are fine.
- The Dolby Vision spike was a reference, not a base. The player lives in its own project. *Decision (2026-12-01, owner):* once
  `Marquee.Core` had replaced it, the spike's code was removed from the tree; its findings live on in
  [dolby-vision-and-atmos.md](../dolby-vision-and-atmos.md), and its last state is kept at the git tag `dv-spike-final`.

## Left to the builder

- Solution and project layout, and the MVVM framework (or none).
- Logging format and location: local app data, with debug logging off by default.
- The exact FFmpeg binding package and FFmpeg build. It must be the LGPL shared build.
- How the PCM fallback maps channel layouts to Windows channel masks.
- Exact animation curves, the font (Segoe UI Variable by default) and card sizes, within the mockup's look.
