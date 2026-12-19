# Dev Plan

## Test selection

> **Warning — slow tests.** Start with the smallest check that exercises
> the changed system or invariant. For visual-only work, build
> `godot/MikeSurvival.Godot.csproj` and inspect a Godot capture of the change.
> Avoid launching the whole model suite for a rendering check.

Mark xUnit methods that take about 30 seconds or more in measured runs, or
exercise known expensive coupled cases, with `[Trait("Category", "LongRunning")]`.
The trait keeps them runnable. Treat unclassified tests that may be expensive
with the same care. Run long tests only when the user requests them, the
change affects the systems or invariants they cover, or full regression is
necessary. Target the relevant method whenever possible.

| Scope | Command |
| --- | --- |
| One method | `dotnet test tests/MikeSurvival.Model.Tests --filter "FullyQualifiedName~ContractGateTests.NoModelMemberDeclaresABareDouble"` |
| Quick checks (excluding slow tests) | `dotnet test MikeSurvival.slnx --filter "Category!=LongRunning"` |
| Long tests only | `dotnet test MikeSurvival.slnx --filter "Category=LongRunning"` |
| Full suite, including slow tests | `dotnet test MikeSurvival.slnx` |

## Stack decisions

- **Language: C#, everywhere.** The model is a plain C# library targeting
  `.NET Standard 2.1`, so the identical source compiles in plain .NET, Godot,
  and Unity. One language, one model, no port step.
- **Harness: plain .NET.** The tests and scenario runner execute headless.
- **Standalone GPU compute (`src/MikeSurvival.GpuCompute`, `net8.0`):** Direct
  Vulkan compute via `Silk.NET.Vulkan` and `Silk.NET.Shaderc`, independent of
  Godot, shared by both tests and the 3D shell.
- **Shell engine: Godot 4 .NET (4.7.2).** The `godot/` project is the only
  engine-specific code, and `dotnet build MikeSurvival.slnx` builds it with
  everything else.
- **Strict units (`src/MikeSurvival.Units`, `netstandard2.1`):** Zero-dependency
  assembly holding all `[Unit]` structs in `src/MikeSurvival.Units/Units.cs`
  with no `InternalsVisibleTo` grants, sealing every raw numeric value behind
  typed operators and unit-named conversion methods. See
  [energy-system-design.md](energy-system-design.md#typed-unit-values) for the
  full typed-unit contract.

## The model core

MikeSurvival is a **1:1 physical and physiological simulation, not a game**:
scale, time, physics, and physiology are never compressed, simplified, or
distorted for gameplay convenience unless no feasible alternative exists (in
which case the fallback is marked [D] and documented explicitly).

**Strict observer independence is a binding model invariant:** every
environmental process (hydrology, floods, channel erosion, weather, lightning
tree strikes, windthrow, snag toppling, log decay, stick shedding/moisture,
snowpack, and river ice) must produce the exact same physical result whether
the survivor is standing there in live play, returning after a fast-forward
catch-up, or observing a cell for the first time. Presence never alters nature;
only explicit survivor actions (felling, picking up, digging, damming) do.

Every physical system across the body and world models emerges from published
physical laws, conservation equations, and primary-source constants.

`src/MikeSurvival.Model` (`Body/`, `Ecohydrology/`, `Hydrology/`,
`Persistence/`, `TerrainAndGeology/`, `WeatherAndSnow/`, `World/`) contains
the pure C# simulation gated by `MSU001`, `ContractGateTests`,
`PhysicsInvariantsTests`, and coupled Vulkan GPU tests in
`tests/MikeSurvival.Model.Tests`:

- **Body & physiology (`Body/`):** Public `Body` drives `Stand`, `Walk`,
  `March`, `HandCarry`, `Jump`, `Eat`, `EatMeal`, and `Drink` through
  `Perform`, and reports plain-English felt words via `GetStatus()`. Internal
  subsystems (`BodyState`, `MuscleGroup`, `GlycogenStore`, `NutritionStore`,
  `ThermalState`, `ClothingState`, `HydrationState`, `CardioState`, `Gait`,
  `Demand`, `BodyRhythm`, `Energy`) are exposed to tests and harness via
  `InternalsVisibleTo`, with `CurrentSaveVersion` (`"SaveVersion"`, [format versions](#format-versions))
  dictionary persistence via `Persistence/SaveCodec.cs` (the sole `.ToSerializedNumber()` call site). See
  [body-design.md](body-design.md),
  [energy-system-design.md](energy-system-design.md), and
  [vitals-systems-design.md](vitals-systems-design.md); literature reviews live
  in `docs/research/`.
- **Spatial hierarchy & terrain (`World/`, `TerrainAndGeology/`):** `Route` /
  `World` (1D) and `TerrainField` / `TerrainWorld` (3D) share the canonical
  centered 3×3 `WorldGrid` (`L0 = 2 m` through `L9 = 39,366 m`; see
  [world-design.md](world-design.md)), Stage A `VoronoiRockiesTerrain`
  (`L9` coverage), `RockiesGeologyField` ([geology-design.md](geology-design.md)),
  and `StageBCoverageManager` + `GpuStageBCompute` (`56 B/cell` lossless
  `StageBL3Container` pages; [stage-b-scheduling.md](stage-b-scheduling.md)).
- **Watershed hydrology & dynamic water (`Hydrology/`, `GpuCompute/Watershed/`):**
  `GeologicalWatershed`, `UnifiedWatershedPartition`, `UnifiedWatershedForcing`,
  `UnifiedWatershedConstants`, and Vulkan GPU `GpuWatershedCompute`
  ([watershed-cache.md](watershed-cache.md), `DiskCacheVersion` in [format versions](#format-versions),
  [live-watershed.md](live-watershed.md), [hydrology-design.md](hydrology-design.md),
  [watershed-carving-design.md](watershed-carving-design.md),
  [watershed-streaming-design.md](watershed-streaming-design.md)) couple live
  adaptive surface flow (`W0..W5`), groundwater ([groundwater.md](groundwater.md)),
  and mobile bedload into main-thread `0.25 m` `DynamicWaterField` display
  blocks ([dynamic-water-design.md](dynamic-water-design.md)).
- **Weather, wind, snow & micro-shelter (`WeatherAndSnow/`):** Deterministic
  $O(1)$ `RockiesWeatherModel` (Oct-1 USGS Water Year spin-up, reversible
  calendar jumps, fronts, convective cells, Chinooks, lightning, astronomy),
  `RockiesWindField`, `SnowpackPhysics`, `SnowTrackField`,
  `PrecipitationPhysics`, and `MicroShelterField` prepared asynchronously on
  `Weather-Wind` ([weather-design.md](weather-design.md),
  [micro-shelter-design.md](micro-shelter-design.md)).
- **Vegetation & ecohydrology (`Ecohydrology/`):** Individual-based
  `EcohydrologyField` (`L3 = 54 m` cells reading exact `L0 = 2 m` hydrology,
  seam-free `90 m × 90 m` 300-year spin-up, two-way canopy/soil coupling via
  `EcoWeatherCouplingTypes.cs`; [ecohydrology-design.md](ecohydrology-design.md)).
- **Walk simulation readout (`src/MikeSurvival.WalkSim`):** `WorldReadout` and
  `PacePresets` project live `TerrainWorld` state into shell/HUD readouts at
  display time.

Consumers read the body at display time rather than caching stale felt strings:

```csharp
hud.Legs = body.GetStatus().LegsFelt;              // shell, through Body
hud.Legs = bodyState.CappedFeltLineOf(GroupKind.Legs); // tests/harness, through BodyState
```

## The harness

`harness/MikeSurvival.Harness` drives the model end to end over its recorded
scenarios (`diaries.md`, `vitals-diaries.md`, and `short-diaries.md` in
`artifacts/plausibility/`, plus the 15-minute march timeline in
`artifacts/timeline/march-days.md`). It also provides
`MikeSurvival.Harness check`, a manual multi-judge verdict merger over saved
judge files (`verdicts-judge-*.json`), requiring at least two independent judge
files (`>= 2`), failing on any day missing from any judge or marked implausible,
and overwriting `verdicts-log.jsonl` with the latest run only.

Standing plausibility rules:

- **Diary coverage:** every modeled system must render its observable facts
  into the diary so plausibility judges can inspect it.
- **Scenario sourcing:** recorded days follow published protocols or measured
  field days; citations live in code comments, never in the judge's copy.
- **Judge role:** judges report what seems implausible and why; they do not
  diagnose.

## The agent run

`harness/MikeSurvival.AgentRun` puts an LLM driver at the wheel: every two
world hours it reads the survivor's felt observation (clock, miles, rations,
water, felt body, ground ahead — without exposing internal numeric glycogen or
strength percentages) and responds with half-hour steps (`walk`, `rest`, `eat`,
`drink`, `sleep`) over the golden route. Diaries write to `artifacts/agent/`.

## The 3D shell

`godot/` is the Godot 4.7.2 (.NET) 3D shell rendering the unbounded 1:1
Colorado Rockies world (`2,450–4,450 m` ASL, `Camera3D.Far = 72,000 m`) with
four `WorldGrid`-aligned Far-Ring horizon bands at outer half-widths (radii
from the player) of `±1,458 m` (`27 m` step), `±4,374 m` (`54 m` step),
`±19,764 m` (`162 m` step), and `±58,320 m` (`243 m` step), and streamed
`L3 = 54 m` cells (`FloatingOriginThresholdM = 54 m`):

- **Async subsystem workers:** Dedicated `StageA-L9`, `StageB-L7` +
  `StageB-GPU`, `Ecohydrology-L7`, `Watershed2m-GPU`, and `Weather-Wind`
  workers prepare terrain, 300-year forest history, live water, and weather
  snapshots while the main thread runs rendering, input, HUD, and audio.
  `WatershedGenOverlay` (`M`) displays the live `L3` topographic map in `L5`
  framing blocks.
- **Rendering & shaders:** Forward+ terrain (`u_surf_hydro_tex` via
  `GodotClipmapUploader`), split ground-seam shaders (`rock_seam`,
  `tree_bark_seam`, `deadwood_seam`, `deadwood_seam_double`), unified
  `foliage_fade` and `conifer_impostor_common.gdshaderinc`, dynamic water with
  2D spatial surface-ice clipmap (`DynamicWaterRenderer3D`,
  `TurbulenceParticles3D`), 3D snowpack deformation (`SnowTracks3D`,
  `SnowDeformMesh3D`, `SnowClods3D`), volumetric sky/clouds/astronomy
  (`RockiesSkyClouds3D`, `CloudNoiseVolumeCache` in [format versions](#format-versions)), and `Precipitation3D`.
  Full shading, luminance calibration, Pause Menu **View Distances** / **Water
  Effects** sliders, HUD, audio, and CLI flags live in
  [shell-design.md](shell-design.md) and
  [deadfall-rendering-design.md](deadfall-rendering-design.md).
- **Startup caches & baked assets:** Pre-baked `.play_assets`
  (`PlayAssetsFormatVersion`, `--bake-play-assets` / `--no-play-assets`),
  binary startup world cache (`WorldStartupCache`, `CellFormatVersion`,
  `FarRingFormatVersion`, `--fresh-world` / `--no-world-cache`), and
  watershed disk checkpoint (`DiskCacheVersion`,
  [watershed-cache.md](watershed-cache.md)); see [format versions](#format-versions). Inactive watershed footprints
  retain completed state on the host and catch up from recorded weather and
  accepted player actions on re-entry
  ([watershed-streaming-design.md](watershed-streaming-design.md#2-watershed-discovery-and-scheduling)).
- **Dev tooling & visual verification:** `--verify-gpu-stageb`,
  `--verify-gpu-watershed`, `--snow-bench` (`SnowBenchMode`), `--live-bridge`
  (`LiveDevBridge` HTTP routes and shader hot-reload targets documented in
  [shell-design.md](shell-design.md) and [visual-replay.md](visual-replay.md)),
  and `tools/visual_qa_workflow.py` (six fixed Forward+ captures audited
  against `references/colorado/` via blind visual inspection).

## Format versions

Canonical persisted schema and cache versions across the simulation and 3D shell. Bump the corresponding row here before changing any binary layout, cache key, or save schema.

| Artifact / store | Version | Constant & code anchor | Storage / magic | Owning doc |
| --- | --- | --- | --- | --- |
| Body persistence dictionary | `2` | `BodyState.CurrentSaveVersion` (`"SaveVersion"`, `src/MikeSurvival.Model/Body/BodyState.Persistence.cs`) | In-memory / save dict | [vitals-systems-design.md](vitals-systems-design.md) |
| Watershed disk checkpoint | `48` | `GpuWatershedCompute.DiskCacheVersion` (`src/MikeSurvival.GpuCompute/Watershed/GpuWatershedCompute.cs`) | `.world_cache/basins`, `MSGW` | [watershed-cache.md](watershed-cache.md) |
| Compiled SPIR-V compute cache | `1` | `SpirvShaderCompiler.DiskCacheVersion` (`src/MikeSurvival.GpuCompute/Vulkan/SpirvShaderCompiler.cs`) | Per-shader `.spv`, `MSPV` | — |
| Pre-baked play assets | `35` | `WildernessAssets.PlayAssetsFormatVersion` (`godot/Terrain/WildernessAssets.PlayBaker.cs`) | `res://.play_assets/manifest.json` | [shell-design.md](shell-design.md) |
| Startup cell mesh & feature cache | `67` | `WorldStartupCache.CellFormatVersion` (`godot/Terrain/WorldStartupCache.cs`) | `res://.world_cache/recent/`, `MSWC` | [shell-design.md](shell-design.md) |
| Startup far-ring horizon cache | `59` | `WorldStartupCache.FarRingFormatVersion` (`godot/Terrain/WorldStartupCache.cs`) | `res://.world_cache/recent/`, `MSWC` | [shell-design.md](shell-design.md) |
| 3D cloud value-noise volume cache | `6` | `CloudNoiseVolumeCache.CacheFormatVersion` (`godot/AtmosphereAndSky/CloudNoiseVolumeCache.cs`) | `user://cache/cloud_noise_v6.bin` (`NoiseCacheFileName`), `RCLD` | [shell-design.md](shell-design.md), [weather-design.md](weather-design.md) |
| J2000 bright-star catalog cache | `2` | `BrightStarCatalog.CacheFormatVersion` (`godot/AtmosphereAndSky/BrightStarCatalog.cs`) | `star_catalog_v2.bin`, `RSTR` | [shell-design.md](shell-design.md) |
