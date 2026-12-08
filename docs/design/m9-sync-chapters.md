# Marquee M9: sync offsets and chapters

Date: 2026-12-03. **Status: drafted while the owner was away; orchestrator rulings stand in for owner rulings until the owner reviews.**
It extends [m3-tracks-subtitles.md](m3-tracks-subtitles.md) (tracks, cue timing), [m4-ui-states.md](m4-ui-states.md) (the bar, keys,
notices), [m7-context-menu-stats.md](m7-context-menu-stats.md) (the menu, stats) and [m8-picture-subtitles-sweep.md](m8-picture-subtitles-sweep.md)
(picture cues, the read-position skip, the dev driver). Where they differ, the binding [playback-design.md](playback-design.md) wins
unless this document records a ruling.

Claims checked in the code carry a `file:line` reference (paths under `src/` unless stated). Claims marked *(inferred)* are not checked
in code or by a test yet; each one is either a build task's first check or an owner check.

## Intent

Two parts:

- **A. Sync offsets.** A receiver or soundbar adds latency, so the sound lags the picture. Subtitles from another release can be off by
  seconds. Today Marquee has no fix for either. M9 adds an **audio offset** and a **subtitle offset**, each adjustable during playback.
- **B. Chapters.** Remuxes and many MP4s carry chapters, and Marquee ignores them. M9 reads them, marks them on the bar, and adds next
  and previous chapter keys, a Chapters menu and a stats row.

Success:
- The owner calibrates the audio offset once for the soundbar, and it holds across titles and launches, on both audio routes, with
  Dolby Vision and Atmos objects intact.
- A drifting subtitle file can be fixed for that title, without disturbing the title's other subtitle tracks.
- On a remux with chapters, PgDn steps through them, and the bar and menu show where they are.
- An agent can verify everything except perceived sync unattended, on an SDR clip.

## Orchestrator rulings (owner away)

| # | Ruling | Reason |
|---|---|---|
| 1 | Two offsets, **audio** and **subtitles**. Positive = later (delayed), negative = earlier. The notice reads "Audio +150 ms" or "Subtitles −0.5 s" | Users think in terms of "the sound is late" and "the lines are early". Two separate offsets because the two causes are unrelated |
| 2 | The **audio offset is global**: remembered across titles and launches, in app data. ~~The subtitle offset is per title~~ (superseded by ruling 14) | Device latency is constant |
| 3 | Steps: audio ±50 ms per press, subtitles ±100 ms per press, and a reset for each. Bounds: audio ±2 s; subtitles ±30 s, except as ruling 17 narrows it | Fine enough for lip sync, quick enough for drift |
| 4 | Keys that don't collide with the existing table, preferring well-known conventions. Also in the menu and in stats for nerds | Muscle memory from other players; the menu makes them discoverable |
| 5 | Works on both audio routes (compressed E-AC-3 to Dolby's decoder, and FFmpeg PCM). Never breaks Dolby Vision, generations, the 0-based timeline, or the starvation rules | The engine invariants in AGENTS.md |
| 6 | A live audio change is applied by the safest mechanism found in the code; the doc compares the options and picks one | It is the hard part |
| 7 | The subtitle offset shifts the cue times of app-drawn subtitles, both text and picture | Marquee draws every subtitle (M3, M8) |
| 8 | Chapters are read once at open from `AVFormatContext->chapters` (Matroska and MP4), through the existing demuxer. Each is (start, end, title); an untitled one is "Chapter N" | No extra reader and no extra connection |
| 9 | Ticks on the bar's line; hovering shows the chapter title with the time. Next and previous chapter keys. Previous goes to the current chapter's start if more than 3 s into it, else to the previous chapter. A "Chapters ▸" menu with the current one ticked. Stats: "3 / 12 · Title" | The usual player behaviour |
| 10 | Chapter jumps use the normal seek path (keyframe at or before). Everything chapter-related is hidden when the item has no chapters or can't seek | One seek path, so one set of invariants |
| 11 | Non-goals: automatic intro skipping, chapter editing, chapter thumbnails, external chapter files | Scope |
| 12 | Dev-driver steps and state/stats fields for offsets and chapters. Fixtures with chapters come from the ffmpeg CLI | Unattended verification by agents |
| 13 | New log lines for offset changes and chapter jumps, masked like every line | Bug reports |
| 14 | The subtitle offset is stored **per title and per subtitle track**: an embedded track by its stream index, a subtitle file by its file name. A switch never re-times another track | Drift belongs to a subtitle source. With one value per title, fixing a late file would break the title's in-sync embedded track |
| 15 | A settled audio-offset change on a network stream costs a reconnect and a GOP re-read; accepted for M9. A J/K burst on a Stremio stream is an owner check | The read-ahead window is forward-only (`docs/open-items.md`), so every backward seek reconnects. Calibration is rare, and a seamless splice (A2) is a follow-up |
| 16 | While paused, a settled audio-offset change is **held**, and its resync runs on the next Play. The paused frame never moves | A paused frame jumping back several seconds on a long-GOP release looks like a bug, and sync can't be judged while paused anyway |
| 17 | Negative subtitle offsets on **embedded** tracks are clamped to **−1 s**. Subtitle **files** keep −30 s. Positive offsets keep +30 s for both | The measured cue lead is only about 1.3 s on a TrueHD remux at 24 fps (builder check, §4). Beyond it, embedded lines are lost, not just late. File cues are all added at open. A time-based audio queue would lift the clamp (open item) |

## Goals

| Area | What M9 delivers |
|---|---|
| Audio offset | J / K move it by 50 ms within ±2 s, and Shift+J resets it. Changes are debounced and applied by one resync seek. Saved globally in `settings.json` |
| Subtitle offset | G / H move the **shown track's** offset by 100 ms (files −30 s … +30 s; embedded −1 s … +30 s), and Shift+G resets it. That track's cues are re-timed (text and picture). Saved per title and track in the resume entry |
| Feedback | A notice on each press. Stats rows "Sync" and "Chapter". The menu's Audio ▸ and Subtitles ▸ get Earlier, Later and Reset items |
| Chapters | Read at open. Ticks on the bar and the title on hover. PgUp / PgDn. A "Chapters ▸" menu. The stats row |
| Agents | Driver steps `audio-offset`, `subtitle-offset` and `chapter`, new `state` fields, and core log lines that prove the shift on served samples |
| Tests | Deterministic Core tests, MF-level characterization tests with signal waits, and chapter fixtures made by the ffmpeg CLI |

## Non-goals

- Automatic intro or credits skipping, chapter editing, chapter thumbnails, and external chapter files (ruling 11). This also covers
  Matroska ordered chapters and segment linking, which need other files. Marquee shows chapters as FFmpeg exposes them.
- Per-title or per-device audio offsets (ruling 2: one global value), and automatic sync detection.
- A seamless audio splice for live changes (see Approaches, A2). It is recorded as a follow-up.
- Windows' media keys Next / Previous for chapters. Next stays "Play next" on the Finished card (M6).
- An offset for an audio-only item. With no video there is nothing to sync against.
- Fixing the M3 gap "a forward seek misses the cue that began before the landing". A positive subtitle offset widens it (see B4); it
  stays in open-items.

## Anti-goals

- **A sample with a mixed offset.** No pump generation serves audio with two different offsets.
- **Touching the video path.** Video timestamps, decode times, the RPU and the codec string never see an offset (DV recipe).
- **A seek per key press.** A burst of presses causes at most one resync seek.
- **A wedged skip.** The resync seek must never be a seek that Media Foundation turns into a no-op. The skip coalescer would then wait
  for a landing that never comes (`SkipCoalescer.cs:43`, a 100 s safety net).
- Timing-sensitive tests (AGENTS.md hard rule).

## Where things stand (recon)

| Fact | Where |
|---|---|
| Taken keys: Esc, ←, →, T, I, A, S, C, F, M, ↑, ↓, Enter, Space, Home, Ctrl+O, Shift+F10, Menu. **J, K, G, H, PgUp and PgDn are free** | `Marquee.App/MainWindow.xaml:13-32` |
| A sample's Media Foundation time is the stream time minus `StartPosition`, set in one place for audio and video | `Core/Playback/MarqueeSource.cs:1551-1559` (`ToMediaSample`) |
| Audio lane conversion (compressed as-is, or PCM from FFmpeg) runs on the pump thread | `MarqueeSource.cs:1002-1016`; the pump's read loop `PacketPump.cs:633-650` (Admit → Convert → `SeekGate.Accept` → push) |
| Every new generation comes from one place: `BeginSeek` (from `SeekToAsync` and `TryRetarget`). The bump happens under the pump's lock, and the audio-lane swap is bound there | `PacketPump.cs:399-418`, `:433-445`, `:452-480` (bump at `:463`) |
| The gate drops audio that ends at or before the start, trims PCM that straddles it, and keeps straddling compressed audio whole. Before any seek, everything passes | `Core/Playback/SeekGate.cs:202-209` (`:204`) |
| Queue capacities: video 120 samples, audio 400. Media Foundation `BufferTime` is 1 s | `MarqueeSource.cs:58-59`, `:263` |
| Anti-deadlock overflow budget 64 MiB, ceiling 256 MiB | `PacketPump.cs:183`, `:188` |
| `Lane.LastTimestamp` is the packet's time and `Lane.Served` the sample's (the stats' "Buffer"/ahead figures) | `PacketPump.cs:954`, `:535`, `:367-370` |
| Setting `Position` to the unchanged position is a **no-op**: asserted while paused, explored while playing. A seek 0.5 s away gives a normal Starting (asserted); one 0.1 s away does too (explored only) | `docs/design/m3-audio-switch-spike.md:82-84` |
| A cue added after its start and before its end enters; one added after its end does not. Removing a cue was never characterized | `m3-audio-switch-spike.md:103-107` |
| Cues are added once each, with a `CueId` that carries the start, and are never removed | `Marquee.App/MediaPipeline.cs:382-411` |
| Scrubs go through `ScrubTo` → `UserSeek()` (ends the Home window) → the coalescer's `Scrub` | `MainWindow.xaml.cs:294-299`, `SkipCoalescer.cs:105` |
| The bar's position is the pending seek's target while one is queued or in flight | `MainWindow.xaml.cs:305-318` |
| Resume entries are keyed by file name and length (a length is required). `OnEnded` **clears** the entry | `Core/Resume/ResumeKey.cs:6-7`, `ResumeStore.cs:5`, `:36-43`, `ResumeTracker.cs:161-172` |
| App data files live under one root | `Core/AppData/AppPaths.cs:7-11` |
| The demuxer reads container metadata (the title) in its constructor at open, before the pump exists | `Core/Demux/MediaDemuxer.cs:98` |
| The menu is pure data. Audio ▸ and Subtitles ▸ list the panel's rows | `Core/Screen/ContextMenuModel.cs:25-45` |
| The bar's hover label is a fixed 96 px time | `Marquee.App/BottomBar.cs:38`, `:364` |
| Dev-script times have no sign; step kinds are a closed enum | `Core/Dev/DevScript.cs:6`, `:40-41` |
| `CueRouter.ClearCurrent(landing, readPosition)` runs the M8 skip rules | `Core/Subtitles/CueRouter.cs:214` |

**A correction to M8's figure.** M8 says the pump reads "about half a minute ahead" (`m8-picture-subtitles-sweep.md:114`). Subtitle
packets reach their sinks only as the pump demuxes, and the 64 MB byte read-ahead is bytes, not demuxed packets.

The pump waits on whichever lane is full while no other lane is empty; it overflows only for an empty lane (`PacketPump.cs:1013-1048`).
So the cue lead L is roughly `min(video queue, audio queue)` plus Media Foundation's request-ahead (`BufferTime` 1 s,
`MarqueeSource.cs:263`). With the 120-sample video cap and the 400-sample audio cap (`MarqueeSource.cs:58-59`), from the builder
check:

| Audio | 400 samples hold | L at 24 fps (about) |
|---|---|---|
| TrueHD → PCM | 0.33 s | **≈ 1.3 s** (audio-bound) |
| DTS (512-sample frames) | 4.3 s | ≈ 5.3 s |
| AAC (1024) | 8.5 s | ≈ 6 s (video-bound) |
| E-AC-3 / AC-3 (1536) | 12.8 s | ≈ 6 s (video-bound) |

- At 60 fps, video-bound, L is about 3 s.
- The audio offset moves L: Δa < 0 raises it by about |Δa|, and Δa > 0 on TrueHD shrinks it to about the video lead.
- This sets ruling 17's clamp (B3).
- M8's figure also sized the picture store's "holds every upcoming event" claim. Both go to `open-items.md`.
- **How to measure L:** log the pump's latest sink packet time (`_sinkReadTo`) minus the playback position, on a TrueHD file and an
  E-AC-3 file. The stats' video "Buffer" misses the audio-bound case.

---

# A. Audio offset

## The model

- One value Δa, in whole milliseconds, a multiple of 50, clamped to [−2000, +2000].
- **Audio is shifted, video never.** A served audio sample's Media Foundation time is `stream time + Δa − StartPosition`. With Δa > 0
  the sound comes later than the picture; with Δa < 0 it comes earlier.
- A soundbar that lags therefore needs Δa < 0: "lips move before the sound: press J".
- Global: in `settings.json` under the app data root, as `{ "audioOffsetMs": -150 }`. A new `SettingsStore` follows the shape of
  `FirstRunStore`: thread-safe, never throws, an unreadable file reads as 0 and is never overwritten. A change is written when it
  settles.
- **At open, the value goes into the pump at construction**, as both wanted and in effect. The first Starting at 0 reports the start
  without a pump seek (`MarqueeSource.cs:1128-1132`), so no `BeginSeek` would ever bind it, and owner check 3 ("applied from the first
  frame") needs it.
  - The first open of a launch reads `settings.json`.
  - Retry and a replace take the window's in-memory value: a change less than 500 ms old isn't saved yet.
- The audio offset is ignored for an item without video (the keys show "No video to sync audio to"), and for an item without audio.

## Approaches for a live change

The offset itself is always a timestamp shift on audio samples. The options differ only in **how a change reaches a stream that is
already playing**, where Media Foundation has up to about 1 s of audio already requested (`BufferTime`, `MarqueeSource.cs:263`).

| | Approach | For | Against | Verdict |
|---|---|---|---|---|
| A1 | **Shift at serve time, live.** The next audio sample served jumps by the change, and the renderer absorbs the jump (with or without `MediaStreamSample.Discontinuous`) | No seek and no picture jump. Instant, apart from the ~1 s already requested | Nothing in the repo shows how either route handles a timestamp **gap** (later) or **overlap** (earlier): the audio renderer, or Dolby's DD+ decoder MFT behind it. An overlap may be dropped as late, changing nothing, or play late. A gap may insert silence or jump the clock (*inferred*). The outcome is real-time renderer behaviour, so only the owner's ears can test it. A mixed-offset stream also contradicts anti-goal 1 | **Rejected now.** A candidate for a follow-up spike with characterization tests |
| A2 | **Seamless splice.** Keep served timestamps contiguous: for later, insert Δ of silence; for earlier, drop Δ of samples | PCM: seamless, sample-accurate, no seek. A standard technique | Compressed (the owner's Atmos route): earlier is possible by dropping whole frames (E-AC-3 frames are 32 ms, so 50 ms steps need a carried remainder). Later needs filler frames. A silent frame from FFmpeg's LGPL `eac3` encoder would be a non-JOC frame inside a JOC stream into Dolby's decoder, with unknown effect on objects. Repeating a frame gives an audible stutter. Two mechanisms per route double the test surface | **Rejected now.** A recorded follow-up for the PCM route if the owner finds the resync jump annoying |
| A3 | **Resync seek.** A change is bound to the pump's next generation. One debounced seek near the current position makes that generation, and Media Foundation flushes its renderers at the seek, so it never sees a jump | Uses only proven paths: the seek, the generation, the gate. It is the same cost profile the owner already accepted for audio switching (M3 recipe (b)). It is identical on both routes and deterministic to test. Any other seek (a skip, a scrub, an audio switch) applies a pending change for free | Each settled change costs a jump back to the keyframe at or before the target. **On a network stream that is a reconnect plus a re-read of the GOP**: the read-ahead window is forward-only (`docs/open-items.md`), so "Buffering…" after a calibration burst is **likely**, not merely possible (ruling 15) | **Chosen** |
| A4 | Shift video and subtitles instead, or move Media Foundation's clock | — | Breaks the 0-based timeline, the position, resume and seeks, and touches the DV path. `MediaPlayer` has no audio-delay control *(inferred from the API surface; the builder confirms)* | Rejected |

## A3: how a change flows

```mermaid
sequenceDiagram
    participant U as UI thread (keys, menu, driver)
    participant D as SyncSettle (Core, TimeProvider)
    participant C as SkipCoalescer
    participant S as MarqueeSource / PacketPump
    participant MF as Media Foundation

    U->>S: SetAudioOffset(Δ) (wanted; staged under the pump lock)
    U->>U: notice "Audio −150 ms"
    U->>D: Changed()
    Note over D: 500 ms after the last press (fake clock in tests)
    D->>U: Settled (marshalled from the timer thread)
    alt in effect already equals wanted (another seek bound it)
        U-->>U: nothing to do (logged)
    else paused, or the Finished card shows
        U-->>U: held: the next Play (paused) or the next seek (Finished) applies it
    else a seek or audio switch is in flight (never retargeted, never queued)
        U-->>U: wait; checked again at its landing or the switch's end
    else idle and seekable
        U->>C: Resync(SeekTo-clamped target, 0.5 s from the position)
        C->>MF: Position = target
        MF->>S: Starting(target)
        S->>S: BeginSeek: generation g+1 binds Δ (same lock step as the bump)
        S->>MF: start = keyframe ≤ target; audio of g+1 carries Δ
        S-->>U: SeekLanded(…, audioOffsetInEffect = Δ)
    end
```

Rules:

- **Binding.** `PacketPump` keeps the *wanted* offset (set under its lock at any time) and the *in-effect* offset of the current
  generation. `BeginSeek` copies wanted → in effect in the same lock section as the generation bump (`PacketPump.cs:463`), exactly as
  it binds a staged lane. So `SeekToAsync`, `TryRetarget` (a scrub moving an open seek) and both Startings of an audio switch all apply
  a pending change.
- Some seeks never bind a change. A phantom recovery keeps its generation, so it keeps its offset (`PacketPump.cs:809-819`). A resume
  seek after a failed seek replaces that seek inside the same generation, so it keeps the offset that generation already bound
  (`:783-802`). So **a failed resync still applies the offset**, through its resume seek.
- **Reading the offset on the pump thread.** It is snapshotted in the same `_gate` section that reads `generation = _generation` at the
  top of `Run`'s loop (`PacketPump.cs:588-599`). That snapshot is used for `Convert` → shift → `Accept`, and for `DrainLanes` and
  `ParkAtEnd`. A packet whose generation went stale is dropped by `Push`/`PushAll` anyway (`:1011`), so a stale snapshot can't leak.
  `ServeAsync`'s generation check (`MarqueeSource.cs:1482`) makes sure no mixed-offset sample is served.
- **Where the shift lives.** On the pump thread, right after the audio lane's `Convert` and before `SeekGate.Accept`
  (`PacketPump.cs:639-647`), using that snapshot. Presentation and decode times both move. `DtsPolicy` runs inside `Convert`, before
  the shift, so decode times stay non-decreasing.
  - The shift overwrites `PumpSample.Timestamp`, which also feeds `Lane.Served`, `LastAudioTimestampServed` and `ServedSample`. The
    sample therefore carries its unshifted time in a new `StreamTimestamp` field, for the `sync: generation …` log line.
  - Doing it here rather than in `ToMediaSample` means the gate's audio cut and the PCM trim (`SeekGate.cs:202-209`) work unchanged,
    on shifted times. In stream time, that is the cut moving to `landing − Δa`.
  - The offset lives where the generation lives.
  - PCM frames drained at the end of the media take the lane's `Drain` path into `SeekGate.AtEnd`, not `Convert`. They get the same
    shift, or their timestamps would go backwards at the end.
  - Video samples and sinks are never touched.
- **The resync target is 0.5 s from the position, never "now"**: `position − 0.5 s`, or `position + 0.5 s` when the position is under
  0.5 s (paused right after open, or right after Watch again).
  - Why: setting the unchanged position is a no-op, and while playing even a move of a few ms is one (`m3-audio-switch-spike.md:82-84`).
    A no-op raises `SeekCompleted` with no Starting, so there is no `SeekLanded`, and the coalescer waits out its 100 s safety net.
    0.5 s away is the asserted case that gives a Starting.
  - The landing is the keyframe at or before the target anyway, so the extra 0.5 s only matters just after a keyframe.
  - **The target goes through `SeekTo`'s clamp** (`[0, duration − 1 s]`, `MainWindow.xaml.cs:1311-1313`) before it reaches the
    coalescer. `TryRetargetSeek`'s `expectedFrom` match and `OnLanded`'s "already landed" match need the coalescer's target to equal the
    source's clamped target (`MarqueeSource.cs:1278`). `SkipCoalescer.Clamp` uses a 0.5 s margin, so the two differ unless clamped
    first (the two-margins hazard in `open-items.md`).
  - Every app `Position` setter already goes through the coalescer (`MainWindow.xaml.cs:1305`, `:1317`, `:1373`, `:1447`). The
    exceptions are `SeekTest.cs:173`, a check mode where the keys are off, and an unknown duration, where `CanSeek` is false. So "idle"
    is reliable.
- **Through the coalescer, only when idle.** A new `SkipCoalescer.Resync(target)` sets the position only when no seek and no audio
  switch is in flight. It is **never retargeted and never queued**:
  - Retargeting a user's skip to `position − 0.5 s` would hijack it. The bar's position is the skip's target
    (`MainWindow.xaml.cs:305-318`), so the skip would land 0.5 s short.
  - A switch's own Startings already bind the new offset, so a resync queued behind it would be a redundant jump to a stale target.
  
  Once issued, the resync is in flight like any seek: skips pressed meanwhile queue behind it as usual. It is **not a user seek**: it
  doesn't call `UserSeek()`, so it doesn't end the Home window, and it is logged as `sync:`, not `scrub:`.
- **The late resume jump goes ahead of a resync.** `ApplyLateResume` drops its jump whenever the coalescer has a seek in flight or
  queued (`MainWindow.xaml.cs:2646-2649`), and a resync in flight would count. Without a change, a J press within 30 s of opening a
  stream whose identity arrives late would lose the resume. So the late jump retargets an in-flight resync (or queues behind one whose
  start is already taken) instead of being dropped. The jump binds the offset anyway.
- **The check after every landing and every switch end.** `SeekLanded` carries the in-effect audio offset. The check runs on the UI
  thread **after** `AfterSeekIdle`'s `ApplyPendingAudio` (`MainWindow.xaml.cs:1432-1437`): a queued A press that starts a switch binds
  the offset, and a resync issued first would push that switch behind it, costing two jumps. Also at `EndAudioSwitch` or a switch
  hold's release. The resync is issued if all hold:
  - wanted ≠ in effect;
  - the coalescer is idle (nothing queued either);
  - the settle timer isn't running;
  - not paused, and no Finished card.
  
  This covers a change made while a seek was in flight, after that seek had bound the old value. A seek that started after the change
  binds it, so its landing finds nothing to do.
  
  After `SeekFailed` or a coalescer `Release`, the check does not loop on a failing source: the resync is re-armed only by the next
  settle.
- **Paused (ruling 16).** A change that settles while paused is **held**: no seek, and the paused frame never moves. The next Play goes
  through the play intent as usual. Then, after that Play, the resync is issued, as the first step once the intent is Playing again.
  This also covers a Play that is itself held behind a Starting deferral: the check waits for that landing. A seek made while paused
  (a scrub, a chapter) binds the change itself.
- **The Finished card.** No resync. The value is saved, and the next seek (Watch again, a scrub) binds it. A resync there would
  interact with the card and with `ResumeTracker.OnEnded`, which has already cleared the entry.
- **Can't seek** (`CanSeek` false). There is no resync. The new value is saved, and the notice reads "Audio −150 ms · from the next
  item".
- **Debounce constant:** `SyncSettle = 500 ms` *(my call)*, a `TimeProvider` timer shared with the subtitle offset (B2). Its callback
  runs on a timer thread and marshals to the UI thread before anything else.

## A3: edges the shift creates

| Case | What happens | Invariant kept |
|---|---|---|
| Δa > 0 after a seek, and at open | The audio for `[landing, landing + Δa)` lies before the demuxer's landing in the file and isn't read: a timestamp **gap at stream start**, so **about Δa of silence after every seek**, at most 2 s. This is the same unknown that rejected A1: does the audio renderer (or the DD+ MFT) play silence until K + Δa, or start the first sample at once? If it starts at once, a positive offset does nothing after a seek. A muted frame-server test can't see it (Media Foundation prerolls and takes the first audio sample, stamped K + Δa, right away; such a test could at most show "no stall"). **Only owner check 1's positive half (K × 8) proves it.** Δa < 0, the soundbar case, needs nothing new; Δa > 0 is the riskier direction | The first video sample is a keyframe at the reported start |
| Δa < 0 after a seek | Audio with shifted time before the start is dropped, or trimmed if PCM; straddling compressed audio stays whole. No gap | Audio before the start is dropped or trimmed |
| Δa < 0 at open (no seek yet) | The gate's "everything passes before a seek" (`SeekGate.cs:204`) would serve negative times. New: when Δa ≠ 0, the open generation's audio cut is `StartPosition` (0 on the timeline). PCM is trimmed there. **A compressed frame whose shifted start is below 0 is dropped** in the open generation *(my call)*, unlike the whole-frame rule after a seek (`SeekGate.cs:207-208`), which could serve an E-AC-3 frame stamped down to about −32 ms. That costs at most one frame at the very start, and keeps "shifted audio below 0 is dropped" true. MP4 AAC priming's slightly negative times (`MarqueeSource.cs:1091`) are unchanged | The 0-based timeline |
| Δa < 0, read-ahead | Media Foundation wants audio up to `|Δa| + 1 s` ahead of the video it plays, so the pump must hold that much video. 120 video samples is 5 s at 24 fps (no overflow at −2 s) and 2 s at 60 fps (about 1 s of overflow). High-bitrate DV at 100 Mbit/s, 60 fps, −2 s: about 12.5 MB of overflow, inside the 64 MiB budget (`PacketPump.cs:183`). At ±5 s the same case needs about 50 MB, close to the budget. **That is the evidence for keeping ±2 s** | The overflow and soft-budget rules, unchanged |
| Δa > 0, read-ahead | The audio queue must hold `Δa` more. On TrueHD its 400 samples are only 0.33 s, so with +2 s it needs about 1 s more. That is decoded **PCM float**, not the bitstream: 7.1 at 48 kHz is about 1.5 MB/s, so about 3 MB, well inside the budget. `Push` (`PacketPump.cs:1013`) overflows audio only while the video lane is empty, so **the video lane then runs at 0–1 queued frames**, with no pump-side slack against I/O jitter. That is fine on a local file; on a stream the only slack is the 64 MB byte read-ahead. A time-based audio queue fixes this (open item, with ruling 17) | Unchanged |
| Starvation | No new waits. A resync's Starting deferral counts as starvation after 1 s, like any seek | The 1 s buffering rule |
| Stats "ahead" figures | `Served` is a shifted sample time and `LastTimestamp` a packet time, so the audio-ahead figure is off by Δa unless corrected. `Snapshot` (`PacketPump.cs:354-371`) subtracts the in-effect Δa from audio `Served`, read in the same `_gate` section | — |
| Phantom recovery | Its skip marks are packet times (`SeekGate.Handed`), so the shift doesn't affect them | The interrupt protocol |
| Audio switch | The switch's Startings bind the current wanted offset; the new track plays with it | The single audio lane, recipe (b) |
| End of media | With Δa > 0, audio runs Δa past the last video frame; Media Foundation ends when both streams end | — |

## A: what is verified where

| Claim | How |
|---|---|
| Generation binding: a change alone changes nothing served; the next `SeekToAsync` or `TryRetarget` generation serves Δa on every audio sample; video is untouched; a phantom and a resume seek keep the offset; the stored offset is in effect at construction | Core tests on `PacketPump` with a fake reader (exact served timestamps) |
| The gate's cut with Δa < 0 and Δa > 0; the PCM trim; compressed audio kept whole after a seek and dropped below 0 at open; the drain shifted | Core tests on `SeekGate` and `PacketPump` |
| Settle: a burst gives one resync; no resync when a seek or switch already bound the value; with a seek in flight that bound the old value, the resync goes after its landing; a resync never retargets a skip or queues behind a switch; held while paused and issued after Play; none on the Finished card; target 0.5 s from the position on the side away from 0, `SeekTo`-clamped; after `ApplyPendingAudio`; no loop after a failure; a late resume jump not lost | Core tests with `FakeTimeProvider` on the settle timer and the coalescer (the decisions are a Core class; the App only wires it) |
| **The resync target gives a Starting**, playing and paused (the paused case covers a seek a user makes while a change is held) | MF-level test like `AudioSwitchTests` (a real `MediaPlaybackItem`, a muted frame-server player): signal waits with a 30 s hang guard, no sleeps |
| Δa > 0 honoured after a seek (the start gap) | **Owner check only** (check 1, the K × 8 half). No MF-level test can see it |
| Sync by eye and ear, the jump's cost, the network cost, Atmos objects after a resync | Owner checks (below) |

**Core log lines:**
- `sync: audio offset -150 ms wanted (key J)`
- `sync: audio resync seek to 0:12:03.400 for -150 ms`
- `sync: generation 7: audio offset -150 ms in effect, first audio sample stream 0:12:02.112 served 0:12:01.962 (start 0:12:01.960)`
  - This line lets an agent prove the shift unattended, in both directions: **served minus stream time equals Δa**. The first sample's
    time against the start alone would prove nothing for Δa < 0, because the gate drops shifted audio before the start whatever the
    offset is.
- `sync: audio offset -150 ms saved`

---

# B. Subtitle offset

## B1. The model

- **One value Δs per subtitle track of a title (ruling 14)**, in whole milliseconds, a multiple of 100.
  - The track key is `stream:<index>` for an embedded track, and `file:<file name>` for a subtitle file. The file name is the bare name
    (titles and file names stay, as in logs).
  - Bounds (ruling 17): a **file** track takes [−30 000, +30 000]; an **embedded** track takes [−1 000, +30 000].
- A cue's Media Foundation time is `cue start + Δs` of its track: positive shows lines later.
- G / H / Shift+G act on the **shown** track. With subtitles off they change nothing, and the notice reads "No subtitles".
- **It applies to app-drawn subtitles only.** That is all of them: embedded text, subtitle files, PGS and VobSub. Audio is unaffected:
  subtitles follow the picture.
- **Storage:**
  - The resume entry gains a small map `SubtitleOffsets` (track key → ticks), with only the non-zero values. Old `resume.json` files
    have no such field and read as empty.
  - `Save` keeps an entry's map.
  - New: `SetSubtitleOffset(key, track, offset)`.
  - `Clear` (`ResumeStore.cs:36-43`, called by `OnEnded`) keeps an entry whose map is non-empty, with its position set to 0 (the resume
    policy refuses positions under 30 s (2 min before buffering-fade-resume.md), `ResumePolicy.cs:11`). Otherwise finishing a film would lose its offsets. The kept entry keeps
    its `LastPlayed`, so it ages normally in the 500-entry LRU (`Trim`). That is intended.
- **No key, no memory.** A resume key needs a length (`ResumeKey.cs:6-7`), so an item without one keeps its offsets for the session
  only (logged once).
- **Applying stored offsets at open.** The key is decided after `MediaPipeline.Open` (`MainWindow.xaml.cs:2306-2310`), and file cues
  are added inside `Open`. So right after the open, each track with a stored Δs ≠ 0 is **re-timed once** (B2). No offset is passed into
  `Open`.
- **A key that arrives late** (`OnLateIdentity`). The offsets need their own `store.Get(key)`: `OnLateIdentity` returns a start only
  within 30 s and before a user seek (`ResumeTracker.cs:39-50`), and those conditions don't apply to offsets.
  - For a track the user changed before the key was known, the session value wins and is saved under the key.
  - Every other track takes its stored value (a re-time).
- Retry keeps the offsets. A replace (a single-instance hand-off) loads the new title's.
- **Scripted runs** (`MARQUEE_DEV_SCRIPT`) read and write neither store. Δs and Δa start at 0 and live in memory (the M8 rule: a
  scripted run never touches the owner's app data).

## B2. Applying a change

Cues already sit on Media Foundation's tracks with their old times, and tracks can't be added after the item is built (M3 rule). Three
options:

| | Approach | Verdict |
|---|---|---|
| 1 | **Re-time by remove and re-add.** On a settled change, remove the shown track's cues and add them again at `start + Δs` with ids of a new **offset epoch** (the id keeps the **content** start). New cues from the pump are added at their track's current Δs. Each track has its own Δs (ruling 14), so a track switch never re-times | **Chosen.** It keeps Windows timing the cues (M8 approach 1) |
| 2 | App timing from the position | Rejected in M8 (approach 3). It would redo M3's proven pause, seek and switch timing |
| 3 | A second set of tracks per offset | Impossible: tracks are fixed before the item is built |

```mermaid
flowchart LR
    K["G / H / menu / driver<br/>(shown track)"] --> W["track's Δs wanted<br/>notice now"]
    W --> T["SyncSettle 500 ms<br/>(timer thread → UI)"]
    T --> E["UI: new epoch e+1 for the track<br/>router: stale-epoch Enter/Exit dropped<br/>router.ClearTrack(track): skip stays armed"]
    E --> L["short pipeline lock:<br/>set Δs, epoch; snapshot raw cues"]
    L --> R["MTA worker, outside the lock, in chunks:<br/>RemoveCue(old), AddCue(start+Δs, clamp after shift)"]
    R --> SH["re-entries of epoch e+1 show the line"]
    R --> P["ResumeStore.SetSubtitleOffset<br/>(worker; not in scripted runs)"]
```

- **Offset epochs in cue ids (the default).** Each track has an epoch, bumped by every re-time. `CueId` gains an epoch part (ids
  already parse extra parts, `Subtitles/CueId.cs`), and the router drops `Enter` and `Exit` for ids of a stale epoch.
  - This removes the ordering hazard of queuing a clear. Media Foundation raises `CueEntered` for a re-added spanning cue on its own
    thread, and `OnCueEntered` queues `Router.Enter` (`MediaPipeline.cs:418-447`). That entry could land before a later-queued clear,
    which would then wipe it for good.
  - It also covers a late `CueEntered` for a removed cue.
  - The UI step bumps the epoch and clears the track **before** the first `RemoveCue`.
- **A per-track clear that keeps M8's skip armed.** `CueRouter.ClearCurrent()` calls `DisarmSkip()` and clears **every** track's
  active cues (`Subtitles/CueRouter.cs:226-231`). After a seek past the read position, a re-time through it would let stale PGS events,
  read before the seek, re-enter and stay up: the M8 bug again. So a new `ClearTrack(stream)` clears only that track and leaves the
  skip, the latest landing and the suspects as they are.
- **Suspects survive re-ids.** `_suspects` is keyed by cue id (`CueRouter.cs:95`, `:170-173`), and new ids would lose every suspect.
  So suspects are keyed by (stream, picture id), which the re-time keeps.
- **Re-time from the raw cues, not the added list.** `AddCue` drops a cue that ends before 0 after `ClampToOrigin`, and clamps one that
  straddles 0 (`MediaPipeline.cs:384`). With Δs < 0, cues near the start are dropped or clamped, and moving Δs back towards 0 must add
  them back at their real start.
  - The source is the content-time cues: the source's `_cueHistory` (`MarqueeSource.cs:170`) plus the file cues, which `Open` now keeps
    instead of letting them go after adding (`MediaPipeline.cs:239-243`).
  - The clamp applies **after** the shift. The id and `NotePictureAdded` keep the **content** start.
- **Thread and locking.** The re-time runs on an MTA worker, not the UI thread. The tracks were created on an MTA worker, and the M3
  note says not to make `AddCue` marshal (`MediaPipeline.cs:130-135`).
  - The pump's `AddCue` runs on the pump thread inside the source's `_cueGate` (`MarqueeSource.cs:975-979`). Holding a pipeline lock
    across 1–2 k `RemoveCue`/`AddCue` calls would block the pump for that whole time. On TrueHD the pump has only about 0.33 s of audio
    queued plus Media Foundation's 1 s, which is a "never freeze" risk.
  - So: under a **short** pipeline lock, set Δs and the epoch, and snapshot the track's raw cues. From then on, new pump cues use the
    new Δs and epoch.
  - The re-time of the snapshot then runs **outside** that lock, per cue or in small chunks. A cue the pump adds meanwhile is already
    at the new epoch; one in the snapshot is re-added once (de-duplicated by its content key).
  - Never take `_cueGate` (to read `_cueHistory`) while holding the pipeline lock: the lock order is `_cueGate`, then the pipeline's.
    Snapshot `_cueHistory` through the source's own accessor first.
- **The first build task is a characterization test** (MF-level, signal waits, 30 s guard). The M3 spike never removed a cue, so this
  test answers:
  - whether removing an active cue raises `CueExited`;
  - what happens to a cue removed **before** it enters while its window covers the position (the re-time's common case for cues just
    ahead);
  - whether a re-added cue spanning the position enters, both playing and paused.
  
  With epochs, stale events are harmless either way. If removal itself misbehaves, the old cues are left on the track (their events
  are dropped by epoch). Record which one was built.
- **Cost.** One track's cues per settled change: about 1–2 k for a film. The count and the time taken are logged once per change,
  never asserted.
- **Picture events** keep their event id, so the image store is untouched. The store's playhead stays in content time: a landing is
  converted with `− Δs` of the presented track.

## B3. Negative offsets on embedded tracks: the read-ahead limit (ruling 17)

Take a cue (content start S, duration d) and a pump that decodes cues about L seconds ahead of playback (the recon's table: about
1.3 s on TrueHD at 24 fps, about 3 s video-bound at 60 fps, about 5–6 s otherwise). The cue is added to Media Foundation when playback
is at about `S − L`, and with Δs < 0 it should start at `S − |Δs|`.

- If `|Δs| ≤ L`, it is on time.
- Otherwise it is added `|Δs| − L` late. It **shows late by that much**, and **is lost entirely if `d < |Δs| − L`**: a cue added after
  its end never enters (spike `:105`). On a TrueHD remux at −5 s each line arrives about 3.7 s late, so most dialogue lines (1–4 s)
  would be lost, not late.

**Clamp: an embedded track's offset can't go below −1 s**, which keeps it inside the smallest measured lead. A press at the clamp
shows "Subtitles −1.0 s (limit for built-in subtitles)".

- Subtitle **files** are fully added at open, so they keep −30 s.
- Positive offsets keep +30 s for both (except the B4 seek gap).
- Ruling 14 keeps each track's value its own, so the clamp never changes another track's meaning.
- The clamp is lifted later by a time-based audio queue (for example at least 5 s), which also closes the TrueHD item at
  `open-items.md:81`. That is recorded as an open item, not built in M9.
- The builder logs the measured lead (recon) on a TrueHD file and an E-AC-3 file. Owner check 5 uses −1 s.

## B4. Seeks, and M8's skip rules with Δs ≠ 0

**Forward seek with Δs > 0.** The demuxer lands at the video keyframe K. The cues with content start in `[K − Δs, K)`, which should be
on screen at Media Foundation time K, are not read. This is the existing open item (one missed line), widened by Δs. It is accepted and
noted in open-items.

**M8's rules mix two clocks.** The router keeps every cue start in **content time** (`CueId` carries it). With Δs ≠ 0, each comparison
must use the clock it means:

| M8 rule (`m8-picture-subtitles-sweep.md:253-284`) | Compares | Clock with Δs ≠ 0 |
|---|---|---|
| Arm the skip when the landing is past the read position: `actual > R` | What the pump read with where it reads next | **Pump / content time**: R and the landing keyframe `actual`, both unshifted. The demuxer reads from the video landing, whatever Δs is |
| Skip an open-ended event starting at or before R: `E.start <= R` | Read events | Content time |
| A suspect is resolved by a cue added with a start in `(E.start, L]` | Read coverage | Content time, with L the landing (unshifted) |
| A suspect is skipped only on a landing re-entry: `E.start < latest landing` | Whether Media Foundation re-entered E for the seek, or playback reached it | **Media Foundation time**: `E.start + Δs < latest landing` |

So the router knows each track's Δs (set in the same UI step that bumps the track's epoch). It stores the landing unshifted and applies
E's track's Δs only in the last comparison.

An offset change is not a landing. It uses `ClearTrack`, never `ClearCurrent()`, so the skip stays armed. Re-added picture cues that
re-enter go through the same rules, and a suspect stays a suspect: suspects are keyed by (stream, picture id).

**Tests:**
- M8's skip and suspect cases, repeated with Δs = +2 s and −1 s;
- a re-time after an armed landing keeps the skip and the suspects;
- stale-epoch entries are dropped.

---

# C. Keys, menu, notices, stats

## Keys

The recommendation is **VLC's letters**. They are all plain letters:
- they are declarable in `MainWindow.xaml` like every existing key;
- they don't depend on the keyboard layout (mpv's Ctrl + "+" / "−" sits on an OEM key, whose virtual key varies by layout and which has
  no named `VirtualKey`);
- they don't clash with Ctrl + "+" meaning zoom elsewhere.

VLC is widely used on Windows, and its 50 ms audio step matches ruling 3. In each pair the left key means earlier and
the right key later.

| Input | What it does | Notice |
|---|---|---|
| `J` / `K` | Audio 50 ms earlier / later (within ±2 s) | "Audio −150 ms", "Audio +2000 ms (limit)", "Audio 0 ms" |
| Shift+`J` or Shift+`K` | Audio sync reset to 0 | "Audio 0 ms" |
| `G` / `H` | The shown subtitle track 100 ms earlier / later (files ±30 s; built-in −1 s … +30 s) | "Subtitles −0.5 s", "Subtitles +1.3 s", "Subtitles −1.0 s (limit for built-in subtitles)", "No subtitles" when off |
| Shift+`G` or Shift+`H` | The shown track's sync reset to 0 | "Subtitles 0.0 s" |
| PgUp / PgDn | Previous / next chapter (mpv's keys) | "Chapter 4 / 12 · The Harbour", "Last chapter" |

- The keys are no-ops before the media opens, in check modes, while the menu is open (`MenuOwnsKeys`) and while the track panel is open
  (the panel keeps its keys).
- The sign is the Unicode minus. Audio is shown in ms, subtitles in s with one decimal.
- **Shift matching *(inferred)*.** Whether a plain `J` accelerator also fires with Shift held is unverified. Build the resets as their
  own accelerators (`Modifiers="Shift"`). If the plain one also fires, its handler checks the Shift state and returns, so a reset never
  also steps.

## Menu (extends M7)

```
Play / Pause                    Space
──────────
Audio ▸        [track rows]
               ──────────
               Sync earlier          J
               Sync later            K
               Reset sync (−150 ms)  Shift+J      (disabled at 0: "Reset sync")
Subtitles ▸    [track rows]
               ──────────
               Sync earlier          G
               Sync later            H
               Reset sync (+1.3 s)   Shift+G
Chapters ▸     Previous chapter      PgUp         (the whole submenu is absent with no chapters or no seeking)
               Next chapter          PgDn
               ──────────
               ✓ The Harbour         0:12:40      (the time sits in the accelerator column, text only, as M7 does)
               Night Crossing        0:24:05
──────────
Open file…  Ctrl+O · Full screen  F · Copy debug info · Stats for nerds  I
```

- The sync items are disabled with no item, the audio ones for an audio-only item, and the subtitle ones with subtitles off. The
  subtitle ones act on the shown track.
- New `MenuAction`s: `AudioSync` and `SubtitleSync`, with Earlier, Later or Reset as the choice; `Chapter`, with the index or
  Previous / Next. Each goes through the same handler as the key.
- A chapter pick for an item that changed since the menu opened is ignored, as track picks are (`MainWindow.xaml.cs:1685-1689`).
- A long chapter list relies on the flyout's own scrolling *(inferred; checked on a 40-chapter fixture)*.

## Stats for nerds (extends M7)

| Row | Value |
|---|---|
| **Sync**, after Subtitles | `audio −150 ms · subtitles +1.3 s` (the shown track's; `off` with none). While a change hasn't landed: `audio −150 ms (applying)`, or `(on Play)` while held paused |
| **Chapter**, after Position | `3 / 12 · The Harbour`, or `—` with no chapters |

Both rows are in Copy debug info, masked like the rest. Chapter titles are content metadata and stay, as file names and titles do.

---

# D. Chapters

## Reading

- **Where.** In the `MediaDemuxer` constructor, as `Title` is read (`MediaDemuxer.cs:98`), from `format->chapters[0..nb_chapters)`:
  `start` and `end` in the chapter's `time_base`, and the `title` tag.
  - This runs on the opening thread before the pump exists. Afterwards only the pump thread calls the demuxer, so ruling 8's thread
    rule holds: no other thread ever reads the demuxer.
  - The list is immutable and exposed as `MediaDemuxer.Chapters`, then `MarqueeSource.Chapters` (on the 0-based timeline).
- **Clean-up** (a pure `ChapterList.From` in Core):
  - convert to stream time, then subtract `StartPosition` and clamp at 0 (as cues are);
  - sort by start; drop a chapter at or past a known duration; keep the first of equal starts;
  - an end ≤ start, or a missing end, becomes the next start or the duration;
  - an empty or blank title becomes "Chapter N", with N its 1-based place after sorting.
  
  The time domain of chapters against packets is *inferred* to match for Matroska and MP4. A fixture with a non-zero start checks it.
- **MP4.** FFmpeg's MP4 chapters are a QuickTime text track (and/or a Nero `chpl` box) *(inferred)*. `TrackCatalog` keeps `mov_text`
  as a subtitle codec, so a chapter track could show up as a subtitle track. Fixture assertion: **no chapter track is listed as a
  subtitle track**. The builder excludes the stream FFmpeg marks as the chapter track (*inferred*: it is set to discard-all). The
  exclusion happens **before** `SetActiveStreams` (`MarqueeSource.cs:254`): a listed chapter track would be un-discarded there, and its
  packets would show as subtitles.
  - Reading MP4 chapters at open may cost extra range reads over HTTP *(inferred)*. The open is logged.
- **Hidden** when there are no chapters, `CanSeek` is false or the duration is unknown: no ticks, no keys (logged once), no menu, and
  stats shows "—".
- Log: `chapters: 12 (first "Opening" at 0:00:00.000)` at open, or `chapters: none`.

## Navigation and the landing problem

A chapter jump is a scrub to the chapter's start. It goes through `ScrubTo` (a user seek: it ends the Home window) and the coalescer's
`Scrub`, so it retargets an open seek and queues behind an audio switch.

The seek lands on the keyframe **at or before** the start. Afterwards the position sits in the previous chapter:
- a second PgDn would seek the same chapter again;
- PgUp's 3 s rule would misfire;
- stats would name the wrong chapter.

So the window keeps a **chapter hint**:

```mermaid
stateDiagram-v2
    [*] --> NoHint
    NoHint --> Hinted: chapter jump to i (key, menu, driver)
    Hinted --> Hinted: another chapter jump (new i)
    Hinted --> NoHint: its own landing seen, then session position > start(i) (strict)
    Hinted --> NoHint: any other user seek (skip, scrub, Watch again)
    Hinted --> NoHint: Home, or a late resume jump (own hooks)
    Hinted --> NoHint: new item, Retry
    note right of Hinted
      current = i while the session position ≤ start(i)
      (a resync seek keeps the hint)
    end note
```

- **Position** for Current, Next and Previous is `ShownTimes()`: a pending seek's target while one is queued or in flight
  (`MainWindow.xaml.cs:305-318`). So quick presses step through chapters before the first jump lands.
- **The hint's clear** is checked against the **session's playback position** (on the bar's tick), never against `ShownTimes()`. During
  the jump that returns exactly `start(i)`, which would clear the hint before the landing.
  - **Only after its own landing.** That is a `SeekLanded` whose target equals the jump's clamped target, which is exact: the source
    reports `ClampSeekTarget(position)` back (`MarqueeSource.cs:1278`). Any other landing doesn't count. Otherwise a jump queued behind
    an audio switch could be "landed" by one of the switch's own seeks, with `position ≥ start(i)` true when the switch started after
    `start(i)`.
  - **Strict `>`.** Right after `SeekLanded` (raised before the deferral completes), the session may still report the requested
    target, exactly `start(i)`, until Media Foundation applies the actual start. `≥` would clear the hint on that read. The hint also
    clears at once when the landing's `actual > start(i)`.
- **Clears without `UserSeek()`.** Home calls `SeekTo` directly (`OnHomeKey`, `MainWindow.xaml.cs:1263-1274`), and so does a late
  resume jump. Each gets its own hook that clears the hint.
- **Current:** the hint's chapter, if set; else the last chapter whose `start ≤ position + tolerance`, with the tolerance about one
  frame (the video's frame duration, else 40 ms). Matroska chapter times are in ns and packet times in the track's timescale (usually
  ms), so a chapter can sit a fraction of a millisecond after its keyframe. Without the tolerance, paused there with no hint, the
  previous chapter would be named.
- **The no-op guard.** A chapter jump whose target is within **0.5 s of the session position** doesn't seek. It only sets the hint and
  the notice, and the driver step completes at once.
  - Two cases are exact no-ops for Media Foundation: PgUp on chapter 1 within 3 s at the very start, or paused there; and a menu pick
    of the current chapter while paused on its keyframe (remux chapters usually sit on keyframes).
  - `SkipCoalescer.Press` guards `target == position` (`SkipCoalescer.cs:81`), but `Scrub` has no such guard (`:105-142`). A no-op seek
    would wedge the coalescer, as A3's target rule explains.
- **Next:** current + 1. On the last chapter nothing seeks, and the notice reads "Last chapter".
- **Previous:** if `position − start(current) > 3 s`, the current chapter's start; else the previous chapter's start. On the first
  chapter that is its start, usually 0. Under a hint, `position < start(i)`, so PgUp goes to i − 1: the chapter before the one just
  jumped to.
- The threshold is **3 s** (ruling 9; mpv uses 5 s). `ChapterList.Current`, `Next` and `Previous` are pure Core functions of
  (chapters, position, hint), and the hint's state machine is a Core class, so all of it is unit-tested.
- Log: `chapter: next -> 4 / 12 "The Harbour" at 0:23:10.000 (from 0:12:44.120)`, and likewise `prev` and `menu`.

## The bar

- **Ticks.** A 2 px mark at each chapter start after 0, as `start / duration` of the line's width. The marks are drawn in both the
  thin and the thick line states, not hit-testable, at the track's opacity: no brighter than the bar over DV (M4).
  - They are re-placed on resize.
- **Hover:**
  - The label gains a second line above the time: the title of the chapter under the pointer, trimmed with an ellipsis at 320 px. The
    title's width is not the fixed 96 px of the time (`BottomBar.cs:38`).
  - The label is clamped inside the line area.
  - `SetScrubPreview` takes the title. The window computes it from the hovered fraction.
- A tick is a mark only; a click on the line seeks to the pointer as today (no snapping, *my call*).

---

# E. Driver steps for agents (Debug, `MARQUEE_DEV_SCRIPT`)

Each step takes the path the input takes, and the parser stays inert in Release (`Core/Dev`).

| Step | Effect | Completes when |
|---|---|---|
| `audio-offset earlier` / `later` / `reset` | One J / K / Shift+J press | The change is in effect (its resync landed). Or at once when: nothing needs applying, the item can't seek, the item is audio-only, the change is held while paused (logged `held`), or the Finished card shows |
| `audio-offset <±ms>` (e.g. `audio-offset -150`, `+0`) | Sets the wanted value through the same setter (clamped, rounded to 50) | As above |
| `subtitle-offset earlier` / `later` / `reset` / `<±ms>` | G / H / Shift+G, or set, on the shown track (clamped per ruling 17) | The re-time of the shown track is done (or at once with subtitles off) |
| `chapter next` / `prev` / `<n>` | PgDn / PgUp, or the menu pick of chapter n (1-based) | The seek landed (`dev script: <n> landed, position <s>`), or at once when it was a no-op (logged) |
| `… nowait` after `seek`, `skip`, `audio-offset` or `subtitle-offset` (pre-flight F2) | The same step | At once, once issued or staged; the next step starts in the same tick. So a burst (`audio-offset earlier nowait` ×3, then `audio-offset earlier`) and a change during a skip in flight (`skip +10 nowait`, then `audio-offset +200`) can be scripted |

- The parser accepts a sign on these arguments only. Times keep their no-sign rule (`DevScript.cs:40-41`).
- **`state`** gains, at the end of its fixed form:
  `audio_offset=<±ms> audio_offset_in_effect=<±ms> subtitle_offset=<±ms|off> chapter=<n>/<count>|none`. `subtitle_offset` is the
  shown track's value.
- **`stats`** prints the new Sync and Chapter rows.
- With the core line `sync: generation <g>: audio offset … first audio sample stream <t> served <t> …`, an agent can check unattended
  on an SDR clip:
  - the shift on served samples, both directions (served − stream = Δa), after a resync and after a skip;
  - one resync per burst;
  - the subtitle re-time: `text=` in `state` at a known cue time, before and after `subtitle-offset +2000`;
  - chapter steps, the hint (`chapter next` twice gives 2 then 3), and PgUp's 3 s rule.
- Only perceived sync is left to the owner.
- `run-marquee/SKILL.md` gets the keys, the steps, the state fields and the new log lines (`sync:`, `chapter:`, `chapters:`).

**Example (an invented clip):**

```
# chapters-sync.mkv: chapters at 0, 4, 8, 12 s; a cue "Line two" from 5.0 to 7.0 s
# subtitles start off on this clip (pre-flight F8), so its embedded track (stream 2) is picked first
subtitle 2
at 1 chapter next
state
chapter next
chapter prev
at 5.5 state
subtitle-offset +2000
state
audio-offset -150
stats
quit
```

---

# F. Logging (masked like every line)

| Line | When |
|---|---|
| `sync: audio offset <±ms> wanted (<key\|menu\|script>)`, `… saved`, `… read: <±ms>` | A change, its save, the value read at open |
| `sync: audio resync seek to <t> for <±ms>`, `sync: audio resync not needed (bound by <seek\|switch>)`, `sync: audio resync after the landing`, `sync: audio resync held (paused)`, `sync: audio resync on Play`, `sync: audio resync skipped (finished; the next seek applies it)` | The settle outcome |
| `sync: generation <g>: audio offset <±ms> in effect, first audio sample stream <t> served <t> (start <t>)` | The first audio sample of a generation with Δa ≠ 0, or after a change |
| `sync: subtitle offset <±ms> (<key\|menu\|script\|stored>), track <stream:n\|file:name>, epoch <e>: <n> cues re-timed in <ms> ms`, `sync: subtitle offset at the built-in limit (-1000 ms)`, `sync: subtitle offsets kept for this session (no resume key)`, `sync: cue lead <s> s (sink read position - playback position)` | A re-time; the clamp; the lead measurement (`--log`) |
| `chapters: <n> (first "<title>" at <t>)`, `chapters: none` | Open |
| `chapter: <next\|prev\|menu\|script> -> <i> / <n> "<title>" at <t> (from <t>)`, `chapter: last chapter`, `chapter: keys ignored (<why>)` | Navigation |

Chapter titles are logged as written (titles stay; `LogMasker` still masks URLs and paths inside them).

---

# G. Invariants checklist

| Invariant (AGENTS.md) | Why M9 keeps it |
|---|---|
| Only the pump thread calls the demuxer and decoders | Chapters are read in the demuxer's constructor before the pump starts. The shift runs on the pump thread. The subtitle re-time touches Media Foundation tracks, never the demuxer |
| The interrupt protocol | No new interrupts. A resync is an ordinary Starting with a position |
| Generations: nothing older is served after a seek | The offset is bound to a generation in the same lock step as the bump |
| The first video sample after a seek is a keyframe at the reported start | Video is never shifted. The gate's anchor is unchanged |
| Audio before the start is dropped or trimmed | The gate's cut runs on shifted audio; a new cut at 0 for the open generation when Δa ≠ 0 |
| The 0-based timeline | Video unchanged. Shifted audio below 0 is dropped (PCM trimmed; compressed frames dropped at open). Subtitle cues are clamped after the shift |
| Starvation and the buffering line | No new waits. A resync's deferral is a seek's |
| The Dolby Vision recipe | Video bytes, times, codec string and RPU are untouched |
| The Atmos routing | Compressed E-AC-3 samples keep their bytes; only their times move. Objects are an owner check after a resync |
| Resilience values | Unchanged. Overflow covers negative audio offsets within the budget (A, edges) |
| No timing-sensitive tests | Debounce and coalescing on `FakeTimeProvider`. MF-level tests wait on signals with a 30 s guard |
| Never freeze | The subtitle re-time holds the retimer's lock to set Δs and snapshot, and then per chunk of the re-adds, never across the whole run: the pump's `AddCue` waits at most one chunk (≤ 64 Media Foundation calls; pre-flight F14, Build notes Task 4) |

# Tests

- **Core (deterministic):**
  - Pump generation binding: a change alone, `SeekToAsync`, `TryRetarget`, a phantom, a resume seek (a failed resync still applies
    the offset), an audio switch. The stored offset in effect at construction, with no seek.
  - Served audio timestamps exact for both signs; `StreamTimestamp` unshifted; video untouched.
  - The gate's cut, the PCM trim and compressed audio kept whole after a seek, for both signs. At open, the cut at 0 and a compressed
    frame below 0 dropped.
  - The `Snapshot` correction.
  - `SyncSettle` and `SkipCoalescer.Resync`:
    - a burst gives one resync; no resync when a seek or switch bound the value;
    - with a seek in flight, nothing is issued until its landing (no retarget); after a switch, no resync when it bound the value;
    - held while paused and issued after Play; none on the Finished card;
    - the target is `position − 0.5 s`, or `+ 0.5 s` under 0.5 s, and `SeekTo`-clamped near the end;
    - the check runs after `ApplyPendingAudio` (one jump, not two); no loop after `SeekFailed` or `Release`;
    - a late resume jump within 30 s of open with a resync in flight is not lost;
    - release paths.
  - The PCM drain at the end of the media is shifted like converted frames.
  - Clamps (audio ±2 s; files ±30 s; embedded −1 s … +30 s) and the steps' rounding.
  - The notice text, including the built-in limit and "No subtitles".
  - `SettingsStore`: an unreadable file, a round trip, never overwriting an unread file.
  - `ResumeStore`: the per-track map survives `Save` and `Clear` (kept with position 0 when non-empty); old JSON reads empty; LRU.
  - Subtitle re-time:
    - from raw cues: a cue dropped or clamped at a negative Δs comes back at its real start when Δs returns towards 0;
    - the clamp after the shift; ids and `NotePictureAdded` on the content start;
    - epochs: stale `Enter` and `Exit` dropped;
    - `ClearTrack` keeps the skip armed and leaves other tracks;
    - suspects keyed by (stream, picture id) survive a re-time;
    - a pump cue added during a chunked re-time is not doubled;
    - per-track offsets: a switch never re-times, and each track shows at its own Δs.
  - The router's M8 rules with Δs = +2 s and −1 s (B4).
  - `ChapterList.From` clean-up and naming; `Current` (with the one-frame tolerance), `Next`, `Previous` and the hint's state machine:
    - the landing case: a jump to i landing 1.5 s early, then PgDn gives i + 1 and PgUp gives i − 1;
    - the hint survives a stale read of exactly `start(i)` (strict `>`);
    - the hint survives a switch's landing (only its own target counts);
    - Home and a late resume jump clear it;
    - the no-op guard: a target within 0.5 s seeks nothing, sets the hint and completes the driver step.
  - `ContextMenuModel` with sync items and chapters.
  - Stats rows.
  - `DevScript` parsing of the new steps (signs only where allowed).
- **MF-level characterization** (real `MediaPlaybackItem`, muted frame-server, signal waits, 30 s guard):
  - **(1, the first task)** removing an active cue, removing one before it enters while its window covers the position, and
    re-adding one that spans the position, playing and paused;
  - the resync target gives a Starting, playing and paused (the paused case is a user seek during a held change);
  - **not** the Δa > 0 start gap: it can't be seen here (A3 edges), and is owner check 1.
- **Fixtures** (the ffmpeg CLI, at test time, in `Fixtures/SyntheticClips.cs`). Chapters come from an ffmetadata file:
  ```
  ;FFMETADATA1
  [CHAPTER]
  TIMEBASE=1/1000
  START=0
  END=4000
  title=Opening
  [CHAPTER]
  TIMEBASE=1/1000
  START=4000
  END=8000
  ```
  (… one untitled chapter, one more titled one). Then
  `ffmpeg -i clip.mkv -i chapters.txt -map 0 -map_metadata 1 -map_chapters 1 -c copy chapters.mkv`, and the same to `.mp4`.
  - Variants: a 40-chapter file (the menu); a file whose start time isn't 0 (`-output_ts_offset`) for the time domain; the MP4 for "no
    chapter track among the subtitle tracks".
  - A **flash-and-beep** clip for the owner: a white frame and a 1 kHz beep every 2 s, generated with `lavfi`, as AAC (the PCM route)
    and as E-AC-3 (`-c:a eac3`, the compressed route where Dolby's decoder is present).
- **App (Debug, SDR, unattended):** the driver script above, plus:
  - an offset change while paused (held: the `state` position doesn't move; the resync follows `play`);
  - an offset change during a skip in flight (the skip lands on its own target, then one resync follows);
  - a subtitle file and an embedded track with different offsets (switching shows each at its own);
  - `chapter prev` at 0.
- **0 skipped**, as always.

# Owner acceptance checks

| # | Check | Pass |
|---|---|---|
| 1 | Flash-and-beep clip, AAC (PCM route): J × 4, then K × 8 (the positive half: the only proof that the Δa > 0 start gap is honoured), then Shift+J. Then pause, J × 4, Play | The beep moves before and after the flash as the notice says. One jump back per burst, and the jump feels acceptable. While paused the frame doesn't move, and the change applies on Play |
| 2 | The same on the E-AC-3 clip, or a DV + Atmos remux (compressed route) | As 1. The DV logo stays on the monitor's OSD. The JOC test file still sounds patterned (objects) after a resync |
| 3 | Real soundbar: calibrate on lip sync, close, reopen another title | The value is remembered and applied from the first frame |
| 4 | A subtitle file 2 s late: H until it is right; switch with S to an embedded track that was in sync; close and reopen; open another title | The file is fixed; the embedded track stays in sync (ruling 14); both remembered for that title only; the other title starts at its own values |
| 5 | A TrueHD remux's embedded track at −1 s (the clamp) | Lines on time, none lost; the next G shows the built-in limit |
| 6 | A remux with chapters, over DV: ticks, hover title, PgDn × 3, PgUp within and after 3 s, PgUp at 0, a menu pick of the current chapter while paused | Correct chapter each time; nothing wedges; ticks and label no brighter than the bar |
| 7 | Stremio stream with chapters, after a stall | Chapter keys behave as on a file; no freeze |
| 8 | **A J/K burst on a Stremio stream** (ruling 15) | One resync per burst. Expect a reconnect and a GOP re-read, with "Buffering…" likely (shown after 1 s of waiting), then playback resumes in sync. Never a freeze. The owner judges whether this cost is acceptable for a rare calibration |

# Open questions left to the builder

- The settle constant (500 ms) and the resync back-off (0.5 s). The MF-level test may show a smaller back-off is safe.
- Whether the video queue should be sized in time rather than samples, so a negative audio offset at 60 fps never runs on overflow
  (with the audio-queue open item below).
- If the cue-removal characterization fails: leave the old cues on the track (epochs make them harmless). Also the re-time's chunk size
  and its cost on a track with thousands of cues (log it).
- Accelerator modifier matching, the chapter time domain, the MP4 chapter stream's flag, and flyout scrolling (each marked *inferred*
  above).
- The notice wording at the limits.
- `docs/architecture.md`, `run-marquee/SKILL.md` and `docs/open-items.md` updates. `open-items.md` gets:
  - the A1/A2 follow-ups;
  - B4's widened forward-seek miss;
  - **a time-based audio queue (for example at least 5 s)**, which would lift ruling 17's −1 s clamp, close `open-items.md:81`
    (TrueHD), and give Δa > 0 on TrueHD video slack;
  - M8's "about half a minute" read-ahead figure, which is wrong (the recon table), and the picture-store claim it sized.

## Builder check (2026-12-03): resolved

Every question the builder check raised (`.superpowers/m9-builder-check.md`, a local working file) is settled:

| Item | Resolution |
|---|---|
| O1 per title or per track | Ruling 14: per title and track. The stale-track re-time path is removed (B1, B2) |
| O2 resync cost on a stream | Ruling 15: accepted. The A3 table states it, and owner check 8 covers it |
| O3 paused frame jump | Ruling 16: held until Play; the paused frame never moves (A3 rules) |
| O4 read-ahead / time-based queue | Ruling 17: embedded −1 s clamp; the mechanism is corrected (recon table); the time-based queue is an open item |
| A-1 no-op wedge | Resync target `± 0.5 s` away from 0 (A3); chapter no-op guard within 0.5 s (D) |
| A-2 Finished card | No resync; the next seek binds it (A3) |
| A-3 clamp mismatch | The resync target is `SeekTo`-clamped first (A3) |
| A-4 late resume jump | The jump retargets or queues behind a resync (A3) |
| A-5 open generation | The stored Δa is passed into the pump at construction; Retry and replace use the in-memory value (A model) |
| A-6 reading the offset | Snapshotted with the generation at the top of the pump loop; `StreamTimestamp` on the sample (A3) |
| A-7 the Δa > 0 start gap | Owner check only (check 1); no MF-level test claims it |
| A-8 TrueHD bytes | Corrected: decoded PCM, about 3 MB; video runs near empty (A3 edges) |
| A-9 compressed below 0 at open | Dropped in the open generation (A3 edges) |
| A-10 when the check runs | After `ApplyPendingAudio`; no loop after failures (A3) |
| A-11 `Snapshot` | Subtracts the in-effect Δa under the same lock (A3 edges) |
| B-1 clear ordering | Offset epochs in cue ids are the default; the clear comes before the first `RemoveCue` (B2) |
| B-2 the skip disarmed | A per-track `ClearTrack` that keeps the skip armed (B2, B4) |
| B-3 suspects lost | Keyed by (stream, picture id) (B2) |
| B-4 dropped and clamped cues | Re-time from the raw content-time cues; clamp after the shift (B2) |
| B-5 the pump frozen | A short lock to set and snapshot, then chunked re-adds outside it; the lock order is kept (B2) |
| B-6 re-time on a switch | Gone with ruling 14 |
| B-7 stored Δs at open | One re-time right after open; the late key has its own `store.Get` (B1) |
| C-1 to C-5 the chapter hint | Its own landing matched by target, strict `>`, a one-frame tolerance, Home and late-resume hooks, the no-op guard (D) |
| D items | The MP4 exclusion before `SetActiveStreams`; the settle callback marshals to the UI; the LRU on kept entries is intended; characterization test (1) covers a cue removed before it enters |

# For review

None of these blocks building.

1. **The resync jump** (approach A3), on files and over the network (ruling 15), versus investing in a seamless splice (A2, PCM route
   first). **This needs the owner**: whether the cost is acceptable is a judgement from real use. It is owner checks 1, 2 and 8.
2. **The keys:** VLC's J/K and G/H, or mpv's (Ctrl + "+" / "−" for audio, Z/X for subtitles). The orchestrator has ruled for VLC's.

## Build notes (M9)

### Task 1: Media Foundation characterization (cue removal and the resync seek)

Tests: `MfBehaviourSpikeTests` (cue removal, in the spike's rig) and `ResyncSeekTests` (the half-second seek, through a real
`MarqueeSource`). Every cue is placed relative to a frozen position (paused after a seek to 5 s, which lands on the 4 s keyframe).

| Question | Observed |
|---|---|
| Removing an active cue (`RemoveCue`) raises `CueExited` for it? | **Yes**, right after the removal, on an MTA thread, playing or paused. The cue never enters again. No errors |
| A cue removed before it enters | **May still enter.** Added over the position, its entry is already queued, so after Play it usually enters and exits at once (9 runs in 10; once, in a full-class run, it never entered). The tests pin only "if it entered, it also exited". **Epochs must cover it**: a handler ignores a cue of an old epoch |
| A cue removed, then a new one added over the same window (the re-time) | **Enters, and the removed one does not enter again.** Playing: the new cue enters at once. Paused: it enters once played, by its own end. The gate holds, so B2's approach stands |
| `RemoveCue` takes the cue object, not an id | The rig keeps an id to cue map (F32) |
| A seek half a second back (playing), half a second back (paused), half a second forward from the start (paused, never played) | **All land**: `SeekLanded` comes with `target == ClampSeekTarget(requested)`, and the requested value is not moved by the clamp inside `[0, duration - 1 s]`. A paused seek is an ordinary Starting with a position |

- `CueRetimer.RemoveOld` = **true**: removal throws nothing and raises the exit, so the retimer removes the old cues instead of
  leaving them on the track. Task 4's `CueExited` handler must tolerate that exit (the cue it names is one it removed) and, with
  epochs, a late `CueEntered` of a removed cue.
- 0.5 s is **confirmed** as the resync back-off: it is far enough from the position for Media Foundation to send a Starting with a
  position, and it lands in each state tested.

### Task 2: the audio shift in the pump, bound to generations

Tests: `AudioOffsetPumpTests` (exact timestamps on a fake reader) and `AudioOffsetSourceTests` (a real `MarqueeSource`, and a muted
frame-server player for the served samples and the log line).

- **`SeekLanded` keeps its signature (pre-flight F12).** The spec's A3 diagram and "The check…" rule have `SeekLanded` carry the
  in-effect offset. Instead, `MarqueeSource.AudioOffsetInEffect` (and `AudioOffsetWanted`) are read when the check runs. The check
  acts only when the coalescer is idle with no start pending, so no newer generation can exist between the landing and the read.
- **`TrimPcm` moves `StreamTimestamp` with `Timestamp` (pre-flight F1).** The trim runs after the shift, so without this a trimmed
  first PCM sample would break "served − stream = Δa", in the pump and in the `sync: generation` line. The invariant is
  `Timestamp − StreamTimestamp == Δa` for every shifted sample. Pump tests trim with the real `TrimPcm` at a seek's start and at the
  open cut. `Served_audio_carries_the_offset_and_the_log_says_so` plays E-AC-3 as PCM (no Dolby decoder) so the PCM route's open cut
  runs end to end. The AAC fixtures route **compressed** (`AudioRouter.Decide`), so they exercise the compressed open-cut drop, not
  the trim.
- **"Ignored, logged once."** Without a video lane, the pump's wanted and in-effect offsets stay 0, and `audio offset ignored: no
  video lane` is written once per item (fix round 1). The pump's own line, written from its constructor, can't reach a subscriber:
  the pump is built inside `MarqueeSource`'s constructor, and `Log` replays only the open notes to a later subscriber. So the source
  carries it two ways. `Open` adds it to the open notes when a non-zero stored offset meets an item with no video. Otherwise the
  first refused non-zero `SetAudioOffset` writes it through `RaiseLog`. The pump keeps its own once-per-pump line for a pump used
  directly.
- **No audio, no offset.** `MarqueeSource` gives the pump an offset only when `CanSyncAudio` (video and a playable audio track);
  otherwise 0. A video-only item's `AudioOffsetInEffect` is 0, as the model says ("ignored … for an item without audio").
- **The audio floor (fix round 1, a ruling after review).** The brief let a seek to the very start keep a straddling compressed
  frame whole with Δa < 0. With a `StartPosition` of 0, stream 128–160 ms shifted by −150 ms reaches Media Foundation at about
  −22 ms. The spec says shifted audio below 0 is dropped (A3 edges, the invariants checklist), and **the spec wins**. So:
  - The pump hands `openAudioCut` (the start position) to the gate as the **audio floor**.
  - Each generation tells the gate whether it is shifted: the constructor for the open generation, `RunSeek`'s `Begin` with the
    generation's snapshot for every seek. A phantom recovery keeps its generation's flag.
  - In a shifted generation, the open generation is cut at the floor as before.
  - After a seek, a straddling **compressed** sample that starts below the floor is **dropped**. Before this fix it was kept whole.
    The cost is at most one frame at time 0. PCM is still trimmed to the start.
  - The rule is applied for any non-zero offset, like the open cut. A positive offset meets it only on audio whose stream time is
    below −Δa.
  - A generation whose offset is 0 is unchanged, byte for byte. `With_no_offset_audio_below_the_floor_is_served_as_before` pins a
    −10 ms frame at open and after a seek to the start.
- **The `sync: generation` line** is written after answering a generation's first audio sample, when its offset isn't 0 or differs
  from the offset last logged. "Start" is the generation's reported start, recorded under `_serveGate` before the seek releases its
  samples. A superseded seek's report never replaces a newer generation's. Generation 0 uses `StartPosition`. If the start is
  unknown, the line says `(start unknown)`; that should not happen.
- **`SyncText.Clock` floors to the millisecond** (for a negative time too), so two times a whole number of milliseconds apart
  print exactly that far apart: the parsed served − stream is exact.
- **The `SyncText` test** is in `AudioOffsetSourceTests`, so the task's test filter runs it.

### Task 3: the Core sync model

Tests: `SyncOffsetsTests`, `SyncSettleTests`, `AudioResyncTests`, `SettingsStoreTests`, `SkipCoalescerResyncTests`, and the new rows and
items in the notice, menu, stats and path tests. No App wiring (Task 6).

- **Rounding (pre-flight F26).** `SetAudio` and `SetSubtitle` round to the nearest step, a tie away from zero
  (`Math.Round(ms / step, MidpointRounding.AwayFromZero) * step`): 24 ms gives 0, 25 ms gives 50 ms, -25 ms gives -50 ms.
- **`Resync(target, duration)` (F29).** `duration <= 0` returns false (an unknown duration), like `Press` and `Scrub`. The target is
  used as given; the duration is only that check. `AudioResync.Target` returns null for an unknown duration too.
- **The late resume jump (F16).** `SkipCoalescer.LateJumpMayGo` is true when nothing is queued and the seek in flight, if any, is only
  a resync. The jump then goes through `Scrub`, which takes the resync's seek over (`OnRetargeted` clears `InFlightIsResync`), so it is
  not lost. Any other seek in flight, or a queued skip, means the user came first.
- **`IsNoOp` and `Target` guards (F27).** The chapter no-op test is inclusive (at most 0.5 s) and `AudioResync.Target`'s is strict
  (under 0.5 s). The difference is harmless, and a comment on `Target` says so.
- **Stats states (F28).** The Sync row's `(next seek)` and `(next item)` extend the spec's `(applying)` and `(on Play)`. The App's
  `AudioSyncPhase` (Task 6) also gets `NotApplicable`, and, per F6, `Settled` means wanted equals in effect, with a separate `Pending`
  phase for wanted not in effect while nothing is settling, armed or busy.
- **`SettingsStore` (F31)** follows `ResumeStore`'s `_loaded` guard: a save reads the file first when nothing has been read, and
  refuses (false, logged) when it can't, so a corrupt, non-object, empty or locked file is never overwritten. Fields it doesn't know
  are kept. A hand-edited audio value is rounded and clamped on read, and a non-number reads as 0.
- **Menu.** The sync items are separate `MenuAction`s (`AudioSync`, `SubtitleSync`) with a `SyncMove` choice, after a separator that is
  left out when the submenu has no track rows. A parent counts its sync items when it decides whether it is enabled.
- **`SeekClamp.Target`** is the one clamp to [0, max(0, duration - 1 s)]; `MarqueeSource.ClampSeekTarget` delegates to it, unchanged
  in behaviour.

### Task 4: the subtitle re-time in Core

Tests: `CueIdTests`, `CueRetimerTests`, `CueRouterOffsetTests` (and one case in `CueRouterTests`), `SubtitleOffsetsTests`,
`ResumeStoreTests`. No App wiring (Task 7).

- **Raw cues are recorded by the retimer (pre-flight F13).** B2 snapshots the source's `_cueHistory` plus the file cues. Instead,
  `CueRetimer.Add` records every cue it places (the pump's, and the file cues at open) in content time, including the ones a
  negative Δs drops. `Begin` snapshots that list under the retimer's own lock. This closes a race between a `_cueHistory` snapshot
  and the lock, and a run re-times from the raw cues as B2 wants. The lock order is `_cueGate`, then the retimer's lock.
- **The pump may wait one chunk (pre-flight F14).** Every writer call (`AddCue`, `RemoveCue`) is made under the retimer's lock, so a
  `Close()` that returns means no call is running or will start (the tracks can go). A run holds the lock per chunk of
  `ChunkSize` = 32 cues (at most 64 calls), never across the whole run, so the pump's `Add` waits at most one chunk. The invariants
  table (G, "Never freeze") is amended to say so. The time per run is logged by the App, never asserted.
- **Runs are per track.** A newer `Begin` supersedes an older run on the **same** track only. The older run stops where it is, and
  the newer one moves every cue once (each raw cue keeps its serial across epochs, so ids stay unique). A run on another track is
  never stopped by it: that would leave a track half re-timed.
- **Content starts in ids (pre-flight F24).** The id now carries the cue's content start, before the shift and the clamp. A cue
  that straddles the origin therefore has a negative id start where M8 wrote 0: "today's ids stay byte-identical" holds for every
  cue that starts at or after 0. Picture cues are still clamped to the origin, so M8's "event and clear both clamped to 0" tie can still happen; the router breaks
  it by picture id (the clear, read later, has the higher id), and it still shows nothing (`The_M8_origin_tie_still_shows_the_clear`).
- **F10.** `Add_places_at_the_tracks_offset_and_epoch` is split: before any `Begin`, a cue at 5 s is placed at 5 s with no `:e`
  part (`Add_before_any_Begin_places_at_offset_0_and_epoch_0`); after `Begin(track, +2 s)`, at 7 s with id start 5 s and epoch 1.
- **F11.** M8's skip and suspect cases are one `[Theory]` each in `CueRouterOffsetTests`, over Δs = +2 s and −1 s, with real
  epoch-1 ids. Their expected values follow B4: the same outcome at both offsets for the content-time rules, plus
  `The_skip_compares_content_starts_with_the_read_position` (half a second either side of R). The re-entry boundary is
  `A_suspect_entered_at_a_landing_on_its_start_is_a_playback_entry`: a landing at `start + Δs` is a playback entry, one tick later
  a re-entry. The originals in `CueRouterTests` are unchanged.
- **F34.** `A_change_then_a_switch_before_the_settle_leaves_the_change_on_its_track` drives a `CueRetimer` and the router from
  `book.Unapplied` after the switch, and asserts that track 3 is re-timed (epoch 1, +100 ms) and track 5 is untouched (epoch 0, the
  same ids, no removals).
- **The epoch filter.** `Enter`, `EnterPicture` (`PictureEntry.StaleEpoch`, the enum's last member) and `Exit` drop an id whose
  epoch is lower than its track's; an id that doesn't parse counts as epoch 0, so tracks never re-timed behave as in M8. A newer
  epoch than the router's is let through (the retimer bumps first; nothing of it enters before the UI step).
- **`SetTrackTiming` on a stream that isn't a track** is ignored, as `Enter` is.
- **`ResumeStore.SetSubtitleOffset`** follows the plan: a missing entry is created at position 0 and duration 0, a 0 removes the
  track's value, and an entry left with no offsets at position 0 is removed. It counts as played (`LastPlayed` = now); `Clear`
  keeps `LastPlayed`. A zero, a blank key and a missing field in the file all read as "no value". Maps handed out are read-only
  copies.
- **`SubtitleOffsetKey.For`** throws for a file track without its file name, rather than give it a `stream:` key (which would
  carry the built-in −1 s floor).
- **`SubtitleOffsetBook`.** `Step` and `Set` mark the key changed this session; `Load` doesn't, and leaves the values unapplied
  (applied counts as 0 until `MarkApplied`), so the open re-times them. `MergeLate` returns every changed key's value, 0 included,
  so a reset made before the key was known removes the stored value. `Unapplied` is in ordinal order.
- **Writer failures** are logged after the lock is released and never thrown: a failed add leaves the cue off the track (no id);
  a failed remove leaves the old cue there, where its epoch makes the router drop it.

### Task 5: chapters in Core, and the chapter fixtures

Tests: `ChapterListTests`, `ChapterHintTests`, `ChapterReadTests`, and the new rows and items in the notice, menu and stats tests. No
App wiring (Task 8).

- **The MP4 chapter track.** FFmpeg exposes it as a data stream (codec `bin_data`, tag `text`), already set to discard-all at open.
  The marker is `StreamInfo.DiscardedAtOpen` (the stream's `discard` at describe time, before `SetActiveStreams`), and
  `TrackCatalog.From` skips it. Its kind is `Other`, so it was not listed as a subtitle even before the flag; the flag keeps it out for
  any codec FFmpeg might map to a subtitle type. The MP4 also yields a repeated last chapter (the track and a `chpl` box, in different
  time bases) and drops an untitled chapter's own entry; `From` keeps the first of equal starts, and the test asserts only the order,
  the first title and no repeated start.
- **Chapters and packets (Matroska).** `-output_ts_offset` moves the packets, **not** the chapters (ffprobe: packets from 10 s, chapters
  still at 0 s). The offset fixture therefore writes its ffmetadata 10 s late. It also needs `-t 26`: the CLI drops chapters that start
  past `-t` counted after the offset. The container's duration for it is 26 s (Matroska stores the last timestamp), which is why
  nothing is dropped as past the duration.
- **F21.** The chapter clips use an inline 16 s sine; the shared 8 s `Sine440` is untouched.
- **F35.** `ChapterHint.Jumped(i, start, clamped, landed: true)` makes a no-op jump its own landing, so the hint clears once the
  session position passes the start (strict). Tested for PgUp at 0 and for a pick of the current chapter while paused on its keyframe.
- **F4.** `ChapterJump.MayShortCircuit(target, sessionPosition, coalescerIdle, startPending)` is the guard Task 8 calls: `IsNoOp` only
  with the coalescer idle (`SkipCoalescer.IsIdle`) and no start pending; otherwise `SeekTo`.
- **Hiding.** `MarqueeSource.Chapters` is the cleaned list whatever the item can do; the app hides ticks, keys and the menu when it
  cannot seek or the duration is unknown, and passes null `MenuChapters` / `ChapterStats` then. The open note counts the list as read.
- **Menu.** `Chapters ▸` sits after Subtitles ▸ as `MenuAction.Chapter`: Previous / Next carry a `ChapterMove`, each chapter row its
  index and its start text in the accelerator column; the parent is enabled with an item.

### Task 6: the audio offset in the App

`MainWindow.Sync.cs` holds the keys, the settle, the resync, the save and the phase; `MainWindow.xaml.cs` only calls into it.
Core gains `ScreenModel.PlayIntentPaused` and the `SettingsStore` fixes below (tests in `ScreenModelTests`, `SettingsStoreTests`).

- **`AudioSyncPhase` (pre-flight F6, F28).** Settled means wanted equals in effect. `Pending` is wanted not in effect with nothing
  settling, armed or busy (the check found no target): the driver logs it as not applied. `NotApplicable` covers no item, no video
  or no audio, a source that can't seek, and the Finished card. **Settling also covers a settle that has fired but whose UI step is
  still queued** (the "changed since the settle" flag), so the gap F6 names never reads as Settled or Pending. The same flag
  counts as "the settle is running" in `ResyncInput`, so a landing in that gap leaves the resync to the settle's own check.
- **Arm on every settle with an audio change (F15).** A burst that ends where it started, or a change another seek already bound,
  logs `sync: audio resync not needed (bound by seek)` (by `switch` when the check came from a switch's end).
- **A refused `Resync` (F19)** re-arms and logs `sync: audio resync after the landing`. A position that can't be set releases the
  coalescer and runs `AfterSeekIdle`, whose check finds the resync disarmed: no loop.
- **Paused** is `ScreenModel.PlayIntentPaused`: the player reports Paused and no Play is pending. The card's Paused also needs the
  opening rule, which the resync must not wait for. Every Play through the intent (`TogglePlay`'s Play, `RequestPlay`, so the media
  key, Watch again, a pending start and the driver too) checks with `why = "play"`.
- **The stored offset is read once per launch,** at the first open of any kind (a source given at launch, or the first one handed
  to the ready screen through a replace), on a worker. Later opens (Retry, replace) take the window's value. A scripted run reads
  nothing and logs `sync: audio offset 0 ms (a scripted run reads no settings)`, so the unattended check shows that line instead of
  `read:`.
- **Check modes open at 0 (orchestrator ruling, fix round 1).** `--seek-test`, `--overlay-check` and `--volume-check` never read
  or write the stored offset, so the owner's check runs don't depend on it. They log `sync: audio offset 0 ms (a check mode reads
  no settings)`. Their keys are no-ops anyway.
- **Saves (F7, audio part).** An "unsaved" marker is set by each change and cleared by each save; the settle saves it, and the
  close, a replace and a Retry flush the settle and save it if still set (`sync: audio offset change flushed at the
  <close|replace|retry>`, then the `saved` line when the save went through; none in a scripted run or a check mode). The settle's own answer can't decide: it may have fired with its UI step still queued, which a closing
  window drops. Saves run on the UI thread (a tiny file, as the Dolby hint's flag is read there).
- **`SettingsStore` never throws (Task 3, deferred).** Every read failure is caught, as `ResumeStore` does. A hand-edited duplicate
  key passes `JsonNode.Parse` and throws `ArgumentException` at the first look into the object, so the read touches the object
  inside its `try`. A failed read clears the loaded flag, so a save that follows a load which found the file corrupted refuses
  (`A_save_after_a_load_that_found_the_file_corrupted_refuses`: a good load, the file corrupted, a fresh load, then the save).
  A file corrupted mid-session with no load in between is out of scope: that save writes from the store's last good read.
- **The menu.** Audio ▸ gets the sync items, enabled for an item with video and audio; a pick goes through the J / K path under the
  track picks' two guards. The Subtitles ▸ sync items stay disabled until the subtitle offset is wired (Task 7), so no item does
  nothing. The stats' subtitle half reads 0 with a shown track, `off` without.
- **A press between the settle firing and its UI step (fix round 1).** The settle's timer only queues the UI step, so a press
  can land after the timer fired and before the step runs. That step used to clear the "changed" flag and check while the
  settle ran again (Settling, armed), and the second settle's step then found no change and never checked: the change stayed
  armed and unapplied while playing. Now the step leaves the change to the running settle (`AudioSyncChanges.TakeSettled`,
  tested through `SyncSettle` on a fake clock with a queued UI step), which saves, arms and checks once.
- **A flush disarms.** The close, a replace and a Retry call `AudioResync.Disarm()`, so a resync armed for the old item logs
  nothing on the next one. A failed resync position set queues `AfterSeekIdle`, as the other failure paths do.
- **The keys.** `J`, `K`, `Shift+J` and `Shift+K` are four accelerators on one handler. A plain one returns unhandled while Shift
  is down. Whether a plain accelerator fires with Shift held is still unverified (Task 9's driver can't press keys either); the
  guard makes either answer safe.

### Task 7: the subtitle offset in the App

`MediaPipeline` puts every cue through a `CueRetimer` (`TimedTrackWriter` makes the Media Foundation cues and keeps `id → cue`
per track for `RemoveCue`); `MainWindow.Sync.cs` holds the keys, the book, the settle step, the saves and the cue lead. Core gains
`MarqueeSource.SinkReadPosition` (over `PacketPump.SinkReadTo`, under the pump's lock) and `SubtitleOffsetBook.Reopened`.

- **The landing's playhead (pre-flight F3).** `OnSeekLanded` runs on the source's thread, so it reads Δs from the retimer
  (`MediaPipeline.PresentedOffset`: the presented stream is a volatile copy kept from `PresentedChanged`, and `CueRetimer.OffsetOf`
  never waits), never the router: `Pictures.SetPlayhead(actual − Δs)`.
- **The key method (F22)** is `MediaPipeline.OffsetKeyOf(SubtitleTrack)`. It returns `string?`: null for a file track whose name
  isn't known (`SubtitleOffsetKey.For` throws there), so the App never crashes on it; such a track is not syncable (the keys log
  it, the menu's items are disabled). `SubtitleOffsetKey.For` now keeps only `Path.GetFileName` of the name, so a path given by
  mistake never reaches `resume.json` (Task 4 minor 6, `A_file_tracks_key_keeps_only_the_bare_file_name`).
- **At open (F23).** `DecideResume` (the open worker) puts the entry's `SubtitleOffsets` in the `ResumeDecision`; the UI thread
  loads and re-times them right after `Attach`, before `_player.Source` (so every branch: resume, Retry, from 0). Every open first
  calls `Reopened()`: the new pipeline has nothing re-timed, so the book's non-zero wanted values are unapplied again.
- **Retry keeps the book.** The book is the item's and is carried by Retry as the same object (with `Reopened`), not rebuilt
  from `TrackCarry.SubtitleOffsets` with `Load`: `Load` doesn't mark changes, so a late key after a Retry would otherwise replace
  the user's change with the stored value. `TrackCarry.SubtitleOffsets` records the carried values (the Retry line names them);
  the new pipeline re-times the book's unapplied tracks, which also covers a late key merged while no pipeline was attached.
- **Saves (F7).** An "unsaved" map (track key → value, per item) is set by each press and cleared once a save has actually run.
  The settle's save runs on the re-time's worker when the run is **done** (a superseded run's newer one saves; a run stopped by
  the pipeline's disposal is saved by the flush). The close, a replace and a Retry flush: the settle is flushed once (by the audio
  flush), a queued settle step then does nothing, and every unsaved value is saved now under the item's key (read before a replace
  swaps the tracker). With no key, a Retry keeps them for a late key; the close and a replace drop them. Scripted runs and check
  modes have no tracker, so they never save; their settle logs `… kept for this session (a scripted run reads and writes no store)`.
- **The settle (Task 6's restructure).** Subtitles have their own "changed" flag, with the fix-round-1 rule (a step that runs while
  a newer settle is running leaves the change to it). A subtitle-only settle runs the re-time and never arms the audio resync, but it checks one already armed: a landing during
  that settle found the check "settling" (silent) and left it to the settle's step, which would otherwise strand it. The driver
  (Task 9) reads `SubtitleSyncBusy` (a change waiting for its settle step, the F6 gap included, or a re-time running).
- **The late key.** `WatchLateIdentity` reads `store.Get(key)` for the offsets before either of its returns (a Retry replaced the
  pipeline, or no jump), then the UI thread merges into the book only while the tracker is still the window's, saves the session's
  changes under the key, and re-times every other unapplied track of the window's current pipeline (`stored`).
- **Stale epochs (F25).** `OnCueEntered`'s picture switch has a `StaleEpoch` arm (a detail line, return). Text entries and exits of
  an older epoch are dropped by the router itself; their detail lines say so.
- **Lines.** The re-time line is logged by the worker (`… (superseded)` or `… (stopped: the pipeline closed)` when it didn't run
  to the end). `subtitle cue added` lines come from the pump's and the replay's cues only, never from a re-time's re-adds (one line
  per change, not 1–2 k). The cue lead rides the bar's 5 s timeline tick: the first tick while playing, then every 10 s of
  playback; nothing while `SinkReadPosition` is null (after each seek until a subtitle packet, or with no subtitle stream).
- **`SinkReadPosition_follows_the_latest_subtitle_packet` (F9)** asserts against the seam: once the pump idles, the position equals
  the latest raised cue's start (an SRT cue starts at its packet's time) and is at least the 1 s "Line one". The raised cues are
  replayed to a late subscriber, so none read before the test subscribed is missed. Here the pump idled having read only "Line one".
- **Fix round 1 (the review).**
  - **A stale run never saves.** An older re-time run used to be able to end done after a newer press had been flushed (the close, a
    replace, a Retry) and write its value over the newer one. `SubtitleSyncChanges` (Core) keeps a change count per track and a
    flush count. The settle step takes a `Permit` when it starts a run, and the run saves through `TrySave`. `TrySave` writes only
    while no press on that track and no flush has come since; the check and the write share one lock with `Changed` and
    `Flushed`. So a flush that comes during a save waits for it, and the flush's own save lands last. The late key's saves use
    permits too, and a refused save logs `… not saved, track … (a newer change or a flush saves)`.
  - **The re-times stop before the flush.** `MediaPipeline.StopRetimes()` closes the retimer: a run in progress stops after its
    chunk, ends not done and saves nothing. The close runs it as the `retime stop` teardown step, before `subtitle sync save` (and
    so before `player unbind`); a replace and a Retry run it on the old pipeline before their flush.
  - **The subtitle settle flag** lives in `SubtitleSyncChanges` too (`Changed`, `TakeSettled`, `ChangedSinceSettle`), with the
    `AudioSyncChanges` rule, and is tested on a fake clock. The tests cover a press between the settle firing and its UI step,
    and a flush dropping a queued step (`SubtitleSyncChangesTests`).
  - **`TrackCarry.SubtitleOffsets`** is documented as the Retry's record, used for its line only; the book carries and re-times
    the values. The Retry line names the book's non-zero values even when there is no carry (after a failed open that had none).

### Task 8: chapters in the App

`MainWindow.Chapters.cs` holds `JumpChapter`, the keys, the hint's tick, the ticks' fractions, the hover title, the menu's and the
stats' chapter input; `BottomBar` draws the ticks and the title line; `ScreenView` passes both through (pre-flight F5).

- **The jump (F4, F18, F35).** `JumpChapter(move, index, tag)` checks `PlaybackReady` first (`ScrubTo`'s guard, kept). Then the
  ignored reasons (`chapter: keys ignored (<why>)`, once per reason per item): no chapters, the source can't seek, the Finished or
  Error card, an unknown duration, Previous before the first chapter (and, for the driver, a chapter number out of range). The no-op
  decision comes **before** `UserSeek()`: `ChapterJump.MayShortCircuit(clamped, session position, SkipCoalescer.IsIdle, _pendingStart
  is not null)`. A no-op calls `ChapterHint.Jumped(…, landed: true)` and **no** `UserSeek()`, since nothing seeks and the Home
  window stays. A seek calls `UserSeek()` (which clears any hint), then `Jumped(i, start, clamped)`, then `SeekTo(start, "chapter")`.
  `clamped` is `SeekClamp.Target(start, session.NaturalDuration)`, the duration `SeekTo` clamps with, so the landing's target matches
  it exactly. Spec D's "goes through `ScrubTo`" is replaced by this; it is equivalent otherwise.
- **The hint's clears.** `UserSeek()` clears it (skips, scrubs, Watch again); Home (inside its undo branch) and the late resume jump
  clear it before their `SeekTo`. `OnSeekLanded`'s UI step calls `OnLanded(target, actual)` (current pipeline only). A Replace and a
  Retry make a new hint and a new set of logged reasons.
- **The position clear runs on the bar's 250 ms tick** (`ScreenView.Tick`, a new event raised on every tick while live), reading
  `PlaybackSession.Position`. The 5 s `TimelineTick` would be too slow: chapters 4 s apart could be crossed with the hint still set.
- **Ticks** are placed when the item has opened (the MediaOpened UI step, when `NaturalDuration` is known), at `start / duration`
  for each chapter after 0, and cleared at a Replace or Retry. They are 2 px × 10 px `Rectangle`s in the track's colour (28 % white),
  above the track and the fill and under the thumb. They are taller than the line in both states (3 and 6 px), so they show on the
  played part too. They are not hit-testable, are hidden while the duration is unknown, and are re-placed in `Layout`.
- **Hover title.** `SetScrubPreview(fraction, label, title = null)`: the title is a caption line above the time, `MaxWidth` 320
  with `CharacterEllipsis`, centred on the pointer and clamped inside the line by its measured width; the time stays where it was.
  `OverlayCheck` is unchanged.
- **Menu and stats.** `ShowMenu` passes `MenuChapters` (null when hidden); a Chapter pick is dropped under the track picks' two
  guards (a card came up, the item changed). `StatsNow` passes `ChapterStats`, null when hidden or before the first chapter.
- **Unattended check** (`chapters-sync.mkv`, `dev-run.ps1`): `chapters: 4 (first "Opening" at 0:00:00.000)` at open, the `stats`
  step's `Chapter=1 / 4 · Opening` at 0 s and `Chapter=2 / 4 · Chapter 2` at 5 s, the snap showing three ticks at 25, 50 and 75 %.
  Key presses, the menu and the hover title are owner checks; the driver's `chapter` steps come with Task 9.
- **Fix round 1 (the review).**
  - **A failed seek clears its jump's hint.** `ChapterHint.OnSeekFailed(target)` clears the hint when the failure is for the
    jump's own clamped target, and leaves it for any other. The window calls it from `SeekFailed` (on the UI thread, current
    pipeline only) and from `SeekTo`'s catch. Without it, a jump whose seek failed kept naming a chapter that was never reached,
    in the stats, the menu tick and the next PgUp/PgDn.
  - **The decision is in Core.** `ChapterJump.Decide(ChapterJumpInput, move, index)` returns a `ChapterJumpDecision`: the
    result, the index, the start, the clamped target and the ignored reason. `ChapterJumpResult` moved to Core with it. The
    window keeps only the side effects: the notice, the log, the hint, `UserSeek` and `SeekTo`. `ChapterJumpDecideTests` covers
    the reasons and their order, the hint, LastChapter, the clamp, F4's busy input and the paused card.
  - PgUp/PgDn with the track panel open log `chapter: keys ignored (the panel is open)`, once per item. The hover title sits 2 px
    above the time.

### Task 9: the driver steps, the scripted checks and the docs

`Core/Dev/DevScript.cs` parses `audio-offset`, `subtitle-offset` and `chapter` (`DevStepKind.AudioOffset`, `SubtitleOffset`,
`Chapter`; `DevMove`; `DevStep.Move` and `Value`), and `MainWindow.DevScript.cs` drives them through the keys' and the menu's
handlers. Tests: `DevScriptTests`.

- **`nowait` (pre-flight F2).** E's completion rules (a skip waits for its landing, an offset for its resync) made "one resync per
  burst" and "a change during a skip in flight" impossible to script. A trailing `nowait` on `seek`, `skip`, `audio-offset` and
  `subtitle-offset` completes the step once issued or staged (`DevStep.NoWait`, the record's last field), and the step after it
  starts **in the same tick**: a local seek lands in about 25 ms, well within the 250 ms tick, so without that the next step
  never meets the seek in flight. Anywhere else `nowait` is an unexpected argument. E's table has the row.
- **`subtitle 2` in the example (F8).** The clip's audio has no language tag, so `TrackRanking.PickSubtitle` shows forced tracks
  only and the English SRT starts off. The example (E) picks the embedded track first.
- **Completion.** `audio-offset` waits while `AudioSyncNow()` is Settling or Applying, then logs `in effect`, `held (paused)`, or
  `not applied (<why>)` (Pending and NotApplicable). `subtitle-offset` waits on `SubtitleSyncBusy` (Task 7), not on "the settle
  not running and no re-time in flight": that reads done in the gap after the settle fires and before its UI step starts the
  re-time. Both have a 30 s hang limit for the driver only (logged, and the script goes on). `chapter` completes at once for the
  NoOp, LastChapter and Ignored decisions (`chapter: no seek (within 0.5 s|last chapter|<why>)`) and waits for a Seeked jump's
  landing as `seek` does.
- **`JumpChapter` returns its `ChapterJumpDecision`** (it returned the result only), so the driver can log why a jump was
  ignored. The key and menu callers ignore it. Its two early exits get their own reasons (`no item`, `the position can't be read`).
- **`state`'s offsets are always signed** (`+0` for zero), by a driver-local formatter; `SyncText.SignedMs` keeps its unsigned `0`
  for the `sync:` lines.
- **The scripted checks** (Debug, SDR clips under `%TEMP%`, `dev-run.ps1`, one launch at a time) passed: the E example on
  `chapters-sync.mkv` (`chapter=2/4`, `3/4`, then `2/4` for `chapter prev`; `text="Line two"` at 5.5 s, `none` after
  `subtitle-offset +2000`, `"Line two"` at 7.5 s; one resync for −150 ms, served − stream = −0.150 s; `Sync=audio −150 ms ·
  subtitles +2.0 s`); one resync for a burst of four; held while paused and `audio resync on Play`; per-track offsets with no
  re-time on a switch and the −1000 ms clamp; `chapter prev` at 0, `chapter 3`, `last chapter`; `chapter 40` on the 40-chapter file;
  the MP4's chapter jump with one subtitle row. **A change during a skip in flight** on a local file is bound by the skip itself
  (`not needed (bound by seek)`, no resync): the change reaches the source before Media Foundation's Starting. The other branch
  (one resync after the skip's landing) is covered by Core tests only (`open-items.md`).
- **The cue lead** on synthetic SDR clips with an embedded SRT: 1.2 s and 1.0 s on TrueHD (PCM), 5.2 s and 7.0 s on E-AC-3
  (compressed). The recon's estimate holds; M8's "half a minute" is corrected in the M8 design and in architecture section 13.
