# AGENTS.md — MikeSurvival

Survival simulator. The agent owns the model design and the code: the body simulation, its constants, its scenarios, and their verification against physiology sources. Mike owns the shell around the model — concept, interface, scope, tone, engine/platform — and his pillars are binding.

## Working method

- **The agent owns the model design.** The body simulation — its structure, constants, scenarios, and realism targets — is designed, decided, and documented by the agent, with every constant verified against primary physiology sources as far as possible and unanchorable numbers marked honestly as design choices. Mike owns the shell around the model: concept, interface, scope, tone, engine/platform choices.
- **Shell design waits for Mike.** Do not pitch features, suggest interface designs, or take the pen on concept, interface, scope, tone, or platform. React to what Mike brings and dig into what he points at; if he asks for options or analysis, give them, otherwise hold your own ideas back. Model design decisions are the agent's to make and defend.
- **Minimum turns.** Do every task in as few turns as possible. Independent tool calls — reads, writes, edits, searches, shell commands, subagents — go out together in one step, stuffed into as few calls as the task allows; a stream of one-call steps is wasted turns. Only calls that need a previous call's output wait. Compose related shell work into one command rather than several. Never split a batch to "keep messages readable" — the only reason to sequence is a real dependency. For bulk reads, size the batches against the session's context window first: get the word counts of everything to be read in one cheap step, then split the reads into the fewest batches that fit, re-reading anything that comes back output-truncated in offset chunks.
- **No question lists.** Do not walk Mike through setup questionnaires or decision trees. When something is genuinely missing and cannot be inferred, ask one direct question at most.
- **Wait for the go signal.** Mike says when it is time to code. Do not scaffold, plan code, or create project files before he does.
- **Plain speaking only.** Never use language that claims authority it has not earned. Three shapes to catch: a word that implies a mechanism but names nothing you can point at; a metaphor from another field used as if it were the name of the thing; and a claim that a number was measured, published, or sourced when it was chosen or estimated. Real terms are fine however obscure, as long as they mean something specific. The test: point at the thing and say what it is in one sentence, or use the plain word. Talking about your own writing is the same fault in another costume: "plain version", "stated plainly", "to put it simply", "let me be clear", "said differently". Announcing plainness is not plainness, and a second version of what you already wrote is padding. Say the thing once, the way a person would say it, and stop.
- **Units in names.** Every stored or passed quantity ends with its unit of measure: `LoadKg`, `SpeedMps`, `ReservePct`, `GradePct`, `ReserveRefillFastTauSec`, `EimdTauHours`, `EffortWatts`, `WholeBodyReserveJ`, `ChoKcalPerG`, `EnergyFrac`. A name without a unit is a rating or a count that has none. Methods are actions, not quantities, so they keep action names. No abbreviations in symbol names unless the abbreviation is completely unambiguous: `LengthMeters`, not `LengthM`; `OffsetMeters`, not `OffsetM`.
- **Clean up after testing.** Once a round of testing is done and its findings are analyzed, everything created for it is removed — test scripts, scratch files, probe output, throwaway tools. The repository holds design, source, tests, and verified results; nothing else.
- **Keep the dev plan current.** `design/dev-plan.md` states what exists, what is next, and the standing plausibility-review rules. Every pass that lands, removes, or reshapes tooling or the shell updates it as part of that pass — it is never allowed to drift from what is actually built.

## Documentation purity

- Documentation in this folder describes the current design only. Never reference old, abandoned, or superseded designs in any way — no history of what was tried, deleted, or changed, no "previously we...", no design changelogs.
- When the design changes, rewrite the affected docs so they state the current design as if it were always the design. Docs are regenerated, not annotated.
- **The design leads, the code follows.** Design docs state design decisions made with Mike — they are never derived from reading the implementation. If the code disagrees with a design doc, the code is wrong until the design changes.
- Do not create design-history, decision-log, or migration documents unless Mike explicitly asks.
- **No meta-commentary or methodology slop in docs.** Documentation states the design — never the process around it. Forbidden: authority and ownership annotations ("Mike's call", "the team decides"), invented labels that dress up ordinary things ("completeness frame", "open design space", "layer" as decoration), section justifications ("this section explains why..."), and any sentence about the docs or the workflow rather than the simulation. Headings name what is there, not what it is for. If a sentence would survive being deleted without the design losing information, delete it.
- **No open-questions lists in docs.** No "Open design decisions", "Open questions", "TODO", or "to be decided" sections. They are changelogs in waiting — stale the moment a decision lands, confusing right after. Docs state only what is decided. Undecided things live in the discussion until Mike decides; then they enter the docs as design, in the section where they belong.

## Design pillars (Mike's words — treat as directives, not suggestions)

- The simulator must stay hard after mastery: easier once you learn the systems, but never easy.
- Real physiology. Where a feel target conflicts with what physiology predicts, physiology wins.
- Real survival elements: shelter, water, food. Real time, 1:1 — an hour is an hour.
- Crafting is hard and real; it does not make things easy, it just helps you not die.
- Reference points: The Long Dark, Winter Survival — specifically the scramble of their opening hours, not their overall difficulty curve.
- The body model comes first among systems: the simulation is about protecting that body.

## References on disk

- `E:\dev\CustomMiseryMod\` — additional context on the difficulty philosophy.

## State

- Stack decided: C# everywhere. The model is a plain C# library on the
  .NET Standard 2.1 API surface (portable to plain dotnet, Godot, Unity);
  the harness is plain dotnet; the shell is Godot 4 .NET, and the dev
  walk UI lives in `godot/`. The model and the WalkSim bridge stay on the
  netstandard2.1 API surface.
- The harness exists: `src/MikeSurvival.Model` (ported energy system +
  world clock), `tests/MikeSurvival.Model.Tests` (xUnit tests).
  Run: `dotnet test MikeSurvival.slnx`. The dev walk playground runs from
  `godot/project.godot` in Godot 4 (.NET).
- The manual testing bench lives in `src/MikeSurvival.BodyBench` +
  `harness/MikeSurvival.BenchCli`; run with no args for the REPL or
  `run <file>` for scripts.
- The LLM-judged end-to-end suite lives in
  `tests/MikeSurvival.E2E.Judge.Tests`; keyed by the gitignored keys file
  `secrets/api-keys.env`, skipped while it or its `OPENROUTER_API_KEY`
  field is missing.
- The development design document is `design/dev-plan.md`; the per-feature
  docs it points at carry the detail.
- The training-capacity simulation suite must be rebuilt before any
  capacity-adaptation runs.
