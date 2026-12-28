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
#define MiniExe "ClippyMini.exe"
#define RecorderExe "rekorder\ClippyRekorder.exe"
#define AppMutexName "Clippy.ClipManager.SingleInstance"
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
; Sprache wie Windows (Deutsch, sonst Englisch), nicht die von der letzten Installation: Bis Dezember 2026 gab es nur Deutsch.
UsePreviousLanguage=no

ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0

; Läuft Clippy noch, bittet der Installer darum, es zuzumachen (Mutex aus SingleInstance.cs).
AppMutex={#AppMutexName}
; Nie die Automatik von Windows: In jedem Programm, das die Aufnahme mal erfasst hat (Spiele, Snipping Tool), steckt noch eine DLL aus unserem
; Ordner, und Windows würde all diese Programme beenden. Was gesperrt ist, macht stattdessen MakeRoom unten frei.
CloseApplications=no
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
; Englisch zuerst: Das nimmt Setup, wenn Windows weder auf Englisch noch auf Deutsch steht.
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"

[Messages]
; Clippy duzt, also auch der Installer.
de.SetupWindowTitle=%1 installieren
de.PrivilegesRequiredOverrideTitle=Für wen installieren?
de.PrivilegesRequiredOverrideInstruction=Für wen soll Clippy installiert werden?
de.PrivilegesRequiredOverrideText1=%1 kann für alle Benutzer dieses PCs (braucht Adminrechte) oder nur für dich installiert werden.
de.PrivilegesRequiredOverrideText2=%1 kann nur für dich oder für alle Benutzer dieses PCs (braucht Adminrechte) installiert werden.
de.PrivilegesRequiredOverrideAllUsers=Für &alle Benutzer
de.PrivilegesRequiredOverrideAllUsersRecommended=Für &alle Benutzer (empfohlen)
de.PrivilegesRequiredOverrideCurrentUser=Nur für &mich
de.PrivilegesRequiredOverrideCurrentUserRecommended=Nur für &mich (empfohlen)
de.SetupAppRunningError=Clippy läuft gerade noch.%n%nMach Clippy bitte zu und klick dann auf "OK" (oder auf "Abbrechen", um aufzuhören).
de.UninstallAppRunningError=Clippy läuft gerade noch.%n%nMach Clippy bitte zu und klick dann auf "OK" (oder auf "Abbrechen", um aufzuhören).
de.ExitSetupMessage=Clippy ist noch nicht fertig installiert.%n%nDu kannst das Setup später einfach nochmal starten.%n%nSetup jetzt beenden?
de.WelcomeLabel1=Willkommen beim Clippy-Setup
de.WelcomeLabel2=Der Assistent installiert [name/ver] auf deinem PC.%n%nClippy nimmt deine Clips auf, mit OBS oder ganz ohne. Du kannst sie schneiden und passend fürs Discord-Limit exportieren.
de.ClickNext=Klick auf "Weiter", um loszulegen.
de.WizardSelectDir=Zielordner wählen
de.SelectDirDesc=Wohin soll Clippy installiert werden?
de.SelectDirLabel3=Clippy wird in diesen Ordner installiert.
de.SelectDirBrowseLabel=Zum Ändern auf "Durchsuchen …" klicken. Deine Clips, Einstellungen und Schnitte liegen woanders und bleiben, egal welchen Ordner du nimmst.
de.DiskSpaceMBLabel=Mindestens [mb] MB freier Speicherplatz sind nötig.
de.DiskSpaceGBLabel=Mindestens [gb] GB freier Speicherplatz sind nötig.
de.WizardSelectTasks=Symbole
de.SelectTasksDesc=Wo soll Clippy zu finden sein?
de.SelectTasksLabel2=Wähl aus, was der Assistent anlegen soll, und klick dann auf "Weiter".
de.WizardReady=Bereit zur Installation
de.ReadyLabel1=Clippy kann jetzt installiert werden.
de.ReadyLabel2a=Klick auf "Installieren". Mit "Zurück" kannst du noch was ändern.
de.ReadyLabel2b=Klick auf "Installieren", um loszulegen.
de.WizardInstalling=Installiere …
de.InstallingLabel=Einen Moment, Clippy wird installiert.
de.FinishedHeadingLabel=Clippy ist installiert
de.FinishedLabelNoIcons=Clippy ist fertig installiert.
de.FinishedLabel=Clippy ist fertig installiert und lässt sich über die angelegten Symbole starten.
de.ClickFinish=Klick auf "Fertigstellen", um das Setup zu schließen.
de.ConfirmUninstall=Willst du %1 wirklich entfernen?
de.UninstallStatusLabel=Einen Moment, %1 wird entfernt.
de.UninstalledAll=%1 wurde entfernt.

en.SetupWindowTitle=Install %1
en.PrivilegesRequiredOverrideTitle=Install for whom?
en.PrivilegesRequiredOverrideInstruction=Who should Clippy be installed for?
en.PrivilegesRequiredOverrideText1=%1 can be installed for all users of this PC (needs admin rights) or only for you.
en.PrivilegesRequiredOverrideText2=%1 can be installed only for you or for all users of this PC (needs admin rights).
en.PrivilegesRequiredOverrideAllUsers=For &all users
en.PrivilegesRequiredOverrideAllUsersRecommended=For &all users (recommended)
en.PrivilegesRequiredOverrideCurrentUser=Only for &me
en.PrivilegesRequiredOverrideCurrentUserRecommended=Only for &me (recommended)
en.SetupAppRunningError=Clippy is still running.%n%nPlease close Clippy and then click "OK" (or "Cancel" to stop).
en.UninstallAppRunningError=Clippy is still running.%n%nPlease close Clippy and then click "OK" (or "Cancel" to stop).
en.ExitSetupMessage=Clippy isn't fully installed yet.%n%nYou can simply run the setup again later.%n%nExit setup now?
en.WelcomeLabel1=Welcome to the Clippy setup
en.WelcomeLabel2=This will install [name/ver] on your PC.%n%nClippy records your clips, with OBS or without it. You can trim them and export them to fit the Discord limit.
en.ClickNext=Click "Next" to get started.
en.WizardSelectDir=Choose a folder
en.SelectDirDesc=Where should Clippy be installed?
en.SelectDirLabel3=Clippy will be installed in this folder.
en.SelectDirBrowseLabel=Click "Browse" to change it. Your clips, settings and cuts are stored elsewhere and stay, no matter which folder you pick.
en.DiskSpaceMBLabel=At least [mb] MB of free disk space is required.
en.DiskSpaceGBLabel=At least [gb] GB of free disk space is required.
en.WizardSelectTasks=Shortcuts
en.SelectTasksDesc=Where do you want to find Clippy?
en.SelectTasksLabel2=Choose what the setup should create, then click "Next".
en.WizardReady=Ready to install
en.ReadyLabel1=Clippy can now be installed.
en.ReadyLabel2a=Click "Install". You can still change things with "Back".
en.ReadyLabel2b=Click "Install" to get started.
en.WizardInstalling=Installing …
en.InstallingLabel=One moment, Clippy is being installed.
en.FinishedHeadingLabel=Clippy is installed
en.FinishedLabelNoIcons=Clippy is installed.
en.FinishedLabel=Clippy is installed and can be started with the shortcuts that were created.
en.ClickFinish=Click "Finish" to close the setup.
en.ConfirmUninstall=Do you really want to remove %1?
en.UninstallStatusLabel=One moment, %1 is being removed.
en.UninstalledAll=%1 was removed.

[CustomMessages]
de.TaskDesktop=Symbol auf dem &Desktop
en.TaskDesktop=Icon on the &desktop
de.TaskStartMenu=Eintrag im &Startmenü (auch über die Windows-Suche zu finden)
en.TaskStartMenu=Entry in the &Start menu (so Windows search finds it too)
de.StartNow=Clippy jetzt starten
en.StartNow=Start Clippy now
de.DeleteData=Sollen auch deine Einstellungen, Favoriten, Schnitte und der Zwischenspeicher gelöscht werden?%n%nDeine Clips bleiben auf jeden Fall liegen. Nimm "Nein", wenn du Clippy später wieder installieren willst.
de.StillRunning=Clippy läuft gerade. Mach es bitte zu, geh dann zurück und klick nochmal auf "Installieren".
en.StillRunning=Clippy is still running. Please close it, then go back and click "Install" again.
en.DeleteData=Do you also want to delete your settings, favorites, cuts and the cache?%n%nYour clips stay in any case. Choose "No" if you want to install Clippy again later.

[Tasks]
Name: "desktopicon"; Description: "{cm:TaskDesktop}"
Name: "startmenuicon"; Description: "{cm:TaskStartMenu}"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; BeforeInstall: MakeRoom

[Icons]
; Bei Updates (/UPDATE) werden Verknüpfungen nicht angefasst: Wer das Desktop-Symbol gelöscht hat, bekommt es nicht wieder.
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: startmenuicon; Check: not IsUpdate
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon; Check: not IsUpdate

[UninstallDelete]
; Eintrag, den Clippy selbst angelegt hat (Einstellungen → Programm → "Clippy im Startmenü"), wenn der Haken beim Installieren aus war.
Type: files; Name: "{autoprograms}\{#AppName}.lnk"

[Run]
; Normale Installation: Haken "Clippy jetzt starten" auf der letzten Seite.
Filename: "{app}\{#AppExe}"; Description: "{cm:StartNow}"; Flags: nowait postinstall skipifsilent
; Update aus dem Programm (/SILENT /UPDATE): Clippy danach wieder starten, als normaler Benutzer.
Filename: "{app}\{#AppExe}"; Flags: nowait runasoriginaluser; Check: IsUpdate

[Code]
const
  // Anhängsel für Dateien, die beim Update noch jemand benutzt hat
  OldMark = '.clippy-alt';

var
  DeleteUserData, FilesDone: Boolean;
  // Alter Pfad und neuer Name dazu, falls das Setup abbricht
  RenamedFrom, RenamedTo: array of String;

// True, wenn der Update-Knopf im Programm den Installer gestartet hat.
function IsUpdate: Boolean;
begin
  Result := Pos('/UPDATE', UpperCase(GetCmdTail)) > 0;
end;

// Das Mini-Programm läuft meist im Tray und würde seine exe sperren, genauso die eingebaute Aufnahme.
// Erst das Mini-Programm, denn es startet eine beendete Aufnahme sonst wieder. Clippy startet beide nach dem Update selbst.
procedure StopMini;
var
  Code: Integer;
  Mini, Recorder: String;
begin
  Mini := ExpandConstant('{app}\{#MiniExe}');
  if FileExists(Mini) then
    Exec(Mini, '--beenden', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Recorder := ExpandConstant('{app}\{#RecorderExe}');
  if FileExists(Recorder) then
    Exec(Recorder, '--beenden', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

function IsInUse(FileName: String): Boolean;
var
  Stream: TFileStream;
begin
  Result := False;
  try
    Stream := TFileStream.Create(FileName, fmOpenReadWrite or fmShareDenyNone);
    Stream.Free;
  except
    Result := True;
  end;
end;

// Läuft direkt vor jeder Datei, die das Setup schreibt. Steckt die alte noch in einem anderen Programm, lässt sie sich nicht überschreiben,
// aber umbenennen: Das andere Programm läuft einfach weiter.
procedure MakeRoom;
var
  Target: String;
  Number: Integer;
begin
  Target := ExpandConstant(CurrentFileName);
  if not FileExists(Target) then
    Exit;
  if not IsInUse(Target) then
    Exit;
  Number := 1;
  while FileExists(Target + OldMark + IntToStr(Number)) do
    Number := Number + 1;
  if RenameFile(Target, Target + OldMark + IntToStr(Number)) then
  begin
    Log('Wird noch benutzt, umbenannt: ' + Target);
    SetArrayLength(RenamedFrom, GetArrayLength(RenamedFrom) + 1);
    SetArrayLength(RenamedTo, GetArrayLength(RenamedFrom));
    RenamedFrom[GetArrayLength(RenamedFrom) - 1] := Target;
    RenamedTo[GetArrayLength(RenamedTo) - 1] := Target + OldMark + IntToStr(Number);
  end;
end;

// Umbenannte Dateien von früher löschen. Benutzt sie immer noch jemand, klappt es beim nächsten Mal.
procedure DeleteOldFiles(Folder: String);
var
  Found: TFindRec;
begin
  if not FindFirst(Folder + '\*', Found) then
    Exit;
  try
    repeat
      if Found.Attributes and FILE_ATTRIBUTE_DIRECTORY = 0 then
      begin
        if Pos(OldMark, Found.Name) > 0 then
          DeleteFile(Folder + '\' + Found.Name);
      end
      else if (Found.Name <> '.') and (Found.Name <> '..') then
        DeleteOldFiles(Folder + '\' + Found.Name);
    until not FindNext(Found);
  finally
    FindClose(Found);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    FilesDone := True;
    DeleteOldFiles(ExpandConstant('{app}'));
  end;
end;

// Abgebrochen: Was umbenannt wurde und jetzt fehlt, kommt zurück, sonst wäre das alte Clippy kaputt
procedure DeinitializeSetup;
var
  I: Integer;
begin
  if FilesDone then
    Exit;
  for I := 0 to GetArrayLength(RenamedFrom) - 1 do
    if not FileExists(RenamedFrom[I]) then
      RenameFile(RenamedTo[I], RenamedFrom[I]);
end;

// Kommt, bevor die erste Datei geschrieben wird
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  // Beim Start des Setups war Clippy zu, vielleicht hat es inzwischen jemand wieder aufgemacht
  if CheckForMutexes('{#AppMutexName}') then
  begin
    Result := CustomMessage('StillRunning');
    Exit;
  end;
  StopMini;
end;

// "Mit Adminrechten aufnehmen": Windows-Aufgabe und Kopie unter "Programme" räumt Clippy selbst weg (AdminSetup.cs), Windows fragt dafür einmal nach.
procedure RemoveAdminCopy;
var
  Code: Integer;
begin
  if DirExists(ExpandConstant('{commonpf64}\Clippy Aufnahme')) and not UninstallSilent then
    ShellExec('runas', ExpandConstant('{app}\{#AppExe}'), '--aufnahme-admin aus', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    StopMini;
    DeleteOldFiles(ExpandConstant('{app}'));
    RemoveAdminCopy;
    // Autostart-Eintrag des Mini-Programms (ToastAutostart.cs)
    RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Clippy Einblendung');
    DeleteUserData := (not UninstallSilent) and (MsgBox(CustomMessage('DeleteData'),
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
