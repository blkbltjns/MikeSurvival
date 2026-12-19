# Surface water and soil moisture

The watershed owns natural storage and discharge. Rain, snowmelt, evapotranspiration (ET), pore-water exchange, and face fluxes change that state. `TerrainField.WaterAt` samples it or an active physical disturbance. A missing publication supplies no water; a positive water depth defines inundation. The simulation does not assign watercourse classes.

## 1. Typed hydrologic units

| Type | Physical dimension | Domain guard |
|---|---|---|
| `Meter` | Length, elevation, water depth, channel width, bed carve, stream distance (chainage) | Non-NaN (`Create`) / Finite (`Meters`) |
| `AreaM2` | Catchment area $A$, wetted basin area $A(h)$ | Finite, $\ge 0$ |
| `VolumeM3` | Closed-basin / pond water volume $V(h)$, step runoff/storage volume | Finite, $\ge 0$ |
| `DischargeM3PerSec` | Volumetric stream discharge $Q$ ($\text{m}^3/\text{s}$) | Finite, $\ge 0$ (`FromContinuity(W, D, V)`) |
| `UnitDischargeM2PerSec` | Unit-width discharge $q$ ($\text{m}^2/\text{s}$) | Finite signed |
| `SpeedMps` | Current velocity components (`VelXMps`, `VelZMps`), runoff rate ($\text{m/s}$) | Finite signed |
| `AccelerationMps2` / `SpecificWeightNPerM3` | Gravity ($9.80665\text{ m/s}^2$) and fluid specific weight ($\text{N/m}^3$) | Finite signed / Finite, $\ge 0$ |
| `ChannelSlope` | Bed / energy slope $S$ ($\text{m/m}$, rise over run) | Finite, $\ge 0$ |
| `ManningRoughness` | Manning resistance coefficient $n$ ($\text{s/m}^{1/3}$) | Finite, $> 0$ |
| `FroudeNumber` | Froude number $Fr = V / \sqrt{g D}$ (dimensionless) | Finite, $\ge 0$ (`From(V, D)`) |
| `WorldTimeSeconds` | Signed world timestamp relative to `Day 0 00:00` (`LastUpdatedWorldTimeSeconds`, `-T_geol`, `t_water_year_start`) | Finite signed (`t1 - t0` yields non-negative `WorldSeconds` for `t1 >= t0`) |
| `WorldSeconds` / `WorldHours` / `WorldYears` | Non-negative elapsed durations ($\Delta t$, epoch spans, hydrograph windows) | Non-NaN, $\ge 0$ (`WorldSeconds` allows `PositiveInfinity`) |
| `DiffusivityM2PerYear` / `ErodibilityPerYear` | Hillslope diffusivity, Stream Power with Alluvium Conservation and Entrainment (SPACE) erodibilities $K_s, K_r$ | Finite, $\ge 0$ |
| `Fraction` | Flow unit-vector components (`FlowDirX`, `FlowDirZ`), `SoilSaturationFrac`, shoreline `WetnessFrac` | Non-NaN |

## 2. Queries

A point sample compares the simulated water level with the bed at the requested location. Integrating signed normal flux over a connected wetted section gives discharge; opposing currents subtract. The survey reads a single publication and stops at dry ground or its edge. There is no preferred section when fluid is at rest.

## 3. Continuous 2 m shallow-water routing

At each vertical interval, split precipitation into rain and snow, then split each phase into canopy interception and throughfall. For a stored snow pass fraction encoded by byte $p$, the intercepted fraction is $(255 - p) / 255$ for snow and half that for rain [D]. Calculate intercepted mass directly from the integer complement and subtract that same amount from each phase for throughfall so an open column intercepts exactly zero under any storm. Water exceeding canopy capacity returns to the ground before evaporation.

Seasonal initialization uses a drained surface from 1 October until the final six hours before target time (`6 h` intervals, or `12 h` on days `320–365` and `1–60`, sampling weather at midpoint), followed by six hours (`360` whole minutes) of live coupled surface routing to refill channels and depressions ([watershed-streaming-design.md](watershed-streaming-design.md) §3). During drained intervals, residual surface water enters the cumulative loss field at the source cell, and surface depth, momentum, and surface ice growth stay zero.

The optional climate summary counts each interval once when standing depth exceeds `15 mm` [D] at entry or after infiltration immediately before surface drainage (including any initial pond). The result is the unweighted fraction of sampled intervals showing standing water (`StandingWaterFrac`), not continuous inundation duration.

For each vertical interval the GPU advances [groundwater](groundwater.md) across the watershed, then updates weather and infiltration. During drained initialization, all clipped Crank–Nicolson (`Fused_ClipCN`) substeps for an interval execute in a single batched compute list with no per-packet clock readbacks, reading only the 4-byte non-negativity guard before weather updates (falling back to packeted explicit trials only if tripped). In explicit mode, live routing submits `1` trial per packet, while explicit seasonal drained fallbacks submit up to `32` trials per packet capped by `128 million` parent-trials per packet [D] (always allowing at least one whole-watershed trial), reading only a 32-byte clock between packets. Work-in-flight packet caps never alter integration steps or physical area.

### Cumulative loss accounting

Loss is a water-equivalent depth per parent covering atmospheric removal, drained seasonal surplus, and water crossing the last in-core outlet face. Summing outlet flux separately over one routed minute preserves small substep contributions even after a large winter release; each outlet parent adds its integrated volume divided by parent area once after its final hydraulic step.

After each vertical interval and outlet integration, carry the rounding remainder from adding the interval loss to the FP32 cumulative depth as a signed 16-bit integer scaled by the spacing at the new total divided by `65,534` [D], packed two residuals per word following transient precipitation supply. Reset clears both total and carry; [saved and evicted states](watershed-cache.md) retain both.

On live routed minutes, each accepted [groundwater interval](groundwater.md) (up to `15 s`) runs vertical canopy, precipitation, melt, sublimation, infiltration, ET, and surface ice updates, then distributes new liquid across the adaptive surface-water substeps over that interval. Adjacent cells in the same grid exchange volume and momentum across shared faces; [multiple physical exit faces](live-watershed.md#physical-exit-faces) are supported on a single grid.

## 4. Geological routing and live water

Stage B returns solid terrain, mobile soil, rocks, and geological discharge routed across downhill links on the depression-filled profile using Manning conveyance weights proportional to `slope^0.5` times inverse lattice distance ([stage-b-rivers.md](stage-b-rivers.md)). Geological throughput carries no water level, wetted footprint, or stream class.

Only the watershed supplies natural surface water. Water level, discharge, velocity, and bank saturation come from the simulated state (including during startup); without a published state there is no water observation.

## Hillslope water and small tributaries

The watershed treats wet ground as a state of the terrain without watercourse names or mapped centerlines. Infiltration fills available pore space; subsurface water moves downslope and emerges on exposed ground where donor head exceeds the receiving surface ([USGS gaining and losing reaches](https://www.usgs.gov/water-science-school/science/rivers-contain-groundwater)). The shallow soil column represents a perched supply [D] without deep fractured-rock aquifers.

### Adaptive wet cells and moving fronts

The watershed stores land, snow, and pore water on the permanent `2 m` grid and layers overland surface water on the **six-level adaptive surface-water grid (`W0 = 0.5 m` through `W5 = 16 m`)** stored in double-buffered compact `64 B` active-cell arrays indexed by the `4 B` per-parent directory (`BufCellDirectory`; see [live-watershed.md](live-watershed.md) for spatial 2:1 balance, dry expansion collars, hydrostatic reconstruction, implicit vector Manning drag, donor-volume limiting, exact per-`2 m`-parent Green–Ampt infiltration, Kahan carry, and wave-limited timestepping). Soil saturation and surface ice alone never retain active liquid cells.

## Surface storage and external work

All `2 m` cells share identical surface state (snow, canopy, soil water, cumulative infiltration, liquid depth, discharges, losses, ice thickness, and mobile bed change). The `0.25 m` display grid samples this state and never advances it. External solid edits alter elevation by volume divided by area, removing regolith before cutting bedrock; rigid obstacles displace liquid without adding soil; explicit liquid inputs apply in order to active child depths before publication (withdrawals scale proportionally, additions spread across footprint [D]). For surveyed parents, signed excavation/fill `e` updates each [reference cover](live-watershed.md#mobile-cover-and-bedrock) as `H[k] = max(-dz[k], H[k] + e)` so natural displacement stays preserved and `H[k] + dz[k] >= 0`.

At each weather step, the Stefan heat balance transfers mass between ice and liquid: surface heat transfer coefficient `10 W/(m² K)` [D], ice conductivity `2.2 W/(m K)`, and insulating snow conductivity `0.3 W/(m K)` at `UnifiedWatershedConstants.SnowDensityKgPerM3 = 310 kg/m³` [D] give thermal resistance in series. Atmospheric cooling competes with dissipated Manning friction power (using `VertParamsBuf` `ManningN = 0.045` and `GravityMps2`, guarded against thin-film blow-up [D]). Thaw uses a Bilello degree-day factor `0.010 m/(K day)` [D] and absorbed sunlight (snow albedo `0.78`, ice albedo `0.30` [D]), with `917 kg/m³` ice, `1000 kg/m³` water, and `334 kJ/kg` latent heat. Only liquid participates in face flux, infiltration, and sediment transport.

## Live bed ownership

The watershed publishes bulk natural bed displacement relative to its geological reference. The terrain sampler adds it once before computing liquid depth, gradients, and collision; player earthworks keep a separate displacement ledger. The terrain renderer invalidates meshes when a changed bed reaches their interpolation stencil.

## Primary sources

- Audusse, E., Bouchut, F., Bristeau, M.-O., Klein, R., & Perthame, B. (2004). A fast and stable well-balanced scheme with hydrostatic reconstruction for shallow water flows. *SIAM Journal on Scientific Computing*, 25(6), 2050–2065.
- Bates, P. D., Horritt, M. S., & Fewtrell, T. J. (2010). A simple inertial formulation of the shallow water equations for efficient two-dimensional flood inundation modelling. *Journal of Hydrology*, 387(1–2), 33–45.
- Bilello, M. A. (1980). *Maximum Thickness and Subsequent Decay of Lake, River and Fast Sea Ice in Canada and Alaska* (CRREL Report 80-6). U.S. Army Cold Regions Research and Engineering Laboratory.
- Shobe, C. M., Tucker, G. E., & Barnhart, K. R. (2017). The SPACE 1.0 model: a Landlab component for 2-D calculation of sediment transport, bedrock erosion, and landscape evolution. *Geoscientific Model Development*, 10(12), 4577–4604.
