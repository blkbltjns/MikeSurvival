# 3D Shell — Design

The playable build can pre-warm the same world, clock and weather as a normal
launch. During pre-warming, Godot reports completed routing batches for the
starting watershed without changing GPU submission frequency. The build script measures
the timeout from the last startup milestone or completed batch [D], waits
for loaded terrain on its own bridge and checks for cache write failures.

The build console names each stage and shows elapsed time. During watershed
initialization it reports the basin index and completed routing minutes.
The progress bar tracks the fraction of routing minutes completed [D]. It estimates remaining
simulation time from the measured rate on this run. Cache headers
identify expected hits, and the actual load result corrects
the estimate. A cache hit completes water preparation after the validated load. The console
reports completion only after Godot confirms the starting cells are loaded.

The renderer prepares one row of 16 m blocks per frame [D] in a staging buffer for the local snow, subsurface wetness and deposit texture. Each parallel block reads the same sample grid used by the surface projection. The renderer only publishes the fully filtered window, with its corresponding world origin, after all rows agree on the watershed revision and window location. An invalidated build restarts while the last complete texture remains visible. This work is visual only.

With `--profile-watershed` the game logs elapsed wall time for each completed minute of surface routing, including transfer and queue synchronization. The live bridge reports local ice thickness, water depth and flow, precipitation in mm/h and the snow fraction of that precipitation. Profiling exposes separate viewport CPU and GPU milliseconds. `--profile-loading-screen` keeps the normal loading sequence with a live bridge. A profiling session can set the projected mesh error in pixels at 900p through POST /bench/mesh-lod (pixels) for fixed-camera measurements. Window changes normalize this error to the internal rendering height. For stationary profiling, POST /bench/render with an omit value isolates the contribution of a rendering group (trees, rocks, plants, debris, horizon, ground, water or all props). The value none restores normal drawing. The profiler only masks submitted render instances. Simulation state and draw distances stay unchanged. With `--profile-cache-dir` the benchmark stores just its physical basin snapshots under the specified directory and builds fresh visual meshes on each run. The profiler times each minute separately, including live pacing waits, and separately logs the time yielded to graphics and the number of paced submissions. Normal-speed play supplies a [routing deadline](watershed-dispatch.md) to the background worker. Fast-forward and catch-up use unrestricted throughput. POST /bench/routing-gap (seconds) requests a bounded gap between completed multi-minute routing submissions for a fixed-camera contention test. Zero releases the worker. The timing log marks both boundaries. No physical step is dropped. All weather forcing, time steps, routing and erosion remain active.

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
  (`VoronoiRockiesTerrain`), continuous watershed Stage B carving
  unpacked into uniform lossless paged `StageBL3Container` storage
  (`StageBCoverageManager`, `IStageBSubBasinCompute`),
  continuous `2 m` live watershed hydrology (`UnifiedWatershedPartition`,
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
    surveyed watershed directly from a single contiguous `L2 = 18 m`
    Stage A patch (`ExportResamplePatch`) and workgroup-culled
    `RockiesGeologyField` inputs, executes 30 continuous `2 m` Holocene
    landscape-evolution steps using ping-pong active-tile dirty-bit skipping
    over `16 × 16` workgroups with `K = 16` LDS sweeps, and publishes
    [compact terrain pages](stage-b-storage.md) through `StageBCoverageManager`.
  - `GpuWatershedCompute` (embedded `Shaders/watershed_2m_vertical.glsl`,
    `watershed_2m_build_tiles.glsl`, `watershed_2m_surface_swe.glsl`,
    `watershed_2m_pack_clipmap.glsl`) — strictly Vulkan GPU-only implementation
    of `IUnified2mHydrologySource` (fail-fast, zero CPU fallback): owns a
    dedicated `Watershed2m-GPU` background thread with its own
    `VulkanComputeDevice`. Static ground and evolving hydrology cover the
    complete [surveyed watershed](stage-b-network.md). All visible solved
    watersheds contribute to the shared `512 m` RGBA16F
    `LiveClipmapSnapshot` (`~0.1 ms` snapshot upload, zero main-thread GPU sync
    stalls) so live `2 m` hydrology can form new creeks and seeps on any
    saturated `L0` cell; Stage-1 Oct-1 spin-up `drainSurfaceExcess = 1` + Stage-2
    final `6 h` = `360` canonical 1-min ticks, Day 1+ `1-min` vertical + sparse
    `Tile16x16` `DispatchIndirect` `0.0625 s` SWE on 0.5 m wet cells, live `2 m` `ApplyTerrainDelta2m`, full resident basin snapshots
    (`PublishResidentHydrology` / `TrySampleAt`), binary disk
    cache at `DiskCacheVersion = 38`, verified directly in
    `tests/MikeSurvival.Model.Tests` and via `--verify-gpu-watershed`.
- `godot/` — the Godot 4.7 (.NET) project (`project.godot`, `main.tscn` rooted
  on `Node3D`), built from code:
  - `Main.cs` — builds `TerrainWorld`, attaches `GpuStageBCompute`
    (`AttachStageBCompute`) and `GpuWatershedCompute`
    (`AttachUnified2mHydrology`) from `MikeSurvival.GpuCompute`, drives WASD
    movement and mouse/trackpad look,
    positions the behind-the-back perspective `Camera3D` (`Far = 72,000 m`),
    coordinates streaming, deterministic feature inspection, `DirectionalLight3D`
    (sunlight by day, Krisciunas–Schaefer phased moonlight at `~0.25–0.32 lux`
    down to `~0.001 lux` starlight at night) and `WorldEnvironment` (alpine
    aerial-perspective blue-grey haze and high sun/canopy shadow contrast) from
    `Palette`, centered `Esc` Pause Menu (`Month`/`Time`/`Weather` sliders plus
    5 LOD distance sliders — **Real Trees**, **Boulders & Outcrops**,
    **Small Rocks**, **Plants & Grass**, and **Water FX** — all with `Infinite` as
    the rightmost slot, and `Off` leftmost on Small Rocks, Plants & Grass, and Water
    FX; `Apply`/`Resume`/`Exit Sim`), HUD, audio, weather, and session recording.
  - **Daylight rendering [D].** AgX camera exposure gains 0.55 stops in
    unobstructed daylight, weighted by solar elevation and direct-beam
    transmission. Night retains the lunar and stellar exposure. Clear-sky
    fill combines the analytical sky irradiance with a less saturated
    hemispheric component for light reflected by the surroundings. Both
    components follow the existing daylight, cloud and storm signals.
    Two blended directional shadow cascades share a 4096² atlas and span
    180 m, with the first covering the nearest 18 m. A 40 m caster margin
    includes overhead crowns. Exposed roots, woody brush, fallen sticks
    and grass blades in detailed cells cast shadows into the same map as
    the canopy and terrain. Grass blades use the main viewport camera for
    their distance fade in both the shadow and color passes.
    Material occlusion modulates indirect illumination at roots, stones
    and fallen wood. The sky shader computes
    clear-air extinction for its own layers. Screen-space fog still
    attenuates terrain and obscures the sky in precipitation and overcast.
    These camera and shading settings have no effect on weather, irradiance,
    snowmelt, growth, visibility queries or terrain.
  - **Per-subsystem dedicated async worker architecture:** `StageA-L9`,
    `StageB-L7` + `StageB-GPU` (dedicated thread-owned `VulkanComputeDevice`),
    `Ecohydrology-L7`, `Watershed2m-GPU` (dedicated thread-owned
    `VulkanComputeDevice`), and `Weather-Wind` all run on
    dedicated background threads. The main thread reads published snapshots,
    updates the nearby water mesh projection, handles input, HUD and audio,
    and applies SceneTree changes.
  - `GodotClipmapUploader.cs` — thin shell uploader converting
    `GpuWatershedCompute.LiveClipmapSnapshot.Rgba16fBytes` into Godot's
    `256 × 256` `RGBA16F` `ImageTexture` bound as `u_surf_hydro_tex`.
  - `WorldStartupCache.cs` stores startup chunks and horizon meshes in binary format 45, including the near-ground water support mask.
    The header checks seed, start cell, origin, cell size, radius, calendar timestamp and weather forcing.
    Each chunk also checks LOD, edge stitching, Stage B readiness, and feature, bed and water revisions. Startup re-samples the published watershed for water geometry. Each hydrology revision refreshes both dry and wet cells. Published water stages determine both mesh resolutions.
  - `WatershedGenOverlay.cs` — live watershed map overlay sampling `L3 = 54 m`
    cells framed in `L5 = 486 m` windows directly from `VoronoiRockiesTerrain`,
    `UnifiedWatershedPartition`, and `StageBCoverageManager` with USGS 5-zone
    Rockies palette [2,420–4,400 m] ASL, solved Stage B terrain coverage,
    and the active ridgeline divide outline. The overlay displays terrain and calculation coverage only.
  - `WildernessAssets.cs` — loads CC0 Poly Haven photogrammetry `.gltf`/`.glb`
    models and CC-BY-4.0 rooted `.glb` tree models (`RootPlungeM` ground-collar
    offset, attributed in `godot/assets/CREDITS.md`), compiles the 11-layer
    `Texture2DArray` PBR terrain shader (`grass`, `dirt`, `rock`, `snow`,
    `gravel`, `road`, `sand`, `mud`, `moss`, `lichen_rock`, `duff`) with
    patchy moss on woodland humus, triplanar scree/cliff mapping, and
    distant canopy blending from the horizon mesh's leaf-area-derived cover.
    Beyond the tree impostors, the renderer composites the unresolved crowns
    over the ground, including snow, using the canopy cover from the same
    leaf-area summaries [D]. The uncovered fraction retains the terrain
    material. The asset loader applies ground-seam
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
    tint) combined with world-space procedural alpine granite relief
    (`eval_alpine_granite_relief`, distance-filtered across `0.55 m^-1` fine
    facets, `0.11 m^-1` dipping joint blocks and stepped gneiss strata shelves,
    and `0.022 m^-1` macro glacial arête buttresses with vertical frost-shatter
    fissures), Whiteout world-space triplanar normal reorientation applied
    directly to view-space `NORMAL` on rock/cliff faces (bypassing sheared
    `TANGENT`), and weathered Colorado Front Range granite albedo (`0.21–0.36`
    sunlit quartz-feldspar faces, `0.06–0.12` deep crevices, vertical
    iron-stained meltwater streaks). The granite shader scales its mineral palette
    by the local contrast of the rock scan relative to its mean linear luminance
    (`~0.036`). Loose scree retains the shadows between photographed stones.
    Snow-on-rock shedding and mid/far couloir
    retention evaluate the faceted rock normal (`rock_wn.y`), stepped strata
    shelves, and protruding granite ribs with sharp transitions, while
    `eval_snow_3d_grain` filters the wind-aligned `~9 m` meso sastrugi and
    `~40 m` drift normals by the terrain footprint of a pixel. Each band
    fades over four to two pixels per shortest wavelength [D], preserving
    resolved relief on distant slopes without modifying snow coverage.
    `grass`/`dirt` ground becomes bare rock only on genuinely steep,
    uncanopied faces (full exposure beyond `50°`, none below `~40°`, scaled
    down by canopy cover). `grass`, `dirt`, and moss surface classes therefore
    read as green and brown turf, duff, and humus at every distance and
    elevation. Atmospheric perspective comes solely from the `WorldEnvironment`
    fog. Terrain and prop shaders add no haze of their own. On exposed ground
    the photographed soil, moss and litter retain their linear reflectance
    and fine normal detail. Canopy and contact occlusion attenuate indirect
    light, leaving shadow maps to control direct sun. Snow retains the
    shading shared with the snow deformation mesh. Terrain texture transitions
    are anchored in absolute world coordinates. Ground and canopy weights
    control the patches of dry litter, with denser duff close to trunks
    and up to `~35%` moss in moist shade [D]. Ground cover (grass tufts, wildflowers,
    understory herbs, shrubs) fades out only at the **Plants & Grass** LOD
    distance, not at a hardcoded shader range. Conifer, aspen, and sapling
    crowns keep `85%` of their indexed foliage patches at the near LOD
    (`NearFoliageKeepFraction`, `1.05×` expansion about each patch centre).
    Each patch is a connected component of triangles sharing vertex indices.
    The conifer needle surface contains 3,908 patches of 1–13 triangles,
    the first aspen 682 patches of eight triangles, and the fir sapling
    6,881 patches of up to 15 triangles. Whole-patch selection retains
    about 11.5k of 13.5k conifer triangles near the viewer and 6.7k at
    `Lod2` [D]. Projected mesh LODs also keep or remove each patch as a
    unit, preserving shared edges and the branch texture on each patch.
    Conifer needles and saplings
    sample the same directional cloud transmission as their trunks. Conifer
    trunks and their fluted root collars share the two-metre Poly Haven
    Pine Bark colour, normal, occlusion and roughness scan. The stem wraps
    the nearest whole number of tiles around the bole [D] and filters them
    with mipmaps. Standing and fallen snags share a strip of exposed grain
    and matching normals from the Poly Haven dead tree trunk scan, wrapped
    along the wood fibres. Limb grain follows each stub from its swollen
    union to the splintered end. The branch collar's cross section and shading
    normals blend into the stem. Broken ends have an oblique fracture and
    exposed fibres of unequal length, with separate normals on ruptured ends.
    Standing snag stems are weathered grey-brown bark-off wood
    (`~0.22` linear albedo). Exposed roots retain the fissured bark of
    the conifer root collar [D]. The heartwood at broken ends retains its growth rings.
    The conifer mesh importer excludes disconnected root fragments below the
    collar. Exposed roots overlap the flared trunk inside its surface,
    taper from a broad buttress and follow the sampled soil profile along
    the runner and across its lateral branches [D]. Both the curved runner
    and side forks dive into the soil before the terminal face. At the base
    of each pine, the bark to duff transition accounts for the buried collar.
    Bark texture seams run beneath the roots. Root batches
    cast shadows within their visible range and retain the curved silhouette
    at close distances.
  - `WildernessAssets.PlayBaker.cs` — offline pre-baked asset pipeline
    (`PlayAssetsFormatVersion = 12`, `res://.play_assets`) generated via
    `--bake-play-assets` (bypassable with `--no-play-assets`) storing
    pre-processed PBR textures, meshes, materials, and shaders for fast launch.
  - `TerrainStreamer3D.cs` — projects centered `L3 = 54 m × 54 m` containers
    (`27 × 27` `L0 = 2 m` ground cells) 1:1 into GPU LOD/`MultiMesh` render
    batches around the survivor (`DefaultLoadRadiusCells = 6` = `324 m`,
    `MinLoadRadiusCells = 4` = `216 m` clamp so the `Real Trees`
    slider's `162 m (L4)` start always keeps at least `4` near rings loaded,
    range `4..27` cells = `216..1,458 m` L6 and `32` cells = `1,728 m` at
    `Infinite`, `FloatingOriginThresholdM = 54 m`, chunk sync keyed by
    `(CellFeatureRevision, BedRevision, Unified2mHydrologyRevision)` so live
    dynamic water ripples never trigger chunk or feature rebuilds) in
    three exact-divisor LOD tiers (`1 m` hero / `2 m` L0 / `6 m` L1 with
    crack-free `2 m ↔ 6 m` outer-edge stitching and vertical edge skirts), plus
    a `WorldGrid`-aligned 4-ring `FarRing` alpine horizon mesh: Ring 1 `L6
    (1,458 m)` at `27 m` step, Ring 2 `L7 (4,374 m)` at `54 m` step,
    Ring 3 `19,764 m` at `162 m` step (`244 × 244` cells), and Ring 4 `58,320 m` at `243 m` step (`480 × 480` cells) [D].
    Ring 4 reads height at half-L5 spacing, with canopy summary samples at L5 spacing [D].
    Outer-ring terrain and canopy read horizon elevation without growing Stage A. The rings use aerial haze and shared
    `u_asl_datum_m` (`ValleyDatumAslMeters = 2,400 m` at local `Y = 0`) /
    `u_asl_scale` shader uniforms so true 1:1 `~2,450–4,450 m` Rockies valleys
    and 13er/14er massifs tower on the skyline. Populates far-ring tree impostors
    driven by each `L3` cell's emergent `ConiferLAI` / `AspenLAI`. Tree impostor
    fades use the main view position across color and shadow passes. The
    crossed tree cards share a rounded crown lighting normal derived from
    lateral position around the stem. Alpha testing favours the broadside
    cards where silhouettes overlap. Sampling a finer mip and retaining
    partial coverage below the crown keeps narrow trunks connected [D].
    Large blocks from resident Stage B inventories use the same diameter,
    height, strike and burial on local and horizon meshes. The renderer fits
    each 80-triangle proxy to its source asset bounds before scaling to the
    block and transforming facet normals by the inverse transpose for light
    and snow interception. It partitions those single-sided proxies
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
    vistas and feeding upstream drainage across the `L9` terrain horizon into
    `L7`) and spins up Stage B terrain and 300-year forest history across the
    `4,374 m` `L7` sector.
    The Stage A worker expands the outer terrain while Godot loads assets.
    Interactive and automated loads activate the entire watershed at the requested
    point. The remaining terrain and forests enter the background queue. A
    terrain commit or a clipmap overlap cannot request water simulation.
    On a change of watershed the worker restores the paused state or loads
    the epoch from cache or full spin-up. It then [replays elapsed whole
    minutes](watershed-streaming-design.md#2-watershed-discovery-and-scheduling)
    with the recorded weather before publishing water.
    Water tools wait for an accepted location and published hydrology. The
    complete brush bounds must lie on available columns so a single stroke
    cannot modify half a footprint across a divide. Obstacle removal checks
    the owner's coverage before withdrawing the original displacement.
    Camera draw distance does not set watershed boundaries. All 5
    Esc-menu LOD sliders (**Real Trees**, **Boulders & Outcrops**,
    **Small Rocks**, **Plants & Grass**, and **Water FX**) end in
    **`Infinite`** so zero arbitrary visual distance cutoffs remain hidden;
    **Real Trees** starts at `162 m (L4)` (with `TerrainStreamer3D`
    enforcing `MinLoadRadiusCells = 4` = `216 m` for chunk loading), stepping
    through `324 m (6×L3, default)`, `486 m (L5)`, `972 m (2×L5)`, `1,458 m (L6)`,
    and `Infinite`, and controls 3D tree/impostor handoff, while `TerrainStreamer3D`
    projects centered `L3 = 54 m` containers 1:1 from lossless `L0 = 2 m`
    simulation pages. Cells with current watershed inundation retain a 1 m base mesh. The two near tiers refine the [ground at the water margin](dynamic-water-design.md#ground-at-the-water-margin) to 0.25 m [D]. Edge-adjacent terrain steps through 2 m before reaching 6 m.

    On the refined mesh the snowbank repose distance follows the continuous open-water contour of the reconstructed half-metre controls at the shared 0.25 m posts [D]. Elsewhere the 1 m and 2 m terrain uses point samples at control corners and at centres along mixed edges. Between posts, a quadratic correction from the measured distance gradients reconstructs snow optical thickness. The snow normal follows the repose slope down to its toe. The correction vanishes at each post and has no effect on the stream surface or bed. Non-uniformly scaled deadwood and rocks use inverse-transpose normals for world-space snow retention and contact shading.

    Plant meshes retain their distance LOD, with Plants & Grass defaulting to 54 m. High-detail bark, dry branches, stump cover and ground root meshes use 9 m render batches [D] so a nearby instance cannot select the highest resolution for distant copies across the cell.
    Riparian shrubs use the wetted-channel footprint test. Upland herbs also require
    unsaturated soil. Exposed banks with suitable substrate can support herbs
    and organic forest-floor relief.
  - `DynamicWaterRenderer3D.cs` visualizes the [published water controls](dynamic-water-design.md#presentation).
    Each 0.5 m control carries affine stage and signed depth. Positive portions
    are clipped against the point terrain. Vertical strips connect wet faces
    across control and block boundaries. The outer mesh uses wet-neighbor
    derivatives. A separate 0.25 m point grid supplies turbulence and ice.
    Focus and mesh residency affect only presentation. The renderer also
    displays player obstacles and the `F8` water mesh overlay.
    `TerrainStreamer3D` renders geological rock deposits. The terrain shader
    consumes a three-channel surface texture carrying snow depth, subsurface
    wetness and accumulated sediment deposition.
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
  - Live water diagnostics sample the connected wet section perpendicular to local flow at 0.25 m intervals out to 15 m per bank [D]. Width, mean and maximum depth and integrated signed normal flux are local estimates. A truncated section is flagged.
  - `LiveDevBridge.cs` and `SnowBenchMode.cs` — localhost dev HTTP bridge
    (`--live-bridge`) for live camera/shader/asset/prop tuning (exposing
    `/shader/code` and `/shader/set` for `"sky"`, `"cloud_shadow"`, `"terrain"`,
    `"snow_deform"`, `"snow_clods"`, `"water"`/`"hydrology_water"`/`"hydrology_stream"`,
    `"wet_river_rock"`, `"ground_seam_back"`, `"ground_seam_double"`,
    `"foliage_fade"`, `"aspen_leaf"`, `"deciduous_shrub"`,
    `"grass_seasonal"`, `"wildflower_seasonal"`, `"precipitation_3d"`, and
    `"spindrift_3d"`) and fast-boot snow-deformation lookdev harness
    (`--snow-bench`).
  - `Survivor3D.cs` — articulated 3D survivor figure driven by walked distance,
    backpack/can load, and resting/sleeping posture.
  - `Palette.cs` — sky, sun, haze, directional light, and cloud color keyframes
    keyed to seasonal `40°N` solar elevation and cloud overcast.
  - `AudioController.cs` — field-recorded wilderness audio driven by true-scale
    ASL elevation (`~2,450–4,450 m`), real precipitation rate
    (`PrecipRateMmPerHour`), distance-weighted kinetic power from moving watershed water and local turbulence,
    physical acoustic thunder delay, and biomechanical footsteps.
  - `WeatherLayer.cs`, `WalkHud.cs`, `StatsInspector.cs`, `SessionRecorder.cs`,
    and `GodotMath.cs`.
  - **Volumetric 3D Rockies sky, lunar/sidereal astronomy, clouds, and ground shadows (`weather-design.md` §3.2–§3.3, §10):**
    The game opens fullscreen at the desktop resolution [D]. The 3D scene uses
    one rendered pixel per output pixel with temporal antialiasing, including
    in windowed mode. The 1600 × 900 canvas sets the HUD layout. The live
    bridge reports the window and viewport dimensions, 3D scale and TAA state.
    Projected mesh LOD tolerances scale with render height above 900 pixels.
    Two sun shadow cascades cover 180 m.
    The full-resolution cloud pass in `shader_type sky` renders pressure-scaled Rayleigh/Mie
    alpine sky, a cloud-occluded 0.518° lunar disc using NASA LRO surface
    color and model phase flux, and 8,874 J2000 stars plus the NASA SVS
    faint Milky Way. Both star layers rotate with `LocalSiderealTimeRad`
    at 40°N. The stars are
    filtered by Schaefer (1990) / Krisciunas & Schaefer (1991) limiting
    magnitude (twilight, moonlight skyglow, horizon airmass, storm haze,
    volumetric cloud transmittance, and local campfire adaptation luminance).
    The sky includes four deterministic cloud regimes (`Cumulus` above Espy LCL $h_{\text{LCL}}$,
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
- Water and bed evolution consume elapsed world time in bounded work slices. The worker retains pending time until simulated.
- `F4` — cycle calendar season jump (Jan 15, May 1, Jul 20, Oct 1).
- `F5` — cycle interactive dynamic-water tool (`Off`, `Drop Log`, `Drop Boulder`, `Dig Bed`, `Raise Berm`, `Remove Obstacle`).
- `F6` — rotate dynamic-water placed log angle in `15°` increments.
- `F7` — toggle dynamic-water placed log under-gap (`0.0` tight dam vs `0.25` leaky).
- `F8` — toggle dynamic-water debug overlay (wet and total mesh blocks and turbulence particles).
- `F9` (or `Ctrl+S`) — capture viewport screenshot and open feedback-note entry (`notes/feedback.md`).
- `+` / `-` or mouse wheel — dev time scale, 1× to 120×; `0` or `Backspace` pauses.
- `Esc` — open/close the centered Pause Menu (Month `1..12`, Time of Day `0..24 h`, Weather `Auto`/preset sliders, and 5 LOD distance sliders — **Real Trees** starting at `162 m (L4)` with `MinLoadRadiusCells = 4 (216 m)` chunk clamp, **Boulders & Outcrops**, **Small Rocks**, **Plants & Grass**, and **Water FX**, all with `Infinite` rightmost and `Off` leftmost on the three detail sliders; `Apply`, `Resume`, `Exit Sim`).

## Command-line flags and headless verification

User command-line args after `--`: `--autowalk <preset>`, `--start-x <m>`,
`--start-z <m>`, `--yaw <deg>`, `--scale <index>`, `--hour <hour>`,
`--pack-kg <kg>`, `--weather <auto|clear|wind|chinook|rain|upslope|thunderstorm|snow|storm|blizzard>`,
`--weather-intensity <0-1>`, `--stats`, `--fresh-world`, `--no-world-cache`,
`--bake-play-assets [dir]`, `--no-play-assets`, `--live-bridge [port]`,
`--skip-watershed` (skip 2 m GPU watershed routing startup/spinup for non-hydrology visual checks),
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
  (`GrassLai`, live + cured biomass). Each blade's UV strip supplies a stable
  identity and position along the blade. Within an existing tuft, leaf arches
  vary with blade identity and tuft orientation [D]. The roots stay fixed.
  The material uses the tuft's shade, dryness and seasonal curing to distinguish
  lower stems from exposed tips. The two sides of each thin blade transmit a
  fraction of incident sunlight, with less transmission at the stem [D].
  Tufts taper in height before losing width across the Plants & Grass fade
  interval [D]. The terrain material uses that same interval to transition
  both grass and understory-bearing soil to the average tint of standing
  foliage. The material reads projected cover from the cell's standing
  grass LAI, including cured biomass, with a leaf projection of 0.5 [D].
  The four resident L3 samples touching a corner contribute equally there.
  Edges linearly interpolate those shared values at every mesh resolution.
  The interior blends back to the cell's own cover at its center. Where
  a contributing sample is unavailable the corner uses the underlying
  soil or turf. The projected layer fades back to this base material over
  one L3 width inside the first possible horizon triangle [D].
  The ground texture retains photographed stems, moss, sticks and gaps.
  Under a crown the canopy and trunk weights determine the humus coverage.
  Light needles extend over the edges of that layer without exposing turf
  through the dark gaps in the litter photograph. Color and surface normal
  use the same mask, with finer soil roughness confined to uncovered soil [D].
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
