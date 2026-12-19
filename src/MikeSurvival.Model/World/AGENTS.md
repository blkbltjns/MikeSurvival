# AGENTS.md — src/MikeSurvival.Model/World

- Lock on private sync objects, synchronize state serialization and commits, and never hold commit locks across callbacks or slow work.
- Preserve fixed-step delivery invariants in `WorldClock` without silently shrinking steps below the minimum step size, and route shared stepping and vital-threshold logic through one canonical core (`WorldSteppingCore`).
- Keep time-advancing activities (sleep, rest, fast-forward) interruptible, reachable, and free of artificial iteration or dilation caps that truncate multi-hour advances or hang.
- Treat world discontinuities (teleports, weather resets, time jumps) as atomic transitions under one lock that advance revisions and invalidate all location-dependent terrain and snow caches together.
- Include full neighborhood revisions in local world-cache keys, keep local snowpack stencils symmetrically centered on the active cell, and remove dead cache mirrors or shadow state.
- Preserve `WorldFeature.XMeters`/`ZMeters` as the butt-end origin for `DeadfallLog`, computing centered obstacle geometry only inside dedicated bounds helpers.
- Enforce primary-vs-secondary rock-tree clearance independently of live vegetation mutations: primary geologic rocks (deposits, stream-exhumed lag boulders, corestones, and ledges) always take precedence over all trees across the 3x3 neighborhood, while secondary `_slag_` and `_till_` boulders yield only to immutable post-spin-up `BaselineTrees` (filtered strictly against 3x3 primary rocks) and post-baseline recruited trees yield to those secondary boulders across cell interiors and 54 m borders.
