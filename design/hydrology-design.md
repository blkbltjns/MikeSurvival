# Hydrology — Design

`HydrologyField` couples geology-first surface drainage, alpine basin lakes, and open-channel mountain hydraulics directly to `TerrainField`. It lives in `MikeSurvival.Model` on the same netstandard2.1 surface and under the same typed-unit contract gate as the body and world models: every quantity it computes, stores, or returns is a typed unit (`Meter`, `DischargeM3PerSec`, `SpeedMps`, `ChannelSlope`, `ManningRoughness`, `FroudeNumber`, `Fraction`).

## Typed hydrologic units

| Type | Physical dimension | Domain guard |
|---|---|---|
| `Meter` | Length, water elevation, water depth, channel width, bed carve, chainage | Finite / non-NaN |
| `DischargeM3PerSec` | Volumetric stream discharge $Q$ ($\text{m}^3/\text{s}$) | Finite, $\ge 0$ (`FromContinuity(W, D, V)`) |
| `SpeedMps` | Cross-section mean current velocity $V$ ($\text{m/s}$) | Finite, $\ge 0$ |
| `ChannelSlope` | Bed / energy slope $S$ ($\text{m/m}$, rise over run) | Finite, $\ge 0$ |
| `ManningRoughness` | Manning resistance coefficient $n$ ($\text{s/m}^{1/3}$) | Finite, $> 0$ |
| `FroudeNumber` | Froude number $Fr = V / \sqrt{g D}$ (dimensionless) | Finite, $\ge 0$ (`From(V, D)` with $g = 9.80665\text{ m/s}^2$) |
| `Fraction` | Flow unit-vector components (`FlowDirX`, `FlowDirZ`), shoreline `WetnessFrac` | Non-NaN |

## Macro-tile lattice and seam invariance

`TerrainField` is unbounded, so `HydrologyField` solves drainage lazily on world-aligned macro-tiles cached in a thread-safe `Lazy<HydrologyTile>` map (`ExecutionAndPublication` prevents duplicate builds under parallel chunk streaming):

- **Core tile span:** $128 \times 128$ cells at $\Delta x = 24\text{ m}$ ($3{,}072\text{ m} \times 3{,}072\text{ m}$). Design choice sized so a single tile holds full alpine-to-valley sub-basins while solving in $< 100\text{ ms}$.
- **Overlap apron:** $32$ cells ($768\text{ m}$) on every side ($192 \times 192 = 36{,}864$ grid cells total).
- **Bounded local basin and breach radii:** Closed-basin extraction is capped at $R_{\text{basin}} = 11$ cells ($264\text{ m}$) and ascending spill/breach search at $R_{\text{search}} = 13$ cells ($312\text{ m}$). Because $11 + 13 + 2 = 26 < 32$, every core-border basin and pit completes its full search strictly inside the overlap apron, producing identical lakes, rims, and spill outlets across adjacent macro-tile borders ($x = \pm 1{,}536\text{ m}$, $z = \pm 1{,}536\text{ m}$).
- **Seam blending:** Bed carving, point water queries, and exported stream endpoints apply a $C^1$ Hermite blend across a $\pm 12\text{ m}$ strip on macro-tile borders. `CollectStreamSegmentsInBounds` assigns each sub-segment to the single macro-tile containing its midpoint, deduplicates canonical undirected keys across borders, and filters opposite-flow seam overlaps.

## Depression handling: closed basins and least-cost breaching

On each macro-tile lattice, uncarved raw elevations $z_{\text{raw}}$ are converted to integer micrometres so D8 steepest-descent slopes compare via exact 64-bit cross-products with deterministic global cell-key tie-breaking. Strict local minima are processed in ascending elevation order:

1. **Priority-flood spill search:** An ascending min-heap expands outward from each strict minimum (following priority-flood ordering after Barnes, Lehman & Mulla 2014) until it reaches either a lower outlet cell (defining the raw spill elevation $z_{\text{spill}}$) or the $R_{\text{search}} = 13$-cell horizon.
2. **Continuous rim verification:** A $24\text{ m}$ lattice can straddle a narrow saddle lower than the lattice corners, which would leave a perched water sheet overhanging dry ground. Before accepting a basin at level $z_{\text{lake}}$, `HydrologyField` verifies every outer dry-to-dry quad edge around the flooded component at $6\text{ m}$ spacing (refined to $4\text{ m}$ near threshold), lowering $z_{\text{lake}}$ to $\min(z_{\text{rim}}) - 0.18\text{ m}$ and iteratively shrinking the flooded set until the continuous terrain rim contains the entire water surface with a $0.18\text{ m}$ safety margin. Edge minima are cached per undirected lattice edge and evaluated in parallel.
3. **Lake vs. pit classification (design choices):**
   - Qualifying closed basins ($\ge 2$ cells with depth $0.58\text{–}12.0\text{ m}$, or single-cell alpine kettle tarns $\ge 1.20\text{ m}$ deep) fill to their verified spill rim and route their accumulated outflow from the spill outlet cell. Basins above $95\text{ m}$ elevation classify as `WaterKind.Tarn`; lower basins classify as `WaterKind.Lake`.
   - Oversized enclosed mega-valleys exceeding $R_{\text{basin}}$ either form bounded terminal valley lakes ($\le 4.2\text{ m}$ deep) or breach downhill.
   - Shallow depressions below threshold do not pond; instead they breach deterministically along the least-cost ascending path to the lowest cycle-free outlet (after Lindsay 2016), reversing flow pointers along the breach path only after verifying acyclicity.

## Runoff yield and topological flow accumulation

Every cell generates local spring-snowmelt runoff before Kahn topological accumulation sums upstream discharge down the cycle-free D8 graph:

$$q_{\text{cell}} = q_0 \cdot \left(1 + 1.45 \cdot \operatorname{smoothstep}(85\text{ m}, 215\text{ m}, z_{\text{raw}})\right)$$

- **Baseline yield:** $q_0 = 0.00030\text{ m}^3/\text{s}$ per $576\text{ m}^2$ cell ($521\text{ L/s per km}^2$), scaling up to $2.45\times$ ($\sim 1{,}276\text{ L/s per km}^2$) in high-alpine snowmelt catchments above $85\text{–}215\text{ m}$. Design choice calibrated to Rocky Mountain peak spring snowmelt specific discharge so headwater rills form high in alpine draws and coalesce into multi-metre valley rivers.
- **Stream order thresholds (design choices):**
  - `WaterKind.Rill`: $Q \ge 0.022\text{ m}^3/\text{s}$
  - `WaterKind.Creek`: $Q \ge 0.10\text{ m}^3/\text{s}$
  - `WaterKind.River`: $Q \ge 0.65\text{ m}^3/\text{s}$

## Open-channel mountain hydraulics

Every active stream link solves coupled open-channel geometry, roughness, velocity, and flow regime continuously from $Q$ (`DischargeM3PerSec`, floored at $0.005\text{ m}^3/\text{s}$) and local bed slope $S$ (`ChannelSlope`, clamped to $[0.0005, 0.65]$):

1. **Hydraulic geometry width:** Bankfull / active width follows downstream hydraulic geometry $W \propto Q^{0.5}$ (Leopold & Maddock 1953; Hey & Thorne 1986 gravel-bed regime width coefficient $k_w \approx 2.3\text{–}3.1$, set here to $2.75$ with modest narrowing on steep bedrock chutes):
   $$W = \operatorname{clamp}\!\left(2.75 \, Q^{0.5} \cdot \left(1 - 0.18 \, \operatorname{smoothstep}(0.05, 0.28, S)\right),\; 0.35\text{ m},\; 16.0\text{ m}\right)$$
2. **Parabolic cross-section:** For mean hydraulic depth $D$ and channel width $W$, a parabolic bed has centerline depth $H = 1.5 \, D$, cross-sectional area $A = \frac{2}{3} W H = W D$, wetted perimeter $P = W + \frac{8 H^2}{3 W}$ (Chow 1959, Table 2-1, first-order parabolic expansion), and hydraulic radius $R_h = A / P$.
3. **Colorado Front Range roughness and steep-cascade drag:**
   - Base gravel/cobble roughness uses Jarrett's (1984) Colorado high-gradient mountain stream equation ($0.002 \le S_{\text{eff}} \le 0.048$):
     $$n_{\text{Jarrett}} = \operatorname{clamp}\!\left(0.32 \, S_{\text{eff}}^{0.38} \, R_h^{-0.16},\; 0.032,\; 0.088\right)$$
   - Above $S = 0.04$, boulder-cascade and step-pool spill resistance adds smoothly (motivated by Grant 1997's finding that steep mountain streams self-regulate near critical flow $Fr \approx 1$ via macro-roughness energy dissipation):
     $$n = \min\!\left(0.18,\; n_{\text{Jarrett}} + 0.19 \, \operatorname{smoothstep}(0.04, 0.32, S)\right)$$
4. **Coupled Manning–continuity iteration:** Five fixed-point iterations solve Manning's equation $V = \frac{1}{n} R_h^{2/3} S^{1/2}$ (Chow 1959) jointly with mass continuity $Q = W D V$ by updating $R_h$, $n$, and $D = Q / (W V)$ (bounded to $D \in [0.02\text{ m}, 2.4\text{ m}]$ and $V \in [0.02\text{ m/s}, 8.0\text{ m/s}]$), then reporting the exact Froude number:
   $$Fr = \frac{V}{\sqrt{g D}}, \quad g = 9.80665\text{ m/s}^2$$
   Subcritical pools and glides sit at $Fr < 0.45$, turbulent riffles at $0.45 \le Fr < 0.85$, and aerated supercritical rapids at $Fr \ge 0.85$.

## Terrain-hugging spline reaches and bed carving

Active D8 links are smoothed along local cross-channel topographic troughs into cubic Hermite curves and recursively subdivided so every exported `StreamReachSegment` satisfies:

- **Length cap:** $\le 8.0\text{ m}$ horizontal length.
- **Terrain hug:** recursive midpoint subdivision whenever the chord sags or bridges $> 0.22\text{ m}$ relative to local terrain, with monotonic topological water-surface propagation downhill so no non-lake segment climbs uphill or floats above dry banks.
- **Lake shoreline trimming:** segments with both endpoints inside a standing `Lake` or `Tarn` are omitted so flowing ribbons transition once at the shoreline without overlapping the standing lake mesh.
- **Cumulative chainage:** `StartChainDistMeters` / `EndChainDistMeters` accumulate monotonically along the dominant-discharge stem from each headwater source for continuous downstream UV advection.
- **Parabolic bed carving:** `TerrainField.ElevationAt` subtracts a $C^1$ soft-capped parabolic bed carve ($< 2.30\text{ m}$, floored against lake water level on dry shoreline halos and synchronized with `TerrainField`'s $0.5\text{ m}$ minimum elevation) so terrain geometry physically recesses beneath every stream while leaving surrounding hills unchanged.

## Queries and shell coupling

- `TerrainField.WaterAt(x, z)` returns a `WaterSample` (`Kind`, `WaterSurfaceMeters`, `WaterDepthMeters`, `ChannelWidthMeters`, `BedCarveMeters`, `CurrentSpeedMps`, `DischargeM3PerSec`, `SlopeFrac`, `FroudeNumber`, `FlowDirX`, `FlowDirZ`, `WetnessFrac`, `IsSubmerged`). Standing water only reports submerged inside $2 \times 2$ lattice quads whose dry corners sit at or above lake elevation and where $z_{\text{lake}} > z_{\text{raw}}$.
- `HydrologyField.CollectStreamSegmentsInBounds(minX, minZ, maxX, maxZ, dest)` streams unique `StreamReachSegment` records from $64\text{ m}$ spatial buckets for chunk-aligned mitered spline water ribbons and riparian placement.
- `HydrologyField.FindNearestStream(x, z, maxDist)` returns an exact point-to-segment `NearestStreamSample` used by the shell for distance-attenuated stream audio and shoreline checks.

## Primary sources

- Barnes, R., Lehman, C., & Mulla, D. (2014). Priority-Flood: An optimal depression-filling and watershed-labeling algorithm for digital elevation models. *Computers & Geosciences*, 62, 117–127.
- Chow, V. T. (1959). *Open-Channel Hydraulics*. McGraw-Hill.
- Grant, G. E. (1997). Critical flow constrains flow hydraulics in mobile-bed streams: A new hypothesis. *Water Resources Research*, 33(2), 349–358.
- Hey, R. D., & Thorne, C. R. (1986). Stable channels with mobile gravel beds. *Journal of Hydraulic Engineering*, 112(8), 671–689.
- Jarrett, R. D. (1984). Hydraulics of high-gradient streams. *Journal of Hydraulic Engineering*, 110(11), 1519–1539.
- Leopold, L. B., & Maddock, T. (1953). The hydraulic geometry of stream channels and some physiographic implications. *USGS Professional Paper 252*.
- Lindsay, J. B. (2016). Efficient hybrid breaching-filling sink removal methods for flow path enforcement in digital elevation models. *Hydrological Processes*, 30(6), 846–857.
