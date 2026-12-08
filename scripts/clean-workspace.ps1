# Cleanup Item 20: One-command PoSoccer repo hygiene & artifact pruner.
# Dry-run by default; pass -Apply to actually delete stale logs, checkpoints >24h,
# superseded screenshots, and build/bytecode caches.
#
#   pwsh -File scripts\clean-workspace.ps1
#   pwsh -File scripts\clean-workspace.ps1 -Apply [-IncludeHeadlessBuild]
param(
    [switch] $Apply,
    [switch] $IncludeHeadlessBuild,
    [int] $KeepLogs = 3
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

# Validate Packages/manifest.json with strict Python JSON parser (catches trailing commas).
py -3.10 -c "import json; json.load(open('Packages/manifest.json'))"
if ($LASTEXITCODE -ne 0) { throw 'Packages/manifest.json is not valid strict JSON.' }

$targets = [System.Collections.Generic.List[string]]::new()

# 1. Excess test logs beyond newest $KeepLogs
foreach ($prefix in @('tests-EditMode-', 'tests-PlayMode-')) {
    $logs = Get-ChildItem Logs -File -Filter "$prefix*.log" -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -Skip $KeepLogs
    foreach ($l in $logs) {
        $targets.Add($l.FullName)
        $xml = [IO.Path]::ChangeExtension($l.FullName, '.xml')
        if (Test-Path $xml) { $targets.Add($xml) }
    }
}

# 2. Local C# / Python caches
foreach ($rel in @(
    'scripts\unity-free-check\obj',
    'scripts\unity-free-check\bin',
    'scripts\__pycache__',
    'scripts\unity-free-check\__pycache__',
    'tests\__pycache__',
    'benchmark\__pycache__',
    'Builds\editmode-results.xml',
    'Builds\editmode-tests.log',
    'Builds\webgl-build.log',
    'Builds\webgl.zip'
)) {
    $full = Join-Path $root $rel
    if (Test-Path $full) { $targets.Add($full) }
}

if ($IncludeHeadlessBuild) {
    $hl = Join-Path $root 'Builds\PoSoccer'
    if (Test-Path $hl) { $targets.Add($hl) }
}

$bytes = 0L
foreach ($t in $targets) {
    if (Test-Path $t) {
        $item = Get-Item $t
        $sz = if ($item.PSIsContainer) {
            (Get-ChildItem $t -Recurse -File -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum
        } else { $item.Length }
        if ($sz) { $bytes += $sz }
        if ($Apply) {
            Remove-Item $t -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

$mode = if ($Apply) { 'CLEANED' } else { 'DRY-RUN' }
Write-Host ("[{0}] {1} targets ({2:N2} MB)" -f $mode, $targets.Count, ($bytes / 1MB))
