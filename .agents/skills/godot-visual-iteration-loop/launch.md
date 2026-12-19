# Private bridge launch

## Check resources and build

Use one writer per port and one warm Godot instance for the trial. Count
actual app instances, including the user's, accounting for paired Windows
wrapper processes. Keep at most two active. Before starting another, require
over 6 GB free virtual memory, enough physical memory for the job and at
least 2,500 MiB free VRAM (4,500 MiB with watershed). Guard scratch jobs
too. Bound memory, execution time and cleanup. Track your own PIDs.

```powershell
nvidia-smi --query-gpu=memory.free,utilization.gpu --format=csv,noheader,nounits
Get-CimInstance Win32_OperatingSystem | Select-Object FreePhysicalMemory, FreeVirtualMemory
Get-Process Godot* -ErrorAction SilentlyContinue | Select-Object Id, ProcessName
```

Run from the active checkout. Separate simultaneous C# builds or game
instances into isolated worktrees with their own `bin`, `obj` and
`godot/.godot/mono`. Confirm changes are present before building. Touch
timestamps of copied C# files to avoid a stale incremental build. On a
fresh worktree restore packages with the first build. Use `--no-restore`
only after a successful restore.

```powershell
$wtGodot = (Resolve-Path godot).Path
$port = 19877 # Choose an unused port and a new scratch directory
if (Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue) { throw "Port in use" }
$scratch = "E:\temp_ms_$port"
New-Item -ItemType Directory -Path $scratch -ErrorAction Stop | Out-Null
$env:TEMP = $scratch
$env:TMP = $scratch
dotnet build godot/MikeSurvival.Godot.csproj
if ($LASTEXITCODE) { throw "Build failed" }
```

In a new worktree, reuse unchanged imports before starting Godot. When
testing asset imports keep the imported data isolated instead.

```powershell
$imports = Join-Path $wtGodot '.godot\imported'
$shared = 'E:\dev\MikeSurvival\godot\.godot\imported'
if ((Test-Path $shared) -and !(Test-Path $imports)) {
    New-Item -ItemType Directory -Force "$wtGodot\.godot" | Out-Null
    New-Item -ItemType Junction -Path $imports -Target $shared | Out-Null
}
```

For hydrology, use an isolated `--profile-cache-dir` and a verified copy
of the matching basin when possible. Keep the source cache intact. Check
seed, epoch, weather, format and solver inputs. Give cold variants distinct
empty directories. The profile flag also bypasses recent cell cache reuse.
Keep `.world_cache/recent` local. Never share writable caches between
experiments. Avoid `--no-world-cache` during visual iteration. Avoid
copying `basin_*.bin` for a run that skips watershed.

## Start at the working view

Choose starting coordinates, yaw, date and hour for the current task.
Use `--skip-watershed` only for trials independent of watershed state.
Remove it for any affected view. Append `--visual-replay` for a
[private replay](./visual-replay.md). Use `--no-play-assets` when testing
raw sources. Compare like modes and check the intended asset path on
integration. Pass game arguments after `--`.

```powershell
$godot = "E:\dev\tools\godot-4.7.2\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64_console.exe"
$launcher = (Resolve-Path .agents/skills/godot-visual-iteration-loop/windowed.gd).Path
$errorLog = "$scratch\stderr.log"
$game = "--live-bridge $port --profile-cache-dir $scratch\cache --skip-watershed --start-x 7750 --start-z -500 --yaw 55 --hour 15"
$cmdline = '--path "{0}" --windowed --resolution 1280x720 --script "{1}" --audio-driver Dummy -- {2}' -f $wtGodot,$launcher,$game
$cmdline | Set-Content "$scratch\launch.txt"
$process = Start-Process -FilePath $godot -ArgumentList $cmdline -RedirectStandardOutput "$scratch\stdout.log" -RedirectStandardError $errorLog -WindowStyle Hidden -PassThru
$base = "http://127.0.0.1:$port"
```

The [window script](./windowed.gd) sets the actual viewport before the
main scene loads. Flags alone can leave Godot at desktop resolution.
For a different size change both dimensions in a scratch copy and match
the command line. Watch stdout with a bounded wait, then check `GET /status`
for `window_mode`, `viewport_width_px`, `viewport_height_px`, `scale_3d`,
`taa`, `assets_baked`, loaded cells and relevant publication (in
`--snow-bench` mode `GET /status` returns a minimal subset without viewport or
watershed fields). A listening port alone says nothing about world readiness.
For water verify the real watershed and the visible wet blocks.

Batch captures in one command. Save new `.jpg` (JPEG) paths — required by
`review_queue.py`, `warm_pair.py`, and `visual_replay.py`, even though
`POST /screenshot` also accepts `.png` — together with launch settings, pose
requests and measured telemetry. Use `POST /screenshot` with a rendered-frame
settling interval. Avoid blind sleeps and scheduled
polls. On completion release any lease before shutting down your own
verified instance.

```powershell
Invoke-RestMethod -Method Post -Uri "$base/quit"
Wait-Process -Id $process.Id -Timeout 15 -ErrorAction SilentlyContinue
if (!$process.HasExited) { throw "Check owned instance before releasing its slot" }
```

Verify the game and wrapper exited and your listener closed. Never kill
another agent's or the user's process.
