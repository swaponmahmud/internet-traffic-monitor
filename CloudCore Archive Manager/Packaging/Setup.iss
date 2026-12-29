#define AppExe "CloudCoreArchiveManager.exe"
#define ArchiveFileIcon "ArchiveFile.ico"
#define ProgId "CloudCoreSoft.CloudCoreArchiveManager"
#define ProductRegistryKey "Software\CloudCoreSoft\CloudCoreArchiveManager"
#define CapabilitiesKey ProductRegistryKey + "\Capabilities"
#define AppPathsKey "Software\Microsoft\Windows\CurrentVersion\App Paths\" + AppExe

[Setup]
AppId={{6DDBB328-9050-4F98-B08D-3BC8E9C6110F}
AppName={#ProductName}
AppVersion={#ProductVersion}
AppPublisher={#Publisher}
AppPublisherURL={#PublisherWebsite}
AppSupportURL={#PublisherWebsite}
AppUpdatesURL={#PublisherWebsite}
DefaultDirName={autopf}\{#Publisher}\{#ProductName}
DisableDirPage=yes
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\{#AppExe}
OutputBaseFilename=Setup
SetupIconFile=..\Assets\ArchiveManager.ico
VersionInfoCompany={#Publisher}
VersionInfoDescription={#ProductName} Setup
VersionInfoProductName={#ProductName}
VersionInfoProductVersion={#ProductVersion}
VersionInfoVersion={#ProductVersion}
SetupArchitecture=x64
ArchitecturesAllowed=x64os
MinVersion=10.0
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=commandline
WizardStyle=modern dynamic
ChangesAssociations=yes
SetupLogging=yes
CloseApplications=yes
RestartApplications=no
Compression=lzma2
SolidCompression=yes

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\Assets\ArchiveManager.ico"; DestDir: "{app}\Assets"; DestName: "{#ArchiveFileIcon}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#ProductName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"

[Tasks]
Name: backgroundupdates; Description: "Check GitHub for updates in the background"; Flags: unchecked; Check: IsCurrentUserInstall

[Run]
Filename: "{app}\{#AppExe}"; Description: "Open {#ProductName}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent runasoriginaluser
Filename: "{app}\{#AppExe}"; Parameters: "--default-apps"; Description: "Choose default archive apps in Windows"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent runasoriginaluser unchecked

[Registry]
Root: HKA; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "{#ProductName}"; ValueData: "{#CapabilitiesKey}"; Flags: uninsdeletevalue
Root: HKA; Subkey: "{#CapabilitiesKey}"; ValueType: string; ValueName: "ApplicationName"; ValueData: "{#ProductName}"; Flags: uninsdeletekey
Root: HKA; Subkey: "{#CapabilitiesKey}"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "Browse, create, test and extract compressed archives and disc images."
Root: HKA; Subkey: "{#CapabilitiesKey}"; ValueType: string; ValueName: "ApplicationIcon"; ValueData: """{app}\{#AppExe}"",0"
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "{#ProductName}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\DefaultIcon"; ValueType: string; ValueData: """{app}\{#AppExe}"",0"
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\shell\open\command"; ValueType: string; ValueData: """{app}\{#AppExe}"" ""%1"""
Root: HKA; Subkey: "{#AppPathsKey}"; ValueType: string; ValueData: "{app}\{#AppExe}"; Flags: uninsdeletekey

#include "ArchiveAssociations.iss"

Root: HKA; Subkey: "Software\Classes\*\shell\{#ProgId}.Add"; ValueType: string; ValueData: "Add to archive with {#ProductName}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\*\shell\{#ProgId}.Add"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Single"
Root: HKA; Subkey: "Software\Classes\*\shell\{#ProgId}.Add\command"; ValueType: string; ValueData: """{app}\{#AppExe}"" --add ""%1"""
Root: HKA; Subkey: "Software\Classes\Directory\shell\{#ProgId}.Add"; ValueType: string; ValueData: "Add to archive with {#ProductName}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Directory\shell\{#ProgId}.Add"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Single"
Root: HKA; Subkey: "Software\Classes\Directory\shell\{#ProgId}.Add\command"; ValueType: string; ValueData: """{app}\{#AppExe}"" --add ""%1"""

[Code]
const
  DesktopRuntimeName = 'Microsoft .NET Desktop Runtime 10 (x64)';
  DesktopRuntimeFile = '{#RuntimeFile}';
  DesktopRuntimeUrl = '{#RuntimeUrl}';
  DesktopRuntimeSha256 = '{#RuntimeSha256}';
  DotNetRegistryKey = 'SOFTWARE\dotnet\Setup\InstalledVersions\x64';

var
  DownloadPage: TDownloadWizardPage;
  RuntimeInstallPage: TOutputMarqueeProgressWizardPage;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage('Download required Microsoft software',
    'Setup verifies the .NET Desktop Runtime before installing it.', nil);
  DownloadPage.ShowBaseNameInsteadOfUrl := True;
  RuntimeInstallPage := CreateOutputMarqueeProgressPage('Install required Microsoft software',
    'Setup will continue when the required runtime is available.');
end;

#include "BackgroundUpdates.iss"

function LatestFramework(const Root, Framework, FrameworkFile: String): Int64;
var
  SharedFolder: String;
  Candidate: TFindRec;
  Version: Int64;
begin
  Result := 0;
  SharedFolder := AddBackslash(Root) + 'shared\' + Framework + '\';
  if FindFirst(SharedFolder + '10.0.*', Candidate) then
    try
      repeat
        if ((Candidate.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0) and
           StrToVersion(Candidate.Name + '.0', Version) and
           FileExists(SharedFolder + Candidate.Name + '\' + FrameworkFile) and
           (ComparePackedVersion(Version, Result) > 0) then
          Result := Version;
      until not FindNext(Candidate);
    finally
      FindClose(Candidate);
    end;
end;

function HasDesktopRuntime: Boolean;
var
  Root: String;
  Minimum, Desktop, Core: Int64;
begin
  // .NET apphost uses the registered architecture-specific path before the default.
  if not RegQueryStringValue(HKLM32, DotNetRegistryKey, 'InstallLocation', Root) then
    RegQueryStringValue(HKLM64, DotNetRegistryKey, 'InstallLocation', Root);
  if Root = '' then
    Root := ExpandConstant('{commonpf64}\dotnet');
  Result := False;
  if FileExists(AddBackslash(Root) + 'dotnet.exe') and
     StrToVersion('{#RuntimeMinimum}.0', Minimum) then
  begin
    Desktop := LatestFramework(Root, 'Microsoft.WindowsDesktop.App', 'PresentationFramework.dll');
    Core := LatestFramework(Root, 'Microsoft.NETCore.App', 'System.Private.CoreLib.dll');
    Result := (ComparePackedVersion(Desktop, Minimum) >= 0) and
      (ComparePackedVersion(Core, Desktop) >= 0);
  end;
end;

function RunDesktopRuntimeInstaller(var ExitCode: Integer): Boolean;
var
  Installer, WorkingDirectory: String;
begin
  WorkingDirectory := ExpandConstant('{tmp}');
  Installer := AddBackslash(WorkingDirectory) + DesktopRuntimeFile;
  if IsAdminInstallMode() then
    Result := Exec(Installer, '/install /quiet /norestart', WorkingDirectory, SW_HIDE, ewWaitUntilTerminated, ExitCode)
  else
    Result := ShellExec('runas', Installer, '/install /quiet /norestart', WorkingDirectory, SW_HIDE, ewWaitUntilTerminated, ExitCode);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ExitCode: Integer;
begin
  Result := '';
  if HasDesktopRuntime then
  begin
    Log('Compatible prerequisite already installed: ' + DesktopRuntimeName);
    Exit;
  end;

  DownloadPage.Clear;
  DownloadPage.Add(DesktopRuntimeUrl, DesktopRuntimeFile, DesktopRuntimeSha256);
  if not WizardSilent then DownloadPage.Show;
  try
    try
      Log('Downloading prerequisite: ' + DesktopRuntimeName);
      DownloadPage.Download;
      Log('Verified prerequisite SHA-256: ' + DesktopRuntimeName);
    except
      Result := 'Setup could not download and verify ' + DesktopRuntimeName + '. ' +
        GetExceptionMessage + ' Check your internet connection and run Setup again.';
      Exit;
    end;
  finally
    if not WizardSilent then DownloadPage.Hide;
  end;

  if not WizardSilent then RuntimeInstallPage.Show;
  try
    if not RunDesktopRuntimeInstaller(ExitCode) then
      Result := 'Setup could not start the Microsoft installer. ' + SysErrorMessage(ExitCode) +
        ' Run Setup again to retry.'
    else
    begin
      Log(Format('Microsoft prerequisite installer returned %d.', [ExitCode]));
      NeedsRestart := (ExitCode = 3010) or (ExitCode = 1641);
      if NeedsRestart then
        Result := 'Restart Windows to finish installing ' + DesktopRuntimeName + ', then run Setup again.'
      else if ExitCode <> 0 then
        Result := Format('%s could not be installed (exit code %d).', [DesktopRuntimeName, ExitCode]) +
          ' Run Setup again to retry.'
      else if not HasDesktopRuntime then
        Result := 'Setup could not detect ' + DesktopRuntimeName + ' after installation. Run Setup again.'
      else
        Log('Detected newly installed prerequisite: ' + DesktopRuntimeName);
    end;
  finally
    if not WizardSilent then RuntimeInstallPage.Hide;
  end;
end;
