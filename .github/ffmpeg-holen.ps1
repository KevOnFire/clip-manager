# Lädt das FFmpeg, das Clippy mitbringt, und gibt den Ordner mit ffmpeg.exe zurück. Wird vom Build und vom Aufnahme-Test benutzt.
#
# Bewusst 8.1 und nicht „master“: Wie neu der NVIDIA-Treiber sein muss, legt der FFmpeg-Build fest. „master“ verlangt seit SDK 13.1
# Treiber 610, für GTX 900 und 10 (z.B. 1050 Ti) ist aber bei 58x Schluss, der Export lief dort nur noch über den Prozessor.
# 8.1 ist mit Treiber 471 zufrieden. Vor einem Wechsel auf eine neuere Reihe also nachsehen, was sie verlangt (wird unten geprüft).
param([Parameter(Mandatory)][string]$Ziel)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$hoechsterTreiber = 580
$quelle = 'https://github.com/BtbN/FFmpeg-Builds/releases/download'
$zip = "$Ziel.zip"
try {
  Invoke-WebRequest "$quelle/latest/ffmpeg-n8.1-latest-win64-gpl-shared-8.1.zip" -OutFile $zip
}
catch {
  # Fällt 8.1 dort irgendwann aus der Pflege, geht es mit einem festen Stand weiter (Monatsende-Builds bleiben zwei Jahre liegen)
  Write-Host "::warning::FFmpeg 8.1 (latest) nicht ladbar, nehme den festen Stand vom 30.11.2026: $_"
  Invoke-WebRequest "$quelle/autobuild-2026-11-30-12-45/ffmpeg-n8.1.3-1018-g945159fc5b-win64-gpl-shared-8.1.zip" -OutFile $zip
  if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne 'c857d67074b27ebbe31f22aaffea840dbf471d199c141b7fa89f1f18c28c4022') {
    throw 'Prüfsumme von FFmpeg stimmt nicht'
  }
}

Expand-Archive $zip -DestinationPath $Ziel
$bin = (Get-ChildItem $Ziel -Recurse -Directory -Filter bin | Select-Object -First 1).FullName
foreach ($datei in 'ffmpeg.exe', 'ffprobe.exe') {
  if (-not (Test-Path "$bin/$datei")) { throw "$datei fehlt" }
}
Write-Host (& "$bin/ffmpeg.exe" -hide_banner -version | Select-Object -First 1)

# Der verlangte Treiber steht in der Bibliothek direkt vor seiner Fehlermeldung
$text = [Text.Encoding]::Latin1.GetString([IO.File]::ReadAllBytes((Get-ChildItem $bin -Filter 'avcodec-*.dll' | Select-Object -First 1).FullName))
$stelle = $text.IndexOf('The minimum required Nvidia driver for nvenc', [StringComparison]::Ordinal)
if ($stelle -lt 0 -or $text.Substring([Math]::Max(0, $stelle - 40), [Math]::Min(40, $stelle)) -notmatch '(\d{3})\.\d+\0+$') {
  throw 'Verlangter NVIDIA-Treiber steht nicht in avcodec, bitte die Prüfung anpassen'
}
Write-Host "FFmpeg verlangt NVIDIA-Treiber $($Matches[1])"
if ([int]$Matches[1] -gt $hoechsterTreiber) { throw "FFmpeg verlangt Treiber $($Matches[1]), damit fallen GTX 900 und 10 weg" }

$bin
