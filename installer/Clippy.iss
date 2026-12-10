; Installer für Clippy (Inno Setup 6.6 oder neuer, gebaut im GitHub-Workflow).
; Aufruf: ISCC.exe /DAppVersion=0.140.0 /DAppVersionText="0.140.0 Beta" /DSourceDir=..\publish installer\Clippy.iss
;
; Wichtig:
; - Die exe heißt weiter ClipManager.exe (Update-Knopf älterer Versionen, siehe CLAUDE.md).
; - Standard ist "Nur für mich" (Benutzerordner, keine Adminrechte). "Für alle Benutzer" geht nach "Programme".
; - Der Update-Knopf im Programm startet bei installierten Versionen diesen Installer mit
;   /SILENT /UPDATE: gleicher Ordner, gleiche Rechte, Verknüpfungen bleiben wie sie sind, danach startet Clippy neu.
; - Clips, Einstellungen und Bibliothek liegen nie im Programmordner.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef AppVersionText
  #define AppVersionText AppVersion
#endif
#ifndef SourceDir
  #define SourceDir "..\publish"
#endif

#define AppName "Clippy"
#define AppExe "ClipManager.exe"
#define RepoUrl "https://github.com/KevOnFire/clip-manager"

[Setup]
; Nie ändern: daran erkennt Windows (und der Installer bei Updates) die bestehende Installation.
AppId={{7CFDA170-CA07-4BE1-9736-51909BF275F5}
AppName={#AppName}
AppVersion={#AppVersionText}
AppVerName={#AppName} {#AppVersionText}
AppPublisher=KevOnFire
AppPublisherURL={#RepoUrl}
AppSupportURL={#RepoUrl}/issues
AppUpdatesURL={#RepoUrl}/releases
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} Setup

DefaultDirName={autopf}\{#AppName}
DisableDirPage=no
DisableWelcomePage=no
DisableProgramGroupPage=yes
DisableReadyPage=no
DirExistsWarning=no
ShowLanguageDialog=no

; Standard: nur für den aktuellen Benutzer (keine Adminrechte, Update-Knopf ohne Nachfrage).
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
UsePreviousPrivileges=yes
UsePreviousAppDir=yes
UsePreviousTasks=yes

ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0

; Läuft Clippy noch, fragt der Installer, ob er es schließen soll (Mutex aus SingleInstance.cs).
AppMutex=Clippy.ClipManager.SingleInstance
CloseApplications=yes
RestartApplications=no

WizardStyle=modern dark
WizardImageFile=seite-100.png,seite-150.png,seite-200.png
WizardSmallImageFile=logo-100.png,logo-150.png,logo-200.png
SetupIconFile=..\src\ClipManager\Assets\clippy.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}

OutputDir=..\setup-out
OutputBaseFilename=Clippy-Setup
Compression=lzma2/max
SolidCompression=yes

[Languages]
Name: "de"; MessagesFile: "compiler:Languages\German.isl"

[Messages]
; Clippy duzt, also auch der Installer.
SetupWindowTitle=%1 installieren
PrivilegesRequiredOverrideTitle=Für wen installieren?
PrivilegesRequiredOverrideInstruction=Für wen soll Clippy installiert werden?
PrivilegesRequiredOverrideText1=%1 kann für alle Benutzer dieses PCs (braucht Adminrechte) oder nur für dich installiert werden.
PrivilegesRequiredOverrideText2=%1 kann nur für dich oder für alle Benutzer dieses PCs (braucht Adminrechte) installiert werden.
PrivilegesRequiredOverrideAllUsers=Für &alle Benutzer
PrivilegesRequiredOverrideAllUsersRecommended=Für &alle Benutzer (empfohlen)
PrivilegesRequiredOverrideCurrentUser=Nur für &mich
PrivilegesRequiredOverrideCurrentUserRecommended=Nur für &mich (empfohlen)
SetupAppRunningError=Clippy läuft gerade noch.%n%nMach Clippy bitte zu und klick dann auf "OK" (oder auf "Abbrechen", um aufzuhören).
UninstallAppRunningError=Clippy läuft gerade noch.%n%nMach Clippy bitte zu und klick dann auf "OK" (oder auf "Abbrechen", um aufzuhören).
ExitSetupMessage=Clippy ist noch nicht fertig installiert.%n%nDu kannst das Setup später einfach nochmal starten.%n%nSetup jetzt beenden?
WelcomeLabel1=Willkommen beim Clippy-Setup
WelcomeLabel2=Der Assistent installiert [name/ver] auf deinem PC.%n%nClippy zeigt deine OBS-Clips, du kannst sie schneiden und passend fürs Discord-Limit exportieren.
ClickNext=Klick auf "Weiter", um loszulegen.
WizardSelectDir=Zielordner wählen
SelectDirDesc=Wohin soll Clippy installiert werden?
SelectDirLabel3=Clippy wird in diesen Ordner installiert.
SelectDirBrowseLabel=Zum Ändern auf "Durchsuchen …" klicken. Deine Clips, Einstellungen und Schnitte liegen woanders und bleiben, egal welchen Ordner du nimmst.
DiskSpaceMBLabel=Mindestens [mb] MB freier Speicherplatz sind nötig.
DiskSpaceGBLabel=Mindestens [gb] GB freier Speicherplatz sind nötig.
WizardSelectTasks=Symbole
SelectTasksDesc=Wo soll Clippy zu finden sein?
SelectTasksLabel2=Wähl aus, was der Assistent anlegen soll, und klick dann auf "Weiter".
WizardReady=Bereit zur Installation
ReadyLabel1=Clippy kann jetzt installiert werden.
ReadyLabel2a=Klick auf "Installieren". Mit "Zurück" kannst du noch was ändern.
ReadyLabel2b=Klick auf "Installieren", um loszulegen.
WizardInstalling=Installiere …
InstallingLabel=Einen Moment, Clippy wird installiert.
FinishedHeadingLabel=Clippy ist installiert
FinishedLabelNoIcons=Clippy ist fertig installiert.
FinishedLabel=Clippy ist fertig installiert und lässt sich über die angelegten Symbole starten.
ClickFinish=Klick auf "Fertigstellen", um das Setup zu schließen.
ConfirmUninstall=Willst du %1 wirklich entfernen?
UninstallStatusLabel=Einen Moment, %1 wird entfernt.
UninstalledAll=%1 wurde entfernt.

[Tasks]
Name: "desktopicon"; Description: "Symbol auf dem &Desktop"
Name: "startmenuicon"; Description: "Eintrag im &Startmenü (auch über die Windows-Suche zu finden)"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
; Bei Updates (/UPDATE) werden Verknüpfungen nicht angefasst: Wer das Desktop-Symbol gelöscht hat, bekommt es nicht wieder.
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: startmenuicon; Check: not IsUpdate
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon; Check: not IsUpdate

[Run]
; Normale Installation: Haken "Clippy jetzt starten" auf der letzten Seite.
Filename: "{app}\{#AppExe}"; Description: "Clippy jetzt starten"; Flags: nowait postinstall skipifsilent
; Update aus dem Programm (/SILENT /UPDATE): Clippy danach wieder starten, als normaler Benutzer.
Filename: "{app}\{#AppExe}"; Flags: nowait runasoriginaluser; Check: IsUpdate

[Code]
var
  DeleteUserData: Boolean;

// True, wenn der Update-Knopf im Programm den Installer gestartet hat.
function IsUpdate: Boolean;
begin
  Result := Pos('/UPDATE', UpperCase(GetCmdTail)) > 0;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    DeleteUserData := (not UninstallSilent) and (MsgBox(
      'Sollen auch deine Einstellungen, Favoriten, Schnitte und der Zwischenspeicher gelöscht werden?' + #13#10#13#10 +
      'Deine Clips bleiben auf jeden Fall liegen. Nimm "Nein", wenn du Clippy später wieder installieren willst.',
      mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES);
  end;

  if (CurUninstallStep = usPostUninstall) and DeleteUserData then
  begin
    // Einstellungen, Bibliothek (Favoriten, Schnitte, Kategorien), Objekt-Bilder, OBS-Skripte
    DelTree(ExpandConstant('{userappdata}\ClipManager'), True, True, True);
    // Vorschaubilder, Tonspuren, Log
    DelTree(ExpandConstant('{localappdata}\ClipManager'), True, True, True);
  end;
end;
