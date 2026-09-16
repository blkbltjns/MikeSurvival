# Naming & terminology review — E:\dev\MikeSurvival

Read-only. Nothing in the repository was created, edited or deleted.

Test applied to each name: if the word appeared on a screen or in a sentence with no code around it, could an ordinary adult point at the thing it names?

Surface tags: **[screen]** a player reads it · **[hud]** on the Godot panel · **[script]** a bench-script author types it · **[docs]** design prose · **[comment]** · **[code]** symbol only · **[key]** persisted.

---

## Ranked worst offenders (worst first)

1. `bonk` / "out of fuel — glycogen at the 20% **bonk floor**" / "**BONK FLOOR** — the pace shuffles" — `BenchEvents.cs:82`, `BenchSession.cs:541`, `World.cs:429`, `WalkHud.cs:107` — endurance-sport slang for running out of fuel; means nothing to anyone else, and reads as a knock on the head — "ran out of fuel (20% left)".
2. `EIMD%` / "eimd 12.0%" / "EIMD (legs) 12.0%" / "damage healed — eimd 0%" — `WalkHud.cs:169`, `SessionRecorder.cs:48`, `TimelineTable.cs:20`, `BenchSession.cs:347,543,545`, `Executor.cs:398-399`, `harness/Program.cs:62` — a five-letter acronym nobody outside sports science can expand; the ordinary words are right there — "muscle damage (legs) %".
3. `can` the container vs `can` the verb — `BenchIntent.cs:29` (`CanKg`), `SimCommand.cs:65` (`Carry`), `SimCommand.cs:24-33` (`CanQuery`), `Executor.cs:216-236` ("the can is in hand", "the can is up"), `CommandParser.cs:268-283` (`can march 6.5`) — one tool uses "can" for a 20 kg water container and for "am I able to", often on adjacent lines — "water can" for the object, `could` for the query.
4. `line` — three different things. `BenchSession.cs:550` ("watts/line"), `:639,665` ("the legs' line supports 6.4 km/h"), `BodyState.cs:451` (`GroupLineWattsNow`) = the sustainable watt ceiling; `World.cs:436,439` ("the legs tank reaches the **exhaustion line**", "recovers past the **release line**") = a 2%/10% tank mark; `WalkHud.cs:159`/`SessionRecorder.cs:49` draw it as text next to a drawn ridge line. A person reads "line" as a queue, a rope, or the ground profile — "watts limit" and "empty mark".
5. `gassed — nothing left in the lungs` — `MuscleGroup.cs:444`, `FeltProse.cs:163` — "gassed" is what a normal person says when the *fuel* runs out, which in this model is the separate `bonked` state; here it means breathlessness — "breathless — can't fill the lungs".
6. `refused for force: strike` / "the loaded march is refused for force" — `Body.cs:219`, `BodyState.cs:343`, `BenchSession.cs:634`, `Executor.cs:168-170,222-225` — "force" is a physics quantity; the person cannot tell it means "your muscles aren't strong enough yet" — "not strong enough yet: strike".
7. `empty` — three different player-facing states. Muscle band "empty — nothing left in them" (`MuscleGroup.cs:459`) = strength; wind band "empty — every breath burns" (`:445`) = breathlessness; exhaustion override "legs empty — pace capped at what they can hold" (`Body.cs:167`) = the 2% tank latch; bonk line "empty and done — shuffling" (`FeltProse.cs:208`) = no fuel. One word, four mechanisms — give each its own word.
8. "the pace cap **arms**" / "**held pace cap** on the legs" / "the pace cap **clears**" — `World.cs:436-440`, `Body.cs:182-184`, `BenchSession.cs:591` — `arms` is a muscle group in this very project, and a *cap* cannot arm; a weapon metaphor in the one sentence that explains why you slowed down — "the pace limit switches on / holds / lifts".
9. "no jump — the jump would take the legs' **usable reserve** past the **2% floor**" — `Body.cs:122-124`, `BenchSession.cs:467,690` — two unexplained abstractions stacked; "usable reserve" is a tank after a penalty, "floor" is a minimum — "you can't jump: it would leave your legs too empty to keep going".
10. `every reported act available` — `BodyState.cs:342`, `artifacts/plausibility/diaries.md:27` — "reported" to whom, and "act" is a code word; a person reads a status line and cannot tell what list is being discussed — "you can still do everything on the list".
11. `capped — the pace cap holds while the legs refill; it lifts when you stop` — `Body.cs:169`, `diaries.md:50` — four mechanism words ("capped", "cap", "holds", "lifts") to say "you are slowed down" — "you're held to this pace until you stop and the legs refill".
12. `tank ceiling` / `Ceiling%` — `BenchSession.cs:539`, `TimelineTable.cs:21`, `WalkHud.cs:157`, `harness/Program.cs:678` — "ceiling" is a room; two metaphors stacked on a percentage — "the legs can refill to 82% at most".
13. Two different soreness scales, both player-facing. `PlainWords.Soreness` (`PlainWords.cs:49-53`) cuts at 3 / 10 / 30; `MuscleGroup.SoreBands` (`MuscleGroup.cs:467-473`) cuts the same damage at 3 / 8 / 15. The bench day-diary and the timeline can describe one body's damage with different words — one scale.
14. `gly%`, `ceil%`, `str%`, `eimd`, `legs W/line` (console watch) vs `Glycogen%`, `Ceiling%`, `Strength%`, `EIMD%`, `Legs load W/line` (exported table) — `BenchSession.cs:346-351` vs `TimelineTable.cs:20-22` — the same tool spells the same columns two ways depending on whether you watched or exported — one spelling.
15. `terrain road` — the diary and the dev walk print terrain `road` (`harness/Program.cs:508`, `BenchIntent.cs:50`), but `road` is not in the model's surface table (`Energy.cs:633-642`: grass, dirt, rock, stone, gravel, forest, snow, ice, sand, mud) and `terrain road` is rejected by the parser (`CommandParser.cs:26-27,121`) — a name that exists in the output and not in the input; it silently reads a neutral fallback — name it in the table or stop printing it.
16. `fed at 0.6 availability` — `BenchSession.cs:535-536`, `Executor.cs:311` — availability of what, and 0.6 of what; the script says `fed 0.6` and the docs say "fuel availability" — "eating 60% of what you burn".
17. `cross-group penalty armed — legs drained; arms and trunk can draw on 62% of their tanks for 15 min` — `BenchEvents.cs:117-119`, `BenchSession.cs:606-609` — invented; it names a real measured effect (tiring one part weakens the others) in language about drain and draw — "tired legs are holding the arms and trunk back".
18. `muscle damage accruing — eimd 12.0%` — `BenchEvents.cs:139` — "accruing" is a banking word for damage building up — "muscle damage building — 12.0%".
19. "billed +8.0%" / "grade live … **billed** …" — `WalkHud.cs:144-145` — billing is about money; this is the grade the sim actually charged — "actual grade" / "grade now".
20. `269/180 W !` — `WalkHud.cs:206` — a bare ratio and a bare exclamation mark, never explained on screen; the numbers are watts now and that group's watts limit — "269 W of a 180 W limit — over".
21. "asked 6.5" with no unit, beside "1.8 m/s" and "6.5 km/h" in the same panel — `WalkHud.cs:142-146` — three renderings of one quantity on three adjacent lines — one unit on the panel.
22. "walking at 6.5 km/h" printed next to "4.2 km/h (asked 6.5)" — `WalkHud.cs:141-143` reading `Activities.cs:102-103` — the HUD states two different speeds for one walk; the first is a wish, the second is the truth — "walking · 4.2 km/h (you asked for 6.5)".
23. `resting until the legs tank is back to 60%` — `Activities.cs:200` — missing possessive, and "tank" is a metaphor — "resting until your legs are back to 60%".
24. `heaviest one-hand carry 44 kg` — `BodyState.cs:333` — keep the number; "one-hand carry" is the act's name, not a person's word — "you can still carry 44 kg in one hand".
25. `capped/latched groups: none` — `WalkHud.cs:170-172` — two machine-state words joined by a slash; "latched" names nothing pointable — "groups held back: none".
26. `m up`, `m` (session-log columns) — `SessionRecorder.cs:47` — bare units in a header with two meanings — "km along" / "height m".
27. `Hoursstart`, `Hoursend`, `Hourstod` — `harness/Program.cs:238,361` — run-together compounds; `tod` = time of day, unexpandable — `fromHour`, `toHour`, `hourOfDay`.
28. `void Tick(...)` / `PerformResult Tick` / `_ticks` / `TickColor` — `harness/Program.cs:63,312`, `TerrainDeco.cs:34,44,116` — "tick" is one simulation step in the model and a small mark drawn on the ground in the Godot decoration — one word, two unrelated things.
29. `Snap` / `snap` — `harness/Program.cs:78,775` (one step's result) vs `Executor.cs:869` and the `snap <name>` command (a saved session) — same four letters for a tick and a save file.
30. `Load` — kilograms in the diary (`DiaryTable.cs:16`, printed `{LoadKg:0} kg`) vs watts in the session log (`SessionRecorder.cs:49`, `Legs load W/line`) — one column name, two units.
31. `Legs` — a whole felt sentence in the day diary (`DiaryTable.cs:16`, value from `PlainWords.Legs`) vs a percentage in the timeline (`TimelineTable.cs:21` `Legs%`, `WalkHud.cs:159`) — same column name, a sentence in one table and a number in the other.
32. `camp` — a place in the diary (`harness/Program.cs:504` terrain column) vs an activity in the timeline (`harness/Program.cs:812` `doing = "camp"`, meaning standing around) — one word, a location and a behaviour.
33. `ground` / `surface` / `terrain` — `WalkHud.cs:180` ("ground road"), `SessionRecorder.cs:47` ("Surface"), `DiaryTable.cs:16` ("Terrain") — three words for one thing, and the "Terrain" column mixes surfaces (`road`, `rock`, `grass`) with places (`camp`, `home`, `summit`, `ridge`).
34. `asked` / `target` / `billed` / `credited` — `WalkHud.cs:143,145`, `WorldReadout.cs:32` (`TargetSpeedMps`), `Main.cs:273` (`CreditedSpeedMps`) — four words for two ideas ("what you asked for", "what you got"), none explained on screen.
35. `ff` — `scenarios/march-day.bench:19`, `PlayLoop.cs:18` ("use `ff <dur>` here"), `Executor.cs:858-859` — unexpandable abbreviation, and the one message that recommends it does not say what it is — `advance` / `fast-forward`.
36. `drive, perturb, inspect, compare.` — `Repl.cs:12`, `Executor.cs:60-77,821-841` — "perturb" is a laboratory verb, "drive" is a vehicle verb; the help screen is the first thing a person reads — "run it, nudge it by hand, look at it, compare".
37. `headless script run` / `the REPL` — `BenchCli/Program.cs:30-31`, `Repl.cs:5` — "headless" and "REPL" are unexpandable to a non-programmer, and the REPL is only expanded in a comment — "run a script without a window" / "the prompt".
38. `body(a)>` prompt — `Repl.cs:26-29` — a parenthesised letter whose scheme is explained in a doc comment, not to the person at the prompt.
39. `pack 16`, `fed 0.6`, `march 6.48`, `walk 3.96` — `scenarios/march-day.bench:15-26` — numbers with no unit; 16 what, 0.6 of what — `pack 16kg`, `fed 0.6 of demand`.
40. `carry on` — `scenarios/march-day.bench:24`, `Executor.cs:216-236` — reads as the English idiom "continue", not "pick the water can up" — `can on` / `can off`.
41. `march 6.5 km/h now: the legs' line supports 6.4 km/h — no, the pace caps at that.` — `BenchSession.cs:665-667` — three jargon words ("line", "caps", "that") in one answer to a yes/no question — "no — 6.4 km/h is the most your legs can hold".
42. `shuffle` — `PacePresets.cs:11,20`, `WalkHud.cs:107,115`, `BenchSession.cs:501` — a card/dance word for slow walking, used as a pace-preset name and as the bonk's verb — `slow`.
43. `2% exhaustion threshold` / `10% recovery` / `the held cap the latch armed` — `harness/Program.cs:684-688` — mechanism jargon in prose a reader sees; "latch" is a hardware metaphor for a flag that stays on — "a group that hit empty, or whose limit is held until you next stop".
44. `EIMD` in the model's timeline heading and `eimd` in the day diary — `harness/Program.cs:62` vs `SessionRecorder.cs:48` vs `EimdPct` — one acronym, three casings across three outputs.
45. `hour glycogen legs arms trunk ceiling eimd exhausted bonked km` — `harness/Program.cs:62` — a debug header of bare jargon — spell it out or delete it.
46. `hashModel`, `implausibleElements`, `smellsReal`-style JSON keys — `harness/Program.cs:48,174-179` — on-disk keys a judge and a reader meet; `hashModel` is a fingerprint of the source files — `modelFingerprint`.
47. `# Expedition Logs — Plausibility Review` and "graded capability self-reports" — `harness/Program.cs:9,35,43-44` — "expedition" for a simulated training day; "graded capability self-report" is report-writing jargon in text a judge reads — "field logs", "what the person said they could do".
48. `Dose` — `Units.cs:951` (`DosePct`), `MuscleGroup.cs:248-280` (`ApplyStrengthDose`), `BodyState.cs:196-214` — a medical metaphor for a strength deficit; the same number is called "points" in the docs and the compare summary — "strength loss (points)".
49. `PctPoints` and `DosePct` — `Units.cs:951,1607` — two types, both meaning "percentage points", both printing `pts` (`Units.cs:1008,1656`), used for different quantities in the same expressions (`Body.cs:498,173`) — one type, or names that say which scale.
50. `Piece` / `PieceRates` / "the piece's rule of motion" — `World.cs:87-109,483-508`, comment `World.cs:89-92` — "piece" is an invented name for the span of time between two events, and "rule of motion" is physics for "the rates in force right now" — "SpanRates" / "the rates right now".
51. `Bill` / `BillStep` / `Settle` / `CommitPending` / `GridRemainder` / `Substep` — `World.cs:231-267,272,451`, comment `World.cs:449-450` — five metaphors for clock bookkeeping: charging a body, settling a debt, a grid, a sub-step — `AdvanceStep`, `LandOnEvent`, `StepLength`.
52. `latch` / `latched` / `sticky pacing` — `BodyState.cs:176`, `MuscleGroup.cs:137-141`, tests `PaceCapTests.cs:6,83,224` — a hardware metaphor for a flag that stays on — "once it starts, it stays until you stop".
53. `supra-line drain` / `supra-CP` / `sub-CP` — `MuscleGroup.cs:121-133`, `BodyState.cs:376-380`, `energy-system-design.md:82`, `Body.cs:348-353` — "supra" is Latin, "line" is the overloaded word from item 4 — "effort above the sustainable rate".
54. `Wind` for breathlessness — `MuscleGroup.cs:21-34,439-446`, `FeltProse.cs:106-111`, `FeltAnswer.Wind` — "wind" also means air moving; the component is the breathing channel — `Breath`.
55. `Weave` / `LeadWeave` / `EmptyWeave` / "the wrecked composite" — `FeltProse.cs:9,342-361`, `energy-system-design.md:700-701` — "weave" is an invented name for joining clauses — "the wrecked sentence".
56. `Lead` the phrase vs `Lead` the verb — `FeltProse.cs:8` (`FeltPart.Lead` = "legs like lead") vs `MuscleGroup.cs:117-119` (`IsDrained`, `LeadGroupFor`), `Body.cs:523-528` (`LeadGroup`), `BodyState.cs:359` ("the worst component leads") — one word, two meanings, in the same reading path.
57. `Trunk` in code vs `Back` in prose — `GroupKind.Trunk` (`MuscleGroup.cs:9`) vs `FeltPart.Back`, `BodyStatus.BackFelt` (`FeltProse.cs:23`, `Body.cs:144`) — one body part, two names, and the felt prose never says "trunk".
58. `Arms` in code vs `Grip` in prose — `GroupKind.Arms` vs `FeltPart.Grip`, `GripCapMps` (`FeltProse.cs:17`, `BodyState.cs:502`) — one part, two names.
59. `Kph` vs `Kmh` — `WorldReadout.cs:29` (`SpeedKph`) vs `BenchSession.cs:523` (`CreditedKmh`), `DiaryTable.cs:30` (`paceKmh`), `SimCommand.cs:53` (`Kmh`) — one unit, two abbreviations, in one build — `Kmh` everywhere (or `KmPerHour`).
60. `CreditedPaceMps` vs `CreditedSpeedMps` — `Body.cs:620` and `World.cs:96` vs `World.cs:195` — the same number, two names, in the same call chain — pick `CreditedPaceMps`.
61. `AskedPaceMps` / `TargetSpeedMps` / `intent.speedMps` — `Actions.cs:19`, `Body.cs:257` vs `SimInputs.SpeedMps` (`Body.cs:642`), `BenchIntent.cs:36`, `WorldReadout.cs:32`, `Snapshots.cs:24` — the pace you asked for has three names and the snapshot key says "speed" while every command says "pace" — `AskedPaceMps` and `askedPaceMps`.
62. `TodHours` / `DayHours` — `Units.cs:442`, `Clock.cs:21` (`WorldClock.DayHours`), `World.cs:23` (`WorldState.DayHours`), `SimContext.TodHours` (`Actions.cs:55`) — one quantity (hour of day) under an unexpandable abbreviation in one place and two plain words in two others — `HourOfDay`.
63. `Fraction` marked `[Unit]` — `Units.cs:51-52` — it is the dimensionless escape hatch, and the file's own header says it is "the one raw entry the type system has"; a `[Unit]` marker on a not-a-unit makes the marker mean nothing — drop the attribute, or rename it `Ratio`/`PlainNumber`.
64. `Frac` — `TerrainFrac`, `GradeFrac`, `EnergyFrac`, `SlowShareFrac`, `RefuelScaleFrac`, `CapacityFrac`, `Fraction.Frac()` — `Units.cs` throughout — an abbreviation for "fraction", on eleven types and a method, in a codebase whose own rule bans abbreviations — `Fraction` (or `Ratio`).
65. `GradePct` and `GradeFrac` — `Units.cs:638,692` — the same slope as two types; a reader must remember which call sites take which — one slope type.
66. `EnergyFrac` / `FuelFrac` / `RefuelScaleFrac` / `FedFrac` / "fuel availability" — `Units.cs:1339,1438`, `Energy.cs:883` (`FuelFactor(EnergyFrac FuelFrac)`), `BodyState.cs:151`, `BenchIntent.cs:67` (`FedFrac`), `harness/Program.cs:263` — one quantity with five names, and the type name contradicts the parameter name on the same line — `FoodFraction` from input, `RefuelRateFraction` out.
67. `RefuelScaleFrac` — `Units.cs:1438-1441` — "scale Frac" reads as a scale factor; the value is a throttle between zero and one — `RefuelRateFraction`.
68. `ExhaustionFloorFrac` — `Energy.cs:501` — holds the *endurance* floor (12% of capacity), not the exhaustion threshold (2% of tank, `ExhaustionEntryPct`); two different thresholds share the "exhaustion" prefix — `EnduranceFloorFrac`.
69. `Tank` in player text vs `Reserve` in code — the player only ever reads "tank" (`BenchSession.cs:550,652`, HUD), the code never says tank (`ReservePct`, `ReserveLegsPct`, `ReserveRefillFastLegsPct`) except `Energy.TankJ`, and the docs alternate ("reserve tank") — pick "tank" for the player and say it once in the docs.
70. `Fraction`/`Computed`/`Pct`/`Create`/`From`/`FromRaw` factories — `Units.cs` (every type) — five verbs for "make one", and `Computed` vs `Pct` is a check/no-check distinction only the comments explain — two verbs, named for the check.
71. `Computed` — `Units.cs:973,1033,1103,...` — the name says nothing about the one thing that distinguishes it (it skips the domain check) — `FromArithmetic`.
72. `DemandPctFor(ActClass ActType, DemandKind Kind, GroupKind Group)` — `Energy.cs:192` — `ActType` is accepted and never read — delete the parameter.
73. `Energy.DemandPct` field of type `DemandPct`; `Energy.MassKg` field of type `MassKg`; `MuscleGroup.ReservePct` property of type `ReservePct` — `Energy.cs:136,40`, `MuscleGroup.cs:92` — a name that is both a kind and a value; the code even adds the comment "the class's own DemandPct table field shares the quantity type's name" and a private `Pct` alias to work around it (`Energy.cs:122-126`) — suffix the member (`DemandTablePct`).
74. Parameters and locals named exactly like their type — `PlainWords.Soreness(EimdPct EimdPct)` (`PlainWords.cs:49`), `Energy.PandolfW(MassKg MassKg, LoadKg LoadKg, SpeedMps SpeedMps, GradePct GradePct, TerrainFrac? TerrainFrac = null)` (`Energy.cs:709-710`), `BodyState.ReservePctOf(GroupKind Group, ReservePct ValuePct)` vs the reader `SpeedMps SpeedMps = …` (`BenchSession.cs:625`), `EnergyFrac FuelFrac` (`Energy.cs:883`) — the type and the value are indistinguishable at a call site — lowercase the value or suffix the unit only on the type.
75. `Fight` / `Strike` / `Combat` — `Actions.cs:39` (`Fight` record), `Acts.cs:36` (`ActKind.Strike`), `Energy.cs:326-334` (`"strike"`), `ActClass.Combat`, `DemandKind.CombatStrike` — three words for one act family; the player's verb is "fight" and the diary's refusal says "strike" — one word.
76. `PushCart` / `"cart push"` / docs "pulling a 23 kg cart" / `ActClass.Hauling` — `Acts.cs:18`, `Energy.cs:331`, `energy-system-design.md:479`, `Acts.cs:7` — push, pull and haul for one act, and the source cited is about pulling — the doc's own verb.
77. `ActKind.Run` — `Acts.cs:35` — names a running act that has no record, no `Perform` overload, and is mapped to the steep-grade walking row (`Energy.cs:259`) — a name for something you cannot do — mark it as a table row only, or remove it.
78. `PlainWords.Force` — `PlainWords.cs:47`, `BenchSession.cs:434,565` — returns what the body can still lift and refuses; "force" is physics, and this column is next to the felt column — `Capability` or `StrengthLine`.
79. `Formatted(string Text) => Text` — `Compare.cs:82`, `BenchSession.cs:569` — a method whose name promises formatting and does nothing — delete it.
80. `RenderHillWalk` / `RenderMarchDay` / `RenderLoadedClimb` — `harness/Program.cs:445,484,527` — a graphics verb for writing diary prose — `WriteHillWalk`.
81. `DumpNow` — `SessionRecorder.cs:80` — "dump" is jargon, and the on-screen help says "write" (`WalkHud.cs:121`) — `WriteNow`.
82. Two world drivers: `World` (route + activities + events, `World.cs`) and `BenchSession` (intent + clock + its own rows, `BenchSession.cs`) — the design says the bench is to be rebuilt over the world (`dev-plan.md:170-172`), so `BenchSession` is a second world wearing a session's name — `BenchSession` is fine as a name; the duplication is the issue, not the word.
83. `the survivor` / `the character` / `the hiker` / `the player` / `the figure` — `world-design.md:1` and `Activities.cs:4` (survivor), `body-design.md:1` and `harness/Program.cs:37` (character), `FeltProse.cs:41` and `energy-system-design.md:694` (hiker), `Main.cs:119` (player), `PlayerFigure.cs:6` (figure) — five words for one person, and two of them (`_player`, `_figure`) name different things in the same file — one word.
84. `DEV time scale` — `WalkHud.cs:124,147` — insider shorthand and an abbreviation — "time speed (dev)".
85. `the test strip` / `StripSegments` — `Main.cs:77-80`, `TerrainDeco.cs:7`, `RidgeLayer.cs:9` — a paper metaphor for the drawn route — "the walk route".
86. `MetrePx` / `PixelsPerMetre` / `DrawScale` — `Main.cs:29-33` — three names for one drawing scale, and "Metre" vs "Meter" in the same file (`Main.cs:29` vs `Meter.Create`, `:175`) — `PixelsPerMetre` only.
87. `LookAt`-style members `Facing` / `_faceDir` — `PlayerFigure.cs:36`, `Main.cs:100` — the same direction under two names, one of which also carries 0 — one name.
88. `Markers` vs "distance post" — `TerrainDeco.cs:27,48` vs `:29,104,143` — two words for one object — `post`.
89. `_intent` / `_decisionMade` / `walkCommand` — `Main.cs:105,110,190` — one idea (the survivor decided something) in three words in one file — `_intent`.
90. `int flags = 0;` printed under the column `Capped` — `harness/Program.cs:805` — a count named "flags" — `cappedGroupCount`.
91. `MikeSurvival.Godot` window title vs `MikeSurvival — dev walk` panel title — `project.godot:8` vs `WalkHud.cs:81` — one window, two names.
92. `_deco` / `TerrainDeco` — `Main.cs:118`, `TerrainDeco.cs:12` — "deco" is already an art style — `GroundProps`.
93. `WalkAmp` / `WalkPhase` / `WalkPhasePerPx` — `PlayerFigure.cs:43,47`, `Main.cs:50` — radians and amplitude for a leg swing — `WalkSwingAmount`.
94. `[D]`, `[V]`, `[T]`, `[F]` source tags with no legend in `design/` — used at `energy-system-design.md:304,330,644` and in almost every comment in `src/`; the only legend is the header of `Energy.cs:12-15`, which a design-doc reader never opens — spell the tag once in each doc, or use the words.
95. `the instrument tier` — `energy-system-design.md:50-53`, `dev-plan.md:19-22`, `body-design.md` — invented; it means "the code allowed to read and print raw numbers" — "the printing tier" or the plain list of projects.
96. `golden days` / `golden artifacts` — `body-bench-design.md:152`, `dev-plan.md:141` — "golden" is a testing metaphor (golden file) that names nothing here — "the fixed reference days".
97. `world-frozen persistence` — `body-design.md:11`, `Clock.cs:4`, `BodyState.cs:537` — invented; it means "nothing changes while the game is off" — say that.
98. `the contract gate` / "the gate pins both halves" — `energy-system-design.md:48-69`, `ContractGateTests.cs:7` — "gate" here means a test that fails the build; the same word names at least six other things in this repo (see item 99) — "the type-contract test".
99. `gate` for six or more mechanisms — `Body.cs:191-219` (`StrengthGate`, "force gate"), `GlycogenStore.cs:73` and `BenchIntent.cs:61` ("fuel gate"), `MuscleGroup.cs:141` ("exhaustion gate"), `Energy.cs:883` (`FuelFactor` "substrate gate"), `JudgeGateTests.cs:3` ("skip gate"), `JudgeAssertions.cs:33` ("smell-test gate"), `Units.cs:922,1436` ("rate gate"), `ContractGateTests.cs` ("contract gate") — one word, seven mechanisms — name each.
100. `the raw entry` / `a named door on the type` — `energy-system-design.md:38-46`, `Units.cs:38-40` — "door" is a metaphor for a named accessor (`ReservePct.Frac()`, `PowerW.W()`), and "raw entry" for the one sanctioned constructor — "the named accessor" / "the checked factory".
101. `the piece's rule of motion` / "an event inverts this" — `World.cs:89-92,154-158`, `MuscleGroup.cs:156-158` — physics phrasing for "we divide once to find when the threshold is crossed" — say the division.
102. `sticky pacing` / `the sticky hold it arms` — `BodyState.cs:176-178`, `Body.cs:603` — "sticky" as an adjective on pacing — "the cap stays on until you stop".
103. `perturb` command group — `Executor.cs:829-832`, `body-bench-design.md:68` — "perturb its state by hand" is laboratory language for "type in a value" — `set` is already the group's real name.
104. `meta` command group — `Executor.cs:841`, `body-bench-design.md:76` — "meta" is jargon for "about the tool" — `tool`.
105. `ab` command — `Executor.cs:838,688-709`, `CommandParser.cs:371-377` — two letters for "run script A against script B" — `compare-scripts` or `a-b`.
106. Persisted key `Strength{Group}Pct` (a level) beside `Strength{Group}{Fast|Mid|Slow}Pct` (a deficit) — `BodyState.cs:555,563` — one prefix, two opposite meanings: 100 means fresh for the first and zero means fresh for the second — `StrengthLevel{Group}Pct` vs `StrengthDeficit{Group}{Pool}Pct`.
107. Persisted key `ReserveRefillFastLegsPct` typed `ReservePct` — `BodyState.cs:551-554,71-78` — a "refill" pool is a *deficit* stored as a reserve; reading the code suggests the tank holds both a level and a refill of the same kind — give the deficit pools the deficit type.
108. Persisted keys `DayHours` (holds a `TodHours`) / `ElapsedSeconds`, `PendingSeconds` (hold `WorldSeconds`) — `World.cs:55-60` — key names are type names, so a save reader cannot tell a level from a duration — leave as is only if the type names are fixed.
109. Persisted key `intent.speedMps` beside the `pace` command and `Pace` records — `Snapshots.cs:24,58` vs `SimCommand.cs:59`, `Executor.cs:187` — the same quantity under "speed" on disk and "pace" in the interface — one word.
110. Project `src/MikeSurvival.Units` declares `namespace MikeSurvival.Model` — `Units.cs:3` — the folder, the csproj and the assembly say Units; every type's namespace says Model, so `using MikeSurvival.Model` silently brings in a different assembly — put the types in `MikeSurvival.Units`.
111. `PacePresetsMps` — `PacePresets.cs:8` — a container class named after its unit — `PacePresets` (the members can carry the unit).
112. `Hardened` `Locomotion` — `Activities.cs:66` — the activity class is named with a biology word; the player's word is "walking" — `Walking` (or `Travelling`).
113. `Odometer` — `World.cs:32`, `WorldReadout.cs:54`, `world-design.md:104` — a car instrument for "distance walked"; common enough to keep, but note it is a metaphor for a person on foot — `DistanceWalkedMeters` if you want plainness.
114. `Stretch` — `Route.cs:6`, `world-design.md:11` — "a stretch of road" is ordinary English; keep, but it is a metaphor for a route segment.
115. `bonked` in the debug header and `Bonked` in `BodyStatus` — `harness/Program.cs:62`, `Body.cs:145` — the same slang as item 1 in code and on a debug screen — `OutOfFuel`.
116. `Capped` column counts exhausted **or** cap-held groups — `TimelineTable.cs:22`, `BenchSession.cs:351`, `harness/Program.cs:684` — one word for two different states added together — `HeldBack`.

---

## Terms I would keep

- `glycogen`, `GlycogenStorePct` (screen: "glycogen") — the precise, cited term, and it is literally the stored fuel. `WalkHud.cs:156`.
- `VO₂max` / `Vo2maxMlPerKgMin` — keep in code and docs with the citation; it never reaches the player, so its opacity costs nothing.
- `EIMD` in code, comments and the model's own column names — the precise cited term (`energy-system-design.md:79`); only the *screen* label needs the plain gloss (item 2).
- `tau` / `EimdTauHours` / `ReserveRefillFastTauSec` — keep in code with "time constant" spelled once in the doc that defines it; never on screen.
- `W′` and `ReservePct` — keep the physiology in the docs; "reserve"/"tank" is already the plain half.
- `eccentric`, `crossover`, `critical power`, `substrate`, `perfusion threshold`, `non-local fatigue`, `repeated-bout effect` — all defined in place in `energy-system-design.md:71-94` with citations; the table's "Plain definition" column is exactly the right fix. Keep as is.
- `Bontemps`, `Pandolf`, `Minetti`, `Ferguson`, `Sjaogaard`, `Franz & Kram` as function and constant names — a cited formula named for its author is honest; `PandolfW` and `MinettiCost` pass.
- Felt prose words: "legs like lead", "wrecked — everything aches", "a dull ache", "breathing hard", "legs feel fresh and strong", "the legs woke sore — aching with every step" — `FeltProse.cs:145-336`, `MuscleGroup.cs:439-473`. Plain, lived-in, and they pass the test.
- Player log lines that already pass: "walking at 6.5 km/h carrying 20 kg", "asleep until 22:00", "the ground becomes rock at +15%", "reaches the end of the route", "slept", "march day 1 complete — 29.9 km day total", "heaviest one-hand carry 44 kg", "no load", "standing". `Activities.cs:100-201`, `World.cs:325-462`, `DiaryTable.cs:16-44`, `diaries.md`.
- "the 20 kg one-hand can", "Z sleep 8 h · R rest until the legs are at 60%" — `WalkHud.cs:118-119` — number, unit, object, condition. The best strings in the shell.
- Act record names `Stand`, `Walk`, `March`, `HandCarry`, `Ladder`, `Fight`, `Jump` — `Actions.cs:14-43` — each is the plain verb for the act.
- `Stretch`, `Route`, `Idling`, `SleepingUntil`, `RestingUntil`, `PacePresets` — ordinary words doing ordinary jobs.
- `RelativeDemandPct` vs `DemandPct` — `Units.cs:1216,1281` — the distinction ("percent of fresh max" vs "percent of what you have now") is real and the names carry it.
- The unit-in-name rule itself (`ReservePct`, `WorldHours`, `TerrainFrac`, `LoadKg`) — a real engineering need, correctly applied. Two exceptions are named above (`Frac` as the abbreviation, and members shadowing their types).
- Table and file names: `DiaryTable`, `TimelineTable`, `PlainWords`, `Snapshots`, `ScriptFile`, `WorldReadout`, `BenchIntent`; `artifacts/plausibility/diaries.md`, `walk-session-*.md`, `march-day.bench` — plain and descriptive.
- `road`, `rock`, `grass`, `snow`, `camp`, `summit`, `ridge`, `home` as values — real words; `road` only needs to be admitted to the surface table (item 15).

---

## Two words for one thing / one word for two things

Two words (or more) for one thing:

| Thing | Names in use | Evidence |
|---|---|---|
| The person | survivor, character, hiker, player, figure | `world-design.md:1`, `body-design.md:1`, `FeltProse.cs:41`, `Main.cs:119`, `PlayerFigure.cs:6` |
| The pace asked for | `AskedPaceMps`, `TargetSpeedMps`, `intent.speedMps`, "asked", "target" | `Actions.cs:19`, `BenchIntent.cs:36`, `Snapshots.cs:24`, `WalkHud.cs:143` |
| The pace credited | `CreditedPaceMps`, `CreditedSpeedMps`, `CreditedKmh`, `CreditedSpeedKmh`, `SpeedKph`, "billed" | `Body.cs:620`, `World.cs:195`, `BenchSession.cs:237`, `BenchEvents.cs:39`, `WorldReadout.cs:29`, `WalkHud.cs:145` |
| The tank | `ReservePct`, `ReserveLegsPct`, `ReserveRefillFastLegsPct`, "tank", "reserve", "reserve tank" | `Units.cs:1013`, `BodyState.cs:80`, "the legs tank" `Activities.cs:200`, `energy-system-design.md:244` |
| The tank's maximum | "ceiling", `CeilingPct`, "tank ceiling", "the ceiling mapping" | `BenchSession.cs:539`, `BodyState.cs:415`, `harness/Program.cs:678` |
| The sustainable rate | `GroupLineWatts`, `GroupLineWattsNow`, "line", "sustainable line", "limit" | `Energy.cs:101`, `BodyState.cs:451`, `BenchSession.cs:550`, `harness/Program.cs:671` |
| The hour of day | `TodHours`, `DayHours`, `hourOfDay`, `todHours` | `Units.cs:442`, `Clock.cs:21`, `World.cs:23`, `harness/Program.cs:738` |
| Fuel availability | `EnergyFrac`, `FuelFrac`, `FedFrac`, `RefuelScaleFrac`, "fuel availability", "availability" | `Units.cs:1339`, `Energy.cs:883`, `BenchIntent.cs:67`, `BenchSession.cs:535` |
| Percentage points | `PctPoints`, `DosePct`, "points" | `Units.cs:1607`, `Units.cs:951`, `Compare.cs:60` |
| The body part that isn't legs or arms | `Trunk` (code), "the back" (prose) | `MuscleGroup.cs:9`, `FeltProse.cs:23`, `Body.cs:144` |
| The arms as a felt part | `GroupKind.Arms` (code), "the grip" (prose) | `MuscleGroup.cs:8`, `FeltProse.cs:17`, `BodyState.cs:502` |
| The ground | "ground", "surface", "terrain" | `WalkHud.cs:180`, `SessionRecorder.cs:47`, `DiaryTable.cs:16` |
| Fighting | `Fight` (act), `Strike` (demand), `Combat` (class), "fighting", "strike" | `Actions.cs:39`, `Acts.cs:36`, `Acts.cs:5`, `Energy.cs:333` |
| Pushing a cart | `PushCart` (act), "cart push" (player), "pulling a 23 kg cart" (doc), `Hauling` (class) | `Acts.cs:18`, `Energy.cs:331`, `energy-system-design.md:479`, `Acts.cs:7` |
| The km/h unit | `Kph`, `Kmh`, `Kmh()` | `WorldReadout.cs:29`, `BenchSession.cs:237`, `Units.cs:593` |
| One simulation step | "tick", "step", `Substep`, `StepTicks` | `scenarios/march-day.bench:13`, `Executor.cs:821-828`, `World.cs:136`, `SimCommand.cs:99` |
| Doing something | "act", "activity", "intent", "doing" | `Actions.cs:1`, `Activities.cs:3`, `BenchIntent.cs:6`, `TimelineTable.cs:20` |
| The ground decoration object | `Marker`, "post" | `TerrainDeco.cs:27,48` vs `:29,143` |
| The drawing scale | `MetrePx`, `PixelsPerMetre`, `DrawScale` | `Main.cs:29-33` |
| The direction the figure faces | `Facing`, `_faceDir` | `PlayerFigure.cs:36`, `Main.cs:100` |
| The pace preset for slow walking | "shuffle" (`PacePresets`, HUD) and `ShuffleFrac` (the bonk's multiplier) | `PacePresets.cs:11`, `Energy.cs:58` — one word for two unrelated slow-downs |

One word for two different things:

| Word | Meaning A | Meaning B | Evidence |
|---|---|---|---|
| `line` | the sustainable watt ceiling | a 2%/10% tank threshold ("exhaustion line", "release line") | `BodyState.cs:451` vs `World.cs:436,439` |
| `empty` | strength gone ("empty — nothing left in them") | breathlessness ("empty — every breath burns") | `MuscleGroup.cs:459` vs `:445` |
| `can` | the 20 kg water container (`CanKg`, "the can is in hand") | the query verb (`CanQuery`, `can march 6.5`) | `BenchIntent.cs:29` vs `SimCommand.cs:24` |
| `Lead` | the phrase "legs like lead" (`FeltPart.Lead`) | the group that carries an act (`LeadGroupFor`, "the worst component leads") | `FeltProse.cs:8` vs `Energy.cs:293`, `Body.cs:523` |
| `tick` | one simulation step (`Tick`, `tick 1s`) | a small mark drawn on the ground (`_ticks`, `TickColor`) | `harness/Program.cs:63,312` vs `TerrainDeco.cs:34,44` |
| `snap` | one step's result (`Snapshot Snap`) | a saved session (`snap <name>`) | `harness/Program.cs:78` vs `Executor.cs:869` |
| `Load` | kilograms carried (diary column) | watts against a limit (session-log column "Legs load W/line") | `DiaryTable.cs:16` vs `SessionRecorder.cs:49` |
| `Legs` | a felt sentence (day diary column) | a tank percentage (timeline column `Legs%`) | `DiaryTable.cs:16` vs `TimelineTable.cs:21` |
| `camp` | a place (terrain cell) | an activity (timeline `doing` cell) | `harness/Program.cs:504` vs `:812` |
| `gate` | a build-failing test, a force check, a fuel throttle, an exhaustion latch, a skip condition, a judge criterion, a rate multiplier | — | `ContractGateTests.cs:7`, `Body.cs:216`, `BenchIntent.cs:61`, `MuscleGroup.cs:141`, `JudgeGateTests.cs:3`, `Units.cs:1436` |
| `arms` | the muscle group | the verb for a limit switching on ("the pace cap arms") | `MuscleGroup.cs:8` vs `World.cs:437` |
| `floor` | the bonk floor (20% of store) | the exhaustion entry (2% of tank, also called a floor) | `Energy.cs:52` vs `Body.cs:124` |
| `exhaustion` | the 2%/10% tank latch | the 12% endurance floor (`ExhaustionFloorFrac`) | `Energy.cs:54-56` vs `Energy.cs:501` |
| `Strength{Group}Pct` (persisted) | a strength level | a strength deficit | `BodyState.cs:555` vs `:563` |
| `Fraction` | a dimensionless number | marked as a unit (`[Unit]`) | `Units.cs:51-52` |
| `DosePct` / `PctPoints` | both render `pts`, both are percentage points, different declarations, adjacent in one expression | — | `Body.cs:173,498` |
| `Computed` | a factory for an unchecked reading | used where a reader expects a checked one | `Units.cs:973` |
| `PacePresetsMps.Brisk` | the 6.5 km/h march pace ("brisk") | the preset numbered 4 at 1.8 m/s | `PacePresets.cs:13` vs `WalkHud.cs:115` |
| `Expedition` | a simulated training day | an expedition | `harness/Program.cs:35` |
| `road` | printed as a terrain | not a terrain the model knows, and rejected by `terrain road` | `harness/Program.cs:508` vs `Energy.cs:633` and `CommandParser.cs:121` |

---

## The tests/ tree — second pass (all 43 files read)

Names a test reader meets, ranked; player-facing first.

1. `eimd` printed in an event-log line — `Bench.Tests/EventTests.cs:138,141` — a typo — "muscle damage 4%".
2. `the legs' line supports` — `ExportTests.cs:155` — a line on the ground — "the legs can hold".
3. `cross-group penalty armed` — `EventTests.cs:46` — a fine, or a weapon — "your arms and back work at ~62% for 15 min".
4. `the exhaustion flag lifts` / "back past 10%" — `EventTests.cs:66-68` — a flag on a pole — "you've recovered past 10%".
5. `the held pace cap clears` — `EventTests.cs:60` — weather, or a bottle top — "the pace limit is gone".
6. `20% bonk floor` / "the bonk" — `EventTests.cs:89-91`, `EnergyTests.cs:299,301` — a hit on the head — "out of fuel".
7. `tank ceiling 66.8%` — `ExportTests.cs:183` — a ceiling over a tank — "muscles can refill to 66.8% now".
8. `no group exhausted, no pace cap held` — `ExportTests.cs:186` — "group" means people — "nothing is limiting you".
9. `| Legs load W/line |`, `LegsLoad = 505/819` — `ExportTests.cs:14-15`, `TimelineTests.cs:20` — "load" is weight everywhere else — split into "legs effort W" and "legs limit W".
10. `asked 6.5 km/h`, `pace 6.5 km/h (uncapped)` — `ExportTests.cs:179-180` — who asked? — "you wanted" / "no limit".
11. The mechanism sentence "capped — the pace cap holds while the legs refill; it lifts when you stop" is asserted raw at `EventTests.cs`, and the same suite **strips it** for the naive reader at `SmellJudgeUnitTests.cs:25` and `DiaryNarrative.cs:19` — the suite already proves the stripped form is the right one for a person; ship "legs worn out — heavy and slow".
12. `refused for force: strike` — `SmellJudgeUnitTests.cs:25`, `ActTests.cs:260` — force is coercion — "too weak to strike".
13. `A tank reads 0 to 100` (test) vs `ReservePct` (code) — `ParserTests.cs:157` vs `EnergyTests.cs:193` — one word for one thing.
14. `muscle damage accruing` — `EventTests.cs:138` — interest at a bank — "building".
15. `asleep until 06:00 is over` — `WorldTests.cs:253,256` — nonsense as a sentence — "slept until 06:00".
16. `the ground becomes gravel at +8%` — `WorldTests.cs:119` — +8% of what — "uphill 8%".
17. `legs feeling their day` — `FeltTests.cs:310,504` — meaningless — "legs have had a day".
18. `breakfast on` — `FeltTests.cs:452` — switched on? — "breakfast eaten".
19. `OFF` verdict label — `JudgeVerdicts.cs:23` — off-flavour — "NOT REAL".
20. `design allowance` in the judge prompt — `JudgePrompt.cs:39` — insider — "no invented slack".
21. `WorldReadout.StrengthPct` is legs-only — `WorldReadoutTests.cs:53-54` — the name says whole-body — `LegsStrengthPct`.
22. `Water = {3.96, …}` holds kilometres — `MarchDayScriptTests.cs:22` — litres — `WaterRunKm`.
23. `DemandKind.LoadedMarch25Kg`, `FarmersCarry25Kg` — `StrengthTests.cs:33,40` — missing apostrophe, gym jargon — `LoadedMarch25Kilograms`, `FarmersCarry25Kilograms`.
24. Run-together compound locals — `EnergyTests.cs:20,72,74,103` (`Pctgrade`, `Kgload`, `MpsmaxSpeed`, `Wattswalk`, `Wattsrun`), `ScenarioRunner.cs:40,41,46` (`dt`, `inp`, `psi`, `Fn`) — unexpandable — spaced camelCase.
25. Four spellings of one quantity: `Secelapsed` (`EnergyTests.cs:17`), `secElapsed` (`SplitBodyTests.cs:160`), `ElapsedSec` (`ScenarioRunner.cs:5`), `ElapsedSeconds` (`WorldTests.cs:58`).
26. Test-name vocabulary: `anchor` / `pinned` / `golden` / `reference` all name one idea across `EnergyTests.cs:6-8`, `FeltTests.cs:8`, `MarchDayScriptTests.cs:76`, `PaceCapTests.cs:5` — pick one, "recorded figure". `the bank` / "the morning bank" (`FeltTests.cs:16,302,467`) = the phrase list; `Seed` (`:302,481`) = variant pick; `Band` / `Word` (`:34,620-624`) = level / phrase; `voice` / `channel` / `slot` (`:17,54,467`) = component / variant.
27. `Pool` / `Mid` — `StrengthTests.cs:138,157-160` — a swimming pool, and `Mid` clipped — `RecoveryStore.Fast/Middle/Slow`.
28. `StrengthYieldPctPerHour` and `StrengthLossPctPerHour` name the same rate — `StrengthTests.cs:103-105` — "yield" is a crop — one word.
29. `structural creep` — `StrengthTests.cs:381` — metal creeping — "slow structural wear".
30. snake_case test names in the judge suite (`DiariesJudgeTests.cs:10`, `JudgeGateTests.cs:10`) against PascalCase everywhere else — one convention.
31. `Dto` (`JudgeVerdicts.cs:27,37`), `offNotes`, `implausibleElements`, `feelsReal` (`:9,20,31,41`) — stored keys a reader meets — `Reply`, `unrealNotes`.
32. `pilot script` for the curated `march-day.bench` — `MarchDayScriptTests.cs:26` against `:5` "curated" — stale.

33. **The sharpest evidence in the whole review, and it points both ways.** The suite bans five model words from the reader-facing judge prompt — `glycogen`, `tank`, `watts`, `eimd`, `ceiling` (`SmellJudgeUnitTests.cs:72-77`) — and then glosses those exact five words for the other judge (`JudgePrompt.cs:88-96`). Two readers, two vocabularies, one model. The vocabulary question is already decided; it just is not decided consistently.
34. `DiaryNarrative.cs:6-11` is the suite's own list of the text it must remove before a reader sees it: "the heaviest-carry figure, the act inventory, the refusal bookkeeping, and the pace-cap mechanism sentence". That list is an offender list written by the project.
35. Two overlapping ban lists with different words: `FeltTests.cs:382-384` forbids `fuel`, `glycogen`, `tank`; `:554-557` forbids `weak`, `percent`, `reserve`, `glycogen` — one list.
36. `TestValues.Jump` — `ScenarioRunner.cs:27` — an action in a class named for values.
37. Test names missing apostrophes, reading as typos: `TheSurfaceUnderfootIsTheStretchS` (`RouteTests.cs:75`), `TheGroundUnderfootIsTheRouteS` (`WorldReadoutTests.cs:95`), `ARestingEndIsTheBodySOwnState` (`WorldTests.cs:264`), `TheDrainRecordReadsTheLastTicksSupraLine` (`FeltTests.cs:146`), `CarryingLoadsBillsPandolfsLoadTerm` (`ActTests.cs:44`).
38. Test names that announce plainness instead of being plain — the repo's own `AGENTS.md` forbids this shape: `ABadSpeedSpeaksPlainly` (`ParserTests.cs:145`), `BadDurationsAndClocksSpeakPlainly` (`:177`), `TheStateDumpSpeaksThePlainScreen` (`ExportTests.cs:171`).
39. Two names for the same coupling weights: `DrainedGroupPenaltyUsesItsMassScale` (`SplitBodyTests.cs:241`) vs `HandgripScaleFatigueTransfersLittle` (`:265`) — both assert the same 1.0/0.6/0.4.
40. "The doc" under five names — "the design doc" (`StrengthTests.cs:8`), "the design's recorded reference results" (`EnergyTests.cs:8`), "the design's table" (`ActTests.cs:8`), "design/energy-system-design.md" (`SplitBodyTests.cs:10`), "the design points" (`StrengthTests.cs:178`) — and the comment at `StrengthTests.cs:224-231` records that the doc and the model disagree.
41. `JudgePrompt.ClimbArtifact` (`JudgePrompt.cs:116`) is reached only by its own tests (`JudgePromptTests.cs:39,52`) and by no judge call — possibly dead naming.

**Test names a reader meets, worst first** — the tests are the most-read prose in the repo and their names are a naming surface in their own right:

- `TheCompleteReportOfAComplainingFreeBodyIsThePositive` — `FeltTests.cs:248` — a body with no clothes, and "the positive" is nothing — `AFreshBodyReadsAsFreshAndStrong`.
- `TheTankOutShufflesSpeakFeelingNotGauge` — `FeltTests.cs:373` — a fuel gauge — `TheOutOfFuelLinesSoundLikeFeeling`.
- `TheSustainedMaximalProtocolsCostTheDosesTheDocPredicts` — `StrengthTests.cs:133` — medicine, and who is "the Doc" — `HardEffortsCostTheRecordedStrengthLoss`.
- `TheDrainRecordReadsTheLastTicksSupraLine` — `FeltTests.cs:146` — Latin prefix, "record" — `TheDrainFigureIsTheEffortAboveTheLimit`.
- `TheWindKeyIsTheDrainRateNotTheTank` — `FeltTests.cs:175` — wind, and a key in a lock — `BreathlessnessComesFromEffortNotAnEmptyTank`.
- `TheThreePoolsClearOnTheirOwnTaus` — `StrengthTests.cs:355` — swimming pools and a Greek letter — `TheThreeRecoveryStoresEmptyAtTheirOwnRates`.
- `HandgripScaleFatigueTransfersLittle` — `SplitBodyTests.cs:265` — a grip-strength scale; the body models arms, not handgrip — `ArmFatigueBarelyCostsTheLegs`.
- `TheYieldIsSteeplySuperlinear` — `StrengthTests.cs:109` — a crop yield and a maths word — `DoublingTheDemandMoreThanDoublesTheCost`.
- `TheCapIsNotReachedWithTheseMassFractions` — `SplitBodyTests.cs:318` — a hat, and chemistry — `NoLimbCanLoseMoreThanHalfItsUsableReserve`.
- `ExhaustionWithoutALatchLeavesTheCapOff` — `PaceCapTests.cs:71` — a door latch — `BeingTiredWithoutTrippingTheRuleLeavesNoLimitSet`.
- `TheCrossGroupPenaltyArmsWithItsCountdown` — `EventTests.cs:41` — "Arms" reads as body parts in a suite full of arms — `WeakLimbsCostTheOthersForFifteenMinutes`.
- `TheBonkFiresAtTheTwentyPercentFloor` — `EventTests.cs:73` — a hit on the head — `FuelRunsOutAtTwentyPercent`.
- `ADescentAccruesDamageAndSaysSo` — `EventTests.cs:127` — bank interest — `DownhillBuildsMuscleDamageAndTheLogSaysSo`.
- `SetPerturbationsParse` — `ParserTests.cs:88` — physics perturbation theory — `StateChangeCommandsParse`.
- `ThePilotScriptReproducesTheHarnessDaysKeyNumbers` — `MarchDayScriptTests.cs:26` — a trial run, and stale against its own `:5` "curated" — `TheMarchDayScriptMatchesTheHarnessDays`.
- `TheDaysDegradeTheWayTheGoldenDaysDo` — `MarchDayScriptTests.cs:76` — gold bars, and "golden file" jargon — `TheDaysWearDownLikeTheRecordedOnes`.
- `AFailingCarryHourBindsBelowTheAskedPace` / `TheGripLineBindsOnlyWithAWeakGrip` — `CarryCapTests.cs:29,122` — bookbinding — `…IsSlowerThanAsked` / `TheGripLimitOnlyMattersWhenWeak`.
- `WorldFrozenRoundtrip` — `EnergyTests.cs:547` — a frozen world on a round trip — `NoRecoveryWhileLoggedOut`.
- `DecayTau`, `DownhillOnlyAccrual`, `CeilingFormula`, `CriticalPowerDamageModulation` — `EnergyTests.cs:466,449,480,502` — `DamageDecayRate`, `OnlyDownhillBuildsDamage`, `TheMuscleCeiling`, `DamageLowersCriticalPower`.
- snake_case test names are the judge suite's alone (`JudgeClientTests.cs:26,125`, `JudgeGateTests.cs:10,50`) against PascalCase everywhere else — one convention.
- `Smell_prompts_carry_no_model_vocabulary` (`SmellJudgeUnitTests.cs:66`) — "smell" for a code smell and "meters" for gauges — `TheReaderPromptHasNoModelWords`.
- `Diary_artifact_starts_at_the_first_day_heading` (`JudgePromptTests.cs:9`) — "artifact" is a build output and a repo folder — `TheJudgeSeesTheDayLogsOnly`.

Confirmed collisions from the test side: `GroupLineWatts[Legs]` equals `CriticalPowerFreshWatts`, asserted by equality at `SplitBodyTests.cs:40-41` — the "line" problem is not two words for a concept, it is one number under two names. `Load` is kilograms in `ExportTests.cs:17` and watts in `TimelineTests.cs:20`. `Trunk` vs "the back" appears on both sides (`ExportTests.cs:14-15` vs `FeltTests.cs:259,262`). `cap` names three things (pace `PaceCapTests.cs:6`, carry `CarryCapTests.cs:6`, coupling ceiling `SplitBodyTests.cs:318`); `floor` four (`EnergyTests.cs:301`, `ActTests.cs:12`, `EventTests.cs:34`, `FeltTests.cs:96`); the 2%/10% threshold two (`PaceCapTests.cs:9,26,144`, `WorldTests.cs:319,330`). `Drained` and `Exhausted` are synonyms holding different booleans (`EnergyTests.cs:318` vs `:231`). `SpeedKph` vs `Kmh` again (`WorldReadoutTests.cs:48` vs `ParserTests.cs:29`).

Worth keeping, from the test side: `FeltTests.cs:549-558` already forbids the words `percent`, `reserve`, `glycogen` and `tank` inside felt prose — that guard is the right one and should be extended to the event log and the HUD. Author surnames kept (`Pandolf`, `Minetti`, `Blacker`, `Grenier`, `Khassetarash`, `Bontemps`, `Ferguson`) — cited terms are honest. `tau` in test names (`DecayTau`, `TheThreePoolsClearOnTheirOwnTaus`) is the second physiology term that loses a normal reader after the printed `eimd`.

One non-naming defect worth fixing while in there: `EnergyTests.cs:6-13` carries the same doc summary twice and attaches it to `internal static class Scenarios` (`:14`) rather than to `EnergyTests` (`:38`), which has none.

---

## Coverage

Read fully:

- `design/`: all seven files — `body-design.md`, `energy-system-design.md` (753 lines), `world-design.md`, `shell-design.md`, `body-bench-design.md`, `e2e-judge-design.md`, `dev-plan.md`.
- `src/MikeSurvival.Model/`: `Body.cs`, `BodyState.cs`, `MuscleGroup.cs`, `Energy.cs` (888 lines), `World.cs`, `FeltProse.cs`, `Activities.cs`, `Actions.cs`, `Acts.cs`, `Clock.cs`, `GlycogenStore.cs`, `Route.cs`.
- `src/MikeSurvival.Units/Units.cs`: read the header, `Fraction`, `DosePct`, `ReservePct`, `StrengthPct`, `PctPoints` in full; every type, member and factory name enumerated by grep (all 65 `[Unit]` types and ~250 member declarations).
- `src/MikeSurvival.BodyBench/`: `BenchSession.cs`, `BenchEvents.cs`, `BenchIntent.cs`, `SimCommand.cs`, `PlainWords.cs`, `Compare.cs`, `DiaryTable.cs`, `TimelineTable.cs`, `ScriptFile.cs`, `Snapshots.cs` (grep). `Executor.cs` and `CommandParser.cs`: every string literal enumerated by grep, comments and symbols sampled — not read line by line.
- `src/MikeSurvival.WalkSim/`: `WorldReadout.cs`, `PacePresets.cs`.
- `harness/`: `MikeSurvival.Harness/Program.cs` (846 lines, both chunks), `MikeSurvival.BenchCli/Program.cs`, `Repl.cs`, `PlayLoop.cs`.
- `godot/`: `Main.cs`, `WalkHud.cs`, `SessionRecorder.cs`, `PlayerFigure.cs`, `RidgeLayer.cs`, `TerrainDeco.cs`, `main.tscn`, `project.godot`, the csproj.
- `scenarios/march-day.bench`; `MikeSurvival.slnx`; the `MikeSurvival.Units.csproj`; `artifacts/plausibility/diaries.md`.
- `tests/MikeSurvival.Model.Tests`, `tests/MikeSurvival.Bench.Tests`, `tests/MikeSurvival.E2E.Judge.Tests`: all 43 files (16 + 9 + 15 `.cs` plus three csproj) read fully; see the tests section above.

Not reached, or reached only by grep:

- `docs/research/unworked-group-capacity-after-marching.md` and `docs/research/walking-gradient-demand-review.md` — outside the named scope.
- `experimental/eventfield/` (all of it) — outside the named scope; note it has its own parallel vocabulary (`SpeedMps.FromKmh`, a local `gate`, `Meter`, `EventField.Units`), which would collide with the model's if it ever landed.
- `artifacts/` other than `plausibility/diaries.md` (probe scripts `reasons.cs`, `ab-judge.cs`, the JSON flake-probe files, `timeline/march-days.md`) — generated or probe output.
- `secrets/api-keys.env`, `.gitattributes`, `.gitignore`, `bin`/`obj`/`.godot` — no names to judge.
- `Executor.cs` and `CommandParser.cs` were not read line by line (strings and help text were).

No file inside `E:\dev\MikeSurvival` was created, edited or deleted.
