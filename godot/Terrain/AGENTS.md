# AGENTS.md — godot/Terrain

- Bake play assets directly into canonical `res://.play_assets` (with atomic `.bak.<pid>` rollback) rather than baking to a staging directory and renaming, because Godot embeds `ResourcePath` in `.res` `ExtResource` headers.
- Keep `res://Shaders/*.gdshader` external from baked resources, and bump the owning format version (`PlayAssetsFormatVersion`, `CellFormatVersion`, `FarRingFormatVersion`) whenever shader, uniform, geometry, or cache schemas change.
- Keep live in-memory cell rebuilds strictly isolated from startup disk caches, and discard stale async mesh/bed rebuilds using ordered monotonic `<` generation checks (never `!=`, which discards fresher results).
- Verify horizontal X vs Z axis symmetry on off-diagonal cells (`X != Z`), push world-origin XZ offsets to all seam shaders at creation, and preserve connected-component pruning on cut branch/snag geometry.
- Pass cohesive cell/placement context structs and share terrain/foliage/material setup helpers instead of 15+ parameter mega-methods, copy-pasted placement loops, or dead tuning knobs.
- Scope shader-parameter mutations and material duplication strictly by material/shader role, read GPU bed buffers only through bounds-checked APIs, and dispose superseded intermediate `ArrayMesh`es.
