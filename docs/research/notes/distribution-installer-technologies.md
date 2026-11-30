# Installer technologies for an unpackaged, self-contained WinUI 3 / .NET 10 app (late 2026)

Scope: per-user (no admin) install of a ~300+ MB self-contained WinUI 3 (Windows App SDK 1.8) / .NET 10 app, built in GitHub Actions. It needs:
- an HKCU .m3u/.m3u8 file handler (ProgID, OpenWithProgids, Capabilities and RegisteredApplications), removed on uninstall;
- a portable zip;
- optional auto-update later;
- a possible Microsoft Store listing later through the Win32 (.exe/.msi) route.

Research date: 2026-12-01. Facts are cited inline. Inferences are listed separately per section.

## Inno Setup (6.x / 7.x): per-user installs, associations, uninstall, silent switches, CI, signing

### Takeaway
Inno Setup supports per-user installs with no UAC prompt (`PrivilegesRequired=lowest`), maps "auto" constants and HKA to user/HKCU locations, and is **preinstalled (6.7.1) on the GitHub `windows-2025` runner image**. That makes it the lowest-friction classic installer for this app in CI.
- Inno Setup 7 is now the recommended line (7.1.1, Oct 2026), but the runner ships 6.x.
- The licence text is permissive. The download page *asks* commercial users to buy a licence or donate.

### Cited Findings
- **Current versions:**
  - Inno Setup 7.1.1 (2026-10-28) is the recommended release.
  - 7.2.0 preview 1 (2026-11-23) is labelled not-for-production.
  - Inno Setup 6.7.4 (2026-10-28) is still offered.
  - IS7 has 64-bit and 32-bit editions. Both build 32- or 64-bit installers and coexist with IS6.
  - [jrsoftware.org download page](https://jrsoftware.org/isdl.php)
- **IS7 release history:**
  - 7.0.1-beta shipped together with 6.7.3 on 2026-05-26 ([innosetup-announce](https://groups.google.com/g/innosetup-announce/c/qCK4YCHACEk)).
  - 7.1.0 was announced around Aug 2026 ([innosetup group](https://groups.google.com/g/innosetup/c/j6yZATewzKQ)).
  - Release notes: [IS7 what's new](https://jrsoftware.org/files/is7-whatsnew.htm), [IS6 what's new](https://jrsoftware.org/files/is6-whatsnew.htm).
- **Licensing:**
  - The licence text grants permission "to use this software for any purpose, including commercial applications". It states no fee requirement ([Inno Setup license.txt](https://jrsoftware.org/files/is/license.txt)).
  - **Tension:** the download page says "Please purchase a commercial license or donate to support us" for IS7. IS7 licences include at least two years of updates; IS6 licences are perpetual ([download page](https://jrsoftware.org/isdl.php)).
  - The licence text fetched has no version number (copyright 1997-2026). I did not confirm whether IS7 binaries ship under different terms.
- **`PrivilegesRequired=lowest`:**
  - "Setup will not request to be run with administrative privileges", even for members of Administrators.
  - Setup "always runs in non-administrative install mode".
  - The docs warn to use it only if the installation works on unprivileged accounts.
  - `PrivilegesRequiredOverridesAllowed` is the related directive for letting users choose.
  - [Inno Setup help: PrivilegesRequired](https://jrsoftware.org/ishelp/topic_setup_privilegesrequired.htm)
- **Non-administrative install mode** ([Inno Setup help: admin install mode](https://jrsoftware.org/ishelp/topic_admininstallmode.htm)):
  - The "auto" form of directory/Shell Folder constants (`{autopf}`, `{autoprograms}`, ...) maps to the "user" form.
  - "The HKA, uninstall info, and font install root keys will be HKEY_CURRENT_USER."
- **GitHub Actions:**
  - The `windows-2025` runner image (version 20261124.341.2) lists **Inno Setup 6.7.1**.
  - It lists WiX Toolset 3.14.1.8722 and does **not** list NSIS.
  - [actions/runner-images Windows2025-Readme](https://github.com/actions/runner-images/blob/main/images/windows/Windows2025-Readme.md)
- **Microsoft Store EXE route:** a thread discusses using an Inno Setup EXE for the Store ([innosetup group thread](https://groups.google.com/g/innosetup/c/f2-s8egy4s0)). I did not read the content.
- **Inno Setup vs WiX:** Inno Setup has no native MSI output and no rollback, unlike WiX ([Advanced Installer comparison](https://www.advancedinstaller.com/versus/wix-toolset/wix-toolset-vs-inno-setup-packaging-tool.html)). This is a vendor (competitor) source.

### Inferences
- **File associations:**
  - Inno's `[Registry]` section with `Root: HKA` (HKCU in non-admin mode) writes all the keys this app needs: `Software\Classes\.m3u\OpenWithProgids`, the ProgID `shell\open\command`, `Software\<App>\Capabilities\FileAssociations`, and `Software\RegisteredApplications`.
  - The `uninsdeletekey` / `uninsdeletevalue` flags remove them on uninstall.
  - `ChangesAssociations=yes` makes Setup notify the shell (SHChangeNotify) after install and uninstall.
  - These are well-known Inno features, but I did not fetch the specific doc pages in this session.
- **Silent switches:** `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART` (plus `/CURRENTUSER` when overrides are allowed) are Inno's standard switches. They satisfy the Store's silent-install rule, and winget's `InstallerType: inno` knows them. This is not re-verified from docs here.
- **CI:**
  - On `windows-2025`, call the preinstalled `ISCC.exe` (Inno Setup 6 install folder) directly, with no marketplace action needed.
  - Using IS7 in CI means installing it in the job (for example via winget/choco or a cached download). Pin a version.
- **Signing:**
  - Inno's `SignTool` directive (configured with `/S` on ISCC) signs Setup and the uninstaller during compile.
  - The app's own PE files should be signed before packaging. The Store requires every PE to be signed (see the cross-cutting section).
- **Size:** a 300+ MB payload is routine for Inno (LZMA2 compression, optional disk spanning). Expect compile times of minutes with solid LZMA2 at high levels.
- **Fit:** effort is low to medium. One `.iss` script covers per-user install, the HKCU association set, the uninstaller and silent install.

### Gaps
- I couldn't confirm whether the IS7 binary distribution carries a different licence than the license.txt fetched. The "purchase a commercial license" wording reads as a request, but treat it as unverified.
- The IS6 6.7.4 changelog is unconfirmed (it was seen only in the download table).
- I did not verify whether `windows-2022` / `windows-latest` images also ship Inno Setup, or when they might move to IS7.
- I couldn't confirm ShareX's installer tooling (search found only a `-setup.exe` release asset name).

## WiX Toolset v4/v5/v6/v7 (MSI): per-user MSI, associations, effort, CI, licensing (OSMF)

### Takeaway
WiX can produce a true per-user MSI (`Package Scope="perUser"` sets `InstallPrivileges="limited"`) or a dual-purpose MSI (`perUserOrMachine` sets ALLUSERS=2 and MSIINSTALLPERUSER=1).
- It is the most "correct" option for Windows Installer semantics, but the highest-effort option.
- **Licensing changed:** v6 introduced the Open Source Maintenance Fee (OSMF). It applies to organisations with more than $10k annual revenue.
- v7 adds **enforced EULA acceptance** (`-acceptEula wix7`) in builds.

### Cited Findings
- **Package scope values** ([WiX PackageScopeType schema](https://docs.firegiant.com/wix/schema/wxs/packagescopetype/); [Package element](https://docs.firegiant.com/wix/schema/wxs/package/)):
  - `perUser` is a per-user package that doesn't require elevation and sets InstallPrivileges to "limited".
  - `perUserOrMachine` is dual-purpose, defaults to per-user, and sets ALLUSERS=2 and MSIINSTALLPERUSER=1.
  - `perMachineOrUser` is new in v7: dual-purpose, defaulting to per-machine.
- **Bundles:** in WiX v7, Burn bootstrappers can choose the scope of dual-purpose packages ([Configurable scope bundles](https://docs.firegiant.com/wix/whatsnew/configurable_scope_bundles/)).
- **Windows Installer per-user rules** ([Microsoft Learn: Single Package Authoring](https://learn.microsoft.com/en-us/windows/win32/msi/single-package-authoring)):
  - Dual-purpose per-user install requires Windows Installer 5.0.
  - Set ALLUSERS=2 and MSIINSTALLPERUSER=1 for a per-user default.
  - In a per-user install, `ProgramFiles64Folder` goes to `%LocalAppData%\Programs`.
  - Registry root -1 is redirected to HKCU, and root 0 (HKCR) to `HKCU\Software\Classes`.
  - No elevated custom actions, no services, no GAC.
  - The package must pass ICE105.
- **Licensing (OSMF)** ([FireGiant: Open Source Maintenance Fee](https://docs.firegiant.com/wix/osmf/)):
  - Organisations "that generate more than $10,000 in annual revenue" must sponsor the `wixtoolset` GitHub org.
  - The fee was introduced in **v6** (OSMF v1.0, no EULA id).
  - **v7** implements "EULA acceptance enforcement" (EULA id `wix7`, OSMF v1.1).
  - Ways to accept:
    - `<AcceptEula>wix7</AcceptEula>` in the .wixproj;
    - `wix build -acceptEula wix7 ...`;
    - `wix eula accept wix7`.
  - The source stays under MS-RL.
  - The v6 announcement frames it as a fee "if you make money using WiX" ([WiX v6.0.0 available](https://www.firegiant.com/blog/2025/4/7/wix-v600-available/)).
  - A vendor post describes the change from a competitor's angle ([Advanced Installer](https://www.advancedinstaller.com/versus/wix-toolset/wix-toolset-introduced-maintenance-fee.html)).
- **v7 status:**
  - The v7.0.0-rc.1 blog post targeted final release on 2026-04-06 ([FireGiant blog](https://www.firegiant.com/blog/2026/2/6/wix-v700-rc1-is-here/)).
  - A NuGet package `WixToolset.Versioning 7.0.0` exists ([NuGet](https://feed.nuget.org/packages/WixToolset.Versioning/7.0.0/License)).
  - The OSMF page describes v7 as having enforcement implemented.
- **v6 tooling:** `WixToolset.Sdk` 6.0.2 is on NuGet (MSBuild SDK) ([NuGet](https://www.nuget.org/packages/WixToolset.Sdk/6.0.2)).
- **GitHub Actions runner:** the `windows-2025` image has only **WiX 3.14** preinstalled, not v4+ ([runner image readme](https://github.com/actions/runner-images/blob/main/images/windows/Windows2025-Readme.md)).
- **OSS example, PowerToys:**
  - It uses a WiX (Burn) bootstrapper plus MSI. Its dev docs reference WiX 5.
  - Per-user and machine-wide variants are selected by a `PerUser` build property.
  - Full MSIX installers were attempted and abandoned. Only sparse MSIX packages are used, for context menus.
  - Sources: [PowerToys Installer dev docs](https://microsoft.github.io/PowerToys/core/installer/), [PowerToys.wxs](https://github.com/microsoft/PowerToys/blob/main/installer/PowerToysSetup/PowerToys.wxs).
  - Release assets include a `PowerToysUserSetup-*.exe` per-user installer ([deploy guide, secondary](https://codakey.io/projects/microsoft-powertoys/deploy-guide)).

### Inferences
- **CI:** WiX v4+ needs no runner install.
  - Use `WixToolset.Sdk` in a `.wixproj` (`dotnet build`), or `dotnet tool install --global wix`, pinned.
  - On v7, CI must pass the EULA acceptance or the build fails. This is inferred from "enforcement".
  - A non-revenue Apache-2.0 project is below the $10k threshold, so no fee appears to be owed. The page doesn't state this outright.
- **Associations:**
  - WiX's `ProgId`/`Extension`/`Verb` elements, or plain `RegistryValue` elements, write `HKCU\Software\Classes` in a per-user package.
  - MSI removes component-owned registry on uninstall automatically, which gives the cleanest uninstall cleanup of all options.
- **Effort:** high.
  - Harvesting ~300 MB of self-contained output, with thousands of files and component GUID rules (Heat in v3; `Files`/`Payload` harvesting in v5+), plus MSI upgrade codes and versioning, is substantially more work than an Inno script.
  - Per-user MSIs also have known pitfalls (ICE validation, upgrade between scopes).
- **Silent:** `msiexec /i app.msi /qn` is inherently silent, so it fits the Store MSI route and winget `InstallerType: wix/msi`.
- **Alternative:** Velopack can emit a WiX-built MSI (`vpk pack --msi --instLocation PerUser`) without hand-authoring WiX (see Velopack).

### Gaps
- Exact WiX v7 GA date and current patch version are unconfirmed (only the RC post and a 7.0.0 NuGet listing were found).
- I couldn't verify whether OSMF "revenue" covers donations to a hobby OSS project. Read the OSMF terms directly before adopting.

## NSIS: per-user, associations, effort, CI

### Takeaway
NSIS can do per-user installs (`RequestExecutionLevel user`, or `MultiUser.nsh` with a current-user default) and is the format several frameworks use for Store EXE submissions (`/S`).
- It is **not preinstalled** on the `windows-2025` runner.
- Associations and uninstall cleanup are hand-scripted.

### Cited Findings
- **NSIS 3.11 is current**, per Debian's source package ([Debian sources: nsis 3.11](https://sources.debian.org/src/nsis/3.11-1/Contrib/MultiUser/Readme.html)).
- **Changelog:** the 3.11 summary lists reboot and MakeNSISW charset items, with no multi-user changes ([Neowin, secondary](https://www.neowin.net/amp/nsis-nullsoft-scriptable-install-system-311)).
- **MultiUser.nsh** ([NSIS MultiUser docs](https://nsis.sourceforge.io/Docs/MultiUser/Readme.html); [Debian MultiUser.nsi example](https://sources.debian.org/src/nsis/3.11-1/Examples/MultiUser.nsi)):
  - Without `MULTIUSER_EXECUTIONLEVEL` set to Admin/Power/Highest, it emits `RequestExecutionLevel user`.
  - `MULTIUSER_INSTALLMODE_DEFAULT_CURRENTUSER` forces a per-user default.
  - `MultiUser.InstallMode.CurrentUser` (and the `un.` variant) sets per-user mode.
- **Per-user example script:** [install-per-user.nsi](https://nsis.sourceforge.io/Examples/install-per-user.nsi). Reference: [RequestExecutionLevel](https://nsis.sourceforge.io/Reference/RequestExecutionLevel).
- **Execution level pitfall:** `RequestExecutionLevel` only changes the manifest. Mixing `admin` with per-user folders can install into the wrong profile ([NSIS forum archive](https://nsis-dev.github.io/NSIS-Forums/html/t-373468.html)).
- **Community helper:** NsisMultiUser exists for richer per-user/per-machine handling ([GitHub: Drizin/NsisMultiUser](https://www.github.com/Drizin/NsisMultiUser)).
- **Store:** Tauri's Microsoft Store guide uses the NSIS installer with `/S` (uppercase) as the silent parameter in Partner Center ([Tauri docs](https://v2.tauri.app/distribute/microsoft-store/)).
- **Runner:** NSIS is not listed on the `windows-2025` runner image ([runner image readme](https://github.com/actions/runner-images/blob/main/images/windows/Windows2025-Readme.md)).

### Inferences
- **CI:** install NSIS in the workflow (for example a pinned `choco install nsis` or a marketplace action) on every run, which adds a dependency Inno doesn't need.
- **Associations and uninstall:** write HKCU keys with `WriteRegStr HKCU ...` and delete them in the `Uninstall` section with `DeleteRegKey`/`DeleteRegValue`.
  - The script must call `SHChangeNotify` itself, via `System::Call`, since there is no built-in equivalent of Inno's `ChangesAssociations`.
- **Effort:** medium. It is more boilerplate than Inno for the same result, with weaker per-user ergonomics.
  - The main reason to choose it is ecosystem familiarity (Electron/Tauri), which this .NET app doesn't have.
- **Large payloads** are fine (LZMA solid).

### Gaps
- No primary NSIS changelog was fetched for 3.11. I did not check for a newer 3.12.
- I did not identify a maintained, popular GitHub Action for NSIS with a verified version.

## Velopack: install model, auto-update, deltas, associations, WinUI 3/.NET 10, CI, Store

### Takeaway
Velopack is the only option here that gives **installer + portable zip + delta auto-update from GitHub Releases in one `vpk pack`**.
- It installs per-user to `%LocalAppData%\{packId}` with no elevation and can also emit a per-user MSI.
- It has **no declarative file-association support**: associations must be written by app code in Velopack's install/uninstall hooks (30 s limit).
- Store suitability of its Setup.exe is unverified.

### Cited Findings
- **What it is:** an "installation and auto-update framework for cross-platform desktop applications". Updates can be hosted on static file hosts, including GitHub Releases. The CLI is `vpk`. A C# client library exists ([Velopack docs](https://docs.velopack.io/)).
- **Install model** ([Velopack: Windows packaging](https://docs.velopack.io/packaging/operating-systems/windows); [Velopack: installer](https://docs.velopack.io/packaging/installer)):
  - Setup.exe installs per-user to `%LocalAppData%\{packId}`, with no elevation.
  - The layout is a `current` folder, `Update.exe` and a root stub `YourApp.exe` that launches the real exe in `current`, so shortcuts survive updates.
  - `--installto {dir}` overrides the location.
  - Setup.exe is one-click: it installs and launches the app.
  - Shortcuts go in the Start Menu root and on the Desktop by default.
  - `--silent` suppresses UI and the post-install launch ([setup CLI reference](https://docs.velopack.io/reference/cli/content/setup-windows)).
- **Updates:** "The `current` directory will be fully replaced" on update, so user data must live elsewhere ([Velopack: installer](https://docs.velopack.io/packaging/installer)).
- **MSI option** ([Velopack: installer](https://docs.velopack.io/packaging/installer)):
  - `vpk pack --msi` also builds an MSI.
  - `--instLocation PerUser|PerMachine|Either` (default Either). PerMachine requires elevation.
  - Silent example: `msiexec /i MyApp.msi /qn VELOPACK_INSTALLDIR=...`.
- **`vpk pack` outputs** ([Velopack: packaging overview](https://docs.velopack.io/packaging/overview)):
  - a full `.nupkg`;
  - a delta `.nupkg` "only if there was a previous release to build a delta from";
  - a **Portable zip** ("run and update the app without installing");
  - `Setup.exe`;
  - `releases.{channel}.json`.
- **CI and versions** ([Velopack: packaging overview](https://docs.velopack.io/packaging/overview)):
  - CI secrets are passed as `VPK_<OPTION>` env vars.
  - Semver2 only; four-part versions are not supported.
- **Lifecycle hooks** ([Velopack: hooks](https://docs.velopack.io/integrating/hooks)):
  - `--veloapp-install` (30 s), `--veloapp-updated` (15 s), `--veloapp-obsolete` (15 s), `--veloapp-uninstall` (30 s).
  - An app that doesn't exit in time "will be killed".
  - No UI during hooks.
  - Velopack recommends using the `VelopackApp` builder options rather than raw argument parsing.
- **Associations in practice:** a real project's `.tla` associations were never written because its hook matched `--velopack-*` instead of the actual `--veloapp-*` arguments. This confirms that associations are app-code-in-hooks, not a Velopack feature ([TimeLineAnnotator PR #546](https://github.com/TimeLineAnnotator/desktop/pull/546)).
- **Signing:**
  - Velopack recommends code signing before shipping ([Windows packaging](https://docs.velopack.io/packaging/operating-systems/windows)).
  - Unsigned-output pitfalls: a project shipped unsigned Setup.exe, Update.exe and portable stub ([PerformanceMonitor #3288](https://github.com/erikdarlingdata/PerformanceMonitor/issues/3288)).
  - vpk 1.2.x had a regression signing Setup.exe with Azure Trusted Signing ([velopack #1045](https://github.com/velopack/velopack/issues/1045)).
  - The native 64-bit Setup.exe fails on Windows lacking `IsWow64Process2`, which is old Server 2016 / Win10 1607 only and irrelevant for Windows 11 ([velopack #1071](https://github.com/velopack/velopack/issues/1071)).
- **Store:** one project ships Velopack only in its direct-download build and strips it from its Store build ([Bientot #9](https://github.com/Thanaen/Bientot/issues/9)).

### Inferences
- **Association target:** the ProgID `shell\open\command` must point at the **root stub** (`%LocalAppData%\{packId}\Marquee.exe`), not at `current\...`. The stub path is stable; `current` is replaced on each update.
  - Register in the install (and updated) hook and remove in the uninstall hook.
  - Call `SHChangeNotify(SHCNE_ASSOCCHANGED)` from the app.
  - All of this must finish within the 30 s / 15 s windows.
- **WinUI 3 / .NET 10:** Velopack packs whatever directory `--packDir` points at. A self-contained, unpackaged WinUI 3 publish output should work. The WinAppSDK self-contained runtime is just files in that folder. Not verified against a .NET 10 WinUI 3 sample in this session.
- **CI:**
  - `dotnet tool install -g vpk` (pinned) → `dotnet publish` → `vpk download github` (to get the previous release for deltas) → `vpk pack` → `vpk upload github`.
  - The download/upload command names are from memory of Velopack's distributing docs and were not re-fetched.
- **Store EXE route:**
  - Setup.exe is standalone, offline and supports `--silent`, so it appears to meet the Store's documented EXE rules (see the cross-cutting section), provided Setup.exe and **all PE files** are signed.
  - The app's self-update would then run outside Store control. This is allowed for EXE/MSI listings, which manage their own versioning, but untested.
  - The MSI output (`--msi --instLocation PerUser`) is an alternative Store artefact.
- **Size:** delta updates matter for a 300 MB app. They make Velopack the strongest choice once auto-update is wanted.

### Gaps
- I didn't find Velopack docs or issues confirming Store certification of a Velopack Setup.exe.
- I didn't find official Velopack docs on file associations; the hooks page is silent on them.
- The supported-runtime page (`/packaging/runtime`) and the deltas page (`/packaging/deltas`) were not fetched, so .NET 10 is not explicitly confirmed there.

## MSIX as a sideload installer: signing, App Installer, per-user

### Takeaway
MSIX installs per-user by design, but sideloading requires a signature that **chains to a root trusted on the device**.
- Production signing means a paid OV certificate ($300-500/yr) or Azure Artifact Signing (~$10/month), which has eligibility limits for individuals.
- Store-submitted MSIX is signed free by the Store.
- For an app that is currently *unpackaged*, MSIX is a deployment-model change: associations move into the manifest. It is not just a new installer.

### Cited Findings
- **Trust:** "the package doesn't just have to be signed but also trusted on the device… the certificate has to chain to one of the trusted roots on the device" ([Microsoft Learn: Sign an MSIX package](https://learn.microsoft.com/en-us/windows/msix/package/signing-package-overview)).
- **Signing options** (same source):
  - self-signed (dev only, free);
  - **Azure Artifact Signing** (formerly Trusted Signing), "Basic: ~$10/month", recommended for production;
  - an OV certificate from a CA at $300-500/year;
  - Store distribution, signed by the Store on submission, free.
- **Artifact Signing eligibility** (same source):
  - organisations in the USA, Canada, EU and UK with three or more years of verifiable tax history;
  - **individual developers in the USA and Canada only**.
  - It supports GitHub Actions (`azure/trusted-signing-action`).
  - New apps still get SmartScreen warnings until reputation builds, "typically… several weeks".
- **Timestamping** is "highly recommended". Unstamped packages fail to install after certificate expiry (same source).
- **Sideloading** is on by default since Windows 10 2004, but enterprises can disable it by policy (same source).
- **Store formats:** the Store accepts `.msix`/`.msixbundle`/`.msixupload`. MSIX submission gives "Free Microsoft code signing and CDN hosting" ([Microsoft Learn: MSI/EXE app package requirements FAQ](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/app-package-requirements)).
- **PowerToys** abandoned full MSIX installers and uses only sparse packages ([PowerToys Installer dev docs](https://microsoft.github.io/PowerToys/core/installer/)).

### Inferences
- **"No admin":** a self-signed or untrusted certificate must first be imported into a machine trust store (Trusted People/Root). That normally needs admin, which conflicts with the "no admin" requirement for sideload users. Only a publicly trusted certificate avoids this.
- **Model change:** MSIX would make Marquee a *packaged* app.
  - Associations are declared via `uap:FileTypeAssociation` in the manifest, not HKCU keys.
  - The design's HKCU Capabilities/RegisteredApplications approach would not apply.
  - The app identity changes, which affects auto-HDR state paths, `%LOCALAPPDATA%` virtualisation and so on.
- **Updates:** App Installer (`.appinstaller`) files can provide auto-update for sideloaded MSIX. Not fetched this session.
- **Effort:** medium to high. It is a reasonable Store-only target later, not a first installer.

### Gaps
- I did not fetch the App Installer / `.appinstaller` auto-update docs, or the WinAppSDK self-contained + MSIX packaging docs.
- I couldn't confirm Files App's sideload/MSIX distribution setup.

## Cross-cutting: portable zip, HKCU uninstall cleanup, silent install for Store/winget, OSS examples, and the comparison table

### Takeaway
The Store's Win32 route needs a **signed (every PE), standalone, offline, silent-installable .exe/.msi at a versioned HTTPS URL that never changes**, so code signing is a prerequisite for the Store whichever installer is chosen.
- Every option can sit beside a plain portable zip. Only Velopack generates one (self-updating) for free.
- No option cleans HKCU when a *portable* copy is simply deleted.

### Cited Findings
- **Store MSI/EXE requirements** ([Microsoft Learn: App package requirements for MSI/EXE](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/app-package-requirements)):
  - an HTTPS direct download URL;
  - .msi or .exe only;
  - "The binary and all of its Portable Executable (PE) files must be digitally signed with a code signing certificate that chains up to a certificate issued by a Certificate Authority (CA) that is part of the Microsoft Trusted Root Program";
  - a versioned URL whose binary "must not change after submission";
  - silent install required (a UAC dialog is allowed);
  - "standalone installer and is not a downloader stub/web installer";
  - no bundled unrelated software;
  - EXE/MSI has been allowed since June 2021;
  - Win32 package versioning is managed by the installer, not the Store.
- **Submission page:** "Installer parameters: Support for silent install is required"; the app type is EXE or MSI ([Microsoft Learn: Create an app submission for MSI/EXE](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/create-app-submission)).
- **Certification** checks silent install with no visible UI ([Microsoft Learn: app certification process](https://docs.microsoft.com/en-us/windows/uwp/publish/msiexe/the-app-certification-process)).
- **API:** a Store submission API exists for MSI/EXE after the first manual submission ([Microsoft Learn: Store submission API](https://learn.microsoft.com/en-us/windows/apps/publish/store-submission-api)).
- **ProgID guidance** ([Microsoft Learn: Programmatic Identifiers](https://learn.microsoft.com/en-au/windows/win32/shell/fa-progids); [Default Programs](https://learn.microsoft.com/windows/win32/shell/default-programs); [How to register a file type for a new application](https://learn.microsoft.com/en-us/windows/win32/shell/how-to-register-a-file-type-for-a-new-application)):
  - remove ProgID values on uninstall;
  - leaving the extension-to-ProgID mapping is tolerated, since unregistered ProgIDs are ignored;
  - use versioned ProgIDs.
- **Runner image:** the `windows-2025` image has Inno Setup 6.7.1 and WiX 3.14, and no NSIS ([runner image readme](https://github.com/actions/runner-images/blob/main/images/windows/Windows2025-Readme.md)).

### Inferences
- **Portable zip:** with Inno, WiX or NSIS, produce the zip as a separate CI step (`Compress-Archive` of the publish folder). Velopack's `vpk pack` emits a Portable zip that can also self-update.
  - A portable copy shouldn't write HKCU associations by default; at most an explicit "register" command that also offers "unregister". Otherwise deleting the folder leaves dangling HKCU keys.
- **HKCU `RegisteredApplications`:** the Default Programs doc describes the HKLM `RegisteredApplications` key. Per-user registration under `HKCU\Software\RegisteredApplications` is widely used by per-user installers and appears in Settings > Default apps, but **I did not find it documented** in this session. Treat it as inferred.
- **winget:** winget manifests accept Inno, NSIS (nullsoft), WiX/MSI, MSIX and generic EXE installers with silent switches, so any option here could be submitted. Not verified this session.
- **SmartScreen and signing:** a code-signing certificate is required for the Store EXE/MSI route and strongly advised for direct downloads. Azure Artifact Signing is the cheapest path, but individual eligibility is limited to the USA and Canada. Elsewhere, an OV certificate or the Store-signed MSIX route are the fallbacks.

### Gaps
- I couldn't verify the installers used by ShareX or Files App. Only PowerToys (WiX/Burn, per-user variant) is sourced.
- I did not source winget's installer-type rules or per-user RegisteredApplications documentation.
- I didn't fetch SignPath (free OSS signing) eligibility. It is a possible free-signing route for OSS projects, but unverified.

### Comparison table (facts per cited findings above; effort and fit are inference)

| Option (late 2026) | Per-user, no admin | HKCU .m3u association + uninstall cleanup | Silent (Store/winget) | Portable zip | Auto-update | GitHub Actions build | Licence/cost | Effort / fit |
|---|---|---|---|---|---|---|---|---|
| **Inno Setup 7.1.1 / 6.7.4** | Yes: `PrivilegesRequired=lowest`; HKA→HKCU, auto constants→user folders | `[Registry] Root: HKA` + `uninsdeletekey`; `ChangesAssociations` notifies the shell (inferred) | `/VERYSILENT` (inferred standard) | Separate zip step | None built in (DIY) | **IS 6.7.1 preinstalled on windows-2025**; call ISCC; IS7 needs an install step | Permissive licence text; download page asks commercial users to buy or donate | **Low-medium. Best fit for a first installer** |
| **WiX v6/v7 (MSI)** | Yes: `Scope="perUser"` (InstallPrivileges limited) or `perUserOrMachine` | MSI removes component registry on uninstall (cleanest) | `msiexec /qn` | Separate zip step | None (DIY) | `WixToolset.Sdk` NuGet / `wix` dotnet tool; runner has only v3.14; v7 needs `-acceptEula wix7` | MS-RL; OSMF for orgs over $10k revenue; v7 enforces EULA | **High** (harvesting 300 MB, MSI rules). Good if MSI is mandatory |
| **NSIS 3.11** | Yes: `RequestExecutionLevel user` / MultiUser.nsh | Hand-written WriteReg/DeleteReg + manual SHChangeNotify | `/S` (used by Tauri for Store) | Separate zip step | None (DIY) | **Not on runner**: install per run | zlib-style free | Medium. No advantage over Inno for .NET |
| **Velopack (vpk)** | Yes: `%LocalAppData%\{packId}` (Setup.exe), or MSI `--instLocation PerUser` | **App code in `--veloapp-install/uninstall` hooks** (30 s); target the root stub exe | `Setup.exe --silent`; MSI `/qn` | **Generated (self-updating)** | **Yes: GitHub Releases, delta nupkgs** | `dotnet tool install vpk`; pack, then upload to GitHub (deltas need the prior release) | Free OSS | Medium. **Best fit once auto-update is wanted**; Store use of Setup.exe unverified |
| **MSIX (sideload)** | Per-user by design (inferred) | Manifest `FileTypeAssociation`, not HKCU; removed with the package (inferred) | `Add-AppxPackage`; App Installer | Separate zip | App Installer (not verified) | MSBuild/winapp CLI + signing action | Cert must chain to a trusted root: OV $300-500/yr or Artifact Signing ~$10/mo (limited eligibility); Store MSIX signed free | High. Changes the app to packaged; Store-only candidate later |
