param(
  [string]$GameDir = $env:GTAV_DIR,          # GTA V folder: only read, for compile-time references
  [string]$ShvdnEnhancedDir = $env:SHVDN_ENHANCED # optional: folder with SHVDN Enhanced ScriptHookVDotNet3.dll + ScriptHookVDotNet.dll (the .asi), compile-only check
)
$ErrorActionPreference = 'Stop'
# Builds every assembly listed in build.json with warnings treated as errors, runs the test benches,
# checks the script entry types by reflection and writes build\BUILD_REPORT.txt with SHA-256 hashes.
# Nothing is written outside this repository.
$root = Split-Path $PSScriptRoot -Parent
$cfg = Get-Content (Join-Path $root 'build.json') -Raw | ConvertFrom-Json
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$out = Join-Path $root 'build'
New-Item -ItemType Directory -Force $out | Out-Null
$report = New-Object System.Collections.Generic.List[string]
function Note([string]$s) { $report.Add($s); Write-Host $s }
function Expand([object[]]$patterns) {
  $list = @()
  foreach ($p in $patterns) { $list += @(Get-ChildItem (Join-Path $root $p) -ErrorAction Stop | Sort-Object Name | ForEach-Object { $_.FullName }) }
  if ($list.Count -eq 0) { throw "no file matches $patterns" }
  return $list
}
function Ref([string]$name) {
  foreach ($dir in @((Join-Path $root 'ref'), $GameDir, (Join-Path $GameDir 'scripts'), (Join-Path $GameDir 'plugins'), (Join-Path $GameDir 'plugins\LSPDFR'))) {
    if ($dir -and (Test-Path (Join-Path $dir $name))) { return (Join-Path $dir $name) }
  }
  throw "Reference $name not found: pass -GameDir `"<GTA V folder>`" (it must contain $name)"
}
function Csc([string]$target, [string]$dest, [object[]]$sources, [object[]]$refs, [string[]]$extra) {
  $args = @('/nologo', '/preferreduilang:en-US', '/optimize+', '/warn:4', '/platform:x64', "/target:$target", "/out:$dest",
    '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Xml.dll', '/r:System.Xml.Linq.dll')
  foreach ($r in $refs) { $args += "/r:$r" }
  if ($extra) { $args += $extra }
  $res = & $csc ($args + $sources) 2>&1
  $code = $LASTEXITCODE
  foreach ($l in $res) { $report.Add([string]$l) }
  return @{ ok = ($code -eq 0); warn = @($res | Where-Object { $_ -match 'warning CS' }).Count; lines = $res }
}
try {
  if (!(Test-Path $csc)) { throw '.NET Framework 4 compiler not found' }
  if (!$GameDir) { throw 'Pass -GameDir "<GTA V folder>" or set GTAV_DIR (read-only, for ScriptHookVDotNet3.dll)' }
  Note "BUILD $($cfg.name) $($cfg.version)  $(Get-Date -Format s)"
  foreach ($a in $cfg.assemblies) {
    $dest = Join-Path $out ($a.name + $(if ($a.target -eq 'library') { '.dll' } else { '.exe' }))
    $refs = @($a.refs | ForEach-Object { if ($_ -like 'build/*') { Join-Path $root $_ } else { Ref $_ } })
    $r = Csc $a.target $dest (Expand $a.sources) $refs $a.extra
    if (!$r.ok) { throw "compilation failed: $($a.name)" }
    if ($r.warn -gt 0) { throw "$($r.warn) compiler warning(s): $($a.name)" }
    Note "COMPILED $($a.name) (0 warnings)"
  }
  $post = Join-Path $PSScriptRoot 'build.post.ps1'
  if (Test-Path $post) { & $post -Root $root -Out $out -GameDir $GameDir | ForEach-Object { Note ([string]$_) }; if ($LASTEXITCODE) { throw 'post-build step failed' } }
  foreach ($t in $cfg.tests) {
    $exe = Join-Path $out ($t.name + '.exe')
    $r = Csc 'exe' $exe (Expand $t.sources) @() $null
    if (!$r.ok -or $r.warn -gt 0) { throw "test bench $($t.name) does not compile cleanly" }
    $res = & $exe 2>&1
    $code = $LASTEXITCODE
    foreach ($l in $res) { $report.Add([string]$l) }
    $res | Select-Object -Last 3 | ForEach-Object { Write-Host "  $_" }
    if ($code -ne 0) { throw "test bench $($t.name) failed" }
    Note "TESTS_PASSED $($t.name)"
  }
  if ($cfg.script_types) {
    [void][Reflection.Assembly]::LoadFrom((Ref 'ScriptHookVDotNet3.dll'))
    foreach ($s in $cfg.script_types) {
      $asm = [Reflection.Assembly]::LoadFrom((Join-Path $out ($s.assembly + '.dll')))
      $type = $asm.GetType($s.type)
      $b = $type; while ($b -and $b.FullName -ne 'GTA.Script') { $b = $b.BaseType }
      if (!$b) { throw "reflection: $($s.type) is not a GTA.Script" }
      Note "REFLECTION_OK $($s.type)"
    }
  }
  if ($ShvdnEnhancedDir) {
    $enh = Join-Path $out 'enhanced-check'
    New-Item -ItemType Directory -Force $enh | Out-Null
    foreach ($a in @($cfg.assemblies | Where-Object { $_.refs -contains 'ScriptHookVDotNet3.dll' })) {
      $refs = @($a.refs | ForEach-Object { if ($_ -eq 'ScriptHookVDotNet3.dll') { (Join-Path $ShvdnEnhancedDir 'ScriptHookVDotNet3.dll'); (Join-Path $ShvdnEnhancedDir 'ScriptHookVDotNet.dll') } elseif ($_ -like 'build/*') { Join-Path $root $_ } else { Ref $_ } })
      $r = Csc $a.target (Join-Path $enh ($a.name + '.dll')) (Expand $a.sources) $refs $a.extra
      $errs = @($r.lines | Where-Object { $_ -match 'error CS' } | ForEach-Object { ($_ -replace '^.*error ', '') } | Sort-Object -Unique)
      if ($r.ok) { Note "ENHANCED_COMPILE_OK $($a.name)" } else { Note "ENHANCED_COMPILE_FAIL $($a.name) $($errs.Count) error(s)"; $errs | Select-Object -First 15 | ForEach-Object { Note "  $_" } }
    }
  }
  Get-ChildItem $out -File | Where-Object { $_.Extension -in '.dll', '.exe' } | ForEach-Object { Note ('SHA256 {0} {1}' -f $_.Name, (Get-FileHash $_.FullName -Algorithm SHA256).Hash) }
  Note 'BUILD_OK'
  $report | Set-Content (Join-Path $out 'BUILD_REPORT.txt') -Encoding UTF8
  exit 0
} catch {
  Note "BUILD_FAILED $_"
  $report | Set-Content (Join-Path $out 'BUILD_REPORT.txt') -Encoding UTF8
  exit 1
}
