# Watershed dispatch

Each hydraulic, adaptive-rebuild, and sediment phase compiles as a dedicated compute pipeline. The phase is fixed at shader compilation so the device discards unrelated branches and temporary storage. All phases within a solver share one descriptor layout, separated by barriers that preserve the order of face fluxes, donor limiting, continuity, infiltration, and bedload transfer on every timestep.

## Compact active dispatch

Every active cell uses the [common hydraulic timestep](live-watershed.md#common-hydraulic-time-on-the-adaptive-mesh). Each surface phase dispatches over the full compact active array. The fine-parent soil reduction dispatches over a separate list of `2 m` parents subdivided into `0.5 m` or `1 m` cells. Both counts come from the spatial classification. The GPU also sets independent indirect dispatches for sediment donors and receivers.

## Synchronized checks for active water and mobile beds

At each synchronized classification point the GPU examines every active parent and the surrounding dry expansion collar. It uses the current depth distribution, incident and outward face discharges, Shields excess, available cover, bed displacement and neighboring wet states to select [cell sizes](live-watershed.md). A change in flow direction can affect either side of a page face. The mean elevation of a storage page has no role in these decisions. Changing distant dry rock without changing local terrain, contact faces, datum, forcing or stability bounds must leave the active reach's water and sediment evolution unchanged.

Inspect the spatial mesh at the start of each accepted groundwater interval and after every four hydraulic ticks within it [D]. One `2 m` parent spans four finest cells. A one-face-per-tick stencil can propagate a disturbance that distance across fine cells between checks. This is a spatial resolution choice. Fast wet fronts can still have discretization error. A shorter final block ends at the interval boundary. Wave stability is checked before every hydraulic step. Counts of remote wet cells and frontier hits cannot lengthen the interval between spatial checks.

An advancing front bordering subcell relief or a mobile bed uses the fine second collar [D] because the original parent elevation cannot bound the current contact. A dry frontier with either kind of relief also remains eligible for expansion.

The GPU counts required cells, changed levels, wet collars and newly dry parents. Rebuild only for a changed layout, refined timestep or active frontier. A rebuild uses the alternate compact buffers, enforces spatial 2:1 balance and regenerates the directory and indirect dispatches. These checks and hydraulic updates use the same physical inputs during replay, live advancement and restoration.

## Stress-compacted bedload dispatch

After the hydraulic shear pass evaluates positive excess Shields stress on `L0` (`0.5 m`) cells and writes each cell's Shields excess before continuity:

- A compaction pass admits cells with positive outgoing transport capacity into **`BedDonorList`** and deduplicates all receiving cells (plus exposed active open outlets) into **`BedGatherList`**, using per-cell atomic admission so each receiver enters once.
- Both the bedload donor flux pass and receiver bed-update pass execute via indirect dispatches sized directly to `BedDonorList` and `BedGatherList`, splitting large lists across both X and Y dispatch dimensions.
- When no cell exceeds the incipient-motion threshold, both lists are empty and the solver launches **zero bedload workgroups**. Mobilized `64 B` permanent mobile bed patches increment `bedStamp`, refresh `L0` datum-relative bed elevations, update the `2 m` parent mean via balanced binary reduction, and return any expelled pore water to the surface.

## Sharing the GPU during live play

When one minute comes due at normal speed, the worker shares the remaining wall time among the active footprint's outstanding hydraulic ticks. It targets about 4 ms of work per submission [D], adjusting the number of complete base ticks to their measured cost. A complete tick includes all hydraulic phases and any triggered sediment passes. The worker waits for the submitted work to finish and gives graphics up to twice the measured work time [D], reserving the last 10% of the minute for publication and timing variation [D]. The [rolling GPU time target](stage-b-scheduling.md#foreground-and-pacing) separately accounts for this live work when admitting speculative terrain packets. If another minute, a synchronous request or shutdown is pending, pacing stops. Backlog, initialization and accelerated time perform no graphics waits. They target about 100 ms of work per submission [D]. Both targets admit at least one complete tick, so a single expensive step can overrun the target.

The timing budget only controls submission and waiting. A submission boundary preserves the compact active cells, `BufDir`, and indirect lists. The worker retires dry storage only at spatial checks or interval boundaries and publishes complete minutes.

The isolated minute profiler reports the active cell counts by spatial level alongside `BedDonorList`/`BedGatherList` counts and timing measurements. At a minute boundary the GPU worker may read the active cell count. A count of zero after vertical exchange proves there are no surface or sediment transfers to calculate. This changes execution cost only. The minute, outlet ledger, and climate continue to advance. Any positive film or incoming source participates in the active-set evaluation.
