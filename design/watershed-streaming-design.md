# Watershed Streaming — Design

Stage A supplies the initial surveyed elevations. The game uses the
[last in-core outlet](watershed-footprint.md) to select the contributing
land for historical terrain and live water. The [historical watershed](stage-b-network.md)
and the live solver each calculate flow from their evolving state.
Coverage queries choose which results to materialize. Spatial storage follows
the canonical centered hierarchy. Cell `(0,0)` is centered on the origin.
Each parent is the exact 3 × 3 union of its children.
- **`L0 = 2 m` (Cell):** ground-truth physical square for Stage B carving, `2 m` live hydrology (`UnifiedCell2mStatic`/`UnifiedCell2mDynamic`), and ecohydrology soil/water queries (`4 m²`).
- **`L1 = 6 m`** (`3 × 3` L0): far chunk mesh LOD step and ecohydrology crowding grid.
- **`L2 = 18 m`** (`3 × 3` L1): Stage A C¹ Catmull-Rom resample grid and ecohydrology spin-up micro-tile & overlap apron.
- **`L3 = 54 m` (Container)** (`3 × 3` L2 = `27 × 27 = 729` L0 cells, `2,916 m²`): paged lossless Stage B storage container (`StageBL3Container`, ~81 B/cell uniform), streamed 3D chunk in `TerrainStreamer3D`, `WorldCellStore` cell, `EcohydrologyField` cell, `RockiesGeologyField` boulder cell, `DynamicWaterField` default unload radius, Stage A Voronoi node spacing, and `UnifiedWatershedPartition` four-face lattice.
- **`L4 = 162 m`** (`3 × 3` L3).
- **`L5 = 486 m`** (`9 × 9 = 81` L3 containers, centered `[-243, +243)`): `WatershedGenOverlay` framing block and Stage A `L2Page` sparse storage page (`27 × 27` L2).
- **`L6 = 1,458 m`** (`3 × 3` L5 = `27 × 27` L3, centered `[-729, +729)`): Stage A 4-sided open solve apron & frozen collar (`27` L3 nodes), Stage A `L3Page` storage page, `UnifiedWatershedPartition` collar (`27` L3 nodes per edge), and Far-Ring Ring 1.
- **`L7 = 4,374 m` (Sector)** (`3 × 3` L6 = `81 × 81` L3, `6,561` L3 pages, centered `[-2,187, +2,187)`): **unified Stages 2–4 loading tier** (Stage B `2 m` carving + `2 m` Hydrology + `300 yr` Ecohydrology) and Far-Ring Ring 2.
- **`L8 = 13,122 m`** (`3 × 3` L7 = `243 × 243` L3, centered `[-6,561, +6,561)`): Stage A initial solve core & FIFO batch cap.
- **`L9 = 39,366 m`** (`3 × 3` L8, centered `[-19,683, +19,683)`): **Stage 1 (Stage A) coverage tier** (`24.5 × 24.5 mi`, `12.2 mi` radius) and Far-Ring Ring 3 horizon.

`DynamicWaterField` projects the published watershed into 0.25 m visual samples. All physical state belongs to the watershed or the terrain.

## 1. Survey, geological terrain, live water and state ownership

Geological valley carving, pre-start world history, off-screen revisit catch-up and live play use two stages. Each canonical L7 survey has a finite L6 collar (`135 × 135` L3 = `7,290 m`). The entire contributing area within that survey participates in the solution. Neighboring surveys can have different exterior controls. Their physical solutions need not agree where their collars overlap.

- **Stage A terrain domains (`VoronoiRockiesTerrain`)**
  - Evaluates one global continuous jittered Delaunay/Voronoi lattice at `L3 = 54 m` node spacing (`wx = (wix + jx) * 54`) resampled onto continuous `L2 = 18 m` C¹ Catmull-Rom sparse pages (`L3Page` = `27 × 27` L3 = `L6`, `L2Page` = `27 × 27` L2 = `L5` — pure storage, zero solve seams, zero fixed-sector cross-fade blending). Spawn lands directly at `(0, 0)` on the world seed with zero valley-bench anchor search.
  - Stage A solves world-aligned domains on the 54 m lattice. The origin domain contains the L8 interpolation stencil. Each outer axis interval is L7 (4,374 m). Four coordinate-parity ranks determine which of the eight neighbors supply frozen boundary values. Lower ranks commit first, so a domain depends on at most three prior ranks. Each solve uses a 27-node L6 apron and commits its interior once.
  - The `StageA-L9` worker batches coverage requests. Canonical domain boundaries and dependency ranks determine solve inputs regardless of the request sequence. `ExportResamplePatch` supplies a contiguous 18 m patch to GPU Stage B.
- **Historical drainage.** `GeologicalWatershed` follows the initial Stage A
  survey to the last in-core outlet, then includes every contributing L3 square.
  `GpuStageBCompute` solves at 2 m over [packed storage](stage-b-storage.md)
  and publishes compact terrain data. The `StageBL3Container` pages retain
  elevation, materials, refined columns, rock inventory and geological discharge.
- **Two-Tier Coverage, Unified Stages 1–4 Spin-Up Model (`L9` / `L7`) & Dedicated Async Worker Threads:**
  - **Stage A coverage** spans an L9 window (39,366 m wide) around the survivor. The worker fills missing domains and retains committed nodes.
  - **L7 sector.** Stage B and forest history prioritize the requested sector and [prepare its eight neighbors](stage-b-scheduling.md) in the background.
    Resolve each L3 page in its own canonical sector. Contributing land
    outside that sector participates privately in the solve. Only the
    active footprint supplies current game water, including map samples
    and player interactions. A newly available neighbor or a visible
    overlap on the 512 m map cannot activate or join a water state.
- **Unified `2 m` Live Vulkan GPU Hydrology (`GpuWatershedCompute`, strictly GPU-only, zero CPU fallback):**
  - `UnifiedWatershedPartition.BuildRoutingGrid` supplies carved static ground.
    The `Watershed2m-GPU` worker advances each whole watershed and publishes
    surface elevation, soil moisture and snow to terrain and ecohydrology.
  - Stage 1 advances winter snowpack, soil moisture, and groundwater from Oct 1 to six hours before the target with a drained surface (`surf_h = 0`). Stage 2 then runs `6` hours `[D]` (`360` whole minutes) of live coupled surface routing across the whole domain to refill dry channels and closed depressions, establish baseflow and snowmelt hydrographs, and settle creeks before play starts so the world begins in continuous flow rather than visibly filling from dry beds at spawn.
  - *Day 1+ canonical cadence:* **Minute forcing with groundwater intervals of at most 15 s** (`CanonicalVerticalDtSec = 60 s`, `watershed_2m_vertical.glsl`: rain, canopy interception, snowfall, `2 m` slope/aspect Hock melt & Hood sublimation, Priestley–Taylor ET, root uptake, conservative Darcy seepage into soil and at exposed faces strictly above `S_fc = 0.5024` exfiltrating as headwater springs) + **sparse `DispatchIndirect` `0.0625 s` Bates (2010) / Audusse et al. (2004) 2D SWE** (`CanonicalSweSubStepsPerMinute = 960` substeps at `CanonicalSweSubDtSec = 0.0625 s`, `watershed_2m_build_tiles.glsl` + `watershed_2m_surface_swe.glsl` with 0.5 m wet volumes and pre-allocation of dry receivers, dry-pond rim filling, bounded Green–Ampt infiltration with zero storage on exposed bedrock, and live `2 m` player terrain delta edits `ApplyTerrainDelta2m`). Initially the GPU scans active 16 × 16 tiles and their neighbor ring to build a [compact list of parents](watershed-dispatch.md). Spatial checks follow every four hydraulic ticks [D]. Each step applies the common wave bound and exchanges water and sediment across the resulting adaptive volumes.
  - Basin cache writes stage data in a temporary file and replace the cache only on successful completion. A disk I/O failure leaves the running GPU simulation active and reports a failed save.
  - **Clipmap and checkpoints.** `watershed_2m_pack_clipmap.glsl` samples the active publication into a world-aligned `256 × 256` map covering `512 × 512 m` at `2 m/texel`. Its `RGBA16F` channels carry snow depth, soil saturation, surface water depth and flow speed. Only explicit [multi-watershed analysis](live-watershed.md#scheduling-and-recovery) composites additional states. The [water checkpoint](watershed-cache.md) retains the physical fields independently of this display window.
- **Container-Owned Ecohydrology Store (`EcohydrologyField`):** Each **`L3 = 54 m` container** owns its signed simulation timestamp **`LastUpdatedWorldTime`** (`WorldTimeSeconds`, `0 = Day 0 00:00`) and individual history-grown vegetation/geology/player features (`GetCellFeatures(subX, subZ)`, `CellFeatureRevision`, `ConiferLAI`, `AspenLAI`; `ecohydrology-design.md`), binding directly to `IUnified2mHydrologySource` (`SetLocal2mSoilSaturationProvider` + `SetClimateSummary2mProvider`) so every tree, log, stick, and grass patch reads exact `L0 = 2 m` GPU hydrology.

### Architectural Design Rationale

Each structural choice in the streaming and watershed hierarchy serves a concrete physical, geometric, or memory invariant:

- **Centered 3×3 `L0..L9` (`2 × 3^k` m) hierarchy:** Odd 3×3 subdivision guarantees an exact center cell surrounded by 8 symmetric neighbors at every scale, placing `(0, 0)` dead-center across all levels `L0..L9` with zero parent-child alignment offsets or straddling seams.
- **Physical resolution.** The WorldGrid `L0 = 2 m` columns hold the soil, snow and parent water budgets. Fine terrain columns and adaptive surface volumes resolve additional detail. The hierarchy used for scheduling and paging does not choose the hydraulic flow direction.
- **Terrain continuity.** The L6 apron provides boundary data to the evolution solver. Catmull–Rom interpolation reads a shared frozen stencil across storage pages.
- **Coverage.** Terrain pages and GPU storage tiles can be resident at different
  times. Every simulation interval sees the complete domain, including terrain
  outside the clipmap. Edited watersheds retain the consequences of player actions.

## 2. Watershed discovery and scheduling

The [coverage growth rule](watershed-footprint.md#what-changes-when-coverage-grows)
applies equally at edges and corners. Admit missing public pages without
adjusting their existing neighbors. Only completed geological results
publish. A speculative attempt can yield to an urgent request without
exposing partial fields. Repeated requests for the same work share the
job, including when a neighboring sector becomes the current sector.

The [shared GPU budget](stage-b-scheduling.md#foreground-and-pacing)
charges live and historical work against a default rolling 10% time
target [D]. Urgent work can exceed it. The background scheduler divides
available service between the center and the eight neighbors by elapsed
work. [Memory admission](stage-b-scheduling.md#device-memory-and-admission)
uses device pressure and actual allocations independently of that percentage.

Use the last L3 page in the owning L7 on the drainage path to identify each watershed. External reaches which return to the core participate in the same solution. Only the outlet containing the player receives a live tick. Loading and prewarming request the same single outlet. Terrain and forest queues run independently, including when stationary. Defer water in unseen catchments until first entry because a complete seasonal solve on the shared worker cannot yield to a foreground tick.

The main thread records the last requested L3 page and the latest requested whole minute. The worker receives the most recent position with the combined minute range, so crossing and returning before dispatch cannot strand a request for an intermediate location. Check the actual owning outlet on a page change. A page change inside the current drainage requires no device switch. Before activating a different outlet, retain the outgoing state including terrain edits and the completed minute, then release its GPU storage.

The physical publication revision follows the outlet, completed state and inputs. A move between 54 m pages in an unchanged watershed refreshes the clipmap only. This keeps water meshes and in-flight builds valid. A changed outlet, elapsed hydraulic minute or edit requires a fresh publication even if the player is stationary. Clipmap revisions follow the display window independently.

Weather history is an immutable sequence of calendar origins and overrides effective from whole-minute boundaries. Its first record always identifies the initial cache, even when an override changes within minute zero. A cold start without a matching cache runs the complete seasonal and routed initialization at that original epoch. Resume a retained outlet at its own completed minute. Replay every missing minute through the beginning of the live interval with its recorded weather, then advance the current interval. No elapsed minute is counted twice. A superseding move may interrupt a replay between whole minutes. A calendar reset invalidates pending requests, paused states and the weather history together.

Record each accepted [interaction](dynamic-water-design.md#interactions)
at its completed minute in worker order. An input identifies its world
columns and the signed area-averaged displacement, water dose or fill
target at each. The worker applies minute n inputs before forcing for
the interval from n to n + 1. Each retained state carries its place in
this sequence through paging. A fresh state starts at the original
water epoch and replays the input sequence against its own evolving
bed. Replay leaves the detailed player footprint and objects intact.
If a state represents only part of an action, defer its publication and
retain the whole action for a state covering the missing columns.

The generated startup checkpoint excludes all player actions. A season
reset in the same world retains the player's earthworks and obstacles
on the terrain. Apply their signed hydraulic displacements in order at
the new minute zero after seasonal initialization [D]. Liquid stores and
past doses belong to the discarded weather history. A new world starts
with an empty sequence.

Cold initialization already submitted to the GPU and a minute already in flight can delay a crossing. Check for superseding movement before starting a cold solve and before each additional replay minute. Keep the last complete display anchored to its own world coordinates while a switch is pending. Only install a new projection or clipmap for the accepted page, even when moving back to the same coordinates. Unavailable columns carry no measured water level.

## 3. Multi-rate time-stepping schedule

A single conservation-law hydrology and two-layer erosion core (`watershed-carving-design.md`, `hydrology-design.md`) operates across three rate regimes on fixed canonical `WorldTimeSeconds` boundaries:

### Regime 1 — Geological epoch (`[-T_geol, t_water_year_start)`)

1. **Stage A (`VoronoiRockiesTerrain`, `L3 = 54 m` Delaunay/Voronoi lattice $\to$ `L2 = 18 m` C¹ Catmull-Rom sparse pages):** Evolves continental-scale cordillera valleys, differential granite 14ers, Pinedale glacial U-valleys (`> 2,750 m` ASL), and headwater cirque tarns outward from the `L8` core to `L9` (`39,366 m`) via the canonical terrain domain solver on `StageA-L9`.
2. **Stage B.** `GpuStageBCompute` evolves terrain and sediment and routes final geological supply. `StageBCoverageManager` publishes terrain pages for the water solver.

### Regime 2 — Water-year spin-up & hydrological catch-up (`GpuWatershedCompute` + `EcohydrologyField`)

- **USGS Water Year spin-up anchor (`Oct 1` / `DOY = 274`):** Shared identically across `RockiesWeatherModel`, `GpuWatershedCompute`, and `EcohydrologyField` (`RockiesWeatherModel.ComputeWaterYearStartDay`). Stage 1 integrates Oct-1 $\to$ `Target - 6 h` diurnal snowpack, soil moisture, and groundwater with a drained surface (`drainSurfaceExcess = 1`, `surf_h = 0`), followed by Stage 2's `6 h` `[D]` (`360` canonical 1-minute ticks) of live coupled surface routing to refill dry channels and depressions, establish baseflow/melt hydrographs, and settle creeks before play starts so the world begins continuously rather than filling from dry beds at spawn.
- **Backward calendar jump reversibility:** Jumping backward resets volatile hydrological and ecohydrology state cleanly to the `Oct 1` Water Year anchor (`EcoSpinupBaseline`) and replays forward on canonical ticks from pure $O(1)$ `RockiesWeatherModel(worldSeed, x, z, worldTimeSeconds)` forcing.

### Regime 3 — Live gameplay on the wet mesh

Every required watershed advances through each elapsed minute of its recorded weather history.

### Water-table and surface exchange

The [groundwater exchange](groundwater.md) uses synchronous time steps chosen from the current contact thicknesses and hydraulic gradients. Soil continuing down a slope can transmit water through the lateral contact. Excess donor thickness above the receiving ground seeps into surface storage against atmospheric or pond pressure. Green–Ampt infiltration integrates over surface substeps when routing, and over the vertical step alone during seasonal initialization. The backward Euler wetting-front increment solves x = K Δt (1 + ψ Δθ/(F+x)) [D]. Rain, melt and emerging seepage all enter the same finite-volume balance. Positive films are retained and awaken routing regardless of depth. Unit conversions preserve the unrounded water stores and losses even when an individual film is thinner than one micrometre. The wetting front resets when an unponded column reaches field capacity [D]. Face friction uses the implicit quadratic root for Manning and obstacle drag, including the first step from rest. Bed elevation increments remain separate from absolute elevations until a face difference is taken.

## 4. Internal flow and player edits

Inside a single grid each shared face has one physical exchange. The
[live water solver](watershed-carving-design.md) applies opposite volume
changes on both sides regardless of storage location. The game supplies
one exterior exit per footprint. A direct solve can supply several
[physical exit faces](live-watershed.md#physical-exit-faces).
- **Transported rock drag.** Every transported surface block contributes to the cell containing its continuous world-space center. For diameters $D_i$ and heights $H_i$, the static upload reduces each cell to total frontal width $W=\sum D_i$ and width-weighted height $H=\sum(D_i H_i)/W$. The projected area at depth $h$ is approximated as $\pi W\min(h,H)/4$ [D]. Before packing, this preserves the sum of the individual projections when all blocks are submerged or all extend above the water. It can overestimate the area at mixed immersion. Width and height are each quantized once into the static cell's three-bit logarithmic bins [D]. The two adjacent cells' areas are averaged for the shared face flux.
- Earthworks change the solid boundary and available soil. Obstacles displace water through their solid volume. Water inputs change mass in the same column as precipitation.

## 5. Strict single-seed determinism, discovery/thread invariance, and shell sync (`godot/`)

Terrain, weather and water share the same `worldSeed` and the following invariants.

1. **Single shared `worldSeed` & 100% pure deterministic C# / GPU physics/ecology:** Zero LLM calls anywhere in world, watershed, or vegetation generation, placement, or evolution — all terrain, geology, hydrology, forest stands, trees, saplings, standing snags, fallen logs, shrubs, and grass emerge strictly from the single shared `worldSeed` and published mathematical equations on the unified cell clock (`ecohydrology-design.md`). Zero unseeded RNG, zero wall-clock timestamps, and zero non-deterministic `Dictionary` / `HashSet` / `ConcurrentDictionary` iteration order anywhere in discovery, carving, routing, or catch-up. Every iteration over cells, neighbors, or segments traverses a canonical sorted coordinate order.
2. **Discovery order and reload.** Stage A uses fixed domains and their lower-ranked neighbors. Stage B solves each full upstream footprint at its last in-core outlet. The scheduler prioritizes the requested drainage and can defer other outlets. This order controls availability only. A cache miss starts hydrology at the fixed October 1 water-year boundary. A hit restores the same footprint and replays the same elapsed weather. The sector owning a location supplies its published sample regardless of which contributor sets intersect it.
3. **Thread-order invariance:** Parallel evaluation (`Parallel.For` across independent tiles or cells) writes strictly to disjoint per-index buffers and never performs order-dependent floating-point/unit reductions or cross-cell races. Every Priority-Flood heap comparison, D8 steepest-descent link, Union-Find merge, topological sort, confluence summation (fixed canonical 8-neighbor scan order), and segment deduplication key breaks ties strictly by canonical global `(worldSubZ, worldSubX)` / `(worldGz, worldGx)` / `(CellZ, CellX)` coordinates.
4. **Weather/time purity and reversible Day-0 history:** `RockiesWeatherModel` evaluates atmospheric forcing as a pure deterministic $O(1)$ function of `(worldSeed, x, z, worldTime)`. Starting play on Day 0 advances from `t_water_year_start` $\to$ `Day 0` onto an authentic day of accumulated seasonal snowpack, soil moisture, groundwater baseflow, river/lake ice, pond stages, and flowing mountain rivers. Jumping backward to an earlier day resets volatile hydrological and ecohydrology state cleanly to `t_water_year_start` and replays forward on the canonical clock with zero residual contamination.

- The startup map and `M` overlay show resident terrain coverage and the continuous watershed at the query point.
- Terrain samples read published mobile bed displacement and exact excavation height together. Visibility has no influence on storage or transport.

## 6. Streaming invariants vs. design choices

| Component / Parameter | Value / Rule | Classification |
|---|---|---|
| Single shared `worldSeed` purity | One `worldSeed` across all terrain, geology, weather, Stage A, Stage B, watershed, dynamic water, and cell systems; zero unseeded RNG, wall-clock time, or hash-order iteration | Determinism invariant |
| Discovery and reload invariance | Canonical starting terrain, recorded weather and ordered player inputs | Physical inputs independent of load order |
| Thread-order invariance | `Parallel.For` writes strictly to disjoint per-index buffers; all Priority-Flood, D8, Union-Find, topological, and confluence tie-breaks use canonical global `(worldSubZ, worldSubX)` / `(worldGz, worldGx)` coordinates | Algorithmic / determinism invariant |
| Weather/time purity & reversibility | Pure deterministic $O(1)$ `RockiesWeatherModel(worldSeed, x, z, worldTime)`; backward jumps reset volatile hydrologic state to `t_water_year_start` and replay cleanly | Mathematical / determinism invariant |
| Canonical `WorldGrid` centered 3×3 hierarchy | `2 × 3^k` m (`L0 = 2 m` cell, `L1 = 6 m`, `L2 = 18 m` ecohydrology micro-tile, `L3 = 54 m` container, `L4 = 162 m`, `L5 = 486 m` block, `L6 = 1,458 m` Stage A 4-sided collar / `L3Page` / partition collar / Ring 1, `L7 = 4,374 m` sector / Stages 2–4 spin-up tier / Ring 2, `L8 = 13,122 m` Stage A initial solve core & FIFO batch cap, `L9 = 39,366 m` Stage A coverage tier / Ring 3), centered on `(0, 0)` | `[D]` Canonical grid & naming choice |
| Stage A terrain domains | Origin L8 interpolation stencil, outer L7 axis intervals, L6 solve apron and four parity ranks. Committed L3 nodes supply the shared L2 terrain stencil and tarn stage. | Determinism invariant and `[D]` domain sizes |
| Stage B terrain paging | [Complete geological solve](stage-b-network.md) and 54 m public pages | [Mapped results and decoded pages](stage-b-scheduling.md#residency) |
| Watershed storage | Each 2 m parent has a 4-byte directory entry. The adaptive pool uses 64 bytes per active hydraulic cell. Mobile bed patches have separate storage. | [Physical allocation accounting](watershed-cache.md) |
| Four-ring horizon and watershed map | Ring half-width / grid spacing in meters: 1,458 / 27, 4,374 / 54, 19,764 / 324, 58,320 / 972. Camera far plane 72,000 m. `WatershedGenOverlay` samples L3 terrain and natural basin membership. Startup mesh cache format 54. | `[D]` rendering resolution |
| Spin-up anchor & cadence | October 1 water year. Live routing for the final six hours or all available history if shorter. One-minute forcing, groundwater intervals up to 15 s and a common wave-limited hydraulic step of 0.0625 s or less. | `[D]` Temporal discretization choice |
| Visual sample grids | `0.25 m` (`64 × 64` = `16 m`) `DynamicWaterField` | [D] Discretization |

## Primary sources

- Ashton, G. D. (Ed.). (1986). *River and Lake Ice Engineering*. Water Resources Publications.
- Ashton, G. D. (1989). Thin ice growth. *Water Resources Research*, 25(3), 564–566.
- Barnes, R. (2014). Priority-Flood: An optimal depression-filling and watershed-labeling algorithm for digital elevation models. *Computers & Geosciences*, 62, 117–127.
- Barnes, R., Callaghan, K. L., & Wickert, A. D. (2020). Computing water flow through complex landscapes – Part 2: Finding hierarchies in depressions and morphological segmentations. *Earth Surface Dynamics*, 8, 431–447.
- Barnes, R., Callaghan, K. L., & Wickert, A. D. (2021). Computing water flow through complex landscapes – Part 3: Fill–Spill–Merge: flow routing in depression hierarchies. *Earth Surface Dynamics*, 9, 105–121.
- Bilello, M. A. (1980). *Maximum Thickness and Subsequent Decay of Lake, River and Fast Sea Ice in Canada and Alaska* (CRREL Report 80-6). U.S. Army Cold Regions Research and Engineering Laboratory.
- Braun, J., & Willett, S. D. (2013). A very efficient $O(n)$, implicit and parallel method to solve the stream power equation governing fluvial incision and landscape evolution. *Geomorphology*, 180–181, 170–179.
- Caine, N. (1996). Streamflow patterns in the alpine environment of North Boulder Creek, Colorado Front Range. *Zeitschrift für Geomorphologie*, Supplementband 104, 27–42.
- Dunne, T. (1978). Field studies of hillslope flow processes. In M. J. Kirkby (Ed.), *Hillslope Hydrology*, 227–293. Wiley.
- Farnsworth, R. K., Thompson, E. S., & Peck, E. L. (1982). *Evaporation Atlas for the Contiguous 48 United States* (NOAA Technical Report NWS 33/34). National Weather Service.
- Freeze, R. A., & Cherry, J. A. (1979). *Groundwater*. Prentice-Hall.
- Heimsath, A. M., Dietrich, W. E., Nishiizumi, K., & Finkel, R. C. (1997). The soil production function and landscape equilibrium. *Nature*, 388, 358–361.
- Hey, R. D., & Thorne, C. R. (1986). Stable channels with mobile gravel beds. *Journal of Hydraulic Engineering*, 112(8), 671–689.
- Hock, R. (1999). A distributed temperature-index ice- and snowmelt model including potential direct solar radiation. *Journal of Glaciology*, 45(149), 101–111.
- Hock, R. (2003). Temperature index melt modelling in mountain areas. *Journal of Hydrology*, 282(1–4), 104–115.
- Hood, E., Williams, M., & Cline, D. (1999). Sublimation from a seasonal snowpack at a continental, mid-latitude alpine site. *Hydrological Processes*, 13(12–13), 1781–1797.
- Hooke, R. L. (1991). Positive feedbacks associated with erosion of glacial cirques and overdeepenings. *Geological Society of America Bulletin*.
- Matsuoka, N. (2001). Microgelivation versus macrogelivation: Towards bridging the gap between laboratory and field frost weathering. *Permafrost and Periglacial Processes*, 12(3), 299–313.
- Priestley, C. H. B., & Taylor, R. J. (1972). On the assessment of surface heat flux and evaporation using large-scale parameters. *Monthly Weather Review*, 100(2), 81–92.
- Rawls, W. J., Brakensiek, D. L., & Miller, N. (1983). Green-Ampt infiltration parameters from soils data. *Journal of Hydraulic Engineering*, 109(1), 62–70.
- Roering, J. J., Kirchner, J. W., & Dietrich, W. E. (1999). Evidence for nonlinear, diffusive sediment transport on hillslopes and implications for landscape morphology. *Water Resources Research*, 35(3), 853–870.
- Rosenberry, D. O., Lewandowski, J., Meinikmann, K., & Nützmann, G. (2015). Groundwater – the disregarded component in lake water and nutrient budgets. *Hydrological Processes*, 29(13), 2895–2921.
- Shobe, C. M., Tucker, G. E., & Barnhart, K. R. (2017). The SPACE 1.0 model: a Landlab component for 2-D calculation of sediment transport, bedrock erosion, and landscape evolution. *Geoscientific Model Development*, 10(12), 4577–4604.
- Wigmosta, M. S., Vail, L. W., & Lettenmaier, D. P. (1994). A distributed hydrology-vegetation model for complex terrain. *Water Resources Research*, 30(6), 1665–1679.
- Wolman, M. G., & Miller, J. P. (1960). Magnitude and frequency of forces in geomorphic processes. *Journal of Geology*, 68(1), 54–74.
- Yuan, X. P., Braun, J., Guerit, L., Rouby, D., & Cordonnier, G. (2019). A new efficient method to solve the stream power law model taking into account sediment deposition. *Journal of Geophysical Research: Earth Surface*, 124(6), 1346–1365.
A cache identifies the contributing watershed and exact simulation epoch.

### Refined channel conveyance

Water storage in a 2 m finite volume is the area mean of positive depths above the evolving Stage B columns. Sorted elevation breakpoints invert volume to free surface exactly for piecewise-constant column heights. The live solver uses one water level per volume [D]. It integrates pressure and friction across shared faces at the finer of the two adjacent column spacings. At each strip the sill is the higher of its two edge beds. Hydraulic area per unit width is mean positive flow depth. Parallel Manning strips give conveyance per unit width K = mean(h^(5/3)) / n [D]. In the inertial discharge equation friction acceleration is g A q |q| / K� for unit-width area A, reducing to the uniform-bed expression when depths coincide. One signed discharge per face transfers identical volumes on both sides. The same sparse storage curves supply the local stage readback and survive cache reload. Within a parent this closure assumes hydraulic connection of the wet strips. It cannot resolve isolated currents within a parent.
Each completed hydrological minute and residency change publishes a single snapshot of all in-basin cells on the GPU worker. View movement only relocates the render clipmap. Both point depth and stage sample the same stored cell state across the entire resident basin. Interpolation normalizes over available in-basin corners. Queries in unsolved basins are reported as unavailable, never as measured zero depth.
