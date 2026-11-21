; =====================================================================================
;  Ewidencja HomeLab – instalator Windows (Inno Setup 6.3+)
;  Plik zapisz jako UTF-8 Z BOM (polskie znaki).
;
;  Kompilacja (po `build/build.sh publish win-x64` albo `build/build.ps1`):
;    ISCC.exe installer\EwidencjaHomeLab.iss /DMyAppVersion=1.4.0 /DMyAppVersionNumeric=1.4.0.0
;
;  Parametry /D (wszystkie opcjonalne):
;    MyAppVersion, MyAppVersionNumeric, MyAppFileVersion, SourceDir, OutputDir,
;    Sign  (+ /Ssigntool="signtool.exe sign /fd SHA256 /tr <TSA> /td SHA256 /a $f")
; =====================================================================================

#define MyAppName      "Ewidencja HomeLab"
#define MyAppExeName   "EwidencjaHomeLab.exe"
#define MyAppPublisher "qbsss"

#ifndef MyAppVersion
  #define MyAppVersion "0.0.0-dev"
#endif
#ifndef MyAppVersionNumeric
  #define MyAppVersionNumeric "0.0.0.0"
#endif
#ifndef MyAppFileVersion
  #define MyAppFileVersion MyAppVersion
#endif
#ifndef SourceDir
  #define SourceDir "..\artifacts\win-x64\app"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts\dist"
#endif

[Setup]
; NIGDY nie zmieniaj AppId po pierwszym wydaniu – po nim Windows rozpoznaje aktualizacje
AppId={{BF074FBB-4FF8-4BF1-903F-53B950B6542F}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
VersionInfoVersion={#MyAppVersionNumeric}
VersionInfoProductName={#MyAppName}
VersionInfoDescription={#MyAppName} – instalator
VersionInfoCompany={#MyAppPublisher}

DefaultDirName={autopf}\EwidencjaHomeLab
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
SetupIconFile=..\EwidencjaHomeLab\Assets\icon.ico

; domyślnie instalacja per-użytkownik (bez UAC); w oknie dialogowym można wybrać "dla wszystkich"
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763

OutputDir={#OutputDir}
OutputBaseFilename=EwidencjaHomeLab-{#MyAppFileVersion}-win-x64-setup
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes

WizardStyle=modern
ShowLanguageDialog=auto
UsePreviousLanguage=no
SetupMutex=EwidencjaHomeLabSetupMutex
SetupLogging=yes
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
RestartApplications=no

#ifdef Sign
SignTool=signtool
SignedUninstaller=yes
#endif

[Languages]
Name: "polish";  MessagesFile: "compiler:Languages\Polish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; self-contained: aplikacja + Worker\ + Extensions\<id>\ + Assets\ (cały wynik `publish`)
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}";  Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[InstallDelete]
; przy aktualizacji zestaw plików self-contained się zmienia – sprzątamy resztki starej wersji
; (tylko gdy w {app} już stoi nasz program; użytkownik nie trzyma tu własnych plików,
;  rozszerzenia użytkownika leżą w %APPDATA%\Inwentarz\extensions)
Type: filesandordirs; Name: "{app}\Worker";     Check: AppAlreadyInstalled
Type: filesandordirs; Name: "{app}\Extensions"; Check: AppAlreadyInstalled
Type: filesandordirs; Name: "{app}\Assets";     Check: AppAlreadyInstalled
Type: filesandordirs; Name: "{app}\runtimes";   Check: AppAlreadyInstalled
Type: files;          Name: "{app}\*.dll";      Check: AppAlreadyInstalled
Type: files;          Name: "{app}\*.json";     Check: AppAlreadyInstalled

[UninstallDelete]
Type: filesandordirs; Name: "{app}\Worker"
Type: filesandordirs; Name: "{app}\Extensions"
Type: filesandordirs; Name: "{app}\Assets"
Type: filesandordirs; Name: "{app}\runtimes"

[CustomMessages]
polish.RemoveUserData=Czy usunąć także dane użytkownika (ustawienia, profile połączeń, zainstalowane rozszerzenia, dziennik audytu)?%n%nHasła zapisane w Menedżerze poświadczeń Windows (wpisy „EwidencjaHomeLab:”) nie zostaną usunięte.
english.RemoveUserData=Do you also want to remove user data (settings, connection profiles, installed extensions, audit log)?%n%nPasswords stored in Windows Credential Manager (entries "EwidencjaHomeLab:") will not be removed.

[Code]
function AppAlreadyInstalled: Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\{#MyAppExeName}'));
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RoamingDir, LocalDir: String;
begin
  if CurUninstallStep <> usPostUninstall then Exit;

  { tryb cichy: dane użytkownika nigdy nie są kasowane }
  if UninstallSilent then Exit;

  RoamingDir := ExpandConstant('{userappdata}\Inwentarz');
  LocalDir   := ExpandConstant('{localappdata}\Inwentarz');
  if not (DirExists(RoamingDir) or DirExists(LocalDir)) then Exit;

  if MsgBox(CustomMessage('RemoveUserData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
  begin
    DelTree(RoamingDir, True, True, True);
    DelTree(LocalDir, True, True, True);
  end;
end;