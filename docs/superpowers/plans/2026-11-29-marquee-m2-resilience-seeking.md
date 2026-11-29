# Marquee M2: Resilience + Seeking Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Marquee survives a stalled or dead network source visibly and recovers by itself (G2), and seeks reliably with ±10 s keys
(G5). Both of the spec's acceptance tests must pass on the owner's setup.

**Architecture:**
- The M1 pipeline stays: ResilientHttpSource → ReadAheadSource → AVIO → MediaDemuxer → PacketPump → MarqueeSource (MediaStreamSource)
  → MediaPlayer.
- M2 adds:
  - interruptible network reads, so a seek never waits behind a stall;
  - source health and a typed end reason, flowing up to the app;
  - per-stream end of stream, so one lane can finish early;
  - seeking through the pump (flush, demuxer seek and actual start position, all on the pump thread);
  - a small, testable playback-status model that the app renders as the buffering line and the error line.

**Tech Stack:** as M1 (.NET 10, WinUI 3 / Windows App SDK 1.8 unpackaged, FFmpeg 8 LGPL via FFmpeg.AutoGen 8.1.0, xUnit).

**Spec:** [`docs/superpowers/specs/2026-11-29-marquee-playback-design.md`](../specs/2026-11-29-marquee-playback-design.md), sections
"Resilience (G2)", "Seeking (G5)", the UI "Buffering" and "Error" rows, and Keys. Carry-over list:
[`docs/superpowers/m1-carryover.md`](../m1-carryover.md).

## Global Constraints

Everything in the M1 plan's Global Constraints still binds. In particular:
- **Resilience values:** stall timeout 8 s, backoff 0.5/1/2/4 s then 4 s repeating, read-ahead 64 MB, give up after 90 s. Retryable: stall,
  refused or reset, 5xx, 404. Fatal at once: 416 and other 4xx.
- **FFmpeg:** LGPL only. It reads only through `IByteSource`, and only the pump thread calls the demuxer and decoders.
- **Commits:** local, one per task. **No `Co-Authored-By` or AI attribution.** Never push.
- **Content:** no personal info, local paths, stream URLs, infohashes or real release names.
- **Tests:** 0 skipped. ffmpeg comes from `MARQUEE_FFMPEG` or PATH. Media is generated at test time and never committed.
- **Ask before installing** anything except NuGet references.

New for M2 (verbatim from the spec):
- **Buffering state:** shown once playback has been starved for **1 s**. It's a small "Buffering…" line with a thin indeterminate bar in
  the card's position, top-left, with **no dim** while playing.
- **Error:** after **90 s** of failed retries, show an error with a one-line cause, e.g. "Stream stopped responding". The full card with
  Retry/Close is M4; M2 shows the one-line cause.
- **Seeking:** use `av_seek_frame` backward to a keyframe. Flush the decoder and MSS state, then report the actual start position to the
  MSS. Keys: **← / →** skip **±10 s**. Bottom-strip scrubbing is M4.
- **Seek acceptance:** 20 random seeks across a 2-hour DV + Atmos stream. Each lands within one GOP of the target, with DV kept on and
  audio in sync within 1 frame by eye.
- **Stall acceptance (required):** suspend Stremio's streaming server process for 20 s, then resume it. Marquee shows the buffering state,
  recovers by itself with picture and sound in sync, and never freezes or needs a restart. Repeat while paused and right after a seek.
- **Restart acceptance (best effort):** quit and restart Stremio. Marquee retries within 90 s: it resumes if the URL is served again,
  otherwise it shows the error. It never re-creates the stream.

## Review Focus

1. **A seek issued during a stall** must complete as soon as the server answers again. It must not wait behind the stale read for up to
   90 s. Tested in Task 2.
2. **One stream ending early** (audio about 30 s shorter than the video) must not freeze the end of playback. Tested in Task 4.
3. **B-frame content** (real files always have it) must present every frame in order, with sane decode timestamps. Tested in Task 5.
4. **Seeking near the end or start, or past the duration** must clamp, and must not hang or throw. Tested in Task 6.
5. **Resuming after pause** must never re-report a start position. Only a real seek (`StartPosition != null`) reports one. Tested in
   Task 6.

---

### Task 1: HTTP chain integration test + resilient-source fixes

**Files:**
- Create: `tests/Marquee.Core.Tests/Playback/HttpPlaybackTests.cs`
- Modify: `src/Marquee.Core/IO/ResilientHttpSource.cs`
- Test: also `tests/Marquee.Core.Tests/IO/ResilientHttpSourceTests.cs`

**Interfaces:**
- Consumes: `ResilientHttpSource(Uri, ResilienceOptions, HttpMessageHandler?)`, `ReadAheadSource(IByteSource, long)`,
  `MarqueeSource.Open(IByteSource, PlaybackEnvironment)`, the existing `FakeHttpHandler` (extend it to serve a file's bytes with Range
  support), and the `SyntheticClips` fixture.
- Produces: no new public API.

Fixes in `ResilientHttpSource`:
- **(a) No give-up overshoot:** while the failure clock runs, the stall token is `min(StallTimeout, GiveUpAfter − elapsed)`.
- **(b) Clean short 206:** a 206 whose `Content-Range` ends before the total length is reissued immediately from the next offset. It gets
  no backoff, no `Retrying` state, and doesn't count toward the give-up clock.

- [ ] **Step 1: Write the failing tests**

```csharp
[FfmpegFact] public async Task Plays_hevc_eac3_over_http_with_a_mid_stream_stall()
    // fake serves the HevcEac3Mkv bytes with Range; stalls once after 40% of the file for 1.5 s (stall timeout 500 ms in test options)
    // → plays to the end (AssertPlayedToEnd as in MarqueeSourceTests), StateChanged saw Retrying then Streaming
[FfmpegFact] public async Task Server_that_dies_mid_stream_ends_with_source_failed()
    // refuse every request after 40% of the file; GiveUpAfter 2 s in test options → MarqueeSource raises Log "source failed" and playback ends; no hang (bounded 20 s)
[Fact] public void Give_up_does_not_overshoot_by_the_stall_timeout()   // stall forever; GiveUpAfter 1 s, StallTimeout 800 ms → Failed within 1.0–1.3 s
[Fact] public void Short_206_is_reissued_without_backoff_or_retrying()  // server caps each response at 64 KB → data intact, no Retrying raised, fast
```

- [ ] **Step 2: Run them to verify they fail.** Run: `dotnet test --filter "HttpPlaybackTests|ResilientHttpSourceTests"`.
  Expected: the new tests fail (or don't compile).
- [ ] **Step 3: Implement fixes (a) and (b), plus whatever the integration tests expose.** Record every defect found in the report.
- [ ] **Step 4: Run them to verify they pass.** Expected: all pass, full suite 0 failed / 0 skipped.
- [ ] **Step 5: Commit** `test(m2): HTTP playback chain under stalls and failure`

---

### Task 2: Interruptible reads, so a seek never waits behind a stall

**Files:**
- Modify: `src/Marquee.Core/IO/IByteSource.cs`, `ResilientHttpSource.cs`, `ReadAheadSource.cs`, `FileByteSource.cs`
- Test: `tests/Marquee.Core.Tests/IO/ReadAheadSourceTests.cs`, `ResilientHttpSourceTests.cs`

**Interfaces:**
- Produces:
  - `IByteSource.InterruptRead()`: a default interface method that does nothing. It's safe from any thread. It makes a `Read` blocked
    *right now* return early by throwing `ReadInterruptedException`. It doesn't fail the source, doesn't count toward give-up, and
    doesn't raise `Retrying`.
  - `sealed class ReadInterruptedException : Exception`
- `ResilientHttpSource` implements it by cancelling the in-flight request through a per-read linked token.
- **Two layers of interrupt.** During a stall, the pump thread is blocked inside `av_read_frame` → the AVIO read callback →
  `ReadAheadSource.Read` (the consumer side), not in the inner HTTP read.
  - `ReadAheadSource.InterruptRead()` makes **its own blocked consumer `Read`** throw `ReadInterruptedException`.
  - Separately, an out-of-window consumer `Seek` (and `Dispose`) calls `inner.InterruptRead()`, so the producer's stalled inner read
    returns. The producer catches `ReadInterruptedException` and runs the pending seek.
- **`AvioBridge`:** maps `ReadInterruptedException` to a distinct "interrupted" result. It is not recorded as the permanent read error and
  not reported as EOF. It returns an AVERROR (e.g. `AVERROR_EXIT`) and clears any `pb->eof_reached`/`pb->error` state it caused.
- **`MediaDemuxer.TryReadPacket`:** surfaces it as `ReadInterruptedException`, which the pump (Task 6) catches to run the pending seek.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Seek_outside_window_during_a_stalled_inner_read_completes_promptly() // inner Read blocks until interrupted; Seek(far) then Read returns new-position bytes within 1 s; inner saw InterruptRead
[Fact] public void Interrupt_does_not_fail_the_source_or_count_toward_give_up()         // ResilientHttpSource: interrupt a stalled read → ReadInterruptedException; next Read works; no Retrying/Failed raised
[Fact] public void Interrupt_with_no_read_in_progress_is_harmless()
[Fact] public void Dispose_during_a_stalled_inner_read_returns_promptly()              // < 1 s
[Fact] public void ReadAhead_InterruptRead_wakes_a_blocked_consumer_Read()              // consumer Read waiting on a stalled inner → throws ReadInterruptedException within 1 s; source still usable
[FfmpegFact] public void Demuxer_recovers_after_an_interrupted_read()                   // interrupt mid-read → TryReadPacket throws ReadInterruptedException; then Seek + TryReadPacket work normally (no sticky pb error/EOF)
```

- [ ] **Step 2: Run them to verify they fail.** Expected: compile failure, or the new tests fail.
- [ ] **Step 3: Implement it.** Keep the single-consumer contract: `InterruptRead` is the only member that may be called from another thread
  (besides `Dispose`). Document that in `IByteSource`.
- [ ] **Step 4: Run them to verify they pass.** Expected: all pass, full suite 0 failed / 0 skipped.
- [ ] **Step 5: Commit** `feat(m2): interruptible reads so seeks never wait behind a stall`

---

### Task 3: Source health and a typed end reason, up to MarqueeSource

**Files:**
- Create: `src/Marquee.Core/IO/ISourceHealth.cs`, `src/Marquee.Core/Playback/EndReason.cs`
- Modify: `ResilientHttpSource.cs`, `ReadAheadSource.cs`, `MarqueeSource.cs`, `PacketPump.cs`
- Test: `tests/Marquee.Core.Tests/Playback/MarqueeSourceHealthTests.cs`

**Interfaces:**
- Produces:
  - `interface ISourceHealth { event Action<SourceState>? StateChanged; }`
    - Implemented by `ResilientHttpSource`.
    - `ReadAheadSource` implements it by forwarding its inner source's events when the inner implements it.
  - `enum EndReason { EndOfMedia, SourceFailed }`
  - On `MarqueeSource`:
    - `event Action<SourceState>? SourceStateChanged`, forwarded from the byte source if it implements `ISourceHealth`, raised on a
      background thread;
    - `event Action<EndReason, string?>? Ended`, raised exactly once when the pump ends, with the failure reason for `SourceFailed`;
    - `EndReason? EndedWith { get; }`.
- The pump must tell end of file apart from source failure: `PacketPump` exposes the reason it ended.
- **Note for M4:** `Ended(EndOfMedia)` fires when the *demuxer* finishes, which can be seconds before playback of the queued samples
  ends. The "finished" card must use the player's `MediaEnded`. `SourceFailed` is what drives the error line.

- [ ] **Step 1: Write the failing tests**

```csharp
[FfmpegFact] public async Task Ended_reports_EndOfMedia_at_eof()
[FfmpegFact] public async Task Ended_reports_SourceFailed_with_reason_when_the_source_dies()   // reuse Task 1's dying server
[FfmpegFact] public async Task SourceStateChanged_forwards_Retrying_and_Streaming_through_ReadAhead()
[Fact] public void Ended_is_raised_exactly_once()
```

- [ ] **Step 2: Run them to verify they fail.** Expected: compile failure.
- [ ] **Step 3: Implement it.**
- [ ] **Step 4: Run them to verify they pass.** Expected: all pass, full suite 0 failed / 0 skipped.
- [ ] **Step 5: Commit** `feat(m2): source health and typed end reason`

---

### Task 4: Per-stream end of stream, so an early-ending track can't freeze playback

**Files:**
- Modify: `src/Marquee.Core/Playback/PacketPump.cs`, `tests/Marquee.Core.Tests/Fixtures/SyntheticClips.cs`
- Test: `tests/Marquee.Core.Tests/Playback/PacketPumpTests.cs`, `MarqueeSourceTests.cs`

**Interfaces:**
- Produces: `PacketPump` ends a lane early only when **both** of these hold:
  - the lane has had no packet while the demux position (the newest timestamp of any lane) moved more than **10 s** past the lane's last
    timestamp;
  - the lane is causing pressure: a consumer is waiting on it while the overflow budget is exhausted, or the pump is blocked on a full
    lane.

  Media Foundation never asks again for a stream after a null sample, so ending a lane by mistake would silence it for the rest of the
  file. Once ended, the lane's `ReadAsync` returns null after draining, and it no longer counts as "starving". A late packet for an
  ended lane is dropped and logged once.
- Fixtures:
  - `SyntheticClips.ShortAudioMkv()`: 45 s of HEVC video with E-AC-3 audio that ends at 15 s.
  - `SyntheticClips.LaggingAudioMkv()`: audio muxed about 12 s behind its video in file order, both full length.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Lane_with_no_packets_for_10s_of_demux_time_is_ended()             // PacketPumpTests, deterministic fake reader
[Fact] public void Ended_lane_no_longer_triggers_overflow()                          // no stall log, no overflow growth after it ends
[FfmpegFact] public async Task Plays_file_whose_audio_ends_30s_before_video()        // MarqueeSourceTests: plays to the end (paced, ≥ 100 presented frames), audio consumed
[FfmpegFact] public async Task Lagging_audio_is_not_ended_early()                     // LaggingAudioMkv: plays to the end WITH audio served until the end (last audio sample ≥ duration − 1 s)
```

- [ ] **Step 2: Run them to verify they fail.** Expected: the new tests fail. The playback one hangs to its bound, or stalls.
- [ ] **Step 3: Implement it.**
- [ ] **Step 4: Run them to verify they pass.** Expected: all pass, full suite 0 failed / 0 skipped.
- [ ] **Step 5: Commit** `fix(m2): end a lane by time so an early-ending track can't freeze playback`

---

### Task 5: B-frame content

**Files:**
- Modify: `tests/Marquee.Core.Tests/Fixtures/SyntheticClips.cs`, and `src/Marquee.Core/Playback/MarqueeSource.cs` /
  `src/Marquee.Core/Demux/MediaDemuxer.cs` as needed
- Test: `tests/Marquee.Core.Tests/Playback/MarqueeSourceTests.cs`

**Interfaces:**
- Produces:
  - `SyntheticClips.HevcBframesMkv()`: libx265 with `bframes=3`.
  - `SyntheticClips.H264BframesMp4()`: libx264 `-bf 3`, with an edit list, so the first DTS is negative.
- Decode-timestamp rule: a sample's `DecodeTimestamp` is set only when the container gave a real DTS. Otherwise it's left unset (MF
  reorders by presentation time). Decode timestamps handed to MF are monotonically non-decreasing per stream.
- `MarqueeSource.StartPosition` for MP4 with B-frames is the first presented frame's timestamp, clamped to ≥ 0.

- [ ] **Step 1: Write the failing tests**

```csharp
[FfmpegFact] public async Task Plays_hevc_bframes_mkv_to_end()     // paced, ≥ 100 presented frames, no MediaFailed
[FfmpegFact] public async Task Plays_h264_bframes_mp4_to_end()
[FfmpegFact] public void Decode_timestamps_are_monotonic_per_stream() // capture samples served for the B-frame clips
```

- [ ] **Step 2: Run them to verify they fail,** or record that they already pass (pinning tests are fine; say which).
- [ ] **Step 3: Implement any fix the tests expose.**
- [ ] **Step 4: Run them to verify they pass.** Expected: all pass, full suite 0 failed / 0 skipped.
- [ ] **Step 5: Commit** `test(m2): B-frame content plays in order`

---

### Task 6: Seeking engine

**Files:**
- Modify: `src/Marquee.Core/Playback/PacketPump.cs`, `MarqueeSource.cs`, `src/Marquee.Core/Demux/MediaDemuxer.cs`
- Test: `tests/Marquee.Core.Tests/Playback/SeekTests.cs`, `PacketPumpTests.cs`

**Interfaces:**
- Consumes: `MediaDemuxer.Seek(TimeSpan)` (backward to a keyframe), `PcmDecoder.Flush()`, and Task 2's interruptible reads.
- Produces:
  - `PacketPump(..., Action? interrupt = null)`: the hook `MarqueeSource` passes as `() => byteSource.InterruptRead()`. The pump never
    holds the byte source itself.
  - `PacketPump.SeekAsync(TimeSpan target)` → `Task<TimeSpan>` (the actual start position). It:
    - bumps a generation;
    - clears all lanes and un-ends them;
    - calls `interrupt()` so a read blocked in `av_read_frame` throws `ReadInterruptedException` (Task 2), which the pump catches;
    - runs the seek callback on the pump thread (demuxer seek, then decoder flush);
    - returns the timestamp of the first video keyframe after the seek, or the first audio packet's timestamp when there's no video.

    Samples from an older generation are never served.
  - **A/V sync rules after a seek:**
    - Drop video packets that aren't keyframes until the first keyframe.
    - Drop audio samples that end before the actual start position, and trim PCM samples that straddle it.
    - The first video sample served after Starting is a keyframe stamped at the reported start.
  - `MarqueeSource.Mss.CanSeek` = the byte source's `CanSeek` and a known duration greater than 0.
  - `MarqueeSource` Starting handling:
    - `StartPosition == null` (resume): report nothing.
    - Otherwise: take a deferral, clamp the target to [0, Duration − 1 s], `await _pump.SeekAsync`, call
      `SetActualStartPosition(actual)`, and complete the deferral.
    - This replaces M1's "first Starting only" flag. The first Starting still reports the container start (M1 behaviour).
  - `MediaDemuxer.Seek` clamps a negative target to 0.
  - Audio-only accuracy: investigate why `Seek(4 s)` on the audio-only MKV lands at about 1.0 s, and make an audio-only seek land
    within 1 s of the target.

- [ ] **Step 1: Write the failing tests**

```csharp
[FfmpegFact] public async Task Twenty_random_seeks_each_land_within_one_gop()     // 60 s HEVC+E-AC-3 clip, keyframes every 2 s; set PlaybackSession.Position to 20 seeded-random targets; after each: position within [target−2 s, target+0.5 s], ≥ 10 frames presented, audio samples still served, no MediaFailed
[FfmpegFact] public async Task Seek_to_end_and_past_duration_clamps_without_hanging()
[FfmpegFact] public async Task Resume_after_pause_does_not_rereport_start()       // pause 1 s, play: position continues from the paused point
[FfmpegFact] public async Task Audio_only_seek_lands_within_1s()
[Fact] public async Task Seek_while_pump_blocked_in_read_completes_promptly()     // PacketPumpTests: reader blocks until interrupted; SeekAsync returns within 1 s
[Fact] public async Task Samples_from_before_a_seek_are_never_served()
[FfmpegFact] public async Task First_video_sample_after_seek_is_a_keyframe_at_the_reported_start() // and no audio sample before it
[FfmpegFact] public async Task Seek_during_an_http_stall_resumes_from_the_new_position()           // Task 1's fake server stalls; seek via PlaybackSession.Position; server resumes → plays on from the new position within 2 s of resume
```

- [ ] **Step 2: Run them to verify they fail.** Expected: compile failure, or the new tests fail.
- [ ] **Step 3: Implement it.** Only the pump thread calls the demuxer and decoders (the seek callback runs there).
- [ ] **Step 4: Run them to verify they pass.** Expected: all pass, full suite 0 failed / 0 skipped.
- [ ] **Step 5: Commit** `feat(m2): seeking through the pump with actual start positions`

---

### Task 7: Playback status model + app: buffering line, error line, ±10 s keys

**Files:**
- Create: `src/Marquee.Core/Playback/PlaybackStatus.cs`, `src/Marquee.App/StatusOverlay.cs`
- Modify: `src/Marquee.App/MainWindow.xaml(.cs)`
- Test: `tests/Marquee.Core.Tests/Playback/PlaybackStatusTests.cs`

**Interfaces:**
- Produces: `sealed class PlaybackStatus(TimeProvider clock)`. Its inputs:
  - `OnBufferingStarted()` / `OnBufferingEnded()`, from the MF session;
  - `OnSourceState(SourceState)`;
  - `OnEnded(EndReason, string?)`;
  - `OnSeek()`.

  Its outputs:
  - `bool ShowBuffering`: true once starvation (buffering started, or source Retrying) has lasted **1 s**; false when it ends;
  - `string? Error`: "Stream stopped responding", or another one-line cause, for `SourceFailed`;
  - `event Action? Changed`.
- `StatusOverlay` renders:
  - `ShowBuffering` as the spec's buffering line: "Buffering…" plus a thin indeterminate bar, top-left, plain white, no dim, not
    hit-testable;
  - `Error` through the existing error text.

  Marshal everything to the UI thread.
- Keys: **←** / **→** set `PlaybackSession.Position` ∓/± 10 s, clamped to [0, duration]. Seeking calls `OnSeek()`.

- [ ] **Step 1: Write the failing tests** (`FakeTimeProvider` from Microsoft.Extensions.TimeProvider.Testing is fine)

```csharp
[Fact] public void Buffering_shows_only_after_1s_of_starvation()
[Fact] public void Short_buffering_blips_never_show()             // started+ended within 0.9 s → never true
[Fact] public void Source_retrying_counts_as_starvation_and_streaming_clears_it()
[Fact] public void Source_failed_end_sets_one_line_error()
[Fact] public void End_of_media_sets_no_error()
```

- [ ] **Step 2: Run them to verify they fail.** Expected: compile failure.
- [ ] **Step 3: Implement the model and the app wiring.** Build the app.
- [ ] **Step 4: Run them to verify they pass.** Expected: all pass, full suite 0 failed / 0 skipped, app builds with 0 warnings.
- [ ] **Step 5: Commit** `feat(m2): buffering and error lines, ±10 s skip`

---

### Task 8: Seek-test mode + acceptance runs (controller + owner)

**Files:**
- Modify: `src/Marquee.Core/LaunchArgs.cs` (add `--seek-test`), `src/Marquee.App/MainWindow.xaml.cs`
- Create: `src/Marquee.App/SeekTest.cs`, `docs/m2-acceptance.md` (results, written by the controller)

**Interfaces:**
- Produces: `LaunchArgs.SeekTest` (flag `--seek-test`).
- After `MediaOpened`, `SeekTest`:
  - performs 20 seeded-random seeks across the duration, about 6 s apart;
  - logs target, landed position and frames presented since each seek;
  - sets the window title to "Seek test n/20".
- No effect without the flag.

- [ ] **Step 1: Write the failing test.** `LaunchArgs` parses `--seek-test`.
- [ ] **Step 2: Implement it, and build.**
- [ ] **Step 3: Commit** `feat(m2): seek-test mode`
- [ ] **Step 4: Acceptance runs (controller with the owner, on the Stremio stream with Atmos for Headphones on):**
  - **Seek acceptance:** `--seek-test` on a 2-hour DV + Atmos stream. The log shows every landing within one GOP. The owner confirms the
    DV logo stays and audio is in sync by eye.
  - **Stall acceptance:**
    - Suspend Stremio's streaming server process for 20 s, then resume it. Use Resource Monitor, or a controller script calling
      `NtSuspendProcess`/`NtResumeProcess`, with the owner's OK.
    - The buffering line shows, then playback recovers in sync.
    - Repeat while paused, and right after a ← / → seek.
  - **Restart acceptance (best effort):** quit and restart Stremio, and record what happens within 90 s.
- [ ] **Step 5: Write `docs/m2-acceptance.md`** with the results, then commit `test(m2): acceptance results`.
