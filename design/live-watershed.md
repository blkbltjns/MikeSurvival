# Continuous live watershed

## Physical domain

Each fixed `WorldGrid` `L7` core (`4,374 m`, `81 × 81` `L3` pages, `6,561` pages) uses its [Stage A drainage footprint](watershed-footprint.md) with an `L6` collar (`27` `L3` pages = `1,458 m` per side, forming a `135 × 135` `L3` / `7,290 m` survey). The last in-core page on each surveyed path identifies the outlet, including every contributor within the survey (including reaches that leave and return). The next page downstream supplies the external face direction and control elevation. Each query selects its own `L7` core before looking up the outlet; only that core publishes at the query, even when a neighboring solution also simulates the same land as a contributor.

The shell loads each requested footprint as a unit keyed by the global coordinates of its in-core outlet, supplying one open boundary. Independently loaded footprints exchange no water or sediment; [adding adjacent cells](watershed-footprint.md#what-changes-when-coverage-grows) leaves existing state and clocks intact. Inside a grid, current water surface, momentum, and bed determine flow, allowing channels to move or reverse as the bed changes.

## Scheduling and recovery

Only the player's active watershed advances during a live minute. Each independent outlet retains its own clock (completed canonical minutes since initial epoch). Before loading another watershed, withdraw the outgoing publication and move its completed state (including all player changes) to host storage with its clock unchanged. Neither clipmap proximity nor memory eviction triggers routing.

On demand, restore the selected state or initialize at the epoch, replaying each missing minute chronologically with recorded weather and [accepted interactions](watershed-streaming-design.md#2-watershed-discovery-and-scheduling) while preserving the action cursor. A calendar reset discards prior water states while retaining solid displacements. Queued live requests take precedence over background terrain work between submissions; the explicit multi-watershed analysis interface can advance and composite several independently completed states, including paged host states.

Prepare compact static terrain, profile table, and directory via a one-use grid factory before committing device storage so double-precision assembly arrays stay out of the resident solver. On a fresh load, [seasonal conditioning](hydrology-design.md) begins with two device-resident dynamic fields and vertical weather descriptors (no overland routing), allocating the per-parent directory, compact active-cell array, soil and bedload lists, and mobile bed structures only at the transition to minute routing. Add a newly initialized watershed to the resident set only after its entire startup history succeeds.

When a `2 m` parent holds mean depth $H$ without an existing sub-cell distribution, initialize its sixteen equal-area `W0` (`0.5 m`) children to a common stage solving $\sum \max(0, \text{stage} - z) = 16 H$ (iteratively dropping dry children from the upper bound $16 H$ until stable), preserving volume under arbitrary bed displacement. Restored active cells carry their own depth and discharge distribution.

Each `2 m` column owns soil water, snow, ice, and climate, while surface water runs on the six-level adaptive grid (`W0..W5`: `0.5 m` to `16 m`) layered above it. Identical shallow-water face, infiltration, friction, and bedload equations apply across every adjacent pair including `54 m` page seams.

### Physical exit faces

Each declared exterior control supplies its logical `2 m` parent, outward cardinal step, surveyed receiver elevation, and positive control distance, ordered by logical `(row, col)` independent of packed page order (at most one control per parent; closed grids pass an empty list). Resolve boundaries against the assembled grid before packing: if the receiver is represented, drop that exit so water, groundwater, and sediment use the ordinary shared face in either direction.

At each exterior face, only the four `W0` (`0.5 m`) columns adjoining that face discharge (open outlets are always refined to `W0`). Critical-flow and resistance limits act on each wet column's head above the exterior sill; dry lips pass no liquid. Each exit accumulates discharged water, momentum, and exported solids, crediting the minute loss ledger once. A laboratory outlet without a directional face denotes a distributed `2 m` drain shared by all sixteen `W0` columns [D].

One minute of weather samples atmospheric rates at the minute boundary and integrates over each accepted [groundwater interval](groundwater.md) (at most one of four nominal `15 s` stages per minute [D]). Use at least `960` base hydraulic ticks per complete wet minute (`baseDt = 0.0625 s` nominal), scaled by the largest active power-of-two wave-stability multiplier and carried through remaining intervals of that minute. Each hydraulic stage completes across the entire active mesh before the sediment update for that tick.

## Two-grid adaptive surface-water architecture

The watershed solver separates permanent land-column state from dynamic overland water across two coupled grids (reserving `L0..L9` exclusively for `WorldGrid`, and naming the six adaptive water levels `W0..W5`):

1. **Permanent `2 m × 2 m` terrain & soil grid (`WorldGrid.L0`):** Owns static terrain elevation, `RegolithDepthMeters`, median grain size $d_{50}$, rock and player obstacles, surveyed `ChannelHypsometry` micro-channels (`0.5 m` relative bed elevations and mobile cover), soil water ($W_{\text{soil}}$), cumulative infiltration front ($F$), snow, ice, canopy, weather forcing, Green–Ampt infiltration, and lateral groundwater (`15 s` nominal intervals).
2. **Dynamic six-level adaptive surface-water grid (`W0..W5`):** Overland water runs at six power-of-two widths ($2^k \times 0.5\text{ m}$): `W0 = 0.5 m` (`4 × 4` per `2 m` parent), `W1 = 1 m` (`2 × 2` per parent), `W2 = 2 m` (`1` per parent), `W3 = 4 m` (`2 × 2` parents), `W4 = 8 m` (`4 × 4` parents), and `W5 = 16 m` (`8 × 8` parents).

Active surface-water cells reside in one compact array of **`64 B` per active cell** (`GpuAdaptiveSurfaceCell`), storing elevation relative to the integer basin datum, water depth $h_{\text{water}}$, Kahan carry, Shields excess (`geom.w`), four face discharges (`qxE`, `qzS`, `qW_mix`, `qN_mix`), four face predictors, coordinates, parent link, flags, and `donorSlot` (`meta.w`, indexing `bedStrips`). A **`4 B` per-`2 m`-parent directory (`BufCellDirectory`)** indexes the compact array in $O(1)$ by packing `(level, baseCellId)` (`16` contiguous `W0` cells, `4` contiguous `W1` cells, `1` `W2` cell, or a shared `W3..W5` supercell). Per-parent infiltration/carry scratch (`ParentWork`) packs cleanly into `24 B` (three `vec2`s in `std430`).

To keep `float32` elevation and slope precision uniform across mountain relief, subtract a single integer-meter **basin datum** (`DatumMeters`) from all terrain and water-surface elevations before GPU arithmetic, restoring it only at world-space queries and cache boundaries.

### Spatial balance, mixed-face ownership, and exact `2 m` Green–Ampt coupling

Adjacent active cells enforce strict **2:1 spatial balance** (`|levelA - levelB| <= 1`) across every cardinal face including `54 m` page seams. Equal-level faces place flux at center-to-center distance $w$ owned by the west or north cell (`qxE`/`qzS`). Across any `2:1` coarse/fine interface (`level_fine = level_coarse - 1`), the **finer side always owns the mixed face** (`qxE`/`qzS` when west/north of coarse, `qW_mix`/`qN_mix` when east/south of coarse) at width `w_fine` and exact center-to-center distance **`1.5 * w_fine`** (`0.75, 1.5, 3, 6, 12 m`). Before evaluating pressure gradients and resistance across a `2:1` face, project the coarse cell's bed and water surface tangentially by `±0.5 * w_fine` using a minmod-limited slope over wet tangential neighbors, recovering exact lake-at-rest ($\eta = \text{const} \Rightarrow q = 0$) and uniform planar slope continuity.

Outward provisional fluxes scale uniformly per donor cell by `min(1, availableVolume / demandedVolume)` before continuity and sediment transport read any face, making donor volume limiting completely race-free. Sub-`2 m` cells (`W0..W2`) couple directly to their enclosing `2 m` parent's soil column; each `W3..W5` supercell (`4–16 m`) integrates exact per-`2 m`-parent Green–Ampt uptake across all underlying `2 m` soil columns (`4`, `16`, or `64` parents) and deducts the area-weighted mean infiltration depth.

### Fast variation-based cell sizing

Cell sizing evaluates physical constraints first and flow variation second:

- **Mandatory `W0 (0.5 m)` refinement:** Force `W0` on surveyed `ChannelHypsometry` micro-channels (`relief`), open outlets (`FlagOutletCell`), permanent mobile bed patches (`bedSlot != 0`), banks adjacent to wet mobile-bed patches or deeper channels (`checkBankNeighborXZ`: requiring `maxHNb >= 0.05 m` and `maxHNb > maxHP + 0.02 m` with overbank stage approaching the bank rim, or an adjacent wet `bedSlot != 0` patch), partly wet `2 m` parents when `maxH >= 0.01 m` [D], `Q >= 0.002 m²/s` [D], `hasOutlet`, or `grainMob` (shallow thin films stay at `W1`/`W2`), `Ring-1` dry-wet expansion collars (matching minimum adjacent wet level, capped at `W2` or forced to `W0` for `relief`/`bedSlot`/`outlet`) plus `Ring-2` dry collars around `W0` wet parents, and parents approaching incipient sediment motion (`theta_flow >= 0.60 * 0.0495`, rest-startup slope stress `theta_slope >= 0.75 * 0.0495` for pools `>= 0.01 m`, or positive excess stress, plus cardinal neighbors). Parents carrying rock/obstacle drag (`(terrainFlags(pi) >> 26u) != 0u`) are not forced to `W0`, but cap coarsening at `W2` (`2 m`) to preserve `2 m` boulder drag.
- **Flow-variation sizing elsewhere:** Compute `varScore = max(Q, 0.5 * dH)` [D], where `Q` is peak incident unit discharge (`m²/s`) and `dH` is scale-normalized cardinal depth difference (`2 m * |dH/dx|`). Assign `W0` for `>= 0.02 m²/s` [D], `W1` for `>= 0.002 m²/s` [D], and `W2+` below, with a `0.75×` coarsening deadband [D] to prevent level chatter.
- **Bottom-up supercell merging (`W2 -> W3 -> W4 -> W5`):** Calm wet `W2` (`2 m`) cells free of rock/obstacle drag (`(terrainFlags(pi) >> 26u) == 0u`) merge bottom-up `2×2` through `W3 (4 m)`, `W4 (8 m)`, and `W5 (16 m)` wherever all four children are unpinned, terrain deviation from planar stays `<= 0.15 m` [D], water-depth spread stays `<= 0.25 * meanH` [D], and 2:1 balance holds.

### Common hydraulic time on the adaptive mesh

All active cells take the same hydraulic step $\Delta t$. Pressure predictors read depths at time $n$, then friction, donor limiting, continuity, infiltration, outlet loss, and bedload share that exact interval (keeping linear waves energy-bounded across `W0`/`W1` transitions, verified by the flat-flume stability and disconnected-reach tests in [stream-validation-design.md](stream-validation-design.md)).

## Wave stability and hydraulic time

The face update uses local inertia and resistance followed by continuity ([Bates, Horritt & Fewtrell 2010](https://www.sciencedirect.com/science/article/abs/pii/S0022169410001538); [de Almeida et al. 2012](https://doi.org/10.1029/2011WR011570)). Linearizing about a level lake of depth $H$ on square spacing $d$ gives the 2D stability bound **$2 g H \Delta t^2 < d^2$** (`~3.263 m` limiting depth at `W0` `d = 0.5 m` and `baseDt = 0.0625 s`). The finest active spacing bounds the common step; an unsigned atomic maximum of positive float32 depths drives power-of-two `baseDt` halving behind a GPU barrier (carried through the remaining minute [D], scaling elapsed and total tick counts by $r$ and failing explicitly if unrepresentable). Unpaced work targets `<= 100 ms` per packet [D] under the Windows graphics timeout; live rendering uses shorter paced packets ([watershed-dispatch.md](watershed-dispatch.md)).

## Vector friction at a hydraulic face

Apply Manning and obstacle drag to the predicted discharge vector so flow remains rotationally invariant ([Cozzolino et al. 2021](https://www.iris.unina.it/handle/11588/908126)). For an oriented face with hydraulic depth $H$, predict signed unit-width discharge $F = q + g H \Delta t (\eta_{\text{left}} - \eta_{\text{right}}) / d$ (zero if closed or donor does not overtop the higher bed), interpolate surrounding orthogonal predictors with equal weights at the face midpoint [D] to form vector $\mathbf{F}$, and solve $\mathbf{q} + C |\mathbf{q}| \mathbf{q} = \mathbf{F}$ where $C = g \Delta t n^2 / H^{7/3} + C_{\text{obs}}$:

    q_normal = 2 F_normal / (1 + sqrt(1 + 4 C |F|)).

Only `q_normal` transfers liquid, recovering uniform Manning speed at any bearing.

## Available water and sediment transfer

For a column of width $w$ with outward provisional volume rate $D = \sum (q_{\text{out}} w_f)$, if $D \Delta t > h_{\text{water}} w^2$, scale every outward face discharge uniformly by $h_{\text{water}} w^2 / (D \Delta t)$ ([Bollermann, Noelle & Lukáčová-Medviďová 2010](https://www.igpm.rwth-aachen.de/Download/reports/noelle/2010.BollermannNoelleLukacova.IGPM305.FVEGdry.pdf)). Momentum, continuity, and sediment transport all consume that adjusted flux once per face.

At every wave-limited adaptive hydraulic step `dt_sec` (`<= 0.0625 s`), bedload evaluates grain shear on every routed `W0` (`0.5 m`) cell using:

1. **Hydrostatic face depth (`h_f`):** Each outward face uses the hydrostatic face depth `faceDepthHydro` from the pre-transfer water surface above the higher adjacent bed (identical to the pressure solve), NOT the donor's stored depth, so a shallow donor bordering deeper water cannot suffer spurious $(h_f / h)^{7/3}$ shear amplification.
2. **Cell-lumped scalar Shields excess projected along net outward flow:** Every cell carries its Stage B median grain diameter $d_{50}$ from the default 16-byte (4-word) packed static GPU record (`terrainStride == 4u`, 20-byte `5u` fallback only; [watershed-cache.md](watershed-cache.md)), representing one sediment class [D] with Strickler grain roughness $n_g = d_{50}^{1/6} / 21.1$ bounded by total Manning resistance (assigning the remainder to form drag [D], cf. [HEC-RAS 2D Sediment Manual](https://www.hec.usace.army.mil/software/hec-ras/documentation/HEC-RAS%202D%20Sediment%20Technical%20Reference%20Manual-v6.4.1.pdf)). Each outward face contributes `tractionFace` $= n_g^2 q_f^2 / h_f^{7/3}$; the cell sums outward face contributions and divides by $1.65\,d_{50}$ to obtain one cell-lumped dimensionless Shields parameter $\theta$, storing its positive excess $\max(\theta - 0.0495, 0)$ in `cells[id].geom.w` before continuity updates depths.
3. **Single Wong–Parker capacity projected on `outgoing / length(outgoing)`:** Stress-compacted donor and gather passes ([watershed-dispatch.md](watershed-dispatch.md)) read `cells[id].geom.w` and compute one Wong–Parker (2006) Meyer-Peter and Müller solid capacity $q_s = 3.97 \sqrt{1.65\,g\,d_{50}^3}\,\max(\theta - 0.0495, 0)^{3/2}$ ($\text{m}^2/\text{s}$ of solids), projecting that single capacity along the normalized net outward discharge vector `outgoing / length(outgoing)` across outward internal faces and open outlets [D]. Total outgoing solid volume across all faces is limited together by available mobile solids in the donor's `0.5 m` column, and the Exner update divides net solid volume by `0.25 m²` area and solid fraction `0.65` (porosity `0.35` [D]).

Cells approaching incipient motion ($\theta \ge 0.60 \times 0.0495$), their cardinal neighbors, open outlets, and persistent mobile patches always stay refined at `W0` (`0.5 m`). Exposed geological bedrock is immobile in live bedload. The constant critical Shields threshold extrapolates into shallow low-submergence flow ([Lamb, Dietrich & Venditti 2008](https://doi.org/10.1029/2007JF000831)); draining-slope and advancing-front timestep sensitivity checks live in [stream-validation-design.md](stream-validation-design.md).

### Mobile cover and bedrock

Each `W0` (`0.5 m`) sediment control volume has a hard bedrock floor ([HEC-RAS §3.15](https://www.hec.usace.army.mil/software/hec-ras/documentation/HEC-RAS%202D%20Sediment%20Technical%20Reference%20Manual-v6.4.1.pdf#page=113)): reference cover `H[k]` equals geological parent thickness plus surveyed soil departure (`4×4` directly or `2×2` mean of `8×8`). Each permanent `64 B` mobile bed patch (`BedDelta`) stores sixteen signed changes `dz[k]` (bounded below by `-H[k]`), persisted across dry-down and cache reload. Available solid volume is `0.65 × 0.25 m² × max(0, H[k] + dz[k])`. Balanced FP32 tree reduction (offsets 8, 4, 2, 1) sums `H[k]` and `dz[k]` separately for parent pore capacity so full exhaustion cancels cleanly; any pore water expelled by a thinning mobile layer returns to the surface water store, resetting its Kahan carry.

## Rainfall, thaw, and run-on

Existing standing water is immediately present at interval entry; new unfrozen liquid return, rain, and melt supply rate $R / T$ over accepted groundwater interval $T$, adding $R \Delta t / T$ after each face update before infiltration (`W0`/`W1` sub-cells share the parent rate equally [D]; `W3..W5` supercells average underlying `2 m` parent rates). An initially dry `2 m` column with room for the full supply integrates unponded Green–Ampt without surface-water allocation whenever $W + R \le C$ and $R(F + R) \le K_s T [(F + R) + \psi \theta_e (1 - (W + R)/C)]$; if a neighbor wet front arrives mid-interval, undo the unelapsed share and activate its `W0` collar.

## Conservation at small increments

Each `64 B` active cell maintains a float32 Kahan compensated-summation carry alongside its float32 depth ([Higham 1993](https://doi.org/10.1137/0914050)) across every face update, outlet removal, supply addition, and infiltration step, setting both depth and carry to exact zero only on complete exhaustion (no depth threshold). Soil water and wetting fronts maintain separate remainders in `Loss`.

## Storage and dispatch

### Publication under device memory pressure

For explicit multi-watershed comparisons, the worker reads each overlapping completed host snapshot in a `258 × 258` window [D] aligned with the `256 × 256` clipmap (1-parent snow filter ring), writing pixels only inside each owner's core bounds. Logical addresses map through the `27 × 27` page directory (rectangular test reaches use identity addressing). During active tile list construction (`BuildActiveTileList`), workers read `TileFlagsBuf` read-only with workgroup-shared compaction so workgroup scheduling cannot affect tile discovery.

Two dynamic fields hold vertical input and output on the permanent `2 m` grid. Static and dynamic transfers use bounded byte spans (including beyond the .NET byte-array limit); coherent host memory remains valid GPU execution. Surface-flow Phase 0 increments `ctrl.bedEpoch` once per tick, `bedStamps[p]` tracks `(donorEpoch, gatherEpoch)` deduplication (`BedStampBuf` read-only in bedload), and mobilized `64 B` patches refresh `W0` datum-relative bed elevations before the next hydraulic step. Bed-pool and donor-list capacity overflow latches `overflowFlags` in `GpuAdaptiveControl` (`@168`) and raises an explicit host failure — never clamping or dropping flux.

### Physical storage and capacity

Each mesh bank requires `64 B` per active cell and `4 B` per `2 m` parent for `BufCellDirectory`; permanent `0.5 m` mobile bed patches take `64 B` per mobilized `2 m` parent. On devices supporting [Vulkan sparse buffer residency](https://docs.vulkan.org/spec/latest/chapters/sparsemem.html), reserve virtual address space independently of physical backing for the double-buffered active-cell arrays, `BufBedDonor`, `BufBedGather`, and permanent `64 B` mobile bed patches, synchronizing `vkQueueBindSparse` before use. Count required active cells and bed patches before committing sparse blocks; persistent bed patches never retire on drying. Check principal buffer sizes against device descriptor ranges and [Vulkan heap budget](https://docs.vulkan.org/refpages/latest/refpages/source/VkPhysicalDeviceMemoryBudgetPropertiesEXT.html), leaving `1 GiB` host commit headroom [D] on Windows. Hardware resource exhaustion, device loss, or command errors fail explicitly without publishing partial results; page-seam and cache round-trip tests live in [stream-validation-design.md](stream-validation-design.md).
