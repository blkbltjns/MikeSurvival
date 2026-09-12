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

## The model core

`src/MikeSurvival.Model` — the body simulation and the world clock, plain
C#, no rendering, no engine calls, fully scriptable and testable, with the
xUnit suite in `tests/MikeSurvival.Model.Tests` gating every change. The
model's API is typed end to end: quantities carry their unit of measure as
a type (`ReservePct`, `PowerW`, `LoadKg`, `WorldHours`), built on base SI
units (`Kilogram`, `Meter`, `Second`) whose `Create` factories are the only
raw entry points, marked `[Unit]` and `[BaseUnit]` and enforced by a
contract-gate test that fails on any bare `System.Double` in the model's
public or internal surface. The body's state is its three muscle-group
objects (`MuscleGroup`): a group owns its
intra-group state and transitions — tank, refill pools, strength pools,
exhaustion and pace-cap flags, coupling countdown, and the felt read off
its own state (the wind off the supra-line drain, the muscle off the
strength, the sore off the damage, each through its component table).
The shared fuel store is a subsystem object the same
way (`GlycogenStore`): the store percent plus the burn and refuel
transitions and the bonk read. The body owns the cross-group orchestration:
the watt split, the demand routing, the ceilings, the coupling penalty, the
aggregates, and the save. The model's public API is `Body`: the shell steps
the body (`TakeStep`), jumps it, and asks it what it can do and how it
feels — the can-do check as a bare bool, the felt words per group, the
bonk, the sustainable pace, the heaviest one-hand carry, and the
plain-words refusal for the instrument tier. The state machinery
(`BodyState`, `MuscleGroup`, `GlycogenStore`) is internal to the model
assembly; the instrument tier — the model's suite, the harness, the body
bench, the dev-walk bridge — reads it through InternalsVisibleTo, and the
persisted save stays public. The body's structure and constants live in
`body-design.md` and `energy-system-design.md`; the typed-value
architecture, the subsystem-object composition, and the capability-facade
query set are specified there.

Consumers read the body at the moment of display: the shell through the
body's own queries, the instrument tier through the groups' typed
properties and felt words and the bench render functions. A consumer does
not store a projection off to the
side: a cached copy of felt state goes stale the tick after it is taken,
and two readers holding different copies disagree about the same body.

Correct — read the source at display time:

```csharp
hud.Legs = body.LegsFelt;                 // the shell, through the body
hud.Legs = bodyState.FeltLineOf(GroupKind.Legs);   // the instrument tier, through the state
```

Incorrect — store a projection and refer to it:

```csharp
var felt = body.LegsFelt;   // a copy the body no longer updates
hud.Legs = felt;   // true when taken, wrong the next tick
```

## The harness

`harness/MikeSurvival.Harness` — drives the model end to end over its
scenarios and writes the artifacts: the day diaries and the verdict
history in `artifacts/plausibility/`. It is the producer of everything
the judges read.

## The body bench

`src/MikeSurvival.BodyBench` — the netstandard2.1 command layer over the
body — and `harness/MikeSurvival.BenchCli`, the console REPL and script
runner. The manual testing interface: drive the body, perturb it, inspect
it, compare two runs of it, in plain words. `body-bench-design.md`.

## The judged suite

`tests/MikeSurvival.E2E.Judge.Tests` — the plausibility review, run end to
end. The suite builds and runs the harness in fresh temp directories,
regenerates the diaries, and puts them before two independent LLM judges.
The **physiology-plausibility judge** receives the scenario's parameters
and criteria and rules on whether a human could do the day — at these
weights, on this food, at these paces, with this recovery. The
**smell-test judge** receives only the survivor's felt experience, every
model meter stripped, and rules on whether the days read like something a
real person would live through. Both must pass; a substantive failing
verdict fails the test with that judge's reasons printed verbatim. Each
judge is one OpenAI-compatible call at temperature 0, and the suite is
env-gated (`MIKESURVIVAL_JUDGE_*`), green when the variables are unset.
`e2e-judge-design.md`.

Standing rules:

- **Diary coverage:** every modeled system must render its observable
  facts into the diary — a system the diary never shows is a system the
  judges cannot catch.
- **Scenario sourcing:** golden days are modeled on published protocols
  or measured field days, not invented; the sources live in code
  comments, never in the judge's copy.
- **Two-judge panel:** independent judge runs over the same diaries;
  a day passes only if every judge rules it plausible; disagreement is
  itself an escalation.
- **Verdict history:** every check run appends a timestamped, model-hash-
  stamped entry to `verdicts-log.jsonl`, so drift is visible across
  model changes.

The judges report what seems implausible and why; they do not diagnose.

## The dev walk

`godot/` — the Godot playground, the shell's first piece: a side-view
strip where the survivor walks at a chosen pace and the body-model meters
react. The camera is locked to the survivor; terrain cues and distance
posts scroll past; the figure walks its cycle; the HUD shows the meters;
a dev time-scale slider stretches the clock; and the session recorder
writes the session's felt-state log outside the repository. The bridge
`src/MikeSurvival.WalkSim` keeps the engine out of the model.
`shell-design.md`.

## Order of work

In place: the model core, the harness, the body bench, the judged suite,
and the dev walk. Next: grow the simulator body by body — intake, waste
removal, physical limits, and regulation joining the energy system, each
through the same tests and the same judges — and the real shell around
it, begun with the dev walk.
