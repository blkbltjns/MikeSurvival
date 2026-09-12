# Dev Plan

## Stack decisions

- **Language: C#, everywhere.** The model is a plain C# library targeting
  the .NET Standard 2.1 API surface, so the identical source compiles in
  plain dotnet, Godot, and Unity (including Unity's 2026 CoreCLR
  transition). One language, one model, no port step.
- **Harness: plain dotnet.** The tests and scenario runner
  run headless (`dotnet test`) — the systems loop never touches an editor.
- **Shell engine: decided at the shell phase.** Godot (text-first scenes)
  and Unity (bigger ecosystem, modding) both consume the model unchanged;
  the transfer is a thin-shell rewrite.

## Approach

The heavy systems come first. The final engine and GUI stack are chosen
when the systems' real demands are known — the systems are pure models
that do not care what renders them.

- **Model core** — pure simulation, no rendering, no engine calls, fully
  scriptable and testable. The first system is the body model
  (`body-design.md`, `energy-system-design.md`).
- **Dev harness** — scripted scenarios and tests that decide whether every
  change to the model is allowed to stand. Scriptable inputs drive any
  situation on demand.
- **Plausibility review** — a vision-enabled LLM panel judges whether the
  model's output is realistic. The judges are formula-blind: they see only
  rendered day diaries written in observable terms (distance, duration,
  load, food in kcal, sleep, graded capability self-reports) — never the
  formulas, constants, specifications, or design docs. It rules with general
  physiology knowledge: could a human do this day, at these weights, on
  this food, in this time. Standing rules:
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
  The judges only report what seems implausible and why it seems so; they
  do not diagnose. Diagnosis is the agent's: implementation bug, bad
  expectation, or design question; design questions reach Mike with a
  recommendation.
- **Dev GUI** — a minimal window into the running systems: watch state
  evolve in real time, inject inputs by hand. Not the final shell UI.
- **Final stack** — the shell around the finished model; the model ports
  behind a real shell.

## Order of work

1. Body model (energy system first), harness, and dev GUI, growing system
   by system.
2. Shell-engine decision and port when the systems demand it.
