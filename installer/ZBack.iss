#define AppName "ZBack"
#define AppVersion "1.0.0"
#define ServiceName "ZBack"

[Setup]
AppId={{78D9B665-5EBB-44D8-A589-2E99D5B621A4}
AppName={#AppName}
AppVersion={#AppVersion}
DefaultDirName={autopf}\ZBack
DefaultGroupName=ZBack
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
OutputDir=..\artifacts\installer
OutputBaseFilename=ZBack-Setup
Compression=lzma
SolidCompression=yes
UninstallDisplayName=ZBack

[Files]
Source: "..\artifacts\ZBack.WindowsService\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
; Keep the service host explicit: this also makes an incomplete publish fail visibly
; during installation rather than leaving only the tray application installed.
Source: "..\artifacts\ZBack.WindowsService\ZBack.WindowsService.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\artifacts\ZBack.Tray\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
Source: "settings.install.yml"; DestDir: "{commonappdata}\ZBack"; DestName: "settings.yml"; Flags: onlyifdoesntexist

[Icons]
Name: "{userstartup}\ZBack"; Filename: "{app}\ZBack.Tray.exe"; WorkingDir: "{app}"

[Run]
Filename: "{app}\ZBack.Tray.exe"; Description: "Open ZBack tray app"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sys}\sc.exe"; Parameters: "stop {#ServiceName}"; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "delete {#ServiceName}"; Flags: runhidden waituntilterminated

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
var
  MaintenancePage: TInputOptionWizardPage;
  InstalledUninstaller: String;

function GetInstalledUninstaller(var UninstallerPath: String): Boolean;
var
  UninstallCommand: String;
  ClosingQuote: Integer;
begin
  Result := RegQueryStringValue(HKLM64, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{78D9B665-5EBB-44D8-A589-2E99D5B621A4}_is1', 'UninstallString', UninstallCommand);
  if not Result then
    Result := RegQueryStringValue(HKLM32, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{78D9B665-5EBB-44D8-A589-2E99D5B621A4}_is1', 'UninstallString', UninstallCommand);
  if not Result then
    Result := RegQueryStringValue(HKLM, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{78D9B665-5EBB-44D8-A589-2E99D5B621A4}_is1', 'UninstallString', UninstallCommand);

  if not Result then
    exit;

  if (Length(UninstallCommand) > 1) and (UninstallCommand[1] = '"') then
  begin
    ClosingQuote := Pos('"', Copy(UninstallCommand, 2, MaxInt));
    if ClosingQuote = 0 then
    begin
      Result := False;
      exit;
    end;

    UninstallerPath := Copy(UninstallCommand, 2, ClosingQuote - 1);
  end
  else
    UninstallerPath := UninstallCommand;

  Result := FileExists(UninstallerPath);
end;

procedure InitializeWizard();
begin
  if GetInstalledUninstaller(InstalledUninstaller) then
  begin
    MaintenancePage := CreateInputOptionPage(
      wpWelcome,
      'ZBack is already installed',
      'Choose an installation action',
      'Update replaces the ZBack program files and preserves your backup settings. Uninstall removes ZBack from this computer.',
      True,
      False);
    MaintenancePage.Add('Update ZBack');
    MaintenancePage.Add('Uninstall ZBack');
    MaintenancePage.Values[0] := True;
  end;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  ResultCode: Integer;
begin
  Result := True;

  if (MaintenancePage <> nil) and (CurPageID = MaintenancePage.ID) and MaintenancePage.Values[1] then
  begin
    if not Exec(InstalledUninstaller, '', '', SW_SHOWNORMAL, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
      MsgBox('ZBack could not be uninstalled (exit code ' + IntToStr(ResultCode) + ').', mbError, MB_OK)
    else
      MsgBox('ZBack has been uninstalled. Setup will now close.', mbInformation, MB_OK);

    WizardForm.Close;
    Result := False;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
  ServiceExecutable: String;
  CreateServiceArguments: String;
begin
  if CurStep = ssInstall then
  begin
    Exec(ExpandConstant('{sys}\sc.exe'), 'stop {#ServiceName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Exec(ExpandConstant('{sys}\sc.exe'), 'delete {#ServiceName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;

  if CurStep = ssPostInstall then
  begin
    ServiceExecutable := ExpandConstant('{app}\ZBack.WindowsService.exe');
    if not FileExists(ServiceExecutable) then
      RaiseException('The ZBack service program was not installed: ' + ServiceExecutable);

    CreateServiceArguments := 'create {#ServiceName} binPath= "' + ServiceExecutable + '" start= auto';
    if (not Exec(ExpandConstant('{sys}\sc.exe'), CreateServiceArguments, '', SW_HIDE, ewWaitUntilTerminated, ResultCode)) or (ResultCode <> 0) then
      RaiseException('Unable to create the ZBack Windows service (sc.exe exit code ' + IntToStr(ResultCode) + ').');

    if (not Exec(ExpandConstant('{sys}\sc.exe'), 'start {#ServiceName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode)) or (ResultCode <> 0) then
      RaiseException('The ZBack Windows service could not start (sc.exe exit code ' + IntToStr(ResultCode) + ').');
  end;
end;
