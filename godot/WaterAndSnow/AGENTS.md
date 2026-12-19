# AGENTS.md — godot/WaterAndSnow

- Keep horizontal X and Z clipmap origins strictly distinct and verify behavior across off-diagonal world coordinates (`X != Z`); suffix all sub-meter integer grid indices with their step unit (`Quarter`/`Quarters`) so they never collide with meter coordinates.
- Anchor snow grain, streaks, and per-instance variation in world space or explicit `INSTANCE_CUSTOM` object-local data — never `INSTANCE_ID` or floating-origin coordinates that pop on 54 m rebases.
- Separate distinct physical/visual regimes with typed enums and explicit masks so filter/blur passes never smear sharp impressions across regimes, and refresh shadow-origin state immediately on every rebase.
- Keep water block texture declaration, allocation, and upload slot ordering strictly locked to the shader sampler contract (`StageVelX`, `BedAndIce`, `DepthVelZ`).
- Guard mesh updates when nodes are hidden, release prior terrain bindings before swapping meshes, decompose multi-subsystem renderers into focused partials, and delete unwired tuning knobs or duplicated raster passes.
