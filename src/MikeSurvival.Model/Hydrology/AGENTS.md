# AGENTS.md — src/MikeSurvival.Model/Hydrology

- Keep cross-subsystem water interfaces (`ILiveWaterView`, `IUnified2mHydrologySource`) minimal and centralize shared physical constants in one canonical container rather than maintaining parallel parameter wrappers.
- Keep static basin construction and buried-obstacle caches pure-CPU and observer-independent — never read lazily materialized player-area state when building static basin grids.
- Cover every grid column overlapped by an obstacle or geometry footprint when integrating flow barriers so barriers never leak through sub-cell gaps.
- Separate physical simulation revisions from visual-only metadata, and use strictly positive monotonic revision counters that can never collide with invalid sentinel values.
- Maintain strict concurrency discipline: rebind live water sources cleanly inside retry loops, preserve consistent lock ordering, and execute parallel cell work strictly outside state locks.
- Keep cross-assembly contracts locked: preserve `ChannelHypsometry` stage-offset semantics for `GpuCompute`, keep global tie-break key packing bit-identical with `VoronoiRockiesTerrain`, and use `SurfaceFlow` (never `SWE`) and `Outlet` (never `Mouth`).
