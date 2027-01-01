# Wer steht im Lautstärkemixer von Windows? Läuft im Workflow „Mixer-Test“ unter echtem Windows mit einem gedachten Lautsprecher.
# Startet das Tray-Programm mit der Aufnahme, ein „Spiel“ und „Discord“ mit Ton, speichert einen Clip und öffnet Clippy.
# Aufruf: pwsh src/ClippyMini/mixer-testen.ps1 -Programm publish -Out mixer-test
param(
    [Parameter(Mandatory)] [string] $Programm,
    [Parameter(Mandatory)] [string] $Out
)

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$Programm = (Resolve-Path $Programm).Path
$ff = "$Programm/ffmpeg"
$daten = "$env:APPDATA/ClipManager"
$stand = "$daten/aufnahme-stand.txt"

Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

public static class Mixer
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class DeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator { [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IMMDeviceCollection devices); }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection { void GetCount(out int count); void Item(int index, out IMMDevice device); }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        void Activate(ref Guid iid, int context, IntPtr param, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        void OpenPropertyStore(int access, out IntPtr store);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2 { void A(); void B(); void GetSessionEnumerator(out IAudioSessionEnumerator sessions); }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator { void GetCount(out int count); void GetSession(int index, out IAudioSessionControl2 session); }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        void GetState(out int state);
        void GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void SetDisplayName(IntPtr name, IntPtr context);
        void GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        void SetIconPath(IntPtr path, IntPtr context);
        void GetGroupingParam(out Guid group);
        void SetGroupingParam(ref Guid group, IntPtr context);
        void Register(IntPtr events);
        void Unregister(IntPtr events);
        void GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out int process);
        [PreserveSig] int IsSystemSoundsSession();
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume { void Set(float level, IntPtr context); void Get(out float level); void SetMute(int mute, IntPtr context); void GetMute(out int mute); }

    public class Entry { public float Volume; public bool Muted; public string Device, Flow, State, Program, Name; public int Process; public bool System; public Guid Group; }

    static float Level(object session) { ((ISimpleAudioVolume)session).Get(out var level); return level; }

    static bool IsMuted(object session) { ((ISimpleAudioVolume)session).GetMute(out var mute); return mute != 0; }

    public static void Mute(int process, bool mute) { Wanted = process; WantedMute = mute ? 1 : 0; List(); Wanted = 0; }

    static int Wanted, WantedMute;

    public static List<Entry> List()
    {
        var found = new List<Entry>();
        var devices = (IMMDeviceEnumerator)new DeviceEnumerator();
        for (var flow = 0; flow < 2; flow++)
        {
            if (devices.EnumAudioEndpoints(flow, 1, out var all) != 0) continue;
            all.GetCount(out var count);
            for (var i = 0; i < count; i++)
            {
                all.Item(i, out var device);
                device.GetId(out var deviceId);
                var iid = typeof(IAudioSessionManager2).GUID;
                device.Activate(ref iid, 23, IntPtr.Zero, out var manager);
                ((IAudioSessionManager2)manager).GetSessionEnumerator(out var sessions);
                sessions.GetCount(out var sessionCount);
                for (var s = 0; s < sessionCount; s++)
                {
                    sessions.GetSession(s, out var session);
                    session.GetState(out var state);
                    session.GetDisplayName(out var name);
                    session.GetGroupingParam(out var group);
                    session.GetProcessId(out var process);
                    var program = "?";
                    try { program = System.Diagnostics.Process.GetProcessById(process).ProcessName; } catch { }
                    if (Wanted != 0 && process == Wanted) ((ISimpleAudioVolume)session).SetMute(WantedMute, IntPtr.Zero);
                    found.Add(new Entry
                    {
                        Volume = Level(session), Muted = IsMuted(session), Device = deviceId.Substring(deviceId.Length - 7, 6),
                        Flow = flow == 0 ? "Ausgabe" : "Aufnahme", State = state == 0 ? "ruht" : state == 1 ? "aktiv" : "vorbei",
                        Program = program, Name = name, Process = process, System = session.IsSystemSoundsSession() == 0, Group = group,
                    });
                }
            }
        }

        return found;
    }
}
'@

Add-Type -Namespace Test -Name Fenster -MemberDefinition @'
[DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, System.UIntPtr extra);
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr window);
'@

$fehler = 0
function Notiz([string] $text) { Write-Host $text; Add-Content -Path "$Out/ergebnis.txt" -Value $text -Encoding utf8 }
function Pruefe([bool] $ok, [string] $was) { if ($ok) { Notiz "OK     $was" } else { Notiz "FEHLER $was"; $script:fehler++ } }
function Warte([scriptblock] $bis, [int] $sekunden) {
    for ($i = 0; $i -lt $sekunden * 4; $i++) { if (& $bis) { return $true }; Start-Sleep -Milliseconds 250 }
    return $false
}
function Stand([string] $was) {
    try { foreach ($z in Get-Content $stand -Encoding utf8) { if ($z.StartsWith("$was=")) { return $z.Substring($was.Length + 1) } } } catch { }
    return ''
}
function Zeige([string] $wann) {
    Notiz "== $wann"
    foreach ($e in [Mixer]::List()) { Notiz "       $($e.Flow) $($e.Device) $($e.State) $($e.Program) ($($e.Process)) Name='$($e.Name)' System=$($e.System) Laut=$($e.Volume) Stumm=$($e.Muted)" }
}
# Was von Clippy wirklich in den beiden Mixern von Windows steht
function Eintraege {
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    Start-Process sndvol.exe; Start-Process 'ms-settings:apps-volume'; Start-Sleep 8
    $alle = [Windows.Automation.Condition]::TrueCondition
    $gefunden = @(); $offen = 0
    foreach ($w in [Windows.Automation.AutomationElement]::RootElement.FindAll('Children', $alle)) {
        $fenster = $w.Current.Name
        if ($fenster -notmatch '^(Volume Mixer|Settings)') { continue }
        $namen = @($w.FindAll('Descendants', $alle) | ForEach-Object { $_.Current.Name } | Where-Object { $_ } | Select-Object -Unique)
        if ($namen -contains 'System Sounds') { $offen++ }
        $gefunden += $namen | Where-Object { $_ -in 'Clippy', 'Clippy Aufnahme', 'Clippy Einblendung' } | ForEach-Object { "$($fenster.Split(' ')[0]): $_" }
    }
    Stop-Process -Name sndvol, SystemSettings -Force -ErrorAction SilentlyContinue
    Pruefe ($offen -eq 2) "Beide Mixer-Fenster gelesen ($offen)"
    return , $gefunden
}
function Einstellungen {
    New-Item -ItemType Directory -Force $daten, "$Out/Clips" | Out-Null
    @{
        video = @{ source = 'monitor'; fpsNum = 30 }
        encoder = @{ id = 'obs_x264'; settings = @{ rate_control = 'CBR'; bitrate = 3000; preset = 'ultrafast' } }
        audio = @{ tracks = @(@{ name = 'Alles' }, @{ name = 'Spiel' }, @{ name = 'Mikro' }, @{ name = 'Discord' }) }
        sources = @(
            @{ key = 'spiel'; name = 'Spiel'; obsId = ''; mixers = 3 }
            @{ key = 'mikro'; name = 'Mikro'; obsId = 'wasapi_input_capture'; settings = @{ device_id = 'default' }; mixers = 5 }
            @{ key = 'discord'; name = 'Discord'; obsId = 'wasapi_process_output_capture'; settings = @{ window = 'x:SDL_app:Discord.exe'; priority = 2 }; mixers = 9 })
        clip = @{ seconds = 10; folder = "$Out/Clips"; nameByGame = $true }
        hotkeys = @{ clip = @{ key = 'OBS_KEY_F9' } }
    } | ConvertTo-Json -Depth 9 | Set-Content "$daten/aufnahme.json" -Encoding utf8NoBOM
}
function Clip {
    [Test.Fenster]::keybd_event(0x78, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 200
    [Test.Fenster]::keybd_event(0x78, 0, 2, [UIntPtr]::Zero)
}
function Beenden {
    Start-Process "$Programm/ClippyMini.exe" -ArgumentList '--beenden' -Wait
    Start-Process "$Programm/rekorder/ClippyRekorder.exe" -ArgumentList '--beenden' -Wait
    Start-Sleep 2
}

$ton = '-x 640 -y 360 -f lavfi -i "testsrc2=size=640x360:rate=30[out0];sine=frequency=300:sample_rate=48000[out1]"'
New-Item -ItemType Directory -Force "$Out/Steam/steamapps/common" | Out-Null
foreach ($n in 'spiel', 'Discord') { Copy-Item $ff "$Out/Steam/steamapps/common/$n" -Recurse; Rename-Item "$Out/Steam/steamapps/common/$n/ffplay.exe" "$n.exe" }
'"AppState" { "appid" "1" "name" "Testspiel" "installdir" "spiel" }' | Set-Content "$Out/Steam/steamapps/appmanifest_1.acf"
Einstellungen
Set-Content "$daten/einblendung.txt" "an=1`naufnahme=1`nclipton=C:\Windows\Media\chimes.wav`ncliptonlaut=40" -Encoding utf8NoBOM

Zeige 'Vorher'
$discord = Start-Process "$Out/Steam/steamapps/common/Discord/Discord.exe" -PassThru -ArgumentList $ton
Start-Sleep 3
Start-Process "$Programm/ClippyMini.exe"
[void] (Warte { (Stand 'recorder') -eq 'capturing' } 40)
Notiz "Stand: $(Stand 'recorder') $(Stand 'error')"
Start-Sleep 5
Zeige 'Aufnahme läuft, Discord offen'
$spiel = Start-Process "$Out/Steam/steamapps/common/spiel/spiel.exe" -PassThru -ArgumentList $ton
Start-Sleep 2
[Test.Fenster]::keybd_event(0x12, 0, 0, [UIntPtr]::Zero); $spiel.Refresh()
[void] [Test.Fenster]::SetForegroundWindow($spiel.MainWindowHandle); [Test.Fenster]::keybd_event(0x12, 0, 2, [UIntPtr]::Zero)
Start-Sleep 12
Zeige "Mit Spiel ($(Stand 'game'))"
Clip
Start-Sleep -Milliseconds 1500
Zeige 'Während des Clip-Tons'
Pruefe ([bool]([Mixer]::List() | Where-Object { $_.Program -eq 'ClippyMini' -and $_.State -eq 'aktiv' })) 'Clip-Ton ist zu hören'
Start-Sleep 6
Pruefe (-not ([Mixer]::List() | Where-Object Program -EQ 'ClippyMini')) 'Danach steht das Tray-Programm nicht mehr im Mixer'
Pruefe (@(Get-Process ClippyMini).Count -eq 1) 'Und der kurze Aufruf für den Ton ist wieder zu'
$clippy = Start-Process "$Programm/ClipManager.exe" -PassThru
Start-Sleep 8
$da = Eintraege
Pruefe ($da.Count -eq 0) "Nichts von Clippy in den Mixern, solange Clippy selbst keinen Ton macht ($($da -join ', '))"
Pruefe ([bool]([Mixer]::List() | Where-Object { $_.Program -eq 'ClippyRekorder' -and $_.Flow -eq 'Aufnahme' -and $_.State -eq 'aktiv' })) 'Das Mikro wird dabei aufgenommen'
Stop-Process -Id $clippy.Id -Force

# Wer die Aufnahme früher im Mixer stumm gestellt hat (da stand sie noch drin), muss den Regler wiederfinden
Beenden
$env:CLIPPY_TEST_MIXER = '1'
Start-Process "$Programm/ClippyMini.exe"
Start-Sleep 10
[Mixer]::Mute((Get-Process ClippyRekorder).Id, $true)
Zeige 'Wie früher, stumm gestellt'
$da = Eintraege
Pruefe ($da -contains 'Settings: Clippy Aufnahme' -and $da -contains 'Volume: Clippy Aufnahme') "Gegenprobe: ohne Verstecken steht sie in beiden ($($da -join ', '))"
Beenden
$env:CLIPPY_TEST_MIXER = ''
# Der erste Start bemerkt es, ab dem zweiten gilt es
Start-Process "$Programm/ClippyMini.exe"
Start-Sleep 8
Beenden
Start-Process "$Programm/ClippyMini.exe"
Start-Sleep 10
Zeige 'Vorher stumm gestellt'
$da = Eintraege
Pruefe ($da -contains 'Settings: Clippy Aufnahme') "Stumm gestellt: Eintrag bleibt ($($da -join ', '))"
Beenden
Stop-Process -Id $spiel.Id, $discord.Id -Force -ErrorAction SilentlyContinue
Get-Content "$env:LOCALAPPDATA/ClipManager/aufnahme/protokoll.txt" | Select-String 'Lautstärkemixer|WASAPI' | Write-Host
Copy-Item "$env:LOCALAPPDATA/ClipManager/aufnahme/protokoll*.txt" $Out -ErrorAction SilentlyContinue
exit $fehler
