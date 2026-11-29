# Dolby Digital / Dolby Digital Plus (AC-3 / E-AC-3) decoding in Windows Media Foundation: history and current state (late 2026)

Note on evidence labels: items tagged **[Local observation]** come from read-only inspection of the user's own PC (Windows 11 Home Single Language, EditionID `CoreSingleLanguage`, DisplayVersion 26H2, build 26300.9974, inspected 2026-11-29). There is no URL for them. The registry paths, file names and versions are given so the writer can quote them exactly.

## Q1. Which Windows versions shipped a Dolby Digital (Plus) decoder MFT, and when was it removed or made OEM-only?

### Takeaway
Windows shipped an inbox "Microsoft Dolby Digital Plus Decoder MFT" (CLSID_CMSDDPlusDecMFT, {177C0AFE-900B-48d4-9E4C-57ADD250B3D4}) from Windows 8 through Windows 11 23H2. Starting with Windows 11 version 24H2 (build 26100), clean installs from Microsoft media no longer include it. Upgrades from older versions and OEM factory images keep it. On 24H2+ the OS ships only a redirect stub for that CLSID, plus the IEC-61937 passthrough "converter" MFTs in mfaudiocnv.dll. A real decoder is present only if an OEM- or Store-delivered package supplies it. That matches the user's 26300 PC.

### Cited Findings
- Microsoft Learn describes the "Dolby audio decoder" as an MFT that decodes Dolby Digital (AC-3) and Dolby Digital Plus (E-AC-3). Details from the page:
  - The CLSID is `CLSID_CMSDDPlusDecMFT` (wmcodecdsp.h).
  - Minimum supported client is Windows 8 (desktop and UWP).
  - The DLL listed is `Msauddecmft.dll`.
  - The page notes that for versions of Windows prior to Windows 8, Microsoft's Dolby Digital implementation was restricted under Dolby's licensing terms to Microsoft applications.
  - The decoder is registered with `MFT_ENUM_FLAG_FIELDOFUSE`, meaning it must be unlocked before use.
  - The page was last updated 2023-08-18, ms.date 2018-05-31, and does not mention 24H2. — [Microsoft Learn: Dolby Audio Decoder](https://learn.microsoft.com/en-us/windows/win32/medfound/dolby-audio-decoder)
- Microsoft Support states, in its "A note on AC-3 ('Dolby Digital')" section: "On versions of Windows prior to Windows 11, version 24H2, the AC-3 codec is included." and "Beginning with Windows 11, version 24H2, the AC-3 codec is no longer included with Windows." It adds that "many device manufacturers will pre-install an AC-3 codec", and that if you upgrade to 24H2 from an earlier version, "the AC-3 codec will be retained." The page does not mention Dolby Digital Plus or E-AC-3. — [Microsoft Support: Codecs in Media Player / Troubleshoot Windows Media Player Errors](https://support.microsoft.com/en-us/windows/codecs-in-media-player-d5c2cdcd-83a2-4805-abb0-c6888138e456)
- Windows Latest spotted that support document and reported it on 29 May 2024, during the 24H2 pre-release period. It was then widely re-reported, by Neowin, gHacks, Windows Report and PCGH. — [Windows Latest, 29 May 2024](https://windowslatest.com/2024/05/29/microsoft-confirms-windows-11-24h2-ditches-ac-3-codec-dolby-digital); [Neowin](https://www.neowin.net/news/microsoft-removes-ac-3-dolby-digital-codec-from-windows-11-24h2/); [gHacks](https://www.ghacks.net/2024/05/29/microsoft-drops-ac-3-dolby-digital-codec-support-in-windows-11-version-24h2/). The Neowin and gHacks pages returned 403 and were not read in full.
- The Dell KB 000239726, "Dolby Digital Plus Codec Availability in Various Windows 11 Operating System Images" (last modified 23 Oct 2026), applies to "Windows 11 24H2 and later":
  - The DD+ codec is present on Dell factory-shipped 24H2.
  - It is retained when a Dell-installed 23H2 or earlier is upgraded to 24H2.
  - It is present after SupportAssist OS Recovery or Dell OS Recovery Image reinstalls.
  - It is absent on 24H2 installed from a Microsoft OS image, and on a "Windows 11 24H2 Enterprise edition image".
  - Stated cause: "Dolby Laboratories limits the DD+ codec to OEM Windows 11 images". Dell says "Dolby Laboratories does not offer the codec as a separate download".
  - Without the codec, "DD+ content can still be played at a lower quality level". — [Dell KB 000239726](https://www.dell.com/support/kbdoc/en-bd/000239726/dolby-digital-plus-codec-availability-in-various-windows-11-operating-system-images)
- The ASUS FAQ (updated 2025-10-31) covers Dolby Digital (AC-3) and Dolby Digital Plus (E-AC-3), citing Microsoft:
  - Windows versions before 24H2 include Dolby audio decoders, and from 24H2 they "will no longer be pre-installed".
  - Upgrades retain them.
  - ASUS factory images include them via ASUS audio drivers.
  - On non-factory installs, after the model's ASUS audio driver is installed, "the system will automatically download and install the Dolby audio decoders from the Microsoft Store." — [ASUS FAQ 1053935](https://www.asus.com/support/faq/1053935/)
- MSI also published an FAQ titled "AC-3 codec (Dolby Digital) support on MSI laptops". It returned 403 and its content was not read. — [MSI FAQ 10984](https://www.msi.com/faq/faq-10984)
- **[Local observation]** CLSID `HKCR\CLSID\{177C0AFE-900B-48d4-9E4C-57ADD250B3D4}`:
  - It still exists, with default value "Microsoft Dolby Digital Plus Decoder MFT".
  - Its `InprocServer32` is `C:\Windows\System32\DolbyDecMFT_redirect.dll`, and the WOW64 entry is `C:\Windows\SysWOW64\DolbyDecMFT_redirect.dll`.
  - The DLL is version 10.0.26100.4202, 67,608 bytes for x64, with FileDescription "Media Foundation Dolby Digital Atmos Decoders" and OriginalFilename `DolbyAtmosDecMFT.dll`.
  - Readable strings in it include `CDDPlusDecTransformClassFactory`, `OnGetDDPlusDecoderActivate`, `Microsoft.Windows.MediaFoundation.DDPlusDecRedirect` and `DolbyAtmosDecMFT_redirect.pdb`.
  - There is no `DolbyDecMFT.dll` or `DolbyAtmosDecMFT.dll` in System32 or SysWOW64.
- **[Local observation]** That CLSID is **not** registered as an MFT:
  - `HKLM\SOFTWARE\Classes\MediaFoundation\Transforms\177c0afe-...` is absent.
  - It is not listed under the audio-decoder category `Transforms\Categories\9ea73fb4-ef7a-4559-8d5d-719d8f0426c7`.
  - That category contains only the following Dolby entries: "Dolby AC-3 and E-AC-3 IEC-61937 converter MFT" {A7E6022F-F78F-4AA9-A49A-567A60332635} and "Dolby TrueHD IEC-61937 converter MFT" {cf5eeedf-0e92-4b3b-a161-bd0ffe545e4b}. The DTS IEC-61937 converter is also listed.
  - That explains why `MFTEnumEx` for E-AC-3 returns no decoder on this PC.
- **[Local observation]** `msauddecmft.dll` (10.0.26100.9818) still exists. Strings show it no longer carries any Dolby decoder references. It still hosts the AAC, MP3, FLAC and other decoders listed in the category.
- **[Local observation]** CBS packages `Multimedia-RestrictedCodecsDolby-Package~...~10.0.26100.4202` and its WOW64 counterpart are in state 112 (Installed). WinSxS holds `amd64_microsoft-windows-dolbydecmft-redirect_..._10.0.26100.4202` and wow64 redirect components. In other words, the "restricted codecs Dolby" servicing package that once carried the decoder now delivers only the redirect stub.
- A third-party tool (AnWave, by GitHub user SimonMacer, posted 21 Sep 2024) offers a "Bringing back Dolby AC-3" Features-on-Demand install for 24H2. It also says playing Dolby Digital in Media Player (Microsoft.ZuneMusic) requires "Microsoft Dolby Audio Extensions". This is community tooling, not Microsoft guidance. — [AnWave Discussion #14](https://github.com/SimonMacer/AnWave/discussions/14)

### Inferences
- The inbox MFT, CLSID_CMSDDPlusDecMFT, decoded both AC-3 and E-AC-3. Microsoft's public statement names only "AC-3", but in practice both disappeared together on clean 24H2 installs. That conclusion rests on the single-CLSID design, Dell's DD+ KB and the local registry state. Microsoft did not say so explicitly.
- 24H2+ appears to work like this: the OS keeps a COM redirect stub at the old CLSID, and that stub forwards activation (`OnGetDDPlusDecoderActivate`) to a decoder supplied by an allow-listed package (see Q3). With no such package, there is no decoder, which matches the user's PC. This is inferred from strings and has not been tested. The test would be `CoCreateInstance(CLSID_CMSDDPlusDecMFT)` on a PC with and without the package.
- The 26100.4202 version on the redirect DLL suggests the stub was updated by a 24H2-era cumulative update, roughly mid-2025, but no release note confirms that.
- The "Windows 10 1607/1709" premise in the question has no support from what I found. Every source dates the change to Windows 11 24H2. Windows 10 retained the decoder, and the Learn page describes 7.1 decode as a Windows 10 behaviour.

### Gaps
- I found no Microsoft "features removed or deprecated" entry or release-health note for the Dolby decoder. The only Microsoft statement found is the support page.
- I could not identify the first Insider build (Canary/Dev 26xxx) that lacked the decoder.
- I found no information on N/KN editions for 24H2 or for Windows 10. The only edition-specific fact is that, per Dell, Enterprise images lack DD+.
- gHacks reportedly later wrote that apps relying on Windows "should now support AC-3 again". I could not verify this because of the 403, and it conflicts with Dell (Oct 2026), ASUS (Oct 2025) and the local state.
- The exact Features-on-Demand capability name, if any, that restores the decoder was not found. AnWave's FoD and Neowin's "optional features" guide were not readable (Neowin returned 403).

## Q2. What reasons were given, and what user-visible breakage is documented?

### Takeaway
Microsoft gave no reason. The only explicit cause in any vendor document is Dell's statement that Dolby Laboratories limits the DD+ codec to OEM Windows 11 images. That points to Dolby licensing that is now carried per device by OEMs rather than by Microsoft in the base OS. The breakage is well documented: no audio or "format not supported" errors in Media Player, Films & TV, Plex for Windows and Premiere Pro on clean 24H2 installs.

### Cited Findings
- The Microsoft Support page states the removal with no rationale. — [Microsoft Support](https://support.microsoft.com/en-us/windows/codecs-in-media-player-d5c2cdcd-83a2-4805-abb0-c6888138e456)
- Windows Latest suggested that AC-3 is a 1990s codec being phased out by streaming services. That is the outlet's own speculation, not Microsoft's. The outlet also reported that OEMs can still pre-install the codec. — [Windows Latest](https://windowslatest.com/2024/05/29/microsoft-confirms-windows-11-24h2-ditches-ac-3-codec-dolby-digital)
- Dell: "Dolby Laboratories limits the DD+ codec to OEM Windows 11 images." — [Dell KB 000239726](https://www.dell.com/support/kbdoc/en-bd/000239726/dolby-digital-plus-codec-availability-in-various-windows-11-operating-system-images)
- Dolby's Windows Licensing Program agreement is relevant background, but its wording is known only from a search-result snippet; the page itself was not fetched.
  - Per that snippet, the agreement defines software including a "Dolby Digital Plus Consumer Decoder" as included in Windows, "licensed for installation on PCs sold by the licensee".
  - The Dolby FAQ snippet mentions a "Dolby Basic for Windows" licence as the minimum for PCs and tablets sold by Microsoft-licensed OEMs.
  - Sources: [Dolby Windows Licensing Program agreement](https://professional.dolby.com/licensing/windows-agreement/); [Dolby Windows licensing FAQ](https://professional.dolby.com/licensing/windows/faq). The FAQ page body did not render when fetched.
- Learn notes that before Windows 8 the Dolby implementation was licensed for Microsoft applications only. This is historical evidence that licence terms have always shaped availability. — [Microsoft Learn](https://learn.microsoft.com/en-us/windows/win32/medfound/dolby-audio-decoder)
- Breakage reports:
  - Plex forum threads document fresh 24H2 installs with no AC-3/E-AC-3 audio, while upgraded machines are unaffected. — [Plex: "Dolby Digital (AC-3) No Longer Supported by Default in Windows 11 Version 24H2"](https://forums.plex.tv/t/dolby-digital-ac-3-no-longer-supported-by-default-in-windows-11-version-24h2/904976); [Plex: "[BUG] Problem with (E-)AC3 Codec and Windows update 24H2"](https://forums.plex.tv/t/bug-problem-with-e-ac3-codec-and-windows-update-24h2/881124?page=3); [Plex: "EAC3 audio not working in Windows 11 (fix provided)"](https://forums.plex.tv/t/eac3-audio-not-working-in-windows-11-fix-provided/918132/2)
  - Adobe community users report that Premiere Pro lost AC-3 import and playback on 24H2. Some say installing the Store "Dolby Digital Plus decoder for PC OEMs" restored audio in Premiere Pro and Windows Media Player. — [Adobe community thread](https://community.adobe.com/t5/premiere-pro-discussions/no-ac3-codec-in-windows-11-24h2-solution-is-needed/m-p/14655177)
  - A Microsoft Q&A thread on missing S/PDIF output on Windows 11 links the symptom to the AC-3 removal. — [Microsoft Q&A](https://learn.microsoft.com/en-us/answers/questions/5653937/no-spdif-sound-output-option-possible-since-i-use?page=1)

### Inferences
- The pattern fits a licensing move from "Microsoft licenses Dolby for every Windows copy" to "OEM licenses Dolby per shipped device, delivered as an OEM image component or Store package". The evidence is Dell's statement, the ASUS behaviour of installing the decoder from the Store after the OEM driver is installed, and the Store listing titled "for PC OEMs". Neither Microsoft nor Dolby has publicly stated this.

### Gaps
- No Dolby press statement and no Microsoft blog post explaining the change was found.
- None of the major outlets the brief suggested (The Verge, Ars, Thurrott, Windows Central) turned up in searches. Coverage came from Windows Latest, Neowin, gHacks, Windows Report and PCGH.

## Q3. Is there a Microsoft Store codec extension for Dolby audio? Who can install it, does it register a system-wide MFT usable by third-party apps, and does it decode JOC?

### Takeaway
Two packages exist, and Windows' own `mfplat.dll` names both:
- `DolbyLaboratories.DolbyDigitalPlusDecoderOEM_rz1tebttyb220`, a Dolby-published Store item titled "Dolby Digital Plus decoder for PC OEMs" (Store ID 9NVJQJBDKN97).
- `Microsoft.DolbyAudioExtensions_8wekyb3d8bbwe`, a Microsoft-published package. Its public Store availability is unverified.

The OEM package's MFT, "Dolby Digital Plus Decoder MFT", has been shown working from an unpackaged Win32 process through a Media Foundation Media Session, and it exposes spatial-object (Atmos/JOC) output. The old inbox decoder decoded only the core (independent substream 0) and never handled JOC objects.

### Cited Findings
- Store listing 9NVJQJBDKN97: the page title says "Dolby Digital Plus decoder for PC OEMs", a free download. Publisher, description and dates did not render. — [Microsoft Store 9NVJQJBDKN97](https://apps.microsoft.com/detail/9nvjqjbdkn97)
- Third-party mirror listings give these details. They are not authoritative.
  - The OEM decoder's package name is `DolbyLaboratories.DolbyDigitalPlusDecoderOEM`, version 1.2.591.0 (1.2.588.0 earlier). — [free-codecs: Dolby Digital Plus Decoder for PC OEMs](https://www.free-codecs.com/download/dolby-digital-plus-decoder-for-pc-oems.htm)
  - "Dolby Audio Extensions" is `Microsoft_DolbyAudioExtensions_1.0.61521.0_x64__8wekyb3d8bbwe.appx`, described as Microsoft's free decoder for AC-3, E-AC-3 and "the Atmos layer". The mirror says it installs on Windows 10 1809 (17763)+ via App Installer or Add-AppxPackage and registers with Media Foundation. It reportedly helps Media Player, Films & TV, Photos, Edge and Store apps, but not players with their own decoders (VLC, MPC-HC, Kodi). No official Store URL was given. — [free-codecs: Dolby Audio Extensions](https://www.free-codecs.com/download/dolby-audio-extensions.htm)
- **[Local observation]** `C:\Windows\System32\mfplat.dll` (26100-series) embeds a list of package family names alongside other codec-extension PFNs, such as `Microsoft.HEVCVideoExtension_8wekyb3d8bbwe`, `Microsoft.AV1EncoderVideoExtension_8wekyb3d8bbwe`, `Microsoft.MPEG2VideoExtension_8wekyb3d8bbwe` and `DolbyLaboratories.DolbyVisionHDR_rz1tebttyb220`. The list includes:
  - `Microsoft.DolbyAudioExtensions_8wekyb3d8bbwe`
  - `DolbyLaboratories.DolbyDigitalPlusDecoderOEM_rz1tebttyb220`

  This is first-party evidence that Media Foundation knows both Dolby audio packages by name. It is consistent with the packaged-codec allow-list mechanism that makes Store codec extensions visible to all apps.
- **[Local observation]** On the user's PC the only Dolby packages for the current user are `DolbyLaboratories.DolbyAccess` 3.27.12250.0 and `DolbyLaboratories.DolbyVisionAccess` 2.20503.802.0. Neither decoder package is present for this user. The `-AllUsers` query was access-denied.
- The plezy GitHub issue #3044 (author TheMasterDingo, 11–12 Nov 2026) tested Windows 11 26H2 build 26300.9818 with Dolby Access 3.27.12250.0 and a USB DAC using Dolby Atmos for Headphones. — [plezy issue #3044](https://github.com/edde746/plezy/issues/3044)
  - On that machine `DolbyLaboratories.DolbyDigitalPlusDecoderOEM` 1.2.591.0 was installed, and `MFTEnumEx` returned "Dolby Digital Plus Decoder MFT" for the DD+ subtype. The author did not know how widely it is preinstalled.
  - With E-AC-3 5.1/48 kHz input, the decoder offers IEC 61937, PCM, and two `MFAudioFormat_Float_SpatialObjects` output types. It reports `MF_MT_SPATIAL_AUDIO_MAX_DYNAMIC_OBJECTS` = 16 and `MF_MT_SPATIAL_AUDIO_MAX_METADATA_ITEMS` = 19.
  - Driving the MFT directly with `ProcessOutput` on the spatial type and a plain `IMFSample` failed with `E_NOINTERFACE`. The author suspects it needs an `IMFSpatialAudioSample` allocated inside mfcore.
  - A Media Session topology in an ordinary (unpackaged) Win32 process produced real Atmos rendering.
  - The Streaming Audio Renderer accepted the spatial and PCM types, but rejected the IEC 61937 types with `MF_E_INVALIDMEDIATYPE`.
  - This is a single author on a single device; Windows N, HDMI and speaker Atmos were not tested.
- The legacy inbox decoder's documented limits: it "decodes up to 5.1 channels" for DD+, or 7.1 without downmix on Windows 10. It decodes only independent substream 0 and "skips all dependent substreams", and output is PCM/float (stereo/5.1/7.1) or IEC-61937 packing. There are no object outputs, so no JOC. — [Microsoft Learn](https://learn.microsoft.com/en-us/windows/win32/medfound/dolby-audio-decoder)
- ASUS says the decoder is fetched automatically from the Store once the ASUS audio driver is installed. That implies the decoder is delivered alongside the driver on OEM hardware, rather than being something users find through Store search. — [ASUS FAQ](https://www.asus.com/support/faq/1053935/)
- Adobe and Plex forum users report installing "Dolby Digital Plus decoder for PC OEMs" themselves and regaining audio. This is forum-grade evidence, and it does not say whether those were OEM PCs. — [Adobe community](https://community.adobe.com/t5/premiere-pro-discussions/no-ac3-codec-in-windows-11-24h2-solution-is-needed/m-p/14655177); [Plex forum](https://forums.plex.tv/t/eac3-audio-not-working-in-windows-11-fix-provided/918132/2)
- **[Local observation]** `mfaudiocnv.dll` (10.0.26100.9818), which hosts the IEC-61937 converter MFTs, contains these strings:
  - `BasicDolbyDecoderConverter::Init/AddBytes/ProcessTimeSlice`
  - `DolbyAtmosUDCContext::Setup/FeedInput/ProcessAudioFrame/ProcessOutput`
  - `MF_MT_SUBTYPE = MEDIASUBTYPE_DOLBY_DDPLUS`
  - the trace provider `Microsoft.Windows.MediaFoundation.DolbyAtmosDecoder`

  Packing E-AC-3 into IEC 61937 needs frame parsing anyway, so these strings do **not** show that mfaudiocnv decodes to PCM. The registered MFTs present themselves as converters only.

### Inferences
- A third-party app, packaged or unpackaged, can probably use the Dolby decoder through normal Media Foundation enumeration only when one of the two allow-listed packages is installed on the machine. When one is, the plezy evidence shows the MFT is reachable from Win32 and yields JOC objects as spatial audio through the MF pipeline (Media Session or the Streaming Audio Renderer). Using the MFT standalone in a custom pipeline appears to need MF-internal spatial sample types, per the `E_NOINTERFACE` result.
- An app cannot legally bundle or redistribute the package. It must rely on it being preinstalled by an OEM or obtained by the user. On the user's PC (no decoder package), the only options are IEC-61937 passthrough via the converter MFTs, which needs an exclusive-mode endpoint for non-PCM output, or a separately licensed or third-party decoder such as FFmpeg for the 5.1 core. FFmpeg has no JOC decoder, per the plezy issue.

### Gaps
- I could not see whether the Store blocks installation of 9NVJQJBDKN97 on non-OEM hardware, for example through a hardware or driver-targeted listing, or whether it simply doesn't appear in search. The page body did not render.
- I found no official Store listing or Microsoft documentation for `Microsoft.DolbyAudioExtensions`. Its existence is corroborated only by mfplat.dll strings and third-party mirrors. Its JOC support ("Atmos layer") is claimed only by a mirror site.
- It is unverified whether installing either package makes the stub CLSID {177C0AFE-...} activatable, or whether the package registers its own CLSID instead. The plezy author did not give the CLSID.

## Q4. How do Microsoft's own apps (Media Player, Movies & TV) handle E-AC-3 today on PCs without the OEM decoder?

### Takeaway
On clean 24H2+ installs without a Dolby decoder package, the inbox Media Player and Films & TV rely on Media Foundation and have no Dolby decoder to use. Users report silent video or "format not supported" errors (e.g. 0xc00d5212) for AC-3/E-AC-3 tracks, with the possible exception of IEC passthrough to a receiver. With the package installed, Media Player plays DD+ and reaches Atmos rendering.

### Cited Findings
- Microsoft says files encoded with AC-3 can still be played only when an OEM pre-installed the codec or the PC was upgraded. The implication is that they cannot be played on a clean 24H2 install. — [Microsoft Support](https://support.microsoft.com/en-us/windows/codecs-in-media-player-d5c2cdcd-83a2-4805-abb0-c6888138e456)
- A third-party guide lists Media Player, Films & TV, Photos, Plex for Windows and legacy Windows Media Player as affected on clean 24H2. — [free-codecs: AC3 no sound guide](https://www.free-codecs.com/guides/how-to-fix-no-audio-issues-with-ac3-files.htm); [free-codecs: 0xc00d5212 guide](https://www.free-codecs.com/guides/0xc00d5212-encoded-in-a-format-that-s-not-supported-the-free-fix-for-windows.htm)
- AnWave says Media Player (Microsoft.ZuneMusic) requires "Microsoft Dolby Audio Extensions" to play Dolby Digital on 24H2. — [AnWave Discussion #14](https://github.com/SimonMacer/AnWave/discussions/14)
- Dell says DD+ content plays "at a lower quality level" with an error when the codec is absent. Dell does not explain the mechanism; it may mean falling back to another audio track or stream. — [Dell KB 000239726](https://www.dell.com/support/kbdoc/en-bd/000239726/dolby-digital-plus-codec-availability-in-various-windows-11-operating-system-images)
- On a PC that does have the OEM decoder package, Windows Media Player reaches spatial status 3 (Atmos rendering active) with Atmos content. — [plezy issue #3044](https://github.com/edde746/plezy/issues/3044)

### Inferences
- Microsoft's apps have no private Dolby decoder: they use the same MF path as third-party apps. So on the user's PC (no decoder package), Media Player should also fail to decode E-AC-3 to PCM. This could be verified by playing an E-AC-3 MKV/MP4 in Media Player on that PC.

### Gaps
- I found no first-party (Microsoft) description of Media Player or Films & TV behaviour with E-AC-3 on clean 24H2. The exact error code shown for E-AC-3 versus AC-3 was not confirmed from a primary source.
- Whether Media Player automatically uses passthrough via the IEC-61937 converter MFT to an HDMI or S/PDIF receiver when no decoder is present was not documented in any source found.
