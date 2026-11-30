# Dolby Atmos playback on Windows: a missing Dolby decoder strands the objects

*Research report, 2026-11-29, written before Marquee's design. Marquee took route 1 below; the tested recipe is in
[Dolby Vision and Atmos: findings](../dolby-vision-and-atmos.md).*

The Atmos object layer never reached Dolby Atmos for Headphones on the test PC because of two gaps. First, **every player tried decodes E-AC-3 with a decoder that ignores JOC by design**. Second, **the one decoder that can produce objects for Windows, Dolby's "Dolby Digital Plus decoder for PC OEMs" Store package, is not installed**. Dolby Atmos for Headphones is a renderer behind Windows Spatial Sound. It accepts PCM channels and positioned PCM objects, never a Dolby bitstream from an app ([Microsoft Learn](https://learn.microsoft.com/en-us/windows/win32/coreaudio/spatial-sound)). So the JOC decode has to happen inside the player's own process.

EMP (through FFmpegInteropX) and VLC decode with libavcodec. It reads only the 5.1 "downmix" core, which is why Dolby's test file plays as static. A custom Media Foundation (MF) test app fails with `MF_E_TOPO_CODEC_NOT_FOUND` because the test PC has only a COM redirect stub and two passthrough "converter" MFTs, the same as a Microsoft-image Windows 11 24H2+ install. Windows Media Player and Netflix succeed on OEM PCs because those images carry Dolby's package, whose MFT emits `MFAudioFormat_Float_SpatialObjects` into MF's audio renderer ([plezy #3044](https://github.com/edde746/plezy/issues/3044)).

For a WinUI 3 player, the strongest route is the same one. Detect JOC, then hand the compressed E-AC-3 to an MF pipeline that the system Dolby decoder can join. That requires the package on the machine, and so far a single developer's prototype is the only proof it works. HDMI bitstreaming serves receivers, not headphones. Virtualized 5.1/7.1 works everywhere today. Open-source JOC decoders function, but they carry real patent exposure until about 2034.

*Evidence labels:* **[verified]** means a primary document, source code, or a read-only inspection or test of a Windows 11 test PC. **[single-source]** means one report, mostly one developer's first-hand test in plezy issue #3044. **[inference]** means reasoning from those facts. Nothing here is legal advice.

## Dolby Atmos for Headphones renders objects; it never decodes bitstreams

Windows Spatial Sound is a sink API, `ISpatialAudioClient`, and apps feed it **float PCM**. That PCM comes either as static bed channels (up to 8.1.4.4, 17 channels) or as dynamic objects carrying 3D positions. Dolby Atmos for Headphones accepts **128** dynamic objects on Windows 11 22H2 and later. The renderer the user selects (Windows Sonic, Dolby Atmos for Headphones or DTS) then encodes or binauralizes that input in real time **[verified]** ([Microsoft Learn: Spatial Sound](https://learn.microsoft.com/en-us/windows/win32/coreaudio/spatial-sound); [object format sample](https://learn.microsoft.com/en-us/windows/win32/coreaudio/render-spatial-sound-using-spatial-audio-objects)).

MF reaches this platform through a decoder-side media type, `MFAudioFormat_Float_SpatialObjects`. It carries PCM objects plus an opaque metadata blob whose format is identified by `MF_MT_SPATIAL_AUDIO_OBJECT_METADATA_FORMAT_ID`, a GUID the decoder defines. If the active renderer does not support that metadata format, activation fails **[verified]** ([MF metadata attribute](https://learn.microsoft.com/en-us/windows/win32/medfound/mf-mt-spatial-audio-object-metadata-format-id); [ISpatialAudioMetadataClient](https://learn.microsoft.com/en-us/windows/win32/api/spatialaudiometadata/nn-spatialaudiometadata-ispatialaudiometadataclient)). In practice, only a Dolby decoder running inside the app's MF pipeline can feed Dolby object metadata to Dolby's renderer. Microsoft does say MF apps get Atmos without extra work, but that promise silently assumes the decoder is present.

Sending the bitstream straight to the endpoint fails in both audio modes. In **shared mode**, one developer found that a Dolby Atmos for Headphones endpoint answered `S_FALSE` to every IEC 61937 Dolby subtype: AC-3, E-AC-3, E-AC-3 Atmos, MLP, MAT 2.0 and MAT 2.1. MF's Streaming Audio Renderer (SAR) rejected IEC 61937 with `MF_E_INVALIDMEDIATYPE`, yet accepted `Float_SpatialObjects` and PCM **[single-source]** ([plezy #3044](https://github.com/edde746/plezy/issues/3044)). **Exclusive mode** is the only mode that allows non-PCM formats, and it bypasses the shared audio engine where spatial rendering runs **[verified]** ([Microsoft Learn: Exclusive-Mode Streams](https://learn.microsoft.com/en-us/windows/win32/CoreAudio/exclusive-mode-streams)). So an app that appears to "pass E-AC-3 to Atmos for Headphones" is really letting a licensed Dolby decoder inside its own process turn the stream into objects **[inference]**.

## FFmpeg-based players decode only the 5.1 downmix, which is why the test file plays static

DD+ JOC (ETSI TS 103 420) is an ordinary E-AC-3 stream whose decoded 5.1 channels serve as a **downmix**. JOC upmix matrices and object metadata (OAMD) travel in EMDF containers inside that stream. A JOC decoder moves the decoded core into the QMF domain, then matrix-multiplies it per time slot and subband to rebuild **up to 16 objects**. It outputs those objects as PCM with time-stamped position metadata. The standard explicitly expects a decoder built only to the base E-AC-3 spec (TS 102 366) to output just the channel-based downmix **[verified]** ([ETSI TS 103 420](https://www.etsi.org/deliver/etsi_TS/103400_103499/103420/01.02.01_60/ts_103420v010201p.pdf)).

**FFmpeg is exactly such a decoder.** Current master reads `flag_ec3_extension_type_a` and labels the stream "Dolby Digital Plus + Dolby Atmos" (`AV_PROFILE_EAC3_DDP_ATMOS`, value **30**). The entire tree contains no EMDF, OAMD or JOC code **[verified]** ([ac3_parser.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/ac3_parser.c); [ac3dec.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/ac3dec.c)).

**EMP inherits this unconditionally.** FFmpegInteropX's `AudioConfig.h` offers system-decoder switches only for MP3 and AAC, so E-AC-3 always goes to libavcodec and MF receives only core PCM **[verified]** ([FFmpegInteropX AudioConfig.h](https://github.com/ffmpeginteropx/FFmpegInteropX/blob/master/Source/AudioConfig.h)). VLC 3.0.24 almost certainly does the same, and its only Atmos path is HDMI passthrough to a receiver **[inference; VLC source not checked]**. Its tracker discusses passthrough and shows no JOC-decoding work ([VLC #25293](https://code.videolan.org/videolan/vlc/-/issues/25293)).

That explains `Audio_ID_special_6ch_640kbps_ddp_joc.mp4`. Its 5.1 core decodes to noise on front-left only. The most plausible reading is that Dolby built the file so that **only JOC reconstruction recombines the core channels into an intelligible channel-ID announcement**, which exposes any chain playing the core alone **[inference]**. Dolby publishes no description of how the file was made. Its delivery kit only documents a 5.1-core, 640 kbps Atmos test track ([Dolby DD+ Online Delivery Kit](https://ott.dolby.com/OnDelKits/DDP/Dolby_Digital_Plus_Online_Delivery_Kit_v1.4.1/Test_Signals/muxed_streams/MP4/MP4_Muxed_Streams.html)). The file therefore works as an **acceptance test**:

| What is heard | What it means |
| --- | --- |
| Static | Core-only decode |
| A recognizable ID, plus the taskbar's "Spatial sound in use: Dolby Atmos for Headphones" | Real JOC |

A labeled 5.1 test fits the same picture. Rears sounded behind the listener with Dolby Atmos for Headphones on and not with it off **[verified, local test]**, which proves the renderer virtualizes a decoded PCM bed. That is why EMP and VLC sound "spatial" on ordinary DD+ while losing heights and objects. It matches plezy's readings of an undocumented spatial status: **5** for FFmpeg 5.1 PCM and **3** for true Atmos **[single-source]** ([plezy #3044](https://github.com/edde746/plezy/issues/3044)).

## The test PC lacked the only decoder that emits objects

Two different "Dolby decoders" exist, and conflating them leads to wrong conclusions.

The **legacy inbox MFT** (`CLSID_CMSDDPlusDecMFT`, documented in `msauddecmft.dll`) outputs only PCM up to 7.1 or IEC 61937. It discards dependent substreams and has no object output **[verified]** ([Microsoft Learn: Dolby Audio Decoder](https://learn.microsoft.com/en-us/windows/win32/medfound/dolby-audio-decoder)). Functionally it matches FFmpeg's core-only output. A 2022 attempt to request `Float_SpatialObjects` from it crashed, and Microsoft staff said the type was unsupported ([MS Q&A 1040438](https://learn.microsoft.com/en-us/answers/questions/1040438/use-mfaudioformat-float-spatialobjects-subtype-mic)).

The **Dolby Store package** `DolbyLaboratories.DolbyDigitalPlusDecoderOEM` (Store ID 9NVJQJBDKN97) ([Microsoft Store](https://apps.microsoft.com/detail/9nvjqjbdkn97)) is different. Its "Dolby Digital Plus Decoder MFT" offered two `Float_SpatialObjects` output types (16 dynamic objects, 19 metadata items) alongside PCM and IEC 61937. A plain Win32 media session using it produced real Atmos for Headphones, and so did Windows Media Player with Dolby's JOC file **[single-source]** ([plezy #3044](https://github.com/edde746/plezy/issues/3044)). That test machine ran **the same Windows build and the same Dolby Access version (3.27.12250.0) as the test PC**, which is the strongest evidence that the package is the only missing piece.

Microsoft stopped including the Dolby decoder in clean Windows 11 24H2+ installs, keeping it only for upgrades and OEM preinstalls ([Microsoft Support](https://support.microsoft.com/en-us/windows/codecs-in-media-player-d5c2cdcd-83a2-4805-abb0-c6888138e456)). Dell says Dolby restricts the codec to OEM images and does not offer it separately. Factory, recovery and upgraded installs keep it, while Microsoft-image and Enterprise installs lack it ([Dell KB 000239726](https://www.dell.com/support/kbdoc/en-bd/000239726/dolby-digital-plus-codec-availability-in-various-windows-11-operating-system-images)). ASUS PCs pull the package from the Store automatically once the maker's audio driver is installed ([ASUS FAQ 1053935](https://asus.com/support/faq/1053935/)). On a PC from such a maker, a missing download may simply mean the maker's audio driver never triggered it.

Read-only inspection of the test PC matches the "no package" state exactly **[verified, local]**. The old decoder CLSID `{177C0AFE-900B-48d4-9E4C-57ADD250B3D4}` still exists but points to `DolbyDecMFT_redirect.dll`. That is a 67 KB stub whose strings include `OnGetDDPlusDecoderActivate`, and no real decoder DLL sits beside it. The CLSID is not registered as an MFT. The audio-decoder category holds only the "Dolby AC-3 and E-AC-3 IEC-61937 converter MFT" and the "Dolby TrueHD IEC-61937 converter MFT" from `mfaudiocnv.dll`. Meanwhile `mfplat.dll` names both `DolbyLaboratories.DolbyDigitalPlusDecoderOEM_rz1tebttyb220` and `Microsoft.DolbyAudioExtensions_8wekyb3d8bbwe` in its packaged-codec list, yet only Dolby Access and Dolby Vision Access were installed for the current user.

That explains **0xC00D5212 on the wired endpoint** **[inference, strongly supported]**. The topology loader finds only MFTs that output IEC 61937, the SAR refuses that format on a shared spatial endpoint, and no decoder remains. Dolby Access supplies the renderer and headphone licence, not a content decoder. **The silence over Bluetooth has no explanation in any source.** A missing decoder should fail identically on every endpoint. One untested hypothesis is that the Bluetooth endpoint accepted an IEC 61937 type during negotiation and then rendered nothing.

Netflix (app and Edge) likewise requires Dolby Access with Dolby Atmos for Headphones selected ([Netflix Help](https://help.netflix.com/node/14163)). It most plausibly uses this same MF decoder path, though Netflix does not document its pipeline **[inference]**.

## Five routes for an open-source player, ranked

All five routes share one building block. Use FFmpeg's profile 30 to send only JOC streams down a special path, and keep the existing FFmpeg PCM decode for everything else.

| Rank | Option | Requirements | Main risks | Confidence |
| --- | --- | --- | --- | --- |
| 1 | **Install the Dolby OEM decoder package and route JOC E-AC-3 through MF.** Use a media session, or a custom `IMFMediaSource` fed with FFmpeg-demuxed compressed packets and rendered by SAR. | The package from the official Store listing. Dolby Access with Atmos for Headphones enabled. MF, not FFmpeg, decoding the audio track. A/V sync bridged to the player's video clock. | Install may be refused on some hardware (Dell says it is not offered separately). Proof is one developer and one device. Bluetooth and device switching are untested. Users without the package need a fallback. | Medium on the test PC once installed **[single-source, same build]**. Low for users at large. |
| 2 | **Stay with decoded 5.1/7.1 PCM, virtualized by Atmos for Headphones.** This is what EMP does today. | None beyond today's setup | No heights or objects. JOC-only test content stays static. | High **[verified, local test]** |
| 3 | **HDMI bitstream passthrough.** IEC 61937 via FFmpeg's spdif packer, WASAPI exclusive; DD+ at 192 kHz/2 ch, TrueHD as MAT at 192 kHz/8 ch. | Atmos AVR, soundbar or TV over HDMI/eARC, and a driver that exposes the formats. The receiver renders the Atmos. | Useless for headphones, except a headphone-rendering decoder such as the Smyth Realiser A16. Bypasses Spatial Sound. Loses volume control and display-resample. | High for receivers **[verified docs]** |
| 4 | **OpenJOC → 7.1.4 PCM → `ISpatialAudioClient` static bed** | Rust C-ABI core (Apache-2.0) and the player's own WASAPI spatial output | JOC patent family active to about 2034. Project is about 4 months old and self-validated. Output is not rendered by Dolby. Bundled integrations carry GPL/LGPL-3 terms. | Low to medium **[claimed + inference]** |
| 5 | **Cavern** (.NET, full JOC chain), or a commercial Dolby SDK | Cavern's custom licence, or a MainConcept-type contract | Cavern bans selling and ads and is not OSI open source; it carries the same patent exposure. SDKs are corporate deals. | Low as a fit |

### Option 1: let MF and Dolby's decoder own the audio track

**Option 1 is the only path to genuine Dolby-rendered objects on headphones.** Two variants are proven by the same single source. One is a media session with a partial topology: an MF source connected to `MFCreateAudioRendererActivate`, with the topology loader inserting the decoder. The other is a custom `IMFMediaSource` fed with compressed packets, used in an mpv prototype audio output. Hand-driving the MFT with plain `IMFSample`s fails with `E_NOINTERFACE` ([plezy #3044](https://github.com/edde746/plezy/issues/3044)).

For Stremio streams, the custom-source variant fits best **[inference]**. FFmpeg stays the demuxer for whatever container or HTTP stream Stremio hands over, and MF receives only the E-AC-3 track to decode. A smaller change inside FFmpegInteropX remains untested: a "SystemDecoderEAC3" switch, mirroring the AAC one, that passes compressed E-AC-3 through `MediaStreamSource` to MediaPlayer. Treat that as an experiment, not a plan. Another project merged a MediaPlayer route and still labels it unverified ([lokal PR #277](https://github.com/CHEYCKIT/lokal/pull/277)).

**The first practical steps** are these. Check whether the PC maker's audio driver is the channel that pulls the package, as on ASUS, and reinstall that driver. If nothing appears, try the official [Store listing 9NVJQJBDKN97](https://apps.microsoft.com/detail/9nvjqjbdkn97), never the free-codecs mirror. Then confirm that `MFTEnumEx` returns a DD+ decoder, play the JOC test file in Windows Media Player, and listen for the ID. Adobe and Plex forum users report installing the package themselves, but they do not say whether their PCs were OEM machines ([Adobe community](https://community.adobe.com/t5/premiere-pro-discussions/no-ac3-codec-in-windows-11-24h2-solution-is-needed/m-p/14655177)).

### Options 2 and 3: the reliable fallbacks

Option 2 is the honest default. Feeding FFmpeg's 7.1 output into a static-bed `ISpatialAudioClient` stream changes nothing essential, because the objects are already gone by then.

Option 3 is thoroughly documented, including the IEC 61937 format structures, the DD+ Atmos and MAT subtype GUIDs, and the 4× link rate ([Microsoft Learn: IEC 61937 formats](https://learn.microsoft.com/en-us/windows/win32/coreaudio/representing-formats-for-iec-61937-transmissions)). mpv and Kodi already ship it ([mpv manual](https://mpv.io/manual/stable/)). It also carries the lowest legal risk, because nothing is decoded. It does nothing for headphones.

Pack whole frames in the player rather than using the MF decoder's IEC output, which carries only independent substream 0. TS 103 420 places the JOC payload in the last dependent substream when one exists **[verified spec; inference for practice]**.

### Options 4 and 5: open-source JOC and its legal cost

Option 4 rests on two facts. OpenJOC claims 2.0–22.2 and binaural rendering from decoded JOC ([OpenJOC README](https://raw.githubusercontent.com/chyinan/OpenJOC/master/README.md)), and Spatial Sound accepts 7.1.4 inside its 8.1.4.4 bed. Combined, they would let Atmos for Headphones virtualize real height content **[inference]**, but the objects would be OpenJOC's reconstruction passed through OpenJOC's own panner.

**Legal exposure is the real cost.** Dolby's "Reconstruction of audio scenes from a downmix" patent family is active, with anticipated US expiries in 2034 ([Google Patents US12243542B2](https://patents.google.com/patent/US12243542)). Its claims appear to read on JOC, although no claim chart or essentiality declaration was found. Apache-2.0's patent grant does not cover Dolby's patents. If a player offers OpenJOC at all, it should be a separately distributed plugin that users install themselves.

The E-AC-3 *core* is different. Its last US patent reportedly expired on 2026-01-30 ([Google Patents US7516064B2](https://patents.google.com/patent/US7516064B2/en)), so a libavcodec decode is low-risk in the US. Dolby trademarks and logos still require a licence ([libav-user](https://ffmpeg.org/pipermail/libav-user/2022-August/013129.html)).

Cavern implements the full chain in .NET. Its licence bans selling and ads and mandates attribution ([Cavern LICENSE](https://raw.githubusercontent.com/VoidXH/Cavern/master/LICENSE.md)), which makes it a poor fit for an open-source app that others may redistribute.

## Evidence ledger: what each claim rests on

This table sorts the report's load-bearing claims by evidence tier, to show which conclusions would move if one source proves wrong.

| Claim | Tier |
| --- | --- |
| Atmos for Headphones takes PCM beds and objects; MF uses `Float_SpatialObjects` plus decoder metadata | Verified (Microsoft Learn) |
| FFmpeg detects JOC (profile 30) but decodes only the core; FFmpegInteropX has no E-AC-3 system-decoder switch | Verified (source code) |
| Legacy inbox MFT has no object output and drops dependent substreams | Verified (Microsoft Learn) |
| The test PC has only the redirect stub and the IEC 61937 converters, with no decoder package; mfplat lists both Dolby package names | Verified (local inspection) |
| Atmos for Headphones spatializes decoded 5.1 PCM | Verified (local test) |
| Dolby OEM package emits `Float_SpatialObjects`; media session yields real Atmos; WMP renders the JOC file; shared mode refuses IEC 61937 on headphones | Single-source (plezy #3044, same build as the test PC) |
| Package is OEM-gated (Dell) and auto-installed via OEM drivers (ASUS) | Single-source each; forum reports partly conflict |
| VLC 3.0.24 decodes via libavcodec | Inference (source not checked) |
| Netflix uses the MF Dolby decoder path | Inference |
| Test file's core is deliberately unintelligible without JOC | Inference |
| Cause of Bluetooth silence | Unknown; hypothesis only |
| A `MediaStreamSource` route in FFmpegInteropX reaches objects | Untested |
| OpenJOC into a static bed gives virtualized heights; JOC patents read on it | Inference |

## Conclusion

The barrier is neither Windows' audio engine nor the headphones. It is one licensed component that Dolby now distributes only through OEM channels. A player built on FFmpegInteropX meets a second barrier: the library decodes everything itself, so it would never pick up that component even if it were installed. That reframes the engineering. The job is not to decode Atmos but to detect profile 30 and step aside. Let MF and Dolby's decoder own the audio path wherever they exist, and fall back to virtualized PCM wherever they don't.

The cheapest high-value experiment is now clear. Get the package installed, through the OEM audio driver or the official Store listing. Then run Dolby's JOC file through WMP and through a minimal MF media session. If the ID is heard instead of static, build the MF hand-off. If the package cannot be installed, the ceiling on that PC is virtualized 5.1/7.1, unless OpenJOC's patent and maturity risk is accepted.
