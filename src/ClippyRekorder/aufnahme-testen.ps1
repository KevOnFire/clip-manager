# Testet die eingebaute Aufnahme im GitHub-Workflow unter echtem Windows, zusammen mit dem Tray-Programm:
# startet mit, erkennt ein "Steam-Spiel", F9 speichert, Benennung, Filter, Pegel, Mikro-Meldung, Neustart nach Absturz, sauberes Beenden,
# kein Kontakt ins Internet, Verbrauch im Leerlauf und beim Aufnehmen (auf Wunsch neben dem normalen OBS).
# ffplay spielt das Spiel. Eine Grafikkarte oder Tongeräte gibt es hier nicht, das kann nur ein echter PC zeigen.
# Aufruf: pwsh src/ClippyRekorder/aufnahme-testen.ps1 -Programm publish -Out aufnahme-test [-Obs <Ordner mit entpacktem OBS>]
param(
    [Parameter(Mandatory)] [string] $Programm,
    [Parameter(Mandatory)] [string] $Out,
    [string] $Obs = ''
)

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$Programm = (Resolve-Path $Programm).Path
$ff = "$Programm/ffmpeg"
$daten = "$env:APPDATA/ClipManager"
$protokoll = "$env:LOCALAPPDATA/ClipManager/aufnahme/protokoll.txt"
$stand = "$daten/aufnahme-stand.txt"
$clips = "$Out/Clips Größe"
$testbild = '-an -f lavfi -i testsrc2=size=1280x720:rate=60'
$fehler = 0
# Erst einmal wie ein Windows 11 ohne gelben Rahmen, siehe Border.cs
$env:CLIPPY_TEST_RAHMEN = '0'

function Notiz([string] $text) { Write-Host $text; Add-Content -Path "$Out/ergebnis.txt" -Value $text -Encoding utf8 }
function Pruefe([bool] $ok, [string] $was) {
    if ($ok) { Notiz "OK     $was" } else { Notiz "FEHLER $was"; $script:fehler++ }
}
function Foto([string] $name) { & "$ff/ffmpeg.exe" -v error -y -f gdigrab -i desktop -frames:v 1 "$Out/$name.png" }
function Warte([scriptblock] $bis, [int] $sekunden) {
    for ($i = 0; $i -lt $sekunden * 4; $i++) { if (& $bis) { return $true }; Start-Sleep -Milliseconds 250 }
    return $false
}
function Stand([string] $was) {
    try { foreach ($z in Get-Content $stand -Encoding utf8) { if ($z.StartsWith("$was=")) { return $z.Substring($was.Length + 1) } } } catch { }
    return ''
}
# Bricht der Test ab oder schlägt etwas fehl, steht der Grund gleich im Protokoll des Workflows
function Ursache {
    Get-ChildItem (Split-Path $protokoll) -Filter 'protokoll*.txt' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 2 |
        ForEach-Object { Write-Host "--- $($_.Name)"; Get-Content $_.FullName -Tail 120 | Write-Host }
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'Application Error', 'Windows Error Reporting' } -MaxEvents 6 -ErrorAction SilentlyContinue |
        ForEach-Object { Write-Host "--- $($_.TimeCreated) $($_.Message)" }
}
trap { Ursache; break }
function Rekorder { Get-Process ClippyRekorder -ErrorAction SilentlyContinue | Select-Object -First 1 }

Add-Type -Namespace Test -Name Fenster -MemberDefinition @'
[DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, System.UIntPtr extra);
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr window);
[DllImport("user32.dll")] public static extern System.IntPtr GetForegroundWindow();
[DllImport("ntdll.dll")] public static extern int NtSuspendProcess(System.IntPtr process);
'@
function Taste([byte] $taste) {
    [Test.Fenster]::keybd_event($taste, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 200
    [Test.Fenster]::keybd_event($taste, 0, 2, [UIntPtr]::Zero)
}
# Windows lässt nur nach einem Tastendruck ein anderes Fenster nach vorne. Ein echtes Spiel ist beim Spielen immer vorne.
function NachVorne($p) {
    [void] (Warte { $p.Refresh(); $p.MainWindowHandle -ne 0 } 10)
    [Test.Fenster]::keybd_event(0x12, 0, 0, [UIntPtr]::Zero)
    [void] [Test.Fenster]::SetForegroundWindow($p.MainWindowHandle)
    [Test.Fenster]::keybd_event(0x12, 0, 2, [UIntPtr]::Zero)
    Start-Sleep 1
    if ([Test.Fenster]::GetForegroundWindow() -ne $p.MainWindowHandle) { Notiz '       Achtung: Fenster ist nicht vorne' }
}

# Befehl über die Pipe, wie Clippy es macht. Ergebnis ist die Antwort.
$leitung = "ClippyRekorder-$((Get-Process -Id $PID).SessionId)-$([Security.Principal.WindowsIdentity]::GetCurrent().User.Value)"
function Frage([hashtable] $befehl) {
    $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $leitung, 'InOut')
    try {
        $pipe.Connect(5000)
        $w = [IO.StreamWriter]::new($pipe); $w.AutoFlush = $true
        $r = [IO.StreamReader]::new($pipe)
        $befehl.n = 1
        $w.WriteLine(($befehl | ConvertTo-Json -Compress -Depth 9))
        return $r.ReadLine() | ConvertFrom-Json
    } finally { $pipe.Dispose() }
}

function Einstellungen([string] $quelle, [int] $sekunden = 10, [double] $limiter = -6, [int] $bps = 60, [int] $hoehe = 0, [bool] $spielton = $true, [bool] $nurspiel = $false) {
    New-Item -ItemType Directory -Force $daten, $clips | Out-Null
    $e = @{
        video = @{ source = $quelle; fpsNum = $bps; outputHeight = $hoehe }
        encoder = @{ id = 'obs_x264'; settings = @{ rate_control = 'CBR'; bitrate = 6000; preset = 'veryfast' } }
        audio = @{ tracks = @(@{ name = 'Alles'; bitrate = 160 }, @{ name = 'Spiel'; bitrate = 160 }, @{ name = 'Mikro'; bitrate = 160 }, @{ name = 'Discord'; bitrate = 160 }) }
        sources = @(
            @{ key = 'spiel'; name = 'Spiel'; obsId = ''; mixers = 3 }
            @{ key = 'mikro'; name = 'Mikro'; obsId = 'wasapi_input_capture'; settings = @{ device_id = 'default' }; mixers = 5
               filters = @(
                 @{ name = 'Rauschen'; id = 'noise_suppress_filter_v2'; settings = @{ method = 'rnnoise' } }
                 @{ name = 'Limiter'; id = 'limiter_filter'; settings = @{ threshold = $limiter } }) }
            @{ key = 'discord'; name = 'Discord'; obsId = 'wasapi_process_output_capture'; settings = @{ window = 'Discord:Chrome_WidgetWin_1:Discord.exe'; priority = 2 }; mixers = 9 })
        clip = @{ seconds = $sekunden; folder = $clips; nameByGame = $true }
        hotkeys = @{ clip = @{ key = 'OBS_KEY_F9' } }
        onlyWithGame = $nurspiel
    }
    if (-not $spielton) { $e.sources = @($e.sources | Where-Object { $_.key -ne 'spiel' }) }
    $e | ConvertTo-Json -Depth 9 | Set-Content "$daten/aufnahme.json" -Encoding utf8NoBOM
}

function PruefeClip($clip, [string] $was, [double] $sekunden) {
    $info = & "$ff/ffprobe.exe" -v error -show_streams -show_format -of json $clip.FullName | ConvertFrom-Json
    $namen = @(($info.streams | Where-Object codec_type -eq audio).tags.handler_name) -join ','
    $bild = $info.streams | Where-Object codec_type -eq video
    $dauer = [double]$info.format.duration
    $hell = & "$ff/ffmpeg.exe" -v error -i $clip.FullName -vf 'fps=2,signalstats,metadata=print:key=lavfi.signalstats.YAVG:file=-' -f null - | Select-String 'YAVG=([\d.]+)' | ForEach-Object { [double]$_.Matches[0].Groups[1].Value }
    Notiz "       $($clip.Name): $dauer s, $($bild.width)x$($bild.height) $($bild.avg_frame_rate), Helligkeit $(($hell | Measure-Object -Minimum).Minimum) bis $(($hell | Measure-Object -Maximum).Maximum), Spuren: $namen"
    Pruefe ($dauer -ge $sekunden - 0.5 -and $dauer -le $sekunden + 1.6) "${was}: $sekunden s eingestellt, $dauer s bekommen"
    Pruefe ($hell.Count -gt 0 -and ($hell | Measure-Object -Minimum).Minimum -gt 30) "${was}: Bild ist nie schwarz"
    Pruefe (@($info.streams | Where-Object codec_type -eq audio).Count -eq 4) "${was}: vier Tonspuren"
}

function Verbrauch([string[]] $namen, [int] $sekunden) {
    $vorher = (Get-Process $namen -ErrorAction SilentlyContinue | Measure-Object { $_.TotalProcessorTime.TotalMilliseconds } -Sum).Sum
    Start-Sleep $sekunden
    $p = Get-Process $namen -ErrorAction SilentlyContinue
    $nachher = ($p | Measure-Object { $_.TotalProcessorTime.TotalMilliseconds } -Sum).Sum
    return [pscustomobject]@{
        Cpu = [math]::Round(($nachher - $vorher) / $sekunden / 10 / $env:NUMBER_OF_PROCESSORS, 2)
        Ram = [math]::Round(($p | Measure-Object PrivateMemorySize64 -Sum).Sum / 1MB)
    }
}

# ---------- Aufbau ----------
$steam = "$Out/Steam/steamapps"
New-Item -ItemType Directory -Force "$steam/common", $daten | Out-Null
Copy-Item $ff "$steam/common/testspiel_ordner" -Recurse
Rename-Item "$steam/common/testspiel_ordner/ffplay.exe" spiel.exe
Copy-Item $ff "$Out/browser" -Recurse
Rename-Item "$Out/browser/ffplay.exe" firefox.exe
'"AppState" { "appid" "1" "name" "Mein Testspiel: Teil 2™" "installdir" "testspiel_ordner" }' | Set-Content "$steam/appmanifest_1.acf"
Set-Content "$daten/einblendung.txt" "an=1`naufnahme=1`nclipton=C:\Windows\Media\chimes.wav`ncliptonlaut=40" -Encoding utf8NoBOM
Clear-DnsClientCache

# ---------- 1) Nur Spiel ----------
Einstellungen 'game'
$mini = Start-Process "$Programm/ClippyMini.exe" -PassThru
Pruefe (Warte { (Stand 'recorder') -eq 'idle' } 30) "Tray-Programm startet die Aufnahme, sie wartet auf ein Spiel (Stand: $(Stand 'recorder') $(Stand 'error'))"
Foto '1-tray'
$ruhe = Verbrauch 'ClippyRekorder', 'ClippyMini' 15
Notiz "       Leerlauf ohne Spiel: $($ruhe.Cpu) % Prozessor, $($ruhe.Ram) MB"

$browser = Start-Process "$Out/browser/firefox.exe" -PassThru -ArgumentList "-fs $testbild"
Start-Sleep 3; NachVorne $browser; Start-Sleep 4
$browser.Kill()
Pruefe ((Get-Content $protokoll -Raw) -notmatch 'Spiel erkannt') 'Browser im Vollbild gilt nicht als Spiel'

$spiel = Start-Process "$steam/common/testspiel_ordner/spiel.exe" -PassThru -ArgumentList "-x 1280 -y 720 $testbild"
Start-Sleep 2; NachVorne $spiel
Pruefe (Warte { (Stand 'recorder') -eq 'capturing' } 25) "Spiel aus Steam im normalen Fenster erkannt: $(Stand 'game')"
Pruefe ((Stand 'game') -eq 'Mein Testspiel Teil 2') 'Name kommt aus Steam'
Start-Sleep 13
$aufnahme = Verbrauch 'ClippyRekorder', 'ClippyMini' 10
Notiz "       Aufnahme (Prozessor rechnet das Video, keine Grafikkarte da): $($aufnahme.Cpu) % Prozessor, $($aufnahme.Ram) MB"
Taste 0x78 # F9
Start-Sleep -Milliseconds 1200; Foto '2-einblendung'
Pruefe (Warte { (Stand 'clip') -ne '' } 15) 'F9 speichert einen Clip'
Start-Sleep 1
$datei = @(Get-ChildItem $clips -Filter *.mp4)
Pruefe ($datei.Count -eq 1 -and $datei[0].Name -match '^Mein Testspiel Teil 2 \d{4}-\d\d-\d\d \d\d-\d\d-\d\d\.mp4$') "Clip heißt nach dem Spiel: $($datei.Name -join ', ')"
if ($datei) { PruefeClip $datei[0] 'Spiel' 10 }
Pruefe ((Stand 'mic') -eq 'silent') "Mikro ohne Ton wird bemerkt (Stand: $(Stand 'mic'))"

# ---------- 2) Bedienen wie Clippy ----------
$z = (Frage @{ cmd = 'state' }).data
Notiz "       Stand: $($z | ConvertTo-Json -Compress)"
Pruefe ($z.recording -and $z.encoder) 'Pipe antwortet'
$pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $leitung, 'InOut'); $pipe.Connect(5000)
$besitzer = [IO.Pipes.PipesAclExtensions]::GetAccessControl($pipe).GetOwner([Security.Principal.SecurityIdentifier]).Value; $pipe.Dispose()
Pruefe ($besitzer -eq [Security.Principal.WindowsIdentity]::GetCurrent().User.Value) 'Pipe gehört dem Benutzer selbst'
$k = (Frage @{ cmd = 'catalog' }).data
Notiz "       Filter: $($k.filters.name -join ', ')"
Notiz "       Encoder: $($k.encoders.name -join ', ')"
foreach ($id in 'limiter_filter', 'compressor_filter', 'noise_suppress_filter_v2', 'noise_gate_filter', 'expander_filter', 'gain_filter', 'basic_eq_filter', 'vst_filter') {
    Pruefe ($k.filters.id -contains $id) "Filter $id ist da"
    $seite = Frage @{ cmd = 'page'; kind = 'filter'; id = $id; settings = @{} }
    Pruefe ($seite.ok -and $seite.data.properties.Count -gt 0) "Seite für $id hat $($seite.data.properties.Count) Einstellungen"
}
foreach ($id in 'obs_x264', 'wasapi_input_capture') {
    $seite = Frage @{ cmd = 'page'; kind = ($id -eq 'obs_x264' ? 'encoder' : 'input'); id = $id; settings = @{} }
    $seite.data | ConvertTo-Json -Depth 9 | Set-Content "$Out/seite-$id.json" -Encoding utf8
    Pruefe ($seite.ok -and $seite.data.properties.Count -gt 0) "Seite für $id"
}
$starts = [regex]::Matches((Get-Content $protokoll -Raw), 'Puffer läuft').Count
Einstellungen 'game' 10 -20
Pruefe (Frage @{ cmd = 'reload' }).ok 'Neue Einstellungen angekommen'
Start-Sleep 2
Pruefe ([regex]::Matches((Get-Content $protokoll -Raw), 'Puffer läuft').Count -eq $starts) 'Filter ändern unterbricht den Puffer nicht'
function Pegel {
    $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $leitung, 'InOut'); $pipe.Connect(5000)
    try {
        $w = [IO.StreamWriter]::new($pipe); $w.AutoFlush = $true; $w.WriteLine('{"cmd":"levels","on":true}')
        $r = [IO.StreamReader]::new($pipe)
        1..5 | ForEach-Object { $z = $r.ReadLine() }
        return @(($z | ConvertFrom-Json).levels.PSObject.Properties.Name)
    } finally { $pipe.Dispose() }
}
Pruefe ((Pegel) -contains 'spiel') "Pegel vom Spiel: $((Pegel) -join ', ')"
Einstellungen 'game' 10 -20 -spielton $false
[void] (Frage @{ cmd = 'reload' }); Start-Sleep 1
Pruefe ((Pegel) -notcontains 'spiel') 'Ohne den Ton vom Spiel im Mixer ist er auch nicht dabei'
Einstellungen 'game' 10 -20
[void] (Frage @{ cmd = 'reload' }); Start-Sleep 1
Pruefe ((Pegel) -contains 'spiel') 'Und lässt sich im Lauf wieder dazunehmen'

# ---------- 3) Kein Internet ----------
$p = Rekorder
$netz = @(Get-NetTCPConnection -OwningProcess $p.Id -ErrorAction SilentlyContinue) + @(Get-NetUDPEndpoint -OwningProcess $p.Id -ErrorAction SilentlyContinue)
Pruefe ($netz.Count -eq 0) "Aufnahme hat keine Netzwerk-Verbindung ($($netz.Count))"
$namen = @(Get-DnsClientCache -ErrorAction SilentlyContinue | Where-Object Entry -Match 'obsproject|bobkabo|twitch|streamelements')
Pruefe ($namen.Count -eq 0) "Niemand hat nach obsproject.com gefragt $($namen.Entry -join ', ')"

# ---------- 4) Spiel zu, danach noch clippen ----------
$spiel.Kill(); Start-Sleep 3
Taste 0x78
[void] (Warte { @(Get-ChildItem $clips -Filter 'Mein Testspiel*.mp4').Count -eq 2 } 15)
Pruefe (@(Get-ChildItem $clips -Filter 'Mein Testspiel*.mp4').Count -eq 2) 'Clip direkt nach dem Beenden des Spiels geht noch'
Pruefe (Warte { (Stand 'recorder') -eq 'idle' } 25) 'Danach ruht die Aufnahme wieder'

# ---------- 5) Absturz ----------
$alt = (Rekorder).Id
Stop-Process -Id $alt -Force
Pruefe (Warte { (Rekorder) -and (Rekorder).Id -ne $alt -and (Stand 'recorder') -eq 'idle' -and (Stand 'pid') -eq (Rekorder).Id } 40) 'Nach einem Absturz startet die Aufnahme von selbst neu'
[void] (Frage @{ cmd = 'pause'; on = $true }); Start-Sleep 1
$alt = (Rekorder).Id
[void] [Test.Fenster]::NtSuspendProcess((Rekorder).Handle)
$haengt = [Diagnostics.Stopwatch]::StartNew()
Pruefe (Warte { (Rekorder) -and (Rekorder).Id -ne $alt -and (Stand 'pid') -eq (Rekorder).Id } 170) "Hängt die Aufnahme, startet sie neu (nach $([int]$haengt.Elapsed.TotalSeconds) s)"
Pruefe (Warte { (Stand 'recorder') -eq 'paused' } 15) 'Und die Pause bleibt dabei'
# Beides ganz zu und neu gestartet, wie nach einem Neustart vom PC oder einem Update
function NeuStarten {
    [void] (Start-Process "$Programm/ClippyMini.exe" -ArgumentList '--beenden' -PassThru -Wait)
    [void] (Start-Process "$Programm/rekorder/ClippyRekorder.exe" -ArgumentList '--beenden' -PassThru -Wait)
    $script:mini = Start-Process "$Programm/ClippyMini.exe" -PassThru
    return Warte { (Rekorder) -and (Stand 'pid') -eq (Rekorder).Id -and (Stand 'recorder') -in 'paused', 'idle', 'capturing' } 40
}
Pruefe ((NeuStarten) -and (Stand 'recorder') -eq 'paused') "Nach einem Neustart ist immer noch Pause (Stand: $(Stand 'recorder'))"
[void] (Frage @{ cmd = 'pause'; on = $false })
Pruefe (Warte { (Stand 'recorder') -eq 'idle' } 15) 'Weiter geht auch dann'
Pruefe ((NeuStarten) -and (Stand 'recorder') -eq 'idle') "Und nach dem nächsten Neustart ist keine Pause mehr (Stand: $(Stand 'recorder'))"

# ---------- 5b) Spielaufnahme kommt nicht an das Spiel ----------
# Mit SDLs Software-Ausgabe zeichnet ffplay ohne Direct3D. Für die Spielaufnahme sieht das aus wie ein Spiel mit Adminrechten: Sie bekommt nie ein Bild
$env:SDL_RENDER_DRIVER = 'software'
$spiel = Start-Process "$steam/common/testspiel_ordner/spiel.exe" -PassThru -ArgumentList "-x 1280 -y 720 $testbild"
$env:SDL_RENDER_DRIVER = $null
Start-Sleep 2; NachVorne $spiel
Pruefe (Warte { (Stand 'recorder') -eq 'capturing' } 40) 'Ohne Bild von der Spielaufnahme wird das Fenster des Spiels aufgenommen'
Pruefe ((Get-Content $protokoll -Raw) -match 'stattdessen kommt sein Fenster') 'Und das steht im Protokoll'
Start-Sleep 13
$vorher = @(Get-ChildItem $clips -Filter 'Mein Testspiel*.mp4').Count
[void] (Frage @{ cmd = 'clip' })
Pruefe (Warte { @(Get-ChildItem $clips -Filter 'Mein Testspiel*.mp4').Count -gt $vorher } 15) 'Clip davon gespeichert'
Start-Sleep 1
$datei = Get-ChildItem $clips -Filter 'Mein Testspiel*.mp4' | Sort-Object LastWriteTime | Select-Object -Last 1
if ($datei) { PruefeClip $datei 'Fenster des Spiels' 10; Remove-Item $datei }
$spiel.Kill()
# Windows 10 kann den gelben Rahmen um das Fenster nicht abschalten. Dort kommt ein Spiel im Vollbild vom Monitor (hier nur nachgestellt)
$env:CLIPPY_TEST_RAHMEN = '1'
[void] (NeuStarten)
$env:SDL_RENDER_DRIVER = 'software'
$spiel = Start-Process "$steam/common/testspiel_ordner/spiel.exe" -PassThru -ArgumentList "-fs $testbild"
$env:SDL_RENDER_DRIVER = $null
Start-Sleep 2; NachVorne $spiel
Pruefe (Warte { (Stand 'recorder') -eq 'capturing' } 40) 'Mit gelbem Rahmen: Spiel im Vollbild wird aufgenommen'
$text = Get-Content $protokoll -Raw
Pruefe ($text -match 'Das Bild vom Spiel kommt vom Monitor' -and $text -notmatch 'Spiel \(Fenster\)') 'Und zwar vom Monitor, ohne Windows Graphics Capture'
Start-Sleep 13
$vorher = @(Get-ChildItem $clips -Filter 'Mein Testspiel*.mp4').Count
[void] (Frage @{ cmd = 'clip' })
Pruefe (Warte { @(Get-ChildItem $clips -Filter 'Mein Testspiel*.mp4').Count -gt $vorher } 15) 'Clip davon gespeichert'
Start-Sleep 1
$datei = Get-ChildItem $clips -Filter 'Mein Testspiel*.mp4' | Sort-Object LastWriteTime | Select-Object -Last 1
if ($datei) { PruefeClip $datei 'Spiel vom Monitor' 10; Remove-Item $datei }
$spiel.Kill()
Start-Sleep 5
# Im Fenster nur der Ausschnitt mit dem Spiel: Das ist hier ganz rot, der Desktop drumherum nicht
$env:SDL_RENDER_DRIVER = 'software'
$spiel = Start-Process "$steam/common/testspiel_ordner/spiel.exe" -PassThru -ArgumentList '-x 640 -y 360 -left 200 -top 150 -an -f lavfi -i color=red:size=640x360:rate=30'
$env:SDL_RENDER_DRIVER = $null
Start-Sleep 2; NachVorne $spiel
Pruefe (Warte { (Stand 'recorder') -eq 'capturing' } 40) 'Mit gelbem Rahmen: Spiel im Fenster wird aufgenommen'
Start-Sleep 13
$vorher = @(Get-ChildItem $clips -Filter 'Mein Testspiel*.mp4').Count
[void] (Frage @{ cmd = 'clip' })
Pruefe (Warte { @(Get-ChildItem $clips -Filter 'Mein Testspiel*.mp4').Count -gt $vorher } 15) 'Clip davon gespeichert'
Start-Sleep 1
$datei = Get-ChildItem $clips -Filter 'Mein Testspiel*.mp4' | Sort-Object LastWriteTime | Select-Object -Last 1
if ($datei) {
    $rot = & "$ff/ffmpeg.exe" -v error -i $datei.FullName -vf 'fps=1,signalstats,metadata=print:key=lavfi.signalstats.VAVG:file=-' -f null - | Select-String 'VAVG=([\d.]+)' | ForEach-Object { [double]$_.Matches[0].Groups[1].Value }
    Pruefe ($rot.Count -gt 0 -and ($rot | Measure-Object -Minimum).Minimum -gt 200) "Und nur das Spiel, nicht der Desktop drumherum (Rot $(($rot | Measure-Object -Minimum).Minimum))"
    Remove-Item $datei
}
Pruefe ((Get-Content $protokoll -Raw) -notmatch 'Spiel \(Fenster\)') 'Auch das ohne Windows Graphics Capture'
$spiel.Kill()
# Beim Starten ist ein Spiel oft erst einmal schwarz (Kev 30.12.): Auch dann nie eine Aufnahme mit gelbem Rahmen
Einstellungen 'monitor' 8 -6 30 480
[void] (Frage @{ cmd = 'reload' })
Pruefe (Warte { (Stand 'recorder') -eq 'capturing' } 20) 'Mit gelbem Rahmen: Ganzer Bildschirm nimmt auf'
Start-Sleep 5
$schwarz = Start-Process "$Out/browser/firefox.exe" -PassThru -ArgumentList '-fs -an -f lavfi -i color=black:size=1280x720:rate=30'
Start-Sleep 30
$schwarz.Kill()
Pruefe ((Get-Content $protokoll -Raw) -notmatch 'Der Bildschirm ist schwarz') 'Mit gelbem Rahmen: Bei schwarzem Bildschirm wird nicht umgeschaltet'
$env:CLIPPY_TEST_RAHMEN = '0'
[void] (NeuStarten)

# ---------- 6) Ganzer Bildschirm, kleineres Bild ----------
Einstellungen 'monitor' 8 -6 30 480
[void] (Frage @{ cmd = 'reload' })
Pruefe (Warte { (Stand 'recorder') -eq 'capturing' } 20) 'Ganzer Bildschirm nimmt sofort auf'
Start-Sleep 11
[void] (Frage @{ cmd = 'clip' })
Pruefe (Warte { @(Get-ChildItem $clips -Filter 'Replay*.mp4').Count -eq 1 } 15) 'Clip vom Bildschirm gespeichert'
Start-Sleep 1
$datei = @(Get-ChildItem $clips -Filter 'Replay*.mp4')
if ($datei) { PruefeClip $datei[0] 'Bildschirm' 8 }
$spiel = Start-Process "$steam/common/testspiel_ordner/spiel.exe" -PassThru -ArgumentList "-x 640 -y 360 $testbild"
Start-Sleep 2; NachVorne $spiel
Pruefe (Warte { (Stand 'game') -ne '' } 25) "Auch dabei wird das Spiel erkannt: $(Stand 'game')"
Pruefe (Warte { (Get-Content $protokoll -Raw) -match "(?s)Spiel \(Ton\).{0,200}spiel\.exe" } 5) 'Und sein Ton eigens aufgenommen'
$ton = Get-Content $protokoll -Raw
Pruefe ($ton -notmatch "Spiel \(Ton\)'\] update settings:\s+executable: *\r?\n" -and [regex]::Matches($ton, 'initialized \(source: Spiel \(Ton\)\)').Count -le 1) 'Und zwar nur einmal'
Pruefe ((Get-Content $protokoll -Raw) -notmatch 'title: [^…]') 'Im Protokoll stehen keine Fenstertitel'
Start-Sleep 11
[void] (Frage @{ cmd = 'clip' })
Pruefe (Warte { @(Get-ChildItem $clips -Filter 'Mein Testspiel*.mp4').Count -eq 3 } 15) 'Clip vom Bildschirm mit Spiel gespeichert'
Start-Sleep 1
$datei = Get-ChildItem $clips -Filter 'Mein Testspiel*.mp4' | Sort-Object LastWriteTime | Select-Object -Last 1
if ($datei) { PruefeClip $datei 'Bildschirm mit Spiel' 8 }
$spiel.Kill()
Start-Sleep 2
# Minecraft im Vollbild ist über DXGI schwarz, und über Windows Graphics Capture fehlt dort der Mauszeiger (Kev 01.01.2027).
# Nachgestellt: "javaw.exe" füllt den Bildschirm, ist erst schwarz und dann bunt. Den Mauszeiger selbst zeigt nur ein echter PC
Copy-Item $ff "$Out/java" -Recurse
Rename-Item "$Out/java/ffplay.exe" javaw.exe
$java = Start-Process "$Out/java/javaw.exe" -PassThru -ArgumentList '-fs -an -f lavfi -i "color=black:size=1280x720:rate=60:duration=14[a];testsrc2=size=1280x720:rate=60[b];[a][b]concat"'
Start-Sleep 2; NachVorne $java
Pruefe (Warte { (Get-Content $protokoll -Raw) -match 'Das Bild kommt jetzt direkt vom Spiel' } 20) 'Minecraft im Vollbild: Das Bild kommt direkt vom Spiel'
Start-Sleep 22
$vorher = @(Get-ChildItem $clips -Filter '*.mp4').Count
[void] (Frage @{ cmd = 'clip' })
[void] (Warte { @(Get-ChildItem $clips -Filter '*.mp4').Count -gt $vorher } 15); Start-Sleep 1
$datei = Get-ChildItem $clips -Filter '*.mp4' | Sort-Object LastWriteTime | Select-Object -Last 1
if ($datei) { PruefeClip $datei 'Minecraft im Vollbild' 8; Remove-Item $datei }
Pruefe ((Get-Content $protokoll -Raw) -notmatch 'Versuch mit Windows Graphics Capture') 'Und zwar ohne Windows Graphics Capture'
$java.Kill()
Start-Sleep 3
$schwarz = Start-Process "$Out/browser/firefox.exe" -PassThru -ArgumentList '-fs -an -f lavfi -i color=black:size=1280x720:rate=30'
Pruefe (Warte { (Get-Content $protokoll -Raw) -match 'Der Bildschirm ist schwarz, Versuch mit Windows Graphics Capture' } 45) 'Schwarzer Bildschirm wird bemerkt'
$schwarz.Kill()
Pruefe (Warte { (Get-Content $protokoll -Raw) -match 'Bild vom Bildschirm ist wieder da' } 15) 'Und das Bild kommt wieder'
Pruefe (Warte { (Get-Content $protokoll -Raw) -match 'Der Bildschirm kommt wieder über DXGI' } 40) 'Danach geht es zurück zu DXGI (sonst bleibt der gelbe Rahmen)'
Start-Sleep 10
$vorher = @(Get-ChildItem $clips -Filter 'Replay*.mp4').Count
[void] (Frage @{ cmd = 'clip' })
[void] (Warte { @(Get-ChildItem $clips -Filter 'Replay*.mp4').Count -gt $vorher } 15); Start-Sleep 1
$datei = Get-ChildItem $clips -Filter 'Replay*.mp4' | Sort-Object LastWriteTime | Select-Object -Last 1
if ($datei) { PruefeClip $datei 'Nach dem Umschalten' 8 }
Einstellungen 'monitor' 8 -6 30 480 -nurspiel $true
[void] (Frage @{ cmd = 'reload' })
Pruefe (Warte { (Stand 'recorder') -eq 'idle' } 30) 'Auf Wunsch ruht auch der Bildschirm, solange kein Spiel läuft'
$vorher = Get-Content "$daten/aufnahme.json" -Raw
$pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $leitung, 'InOut'); $pipe.Connect(5000)
try {
    $w = [IO.StreamWriter]::new($pipe); $w.AutoFlush = $true; $w.WriteLine('{"cmd":"test","on":true}')
    Pruefe (Warte { (Stand 'recorder') -eq 'capturing' } 20) 'Für den Test-Clip nimmt sie kurz auch ohne Spiel auf'
} finally { $pipe.Dispose() }
Pruefe (Warte { (Stand 'recorder') -eq 'idle' } 20) 'Geht Clippy dabei zu, ruht sie gleich wieder'
Pruefe ((Get-Content "$daten/aufnahme.json" -Raw) -eq $vorher) 'Und in den Einstellungen steht davon nichts'
Start-Sleep 5
Notiz "       Stand in Ruhe: $((Frage @{ cmd = 'state' }).data | ConvertTo-Json -Compress)"

# ---------- 7) Neben dem normalen OBS messen ----------
if ($Obs) {
    Einstellungen 'monitor' 30 -6 60 720
    [void] (Frage @{ cmd = 'reload' }); Start-Sleep 12
    $wir = Verbrauch 'ClippyRekorder', 'ClippyMini' 15
    $e = Get-Content "$daten/aufnahme.json" -Raw | ConvertFrom-Json
    $profil = "$Obs/config/obs-studio/basic/profiles/Test"; $szenen = "$Obs/config/obs-studio/basic/scenes"
    New-Item -ItemType Directory -Force $profil, $szenen | Out-Null
    Set-Content "$Obs/portable_mode.txt" ''
    Set-Content "$Obs/config/obs-studio/user.ini" "[General]`nFirstRun=true`nConfirmOnExit=false`n[Basic]`nProfile=Test`nProfileDir=Test`nSceneCollection=Test`nSceneCollectionFile=Test" -Encoding utf8NoBOM
    Set-Content "$Obs/config/obs-studio/global.ini" "[General]`nFirstRun=true`nEnableAutoUpdates=false" -Encoding utf8NoBOM
    $schirm = Get-CimInstance Win32_VideoController | Select-Object -First 1
    $b = $schirm.CurrentHorizontalResolution ?? 1024; $h = $schirm.CurrentVerticalResolution ?? 768
    Set-Content "$profil/basic.ini" "[General]`nName=Test`n[Output]`nMode=Advanced`n[AdvOut]`nRecEncoder=obs_x264`nRecTracks=15`nRecRB=true`nRecRBTime=30`nRecRBSize=512`nRecFormat2=mp4`nRecFilePath=$($clips.Replace('\','/'))`n[Video]`nBaseCX=$b`nBaseCY=$h`nOutputCX=$([int]($b * 720 / $h) -band -bnot 3)`nOutputCY=720`nFPSType=0`nFPSCommon=60" -Encoding utf8NoBOM
    Set-Content "$profil/recordEncoder.json" '{"rate_control":"CBR","bitrate":6000,"preset":"veryfast","keyint_sec":1}' -Encoding utf8NoBOM
    @{ name = 'Test'; current_scene = 'Szene'; current_program_scene = 'Szene'; scene_order = @(@{ name = 'Szene' })
       sources = @(
         @{ id = 'scene'; name = 'Szene'; settings = @{ items = @(@{ name = 'Bild'; id = 1; visible = $true }); id_counter = 1 } }
         @{ id = 'monitor_capture'; name = 'Bild'; settings = @{ monitor_id = ''; method = 0; monitor = 0 } }) } | ConvertTo-Json -Depth 9 | Set-Content "$szenen/Test.json" -Encoding utf8NoBOM
    Set-Content "$daten/einblendung.txt" 'an=1' -Encoding utf8NoBOM
    & "$Programm/ClippyMini.exe" --beenden | Out-Null
    [void] (Warte { -not (Rekorder) } 30)
    $o = Start-Process "$Obs/bin/64bit/obs64.exe" -PassThru -WorkingDirectory "$Obs/bin/64bit" -ArgumentList '--portable', '--multi', '--disable-shutdown-check', '--startreplaybuffer', '--minimize-to-tray'
    Start-Sleep 30; Foto '3-obs'
    $sie = Verbrauch 'obs64', 'obs-browser-page' 15
    $lief = (Get-ChildItem "$Obs/config/obs-studio/logs" | Sort-Object LastWriteTime | Select-Object -Last 1 | Get-Content -Raw)
    Set-Content "$Out/obs-log.txt" $lief
    Notiz "       Vergleich, gleiche Einstellungen: Clippy $($wir.Cpu) % und $($wir.Ram) MB, OBS $($sie.Cpu) % und $($sie.Ram) MB (Puffer in OBS an: $($lief -match 'Replay Buffer Start'))"
    if (-not $o.HasExited) { $o.Kill() }
    Set-Content "$daten/einblendung.txt" "an=1`naufnahme=1" -Encoding utf8NoBOM
    $mini = Start-Process "$Programm/ClippyMini.exe" -PassThru
    [void] (Warte { (Stand 'recorder') -eq 'capturing' } 30)
}

# ---------- 8) Beenden (so macht es auch der Installer) ----------
$zeit = [Diagnostics.Stopwatch]::StartNew()
$a = Start-Process "$Programm/ClippyMini.exe" -ArgumentList '--beenden' -PassThru -Wait
$b = Start-Process "$Programm/rekorder/ClippyRekorder.exe" -ArgumentList '--beenden' -PassThru -Wait
Pruefe ($a.ExitCode -eq 0 -and $b.ExitCode -eq 0 -and -not (Rekorder)) "Alles beendet nach $([int]$zeit.Elapsed.TotalSeconds) s"
Pruefe ((Get-Content $protokoll -Raw) -notmatch 'OBS ABSTURZ|Absturz:') 'Kein Absturz im Protokoll'
$lecks = [regex]::Matches((Get-Content $protokoll -Raw), 'Number of memory leaks: (\d+)') | ForEach-Object { $_.Groups[1].Value }
Notiz "       Speicherlecks laut OBS: $($lecks -join ', ')"

# ---------- 9) Mit Adminrechten: Kopie unter „Programme“, gestartet über eine Windows-Aufgabe ----------
if (Test-Path "$Programm/ClipManager.exe") {
    $ich = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $kopie = "$env:ProgramFiles/Clippy Aufnahme"
    $p = Start-Process "$Programm/ClipManager.exe" -ArgumentList "--aufnahme-admin an $ich" -PassThru -Wait
    Pruefe ($p.ExitCode -eq 0 -and (Test-Path "$kopie/stand.txt")) "Adminrechte eingerichtet (Code $($p.ExitCode))"
    Pruefe ((Get-Content "$kopie/stand.txt" -Raw) -eq (Get-Content "$Programm/rekorder/stand.txt" -Raw)) 'Kopie ist auf demselben Stand'
    Pruefe (-not (Test-Path "$kopie/aufgabe.xml")) 'Beschreibung der Aufgabe ist wieder weg'
    & schtasks /Query /TN "Clippy\Aufnahme $ich" | Out-Null
    Pruefe ($LASTEXITCODE -eq 0) 'Aufgabe ist da'
    Einstellungen 'monitor' 8 -6 30 480
    Set-Content "$daten/einblendung.txt" "an=1`naufnahme=1`naufnahmeadmin=1" -Encoding utf8NoBOM
    $mini = Start-Process "$Programm/ClippyMini.exe" -PassThru
    Pruefe (Warte { (Stand 'recorder') -eq 'capturing' -and (Rekorder) } 30) 'Aufnahme läuft über die Aufgabe an'
    Pruefe ((Rekorder).Path -like "$env:ProgramFiles\Clippy Aufnahme\*") "Es ist die geschützte Kopie: $((Rekorder).Path)"
    Pruefe (Frage @{ cmd = 'state' }).data.recording 'Pipe antwortet auch hier'
    $alt = (Rekorder).Id
    Stop-Process -Id $alt -Force
    Pruefe (Warte { (Rekorder) -and (Rekorder).Id -ne $alt -and (Stand 'pid') -eq (Rekorder).Id } 40) 'Nach einem Absturz startet auch sie neu'
    Pruefe ((Rekorder).Path -like "$env:ProgramFiles\Clippy Aufnahme\*") "Und wieder mit Adminrechten: $((Rekorder).Path)"
    [void] (Start-Process "$Programm/ClippyMini.exe" -ArgumentList '--beenden' -PassThru -Wait)
    Pruefe (Warte { -not (Rekorder) } 30) 'Und geht mit dem Tray-Programm zu'
    # Alte Kopie (nach einem Update): Dann geht es ohne Adminrechte weiter
    Set-Content "$kopie/stand.txt" 'alt'
    $mini = Start-Process "$Programm/ClippyMini.exe" -PassThru
    Pruefe (Warte { (Rekorder) -and (Stand 'pid') -eq (Rekorder).Id } 30) 'Mit einer alten Kopie startet die normale Aufnahme'
    Pruefe ((Rekorder).Path -like "$($Programm.Replace('/', '\'))\*") "Und zwar die aus Clippys Ordner: $((Rekorder).Path)"
    [void] (Start-Process "$Programm/ClippyMini.exe" -ArgumentList '--beenden' -PassThru -Wait)
    [void] (Warte { -not (Rekorder) } 30)
    $p = Start-Process "$Programm/ClipManager.exe" -ArgumentList '--aufnahme-admin aus' -PassThru -Wait
    & schtasks /Query /TN "Clippy\Aufnahme $ich" 2>&1 | Out-Null
    Pruefe ($p.ExitCode -eq 0 -and $LASTEXITCODE -ne 0 -and -not (Test-Path $kopie)) 'Beim Deinstallieren ist alles wieder weg'
    foreach ($log in 'log.txt', 'mini-log.txt') { if (Test-Path "$env:LOCALAPPDATA/ClipManager/$log") { Notiz (Get-Content "$env:LOCALAPPDATA/ClipManager/$log" -Raw) } }
    $global:LASTEXITCODE = 0
}

Copy-Item $protokoll, $stand, "$daten/aufnahme.json" $Out -ErrorAction SilentlyContinue
Get-ChildItem "$env:LOCALAPPDATA/ClipManager" -Filter '*log*.txt' -ErrorAction SilentlyContinue | Copy-Item -Destination $Out
Remove-Item "$Out/Steam", "$Out/browser" -Recurse -Force -ErrorAction SilentlyContinue
if ($fehler) { throw "$fehler Prüfungen fehlgeschlagen" }
