# MSIX spike: what a packaged Marquee actually does

On 2026-12-03 a throwaway branch built Marquee as a **self-contained MSIX** and ran it on the owner's PC, to settle the
gaps that `distribution.md` left open. The branch (`spike-msix`, local, never merged) changed only the app project:
`WindowsPackageType` MSIX, a manifest with `runFullTrust` and an app execution alias, and logo images. It declared **no file
types**, so the owner's real `.m3u` hand-off was never touched. Everything the spike installed was removed afterwards.

## Results

| Question (from `distribution.md`) | Result | How it was checked |
|---|---|---|
| Does a self-contained Windows App SDK MSIX pass the Store's checks? | **Passes locally.** Windows App Certification Kit: overall PASS, 22 of 24 tests passed; the two failures are optional string scans (WinUI 3 winmd GUIDs shared with `Windows.UI.Xaml`, and "cmd"/"reg" text inside FFmpeg, .NET and Windows App SDK DLLs) | `appcert.exe` on the signed Release package. A real Store submission is still the final word |
| Do the Store codec packages reach a packaged `MediaStreamSource`? | **Yes.** `HEVCDECODER_STORE.dll`, `DolbyDDPDecMft.dll` and `DolbyVisionPlugin.dll` loaded into the packaged process from their own packages. The owner saw the Dolby Vision logo and heard Atmos as expected | A Dolby Vision + Atmos stream from Stremio, owner at the monitor; the process's module list |
| Does the Dolby detection still work? | **Yes.** `environment: dolbyVisionInstalled=True dolbyDecoderPresent=True` | The log |
| Does auto-HDR (`DisplayConfigSetDeviceInfo`) work from a package? | **Yes, both ways.** `set enabled=True via SET_HDR_STATE` on an HDR10 title, and `switched ... back off` when the window closed | Owner-attended run |
| FFmpeg from a read-only `WindowsApps` folder | **Works.** HEVC + E-AC-3 and both Stremio streams opened and played | Unattended SDR clip, then the owner's streams |
| Single instance | **Works.** A second launch was handed to the running packaged Marquee (`activation: redirected`), which switched titles | Second launch through the alias |
| HKCU writes go to a private hive | **Confirmed.** A probe key written from inside the package never appeared in the real registry. The `.m3u` hand-off must be declared in the manifest when packaged; Marquee already skips its own registration when it has package identity (`Registration`) | `Invoke-CommandInDesktopPackage` probe |
| App data goes to a private folder | **Only for folders that don't exist yet.** A new folder under `%LOCALAPPDATA%` was redirected to `Packages\<family>\LocalCache\Local`, but writes into the existing `%LOCALAPPDATA%\Marquee` (logs, resume, first-run state) went to the **real** folder | Probe files, and where the packaged run's log landed |

## What changes in `distribution.md`'s picture

- The three "no evidence either way" gaps are closed: HDR switching, the Store codecs and FFmpeg under a read-only folder all
  work packaged.
- The "separate data and separate HDR records" trap is wrong **on a PC that already had the unpackaged Marquee**: the packaged
  copy reads and writes the same `%LOCALAPPDATA%\Marquee`, including the HDR restore record. On a PC where the MSIX comes
  first, the folder is created privately and is deleted on uninstall, as the research said.
- So the MSIX route's remaining costs are known work, not unknowns: the manifest file-type association for `.m3u` (and the
  File activation it delivers), an `.appinstaller` or the Store for updates, and an acceptance run of the packaged build.

## Not covered

- A Store submission itself, and the Store's own signing.
- The manifest `.m3u` association and a Stremio hand-off through it (left out on purpose: it would have changed the owner's
  file associations).
- Whether a packaged and an unpackaged Marquee share a single-instance key (only the packaged Debug build ran).
- Atmos objects were judged by ear on a film, not on Dolby's JOC test file.
- No official Dolby sample was used: `developer.dolby.com` no longer resolves, and Dolby's browser test kit on `ott.dolby.com`
  returned Access Denied, so the Dolby Vision check used the owner's own streams.
