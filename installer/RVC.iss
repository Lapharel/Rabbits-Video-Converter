; Rabbit's Video Converter – Inno Setup 6.3+ script
; Per-user installation (no admin rights / UAC), context menu in HKCU, clean uninstall.
; Built by build.ps1:  ISCC /DAppVersion=1.1.0 /DPublishDir=..\artifacts\publish RVC.iss

#ifndef AppVersion
  #define AppVersion "1.1.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish"
#endif

#define AppName "Rabbit's Video Converter"
#define AppExe "RVC.exe"

[Setup]
AppId={{6B1E3B0C-7A51-4E58-9C9B-52A0D3F0B0A1}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Rabbit DoesStuff – Raphael Busse
AppCopyright=© 2026 Rabbit DoesStuff – Raphael Busse
AppPublisherURL=https://github.com/Lapharel/Rabbits-Video-Converter
AppSupportURL=https://www.paypal.com/paypalme/raphaelbusse
DefaultDirName={localappdata}\Programs\RVC
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputBaseFilename=RVC-{#AppVersion}-Setup
SetupIconFile=..\src\RVC.App\Assets\rvc.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
LicenseFile=..\LICENSE
ChangesAssociations=yes

[Languages]
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
de.ContextMenuTask=Explorer-Kontextmenü „Rabbit’s Video Converter“ für Videodateien
en.ContextMenuTask=Explorer context menu “Rabbit’s Video Converter” for video files
de.DesktopTask=Desktop-Verknüpfung
en.DesktopTask=Desktop shortcut
de.IntegrationGroup=Integration:
en.IntegrationGroup=Integration:
de.LaunchApp=Rabbit’s Video Converter starten
en.LaunchApp=Launch Rabbit’s Video Converter

[Tasks]
Name: "contextmenu"; Description: "{cm:ContextMenuTask}"; GroupDescription: "{cm:IntegrationGroup}"
Name: "desktopicon"; Description: "{cm:DesktopTask}"; GroupDescription: "{cm:IntegrationGroup}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\ffmpeg\*"; DestDir: "{app}\ffmpeg"; Flags: ignoreversion recursesubdirs
Source: "{#PublishDir}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Parameters: "--register --silent"; Tasks: contextmenu; Flags: runhidden waituntilterminated
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\{#AppExe}"; Parameters: "--unregister --silent"; Flags: runhidden waituntilterminated; RunOnceId: "UnregisterContextMenu"

[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\RVC"
Type: filesandordirs; Name: "{userappdata}\RVC"

[Code]
const
  VerbKey = '\shell\RabbitsVideoConverter';
  ExtList = '.mp4,.mov,.mkv,.avi,.webm,.m4v,.wmv,.flv,.ts,.mts,.m2ts,.mpg,.mpeg,.3gp,.ogv,.vob,.mxf,.f4v,.divx,.asf';

{ Removes the context menu keys directly as well – also if RVC.exe could not run. }
procedure RemoveContextMenu();
var
  Rest, Ext: String;
  P: Integer;
begin
  Rest := ExtList;
  while Rest <> '' do
  begin
    P := Pos(',', Rest);
    if P = 0 then begin Ext := Rest; Rest := ''; end
    else begin Ext := Copy(Rest, 1, P - 1); Delete(Rest, 1, P); end;
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Classes\SystemFileAssociations\' + Ext + VerbKey);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  { re-install without the context menu task → remove old entries }
  if (CurStep = ssPostInstall) and (not WizardIsTaskSelected('contextmenu')) then
    RemoveContextMenu();
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    RemoveContextMenu();
end;
