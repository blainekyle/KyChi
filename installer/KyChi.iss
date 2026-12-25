#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif

#ifndef PublishDir
  #define PublishDir "..\publish\win-x64-self-contained"
#endif

#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

[Setup]
AppId={{8D4E6C1E-9A3B-4F82-B9C4-5E21A7D0F912}
AppName=KyChi
AppVersion={#AppVersion}
AppVerName=KyChi v{#AppVersion}
AppPublisher=blainekyle
AppPublisherURL=https://github.com/blainekyle/KyChi
AppSupportURL=https://github.com/blainekyle/KyChi/issues
AppUpdatesURL=https://github.com/blainekyle/KyChi/releases
DefaultDirName={autopf}\KyChi
DefaultGroupName=KyChi
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir={#OutputDir}
OutputBaseFilename=KyChi-Setup-v{#AppVersion}-win-x64
SetupIconFile=..\src\KyChi\Assets\kychi.ico
UninstallDisplayIcon={app}\KyChi.exe
UninstallDisplayName=KyChi — Remote Play Frontend for chiaki-ng
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
CloseApplications=yes
MinVersion=10.0.19041

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\KyChi"; Filename: "{app}\KyChi.exe"; WorkingDir: "{app}"; IconFilename: "{app}\KyChi.exe"; Comment: "Lightweight Frontend & Launcher for chiaki-ng"
Name: "{autodesktop}\KyChi"; Filename: "{app}\KyChi.exe"; WorkingDir: "{app}"; IconFilename: "{app}\KyChi.exe"; Comment: "Lightweight Frontend & Launcher for chiaki-ng"; Tasks: desktopicon

[Run]
Filename: "{app}\KyChi.exe"; Description: "Launch KyChi"; Flags: nowait postinstall skipifsilent
