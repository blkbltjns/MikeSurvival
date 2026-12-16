# Dev Plan

## Test selection

> **Warning â€” slow tests.** Start with the smallest check that exercises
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
| Quick offline checks | `dotnet test MikeSurvival.slnx --filter "Category!=LongRunning&Category!=LlmJudge"` |
| Long local tests only | `dotnet test MikeSurvival.slnx --filter "Category=LongRunning&Category!=LlmJudge"` |
| All local tests, including slow ones | `dotnet test MikeSurvival.slnx --filter "Category!=LlmJudge"` |
| Full suite, including optional live OpenRouter calls when configured | `dotnet test MikeSurvival.slnx` |

## Stack decisions

- **Language: C#, everywhere.** The model is a plain C# library targeting
  the .NET Standard 2.1 API surface, so the identical source compiles in
  plain dotnet, Godot, and Unity. One language, one model, no port step.
- **Harness: plain dotnet.** The tests and the scenario runner run headless.
- **Shell engine: Godot 4 .NET (4.7.2).** The model and its bridges stay on
  the netstandard2.1 surface; the Godot project in `godot/` is the only
  engine code, and `dotnet build MikeSurvival.slnx` compiles it with
  everything else. The model compiles unchanged in any other C# engine,
  Unity included â€” a port is a thin-shell rewrite, never a model change.

`src/MikeSurvival.Units` â€” the typed quantities themselves, in their own
assembly, so a quantity's raw number is sealed there. The assembly has no
friends: the model, the instrument tier and the shell alike compose through the
types' operators and named doors, and the compiler enforces the seal.

## The model core

MikeSurvival is a **1:1 physical and physiological simulation, not a game**:
scale, time, physics, and physiology are never compressed, simplified, or
distorted for gameplay convenience unless no feasible alternative exists (in
which case the fallback is marked `[D]` and documented explicitly).

**Strict observer independence is a binding model invariant:** every
environmental process (hydrology, floods, channel erosion, weather, lightning
tree strikes, windthrow, snag toppling, log decay, stick shedding/moisture,
snowpack, and river ice) must produce the exact same physical result whether
the survivor is standing there in live play, returning after a fast-forward
catch-up, or observing a cell for the first time. Presence never alters nature;
only explicit survivor actions (felling, picking up, digging, damming) do.

Every physical system across the body and world models (physiology, hydrology,
weather, wind, snowpack, ice, geology, micro-shelter, and terrain) is emergent
from published physical laws, conservation equations, and primary-source
constants. Procedural shortcuts, arbitrary wave/noise overlays, and invented
clamps are not used unless real physics has been attempted and measured too
expensive or infeasible, in which case the fallback is marked `[D]` and
documented explicitly.

`src/MikeSurvival.Model` â€” the body simulation, the world it moves through,
and the world clock, plain C#, no rendering, no engine calls, fully scriptable
and testable, with the xUnit suite in `tests/MikeSurvival.Model.Tests` gating
every change (exercising both pure model invariants and real Vulkan GPU Stage B
and `2 m` watershed shaders directly via `src/MikeSurvival.GpuCompute`). The
model's API is typed end to end: quantities carry their unit of measure as
a type (`ReserveTankPct`, `PowerW`, `LoadKg`, `WorldHours`), built on base SI
units (`Kilogram`, `Meter`, `Second`) whose `Create` factories are the only
raw entry points, marked `[Unit]` and `[BaseUnit]` and enforced by a
contract-gate test that fails on any bare `System.Double` in the model's
public or internal surface. The type system does the work, not the names: the
raw number inside a quantity is internal, never a public readout, and the
units assembly has no friends, so the compiler itself pins that sealing; arithmetic composes through the types' own
operators, so a pace times a stretch of world time is a length with no raw
double in sight; every comparison rounds before it decides, so arithmetic dust
never settles a threshold; the factories check their domain and refuse a value
outside it â€” a percent of max runs 0 to 100, a dose may overshoot it because
the model pays the excess down and discards it, world time runs forward, an
hour of day is within [0, 24]; and a display that genuinely needs a number
reaches it through a named door (`Meter.Pixels` at a `PixelsPerMetre` scale),
never through a quantity's internals. The body's state is its three muscle-group
objects (`MuscleGroup`): a group owns its
intra-group state and transitions â€” tank, refill pools, strength pools,
coupling countdown, and the felt read off
its own state (the wind off the supra-line drain, the muscle off the
strength, the sore off the damage, each through its component table).
Each system owns the laws that act on it, too: the strength and endurance
laws sit on `MuscleGroup`, the cost of moving in `Gait`, the substrate
crossover on `GlycogenStore`, the act-to-demand tables in `Demand`, the
day's rhythm in `BodyRhythm`, and the cross-group solves â€” the watt split,
the group line, the pace a line supports, the effort an act asks for â€” on
`BodyState`. `Energy` is the constants surface: every published coefficient
with its source tag, its tables, and the VOâ‚‚-to-watts conversion. The shared
fuel store is a subsystem object the same
way (`GlycogenStore`): the store percent plus the burn and refuel
transitions and the out-of-fuel read. The body owns the cross-group orchestration:
the watt split, the demand routing, the refill caps, the coupling penalty, the
aggregates, and the save. The model's public API is `Body`: the shell
performs acts on it â€” standing, walking, the loaded march, the one-hand
carry, the ladder, fighting, the jump â€” each act named by its own record
type, the body lowering it onto its force demands and metabolic watts, and
asks it how it feels (`GetStatus`). A refused act returns the refusal in
plain words and no state moves. The state machinery
(`BodyState`, `MuscleGroup`, `GlycogenStore`) is internal to the model
assembly; the instrument tier â€” the model's suite, the harness, the agent
run, and the dev-walk bridge â€” reads it through InternalsVisibleTo, and the
persisted save stays public. The body's structure and constants live in
`body-design.md`, `energy-system-design.md`, and `vitals-systems-design.md`;
the primary-source literature reviews live in `docs/research/`.

The world the survivor moves through is the same assembly's other half: a
route of stretches, each with its own grade and surface; the canonical
centered 3Ã—3 spatial grid (`WorldGrid`, `L0 = 2 m` cell through `L9 = 39,366 m`
super-block, centered on `(0, 0)` so every parent is the exact `3 Ã— 3` union of
its 9 children: `L0 = 2 m` cell, `L1 = 6 m`, `L2 = 18 m` Ecohydrology
micro-tile, `L3 = 54 m`
container = uniform lossless paged Stage B store (`StageBL3Container`, ~81
B/cell) = streamed 3D chunk = `WorldCellStore` cell = `EcohydrologyField`
container = Stage A Voronoi node spacing =
`UnifiedWatershedPartition` four-neighbor drainage lattice, `L4 = 162 m`, `L5 = 486 m`
`WatershedGenOverlay` framing block / Stage A `L2Page`,
`L6 = 1,458 m` Stage A 4-sided solve apron & frozen collar /
`UnifiedWatershedPartition` collar / Far-Ring Ring 1, `L7 = 4,374 m` sector =
terrain and forest scheduling tier / Far-Ring Ring 2, `L8 = 13,122 m` Stage A
initial solve & FIFO batch cap, `L9 = 39,366 m` Stage 1 (Stage A) coverage
tier); the unbounded 3D geology (`TerrainField`, unconditional 1:1 Rockies
`ContinentalDivideSpine` via the Stage A canonical terrain domain solver
`VoronoiRockiesTerrain` with unanchored direct `(0, 0)` spawn); transient
whole-watershed Stage B `L0 = 2 m` landscape evolution executed strictly on
Vulkan GPU and materialized on demand from compact, losslessly paged
`StageBL3Container` storage (`StageBCoverageManager`, `IStageBSubBasinCompute` /
`GpuStageBCompute` in standalone `src/MikeSurvival.GpuCompute` on `net8.0` via
`Silk.NET.Vulkan` + `Silk.NET.Shaderc`, `VulkanComputeDevice` on dedicated
`StageB-GPU` thread with embedded `Shaders/stageb_basin_prepare.glsl` and
`stageb_basin_step.glsl` and packed terrain publication), the unified `2 m`
full-watershed Vulkan GPU hydrology engine (`UnifiedWatershedPartition`,
`UnifiedWatershedForcing`/`UnifiedWatershedPhysicsParams`,
`GpuWatershedCompute` in `src/MikeSurvival.GpuCompute` on dedicated
`Watershed2m-GPU` thread-owned `VulkanComputeDevice` with embedded
`Shaders/watershed_2m_*.glsl`, independent of Godot),
inundation from live surface and subsurface flow over the mobile bed, presentation of that
state through `DynamicWaterField` at 0.25 m sampling on the main thread,
deterministic $O(1)$ full-year Colorado Rockies weather
(`RockiesWeatherModel`, `weather-design.md`), hoisted weather-to-ecohydrology
coupling adapters (`src/MikeSurvival.Model/EcoWeatherCouplingTypes.cs`:
`SubCellVegetationCoupling`, `WatershedSynopticInstant`,
`WatershedTickWeatherFrame`), Front Range structural and
glacial geology (`RockiesGeologyField`, `geology-design.md`), container-owned
history-grown vegetation and two-way ecohydrology (`ecohydrology-design.md`,
`L3 = 54 m` containers with `L0 = 2 m` soil/water queries,
`GetCellFeatures(subX, subZ)` + `CellFeatureRevision`, seam-free `90 m Ã— 90 m`
window spin-up = `54 m` core + `L2 = 18 m` apron = `5 Ã— 5` L2 micro-tiles,
100% pure deterministic C# physics and ecology from the single shared
`worldSeed` â€” zero LLM calls anywhere in world, watershed, or vegetation
generation, placement, or evolution), and micro-scale obstacle wind shelter, wake turbulence, and solar
shading (`MicroShelterField`, `micro-shelter-design.md`); the clock; the
survivor's position and what they are doing; and the activities that say it.
The world advances the body in fixed world-clock steps and shortens a step only
to land exactly on an event â€” the ground changing underfoot, the route running
out, the hour a sleep ends at, and the survivor's own decisions, which land
when they are made. `world-design.md`, `hydrology-design.md`,
`dynamic-water-design.md`, `weather-design.md`, `geology-design.md`,
`ecohydrology-design.md`, `micro-shelter-design.md`,
`watershed-carving-design.md`, `watershed-streaming-design.md`.

Consumers read the body at the moment of display: the shell through the
body's own queries, the instrument tier through the groups' typed
properties and felt words. A consumer does
not store a projection off to the
side: a cached copy of felt state goes stale the tick after it is taken,
and two readers holding different copies disagree about the same body.

Correct â€” read the source at display time:

```csharp
hud.Legs = body.GetStatus().LegsFelt;      // the shell, through the body
hud.Legs = bodyState.FeltLineOf(GroupKind.Legs);   // the instrument tier, through the state
```

Incorrect â€” store a projection and refer to it:

```csharp
var felt = body.GetStatus().LegsFelt;   // a copy the body no longer updates
hud.Legs = felt;   // true when taken, wrong the next tick
```

## The harness

`harness/MikeSurvival.Harness` â€” drives the model end to end over its
scenarios and writes the artifacts: the day diaries and the verdict
history in `artifacts/plausibility/`. It is the producer of everything
the judges read.

## The agent run

`harness/MikeSurvival.AgentRun` â€” the survivor with a language model at
the wheel: an LLM driver reads the survivor's own observation (the clock,
the miles, the rations, the felt body, the ground ahead) and answers, every
two world hours, with a plan of half-hour steps â€” walk, rest, eat, sleep â€”
over the golden route. The world enforces its refusals; the driver's notes,
the block's moving and stopped hours, the body's state, and the felt words
write the diary in `artifacts/agent/`. The run has a loaded and an
unloaded mode; the unloaded mode is the judged e2e target.

## The judged suite

`tests/MikeSurvival.E2E.Judge.Tests` â€” the plausibility review, run end to
end. The suite builds and runs the harness in fresh temp directories,
regenerates the diaries, and puts them before an LLM physiology-plausibility
judge. The judge receives each scenario's parameters and criteria and rules on
whether a human could do the day â€” at these weights, on this food and water, at
these paces and temperatures, with this recovery. A substantive failing verdict
fails the test with the judge's reasons printed verbatim. Each judge call is
one OpenAI-compatible request at temperature 0, keyed by the gitignored keys
file `secrets/api-keys.env`, skipped cleanly when the file or its
`OPENROUTER_API_KEY` field is missing. `e2e-judge-design.md`.

- `DiariesJudgeTests` runs `MikeSurvival.Harness` (hill walk, loaded training
  day, two-day climb, three consecutive march days).
- `VitalsJudgeTests` runs `MikeSurvival.Harness vitals` (hot desert march &
  dehydration, cold rain soaking & shivering rewarming, and a two-day fast on
  water and salt).
- `ShortTimescaleJudgeTests` runs `MikeSurvival.Harness short` (seconds-to-minutes
  uphill snow pack climb, all-out flat sprint to W' exhaustion with HRR60 and
  breathing EPOC recovery, and acute 0 Â°C wet gale shivering onset).
- `AgentRunJudgeTests` lets the LLM driver take the survivor over the golden
  route unloaded and puts the diary it wrote before the judge.

Standing rules:

- **Diary coverage:** every modeled system must render its observable
  facts into the diary â€” a system the diary never shows is a system the
  judges cannot catch.
- **Scenario sourcing:** recorded days are modeled on published protocols
  or measured field days, not invented; the sources live in code
  comments, never in the judge's copy.
- **Two-judge panel:** independent judge runs over the same diaries;
  a day passes only if every judge rules it plausible; disagreement is
  itself an escalation.
- **Verdict file:** every check run overwrites `verdicts-log.jsonl` with a
  timestamped, model-hash-stamped entry for that run â€” the file holds the
  latest run only.

The judges report what seems implausible and why; they do not diagnose.

## The 3D shell

`godot/` â€” the Godot 4.7 (.NET) 3D playground: an unbounded true 1:1 Colorado
Rockies wilderness (`2,450â€“4,450 m` ASL with zero vertical compression,
unanchored direct `(0, 0)` spawn on the world seed, `Camera3D.Far = 72,000 m`,
and a `WorldGrid`-aligned four-ring horizon extending to 58.3 km, with Ring 1
`L6 = 1,458 m` @ `27 m`, Ring 2 `L7 = 4,374 m` @ `L3 = 54 m`, Ring 3
`19,764 m` @ `324 m`, Ring 4 `58,320 m` @ `972 m`) streamed in centered `L3 = 54 m` chunks (`1 m` hero /
`2 m` L0 / `6 m` L1 exact-divisor LODs with crack-free `2 m â†” 6 m` outer-edge
stitching, background thread preparation, per-frame GPU upload budgets, and
`FloatingOriginThresholdM = 54 m` rebasing) directly from
`MikeSurvival.Model`'s `TerrainField`, `MikeSurvival.GpuCompute`'s standalone
`GpuStageBCompute` (strictly Vulkan GPU-only via `Silk.NET.Vulkan` +
`Silk.NET.Shaderc`, fail-fast, verified directly in `tests/MikeSurvival.Model.Tests`
and via `--verify-gpu-stageb` asserting direct GPU physical invariants including
incision, bed continuity and sediment closure), `GpuWatershedCompute`
([water checkpoint format](watershed-cache.md), strictly Vulkan GPU-only, fail-fast, verified directly
in `tests/MikeSurvival.Model.Tests` and via `--verify-gpu-watershed`,
continuous drainage across the active footprint and
its `512 m` clipmap
uploaded to Godot via the thin `godot/GodotClipmapUploader.cs`
`LiveClipmapSnapshot.Rgba16fBytes` $\to$ `ImageTexture` bridge into
`u_surf_hydro_tex`), per-subsystem dedicated async worker threads
(`StageA-L9`, `StageB-L7` + `StageB-GPU`, `Ecohydrology-L7`, `Watershed2m-GPU`,
`Weather-Wind`) publishing snapshots to the main thread for rendering,
input, HUD, audio and SceneTree swaps, unified `L3 = 54 m`
watershed/ecohydrology containers (`GetCellFeatures(subX, subZ)` +
`CellFeatureRevision`, projecting history-grown conifers, aspens, saplings,
standing snags, fallen logs, shrubs and grass evolved deterministically
on the unified cell clock from the single shared `worldSeed` with exact outer
horizontal bounding-radius tree-vs-rock and fluvial-channel clearance, driving
far-ring tree impostors via `u_impostor_fade_in_m` / `u_impostor_fade_out_m`
plus resolved Stage B rock deposits from resident cells via 80-tri single-sided faceted proxies `FarBoulderProxyMesh` /
`FarOutcropProxyMesh` partitioned into 16 boulder + 24 outcrop tight-AABB
spatial sectors for real frustum and `VisibilityRangeEnd` culling, and
configured by 5 Esc-menu LOD sliders â€” **Real Trees**, **Boulders &
Outcrops**, **Small Rocks**, **Plants & Grass**, and **Water FX** â€” all with
`Infinite` rightmost and `Off` leftmost on the three detail sliders; zero LLM
calls anywhere in world, watershed, or vegetation generation), and
`TerrainWorld`. At startup, `WatershedGenOverlay` renders the live `L3 = 54 m`
topographic watershed map framed in `L5 = 486 m` windows directly from
`VoronoiRockiesTerrain`, `UnifiedWatershedPartition`, and `StageBCoverageManager`
(toggleable during gameplay via `M`). Stage A prepares the 39,366 m L9
terrain window. Stage B and the 300-year forest history use
[weighted background scheduling](stage-b-scheduling.md) across the current
L7 sector and its eight neighbors. Urgent demand joins existing work for
the same footprint. [Adding coverage](watershed-footprint.md#what-changes-when-coverage-grows)
leaves existing neighboring cells untouched. The `Real Trees` slider
governs 3D tree/impostor handoff.
Biomes render rooted 3D conifers, Colorado quaking aspens, dead snags, exposed
root runners, fractured granite outcrops, joint-controlled boulders, bunched
wildflower drifts, and all surface water (rills, creeks, rivers, tarns, lakes,
and player-diverted channels) rendered from one continuous physical
water-surface heightfield $\eta(x, z, t)$ intersecting the `10,000`-year
bankfull-carved Stage B terrain bed ($h = \max(0, \eta - z_{\text{bed}})$) via
`StageBCoverageManager` and `GpuWatershedCompute` feeding
near-field surface meshes (`DynamicWaterField`) sampled from the same live
watershed state as the distant water mesh, interactive log/boulder/bed-edit hydraulics, seasonal river and lake ice cover (`DynamicWaterRenderer3D`, `dynamic_water.gdshader`), live
per-cell snowpack, wetness and sediment terrain shading
(`u_dyn_surface_tex`), 3D snowpack displacement (tree wells and canopy
drip-line berms weighted by living conifer density, `32Â°` creek snow depth
taper with analytic surface normals, finite-layer reflectance over wet
terrain, two-cascade `1024Ã—1024` snow-track clipmap
in `SnowTracks3D` over `20Ã—20 m` and `128Ã—128 m` driving density/slope-branched
cohesive postholes, fluffy powder bowls, and `> ~14Â°` side-slope benches,
sliding `256Ã—256` focus-warped `18Ã—18 m` 3D displaced snow patch in
`SnowDeformMesh3D` matched to `TerrainMaterial.light()`, and single-draw-call
`8,192`-instance crumbly snow clods in `SnowClods3D` with a `1024Ã—1024` `R8`
analytical `ClodShadowTexture`), geological rock deposits
(`TerrainStreamer3D`), and GPU 3D
spray/splash turbulence particles (`TurbulenceParticles3D`) driven by
`DynamicWaterField` (Forward+ Fresnel reflection and transmission, Beerâ€“Lambert
absorption, Snell refraction, shadowed surface lighting, SSR, selective Froude
whitewater foam, and zero-double-fog aerial perspective),
stochastic-tiled forest-floor duff/meadow turf, and crustose-lichen granite
shaders, driven 100% by pure deterministic C# and Vulkan GPU physics and ecohydrology from the
single shared `worldSeed` (zero LLM calls anywhere in world, watershed, or
vegetation generation, placement, or evolution). The survivor
moves with WASD and mouse/trackpad look under an over-the-shoulder
behind-the-back camera, while the decluttered Imperial HUD (`WalkHud.cs`,
showing Â°F, mph, ft/mi, fl oz/qt, and lb alongside physiological
cardio/respiratory feel from `CardioState.CardioFeltWord`), 44-stat inspector,
weather overlay, `F9` screenshot and feedback-note capture (`notes/feedback.md`),
field-recorded audio (with proximity to live moving water), and
session recorder read live `WorldReadout` frames from `src/MikeSurvival.WalkSim`.

Rock shading uses the scanned surface in linear light. The local contrast
of the dark granite scan transfers to weathered feldspar and mica using the
measured 0.036 linear luminance of the scan and a local 0.12 granite
reference [D] from the boulder atlas. Close rock faces use the scan's own
relief on the actual terrain normal. Broad relief enters as the fine detail
recedes [D]. The underlying snow and drainage surfaces retain their physical
geometry. Scanned clasts retain their UV albedo, occlusion and roughness maps.
Additional triplanar detail projects onto the tangent plane of the clast in
world coordinates. The floating origin contributes to material coordinates
only. Real lighting and shadow lookups remain in the same frame as the camera.
The exposed face keeps its mineral texture above a short soil contact band [D].
Terrain and deformed snow share the photographed snow atlas and world-space
registration. Freshness sets the bulk reflectance. The local linear-light
residual from the atlas mean (0.377 luminance) varies that reflectance
without setting the average snow brightness. The directional map has its
mean slope removed before projection onto the snow tangent plane. Two rotated
footprints use the same mip gradients in both materials [D].
The rock's terrain intersection supplies the silhouette. Display materials
cannot move a deposit, change its volume or supply a hydraulic obstruction.
For outcrops the renderer fits closed Poly Haven scans (`rock_moss_set_01`
and `boulder_01`) to the ledge envelopes by matching horizontal long axes
and preserving the base plane [D]. The placement and clearance dimensions
come from the envelopes. Near-field scree casts directional shadows from the
mesh. On exposed rock the photographed `lichen_rock` surface supplies crust
color and relief. The cliff material samples the rock atlas stochastically
at fixed world scales to break up repeating mineral patterns [D].

`tools/visual_qa_workflow.py` captures six fixed Forward+ biome renders and
compares them against the Colorado reference photo library under
`references/colorado/` (rendered screenshots are audited exclusively through
fresh context-unaware blind visual inspection), and `--live-bridge` opens a
localhost dev bridge (`LiveDevBridge.cs`) for live teleporting, viewport
capture, shader hot-reload (including `"terrain"`, `"snow_deform"`,
`"snow_clods"`, `"conifer_near"` for cell projections and `"conifer_far"`
for horizon projections, `"dynamic_water"` for the shared near-block shader
and `"water"` / `"hydrology_water"` for the outer surface), runtime
asset/texture swapping, `PlacementTuning`
adjustments, and prop staging, while `--snow-bench` (`SnowBenchMode.cs`)
launches a fast-boot snow-deformation lookdev harness wired to `/bench/env`
and `/bench/restamp`. Direct progress-bar startup loads pre-baked
`.play_assets` (`godot/WildernessAssets.PlayBaker.cs`,
`PlayAssetsFormatVersion = 20`, built with `--bake-play-assets` and bypassable
via `--no-play-assets`), ensures Stage A `L9` coverage plus Stage B active
watershed, loads or builds the 4-ring FarRing and
initial `L3 = 54 m` chunks using the on-by-default binary startup world cache
(`WorldStartupCache`, `FormatVersion = 54`, keyed by start cell, radius, origin,
cell size, seed, weather forcing and calendar date/time under `godot/.world_cache/recent/`, bypassed with `--fresh-world`
or disabled with `--no-world-cache`), initializes `DynamicWaterField`, and runs
GPU watershed spin-up for the active footprint before entering live play.
An inactive footprint retains its completed state on the host. On entry the
worker restores that state or initializes from the water epoch and
[catches up](watershed-streaming-design.md#2-watershed-discovery-and-scheduling)
with recorded weather and accepted player actions.

## Current Architecture Summary

All core body, terrain, watershed, ecohydrology, and 3D shell systems are in place:
- The model core: musculature, glycogen, dynamic body mass, versioned
  persistence (`SaveVersion = 2`), real food/digestion and Forbesâ€“Hall
  multi-day energy balance (`NutritionStore`), two-node core/skin
  thermoregulation and clothing (`ThermalState`, `EnvironmentState` with
  true-scale Rockies `ElevationAslMeters` and `StationPressureKpa` barometric
  scaling, `ClothingState`), two-state fluid/sodium balance with gastric water
  cap (`HydrationState`, `Drink`), and cardiovascular readouts (`CardioState`:
  bi-exponential heart rate recovery, thermal and dehydration drift,
  biphasic breathing rate with acute hypobaric hypoxia scaling, tunnel vision,
  and `VitalStatus`).
- The 1D `Route`/`World` and unbounded 3D `TerrainField`/`TerrainWorld`
  (backed by canonical `WorldGrid` `L0 = 2 m` cells and `L3 = 54 m`
  watershed/ecohydrology containers) with activities
  (including thermal wake-interrupts and vital event logging),
  the harness (including the `vitals` and `short` scenarios), the agent run, the
  judged suite (`DiariesJudgeTests`, `VitalsJudgeTests`, `ShortTimescaleJudgeTests`,
  `AgentRunJudgeTests`), the physics-invariant test suite (`PhysicsInvariantsTests`),
  and the Godot 3D streaming terrain shell with floating-origin cells,
  pure deterministic cell-owned 3D wilderness features, behind-the-back
  over-the-shoulder camera, WASD + trackpad/mouse look, live vitals, drink,
  clothing, weather controls, hover-over stat explanations, the toggleable
  44-stat All-Stats Inspector (`Tab`/`I`), and real field-recorded audio with
  biomechanical footstep cadence (`AudioController.cs`).
- Typed quantities by physical dimension across the entire model (`MassKg`,
  `MassG`, `MassRateGPerMin`, `VolumeL`, `VolumeM3`, `VolumeRateLPerHour`,
  `SoluteMmol`, `TempC`, `ThermalInsulationClo`, `PowerW`, `EnergyKcal`,
  `ConcentrationMmolL`, `RateBpm`, `AreaM2`, `DischargeM3PerSec`,
  `SedimentFluxM3PerSec`, `ChannelSlope`, `ManningRoughness`, `FroudeNumber`,
  `PressureKpa`, `PressureTendencyKpaPerHour`, `DensityKgPerM3`, `AngleRad`,
  `PrecipRateMmPerHour`, `IrradianceWPerM2`, `FrequencyHz`,
  `NumberDensityPerM3`, `ExtinctionPerMeter`, `LeafAreaIndex`,
  `BiomassKgPerM2`, `SpecificLeafAreaM2PerKg`, `ConductanceMps`,
  `VaporPressureSlopeKpaPerC`, `StemsPerHectare`, `DegreeDaysC`,
  `BiomassRateKgPerM2PerDay`, `WorldTimeSeconds` (signed epoch timestamp),
  non-negative durations `WorldHours`, `WorldSeconds`, `WorldYears`,
  `DiffusivityM2PerYear`, `ErodibilityPerYear`, `Fraction`), enforced by MSBuild
  compile-time units
  analyzers (`MSU001`/`MSU002`) and contract-gate tests
  (`NoModelMemberDeclaresABareDouble`,
  `SnowAndPrecipitationTypesDeclareNoBareFloatOrDouble`,
  `LocalFluvialTypesDeclareNoBareFloatOrDouble`,
  `ModelPhysicsFilesDoNotCallToDisplayDoubleExceptAllowlist`) so no
  `public` or `internal` member of `src/MikeSurvival.Model` declares a bare
  `System.Double` or unwraps `.ToDisplayDouble()` inside model physics.

- Integrated world systems: deterministic $O(1)$ full-year Colorado Rockies
  weather (`RockiesWeatherModel` sharing `worldSeed` and Oct-1 USGS Water Year
  snowpack spin-up), topographic mountain wind (`RockiesWindField`), Front
  Range structural/glacial geology and lag boulders (`RockiesGeologyField`),
  Stage A canonical terrain domain solver (`VoronoiRockiesTerrain`, single
  continuous `L3 = 54 m` Delaunay/Voronoi lattice resampled onto `L2 = 18 m`
  CÂ¹ Catmull-Rom sparse pages from `L8` core to `L9 = 39,366 m` on dedicated
  `StageA-L9` thread with `L6 = 1,458 m` 4-sided frozen collar & apron and
  canonical lower-rank boundary dependencies),
  Stage B continuous `L0 = 2 m` [geological evolution](stage-b-network.md)
  (`StageBCoverageManager` on `StageB-L7`, `GpuStageBCompute` on
  `StageB-GPU`, publication through `StageBL3Container` pages),
  terrain and forest coverage across the current `L7` sector and its eight neighbors,
  micro-scale obstacle wind shelter, wake turbulence, snow-surface datum, and
  3D sun-ray shading (`MicroShelterField` with single-pass canopy wind
  coupling), continuous watershed `2 m` live Vulkan GPU hydrology
  (`UnifiedWatershedPartition`, `UnifiedWatershedForcing`,
  `GpuWatershedCompute` in `src/MikeSurvival.GpuCompute` on dedicated `Watershed2m-GPU` thread-owned
  `VulkanComputeDevice`, whole-watershed spin-up, weather replay and
  publication to `512 m` `u_surf_hydro_tex` via `godot/GodotClipmapUploader.cs`
  and live `2 m` `ApplyUnifiedTerrainDelta2m` trench/dam edits),
  container-owned history-grown vegetation/rocks/structures (`EcohydrologyField`
  on dedicated `Ecohydrology-L7` thread via `GetCellFeatures(subX, subZ)` and
  `CellFeatureRevision`, coupled to `RockiesWeatherModel` through
  `src/MikeSurvival.Model/EcoWeatherCouplingTypes.cs`), strict single-`worldSeed` determinism
  (including `90 m Ã— 90 m` window ecohydrology spin-up, `Parallel.For`
  thread-order invariance with canonical global `(worldSubZ, worldSubX)`
  tie-breaks, pure `(worldSeed, x, z, worldTime)` weather forcing, and
  reversible backward day-jump reset), `CellFeatureRevision` /
  `BedRevision` / `Unified2mHydrologyRevision` 1:1 Godot chunk sync
  (with far-ring impostors driven by emergent `ConiferLAI`/`AspenLAI` and
  far-ring 80-tri faceted boulders/outcrops `FarBoulderProxyMesh` /
  `FarOutcropProxyMesh` in 16 + 24 tight-AABB sectors across Rings 1â€“3),
  direct progress-bar startup with pre-baked `.play_assets`
  (`godot/WildernessAssets.PlayBaker.cs`, `PlayAssetsFormatVersion = 20`,
  `--bake-play-assets` / `--no-play-assets`) and an on-by-default binary
  startup world cache (`WorldStartupCache`, `FormatVersion = 54`, keyed by
  `(worldSeed, startCell, radius, origin, initialStartTimestamp, weatherOverride, CellSizeMeters)` and bypassed via
  `--fresh-world` or disabled via `--no-world-cache`), and
  watershed water, ice and sediment transport on the 2 m GPU grid.
  The main thread calls `DynamicWaterField.UpdateFocus` to project the
  published state onto nearby 16 m mesh blocks sampled at 0.25 m.
  Mesh residency only determines which blocks to draw. The renderer uses
  surface-state shading (`u_dyn_surface_tex`), 3D snowpack morphology
  (living-density conifer tree wells/drip-line berms, `32Â°` creek snow depth
  taper, finite-layer reflectance over wet terrain, isothermal rotten
  spring snow 1.5â€“3+ ft postholing, Richmond et al. (2019) cubic snow terrain
  locomotion resistance with kinematic leg-extraction speed ceilings and
  ATP 3-90.97 broken-trail relief (`0.35 m` lookahead), deterministic
  postholing gait irregularity, and dynamic 3D snow footprints via
  `SnowTrackField` / `TerrainWorld.SnowTracks` rendered across a two-cascade
  `1024Ã—1024` clipmap (`SnowTracks3D`), a sliding `256Ã—256` 3D displaced patch
  (`SnowDeformMesh3D`), and instanced snow clods with analytical directional
  cast shadows (`SnowClods3D`), tuned in `--snow-bench` (`SnowBenchMode.cs`)
  and evolved by snowfall infill, wind drift, melt ablation, and Kelvin
  rounding), GPU 3D turbulence particles (`TurbulenceParticles3D`), 3-tier pure
  3D discrete snowfall + `128Ã—128` spatial tree/boulder wind, trunk-blocking,
  and Beerâ€“Lambert canopy interception (`Precipitation3D`), and 3D dynamic
  water/ice rendering (`DynamicWaterRenderer3D`), wired into `TerrainField`,
  `TerrainWorld`, and the Godot 3D shell.

- Precipitation and visibility: `PrecipitationPhysics.Evaluate` turns the
  weather rate, temperature, humidity, path-scale local wind, micro-shelter
  turbulence, and snow depth into `TerrainWorld.CurrentPrecipitation`
  (`PrecipitationDynamicsSample`): Gunn & Marshall snow size spectrum with
  Brandes density, Locatelli & Hobbs / Brandes fall speeds, Kajikawa flutter,
  Marshall-Palmer rain, one Li & Pomeroy saltation threshold shared with the
  `RockiesWindField` snow-drift ramp (`ComputeSaltationThresholdMps`),
  blowing-snow supply from the ground pack or active snowfall, and
  Koschmieder visibility from background, snow, rain, and Tabler blowing-snow
  extinction. The `WindyRidge` and `AlpineBlizzard` weather presets drive the
  blowing-snow and blizzard cases (`design/weather-design.md` Â§8-Â§9). The `Weather-Wind`
  worker prepares [local terrain support](stage-b-scheduling.md#terrain-needed-for-local-weather)
  for the current observation. Physiology uses the local conditions evaluated
  at the committed weather step.
