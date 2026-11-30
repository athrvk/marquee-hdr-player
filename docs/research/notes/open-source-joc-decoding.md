# Open-source decoding of Dolby Atmos in Dolby Digital Plus (E-AC-3 JOC)

Research date: 2026-11-29. "Verified" means checked against the primary source (standard text, source code, patent record, or repository API). "Claimed" means the project or a forum poster says it and I did not test it.

## 1. How DD+ JOC works, and how it relates to TrueHD Atmos and MAT

### Takeaway
DD+ JOC is a normal E-AC-3 stream whose decoded 5.1 (or 7.1, or 5.1+2) channels serve as a **downmix**. Joint Object Coding (JOC) parameters and object metadata (OAMD) ride in EMDF containers inside the stream. A JOC decoder converts the decoded channels into the QMF domain, applies time- and frequency-varying upmix matrices to rebuild up to 16 object signals, converts back to PCM, and hands the objects and their metadata to a renderer. A legacy TS 102 366 decoder is required by design to ignore all of this and output only the channel downmix. That is exactly what FFmpeg does.

### Cited Findings
- ETSI TS 103 420 V1.2.1 (2018-10) is titled "Backwards-compatible object audio carriage using Enhanced AC-3". Its scope says it "specifies an extension to the E-AC-3 codec" that adds an object-based 3D representation, and that a device compliant only with TS 102 366 "will output one- or two-dimensional channel-based audio" (verified in the PDF text) — [ETSI TS 103 420 V1.2.1](https://www.etsi.org/deliver/etsi_TS/103400_103499/103420/01.02.01_60/ts_103420v010201p.pdf)
- The standard defines joint object coding as conveying "a multi-channel downmix of the immersive content using perceptual audio coding algorithms together with parametric side information that enables the reconstruction of the audio objects from the downmix in the decoder" — [ETSI TS 103 420](https://www.etsi.org/deliver/etsi_TS/103400_103499/103420/01.02.01_60/ts_103420v010201p.pdf)
- Decoding steps (clause 4.3), verified in the spec text:
  1. Decode the channel-based audio from E-AC-3 (clause 8.1).
  2. Transform it to the QMF domain (clause 7.2).
  3. Run the JOC decoder to "reconstruct the audio object (object) essences from the channel-based downmix" (clause 6).
  4. Transform back to the time domain (clause 7.3).
  5. Decode object properties from OAMD (clause 5.2).
  6. Output PCM object essences plus time-stamped metadata (position, size, priority, gain, channel lock, and so on) at the decoder interface (clause 4.4).

  The decoder does this only when the JOC and OAMD payloads are present per clause 8.2 and the channel configuration is supported — [ETSI TS 103 420](https://www.etsi.org/deliver/etsi_TS/103400_103499/103420/01.02.01_60/ts_103420v010201p.pdf)
- "The OAMD bitstream is carried inside an EMDF container, specified in ETSI TS 102 366". OAMD supports up to eight property updates per object per codec frame — [ETSI TS 103 420](https://www.etsi.org/deliver/etsi_TS/103400_103499/103420/01.02.01_60/ts_103420v010201p.pdf)
- JOC downmix configurations (joc_dmx_config_idx, Table 47) are 5.X, 7.X, 5.X+2 (Tfl/Tfr), and 5.X or 5.X+2 "with 90 degree phase shift". The LFE channel is bypassed and not processed by JOC. joc_num_objects = joc_num_objects_bits + 1, with a maximum of 15 for the bits field, so **at most 16 JOC objects** — [ETSI TS 103 420 clause 6.3.2](https://www.etsi.org/deliver/etsi_TS/103400_103499/103420/01.02.01_60/ts_103420v010201p.pdf)
- Object reconstruction (Pseudocode 7, clause 6.6.6) is a per-timeslot, per-QMF-subband matrix multiply. Each output object is the sum over core channels of x[ch][ts][sb] times joc_mix_mtx_interp[obj][ch][ts][sb], with interpolation between transmitted matrix "data points". No decorrelator appears in the TS 103 420 JOC description (I grepped the full text for decorrelation and found nothing) — [ETSI TS 103 420](https://www.etsi.org/deliver/etsi_TS/103400_103499/103420/01.02.01_60/ts_103420v010201p.pdf)
- Signalling (clause 8.3): the E-AC-3 `addbsi` field carries 7 reserved bits, then `flag_ec3_extension_type_a` (1 bit), then `complexity_index_type_a` (8 bits). The same flag and index are carried in the ISOBMFF `dec3` EC3SpecificBox (Annex C) and in DASH as `tag:dolby.com,2018:dash:EC3_ExtensionComplexityIndex:2018` (Annex D) — [ETSI TS 103 420](https://www.etsi.org/deliver/etsi_TS/103400_103499/103420/01.02.01_60/ts_103420v010201p.pdf)
- Clause 8.2, Table 55 (verified in the spec text) sets the EMDF payload IDs: OAMD is `payload_id` 11 and JOC is `payload_id` 14, each sent once per frame. The OAMD and JOC payloads "shall be carried in the EMDF container". If the stream has dependent substreams, they go in the **last dependent substream**. A third-party encoder project describes the same layout — [ETSI TS 103 420 clause 8.2](https://www.etsi.org/deliver/etsi_TS/103400_103499/103420/01.02.01_60/ts_103420v010201p.pdf); [raress96/dolby-atmos-encoder README](https://github.com/raress96/dolby-atmos-encoder)
- Dolby's engineering paper is "Immersive Audio Delivery Using Joint Object Coding" by H. Purnhagen, T. Hirvonen, L. Villemoes, J. Samuelsson and J. Klejsa, AES 140th Convention, Paris, 2016. It describes JOC as used in AC-4 (A-JOC) and "in a backwards compatible extension of the Dolby Digital Plus system", with listening-test results. I saw only the abstract — [AES E-Library 18285](https://www.aes.org/e-lib/browse.cfm?elib=18285)
- Dolby's HLS guidance says the CHANNELS attribute for DD+ Atmos is "the number of decodable objects followed by a slash (/) and then JOC" (for example "16/JOC") — [Dolby OTT Delivery Kit: Codec type indication for Dolby Atmos content](https://ott.dolby.com/OnDelKits/DDP/Dolby_Digital_Plus_Online_Delivery_Kit_v1.5/Documentation/Playback/SDM/help_files/topics/c_hls_playlist_identify_atmos_ddp_playback.html)
- Dolby's DD+ Online Delivery Kit includes MP4 and TS test streams with "one Dolby Atmos track with a core channel configuration of 5.1 at 640 kbps" — [Dolby DD+ Online Delivery Kit, MP4 muxed streams](https://ott.dolby.com/OnDelKits/DDP/Dolby_Digital_Plus_Online_Delivery_Kit_v1.4.1/Test_Signals/muxed_streams/MP4/MP4_Muxed_Streams.html)
- A vendor guide says that during DD+ JOC encoding "the audio is rendered to 5.1 and this is used for measurement and to set dialnorm", and that non-Atmos devices play the 5.1 core — [Hybrik Dolby Atmos tutorial](https://docs.hybrik.com/tutorials/dolby_atmos/)
- **TrueHD Atmos is a different mechanism.** In TrueHD (MLP), Atmos objects are carried losslessly in a **fourth MLP substream** with a 16-channel object presentation. The 7.1 bed is in substreams 0 to 2. A March 2025 ffmpeg-devel patch by Massimo Eynard adds an `extract_objects` flag to decode it. Reviewer Hendrik Leppkes noted that the objects need a mixer using spatial metadata, which FFmpeg does not provide or export. Reviewers objected to labelling 12 objects as 7.1.4 — [FFmpeg-devel: avcodec/mlpdec: Add decoding of object audio data (Mar 2025)](https://ffmpeg.org/pipermail/ffmpeg-devel/2025-March/341452.html)

### Inferences
- Because JOC reconstruction is a linear matrixing of the decoded core channels in the QMF domain, the objects are computed from the core signal. They are not a separate audio payload. So "the 5.1 core is just noise and the real content is only in the objects" cannot mean the object audio is absent from the core. The likely explanation is a deliberately constructed test signal: components in the core channels that the JOC matrices recombine into recognisable object content, possibly helped by the "90 degree phase shift" downmix modes. Listened to directly, the core is unintelligible. This is a test design meant to prove a playback chain is really doing JOC rather than playing the core. I could not confirm it from Dolby documentation (see Gaps).
- For a player, there are three layers: (a) the E-AC-3 core decoder, (b) the JOC upmix plus OAMD parser, which produce objects and metadata, and (c) an object renderer, which turns objects into 7.1.4 or binaural output. Dolby does not publish (c) as a standard; TS 103 420 stops at the decoder interface. Every open-source project therefore has to supply its own renderer, and it cannot be bit-identical to Dolby's.
- Dolby MAT is, as far as I know, an HDMI transport for PCM or TrueHD with Atmos metadata, used when a source decodes or holds Atmos and sends it to an AVR. It is not a codec in which DD+ JOC is stored. This statement is not sourced in this research pass (see Gaps).

### Gaps
- I found no Dolby document describing how "Audio_ID_special_6ch_640kbps_ddp_joc.mp4" was constructed, or confirming that its core is intentionally unintelligible.
- I could not read the full text of the AES paper (paywalled).
- I did not research Dolby MAT 2.0 from primary sources, so its relationship to DD+ JOC is background knowledge only.
- I did not inspect the TS 102 366 EMDF container syntax (Annex H) directly. Only the TS 103 420 payload-ID and placement rules were verified.

## 2. What FFmpeg, VLC, mpv and Kodi do with DD+ JOC

### Takeaway
FFmpeg's E-AC-3 decoder (current master) **detects** JOC and decodes only the channel-based core. It reads `flag_ec3_extension_type_a` and `complexity_index_type_a`, exposes them as the profile "Dolby Digital Plus + Dolby Atmos" (AV_PROFILE_EAC3_DDP_ATMOS = 30), and since June 2025 writes them back into the MP4 `dec3` box. It contains no EMDF, OAMD, JOC or QMF code. No upstream patch to decode JOC objects was found. VLC, mpv and Kodi all decode E-AC-3 through libavcodec, so they inherit core-only output. Their only Atmos path is bitstream passthrough (S/PDIF or HDMI) to an Atmos-capable receiver.

### Cited Findings
- FFmpeg commit a4e5b946332dd625affd0e259eb787575e5c32f2, "avcodec/eac3dec: add detection of Atmos spatial extension profile", authored by Marth64 on 2023-02-18 and committed by Hendrik Leppkes in March 2023:
  - It reads the LSB of the first addbsi byte as `flag_ec3_extension_type_a`.
  - It sets `avctx->profile = FF_PROFILE_EAC3_DDP_ATMOS` (value 30).
  - It adds the profile name "Dolby Digital Plus + Dolby Atmos".

  — [FFmpeg-cvslog, March 2023](https://ffmpeg.org/pipermail/ffmpeg-cvslog/2023-March/136346.html); [patch v2 discussion](https://lists.ffmpeg.org/pipermail/ffmpeg-devel/2023-February/306727.html)
- Verified in current FFmpeg master (fetched 2026-11-29):
  - `libavcodec/ac3_parser.c` has the comment "the LSB is equal to flag_ec3_extension_type_a which can be used to detect Atmos presence" and also reads `complexity_index_type_a`.
  - `libavcodec/ac3dec.c` sets `AV_PROFILE_EAC3_DDP_ATMOS`.
  - `libavformat/movenc.c` writes `flag_eac3_extension_type_a` and `complexity_index_type_a` into `dec3`.
  - None of `eac3dec.c`, `ac3dec.c` or `ac3_parser.c` contains any "emdf", "oamd" or "joc" handling.
  - A recursive listing of the whole FFmpeg master tree (GitHub API) has **no file** whose path contains "joc", "oamd", "emdf" or "atmos".

  — [FFmpeg ac3_parser.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/ac3_parser.c), [ac3dec.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/ac3dec.c), [movenc.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/movenc.c)
- FFmpeg commit ebcf2dcb2c (2025-06-03), "avformat/movenc: handle EAC-3 extension bits for Atmos", fixes trac #9996. The ticket said Windows and Android need `joc_complexity_index` in `dec3` to play Atmos from FFmpeg-remuxed MP4s. A later commit f10fdd6310 (2026-08-21) fixes dec3 chan_loc for dependent substreams. (GitHub commits API verified; I could not load the trac page itself because of a bot wall.) — [FFmpeg movenc history](https://github.com/FFmpeg/FFmpeg/commits/master/libavformat/movenc.c); [trac #9996](https://trac.ffmpeg.org/ticket/9996); [ffmpeg-trac, June 2025](https://ffmpeg.org/pipermail/ffmpeg-trac/2025-June/073797.html)
- A trac comment states that FFmpeg recognizes Atmos streams but does not decode them — [ffmpeg-trac message](https://lists.ffmpeg.org/archives/list/ffmpeg-trac@ffmpeg.org/message/P37UQ2DHZCRQ4XJX4IURDSWP53DZGPIA/)
- A separate 2023 patch added ffprobe and eac3/mlp/dca detection of spatial audio extensions (detection only) — [FFmpeg-devel, Feb 2023](https://lists.ffmpeg.org/pipermail/ffmpeg-devel/2023-February/306548.html)
- A 2018 ticket (#7574) asked for the `eac3_core` bitstream filter to strip the Atmos substream. That relates to DD+ dependent substreams, not JOC decoding — [ffmpeg-trac #7574](https://lists.ffmpeg.org/pipermail/ffmpeg-trac/2018-November/046511.html)
- For TrueHD, the only object-related upstream work found is the March 2025 mlpdec `extract_objects` patch, which outputs object feeds without rendering. Its acceptance status is unclear — [FFmpeg-devel](https://ffmpeg.org/pipermail/ffmpeg-devel/2025-March/341452.html)
- mpv: Atmos is supported only as passthrough via `audio-spdif=eac3,truehd`. A GitHub issue notes that Atmos is an extension, not a codec, so mpv "can't tell them apart" from regular EAC3 or TrueHD. Passthrough disables display-resample and volume control — [mpv issue #12703](https://github.com/mpv-player/mpv/issues/12703)
- Kodi: forum reports describe passing Atmos through to the AVR, which decodes it — [Kodi forum](https://forum.kodi.tv/showthread.php?tid=219732); [OSMC forum: Dolby Atmos for music](https://discourse.osmc.tv/t/dolby-atmos-for-music/95358/33)
- VLC: forum threads discuss E-AC-3 passthrough problems on Windows. I found no VideoLAN issue or plan for JOC object decoding — [VideoLAN forum](https://forum.videolan.org/viewtopic.php?p=508581); [VLC trac #20237](https://trac.videolan.org/vlc/ticket/20237)

- FFmpegInteropX (verified in master `Source/AudioConfig.h`): the only audio system-decoder switches are `SystemDecoderMP3` and `SystemDecoderAAC`, both off by default. Video has a `VideoDecoderMode` with a ForceSystemDecoder option. **There is no option to hand E-AC-3 to the Windows (Media Foundation) Dolby decoder**, so FFmpegInteropX always decodes E-AC-3 with libavcodec and outputs the core PCM. The only other audio options are `DownmixAudioStreamsToStereo` and FFmpeg audio filters — [FFmpegInteropX AudioConfig.h](https://github.com/ffmpeginteropx/FFmpegInteropX/blob/master/Source/AudioConfig.h)

### Inferences
- FFmpegInteropX / EMP (verified, see above), VLC 3.0.24, mpv and Kodi (not verified at source level) route E-AC-3 to libavcodec's `eac3` decoder. That decoder implements TS 102 366 only, and TS 103 420 explicitly requires such a decoder to output the channel downmix. Playing the "noise" core of the Dolby test file is therefore correct legacy behaviour, not a bug. liba52, which VLC also bundles, decodes AC-3 only and does not decode E-AC-3 or JOC (background knowledge, not verified this pass).
- The FFmpeg profile flag is enough for a Windows player to **detect** JOC (for example `AVCodecParameters.profile == 30` or the decoder's profile). The player can then route the stream to a JOC-capable path: OS Dolby Atmos via Media Foundation, HDMI passthrough, or a third-party JOC decoder. It cannot render the objects itself.
- Writing a JOC decoder upstream in FFmpeg is technically possible from TS 103 420. Nobody has submitted one, plausibly because of the active Dolby JOC patents (Section 4) and because FFmpeg has no object-renderer or metadata-export framework, a gap Leppkes raised in the TrueHD thread.

### Gaps
- I did not verify VLC 4.x source for any spatial-audio JOC work. VLC 3.0.24 release notes were not checked.
- I did not exhaustively search the ffmpeg-devel archive for "oamd" or "joc". The web searches found no decoding patch.
- I did not inspect libavcodec forks (jellyfin-ffmpeg, FFmpeg-in-Kodi) for JOC code. The jellyfin-ffmpeg involvement found concerned only the dec3 complexity-index fix.

## 3. Open-source JOC decoders: Cavern and OpenJOC

### Takeaway
Two independent implementations exist:

- **Cavern** (GitHub user VoidXH, creator site sbence.hu; C#/.NET Standard; public JOC decoding since about 2022). It has a full E-AC-3 decoder plus EMDF, OAMD and JOC parsing, a QMF bank and its own object renderer. Its custom license forbids selling, forbids ads and requires attribution. Despite being called "free", it is **not OSI open source**.
- **OpenJOC** (chyinan, Rust, Apache-2.0). It was created in August 2026, is very active, and claims to be a "clean-room E-AC-3 JOC decoder and spatial renderer". It has a C ABI and ships integrations for LAV Audio Decoder, FFmpeg, GStreamer and mpv.

Neither has independent accuracy validation against Dolby's reference renderer. I found no evidence of a Dolby DMCA notice or lawsuit against either.

### Cited Findings
**Cavern**
- Cavern describes itself as "the bleeding edge audio framework that gives you Dolby Atmos and top end room correction on any sound system". Its supported codecs include "E-AC-3 with Joint Object Coding (Dolby Digital Plus Atmos)", TrueHD Atmos (Cavernize only, via "Truehdd"), ADM BWF and DAMF. The core library targets .NET Standard with no dependencies, and there is also a C++ CavernAmp and Unity integration. The setup utility and "most converter interfaces are closed source" for licensing reasons — [VoidXH/Cavern README](https://github.com/VoidXH/Cavern)
- Repository tree (verified via GitHub API, 2026-11-29):
  - `Cavern.Format/Decoders/EnhancedAC3/` contains `ExtensibleMetadataDecoder.cs`, `JointObjectCoding*.cs` (decoder, applier, tables, metadata), `ObjectAudioMetadata*.cs`, `ObjectInfoBlock.cs` and `QuadratureMirrorFilterBank*.cs`.
  - There is also an `EnhancedAC3Decoder.cs` and an `EnhancedAC3Renderer.cs`.
  - So Cavern implements the full TS 103 420 chain (EMDF, OAMD, JOC, QMF) in-library.
  - Last push 2026-11-27; 618 stars; GitHub license detection is "NOASSERTION" (custom license).

  — [Cavern repository](https://github.com/VoidXH/Cavern/tree/master/Cavern.Format/Decoders/EnhancedAC3)
- The Cavern license (LICENSE.md) says:
  - "You are not allowed to sell any part of the original or the modified version."
  - Modified versions may only be released free under the same licence, with a link to the repository.
  - The software must be named with a link to the creator (http://en.sbence.hu) when used publicly or commercially, for example as an API.
  - "You are also not allowed to show advertisements in the modified software."
  - Public use such as screenings requires the creator's permission.

  The README says the licence "heavily discourages commercial usage", and non-open-source users must contact the author for a "Cavern Pro" licence — [Cavern LICENSE.md](https://raw.githubusercontent.com/VoidXH/Cavern/master/LICENSE.md); [README](https://github.com/VoidXH/Cavern)
- Doom9 thread "free E-AC-3 Atmos decoder" (opened 2022-09-10):
  - It records a CLI producing 5.1.2 by default, with configurable layouts.
  - Fixes for gain, bit depth (24-bit default from January 2023), RF64 output and ADM export followed.
  - On 2022-09-28 a user found "13 dynamic objects" in one film and reported height-channel placement problems.
  - In February 2023 users reported "very good results" but some objects with distortion or artifacts.
  - In August 2023 a user put practical support at about 24.1.10.
  - In November 2024 the thread noted that Cavernize could not decode TrueHD Atmos or encode E-AC-3 Atmos.
  - In August 2025 a version with TrueHD support appeared (requiring an .mka wrapper).
  - A July 2023 question about patents went unanswered.
  - The thread mentions no Dolby legal action.

  — [Doom9 forum thread](https://forum.doom9.org/showthread.php?p=1977210)
- The third-party open-source encoder project raress96/dolby-atmos-encoder calls Cavern "the open-source decoder we validate against". If Cavern reports objects, the encoder treats its OAMD and JOC output as well-formed. The same README warns that its output, which "ffmpeg/Cavern accept as Atmos", will **not** necessarily engage Atmos on real Dolby decoders. So Cavern acceptance is not proof of Dolby-equivalent decoding — [raress96/dolby-atmos-encoder README](https://github.com/raress96/dolby-atmos-encoder)

**OpenJOC**
- OpenJOC describes itself as an "independent, clean-room E-AC-3 JOC decoder and spatial renderer", written in Rust, whose core is "licensed under Apache-2.0". It:
  - extracts in-band EMDF and decodes OAMD and JOC reconstruction data;
  - reconstructs "carrier-local object signals";
  - renders speaker presets from 2.0 to 22.2, custom layouts up to 64 channels, and binaural output (SADIE II HRTFs or a SOFA file);
  - exports reconstructed ADM BWF.

  The README states it "is not affiliated with, endorsed by, or sponsored by Dolby Laboratories". It also says the decoded objects "are carrier-local reconstruction outputs, not recovery of the original authored Atmos objects", and that the speaker/binaural bridge is "experimental and profile-bounded" — [OpenJOC README](https://raw.githubusercontent.com/chyinan/OpenJOC/master/README.md)
- OpenJOC exposes a Rust API (`OpenJocSession`), a versioned C ABI with opaque handles and panic containment, and a CLI (`render-joc`, `inspect`, `export-adm`). It provides a Windows package with "an OpenJOC-enabled LAV Audio Decoder that installs beside stock LAV", plus FFmpeg, GStreamer, mpv and DirectShow/LAV integrations. Its validation is a self-published 20-probe "JOCForge census" (19 raw probes rendered, 1 CMAF probe passed container decode). It states that physical multichannel hardware validation is still needed — [OpenJOC README](https://raw.githubusercontent.com/chyinan/OpenJOC/master/README.md)
- Repository metadata (verified via GitHub API): created 2026-08-04, last push 2026-11-28, 279 stars, license Apache-2.0 — [chyinan/OpenJOC](https://github.com/chyinan/OpenJOC)

### Inferences
- **Usability from a Windows media player:**
  - **Cavern** is .NET Standard, so it is directly referenceable from a C#/WinUI/UWP app. Its `Cavern.Format` API exposes `AudioReader.Open(...)` with format auto-detection, and the `Listener`/`Source` renderer. But its license (no selling, no ads, mandatory attribution, same-licence-for-modifications, permission for public use) is incompatible with most permissive or commercial distribution, and is arguably incompatible with GPL/LGPL mixing. Treat it as source-available. A "Cavern Pro" licence must be negotiated with the author for anything closed or commercial.
  - **OpenJOC** has an Apache-2.0 core with a C ABI and an existing LAV/DirectShow and FFmpeg integration. It is the more embeddable option technically and license-wise. Only the **core** is Apache-2.0, though: the README says integration bundles carry extra terms. Its THIRD_PARTY_NOTICES.md says the bundled mpv is GPL-2.0-or-later and the FFmpeg build uses `--enable-version3` (LGPL-3.0/GPL-3.0 terms). LAV Filters upstream is GPL (background knowledge). So the Windows LAV/mpv bundles are not Apache-only; linking only the core C ABI avoids that. It is about 4 months old (repo created 2026-08-04) and self-validated — [OpenJOC THIRD_PARTY_NOTICES.md](https://github.com/chyinan/OpenJOC/blob/master/THIRD_PARTY_NOTICES.md)
  - For either, a player would detect JOC (FFmpeg profile 30), feed raw E-AC-3 frames to the JOC library instead of libavcodec, and receive 7.1.4 (or another layout or binaural) PCM to send to WASAPI. That PCM is not Dolby-rendered Atmos. With an HDMI AVR, bitstream passthrough remains the only path to Dolby's own renderer.
- Neither project's rendering can be claimed as "Dolby Atmos". Dolby trademarks and certification still apply regardless of patents (see Section 4).
- Accuracy: both projects implement the published TS 103 420 decoding, so object reconstruction can in principle be accurate to the standard, apart from QMF and interpolation details. Rendering of objects to speakers uses each project's own panner, so results will differ from a Dolby renderer. Forum reports for Cavern mention occasional artifacts and placement oddities.

### Gaps
- I found no independent, objective comparison (for example a null test against the Dolby Reference Player or Dolby Media Encoder decode) for either Cavern or OpenJOC.
- I found no record of DMCA takedowns, cease-and-desist letters or patent assertions by Dolby against Cavern, OpenJOC, or the dolby-atmos-encoder project. Absence of evidence is not evidence of safety.
- I did not test whether either library correctly decodes "Audio_ID_special_6ch_640kbps_ddp_joc.mp4".
- I did not survey other projects (for example any AC-4 A-JOC decoders) beyond search results.

## 4. Patent and legal status: E-AC-3 core versus JOC

### Takeaway
- **AC-3** patents expired by March 2017.
- **E-AC-3**: the last US patent commonly cited, US7516064 (adaptive hybrid transform), is listed by Google Patents as "Expired – Lifetime" with an adjusted expiry of **2026-01-30**. As of late 2026, bundling a 5.1/7.1 E-AC-3 core decoder (FFmpeg's) in a free player is very likely free of US patent encumbrance. Trademarks and Dolby logo or certification rules still apply.
- **JOC**: Dolby's "Reconstruction of audio scenes from a downmix" family (priority 2013-05-24, by the JOC paper's authors) is **active**, with anticipated US expiries around **2034** and a continuation pending since 2025. Its claims appear to read on JOC-style reconstruction of objects from a downmix. I did **not** confirm this through an ETSI essentiality declaration or a claim chart. Shipping a JOC decoder therefore plausibly carries patent risk until about 2034 unless licensed from Dolby.

### Cited Findings
- US7516064B2, "Adaptive hybrid transform for signal analysis and synthesis", Dolby Laboratories Licensing Corp, priority and filing 2004-02-19: Status "Expired – Lifetime", adjusted expiration 2026-01-30 (verified on Google Patents; Google labels status as an assumption, not a legal conclusion) — [Google Patents US7516064B2](https://patents.google.com/patent/US7516064B2/en)
- Phoronix reported in early 2026 that this is believed to be the last E-AC-3 patent and that readers believe "the last of the E-AC3 patents have now expired". This is a news report, not a legal opinion; the page returned 403 to my fetcher, so I relied on the search snippet — [Phoronix](https://www.phoronix.com/news/Dolby-Digital-Plus-E-AC3-2026)
- AC-3: the final related patents expired on 2017-03-20 — [Gigazine](https://gigazine.net/gsc_news/en/20170321-ac-3-patent-expired)
- A 2022 libav-user thread on whether FFmpeg users need a Dolby license for AC-3/E-AC-3 decoding notes that using Dolby branding requires a license and Dolby certification — [libav-user, Aug 2022](https://ffmpeg.org/pipermail/libav-user/2022-August/013129.html)
- JOC patent family "Reconstruction of audio scenes from a downmix" (inventors Hirvonen, Purnhagen, Samuelsson, Villemoes; assignee Dolby International AB; priority 2013-05-24). Google Patents lists these family members (verified 2026-11-29):

  | Patent | Status | Anticipated expiry |
  |---|---|---|
  | US12243542B2 (granted 2025-03-04) | Active | 2034-05-23 |
  | US10290304B2 | Active | 2034-11-09 |
  | US11580995B2 | Active | 2034-10-04 |
  | US9666198B2 | Active | not listed |
  | US10971163B2 | Active | not listed |
  | US11894003B2 | Active | not listed |
  | US20250266048A1 (filed 2025-02-27) | Pending | not listed |

  The claims cover decoding N audio signals from an M-channel downmix using reconstruction coefficients, which is the core JOC operation — [Google Patents US12243542B2](https://patents.google.com/patent/US12243542)
- The European counterpart is EP 2 973 551 (same title and priority) — [EPO publication](https://data.epo.org/publication-server/rest/v1.2/patents/EP2973551NWA2/document.html)
- A related Dolby filing, US12148435B2, claims decoding an audio scene from M downmix signals and L auxiliary signals with a reconstruction matrix. Its relation to the family above was not checked — [USPTO Gazette](https://patentsgazette.uspto.gov/week47/OG/html/1528-3/US12148435-20241119.html)
- A later Dolby patent, US11322164 ("Methods and devices for coding soundfield representation signals"), **mentions** JOC as prior context. It describes JOC as "parameter-controlled time/frequency dependent upmixing from a multi-channel downmix" referenced to TS 103 420 and AC-4 A-JOC. Being cited as context does not mean it claims JOC — [USPTO US11322164 PDF](https://image-ppubs.uspto.gov/dirsearch-public/print/downloadPdf/11322164) (search snippet only)
- ETSI TS 103 420 says IPRs essential to it "may have been declared to ETSI" in ETSI SR 000 314 / ipr.etsi.org. ETSI carried out no IPR search — [ETSI TS 103 420](https://www.etsi.org/deliver/etsi_TS/103400_103499/103420/01.02.01_60/ts_103420v010201p.pdf)

### Inferences
- **E-AC-3 core in a free Windows player:** the patent barrier appears gone as of 2026-01-30 (US). Other jurisdictions' AHT counterparts were filed in 2004 and would have reached their 20-year terms by about 2024 to 2025, which I have not verified. FFmpeg's E-AC-3 decoder (LGPL) has shipped in VLC, mpv and Kodi for years with no known Dolby enforcement. The remaining constraints are trademark ("Dolby", "Dolby Digital Plus", "Dolby Atmos", logos) and certification, not decoding.
- **JOC decoding:** the 2013-priority family is active until about 2034. Decoding JOC objects appears to practise the claimed reconstruction-from-downmix method (unconfirmed; no claim chart or essentiality declaration seen). A free or open-source player that bundles Cavern or OpenJOC would be exposed to Dolby patent claims in the US and likely the EU, whatever the code's license. Apache-2.0's patent grant covers only contributors' patents, not Dolby's. Neither project publishes a patent analysis; OpenJOC's README has no patent notice.
- **Lowest-risk Windows options:**
  - Use the OS-licensed Dolby path: Media Foundation's Dolby decoders or the Dolby Access app, for Windows Sonic/Dolby Atmos headphones or HDMI passthrough.
  - Use bitstream passthrough to an AVR.
  - In both cases the player detects JOC through FFmpeg's profile flag and hands the stream off, never decoding JOC itself.
  - An optional, user-installed plugin model (for example the OpenJOC-enabled LAV filter) shifts but does not remove the risk.
- No DRM circumvention is involved in any of this: DD+ JOC in local MP4/MKV files is unencrypted, and the open-source decoders implement a published ETSI standard.

### Gaps
- I could not verify the exact expiry of US9666198 and US10971163 (Google Patents did not list them), or whether any member has been abandoned or disclaimed.
- I did not consult ETSI's IPR database entries for TS 103 420 (they require a database query).
- I found no Dolby patent pool or licensing statement specifically for E-AC-3 decoding after 2026. Via Licensing / Access Advance-type pools were not checked.
- None of this is legal advice. The patent statuses are Google Patents' automated assumptions.
