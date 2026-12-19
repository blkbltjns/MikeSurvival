# Watershed Streaming — Design

Stage A supplies initial surveyed elevations ([geology-design.md](geology-design.md) §1.1). The simulation uses the [last in-core outlet](watershed-footprint.md) to select contributing land for historical terrain ([stage-b-rivers.md](stage-b-rivers.md)) and live water ([live-watershed.md](live-watershed.md)), each computing flow from its evolving state. Spatial storage follows the canonical centered 3×3 `WorldGrid` (`L0 = 2 m` through `L9 = 39,366 m`; [world-design.md](world-design.md)): `L0 = 2 m` ground cells pack `27 × 27` (`729` cells) into each `L3 = 54 m` container (`StageBL3Container`, `56 B/cell` uniform across 7 typed scalar arrays), matching `WorldCellStore`, `EcohydrologyField`, and `TerrainStreamer3D` cells 1:1. `DynamicWaterField` projects published watershed state into read-only `0.25 m` display samples; all physical state belongs to the watershed or terrain.

## 1. Survey, geological terrain, live water, and state ownership

Each canonical `L7` (`4,374 m`) survey includes a finite `L6` collar (`135 × 135` `L3` = `7,290 m`). All contributing land within that survey participates in the solution; neighboring surveys may have different exterior controls and need not agree where their collars overlap.

- **Stage A terrain domains (`VoronoiRockiesTerrain`, `StageA-L9`):** Solves world-aligned `54 m` Delaunay/Voronoi domains (four coordinate-parity ranks, `27`-node `L6` apron) across the `L9` (`39,366 m`) window around the player, resampling onto continuous `L2 = 18 m` C¹ Catmull-Rom sparse pages (`L3Page`/`L2Page`) and exporting contiguous `18 m` patches (`ExportResamplePatch`) to GPU Stage B ([geology-design.md](geology-design.md) §1.1).
- **Historical drainage (`StageBCoverageManager` + `GpuStageBCompute`):** `GeologicalWatershed` traces Stage A to each last in-core outlet and `GpuStageBCompute` solves at `2 m` over [packed storage](stage-b-storage.md), publishing `56 B/cell` `StageBL3Container` pages (elevation, materials, refined columns, rock inventory, geological discharge). Background scheduling covers the current `L7` sector and its eight neighbors ([stage-b-scheduling.md](stage-b-scheduling.md)). Only the active footprint supplies live game water; a visible neighbor on the `512 m` clipmap never joins or activates an inactive water state.
- **Unified `2 m` live Vulkan GPU hydrology (`GpuWatershedCompute`, `Watershed2m-GPU`, strictly GPU-only):**
  - `UnifiedWatershedPartition.BuildRoutingGrid` supplies carved static ground. Seasonal initialization advances Oct-1 → `Target - 6 h` with a drained surface (`surf_h = 0`), followed by `6 h` [D] (`360` whole minutes) of live coupled surface routing to refill channels and depressions and settle baseflow before play starts.
  - *Live canonical cadence:* Minute atmospheric forcing with [groundwater intervals](groundwater.md) of at most `15 s` (`watershed_2m_vertical.glsl`) paired with sparse `DispatchIndirect` Bates (2010) / Audusse et al. (2004) 2D shallow-water routing (`CanonicalSurfaceFlowSubstepsPerMinute = 960`, `0.0625 s` nominal wave-limited substep) on the six-level adaptive surface-water grid (`W0..W5`; [live-watershed.md](live-watershed.md), [watershed-dispatch.md](watershed-dispatch.md)), bounded Green–Ampt infiltration, and live player `2 m` edits via `TryApplyInputs` (`WaterColumnInput.EarthDelta`).
  - **Snapshot publication, clipmap & checkpoints:** Each completed hydrological minute and residency change publishes a single immutable snapshot of all in-basin cells on the GPU worker; view movement only relocates the render clipmap. Both point depth and stage sample the same stored cell state across the resident basin (interpolating across available in-basin corners), while queries in unsolved basins report unavailable rather than measured zero depth. `watershed_2m_pack_clipmap.glsl` packs a world-aligned `256 × 256` (`512 × 512 m`, `2 m/texel`) `RGBA16F` clipmap (snow depth, soil saturation, surface water depth, flow speed). Basin checkpoints write atomically via a temporary file ([watershed-cache.md](watershed-cache.md); see [format versions](dev-plan.md#format-versions)).
- **Container-owned ecohydrology (`EcohydrologyField`):** Each `L3 = 54 m` container owns its signed timestamp `LastUpdatedWorldTimeSeconds` (`WorldTimeSeconds`, `0 = Day 0 00:00`) and individual organisms (`GetCellFeatures(subX, subZ)`, `CellFeatureRevision`, `ConiferLai`, `AspenLai`; [ecohydrology-design.md](ecohydrology-design.md)), reading exact `L0 = 2 m` GPU hydrology via `IUnified2mHydrologySource`.

### Architectural design rationale

- **Centered 3×3 `L0..L9` (`2 × 3^k` m) hierarchy:** Odd 3×3 subdivision keeps an exact center cell surrounded by 8 symmetric neighbors at every scale with `(0, 0)` dead-center across all levels.
- **Physical resolution:** `WorldGrid` `L0 = 2 m` columns hold soil, snow, and parent water budgets; fine terrain columns and adaptive `W0..W5` surface volumes resolve hydraulic detail. Scheduling and paging hierarchies never prescribe flow direction.
- **Terrain continuity & coverage:** The `L6` apron supplies boundary data to Stage A; Catmull-Rom interpolation reads shared frozen stencils across pages; every watershed step sees its complete domain including terrain outside the display clipmap.

## 2. Watershed discovery and scheduling

The [coverage growth rule](watershed-footprint.md#what-changes-when-coverage-grows) applies equally at edges and corners: admit missing public pages without altering existing neighbors, publish only completed geological results, allow speculative work to yield to urgent requests without exposing partial fields, and deduplicate repeated requests for the same job. The [shared GPU budget](stage-b-scheduling.md#foreground-and-pacing) charges live and historical work against a `10%` rolling time target [D] (urgent work may exceed it) with [memory admission](stage-b-scheduling.md#device-memory-and-admission) tracked separately.

Identify each watershed by the last `L3` page in its owning `L7` sector along the drainage path (including external reaches that return to the core). Only the outlet containing the player advances live; loading and prewarming request that single outlet, deferring unseen catchments until entry. The main thread coalesces the latest requested `L3` page and whole minute so crossing and returning cannot strand an intermediate request. Moving within the current drainage refreshes only the clipmap without switching GPU storage or invalidating water meshes; switching outlets retains the outgoing state (with edits and completed minute) on the host before releasing its GPU storage.

Weather history is an immutable sequence of calendar origins and overrides on whole-minute boundaries. Cold starts without a matching checkpoint run seasonal and routed initialization at the original epoch; retained outlets resume at their completed minute and replay every missing minute in chronological order (interruptible between whole minutes by superseding movement). Calendar resets invalidate pending requests, paused states, and weather history together while reapplying retained solid earthworks/obstacles at the new minute zero [D].

Record each accepted [interaction](dynamic-water-design.md#interactions) at its completed minute in worker order (`minute n` inputs apply before forcing for `[n, n + 1)`). If a state covers only part of an action, defer publication and retain the whole action until full coverage exists. Keep the last complete display anchored to its world coordinates while a switch is pending, installing a new projection or clipmap only for the accepted page.

## 3. Multi-rate time-stepping schedule

A single conservation-law hydrology and two-layer erosion core ([watershed-carving-design.md](watershed-carving-design.md), [hydrology-design.md](hydrology-design.md)) runs across three timescales on fixed canonical `WorldTimeSeconds` boundaries:

### Geological carving (`[-T_geol, t_water_year_start)`)

1. **Stage A:** `VoronoiRockiesTerrain` solves regional relief, granite peaks, Pinedale glacial U-valleys (`> 2,750 m` ASL), and cirque tarns out to `L9` (`39,366 m`) on `StageA-L9`.
2. **Stage B:** `GpuStageBCompute` evolves terrain, sediment, and geological discharge over 10,000 years; `StageBCoverageManager` publishes `54 m` terrain pages.

### Water-year spin-up & catch-up (`GpuWatershedCompute` + `EcohydrologyField`)

- **USGS Water Year anchor (`Oct 1` / `DOY = 274`):** Shared across `RockiesWeatherModel` (`ComputeWaterYearStartOffsetDays`), `GpuWatershedCompute`, and `EcohydrologyField`. Drained seasonal stepping runs Oct-1 → `Target - 6 h`, followed by `6 h` [D] (`360` 1-minute ticks) of live coupled surface routing.
- **Backward calendar jump reversibility:** Jumping backward resets volatile hydrology and ecohydrology to `Oct 1` (`EcoSpinupBaseline`) and replays forward identically from $O(1)$ `RockiesWeatherModel` forcing.

### Live gameplay on the adaptive wet mesh

Every active watershed advances through each elapsed minute of recorded weather history. [Groundwater exchange](groundwater.md) selects synchronous substeps from contact thicknesses and hydraulic gradients; backward-Euler Green–Ampt infiltration solves $x = K \Delta t (1 + \psi \Delta\theta / (F + x))$ [D] (resetting the wetting front when an unponded column reaches field capacity [D]). Positive films awaken routing regardless of depth, preserving sub-micrometer volumes without rounding loss. Face friction uses the implicit quadratic root for Manning and obstacle drag, and bed elevation increments stay separate from absolute elevations until taking face differences.

## 4. Internal flow and player edits

Inside a grid each shared face has one physical exchange with opposite volume changes on both sides regardless of storage boundaries. The game supplies one exterior exit per footprint; direct solves support [multiple physical exit faces](live-watershed.md#physical-exit-faces).

- **Transported rock drag:** Every transported surface block contributes to the `2 m` cell containing its world-space center (`W = sum D_i`, width-weighted height `H = sum(D_i H_i) / W`, projected area $\pi W \min(h, H) / 4$ [D], quantized into 3-bit logarithmic bins [D] and averaged across adjacent cells at shared faces).
- **Player edits:** Earthworks alter the solid boundary and soil stock; solid obstacles displace water; explicit water inputs modify column liquid directly.

## 5. Strict single-seed determinism, discovery/thread invariance, and shell sync

Terrain, weather, and water share one `worldSeed` and four binding invariants:

1. **Single shared `worldSeed` purity:** Zero unseeded random state, zero wall-clock timestamps, and zero non-deterministic `Dictionary` / `HashSet` / `ConcurrentDictionary` iteration order; all spatial traversals follow canonical sorted coordinate order.
2. **Discovery-order and reload invariance:** Stage A parity domains, Stage B canonical footprints, Oct-1 cache-miss starts, and exact checkpoint/weather replay ensure load order controls availability only; each owning sector supplies identical published samples regardless of overlapping contributor sets.
3. **Thread-order invariance:** `Parallel.For` writes strictly to disjoint per-index buffers; every Priority-Flood heap comparison, steepest-descent link, Union-Find merge, topological sort, confluence sum, and segment deduplication breaks ties by canonical global `(Z, X)` coordinates.
4. **Weather/time purity & reversibility:** Pure $O(1)$ `RockiesWeatherModel(worldSeed, x, z, worldTimeSeconds)` ensures backward calendar jumps replay with zero residual contamination.

The startup map and `M` overlay show resident terrain coverage and active watershed membership; terrain samples read published mobile bed displacement and exact excavation height together with zero dependence on visibility.

## 6. Streaming invariants vs. design choices

| Component / Parameter | Value / Rule | Classification |
|---|---|---|
| Single `worldSeed`, discovery/reload, thread-order & reversibility | Canonical sorted traversals, disjoint parallel writes, exact Oct-1 replay | Determinism invariant |
| `WorldGrid` centered 3×3 hierarchy | `L0 = 2 m` .. `L9 = 39,366 m` centered on `(0, 0)` ([world-design.md](world-design.md)) | [D] Canonical grid |
| Stage A terrain domains | Origin `L8` stencil, outer `L7` intervals, `L6` apron, 4 parity ranks | Determinism invariant + [D] sizes |
| Stage B terrain paging | [Continuous geological solve](stage-b-rivers.md) and `56 B/cell` `54 m` public pages ([stage-b-scheduling.md](stage-b-scheduling.md#residency)) | Architectural invariant |
| Watershed storage | `4 B` per-`2 m`-parent directory (`BufCellDirectory`), `64 B` active `W0..W5` cells, separate `64 B` mobile bed patches ([watershed-cache.md](watershed-cache.md); see [format versions](dev-plan.md#format-versions)) | Physical allocation contract |
| Four-ring horizon & startup caches | Outer half-widths / grid spacing (m): `±1,458 / 27`, `±4,374 / 54`, `±19,764 / 162`, `±58,320 / 243`; camera far `72,000 m`; see [format versions](dev-plan.md#format-versions) | [D] Rendering resolution |
| Spin-up anchor, cadence & visual blocks | Oct-1 water year, `6 h` routed spin-up, 1-min forcing, `<= 15 s` groundwater, `<= 0.0625 s` wave-limited surface substeps; `0.25 m` (`16 m`) `DynamicWaterField` blocks | [D] Discretization |

## Primary sources

- Audusse, E., Bouchut, F., Bristeau, M.-O., Klein, R., & Perthame, B. (2004). A fast and stable well-balanced scheme with hydrostatic reconstruction for shallow water flows. *SIAM Journal on Scientific Computing*, 25(6), 2050–2065.
- Barnes, R. (2014). Priority-Flood: An optimal depression-filling and watershed-labeling algorithm for digital elevation models. *Computers & Geosciences*, 62, 117–127.
- Bates, P. D., Horritt, M. S., & Fewtrell, T. J. (2010). A simple inertial formulation of the shallow water equations for efficient two-dimensional flood inundation modelling. *Journal of Hydrology*, 387(1–2), 33–45.
- Braun, J., & Willett, S. D. (2013). A very efficient $O(n)$, implicit and parallel method to solve the stream power equation governing fluvial incision and landscape evolution. *Geomorphology*, 180–181, 170–179.
- Hock, R. (1999). A distributed temperature-index ice- and snowmelt model including potential direct solar radiation. *Journal of Glaciology*, 45(149), 101–111.
- Hood, E., Williams, M., & Cline, D. (1999). Sublimation from a seasonal snowpack at a continental, mid-latitude alpine site. *Hydrological Processes*, 13(12–13), 1781–1797.
- Hooke, R. L. (1991). Positive feedbacks associated with erosion of glacial cirques and overdeepenings. *Geological Society of America Bulletin*, 103(8), 1104–1108.
- Priestley, C. H. B., & Taylor, R. J. (1972). On the assessment of surface heat flux and evaporation using large-scale parameters. *Monthly Weather Review*, 100(2), 81–92.
- Rawls, W. J., Brakensiek, D. L., & Miller, N. (1983). Green-Ampt infiltration parameters from soils data. *Journal of Hydraulic Engineering*, 109(1), 62–70.
- Roering, J. J., Kirchner, J. W., & Dietrich, W. E. (1999). Evidence for nonlinear, diffusive sediment transport on hillslopes and implications for landscape morphology. *Water Resources Research*, 35(3), 853–870.
- Shobe, C. M., Tucker, G. E., & Barnhart, K. R. (2017). The SPACE 1.0 model: a Landlab component for 2-D calculation of sediment transport, bedrock erosion, and landscape evolution. *Geoscientific Model Development*, 10(12), 4577–4604.
