; The fiypdf installer for Windows (docs/fiypdf-plan.md, section 4; decisions for review, Q47).
;
; Built by tools/package/package-installer.ps1 with Inno Setup 6 (https://jrsoftware.org/isinfo.php),
; which GitHub's Windows runners have installed. It installs for the current user only, with no
; administrator prompt, to %LOCALAPPDATA%\Programs\fiypdf; adds a Start menu shortcut; lists fiypdf
; under "Open with" for PDF files and in Settings, Default apps, without making it the default;
; and uninstalls from Settings, Apps. Settings in %APPDATA%\fiypdf are kept on uninstall.
;
; The build script passes these:
;   AppVersion   the version, for example 0.1.0
;   SourceDir    the published folder (tools/package/publish.ps1)
;   OutputDir    where the installer is written
;   PicturesDir  the installer's page pictures (tools/brand/make-icons.ps1 -InstallerPictures)
;   RepoRoot     the repository, for the icon

#ifndef AppVersion
  #error AppVersion is not defined. Build with tools/package/package-installer.ps1.
#endif

#define AppName "fiypdf"
#define AppExe "fiypdf.exe"
#define ProgId "fiypdf.pdf"
#define Project "https://github.com/MI-OM/alpha-pdf-suite"

[Setup]
; Never change the AppId: Windows recognises later versions as upgrades of this one by it.
AppId={{7B56188D-DFD5-40B4-9436-E8B98F52661A}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion} (preview)
AppPublisher={#AppName}
AppPublisherURL={#Project}
AppSupportURL={#Project}/issues
AppUpdatesURL={#Project}/releases
AppCopyright=Copyright 2026 The fiypdf authors. Apache License 2.0.
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoCompany={#AppName}
VersionInfoDescription={#AppName} installer
UninstallDisplayName={#AppName} (preview)
UninstallDisplayIcon={app}\{#AppExe}

; For the current user only: no administrator prompt. {autopf} is then %LOCALAPPDATA%\Programs.
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#AppName}
DisableDirPage=yes
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
ShowLanguageDialog=no

; x64 builds, which Windows on Arm also runs. Windows 10 1809 or later, as the MSIX.
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763

OutputDir={#OutputDir}
OutputBaseFilename=fiypdf-setup-{#AppVersion}-x64
SetupIconFile={#RepoRoot}\assets\brand\fiypdf.ico
WizardStyle=modern
WizardImageFile={#PicturesDir}\installer-large-100.bmp,{#PicturesDir}\installer-large-125.bmp,{#PicturesDir}\installer-large-150.bmp,{#PicturesDir}\installer-large-200.bmp
WizardSmallImageFile={#PicturesDir}\installer-small-100.bmp,{#PicturesDir}\installer-small-125.bmp,{#PicturesDir}\installer-small-150.bmp,{#PicturesDir}\installer-small-200.bmp
Compression=lzma2/max
SolidCompression=yes
; A log in %TEMP%, for testers' bug reports.
SetupLogging=yes
; Explorer is told the file types changed, so "Open with" lists fiypdf at once.
ChangesAssociations=yes
; A running fiypdf is closed before files are replaced, and the person is asked first.
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; Comment: "Read, mark up and organise PDF documents"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; Run (Windows+R) and other programs can start fiypdf by name.
Root: HKA; Subkey: "Software\Microsoft\Windows\CurrentVersion\App Paths\{#AppExe}"; ValueType: string; ValueName: ""; ValueData: "{app}\{#AppExe}"; Flags: uninsdeletekey

; fiypdf's class for PDF files. It is offered, never made the default: Windows leaves that choice to
; the person, in "Open with" or Settings, Default apps.
Root: HKA; Subkey: "Software\Classes\{#ProgId}"; ValueType: string; ValueName: ""; ValueData: "PDF document"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\{#ProgId}\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#AppExe},0"
Root: HKA; Subkey: "Software\Classes\{#ProgId}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""
Root: HKA; Subkey: "Software\Classes\.pdf\OpenWithProgids"; ValueType: string; ValueName: "{#ProgId}"; ValueData: ""; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "{#AppName}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".pdf"; ValueData: ""
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""

; Listed in Settings, Default apps, where the person can choose it for PDF files.
Root: HKA; Subkey: "Software\{#AppName}"; Flags: uninsdeletekeyifempty
Root: HKA; Subkey: "Software\{#AppName}\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "{#AppName}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\{#AppName}\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "Read, mark up and organise PDF documents."
Root: HKA; Subkey: "Software\{#AppName}\Capabilities\FileAssociations"; ValueType: string; ValueName: ".pdf"; ValueData: "{#ProgId}"
Root: HKA; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "{#AppName}"; ValueData: "Software\{#AppName}\Capabilities"; Flags: uninsdeletevalue

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[Code]
// After uninstalling, say where the settings are kept, as they are not removed.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Settings: String;
begin
  Settings := ExpandConstant('{userappdata}\{#AppName}');
  if (CurUninstallStep = usPostUninstall) and (not UninstallSilent) and DirExists(Settings) then
    MsgBox('fiypdf has been removed. Your settings and list of recent documents are kept in ' + Settings +
      '. Delete that folder to remove them too.', mbInformation, MB_OK);
end;
