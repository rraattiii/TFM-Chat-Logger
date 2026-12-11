#ifndef PackageDir
  #error Supply the staged self-contained package with /DPackageDir.
#endif
#ifndef SetupOutput
  #error Supply the private setup output directory with /DSetupOutput.
#endif
#ifndef ReleaseVersion
  #define ReleaseVersion "1.0.0-rc.2"
#endif

#ifdef SetupQa
  #define ProductName "TFM Chat Logger Setup QA"
  #define ProductId "{{C21C711B-C0A1-4615-B567-A61676C1883F}"
  #define InstanceMutex "Local\TFMChatLogger.SingleInstance.setup-qa"
  #define StartupName "TFMChatLogger.SetupQA"
#else
  #define ProductName "TFM Chat Logger"
  #define ProductId "{{6752BF3F-28A9-42B1-8FB4-77A82874E47D}"
  #define InstanceMutex "Local\TFMChatLogger.SingleInstance.app"
  #define StartupName "TFMChatLogger"
#endif

[Setup]
AppId={#ProductId}
AppName={#ProductName}
AppVersion={#ReleaseVersion}
AppVerName={#ProductName} {#ReleaseVersion}
AppMutex={#InstanceMutex}
DefaultDirName={localappdata}\Programs\{#ProductName}
DefaultGroupName={#ProductName}
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0
DisableProgramGroupPage=yes
CloseApplications=no
RestartApplications=no
UninstallDisplayIcon={app}\TFMChatLogger.App.exe
SetupIconFile=..\TFMChatLogger.App\Assets\CheeseJournal.ico
VersionInfoVersion=1.0.0.0
WizardStyle=modern
OutputDir={#SetupOutput}
OutputBaseFilename=TFMChatLogger-{#ReleaseVersion}-win-x64-Setup
Compression=lzma2
SolidCompression=yes

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts"

[Files]
Source: "{#PackageDir}\TFMChatLogger.App.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PackageDir}\ocr\*"; DestDir: "{app}\ocr"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PackageDir}\Notices\*"; DestDir: "{app}\Notices"; Flags: ignoreversion recursesubdirs createallsubdirs
#if Pos("-rc.", ReleaseVersion)
Source: "{#PackageDir}\PRIVATE_RELEASE_CANDIDATE.md"; DestDir: "{app}"; Flags: ignoreversion
#else
Source: "{#PackageDir}\INSTALL.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PackageDir}\PRIVACY.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PackageDir}\RELEASE_NOTES.md"; DestDir: "{app}"; Flags: ignoreversion
#endif

[Icons]
Name: "{userprograms}\{#ProductName}"; Filename: "{app}\TFMChatLogger.App.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\{#ProductName}"; Filename: "{app}\TFMChatLogger.App.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[InstallDelete]
#include "LegacyOcrCleanup.iss"

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  StartupCommand: String;
begin
  if CurUninstallStep = usUninstall then
    if RegQueryStringValue(HKCU, RunKey, '{#StartupName}', StartupCommand) then
      if CompareText(StartupCommand, '"' + ExpandConstant('{app}\TFMChatLogger.App.exe') + '" --tray') = 0 then
        RegDeleteValue(HKCU, RunKey, '{#StartupName}');
end;
