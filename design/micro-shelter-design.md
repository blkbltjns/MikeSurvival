# Micro-Scale Obstacle Wind, Turbulence & Solar Shading — Design

`MicroShelterField` (`src/MikeSurvival.Model/MicroShelterField.cs`, `netstandard2.1`) models obstacle-scale aerodynamics, wake turbulence convective uplift, horizon solar blocking, sky-view reduction, and snowbank solar reflection around individual boulders, rock overhangs, deadfall logs, tree trunks and crowns, brush patches, player-placed logs/boulders, and terrain/snowbank mounds. It sits downstream of terrain-scale `RockiesWindField` and feeds local microclimate wind and radiation inputs without modifying terrain grids.

## 1. Obstacle representation, single-pass canopy coupling, and snow-surface datum

Every physical shelter element is represented by an oriented footprint and optical properties (`MicroObstacle`), composed strictly through `MikeSurvival.Units` (`Meter`, `SpeedMps`, `AngleRad`, `Fraction`):

- **Position & extents:** `CenterXMeters`, `CenterZMeters`, `BaseElevMeters`, `WidthMeters`, `LengthMeters`, `HeightMeters` (`Meter`), `YawRad` (`AngleRad`, local length axis along $(\cos\psi, -\sin\psi)$ and local width axis along $(\sin\psi, \cos\psi)$ in `+X` East, `+Z` South coordinates), and `IsTreeCanopy` (`true` for evergreen bough skirts and deciduous crowns; `false` for trunks, rocks, logs, brush, and snowbanks). Fallen deadfall logs preserve real Rockies toppled trunk lengths (`6–22 m` from `EcoFallenLog` / `WorldFeature`).
- **Aerodynamic porosity (`PorosityFrac`):** `0.0` for solid rock boulders, overhangs, deadfall logs, tree trunks, and snowbanks; `0.42` `[D]` (rising up to `0.66` `[D]` with `DeadnessFrac`) for evergreen conifer lower bough skirts; `0.45` `[D]` for dense brush thickets; `0.55` `[D]` for elevated deciduous crowns.
- **Shortwave albedo (`AlbedoFrac`):** `0.20–0.22` for granite overhangs/boulders, `0.14–0.24` `[D]` for bark, brush, and conifer/deciduous foliage, and `0.72` for snow-covered banks (`0.24` bare `[D]`).
- **Single-pass canopy wind coupling:** Bulk forest-stand wind attenuation (Cionco 1978; Liston & Elder 2006) is applied **once** inside `RockiesWindField.SampleAt` via `canopyShadeFrac`. `TerrainWorld` invokes `MicroShelterField.Evaluate` with `skipTreeCanopyWind: true`, skipping `IsTreeCanopy = true` obstacles in aerodynamic shelter evaluation while keeping tree trunks (`IsTreeCanopy = false`), boulders, rock overhangs, deadfall logs, brush patches, player-placed logs/boulders, and snowbank mounds active for wind, and retaining tree crowns in Dozier & Frew (1990) solar beam attenuation, sky-view reduction, and reflected gain.
- **Snow-surface vertical datum (`queryYMeters`):** `TerrainWorld` evaluates `MicroShelterField` over true-scale Colorado Front Range Rockies elevations (`~2,450–4,450 m` ASL above `ValleyDatumAslMeters = 2,400 m`) on the physical snow surface (`queryYMeters = localElev + snowSurfaceDepthMeters`), where `snowSurfaceDepthMeters` is zero in open water (`> 0.015 m` `[D]`) and otherwise derived from `MicroShelterField.ComputeSnowDepthFromSweMeters` (`RockiesWeatherModel` directional SWE divided by Sturm et al. 2010 bulk density). Player-placed dynamic-water logs and boulders (`SourceTag == 0`) within `28 m` `[D]` are lifted by local `ComputeSnowSurfaceDepthMeters` (`bareBaseY + snowLiftM`) so placed obstacles rest on top of the snowpack. `MicroShelterField.CollectWorldObstacles` queries surrounding canonical `L3 = 54 m` containers (`WorldCellStore` / `EcohydrologyField`) to extract committed `WorldFeature` and `EcoFallenLog` (`6–22 m` trunk length) records within `searchRadiusMeters` (`30.5 m` including the `2.5 m` reuse margin `[D]`) and samples `8` surrounding terrain + snowbank mounds on staggered `4 m` cardinal (`0°`, `90°`, `180°`, `270°`) and `10 m` `45°` intercardinal (`45°`, `135°`, `225°`, `315°`) rings (`[D]`), emitting a solid `MicroObstacle` (`PorosityFrac = 0.0`, `AlbedoFrac = 0.72` when snow-covered) wherever `(groundY + snowDepth) - centerSurfaceY >= 0.35 m` `[D]`.

Ground heights use the [public terrain pages](stage-b-scheduling.md#terrain-needed-for-local-weather)
that carry positive weight at each sampled position, including across L3
and L7 boundaries. Apply the current mobile bed and local bed edits when
evaluating the observation. A missing page delays completion of that
observation. Tree ownership remains at the root coordinate.

## 2. Aerodynamics: upwind cushion, wrap-around jets, and solid vs. porous wakes

For each obstacle, query offsets are projected onto wind-aligned coordinates `(alongWind, crossWind)` and the oriented elliptical projection `(W_eff, D_eff)`. Vertical body overlap weights shelter by `(overlapFrac)^1.25 * (0.25 + 0.75 * clamp(H / bodyHeight, 0, 1))` `[D]`, capturing boundary-layer exposure so a `0.65 m` deadfall log strongly shelters a crouching (`0.65 m` `[D]`) survivor while leaving an upright (`1.55 m` `[D]`) torso exposed to overflow.

1. **Upwind stagnation cushion:** Extends `1.10 H` upwind across `|crossWind| < 0.65 W_eff` `[D]`, decelerating incoming flow by up to `36%` `[D]` ahead of bluff obstacles (Martinuzzi & Tropea 1993).
2. **Lateral wrap-around jet (horseshoe vortex):** Along flanks `0.46 W_eff < |crossWind| < 0.50 W_eff + 0.95 H` over `-0.50 H` to `+1.25 H` `[D]`, solid obstacles accelerate flow up to `1.32×` `[D]` and deflect streamlines outward past the windward shoulder and inward behind the lee shoulder (Hunt et al. 1978; Oke 1987).
3. **Solid bluff-body lee cavity & shear wake (`PorosityFrac = 0`):** Reattachment length scales smoothly with obstacle aspect ratio $W_{\text{eff}} / H$ from $X_R / H = 1.5$ ($W/H = 1$) to $X_R / H = 7.0$ ($W/H \ge 6$) (Martinuzzi & Tropea 1993). Inside the tight near-wall pocket ($< 0.45\,X_R$), mean speed drops to `~0.26–0.38×` `[D]` with moderate turbulence; near reattachment ($0.65\,X_R$ to $1.5\,X_R$), the detached shear layer elevates excess turbulence intensity $\Delta Tu$ up to `~0.34` (`Tu ~ 0.43`) `[D]` before recovering.
4. **Porous vegetative windbreak (`PorosityFrac ~ 0.40–0.50`):** Bleed flow through boughs and shrubs eliminates violent shear separation, producing a gentler minimum (`~0.43×` near `2.8 H` `[D]`), low wake turbulence ($Tu \approx 0.16\text{–}0.19$ `[D]`), and sustained shelter out to `10–24 H` depending on stand width (Heisler & DeWalle 1988; Wang & Takle 1995–1997; Cleugh 1998).

Multi-obstacle wind speeds combine multiplicatively above a `0.15×` floor `[D]`, wrap-around jets cap at `1.45×` `[D]`, and excess wake turbulence combines via bounded root-sum-square (`Tu <= 0.58` `[D]`).

## 3. Turbulence-amplified convective wind (`EffectiveConvectiveWindMps`)

Outdoor ambient flow starts at baseline turbulence intensity $Tu_{\text{base}} = 0.12$ `[D]`. Excess wake turbulence $\Delta Tu = \max(0, Tu - 0.12)$ amplifies convective cooling via an effective convective velocity (Fanger & Melikov 1988; Yu et al. 2020):

$$U_{\text{conv}} = \bar{U}\,(1 + 1.15\,\Delta Tu)$$

with linear convective gain `1.15` `[D]`. At $Tu = 0.30\text{–}0.43$ inside a solid-barrier shear wake, effective convective wind increases by `21–36%` over mean flow, keeping tight `< 1.5 H` boulder/log pockets and calm porous thickets warmer than gusty `4–7 H` solid-wall wakes.

## 4. 3D sun-ray volume intersection, sky-view factor, and snowbank reflection

Following Dozier & Frew (1990), the hemisphere around `queryMidY = queryYMeters + 0.50 * bodyHeightMeters` `[D]` is partitioned into `16` azimuth sectors `[D]`:

- **Exact 3D sun-ray vs. obstacle volume intersection (`DirectSunTransmitFrac`):** Along the normalized horizontal sun vector `(sunHorizX, sunHorizZ)`, each oriented obstacle projects to cross-sun half-span `halfSpanSun` and along-sun half-depth `halfDepthSun`, yielding ray entry/exit distances `tEnter = max(0, alongSun - halfDepthSun)` and `tExit = alongSun + halfDepthSun`. The 3D ray elevations at entry and exit (`rayYEnter = queryMidY + tEnter * tanSunElev`, `rayYExit = queryMidY + tExit * tanSunElev`) intersect `[obsBaseY, obsTopY]` (`hitMaxY > hitMinY`), weighted by `[D]` lateral/top edge anti-aliasing and attenuating to `clamp(0.65 * porosity, 0, 0.98)` `[D]` (`0.0` for solid rock/logs/snowbanks, `~0.27` for `0.42`-porosity conifer boughs).
- **Sky-view factor (`SkyViewFactorFrac`):** Sector maximum effective horizon angles $H_i$ yield $V_d = \mathrm{clamp}\!\left(\frac{1}{16}\sum_{i=1}^{16}\cos^2 H_i,\,0.15,\,1.0\right)$ (`0.15` floor `[D]`).
- **Reflected solar gain (`ReflectedSolarGainFrac`):** Each obstructed sector contributes $(1 - \cos^2 H_i)\,\alpha_i\,f_{\text{lit},i}\,(1 - 0.5\,\text{porosity}_i)$, where $f_{\text{lit},i}$ `[D]` scales with sun illumination on the survivor-facing side of the obstacle, delivering high shortwave bounce next to sunlit snowbanks ($\alpha = 0.72$).

## 5. Primary literature vs. numerical design choices

| Parameter / Mechanism | Literature Bound or Reference | Chosen Formulation / Value | Classification |
|---|---|---|---|
| Single-pass canopy wind coupling | Cionco (1978); Liston & Elder (2006) | Stand drag applied once in `RockiesWindField`; `skipTreeCanopyWind: true` keeps `IsTreeCanopy` in radiation only | Published mechanism + `[D]` solver boundary |
| Bluff-body reattachment $X_R / H$ | `1.5 H` (3D cube, $W/H=1$) to `~7 H` (wide barrier, $W/H \ge 6$) (Martinuzzi & Tropea 1993) | $X_R/H = 1.5 + 5.5\cdot\mathrm{clamp}((W/H-1)/5, 0, 1)^{0.75}$ | Published relation + `[D]` smooth exponent |
| Upwind cushion & horseshoe wrap jet | `~1.0 H` upwind bubble; `~1.2–1.35×` corner/flank speedup (Hunt et al. 1978; Oke 1987; Martinuzzi & Tropea 1993) | Upwind cushion to `1.1 H` (`36%`); flank jet up to `1.32×` (`1.45×` multi-obstacle cap) across `0.46 W_eff .. 0.50 W_eff + 0.95 H` | Published range + `[D]` envelope shape |
| Porous windbreak reach & calm wake | `40–50%` optical porosity shelters `20–25 H` with low wake turbulence (Heisler & DeWalle 1988; Wang & Takle 1995–1997; Cleugh 1998) | Peak `0.57` reduction near `2.8 H`, reach `10–24 H` by width, `Tu` excess `<= 0.065` | Published range + `[D]` parametric curve |
| Convective turbulence uplift | Turbulence intensity $Tu$ elevates skin convective transfer (Fanger & Melikov 1988; Yu et al. 2020) | $Tu_{\text{base}} = 0.12$; $U_{\text{conv}} = \bar{U}(1 + 1.15\,\max(0, Tu - 0.12))$ | Published mechanism + `[D]` linear gain |
| 3D sun-ray volume intersection & sky view | $V_d = \frac{1}{2\pi}\int \sin^2\theta_h\,d\phi$, $C_t \approx 1 - V_d$ (Dozier & Frew 1990) | 3D ray entry/exit interval `[tEnter, tExit]` vs. `[obsBaseY, obsTopY]`; `16` sectors; $V_d \in [0.15, 1.0]$; snowbank albedo `0.72`, granite `0.20–0.22` | Published equation + `[D]` discretization |
| Snow-surface datum & snowbank sampling | Snow depth from SWE / Sturm et al. (2010) bulk density (`RockiesWeatherModel`) | `queryYMeters = groundY + snowSurfaceDepth` over `L3 = 54 m` containers; placed logs/boulders lifted by snow depth; `8` staggered mounds (`4 m` cardinal, `10 m` `45°` intercardinal) when rise `>= 0.35 m` | `[D]` Datum & terrain sampling choice |

## Primary sources

- Cleugh, H. A. (1998). Effects of windbreaks on airflow, microclimates and crop yields. *Agroforestry Systems*, 41(1), 55–84.
- Dozier, J., & Frew, J. (1990). Rapid calculation of terrain parameters for radiation modeling from digital elevation data. *IEEE Transactions on Geoscience and Remote Sensing*, 28(5), 963–969.
- Fanger, P. O., & Melikov, A. K. (1988). Air turbulence and sensation of draught. *Energy and Buildings*, 12(1), 21–39.
- Heisler, G. M., & DeWalle, D. R. (1988). Effects of windbreak structure on wind flow. *Agriculture, Ecosystems & Environment*, 22–23, 41–69.
- Hunt, J. C. R., Abell, C. J., Peterka, J. A., & Woo, H. (1978). Kinematical studies of the flows around free or surface-mounted obstacles; applying topology to flow visualization. *Journal of Fluid Mechanics*, 86(1), 179–200.
- Martinuzzi, R., & Tropea, C. (1993). The flow around surface-mounted, prismatic obstacles placed in a fully developed channel flow. *Journal of Fluids Engineering*, 115(1), 85–92.
- Oke, T. R. (1987). *Boundary Layer Climates* (2nd ed.). Methuen / Routledge.
- Wang, H., & Takle, E. S. (1995–1997). A numerical simulation of boundary-layer flows near shelterbelts. *Boundary-Layer Meteorology*, 75, 141–173; *Journal of Applied Meteorology*, 36, 695–704.
- Yu, Y., Liu, J., Chauhan, K., de Dear, R., & Niu, J. (2020). Experimental study on convective heat transfer coefficients for the human body exposed to turbulent wind conditions. *Building and Environment*, 169, 106533.
