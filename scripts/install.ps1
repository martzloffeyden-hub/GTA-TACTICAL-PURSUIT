param([string]$GameDir = $env:GTAV_DIR, [string]$From)
$ErrorActionPreference = 'Stop'
# Copies the mod files listed in build.json ("package") into your GTA V folder.
# An existing .ini is kept (your settings). Replaced files are backed up to <GTA V>\scripts\_backup_<mod>_<date>.
# -From: folder holding the built files (default: this repository after scripts\build.ps1, or an unzipped release).
$root = Split-Path $PSScriptRoot -Parent
if (!$GameDir) { throw 'Pass -GameDir "<GTA V folder>" or set GTAV_DIR.' }
if (!(Test-Path (Join-Path $GameDir 'GTA5.exe'))) { throw "GTA5.exe not found in $GameDir" }
if (Get-Process GTA5 -ErrorAction SilentlyContinue) { throw 'Close GTA V first.' }
$cfg = Get-Content (Join-Path $root 'build.json') -Raw | ConvertFrom-Json
if (!$From) { $From = $root }
$report = Join-Path $From 'build\BUILD_REPORT.txt'
if ((Test-Path $report) -and !((Get-Content $report) -contains 'BUILD_OK')) { throw 'Last build failed: run scripts\build.ps1 again.' }
$backup = Join-Path $GameDir ('scripts\_backup_' + ($cfg.name -replace '\W', '') + '_' + (Get-Date -Format yyyyMMdd_HHmmss))
foreach ($p in $cfg.package.PSObject.Properties) {
  $dest = Join-Path $GameDir $p.Name
  $src = Join-Path $From $p.Value
  if (!(Test-Path $src)) { $src = Join-Path $From $p.Name }   # unzipped release: same layout as the game folder
  if (!(Test-Path $src)) { throw "missing $($p.Value): build first (scripts\build.ps1)" }
  if ($p.Name -like '*.ini' -and (Test-Path $dest)) { "KEEP   $($p.Name) (your settings)"; continue }
  if (Test-Path $dest) { $b = Join-Path $backup $p.Name; New-Item -ItemType Directory -Force (Split-Path $b) | Out-Null; Copy-Item $dest $b -Force }
  New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
  Copy-Item $src $dest -Force
  "COPY   $($p.Name)"
}
'INSTALL_OK'
