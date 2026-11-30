# M3 spike: audio-track switching and app-presented cues

Task 1 of M3. These findings bind Tasks 5 to 7. The kept characterization tests are in
`tests/Marquee.Core.Tests/Playback/MfBehaviourSpikeTests.cs`. Each one writes its full event timeline to the test output.
Task 5 verified the switching findings end to end through `MarqueeSource` in
`tests/Marquee.Core.Tests/Playback/AudioSwitchTests.cs`, and removed the four spike tests those re-assert. The Evidence
column names where each finding is asserted now.

**Setup.** A hand-built `MediaStreamSource` serves preloaded packets of the synthetic many-tracks clip:
- one video descriptor (HEVC) and two `AudioStreamDescriptor`s (the clip's two AAC tracks, which route compressed on every machine);
- the descriptors are named, and their languages differ, so requests and `AudioTracks` entries can be matched to them;
- it is wrapped in a `MediaPlaybackItem` and played in a muted frame-server `MediaPlayer`;
- a Starting with a position is answered like `MarqueeSource` answers it: with a deferral completed from another thread, reporting
  the keyframe at or before the position.

The test process has no UI or STA thread. Every thread involved, the test's and Media Foundation's, was MTA. This is asserted for
the cue events and logged for the rest.

## Verdict: recipe (b). Media Foundation drives the switch

Setting `item.AudioTracks.SelectedIndex` is the whole app-side job. Media Foundation then runs a seek-like sequence by itself.
The order is asserted. The spike verified it with a rig that serves both audio descriptors; Task 5 verified it with
`MarqueeSource`'s single live lane (see "Verified end to end"):

```
app                      Media Foundation                        MediaStreamSource (Marquee)
 │ SelectedIndex = i ──►  │                                        │
 │ ◄── SelectedIndexChanged                                        │
 │                        │ ── Starting(P) ─────────────────────►  │  old descriptor still IsSelected: seek
 │                        │ ── SampleRequested(video, OLD audio) ► │  may come: served from the new start
 │                        │ ── SwitchStreamsRequested(old, new) ─► │  record the new lane
 │                        │ ── Starting(P) ─────────────────────►  │  new descriptor IsSelected: seek + swap lane
 │                        │ ── SampleRequested(video, NEW audio) ► │  only the new descriptor from here on
```

- P is the playback position when the selection was made. Both Startings carry the same P while playing (asserted).
- Nothing threw anywhere, so there were no HRESULTs to record. Every kept test asserts this.
- Recipe (a), "select, then the app re-seeks", isn't needed. Its re-seek doesn't work as one anyway: re-setting an unchanged
  position is a no-op (asserted, see the table below).
- Recipe (c), one descriptor per distinct format, isn't needed. **Not BLOCKED.**

### Calls for Task 5, in order

| # | Where | Call |
|---|---|---|
| 1 | App (UI) | `item.AudioTracks.SelectedIndex = i`. No re-seek. |
| 2 | `Starting` #1 (position P) | A normal seek with the current lane. The old descriptor is still `IsSelected`. |
| 3 | `SwitchStreamsRequested` | Map `NewStreamDescriptor` to its stream and record it as the lane for the next seek. Complete the deferral at once, or take none. |
| 4 | `Starting` #2 (position P) | The seek that swaps the lane: `SetActiveStreams`, PCM decoder flush or create, demuxer seek. The new descriptor is `IsSelected`. |
| 5 | `SampleRequested` | Requests come only for the new audio descriptor (plus video). |

Two robust ways to choose the lane at step 4:
- the lane recorded at step 3;
- the audio descriptor whose `IsSelected` is true at each Starting with a position.

## Observations

The **Evidence** column says where each finding comes from:
- **asserted (test name)**: a kept assertion in that test of `MfBehaviourSpikeTests`. All three kept tests also assert that no
  WinRT call or handler in the rig threw.
- **asserted (AudioSwitchTests: test name)**: asserted end to end through `MarqueeSource` (Task 5), on a real
  `MediaPlaybackItem` in a muted frame-server player.
- **logged**: shown in every kept test's timeline, but not asserted.
- **exploratory**: seen in an exploratory run, not kept.

### Audio tracks

| Question | Observed | Evidence |
|---|---|---|
| Which `AudioTracks` entry is selected first? | Index 0, **the first-added audio descriptor**. | asserted (AudioSwitchTests: The_ranked_pick…) |
| `AudioTracks` order and fields | They come in the order the descriptors were added. `Name` and `Language` are the descriptor's; `Id` is "1", "2"; `Label` is empty. | Order and `Name`: asserted (AudioSwitchTests: The_ranked_pick…). `Language`, `Id`, `Label`: exploratory since Task 5 (the spike test that asserted them was removed) |
| Is the unselected descriptor asked for samples? | No: 0 requests over 2 s of content. | asserted (AudioSwitchTests: The_ranked_pick…, and in every generation of Switching_while_playing…) |
| Track-list events | `AudioTracksChanged(Reset)` and `SelectedIndexChanged → 0` fire before `MediaOpened`. | logged |
| Does `SwitchStreamsRequested` fire on `SelectedIndex = 1`? | **Yes**, old = the first descriptor, new = the second. The same happens when switching back. | asserted (AudioSwitchTests: Switching_while_playing…, there and back) |
| Does `Starting` fire by itself? | **Yes, twice.** #1 sees the old selection and #2 the new one. Both carry the same position while playing. | asserted (AudioSwitchTests: Switching_while_playing…: Starting #1 in the generation before the swap, landing on the same start, and the selected descriptor checked at every seek) |
| Do requests for the old descriptor stop? | After Starting #2, yes: no request for it to the end of the clip. | asserted (AudioSwitchTests: Switching_while_playing…) |
| Old-descriptor requests between Starting #1 and the switch event | They **may** come (from the new start): seen in every run, but they depend on thread scheduling. `MarqueeSource` serves them from the old lane in Starting #1's generation. | logged (also in AudioSwitchTests' timelines) |
| A seek after the switch | A normal Starting with a position, and only the new descriptor is asked. | asserted (AudioSwitchTests: Switching_while_paused…, its last step) |
| An old-descriptor request pending across the switch | Media Foundation doesn't wait for it: the switch completed while it was held. Answering it late with no sample and completing its deferral threw nothing. | asserted (A_held_request…) |
| The same, answered late **with** a sample | Threw nothing, changed nothing. | exploratory |
| Does a late null end the old descriptor for good? | No: switching back later played it. So `MarqueeSource`'s "stale request → null sample" is safe for a deselected descriptor. | asserted (A_held_request…) |
| `Position = Position` with the position unchanged (paused, so frozen) | **A no-op.** `SeekCompleted` fires, and no Starting with a position comes before it, nor before the next resume Starting. | asserted (Reseeking_to_the_unchanged_position…) |
| A seek 0.5 s away | A normal Starting with a position, before `SeekCompleted`. | asserted (Reseeking_to_the_unchanged_position…) |
| `Position = Position` while playing (moved by a few ms); seeks 0.1 s away | Also a no-op; seeks 0.1 s away give normal Startings. | exploratory |
| An app re-seek right after the selection | Harmless but redundant: `SeekCompleted` first, with no Starting, then Media Foundation's own switch sequence. | exploratory |
| Selecting before `Play()` (after `MediaOpened`) | Works, but costs the switch sequence as playback starts. **Add the ranked pick as the first audio descriptor instead.** | Exploratory since Task 5 (its spike test was removed). The ranked pick added first plays without a switch: asserted (AudioSwitchTests: The_ranked_pick…) |
| Selecting while paused | **No switch until `Play()`.** At `SelectedIndexChanged`, and again at a paused re-seek's `SeekCompleted`, there was no switch event and no request on the new descriptor. The switch event came after the `Play()` call. (The controller's ruling: a paused switch takes effect on Play.) | At `SelectedIndexChanged` (no switch, still Paused) and the switch after `Play()`: asserted (AudioSwitchTests: Switching_while_paused…). The paused re-seek: exploratory since Task 5 (its spike test was removed) |
| Selecting while paused, then a paused seek to a different position | After `SelectedIndexChanged`, the switch ran at once and the player stayed Paused, but Starting #2 carried the **pre-seek** position. A seek sent before `SelectedIndexChanged` ran with the old selection, and no switch followed while paused. | exploratory |

### App-presented cues (`TimedMetadataTrack("s", "en", Subtitle)`)

Each cue is placed relative to a frozen position: paused, after a seek that lands on a keyframe. So machine speed can't change
which cues enter.

| Question | Observed | Evidence |
|---|---|---|
| Adding the track | `MediaSource.ExternalTimedMetadataTracks.Add` before building the `MediaPlaybackItem` works. `item.TimedMetadataTracks.Count` is 1 at `MediaOpened`. | asserted (App_presented_cues…) |
| `SetPresentationMode(0, ApplicationPresented)` | Works after `MediaOpened`. `GetPresentationMode(0)` then reports it. | asserted (App_presented_cues…) |
| `PresentationModeChanged` | Disabled → ApplicationPresented. | logged |
| `AddCue` off the UI thread | **Works** from the test thread, from a dedicated `Thread` that didn't create the track, and from `Task.Run`. Every cue was presented. This proves MTA cross-thread use (the pump-thread case), but nothing about a track created on an STA/UI thread: the test process has none. | asserted (App_presented_cues…) |
| Do `CueEntered`/`CueExited` fire in frame-server mode? | **Yes**: every cue enters and exits, in media-time order, on MTA threads. | asserted (App_presented_cues…) |
| Timing of the events | Within a few ms of each cue's start and end positions. | logged |
| A cue added after its start, before its end | It enters: C (P−0.5 to P+1.5 s), added while paused at P, entered. | asserted (App_presented_cues…) |
| The same, added while playing | It enters at once. | exploratory |
| A cue added after its end | It doesn't enter on that pass: D (P−0.8 to P−0.4 s). It entered once a backward seek played past it again. | asserted (App_presented_cues…) |
| Cues after a backward seek | Cues already shown enter again (A, B, C). A cue added after the seek, ahead of the position, enters (E). The order was exactly A, E, B, D, C. | asserted (App_presented_cues…) |
| Not observed | Whether `CueExited` fires for a cue that is active when a seek moves away from it. | — |

## Verified end to end (Task 5): the single live lane

The rig serves **both** audio descriptors from preloaded packets, and every Starting repositions both cursors. `MarqueeSource`
has only one live audio lane in the demuxer and `PacketPump`. `AudioSwitchTests` exercises that path end to end, with PCM to
PCM (no Dolby decoder) and with this machine's routes (compressed to compressed where the Dolby decoder is present):
- the lane swap at Starting #2, and switching back (a decoder used before is flushed in the swap);
- old-descriptor requests in Starting #1's generation, served from the old lane and made stale by Starting #2;
- the PCM decoder flush inside the switch's seek, with PCM trimmed at the start;
- a switch while paused (on `Play()`), and a switch whose first seek is held behind a stalled source.

Samples are told apart by the pump generation they were queued in. Nothing of the old track was served from the swapping
seek's generation on, and its first video sample was a keyframe at the reported start.

## What this means for Tasks 5 to 7

| Task | Consequence |
|---|---|
| 5 (switching) | Use recipe (b). The app only sets `SelectedIndex`, with no Marquee re-seek. Swap the lane in the seek of Starting #2, the one after `SwitchStreamsRequested`, where the new descriptor `IsSelected`. Starting #1 is an ordinary seek with the old lane, and old-descriptor requests may come before the switch event. Answering stale old-descriptor requests with null is safe. M2's seek rules apply to both Startings unchanged. Done and verified end to end (see above). |
| 5 (Open) | Add the ranked pick as the **first** audio descriptor, so it is selected without a switch. |
| 5/6 (paused) | Per the controller's ruling, a switch while paused takes effect on `Play()`, which is what Media Foundation does by itself. Don't force it with a paused seek (exploratory: racy, and it reports the pre-seek position). |
| 6/7 (subtitles) | `AddCue` can be called from the pump thread's handler, with no UI-thread marshalling, in this environment. Windows does the cue timing after seeks and pauses. A cue that arrives late (after its start, before its end) still shows; one that arrives after its end doesn't. The overlay must expect `CueEntered` again for the same cue after a backward seek. It must marshal `CueEntered`/`CueExited` to the UI thread itself, because they come on Media Foundation threads. |
