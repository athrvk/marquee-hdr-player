# Marquee M8: picture subtitles, and an engine sweep

Date: 2026-12-02. **Status: approved by the owner (2026-12-02)**: "Approve, start M8". It extends [m3-tracks-subtitles.md](m3-tracks-subtitles.md) (tracks,
the subtitle rules), [m4-ui-states.md](m4-ui-states.md) (overlays over DV), [m6-local-files.md](m6-local-files.md) and
[m7-context-menu-stats.md](m7-context-menu-stats.md). Where they differ, the binding [playback-design.md](playback-design.md) wins
unless this document records an owner ruling.

## Intent

Two parts:

- **A. Picture subtitles.** PGS (Blu-ray) and VobSub (DVD) tracks are counted today and the panel says "Picture subtitles aren't
  supported yet". Blu-ray remuxes often carry only picture subtitles, so a foreign-language film in one can't be watched in Marquee.
  M8 makes them pickable and shows them over the picture, Dolby Vision included.
- **D. An engine sweep.** The items from `docs/open-items.md` a person could actually meet: TrueHD Atmos detection, HDR10 brightness
  metadata, `.ts` files that fail to open, subtitle-file edge cases, and the tidy-up list.

Success: on a remux with only PGS subtitles, the English track can be picked and reads like the disc (same place, same colours), never
brighter than the text subtitle line over DV, and clear of the bottom bar; the sweep's items are fixed with tests, and nothing that
worked in M7 regresses.

## Owner rulings (2026-12-02)

1. **Scope:** A and D together ("a and d").
2. **Placement:** picture subtitles sit **where the disc put them**, scaled with the picture, and move up only when the bottom bar
   would cover them.
3. **Approach:** **Marquee draws them; Windows times them** (approach 1 below).

## Goals

| Area | What M8 delivers |
|---|---|
| Picture tracks | PGS (`hdmv_pgs_subtitle`) and VobSub (`dvd_subtitle`) embedded tracks listed in the panel, the `S` cycle and the menu's Subtitles ▸, picked by the same rules as text tracks |
| Drawing | Each event's images drawn at their authored place and size, scaled to the picture's rectangle in the window, in their own colours, never brighter than the text line's white |
| The bar | An image the bar would cover moves up just enough to clear it while the bar shows, and back when it hides |
| Memory | Decoded images live in a store with a size cap; an image dropped from it is decoded again when its packet is read again |
| Stats | The Subtitles row reads `PGS` or `VobSub` for a picture track |
| Sweep | The list under "D. The sweep", each with a test |

## Non-goals

- Picture subtitle **files** next to the video (`.sup`, `.idx` + `.sub`). M6's subtitle files stay text-only; recorded as an open item.
- DVB subtitles (broadcast `.ts`), and OCR of pictures into text.
- A "forced only" view of a full track (PGS objects can carry a forced flag; M8 shows every object of the picked track, and forced
  tracks are found by their flags and titles as in M3).
- Restyling pictures: no recolouring, no shadow, no size setting.
- The audio-switch races, the App list, the timestamp-jump baseline shift and the other open items not named under D.

## Anti-goals

- **A bright patch over Dolby Vision.** Pictures are drawn as SDR content, like the subtitle line (SDR reference white at most), and
  the owner checks them over DV.
- **Memory that grows with the film.** Cues are never removed from Windows' track during playback, so images must not live in them.
- **A pick that shows nothing for half a minute.** Switching to another picture track shows its next event, not one a read-ahead
  later.
- **Breaking the DV recipe.** The HDR10 metadata work changes nothing on a stream that gets Dolby Vision tags.
- Timing-sensitive tests (AGENTS.md hard rule).

## Where things stand (recon)

- `TrackCatalog.From` keeps only text codecs (`subrip srt ass ssa webvtt mov_text text`) and counts the rest as `ImageSubtitleCount`.
- `MarqueeSource` opens a `SubtitleDecoder` for every text track. All of them are decoded all the time (their lanes stay active), so a
  switch between text tracks is instant. `OnSubtitlePacket` turns each event into a `SubtitleCue`. `RaiseCue` raises it once per
  (track, start, text) and keeps it in `_cueHistory` for late subscribers; a re-read duplicate is dropped.
- `MediaPipeline.AddCue` adds each cue as a `TimedTextCue` to that track's app-presented `TimedMetadataTrack` (never removed).
  `CueEntered`/`CueExited` go to the UI thread, `CueRouter` decides the text on screen, and `SubtitleOverlay` draws it (white, 32 px,
  bottom, lifted with the bar by `SetBottomOffset`).
- A cue without a duration is open-ended (`MaxOpenDuration`, 10 s) and the next cue on its track replaces it. PGS events have no end
  time and are cleared by a following empty event, so they fit this path.
- The video is a `MediaPlayerElement` with `Stretch="Uniform"` inside the `VideoHost` canvas, so the picture's rectangle is the
  element's area letterboxed to the video's aspect.

## Approaches

| | Approach | Trade-off | Verdict |
|---|---|---|---|
| 1 | **Marquee draws, Windows times.** Each picture event becomes a cue on the same app-presented track; on enter, Marquee draws its images from a bounded store | Reuses the seek, switch, replay and open-ended handling text already has; needs an image store with a cap | **Chosen** (ruling 3) |
| 2 | Windows draws (`ImageCue`, platform-presented) | Least code; no lift above the bar, no control of brightness over DV, the only overlay Marquee wouldn't draw | Rejected |
| 3 | Marquee times them from the playback position | Free of Windows' cue quirks; re-does M3's proven timing for pause, seek and switch | Rejected |

## A. Picture subtitles

### The flow

```
pump thread                         Media Foundation              UI thread
┌───────────────────────────┐       ┌───────────────────┐        ┌──────────────────────────────┐
│ PictureSubtitleDecoder    │ cue   │ app-presented     │ enter  │ CueRouter (which track,      │
│ (pgssub / dvdsub by id)   │──────▶│ TimedMetadataTrack│───────▶│ which event is on screen)    │
│  └─▶ images ─▶ ImageStore │ (id)  │ (no pixels)       │ exit   │  └─▶ PictureOverlay: images  │
└───────────────────────────┘       └───────────────────┘───────▶│      by id from ImageStore,  │
                                                                 │      placed on the picture   │
                                                                 └──────────────────────────────┘
```

### Decoding (Core, pump thread)

- A **picture decoder** opens FFmpeg's decoder by codec **id** (`hdmv_pgs_subtitle`, `dvd_subtitle`), with the stream's extradata
  (VobSub's palette lives there). It turns a packet into one **event**: its start (packet time, shifted by `-StartPosition`), its
  duration if the stream has one (VobSub does; PGS doesn't, so it is open-ended), the **canvas** size (the decoder's width and
  height: the frame the disc authored for, often 1920×1080 even on a 4K video, 720×480/576 for DVD) and its **images**, each a
  rectangle (x, y, w, h on the canvas) with its pixels. An event with no images is a **clear**.
- **Clears are cues too** *(my call, builder check)*: a clear is raised as a picture cue with no images, so when it enters it replaces
  the event on screen with nothing. An open-ended picture event lasts until the next cue on its track (an event or a clear), capped at
  **60 s** (`MaxOpenPictureDuration`; text keeps 10 s), so a long sign or song isn't cut at 10 s and a lost clear can't hold an image
  for ever.
- Pixels keep the palette's colours and alpha; they are drawn premultiplied. Nothing is brightened.
- Picture tracks are decoded **all the time**, like text tracks, so a switch shows the next event straight away (anti-goal 3).
  Decoding a picture event is cheap; the memory cost is bounded by the store.

### The store (Core)

- `ImageStore` maps an event id to its images, kept **indexed** (one byte per pixel plus the event's palette, expanded to BGRA only
  when drawn), with a **cap of 64 MB** *(my calls)*. A typical dialogue image is about 150 KB indexed, and the pump reads about half a
  minute ahead, so the cap holds every track's upcoming events even on a remux with 20 picture tracks: within the cap, a switch shows
  the next event at once (anti-goal 3).
  - **Corrected in M9:** the pump does not read half a minute ahead. Picture packets are decoded on the pump thread as it demuxes
    them, and the pump stops at its first full queue, so the store holds only the cue lead's worth of upcoming events: the shorter
    of the video and audio queues plus Media Foundation's 1 s `BufferTime`, measured at about 1 s on TrueHD and 5 to 7 s on E-AC-3
    at 24 fps (`docs/design/m9-sync-chapters.md`, recon; the `sync: cue lead` line). The cap therefore holds them with a wide
    margin.
- It is filled on the pump thread and read on the UI thread, under its own lock. The App tells it the playhead and the presented track
  (a thread-safe setter, updated on each cue enter and on seeks and picks).
- When it would pass the cap it drops whole events, **ended and farthest behind the playhead first**, then the events farthest ahead on
  tracks that are not presented, then (last) the presented track's. Dropping an event that is ahead is logged. **Under pressure the cap
  wins** over anti-goal 3: a switch may then show nothing until the next event that has its images.
- **Refill:** a re-read packet (after a backward seek) is decoded again; when its cue is a duplicate, its images still go back into the
  store under the original id. `RaiseCue`'s de-duplication keys picture cues by (track, start, event or clear), not by text.
- **Late images:** the store raises `ImagesArrived(id)`. If that event is on screen with nothing drawn (Media Foundation re-entered it
  before the pump re-decoded it), the overlay draws it then.
- `_cueHistory` keeps the cue (id, times, open-ended flag), never the pixels.

### Cues (App)

- A picture cue goes on its track as a cue with **no pixels**: its id carries the event id (and the open-ended mark, as today).
  `CueRouter` gets picture tracks too, but for them it answers which **event** is on screen, not text lines: of the entered, not
  exited cues, the one with the **latest start** wins *(my call, builder check: Media Foundation can re-enter cues out of order after a
  seek, so entry order could leave an old image up)*; a picture event replaces the previous one, never joins it, and a winning clear
  shows nothing (see Build notes: equal starts, and a landing past what was read).
- Picture tracks are added to `ExternalTimedMetadataTracks` with the text tracks, in stream order, before the item is built (the M3
  spike's rule).

### Drawing (App)

- `PictureOverlay` sits where `SubtitleOverlay` sits in z-order (same layer, the two never show at once: one track is presented).
  Not hit-testable.
- **Placement (ruling 2)** *(the rule is my call, builder check)*: the picture's rectangle P is the player element's area letterboxed
  to the video's display aspect. Two cases, told apart by comparing the canvas (W, H) with the video's **coded** size:
  - **Same aspect** (within 1 %: a 1920×1080 canvas on a 1080p or 4K video, a 720×480 canvas on a DVD video, anamorphic or not): the
    canvas maps onto P per axis, `x' = P.Left + x·P.Width/W`, `y' = P.Top + y·P.Height/H`, sizes alike.
  - **Different aspect** (a cropped encode: the disc's 1920×1080 canvas on a 1920×800 video): one scale `s = P.Width/W` for both axes,
    and the canvas is centred vertically on P. Images authored in the disc's black bars then land in the window's letterbox, as on
    the disc. An image that would fall outside the window is moved inside it (never clipped).
  - Smooth scaling. Re-placed on window resize, full screen and the video's own transform.
- **Lift** *(the grouping is my call, builder check)*: while the bar shows, the images of the event whose tops are in the lower half of
  the canvas move up **together**, by the amount the lowest of them needs to clear the bar's top (the height `SetBottomOffset` gets),
  so stacked lines stay stacked. Images in the upper half (signs) stay put. When the bar hides, they go back.
- **Brightness:** the pixels are drawn as ordinary SDR content, as the subtitle line is, so their white is at most SDR reference
  white over DV.
- With the stats panel open, pictures are not moved (the M7 hold applies to Marquee's own text, not to the film's).

### Tracks, labels and picking

- `TrackCatalog` lists picture tracks (`hdmv_pgs_subtitle`, `dvd_subtitle` only) as `SubtitleTrack`s with a new `IsPicture` flag.
  Any other subtitle codec (DVB, teletext) is still counted, and the muted row becomes "Some subtitle formats aren't supported", shown
  under the same condition as today's row *(my call)*.
- Labels follow M3 ("English", "English (SDH)", "English (Forced)"), with no picture marker; when two tracks would share a label the
  existing collision rules apply.
- Picking follows M3 unchanged (own-language audio: off, or the forced track; foreign audio: regular before SDH, never forced-only).
  **My call:** at an equal rank, a text track comes before a picture track (it keeps the owner-approved line look).
- The panel, the `S` cycle and the menu's Subtitles ▸ list picture tracks like the rest. Retry and the single-instance replace restore
  a picture pick by stream index, as for embedded text tracks.
- Stats: the Subtitles row and the debug text read `PGS` or `VobSub`.

## D. The sweep

| # | Item (from `docs/open-items.md`) | The fix |
|---|---|---|
| D1 | TrueHD Atmos is found from the title only | Atmos when the TrueHD stream's profile is FFmpeg's TrueHD Atmos profile (30), or the title says Atmos. Labels and stats follow; objects stay E-AC-3-only |
| D2 | HDR10 static metadata reaches Media Foundation only in-band | Also set the mastering-display and content-light-level attributes on the video stream's media type from FFmpeg's side data. **Only for streams without Dolby Vision tags**; the DV recipe is untouched. The in-band SEI stays |
| D3 | MPEG-TS HEVC/H.264 with empty extradata fails at open; the parameter-set prefix lands before the AUD | Take the parameter sets from the first keyframe's in-band NAL units when extradata is empty; put the prefix after the access unit delimiter (see Build notes) |
| D4 | `DecodedCue.Generation` can be mislabelled | Pass the generation `Feed` checked into the sink |
| D5 | Subtitle files: two with the same language share a label; one bad packet empties a file; UTF-16 without a BOM and UTF-32 fail; Windows-1252 files read wrongly on a UTF-8 system locale | Labels get the file's distinguishing part; a bad packet is skipped, not fatal; detect BOM-less UTF-16 and UTF-32 from their zero bytes; fall back to Windows-1252 when the ANSI code page is UTF-8 |
| D6 | A non-media file picked through "All files" shows "Playback stopped unexpectedly" | It shows "Marquee can't open this file", with Close and no Retry |
| D7 | ADTS is detected by empty extradata; Norwegian codes don't match | Sniff the 0xFFF sync word; a macrolanguage alias table (`nb`/`nn`/`no`, `nob`/`nno`/`nor`) (see Build notes) |
| D8 | Logs written by 0.5.0 (`marquee_<date>_<time>.log`) are never pruned | Rotation counts them too |
| D9 | Tidy-ups and dead code | The "Tidy-ups" list under Engine (internal members, dead code, the unclamped `VolumeCurve`, `SkipCoalescer` duplicates, doc fixes) |

- **D3 and D7 need packet bytes before the stream descriptors exist.** The builder first tries FFmpeg's own stream probing (its
  extradata extraction) during open. A read before the pump starts, buffered and replayed, is allowed only if it also works on a
  non-seekable source; if neither fits, the item goes back to open-items with the reason.
- **Left out after the builder check** *(my call)*: the open item "a forward seek into unread territory misses the cue that began
  before the landing keyframe". Fixing it means a second, earlier demuxer seek inside the pump's seek path (its own interrupt and
  generation rules), and over the network a reconnect and tens of MB read per seek, to recover one line. It stays in open-items.

Each fixed item leaves `docs/open-items.md`; anything found but not fixed is added there.

## Testing

- **Fixtures:** the ffmpeg CLI has no PGS encoder. A test helper writes a tiny synthetic `.sup` (a few display sets: a coloured
  rectangle near the bottom, one near the top, a clear), and the ffmpeg CLI muxes it with a generated clip into MKV (`-c:s copy`)
  and converts it to VobSub (`-c:s dvdsub`, bitmap to bitmap) for a second fixture.
- **Core:** the picture decoder (canvas, rectangles, colours, premultiplied alpha, clears, open-ended vs. VobSub durations); the store
  (cap, eviction order, refill of a duplicate); `RaiseCue` keys; `TrackCatalog` listing and the text-before-picture tie; the placement
  and lift maths as a pure function (canvas → picture rectangle → drawn rectangles, with and without the bar); every sweep item.
- **No timing-sensitive tests** (AGENTS.md): seeks and refills are proven by signals and fake time, never by sleeps.
- **App (Debug, SDR):** an SDR clip with the synthetic PGS track: pick it, see the top and bottom images placed, show the bar, seek back
  and forward, switch to another track; the log checked.
- **Owner (over DV):** a real remux with PGS: placement like the disc, brightness against the text line, the lift with the bar, a
  switch between picture tracks, a backward seek; and an HDR10 (non-DV) file with D2, checked against the monitor's OSD.

## What's left to the builder

The picture decoder's FFmpeg plumbing; the image format in the store (BGRA or indexed plus palette, as long as the cap holds); the
WinUI element used to draw (`WriteableBitmap`, `SoftwareBitmapSource` or a composition surface); how the picture rectangle is
computed from the element and the video's display aspect; the D4 read's length; the exact Media Foundation attribute names and units
for D2.

## Build notes (M8)

Decisions made while building, each checked against the code. Where one differs from the text above, this list wins.

- **Equal-start picture cues on one track: the higher `PictureId` wins** (`CueRouter.Winner`), not the one entered last. Ids follow
  read order, and Media Foundation's enter order at equal times is unspecified. This covers an event and its clear when both are
  clamped to 0 (a cue that began before the start of the file): the clear is read later, so it wins and nothing shows.
- **`PictureOverlay.Show(long id, PictureEvent?, PictureFrame?)`.** The event carries no id, and the frame is null until the window
  and the video have a size. With no frame the overlay holds the event undrawn; `Place` draws it when a frame arrives.
  `IsShowing(id)` is true for a held event, which is what the late-image path tests.
- **D6: a local item that fails before `MediaOpened` shows "Marquee can't open this file", with Close and no Retry** (`MainWindow`'s
  `FailedBeforeOpenLine`). Files that fail in `MarqueeSource.Open` (text, random bytes, an archive, a PDF stub) take this path
  already; the App check also covers a failure after `Open` and before the first `MediaOpened`. After `MediaOpened`, a failure keeps
  its own line and Retry. Streams (http and https) keep Retry throughout.
- **A VobSub event is one merged bitmap.** The DVD encoder merges an event's rectangles into one bitmap, so a sign at the top and
  dialogue at the bottom are one image. `PicturePlacement` lifts an image only when its top is in the lower half of the canvas, so a
  merged bitmap that starts in the upper half is never lifted, and the bar can cover its lower line. Accepted; recorded in
  `open-items.md` and covered by an owner check.
- **D3's prefix after a leading AUD applies to every keyframe**, Dolby Vision streams included: an access unit delimiter has to lead
  its access unit, so the parameter sets go behind it. A DV stream that played before is an owner check. With empty extradata, the
  parameter sets come from the first keyframe that carries any, and the first set is kept.
- **D2 sets the four luminance attributes only** (max and min mastering luminance, MaxCLL, MaxFALL), **and only when the stream has no
  Dolby Vision codec string.** The mastering primaries are not set: Media Foundation's primaries attribute describes the content, not
  the mastering display. A value that is unknown or 0 is not set. The open note reads `hdr10 metadata: mastering … nits, MaxCLL …,
  MaxFALL …`.
- **D7's ADTS check** reads the first AAC packet (a bounded peek at open, 16 MiB at most, replayed so each packet is read once; it
  works on a source that can't seek) and looks for the 0xFFF sync word. It runs only for AAC streams.
- **D9 stale items:** `AudioOption.Route`, `LaunchArgs.Log`, `CueFeed` and the unclamped `VolumeCurve` were already fixed or in use
  and were left alone.
- **`MARQUEE_DEV_PICTURES=1` is a Debug-only hook**, read once at launch, for runs that can't press keys. It is not a flag and not in
  a Release build. It runs one script on the first item: the bar held from 2.5 s to 4.5 s, a seek back to 0.5 s, a seek forward to
  3.2 s, then one `S` press, each step logged as `dev pictures: <step>`.
- **`MARQUEE_DEV_SCRIPT=<script file>` is a Debug-only scripted driver** (after the final review), so agents can run the acceptance
  checks themselves on any file without the owner's mouse or keyboard: `MARQUEE_DEV_PICTURES` only knows one synthetic clip's
  timings. Read once at launch, never in a check mode, not a flag, not in a Release build (only its inert parser, `Core/Dev`, is).
  Each step takes the path a person's input takes (the scrub, the skip key, the play intent, the panel's pick, the bar, `AppWindow`,
  the Esc toggle), paced by the bar's 250 ms tick against the position; only `wait`, the snap timeout and the 120 s limit on an
  `at` step use real time. A scripted run never reads or saves resume points and never writes the Cinemeta cache. The format,
  the `state` line and `dev-run.ps1` (which captures snaps with `PrintWindow`, never input) are in the run-marquee skill.
- **A seek that lands past what was read drops a PGS line instead of leaving it stale** (final review, controller's ruling). A PGS
  event is added with a 60 s window because its clear isn't known yet. After a seek past the pump's read position, the clear may lie
  in the unread gap, and Media Foundation re-enters the event, which would stay up until the track's next event. So:
  - The read position R is the latest packet time a subtitle decoder got in the generation the seek leaves (a packet the pump drops
    as read before the seek never counts). `PacketPump.Feed` counts it under the pump's lock with its generation check, and the
    seek takes it in the same lock step as its generation bump. A seek that replaces one whose start is still unknown (a newer seek,
    a retarget) keeps the later of the two. With no subtitle packet in that generation, R is none.
  - `MarqueeSource.SeekLanded` hands R out with the landing, on the cue timeline (0-based, clamped at 0).
  - `OnSeekLanded` arms the skip in the same UI step as the clear (`CueRouter.ClearCurrent(actual, R)`). When `actual > R`, an
    open-ended event (not a clear) that starts at or before R (`start <= R`) is skipped on its re-entries, logged as `picture: skipped
    event <id> after a seek past the read position`. The last event read starts at R (a PGS event starts at its packet's time)
    and its clear is unread; one whose clear was read is harmless to skip, since that clear starts later and wins. Clears, timed
    (VobSub) events, text cues and events after R are untouched. The next landing,
    a failed seek and a new pipeline (replace, Retry) disarm it.
  - The trade: a missed line until the track's next event, which M3 already accepts for a forward seek, instead of a stale one.
  - **Suspects** (scoped re-review, controller's ruling). A skipped event stays on Media Foundation's track with its 60 s window
    and re-enters on later landings, which may arm nothing: the generation after the skip read no subtitle packet (R is none), or
    it read past the next landing (`actual <= R`). So the router also learns every added picture cue's start
    (`MediaPipeline.AddCue` queues `CueRouter.NotePictureAdded(stream, start)` to the UI thread). When the rule above skips an
    event E at landing L and no picture cue on E's track with a start in (E.start, L] has been added, E's end lies in a gap that
    was never read: E becomes a suspect. Adding a cue (event or clear) on its track with a start in (E.start, L] resolves it,
    typically after a seek back reads the gap; a cue past L does not. With such a cue already added, E's successor is known: E is
    skipped that once and is no suspect. Suspects and the added starts (each cue is raised once, so bounded by the track's cues)
    live as long as the router; replace and Retry build a new one, and a landing never clears them. With no suspect, nothing
    changes.
  - **A suspect is skipped only on a landing re-entry** (re-review, controller's ruling). The router keeps the latest landing's
    `actual`, set at every landing, armed or not, in the same `ClearCurrent(actual, R)` step (none before the first). A suspect
    entry with `E.start < latest landing` started before that landing, so Media Foundation re-entered it for the seek: it is
    skipped, logged as `picture: skipped event <id> (its end was never read)`. An entry with `E.start >= latest landing` (or with
    no landing yet) is playback reaching it and goes through: that generation reads from at or before E.start, so E's successor
    is already on the track or read ahead of playback. Without this, a suspect whose real successor starts past L (never a
    resolver) would be lost for the session, even after a seek back.
