# Comment Audit — MikeSurvival

## Verdicts per file

**src/MikeSurvival.Model:** BodyRhythm OK · Clock OK · Route OK · Gait OK · Actions 1 finding · Activities OK · Acts OK · GlycogenStore 1 · Demands 1 · Energy 9 · Body 20 · MuscleGroup 12 · FeltProse 3 · BodyState 6 · World 4 · Units 6 · IsExternalInit OK

**src/MikeSurvival.BodyBench:** BenchEvents 1 · BenchIntent 2 · Compare OK · DiaryTable OK · GlobalUsings OK · PlainWords OK · ScriptFile OK · SimCommand 1 · Snapshots 1 · TimelineTable 1 · BenchSession 1 · CommandParser OK (note) · Executor OK · IsExternalInit OK

**src/MikeSurvival.WalkSim:** PacePresets OK · WorldReadout 1

**harness:** BenchCli Program OK · Repl OK · PlayLoop OK · Harness Program OK (note)

**godot:** Main 1 · RidgeLayer OK · PlayerFigure OK · SessionRecorder OK · TerrainDeco OK · WalkHud 2 (1 comment, 1 note)

**tests/Bench.Tests:** BenchTestBase OK · CompareTests OK · DiaryTableTests OK · EventTests 1 · ExecutorParityTests 3 · ExportTests OK · MarchDayScriptTests OK · ParserTests OK · SnapshotTests OK

**tests/Model.Tests:** ActTests 2 · CarryCapTests 4 · ContractGateTests OK · DiaryLedgerTests 1 · EnergyTests 6 · FeltTests 10 · GradeDemandTests 2 · PaceCapTests OK · RouteTests OK · ScenarioRunner OK · ScenarioRunnerTests OK · SplitBodyTests 15 · StrengthTests 1 · TimelineTests 4 · WorldReadoutTests OK · WorldTests 5

**tests/E2E.Judge.Tests (all 16):** OK — clean, current, self-contained comments throughout.

**Totals: ~124 findings — stale 87 · context/history 22 · inaccurate 5 · narrates-the-obvious 1 · unreadable/duplicate 5.** One pattern dominates: the rename (limit, back, breathless/starved, out-of-fuel, refill cap, could-query) never reached the model's doc comments.

## Findings

### Stale vocabulary (old words: trunk, line, bonk, ceiling, gassed, empty, tank-out)

- `src\MikeSurvival.Model\Actions.cs` 10, 23 — "the trunk" → "the back".
- `src\MikeSurvival.Model\GlycogenStore.cs` 6, 7, 13 — "bonk floor" → "the out-of-fuel floor".
- `src\MikeSurvival.Model\Demands.cs` 30–31, 63–64 ("ladder ... trunk 50"), 111 — trunk → back.
- `src\MikeSurvival.Model\Energy.cs` 25–28 ("reserve ceiling ... floored at the bonk floor" — also double-stale: refill cap, out-of-fuel floor), 48, 57 ("bonk speed fraction" → out-of-fuel pace fraction), 78 ("trunk 2 kJ"), 89–94 ("sustainable line" → limit), 216.
- `src\MikeSurvival.Model\Body.cs` — trunk: 15, 78, 279, 430, 602, 662–663; bonk: 138, 389, 400, 465, 627 ("bonk state" → out-of-fuel state); ceiling: 565–567 → refill cap.
- `src\MikeSurvival.Model\MuscleGroup.cs` 21–33 — worst single summary in the repo: "'gassed — nothing left in the lungs' from 3 W, and 'empty — every breath burns' from 5 W" — the code says "breathless — can't fill the lungs" / "starved of air — every breath burns"; the 21–33 summary must be rewritten to the actual table. Also 83–84, 182, 189 (ceiling), 355–356 ("An earlier version charged nothing at or below 12... the legs and the trunk" — history + stale), 477–478, 504–506, 534–535.
- `src\MikeSurvival.Model\BodyState.cs` 11 ("per-group ceilings"), 441 ("the shared fuel ceiling"), 602–605 ("the trunk's 25 share ... against the trunk's line" — double stale).
- `src\MikeSurvival.Model\World.cs` 107, 389–390, 420–421 — bonk → out of fuel.
- `src\MikeSurvival.Units\Units.cs` 722–723 ("the share of a line, a fraction of the ceiling"), 1046–1047 ("to the bonk floor").
- `src\MikeSurvival.Model\FeltProse.cs` 42 ("tank-out shuffles" → out-of-fuel shuffles), 46 ("legs are empty" — actual word is "spent"), 199 ("the legs' line when the body is bonked").
- `src\MikeSurvival.BodyBench\BenchEvents.cs` 15 ("the 20% bonk floor"); BenchIntent.cs 10–11 ("carriage on the trunk"); SimCommand.cs 4 ("legs, arms, trunk"); TimelineTable.cs 27 ("the tanks' ceiling").
- `src\MikeSurvival.WalkSim\WorldReadout.cs` 63 — "at or below the bonk floor".
- `godot\WalkHud.cs` 201–203 — "the group's watts against its own sustainable line ... when the line is exceeded" → limit.
- Tests: EventTests.cs 5–8; ActTests.cs 76–77, 214; CarryCapTests.cs 9, 102–104, 124; FeltTests.cs 6–8 ("supra-line"), 52, 94 ("empty"), 370, 375; SplitBodyTests.cs 6–8, 11 ("trunk 2 kJ; lines legs 819 W"), 94, 101, 132, 171, 175, 195, 244, 304, 320, 426–427, 455–458; TimelineTests.cs 104, 111–113 ("505 W against an 819 W line"), 121–122 ("fuel-limited ceiling"); WorldTests.cs 289 ("the bonk floor is one division away"), 319–323, 336–338, 341, 344; EnergyTests.cs 198, 204–206, 301–303, 386, 493.

### Context-dependent / history (only parse with the author's memory)

- `src\MikeSurvival.Model\Energy.cs` 391–393 — "the typical post-hike E≈38" names a number from a past analysis session, not anything in the file. → State the current value and where it comes from, or delete.
- `src\MikeSurvival.Model\Energy.cs` 426 — "not verified this session" refers to a verification conversation. → Delete or cite the source.
- `src\MikeSurvival.Model\MuscleGroup.cs` 355–356 — "An earlier version charged nothing at or below 12" — design history, forbidden by the docs rule. → State the current floor rule only.
- `src\MikeSurvival.Model\BodyState.cs` 466–470 — "The old single-band read named..." → describe the current banding.
- `src\MikeSurvival.Model\BodyState.cs` 655–663 — "a save written before the typed values" — migration history. → Describe what the lenient parse accepts today.
- `src\MikeSurvival.Model\World.cs` 353–354 — "until it exists ... the dev walk has always assumed" → state the current behavior.
- `src\MikeSurvival.Units\Units.cs` 7 — "the future analyzer" — a consumer that does not exist. → Say who needs the rounding guarantee today.
- `src\MikeSurvival.BodyBench\Snapshots.cs` 80–81 — "now ... exactly as it printed raw doubles before" — before/after narrative. → State the current serialization only.
- `tests\...\ExecutorParityTests.cs` 19–20 ("below the old fed-refill figure"), 105 ("Decision 7" — numbered decision lives in no file here). → Drop the reference.
- `tests\...\GradeDemandTests.cs` 7–9 ("a climb used to be drained as a flat stroll"), 66–68 ("which it did not before") — change history. → State the current grading.
- `tests\...\CarryCapTests.cs` 31–36 — "under the old model, the conviction the carry cap answers" — history. → State the current cap rule.
- `tests\...\DiaryLedgerTests.cs` 160–161 — "it is the one both judges caught" — references a past review incident.
- `tests\...\FeltTests.cs` 177–178 ("The ruling's semantic fix:"), 491 ("the old single-band pins"), 496–499 ("what each now renders ... once graded") — ruling/old/new framing.
- `tests\...\SplitBodyTests.cs` 403 ("the jump now draws on the legs' tank" — "now"), 596 ("a save from before the split").
- `tests\...\StrengthTests.cs` 53–55 — "The old rule discarded everything at or below 12, which is what made..." → state the current trickle rule.
- `tests\...\TimelineTests.cs` 148–149 — "the old limit cycle's signature" — old-vs-new framing.

### Inaccurate (comment contradicts today's code)

- `src\MikeSurvival.Model\Energy.cs` 23–24 and `src\MikeSurvival.Model\Body.cs` 372–373 — "uncapped pace" for the no-rhythm path: the fallback terrain cap of 6.0 m/s still applies. → "capped only by the fallback 6.0 m/s surface cap".
- `src\MikeSurvival.Model\MuscleGroup.cs` 519 — comment/example "30 empty": 30% is in the "like lead" band and the bottom word is "spent", not "empty".
- `src\MikeSurvival.BodyBench\BenchSession.cs` 618–619 — the summary on `CanMarchKmh` describes the whole could-query trio (carry, jump); it should describe only the march query, and the other two methods lack their own.
- `godot\Main.cs` 88–90 — "road — the model's neutral fallback": road is a listed surface (factor 1.0, cap 6.0); it merely happens to share those numbers with the fallback.

### Narrates the obvious

- `src\MikeSurvival.Model\Body.cs` 445 — "// Effort in watts." on a `PowerW` value. Delete.

### Unreadable / duplicate

- `src\MikeSurvival.Units\Units.cs` 308–309 vs 372–373 — two members carry the identical summary verbatim; 929–931 and 1546–1547 are orphaned duplicates of the preceding member's summary. Each member needs its own one-line summary.
- `tests\...\EnergyTests.cs` 6–13 — the class summary is pasted twice back to back. Delete one.
- `tests\...\FeltTests.cs` 71–73 — "have no damage condition and never read this table with a percent but zero" — garbled; also stale "trunk". Rewrite: "The arms and the back carry no damage; this table reads the legs' descent damage only."

### Out-of-comment-scope notes (not counted)

- `godot\WalkHud.cs` 165 — player-facing string `"Trunk"` (should be "Back"); the rename must eventually touch player text.
- `tests\...\JudgePrompt.cs` 84–97 — `ClimbScenario` prompt text tells the judge the columns are "trunk", "ceiling", "bonked" — dead vocabulary fed straight to the LLM judge; worth updating when comments are.
- `src\MikeSurvival.BodyBench\CommandParser.cs` help text and `harness\...\Program.cs` messages use `ab`, "bonk floor", "trunk" as string literals — same rename debt, different layer.

## Ten worst offenders

1. **`src\MikeSurvival.Model\Body.cs`** — ~20 findings: 12 stale (trunk/bonk/ceiling), 2 inaccurate, 1 narrates-the-obvious, 1 context.
2. **`tests\...\SplitBodyTests.cs`** — 15: the file's whole vocabulary is trunk/line/ceiling, plus "now" and save-history comments.
3. **`src\MikeSurvival.Model\MuscleGroup.cs`** — 12: headline BreathBand summary names words the table no longer contains; history comment; ceilings.
4. **`src\MikeSurvival.Model\Energy.cs`** — 9: bonk floor, trunk, sustainable line, uncapped-pace inaccuracy, two session-memory comments.
5. **`tests\...\FeltTests.cs`** — 10: supra-line, dead word "empty" pinned as if current, ruling history, garbled sentence.
6. **`tests\...\EnergyTests.cs`** — 6: duplicated class summary plus five stale bonk/ceiling comments.
7. **`src\MikeSurvival.Model\BodyState.cs`** — 6: ceilings, old single-band history, trunk+line solve comment, save-migration history.
8. **`src\MikeSurvival.Units\Units.cs`** — 6: two duplicate summaries, two orphaned duplicates, line/ceiling, bonk, future-analyzer.
9. **`tests\...\WorldTests.cs`** — 5: bonk floor and four "line" comments in event-timing tests.
10. **`src\MikeSurvival.Model\Demands.cs`** — 4: trunk in the demand table, the ladder, and the carry description.

No files were modified; this was a read-only audit.
