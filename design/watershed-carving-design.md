# Watershed Carving — Design

Geological carving, catch-up, and live routing share the world-aligned `L0 = 2 m` grid (`27 × 27 = 729` cells per `L3 = 54 m` container; [world-design.md](world-design.md)). Stage B evolves the initial bed under integrated runoff, then `GpuWatershedCompute` evolves water, ice, and mobile sediment using elapsed weather history ([watershed-streaming-design.md](watershed-streaming-design.md), [live-watershed.md](live-watershed.md)). Near-field `0.25 m` display blocks sample the published watershed state ([dynamic-water-design.md](dynamic-water-design.md)).

## 1. Upstream weather and geology drivers

The watershed core consumes decoupled, deterministic climate and geological boundary conditions at any past or present `WorldTimeSeconds`:

- **Deterministic $O(1)$ Rockies weather forcing ([weather-design.md](weather-design.md)):** `RockiesWeatherModel` (`RockiesWeatherSample`) supplies past and present forcing across the `40°N` subalpine-to-alpine gradient: winter westerly snowstorms (`1.5–5.0 mm/h` snow water equivalent (SWE)), spring easterly upslope storms (`1–12 mm/h`) and radiation-driven melt, summer afternoon convective monsoon bursts (`15–40 mm/h`), and autumn dry transitions, with temperature, lapse rate, humidity-shifted rain–snow partitioning (`2.2 °C` dry baseline at `RH = 0.65`, Jennings et al. 2018), wind speed, and slope/aspect solar irradiance $I$.
- **Structural and glacial geology ([geology-design.md](geology-design.md), [stage-b-materials.md](stage-b-materials.md)):** `RockiesGeologyField` supplies dike and fault trace geometry (`ExportTileLithologySegments`) to Stage B and supplies point priors (`RegolithDepthMeters` `0.18–2.80 m`, `SoilCobbleFrac` `[0.08, 0.92]`, `BedrockErodibilityFactor`, `FractureWeaknessFrac`, `BaseGrainD50Meters` `0.005–0.024 m`, and `EffectiveAslMeters` above `ValleyDatumAslMeters = 2,400 m`) for ecology, buried corestones, and cobble stoniness. Stage B initializes cells per [stage-b-materials.md](stage-b-materials.md): uniform `0.39 m` mobile cover, `14 mm` initial / `24 mm` substrate grain diameters, and `(9.1 / strength)^2` fluvial wear scaling. Coarse block inventories come from [stage-b-clasts.md](stage-b-clasts.md).

## 2. Distributed watershed water sources (natural sub-basins + unified `2 m` cells)

The [continuous live watershed](live-watershed.md) follows the [L7 footprint](watershed-footprint.md) through the last in-core outlet. `GpuWatershedCompute` advances water and mobile bed on its dedicated Vulkan worker, persists complete state in [watershed-cache.md](watershed-cache.md), and packs a `512 m` display clipmap.

- **Spin-up & canonical cadence ([watershed-streaming-design.md](watershed-streaming-design.md) §3):**
  - *Seasonal initialization:* Drained Oct-1 → `Target - 6 h` snowpack, soil moisture, and groundwater (`drainSurfaceExcess = 1`, `surf_h = 0`), followed by `6 h` [D] (`360` 1-minute ticks) of live coupled surface routing to establish baseflow and settle channels before play starts. An optional 1-climate-year pass produces `UnifiedCell2mClimateSummary` for `EcohydrologySpinupEngine`.
  - *Day 1+ canonical cadence:* Every `2 m` cell integrates [coupled groundwater intervals](groundwater.md) within one minute of forcing (`CanonicalVerticalDtSeconds = 60 s`, `watershed_2m_vertical.glsl`) paired with sparse `DispatchIndirect` `0.0625 s` Bates (2010) / Audusse et al. (2004) 2D shallow-water routing (`CanonicalSurfaceFlowSubstepsPerMinute = 960`, `0.0625 s` nominal substep) on the six-level adaptive surface-water grid (`W0..W5`, [live-watershed.md](live-watershed.md), [watershed-dispatch.md](watershed-dispatch.md)) with live `2 m` terrain delta edits via `TryApplyInputs` (`WaterColumnInput.EarthDelta`).
- **Enhanced temperature-index snowmelt & bulk snow density:** Following [Hinckley et al., equations 2–3](https://snobear.colorado.edu/Research/13_eve.pdf#page=4), melt rate $M$ combines sensible-heat melt and `2 m` slope/aspect-resolved shortwave radiation $I$ whenever $T > 0\text{ °C}$:
  $$M = (\mathrm{MF} + a_{\text{snow}}\,I)\,T^+$$
  `UnifiedWatershedConstants` uses `HockMeltFactor = 4.5 mm d^-1 °C^-1` [D], `HockRadiationMeltFactor = 0.008 mm d^-1 °C^-1 (W m^-2)^-1` [D], and visual/clipmap density `UnifiedWatershedConstants.SnowDensityKgPerM3 = 310 kg/m³` [D] (`SnowDepthMeters = SnowWaterEquivalentMeters * 1000 / 310`, synchronized across `watershed_2m_pack_clipmap.glsl`, `terrain.gdshader`, `SnowpackPhysics` visual depth, and shell layers). Physical locomotion, micro-shelter, and surface hydrology snow depth (`MicroShelterField`, `TerrainWorld`, `DynamicWaterField`) use Sturm et al. (2010) seasonal bulk density (`RockiesWeatherModel.ComputeSnowBulkDensityKgPerM3`; [weather-design.md](weather-design.md) §5). Every millimeter subtracted from SWE converts `1:1` into liquid water on that exact `2 m` cell.
- **Bounded Green–Ampt soil infiltration:** Rain and snowmelt reaching unfrozen soil infiltrate under Green–Ampt (Rawls, Brakensiek & Miller 1983) up to exact `2 m` pore capacity `W_max = ThetaE * RegolithDepthMeters` using sandy-loam parameters (`Ks = 10.9 mm/h`, $\theta_e = 0.412$, $\theta_{\text{fc}} = 0.207 \Rightarrow S_{\text{fc}} = 0.5024$, $\psi = 0.1101\text{ m}$):
  $$f(t) = K_s \left(1 + \frac{\psi\,\Delta\theta}{F(t)}\right)$$
  Exposed bedrock (`RegolithDepthMeters = 0`) has zero pore capacity.
- **Conservative Darcy flow & pond spill:** [Lateral groundwater and seepage](groundwater.md) exchange pore and surface water across shared faces on a common stability-limited subinterval; connected ponds fill to their sill with identical face equations across storage boundaries.

The [historical watershed](stage-b-rivers.md) spans all surveyed land draining to the last in-core outlet with no storage handoff between tributaries; live flow uses paired strips across shared `54 m` storage edges.

## 3. Distributed watershed water sinks

The vertical GPU pass debits snow, canopy, and soil stores; evaporation and sublimation enter the cumulative loss ledger, while infiltration, lateral seepage, exfiltration, ice growth, and melting are internal water transfers.

- **Snowpack sublimation:** For snow-covered cells (`SnowWaterEquivMeters > 0.0001 mm`) outside active rainfall (`rainRate <= 0.0036 mm/h`, timestep-invariant across live 15 s and drained 6–12 h intervals), aerodynamic vapor flux removes SWE directly to the atmosphere without producing liquid runoff. Following Hood, Williams & Cline (1999) on Niwot Ridge (`0.67 mm/d` seasonal mean, `~1.0–1.5 mm/d` windy alpine peaks), ice vapor pressure deficit ($\mathrm{VPD}_{\text{ice}}$) drives:
  $$E_{\text{sublim}} = \mathrm{clamp}\!\left(0.95\,(1 + 0.45\,u_2)\,\mathrm{VPD}_{\text{ice}},\ 0,\ 2.2\right)\ \text{mm/d}$$
- **Canopy evaporation:** Radiation and vapor pressure deficit (VPD) evaporate intercepted liquid up to the canopy store [D].
- **Soil evapotranspiration:** A Priestley–Taylor (1972) surrogate uses local radiation, VPD, and temperature [D], limited by soil moisture above wilting point, rooting depth, and leaf area index (LAI) after face seepage.
- **Phase change:** Surface ice grows and thaws under snow/ice thermal resistance, flow dissipation, and sunlight ([hydrology-design.md](hydrology-design.md)), exchanging `0.917 m` liquid per meter of ice.

## 4. Two-layer regolith and bedrock erosion across timescales

The geometric bed starts from geological bedrock plus mobile regolith; natural erosion and deposition update the regolith stock while explicit player edits keep a separate signed terrain displacement ledger ([dynamic-water-design.md](dynamic-water-design.md)).

1. **Stage A ([geology-design.md](geology-design.md) §1.1):** `VoronoiRockiesTerrain` evolves regional cordillera relief, glacial U-valleys (`> 2,750 m` ASL), and cirque tarns across the `L9` (`39,366 m`) window and exports contiguous `18 m` patches (`ExportResamplePatch`) to GPU Stage B.
2. **Stage B (`10,000 yr`):** Integrates across the [connected drainage](stage-b-rivers.md) using the [material model](stage-b-materials.md), [hillslope creep](stage-b-creep.md), [river dynamics](stage-b-rivers.md), and [coarse clast ledger](stage-b-clasts.md), producing final carved elevation, regolith depth, substrate, and median grain diameter $d_{50}$ for live water.
3. **Live watershed bedload ([live-watershed.md](live-watershed.md#available-water-and-sediment-transfer)):** Every routed `W0` (`0.5 m`) wet cell uses Wong–Parker (2006) Meyer-Peter and Müller (MPM) bedload capacity and Exner continuity with donor geological $d_{50}$ over immobile geological bedrock; available mobile stock limits outgoing transfers together, and exterior outlets enter the export ledger.

## 5. Hydrology and carving design choices

| Parameter / Component | Literature Bound or Reference | Chosen Value / Rule | Classification |
|---|---|---|---|
| Snowmelt $\mathrm{MF}$, $a_{\text{snow}}$ & display snow density | Hinckley et al. (2012) eqs. 2–3; Sturm et al. (2010) Alpine | `HockMeltFactor = 4.5`, `HockRadiationMeltFactor = 0.008`, display/clipmap `UnifiedWatershedConstants.SnowDensityKgPerM3 = 310 kg/m³` (physical depth uses Sturm bulk density) | [D] coefficients & display density |
| Snowpack sublimation | `0.67 mm/d` mean, `~1.0–1.5 mm/d` windy peaks (Hood et al. 1999) | `0.95 * (1 + 0.45 * u2) * VPD_ice` clamped `[0, 2.2] mm/d`; active for `SWE > 0.0001 mm` and rain rate `<= 0.0036 mm/h` | [D] Aerodynamic & cutoff choice |
| Soil Green–Ampt & lateral $K_{\text{lat}}$ | Sandy loam (Rawls et al. 1983); Gordon Gulch `0.0036–3.6 m/h` | `Ks = 10.9 mm/h`, $\theta_e = 0.412$, $\psi = 0.1101\text{ m}$; `DarcyLateralK = 1.0 m/h` | Published texture + [D] uniform $K_{\text{lat}}$ |
| Critical Shields $\tau^*_c$, MPM & porosity | Shields (1936); Wong & Parker (2006); Wu & Wang (2006) `0.25–0.40` | Live MPM: $\tau^*_c = 0.0495$, coeff `3.97`, $s = 2.65$, porosity `0.35`; Geologic Stream Power with Alluvium Conservation and Entrainment (SPACE) gate: $\tau^*_c = 0.045$ | Published constants |
| Unified 2 m hydrology cadence | Hock (1999, 2003), Rawls et al. (1983), Bates et al. (2010), Audusse et al. (2004) | Oct-1 water year, 6 h initial surface routing, 1-min forcing, `<= 15 s` groundwater intervals, `0.0625 s` nominal wave-limited surface substeps | Published equations + [D] temporal resolution |

## Primary sources

- Audusse, E., Bouchut, F., Bristeau, M.-O., Klein, R., & Perthame, B. (2004). A fast and stable well-balanced scheme with hydrostatic reconstruction for shallow water flows. *SIAM Journal on Scientific Computing*, 25(6), 2050–2065.
- Bates, P. D., Horritt, M. S., & Fewtrell, T. J. (2010). A simple inertial formulation of the shallow water equations for efficient two-dimensional flood inundation modelling. *Journal of Hydrology*, 387(1–2), 33–45.
- Hinckley, E.-L. S., Ebel, B. A., Barnes, R. T., Anderson, R. S., Williams, M. W., & Anderson, S. P. (2012). Aspect control of water movement on hillslopes of the Colorado Front Range. *Hydrological Processes*, 28(1), 74–85.
- Hock, R. (1999). A distributed temperature-index ice- and snowmelt model including potential direct solar radiation. *Journal of Glaciology*, 45(149), 101–111.
- Hock, R. (2003). Temperature index melt modelling in mountain areas. *Journal of Hydrology*, 282(1–4), 104–115.
- Hood, E., Williams, M., & Cline, D. (1999). Sublimation from a seasonal snowpack at a continental, mid-latitude alpine site. *Hydrological Processes*, 13(12–13), 1781–1797.
- Jennings, K. S., Winchell, T. S., Livneh, B., & Molotch, N. P. (2018). Spatial variation of the rain–snow temperature threshold across the Northern Hemisphere. *Nature Communications*, 9, 1148.
- Meyer-Peter, E., & Müller, R. (1948). Formulas for bed-load transport. In *Proceedings of the 2nd Meeting of the International Association for Hydraulic Structures Research* (pp. 39–64). Stockholm.
- Priestley, C. H. B., & Taylor, R. J. (1972). On the assessment of surface heat flux and evaporation using large-scale parameters. *Monthly Weather Review*, 100(2), 81–92.
- Rawls, W. J., Brakensiek, D. L., & Miller, N. (1983). Green-Ampt infiltration parameters from soils data. *Journal of Hydraulic Engineering*, 109(1), 62–70.
- Shields, A. (1936). *Anwendung der Aehnlichkeitsmechanik und der Turbulenzforschung auf die Geschiebebewegung* (Heft 26). Berlin.
- Shobe, C. M., Tucker, G. E., & Barnhart, K. R. (2017). The SPACE 1.0 model: a Landlab component for 2-D calculation of sediment transport, bedrock erosion, and landscape evolution. *Geoscientific Model Development*, 10(12), 4577–4604.
- Sturm, M., Taras, B., Liston, G. E., Derksen, C., Jonas, T., & Lea, J. (2010). Estimating snow water equivalent using snow depth data and climate classes. *Journal of Hydrometeorology*, 11(6), 1380–1394.
- Wong, M., & Parker, G. (2006). Reanalysis and correction of bed-load relation of Meyer-Peter and Müller using their own database. *Journal of Hydraulic Engineering*, 132(11), 1159–1168.
- Wu, W., & Wang, S. S. Y. (2006). Formulas for sediment porosity and settling velocity. *Journal of Hydraulic Engineering*, 132(8), 858–862.
