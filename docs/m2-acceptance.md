# M2 acceptance (resilience + seeking), 2026-11-29/30

**Setup:**
- Windows 11, an HDR monitor with Dolby Vision, Dolby Vision Extensions, and Dolby's DD+ decoder for PC OEMs.
- Headphones with Dolby Atmos for Headphones.
- Source: a 53-minute DV 8.1 + E-AC-3 Atmos stream from the Stremio local server. A 2-hour title wasn't available, so the shorter
  length is noted.
- Build: branch `m2-resilience-seeking`. The owner was at the PC unless a row says otherwise.

## Seek acceptance (spec G5)

| Check | Result |
|---|---|
| `--seek-test`: 20 seeded-random seeks, ground-truth landing from the engine | **20/20 within one GOP**, 0 out of GOP, 0 unresolved, 0 stalled. Deltas −3.80 s to −0.51 s (always at or before the target), latency 18–40 ms |
| Owner, by eye | **Dolby Vision kept** through every jump; **A/V in sync** after each |

## Stall acceptance (spec G2)

The stall is made by suspending Stremio's streaming server process for 20 s, then resuming it.

| Run | Result |
|---|---|
| Stall while playing | **Pass.** Video kept playing from the read-ahead buffer, with **no** "Buffering…" line. The network reader retried, and streaming resumed about 1 s after the server did |
| Stall right after a ← seek | **Pass.** The picture stopped. "Buffering…" appeared **1.0 s** later (log: starvation on 52:51.088, line shown 52:52.091). After the resume the seek landed and the line hid within 1 ms. Dolby Vision was kept |
| Stall while paused | **Not run.** There is no pause key until M4. While paused, the line is hidden by design |
| Stremio quit and restarted (best effort) | **Pass.** Marquee retried through "connection refused" and was streaming again about 14 s after the drop. Playback never visibly stopped, because the buffer covered the gap. It didn't recreate the stream |

## Bugs the runs found (all fixed on the branch before these results)

| Found | Fix |
|---|---|
| "Buffering…" showed while the video still played: network retries were counted as starvation | The line follows real starvation: a sample request or seek waiting on the pump for 1 s while not paused |
| In a real stall, Media Foundation raised no buffering event, and the line came about 9 s late or never | The engine's own starvation signal; a seek stuck behind the network counts too |
| ← / → pressed during a stall replayed one by one after recovery | Presses add up to one cumulative target, issued once the in-flight seek lands |
| Auto-HDR thought HDR was on when Windows' "user enabled" flag was set while the display was in SDR mode | HDR counts as on only when the display's active colour mode is HDR. Verified: it switched on, DV logo shown, restored off on close |

## Notes

- **A locked or remote session invalidates visual runs.** Windows pauses playback and refuses the HDR switch (`ERROR_ACCESS_DENIED`).
  Marquee handles that gracefully: it plays on without HDR.
- **Known and deferred to M4:** after a stall, the picture can briefly show the earlier seek's target (about 44 ms) before landing on the
  latest one.
