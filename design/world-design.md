# The World — Design

The world the survivor moves through: ground geometry (`Route` for 1D scenarios
and `TerrainField` for 3D open terrain), a clock, the body, and what the
survivor is doing. It lives in `MikeSurvival.Model` beside the body, on the
same netstandard2.1 surface and under the same contract gate — every quantity
it shows or takes is a typed unit, and no member of its surface declares a raw
double.

## The 3D terrain field and macrocell store

`TerrainField` is an unbounded deterministic procedural geology field keyed to a
single shared `worldSeed` using canonical spatial naming across every module:
each **`2 × 2 m` (`6.5 × 6.5 ft`) cell** is the ground-truth physical square
(bedrock/soil layers, differential weathering, soil creep, rain, snowpack,
snowmelt, soil moisture, overland runoff, local grass curing), packed `32 × 32`
(`1,024` cells) inside **`64 × 64 m` (`210 × 210 ft`) macrocell**
streaming/memory containers and distant upstream basin units. `TerrainField`
runs at **true 1:1 Colorado Rockies vertical and horizontal scale** (`ContinentalDivideSpine` backed by `VoronoiRockiesTerrain` with
`ValleyDatumAslMeters = 2,400 m` `[D]`, `ElevationAslMeters =
ValleyDatumAslMeters + LocalElevationMeters` spanning `~2,450–4,450 m` /
`~8,000–14,600 ft` ASL with zero vertical compression and `IsTrueScaleRockies =
true`; `RepeatingMassifs` remains available for compact test profiles):
deterministic jittered Delaunay/Voronoi sectors (`16.384 km` lazy canonical
sectors with `1,536 m` solve apron and `1,024 m` $C^2$ quintic overlap collar,
edge-consistent cubic-Hermite triangle interpolation, `DiscoveryOrderMaxDiffM =
0.000000 m`) combining a `128 km` Laramide cordillera backbone, differential
granite erodibility 14ers (`0.55× K` `[D]`), 20-step implicit Voronoi
stream-power incision, altitude-coupled Roering nonlinear hillslope creep,
**elevation-coupled parabolic glacial U-valleys strictly above `2,750 m` ASL
(`~9,022 ft` `[D]`, `floorZ = hVal`, `MaxFloodW = 0 m`) with lower unglaciated
canyons `< 2,750 m` remaining V-shaped**, and sparse Hooke (1991) riegel-sill
N/NE headwater cirque tarns (`geology-design.md` §1.1). Spawn anchors inside a
prime mountain valley (`~2,650–2,850 m` ASL) rising past real treeline
(`~3,380–3,550 m` ASL) into alpine tundra (`3,500–3,950 m` ASL) and true Front
Range **13er/14er granite summits at `4,000–4,450 m` ASL**. Winding
valley-contour trails (`< 3,320 m` ASL) and true-ASL elevation/slope/aspect
surface classification cover all eight modeled ground types (`grass`, `dirt`,
`rock`, `snow`, `gravel`, `road`, `sand`, `mud`), with shaded north-facing
slopes holding snow lower (`SnowLineBase = 3,820 m` ASL, `-120 m` N aspect),
exposed bedrock `rock` (`>= 3,580 m` ASL or steep headwalls), and `gravel`
talus/scree chutes (`>= 3,420 m` ASL). It answers `ElevationAt(x, z)`,
`RawElevationAt(x, z)`, `SurfaceAt(x, z)`, `IsTrailAt(x, z)` (which identifies
the backcountry trail corridor from raw geology even where wet stream crossings
override `SurfaceAt` to `gravel`), `WaterAt(x, z)`, `GradientAt(x, z)`,
`AspectAt(x, z)`, and directional slope `GradeAlong(x, z, dirX, dirZ)` at any
coordinate with zero pregeneration.

`HydrologyField`, `MacroWatershedGrid`, `LocalFluvialErosionField`,
`UnifiedWatershedPartition`, and `UnifiedWatershedSolver` (`GpuWatershedCompute`)
provide coupled geology-first drainage, full-watershed `2 m` (`6.5 ft`)
snow/soil-moisture/overland-runoff physics, and fluvial/hillslope carving over
`TerrainField` (`watershed-streaming-design.md`, `hydrology-design.md`,
`watershed-carving-design.md`):

- **Natural sub-basin partition & unified `2 m` full-watershed solver (`UnifiedWatershedPartition` + `UnifiedWatershedSolver` / `GpuWatershedCompute`):**
  `UnifiedWatershedPartition` splits `64 m` D8 drainage trees bottom-up at real
  ridgelines and creek/river confluences into self-contained natural sub-basins
  (`A_min = 1.8`, `A_target = 4.5`, `A_max = 8.5 sq mi`, `MaxBBox2mCells = 12M`
  $\to$ `< 1.4 GB` VRAM, `0` upslope edges, `0` side leaks) linked strictly
  downhill by `SubBasinMouthHydrograph` (`1-min` ring buffer) junction handoffs
  with zero `64 m` hydrology averaging anywhere. One single solver
  specification (`UnifiedWatershedConstants`, `UnifiedCell2mStatic` `16 B` +
  `UnifiedCell2mDynamic` `32 B` ping-pong SSBOs) advances every `2 m` ground cell
  through Stage-1 Oct-1 $\to$ `Target - 6 h` diurnal snow/soil spin-up
  (`drainSurfaceExcess = 1`), Stage-2 final `6 h` (`360` 1-min ticks), and
  strict Day 1+ canonical 1-minute vertical (`watershed_2m_vertical.glsl`:
  rain, canopy interception, snow, Hock melt, Hood sublimation, bounded
  Green–Ampt `0` on bedrock, Priestley–Taylor ET, root uptake, conservative Darcy
  seepage above `S_fc = 0.5024` exfiltrating as headwater springs) + sparse
  `Tile16x16` `DispatchIndirect` `0.25 s` Bates/Audusse 2D SWE
  (`watershed_2m_build_tiles.glsl` + `watershed_2m_surface_swe.glsl` with
  `20×20` LDS 2-substep fusion, dry-pond rim filling, downslope re-infiltration,
  and live `2 m` terrain delta edits `ApplyTerrainDelta2m`). `TerrainField.AttachUnified2mHydrology(IUnified2mHydrologySource)`
  couples walking-scale `2 m` queries and binds `EcohydrologyField`
  (`SetLocal2mSoilSaturationProvider`, `SetClimateSummary2mProvider`). Meanwhile,
  `MacroWatershedGrid` (centered `[-512, +512)` `1,024 m` blocks of `16 × 16`
  **`64 m` macrocells**; `GeologicCarveTotalYears = 0` on `IsTrueScaleRockies`)
  tracks macrocell container timestamps (`LastUpdatedWorldTime`) and individual
  ecohydrology history (`GetCellFeatures(subX, subZ)` + `CellFeatureRevision`)
  from the single shared `worldSeed`.
- **Three-tier geomorphology, `2 m` hillside weathering/creep, and unified C¹ flow routing:**
  Tier 1 (`64 m` macrocells), Tier 2 (`MesoDrainageTile`, `16 m` macro-aligned
  `3,072 m` core centered on `[-1536, +1536)` + `768 m` apron, `12`-step
  valley-guide Fastscape), and Tier 3 (`LocalFluvialErosionField` /
  `LocalErosionTile`, `32 × 32` `2 m` cells per `64 m` macrocell: Stage 1 SPACE
  two-layer regolith+bedrock erosion plus Heimsath 1997 / Matsuoka 2001 /
  Roering 1999 `2 m` differential weathering, soil creep, and `33°` talus
  slumping across both wet and dry macrocell tiles; Stage 2 deterministic D8
  thalweg routing and thalweg-aligned triangulation) project live
  $Q_{\text{macro}}(t)$ and basin stages $h(t)$ onto seamless `2 m` reaches
  (`CollectStreamSegmentsInBounds`, `FindNearestStream`) with exact
  `ElevationAt == WaterAt.bed` and zero floating diagonal chords.
- **Closed-form open-channel mountain hydraulics:** Every active reach solves
  uncapped coupled hydraulics directly from routed `DischargeM3PerSec` ($Q$)
  and `ChannelSlope` ($S$): Leopold & Maddock (1953) / Hey & Thorne (1986) Type
  III gravel-bed width $W = 2.73 \, Q^{0.50}$, Rickenmann & Recking (2011)
  velocity with Colorado cobble-boulder $D_{84} = 0.14\text{ m}$ (Jarrett 1984),
  exact mass continuity $D = Q / (W V)$, Chow (1959) parabolic cross-section
  geometry ($H = 1.5 \, D$, $P = W + \frac{8 H^2}{3 W}$, $R_h = A / P$),
  equivalent `ManningRoughness`, and `FroudeNumber` $Fr = V / \sqrt{g D}$.

Each **`64 m × 64 m` (`210 × 210 ft`) macrocell container** (`(subX, subZ)`,
holding `32 × 32 = 1,024` physical `2 m` ground cells and matching
`LocalFluvialErosionField` and Godot `TerrainStreamer3D` render batches 1:1 with
zero separate spawning layer) owns its history-grown vegetation, geological
rocks/overhangs (including 10,000-year Holocene stream-exhumed
`GeologyBuriedBoulder` lag boulders where `ShouldExhume(boulder, carvedBedElev)`
holds, deduplicated cleanly with `DynamicWaterField` while un-incised hillside
boulders remain hidden underground, plus volumetric soil stoniness
`SoilCobbleFractionFrac`), and player structures (`ecohydrology-design.md`,
`geology-design.md`), exposed via `GetCellFeatures(subX, subZ)` and
`CellFeatureRevision` as `WorldFeature` records (`ConiferTree`, `DeciduousTree`,
`DeadfallLog`, `Boulder`, `RockOverhang`, `BrushPatch`, `WaterSeep`,
`TrailCairn`, `AnimalSign`) with survival properties (dry/damp fuel kg,
wind/rain shelter fractions, water yield, ecological state) and dictionary
persistence, while reading each organism's exact `2 m` ground cell state
(`IUnified2mHydrologySource` + `LocalErosionTile`) for drought stress, firewood
moisture, grass curing, and placement. Every forest stand, tree, sapling,
standing snag, fallen log, shrub, and grass patch emerges 100% from pure
deterministic C# physics and ecology driven by the single shared `worldSeed` and
unified clock (spun up seam-free across a `96 m × 96 m` window — `64 m`
macrocell core + `16 m` overlap apron — committing only stems inside
`[subX * 64, (subX + 1) * 64)`) — zero LLM calls anywhere in world, watershed,
or vegetation generation, placement, or evolution. Player disturbances (felling
trees, digging trenches, building log dams) mutate the owning macrocell/`2 m`-cell
state (`ApplyTerrainDelta2m` for live excavation) directly so sunlight, snowpack,
soil moisture (`SoilSaturationFrac`), and succession respond physically over time.

`TerrainWorld` advances the same `Body` over unbounded `TerrainField` and its
`2 m` physical cells / `64 m` macrocell containers on a fixed monotonic `StepLength`
grid with smooth between-step projection, sleep dilation, thermal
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
