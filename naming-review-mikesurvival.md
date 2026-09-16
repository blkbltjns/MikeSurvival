## FINAL REPORT â€” naming/terminology review of `tests\MikeSurvival.{Model,Bench,E2E.Judge}.Tests`

Read-only. No file created, edited, or deleted. No new reads in this turn; everything below is from the 43 files already read.

---

## A. Ranked worst offenders

### A1. Test names (what a reader meets first) â€” worst first

`term` â€” `path:line` â€” what a normal person would think â€” plainer

1. `TheCompleteReportOfAComplainingFreeBodyIsThePositive` â€” `FeltTests.cs:248` â€” a complaining body with no clothes; "the positive" = what? â€” `AFreshBodyReadsAsFreshAndStrong`
2. `TheTankOutShufflesSpeakFeelingNotGauge` â€” `FeltTests.cs:373` â€” a tank running out; a fuel gauge â€” `TheOutOfFuelLinesSoundLikeFeeling`
3. `TheSustainedMaximalProtocolsCostTheDosesTheDocPredicts` â€” `StrengthTests.cs:133` â€” medicine doses; who is "the Doc"? â€” `HardEffortsCostTheRecordedStrengthLoss`
4. `TheDrainRecordReadsTheLastTicksSupraLine` â€” `FeltTests.cs:146` â€” Latin prefix; missing apostrophe ("Ticks") â€” `TheDrainFigureIsTheEffortAboveTheLimit`
5. `TheWindKeyIsTheDrainRateNotTheTank` â€” `FeltTests.cs:175` â€” wind; a "key" in a lock â€” `BreathlessnessComesFromEffortNotAnEmptyTank`
6. `TheThreePoolsClearOnTheirOwnTaus` â€” `StrengthTests.cs:355` â€” swimming pools; Greek letter â€” `TheThreeRecoveryStoresEmptyAtTheirOwnRates`
7. `TheSustainedMaximalProtocolsâ€¦` / `TheAccrualPremiumRisesWithIntensity` â€” `StrengthTests.cs:133,215` â€” insurance premium â€” "intensity raises the build-up"
8. `HandgripScaleFatigueTransfersLittle` â€” `SplitBodyTests.cs:265` â€” a grip-strength scale; the body is about arms, not handgrip â€” `ArmFatigueBarelyCostsTheLegs`
9. `TheYieldIsSteeplySuperlinear` â€” `StrengthTests.cs:109` â€” a crop yield; "superlinear" maths â€” `DoublingTheDemandMoreThanDoublesTheCost`
10. `SpeedSustainableBracketsTheTargetGroupLine` â€” `EnergyTests.cs:150` â€” brackets on a shelf; "group line" â€” `ThePaceLimitSitsAtTheLegsLimit`
11. `TheCapIsNotReachedWithTheseMassFractions` â€” `SplitBodyTests.cs:318` â€” a hat; "mass fractions" = chemistry â€” `NoLimbCanLoseMoreThanHalfItsUsableReserve`
12. `ExhaustionWithoutALatchLeavesTheCapOff` â€” `PaceCapTests.cs:71` â€” a door latch â€” `BeingTiredWithoutTrippingTheRuleLeavesNoLimitSet`
13. `TheCrossGroupPenaltyArmsWithItsCountdown` â€” `EventTests.cs:41` â€” "Arms" reads as body parts in a suite full of arms â€” `WeakLimbsCostTheOthersForFifteenMinutes`
14. `TheCapClearsOnStoppingAndTheFlagLiftsPastTen` â€” `EventTests.cs:52` â€” weather clearing; a flag on a pole â€” `TheLimitGoneWhenYouStopAndTheTankPastTen`
15. `TheBonkFiresAtTheTwentyPercentFloor` â€” `EventTests.cs:73` â€” a hit on the head; a floor â€” `FuelRunsOutAtTwentyPercent`
16. `ADescentAccruesDamageAndSaysSo` â€” `EventTests.cs:127` â€” bank interest â€” `DownhillBuildsMuscleDamageAndTheLogSaysSo`
17. `SetPerturbationsParse` â€” `ParserTests.cs:88` â€” physics perturbation theory â€” `StateChangeCommandsParse`
18. `EveryDriveVerbParses` â€” `ParserTests.cs:26` â€” "drive" a car? â€” `EveryMovementCommandParses`
19. `ATypoSpeaksPlainlyAndSuggestsCloseCommands` â€” `ParserTests.cs:131` â€” "close" = shut â€” `ATypoGetsAPlainErrorAndASuggestion`
20. `ABadSpeedSpeaksPlainly` / `BadDurationsAndClocksSpeakPlainly` / `TheStateDumpSpeaksThePlainScreen` â€” `ParserTests.cs:145,177`, `ExportTests.cs:171` â€” announcing plainness instead of being plain â€” `â€¦GetsAPlainError` / `â€¦Words`
21. `AnOutOfRangeTankRefusesAndSuggestsTheNearestEnd` â€” `ParserTests.cs:154` â€” "nearest end"? â€” `AnOutOfRangeTankSaysTheRange`
22. `ThePilotScriptReproducesTheHarnessDaysKeyNumbers` â€” `MarchDayScriptTests.cs:26` â€” a trial run; stale, its own summary at `:5` says "curated" â€” `TheMarchDayScriptMatchesTheHarnessDays`
23. `TheDaysDegradeTheWayTheGoldenDaysDo` â€” `MarchDayScriptTests.cs:76` â€” gold bars; "golden file" jargon â€” `TheDaysWearDownLikeTheRecordedOnes`
24. `TheSurfaceUnderfootIsTheStretchS` â€” `RouteTests.cs:75`; `TheGroundUnderfootIsTheRouteS` â€” `WorldReadoutTests.cs:95`; `ARestingEndIsTheBodySOwnState` â€” `WorldTests.cs:264` â€” a stray capital `S` reads as a typo â€” `â€¦IsTheStretchs` â†’ `â€¦ComesFromTheGround` / `â€¦IsTheBodysOwnState`
25. `CarryingLoadsBillsPandolfsLoadTerm` â€” `ActTests.cs:44` â€” a surname; "bills" a bill; missing apostrophe â€” `CarryingLoadAddsPandolfsLoadTerm`
26. `AGaitCycleBillsAFractionOfItsPeak` â€” `ActTests.cs:100` â€” gait/cycle/peak/bills â€” `ARepeatedStepCostsAFractionOfItsPeak`
27. `AFailingCarryHourBindsBelowTheAskedPace` / `TheGripLineBindsOnlyWithAWeakGrip` â€” `CarryCapTests.cs:29,122` â€” bookbinding; "binds" â€” `â€¦IsSlowerThanAsked` / `TheGripLimitOnlyMattersWhenWeak`
28. `AStepWithTheCanCreditsTheSustainablePace` / `PositionMovesAtTheCreditedPaceNotTheAskedOne` â€” `CarryCapTests.cs:76`, `WorldTests.cs:144` â€” "credit" = money â€” `â€¦LandsOnTheSustainablePace` / `â€¦AtWhatTheBodyCouldDo`
29. `AChoiceSandTerrainShowsInTheDelta` â€” `CompareTests.cs:86` â€” "AChoice" is broken English â€” `ChoosingSandShowsInTheDifference`
30. `UnstampedTodIsCircadianNeutral` â€” `EnergyTests.cs:356` â€” "Tod" unexpandable; "unstamped" â€” `AnUnsetClockTimeLeavesTheRhythmFactorAtOne`
31. `SubcpWalkBurnsGlycogenNotReserve` â€” `EnergyTests.cs:399` â€” "Subcp" = sub-critical-power â€” `AnEasyWalkBurnsGlycogenNotReserve`
32. `SprintBottomsTheLegsAndTheCapHolds` â€” `EnergyTests.cs:211` â€” "bottoms" as a verb â€” `SprintingRunsTheLegsDownAndTheLimitHolds`
33. `SprintBurnsGlycogenAtVo2maxCap` â€” `EnergyTests.cs:415` â€” `VO2max` **keep**; `Cap` opaque
34. `DecayTau` / `DownhillOnlyAccrual` / `CeilingFormula` / `CriticalPowerDamageModulation` â€” `EnergyTests.cs:466,449,480,502` â€” tau, accrual, ceiling, modulation â€” `DamageDecayRate` / `OnlyDownhillBuildsDamage` / `TheMuscleCeiling` / `DamageLowersCriticalPower`
35. `PandolfAnchor` / `CurveCrossover` / `RestFloor` / `TerrainSpeedCap` â€” `EnergyTests.cs:56,65,86,96` â€” surname+anchor, maths crossover, floor, cap â€” keep surname, rename the rest
36. `WorldFrozenRoundtrip` â€” `EnergyTests.cs:547` â€” a frozen world on a round trip â€” `NoRecoveryWhileLoggedOut`
37. `SleepDilation` / `OneToOneAwake` â€” `EnergyTests.cs:528,519` â€” time dilation in space â€” `SleepRunsTimeFaster` / `AwakeTimeIsRealTime`
38. `SpeedSustainableSolvesTheLegsShareOfTheEffort` / `CouplingLowersTheCapTheSolverReturns` / `CouplingScalesTheRateThePaceIsSolvedAgainst` â€” `SplitBodyTests.cs:220,470,514` â€” a maths solver; "coupling" = train cars â€” `â€¦IsTheLegsShare` / `â€¦TheLimitItReturns`
39. `DrainedGroupPenaltyUsesItsMassScale` â€” `SplitBodyTests.cs:241` â€” combines "drained"+"penalty"+"mass scale" â€” `ATiredLimbsCostTheOthersInProportionToItsWeight`
40. `TheMarchesDeficitTracksItsPublishedBandAndClears` â€” `StrengthTests.cs:296` â€” finance deficit; "band" â€” `TheMarchStrengthLossMatchesThePaperAndFades`
41. `AMarchIntensityDoseIsMostlyStructural` â€” `StrengthTests.cs:376` â€” medicine + building â€” `AMarchsCostIsMostlyLongLasting`
42. `ThePoolSplitIsTheDerivedFormula` â€” `StrengthTests.cs:249` â€” pool; "derived" â€” `HowTheChargeSplitsBetweenTheStores`
43. `AFieldWorkDayCostsTheGrenierAnchor` â€” `StrengthTests.cs:325` â€” a person's name + anchor â€” keep surname, `â€¦MatchesGrenier`
44. `TheEnduranceClockComparesDemandWithCurrentCapacity` â€” `StrengthTests.cs:198` â€” demand/capacity economics â€” `HowLongYouCanHoldItDependsOnYourStrength`
45. `TheDrainRecordReadsTheLastTicksSupraLine`, `DescribeFeltReadsTheThreeComponentsOffTheGroupsOwnState` (`FeltTests.cs:211`), `TheMorningBankComposesTheWakeStateWithYesterdaysActivity` (`:400`), `TheSeedVariesPerRowSoConsecutiveRowsDrawDifferentPhrasings` (`:300`), `TheCompositionGivesEachComplaintItsWordWithTheWorstLeading` (`:266`) â€” "drain record", missing apostrophes, "bank", "seed", "complaint"/"word" â€” `â€¦OffTheGroupsOwnState` â†’ `â€¦FromTheGroupsOwnState`; `TheMorningPhrasesUseYesterdaysActivity`; `DifferentHoursPickDifferentPhrasings`
46. `AWeakGroupIsReportedAsWeakNotTiredAndNeverAsAGauge` â€” `FeltTests.cs:547` â€” a pressure gauge â€” `â€¦AndNeverAsANumber`
47. `TheCapabilityLineNamesPartsOnlyAtTheirWorstBand` / `TheBodyPartLinesNameTheirParts` â€” `FeltTests.cs:562`, `ActTests.cs:220` â€” "capability line" vs "body-part line" vs `CapabilityReport` â€” one name
48. `TheExhaustionEventLandsExactlyOnTheTankLine` / `TheFuelStoreEventLandsExactlyOnTheBonkFloor` â€” `WorldTests.cs:319,285` â€” "tank line", "bonk floor" â€” `â€¦RightWhenTheLegsRunOut` / `â€¦RightWhenFuelRunsOut`
49. `HourlyRowsTileTheDayWithoutOverlapOrGap` â€” `DiaryLedgerTests.cs:127` â€” "tile" â€” `HourlyRowsCoverTheDayWithoutOverlap`
50. `ForkIsolationMarchingInOneSessionLeavesTheOtherFrozen` â€” `SnapshotTests.cs:94` â€” a cutlery fork; long â€” `TheCopyStaysFrozenWhileTheOriginalRunsOn`
51. `Judge_call_posts_openai_chat_completions_shape`, `Mid_read_stream_failure_retries_once_then_succeeds`, `Key_field_missing_when_the_file_holds_no_entries`, `FromKeysText_builds_the_fixed_endpoint_and_model` â€” `JudgeClientTests.cs:26,125`, `JudgeGateTests.cs:10,50` â€” snake_case is the only suite doing this; "shape", "Mid" clipped, "FromKeysText" jammed â€” match the PascalCase used everywhere else (`EnergyTests.cs:41`)
52. `Smell_prompts_carry_no_model_vocabulary` / `Smell_call_uses_the_smell_prompt_and_schema` / `Strip_removes_meters_and_keeps_the_story` â€” `SmellJudgeUnitTests.cs:66,109,31` â€” "smell" = code smell / off-flavour; "meters" = gauges; "strip" â€” `TheReaderPromptHasNoModelWords` / `TheNarrativeKeepsTheStoryAndDropsTheNumbers`
53. `Diary_artifact_starts_at_the_first_day_heading` / `Climb_artifact_starts_at_the_table_header` â€” `JudgePromptTests.cs:9,39` â€” "artifact" = a build output (and a repo folder) â€” `TheJudgeSeesTheDayLogsOnly`
54. `Clean_array_parses_into_verdicts` / `Prose_wrapped_fenced_json_parses` / `Unclosed_json_is_a_plain_error` â€” `VerdictParsingTests.cs:37,53,89` â€” "fenced" (markdown), "clean array" â€” `JsonInProseParses` etc.
55. `No_fields_missing_when_the_key_is_set` / `Usable_key_passes_the_gate` / `Blank_key_counts_as_missing` â€” `JudgeGateTests.cs:18,78,26` â€” "key" = a key on a door? â€” `â€¦WhenTheApiKeyIsSet`

### A2. Player-facing strings the tests pin (assertion literals)

1. `eimd` printed to the player â€” `EventTests.cs:138,141` (line: `muscle damage accruing â€” eimd 4.0%`) â€” a typo â€” print `muscle damage 4%`
2. `the legs' line supports` â€” `ExportTests.cs:155` â€” a line on the ground â€” `the legs can hold`
3. `cross-group penalty armed`, `15 min` â€” `EventTests.cs:45,47` â€” a fine; a weapon â€” `your arms and back work at ~62% for 15 min`
4. `the held pace cap clears` â€” `EventTests.cs:60` â€” a cap; weather â€” `the pace limit is gone`
5. `the exhaustion flag lifts`, `back past 10%` â€” `EventTests.cs:66,68` â€” a flag on a pole â€” `you've recovered past 10%`
6. `out of fuel` â€” `EventTests.cs:89` â€” **keep** â€” the same line also carries `20% bonk floor` (`:91`), which is runner slang + a floor
7. `tank ceiling 66.8%` â€” `ExportTests.cs:183` â€” a ceiling over a tank â€” `muscles can refill to 66.8% now`
8. `no group exhausted, no pace cap held` â€” `ExportTests.cs:186` â€” "group" = people â€” `nothing is limiting you`
9. `asked 6.5 km/h`, `pace 6.5 km/h (uncapped)` â€” `ExportTests.cs:179-180` â€” who asked? â€” `you wanted 6.5 km/h` / `no limit`
10. `| Legs load W/line |`, `505/819` â€” `ExportTests.cs:14-15`, `TimelineTests.cs:20` â€” "load" = the kg carried elsewhere in the same file â€” split into `legs effort W` / `legs limit W`
11. `capped â€” the pace cap holds while the legs refill; it lifts when you stop` â€” `SmellJudgeUnitTests.cs:25` â€” a mechanism sentence â€” ship the stripped form the same suite asserts (`legs worn out â€” heavy and slow`, `DiaryNarrative.cs:22`)
12. `refused for force: strike` â€” `SmellJudgeUnitTests.cs:25`, `ActTests.cs:282` â€” force = coercion â€” `too weak to strike`
13. `muscle damage accruing` â€” `EventTests.cs:138` â€” interest at a bank â€” `building`
14. `asleep until 06:00 is over` â€” `WorldTests.cs:253,256` â€” nonsense â€” `slept until 06:00`
15. `the ground becomes gravel at +8%` â€” `WorldTests.cs:119` â€” +8% of what? â€” `uphill 8%`
16. `A tank reads 0 to 100. 120 is above full â€” nothing changed; did you mean 100?` â€” `ParserTests.cs:156-159` â€” good shape; "tank" collides with `reserve` â€” keep the shape, pick one word
17. `"abc" isn't a speed. A speed is a number in km/h, like "walk 6.5".` / `A clock time runs 00:00 to 23:59.` / `No terrain called "swamp"` + the list / `The tick is 1s or 1min` / `isn't a duration` / `isn't a clock time` â€” `ParserTests.cs:148-199` â€” **keep**
18. `Time only moves forward here. To go back, load a snapshot: "load <name>".` â€” `ParserTests.cs:170-173` â€” good, but the command that makes one is `snap` (`:112`) â€” unify `save`/`load`
19. `I don't know "walkk"â€¦ Close commands: walk. Type "help" for the full list.` â€” `ParserTests.cs:134-137` â€” "close" = shut â€” `Did you mean: walk?`
20. `no jump` â€” `EventTests.cs:116` â€” no reason â€” `you can't jump â€” legs are spent`
21. `pack down`, `carry off`, `pack on first` â€” `ExecutorParityTests.cs:137,143,153` â€” `pack down` genuinely ambiguous â€” `take the pack off first`
22. `isn't a name`, `different ticks` â€” `ExportTests.cs:142`, `CompareTests.cs:82` â€” terse â€” name the problem
23. `heaviest one-hand carry 44 kg`, `walked so far 13.0 km`, `march day 1 complete â€” 29.9 km day total (25.9 km marching)`, `begins: standing, holding 20 kg`, `reaches the end of the route`, `standing` â€” `ExportTests.cs:188,181`, `SmellJudgeUnitTests.cs:26`, `WorldTests.cs:217,196,104` â€” **keep**
24. `3 marches in, and the legs woke empty` â€” `FeltTests.cs:421` â€” numeral in prose â€” `three marches in`
25. `legs feeling their day` â€” `FeltTests.cs:310,504` â€” meaningless â€” `legs have had a day`
26. `breakfast on` â€” `FeltTests.cs:452` â€” switched on? â€” `breakfast eaten`
27. `the breath running hard` â€” `FeltTests.cs:316` â€” drifts from the band word `breathing hard` (`:37`) â€” use one
28. `one march in, and the legs woke heavy`, `the legs drag like lead`, `wrecked â€” everything aches`, `sore â€” aching with every step`, `a dull ache`, `run down to nothing â€” shuffling`, `the legs have gone hollow â€” shuffling`, `finished â€” the legs empty, shuffling on will alone`, `woke fresh and fed` â€” `FeltTests.cs:405-455,386-394,444` â€” **keep**
29. `| 22:00â€“06:00 | slept |`, `| 06:00â€“10:00 |`, `marching`, `camp`, `asleep`, `carrying`, `**March day`, `**Night after` â€” `ExportTests.cs:113,52`, `TimelineTests.cs:73,77,79,134,84,86` â€” **keep**
30. `breakfast 800 kcal at 06:00`, `â€”` â€” `DiaryTableTests.cs:15-19` â€” **keep**
31. `every reported act available`, `20 kg one-hand carry`, `yes â€¦ the tank holds`, `6.5 km/h`, `no, the pace caps` â€” `ActTests.cs:283,275`, `ExportTests.cs:160-161,154-156` â€” keep the first two; `the tank holds` / `the pace caps` need the one-word fix
32. `legs`, `arms`, `trunk` as judge-visible column names â€” `JudgePrompt.cs:92` â€” trunk = car boot â€” `back`
33. `there is no design allowance`, `under "Legs"`, `an hour is an hour` â€” `JudgePrompt.cs:39,35,36` â€” insider phrase in reader-facing text â€” `no invented slack`
34. `OFF` as a verdict label â€” `JudgeVerdicts.cs:23` â€” off-flavour â€” `NOT REAL`

### A3. Comment summaries, and tests that document a term in their own words

The suite documents its own vocabulary extensively â€” these are the passages that define the terms and therefore are the best evidence for what the words are supposed to mean:

1. `FeltTests.cs:6-20` â€” defines the whole felt system in its own words: "The three-component felt vocabulary", "the wind off the group's supra-line drain rate, the muscle off its strength, the sore off the legs' descent damage", "each a pinned mapping to the words that sound like feeling, not a gauge", "the wind keys on the draw above the group's own line", "the bank holds within-band variants", "the special voices â€” the morning rows, the tank-out shuffles, the wrecked composite". Eight coined terms in fourteen lines, and four of them (wind, bank, voices, tank-out) are the weakest names in the repo.
2. `FeltTests.cs:28` â€” "The supra-line drain rate's bands, a phrasing calibration [D]" â€” `[D]` is an unexplained tag; an outsider cannot expand it.
3. `FeltTests.cs:87` â€” "the bands read [floor, next floor)" â€” maths interval notation in a prose comment.
4. `PaceCapTests.cs:6-9` â€” "The exhaustion gate's pace cap. Once the gate latches a group during movement, the cap it holds stays armed past the 10% recovery until the body next stops" â€” gate + latch + armed + holds + recovery: five metaphors for one threshold.
5. `SplitBodyTests.cs:6-16` â€” "The split body â€¦ Reference numbers used throughout, from design/energy-system-design.md â€¦ Watt allocation is taken at face value as the design gives it. That the fractions sum to 100% for every class is a test, not an assumption." â€” note `design/energy-system-design.md`; verify it still exists (workspace `AGENTS.md` names `design/dev-plan.md` as the design document).
6. `StrengthTests.cs:6-21` â€” "Strength: the force a group can currently produce, as a percent of fresh max. Every anchor here is one the design doc records â€¦ The doc's anchors: a march at demand 20 costs about 7.7 points an hour â€¦ the 30/60/120-s sustained-maximal protocols leave one-hour low-frequency deficits of 10/20/~60".
7. `EventTests.cs:5-8` â€” documents the six log events in its own words: "the 2% latch fires once, the 10% release fires, the cap clears on stopping, the bonk fires at the 20% floor, the cross-group penalty arms, and a jump refuses with its reason". This is the clearest statement anywhere of what the player's log says â€” and five of its six verbs are jargon.
8. `DiaryNarrative.cs:6-11` â€” "The survivor's felt-experience rendering â€¦ Carried-away: the heaviest-carry figure, the act inventory, the refusal bookkeeping, and the pace-cap mechanism sentence" â€” the suite's own list of text it must remove before a reader sees it.
9. `SmellJudgeUnitTests.cs:72-77` â€” asserts the reader-facing prompt must not contain `glycogen`, `tank`, `watts`, `eimd`, `ceiling`. The suite itself declares those five words unfit for a reader; `JudgePrompt.cs:88-96` then hands exactly those words to the other judge with a gloss ("`eimd` is accumulated muscle damage, percent; `ceiling` is the most work the legs can hold right now; `bonked` is true when the fuel store has hit its floor"). Strongest single collision in the repo (see C1).
10. `FeltTests.cs:382-384` forbids `fuel`, `glycogen`, `tank` in the felt line; `:554-557` forbids `weak`, `percent`, `reserve`, `glycogen` â€” two overlapping ban lists with different words.
11. `WorldTests.cs:9-17` â€” "the route underfoot, the step the body is billed in, the events that land between steps, and the reads that never advance anything" â€” good plain prose; "billed" is the one weak word.
12. `ContractGateTests.cs:7-14` â€” "The contract gate: no public or internal member â€¦ declares a bare System.Double â€¦ the quantity types' parse factories and internal FromRaw" â€” gate/bare/raw/quantity/factories all in eight lines.
13. `EnergyTests.cs:6-13` â€” **defect**: the summary is pasted twice and describes "the energy system" while sitting on `internal static class Scenarios` (`:14`); the `EnergyTests` class at `:38` has no summary at all.
14. `DiaryLedgerTests.cs:6-10` â€” "The rendered diary is the artefact the plausibility panel reads, so its ledger has to hold together on its own" â€” artefact + panel + ledger.
15. `ScenarioRunner.cs:8-10` â€” "Test-values constructors: the raw literals the scenarios name, wrapped at the model's own factories" â€” "raw literals", "factories": fine for a reader of code, but `TestValues.Kg`/`.Mps`/`.StepHours` are abbreviations, and `TestValues.Jump` (`:27`) is an action in a class named for values.
16. `BenchTestBase.cs:5-7` â€” "Shared plumbing for the bench tests" â€” plumbing.

### A4. Code symbols (condensed; full set in the prior report)

`SupraLineDrainWattsOf` (`FeltTests.cs:162`) Â· `WindBands`/`FeltAnswer.Wind` (`:33,188`) Â· `Tod`/`TodHours` (`EnergyTests.cs:51`) Â· `DayHours` holding a time of day (`WorldTests.cs:257`) Â· `latched`/`PaceCapHeldOf` (`PaceCapTests.cs:30`) Â· `CouplingPenaltyFrac` (`SplitBodyTests.cs:246`) Â· `DosePct` (`StrengthTests.cs:152`) Â· `StrengthPool.Mid` (`:157`) Â· `StrengthYieldPctPerHour` vs `StrengthLossPctPerHour` (`:103-105`) Â· `anchor`/`pinned`/`golden` (five files) Â· `Band`/`Word`/`seed`/`bank`/`voice`/`channel`/`slot` (`FeltTests.cs:16,189,302,467`) Â· `line`/`floor`/`cap`/`gate` each with 4/4/3/2 meanings Â· `Pct`/`Frac`/`Fraction`/`Percent`/`PctPoints` Â· `Mps`,`Kg`,`W`,`J`,`Sec`,`Min`,`dt`,`inp`,`psi`,`Fn` Â· `Pctgrade`,`Kgload`,`MpsmaxSpeed`,`Wattswalk` Â· `Secelapsed`/`secElapsed`/`ElapsedSec`/`ElapsedSeconds` Â· `SpeedKph` vs `Kmh` Â· `CpChoLossFrac`,`EccRateFrac`,`LadderMets`,`ChoKcalPerG`,`PiecewiseLinear` Â· `ActClass`/`ActKind`/`DemandKind` + `DemandPctFor`/`DemandOf`/`BilledDemandPct` Â· `Drained` vs `Exhausted` Â· `StrengthPct` (legs-only) Â· `Load` mass vs watts Â· `Snapshot` vs `Snapshots` vs `snap`.

---

## B. Terms to keep

- **The felt vocabulary**: `strong`, `heavy`, `legs like lead`, `a dull ache`, `sore â€” aching with every step`, `wrecked â€” everything aches`, `breathing hard`, `gasping`, `empty`, plus the morning and shuffle lines and `heaviest one-hand carry â€¦ kg`. `FeltTests.cs:549-558` and `:382-384` are right to forbid numbers and model words here.
- **The bench's plain-word error family** (`ParserTests.cs:134-199`): the tool that says "isn't a speed. A speed is a number in km/h" is the best-named surface in the repo.
- **The reader-facing strings that are already plain**: `out of fuel`, `walked so far`, `reaches the end of the route`, `begins: standing, holding 20 kg`, `no group exhaustedâ€¦` no â€” keep `none` framing only after renaming; `slept`, `marching`, `camp`, `asleep`, `carrying`, surface names, `note water stop at the spring`, `| 22:00â€“06:00 | slept |`, `breakfast 800 kcal at 06:00`, `â€”`.
- **Provider/wire vocabulary that must not be renamed**: `temperature`, `max_tokens`, `finish_reason`, `completion_tokens`, `reasoning_tokens`, `allow_fallbacks`, `choices`, `messages`, `OPENROUTER_API_KEY`, `secrets/api-keys.env`, `MaxTokens`, `TimeoutMs`, `ReasoningEffort`.
- **Precise physiology, kept because it is the honest term**: `glycogen`, `VO2max`, `critical power`, `EIMD`/`EimdPct` as a field, `tau` as a time constant, `MET`, `Pandolf`, `Minetti`, `Blacker`, `Grenier`, `Khassetarash`, `Bontemps`, `Ferguson`. Report the two that lose a normal reader: `eimd` *printed* (`EventTests.cs:139-141`) and `tau` *in a test name* (`DecayTau`, `EnergyTests.cs:466`; `TheThreePoolsClearOnTheirOwnTaus`, `StrengthTests.cs:355`).
- **Unit-in-name family** (`ReservePct`, `WorldHours`, `TerrainFrac`, `TankJ`, `DosePct`, `WorldMinutes`, `MachKm`): deliberate, still opaque to a lay reader, not wrong.
- **Test-scaffolding names** a player never meets: `_tempDir`, `BuildLock`, `TryDelete`, `TryKill`, `Snippet`, `Normalize`, `RepoRoot`, `KeysFilePath`, `StubReply`, `CannedDayLogs`.

---

## C. Two words for one thing / one word for two things (evidence both sides)

1. **One reserve, five words.** `ParserTests.cs:157` "A tank reads 0 to 100" and `:92` `set tanks 30` vs `EnergyTests.cs:193` `ReserveLegsPct` / `:565` `ReserveRefillFastLegsPct` vs `JudgePrompt.cs:92` "remaining capacity, percent of its own full tank" vs `WorldTests.cs:319` "the tank line" vs `ContractGateTests.cs:129` `TheGroupsAndTheFuelStoreAreNotPublic`. The suite forbids the word `tank` in prose (`FeltTests.cs:384`) and bans `glycogen`/`tank` from the reader prompt (`SmellJudgeUnitTests.cs:74`), then prints `tank` to the bench player.
2. **The five model words, banned and glossed in the same repo.** Forbidden: `SmellJudgeUnitTests.cs:72-77` (`glycogen`, `tank`, `watts`, `eimd`, `ceiling`). Glossed: `JudgePrompt.cs:88-96`. Two readers, two vocabularies, one model.
3. **Arms/Trunk vs grip/back.** `ExportTests.cs:14-15` `| Arms% | Arms load W/line | â€¦ | Trunk% |` vs `FeltTests.cs:259,262` `"the grip feels fresh and strong"`, `"the back feels fresh and strong"`, `FeltPart.Grip`, `FeltPart.Back`.
4. **Five names for legs/arms/trunk.** `GroupKind` (`EnergyTests.cs:154`), `MuscleGroup` (`FeltTests.cs:33`), `AllGroups` (`SplitBodyTests.cs:326`), `FeltPart` (`FeltTests.cs:259`), `FeltPart`/"body-part lines" (`ActTests.cs:221`).
5. **`CriticalPowerFreshWatts` == `GroupLineWatts[Legs]`, proven by the assertion.** `SplitBodyTests.cs:40-41`. The same test body also says "critical power" and "the line" for it (`EnergyTests.cs:173-187`).
6. **Speed unit, two spellings.** `WorldReadoutTests.cs:48` `readout.SpeedKph` vs `ParserTests.cs:29` `((SimCommand.Walk)Parsed("walk 6.5")).Kmh`; the bench's own help prints `<kmh>` while its error prints `km/h` (`ParserTests.cs:149`).
7. **Terrain vs Surface.** `ExportTests.cs:17` `| Terrain |` and `ParserTests.cs:38` `terrain sand` vs `ActTests.cs:19` `Surface = "grass"`, `WorldTests.cs:177` `world.SurfaceName`, `EnergyTests.cs:103` `Energy.Surfaces["forest"]`, `DiaryLedgerTests.cs:19` `record Row(â€¦ string Surface â€¦)`.
8. **Snapshot vs Snapshots vs snap.** `ScenarioRunner.cs:5` `Snapshot Snap` (a step's result) vs `SnapshotTests.cs:33` `Snapshots.Capture` (a saved session) vs `ParserTests.cs:112` `snap before-lunch` vs `ParserTests.cs:172` "load a snapshot".
9. **Drained vs Exhausted.** `EnergyTests.cs:318` `Assert.False(s.Snap.Drained)` vs `:231` `if (s.Snap.Exhausted)`; `Exhausted` = any limb (`EnergyTests.cs:250`) vs `ExhaustedLegs` (`SplitBodyTests.cs:214`).
10. **Load = mass AND watts.** `ExportTests.cs:17` `| Load |` (`16 kg`) vs `TimelineTests.cs:20` `string LegsLoad` holding `505/819`, with `TimelineTests.cs:24` `LegsOverLine`.
11. **Yield vs Loss for one rate.** `StrengthTests.cs:103-105`; the comment at `:98-101` reconciles "7.68 in the slow yield" with "8.45 once the 1.1 accrual premium is applied".
12. **Dose vs Loss vs Deficit.** `StrengthTests.cs:152` `ApplyStrengthLoss(DosePctâ€¦)`, `:233` `ApplyStrengthDose(DosePctâ€¦)`, `:103,113` `deficit`.
13. **Three key types, three lookups, one question ("how hard is this act").** `ActKind`/`ActClass`/`DemandKind` (`ActTests.cs:20`, `StrengthTests.cs:29`, `SplitBodyTests.cs:53`); `DemandPctFor`/`DemandOf`/`BilledDemandPct` (`StrengthTests.cs:29`, `ActTests.cs:21`, `ActTests.cs:109`).
14. **`gate`.** `PaceCapTests.cs:6` "The exhaustion gate's pace cap" vs `ContractGateTests.cs:7,133,182` the type-contract gate.
15. **`cap` (3).** `PaceCapTests.cs:6` speed; `CarryCapTests.cs:6` carried mass; `SplitBodyTests.cs:318` coupling penalty maximum.
16. **`line` (4).** `SplitBodyTests.cs:41` sustainable watts; `WorldTests.cs:338` "against a line of {ExhaustionEntryPct}"; `WorldTests.cs:358` the 60-second step grid; `TimelineTests.cs:24` the diary column.
17. **`floor` (4).** `EnergyTests.cs:301` bonk floor; `ActTests.cs:12` "the 12% floor"; `EventTests.cs:34` "crossed the 2% floor"; `FeltTests.cs:96` "floor-0 band".
18. **The 2%/10% pair under five names.** `PaceCapTests.cs:9,26,144` ("the 2% latch", "the 10% release", "the release point") + `WorldTests.cs:319,330` ("the tank line", "exhaustion line") + `EventTests.cs:34,68` ("crossed the 2% floor", "back past 10%").
19. **Capacity in joules vs percent.** `SplitBodyTests.cs:29-31` `Energy.TankJ[GroupKind.Legs]` vs `:103` `ReserveLegsPct`.
20. **Pct vs Frac vs Fraction for the same 0-100/0-1 split.** `ParserTests.cs:35` `.Pct` vs `EnergyTests.cs:89` `TerrainFrac.Frac(1.0)` vs `EnergyTests.cs:584` `((Fraction)saved["GlycogenStorePct"]).Value`.
21. **`Report` (3).** `ParserTests.cs:114` command result; `ActTests.cs:250` `CapabilityReport()`; `JudgeAssertions.cs:73` `FailureReport`.
22. **One prose line, four names.** `FeltProse.Line` (`FeltTests.cs:255`), `FeltLineOf` (`:503`), `GetStatus().LegsFelt` (`:606`), `CapabilityReport()` (`:568`), plus "the capability line" (`:562`).
23. **The shell, five names.** `harness` (`MarchDayScriptTests.cs:6`), `bench` (`BenchTestBase.cs:8`), `dev walk` (`WorldReadoutTests.cs:9`), `walk playground` (`ExecutorParityTests.cs:88`), `simulator's harness` (`JudgePrompt.cs:30`).
24. **The judge, four names.** `panel` (`DiaryLedgerTests.cs:6`), `judge` (`DiariesJudgeTests.cs:4`), `verdict`/`ruling` (`JudgeVerdicts.cs:9`, `JudgeAssertions.cs:74`).
25. **Two verdict schemas for one outcome.** `JudgeVerdicts.cs:9` `plausible`/`implausibleElements`/`notes` vs `:20` `feelsReal`/`offNotes`; failure text "Judge ruled implausible" (`JudgeAssertions.cs:74`) vs "Smell judge ruled the days not real" (`:59`).
26. **The judge input, three names.** `artifact` (`JudgePromptTests.cs:9`), "the diaries file" (`:9` area), "day logs" (`JudgePrompt.cs:99`), "the rendered diary" (`DiaryLedgerTests.cs:179`), "the artefact the panel reads" (`:6`).
27. **The carried mass, six words.** `LoadKg`, `HandCarryKg` (`CarryCapTests.cs:59-63`), `PackKg`, `CarryKgAfterWater` (`PaceCapTests.cs:101`), the `Load` diary column (`ExportTests.cs:17`), `Carrying` (`WorldReadoutTests.cs:90`), command `pack`/`carry`.
28. **Two names for the same coupling weight.** `SplitBodyTests.cs:241` `DrainedGroupPenaltyUsesItsMassScale` ("mass scale") vs `:265` `HandgripScaleFatigueTransfersLittle` ("handgrip scale") â€” both assert the same 1.0/0.6/0.4 weights.
29. **`bare` vs `raw`.** `ContractGateTests.cs:8` "bare System.Double" vs `:106` `NoUnitTypeExposesItsRawValue`, `:17` "raw-coefficient", `:10` "FromRaw".
30. **`unit` vs `quantity` for the same structs.** `ContractGateTests.cs:82` `isUnit` vs `:173` "unit quantities are readonly structs".
31. **`surface` two meanings.** `ContractGateTests.cs:17` API surface vs `ActTests.cs:19` ground surface.
32. **Elapsed time, four names / three units.** `ScenarioRunner.cs:5` `ElapsedSec`, `WorldTests.cs:58` `ElapsedSeconds`, `SnapshotTests.cs:45` `ElapsedHours`, `ExportTests.cs:83` `Clock.DayHours`; `EnergyTests.cs:17` spells it `Secelapsed`, `SplitBodyTests.cs:160` spells it `secElapsed`.
33. **Minutes abbreviation.** `SplitBodyTests.cs:366` `WorldMinutes.FromRaw` vs `:367` `CouplingTimerMinOf` vs `PaceCapTests.cs:98` `MinTankPctAfterLatch`.
34. **"the doc" three ways.** "the design doc" (`StrengthTests.cs:8`), "the design's recorded reference results" (`EnergyTests.cs:8`), "the design's table" (`ActTests.cs:8`), "the doc's anchors" (`StrengthTests.cs:11`), "design/energy-system-design.md" (`SplitBodyTests.cs:10`), "the design points" (`StrengthTests.cs:178`) â€” and the comment at `StrengthTests.cs:224-231` records that the doc and the model disagree.
35. **Same idea, two log-event verbs.** "billed" (`ActTests.cs:12`, `WorldTests.cs:14`, `GradeDemandTests.cs:31`) vs "charged" (`GradeDemandTests.cs:39`, `StrengthTests.cs:86`) vs "costs" (`StrengthTests.cs:12`).
36. **Stale in-name/data mismatch.** `MarchDayScriptTests.cs:22` `Water = { 3.96, 2.99, 3.51 }` holds kilometres; `:26` "Pilot" vs `:5` "curated" (and the file is `scenarios/march-day.bench`).
37. **Comment/owner mismatch (defect).** `EnergyTests.cs:6-13` â€” duplicated summary text attached to `Scenarios`, not `EnergyTests`.
38. **`Sore` vs `EIMD` vs "muscle damage".** `FeltTests.cs:74-85` `SoreBands`/`SoreBandOf` vs `EventTests.cs:138` "muscle damage accruing" vs `EnergyTests.cs:581` stored key `EimdPct` vs `ExportTests.cs:13` header `EIMD%`.

---

## D. Coverage

- **Read fully â€” all 43 files (nothing partial, nothing skimmed).**
  - `tests\MikeSurvival.Model.Tests` (16 `.cs` + csproj): `ActTests.cs`, `CarryCapTests.cs`, `ContractGateTests.cs`, `DiaryLedgerTests.cs`, `EnergyTests.cs`, `FeltTests.cs`, `GradeDemandTests.cs`, `PaceCapTests.cs`, `RouteTests.cs`, `ScenarioRunner.cs`, `ScenarioRunnerTests.cs`, `SplitBodyTests.cs`, `StrengthTests.cs`, `TimelineTests.cs`, `WorldReadoutTests.cs`, `WorldTests.cs`, `MikeSurvival.Model.Tests.csproj`.
  - `tests\MikeSurvival.Bench.Tests` (9 `.cs` + csproj): `BenchTestBase.cs`, `CompareTests.cs`, `DiaryTableTests.cs`, `EventTests.cs`, `ExecutorParityTests.cs`, `ExportTests.cs`, `MarchDayScriptTests.cs`, `ParserTests.cs`, `SnapshotTests.cs`, `MikeSurvival.Bench.Tests.csproj`.
  - `tests\MikeSurvival.E2E.Judge.Tests` (15 `.cs` + csproj): `DiariesJudgeTests.cs`, `DiaryNarrative.cs`, `HarnessRun.cs`, `JudgeAssertions.cs`, `JudgeClient.cs`, `JudgeClientTests.cs`, `JudgeConfig.cs`, `JudgeGateTests.cs`, `JudgePrompt.cs`, `JudgePromptTests.cs`, `JudgeVerdicts.cs`, `LlmJudgeFactAttribute.cs`, `SmellJudgeTests.cs`, `SmellJudgeUnitTests.cs`, `VerdictParsingTests.cs`, `MikeSurvival.E2E.Judge.Tests.csproj`.
- **Grepped only, not reviewed**: the `glob` enumeration of `tests/**/*.cs` (file discovery only), plus three read-only cross-checks in `src/` â€” `MikeSurvival.Model\Energy.cs`, `MikeSurvival.Units\Units.cs`, `MikeSurvival.Model\{Body,BodyState,Clock}.cs`, `MikeSurvival.BodyBench\*`, `MikeSurvival.WalkSim\WorldReadout.cs` â€” to confirm model-side spellings (`UsedW` vs `EffortW`, `SpeedKph` vs `Kmh`, `Surface` vs `Terrain`, `DayHours` typed as `TodHours`, and the bench's player-facing log strings). Those source files are outside the review scope and were not reviewed.
- **Not reached**: `bin`, `obj`, `TestResults` under all three projects (excluded by instruction); no other test project exists under `tests\`.
- **Not verified (no reads allowed this turn)**: whether `design/energy-system-design.md` cited at `SplitBodyTests.cs:10` still exists; `JudgePrompt.ClimbArtifact` (`JudgePrompt.cs:116`) is referenced only by its own tests (`JudgePromptTests.cs:39,52`) and by no judge call â€” worth checking for dead naming.

No file was created, edited, or deleted.
