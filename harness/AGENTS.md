# AGENTS.md — harness

- Centralize OpenRouter HTTP transport, API-key discovery, and envelope parsing in `harness/Shared/` with defensive JSON object-kind checks and 64-bit integer token counts.
- Keep CLI argument parsing strict (exit with code `2` on any unknown flag or unexpected argument) and format all timestamps via `HourOfDay.ToClockText()` with plain-English column headers.
- Derive physical action limits and thresholds directly from `Model` constants (never duplicate), and include carried water mass alongside pack and hand loads.
- Keep scenario timelines faithful to full 24-hour days and real simulation rules: support boundary cases such as fasting/zero rations, enforce decision-block step budgets consistently, and step idle time on refused moves rather than exiting loops early.
- Keep survivor observation prompts strictly in observable plain-English terms — never leak internal `Model` numeric meters or diagnostics.
- Validate external verdict inputs defensively (rejecting null entries, missing fields, duplicate days, or inconsistent flags) and share one canonical output-contract schema across every review mode.
