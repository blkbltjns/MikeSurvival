# The World — Design

The world the survivor moves through: ground geometry (`Route` for 1D scenarios
and `TerrainField` for 3D open terrain), a clock, the body, and what the
survivor is doing. It lives in `MikeSurvival.Model` beside the body, on the
same netstandard2.1 surface and under the same contract gate — every quantity
it shows or takes is a typed unit, and no member of its surface declares a raw
double.

## The 3D terrain field and centered 3×3 spatial hierarchy

`TerrainField` is an unbounded deterministic procedural geology field keyed to a
single shared `worldSeed` on the canonical **centered 3×3 power-of-3 spatial
grid** (`WorldGrid`, `src/MikeSurvival.Model/WorldGrid.cs`): at every level
`L0..L9`, cell side length is `2 × 3^k` m, cell `(0, 0)` is centered on `(0, 0)`
(`[-Side/2, +Side/2)`), and every parent is the exact `3 × 3` union of its 9
children (`{3p - 1, 3p, 3p + 1}` along each axis):

- **`L0 = 2 m` (Cell):** ground-truth physical resolution of Stage B landscape
  evolution, `2 m` watershed hydrology, and ecohydrology soil/water queries
  (`4 m²`).
- **`L1 = 6 m`** (`3 × 3` L0): far chunk mesh LOD step and ecohydrology crown
  crowding grid (`36 m²`).
- **`L2 = 18 m`** (`3 × 3` L1): Stage A C¹ Catmull-Rom resample grid and
  ecohydrology spin-up micro-tile & overlap apron (`324 m²`).
- **`L3 = 54 m` (Container)** (`3 × 3` L2 = `27 × 27 = 729` L0 cells,
  `2,916 m²`): uniform lossless paged Stage B storage (`StageBL3Container`,
  ~81 B/cell), streamed 3D chunk in `TerrainStreamer3D`, `WorldCellStore` cell,
  `EcohydrologyField` cell, `RockiesGeologyField` boulder cell,
  `DynamicWaterField` default unload radius, Stage A Voronoi
  node spacing, and `UnifiedWatershedPartition` D8 lattice.
- **`L4 = 162 m`** (`3 × 3` L3).
- **`L5 = 486 m`** (`9 × 9 = 81` L3 containers, centered `[-243, +243)`):
  `WatershedGenOverlay` framing block and Stage A
  `L2Page` sparse storage page (`27 × 27` L2).
- **`L6 = 1,458 m`** (`3 × 3` L5 = `27 × 27` L3, centered `[-729, +729)`):
  Stage A 4-sided open solve apron & frozen collar (`27` L3 nodes), `L3Page` sparse
  storage page, and Far-Ring Ring 1.
- **`L7 = 4,374 m`** (`3 × 3` L6): `UnifiedWatershedPartition` collar (`81` L3
  nodes) and Far-Ring Ring 2.
- **`L8 = 13,122 m` (Sector)** (`3 × 3` L7 = `243 × 243` L3, centered
  `[-6,561, +6,561)`): **unified Stages 2–4 spin-up tier & upstream feeder
  cap** (`4.1 mi` radius — Stage B `2 m` carving + `2 m` Hydrology + `300 yr`
  Ecohydrology), and Stage A initial solve core & FIFO batch cap.
- **`L9 = 39,366 m`** (`3 × 3` L8, centered `[-19,683, +19,683)`): **Stage 1
  (Stage A) coverage tier** (`24.5 × 24.5 mi`, `12.2 mi` radius) and Far-Ring
  Ring 3 horizon.

Centered 3×3 subdivision (`2 × 3^k` m) keeps an exact center cell surrounded by
8 symmetric neighbors at every scale with `(0, 0)` dead-center across all levels
and zero alignment offsets, while keeping `L0 = 2 m` as the sole ground-truth
physical cell (coarser levels are indexing, chunking, and paging containers
only) prevents coarse averaging drift. Growing Stage A frozen-terrain strips
with 4-sided `L6` collars and FIFO flush-batching capped at `L8` eliminate
arbitrary sector borders and cross-fade blending, hold committed ground
permanently immutable under the survivor, bridge closed loops seamlessly across
all touching frozen edges, and amortize collar cost under fast movement. The
two-tier coverage and spin-up split (`L9` for Stage A, `L8` for all spin-up)
matches real Rockies sightlines and physics with zero extra intermediate tier:
`L9` (`12.2 mi` radius) spans full mountain horizon vistas with 8+ miles of
upstream Stage A drainage feeding `L8`, while `L8` (`4.1 mi` radius) resolves
headwater creeks and side valleys cleanly to their divides at `2 m` while
bounding compute against 30-mile trunk rivers and keeping the entire
surrounding `8.15 × 8.15 mi` landscape spun up through Stages 2 + 3 + 4.

`TerrainField` runs at **unconditional true 1:1 Colorado Rockies vertical and
horizontal scale** (`ContinentalDivideSpine` backed by `VoronoiRockiesTerrain`
with `ValleyDatumAslMeters = 2,400 m` `[D]`, `ElevationAslMeters =
ValleyDatumAslMeters + LocalElevationMeters` spanning `~2,450–4,450 m` /
`~8,000–14,600 ft` ASL with zero vertical compression). Stage A
evaluates one global continuous jittered Delaunay/Voronoi lattice at `L3 = 54 m`
spacing (`wx = (wix + jx) * 54`) resampled onto continuous `L2 = 18 m` C¹
Catmull-Rom sparse pages (`L3Page` / `L2Page`, pure storage with zero sector
seams and zero cross-fade blending): startup freezes the initial `L8` core and
expands outward to `L9` (`EnsureL9CoverageAround`), and subsequent movement
solves only newly exposed unfrozen strips padded on all 4 sides by `L6 = 1,458 m`
(`27` L3 nodes) against permanently immutable already-frozen boundaries through
a strict FIFO queue on the dedicated `StageA-L9` background thread with
automatic `>= 4` flush-batching capped at `L8` (`geology-design.md` §1.1). Spawn
lands directly at `(0, 0)` on whatever Rockies
landform the world seed holds with zero valley-bench anchor search. Across
montane valleys up past real treeline (`~3,380–3,550 m` ASL), alpine tundra
(`3,500–3,950 m` ASL), and Front Range **13er/14er granite summits at
`4,000–4,450 m` ASL**, winding valley-contour trails (`< 3,320 m` ASL) and
true-ASL elevation/slope/aspect surface classification cover all eight modeled
ground types (`grass`, `dirt`, `rock`, `snow`, `gravel`, `road`, `sand`, `mud`),
with shaded north-facing slopes holding snow lower (`SnowLineBase = 3,820 m`
ASL, `-120 m` N aspect). Surface class follows slope, regolith retention, and
timberline — never elevation alone: `rock` is exposed only where hillslope
regolith retention fails (the shared `SmoothStep(0.58, 0.85, tan θ)` regolith
fade `>= 0.85`, `tan θ >= ~0.78` / `~38°`; Carson & Kirkby 1972; Roering et al.
1999) or on fractured faces (`tan θ >= 0.52` coarse and `>= 1.0` over `1.5 m`);
`gravel` talus/scree appears only above timberline
(`TimberlineAslMeters = 3,450 m` `[D]`, the `GDD_5 ≈ 240 °C·d` isotherm of
`ecohydrology-design.md` §3 A.2, within the Front Range `3,350–3,550 m` range of
Arno & Hammerly 1984) on slopes at or above the scree angle of repose onset
(`78 %` — coincident with the bedrock threshold, so no talus below timberline — at timberline $-$ `100 m` easing to `58 %` at timberline $+$ `150 m`,
≈ `30°`; Carson & Kirkby 1972), and on wetted channel beds and cobble bars.
Every other surface — including gentle alpine ground — is vegetated `grass`
(Kobresia/Carex/forb tundra turf above timberline, forest-floor grass/forb
below; Billings & Bliss 1959) with patchy bare-soil `dirt` whose area fraction
rises with slope and with fellfield exposure above timberline (deterministic
moisture-noise patches), so no elevation band is classified 100 % rock or
gravel. Wet banks above `0.32` wetness fall through to the same slope/regolith
rules unless the cell is a wetted channel or a high-wetness (`>= 0.60`) cobble
bar. It answers
`ElevationAt(x, z)`, `RawElevationAt(x, z)`, `SurfaceAt(x, z)`,
`IsTrailAt(x, z)` (which identifies the backcountry trail corridor from raw
geology even where wet stream crossings override `SurfaceAt` to `gravel`),
`WaterAt(x, z)`, `GradientAt(x, z)`, `AspectAt(x, z)`, and directional slope
`GradeAlong(x, z, dirX, dirZ)` at any coordinate with zero pregeneration.

`StageBCoverageManager` (dedicated `StageB-L8` worker), `GpuStageBCompute`
(dedicated `StageB-GPU` thread-owned local `RenderingDevice`),
`StageBSubBasinSolver` (shared finalization), `UnifiedWatershedPartition`,
`UnifiedWatershedForcing`/`UnifiedWatershedPhysicsParams`, `GpuWatershedCompute`
(dedicated `Watershed2m-GPU` thread-owned local `RenderingDevice`), and
`HydrologyField` provide coupled geology-first
drainage, continuous `L0 = 2 m` natural sub-basin carving, and full-watershed
`2 m` snow/soil-moisture/overland-runoff physics over `TerrainField`
(`watershed-streaming-design.md`, `hydrology-design.md`,
`watershed-carving-design.md`):

- **Natural sub-basin partition, transient Stage B `2 m` carving & uniform lossless paged `StageBL3Container` storage (`UnifiedWatershedPartition` + `StageBCoverageManager` + `GpuStageBCompute`):**
  `UnifiedWatershedPartition` traces D8 on the frozen Stage A `L3 (54 m)`
  lattice (`Cells2mPerL3 = 27`, `PartitionCoverageBox` / `PartitionAroundPoint`)
  and splits watersheds bottom-up along real topographic ridgelines and river
  confluences into natural sub-basins (`A_min = 0.6`, `A_target = 1.8`,
  `A_max = 3.5 sq mi`, `PartitionMaxBBox2mCells = 4.5M`), computing conserved
  `TotalBankfullRunoffM3PerSec` per sub-basin. Because real ridgelines carry zero
  cross-flow, solving continuously at `L0 = 2 m` per natural sub-basin strictly
  on Vulkan GPU (`GpuStageBCompute` on its dedicated `StageB-GPU` thread-owned
  local `RenderingDevice` via `IStageBSubBasinCompute` attached by
  `TerrainField.AttachStageBCompute`, fail-fast with zero CPU fallback, shaders
  `stageb_basin_prepare.glsl` + `stageb_basin_step.glsl`, 30 Holocene steps of
  Shobe 2017 SPACE + Heimsath 1997 weathering + Matsuoka 2001 frost cracking +
  Roering 1999 nonlinear creep & `33°` talus slumping, finalized via
  `StageBSubBasinSolver.FinalizeFromSolvedFields`) guarantees zero tile carving
  seams and zero checkerboard boundaries while keeping live `2 m` GPU hydrology
  VRAM bounded within the **Real Trees & Real Water** slider radius (capped at
  `DefaultMaxResidentVramBytes = 2.5 GB` when `Infinite`). Sub-basin outputs
  (`StageBSubBasinOutput`) are strictly transient solve workspaces: solved `L0 (2 m)` cells unpack immediately into uniform
  lossless paged **`StageBL3Container`** storage (`27 × 27 = 729` `L0` cells per
  `L3` page, ~81 B/cell lossless 8-byte `MikeSurvival.Units` + 1-byte `Flags`,
  L3-bucketed `StreamReachSegment`s, `DefaultMaxCachedL3Containers = 131_072`),
  discarding all empty exterior bounding-box corners (`~2.5 GB` lossless for all
  of `L8`) with zero creek-vs-dry split and zero distance-based quantization
  (acting as an unbounded 2D sparse array with O(1) cross-border bilinear
  sampling and uniform precision everywhere to preserve strict observer
  independence). `Bedrock = Surface - Regolith`, `WaterSurface = Surface +
  WaterDepth`, `BaseDischarge = Bankfull / BankfullFlowScale`, and open-channel
  width/speed/slope/Froude/flow-dir are derived on the fly via
  `HydrologyField.SolveOpenChannelHydraulics` while live `GpuWatershedCompute`
  forms new creeks and seeps on any saturated `L0` cell.
- **Two-tier coverage, unified Stages 1–4 spin-up (`L9` / `L8`) & dedicated async worker threads:**
  Stage 1 (Stage A growing frozen-terrain strips on `StageA-L9`, strict FIFO
  queue with `>= 4` flush-batching) stays solved across **`L9` (`39,366 m` /
  `12.2 mi` radius)**. Stages 2 + 3 + 4 (Stage B `2 m` carving on `StageB-L8` +
  `StageB-GPU` + `2 m` Hydrology Oct 1 $\to$ now spin-up + Ecohydrology `300 yr`
  forest spin-up on `Ecohydrology-L8`) spin up together on **every cell inside
  `L8` (`13,122 m` / `4.1 mi` radius)**, prioritizing the survivor's sub-basin
  and all `L8`-bounded upstream feeder sub-basins in upstream-to-downstream
  topological order first (trunk rivers entering beyond `L8` inherit conserved
  Stage A `L9` runoff at the `L8` edge) and then completing all remaining
  sub-basins across `L8`. As the survivor moves, every new cell entering `L8`
  immediately enters the strict FIFO queue (`StageBCoverageManager.EnqueueL8CoverageAround`
  with automatic `>= 4` flush-batching, `DefaultMaxCachedSubBasins = 64`) for Stages
  2 + 3 + 4 together. Across the shell, all six simulation workers (`StageA-L9`,
  `StageB-L8` + `StageB-GPU`, `Ecohydrology-L8`, `Watershed2m-GPU`,
  `DynamicWater-Local`, and `Weather-Wind`) run on dedicated background threads
  publishing lock-free immutable snapshots while the main thread handles input,
  HUD/audio, SceneTree swaps, and snapshot reads with zero waits or `_rd.Sync()`.
- **Unified `L0 = 2 m` live full-watershed Vulkan GPU hydrology (`GpuWatershedCompute`):**
  `UnifiedWatershedPartition.BuildStatic2mBasinGrid` reads exact carved Stage B
  elevation and regolith depth from paged `StageBL3Container`s into
  `UnifiedCell2mStatic` (`16 B`) + `UnifiedCell2mDynamic` (`32 B` ping-pong
  SSBOs) resident on the dedicated `Watershed2m-GPU` thread-owned local
  `RenderingDevice` across the active sub-basin plus solved neighbors within the
  **Real Trees & Real Water** slider radius (capped at `2.5 GB` VRAM when
  `Infinite`) and composited seamlessly into the shared `512 m` clipmap
  `u_surf_hydro_tex` (zero CPU fallback; fail-fast if Vulkan compute is
  unavailable), linking sub-basins strictly downhill by `SubBasinMouthHydrograph`
  (`1-min` ring buffer) junction handoffs.
  One shared solver specification (`UnifiedWatershedConstants` /
  `UnifiedWatershedPhysicsParams`) advances every
  `2 m` cell through Stage-1 Oct-1 $\to$ `Target - 6 h` diurnal snow/soil
  spin-up (`drainSurfaceExcess = 1`), Stage-2 final `6 h` (`360` 1-min ticks),
  and strict Day 1+ canonical 1-minute vertical (`watershed_2m_vertical.glsl`:
  rain, canopy interception, snow, Hock melt, Hood sublimation, bounded
  Green–Ampt `0` on bedrock, Priestley–Taylor ET, root uptake, conservative Darcy
  seepage above `S_fc = 0.5024` exfiltrating as headwater springs) + sparse
  `Tile16x16` `DispatchIndirect` `0.25 s` Bates/Audusse 2D SWE
  (`watershed_2m_build_tiles.glsl` + `watershed_2m_surface_swe.glsl` with
  `20×20` LDS 2-substep fusion, dry-pond rim filling, downslope re-infiltration,
  and live `2 m` terrain delta edits `ApplyTerrainDelta2m`).
  `TerrainField.AttachUnified2mHydrology(IUnified2mHydrologySource)` couples
  walking-scale `2 m` queries and binds `EcohydrologyField`
  (`SetLocal2mSoilSaturationProvider`, `SetClimateSummary2mProvider`), which owns
  per-`L3 = 54 m` container timestamps (`LastUpdatedWorldTime`) and individual
  ecohydrology history (`GetCellFeatures(subX, subZ)` + `CellFeatureRevision`)
  from the single shared `worldSeed`, exchanging typed vegetation and weather
  coupling frames via `EcoWeatherCouplingTypes.cs` (`SubCellVegetationCoupling`,
  `WatershedWeatherForcing`, `WatershedSynopticInstant`,
  `WatershedTickWeatherFrame`, `WatershedWeatherSamplers`).
- **Closed-form open-channel mountain hydraulics:** Every active reach solves
  uncapped coupled hydraulics directly from routed `DischargeM3PerSec` ($Q$)
  and `ChannelSlope` ($S$): Leopold & Maddock (1953) / Hey & Thorne (1986) Type
  III gravel-bed width $W = 2.73 \, Q^{0.50}$, Rickenmann & Recking (2011)
  velocity with Colorado cobble-boulder $D_{84} = 0.14\text{ m}$ (Jarrett 1984),
  exact mass continuity $D = Q / (W V)$, Chow (1959) parabolic cross-section
  geometry ($H = 1.5 \, D$, $P = W + \frac{8 H^2}{3 W}$, $R_h = A / P$),
  equivalent `ManningRoughness`, and `FroudeNumber` $Fr = V / \sqrt{g D}$.

Each **`L3 = 54 m × 54 m` (`177 × 177 ft`) container** (`(subX, subZ)`,
centered on `[subX * 54 - 27, subX * 54 + 27)`, holding `27 × 27 = 729`
physical `L0 = 2 m` ground cells (`2,916 m²`) and matching `WorldCellStore` and
Godot `TerrainStreamer3D` render chunks 1:1 with zero separate spawning layer)
owns its history-grown vegetation, geological rocks/overhangs (including
10,000-year Holocene stream-exhumed `GeologyBuriedBoulder` lag boulders where
`ShouldExhume(boulder, carvedBedElev)` holds, deduplicated cleanly with
`DynamicWaterField` while un-incised hillside boulders remain hidden
underground, plus volumetric soil stoniness `SoilCobbleFractionFrac`), and
player structures (`ecohydrology-design.md`, `geology-design.md`), exposed via
`GetCellFeatures(subX, subZ)` and `CellFeatureRevision` as `WorldFeature`
records (`ConiferTree`, `DeciduousTree`, `DeadfallLog`, `Boulder`,
`RockOverhang`, `BrushPatch`, `WaterSeep`, `TrailCairn`, `AnimalSign`,
`TreeStump`, `FallenStick`) with
survival properties (dry/damp fuel kg, wind/rain shelter fractions, water yield,
ecological state) and dictionary persistence, while reading each organism's
exact `L0 = 2 m` ground cell state (`IUnified2mHydrologySource` +
`StageBL3Container`) for drought stress, firewood moisture, grass curing, and
placement. Every forest stand, tree, sapling, standing snag, fallen log, shrub,
and grass patch emerges 100% from pure deterministic C# physics and ecology
driven by the single shared `worldSeed` and unified clock (spun up seam-free
across a `90 m × 90 m` window — `L3 = 54 m` core + `L2 = 18 m` overlap apron =
`5 × 5` L2 micro-tiles, `3 m` sun/space grid, `L1 = 6 m` crowding grid —
committing only stems inside the centered `54 m` core) — zero LLM calls anywhere
in world, watershed, or vegetation generation, placement, or evolution. Player
disturbances (felling trees, digging trenches, building log dams) mutate the
owning `L3` container/`L0` cell state (`ApplyTerrainDelta2m` for live
excavation) directly so sunlight, snowpack, soil moisture
(`SoilSaturationFrac`), and succession respond physically over time.

`TerrainWorld` advances the same `Body` over unbounded `TerrainField` and its
`L0 = 2 m` physical cells / `L3 = 54 m` containers on a fixed monotonic
`StepLength` grid with smooth between-step projection, sleep dilation, thermal
wake-interrupts, vital event logging, and `TerrainWorldState` persistence.

## The route

`Route` is the ground: an ordered list of `Stretch` records, each a length, a
grade in route order (rise over run, positive where the ground climbs as
position increases), and the surface name the body's terrain table is keyed
by. The route answers where a position falls, how much stretch is left in a
direction of travel, the grade facing that direction, the surface underfoot,
and the height the grades put the ground at. It is immutable and inert: a
route never advances time and never moves.

Position is metres from the route's near end, held inside the route — a
position past either end reads the end. Walking back flips the sign of the
grade the body moves on, so the same ground costs what it costs in the
direction it is crossed.

## Time: steps and events

The body is a stepped integrator whose state depends on the order of its ticks
— coupling countdowns armed by drains, and
fast and slow refill pools are all path-dependent. Nothing in the world may
solve the body forward in closed form, so the world advances it in fixed steps
of its own `StepLength`. The recorded scenarios run a world-clock minute: the
harness timeline's step, and the coarsest that keeps the fast refill pool
honest. The walk playground runs a quarter second, because a step is also how
long a decision waits before the body acts on it — a survivor who holds a key
should walk, not stand until the next world minute — and a finer step is
strictly the more faithful integration of the same laws.

A frame hands the world the real seconds it took; the world adds them to
`WorldState.PendingSeconds` and advances whole steps out of what it has. The step
grid hangs on the world's own monotonic `ElapsedSeconds`, never on frames, so
the same span of world time leaves the same state however it was delivered.
Two clocks carry that: `HourOfDay` is the phase of the day, which wraps at
midnight and is what the body's circadian term and a planned wake hour read,
while `ElapsedSeconds` is the monotonic total, which never wraps.

A step is shortened only to land exactly on an event:

- **The ground changing underfoot** — the stretch edge ahead, at the pace the
  last step was credited. The pace is assumed constant across that one step,
  which is the same assumption the body's own step makes.
- **The route running out** — the same edge, at distance zero, which ends the
  activity.
- **An hour an activity ends at** — the instant is fixed when the activity
  opens, so an hour already past is sought in the day ahead rather than firing
  the moment it is reached.

Player intent is an event too: giving the world a new activity advances the
pending time to that instant at the old activity, then opens the new one. A
decision lands when it is made rather than at the next step.

Sleep dilates the clock — the world clock's own ×20 while the current activity
is sleep — but it never changes the step. Asleep, a real second is twenty
world seconds, so a frame advances twenty times as many steps; each is still one
world minute of body.

## Reads

Between steps the world is read, not advanced. `PositionMeters` projects the
pending time at the pace the last step was credited, held at the route and
at the next event; the elevation, surface, and distance-left reads follow the
projected position, while `SurfaceName` for the body's step is the ground
underfoot at the *settled* position. Every body quantity stands at its last
advanced value — the tanks do not interpolate — and a read never changes
anything, which the suite pins.

## Activities

`Activity` is what the survivor is doing: the pace asked for, the hand load
carried, whether the act moves the body, and — for the activities that end on
their own — the condition that ends it. `Locomotion` walks at a pace in a
direction until the world is told otherwise or the route runs out; `Idling`
stands, holding whatever the hands hold, and is what the world rests on with
an empty queue; `SleepingUntil` sleeps to an hour of day; `RestingUntil` rests,
awake, until a group's tank is back at a target.

Activities sit in a queue, so they need one shared type. The body's own acts
stay immutable records with compile-time overload dispatch: the world lowers a
`Locomotion` onto the walk act or the one-hand carry, an `Idling` onto the
stand or the sustained hold, and sleep onto the stand with the body asleep.
The activity is the survivor's intent, not the body's answer — the body's caps
still decide the pace, and the pace it credits is what moves the survivor.

The world keeps a bounded log of what happened: the ground changes, the
arrivals, the activities opening and ending, each stamped with the world
seconds it happened at. The session log and the tests read that log.

## Refusals

A refused act is not a stopped world. The body refuses an act at initiation
when its demand is above the strength floor and the group cannot pay it; the
world then advances the stand for that step, keeps the clock running, and reports
the refusal in plain words. Time passes whether or not the survivor can do
what they meant to.

## Persistence

`WorldState` is the world's whole save: the phase of the day, the monotonic
elapsed time, the position, the odometer, the direction, and the pending
seconds. It carries the same `Clone`, `ToDictionary`, and `FromDictionary`
shape as the body's state, so a session saves the body and the world as two
frozen dictionaries and restores both exactly. Nothing recovers while the
world is not being run.

## What the world is not

The world does not know about keys, cameras, pixels, or engines: the shell
maps its controls onto activities and draws the route's own elevations, so the
ground the figure stands on is the ground the body moves on. The world
also does not solve the body: there is no closed form for a tank, a pace cap,
or a hold, and the world never pretends otherwise. What it solves exactly is
the world's own geometry and clock — where the ground changes, when the route
ends, what hour it is — and those instants are exact to the microsecond.
