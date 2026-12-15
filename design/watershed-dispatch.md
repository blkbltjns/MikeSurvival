# Watershed dispatch

Each hydraulic, adaptive-rebuild, and sediment phase compiles as a dedicated compute pipeline. The phase is fixed at shader compilation so the device discards unrelated branches and temporary storage. All phases within a solver share one descriptor layout, separated by barriers that preserve the order of face fluxes, donor limiting, continuity, infiltration, and bedload transfer on every timestep.

## Clock-sorted active dispatch and boundary halos

Active surface-water cells in the `64 B` compact array are maintained sorted in-place by local timestepping clock (`k = 0..4`), partitioned by five prefix end offsets `clockEnd[0..4]`. Sleeping boundary cells that border a faster clock tier across a `2:1` clock interface are gathered into four fused sleeping-boundary halo lists (`HaloList[0..3]`, corresponding to clocks `k = 1..4`).

On each hydraulic tick at clock mask `k_max` (where all clocks `k <= k_max` advance together at `dt_k = baseDt * 2^k`):

- Each shallow-water phase (face predictor and vector friction, race-free donor volume limiting, continuity with per-`2 m`-parent Green–Ampt infiltration, and `fluxAccum` update) launches **one contiguous indirect dispatch** covering awake cells `[0, clockEnd[k_max])` plus the active boundary `HaloList` ranges. Sleeping interiors remain completely untouched.
- Fast cells update their depths immediately on every fine tick and accumulate opposite-sign face transfers smoothly into adjacent sleeping neighbors' `4 B` `fluxAccum` words. When a slower clock wakes on its aligned tick (or early via wake-up), `fluxAccum` folds into its depth with live remaining-depth donor limiting—zero upfront lump dumps.
- Before advancing, any dry `2 m` parent whose incoming supply exceeds the [Green–Ampt intake bound](live-watershed.md) or any dry-wet expansion collar wets and activates at `L0` (`0.5 m`), `k = 0`. Both dry-collar wetting and wave-CFL violations trigger **immediate wake-up** and clock refinement regardless of scheduled check cadence.
- Active indices, `clockEnd[0..4]`, `HaloList[0..3]`, and indirect dispatch arguments are transient on the GPU and rebuilt deterministically after reload or structural change.

## Upstream-churn tiered check frequencies

Re-evaluating spatial levels (`L0–L5`) and local clocks (`k = 0..4`) scales with local flow activity using **upstream-churn tiered check frequencies** across **7 power-of-2 intervals** (`0.25, 0.5, 1, 2, 4, 8, 16 s` `[D]`):

1. Over each check window, the solver walks the basin's `54 m` `L3` steepest-descent drainage tree to sum `(changedCells, activeCells)` downstream into each page, computing the percentage of upstream active cells that changed spatial level during the last check interval.
2. That upstream churn percentage maps linearly across the 7 power-of-2 check slots on aligned time boundaries: **`0% -> 16 s`**, **`50% -> 2 s`**, **`100% -> 0.25 s`** `[D]` (slot `i = round(6 * churnFraction)` selecting `2^(4 - i)` seconds).
3. Dry-collar wetting and wave-CFL violations bypass the tiered timer for immediate wake-up.
4. A fast **`DirtyCheck`** pass tests whether any checked region actually changed spatial level, woke up, or retired dry storage. When zero cells changed, the solver skips compact buffer rebuilds, `BufDir` repacking, and halo reconstruction completely; otherwise, it compacts into the alternate double-buffered `64 B` cell and `4 B` `fluxAccum` arrays behind a barrier, enforces `|levelA - levelB| <= 1` and `|clockA - clockB| <= 1`, and rebuilds `clockEnd[0..4]` and `HaloList[0..3]`.

## Stress-compacted bedload dispatch

After the hydraulic shear pass evaluates positive excess Shields stress on `L0` (`0.5 m`), `k = 0` cells and writes each cell's Shields excess before continuity:

- A compaction pass admits cells with positive outgoing transport capacity into **`BedDonorList`** and deduplicates all receiving cells (plus exposed active open outlets) into **`BedGatherList`**, using per-cell atomic admission so each receiver enters once.
- Both the bedload donor flux pass and receiver bed-update pass execute via indirect dispatches sized directly to `BedDonorList` and `BedGatherList`, splitting large lists across both X and Y dispatch dimensions.
- When no cell exceeds the incipient-motion threshold, both lists are empty and the solver launches **zero bedload workgroups**. Mobilized `64 B` permanent mobile bed patches increment `bedStamp`, refresh `L0` datum-relative bed elevations, update the `2 m` parent mean via balanced binary reduction, and return any expelled pore water to the surface.

## Sharing the GPU during live play

When one minute comes due at normal speed, the worker shares the remaining wall time across the outstanding hydraulic ticks across whole watersheds. It targets about 4 ms of work per submission [D], adjusting the number of complete base ticks to their measured cost. A complete tick includes all awake hydraulic phases and any triggered `k = 0` sediment passes. The worker waits for the submitted work to finish and gives graphics up to twice the measured work time [D], reserving the last 10% of the minute for publication and timing variation [D]. Only the worker waits. If another minute, a synchronous request or shutdown is pending, pacing stops. Backlog, initialization and accelerated time perform no graphics waits. They target about 100 ms of work per submission [D]. Both targets admit at least one complete tick, so a single expensive step can overrun the target.

The timing budget only controls submission and waiting. A submission boundary preserves the compact active cells, `BufDir`, `clockEnd[0..4]`, `HaloList[0..3]`, `fluxAccum`, and indirect lists. The worker retires dry storage only on synchronized alignment boundaries and publishes complete minutes.

The isolated minute profiler reports the active cell counts by spatial level and clock alongside `BedDonorList`/`BedGatherList` counts and timing measurements. At a minute boundary the GPU worker may read the active cell count. A count of zero after vertical exchange proves there are no surface or sediment transfers to calculate. This changes execution cost only. The minute, outlet ledger, and climate continue to advance. Any positive film or incoming source activates `L0` surface-water cells at the canonical step.
