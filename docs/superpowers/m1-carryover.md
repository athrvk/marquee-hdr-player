# M1 → M2 carry-over

These came from M1's task reviews and whole-branch review: deferred minors and out-of-scope notes. M1 merged without them by design.
The list feeds the M2 plan, starting with the "First" items.

## First (from the final review)
- **HTTP chain integration test:** ResilientHttpSource → ReadAheadSource → AVIO → pump → MediaStreamSource. Play the HEVC + E-AC-3 clip
  through `FakeHttpHandler` with a stall after N bytes. A second test: refuse every request after N bytes, and expect the source-failed
  path.
- **Per-stream end of stream:** today end of stream is only global. If the selected audio ends well before the video, the empty lane counts
  as "starving", the video overflows to the 64 MB budget, and playback can stall near the end. Fix: end a lane by time. Add a fixture whose
  audio is about 30 s shorter than the video.
- **Typed end and failure signal:** network give-up currently looks like a normal `MediaEnded`. Add a `MarqueeSource` end reason and
  expose the source state (Retrying, Streaming, Failed) for the buffering UI and the error card.
- **B-frame fixtures:** all fixtures use `-bf 0`. Real content has B-frames and possibly negative DTS. Test the `DecodeTimestamp ?? Timestamp`
  path and the start position of B-frame MP4.

## Seeking (G5) and resilience
- **Seek during a stall:** a seek waits behind the stale in-flight read, for up to 90 s. The stall acceptance test includes "right after a
  seek".
- **Forward-only read-ahead window:** every backward seek costs a reconnect and a re-download. MP4 with poor interleaving is the worst case.
- **First-Starting flag:** `MarqueeSource.OnStarting` uses a "first Starting only" flag. It must become `StartPosition != null` once seeks
  exist.
- **Seek accuracy:** on an audio-only MKV, `Seek(4 s)` landed at about 1.0 s. Check Cues handling. A negative seek target isn't clamped.
- **Give-up overshoot:** the 90 s give-up can overshoot by up to the 8 s stall timeout (about 98 s).
- **Short 206 responses:** a clean 206 that ends early counts as a failure, with backoff. Reissue at once instead.
- **Retry classes:** every `HttpRequestException` is retried, DNS and TLS included.
- **Servers that ignore Range:** a stall on one is fatal (M1 ruling). Revisit.
- **Queue caps count samples, not time:** with TrueHD, 400 frames is about 0.33 s.
- **Stall log noise:** the stall log repeats once per drained sample while a lane stays empty.

## Containers, codecs, bitstream
- **MPEG-TS:** HEVC/H.264 with empty extradata fails at Open. H.264-in-TS has unit coverage only. The parameter-set prefix lands before the
  AUD; MF accepts it, but a strict decoder might not.
- **hvcC header:** it's copied wholesale (SEI arrays included) as the keyframe prefix. Filter it to VPS/SPS/PPS.
- **AV1:** no av1C sequence header and no fixture. Unverified.
- **Undecodable default audio:** the audio is dropped instead of trying the next audio track. M3 ranking should fall through.
  **Done in M3:** an undecodable track falls through to the next ranked playable one.
- **ADTS detection:** uses the "empty extradata" heuristic. Sniff the 0xFFF sync word instead.
- **No PCM drain at end of stream:** decoder-delay codecs lose their last frame.
- **Format whitelist:** limits the containers Marquee opens. Extend it deliberately.

## Auto-HDR and app
- **Restore file:** read-modify-write isn't locked across processes, and the `.tmp` path is shared. Single instance (M5) removes the races.
- **Kept restore entries never expire:** a monitor that never returns is logged at every launch.
- **Window moves:** `OnAppWindowChanged` queries the full display config on every move. Compare HMONITOR first and debounce. The HDR switch
  runs on the UI thread (about a 1 s freeze).
- **Single instance (M5):** must dispose the MediaStreamSource's `MediaSource` when replacing an item.
- **App hardening:** `AppLog.Init` should be wrapped in a try. The `LaunchArgs` catch should also cover UnauthorizedAccess and
  NotSupported. `AppLog.Write` should catch more than IOException.
- **Dead code:** `AvioBridge.LastSeekError`, `AppLog.FilePath`, `LaunchArgs.Log`.
- **Overlay-check mode:** the timer starts before the first frame, and the overlays are hit-testable.

## Coverage to add
- ReadAheadSource: the stale-generation path, Length = -1, and the sleep-based negative checks.
- `ParseHvcC`/`ParseAvcC` on malformed input.
- A DV keyframe test (prefix plus RPU), and the guarded stored-pair fallback in `HdrSession`.
- Hearing- and visual-impaired dispositions and commentary detected from the title (M3 ranking). **Done in M3**, with the negated
  forms ("Non-Forced", "Non-SDH", "Non-AD") left unflagged.
