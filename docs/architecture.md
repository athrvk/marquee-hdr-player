# Marquee architecture

How Marquee works, for contributors and curious users. Diagrams come first; the text explains them. Type names point into
`src/Marquee.Core` and `src/Marquee.App`. [AGENTS.md](../AGENTS.md) is the rulebook, and the binding design is
[the playback design](design/playback-design.md). The Dolby Vision and Atmos recipe it follows is in
[dolby-vision-and-atmos.md](dolby-vision-and-atmos.md).

## 1. The big picture

```mermaid
flowchart LR
  S["Stremio"] -->|"one http(s) URL, often in an .m3u"| M["Marquee"]
  F["Local video files"] -->|"Explorer, drop, Open file, Ctrl+O"| M
  M -->|"compressed HEVC + Dolby Vision tags"| W["Windows Media Foundation"]
  M -->|"compressed E-AC-3 when Dolby's decoder is installed"| W
  M -->|"PCM for audio Windows can't decode"| W
  W --> D["HDR / Dolby Vision display"]
  W --> H["Dolby Atmos for Headphones"]
```

Stremio picks the stream and hands over a URL, or you open a video file yourself. Marquee reads the bytes itself, uses FFmpeg **only to demux** (and to decode audio
Windows can't), and hands compressed video and Dolby audio straight to Windows. Windows' own decoders do the hard parts: the Dolby
Vision plugin drives the display, and Dolby's decoder renders Atmos objects.

### The layers

```mermaid
flowchart TB
  subgraph App["Marquee.App (WinUI 3)"]
    MW["MainWindow: keys, Retry, auto-HDR calls"]
    MPL["MediaPipeline: one open of the media"]
    MC["MediaControls: Windows media keys and flyout"]
    V["Views: ScreenView, BottomBar, IntermissionCard, NoticeLine, StatusOverlay, SubtitleOverlay, PictureOverlay, TrackPanel"]
  end
  subgraph Core["Marquee.Core (no UI)"]
    IO["IO: ResilientHttpSource, ReadAheadSource, FileByteSource"]
    DX["Demux: AvioBridge, MediaDemuxer"]
    PB["Playback: PacketPump, SeekGate, MarqueeSource"]
    VA["Video / Audio: VideoFormatBuilder, AudioRouter, PcmDecoder"]
    TS["Tracks / Subtitles: TrackRanking, TrackSelection, CueRouter, ImageStore"]
    SC["Screen: ScreenModel, CardModel, PlaybackStatus"]
    DI["Display: HdrSession, WindowsHdrDisplay"]
    ID["Identity, Resume, Launch, AppData: TitleChain, ResumeTracker, Registration, AppPaths"]
    LG["Logging: SessionLog, LogMasker, LogRotation"]
  end
  IO --> DX --> PB
  VA --> PB
  PB -->|"MediaStreamSource"| MP["MediaPlayer + MediaPlayerElement"]
  MPL --> PB
  MW --> MPL
  MW --> MC
  MW --> SC
  SC --> V
  MW --> DI
  MW --> ID
  MW --> LG
```

The rule of thumb: **every decision lives in Core and is unit-tested**; the app only wires events and draws.

### Project layout

| Path | What it holds |
|---|---|
| `src/Marquee.Core/IO` | Byte sources: resilient HTTP, read-ahead buffer, local file; the interrupt contract (`IByteSource`) |
| `src/Marquee.Core/Demux` | FFmpeg through a custom AVIO context (`AvioBridge`), `MediaDemuxer`, `StreamInfo`, `DoviConfig` |
| `src/Marquee.Core/Video` | `VideoFormatBuilder` (HEVC/H.264/AV1 to Windows), `HevcBitstream` (Annex-B), `DolbyVisionSupport` |
| `src/Marquee.Core/Audio` | `AudioRouter` (compressed or PCM), `PcmDecoder`, `DolbyDecoderProbe`, `ChannelMasks` |
| `src/Marquee.Core/Playback` | `PacketPump`, `SeekGate`, `MarqueeSource`, `SkipCoalescer`, `PlaybackStatus`, `RetryPoint`, `ErrorMessages`, `MediaControlsModel`, `DisplayAwake` (keeps the display awake while playing), `LocalSource` |
| `src/Marquee.Core/Tracks` | `TrackCatalog`, `TrackRanking`, `TrackSelection`, `TrackCycle`, `PanelModel`, `LanguageTag` |
| `src/Marquee.Core/Subtitles` | `SubtitleDecoder`, `SubtitleText` (plain text), `SubtitleCue`, `CueId`, `CueRouter`; picture subtitles: `PictureSubtitleDecoder`, `PictureEvent`, `ImageStore`, `PicturePlacement`; the subtitle files next to a video: `SidecarFiles` (find and label), `SidecarReader`, `SubtitleEncoding` |
| `src/Marquee.Core/Screen` | `ScreenModel`, `CardModel`, `Notices`, `VolumeCurve`, `ContextMenuModel` |
| `src/Marquee.Core/Stats` | `StatsInput` (one snapshot of the probes), `StatsModel` (rows and graphs), `SampleRing` (60 one-second samples), `Sparkline` (the graphs' points) |
| `src/Marquee.Core/Display` | Auto-HDR: `HdrSession`, `HdrContent`, `WindowsHdrDisplay` |
| `src/Marquee.Core/AppData` | `AppPaths` (every path in one place, and the Store copy's package data root: `ResolveRoot`, `ResolvePackageFolder`), `FirstRunStore` (first-run state and the auto-HDR consent) |
| `src/Marquee.Core/Identity` | `TitleChain`, `ReleaseName`, `CinemetaClient` and its cache: what is playing; `NextEpisode`: the next file in the folder |
| `src/Marquee.Core/Logging` | `SessionLog` (the always-on file), `LogMasker`, `LogRotation` |
| `src/Marquee.Core/Resume` | `ResumeStore`, `ResumePolicy`, `ResumeTracker`: where you left off |
| `src/Marquee.Core/Launch` | `Registration` and `RegistrationEntries` (per-user registry for `.m3u` and the video types, behind `IRegistryWriter`), `ActivationArgs` (a redirected launch's command line; `LaunchArgs` itself is in `Core`); the Store copy's gates: `PackageIdentity`, `InstanceKeys`, `FirstLaunch`, `DefaultAppsLink`, `BuildLabel` |
| `src/Marquee.Core/Native` | `FFmpegRuntime`: loads the FFmpeg 8 DLLs and refuses a non-LGPL build |
| `src/Marquee.App` | The window, the views, `MediaPipeline`, `MediaControls`, `AwakeRequest` (the display-awake request), `AppLog`, `Program` and `SingleInstance`, the ready screen and first-run card, and the check modes (`OverlayCheck`, `SeekTest`, `VolumeCheck`) |
| `installer/`, `.github/workflows/` | The per-user Inno Setup script and the `Release` workflow (the `package` and `release` jobs, and the `msix` job for the Store upload); `installer/msix/` holds the Store build's scripts (`Set-Identity.ps1`, `Test-Package.ps1`, `Invoke-Wack.ps1`, `New-PackageAssets.ps1`) |
| `src/Marquee.App/Packaging` | The Store package's manifest (a placeholder identity) and its logos (`Images/`); inert unless the build is given `-p:MarqueePackaging=Msix` |
| `tests/Marquee.Core.Tests` | xUnit tests; `Fixtures/SyntheticClips.cs` makes the test media with the ffmpeg CLI |
| `docs/` | This document, the [designs](design/), the normative [DV and Atmos recipe](dolby-vision-and-atmos.md), [research](research/), [acceptance results](acceptance/) and [open items](open-items.md) |

## 2. One sample's journey

```mermaid
flowchart LR
  N["Server"] -->|"HTTP range reads"| R["ResilientHttpSource"]
  R --> RA["ReadAheadSource: up to 64 MB ahead, own producer thread"]
  RA -->|"IByteSource.Read"| AV["AvioBridge: FFmpeg's read and seek callbacks"]
  AV --> MD["MediaDemuxer: libavformat"]
  MD -->|"DemuxPacket"| PP["PacketPump: one bounded queue per lane"]
  PP --> SG["SeekGate: drop, hold or trim after a seek"]
  SG --> Q1["video lane"]
  SG --> Q2["audio lane: compressed or PcmDecoder"]
  MD -->|"text subtitle packets"| SK["sink lanes: SubtitleDecoder"]
  Q1 & Q2 --> MS["MarqueeSource: SampleRequested"]
  MS --> MSS["MediaStreamSource"] --> MF["Media Foundation"]
  SK -->|"SubtitleCueReady"| TMT["TimedMetadataTrack cues"]
```

- **FFmpeg never opens anything itself.** `MediaDemuxer` gives it a custom AVIO context, denies nested `io_open`, sets a protocol
  whitelist that matches nothing, and allows only single-file container formats (no hls, dash or concat).
- **LGPL only.** `FFmpegRuntime` checks that `avutil_license()` says LGPL, or it refuses to start.
- **Lanes.** The pump has one video lane and at most one audio lane (the selected track). Subtitles are *sink lanes*: packets go
  straight to a callback, with no queue, so a sparse subtitle track can never hold up playback.
- **Back-pressure.** A full lane blocks the pump, except when another lane is empty: then it overflows up to 64 MiB, with a soft
  extension up to a 256 MiB ceiling only in the exact stall state (a consumer waiting on the empty lane). A lane that stopped early
  is ended only when it is both stale (10 s behind the demux position) and causing pressure.

### Threads

| Thread | Who | Does |
|---|---|---|
| Read-ahead producer | `ReadAheadSource` | The only caller of the inner HTTP source: reads, seeks, retries |
| Pump thread | `PacketPump` | The **only** caller of the demuxer and the decoders (PCM and subtitles); runs seeks |
| Media Foundation threads | `MarqueeSource` handlers | `SampleRequested`, `Starting`, `SwitchStreamsRequested`; they wait on lane queues, never on FFmpeg |
| UI thread | `MainWindow`, views | Keys, the screen model's output, cue routing. Never waits on the network |
| Worker (MTA) | `MediaPipeline.Open` | Opens the container (it can block on the network) and builds the subtitle tracks |

`IByteSource` has a single consumer. Only `InterruptRead`, `ClearInterrupt` and `Dispose` may come from other threads.

### The interrupt protocol (seeks during a stall)

A seek must not wait behind a read that is stuck on the network. So the seeker interrupts the read, and the pump takes the seek.
The pairing of "interrupt" and "reason" is what keeps it safe.

```mermaid
sequenceDiagram
  participant MF as Media Foundation
  participant MS as MarqueeSource
  participant P as PacketPump thread
  participant RA as ReadAheadSource
  P->>RA: Read (blocked by a stalled network)
  MF->>MS: Starting with a position
  MS->>P: SeekAsync(target)
  Note over P: under the pump lock - new generation, set the pending seek, then InterruptRead
  RA-->>P: ReadInterruptedException
  Note over P: under the same lock - ClearInterrupt, take the pending seek
  P->>P: demuxer Seek, flush decoders
  P->>RA: Read (from the new place)
  P-->>MS: actual start = first video keyframe
  MS-->>MF: report the start, serve samples
```

- **One lock.** Setting the pending seek and calling `InterruptRead` happen under one pump lock. Taking the seek and
  `ClearInterrupt` happen under the same lock. So an interrupt never outlives its reason.
- **Phantoms.** An interrupt with nothing pending is a phantom: the pump re-seeks to the resume point (`SeekGate.ResumePoint`)
  and skips again what it already handed on.
- **Must-seek guard.** After an interrupt, `MediaDemuxer` refuses to read until a `Seek` succeeds.
- `ReadAheadSource` interrupts are *sticky* (kept until they end a read or are cleared). `ResilientHttpSource` interrupts only
  end a read in progress.

## 3. Dolby Vision

Marquee follows the recipe in [dolby-vision-and-atmos.md](dolby-vision-and-atmos.md) exactly: compressed HEVC in Annex-B to a
`MediaStreamSource`, with two extra attributes on the video descriptor.

```mermaid
flowchart TD
  A["HEVC stream"] --> P7{"DV profile 7?"}
  P7 -- yes --> D7["no tags, drop NAL 62 and 63: plays the HDR10 base layer"]
  P7 -- no --> B{"Dolby Vision Extensions installed?"}
  B -- no --> P["plain HEVC: the base layer"]
  B -- yes --> C{"DOVI config record"}
  C -- "profile 8, compatibility ID 1" --> D8["codec string dvhe.08 + RPU NAL type 62"]
  C -- "profile 5" --> D5["codec string dvhe.05 + RPU NAL type 62 (experimental)"]
  C -- "other, or none" --> P
```

| Piece | Where | Value |
|---|---|---|
| Codec string attribute `{8437d4b9-…}` | `VideoFormatBuilder` | `dvhe.08` or `dvhe.05`, two digits, no level suffix |
| RPU NAL type attribute `{ed336efd-…}` | `VideoFormatBuilder` | `62` |
| HDR10 colour (PQ streams only) | `VideoFormatBuilder` | transfer 15, primaries 9, matrix 4, nominal range 2 |
| HDR10 static metadata (streams **without** DV tags only) | `VideoFormatBuilder`, `Hdr10Values` | four UINT32 attributes: max and min mastering luminance, MaxCLL, MaxFALL (from FFmpeg's side data) |
| Parameter sets | `HevcBitstream`, `VideoFormatBuilder` | VPS/SPS/PPS as Annex-B, prefixed to each keyframe |
| Profile and compatibility | `MediaDemuxer` | from FFmpeg's `AV_PKT_DATA_DOVI_CONF` side data (`DoviConfig`) |
| "Is it DV?" (one source of truth) | `DolbyVisionSupport.CodecString` | shared by the video format, auto-HDR and the card's chip |

H.264 and AV1 go to Windows compressed too, without DV tags.

**HDR10 metadata (M8).** The mastering display luminance, MaxCLL and MaxFALL also reach Media Foundation as attributes on the video
type, from FFmpeg's side data (`Hdr10Values`), so a player that reads the type, not the stream, sees them. Each is set only when it is
known and above 0, and **never for a stream that gets a Dolby Vision codec string**: the DV recipe is untouched. The in-band prefix SEI
stays. The log's open note reads `hdr10 metadata: mastering … nits, MaxCLL …, MaxFALL …`. In an MPEG-TS stream with empty extradata
(FFmpeg found no parameter sets while probing), the VPS/SPS/PPS come from the first keyframe that carries them, and every keyframe
gets them **after** its leading access unit delimiter (an AUD has to lead its access unit). This applies to DV streams too.

### Auto-HDR

Dolby Vision only engages with Windows HDR on. So Marquee switches it on for HDR content, before the video opens, and puts it back
afterwards.

```mermaid
sequenceDiagram
  participant App as MainWindow
  participant H as HdrSession
  participant F as restore file
  participant W as Windows display config
  App->>H: PrepareFor(display, content is HDR?)
  alt HDR content, HDR-capable display, HDR off
    H->>F: add entry (display ids, pid, start time)
    H->>W: switch HDR on
  else SDR content, or HDR already on
    Note over H: never touch the setting
  end
  App->>App: set the media on the player
  Note over App,H: on close, crash handler or process exit
  App->>H: Restore()
  H->>W: switch HDR back off
  H->>F: remove entry
```

- **Which content:** `HdrContent.IsHdr`: a PQ or HLG transfer, or a stream Marquee presents as Dolby Vision.
- **Crash-safe:** the restore file lives in local app data (`Marquee\hdr-restore.json`). On the next launch,
  `HdrSession.RestorePending` undoes entries whose owner process is gone. It finds the monitor by its device path, since adapter
  LUIDs change across reboots. An entry stays until its display is really back off.
- **Moving monitors:** `HdrSession.MoveTo` restores the old display and prepares the new one.
- **Refused:** if Windows refuses, playback goes on and the log says why.
- **Retry** never toggles HDR again: the session stays with the window.
- **Tests never toggle the real setting:** they use `FakeHdrDisplay`.

## 4. Atmos and audio routing

```mermaid
flowchart TD
  A["audio track"] --> B{"codec"}
  B -- "E-AC-3 or AC-3" --> C{"Dolby DD+ decoder MFT present?"}
  C -- yes --> W["compressed to Windows: Dolby's decoder renders objects"]
  C -- no --> F["FFmpeg decodes to float PCM: 5.1 bed only"]
  B -- "AAC, MP3" --> W2["compressed to Windows"]
  B -- "TrueHD, DTS, FLAC, Opus, Vorbis, PCM, ..." --> F
```

- **Why compressed matters:** Atmos objects in E-AC-3 ride as JOC data on top of a 5.1 bed. FFmpeg's decoder (like VLC's) decodes
  only the bed. Dolby's "Dolby Digital Plus decoder for PC OEMs" Store package decodes the objects, and Dolby Atmos for Headphones
  renders them. So when that decoder exists, Marquee must hand Windows the compressed stream.
- **Detection:** `DolbyDecoderProbe` asks `CodecQuery` for a decoder of `CodecSubtypes.AudioFormatDolbyDDPlus`.
- **Descriptor:** for E-AC-3 it is just subtype, channels, sample rate and bitrate (`AudioRouter`).
- **PCM fallback:** `PcmDecoder` finds decoders by codec **id**, not name (DTS's decoder is `dca`), and outputs interleaved float
  with a WAVE channel mask (`ChannelMasks`).
- **TrueHD Atmos** always goes through FFmpeg, so it plays its bed only. That is why the ranking prefers E-AC-3 Atmos when the
  decoder is present (below). A TrueHD track counts as Atmos when FFmpeg reports its Atmos profile (`AV_PROFILE_TRUEHD_ATMOS`, 30)
  or the title says "Atmos"; the labels and the stats follow (`TrackCatalog`). E-AC-3 Atmos is read from FFmpeg's E-AC-3 profile
  the same way. ADTS AAC is told from raw AAC by the 0xFFF sync word of its first packet (a bounded peek at open), not by empty
  extradata.

## 5. Resilience: never freeze

```mermaid
stateDiagram-v2
  [*] --> Streaming
  Streaming --> Retrying: stall 8 s, reset, refused, 404, 5xx
  Retrying --> Streaming: bytes flow again
  Retrying --> Retrying: backoff 0.5, 1, 2, 4, then 4 s
  Retrying --> Failed: 90 s of continuous failure
  Streaming --> Failed: 416 on the first request, or another 4xx
  Streaming --> [*]: 416 past an unknown total is the end of file
  Failed --> [*]: error card with Retry
```

| Rule | Value | Where |
|---|---|---|
| Stall timeout (no bytes) | 8 s, then reissue the range from the same offset | `ResilienceOptions`, `ResilientHttpSource` |
| Backoff | 0.5 / 1 / 2 / 4 s, then 4 s repeating | `ResilienceOptions.BackoffFor` |
| Read-ahead | 64 MB ahead of the demuxer; a seek outside the window drops it | `ReadAheadSource` |
| Give up | after 90 s of failed retries | `ResilientHttpSource` |
| Retried | stalls, connection errors, HTTP 404 and 5xx | `ResilientHttpSource` |
| Fatal at once | HTTP 416 and other 4xx, except the end of an unknown-length resource (below) | `ResilientHttpSource` |
| End of file | A 416 on a later request, past the end of a resource whose total is unknown (`206 bytes a-b/*`) | `ResilientHttpSource` |
| Pump overflow | 64 MiB, soft extension to 256 MiB only in the exact stall state | `PacketPump` |

A server that answers `206 bytes a-b/*` never says how long the file is, so a short answer is not the end. The end shows as an empty 206 or as a
416 on the next range. Past the end of a resource whose total is unknown, a 416 on a continuation request means end of file. A 416
on the first request, or within a known total, stays fatal. (An M6 deviation from the playback design; see
[m6-local-files.md](design/m6-local-files.md), "Decisions during the build".)

### The 1 s buffering rule

The "Buffering…" line (`PlaybackStatus`) shows after **1 s of real starvation**: a sample request, or a seek's Starting deferral,
waiting on the pump (or Media Foundation reporting buffering), while not paused. **Network retries alone never show it**: the
read-ahead keeps the picture going through an outage. A failed source ends starvation and shows the error card instead.

**A held Play is not a pause** (`PlayIntent`, kept by both `PlaybackStatus` and `ScreenModel`). Media Foundation holds a Play while
a start is open (a seek's Starting deferral waiting on the network; Media Foundation re-seeks on its own, too) and keeps reporting
Paused. It applies the last Play or Pause once the start lands (Buffering, Paused, then Playing). So a Play asked for, by the
user's toggle, Windows' media keys (through `MediaControls`, section 10) or the app's own start (first open, Retry, resume, Watch
again), counts as playing until the player reports Playing: no paused card, the 1 s rule counts, and the next toggle pauses. The
app never re-issues Play.

```mermaid
sequenceDiagram
  participant U as User
  participant S as Screen (PlayIntent)
  participant MF as Media Foundation
  participant M as MarqueeSource
  MF->>M: Starting(position): a re-seek; the pump waits on the stalled network
  U->>MF: Pause
  MF-->>S: Paused → paused card
  U->>S: Play (pending)
  S-->>U: no card; "Buffering…" after 1 s
  U->>MF: Play (held: the start is open)
  M-->>MF: data arrives, the start lands
  MF-->>S: Buffering, Paused, Playing (the pending Play ends here)
```

**The opening line** (after M6 acceptance) is not the buffering line, but it shows in its place and look. While an item opens
(the first launch, a replacement, a Retry's reopen) nothing plays yet, so a stall is the whole story. After 1 s without the item
opening, the line reads "Opening…". Once the source reports a stall during that open, it reads "Waiting for the stream…". It
goes at MediaOpened, or when a card replaces it (the error card at the give-up). The stall reaches the window during the
open itself, before any pipeline exists:

```mermaid
sequenceDiagram
  participant W as MainWindow (UI thread)
  participant SM as ScreenModel
  participant MP as MediaPipeline.Open (worker)
  participant H as ResilientHttpSource
  W->>SM: OpenStarted() (the 1 s timer starts)
  W->>MP: Open(..., sourceState handler)
  MP->>H: created; StateChanged subscribed before the first read
  SM-->>W: after 1 s: "Opening…"
  H-->>W: Retrying (the probe's first bytes stalled 8 s), queued to the UI thread
  W->>SM: OpenStalled() (only if this open is still the latest)
  SM-->>W: "Waiting for the stream…"
  W->>SM: Opened() at MediaOpened: the line goes
```

While the Retry card shows "Reconnecting…", the card is the wait's line and the opening line never shows under it. When the card
goes (the new pipeline attached) before the item opens, the opening line's 1 s starts again; a stall seen during the reopen
still reads "Waiting for the stream…".

All of these clocks (stall timeout, backoff, give-up, the 1 s rule, the opening line's 1 s) take an injected `TimeProvider`.

## 6. Seeking

```mermaid
sequenceDiagram
  participant U as Keys or bar
  participant SC as SkipCoalescer
  participant MF as Media Foundation
  participant MS as MarqueeSource
  participant P as PacketPump
  U->>SC: Press(-5 s) or Scrub(target)
  SC-->>U: position to set now (or queued)
  U->>MF: Position = target
  MF->>MS: Starting(target)
  MS->>P: SeekAsync(target + StartPosition)
  P-->>MS: actual start (keyframe)
  MS-->>MF: SetActualStartPosition, SeekLanded
  MS-->>SC: OnLanded: set the queued target, if any
```

- **Generations.** Every seek bumps the pump's generation. Each queued sample carries its generation, checked right before serving,
  so a sample from before a seek is never served after it.
- **Keyframe start.** `MediaDemuxer.Seek` goes backward to a keyframe. `SeekGate` drops video until the first keyframe, which is the
  reported start. Audio that ends before it is dropped. PCM that straddles it is trimmed; compressed audio is kept whole.
- **0-based timeline.** Media Foundation sees times shifted by `-StartPosition` (MPEG-TS files often start well after 0). The pump,
  demuxer and tests use raw stream times.
- **First start.** A first Starting at 0 reports the start without seeking. That also spares a network Matroska file the Cues fetch.
- **Skip coalescer.** ← goes back 5 s, → forward 10 s. At most one seek is in flight and one queued behind it, so a held key can't
  pile up seeks behind a stall. A scrub is an absolute target that replaces a queued skip.
- **Retargeting.** A scrub while a seek is still waiting for its start moves that seek (`MarqueeSource.TryRetargetSeek` →
  `PacketPump.TryRetarget`). Only the pending-seek slot changes, under the same lock and interrupt protocol, and the pump lands once,
  on the newest target.
- **Matroska first-seek guard.** Matroska's Cues usually sit at the end of the file, and FFmpeg reads them on the first seek
  (`MediaDemuxer.LoadsIndexOnFirstSeek`). Interrupting that read could lose the index, so a retarget is refused until it is loaded;
  the scrub stays queued instead.
- **Failed seek.** If a seek's demuxer call fails (not an interrupt), the pump logs it and does a resume seek to the old position,
  once. If that resume seek fails too, the pump ends with `SourceFailed` and the error card shows.
- **MPEG-TS landing probe.** MPEG-TS has no keyframe index: FFmpeg's seek finds a byte position by timestamp, so the first
  keyframe after it can be past the target. With an active video stream, `MediaDemuxer.Seek` reads ahead while the video decodes
  at or before the target and lands on the last keyframe at or before it. A pass that meets none drops what it read and seeks
  again from earlier (2 s, then doubling, down to the media's start; at most 6 passes and about 64 MiB a pass).
  The accepted pass's packets are replayed first, like the AAC peek's, its video from the landing keyframe. An interrupted probe read behaves like an interrupted seek.
  Other containers and audio-only TS take FFmpeg's seek alone. Flowchart: `docs/design/fix-0.8.1.md`, F1.

## 7. Tracks and subtitles

### Picking the audio (`TrackRanking.RankAudio`)

Tracks are ordered, never removed (the panel still lists all of them). The first rule that separates two tracks wins:

| # | Rule |
|---|---|
| 1 | In your language (the Windows display language, compared on ISO 639: `en` = `eng`). Untagged tracks are neutral |
| 2 | Not commentary or audio description (by flag, or "commentary", "description", "AD" in the title) |
| 3 | Plays with objects (E-AC-3 Atmos **and** Dolby's decoder present), then Atmos, then more channels, then higher bitrate |
| 4 | The default-flagged track |
| 5 | The lowest stream index |

If the top track's decoder won't open, the next one is tried.

### The subtitle rule (`TrackRanking.PickSubtitle`)

```mermaid
flowchart TD
  A{"Is the chosen audio in your language? (untagged counts as yes)"}
  A -- yes --> B["Off, except a forced track in your language"]
  A -- no --> C{"A text track in your language?"}
  C -- yes --> D["On: regular before SDH, never a forced-only track"]
  C -- no --> E["Off"]
```

Forced and SDH come from the flags or from the title ("forced", "SDH", "CC", "hearing impaired"). Subtitles follow the audio
(the rule re-runs on each audio switch) until you pick one yourself; then your pick sticks (`TrackSelection`).

### Switching audio (re-seek in place)

Every playable audio track gets its own descriptor at open, so Windows lists them as `AudioTracks`. Only the selected one is a live
lane.

```mermaid
sequenceDiagram
  participant App as MainWindow
  participant MF as Media Foundation
  participant MS as MarqueeSource
  participant P as PacketPump
  App->>MF: AudioTracks.SelectedIndex = new track
  MF->>MS: Starting #1 (an ordinary seek in place)
  MF->>MS: SwitchStreamsRequested
  MS->>MS: record the track for the next seek
  MF->>MS: Starting #2
  MS->>P: SeekAsync, with the new lane bound to it
  P->>P: swap the lane, SetActiveStreams, demuxer seek
  MS-->>App: AudioSwitched
```

The picture jumps back to the last keyframe, then plays on in the new language. Dolby Vision stays on, because Windows keeps the same
media source. While paused, Media Foundation holds the switch until Play.

### Subtitles

- All text subtitle streams stay active in the demuxer (SubRip, ASS/SSA, WebVTT, `mov_text`, plain text), and so do the picture
  tracks (PGS, VobSub): they are listed, picked and cued like text tracks, but drawn as images. See section 13. Any other subtitle
  codec (DVB, teletext) is only counted, and the panel shows a muted "Some subtitle formats aren't supported" row.
- `SubtitleDecoder` decodes them on the pump thread; `SubtitleText` strips styling to plain text.
- Each cue goes to a `TimedMetadataTrack` in app-presented mode, so Windows handles the timing (seeks, pauses).
- `CueRouter` (UI thread) decides what's on screen: the presented track's active cues, oldest first, at most two lines, never a cue
  cut in half. Switching subtitles is just `CueRouter.Show`, with no seek. For a picture track it names the one **event** on
  screen instead of text lines.

- **Subtitle files** next to a local video join the same list; see section 10.

### The panel

`T` (or the language chip, or the bar's button) opens a sheet on the right: AUDIO rows, then SUBTITLES with Off. The current choice
is ticked (`PanelModel`). Audio rows are disabled while a switch or a skip seek is in flight.

## 8. The screen

`ScreenModel` takes the inputs (player state, buffering line, the opening phase, errors, end, pointer, panel) and the clock, and
says what is on screen. The views only draw it.

```mermaid
stateDiagram-v2
  [*] --> Opening
  Opening --> Playing: MediaOpened
  Opening --> Error: gave up
  Playing --> Paused: Space or click
  Paused --> Playing: Space or click
  Playing --> Buffering: 1 s of real starvation
  Buffering --> Playing: samples flow
  Playing --> Finished: MediaEnded
  Paused --> Finished: MediaEnded
  Finished --> Playing: Watch again
  Playing --> Error: source failed or player failed
  Buffering --> Error: gave up after 90 s
  Error --> Reconnecting: Retry
  Reconnecting --> Playing: new media attached
  Reconnecting --> Error: Retry failed
```

**Precedence:** Error > Finished > Paused > buffering line (or, in its place, the opening line; section 5). At most one card
shows. The panel sits above everything.

The root's z-order is the video, the dims, `OverlayLayer` (every overlay, each with its own z-index, moved together by OLED care's
orbit), then OLED care's black cover (section 16).

| Element | Behaviour |
|---|---|
| Bottom bar | Shows on pointer move; fades after 2 s still. Stays while paused, while the pointer is over it, or the panel is open. Hidden on the Finished and Error cards |
| Bar contents | Progress line (thickens on hover, click or drag to seek, seeks on release), current time, panel button, remaining time (click for total) |
| Bar before the length is known | Always whole: the full track with no fill, the current time (`0:00` while an item opens) and `--:--` on the right. Until the length is known (an item opening, or a stream with no known length) the track and `--:--` are inert: no hover highlight, no scrub, no toggle, and a click or double-click on them is swallowed (never the picture's pause or full screen) |
| Cursor | Hides after 2 s still; always shown with a card or the panel |
| Paused card | Dims the frame to about 45%; "PAUSED" plus chips: DOLBY VISION / HDR10 / HLG, ATMOS / 7.1 / 5.1 / STEREO, language and "· CC" (`CardModel`) |
| Finished card | "Finished" with Watch again (a seek to 0, then Play) and Close. When the next episode is in the same folder: an "Up next: S1 · E5" line and **Play next** first (section 10) |
| Error card | One friendly line (`ErrorMessages`, never an exception name) with Retry and Close |
| Notice line | A short line such as "Audio · English · Dolby Atmos" or "Volume 60%"; fades after 1.5 s; a new one replaces it |
| Player errors | Delayed 1 s, so the source's clearer error can replace them |

### Keys

| Key | Action |
|---|---|
| Space, or a click on the picture | Pause / play. Space only, on the cards: Retry on the error card; on the Finished card, its primary (Play next when offered, else Watch again) |
| ← / → | Back 5 s / forward 10 s |
| F, or double-click | Full screen on / off |
| Esc | Closes the panel, else leaves full screen |
| T | Audio & subtitles panel |
| A | Next audio track |
| S | Next subtitle track, then Off |
| C | Subtitles on / off |
| M | Mute |
| ↑ / ↓ | Volume ±5% (a cubic curve, as mpv does), or move in the open panel |
| Enter | Pick in the panel; Retry on the error card; Play next (when offered) or Watch again on the Finished card |
| Ctrl+O | Windows' file picker, at any time |
| I | Stats for nerds on / off |
| Right-click, Shift+F10, Menu key | The right-click menu (section 12) |
| Home | Undo a resume (back to 0) |

### Retry

```mermaid
sequenceDiagram
  participant U as User
  participant W as MainWindow
  participant RP as RetryPoint
  participant MP as MediaPipeline
  U->>W: Retry
  W->>W: error card shows Reconnecting, Retry disabled
  W->>RP: Take(): where it failed, or the seek target in flight
  W->>MP: dispose the old pipeline
  W->>MP: Open a new one, with the same track choice by stream index
  MP-->>W: attached, play from the start point
```

Retry rebuilds only what is below the player: the `MarqueeSource`, its `MediaStreamSource` and the `MediaPlaybackItem`. The
`MediaPlayer`, the window and the auto-HDR session stay, so Windows HDR is never toggled again. There is no cap on retries.

## 9. Launch and identity

How Marquee gets found, knows what it is playing, remembers where you stopped, and ships. The design is
[m5-launch-identity.md](design/m5-launch-identity.md).

### From "Play" to the screen

```mermaid
sequenceDiagram
  participant St as Stremio
  participant W as Windows
  participant M2 as Marquee (new launch)
  participant M1 as Marquee (the one that plays)
  participant C as Cinemeta
  St->>W: opens playlist.m3u
  W->>M2: Marquee.exe "...\playlist.m3u" (the .m3u default)
  M2->>M2: Release only: write the HKCU entries if missing or dangling
  alt another Marquee holds the instance key
    M2->>M1: redirect the activation (AppInstance)
    M2-->>W: exit
    M1->>M1: save the resume point, replace the item
  else first instance
    M2->>M2: open the stream
  end
  Note over M2,M1: whichever process plays continues (M2 itself when it was the first instance)
  M1->>St: GET stats.json (streamName only)
  M1->>C: search, then meta (cached, off the UI thread)
  C-->>M1: title, episode, synopsis
  M1->>M1: fill the cards, apply resume
```

- **Registration** (`Registration`, `RegistrationEntries` in `Core/Launch`): per user only (HKCU). The `.m3u` / `.m3u8` ProgId
  (`Marquee.m3u`) and, since M6, a second ProgId `Marquee.video` ("Marquee video") for `.mkv .mp4 .m4v .mov .webm .ts .m2ts .avi`, with Open
  with entries, Capabilities, a Default apps entry, an App Paths entry and an Applications entry. The rows are data behind
  `IRegistryWriter`, so tests use a fake registry. A **Release** launch writes them only when they are missing or point at an exe
  that no longer exists; it never takes over a valid registration, and never touches `UserChoice` or `UserChoiceLatest`. `--register` takes them over for
  this exe and exits; `--unregister` restores a pending HDR record first, then removes the entries only if they point at this exe.
  Debug builds and check modes never register.
- **Single instance** (`SingleInstance` in the app): a custom `Main` asks `AppInstance` for the key `Marquee` (Release) or
  `Marquee-Dev` (Debug), so a dev build and the installed player never swallow each other's launches. A second launch redirects
  to the running one and exits. The running one saves the resume point and opens the new source in a fresh `MediaPipeline` under
  the same player (the Retry path); a ready (idle) Marquee takes the first-open path instead. A launch with no source only
  brings the window forward. Check modes, `--register` and `--unregister` never redirect.
- **The `--` contract:** `Marquee.exe -- <http(s) url>` always means "play this"; everything after `--` is the source. The exe
  name and this form don't change meaning, so a future native Stremio option can rely on them.
- **No source:** the ready screen ("Play something in Stremio, or drop a video here") with small "Open file" and "Setup" links. The **first-run
  card** sits on top of it until Marquee is the user's `.m3u` default (read from `UserChoiceLatest`, then `UserChoice`) or the card is dismissed (dismissal is per version, so it can return after an update until Marquee is the default). It holds
  the two setup steps and the auto-HDR consent toggle; the choice is saved at once in `FirstRunStore`. Only one card shows at a
  time.
- **App data:** `AppPaths` owns every path (logs, resume store, Cinemeta cache, HDR restore record, first-run state). Today
  they all sit under `%LOCALAPPDATA%\Marquee\`; a packaged build later answers from `ApplicationData`.

### What is playing: the title chain

```mermaid
flowchart LR
  F["Stremio local server URL"] -->|"stats.json: streamName only"| N["File name"]
  U["URL's last path segment"] --> N
  CD["Content-Disposition"] --> N
  MK["Container title (MKV)"] --> N
  N --> R["ReleaseName.Parse: title, year, SxxEyy"]
  R --> CM["CinemetaClient: search, then meta"]
  CM -->|"equal title, year within 1"| T["Cards: title, episode, synopsis"]
  CM -->|"no confident match"| X["Cards: cleaned file name"]
  CM --- CA[("Cache: 30 days per answer, 1 hour per failure")]
```

`TitleChain` takes the first step that answers. It runs off the UI thread once the media opens, and the cards fill in when it
answers; **playback never waits for it**. Every timed rule takes a `TimeProvider` and HTTP goes through an injected handler, so
the tests drive it with a fake clock and a fake server. Nothing is read from Stremio's local server except `streamName`.

### Resume

```mermaid
flowchart LR
  K["Key: file name + length<br/>(stats.json or URL segment)"] --> S[("ResumeStore<br/>500 most recent")]
  S --> P{"saved position > 30 s<br/>and < 95 % of duration?"}
  P -->|"yes, identity known at open"| O["Open straight at the saved point"]
  P -->|"identity late, within 30 s"| J["Start at 0, jump once"]
  P -->|"no"| Z["Start at 0"]
  O --> N["Notice: Resumed from 0:42:10 · Home to start over (3 s)"]
  J --> N
  N --> H["Home undoes it, until the next other seek or 60 s"]
```

`ResumeTracker` saves on pause, on close, on replacement by a new launch, and every 30 s while playing; reaching the end clears
the entry. An end after a source failure is not an end: at the 90 s give-up Media Foundation can raise `MediaEnded` with the position at the
duration, so `PlaybackStatus.OnMediaEnded` reports it as not real (no Finished card, no clear), and `ResumeTracker.OnSourceFailed` (called at the first failure signal, `SourceState.Failed`, before the streams end; only `OnRetry` unfreezes it) saves the last
good point and stops saving until playback runs again after a Retry. All of it runs on the injected `TimeProvider`. There is deliberately no URL-only key, so one file never ends up with
two entries.

### Release

One pushed tag releases on every surface, and only when every check passes. The notes are the tag's message. Design:
[auto-release.md](design/auto-release.md).

```mermaid
flowchart TD
  T["git push origin vX.Y.Z<br/>(annotated tag)"] --> G["test: 0 failed, 0 skipped"]
  T --> N["notes: the tag's message, checked early"]
  G --> P["package: zip, installer, install check, SHA256SUMS"]
  G --> M["msix: Store upload, Test-Package.ps1"]
  P --> R["release: read the tag's notes,<br/>publish the GitHub Release<br/>(Latest if the highest version)"]
  M --> R
  N --> R
  R -.-> ST["store (off: upload by hand)<br/>submit, set What's new"]
  R --> W["winget: PR to winget-pkgs"]
  R --> U["GitHub copies' update check<br/>offers it within a day"]
  ST --> C["Store certification"]
```

Each publishing job runs only on a tag push, never on a manual run or a pull request, and each surface has its own concurrency group.
`winget` is off until its repo variables are set. `store` is off in the workflow itself for now (`if: false`): the owner uploads the
`.msixupload` artifact by hand ([auto-release.md](design/auto-release.md), the note at the top). See [CONTRIBUTING.md](../CONTRIBUTING.md) for the setup.

The version comes from the tag. The installer is per user (no administrator), runs `Marquee.exe --register` after copying files and
`--unregister` before removing them, and keeps `%LOCALAPPDATA%\Marquee` (resume, cache, logs). Hosted Windows runners have no HEVC or
Dolby codecs and no audio device, so tests that play media through Media Foundation carry `Category=Playback` and run locally
before a tag instead (see "Releasing" in [CONTRIBUTING.md](../CONTRIBUTING.md)).

A `v*` tag (or a manual run) also starts the `msix` job, which builds the Store upload as a workflow artifact and never touches the Release. See
"Packaged (Store)" below.

### Packaged (Store)

The Store copy is the same project with one build switch (`-p:MarqueePackaging=Msix`), built into an MSIX. It runs the same
binaries (proved byte-identical: `Marquee.dll` and `Marquee.Core.dll`), and the differences are decided at run time from
`PackageIdentity.HasIdentity()`, read once in `Program.Main` and passed down as a `packaged` flag. Core stays free of WinRT and
testable without a package. [The design](design/m11-store-msix.md) is the authority.

**Where the data goes.** `Main` asks the package for its folder before anything touches a path. The resolver
(`AppPaths.ResolvePackageFolder`) never falls back to the shared GitHub folder.

```mermaid
flowchart TD
  S["Marquee starts"] --> P{"PackageIdentity.HasIdentity()"}
  P -->|"no (zip, Inno)"| U["%LOCALAPPDATA%\Marquee\<br/>logs, resume, settings, first-run,<br/>Cinemeta cache, hdr-restore, update*"]
  P -->|"yes (Store)"| L["ApplicationData.Current.LocalFolder<br/>= %LOCALAPPDATA%\Packages\&lt;family&gt;\LocalState\<br/>the same files, the same names"]
  U --> D1{"Debug?"}
  L --> D2{"Debug?"}
  D1 -->|"yes"| DV1["M10's dev variants<br/>(marquee-dev logs, settings-dev.json, …)"]
  D2 -->|"yes"| DV2["the same dev variants,<br/>under LocalState"]
  L --> X["deleted on uninstall"]
```

If `LocalFolder` throws, the folder comes from the family name (`Packages\<family>\LocalState`), and if that fails too, from a private
temp folder. Each case logs one `paths:` line (the last two as warnings). The packaged build never reads or writes
`%LOCALAPPDATA%\Marquee`, so a GitHub copy on the same PC keeps its data. The HDR record works as before: a crash that leaves HDR
on is restored at the next Store launch. An MSIX uninstall runs no code, so an uninstall after such a crash leaves HDR on (README
says so).

**The Stremio hand-off.** The manifest declares `.m3u` and the video types, so Windows' file association activates the package
instead of a registry entry written at launch.

```mermaid
sequenceDiagram
  participant St as Stremio
  participant W as Windows (shell)
  participant M2 as Marquee (Store, new launch)
  participant M1 as Marquee (Store, running)
  St->>W: cmd /C start playlist.m3u
  W->>W: .m3u UserChoice → AppX ProgId (manifest association)
  W->>M2: activate the package: Marquee.exe "…\playlist.m3u"<br/>(File activation, path in argv via Parameters)
  M2->>M2: identity → LocalState paths, key "Marquee-Store", no registration
  alt args has no source
    M2->>M2: GetActivatedEventArgs(): File → Files[0], after "--"
  end
  alt Marquee-Store is running
    M2->>M1: RedirectActivationToAsync (File or Launch)
    M2-->>W: exit
    M1->>M1: SingleInstance.Read → save resume, replace the item
  else first instance
    M2->>M2: LaunchArgs.Parse → first http(s) entry → open
  end
```

The "no source in args" step is `FirstLaunch.HasSource(args)`, and the fallback is `FirstLaunch.Argv(args, kind, files)`, which
turns a File activation into `-- <path>` through `ActivationArgs.FromFile`, the same conversion `SingleInstance.Read` uses for a warm
launch. A Launch activation with no arguments (the Start menu) still opens the ready screen.

**What differs when packaged.** Each decision is a Core function where it can be (unit-tested), and the App only passes the flag. The rows that name an App symbol say so.

| Area | GitHub build | Store build | Core function |
|---|---|---|---|
| Data folder | `%LOCALAPPDATA%\Marquee` | `LocalState` | `AppPaths.ResolvePackageFolder`, `AppPaths.ResolveRoot`, `AppPaths.ForCurrentUser(dev, packageFolder)` |
| HKCU registration (on launch, `--register`) | Written (Release) | Nothing | `Registration` (the `packaged` flag) |
| `.m3u` default check (the card's step 2) | UserChoice ProgId is `Marquee.m3u` or `Applications\Marquee.exe` | The UserChoice ProgId's `Application\AppUserModelID` equals this app's AUMID; with no AUMID, never the default | `Registration.IsM3uDefault(ownAumid)`, `PackageIdentity.Aumid(family)` |
| "Open Default apps" | `ms-settings:defaultapps?registeredAppUser=Marquee` | `ms-settings:defaultapps?registeredAUMID=<AUMID>`, or plain `ms-settings:defaultapps` with no AUMID | `DefaultAppsLink.For(packaged, aumid)` |
| Auto-HDR, the first-run card on a local-file launch | M5 ruling 5, M6 | The same (owner decision 4): no Store-only gate | `HdrSession`, `FirstRunStore`, `FirstRun.ShouldShow` (unchanged) |
| Single-instance key | `Marquee` / `Marquee-Dev` | `Marquee-Store` / `Marquee-Store-Dev` | `InstanceKeys.For(debug, packaged)` |
| First launch's source | `args` | `args`, else the File activation's path | `FirstLaunch.HasSource`, `FirstLaunch.Argv`, `ActivationArgs.FromFile` |
| Relaunch for a source that arrived while closing | `Process.Start(Environment.ProcessPath, "--", source)` | The same, unchanged. Whether a child started from the package's exe path keeps identity is unverified (owner check 5) | `SingleInstance.Relaunch` (App) |
| Update check | M10 (installed or portable) | Off, with no UI and no files | `UpdateServices.Create(paths, packaged, …)`, `UpdateGate` (logs `update: off (packaged)`); see [section 15](#15-the-update-check-m10) |
| Update row on the first-run card | M10 | **Hidden, with no Store card** (decision 4) | `FirstRunCard` |
| Start line, Copy debug info | `marquee X.Y.Z, args: …` | `marquee X.Y.Z (store), args: …`, and `X.Y.Z Store` in the debug text | `BuildLabel.StartLine`, `BuildLabel.Version` |

The update row is hidden, not replaced: the Store updates the copy, so M11 builds no card for it. A packaged build never checks
because the Store updates it, not because the data folder might be shared (it is `LocalState`, private to the package).

**How it is built.** One commit, one codebase. The default build never sees the switch.

```mermaid
flowchart LR
  subgraph SRC["One commit, one codebase"]
    CS["Marquee.App.csproj<br/>(MSIX group off by default)"]
    MF["Packaging/Package.appxmanifest<br/>placeholder identity"]
  end
  CS -->|"dotnet publish, no switch"| PUB["publish folder<br/>(unchanged)"]
  PUB --> ZIP["Marquee-X.Y.Z-win-x64.zip"]
  PUB --> INNO["Marquee-X.Y.Z-setup.exe"]
  ZIP --> GHR["GitHub Release<br/>+ SHA256SUMS"]
  INNO --> GHR
  MF --> SET["Set-Identity.ps1<br/>repo variables → filled copy in RUNNER_TEMP"]
  SET --> BLD
  CS -->|"-p:MarqueePackaging=Msix<br/>-p:MarqueeManifest=…"| BLD["single-project MSIX build<br/>self-contained WinAppSDK + .NET"]
  BLD --> UP["Marquee.App_X.Y.Z.0_x64.msixupload<br/>(unsigned)"]
  UP --> CHK["Test-Package.ps1:<br/>reads the package back, no install"]
  UP --> W["Invoke-Wack.ps1, CI only:<br/>self-signed copy, appcert<br/>(best effort)"]
  CHK --> ART["Workflow artifact, 30 days<br/>(never on the Release)"]
  W --> REP["WACK report artifact"]
  ART -->|"store job, on a tag"| PC["Partner Center submission<br/>(the Store signs it)"]
```

The `msix` job runs on `v*` tags and manual runs and needs `test`. `release` needs both `package` and `msix`, so an MSIX failure now stops the whole release, and the `store` job submits this upload. The identity (name, publisher) comes from repo variables and is never in the repo: with none set,
the job builds a placeholder package and names the artifact `…-placeholder-not-for-upload`. `Test-Package.ps1` pins what the Store
needs (the identity, the associations, the logos, `resources.pri`, the FFmpeg DLLs and licences, no `.lib`, `.pdb` or AI/ML runtime file) and installs
nothing. `Invoke-Wack.ps1` refuses to run outside CI. The listing text, certification notes and screenshot plan are in
`docs/store/`, and the privacy policy is `PRIVACY.md`.

## 10. Local files (M6)

How a video file gets in, how its subtitle files and next episode are found, how Windows' media keys are handled, and what the log
keeps. The design is [m6-local-files.md](design/m6-local-files.md).

### The open flow

Every way in ends at one **replace** path, the one a Stremio hand-off already used: it saves the playing item's resume point, keeps
or switches auto-HDR for the new item, and resets the title and the panel.

```mermaid
flowchart LR
  X["Explorer: double-click, Open with"] --> L["Launch, or a single-instance redirect"]
  D["Drop on the window"] --> R["Replace the current item"]
  O["Open file link, Ctrl+O"] --> R
  L --> R
  R --> C{"Local path?"}
  C -->|"missing, a folder, empty or unreadable"| E["Error card: Marquee can't open this file<br/>Close only, no Retry"]
  C -->|"readable, or an http(s) URL"| P["MediaPipeline.Open"]
  P --> S["Subtitle files: find, read, decode<br/>before the item is built"]
  P --> T["Title chain + Cinemeta<br/>off the open path"]
  P --> N["Next-episode scan of the folder<br/>off the open path"]
  S --> I["Playback item"]
  I --> Pl["Playing"]
  Pl -->|"MediaEnded"| F{"Next episode known?"}
  F -->|"yes"| FN["Finished: Play next, Watch again, Close"]
  F -->|"no"| FF["Finished: Watch again, Close"]
  FN -->|"Play next"| R
```

- A **drop** opens the first file with a video extension or `.m3u` / `.m3u8`; the rest are ignored. WinUI never delivers a drop the
  window refused, so an unsupported drag shows "Marquee can't open that file" as it enters, and the copy cursor shows only for a file
  Marquee can open.
- **`Ctrl+O` and Open file** use Windows' file picker, owned by the window. Playback keeps going under it. A second request waits for
  the open picker.
- A **playlist** plays its first playable entry: http(s), or local (absolute, relative to the playlist's folder, or a `file:` URI).
- A local path is checked first (`LocalSource.Check`), so a missing or unreadable file gets its own line instead of "Playback stopped
  unexpectedly" with a Retry that can't help.
- A launch that arrives while Marquee is closing is not lost: the closing instance starts a new Marquee with that source (through
  `ArgumentList`) once it has released the instance key.

### Subtitle files: the sidecar reader

```mermaid
flowchart LR
  V["Video path"] --> F["SidecarFiles.Find<br/>name, tags, caps"]
  F -->|"at most 20 files, 5 MB each"| R["SidecarReader: bytes to UTF-8<br/>(BOM, valid UTF-8, else the ANSI page)"]
  R --> D["Private FFmpeg demuxer + decoder<br/>from memory, formats srt, ass, webvtt"]
  D --> C["SubtitleCue list"]
  C --> TR["File tracks after the embedded ones<br/>label + ' · file'"]
  TR --> K["TrackRanking.PickSubtitle<br/>untagged file = your language"]
```

- `SidecarFiles.Find` matches `<base name>[.tag...].srt|ass|ssa|vtt` in the video's folder (top level, case-insensitive) and reads the
  tags: a language (code or English name), `forced`, `sdh` / `cc`, and `hi` (hearing impaired after a language, Hindi when it is the only
  language-like tag). Unknown tags stay in the label.
- `SidecarReader` never touches a playing source: its demuxer and decoder belong to the one read and are disposed with it, and it
  reads only through an in-memory `IByteSource`, with the format whitelist `srt,ass,webvtt`. A file that fails to read or parse is skipped
  and logged; it never fails the playback.
- All of it happens on the open path, before the playback item is built (tracks added later are not presented). The cues go to
  `TimedMetadataTrack`s like embedded ones. Cue times are used as they are on the 0-based timeline.
- **Auto-pick:** the M3 rule, with one change: a file with no language tag counts as your language. An embedded track wins a tie.
  One track failing to load (embedded or file) is left out of the catalog; it never fails the playback.

### Up next

`NextEpisode.Find` runs off the open path for a local file whose name parses as a series episode. It lists the video files in the same
folder (not subfolders; samples excluded), keeps those of the same show (the same normalised title, years agreeing), and picks the one
with the smallest (season, episode) after the current one. A gap still offers the later episode; two files claiming the same episode
offer none. The Finished card's "Up next" line takes the episode name from Cinemeta's series meta (`CinemetaClient` keeps the whole
season map; the cache format is version 2). If the scan has not finished, or the item is a Stremio stream, there is no Play next.

### Media keys and the media flyout

```mermaid
flowchart LR
  I["PlayIntent + the card"] --> M["MediaControlsModel.From<br/>status, enabled buttons"]
  M --> MC["MediaControls<br/>SystemMediaTransportControls for the window"]
  T["Title block"] --> MC
  MC -->|"Play / Pause"| I
  MC -->|"Next"| PN["Play next"]
```

`MediaPlayer.CommandManager` is off. `MediaControls` drives the window's `SystemMediaTransportControls` itself from the play intent
(`MediaControlsModel`, a pure mapping): **Playing** while the intent is Play, a held Play included; Paused for a Pause; Stopped on the
Finished and error cards; Closed with no item. Play and Pause go through the intent, so a held Play is never toggled off by a key that
Windows sent as Play. Next is enabled only while **Play next** is offered. Previous, fast-forward, rewind and seeking are off. The
flyout shows the cards' title ("Northbound" and "S1 · E3 · Episode name", or a film and its year) and a timeline updated on seeks and
on the bottom bar's tick. If the controls can't be created, the log says so and the keys do nothing; playback is unaffected.

### The session log

```mermaid
flowchart LR
  L["AppLog line"] --> D{"Detailed line?"}
  D -->|"yes, and no --log"| X["dropped"]
  D -->|"no, or --log"| M["LogMasker"]
  M --> W["SessionLog: marquee_date_time_pid.log<br/>open for the session, 10 MB cap"]
  S["Start of a playing instance"] --> RP["LogRotation: keep the newest 10"]
```

- **Who writes:** the Marquee that plays. A launch that redirects, and `--register` / `--unregister`, write a file only with `--log`;
  the running instance logs the redirect (`activation:` lines).
- **Files:** `marquee_yyyyMMdd_HHmmss_<pid>.log`, or `marquee-dev_...` for a Debug build, in `AppPaths`' logs folder. The session holds
  its file open (readable, not deletable), so rotation can't remove a live log. At start the playing instance deletes all but the
  newest 10 of its kind. A file stops at 10 MB, and its last line says so.
- **Two levels:** normal lines always (open, streams, HDR, state changes, seeks, retries, errors); detailed lines (per cue, per sample,
  repeated stall lines) only with `--log`.
- **The mask**, applied to every line: in an `http(s)` URL the query becomes `?...` and a path segment of at least 16 hex or 24 base64url
  characters becomes `<id>`; `%USERPROFILE%` becomes `~`; any other local path keeps only its file name (also in exception text);
  `DISPLAY#...` keeps its first segment. File names and titles stay.

## 11. Testing

| Practice | How |
|---|---|
| Test media | Generated at test time by the ffmpeg CLI (`Fixtures/SyntheticClips.cs`): tiny MKV, MP4 and TS clips with known keyframes, audio tracks and subtitles. No media is committed |
| ffmpeg | From env `MARQUEE_FFMPEG`, else PATH. A run only counts with **0 skipped** |
| Network faults | `FakeHttpHandler` stalls, drops and fails on demand; `StallableSource` holds a read until the test releases it |
| Time | Every timed rule takes a `TimeProvider`; tests drive it with `FakeTimeProvider` (`TestClock`) |
| Real Media Foundation | Some tests run a real `MediaPlayer` in frame-server mode and assert content and order only |
| Display | `FakeHdrDisplay`; tests never touch the real HDR setting |

**No timing-sensitive tests. This is a hard rule.** No sleeps to "let things settle", no elapsed-time asserts, no short timeouts as a
pass criterion. "Promptly" is proven causally: for example, a seek completes *while the source is still stalled*, because the stall
is never released. A wait has a generous hang guard (at least 30 s) that only exists to fail a hung test.

**Owner acceptance checks** cover what a machine can't judge: the Dolby Vision logo on the monitor, Atmos objects by ear (Dolby's JOC
test file: patterned noise means objects, flat static means bed only), overlay brightness over DV, and stall recovery against the real
Stremio server. See `.claude/skills/acceptance-checks` and the `docs/m*-acceptance.md` results.

## 12. The right-click menu and stats for nerds (M7)

### The stats flow

```mermaid
flowchart LR
  H["ResilientHttpSource<br/>BytesDelivered, RetryCount"] --> I
  R["ReadAheadSource<br/>BufferedBytes"] --> I
  P["PacketPump<br/>Snapshot"] --> I
  M["MarqueeSource<br/>Snapshot, DV codec string, DV layers dropped,<br/>compressed audio, subtitle codec"] --> I
  D["HdrSession<br/>SwitchedOn; the user's own HDR state,<br/>read off the UI thread per item"] --> I
  I["StatsInput<br/>one snapshot, once a second"] --> S["StatsModel<br/>rows, Speed and Buffer rings"]
  S --> V["StatsPanel<br/>top-right, z 25"]
  S --> C["Copy debug info<br/>rows + version + time, LogMasker"]
```

- **Probes** are thread-safe properties. They take an existing lock briefly, never read, and never block the pump or the byte source
  (it keeps its single consumer).
- **Once a second** the window's tick builds a `StatsInput` and gives it to `StatsModel`, which makes the rows (`Video`, `Frames`,
  `Dolby`, `Colour`, `Audio`, `Volume`, `Subtitles`, `Source`, `Speed`, `Read-ahead`, `Buffer`, `Position`). A value it can't know is
  `—`. `Speed` and `Buffer` keep their last 60 samples for the sparklines. Position counts every landed seek (`SeekLanded`).
- **Sparklines** (`Sparkline`): newest at the right, scaled to the ring's maximum; a flat series (spread ≤ 3 % of its maximum) at mid-height, all zero on the
  bottom; drawn over a faint full-width baseline, centred on the row's text.
- **Frames** shows the viewport only: Media Foundation doesn't report frame statistics to this player.
- **Colour** is the user's own Windows HDR state, recorded off the UI thread when each item's display is prepared. A change in
  Windows Settings mid-playback shows from the next item; until a prepare records it (or with no display target) it reads
  `Windows HDR —`. A stream presented as Dolby Vision whose transfer isn't PQ or HLG reads `Dolby Vision`, not `SDR`.
- **Audio** names the route: E-AC-3 Atmos sent compressed to Windows is `Atmos (JOC)`; decoded to PCM by FFmpeg it is
  `Atmos (JOC, bed only)` (the objects are lost). The route itself is `Dolby decoder` (E-AC-3 or AC-3 compressed to Dolby's
  decoder), `Windows decoder` (AAC or MP3 compressed to Windows' own) or `decoded to PCM` (FFmpeg).
- **Source** is `Stremio` (the local server), `Web` or `File`.
- **The panel** is dim text with no backing, at the top-right so it never prints over the Buffering or opening line, the notices or
  the cards (those use the top-left). While it shows, those (and the first-run card and the ready screen) keep 48 px left of its
  laid-out left edge: `StatsPanel.LeftEdge` → `MainWindow.KeepTextLeftOfStats` → `ScreenView.KeepTextLeftOf` and
  `ReadyScreen.KeepLeftOf` hold each text line (a `MaxWidth`; the first-run card's fixed-width rows, a wider right margin), and
  the card's title and the Finished line wrap to two lines. Chips, buttons and links are never held: on a narrow window they
  run under the panel but stay whole and clickable. Hidden, the limit is lifted. It sits at z 25: over the bottom bar, under the cards and the track panel. It doesn't pause,
  dim or take keys; only its `[×]` takes the pointer. `I`, the `[×]` and the menu toggle it, and it stays across items. On a
  narrow window it keeps to 47 % of the window's width (at least 300 px): a longer value ends in `…`. (47 %, not the first 45 %,
  so a 49-character row such as the Atmos `Audio` row fits a window about 1027 px wide.)
- **Copy debug info** copies the panel's rows plus the version and time, each line through `LogMasker.Mask`. It never includes the
  stream link. The notice says "Debug info copied".

### The menu

```mermaid
flowchart TD
  O["Right-click on the picture,<br/>Shift+F10, or the Menu key"] --> G{"Error or Finished card,<br/>or track panel open?"}
  G -->|yes| N["no menu"]
  G -->|no| K["ContextMenuModel builds the items<br/>from the current tracks and state"]
  K --> F["Flyout: Play/Pause, Audio, Subtitles,<br/>Open file, Full screen, Copy debug info,<br/>Stats for nerds"]
  F --> A["Pick runs the same path as the key<br/>(the play intent, the track switch, ...)"]
```

- **Order:** Play/Pause (Space) · Audio ▸ · Subtitles ▸ · Open file… (Ctrl+O) · Full screen (F) · Copy debug info · Stats for nerds (I),
  with separators after Play/Pause, after Subtitles and before Copy debug info.
- **Keys while it is open** go to the menu, not the player.
- **If the item changed** between opening the menu and picking, the pick is ignored (it is logged as `menu: ... ignored`).
- **Logs:** `menu: opened`, `menu: closed`, `menu: <action>` and `stats: shown` / `stats: hidden` lines. With `--log`, one
  `stats:` line per tick lists the rows.
- **Debug hook:** a Debug build with `MARQUEE_DEV_STATS=1` in the environment shows the panel at startup and copies the debug info
  once after the item opens. It is for unattended runs that can't press keys. It doesn't exist in a Release build.

## 13. Picture subtitles (M8)

PGS (Blu-ray) and VobSub (DVD) tracks are listed, picked and shown like text tracks, but Marquee draws the pictures. The rule is
**Marquee draws, Windows times**: each picture event becomes a cue with no pixels on the same app-presented track as text, so
Windows keeps handling seeks, pauses and replays. The pixels wait in a bounded store until the cue enters.

### The flow

```mermaid
flowchart LR
  subgraph Pump["pump thread"]
    PD["PictureSubtitleDecoder<br/>(FFmpeg, by codec id)"] --> EV["PictureEvent<br/>canvas, images, start, duration"]
    EV -->|"images, under the event's id"| ST[("ImageStore<br/>cap 64 MB")]
    EV -->|"cue: id, times, open-ended mark"| MS["MarqueeSource.RaiseCue"]
  end
  MS --> MF["app-presented TimedMetadataTrack<br/>(a cue with no pixels)"]
  subgraph UI["UI thread"]
    MF -->|"cue entered / exited"| CR["CueRouter<br/>which event is on screen"]
    CR -->|"ShownPicture: stream, event id"| PO["PictureOverlay"]
    ST -->|"TryGet(id)"| PO
    PO -->|"PicturePlacement.Place"| SC["images over the video"]
  end
  ST -.->|"ImagesArrived(id), late images"| PO
```

- **Decoding.** `PictureSubtitleDecoder` opens FFmpeg's `hdmv_pgs_subtitle` or `dvd_subtitle` decoder by codec **id**, with the
  stream's extradata (VobSub's palette lives there). A packet gives at most one `PictureEvent`: the start (shifted by
  `-StartPosition`), the duration if the stream has one (VobSub does; PGS doesn't), the **canvas** the images were authored for
  (often 1920×1080, even on a 4K video; 720×480 or 720×576 for DVD) and the images. An event with no images is a **clear**. Pixels
  stay as palette indices plus the palette; they are expanded to premultiplied BGRA only when drawn, and are never brightened.
- **Always decoded.** Like text tracks, every picture track is decoded all the time, so a switch to another picture track shows its
  next event at once.
- **Cues.** A picture cue (a clear too) is raised once per (track, start, event or clear). Its id is
  `{stream}:{startTicks}:{serial}:pic{id}` (`:clear{id}` for a clear), plus `:open` when the stream gave no duration (`CueId`). An
  open-ended event lasts until the next cue on its track, capped at **60 s** (`SubtitleCue.MaxOpenPictureDuration`; text keeps
  10 s). A cue that began before the start of the file is clamped to 0 in Core (`SubtitleCue.ClampToOrigin`); one that ended before
  it is never raised.
- **The router.** For a picture track, `CueRouter.EnterPicture` keeps the track's active picture cues. The **latest start wins**
  (Media Foundation can re-enter cues out of order after a seek), and on an equal start the **higher picture id** wins (ids follow
  read order). A picture replaces the previous one, never joins it, and a winning clear shows nothing. A seek's `ClearCurrent`
  blanks the screen; Media Foundation then re-enters the cues active at the landing.
- **A landing past what was read.** `SeekLanded` carries the read position: the latest subtitle packet time the pump handed to a
  decoder before the seek. When the landing is past it, a PGS event read before it may have its clear in the unread gap, so the
  router skips that landing's re-entries of open-ended events that start at or before it (logged as `picture: skipped event …`): a
  missed line until the next event, not a stale one. Clears, timed events and text are untouched. A skipped event with no picture
  cue added on its track between its start and that landing (the router notes every added picture cue) is a **suspect**: its end
  was never read, so it is skipped when a later seek's landing re-enters it too (`picture: skipped event … (its end was never
  read)`), until a cue in that span is added, say after a seek back reads the gap. It is never skipped when playback reaches it
  (it starts at or after the latest landing): what ends it is then on the track or read ahead of playback.

### The image store

```mermaid
flowchart TD
  P["Put(id, event)"] --> B{"event bigger than the cap?"}
  B -- yes --> N["not stored (logged)"]
  B -- no --> A["add it"]
  A --> C{"over 64 MB?"}
  C -- no --> D["raise ImagesArrived(id)"]
  C -- yes --> T1{"an event that has ended?"}
  T1 -- yes --> X1["drop the one that ended longest ago"]
  T1 -- no --> T2{"an event on a track that isn't presented?"}
  T2 -- yes --> X2["drop the one with the latest start"]
  T2 -- no --> X3["drop the presented track's latest start"]
  X1 --> C
  X2 --> C
  X3 --> C
```

- **Filled** on the pump thread, **read** on the UI thread, under the store's own lock. There is one store per opened item.
- **Indexed.** One byte per pixel plus the event's palette. A typical dialogue image is about 150 KB. Picture packets are decoded
  on the pump thread as it demuxes them, so the store holds only the events the pump has read ahead of playback: the cue lead,
  which is bounded by the shorter of the video and audio queues plus Media Foundation's 1 s `BufferTime` (about 1 s on TrueHD and
  about 5 to 7 s on E-AC-3 at 24 fps, measured in M9 with the `sync: cue lead` line; only TrueHD and E-AC-3 were measured, and AAC (about 6 s) is the spec's estimate). M8 said "about half a minute ahead";
  that was wrong (corrected in M9). So the cap holds every track's upcoming events with a wide margin, even with 20 picture tracks
  (an estimate from those sizes).
- **The playhead and the presented track** come from the App: the playhead on each picture cue entered and each landed seek, the
  presented track from `CueRouter.PresentedChanged`. "Ended" means the event's end (its duration, else the next start on its
  track, at most 60 s) is at or before the playhead. Dropping an event that is **ahead** of the playhead is logged. Under that
  pressure the cap wins over the instant switch.
- **Refill.** After a backward seek the pump reads the packet again. The cue is a duplicate (dropped), but the images go back into
  the store under the **original** id.
- **Late images.** If an event's cue enters before its images are back, `ImagesArrived` fires (on the pump thread, so the App only
  queues it to the UI thread). The event is drawn then, if it is still the router's picture and the overlay doesn't hold it.
- The cue history keeps cues (ids, times), never pixels, because cues are never removed from Windows' track during playback.

### Placement and the lift

```mermaid
flowchart TD
  H["host: the VideoHost area"] --> PR["picture rectangle P:<br/>the host letterboxed to the video's natural size"]
  PR --> Q{"canvas aspect within 1 % of<br/>the video's coded aspect?"}
  Q -- yes --> M1["per axis: x' = P.left + x * P.width / W<br/>y' = P.top + y * P.height / H"]
  Q -- no --> M2["one scale s = P.width / W,<br/>canvas centred vertically on P"]
  M1 --> IN["move each image inside the window, never clip"]
  M2 --> IN
  IN --> BAR{"bar showing?"}
  BAR -- no --> DRAW["draw"]
  BAR -- yes --> LIFT["images whose canvas top is in the lower half<br/>move up together by what the lowest needs<br/>to clear the bar's top"]
  LIFT --> DRAW
```

- `PicturePlacement` is pure maths (tested): `PictureRect`, then `Place(frame, canvas, images)`. A `PictureFrame` is the picture
  rectangle, the host size, the video's coded size and the bar's height (0 when hidden).
- **Different aspect** means a cropped encode (a 1920×1080 canvas on a 1920×800 video): images authored in the disc's black bars
  then land in the window's letterbox, as on the disc.
- **The lift** moves the lower-half images together by `lowest bottom - (host height - bar height)`, so stacked lines stay stacked.
  Images in the upper half (signs) stay. When the bar hides, they go back. The bar height is the bar as drawn
  (`ScreenView.BarShown`). The stats panel never moves pictures.
- **A VobSub event is one merged bitmap.** The encoder joins an event's rectangles, so a sign at the top and dialogue at the bottom
  arrive as one image. It is lifted only if its **top** is in the lower half; a merged bitmap that starts in the upper half is not
  lifted, and the bar can cover its lower line.
- **`PictureOverlay`** (UI thread) sits in `SubtitleOverlay`'s layer: a `Canvas`, not hit-testable, with one `Image` per bitmap (a
  `WriteableBitmap` of premultiplied BGRA, stretched to its rectangle). The images are made once per event; `Place` only moves and
  sizes them. With no frame (no video size yet) the event is held undrawn until one arrives.
- **Re-placed** on a resize, full screen, a monitor or scale change, a change of the video's natural size, and each time the bar
  shows or hides (`MainWindow.PlacePicture`).
- **Brightness.** The pixels are ordinary SDR content, like the subtitle line, so their white is at most SDR reference white over
  Dolby Vision. This is an owner check.

### Tracks and picking

- `TrackCatalog` lists `hdmv_pgs_subtitle` and `dvd_subtitle` as `SubtitleTrack`s with `IsPicture`. Every other subtitle codec is
  counted (`UnsupportedSubtitleCount`) and shown as the muted row. Labels follow M3, with no picture marker.
- Picking follows M3 unchanged. At an equal rank, a **text track comes before a picture track**.
- Retry and a single-instance replace restore a picture pick by stream index, as for embedded text tracks.
- The stats `Subtitles` row reads `PGS` or `VobSub`.

### In the log

- `subtitles: picture tracks=N` (Info, once per item).
- With `--log`, `picture:` lines: `shown event … at … s: n image(s) [rects] in host WxH, bar B`; `re-placed event …` (on a resize, and
  on each bar change as `for the bar (shown|hidden[, unmoved])`); `held event … (no video size yet)`;
  `images arrived for event …, drawn late`; `event … has no images in the store`; and `cleared (stream n)`. Rectangles are in host
  units. The store's own messages (`picture store: dropped event …`, `… not stored`) come through the `core:` lines.
- Debug builds only: `MARQUEE_DEV_PICTURES=1` in the environment runs a short script (the bar held, a seek back, a seek forward,
  one `S` press) and writes `dev pictures: <step>` lines, for runs that can't press keys. It is not a flag and not in a Release
  build.

### Not covered (see open items)

Picture subtitle **files** next to a video (`.sup`, `.idx` + `.sub`), DVB and teletext, OCR, and a forced-only view of a full track.

## 14. Sync offsets and chapters (M9)

M9 adds an audio offset and a subtitle offset, each adjustable during playback, and chapters (`docs/design/m9-sync-chapters.md`).

### The audio offset

The offset Δa moves **audio only**: a served audio sample's Media Foundation time is `stream time + Δa − StartPosition`. Positive
means the sound comes later, negative earlier. Video times, decode times, the RPU and the codec string never see it. A change is
never applied to a stream that is already playing. It is bound to the pump's **next generation**, and the app makes that
generation with one resync seek per burst of presses (spec A3).

```mermaid
sequenceDiagram
    participant U as UI thread (keys, menu, driver)
    participant D as SyncSettle (500 ms)
    participant C as SkipCoalescer
    participant MS as MarqueeSource
    participant P as PacketPump
    participant MF as Media Foundation

    U->>MS: SetAudioOffset(Δ) (each press)
    MS->>P: SetAudioOffset(Δ): wanted, under the pump lock
    Note over P: generation g still serves its own offset: nothing served changes
    U->>D: Changed()
    D-->>U: Settled (500 ms after the last press)
    U->>C: Resync(position − 0.5 s), only when idle
    C->>MF: Position = target
    MF->>MS: Starting(target)
    MS->>P: SeekToAsync → BeginSeek
    Note over P: one lock section: generation g+1, in effect = wanted
    P->>P: pump thread: snapshot (g+1, Δ), then Convert → Shift → SeekGate
    MS->>MF: samples of g+1: audio at stream time + Δ
    MS-->>U: log "sync: generation g+1: audio offset Δ ms in effect, …"
```

- **Binding.** `PacketPump` keeps the offset *wanted* (`SetAudioOffset`, any thread) and the one *in effect* for the current
  generation. `BeginSeek` copies wanted into in effect in the lock section that bumps the generation, so `SeekToAsync`,
  `TryRetarget` (a scrub moving a seek) and both Startings of an audio switch all bind it. A phantom recovery and a failed seek's
  resume keep their generation, so they keep its offset. Any seek binds a pending change, so a skip or a scrub applies it for free.
- **At open.** `MarqueeSource.Open(…, audioOffset)` gives the stored offset to the pump as both wanted and in effect, so generation 0
  serves it from the first sample with no seek.
- **No video, no offset.** Without a video lane there is nothing to sync against: the pump keeps 0 (`audio offset ignored: no video
  lane`, once), and `MarqueeSource.CanSyncAudio` is false, so `SetAudioOffset` returns false.

**The App side** (`MainWindow.Sync.cs`). J / K / Shift+J (and the menu's Audio ▸ sync items, and the driver) change the window's
wanted value, stage it on the source at once, show the notice and restart the 500 ms `SyncSettle`. The settle's step (on the UI
thread) saves the value to `settings.json` and arms `AudioResync`, which is checked then, at every landing or release, at an audio
switch's end and at every Play through the intent:

```mermaid
flowchart TD
  C["AudioResync.Check (armed)"] --> A{"video and audio?"}
  A -- no --> X1["disarm (no video)"]
  A -- yes --> W{"wanted == in effect?"}
  W -- yes --> X2["disarm: not needed<br/>(a seek or a switch bound it)"]
  W -- no --> S{"source can seek?"}
  S -- no --> X3["disarm: from the next item"]
  S -- yes --> F{"Finished card?"}
  F -- yes --> X4["disarm: the next seek applies it"]
  F -- no --> R{"settle running<br/>(or its UI step queued)?"}
  R -- yes --> K1["keep armed: the settle's step checks"]
  R -- no --> B{"a seek, a switch or<br/>a start in flight?"}
  B -- yes --> K2["keep armed: after the landing"]
  B -- no --> P{"paused (the play intent)?"}
  P -- yes --> K3["keep armed: held, issued on Play"]
  P -- no --> T{"a target 0.5 s away<br/>(back, or ahead under 0.5 s)?"}
  T -- no --> X5["disarm: the next seek applies it"]
  T -- yes --> I["SkipCoalescer.Resync(target):<br/>Position = target (not a user seek)"]
```

- **Phases** (`AudioSyncNow`, for the driver and the stats' Sync row): Settling, Applying (a seek, switch, start or the resync on
  its way), Held (paused), Settled (wanted is in effect), Pending (nothing will apply it before the next seek) and NotApplicable.
- **The stored value** is read once per launch, at the first open of any kind; Retry and a replace carry the window's value. A
  scripted run and a check mode read and write nothing and open at 0.
- **Flushes.** The close, a replace and a Retry flush the settle, disarm the resync and save a change not yet saved.

### The shift in the read loop

```mermaid
flowchart LR
  R["read packet"] --> A["SeekGate.Admit<br/>(packet time)"]
  A --> V["Arrived<br/>(lane's last time, demux position:<br/>packet time)"]
  V --> CV["Convert<br/>(compressed as is, or PCM)"]
  CV --> S{"audio lane<br/>and offset ≠ 0?"}
  S -- yes --> SH["Shift: time and decode time + Δ<br/>StreamTimestamp = the old time"]
  S -- no --> G
  SH --> G["SeekGate.Accept<br/>(cut and PCM trim on shifted times)"]
  G --> Q["Push to the lane's queue"]
  DR["Drain at the end (PCM)"] --> S
```

- The pump thread snapshots the offset with the generation at the top of its loop. A sample whose generation goes stale is dropped
  by `Push` anyway, and `ServeAsync`'s generation check means no sample of an old offset is ever served.
- Shifting **before** the gate keeps the gate's rules as they are, on shifted times. After a seek, audio that ends at or before the
  start is dropped, straddling PCM is trimmed to the start, and straddling compressed audio is kept whole. In stream time, the cut
  moves to `start − Δa`.
- The trim keeps `Timestamp − StreamTimestamp = Δa` (`TrimPcm` moves both).
- **The audio floor.** In a generation with Δa ≠ 0 (so with video), no audio is served below `StartPosition`, 0 on the
  timeline. Before any seek the gate would pass everything, so the open generation's audio is cut there: PCM straddling it is
  trimmed, and a compressed frame straddling it is **dropped**. After a seek to the very start, a straddling compressed frame that
  starts below it is dropped too, not kept whole. With Δa = 0 nothing changes.
- PCM drained at the end of the media gets the same shift, so its times don't go back.
- Packet times never move: a lane's last timestamp, the demux position, the phantom skip marks and the subtitle read position.
  `Snapshot` takes Δa off the audio lane's served time, so the stats' audio "ahead" figure stays in packet time.
- **The proof line.** After serving a generation's first audio sample, `MarqueeSource` logs `sync: generation <g>: audio offset <±ms>
  ms in effect, first audio sample stream <t> served <t> (start <t>)` when the offset isn't 0 or changed. All three times are on
  the 0-based timeline, and served minus stream is Δa, so an agent can prove the shift in either direction.

### The subtitle offset

Each subtitle track has its own offset Δs (ruling 14) and an **offset epoch**. A cue is placed on its Media Foundation track at
`content start + Δs`, clamped to the origin **after** the shift. Its id (`CueId`) keeps the **content** start, its serial and, once
the track has been re-timed, `:e<epoch>`. A changed Δs is applied by removing the track's cues and adding them again under the next
epoch (spec B2). The pieces are `CueRetimer` (Core, thread-safe), `CueRouter` (UI thread) and `SubtitleOffsetBook` (UI thread, the
wanted and applied values per track key).

```mermaid
flowchart LR
    K["G / H / menu / driver<br/>(shown track)"] --> B["SubtitleOffsetBook:<br/>the track's wanted Δs"]
    B --> T["SyncSettle 500 ms<br/>→ UI: every Unapplied key"]
    T --> BG["retimer.Begin(track, Δs)<br/>retimer lock, short:<br/>epoch e+1, Δs, snapshot of the raw cues<br/>(an older run on the track: superseded)"]
    BG --> RT["router.SetTrackTiming(track, e+1, Δs)<br/>→ ClearTrack: skip, landing, suspects kept<br/>stale-epoch Enter / Exit dropped from now on"]
    RT --> W["MTA worker: Step until false<br/>retimer lock per chunk of 32:<br/>Remove(old id), Add(start + Δs, clamp)"]
    P["pump thread, under _cueGate:<br/>retimer.Add(raw)"] --> PL["placed at the track's current Δs and epoch<br/>(not in a run's snapshot: never twice)"]
    W --> SH["Media Foundation enters the e+1 cues<br/>→ router shows them"]
    W --> S["book.MarkApplied; ResumeStore.SetSubtitleOffset<br/>(not in scripted runs)"]
```

- **Raw cues.** `CueRetimer.Add` records every cue in content time, including the ones a negative Δs drops (ended before 0), and
  re-times from these. So a cue dropped or clamped at Δs < 0 comes back at its real start when Δs moves back towards 0.
- **Locks.** The order is the source's `_cueGate`, then the retimer's lock. Every writer call (`AddCue`, `RemoveCue`) is made under
  the retimer's lock, so the pump's `Add` waits at most one chunk (at most 64 Media Foundation calls). `Close()` takes the lock: once
  it returns, no writer call is running or will start. `OffsetOf` and `EpochOf` never wait.
- **Runs.** A newer `Begin` on the same track supersedes an older run, which stops where it is; the newer run moves every cue once,
  including the ones the older run had moved. A run on another track is left alone. A switch never re-times.
- **Removal.** Task 1 found that removing a cue raises its `CueExited`, and that a cue removed before it enters may still enter once.
  The router drops both by epoch (an id that doesn't parse counts as epoch 0). `CueRetimer.RemoveOld` is true.
- **The router's clocks (spec B4).** Cue starts, landings and the read position are content time, so M8's arm, skip and suspect
  span don't change with Δs. Only a suspect's re-entry is on Media Foundation's clock: `start + Δs < latest landing`. Suspects are
  keyed by (track, picture id), which a re-time keeps.
- **Stored offsets.** The resume entry keeps a map of track key (`stream:<n>`, `file:<name>`) to ticks, non-zero values only.
  `Save` keeps it, and `Clear` keeps an entry with offsets at position 0, so finishing a film doesn't lose them.
- **The App side** (`MainWindow.Sync.cs`, `MediaPipeline`). G / H / Shift+G (and the menu's Subtitles ▸ sync items, and the
  driver) change the shown track's wanted value in the item's `SubtitleOffsetBook`; with subtitles off the notice reads "No
  subtitles". The same settle as the audio offset re-times every unapplied track of the pipeline (`MediaPipeline.Retime`, on a
  worker) and saves each change in the resume entry once its run is done, through a save permit that a newer press or a flush
  makes stale (`SubtitleSyncChanges`). At open the entry's offsets are loaded and re-timed before the player gets the item; a Retry
  carries the book; a late resume key merges the stored values under the session's changes. `SubtitleSyncBusy` (a change waiting
  for its settle step, or a re-time running) is what the driver waits on.

### Chapters

Chapters are read once, in the `MediaDemuxer` constructor on `Open`'s thread (the pump does not exist yet), from FFmpeg's
`AVFormatContext` chapter list: start and end in the chapter's time base, and the `title` tag. `MarqueeSource` cleans them with the
pure `ChapterList.From` (stream time minus `StartPosition`, clamped at 0; sorted; equal starts and chapters at or past a known
duration dropped; a missing or inverted end becomes the next start; a blank title becomes `Chapter N`) and exposes `Chapters`,
`FrameDuration` and the open note `chapters: 4 (first "Opening" at 0:00:00.000)` or `chapters: none`.

- **MP4.** FFmpeg exposes the QuickTime chapter track as one more stream, a data stream it has already set to discard-all at open.
  `StreamInfo.DiscardedAtOpen` carries that flag, and `TrackCatalog.From` skips such a stream, so it is never a subtitle track and is
  never un-discarded by `SetActiveStreams`. Its chapters can repeat (the track and a `chpl` box); `From` keeps the first of equal starts.
- **Matroska and the time domain.** Chapters and packets share one domain: a file whose packets start at 10 s has its chapters
  written 10 s late, and subtracting `StartPosition` puts both on the 0-based timeline.

A chapter jump is a scrub to the chapter's start, which lands on the keyframe at or before it. The `ChapterHint` (UI thread) keeps
`Current` on the chapter the user jumped to until the position has really reached it:

```mermaid
stateDiagram-v2
    [*] --> NoHint
    NoHint --> Hinted: Jumped(i, start, clampedTarget)
    Hinted --> Hinted: another jump (new i)
    Hinted --> Landed: OnLanded(target == clampedTarget)<br/>(a no-op jump starts here: F35)
    Hinted --> NoHint: Clear (another user seek, Home,<br/>a late resume jump, a new item, Retry)
    Landed --> NoHint: OnLanded with actual > start(i)
    Landed --> NoHint: OnPosition(session position > start(i)), strict
    Landed --> Hinted: another jump (new i)
    Landed --> NoHint: Clear
    note right of Hinted
      current = i. A landing with another target
      (a switch's seek, a resync) does not count;
      the position alone never clears it
    end note
```

- `Current` is the hint's index, else the last chapter whose start is at most `position + tolerance` (one frame, else 40 ms).
  `Next` is current + 1 (null on the last: the notice reads "Last chapter"); `Previous` is the current start when more than 3 s
  into it, else the chapter before (the first chapter's own start on the first).
- The own-landing test compares the landing's target with the jump's **clamped** target (`SeekClamp.Target`), so a chapter in the
  last second is landed by `duration - 1 s` and stays hinted while the position is below its start.
- **No-op guard.** `ChapterJump.IsNoOp` (a target within 0.5 s of the session position seeks nothing) applies through
  `ChapterJump.MayShortCircuit` only when the skip coalescer is idle and no start is pending (F4); otherwise the jump goes through
  `SeekTo`, which retargets or queues. A no-op jump sets the hint as already landed (F35), since no landing will come.
- **The App side** (`MainWindow.Chapters.cs`). PgUp / PgDn, the menu's Chapters ▸ (Previous, Next, one row per chapter) and the
  driver all go through `JumpChapter`, which carries out `ChapterJump.Decide`: ignored (logged once per reason per item), "Last
  chapter", a no-op, or `UserSeek` then `SeekTo` with the hint set for the exact clamped target. The bar draws a 2 px tick for each
  chapter after 0 once the item has opened, and the hovered chapter's title above the time. Chapters are hidden (no ticks, keys,
  menu or stats row) when the source can't seek or the duration is unknown.

### The driver and what is verified where

Debug builds run `MARQUEE_DEV_SCRIPT` steps through the same handlers as the keys and the menu (`MainWindow.DevScript.cs`; the
parser is `Core/Dev/DevScript.cs`). M9 adds three steps, and a `nowait` suffix (pre-flight F2):

```mermaid
flowchart LR
  AO["audio-offset earlier|later|reset|±ms"] --> AP["AudioSyncPress / AudioSyncSet (script)"]
  AP --> AW{"AudioSyncNow()"}
  AW -- "Settling, Applying" --> AP2["wait (next tick)"]
  AW -- Settled --> AD["'audio offset … ms in effect'"]
  AW -- Held --> AH["'… held (paused)'"]
  AW -- "Pending, NotApplicable" --> AN["'… not applied (why)'"]
  SO["subtitle-offset earlier|later|reset|±ms"] --> SP["SubtitleSyncPress / Set (script)"]
  SP --> SW{"SubtitleSyncBusy?"}
  SW -- yes --> SP2["wait (next tick)"]
  SW -- no --> SD["'subtitle offset … ms re-timed'"]
  CH["chapter next|prev|n"] --> CJ["JumpChapter (script)"]
  CJ -- Seeked --> CL["wait for the landing:<br/>'landed, position …'"]
  CJ -- "NoOp, LastChapter, Ignored" --> CN["'chapter: no seek (why)'"]
```

- **`nowait`** on `seek`, `skip`, `audio-offset` and `subtitle-offset` completes the step once issued or staged, and the next step
  starts in the same tick, so a burst and a change during a skip in flight can be scripted.
- **`state`** ends with `audio_offset=<±ms> audio_offset_in_effect=<±ms> subtitle_offset=<±ms|off> chapter=<n>/<count>|none`
  (always signed; `chapter=0/<count>` before the first chapter); **`stats`** prints the Sync and Chapter rows.

| What | Where it is verified |
|---|---|
| The shift on served samples (served − stream = Δa), the generation binding, the audio floor, the PCM trim | Core tests (`AudioOffsetPumpTests`, `AudioOffsetSourceTests`) and the `sync: generation` line in scripted runs |
| One resync per burst, held while paused, a change during a skip in flight, bound by a seek | `SyncSettleTests`, `AudioResyncTests`, `SkipCoalescerResyncTests`; scripted runs on an SDR clip |
| Cue removal and re-adding in Media Foundation, the half-second resync seek | MF-level characterization (`MfBehaviourSpikeTests`, `ResyncSeekTests`) |
| The subtitle re-time, epochs, per-track offsets, the −1 s floor | `CueRetimerTests`, `CueRouterOffsetTests`, `SubtitleOffsetsTests`; scripted runs (`text=` before and after `subtitle-offset +2000`) |
| Chapters: reading, clean-up, the hint, the jump decision | `ChapterListTests`, `ChapterHintTests`, `ChapterReadTests`, `ChapterJumpDecideTests`; scripted `chapter` steps |
| Perceived sync, the Δa > 0 start gap, Atmos objects and the DV logo after a resync, the keys themselves (Shift matching), the hover title, ticks, a long Chapters menu | Owner checks (spec, Owner acceptance checks) |

### In the log

- `sync: audio offset <±ms> ms wanted (<key J|key K|key Shift+J|menu|script>)`, `… saved`, `… read: <±ms>`, and `… 0 ms (a
  scripted run reads no settings)` or `(a check mode reads no settings)`.
- `sync: audio resync seek to <t> for <±ms> ms`, or why none: `not needed (bound by seek|switch)`, `after the landing`, `held
  (paused)`, `on Play`, `skipped (<why>)`.
- `core: sync: generation <g>: audio offset <±ms> ms in effect, first audio sample stream <t> served <t> (start <t>)`.
- `sync: subtitle offset <±ms> ms wanted (<tag>), track <key>`, `sync: subtitle offset <±ms> ms (<tag>), track <key>, epoch <e>: <n>
  cues re-timed in <ms> ms` (the tag is `key G`, `key H`, `key Shift+G`, `menu` or `script`; a re-time at an open, a Retry or a
  late resume key is tagged `(stored)`), `sync: subtitle offset at the built-in limit (-1000 ms)`, the `saved` / `read` / `flushed` / `kept
  for this session` lines.
- `sync: cue lead <s.f> s (sink read position - playback position)` (`--log` only).
- `core: chapters: <n> (first "<title>" at <t>)` or `chapters: none`; `chapter: <next|prev|menu|script> -> <i> / <n> "<title>" at <t>
  (from <t>)` (with `(no seek: within 0.5 s)` for a no-op), `chapter: last chapter`, `chapter: keys ignored (<why>)`.
- Debug: `dev script: <n> audio offset … in effect|held (paused)|not applied (…)|staged (nowait…)`, `dev script: <n> subtitle
  offset … re-timed|staged (nowait)|not applied (…)`, `dev script: <n> chapter: no seek (…)`, `dev script: <n> issued (nowait): …`.

## 15. The update check (M10)

Marquee tells a GitHub user when a newer release exists, at a calm moment, and the installed copy can update itself after the
user agrees. [The design](design/m10-update-check.md) is the authority; this is the map. The code is `src/Marquee.Core/Update`
(pure, tested with fake handlers and fake clocks) and the App's `MainWindow.Update*.cs` partials and `Program.Main`.

### Which builds check

```mermaid
flowchart TD
  S[Marquee starts] --> P{PackageIdentity.HasIdentity}
  P -- yes --> OFFP[packaged: no check, no UI, update files ignored]
  P -- no --> D{Debug build?}
  D -- yes --> DEV{MARQUEE_DEV_UPDATE_FEED set?}
  DEV -- no --> OFFD[debug without the dev feed: no check, logs update: off - debug build]
  DEV -- yes --> FAKE[debug with the dev feed: checks at once against the fake folder, dev-only files, never starts anything]
  D -- no --> CM{check mode, --register,<br/>--unregister or a redirect?}
  CM -- yes --> OFFC[no check in this process]
  CM -- no --> K{HKCU Inno uninstall key<br/>InstallLocation = this exe's folder?}
  K -- yes --> INST[installed: in-place update]
  K -- no --> PORT[portable: link to the release page]
```

Only the installed and portable kinds ever send a request. A Debug build never checks, except with the dev feed: then it checks at once against a folder on disk (no socket) and writes only dev files. The kind comes from `BuildKind.Classify` (the HKCU uninstall entry's
`InstallLocation` against the exe's folder). The check runs at most once a day, and only after the user has been told: the
disclosure (first-run card, or a notice at a calm moment) comes first, and checking starts at the next launch. The setup card's
"Check GitHub for a new version" switch (`updateCheck` in `settings.json`) turns it off. An unreadable `settings.json` reads as off.
While the check is off, the calm-moment notice isn't shown and its flag stays unset.

### The installed flow

```mermaid
sequenceDiagram
  actor U as User
  participant M as Marquee (UI)
  participant W as Worker
  participant GH as github.com (release assets)
  participant P as Program.Main (after the window)
  participant I as Inno setup (silent)
  participant N as Marquee --after-update
  U->>M: Update and restart (card)
  M->>W: Task.Run download (cancellable)
  W->>GH: GET SHA256SUMS (64 KB at most)
  W->>GH: GET Marquee-X.Y.Z-setup.exe into updates (as .part)
  W->>W: SHA-256 while streaming, size = API size, hash = SHA256SUMS line (and the asset digest, when given)
  W->>W: rename .part to setup.exe, save readyInstaller to update.json
  W-->>M: verified
  M->>M: set the in-process install flag, close the window normally (resume saved, HDR restored)
  M->>P: Application.Start returns
  P->>P: commit under the single-instance lock (a kept source cancels, see below)
  P->>P: write the pending record (marqueePid)
  P->>I: CreateProcess setup.exe /VERYSILENT ... /MARQUEEUPDATE=1 /MARQUEEPID=pid
  P->>P: add setupPid to the record, exit (sources from here go to update-handoff.json)
  I->>I: SetupMutex MarqueeSetup, InitializeSetup waits for marqueePid to exit
  I->>I: replace files, skip --register in update mode
  I->>N: [Run] Marquee.exe --after-update (nowait)
  N->>N: take the instance key, play a handed-off source if any
  N->>N: wait on the setup process's exit (event wait on its handle)
  N->>N: mutex gone, so the verdict: Updated to X.Y.Z, sweep updates
```

The installer is never started in a Debug build: the Debug seam logs `update: dev: would start ...` and exits. Every file the
update code reads or writes has a dev variant (`update-dev.json`, `update-handoff-dev.json`, `updates-dev\`, `settings-dev.json`).

### A Play during an update

A film is never lost to an update (owner ruling O1).

```mermaid
stateDiagram-v2
  [*] --> Downloading: Update and restart
  Downloading --> Idle: a source arrives (download cancelled, the source plays)
  Downloading --> Verified: hash ok (readyInstaller saved)
  Verified --> Closing: the window closes for the update
  Closing --> Cancelled: a source was kept while closing
  Cancelled --> [*]: the key is released, the source relaunched, the installer kept and offered at the next calm moment
  Closing --> Committed: no source kept (TryCommitUpdate)
  Committed --> Installing: CreateProcess setup.exe
  Installing --> Installing: a source arrives (written to update-handoff.json)
  Installing --> Reopened: setup runs Marquee --after-update
  Reopened --> [*]: plays the newest handed-off source, then the verdict once setup has exited
```

| A "Play" arrives... | What happens |
|---|---|
| During the download | It plays here, and the download is cancelled |
| After "verified", before the commit | The update is cancelled, the source relaunches, the installer stays and is offered again |
| After the commit, while this process still holds the key | It is written to `update-handoff.json` |
| After this process exited, while Setup runs | `Program.Main` sees the install in progress (the `MarqueeSetup` mutex, or a live process from the pending record, matched by start time) before taking the key, writes the source to the hand-off file and exits |
| After the reopened Marquee took the key | It redirects there once Setup has exited; until then it is handed off and played when Setup exits |

One gap is accepted: a Play during a manual or winget install (the Setup mutex held, no pending record) is handed off and plays
only at the next launch without a source (`docs/open-items.md`, "M10 follow-ups").

### `Marquee.Core.Update`

| File | What |
|---|---|
| `BuildKind.cs` | Packaged, Debug, installed or portable, from the build and the HKCU uninstall entry |
| `UpdateGate.cs`, `UpdateSchedule.cs` | Why a check may not run (kind, switch, disclosure), and whether one is due (24 h) |
| `ReleaseVersion.cs` | Tag and version parsing and comparison; the setup asset's name |
| `GitHubReleaseFeed.cs`, `UpdateHttp.cs` | The one `GET` for the latest release, validated to this repository's URLs; the shared client and its no-redirect handler |
| `Sha256Sums.cs` | Parses `SHA256SUMS` |
| `UpdateChecker.cs` | The daily check: gate, schedule, request, outcome (offered, up to date, skipped, failed), cached in the store |
| `UpdateStore.cs`, `AtomicFile.cs` | `update.json` (last check, cached release, ready installer, pending install, failures, notice flag) and its atomic replace |
| `UpdateDownloader.cs` | Download, size and SHA-256 checks while streaming, cancellation, the `.part` rename |
| `InstallerCommand.cs`, `IInstallProbe.cs` | The silent Setup command line; the probe for a running Setup |
| `UpdateHandoff.cs`, `UpdateStartup.cs` | The hand-off file for sources that arrive mid-install; the launch-time chain (gate, sweep, after-update) |
| `UpdateVerdict.cs` | After an update: "installed", or "did not install" with a failure count |
| `UpdateCardModel.cs`, `UpdateSurfaces.cs`, `UpdateText.cs` | The card's phases and buttons, where an offer shows, every user-facing string |
| `UpdateSwitch.cs` | The settings switch that fails closed |
| `DevUpdateSeam.cs`, `FolderFeedHandler.cs` | The Debug-only fake feed: environment variables, and a handler that serves a folder instead of GitHub |

## 16. OLED care

Marquee's own static pixels (the paused card, the Finished and error cards, the ready screen, the bar, the stats panel) are the
burn-in risk on an OLED monitor. OLED care fades a screen that has sat static for 3 minutes to black, fades the stats panel while
playing, and moves every overlay a few DIPs in a slow orbit. Playback is never touched, and the video element is never dimmed,
moved or resized. [The design](design/oled-care.md) is the authority; this is the map. The model is
`Marquee.Core/Screen/OledCare.cs` (pure, tested with a fake clock); the App applies its state (`OledView`, `MainWindow.Oled.cs`).

### The states

```mermaid
stateDiagram-v2
    [*] --> Awake
    Awake --> Counting: scene is static, or stats open while playing
    Counting --> Counting: input, scene change (restart 3 min; 30 s while buffering)
    Counting --> Black: 3 min, static scene; 30 s, buffering (faded: reason)
    Counting --> StatsHidden: 3 min, playing with stats open (faded: stats)
    Black --> Awake: input (woke: mouse, click, key)
    Black --> Awake: scene no longer static (woke: playback)
    StatsHidden --> Awake: input (woke: any)
    StatsHidden --> Black: pause or end, then 3 min
    Awake --> Awake: care off (shift back to 0,0)
```

The orbit runs beside it, on its own 2 min clock, in every state while care is on. A step due during a scrub or a drag waits for
its end and is taken once, with no catch-up; a step due while black is taken at once, unseen.

### Who feeds the model

```mermaid
flowchart LR
  SC["ScreenModel.Changed"] -->|"SceneOf(card, ready, item)"| M["OledCare"]
  K["Root PreviewKeyDown, accelerator Invoked"] -->|"Input(Key)"| M
  P["Root PointerPressed (handled or not)"] -->|"Input(Click)"| M
  V["ScreenView: a real pointer move"] -->|"Input(Mouse)"| M
  D["A file dragged over the window"] -->|"Input(Mouse)"| M
  B["Bar drag"] -->|"SetScrubbing"| M
  MN["Context menu open / close"] -->|"SetMenuOpen"| M
  ST["Stats panel shown / hidden"] -->|"SetStatsOpen"| M
  S["the settings file oledCare, the menu item"] -->|"SetEnabled"| M
  M -->|"OledState: Dim, X, Y"| A["MainWindow.ApplyOled"]
  A --> OV["OledView: the cover, the stats fade, the shift"]
  A -->|"SetDark(Dim = Black)"| SC
```

`ApplyOled` always runs on the UI thread, queued even from it, so a wake applies after the cover's own press handler has taken the
press. A black screen hides the cursor (`ScreenModel.SetDark`).

### What `OledView` applies

| State | On screen |
|---|---|
| `Dim.Black` | A full-window black `Border` (the cover, z-index 1000, on the root above everything) fades in over 2 s and holds at full opacity; it takes the pointer from then on, so the click that wakes lands on it and is swallowed. A key is not swallowed: it wakes, then acts |
| `Dim.Stats` | Only the stats panel fades, over 1 s; its `[x]` takes no clicks while faded. It never closes the panel |
| `Dim.None` | The cover is gone at once (no fade out), the stats panel is back at once |
| `X, Y` | One `TranslateTransform` on `OverlayLayer`, in whole physical pixels at the window's scale (a half pixel blurs text) |

The root's z-order is video, the dims (the card's, the first-run card's and the update card's, full-window and just above the picture,
so they are never shifted), `OverlayLayer` (every other overlay, each with its own z-index, all moving with the one transform), then
the cover. The bar's gradient and the track panel's sheet reach 4 DIP past the window edge, so the shift never opens a gap beside them.

### The ring

| Step | Shift (x, y) in DIP |
|---|---|
| 0 | 0, 0 (home) |
| 1, 2 | 0, -1 then 0, -2 (the lead-in onto the ring) |
| 3 to 6 | 0, -3 then 1, -3, 2, -3, 3, -3 (the top edge, left to right) |
| 7 to 12 | 3, -2 down to 3, 3 (the right edge) |
| 13 to 18 | 2, 3 along to -3, 3 (the bottom edge, right to left) |
| 19 to 26 | -3, 2 up to -3, -3, then -2, -3 and -1, -3 (the left edge), and the ring repeats from 0, -3 |

Each step moves exactly 1 DIP in one axis, 24 positions on the ring, one step every 2 min, so 48 min a lap.

### In the log

| Line | When |
|---|---|
| `oled: faded (paused\|finished\|error\|ready\|buffering\|stats)` | The black cover starts (the reason is the scene), or the stats panel fades |
| `oled: woke (mouse\|click\|key\|playback)` | Input lifted it, or the scene stopped being static (a Play, Watch again, a Retry, a dropped file) |
| `oled: care on`, `oled: care off` | The setting changed; `care off` is also logged once at launch when the stored setting is off |
| `settings: oledCare=<bool> saved` | The choice was written to the settings file (`AppPaths.Settings`: `settings.json`, `settings-dev.json` in a Debug build, in `LocalState` in a Store build) |
| `oled: shift <x>,<y>` | **Only with `--log`**, per orbit step |

### What is verified where

Core tests drive the model with a fake clock (exact boundaries, one tick before and at); the App has no unit tests. The dev driver
(`wake <mouse|click|key>`, `MARQUEE_DEV_OLED_IDLE` and `_STEP`, the `oled=` and `shift=` fields of the `state` line) covers the fade,
the wake, the Finished card, the orbit and its edges on an SDR clip. The owner checks Dolby Vision under the cover, the fade by
eye, the stats fade, a key and a click on a dark screen, and Windows' own display-off (the keep-awake hold is released while
paused, ended or failed, so it still happens over a faded Marquee).
