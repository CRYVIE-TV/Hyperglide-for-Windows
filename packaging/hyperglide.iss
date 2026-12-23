; Built by packaging/build.ps1. Installs for the current user, without administrator rights. With AdministratorWindows (see
; packaging/install-administrator-windows.ps1) it goes to Program Files: only there does Windows grant UIAccess.
#ifndef Version
  #error Run packaging/build.ps1
#endif
#ifdef AdministratorWindows
  #define Suffix "-this-pc"
#else
  #define Suffix ""
#endif
[Setup]
AppId={{8B0B5C0E-5D0B-4E58-9E0C-6B1C2F7A41D3}
AppName=Hyperglide
AppVersion={#Version}
AppPublisher=Hyperglide contributors
#ifdef AdministratorWindows
DefaultDirName={commonpf}\Hyperglide
PrivilegesRequired=admin
#else
DefaultDirName={localappdata}\Programs\Hyperglide
PrivilegesRequired=lowest
#endif
DisableProgramGroupPage=yes
DisableDirPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22621
OutputDir={#Output}
OutputBaseFilename=Hyperglide-{#Version}{#Suffix}-setup
SetupIconFile=..\assets\hyperglide.ico
UninstallDisplayIcon={app}\Hyperglide.exe
LicenseFile=..\LICENSE
Compression=lzma2/fast
SolidCompression=yes
LZMANumBlockThreads=8
WizardStyle=modern
CloseApplications=no

[Languages]
Name: "pl"; MessagesFile: "compiler:Languages\Polish.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
pl.RemoveData=Usunąć też ustawienia, półkę i pobrane modele mowy Hyperglide?%n%nZapisane klucze API zostaną w Menedżerze poświadczeń Windows.
en.RemoveData=Also remove Hyperglide's settings, Shelf and downloaded speech models?%n%nSaved API keys stay in Windows Credential Manager.
pl.StillRunning=Nie udało się zamknąć Hyperglide. Zamknij go z ikony w zasobniku i spróbuj ponownie.
en.StillRunning=Hyperglide couldn't be closed. Quit it from its tray icon and try again.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[InstallDelete]
; Files of an older version that this one no longer has. Only our own kinds: the folder may be one the user chose with /DIR.
Type: filesandordirs; Name: "{app}\runtimes"
Type: files; Name: "{app}\*.dll"

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Hyperglide"; Filename: "{app}\Hyperglide.exe"
Name: "{autodesktop}\Hyperglide"; Filename: "{app}\Hyperglide.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Hyperglide.exe"; Description: "{cm:LaunchProgram,Hyperglide}"; Flags: nowait postinstall skipifsilent shellexec runasoriginaluser

[Code]
function QuitRunning(): Boolean;
var Code: Integer;
begin
  Result := True;
  if FileExists(ExpandConstant('{app}\Hyperglide.exe')) then
    // Through the shell: Windows starts a program with UIAccess no other way.
    Result := ShellExec('', ExpandConstant('{app}\Hyperglide.exe'), '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if QuitRunning() then Result := '' else Result := CustomMessage('StillRunning');
end;

function InitializeUninstall(): Boolean;
begin
  Result := QuitRunning();
  if not Result then MsgBox(CustomMessage('StillRunning'), mbError, MB_OK);
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
begin
  if Step <> usPostUninstall then exit;
  RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Hyperglide');
  if DirExists(ExpandConstant('{localappdata}\Hyperglide')) and not UninstallSilent then
    if MsgBox(CustomMessage('RemoveData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      DelTree(ExpandConstant('{localappdata}\Hyperglide'), True, True, True);
end;
