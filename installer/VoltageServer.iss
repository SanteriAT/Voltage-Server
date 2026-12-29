; Voltage Server installer (Inno Setup 6).
; Build:  "%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe" installer\VoltageServer.iss
; Needs:  VoltageServer.exe published as one file. Build-Installer.ps1 packs the finished EXE;
;         release.ps1 builds the EXE first. /DServerExe=<path> picks another EXE.

#define AppName "Voltage Server"
; release.ps1 passes the version (/DAppVersion=1.2.0); otherwise it's read from the built exe.
#ifndef ServerExe
  #define ServerExe "..\server\publish\VoltageServer.exe"
#endif
#ifndef AppVersion
  #define AppVersion GetStringFileInfo(ServerExe, "ProductVersion")
#endif
#define AppExe "VoltageServer.exe"
#define FirewallRule "Voltage Server"

[Setup]
AppId={{6C9F2B0E-4C51-4E3A-9D0B-2F6A1E7B5C13}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Voltage
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; Admin rights: Program Files and the firewall rule.
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=Output
OutputBaseFilename=VoltageServer-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
InfoBeforeFile=HowItWorks.txt
UninstallDisplayIcon={app}\{#AppExe}
SetupIconFile=..\server\VoltageServer\Assets\VoltageServer.ico
; A running server (it may be hidden in the tray) is found and stopped in PrepareToInstall below,
; after asking. Restart Manager (CloseApplications) is the backstop for anything still using files.
; (AppId above stays the same forever: changing it would make Windows see a different program
; and leave the old one installed.)
CloseApplications=force
RestartApplications=no
; The data folder is the user's Documents\Voltage Server (settings.json is written there).
UsedUserAreasWarning=no

; Up to 1.15.0 the program was VoltageServer.exe and about 600 files next to it; now it's one EXE.
; Updating deletes those files (only when the older version is really there, see OldVersionFound).
; Nothing here touches the data in Documents\Voltage Server.
[InstallDelete]
#define OldList FileOpen(AddBackslash(SourcePath) + "OldFiles.txt")
#define OldFile ""
#sub DeleteOldFile
  #expr OldFile = Trim(FileRead(OldList))
  #if Len(OldFile) > 0 && Copy(OldFile, 1, 1) != ";"
Type: files; Name: "{app}\{#OldFile}"; Check: OldVersionFound
  #endif
#endsub
#for {0; !FileEof(OldList); 0} DeleteOldFile
#expr FileClose(OldList)
Type: dirifempty; Name: "{app}\cs"; Check: OldVersionFound
Type: dirifempty; Name: "{app}\de"; Check: OldVersionFound
Type: dirifempty; Name: "{app}\es"; Check: OldVersionFound
Type: dirifempty; Name: "{app}\fr"; Check: OldVersionFound
Type: dirifempty; Name: "{app}\it"; Check: OldVersionFound
Type: dirifempty; Name: "{app}\ja"; Check: OldVersionFound
Type: dirifempty; Name: "{app}\ko"; Check: OldVersionFound
Type: dirifempty; Name: "{app}\pl"; Check: OldVersionFound
Type: dirifempty; Name: "{app}\pt-BR"; Check: OldVersionFound
Type: dirifempty; Name: "{app}\ru"; Check: OldVersionFound
Type: dirifempty; Name: "{app}\seed"; Check: OldVersionFound
Type: dirifempty; Name: "{app}\tr"; Check: OldVersionFound
Type: dirifempty; Name: "{app}\zh-Hans"; Check: OldVersionFound
Type: dirifempty; Name: "{app}\zh-Hant"; Check: OldVersionFound

[Files]
Source: "{#ServerExe}"; DestDir: "{app}"; DestName: "{#AppExe}"; Flags: ignoreversion
Source: "DrinkPhotos.html"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\KAYTTOOHJE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "Guide.html"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
; AppUserModelID: the same identity the program sets for itself (App.AppId), so a pinned
; shortcut and the running window are one taskbar button.
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; AppUserModelID: "fi.alaturkia.voltageserver"
Name: "{autoprograms}\{#AppName} guide"; Filename: "{app}\Guide.html"
Name: "{autoprograms}\{#AppName} drink photo guide"; Filename: "{app}\DrinkPhotos.html"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon; AppUserModelID: "fi.alaturkia.voltageserver"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked
Name: "autostart"; Description: "Start Voltage Server when I sign in to Windows (can be changed later on the Connection tab)"; Flags: unchecked

[Registry]
; The same entry the Connection tab's "Start when I sign in" writes. Removed on uninstall either way.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#AppName}"; ValueData: """{app}\{#AppExe}"" --startup"; Tasks: autostart; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "{#AppName}"; Flags: uninsdeletevalue dontcreatekey

[Run]
Filename: "{app}\{#AppExe}"; Description: "Start Voltage Server now"; Flags: nowait postinstall skipifsilent runasoriginaluser
; A silent update (/SILENT, /VERYSILENT) starts the server again if Setup stopped it.
Filename: "{app}\{#AppExe}"; Flags: nowait runasoriginaluser; Check: RestartAfterSilentUpdate
Filename: "{app}\Guide.html"; Description: "Open the guide (how it works, router setup, troubleshooting)"; Flags: postinstall shellexec skipifsilent unchecked runasoriginaluser

[UninstallRun]
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""{#FirewallRule}"""; Flags: runhidden; RunOnceId: "RemoveFirewallRule"

[Code]
var
  NetPage: TInputQueryWizardPage;
  FwPage: TInputOptionWizardPage;
  NextPage: TOutputMsgMemoWizardPage;
  FirewallResult: String;
  StoppedServer: Boolean;
  OldFilesThere: Boolean;

const
  { The running server's single-copy names: from 1.14.3, and before. }
  ServerMutexes = 'fi.alaturkia.voltageserver.SingleInstance,VoltageServer.SingleInstance';
  { Versions from 1.14.4 quit cleanly when this event is set. }
  QuitEventName = 'fi.alaturkia.voltageserver.SingleInstance.Quit';
  EVENT_MODIFY_STATE = $0002;

function OpenEvent(dwDesiredAccess: DWORD; bInheritHandle: BOOL; lpName: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(hEvent: THandle): BOOL;
  external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(hObject: THandle): BOOL;
  external 'CloseHandle@kernel32.dll stdcall';

function ServerRunning: Boolean;
begin
  Result := CheckForMutexes(ServerMutexes);
end;

{ Waits up to Seconds for the server to be gone. }
function WaitUntilStopped(Seconds: Integer): Boolean;
var
  I: Integer;
begin
  for I := 1 to Seconds * 4 do
  begin
    if not ServerRunning then
    begin
      Result := True;
      Exit;
    end;
    Sleep(250);
  end;
  Result := not ServerRunning;
end;

{ Asks the server to quit (it saves and closes its connections); older versions, which don't
  listen for that, are closed by force, only the copy installed in this folder. }
function StopServer: Boolean;
var
  H: THandle;
  Code: Integer;
begin
  H := OpenEvent(EVENT_MODIFY_STATE, False, QuitEventName);
  if H <> 0 then
  begin
    SetEvent(H);
    CloseHandle(H);
    if WaitUntilStopped(15) then
    begin
      Result := True;
      Exit;
    end;
  end;
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -Command "Get-Process VoltageServer -ErrorAction SilentlyContinue | ' +
    'Where-Object { $_.Path -like ''' + ExpandConstant('{app}') + '\*'' } | Stop-Process -Force"',
    '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := WaitUntilStopped(10);
end;

{ True when this updates a version whose program was many files (1.15.0 and earlier). Looked up once,
  before anything is deleted: the file it looks for is itself one of the old files. }
function OldVersionFound: Boolean;
begin
  Result := OldFilesThere;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  OldFilesThere := FileExists(ExpandConstant('{app}\VoltageServer.deps.json'));
  if not ServerRunning then Exit;
  if not WizardSilent then
    if MsgBox('Voltage Server is running on this PC.' + #13#10#13#10 +
              'To update it, Setup stops it for a moment. Phones can''t connect until it starts again ' +
              '(Setup can start it when it''s done). Your data and paired phones aren''t affected.' + #13#10#13#10 +
              'Stop Voltage Server and continue?', mbConfirmation, MB_YESNO) <> IDYES then
    begin
      Result := 'Voltage Server is still running. Run Setup again when you''re ready to stop it for the update.';
      Exit;
    end;
  if StopServer then
    StoppedServer := True
  else
    Result := 'Voltage Server couldn''t be stopped. Exit it from its tray icon (right-click → Exit), then run Setup again.';
end;

function RestartAfterSilentUpdate: Boolean;
begin
  Result := StoppedServer and WizardSilent;
end;

function SettingsPath: String;
begin
  Result := ExpandConstant('{userdocs}\Voltage Server\settings.json');
end;

{ Reads "key": value from the existing settings.json (simple, no full JSON parser needed). }
function ReadSetting(const Key, Default: String): String;
var
  Text: AnsiString;
  S: String;
  P, Q: Integer;
begin
  Result := Default;
  if not LoadStringFromFile(SettingsPath, Text) then Exit;
  S := String(Text);
  P := Pos('"' + Key + '"', S);
  if P = 0 then Exit;
  S := Copy(S, P + Length(Key) + 2, MaxInt);
  P := Pos(':', S);
  if P = 0 then Exit;
  S := Trim(Copy(S, P + 1, MaxInt));
  if (Length(S) > 0) and (S[1] = '"') then
  begin
    S := Copy(S, 2, MaxInt);
    Q := Pos('"', S);
    if Q > 0 then Result := Copy(S, 1, Q - 1);
  end
  else if Copy(S, 1, 4) = 'true' then Result := 'true'
  else if Copy(S, 1, 5) = 'false' then Result := 'false'
  else
  begin
    Q := 1;
    while (Q <= Length(S)) and (S[Q] >= '0') and (S[Q] <= '9') do Q := Q + 1;
    if Q > 1 then Result := Copy(S, 1, Q - 1);
  end;
end;

{ Escapes a value for a JSON string. }
function JsonText(S: String): String;
begin
  StringChangeEx(S, '\', '\\', True);
  StringChangeEx(S, '"', '\"', True);
  Result := S;
end;

function PortValue: Integer;
begin
  Result := StrToIntDef(Trim(NetPage.Values[0]), 0);
end;

{ Strips "https://", a trailing "/" or ":port" and quotes from what the user typed. }
function CleanAddress(S: String): String;
var
  P: Integer;
begin
  S := Trim(S);
  P := Pos('://', S);
  if P > 0 then S := Copy(S, P + 3, MaxInt);
  P := Pos('/', S);
  if P > 0 then S := Copy(S, 1, P - 1);
  if (Pos('[', S) = 0) and (Pos(':', S) > 0) then S := Copy(S, 1, Pos(':', S) - 1);
  StringChangeEx(S, '"', '', True);
  StringChangeEx(S, '\', '', True);
  Result := S;
end;

procedure InitializeWizard;
begin
  NetPage := CreateInputQueryPage(wpInfoBefore,
    'Network', 'How phones reach this PC',
    'Phones connect to Voltage Server on one port. On your router you forward that ' +
    'port (TCP) to this PC. Enter your static public IP (or a host name) so the server can show it with ' +
    'pairing codes. You can change both later on the Connection tab.');
  NetPage.Add('Port (1024–65535):', False);
  NetPage.Add('Public address, e.g. 203.0.113.5 (optional):', False);
  NetPage.Values[0] := ReadSetting('port', '5443');
  if NetPage.Values[0] = '5080' then NetPage.Values[0] := '5443';
  NetPage.Values[1] := ReadSetting('publicAddress', '');

  FwPage := CreateInputOptionPage(NetPage.ID,
    'Windows Firewall', 'Let phones through the firewall',
    'Windows Firewall blocks incoming connections unless a rule allows them. Voltage Server needs ' +
    'exactly one opening. Nothing else on this PC is opened, and the server itself still refuses ' +
    'any phone that hasn''t been paired.',
    False, False);
  FwPage.Add('Allow Voltage Server through Windows Firewall (only the TCP port above, for VoltageServer.exe only)');
  FwPage.Add('Remove the broad "voltageserver.exe" rules Windows may have created by itself (all ports, TCP and UDP)');
  FwPage.Values[0] := True;
  FwPage.Values[1] := True;

  NextPage := CreateOutputMsgMemoPage(wpInstalling,
    'Next steps', 'Almost done: forward the port on your router and pair a phone',
    'Keep this list handy. It''s also in the guide (Start menu → Voltage Server guide).', '');
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if CurPageID = NetPage.ID then
  begin
    if (PortValue < 1024) or (PortValue > 65535) then
    begin
      MsgBox('Enter a port between 1024 and 65535 (the default is 5443).', mbError, MB_OK);
      Result := False;
    end;
    NetPage.Values[1] := CleanAddress(NetPage.Values[1]);
  end;
end;

function RunNetsh(const Params: String): Boolean;
var
  Code: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\netsh.exe'), Params, '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
end;

procedure ConfigureFirewall;
var
  Exe: String;
begin
  Exe := ExpandConstant('{app}\{#AppExe}');
  FirewallResult := 'Windows Firewall: not changed (you can do it later on the Connection tab).';
  if FwPage.Values[1] then
    RunNetsh('advfirewall firewall delete rule name="voltageserver.exe"');
  if FwPage.Values[0] then
  begin
    RunNetsh('advfirewall firewall delete rule name="{#FirewallRule}"');
    if RunNetsh('advfirewall firewall add rule name="{#FirewallRule}" dir=in action=allow program="' + Exe +
                '" protocol=TCP localport=' + IntToStr(PortValue) + ' profile=private,public enable=yes') then
      FirewallResult := 'Windows Firewall: ✓ inbound TCP port ' + IntToStr(PortValue) + ' allowed for VoltageServer.exe only.'
    else
      FirewallResult := 'Windows Firewall: the rule couldn''t be added. Use "Allow through firewall…" on the Connection tab.';
  end;
end;

{ Writes the port and address from Setup, keeping the other settings (an update used to reset
  "Start minimized"). The server rewrites the whole file in its own format the next time it saves. }
procedure SaveSettings;
var
  Dir, Minimized: String;
begin
  Minimized := ReadSetting('startMinimized', 'false');
  Dir := ExtractFileDir(SettingsPath);
  ForceDirectories(Dir);
  SaveStringToFile(SettingsPath,
    '{' + #13#10 +
    '  "port": ' + IntToStr(PortValue) + ',' + #13#10 +
    '  "publicAddress": "' + JsonText(NetPage.Values[1]) + '",' + #13#10 +
    '  "startMinimized": ' + Minimized + #13#10 +
    '}' + #13#10, False);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Addr, Port: String;
begin
  if CurStep = ssPostInstall then
  begin
    ConfigureFirewall;
    SaveSettings;
    Port := IntToStr(PortValue);
    Addr := NetPage.Values[1];
    if Addr = '' then Addr := '<your public IP>';
    NextPage.RichEditViewer.Lines.Text :=
      FirewallResult + #13#10#13#10 +
      '1. ROUTER' + #13#10 +
      '   Forward TCP port ' + Port + ' to this PC''s local IP address (shown on the' + #13#10 +
      '   Connection tab), external port ' + Port + ' → internal port ' + Port + '.' + #13#10 +
      '   Forward nothing else. Reserve this PC''s local IP in the router (DHCP' + #13#10 +
      '   reservation) so the forward keeps working.' + #13#10#13#10 +
      '2. PAIR YOUR PHONE' + #13#10 +
      '   Voltage Server → Phones → Pair a phone. In the Voltage app: tap' + #13#10 +
      '   Pair with your server, then scan the QR code or enter' + #13#10 +
      '      Server address:  ' + Addr + ':' + Port + #13#10 +
      '      Pairing code:    the one-time code shown in the window (10 minutes)' + #13#10#13#10 +
      '3. SIGN IN' + #13#10 +
      '   The first sign-in asks for four security questions (and a new password' + #13#10 +
      '   for test accounts). Pair each friend''s phone the same way.' + #13#10#13#10 +
      'Your data lives in Documents\Voltage Server. Back it up to keep it.';
  end;
end;
