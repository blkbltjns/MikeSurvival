# Live Dev Bridge API Reference (`LiveDevBridge.cs`)

Base URL: `http://127.0.0.1:19876` (configured via `--live-bridge [port]`).
Implemented in `godot/LiveDevBridge.cs`, `godot/Main.cs`, `godot/WildernessAssets.cs`,
and `godot/TerrainStreamer3D.cs`.

## Endpoints

| Method & Path | Purpose | Key JSON Fields |
|---|---|---|
| `GET /status` | Player X/Z, camera height, angles, viewport, frame counters, loaded cells, shader targets, water state | — |
| `GET /env/sliders` | Check clock, weather override, pause and active control state | — |
| `POST /teleport` | Move camera/survivor, set time or weather, toggle avatar/HUD | `x`, `z`, `yaw`, `pitch`, `doy`, `hour`, `weather`, `hide_avatar`, `hide_hud`, `rebuild_all` |
| `POST /screenshot` | Wait `frames` render frames, save direct JPEG/PNG viewport capture | `path`, `frames` (`1–240`, default `12`) |
| `GET /shader/code?target=<t>` | Read current source from the active `Shader` resource | See targets below |
| `POST /shader/code` | Assign shader source and inline includes. Check stderr and the next draw. | `target` with `code`, `path` or `reload_from_disk` |
| `POST /shader/set` | Set a shader uniform on terrain, water, or all materials in a slot | `target`, `param`, `value` (number, bool, `[x,y]`, `[x,y,z]`, `[r,g,b,a]`) |
| `POST /asset/swap` | Runtime-load `.glb`/`.gltf` into a slot and rebuild nearby chunks | `slot`, `path` or `paths`, `index` (`-1` replaces all), `rebuild_radius` (`2`, `-1` skips rebuild) |
| `POST /asset/material` | Override material properties across all surfaces in a slot | `slot`, `albedo_color`, `roughness`, `specular`, `backlight`, `alpha_scissor`, `shader_params` |
| `POST /terrain/texture` | Replace a `2048x2048` slice in `TerrainAlbedoArray` / `TerrainNormalArray` | `layer` (`0–10`), `albedo_path`, `normal_path` |
| `GET /tuning` | Read current `TerrainStreamer3D.PlacementTuning` values | — |
| `POST /tuning/set` | Update placement tuning fields and rebuild nearby chunks | Any tuning key below + `rebuild_radius` (default `2`), `include_far` |
| `POST /prop/spawn` | Stage a 3D prop from disk or an existing slot | `id`, `path` or `slot` + `variant`, `x`/`z` or `forward_m`/`right_m`, `y_offset_m`, `yaw_deg`, `pitch_deg`, `roll_deg`, `scale` or `scale_xyz` |
| `POST /prop/move` | Move, rotate, or rescale a staged prop live | `id`, `x`/`z`/`dx`/`dz`, `y_offset_m`/`dy`, `pitch_deg`/`yaw_deg`/`roll_deg`, `scale`/`scale_xyz` |
| `GET /prop/list` | Read back exact world coords, terrain elevation, and `y_offset_m` | — |
| `POST /prop/clear` | Remove one staged prop (`id`) or all staged props (`{}`) | `id` (optional) |
| `POST /rebuild_cells` | Force synchronous local or full cell rebuild | `radius_cells` (`<= 0` rebuilds all), `include_far` |
| `POST /quit` | Close Godot cleanly (never call while user is watching) | — |

## Asset Slots & Shader Targets

- Check `shader_targets` in `/status` and verify the binding on the visible surface.
  Ordinary shader targets include `terrain`, `sky`, `cloud_shadow`, `precipitation_3d`,
  `spindrift_3d`, `snow_deform`, `snow_clods`, `water`, `wet_river_rock`,
  `ground_seam_back`, `ground_seam_double`, `foliage_fade`, `aspen_leaf`,
  `deciduous_shrub`, `grass_seasonal` and `wildflower_seasonal`.
  `water`, `hydrology_water` and `hydrology_stream` address the same
  `HydrologyWaterMaterial`. Use `dynamic_water` for the shared near-block
  shader `dynamic_water.gdshader`. It supports `/shader/code` only.
  Each water block owns its material parameters.
- Asset slots include `boulder`, `outcrop`, `scree`, `grass`, `wildflower`,
  `shrub`, `riparian_shrub`, `fast_shrub`, `understory`, `conifer`, `aspen`
  (alias `deciduous`), `snag`, `deadwood`, `root`, `stump` and `bark`.
  Material overrides also support `rock` and `exposed_root`.
- Terrain `Texture2DArray` layers (`0–10`) are
  `0` grass, `1` dirt, `2` rock, `3` snow, `4` gravel, `5` road, `6` sand, `7` mud, `8` moss, `9` lichen, `10` pine-needle duff.

## `PlacementTuning` Keys (`/tuning/set`)

- `conifer_root_min_height_m` (float)
- `root_scale_mult`, `root_start_y_offset_m`, `root_tip_y_offset_m` (float)
- `grass_spread_mult`, `grass_height_mult` (float)
- `shrub_spread_mult`, `shrub_height_mult` (float)
- `water_level_offset_m`, `water_rim_radius_mult`, `water_scale_mult` (float)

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
