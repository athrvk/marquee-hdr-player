# Dolby Vision and Atmos: findings (2026-11-29)

These are the results of the original Dolby Vision spike, a throwaway WinUI 3 test app that `Marquee.Core` has since replaced.
**This is the normative recipe:** Marquee follows it exactly.

Setup: unpackaged WinUI 3 (.NET 10, Windows App SDK 1.8 self-contained), `MediaPlayerElement`, Windows 11,
a Dolby Vision HDR monitor, Dolby Vision Extensions 2.20503.802, HEVC Video Extensions 2.4.151. Test content: DV profile 8.1 (level 6) MKV via Stremio.

Pass signal = the monitor's Dolby Vision logo **with a picture**. `DolbyVisionPlugin.dll` loading in-process is necessary but NOT sufficient (one run loaded it and showed black, no logo).

| Source path | Result |
|---|---|
| `MediaSource.CreateFromUri` on the MKV (MF native `mfmkvsrcsnk`) | HDR10 only. Type is plain `HEVC`; no Dolby DLL |
| Same video remuxed to MP4 (`hvc1` + `dvvC`), MF MP4 source | DV logo. MF sets codec string `dvhe.08` |
| MKV packets → `MediaStreamSource`, all 29 attributes copied from the MP4 | DV logo + picture (both test links) |
| MKV packets → `MediaStreamSource`, HDR10 basics + `dvhe.08` | plugin loads, **black, no logo** |
| MKV packets → `MediaStreamSource`, HDR10 basics + `dvhe.08` + RPU NAL type 62 | **DV logo + picture** (minimal recipe) |
| codec string `dvhe.08.06` instead of `dvhe.08` | plugin does not load |

## Minimal recipe (VideoEncodingProperties.Properties on the VideoStreamDescriptor)

- `MF_MT_SUBTYPE` = HEVC, sequence header (VPS/SPS/PPS, Annex-B; since M6 also a prefix SEI from hvcC when it carries only HDR10
  static metadata, payloads 137 and 144, checked with the DV logo on 0.6.0), transfer = 15 (PQ), primaries = 9 (BT.2020), matrix = 4,
  nominal range = 2
- `{8437d4b9-d448-4fcd-9b6b-839bf96c7798}` (string) = `"dvhe.<profile 2 digits>"`, e.g. `dvhe.08`. No level suffix.
- `{ed336efd-244f-428d-9153-28f399458890}` (UInt32) = `62`, the HEVC NAL unit type that carries the DV RPU
- Samples: Annex-B (convert MKV length-prefixed NALs; length size from hvcC), RPU NAL 62 left in place, KeyFrame flag set.

## Gotchas

- `MediaPlaybackSession.BufferingProgress` / `DownloadProgress` throw E_NOINTERFACE on MF network sources (crashed the app from a timer tick).
- `VideoEncodingProperties.CreateHevc()` sets subtype `HEVS`; copy/override to `HEVC`.
- ffprobe `pos` for MKV packets points at the Matroska block header (track vint + 2-byte timecode + flags), not the frame.
- An SDK installed outside Program Files needs the app built `SelfContained` (the system host only sees runtimes in Program Files).
- No E-AC-3 decoder MFT is enumerated (only the IEC-61937 passthrough converter). Atmos path is untested.

## Atmos (E-AC-3 JOC) to Bluetooth headphones, Dolby Atmos for Headphones active

| Player | Audio route (from DLLs loaded while playing) | Headphones |
|---|---|---|
| Spike, MF native MKV path | no E-AC-3 decoder on the test PC → MF inserts the IEC-61937 passthrough packer (`mfaudiocnv.dll`) | **silent**, no error raised |
| EMP | FFmpegInterop + `avcodec-62` + `swresample-6`; no `mfaudiocnv.dll` → decodes E-AC-3 to PCM itself | audio plays |

- Windows here has no Dolby Digital Plus decoder MFT, only IEC-61937 converters. The Bluetooth Atmos-for-Headphones endpoint doesn't take the bitstream.
- So EMP's "Atmos" on the headphones is FFmpeg's 5.1 decode virtualized by Dolby Atmos for Headphones (channel bed). Object metadata (JOC) is dropped:
  FFmpeg's E-AC-3 decoder doesn't render objects. Inferred from the DLLs, not measured on the output.
- True object Atmos would need a Dolby-licensed decoder or a bitstream sink (HDMI to an AVR/soundbar). It's not reachable from an open-source app on headphones.
- Parity with EMP = decode E-AC-3 to multichannel PCM (e.g. FFmpeg) and let Windows Spatial Sound virtualize. E-AC-3 patent status for bundling
  a decoder is unverified (AC-3 patents have expired).
- EMP ships FFmpegInteropX (`FFmpegInterop.dll`): FFmpeg demux/decode feeding a `MediaStreamSource`, the same shape this spike proved for DV.
  `DolbyVisionPlugin.dll` is loaded in EMP too.

## FFmpegInteropX and Dolby Vision (checked 2026-11-29)

- Upstream ffmpeginteropx/FFmpegInteropX (Apache-2.0, v2.1.0 July 2026, active): no DV support. Code search finds neither GUID literal
  (`0x8437d4b9`, `0xed336efd`), no `dvhe`/`DOVI`/`AV_PKT_DATA_DOVI_CONF`. The only "Dolby" is a comment next to PQ. No issues or PRs mention Dolby Vision.
  Branches of interest: `passthrough-experiments`, `experimental-directx-HDR`.
- EMP's `FFmpegInterop.dll` (EnergyPlayer 1.0.395.0) contains both GUIDs as adjacent constants, plus UTF-16 codec strings
  `dvhe.05`, `dvhe.08`, `dvhe.04`, `dvav.09`, and the log line "Dolby Vision renderer initialized (renderer %p, app service '%s', %d supported profiles)".
  So EMP ships a privately extended FFmpegInteropX that applies the same recipe as this spike, maps the profile to `dvhe.NN`/`dvav.NN`, and
  asks a Dolby app service which profiles are supported.
- Implication: FFmpegInteropX plus a small patch (read `AV_PKT_DATA_DOVI_CONF` from codecpar → set the codec string + RPU NAL type on the
  HEVC media type) gives our player DV, decoded E-AC-3 audio, seeking and subtitles. The patch is upstreamable.

## Stock FFmpegInteropX + DV tags from C# (no fork): PASS

Packages `FFmpegInteropX.Desktop.Lib` 2.1.0 + `FFmpegInteropX.Desktop.FFmpeg` 8.1.2 (needs TFM `net10.0-windows10.0.26100.0`:
its projection references Microsoft.Windows.SDK.NET 10.0.26100.38). Config `Video.VideoDecoderMode = ForceSystemDecoder`.

- `GetMediaStreamSource()` returns null until `CreateMediaPlaybackItem()` has been called.
- The library's video descriptor: subtype `HEVS`, size, frame rate, profile. **No HDR10 attributes** (no transfer/primaries/sequence header),
  even with `Video.HdrSupport = Enabled` (`HasHdrMetadata` = false for this file).
- Audio: E-AC-3 decoded by FFmpeg to 6-ch float PCM, the same route as EMP. **Clear audio on the headphones.**
- Hook: in the first `SampleRequested` whose `StreamDescriptor` is the `VideoStreamDescriptor`, set
  `{8437d4b9…}` = `"dvhe.08"` and `{ed336efd…}` = `62u` on `EncodingProperties.Properties`. MF takes it as a format change before the first
  frame, loads `DolbyVisionPlugin.dll`, and the **monitor shows DV logo + picture** (confirmed on the monitor OSD).
- Also setting transfer/primaries/matrix/range in that hook **crashes** the process (native C++ exception, 0xc0000409). Only add the two DV tags.
  The decoder evidently takes PQ/BT.2020 from the in-band SPS VUI.
- Fragility: this depends on the library not snapshotting the descriptor before the first request. A library update could break it, so pin
  the version and keep the regression check (logo + DLL). The upstream patch is still the proper fix.

## Atmos verification results (2026-11-29, headphones wired into the monitor's audio jack)

| Test | Player path | Heard | Meaning |
|---|---|---|---|
| Dolby `Audio_ID_special_6ch_640kbps_ddp_joc.mp4` (core = constant noise on FL only; real content only in the JOC object layer) | spike via FFmpegInteropX | static noise | core-only decode, no Atmos objects |
| same file | VLC 3.0.24 | static noise | VLC is core-only too |
| same file | EMP | static noise | **EMP is core-only too** (it can't open files outside its library folders, so the file was copied to Videos) |
| labeled 5.1 clip, Spatial = Dolby Atmos for Headphones | spike via FFmpegInteropX | rears behind, centre in-head | Dolby spatializes the 5.1 bed |
| same clip, Spatial = Off | spike via FFmpegInteropX | rears no longer behind | control: the difference is Dolby's processing |

- The tray volume tooltip shows "Spatial Sound in use: Dolby Atmos for Headphones" while our player plays to that endpoint.
- Native MF path, same special file, the monitor's wired audio endpoint with Atmos for Headphones active: the track is recognized (`EAC3`,
  6 ch, `IsSpatial=True`), then `MediaFailed` SourceNotSupported **0xC00D5212 (MF_E_TOPO_CODEC_NOT_FOUND)**. The endpoint doesn't take the
  DD+ bitstream (wired or Bluetooth), and there's no DD+ decoder MFT on the test PC as it stands.
  CORRECTED after research ([Dolby Atmos playback on Windows](research/atmos-on-windows.md)): Windows 11 24H2+ clean installs lack the
  decoder, but Dolby's free Store package "Dolby Digital Plus decoder for PC OEMs" (`DolbyLaboratories.DolbyDigitalPlusDecoderOEM`, Store ID
  9NVJQJBDKN97) provides an MFT that outputs `MFAudioFormat_Float_SpatialObjects`. A single report (plezy #3044, on the same Windows build)
  got real Atmos for Headphones from an unpackaged Win32 app through an MF media session with it. So object Atmos may be reachable by routing
  compressed E-AC-3 through MF, if the package installs (Dell says Dolby gates it to OEM images).
- Conclusion: on headphones the player matches EMP. 5.1 is decoded by FFmpeg and virtualized by Dolby Atmos for Headphones. Height/object
  information is lost in both. Real object Atmos needs a Dolby JOC decoder or a bitstream sink.
- The regular `Audio_ID_6ch_640kbps_ddp_joc.mp4` core carries the content folded across all five main channels, so ordinary Atmos titles still
  sound complete as 5.1.

## Object Atmos works with Dolby's OEM decoder package (2026-11-29, PASS)

Installed `DolbyLaboratories.DolbyDigitalPlusDecoderOEM` 1.2.591.0 from the Store (9NVJQJBDKN97). It installed without issue on a
non-OEM PC. The manifest declares a `windows.mediaCodec` audioDecoder "Dolby Digital Plus Decoder MFT" (`MFT\x64\DolbyDDPDecMft.dll`) with
inputs AC-3 / E-AC-3 and outputs including `MFAudioFormat_Float_SpatialObjects` ({fa39cd94-bc64-4ab1-9b71-dcd09d5a7e7a}), IEC-61937 DD+,
and float/PCM. It doesn't appear under `HKLM\...\MediaFoundation\Transforms`, but `CodecQuery` from the unpackaged spike lists it (trusted=True).

| Test (special JOC file, the monitor's audio endpoint, headphones wired, Atmos for Headphones on) | Result |
|---|---|
| Native MF path (`MediaSource.CreateFromStorageFile`, MP4) | opens and plays the full 20 s, loads `DolbyDDPDecMft.dll` in-process. Before the package: 0xC00D5212 |
| Heard, native MF path | noise with a tonal / square-wave pattern on it |
| Heard, FFmpeg path, same file, straight after | flat static |

- The FFmpeg core decode is steady broadband noise on one channel (RMS -33 dB), the others ~-116 dB, with no time structure (spectrogram).
  JOC carries no audio of its own, only time/frequency upmix matrices applied to the core, so a pattern on top of the noise can only come from
  the decoder applying the JOC layer. Conclusion: **the Dolby MFT decodes the object layer, and Atmos for Headphones renders it.**
- What we can't see from WinRT: the negotiated output type (SpatialObjects vs 7.1.4 PCM). The A/B is the evidence.
- Not yet tested: a Bluetooth headphone endpoint; a normal Atmos title (height placement by ear); E-AC-3 fed through a `MediaStreamSource` (MKV).

### What this means for the player

- Atmos needs compressed E-AC-3 to reach MF, not FFmpeg PCM. Stock FFmpegInteropX 2.1.0 only offers system decoders for audio as
  `SystemDecoderAAC` / `SystemDecoderMP3` (winmd), so E-AC-3 always goes through FFmpeg → 5.1 only.
- Routes: (1) MP4: MF native source already works. (2) MKV: our own `MediaStreamSource` with an `EAC3` audio descriptor (the same shape
  as the MKV DV spike). (3) A small FFmpegInteropX patch adding E-AC-3/AC-3 system-decoder passthrough (next to `SystemDecoderAAC`),
  upstreamable. Fallback: if the package is missing, keep FFmpeg 5.1 decode.
- Dependency: the user has to install the Store package, so the player should detect it (`CodecQuery`) and offer it.

## MKV Atmos (2026-11-29, PASS): route (2) proven, DV + Atmos together from a real stream

| Test (the monitor's audio endpoint, headphones wired, Atmos for Headphones on) | Loaded | Result (listening / OSD) |
|---|---|---|
| `special_joc.mkv` (special file remuxed, `-c copy`), MF native MKV source | `mfmkvsrcsnk` + `DolbyDDPDecMft` | patterned noise. Track reports `spatial=False` (MP4: True): the flag doesn't matter |
| same MKV, audio-only `MediaStreamSource` (`AudioFeed.cs`) | `DolbyDDPDecMft` | patterned noise |
| `dv_atmos_combo.mkv` (DV 8.1 clip + special audio), MSS with video (minimal DV recipe) + audio | `DolbyVisionPlugin` + `DolbyDDPDecMft` | **DV logo + picture, patterned noise** |
| Stremio link 1 (real title, E-AC-3 JOC 768 kb/s), same MSS setup, first 60 s | both | **DV logo + picture, clear audio, in sync** |

- The tray tooltip showed "Spatial Sound in use" during all these runs. It confirms Dolby's spatial engine was rendering, but on its own it
  doesn't prove objects (the FFmpeg 5.1 path shows it too). The noise A/B is the proof of objects.
- Audio descriptor: `AudioEncodingProperties { Subtype = Eac3, ChannelCount = 6, SampleRate = 48000, Bitrate }`. Nothing else is needed,
  and copying MF's MP4 attributes isn't required.
- Samples: the raw (E-)AC-3 sync frames from the Matroska block, KeyFrame = true, duration = next pts - pts.
- Real mkvmerge files lace audio: link 1 has 271 of 283 blocks laced (8 frames, fixed-size lacing). ffprobe reports each laced frame as its
  own packet with the **same `pos`**. Group by pos, and send the whole lace as one sample (8 × 32 ms = 256 ms). The payload starts where a chain
  of 0x0B77 sync frames covers the summed size exactly. That handles every lacing type without parsing lace sizes.
- So the player's MKV demuxer feeds compressed video (DV tags) and compressed E-AC-3 into one MediaStreamSource. FFmpegInteropX isn't
  needed for this route.

## Is Dolby Atmos for Headphones actually spatializing our 5.1? (method)

Shown by logs: the player sends 6-ch float PCM, channel mask 63 (FL FR FC LFE BL BR), and the headphone endpoint's active spatial format is
DolbyAtmosForHeadphones. Not yet shown: that Dolby places the channels (rather than a stereo fold-down).

Test clip: a generated 39 s E-AC-3 5.1(side) clip at 640 kb/s. Windows TTS says "front left / front right / centre / rear left / rear
right", each only on its own channel at 0.5 / 3 / 5.5 / 8 / 10.5 s, ×3; LFE silent. Verified per channel with ffmpeg.

```powershell
.\bin\x64\Debug\net10.0-windows10.0.26100.0\win-x64\DvSpike.exe "<clip.mkv>" --ffmpeg --delay 10 --audio-device "<your headphones>"
```

- Run A: Spatial sound = Dolby Atmos for Headphones. Expect the rear labels behind you and the centre out in front.
- Run B: Spatial sound = Off. Expect plain left/right only.
- A clear A/B difference means Dolby is spatializing correctly.
- The first attempt was invalid: the headphones had dropped off Bluetooth, and the spike fell back to the laptop speakers. Since then `--audio-device`
  refuses to play if that device is missing.

## Not yet tested

Seeking, profile 5 / profile 7 content, a demuxer that derives the profile from the MKV's BlockAdditionMapping (`dvvC`) instead of an
ffprobe index, whether stock FFmpegInteropX sets the DV attributes, Atmos passthrough to an HDMI sink.
