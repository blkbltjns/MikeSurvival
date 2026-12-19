# The World — Design

The world the survivor moves through: ground geometry (`Route` for 1D scenarios
wrapped by `World`, and `TerrainField` for 3D open terrain wrapped by
`TerrainWorld` with weather, water, snowpack, and micro-shelter), a clock, the
body, and what the survivor is doing. It lives in `MikeSurvival.Model` beside
the body, on the same netstandard2.1 surface and under the same contract gate —
every quantity it shows or takes is a typed unit, and no member of its surface
declares a raw double.

## The 3D terrain field and centered 3×3 spatial hierarchy

`TerrainField` is an unbounded deterministic procedural geology field keyed to a
single shared `worldSeed` on the canonical **centered 3×3 power-of-3 spatial
grid** (`WorldGrid`, `src/MikeSurvival.Model/World/WorldGrid.cs`): at every level
`L0..L9`, cell side length is `2 × 3^k` m, cell `(0, 0)` is centered on `(0, 0)`
(`[-Side/2, +Side/2)`), and every parent is the exact `3 × 3` union of its 9
children (`{3p - 1, 3p, 3p + 1}` along each axis). Levels `L0..L9` belong
exclusively to `WorldGrid` (adaptive surface-water levels use `W0..W5` in
[live-watershed.md](live-watershed.md)):

- **`L0 = 2 m` (Cell):** ground-truth physical resolution of Stage B landscape
  evolution, `2 m` watershed hydrology, and ecohydrology soil/water queries
  (`4 m²`).
- **`L1 = 6 m`** (`3 × 3` L0): far cell mesh LOD step and ecohydrology crown
  crowding grid (`36 m²`).
- **`L2 = 18 m`** (`3 × 3` L1): Stage A C¹ Catmull-Rom resample grid and
  ecohydrology spin-up micro-tile & overlap apron (`324 m²`).
- **`L3 = 54 m` (Container)** (`3 × 3` L2 = `27 × 27 = 729` L0 cells,
  `2,916 m²`): uniform lossless paged Stage B storage (`StageBL3Container`,
  `56 B/cell` uniform across 7 typed scalar arrays), streamed 3D cell in
  `TerrainStreamer3D`, `WorldCellStore` cell, `EcohydrologyField` cell,
  `RockiesGeologyField` boulder cell, `DynamicWaterField` default unload
  radius, Stage A Voronoi node spacing, and `UnifiedWatershedPartition`
  four-neighbor drainage lattice.
- **`L4 = 162 m`** (`3 × 3` L3).
- **`L5 = 486 m`** (`9 × 9 = 81` L3 containers, centered `[-243, +243)`):
  `WatershedGenOverlay` framing block and Stage A `L2Page` sparse storage page
  (`27 × 27` L2).
- **`L6 = 1,458 m`** (`3 × 3` L5 = `27 × 27` L3, centered `[-729, +729)`):
  Stage A 4-sided open solve apron & frozen collar (`27` L3 nodes), `L3Page`
  sparse storage page, `UnifiedWatershedPartition` collar (`27` L3 nodes per
  edge), and Far-Ring Ring 1 outer half-width (`±1,458 m` radius from player,
  `2 × L6` full span).
- **`L7 = 4,374 m` (Sector)** (`3 × 3` L6 = `81 × 81` L3 = `6,561` L3 pages,
  centered `[-2,187, +2,187)`): unified terrain carving, `2 m` hydrology, and
  `300 yr` ecohydrology scheduling tier (`~2.2 km` / `1.36 mi` half-width) and
  Far-Ring Ring 2 outer half-width (`±4,374 m` radius from player, `2 × L7`
  full span).
- **`L8 = 13,122 m`** (`3 × 3` L7 = `243 × 243` L3, centered
  `[-6,561, +6,561)`): Stage A initial solve core.
- **`L9 = 39,366 m`** (`3 × 3` L8, centered `[-19,683, +19,683)`): Stage A
  regional coverage tier (`24.5 × 24.5 mi`, `19.7 km` / `12.2 mi` half-width).
  Far-Ring Ring 3 extends to outer half-width `±19,764 m` (`~L9` full width),
  and Ring 4 extends the distant rendering horizon to outer half-width
  `±58,320 m` (`58.3 km` radius from player).

Centered 3×3 subdivision (`2 × 3^k` m) keeps an exact center cell surrounded by
8 symmetric neighbors at every scale with `(0, 0)` at the center across all levels.
The drainage survey samples the L3 lattice. The geological and live solvers
use 2 m columns with finer hydraulic and terrain detail. Stage A solves fixed terrain domains
with a four-sided L6 apron. Each domain first solves its lower-ranked neighbors.
These dependencies fix the contributing boundary data for erosion and drainage.
Committed domains supply terrain and tarn data across storage page boundaries.
L9 supplies Stage A terrain coverage. Each L7 sector owns the public pages
in its core. [Growing coverage](watershed-footprint.md#what-changes-when-coverage-grows)
leaves neighboring cells and their clocks intact, including at corners.
The ongoing physical processes can still reshape the ground and move streams.
For every requested catchment, the [finite upstream survey](watershed-footprint.md)
also selects contributors in the L6 collar (`135 × 135` L3 = `7,290 m`). Discovery of the full set of
catchments does not require immediately advancing every sector outlet.

`TerrainField` runs at **unconditional true 1:1 Colorado Rockies vertical and
horizontal scale** (backed by `VoronoiRockiesTerrain` with
`ValleyDatumAslMeters = 2,400 m` [D], `ElevationAslMeters = ValleyDatumAslMeters
+ LocalElevationMeters` spanning `~2,450–4,450 m` / `~8,000–14,600 ft` above sea
level (ASL) with zero vertical compression). Stage A evaluates one global
continuous jittered Delaunay/Voronoi lattice at `L3 = 54 m` spacing
(`wx = (wix + jx) * 54`) resampled onto continuous `L2 = 18 m` C¹ Catmull-Rom
sparse pages (`L3Page` / `L2Page`, pure storage with zero sector seams and zero
cross-fade blending): startup freezes the initial `L8` core and expands outward
to `L9` (`EnsureL9CoverageAround`), and subsequent movement fills missing
world-aligned domains using an L6 (`1,458 m`) apron and the frozen boundaries
supplied by their lower-ranked neighbors on the dedicated `StageA-L9`
background thread ([geology-design.md](geology-design.md) §1.1). Default shell spawn lands
at `(5,070, -4,704) m` (`~3,048 m` / `10,000 ft` ASL) on whatever Rockies landform the world seed holds with
zero valley-bench anchor search. Across montane valleys up past real treeline
(`~3,380–3,550 m` ASL), alpine tundra (`3,500–3,950 m` ASL), and Front Range
granite summits at `4,000–4,450 m` ASL, winding valley-contour trails
(`< 3,320 m` ASL) and true-ASL elevation/slope/aspect surface classification
cover all eight modeled ground types (`grass`, `dirt`, `rock`, `snow`,
`gravel`, `road`, `sand`, `mud`), with shaded north-facing slopes holding snow
lower (`SnowLineBaseAslMeters = 3,820 m` ASL, `-120 m` N aspect). Surface class
follows slope, regolith retention, and timberline — never elevation alone:
`rock` is exposed only where hillslope regolith retention fails (the shared
`SmoothStep(0.58, 0.85, tan θ)` dry-granular friction/repose fade `>= 0.85`,
`tan θ >= ~0.78` / `~38°`; Carson & Kirkby 1972 [D]) or on fractured faces
(`tan θ >= 0.52` coarse and `>= 1.0` over `1.5 m`); `gravel` talus/scree appears
only above timberline (`TimberlineAslMeters = 3,450 m` [D], the
`GDD_5 ≈ 240 °C·d` isotherm of [ecohydrology-design.md](ecohydrology-design.md)
§3 A.2, within the Front Range `3,350–3,550 m` range of Arno & Hammerly 1984) on
slopes at or above the scree angle of repose onset (`78.5%` — coincident with
the bedrock threshold, so no talus below timberline — at timberline minus
`100 m` easing to `58%` at timberline plus `150 m`, ≈ `30°`; Carson & Kirkby
1972), and on wetted channel beds and cobble bars. Every other dry surface —
including gentle alpine ground — is vegetated `grass` (Kobresia/Carex/wildflower
tundra turf above timberline, forest-floor grass and wildflowers below; Billings
& Bliss 1959) with patchy bare-soil `dirt` whose area fraction rises with slope
and with fellfield exposure above timberline (deterministic moisture-noise
patches), so no elevation band is classified 100% rock or gravel. Submerged
cells and saturated banks (`WetnessFrac >= 0.60`) route through
`ClassifySaturatedGround`, classifying solved cells by remaining Stage B
regolith depth, Wentworth median grain size (`BaseGrainD50Meters`), and local
flow/incision into `rock` (`<= 0 m` remaining regolith), `mud`
(`BaseGrainD50Meters <= 1 mm` with `>= 0.15 m` remaining regolith, or quiescent
unincised gentle-slope wetland/floodplain soil with `CurrentSpeedMps <= 0.15 m/s`,
`BedCarveMeters <= 0.10 m`, coarse slope `<= 12%`, and `>= 0.35 m` remaining
regolith [D]), `gravel` (`>= 2 mm`), or `sand` (`< 2 mm`), and unsolved cells
as `dirt`, while drier banks fall through to hillslope rules.
`TerrainField` answers `ElevationAt(x, z)`, `RawElevationAt(x, z)`,
`SurfaceAt(x, z)`, `IsTrailAt(x, z)` (which identifies the backcountry trail
corridor from raw geology even where wet stream crossings override `SurfaceAt`
to `gravel`), `WaterAt(x, z)`, `GradientAt(x, z)`, `AspectAt(x, z)`, and
directional slope `GradeAlong(x, z, dirX, dirZ)` at any coordinate with zero
pregeneration, reporting grades up to `MaxReportedGradePct = 100%` (matching
`GradePct`'s `[-100, +100]%` domain across `GradeAlong`, `SteepnessPctAt`, and
`SampleSite`).

`StageBCoverageManager` (dedicated `StageB-L7` worker), `GpuStageBCompute`
(dedicated `StageB-GPU` worker using `VulkanComputeDevice`),
`GeologicalWatershed`, `UnifiedWatershedPartition`, `UnifiedWatershedForcing`,
`UnifiedWatershedConstants`, and `GpuWatershedCompute` (dedicated watershed GPU
thread) provide coupled geology-first drainage, continuous `L0 = 2 m`
geological evolution, and full-watershed `2 m` snow/soil-moisture/overland-runoff
physics over `TerrainField` ([watershed-streaming-design.md](watershed-streaming-design.md),
[hydrology-design.md](hydrology-design.md),
[watershed-carving-design.md](watershed-carving-design.md)):

- **Watershed evolution and terrain storage.** The simulation selects one
  [L7 footprint](watershed-footprint.md) per final in-sector outlet.
  The [surveyed drainage](stage-b-rivers.md) includes the contributing land
  within the finite survey. The [river equations](stage-b-rivers.md) use
  evolving terrain and sediment across the full area. `StageBCoverageManager`
  materializes the result in **`StageBL3Container`** pages (`27 × 27 = 729`
  `L0` cells per `L3` page). Terrain pages hold bed elevation, incision,
  regolith depth (`RegolithDepthMeters`), material properties, geological
  discharge, rock inventories and refined columns. A separate watershed
  publication supplies live water and sediment displacement.
- **Terrain, weather and forest coverage.** Stage A prepares the centered L9
  region. The [terrain scheduler](stage-b-scheduling.md) prepares the centered
  L7 sector and its eight neighbors. A synchronous miss requests its entire
  contributing catchment. The [forest worker](ecohydrology-design.md)
  prepares historical populations on public pages. [Live water](live-watershed.md)
  advances the active domain. Local weather observations require exact
  terrain support before committing a gameplay step. The shell keeps processing
  input and status updates during reported terrain preparation.
- **Unified `L0 = 2 m` live full-watershed Vulkan GPU hydrology (`GpuWatershedCompute`):**
  `UnifiedWatershedPartition.BuildRoutingGrid` reads exact carved Stage B
  elevation and `RegolithDepthMeters` from paged `StageBL3Container`s into
  compact static and dynamic buffers on the dedicated `Watershed2m-GPU`
  thread. The `512 m` game clipmap samples the active publication. Flow
  uses adjacent cells throughout each watershed, including confluences.
  One shared solver specification (`UnifiedWatershedConstants`) advances every
  `2 m` cell through Oct-1 → `Target - 6 h` diurnal snow/soil spin-up
  (`drainSurfaceExcess = 1`), final `6 h` (`360` 1-min ticks), and live
  one-minute forcing. Vertical exchange integrates over
  [groundwater intervals](groundwater.md) of at most 15 s. The
  [active water mesh](live-watershed.md) uses a common hydraulic step,
  nominally 0.0625 s with finer steps when wave stability requires them.
  Each step couples water and sediment on the evolving bed.
  `TerrainField.AttachUnified2mHydrology(IUnified2mHydrologySource)` couples
  walking-scale `2 m` queries and binds `EcohydrologyField`
  (`SetLocal2mSoilSaturationProvider`, `SetClimateSummary2mProvider`), which owns
  per-`L3 = 54 m` container timestamps (`LastUpdatedWorldTimeSeconds`) and
  individual ecohydrology history (`GetCellFeatures(subX, subZ)` +
  `CellFeatureRevision`) from the single shared `worldSeed`, exchanging typed
  vegetation and weather coupling frames via `EcoWeatherCouplingTypes.cs`
  (`SubCellVegetationCoupling`, `WatershedWeatherForcing`,
  `WatershedSynopticInstant`, `WatershedTickWeatherFrame`,
  `WatershedWeatherSamplers`).

Each **`L3 = 54 m × 54 m` (`177 × 177 ft`) container** (`(subX, subZ)`,
centered on `[subX * 54 - 27, subX * 54 + 27)`, holding `27 × 27 = 729`
physical `L0 = 2 m` ground cells (`2,916 m²`) and matching `WorldCellStore` and
Godot `TerrainStreamer3D` render cells 1:1 with zero separate spawning layer)
projects trees so all stems clear primary geologic rocks (deposited blocks,
exposed joint ledges, stream-exhumed lag boulders, and thin-regolith granite
corestones) across the cell and its eight neighbors, while secondary
glacial-till (`_till_`) and hydraulic-lag stream (`_slag_`) granite boulders
yield only to immutable post-spin-up `BaselineTrees` (filtered strictly against
3×3 primary rocks) and post-baseline recruited saplings yield to those secondary
boulders across both the cell interior and a lazy `54 m` border seam check
against adjacent cells (`trunk + 1.40 m` edge margin). Each cell owns its
history-grown vegetation, deposited Stage B blocks with physical dimensions and
transport provenance, exposed joint ledges, residual corestones (including
10,000-year Holocene stream-exhumed `GeologyBuriedBoulder` lag boulders where
`ShouldExhume(boulder, carvedBedElev)` holds, deduplicated cleanly with
`DynamicWaterField` while un-incised deep-soil boulders remain hidden
underground, emergent thin-regolith granite tor/corestone exposures on `6 m`
panels where solved Stage B regolith thins below `1.10 m` over resistant
granite outside roads/trails with `0.28–1.05 m` exposed relief and `25–45%`
saprolite embedment [D], secondary glacial-till/frost-heave and stream-lag
granite boulders, plus volumetric soil stoniness `SoilCobbleFrac`), and
player structures ([ecohydrology-design.md](ecohydrology-design.md),
[geology-design.md](geology-design.md)), exposed via `GetCellFeatures(subX, subZ)`
and `CellFeatureRevision` as `WorldFeature` records (`ConiferTree`,
`DeciduousTree`, `DeadfallLog`, `Boulder`, `RockOverhang`, `BrushPatch`,
`TrailCairn`, `AnimalSign`, `TreeStump`, `FallenStick`) with survival
properties (dry/damp fuel kg, wind/rain shelter fractions, water yield,
ecological state) and dictionary persistence, while reading each organism's
exact `L0 = 2 m` ground cell state (`IUnified2mHydrologySource` +
`StageBL3Container`) for drought stress, firewood moisture, grass curing, and
placement. Every forest stand, tree, sapling, standing snag, fallen log, shrub,
and grass patch emerges 100% from pure deterministic C# physics and ecology
driven by the single shared `worldSeed` and unified clock (spun up seam-free
across a `90 m × 90 m` window — `L3 = 54 m` core + `L2 = 18 m` overlap apron =
`5 × 5` L2 micro-tiles, `3 m` sun/space grid, `L1 = 6 m` crowding grid —
committing only stems inside the centered `54 m` core). Player disturbances
(felling trees, digging trenches, building log dams) mutate the owning `L3`
container/`L0` cell state (`TryApplyInputs` with `WaterColumnInput.EarthDelta`
for live excavation) directly so sunlight, snowpack, soil moisture
(`SoilSaturationFrac`), and succession respond physically over time.

`TerrainWorld` advances the same `Body` over unbounded `TerrainField` and its
`L0 = 2 m` physical cells / `L3 = 54 m` containers on a fixed monotonic
`StepLengthSeconds` grid with smooth between-step projection, sleep playback
fast-forward (`SleepTimeMultiplier`), thermal wake-interrupts, vital event
logging, and `TerrainWorldState` persistence.

## The route

`Route` is the ground for 1D scenarios: an ordered list of `Stretch` records,
each a length, a grade in route order (rise over run, positive where the ground
climbs as position increases), and the surface name the body's static terrain
table is keyed by (including static `snow = 2.50` [D] in
[energy-system-design.md](energy-system-design.md); in 3D Rockies play,
`TerrainWorld` supersedes static snow with dynamic Richmond snow-sinkage
overrides from [weather-design.md](weather-design.md) §7). The route answers
where a position falls, how much stretch is left in a direction of travel, the
grade facing that direction, the surface underfoot, and the height the grades
put the ground at. It is immutable and inert: a route never advances time and
never moves.

Position is meters from the route's near end, held inside the route — a
position past either end reads the end. Walking back flips the sign of the
grade the body moves on, so the same ground costs what it costs in the
direction it is crossed.

## Time: steps and events

The body is a stepped integrator whose state depends on the order of its ticks
— coupling countdowns armed by drains, and fast and slow refill pools are all
path-dependent. Nothing in the world may solve the body forward in closed form,
so the world advances it in fixed steps of its own `StepLengthSeconds`. The
recorded scenarios run a world-clock minute: the harness timeline's step, and
the coarsest that keeps the fast refill pool honest. The 3D shell runs a
quarter second, because a step is also how long a decision waits before the
body acts on it — a survivor who holds a key should walk, not stand until the
next world minute — and a finer step is strictly the more faithful integration
of the same laws.

A frame hands the world the real seconds it took; the world adds them to
`WorldState.PendingSeconds` and advances whole steps out of what it has. The step
grid hangs on the world's own monotonic `ElapsedSeconds`, never on frames, so
the same span of world time leaves the same state however it was delivered.
Two clocks carry that: `HourOfDay` is the hour of the day, which wraps at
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

Sleep applies wall-clock playback fast-forward (`SleepTimeMultiplier = 20×`)
while the current activity is sleep so an eight-hour night passes in real time
without waiting, while every physiological equation still integrates strictly
1:1 on simulated world time. Asleep, one real second advances twenty simulated
world seconds in full world-clock steps; nothing compresses or skips simulated
biology.

## Reads

Between steps the world is read, not advanced. `PositionMeters` projects the
pending time at the pace the last step was credited, held at the route and
at the next event; the elevation, surface, and distance-left reads follow the
projected position, while `SurfaceName` for the body's step is the ground
underfoot at the *settled* position. Every body quantity stands at its last
advanced value — the reserves do not interpolate — and a read never changes
anything, which the suite pins.

## Activities

`Activity` is what the survivor is doing: the pace asked for, the hand load
carried, whether the act moves the body, and — for the activities that end on
their own — the condition that ends it. `Locomotion` walks at a pace in a
direction until the world is told otherwise or the route runs out; `Idling`
stands, holding whatever the hands hold, and is what the world rests on with
an empty queue; `SleepingUntil` sleeps to an hour of day; `RestingUntil` rests,
awake, until a group's reserve reaches the requested target capped at that
group's current achievable reserve ceiling (`CeilingPct`).

Activities sit in a queue, so they need one shared type. The body's own acts
stay immutable records with compile-time overload dispatch:
`WorldActivityExecutor` maps a `Locomotion` onto the walk act or the one-hand
carry, an `Idling` onto the stand or the sustained hold, and sleep onto the
stand with the body asleep. The activity is the survivor's intent, not the
body's answer — the body's caps still decide the pace, and the pace it credits
is what moves the survivor.

The world keeps a bounded log of what happened: the ground changes, the
arrivals, the activities opening and ending, each stamped with the world
seconds (`AtSeconds`) it happened at. The session log and the tests read that
log.

## Refusals

A refused act is not a stopped world. The body refuses an act at initiation
when its demand is above the strength floor and the group cannot pay it; the
world then advances the stand for that step, keeps the clock running, and reports
the refusal in plain words. Time passes whether or not the survivor can do
what they meant to.

## Persistence

`WorldState` is the world's whole save: the hour of the day, the monotonic
elapsed time, the position, the odometer, the direction, and the pending
seconds. It carries the `ToDictionary` and `FromDictionary` persistence shape,
so a session saves the body and the world as two frozen dictionaries and
restores both exactly. Nothing recovers while the world is not being run.

## What the world is not

The world does not know about keys, cameras, pixels, or engines: the shell
maps its controls onto activities and draws the route's own elevations, so the
ground the figure stands on is the ground the body moves on. The world
also does not solve the body: there is no closed form for a reserve, a pace cap,
or a hold, and the world never pretends otherwise. What it solves exactly is
the world's own geometry and clock — where the ground changes, when the route
ends, what hour it is — and those instants are exact to the microsecond.
