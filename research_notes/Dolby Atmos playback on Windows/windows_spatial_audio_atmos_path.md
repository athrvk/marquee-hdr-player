# How Dolby Atmos reaches "Dolby Atmos for Headphones" through Windows Spatial Sound, and which PC apps deliver object Atmos

Research date: 2026-11-29. Target: Windows 10/11 PCs. Older info is flagged. "Documented" means Microsoft, Dolby or vendor docs. "Anecdote" means a forum post, issue tracker or press. Local observations from the user's own machine (Windows 11 build 26300) are labeled **[LOCAL]**. They are not web research, but they bear directly on the observed failure.

## 1. How the Windows spatial audio platform works, and what Dolby Atmos for Headphones accepts

### Takeaway
Microsoft Spatial Sound is a sink API, `ISpatialAudioClient`. Apps feed it **PCM audio objects**: static bed channels up to 8.1.4.4, plus dynamic objects with 3D positions. The renderer the user picks in the endpoint's "Spatial sound format" setting (Windows Sonic, Dolby Atmos for Headphones, DTS) encodes or virtualizes them. The documented object format is float PCM. No public doc says the headphone renderer accepts an encoded Dolby bitstream (DD+, MAT) from an app. Media Foundation (MF) reaches the platform by **decoding in-process** to a spatial-objects PCM media type plus opaque metadata.

### Cited Findings
- The spatial APIs let apps "create audio objects that emit audio from positions in 3D space". Dynamic objects can be placed anywhere, and static objects map to "one of 17 pre-defined static channels (8.1.4.4)". The output format "is selected by the user, and can be abstracted" from the app. — [Microsoft Learn: Spatial Sound for app developers](https://learn.microsoft.com/en-us/windows/win32/coreaudio/spatial-sound)
- "The platform fully supports real-time Dolby Atmos encoding for both HDMI and stereo headphone output, DTS:X for Headphones, and Windows Sonic for Headphones encoding for stereo headphones." The renderer encodes in real time from objects. — [Microsoft Learn: Spatial Sound](https://learn.microsoft.com/en-us/windows/win32/coreaudio/spatial-sound)
- "Microsoft Spatial Sound support is also integrated into Media Foundation; apps that use media foundation can successfully play Dolby Atmos content with no additional implementation." — [Microsoft Learn: Spatial Sound](https://learn.microsoft.com/en-us/windows/win32/coreaudio/spatial-sound)
- `ISpatialAudioClient` "has many similarities to IAudioClient". It supports static objects forming a channel bed up to 8.1.4.4 and dynamic objects positioned in 3D space. The coding pattern is: create objects, "feed each object's audio buffer each frame", and update dynamic objects' positions. — [Microsoft Learn: Spatial Sound](https://learn.microsoft.com/en-us/windows/win32/coreaudio/spatial-sound)
- Dynamic objects deliver "metadata plus audio buffer" to the renderer. — [Microsoft Learn: Spatial Sound](https://learn.microsoft.com/en-us/windows/win32/coreaudio/spatial-sound)
- Object budgets on Windows since the May servicing release of build 22621 (Windows 11 22H2):

  | Format | Bed | Dynamic objects |
  | --- | --- | --- |
  | Dolby Atmos (Headphones) | 17 (8.1.4.4) | 128 |
  | Dolby Atmos home theater (HDMI) | 12 (7.1.4) | 20 |
  | Windows Sonic | 17 | 128 |

  Earlier releases: Dolby Atmos (Headphones) had 16 dynamic objects. — [Microsoft Learn: Spatial Sound](https://learn.microsoft.com/en-us/windows/win32/coreaudio/spatial-sound)
- If Spatial Sound is not enabled on the endpoint, `ISpatialAudioClient::GetMaxDynamicObjectCount` returns 0. Users enable it per device under Sound > Device properties > "Spatial sound format", or from the taskbar volume icon. — [Microsoft Learn: Spatial Sound](https://learn.microsoft.com/en-us/windows/win32/coreaudio/spatial-sound)
- The sample object stream format is `WAVE_FORMAT_IEEE_FLOAT`, 32-bit, 48 kHz, mono per object. It is checked with `ISpatialAudioClient::IsAudioObjectFormatSupported` and passed as `streamParams.ObjectFormat`. — [Microsoft Learn: Render spatial sound using spatial audio objects](https://learn.microsoft.com/en-us/windows/win32/coreaudio/render-spatial-sound-using-spatial-audio-objects)
- `ISpatialAudioClient2` arrived in Windows 11 (build 22000). It adds offload, where large buffers of 1-2 s go to the driver, via `IsOffloadCapable` and `SPATIAL_AUDIO_STREAM_OPTIONS_OFFLOAD` in the `...ActivationParams2` structs. It only applies to certain audio categories. It is about buffering and power, not encoded formats. — [Microsoft Learn: ISpatialAudioClient2](https://learn.microsoft.com/en-us/windows/win32/api/spatialaudioclient/nn-spatialaudioclient-ispatialaudioclient2); [IsOffloadCapable](https://learn.microsoft.com/en-us/windows/win32/api/spatialaudioclient/nf-spatialaudioclient-ispatialaudioclient2-isoffloadcapable)
- There is a metadata path for decoders. `MF_MT_SPATIAL_AUDIO_OBJECT_METADATA_FORMAT_ID` is "a decoder-defined GUID that identifies the spatial audio metadata format". The blob is written with `ISpatialAudioMetadataWriter`, is "opaque to the Media Foundation pipeline", and a downstream component that doesn't support the format "should reject the input media type". Minimum OS: Windows 10 1703. — [Microsoft Learn: MF_MT_SPATIAL_AUDIO_OBJECT_METADATA_FORMAT_ID](https://learn.microsoft.com/en-us/windows/win32/medfound/mf-mt-spatial-audio-object-metadata-format-id)
- `ISpatialAudioMetadataClient` activates metadata items for a given format ID. "If the specified format is not supported by the current audio render endpoint, the class factory will not successfully activate". So the metadata format, for example Dolby's, must be supported by the active spatial renderer. Minimum OS: Windows 10 1703. — [Microsoft Learn: ISpatialAudioMetadataClient](https://learn.microsoft.com/en-us/windows/win32/api/spatialaudiometadata/nn-spatialaudiometadata-ispatialaudiometadataclient)
- `MFAudioFormat_Float_SpatialObjects` is listed among MF audio subtypes as uncompressed IEEE float audio with no WAVE_FORMAT equivalent. This is the "PCM objects + metadata" media type. — [Microsoft Learn: Audio Subtype GUIDs](https://learn.microsoft.com/en-us/windows/win32/medfound/audio-subtype-guids)
- Bitstream formats are refused in shared mode (anecdote, first-hand, Nov 2026). A developer tested `IAudioClient::IsFormatSupported(AUDCLNT_SHAREMODE_SHARED, …)` on a USB DAC endpoint set to Dolby Atmos for Headphones. It returned `S_FALSE` for every IEC 61937 Dolby subtype tried: AC-3, E-AC-3, E-AC-3 Atmos, MLP, MAT 2.0 and MAT 2.1. The MF Streaming Audio Renderer (SAR) returned `MF_E_INVALIDMEDIATYPE` for IEC 61937 types but `S_OK` for `MFAudioFormat_Float_SpatialObjects` and PCM. Exclusive-mode passthrough "goes around the audio engine, so it can never feed Dolby Atmos for Headphones." — [GitHub plezy issue #3044](https://github.com/edde746/plezy/issues/3044)

### Inferences
- Dolby Atmos for Headphones is a renderer behind `ISpatialAudioClient`. Its input is PCM objects plus position metadata, either from the app or from MF's decoder via a Dolby metadata format ID. It is not a bitstream decoder on the endpoint.
- An app cannot "hand E-AC-3 to the endpoint" for headphone rendering. Shared mode refuses IEC 61937, and exclusive mode bypasses the engine and the renderer. The JOC decode must happen in the app's process, through a licensed Dolby decoder that outputs objects plus Dolby metadata.
- On HDMI, "Dolby Atmos for home theater" re-encodes objects in real time for the AVR. This also starts from objects, not from the app's bitstream. HDMI passthrough of an app's bitstream is a separate, exclusive-mode path that bypasses Spatial Sound.

### Gaps
- How Dolby's renderer technically plugs in: as a spatial audio renderer/"spatial audio platform extension" delivered by the Dolby Access package, or as an APO. No public doc describing the plug-in mechanism was found.
- The Dolby metadata format GUID and whether third-party apps may write that format themselves through `ISpatialAudioObjectRenderStreamForMetadata`. No public doc names it, and Dolby licensing would presumably govern it.
- Whether `SpatialAudioFormatSubtype` (WinRT) values map one-to-one to these renderers was not confirmed in this pass.

## 2. Does Windows/MF support passing DD+ (JOC) so Dolby renders it? Conditions, and why the user's pipeline fails

### Takeaway
There is **no "encoded passthrough to the spatial endpoint" path**. What exists is an **in-process MF path**: a Dolby DD+ decoder MFT decodes E-AC-3 JOC to `MFAudioFormat_Float_SpatialObjects` plus Dolby metadata, the MF SAR accepts it, and Dolby Atmos for Headphones renders the objects. Two different decoders are easy to confuse:
- The **documented in-box decoder** (msauddecmft, `CLSID_CMSDDPlusDecMFT`). It is documented as PCM/IEC 61937 output only and skips dependent substreams, so it produces no objects.
- The **Dolby Store package "Dolby Digital Plus Decoder for PC OEMs"** (`DolbyLaboratories.DolbyDigitalPlusDecoderOEM`). A first-hand test shows it exposes SpatialObjects output. Its availability is OEM-gated, and it is missing from Microsoft and Enterprise images of Windows 11 24H2 and later.

The user's `MF_E_TOPO_CODEC_NOT_FOUND` (0xC00D5212) fits that decoder being absent. **[LOCAL]** It is not installed on this machine.

### Cited Findings
- **Documented in-box decoder (doc dated 2018):** the "Dolby audio decoder" MFT, `CLSID_CMSDDPlusDecMFT`, Msauddecmft.dll.
  - Inputs: AC-3 and `MFAudioFormat_Dolby_Digital_Plus`.
  - Outputs only: `MFAudioFormat_Dolby_AC3_SPDIF`, `KSDATAFORMAT_SUBTYPE_IEC61937_DOLBY_DIGITAL_PLUS` (for HDMI), and `MFAudioFormat_Float`/`MFAudioFormat_PCM` up to 7.1.
  - "If the stream is Dolby Digital Plus with more than one independent substream, only independent substream 0 is decoded… In addition, the decoder skips all dependent substreams."
  - It is registered with `MFT_ENUM_FLAG_FIELDOFUSE`: it "must be unlocked by the application before use".
  - It "supports decryption and decoding of streams that are protected by DRM".

  — [Microsoft Learn: Dolby Audio Decoder](https://learn.microsoft.com/en-us/windows/win32/medfound/dolby-audio-decoder)
- A 2022 MS Q&A thread: a developer setting `MFAudioFormat_Float_SpatialObjects` as the DD+ decoder MFT's output crashed in `ProcessOutput`. Microsoft staff replied that per the docs the decoder "does not appear to support" that subtype. There was no resolution. — [Microsoft Q&A 1040438](https://learn.microsoft.com/en-us/answers/questions/1040438/use-mfaudioformat-float-spatialobjects-subtype-mic)
- Dolby's Windows licensing agreement defines the "Dolby Digital Plus Consumer Decoder" licensed in Windows as limited to up to 5.1 channels. This is per a search-result summary; the FAQ page itself did not render. — [Dolby Windows licensing agreement](https://professional.dolby.com/licensing/windows-agreement/)
- **Windows 11 24H2 removal:**
  - Dell says DD+ is present on factory, OEM-recovery and upgraded 24H2 installs.
  - It is **absent** on "Windows 11 24H2 installed from a Microsoft operating system image" and on Enterprise images.
  - "Dolby Laboratories limits the DD+ codec to OEM Windows 11 images" and "does not offer the codec as a separate download."
  - "DD+ content can still be played at a lower quality level without the DD+ codec."

  — [Dell KB 000239726 (modified Oct 2026)](https://www.dell.com/support/kbdoc/en-au/000239726/dolby-digital-plus-codec-tilgjengelighet-i-ulike-windows-11-operativsystemer?lang=en)
- ASUS: from 24H2 the Dolby Digital/DD+ decoders "are not pre-installed". On supported models, the decoders come in the factory audio drivers or are auto-downloaded from the Microsoft Store after the model's audio driver is installed. — [ASUS FAQ 1053935 (updated Oct 2025)](https://www.asus.com/support/faq/1053935/)
- Press confirms the 24H2 drop of AC-3 support on clean installs (May 2024). — [gHacks](https://www.ghacks.net/2024/05/29/microsoft-drops-ac-3-dolby-digital-codec-support-in-windows-11-version-24h2/); user reports: [Plex forum](https://forums.plex.tv/t/dolby-digital-ac-3-no-longer-supported-by-default-in-windows-11-version-24h2/904976)
- The Store package name `DolbyLaboratories.DolbyDigitalPlusDecoderOEM` (v1.2.588.0) appears on an unofficial mirror. Treat it as unverified distribution. — [free-codecs.com](https://free-codecs.com/download/dolby-digital-plus-decoder-for-pc-oems.htm)
- **First-hand MF test (anecdote: single author, Nov 2026, Windows 11 26H2 build 26300.9818, Dolby Access 3.27.12250.0, USB DAC, Dolby Atmos for Headphones):**
  1. `MFTEnumEx` returned "Dolby Digital Plus Decoder MFT" from `DolbyLaboratories.DolbyDigitalPlusDecoderOEM` 1.2.591.0.
  2. With E-AC-3 5.1/48 kHz input, its output types included two `MFAudioFormat_Float_SpatialObjects` types (16 dynamic objects, 19 metadata items) as well as IEC 61937 and PCM.
  3. SAR accepted the SpatialObjects and PCM types and rejected the IEC 61937 types.
  4. Driving the MFT by hand with a plain `IMFSample` failed with `E_NOINTERFACE`. The author suspects it needs a pipeline-allocated spatial sample.
  5. A **full media session** with a partial topology (MF MP4 source → `MFCreateAudioRendererActivate`, the loader inserting the decoder) produced real Atmos. The taskbar showed "Spatial Sound in use: Dolby Atmos for Headphones".
  6. The undocumented spatial status read via WNF was 3 (Atmos) versus 5 for ordinary 5.1 PCM.
  7. Decoded 5.1 PCM from FFmpeg via shared WASAPI "only virtualizes that bed".

  — [GitHub plezy issue #3044](https://github.com/edde746/plezy/issues/3044)
- The same author built a working mpv prototype audio output, "mediafoundation", that feeds compressed E-AC-3 into this MF topology and declines when the decoder won't output objects. It is unmerged as of the issue, and the author lists the untested cases. — [plezy issue #3044](https://github.com/edde746/plezy/issues/3044)
- Another project's PR (merged Oct 2026) added a WinRT MediaPlayer/MF route for E-AC-3 JOC to headphones but labels it "unverified". It notes that opening E-AC-3 in MF "does not prove JOC objects were rendered", and that it needs a DD+ decoder "which some installs lack". Weak evidence. — [GitHub CHEYCKIT/lokal PR #277](https://github.com/CHEYCKIT/lokal/pull/277)
- `AudioEncodingProperties.IsSpatial` (Windows 10 1703+) is documented only generically: true "if the audio is encoded with spatial audio information". The doc does not mention Atmos or JOC. — [Microsoft Learn: AudioEncodingProperties.IsSpatial](https://learn.microsoft.com/en-us/uwp/api/windows.media.mediaproperties.audioencodingproperties.isspatial?view=winrt-26100)
- **[LOCAL] Packages:** `Get-AppxPackage *Dolby*` lists only `DolbyLaboratories.DolbyAccess 3.27.12250.0` and `DolbyLaboratories.DolbyVisionAccess`. **No `DolbyDigitalPlusDecoderOEM` package is installed.**
- **[LOCAL] Registered MFTs:** classic HKLM MF transform registrations include only "Dolby AC-3 and E-AC-3 IEC-61937 converter MFT" and "Dolby TrueHD IEC-61937 converter MFT" (packetizers for passthrough). There is no PCM/object-producing Dolby decoder MFT. `msauddecmft.dll` exists on disk.

### Inferences
- **Most likely cause of 0xC00D5212 on the wired endpoint:**
  - No installed MFT can turn E-AC-3 into a type the SAR accepts on a non-HDMI shared-mode endpoint.
  - The OEM DD+ decoder package is absent (**[LOCAL]**), and the only E-AC-3-accepting MFTs present output IEC 61937, which the SAR rejects there.
  - So the topology loader finds no decoder, which gives `MF_E_TOPO_CODEC_NOT_FOUND`.
  - Dolby Access alone does not supply a DD+ decoder. It supplies the renderer and licence.
- **The decoded 5.1 PCM path works for a different reason.** The app's own decoder (FFmpeg) produces a plain channel bed, which any spatial renderer virtualizes. But FFmpeg has no JOC decoder, so the objects and height content are lost. Status 5, "bed only", per the Plezy measurements.
- **Bluetooth silence is unexplained.** A missing decoder should fail the same way on both endpoints. Bluetooth giving silence rather than a topology error suggests endpoint-dependent negotiation, for example an IEC 61937 type being accepted at media-type time but not rendered, or a different renderer/format path on the Bluetooth endpoint. Untested hypothesis.
- **Discriminating test:**
  1. Play the same DD+ JOC MP4 in Windows Media Player on the same endpoint and watch for the taskbar "Spatial sound in use: Dolby Atmos for Headphones" indicator.
  2. If it fails there too, the decoder is missing. Install the OEM decoder (OEM image/driver or Store auto-install on supported hardware) or use a machine that has it.
  3. If it works, the decoder is present and the fault is in the app's topology. Use a partial topology with `MFCreateAudioRendererActivate`, or WinRT MediaPlayer, and let MF negotiate SpatialObjects. Do not hand-drive the MFT with plain `IMFSample`s.
  4. Also confirm the decoder via `MFTEnumEx(MFT_CATEGORY_AUDIO_DECODER, …, MFAudioFormat_Dolby_Digital_Plus input)` including packaged/field-of-use MFTs.
- The documented in-box decoder's "skips all dependent substreams", together with the 5.1 licence definition, suggests JOC object output is a capability of the newer Dolby-supplied OEM decoder, not the 2018-documented Microsoft MFT. Microsoft's doc has not been updated to say so.
- On HDMI, the documented decoder can emit `IEC61937_DOLBY_DIGITAL_PLUS` for bitstream output to an AVR, which would carry JOC to the AVR. That is HDMI passthrough, not Atmos for Headphones.

### Gaps
- No official Microsoft or Dolby doc states that the DD+ decoder outputs `MFAudioFormat_Float_SpatialObjects` or describes the Dolby metadata GUID. This rests on one first-hand test.
- Whether field-of-use unlocking is needed for the OEM decoder in desktop apps. The Plezy test ran from an ordinary Win32 process via a media session without mentioning unlocking.
- What `IsSpatial` reports for an E-AC-3 JOC track. Not documented, and no first-hand report was found.
- Whether the OEM decoder can be legitimately obtained on a non-OEM or clean 24H2+ image. Dell says no; ASUS says the Store auto-installs it on supported models.
- Behaviour over Bluetooth endpoints with Dolby Atmos for Headphones. No sources found.

## 3. Which apps deliver real object Atmos on Windows PCs with headphones, and how

### Takeaway
Apps that get real object Atmos on headphones either use the **MF pipeline**, where the Dolby decoder outputs objects to Spatial Sound (Netflix app/Edge, Windows Media Player / Movies & TV, Apple Music), or they **author objects themselves** via `ISpatialAudioClient` (games and middleware). All require Dolby Access with Dolby Atmos for Headphones selected. Evidence for Disney+, Prime Video and the Apple TV app on Windows headphones is missing or negative.

### Cited Findings
- **Netflix (Windows app and Edge):**
  - Netflix says: "For Dolby Atmos capable Windows computers, select TV shows and movies are available in Dolby Atmos audio" via Edge or the Netflix app for Windows. — [Netflix Help: Netflix on Windows](https://help.netflix.com/en/node/23931)
  - Its 5.1 troubleshooting page says to install Dolby Access, select "Dolby Atmos for home theater" or "Dolby Atmos for Headphones" under Spatial sound format, then restart Edge or the Netflix app. Windows 10+ only. — [Netflix Help: Can't get 5.1 surround sound](https://help.netflix.com/node/14163)
  - Atmos requires a plan that supports Ultra HD streaming, a "Dolby Atmos-capable audio system", and streaming quality High/Auto. — [Netflix Help: Dolby Atmos on Netflix](https://help.netflix.com/node/64066)
  - **Older info (2018):** the Netflix Windows 10 app gained Atmos in Feb 2018, requiring the Fall Creators Update (build 16299). — [Windows Latest (2018)](https://www.windowslatest.com/2018/02/13/netflix-windows-10-updated-support-dolby-atmos/); [WinFuture (2018)](https://winfuture.de/news,101878.html)
- **Movies & TV / Windows Media Player:**
  - **Older info (2017):** with the Creators Update, Atmos playback was initially limited to the stock Movies & TV app, and Dolby said Atmos was available "only via the Windows 10 OS and Microsoft Edge". — [How-To Geek](https://www.howtogeek.com/309853/how-to-use-dolby-atmos-surround-sound-on-windows-10/); [Dolby Access page](https://www.dolby.com/es/apps/dolby-access-gaming)
  - **Current (anecdote, Nov 2026):** Windows Media Player renders Dolby's DD+JOC test file as Atmos (WNF status 3, taskbar indicator) when the OEM DD+ decoder is present. — [plezy issue #3044](https://github.com/edde746/plezy/issues/3044)
- **Apple Music for Windows:** as of Apr 2025 it plays Dolby Atmos spatial audio on PCs. Windows doesn't include the Atmos codec, so users install Dolby Access. The headphone licence reportedly costs $14.99. — [9to5Mac (Apr 2025)](https://9to5mac.com/2025/04/04/apple-music-windows-dolby-atmos/); [Cult of Mac](https://www.cultofmac.com/?p=895706); [Apple Support: Apple Music for Windows](https://support.apple.com/guide/music-windows/musf7d98bef8/windows)
- **Apple TV app for Windows:** a preview-era review said Dolby Atmos "doesn't appear to work". This is old and possibly superseded. — [TechRadar](https://techradar.com/news/apple-music-and-apple-tv-are-now-on-windows-11-but-with-some-catches)
- **Games and middleware:** games use `ISpatialAudioClient` directly, through a 7.1.4 bed, a bed plus a stereo endpoint, or dynamic objects for "hero" sounds. Middleware vendors wrap these as DSP plug-ins. The output format (Dolby Atmos for Headphones, etc.) is abstracted from the app. — [Microsoft Learn: Spatial Sound](https://learn.microsoft.com/en-us/windows/win32/coreaudio/spatial-sound)
- Dolby says any stereo headphones, earbuds included, connected to a Windows 10 PC or Xbox "will give you the full Dolby Atmos effect" via Dolby Atmos for Headphones in Dolby Access. — [Dolby Access page](https://www.dolby.com/es/apps/dolby-access-gaming)
- **Third-party desktop players (Kodi, MPC-HC, Plex HTPC, mpv):**
  - Guides describe these only as **HDMI passthrough** players to an external Atmos receiver or soundbar. — [Headphonedust playback guide](https://headphonedust.store/pages/playback-guide)
  - mpv's WASAPI passthrough is exclusive-mode only and bypasses Spatial Sound. — [plezy issue #3044](https://github.com/edde746/plezy/issues/3044)
  - mpv's `wasapi-spatial` RFC (mpv PR #18389) sends decoded PCM as static `ISpatialAudioClient` objects but "does not preserve native Dolby Atmos or DTS:X object metadata". — [plezy issue #3044](https://github.com/edde746/plezy/issues/3044)

### Inferences
- Netflix, Edge, WMP/Movies & TV and Apple Music most plausibly use the MF/Media Engine pipeline, with the system Dolby decoder outputting objects to the SAR. That fits Microsoft's "apps that use media foundation can successfully play Dolby Atmos content" statement and the documented DRM-capable decoder. Neither Netflix nor Apple documents its internal pipeline. Apple Music's dependence on Dolby Access fits this.
- Streaming apps that bundle their own non-Dolby decode, or that downmix to PCM, would get only bed virtualization.

### Gaps
- Disney+ and Prime Video Windows apps and web: no source found confirming or denying Atmos over headphones on Windows PCs.
- Edge's MSE/PlayReady internals for E-AC-3 JOC, and whether Chrome on Windows gets Atmos: not found.
- Plex HTPC/Plex for Windows and Kodi: no evidence of object rendering to Atmos for Headphones. Only HDMI passthrough or bed decode.
- Whether Netflix/Edge works on clean 24H2+ images without the OEM DD+ decoder: not found.

## 4. Is there any known way for a third-party desktop player to send DD+ JOC to Dolby Atmos for Headphones with objects rendered?

### Takeaway
Yes, but only by **routing the compressed E-AC-3 through Media Foundation's own pipeline**: a media session or WinRT MediaPlayer with the SAR, where the system Dolby decoder emits spatial objects. Direct bitstream to the endpoint does not work, and in-app FFmpeg decode does not work because it has no JOC. This depends on the OEM DD+ decoder package being present. The only documented proof is one Nov 2026 first-hand prototype. TrueHD Atmos has no equivalent Windows headphone path in the sources found.

### Cited Findings
- Microsoft says MF apps "can successfully play Dolby Atmos content with no additional implementation." — [Microsoft Learn: Spatial Sound](https://learn.microsoft.com/en-us/windows/win32/coreaudio/spatial-sound)
- The working approach (anecdote, Nov 2026): an MF source plus `MFCreateAudioRendererActivate` partial topology, or a custom `IMFMediaSource` feeding the player's compressed packets. This produced Atmos for Headphones, with the taskbar indicator and the undocumented spatial status 3. The mpv prototype "mediafoundation" AO worked on the author's machine; its limit is E-AC-3 only. — [plezy issue #3044](https://github.com/edde746/plezy/issues/3044)
- Approaches that fail, all from the same source — [plezy issue #3044](https://github.com/edde746/plezy/issues/3044):
  - shared-mode IEC 61937, including MAT 2.0/2.1, is refused
  - exclusive passthrough bypasses the engine
  - FFmpeg has no JOC decoder
  - Cavern has one, but under a licence that "heavily discourages commercial usage"
  - `ISpatialAudioClient` static objects from decoded PCM give only the bed
- Hand-driving the decoder MFT to the SpatialObjects type with a plain `IMFSample` failed: `E_NOINTERFACE` in 2026, a crash in 2022. — [plezy issue #3044](https://github.com/edde746/plezy/issues/3044); [Microsoft Q&A 1040438](https://learn.microsoft.com/en-us/answers/questions/1040438/use-mfaudioformat-float-spatialobjects-subtype-mic)
- A Dolby Access store-listing summary suggests using a decoder that passes audio through untouched, such as LAV Filters, for local TrueHD/E-AC-3 Atmos files. This is a summary from a search snippet, and it relates to HDMI/AVR use. — [Dolby Access listing (via free-codecs mirror)](https://www.free-codecs.com/download/dolby-access.htm)
- A third-party "NativeSpatialPipe" project with an MFT module was suggested as a reference. Its author says cross-version adaptation is ongoing and usability is not guaranteed. Unverified. — [plezy issue #3044](https://github.com/edde746/plezy/issues/3044)

### Inferences
- A third-party player wanting headphone object Atmos should hand E-AC-3 access units to MF and let the topology loader pick the Dolby decoder and SAR, either through a custom `IMFMediaSource` or by opening the file with an MF source / WinRT MediaPlayer. It should fall back to its own PCM decode when no object-capable decoder exists. Check via `MFTEnumEx` and test whether the decoder offers `MFAudioFormat_Float_SpatialObjects` outputs.
- The player loses sample-level control over that audio path, since MF owns the renderer. A/V sync with the player's own video renderer has to be handled through presentation clocks.
- On machines without the OEM DD+ decoder, for example **[LOCAL]** this machine and clean Microsoft-image 24H2+ installs, there is no supported way to get JOC objects to Dolby Atmos for Headphones. Bed virtualization of decoded 5.1/7.1 PCM is the ceiling.

### Gaps
- No official Microsoft or Dolby sample for third-party players doing this.
- Whether TrueHD/MAT Atmos can reach Dolby Atmos for Headphones on Windows at all: no evidence found. MAT is refused in shared mode per the one test.
- Robustness of the MF approach across endpoint types (Bluetooth, USB, built-in speakers with "Dolby Atmos for built-in speakers"), device switching, and Windows N editions: untested per its author.
- Licensing implications of a third-party app using the OEM Dolby decoder MFT: not found.
