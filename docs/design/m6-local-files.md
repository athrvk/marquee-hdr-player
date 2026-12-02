# Marquee M6: local files and hardening design

Date: 2026-12-01. **Status: approved by the owner (2026-12-01).** It extends the binding design
[playback-design.md](playback-design.md), whose five milestones shipped as v0.5.0, and the milestone designs
[m4-ui-states.md](m4-ui-states.md) and [m5-launch-identity.md](m5-launch-identity.md). Where they differ, the binding design wins
unless this document records an owner ruling.

## Intent

Marquee is a **Dolby Vision, Dolby Atmos and HDR player for Windows**, and Stremio is only today's source (owner, 2026-12-01). M6
lets it play the video files people already have, with the same care it gives Stremio streams. It also hardens what v0.5.0 showed
in real use: Stremio launches carry no log, Windows' media keys can fight a held Play, and a few engine edge cases.

Success: the owner double-clicks a Dolby Vision `.mkv` in Explorer (or drops it on the window, or opens it with **Open file**).
It plays with DV, Atmos, the right title and its `.srt` next to it. At the end of an episode, the Finished card offers the next one
from the same folder. And when anything goes wrong, from Stremio or from a file, there is a log.

## Owner rulings (2026-12-01)

1. **Scope:** local files plus hardening, in one milestone.
2. **Approach A, a pure player:** files come from Explorer (double-click, Open with), a drop onto the window, or an **Open file**
   button. Without a source, the ready screen stays as minimal as today. No library and no "Continue watching" row.
3. **Up next:** when an episode ends and the next one is in the same folder, the Finished card offers **Play next**. This
   replaces M4's "No up-next, no autoplay" for local files. There is still no autoplay.
4. **Subtitle files turn on by M3's rule, with an untagged file counted as the user's language** (see "Subtitle files next to the
   video").

## Goals

| Area | What M6 delivers |
|---|---|
| Registration | Marquee is listed in **Open with** and under **Default apps** for `.mkv .mp4 .m4v .mov .webm .ts .m2ts .avi`, per user, next to the existing `.m3u` handler |
| Opening | Double-click or Open with, a drop on the window, **Open file** on the ready screen, and `Ctrl+O` at any time. Each replaces the current item as a Stremio hand-off does |
| Subtitle files | `.srt`, `.ass`, `.ssa` and `.vtt` files next to the video join the subtitle list, with the language taken from the file name |
| Up next | A series episode's next episode is found in the same folder; the Finished card offers **Play next** |
| Logging | Always on, rolling, with stream ids and the user's profile folder masked; `--log` adds the detailed lines |
| Media keys | Windows' media keys and media flyout follow the play intent, show the title, and map Next to **Play next** |
| Hardening | The fixes listed under "Hardening" below |

## Non-goals

- A library, folder browsing, recents or "Continue watching" (ruling 2). Playlists as queues: an `.m3u` plays its first playable
  entry only (see "Opening a file").
- Autoplay of the next episode, or a countdown (ruling 3).
- Picture subtitles (PGS, VobSub). Blu-ray remuxes often carry only PGS, so this is the most likely gap people will hit with local
  files. It is its own milestone: bitmap rendering over Dolby Vision needs the same brightness care as the overlays. The panel
  keeps its "Picture subtitles aren't supported yet" row.
- Making Marquee the default video player by any means other than the user's own choice in Windows Settings.
- Network shares and removable drives get no special handling: a path that opens is played through `FileByteSource` like any other.
- Code signing, winget auto-update, the Microsoft Store: still later.

## Anti-goals

- **A nag.** No prompt, card or notice asking the user to make Marquee their default video player.
- **Opening a file delaying playback** by more than the time to read its subtitle files (they are small and capped, below). The
  folder scan for the next episode and the title lookup never block the open.
- **"Play next" guessing wrong.** It appears only when the next file is clearly the same show's next episode; otherwise the card is
  M4's Finished card.
- **Logs that leak.** A log the user attaches to a GitHub issue must not carry their stream ids, their user name or a query string.
- Timing-sensitive tests (AGENTS.md hard rule). Everything time-based takes a `TimeProvider`.

## Where things stand (recon)

- **Playback of a local path already works:** `LaunchArgs` takes a file path, `MediaPipeline` opens it with `FileByteSource`, the
  title chain's `LocalFile` step names it, Cinemeta identifies it, and resume keys it by file name and size.
- **Registration** (`RegistrationEntries`) writes one ProgID, `Marquee.m3u`, for `.m3u` and `.m3u8`, plus Capabilities, App Paths
  and `Applications\Marquee.exe`. `Registration.Check()` decides ownership from the `Marquee.m3u` command alone, and
  `EnsureOnLaunch` rewrites any missing or different row when the registration is Marquee's own, so an upgraded install picks up
  new rows on its first launch without any change there. `Unregister` deletes `OwnedTrees` and the `OpenWithProgids` values of
  `FileTypes` only.
- **The ready screen** says "Play something in Stremio and it opens here", with a Setup link.
- **Subtitles** are decoded on the pump thread by `SubtitleDecoder` (FFmpeg's text decoders) and fed into `TimedMetadataTrack`s
  that are added to `ExternalTimedMetadataTracks` **before the playback item is built** (the M3 spike: tracks added later are not
  presented).
- **Media keys** go through `MediaPlayer.CommandManager`. A held Play reports Paused, so the play/pause key arrives as Play and
  toggles the held Play off (open-items).
- **`AppLog`** writes only with `--log`, one file per run, never rotated.
- **`ReleaseName.Parse`** gives title, year, season and an episode list (multi-episode files give several).
- **Playlists:** `LaunchArgs.FirstHttpEntry` takes only the first http(s) entry; a playlist of local paths fails to open.
- **A missing file** gets past `LaunchArgs`, throws in `FileByteSource`, and shows "Playback stopped unexpectedly" with Retry
  (`canRetry` is true whenever there is a source).
- **Languages:** `LanguageTag` maps ISO 639 codes through `CultureInfo`; there is no table from English language names to codes.
- **Cinemeta:** `CinemetaClient.FetchAsync` keeps only the current episode's title from the meta's `videos`, and `CinemetaCache`
  stores only that match.
- **The first-run card** shows on every normal launch, with or without a source, until Marquee is the `.m3u` default or the card
  was dismissed for this version.
- **Single instance** forwards the launcher's activation arguments unchanged (`RedirectActivationToAsync`), and the running
  Marquee re-parses the raw command line, so the launcher can't rewrite them.
- **`AppLog.Init`** runs in `Program.Main` before the single-instance redirect, and in `--register`/`--unregister`; it appends
  line by line (`File.AppendAllText`) to `marquee_yyyyMMdd_HHmmss.log`.
- **The demuxer's format whitelist** already includes every container in the Goals table.

## Approaches

The owner handed the how to the builder. These were the real choices:

| Part | Chosen | Considered |
|---|---|---|
| Subtitle files | Decode them with FFmpeg's subtitle demuxers and decoders (the code M3 already trusts), all at open, from an in-memory copy of the file | A hand-written SRT parser: more code to keep right, SRT only |
| Next episode | Parse every video file name in the folder with `ReleaseName` and pick the same show's next (season, episode) | Alphabetical order: wrong on samples, extras and mixed folders |
| File types | Open with plus a Default apps entry, no default-app prompt | A step on the first-run card asking for the default: a nag (anti-goal) |
| Media keys | Marquee drives `SystemMediaTransportControls` itself from the play intent, `CommandManager` off | Keep `CommandManager` and patch around it: it cannot show a held Play as Playing |

## Design

### The flow

```mermaid
flowchart LR
    X[Explorer double-click / Open with] --> L[Launch or single-instance redirect]
    D[Drop on window] --> R[Replace current item]
    O[Open file / Ctrl+O] --> R
    L --> R
    R --> P[MediaPipeline.Open]
    P --> S[Sidecar subtitles<br/>read + decode before the item is built]
    P --> T[Title chain + Cinemeta<br/>off the open path]
    P --> N[Next-episode scan<br/>off the open path]
    S --> I[Playback item]
    I --> Play[Playing]
    Play -->|MediaEnded| F{Next episode known?}
    F -->|yes| FN[Finished: Play next · Watch again · Close]
    F -->|no| FF[Finished: Watch again · Close]
    FN -->|Play next| R
```

### Registration for video files

- A second ProgID, `Marquee.video` ("Marquee video"), with the same icon and `"<exe>" "%1"` command as `Marquee.m3u`.
- `RegistrationEntries.VideoTypes = [".mkv", ".mp4", ".m4v", ".mov", ".webm", ".ts", ".m2ts", ".avi"]`. For each type: an
  `OpenWithProgids` value, a `Capabilities\FileAssociations` row pointing at `Marquee.video`, and a `SupportedTypes` row under
  `Applications\Marquee.exe`. `.m3u` and `.m3u8` keep `Marquee.m3u`.
- `--unregister` removes every new row, and only Marquee's own rows (never another app's `OpenWithProgids` value or a
  `UserChoice`).
- `Unregister` is extended to the new rows: `Marquee.video` joins `OwnedTrees`, and the `OpenWithProgids` deletions loop over
  `VideoTypes` too. `Check()` and `EnsureOnLaunch` need no change: v0.5.0 installs gain the video rows on the first Release launch
  of the new version (a test proves it). Debug builds and check modes still never write.
- The `Marquee.video` open verb has `MultiSelectModel` = `Single` *(builder's call)*, so selecting several videos and pressing Enter
  doesn't start one Marquee per file, each racing to replace the others. Marquee opens one file at a time.
- After writing, one `SHChangeNotify(SHCNE_ASSOCCHANGED)` as today.
- The first-run card keeps its `.m3u` step for Stremio, but **it doesn't show on a launch that opens a local file** *(builder's
  call, from the "no nag" anti-goal)*. It shows on a launch with no source (the ready screen) or with a URL or playlist, as today.
  Nothing asks for the video default.

### Opening a file

| Way | Behaviour |
|---|---|
| Explorer double-click, Open with, `Marquee.exe <path>` | As today: a launch, or a single-instance redirect that replaces the playing item |
| Drop on the window | Any number of items may be dropped; the first file with a supported video extension or `.m3u`/`.m3u8` is opened, the rest are ignored. A drop with no such file shows the notice line "Marquee can't open that file" and changes nothing. Folders are ignored |
| **Open file** button on the ready screen | Windows' file picker (initialised with the window handle, as an unpackaged app must), filtered to the video types and playlists, with an "All files" choice |
| `Ctrl+O` | The same picker, at any time. Playback keeps going while the picker is open; picking a file replaces the item, Cancel changes nothing |

- Every way goes through the one **replace** path that single instance already uses: the resume point of the playing item is
  saved, auto-HDR is kept or switched for the new item, the title and the panel are reset.
- Dragging over the window shows the copy cursor only for an acceptable file. No drop overlay is drawn over a playing Dolby Vision
  picture.
- **A file that doesn't exist or can't be read** gets a new error line, "Marquee can't open this file", with Close and **no
  Retry**. Today it reads "Playback stopped unexpectedly" with a Retry that can't help; the check moves before the pipeline open.
- **Playlists:** `.m3u`/`.m3u8` play their **first playable entry**, http(s) or local *(builder's call)*. A local entry may be
  absolute or relative; a relative one resolves against the playlist's folder, and a `file:` URI counts as local. Stremio's
  playlists are unaffected (their entry is http).
- The ready screen's line becomes "Play something in Stremio, or drop a video here", with **Open file** as a text button in the same
  style as the Setup link.

### Subtitle files next to the video

**Discovery.** Only for a local path. In the video's folder, a file matches when its name is the video's base name, then any number
of dot-separated tags, then `.srt`, `.ass`, `.ssa` or `.vtt` (case-insensitive). Examples for `Northbound.S01E03.mkv`:
`Northbound.S01E03.srt`, `Northbound.S01E03.en.srt`, `Northbound.S01E03.eng.forced.srt`, `Northbound.S01E03.English.SDH.srt`.

- **Tags:** a language (an ISO 639-1 or 639-2 code through `LanguageTag`, or an English language name through a new name table
  covering the languages `CultureInfo` knows by English name); `forced`; `sdh` or `cc` (hearing impaired). **`hi`** means hearing
  impaired when a language tag comes before it (`Name.en.hi.srt`, the common subtitle-tool convention), and Hindi when it's the
  only language-like tag *(builder's call)*. Unknown tags are kept in the label.
- **Caps:** at most 20 files, each at most 5 MB; anything over is skipped and logged.

**Reading.** On the open path, before the playback item is built (the M3 rule), each file is read into memory and converted to UTF-8:
a UTF-8 or UTF-16 BOM is honoured; otherwise valid UTF-8 is taken as is; otherwise the bytes are decoded with the system's ANSI
code page (`CodePagesEncodingProvider`). The UTF-8 text is demuxed and decoded by FFmpeg through an in-memory `IByteSource`, with
a format whitelist of `srt,ass,webvtt` and no protocols, then turned into `SubtitleCue`s by the existing `SubtitleDecoder` and
`SubtitleText`. A file that fails to parse is skipped and logged; it never fails the playback.

**In the track list.** Each file becomes one more subtitle track after the embedded ones, labelled like an embedded track
(`TrackCatalog`'s "English (SDH)") plus " · file", for example "English (SDH) · file"; an untagged file reads "Subtitles · file".
All its cues are added to its `TimedMetadataTrack` up front. `S` cycles through file tracks too.

**Automatic pick (ruling 4):** file tracks follow M3's rule in `TrackRanking.PickSubtitle`, except that **an untagged file
counts as the user's language**. With audio in the user's language, subtitles stay off except a forced track; with foreign
audio, a track in the user's language turns on (regular over SDH). So a foreign film with `Film.srt` next to it shows subtitles,
and an English show with `Show.en.srt` next to it doesn't. When an embedded track and a file track tie, the embedded one wins.

### Up next

- **When:** at open, for a local path whose file name parses as a series episode. The folder scan runs off the open path; its
  result is ready long before the end, and if it isn't, the Finished card is shown without **Play next**.
- **Candidates:** the files in the same folder (not subfolders) with a video extension from the Goals table, not containing the
  word `sample` as a tag. Each is parsed with `ReleaseName.Parse`.
- **Same show:** the normalised titles are equal (the same normalisation the Cinemeta matching uses), and the years agree when both
  have one.
- **Next:** the candidate with the smallest (season, first episode) after the current (season, last episode). That's normally the
  next episode, and the next season's first when the current season's files run out. A gap (E05 missing, E06 present) still offers
  E06. Two files claiming the same episode: neither is offered (anti-goal: never guess).
- **The card:** "Finished" plus the current title as today, then a line "Up next: S1 · E5", with the episode name when known.
  The name comes from Cinemeta's series meta, which `FetchAsync` already downloads. The match keeps a (season, episode) → name
  map from its `videos`, instead of only the current episode's title, and the cache format gets a version bump so entries stored
  by v0.5.0 are fetched again once *(builder's call)*. No second request. Buttons: **Play next** (primary, focused; Enter or Space picks it),
  **Watch again**, **Close**.
- **Play next** opens the file through the replace path. Resume applies to it normally. The finished item's resume entry was
  already cleared by its real end.
- Stremio streams never get **Play next**: Marquee can't know the next stream (choosing streams stays in Stremio).

### Logging, always on

- **Who writes:** the Marquee instance that plays. A launch that redirects to a running Marquee, and `--register`/`--unregister`,
  write no file unless `--log` is passed *(builder's call)*; the instance that receives a redirect logs it.
- **Files:** `marquee_yyyyMMdd_HHmmss_<pid>.log` (Debug builds: `marquee-dev_…`), under `AppPaths`' logs folder. The session holds
  its file open for its whole life, with sharing that allows reading but not deleting, so rotation can't remove a live log.
- **Rotation:** at start, the playing instance deletes all but the newest 10 session files (Debug and Release counted
  separately); a file it can't delete is skipped.
- A session file stops at 10 MB; the last line says the log was capped.
- **Two levels.** Normal lines (open, streams, HDR, state changes, seeks, retries, errors, every line the acceptance checks read)
  always. Detailed lines (per cue, per sample, repeated stall lines) only with `--log`. The builder sorts today's lines and records
  the split in the code.
- **Masking**, applied to every line before writing:
  - in any `http(s)` URL: the query string is replaced by `?…`, and each path segment that is 16 or more hex characters, or 24 or
    more base64url characters, becomes `<id>`;
  - the user's profile folder (`%USERPROFILE%`) becomes `~`, and any other local path keeps only its file name
    (a video on another drive is logged as `…\Show.S01E03.mkv`), including paths inside exception messages;
  - Windows HDR monitor device paths (`DISPLAY#…`) keep their first segment only.
- File names and titles stay in the log: a parsing or lookup bug report needs them. The README tells users to read a log
  before attaching it to a public issue *(builder's call)*.
- The `--log` flag keeps its meaning for the launch contract ("more logging"); it never changes behaviour.

### Media keys and the media flyout

- `MediaPlayer.CommandManager.IsEnabled = false`. Marquee takes `SystemMediaTransportControls` for its window
  (`SystemMediaTransportControlsInterop.GetForWindow`) and drives it itself.
- **Status:** Playing while the intent is Play (including a held Play behind a stalled start), Paused while the intent is Pause,
  Stopped on the Finished and error cards, Closed with no item.
- **Buttons:** Play and Pause go through `PlayIntent`; Next is enabled only when **Play next** is offered and opens it; Previous,
  fast-forward and rewind are off. The timeline (position and duration) is updated on seeks and once every few seconds, through the
  same tick the bottom bar uses.
- **Display:** title and subtitle from the cards' title (show and "S1 · E3 · Episode name", or the film and year), so the Windows
  flyout and the Bluetooth headset show what's playing.
- This closes the open item "Media keys during a held Play".

### Hardening

From open-items, the ones that can bite in normal viewing:

| Area | Fix |
|---|---|
| Tests | Find and remove the real-time dependency in `PacketPumpTests.End_of_media_parks_the_pump_and_a_later_seek_plays_on` and `SeekTests.Commands_held_behind_a_stalled_start_apply_the_last_one_when_it_lands(pauseAgain: true)` |
| Engine | PCM drain at end of stream, so decoder-delay codecs keep their last frame |
| Engine | The keyframe prefix keeps only VPS/SPS/PPS from `hvcC` (no SEI arrays) |
| Engine | A 206 with `bytes a-b/*` (unknown total) is not end of file |
| Engine | A demux timestamp jump of more than 10 minutes in one packet is not trusted for the lane's position (it can't latch and end a lane) |
| App | One subtitle track failing to load (embedded or file) skips that track instead of failing the playback |
| App | The auto-HDR switch runs off the UI thread (no 1 s freeze), and window moves compare the monitor before querying the display configuration |
| App | When E-AC-3 Atmos falls back to PCM because Dolby's decoder is missing, a one-time notice line says how to get objects ("Install Dolby's decoder for Atmos objects"), at most once per install |
| Single instance | A launch that arrives while the running Marquee is closing is not lost: the closing instance starts a new Marquee with that source once it has released the instance key |

The rest of open-items stays open. That includes the redirected relative path: the launcher forwards Windows' activation
arguments unchanged, so fixing it needs a second hand-over channel, and Explorer and Stremio always pass absolute paths.

### Docs

README (opening local files, subtitle files, up next, logs always on), `docs/architecture.md` (the replace path, the sidecar
reader, the media controls), AGENTS.md (the log masking rule, `--log` as "detailed"), open-items (close what M6 fixes), and
`docs/acceptance/m6.md` after the owner's run.

## Testing

Core tests, no timing (FakeTimeProvider and signals only):

- **Registration:** the fake registry gets every video row; unregister removes them and nothing else; a v0.5.0 row set gains the
  video rows through `EnsureOnLaunch`.
- **Opening:** a missing path gives the "can't open" line without Retry; playlists with an http entry, an absolute local entry, a
  relative local entry and a `file:` URI pick the right one; a playlist with nothing playable gives the existing error.
- **Subtitle discovery:** file names to (track label, language, forced, SDH) for the examples above, `hi` both ways, English
  language names, and non-matches (`Northbound.S01E03.nfo`, `Northbound.S01E04.srt`, a different show's `.srt`).
- **Automatic pick:** ruling 4 as a table of (audio language, file tracks, embedded tracks) to the picked track, including the
  untagged file with foreign audio (on) and with own-language audio (off).
- **Subtitle reading:** generated SRT, ASS and WebVTT text, in UTF-8, UTF-8 with BOM, UTF-16 and a Windows-1252 file with accented
  letters, gives the expected cues; a broken file gives none and no exception; caps are honoured.
- **Up next:** folder listings (as name lists) to the expected next file: plain next, season roll-over, a gap, a duplicate (none),
  a sample file, a different show with the same episode number, a film (none), multi-episode files.
- **Log masking and rotation:** URLs, profile paths, other local paths (also inside exception text) and device paths in, masked
  lines out; 12 old files leave 10; a file held open survives rotation; the size cap.
- **Up next names:** a series meta's `videos` give the map; a v0.5.0 cache entry is fetched again.
- **Media controls model:** intent and screen state to SMTC status and button states, as a pure mapping.
- The hardening fixes each get the test their open-items line implies.

App-level checks with an SDR clip only (the run-marquee skill): drop, Open file, `Ctrl+O`, a sidecar `.srt`, and **Play next**
across two generated episode clips.

**Owner acceptance** (`docs/acceptance/m6.md`):
- a Dolby Vision `.mkv` double-clicked in Explorer (Open with, then Default apps if the owner wants it as default): DV logo, Atmos,
  title;
- the same by drop and by **Open file**;
- a `.srt` next to it: listed, auto-picked when expected, readable over DV;
- **Play next** at the end of an episode;
- the Windows media flyout: title shown, play/pause right during a stall;
- **DV stays on** with the media flyout up and with the `Ctrl+O` picker open over the playing picture. If the picker drops DV,
  `Ctrl+O` pauses before opening it;
- a Stremio launch without `--log` leaves a masked log.

## Decisions during the build

Where the code differs from the text above, or the text was silent, this is what was built.

- **416 past the end (a spec deviation).** [playback-design.md](playback-design.md) says HTTP 416 is fatal. A server that answers
  `206 bytes a-b/*` never states the total length, so a short answer is not the end, and the end shows as an empty 206 or a 416 on the next range. Past the end of a
  resource whose total is unknown, a 416 on a **continuation** request now means end of file. A 416 on the **first** request, or
  within a known total, is still fatal. Other 4xx are unchanged. (`ResilientHttpSource`.)
- **The drop notice shows on drag-enter, not on drop.** WinUI never delivers a drop the window refused, and the design wants the
  copy cursor only for an acceptable file. So an unsupported drag shows "Marquee can't open that file" as it enters the window
  (no copy cursor); an acceptable one shows the copy cursor and opens on drop. A drag answer is replaced only once it is worked out,
  and the notice stays clear of the error and Finished cards.
- **The first-run card on a playlist launch.** A launch of an `.m3u` whose entry is a local file still shows the first-run card
  (`FromPlaylist`). Only a launch of a local file path itself skips it.
- **Sidecar cue times are used as they are.** The timeline is 0-based, so subtitle file time 0 is the first frame. There is no
  offset for a video whose container starts later.
- **The timestamp-jump reference.** A lane's first packet after a seek is checked against `lane.LastTimestamp ?? the demux
  position`, so a jump right after a seek is judged against where the seek landed. A jump of more than 10 minutes is not trusted
  for the lane's position.
- **The relaunch after a close uses `ArgumentList`.** A launch that arrives while Marquee is closing is kept, and the closing
  instance starts a new Marquee with that source once it has released the instance key. The source goes in the process's
  `ArgumentList`, so no source is skipped and none is re-quoted.
- **Window moves and the HDR switch.** The auto-HDR switch runs off the UI thread, and a window move compares the monitor before it
  queries the display configuration. There is no debounce: the display calls are serialized, so a burst of moves cannot overlap.
- **HDR10 static metadata stays in the hvcC prefix.** The design's fix keeps only VPS/SPS/PPS from `hvcC`. The build also keeps a
  prefix SEI (NAL 39) whose every message is mastering display colour volume (137) or content light level (144): an HDR10 file
  that carries its static metadata only in `hvcC` would otherwise lose it, since Media Foundation gets no other copy yet. Suffix
  SEI, a prefix SEI with any other message, and a malformed one are still dropped; the messages are parsed on the RBSP, and the
  original bytes are kept. (`HevcBitstream.ParseHvcC`.)
- **Language-like tags on subtitle files.** A tag with a region or script (`pt-BR`, `zh-Hans`, `es-419`) names its language, as
  do OpenSubtitles' `pob`, `chs` and `cht`. A tag that looks like a language but isn't recognised (2 or 3 letters, or those
  shapes) makes the file tagged in an unknown language, not untagged, so ruling 4's untagged rule doesn't turn it on.
- **A local file FFmpeg can't open** (not media, or corrupt) shows "Marquee can't open this file" with no Retry, like a missing
  one. A stream's open failure keeps its own line.

## After acceptance: the opening state (owner, 2026-12-02)

Found in the owner's acceptance run: until an item opens and its length is known, the bottom bar was given no times, so it drew
only its two buttons and an empty, highlightable right-time box, and a stalled open showed nothing at all for up to 90 s.

- **The bar is always whole.** Before the length is known (an item opening, or a stream with no known length) it shows the
  full-width track with no fill, the current time (`0:00` while opening), and `--:--` on the right. Neither the track nor `--:--`
  takes clicks or gets a hover highlight until the length is known. Once it is, the bar is exactly as before.
- **The opening line.** When an open (or a Retry's reopen, or a replacement) has waited 1 s without the item opening, the
  buffering line's place shows "Opening…"; once the source reports a stall during that open, it reads "Waiting for the
  stream…". It goes when the item opens or a card replaces it (the error card at the give-up, as today). Same look and place as
  the "Buffering…" line, which is already accepted over DV. This is not the "Buffering…" line: AGENTS.md's rule that network
  retries alone never show "Buffering…" still holds while an item plays; while it opens nothing is playing, so a stall is the
  whole story.
- **Decisions during the build.** The rule lives in `ScreenModel` (`OpenStarted`, `OpenStalled`, `Opened`; the 1 s on the
  injected clock). A stall is the HTTP source's `Retrying`, heard from inside `MediaPipeline.Open` (the probe's first read) and
  queued to the UI thread; once seen it keeps "Waiting for the stream…" until the open ends, even if bytes flow again. While the
  Retry card shows, its "Reconnecting…" is the wait's line; when the card goes (the new pipeline attached) before the item opens,
  the 1 s starts again, so no line flashes between the card and the opened item, and a stall seen during the reopen is kept
  (the line then reads "Waiting for the stream…"). Until the length is known, the bar's track and `--:--` are inert but still
  hit: a click or double-click on them is swallowed, so it never pauses the opening item or toggles full screen. The
  "Buffering…" line, if it ever comes during
  an open, wins the place. Each change logs `opening line: <text>` or `opening line: hidden` at Info.

## Open questions for the owner

None left (the subtitle-file question became ruling 4).
