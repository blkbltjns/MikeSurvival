# Hydrology — Design

`HydrologyField` couples geology-first surface drainage, dynamic alpine basin lakes and ponds, 1D flood-wave channel routing, and open-channel mountain hydraulics directly to `TerrainField` and the **Unified Multi-Rate Watershed History Engine (`AdvanceUpstreamWatershedTo`, `watershed-streaming-design.md`)**. It lives in `MikeSurvival.Model` on the `netstandard2.1` surface under the strict `MikeSurvival.Units` contract gate: every physical quantity it computes, stores, or returns is a typed `[Unit]` struct with zero bare `double`/`float` declarations and zero `.ToDisplayDouble()` calls inside model physics.

## 1. Typed hydrologic units

| Type | Physical dimension | Domain guard |
|---|---|---|
| `Meter` | Length, elevation, water depth, channel width, bed carve, chainage | Finite / non-NaN |
| `AreaM2` | Catchment area $A$, wetted basin area $A(h)$, slope-area index $A S^2$ | Finite, $\ge 0$ |
| `VolumeM3` | Closed-basin / pond water volume $V(h)$, step runoff/storage volume | Finite, $\ge 0$ |
| `DischargeM3PerSec` / `SedimentFluxM3PerSec` | Volumetric stream discharge $Q$ and solid sediment flux $Q_s$ ($\text{m}^3/\text{s}$) | Finite, $\ge 0$ (`FromContinuity(W, D, V)`) |
| `SpeedMps` | Cross-section mean current velocity $V$, flood-wave celerity $c_k$, runoff rate ($\text{m/s}$) | Finite, $\ge 0$ |
| `ChannelSlope` | Bed / energy slope $S$ ($\text{m/m}$, rise over run) | Finite, $\ge 0$ |
| `ManningRoughness` | Manning resistance coefficient $n$ ($\text{s/m}^{1/3}$) | Finite, $> 0$ |
| `FroudeNumber` | Froude number $Fr = V / \sqrt{g D}$ (dimensionless) | Finite, $\ge 0$ (`From(V, D)` with $g = 9.80665\text{ m/s}^2$) |
| `WorldTimeSeconds` | Signed world timestamp relative to `Day 0 00:00` (`LastUpdatedWorldTime`, `-T_geol`, `t_water_year_start`) | Finite signed (`t1 - t0` yields non-negative `WorldSeconds` for `t1 >= t0`) |
| `WorldSeconds` / `WorldHours` / `WorldYears` | Non-negative elapsed durations ($\Delta t$, hydrograph lag $K$, geologic epoch spans) | Finite, $\ge 0$ |
| `DiffusivityM2PerYear` / `ErodibilityPerYear` | Hillslope diffusivity $\kappa$, SPACE/Fastscape erodibilities $K_s, K_r$ | Finite, $\ge 0$ |
| `Fraction` | Flow unit-vector components (`FlowDirX`, `FlowDirZ`), `SoilSaturationFrac`, shoreline `WetnessFrac`, weighting $X$ | Non-NaN |

## 2. Depression hierarchy and dynamic stage–storage–spill curve $V(h)$

`MacroWatershedGrid` (`1,024 m` macro-cells centered on `[-512, +512)` / `64 m` unified sub-cells, nesting `3 × 3` inside `3,072 m` `Meso`/`Hydrology` tiles) is the single authoritative owner of regional drainage topology and live dynamic basin stage $h(t)$ across unbounded terrain (`watershed-streaming-design.md` §1). `HydrologyField` refines local basin rim verification and serves chunk/point queries on centered world-aligned macro-tiles ($128 \times 128$ core cells at $\Delta x = 24\text{ m}$, spanning $3{,}072\text{ m} \times 3{,}072\text{ m}$ centered on `[-1536, +1536)` with a `32`-cell / `768 m` overlap apron, cached via thread-safe `Lazy<HydrologyTile>` with `ExecutionAndPublication`). Raw elevations quantize to integer micrometres so D8 steepest-descent slopes compare via exact 64-bit cross-products with canonical global `(worldGz, worldGx)` tie-breaking:

1. **Exact depression hierarchy:** An ascending Union-Find sweep over lattice cells builds the full nested depression tree, exact spill saddle elevations $h_{\text{sill}}$, and $O(N)$ subtree cell counts with no basin-radius, depth, or breach-climb caps (Barnes, Callaghan & Wickert 2020).
2. **Hypsometric stage–storage–spill curve $V(h)$:** Every natural tarn, alpine lake, closed basin, and player-modified depression (dug pond, breached rim, or log/boulder dam) integrates its exact discrete volume $V(h)$ and wetted surface area $A(h)$ up to its spill sill $h_{\text{sill}}$. Across both hydrological catch-up ($1\text{ hr} < \Delta t \le 1\text{ yr}$) and live gameplay ($\Delta t \le 1\text{ hr}$), basin volume evolves continuously by mass conservation (Barnes, Callaghan & Wickert 2021; Winter 1999):
   $$\frac{dV}{dt} = Q_{\text{in}}(t) + P_{\text{direct}}(t)\,A(h) + Q_{\text{gw}}(t) - E_0(t)\,A(h) - S_{\text{bed}}(h)\,A(h) - Q_{\text{spill}}(h)$$
   - **Inflows:** Upstream channel discharge and snowmelt/storm runoff $Q_{\text{in}}(t)$, direct rain/melted snowfall over open water $P_{\text{direct}}(t)\,A(h)$, and Dupuit–Forchheimer Darcy groundwater seepage $Q_{\text{gw}}(t)$ (`watershed-carving-design.md` §2).
   - **Open-water sinks:** Penman (1948) / Shuttleworth (1993) / Farnsworth et al. (1982) open-water evaporation $E_0(t)$ (sealed under ice cover $> 0.005\text{ m}$ `[D]`) plus Rosenberry et al. (2015) lakebed downward seepage $S_{\text{bed}}(h)$ (`0.006 m/d` median, tapered gently across shallow margins; `watershed-carving-design.md` §3).
   - **Spill, implicit stage solve, and merge:** Whenever $h > h_{\text{sill}}$, excess head spills across the sill as broad-crested weir outflow $Q_{\text{spill}}(h) = C_w \, L_{\text{sill}} \, \sqrt{g}\,(h - h_{\text{sill}})^{3/2}$ ($C_w \approx 0.54$, Chow 1959; plus orifice seepage $Q_{\text{gap}}(h)$ through rough-gap player log dams) and merges with sibling depressions whenever a parent saddle is inundated; basins whose inflows remain below full-rim losses settle at their dynamic seepage-evaporation equilibrium stage. To prevent explicit weir overshoot across hourly or daily steps, each step solves the strictly monotone implicit mass balance $F(h) = V(h) + (E_0 + S_{\text{bed}}(h))\,A(h)\,\Delta t + (Q_{\text{spill}}(h) + Q_{\text{gap}}(h))\,\Delta t - V_{\text{avail}} = 0$ via analytical-derivative Newton iteration (converging in `3–4` iterations to `< 1e-12` relative conservation error).
   - **Seasonal geologic equilibrium baseline:** For geological-epoch carving ($\Delta t > 1\text{ yr}$), mean seasonal snowmelt runoff aligns with Caine (1996) Green Lakes Valley measurements — $450\text{ L/s per km}^2$ ($\approx 38.9\text{ mm/d}$) in lower subalpine valleys ramping smoothly across true 1:1 elevation (`3,020–3,600 m` ASL) to $1{,}040\text{ L/s per km}^2$ ($\approx 90\text{ mm/d}$) in high-alpine snowmelt catchments — with bankfull morphogenic discharge scaled by $1.85\times$ `[D]` (Wolman & Miller 1960).
3. **Continuous rim verification and sub-grid couloir routing:** Because coarse grid vertices can straddle narrower continuous saddles, every candidate basin verifies its outer dry-to-dry perimeter edges at $4\text{–}6\text{ m}$ spacing ($1/4, 1/2, 3/4$ refined at $1/6, 1/3, 2/3, 5/6$ near threshold) with a $0.18\text{ m}$ containment margin `[D]`. Basins in alpine/upper-subalpine cirques (`> 3,250 m` ASL `[D]`) or smaller than `12` cells classify as `WaterKind.Tarn`; larger lower-valley basins classify as `WaterKind.Lake`. When a sub-grid rim notch lies below surrounding lattice vertices, a `6 m` branch-and-bound lowest-barrier min-max search traces the continuous couloir floor to the receiving downhill cell; isolated dry pits exit via a strictly acyclic binary-heap lowest-barrier search.

## 3. Storage-consistent 1D Muskingum–Cunge flood-wave routing ($Q(\text{reach}, t)$)

Across hydrological catch-up ($1\text{ hr} < \Delta t \le 1\text{ yr}$) and live gameplay ($\Delta t \le 1\text{ hr}$), time-varying snowmelt pulses, summer convective monsoon bursts, lake spillway releases, and upstream macro-cell outflow hydrographs $Q_{\text{out}}(t)$ (`watershed-streaming-design.md` §4) propagate down aggregated macro-cell channel reaches via the **storage-consistent Muskingum–Cunge** diffusive-wave formulation (Cunge 1969; Ponce & Yevjevich 1978; Todini 2007). Carrying explicit channel storage $V_c$ (`VolumeM3`) per reach eliminates the `1–5%` mass leak of classic variable-$K$ `C_0..C_3` routing across rising/falling flood limbs and daily$\leftrightarrow$hourly transitions, conserving water volume to machine precision (`~1e-15`):

- **Hydraulic parameters:** For a reach of length $\Delta x$, bed slope $S_0$, top width $B$, mean velocity $V$, kinematic wave celerity $c_k = \frac{5}{3} V$ (Chow 1959), and reach travel time $K = \Delta x / c_k$, the physical wedge-storage weighting factor enforces positivity ($C_0 \ge 0$):
  $$X = \mathrm{clamp}\!\left(\frac{1}{2}\left(1 - \frac{Q_{\text{ref}}}{B\,S_0\,c_k\,\Delta x}\right),\ 0,\ \min\!\left(0.5,\ \frac{\Delta t_{\text{sub}}}{2 K}\right)\right)$$
- **Multi-rate Courant stability regimes ($C_0, C_1, C_2 \ge 0$ strictly):**
  - *Storage-consistent diffusive-wave routing ($2 K X \le \Delta t_{\text{sub}} \le 2 K (1 - X)$):* Adaptive sub-stepping updates instantaneous outflow $Q_{\text{out}}^{n+1}$ directly from explicit channel storage $V_c^n$ and step inflow volume $V_{\text{in}} = (Q_{\text{in}} + Q_{\text{lat}})\,\Delta t_{\text{sub}}$ (where $Q_{\text{lat}}$ is reach-integrated volumetric lateral inflow in $\text{m}^3/\text{s}$):
    $$Q_{\text{out}}^{n+1} = \frac{2\,V_c^n + 2\,V_{\text{in}} - \Delta t_{\text{sub}}\,Q_{\text{out}}^n - 2\,K\,X\,I_{\text{tot}}}{2\,K\,(1 - X) + \Delta t_{\text{sub}}}, \qquad V_c^{n+1} = V_c^n + V_{\text{in}} - \frac{Q_{\text{out}}^n + Q_{\text{out}}^{n+1}}{2}\,\Delta t_{\text{sub}}$$
    recording the exact **step-mean discharge** $\bar{Q}_{\text{out}} = V_{\text{out}} / \Delta t$ into boundary exit ring buffers.
  - *Quasi-steady kinematic equilibrium ($\Delta t > 2 K (1 - X)$):* On daily spin-up steps or short steep reaches where $K \ll \Delta t$, channel storage settles to equilibrium $V_{c,\text{eq}} = \min(V_{\text{avail}},\, K\,I_{\text{tot}})$ and releases exact excess volume $V_{\text{out}} = V_{\text{avail}} - V_{c,\text{eq}}$ with zero negative-discharge ringing, while multi-hour and seasonal attenuation is governed by Darcy groundwater storage and closed-basin $V(h)$.
- **Confluence conservation:** At every confluence, incoming reach outflows sum strictly in canonical 8-neighbor order ($Q_{\text{in}} = Q_1 + Q_2 + Q_{\text{local}}$) before entering the outgoing reach.

## 4. Channel initiation and open-channel mountain hydraulics

### Channel initiation and stream order

- **Channel-head initiation:** Channels initiate once the slope-area threshold $A S^2 \ge 1{,}000\text{ m}^2$ (Montgomery & Dietrich 1988, 1992) is met with perennial flow ($Q \ge 0.022\text{ m}^3/\text{s}$) or saturation-zone discharge reaches $Q \ge 0.022\text{ m}^3/\text{s}$, persisting monotonically downstream.
- **Stream order classification:**
  - `WaterKind.Rill`: $Q \ge 0.022\text{ m}^3/\text{s}$
  - `WaterKind.Creek`: $Q \ge 0.10\text{ m}^3/\text{s}$
  - `WaterKind.River`: $Q \ge 0.65\text{ m}^3/\text{s}$

### Closed-form mountain hydraulic geometry

Every active stream segment solves coupled hydraulic geometry, velocity, depth, equivalent Manning roughness, and Froude number directly from instantaneous routed discharge $Q(\text{reach}, t)$ (`DischargeM3PerSec`) and bed slope $S$ (`ChannelSlope`) with zero artificial width, depth, velocity, or roughness caps:

1. **Downstream hydraulic geometry width (Leopold & Maddock 1953; Hey & Thorne 1986):** Vegetated Type III gravel-bed channel width (5–50% riparian trees/shrubs):
   $$W = 2.73\,Q^{0.50}$$
2. **Dimensionless steep-stream velocity (Rickenmann & Recking 2011):** Fitted to 2,890 gravel- and boulder-bed mountain reaches using Colorado Front Range cobble-boulder $D_{84} = 0.14\text{ m}$ (Jarrett 1984, Table 1) and unit discharge $q = Q / W$:
   $$q^{**} = \frac{q}{\sqrt{g\,S\,D_{84}^3}}, \qquad U^{**} = 1.443\,(q^{**})^{0.6}\left(1 + \left(\frac{q^{**}}{43.78}\right)^{0.8214}\right)^{-0.2435}$$
   $$V = U^{**}\sqrt{g\,S\,D_{84}}, \qquad D = \frac{q}{V}$$
   Mass continuity $Q = W D V$ holds identically to machine precision.
3. **Parabolic cross-section, equivalent Manning resistance, and flow regime:** Parabolic centerline depth $H = 1.5\,D$, cross-sectional area $A = W D$, wetted perimeter $P = W + \frac{8 H^2}{3 W}$ (Chow 1959, Table 2-1), hydraulic radius $R_h = A / P$, exact equivalent Manning resistance $n = R_h^{2/3} S^{1/2} / V$, and Froude number:
   $$Fr = \frac{V}{\sqrt{g D}}, \qquad g = 9.80665\text{ m/s}^2$$
   Subcritical pools and glides sit at $Fr < 0.45$, turbulent riffles at $0.45 \le Fr < 0.85$, and aerated supercritical rapids at $Fr \ge 0.85$.

## 5. Three-tier erosion and unified C¹ flow cascade (`Macro` $\to$ `Meso` $\to$ `Local`)

Fine-scale valley morphology and seamless stream polylines emerge from a deterministic 3-tier cascade (`LocalFluvialErosionField`) locked 1:1 to `MacroWatershedGrid` and `HydrologyField` macro-tiles:

1. **Tier 1 (`MacroWatershedGrid`, `64 m` unified sub-cells in centered `1,024 m` macro-cells):** Authoritative owner of regional `1,024 m` macro-cell discovery, depression hierarchy, `10,000`-yr `[D]` Fastscape valley carving (`CarvedBedDeltaMeters`), and all mutable temporal hydrological state (`LastUpdatedWorldTime`, snowpack, first-class persisted `SoilSaturationFrac` + subsurface water table, basin $V(h)$, ice, Muskingum–Cunge $Q_{\text{macro}}(t)$, and boundary exit ring buffers; `watershed-streaming-design.md` §1–§4).
2. **Tier 2 (`MesoDrainageTile`, `16 m`, stateless LRU cache):** Macro-aligned and centered identically on `HydrologyField`'s `3,072 m` macro-tiles (`[-1536, +1536)` core + `768 m` overlap apron = `288 × 288` cells, cached up to `MaxCachedMesoTiles = 24` `[D]` with `CarveRevision` + `3 × 3` carve-signature invalidation). Solves Priority-Flood + D8 drainage, tracks `mesoFilled`, `mesoQ`, `mesoChannel`, and globally anchored downstream chainage `mesoChainDist`, and runs a `12`-step (`2,500 yr` `[D]`) channel-corridor Fastscape valley-guide pass (`mesoValleyDelta <= 0`, `0.000 m` on dry ridges, C¹ `±16 m` cross-faded across `±1,536 m` macro borders) so broad unnotched benches establish one globally continuous valley floor before `2 m` incision.
3. **Tier 3 (`LocalFluvialErosionField`, `2 m` stateless LRU 2-stage lazy DAG over `64 m` cores, `MaxCachedLocalTiles = 8192` `[D]`):**
   - **Stage 1 (`LocalErosionTile`, `64 m` core + `48 m` apron = `80 × 80`):** Tiles more than `32 m` (`gatePad`) away from any `mesoChannel` cell take an exact dry fast path (`zSurf = zPostMacro`, zero carve). Wet tiles start from `zInit = zPostMacro + mesoValleyDelta` (preserving regolith thickness conservation), clamp non-channel outlet boundary cells against `mesoFilled` to prevent apron-wall stream piracy, inject `Meso` inflows onto the lowest `2 m` cell along the shared `16 m` inflow border edge, and evolve full **`10,000 yr` Holocene** `[D]` two-layer SPACE regolith+bedrock erosion plus incision-localized nonlinear Roering (1999) hillslope diffusion (`watershed-carving-design.md` §4), carving bankfull-consistent channels deep enough to convey $Q_{\text{bankfull}}$ cleanly in-bank. Exposes a pure C¹ `±8 m` smoothstep-blended eroded surface `SampleStage1ErodedNodeMeters(ix, iz)`.
   - **Stage 2 (`LocalFlowTile`, `64 m` core + `32 m` apron = `64 × 64`):** Evaluates a single deterministic D8 thalweg and open-channel hydraulics pass directly over the globally unified Stage 1 C¹ eroded surface, projecting Tier 1's live $Q_{\text{macro}}(t)$ and basin stage $\eta_{\text{watershed}}(t)$ top-down proportionally by contributing-area share so $\sum Q_{\text{local},2\text{m}} = Q_{\text{macro}}(t)$:
     - Seeds `isThalweg` strictly from `mesoChannel` boundary inflows and interior `Meso` channel heads (`mesoChannelInCount == 0`), propagating unconditionally downstream along `d8Rec`.
     - Injects cross-apron `Meso` inflows into `qBaseD8` prior to D8 accumulation and propagates any interior headwater deficit $\Delta Q = Q_{\text{meso}} - Q_{\text{local}} > 0$ additively downstream, guaranteeing strict confluence conservation ($Q_{\text{out}} = Q_1 + Q_2 + Q_{\text{local}}$) and smooth downstream widening.
     - Serves **both** public `SampleErodedElevationMeters(x, z)` and `SampleAt(x, z)` using unified thalweg-aligned quad triangulation (`th0011 != th1001 ? th0011 : ShouldFlipQuadDiagonalAD(z00, z10, z01, z11)`, with dry Stage 2 tiles delegating surface lookup to Stage 1), guaranteeing `ElevationAt == WaterAt.bed` identically and zero floating diagonal chords (`fm == 0.000 m`) even on steep cascades.
     - Supplies continuous live water-surface heightfield stages $\eta(x, z, t)$ intersecting the carved terrain bed ($h = \max(0, \eta - z_{\text{bed}})$) across all loaded near and far chunks (with zero painted spline stream ribbons), plus topological centerline `StreamReachSegment` records for audio and riparian placement.

## 6. Strict determinism and invariance guarantees

`HydrologyField` and `LocalFluvialErosionField` uphold the global single-seed determinism contract (`watershed-streaming-design.md` §5):

- **One shared `worldSeed`:** All terrain, geology, weather, watershed, erosion, and dynamic-water states derive strictly from one shared `worldSeed`, with zero unseeded RNG, zero wall-clock time, and zero `Dictionary` iteration order dependence.
- **Discovery-order and thread-order invariance:** Parallel tile builds (`Parallel.For`, `ExecutionAndPublication`) and arbitrary cell-discovery orders yield identical elevations, depression hierarchies, pond levels $h(t)$, and stream discharges $Q(\text{reach}, t)$ at the same `WorldTime`. All Priority-Flood queues, D8 slopes, confluence accumulations (summing incoming edges in fixed canonical 8-neighbor order), and segment deduplication keys break ties strictly by canonical global `(worldX, worldZ)` / `(worldGz, worldGx)` coordinates.
- **Test invariants:** Coupled verification tests assert (1) single-seed bit-reproducibility across fresh instances, (2) upstream-first vs. downstream-first discovery equality for geology, snowpack SWE, pond stage, and $Q(\text{reach}, t)$, (3) single-threaded vs. multi-threaded `Parallel.For` equality across tile borders, (4) exact backward/forward `WorldTime` reversibility, and (5) **river-bank equilibrium & near/far handoff invariance** (`|WSE_2D - WSE_watershed| <= 0.05 m` with zero spurious overbank flooding onto dry valley floor as `DynamicWaterField` wakes blocks at normal/mean summer snowmelt discharge, and continuous surface elevation/shading across the dynamic-to-watershed handoff).

## 7. Queries and shell coupling

- **`TerrainField.WaterAt(x, z)` and soil saturation queries:** `WaterAt` returns a `WaterSample` (`Kind`, `WaterSurfaceMeters`, `WaterDepthMeters`, `ChannelWidthMeters`, `BedCarveMeters`, `CurrentSpeedMps`, `DischargeM3PerSec`, `SlopeFrac`, `FroudeNumber`, `FlowDirX`, `FlowDirZ`, `WetnessFrac`, `IsSubmerged`), reading the live `0.25 m` `DynamicWaterField` inside active blocks (`44 m` radius `[D]`) and the live timestamped `HydrologyField` / `LocalFluvialErosionField` state outside active blocks. Each watershed cell's persisted **`SoilSaturationFrac` / soil moisture depth and subsurface water table** are queryable alongside `WaterAt`, feeding `DynamicWaterField` infiltration/Dunne exfiltration and terrain surface wetness/mud shading. Standing water reports submerged only inside $2 \times 2$ lattice quads whose dry corners sit at or above lake elevation and where $z_{\text{lake}} > z_{\text{bed}}$.
- **Unified water-surface heightfield rendering & reach queries:** Near and far chunks render from one continuous physical water-surface heightfield $\eta(x, z, t)$ intersecting the carved terrain bed ($h = \max(0, \eta - z_{\text{bed}})$) using one unified Forward+ shader (`dynamic-water-design.md` §3). `HydrologyField.CollectStreamSegmentsInBounds(minX, minZ, maxX, maxZ, dest)` streams unique `StreamReachSegment` records for riparian placement and `FindNearestStream(x, z, maxDist)` supplies exact point-to-segment distance-attenuated stream audio, snowbank angle-of-repose tapering, and shoreline checks.

## Primary sources

- Barnes, R., Callaghan, K. L., & Wickert, A. D. (2020). Computing water flow through complex landscapes – Part 2: Finding hierarchies in depressions and morphological segmentations. *Earth Surface Dynamics*, 8, 431–447.
- Barnes, R., Callaghan, K. L., & Wickert, A. D. (2021). Computing water flow through complex landscapes – Part 3: Fill–Spill–Merge: flow routing in depression hierarchies. *Earth Surface Dynamics*, 9, 105–121.
- Burbank, D. W., Leland, J., Fielding, E., Anderson, R. S., Brozovic, N., Reid, M. R., & Duncan, C. (1996). Bedrock incision, rock uplift and threshold hillslopes in the northwestern Himalayas. *Nature*, 379, 505–510.
- Caine, N. (1996). Streamflow patterns in the alpine environment of North Boulder Creek, Colorado Front Range. *Zeitschrift für Geomorphologie*, Supplementband 104, 27–42.
- Carson, M. A. (1977). Angles of repose, angles of shearing resistance and angles of talus slopes. *Earth Surface Processes*, 2(4), 363–380.
- Chow, V. T. (1959). *Open-Channel Hydraulics*. McGraw-Hill.
- Cunge, J. A. (1969). On the subject of a flood propagation computation method (Muskingum method). *Journal of Hydraulic Research*, 7(2), 205–230.
- Farnsworth, R. K., Thompson, E. S., & Peck, E. L. (1982). *Evaporation Atlas for the Contiguous 48 United States*. NOAA Technical Report NWS 33.
- Hey, R. D., & Thorne, C. R. (1986). Stable channels with mobile gravel beds. *Journal of Hydraulic Engineering*, 112(8), 671–689.
- Jarrett, R. D. (1984). Hydraulics of high-gradient streams. *Journal of Hydraulic Engineering*, 110(11), 1519–1539.
- Leopold, L. B., & Maddock, T. (1953). *The Hydraulic Geometry of Stream Channels and Some Physiographic Implications* (USGS Professional Paper 252). U.S. Geological Survey.
- Montgomery, D. R., & Dietrich, W. E. (1988). Where do channels begin? *Nature*, 336, 232–234.
- Montgomery, D. R., & Dietrich, W. E. (1992). Channel initiation and the problem of landscape scale. *Science*, 255(5046), 826–830.
- Penman, H. L. (1948). Natural evaporation from open water, bare soil and grass. *Proceedings of the Royal Society of London A*, 193(1032), 120–145.
- Ponce, V. M., & Yevjevich, V. (1978). Muskingum-Cunge method with variable parameters. *Journal of the Hydraulics Division*, 104(12), 1663–1667.
- Rickenmann, D., & Recking, A. (2011). Evaluation of flow resistance in gravel-bed rivers through a large field data set. *Water Resources Research*, 47, W07538.
- Roering, J. J., Kirchner, J. W., & Dietrich, W. E. (1999). Evidence for nonlinear, diffusive sediment transport on hillslopes and implications for landscape morphology. *Water Resources Research*, 35(3), 853–870.
- Rosenberry, D. O., Lewandowski, J., Meinikmann, K., & Nützmann, G. (2015). Groundwater – the disregarded component in lake water and nutrient budgets. Part 1: effects of groundwater on hydrology. *Hydrological Processes*, 29(13), 2895–2921.
- Shobe, C. M., Tucker, G. E., & Barnhart, K. R. (2017). The SPACE 1.0 model: a Landlab component for 2-D calculation of sediment transport, bedrock erosion, and landscape evolution. *Geoscientific Model Development*, 10(12), 4577–4604.
- Shuttleworth, W. J. (1993). Evaporation. In D. R. Maidment (Ed.), *Handbook of Hydrology* (Ch. 4, pp. 4.1–4.53). McGraw-Hill.
- Todini, E. (2007). A mass conservative and water storage consistent variable parameter Muskingum-Cunge approach. *Hydrology and Earth System Sciences*, 11(5), 1645–1659.
- Winter, T. C. (1999). *Ground Water and Surface Water: A Single Resource*. USGS Circular 1139.
- Wolman, M. G., & Miller, J. P. (1960). Magnitude and frequency of forces in geomorphic processes. *Journal of Geology*, 68(1), 54–74.
