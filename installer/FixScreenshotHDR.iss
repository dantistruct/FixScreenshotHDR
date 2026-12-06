; FixScreenshotHDR Inno Setup Installer Script
; Builds a winget-ready 64-bit Windows installer supporting both per-user (default, no UAC)
; and machine-wide (/ALLUSERS) installation, while preserving portable binary compatibility.

#ifndef AppVersion
  #define AppVersion "1.2.2"
#endif

#ifndef PublishDir
  #define PublishDir "..\publish\installer-x64"
#endif

#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

#define AppName "FixScreenshotHDR"
#define AppPublisher "dantistruct"
#define AppURL "https://dantistruct.github.io/FixScreenshotHDR/"
#define AppRepoURL "https://github.com/dantistruct/FixScreenshotHDR"
#define AppExeName "FixScreenshotHDR.exe"
#define AppUserModelId "FixScreenshotHDR.DesktopApp"
#define AppToastClsid "{D8E47C29-5A61-4F3B-9E82-71C4B5A03D19}"

[Setup]
; Fixed GUID for seamless upgrades and winget Apps & Features tracking
AppId={{8F3B9C12-4D5A-4E81-A7C2-91B5E3F04A6D}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppURL}
AppSupportURL={#AppRepoURL}/issues
AppUpdatesURL={#AppRepoURL}/releases
AppCopyright=Copyright (C) 2026 {#AppPublisher}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir={#OutputDir}
OutputBaseFilename=FixScreenshotHDR-Setup-x64
SetupIconFile=..\src\FixScreenshotHDR\Assets\AppIcon.ico
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
; Per-user install by default (no UAC needed); supports /ALLUSERS for winget --scope machine
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
CloseApplications=force
CloseApplicationsFilter={#AppExeName}
RestartApplications=yes
VersionInfoVersion={#AppVersion}.0
VersionInfoCompany={#AppPublisher}
VersionInfoDescription={#AppName} Windows 10/11 HDR Screenshot Utility Installer
VersionInfoProductName={#AppName}
VersionInfoProductVersion={#AppVersion}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "startup"; Description: "Start {#AppName} minimized when Windows starts"; GroupDescription: "Startup:"; Flags: unchecked

[Files]
Source: "{#PublishDir}\{#AppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Comment: "Fix blown-out Windows HDR screenshots"; AppUserModelID: "{#AppUserModelId}"; AppUserModelToastActivatorCLSID: "{#AppToastClsid}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon; Comment: "Fix blown-out Windows HDR screenshots"

[Registry]
; Optional Start with Windows (matches AppSettings.SetRunAtStartup format)
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#AppName}"; ValueData: """{app}\{#AppExeName}"" --minimized"; Tasks: startup; Flags: uninsdeletevalue
; Clean up runtime-created startup & toast notification keys on uninstall
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "{#AppName}"; Flags: dontcreatekey uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\AppUserModelId\{#AppUserModelId}"; Flags: dontcreatekey uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\CLSID\{#AppToastClsid}"; Flags: dontcreatekey uninsdeletekey

[UninstallDelete]
; Remove runtime Start Menu shortcut created by WindowsToastRegistrar if present
Type: files; Name: "{userappdata}\Microsoft\Windows\Start Menu\Programs\{#AppName}.lnk"

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(AppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
