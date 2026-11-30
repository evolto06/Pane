; Pane's setup wizard (Inno Setup 6). Built by scripts\release.ps1 for each architecture:
;   ISCC.exe /DAppVersion=0.3.0 /DRid=win-x64 /DSourceDir=..\artifacts\Pane-win-x64 /O..\artifacts installer\Pane.iss
; It installs for all users under Program Files (so it asks for administrator approval), adds a Start menu
; shortcut and an optional desktop one, and registers an uninstaller in Settings > Apps. "Update and restart"
; runs the same setup silently (see Updater\apply-update.ps1). Settings, tabs and passwords live in
; %LOCALAPPDATA%\SearchWin and Credential Manager, so installing, updating and uninstalling leave them alone.

#ifndef AppVersion
  #error Pass /DAppVersion=X.Y.Z
#endif
#ifndef Rid
  #define Rid "win-x64"
#endif
#ifndef SourceDir
  #define SourceDir "..\artifacts\Pane-" + Rid
#endif

#if Rid == "win-arm64"
  #define Arch "arm64"
#else
  #define Arch "x64compatible"
#endif

[Setup]
; Never change AppId: it is how Windows and later setups recognise an existing install.
AppId={{D18CD2FC-CDCB-479B-84FD-8CAC99FB11C6}
AppName=Pane
AppVersion={#AppVersion}
AppVerName=Pane {#AppVersion}
AppPublisher=Pane
AppPublisherURL=https://github.com/evolto06/Pane
AppSupportURL=https://github.com/evolto06/Pane/issues
AppUpdatesURL=https://github.com/evolto06/Pane/releases
VersionInfoVersion={#AppVersion}.0
VersionInfoProductName=Pane
DefaultDirName={autopf}\Pane
DefaultGroupName=Pane
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed={#Arch}
ArchitecturesInstallIn64BitMode={#Arch}
MinVersion=10.0.19041
LicenseFile=..\LICENSE
SetupIconFile=..\src\SearchWin\Assets\AppIcon.ico
UninstallDisplayIcon={app}\Pane.exe
UninstallDisplayName=Pane
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
OutputBaseFilename=Pane-{#AppVersion}-{#Rid}-setup
; Pane is closed by the [Code] below (it waits, or asks), not by Restart Manager.
CloseApplications=no

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Pane"; Filename: "{app}\Pane.exe"
Name: "{autodesktop}\Pane"; Filename: "{app}\Pane.exe"; Tasks: desktopicon

[Run]
; runasoriginaluser: Pane must never run with the administrator rights setup was given.
Filename: "{app}\Pane.exe"; Description: "{cm:LaunchProgram,Pane}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Registry]
; Pane registers itself as a browser for the person at each launch (Store\DefaultBrowser.cs). Uninstalling removes
; that registration so Windows does not keep offering a Pane that is gone. Nothing is written at install.
Root: HKCU; Subkey: "Software\Clients\StartMenuInternet\Pane"; Flags: uninsdeletekey dontcreatekey
Root: HKCU; Subkey: "Software\Classes\PaneHTML"; Flags: uninsdeletekey dontcreatekey
Root: HKCU; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "Pane"; Flags: uninsdeletevalue dontcreatekey

; No [InstallDelete] or [UninstallDelete] of the whole folder: the person may have picked a folder that holds
; other things. The uninstall log already covers every file each version installed.

[Code]
const
  PaneMutex = 'Local\SearchWin_SingleInstance_v1_Mutex';

function PaneIsOpen(): Boolean;
begin
  Result := CheckForMutexes(PaneMutex);
end;

{ Silent (an update): Pane is closing on its own, so wait up to a minute. Otherwise ask the person to close it. }
function PaneClosed(Silent: Boolean): Boolean;
var
  Waited: Integer;
begin
  Result := True;
  if Silent then
  begin
    Waited := 0;
    while PaneIsOpen() and (Waited < 120) do
    begin
      Sleep(500);
      Waited := Waited + 1;
    end;
    Result := not PaneIsOpen();
  end
  else
    while PaneIsOpen() do
      if MsgBox('Pane is open. Close it, then press OK to continue.', mbInformation, MB_OKCANCEL) = IDCANCEL then
      begin
        Result := False;
        Exit;
      end;
end;

function InitializeSetup(): Boolean;
begin
  Result := PaneClosed(WizardSilent());
end;

function InitializeUninstall(): Boolean;
begin
  Result := PaneClosed(UninstallSilent());
end;
