# Testet das Mini-Programm im GitHub-Workflow unter echtem Windows: Leerlauf messen, jedes Design auslösen und
# fotografieren, prüfen, dass das "Spiel" das aktive Fenster bleibt, beenden.
# Aufruf: pwsh src/ClippyMini/einblendung-testen.ps1 -Programm publish -Out einblendung-bilder
param(
    [Parameter(Mandatory)] [string] $Programm,
    [Parameter(Mandatory)] [string] $Out
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
New-Item -ItemType Directory -Force $Out | Out-Null
$exe = (Resolve-Path (Join-Path $Programm 'ClippyMini.exe')).Path
$ffmpeg = (Resolve-Path (Join-Path $Programm 'ffmpeg/ffmpeg.exe')).Path
$fehler = 0

function Notiz([string] $text) { Write-Host $text; Add-Content -Path (Join-Path $Out 'ergebnis.txt') -Value $text -Encoding utf8 }
function Pruefe([bool] $ok, [string] $was) {
    if ($ok) { Notiz "OK     $was" } else { Notiz "FEHLER $was"; $script:fehler++ }
}

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class Mini {
    [StructLayout(LayoutKind.Sequential)] struct CopyData { public IntPtr Id; public int Bytes; public IntPtr Data; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowW(string cls, string title);
    // PowerShell macht aus $null einen leeren Text, dann sucht Windows nach einem Fenster ohne Titel
    public static IntPtr Fenster(string cls) { return FindWindowW(cls, null); }
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f, int x, int y, uint d, IntPtr e);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeoutW(IntPtr h, uint m, IntPtr w, ref CopyData l, uint f, uint ms, out IntPtr r);
    public static bool Melden(string text) {
        var b = Encoding.UTF8.GetBytes(text);
        var p = Marshal.AllocHGlobal(b.Length);
        Marshal.Copy(b, 0, p, b.Length);
        var d = new CopyData { Id = (IntPtr)0x434C4950, Bytes = b.Length, Data = p };
        IntPtr r;
        var ok = SendMessageTimeoutW(FindWindowW("ClippyMini", null), 0x4A, IntPtr.Zero, ref d, 2, 1000, out r) != IntPtr.Zero && r != IntPtr.Zero;
        Marshal.FreeHGlobal(p);
        return ok;
    }
}
'@
[void] [Mini]::SetProcessDPIAware()
try { Set-DisplayResolution -Width 1920 -Height 1080 -Force | Out-Null } catch { Notiz "       Auflösung bleibt wie sie ist" }
Start-Sleep 2

function Foto([string] $name, [int] $breite, [int] $hoehe) {
    # Nur die Ecke oben rechts, da sitzt die Einblendung
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object System.Drawing.Bitmap $breite, $hoehe
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen((New-Object System.Drawing.Point ($b.Right - $breite), $b.Top), [System.Drawing.Point]::Empty, $bmp.Size)
    $g.Dispose()
    $bmp.Save((Join-Path $Out "$name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
    return $bmp
}

$daten = Join-Path $env:APPDATA 'ClipManager'
New-Item -ItemType Directory -Force $daten | Out-Null
$datei = Join-Path $daten 'einblendung.txt'
function Einstellen([string] $design) {
    Set-Content $datei "an=1`ndesign=$design`nx=1`ny=0`ndauer=2.8" -Encoding utf8NoBOM
}

# Testclip und ein randloses Vollbild-Fenster als "Spiel"
$clip = Join-Path $env:TEMP 'Testspiel 2026-12-22 20-15-03.mp4'
& $ffmpeg -hide_banner -loglevel error -y -f lavfi -i testsrc2=s=1280x720:r=60:d=12 -c:v libx264 -preset ultrafast -g 60 $clip
$spielSkript = Join-Path $env:TEMP 'testspiel.ps1'
Set-Content $spielSkript @'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$f = New-Object System.Windows.Forms.Form
$f.Text = 'Testspiel'; $f.FormBorderStyle = 'None'; $f.StartPosition = 'Manual'
$f.Bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds; $f.BackColor = [System.Drawing.Color]::FromArgb(92, 106, 100)
[System.Windows.Forms.Application]::Run($f)
'@
$spiel = Start-Process pwsh -ArgumentList '-NoProfile', '-WindowStyle', 'Hidden', '-File', $spielSkript -PassThru

# Eigenes GIF, so abgelegt wie Clippy es macht (ToastGifImport)
$gif = Join-Path $env:LOCALAPPDATA 'ClipManager\Einblendung-GIFs\testgif'
New-Item -ItemType Directory -Force $gif | Out-Null
& $ffmpeg -hide_banner -loglevel error -y -f lavfi -i testsrc2=s=480x270:r=25:d=2 (Join-Path $gif '%04d.png')
Set-Content (Join-Path $gif 'gif.txt') "name=Testbild`nfps=25`nbilder=50`nbreite=480`nhoehe=270`ndurchsichtig=0`nseit=1" -Encoding utf8NoBOM

# 1) Leerlauf
Einstellen 'neon'
$p = Start-Process $exe -PassThru
Start-Sleep 5
Pruefe (-not $p.HasExited) 'Mini-Programm läuft'
$p.Refresh(); $cpu = $p.TotalProcessorTime.TotalMilliseconds
Start-Sleep 15
$p.Refresh()
$leer = $p.TotalProcessorTime.TotalMilliseconds - $cpu
Notiz ("       exe {0:0.0} MB, Leerlauf: {1:0.0} MB im Speicher (privat {2:0.0} MB), {3} Threads, {4} ms Prozessor in 15 s" -f
    ((Get-Item $exe).Length / 1MB), ($p.WorkingSet64 / 1MB), ($p.PrivateMemorySize64 / 1MB), $p.Threads.Count, $leer)
Pruefe ($leer -lt 50) 'Leerlauf braucht praktisch keine Prozessorzeit'
Pruefe ($p.PrivateMemorySize64 -lt 30MB) 'Leerlauf unter 30 MB'

# 2) Jedes Design einmal wie nach einem Clip
$fenster = [Mini]::FindWindowW($null, 'Testspiel')
[void] [Mini]::SetForegroundWindow($fenster)
Start-Sleep 1
$vorne = [Mini]::GetForegroundWindow()
$w = 640; $h = 260
$leerbild = Foto 'ohne' $w $h
$designs = 'neon', 'bild', 'lade', 'klappe', 'blende', 'blendeclippy', 'glitch', 'klammer', 'miniwolf', 'gif:testgif'
$mikros = 'mikro', 'mikrowolf', 'mikroklammer'
$starts = 'recneon', 'recpille', 'reclasche', 'recgleiten', 'recfarbe', 'recwolf', 'recglitch', 'recmodul',
    'reclinie', 'recring', 'reckante', 'rectippen', 'recwechsel', 'reckontur', 'recstaub', 'reclicht', 'recsturm', 'recfinale'
$bogen = New-Object System.Drawing.Bitmap ($w * 2), ($h * ($designs.Count + 2 * $mikros.Count + $starts.Count) + 460)
$zeichnen = [System.Drawing.Graphics]::FromImage($bogen)
$reihe = 0
foreach ($design in $designs) {
    Einstellen $design
    $d = $design -replace ':', '-'
    $p.Refresh(); $cpu = $p.TotalProcessorTime.TotalMilliseconds
    $ok = [Mini]::Melden("event=clip`ngame=Testspiel`ntitle=Testspiel`npath=$clip`n")
    Start-Sleep -Milliseconds 550
    $a = Foto "$d-1" $w $h
    Start-Sleep -Milliseconds 1100
    $b = Foto "$d-2" $w $h
    $p.Refresh(); $spitze = $p.WorkingSet64 / 1MB
    $gleich = $true
    for ($y = 0; $y -lt $h -and $gleich; $y += 3) { for ($x = 0; $x -lt $w; $x += 3) { if ($b.GetPixel($x, $y) -ne $leerbild.GetPixel($x, $y)) { $gleich = $false; break } } }
    Pruefe ($ok -and -not $gleich) "$d ist zu sehen"
    Pruefe ([Mini]::GetForegroundWindow() -eq $vorne) "$d lässt das Spiel vorne"
    $zeichnen.DrawImage($a, 0, $reihe * $h); $zeichnen.DrawImage($b, $w, $reihe * $h)
    $reihe++
    Start-Sleep -Milliseconds 2600
    $p.Refresh()
    Notiz ("       {0}: {1:0} ms Prozessor für 2,8 s, dabei {2:0.0} MB, danach {3:0.0} MB (privat {4:0.0} MB)" -f
        $d, ($p.TotalProcessorTime.TotalMilliseconds - $cpu), $spitze, ($p.WorkingSet64 / 1MB), ($p.PrivateMemorySize64 / 1MB))
}
$weg = Foto 'danach' $w $h
Pruefe ($weg.GetPixel(400, 80) -eq $leerbild.GetPixel(400, 80)) 'Einblendung ist danach wieder weg'

# 3) Mikro-Warnung: erst nach der eingestellten Zeit, dann Symbol, dann „geht wieder“
function Anders($bild) {
    for ($y = 0; $y -lt $h; $y += 3) { for ($x = 0; $x -lt $w; $x += 3) { if ($bild.GetPixel($x, $y) -ne $leerbild.GetPixel($x, $y)) { return $true } } }
    return $false
}
foreach ($design in $mikros) {
    Set-Content $datei "an=0`nmikro=1`nmikrodesign=$design`nmikrominuten=5" -Encoding utf8NoBOM
    [void] [Mini]::Melden("event=mic`nseconds=290`ntitle=Testspiel`n")
    Start-Sleep -Milliseconds 600
    Pruefe (-not (Anders (Foto "$design-0" $w $h))) "$design kommt nicht zu früh"
    [void] [Mini]::Melden("event=mic`nseconds=300`ntitle=Testspiel`n")
    Start-Sleep -Milliseconds 700
    $a = Foto "$design-1" $w $h
    Start-Sleep -Milliseconds 1700
    $b = Foto "$design-2" $w $h
    Pruefe (Anders $b) "$design ist zu sehen"
    Start-Sleep -Milliseconds 2000
    $c = Foto "$design-3" $w $h
    Pruefe (Anders $c) "$design lässt das Symbol stehen"
    $p.Refresh(); $cpu = $p.TotalProcessorTime.TotalMilliseconds
    [void] [Mini]::Melden("event=mic`nseconds=310`ntitle=Testspiel`n")
    Start-Sleep -Seconds 3
    $p.Refresh(); $steht = $p.TotalProcessorTime.TotalMilliseconds - $cpu
    Notiz ("       Symbol steht: {0} ms Prozessor in 3 s, {1:0.0} MB im Speicher" -f $steht, ($p.WorkingSet64 / 1MB))
    Pruefe ($steht -lt 50) "$design Symbol kostet praktisch nichts"
    [void] [Mini]::Melden("event=micok`nseconds=313`ntitle=Testspiel`n")
    Start-Sleep -Milliseconds 800
    $e = Foto "$design-4" $w $h
    Pruefe ([Mini]::GetForegroundWindow() -eq $vorne) "$design lässt das Spiel vorne"
    Start-Sleep -Milliseconds 1700
    Pruefe (-not (Anders (Foto "$design-5" $w $h))) "$design ist weg, sobald das Mikro wieder geht"
    foreach ($paar in @(@($a, $b), @($c, $e))) {
        $zeichnen.DrawImage($paar[0], 0, $reihe * $h); $zeichnen.DrawImage($paar[1], $w, $reihe * $h)
        $reihe++
    }
}

# 4) „Recording: Spiel“ beim Spielstart: einmal je Spiel, nicht wenn es ausgeschaltet ist
$nr = 0
foreach ($design in $starts) {
    $nr++
    # Jedes zweite Design mit eigenem Kasten
    $kasten = if ($nr % 2) { '' } else { "`nstartkasten=#000000`nstartkastendeckkraft=50`nstartschrift=#FFD257" }
    Set-Content $datei "an=0`nstart=1`nstartdesign=$design`nstartdauer=2.4$kasten" -Encoding utf8NoBOM
    $p.Refresh(); $cpu = $p.TotalProcessorTime.TotalMilliseconds
    [void] [Mini]::Melden("event=start`ngame=Testspiel $nr`ntitle=Testspiel`n")
    Start-Sleep -Milliseconds 650
    $a = Foto "$design-1" $w $h
    Start-Sleep -Milliseconds 700
    $b = Foto "$design-2" $w $h
    Pruefe (Anders $b) "$design ist zu sehen"
    Pruefe ([Mini]::GetForegroundWindow() -eq $vorne) "$design lässt das Spiel vorne"
    $zeichnen.DrawImage($a, 0, $reihe * $h); $zeichnen.DrawImage($b, $w, $reihe * $h)
    $reihe++
    Start-Sleep -Milliseconds 1800
    Pruefe (-not (Anders (Foto "$design-3" $w $h))) "$design ist danach wieder weg"
    $p.Refresh()
    Notiz ("       {0}: {1:0} ms Prozessor für 2,4 s" -f $design, ($p.TotalProcessorTime.TotalMilliseconds - $cpu))
}
# Minecraft läuft in Java, das Logo hat dort nur das Fenster. Der zweite Titel stimmt nicht mehr, wie nach dem Betreten einer Welt
$javaDatei = Join-Path $env:TEMP 'Testfenster.java'
Set-Content $javaDatei @'
import java.awt.*; import java.awt.image.BufferedImage; import javax.swing.*;
public class Testfenster {
    public static void main(String[] a) {
        var bild = new BufferedImage(32, 32, BufferedImage.TYPE_INT_ARGB);
        var g = bild.createGraphics(); g.setColor(new Color(255, 0, 255)); g.fillRect(0, 0, 32, 32);
        SwingUtilities.invokeLater(() -> {
            var f = new JFrame("Minecraft* 1.21.4 - Einzelspieler");
            f.setIconImage(bild); f.setBounds(100, 600, 400, 200); f.setVisible(true);
        });
    }
}
'@ -Encoding ascii
$javaw = if ($env:JAVA_HOME_17_X64) { Join-Path $env:JAVA_HOME_17_X64 'bin/javaw.exe' } else { (Get-Command javaw).Source }
$java = Start-Process $javaw -ArgumentList "`"$javaDatei`"" -PassThru
$da = [IntPtr]::Zero
for ($i = 0; $i -lt 100 -and $da -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 200; $da = [Mini]::FindWindowW([NullString]::Value, 'Minecraft* 1.21.4 - Einzelspieler') }
Pruefe ($da -ne [IntPtr]::Zero) 'Java-Fenster ist da'
Start-Sleep 1
Set-Content $datei "an=0`nstart=1`nstartdesign=reclasche`nstartdauer=2.4" -Encoding utf8NoBOM
$icons = Join-Path $env:LOCALAPPDATA 'ClipManager\Spiel-Icons'
function Magenta($bild) {
    $punkte = 0
    for ($y = 0; $y -lt $h; $y++) { for ($x = 0; $x -lt $w; $x++) { $c = $bild.GetPixel($x, $y); if ($c.R -gt 230 -and $c.G -lt 40 -and $c.B -gt 230) { $punkte++ } } }
    return $punkte
}
foreach ($titel in 'Minecraft* 1.21.4 - Einzelspieler', 'Minecraft* 1.21.4') {
    Remove-Item (Join-Path $icons 'g-minecraft.*') -ErrorAction SilentlyContinue
    [void] [Mini]::SetForegroundWindow($da)
    Start-Sleep 3
    [void] [Mini]::Melden("event=start`ngame=Minecraft`ntitle=$titel`n")
    Start-Sleep -Milliseconds 1300
    $punkte = Magenta (Foto "minecraft-$($titel.Length)" $w $h)
    Pruefe ($punkte -gt 300) "Logo vom Java-Fenster steht in der Einblendung, Titel '$titel' ($punkte Punkte)"
}
$java | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep 3

# Mit Mods: eigener Titel, das Logo kommt erst nach ein paar Sekunden ("spaet"). Beim nächsten Start antwortet das Fenster
# beim Laden gar nicht ("haengt"), dann zählt das gemerkte Logo. Java gibt jedem Fenster gleich ein Icon, deshalb ein kleines eigenes javaw.exe
$modOrdner = Join-Path $env:TEMP 'modpack'
New-Item -ItemType Directory -Force $modOrdner | Out-Null
Set-Content (Join-Path $modOrdner 'Fenster.cs') @'
using System; using System.Drawing; using System.Threading; using System.Windows.Forms;
static class Fenster {
    [STAThread] static void Main(string[] a) {
        var f = new Form { Text = "Mein Modpack", ShowIcon = false, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(100, 600, 400, 200) };
        var t = new System.Windows.Forms.Timer { Interval = a[0] == "spaet" ? 8000 : 1500 };
        t.Tick += delegate {
            t.Stop();
            if (a[0] == "haengt") { Thread.Sleep(20000); return; }
            var b = new Bitmap(32, 32); using (var g = Graphics.FromImage(b)) g.Clear(Color.Magenta);
            f.Icon = Icon.FromHandle(b.GetHicon()); f.ShowIcon = true;
        };
        t.Start(); Application.Run(f);
    }
}
'@ -Encoding ascii
$modExe = Join-Path $modOrdner 'javaw.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe "/out:$modExe" (Join-Path $modOrdner 'Fenster.cs') | Out-Host
Remove-Item (Join-Path $icons 'g-minecraft.*') -ErrorAction SilentlyContinue
foreach ($art in 'spaet', 'haengt') {
    $mod = Start-Process $modExe -ArgumentList $art -PassThru
    Start-Sleep 1
    [void] [Mini]::SetForegroundWindow([Mini]::FindWindowW([NullString]::Value, 'Mein Modpack'))
    Start-Sleep 1
    [void] [Mini]::Melden("event=start`ngame=Minecraft`ntitle=Minecraft* 1.21.4`n")
    $uhr = [System.Diagnostics.Stopwatch]::StartNew()
    Start-Sleep -Milliseconds 1300
    $bild = Foto "modpack-$art" $w $h
    if ($art -eq 'spaet') {
        Pruefe (-not (Anders $bild)) 'Ohne Logo wartet die Einblendung noch'
        while ((Magenta $bild) -le 300 -and $uhr.Elapsed.TotalSeconds -lt 14) { Start-Sleep -Milliseconds 300; $bild = Foto "modpack-$art" $w $h }
        $sek = $uhr.Elapsed.TotalSeconds
        Pruefe ((Magenta $bild) -gt 300) ("Logo kommt später, sobald das Fenster eins hat ({0:0.0} s)" -f $sek)
    } else {
        Pruefe ((Magenta $bild) -gt 300) 'Fenster antwortet nicht: gemerktes Logo kommt sofort'
    }
    $mod | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep 4
}
Remove-Item (Join-Path $icons 'g-minecraft.*') -ErrorAction SilentlyContinue
[void] [Mini]::SetForegroundWindow($fenster)

Einstellen 'neon'
[void] [Mini]::Melden("event=start`ngame=Anderes Spiel`ntitle=Testspiel`n")
Start-Sleep -Milliseconds 900
Pruefe (-not (Anders (Foto 'start-aus' $w $h))) 'Ausgeschaltet kommt beim Spielstart nichts'

# 5) Menü am Symbol neben der Uhr: geht auf, Schalter bleibt offen und speichert, Esc oder ein Klick daneben macht zu
function MenueAuf {
    [void] [Mini]::PostMessageW([Mini]::Fenster('ClippyMini'), 0x8001, 1, 0x205)
    $da = [IntPtr]::Zero
    for ($i = 0; $i -lt 150 -and $da -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 20; $da = [Mini]::Fenster('ClippyMiniMenue') }
    Start-Sleep -Milliseconds 700
    Notiz "       Menü: Fenster $da, jetzt $([Mini]::Fenster('ClippyMiniMenue')), vorne $([Mini]::GetForegroundWindow())"
    return $da
}
$rechts = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds.Right
[void] [Mini]::SetCursorPos($rechts - 120, 420)
$menue = MenueAuf
Pruefe ($menue -ne [IntPtr]::Zero -and [Mini]::Fenster('ClippyMiniMenue') -eq $menue) 'Menü ist offen'
$bild = Foto 'menue' $w 460
$zeichnen.DrawImage($bild, 0, $reihe * $h)
# Dreimal hoch, von unten aus: „Beenden“, „Mit Windows starten“, „Einblendungen zeigen“. Leertaste schaltet um
foreach ($taste in 0x26, 0x26, 0x26, 0x20) { [void] [Mini]::PostMessageW($menue, 0x100, $taste, 0) }
Start-Sleep -Milliseconds 500
Pruefe ((Get-Content $datei) -contains 'pause=1') 'Schalter im Menü speichert'
$bild = Foto 'menue-2' $w 460
$zeichnen.DrawImage($bild, $w, $reihe * $h)
Pruefe ($menue -ne [IntPtr]::Zero -and [Mini]::Fenster('ClippyMiniMenue') -eq $menue) 'Menü bleibt nach einem Schalter offen'
[void] [Mini]::PostMessageW($menue, 0x100, 0x1B, 0)
Start-Sleep -Milliseconds 500
Pruefe ([Mini]::Fenster('ClippyMiniMenue') -eq [IntPtr]::Zero) 'Esc macht das Menü zu'
$menue = MenueAuf
[void] [Mini]::SetCursorPos(200, 700)
[Mini]::mouse_event(2, 0, 0, 0, [IntPtr]::Zero); Start-Sleep -Milliseconds 150; [Mini]::mouse_event(4, 0, 0, 0, [IntPtr]::Zero)
Start-Sleep -Milliseconds 400
Pruefe ($menue -ne [IntPtr]::Zero -and [Mini]::Fenster('ClippyMiniMenue') -eq [IntPtr]::Zero) 'Ein Klick daneben macht das Menü auch zu'

# 6) Beenden wie vor einem Update
$ende = Start-Process $exe -ArgumentList '--beenden' -PassThru -Wait
Pruefe ($ende.ExitCode -eq 0 -and $p.WaitForExit(3000)) '--beenden macht es zu'
$protokoll = Join-Path $env:LOCALAPPDATA 'ClipManager\mini-log.txt'
if (Test-Path $protokoll) { Notiz (Get-Content $protokoll -Raw); $fehler++ }
$spiel | Stop-Process -Force -ErrorAction SilentlyContinue
Notiz "Fehler: $fehler"

# Alle Designs zusätzlich als JPEG ins Log (Base64), wie beim Installer-Test
$jpeg = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq 'image/jpeg' }
$par = New-Object System.Drawing.Imaging.EncoderParameters 1
$par.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality), 88L
$ms = New-Object System.IO.MemoryStream
$bogen.Save($ms, $jpeg, $par)
Write-Host "::group::Bildschirmfotos (Base64)"
Write-Host "BILD alle $([Convert]::ToBase64String($ms.ToArray()))"
Write-Host "::endgroup::"
exit $fehler
