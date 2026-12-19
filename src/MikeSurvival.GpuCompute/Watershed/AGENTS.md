# AGENTS.md — src/MikeSurvival.GpuCompute/Watershed

- Pair every cross-thread snapshot publication with explicit memory barriers, validate snapshot reference identity before binding restored pages, and withdraw prior publications whenever active primary basins switch.
- Clear cached directional state and tile classifications immediately on basin switch, reset, or liquid/bed edits so stale state never leaks across regimes.
- Enforce strict water and sediment mass conservation across adaptive-grid boundaries, T-junctions, and coarse/fine reclassifications, using bit-exact FP32 interval bounds where needed.
- Keep routing-pacer window/overflow accounting strict, preserve unweighted standing-water interval semantics, and preserve public `WatershedGpuBudget` / memory telemetry JSON property names.
- Treat persisted watershed disk caches as untrusted input: compact holes before writing, validate bounds, completeness, finiteness, and physical invariants before GPU upload, handle Windows mapped-file locks via rename-aside, and bump `DiskCacheVersion` on any binary layout change.
- Expose bounds-checked read APIs for Godot/host consumers (never raw SSBO offset math across assemblies) and keep shared page-directory/coordinate translation in one helper rather than duplicating across partials.
