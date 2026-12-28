# Testet unter echtem Windows, dass die Kopie der Aufnahme mit Adminrechten nach einem Update die neue Fassung selbst übernimmt, aber nur,
# wenn GitHub sie bescheinigt hat. Braucht deshalb einen Build aus build.yml. Aufruf: pwsh src/ClippyRekorder/erneuern-testen.ps1 -Programm publish
param([Parameter(Mandatory)] [string] $Programm)
$ErrorActionPreference = 'Stop'
$Programm = (Resolve-Path $Programm).Path
$quelle = "$Programm/rekorder"
$kopie = "$env:ProgramFiles/Clippy Aufnahme"
$daten = "$env:APPDATA/ClipManager"
$lokal = "$env:LOCALAPPDATA/ClipManager"
$fehler = 0

function Pruefe([bool] $ok, [string] $was) { Write-Host "$($ok ? 'OK    ' : 'FEHLER') $was"; if (-not $ok) { $script:fehler++ } }
function Warte([scriptblock] $bis, [int] $sekunden) {
    for ($i = 0; $i -lt $sekunden * 4; $i++) { if (& $bis) { return $true }; Start-Sleep -Milliseconds 250 }
    return $false
}
function Rekorder { Get-Process ClippyRekorder -ErrorAction SilentlyContinue | Select-Object -First 1 }
# Beim Tauschen ist der Stand kurz weg, das ist gewollt (siehe Renewal.Swap)
function Lesen([string] $datei) { "$(Get-Content $datei -Raw -ErrorAction SilentlyContinue)".Trim() }
function Laeuft([string] $ordner) { (Rekorder) -and (Rekorder).Path -like "$($ordner.Replace('/', '\'))\*" -and (Get-Content "$daten/aufnahme-stand.txt" -Raw -ErrorAction SilentlyContinue) -match "pid=$((Rekorder).Id)\b" }
function Beenden {
    [void] (Start-Process "$Programm/ClippyMini.exe" -ArgumentList '--beenden' -PassThru -Wait)
    [void] (Warte { -not (Rekorder) } 30)
}
# So sieht die Kopie nach einem Update aus: ein älterer Stand
function Veralten {
    Set-Content "$kopie/stand.txt" 'alt'
    (Get-Content "$kopie/dateien.txt" -Raw) -replace '^build=\d+', 'build=1' | Set-Content "$kopie/dateien.txt" -NoNewline
    Set-Content "$kopie/data/frueher.txt" 'gibt es nicht mehr'
}

Pruefe (Test-Path "$quelle/herkunft.json") 'GitHub hat die Aufnahme bescheinigt'
New-Item -ItemType Directory -Force $daten, "$env:TEMP/clips" | Out-Null
@{ video = @{ source = 'monitor'; fpsNum = 30; outputHeight = 480 }; encoder = @{ id = 'obs_x264' }; clip = @{ seconds = 8; folder = "$env:TEMP/clips" } } |
    ConvertTo-Json -Depth 9 | Set-Content "$daten/aufnahme.json" -Encoding utf8NoBOM
Set-Content "$daten/einblendung.txt" "an=1`naufnahme=1`naufnahmeadmin=1" -Encoding utf8NoBOM
$ich = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$p = Start-Process "$Programm/ClipManager.exe" -ArgumentList "--aufnahme-admin an $ich" -PassThru -Wait
Pruefe ($p.ExitCode -eq 0) 'Adminrechte eingerichtet'

# 1) Update: übernimmt sie von selbst
Veralten
Start-Process "$Programm/ClippyMini.exe"
Pruefe (Warte { (Lesen "$kopie/stand.txt") -eq (Lesen "$quelle/stand.txt") } 60) 'Neue Fassung ohne Nachfrage übernommen'
Pruefe (Warte { Laeuft $kopie } 45) "Danach läuft die Kopie mit Adminrechten: $((Rekorder).Path)"
Pruefe (-not (Test-Path "$kopie/data/frueher.txt")) 'Was es nicht mehr gibt, ist weg'
$anders = @(Get-ChildItem $quelle -Recurse -File | Where-Object { $z = Join-Path $kopie ([IO.Path]::GetRelativePath($quelle, $_.FullName)); -not (Test-Path $z) -or (Get-FileHash $z).Hash -ne (Get-FileHash $_.FullName).Hash })
Pruefe ($anders.Count -eq 0) "Alle Dateien sind gleich $($anders.Name -join ', ')"
$rechte = (Get-Acl "$kopie/ClippyRekorder.exe").Access | Where-Object { $_.IdentityReference -match 'Users|Benutzer|Everyone|Jeder' -and $_.FileSystemRights -match 'Write|Modify|FullControl' }
Pruefe (-not $rechte) 'Normale Programme dürfen die Kopie nicht ändern'
Beenden

# 2) Jemand hat an Clippys Ordner gedreht: Das darf nie mit Adminrechten laufen
Veralten
Add-Content "$quelle/LIESMICH.txt" 'verändert'
Start-Process "$Programm/ClippyMini.exe"
Pruefe (Warte { Laeuft $quelle } 60) "Verändert: die normale Aufnahme läuft, ohne Adminrechte ($((Rekorder).Path))"
Pruefe ((Lesen "$kopie/stand.txt") -eq 'alt' -and -not (Test-Path "$kopie/neu")) 'Und in der Kopie ist nichts davon gelandet'
Beenden

Get-ChildItem "$lokal/aufnahme" -Filter 'protokoll*.txt' | ForEach-Object { Write-Host "--- $($_.Name)"; Get-Content $_.FullName | Where-Object { $_ -notmatch '\[OBS\]|^\t' } }
if (Test-Path "$lokal/mini-log.txt") { Write-Host '--- mini-log.txt'; Get-Content "$lokal/mini-log.txt" }
if (Test-Path "$lokal/log.txt") { Write-Host '--- log.txt'; Get-Content "$lokal/log.txt" }
if ($fehler) { throw "$fehler Prüfungen fehlgeschlagen" }
