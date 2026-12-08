# Dev Plan

## Stack decisions

- **Language: C#, everywhere.** The model is a plain C# library targeting
  the .NET Standard 2.1 API surface, so the identical source compiles in
  plain dotnet, Godot, and Unity. One language, one model, no port step.
- **Harness: plain dotnet.** The tests and the scenario runner run headless
  (`dotnet test MikeSurvival.slnx`) — the systems loop never touches an
  editor.
- **Shell engine: Godot 4 .NET (4.7.2).** The model and its bridges stay on
  the netstandard2.1 surface; the Godot project in `godot/` is the only
  engine code, and `dotnet build MikeSurvival.slnx` compiles it with
  everything else. The model compiles unchanged in any other C# engine,
  Unity included — a port is a thin-shell rewrite, never a model change.

`src/MikeSurvival.Units` — the typed quantities themselves, in their own
assembly, so a quantity's raw number is sealed there. The assembly has no
friends: the model, the instrument tier and the shell alike compose through the
types' operators and named doors, and the compiler enforces the seal.

## The model core

`src/MikeSurvival.Model` — the body simulation, the world it moves through,
and the world clock, plain C#, no rendering, no engine calls, fully scriptable
and testable, with the xUnit suite in `tests/MikeSurvival.Model.Tests` gating
every change. The
model's API is typed end to end: quantities carry their unit of measure as
a type (`ReservePct`, `PowerW`, `LoadKg`, `WorldHours`), built on base SI
units (`Kilogram`, `Meter`, `Second`) whose `Create` factories are the only
raw entry points, marked `[Unit]` and `[BaseUnit]` and enforced by a
contract-gate test that fails on any bare `System.Double` in the model's
public or internal surface. The type system does the work, not the names: the
raw number inside a quantity is internal, never a public readout, and the
units assembly has no friends, so the compiler itself pins that sealing; arithmetic composes through the types' own
operators, so a pace times a stretch of world time is a length with no raw
double in sight; every comparison rounds before it decides, so arithmetic dust
never settles a threshold; the factories check their domain and refuse a value
outside it — a percent of max runs 0 to 100, a dose may overshoot it because
the model pays the excess down and discards it, world time runs forward, an
hour of day is within [0, 24]; and a display that genuinely needs a number
reaches it through a named door (`Meter.Pixels` at a `PixelsPerMetre` scale),
never through a quantity's internals. The body's state is its three muscle-group
objects (`MuscleGroup`): a group owns its
intra-group state and transitions — tank, refill pools, strength pools,
coupling countdown, and the felt read off
its own state (the wind off the supra-line drain, the muscle off the
strength, the sore off the damage, each through its component table).
Each system owns the laws that act on it, too: the strength and endurance
laws sit on `MuscleGroup`, the cost of moving in `Gait`, the substrate
crossover on `GlycogenStore`, the act-to-demand tables in `Demand`, the
day's rhythm in `BodyRhythm`, and the cross-group solves — the watt split,
the group line, the pace a line supports, the effort an act asks for — on
`BodyState`. `Energy` is the constants surface: every published coefficient
with its source tag, its tables, and the VO₂-to-watts conversion. The shared
fuel store is a subsystem object the same
way (`GlycogenStore`): the store percent plus the burn and refuel
transitions and the out-of-fuel read. The body owns the cross-group orchestration:
the watt split, the demand routing, the refill caps, the coupling penalty, the
aggregates, and the save. The model's public API is `Body`: the shell
performs acts on it — standing, walking, the loaded march, the one-hand
carry, the ladder, fighting, the jump — each act named by its own record
type, the body lowering it onto its force demands and metabolic watts, and
asks it how it feels (`GetStatus`). A refused act returns the refusal in
plain words and no state moves. The state machinery
(`BodyState`, `MuscleGroup`, `GlycogenStore`) is internal to the model
assembly; the instrument tier — the model's suite, the harness, the agent
run, and the dev-walk bridge — reads it through InternalsVisibleTo, and the
persisted save stays public. The body's structure and constants live in
`body-design.md`, `energy-system-design.md`, and `vitals-systems-design.md`;
the primary-source literature reviews live in `docs/research/`.

The world the survivor moves through is the same assembly's other half: a
route of stretches, each with its own grade and surface; the unbounded 3D
geology (`TerrainField`), coupled macro-tile hydrology and open-channel
hydraulics (`HydrologyField`), and persistent chunk store (`WorldChunkStore`);
the clock; the survivor's position and what they are doing; and the activities
that say it. The world advances the body in fixed world-clock steps and
shortens a step only to land exactly on an event — the ground changing
underfoot, the route running out, the hour a sleep ends at, and the survivor's
own decisions, which land when they are made. `world-design.md`,
`hydrology-design.md`.

Consumers read the body at the moment of display: the shell through the
body's own queries, the instrument tier through the groups' typed
properties and felt words. A consumer does
not store a projection off to the
side: a cached copy of felt state goes stale the tick after it is taken,
and two readers holding different copies disagree about the same body.

Correct — read the source at display time:

```csharp
hud.Legs = body.GetStatus().LegsFelt;      // the shell, through the body
hud.Legs = bodyState.FeltLineOf(GroupKind.Legs);   // the instrument tier, through the state
```

Incorrect — store a projection and refer to it:

```csharp
var felt = body.GetStatus().LegsFelt;   // a copy the body no longer updates
hud.Legs = felt;   // true when taken, wrong the next tick
```

## The harness

`harness/MikeSurvival.Harness` — drives the model end to end over its
scenarios and writes the artifacts: the day diaries and the verdict
history in `artifacts/plausibility/`. It is the producer of everything
the judges read.

## The agent run

`harness/MikeSurvival.AgentRun` — the survivor with a language model at
the wheel: an LLM driver reads the survivor's own observation (the clock,
the miles, the rations, the felt body, the ground ahead) and answers, every
two world hours, with a plan of half-hour steps — walk, rest, eat, sleep —
over the golden route. The world enforces its refusals; the driver's notes,
the block's moving and stopped hours, the body's state, and the felt words
write the diary in `artifacts/agent/`. The run has a loaded and an
unloaded mode; the unloaded mode is the judged e2e target.

## The judged suite

`tests/MikeSurvival.E2E.Judge.Tests` — the plausibility review, run end to
end. The suite builds and runs the harness in fresh temp directories,
regenerates the diaries, and puts them before an LLM physiology-plausibility
judge. The judge receives each scenario's parameters and criteria and rules on
whether a human could do the day — at these weights, on this food and water, at
these paces and temperatures, with this recovery. A substantive failing verdict
fails the test with the judge's reasons printed verbatim. Each judge call is
one OpenAI-compatible request at temperature 0, keyed by the gitignored keys
file `secrets/api-keys.env`, skipped cleanly when the file or its
`OPENROUTER_API_KEY` field is missing. `e2e-judge-design.md`.

- `DiariesJudgeTests` runs `MikeSurvival.Harness` (hill walk, loaded training
  day, two-day climb, three consecutive march days).
- `VitalsJudgeTests` runs `MikeSurvival.Harness vitals` (hot desert march &
  dehydration, cold rain soaking & shivering rewarming, and a two-day fast on
  water and salt).
- `ShortTimescaleJudgeTests` runs `MikeSurvival.Harness short` (seconds-to-minutes
  uphill snow pack climb, all-out flat sprint to W' exhaustion with HRR60 and
  breathing EPOC recovery, and acute 0 °C wet gale shivering onset).
- `AgentRunJudgeTests` lets the LLM driver take the survivor over the golden
  route unloaded and puts the diary it wrote before the judge.

Standing rules:

- **Diary coverage:** every modeled system must render its observable
  facts into the diary — a system the diary never shows is a system the
  judges cannot catch.
- **Scenario sourcing:** recorded days are modeled on published protocols
  or measured field days, not invented; the sources live in code
  comments, never in the judge's copy.
- **Two-judge panel:** independent judge runs over the same diaries;
  a day passes only if every judge rules it plausible; disagreement is
  itself an escalation.
- **Verdict file:** every check run overwrites `verdicts-log.jsonl` with a
  timestamped, model-hash-stamped entry for that run — the file holds the
  latest run only.

The judges report what seems implausible and why; they do not diagnose.

## The 3D shell

`godot/` — the Godot 4.7 (.NET) 3D playground: an unbounded 1:1 Colorado alpine
wilderness (~340 m vertical relief, 3.8 km distant mountain horizon rings)
streamed in 64 m chunks (1 m hero / 2 m near / 8 m canopy horizon LODs, with
background thread preparation and per-frame GPU upload budgets) and
floating-origin rebasing directly from `MikeSurvival.Model`'s `TerrainField`,
`WorldChunkStore` (including `ForestStand`/`ForestClearing` Poisson-style conifer
and clonal aspen canopy expansion across the loaded horizon), and `TerrainWorld`.
Biomes render rooted 3D conifers, Colorado quaking aspens, dead snags, exposed
root runners, fractured granite outcrops, giant boulder clusters, bunched
wildflower drifts, carved mountain rills/creeks/rivers rendered as 5-across
mitered spline water ribbons and perched alpine lakes/tarns driven by
`HydrologyField` (Forward+ unshaded energy-conserving Fresnel, Beer–Lambert
absorption, stream-space refraction and caustics, SSR, selective Froude
whitewater foam, and zero-double-fog aerial perspective), recessed water seeps,
stochastic-tiled forest-floor duff/meadow turf, and crustose-lichen granite
shaders, layered with async LLM near/mid look-cone stand, clearing, and landmark
authoring and close-up feature inspection (`LlmWorldAuthor.cs`, falling back
cleanly to deterministic procedural chunks when offline). The survivor moves
with WASD and mouse/trackpad look under an over-the-shoulder behind-the-back
camera, while the HUD, 41-stat inspector, weather overlay, `F9` screenshot and
feedback-note capture (`notes/feedback.md`), field-recorded audio (with exact
`FindNearestStream` stream proximity), and session recorder read live
`WorldReadout` frames from `src/MikeSurvival.WalkSim`.
`tools/visual_qa_workflow.py` captures six fixed Forward+ biome renders and
compares them against the Colorado reference photo library under
`references/colorado/`, and `--live-bridge` opens a localhost dev bridge
(`LiveDevBridge.cs`) for live teleporting, viewport capture, shader hot-reload,
runtime asset/texture swapping, `PlacementTuning` adjustments, and prop
staging. `shell-design.md`.

## Order of work

In place:
- The model core: musculature, glycogen, dynamic body mass, versioned
  persistence (`SaveVersion = 2`), real food/digestion and Forbes–Hall
  multi-day energy balance (`NutritionStore`), two-node core/skin
  thermoregulation and clothing (`ThermalState`, `EnvironmentState`,
  `ClothingState`), two-state fluid/sodium balance with gastric water cap
  (`HydrationState`, `Drink`), and cardiovascular readouts (`CardioState`:
  bi-exponential heart rate recovery, thermal and dehydration drift,
  biphasic breathing rate, tunnel vision, and `VitalStatus`).
- The 1D `Route`/`World` and unbounded 3D `TerrainField`/`WorldChunkStore`/`TerrainWorld`
  with activities (including thermal wake-interrupts and vital event logging),
  the harness (including the `vitals` and `short` scenarios), the agent run, the
  judged suite (`DiariesJudgeTests`, `VitalsJudgeTests`, `ShortTimescaleJudgeTests`,
  `AgentRunJudgeTests`), the physics-invariant test suite (`PhysicsInvariantsTests`),
  and the Godot 3D streaming terrain shell with floating-origin chunks, parametric
  3D wilderness features, async LLM zone/inspection authoring, behind-the-back
  over-the-shoulder camera, WASD + trackpad/mouse look, live vitals, drink,
  clothing, weather controls, hover-over stat explanations, the toggleable
  41-stat All-Stats Inspector (`Tab`/`I`), and real field-recorded audio with
  biomechanical footstep cadence (`AudioController.cs`).
- Typed quantities by physical dimension across the entire model (`MassKg`,
  `MassG`, `MassRateGPerMin`, `VolumeL`, `VolumeRateLPerHour`, `SoluteMmol`,
  `TempC`, `ThermalInsulationClo`, `PowerW`, `EnergyKcal`, `ConcentrationMmolL`,
  `RateBpm`, `DischargeM3PerSec`, `ChannelSlope`, `ManningRoughness`,
  `FroudeNumber`, `WorldHours`, `WorldSeconds`, `Fraction`), with zero
  `.ToDisplayDouble()` readouts inside `src/MikeSurvival.Model`.

Next:
- Additional body and survival systems chosen and verified one pass at a time
  through conservation tests, step-invariance tests, and the judged suite.
