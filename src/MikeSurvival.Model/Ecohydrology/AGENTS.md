# AGENTS.md — src/MikeSurvival.Model/Ecohydrology

- Keep binary-marshaled organism structs strictly `unmanaged` and return defensive copies from read views; avoid cross-partial static constructor dependencies.
- Preserve mass and water conservation across coupled soil, snow, and canopy pools using exact typed-unit clamps and shedding excess canopy snow whenever seasonal foliage drops.
- Accumulate small daily or sub-step ecological changes continuously in typed units (or evaluate decay analytically from elapsed time) rather than quantizing sub-LSB increments through `byte` fields.
- Keep vegetation growth, mortality, and disturbance transitions physically bounded and monotonic so micro-site extremes never produce negative mass, shrink live stems, or skip calendar-day aging.
- Feed baseline climate and spin-up caches strictly from baseline auto-weather (never live overrides), swapping shared lookup tables atomically via `volatile` immutable snapshots and synchronizing sector detachment with cache clearing under one lock.
- Interleave immediate and ahead-of-clock events chronologically against the step watermark, and keep monotonic revision metadata excluded from bit-exact physical state equality.
- Reuse canonical `RockiesWeatherModel` physics and shared lock-retry/filtering helpers instead of duplicating atmospheric formulas or boilerplate across partials.
