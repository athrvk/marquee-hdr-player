# Marquee M11: the Microsoft Store, as an MSIX

Date: 2026-12-04. **Status: drafted for owner review. The builder check is resolved** (see
[Builder check: resolved](#builder-check-2026-12-04-resolved)). The owner's decisions below are binding, including the S9 ruling
(2026-12-04: the Store copy's auto-HDR is the same as the GitHub copy's). Every other call is in [Rulings](#rulings) as
"orchestrator, owner may override" until the owner confirms it.

This design extends [m5-launch-identity.md](m5-launch-identity.md) (registration, the first-run card, single instance, the release
pipeline) and [m6-local-files.md](m6-local-files.md) (the video-file registration). It aligns with the M10 design
(`docs/design/m10-update-check.md`, on the `m10-update-check` branch), which turns the update check off when packaged and adds dev
variants to `AppPaths`. The research behind it is [../research/distribution.md](../research/distribution.md) and the spike's
verified results, [../research/msix-spike.md](../research/msix-spike.md). Where they differ, the binding
[playback-design.md](playback-design.md) wins unless this document records an owner ruling.

**M11 is built after M9 and M10 merge to `main`** (S16), as M10's O4 does for M9. It touches the same `AppPaths`, the first-run card and
the Release workflow.

Claims checked in the code carry a `file:line` reference. Claims marked *(builder check)* are not checked yet; each one is a build
task's first step or an owner check.

## Intent

Marquee reaches people only through GitHub today: unsigned, with a SmartScreen prompt and a Smart App Control block, and no updates.
The Microsoft Store fixes all three for the people who install from it. The Store signs the package and updates it, and Smart App
Control trusts it. The spike showed that a packaged Marquee keeps what matters: the Store's HEVC, Dolby Vision and DD+ codecs load,
auto-HDR switches both ways, FFmpeg runs from the read-only folder, and single instance works.

M11 makes the repo build a Store-ready MSIX from the same code, settles everything that differs under package identity, and drafts
the listing. It stops where the owner's Partner Center account is needed.

Success:
- A tag's workflow run leaves a `.msixupload` as a workflow artifact, built with the owner's identity from repo variables, and the
  GitHub Release is unchanged.
- After the owner's first submission, a Store install plays Dolby Vision and Atmos from Stremio's "Play" through the manifest file
  association. It keeps its data in its own package folder, and uninstalling it leaves nothing behind.
- A GitHub copy on the same PC behaves exactly as before.

## The owner's decisions (binding)

1. **Two packagings, one codebase.**
   - GitHub keeps shipping the portable zip and the unsigned Inno EXE. There is no MSIX on GitHub.
   - The Store ships an MSIX that the Store signs, so no certificate purchase is needed.
   - Store-only behaviour is gated on package identity (`PackageIdentity.HasIdentity()`, `src/Marquee.Core/Launch/PackageIdentity.cs:13`).
2. **Stop where the owner is needed.** Everything that needs the owner's Partner Center account is an
   [owner step](#owner-steps), not done here. That covers the account and its eligibility from India, the name reservation, the
   identity values, the age rating, and the first submission with its certification notes. The repo builds with **placeholder
   identity values**, which the owner's repo variables replace (S6).
3. **Codecs come from the Store.** The spike confirmed that a packaged Marquee loads the Store's HEVC, Dolby Vision and DD+ codecs,
   and that `SET_HDR_STATE` works from the package. WACK passed overall locally, with 2 optional failures (WinUI winmd GUID
   duplicates, and a "blocked executables" string scan).
4. **Auto-HDR in the Store copy is the same as in the GitHub copy** (2026-12-04, rejecting the proposed S9: "No, same as
   GitHub"). M5 ruling 5 stands unchanged for both packagings: the switch is on by default, shown on the first-run card, and recorded.
   There is no Store-only consent gate and no extra first-run card.

## Goals

| Area | What M11 delivers |
|---|---|
| Manifest | `Package.appxmanifest` with placeholder identity, `runFullTrust`, Windows 11 as the minimum, a file type association for the 2 playlist and 8 video types the registration covers, and a `Marquee.exe` execution alias |
| Build | The same `Marquee.App.csproj`, switched by `-p:MarqueePackaging=Msix`, producing an x64 `.msixupload` with the Windows App SDK self-contained. The default build is unchanged, and that is checked |
| App data | Under identity, `AppPaths` answers from the package's own `LocalState` folder. The shared `%LOCALAPPDATA%\Marquee` is never touched |
| Identity-gated behaviour | Registration off (already), the update check off (M10), the first-run card's default check and Settings link for a packaged app, a separate single-instance key, the first launch's source from File activation |
| CI | An `msix` job in the Release workflow on `v*` tags and `workflow_dispatch`: build, an identity check, WACK (best effort), and the `.msixupload` as a workflow artifact. Never on the GitHub Release |
| Store drafts | `docs/store/` (listing, certification notes, screenshot plan) and `PRIVACY.md`, specified here and written in the build |
| Owner material | A numbered owner checklist and the owner checks after the first Store install |

## Non-goals

- An MSIX, `.appinstaller` or sideload package on GitHub. GitHub stays zip plus Inno (decision 1).
- Code signing for the GitHub builds. That stays an open item, as in M5.
- ARM64, or an `.msixbundle` with several architectures. x64 only.
- Moving or importing a GitHub copy's data (resume points, consent) into the Store copy (S11).
- The Store's EXE route (the same Inno installer listed in the Store). It needs every PE file signed (`distribution.md`).
- In-app purchases, ads, Store ratings prompts, or any Store API beyond identity.
- Writing the listing files themselves. This design specifies them; the build writes them.

## Anti-goals

- **Changing the GitHub builds.** The zip and the installer keep their exact file set and behaviour. The MSIX properties, the
  manifest and its images are conditional on the switch, and a before/after publish comparison proves it (S3).
- **A compile-time Store flavour.** No `#if STORE`. The same `Marquee.dll` and `Marquee.Core.dll` go into both packagings, and
  everything that differs is decided at run time from package identity.
- **The Store copy taking over the GitHub copy's hand-off.** No `MigrationProgIds`, no HKCU writes, no shared single-instance key
  (S5, S8).
- **A Store-only auto-HDR behaviour.** The Store copy switches and restores HDR exactly as the GitHub copy does (decision 4).
- **The owner's identity in the repo.** Name, Publisher and PublisherDisplayName live only in repo variables (S6).
- **An agent installing an MSIX on the owner's PC.** A packaged build declares file associations, and installing it changes the
  owner's "Open with" list. Agents may build the MSIX; only the owner installs it (as in the spike).
- Timing-sensitive tests (AGENTS.md hard rule).

## Where things stand (recon)

- **Identity gate:** `PackageIdentity.HasIdentity()` calls `GetCurrentPackageFullName`
  (`src/Marquee.Core/Launch/PackageIdentity.cs:13-17`). `Program.Main` passes it to `Registration`
  (`src/Marquee.App/Program.cs:69`), whose `EnsureOnLaunch` and `Register` return at once when packaged
  (`src/Marquee.Core/Launch/Registration.cs:73,96`). `Unregister` still restores a pending HDR record first (`:107-108`).
- **Paths:** `AppPaths` has one root, `%LOCALAPPDATA%\Marquee` (`src/Marquee.Core/AppData/AppPaths.cs:17-18`), with logs, resume,
  the Cinemeta cache, the HDR record and the first-run state under it. A grep of `src` finds no other use of `LocalApplicationData`.
  The HDR record reaches `HdrSession` only through `AppPaths` (`src/Marquee.App/App.xaml.cs:40-41`, `Program.cs:149`). So one seam
  covers every file. M9 adds `settings.json`, and M10 adds dev variants (`AppPaths.ForCurrentUser(dev)`) and the `update*` files.
- **The spike's virtualization finding:** writes into an existing `%LOCALAPPDATA%\Marquee` reach the real folder and are shared
  with an unpackaged copy. A folder created by the package is private and is deleted on uninstall (`msix-spike.md`, "Results").
- **First launch, source:** `Main` parses only `args` (`Program.cs:51`). File activation is handled only for a **redirected** launch
  (`src/Marquee.App/SingleInstance.cs:231-236`). For a redirected Launch activation, `ActivationArgs.FromLaunchArguments(raw,
  Unpackaged)` already drops argv[0] only when unpackaged (`SingleInstance.cs:228`).
- **Single-instance key:** `"Marquee"` for Release and `"Marquee-Dev"` for Debug (`Program.cs:25,31`), whatever the packaging.
- **The first-run card's default check** compares the `.m3u` `UserChoiceLatest` or `UserChoice` ProgId with `Marquee.m3u` or
  `Applications\Marquee.exe` (`Registration.cs:130-135`). A manifest association's ProgId is an `AppX…` hash, so under identity the
  check is always false. Step 2 would never get its ✓, and the card would show at every launch until Done.
- **The Settings link** is `ms-settings:defaultapps?registeredAppUser=Marquee` (`src/Marquee.App/MainWindow.xaml.cs:586`). That
  name comes from the HKCU `RegisteredApplications` entry, which a packaged build never writes.
- **Auto-HDR consent:** `App` reads `FirstRun.Load().AutoHdr` into `HdrSession.AutoSwitch` (`App.xaml.cs:43`). It is on by default
  (M5 ruling 5). The card is not shown on a launch that opens a local file (`MainWindow.xaml.cs:611-615`, M6). So a first launch on
  a local HDR file switches HDR before the user has seen the toggle. The owner keeps this for the Store copy too (decision 4); see
  [Auto-HDR](#auto-hdr-the-same-as-the-github-copy) for the certification risk.
- **The project:** `WindowsPackageType=None`, `EnableMsixTooling=true` (for `Marquee.pri`), `WindowsAppSDKSelfContained=true`,
  `SelfContained=true`, and `TargetPlatformMinVersion` 10.0.19041.0 (`src/Marquee.App/Marquee.App.csproj:10-15`,
  `Directory.Build.props:4`). The README asks for Windows 11, x64.
- **The spike's prototype** (`spike-msix`, b1d8384) set `WindowsPackageType=MSIX`, `GenerateAppxPackageOnBuild=true`,
  `AppxPackageSigningEnabled=false`, `AppxBundle=Never` and an `AppxPackageDir`, and added `PackageAssets\*.png` as Content. Its
  manifest had placeholder identity, `MinVersion` 10.0.19041.0, `MaxVersionTested` 10.0.26100.0, `runFullTrust`, a
  `uap5:AppExecutionAlias`, and no file types. It kept the Windows App SDK self-contained. Its exact build, sign and WACK commands
  were not recorded.
- **The icon:** `src/Marquee.App/Assets/Marquee.ico` holds frames from 16 to 256 px. There is no larger master.
- **The Release workflow** (`.github/workflows/release.yml`) has a `test` job on `windows-2025`, and a `release` job on `v*` tags
  that publishes, zips, runs ISCC, and drafts the GitHub Release. `workflow_dispatch` runs only `test`.
- **M10:** packaged builds are classified Packaged and never check, never show the update UI, and never read or write the update
  files. The first-run card's update row is hidden on packaged builds ("M11 builds the Store's own card").

## Approaches

### How the MSIX is built

| | Approach | Trade-off | Verdict |
|---|---|---|---|
| 1 | **The same csproj, switched by an MSBuild property** (`-p:MarqueePackaging=Msix`), single-project MSIX | One project and one set of binaries. This is the Windows App SDK's supported single-project path, and it is what the spike built. The MSIX properties sit in one conditional group, so the default build is untouched, which a publish comparison proves | **Chosen** (S2) |
| 2 | A Windows Application Packaging Project (`.wapproj`) | The older route. It needs Visual Studio's MSBuild, not the `dotnet` CLI, and adds a second project to keep in step. It buys nothing over 1 for one app | Rejected |
| 3 | A second csproj (`Marquee.Store.csproj`) linking the same sources | Two project files that drift. A Store flavour invites `#if STORE` | Rejected |

### Where the packaged app keeps its data

| | Approach | Trade-off | Verdict |
|---|---|---|---|
| 1 | **The package's own folder** (`ApplicationData.Current.LocalFolder`, `…\Packages\<family>\LocalState`) through `AppPaths` | The same on every PC, whether or not a GitHub copy came first. Private to the Store copy and deleted on uninstall, which is what Store policy 10.2.7 ("cleanly uninstall") wants. Logs are still plain files any user can open. The cost: a GitHub user moving to the Store starts with no resume points, and an uninstall after a crash that left HDR on strands the display (see [App data](#app-data-in-the-package)) | **Chosen** (S10) |
| 2 | Accept sharing `%LOCALAPPDATA%\Marquee` | It behaves differently by PC history: shared when a GitHub copy came first, private and deleted on uninstall when not (the spike). Two copies would race on the same resume and HDR files with no cross-process lock (`docs/open-items.md`, auto-HDR). It also contradicts M10, which keeps packaged builds away from the shared files | Rejected |
| 3 | Unvirtualize `%LOCALAPPDATA%\Marquee` (`desktop6:FileSystemWriteVirtualization` with excluded folders) | Always shared, so there's no data loss on a move. But it is a restricted capability that the docs describe as meant for certain games, it adds a certification justification, and it has every sharing problem of 2 | Rejected |
| 4 | 1, plus a one-time import of the GitHub copy's `resume.json` | Nicer for people who move. But it means a cross-copy read, a merge rule and its tests, for a one-time convenience | Not now (S11); an open item |

### How the Stremio hand-off reaches the packaged app

| | Approach | Trade-off | Verdict |
|---|---|---|---|
| 1 | **A manifest file type association**, with `"%1"` as the command-line parameters, plus a File-activation fallback in `Main` | It is the documented way, and the only one Windows' default-apps machinery sees from a package. The user picks the default in Settings, as today | **Chosen** (S4) |
| 2 | 1, plus `MigrationProgIds` naming `Marquee.m3u` and `Marquee.video` | A GitHub user moving to the Store could keep their default without visiting Settings. On a PC with both copies it lets the Store copy take a default the user gave the GitHub copy, which breaks M5's "never take over another valid copy". Its exact behaviour hasn't been checked | Rejected (S5) |
| 3 | Keep the HKCU registration (unvirtualize the registry) | It is not possible for HKCU from a package. The spike confirmed the writes go to a private hive | Not possible |

### Identity values

| | Approach | Trade-off | Verdict |
|---|---|---|---|
| 1 | **Placeholders in the repo, the real values in repo variables, substituted in CI** | Nothing personal is committed. The values aren't secret: they show in the public Store listing and inside every package. Variables appear in logs, so a mismatch can be debugged, and the step still never echoes them. A missing variable falls back to placeholders, and Partner Center rejects a placeholder upload, so a wrong build can't be submitted by mistake | **Chosen** (S6) |
| 2 | Repo secrets | Masked in logs, which hides an identity mismatch, the one thing worth debugging here. Nothing is protected: the artifact carries the values anyway | Rejected |
| 3 | Only the owner fills them in, in a local build | Every Store release needs the owner's machine, and the CI build can't be the one submitted | Rejected |

### The Windows App SDK inside the MSIX

| | Approach | Trade-off | Verdict |
|---|---|---|---|
| 1 | **Self-contained** (`WindowsAppSDKSelfContained=true`, as today and as in the spike) | The same runtime as the zip, so a bug report from either copy is about the same code. It is what the spike's acceptance run (DV, Atmos, HDR, single instance) used. The package is larger | **Chosen** (S7) |
| 2 | Framework-dependent (the Store installs `Microsoft.WindowsAppRuntime.1.8`) | A smaller package, and the Store services the runtime. But the runtime can change under the app, the two packagings diverge, and the spike's acceptance doesn't cover it | Rejected |

## The manifest

`src/Marquee.App/Packaging/Package.appxmanifest`. It is deliberately **not** `Package.appxmanifest` at the project root, so the
default build can never pick it up (S3). It is included only when `MarqueePackaging=Msix`.

### Identity and basics

| Element | Committed value | Filled from |
|---|---|---|
| `Identity/@Name` | `Marquee.Placeholder` | `MSIX_IDENTITY_NAME` |
| `Identity/@Publisher` | `CN=Marquee Placeholder` | `MSIX_PUBLISHER` (Partner Center's `CN=…`) |
| `Identity/@Version` | `0.0.1.0` | The tag: `X.Y.Z.0`. The Store requires the fourth field to be 0 |
| `Identity/@ProcessorArchitecture` | `x64` | — |
| `Properties/DisplayName`, `VisualElements/@DisplayName` | `Marquee` | `MSIX_DISPLAY_NAME`, default `Marquee`. It must be a name reserved in Partner Center |
| `Properties/PublisherDisplayName` | `Marquee contributors` | `MSIX_PUBLISHER_DISPLAY_NAME` |
| `VisualElements/@Description` | `Dolby Vision, Atmos and HDR player` | — (the same text as the registration's `ApplicationDescription`) |
| `TargetDeviceFamily` | `Windows.Desktop`, `MinVersion` **10.0.22000.0**, `MaxVersionTested` **10.0.26100.0** | — (S12) |
| Capabilities | `rescap:runFullTrust` only | — |
| `Application` | `Id="App"`, `Executable="$targetnametoken$.exe"`, `EntryPoint="$targetentrypoint$"` (as the spike) | — |

- **MinVersion 10.0.22000.0** matches the README's "Windows 11", which is all that has been tested. The project's
  `TargetPlatformMinVersion` stays 10.0.19041.0 for **both** builds. The single-project tooling may rewrite `TargetDeviceFamily`
  from the project's properties. **The MSIX group never overrides `TargetPlatformMinVersion` if that changes `Marquee.dll`** (it
  likely would, through `SupportedOSPlatformVersion`; builder check item 6). Instead, in this order:
  1. turn off the tooling's manifest-version replacement, so the manifest's own `MinVersion` and `MaxVersionTested` stand (the
     properties are believed to be `AppxOSMinVersionReplaceManifestVersion` and `AppxOSMaxVersionTestedReplaceManifestVersion`;
     verify);
  2. or set `MinVersion` directly in the manifest at a step after the replacement (for example in the `Set-Identity.ps1` copy, if
     the tooling doesn't rewrite it later).
  The builder verifies on the first build that the built `AppxManifest.xml` says 10.0.22000.0 and 10.0.26100.0, and that
  `Marquee.dll` is unchanged by the switch (see [The default build is unchanged](#the-default-build-is-unchanged)). An override
  of `TargetPlatformMinVersion` is the last resort, used only if neither works, and recorded with the difference it makes.
- **No `internetClient` or other capabilities.** A full-trust app isn't capability-checked for the network, and declaring
  capabilities it doesn't need only lengthens the listing's permission list.

### File type associations

Two associations, matching the two ProgIDs the registration writes (`src/Marquee.Core/Launch/RegistrationEntries.cs:12,14`; the type lists are at `:9-10`):

| Association `Name` | Display name | Types | Parameters |
|---|---|---|---|
| `marquee.m3u` | Marquee playlist | `.m3u`, `.m3u8` | `"%1"` |
| `marquee.video` | Marquee video | `.mkv`, `.mp4`, `.m4v`, `.mov`, `.webm`, `.ts`, `.m2ts`, `.avi` | `"%1"` |

- The lists are the same data as `RegistrationEntries.FileTypes` and `VideoTypes`. **A unit test fails if the manifest and
  `RegistrationEntries` ever differ** (see [Testing](#testing)), so a type added to one can't be forgotten in the other.
- **Parameters:** the packaging-extensions docs show `Parameters="&quot;%1&quot;"` on `uap3:FileTypeAssociation`, which puts the
  file path in the command line, as the HKCU `shell\open\command` does today. The builder confirms the namespace and that `args[0]`
  is the path on a cold launch *(builder check)*. `Main` also falls back to the File activation's path, so the hand-off works either
  way (see [The hand-off](#the-stremio-hand-off-when-packaged)).
- Each association carries the app's logo and an info tip ("Play with Marquee").
- **One file at a time:** the video ProgID has `MultiSelectModel=Single` today (`RegistrationEntries.cs:51`). If the manifest can
  say the same for the `open` verb, it does. Otherwise a multi-file open activates Marquee with several files, and Marquee plays the
  first, as `SingleInstance.Read` already does (`SingleInstance.cs:233`) *(builder check)*.
- **No `MigrationProgIds`** (S5).
- **How this replaces HKCU registration:** under identity, `Registration` writes nothing (already). Windows learns about Marquee from
  the manifest at install time. It shows in "Open with" and in Settings → Default apps under Marquee's display name, and is removed on
  uninstall. Windows never makes it the default on its own: the user does that once in Settings, as with the GitHub copy.

### App execution alias

**Declared, as `Marquee.exe`** (S8).

- It keeps the public contract reachable for the Store copy: `Marquee.exe -- <url>` from a command line, a script, or a future
  native Stremio option. The GitHub copy's App Paths entry doesn't exist for a Store-only user, because the HKCU write is private.
- The alias starts the app **with its identity**, so packaged paths, the instance key and the gates all apply. The spike's alias
  launch redirected to the running instance (`activation: redirected`).
- **With both copies installed:** a command line finds the alias (it is on `PATH`, `%LOCALAPPDATA%\Microsoft\WindowsApps`). The
  GitHub copy is found through App Paths. Which one the Run dialog picks is not checked. An owner check notes it, and README says to
  run one copy.
- The user can turn the alias off in Settings → Apps → Advanced app settings → App execution aliases.

### Logos and images

**Committed PNGs, made by a committed script** (S13). `installer/msix/New-PackageAssets.ps1` reads `Marquee.ico`'s 256 px frame and
writes PNGs into `src/Marquee.App/Packaging/Images/`. In the package they sit at **`Images\…`**, which is what the manifest says: the
Content item carries a `Link="Images\%(Filename)%(Extension)"` (or the equivalent `TargetPath`), because a Content item's package
path is otherwise its project-relative path (`Packaging\Images\…`), and manifest validation would fail on missing logos (builder
check item 3). The owner or the builder runs the script by hand when the icon changes. CI never
generates images, so a build never depends on `System.Drawing` on the runner, and the committed PNGs are what gets reviewed.

| Image | Sizes written |
|---|---|
| `Square44x44Logo` | scale-100, 125, 150, 200 (44 to 88 px), and targetsize-16, 24, 32, 48, 256, plain and `altform-unplated` |
| `Square150x150Logo` | scale-100, 125, 150 (150 to 225 px) |
| `Wide310x150Logo` | scale-100 (the icon centred on transparent) |
| `StoreLogo` | scale-100, 125, 150, 200 (50 to 100 px) |

- **Nothing is upscaled past the 256 px frame**, so there's no Square150x150 scale-200 (300 px). Windows uses the nearest scale
  below. A vector or 1024 px master would unlock the larger sizes and the listing's optional 300×300 logo. That is an open item.
- `BackgroundColor="transparent"`, as in the spike.
- The images are Content only in the MSIX build (S3), so they never reach the zip.

### The manifest's skeleton

```xml
<Package xmlns="…/foundation/windows10" xmlns:uap="…/uap/windows10" xmlns:uap3="…/uap/windows10/3"
         xmlns:uap5="…/uap/windows10/5" xmlns:rescap="…/foundation/windows10/restrictedcapabilities"
         IgnorableNamespaces="uap uap3 uap5 rescap">
  <Identity Name="Marquee.Placeholder" Publisher="CN=Marquee Placeholder" Version="0.0.1.0" ProcessorArchitecture="x64" />
  <Properties> DisplayName, PublisherDisplayName, Logo=Images\StoreLogo.png </Properties>
  <Dependencies> <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.22000.0" MaxVersionTested="10.0.26100.0" /> </Dependencies>
  <Resources> <Resource Language="x-generate" /> </Resources>   <!-- as in the spike; the single-project tooling expects it -->
  <Applications>
    <Application Id="App" Executable="$targetnametoken$.exe" EntryPoint="$targetentrypoint$">
      <uap:VisualElements … />
      <Extensions>
        <uap3:Extension Category="windows.fileTypeAssociation"> marquee.m3u: .m3u .m3u8, Parameters="&quot;%1&quot;" </uap3:Extension>
        <uap3:Extension Category="windows.fileTypeAssociation"> marquee.video: 8 types, Parameters="&quot;%1&quot;" </uap3:Extension>
        <uap5:Extension Category="windows.appExecutionAlias"> <uap5:ExecutionAlias Alias="Marquee.exe" /> </uap5:Extension>
      </Extensions>
    </Application>
  </Applications>
  <Capabilities> <rescap:Capability Name="runFullTrust" /> </Capabilities>
</Package>
```

## Build

### The switch

`Marquee.App.csproj` gains one conditional group. Every MSIX property lives in it. With the property unset (the default, and every
build today), the project evaluates exactly as now.

```xml
<PropertyGroup Condition="'$(MarqueePackaging)' == 'Msix'">
  <WindowsPackageType>MSIX</WindowsPackageType>
  <GenerateAppxPackageOnBuild>true</GenerateAppxPackageOnBuild>
  <AppxPackageSigningEnabled>false</AppxPackageSigningEnabled>   <!-- the Store signs it -->
  <AppxBundle>Never</AppxBundle>                                  <!-- x64 only, no bundle -->
  <UapAppxPackageBuildMode>StoreUpload</UapAppxPackageBuildMode>  <!-- writes the .msixupload -->
  <AppxPackageDir>$(MarqueeMsixOut)</AppxPackageDir>
  <!-- WindowsAppSDKSelfContained and SelfContained stay true (S7) -->
</PropertyGroup>
<ItemGroup Condition="'$(MarqueePackaging)' == 'Msix'">
  <AppxManifest Include="$(MarqueeManifest)" />                   <!-- default: Packaging\Package.appxmanifest -->
  <Content Include="Packaging\Images\*.png" Link="Images\%(Filename)%(Extension)" />   <!-- package path Images\… -->
</ItemGroup>
```

- **`MarqueeManifest`** defaults to the committed placeholder manifest. CI points it at a filled copy outside the source tree, so
  the committed file is never edited (S6).
- **`MarqueePackaging` is the only switch.** `WindowsPackageType=None` stays the unconditional default above it.
- **Task 1 of the M11 plan is a local `StoreUpload` build** (builder check item 7). The spike built and signed a sideload package,
  never a `.msixupload`. Before anything else depends on it, the builder proves that a `StoreUpload` build produces one x64
  `.msixupload` holding one `.msix`, with the expected manifest (identity, `TargetDeviceFamily`, the images at `Images\…`, the file
  associations) and PRI name. The invocation is the `dotnet` CLI (`dotnet publish … -r win-x64 -p:Platform=x64
  -p:MarqueePackaging=Msix`), or Visual Studio's `msbuild` if the CLI can't. The builder records the command in `CONTRIBUTING.md`.
  The same task runs the unchanged-build proof below and answers items 4 and 6.

### The flow

```mermaid
flowchart LR
  subgraph SRC["One commit, one codebase"]
    CS["Marquee.App.csproj<br/>(MSIX group off by default)"]
    MF["Packaging/Package.appxmanifest<br/>placeholder identity"]
  end
  CS -->|"dotnet publish, no switch"| PUB["publish folder<br/>(unchanged)"]
  PUB --> ZIP["Marquee-X.Y.Z-win-x64.zip"]
  PUB --> INNO["Marquee-X.Y.Z-setup.exe"]
  ZIP --> GHR["Draft GitHub Release<br/>+ SHA256SUMS"]
  INNO --> GHR
  MF --> SET["Set-Identity.ps1<br/>repo variables → filled copy in RUNNER_TEMP"]
  SET --> BLD
  CS -->|"-p:MarqueePackaging=Msix<br/>-p:MarqueeManifest=…"| BLD["single-project MSIX build<br/>self-contained WinAppSDK + .NET"]
  BLD --> UP["Marquee_X.Y.Z.0_x64.msixupload<br/>(unsigned)"]
  UP --> CHK["identity check:<br/>read AppxManifest.xml back"]
  UP --> W["WACK copy:<br/>self-sign, install, appcert, remove"]
  CHK --> ART["Workflow artifact<br/>(never on the Release)"]
  W --> REP["WACK report artifact"]
  ART -.->|"owner downloads"| PC["Partner Center submission<br/>(Store signs it)"]
```

### Filling the identity

`installer/msix/Set-Identity.ps1 -Manifest <in> -Out <out> -Version X.Y.Z [-Name …] [-Publisher …] [-PublisherDisplayName …]
[-DisplayName …]`:

- It edits the XML through the DOM, never with string replacement.
- It validates `Publisher` as an X.500 name starting with `CN=`, and `Name` against the manifest's pattern (letters, digits,
  periods, hyphens; 3 to 50 characters).
- With no `-Name` or `-Publisher` it writes the placeholders, prints `identity: placeholder (not for upload)` and nothing else. It
  never prints the values it writes.
- It always writes to `-Out`. It refuses to overwrite the committed manifest.

### The default build is unchanged

Proven by the builder in Task 1 (S3, builder check item 5). The risk isn't the conditional property group. It's the **new files in
the project folder** (`Packaging\Package.appxmanifest` and `Packaging\Images\*.png`), which default globbing or MRT's default PRI
items could pull into `Marquee.pri` or the publish folder. So the proof runs **with those files present**:

1. `dotnet publish` the GitHub way (the workflow's exact command, with the same `-p:Version`) on the commit before M11, and on the
   commit with the switch, the manifest and the images.
2. **Compare the file list:** names and sizes of every file in the two folders, except the version-stamped binaries (`Marquee.exe`,
   `Marquee.dll`, `Marquee.Core.dll` and their `.pdb` files). The .NET SDK puts the commit into `AssemblyInformationalVersion`, so
   those differ between any two commits. Any other added, missing or resized file fails the task. That includes a PNG or manifest
   in the output, or a `Marquee.pri` that grew because it indexed the images.
3. **Compare the binaries without the version resource:** for `Marquee.dll` and `Marquee.Core.dll`, a small script reads the
   metadata with `System.Reflection.Metadata` (no loading, no reflection) and compares:
   - the set of type definitions (namespace and name, public and internal);
   - the assembly-level attributes other than the version attributes (`AssemblyInformationalVersion`, `AssemblyFileVersion`,
     `AssemblyVersion`). So a changed `SupportedOSPlatform` or `TargetPlatform` attribute, which is item 6's leak, fails.
   `Marquee.exe` is the SDK's apphost plus the version resource, so its presence is all that is checked.
4. The workflow's existing checks (the file version, the PRI file present) still pass.

**What it can't catch:**
- a same-size change in a non-stamped file (a PRI entry of the same length; unlikely, and the size check catches added resources);
- a change in method bodies (IL) that keeps the same types and attributes. Only a compile-time difference could cause one, and the
  switch adds no `DefineConstants` and no `#if` (anti-goal);
- a change inside the version resource itself, which is excluded on purpose.

If the files do leak, the fallback is to keep the manifest and the images outside the project folder (under `installer/msix/`) and
link them in only under the switch.

A later CI guard isn't needed: the MSIX group is inert without the property, and the `release` job never sets it.

## App data in the package

```mermaid
flowchart TD
  S["Marquee starts"] --> P{"PackageIdentity.HasIdentity()"}
  P -->|"no (zip, Inno)"| U["%LOCALAPPDATA%\Marquee\<br/>logs, resume, settings, first-run,<br/>Cinemeta cache, hdr-restore, update*"]
  P -->|"yes (Store)"| L["ApplicationData.Current.LocalFolder<br/>= %LOCALAPPDATA%\Packages\&lt;family&gt;\LocalState\<br/>the same files, the same names"]
  U --> D1{"Debug?"}
  L --> D2{"Debug?"}
  D1 -->|"yes"| DV1["M10's dev variants<br/>(marquee-dev logs, settings-dev.json, …)"]
  D2 -->|"yes"| DV2["the same dev variants,<br/>under LocalState"]
  L --> X["deleted on uninstall"]
```

- **`AppPaths` takes its root from the caller** (it already has a root constructor). A pure resolver decides the root:
  `AppPaths.ResolveRoot(string? packageFolder, string localAppData) → packageFolder ?? Path.Combine(localAppData, "Marquee")`, and
  `AppPaths.ForCurrentUser(dev, packageFolder)` composes it with M10's dev variants. Core stays free of WinRT.
- **`Program.Main` passes the folder:** `PackageIdentity.HasIdentity() ? ApplicationData.Current.LocalFolder.Path : null`, before
  anything else touches a path. If that call throws (it shouldn't under identity), Main logs it and uses
  `Path.Combine(localAppData, "Packages", <family>, "LocalState")` from `GetCurrentPackageFamilyName`. It never falls back to the
  shared folder *(builder check)*.
- **Every file moves together:** logs, `resume.json`, `settings.json` (M9), `first-run.json`, `cinemeta-cache.json`,
  `hdr-restore.json`, and M10's files, which a packaged build never uses anyway.
- **Nothing in the packaged build reads or writes `%LOCALAPPDATA%\Marquee`.** That keeps the spike's sharing case out entirely: a
  GitHub copy on the same PC keeps its data, and the Store copy can't change it.
- **The HDR record works as before inside the package.** A crash that leaves HDR on is restored at the next Store launch. **Residual
  risk:** an MSIX uninstall runs no code. A user who crashes with HDR on and then uninstalls instead of relaunching keeps HDR on,
  and has to switch it off in Settings → Display. README says so, and an owner check covers it.
- **Logs** stay plain files in `LocalState\logs`, and masking applies as before (`%USERPROFILE%` → `~`, so the path logs as
  `~\AppData\Local\Packages\<family>\LocalState\logs`). The package family name is a public value, not personal.
- **Both copies installed:** each has its own resume points, consent, cache and HDR record. If both play at once (S8 keeps their
  instance keys apart), each switches and restores HDR on its own record, and one can restore SDR under the other. That is an open
  item; README says to run one copy at a time.

## Behaviour gated on identity

Everything here is decided at run time from `PackageIdentity.HasIdentity()`, read once in `Main` and passed down as a `packaged`
flag. Core stays testable without a package.

| Area | GitHub build (unchanged) | Store build |
|---|---|---|
| Data folder | `%LOCALAPPDATA%\Marquee` | `LocalState` (above) |
| HKCU registration on launch, `--register` | Written (Release) | Nothing (already: `Registration.cs:73,96`) |
| `--unregister` | Restores a pending HDR record, then removes entries | Restores a pending HDR record only (already) |
| `.m3u` default check (the card's step 2) | UserChoice ProgId = `Marquee.m3u` or `Applications\Marquee.exe` | UserChoice ProgId's `Application\AppUserModelID` = this app's AUMID (S14) |
| "Open Default apps" | `ms-settings:defaultapps?registeredAppUser=Marquee` | `ms-settings:defaultapps?registeredAUMID=<AUMID>` *(builder check)* |
| Auto-HDR, and the first-run card on a local-file launch | M5 ruling 5 and M6 | **The same** (decision 4) |
| Single-instance key | `Marquee` / `Marquee-Dev` | `Marquee-Store` / `Marquee-Store-Dev` (S8) |
| First launch's source | `args` | `args`, else the File activation's path (S4) |
| Relaunch for a source that arrived while closing (`SingleInstance.Relaunch`, `SingleInstance.cs:125`) | `Process.Start(Environment.ProcessPath, "--", source)` | The same, **if** a child started from the `WindowsApps` exe path keeps package identity (and so `LocalState`, `Marquee-Store` and the gates). If not, it starts through the `Marquee.exe` alias *(builder check)* |
| Update check | M10 (installed or portable) | Off, with no UI and no files (M10) |
| Update row on the first-run card | M10 | Hidden (M10) |
| The startup log line | `marquee X.Y.Z, args: …` | `marquee X.Y.Z (store), args: …`, and Copy debug info says `Store` beside the version (S15) |

### The first-run card under identity

The card's text stays the same. Step 1 is Stremio's player setting, and step 2 is "In Windows: make Marquee the app for .m3u files".
Only the two mechanics change:

- **The default check** (S14): read the `.m3u` `UserChoiceLatest` then `UserChoice` ProgId, as today, then read
  `Software\Classes\<ProgId>\Application\AppUserModelID` through `IRegistryWriter.GetString`, which is merged HKCU, so packaged reads
  see the real keys. It counts as the default when that equals this app's AUMID (`<family>!App`). `Registration.IsM3uDefault`
  gains an optional `ownAumid`: null keeps today's comparison. The builder confirms where Windows writes a packaged association's
  `AppUserModelID`. If it's not there, `AssocQueryString(ASSOCSTR_APPID, ".m3u")` compared with the AUMID is the fallback
  *(builder check)*.
- **The Settings link** uses `registeredAUMID=<AUMID>`, escaped. If that link lands on a blank page on the owner's build, the link
  falls back to plain `ms-settings:defaultapps` *(builder check, owner check 4)*.
- **The update row** is hidden (M10).

### Auto-HDR: the same as the GitHub copy

**Owner decision 4 (2026-12-04):** the Store copy switches Windows HDR exactly as the GitHub copy does. M5 ruling 5 stands:
- the switch is on by default;
- it sits on the first-run card, and the ready screen's Setup link reopens the card;
- the choice is recorded in `first-run.json`;
- HDR is restored when the video closes, and after a crash at the next launch.

There's no Store-only gate, no new first-run state, and no change to when the card shows (M6 still hides it on a local-file launch).
M11 changes nothing in `HdrSession`, `FirstRunStore` or `FirstRun.ShouldShow`.

**Risk:**
- Store policy 10.2.8 says apps "must obtain user consent to change any user's Windows settings".
- A reviewer who opens a local HDR file on a first launch sees HDR switch before the card has ever shown.
- If certification objects to Marquee switching Windows HDR, **revisit then, with the certifier's actual reason**: what they flagged,
  on which path, and what they ask for. Until then, Marquee doesn't guess at a fix.
- The certification notes explain the behaviour and the restore up front (see
  [the certification notes](#docsstorecertification-notesmd)), which is the cheapest way to avoid the objection.

### Single instance

- **The key is `Marquee-Store` when packaged** (`Marquee-Store-Dev` for a packaged Debug build), chosen in a small pure Core function
  (`InstanceKeys.For(debug, packaged)`), so it can be tested. The spike didn't settle whether the Windows App SDK scopes keys per
  package. A distinct name makes the answer irrelevant: a Store launch never redirects into a running GitHub copy, or the other way
  round (S8).
- A redirected Launch activation from the alias carries only the arguments (no exe), which `ActivationArgs.FromLaunchArguments(raw,
  unpackaged: false)` already handles.

## The Stremio hand-off when packaged

```mermaid
sequenceDiagram
  participant St as Stremio
  participant W as Windows (shell)
  participant M2 as Marquee (Store, new launch)
  participant M1 as Marquee (Store, running)
  St->>W: cmd /C start playlist.m3u
  W->>W: .m3u UserChoice → AppX ProgId (manifest association)
  W->>M2: activate the package: Marquee.exe "…\playlist.m3u"<br/>(File activation, path in argv via Parameters)
  M2->>M2: identity → LocalState paths, key "Marquee-Store", no registration
  alt args has no source
    M2->>M2: GetActivatedEventArgs(): File → Files[0], after "--"
  end
  alt Marquee-Store is running
    M2->>M1: RedirectActivationToAsync (File or Launch)
    M2-->>W: exit
    M1->>M1: SingleInstance.Read → save resume, replace the item
  else first instance
    M2->>M2: LaunchArgs.Parse → first http(s) entry → open
  end
```

- **Cold launch (S4):** `Main` parses `args` as today. When packaged and `args` gave no source, `Main` reads
  `AppInstance.GetCurrent().GetActivatedEventArgs()`. For `File`, it takes `Files[0].Path` and parses `["--", path]`, the same
  conversion `SingleInstance.Read` does. That conversion moves into one Core helper (`ActivationArgs.FromFile(paths)`) that both use.
  A Launch activation with no arguments (Start menu) still opens the ready screen.
- **Warm launch:** unchanged. `SingleInstance.Read` already handles File and Launch.
- **Stremio's temporary playlist** is read with full trust from wherever Stremio writes it. There's no broker and no `StorageFile`
  copy.
- **The first time** a newly installed handler exists for `.m3u`, Windows may ask "How do you want to open this file?" on the next
  open. That's Windows' prompt, not Marquee's. The first-run card's step 2 covers making it stick. Owner check 4 records what Windows
  does.
- **Never verified yet:** the spike declared no file types. The cold and warm hand-off through the manifest is owner check 4, on the
  first Store install.

## CI: the `msix` job

> Replaced by [auto-release.md](auto-release.md) (2026-12-08): a tag publishes the GitHub Release, submits the Store update and opens the winget PR; the draft and manual-submit rules below are history.

A new job in `.github/workflows/release.yml`. It's independent of `release`, so an MSIX failure never blocks the GitHub draft.

| | |
|---|---|
| Runs on | `windows-2025` (the pinned image, as the other jobs) |
| When | `v*` tags, and `workflow_dispatch` (with a `version` input, default `0.0.1`, validated as `X.Y.Z`). Never on pull requests: it is slow and needs no review signal |
| Needs | `test` |
| Permissions | `contents: read` only. It never writes a release |

Steps:

1. **Version** from the tag (the same `vX.Y.Z` rule as `release`), or from the dispatch input.
2. **Identity:** `Set-Identity.ps1` with `vars.MSIX_IDENTITY_NAME`, `vars.MSIX_PUBLISHER`, `vars.MSIX_PUBLISHER_DISPLAY_NAME` and
   `vars.MSIX_DISPLAY_NAME`, writing to `$RUNNER_TEMP\Package.appxmanifest`. When any of the first three is unset, the build uses
   placeholders and the artifact name ends in `-placeholder-not-for-upload`.
3. **Build** with `-p:MarqueePackaging=Msix -p:MarqueeManifest=$RUNNER_TEMP\Package.appxmanifest`, the version properties as
   `release` passes them, and `-p:MarqueeMsixOut=…\msix\`.
4. **Check the package:**
   - exactly one `.msixupload`, holding one x64 `.msix`;
   - its `AppxManifest.xml` has the expected `Identity` (`Name`, `Publisher` and `Version`, compared without printing them) and
     both file type associations, `MinVersion` 10.0.22000.0, and the logos at `Images\…`;
   - `Marquee.exe`, the PRI file and the 7 FFmpeg DLLs are present. The PRI file is `Marquee.pri` or `resources.pri`, whichever the
     first local build (Task 1) produces; the builder pins that one name in the check (builder check item 4);
   - `avutil` reports an LGPL licence. That's already a unit test; here it's just a file presence check.
5. **WACK, best effort** (S17):
   - Look for `appcert.exe` in the Windows SDK's App Certification Kit folder. If it isn't there, log
     `WACK: not on this runner` and skip. The owner runs WACK locally before the first submission instead.
   - Otherwise, copy the `.msix` out of the upload and sign the copy with a throwaway self-signed certificate. Its subject must equal
     the manifest's `Publisher`, and it is made in the job and trusted in `LocalMachine\TrustedPeople` (the runner is admin).
   - Run `appcert.exe reset`, then `appcert.exe test -appxpackagepath <copy> -reportoutputpath wack.xml`.
   - Remove the package and the certificate.
   - Parse `OVERALL_RESULT`. The step is `continue-on-error` until a first run shows it is stable on the runner. The 2 known optional
     failures are listed in the step's summary, and anything else is called out.
   - **The upload artifact itself is never signed.**
6. **Artifacts:** `Marquee-X.Y.Z-store-x64` (the `.msixupload`) and `Marquee-X.Y.Z-wack` (the report), kept 30 days. **Never** on the
   GitHub Release (decision 1).

- **On a public repo, workflow artifacts can be downloaded by any signed-in GitHub user.** That's acceptable: an unsigned MSIX can't
  be installed without a trusted signature, and the identity values in it go public with the listing anyway.
- **Does the Store accept an unsigned upload?** Yes, with high confidence. Microsoft's MSIX package requirements say Partner Center
  signs the package, and the usual Store-upload build (`UapAppxPackageBuildMode=StoreUpload`) produces an unsigned `.msixupload`.
  The spike didn't submit, so the owner's first submission is the confirmation. **What Partner Center does check** is that `Name`,
  `Publisher` and `DisplayName` match the reserved app's identity exactly, which is why a placeholder build can't be submitted by
  mistake.
- **CONTRIBUTING.md's release checklist** gains a step after "Publish the draft": "7. Store: from the tag's workflow run, download
  `Marquee-X.Y.Z-store-x64` and submit it in Partner Center (owner)". The winget step becomes 8.

## The Store listing (specified; written in the build)

Files to commit under `docs/store/`, plus `PRIVACY.md` at the repo root. Wording follows M5's positioning: a Dolby Vision, Atmos and
HDR player first. Nothing names add-ons, uses copyrighted frames or invented logos, or names a real release.

### `docs/store/listing.md`

- **Description** (Partner Center allows 10,000 characters; aim for about 1,500). It must **open with the Stremio disclosure**
  (policy 10.2.4, "at the beginning of the description"):
  > Marquee is an independent video player. It is not affiliated with or endorsed by Stremio. To play streams, you need Stremio
  > installed and set to use Marquee as its external player; Marquee plays the streams your own Stremio gives it. It also opens video
  > files on your PC.

  Then: what Marquee is (DV, Atmos with objects, auto-HDR, never freezes on a stalled stream); the codec notes; and that it is open
  source (Apache-2.0) with a link to the repo.
- **Short description** (one or two sentences): "A clean Dolby Vision, Dolby Atmos and HDR player for Windows. Use it as Stremio's
  external player, or to open your own video files."
- **Features** (up to 20, one line each, drawn from README's "What works"): Dolby Vision profile 8.1; Atmos objects through Dolby's
  decoder; auto-HDR with crash-safe restore; never freezes on a stalled stream; automatic audio and subtitle picks; text and picture
  subtitles; resume per file; one window that follows Stremio; local files with Play next; stats for nerds.
- **Search terms** (up to 7): `Dolby Vision`, `Dolby Atmos`, `HDR player`, `video player`, `MKV player`, `4K HDR`, `media player`.
  **Not "Stremio"** (S18). A third-party brand as a search term invites a keyword-misuse finding, and the disclosure already names it.
- **Codec notes** (in the description and in "Additional system requirements"):
  - **HEVC Video Extensions** (Store) for HEVC video. Most 4K, HDR and Dolby Vision files are HEVC. What a user sees without it isn't
    checked yet *(builder check: confirm before the text is final)*.
  - **Dolby Vision Extensions** (Store; preinstalled on many PCs) for Dolby Vision. Without it, Dolby Vision profile 8.1 plays its
    HDR10 base layer.
  - **Dolby's "Dolby Digital Plus decoder for PC OEMs"** (Store) for Atmos objects. Without it, Atmos plays as a 5.1 bed, and Marquee
    says so once.
  - **Dolby Access**, with Dolby Atmos for Headphones, for spatial audio on headphones.
  - An HDR-capable display for HDR and Dolby Vision. Windows 11, x64.
  - Link these by their Store pages. Never bundle them (policy 10.2.3).
- **Category:** Partner Center's closest video category, such as "Music & video" (the owner picks).

### `docs/store/certification-notes.md`

Text the owner pastes into Partner Center:

- **"Notes for certification":**
  - How to test without Stremio: "Open any local .mp4 or .mkv file (double-click with Marquee chosen, drag it onto the window, or
    Ctrl+O). Streams come from the user's own Stremio app and are not needed to test playback."
  - The first-run card and its HDR switch.
  - That auto-HDR applies only to HDR content on an HDR-capable display.
  - Where logs are written.
- **`runFullTrust` justification:** "Marquee is a Win32 desktop app (WinUI 3, Windows App SDK) packaged with MSIX. It needs full
  trust to run its media engine: FFmpeg libraries for demuxing and audio decoding, Windows Media Foundation for video and Dolby audio,
  and the Win32 display configuration API for HDR (below). It also opens playlist and video files passed to it by the shell. It
  installs no services or drivers, and it writes only inside its own package data folder."
- **The display-settings justification** (policy 10.2.8). The draft text, to paste as one block in "Notes for certification". The
  builder checks each sentence against `HdrSession` and `WindowsHdrDisplay` before it goes into `docs/store/`, and corrects the
  text, not the code, where they differ:

  > **About the Windows HDR setting.** Marquee is a Dolby Vision and HDR player. Dolby Vision and HDR video only display correctly
  > when Windows HDR is on, so Marquee can turn it on for the user while such a video plays, and turn it back off afterwards.
  >
  > - **When it changes the setting:** only when the user opens an HDR or Dolby Vision video, only on a display that supports HDR,
  >   and only if Windows HDR is off at that moment. SDR videos, and displays without HDR, are never touched.
  > - **How:** through the documented Win32 display configuration API, `DisplayConfigSetDeviceInfo` (`DISPLAYCONFIG_SET_HDR_STATE`,
  >   or `DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE` on older Windows 11 builds), for that one display only. No other setting is changed.
  > - **The user's control:** the first-run setup card has a switch, "Switch Windows HDR on automatically for HDR and Dolby Vision
  >   videos". It is on by default and its choice is saved. The user can turn it off there at any time; the card reopens from the
  >   Setup link on Marquee's start screen. When it is off, Marquee never changes the setting.
  > - **How it is put back:** Marquee records the display's previous state before it changes anything, and restores it when the
  >   video closes, when Marquee closes, and when the next item is SDR. If Marquee is closed abnormally (a crash or a killed process),
  >   the next launch reads the record and restores the display before doing anything else.
  > - **To see it:** open an HDR10 or Dolby Vision file on an HDR-capable display with Windows HDR off. HDR turns on before the video
  >   starts, and back off when you close the window.
- **No reviewer credentials are needed:** there is no sign-in.

### `PRIVACY.md` (repo root, served at its GitHub URL)

Plain English, short, true for both builds:

- **No telemetry, no accounts, no ads.** Nothing is ever sent to Marquee's authors.
- **What leaves the PC:**
  - **Title lookups (Cinemeta):** to show a title and synopsis, Marquee sends a search built from the video's file name to
    Cinemeta (`v3-cinemeta.strem.io`, Stremio's public metadata service), then fetches the matched entry. Answers are cached on the
    PC for 30 days. It is Marquee's main outbound request, so the policy names it first.
  - **The streams themselves,** from the address Stremio (or the user) gave Marquee.
  - **The update check, GitHub build only** (M10): at most once a day, one anonymous request to `api.github.com`, after the user has
    been told, and with a switch to turn it off. The Store build never checks; the Store updates it.
- **Stremio's local server:** for a Stremio stream, Marquee reads only the file name (`streamName`) from Stremio's own server on the
  same PC (`127.0.0.1`). Nothing goes out.
- **On the PC:**
  - **Logs** are always written, one file per session, the newest 10 kept, 10 MB each at most. Stream ids, query strings and folder
    names are masked; file names and titles stay. The Store build keeps them in its package folder, the GitHub build in
    `%LOCALAPPDATA%\Marquee\logs`.
  - **Resume points** (file name, size, position), the first-run choices, and the Cinemeta cache.
  - The Store build's data is removed when it is uninstalled.
- **Contact:** the repo's issue tracker.

### `docs/store/screenshots.md`: the plan

- **No copyrighted frames.** Every shot uses SDR clips generated by the ffmpeg CLI (as `SyntheticClips` does): `testsrc2`,
  `mandelbrot` and `gradients` sources, H.264 at 1920×1080, with E-AC-3 5.1 and AAC stereo tracks with language tags, and an SRT
  sidecar.
- **Invented file names** that Cinemeta can't match (checked with a lookup before the snaps), so no real title or synopsis appears.
  Example: `Lanternfield.S01E02.Glass.Harbour.mkv`.
- **Made with the dev driver:** `MARQUEE_DEV_SCRIPT` with `.claude/skills/run-marquee/dev-run.ps1`, which captures snaps with
  `PrintWindow`. The window is sized to 1920×1080 with a `window` step, since the Store wants at least 1366×768. These are SDR clips,
  so this is safe for an unattended run (AGENTS.md).
- **Shots (6):**
  1. the ready screen with the first-run card;
  2. the bar during playback;
  3. the paused card with the title, episode line and the track badges;
  4. the tracks panel with several audio and subtitle tracks;
  5. the stats-for-nerds panel;
  6. the right-click menu.
- **No shot claims Dolby Vision or Atmos on screen.** An SDR clip can't show a DV badge, and a capture of DV content isn't possible.
  The features text carries those claims.
- **Captions** (Partner Center allows one per screenshot): plain, one line each.

## Owner steps

Numbered, in order. Everything here needs the owner's Partner Center account. Nothing here is done by an agent.

1. **Open the developer account.**
   - Start at storedeveloper.microsoft.com, as an **Individual** (free since September 2025; you can't convert to Company later).
   - Check that **India** is in the country list. If it isn't, stop here and tell the orchestrator.
   - Complete the ID and selfie verification.
2. **Reserve the name "Marquee"** (Apps and games → New product → MSIX or PWA app).
   - If it's taken, reserve the fallback **"Marquee HDR Player"** (it matches the repo name).
   - The reserved name goes in `MSIX_DISPLAY_NAME` in step 3. "Marquee" is the default when the variable is unset.
3. **Copy the identity into repo variables** (GitHub → the repo → Settings → Secrets and variables → Actions → **Variables**, not
   Secrets), from Partner Center → the product → Product management → **Product identity**:

   | Partner Center field | Repo variable |
   |---|---|
   | Package/Identity/Name | `MSIX_IDENTITY_NAME` |
   | Package/Identity/Publisher (`CN=…`) | `MSIX_PUBLISHER` |
   | Package/Properties/PublisherDisplayName | `MSIX_PUBLISHER_DISPLAY_NAME` |
   | The reserved app name | `MSIX_DISPLAY_NAME` |

   Never commit these values. Then run the Release workflow with **Run workflow** (`workflow_dispatch`, any version) and check that
   the `msix` job's artifact name has no `-placeholder-not-for-upload` suffix.
4. **WACK locally, if the CI job reported "not on this runner":** run the Windows App Certification Kit on a self-signed copy, as in
   the spike, and keep the report.
5. **Fill in the age rating** (the IARC questionnaire in Partner Center). It's a media player with no built-in content, but it can
   play anything the user opens, so expect an "unrestricted internet" or "users interact" style notice *(inference)*.
6. **Pricing and availability:** free; all markets the account allows. **Visibility: private audience first** (S19), with only your
   own Microsoft account listed, so the first certified build reaches you before anyone else.
7. **Store listing:** paste from `docs/store/listing.md`, upload the screenshots from the plan, and set the privacy policy URL to
   `PRIVACY.md`'s GitHub URL (on `main`). Add the codec Store links.
8. **Packages:** tag a release as usual (CONTRIBUTING.md). From that tag's workflow run, download `Marquee-X.Y.Z-store-x64` and
   upload its `.msixupload`.
9. **Submission options:**
   - Paste the certification notes from `docs/store/certification-notes.md`.
   - Paste the `runFullTrust` justification into the restricted-capabilities box.
   - Submit.
10. **After certification:** install from the Store (private audience), and run the [owner checks](#owner-checks). When they pass,
    switch visibility to public.
11. **winget:** nothing to do for the Store copy. The Store listing is installable through winget's own `msstore` source, separately
    from the community `winget-pkgs` manifest, which keeps pointing at the GitHub Inno installer. They are two winget entries for two
    packagings.
12. **Later releases:** each tag's `msix` artifact is a new submission (Packages → replace, then submit). The version only has to
    increase, which the tag guarantees. (Replaced by [auto-release.md](auto-release.md), 2026-12-08: a tag now submits the Store
    update itself.)

## Owner checks

After the first Store install (private audience). Results go in `docs/acceptance/m11.md`.

| # | Check | Pass |
|---|---|---|
| 1 | **Dolby Vision:** a DV profile 8.1 title from Stremio | The monitor's DV logo; `environment: dolbyVisionInstalled=True` in the Store copy's log |
| 2 | **Atmos objects:** Dolby's JOC test file | Patterned noise (objects), not flat static (bed only); `dolbyDecoderPresent=True` |
| 3 | **Auto-HDR, as on the GitHub copy:** with Windows HDR off, an HDR title from Stremio; then the toggle off on the card and the same title; then the toggle back on, kill the process mid-play, and relaunch | HDR on before the video and back off on close; with the toggle off, no switch; after the kill, the relaunch restores HDR off |
| 4 | **The Stremio hand-off through the file association** | Set Marquee (Store) as the `.m3u` default through the card's "Open Default apps" (it opens Marquee's page). The card's step 2 shows ✓. A cold "Play" in Stremio opens and plays (note any Windows "How do you want to open" prompt). A local `.mkv` double-click plays |
| 5 | **Single instance** | A second "Play" replaces the item in the same window; `Marquee.exe -- <file>` through the alias does the same; a "Play" while the window is closing starts a new Store Marquee (its log is in `LocalState`, with `(store)` on the start line, the first line after the log's two-line header) |
| 6 | **No update check** | No `update:` line except `off (packaged)`, no update row on the card, no `update*.json` anywhere |
| 7 | **Log location** | Logs are in `%LOCALAPPDATA%\Packages\<family>\LocalState\logs`, and nothing new appears in `%LOCALAPPDATA%\Marquee` |
| 8 | **Uninstall leaves nothing** | After uninstall: the package folder is gone, Marquee is gone from "Open with", Default apps and the alias list, HDR is off, and `%LOCALAPPDATA%\Marquee` is untouched |
| 9 | **Side by side with the GitHub copy** | With both installed: each keeps its own `.m3u` default when chosen; a Stremio "Play" goes to whichever is the default; the GitHub copy's resume points and log folder are unaffected; which copy the Run dialog's `marquee` starts is noted |
| 10 | **Overlays over DV** | The paused card and the first-run card over a DV title are no brighter than in the GitHub build (overlay check phases) |
| 11 | **Uninstall after a crash with HDR on** (optional) | HDR stays on (the documented gap), and Settings → Display turns it off |

## Testing

Unit tests in `tests/Marquee.Core.Tests`, through seams, with no package needed. No timing-sensitive tests.

- **`AppPaths`:**
  - `ResolveRoot` with no package folder gives `%LOCALAPPDATA%\Marquee`, and with one gives that folder exactly;
  - every path (`Logs`, `ResumeStore`, `CinemetaCache`, `HdrRestoreRecord`, `FirstRunState`, M9's `Settings`, M10's files) lies under
    the resolved root;
  - with a package folder, no path lies under `%LOCALAPPDATA%\Marquee` (compared by whole path segments, not a string prefix);
  - M10's dev variants give the same names under either root.
- **Manifest and registration in step:** a test reads `src/Marquee.App/Packaging/Package.appxmanifest` (found from the test's source
  path) and asserts:
  - the `.m3u` association's types equal `RegistrationEntries.FileTypes`, and the video association's equal `VideoTypes`;
  - both have `"%1"` parameters;
  - `runFullTrust` is present, and it is the only capability;
  - the alias is `Marquee.exe`;
  - **the committed identity is the placeholder** (`Marquee.Placeholder`, `CN=Marquee Placeholder`), so a real value can never be
    committed by accident.
- **The packaged default check:** `Registration.IsM3uDefault(ownAumid)` with the fake registry:
  - an AppX ProgId whose `Application\AppUserModelID` equals the AUMID is the default;
  - another package's AUMID is not;
  - `UserChoiceLatest` wins over `UserChoice`;
  - a missing `Application` key reads as not the default;
  - with `ownAumid` null, today's results are unchanged.
- **The Default apps URI:** `DefaultAppsLink.For(packaged, aumid)` gives `registeredAppUser=Marquee` unpackaged, and
  `registeredAUMID=<escaped AUMID>` packaged.
- **Auto-HDR and `FirstRun.ShouldShow`:** no new tests. Their code doesn't change (owner decision 4), and the existing tests stand.
- **Instance keys:** `InstanceKeys.For(debug, packaged)` gives the four names, all distinct.
- **The first launch's source:** `ActivationArgs.FromFile(paths)` gives `["--", path]` for one file, the first for several, and
  nothing for none. A pure `FirstLaunch.Argv(args, kind, files)` takes `args` when it has a source, and the File path otherwise.
- **`Set-Identity.ps1`:** no Pester. The CI job's check step (step 4) reads the built package's manifest back, which tests the
  script on every run.
- **App (owner only):** the owner checks above. Agents build the MSIX locally to prove the switch, but never install it on the
  owner's PC (anti-goal).

## Rulings

Every call the owner hasn't made is **orchestrator, owner may override**. S9 is the owner's own decision.

| # | Ruling | Why | Status |
|---|---|---|---|
| S1 | MSIX for the Store only. The GitHub Release never carries an MSIX, `.appinstaller` or sideload package | Decision 1. A sideload MSIX needs a trusted signature, which GitHub builds don't have | orchestrator, owner may override |
| S2 | The same csproj, switched by `-p:MarqueePackaging=Msix`, single-project MSIX. No `.wapproj` | One project and one set of binaries. The spike built it this way | orchestrator, owner may override |
| S3 | The manifest lives at `Packaging\Package.appxmanifest`, and it and its images are included only under the switch. The builder proves the default publish is unchanged with the new files present (file list, and the binaries minus their version resource) | The zip and the installer must not change. A root-level `Package.appxmanifest` could be picked up by `EnableMsixTooling` | orchestrator, owner may override |
| S4 | A manifest file type association for `.m3u`/`.m3u8` and the 8 video types, with `"%1"` parameters. `Main` falls back to the File activation's path on a cold launch | The only association a package can declare. The fallback makes the hand-off independent of how Windows passes the path | orchestrator, owner may override |
| S5 | **No `MigrationProgIds`** | It could move a default the user gave the GitHub copy, which breaks M5's never-take-over rule. Its exact behaviour isn't checked | orchestrator, owner may override |
| S6 | **Identity through repo variables** (`MSIX_IDENTITY_NAME`, `MSIX_PUBLISHER`, `MSIX_PUBLISHER_DISPLAY_NAME`, `MSIX_DISPLAY_NAME`), substituted into a copy by `Set-Identity.ps1`. Placeholders when unset, with the artifact marked "not for upload" | Nothing personal in the repo. The values aren't secret, and seeing them in logs helps debug a mismatch | orchestrator, owner may override. **High attention** |
| S7 | The Windows App SDK and .NET stay **self-contained** inside the MSIX | The same runtime as the zip, and the configuration the spike's acceptance covered | orchestrator, owner may override |
| S8 | Declare the **`Marquee.exe` execution alias**. The packaged **instance key is `Marquee-Store`** (`-Store-Dev` for Debug) | The alias keeps the `Marquee.exe -- <url>` contract for a Store-only user. A distinct key means two copies never redirect into each other, however the SDK scopes keys | orchestrator, owner may override. **High attention** |
| S9 | **Auto-HDR in the Store copy is the same as in the GitHub copy.** M5 ruling 5 stands unchanged: no `HdrConsentShown`, no Store-only gate, no extra first-run card on a local-file launch. (The proposed Store-only consent gate was **rejected**: "No, same as GitHub".) | One behaviour in both packagings. **Risk:** policy 10.2.8. If certification objects to Marquee switching Windows HDR, revisit then, with the certifier's actual reason. The certification notes explain the switch and the restore up front | **owner, 2026-12-04** |
| S10 | **The packaged app keeps every file in its own `LocalState`**, through `AppPaths`. It never touches `%LOCALAPPDATA%\Marquee` | The same behaviour on every PC, a clean uninstall, no cross-copy races, and in line with M10 | orchestrator, owner may override. **High attention** |
| S11 | **No import** of a GitHub copy's resume points or choices into the Store copy | A cross-copy read and merge for a one-time convenience. An open item | orchestrator, owner may override |
| S12 | `MinVersion` **10.0.22000.0** (Windows 11), `MaxVersionTested` 10.0.26100.0 | README requires Windows 11, and nothing was tested on Windows 10 | orchestrator, owner may override |
| S13 | **Committed PNGs made by a committed script** from the 256 px icon frame, never upscaled. A larger master is an open item | Reviewable images, and no image tooling in CI | orchestrator, owner may override |
| S14 | The packaged `.m3u` default check compares the UserChoice ProgId's `AppUserModelID` with the running AUMID. The Settings link uses `registeredAUMID` | Today's check is always false under identity, so the card would never settle | orchestrator, owner may override |
| S15 | The startup log line and Copy debug info say `(store)` / `Store` for a packaged build | Bug reports must say which packaging they came from | orchestrator, owner may override |
| S16 | **M11 is built after M9 and M10 merge** to `main` | They change the same `AppPaths`, the first-run card and the workflow | orchestrator, owner may override |
| S17 | WACK runs in CI **best effort** (`continue-on-error`, report uploaded) on a self-signed copy. The upload artifact stays unsigned | WACK installs the package, so it needs a trusted signature. The 2 known optional failures shouldn't block. The runner may lack the kit | orchestrator, owner may override |
| S18 | **"Stremio" is not a search term**, only named in the disclosure | It avoids a keyword-misuse finding over a third-party brand | orchestrator, owner may override |
| S19 | The first submission goes to a **private audience** (the owner only), then public after the owner checks | The owner checks run on the real Store-signed build before anyone else installs it | orchestrator, owner may override. **High attention** |
| S20 | The fallback name is **"Marquee HDR Player"** | It matches the repo, and it says what the app is | orchestrator, owner may override |
| S21 | The `msix` job's artifacts are kept for **30 days** and never attached to a Release | Long enough for a submission. Decision 1 | orchestrator, owner may override |

## README and docs changes (in the build)

- **README, "Install":** a third way, "**Microsoft Store**", first in the list once it is public:
  - signed and updated by the Store, with no SmartScreen or Smart App Control prompts;
  - the codec packages are the same;
  - **install one copy, not both.** If you have both, each keeps its own resume points and settings, and Windows sends Stremio's
    "Play" to whichever you chose in Default apps.
- **README, "Logs":** the Store copy's folder (`%LOCALAPPDATA%\Packages\<Marquee's package folder>\LocalState\logs`).
- **README, "First run":** unchanged, for both copies.
- **README, uninstall:** uninstalling the Store copy removes its data. If Marquee crashed with HDR on, open Marquee once before
  uninstalling, or switch HDR off in Settings → Display.
- **README, "Using it from a command line":** the Store copy answers to `Marquee.exe` through its alias. `--register` and
  `--unregister` do nothing there.
- **`docs/architecture.md`, "Launch and identity":** a short "Packaged (Store)" subsection with the gating table above.
- **`docs/open-items.md`:** add the open items below. Update the M5 line "the Microsoft Store and auto-update are later".
- **`AGENTS.md`:** the MSIX switch in "Build and test"; agents never install an MSIX on the owner's PC; `docs/store/` and
  `PRIVACY.md` in "Where things are".

## Open items (recorded by M11)

- Importing a GitHub copy's resume points into the Store copy (S11).
- Two copies playing at once each switch and restore HDR on their own record, so one can restore SDR under the other.
- An uninstall after a crash with HDR on leaves HDR on (an MSIX uninstall runs no code).
- A vector or 1024 px icon master, for scale-200 tiles and the listing's 300×300 logo.
- WACK's 2 optional failures (WinUI winmd GUIDs; "cmd"/"reg" strings in third-party DLLs). Nothing to fix unless the Store flags them.
- ARM64 and a bundle.

## What's left to the builder

- **The exact build command** that yields the `.msixupload` (the `dotnet` CLI or `msbuild`, `-p:Platform=x64`). Record it in
  CONTRIBUTING.md.
- **How `MarqueeManifest` reaches the tooling:** the `AppxManifest` item, or a documented property, as long as the committed file is
  never edited.
- **How `MinVersion` stays 10.0.22000.0** without changing `Marquee.dll`: the replacement turned off, or the manifest set after it
  (see [Identity and basics](#identity-and-basics)). Verified on the first build.
- **The PRI file's name** in the package (`Marquee.pri` or `resources.pri`), pinned in the CI check after the first build.
- **The file type association's markup:** the namespace for `Parameters`, whether the `open` verb can be single-select, the info
  tips and logos.
- **The packaged default check's source:** the UserChoice ProgId's `Application\AppUserModelID`, or `AssocQueryString` with
  `ASSOCSTR_APPID`. Also whether `registeredAUMID` opens Marquee's page.
- **The cold-launch path:** whether `args` carries the path, so the File fallback is a safety net or the main path.
- **The relaunch while closing:** whether `SingleInstance.Relaunch`'s child keeps package identity when started from the
  `WindowsApps` path. If it doesn't, start it through the alias.
- **The image list's exact names** (targetsize and unplated variants) and the generator's rendering (System.Drawing or WPF imaging
  in PowerShell).
- **WACK on the runner:** whether the kit is installed, the report's format, and when to drop `continue-on-error`.
- **Whether the `.msixupload` carries symbols** (`.appxsym`). Either is fine for the Store.
- **The text of the Store files,** within the spec above.

## Open questions for the owner

1. Any of the orchestrator's rulings to override. The ones most worth a look are S10 (separate data), S6 (identity through repo
   variables), S19 (private audience first) and S8 (the alias and a separate instance key).
2. Whether the Store build should carry over the GitHub copy's resume points (S11), now or never.

## Builder check (2026-12-04): resolved

The builder check (`.superpowers/m11-builder-check.md`, local) raised 7 questions. Each one's resolution:

| # | Question | Resolution |
|---|---|---|
| 1 | What the Store card's HDR switch shows, and when auto-HDR turns on under S9 | **Moot.** The owner rejected S9 (decision 4). The switch shows the session value as today, and nothing new gates it |
| 2 | A Store copy that is already the `.m3u` default never shows the card, so S9's consent would never be recorded | **Moot**, for the same reason. `FirstRun.ShouldShow` is unchanged |
| 3 | The images would land at `Packaging\Images\…` in the package, not at the manifest's `Images\…`, and the skeleton dropped the spike's `<Resources>` | **Fixed.** The Content item links each image to `Images\…` ([The switch](#the-switch), [Logos](#logos-and-images)), and the skeleton has `<Resources><Resource Language="x-generate" /></Resources>` again |
| 4 | The CI check requires `Marquee.pri`, but a packaged build may write `resources.pri` | **The check accepts `Marquee.pri` or `resources.pri`**, whichever the first local build produces. The builder confirms which on that build and pins it ([CI](#ci-the-msix-job), step 4) |
| 5 | The unchanged-build proof must cover the new files' presence, and SHA-256 across commits fails on the commit stamp | **Redefined** ([The default build is unchanged](#the-default-build-is-unchanged)). It runs with the PNGs and the manifest present. It compares the file list (names and sizes, minus the version-stamped binaries) and, for `Marquee.dll` and `Marquee.Core.dll`, the type definitions and the non-version assembly attributes, read with `System.Reflection.Metadata`. It can't catch a same-size change in a non-stamped file, an IL-only change, or anything inside the version resource; why those don't matter here is stated |
| 6 | Overriding `TargetPlatformMinVersion` under the switch would likely change `Marquee.dll` | **Not overridden if it changes `Marquee.dll`.** Turn off the tooling's manifest-version replacement, or set the manifest's `MinVersion` directly. The override is a recorded last resort. The builder verifies it on the first build ([Identity and basics](#identity-and-basics)) |
| 7 | The spike proved a sideload package, never a `StoreUpload` `.msixupload` | **Task 1 of the M11 plan** is a local `StoreUpload` build, before anything else depends on it. It also answers 4, 5 and 6 ([The switch](#the-switch)) |

The builder check's verdicts on the self-contained runtime, the Store rules, the hand-off and the `AppPaths` tests need no change.
One detail is adopted: the test "no path lies under `%LOCALAPPDATA%\Marquee`" compares whole path segments, not a string prefix.

## Build notes (M11)

### Task 1: the switch, the manifest and the StoreUpload proof (2026-12-04)

**The command** (the `dotnet` CLI; Visual Studio's `msbuild` wasn't needed):

```powershell
dotnet publish src/Marquee.App/Marquee.App.csproj -c Release -r win-x64 -p:Platform=x64 -p:MarqueePackaging=Msix `
  [-p:MarqueeManifest=<file>] [-p:MarqueeMsixOut=<folder>] -p:Version=X.Y.Z -p:AssemblyVersion=X.Y.Z.0 -p:FileVersion=X.Y.Z.0
```

- `MarqueeMsixOut` needs no trailing `\`: since Task 4 the build adds one. Its default is `src/Marquee.App/bin/AppPackages/`.
  Pass it unquoted, or quoted without a trailing `\"`, which would escape the quote.
- **The output** is named after the project, not `Marquee_…` (C13). The upload is `Marquee.App_X.Y.Z.0_x64.msixupload`, and it
  holds one entry, `Marquee.App_X.Y.Z.0_x64.msix`.
  - The same build also writes `Marquee.App_X.Y.Z.0_x64_Test\`: a sideload `.msix`, `Install.ps1` and `Add-AppDevPackage.ps1` (R1).
    **Nothing in `_Test\` is ever run.** Scripts and CI select `*.msixupload` only.
  - `GenerateTemporaryStoreCertificate` is never set.
- **Warnings: 0.** It took two packaging-only changes, both under the switch.
  - **The first build** warned that `mspdbcmf.exe` (Visual Studio's C++ tools) wasn't found, and warned on a FastLink PDB. It then
    failed:
    - error MSB6011 in `WinAppSdkCheckFastlinkPdb`;
    - `WinAppSdkCreateAppStoreContainer` threw on the missing `.appxsym`. Under the .NET MSBuild that surfaced as a
      `System.Security.Permissions` load failure.
  - **`AppxSymbolPackageEnabled=false`**: no `.appxsym`. The Store doesn't require symbols.
  - **Target `ExcludeImportLibrariesFromPackage`**, after `_ComputeAppxPackagePayload`, drops `.lib` and `.pdb` from both package
    payloads.
    - The 7 FFmpeg `.lib` import libraries were in the package, though the zip leaves them out (`ExcludeImportLibrariesFromPublish`).
    - A `.pdb` never ships in a package. But while one is in the payload, `_EnsurePdbCmfExeFullPath` warns when `mspdbcmf.exe` is
      missing, even with symbols off.
- **The PRI file is `resources.pri`** in the package. Task 4's check pins it. The zip keeps `Marquee.pri`.
- **MinVersion:** `AppxAddDefaultTargetDeviceFamilyItem=false` under the switch (R2, the spec's option 1). With no
  `TargetDeviceFamily` item, the tooling keeps the manifest's own element, so the built `AppxManifest.xml` says `10.0.22000.0` /
  `10.0.26100.0`.
  - No explicit `TargetDeviceFamily` item was needed.
  - `TargetPlatformMinVersion` stays 10.0.19041.0 for both builds. Proof B shows `Marquee.dll` is unchanged.
- **How `MarqueeManifest` reaches the tooling:** as an explicit `<AppxManifest Include="$(MarqueeManifest)" />` item in the
  switch's item group. The tooling auto-includes only a root `Package.appxmanifest`, and there is none. The committed file is never
  edited.
- **Images:** `Content Include="Packaging\Images\*.png" Link="Images\%(Filename)%(Extension)"`. All 22 land at `Images\` in the
  package, and the build's manifest validation passed.
  - `New-PackageAssets.ps1` reads the 256 px frame's bytes from the ICO directory. The frame is PNG-compressed, so its alpha is kept.
    It draws with System.Drawing, using high-quality bicubic.
  - The unplated variants are for targetsize only (C3), which makes 22 files.
  - `Wide310x150Logo` is the icon at 150 px, centred on a transparent 310×150 canvas.
- **Licences:** `LICENSE.txt` and `THIRD-PARTY\FFmpeg\*.txt` (8 files) are in the package with no change. R3 wasn't needed, and
  `Marquee.Core.csproj` is unchanged.
- **The associations:** `Parameters="&quot;%1&quot;"` goes on `uap3:FileTypeAssociation`. The uap3 schema also has
  `MultiSelectModel` on the association itself. It is declared `Single` on `marquee.video` only (C4), and a test pins it.
  `marquee.m3u` has none, the same as its HKCU ProgID today.
- **The built `AppxManifest.xml`:**
  - the placeholder identity, x64;
  - `Executable="Marquee.exe" EntryPoint="Windows.FullTrustApplication"`;
  - both associations with their types and parameters, and the alias;
  - every logo under `Images\`;
  - **no `PackageDependency`** (self-contained, S7).
  - `x-generate` became `EN-US`.
- **The package also holds** `Marquee.exe`, the 7 FFmpeg DLLs, `Microsoft.WindowsAppRuntime.dll` and `coreclr.dll`.
- **The `.msixupload` carries no `.appxsym`.**

**Proofs.** Before the MSIX build, and again before proof A's working-tree publish, `bin` and `obj` of App and Core were deleted
(B1). So each build compiled both projects from scratch.

- **A, the default build is unchanged.** The workflow's exact publish ran on the base commit (a temporary worktree) and on the
  working tree, with the manifest and PNGs present. The result: 524 files each, 0 added, missing or resized. `Marquee.pri` is the
  same size, and there's no PNG or manifest in the output. `Marquee.dll` and `Marquee.Core.dll` show 0 type or non-version
  attribute differences. The workflow's checks pass (FileVersion `0.0.1.0`, `Marquee.pri` present).
  - **The first run differed in 104 type names in `Marquee.Core.dll`.** All of them are the Regex source generator's file-local
    types, `<RegexGenerator_g>F<64 hex>__…`, whose hex is a hash of the source file's full path.
  - **The C14 control** published the base commit at two paths. It showed exactly those 104 names and nothing else.
  - **The comparer now replaces that hash** with a fixed token for cross-tree comparisons. With it, the control and proof A both
    pass.
  - The spec's fallback (moving the files to `installer/msix/`) wasn't needed.
- **B, the same binaries in both packagings.** Proof A's `Marquee.dll` and `Marquee.Core.dll` were compared with the package's,
  with no hash replacement (same tree). The result: 0 differences, and the files are byte-identical.
- The proof scripts (`Compare-Assemblies.ps1`, `Compare-Publish.ps1`) are local scratch under `.superpowers/m11/` in the M11
  worktree, never committed. They are re-run after the rebase.

**Package state.** `Get-AppxPackage *Marquee*` returned no packages before the builds and none after. Nothing was installed,
registered or trusted, and nothing in `_Test\` was run.

**Rebase re-run (38dccbe).** Task 1's two proofs were re-run on the rebased branch before Task 2.
- **The MSIX build** (0.0.1, after deleting in and obj of App and Core) succeeded and wrote one .msixupload holding one .msix.
- **Proof A, base 38dccbe (a temporary worktree) against the rebased tree, the workflow's exact publish: PASS.** 524 files in each,
  0 added, missing or resized. Marquee.dll: 185 types and 10 non-version attributes, 0 differences. Marquee.Core.dll: 518 types
  and 12 attributes, 0 differences (file-local path hashes ignored, as before).
- **Proof B, strict (no hash replacement): PASS.** Proof A's working-tree Marquee.dll and Marquee.Core.dll against the unzipped
  .msix: 0 differences for both, and Marquee.dll is byte-identical (equal SHA-256).
- **Package state:** Get-AppxPackage *Marquee* before and after matched (no packages). Nothing was installed, registered or
  trusted, and nothing in _Test\ was run. The temporary worktree was removed.

### Task 2: the Core layer (2026-12-05)

**Registry probe (read only).** Windows keeps a packaged default's AUMID where the plan expects it.
- Of nine common file types probed, five had an `AppX` ProgId as the current choice (`UserChoiceLatest\ProgId`, with `UserChoice` also present).
- Three of those five have `HKCU\Software\Classes\<ProgId>\Application\AppUserModelID` set, and it also resolves through the merged classes view. The other two have no `Application` key, so a packaged copy treats that case as "not the default".
- No `HKLM` copy was found for any of them. Nothing was written, and no values are recorded here.
- So the plan's read (`UserChoiceLatest`, else `UserChoice`, then the chosen ProgId's `Application\AppUserModelID` under `HKCU`) works, and no `AssocQueryString` fallback is needed.

**Refinement of S14 (the null AUMID).** `Registration.IsM3uDefault(ownAumid)` follows the plan, not the spec's literal wording (pre-flight R5).
- Packaged with a null or blank AUMID gives false. A packaged copy never counts the GitHub copy's `Marquee.m3u` choice as its own.
- Every unpackaged result is unchanged, whatever AUMID is passed.

**Decisions.**
- `ForCurrentUser(bool dev = false, string? packageFolder = null)` is one method, not an overload pair (pre-flight 2, K1).
- `HasSource_agrees_with_LaunchArgs_Parse` also covers `--after-update` (K2).
- `FirstLaunch.Argv` drops a lone `--` (or `--` and a blank) before adding `--` and the file, and keeps any flags before it.
- `PackageFolder.Failure` joins the reasons with `; ` when both the folder and the family name fail.

### Task 4: Set-Identity and the package check (2026-12-05)

**`installer/msix/Set-Identity.ps1`** (`-Manifest -Out -Version [-Name] [-Publisher] [-PublisherDisplayName] [-DisplayName]`).
- DOM only, saved UTF-8 without a BOM. It writes the three identity attributes, the two `Properties` texts and
  `VisualElements/@DisplayName`. `Version` becomes `X.Y.Z.0`.
- **Validate first, then all-or-nothing (R7).** Every non-blank supplied value is validated, even one that is then dropped, so a
  typo in a repo variable fails the job instead of building placeholders. Then the three identity values count only when all are
  non-blank after trimming.
- A failure prints `identity: invalid (<field>)` to stderr and exits 1. It never prints a value. `Out` equal to `Manifest` or to the
  committed manifest prints `identity: refusing to overwrite (Out)`.
- **The output is not byte-identical to the input.** An XML writer cannot keep the whitespace inside a tag, so the multi-line
  `<Package …>` start tag is written on one line. Everything else (comments, indentation, CRLF) is kept. "Equals the committed
  manifest except Version" was checked on the canonical XML.

**`installer/msix/Test-Package.ps1`** (`-PackageDir -Version -ExpectName -ExpectPublisher [-SourceManifest]`).
- It opens the `.msixupload` and the `.msix` inside it in memory, as zips. Nothing is unpacked, installed or run, and `_Test\` is
  never opened (only the top level of `PackageDir` is searched).
- Each failure prints `package check: <what> (<field>)`, with no value. It runs every check, then exits 1. Success prints
  `package check: ok (41 checks)`.
- It covers: one upload with one `.msix` and no `.appxsym`; Identity (`Name`, `Publisher`, `Version`, `x64`), MinVersion,
  `Executable`, `EntryPoint`, `runFullTrust` as the only capability, the alias, no `PackageDependency`; both associations with
  their parameters and their type lists against the committed manifest (`-SourceManifest` defaults to it, found from the script's folder; an empty string skips the comparison); every logo under `Images\`; `Marquee.exe`, **`resources.pri`**
  (the pinned PRI name), the 7 FFmpeg DLLs, `LICENSE.txt`, `THIRD-PARTY\FFmpeg\*.txt`, `Microsoft.WindowsAppRuntime.dll` and
  `coreclr.dll`.
- **N6:** no `.lib` and no `.pdb` anywhere in the `.msix` (`import library or symbol file in the package (payload)`). It guards
  Task 1's payload-trim target, which hooks a private tooling target. It was exercised on a copy of the upload with a `.lib` added.

**`MarqueeMsixOut` is normalised by the build.** `AppxPackageDir` is `$([MSBuild]::EnsureTrailingSlash('$(MarqueeMsixOut)'))`, so
a value without the trailing backslash gives the same output folder (checked: a build with no trailing backslash wrote into the
folder itself, with no stray sibling).

**The clean MSIX build.** `bin` and `obj` of App and Core were deleted first, then the Task 1 command ran with
`-clp:Summary -v:m`: `Build succeeded.`, `0 Warning(s)`, `0 Error(s)`. This is the first non-incremental proof of the 0-warning gate.

**Verification cases** (invented values only, in `%TEMP%\marquee-m11\identity\`):

| Case | Result |
|---|---|
| 1. no identity parameters, `-Version 1.2.3` | placeholder line, exit 0. Canonically equal to the committed manifest except `Version="1.2.3.0"` |
| 2. `-Name` only | placeholder line. Read back: Name, Publisher, PublisherDisplayName and DisplayName are the placeholders (and `Marquee`), Version `1.2.3.0` |
| 3. all three given, `-Publisher "   "` | placeholder line. Read back: the same as case 2 |
| 4. the four invented values | `identity: set`. Read back exactly (the `&` is `&amp;` in the file). The output holds none of the four |
| 5. `-Publisher Example`, `-Name ab`, `-Version 1.2`, `v1.2.3`, `1.2.70000` | each exit 1, naming only the field |
| 6. `-Out` the committed manifest, `-Out` equal to `-Manifest` (also with `.\`) | each refused. `git status` shows the committed manifest unchanged |
| 7. build with case 4's file at 1.2.3 | `package check: ok (41 checks)` (with and without the trailing backslash on the folder); `-ExpectName Example.Other` gives exit 1 and `package check: Identity does not match (Name)`; a copy of the `.msixupload` with its inner `.msix` entry deleted gives exit 1 and `package check: expected exactly one .msix in the upload (upload)`; a folder with no `.msixupload` gives exit 1 too |
| 8. Task 3's placeholder build, with the placeholders | `package check: ok (41 checks)` |

### Task 5: the `msix` CI job (2026-12-05)

**The job.** `msix` in `.github/workflows/release.yml`: `needs: test`, tags and `workflow_dispatch` only (never pull requests),
`windows-2025`, `contents: read`, and `timeout-minutes: 60` (pre-flight K10). `workflow_dispatch` gained `inputs.version`
(default `0.0.1`).
- **The other jobs are unchanged** (pre-flight N5: since M10 the version step and the publish are in `package`, not `release`). The
  diff has two hunks, both pure additions: the dispatch input, and `msix` appended after `release`. `msix` never needs `package` or
  `release`, so an MSIX failure never blocks the GitHub draft.
- **Actions** are pinned as the other jobs pin them: `checkout@v7`, `setup-dotnet@v6`, `upload-artifact@v7`. Those were the latest
  majors when checked (`gh release view`).
- **Version:** a manual run takes the input, even on a tag ref (K8); it must match `^\d+\.\d+\.\d+$` and reaches the script
  through `env:`, never inside the `run:` body. Otherwise the tag, by `package`'s `vX.Y.Z` rule.
- **Identity:** `Set-Identity.ps1` with the four repo variables through `env:`. Its one line sets `MSIX_SUFFIX` (empty, or
  `-placeholder-not-for-upload`), and `EXPECT_NAME` and `EXPECT_PUBLISHER` (the placeholders, or the variables trimmed as
  Set-Identity trims them). No `run:` body echoes a value. The runner shows `env:` values in its step headers, as the spec accepts.
- **Build:** the command in `CONTRIBUTING.md`, with `MarqueeManifest` and `MarqueeMsixOut` both absolute under `RUNNER_TEMP`
  (`MarqueeMsixOut` unquoted), and the version properties exactly as `package` passes them.
- **Check:** `Test-Package.ps1` against the expected identity and version.
- **WACK:** `continue-on-error`, plus a 30-minute step timeout, so a hung `appcert` can't use up the job's timeout before the upload.
- **Artifacts:** `Marquee-X.Y.Z-store-x64[-placeholder-not-for-upload]` (the top-level `*.msixupload` only, never `_Test\`;
  `if-no-files-found: error`) and `Marquee-X.Y.Z-wack` (`if: always()`, `if-no-files-found: ignore`). Both are kept 30 days (S21).
  There is no `gh release` and no `contents: write`.
- **Not on pull requests,** so a PR's CI only shows `msix` as skipped. Its first real run is a manual run of the Release workflow on
  the branch, or the first tag.

**`installer/msix/Invoke-Wack.ps1 -Upload -Publisher -Out`.**
- Its first statement after `param` refuses to run unless `GITHUB_ACTIONS` is `true`: it prints `WACK: refusing to run outside CI
  (it installs a package and trusts a certificate)` and exits 2.
- Then the spec's step 5 in order. With no `appcert.exe` under the App Certification Kit it prints `WACK: not on this runner`, adds
  that to the step summary, and exits 0. `signtool` is the newest Windows SDK one, else the restored BuildTools package's.
- The `.msix` copy, the PFX and the `.cer` live in a work folder under `RUNNER_TEMP`, never in `-Out`, which is uploaded. The
  certificate has the code-signing EKU and a one-day life; the random PFX password is masked in the log. Only the copy is signed.
- `finally` removes every package of that name that wasn't there before the run, the certificate from `CurrentUser\My` and
  `LocalMachine\TrustedPeople` (by thumbprint), and the work folder.
- The report is parsed defensively (`OVERALL_RESULT` anywhere, each `TEST`'s `RESULT` as a child or an attribute). The summary lists
  every failed test. The two known optional ones are **matched by name** ("blocked executables"; winmd, metadata or GUID), which is
  unverified until the first CI report. Anything else is called out. Exit 0 only for a `PASS` with no failure but the known ones.

**`CONTRIBUTING.md`.** The Store step is **6** and winget is **7**: the spec's "7" and "8" were off by one (pre-flight R8, K11).
The intro names the Store upload. The "must end in `\`" wording is corrected there and in Task 1's note above.

**Checks run locally.**
- **Parsers:** `Invoke-Wack.ps1` with the PowerShell parser (0 errors); `release.yml` with PyYAML (`actionlint` isn't installed). The
  parsed `msix` job has the keys above, and its steps the shells, conditions and artifact settings above.
- **The guard:** `pwsh -File installer/msix/Invoke-Wack.ps1 -Upload x -Publisher x -Out x` with `GITHUB_ACTIONS` unset printed the
  refusing line and exited 2. No `x` folder was created. This was the only local run of the script.
- **The dry run** of Version, Identity, Build and Check (never WACK): each `run:` body taken from the parsed YAML, run in a fresh
  `pwsh` in the repo root, with `GITHUB_ENV` a temp file read back between steps, `RUNNER_TEMP` under `%TEMP%\marquee-m11\`, a
  manual run with `0.0.2`, every `MSIX_*` unset, and `bin` and `obj` of App and Core deleted first. Result:
  `identity: placeholder (not for upload)`, the build wrote `Marquee.App_0.0.2.0_x64.msixupload`, `package check: ok (41 checks)`,
  and `MSIX_SUFFIX=-placeholder-not-for-upload`, so the artifact name is `Marquee-0.0.2-store-x64-placeholder-not-for-upload`.
- **The Version and Identity bodies alone:** a manual run on a tag ref took the input; a tag push gave the tag's version; an input
  of `1.2` failed. Four invented values gave `identity: set`, an empty suffix and the trimmed name; an invalid publisher failed with
  `identity: invalid (Publisher)`.
- `Get-AppxPackage *Marquee*` found no packages before or after. Nothing was installed, signed or trusted, and WACK never ran here.

### Task 6: the Store listing drafts and PRIVACY.md (2026-12-05)

**Files:** `docs/store/listing.md`, `docs/store/certification-notes.md`, `docs/store/screenshots.md` and `PRIVACY.md`.
- **The description** is 1,553 characters (the limit is 10,000). It opens with the Stremio disclosure, verbatim.
- **The Store links.** Dolby Vision Extensions (`9PLTG1LWPHLF`) and Dolby Access (`9N0866FS04W8`) were confirmed by opening their
  `apps.microsoft.com` pages, which name the apps. The HEVC and Dolby Digital Plus decoder links come from the README.
- **Precondition (M10), found in the code:** the host and the User-Agent `Marquee` (`GitHubReleaseFeed.cs:32-33`), once a day
  (`UpdateSchedule.cs:6,10`), the off states and the disclosure rule (`UpdateGate.cs:12-16`), the switch's label (`UpdateText.cs:13`),
  the disclosure notice (`UpdateText.cs:10`) and the Store's "off (packaged)" (`UpdateGate.cs:12`).
- **Screenshots.** Under N3 the driver takes shot 3 only (one run: `window 1920x1080`, `at 5 snap paused-card`, `quit`). It wrote a
  2902x1676 PNG (the window's pixels at the screen's scale), and opening it showed the paused card with the invented title
  "Lanternfield", S1 / E2 and the HD, 5.1 and EN badges. Shots 1, 2, 4, 5 and 6 are the owner's, by hand.

**Claims checked against the code (display-settings text).** Anchors are as of the rebased branch (pre-flight 2, K13).

| Claim (draft) | Code | Verdict | Final wording |
|---|---|---|---|
| "only when the user opens an HDR or Dolby Vision video" | `HdrContent.cs:16-19` (PQ, HLG, or DV presented as DV; an SDR-base DV file doesn't switch) | True, made exact | "an HDR10, HLG or Dolby Vision video" |
| "only on a display that supports HDR, and only if Windows HDR is off at that moment" | `HdrSession.cs:74-83` | True | Kept. Added: a display already in HDR is left alone |
| (missing) no switch without the restore record | `HdrSession.cs:85-91` | Add | "Marquee does not switch if it cannot first save the record it uses to put the display back" |
| "SDR videos, and displays without HDR, are never touched" | `HdrSession.cs:55-67` (an SDR item after a switch puts it back) | Overstated | "SDR videos never switch HDR on" |
| "for that one display only" | `MainWindow.xaml.cs:3270-3276` -> `HdrSession.MoveTo` `:112-121` | Incomplete | "for one display at a time", and a window move puts the first back and may switch the new one for the same video |
| "`SET_ADVANCED_COLOR_STATE` on older Windows 11 builds" | `WindowsHdrDisplay.cs:7-9, 111-134` (`SET_HDR_STATE` on 24H2+) | Imprecise | "on Windows 11 builds before 24H2" |
| "When it is off, Marquee never changes the setting" | `MainWindow.xaml.cs:683-696` (applies from the next open, never restores a switch already made); `App.xaml.cs:37-41` (crash restore ignores the consent) | False | "When it is off, Marquee never switches HDR on. It still puts back a switch it made earlier" |
| "the card reopens from the Setup link on Marquee's start screen" | `ReadyScreen.cs:77`, `MainWindow.xaml.cs:608`; hidden on a local-file launch `:627-631` | Incomplete | Added how a reviewer reaches it: start from the Start menu with no file, then choose Setup |
| "restores it when the video closes, when Marquee closes, and when the next item is SDR" | `_hdr` uses: `HdrSession.Dispose` at `OnClosed` (`MainWindow.xaml.cs:3444-3459`); SDR item `HdrSession.cs:55-62`; `MoveTo` `:3276`; crash and exit handlers `App.xaml.cs:22-32`. None on the Finished card | Wrong ("when the video closes") | "when Marquee's window closes, when the next video is SDR, and when the window moves to another display" |
| "the next launch ... restores the display before doing anything else" | `App.xaml.cs:37-41` (before the window opens, after Main's single-instance step; a launch handed to a running Marquee never runs it); an entry owned by a running process is left (`HdrSession.cs:168-173`); crash handlers `App.xaml.cs:22-32` | Imprecise | "The next time Marquee starts, it puts the display back before it opens its window. After an app error, Marquee also tries to put it back at once" |
| "HDR turns on before the video starts, and back off when you close the window" | `PrepareDisplayAsync` `MainWindow.xaml.cs:3161-3190`; `OnClosed` `:3444-3459` | True | Kept |
| The switch's label | `FirstRunCard.cs:46` | True | Kept verbatim |
| "on by default" | `FirstRunStore.cs:9` (`AutoHdr = true`) | True | Kept |
| "its choice is saved" | `MainWindow.xaml.cs:686-695`, `FirstRunStore.cs:53` | True | Kept |
| "The first-run card ... has a switch" on the Store copy | The update row is hidden when packaged (`FirstRunCard.cs:196`) | True | The notes name the card's two setup steps and the one switch |

**Claims checked against the code (`PRIVACY.md`).**

| Claim | Code | Verdict | Correction made |
|---|---|---|---|
| The lookup goes to `v3-cinemeta.strem.io`: a search, then the matched entry | `CinemetaClient.cs:15, 78, 112` | True. The search sends the title parsed from the file name, not the whole name | "takes the title it reads from the video's file name and sends it ... as a search" |
| Answers cached 30 days | `CinemetaCache.cs:24` (`AnswerLife`; a failure is kept 1 h) | True | Kept |
| Stremio's server: only `streamName`, from `127.0.0.1:11470` | `TitleChain.cs:63-73` (exactly that host and port) | True | Kept |
| 10 logs, 10 MB each | `LogRotation.cs:9`; `SessionLog.cs:12` | True | Kept |
| Masking | `LogMasker.cs:13-38` (query dropped, long ids to `<id>`, profile to `~`, other local paths cut to the file name) | True | Kept; adds that file names and titles stay |
| Resume entry | `ResumeStore.cs:11-13, 177-192`: file name, size, position, duration, last played, and (M9) subtitle offsets per track; 500 kept (`:21`) | The spec lists only "file name, size, position" | Lists all fields |
| `settings.json` | `SettingsStore.cs:19-22` (audio offset, `updateCheck`) | Missing in the spec | Added under "On the PC" |
| Other files | `AppPaths.cs:13-20`: `first-run.json`, `hdr-restore.json`, `cinemeta-cache.json`, `update.json`, `update-handoff.json`, `updates\` | Missing in the spec | Added (N4); the update files are GitHub copy only |
| One request a day, User-Agent `Marquee`, nothing else sent | `UpdateSchedule.cs:6`, `GitHubReleaseFeed.cs:32-33, 49-58` (Accept, API version and User-Agent headers; no version or id) | True | Kept |
| The disclosure before the first check | `UpdateGate.cs:16`, `UpdateText.cs:10` | True | Kept ("only after Marquee has told you") |
| Off switch | `UpdateText.cs:13`; `SettingsStore.cs:19`; `UpdateGate.cs:15` | True | Names the switch and the `settings.json` key |
| The Store copy never checks | `UpdateGate.cs:12`; the card's row is hidden | True | "never checks and never downloads" |
| Installer and `SHA256SUMS` download on the user's choice | `UpdateDownloader.cs:15, 106, 159` | Missing in the spec | Added (N4), the README's wording |
| Release page opens in the browser | `MainWindow.Update.cs:574-585` | Missing in the spec | Added (N4) |
| Hand-off file | `UpdateHandoff.cs:13-14` (a source for a few seconds, while an install runs) | Missing in the spec | Added under "On the PC" |
| "Nothing else is sent" | Grep of `src` for `HttpClient` and `LaunchUriAsync` found only: `CinemetaClient`, `TitleChain` (the local stats), `ResilientHttpSource` (the stream), `GitHubReleaseFeed`, `UpdateDownloader`, `UpdateHttp`, the release page, and `MainWindow.xaml.cs:701` (opens the Windows Default apps page, nothing sent) | True | Kept |

### Task 7: README, architecture, open items and AGENTS.md (2026-12-05)

- **Docs only.** README (Install, Updates and privacy, the command line, Logs), `docs/architecture.md` (section 1's layout; section 9's
  "Packaged (Store)" with the app-data, hand-off and build diagrams and the gating table, built from Task 2's Core names),
  `docs/open-items.md` ("M11 follow-ups") and `AGENTS.md`.
- **Two stale M10 statements, corrected here, not in the M10 design.**
  - `m10-update-check.md` says "M11 builds the Store's own card". M11 builds none (decision 4): the update row is hidden on the
    packaged card.
  - `m10-update-check.md` gives the reason a packaged build avoids the update files as "the folder may be shared with an unpackaged
    copy". Under S10 the folder is `LocalState`, private to the package. A packaged build never checks because the Store updates it.
- **The start line.** `(store)` is on the start line, the first line after the log's two-line header (`log folder:`, `log started,
  pid=`), not line 1 of the file. Owner check 5 and the docs say so.
- **The output folder.** The command shows `-p:MarqueeMsixOut=<folder>` with no trailing `\`: since Task 4 the build normalises it.
- **Task 6's wording nits** are fixed in `PRIVACY.md` and `docs/store/`: the title comes from Stremio's `streamName` for a stream; the
  zip copy runs the daily check too; the driver's screenshot is the whole window, not exactly 16:9; the package folder has a
  temporary-folder fallback.
