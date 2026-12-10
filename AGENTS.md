# AGENTS.md — MikeSurvival

C# survival simulator (`src/MikeSurvival.Model` on `netstandard2.1`, Godot 4 .NET shell in `godot/`). The agent owns the physical and physiological model; Mike owns concept, interface, scope, tone, and platform.

## Hard Rules

- **Real physics everywhere.** Derive all systems (physiology, hydrology, weather, wind, snowpack, ice, geology, micro-shelter, terrain) from published science and conservation laws. Mark unanchorable choices `[D]`. Never use fake hacks, arbitrary sine/noise waves, or invented clamps unless real physics was implemented, measured infeasible, and documented.
- **Strict Units system in `src/MikeSurvival.Model/`.** Every physical quantity, constant, field, array, and equation must compose through `MikeSurvival.Units` `[Unit]` structs and operators. **Never call `.ToDisplayDouble()`** and **never use bare `double`/`float`** in model physics (add missing `[Unit]` structs to `src/MikeSurvival.Units/Units.cs`). `.ToDisplayDouble()` is strictly for UI, serialization, and boundary interop outside model physics (`godot/`, `harness/`). End quantity names with full unambiguous units (`LengthMeters`, `SpeedMps`, `LoadKg`, `ReservePct`).
- **System-invariant tests over tautological unit tests.** Use small unit tests only for pure physical formulas and `ContractGateTests`. Write coupled integration tests that step the real interacting subsystems from realistic initial conditions and assert physical end-state thresholds. Never write unit tests that merely mirror the lines of code just written.
- **Fast iteration first.** For visual or physical modeling, iterate in a fast hot-swappable harness (`--live-bridge` or standalone scratch benchmark) sweeping configs side-by-side before backporting only the verified winner cleanly into production. Remove throwaway test scripts and scratch files when done:
  - Keep **one** persistent `--live-bridge` Godot session open when tuning shaders/lighting/weather (hot-reload shaders & params in ~1 s instead of rebuilding C# and cold-booting per tweak).
  - Run a quick **math sanity check** on shader lighting/radiance formulas (plugging sample values into AgX/phase/radius math) before launching Godot.
  - Run an automated **pre-flight frame sanity check** before calling a blind visual auditor (verify clear sightline / open sky fraction when framing skies, and check upper-frame luminance/contrast so blown-out white, pitch-black, flat-grey, or cliff-occluded shots are caught in milliseconds without wasting an audit turn).
  - Enforce a **hard 2-round cap** on automated screenshot polish loops — after 2 rounds, stop looping and either show Mike directly or switch to live interactive tuning.
- **Blind screenshot inspection only.** Never read or self-grade your own rendered screenshots. Always inspect renders via a fresh, context-unaware subagent given only image path(s) and neutral pixel questions.
- **Automated Godot captures.** Always pass `--audio-driver Dummy` on automated capture runs, and kill only your own dev process tree (`taskkill /PID $id /T /F`) — never blanket-kill Mike's `E:\dev\MikeSurvival-Play` window.
- **Shell & communication.** Do not pitch shell/UI features; react to what Mike brings. No question lists (at most one direct question if truly blocked). Batch independent tool calls in minimum turns. Speak plainly without unearned jargon or filler. Delegate coding and research to subagents by default.

## Design Pillars (Binding)

- **Simulation first, not a game:** Never dumb down, compress, or distort real scale, time, physics, or physiology for gameplay convenience unless there is no feasible alternative (and if forced, document why and mark `[D]`).
- **Strict observer independence:** Environmental processes (hydrology, floods, erosion, weather, lightning tree strikes, windthrow, snag toppling, log rot, stick shedding, snowpack) must produce the exact same physical result whether the player is standing there in live play, returning after a fast-forward catch-up, or observing a cell for the first time. Player presence never alters nature — only explicit player actions (felling, picking up, digging, damming) do.
- Stays hard after mastery: easier once learned, never easy.
- Real physiology and real world physics win over shortcuts.
- Real survival elements (shelter, water, food) in 1:1 real time.
- Crafting is hard and real — it helps you not die, not make things easy.
- Reference feel: opening-hours scramble of *The Long Dark* / *Winter Survival* (additional difficulty context in `E:\dev\CustomMiseryMod\`).
- The body model comes first: the simulation is about protecting that body.

## Documentation Purity

- Design docs (`design/`) describe the **current design only** — zero history, changelogs, "previously...", meta-commentary, or open-questions/TODO lists.
- Design leads, code follows; rewrite affected docs as if the current design were always the design, and keep `design/dev-plan.md` synced with built tooling.

## Project Map

- `src/MikeSurvival.Units` & `src/MikeSurvival.Model` (`netstandard2.1`), `src/MikeSurvival.WalkSim` (`netstandard2.1`), `godot/` (Godot 4 .NET), `harness/MikeSurvival.Harness`, `harness/MikeSurvival.AgentRun`.
- Build/test: `dotnet test MikeSurvival.slnx`. LLM E2E suite (`tests/MikeSurvival.E2E.Judge.Tests`) uses gitignored `secrets/api-keys.env` (`OPENROUTER_API_KEY`).
- Training-capacity simulation suite must be rebuilt before any capacity-adaptation runs.
