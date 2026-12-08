# The World — Design

The world the survivor moves through: ground geometry (`Route` for 1D scenarios
and `TerrainField` for 3D open terrain), a clock, the body, and what the
survivor is doing. It lives in `MikeSurvival.Model` beside the body, on the
same netstandard2.1 surface and under the same contract gate — every quantity
it shows or takes is a typed unit, and no member of its surface declares a raw
double.

## The 3D terrain field and chunk store

`TerrainField` is an unbounded deterministic procedural geology field keyed to a
world seed: domain-warped ridged multifractal mountain chains with up to
~340 m of vertical relief, carved V/U-shaped drainage valleys, winding
valley-contour trails, and elevation/slope/aspect-driven surfaces covering all
eight modeled ground types (`grass`, `dirt`, `rock`, `snow`, `gravel`, `road`,
`sand`, `mud`), with shaded north-facing slopes holding snow lower (`~177 m`)
than sunny south faces (`~233 m`), bedrock `rock` above `175 m` or `34%` slope,
and `gravel` scree chutes pouring down above `125 m` or `23–34%` mid-slopes. It
answers `ElevationAt(x, z)`, `RawElevationAt(x, z)`, `SurfaceAt(x, z)`,
`IsTrailAt(x, z)` (which identifies the backcountry trail corridor from raw
geology even where wet stream crossings override `SurfaceAt` to `gravel`),
`WaterAt(x, z)`, `GradientAt(x, z)`, `AspectAt(x, z)`, and directional slope
`GradeAlong(x, z, dirX, dirZ)` at any coordinate with zero pregeneration.

`HydrologyField` provides geology-first drainage over `TerrainField` using lazy
`3,072 m × 3,072 m` macro-tiles solved on demand on a `24 m` global lattice with
a `768 m` (`32`-cell) overlap apron on every side and a `±12 m` C¹ cross-tile
seam blend band for bed carve, water state, and stream ribbon endpoints
(`hydrology-design.md`):

- **Bounded closed-basin lakes and alpine tarns:** Strict topographic minima
  solve closed depressions locally within a `264 m` (`11`-cell) basin radius and
  `312 m` (`13`-cell) ascending spill search — strictly inside half the `768 m`
  apron so lakes, tarns, rims, and spill outlets match identically across
  macro-tile boundaries (`x = ±1,536 m`, `z = ±1,536 m`). Closed basins (`>= 2`
  cells with `0.58–12.0 m` depth, or `>= 1.20 m` single-cell kettle tarns) fill
  to their lowest verified spill rim; oversized enclosed mega-valleys form
  bounded terminal valley lakes (`<= 4.2 m` depth) or breach downhill. Every
  basin rim is iteratively verified at `4–6 m` spacing along all outer
  dry-to-dry quad edges with a `0.18 m` safety margin (using cached parallel
  edge probes). Point sampling restricts standing lake surfaces strictly to
  `2×2` quads whose dry corners sit at or above the lake surface and only where
  uncarved geological terrain sits below lake level (`lakeSurfaceY > rawElev`),
  and dry bank-halo stream carving is floored against lake level so carved rim
  lips never hang over lower dry ground.
- **Cycle-free breaching, flow accumulation, and spline reaches:** Steepest-
  descent D8 routing combines with deterministic cycle-free least-cost pit
  breaching and Kahn topological accumulation driven by spring-snowmelt runoff
  (`521 L/s per km²` baseline yield, scaling up to `2.45×` / `~1,276 L/s per km²`
  in high alpine snow basins above `85–215 m`). Active links subdivide into
  terrain-hugging cubic Hermite sub-segments capped at `<= 8.0 m` length with
  recursive concave-chord refinement (`<= 0.22 m` sag) and topological downhill
  water-surface propagation so no non-lake ribbon floats above terrain. Links
  crossing a lake shoreline trim sub-segments whose both endpoints sit inside
  the standing basin while preserving a single `~2–4 m` shoreline transition.
  Cumulative `ChainDistMeters` runs along dominant stems from headwater rills
  (`>= 0.022 m³/s`) through mountain creeks (`>= 0.10 m³/s`) into valley rivers
  (`>= 0.65 m³/s`). `HydrologyField` indexes all sub-segments into `64 m`
  spatial buckets and exports `StreamReachSegment` records via
  `CollectStreamSegmentsInBounds` — enforcing single-tile midpoint ownership,
  canonical undirected deduplication, opposite-flow seam conflict filtering,
  and continuous `±12 m` seam endpoint blending — alongside exact
  point-to-segment `NearestStreamSample` queries via `FindNearestStream`.
- **Open-channel hydraulics and bed carving:** Every stream reach solves
  coupled typed-unit open-channel hydraulics from `DischargeM3PerSec` ($Q$) and
  `ChannelSlope` ($S$) continuously down to `Q = 0.005 m³/s` and `S = 0.0005`:
  gravel-bed regime width ($W \propto Q^{0.5}$, down to `0.35 m` for headwater
  rills and narrowing modestly on steep chutes), exact parabolic cross-section
  geometry (centerline depth $H = 1.5 \, D$, area $A = \frac{2}{3} W H = W D$,
  wetted perimeter $P = W + \frac{8 H^2}{3 W}$, hydraulic radius $R_h = A / P$),
  Jarrett (1984) Colorado Front Range cobble/boulder `ManningRoughness`
  $n = 0.32 \, S_{\text{eff}}^{0.38} \, R_h^{-0.16}$ ($S_{\text{eff}} \in [0.002, 0.048]$)
  combined smoothly with Grant (1997) steep boulder-cascade spill resistance
  above $S = 0.04$ up to $n_{\max} = 0.18$, Manning's equation
  $V = \frac{1}{n} R_h^{2/3} S^{1/2}$ coupled with mass continuity
  $Q = W \cdot D \cdot V$, and `FroudeNumber` $Fr = V / \sqrt{g D}$ governing
  subcritical pools ($Fr < 0.45$), turbulent riffles ($0.45 \le Fr < 0.85$),
  and supercritical whitewater rapids ($Fr \ge 0.85$). Stream sub-segments stay
  monotonically downhill, anchor tightly to terrain, and carve C¹ soft-capped
  parabolic beds (`< 2.30 m`) directly into `TerrainField.ElevationAt`
  (synchronized with its `0.5 m` elevation floor), exposing `WaterSurfaceMeters`,
  `WaterDepthMeters`, `ChannelWidthMeters`, `BedCarveMeters`,
  `CurrentSpeedMps`, `DischargeM3PerSec`, `SlopeFrac`, `FroudeNumber`,
  `FlowDirX`, `FlowDirZ`, and vertically-gated shoreline `WetnessFrac`.

`WorldChunkStore` tracks persistent 64 m × 64 m `ChunkState` buckets keyed by
`ChunkCoord`, holding committed parametric `WorldFeature` records
(`ConiferTree`, `DeciduousTree`, `DeadfallLog`, `Boulder`, `RockOverhang`,
`BrushPatch`, `WaterSeep`, `TrailCairn`, `AnimalSign`) with survival properties
(dry/damp fuel kg, wind/rain shelter fractions, water yield, ecological summary,
and close-up inspection detail), a deterministic procedural fallback authorer,
chunk telemetry summarization, and `ToDictionary`/`FromDictionary` persistence.

`ForestStand` and `ForestClearing` describe continuous woodland patches and
natural canopy gaps inside a chunk. `WorldChunkStore.ExpandForestStands` expands
circular stands (center offset, radius, stems per hectare, conifer fraction,
mature height band, deadness fraction) using a 2.2 m spatial hash grid seeded
with existing landmarks and features to enforce 2.1 m minimum trunk-to-trunk
spacing and 2.4 m landmark clearance, capped at 420 trees per chunk. Trees are
suppressed inside organic-edged `ForestClearing` gaps and on `rock`, `snow`,
`road`, `mud`, and `sand`; stunted conifers appear sparsely on subalpine
`gravel` below 165 m and 27% slope; `grass` and `dirt` woodland slopes hold
closed forest below 130 m and thin smoothly through 170 m and 24–34% steepness,
splitting into ~32% sub-canopy saplings (3.6–6.8 m) and ~68% mature canopy trees. Procedural chunks place ecological
landmarks first, then synthesize 4–6 terrain-driven stands and 1–2 small
clearings through the same expander.

`TerrainWorld` advances the same `Body` over unbounded `TerrainField` and owns
its `WorldChunkStore` on a fixed monotonic `StepLength` grid with smooth
between-step projection, sleep dilation, thermal wake-interrupts, vital event
logging, and `TerrainWorldState` persistence.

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
