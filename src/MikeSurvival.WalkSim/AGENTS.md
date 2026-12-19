# AGENTS.md — src/MikeSurvival.WalkSim

- Keep `WalkSim` a thin, single-path projection over `TerrainWorld` — read live state and carried loads directly rather than maintaining shadow copies or legacy world overloads.
- Reuse canonical `Model` constants and physical formulas instead of duplicating thresholds or metabolic calculations.
- Zero active effort, power, and pace readouts cleanly during sleep, rest, idle, or refused steps so stale exertion never lingers on screen.
- Derive calendar day and clock text from a single unified clock source formatted exclusively via floor-based `HourOfDay.ToClockText()` to avoid midnight off-by-one drift.
- Keep `WorldReadout` fields unambiguously unit-suffixed and consistent across sibling metrics, expressing all percentage readouts on the `0..100` scale.
- Present wind, shelter, and status tags in plain everyday English free of internal acronyms or scientific jargon.
