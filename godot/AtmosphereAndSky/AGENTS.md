# AGENTS.md — godot/AtmosphereAndSky

- Dispose procedural `ArrayMesh`, `ShaderMaterial`, `Image` mip slices, textures, and `RenderingDevice` bindings deterministically both when transient effects expire and in `_ExitTree()`/`Dispose()`.
- Keep sky, cloud, lightning, and precipitation geometry observer-independent and anchored cleanly in its true coordinate frame (world XZ + ASL Y for sky/clouds; floating-origin scene space for near particles), rebasing every active instance consistently without modulo-wrapping turbulence across tiers.
- Read shared atmospheric and storm constants directly from `Model` (`RockiesWeatherModel`) rather than duplicating drift speeds or thresholds, and keep runtime shader uniforms synchronized with `godot/Shaders/`.
- Skip redundant cloud-shadow, surface-grid, and wind-field GPU uploads in clear weather or while paused, while ensuring explicit weather switches refresh shadows and cover probes cleanly.
- Guard all shader/projection/lighting math against `NaN`, singular matrices, and zero denominators, and size particle `CustomAabb` bounds for mountain relief so slopes never frustum-cull active effects.
- Store binary precomputed caches under unified `user://cache/` with filenames matching their `CacheFormatVersion`, propagating I/O failures during offline baking rather than swallowing them silently.
