[Setup]
#ifdef Fixture
AppId=LookHere.Fixture
Uninstallable=no
CreateAppDir=yes
UsePreviousAppDir=no
#else
AppId=LookHere.Pointer
#endif
AppName=LookHere
AppVersion={#Version}
AppPublisher=LookHere contributors
AppPublisherURL=https://github.com/tacticoolsteve/LookHere
DefaultDirName={localappdata}\Programs\LookHere
DefaultGroupName=LookHere
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableProgramGroupPage=yes
WizardStyle=modern
OutputDir=..\release\assets
OutputBaseFilename=LookHere-Setup
SetupIconFile=..\assets\logo.ico
Compression=lzma2/fast
SolidCompression=yes
UninstallDisplayIcon={app}\LookHere.exe
CloseApplications=no
#ifndef Fixture
AppMutex=Local\LookHereLauncher
#endif

[Tasks]
Name: "desktop"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "..\release\bundle\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

#ifndef Fixture
[Icons]
Name: "{group}\LookHere"; Filename: "{app}\LookHere.exe"
Name: "{autodesktop}\LookHere"; Filename: "{app}\LookHere.exe"; Tasks: desktop

[Run]
Filename: "{app}\LookHere.exe"; Description: "Open LookHere"; Flags: postinstall nowait skipifsilent

#endif
[UninstallDelete]
Type: files; Name: "{app}\LookHereUpdater.exe"
Type: files; Name: "{app}\LookHere.next"

[Code]
function InitializeUninstall(): Boolean;
var
  Code: Integer;
begin
  Result := Exec(ExpandConstant('{app}\LookHere.exe'), '--remove', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
  if not Result then
    MsgBox('Quit Discord and LookHere, then retry. If files are missing, reinstall LookHere first.', mbError, MB_OK);
end;
