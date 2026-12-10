# Geology — Design

The structural and glacial geology module (`RockiesGeologyField`) lives in `MikeSurvival.Model` (`netstandard2.1`) under the typed-unit contract gate. It supplies decoupled bedrock strength, fracture control, regolith/glacial-till thickness priors, volumetric soil stoniness (`SoilCobbleFractionFrac`), grain-size priors, true 1:1 ASL elevation (`ElevationAslMeters = ValleyDatumAslMeters + LocalElevationMeters`, zero vertical compression), and buried boulder catalogs (supporting both Day-0 10,000-year fluvial lag-boulder exhumation and live `DynamicWaterField` exhumation) to `TerrainField`, `MacroWatershedGrid`, `WorldCells`, and `DynamicWaterField` (`watershed-carving-design.md`).

## 1. Bedrock lithology and tensile strength scaling

Bedrock resistance to fluvial incision follows the mechanistic saltation-abrasion scaling of Sklar & Dietrich (2001, 2004, with 2012 $10^6$ unit-conversion erratum) and Whipple, Hancock & Anderson (2000):

$$e_v = \frac{k_v\,\sigma_T^2}{2\,Y}$$

where $e_v$ is specific abrasion energy, $k_v$ is a dimensionless rock-resistance coefficient, $Y$ is Young's modulus, and $\sigma_T$ is rock tensile strength. Abrasion incision rate scales inversely with $\sigma_T^2$ ($\propto \sigma_T^{-2}$):

- **Crystalline granite and gneiss (`>= 10–15+ MPa`):** High-tensile crystalline Front Range cores resist grain-scale abrasion by orders of magnitude relative to sedimentary strata.
- **Weak sandstone (`0.5–3.5 MPa`) and shale (`< 1–5 MPa`):** Low-tensile sedimentary units erode rapidly once exposed to saltating gravel bedload.
- **Joint-block plucking:** In fractured crystalline rock, hydraulic plucking of joint-bounded blocks outpaces grain-by-grain abrasion whenever block dimensions are small enough for flood shear stresses to mobilize (Whipple, Hancock & Anderson 2000).

## 2. Faults and fracture control

Tectonic fault zones and joint sets regulate rock mass cohesion, detachable block size, frost/chemical weathering depth, and valley alignment (Molnar, Anderson & Anderson 2007; Scott & Wohl 2019):

- **Cohesion and block size:** High fracture density along fault traces and shear zones lowers effective rock mass strength and subdivides crystalline bedrock into pluckable blocks.
- **Weathering and drainage steering:** Damaged fault corridors accelerate frost cracking and chemical weathering, creating erodible seams that steer canyon, gorge, and tributary valley incision across otherwise resistant granite massifs.

## 3. Regolith thickness and Front Range glacial till

Mobile soil and glacial deposits mantle the bedrock surface according to topographic slope, aspect, frost-cracking intensity, and Pinedale glacial history:

- **Exponential soil production:** Chemical and biotic bedrock conversion decays exponentially with overlying soil thickness $H$ (Heimsath et al. 1997).
- **Humped frost-cracking production:** In alpine periglacial zones, frost cracking peaks at intermediate cover thickness (`~0.3–0.8 m`) where moisture supply and sub-freezing temperature gradients coincide, yielding a humped regolith production curve (Anderson 2002).
- **Front Range observations, Pinedale glaciation, and soil stoniness (`SoilCobbleFractionFrac`):** Boulder Creek CZO / Gordon Gulch Front Range measurements record mobile regolith thicknesses of `0.44–1.10 m`, thinning on warm south-facing slopes (`0.3–0.5 m`) and thickening on cooler, moister north-facing slopes (`0.7–1.0+ m`). Valley floors and cirque basins preserve thicker unconsolidated Pinedale glacial till, lateral moraines, and outwash alluvium (Madole 1976). Volumetric rock-fragment stoniness (`SoilCobbleFractionFrac`, `5–35 cm` buried glacial-till and colluvial cobbles) varies systematically across those deposits: low (`~0.10–0.22`) in deep valley meadow alluvium, moderate-to-high (`~0.35–0.65`) in Pinedale glacial till and forested colluvial hillslopes, and very high (`~0.65–0.90`) on talus aprons and thin alpine ridge soils — governing digging resistance / rock-encounter probability when excavating soil as well as streambed cobble armoring.

## 4. Fluvial lag-boulder exhumation and bed shielding

Immobile hillslope- and till-derived boulders regulate steep mountain channel morphology and incision once fluvial erosion uncovers them (Montgomery & Buffington 1997; Wohl 2000; Church 2006; Shobe, Tucker & Anderson 2016):

- **10,000-year Holocene stream exhumation (Day-0 lag boulders):** Any deterministic `GeologyBuriedBoulder` (`0.45–1.25 m` radius embedded in glacial till or colluvium) whose crown has already been exposed by the 10,000-year Holocene fluvial carving (`RockiesGeologyField.ShouldExhume(boulder, carvedBedElev)` evaluated against `TerrainField.ElevationAt` vs. original pre-carve till surface) projects directly into `WorldCell` features (`FeatureKind.Boulder`) as a permanent stream/cutbank lag boulder from Day 0, deduplicated cleanly with `DynamicWaterField`.
- **Live bed shielding and form drag:** Exhumed boulders (`_geologyBoulders` in `DynamicWaterField`) raise local cell beds smoothly, shield underlying alluvium and bedrock from direct bedload impact (`_boulderLiftMeters > 0.04 m`), and extract flow momentum in the shallow-water solver. Deeply buried hillside boulders remain hidden underground until uncovered by player excavation or live fluvial scour.

## 5. Decoupled module contract

`RockiesGeologyField` exposes deterministic point queries and cell-indexed buried-boulder catalogs independent of shallow-water grid state:

- **`RockiesGeologySample` (`SampleAt(xMeters, zMeters)`):** Point record returning `BedrockElevMeters`, `RegolithSoilThicknessMeters` (`0.18–2.80 m`), `SurfaceElevMeters`, `RockTensileStrengthMpa` (`1.5–15.0 MPa`), `FractureWeaknessFrac` $\in [0, 1]$, `BedrockErodibilityFactor` (`(7.0 / sigma_T)^2 * (1 + 3.5 * FractureWeaknessFrac)`), `BaseGrainD50Meters` (`0.005–0.024 m`), `SoilCobbleFractionFrac` (`Fraction` in `[0.08, 0.92]`, `~0.10–0.22` in deep valley alluvium, `~0.35–0.65` in Pinedale till and colluvial hillslopes, `~0.65–0.90` on talus aprons and thin alpine ridges), and true 1:1 `ElevationAslMeters = ValleyDatumAslMeters + LocalElevationMeters` (`2,600–4,400 m` ASL across `2,650–2,850 m` valley floors up to `4,000–4,350+ m` 13er/14er summits with zero vertical compression).
- **`GeologyBuriedBoulder` catalog (`CollectBuriedBouldersInBounds`):** Deterministic spatial distribution across `64 m × 64 m` cells (`targetBuriedCount = 12` where `RegolithSoilThicknessMeters >= 0.55 m`; radius `0.45–1.25 m`, height `0.38–0.95 m`, burial depth `0.06–0.85 m`) carrying `Id`, `XMeters`, `ZMeters`, `BaseElevMeters`, `RadiusMeters`, `HeightMeters`, and `TopElevMeters`. `RockiesGeologyField.ShouldExhume(boulder, carvedBedElev)` triggers once 10,000-year Holocene incision (`WorldCells`) or live erosion/excavation (`DynamicWaterField`) lowers local bed elevation below `TopElevMeters - 0.10 m` (`0.10 m` crown exposure), projecting permanent stream/cutbank lag boulders from Day 0 and solid bed obstacles (`DynamicWaterBoulderObstacle`) inside active water blocks without duplication.

## 6. Terrain and scenario design choices

| Parameter / Component | Literature Bound or Reference | Chosen Value / Rule | Classification |
|---|---|---|---|
| Bedrock $\sigma_T$ spatial bands | Granite `>= 10–15+ MPa`; sandstone `0.5–3.5 MPa`; shale `< 1–5 MPa` (Sklar & Dietrich 2001, 2004) | `12.8–14.8 MPa` granite dike ribs (`~72%` of `180 m` cells), `~8.6–9.8 MPa` host biotite gneiss, weakened across fault traces into `[1.5, 15.0] MPa` | Terrain / scenario design choice |
| Fracture trace layout | Fault/joint control on cohesion & block size (Molnar et al. 2007; Scott & Wohl 2019) | Curved shear traces in `~65%` of `180 m` lithology cells elevating `FractureWeaknessFrac` and lowering $\sigma_T$ | Terrain design choice |
| Ridge vs. valley till depth clamps | `0.44–1.10 m` hillslope (`0.3–0.5 m` S vs. `0.7–1.0+ m` N); Pinedale valley till (Madole 1976) | Aspect-, slope-, curvature-, elevation-, and fracture-weighted hillslope regolith (`0.18–1.25 m`) plus valley-floor Pinedale till (`up to ~1.72 m`), total clamped to `0.18–2.80 m` | Terrain design choice |
| Soil stoniness (`SoilCobbleFractionFrac`) | Gordon Gulch CZO & Pinedale till profiles (Madole 1976; Wohl 2000) | Volumetric `5–35 cm` cobble fraction (`[0.08, 0.92]`): `~0.10–0.22` deep valley alluvium, `~0.35–0.65` Pinedale till & forested colluvium, `~0.65–0.90` talus aprons & thin alpine soils | Published Rockies regolith profile + `[D]` texture curve |
| True 1:1 Rockies vertical & horizontal scale | Colorado Front Range / Indian Peaks / RMNP relief & basin spacing | `ElevationAslMeters = ValleyDatumAslMeters + LocalElevationMeters` (`2,600–4,400 m` ASL; `2,650–2,850 m` valley floors, `3,450–3,550 m` treeline, `3,500–3,950 m` cirques, `4,000–4,350+ m` 13er/14er summits; `6–10 km` trunk valleys, `2–3.5 km` glacial tributaries, `1–2 km` wide × `200–450 m` deep cirques; `15°–38°` valley walls rising to `45°–75°` granite headwalls & arêtes) | Published Front Range geomorphology + `[D]` datum |
| Boulder exhumation threshold | Immobile till/lag blocks (Montgomery & Buffington 1997; Church 2006; Shobe et al. 2016) | Active once 10,000-yr Holocene stream carving (`WorldCells`) or live scour (`DynamicWaterField`) lowers bed below `TopElevMeters - 0.10 m` (`0.10 m` crown exposure), deduplicated cleanly | Numerical / terrain design choice |

## Primary sources

- Anderson, R. S. (2002). Modeling the tor-dotted crests, bedrock edges, and parabolic profiles of high alpine surfaces of the Wind River Range, Wyoming. *Geomorphology*, 46, 35–58.
- Church, M. (2006). Bed material transport and the morphology of alluvial river channels. *Annual Review of Earth and Planetary Sciences*, 34, 325–354.
- Heimsath, A. M., Dietrich, W. E., Nishiizumi, K., & Finkel, R. C. (1997). The soil production function and landscape equilibrium. *Nature*, 388, 358–361.
- Madole, R. F. (1976). Bog stratigraphy, radiocarbon dates, and Pinedale to Holocene glacial history in the Front Range, Colorado. *Journal of Research of the U.S. Geological Survey*, 4(2), 163–169.
- Molnar, P., Anderson, R. S., & Anderson, S. P. (2007). Tectonics, fracturing of rock, and erosion. *Journal of Geophysical Research: Earth Surface*, 112, F03014.
- Montgomery, D. R., & Buffington, J. M. (1997). Channel-reach morphology in mountain drainage basins. *GSA Bulletin*, 109(5), 596–611.
- Scott, D. N., & Wohl, E. E. (2019). Bedrock fracture orientation and its influence on stream channel morphology in the Colorado Front Range. *Earth Surface Processes and Landforms*, 44(1), 27–45.
- Shobe, C. M., Tucker, G. E., & Anderson, R. S. (2016). Hillslope-derived blocks retard river incision. *Geophysical Research Letters*, 43(10), 5070–5078.
- Sklar, L. S., & Dietrich, W. E. (2001). Sediment and rock strength controls on river incision into bedrock. *Geology*, 29(12), 1087–1090.
- Sklar, L. S., & Dietrich, W. E. (2004). A mechanistic model for river incision into bedrock by saltating bed load. *Water Resources Research*, 40, W06301 (with 2012 erratum).
- Whipple, K. X., Hancock, G. S., & Anderson, R. S. (2000). River incision into bedrock: Mechanics and relative efficacy of plucking, abrasion, and cavitation. *GSA Bulletin*, 112(3), 490–503.
- Wohl, E. (2000). *Mountain Rivers* (Water Resources Monograph 14). American Geophysical Union.
