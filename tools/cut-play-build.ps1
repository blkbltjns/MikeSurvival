<#
.SYNOPSIS
    Cuts an isolated, Release-speed playable snapshot of MikeSurvival that runs
    independently of active development in E:\dev\MikeSurvival.

.DESCRIPTION
    Builds MikeSurvival.slnx in Release, mirrors godot/ into -OutputDir (default:
    E:\dev\MikeSurvival-Play), installs the Release-optimized .NET assemblies so
    Godot launches ~10x faster than Debug, records BUILD_INFO.txt with the git
    commit, and writes a double-clickable Play-MikeSurvival.bat launcher.

.EXAMPLE
    .\tools\cut-play-build.ps1
.EXAMPLE
    .\tools\cut-play-build.ps1 -Launch
.EXAMPLE
    .\tools\cut-play-build.ps1 -ForceClosePlay -PrewarmCache
#>
[CmdletBinding()]
param(
    [string]$OutputDir = 'E:\dev\MikeSurvival-Play',
    [string]$GodotDir = 'E:\dev\tools\godot-4.7.2\Godot_v4.7.2-stable_mono_win64',
    [switch]$SkipBuild,
    [switch]$KeepCache,
    [switch]$PrewarmCache,
    [switch]$ForceClosePlay,
    [switch]$Launch
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$srcGodot = Join-Path $repoRoot 'godot'
$slnxPath = Join-Path $repoRoot 'MikeSurvival.slnx'
$playGodot = Join-Path $OutputDir 'godot'
$godotGui = Join-Path $GodotDir 'Godot_v4.7.2-stable_mono_win64.exe'
$godotConsole = Join-Path $GodotDir 'Godot_v4.7.2-stable_mono_win64_console.exe'

if (-not (Test-Path $godotGui)) {
    throw "Godot GUI executable not found at '$godotGui'. Pass -GodotDir to override."
}

# Check for any running playable instance pointing specifically at $playGodot (never touch dev Godot windows).
$escapedPlayGodot = [Regex]::Escape($playGodot)
$runningPlay = Get-CimInstance Win32_Process -Filter "Name LIKE 'Godot%'" -ErrorAction SilentlyContinue |
    Where-Object { $_.CommandLine -and $_.CommandLine -match $escapedPlayGodot }

if ($runningPlay) {
    if ($ForceClosePlay) {
        foreach ($p in $runningPlay) {
            Write-Host "Closing existing playable instance (PID $($p.ProcessId))..."
            Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue
        }
        Start-Sleep -Milliseconds 600
    } else {
        $pids = ($runningPlay | ForEach-Object { $_.ProcessId }) -join ', '
        throw "A playable MikeSurvival window is already running from '$playGodot' (PID: $pids). Close it first or pass -ForceClosePlay."
    }
}

if (-not $SkipBuild) {
    Write-Host "Building MikeSurvival (Release)..."
    & dotnet build $slnxPath -c Release --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build -c Release failed with exit code $LASTEXITCODE."
    }
}

$relBin = Join-Path $srcGodot '.godot\mono\temp\bin\Release'
if (-not (Test-Path (Join-Path $relBin 'MikeSurvival.Godot.dll'))) {
    throw "Release assemblies not found at '$relBin'. Run without -SkipBuild."
}

Write-Host "Syncing isolated playable copy to '$OutputDir'..."
New-Item -ItemType Directory -Force -Path $playGodot | Out-Null

$excludeDirs = @('.godot\mono\temp\obj', '.godot\mono\temp\bin\Release')
if (-not $KeepCache) {
    $excludeDirs += '.world_cache'
}

& robocopy $srcGodot $playGodot /MIR /XD $excludeDirs /NFL /NDL /NJH /NJS /NC /NS | Out-Null
if ($LASTEXITCODE -ge 8) {
    throw "robocopy failed with exit code $LASTEXITCODE."
}
$LASTEXITCODE = 0

# Place Release-optimized DLLs into the isolated copy's Debug load slot so Godot runs at full Release speed.
$playBin = Join-Path $playGodot '.godot\mono\temp\bin\Debug'
New-Item -ItemType Directory -Force -Path $playBin | Out-Null
Copy-Item -Path (Join-Path $relBin '*') -Destination $playBin -Recurse -Force

# Record build provenance.
$gitCommit = (& git -C $repoRoot rev-parse --short HEAD 2>$null)
$gitBranch = (& git -C $repoRoot rev-parse --abbrev-ref HEAD 2>$null)
$gitDirty = if ((& git -C $repoRoot status --porcelain 2>$null)) { 'dirty' } else { 'clean' }
$buildInfo = @"
MikeSurvival Isolated Playable Build
Built:   $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz')
Branch:  $gitBranch
Commit:  $gitCommit ($gitDirty)
Source:  $repoRoot
Runtime: Release-optimized .NET assemblies
"@
Set-Content -Path (Join-Path $OutputDir 'BUILD_INFO.txt') -Value $buildInfo -Encoding Ascii

# Write double-clickable launcher.
$batPath = Join-Path $OutputDir 'Play-MikeSurvival.bat'
$bat = @"
@echo off
title MikeSurvival (Playable Build)
start "" "$godotGui" --path "$playGodot" %*
"@
Set-Content -Path $batPath -Value $bat -Encoding Ascii

if ($PrewarmCache) {
    if (-not (Test-Path $godotConsole)) {
        throw "Godot console executable not found at '$godotConsole' for -PrewarmCache."
    }
    Write-Host "Pre-warming startup world cache (port 19879)..."
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $proc = Start-Process -FilePath $godotConsole -ArgumentList '--path', $playGodot, '--', '--live-bridge=19879', '--hour=10.0', '--weather=clear' -PassThru
    try {
        $ready = $false
        while ($sw.Elapsed.TotalSeconds -lt 180) {
            Start-Sleep -Seconds 2
            if ($proc.HasExited) { break }
            try {
                $st = Invoke-RestMethod -Uri 'http://127.0.0.1:19879/status' -TimeoutSec 2
                if ($st) {
                    $ready = $true
                    Write-Host "Cache warmed in $([Math]::Round($sw.Elapsed.TotalSeconds, 1))s (fps=$($st.fps), chunks=$($st.loaded_chunks))."
                    break
                }
            } catch {}
        }
        if (-not $ready) {
            throw "Cache pre-warm timed out or exited early (exited=$($proc.HasExited))."
        }
        try {
            Invoke-RestMethod -Method Post -Uri 'http://127.0.0.1:19879/quit' -Body '{}' -ContentType 'application/json' -TimeoutSec 3 | Out-Null
        } catch {}
    } finally {
        Start-Sleep -Milliseconds 800
        if ($proc -and -not $proc.HasExited) {
            Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
        }
    }
}

Write-Host ""
Write-Host "Playable build ready: $batPath"
Write-Host "Build info:           $(Join-Path $OutputDir 'BUILD_INFO.txt')"

if ($Launch) {
    Start-Process -FilePath $godotGui -ArgumentList '--path', $playGodot
}
