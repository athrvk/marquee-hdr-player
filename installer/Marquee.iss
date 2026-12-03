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
; Marquee has no mutex: a running copy is closed through the Restart Manager so its files aren't left locked.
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

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\Marquee"; Filename: "{app}\Marquee.exe"

[Run]
Filename: "{app}\Marquee.exe"; Parameters: "--register"; Flags: runhidden waituntilterminated
; No "Launch Marquee" entry on the last page: its checkbox drew out of line at 150 % scaling. Marquee opens from Stremio, a file or the Start menu.

; No [UninstallDelete]: %LOCALAPPDATA%\Marquee (resume, cache, logs, HDR record) is kept; only the app folder goes.
[UninstallRun]
Filename: "{app}\Marquee.exe"; Parameters: "--unregister"; Flags: runhidden waituntilterminated; RunOnceId: "Unregister"
