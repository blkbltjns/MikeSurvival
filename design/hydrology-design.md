# Surface water and soil moisture

The watershed owns natural storage and discharge. Rain, melt, evapotranspiration, pore-water exchange and face fluxes change that state. `TerrainField.WaterAt` samples it or an active physical disturbance. A missing publication supplies no water. A positive water depth defines inundation. The simulation does not assign watercourse classes.

## 1. Typed hydrologic units

| Type | Physical dimension | Domain guard |
|---|---|---|
| `Meter` | Length, elevation, water depth, channel width, bed carve, chainage | Finite / non-NaN |
| `AreaM2` | Catchment area $A$, wetted basin area $A(h)$ | Finite, $\ge 0$ |
| `VolumeM3` | Closed-basin / pond water volume $V(h)$, step runoff/storage volume | Finite, $\ge 0$ |
| `DischargeM3PerSec` / `SedimentFluxM3PerSec` | Volumetric stream discharge $Q$ and solid sediment flux $Q_s$ ($\text{m}^3/\text{s}$) | Finite, $\ge 0$ (`FromContinuity(W, D, V)`) |
| `SpeedMps` | Cross-section mean current velocity $V$, runoff rate ($\text{m/s}$) | Finite, $\ge 0$ |
| `ChannelSlope` | Bed / energy slope $S$ ($\text{m/m}$, rise over run) | Finite, $\ge 0$ |
| `ManningRoughness` | Manning resistance coefficient $n$ ($\text{s/m}^{1/3}$) | Finite, $> 0$ |
| `FroudeNumber` | Froude number $Fr = V / \sqrt{g D}$ (dimensionless) | Finite, $\ge 0$ (`From(V, D)` with $g = 9.80665\text{ m/s}^2$) |
| `WorldTimeSeconds` | Signed world timestamp relative to `Day 0 00:00` (`LastUpdatedWorldTime`, `-T_geol`, `t_water_year_start`) | Finite signed (`t1 - t0` yields non-negative `WorldSeconds` for `t1 >= t0`) |
| `WorldSeconds` / `WorldHours` / `WorldYears` | Non-negative elapsed durations ($\Delta t$, geologic epoch spans, hydrograph windows) | Finite, $\ge 0$ |
| `DiffusivityM2PerYear` / `ErodibilityPerYear` | Hillslope diffusivity $\kappa$, SPACE/Fastscape erodibilities $K_s, K_r$ | Finite, $\ge 0$ |
| `Fraction` | Flow unit-vector components (`FlowDirX`, `FlowDirZ`), `SoilSaturationFrac`, shoreline `WetnessFrac` | Non-NaN |

## 2. Queries

A point sample compares the simulated water level with the bed at the requested location. Integrating signed normal flux over a connected wetted section gives discharge. Opposing currents subtract. The survey reads a single publication and stops at dry ground or its edge. There is no preferred section when fluid is at rest.

## 3. Continuous 2 m shallow-water routing

At each vertical interval, split precipitation into rain and snow, then split each phase into canopy interception and throughfall. For a stored snow pass fraction encoded by byte p, the intercepted fraction is (255 − p) / 255 for snow and half that for rain [D]. Calculate intercepted mass directly from the integer complement. Subtract that same amount from each phase to obtain throughfall. A completely open column intercepts exactly zero under any storm. Water in excess of canopy capacity returns to the ground before evaporation.

Initialization uses a drained surface [D]. From 1 October until the last six hours of weather, the vertical balance advances in six-hour intervals, or twelve hours on days 320–365 and 1–60. The last interval ends exactly at the transition to minute routing. Each interval samples weather at its midpoint. Snow, soil moisture and canopy storage carry over. After Darcy exchange, infiltration and evapotranspiration, residual surface water enters the cumulative loss field at the source cell. The model sets surface depth and momentum to zero and omits surface ice growth in this phase. This accounts for the removed water but gives neither its path nor an outlet hydrograph. Initial river and lake storage and the timing of winter discharge remain unconstrained.

The optional climate summary counts each interval once when standing depth exceeds 15 mm [D] at entry or after infiltration immediately before surface drainage. This includes any initial pond. Lateral discharge accumulated during a drained interval is a volume passing through the column, so it cannot by itself establish a standing depth. The result is the fraction of sampled intervals showing standing water, not a continuous inundation duration.

For each vertical interval the GPU advances [groundwater](groundwater.md) together across the watershed, then updates weather and infiltration. During drained initialization, all `Fused_ClipCN` substeps for an interval execute in a single batched compute list with no per-packet clock readbacks, reading only the 4-byte non-negativity guard before weather updates (falling back to packeted explicit trials only if tripped). During live routing (and any explicit fallback), each trial reads the same prior state at every cell, work packets contain at most four trials during live routing and at most 32 during an explicit fallback, targeting at most 128 million parent-trials per packet [D] while always allowing one whole-watershed trial, and only a 32-byte clock is read between packets. A final vertical submission completes the weather interval before the following interval. The limits on work in flight do not affect the integration steps or physical area.

### Cumulative loss accounting

Loss is a water-equivalent depth per parent. It includes atmospheric removal, drained seasonal surplus and water that crosses the last in-core exit face. A low point can collect much more than its local precipitation during initialization. Summing outlet flux separately over one routed minute preserves small substep contributions even after a large winter release. Each outlet parent adds its integrated volume divided by parent area once, after its final hydraulic step. The sediment export ledger remains separate.

After each vertical interval and outlet integration, carry the rounding remainder from adding the interval loss to the FP32 cumulative depth. The residual lies within half of one representable spacing at the new total. Store it as a signed 16-bit integer scaled by that spacing divided by 65,534 [D]. Decode at the current magnitude before adding the next increment and re-encode at the resulting magnitude. The GPU packs two residuals into a word following the transient precipitation supply. Reset clears both the total and carry. [Saved and evicted states](watershed-cache.md) retain both. The total is the rounded public value. Loss accounting never adds to, subtracts from or redirects the simulated water.

The final six hours [D] (360 canonical whole minutes) of initialization, or the entire available history when shorter, run live coupled surface routing across the domain. Because Stage 1 integrates winter snowpack, soil moisture, and groundwater with a drained surface (`surf_h = 0`), Stage 2's six-hour [D] routing window refills dry channels and closed depressions, establishes baseflow and melt hydrographs, and settles creeks before play starts so the world is continuous at spawn rather than filling from dry beds.

1. **Watershed GPU** steps each [L7 drainage footprint](watershed-footprint.md) on the canonical minute. The last in-core outlet includes all surveyed upstream land, including paths that leave and return to that core. For each accepted [groundwater interval](groundwater.md), the vertical pass integrates canopy, precipitation, melt, sublimation, soil-water exchange, evapotranspiration and surface ice using only that elapsed duration. Each interval uses the same minute forcing. The surface clock distributes the new liquid across hydraulic steps over that interval. Existing ponds start at their stored depth after any freezing. Sparse 16 × 16 parent tiles route surface water on the wet mesh.
2. **Shared faces.** Live GPU routing transfers volume and momentum through the wetted area between adjacent cells in the same grid. The head gradient and existing face momentum drive the flow. Earthworks, solid obstacles and applied water change the inputs to these same equations. The game supplies one surveyed open face per separately loaded footprint. The solver supports [multiple physical exits](live-watershed.md#physical-exit-faces) on a single grid. Publishing a neighboring footprint neither joins the grids nor changes their exterior conditions.

## 4. Geological routing and live water

Stage B returns solid terrain, mobile soil, rocks, and the effective discharges used for long-term erosion and sediment transport. Every donor splits its effective runoff over downhill links on the depression-filled profile. Weights are slope raised to 1.5 times relative face length [D]. This geological throughput has no water level, wetted footprint or stream class.

Only the watershed supplies natural surface water. Water level, discharge, velocity and bank saturation come from the simulated state, including during startup. Without a published state there is no water observation. The initial hydrograph is obtained by running the watershed. Collision, audio, vegetation and gameplay use the same state. Local physical changes start from that state. Static rock and soil sampling does not depend on water queries.

## Hillslope water and small tributaries

The watershed treats wet ground as a state of the terrain. A watercourse name, mapped centerline or discharge class never authorizes live flow. Infiltration fills available pore space. Water can reach a downslope cell underground and emerge on exposed ground where the donor head exceeds the receiving surface. Additional supply on saturated soil and rainfall exceeding infiltration capacity contribute to overland flow. Saturation by itself supplies no new mass. Flow follows hydraulic head, including ponded pressure. See the [USGS description of gaining and losing reaches](https://www.usgs.gov/water-science-school/science/rivers-contain-groundwater). The shallow soil column represents a perched supply [D]. It does not resolve deep fractured-rock aquifers.

A terrain query reads hydraulic stage, velocity, saturation and natural bed change together from one published watershed state. Dry terrain and small flows use the same sampling path as larger rivers.

### Wet cells and moving fronts

The watershed stores land, snow and pore water on a 2 m grid. Each cell with surface liquid has a 4 × 4 mesh of 0.5 m finite volumes. Each child stores liquid depth and two signed face discharges. A parent surface depth is the area average, never an additional water store. Soil saturation and surface ice alone do not maintain a liquid mesh.

Before calculating flux, allocate receiving volumes for dry cells touching wet cells and for the current liquid supply. Initial water fills the low points of the resolved bed to a common stage. Additional vertical water lands across the footprint, while losses remove available liquid proportionally [D]. A dry neighbor starts with sixteen empty volumes. Each face has a single owner. A barrier separates preparation, the face momentum solve and the paired volume update. Both sides use the same 0.5 m face flux, including across 2 m boundaries. Dry receiving space is temporary and returns to the free list after routing. A liquid mesh stores no extra volume in the parent. Paging and cache snapshots preserve the individual depths and discharges.

A resolved bed uses the mean solid elevation in each 0.5 m square. An unresolved parent uses the minmod-limited slopes of its neighbors to reconstruct the ground on both axes [D]. A newly activated liquid mesh fills the lowest elevations to a common stage. An imposed fill level integrates the positive depth over those same sixteen displaced bed elevations, including after dry-down or reload. Each 0.5 m column has its own signed displacement. Bates inertia and [implicit vector Manning drag](live-watershed.md#vector-friction-at-a-hydraulic-face) use hydrostatic reconstruction against the higher bed. When outgoing demand exceeds the water in a column, its outgoing faces share the available volume in proportion to their demands. The [hydraulic clock](live-watershed.md) halves its nominal 0.0625 s interval as required by the two-dimensional pressure-wave limit. The final in-core outlet integrates only its wet edge volumes. Green-Ampt infiltration draws on the common column of soil. Compensated summation within each hydraulic minute retains small transfers in the liquid depth, soil and cumulative infiltration ledger. Each child contributes only its locally available liquid up to the infiltration capacity per unit area. A 2 m mean summarizes the fine solid balance for soil-water capacity.

## Surface storage and external work

All 2 m cells have identical surface state. Dry ground, lake beds, slopes, excavations, and spring outlets store the same snow, canopy, infiltrated water, cumulative infiltration, liquid depth, two signed discharges, losses, ice thickness and mobile bed change. Geology supplies the initial shape of the solid boundary. An unresolved relief profile has zero stored deviation from the reconstructed bed. The 0.25 m display grid samples this state and never advances it. An external change in solid volume alters the elevation by volume divided by area. Excavation removes available regolith before cutting rock. A rigid obstacle displaces liquid without adding soil. A liquid input changes the existing liquid volume. Apply explicit edits in order to all live child depths before publication. A withdrawal removes the same fraction of water in each child, while an area-integrated addition supplies its mean depth across the footprint [D]. These changes wake the affected tile regardless of the observer.

For a surveyed parent, apply signed excavation or fill depth `e` to each [reference cover](live-watershed.md#mobile-cover-and-bedrock) as `H[k] = max(−dz[k], H[k] + e)`. This preserves natural displacement and removes rock only after the local mobile stock is exhausted. A reference can be negative where a player removes a natural deposit. The sum of reference and displacement stays nonnegative. Recompute the parent mean for both resident and paged edits. An obstacle changes elevation alone.

At each weather step the Stefan heat balance transfers mass between ice and liquid. A surface heat transfer coefficient of 10 W/(m² K) [D], ice conductivity 2.2 W/(m K) and insulating snow conductivity 0.3 W/(m K) at 300 kg/m³ [D] give thermal resistance in series. Atmospheric cooling competes with dissipated Manning friction power [D]. For thaw use a Bilello degree-day factor of 0.010 m/(K day) [D] and absorbed sunlight with snow and ice albedos of 0.78 and 0.30 [D]. Use 917 kg/m³ for ice, 1000 kg/m³ for liquid and 334 kJ/kg latent heat. Phase exchange cannot spend more ice or liquid than the column holds. Only liquid participates in face flux, infiltration and sediment transport. Seasonal soil and snow initialization excludes surface storage.

## Live bed ownership

The watershed publishes the bulk displacement of the natural bed relative to its geological reference. The terrain sampler adds it once to that reference before computing liquid depth, gradients and collision. Player earthworks and local edits have a separate displacement ledger. The terrain renderer invalidates meshes when a changed bed reaches their interpolation stencil. An unloaded mesh never controls the erosion calculation.

## Primary sources

- Audusse, E., Bouchut, F., Bristeau, M.-O., Klein, R., & Perthame, B. (2004). A fast and stable well-balanced scheme with hydrostatic reconstruction for shallow water flows. *SIAM Journal on Scientific Computing*, 25(6), 2050–2065.
- Bates, P. D., Horritt, M. S., & Fewtrell, T. J. (2010). A simple inertial formulation of the shallow water equations for efficient two-dimensional flood inundation modelling. *Journal of Hydrology*, 387(1–2), 33–45.
- Caine, N. (1996). Streamflow patterns in the alpine environment of North Boulder Creek, Colorado Front Range. *Zeitschrift für Geomorphologie*, Supplementband 104, 27–42.
- Chow, V. T. (1959). *Open-Channel Hydraulics*. McGraw-Hill.
- Heimsath, A. M., Dietrich, W. E., Nishiizumi, K., & Finkel, R. C. (1997). The soil production function and landscape equilibrium. *Nature*, 388, 358–361.
- Hey, R. D., & Thorne, C. R. (1986). Stable channels with mobile gravel beds. *Journal of Hydraulic Engineering*, 112(8), 671–689.
- Hooke, R. L. (1991). Positive feedbacks associated with erosion of glacial cirques and overdeepenings. *Geological Society of America Bulletin*, 103(8), 1104–1108.
- Jarrett, R. D. (1984). Hydraulics of high-gradient streams. *Journal of Hydraulic Engineering*, 110(11), 1519–1539.
- Leopold, L. B., & Maddock, T. (1953). *The Hydraulic Geometry of Stream Channels and Some Physiographic Implications* (USGS Professional Paper 252). U.S. Geological Survey.
- Matsuoka, N. (2001). Microgelivation versus macrogelivation: Towards bridging the gap between laboratory and field frost weathering. *Permafrost and Periglacial Processes*, 12(3), 299–313.
- Montgomery, D. R., & Dietrich, W. E. (1988). Where do channels begin? *Nature*, 336, 232–234.
- Montgomery, D. R., & Dietrich, W. E. (1992). Channel initiation and the problem of landscape scale. *Science*, 255(5046), 826–830.
- Rickenmann, D., & Recking, A. (2011). Evaluation of flow resistance in gravel-bed rivers through a large field data set. *Water Resources Research*, 47, W07538.
- Roering, J. J., Kirchner, J. W., & Dietrich, W. E. (1999). Evidence for nonlinear, diffusive sediment transport on hillslopes and implications for landscape morphology. *Water Resources Research*, 35(3), 853–870.
- Shobe, C. M., Tucker, G. E., & Barnhart, K. R. (2017). The SPACE 1.0 model: a Landlab component for 2-D calculation of sediment transport, bedrock erosion, and landscape evolution. *Geoscientific Model Development*, 10(12), 4577–4604.
- Wolman, M. G., & Miller, J. P. (1960). Magnitude and frequency of forces in geomorphic processes. *Journal of Geology*, 68(1), 54–74.
