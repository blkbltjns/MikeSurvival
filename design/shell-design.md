# 3D Shell — Design

An unbounded 3D wilderness playground in Godot 4 .NET: the survivor walks freely
across an infinite deterministic landscape viewed from an over-the-shoulder
behind-the-back camera, while **`64 m × 64 m` (`210 × 210 ft`) macrocell**
containers (packing `32 × 32 = 1,024` **`2 × 2 m` (`6.5 × 6.5 ft`) physical
ground cells**) stream with floating-origin rebasing from pure deterministic C#
physics and ecohydrology driven by one shared `worldSeed` (zero LLM calls
anywhere in world, watershed, or vegetation generation, placement, or evolution),
and the body-model meters, audio, and weather react live.

## Projects

- `src/MikeSurvival.Model` — the body model, unbounded `TerrainField`,
  `2 m` physical ground tiles (`LocalErosionTile`) and natural sub-basin
  `2 m` watershed solver (`UnifiedWatershedPartition`, `UnifiedWatershedSolver`,
  `IUnified2mHydrologySource`) inside `64 m` streaming/ecohydrology macrocell
  containers (`GetCellFeatures(subX, subZ)`, `WorldFeature`), `TerrainWorld`,
  and the 1D `Route`/`World` used by headless scenarios, all on netstandard2.1.
- `src/MikeSurvival.WalkSim` — the bridge on netstandard2.1, holding the frame
  read model (`WorldReadout`) and `PacePresets`.
- `godot/` — the Godot 4.7 (.NET) project (`project.godot`, `main.tscn` rooted
  on `Node3D`), built from code:
  - `Main.cs` — builds `TerrainWorld`, drives WASD movement and mouse/trackpad
    look, positions the behind-the-back perspective `Camera3D` (`Far = 28000 m`),
    coordinates streaming, deterministic feature inspection, `DirectionalLight3D`
    (sunlight by day, Krisciunas–Schaefer phased moonlight at `~0.25–0.32 lux`
    down to `~0.001 lux` starlight at night) and `WorldEnvironment` (alpine
    aerial-perspective blue-grey haze and high sun/canopy shadow contrast) from
    `Palette`, centered `Esc` Pause Menu (`Month`/`Time`/`Weather` sliders with
    `Apply`/`Resume`/`Exit Sim`), HUD, audio, weather, and session recording.
  - `GpuWatershedCompute.cs` (`godot/Shaders/watershed_2m_vertical.glsl`,
    `watershed_2m_build_tiles.glsl`, `watershed_2m_surface_swe.glsl`,
    `watershed_2m_pack_clipmap.glsl`) — Godot 4.7 Vulkan `RenderingDevice` GLSL
    compute implementation of `IUnified2mHydrologySource` (`16 B`
    `UnifiedCell2mStatic` + `32 B` ping-pong `UnifiedCell2mDynamic` SSBOs across
    natural `1.8–8.5 sq mi` / `<= 12M`-cell sub-basins, `< 1.4 GB` VRAM,
    Stage-1 Oct-1 spin-up `drainSurfaceExcess = 1` + Stage-2 final `6 h` = `360`
    canonical 1-min ticks, Day 1+ `1-min` vertical + sparse `Tile16x16`
    `DispatchIndirect` `0.25 s` SWE with `20×20` LDS 2-substep fusion, live `2 m`
    `ApplyTerrainDelta2m`, `20 KB` GPU-gathered `25×25` local CPU readback window
    `ReadLocalWindow`, and `gpu_watershed_v1.bin` warm disk cache).
  - `WildernessAssets.cs` — loads CC0 Poly Haven photogrammetry `.gltf`/`.glb`
    models and CC-BY-4.0 rooted `.glb` tree models (`RootPlungeM` ground-collar
    offset, attributed in `godot/assets/CREDITS.md`), compiles the 10-layer
    `Texture2DArray` PBR terrain shader (`grass`, `dirt`, `rock`, `snow`,
    `gravel`, `road`, `sand`, `mud`, `moss`, `lichen_rock`) with continuous
    velvety moss carpet on woodland humus, triplanar scree/cliff mapping, and
    distant evergreen forest-canopy blending past 300 m, and applies
    ground-seam shaders wrapping mossy humus onto tree buttress roots and
    photographed `lichen_rock` onto boulders and outcrops. Binds the world-locked,
    texel-snapped `256 × 256` (`512 × 512 m` at exact `2.0 m/texel`) `RGBA16F`
    `u_surf_hydro_tex` clipmap packed directly on GPU by
    `watershed_2m_pack_clipmap.glsl` (`R`: snow depth, `G`: soil saturation mud
    darkening, `B`: surface water depth puddles/trickles/creeks, `A`: flow
    speed/wetness) feathered over `220..254 m` into `u_snow_lut_tex` across
    terrain and `SnowDeformMesh3D`.
  - `TerrainStreamer3D.cs` — projects `64 m × 64 m` macrocell containers (`32 × 32`
    `2 m` ground cells) 1:1 into GPU LOD/`MultiMesh` render batches around the
    survivor (`LoadRadiusCells = 5`, ~350 m radius, keyed by `(CellFeatureRevision,
    BedRevision, CarveRevision, WaterStageRevision)`) in three LOD tiers (1 m
    hero / 2 m near / 8 m canopy horizon with vertical edge skirts), plus a
    3-tier nested `FarRing` alpine horizon mesh (`300–1,408 m` at `32 m` step
    and `1,408–3,840 m` at `96 m` step with 14 m inner skirts and canopy
    impostors driven directly by each `64 m` cell's emergent `ConiferLAI` /
    `AspenLAI`, plus Ring 3 Distant Cordillera `3,840–26,880 m` at `320 m` step
    `~16.7 mi` out sampled from `VoronoiRockiesTerrain` with aerial haze and
    shared `u_asl_datum_m` / `u_asl_scale` shader uniforms so true 1:1 `4,000–4,450 m`
    13er/14er massifs tower on the skyline without inflating vertex counts, paired
    with `WatershedGenOverlay`'s USGS 5-zone Rockies palette `[2,420–4,400 m]`
    ASL and physical Hey & Thorne river widths $W(Q) = 2.73\sqrt{Q}$) rebuilt
    only on startup and 256 m floating-origin rebases,
    prioritizes the camera look cone, builds at most 4 meshes per frame,
    unloads distant meshes, and renders cell-owned 3D trees, saplings, standing
    snags, fallen logs, shrubs, and boulders via `MultiMeshInstance3D` batching
    grounded on `TerrainField`. Rooted trees sink by `RootPlungeM` so
    buttress roots seat into root mounds with asymmetric protruding
    `SingleRoot` / `PineRoots` bases; hero cells (`1 m`) pack 2,800
    clusters/cell of continuous biome ground cover and lush trail-edge
    vegetation (grass tufts, ferns, nettles, shrubs, bark debris, twigs,
    stumps, roots, and moss) alongside multi-scale angular scree blocks
    (0.35–1.35 m visible to 110 m, 0.14–0.50 m visible to 65 m).
  - `Survivor3D.cs` — articulated 3D survivor figure driven by walked distance,
    backpack/can load, and resting/sleeping posture.
  - `Palette.cs`, `WeatherLayer.cs`, `WalkHud.cs`, `StatsInspector.cs`,
    `AudioController.cs`, and `SessionRecorder.cs`.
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
- `X` — inspect nearest world feature within 10 m.
- `1`–`5` — pace presets (stand 0.0, slow 1.0, walk 1.4, brisk 1.8, fast-march 2.4 m/s).
- `T` — toggle cruise walk forward.
- `Space` — jump (`Jump` act).
- `P` — cycle backpack load (0, 5, 16, 25 kg).
- `C` — toggle 20 kg one-hand water can.
- `E` — eat 600 kcal meal.
- `Q` — drink 0.5 L water (`Shift+Q` drinks 0.5 L electrolyte water with 500 mg Na).
- `G` — cycle clothing kit (light 0.55 clo, trail 0.95 clo, winter shell 2.2 clo, arctic parka 3.4 clo).
- `K` — cycle weather (clear, wind, rain, snow, storm).
- `[` / `]` — nudge ambient air temperature down or up by 5 °C.
- `F` — toggle real food/water survival mode vs ambient fed/hydrated mode.
- `Z` — sleep eight hours (ends on wake hour or thermal wake-interrupt).
- `R` — rest awake until the legs tank reaches 60%.
- `Tab` / `I` (or click **All Stats**) — toggle the 41-stat All-Stats Inspector.
- `V` — mute or unmute audio.
- `L` — append a row to the session log.
- `+` / `-` or mouse wheel — dev time scale, 1× to 120×; `0` or `Backspace` pauses.
- `Esc` — open/close the centered Pause Menu (Month `1..12`, Time of Day `0..24 h`, and Weather `Auto`/preset sliders, `Apply`, `Resume`, `Exit Sim`).

## Headless verification

User command-line args after `--`: `--autowalk <preset>`, `--start-x <m>`,
`--start-z <m>`, `--yaw <deg>`, `--scale <index>`, `--hour <hour>`,
`--weather <clear|wind|rain|snow|storm>`, `--weather-intensity <0-1>`,
`--stats`, and `--shot <png path>` with `--shot-frames <count>`.
