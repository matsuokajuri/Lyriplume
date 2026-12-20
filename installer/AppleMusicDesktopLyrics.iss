#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

#ifndef SourceDir
  #define SourceDir "..\artifacts\publish\win-x64"
#endif

#ifndef OutputDir
  #define OutputDir "..\artifacts\installer"
#endif

#define AppName "Apple Music Desktop Lyrics"
#define AppExeName "AppleMusicDesktopLyrics.App.exe"

[Setup]
AppId={{B6A16950-6FCB-41D5-BF33-FC3385CEB511}
AppName={cm:AppTitle}
AppVersion={#AppVersion}
AppVerName={cm:AppTitle} {#AppVersion}
AppPublisher=AppleMusicDesktopLyrics
; {autopf} follows the chosen install mode: the per-user Programs folder for
; a per-user install, Program Files for an administrative one.
DefaultDirName={autopf}\AppleMusicDesktopLyrics
DefaultGroupName={cm:AppTitle}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=AppleMusicDesktopLyrics-Setup-{#AppVersion}-win-x64
SetupIconFile=..\src\AppleMusicDesktopLyrics.App\Assets\AppIcon.ico
UninstallDisplayIcon={app}\{#AppExeName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
SetupLogging=yes
; Makes Explorer read the icons again, which it would keep after an update.
ChangesAssociations=yes
; Only asks when no language below is the one of Windows.
ShowLanguageDialog=auto
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoProductVersion={#AppVersion}
VersionInfoDescription={#AppName} Setup

[Languages]
; The first one is used when none matches.
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "chinesesimplified"; MessagesFile: "Languages\ChineseSimplified.isl"
Name: "chinesetraditional"; MessagesFile: "Languages\ChineseTraditional.isl"
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"

[CustomMessages]
english.AppTitle=Apple Music Desktop Lyrics
chinesesimplified.AppTitle=Apple Music 桌面歌词
chinesetraditional.AppTitle=Apple Music 桌面歌詞
japanese.AppTitle=Apple Music デスクトップ歌詞
korean.AppTitle=Apple Music 데스크톱 가사

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[InstallDelete]
; An update in another language would add its shortcuts next to the earlier ones.
Type: files; Name: "{autoprograms}\Apple Music Desktop Lyrics.lnk"; Languages: not english
Type: files; Name: "{autodesktop}\Apple Music Desktop Lyrics.lnk"; Languages: not english
Type: files; Name: "{autoprograms}\Apple Music 桌面歌词.lnk"; Languages: not chinesesimplified
Type: files; Name: "{autodesktop}\Apple Music 桌面歌词.lnk"; Languages: not chinesesimplified
Type: files; Name: "{autoprograms}\Apple Music 桌面歌詞.lnk"; Languages: not chinesetraditional
Type: files; Name: "{autodesktop}\Apple Music 桌面歌詞.lnk"; Languages: not chinesetraditional
Type: files; Name: "{autoprograms}\Apple Music デスクトップ歌詞.lnk"; Languages: not japanese
Type: files; Name: "{autodesktop}\Apple Music デスクトップ歌詞.lnk"; Languages: not japanese
Type: files; Name: "{autoprograms}\Apple Music 데스크톱 가사.lnk"; Languages: not korean
Type: files; Name: "{autodesktop}\Apple Music 데스크톱 가사.lnk"; Languages: not korean

[Icons]
Name: "{autoprograms}\{cm:AppTitle}"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\{cm:AppTitle}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Registry]
; Written by the app when starting with Windows is switched on.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "AppleMusicDesktopLyrics"; Flags: dontcreatekey uninsdeletevalue

[UninstallRun]
; It usually runs in the tray, where its files could not be removed.
Filename: "{sys}\taskkill.exe"; Parameters: "/IM {#AppExeName} /F"; Flags: runhidden; RunOnceId: "StopApp"

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{cm:AppTitle}}"; Flags: nowait postinstall skipifsilent
