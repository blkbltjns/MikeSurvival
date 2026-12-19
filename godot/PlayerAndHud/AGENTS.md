# AGENTS.md — godot/PlayerAndHud

- Present all player-facing HUD text, menus, tooltips, notices, and logs in plain everyday English with Imperial `DisplayUnits` — never expose internal acronyms, grid tiers (`L0..L9`), solver stages, or raw enum names.
- Read structured `Model` and `WorldReadout` properties directly; never reverse-parse prose strings to infer simulation state.
- Avoid per-frame string allocations and Godot theme-override churn on hidden or unchanged HUD widgets, and drive repetitive menu sliders/controls from data tables instead of duplicated field/handler blocks.
- Keep diagnostic inspectors openable even when terrain or watershed errors occur, and gate voluntary player actions and HUD updates cleanly on pause, sleep, and async jump states.
- Isolate concurrent audio voices and effects buses so overlapping thunder, wind, and foley never clobber pan/filter parameters or ignore live snow/rain/ground-wetness state.
