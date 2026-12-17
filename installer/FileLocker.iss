; File Locker installer (Inno Setup 6.3+ / 7).
;
; Build it with installer\build.ps1, which publishes the self-contained app to
; bin\publish\win-x64 and passes the version from FileLocker.csproj:
;   powershell -ExecutionPolicy Bypass -File installer\build.ps1
;
; Installs per user into %LOCALAPPDATA%\Programs\File Locker (no admin rights).
; Locked files, the item list in %APPDATA%\FileLocker and saved passwords in
; Windows Credential Manager are kept on uninstall, so nothing locked is lost.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#define AppName    "File Locker"
#define AppExe     "FileLocker.exe"
#define PublishDir "..\bin\publish\win-x64"

[Setup]
; Never change AppId: Windows uses it to recognise upgrades and the uninstaller.
AppId={{E0A71CE5-01F8-4F78-98E4-075078522ABD}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=File Locker
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; Per-user install: {autopf} becomes %LOCALAPPDATA%\Programs and registry entries go to HKCU.
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
; Same mutex as Program.cs: setup and uninstall ask to close a running File Locker first.
AppMutex=Local\FileLocker.Running
CloseApplications=yes
SetupIconFile=..\FileLocker.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
ChangesAssociations=yes
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
OutputDir=..\bin\installer
OutputBaseFilename=FileLocker-Setup-{#AppVersion}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "contextmenu"; Description: "Add ""Lock with File Locker"" to the right-click menu of files and folders"; GroupDescription: "Options:"
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Options:"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}";  Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; .locked files open in File Locker (double-click = unlock) and show its icon.
Root: HKA; Subkey: "Software\Classes\.locked"; ValueType: string; ValueName: ""; ValueData: "FileLocker.Locked"; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\FileLocker.Locked"; ValueType: string; ValueName: ""; ValueData: "File Locker locked item"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\FileLocker.Locked\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"",0"
Root: HKA; Subkey: "Software\Classes\FileLocker.Locked\shell\open"; ValueType: string; ValueName: ""; ValueData: "Unlock with File Locker"
Root: HKA; Subkey: "Software\Classes\FileLocker.Locked\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""

; Right-click "Lock with File Locker" on files and folders. (On an already locked file the app unlocks instead.)
Root: HKA; Subkey: "Software\Classes\*\shell\FileLocker.Lock"; ValueType: string; ValueName: "MUIVerb"; ValueData: "Lock with File Locker"; Tasks: contextmenu; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\*\shell\FileLocker.Lock"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExe}"",0"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\*\shell\FileLocker.Lock\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" --lock ""%1"""; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\shell\FileLocker.Lock"; ValueType: string; ValueName: "MUIVerb"; ValueData: "Lock with File Locker"; Tasks: contextmenu; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Directory\shell\FileLocker.Lock"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExe}"",0"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\shell\FileLocker.Lock\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" --lock ""%1"""; Tasks: contextmenu

[Run]
; Locked files keep their original icon with a small padlock ("report.xlsx-locked" shows the Excel icon + lock).
; Registers those per-user file types for common kinds of files; others are added the first time they are locked.
Filename: "{app}\{#AppExe}"; Parameters: "--register"; StatusMsg: "Setting up file icons..."; Flags: runhidden waituntilterminated
Filename: "{app}\{#AppExe}"; Description: "Start File Locker now"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\{#AppExe}"; Parameters: "--unregister"; Flags: runhidden waituntilterminated; RunOnceId: "UnregisterLockedTypes"
