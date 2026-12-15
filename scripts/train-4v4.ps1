# 4v4 training, phases A (baseline) and B (pilot) - 2026-12-14.
#
#   pwsh -ExecutionPolicy Bypass -File scripts/train-4v4.ps1
#   pwsh -ExecutionPolicy Bypass -File scripts/train-4v4.ps1 -SkipBaseline   # pilot only
#
# The game became 4v4 only on 2026-12-14 and no brain had ever trained above 2v2. Everything
# here runs with POSOCCER_GAME_PITCH=1, so training and grading use the pitch the game gives
# a 4v4 (Agent_PitchSizing: about 18 x 36 m, goal about 3.6 m), not the authored 36 x 54 m.
#
#   A. Grade every brain the game fields, plus MANZI, at -Squad 4 (a squad of four copies of
#      the brain against four bot v1), and bot vs bot at -Squad 4: the "before" numbers.
#   B. MAYA, JOSH, MANZI (the only characters whose checkpoints survive) train 10M each at
#      4v4 from their own p51bot (Training/TRAIN_<NAME>_p52team4.yaml), in parallel. Each
#      worker deploys its brain when its trainer exits (update-model.ps1).
#   C. Rebuild the player and grade the three again at -Squad 4, against their phase-A grade.
#
# A brain that grades worse after B is NOT reverted here: compare, then restore it from git
# (Assets/_Project/RL_Models/<Name>_v01/<NAME>.onnx) if needed.
#
# Logs to docs/<yyyyMMdd>/train-4v4.log; grades to docs/<yyyyMMdd>/grades/. The Unity editor
# must be closed.
param(
    [string[]]$BaselineProfiles = @("NICK", "DUPEE", "KIM", "BRENDAN", "MAYA", "MATT", "JH", "JOSH", "MANZI"),
    [string[]]$PilotProfiles = @("MAYA", "JOSH", "MANZI"),
    [int]$GradeEpisodes = 350,
    [string]$PilotTag = "p52team4",
    [string]$InitTag = "p51bot",
    [switch]$SkipBaseline
)

$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent

$day = Get-Date -Format "yyyyMMdd"
$docDir = Join-Path $root "docs\$day"
New-Item -ItemType Directory -Force -Path (Join-Path $docDir "grades") | Out-Null
$logPath = Join-Path $docDir "train-4v4.log"

function Log([string]$message) {
    $line = "{0}  {1}" -f (Get-Date -Format "yyyy-MM-dd HH:mm:ss"), $message
    Add-Content -Path $logPath -Value $line
    Write-Host $line
}

# One 4v4 grade on the game pitch. Returns "win stale" or $null.
function Invoke-Grade([string]$runId, [string]$profileName, [switch]$Baseline) {
    $arguments = @{ RunId = $runId; Episodes = $GradeEpisodes; Squad = "4"; TimeoutMin = 90 }
    if ($Baseline) { $arguments.Baseline = $true } else { $arguments.Profile = $profileName }
    & "$PSScriptRoot\evaluate.ps1" @arguments *>&1 | Select-Object -Last 3 | ForEach-Object { Log "   $_" }
    $tag = if ($Baseline) { "baseline" } else { $runId }
    $json = Join-Path $root "results\eval\${tag}_squad4.json"
    if (-not (Test-Path $json)) {
        Log "WARNING: no grade JSON for $runId ($json)"
        return
    }
    Copy-Item $json (Join-Path $docDir "grades\${runId}_squad4_$GradeEpisodes.json") -Force
    $grade = Get-Content $json -Raw | ConvertFrom-Json
    $episodes = [Math]::Max(1, $grade.episodes)
    Log ("   {0}: {1:P1} wins, {2:P1} losses, {3:P1} stale over {4} episodes (4v4, game pitch)" -f `
        $runId, ($grade.blueWins / $episodes), ($grade.redWins / $episodes), ($grade.stalemates / $episodes), $grade.episodes)
}

# build-headless.ps1 throws "no new artifact" when Unity had nothing to rebuild. That is
# fine only if the player is already newer than every runtime input (the preflight rule);
# anything else is a real failure.
function Build-Player {
    try {
        & "$PSScriptRoot\build-headless.ps1" | Out-Null
    }
    catch {
        if ($_.Exception.Message -notmatch 'no new artifact') { throw }
        $dataDir = Join-Path $root "Builds\PoSoccer\PoSoccer_Data"
        $built = @(Get-ChildItem $dataDir -Filter "*.assets") + @(Get-ChildItem (Join-Path $dataDir "Managed") -Filter "*.dll") |
            Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
        $newer = Get-ChildItem (Join-Path $root "Assets") -Recurse -File -Include *.cs, *.unity, *.asset, *.onnx, *.prefab, *.physicsMaterial2D |
            Where-Object { $_.FullName -notmatch '\\(Editor|Tests)\\' -and $_.LastWriteTimeUtc -gt $built.LastWriteTimeUtc } |
            Select-Object -First 3
        if ($newer) { throw "Build failed and the player is stale: $($newer.FullName -join ', ')" }
        Log "   player already up to date (nothing to rebuild)"
    }
}

# Waits for this tag's worker shells (train-parallel re-invokes itself per profile).
function Wait-Workers([string]$tag) {
    Start-Sleep -Seconds 20
    $lastNote = Get-Date
    while ($true) {
        $workers = @(Get-CimInstance Win32_Process -Filter "Name='pwsh.exe'" |
            Where-Object { $_.CommandLine -match '-WorkerProfile' -and $_.CommandLine -match "-Tag $tag\b" })
        if ($workers.Count -eq 0) { break }
        if (((Get-Date) - $lastNote).TotalMinutes -ge 30) {
            foreach ($file in Get-ChildItem (Join-Path $root "results") -Filter "train_soccer_${tag}_*.log") {
                $step = Select-String -Path $file.FullName -Pattern 'Step: \d+' | Select-Object -Last 1
                if ($step) { Log ("   [$tag] " + $step.Line.Trim()) }
            }
            $lastNote = Get-Date
        }
        Start-Sleep -Seconds 60
    }
    & "$PSScriptRoot\cleanup-training.ps1" | Out-Null
}

$editor = Get-CimInstance Win32_Process -Filter "Name='Unity.exe'" |
    Where-Object { $_.CommandLine -match [regex]::Escape($root) -and $_.CommandLine -notmatch '-batchmode' }
if ($editor) { throw "The Unity editor has this project open (PID $($editor.ProcessId)). Close it first." }

$env:POSOCCER_GAME_PITCH = "1"
try {
    Log "4v4 start: baseline $(if ($SkipBaseline) { 'skipped' } else { $BaselineProfiles -join ',' }); pilot $($PilotProfiles -join ',') from own $InitTag"
    Log "build player"
    Build-Player

    if (-not $SkipBaseline) {
        Log "A. baseline grades at 4v4 over $GradeEpisodes episodes"
        Invoke-Grade "base4v4_bot" "" -Baseline
        foreach ($name in $BaselineProfiles) {
            Invoke-Grade "base4v4_$($name.ToLower())" $name
        }
    }

    Log "B. pilot: $($PilotProfiles -join ',') 10M each at 4v4 (tag $PilotTag)"
    & "$PSScriptRoot\train-parallel.ps1" -Tag $PilotTag -Profiles $PilotProfiles -InitFromTag $InitTag -Squad "4" -AllowStale | Out-Null
    Wait-Workers $PilotTag

    # A trainer that died must stop the run here: grading would otherwise rebuild the
    # player and grade the OLD brains under the new run names (seen 2026-12-14).
    $failed = @()
    foreach ($name in $PilotProfiles) {
        $runLog = Join-Path $root "results\train_soccer_${PilotTag}_$($name.ToLower()).log"
        $exit = Select-String -Path $runLog -Pattern 'mlagents-learn exited with code (\d+)' -ErrorAction SilentlyContinue |
            Select-Object -Last 1
        $steps = Select-String -Path $runLog -Pattern 'Step: (\d+)' -ErrorAction SilentlyContinue | Select-Object -Last 1
        if (-not $steps -or ($exit -and $exit.Matches[0].Groups[1].Value -ne "0")) { $failed += $name }
    }
    if ($failed.Count -gt 0) {
        Log "ERROR: training failed for $($failed -join ',') - see results\train_soccer_${PilotTag}_*.log(.err). Not grading."
        exit 1
    }

    Log "C. rebuild player and grade the pilot at 4v4 over $GradeEpisodes episodes"
    Build-Player
    foreach ($name in $PilotProfiles) {
        Invoke-Grade "soccer_${PilotTag}_$($name.ToLower())" $name
    }
    Log "4v4 done"
}
finally {
    $env:POSOCCER_GAME_PITCH = ""
}
