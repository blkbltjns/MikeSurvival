---
name: godot-visual-iteration-loop
description: >-
  Autonomous headless visual-iteration playbook for MikeSurvival subagents:
  isolated Workspace: "share" worktrees, .godot/imported junctions and
  gpu_watershed_v1.bin reuse, GPU VRAM hygiene, persistent --live-bridge shader
  hot-reload without Godot restarts, a fresh reviewer for each screenshot
  with clickable screenshot links, and verified Rockies biome coordinates. Use
  whenever a subagent iterates on 3D visuals, shaders, lighting, weather, or
  terrain placement. (For interactive sessions where the user watches a visible
  window, use live-godot-visual-tuning.)
---

# Godot Visual Iteration Loop (Autonomous Subagents)

> **Warning — slow tests.** Validate visual changes with a Godot build and
> a capture of the affected scene. Avoid launching the entire model suite.
> For simulation changes, follow [test selection](../../../design/dev-plan.md#test-selection).

Iterate on MikeSurvival 3D visuals in parallel without DLL locks, cold-boot
stalls, or VRAM exhaustion.

## 1. Isolated Parallel Workspaces (`Workspace: "share"`)

- Always launch parallel C#/Godot subagents with `Workspace: "share"` so each
  agent has isolated `bin/`, `obj/`, and `godot/.godot/mono/` DLLs (zero
  MSBuild or Godot DLL file locks across agents).
- **Junction `godot\.godot\imported`** from the main repo before launching Godot
  so it skips asset re-imports:

  ```powershell
  $mainRepo = "e:\dev\MikeSurvival"
  $wtGodot = "<worktree>\godot"
  New-Item -ItemType Directory -Force "$wtGodot\.godot" | Out-Null
  if (-not (Test-Path "$wtGodot\.godot\imported")) {
      cmd /c mklink /J "$wtGodot\.godot\imported" "$mainRepo\godot\.godot\imported"
  }
  ```

- **First C# build must restore:** Fresh `Workspace: "share"` worktrees do
  not contain gitignored `obj/project.assets.json`. Run
  `dotnet build godot/MikeSurvival.Godot.csproj` (allowing NuGet restore) on
  the first build—never pass `--no-restore` on build #1; use `--no-restore`
  only on subsequent builds.
- **Protect `C:` space & caches (`gpu_watershed_v1.bin` + `basins/`):**
  - **Never copy `gpu_watershed_v1.bin` onto `C:` when using `--skip-watershed`** (not loaded when watershed is skipped; saves `105 MB`/worktree on `C:`).
  - **Set `$env:TEMP` and `$env:TMP` to `E:\temp_ms_<port>` upfront on launch** (never restart Godot mid-run to relocate temp dirs).
  - **MSBuild timestamp trap:** If copying any `.cs` file from the main repo into a worktree, ALWAYS touch its timestamp (`(Get-Item $dst).LastWriteTime = Get-Date`) so `dotnet build` never silently skips recompiling it. Better yet, land shared C# flags on the base branch BEFORE creating `Workspace: "share"` worktrees.
  - Never pass `--no-world-cache` (forces a `~9.5 min` GPU watershed recompute). Only copy `gpu_watershed_v1.bin` for full-watershed runs, and junction `godot\.world_cache\basins` so worktrees skip `2–5 min` Stage B sub-basin recomputes on first teleport. Leave `godot\.world_cache\recent\` local/empty (delete `cells.bin`/`far_ring.bin` or bump `WorldStartupCache.FormatVersion` if cell/far-ring generation changes).

  ```powershell
  $wtCache = "$wtGodot\.world_cache"
  $needsWatershed = $false # Set $true ONLY for hydrology/water/puddle runs
  New-Item -ItemType Directory -Force $wtCache | Out-Null
  if ($needsWatershed -and -not (Test-Path "$wtCache\gpu_watershed_v1.bin") -and (Test-Path "$mainRepo\godot\.world_cache\gpu_watershed_v1.bin")) {
      Copy-Item "$mainRepo\godot\.world_cache\gpu_watershed_v1.bin" "$wtCache\gpu_watershed_v1.bin"
  }
  if (-not (Test-Path "$wtCache\basins") -and (Test-Path "$mainRepo\godot\.world_cache\basins")) {
      cmd /c mklink /J "$wtCache\basins" "$mainRepo\godot\.world_cache\basins"
  }
  ```

## 2. Concurrency & Resource Cap (CRITICAL)

- Even WITH `--skip-watershed`, each Godot instance consumes **`2–6 GB` RAM** (StageA-L9 + Stage B + FarRing) + **`~1.5–2 GB` VRAM** and heavy GPU load. Running 4–6 concurrently causes `std::bad_alloc`, `NVVM OOM`, `100%` GPU saturation, and `5x` slower boots.
- **Strictly cap concurrent Godot instances at `2` max** (orchestrator runs 2-agent waves or gates launch until active Godot process pairs `<= 1` AND `FreeVirtualMemory > 6 GB` AND `nvidia-smi` free VRAM `>= 2,500 MiB`).
- **Full-watershed runs (hydrology/water/puddle runs only):** Require `>= 4,500 MiB` free VRAM (`~3.5–4.5 GB`/instance, max `2` concurrent).

  ```powershell
  nvidia-smi --query-gpu=memory.free,utilization.gpu --format=csv,noheader,nounits
  $os = Get-CimInstance Win32_OperatingSystem
  "FreeVirtualMemory_GB=$([math]::Round($os.FreeVirtualMemory/1MB, 2)) GodotCount=$(@(Get-Process Godot* -ErrorAction SilentlyContinue).Count)"
  ```

- **NEVER pass `--fullscreen`.** This project defaults to fullscreen. On Windows, Godot 4.7.2 may still render at desktop resolution with both `--windowed` and `--resolution`. Use the small [windowed scene launcher](./windowed.gd) from this skill to set the window before loading the project's configured scene. Confirm `window_mode`, `viewport_width_px` and `viewport_height_px` from `GET /status` before measuring or comparing shots. Match resolution and render scale across rounds.
- **ALWAYS put `--` before game CLI args and include `--skip-watershed`** for non-hydrology visuals:
  - Exact required syntax:
    `--path "<worktree>\godot" --windowed --resolution 1280x720 --script "<absolute-path-to-windowed.gd>" -- --live-bridge <port> --skip-watershed`
  - `--skip-watershed` skips 2 m GPU watershed initialization and background L7 spinup while keeping terrain (`TerrainWorld` + `TerrainStreamer3D`), trees/foliage, snowpack, sky/clouds, and precipitation fully active. (For `--showcase-script` JSONs, `"skip_watershed": true` has the same effect.)
- **Own-port shutdown only:** Always send `POST /quit` to your own `--live-bridge` port when finished. Never kill user or other agents' Godot PIDs.

## 3. Fast Live-View Execution (`--live-bridge`, 5–10 min Loop)

Keep **one** warm Godot instance open on a unique `--live-bridge <port>` per agent instead of cold-booting each round (strictly capped at **2 concurrent** Godot instances max).

- **Boot directly at your first target coordinates** via `--start-x <X> --start-z <Z> --yaw <deg>` alongside `--live-bridge <port> --skip-watershed` to skip an expensive initial cross-map teleport, and set `$env:TEMP` / `$env:TMP` to `E:\temp_ms_<port>` upfront on launch.

```powershell
$godot = "E:\dev\tools\godot-4.7.2\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64_console.exe"
$port = 19877
$env:TEMP = "E:\temp_ms_$port"; $env:TMP = "E:\temp_ms_$port"
New-Item -ItemType Directory -Force $env:TEMP | Out-Null
$launcher = (Resolve-Path "$wtGodot\..\.agents\skills\godot-visual-iteration-loop\windowed.gd").Path
$godotProcess = Start-Process -FilePath $godot -ArgumentList "--path `"$wtGodot`" --windowed --resolution 1280x720 --script `"$launcher`" --audio-driver Dummy -- --live-bridge $port --skip-watershed --no-llm --start-x 7750 --start-z -500 --yaw 55 --hour 15" -RedirectStandardOutput "$env:TEMP\godot_$port.log" -RedirectStandardError "$env:TEMP\godot_${port}_err.log" -WindowStyle Hidden -PassThru
$godotPid = $godotProcess.Id
```

- **Bounded startup wait:** Never spam `schedule` timers or `Start-Sleep` loops—wait for `GET http://127.0.0.1:$port/status` in one clean PowerShell command with `NotificationTimeoutSeconds: 90`, then iterate live.
- **Never use `schedule` timers to wait for Godot shutdown or boot:** After `POST /quit`, wait inline with `Wait-Process -Id $godotPid -Timeout 15 -ErrorAction SilentlyContinue` (returns immediately in ~1–2 s instead of wasting 30–60 s or going silently idle).
- **Batch round captures:** Batch all `/teleport` + `/screenshot` calls for a round into **ONE single PowerShell command** (never 6 separate tool calls).
- **Always save `.jpg` (NOT `.png`):** `.png` files are `5–10x` larger and slower to encode/read (`POST /screenshot` `{"path": "<persisted_jpg>", "frames": 12}`, `~1 s`).
- If the view is obstructed, take at most one framing check. Then capture the round and use the screenshot review in §4.

- **Shader GLSL hot-reload (`< 100 ms`):** `GET /shader/code?target=<name>` and
  `POST /shader/code` with `{"target": "<name>", "path": "<abs_or_res_or_rel_path>"}`,
  `{"target": "<name>", "reload_from_disk": true}`, or `{"target": "<name>", "code": "..."}`.
  The endpoint automatically resolves and recursively inlines `#include "res://..."`
  and relative `#include` directives straight from disk—edit the real
  `.gdshader`/`.gdshaderinc` files in your worktree and hot-reload in `< 100 ms`
  with zero manual inlining and zero Godot restarts.
- **Uniform hot-reload:** `POST /shader/set` (`{"target": "<name>", "param": "...", "value": ...}`).
- **Registered shader targets:** `terrain`, `sky`, `cloud_shadow`,
  `precipitation_3d`, `spindrift_3d`, `snow_deform`, `snow_clods`, `water`
  (`hydrology_water`, `hydrology_stream`), `wet_river_rock`, `ground_seam_back`,
  `ground_seam_double`, `foliage_fade`, `aspen_leaf`, `deciduous_shrub`,
  `grass_seasonal`, `wildflower_seasonal`.
- **Camera / time / weather reposition:** `POST /teleport` (`x`, `z`, `yaw`,
  `pitch`, `doy`, `hour`, `weather`, `hide_avatar`, `hide_hud`, `rebuild_all`).
- **Backport & rebuild last:** After visual iteration, backport the selected
  shader/uniform edits into C#/`.gdshader` source files. Run
  `dotnet build godot/MikeSurvival.Godot.csproj --no-restore` after
  `POST /quit` releases `MikeSurvival.Godot.dll`. Only rebuild mid-loop when a
  C#-side geometry or placement change is required.

## 4. Independent screenshot review

1. Before editing shaders, the author inspects the baseline, user-provided
   photos and relevant `references/colorado/` sheets independently.
2. Save each round's JPEGs in a persistent directory. Use neutral filenames
   for review so the screenshot path gives no hints.
3. For each individual screenshot in each round, spawn one fresh read-only
   reviewer with `fork_turns='none'` and a neutral task name. Never reuse a
   reviewer or bundle images. Use parallel slots when available.
4. Give the reviewer only that screenshot (or its bare path) and exactly this
   question, with no other instructions.

   > Tell me what doesn’t look realistic.

   Keep prior frames, reference photos, code, goals, hypotheses and previous
   feedback out of the review. Leave both the subject and form of the
   response entirely to the reviewer.
5. The author considers the observations, adjusts the visuals as warranted
   and captures a new round with fresh reviewers. Stop after at most four
   progressive cycles, or earlier if approaching the user's quota limit.
6. Include clickable `file:///` links to every reviewed screenshot in the final report.
