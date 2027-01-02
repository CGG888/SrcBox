; Script generated for Inno Setup
; SEE THE DOCUMENTATION FOR DETAILS ON CREATING INNO SETUP SCRIPT FILES!

#define MyAppName "SrcBox"
#define MyAppVersion "1.1.32"
; Keep the PE product version numeric and independent of the display version (for example, v1.1.27).
#define MyAppProductVersion "1.1.32"
#define MyAppPublisher "CGG888"
#define MyAppExeName "SrcBox.exe"

#define DefaultRepoURL "https://github.com/CGG888/SrcBox"
#define GitOriginURL GetEnv("GIT_ORIGIN_URL")
#define GitRepoURLEnv GetEnv("GIT_REPO_URL")
#define GitIssuesURLEnv GetEnv("GIT_ISSUES_URL")
#define GitReleasesURLEnv GetEnv("GIT_RELEASES_URL")
#define GitDescribe GetEnv("GIT_DESCRIBE")

#if GitRepoURLEnv == ""
  #define GitRepoURL DefaultRepoURL
#else
  #define GitRepoURL GitRepoURLEnv
#endif

#if GitIssuesURLEnv == ""
  #define GitIssuesURL GitRepoURL + "/issues"
#else
  #define GitIssuesURL GitIssuesURLEnv
#endif

#if GitReleasesURLEnv == ""
  #define GitReleasesURL GitRepoURL + "/releases"
#else
  #define GitReleasesURL GitReleasesURLEnv
#endif

#if GitDescribe != ""
  #undef MyAppVersion
  #define MyAppVersion GitDescribe
#endif

[Setup]
; NOTE: The value of AppId uniquely identifies this application. Do not use the same AppId value in installers for other applications.
; (To generate a new GUID, click Tools | Generate GUID inside the IDE.)
AppId={{A1B2C3D4-E5F6-7890-1234-56789ABCDEF0}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#GitRepoURL}
AppSupportURL={#GitIssuesURL}
AppUpdatesURL={#GitReleasesURL}
; Keep the per-user Program Files location used by earlier releases so an elevated upgrade
; overwrites the existing installation in place (user_settings.json and logs live next to the exe).
DefaultDirName={userpf}\{#MyAppName}
DisableProgramGroupPage=yes
; Admin elevation is required: the per-user installer failed to create its temp extraction
; directory for some users (Error 5: Access denied). Setup requests UAC elevation before
; extracting; the install directory itself stays the per-user Program Files folder above.
PrivilegesRequired=admin
OutputDir=Output
OutputBaseFilename=SrcBox_Setup_{#MyAppVersion}
VersionInfoVersion={#MyAppProductVersion}.0
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppProductVersion}
SetupIconFile=srcbox.ico
Compression=lzma
SolidCompression=yes
WizardStyle=modern
LicenseFile=LICENSE.txt
InfoBeforeFile=THIRD-PARTY-NOTICES.txt

[CustomMessages]
english.OpenGitHubRepo=Open GitHub repository after setup
english.GitHubHelp=For help or feedback, visit Issues: {#GitIssuesURL}

[Messages]
english.WelcomeLabel2=This wizard will install {#MyAppName} {#MyAppVersion}. Project: {#GitRepoURL}
english.FinishedLabel=Setup has finished installing {#MyAppName}. {cm:GitHubHelp}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; IMPORTANT: Make sure you run 'dotnet publish' before compiling this script!
Source: "bin\Release\net8.0-windows\win-x64\publish\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "bin\Release\net8.0-windows\win-x64\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; NOTE: Don't use "Flags: ignoreversion" on any shared system files
Source: "LICENSE.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "THIRD-PARTY-NOTICES.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{userdesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
Filename: "{#GitRepoURL}"; Description: "{cm:OpenGitHubRepo}"; Flags: nowait postinstall skipifsilent shellexec unchecked
