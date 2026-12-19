# Live Dev Bridge API Reference (`LiveDevBridge.cs`)

Base URL: `http://127.0.0.1:19876` (configured via `--live-bridge [port]`).
Implemented in `godot/DevAndReplay/LiveDevBridge*.cs` (`LiveDevBridgeSecurity.cs`),
`godot/Main.LiveBridge.cs`, `godot/DevAndReplay/Main.VisualReplay.cs`,
`godot/DevAndReplay/SnowBenchMode.cs`, `godot/Terrain/WildernessAssets.cs`,
`godot/Terrain/WildernessAssets.RuntimeOverrides.cs`,
`godot/Terrain/WildernessAssets.WaterAndTerrain.cs`,
`godot/Terrain/TerrainStreamer3D.cs`, and `godot/Terrain/TerrainStreamer3D.VisualReplay.cs`.

## Endpoints

| Method & Path | Purpose | Key JSON Fields |
|---|---|---|
| `GET /status` (or `/`) | Player X/Z, camera height, angles, viewport, frame counters, loaded cells, shader targets, water state (`--snow-bench` returns a reduced `mode: "snow_bench"` subset) | — |
| `GET /env/sliders` | Check clock, weather override, pause and active control state | — |
| `POST /teleport` | Move camera/survivor, set time or weather, toggle avatar/HUD | `x`, `z`, `yaw`, `pitch`, `doy`, `hour`, `weather`, `hide_avatar`, `hide_hud`, `rebuild_all` |
| `POST /screenshot` | Wait `frames` render frames, save direct JPEG/PNG viewport capture (use `.jpg` for `warm_pair.py` / `visual_replay.py` / `review_queue.py`) | `path`, `frames` (`1–240`, default `12`) |
| `GET /shader/code?target=<t>` | Read current source from the active `Shader` resource | See targets below |
| `POST /shader/code` | Assign shader source and inline includes. Check stderr and the next draw. (During `--visual-replay` lease, requires `token` and pre-expanded `code` only; rejects `path`, `reload_from_disk`, and `#include`.) | `target` with `code`, `path` or `reload_from_disk` |
| `POST /shader/set` | Set a shader uniform on terrain, water, or all materials in a slot | `target`, `param`, `value` (number, bool, `[x,y]`, `[x,y,z]`, `[r,g,b,a]`) |
| `POST /asset/swap` | Runtime-load `.glb`/`.gltf` into a slot and rebuild nearby chunks | `slot`, `path` or `paths`, `index` (`-1` replaces all), `rebuild_radius` (`2`, `-1` skips rebuild) |
| `POST /asset/material` | Override material properties across all surfaces in a slot | `slot`, `albedo_color`, `roughness`, `specular`, `backlight`, `alpha_scissor`, `shader_params` |
| `POST /terrain/texture` | Replace a `2048x2048` slice in `TerrainAlbedoArray` / `TerrainNormalArray` | `layer` (`0–10`), `albedo_path`, `normal_path` |
| `GET /tuning` | Read current `TerrainStreamer3D.PlacementTuning` values (unavailable in `--snow-bench`) | — |
| `POST /tuning/set` (or `/tuning`) | Update placement tuning fields and rebuild nearby cells (unavailable in `--snow-bench`) | Any tuning key below + `rebuild_radius` (default `2`), `include_far` |
| `GET /snow_tracks/tune` | Read current snow track visual tuning values | — |
| `POST /snow_tracks/tune` | Update snow track visual tuning fields and refresh tracks | Snow track visual tuning keys |
| `GET /bench/env` | Read current `--snow-bench` lighting, camera, and environment settings | — |
| `POST /bench/env` | Override `--snow-bench` lighting, camera, and environment settings | `hour`, `exposure`, `tonemap_mode`, `ambient_source`, `light_energy`, `light_color`, etc. |
| `POST /bench/restamp` | Update `--snow-bench` track, clod, and trail settings and restamp trails | `clods_enabled`, `tracks`, `clods`, track/`clod_*`/trail keys |
| `POST /bench/routing-gap` | Pause watershed routing updates during `--profile-watershed` | `seconds` (`0–120`) |
| `POST /bench/render` | Omit a render group during `--profile-watershed` | `omit` (`none`, `trees`, `rocks`, `plants`, `debris`, `ground`, `water`, `props`, `horizon`) |
| `POST /bench/mesh-lod` | Override mesh LOD pixel error threshold during `--profile-watershed` | `pixels` (`> 0`) |
| `POST /prop/spawn` | Stage a 3D prop from disk or an existing slot | `id`, `path` or `slot` + `variant`, `x`/`z` or `forward_m`/`right_m`, `y_offset_m`, `yaw_deg`, `pitch_deg`, `roll_deg`, `scale` or `scale_xyz` |
| `POST /prop/move` | Move, rotate, or rescale a staged prop live | `id`, `x`/`z`/`dx`/`dz`, `y_offset_m`/`dy`, `pitch_deg`/`yaw_deg`/`roll_deg`, `scale`/`scale_xyz` |
| `GET /prop/list` | Read back exact world coords, terrain elevation, and `y_offset_m` | — |
| `POST /prop/clear` | Remove one staged prop (`id`) or all staged props (`{}`) | `id` (optional) |
| `POST /rebuild_cells` | Force synchronous local or full cell rebuild | `radius_cells` (`<= 0` rebuilds all), `include_far` |
| `POST /lightning` | Trigger a lightning strike near the target/look point (unavailable in `--snow-bench`) | `x`, `z`, `peak_ka`, `hold_sec` (`0–5`) |
| `POST /input/mouse_drag` | Simulate a left-button mouse drag across screen coordinates | `x0`, `y0`, `x1`, `y1`, `steps` (`1–60`, default `10`), `unlock_mouse` |
| `POST /input/mouse_lock` | Lock or unlock mouse-look capture | `locked` |
| `POST /visual/session` | Begin, reset, or end a frozen `--visual-replay` lease (requires `--visual-replay` + rooted `--profile-cache-dir`) | `action` (`begin`/`reset`/`end`), `ttl_s` (`15–600`, default `180`), `token` |
| `POST /visual/state` | Inspect frozen replay scene state and fingerprints | `token` |
| `POST /visual/pose` | Move camera within `±32 m` of resident player during a replay lease | `token`, `x`, `y`, `z`, `yaw`, `pitch`, `fov` |
| `POST /visual/mesh` | Export, stage-apply, or restore a retained terrain cell mesh | `token`, `action` (`get`/`apply`/`restore`), `id`, chunked upload fields |
| `POST /quit` | Close Godot cleanly (never call while user is watching) | — |

## Asset Slots & Shader Targets

- Check `shader_targets` in `/status` and verify the binding on the visible surface.
  Canonical shader targets are `sky`, `cloud_shadow`, `terrain`, `snow_deform`,
  `snow_clods`, `dynamic_water`, `hydrology_water`, `wet_river_rock`,
  `rock_seam`, `tree_bark_seam`, `deadwood_seam`, `deadwood_seam_double`,
  `exposed_root`, `far_rock_proxy`, `foliage_fade`, `conifer_near`,
  `conifer_far`, `deciduous_near`, `deciduous_far`, `pine_needle_spray`,
  `aspen_leaf`, `deciduous_shrub`, `grass_seasonal`, `wildflower_seasonal`,
  `precipitation_3d` and `spindrift_3d`.
  `hydrology_water` addresses `HydrologyWaterMaterial`. Use `dynamic_water`
  for the shared near-block shader `dynamic_water.gdshader` (supports both
  `/shader/code` and `/shader/set` across active water blocks).
- Asset slots are `boulder`, `outcrop`, `scree`, `grass`, `wildflower`,
  `shrub`, `riparian_shrub`, `fast_shrub`, `understory`, `conifer`, `aspen`
  (alias `deciduous`), `snag`, `deadwood`, `root`, `exposed_root`, `stump` and `bark`.
  Material overrides and `/shader/set` also support `rock`. Note: `exposed_root`
  works for `/asset/swap`, `/asset/material`, and `/shader/set` (and aliases to
  `tree_bark_seam` in `/shader/code`), but is not supported by `POST /prop/spawn`
  `slot` lookup (`GetSlotAssets` returns empty because `ExposedRootVariants` stores
  raw `Mesh[]` rather than `MeshAsset[]`).
- Terrain `Texture2DArray` layers (`0–10`) are
  `0` grass, `1` dirt, `2` rock, `3` snow, `4` gravel, `5` road, `6` sand, `7` mud, `8` moss, `9` lichen (`lichen_rock`), `10` pine-needle duff (`duff`).

## `PlacementTuning` Keys (`/tuning/set`)

- `conifer_root_min_height_m`, `root_scale_mult` (float)
- `grass_spread_mult`, `grass_height_mult` (float)
- `shrub_spread_mult`, `shrub_height_mult` (float)

## Example viewpoints

These are starting points for exploration. Verify the actual scene and
record your own measured poses and matching references.

| Biome | Coordinates & Camera | Reference Folders |
|---|---|---|
| `01_alpine_peaks_scree` | `x: 800, z: -375, yaw: -75, hour: 15` | `01_alpine_peaks_scree`, `02_granite_outcrops_lichen` |
| `02_rock_gravel_outcrops` | `x: 7.2, z: 0.7, yaw: -110, hour: 8` | `02_granite_outcrops_lichen`, `01_alpine_peaks_scree` |
| `03_conifer_interior_roots` | `x: -246, z: 722, yaw: 35, hour: 15` | `04_conifer_forest_floor_roots`, `07_forest_interiors` |
| `04_aspen_grove_meadow` | `x: 870.0, z: -158.0, yaw: -165, hour: 10` | `03_aspen_groves`, `07_forest_interiors` |
| `05_understory_deadwood` | `x: 256, z: 992, yaw: -15, hour: 10` | `05_understory_plants_deadwood`, `07_forest_interiors` |
| `06_water_seep_valley` | `x: -302.2, z: -180.6, yaw: -120, hour: 8` | `06_water_seeps_creeks_mud`, `03_aspen_groves` |
