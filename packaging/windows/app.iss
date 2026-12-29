; Inno Setup: the Windows installer of Audio Nodes (built by .github/workflows/release.yml from the zip's folder).
; One for every PC: AudioNodes.exe runs as 32-bit, 64-bit or ARM64, whatever Windows is.
; Installs for the person who runs it, so Windows doesn't ask for an administrator.
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif

[Setup]
AppId={{98D55248-4509-5A1D-A5BF-2760E2A257FE}
AppName=Audio Nodes
AppVersion={#AppVersion}
AppPublisher=MC OS
AppPublisherURL=https://github.com/MCOperatingSystem/Audio-nodes
DefaultDirName={autopf}\Audio Nodes
DisableProgramGroupPage=yes
DisableDirPage=auto
OutputDir=..\..\out
OutputBaseFilename=audionodes-{#AppVersion}-windows-setup
Compression=lzma2/max
SolidCompression=yes
ArchitecturesInstallIn64BitMode=x64compatible or arm64
PrivilegesRequired=lowest
WizardStyle=modern
SetupIconFile=..\..\icon\AudioNodes.ico
UninstallDisplayIcon={app}\AudioNodes.exe
UninstallDisplayName=Audio Nodes
CloseApplications=force
RestartApplications=no
#ifdef Sign
SignTool=mcos
#endif

[Tasks]
Name: "desktopicon"; Description: "Put Audio Nodes on the desktop"; Flags: unchecked

[Files]
Source: "..\..\zip\AudioNodes\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{autoprograms}\Audio Nodes"; Filename: "{app}\AudioNodes.exe"
Name: "{autodesktop}\Audio Nodes"; Filename: "{app}\AudioNodes.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\AudioNodes.exe"; Description: "Open Audio Nodes"; Flags: nowait postinstall skipifsilent
