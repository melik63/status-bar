; Per-user installer, no administrator rights. Built by build.ps1.
#ifndef AppVersion
  #error AppVersion is not set, use build.ps1
#endif

[Setup]
AppId={{6D0F2C7E-94B1-4C5A-A3E8-1F7B5D92C460}
AppName=status-bar
AppVersion={#AppVersion}
AppPublisher=melik63
AppPublisherURL=https://github.com/melik63/status-bar
DefaultDirName={localappdata}\Programs\status-bar
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
; Windows 11
MinVersion=10.0.22000
ArchitecturesAllowed=x64compatible
OutputDir=..\dist
OutputBaseFilename=status-bar-setup-{#AppVersion}
SetupIconFile=..\src\status-bar.ico
UninstallDisplayName=status-bar
UninstallDisplayIcon={app}\status-bar.exe
VersionInfoVersion={#AppVersion}
WizardStyle=modern
; A running copy is closed in [Code] so that it saves its data.
CloseApplications=no

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
ru.Autostart=Запускать автоматически при входе в Windows
en.Autostart=Start automatically when I sign in to Windows
ru.StillRunning=Не удалось закрыть status-bar. Завершите программу через значок в трее и повторите.
en.StillRunning=Could not close status-bar. Exit it from the tray icon and try again.
ru.DeleteData=Удалить также настройки, историю времени за ПК, задачи и пароли календарей?%n%nЕсли оставить, они вернутся после повторной установки.
en.DeleteData=Delete the settings, PC time history, tasks and calendar passwords too?%n%nIf you keep them, they will be back after you install the program again.

[Tasks]
Name: "autostart"; Description: "{cm:Autostart}"

[Files]
Source: "..\build\status-bar.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\status-bar"; Filename: "{app}\status-bar.exe"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "status-bar"; ValueData: """{app}\status-bar.exe"""; Flags: uninsdeletevalue; Tasks: autostart
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "status-bar"; Flags: deletevalue; Tasks: not autostart

[Run]
Filename: "{app}\status-bar.exe"; Description: "{cm:LaunchProgram,status-bar}"; Flags: nowait postinstall

[Code]
const
  WM_CLOSE = $0010;
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{6D0F2C7E-94B1-4C5A-A3E8-1F7B5D92C460}_is1';

{ Closes a running copy the same way as its tray menu does and waits for it to exit. }
function CloseRunning(): Boolean;
var
  Wnd: HWND;
  I: Integer;
begin
  Wnd := FindWindowByWindowName('status-bar-menu');
  if Wnd <> 0 then
    PostMessage(Wnd, WM_CLOSE, 0, 0);
  for I := 1 to 50 do
  begin
    if not CheckForMutexes('Local\status-bar') then
      Break;
    Sleep(200);
  end;
  Result := not CheckForMutexes('Local\status-bar');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not CloseRunning() then
  begin
    Result := CustomMessage('StillRunning');
    Exit;
  end;
  { An update continues the log of the previous installation. }
  if FileExists(ExpandConstant('{app}\uninstall.exe')) and FileExists(ExpandConstant('{app}\uninstall.dat')) then
  begin
    RenameFile(ExpandConstant('{app}\uninstall.dat'), ExpandConstant('{app}\unins000.dat'));
    RenameFile(ExpandConstant('{app}\uninstall.exe'), ExpandConstant('{app}\unins000.exe'));
  end;
end;

{ Inno Setup always writes unins000.exe with its log unins000.dat. The uninstaller finds the log by its own name, so both are renamed. }
procedure RenameUninstaller();
var
  Old, New: String;
begin
  Old := ExpandConstant('{app}\unins000');
  New := ExpandConstant('{app}\uninstall');
  if not FileExists(Old + '.exe') or not FileExists(Old + '.dat') then
    Exit;
  DeleteFile(New + '.exe');
  DeleteFile(New + '.dat');
  if not RenameFile(Old + '.dat', New + '.dat') then
    Exit;
  if not RenameFile(Old + '.exe', New + '.exe') then
  begin
    RenameFile(New + '.dat', Old + '.dat');
    Exit;
  end;
  RegWriteStringValue(HKCU, UninstallKey, 'UninstallString', '"' + New + '.exe"');
  RegWriteStringValue(HKCU, UninstallKey, 'QuietUninstallString', '"' + New + '.exe" /SILENT');
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    RenameUninstaller();
end;

var
  DeleteData: Boolean;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Code: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    if not CloseRunning() then
    begin
      SuppressibleMsgBox(CustomMessage('StillRunning'), mbError, MB_OK, IDOK);
      Abort;
    end;
    { A silent removal keeps the data. The passwords can be removed only by the program itself, while it is still here. }
    DeleteData := DirExists(ExpandConstant('{userappdata}\status-bar')) and
      (SuppressibleMsgBox(CustomMessage('DeleteData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES);
    if DeleteData then
      Exec(ExpandConstant('{app}\status-bar.exe'), '/forget', '', SW_HIDE, ewWaitUntilTerminated, Code);
  end;
  if (CurUninstallStep = usPostUninstall) and DeleteData then
    DelTree(ExpandConstant('{userappdata}\status-bar'), True, True, True);
end;
