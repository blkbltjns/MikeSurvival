# 3D Shell — Design

An unbounded 3D wilderness playground in Godot 4 .NET: the survivor walks freely
across an infinite procedural landscape viewed from an over-the-shoulder
behind-the-back camera, while chunks stream with floating-origin rebasing, an
async LLM world author populates uncommitted zones and resolves close-up
inspections, and the body-model meters, audio, and weather react live.

## Projects

- `src/MikeSurvival.Model` — the body model, unbounded `TerrainField`,
  `WorldChunkStore`/`WorldFeature`, `TerrainWorld`, and the 1D `Route`/`World`
  used by headless scenarios, all on netstandard2.1.
- `src/MikeSurvival.WalkSim` — the bridge on netstandard2.1, holding the frame
  read model (`WorldReadout`) and `PacePresets`.
- `godot/` — the Godot 4.7 (.NET) project (`project.godot`, `main.tscn` rooted
  on `Node3D`), built from code:
  - `Main.cs` — builds `TerrainWorld`, drives WASD movement and mouse/trackpad
    look, positions the behind-the-back perspective `Camera3D` (`Far = 6500 m`),
    coordinates streaming, async LLM authoring/inspection, `DirectionalLight3D`
    and `WorldEnvironment` (alpine aerial-perspective blue-grey haze and high
    sun/canopy shadow contrast) from `Palette`, HUD, audio, weather, and
    session recording.
  - `WildernessAssets.cs` — loads CC0 Poly Haven photogrammetry `.gltf`/`.glb`
    models and CC-BY-4.0 rooted `.glb` tree models (`RootPlungeM` ground-collar
    offset, attributed in `godot/assets/CREDITS.md`), compiles the 10-layer
    `Texture2DArray` PBR terrain shader (`grass`, `dirt`, `rock`, `snow`,
    `gravel`, `road`, `sand`, `mud`, `moss`, `lichen_rock`) with continuous
    velvety moss carpet on woodland humus, triplanar scree/cliff mapping, and
    distant evergreen forest-canopy blending past 300 m, and applies
    ground-seam shaders wrapping mossy humus onto tree buttress roots and
    photographed `lichen_rock` onto boulders and outcrops.
  - `TerrainStreamer3D.cs` — streams 64 m × 64 m terrain chunks around the
    survivor (`LoadRadiusChunks = 5`, ~350 m radius) in three LOD tiers (1 m
    hero / 2 m near / 8 m canopy horizon with vertical edge skirts), plus a
    nested two-ring alpine horizon mesh (`300–1,408 m` at 64 m step and
    `1,344–3,840 m` at 192 m step with 14 m inner skirts) rebuilt only on
    startup and 256 m floating-origin rebases, prioritizes the camera look
    cone, builds at most 4 meshes per frame, unloads distant meshes, and
    renders parametric 3D feature archetypes with `MultiMeshInstance3D`
    batching grounded on `TerrainField`. Rooted trees sink by `RootPlungeM` so
    buttress roots seat into root mounds with asymmetric protruding
    `SingleRoot` / `PineRoots` bases; hero chunks (`1 m`) pack 2,800
    clusters/chunk of continuous biome ground cover and lush trail-edge
    vegetation (grass tufts, ferns, nettles, shrubs, bark debris, twigs,
    stumps, roots, and moss) alongside multi-scale angular scree blocks
    (0.35–1.35 m visible to 110 m, 0.14–0.50 m visible to 65 m).
  - `LlmWorldAuthor.cs` — reads `OPENROUTER_API_KEY` (and optional
    `WORLD_AUTHOR_MODEL`) from gitignored `secrets/api-keys.env`, asynchronously
    authors uncommitted near/mid look-cone chunks from sampled `TerrainField`
    telemetry and neighbor summaries (`zone_summary`, overlapping `stands`,
    `clearings`, and individual `items`, gated to `timeScale <= 5×`,
    concurrency-capped, validated and clamped to real terrain, and expanded via
    `WorldChunkStore.ExpandForestStands`), and resolves on-demand close-up
    survival inspections (`X`). Falls back seamlessly to deterministic
    procedural chunks when offline or without an API key.
  - `Survivor3D.cs` — articulated 3D survivor figure driven by walked distance,
    backpack/can load, and resting/sleeping posture.
  - `Palette.cs`, `WeatherLayer.cs`, `WalkHud.cs`, `StatsInspector.cs`,
    `AudioController.cs`, and `SessionRecorder.cs`.

Run: open `godot/project.godot` in Godot 4.7 (.NET edition) and press F5.
`dotnet build MikeSurvival.slnx` compiles everything, the Godot project
included.

## Camera and movement

The camera is a third-person perspective `Camera3D` positioned behind and
slightly over the survivor's right shoulder, turning and pitching with mouse
look while staying above local terrain height.

- **Mouse/trackpad look:** click the 3D view to lock look (`ConfinedHidden` +
  center recentering for Windows Precision Touchpads), or click-and-drag with
  left/right mouse button, or use arrow keys. `Esc` frees the cursor first; a
  second `Esc` quits. Opening the All-Stats Inspector (`Tab`/`I`) or losing
  window focus frees the cursor automatically.
- **Movement:** `W`/`A`/`S`/`D` walk forward, backward, and strafe relative to
  facing at the selected pace preset (`1`–`5`), stepping `TerrainWorld` on a
  quarter-second fixed step grid.

## Controls

- `W`/`A`/`S`/`D` — move relative to facing.
- `Click` / `Drag` / `Arrows` — look / turn and pitch.
- `X` — inspect nearest world feature within 10 m (commits close-up survival detail).
- `O` — toggle async LLM world authoring on/off (procedural fallback when off).
- `1`–`5` — pace presets (stand 0.0, slow 1.0, walk 1.4, brisk 1.8, fast-march 2.4 m/s).
- `T` — toggle cruise walk forward.
- `Space` — jump (`Jump` act).
- `P` — cycle backpack load (0, 5, 16, 25 kg).
- `C` — toggle 20 kg one-hand water can.
- `E` — eat 600 kcal meal.
- `Q` — drink 0.5 L water (`Shift+Q` drinks 0.5 L electrolyte water with 500 mg Na).
- `G` — cycle clothing kit (light 0.55 clo, trail 0.95 clo, winter shell 2.2 clo, arctic parka 3.4 clo).
- `K` — cycle weather (clear, wind, rain, snow, storm).
- `[` / `]` — nudge ambient air temperature down or up by 5 °C.
- `F` — toggle real food/water survival mode vs ambient fed/hydrated mode.
- `Z` — sleep eight hours (ends on wake hour or thermal wake-interrupt).
- `R` — rest awake until the legs tank reaches 60%.
- `Tab` / `I` (or click **All Stats**) — toggle the 41-stat All-Stats Inspector.
- `V` — mute or unmute audio.
- `L` — append a row to the session log.
- `+` / `-` or mouse wheel — dev time scale, 1× to 120×; `0` or `Backspace` pauses.
- `Esc` — release cursor lock, or quit when cursor is free.

## Headless verification

User command-line args after `--`: `--autowalk <preset>`, `--start-x <m>`,
`--start-z <m>`, `--yaw <deg>`, `--scale <index>`, `--hour <hour>`,
`--weather <clear|wind|rain|snow|storm>`, `--weather-intensity <0-1>`,
`--no-llm`, `--stats`, and `--shot <png path>` with `--shot-frames <count>`.
