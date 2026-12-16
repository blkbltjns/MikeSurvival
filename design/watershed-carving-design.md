# Watershed Carving — Design

Geological carving, catch-up and live routing share the world-aligned 2 m grid. Stage B evolves the initial bed under integrated runoff. The watershed then evolves water, ice and mobile sediment using the elapsed weather history. A 54 m container owns 27 × 27 cells. The compact GPU layout is described in `watershed-streaming-design.md`. Mesh sampling at 0.25 m uses the published watershed state (`dynamic-water-design.md`).

## 1. Upstream weather and geology drivers

The watershed core consumes decoupled, deterministic climate and geological boundary conditions at any past or present `WorldTime`:

- **Deterministic $O(1)$ Rockies weather forcing (`weather-design.md`):** `RockiesWeatherModel` (`RockiesWeatherSample`) supplies $O(1)$ past and present forcing across the `~40°N` subalpine-to-alpine gradient: winter westerly snowstorms (`1.5–5.0 mm/h` SWE), spring easterly upslope storms (`1–12 mm/h`) and radiation-driven melt, summer afternoon convective monsoon bursts (`15–40 mm/h`), and autumn dry transitions, with temperature, lapse rate, humidity-shifted rain–snow partitioning (`2.2 °C` dry baseline at `RH = 0.65`, Jennings et al. 2018), wind speed, and clear-sky slope/aspect solar irradiance $I$.
- **Structural and glacial geology priors (`geology-design.md`):** `RockiesGeologyField` (`RockiesGeologySample`) initializes each cell's `RegolithSoilThicknessMeters` (`0.18–2.80 m`), `SoilCobbleFractionFrac` (`[0.08, 0.92]` volumetric buried cobble stoniness), `BedrockErodibilityFactor` ($\propto \sigma_T^{-2}$ over `[1.5, 15.0] MPa`), `FractureWeaknessFrac`, `BaseGrainD50Meters` (`0.005–0.024 m`), and true 1:1 `ElevationAslMeters = ValleyDatumAslMeters + LocalElevationMeters` (`ValleyDatumAslMeters = 2,400 m`, spanning `~2,450–4,450 m` ASL with zero local-Y floor clamp). Geological block inventories come from the clast transport and weathering solve.

## 2. Distributed watershed water sources (natural sub-basins + unified `2 m` cells)

The [continuous watershed](live-watershed.md) follows the [fixed L7 footprint](watershed-footprint.md) through the last in-core exit. Each 54 m terrain page contains 729 cells with bed, regolith depth and representative grain diameter. `GpuWatershedCompute` advances the water and mobile bed on its dedicated Vulkan worker. The [watershed cache](watershed-cache.md) stores a complete state for one watershed. A separate 512 m display map samples the resulting water, snow and soil.

- **Pre-Day-1 spin-up & Day 1+ canonical cadence (`watershed_2m_vertical.glsl` + `watershed_2m_build_tiles.glsl` + `watershed_2m_surface_swe.glsl`):**
  - *Pre-Day-1 spin-up:* Stage 1 integrates diurnal Oct-1 $\to$ `Target - 6 h` snowpack, soil moisture, and groundwater with a drained surface (`drainSurfaceExcess = 1`, `surf_h = 0`), followed by Stage 2's `6 h` `[D]` (`360` canonical 1-minute ticks) of live coupled surface routing to refill dry channels and depressions, establish baseflow/melt hydrographs, and settle creeks before play starts. An optional 1-climate-year pass produces `UnifiedCell2mClimateSummary` for `EcohydrologySpinupEngine`.
  - *Day 1+ canonical cadence:* Every `2 m` cell integrates the [coupled groundwater intervals](groundwater.md) within one minute of forcing (`CanonicalVerticalDtSec = 60 s`, `watershed_2m_vertical.glsl`) paired with **sparse `DispatchIndirect` `0.0625 s` Bates (2010) / Audusse et al. (2004) 2D SWE** (`CanonicalSweSubStepsPerMinute = 960` substeps at `CanonicalSweSubDtSec = 0.0625 s`, `watershed_2m_build_tiles.glsl` + `watershed_2m_surface_swe.glsl` with 0.5 m wet volumes and pre-allocation of dry receivers, dry-pond rim filling, downslope re-infiltration, and live player `2 m` terrain delta edits via `ApplyTerrainDelta2m`). Every 48 steps the GPU scans active 16 × 16 tiles and their neighbor ring to build a [compact list of parents](watershed-dispatch.md). Each step admits any newly reachable dry neighbors before transferring water and sediment.
- **Enhanced temperature-index snowmelt & bulk snow density:** Following Hock (1999, 2003), melt rate $M$ combines sensible-heat melt and `2 m` slope/aspect-resolved shortwave radiation $I$ (`weather-design.md`) whenever $T > 0\text{ °C}$:
  $$M = (\mathrm{MF} + a_{\text{snow}}\,I)\,T^+$$
  Published snowmelt degree-day factors ($\mathrm{DDF}$) span `2.5–11.6 mm d^-1 °C^-1`, clustering around `3–6 mm d^-1 °C^-1` for open alpine snowpacks, with shortwave radiation coefficient $a_{\text{snow}} \approx 0.005\text{–}0.015\text{ mm d}^{-1}\,{^\circ\mathrm{C}}^{-1}\,(\mathrm{W\,m^{-2}})^{-1}$ (Hock 1999, 2003). `UnifiedWatershedConstants` uses `HockMeltFactor = 4.5` ($\mathrm{mm\ d^{-1}\ {^\circ C}^{-1}}$), `HockRadiationMeltFactor = 0.008` ($\mathrm{mm\ d^{-1}\ {^\circ C}^{-1}\ (W\,m^{-2})^{-1}}$), and bulk snowpack density `UnifiedWatershedConstants.SnowDensityKgM3 = 310 kg/m³` (`SnowDepthMeters = SweMeters * 1000 / 310`). On each `2 m` cell, every millimeter subtracted from `SWE` converts `1:1` into liquid surface water at that exact `2 m` spot.
- **Bounded Green–Ampt soil infiltration & snowpatch–dry-ground contrast:** Rain and snowmelt reaching unfrozen soil (positive mobile soil thickness from `StageBL3Container` / `UnifiedCell2mStatic`) infiltrate under Green–Ampt (Rawls, Brakensiek & Miller 1983) up to exact `2 m` pore capacity `W_max = ThetaE * RegolithDepthMeters` using sandy loam parameters (`KsMps = 10.9 mm/h`, effective porosity `ThetaE = 0.412`, field capacity `ThetaFc = 0.207` $\Rightarrow S_{\text{fc}} = 0.5024$, wetting-front suction head `PsiF = 0.1101 m`):
  $$f(t) = K_s \left(1 + \frac{\psi\,\Delta\theta}{F(t)}\right)$$
  Rock with zero regolith has zero pore capacity. Any positive regolith thickness supplies proportional pore storage.
- **Conservative Darcy flow.** [Lateral groundwater and seepage](groundwater.md) exchange pore and surface water through the available saturated cross section. Every cell uses the same physical subinterval, chosen from the largest local response to a change in storage.
- **Pond storage and spill.** The evolving surface controls water volume at every stage. A connected pond fills to its sill, and all adjoining cells use the same face equations across storage boundaries.

The [historical watershed](stage-b-network.md) spans the full surveyed land area draining to the last in-core outlet, including external contributors. Only the adjoining receiving bed supplies the downstream elevation. There is no storage handoff between tributaries. Interior tile edges have the same fluxes as all other adjacent cells.

Live flow uses paired strips across the shared interior of a 54 m storage edge. Each strip has its own hydraulic exchange. Historical terrain generation has no internal storage-edge handoffs.

## 3. Distributed watershed water sinks

The vertical GPU pass debits separate snow, canopy and soil stores. Evaporation and sublimation enter a common loss ledger. Infiltration, lateral seepage, exfiltration, ice growth and melting are internal water transfers.

- **Snowpack sublimation:** For snow-covered cells (`SnowSweMeters > 1e-6 m`) outside active rainfall (`rainMps <= 1e-9 m/s`), aerodynamic vapor flux removes SWE directly to the atmosphere without producing liquid runoff. Following Hood, Williams & Cline (1999) on Niwot Ridge (`0.67 mm d^-1` seasonal mean SWE, `~1.0–1.5 mm d^-1` on dry windy alpine days), saturation vapor pressure over ice ($e_{s,\text{ice}}$ for $T \le 0\text{ °C}$) drives a wind-enhanced aerodynamic sink:
  $$E_{\text{sublim}} = \mathrm{clamp}\!\left(0.95\,(1 + 0.45\,u_2)\,\mathrm{VPD}_{\text{ice}},\ 0,\ 2.2\right)\ \text{mm d}^{-1}$$
- **Canopy evaporation.** Radiation and vapor pressure deficit drive evaporation of intercepted liquid, bounded by the canopy store [D].
- **Soil evapotranspiration.** The Priestley–Taylor surrogate uses local radiation, vapor pressure deficit and temperature [D]. Soil moisture stress, rooting depth and leaf area limit extraction to water above the wilting point. Face seepage is accounted for before root extraction.
- **Phase change.** The GPU updates ice thickness with snow and ice thermal resistance, flow dissipation and incoming sunlight [D]. Freezing debits 0.917 m of liquid equivalent per metre of ice. Thaw returns the same volume.

## 4. Two-layer regolith and bedrock erosion across multi-rate timescales

The geometric bed starts with geological bedrock plus mobile regolith. Natural erosion and deposition change the regolith stock. Explicit edits retain their own signed terrain displacement. Hydraulic cells receive the area integral of an edit divided by cell area (`dynamic-water-design.md`). The surface mesh queries the detailed footprint and adds the natural bed change once.

### A. Geological epoch ($\Delta t > 1\text{ yr}$): Stage A terrain domains $\to$ Stage B continuous `L0 = 2 m` natural sub-basins

1. **Stage A (`VoronoiRockiesTerrain`, `L3 = 54 m` Delaunay/Voronoi lattice $\to$ `L2 = 18 m` C¹ Catmull-Rom sparse pages):** Evolves continental-scale cordillera valleys, differential granite 14ers, Pinedale glacial U-valleys (`> 2,750 m` ASL), and headwater cirque tarns outward from the `L8` core to `L9` (`39,366 m`) via the canonical terrain domain solver on the dedicated `StageA-L9` thread (`watershed-streaming-design.md` §1). `ExportResamplePatch` supplies a single contiguous `18 m` patch (`VoronoiResamplePatchSnapshot`) directly to GPU Stage B with zero sector seams.
2. **Stage B** integrates 10,000 years across the [connected drainage](stage-b-network.md). The [material model](stage-b-materials.md) sets the initial bed, soil production, gravity transport and joint failure. [River dynamics](stage-b-rivers.md) route discharge and sediment and solve for erosion of the changing surface. The [clast ledger](stage-b-clasts.md) accounts for released blocks. The same state determines final elevation, cover, substrate and sediment texture for loading into live water. GPU solves use identical inputs whether a basin is visited first or requested as a dependency.

### B. Watershed erosion and transport

Every routed wet cell uses the same Wong–Parker bedload capacity and Exner update. The donor's geological median grain size enters both Shields stress and sediment transport. Available stock limits all outgoing transfers together. Each internal transfer credits the adjoining cell and each exported volume enters the corresponding outlet ledger. Geological bedrock is fixed during this step. A newly saturated or excavated cell participates as soon as material, water and shear permit. See [Mobile alluvium in the live watershed](live-bedload-design.md) for units, quadrature and the sediment budget.

## 5. Hydrology and carving design choices

| Parameter / Component | Literature Bound or Reference | Chosen Value / Rule | Classification |
|---|---|---|---|
| Snowmelt $\mathrm{DDF}$, $a_{\text{snow}}$ & bulk density | $\mathrm{DDF} \in [2.5, 11.6]$ (`3–6` typical); $a_{\text{snow}} \in [0.005, 0.015]$ (Hock 1999, 2003); Sturm et al. (2010) Alpine | `HockMeltFactor = 4.5` $\text{mm d}^{-1}\,{^\circ\mathrm{C}}^{-1}$, `HockRadiationMeltFactor = 0.008` $\text{mm d}^{-1}\,{^\circ\mathrm{C}}^{-1}\,(\mathrm{W\,m^{-2}})^{-1}$, `UnifiedWatershedConstants.SnowDensityKgM3 = 310 kg/m³` | Published band (`[D]` point choice) |
| Snowpack sublimation scaling | `0.67 mm d^-1` seasonal mean, `~1.0–1.5 mm d^-1` windy peaks at Niwot Ridge (Hood et al. 1999) | `0.95 * (1 + 0.45 * u2) * VPD_ice` clamped to `[0, 2.2] mm d^-1` | `[D]` Climate / aerodynamic choice |
| Soil Green–Ampt parameters | Sandy loam (Rawls et al. 1983) | Uniform sandy loam defaults (`Ks = 1.09 cm/h`, $\theta_e = 0.412$, $\psi = 0.1101\text{ m}$); bounded by actual pore capacity | Published texture parameters |
| Lateral subsurface $K_{\text{lat}}$ | [Gordon Gulch hillslope inference](https://civil.colorado.edu/~balajir/waterseminar/Fall-17/adamW-abst.pdf) spans 0.0036–3.6 m/h, decreasing with depth | DarcyLateralK = 1.0 m/h | [D] Effective uniform lateral conductivity |
| Bed texture | Mobile sediment | Inherit the final geological mixture for watershed erosion | [D] |
| Critical Shields $\tau^*_c$ & MPM | $\tau^*_c \in [0.030, 0.073]$ (Shields 1936; Buffington & Montgomery 1997); Wong & Parker (2006) $\tau^*_c = 0.0495$, coeff `3.97` | Live MPM: $\tau^*_c = 0.0495$, coeff `3.97`, $s = 2.65$; Geologic SPACE gate: $\tau^*_c = 0.045$ | Published constants |
| Bed porosity $\lambda_p$ | `0.25–0.40` (Wu & Wang 2006) | `0.35` | Published constant within range |
| Soil movement | Roering et al. (1999) | [Material model](stage-b-materials.md) | Regional parameters [D] |
| Unified 2 m hydrology | Hock (1999, 2003), Rawls et al. (1983), Wigmosta et al. (1994), Bates et al. (2010), Audusse et al. (2004) | October water-year start, six hours of initial surface routing, one-minute atmospheric and soil updates, 960 flow substeps per minute | Published equations and numerical resolution [D] |
| Historical runoff and erosion | [River model](stage-b-rivers.md) | Coupled flow and sediment through shared crossings | Regional parameters [D] |

## Primary sources

- Audusse, E., Bouchut, F., Bristeau, M.-O., Klein, R., & Perthame, B. (2004). A fast and stable well-balanced scheme with hydrostatic reconstruction for shallow water flows. *SIAM Journal on Scientific Computing*, 25(6), 2050–2065.
- Bates, P. D., Horritt, M. S., & Fewtrell, T. J. (2010). A simple inertial formulation of the shallow water equations for efficient two-dimensional flood inundation modelling. *Journal of Hydrology*, 387(1–2), 33–45.
- Blanken, P. D., Williams, M. W., Burns, S. P., Monson, R. K., Knowles, J., Chowanski, K., & Ackerman, T. (2009). A comparison of water and carbon dioxide exchange at a windy alpine tundra and subalpine forest site near Niwot Ridge, Colorado. *Biogeochemistry*, 95, 61–76.
- Braun, J., & Willett, S. D. (2013). A very efficient $O(n)$, implicit and parallel method to solve the stream power equation governing fluvial incision and landscape evolution. *Geomorphology*, 180–181, 170–179.
- Buffington, J. M., & Montgomery, D. R. (1997). A systematic analysis of eight decades of incipient motion studies, with special reference to gravel-bedded rivers. *Water Resources Research*, 33(8), 1993–2029.
- Burbank, D. W., Leland, J., Fielding, E., Anderson, R. S., Brozovic, N., Reid, M. R., & Duncan, C. (1996). Bedrock incision, rock uplift and threshold hillslopes in the northwestern Himalayas. *Nature*, 379, 505–510.
- Caine, N. (1996). Streamflow patterns in the alpine environment of North Boulder Creek, Colorado Front Range. *Zeitschrift für Geomorphologie*, Supplementband 104, 27–42.
- Carson, M. A. (1977). Angles of repose, angles of shearing resistance and angles of talus slopes. *Earth Surface Processes*, 2(4), 363–380.
- Chow, V. T. (1959). *Open-Channel Hydraulics*. McGraw-Hill.
- Dunne, T. (1978). Field studies of hillslope flow processes. In M. J. Kirkby (Ed.), *Hillslope Hydrology*, 227–293. Wiley.
- Farnsworth, R. K., Thompson, E. S., & Peck, E. L. (1982). *Evaporation Atlas for the Contiguous 48 United States* (NOAA Technical Report NWS 33) and *Mean Monthly, Seasonal, and Annual Pan Evaporation for the United States* (NOAA Technical Report NWS 34). National Weather Service.
- Freeze, R. A., & Cherry, J. A. (1979). *Groundwater*. Prentice-Hall.
- Freeman, T. G. (1991). Calculating catchment area with divergent flow based on a rectangular grid. *Computers & Geosciences*, 17(3), 413–422.
- Heimsath, A. M., Dietrich, W. E., Nishiizumi, K., & Finkel, R. C. (1997). The soil production function and landscape equilibrium. *Nature*, 388, 358–361.
- Hey, R. D., & Thorne, C. R. (1986). Stable channels with mobile gravel beds. *Journal of Hydraulic Engineering*, 112(8), 671–689.
- Hock, R. (1999). A distributed temperature-index ice- and snowmelt model including potential direct solar radiation. *Journal of Glaciology*, 45(149), 101–111.
- Hock, R. (2003). Temperature index melt modelling in mountain areas. *Journal of Hydrology*, 282(1–4), 104–115.
- Hood, E., Williams, M., & Cline, D. (1999). Sublimation from a seasonal snowpack at a continental, mid-latitude alpine site. *Hydrological Processes*, 13(12–13), 1781–1797.
- Jarvis, P. G. (1976). The interpretation of the variations in leaf water potential and stomatal conductance found in canopies in the field. *Philosophical Transactions of the Royal Society of London B*, 273(927), 593–610.
- Jennings, K. S., Winchell, T. S., Livneh, B., & Molotch, N. P. (2018). Spatial variation of the rain–snow temperature threshold across the Northern Hemisphere. *Nature Communications*, 9, 1148.
- Julien, P. Y. (2010). *Erosion and Sedimentation* (2nd ed.). Cambridge University Press.
- Kahn, K. G., Ge, S., Caine, J. S., & Manning, A. H. (2008). Characterization of the shallow groundwater system in an alpine watershed: Handcart Gulch, Colorado. *Vadose Zone Journal*, 7(4), 1138–1147.
- Knowles, J. F., Burns, S. P., Blanken, P. D., & Monson, R. K. (2015). Fluxes of energy, water, and carbon dioxide from mountain ecosystems at Niwot Ridge, Colorado. *Plant Ecology & Diversity*, 8(5–6), 663–676.
- Leopold, L. B., & Wolman, M. G. (1957). *River Channel Patterns: Braided, Meandering, and Straight* (USGS Professional Paper 282-B). U.S. Geological Survey.
- Manning, A. H., & Caine, J. S. (2007). Groundwater noble gas, age, and temperature signatures in an Alpine watershed: Valuable tools in conceptual model development. *Water Resources Research*, 43, W04404.
- Matsuoka, N. (2001). Microgelivation versus macrogelivation: Towards bridging the gap between laboratory and field frost weathering. *Permafrost and Periglacial Processes*, 12(3), 299–313.
- Meyer-Peter, E., & Müller, R. (1948). Formulas for bed-load transport. In *Proceedings of the 2nd Meeting of the International Association for Hydraulic Structures Research* (pp. 39–64). Stockholm.
- Molnar, P., Anderson, R. S., & Anderson, S. P. (2007). Tectonics, fracturing of rock, and erosion. *Journal of Geophysical Research: Earth Surface*, 112, F03014.
- Monson, R. K., Turnipseed, A. A., Sparks, J. P., Harley, P. C., Scott-Denton, L. E., Sparks, K., & Huxman, T. E. (2002). Carbon sequestration in a high-elevation, subalpine forest. *Global Change Biology*, 8(5), 459–478.
- Monteith, J. L. (1965). Evaporation and environment. *Symposia of the Society for Experimental Biology*, 19, 205–234.
- Montgomery, D. R., & Dietrich, W. E. (1992). Channel initiation and the problem of landscape scale. *Science*, 255(5046), 826–830.
- O'Callaghan, J. F., & Mark, D. M. (1984). The extraction of drainage networks from digital elevation data. *Computer Vision, Graphics, and Image Processing*, 28(3), 323–344.
- Osman, A. M., & Thorne, C. R. (1988). Riverbank stability analysis. I: Theory. *Journal of Hydraulic Engineering*, 114(2), 134–150.
- Paola, C., & Voller, V. R. (2005). A generalized Exner equation for sediment mass balance. *Journal of Geophysical Research: Earth Surface*, 110, F04014.
- Parker, G. (1990). Surface-based bedload transport relation for gravel rivers. *Journal of Hydraulic Research*, 28(4), 417–436.
- Penman, H. L. (1948). Natural evaporation from open water, bare soil and grass. *Proceedings of the Royal Society of London A*, 193(1032), 120–145.
- Pollen, N., & Simon, A. (2005). Estimating the mechanical effects of riparian vegetation on stream bank stability using a fiber bundle model. *Water Resources Research*, 41, W07025.
- Priestley, C. H. B., & Taylor, R. J. (1972). On the assessment of surface heat flux and evaporation using large-scale parameters. *Monthly Weather Review*, 100(2), 81–92.
- Rawls, W. J., Brakensiek, D. L., & Miller, N. (1983). Green-Ampt infiltration parameters from soils data. *Journal of Hydraulic Engineering*, 109(1), 62–70.
- Rickenmann, D., & Recking, A. (2011). Evaluation of flow resistance in gravel-bed rivers through a large field data set. *Water Resources Research*, 47, W07538.
- Roering, J. J., Kirchner, J. W., & Dietrich, W. E. (1999). Evidence for nonlinear, diffusive sediment transport on hillslopes and implications for landscape morphology. *Water Resources Research*, 35(3), 853–870.
- Rosenberry, D. O., Lewandowski, J., Meinikmann, K., & Nützmann, G. (2015). Groundwater – the disregarded component in lake water and nutrient budgets. *Hydrological Processes*, 29(13), 2895–2921.
- Shields, A. (1936). *Anwendung der Aehnlichkeitsmechanik und der Turbulenzforschung auf die Geschiebebewegung* (Mitteilungen der Preussischen Versuchsanstalt für Wasserbau und Schiffbau, Heft 26). Berlin.
- Shobe, C. M., Tucker, G. E., & Anderson, R. S. (2016). Hillslope-derived blocks retard river incision. *Geophysical Research Letters*, 43(10), 5070–5078.
- Shobe, C. M., Tucker, G. E., & Barnhart, K. R. (2017). The SPACE 1.0 model: a Landlab component for 2-D calculation of sediment transport, bedrock erosion, and landscape evolution. *Geoscientific Model Development*, 10(12), 4577–4604.
- Shuttleworth, W. J. (1993). Evaporation. In D. R. Maidment (Ed.), *Handbook of Hydrology* (Ch. 4, pp. 4.1–4.53). McGraw-Hill.
- Simon, A., & Collison, A. J. C. (2002). Quantifying the mechanical and hydrologic effects of riparian vegetation on streambank stability. *Earth Surface Processes and Landforms*, 27(5), 527–546.
- Sklar, L. S., & Dietrich, W. E. (2004). A mechanistic model for river incision into bedrock by saltating bed load. *Water Resources Research*, 40, W06301 (with 2012 erratum).
- Stewart, J. B. (1988). Modelling surface conductance of pine forest. *Agricultural and Forest Meteorology*, 43(1), 19–35.
- Stock, J. D., & Montgomery, D. R. (1999). Geologic constraints on bedrock river incision using the stream power law. *Journal of Geophysical Research: Solid Earth*, 104(B3), 4983–4993.
- Sturm, M., Taras, B., Liston, G. E., Derksen, C., Jonas, T., & Lea, J. (2010). Estimating snow water equivalent using snow depth data and climate classes. *Journal of Hydrometeorology*, 11(6), 1380–1394.
- Thorne, C. R. (1982). Processes and mechanisms of river bank erosion. In R. D. Hey, J. C. Bathurst, & C. R. Thorne (Eds.), *Gravel-Bed Rivers* (pp. 227–271). Wiley.
- Whipple, K. X., Hancock, G. S., & Anderson, R. S. (2000). River incision into bedrock: Mechanics and relative efficacy of plucking, abrasion, and cavitation. *GSA Bulletin*, 112(3), 490–503.
- Wigmosta, M. S., Vail, L. W., & Lettenmaier, D. P. (1994). A distributed hydrology-vegetation model for complex terrain. *Water Resources Research*, 30(6), 1665–1679.
- Williams, G. P. (1978). Bank-full discharge of rivers. *Water Resources Research*, 14(6), 1141–1154.
- Wolman, M. G., & Miller, J. P. (1960). Magnitude and frequency of forces in geomorphic processes. *Journal of Geology*, 68(1), 54–74.
- Wong, M., & Parker, G. (2006). Reanalysis and correction of bed-load relation of Meyer-Peter and Müller using their own database. *Journal of Hydraulic Engineering*, 132(11), 1159–1168.
- Wu, T. H., McKinnell, W. P., & Swanston, D. N. (1979). Strength of tree roots and landslides on Prince of Wales Island, Alaska. *Canadian Geotechnical Journal*, 16(1), 19–33.
- Wu, W., & Wang, S. S. Y. (2006). Formulas for sediment porosity and settling velocity. *Journal of Hydraulic Engineering*, 132(8), 858–862.
- Yuan, X. P., Braun, J., Guerit, L., Rouby, D., & Cordonnier, G. (2019). A new efficient method to solve the stream power law model taking into account sediment deposition. *Journal of Geophysical Research: Earth Surface*, 124(6), 1346–1365.
