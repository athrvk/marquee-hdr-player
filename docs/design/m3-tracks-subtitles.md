# Marquee M3: tracks and subtitles (design)

Date: 2026-11-30. Status: **approved by the owner** (2026-11-30). The builder check is done, and its answers are folded in.

This document refines milestone 3 of the binding design,
[playback-design.md](playback-design.md) (2026-11-29). That design keeps its authority: its conventions
(language, audio ranking, the subtitle rule) are restated here only where M3 needs more detail. If the two disagree, the binding
design wins. Record the conflict.

## Intent

On a file with several languages, Marquee picks the right audio and subtitles **by itself** (goal G4). The test case is six Russian
AC-3 tracks plus an English E-AC-3 Atmos track at index 7, played on an English system: Marquee plays English Atmos with no subtitles.

When the automatic choice is wrong, the `A` key opens a panel to switch. The look stays clean and minimal ("simple first, complex
later", owner, 2026-11-30).

**Today:** Marquee plays the audio track flagged as default (else the first one), and drops every subtitle stream in the demuxer.

## Goals

1. **Automatic audio choice:** pick the track using the binding design's ranking, with these additions.
   - **Fall through:** if the chosen track can't be decoded, try the next one in the ranking (M1 carry-over).
   - **Commentary from the title:** a track title containing "commentary", "description" or "AD" counts as commentary or audio
     description, as well as the disposition flag (M1 carry-over). Matching is case-insensitive and on whole words.
   - **Forced and SDH from the title too** *(my call, builder check)*: on subtitle tracks, the whole words "forced" and "SDH", "CC" or
     "hearing impaired" in the title count as forced and SDH, as well as the disposition flags. Many real MKVs mark them only in the
     title. Without this, a forced-only track would be auto-picked as a regular one, and break G4.
2. **Automatic subtitle choice:** follow the binding design's subtitle rule.
   - **No second-language fallback.** *(Ruling at the M3 review, 2026-11-30: falling back to the next language in the Windows
     language list, as Apple TV does, was offered to the owner and not requested, so the binding rule stands as it is.)*
3. **Text subtitles:** shown as plain white text, bottom-centre, at the brightness that passed the M1 overlay check over DV.
4. **Audio & subtitles panel (`A`):**
   - Lists the audio tracks, then the subtitle tracks plus Off, with the current choice ticked.
   - A choice applies to this playback only.
5. **Switching audio mid-film:** approach B, "re-seek in place" (owner's pick, 2026-11-30, below).
6. **Switching subtitles:** instant, with no seek.
7. **Subtitles follow the audio until you pick** (owner, 2026-11-30):
   - Each audio switch re-runs the subtitle rule for the new audio. For example, English audio with subtitles off, switched to
     Russian, turns on English subtitles.
   - Once you pick a subtitle track or Off in the panel, that pick sticks through later audio switches for the rest of this playback.
   - `TrackRanking`'s subtitle function takes the new audio and an "explicit subtitle pick" input, and it is tested over that sequence.

## Non-goals (M3)

- **Styled subtitles:** ASS/SSA positioning, signs, karaoke, fonts and colours. Styling is stripped to plain text, and styled
  rendering comes later (owner: "simple first complex later").
- **Picture subtitles:** PGS and VobSub (binding design: text only in v1).
- **Outside subtitles:** subtitles from Stremio add-ons, or downloaded ones. Stremio passes only a URL (binding design).
- **Remembering choices** across playbacks or titles. Resume and identity belong to M5.
- **The paused intermission card and its language chip:** M4. In M3 the panel opens only with `A`.
- **Seamless audio switching** (approach C). It's planned for later, and it builds on B.
- Any subtitle or audio setting. Convention over configuration.

## Anti-goals

- **Switching audio must never knock the monitor out of Dolby Vision.** This is why approach A, which reopens the source, was
  ruled out.
- **Subtitles must never be brighter than the M1-checked level.** No HDR-peak white.
- **A file with one untagged audio track and a subtitle track** must not turn subtitles on by default.

## Approaches to switching audio (owner picked B)

| | What you see | Cost | Verdict |
|---|---|---|---|
| A. Reopen the source at the current position | 1–3 s black; DV may blink off and back on | Windows gets a new media source | Out: risks DV |
| **B. Re-seek in place** | The picture jumps back to the last keyframe (a few seconds), then plays on in the new language | Reuses M2's seek path | **Chosen** |
| C. Seamless buffer | No jump | Keeps the last ~10 s of every other audio track in memory, falling back to B | Later; builds on B |

## How it works

```mermaid
flowchart LR
  D[MediaDemuxer] -->|video| VL[video lane]
  D -->|active audio| AL[audio lane]
  D -->|all text subtitle streams| SS[subtitle sink: decode to plain text]
  VL & AL --> MSS[MediaStreamSource: one descriptor per playable audio track]
  SS --> TMT[TimedMetadataTrack per subtitle track]
  MSS --> MP[MediaPlayer]
  TMT -->|CueEntered / CueExited| OV[Marquee subtitle overlay]
  P[A panel] -->|subtitle pick| TMT
  P -->|audio pick| SW[select track, then seek to the current position]
  SW --> MSS
```

### Track model (Core)

- A **`TrackCatalog`** is built from `StreamInfo` at Open.
  - It lists the audio tracks, each with its language, display label, codec, channels, Atmos flag, whether it can play with objects,
    and its route (compressed or PCM).
  - It lists the text subtitle tracks, each with its language, label, and the forced and SDH flags.
  - Image subtitle tracks are counted but never listed.
- **`TrackRanking`** (pure functions, unit-tested) takes the catalog, the user's language and the Dolby-decoder flag, and returns:
  - the audio ranking, for the pick and the fall-through;
  - the subtitle pick, or none.
- **The user's language** is the Windows display language, compared on its ISO 639 primary language.
  - It is passed in through `PlaybackEnvironment`, as a new `PreferredLanguage` field.
  - Matching treats two-letter, three-letter terminology and three-letter bibliographic codes as the same language: `en`/`eng`,
    `de`/`deu`/`ger`, `fr`/`fra`/`fre`, `zh`/`zho`/`chi`, and so on.
  - Untagged tracks (`und` or missing) follow the binding design's rules.
- **Labels:**
  - Audio: the language name in the display language, then the format. Examples: "English · Dolby Atmos", "Russian · Dolby Digital
    5.1", "English · TrueHD 7.1 · Commentary".
  - Subtitles: "English", "English (SDH)", "English (Forced)".
  - The builder picks the exact format words. *(My call.)*

### Audio switching (approach B)

- **At Open:** the `MediaStreamSource` gets **one `AudioStreamDescriptor` for every playable audio track**, not only the chosen one,
  so Windows sees them as `MediaPlaybackItem.AudioTracks`. The ranked pick is selected.
  - "Playable" means it has a route: compressed to Windows, or a PCM decoder that **opened successfully at Open**.
  - **Every PCM decoder is created at Open** *(my call, builder check)*, as the chosen one is today, and handed to the pump thread,
    which owns it from then on. A track whose decoder fails to open isn't listed. So a switch can't fail because a decoder won't
    open, and the seek callback stays as it is.
  - **A source that can't seek** (no Range support or unknown duration) gets only the chosen audio descriptor *(my call)*. The panel
    lists that one audio track, ticked, with no others. Subtitles still switch, because that needs no seek.
- **Only the selected track is a live lane:** it is the only audio stream the demuxer delivers.
- **To switch:**
  1. The app sets the selected audio track.
  2. Marquee records the new lane for the next seek.
  3. The app re-seeks to the current position.
  4. Inside the seek, on the pump thread, the pump swaps the active audio lane, calls `SetActiveStreams`, flushes or creates the PCM
     decoder, and seeks the demuxer.
- **All M2 seek rules still hold:**
  - generations;
  - the first video sample is a keyframe at the reported start;
  - audio before the start is trimmed;
  - the 0-based timeline;
  - the buffering line after 1 s of real starvation.
- **A switch while paused** stays paused. The new track plays when you press play: Media Foundation holds the switch until then.
  *(Ruling after the Task 1 spike. Forcing the switch while paused needs a racy paused seek that reports the wrong position. The
  panel's tick moves at once.)*
- **A pick after the media ended** is held until Play, like a paused pick. *(Ruling at the M3 review: the same racy paused seek
  would be needed to force it.)*
- **Two or three seeks per switch** are accepted. *(Ruling at the M3 review: Media Foundation drives them (Starting, switch,
  Starting), so Marquee can't merge them; each costs a network seek.)*
- **The spike's recipe (b):** Media Foundation drives the switch itself once the app sets the selected audio track. It runs two
  Startings at the current position, with `SwitchStreamsRequested` between them, and the lane swaps in the second. So step 3 ("the app
  re-seeks") isn't needed: setting `Position` to itself is a no-op. See [m3-audio-switch-spike.md](m3-audio-switch-spike.md).
- **A switch during a network stall** behaves like a seek during a stall (M2).
- **Open question for the builder's first task (a spike):** how Media Foundation behaves when the selected audio track of a
  `MediaStreamSource` changes.
  - Does it raise `SwitchStreamsRequested`?
  - Does it flush or seek by itself?
  - Does it keep asking the old stream for samples?

  The spike decides whether "select, then re-seek" is driven by Marquee, by Media Foundation, or both. If Media Foundation won't
  switch audio tracks on a `MediaStreamSource` at all, the fallback is to keep one audio descriptor per **distinct format** and swap
  lanes behind it at the re-seek. Bring that result to the owner before going on.
- **Undecodable fallback at Open:** if creating the decoder for the chosen track fails, the next-ranked track is tried. If none is
  playable, play video only with a log note, as today.

### Subtitles

- **Every text subtitle stream stays active** in the demuxer, whichever is shown. The packets are tiny, so switching is instant and
  needs no seek.
- **Supported text codecs:** SubRip, ASS/SSA, WebVTT, MP4 timed text (`mov_text`) and plain `text`. All of them decode through
  FFmpeg's subtitle decoders, found by codec ID.
- **The pump gets a new kind of lane:** a **sink lane**. Its packets go straight to a callback on the pump thread, with no queue, no
  back-pressure and no starvation. Sink lanes never count for the overflow, lane ending or starvation logic.
- **Plain text:**
  - ASS override blocks `{…}` are removed.
  - `\N` and `\n` become line breaks, and `\h` becomes a space.
  - HTML-like tags (`<i>`, `<b>`, `<font>`) are removed.
  - Consecutive whitespace is collapsed, and a cue that ends up empty is dropped.
- **Timing:**
  - A cue's start is the packet's timestamp, shifted by `-StartPosition` (the 0-based timeline). Its duration comes from the packet
    or the decoded subtitle.
  - A cue with no duration lasts until the next cue on the same track, capped at 10 s.
- **Cues go to Windows:** one `TimedMetadataTrack` per text subtitle track, of kind Subtitle, added to the `MediaPlaybackItem`.
  - Each track uses `ApplicationPresented` mode, so Windows handles the timing (including after seeks and pauses) and Marquee draws
    the text.
  - The shown track is the one presented. The others are added but hidden.
- **De-duplication:** after a backward seek, cues already added come again. Drop exact repeats, keyed by track, start and text.
- **After a long forward seek** into territory not yet read, the cue that began before the landing keyframe isn't shown, so up to
  one line is missed. *(Ruling at the M3 review: accepted for now, because the fix needs an extra subtitle-only read from before the
  keyframe on every seek; it is listed in [open items](../open-items.md).)*
- **Threading:** cues are produced on the pump thread and handed to the app through an event. The app adds them to the
  `TimedMetadataTrack` on the UI thread, unless the spike shows `AddCue` is free-threaded.
- **The overlay:** a `TextBlock` at the bottom centre that shows the presented track's active cues and clears each on its exit,
  showing at most two lines.
  - *(Owner ruling at acceptance, 2026-11-30: two cues at once, such as two speakers, both show, oldest first and newest last. When
    they would exceed two lines, whole older cues drop first; a cue is never cut. A cue without a duration is replaced by the next cue
    on its track rather than joined with it.)*
  - It uses the M1 overlay-check style: white text at about SDR reference white, with a subtle shadow and no box.
  - It sits above the status overlay's z-order and below the panel.
- **Image subtitle tracks only:** if a file has no text subtitles but does have picture subtitles, the panel shows one muted line,
  "Picture subtitles aren't supported yet". *(My call: otherwise the missing subtitles look like a bug.)*

### The panel

```
                                         ┌──────────────────────────────┐
                                         │ AUDIO                        │
                                         │ ✓ English · Dolby Atmos      │
                                         │   English · Commentary       │
                                         │   Russian · Dolby Digital 5.1│
                                         │                              │
                                         │ SUBTITLES                    │
                                         │ ✓ Off                        │
                                         │   English                    │
                                         │   English (SDH)              │
                                         └──────────────────────────────┘
```

- **Look:** a sheet on the right edge, dark and translucent, with the intermission card's type styles. It fades in and out over 150–250 ms.
- **Opening and closing:** `A` opens and closes it, and Esc also closes it. While it's open, the arrow keys move and Enter picks;
  outside it, the arrow keys keep their M2 meaning.
- **Picking:**
  - Picking with the mouse works too.
  - Picking closes the panel.
  - Picking the current choice does nothing.
- **Playback:** the panel doesn't pause playback.
- **Brightness over DV:** the panel is a new kind of drawing over DV video. The owner checks that it keeps DV mode and is comfortable
  to look at (acceptance, below).

## Testing

The hard rule applies: **no timing-sensitive tests** (AGENTS.md). Every wait has a ≥ 30 s hang guard and is never what's measured.

- **Unit tests:**
  - **Ranking:**
    - the Russian/English case;
    - with and without the Dolby decoder (E-AC-3 JOC 5.1 against TrueHD Atmos 7.1);
    - commentary by flag and by title;
    - untagged tracks;
    - the default flag and the stream-index tie-breaks;
    - the fall-through order.
  - **Subtitle rule:**
    - own-language audio plus a forced track, which turns the forced track on;
    - foreign audio, preferring regular over SDH and never forced-only;
    - untagged audio, which keeps subtitles off;
    - no track in the user's language.
  - **Other units:** language-code matching, plain-text stripping, and cue duration rules.
- **Fixtures:** new SyntheticClips. The ffmpeg CLI generates:
  - an MKV with several tagged audio tracks (for example Russian AC-3 2 ch and 6 ch, and English E-AC-3), and SRT and ASS subtitle
    tracks with known cue times and text;
  - an MP4 with `mov_text`.
- **Real Media Foundation, in frame-server mode:**
  - after an audio switch, samples come from the new stream index;
  - nothing from before the switch is served after it;
  - the first video sample after the switch is a keyframe at the reported start;
  - `CueEntered` fires with the expected text, for the presented track only;
  - switching the subtitle track presents the new track's cues without any seek.

  The tests assert content and order only, never how long anything took.
- **Owner acceptance:** the acceptance-checks skill, extended with:
  - a multi-language DV + Atmos stream gets English Atmos and no subtitles automatically;
  - switching to another audio track and back keeps DV, the picture jumps back at most one GOP, and Atmos objects return on the Atmos
    track;
  - subtitles on a foreign-audio title are readable and comfortable over DV;
  - the panel keeps DV and is comfortable to look at.

## Left to the builder

- Exact label words, and the panel's spacing and type sizes, within the binding design's look.
- How `TrackCatalog` and `TrackRanking` are split into files.
- Whether subtitle decoding lives in its own class (suggested: `SubtitleDecoder` beside `PcmDecoder`).
- The spike's exact form, as long as it uses frame-server tests and its result is recorded in the plan.
