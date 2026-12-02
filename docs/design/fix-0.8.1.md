# 0.8.1: a fix release

The owner's pick after 0.8.0 ("Fix release first"). It is small, with no new features. Three items:

| # | Item | Why |
|---|---|---|
| F1 | MPEG-TS seeks land at or before the target | Found in the M8 agent runs. A seek to 30 s landed at 33.6 s and 38.8 s, so ← can land forward. There since M1 |
| F2 | The `Release` workflow: actions off Node 20, and the Inno Setup version pinned | GitHub forces Node 20 actions onto Node 24 and will drop Node 20. The runner's Inno version can't be read from its files, so the check only warns |
| F3 | The two Minors from the dev-driver re-review | A timed-out `dev-run.ps1` idles 15 s before closing the app; a failing step during `snap` leaves the player paused |

Left out: the installer checkbox alignment (open-items, M5). The only checkbox, "Launch Marquee", is on the page after a real install. A real install runs `--register` from a Release build, which an agent must never do on the owner's machine, so it can't be reproduced or checked unattended. It stays an owner item.

## F1: MPEG-TS seeks

**Today.** `MediaDemuxer.Seek` calls `av_seek_frame(-1, ts, AVSEEK_FLAG_BACKWARD)`. Matroska and MP4 seek through an index of keyframes. MPEG-TS has no index, so FFmpeg searches for a byte position by timestamp and lands on whatever packet is there. The pump's `SeekGate` then drops packets until the first video keyframe, which is the next one *after* the target.

**Change.** Correct the landing inside `MediaDemuxer.Seek`, for MPEG-TS only:

```mermaid
flowchart TD
    A["Seek(target)"] --> B["seek point p = target"]
    B --> C["av_seek_frame(p, BACKWARD)"]
    C --> D{"MPEG-TS with a video stream?"}
    D -- no --> Z["done: reading starts here"]
    D -- yes --> E["read ahead to the first video keyframe K<br/>(read packets are kept for replay)"]
    E --> F{"K ≤ target, or p is 0,<br/>or the step budget is spent?"}
    F -- yes --> Z2["done: replay the kept packets, then read on"]
    F -- no --> G["drop the kept packets;<br/>p = p − step, step doubles"]
    G --> C
```

- **The packets read while probing are not thrown away.** Packets read on the last, accepted pass are kept and served by the next reads, using the same kept-packet replay the D7 peek uses. A pass that is retried drops its packets.
- **Bounds:**
  - the first step is 2 s, doubling after each pass;
  - p never goes below 0;
  - at most 6 passes;
  - the probe reads at most 64 MiB per pass.

  Past any bound, the last pass is accepted as it is. It is never worse than today.
- **Unchanged:**
  - the interrupt protocol. A probe read that is interrupted throws `ReadInterruptedException`, exactly like an interrupted seek, and leaves the demuxer needing a Seek;
  - the must-seek guard;
  - generations;
  - `SeekGate`, which still reports the first video keyframe as the start, now at or before the target.
- **Audio-only TS and every other container are untouched.**
- **Tests:** deterministic Core tests on a synthetic long-GOP MPEG-TS clip made by the ffmpeg CLI.
  - A seek between keyframes lands on the keyframe at or before the target.
  - A target before the first keyframe lands at the start.
  - The packets after the landing are complete, none lost or repeated across the replay.
  - An interrupted probe throws and needs a seek.
  - Matroska seeks are unchanged.
- **App check:** a scripted Debug run on SDR TS files: `seek 30`, then a back skip, each landing at or before its target.

## F2: the `Release` workflow

- `actions/checkout@v4` becomes `@v7`, and `actions/setup-dotnet@v4` becomes `@v6`. Both now run on `node24`. Check each major version's release notes for breaking changes that touch this workflow.
- **Pin Inno Setup:**
  - read the installed version from its uninstall registry entry (`DisplayVersion` of `Inno Setup 6_is1`, under HKLM or HKCU, 64- or 32-bit view);
  - fall back to the file versions;
  - **fail** the run when the version can't be read or isn't 6.7.x.
- **Verify:** the workflow's `test` job runs on a branch push or `workflow_dispatch` (if it has one), and the full release path runs on the 0.8.1 tag. A failure there leaves only a draft, which is safe.

## F3: dev-driver Minors

- `dev-run.ps1`: on a timeout, close the window first; don't idle in `WaitForExit` before it.
- `DevStop`: if the script stops while a `snap` step had paused a playing player, resume it.
