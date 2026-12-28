# Testet den fertigen Installer im GitHub-Workflow (Windows-Runner) und macht Bildschirmfotos jeder Seite:
# normal installieren, Update-Modus wie der Update-Knopf, wieder deinstallieren.
# Aufruf: pwsh installer/installer-testen.ps1 -Setup setup-out/Clippy-Setup.exe -Out installer-bilder
param(
    [Parameter(Mandatory)] [string] $Setup,
    [Parameter(Mandatory)] [string] $Out
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
New-Item -ItemType Directory -Force $Out | Out-Null
$Setup = (Resolve-Path $Setup).Path
$log = Join-Path $Out 'ergebnis.txt'
$shell = New-Object -ComObject WScript.Shell
$fehler = 0

function Notiz([string] $text) { Write-Host $text; Add-Content -Path $log -Value $text -Encoding utf8 }
function Pruefe([bool] $ok, [string] $was) {
    if ($ok) { Notiz "OK     $was" } else { Notiz "FEHLER $was"; $script:fehler++ }
}

function Foto([string] $name) {
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
    $bmp.Save((Join-Path $Out "$name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
}

Add-Type -Namespace Clippy -Name Fenster -MemberDefinition @'
[DllImport("user32.dll")] public static extern System.IntPtr GetForegroundWindow();
[DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(System.IntPtr hWnd, out uint processId);
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr hWnd);
'@

# Prozess, dem das Fenster im Vordergrund gehört
function VordergrundPid {
    $id = [uint32] 0
    [void] [Clippy.Fenster]::GetWindowThreadProcessId([Clippy.Fenster]::GetForegroundWindow(), [ref] $id)
    return [int] $id
}

# Holt das Fenster des Installers/Deinstallers nach vorne und drückt eine Taste.
# Die Taste geht NUR raus, wenn genau dieses Fenster vorne ist. Sonst landete sie in der Konsole
# des GitHub-Runners (11.12.2026: Runner verlor danach die Verbindung, Build hing 49 Minuten).
function Taste([string] $muster, [string] $taste) {
    # Muster = Prozessname. Ohne Muster: jüngstes Fenster, dessen Titel nach Clippy-Setup/Entfernen aussieht
    # (der Deinstaller läuft als Kopie unter einem zufälligen Namen im Temp-Ordner).
    for ($versuch = 0; $versuch -lt 10; $versuch++) {
        if ($muster) {
            $p = Get-Process | Where-Object { $_.MainWindowHandle -ne 0 -and $_.ProcessName -like $muster } | Select-Object -Last 1
        } else {
            $p = Get-Process | Where-Object { $_.MainWindowHandle -ne 0 -and $_.ProcessName -ne 'ClipManager' -and
                $_.MainWindowTitle -match 'Clippy|ntfernen|einstall' } | Sort-Object StartTime -Descending | Select-Object -First 1
        }
        if ($p) {
            if ((VordergrundPid) -ne $p.Id) {
                [void] $shell.AppActivate($p.Id)
                Start-Sleep -Milliseconds 300
                if ((VordergrundPid) -ne $p.Id) { [void] [Clippy.Fenster]::SetForegroundWindow($p.MainWindowHandle) }
            }
            Start-Sleep -Milliseconds 400
            # Dialoge (Nachfragen) gehören zum selben Prozess, auch wenn sie nicht das Hauptfenster sind
            if ((VordergrundPid) -eq $p.Id) {
                Notiz "       Taste $taste an $($p.ProcessName): $($p.MainWindowTitle)"
                [System.Windows.Forms.SendKeys]::SendWait($taste)
                return
            }
        }
        Start-Sleep -Milliseconds 600
    }
    Notiz "FEHLER Taste ${taste}: passendes Fenster nicht im Vordergrund, nichts gedrückt"
    $script:fehler++
}

# Räumt am Ende alles weg, was der Test gestartet hat (sonst hält es den Schritt offen)
function Aufraeumen {
    Get-Process | Where-Object { $_.ProcessName -like 'Clippy-Setup*' -or $_.ProcessName -like '_unins*' -or
        $_.ProcessName -in 'ClipManager', 'ClippyMini', 'ClippyRekorder' -or $_.ProcessName -like 'unins0*' } | Stop-Process -Force -ErrorAction SilentlyContinue
}

$appDir = Join-Path $env:LOCALAPPDATA 'Programs\Clippy'
$exe = Join-Path $appDir 'ClipManager.exe'
$desktop = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Clippy.lnk'
$startmenu = Join-Path ([Environment]::GetFolderPath('Programs')) 'Clippy.lnk'

# 0) Auf Deutsch nur kurz ansehen, denn das Windows hier ist englisch und der Rest läuft deshalb auf Englisch
$de = Start-Process $Setup -ArgumentList '/LANG=de' -PassThru
Start-Sleep 6; Foto '0-deutsch'
Get-Process | Where-Object { $_.ProcessName -like 'Clippy-Setup*' } | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep 2

# 1) Normale Installation, Seite für Seite mit Enter (= Standard-Knopf)
Notiz "Installer: $Setup ($([math]::Round((Get-Item $Setup).Length / 1MB, 1)) MB)"
$proc = Start-Process $Setup -PassThru
Start-Sleep 6; Foto '1-fuer-wen'
Taste 'Clippy-Setup*' '{ENTER}'   # Nur für mich (empfohlen)
Start-Sleep 4; Foto '2-willkommen'
Taste 'Clippy-Setup*' '{ENTER}'
Start-Sleep 2; Foto '3-zielordner'
Taste 'Clippy-Setup*' '{ENTER}'
Start-Sleep 2; Foto '4-symbole'
Taste 'Clippy-Setup*' '{ENTER}'
Start-Sleep 2; Foto '5-bereit'
Taste 'Clippy-Setup*' '{ENTER}'
Start-Sleep 2; Foto '6-installiere'
# Fertig, wenn die letzte Seite da ist (Titel bleibt gleich, also an der fertigen Installation + Wartezeit erkennen)
for ($i = 0; $i -lt 120 -and -not (Test-Path (Join-Path $appDir 'unins000.dat')); $i++) { Start-Sleep 1 }
Start-Sleep 10; Foto '7-fertig'
Taste 'Clippy-Setup*' ' '         # Haken "Clippy jetzt starten" raus
Start-Sleep 1
Taste 'Clippy-Setup*' '{ENTER}'   # Fertigstellen
for ($i = 0; $i -lt 3 -and -not $proc.WaitForExit(10000); $i++) { Taste 'Clippy-Setup*' '{ENTER}' }
Pruefe ($proc.HasExited) 'Setup nach "Fertigstellen" zu'
Get-Process ClipManager -ErrorAction SilentlyContinue | Stop-Process -Force

Pruefe (Test-Path $exe) "ClipManager.exe in $appDir"
Pruefe (Test-Path (Join-Path $appDir 'ffmpeg\ffmpeg.exe')) 'ffmpeg mitinstalliert'
$mini = Join-Path $appDir 'ClippyMini.exe'
Pruefe (Test-Path $mini) 'Mini-Programm für die Einblendung mitinstalliert'
$rekorder = Join-Path $appDir 'rekorder\ClippyRekorder.exe'
Pruefe (Test-Path $rekorder) 'Eingebaute Aufnahme mitinstalliert'
Pruefe (Test-Path (Join-Path $appDir 'unins000.exe')) 'Deinstaller vorhanden (daran erkennt Clippy die Installation)'
Pruefe (Test-Path $desktop) 'Desktop-Symbol'
Pruefe (Test-Path $startmenu) 'Startmenü-Eintrag'
$uninstallKey = Get-ChildItem 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall' -ErrorAction SilentlyContinue |
    Where-Object { $_.PSChildName -like '*7CFDA170-CA07-4BE1-9736-51909BF275F5*' }
Pruefe ($null -ne $uninstallKey) 'Eintrag unter "Apps & Features"'
if ($uninstallKey) { Notiz ("       Version dort: " + (Get-ItemProperty $uninstallKey.PSPath).DisplayVersion) }

# Einblendung und eingebaute Aufnahme einschalten: Beide Programme laufen dann beim Update und beim Deinstallieren im Hintergrund
New-Item -ItemType Directory -Force (Join-Path $env:APPDATA 'ClipManager') | Out-Null
Set-Content (Join-Path $env:APPDATA 'ClipManager\einblendung.txt') "an=1`nautostart=1`naufnahme=1" -Encoding utf8NoBOM
@{ video = @{ source = 'monitor'; fpsNum = 30; outputHeight = 480 }; encoder = @{ id = 'obs_x264'; settings = @{ rate_control = 'CBR'; bitrate = 1500; preset = 'veryfast' } }
   audio = @{ tracks = @(@{ name = 'Alles'; bitrate = 128 }) }; sources = @(); clip = @{ seconds = 10; folder = (Join-Path $env:TEMP 'test-clips') } } |
    ConvertTo-Json -Depth 9 | Set-Content (Join-Path $env:APPDATA 'ClipManager\aufnahme.json') -Encoding utf8NoBOM
$stand = Join-Path $env:APPDATA 'ClipManager\aufnahme-stand.txt'
function NimmtAuf([int] $sekunden) {
    for ($i = 0; $i -lt $sekunden; $i++) {
        $p = Get-Process ClippyRekorder -ErrorAction SilentlyContinue
        if ($p -and (Test-Path $stand) -and (Get-Content $stand -Raw) -match "recorder=capturing[\s\S]*pid=$($p.Id)\b") { return $p }
        Start-Sleep 1
    }
}
Start-Process $mini
$rekVorher = NimmtAuf 40
Pruefe ($null -ne $rekVorher) 'Eingebaute Aufnahme läuft'
$vorher = Get-Process ClippyMini -ErrorAction SilentlyContinue
Pruefe ($null -ne $vorher) 'Mini-Programm läuft'

# 2) Update wie der Update-Knopf: Desktop-Symbol vorher löschen, es darf nicht wiederkommen
Remove-Item $desktop -ErrorAction SilentlyContinue
Get-Process ClipManager -ErrorAction SilentlyContinue | Stop-Process -Force
# Ein fremdes Programm hat noch eine DLL aus unserem Ordner geladen, wie ein Spiel oder das Snipping Tool nach der Aufnahme
$haken = Get-ChildItem (Join-Path $appDir 'rekorder') -Recurse -Filter 'graphics-hook64.dll' | Select-Object -First 1
$fremdCode = "Add-Type -Namespace C -Name L -MemberDefinition '[DllImport(""kernel32"", CharSet = CharSet.Unicode)] public static extern System.IntPtr LoadLibraryW(string p);'; " +
    "[C.L]::LoadLibraryW('$($haken.FullName)') | Out-Null; Start-Sleep 600"
$fremd = Start-Process pwsh -PassThru -WindowStyle Hidden -ArgumentList '-NoProfile', '-EncodedCommand', ([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($fremdCode)))
function DllDrin { $fremd.Refresh(); @($fremd.Modules | Where-Object { $_.ModuleName -like 'graphics-hook64*' }).Count -gt 0 }
for ($i = 0; $i -lt 20 -and -not (DllDrin); $i++) { Start-Sleep 1 }
Pruefe (DllDrin) 'Fremdes Programm benutzt eine DLL aus dem Clippy-Ordner'
$upd = Start-Process $Setup -ArgumentList '/SILENT /SUPPRESSMSGBOXES /NORESTART /NOCANCEL /UPDATE' -PassThru
Start-Sleep 3; Foto '8-update-fortschritt'
$upd.WaitForExit(180000) | Out-Null
Pruefe ($upd.ExitCode -eq 0) "Update-Modus beendet (Code $($upd.ExitCode))"
Pruefe (-not $fremd.HasExited) 'Fremdes Programm läuft nach dem Update weiter'
Pruefe (Test-Path $haken.FullName) 'Benutzte DLL wurde erneuert'
Pruefe (@(Get-ChildItem $haken.DirectoryName -Filter '*.clippy-alt*').Count -eq 1) 'Alte DLL liegt umbenannt daneben'
$fremd | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep 8
$laeuft = Get-Process ClipManager -ErrorAction SilentlyContinue
Pruefe ($null -ne $laeuft) 'Clippy startet nach dem Update von selbst'
Foto '9-clippy-nach-update'
$nachher = Get-Process ClippyMini -ErrorAction SilentlyContinue
Pruefe ($null -ne $nachher -and $nachher.Id -ne $vorher.Id) 'Mini-Programm wurde fürs Update beendet und läuft wieder'
$rekNachher = NimmtAuf 40
Pruefe ($null -ne $rekNachher -and $rekNachher.Id -ne $rekVorher.Id) 'Aufnahme wurde fürs Update beendet und nimmt wieder auf'
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
Pruefe ((Get-ItemProperty $run).'Clippy Einblendung' -like '*ClippyMini.exe*') 'Mini-Programm startet mit Windows'
$laeuft | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep 2
Pruefe (-not (Test-Path $desktop)) 'Gelöschtes Desktop-Symbol bleibt nach Update weg'
Pruefe (Test-Path $startmenu) 'Startmenü-Eintrag bleibt nach Update'

# 3) Deinstallieren: Nachfrage, dann Frage nach den eigenen Daten (Standard: behalten)
$dataDir = Join-Path $env:APPDATA 'ClipManager'
New-Item -ItemType Directory -Force $dataDir | Out-Null
Set-Content (Join-Path $dataDir 'test.txt') 'bleibt' -Encoding utf8
$un = Start-Process (Join-Path $appDir 'unins000.exe') -PassThru
Start-Sleep 4; Foto '10-deinstallieren'
Taste '' 'y'                     # Ja, entfernen (Standard-Knopf ist dort Nein)
Start-Sleep 4; Foto '11-daten-frage'
Taste '' '{ENTER}'               # Nein, behalten (Standard)
for ($i = 0; $i -lt 30 -and (Test-Path $exe); $i++) { Start-Sleep 1 }
Start-Sleep 2; Foto '12-entfernt'
Taste '' '{ENTER}'
Start-Sleep 3
Pruefe (-not (Test-Path $exe)) 'Programm entfernt'
Pruefe (-not (Test-Path $mini)) 'Mini-Programm entfernt'
Pruefe (-not (Test-Path (Split-Path $rekorder))) 'Eingebaute Aufnahme entfernt'
Pruefe ($null -eq (Get-Process ClippyRekorder -ErrorAction SilentlyContinue)) 'Aufnahme läuft nicht mehr'
Pruefe ($null -eq (Get-ItemProperty $run).'Clippy Einblendung') 'Autostart-Eintrag entfernt'
Pruefe (-not (Test-Path $startmenu)) 'Startmenü-Eintrag entfernt'
Pruefe (Test-Path (Join-Path $dataDir 'test.txt')) 'Eigene Daten bei "Nein" behalten'

Aufraeumen
Notiz "Fehler: $fehler"

# Bildschirmfotos zusätzlich klein als JPEG ins Log (Base64), damit man sie ohne Artifact-Download ansehen kann
Write-Host "::group::Bildschirmfotos (Base64)"
$jpeg = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq 'image/jpeg' }
$par = New-Object System.Drawing.Imaging.EncoderParameters 1
$par.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality), 80L
foreach ($f in Get-ChildItem $Out -Filter *.png | Sort-Object { [int]($_.BaseName -split '-')[0] }) {
    $img = [System.Drawing.Image]::FromFile($f.FullName)
    $ms = New-Object System.IO.MemoryStream
    $img.Save($ms, $jpeg, $par); $img.Dispose()
    Write-Host "BILD $($f.BaseName) $([Convert]::ToBase64String($ms.ToArray()))"
}
Write-Host "::endgroup::"
exit $fehler
