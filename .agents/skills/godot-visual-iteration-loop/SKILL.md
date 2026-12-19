---
name: godot-visual-iteration-loop
description: >-
  Autonomously improve or verify any Godot scene in MikeSurvival using a fast
  warm-session single-subject loop. Use for private captures, visual diagnosis,
  live shader/material hot-reloads, C#/mesh rounds, isolated blind reviews, and
  milestone verification.
---

# Godot Visual Iteration Loop

Use this `<= 5 min/round` warm-session process for autonomous visual passes. For
a user watching the window, use
[live-godot-visual-tuning](../live-godot-visual-tuning/SKILL.md). For full HTTP
bridge routes, targets, and asset slots, see
[bridge-api.md](../live-godot-visual-tuning/bridge-api.md).

## 1. Scope & stateful Author–Auditor pair

Work **one visual subject type at a time** (e.g., Trees, Water, Ground, Rocks,
Snow & Atmosphere) for **up to 5 rounds per type**, stopping early only when
genuinely photographic. Use normal subagents (`invoke_subagent` /
`send_message`); never use `swarm`.

1. **Strictly 1 Author + 1 independent read-only Auditor per subject type:**
   The Author inspects live code, shaders, `.gdshaderinc` includes, material
   bindings, and `design/*.md`, then **directly spawns** its own read-only
   Auditor (`invoke_subagent`) and iterates via `send_message` until the
   Auditor returns exact `APPROVED (ZERO OBJECTIONS)` before **any** edit (code,
   shaders, assets, docs, or skills).
2. **Read-only diagnostic scratch scripts allowed:** During planning and
   auditing, both Author and Auditor keep all repository files untouched and
   may run read-only diagnostic scratch scripts (Python/PowerShell for GLB
   normals/charts, texture RGB/alpha stats, shader math, or image stats/crops)
   strictly inside the conversation's `scratch/` directory; delete temporary
   scripts when done.
3. **Stateful across Rounds 1–5:** Reuse the exact same `(Author, Auditor)` pair
   via `send_message` across all rounds of that subject type so both retain
   domain, code, and prior-round history. Spawn a fresh pair only when moving
   to a new subject type.
4. **Audit checklist:** Verify against live files on disk, `AGENTS.md`,
   `godot/Shaders/AGENTS.md`, real physics & 1:1 scale (`[D]` for
   unanchorable choices), observer independence, strict `MikeSurvival.Units`,
   flat `godot/Shaders/` (`#include` depth `<= 3`, 0 cycles/orphans/diamonds),
   no inline C# shaders, uniform/UV/material contracts, GLSL derivative/shadow
   safety, format-version bumps, and timeless `design/*.md` sync.

## 2. Warm single-instance Godot loop (`<= 5 min/round`)

Check running processes (`Get-Process Godot*`) and free GPU/system memory
before launch; run **at most one** Godot instance at a time (never kill a
user-owned window).

Launch **one** warm window per subject type with stdout/stderr redirected so
`0` stderr bytes can be verified:

```powershell
$godot = "E:\dev\tools\godot-4.7.2\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64_console.exe"
$launcher = (Resolve-Path .agents/skills/godot-visual-iteration-loop/windowed.gd).Path
$cache = "E:\temp_ms_v48_cache" # Reuse versioned outside-repo cache while DiskCacheVersion is unchanged
$cmdline = '--path "godot" --windowed --resolution 1280x720 --script "{0}" --audio-driver Dummy -- --no-play-assets --live-bridge 19890 --profile-cache-dir "{1}" --start-x <x> --start-z <z> --yaw <yaw> --hour <hour>' -f $launcher,$cache
Start-Process -FilePath $godot -ArgumentList $cmdline -RedirectStandardOutput "$scratch\stdout.log" -RedirectStandardError "$scratch\stderr.log" -WindowStyle Hidden -PassThru
```

- Reuse `E:\temp_ms_v48_cache\` (`E:\temp_ms_v<DiskCacheVersion>_cache\` when
  `DiskCacheVersion` in
  [design/dev-plan.md#format-versions](../../../design/dev-plan.md#format-versions)
  is unchanged) for watershed subjects (spring `doy=121` warm-up can take up
  to ~1200 s; use `--skip-watershed` only when watershed state is irrelevant).
- Poll `GET http://127.0.0.1:19890/status` for world/cell/water readiness and
  verify camera elevation above terrain before capturing.
- **Keep this single warm Godot instance alive** across shader/material rounds.

### Path A — Shader / material rounds (~2–3 min)

1. Apply approved edits to repo shaders/materials and hot-reload live into the
   warm session via `POST /shader/code`, `POST /shader/set`, or
   `POST /asset/material` (`< 1 s`, zero restart, zero BC7 bake).
2. Capture **only the 4–6 targeted hero + regression-guard shots** via
   `POST /teleport` + `POST /screenshot` (`frames: 8–10`).
3. Verify `0` stderr bytes before proceeding (and run `--headless` compile on
   edited shaders when needed to satisfy dual-mode checks).

### Path B — C# / mesh / texture rounds (~4–5 min)

1. Shut down the warm instance cleanly via `POST /quit` (`0` stderr bytes,
   confirm process exit).
2. Apply approved edits, then run targeted verification:
   - `dotnet build godot/MikeSurvival.Godot.csproj -c Debug -warnaserror`
   - `dotnet test tests/MikeSurvival.Model.Tests --filter "FullyQualifiedName~GodotShellContractTests&Category!=LongRunning"`
     (plus `ContractGateTests` / targeted fast `Category!=LongRunning` Model
     tests if Model/physics changed)
   - `Godot_v4.7.2-stable_mono_win64_console.exe --headless --path godot res://DevAndReplay/DeadfallCheck.tscn`
     if deadfall or bark changed (`--snow-bench` if snow/lighting changed)
   - If shaders also changed, compile modified shaders under BOTH `--headless`
     and Vulkan Forward+ (`--windowed --resolution 64x64 --audio-driver Dummy`,
     rendering frames so SPIR-V compiles, `0` stderr bytes; run temp script
     from `scratch/` and delete afterward).
3. Relaunch the single warm `--no-play-assets` session and capture the 4–6
   targeted hero + regression-guard shots (`frames: 8–10`, `0` stderr bytes).

## 3. Isolated blind review, A/B scoring & progress gallery

1. **Neutral staging:** Stage each baseline and candidate capture as a
   byte-identical `image.png` (or `image.jpg`) inside its own otherwise-empty
   subfolder under `scratch/` (e.g., `scratch/r1_shot1/image.png`).
2. **Strict single-use blind reviewers:** Dispatch **1 fresh, single-use,
   never-resumed `flash` reviewer per single image** with a neutral `Role` and
   this exact prompt:

   > Tell me what doesn’t look realistic.

   Never bundle pairs, reveal edits/passes/goals/code, or reuse a blind
   reviewer.
3. **Separate A/B scoring & gallery:** Only outside the blind reviewers, score
   matched baseline vs. candidate pairs (`1.0–10.0`) using the captures and
   blind critiques, copy reviewed images into `<artifactDir>/gallery/`, and
   update `visual_progress_gallery.md` in the conversation artifact directory.

## 4. Type-end milestone verification

Run once after Round 5 (or early completion of the subject type):

1. Close warm Godot cleanly via `POST /quit`; confirm `0` stderr bytes and `0`
   running `Godot*` processes.
2. Build and test:
   - `dotnet build MikeSurvival.slnx -c Debug -warnaserror`
   - `dotnet build MikeSurvival.slnx -c Release -warnaserror`
   - `dotnet test MikeSurvival.slnx --filter "Category!=LongRunning"`
3. Full dual shader compilation across **all `res://Shaders/*.gdshader`** under
   BOTH `--headless` and Vulkan Forward+
   (`--windowed --resolution 64x64 --audio-driver Dummy`, rendering frames for
   every material, `0` stderr bytes; delete temp `scratch/` verify script).
4. If baked assets/materials/textures changed, run canonical Vulkan Forward+
   bake (never `--headless`):
   `Godot_v4.7.2-stable_mono_win64_console.exe --path godot --windowed --resolution 64x64 --audio-driver Dummy -- --bake-play-assets`
   and verify `PlayAssetsFormatVersion` (`godot/Terrain/WildernessAssets.PlayBaker.cs`),
   `CellFormatVersion` / `FarRingFormatVersion` (`godot/Terrain/WorldStartupCache.cs`)
   as applicable.
5. Keep all numeric format versions strictly in the single canonical table
   [design/dev-plan.md#format-versions](../../../design/dev-plan.md#format-versions)
   and sync affected `design/*.md` docs in timeless present-tense prose (zero
   history, changelogs, or TODOs).
6. Final sanity check: real physics / 1:1 scale (`[D]` for unanchorable
   choices), observer independence, strict `MikeSurvival.Units`, flat
   `godot/Shaders/` with `#include` depth `<= 3` (0 cycles/orphans/diamonds),
   zero inline C# shaders, clean temporary logs/scripts, and `0` running Godot
   processes.
