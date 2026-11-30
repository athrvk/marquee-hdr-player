# Marquee M3: Tracks and Subtitles Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans
> to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Marquee picks audio and subtitle tracks by itself, shows text subtitles as plain white text, and lets the owner switch
either from an `A` panel. Audio switches by re-seeking in place.

**Architecture:**
- Pure Core logic (`TrackCatalog`, `TrackRanking`, `TrackSelection`) decides the tracks.
- `MarqueeSource` exposes one audio descriptor per playable track. It swaps the live audio lane inside a pump seek, and streams text
  subtitle cues from new pump **sink lanes**.
- The app adds the cues to `TimedMetadataTrack`s in `ApplicationPresented` mode, and draws them in its own overlay.

**Tech Stack:** .NET 10, WinUI 3 (Windows App SDK 1.8), Media Foundation `MediaStreamSource` and `MediaPlaybackItem`, FFmpeg 8 via
FFmpeg.AutoGen, and xUnit.

**Spec:**
- M3 design (approved): `docs/superpowers/specs/2026-11-30-marquee-m3-tracks-subtitles-design.md`.
- Binding design: `docs/superpowers/specs/2026-11-29-marquee-playback-design.md`, the sections "Conventions (automatic choices)" and
  the UI table. If the two disagree, the binding design wins.

## Global Constraints

- **The repo's rules** (`AGENTS.md`) bind every task, especially:
  - the engine invariants (threads, interrupt protocol, generations, 0-based timeline, starvation);
  - "no timing-sensitive tests" (a HARD RULE).
- **Commits:**
  - Work on branch `m3-tracks-subtitles`, with local commits per task.
  - No `Co-Authored-By` or AI-attribution lines.
  - Never push. Run the repo-hygiene check (`.claude/skills/repo-hygiene`) before committing.
- **.NET SDK:** the .NET 10 SDK's `dotnet.exe`, by its full path, if the one on PATH has no SDK (see AGENTS.md). Build with `dotnet build Marquee.sln -c Debug`, and
  test with `dotnet test tests/Marquee.Core.Tests -c Debug`.
- **Test runs:**
  - A task passes only with **0 skipped**.
  - **Never run two test runs at once**: they collide on the generated clips.
- **Display safety:** never toggle Windows HDR. Unattended app launches use SDR clips only.
- **Threads:**
  - Only the pump thread calls the demuxer and the decoders, the PCM and subtitle decoders included. A decoder created at Open is
    handed to the pump and never touched by any other thread afterwards.
  - Decoders are found by codec **id**, not by name.
- **Language:** the Windows display language, compared on its ISO 639 primary language. Two-letter, three-letter terminology and
  three-letter bibliographic codes are the same language.
- **Untagged tracks** (`und` or missing):
  - In audio ranking rule 1 they are neutral.
  - In the subtitle rule, untagged chosen audio counts as the user's language.
- **Audio ranking:** the first rule that separates the candidates wins.
  1. Language matches the user's (if none match, keep all).
  2. Not commentary and not audio description (by flag, or by the whole words "commentary", "description" or "AD" in the title).
  3. Playable with objects (E-AC-3 JOC **while the Dolby decoder is present**), then Atmos, then more channels, then higher bitrate.
  4. The default flag.
  5. The lowest stream index.
- **Subtitle rule:**
  - If the chosen audio is in the user's language, subtitles are off, except a **forced** track in the user's language, which is on.
  - Otherwise, turn on a track in the user's language: prefer regular over SDH, and never pick a forced-only track. If there is
    none, subtitles stay off.
  - Forced and SDH also come from the title words "forced", and "SDH", "CC" or "hearing impaired" (whole words, case-insensitive).
- **Subtitles follow the audio until the user picks:**
  - Each audio switch re-runs the subtitle rule.
  - After an explicit subtitle pick (a track or Off), that pick sticks for the rest of the playback.
- **Plain-text subtitles:**
  - Strip ASS `{…}` blocks.
  - `\N` and `\n` become a line break; `\h` becomes a space.
  - Strip `<i>`, `<b>`, `<u>` and `<font …>` tags.
  - Collapse runs of whitespace within a line, and drop a cue that ends up empty.
  - Show at most 2 lines.
- **Cue timing:**
  - Start is the packet timestamp minus `StartPosition`.
  - A cue with no duration lasts until the next cue on its track, capped at **10 s**.
  - De-duplicate on (track, start, text).
- **Text subtitle codec ids:** `AV_CODEC_ID_SUBRIP`, `AV_CODEC_ID_SRT`, `AV_CODEC_ID_ASS`, `AV_CODEC_ID_SSA`, `AV_CODEC_ID_WEBVTT`,
  `AV_CODEC_ID_MOV_TEXT`, `AV_CODEC_ID_TEXT`. Every other subtitle codec is an image track.
- **The subtitle look:** the M1 overlay-check style. White at about SDR reference white, with a subtle shadow and no box, at the
  bottom centre. Never HDR peak.
- **The panel:**
  - A sheet on the right with AUDIO, then SUBTITLES (Off first), and a tick on the current choice. It fades over 150–250 ms.
  - `A` toggles it, and Esc closes it. While it's open, the arrow keys move and Enter picks; outside it, the arrow keys keep their M2
    meaning.
  - The mouse picks too. A pick closes the panel, and picking the current choice does nothing. The panel never pauses playback.
- **No picture subtitles:** a file whose subtitles are all images shows one muted line, "Picture subtitles aren't supported yet".
- **A source that can't seek** gets only the chosen audio descriptor. The panel lists only that audio track; subtitles still switch.

## Review Focus

1. **Switching audio while paused, or during a network stall:** it must land at the new start, stay paused if it was paused, never
   serve the old track's samples, and never hang. → Task 5 tests.
2. **Seeking backward past cues already shown:** each cue shows once per pass, never twice at the same time, and never goes stale.
   → Task 6 de-dup test, and Task 7 overlay test.
3. **A file whose only subtitles are images, or that has no audio at all:** the panel still opens, with no crash and no empty
   AUDIO list shown as broken. → Task 8 tests on the catalog's panel model.
4. **Mixed-case or bibliographic language tags** (`ENG`, `ger`, `fre`, `en-US`): they rank as the user's language. → Task 2 tests.
5. **A file with several tracks in the same language and format:** the panel labels stay distinguishable (the title is appended
   when it differs). → Task 2 label test.

---

### Task 1: Spike: how Media Foundation switches audio tracks and presents cues

This is throwaway learning, but its findings bind Tasks 5 to 7. It needs no TDD. Spike tests that are kept still fall under the
hard rule: ≥ 30 s hang guards and no timing asserts.

**Files:**
- Create: `tests/Marquee.Core.Tests/Playback/MfBehaviourSpikeTests.cs` (kept as characterization tests if they're useful; otherwise
  deleted in Task 5)
- Create: `docs/superpowers/m3-spike.md` (the findings)

- [ ] **Step 1:** Using the existing `SyntheticClips.ManyTracksMkv()` (7 audio tracks, 5 SRT tracks), build a minimal
  `MediaStreamSource` in a test, in frame-server mode, muted. Give it one video descriptor and **two** `AudioStreamDescriptor`s
  (two of its tracks, routed as today), fed straight from a demuxer. Wrap it in a `MediaPlaybackItem` and play it.
- [ ] **Step 2:** Record:
  - which `AudioTracks` index Media Foundation selects first;
  - whether `SampleRequested` ever comes for the unselected descriptor;
  - what happens on `item.AudioTracks.SelectedIndex = 1`: does `MediaStreamSource.SwitchStreamsRequested` fire (with which old and
    new descriptors), does `Starting` fire by itself, and do requests for the old descriptor stop?
  - whether a following `session.Position = session.Position` triggers a normal `Starting` with a position.
- [ ] **Step 3:** Add a `TimedMetadataTrack("s", "en", TimedMetadataKind.Subtitle)` to `item.Source.ExternalTimedMetadataTracks`.
  Call `item.TimedMetadataTracks.SetPresentationMode(0, TimedMetadataTrackPresentationMode.ApplicationPresented)`. Add two
  `TimedTextCue`s, one of them **from a worker thread**, and record:
  - whether `AddCue` from a non-UI thread works;
  - whether `CueEntered` and `CueExited` fire, in media-time order;
  - whether cues added after a seek still enter.
- [ ] **Step 4:** Write `docs/superpowers/m3-spike.md`: the observations, and the switching recipe Task 5 will use, one of:
  - (a) select the track, then Marquee re-seeks to the current position;
  - (b) Media Foundation drives the switch through `SwitchStreamsRequested` and `Starting`;
  - (c) the fallback from the M3 design: one descriptor per distinct format.

  **If Media Foundation won't switch audio tracks on a `MediaStreamSource` at all, stop and report BLOCKED.** The controller brings
  it to the owner.
- [ ] **Step 5:** Commit: `git commit -m "spike: Media Foundation audio-track switching and app-presented cues"`.

**Interfaces:** it produces only the recipe in `m3-spike.md`.

---

### Task 2: Track model: catalog, language matching, ranking, selection

**Files:**
- Create: `src/Marquee.Core/Tracks/LanguageTag.cs`, `TrackCatalog.cs`, `TrackRanking.cs`, `TrackSelection.cs`
- Modify: `src/Marquee.Core/Playback/PlaybackEnvironment.cs`
- Test: `tests/Marquee.Core.Tests/Tracks/LanguageTagTests.cs`, `TrackRankingTests.cs`, `TrackSelectionTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record PlaybackEnvironment(bool DolbyVisionInstalled, bool DolbyDecoderPresent, string PreferredLanguage = "en")`.
    `DetectAsync` fills `PreferredLanguage` from `Windows.System.UserProfile.GlobalizationPreferences.Languages[0]`, falling back to
    `"en"`, and never throws.
  - `public static class LanguageTag`:
    - `string? Primary(string? tag)`: returns the 2-letter primary, lower-case; `"und"`, empty or unknown gives `null`;
    - `bool Same(string? a, string? b)`;
    - `string DisplayName(string? tag)`: the language's name in the display language, or "Unknown".
    It covers ISO 639-1, 639-2/T and 639-2/B, through `CultureInfo` plus a bibliographic alias table for: alb, arm, baq, bur,
    chi, cze, dut, fre, geo, ger, gre, ice, mac, mao, may, per, rum, slo, tib, wel.
  - `public sealed record AudioTrack(int StreamIndex, string? Language, string Label, string CodecName, int Channels, bool IsAtmos,
    bool PlaysObjects, bool IsCommentary, bool IsDefault, long BitRate)`.
  - `public sealed record SubtitleTrack(int StreamIndex, string? Language, string Label, bool IsForced, bool IsSdh, bool IsDefault)`.
  - `public sealed record TrackCatalog(IReadOnlyList<AudioTrack> Audio, IReadOnlyList<SubtitleTrack> Subtitles, int ImageSubtitleCount)`,
    with `static TrackCatalog From(IReadOnlyList<StreamInfo> streams, bool dolbyDecoderPresent)`.
    - Atmos is E-AC-3 with profile 30, or TrueHD whose title contains "Atmos".
    - `PlaysObjects` is E-AC-3 Atmos while the Dolby decoder is present.
    - `From` lists **every** audio stream. The playable filter is applied later by `MarqueeSource` (Task 4).
  - `public static class TrackRanking`:
    - `IReadOnlyList<AudioTrack> RankAudio(IReadOnlyList<AudioTrack> audio, string userLanguage)`;
    - `SubtitleTrack? PickSubtitle(AudioTrack? chosenAudio, IReadOnlyList<SubtitleTrack> subs, string userLanguage)`.
  - `public sealed class TrackSelection`, a UI-free state machine. Its constructor takes `(TrackCatalog, string userLanguage, AudioTrack? initialAudio)`, and it has:
    - `AudioTrack? Audio`, `SubtitleTrack? Subtitle`, `bool SubtitleExplicit`;
    - `SubtitleTrack? PickAudio(AudioTrack a)`: re-runs the subtitle rule unless `SubtitleExplicit`, and returns the new subtitle;
    - `void PickSubtitle(SubtitleTrack? s)`: sets `SubtitleExplicit = true` (a null pick means Off).
- **Labels:**
  - Audio: `"{Language} · {Format}"`. The format is "Dolby Atmos" (Atmos), "Dolby Digital Plus 5.1", "Dolby Digital 5.1", "TrueHD
    7.1", "DTS 5.1", "AAC 2.0", "FLAC 2.0", "Opus 2.0", or else `"{codec} {ch}"`, with channels shown as `2.0`, `5.1` (6) or `7.1` (8).
    " · Commentary" or " · Description" is appended for those.
  - Subtitles: `"{Language}"`, plus " (SDH)" or " (Forced)".
  - When two labels in one list collide, append ` · {title}` if the titles differ, else ` · #{n}` in stream order.

- [ ] **Step 1: Write the failing tests.**
  - **`LanguageTagTests`:**
    - `Same("eng","en")`, `Same("ENG","en-US")`, `Same("ger","de")`, `Same("fre","fra")`, `Same("chi","zh")`, `Same("rus","ru")`,
      `Same("jpn","ja")` and `Same("spa","es")` are all true;
    - `Primary("und")` is null, and so is `Primary(null)`;
    - `Same("eng","fr")` is false.
  - **`TrackRankingTests`:**
    - **The binding test case:** six Russian AC-3 tracks (2/6/2/6/2/6 ch, index 1 default) and an English E-AC-3 Atmos track at
      index 7, user "en", decoder present → index 7 first.
    - E-AC-3 JOC 5.1 beats TrueHD Atmos 7.1 when the decoder is present. With it absent, TrueHD 7.1 wins on channels.
    - A commentary track, by flag and separately by the title "Director's Commentary", ranks below the main track in the same
      language. The title "BAD Audio" is **not** commentary, because AD must match as a whole word.
    - An untagged track is kept when no track matches the user's language.
    - With everything else equal, the default flag wins; with no default, the lowest index wins.
  - **Subtitle rule tests:**
    - Own-language audio with a forced English track → that forced track.
    - Own-language audio with only regular tracks → null.
    - Russian audio with English SDH and English regular tracks → the regular one.
    - Russian audio with only an English forced track → null.
    - Untagged audio with an English track → null.
    - Russian audio with no English subtitles → null.
    - A title of "English Forced" with no flag counts as forced.
  - **`TrackSelectionTests`:**
    - Start on English audio, subtitles off. Pick Russian audio → English regular subtitles. Pick Off explicitly, then pick English
      audio, then Russian again → still Off (explicit sticks).
    - **Label collision:** two "English · Dolby Digital 5.1" tracks titled "Main" and "Alt" get distinct labels.
- [ ] **Step 2:** Run `dotnet test tests/Marquee.Core.Tests -c Debug --filter "FullyQualifiedName~Tracks"`. Expected: FAIL (the types
  don't exist yet).
- [ ] **Step 3:** Implement the types above. `PlaybackEnvironment` keeps its two-argument call sites compiling, through the
  defaulted third parameter.
- [ ] **Step 4:** Run the same filter. Expected: PASS. Then run the full suite once: 0 failed, 0 skipped.
- [ ] **Step 5:** Commit: `feat: track catalog, ranking and selection (M3)`.

---

### Task 3: Fixtures for M3

**Files:**
- Modify: `tests/Marquee.Core.Tests/Fixtures/SyntheticClips.cs`
- Test: `tests/Marquee.Core.Tests/Demux/MediaDemuxerTests.cs` (stream-info assertions only)

**Interfaces:**
- Produces `SyntheticClips.MultiLanguageMkv()`. It is HEVC, 8 s, and contains:
  - audio 0: Russian AC-3 2 ch, default;
  - audio 1: Russian AC-3 6 ch;
  - audio 2: English E-AC-3 6 ch;
  - audio 3: English AAC 2 ch, titled "Director's Commentary";
  - subtitle 0: English SRT;
  - subtitle 1: English SRT, titled "English SDH";
  - subtitle 2: English ASS with `{\i1}` and `\N` in the text, flagged forced;
  - subtitle 3: Russian SRT.
  Each subtitle track holds 3 cues with known, distinct text, at 1.0–2.0 s, 3.0–4.0 s and 5.0–6.0 s. The SRT/ASS sources are written
  by the fixture itself.
- Produces `SyntheticClips.H264MovTextMp4()`: H.264 + AAC, 6 s, one English `mov_text` track with the same 3 cue times.
- Produces `SyntheticClips.PgsOnlyMkv()`: HEVC + AAC, 4 s, with one image subtitle track. Use `dvd_subtitle` encoded from a text
  overlay if ffmpeg can't encode PGS; any image subtitle codec id is fine.
- Produces `public static IReadOnlyList<(TimeSpan Start, TimeSpan End, string Text)> MultiLanguageCues(int subtitleOrdinal)`, the
  expected cues for each track (the ASS cue text already in its stripped plain form).

- [ ] **Step 1:** Write a test asserting the probed `StreamInfo` of `MultiLanguageMkv`: languages, titles, forced flag, channels, and
  subtitle codec names.
- [ ] **Step 2:** Run it. Expected: FAIL.
- [ ] **Step 3:** Add the fixtures, following the existing `Generate(...)` pattern.
- [ ] **Step 4:** Run the Demux tests. Expected: PASS with 0 skipped.
- [ ] **Step 5:** Commit: `test: M3 fixtures (multi-language, mov_text, image subtitles)`.

---

### Task 4: Open with the ranked audio, one descriptor per playable track

**Files:**
- Modify: `src/Marquee.Core/Playback/MarqueeSource.cs` (Open, constructor, `ServeAsync`)
- Test: `tests/Marquee.Core.Tests/Playback/TrackOpenTests.cs`

**Interfaces:**
- Consumes `TrackCatalog`, `TrackRanking` and `PlaybackEnvironment.PreferredLanguage` from Task 2, and the fixtures from Task 3.
- Produces:
  - `public TrackCatalog Tracks { get; }`, holding **only playable audio**: compressed, or a PCM decoder that opened at Open;
  - `public AudioTrack? SelectedAudio { get; }` (thread-safe read);
  - `public int AudioDescriptorIndex(int streamIndex)`, the track's position in the descriptor order, which matches
    `MediaPlaybackItem.AudioTracks` per Task 1's findings.
  - `Audio` (`StreamInfo?`) now reports the **currently selected** audio stream.

- [ ] **Step 1: Write the failing tests.**
  - Open `MultiLanguageMkv` with the user language "en" and no Dolby decoder → `SelectedAudio.StreamIndex` is the English E-AC-3
    stream, and `Tracks.Audio` lists all 4.
  - With the user language "ru" → the Russian 6 ch track.
  - **Fall-through:** a `createPcmDecoder` that throws for the English E-AC-3 stream → that stream is left out of `Tracks.Audio`, and
    the next-ranked track is selected.
  - **Playback:** play to the end (the existing `PlayAsync` harness, ≥ 30 s hang guard) → every served audio sample has the selected
    stream's index, and `MediaEnded` comes with no `MediaFailed`.
  - **Can't seek:** a non-seekable source → `Tracks.Audio` holds only the selected track.
- [ ] **Step 2:** Run the new tests. Expected: FAIL.
- [ ] **Step 3: Implement.**
  - Build the catalog, rank it, then create the PCM decoders eagerly for every PCM-routed track. Drop the tracks whose decoder
    throws `NotSupportedException` or `InvalidDataException`, logging each.
  - Add one `AudioStreamDescriptor` per playable track in ranked order, or only the selected one when the source can't seek. The
    selected track must be the one Media Foundation selects first (per the spike).
  - `ServeAsync` maps `request.StreamDescriptor` to its stream index through a dictionary.
  - **The pump holds exactly one audio lane**, for the selected track, as today. The other playable tracks live only in
    `MarqueeSource`, each as a (descriptor, route, decoder) entry. So `SeekGate`, lane ending, overflow, EOF parking, `IsIdle` and
    starvation never see an idle audio lane.
  - Dispose every decoder in `onExit`.
  - **Extra test:** on `MultiLanguageMkv`, seek once mid-file. The first video sample is a keyframe at the reported start, the
    SeekGate fallback is never logged, and playback ends with `EndReason` end-of-stream.
- [ ] **Step 4:** Run `Playback` and `Tracks`, then the full suite once. Expected: 0 failed, 0 skipped.
- [ ] **Step 5:** Commit: `feat: open with the ranked audio track, all playable tracks exposed`.

---

### Task 5: Switch audio by re-seeking in place

**Files:**
- Modify: `src/Marquee.Core/Playback/PacketPump.cs` (an active-audio swap applied inside the seek)
- Modify: `src/Marquee.Core/Playback/MarqueeSource.cs`
- Test: `tests/Marquee.Core.Tests/Playback/AudioSwitchTests.cs`

**Interfaces:**
- Consumes Task 1's recipe (`docs/superpowers/m3-spike.md`) and Task 4's descriptors.
- Produces:
  - **Recipe (b), from the spike (ledger ruling):** Media Foundation drives the switch. The app only sets
    `item.AudioTracks.SelectedIndex = source.AudioDescriptorIndex(streamIndex)`; there is **no app re-seek**, because
    `Position = Position` is a no-op. Media Foundation then sends:
    1. Starting #1 at P, with the old descriptor selected: an ordinary seek on the old lane.
    2. `SwitchStreamsRequested(old, new)`: `MarqueeSource` handles it and records the new lane for the next seek. Its deferral is
       completed at once, or none is taken.
    3. Starting #2 at P, with the new descriptor `IsSelected`: the seek that swaps the lane.

    A stale old-descriptor request is answered with null (safe, per the spike).
  - `internal void SelectAudioForNextSeek(int streamIndex)`: the step-2 handler's core. It throws `ArgumentException` for an unknown
    or unplayable index, and is a no-op for the current one. Tests call it through `SwitchStreamsRequested`, by setting
    `AudioTracks.SelectedIndex` on a real `MediaPlaybackItem`.
  - `event Action<AudioTrack>? AudioSwitched`: raised after the seek that applied the switch has landed.
  - **While paused** (ledger ruling): Media Foundation holds the switch until `Play()`. Marquee doesn't force it.
  - `PacketPump.ReplaceAudioLaneOnNextSeek(PumpStream newLane)`. On the pump thread, inside the seek and under the M2 interrupt
    protocol, it:
    - replaces the single audio lane's `PumpStream` (index, `Convert`, `TrimStart`), and clears and resets the old lane;
    - updates the `SeekGate`'s lane set;
    - calls `SetActiveStreams`, then flushes the new track's decoder.

    `ServeAsync` maps every audio descriptor to the single audio lane, which is live for the selected track only.
- **Invariants:**
  - A sample from the old audio lane is never served after the switch's seek, whatever its generation.
  - The first video sample after the switch is a keyframe at the reported start.
  - Audio before the start is trimmed.

- [ ] **Step 1: Write the failing tests.** All of them run in frame-server mode, assert only content and order, and have ≥ 30 s hang
  guards.
  - Play `MultiLanguageMkv` on the English track. Once N samples have been served, switch to Russian 6 ch per the recipe. Then:
    - every audio sample served after the `AudioSwitched` event has the Russian index;
    - no English sample is served after the seek's `StartReported`;
    - the first video sample after it is a keyframe whose time equals the reported start;
    - playback reaches `MediaEnded`.
  - **Switch while paused:** pause, then set `SelectedIndex`. Wait for `SelectedIndexChanged` (signal). Then:
    - no `AudioSwitched` is raised, and the session is still Paused (both checked at that signal, not after any delay);
    - after `Play()`, `AudioSwitched` comes (signal), and the next audio samples come from the new track.
  - **Switch during a stall:** use `StallableSource` and hold it.
    - Switch and wait (signal) until the seek's interrupt is counted (`StallableSource.Interrupts` grows).
    - Release → the switch lands and is served from the new track.
    - The test never asserts on elapsed time.
  - **Bad index:** `SelectAudioForNextSeek(999)` throws `ArgumentException`.
  - **The ranked pick is selected without a switch:** at `MediaOpened`, `AudioTracks.SelectedIndex` is 0, and no
    `SwitchStreamsRequested` has fired.
- [ ] **Step 2:** Run the tests. Expected: FAIL.
- [ ] **Step 3:** Implement per the recipe, then delete the spike test file unless its tests are worth keeping as characterization
  tests. Record that decision in the report.
- [ ] **Step 4:** Run Playback ×2 (sequentially), then the full suite once. Expected: 0 failed, 0 skipped.
- [ ] **Step 5:** Commit: `feat: switch audio track by re-seeking in place`.

---

### Task 6: Text subtitles out of the pump

**Files:**
- Create: `src/Marquee.Core/Subtitles/SubtitleDecoder.cs`, `SubtitleText.cs`, `SubtitleCue.cs`
- Modify: `src/Marquee.Core/Playback/PacketPump.cs` (sink lanes), `src/Marquee.Core/Playback/MarqueeSource.cs`
- Test: `tests/Marquee.Core.Tests/Subtitles/SubtitleTextTests.cs`, `tests/Marquee.Core.Tests/Playback/SubtitleCueTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record SubtitleCue(int StreamIndex, TimeSpan Start, TimeSpan Duration, string Text)`, with `Start` on the 0-based
    timeline.
  - `public static class SubtitleText`, with `string? ToPlain(string assOrText)`: it returns null when the result is empty, and caps
    the result at 2 lines.
  - `internal sealed unsafe class SubtitleDecoder : IDisposable`:
    - its constructor is `SubtitleDecoder(StreamInfo stream)`, and it opens by codec id;
    - `IEnumerable<(TimeSpan Start, TimeSpan? Duration, string Text)> Decode(DemuxPacket p)`, using `avcodec_decode_subtitle2` with
      each rect's `ass` or `text` passed through `ToPlain`;
    - `Flush()`.
  - A pump **sink lane**: `PumpStream` gets `Action<DemuxPacket>? Sink { get; init; }`. A sink lane never queues, is never waited
    on, never ends a lane, and is excluded from overflow, starvation and the `SeekGate`. After a seek its decoder is flushed.
  - `event Action<SubtitleCue>? SubtitleCueReady` on `MarqueeSource`, raised on the pump thread, de-duplicated on (stream, start,
    text), and with the duration rule applied: none means up to the next cue on that track, capped at 10 s.
    - A cue without a duration is **raised at once** with the 10 s cap. Holding it for the next cue could add it after its start
      time. `CueRouter` (Task 7) shows the newest entered cue, so the next cue replaces it.
    - All text subtitle streams are active in the demuxer.

- [ ] **Step 1: Write the failing tests.**
  - **`SubtitleTextTests`:**
    - `"{\i1}Hello{\i0}\NWorld"` → `"Hello\nWorld"`;
    - `"<i>Hi</i>  there"` → `"Hi there"`;
    - `"{\pos(10,10)}"` → null;
    - three lines are capped to the first two;
    - `\h` becomes a space.
  - **`SubtitleCueTests`:**
    - Open `MultiLanguageMkv` and play it to the end. Each of the 4 subtitle tracks yields exactly its 3 `MultiLanguageCues`, with
      starts within one timestamp tick of the expected values (exact content, not wall time).
    - `H264MovTextMp4` yields its 3 cues.
    - Seek back to 0 after the end → no cue is raised twice.
    - `PgsOnlyMkv` → no cues, `Tracks.ImageSubtitleCount == 1`, and playback still ends normally.
- [ ] **Step 2:** Run the tests. Expected: FAIL.
- [ ] **Step 3:** Implement as above.
- [ ] **Step 4:** Run Playback, Subtitles and Tracks, then the full suite once. Expected: 0 failed, 0 skipped.
- [ ] **Step 5:** Commit: `feat: text subtitle cues from sink lanes`.

---

### Task 7: The app: MediaPlaybackItem, cue tracks, the subtitle overlay

**Files:**
- Create: `src/Marquee.App/SubtitleOverlay.cs`
- Modify: `src/Marquee.App/MainWindow.xaml.cs`, `src/Marquee.App/MainWindow.xaml`
- Create: `src/Marquee.Core/Subtitles/CueRouter.cs` (UI-free, so it can be tested)
- Test: `tests/Marquee.Core.Tests/Subtitles/CueRouterTests.cs`

**Interfaces:**
- Consumes `SubtitleCueReady` (Task 6), `TrackSelection` (Task 2), and Task 1's threading findings for `AddCue`.
- Produces:
  - **`CueRouter`:**
    - its constructor is `CueRouter(IReadOnlyList<SubtitleTrack> tracks)`;
    - `int TrackOrdinal(int streamIndex)`;
    - `void Show(int? streamIndex)`, where null means Off;
    - `bool IsPresented(int streamIndex)`;
    - `event Action<string?>? TextChanged`, fed by `Enter(int streamIndex, string id, string text)` and
      `Exit(int streamIndex, string id)`. Only the presented track changes the text, and an `Exit` for a cue that isn't current is
      ignored.
  - **In the app:**
    - `MainWindow` builds a `MediaPlaybackItem` from `MediaSource.CreateFromMediaStreamSource`;
    - it adds one `TimedMetadataTrack` (`TimedMetadataKind.Subtitle`, with the language tag and label) per text subtitle track, in
      `ApplicationPresented` mode;
    - it adds the cues on the thread the spike found safe;
    - it wires `CueEntered` and `CueExited` into `CueRouter`, and shows the initial subtitle from `TrackSelection`.
  - `SubtitleOverlay` renders `TextChanged` on the UI thread in the global-constraints look. Its z-order is above the status overlay
    and below the panel.

- [ ] **Step 1: Write the failing `CueRouterTests`:**
  - when track A is presented, its enter and exit change the text, while track B's enter changes nothing;
  - switching to B while A's cue is showing clears the text;
  - an `Exit` of a cue that isn't current leaves the text;
  - `Show(null)` clears the text.
- [ ] **Step 2:** Run them. Expected: FAIL. Then implement `CueRouter`, and run them again. Expected: PASS.
- [ ] **Step 3:** Wire up the app. Then smoke-test with the run-marquee skill on an **SDR** copy of `MultiLanguageMkv` (`--log`).
  The app must open and play to the end with no errors, and close cleanly. Subtitles on the screen are checked in Task 8's smoke
  test, where the panel can turn them on. **No HDR toggling.**
- [ ] **Step 4:** Build the solution, then run the full suite once. Expected: 0 failed, 0 skipped.
- [ ] **Step 5:** Commit: `feat: subtitle cue tracks and overlay in the app`.

---

### Task 8: The audio & subtitles panel

**Files:**
- Create: `src/Marquee.App/TrackPanel.cs`, `src/Marquee.Core/Tracks/PanelModel.cs`
- Modify: `src/Marquee.App/MainWindow.xaml.cs`, `src/Marquee.App/MainWindow.xaml`
- Test: `tests/Marquee.Core.Tests/Tracks/PanelModelTests.cs`

**Interfaces:**
- Consumes `TrackCatalog`, `TrackSelection`, `MarqueeSource.AudioDescriptorIndex` and `AudioSwitched` (Task 5), `CueRouter.Show` (Task 7),
  and the switching recipe (Task 1).
- Produces:
  - `public sealed record PanelRow(string Section, string Label, bool Ticked, bool Enabled, object? Choice)`.
  - **`PanelModel`:**
    - `IReadOnlyList<PanelRow> Rows(TrackCatalog catalog, TrackSelection selection, bool canSwitchAudio)`. AUDIO rows come first;
      then SUBTITLES with Off first; then, when there are no text tracks and `ImageSubtitleCount > 0`, a disabled row "Picture
      subtitles aren't supported yet";
    - `int MoveFocus(int current, int delta, IReadOnlyList<PanelRow> rows)`, which skips disabled rows and clamps at both ends.
- **App behaviour:**
  - `A` toggles the panel, and Esc closes it.
  - While the panel is open, ↑ and ↓ move and Enter picks. ← and → are swallowed by the panel, and work as skips again once it's
    closed.
  - A mouse click picks.
  - **A pick:**
    - Picking the current choice closes the panel and does nothing.
    - An audio pick runs `selection.PickAudio`, then sets `item.AudioTracks.SelectedIndex = source.AudioDescriptorIndex(i)` (recipe
      (b): no re-seek), then applies the
      subtitle `PickAudio` returned through `CueRouter.Show`.
    - A subtitle pick runs `selection.PickSubtitle` and `CueRouter.Show`.
    - Every pick closes the panel.
  - The panel fades over 150–250 ms.

- [ ] **Step 1: Write the failing `PanelModelTests`:**
  - `MultiLanguageMkv`'s catalog gives 4 AUDIO rows, then Off plus 4 SUBTITLES rows, with ticks matching the selection;
  - a can't-seek source gives exactly 1 AUDIO row;
  - `PgsOnlyMkv` gives an Off row plus the disabled picture-subtitles row, and `MoveFocus` skips that row;
  - a file with no audio gives no AUDIO section, and nothing throws.
- [ ] **Step 2:** Run them. Expected: FAIL. Then implement `PanelModel`, and run them again. Expected: PASS.
- [ ] **Step 3:** Build `TrackPanel` and the key handling. Then smoke-test on the SDR fixture with run-marquee: open the panel,
  switch audio (the log shows the seek and `AudioSwitched`), switch subtitles (the log shows cues from the new track), and close
  cleanly.
- [ ] **Step 4:** Build the solution, then run the full suite once. Expected: 0 failed, 0 skipped.
- [ ] **Step 5:** Commit: `feat: audio and subtitles panel`.

---

### Task 9: Owner acceptance

**Files:**
- Modify: `.claude/skills/acceptance-checks/SKILL.md` (add the M3 rows)
- Create: `docs/m3-acceptance.md`

- [ ] **Step 1:** Add the M3 checks to the skill's table:
  - **Auto pick:** a multi-language DV + Atmos stream gets English Atmos and no subtitles;
  - **Audio switch:** switch to another track and back. DV stays on, the picture jumps back at most one GOP, and Atmos objects return
    (patterned noise on Dolby's JOC test file);
  - **Subtitles:** on foreign audio they're readable and comfortable over DV;
  - **Panel:** DV stays on and it's comfortable to look at.
- [ ] **Step 2:** The controller runs these with the owner at the PC, unlocked, as the skill says. Record the results in
  `docs/m3-acceptance.md` as tables, with no URLs, device paths or personal details.
- [ ] **Step 3:** Run repo-hygiene, then commit: `docs: M3 acceptance`.
