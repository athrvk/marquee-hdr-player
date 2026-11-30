# MSIX packaging for Marquee (unpackaged, self-contained WinUI 3 / Windows App SDK 1.8 / .NET 10)

Research date: 2026-12-01. Most Microsoft Learn pages cited were revised in 2026 (their `ms.date` is given where it matters). Paths are written generically, as `%LOCALAPPDATA%\Packages\<PFN>\LocalCache\...`, where `<PFN>` is the package family name.

## 1. What MSIX is: identity, packaging models, full trust, containerization (file system and registry virtualization), file type associations and default apps

### Takeaway
MSIX is Windows' package format and installer. Its main purpose is to give an app **package identity**. A WinUI 3 app packaged as MSIX runs as a full-trust (`mediumIL`) "packagedClassicApp", but it is still **virtualized**:
- **New files and folders under `%LOCALAPPDATA%` / `%APPDATA%`** go to a private per-package location. The app sees them merged with the real AppData, but other processes don't.
- **All HKCU writes** go to a private hive that only the app sees.
- **The install directory** is read-only.

File associations move from registry writes to a manifest declaration (`uap:FileTypeAssociation`). The app still can't make itself the default handler; the user has to choose it in the Windows UI.

### Cited Findings
**Packaging models**
- There are three models:
  - **Packaged (MSIX):** package identity, MSIX replaces the installer, Store eligible.
  - **Packaging with external location (sparse):** package identity, you keep your own installer.
  - **Unpackaged:** no identity; MSI/EXE/xcopy.
  — [Packaging overview (ms.date 2026-08-29)](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/packaging/)
- Features that require identity include background tasks, push notifications, share targets, context-menu extensions, "manifest-based file type and protocol associations", and the Windows AI APIs. Unpackaged apps "remain fully unrestricted in terms of API surface, file system access, registry access, elevation, and process model." — [Packaging overview](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/packaging/)
- Packaging with external location was introduced in Windows 10 2004 (build 19041). A small signed identity package is registered against your existing install folder: `uap10:AllowExternalContent`, an `Application` with `uap10:TrustLevel="mediumIL"` and `uap10:RuntimeBehavior="win32App"`, plus an `<msix>` element in the exe's side-by-side manifest. It is registered with `Add-AppxPackage -ExternalLocation` or `PackageManager.AddPackageByUriAsync` with `ExternalLocationUri`. Microsoft's template declares `runFullTrust` and `unvirtualizedResources`. — [Grant package identity by packaging with external location (ms.date 2026-10-03)](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/grant-identity-to-nonpackaged-apps)
- To detect at runtime whether the process has identity, use `GetCurrentPackageFullName`. The canonical C#/C++ samples are on the Inside MSIX blog. — [Packaging overview](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/packaging/); [Is This a Packaged Process?](https://devblogs.microsoft.com/insidemsix/is-this-a-packaged-process/)

**App types and trust levels**
- `uap10:RuntimeBehavior` sets the app type:
  - `packagedClassicApp` covers WinUI 3 (Windows App SDK) and Desktop Bridge apps;
  - `win32App` covers other Win32 apps, including those packaged with external location.
- `uap10:TrustLevel="mediumIL"` means full trust. `appContainer` means a lightweight app container.
- `EntryPoint="windows.fullTrustApplication"` is equivalent to `RuntimeBehavior="packagedClassicApp"` with `TrustLevel="mediumIL"`. `win32App` with `appContainer` is not supported.

— [Understanding how packaged desktop apps run on Windows (ms.date 2026-09-30)](https://learn.microsoft.com/en-us/windows/msix/desktop/desktop-to-uwp-behind-the-scenes); [Application element schema](https://learn.microsoft.com/en-us/uwp/schemas/appxpackage/uapmanifestschema/element-application)

**Installation**
- Packages install per-user, by default under `C:\Program Files\WindowsApps\<package_full_name>`.
- "After deployment, package files are marked read-only, and are heavily locked down by the operating system … Windows prevents apps from launching if those files are tampered with."
- Writes inside the package are not allowed.

— [Behind the scenes](https://learn.microsoft.com/en-us/windows/msix/desktop/desktop-to-uwp-behind-the-scenes)

**AppData virtualization (Windows 10 1903+)**
- "All newly created files and folders in the user's AppData folder … are written to a private per-user, per-app location; but merged at runtime to appear in the real AppData location."
- "Modifications to existing files under the user's AppData folder is allowed" in place.
- On open, the OS tries the per-package location first, then the real AppData. If the file is opened from the real location, "no virtualization for that file occurs."
- This applies to Local, Local\Microsoft, Roaming, Roaming\Microsoft and the Start Menu Programs folder.

— [Behind the scenes](https://learn.microsoft.com/en-us/windows/msix/desktop/desktop-to-uwp-behind-the-scenes); [Flexible virtualization, "Default MSIX behavior" table](https://learn.microsoft.com/en-us/windows/msix/desktop/flexible-virtualization)

- "Files in the virtualized location are visible only to the app. … When the app is uninstalled, the virtualized entries are removed." Outside AppData, "the app can write to any location where the user has write access, including other parts of %userprofile%." — [Flexible virtualization](https://learn.microsoft.com/en-us/windows/msix/desktop/flexible-virtualization)
- A WinUI 3 app whose NLog config wrote `LocalApplicationData\logs.txt` found the file under `%LOCALAPPDATA%\Packages\<PFN>\LocalCache\Local\logs.txt`. This came from a search-result summary of a WindowsAppSDK GitHub discussion; I did not fetch the thread directly. — [WindowsAppSDK discussion #2407](https://github.com/microsoft/WindowsAppSDK/discussions/2407)

**Registry virtualization**
- "All writes under HKCU are copied on write to a private per-user, per-app location."
- HKLM\Software from the package's `registry.dat` is merged on read.
- Writes are kept across upgrades and deleted on uninstall.

— [Behind the scenes](https://learn.microsoft.com/en-us/windows/msix/desktop/desktop-to-uwp-behind-the-scenes)

- HKCU run-time writes "go to a separate per-app, per-user private hive … Keys in the virtualized hive are only visible to the app." — [Flexible virtualization](https://learn.microsoft.com/en-us/windows/msix/desktop/flexible-virtualization)

**Opting out of virtualization (`unvirtualizedResources`)**
- The restricted capability `unvirtualizedResources` (Windows 10 1903+) with `desktop6:FileSystemWriteVirtualization=disabled` and/or `desktop6:RegistryWriteVirtualization=disabled` turns virtualization off completely. The prose says "set … to `true`", which contradicts the table and XML sample (`disabled`); the sample is the authoritative form. — [Flexible virtualization](https://learn.microsoft.com/en-us/windows/msix/desktop/flexible-virtualization)
- The `desktop6:FileSystemWriteVirtualization` reference says it is "currently intended to be used only by certain types of desktop PC games that are published by Microsoft and our partners." — [desktop6:FileSystemWriteVirtualization](https://learn.microsoft.com/en-us/uwp/schemas/appxpackage/uapmanifestschema/element-desktop6-filesystemwritevirtualization)
- **Windows 11 and later:** `virtualization:FileSystemWriteVirtualization/ExcludedDirectories` (for example `$(KnownFolder:LocalAppData)\Fabrikam\Widgets`) and `virtualization:RegistryWriteVirtualization/ExcludedKeys` unvirtualize specific paths. Only paths under `%USERPROFILE%\AppData` and keys under HKCU can be declared, and the `unvirtualizedResources` restricted capability is still required. — [Flexible virtualization](https://learn.microsoft.com/en-us/windows/msix/desktop/flexible-virtualization)

**File type associations**
- Declared as `<uap:Extension Category="windows.fileTypeAssociation"><uap3:FileTypeAssociation Name="..."><uap:SupportedFileTypes><uap:FileType>.avi</uap:FileType>…`. The app then appears in **Open with**.
- Verbs can carry `Parameters` such as `"/e &quot;%1&quot;"`. For a full-trust packaged app, the verb passes parameters rather than an Id.
- `MultiSelectModel` can be `Player`, `Document` or `Single`.
- `rescap3:MigrationProgIds` lets the packaged app "inherit file associations" from existing desktop ProgIDs, so users open the packaged app instead of the old desktop version.

— [Integrate your desktop app with Windows using packaging extensions (ms.date 2026-09-27)](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/desktop-to-uwp-extensions)

**Default apps**
- Windows requires defaults to be set through its own system UI. Apps can deep-link to `ms-settings:defaultapps`.
- The `registeredAUMID` parameter is for packaged apps that declare `uap:FileTypeAssociation`/`uap:Protocol`. It may need `MaxVersionTested` of at least 10.0.22000.1817 on Windows 11 21H2, or 10.0.22621.1555 on 22H2.
- Admins can set defaults with the `ApplicationDefaults/DefaultAssociationsConfiguration` policy.

— [Default apps platform](https://learn.microsoft.com/en-us/windows/apps/develop/windows-integration/default-apps-platform); [Launch default apps settings](https://learn.microsoft.com/windows/uwp/launch-resume/launch-default-apps-settings). These came from search-result summaries; I did not fetch the pages in full.

### Inferences
- A WinUI 3 single-project MSIX is `packagedClassicApp` + `mediumIL`. The flexible-virtualization "Default MSIX behavior" table describes Centennial/Desktop Bridge apps, and the #2407 report shows WinUI 3 logs landing in `LocalCache\Local`. Together these strongly indicate that **full-trust packaged WinUI 3 apps are virtualized** for AppData and HKCU. "Full trust" means no AppContainer sandbox; it does not mean no virtualization.
- Apps packaged with external location (`win32App`) are probably **not** virtualized. Microsoft's template declares `unvirtualizedResources`, and the identity manifest "doesn't alter the app's runtime behavior". This is inferred, not stated as a rule.
- Marquee's current HKCU self-registration (ProgID, `OpenWithProgids`, `Capabilities`, `RegisteredApplications`) would **silently stop working** when packaged. The writes succeed but go to the private hive, so Explorer and ShellExecute (`cmd /C start playlist.m3u`) never see them. It has to be replaced by a manifest `uap:FileTypeAssociation` for `.m3u`/`.m3u8`.

### Gaps
- I found no explicit Microsoft statement of the form "`packagedClassicApp` + `mediumIL` ⇒ virtualized". The "applies only to virtualized apps" wording in the behind-the-scenes doc is ambiguous. The conclusion above rests on the flexible-virtualization table and the community report.
- It is unclear whether the "new files are redirected" rule also applies to new files created inside an **existing real** subfolder (for example a pre-existing `%LOCALAPPDATA%\Marquee\logs\`). The docs list only the top-level folders. Test it.

## 2. What changes to make for this WinUI 3 app: WindowsPackageType, single-project MSIX, manifest, self-contained Windows App SDK in MSIX, signing, App Installer, CI, bundles

### Takeaway
Switching from `WindowsPackageType=None` to single-project MSIX means:
- removing `None`;
- adding a `Package.appxmanifest` with identity, `runFullTrust`, and the `.m3u`/`.m3u8` association;
- building with `GenerateAppxPackageOnBuild`.

Self-contained Windows App SDK is **explicitly supported inside MSIX**: no framework-package dependency and no Bootstrapper. The hard part is **signing**. Sideloaded MSIX must chain to a cert the machine trusts. Self-signed certs are impractical for the public. Azure Artifact Signing is for individuals only in the US and Canada. OV certs cost $150–300 a year and need an HSM. SignPath Foundation is free for OSS. The Store signs MSIX for free.

### Cited Findings
**Self-contained Windows App SDK inside MSIX**
- Set `<WindowsAppSDKSelfContained>true</WindowsAppSDKSelfContained>`. "For packaged, packaged-with-external-location, and unpackaged apps, these app-local Framework binaries don't require a Framework MSIX dependency or Bootstrapper initialization." — [Self-contained deployment guide (ms.date 2026-11-18)](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)
- "If your app is packaged … the Windows App SDK dependencies will be included as content inside the MSIX package. Deploying the app still requires registering the MSIX package like any other packaged app." — [Self-contained guide](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)
- .NET apps must also be published self-contained. `dotnet publish` "cannot produce a single-file EXE for WinUI 3 apps." — [Self-contained guide](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)
- `WindowsAppSdkUndockedRegFreeWinRTInitialize` defaults to true only when `WindowsAppSDKSelfContained=true` **and** `WindowsPackageType=None` **and** the output is an exe. Unpackaged self-contained apps need it; packaged apps don't, because the manifest provides activation. — [Self-contained guide](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)
- App Lifecycle supports self-contained deployment. "Packaged apps declare activation registrations in their package manifest, rather than calling the registration methods of ActivationRegistrationManager." — [Self-contained guide](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)
- A framework-dependent app instead needs the Framework package dependency, established statically in the manifest (packaged) or through the Bootstrapper (unpackaged). — [App lifecycle overview (ms.date 2026-11-18)](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/applifecycle/applifecycle)

**Building in CI**
- The official GitHub Actions workflow for a packaged WinUI app:
  - `msbuild <sln> /p:Configuration=Release /p:Platform=x64 /p:UapAppxPackageBuildMode=SideloadOnly /p:AppxBundle=Never /p:PackageCertificateKeyFile=<pfx> /p:AppxPackageDir=Packages\ /p:GenerateAppxPackageOnBuild=true`;
  - the PFX is stored as a base64 repo secret (`BASE64_ENCODED_PFX`) and decoded at build time, then deleted.
- For Store uploads: `/p:AppxBundlePlatforms="x86|x64" /p:AppxBundle=Always /p:UapAppxPackageBuildMode=StoreUpload /p:AppxPackageSigningEnabled=false`, which produces `.msixupload`.
- The prerequisite is a single-project MSIX app.
- The doc's samples still use `.NET 8.0.x`.

— [Set up continuous integration for your WinUI app (ms.date 2026-08-30)](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/ci-for-winui3)

- Microsoft's signing guide shows the `azure/trusted-signing-action` GitHub Action for MSIX. The service was renamed **Azure Artifact Signing** (formerly Trusted Signing). This came from a search summary. — [Sign MSIX package guide](https://learn.microsoft.com/windows/msix/package/sign-msix-package-guide)
- For identity packages: `MakeAppx.exe pack /o /d <dir> /p <out>.msix`, then `SignTool.exe sign /fd SHA256 /a /f <pfx> /p <pw> <msix>`. The manifest `Publisher` must match the cert `Subject`. A self-signed cert has to be in `Cert:\CurrentUser\TrustedPeople` (or `LocalMachine\TrustedPeople`, which needs elevation), otherwise install fails with `CERT_E_UNTRUSTEDROOT` (0x800B0109). — [Grant identity (manual)](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/grant-identity-to-nonpackaged-apps)

**Signing options**

| Option | Cost | Notes |
|---|---|---|
| Store MSIX | Free | Microsoft re-signs; "No warnings" |
| Azure Artifact Signing | ~$9.99/month | Organizations: US, Canada, EU, UK. Individuals: **US and Canada only**. SmartScreen reputation builds over time |
| OV certificate | $150–300/year | Needs an HSM or hardware token since June 2023 |
| EV certificate | $400+/year | No longer bypasses SmartScreen (changed in 2024) |
| Self-signed | Free | "Blocks installation for public users" |
| SignPath Foundation | Free | For qualifying open-source projects |

— [Code signing options (ms.date 2026-10-29)](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options)

**App Installer and updates**
- An `.appinstaller` XML file (Windows 10 1709+) points at the package and its update settings. The user opens the `.appinstaller` file, and later updates are delivered by editing that file. Hosting over https, http or smb is supported.
- For GitHub Releases:
  - keep identity and publisher consistent;
  - use HTTPS asset URLs that return the actual files;
  - keep the `.appinstaller` URL stable;
  - bump the versions on each release.
- "Publishing a standalone .msix or .msixbundle file in a GitHub release does not, by itself, configure automatic updates."

— [App Installer file overview (ms.date 2026-11-04)](https://learn.microsoft.com/en-us/windows/msix/app-installer/app-installer-file-overview)

- "The `ms-appinstaller:` URI protocol is disabled by default as of December 2023". Link straight to the `.appinstaller` file instead. Admins can re-enable it with the `EnableMSAppInstallerProtocol` Group Policy. — [App Installer file overview](https://learn.microsoft.com/en-us/windows/msix/app-installer/app-installer-file-overview); [MSRC: Microsoft addresses App Installer abuse](https://msrc.microsoft.com/blog/2023/12/microsoft-addresses-app-installer-abuse/)
- Side-by-side with a legacy installer: "Plan an explicit settings/data migration … because package identity and storage locations differ between MSIX and MSI/EXE installs." — [Packaging overview](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/packaging/)

### Inferences

#### Concrete change list for Marquee (MSIX build)
1. **Project file**
   - Remove `WindowsPackageType=None`, or make it conditional.
   - Keep `WindowsAppSDKSelfContained=true` and SelfContained .NET.
   - Add `Package.appxmanifest`, which the single-project MSIX tooling generates.
   - Set `GenerateAppxPackageOnBuild`, `AppxBundle` and `UapAppxPackageBuildMode` in CI.
   - Pin `RuntimeIdentifier` win-x64; produce an x64-only package, or a bundle if ARM64 is ever added.
2. **Manifest**
   - `Identity`: a Name, and a Publisher that equals the signing cert subject.
   - `Application`: `Executable="Marquee.exe"`, `EntryPoint="$targetentrypoint$"` (the template), or the `runFullTrust`/`windows.fullTrustApplication` equivalent.
   - `rescap:Capability Name="runFullTrust"`.
   - `uap:FileTypeAssociation` with `.m3u` and `.m3u8`, a display name and a logo.
   - Optionally `rescap3:MigrationProgIds` listing Marquee's existing HKCU ProgID, so the MSIX build inherits a default the user already set for the unpackaged build.
   - `TargetDeviceFamily` MinVersion of at least 10.0.19041.0, with `MaxVersionTested` current.
3. **Remove or gate HKCU self-registration.** When packaged it is invisible to the shell, as explained in Q1.
4. **Activation and single instance:** see Q3.
5. **Data paths (logs, HDR-restore record):** see Q4.
6. **Signing and CI**
   - Decide between: the Store (free signing, Store-managed updates); SignPath Foundation (free OSS OV signing, eligibility to be checked); an OV cert with an HSM; or Azure Artifact Signing, which is only possible if the owner qualifies as a US or Canada individual or an eligible organization.
   - Self-signed is suitable only for the owner's own machine.
   - CI needs adapting from the doc's .NET 8 sample to .NET 10. Signing should happen as a separate step after an unsigned build.
7. **Updates:** an `.appinstaller` file hosted as a GitHub Release asset at a stable URL, or Store distribution. Plain `.msix` assets don't auto-update.
8. **Default handler UX:** after install, the user must pick Marquee for `.m3u` in Settings or Open with. A "Make Marquee the default for playlists" button could launch `ms-settings:defaultapps?registeredAUMID=<AUMID>`.

### Gaps
- Exact .NET 10 and Windows App SDK 1.8 MSBuild flags for single-project MSIX in GitHub Actions: the official doc still shows .NET 8. Expect them to carry over, but verify.
- SignPath Foundation's eligibility criteria and process were not researched.
- Whether Azure Artifact Signing's individual-developer eligibility applies to the owner's country is unknown.
- I did not fetch the App Installer update-settings schema (`OnLaunch`, `HoursBetweenUpdateChecks`, `AutomaticBackgroundTask`, `ShowPrompt`, `UpdateBlocksActivation`) in this pass. See [update settings](https://learn.microsoft.com/en-us/windows/msix/app-installer/update-settings).

## 3. Single instance with Windows App SDK AppInstance (FindOrRegisterForKey, RedirectActivationToAsync): does it work packaged and unpackaged?

### Takeaway
Yes, it works in both. The difference is how the file arrives:
- **Packaged** apps get a manifest-declared `.m3u` open as `ExtendedActivationKind.File`, with `IFileActivatedEventArgs.Files`.
- **Unpackaged** apps registered through raw HKCU keys typically get `Launch`, with the path in the command line.

Marquee's `Main`/redirect code and its `AppInstance.Activated` handler need to handle **both** kinds.

### Cited Findings
- The app lifecycle API "brings support for UWP-style rich activation behavior to all apps, packaged and unpackaged alike." — [Rich activation (ms.date 2026-11-18)](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/applifecycle/applifecycle-rich-activation)
- Unpackaged apps support `Launch`, `File`, `Protocol` and `StartupTask`. `File` happens when "an app that has registered for a file type" is opened through ShellExecute, `LaunchFileAsync` or the command line. Unpackaged apps register with `ActivationRegistrationManager.RegisterForFileTypeActivation`, or "using the traditional method of writing registry keys." — [Rich activation](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/applifecycle/applifecycle-rich-activation)
- "Packaged apps that use the Windows App SDK support all 44 of UWP's activation kinds … Packaged apps will always receive activation event arguments in their AppInstance.Activated event handler, and also have the option of calling AppInstance.GetActivatedEventArgs." "Packaged apps can register for additional activation kinds via entries in their application manifest." — [Rich activation](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/applifecycle/applifecycle-rich-activation)
- "Unlike UWP, the Windows App SDK Launch activation kind includes command line launches." Activation registrations are per-user. — [Rich activation](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/applifecycle/applifecycle-rich-activation)
- **The documented single-instance pattern:**
  - define `DISABLE_XAML_GENERATED_MAIN`;
  - in a custom `[STAThread] Main`, call `AppInstance.GetCurrent().GetActivatedEventArgs()` then `AppInstance.FindOrRegisterForKey("key")`;
  - if `!keyInstance.IsCurrent`, call `RedirectActivationToAsync(args)` on a worker thread while the STA thread waits in `CoWaitForMultipleObjects`, then `SetForegroundWindow` on the first instance;
  - otherwise subscribe to `keyInstance.Activated` and call `Application.Start`.
  - The how-to tests it by deploying (packaged).
  — [Single-instanced WinUI app with C# (ms.date 2026-09-10)](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/applifecycle/applifecycle-single-instance)
- "App Lifecycle supports self-contained deployment." — [Self-contained guide](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)
- For full-trust packaged apps, FTA verbs can specify `Parameters="&quot;%1&quot;"` (command-line parameters), and `MultiSelectModel="Player"` passes all selected files to one activation as arguments. — [Packaging extensions](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/desktop-to-uwp-extensions)

### Inferences
- Marquee already uses a single-instance mechanism (the brief says a second launch passes its file over). If that is AppInstance, it carries over to MSIX unchanged. What changes is the activation **payload**:
  - add a branch for `ExtendedActivationKind.File` that reads `((IFileActivatedEventArgs)args.Data).Files[0].Path`;
  - keep the existing `Launch` command-line branch for the unpackaged build and for manual CLI launches (`Marquee.exe <url>`).
- If Marquee uses a named mutex or pipe rather than AppInstance, that also still works: full-trust packaged apps run at medium IL. Note that `uap16`/`uap17:BaseNamedObjectsIsolation` (opt-in, default none) would isolate named objects per package if ever enabled. — [Application element](https://learn.microsoft.com/en-us/uwp/schemas/appxpackage/uapmanifestschema/element-application)
- Microsoft's how-to calls `SetForegroundWindow` on the existing instance. Foreground-lock rules still apply, so the receiving instance should also activate its own window in `Activated`. That is general Win32 behaviour, not MSIX-specific.

### Gaps
- When a packaged app is file-activated through a manifest FTA, does the file path **also** appear in `Environment.GetCommandLineArgs()`? It may depend on whether the verb sets `Parameters`. I found no definitive doc. Test it on a real MSIX build.
- Behaviour of `RedirectActivationToAsync` when the first instance is a different packaging mode (unpackaged running, MSIX launched): the keys are per-app and almost certainly not shared, so two instances could coexist. Untested.

## 4. Known issues and limits for Marquee's needs under MSIX full trust: HDR display-config toggling, Media Foundation with Store codecs, FFmpeg DLL loading, logs and the HDR-restore file, MediaPlayerElement/HDR

### Takeaway
Nothing found says MSIX full trust blocks the parts of Marquee most likely to break: Win32 `DisplayConfigSetDeviceInfo` HDR toggling, Media Foundation using Store-installed HEVC/DV/DD+ codecs, and loading FFmpeg DLLs from the install folder. But I also found **no positive evidence**, so treat all three as unverified until the owner acceptance checks pass on an MSIX build.

The concrete, documented breakage is **AppData virtualization**:
- logs and the HDR-restore record written to `%LOCALAPPDATA%\Marquee\...` land in `%LOCALAPPDATA%\Packages\<PFN>\LocalCache\Local\Marquee\...`;
- they are invisible to any process outside the package, including the unpackaged build and the repo's `run-marquee` log reader;
- they are **deleted on uninstall**.

### Cited Findings
- Packaged apps' DLL search order "includes packages in the package dependency graph if the packages have execution rights … main, optional and framework packages". — [Packaging extensions](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/desktop-to-uwp-extensions)
- The package install folder is read-only and tamper-protected. — [Behind the scenes](https://learn.microsoft.com/en-us/windows/msix/desktop/desktop-to-uwp-behind-the-scenes)
- AppData new-file redirection, read fallback to real AppData, in-place modification of existing files, visibility only to the app, and removal on uninstall: see Q1. — [Flexible virtualization](https://learn.microsoft.com/en-us/windows/msix/desktop/flexible-virtualization); [Behind the scenes](https://learn.microsoft.com/en-us/windows/msix/desktop/desktop-to-uwp-behind-the-scenes)
- Writes outside AppData (other parts of `%USERPROFILE%`, anywhere the user can write) are not virtualized. — [Flexible virtualization](https://learn.microsoft.com/en-us/windows/msix/desktop/flexible-virtualization)
- Windows 11 `virtualization:ExcludedDirectory` can unvirtualize a specific AppData subfolder such as `$(KnownFolder:LocalAppData)\Marquee`, but it requires the `unvirtualizedResources` restricted capability. — [Flexible virtualization](https://learn.microsoft.com/en-us/windows/msix/desktop/flexible-virtualization)
- An unverified third-party report says `ExcludedDirectories` was ignored on Windows 10 19045 but honoured on build 20348. The schema reference gives 20348 as the minimum. — [claudeissues.com mirror (third-party, low reliability)](https://claudeissues.com/issue/85693-bug-cowork-windows-10-msix-claude-3p-write-virtualization-exclusion-only-declare); [virtualization:ExcludedDirectory schema](https://learn.microsoft.com/en-us/uwp/schemas/appxpackage/uapmanifestschema/element-virtualization-excludeddirectory)
- Store codec packs (HEVC, VP9, AV1 and others) are "codec components packaged as Store apps". The manifest extension `uap4:MediaCodec` lets an app install codecs from the Store. Web Media Extensions "extends the base media platform in Windows, so the formats will be available to Windows apps and Microsoft Edge." — [uap4:MediaCodec](https://learn.microsoft.com/en-us/uwp/schemas/appxpackage/uapmanifestschema/element-uap4-mediacodec); [Edge blog on Web Media Extensions](https://blogs.windows.com/msedgedev/?p=21939). These came from search-result summaries.
- A Stack Overflow thread reported "access denied" activating the MF HEVC decoder from a desktop app. A commenter said the codec "is packaged as a Windows Store library and is available to desktop applications via COM based bridge" and suggested packaging; the thread had no accepted answer. — [SO 61963327 mirror](https://windows-hexerror.linestarve.com/q/so61963327-access-denied-when-activating-media-foundations-hevc-decoder) (community, low reliability)
- A Plex forum anecdote blames HDR switching problems on Windows 11 24H2 on the "Automatically manage color for apps" setting. It is not packaging-related, but it is a confounder when testing. — [Plex forum](https://forums.plex.tv/t/hdr-switching-broken-in-windows-11-24h2/899883) (third-party anecdote)

### Inferences

#### Risk list for Marquee under MSIX (highest first)
1. **HDR-restore record (crash-safe restore).**
   - Written at `%LOCALAPPDATA%\Marquee\...` by a packaged build, the record goes to the package's private LocalCache. The *same packaged app* still finds it on the next launch, because reads check the private location first. So crash-restore-on-next-launch still works within one packaging mode.
   - It breaks in three cases:
     - (a) any out-of-package helper or the unpackaged build looks for it;
     - (b) the user **uninstalls** after a crash that left HDR on, because the record is deleted and nothing restores HDR;
     - (c) both builds are installed, so each has a separate record.
   - Fix options:
     - use `ApplicationData.Current.LocalFolder` explicitly when packaged, so the location is clear even though it is still per-package;
     - write the record outside AppData (for example under `%USERPROFILE%`), which is unvirtualized but unusual and clutters the profile;
     - use `ExcludedDirectory` with `unvirtualizedResources`; this is Windows 11 only, and the restricted capability needs Store justification and is described as intended for games.
2. **Logs.**
   - `%LOCALAPPDATA%\Marquee\logs` would move to `%LOCALAPPDATA%\Packages\<PFN>\LocalCache\Local\Marquee\logs`.
   - The `run-marquee` skill, AGENTS.md ("Logs go to `%LOCALAPPDATA%\Marquee\logs\`") and any user instructions would need updating, or Marquee should resolve and print the real path. Logs are also wiped on uninstall.
3. **HKCU `.m3u` registration** is invisible to the shell when packaged (see Q1). Without the manifest FTA, Stremio's `cmd /C start playlist.m3u` would not reach the MSIX Marquee.
4. **Display-config HDR toggling.** `QueryDisplayConfig`, `DisplayConfigGetDeviceInfo` and `DisplayConfigSetDeviceInfo` (`SET_ADVANCED_COLOR_STATE` / `SET_HDR_STATE`) are user32 calls that need no elevation. A full-trust `mediumIL` packaged process has the same Win32 surface as unpackaged, so this is *expected* to work. There is no documented MSIX restriction, and no positive confirmation either.
5. **Media Foundation and Store codecs (HEVC, Dolby Vision extension, Dolby DD+ decoder for PC OEMs).** The codec packs are packages themselves. Packaged apps such as Windows Media Player and Movies & TV consume them, so a packaged Marquee is *expected* to resolve them at least as well as unpackaged, possibly better given the COM-bridge comment. Unverified for `MediaStreamSource` + `MediaPlayer` with DV `dvhe` subtypes and compressed E-AC-3 passthrough in an MSIX WinUI 3 app.
6. **FFmpeg DLLs.** Loading from the package folder (next to the exe) works under the documented DLL search order. Anything that **writes** next to the exe (caches, config, extracted DLLs) will fail, because the install folder is read-only. Audit FFmpeg.AutoGen's root-path setup, which should be read-only.
7. **MediaPlayerElement HDR composition in packaged WinUI.** No packaging-specific issue found. Expected to be identical, since it is the same WinUI and DWM path.
8. **Acceptance:** before committing to MSIX, run the repo's owner acceptance checks (DV logo on OSD, Atmos objects by ear, auto-HDR on/off/crash-restore, overlays, seek, stall) against a sideloaded MSIX build. Owner rule: no automated HDR toggling in tests.

### Gaps
- **No source found** (Microsoft docs, WindowsAppSDK issues or forums) on `DisplayConfigSetDeviceInfo` / Advanced Color toggling from MSIX-packaged apps. The searches returned nothing relevant.
- **No source found** confirming or denying Store codec extensions (HEVC, DV, Dolby DD+ decoder) via Media Foundation in MSIX-packaged *desktop* (WinUI 3 full-trust) apps specifically.
- Whether files created in an *existing real* AppData subfolder (left by a previous unpackaged install) are redirected or written in place is ambiguous. Test it.
- Whether the Store would approve `unvirtualizedResources` for a media player was not researched. The desktop6 doc's "intended … only by certain types of desktop PC games" wording suggests it is hard to justify.

## 5. Can one codebase support both an unpackaged build (zip/installer) and MSIX, and what conditional code does that need?

### Takeaway
Yes. `WindowsAppSDKSelfContained` works in both modes, and App Lifecycle and AppInstance work in both. A dual build needs:
- a build-time switch on `WindowsPackageType`;
- a runtime "am I packaged?" check (`GetCurrentPackageFullName`) that gates HKCU self-registration, the choice of data paths, and the default-app UX;
- activation handling for both `Launch` and `File`.

The two installs keep **separate data and registrations**.

For Marquee specifically, MSIX buys only install, uninstall and auto-update UX, plus Store eligibility. Marquee uses none of the identity-gated features (notifications, share targets, background tasks, AI APIs). In return it costs virtualization rework and an ongoing signing cost.

### Cited Findings
- Framework-dependent vs self-contained "is independent of packaging". — [Packaging overview](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/packaging/)
- Self-contained works for packaged, external-location and unpackaged apps. `WindowsAppSdkUndockedRegFreeWinRTInitialize` turns on automatically only when `WindowsPackageType=None`. — [Self-contained guide](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)
- In CI, unpackaged builds drop the `/p:Appx*` arguments and use `msbuild /t:Publish` or `dotnet publish`; packaged builds use `/p:GenerateAppxPackageOnBuild=true`. — [CI for WinUI](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/ci-for-winui3)
- Detect identity at runtime with `GetCurrentPackageFullName`. — [Packaging overview](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/packaging/); [Inside MSIX: Is this a packaged process?](https://devblogs.microsoft.com/insidemsix/is-this-a-packaged-process/)
- Unpackaged apps register activations by API or registry; packaged apps register them in the manifest. — [Rich activation](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/applifecycle/applifecycle-rich-activation)
- `MigrationProgIds` lets the packaged app take over file associations from the desktop version's ProgIDs. — [Packaging extensions](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/desktop-to-uwp-extensions)
- Side-by-side MSIX and MSI/EXE installs need explicit data migration, because storage locations differ. — [Packaging overview](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/packaging/)
- **Packaging with external location as a middle path:** identity plus your own installer. It needs a signed identity package (trusted cert) registered by the installer. Not needed unless identity-gated features are wanted. — [Grant identity](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/grant-identity-to-nonpackaged-apps)
- The Store also accepts unpackaged apps through MSI/EXE submission, which needs a silent-install MSI/EXE signed by a Trusted Root CA. The Store does not push updates for that path. — [Packaging overview](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/packaging/); [Code signing options](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options)

### Inferences

#### Conditional code and build switches for a dual build
1. **Build**
   - An MSBuild property, for example `-p:MarqueePackaging=Msix|None`, selects `WindowsPackageType` (unset or `MSIX` vs `None`) and includes `Package.appxmanifest` only for MSIX.
   - Keep `WindowsAppSDKSelfContained=true` in both.
   - Two CI jobs: `dotnet publish` (zip) and msbuild `GenerateAppxPackageOnBuild` (MSIX), followed by a signing step.
2. **Runtime identity check**
   - `bool IsPackaged = GetCurrentPackageFullName(ref len, null) != APPMODEL_ERROR_NO_PACKAGE`.
   - Use it to gate:
     - **HKCU ProgID, OpenWithProgids, Capabilities and RegisteredApplications self-registration:** unpackaged only. When packaged, skip it (it would only write to the private hive) and rely on the manifest FTA.
     - **The "set as default" UX:** packaged builds use `ms-settings:defaultapps?registeredAUMID=…`; unpackaged builds use the existing flow or the generic Settings page.
     - **Data root:** packaged builds use `ApplicationData.Current.LocalFolder`, or accept the LocalCache redirect and log the resolved path; unpackaged builds keep `%LOCALAPPDATA%\Marquee`. Centralize this in one `AppPaths` service and have `--log` print the real log path.
     - **The HDR-restore record path:** same as the data root. On a packaged first run, also check the old unpackaged location, which can be read because reads fall back to real AppData, and honour or migrate any pending restore record.
3. **Activation:** handle `ExtendedActivationKind.File` (packaged FTA) and `Launch` with argv (unpackaged and CLI), both in `Main` and in the redirected `Activated` handler.
4. **Manifest:** include `MigrationProgIds` for Marquee's unpackaged ProgID, so users switching to MSIX keep `.m3u` defaulting to Marquee.
5. **Docs and tooling:** the `run-marquee` skill and AGENTS.md log path become mode-dependent.

#### Strategic read
- Marquee needs **no** package-identity feature. Its distinctive needs (HDR toggling, MF codecs, FFmpeg, HKCU file association for the Stremio hand-off) all work unpackaged today. MSIX adds:
  - **friction:** virtualization, the FTA rewrite, and a mandatory trusted signature, where self-signed is unusable for the public;
  - **benefits:** clean uninstall, App Installer or Store auto-update, and free Store signing with no SmartScreen warnings.
- If distribution is GitHub-only, a signed zip or installer, with an in-app update check, is cheaper. MSIX mostly pays off if the owner wants Microsoft Store distribution, where signing is free and updates are managed.
- One reason to keep the unpackaged build either way: an unpackaged dev build matches the current test, log and acceptance tooling unchanged.

### Gaps
- No real-world report found of a WinUI 3 media player shipping both a zip and an MSIX from one project; the pattern above is assembled from the docs.
- Whether a packaged and an unpackaged Marquee installed side by side would fight over the `.m3u` default (two "Marquee" entries in Open with) was not tested or documented.
