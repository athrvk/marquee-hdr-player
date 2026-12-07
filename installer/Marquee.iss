; Marquee per-user installer. ISCC defines: AppVersion, SourceDir.
#ifndef AppVersion
  #error Pass /DAppVersion=<x.y.z>
#endif
#ifndef SourceDir
  #error Pass /DSourceDir=<absolute path of the published Marquee folder>
#endif

[Setup]
; AppId identifies the install for upgrades and uninstall. Never change it after the first release.
AppId={{3949B6B7-5552-46D7-8B2F-9699951EF32D}
AppName=Marquee
AppVersion={#AppVersion}
AppPublisher=Marquee contributors
AppPublisherURL=https://github.com/athrvk/marquee-hdr-player
AppSupportURL=https://github.com/athrvk/marquee-hdr-player/issues
AppUpdatesURL=https://github.com/athrvk/marquee-hdr-player/releases
; SetupMutex is held while Setup runs; Marquee reads it to tell "still installing" from "the install has ended".
; A running copy is closed through the Restart Manager (CloseApplications) so its files aren't left locked.
SetupMutex=MarqueeSetup
CloseApplications=yes
RestartApplications=no
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\Marquee
DisableDirPage=yes
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputBaseFilename=Marquee-{#AppVersion}-setup
SetupIconFile=..\src\Marquee.App\Assets\Marquee.ico
UninstallDisplayIcon={app}\Marquee.exe
WizardStyle=modern
Compression=lzma2
SolidCompression=yes

[InstallDelete]
; The Windows App SDK's AI and ML runtime, shipped up to 0.9.0 and left out since (docs/design/winappsdk-ai-ml-removal.md).
; An update over 0.9.0 would otherwise keep these 49 files. Exact names only: never a wildcard in the app folder.
Type: files; Name: "{app}\DirectML.dll"
Type: files; Name: "{app}\Microsoft.Graphics.Imaging.dll"
Type: files; Name: "{app}\Microsoft.Graphics.Imaging.Projection.dll"
Type: files; Name: "{app}\Microsoft.Graphics.Imaging.winmd"
Type: files; Name: "{app}\Microsoft.Graphics.ImagingInternal.ImageObjectRemover.winmd"
Type: files; Name: "{app}\Microsoft.Graphics.ImagingInternal.winmd"
Type: files; Name: "{app}\Microsoft.Graphics.Internal.Imaging.winmd"
Type: files; Name: "{app}\Microsoft.ML.OnnxRuntime.dll"
Type: files; Name: "{app}\Microsoft.Windows.AI.AICapabilities.dll"
Type: files; Name: "{app}\Microsoft.Windows.AI.ContentModerationInternal.winmd"
Type: files; Name: "{app}\Microsoft.Windows.AI.ContentSafety.dll"
Type: files; Name: "{app}\Microsoft.Windows.AI.ContentSafety.Projection.dll"
Type: files; Name: "{app}\Microsoft.Windows.AI.ContentSafety.winmd"
Type: files; Name: "{app}\Microsoft.Windows.AI.Foundation.Projection.dll"
Type: files; Name: "{app}\Microsoft.Windows.AI.Foundation.winmd"
Type: files; Name: "{app}\Microsoft.Windows.AI.FoundationInternal.winmd"
Type: files; Name: "{app}\Microsoft.Windows.AI.GenerativeInternal.winmd"
Type: files; Name: "{app}\Microsoft.Windows.AI.Imaging.dll"
Type: files; Name: "{app}\Microsoft.Windows.AI.Imaging.Projection.dll"
Type: files; Name: "{app}\Microsoft.Windows.AI.Imaging.winmd"
Type: files; Name: "{app}\Microsoft.Windows.AI.MachineLearning.dll"
Type: files; Name: "{app}\Microsoft.Windows.AI.MachineLearning.Projection.dll"
Type: files; Name: "{app}\Microsoft.Windows.AI.MachineLearning.winmd"
Type: files; Name: "{app}\Microsoft.Windows.AI.Projection.dll"
Type: files; Name: "{app}\Microsoft.Windows.AI.Text.dll"
Type: files; Name: "{app}\Microsoft.Windows.AI.Text.Projection.dll"
Type: files; Name: "{app}\Microsoft.Windows.AI.Text.winmd"
Type: files; Name: "{app}\Microsoft.Windows.AI.winmd"
Type: files; Name: "{app}\Microsoft.Windows.Internal.Vision.winmd"
Type: files; Name: "{app}\Microsoft.Windows.Private.Workloads.SessionManager.winmd"
Type: files; Name: "{app}\Microsoft.Windows.PrivateCommon.winmd"
Type: files; Name: "{app}\Microsoft.Windows.SemanticSearch.winmd"
Type: files; Name: "{app}\Microsoft.Windows.Vision.winmd"
Type: files; Name: "{app}\Microsoft.Windows.VisionInternal.winmd"
Type: files; Name: "{app}\Microsoft.Windows.Workloads.dll"
Type: files; Name: "{app}\Microsoft.Windows.Workloads.Resources_ec.dll"
Type: files; Name: "{app}\Microsoft.Windows.Workloads.Resources.dll"
Type: files; Name: "{app}\Microsoft.Windows.Workloads.winmd"
Type: files; Name: "{app}\NpuDetect\NPUDetect.dll"
Type: files; Name: "{app}\onnxruntime_providers_shared.dll"
Type: files; Name: "{app}\onnxruntime.dll"
Type: files; Name: "{app}\SessionHandleIPCProxyStub.dll"
Type: files; Name: "{app}\System.Numerics.Tensors.dll"
Type: files; Name: "{app}\workloads.365.json"
Type: files; Name: "{app}\workloads.j32.json"
Type: files; Name: "{app}\workloads.json"
Type: files; Name: "{app}\workloads.lnl.json"
Type: files; Name: "{app}\workloads.qnn.json"
Type: files; Name: "{app}\workloads.stx.json"
Type: dirifempty; Name: "{app}\NpuDetect"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\Marquee"; Filename: "{app}\Marquee.exe"

[Run]
Filename: "{app}\Marquee.exe"; Parameters: "--register"; Flags: runhidden waituntilterminated; Check: not IsMarqueeUpdate
; Update mode only: reopen Marquee once the files are in place. Not a postinstall entry, so no checkbox comes back.
Filename: "{app}\Marquee.exe"; Parameters: "--after-update"; Flags: nowait; Check: IsMarqueeUpdate
; No "Launch Marquee" entry on the last page: its checkbox drew out of line at 150 % scaling. Marquee opens from Stremio, a file or the Start menu.

; No [UninstallDelete]: %LOCALAPPDATA%\Marquee (resume, cache, logs, HDR record) is kept; only the app folder goes.
[UninstallRun]
Filename: "{app}\Marquee.exe"; Parameters: "--unregister"; Flags: runhidden waituntilterminated; RunOnceId: "Unregister"

[Code]
const
  SYNCHRONIZE = $00100000;
  WAIT_TIMEOUT = $00000102;

function OpenProcess(Access: Cardinal; Inherit: Boolean; Pid: Cardinal): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(Handle: THandle; Milliseconds: Cardinal): Cardinal;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

{ Update mode is Marquee's own switch; the app only passes it together with /VERYSILENT. }
function IsMarqueeUpdate: Boolean;
begin
  Result := ExpandConstant('{param:MARQUEEUPDATE|0}') = '1';
end;

{ Update mode: wait for the Marquee that started this Setup to exit (bounded), then let Restart Manager handle the rest. }
function InitializeSetup: Boolean;
var
  Pid: Integer;
  Handle: THandle;
begin
  Result := True;
  if not IsMarqueeUpdate then Exit;
  Pid := StrToIntDef(ExpandConstant('{param:MARQUEEPID|0}'), 0);
  if Pid <= 0 then Exit;
  Handle := OpenProcess(SYNCHRONIZE, False, Pid);
  if Handle = 0 then Exit; { already gone }
  if WaitForSingleObject(Handle, 60000) = WAIT_TIMEOUT then
    Log('Marquee did not exit within 60 s; Restart Manager will close it');
  CloseHandle(Handle);
end;
