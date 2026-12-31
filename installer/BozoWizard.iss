; Makes BozoWizard-Setup.exe with Inno Setup 6. Run build.ps1, which passes Version, Source and Output.
#ifndef Version
  #error Run build.ps1 instead.
#endif

#define AppName "Bozo Wizard"
#define Program "BozoWizard.exe"

[Setup]
; Never change this: Windows uses it to see that a new version replaces the old one.
AppId={{B0AA5C55-7A0E-4E5B-9C43-2D1B6B6F0C5E}
AppName={#AppName}
AppVersion={#Version}
AppPublisher={#AppName}
AppPublisherURL=https://github.com/RangerQuelloVero/Bozo-Wizard
VersionInfoVersion={#Version}
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
UninstallDisplayIcon={app}\{#Program}
UninstallDisplayName={#AppName}
; Makes Windows read the icon of the new version, not show the one it remembers.
ChangesAssociations=yes
SetupIconFile=..\WheelWizard\bozo.ico
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
; The code below waits for the launcher instead, as an update closes it only a moment later.
CloseApplications=no
OutputDir={#Output}
OutputBaseFilename=BozoWizard-Setup

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "it"; MessagesFile: "compiler:Languages\Italian.isl"

[CustomMessages]
en.StillOpen=Close Bozo Wizard, then press Retry.
it.StillOpen=Chiudi Bozo Wizard, poi premi Riprova.
en.RemoveData=Also delete the mods, settings, saves and Miis?%n%nThey are in %1
it.RemoveData=Cancellare anche mod, impostazioni, salvataggi e Mii?%n%nSono in %1
en.DataElsewhere=The mods, settings and saves are still in the folder you chose:%n%n%1
it.DataElsewhere=Mod, impostazioni e salvataggi sono ancora nella cartella che hai scelto:%n%n%1

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#Source}\{#Program}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#Program}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#Program}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#Program}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; After an update. Through Explorer, so the launcher does not keep the administrator rights of this installer.
Filename: "{win}\explorer.exe"; Parameters: """{app}\{#Program}"""; Flags: nowait; Check: WizardSilent

[Code]
const
  RunningMutex = 'BozoWizard-Running';
  { Uninstalling from the launcher deletes the mods first, which can take minutes. }
  SilentSeconds = 600;

function WaitUntilClosed(Silent: Boolean): Boolean;
var
  Waited: Integer;
begin
  Waited := 0;
  while CheckForMutexes(RunningMutex) do
  begin
    if Silent then
    begin
      if Waited >= SilentSeconds * 2 then
      begin
        Result := False;
        Exit;
      end;
      Sleep(500);
      Waited := Waited + 1;
    end
    else if MsgBox(CustomMessage('StillOpen'), mbInformation, MB_RETRYCANCEL) <> IDRETRY then
    begin
      Result := False;
      Exit;
    end;
  end;
  Result := True;
end;

function InitializeSetup: Boolean;
begin
  Result := WaitUntilClosed(WizardSilent);
end;

function InitializeUninstall: Boolean;
begin
  Result := WaitUntilClosed(UninstallSilent);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Data: String;
begin
  { The launcher's own Uninstall page has already asked. }
  if (CurUninstallStep <> usPostUninstall) or UninstallSilent then
    Exit;
  if RegQueryStringValue(HKCU, 'Software\BozoWizard', 'AppDataLocation', Data) and DirExists(Data) then
  begin
    MsgBox(FmtMessage(CustomMessage('DataElsewhere'), [Data]), mbInformation, MB_OK);
    Exit;
  end;
  Data := ExpandConstant('{userappdata}\BozoWizard');
  if DirExists(Data) and
     (MsgBox(FmtMessage(CustomMessage('RemoveData'), [Data]), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES) then
    DelTree(Data, True, True, True);
end;
