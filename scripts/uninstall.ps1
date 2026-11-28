param([string]$GameDir = $env:GTAV_DIR)
$ErrorActionPreference = 'Stop'
# Removes the mod files listed in build.json ("package") from your GTA V folder.
# Nothing is deleted: files (including your .ini, logs and saved state) are moved to <GTA V>\scripts\_removed_<mod>_<date>.
$root = Split-Path $PSScriptRoot -Parent
if (!$GameDir) { throw 'Pass -GameDir "<GTA V folder>" or set GTAV_DIR.' }
if (Get-Process GTA5 -ErrorAction SilentlyContinue) { throw 'Close GTA V first.' }
$cfg = Get-Content (Join-Path $root 'build.json') -Raw | ConvertFrom-Json
$aside = Join-Path $GameDir ('scripts\_removed_' + ($cfg.name -replace '\W', '') + '_' + (Get-Date -Format yyyyMMdd_HHmmss))
$names = @($cfg.package.PSObject.Properties | ForEach-Object { $_.Name }) + @($cfg.runtime_files)
foreach ($n in $names) {
  if (!$n) { continue }
  $p = Join-Path $GameDir $n
  if (Test-Path $p) { $d = Join-Path $aside $n; New-Item -ItemType Directory -Force (Split-Path $d) | Out-Null; Move-Item $p $d -Force; "MOVED  $n" }
}
"UNINSTALL_OK (files kept in $aside)"
