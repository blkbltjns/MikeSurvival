# Dev Plan

## Stack decisions

- **Language: C#, everywhere.** The model is a plain C# library targeting
  the .NET Standard 2.1 API surface, so the identical source compiles in
  plain dotnet, Godot, and Unity. One language, one model, no port step.
- **Harness: plain dotnet.** The tests and the scenario runner run headless
  (`dotnet test MikeSurvival.slnx`) — the systems loop never touches an
  editor.
- **Shell engine: Godot 4 .NET (4.7.2).** The model and its bridges stay on
  the netstandard2.1 surface; the Godot project in `godot/` is the only
  engine code, and `dotnet build MikeSurvival.slnx` compiles it with
  everything else. The model compiles unchanged in any other C# engine,
  Unity included — a port is a thin-shell rewrite, never a model change.

`src/MikeSurvival.Units` — the typed quantities themselves, in their own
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

`src/MikeSurvival.Model` — the body simulation, the world it moves through,
and the world clock, plain C#, no rendering, no engine calls, fully scriptable
and testable, with the xUnit suite in `tests/MikeSurvival.Model.Tests` gating
every change. The
model's API is typed end to end: quantities carry their unit of measure as
a type (`ReservePct`, `PowerW`, `LoadKg`, `WorldHours`), built on base SI
units (`Kilogram`, `Meter`, `Second`) whose `Create` factories are the only
raw entry points, marked `[Unit]` and `[BaseUnit]` and enforced by a
contract-gate test that fails on any bare `System.Double` in the model's
public or internal surface. The type system does the work, not the names: the
raw number inside a quantity is internal, never a public readout, and the
units assembly has no friends, so the compiler itself pins that sealing; arithmetic composes through the types' own
operators, so a pace times a stretch of world time is a length with no raw
double in sight; every comparison rounds before it decides, so arithmetic dust
never settles a threshold; the factories check their domain and refuse a value
outside it — a percent of max runs 0 to 100, a dose may overshoot it because
the model pays the excess down and discards it, world time runs forward, an
hour of day is within [0, 24]; and a display that genuinely needs a number
reaches it through a named door (`Meter.Pixels` at a `PixelsPerMetre` scale),
never through a quantity's internals. The body's state is its three muscle-group
objects (`MuscleGroup`): a group owns its
intra-group state and transitions — tank, refill pools, strength pools,
coupling countdown, and the felt read off
its own state (the wind off the supra-line drain, the muscle off the
strength, the sore off the damage, each through its component table).
Each system owns the laws that act on it, too: the strength and endurance
laws sit on `MuscleGroup`, the cost of moving in `Gait`, the substrate
crossover on `GlycogenStore`, the act-to-demand tables in `Demand`, the
day's rhythm in `BodyRhythm`, and the cross-group solves — the watt split,
the group line, the pace a line supports, the effort an act asks for — on
`BodyState`. `Energy` is the constants surface: every published coefficient
with its source tag, its tables, and the VO₂-to-watts conversion. The shared
fuel store is a subsystem object the same
way (`GlycogenStore`): the store percent plus the burn and refuel
transitions and the out-of-fuel read. The body owns the cross-group orchestration:
the watt split, the demand routing, the refill caps, the coupling penalty, the
aggregates, and the save. The model's public API is `Body`: the shell
performs acts on it — standing, walking, the loaded march, the one-hand
carry, the ladder, fighting, the jump — each act named by its own record
type, the body lowering it onto its force demands and metabolic watts, and
asks it how it feels (`GetStatus`). A refused act returns the refusal in
plain words and no state moves. The state machinery
(`BodyState`, `MuscleGroup`, `GlycogenStore`) is internal to the model
assembly; the instrument tier — the model's suite, the harness, the agent
run, and the dev-walk bridge — reads it through InternalsVisibleTo, and the
persisted save stays public. The body's structure and constants live in
`body-design.md`, `energy-system-design.md`, and `vitals-systems-design.md`;
the primary-source literature reviews live in `docs/research/`.

The world the survivor moves through is the same assembly's other half: a
route of stretches, each with its own grade and surface; the unbounded 3D
geology (`TerrainField`, supporting repeating massifs and a central
Continental Divide spine), the Unified Multi-Rate Watershed History Engine
(`AdvanceUpstreamWatershedTo`) on a 100% power-of-two nested grid (`0.25 m`
`DynamicWaterField` cell $\to$ `16 m` `WaterBlock` / `Meso` cell $\to$ **`64 m`
Unified Simulation Cell** = 1 `MacroWatershedGrid` sub-cell = 1
`LocalFluvialErosionField` tile = 1 Ecohydrology cell = 1 Godot
`TerrainStreamer3D` render batch $\to$ **`1,024 m` macro-cell** centered on
`[-512, +512)` $\to$ **`3,072 m` `MesoDrainageTile` / `HydrologyField`**
centered on `[-1536, +1536)`) spanning lazy uphill edge-connected macro
watershed discovery (`MacroWatershedGrid`), macro-aligned `16 m` mesoscale
drainage (`MesoDrainageTile`), `2 m` two-stage SPACE erosion and unified C¹
flow routing (`LocalFluvialErosionField`), closed-basin stage–storage–spill
curves $V(h)$, 1D Muskingum–Cunge channel routing $Q(\text{reach}, t)$,
boundary outflow hydrograph ring buffers `Q_out(t)`, and coupled open-channel
mountain hydraulics (`HydrologyField`), sparse active-block 2D shallow-water
solver (`DynamicWaterField`) fed directly by live watershed discharge and
stages, deterministic $O(1)$ full-year Colorado Rockies weather
(`RockiesWeatherModel`, `weather-design.md`), Front Range structural and
glacial geology (`RockiesGeologyField`, `geology-design.md`), cell-owned
history-grown vegetation and two-way ecohydrology (`ecohydrology-design.md`,
`GetCellFeatures(subX, subZ)` + `CellFeatureRevision`, seam-free `96 m` window
spin-up, 100% pure deterministic C# physics and ecology from the single shared
`worldSeed` — zero LLM calls anywhere in world, watershed, or vegetation
generation, placement, or evolution), and micro-scale obstacle wind shelter, wake turbulence, and solar
shading (`MicroShelterField`, `micro-shelter-design.md`); the clock; the
survivor's position and what they are doing; and the activities that say it.
The world advances the body in fixed world-clock steps and shortens a step only
to land exactly on an event — the ground changing underfoot, the route running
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

Correct — read the source at display time:

```csharp
hud.Legs = body.GetStatus().LegsFelt;      // the shell, through the body
hud.Legs = bodyState.FeltLineOf(GroupKind.Legs);   // the instrument tier, through the state
```

Incorrect — store a projection and refer to it:

```csharp
var felt = body.GetStatus().LegsFelt;   // a copy the body no longer updates
hud.Legs = felt;   // true when taken, wrong the next tick
```

## The harness

`harness/MikeSurvival.Harness` — drives the model end to end over its
scenarios and writes the artifacts: the day diaries and the verdict
history in `artifacts/plausibility/`. It is the producer of everything
the judges read.

## The agent run

`harness/MikeSurvival.AgentRun` — the survivor with a language model at
the wheel: an LLM driver reads the survivor's own observation (the clock,
the miles, the rations, the felt body, the ground ahead) and answers, every
two world hours, with a plan of half-hour steps — walk, rest, eat, sleep —
over the golden route. The world enforces its refusals; the driver's notes,
the block's moving and stopped hours, the body's state, and the felt words
write the diary in `artifacts/agent/`. The run has a loaded and an
unloaded mode; the unloaded mode is the judged e2e target.

## The judged suite

`tests/MikeSurvival.E2E.Judge.Tests` — the plausibility review, run end to
end. The suite builds and runs the harness in fresh temp directories,
regenerates the diaries, and puts them before an LLM physiology-plausibility
judge. The judge receives each scenario's parameters and criteria and rules on
whether a human could do the day — at these weights, on this food and water, at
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
  breathing EPOC recovery, and acute 0 °C wet gale shivering onset).
- `AgentRunJudgeTests` lets the LLM driver take the survivor over the golden
  route unloaded and puts the diary it wrote before the judge.

Standing rules:

- **Diary coverage:** every modeled system must render its observable
  facts into the diary — a system the diary never shows is a system the
  judges cannot catch.
- **Scenario sourcing:** recorded days are modeled on published protocols
  or measured field days, not invented; the sources live in code
  comments, never in the judge's copy.
- **Two-judge panel:** independent judge runs over the same diaries;
  a day passes only if every judge rules it plausible; disagreement is
  itself an escalation.
- **Verdict file:** every check run overwrites `verdicts-log.jsonl` with a
  timestamped, model-hash-stamped entry for that run — the file holds the
  latest run only.

The judges report what seems implausible and why; they do not diagnose.

## The 3D shell

`godot/` — the Godot 4.7 (.NET) 3D playground: an unbounded true 1:1 Colorado
Rockies wilderness (`2,650–2,850 m` valley floors rising `1,200–1,650 m` to
`4,000–4,350+ m` 13er/14er summits with zero vertical compression, `6–10 km`
trunk valleys, and nested far-horizon mountain rings extending `~20–25 km`)
streamed in 64 m cells (1 m hero / 2 m near / 8 m canopy horizon LODs, with
background thread preparation and per-frame GPU upload budgets) and
floating-origin rebasing directly from `MikeSurvival.Model`'s `TerrainField`,
unified `64 m` watershed/ecohydrology cells (`GetCellFeatures(subX, subZ)` +
`CellFeatureRevision`, projecting history-grown conifers, aspens, saplings,
standing snags, fallen logs, shrubs, grass, and boulders evolved
deterministically on the unified cell clock from the single shared `worldSeed`
with exact outer horizontal bounding-radius tree-vs-rock and fluvial-channel
clearance, and driving far-ring canopy impostors directly from emergent
`ConiferLAI`/`AspenLAI`; zero LLM calls anywhere in world, watershed, or
vegetation generation), and `TerrainWorld`. At startup, `WatershedGenOverlay` steps the 10,000-year Fastscape valley-carving and
drainage-network evolution across a live topographic watershed map over 10
seconds (followed by Oct-1 USGS Water Year $\to$ `Day 0` hydrological catch-up
via `AdvanceUpstreamWatershedTo`, holding on Year 10,000 until a keypress, and
staging world entry across `Stage1DiscoverWatershed`,
`Stage2StartFarRingAsync`, `Stage3StartCells`/`Stage3StepCells`, and dynamic
water initialization with live progress feedback; map toggleable during gameplay
via `M`).
Biomes render rooted 3D conifers, Colorado quaking aspens, dead snags, exposed
root runners, fractured granite outcrops, giant boulder clusters, bunched
wildflower drifts, and all surface water (rills, creeks, rivers, tarns, lakes,
and player-diverted channels) rendered from one continuous physical
water-surface heightfield $\eta(x, z, t)$ intersecting the `10,000`-year
bankfull-carved terrain bed ($h = \max(0, \eta - z_{\text{bed}})$) via
`HydrologyField`, `LocalFluvialErosionField`, and `MacroWatershedGrid` feeding
sparse active-block 2D shallow-water surfaces (`DynamicWaterField`) initialized
directly at exact watershed stage $\eta_{\text{watershed}}(t)$ and flux
$Q_{\text{watershed}}(t)$ (zero painted stream ribbons, zero focus-dependent
overbank spill), interactive log/boulder/bed-edit hydraulics, seasonal river and lake ice cover (`DynamicWaterRenderer3D`, `dynamic_water.gdshader`), live
per-cell snowpack/seepage/armor/gravel-deposit terrain shading
(`u_dyn_surface_tex`), 3D snowpack displacement (tree wells and canopy
drip-line berms weighted by living conifer density, `32°` angle-of-repose
open-water creek snowbanks with analytic surface normals, `0.8–4.5 cm`
optical snow thickness transitions, two-cascade `1024×1024` snow-track clipmap
in `SnowTracks3D` over `20×20 m` and `128×128 m` driving density/slope-branched
cohesive postholes, fluffy powder bowls, and `> ~14°` side-slope benches,
sliding `256×256` focus-warped `18×18 m` 3D displaced snow patch in
`SnowDeformMesh3D` matched to `TerrainMaterial.light()`, and single-draw-call
`8,192`-instance crumbly snow debris in `SnowDebris3D` with a `1024×1024` `R8`
analytical `DebrisShadowTexture`), live exhumed geology boulders
(`DynamicWaterRenderer3D`, with `F3` Morfac carving-speed cycling), and GPU 3D
spray/splash turbulence particles (`TurbulenceParticles3D`) driven by
`DynamicWaterField` (Forward+ unshaded energy-conserving Fresnel, Beer–Lambert
absorption, stream-space refraction and caustics, SSR, selective Froude
whitewater foam, and zero-double-fog aerial perspective), recessed water seeps,
stochastic-tiled forest-floor duff/meadow turf, and crustose-lichen granite
shaders, driven 100% by pure deterministic C# physics and ecohydrology from the
single shared `worldSeed` (zero LLM calls anywhere in world, watershed, or
vegetation generation, placement, or evolution). The survivor
moves with WASD and mouse/trackpad look under an over-the-shoulder
behind-the-back camera, while the decluttered Imperial HUD (`WalkHud.cs`,
showing °F, mph, ft/mi, fl oz/qt, and lb alongside physiological
cardio/respiratory feel from `CardioState.CardioFeltWord`), 41-stat inspector,
weather overlay, `F9` screenshot and feedback-note capture (`notes/feedback.md`),
field-recorded audio (with exact `FindNearestStream` stream proximity), and
session recorder read live `WorldReadout` frames from `src/MikeSurvival.WalkSim`.
`tools/visual_qa_workflow.py` captures six fixed Forward+ biome renders and
compares them against the Colorado reference photo library under
`references/colorado/` (rendered screenshots are audited exclusively through
fresh context-unaware blind visual inspection), and `--live-bridge` opens a
localhost dev bridge (`LiveDevBridge.cs`) for live teleporting, viewport
capture, shader hot-reload (including `"terrain"`, `"snow_deform"`, and
`"snow_debris"`), runtime asset/texture swapping, `PlacementTuning`
adjustments, and prop staging, while `--snow-bench` (`SnowBenchMode.cs`)
launches a fast-boot snow-deformation lookdev harness wired to `/bench/env`
and `/bench/restamp`. Direct progress-bar startup initializes a
`±7`-cell pre-discovered watershed (`5×5` carve signature) and reuses the
recent binary startup world cache (`WorldStartupCache`, on by default under
`godot/.world_cache/recent/`, bypassed with `--fresh-world`). `shell-design.md`.

## Order of work

In place:
- The model core: musculature, glycogen, dynamic body mass, versioned
  persistence (`SaveVersion = 2`), real food/digestion and Forbes–Hall
  multi-day energy balance (`NutritionStore`), two-node core/skin
  thermoregulation and clothing (`ThermalState`, `EnvironmentState`,
  `ClothingState`), two-state fluid/sodium balance with gastric water cap
  (`HydrationState`, `Drink`), and cardiovascular readouts (`CardioState`:
  bi-exponential heart rate recovery, thermal and dehydration drift,
  biphasic breathing rate, tunnel vision, and `VitalStatus`).
- The 1D `Route`/`World` and unbounded 3D `TerrainField`/`TerrainWorld`
  (backed by unified `64 m` watershed/ecohydrology cells) with activities
  (including thermal wake-interrupts and vital event logging),
  the harness (including the `vitals` and `short` scenarios), the agent run, the
  judged suite (`DiariesJudgeTests`, `VitalsJudgeTests`, `ShortTimescaleJudgeTests`,
  `AgentRunJudgeTests`), the physics-invariant test suite (`PhysicsInvariantsTests`),
  and the Godot 3D streaming terrain shell with floating-origin cells,
  pure deterministic cell-owned 3D wilderness features, behind-the-back
  over-the-shoulder camera, WASD + trackpad/mouse look, live vitals, drink,
  clothing, weather controls, hover-over stat explanations, the toggleable
  41-stat All-Stats Inspector (`Tab`/`I`), and real field-recorded audio with
  biomechanical footstep cadence (`AudioController.cs`).
- Typed quantities by physical dimension across the entire model (`MassKg`,
  `MassG`, `MassRateGPerMin`, `VolumeL`, `VolumeM3`, `VolumeRateLPerHour`,
  `SoluteMmol`, `TempC`, `ThermalInsulationClo`, `PowerW`, `EnergyKcal`,
  `ConcentrationMmolL`, `RateBpm`, `AreaM2`, `DischargeM3PerSec`,
  `SedimentFluxM3PerSec`, `ChannelSlope`, `ManningRoughness`, `FroudeNumber`,
  `PressureKpa`, `DensityKgPerM3`, `AngleRad`, `PrecipRateMmPerHour`,
  `IrradianceWPerM2`, `FrequencyHz`, `NumberDensityPerM3`, `ExtinctionPerMeter`,
  `WorldTimeSeconds` (signed epoch timestamp), non-negative durations
  `WorldHours`, `WorldSeconds`, `WorldYears`, `DiffusivityM2PerYear`,
  `ErodibilityPerYear`, `Fraction`), enforced by MSBuild compile-time units
  analyzers (`MSU001`/`MSU002`) and contract-gate tests
  (`NoModelMemberDeclaresABareDouble`,
  `SnowAndPrecipitationTypesDeclareNoBareFloatOrDouble`,
  `LocalFluvialTypesDeclareNoBareFloatOrDouble`,
  `ModelPhysicsFilesDoNotCallToDisplayDoubleExceptLegacyAllowlist`) so no
  `public` or `internal` member of `src/MikeSurvival.Model` declares a bare
  `System.Double` or unwraps `.ToDisplayDouble()` inside model physics.

- Integrated world systems: deterministic $O(1)$ full-year Colorado Rockies
  weather (`RockiesWeatherModel` sharing `worldSeed` and Oct-1 USGS Water Year
  snowpack spin-up), topographic mountain wind (`RockiesWindField`), Front
  Range structural/glacial geology and lag boulders (`RockiesGeologyField`),
  micro-scale obstacle wind shelter, wake turbulence, snow-surface datum, and
  3D sun-ray shading (`MicroShelterField` with single-pass canopy wind
  coupling), the **Unified Multi-Rate Watershed History Engine
  (`AdvanceUpstreamWatershedTo`)** combining Tier-1 stateful `MacroWatershedGrid`
  (centered `[-512, +512)` `1,024 m` macro-cell containers of `16 × 16` `64 m`
  unified sub-cells nesting `3 × 3` inside `3,072 m` `Meso`/`Hydrology` tiles,
  owning **per-`64 m`-sub-cell** `LastUpdatedWorldTime` — strictly disjoint
  watershed partitions even across ridge-straddling macro-cells — snowpack SWE,
  first-class persisted/queryable `SoilSaturationFrac` + subsurface water table,
  basin $V(h)$, river/lake ice, Todini (2007) storage-consistent 1D
  Muskingum–Cunge $Q_{\text{macro}}(\text{reach}, t)$, sparse active-exit
  `Q_out(t)` ring buffers with canonical slot epochs, exact hourly-to-daily
  rollup, sub-hour live accumulator, and deterministic replay guard, plus
  cell-owned history-grown vegetation/rocks/structures via
  `GetCellFeatures(subX, subZ)` and `CellFeatureRevision`) with stateless LRU
  geomorphology caches (`MesoDrainageTile` `16 m` valley-guide Fastscape $\to$
  `LocalFluvialErosionField` `2 m` 2-stage SPACE regolith+bedrock erosion and
  unified C¹ flow projection), lockstep watershed-batch advancement per fixed
  canonical world-clock tick (Oct-1 water-year daily spin-up `< Day -14`,
  canonical `1 hr` ticks `>= Day -14`, direct per-tick Darcy/backwater/canopy/
  dispersal exchange across shared internal borders, sparse `Q_out(t)` ring
  buffers bridging rare async upstream boundaries, symmetric `worldSeed` ridge
  divides), persisted off-screen pond/trench/dam evolution, strict
  single-`worldSeed` determinism (discovery-order invariance including
  basin-invariant Fastscape base-level and `96 m` window ecohydrology spin-up,
  `Parallel.For` thread-order invariance with canonical global `(worldSubZ,
  worldSubX)` tie-breaks, pure `(worldSeed, x, z, worldTime)` weather forcing,
  and reversible backward day-jump reset), `CellFeatureRevision` /
  `WaterStageRevision` / `CarveRevision` / `BedRevision` 1:1 Godot cell-mesh
  sync (with far-ring impostors driven by emergent `ConiferLAI`/`AspenLAI`),
  direct progress-bar startup with an on-by-default binary startup world cache
  (`WorldStartupCache`, keyed by `(worldSeed, initialStartTimestamp)` and
  bypassed via `--fresh-world`), and sparse dynamic 2D shallow-water simulation (`DynamicWaterField`, `44 m` active /
  `64 m` unload bubble) coupled directly to live watershed discharge and pond
  stages with 8-way sliced vertical / cross-block conservative slow-physics
  scheduling, per-cell Hock snowmelt, open-water snowfall, Green-Ampt
  infiltration, Darcy subsurface seepage, seasonal river and lake ice cover
  (Ashton modified Stefan growth, Sturm snow conductivity, Michel / Turcotte &
  Morse velocity/Froude limits, Bilello spring decay, bedfast mass conservation,
  and ice surface seal), Wong-Parker/Exner fluvial dirt carving, Parker
  armoring, 32-degree bank slumping, geology boulder exhumation, live terrain
  surface-state shading (`u_dyn_surface_tex`), 3D snowpack morphology
  (living-density conifer tree wells/drip-line berms, `32°` angle-of-repose
  creek snowbanks, `0.8–4.5 cm` optical snow thickness, isothermal rotten
  spring snow 1.5–3+ ft postholing, Richmond et al. (2019) cubic snow terrain
  locomotion resistance with kinematic leg-extraction speed ceilings and
  ATP 3-90.97 broken-trail relief (`0.35 m` lookahead), deterministic
  postholing gait irregularity, and dynamic 3D snow footprints via
  `SnowTrackField` / `TerrainWorld.SnowTracks` rendered across a two-cascade
  `1024×1024` clipmap (`SnowTracks3D`), a sliding `256×256` 3D displaced patch
  (`SnowDeformMesh3D`), and instanced snow debris with analytical directional
  cast shadows (`SnowDebris3D`), tuned in `--snow-bench` (`SnowBenchMode.cs`)
  and evolved by snowfall infill, wind drift, melt ablation, and Kelvin
  rounding), GPU 3D turbulence particles (`TurbulenceParticles3D`), 3-tier pure
  3D discrete snowfall + `128×128` spatial tree/boulder wind, trunk-blocking,
  and Beer–Lambert canopy interception (`Precipitation3D`), and 3D dynamic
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
  blowing-snow and blizzard cases (`design/weather-design.md` §8-§9).

Next:
- Additional body and survival systems chosen and verified one pass at a time
  through conservation tests, step-invariance tests, and the judged suite.
