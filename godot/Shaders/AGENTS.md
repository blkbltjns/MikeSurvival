# AGENTS.md — godot/Shaders

- Keep all shaders flat under `godot/Shaders/` (no subdirectories, no inline C# shaders) using `#include "res://Shaders/<name>.gdshaderinc"` with 0 cycles, 0 orphans, 0 diamond double-includes, and include depth `<= 3` (`GodotShellContractTests`).
- Prefer focused domain shaders composed over shared `.gdshaderinc` utility modules rather than monolithic flag-driven uber-shaders or copy-pasted noise/snow/water/foliage blocks, and keep dead uniforms/branches out of shaders.
- Name floating-origin scene-local coordinates `v_scene_pos_m` / `u_cam_scene_pos_m` and add `u_world_origin_xz` before any world-space noise, triplanar, snow, or moss lookup; reserve `world_pos` strictly for true absolute world XZ + ASL Y (sky and cloud shaders).
- Share surface noise, ripple, and snow evaluation across near and far shaders so LOD, clipmap, and 54 m origin-rebase seams stay visually continuous.
- Never pass `edge0 >= edge1` to `smoothstep`, and never invoke implicit derivatives (`fwidth`, `dFdx`, `dFdy`, or plain `texture()`) in non-uniform control flow or after conditional `discard` (use `textureLod`/`textureGrad`).
- Use `MAIN_CAM_INV_VIEW_MATRIX` (not `INV_VIEW_MATRIX`) in shadow-pass-sensitive code, never use `CAMERA_POSITION_WORLD` inside vertex displacement, and preserve C#-bound and stable baked-asset uniform contracts (bumping `PlayAssetsFormatVersion` on any baked schema change).
- Under `blend_mix`, `EMISSION` is hardware alpha-blended by `ALPHA` (never premultiply `EMISSION` by `ALPHA`), and omit `: hint_normal` on RGBA packed normal+data textures so BC5 compression does not strip `.a`.
- After every shader edit, verify all `res://Shaders/*.gdshader` compile with 0 errors and 0 stderr in Godot under both `--headless` and Vulkan Forward+ (`--windowed --resolution 64x64 --audio-driver Dummy`).
