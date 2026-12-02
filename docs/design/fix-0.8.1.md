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

### Build notes (F1)

Readings of the text above made while building `MediaDemuxer.Seek`. Where one differs from the text, this list wins.

- **The end of the stream before any keyframe counts as a keyframe after the target**, so the pass steps back. The flowchart's
  `K ≤ target` is false with no K. A seek past the last keyframe then lands on it (Review Focus 5 read "accept the last pass";
  the seek still always completes).
- **Data FFmpeg can't parse counts as a bound.** A probe read that FFmpeg fails with no source failure behind it ends the probe, and
  that pass is taken as it is. Source failures still throw.
- **The probe stream is the lowest-index video stream that is active and not an attached picture**: the stream the pump's
  `SeekGate` anchors on. A video stream the pump turned off is never probed (it would never deliver a keyframe).
- **The 64 MiB is counted in source bytes read** during the pass (the AVIO bridge's count), not in kept packet bytes, because
  discarded streams are read but never kept. A pass stops after the read that reaches it, so it reads about 64 MiB at most (one
  packet read over). The accepted pass's kept packets sit outside the pump's byte accounting until the pump drains them, at once.
- **"p never goes below 0" is read as the media's start.** The target is in stream time, and a TS can start far above 0 (an
  `.m2ts`, a capture, a cut). A step that would reach `StartTime` or go below it seeks to 0 instead, which FFmpeg's timestamp search
  turns into the data start, and that pass is the last. Not to `StartTime` itself: it comes from presentation times, and with
  B-frames the first keyframe's DTS is below it, so a seek there lands after that keyframe. A target before the first keyframe
  takes at most two passes when it is within 2 s of the media's start; further in, one more pass per doubling needed to reach the
  start (3 passes up to 6 s in, 4 up to 14 s, 5 up to 30 s), and 6 at most.
- **A retried pass whose FFmpeg seek fails (not an interrupt) falls back:** the seek goes back to the previous pass's point and
  reading goes on from there, with nothing kept, as a seek without the probe would. An interrupt still throws.
- **Early-out: a pass stops as soon as a packet of the probe stream decodes after the target** (its DTS, else its PTS), or at
  the stream's first keyframe after the target. Any later keyframe's PTS is at least that DTS, so it would be after the target too.
  A pass with no keyframe at or before the target by then is too late and is dropped, having read up to about the target, not up
  to the next keyframe (up to a GOP).
- **"K" is the last keyframe at or before the target, not the first one the pass meets.** The accepted pass reads on to that
  stop (at most up to about the target, which playback reads next anyway) and lands on the newest keyframe at or before the
  target it met. Taking the first one made a forward skip land behind the playing position on a TS with uneven GOPs (scene
  cuts): with keyframes at 19.4, 23.4 and 33.8 s, a pass from 17.4 s met 19.4 first, though the target 31.4 was past 23.4.
- **What the replay keeps of the accepted pass:** the probe stream's packets from the landing keyframe on (its packets before it
  are dropped, else the pump would take an earlier keyframe as the start), and every other stream's packets from the pass's
  start. Audio is kept, not cut at the landing: an audio packet's place in the file is not its time (TS muxers put audio ahead
  of or behind its video), and `SeekGate` drops or trims audio before the start by its time. Subtitle packets are kept because
  a display set can span the landing.

## F2: the `Release` workflow

- `actions/checkout@v4` becomes `@v7`, and `actions/setup-dotnet@v4` becomes `@v6`. Both now run on `node24`. Check each major version's release notes for breaking changes that touch this workflow.
- **Pin Inno Setup:**
  - read the installed version from its uninstall registry entry (`DisplayVersion` of `Inno Setup 6_is1`, under HKLM or HKCU, 64- or 32-bit view);
  - fall back to the file versions;
  - **fail** the run when the version can't be read or isn't 6.7.x.
- **Verify:** the workflow's `test` job runs on `pull_request` and `workflow_dispatch` (there is no branch-push trigger), so open the PR and get it green before tagging. The `release` job, with the Inno check, runs only on a `v*` tag. A failure there leaves no release (the draft is made by the job's last step), so nothing is published; fix it, delete the tag and tag again.
- **Build note (F2): the Inno check rests on the registry entry.** On the runner image ISCC.exe carries no version resource (v0.8.0's run warned that the version could not be read), so the uninstall entry's `DisplayVersion` is what the check reads; the file versions stay as a fallback only.

## F3: dev-driver Minors

- `dev-run.ps1`: on a timeout, close the window first; don't idle in `WaitForExit` before it.
- `DevStop`: if the script stops while a `snap` step had paused a playing player, resume it.
