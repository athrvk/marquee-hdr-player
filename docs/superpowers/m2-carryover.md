# M2 → M3+ carry-over

Deferred from M2's task reviews, its whole-branch review and acceptance. None of them blocked the M2 merge.

## Playback and seeking
- **Seek retargeting:** retarget a seek that is stuck behind the network atomically, instead of landing on the old target first (about a
  44 ms flash). M4 scrubbing needs this anyway.
  **Done in M4:** `PacketPump.TryRetarget` replaces the pending seek of a seek whose start is still unknown, with its interrupt under
  the one pump lock, and `MarqueeSource.TryRetargetSeek` makes the open Starting deferral report the new target's start. Refused
  (nothing changes) once the start is known, for a switch's seek, a resume seek or a phantom re-seek.
- **SeekGate's 10 s fallback can admit a non-keyframe first.** Add a per-generation "video keyframe seen" flag.
- **Starvation is counted on any lane.** Audio that ends early on a stream read at about 1x can show "Buffering…" over moving video for up
  to about 10 s.
- **A failed non-interrupt seek is terminal (SourceFailed).** Log it and stay at the old position instead (M4, with the Retry card).
  **Done in M4:** the pump logs it and re-seeks to the resume point (the old position), once; a failing resume seek still ends playback.
- **SeekFailed doc:** narrow it. A throw before the deferral raises neither SeekLanded nor SeekFailed, so the keys recover only through
  the 100 s timeout. The two raise sites also pass different positions.
- **`PacketPump.SeekAsync`:** if `_interrupt` throws, a start waiter is orphaned (masked today by the MarqueeSource catch).
- **Interrupting Matroska's first deferred Cues read** may lose the index for the session. Test this when M4 scrubbing can interrupt a
  running seek.
  **M4:** seek retargeting made this reachable on demand (a scrub during a slow first seek). It is contained by a refusal:
  `MarqueeSource.TryRetargetSeek` returns false until the first demuxer seek on a container that reads its index then
  (`MediaDemuxer.LoadsIndexOnFirstSeek`: Matroska, WebM) has returned, so the caller queues instead of interrupting it. Pinned by
  `SeekTests.A_retarget_is_refused_while_the_first_matroska_seek_reads_the_index`. Otherwise only Dispose interrupts it (Media Foundation holds a
  new Starting behind the open deferral); the underlying loss itself stays untested.
- **MKV without Cues:** seeks fall back to FFmpeg's linear search, which is impractical over the network.

## Resilience
- **`bytes a-b/*` short 206 is treated as EOF:** it would end playback early on a server that chunks with an unknown length.
- **Bogus forward demux timestamp:** it can latch and end a lane under pressure. Cap timestamp jumps.
- **No playback-level test of the soft overflow budget** (only unit tests, plus a manual 3 s-budget run).
- **The stall message says "8000 ms"** when the give-up budget cut the stall short.

## Tests (flakiness risk, most risky first)
- `SeekTests.SeekDuringStallAsync` has wall-clock bounds (the effective resume bound is about 4 s, not 2 s).
- `HttpPlaybackTests.Starvation_is_signalled_when_a_stall_drains_playback`.
- 1.8 s outages against a 2 s GiveUpAfter (HttpPlaybackTests, MarqueeSourceHealthTests).
- `MarqueeSourceHealthTests.SourceStateChanged_forwards_Retrying_and_Streaming_through_ReadAhead`: failed once in a full run and passed
  on rerun.
- `ResilientHttpSourceTests.Gives_up_after_GiveUpAfter` and the 0.98 s bound.
- `SeekTests.Rapid_back_to_back`: local seeks finish too fast to overlap.
- `Thread.Sleep` negative checks in PacketPumpTests.
- The race in `A_seek_whose_start_request_throws…`: release before enqueue.
- On machines without the Dolby decoder, the dual-environment tests never exercise the compressed route.

## Test coverage
- **Seek during a stall while the source is Retrying isn't covered.** `SeekDuringStallAsync` interrupts a body read with the source still Streaming. A variant would `FireStall` first, then seek while the reissue waits.

## App and UI
- **Log details:** starvation/buffering-line log lines can come out in reverse order; "buffering line: hidden" is also logged on error;
  "queued" is logged for null skips.
- **DispatcherQueue use is inconsistent** (the cached `_ui` vs the property).
- **"Playback failed" can flash** before the clean source error.
- **Seek-test mode:** buffering=True on every seek (low signal); one seek can count as both a pass and a stall; RaiseSeekLanded has no
  disposed check.
- **The auto-HDR "set enabled" log** doesn't confirm the mode actually became HDR.

## Also still open from M1
See [m1-carryover.md](m1-carryover.md). Items it lists as "first" for M2 (the HTTP chain test, per-stream EOS, typed end, B-frames,
seeking) are done.
