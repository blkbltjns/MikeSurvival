# Vegetation & Ecohydrology — Design

Cell-based, time-evolving Rocky Mountain vegetation and two-way ecohydrology (`EcohydrologyField`) live in `MikeSurvival.Model` (`netstandard2.1`) and run directly on the **Unified Multi-Rate Watershed History Engine (`AdvanceUpstreamWatershedTo`, `watershed-streaming-design.md`)** from the **single shared `worldSeed`**. The entire system is **100% pure deterministic C# physics and ecology — with zero LLM calls anywhere** in world, watershed, or vegetation generation, placement, or evolution.

Every spatial grid in the engine nests in exact powers of two around one shared **`64 m` Unified Simulation Cell**:

`0.25 m` (`DynamicWater` cell) $\times 64 =$ `16 m` (`DynamicWater` block $=$ `Meso` cell) $\times 4 =$ **`64 m` (Unified Simulation Cell $=$ 1 Macro sub-cell $=$ 1 `LocalFluvial` tile $=$ 1 Ecohydrology cell $=$ 1 Godot `TerrainStreamer3D` render batch, `4,096 m²` / `0.4096 ha`)** $\times 16 =$ **`1,024 m` (Macro cell centered on `[-512, +512)`, `sub0 = cell * 16 - 8`)** $\times 3 =$ **`3,072 m` (`MesoDrainageTile` / `HydrologyField` centered on `[-1536, +1536)`)**.

Individual trees, saplings, standing dead snags, fallen logs, and woody shrub patches are **born, compete, grow, and die throughout cell history** via a spatially explicit individual-based forest gap model (JABOWA / FORET / SORTIE-ND; Botkin et al. 1972; Shugart & West 1977; Pacala et al. 1996) owned directly by each Tier-1 `64 m` cell, coupled to a continuous herbaceous understory (`MeadowGrass`). Plants and water form a closed, mass-conserving two-way feedback loop: every stem responds to Beer–Lambert sunlight from neighboring crowns, thermal growing degree-days, `2 m` regolith depth (`hReg`), persisted `SoilSaturationFrac`, water-table depth (`z_wt`), wind exposure, and root-zone water competition — while simultaneously intercepting rain and snow, shading snowmelt, attenuating sub-canopy wind, extracting soil moisture via Jarvis–Stewart / Penman–Monteith transpiration directly from `SoilSaturationFrac`, and reinforcing stream banks with riparian root cohesion.

Every physical quantity, flux, conductance, biomass density, stem dimension, timestamp, and area ratio composes strictly through `MikeSurvival.Units` typed structs with zero bare `double`/`float` declarations and zero `.ToDisplayDouble()` calls inside model physics.

---

## 1. Plant guilds and typed ecohydrology units

### Colorado Front Range plant guilds (Peet 1981)

Six functional plant guilds span the Colorado Front Range montane-to-alpine elevation and moisture gradient (`2,820–3,820 m` ASL; Peet 1981; Barry 1973), organized into three vertical light-competition strata (`Overstory`, `Shrub`, `Herbaceous`) and rendered directly from each `64 m` cell onto existing shell assets (`godot/WildernessAssets.cs`):

| Guild (`PlantGuild`) | Representative Rockies taxa | Stratum & representation | Elevation & moisture niche (Peet 1981) | Max $\mathrm{LAI}$ / winter $\mathrm{LAI}_w$ | Light $k_g$ | Max root depth $d_{\text{root,max}}$ | Render feature & shell asset family |
|---|---|---|---|---|---|---|---|
| `SubalpineConifer` | *Picea engelmannii*, *Abies lasiocarpa* (Engelmann spruce / subalpine fir) | `Overstory` (`EcoTree`) | Cool moist subalpine (`~2,980–3,550 m` ASL; lower on shaded N/NE slopes; krummholz `3,400–3,600 m` `[D]`); shade-tolerant climax | `6.0` / `6.0` (evergreen) | `0.48` | `1.10 m` | `FeatureKind.ConiferTree` (`conifer_0..2.glb`, `ph_fir_tree_01.glb`, `fir_sapling.glb`, `pine_tree_1_snag.glb`) |
| `MontanePine` | *Pinus contorta*, *Pinus ponderosa*, *Pinus flexilis* (lodgepole / ponderosa / limber pine) | `Overstory` (`EcoTree`) | Warm dry montane–subalpine & S/W slopes (`~2,820–3,420 m` ASL; limber pine on rocky crests to `3,520 m` `[D]`); shade-intolerant, drought-hardy, hypoxia-intolerant | `4.2` / `4.2` (evergreen) | `0.45` | `1.50 m` | `FeatureKind.ConiferTree` (`ph_pine_tree_01.glb`, open-crowned conifer variants, `pine_tree_1_snag.glb`) |
| `QuakingAspen` | *Populus tremuloides* (Colorado quaking aspen) | `Overstory` (`EcoTree`) | Moist montane–lower-subalpine benches, draws & sunlit gaps (`~2,820–3,280 m` ASL, slope `< 24%`, $h_{\text{reg}} \ge 0.45\text{ m}$); clonal root-suckering, shade-intolerant deciduous | `4.5` / `0.35` (branch area `[D]`) | `0.54` | `1.20 m` | `FeatureKind.DeciduousTree` (`colorado_aspen/aspen_0..1.glb`) |
| `RiparianShrub` | *Salix planifolia*, *Salix drummondiana*, *Alnus incana* (willow / thinleaf alder) | `Shrub` (`EcoShrubPatch`) | Perennial creek banks, Dunne seepage flats & tarn shores (`2,820–3,550 m` ASL, $S_{\text{sat}} \ge 0.55$, $z_{\text{wt}} \le 0.70\text{ m}$ `[D]`); hypoxia-tolerant phreatophyte, high root cohesion | `3.8` / `0.45` (stem area `[D]`) | `0.58` | `0.95 m` | `FeatureKind.BrushPatch` (`shrub_02.gltf`, riparian `wild_rooibos_bush` / `shrub_sorrel_01` variants) |
| `DryShrub` | *Artemisia tridentata*, *Ribes cereum*, *Juniperus communis* (sagebrush / currant / juniper) | `Shrub` (`EcoShrubPatch`) | Sunny dry S/W montane slopes, rocky clearings & open pine savannas (`2,820–3,350 m` ASL, low–moderate $S_{\text{sat}}$, hypoxia-intolerant) | `2.2` / `1.40` (semi-evergreen `[D]`) | `0.52` | `1.20 m` | `FeatureKind.BrushPatch` (`wild_rooibos_bush_1k.gltf`, dry `shrub_02.gltf` variants) |
| `MeadowGrass` | *Festuca*, *Deschampsia*, *Kobresia*, *Lupinus*, *Castilleja*, *Arnica* (grasses, sedges & wildflowers) | `Herbaceous` (continuous cell pool) | Sunlit valley meadows, aspen/pine understories & alpine tundra (`2,820–3,780 m` ASL, $h_{\text{reg}} \ge 0.10\text{ m}$, slope `< 34%`); suppressed under dense conifer shade | `3.2` / `0.25` (cured litter `[D]`) | `0.62` | `0.35 m` | Deterministic ground scatter (`colorado_grass/grass_0..2.glb`, `grass_medium_02.gltf`, `shrub_sorrel_01_1k.gltf`, `colorado_wildflowers/*.glb`) |

### Typed ecohydrology units (`MikeSurvival.Units`)

Ecohydrology reuses existing typed dimensions (`Meter`, `AreaM2`, `VolumeM3`, `MassKg`, `DensityKgPerM3`, `SpeedMps`, `TempC`, `PressureKpa` for vapor pressure / VPD / root cohesion $c_r$, `IrradianceWPerM2`, `PrecipRateMmPerHour`, `AngleRad`, `ChannelSlope`, `GradePct`, signed `WorldTimeSeconds`, non-negative `WorldSeconds`/`WorldHours`/`WorldYears`, and `Fraction`) and defines eight ecohydrology `[Unit]` structs in `src/MikeSurvival.Units/Units.cs`:

| Type | Physical dimension | Domain guard & typed composition |
|---|---|---|
| `LeafAreaIndex` | Projected one-sided leaf area per ground area ($\text{m}^2_{\text{leaf}}\,\text{m}^{-2}_{\text{ground}}$) | Finite, $\ge 0$; constructed via `LeafAreaIndex.FromCanopyArea(AreaM2 leafArea, AreaM2 groundArea)` (keeping `AreaM2 / AreaM2 -> Fraction`) and `BiomassKgPerM2 * SpecificLeafAreaM2PerKg -> LeafAreaIndex` |
| `BiomassKgPerM2` | Dry phytomass areal density ($\text{kg}\,\text{m}^{-2}$) | Finite, $\ge 0$; `BiomassKgPerM2 * AreaM2 -> MassKg` |
| `SpecificLeafAreaM2PerKg` | Specific leaf area $\mathrm{SLA}$ ($\text{m}^2\,\text{kg}^{-1}$) | Finite, $> 0$; converts herbaceous/foliage mass to `LeafAreaIndex` |
| `ConductanceMps` | Stomatal, canopy, and aerodynamic vapor conductance $g_s, g_c, g_a$ ($\text{m}\,\text{s}^{-1}$) | Finite, $\ge 0$; `ConductanceMps / ConductanceMps -> Fraction` |
| `VaporPressureSlopeKpaPerC` | Saturation vapor-pressure slope $\Delta = de_s/dT$ and psychrometric constant $\gamma$ ($\text{kPa}\,^\circ\text{C}^{-1}$) | Finite, $> 0$; enforces dimensional closure in Penman–Monteith |
| `StemsPerHectare` | Stand stem density $N$ ($\text{ha}^{-1}$) | Finite, $\ge 0$; derived directly from live `EcoTree` count / `0.4096 ha` |
| `DegreeDaysC` | Accumulated thermal growing degree-days $\mathrm{GDD}$ / chill-days ($^\circ\text{C}\cdot\text{d}$) | Finite, $\ge 0$; governs budburst, leaf-out, and frost dormancy |
| `BiomassRateKgPerM2PerDay` | Net primary production, respiration, and turnover flux ($\text{kg}\,\text{m}^{-2}\,\text{d}^{-1}$) | Finite signed; `BiomassRateKgPerM2PerDay * WorldSeconds -> BiomassKgPerM2` |

---

## 2. Unified `64 m` cell state, overlap-apron spin-up, and direct shell rendering

### Single-source mutable state ownership on Tier 1 (`MacroWatershedGrid` `64 m` sub-cells)

Consistent with `watershed-streaming-design.md` §1, **Tier 1 (`MacroWatershedGrid`, `1,024 m` macro-cells centered on `[-512, +512)` with `16 × 16` `64 m` sub-cells)** is the sole authoritative owner of all mutable temporal watershed and ecohydrology state — including every individual living tree, sapling, standing dead snag, fallen log, woody shrub patch, deterministic geological rock/overhang landmark, and persisted player structure/felling edit. Each `64 m` sub-cell `(subX, subZ)` spans exact `0`-aligned `[subX * 64, (subX + 1) * 64)` (`Area = 4,096 m² = 0.4096 ha`), aligning 1:1 with `LocalFluvialErosionField` tiles and Godot `TerrainStreamer3D` render batches with exact power-of-two cross-tier alignment and zero misaligned seams. A forested `64 m` cell holds only `~40–135` mature trees and saplings alongside `~15–50` shrub patches and `~5–20` fallen logs.

Each Tier-1 `64 m` sub-cell (`EcohydrologySubCellState`) owns its own per-sub-cell signed simulation timestamp **`LastUpdatedWorldTime` (`WorldTimeSeconds`)** (`256 × 8 B = 2 KB` per `1,024 m` macro-cell) — because a `1,024 m` macro-cell straddling a mountain divide spans two or more distinct watersheds, whereas at the `64 m` sub-cell level D8 drainage partitions space into **strictly disjoint** sub-basins (each `64 m` sub-cell has one unique steepest-descent outlet, guaranteeing zero overlap, zero double-stepping, and zero cross-divide coupling). Each `64 m` sub-cell stores:

- **Individual living trees, saplings, and standing dead snags (`EcoTree[]`, canonical `StableId`-sorted):**
  - `ulong StableId` — globally unique deterministic key derived from `(worldSeed, birthYear, microTileX, microTileZ, birthSlot)`.
  - `PlantGuild Guild` (`SubalpineConifer`, `MontanePine`, `QuakingAspen`).
  - `Meter XMeters`, `Meter ZMeters` — exact world stem coordinates grounded on `2 m` terrain.
  - `Meter DbhMeters` ($D$ at `1.37 m` breast height), `Meter HeightMeters` ($H$), `Meter CrownRadiusMeters` ($R_c$).
  - `AreaM2 LeafAreaM2` ($A_{\text{leaf},i}$, zero on dead snags) and `MassKg WoodyBiomassKg` ($M_{\text{wood},i}$).
  - `WorldYears AgeYears`, `Fraction DeadnessFrac` (`0` healthy $\to$ `1` standing snag), `WorldYears YearsSinceDeath`, `Fraction LeanFrac`, `AngleRad YawRad`.
- **Individual fallen logs and player-felled stumps (`EcoFallenLog[]`, `EcoStump[]`):**
  - `EcoFallenLog`: `StableId`, `Guild`, `XMeters`, `ZMeters`, `LengthMeters`, `RadiusMeters`, `FallYawRad` (downwind/downslope biased), `Fraction DecayFrac` $\in [0, 1]$, `MassKg DryFuelKg`, `MassKg DampFuelKg`. Naturally spawned when a standing snag topples, windthrow uproots a live tree, or the survivor fells a tree.
  - `EcoStump`: `StableId`, `Guild`, `XMeters`, `ZMeters`, `DbhMeters`, `WorldTimeSeconds FelledAtWorldTime`, `Fraction RootDecayFrac` (tracks post-felling root-cohesion decay and aspen clonal sucker activation).
- **Individual woody shrub patches (`EcoShrubPatch[]`):**
  - `StableId`, `PlantGuild Guild` (`RiparianShrub`, `DryShrub`), `XMeters`, `ZMeters`, `CrownRadiusMeters`, `HeightMeters`, `AreaM2 LeafAreaM2`, `WorldYears AgeYears`, `Fraction DeadnessFrac`.
- **Continuous herbaceous pool (`MeadowGrass`) & exact aggregated canopy scalars:**
  - `BiomassKgPerM2 GrassLiveBiomass`, `BiomassKgPerM2 GrassCuredBiomass`, `Fraction GrassCuringFrac` $\in [0, 1]$, `LeafAreaIndex GrassLai`.
  - Exact cell-aggregated guild readouts recomputed directly from the owned individuals (single source of truth, zero dual-model drift):
    $$\mathrm{LAI}_g = \frac{\sum_{i \in g} A_{\text{leaf},i}}{A_{\text{cell}}}, \qquad A_{\text{cell}} = 4{,}096\text{ m}^2$$
    alongside guild `StemsPerHectare`, `MeanHeightMeters`, `EffectiveRootDepthMeters`, `PhenologyFrac` $\in [0, 1]$, and `DroughtStressFrac` $\in [0, 1]$, plus far-ring convenience readouts `ConiferLai` (`SubalpineConifer + MontanePine`) and `AspenLai` (`QuakingAspen`).
- **Shared canopy water, thermal clock, revision, and spin-up snapshot:**
  - `Meter CanopyLiquidWaterMeters` ($W_{c,\text{liq}}$) and `Meter CanopySnowSweMeters` ($W_{c,\text{snow}}$).
  - `DegreeDaysC GrowingDegreeDays` ($\mathrm{GDD}_5$), `DegreeDaysC ChillDays`, and `WorldSeconds DaysSinceRain` (driving Ritchie 1972 Stage-2 bare-soil surface crusting).
  - `int CellFeatureRevision` — monotonic per-cell revision counter incremented on tree birth/death/fall, windthrow, seasonal phenology threshold crossing, player felling, or structure placement so `TerrainStreamer3D` refreshes affected `64 m` batches.
  - `EcoSpinupBaseline` — immutable snapshot of the cell's settled `t_water_year_start` (`Oct 1`) individual population and herbaceous state so backward calendar jumps restore cleanly and replay identically.

### Seam-free, discovery-order-invariant `96 m × 96 m` overlap-apron spin-up

To eliminate border corridors and cross-border trunk collisions without cascading neighbor loads or violating discovery-order invariance, each `64 m` cell `(subX, subZ)` executes its `300 yr` JABOWA/FORET/SORTIE-ND ecological spin-up over a **local `96 m × 96 m` window (`64 m` core `[subX * 64, (subX + 1) * 64)` + `16 m` deterministic overlap apron on all 4 sides — `3×–5×` wider than any conifer crown radius)**:

1. **World-aligned `16 m` germination micro-tiles (Tier 1/2 fast-path):** Candidate germination events inside the `96 m × 96 m` window (`6 × 6` micro-tiles of `16 m × 16 m`) are generated deterministically from signed global micro-tile coordinates `(mx, mz)` via `(worldSeed, year, mx, mz, slotIdx)` and processed in strict canonical global `(worldZ, worldX)` order. Adjacent `64 m` cells share a full `32 m` overlap band (`2` micro-tiles wide) containing identical germination candidates, elevation (`zPostMacro + mesoValleyDelta`), `RockiesGeologyField` regolith depth (`hReg`), aspect, horizon shade (`f_hor`), and wind exposure. Dry cells (`~77–90%` outside `MesoDrainageTile`'s `32 m` `mesoChannel` corridor `gatePad`) read Tier 1/2 + `RockiesGeologyField` directly with zero `2 m` `LocalFluvialErosionField` invocation; wet corridor cells evaluate deterministic `mesoChannel` / `IsClearOfFluvialChannel` exclusion strictly on channel-intersecting cells.
2. **Core-only commit & seam trunk tie-break:** After the `60 × 5 yr` spin-up completes, the cell commits **strictly** those trees, saplings, snags, fallen logs (keyed by trunk/root base), stumps, and shrub patches whose root `(x, z)` lies inside `[subX * 64, (subX + 1) * 64)`. For any rare stem within `0.9 m` of a `64 m` border, a canonical `StableId` priority check against committed adjacent-cell `EcoSpinupBaseline` stems within `0.9 m` across the seam guarantees zero trunk-overlap violations across cell boundaries.
3. **Strict $O(1)$ bounded locality, `Parallel.For` safety, & distant-cell compaction:** Because spin-up reads only discovery-order-invariant topography/geology/climate/D8 wetness over the `96 m` window and never mutates neighbor cells, all `256` `64 m` cells of a `1,024 m` macro-cell execute independently in `Parallel.For` — guaranteeing **zero infinite cascade, 100% thread-order invariance, and 100% bit-exact discovery-order invariance**. For distant upstream macro-cells outside the active render horizon, post-spin-up compaction retains only the `~120 B`/cell (`~32 KB` per `1,024 m` macro-cell) aggregated ecohydrology summary (`LAI_g`, `MeanHeight`, `EffectiveRootDepth`, `RootCohesion`, `GrassBiomass`, canopy water/snow, `GDD`/`ChillDays`) and releases raw `EcoTree[]`/`EcoShrubPatch[]`/`EcoFallenLog[]` arrays until the cell enters render range, where bit-identical arrays re-materialize deterministically from `worldSeed` on demand.
4. **Lockstep per-sub-cell watershed-batch coupling & symmetric `64 m` ridge-divide halos in Regime 2:** `AdvanceUpstreamWatershedTo` traces **strictly the disjoint upstream `64 m` sub-cells** belonging to the queried watershed and advances them **in lockstep per canonical time tick** (`for each tick t_k -> t_{k+1}`: step all sub-cells in the batch together in canonical topological / `(worldSubZ, worldSubX)` order rather than advancing one cell days or weeks ahead of its neighbors). Sub-cells on the opposite side of a ridge divide — even inside the same `1,024 m` macro-cell — remain untouched at their own `LastUpdatedWorldTime` until their own watershed is queried. Across all **internal** shared `64 m` borders inside the lockstep watershed batch (including across internal `1,024 m` macro-cell boundaries), neighboring sub-cells exchange live water, lateral Darcy seepage, pond backwater, canopy shading, root-zone competition, seed/clonal dispersal, and player tree-felling gaps directly on every tick (while sparse `OutflowHydrographRing` buffers allocate lazily only on `64 m` async frontier edges where `LastUpdatedWorldTime[rec] < targetTime` and release back to the pool once `rec` catches up to lockstep). Across any **`64 m` ridge-divide seam** separating two sub-cells in different watersheds (zero water crosses a divide by definition) and across any `64 m` async-timestamp frontier seam, both sides resolve any `<= 16 m` crown overlap straddling the seam symmetrically from `worldSeed` (`EcoSpinupBaseline` modulated by shared pure $O(1)$ seasonal phenology, pure $O(1)$ deterministic storm windthrow `(worldSeed, StableId, day)`, and persisted player felling stamps `<= t_k`), keeping discovery-order invariance 100% bit-exact.

### Direct cell feature view and shell rendering (`TerrainStreamer3D`)

There is no separate chunk-spawning layer, no visit-time hash-scatter tree spawner, no `ForestStand`/`ForestClearing` expander, and zero LLM world authoring:

- **Unified cell read/mutation API (`GetCellFeatures(subX, subZ)` + `CellFeatureRevision`):** Each `64 m` cell exposes its real history-grown `EcoTree`, `EcoShrubPatch`, `EcoFallenLog`, and `EcoStump` records — including explicit `PlantGuild Guild` per feature plus cell-level per-guild `PhenologyFrac` and `GrassCuringFrac` — alongside deterministic geological boulders/overhangs (`RockiesGeologyField`), trail cairns, and persisted player structures directly to `MicroShelterField`, `TerrainWorld`, `SnowpackPhysics`, and Godot `TerrainStreamer3D`. Direct cell mutation hooks support player felling, brush clearing, structure placement, and deterministic test fixtures.
- **1:1 Godot `TerrainStreamer3D` batching, species/phenology rendering & far-ring impostors:** `TerrainStreamer3D` keeps its GPU `64 m` LOD, `MultiMesh` batching, and frustum culling as a pure rendering projection of the `64 m` simulation cell keyed by `(CellFeatureRevision, BedRevision, CarveRevision, WaterStageRevision)`. Explicit `PlantGuild` selects exact species meshes (`ph_pine_tree_01` vs. `ph_fir_tree_01`, willow vs. sagebrush), `PhenologyFrac` / `GrassCuringFrac` drive autumn aspen gold and summer grass curing shaders, and distant far-ring tree impostors read each `64 m` cell's emergent `ConiferLai` and `AspenLai` directly so mountain treelines, north/south aspect contrasts, and aspen groves match 1:1 with the real history-grown trees encountered up close.
- **Herbaceous & wildflower scatter:** `TerrainStreamer3D` renders deterministic `colorado_grass`, `grass_medium_02`, `shrub_sorrel_01`, and `colorado_wildflowers` tufts seeded strictly from `(worldSeed, worldGridX, worldGridZ)` with density, height, and green-to-gold curing color driven directly by the `64 m` cell's `MeadowGrass` live/cured biomass, `GrassCuringFrac`, `2 m` `hReg` and `SoilSaturationFrac`, and the exact Beer–Lambert shade cast by the cell's real `EcoTree` and `EcoShrubPatch` crowns (leaving pine-needle duff in dense conifer drip-zones where $\tau_{\text{local}} < 0.30$ `[D]`).

---

## 3. Two-way hydrology ↔ vegetation coupling (exact equations)

### A. Environment → Plants (individual-based JABOWA / FORET / SORTIE-ND & BIOME-BGC)

#### 1. 40°N solar irradiance, topographic horizon shading, and 3D neighbor-crown Beer–Lambert light

Open-sky terrain irradiance $I_0$ (`IrradianceWPerM2`) comes from `RockiesWeatherModel`'s `40°N` slope-aspect radiation model (`weather-design.md` §3) multiplied by deterministic 8-azimuth topographic horizon shading $f_{\text{hor}}$ (`d_hor <= 800 m` `[D]`, Dozier & Frew 1990) evaluated on `RawElevationAt + CarvedBedDeltaMeters`.

Within the `96 m × 96 m` spin-up window (and live `64 m` cells + neighbor crown halo), every taller neighbor tree or shrub $j$ ($H_j > H_i$) within horizontal competition radius $R_{\text{comp}} = 10.0\text{ m}$ `[D]` casts Beer–Lambert shade **northward** onto tree, sapling, or shrub $i$ from the `40°N` peak growing-season midday sun in the south (`~67°` June–July midday solar elevation, $\cot 67^\circ \approx 0.42$, northward shadow projection $z_{j,\text{proj}} = z_j - 0.42\,(H_j - H_i)$ in `-Z = North, +Z = South` coordinates `[D]`, keeping max shadow reach `~12.4 m < 16 m` strictly inside the overlap apron; Pacala et al. 1996; Canham et al. 2004):

$$\mathrm{LAI}_{\text{above},i} = \sum_{\substack{j \ne i,\ H_j > H_i \\ d(i, j_{\text{proj}}) < R_{c,j} + R_{c,i}}} w_{\text{ov}}(i, j)\,\frac{A_{\text{leaf},j}}{\pi R_{c,j}^2}, \qquad \mathrm{AL}_i = \exp\!\left(-k_{\text{eff}}\,\mathrm{LAI}_{\text{above},i}\right)$$

Because the shadow-alignment condition $z_j - 0.42\,(H_j - H_i) = z_i$ is algebraically identical to $(x_j, z_j - 0.42\,H_j) = (x_i, z_i - 0.42\,H_i)$, the solver evaluates exact $O(N)$ neighbor-crown shading by bucket-sorting stems tallest-to-shortest (`32` height bins `[D]`) onto a padded `4 m` L1-resident sun-sheared grid (`28 × 31` cells) paired with a padded `8 m` `3 × 3` Hegyi crowding grid (`14 × 14`) and a `4 m` trunk-occupancy grid for exact Euclidean `0.90 m` trunk exclusion. Individual light growth efficiency $f_{L,g}(\mathrm{AL}_i)$ follows Botkin et al. (1972) and Pacala et al. (1996):

- **Shade-tolerant climax (`SubalpineConifer`):** $f_L = \mathrm{clamp}\!\left(1 - \exp(-4.64\,(\mathrm{AL}_i - 0.05)),\ 0,\ 1\right)$ (persists and grows beneath aspen/pine canopies, driving Front Range succession).
- **Shade-intolerant pioneer (`MontanePine`, `QuakingAspen`, `DryShrub`, `RiparianShrub`):** $f_L = \mathrm{clamp}\!\left(2.24\,(1 - \exp(-1.136\,(\mathrm{AL}_i - 0.08))),\ 0,\ 1\right)$ (requires sunlit slopes or canopy gaps).

At the `64 m` cell surface, total Beer–Lambert transmittance reaching `MeadowGrass` and snowpack ($\tau_{\text{canopy}}$) and woody-only transmittance governing pioneer sapling gap recruitment ($\tau_{\text{woody}}$) are:

$$\tau_{\text{canopy}} = \exp\!\left(-\sum_{g=1}^{6} k_g\,\mathrm{LAI}_g\right), \qquad \tau_{\text{woody}} = \exp\!\left(-\sum_{g \in \text{woody}} k_g\,\mathrm{LAI}_g\right), \qquad I_{\text{ground}} = \tau_{\text{canopy}}\,I_0$$

Under a closed subalpine conifer stand ($\mathrm{LAI} \approx 3.0$, $k = 0.48$), $\tau_{\text{canopy}} = e^{-1.44} \approx 0.237$, emergently reproducing Musselman et al. (2008) subalpine conifer transmittance (`0.15–0.30`, `weather-design.md` §5).

#### 2. Thermal response, growing degree-days (`GDD_5`), frost, and alpine treeline

- **Thermal growth response ($f_{T,g}$):** Beta-bell response over air temperature $T_a$ (`TempC`; Running & Coughlan 1988):
  $$f_{T,g}(T_a) = \mathrm{clamp}\!\left(\frac{(T_a - T_{\min,g})(T_{\max,g} - T_a)}{(T_{\text{opt},g} - T_{\min,g})(T_{\max,g} - T_{\text{opt},g})},\ 0,\ 1\right)$$
  with Colorado Front Range cardinal temperatures (`SubalpineConifer`: `-2 / 11.5 / 21 °C`; `MontanePine`: `0 / 18 / 35 °C`; `QuakingAspen`: `2 / 17.5 / 32 °C`; `RiparianShrub`: `1 / 16 / 32 °C`; `DryShrub`: `1 / 20 / 37 °C`; `MeadowGrass`: `-1 / 15 / 32 °C` `[D]`, Peet 1981; Monson et al. 2002; Knowles et al. 2015).
- **Alpine timberline & `GDD_5` envelope (Körner 1998, 2012):** Annual $\mathrm{GDD}_5 = \sum \max(0, T_{\text{day}} - 5\,^\circ\text{C})$ (`DegreeDaysC`) tracks the global `~6–7 °C` growing-season treeline isotherm. Across $\mathrm{GDD}_5 \in [420, 240]\,^\circ\text{C}\cdot\text{d}$ `[D]`, tree height ceiling $H_{\max,g}$ and radial growth taper smoothly into dwarfed krummholz and reach zero above alpine treeline, leaving cold-hardy `MeadowGrass` tundra (`GDD_5 >= 120 °C·d` `[D]`).
- **Frost sensitivity:** Hard frost ($T_{\min} < -4.0\,^\circ\text{C}$ `[D]`) after budburst or post-solstice (`DOY > 235` `[D]`) triggers deciduous foliage scorch / rapid autumn abscission (`QuakingAspen`, `RiparianShrub`).

#### 3. Root-zone soil moisture (`SoilSaturationFrac`), water table ($z_{\text{wt}}$), and regolith depth ($h_{\text{reg}}$)

Using the watershed's persisted sandy-loam pore properties (`watershed-carving-design.md` §2; Rawls et al. 1983: $\theta_e = 0.412$, field capacity $\theta_{\text{fc}} = 0.207 \Rightarrow S_{\text{fc}} = 0.502$, wilting point $\theta_{\text{wp}} = 0.095 \Rightarrow S_{\text{wp}} = 0.231$), persisted `SoilSaturationFrac` $S_{\text{sat}} = \mathrm{clamp}(S_{\text{sub}} / (\theta_e\,h_{\text{reg}}), 0, 1)$ determines water-table depth below ground:

$$z_{\text{wt}} = h_{\text{reg}}\,\left(1 - \mathrm{clamp}\!\left(\frac{S_{\text{sat}} - S_{\text{fc}}}{1 - S_{\text{fc}}},\ 0,\ 1\right)\right)$$

Each guild responds via a **two-sided Feddes (1978) / Naumburg et al. (2005) moisture-and-hypoxia factor** $f_{\theta,g} = f_{\text{dry},g}(S_{\text{sat}}, h_{\text{reg}}) \cdot f_{\text{anox},g}(S_{\text{sat}}, z_{\text{wt}})$:

- **Drought and shallow-soil limitation:**
  $$f_{\text{dry},g} = \mathrm{clamp}\!\left(\frac{S_{\text{sat}} - S_{\text{wp},g}}{S_{\text{opt},g} - S_{\text{wp},g}},\ 0,\ 1\right) \cdot \mathrm{clamp}\!\left(\frac{h_{\text{reg}}}{d_{\text{min,soil},g}},\ 0,\ 1\right)$$
  with xeric `MontanePine` (`S_wp = 0.18, S_opt = 0.38`) / `DryShrub` / `MeadowGrass`, mesic `SubalpineConifer` (`S_wp = 0.34, S_opt = 0.56`) and `QuakingAspen` (`S_wp = 0.36, S_opt = 0.64`), and phreatophytic `RiparianShrub` (`S_sat >= 0.45`, `S_opt = 0.72` `[D]`, $z_{\text{wt}} \le 0.70\text{ m}$).
- **Waterlogging / root hypoxia:**
  $$f_{\text{anox},g} = 1 - \mathrm{SmoothStep}\!\left(S_{\text{anox0},g},\ S_{\text{anox1},g},\ S_{\text{sat}}\right)$$
  suppressing `MontanePine` and `DryShrub` in wet draws (`[0.58, 0.76]` `[D]`), restricting `SubalpineConifer` in poorly drained flats (`[0.74, 0.87]` `[D]`), tolerating moist benches for `QuakingAspen` (`[0.90, 0.99]` `[D]`), and leaving aerenchymatous `RiparianShrub` (`[0.97, 1.00]`) and wet-sedge `MeadowGrass` (`[0.95, 1.00]`) thriving along perennial stream banks and Dunne springs.
- **Root-zone water competition:** Extractable soil water within guild $g$'s effective root depth $d_{\text{root,eff},g} = \min(d_{\text{root,max},g}, h_{\text{reg}})$ is $W_{\text{avail},g} = \theta_e\,\max(0, S_{\text{sat}} - S_{\text{wp},g})\,d_{\text{root,eff},g}$. Whenever multi-guild transpiration demand exceeds $W_{\text{avail}}$, actual uptake prorates by root-weighted conductance share so `SoilSaturationFrac` never drops below $S_{\text{wp}}$ and deep-rooted trees outcompete shallow grass during summer drought.

#### 4. Individual DBH growth, allometry, self-thinning, windthrow, and snag/log turnover

1. **Individual DBH growth (JABOWA / FORET; Botkin et al. 1972; Shugart & West 1977):**
   $$\frac{dD_i}{dt} = \frac{G_g\,D_i\,\left(1 - \dfrac{D_i\,H_i}{D_{\max,g}\,H_{\max,g}}\right)}{2.74 + 3\,b_{2,g}\,D_i - 4\,b_{3,g}\,D_i^2} \cdot f_{L,g}(\mathrm{AL}_i) \cdot f_{T,g}(T) \cdot f_{\theta,g}(S_{\text{sat}}, h_{\text{reg}}) \cdot f_{\text{crowd},i}$$
   in SI `Meter`/`WorldYears` dimensions ($D_i, H_i, D_{\max,g}, H_{\max,g}$ in `Meter`, $b_2 = 2(H_{\max} - 1.37)/D_{\max}$ dimensionless, $b_3 = (H_{\max} - 1.37)/D_{\max}^2$ in $\text{m}^{-1}$, $G_g$ in `m/yr`: `2.05` `SubalpineConifer`, `1.85` `MontanePine`, `2.40` `QuakingAspen` `[D]`, and $H_i = 1.37 + b_{2,g} D_i - b_{3,g} D_i^2$ scaled by treeline/wind krummholz factor), where $f_{\text{crowd},i} = \exp(-\gamma_c\,\mathrm{CI}_i)$ (`gamma_c = 0.22` spruce–fir, `0.34` pine, `0.24` aspen `[D]`) applies local Hegyi (1974) / Reineke (1933) SDI root-and-crown crowding ($\mathrm{CI}_i = \sum_{j \in R_{\text{comp}}} (D_j / D_i)/(d_{ij} + 0.5\text{ m})$), emergently enforcing Yoda (1963) $-3/2$ self-thinning (`SDI_max ≈ 1,480` spruce–fir, `1,150` pine, `1,100` aspen; Long 1985).
2. **Pipe-model leaf area & Jenkins woody biomass (Shinozaki et al. 1964; Jenkins et al. 2003):**
   $$R_{c,i} = c_{r,g}\,D_i^{\beta_g}, \qquad A_{\text{leaf},i} = \alpha_{L,g}\,D_i^{1.75}\,(1 - \text{Deadness}_i)\,f_{\text{phen},g}, \qquad M_{\text{wood},i} = \exp\!\left(\beta_{0,g} + \beta_{1,g}\ln D_{\text{cm},i}\right)$$
   with pipe-model leaf-area coefficients $\alpha_{L,g}$ (`1,450` `SubalpineConifer`, `780` `MontanePine`, `1,050` `QuakingAspen` `[D]`), shrub patch leaf area $A_{\text{leaf},p} = \pi R_{c,p}^2\,\mathrm{LAI}_{\text{patch},g}$ (`4.0` `RiparianShrub`, `2.4` `DryShrub` `[D]`), and dimensionless centimeter ratio $D_{\text{cm},i} = D_i / \text{Meter.Create}(0.01)$ (`Fraction`) feeding Jenkins et al. (2003) woody mass, yielding exact per-tree leaf area, crown radius (shared with `SnowpackPhysics` canopy wells), and harvestable fuel mass (`MassKg`).
3. **Deterministic germination & clonal suckering:** At each spin-up cohort step (`5 yr`) and each growing-season recruitment tick, deterministic candidate sites keyed by `(worldSeed, year, mx, mz, slotIdx)` test `2 m` local eligibility: `hReg >= d_min_soil`, slope `< max_slope`, `!IsTrailAt`, rock-landmark clearance, `IsClearOfFluvialChannel(x, z, rootClearance)` for upland woody guilds (vs. wet bank `WaterDepth <= 0.05 m` & `WetnessFrac >= 0.25 || SoilSaturationFrac >= 0.55` for `RiparianShrub`), minimum sapling trunk separation (`0.9 m` `[D]`), and woody-canopy Beer–Lambert available light $\tau_{\text{woody}}$ / $\mathrm{AL}_{\text{woody}}$ (`>= 0.35` for shade-intolerant aspen/pine gaps so dense clear-cut `MeadowGrass` never blocks pioneer saplings, `>= 0.12` for shade-tolerant spruce/fir `[D]`). Living or recently felled `QuakingAspen` additionally trigger deterministic clonal root-sucker candidates `1.25–1.90 m` around parent stems when gap light $\mathrm{AL}_{\text{woody}} \ge 0.30$ `[D]`.
4. **Herbaceous BIOME-BGC carbon balance (Running & Coughlan 1988):** `MeadowGrass` integrates daily absorbed PAR ($\mathrm{APAR}_{\text{herb}} = 0.45\,I_{\text{ground}}(1 - e^{-k_{\text{grass}}\mathrm{LAI}_{\text{grass}}})$) through light-use efficiency $\varepsilon_{\text{grass}}$, temperature ($Q_{10} = 2.0$ maintenance respiration, $r_g = 0.25$ growth respiration), and upper-soil moisture $f_{\theta,\text{grass}}$, converting biomass to $\mathrm{LAI}_{\text{grass}} = B_{\text{live,grass}}\,\mathrm{SLA}_{\text{grass}}$ and transferring drought-stressed or frost-killed biomass into `GrassCuredBiomass` (`GrassCuringFrac`), with moist spring microbial litter decay (`~2%/d` `[D]`) clearing prior-year thatch in wet meadows.
5. **Mortality, windthrow, standing snags, and fallen logs (Botkin et al. 1972; Gardiner et al. 2000; Harmon et al. 1986):**
   - Deterministic per-tree survival hash `(worldSeed, StableId, year)` combines background age hazard ($4 / A_{\max,g}$, `A_max = 380 yr` spruce/fir, `260 yr` pine, `130 yr` aspen), JABOWA slow-growth suppression hazard ($\Delta D_i < 0.5\text{ mm/yr}$ `[D]`), and severe drought stress (`DroughtStressFrac > 0.70` `[D]`).
   - Trees dying standing become **standing dead snags** (`DeadnessFrac = 1.0`, `LeafAreaM2 = 0` — zero snow interception or transpiration), persisting upright for a deterministic snag-fall lifetime (`15–40 yr` conifers, `8–18 yr` aspen `[D]`) before toppling into `EcoFallenLog` records that decay exponentially with diameter-scaled residence time $\tau_{\text{decay}} = 48\,(D / 0.35\text{ m})\text{ yr}$ `[D]` (Harmon et al. 1986).
   - **Windthrow & krummholz (Gardiner et al. 2000; Peltola et al. 1999; Holtmeier 2009):** Root-plate critical overturning wind speed scales with the 1st power of canopy height lever arm:
     $$U_{\text{crit},i} \propto \sqrt{\frac{h_{\text{reg}}\,D_i^3}{H_i\,A_{\text{leaf},i}}}$$
     normalized to mature Front Range spruce (`D = 0.30 m, H = 18 m, A_leaf = 160 m² -> U_crit ≈ 32 m/s` `[D]`) and reduced on shallow regolith ($h_{\text{reg}} < 0.5\text{ m}$) and saturated soil ($S_{\text{sat}} > 0.85$). Chronic ridge wind ($U_{\text{mean}} > 8\text{ m/s}$ `[D]`) dwarfs crowns into downwind-flagged krummholz; extreme storm gusts exceeding $U_{\text{crit},i}$ uproot the live tree directly into a downwind-oriented `EcoFallenLog`, immediately opening a sunlit forest gap.

---

### B. Plants → Hydrology (exact two-way coupling into `AdvanceUpstreamWatershedTo`)

All vegetation-to-hydrology fluxes execute inside Tier-1 `AdvanceCell` on every canonical hydrology step (and project identically into live `0.25 m` `DynamicWaterField` blocks within the `44 m` active radius):

#### 1. Canopy rain & snow interception, sublimation, and unloading

- **Rain interception (Rutter et al. 1971; Wigmosta et al. 1994):** Liquid canopy capacity scales with exact `64 m` cell live leaf area:
  $$W_{c,\text{liq,max}} = c_{\text{rain}}\,\sum_{g=1}^{6} \mathrm{LAI}_g, \qquad c_{\text{rain}} = 2.0\times 10^{-4}\text{ m}/\mathrm{LAI}\ (0.2\text{ mm}/\mathrm{LAI})$$
  Rainfall $P_{\text{rain}}$ (`Meter` over $\Delta t$) intercepts $\Delta W_{\text{int,rain}} = \min\!\left((1 - \tau_{\text{canopy}})\,P_{\text{rain}},\ W_{c,\text{liq,max}} - W_{c,\text{liq}}\right)$; the exact complement $P_{\text{rain,thru}} = P_{\text{rain}} - \Delta W_{\text{int,rain}}$ reaches the soil/snow surface.
- **Snow interception, sublimation, and unloading (Hedstrom & Pomeroy 1998; Pomeroy et al. 1998; Molotch et al. 2007):** Using shared fresh snow density $\rho_{\text{new}}(T_a) = \mathrm{clamp}(67.9 + 51.3\,e^{T_a/2.6},\ 50,\ 250)\text{ kg m}^{-3}$ (`weather-design.md` §7):
  $$I_{\max} = \sum_{g \in \text{woody}} \bar{S}_g\,\mathrm{LAI}_{\text{winter},g}\,\left(0.27 + \frac{46.0}{\rho_{\text{new}}(T_a)}\right)$$
  with published maximum snow-load coefficients $\bar{S}_{\text{spruce}} = 0.0059\text{ m}$ ($5.9\text{ kg m}^{-2}$) and $\bar{S}_{\text{pine}} = 0.0066\text{ m}$ ($6.6\text{ kg m}^{-2}$; Hedstrom & Pomeroy 1998 Table 1), and bare-branch deciduous $\bar{S}_{\text{decid}} = 0.0012\text{ m}$ `[D]`. Snowfall $P_{\text{snow}}$ (`Meter` SWE) intercepts conservatively as:
  $$\Delta W_{\text{int,snow}} = \min\!\left(P_{\text{snow}},\ c_p\,(I_{\max} - W_{c,\text{snow}})\,\left(1 - \exp\!\left(-\frac{P_{\text{snow}}}{\max(I_{\max}, 10^{-6}\text{ m})}\right)\right)\right)$$
  where $c_p = 1 - \exp(-0.42\,\sum_{g \in \text{woody}} \mathrm{LAI}_{\text{winter},g})$ (matching `SnowpackPhysics` in `weather-design.md` §7), and $P_{\text{snow,thru}} = P_{\text{snow}} - \Delta W_{\text{int,snow}}$ adds directly to ground SWE.
  - **Canopy snow sublimation:** Aerodynamic vapor loss removes $\Delta W_{\text{subl,canopy}} = \min(W_{c,\text{snow}}, E_{c,\text{subl}}\,\Delta t)$ directly to the atmosphere (Pomeroy et al. 1998; reproducing Molotch et al. 2007's `~25–35%` subalpine interception sublimation loss).
  - **Cold unloading & warm melt drip:** Below $0\,^\circ\text{C}$, mechanical/wind unloading transfers $U_{\text{snow}} = W_{c,\text{snow}}\,(1 - e^{-u_c(U)\,\Delta t})$ ($u_{c,0} = -\ln(0.678) / 604{,}800\text{ s} = 6.42\times 10^{-7}\text{ s}^{-1}$, Hedstrom & Pomeroy 1998 weekly retention `0.678`, rising with wind above `6 m/s` `[D]`) conservatively into ground SWE. Above $0\,^\circ\text{C}$, canopy snow melts via Hock melt and drips conservatively into `P_rain_thru`.
  - **Zero double-interception contract:** On Tier-1 watershed cells, dynamic `W_c_snow` and Beer–Lambert $\tau_{\text{canopy}}$ are the sole canopy interception and radiation-shading path (while `RockiesWeatherModel`'s `8 × 6` LUT supplies reference open-slope / shader snowpack channels, and `SnowpackPhysics` tree wells redistribute ground SWE conservatively around live `EcoTree` crowns without re-intercepting snowfall).

#### 2. Canopy shading onto snowpack and sub-canopy wind attenuation

- **Snowmelt radiation shading:** Sub-canopy Hock (1999, 2003) snowmelt (`watershed-carving-design.md` §2) uses Beer–Lambert transmitted irradiance $I_{\text{ground}} = \tau_{\text{canopy}}\,I_0$:
  $$M = \left(\mathrm{MF} + a_{\text{snow}}\,I_{\text{ground}}\right)\,T^+$$
  plus warm-canopy longwave enhancement when $T_a > 0\,^\circ\text{C}$ (`+0.08 * (1 - tau_canopy)` `[D]`, Sicart et al. 2004; Musselman et al. 2008). Dense evergreen canopies therefore hold less peak winter SWE (interception + sublimation) yet ablate more slowly under spring sun than cleared gaps.
- **Sub-canopy wind attenuation (Cionco 1978; Liston & Elder 2006):** Wind speed at snowpack/soil surface attenuates by live woody `LAI`:
  $$u_{\text{sub}} = u_{\text{open}}\,\exp\!\left(-0.36\,\mathrm{LAI}_{\text{woody}}\right)$$
  matching `weather-design.md` §6 (`~0.28×` under closed $\mathrm{LAI}_{\text{woody}} = 3.5$ conifer canopy, rising to `1.0×` when felled).

#### 3. Jarvis–Stewart stomatal conductance & Penman–Monteith transpiration (coupled to `SoilSaturationFrac`)

The watershed evapotranspiration step is the **sole canonical ET path inside `AdvanceCell`**, cleanly separating **wet-canopy evaporation**, **dry-canopy guild transpiration**, and **sub-canopy bare-soil evaporation** with strict radiative energy conservation ($\sum_g R_{n,g} + R_{n,\text{soil}} = R_{n,\text{tot}}$, all radiation terms in **`IrradianceWPerM2` ($\text{W m}^{-2} = \text{J m}^{-2}\text{ s}^{-1}$)**, Wigmosta et al. 1994; Monteith 1965):

1. **Aerodynamic conductance ($g_{a,g}$, `ConductanceMps`):**
   $$g_{a,g} = \frac{\kappa^2\,\max(u_g,\ u_{\min})}{\ln\!\left(\frac{z_{r,g} - d_g}{z_{0m,g}}\right)\,\ln\!\left(\frac{z_{r,g} - d_g}{z_{0v,g}}\right)}$$
   with $\kappa = 0.41$, $d_g = 0.67\,h_{c,g}$, $z_{0m,g} = 0.123\,h_{c,g}$, $z_{0v,g} = 0.1\,z_{0m,g}$ (Brutsaert 1982; Shuttleworth 1993), $z_{r,g} = h_{c,g} + 2.0\text{ m}$ `[D]`, and free-convection floor $u_{\min} = 0.25\text{ m/s}$ `[D]`.
2. **Jarvis (1976) / Stewart (1988) canopy conductance ($g_{c,g}$, `ConductanceMps`):**
   $$g_{c,g} = g_{s,\max,g}\,\mathrm{LAI}_{\text{active},g}\,f_{I,g}(I_{\text{inc},g})\,f_{D,g}(\mathrm{VPD})\,f_{T,g}(T_a)\,f_{\theta,g}(S_{\text{sat}}, h_{\text{reg}})\,f_{\text{phen},g}$$
   with sunlit-weighted $\mathrm{LAI}_{\text{active},g} = (1 - e^{-k_g\,\mathrm{LAI}_g})/k_g$ (Kelliher et al. 1995), $f_{I,g} = I_{\text{inc},g}/(I_{\text{inc},g} + I_{50,g})$ (`I_50 = 100 W/m^2` spruce/fir, `180–220 W/m^2` pine/aspen/shrubs/grass `[D]`), $f_{D,g} = \exp(-k_{D,g}\,\mathrm{VPD})$ (`k_D = 0.35–0.55 kPa^-1` `[D]`, Stewart 1988), and published $g_{s,\max,g}$ (`0.0045` spruce/fir, `0.0040` pine, `0.0075` aspen, `0.0095` riparian willow, `0.0035` dry shrub, `0.0065 m/s` grass; Kelliher et al. 1995; Körner 1995). Frozen soil or $T_a \le 0\,^\circ\text{C}$ locks $g_{c,g} = 0$.
3. **Wet-canopy evaporation & dry-canopy Penman–Monteith transpiration (Monteith 1965; Wigmosta et al. 1994):**
   - Total available surface net radiation $R_{n,\text{tot}} = \max(0, 0.65\,I_0)$ (`IrradianceWPerM2`, $\text{W m}^{-2}$) partitions conservatively between total canopy-absorbed energy $R_{n,\text{canopy}} = (1 - \tau_{\text{canopy}})\,R_{n,\text{tot}}$ (distributed across guilds proportionally to Beer–Lambert absorbed-radiation share so $\sum_g R_{n,g} = R_{n,\text{canopy}}$) and ground-transmitted energy $R_{n,\text{soil}} = \tau_{\text{canopy}}\,R_{n,\text{tot}}$.
   - Wet fraction $f_{\text{wet}} = \mathrm{clamp}(W_{c,\text{liq}} / \max(W_{c,\text{liq,max}}, 10^{-6}\text{ m}), 0, 1)^{2/3}$ evaporates first at $g_c \to \infty$, drawing strictly from $W_{c,\text{liq}}$.
   - Dry snow-free canopy fraction $(1 - f_{\text{wet}})(1 - f_{\text{snow},c})$ drives volumetric transpiration flux $E_{t,g}$ (`SpeedMps`):
     $$E_{t,g} = \frac{(1 - f_{\text{wet}})(1 - f_{\text{snow},c})}{\rho_w\,\lambda_v}\,\frac{\Delta\,R_{n,g} + \rho_a\,c_p\,\mathrm{VPD}\,g_{a,g}}{\Delta + \gamma\,\left(1 + \dfrac{g_{a,g}}{\max(g_{c,g},\ 10^{-7}\text{ m/s})}\right)}$$
     with $\rho_w = 1000\text{ kg m}^{-3}$, $\lambda_v = 2.45\times 10^6\text{ J kg}^{-1}$, $c_p = 1005\text{ J kg}^{-1}\,^\circ\text{C}^{-1}$, $P$ in `PressureKpa`, air density $\rho_a = P / (R_d\,(T_a + 273.15))$ ($R_d = 0.28705\text{ kPa}\cdot\text{m}^3\,\text{kg}^{-1}\,\text{K}^{-1}$), $\mathrm{VPD}$ in `PressureKpa`, $\Delta, \gamma$ in `VaporPressureSlopeKpaPerC`, and $R_{n,g}$ in `IrradianceWPerM2` ($\text{W m}^{-2}$).
   - Actual root-zone transpiration $\sum_g E_{t,g}\,\Delta t$ (capped per guild by $W_{\text{avail},g}$) deducts directly from `_subsurfaceWaterMeters`, updating `SoilSaturationFrac` before Dupuit–Forchheimer Darcy lateral drainage and Dunne seepage evaluation.
4. **Separated sub-canopy bare-soil evaporation with Ritchie (1972) Stage-2 surface crusting ($E_{\text{soil}}$):**
   - Uses strictly the Beer–Lambert transmitted ground energy $R_{n,\text{soil}} = \tau_{\text{canopy}}\,R_{n,\text{tot}}$ ($\text{W m}^{-2}$) when $\text{SWE}_{\text{ground}} < 0.02\text{ m}$ and $T_a > 0\,^\circ\text{C}$, modulated by Ritchie (1972) Stage-2 drying-front surface crusting (`1 / sqrt(1 + 1.4 * daysSinceRain)` `[D]`):
     $$E_{\text{soil}} = \frac{1}{\rho_w\,\lambda_v}\,1.26\,\frac{\Delta}{\Delta + \gamma}\,R_{n,\text{soil}}\,\mathrm{clamp}\!\left(\frac{S_{\text{sat}} - S_{\text{wp}}}{S_{\text{fc}} - S_{\text{wp}}},\ 0,\ 1\right)\,\frac{1 - 0.5\,\min(1, \mathrm{LAI}_{\text{litter}})}{\sqrt{1 + 1.4\,t_{\text{dry,days}}}}$$
   - Extracts strictly from upper `0.25 m` soil moisture `[D]`, reproducing realistic subalpine clear-cut summer moisture retention and water-yield increases (`~15–20%`, Troendle & King 1985) while operating cleanly down to $\mathrm{LAI} = 0$ with zero double-counting or energy creation.

#### 4. Riparian root cohesion and bank stabilization (Wu et al. 1979)

Living roots (plus decaying stumps following an exponential `4 yr` decay curve `[D]`) reinforce stream banks and regolith against fluvial shear and wet-bank slumping (Wu, McKinnell & Swanston 1979; Pollen & Simon 2005; Eaton & Giles 2009):

$$c_{r,\text{eff}} = \sum_{g=1}^{6} f_{\text{fb}}\,k'\,t_{R,g}\,\mathrm{RAR}_g(\text{Biomass}_g, \mathrm{LAI}_g)$$

with Wu orientation factor $k' = 1.2$ and Pollen & Simon (2005) fiber-bundle factor $f_{\text{fb}} = 0.45$ `[D]`, yielding realistic peak bank root cohesion (`PressureKpa`): `RiparianShrub` up to `16.0 kPa`, `SubalpineConifer` / `QuakingAspen` up to `9.0 kPa`, `MontanePine` up to `7.5 kPa`, `DryShrub` up to `5.0 kPa`, and `MeadowGrass` sod up to `3.5 kPa` `[D]` (clamped to `[0, 20.0] kPa` `[D]`):

1. **Fluvial shear resistance (Regime 2 / Regime 3 only — strictly acyclic DAG):** Applied strictly during Regime 2 episodic bank erosion and live `0.25 m` `DynamicWaterField` bank scour (never retroactively to Regime 1a `-3,000 yr` SPACE carving), lateral bank erodibility reduces by $K_{s,\text{eff}} = K_s / (1 + c_{r,\text{eff}} / c_{r,\text{ref}})$ ($c_{r,\text{ref}} = 4.0\text{ kPa}$ `[D]`), and live bank cells add $\Delta \tau_c = 0.0035\,c_{r,\text{eff}}$ (`PressureKpa`, i.e., `3.5 Pa/kPa` $\to$ `~56 Pa` at `16 kPa` willow cohesion `[D]`) to critical shear stress $\tau_c$.
2. **Cohesive bank stability angle:** Mohr–Coulomb cohesion raises the Regime 2 / live wet-bank slumping threshold above loose gravel's `32°` repose (`tan 32° ≈ 0.625`) up to a `52°` vegetated undercut ceiling (`tan φ_eff = clamp(tan 32° + c_{r,eff} / (ρ_b g H_bank), tan 32°, tan 52°)` `[D]`, Simon & Collison 2002).

---

## 4. Multi-rate temporal evolution on the unified cell clock

Ecohydrology advances strictly on the **same signed `WorldTimeSeconds` fixed canonical clock grid** as `AdvanceUpstreamWatershedTo` (`watershed-streaming-design.md` §3), guaranteeing exact semigroup path-independence (`Advance(t0 -> t1) + Advance(t1 -> t2) == Advance(t0 -> t2)`):

### Regime 1 — Geological carving + `300 yr` individual-based ecological spin-up (`[-T_geol, t_water_year_start)`)

1. **Regime 1a (Geological carving):** Tier-1 Fastscape (`10,000 yr` `[D]`) freezes discovery-order-invariant `CarvedBedDeltaMeters`, regolith thickness $h_{\text{reg}}$, topographic horizon shading $f_{\text{hor}}$, and Winstral wind shelter $S_x$.
2. **Regime 1b (`300 yr` JABOWA/FORET/SORTIE-ND individual spin-up, lazy per `64 m` sub-cell at Regime 2 entry):** Executes lazily per `64 m` sub-cell the first time that sub-cell's disjoint watershed enters Regime 2 hydrological catch-up at `t_water_year_start` (`Oct 1`) — never eagerly during `WatershedGenOverlay` geological carving and never touching sub-cells on the opposite side of a ridge divide inside the same `1,024 m` macro-cell — stepping each active `64 m` sub-cell through `60` cohort steps ($\Delta t = 5\text{ yr}$ `[D]`, `300 yr` total — spanning Front Range pioneer lodgepole/aspen colonization through climax Engelmann spruce–subalpine fir overtopping, snag fall, and log accumulation; Peet 1981; Veblen 1986) over its local `96 m × 96 m` overlap-apron window (§2) in `Parallel.For`:
   - Each `5 yr` step evaluates a deterministic `12`-month climatological water-year summary from `RockiesWeatherModel` + Tier-1 equilibrium D8 topographic wetness, growing every individual `EcoTree` and `EcoShrubPatch` under 3D neighbor-crown Beer–Lambert light, root-zone soil water competition, windthrow, and natural snag/log turnover.
   - Core-only stems (`[subX * 64, (subX + 1) * 64)`) and settled herbaceous pools freeze into `EcoSpinupBaseline` for bit-exact backward calendar jumps; distant upstream sub-cells outside the active render horizon immediately compact raw individual arrays down to the `~120 B`/sub-cell (`~32 KB` per full `1,024 m` macro-cell) ecohydrology summary until observed (§2).

### Regime 2 — Oct-1 water-year & seasonal catch-up (`t_water_year_start -> currentWorldTime`)

Executes **in lockstep per canonical time tick across the traced disjoint upstream `64 m` sub-cell watershed batch** (`for each tick t_k -> t_{k+1}`, stepping all sub-cells in the batch together in canonical topological / `(worldSubZ, worldSubX)` order on the fixed clock of `watershed-streaming-design.md` §3: `daily` steps for `t_water_year_start <= t < Day -14`, `hourly` steps for `t >= Day -14` forever, leaving opposite-divide sub-cells untouched) so adjacent watershed sub-cells directly share lateral Darcy seepage, pond backwater, canopy light, root-zone competition, seed/clonal dispersal, and player tree-felling gaps across internal `64 m` borders on every tick:

- **Fast canopy–hydrology step (every canonical daily `< Day -14` or hourly `>= Day -14` tick):**
  1. Canopy rain/snow interception, snow sublimation, and cold/warm unloading (`W_c_liq`, `W_c_snow`).
  2. Beer–Lambert ground irradiance $I_{\text{ground}} = \tau_{\text{canopy}}\,I_0$ into Hock snowmelt and Cionco sub-canopy wind attenuation $u_{\text{sub}}$.
  3. Wet-canopy evaporation, Jarvis–Stewart / Penman–Monteith multi-guild transpiration extracting directly from `SoilSaturationFrac`, and separated bare-soil evaporation.
  4. Riparian root cohesion $c_{r,\text{eff}}$ into episodic bank erosion and slumping.
- **Daily slow-ecology step (strictly at canonical midnight `WorldTimeSeconds % 86400 == 0`):**
  1. **Thermal & phenology clock:** Accumulate `GDD_5` (when ground $\text{SWE} < 0.02\text{ m}$ and $T_{\text{day}} > 5\,^\circ\text{C}$) and `ChillDays` ($T_{\text{day}} < 5\,^\circ\text{C}$). Deciduous `QuakingAspen` and `RiparianShrub` flush `PhenologyFrac` smoothly `0 -> 1` across `GDD_5 ∈ [70, 210] °C·d` `[D]` (Chuine 2000; Richardson et al. 2006) and senesce `1 -> 0` (driving autumn gold foliage tints in shell shaders) across post-solstice cooling and frost (`DOY >= 245`, accelerated below `-4 °C` `[D]`).
  2. **Herbaceous green-up & summer drought curing:** `MeadowGrass` greens up after snowpack clears (`SWE < 0.02 m`, `GDD_5 ∈ [15, 90] °C·d` `[D]`) and cures toward golden dry litter (`GrassCuringFrac -> 1`) under dry late-summer `DroughtStressFrac` or autumn frost.
  3. **Individual growth, mortality, windthrow, and gap recruitment:** Update daily fractional DBH growth, drought/windthrow snag transitions, snag-to-fallen-log toppling, and growing-season sapling/sucker recruitment inside sunlit canopy gaps ($\mathrm{AL} \ge 0.35$).

### Regime 3 — Live gameplay (`Δt <= 1 hr`) and direct player disturbance

- Active macro-cells maintain canonical hourly checkpoints while sub-hour live queries (`TerrainWorld`, `DynamicWaterField`, `MicroShelterField`, `SnowpackPhysics`) read each `64 m` cell's exact live `EcoTree` / `EcoShrubPatch` / `EcoFallenLog` list.
- **Physical cascade of felling a tree:** Removing a live `EcoTree` directly from its `64 m` cell (inserting an `EcoStump` + `EcoFallenLog`):
  1. **Immediate (`0 s`):** Eliminates that tree's Beer–Lambert shade, wind shelter, and `Precipitation3D` / `SnowpackPhysics` canopy snow-interception well; recomputes cell `LAI` and increments `CellFeatureRevision`.
  2. **Storms & weeks:** Increases winter ground snowpack SWE in the cleared patch, accelerates sunlit spring snowmelt via higher $\tau_{\text{canopy}}$, and keeps summer `SoilSaturationFrac` measurably wetter than adjacent dense spruce stands by removing overstory transpiration.
  3. **Weeks to months (Regime 2 daily ticks):** Elevated gap light $\mathrm{AL}$ and soil moisture trigger `MeadowGrass` expansion first, followed by clonal aspen suckers, pioneer pine saplings, and shrub colonization until new crowns gradually re-close the canopy.

---

## 5. Determinism, performance budget, and system-invariant verification contracts

### Strict single-seed determinism & zero-LLM contract

`EcohydrologyField` enforces five binding determinism invariants:

1. **100% pure deterministic C# — zero LLM calls:** Zero external or LLM calls participate in forest stands, tree placement, snags, fallen logs, shrubs, wildflowers, or grass generation and evolution.
2. **Single shared `worldSeed` purity:** Every germination candidate, crown priority, survival hazard, and herbaceous scatter derives strictly from the global `worldSeed` + canonical global coordinates — zero unseeded `Random`, zero wall-clock time, zero `Dictionary`/`HashSet` iteration order dependence.
3. **Zero-seam discovery-order & save-reload invariance:** Per-`64 m`-sub-cell `LastUpdatedWorldTime` (strictly disjoint D8 watershed partitions inside ridge-straddling `1,024 m` macro-cells), `96 m × 96 m` overlap-apron spin-up (`16 m` apron, `16 m` world-aligned germination micro-tiles), lockstep per-tick watershed-batch advancement on fixed canonical clock boundaries (`daily < Day -14`, `hourly >= Day -14`, midnight slow-ecology ticks), and symmetric `worldSeed`-driven `<= 16 m` crown-overlap resolution across `64 m` ridge-divide seams and rare async seams guarantee bit-identical (`0.0` diff) trees, snags, logs, `LAI`, `SoilSaturationFrac`, SWE, and `Q(reach, t)` regardless of discovery order or save/reload.
4. **Thread-order invariance (`Parallel.For`):** All `256` `64 m` cells of a `1,024 m` macro-cell spin up independently into disjoint per-cell buffers with canonical `(worldZ, worldX, StableId)` ordering everywhere.
5. **Reversible backward day jumps:** Jumping backward restores `EcoSpinupBaseline` at `t_water_year_start` (re-applying persisted player felling stamps `<= targetWorldTime`) and replays forward deterministically with zero residual contamination.

### Memory and CPU performance budget `[D]`

| Operation / Structure | Target budget | Sizing basis |
|---|---|---|
| Individual-based Tier-1 `64 m` cell memory | `~7.1 KB` active forested (`30.0 KB` compacted distant `1,024 m` macro-cell, `42×` reduction) | Active render horizon: `EcoTree` (`48 B`), `EcoShrubPatch` (`36 B`), `EcoFallenLog` (`36 B`), `EcoStump` (`32 B`) + scalars (`~1.2 MB` dense active `1,024 m` macro-cell); distant upstream macro-cells compact immediately to `120 B`/sub-cell (`30.0 KB`/macro-cell) `EcoCompactedCellSummary` and re-materialize bit-identically on render approach |
| Regime 1b `300 yr` individual spin-up (`60 × 5 yr`, `96 m` window) | `<= 1.5 ms` densest `64 m` cell (`~1.0 ms` mixed avg; `~25 ms` full `256`-cell macro in `Parallel.For`) | `O(N)` `40°N` sun-sheared `4 m` L1 grid (`28 × 31`) + `8 m` `3 × 3` Hegyi grid + thread-local workspace (zero per-step GC allocs); cached in `WorldStartupCache` for startup |
| Regime 2 canopy + transpiration overhead (`Oct 1 -> Day 0`) | `<= 2.5 ms` / `1,024 m` macro-cell | Inline per-cell aggregated canopy/PM equations inside lockstep `AdvanceCell` using shared `TickMetFrame` |
| Regime 2 `7-day` revisit overhead | `<= 3.7 ms` (`168×1h`) / `<= 1.25 ms` (`28×6h`) materialized; `<= 0.25 ms` compacted | Lockstep `TickMetFrame` fast canopy/PM ticks + `7` midnight slow-ecology ticks |
| Regime 3 live `1 hr` tick (`16` active macro-cells) | `<= 1.8 ms` single-thread (`<= 0.35 ms` parallel) | Zero dynamic heap allocations or `Exp`/`Log` on hot path via `TickMetFrame` |
| `TerrainStreamer3D` `64 m` cell render batching | `<= 0.4 ms` / cell | Direct 1:1 `GetCellFeatures(subX, subZ)` read of real cell-owned organisms + far-ring impostors from cell `ConiferLai`/`AspenLai` |

### System-invariant verification contracts

Coupled integration tests step the real interacting weather, hydrology, erosion, and individual-based ecohydrology subsystems from realistic Rockies initial conditions and assert physical end-state thresholds:

1. **Aspect & elevation zonation (`Peet 1981`):** On matched mid-subalpine elevation (`~3,100 m` ASL), cool north-facing slopes (`>= 15°`) evolve significantly higher `SubalpineConifer` stem density, `LAI`, and soil moisture than steep south-facing slopes, which evolve higher `MontanePine` + `DryShrub` share and lower total `LAI`; above alpine treeline (`>= 3,550 m` ASL), upright trees transition to wind-sheared krummholz and alpine `MeadowGrass` tundra.
2. **Riparian corridor & bank stabilization (`Wu et al. 1979`):** Across a carved valley transect, `RiparianShrub` patches and `LAI` concentrate on high-saturation bank/seepage cells (`SoilSaturationFrac >= 0.55`, $z_{\text{wt}} \le 0.70\text{ m}$) where hypoxia-intolerant `MontanePine` and `DryShrub` drop out; under an identical flood hydrograph, a willow-armored bank suffers measurably less lateral erosion and sustains a steeper stable bank slope than an identical cleared bare bank.
3. **Clear-cut two-way hydrological & succession feedback (`Wigmosta et al. 1994`; `Hedstrom & Pomeroy 1998`):** Felling `>= 80%` of live `EcoTree` stems in a mature `SubalpineConifer` `64 m` cell compared against an identical untouched adjacent control cell yields: (a) deeper winter peak ground SWE (reduced Hedstrom–Pomeroy interception & canopy sublimation), (b) faster sunny spring snowmelt rate (elevated Beer–Lambert $\tau_{\text{canopy}}$ into Hock melt), (c) wetter dry-summer `SoilSaturationFrac` (reduced Jarvis–Stewart / Penman–Monteith overstory transpiration), and (d) higher `MeadowGrass` biomass and pioneer sapling/aspen-sucker recruitment over subsequent growing-season months.
4. **Natural snag & fallen-log lifecycle (`Botkin et al. 1972`; `Harmon et al. 1986`):** Over `300 yr` spin-up of a forested valley, self-thinning and windthrow produce non-zero standing dead snags (`DeadnessFrac == 1`, zero canopy snow interception) and downwind-biased `EcoFallenLog` deadwood, while zero live stems sit inside active carved fluvial channels (`IsClearOfFluvialChannel`).
5. **Strict coupled water mass conservation:** Over a full `Oct 1 -> Sep 30` water year with active multi-guild vegetation, snowpack, soil, groundwater, pond $V(h)$, and Muskingum–Cunge routing,
   $$\frac{\left|\Delta S_{\text{total}} - \sum\!\left(P - E_{c,\text{evap}} - E_{c,\text{subl}} - \sum_g E_{t,g} - E_{\text{soil}} - E_{\text{snow,subl}} - E_{\text{open}} - S_{\text{bed}} - S_{\text{deep}} - Q_{\text{out}}/A\right)\Delta t\right|}{\sum P\,\Delta t} < 10^{-6}$$
   with strictly non-negative `SoilSaturationFrac`, `CanopySnowSweMeters`, and `LeafAreaIndex`.
6. **Seasonal phenology & curing cycle:** Over a full year at `3,022 m` ASL, `QuakingAspen` and `RiparianShrub` hold winter branch `LAI` in January, flush across spring `GDD_5` onset, peak in July–August, and abscise after autumn frosts; `MeadowGrass` greens up post-snowmelt and increases `GrassCuringFrac` monotonically during late-summer soil-moisture drawdown.
7. **Discovery-order, save-reload, thread-order, border-seam, and reversibility invariance:** Upstream-first discovery, downstream-first discovery, asynchronous revisit, save-reload, and single- vs. multi-threaded `Parallel.For` yield bit-identical (`0.0` diff) `EcoTree` / `EcoShrubPatch` / `EcoFallenLog` lists, guild `LAI`, `SoilSaturationFrac`, canopy snow/water storage, and ground SWE with zero trunk-overlap violations across `64 m` and `1,024 m` borders; backward day jumps reproduce earlier timestamps identically.
8. **Strict units contract gate:** All ecohydrology types pass MSBuild `MSU001`/`MSU002` and `ContractGateTests` with zero bare `double`/`float` declarations and zero `.ToDisplayDouble()` calls inside `src/MikeSurvival.Model/`.

---

## 6. Ecohydrology invariants vs. design choices

| Component / Parameter | Literature Bound or Reference | Chosen Value / Rule | Classification |
|---|---|---|---|
| Pure C# physics & zero LLM calls | Architectural / determinism invariant | 100% pure deterministic C# physics & ecology from single `worldSeed`; zero LLM calls anywhere | Architectural / determinism invariant |
| Unified `64 m / 1,024 m / 3,072 m` grid & overlap-apron spin-up | `watershed-streaming-design.md` §1, §5 | Power-of-two nesting (`0.25 -> 16 -> 64 -> 1,024 [-512,+512) -> 3,072 [-1536,+1536)`); Tier-1 `64 m` cells own all `EcoTree`, `EcoShrubPatch`, `EcoFallenLog`, `EcoStump`; `96 m × 96 m` (`16 m` apron) spin-up guarantees zero seams & bit-exact discovery/thread invariance | Determinism & architectural invariant |
| Two-way water mass conservation | Conservation of mass; Wigmosta et al. (1994) | All canopy interception, wet-evaporation, transpiration, bare-soil evaporation, and unloading fluxes close to `< 1e-6` relative error against `SoilSaturationFrac`, SWE, and `Q_out(t)` | Physical conservation invariant |
| Individual-based gap dynamics & allometry | Botkin et al. (1972); Shugart & West (1977); Pacala et al. (1996); Shinozaki et al. (1964); Jenkins et al. (2003); Yoda et al. (1963); Reineke (1933); Gardiner et al. (2000); Harmon et al. (1986) | `O(N)` `40°N` sun-sheared `4 m` shading grid + `8 m` Hegyi grid, JABOWA DBH growth, woody-only $\tau_{\text{woody}}$ gap recruitment, 1st-power $H$ overturning $U_{\text{crit}}$, diameter-scaled log decay $\tau = 48(D/0.35)\text{ yr}$, `300 yr` (`60 × 5 yr`) spin-up `[D]` | Published equations + `[D]` Rockies guild parameters |
| Canopy snow & rain interception | Hedstrom & Pomeroy (1998); Pomeroy et al. (1998); Molotch et al. (2007); Rutter et al. (1971); Wigmosta et al. (1994) | $\bar{S}_{\text{spruce}} = 5.9$, $\bar{S}_{\text{pine}} = 6.6\text{ kg/m}^2$, $I_{\max} = \bar{S}\,\mathrm{LAI}_w(0.27 + 46/\rho_{\text{new}})$, $u_{c,0} = 6.42\times 10^{-7}\text{ s}^{-1}$ (`0.678` weekly retention), $c_{\text{rain}} = 0.2\text{ mm/LAI}$; bare-branch deciduous `1.2 kg/m^2` `[D]` | Published equations + `[D]` deciduous/wind ramps |
| Jarvis–Stewart & Penman–Monteith ET + bare-soil crusting | Jarvis (1976); Stewart (1988); Monteith (1965); Kelliher et al. (1995); Brutsaert (1982); Ritchie (1972); Troendle & King (1985) | Sunlit-weighted $\mathrm{LAI}_{\text{active}} = (1 - e^{-k\,\mathrm{LAI}})/k$, published $g_{s,\max}$ (`0.0035–0.0095 m/s`), log-law $g_a$ (`u_min = 0.25 m/s` `[D]`), cleanly separated from Ritchie Stage-2 crusted bare-soil evaporation (`1 / sqrt(1 + 1.4 t_dry)`) | Published equations + `[D]` guild curve params |
| Soil-water & hypoxia thresholds | Rawls et al. (1983) sandy loam ($\theta_e = 0.412, \theta_{\text{fc}} = 0.207, \theta_{\text{wp}} = 0.095$); Feddes et al. (1978); Naumburg et al. (2005); Peet (1981) | Guild drought/hypoxia bands (`MontanePine` `[0.18..0.38]`, hypoxia `[0.58, 0.76]`; `SubalpineConifer` `[0.34..0.56]`, `[0.74, 0.87]`; `QuakingAspen` `[0.36..0.64]`, `[0.90, 0.99]`; `RiparianShrub` `[0.97, 1.00]`) | Published texture + `[D]` guild moisture bands |
| Riparian root cohesion & bank stability | Wu et al. (1979) $k' = 1.2$; Pollen & Simon (2005); Simon & Collison (2002); Eaton & Giles (2009) | $c_{r,\text{eff}} = 0.54\,t_R\,\mathrm{RAR} \in [0, 20]\text{ kPa}$, bank erodibility $1/(1 + c_r / 4\text{ kPa})$, undercut ceiling `52°`, `4 yr` dead-root decay | Published mechanics + `[D]` calibration & caps |

---

## Primary sources

- Auble, G. T., Friedman, J. M., & Scott, M. L. (1994). Relating riparian vegetation to present and future streamflows. *Ecological Applications*, 4(3), 544–554.
- Barry, R. G. (1973). A climatological transect on the east slope of the Front Range, Colorado. *Arctic and Alpine Research*, 5(2), 89–110.
- Botkin, D. B., Janak, J. F., & Wallis, J. R. (1972). Some ecological consequences of a computer model of forest growth. *Journal of Ecology*, 60(3), 849–872.
- Brutsaert, W. (1982). *Evaporation into the Atmosphere: Theory, History, and Applications*. Reidel.
- Campbell, G. S., & Norman, J. M. (1998). *An Introduction to Environmental Biophysics* (2nd ed.). Springer.
- Canham, C. D., LePage, P. T., & Coates, K. D. (2004). A neighborhood analysis of canopy tree competition: effects of shading versus crowding. *Canadian Journal of Forest Research*, 34(4), 778–787.
- Chuine, I. (2000). A unified model for budburst of trees. *Journal of Theoretical Biology*, 207(3), 337–347.
- Cionco, R. M. (1978). Analysis of canopy index values for various canopy densities. *Boundary-Layer Meteorology*, 15, 81–93.
- Dozier, J., & Frew, J. (1990). Rapid calculation of terrain parameters for radiation modeling from digital elevation data. *IEEE Transactions on Geoscience and Remote Sensing*, 28(5), 963–969.
- Eaton, B. C., & Giles, T. R. (2009). Assessing the effect of vegetation-related bank strength on channel morphology and stability in gravel-bed streams using numerical models. *Earth Surface Processes and Landforms*, 34(5), 712–724.
- Feddes, R. A., Kowalik, P. J., & Zaradny, H. (1978). *Simulation of Field Water Use and Crop Yield*. Pudoc.
- Gardiner, B., Peltola, H., & Kellomäki, S. (2000). Comparison of two models for predicting the critical wind speeds required to damage coniferous trees. *Ecological Modelling*, 129(1), 1–23.
- Gash, J. H. C. (1979). An analytical model of rainfall interception by forests. *Quarterly Journal of the Royal Meteorological Society*, 105(443), 43–55.
- Harmon, M. E., Franklin, J. F., Swanson, F. J., Sollins, P., Gregory, S. V., Lattin, J. D., Anderson, N. H., Cline, S. P., Aumen, N. G., Sedell, J. R., Lienkaemper, G. W., Cromack, K., & Cummins, K. W. (1986). Ecology of coarse woody debris in temperate ecosystems. *Advances in Ecological Research*, 15, 133–302.
- Hedstrom, N. R., & Pomeroy, J. W. (1998). Measurements and modelling of snow interception in the boreal forest. *Hydrological Processes*, 12(10–11), 1611–1625.
- Hegyi, F. (1974). A simulation model for managing jack-pine stands. In J. Fries (Ed.), *Growth Models for Tree and Stand Simulation* (pp. 74–90). Royal College of Forestry, Stockholm.
- Hock, R. (1999). A distributed temperature-index ice- and snowmelt model including potential direct solar radiation. *Journal of Glaciology*, 45(149), 101–111.
- Hock, R. (2003). Temperature index melt modelling in mountain areas. *Journal of Hydrology*, 282(1–4), 104–115.
- Holtmeier, F.-K. (2009). *Mountain Timberlines: Ecology, Patchiness, and Dynamics* (2nd ed.). Springer.
- Hood, E., Williams, M., & Cline, D. (1999). Sublimation from a seasonal snowpack at a continental, mid-latitude alpine site. *Hydrological Processes*, 13(12–13), 1781–1797.
- Jarvis, P. G. (1976). The interpretation of the variations in leaf water potential and stomatal conductance found in canopies in the field. *Philosophical Transactions of the Royal Society of London B*, 273(927), 593–610.
- Jenkins, J. C., Chojnacky, D. C., Heath, L. S., & Birdsey, R. A. (2003). National-scale biomass estimators for United States tree species. *Forest Science*, 49(1), 12–35.
- Kelliher, F. M., Leuning, R., Raupach, M. R., & Schulze, E.-D. (1995). Maximum conductances for evaporation from global vegetation types. *Agricultural and Forest Meteorology*, 73(1–2), 1–16.
- Knowles, J. F., Burns, S. P., Blanken, P. D., & Monson, R. K. (2015). Fluxes of energy, water, and carbon dioxide from mountain ecosystems at Niwot Ridge, Colorado. *Plant Ecology & Diversity*, 8(5–6), 663–676.
- Körner, C. (1995). Leaf diffusive conductances in the major vegetation types of the globe. In E.-D. Schulze & M. M. Caldwell (Eds.), *Ecophysiology of Photosynthesis* (pp. 463–490). Springer.
- Körner, C. (1998). A re-assessment of high elevation treeline positions and their explanation. *Oecologia*, 115(4), 445–459.
- Körner, C. (2012). *Alpine Treelines: Functional Ecology of the Global High Elevation Tree Limits*. Springer.
- Liston, G. E., & Elder, K. (2006). A meteorological distribution system for high-resolution terrestrial modeling (MicroMet). *Journal of Hydrometeorology*, 7(2), 217–234.
- Long, J. N. (1985). A practical approach to density management. *The Forestry Chronicle*, 61(1), 23–27.
- Millar, R. G., & Quick, M. C. (1993). Effect of bank stability on geometry of gravel rivers. *Journal of Hydraulic Engineering*, 119(12), 1343–1363.
- Molotch, N. P., Blanken, P. D., Williams, M. W., Turnipseed, A. A., Monson, R. K., & Margulis, S. A. (2007). Estimating sublimation of intercepted and sub-canopy snow using eddy covariance systems. *Hydrological Processes*, 21(12), 1567–1575.
- Monsi, M., & Saeki, T. (1953). Über den Lichtfaktor in den Pflanzengesellschaften und seine Bedeutung für die Stoffproduktion. *Japanese Journal of Botany*, 14, 22–52.
- Monson, R. K., Turnipseed, A. A., Sparks, J. P., Harley, P. C., Scott-Denton, L. E., Sparks, K., & Huxman, T. E. (2002). Carbon sequestration in a high-elevation, subalpine forest. *Global Change Biology*, 8(5), 459–478.
- Monteith, J. L. (1965). Evaporation and environment. *Symposia of the Society for Experimental Biology*, 19, 205–234.
- Monteith, J. L., & Unsworth, M. H. (2013). *Principles of Environmental Physics* (4th ed.). Academic Press.
- Musselman, K. N., Molotch, N. P., & Brooks, P. D. (2008). Effects of vegetation on snow accumulation and ablation in a mid-latitude sub-alpine forest. *Hydrological Processes*, 22(15), 2767–2776.
- Naumburg, E., Mata-Gonzalez, R., Hunter, R. G., McLendon, T., & Martin, D. W. (2005). Phreatophytic vegetation and groundwater fluctuations: A review of current research and application of ecosystem response modeling with an emphasis on Great Basin vegetation. *Environmental Management*, 35(6), 726–740.
- Pacala, S. W., Canham, C. D., Saponara, J., Silander, J. A., Kobe, R. K., & Ribbens, E. (1996). Forest models defined by field measurements: Estimation, error analysis and dynamics. *Ecological Monographs*, 66(1), 1–43.
- Peet, R. K. (1981). Forest vegetation of the Colorado Front Range: Composition and dynamics. *Vegetatio*, 45(1), 3–75.
- Peltola, H., Kellomäki, S., Väisänen, H., & Ikonen, V.-P. (1999). A mechanistic model for assessing the risk of wind and snow damage to single trees and stands of Scots pine, Norway spruce, and birch. *Canadian Journal of Forest Research*, 29(6), 647–661.
- Pollen, N., & Simon, A. (2005). Estimating the mechanical effects of riparian vegetation on stream bank stability using a fiber bundle model. *Water Resources Research*, 41, W07025.
- Pomeroy, J. W., Parviainen, J., Hedstrom, N., & Gray, D. M. (1998). Coupled modelling of forest snow interception and sublimation. *Hydrological Processes*, 12(15), 2317–2337.
- Rawls, W. J., Brakensiek, D. L., & Miller, N. (1983). Green-Ampt infiltration parameters from soils data. *Journal of Hydraulic Engineering*, 109(1), 62–70.
- Reineke, L. H. (1933). Perfecting a stand-density index for even-aged forests. *Journal of Agricultural Research*, 46(7), 627–638.
- Richardson, A. D., Bailey, A. S., Denny, E. G., Martin, C. W., & O'Keefe, J. (2006). Phenology of a northern hardwood forest canopy. *Global Change Biology*, 12(7), 1174–1188.
- Ritchie, J. T. (1972). Model for predicting evaporation from a row crop with incomplete cover. *Water Resources Research*, 8(5), 1204–1213.
- Running, S. W., & Coughlan, J. C. (1988). A general model of forest ecosystem processes for regional applications I. Hydrologic balance, canopy gas exchange and primary production processes. *Ecological Modelling*, 42(2), 125–154.
- Rutter, A. J., Kershaw, K. A., Robins, P. C., & Morton, A. J. (1971). A predictive model of rainfall interception in forests, 1. Derivation of the model from observations in a plantation of Corsican pine. *Agricultural Meteorology*, 9, 367–384.
- Shinozaki, K., Yoda, K., Hozumi, K., & Kira, T. (1964). A quantitative analysis of plant form — the pipe model theory I. Basic analyses. *Japanese Journal of Ecology*, 14(3), 97–105.
- Shugart, H. H., & West, D. C. (1977). Development of an Appalachian deciduous forest succession model and its application to assessment of the impact of the chestnut blight. *Journal of Environmental Management*, 5(2), 161–179.
- Shuttleworth, W. J. (1993). Evaporation. In D. R. Maidment (Ed.), *Handbook of Hydrology* (Ch. 4, pp. 4.1–4.53). McGraw-Hill.
- Sicart, J. E., Pomeroy, J. W., Essery, R. L. H., Hardy, J., Link, T., & Marks, D. (2004). A sensitivity study of daytime net radiation during snowmelt to forest canopy and atmospheric conditions. *Journal of Hydrometeorology*, 5(5), 774–784.
- Simon, A., & Collison, A. J. C. (2002). Quantifying the mechanical and hydrologic effects of riparian vegetation on streambank stability. *Earth Surface Processes and Landforms*, 27(5), 527–546.
- Stewart, J. B. (1988). Modelling surface conductance of pine forest. *Agricultural and Forest Meteorology*, 43(1), 19–35.
- Troendle, C. A., & King, R. M. (1985). The effect of timber harvest on the Fool Creek watershed, 30 years later. *Water Resources Research*, 21(12), 1915–1922.
- Veblen, T. T. (1986). Age and size structure of subalpine forests in the Colorado Front Range. *Bulletin of the Torrey Botanical Club*, 113(3), 225–240.
- Wigmosta, M. S., Vail, L. W., & Lettenmaier, D. P. (1994). A distributed hydrology-vegetation model for complex terrain. *Water Resources Research*, 30(6), 1665–1679.
- Wu, T. H., McKinnell, W. P., & Swanston, D. N. (1979). Strength of tree roots and landslides on Prince of Wales Island, Alaska. *Canadian Geotechnical Journal*, 16(1), 19–33.
- Yoda, K., Kira, T., Ogawa, H., & Hozumi, K. (1963). Self-thinning in overcrowded pure stands under cultivated and natural conditions. *Journal of Biology, Osaka City University*, 14, 107–129.
