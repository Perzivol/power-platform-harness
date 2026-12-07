; Shared Inno Setup script for both harness installers. Not compiled on its own:
; ProCntrlSL.iss and CodeApps.iss define the app-specific values, then #include this file.
; Build with scripts\Build-Installers.ps1, which publishes the app and passes SourceDir/AppVersion.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef SourceDir
  #error SourceDir must point at the published app folder. Build with scripts\Build-Installers.ps1.
#endif
#ifndef OutputDir
  #define OutputDir "..\out\installers"
#endif

#define RegKey "Software\PowerPlatformHarness\" + AppKey

[Setup]
AppId={#AppGuid}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Power Platform Harness
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} Setup
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
; Per-machine by default (Program Files, needs admin). Users without admin rights can choose
; "Install for me only", and IT can force it with /CURRENTUSER.
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename={#SetupBaseName}-{#AppVersion}
SetupIconFile={#AppIcon}
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
SetupLogging=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
#ifdef LocalDevTask
Name: "localdev"; Description: "Local development: run code app projects from a folder (needs Node.js)"; GroupDescription: "Developer tools:"; Flags: unchecked
#endif

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "appsettings.json,*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs
; Keep a locally edited appsettings.json on upgrade. Sign-in settings normally come from the
; registry values below instead.
Source: "{#SourceDir}\appsettings.json"; DestDir: "{app}"; Flags: onlyifdoesntexist

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; AppUserModelID: "{#AppUserModelId}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; AppUserModelID: "{#AppUserModelId}"; Tasks: desktopicon

[Registry]
; HKA = HKLM for a per-machine install, HKCU for a per-user install. The app reads these
; (and the same names under SOFTWARE\Policies\PowerPlatformHarness) over appsettings.json.
Root: HKA; Subkey: "Software\PowerPlatformHarness"; Flags: uninsdeletekeyifempty
Root: HKA; Subkey: "{#RegKey}"; Flags: uninsdeletekeyifempty
Root: HKA; Subkey: "{#RegKey}"; ValueType: string; ValueName: "ClientId"; ValueData: "{code:GetSetting|ClientId}"; Check: HasSetting('ClientId'); Flags: uninsdeletevalue
Root: HKA; Subkey: "{#RegKey}"; ValueType: string; ValueName: "TenantId"; ValueData: "{code:GetSetting|TenantId}"; Check: HasSetting('TenantId'); Flags: uninsdeletevalue
Root: HKA; Subkey: "{#RegKey}"; ValueType: string; ValueName: "Cloud"; ValueData: "{code:GetSetting|Cloud}"; Check: HasSetting('Cloud'); Flags: uninsdeletevalue
Root: HKA; Subkey: "{#RegKey}"; ValueType: string; ValueName: "AutoSignIn"; ValueData: "{code:GetSetting|AutoSignIn}"; Check: HasSetting('AutoSignIn'); Flags: uninsdeletevalue
#ifdef AskUniqueName
Root: HKA; Subkey: "{#RegKey}"; ValueType: string; ValueName: "AppUniqueName"; ValueData: "{code:GetSetting|AppUniqueName}"; Check: HasSetting('AppUniqueName'); Flags: uninsdeletevalue
#endif
#ifdef LocalDevTask
Root: HKA; Subkey: "{#RegKey}"; ValueType: string; ValueName: "ShowLocalDevelopment"; ValueData: "1"; Tasks: localdev; Flags: uninsdeletevalue
Root: HKA; Subkey: "{#RegKey}"; ValueType: string; ValueName: "ShowLocalDevelopment"; ValueData: "0"; Tasks: not localdev; Flags: uninsdeletevalue
#endif

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#StringChange(AppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
const
  WebView2ClientKey = 'Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';

var
  SettingsPage: TInputQueryWizardPage;

function IsHexChar(C: Char): Boolean;
begin
  Result := ((C >= '0') and (C <= '9')) or ((C >= 'a') and (C <= 'f')) or ((C >= 'A') and (C <= 'F'));
end;

function IsGuid(S: String): Boolean;
var
  I: Integer;
begin
  Result := Length(S) = 36;
  if not Result then Exit;
  for I := 1 to 36 do
  begin
    if (I = 9) or (I = 14) or (I = 19) or (I = 24) then
      Result := S[I] = '-'
    else
      Result := IsHexChar(S[I]);
    if not Result then Exit;
  end;
end;

{ Value from the command line (/CLIENTID=...), otherwise what an earlier install stored. }
function InitialSetting(Name: String): String;
begin
  Result := Trim(ExpandConstant('{param:' + Uppercase(Name) + '|}'));
  if Result = '' then
    if not RegQueryStringValue(HKA, '{#RegKey}', Name, Result) then
      Result := '';
end;

{ Settings shown on the wizard page; Cloud and AutoSignIn are command-line only. }
function PageIndex(Name: String): Integer;
begin
  Result := -1;
  if Name = 'ClientId' then Result := 0
  else if Name = 'TenantId' then Result := 1
#ifdef AskUniqueName
  else if Name = 'AppUniqueName' then Result := 2
#endif
  ;
end;

function GetSetting(Name: String): String;
var
  I: Integer;
begin
  I := PageIndex(Name);
  if (I >= 0) and (SettingsPage <> nil) then
    Result := Trim(SettingsPage.Values[I])
  else
    Result := InitialSetting(Name);
end;

function HasSetting(Name: String): Boolean;
begin
  Result := GetSetting(Name) <> '';
end;

function WebView2Installed: Boolean;
var
  Version: String;
begin
  Result :=
    (RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\' + WebView2ClientKey, 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0')) or
    (RegQueryStringValue(HKCU, 'Software\' + WebView2ClientKey, 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0'));
end;

function InitializeSetup: Boolean;
var
  ClientId: String;
begin
  Result := True;
  ClientId := Trim(ExpandConstant('{param:CLIENTID|}'));
  if (ClientId <> '') and not IsGuid(ClientId) then
  begin
    SuppressibleMsgBox('/CLIENTID must be the application (client) ID of the app registration, a GUID such as 11111111-2222-3333-4444-555555555555.',
      mbCriticalError, MB_OK, IDOK);
    Result := False;
    Exit;
  end;
  if not WebView2Installed then
    SuppressibleMsgBox('{#AppName} needs the Microsoft Edge WebView2 Runtime, which is not installed on this PC.' + #13#10#13#10 +
      'Setup will continue. Install the runtime before starting {#AppName}: https://go.microsoft.com/fwlink/p/?LinkId=2124703',
      mbInformation, MB_OK, IDOK);
end;

procedure InitializeWizard;
begin
  SettingsPage := CreateInputQueryPage(wpSelectTasks,
    'Microsoft sign-in',
    'Which Entra ID app registration should {#AppName} use?',
    'From your IT team. Leave empty if Intune or Group Policy sets them.');
  SettingsPage.Add('Application (client) ID:', False);
  SettingsPage.Add('Tenant ID or domain (empty = any work account):', False);
#ifdef AskUniqueName
  SettingsPage.Add('App unique name, with publisher prefix:', False);
#endif
  SettingsPage.Values[0] := InitialSetting('ClientId');
  SettingsPage.Values[1] := InitialSetting('TenantId');
#ifdef AskUniqueName
  SettingsPage.Values[2] := InitialSetting('AppUniqueName');
#endif
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (SettingsPage <> nil) and (CurPageID = SettingsPage.ID) and
     (Trim(SettingsPage.Values[0]) <> '') and not IsGuid(Trim(SettingsPage.Values[0])) then
  begin
    MsgBox('The application (client) ID must be a GUID, for example 11111111-2222-3333-4444-555555555555.', mbError, MB_OK);
    Result := False;
  end;
end;

{ A value cleared on the wizard page is removed, so appsettings.json applies again. }
procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    if not HasSetting('ClientId') then RegDeleteValue(HKA, '{#RegKey}', 'ClientId');
    if not HasSetting('TenantId') then RegDeleteValue(HKA, '{#RegKey}', 'TenantId');
#ifdef AskUniqueName
    if not HasSetting('AppUniqueName') then RegDeleteValue(HKA, '{#RegKey}', 'AppUniqueName');
#endif
  end;
end;
