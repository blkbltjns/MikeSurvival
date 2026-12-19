# Watershed dispatch

Each hydraulic, adaptive-rebuild, and sediment phase compiles as a dedicated compute pipeline fixed at shader compilation so the GPU discards unrelated branches and temporary storage. All phases within a solver share one descriptor layout separated by barriers preserving face fluxes, donor limiting, continuity, infiltration, and bedload transfer on every timestep.

## Compact active dispatch

Every active cell uses the [common hydraulic timestep](live-watershed.md#common-hydraulic-time-on-the-adaptive-mesh). Each surface phase dispatches over the full compact active array. The fine-parent soil reduction dispatches over a separate list of `2 m` parents subdivided into `W0` (`0.5 m`) or `W1` (`1 m`) cells. Both counts come from spatial classification, and the active tile list (`BuildActiveTileList`) reads `TileFlagsBuf` read-only with workgroup-shared compaction. The GPU sets independent indirect dispatches for sediment donors and receivers.

## Synchronized checks for active water and mobile beds

At each synchronized classification point the GPU examines every active parent and the surrounding dry expansion collar, using depth distribution, incident and outward face discharges, Shields excess, available cover, bed displacement, and neighboring wet states to select [adaptive cell levels (`W0..W5`)](live-watershed.md). The mean elevation of a storage page has no role in these decisions; changing distant dry rock without altering local terrain, contact faces, datum, forcing, or stability bounds leaves active water and sediment evolution unchanged.

Inspect the spatial mesh at the start of each accepted groundwater interval and after every four hydraulic ticks within it [D]. One `2 m` parent spans four `W0` (`0.5 m`) cells, so a one-face-per-tick stencil can propagate a disturbance across a parent between checks. A shorter final block ends at the interval boundary, and wave stability is checked before every hydraulic step. Counts of remote wet cells and frontier hits never lengthen the interval between spatial checks.

An advancing front bordering subcell relief or a mobile bed uses the fine second collar [D] because the original parent elevation cannot bound the current contact; a dry frontier with either kind of relief remains eligible for expansion.

The GPU counts required cells, changed levels, wet collars, and newly dry parents, rebuilding into the alternate compact buffers only for a changed layout, refined timestep, or active frontier, enforcing 2:1 spatial balance and regenerating `BufCellDirectory` and indirect dispatches.

## Stress-compacted bedload dispatch

After the hydraulic shear pass evaluates positive excess Shields stress on `W0` (`0.5 m`) cells and writes each cell's Shields excess (`cells[id].geom.w`) before continuity:

- Surface-flow Phase 0 increments `ctrl.bedEpoch` once per tick. A compaction pass admits cells with positive outgoing transport capacity into **`BufBedDonor`** (`bedDonorList`), storing each cell's `donorSlot` in `cells[id].meta.w` indexing `bedStrips`, and deduplicates receiving cells (plus exposed active outlets) into **`BufBedGather`** (`bedGatherList`) using per-cell atomic `(donorEpoch, gatherEpoch)` deduplication in `bedStamps[p]` (`BedStampBuf` is read-only during bedload).
- Both the bedload donor flux pass and receiver bed-update pass execute via indirect dispatches sized directly to `BufBedDonor` and `BufBedGather`, splitting large lists across X and Y dispatch dimensions.
- When no cell exceeds the incipient-motion threshold, both lists are empty and the solver launches **zero bedload workgroups**. Mobilized `64 B` permanent mobile bed patches refresh `W0` datum-relative bed elevations, update the `2 m` parent mean via balanced binary reduction, and return any expelled pore water to the surface.

## Sharing the GPU during live play

When one minute comes due at normal speed, the worker shares remaining wall time among outstanding hydraulic ticks, targeting about `4 ms` of work per submission [D] adjusted to measured cost per complete tick (all hydraulic phases plus any triggered sediment passes). The worker waits for submitted work and gives graphics up to twice the measured work time [D], reserving the last `10%` of the minute for publication and timing variation [D]. The [rolling GPU time target](stage-b-scheduling.md#foreground-and-pacing) accounts for this live work when admitting speculative terrain packets. If another minute, synchronous request, or shutdown is pending, pacing stops. Backlog, initialization, and accelerated time perform no graphics waits and target about `100 ms` per submission [D] (always admitting at least one complete tick).

The timing budget controls submission and waiting only, preserving compact active cells, `BufCellDirectory`, and indirect lists at submission boundaries and publishing complete minutes. The isolated minute profiler reports active cell counts by spatial level (`W0..W5`) alongside `BufBedDonor`/`BufBedGather` counts and timing measurements. At a minute boundary an active cell count of zero after vertical exchange confirms zero surface or sediment transfers are needed while continuing to advance the minute, outlet ledger, and climate.
