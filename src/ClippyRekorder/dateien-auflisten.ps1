# Schreibt dateien.txt in den fertigen Ordner der Aufnahme: Nummer des Builds, dann jede Datei mit SHA-256 (gelesen von FileList.cs).
# GitHub bescheinigt danach diese Liste. So kann die Kopie mit Adminrechten eine neue Version übernehmen, ohne dass Windows nachfragt.
param([Parameter(Mandatory)] [string] $Ordner, [Parameter(Mandatory)] [int] $Build)
$ErrorActionPreference = 'Stop'
$Ordner = (Resolve-Path $Ordner).Path
Remove-Item "$Ordner/dateien.txt", "$Ordner/herkunft.json" -ErrorAction SilentlyContinue
$zeilen = @("build=$Build") + @(Get-ChildItem $Ordner -Recurse -File | Sort-Object FullName | ForEach-Object {
    "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()) $([IO.Path]::GetRelativePath($Ordner, $_.FullName).Replace('\', '/'))"
})
[IO.File]::WriteAllText("$Ordner/dateien.txt", ($zeilen -join "`n") + "`n")
"$($zeilen.Count - 1) Dateien aufgelistet"
