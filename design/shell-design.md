# 3D Shell — Design

An unbounded 3D wilderness playground in Godot 4 .NET: the survivor walks freely
across an infinite deterministic landscape viewed from an over-the-shoulder
behind-the-back camera, while centered **`L3 = 54 m × 54 m` (`177 × 177 ft`)
containers** (packing `27 × 27 = 729` **`L0 = 2 × 2 m` (`6.5 × 6.5 ft`)
physical ground cells**, `2,916 m²` on the canonical `WorldGrid` centered 3×3
hierarchy) stream with `54 m` floating-origin rebasing from pure deterministic
C# and Vulkan GPU physics and ecohydrology driven by one shared `worldSeed`
(zero LLM calls anywhere in world, watershed, or vegetation generation,
placement, or evolution), and the body-model meters, audio, and weather react
live.

## Projects

- `src/MikeSurvival.Model` — the body model, canonical `WorldGrid` (`L0 = 2 m`
  to `L9 = 39,366 m`), unbounded `TerrainField`, growing frozen-terrain Stage A
  (`VoronoiRockiesTerrain`), transient natural sub-basin Stage B carving
  unpacked into uniform lossless paged `StageBL3Container` storage
  (`StageBSubBasinSolver`, `StageBCoverageManager`, `IStageBSubBasinCompute`),
  natural sub-basin `2 m` live watershed hydrology (`UnifiedWatershedPartition`,
  `UnifiedWatershedForcing`/`UnifiedWatershedPhysicsParams`,
  `IUnified2mHydrologySource`), `L3 = 54 m`
  streaming/ecohydrology containers (`WorldCellStore`, `GetCellFeatures(subX,
  subZ)`, `WorldFeature`), `TerrainWorld`, and the 1D `Route`/`World` used by
  headless scenarios, all on netstandard2.1.
- `src/MikeSurvival.WalkSim` — the bridge on netstandard2.1, holding the frame
  read model (`WorldReadout`) and `PacePresets`.
- `src/MikeSurvival.GpuCompute` — standalone `net8.0` Vulkan GPU compute library
  (`Silk.NET.Vulkan` + `Silk.NET.Shaderc`, `VulkanComputeDevice`, embedded
  `Shaders/*.glsl`), 100% engine-independent of Godot and shared identically by
  the Godot shell and `tests/MikeSurvival.Model.Tests`:
  - `GpuStageBCompute` (embedded `Shaders/stageb_basin_prepare.glsl`,
    `stageb_basin_step.glsl`) — strictly Vulkan GPU-only implementation of
    `IStageBSubBasinCompute` (fail-fast, zero CPU fallback): owns a dedicated
    `StageB-GPU` thread with its own `VulkanComputeDevice`, prepares each
    natural ridgeline sub-basin directly from a single contiguous `L2 = 18 m`
    Stage A patch (`ExportResamplePatch`) and workgroup-culled
    `RockiesGeologyField` inputs, executes 30 continuous `2 m` Holocene
    landscape-evolution steps using ping-pong active-tile dirty-bit skipping
    over `16 × 16` workgroups with `K = 16` LDS sweeps, and finalizes into a
    transient `StageBSubBasinOutput` workspace via shared
    `StageBPhysicsConstants` and `StageBSubBasinSolver.FinalizeFromSolvedFields`
    (immediately unpacked by `StageBCoverageManager` into uniform lossless paged
    `StageBL3Container` storage with zero empty bounding-box corners, verified
    directly in `tests/MikeSurvival.Model.Tests` and via `--verify-gpu-stageb`).
  - `GpuWatershedCompute` (embedded `Shaders/watershed_2m_vertical.glsl`,
    `watershed_2m_build_tiles.glsl`, `watershed_2m_surface_swe.glsl`,
    `watershed_2m_pack_clipmap.glsl`) — strictly Vulkan GPU-only implementation
    of `IUnified2mHydrologySource` (fail-fast, zero CPU fallback): owns a
    dedicated `Watershed2m-GPU` background thread with its own
    `VulkanComputeDevice` (`16 B` `UnifiedCell2mStatic` read directly from paged
    `StageBL3Container`s + `32 B` ping-pong `UnifiedCell2mDynamic` SSBOs).
    Maintains multi-subbasin VRAM residency for the active sub-basin plus all
    already-solved natural ridgeline sub-basins within the **`Real Trees & Real
    Water`** slider radius (capped at `DefaultMaxResidentVramBytes = 2.5 GB` VRAM
    when set to `Infinite`), stepping them live and compositing all overlapping
    resident sub-basins seamlessly into the shared `512 m` RGBA16F
    `LiveClipmapSnapshot` (`~0.1 ms` snapshot upload, zero main-thread GPU sync
    stalls) so live `2 m` hydrology can form new creeks and seeps on any
    saturated `L0` cell; Stage-1 Oct-1 spin-up `drainSurfaceExcess = 1` + Stage-2
    final `6 h` = `360` canonical 1-min ticks, Day 1+ `1-min` vertical + sparse
    `Tile16x16` `DispatchIndirect` `0.25 s` SWE with `20×20` LDS 2-substep
    fusion, live `2 m` `ApplyTerrainDelta2m`, `20 KB` GPU-gathered `25×25` local
    CPU readback window (`RefreshLocalWindowCache` / `TrySampleAt`), binary disk
    cache at `DiskCacheVersion = 5`, verified directly in
    `tests/MikeSurvival.Model.Tests` and via `--verify-gpu-watershed`.
- `godot/` — the Godot 4.7 (.NET) project (`project.godot`, `main.tscn` rooted
  on `Node3D`), built from code:
  - `Main.cs` — builds `TerrainWorld`, attaches `GpuStageBCompute`
    (`AttachStageBCompute`) and `GpuWatershedCompute`
    (`AttachUnified2mHydrology`) from `MikeSurvival.GpuCompute`, drives WASD
    movement and mouse/trackpad look,
    positions the behind-the-back perspective `Camera3D` (`Far = 32,000 m`),
    coordinates streaming, deterministic feature inspection, `DirectionalLight3D`
    (sunlight by day, Krisciunas–Schaefer phased moonlight at `~0.25–0.32 lux`
    down to `~0.001 lux` starlight at night) and `WorldEnvironment` (alpine
    aerial-perspective blue-grey haze and high sun/canopy shadow contrast) from
    `Palette`, centered `Esc` Pause Menu (`Month`/`Time`/`Weather` sliders plus
    5 LOD distance sliders — **Real Trees & Real Water**, **Boulders & Outcrops**,
    **Small Rocks**, **Plants & Grass**, and **Water FX** — all with `Infinite` as
    the rightmost slot, and `Off` leftmost on Small Rocks, Plants & Grass, and Water
    FX; `Apply`/`Resume`/`Exit Sim`), HUD, audio, weather, and session recording.
  - **Per-subsystem dedicated async worker architecture:** `StageA-L9`,
    `StageB-L8` + `StageB-GPU` (dedicated thread-owned `VulkanComputeDevice`),
    `Ecohydrology-L8`, `Watershed2m-GPU` (dedicated thread-owned
    `VulkanComputeDevice`), `DynamicWater-Local`, and `Weather-Wind` all run on
    dedicated background threads publishing lock-free immutable snapshots; the
    main thread strictly handles input, HUD/audio, SceneTree swaps, and snapshot
    reads with zero waits or GPU sync stalls.
  - `GodotClipmapUploader.cs` — thin shell uploader converting
    `GpuWatershedCompute.LiveClipmapSnapshot.Rgba16fBytes` into Godot's
    `256 × 256` `RGBA16F` `ImageTexture` bound as `u_surf_hydro_tex`.
  - `WorldStartupCache.cs` — atomic binary startup cache (`FormatVersion = 22`,
    keyed by `CellSizeMeters` and world seed/profile) persisting streamed chunk
    and far-ring geometry for fast Play launches.
  - `WatershedGenOverlay.cs` — live watershed map overlay sampling `L3 = 54 m`
    cells framed in `L5 = 486 m` windows directly from `VoronoiRockiesTerrain`,
    `UnifiedWatershedPartition`, and `StageBCoverageManager` with USGS 5-zone
    Rockies palette `[2,420–4,400 m]` ASL, solved Stage B sub-basin coverage,
    active ridgeline divide outline, and physical Hey & Thorne river widths
    $W(Q) = 2.73\sqrt{Q}$.
  - `WildernessAssets.cs` — loads CC0 Poly Haven photogrammetry `.gltf`/`.glb`
    models and CC-BY-4.0 rooted `.glb` tree models (`RootPlungeM` ground-collar
    offset, attributed in `godot/assets/CREDITS.md`), compiles the 10-layer
    `Texture2DArray` PBR terrain shader (`grass`, `dirt`, `rock`, `snow`,
    `gravel`, `road`, `sand`, `mud`, `moss`, `lichen_rock`) with continuous
    velvety moss carpet on woodland humus, triplanar scree/cliff mapping, and
    distant evergreen forest-canopy blending past 300 m, applies ground-seam
    shaders wrapping mossy humus onto tree buttress roots and photographed
    `lichen_rock` onto boulders and outcrops, and compiles far-ring tree
    impostor shaders driven by `u_impostor_fade_in_m` and
    `u_impostor_fade_out_m` uniforms. Binds the world-locked, texel-snapped
    `256 × 256` (`512 × 512 m` at exact `2.0 m/texel`) `RGBA16F`
    `u_surf_hydro_tex` clipmap packed directly on GPU by
    `watershed_2m_pack_clipmap.glsl` (`R`: snow depth, `G`: soil saturation mud
    darkening, `B`: surface water depth puddles/trickles/creeks, `A`: flow
    speed/wetness) feathered over `220..254 m` into `u_snow_lut_tex` across
    terrain and `SnowDeformMesh3D`. Exposed granite on the terrain follows the
    model's surface class and physical slope only: the `rock`, `snow` and
    `gravel`/scree vertex weights drive the photographed fractured-granite
    triplanar palette (blended in proportion to those weights from `38..115 m`
    outward as a texture-scale hand-off, never as an elevation or distance
    tint), and `grass`/`dirt` ground becomes bare rock only on genuinely steep,
    uncanopied faces (full exposure beyond `50°`, none below `~40°`, scaled
    down by canopy cover). `grass`, `dirt`, and moss surface classes therefore
    read as green and brown turf, duff, and humus at every distance and
    elevation. Atmospheric perspective comes solely from the `WorldEnvironment`
    fog; terrain and prop shaders add no haze of their own. Under conifer
    canopy the forest-floor shader darkens grass albedo moderately and keeps its
    green tint, mixes dry litter in only as patches, and lets moss reach
    `~35%` coverage in moist shade. Ground cover (grass tufts, wildflowers,
    understory herbs, shrubs) fades out only at the **Plants & Grass** LOD
    distance, not at a hardcoded shader range. Conifer, aspen, and sapling
    crowns keep `85%` of their authored foliage cards at the near LOD
    (`NearFoliageKeepFraction`, `1.05×` card expansion; the far `Lod2`
    variants are card-decimated more heavily), and standing snags are
    weathered grey-brown bark-off wood (`~0.22` linear albedo), not pale.
  - `WildernessAssets.PlayBaker.cs` — offline pre-baked asset pipeline
    (`PlayAssetsFormatVersion = 10`, `res://.play_assets`) generated via
    `--bake-play-assets` (bypassable with `--no-play-assets`) storing
    pre-processed PBR textures, meshes, materials, and shaders for fast launch.
  - `TerrainStreamer3D.cs` — projects centered `L3 = 54 m × 54 m` containers
    (`27 × 27` `L0 = 2 m` ground cells) 1:1 into GPU LOD/`MultiMesh` render
    batches around the survivor (`DefaultLoadRadiusCells = 6` = `324 m`,
    `MinLoadRadiusCells = 4` = `216 m` clamp so the `Real Trees & Real Water`
    slider's `162 m (L4)` start always keeps at least `4` near rings loaded,
    range `4..27` cells = `216..1,458 m` L6 and `32` cells = `1,728 m` at
    `Infinite`, `FloatingOriginThresholdM = 54 m`, chunk sync keyed by
    `(CellFeatureRevision, BedRevision, Unified2mHydrologyRevision)` so live
    dynamic water ripples never trigger chunk or feature rebuilds) in
    three exact-divisor LOD tiers (`1 m` hero / `2 m` L0 / `6 m` L1 with
    crack-free `2 m ↔ 6 m` outer-edge stitching and vertical edge skirts), plus
    a `WorldGrid`-aligned 3-ring `FarRing` alpine horizon mesh: Ring 1 `L6
    (1,458 m)` at `27 m` step, Ring 2 `L7 (4,374 m)` at `L3 (54 m)` step, and
    Ring 3 `L9/2 (~19.7 km, outer half 19,764 m)` at `324 m` (`2 × L4`) step
    sampled from `VoronoiRockiesTerrain` with aerial haze and shared
    `u_asl_datum_m` (`ValleyDatumAslMeters = 2,400 m` at local `Y = 0`) /
    `u_asl_scale` shader uniforms so true 1:1 `~2,450–4,450 m` Rockies valleys
    and 13er/14er massifs tower on the skyline. Populates far-ring tree impostors
    driven by each `L3` cell's emergent `ConiferLAI` / `AspenLAI` (faded via
    `u_impostor_fade_in_m` / `u_impostor_fade_out_m`) alongside far-ring Large
    Boulders (`>= 1.5 m`) and Giant Granite Outcrops/Monoliths (`>= 4.0 m`)
    rendered via 80-triangle single-sided faceted low-poly proxies
    (`FarBoulderProxyMesh` / `FarOutcropProxyMesh`) partitioned into `16`
    boulder (`2` radial × `8` angular) and `24` outcrop (`3` radial × `8`
    angular) tight-AABB spatial sectors for real frustum and
    `VisibilityRangeEnd` culling governed by the **Boulders &
    Outcrops** LOD slider (default `L7 = 4,374 m`), prioritizes the camera look
    cone, builds on background workers with bounded per-frame uploads, unloads
    distant meshes, and renders cell-owned 3D trees, saplings, standing snags,
    fallen logs, shrubs, and boulders via `MultiMeshInstance3D` batching
    grounded on `TerrainField`. Rooted trees sink by `RootPlungeM` so buttress
    roots seat into root mounds with asymmetric protruding `SingleRoot` /
    `PineRoots` bases; hero cells (`1 m`) pack continuous biome ground cover and
    lush trail-edge vegetation (grass tufts, ferns, nettles, shrubs, bark
    debris, twigs, stumps, roots, and moss) alongside multi-scale angular scree
    blocks governed by the **Small Rocks** and **Plants & Grass** LOD sliders.
  - **Simulation vs. Rendering & LOD Decoupling:** Across the shell, the
    two-tier coverage and spin-up model maintains **Stage 1 (Stage A)** out to
    **`L9` (`39,366 m` / `12.2 mi` radius**, matching real Rockies skyline
    vistas and feeding `8+` miles of upstream drainage into `L8`) and spins up
    **Stages 2 + 3 + 4** (Stage B `2 m` carving + `2 m` Oct-1 Hydrology +
    `300 yr` Ecohydrology) together on **every cell inside `L8` (`13,122 m` /
    `4.1 mi` radius)** — prioritizing the survivor's sub-basin and `L8`-bounded
    upstream feeders first, then completing all of `L8`, and immediately
    queuing any new cell entering `L8` into the strict FIFO queue (with `>= 4`
    flush-batching) — strictly independent of camera draw distance. All 5
    Esc-menu LOD sliders (**Real Trees & Real Water**, **Boulders & Outcrops**,
    **Small Rocks**, **Plants & Grass**, and **Water FX**) end in
    **`Infinite`** so zero arbitrary visual distance cutoffs remain hidden;
    **Real Trees & Real Water** starts at `162 m (L4)` (with `TerrainStreamer3D`
    enforcing `MinLoadRadiusCells = 4` = `216 m` for chunk loading), stepping
    through `324 m (6×L3, default)`, `486 m (L5)`, `972 m (2×L5)`, `1,458 m (L6)`,
    and `Infinite`, and controls both 3D tree/impostor handoff AND the
    radius within which solved natural ridgeline sub-basins stay resident and
    step live in `Watershed2m-GPU` (composited into `u_surf_hydro_tex` and
    capped at `2.5 GB` VRAM when set to `Infinite`), while `TerrainStreamer3D`
    projects centered `L3 = 54 m` containers 1:1 from lossless `L0 = 2 m`
    simulation pages with zero distance-based state quantization.
  - `DynamicWaterRenderer3D.cs` — renders live `DynamicWaterField` shallow-water
    surfaces, seasonal river and lake ice cover, exhumed geology boulders, and
    the `F8` awake/active sub-block debug overlay.
  - `TurbulenceParticles3D.cs` — GPU 3D spray and splash turbulence particles
    driven by live `DynamicWaterField` velocity and Froude turbulence.
  - `Precipitation3D.cs` — 3-tier discrete 3D snowfall and rain with spatial
    wind, tree-trunk blocking, and Beer–Lambert canopy interception.
  - `SnowTracks3D.cs`, `SnowDeformMesh3D.cs`, and `SnowClods3D.cs` — two-cascade
    `1024×1024` snow-track clipmap, sliding `256×256` 3D displaced snow patch,
    and single-draw-call instanced crumbly snow clods with analytical cast
    shadows; snowpack SWE-to-depth conversion is unified across CPU, GPU, and
    shaders at `UnifiedWatershedConstants.SnowDensityKgM3 = 310 kg/m³`.
  - `RockiesSkyClouds3D.cs`, `BrightStarCatalog.cs`, and `LightningVisuals3D.cs`
    — volumetric 3D Rockies sky, clouds, lunar/sidereal star catalog,
    `CloudTransmittanceMap` ground shadows, and physical lightning bolt/flash
    visuals.
  - `LiveDevBridge.cs` and `SnowBenchMode.cs` — localhost dev HTTP bridge
    (`--live-bridge`) for live camera/shader/asset/prop tuning and fast-boot
    snow-deformation lookdev harness (`--snow-bench`).
  - `Survivor3D.cs` — articulated 3D survivor figure driven by walked distance,
    backpack/can load, and resting/sleeping posture.
  - `Palette.cs` — sky, sun, haze, directional light, and cloud color keyframes
    keyed to seasonal `40°N` solar elevation and cloud overcast.
  - `AudioController.cs` — field-recorded wilderness audio driven by true-scale
    ASL elevation (`~2,450–4,450 m`), real precipitation rate
    (`PrecipRateMmPerHour`), exact `FindNearestStream` stream proximity,
    physical acoustic thunder delay, and biomechanical footsteps.
  - `WeatherLayer.cs`, `WalkHud.cs`, `StatsInspector.cs`, `SessionRecorder.cs`,
    and `GodotMath.cs`.
  - **Volumetric 3D Rockies sky, lunar/sidereal astronomy, clouds, and ground shadows (`weather-design.md` §3.2–§3.3, §10):**
    Quarter-resolution `shader_type sky` + TAA renders pressure-scaled Rayleigh/Mie
    alpine sky, a cloud-occluded `~1.3°` `[D]` phased lunar disc (`CurrentLunarState`,
    perceptual wide-FOV Moon Illusion scale over exact astronomical ephemeris),
    a real `~1,200–1,500`-star Yale/Hipparcos catalog + Milky Way rotated by
    `40°N` `LocalSiderealTimeRad` (Polaris due North at `40°` elevation) and
    filtered by Schaefer (1990) / Krisciunas & Schaefer (1991) limiting
    magnitude (twilight, moonlight skyglow, horizon airmass, storm haze,
    volumetric cloud transmittance, and local campfire adaptation luminance), and
    four deterministic cloud regimes (`Cumulus` above Espy LCL $h_{\text{LCL}}$,
    3-stage `Cumulonimbus` thunderheads aligned with moving storm cells and
    lightning origins, sweeping `Cirrus -> Altostratus -> Nimbostratus`
    cold-front decks, and standing Chinook lenticular arch bands) driven directly
    by `RockiesWeatherModel`, while a sun-projected `256 × 256` `R8`
    `CloudTransmittanceMap` modulates directional sunlight `ATTENUATION` across
    terrain, snow, vegetation, and water shaders (`~0.7–1.1 ms` GPU budget at
    1080p `[D]`).

Run: open `godot/project.godot` in Godot 4.7 (.NET edition) and press F5.
`dotnet build MikeSurvival.slnx` compiles everything, the Godot project
included.

## Camera and movement

The camera is a third-person perspective `Camera3D` positioned behind and
slightly over the survivor's right shoulder, turning and pitching with mouse
look while staying above local terrain height.

  - **Mouse/trackpad look:** click the 3D view to lock look (`ConfinedHidden` +
    center recentering for Windows Precision Touchpads), or click-and-drag with
    left/right mouse button, or use arrow keys. Opening the `Esc` Pause Menu or
    All-Stats Inspector (`Tab`/`I`) or losing window focus frees the cursor
    automatically; closing resumes mouse look.
- **Movement:** `W`/`A`/`S`/`D` walk forward, backward, and strafe relative to
  facing at the selected pace preset (`1`–`5`), stepping `TerrainWorld` on a
  quarter-second fixed step grid.

## Controls

- `W`/`A`/`S`/`D` — move relative to facing.
- `Click` / `Drag` / `Arrows` — look / turn and pitch.
- `F2` — toggle mouse look / free cursor.
- `M` — toggle the live watershed topographic map overlay (`WatershedGenOverlay`; `M` or `Esc` closes).
- `X` — inspect nearest world feature within 10 m.
- `1`–`5` — pace presets (stand 0.0, slow 1.0, walk 1.4, brisk 1.8, fast-march 2.4 m/s).
- `T` — toggle cruise walk forward.
- `Space` — jump (`Jump` act).
- `P` — cycle backpack load (0, 5, 16, 25 kg).
- `C` — toggle 20 kg one-hand water can.
- `E` — eat 600 kcal meal.
- `Q` — drink 0.5 L water (`Shift+Q` drinks 0.5 L electrolyte water with 500 mg Na).
- `G` — cycle clothing kit (light 0.55 clo, trail 0.95 clo, winter shell 2.2 clo, arctic parka 3.4 clo).
- `K` — cycle all 9 Rockies weather presets (`Auto`, `Clear Warm`, `Chinook Wind`, `Windy Ridge`, `Upslope Rain`, `Thunderstorm`, `Winter Snow`, `Blizzard`, `Freezing Night`).
- `[` / `]` — nudge ambient air temperature down or up by 5 °C.
- `F` — toggle real food/water survival mode vs ambient fed/hydrated mode.
- `Z` — sleep eight hours (ends on wake hour or thermal wake-interrupt).
- `R` — rest awake until the legs tank reaches 60%.
- `Tab` / `I` (or click **All Stats**) — toggle the 44-stat All-Stats Inspector (exposing cardio, hydration, clothing, thermoregulation, environment including elevation ASL and station pressure, nutrition, and musculature rows).
- `V` — mute or unmute audio.
- `L` — append a row to the session log.
- `F3` — cycle live dynamic-water dirt carving speed (`LiveCarvingMorfac`: `1×`, `50×`, `250×`).
- `F4` — cycle calendar season jump (Jan 15, May 1, Jul 20, Oct 1).
- `F5` — cycle interactive dynamic-water tool (`Off`, `Drop Log`, `Drop Boulder`, `Dig Bed`, `Raise Berm`, `Remove Obstacle`).
- `F6` — rotate dynamic-water placed log angle in `15°` increments.
- `F7` — toggle dynamic-water placed log under-gap (`0.0` tight dam vs `0.25` leaky).
- `F8` — toggle dynamic-water debug overlay (awake/active sub-blocks and turbulence particles).
- `F9` (or `Ctrl+S`) — capture viewport screenshot and open feedback-note entry (`notes/feedback.md`).
- `+` / `-` or mouse wheel — dev time scale, 1× to 120×; `0` or `Backspace` pauses.
- `Esc` — open/close the centered Pause Menu (Month `1..12`, Time of Day `0..24 h`, Weather `Auto`/preset sliders, and 5 LOD distance sliders — **Real Trees & Real Water** starting at `162 m (L4)` with `MinLoadRadiusCells = 4 (216 m)` chunk clamp, **Boulders & Outcrops**, **Small Rocks**, **Plants & Grass**, and **Water FX**, all with `Infinite` rightmost and `Off` leftmost on the three detail sliders; `Apply`, `Resume`, `Exit Sim`).

## Command-line flags and headless verification

User command-line args after `--`: `--autowalk <preset>`, `--start-x <m>`,
`--start-z <m>`, `--yaw <deg>`, `--scale <index>`, `--hour <hour>`,
`--pack-kg <kg>`, `--weather <auto|clear|wind|chinook|rain|upslope|thunderstorm|snow|storm|blizzard>`,
`--weather-intensity <0-1>`, `--stats`, `--fresh-world`, `--no-world-cache`,
`--bake-play-assets [dir]`, `--no-play-assets`, `--live-bridge [port]`,
`--snow-bench`, `--verify-gpu-stageb`, `--verify-gpu-watershed`, and
`--shot <png path>` with `--shot-frames <count>`.

## Ground cover and understory placement

`TerrainStreamer3D` places ground cover (grass and sedge tufts, wildflower
drifts, ferns/forbs, shrubs) as a pure function of world position and
ecohydrology cell state, so a cell looks identical whether it is first seen
live, after a fast-forward, or from a loaded cache; player presence never
alters it. No elevation wall removes vegetation: the alpine tundra
(`~3,400–4,100 m`) keeps its sedge/cushion-plant turf, forbs, and wildflowers
wherever the cell's grass LAI, light, and surface class support them.

- **Understory light.** Light reaching the forest floor is
  `L = (1 − crownShade) · (0.5 + 0.5 · T_cell)`, with `crownShade` the
  per-vertex conifer/aspen crown mask and `T_cell` the cell
  `CanopyTransmittance`. Instance density multiplies by
  `D(L) = F + (1 − F) · L` with shade-tolerant floor `F = 0.20` `[D]`
  (grouseberry/whortleberry, sedges, ferns, and forbs persist at a small
  fraction of full light under spruce–fir). Counts use stochastic rounding of
  the expected value from the site's own seeded RNG, so density falls smoothly
  with shade instead of switching off at a threshold.
- **Grass and sedge tufts** scale by `D(L)` and the cell grass LAI
  (`GrassLai`, live + cured biomass); there is no separate elevation density
  factor.
- **Wildflower drifts** accept a site with probability
  `smoothstep(0.35, 0.80, L)` floored at `0.08` `[D]` (forbs need more light
  than sedges), on grass or turf-dirt surfaces, with drift count scaled by the
  cell grass LAI.
- **Conifer needle-duff collar.** Duff replaces grass only within the crown-drip
  radius `r = clamp(0.8 + 0.09 · h, 1.2, 3.2) m` `[D]` (spruce–fir crown radius
  `≈ 0.1 · height`), falls off smoothly from the trunk, covers at most `60 %`
  `[D]` of the ground even at the trunk, and is patchy (1.5 m value noise keyed
  to world position, identical across cell seams). Remaining ground keeps grass,
  forbs, and moss/fern cover.
- **Tree-base and moist-shade cover.** Each mature conifer and aspen carries
  fern/forb/moss-type understory clusters around the trunk and on moist shaded
  ground; counts scale with `D(L)` and the water-wetness sample.
- **Rock surfaces.** Bare-rock vertices host sparse tufts, cushion plants, and
  forbs only in soil pockets: concave, gently sloped spots where regolith
  collects (convergent topography; slope below `~29°`), at a density set by cell
  grass LAI. Steep convex rock stays bare.
- **Standing dead trees.** A tree renders as a snag only when the model marks it
  dead (`DeadnessByte = 255`). Partial dieback of living, drought-stressed trees
  (`DeadnessFrac` below 1) keeps the living crown mesh. Subalpine conifers use
  the same crown width scale as other conifers; stunted treeline stems render
  through the same path at the model's krummholz heights with larger wind-lean.
