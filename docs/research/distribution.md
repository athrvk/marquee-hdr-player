# Sign everything, ship Inno, Store later

For M5, ship two things from GitHub Actions: **a portable zip and a per-user Inno Setup installer**, with every one of the app's unsigned PE files (the FFmpeg DLLs included) signed by a certificate in your own name. Don't switch Marquee to MSIX now: it would give Marquee a package identity it has no use for, and in exchange it would quietly move the logs and the HDR-restore record into a private folder that gets deleted on uninstall, and (by my reading of the documented virtualization rules) hide the HKCU `.m3u` registration from Windows, which silently breaks the Stremio hand-off. Signing is the real decision, and India narrows it a lot. Microsoft's cheap Artifact Signing service **excludes India, for individuals and for organisations**, Smart App Control on Windows 11 blocks unsigned files with no per-app override, and the build output currently has **11 unsigned PE files**, 8 of them third-party (the FFmpeg DLLs and FFmpeg.AutoGen). The certificate you pick for M5 also decides which Microsoft Store route opens later. **Your own certificate** (Certum's open-source certificate, or a commercial IV/OV one) can sign everything, which keeps the cheap **EXE route** open: you submit the same signed installer, with no code changes. **SignPath Foundation's free signing** can't sign prebuilt FFmpeg, which pushes you to the **MSIX route**, where Microsoft signs the whole package for free but you take on the MSIX migration and a full re-run of the DV, Atmos and HDR acceptance checks. Store registration is free for individuals, and on either route the Store will want a privacy policy, a "needs Stremio" disclosure, and an explicit user opt-in before auto-HDR changes the Windows HDR setting.

> **How to read this report.** Each claim above is sourced or labelled in its own section below. A sentence with a source link is a verified fact from that source, as of 2026-12-01. A sentence marked *(inference)* is my reasoning from those facts. A sentence marked *(gap)* is something nobody has checked yet. "Observed" means a check run on this machine.

## MSIX is a sealed, named box that Windows installs for you

MSIX is Windows' own package format and installer. Its whole point is to give an app a **package identity**, a name Windows knows it by, and identity is what unlocks features like push notifications, share targets, background tasks, manifest-declared file and protocol associations, and the Windows AI APIs ([Packaging overview](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/packaging/)). Marquee uses none of those. Today Marquee is **unpackaged**: an exe in a folder. Microsoft's docs say unpackaged apps "remain fully unrestricted in terms of API surface, file system access, registry access, elevation, and process model" ([Packaging overview](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/packaging/)).

Install an MSIX and Windows puts it, per user, under `C:\Program Files\WindowsApps\`. The files are **read-only and tamper-locked**: Windows refuses to launch the app if they're modified ([Behind the scenes](https://learn.microsoft.com/en-us/windows/msix/desktop/desktop-to-uwp-behind-the-scenes)). A WinUI 3 app packaged this way still runs with **full trust** (medium integrity, no AppContainer sandbox) ([Behind the scenes](https://learn.microsoft.com/en-us/windows/msix/desktop/desktop-to-uwp-behind-the-scenes)). But full trust doesn't mean unvirtualized, and that's the surprise. **New files** an MSIX app creates under `%LOCALAPPDATA%` or `%APPDATA%` go to a private per-package folder: the app sees them merged into the real AppData, other processes don't, and they're deleted on uninstall. **Every HKCU write** goes to a private hive that only the app can see ([Flexible virtualization](https://learn.microsoft.com/en-us/windows/msix/desktop/flexible-virtualization); [Behind the scenes](https://learn.microsoft.com/en-us/windows/msix/desktop/desktop-to-uwp-behind-the-scenes)).

File associations move out of the registry and into a manifest declaration (`uap:FileTypeAssociation`). Either way, Windows still won't let an app make itself the default: the user picks it in Settings ([Packaging extensions](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/desktop-to-uwp-extensions); [Default apps platform](https://learn.microsoft.com/en-us/windows/apps/develop/windows-integration/default-apps-platform)).

There's one more catch. An MSIX installed outside the Store must be signed by a certificate that **chains to a root the PC already trusts**, otherwise install fails ([Sign an MSIX package](https://learn.microsoft.com/en-us/windows/msix/package/signing-package-overview)). A self-signed certificate works only after it's imported into the machine's Trusted People store, which is fine for your own PC and useless for the public ([Grant identity](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/grant-identity-to-nonpackaged-apps)). There's also a half-way model, "packaging with external location", that gives identity while you keep your own installer. Marquee doesn't need identity, so skip it.

## Switching to MSIX would quietly move or break four things Marquee depends on

Here is what would actually change, mapped onto Marquee as it's specced in `docs/design/playback-design.md`.

```mermaid
flowchart LR
  subgraph U["Unpackaged today: zip or Inno"]
    U1["Marquee.exe + FFmpeg DLLs<br/>in a folder you can write to"]
    U2["%LOCALAPPDATA%\Marquee\<br/>logs, resume, HDR restore record"]
    U3["HKCU\Software\Classes<br/>Marquee.m3u ProgID, visible to Explorer"]
  end
  subgraph M["MSIX packaged"]
    M1["Program Files\WindowsApps\...<br/>read-only, tamper-locked"]
    M2["%LOCALAPPDATA%\Packages\PFN\LocalCache\Local\Marquee\<br/>private to the app, deleted on uninstall"]
    M3["Private per-package HKCU hive<br/>Explorer never sees it"]
    M4["Manifest uap:FileTypeAssociation<br/>.m3u and .m3u8"]
  end
  U1 -.-> M1
  U2 -.-> M2
  U3 -.-> M3
  M3 -.->|"must be replaced by"| M4
```

**The Stremio hand-off is the one that bites silently.** Marquee's first-run registration writes the ProgID, `OpenWithProgids`, `Capabilities` and `RegisteredApplications` under HKCU (per the design doc). Under MSIX those writes still *succeed*, but they land in the private hive ([Flexible virtualization](https://learn.microsoft.com/en-us/windows/msix/desktop/flexible-virtualization)). So when Stremio runs `cmd /C start playlist.m3u`, Windows never finds Marquee *(inference from the documented virtualization rules)*.

```mermaid
flowchart TD
  S["Stremio runs: cmd /C start playlist.m3u"] --> W{"How did Marquee register .m3u?"}
  W -->|"Unpackaged, HKCU keys"| A["Windows finds the Marquee.m3u ProgID"]
  A --> A2["Marquee starts, typically as a Launch activation<br/>with the path in argv, possibly as File"]
  W -->|"MSIX, same HKCU code"| X["Keys went to the private hive"]
  X --> X2["Windows can't see them:<br/>the hand-off silently fails"]
  W -->|"MSIX, manifest FTA"| F["uap:FileTypeAssociation"]
  F --> F2["Marquee starts as a File activation<br/>IFileActivatedEventArgs.Files"]
```

The full change list, with what's sourced and what's inferred:

| Area | What changes under MSIX | Basis |
|---|---|---|
| Project | Drop `WindowsPackageType=None`, add `Package.appxmanifest` with `runFullTrust`, build with `GenerateAppxPackageOnBuild`. Self-contained Windows App SDK is **supported inside MSIX**, with no framework dependency and no bootstrapper | Verified: [Self-contained guide](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps), [CI for WinUI](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/ci-for-winui3) |
| `.m3u` association | HKCU self-registration has to be skipped when packaged and replaced by a manifest FTA. `rescap3:MigrationProgIds` can inherit the unpackaged ProgID | Verified mechanism ([Packaging extensions](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/desktop-to-uwp-extensions)); the breakage is inference |
| Single instance | `AppInstance.FindOrRegisterForKey` / `RedirectActivationToAsync` work packaged and unpackaged. The payload changes: packaged FTA opens arrive as `ExtendedActivationKind.File`, CLI launches as `Launch` | Verified: [Rich activation](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/applifecycle/applifecycle-rich-activation), [Single instance](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/applifecycle/applifecycle-single-instance). Whether the path also appears in argv when packaged is a *gap* |
| Logs | Land in `Packages\PFN\LocalCache\Local\Marquee\logs`, invisible to the `run-marquee` skill, and wiped on uninstall | Verified pattern ([WindowsAppSDK #2407](https://github.com/microsoft/WindowsAppSDK/discussions/2407), via a search summary); the effect on Marquee is inference |
| HDR restore record | The same packaged app still finds it after a crash, because reads check the private copy first. But if the user **uninstalls after a crash left HDR on**, the record is deleted and nothing ever restores HDR | Inference from [Flexible virtualization](https://learn.microsoft.com/en-us/windows/msix/desktop/flexible-virtualization) |
| Opt-out | `unvirtualizedResources` with `ExcludedDirectories` can unvirtualize `%LOCALAPPDATA%\Marquee` on Windows 11, but it's a restricted capability the docs describe as meant for certain games | Verified: [Flexible virtualization](https://learn.microsoft.com/en-us/windows/msix/desktop/flexible-virtualization), [desktop6 doc](https://learn.microsoft.com/en-us/uwp/schemas/appxpackage/uapmanifestschema/element-desktop6-filesystemwritevirtualization) |
| FFmpeg DLLs | Loading from the package folder works. Writing anything next to the exe fails | Verified: [Packaging extensions](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/desktop-to-uwp-extensions), [Behind the scenes](https://learn.microsoft.com/en-us/windows/msix/desktop/desktop-to-uwp-behind-the-scenes) |
| Updates | A bare `.msix` on GitHub doesn't auto-update. You need an `.appinstaller` file at a stable URL. The `ms-appinstaller:` link protocol has been off by default since Dec 2023 | Verified: [App Installer overview](https://learn.microsoft.com/en-us/windows/msix/app-installer/app-installer-file-overview), [MSRC](https://msrc.microsoft.com/blog/2023/12/microsoft-addresses-app-installer-abuse/) |

> **Update (2026-12-03):** a spike on the owner's PC closed these gaps and corrected the app-data claims below; see `msix-spike.md`.

Three things have **no evidence either way** *(gap)*: Win32 `DisplayConfigSetDeviceInfo` HDR toggling from an MSIX process, Media Foundation picking up the Store's HEVC, Dolby Vision and Dolby DD+ codec packages for a packaged WinUI 3 `MediaStreamSource`, and FFmpeg.AutoGen's setup under a read-only install folder. Full trust should mean the same Win32 surface *(inference)*, but "should" isn't proof. Before any MSIX build ships, it needs the owner acceptance run (DV logo, Atmos objects, auto-HDR on/off/crash-restore, overlays, seek, stall), installed from a sideloaded MSIX signed with a self-signed certificate that's trusted on your own machine only.

One more trap: an MSIX copy and an unpackaged copy on the same PC keep **separate data and separate HDR records**, and probably separate single-instance keys. Microsoft's docs call for an explicit migration plan when MSIX and MSI/EXE installs sit side by side ([Packaging overview](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/packaging/)). Tell users to install one or the other *(inference)*.

## The installer is mostly plumbing, because Marquee registers itself

The research notes compared installers on whether they can write the `.m3u` keys. Marquee's design makes that mostly moot: the **app** writes them on first run, per user, under HKCU. So the installer's real jobs are smaller. It has to give the app a **stable exe path** for the ProgID's open command, **clean up** on uninstall (including the HKCU keys the app wrote), **not wipe a pending HDR restore record** on the way out, and install silently so winget and the Store can use it.

| Option (late 2026) | Per-user, no UAC | Fit for Marquee's jobs | Auto-update | CI on GitHub Actions | Cost and licence | Verdict |
|---|---|---|---|---|---|---|
| **Inno Setup** 6.7.x / 7.1.1 | Yes: `PrivilegesRequired=lowest`; HKA maps to HKCU ([docs](https://jrsoftware.org/ishelp/topic_setup_privilegesrequired.htm), [admin mode](https://jrsoftware.org/ishelp/topic_admininstallmode.htm)) | Stable path. Uninstaller can delete the app's HKCU keys (`uninsdeletekey`, inference) or run `Marquee.exe --unregister` | None built in | **6.7.1 is preinstalled on `windows-2025`**, so you just call `ISCC.exe` ([runner image](https://github.com/actions/runner-images/blob/main/images/windows/Windows2025-Readme.md)) | Permissive licence; the download page asks commercial users to buy a licence or donate ([licence](https://jrsoftware.org/files/is/license.txt), [download](https://jrsoftware.org/isdl.php)) | **Best for M5** |
| **Velopack** | Yes: installs to `%LocalAppData%\{packId}` ([docs](https://docs.velopack.io/packaging/installer)) | Point the ProgID at the root stub exe, not `current\` (inference). Register and unregister in `--veloapp-install` / `--veloapp-uninstall` hooks, which have a 30 s limit ([hooks](https://docs.velopack.io/integrating/hooks)) | **Yes, with deltas from GitHub Releases**; one `vpk pack` also emits the portable zip ([overview](https://docs.velopack.io/packaging/overview)) | `dotnet tool install vpk` | Free | **Best once auto-update is wanted** |
| **WiX v6/v7 (MSI)** | Yes: `Scope="perUser"` ([schema](https://docs.firegiant.com/wix/schema/wxs/packagescopetype/)) | Cleanest uninstall: MSI removes the registry its components own | None | Runner has only WiX 3.14; v7 builds need `-acceptEula wix7` ([OSMF](https://docs.firegiant.com/wix/osmf/)) | MS-RL; maintenance fee only for orgs over $10k revenue | Too much work: harvesting about 280 files |
| **NSIS 3.11** | Yes: `RequestExecutionLevel user` ([MultiUser](https://nsis.sourceforge.io/Docs/MultiUser/Readme.html)) | Everything is hand-scripted | None | **Not on the runner** | Free | No advantage over Inno |
| **MSIX** | Per-user by design | A different model (see the section above) | Via `.appinstaller` or the Store | Supported msbuild flow ([CI doc](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/ci-for-winui3)) | Needs a publicly trusted certificate off-Store | Store-only, later |

Inno wins M5 because it's already on the runner, its silent switches (`/VERYSILENT`) are exactly what winget and the Store expect ([winget manifest docs](https://learn.microsoft.com/en-us/windows/package-manager/package/manifest)), and it's what peer players use: a local `winget show` run during the research pass (2026-12-01) listed MPC-HC, ShareX and the community mpv build as `inno`, and OBS and Stremio as `nullsoft`.

The honest counter-argument is Velopack. If you know you'll want in-app updates before the Store step, starting on Velopack avoids a one-time migration of every user from an Inno install folder to Velopack's layout later *(inference)*. Two Velopack traps are worth knowing. First, **choose the `packId` carefully**: Velopack installs to `%LocalAppData%\{packId}`, so a `packId` of `Marquee` makes the install folder **the same folder** as Marquee's logs, resume data and HDR restore record, and an uninstall could take the restore record with it *(inference)*. Use a different `packId`. Second, Velopack **replaces `current\` wholesale on every update** ([installer docs](https://docs.velopack.io/packaging/installer)), and associations live entirely in your hook code: one real project's associations silently never registered because its hook matched the wrong argument name ([TimeLineAnnotator #546](https://github.com/TimeLineAnnotator/desktop/pull/546)).

**The portable zip has its own trap.** When the app self-registers from a zip, the ProgID points at wherever the zip was extracted. Move or delete the folder and you're left with a dead registration that no uninstaller will clean up. In the zip build, make registration an explicit button on the first-run card, with a matching "unregister" *(inference)*. Also, Explorer's built-in unzip marks extracted files as downloaded from the internet (Mark of the Web), so an unsigned `Marquee.exe` gets the full SmartScreen prompt. Default-settings 7-Zip doesn't mark them, so the same exe often gets no prompt at all ([SANS ISC](https://isc.sans.edu/diary/7-Zip+%26+MoW/28810)). Treat that as a quirk, not a plan.

## From India, signing runs through Certum, SSL.com or SignPath

Some SmartScreen facts first. Since 2024, **EV certificates no longer skip the SmartScreen warning**. Every signed file, OV or EV, shows as "unrecognized" until its hash or its certificate builds reputation, which "can take several weeks and hundreds of clean installs". There's no way to submit a file for review ([SmartScreen reputation](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)). Signing is still worth it. The prompt shows a verified publisher name, and reputation carries from release to release under one certificate, while unsigned files start at zero on every release. Most important, **Smart App Control blocks unsigned files outright** unless they already have a good reputation, and its checks "apply to all executable files, not just those downloaded from the Internet" ([SmartScreen reputation](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)). Users can click through SmartScreen, but they can't make a per-app exception in Smart App Control ([SAC FAQ](https://support.microsoft.com/windows/smart-app-control-faq-285ea03d-fa88-4d56-882e-6698afdb7003)). Whether Smart App Control lets through a file that's *signed but has low reputation* isn't documented *(gap)*.

**Observed:** the current build output has **284 PE files**. **273 already carry valid Microsoft signatures** (the .NET runtime, the Windows App SDK, Windows components). **11 are unsigned**: the 7 FFmpeg DLLs (`avcodec`, `avformat`, `avutil`, `avfilter`, `avdevice`, `swresample`, `swscale`), `FFmpeg.AutoGen.dll`, and Marquee's own `Marquee.exe`, `Marquee.dll` and `Marquee.Core.dll`. That was a local `Get-AuthenticodeSignature` pass over the Debug build on 2026-12-01; a Release build should look the same. So "sign everything" really means signing 11 files, 8 of them built by someone else.

Microsoft's own cheap signing service is closed to you. Artifact Signing (about $9.99 a month) issues public-trust certificates to organisations in 12 places (the US, Canada, the EU, the UK, Australia, New Zealand, Japan, South Korea, Singapore, Switzerland, Norway and Israel), and **individuals must be in the US or Canada** ([Artifact Signing quickstart, updated 2026-11-20](https://learn.microsoft.com/en-us/azure/artifact-signing/quickstart)). An older Learn page lists fewer places, but India is excluded under both lists. Since June 2023, every public code-signing key has to live in hardware (a token or a cloud HSM) ([DigiCert](https://digicert.com/blog/improved-requirements-for-code-signing-key-protection)). Since March 2026, certificates last at most **458 days** ([SSL.com](https://ssl.com/guide/esigner-pricing-for-code-signing/)), so expect renewals about every 15 months. Microsoft advises keeping one signing identity, because changing certificates affects publisher trust ([SmartScreen reputation](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)). On "OV": Microsoft's newer Code signing options page prices commercial OV at **$150–300/yr** ([options](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options)), while its older MSIX signing page says $300–500/yr ([Sign an MSIX package](https://learn.microsoft.com/en-us/windows/msix/package/signing-package-overview)). OV is an organisation-validated product, though. As an individual you'd buy the individual-validated (IV) equivalent, which is the SSL.com row below *(inference from SSL.com's product naming)*.

```mermaid
flowchart TD
  A["Need trusted signatures for GitHub downloads"] --> B{"Artifact Signing?"}
  B -->|"India: not eligible"| C{"Pick a signer"}
  C --> D["Certum Open Source cloud cert<br/>about 49 EUR, subject: Open Source Developer + your name"]
  C --> E["SSL.com IV + eSigner cloud HSM<br/>about 129 USD/yr + eSigner fee, CI-friendly"]
  C --> F["SignPath Foundation<br/>free, publisher shown: SignPath Foundation"]
  D --> G["You can sign all 11 unsigned files,<br/>FFmpeg and FFmpeg.AutoGen included"]
  E --> G
  F --> H["Signs only what your pipeline builds:<br/>Marquee.exe, Marquee.dll, Marquee.Core.dll"]
  H --> I["8 third-party DLLs stay unsigned"]
  G --> J["Store EXE route stays open,<br/>if the CA is in Microsoft's root program"]
  I --> K["Store EXE route likely blocked by 10.2.9:<br/>MSIX is the only Store path (inference)"]
  I --> L["Smart App Control may block<br/>the unsigned DLLs (inference)"]
```

| Signer | Cost (2026-12-01) | Name on the certificate | CI | Can sign FFmpeg? | Open questions |
|---|---|---|---|---|---|
| **Certum Open Source Code Signing in the Cloud** | €49 on the product page ([shop](https://shop.certum.eu/open-source-code-signing-on-simplysign.html)); other Certum listings show €69, or €359 for a card set ([category](https://shop.certum.eu/code-signing.html)) | "Open Source Developer" + your name | SimplySign needs a desktop app plus codes from a mobile app, so unattended GitHub Actions signing may be awkward *(gap)* | Yes, it's your certificate *(inference)* | Live price; issuance to Indian residents; whether the chain is in Microsoft's Trusted Root Program, which the Store EXE route requires; validity and renewal price *(all gaps)* |
| **SSL.com IV + eSigner** | IV $129/yr plus a separate eSigner tier ([eSigner](https://ssl.com/esigner/)) | Your name | Works in GitHub Actions through eSigner CKA with `signtool` ([guide](https://ssl.com/guide/code-signing-automation/)) | Yes *(inference)* | Total yearly cost |
| **SignPath Foundation** | Free ([signpath.org](https://signpath.org/)) | **"SignPath Foundation"**, not you | Automated builds; **manual approval of every release**; MFA; a code-signing policy page on your site ([terms](https://signpath.org/terms)) | **No**: "only artifacts built from the team's own source", though upstream binaries may ride along unsigned ([terms](https://signpath.org/terms)) | Acceptance is discretionary, with no appeal; whether the bundled Microsoft runtime counts as allowed "system libraries"; whether building FFmpeg from source in your CI would count *(gaps)* |
| **EV** (any CA) | $400+/yr ([options](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options)) | Your name | Token or HSM | Yes | No SmartScreen benefit, so skip it |

For a sense of scale, Notepad++ paid **€647 for three years** for a GlobalSign certificate after a stretch of unsigned and self-signed releases ([Notepad++ 8.8.7](https://www.notepad-plus-plus.org/news/v887-released)). That purchase predates the 458-day cap, so multi-year deals like it may no longer be offered. Indian CAs such as eMudhra weren't researched *(gap)*.

My pick for M5 is **Certum first**: cheapest, your own name, and able to sign the FFmpeg files. If its signing can't run unattended in CI, move to **SSL.com with eSigner**. Use **SignPath** only if it accepts an arrangement where the FFmpeg DLLs stay unsigned, and only once the Smart App Control behaviour for those DLLs is understood. Before paying Certum, confirm the three gaps above.

## The Store has two doors, and your certificate picks which one opens

**The account is free.** Individual registration has cost nothing since September 2025, and company registration since May 2026. It has to start at storedeveloper.microsoft.com; other entry points show the old flow. Individuals sign in with a personal Microsoft account and verify with a government ID plus a selfie ([Open a developer account](https://learn.microsoft.com/windows/apps/publish/partner-center/opening-a-developer-account); [Windows Developer Blog](https://blogs.windows.com/windowsdeveloper/2025/09/10/free-developer-registration-for-individual-developers-on-microsoft-store/)). A non-commercial hobby project fits the Individual type, and **you can't convert Individual to Company later** ([Open a developer account](https://learn.microsoft.com/windows/apps/publish/partner-center/opening-a-developer-account)). Microsoft says the offer covers "nearly 200 markets" but publishes no country list, so check that India appears in the flow *(gap)*. Pick an app name that doesn't read like a company, or policy §10.5 can require a Company account ([Store Policies v7.20](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)).

| | **MSIX route** | **EXE/MSI route** |
|---|---|---|
| Signing | **Free**: the Store re-signs the package ([MSIX requirements](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/app-package-requirements)) | **Yours**: the binary and *all* its PE files must chain to a Trusted Root Program CA (§10.2.9, [Store Policies](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)) |
| Engineering | Everything in the MSIX section above, plus a full acceptance re-run | **None**: the same signed Inno or Velopack installer, already acceptance-tested |
| Hosting | Microsoft's CDN | Your immutable, versioned HTTPS URL; a GitHub Release asset works |
| Updates | The OS checks every 24 h; package flights for testers ([Win32 via Store](https://learn.microsoft.com/en-us/windows/apps/distribute-through-store/how-to-distribute-your-win32-app-through-microsoft-store)) | **The app updates itself**, plus a new URL and re-certification per release ([same page](https://learn.microsoft.com/en-us/windows/apps/distribute-through-store/how-to-distribute-your-win32-app-through-microsoft-store)) |
| Windows App SDK | The Store services the framework package for framework-dependent apps ([deploy guide](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/deploy-packaged-apps)); whether a self-contained MSIX is accepted is a *gap* | Bundled, as today |
| Versioning | Fourth version field must be 0 | Managed by your installer |
| SmartScreen | None for Store installs | None for Store installs; the GitHub copy builds its own reputation ([SmartScreen reputation](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)) |

The EXE route's weak spot is staleness. OBS's Store entry is an EXE package pinned at 32.0.1 while its releases moved on ([Store manifest](https://storeedgefd.dsx.mp.microsoft.com/v9.0/packageManifests/XPFFH613W8V6LV?Market=PL)). That's why the EXE route pairs naturally with Velopack's self-update. No source shows a Velopack `Setup.exe` passing Store certification, though *(gap)*. The MSIX route's model is Files, the open-source WinUI 3 file manager. It ships a Store MSIX that the Store updates, plus a separate sideload build ([Files docs](https://files.community/docs/contributing/updates)). Note that a Store-signed MSIX does nothing for your GitHub download: you never receive the Store-signed file. **You need your own signing for GitHub either way** *(inference)*.

**The policy risks are the same on both routes**, all under Store Policies v7.20, in effect since 22 Oct 2026 ([Store Policies](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)):

- **Auto-HDR (§10.2.8)** is the clearest risk. Apps "must obtain user consent to change any user's Windows settings" and must use "supported methods". The project design calls the `DisplayConfigSetDeviceInfo` advanced-colour API documented, but how reviewers read "supported" for a third-party app hasn't been tested *(gap)*. Add an explicit opt-in to the M5 first-run card, something like "Switch Windows HDR on automatically for HDR and Dolby Vision, and back off afterwards", and don't switch until the user says yes *(inference)*. The crash-safe restore also helps with §10.2.7 ("cleanly uninstall").
- **Privacy policy (§10.5.1)** is mandatory. The policy says Win32 and Desktop Bridge apps "must always have privacy policies". A full-trust packaged desktop app is a Desktop Bridge app *(inference)*, so this applies to both routes, even though the EXE submission form marks the URL optional ([submission form](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/create-app-submission)). Marquee's privacy page should be honest about its one outbound lookup *(inference)*: the design sends title queries derived from file names to Cinemeta (`v3-cinemeta.strem.io`), and it reads `streamName` from Stremio's local server. Logs stay local and are only written with `--log`.
- **Stremio dependency (§10.2.4)** has to be disclosed "at the beginning of the description". The app must also be "fully functional" and testable (§10.1.2, §10.3). So say Marquee also plays local files and plain URLs, and give reviewers an SDR test clip in the certification notes *(inference)*.
- **Content and IP (§11.2, §11.8):** "content" includes "anything... the product connects to". Keep the metadata neutral (HTTP(S) streams and local files, Dolby Vision, Atmos), use only footage you own or Creative Commons footage in screenshots, and never name add-ons *(inference)*. Kodi's Xbox listing was pulled in 2017 and restored later ([Windows Central](https://www.windowscentral.com/kodi-makes-its-xbox-one-return-following-store-removal)). Reports that Stremio left Google Play are secondary and unverified ([4gnews](https://4gnews.pt/stremio-desapareceu-da-google-play-store-e-agora/)).
- **Age rating (§11.11):** you fill in the IARC questionnaire inside Partner Center ([Age ratings](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/age-ratings)). Expect an "unrestricted internet" notice *(inference)*.
- **Codec packages (§10.2.3):** link to Microsoft's Dolby and HEVC Store extensions rather than bundling them *(inference)*.

## winget takes a GitHub Release URL and a silent installer

winget is the easy channel. Submit the first version by hand with `wingetcreate new`, which opens a PR against `microsoft/winget-pkgs` ([manifest docs](https://learn.microsoft.com/en-us/windows/package-manager/package/manifest)). The pipeline then checks the hash, checks that the URL comes from the publisher's own release location with no redirectors, runs Defender and a multi-AV scan, and tests an unattended install and uninstall, before a human moderator reviews it ([Submit your manifest](https://learn.microsoft.com/en-us/windows/package-manager/package/repository)). Microsoft's own example points at a GitHub Releases URL. Two packaging options fit: the **Inno installer** (`InstallerType: inno`, where winget supplies the silent switches itself), or the **zip** with `NestedInstallerType: portable` ([schema 1.12.0](https://raw.githubusercontent.com/microsoft/winget-pkgs/master/doc/manifest/schema/1.12.0/installer.md)).

**Only MSIX installers must be signed** for winget. The submission expectations list no signing rule for other types ([schema](https://raw.githubusercontent.com/microsoft/winget-pkgs/master/doc/manifest/schema/1.12.0/installer.md), [repository docs](https://learn.microsoft.com/en-us/windows/package-manager/package/repository)). The AV scan may still be harsher on unsigned files *(inference)*.

After version 1, automate on `release: published`. **winget-releaser** needs an existing version in the repo and a classic PAT with `public_repo` scope, and its default asset pattern **skips `.zip`**, so set it explicitly ([winget-releaser](https://github.com/vedantmgoyal9/winget-releaser)). **`wingetcreate update --submit`** asks for a classic PAT with `repo` scope ([winget-create](https://github.com/microsoft/winget-create)). The two tools disagree on scope, so start with the narrower one and widen only if it fails. Never re-upload a release asset under the same name, or the hash check breaks. Use the Inno installer as the winget artifact: it gives a Start-menu entry and an uninstaller, and it's what MPC-HC and ShareX do (per the research-pass `winget show` data). A Store listing would also be installable from winget's `msstore` source *(unverified)*.

## The staged plan

```mermaid
flowchart LR
  subgraph N["Now: M5"]
    N1["AppPaths service + IsPackaged check<br/>--log prints the real log path"]
    N2["Activation handles Launch and File"]
    N3["First-run card: .m3u steps<br/>+ opt-in auto-HDR"]
    N4["CI: dotnet publish, sign 11 files,<br/>zip + Inno per-user installer"]
    N5["Privacy page + code-signing note in README"]
  end
  subgraph W["Right after the first signed release"]
    W1["winget: wingetcreate new,<br/>then winget-releaser"]
    W2["Register a free Individual Store account,<br/>reserve the name"]
  end
  subgraph S["Store step"]
    S1{"Own certificate<br/>signs FFmpeg?"}
    S2["EXE route: same installer,<br/>move to Velopack for self-update"]
    S3["MSIX route: sideload acceptance run first,<br/>then Store MSIX"]
  end
  N1 --> N4
  N2 --> N4
  N3 --> N4
  N5 --> N4
  N4 --> W1
  N4 --> W2
  W2 --> S1
  S1 -->|"yes"| S2
  S1 -->|"no, SignPath only"| S3
```

| Stage | Do this | Why | Basis |
|---|---|---|---|
| M5 code | One `AppPaths` service for logs, resume and the HDR record; an `IsPackaged` check via `GetCurrentPackageFullName` that gates HKCU registration; handle both `Launch` and `File` activation; have `--log` print the resolved path | Makes a later MSIX build a config switch instead of a rewrite | Mechanisms verified ([Packaging overview](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/packaging/), [Rich activation](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/applifecycle/applifecycle-rich-activation)); the design is inference |
| M5 code | Opt-in auto-HDR on the first-run card; in the zip build, explicit register and unregister | Store §10.2.8; no orphaned keys from a deleted zip folder | Policy verified; UX inference |
| M5 CI | Pin `runs-on: windows-2025` (the image where Inno 6.7.1 is verified preinstalled). `dotnet publish` self-contained → sign the 11 unsigned files (with timestamps) → zip + Inno (`PrivilegesRequired=lowest`, ISCC from the runner) → sign the setup exe → GitHub Release | Smart App Control blocks unsigned files; reputation carries across releases | Verified ([SmartScreen reputation](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation), [runner image](https://github.com/actions/runner-images/blob/main/images/windows/Windows2025-Readme.md)); 11 files observed |
| M5 CI | Inno uninstaller cleans the app's HKCU keys and leaves `%LOCALAPPDATA%\Marquee` alone, or restores HDR first | Don't strand a pending HDR restore | Inference |
| M5 signing | Certum OSS cloud certificate; fall back to SSL.com IV + eSigner; SignPath only if FFmpeg is resolved | India is excluded from Artifact Signing; only your own certificate signs FFmpeg | Eligibility verified ([quickstart](https://learn.microsoft.com/en-us/azure/artifact-signing/quickstart)); the choice is inference |
| Unsigned stopgap | Fine for owner and friends' builds, not for a public release | SmartScreen prompt on every release; Smart App Control blocks | Verified |
| After release 1 | winget via `wingetcreate new`, then automate | Free, no signing rule for non-MSIX | Verified |
| Store prep | Free Individual account; check that India is listed; privacy page; neutral listing text with the Stremio disclosure first | Policies §10.5.1, §10.2.4, §11 | Verified; the India check is a gap |
| Store step | **EXE route** if your certificate signs every PE file (switch to Velopack for self-update first). **MSIX route** if you're on SignPath, or if you want Store-managed updates and flights, and only after a sideloaded-MSIX acceptance run | §10.2.9 needs every PE signed; MSIX has untested HDR, codec and virtualization behaviour | Verified rules; the routing is inference |

## Conclusion

Over the course of this research the question changed. It started as "MSIX or not". It ended up as **"which signing identity can vouch for FFmpeg?"** Once you look at Marquee's actual output (273 Microsoft-signed files and 11 that aren't, 8 of them third-party), signing decides the most: whether Smart App Control lets Marquee run at all, whether the free SignPath route is really usable, and which Store door opens later. MSIX looks like the modern default, but for an unpackaged app that toggles HDR and gets launched by another app through the shell, it's mostly cost. It's worth paying only as the price of a free Store signature, if you end up without your own certificate.

The cheapest insurance is architectural, not distributional. If M5 centralises paths, gates registration behind an "am I packaged?" check, handles both activation kinds, and asks before touching HDR, every later option stays open for a configuration change and one acceptance run, not a refactor. The remaining unknowns are concrete enough to settle in an afternoon each: whether Certum's chain is in Microsoft's root program and whether it can sign in CI, whether India appears in the Store sign-up, and how HDR toggling and the Dolby codecs behave inside a sideloaded MSIX.
