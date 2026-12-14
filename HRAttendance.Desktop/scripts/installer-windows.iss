#ifndef PublishDir
  #define PublishDir "..\publish\win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

[Setup]
AppName=HR Attendance Desktop Tracker
AppVersion=1.0.0
AppPublisher=HR Attendance
DefaultDirName={autopf}\HRAttendanceDesktop
DefaultGroupName=HR Attendance Desktop Tracker
OutputDir={#OutputDir}
OutputBaseFilename=HRAttendanceDesktopSetup-win-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\HR Attendance Desktop Tracker"; Filename: "{app}\HRAttendance.Desktop.exe"
Name: "{autodesktop}\HR Attendance Desktop Tracker"; Filename: "{app}\HRAttendance.Desktop.exe"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional icons:"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "HRAttendanceDesktop"; ValueData: """{app}\HRAttendance.Desktop.exe"""; Flags: uninsdeletevalue

[Run]
Filename: "{app}\HRAttendance.Desktop.exe"; Description: "Launch HR Attendance Desktop Tracker"; Flags: nowait postinstall skipifsilent
