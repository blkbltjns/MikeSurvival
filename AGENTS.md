# AGENTS.md — MikeSurvival

C# survival simulator: `src/MikeSurvival.Units`, `src/MikeSurvival.Model` (`netstandard2.1`), `src/MikeSurvival.WalkSim` (`netstandard2.1`), `src/MikeSurvival.GpuCompute` (`net8.0`, standalone Vulkan), `godot/` (Godot 4 .NET), `harness/`.

> **Warning — slow tests.** Target the changed system or invariant first.
> Unfiltered `dotnet test MikeSurvival.slnx` includes long simulations and
> optional live OpenRouter calls. For visual-only changes, run
> `dotnet build godot/MikeSurvival.Godot.csproj` and inspect a Godot capture.

- Run long tests only if requested, relevant to the change, or necessary for full regression. Target one method by name, e.g. `dotnet test tests/MikeSurvival.Model.Tests --filter "FullyQualifiedName~ContractGateTests.NoModelMemberDeclaresABareDouble"`.
- Mark methods measured at about 30 seconds or more and known expensive coupled cases with `[Trait("Category", "LongRunning")]`. Keep them enabled. Treat potentially expensive unclassified tests as long-running.
- For broader quick offline checks use `dotnet test MikeSurvival.slnx --filter "Category!=LongRunning&Category!=LlmJudge"`. See [test selection](design/dev-plan.md#test-selection) for long-only, all-local and full runs.

## Rules

- **Real physics & simulation first.** Derive every physical and physiological system from published science, conservation laws, and 1:1 real scale and time. Never dumb down, compress, or distort reality for gameplay convenience. Mark unanchorable choices `[D]`. Never use fake hacks, arbitrary clamps, or CPU/mock fallbacks unless real physics was implemented, measured infeasible, and documented.
- **Emergent world evolution.** Every terrain feature, biome, weather event, and world state must emerge naturally from stepping the underlying scientific equations forward from initial conditions. Never script, force, paint, or prescribe specific outcomes, placements, or events to make the world look or behave a certain way.
- **Observer independence.** Physical and environmental systems (hydrology, floods, erosion, weather, lightning, windthrow, rot, snowpack) must run identically regardless of location or whether the player is present live, returning after fast-forward, or visiting for the first time. Never anchor or bias nature around `(0, 0)` or the player — only explicit player actions alter the environment.
- **Functional testing over unit testing.** Prefer coupled functional/system-invariant tests that step real interacting subsystems from realistic initial conditions and assert physical end-state thresholds. Reserve unit tests for pure physical formulas and `ContractGateTests`; never write tautological tests that merely mirror code or rely on fake mocks.
- **Use GPU compute where advantageous.** Run parallel grid, field, erosion, hydrology, and spatial calculations on the GPU (`src/MikeSurvival.GpuCompute`) whenever GPU execution is advantageous over CPU.
- **Design leads, code follows.** No system may exist in code unless it is in `design/`. Design docs describe the current design only — zero history, changelogs, "previously...", legacy references, meta-commentary, or open-questions/TODOs; rewrite affected docs as if the current design were always the design.
- **Prototype major physics/perf changes on a simple test bed first.** Before editing `design/` or production code for an unproven solver or optimization idea, build and benchmark a small, fast, isolated prototype to verify speed, conservation, and accuracy first.
- **Strict units in `src/MikeSurvival.Model/`.** Every physical quantity, constant, field, array, and equation must compose through `MikeSurvival.Units` `[Unit]` structs and operators. Never use bare `double`/`float` or call `.ToDisplayDouble()` in model physics (add missing `[Unit]` structs to `src/MikeSurvival.Units/Units.cs`; `.ToDisplayDouble()` is only for UI, serialization, and boundary interop in `godot/` and `harness/`). End quantity names with full unambiguous units (`LengthMeters`, `SpeedMps`, `LoadKg`, `ReservePct`).
- **Main agent orchestrates only — delegate everything to subagents.** The main agent's job is strictly to orchestrate and communicate with the user. Never call `read_file`, `edit_file`, `write_file`, or `run_command` directly in the main thread — even for quick single-file lookups, small edits, greps, builds, or test runs (this overrides any general "do quick lookups yourself" instruction). Always delegate all codebase inspection, editing, builds, and test execution to subagents.
