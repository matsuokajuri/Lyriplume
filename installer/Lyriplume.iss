#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

#ifndef SourceDir
  #define SourceDir "..\artifacts\publish\win-x64"
#endif

#ifndef OutputDir
  #define OutputDir "..\artifacts\installer"
#endif

#define AppName "Lyriplume"
#define AppExeName "Lyriplume.exe"

[Setup]
AppId={{B6A16950-6FCB-41D5-BF33-FC3385CEB511}
AppName={cm:AppTitle}
AppVersion={#AppVersion}
AppVerName={cm:AppTitle} {#AppVersion}
AppPublisher=Lyriplume
DefaultDirName={code:DefaultFolder}
; DefaultFolder does that, without keeping the former name of the app.
UsePreviousAppDir=no
DefaultGroupName={cm:AppTitle}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=Lyriplume-Setup-{#AppVersion}-win-x64
SetupIconFile=..\src\Lyriplume.App\Assets\AppIcon.ico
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
english.AppTitle=Lyriplume
chinesesimplified.AppTitle=歌羽
chinesetraditional.AppTitle=歌羽
japanese.AppTitle=歌羽
korean.AppTitle=Lyriplume

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[InstallDelete]
; An update in another language would add its shortcuts next to the earlier ones.
Type: files; Name: "{autoprograms}\Lyriplume.lnk"; Languages: not (english or korean)
Type: files; Name: "{autodesktop}\Lyriplume.lnk"; Languages: not (english or korean)
Type: files; Name: "{autoprograms}\歌羽.lnk"; Languages: english or korean
Type: files; Name: "{autodesktop}\歌羽.lnk"; Languages: english or korean

[Icons]
Name: "{autoprograms}\{cm:AppTitle}"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\{cm:AppTitle}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Registry]
; Written by the app when starting with Windows is switched on, under its former name.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "AppleMusicDesktopLyrics"; Flags: dontcreatekey uninsdeletevalue

[UninstallRun]
; It usually runs in the tray, where its files could not be removed.
Filename: "{sys}\taskkill.exe"; Parameters: "/IM {#AppExeName} /F"; Flags: runhidden; RunOnceId: "StopApp"

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{cm:AppTitle}}"; Flags: nowait postinstall skipifsilent

[Code]
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{B6A16950-6FCB-41D5-BF33-FC3385CEB511}_is1';
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  RunValue = 'AppleMusicDesktopLyrics';
  { The names until version 2.3. }
  FormerFolder = 'AppleMusicDesktopLyrics';
  FormerExe = 'AppleMusicDesktopLyrics.App.exe';

var
  StartsWithWindows: Boolean;

function InstalledFolder: String;
begin
  if not RegQueryStringValue(HKA, UninstallKey, 'InstallLocation', Result) then
    Result := '';
  Result := RemoveBackslashUnlessRoot(Result);
end;

{ Where it is installed already. Otherwise autopf follows the chosen install mode: the
  per-user Programs folder for a per-user install, Program Files for an administrative one. }
function DefaultFolder(Param: String): String;
begin
  Result := InstalledFolder;
  if Result = '' then
    Result := ExpandConstant('{autopf}\Lyriplume')
  else if CompareText(ExtractFileName(Result), FormerFolder) = 0 then
    Result := ExtractFilePath(Result) + 'Lyriplume';
end;

{ A version with the former name is removed by its own uninstaller, which knows its files
  and shortcuts and closes it. Settings and saved lyrics are not touched by that; the app
  takes them over when it starts. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Folder, Uninstaller: String;
  ExitCode, Waited: Integer;
begin
  Result := '';
  Folder := InstalledFolder;
  Uninstaller := Folder + '\unins000.exe';
  if (Folder = '') or not FileExists(Folder + '\' + FormerExe) or not FileExists(Uninstaller) then
    exit;

  StartsWithWindows := RegValueExists(HKCU, RunKey, RunValue);
  if Exec(Uninstaller, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', '', SW_HIDE, ewWaitUntilTerminated, ExitCode) then
  begin
    { It leaves the work to a copy of itself and is deleted last. }
    Waited := 0;
    while FileExists(Uninstaller) and (Waited < 600) do
    begin
      Sleep(100);
      Waited := Waited + 1;
    end;
    Sleep(500);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and StartsWithWindows then
    RegWriteStringValue(HKCU, RunKey, RunValue, '"' + ExpandConstant('{app}\{#AppExeName}') + '" --background');
end;
