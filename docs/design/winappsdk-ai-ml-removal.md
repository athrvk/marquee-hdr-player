# The Windows App SDK's AI and ML runtime, removed

Marquee 0.9.0 shipped the Windows App SDK's AI and machine-learning runtime in all three packagings (the zip, the installer and the
Store `.msixupload`): `onnxruntime.dll` (20.7 MB), `DirectML.dll` (17.8 MB), the `Microsoft.Windows.AI.*` set and their helpers.
Marquee never calls any of it. The next release leaves it out: 49 files and 44 MB fewer, nothing else in the payload changed.

## Where the files came from

Windows App SDK 1.8 turned `Microsoft.WindowsAppSDK` into a metapackage: one exact pin per component package. Two of those
components are the AI and ML runtime. A self-contained build doesn't take the runtime files from the components: when the
`Runtime` package is referenced it unpacks the runtime's framework MSIX, which holds every component's files, AI and ML included.

```mermaid
flowchart LR
    meta["Microsoft.WindowsAppSDK<br/>(metapackage, 0.9.0)"] --> comps["Foundation, IXP, WinUI,<br/>DWrite, Widgets, Base"]
    meta --> aiml["AI, ML<br/>(+ System.Numerics.Tensors)"]
    meta --> rt["Runtime"]
    aiml -->|managed projections| out["publish folder<br/>zip, installer, MSIX"]
    rt -->|"framework MSIX,<br/>unpacked to obj\...\MsixContent"| msixc["runtime files +<br/>AppxManifest.xml"]
    msixc -->|every DLL, winmd, json| out
    msixc -->|activatable classes| man["Marquee.exe manifest<br/>(reg-free WinRT)"]
```

## What changed

`src/Marquee.App/Marquee.App.csproj`:

1. **Component references in place of the metapackage.** Foundation, InteractiveExperiences, WinUI, DWrite, Widgets and Runtime, at
   the metapackage's exact pins for 1.8.260921001; Base comes in through them. AI and ML are not referenced, so their managed
   projections and `System.Numerics.Tensors` are gone. The Runtime package's own build check (`VerifyReferencedWindowsAppSdkComponentVersions`)
   fails the build if a component's version doesn't match its runtime. On an SDK update, copy the pins from the new metapackage's nuspec.
2. **`RemoveWindowsAppSdkAiMl`,** a target that runs right after the SDK unpacks the framework MSIX (`AfterTargets="ExtractMicrosoftWindowsAppSDKMsixFiles"`).
   It deletes the AI/ML files from `MsixContent` and drops their `InProcessServer` and `ProxyStub` extensions from that folder's
   `AppxManifest.xml`. The exe manifest is generated from that file, so no class stays registered for a DLL that doesn't ship. The
   file list (`WindowsAppSdkAiMlFile`) is the AI and ML packages' `runtimes-framework\win-x64` files and winmds, as found in the MSIX.
3. **A guard in `installer/msix/Test-Package.ps1`.** The target hooks a private SDK target and names private properties, so an SDK
   update that renames them would bring the 44 MB back with no error. The package check now fails on `onnxruntime*.dll`,
   `DirectML.dll`, `Microsoft.Windows.AI.*` or `NpuDetect\` in the `.msix`, as it does on a `.lib` or `.pdb` (N6). It fails on a
   0.9.0-style package and passes on the new one (42 checks).
4. **`[InstallDelete]` in `installer/Marquee.iss`,** so an update over 0.9.0 doesn't keep the old files. The installer copies the
   publish folder over the install folder and removed nothing before, so the 49 files (44 MB) would stay behind, unused. The section
   names each of the 49 files by its exact path under `{app}` (`Type: files`, no wildcards, so nothing else in the folder can match)
   and removes `{app}\NpuDetect` only if it is then empty (`Type: dirifempty`). Inno Setup processes `[InstallDelete]` at the start of
   the install step, after the Preparing page has closed a running Marquee (`CloseApplications`; in update mode `InitializeSetup`
   first waits for the Marquee that started Setup), and before `[Files]`. On a fresh install, or a second update, the files aren't
   there and the entries do nothing. The uninstaller still lists them from the 0.9.0 install and skips them when missing.

   Checked by a dry reading, not a run (the installer is never run on the owner's machine, and the Inno compiler isn't installed
   here): the section has 50 well-formed entries with no wildcard, the 49 file names equal the comparison's gone list, each one is
   in the 0.9.0 output, and none is in the new output. The `Release` workflow compiles the script, so a syntax error fails there.

## Options not taken

- **Leaving out the Runtime package as well.** The build then takes each component's own files (`AddMicrosoftWindowsAppSDKPayloadFilesFromComponents`),
  which removes AI and ML with no target at all. But the component packages carry other builds than the runtime MSIX: that build had a
  different `Microsoft.Internal.FrameworkUdk.dll`, `Microsoft.UI.winmd` and two other winmds, and lost the runtime's deployment
  extension DLLs and `Microsoft.WindowsAppRuntime.Insights.Resource.dll`. That is a different runtime, not the same one minus AI/ML.
- **Only filtering the copied files** (`MicrosoftWindowsAppSDKFilesExcluded`). The exe manifest would still register the AI classes,
  pointing at DLLs that aren't there.

## The comparison

Release publish, the 0.9.0 csproj against the new one (`.superpowers/`, not committed):

| | Before | After |
|---|---|---|
| Publish folder | 529 files, 262.5 MB | 480 files, 218.5 MB |
| `.msix` in the upload | 553 entries | 504 entries |

- **Gone (49):** the native AI/ML DLLs (`onnxruntime.dll`, `onnxruntime_providers_shared.dll`, `DirectML.dll`,
  `Microsoft.Windows.AI.{AICapabilities,ContentSafety,Imaging,MachineLearning,Text}.dll`, `Microsoft.Graphics.Imaging.dll`,
  `Microsoft.Windows.Workloads*.dll`, `SessionHandleIPCProxyStub.dll`, `NpuDetect\NPUDetect.dll`: 14 in all), their 20 winmds, the 6
  `workloads*.json`, and the managed `Microsoft.Windows.AI.*.Projection.dll`, `Microsoft.Graphics.Imaging.Projection.dll`,
  `Microsoft.ML.OnnxRuntime.dll` and `System.Numerics.Tensors.dll`. The zip and the MSIX lose the same 49.
- **Added:** none.
- **Changed:** only Marquee's own files. `Marquee.exe` and `Marquee.dll` lose 4 KB, which is their embedded manifest: it drops exactly
  the 27 registrations for the 8 AI/ML DLLs (7 in-process servers and one proxy stub), and every DLL it still registers ships.
  `Marquee.dll`'s metadata (types, type and assembly references) is unchanged. `Marquee.deps.json` loses the AI/ML entries. In
  the MSIX, `AppxManifest.xml` is identical, and `AppxBlockMap.xml` and `[Content_Types].xml` (entry order only) follow the file list.
- `Test-Package.ps1` passes on the new package (42 checks with the guard).

## Notes

- **A local MSIX built after a zip publish, without a clean `obj`,** writes a `resources.pri` without the logos' scale and target-size
  qualifiers. That is not from this change (the baseline did the same), and CI builds from a clean checkout.
