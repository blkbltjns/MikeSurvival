# AGENTS.md — src/MikeSurvival.Model/TerrainAndGeology

- Keep async terrain solving bit-exact and observer-independent: key in-flight work by canonical basin identity, pin resident/in-flight/protected sectors, validate structural descriptors on publication, clear stale focus on worker cancel/fault, and fail fast on invalid foreground solves.
- Separate elevation layers strictly: feed permanent geology queries carved-Stage-B-only elevation (excluding live dynamic water/bed erosion and never falling back to uncarved terrain), and maintain 1:1 parity with GPU Stage B with zero CPU-only offsets.
- Keep tectonic and synoptic terrain forcing shift-invariant and bounded; feed wind/climate caches baseline auto-weather only and compute intra-day time offsets inside sampling closures so time scrubs stay in phase.
- Keep soil and substrate classification thresholds physically reachable above solver grain-size floors, and verify geometric sign conventions (curvature, aspect, triangle orientation) explicitly.
- Protect mesh and priority-flood numerics: validate signed triangle orientation before edge flips, pin boundary/outlet masks during diffusion, accumulate spatial means in FP64, and use exact unrounded heap keys.
- Decompose terrain coverage, paging, scheduling, and sampling into focused collaborators without competing schedulers; when cloning a terrain field, deep-clone derived caches and event subscriptions so clones remain isolated and reactive.
