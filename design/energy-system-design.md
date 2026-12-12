# Energy System — Design

The energy system turns fuel and oxygen into force, and puts a cost on every effort
against the body's real limits. Its finite reserves sit per muscle group,
and its fuel store is shared.

## Typed unit values

Every quantity the model stores, passes, or returns carries its unit of
measure as a type. The type system has two layers:

- **Base SI units** — `Kilogram`, `Meter`, `Second`. The only types whose
  contract accepts a raw number: each has a `Create` factory that takes the
  raw literal, and `Create` calls appear only at definition sites (scenario
  constants) and the parse boundary (command and text parsing).
- **Quantity types** — `WorldHours`, `WorldSeconds`, `WorldMinutes`,
  `HourOfDay`, `MassKg`, `LoadKg`, `SpeedMps`, `GradePct`,
  `PowerW`, `StrengthPct`, `ReserveTankPct`, `GlycogenPct`, `EimdPct`,
  `DemandPct`, `RelativeDemandPct`, `FoodFraction`,
  `SlowShareFraction`, `RateScaleFraction`, `CapacityFraction`, `TerrainMultiplier`, `EnergyJ`, `PctPerHour`,
  `PctPoints`, `PixelsPerMetre`, and `Fraction`. Built from
  other quantities, never from raw. Signatures, fields, and persisted state
  carry these; `ReserveTankPct` and `DemandPct` are different types precisely
  because a percent of a tank's own full and a percent of fresh max are
  different scales.

Raw numbers appear in two places and nowhere else:

- **Base-unit `Create`** at definition and parse sites — a scenario's pack
  mass is `Kilogram.Create(16.0)` at its named declaration; the command
  parser's text becomes raw doubles that enter through the factories.
- **Derivation coefficients** — the published constants that have no
  quantity type (ml/kg/min, METs, kcal per gram, exponents, intensity and
  share fractions, interpolation tables). They stay raw on the constants
  surface, each with its source tag; a law states one as a dimensionless
  figure (`Fraction.Of(0.70)`) where it uses it.

`Fraction` is the one raw entry the type system has: a plain number that
cannot claim to be metres. A law's arithmetic composes through the types' own
operators — a pace times a stretch of world time is a length, a difference of
two tank readings is a tank difference, a rate times world hours is a run of
points — and reads the dimensionless figure a fitted formula or a tau law
needs through a named door on the type (`ReserveTankPct.Fraction()`, `SpeedMps.Mps()`,
`PowerW.W()`), then builds its answer through the matching factory
(`PowerW.W(figure)`, `ReserveTankPct.Pct(figure)`), which names the unit once, at
the point where the number becomes a quantity again.

The raw number inside a quantity is internal to `MikeSurvival.Units`, and the
assembly has no friends: the model, the instrument tier, and the shell alike
compose quantities, read one through the type's own doors — its accessors
returning `Fraction`, its operators, its `ToString` — and cannot touch the raw
number. The compiler enforces the seal: no friend grant exists to remove, and
no unit type publishes its raw value. Where the instrument tier needs a figure
for a table or a display, it reads the type's own formatting; where it needs a
number for arithmetic, it works in `Fraction` through the named doors.

Arithmetic sequences preserve exact operand order and operation structure for
deterministic reproducibility. Comparisons round before they decide, so
floating-point dust never settles a threshold. The persisted save carries the
types' own figures rather than raw doubles, so the state that crosses a save
boundary is typed too.

The markers are attributes: `[Unit]` on every measurement type (base and
quantity — attributes are tooling metadata about types, not capability
declarations), and `[BaseUnit]` on the three base SI units. The contract
gate in the model's test suite reflects over both assemblies and fails the
build if any public or internal member declares a bare `System.Double`
outside the raw entries above; it also verifies that every unit type
carries `[Unit]`, that base units carry `[BaseUnit]`, and that no unit type
publishes its raw value.

## Terminology — scientific terms to our terms

| Scientific term | Our term | Plain definition |
|---|---|---|
| W′ (W-prime), work capacity above critical power | `ReserveLegsPct`, `ReserveArmsPct`, `ReserveBackPct` | Each muscle group holds its own finite metabolic reserve behind all-out effort — legs 44.2 kJ, arms 20 kJ, back 8 kJ (converted from mechanical ergometer W′ at human gross muscular efficiency $\eta \approx 0.25$; Burnley, Davison & Baker 2011 measured whole-body mechanical W′ = 16.0 ± 4.8 kJ $\rightarrow \sim 64$ kJ metabolic; legs hold their 0.85 locomotion share of 52 kJ so time-to-exhaustion at any supra-CP pace equals $52\text{ kJ}/(P - \text{CP})$). Empties in ~87 s at 121% VO₂max; refills in minutes below critical power. Drains only from its own group's work. |
| Biphasic reconstitution (Ferguson 2010) | `ReserveRefillFastLegsPct`, `ReserveRefillSlowLegsPct` (and the arms and back pair) | Each group's deficit split 30/70 between a fast-closing share (τ ≈ 45 s) and a slow-closing share (τ ≈ 550 s) — fitted parameters reproducing the measured reconstitution points of Ferguson et al. 2010 (J Appl Physiol 108(4):866-874): 37% back at 2 min, 65% at 6 min, 86% at 15 min, a curvilinear recovery with t½ ≈ 234 s; the fit reproduces 41.6/63.6/86.4. |
| Phosphocreatine (PCr) | (component of the fast refill) | The instant chemical reserve that rebuilds ATP without oxygen for the first seconds of all-out effort; rebuilt using oxygen within minutes. |
| Muscle glycogen | `GlycogenStorePct` | 800 kcal of stored carbohydrate — 200 g of working-muscle glycogen — the fuel for all sustained work. The 200 g is the mid-range of a derived band: baseline concentration runs 75-102 mmol/kg wet weight (Solem, Clauss & Jensen 2025), and 12-15 kg of working muscle — an unsourced estimate — gives 156-240 g; whole-body muscle glycogen runs 300-500 g in reference reviews. Only food and sleep refill it, and only when the body has substrate. Whole-body by nature: the liver and bloodstream make fuel a shared supply, and the out of fuel is a whole-body, blood-sugar event. |
| Exercise-induced muscle damage (EIMD) | `EimdPct` | Microtears and temporary force loss from eccentric (braking) work — downhill. A legs condition: the quadriceps take the braking — walking downhill raises rectus femoris activation to 310% of its level-walking value and vastus medialis to 246%, while the medial gastrocnemius falls at every downhill grade (Franz & Kram 2012) — and the damage literature measures knee-extensor loss: MVC loss runs −14% to −55% across 37 studies (Bontemps et al. 2020), with force decrements lasting up to 4-5 days before complete recovery; the model's 32 h monophasic decay is a coarse fit to that endpoint. Accrual on descents and none uphill matches the measured markers: at matched 60% VO2max, creatine kinase is unchanged after uphill walking and +207% at 24 h after downhill (Pokora et al. 2014). Cuts the legs' refill cap and CP while present, and speaks in the legs' felt as the sore component's word at the damage's own percent. |
| Eccentric loading | (described in place) | Muscle working while lengthening — braking, lowering, walking downhill. Cheap in energy, hard on fibers. |
| Critical power (CP) | `CriticalPowerWatts` | The highest effort the body can hold indefinitely without draining reserve; ≈ 819 W for the 80 kg reference — 0.70 of the estimated VO2max-power, the model's estimate inside the published 60-80% band, not a measured power. The concept is verified: critical power is the heavy/severe boundary, with W′ spent above it (Poole et al. 2016). Scales with the strength of the working group. |
| Sub-CP / supra-CP | (described in place) | Below critical power: sustainable, burns glycogen only. Above it: also drains the working group's reserve. |
| VO2max | `Vo2maxMlPerKgMin` | The body's maximum oxygen-powered output — the aerobic ceiling; ≈ 1170 W for the reference. The 42 ml/kg/min reference sits mid-band in untrained-male norms of 35-48 ml/kg/min at ages 18-30 (Shvartz & Reibold 1990). |
| Crossover point (CHO) | (described in place) | The exercise intensity where fuel use shifts from mostly fat to mostly carbohydrate. The model's carbohydrate-share and muscle-glycogen-share tables are anchored to the measured shares at 40, 55 and 75% Wmax (44, 57 and 72% VO2max): total carbohydrate 46, 51 and 76% of energy, muscle glycogen 35, 38 and 58% of energy and a near-flat 76, 75 and 76% of all carbohydrate oxidized (van Loon et al. 2001, J Physiol 536:295-304, Table 2). The walk's easy end (25% VO2max) and the ceiling are design choices following the same direction (Romijn et al. 1993). |
| Circadian rhythm | `circadian` | The daily internal performance rhythm: ±5%, peak ~17:00, low point ~05:00. The measured daily swing runs 2-10% and maximal strength peaks in the late afternoon, 16:00–20:00 (Douglas, Hesketh & Esser 2020); the ±5%/17:00 pairing is the model's single figure for all of it. |
| Pandolf (1977) / Minetti (2002) | (described in place) | The published equations for the energy cost of walking and of running; the model takes whichever is cheaper at the current speed and grade. On descents ($g < 0$), walking switches continuously at 0% grade to Minetti's (2002) walking polynomial so downhill cost never goes negative and soft terrain always stays costlier than hard ground. Soft surfaces ($\text{terrain} > 1.5$, such as snow and sand) add a load-sinkage penalty proportional to load share; loaded running adds a bounce penalty. |
| Substrate | (described in place) | The raw materials the body builds and recovers from — here, dietary carbohydrate. |
| Repeated-bout effect | (1 − E/200) | One bout of eccentric work protects against the next: the same downhill work does about half the damage three weeks later, 16.5% versus 8.4% (Khassetarash et al. 2022), and the protection holds for at least 3-6 weeks (McHugh 2003). |
| Time constant (tau, τ) | (described in place) | The characteristic time of an exponential change: after one τ, ~63% of the change has happened. |
| Neuromuscular fatigue | `StrengthLevelLegsPct`, `StrengthLevelArmsPct`, `StrengthLevelBackPct` | The force a muscle group can currently produce, as a percent of fresh max. Falls with hard muscular work and returns over hours; sustained effort suffers most. |
| Maximal voluntary contraction (MVC) | fresh max | The most force a muscle group can produce when fresh; strength is measured against it. |
| Endurance-time curves (Rohmert 1960; Frey Law & Avin 2010, 2012) | (described in place) | The published relationship between how hard a muscle works (percent of its maximum) and how long it can hold out. Rohmert determined it for arm, leg and back muscles; Frey Law & Avin's joint-specific meta-analysis is the quantitative version, a power law with no asymptote. The curve that carries an asymptote is theirs of 2012 — knee 9.05% MVC, all joints 6.1-9.4%. Near-maximal holds last tens of seconds; the model's endurance rule is calibrated to it. |
| Perfusion threshold | (described in place) | Sustained demand below ~10% of max keeps pace with blood flow (Sjøgaard 1988); at higher sustained intensities inflow persists but tissue oxygenation still falls — to about a third of rest at maximal effort (McNeil 2015) — so the accumulating cost above the floor is metabolite- and calcium-handling-driven, not simple occlusion. Low-force work is not free of cost: an hour at 5% MVC keeps perfusion steady and still costs 12% of maximal force (Sjøgaard 1986). The modeled drain floor at 12% of max is a design choice at the shallow end of the published asymptote band, not a measured no-drain threshold. |
| Non-local muscle fatigue | (described in place) | Exhausting one muscle group temporarily limits the others' endurance: drive withdraws earlier. Measured at −38% to −49% endurance immediately after exhaustive work, cleared within ~15 min. The affected group's own reserve is not consumed by the other group's work, but it does not reach its usual failure point either: the rested limb in the −49% protocol failed having spent a third of its own twitch force (Amann 2013). |

## The muscle groups

The body's state is its three muscle groups — **legs**, **arms**, **back** —
each a first-class object (`MuscleGroup`). The shared fuel store is a
subsystem object the same way (`GlycogenStore`): it owns the store percent,
the burn and refuel transitions, and the out of fuel read. The composition
rule: a subsystem owns its state and the transitions over it; the body owns
the cross-group orchestration, calling each subsystem's transitions in the
tick's fixed order.

Each group owns its reserve tank, its refill pools, its three strength pools,
its coupling countdown, and its felt
read — the felt components (`DescribeFelt`) taken off the group's own state:
the wind off the supra-line drain the last tick left (the group's effort
above its own limit, in watts, positive part — silent at rest, in sleep,
and at or under the line), the muscle off its strength, the sore off the
damage the body hands in, and, for the legs, the reserve off the fuel
store and the day off the walked hours. The arms and back carry no damage condition,
and their sore component reads zero.
Its
transitions are the tick's intra-group steps: the tank's drain against the
group's own limit
(`ApplyReserveDrain`), the paired-pool refill toward the ceiling
(`StepReserve`), the strength dose and its pool clearing
(`ApplyStrengthLoss`, `StepStrength`), and the coupling arming and
countdown (`StepCoupling`). Exhaustion is not a transition and keeps no
state of its own: it is read off the tank each time it is asked (see the
reserve bullet below). The felt read is a projection over the state
at the moment of asking, like the body's other projections.

The body (`BodyState`) holds the three groups and owns what crosses between
them: the metabolic watts split across the groups by act class, the demand
routed to each group, the per-group ceilings (they hang on the shared
glycogen store and the legs' damage), the cross-group coupling penalty and
the usable reserve it cuts, the whole-body aggregates (the mean tank, the
any-group-exhausted read), the clone, and the save. A tick runs the body's
cross-group computations and calls each group's transitions in a fixed
order; no group reaches into another.

Which group a group is — the identity the demand tables, the tank sizes and
the persistence keys are written against — is `GroupKind` (legs, arms,
back). The groups and the fuel store are the body's machinery, internal to
the model assembly. The instrument tier — the model's own suite, the
scenario harness, and the dev-walk bridge — reads them at
the moment of display through the per-group reads on `BodyState` and the
group objects' own typed properties (`ReservePctOf(group)`, the group's
`ReservePct`, `StrengthPct`, `DescribeFelt`).

## Where the laws live

A system owns the laws that act on it, not only the state it holds. The
strength yield, the build-up premium, the hourly loss and the endurance rule
are `MuscleGroup`'s own laws — the group's business whether or not a
particular group is asking. The gait laws — the published walk and run cost
curves, the ladder rate, the terrain table, and the cost read the pace solve
compares against — live in `Gait`. The crossover interpolation over the
substrate tables is `GlycogenStore.Interpolate`; the act-to-demand tables and
the act classes are `Demand`; the day's rhythm is `BodyRhythm`; the fuel gate
that scales refuel and recovery by availability is `BodyState.FuelFactor`.

`BodyState` owns the cross-group solves: the watt split across the groups by
act class, the watts a group's share reaches its line at, the pace a group's
line supports under a load and a grade, the effort an act asks for, and the
demand routed to each group.

`Energy` holds the constants surface and nothing else: every published
coefficient with its source tag and citation, the tables those coefficients
are read through, the reference body and the tank sizes, and the VO₂-to-watts
conversion that turns the aerobic ceiling into the watts the laws work in. A
law that moves between systems does not take its numbers with it — a group's
loss law reads its exponents and recorded figures from `Energy`, the same place every
other citation lives.

## The body's public API

The model's public surface is `Body`: the shell's handle on one body. The
state machinery — `BodyState`, the `MuscleGroup` objects, the
`GlycogenStore` — is internal to the model assembly and reachable outside
only through the instrument tier's InternalsVisibleTo; the shell never
names a group, it asks the body.

The shell drives the body with one verb, `Perform`, overloaded per act
record. Each act names itself by its record type — no shared act base
class, no act enum: `Stand`, `Walk` (asked pace, grade, pack mass),
`March` (asked pace, grade, pack mass), `HandCarry` (asked pace, grade,
carried mass), `Ladder` (vertical rate, load), `Fight`, `Jump`. Every
call passes the act, the `SimContext` — the world facts the body cannot
know on its own: the surface underfoot, fuel availability, the sleeping
flag, the time of day — and the world-clock hours the tick spans. The
act-to-demand routing lives in exactly one place: inside the body. The
caller never maps an act onto muscle-group demands.

The march and the moving hand carry are composite drains inside the body:
the loaded march charges the legs the loaded-march row and the back the
loaded-carriage row; a moving hand carry charges the legs the walk row
its grade selects and the arms the carry row, with the metabolic watts
split by the hand-carry allocation; a standing hand carry charges the
arms a sustained grip hold alone.

`Perform` returns a `PerformResult`: whether the act performed, the
refusal in plain words when it did not, the credited pace the body
actually walked at, and the tick's `Snapshot` for a moving act. A
refused attempt advances no world time and changes no state; refusal is
an ordinary result value, never an exception. Refusal is the initiation
force-gate — the act's demanded drain above the carrying group's usable
strength, grade-aware, so a walk that would drain the steep row asks the
legs for the steep row — with the standing floor exemption: acts at or
below the strength floor stay available at any strength. Sustained acts
re-check every tick, so an advance stops the moment a leg runs out of
force for the act it is doing.

`GetStatus()` returns the body's composite own words: the felt words
per group, the hunger's word, the out of fuel flag, the exhaustion
state in
plain words, the heaviest one-hand carry the arms can still hold, and
the capability line. The felt words per group compose each group's
felt components — the wind off the supra-line drain (the
effort above the group's own limit, silent at rest and sleep), the
muscle off its strength, the sore off the legs' descent damage (zero
for the arms and back), and the legs' reserve and day components, the
worst of them leading — through the phrase bank. The legs' figure is
the graded own words, its acute now-states overriding the composed
line — out of fuel and exhaustion; the grip and back figures are the body-part lines. The credited
pace in the `PerformResult` is what the caps left the tick walking at;
the body publishes no separate sustainable-pace query.

The jump rides the same verb: `Perform(Jump)` is instantaneous — no
world time, no tick — and draws a 5% impulse on the legs' reserve,
refused when the legs are exhausted, when the body is out of fuel, or when
the jump would cross the legs' exhaustion threshold.

`State` — the state itself, for the instrument tier; its reads and
writes are internal. The persisted dictionary and its restore
(`ToDictionary`, `FromDictionary`) stay public: a save is data, and the
shell owns saving.

What the hiker knows outside the body stays outside it, typed: the world
clock, the distance walked, the food eaten are the session's own state.
The body answers only about the body.

## Tracked state

Persisted per character, integrating on the world clock. The shell owns and
renders this state directly. One clock drives every integrator: while the
character is awake it runs 1:1, and sleep dilates it 20×, so a night of
sleep is a long stretch of world time and every process — reserves,
glycogen, strength and muscle damage — runs through it together.

The body's force is produced by three muscle groups: **legs**, **arms**,
and **back**. Each group carries its own reserve tank, its own refill
pools, and its own strength.

- **Reserve (`ReserveLegsPct`, `ReserveArmsPct`, `ReserveBackPct`)** — the
  group's own short-term metabolic reserve for effort above its sustainable limit
  (physiology: W′). Tank fulls: legs 44.2 kJ, arms 20 kJ, back 8 kJ (whole-body
  metabolic W′ = 52 kJ converted from 13 kJ mechanical ergometer W′ at
  $\eta = 0.25$, Burnley, Davison & Baker 2011; legs carry their 0.85 locomotion
  share). The tanks start full and refills never rise past the ceiling. Drains
  only from its own group's work above its sustainable limit at
  `100·(effort − line)` joules per second over the tank's joules. Refill scales
  with sub-CP recovery margin `(CP − P) / CP` (Skiba et al. 2012 direction: full
  resting rate at zero effort, zero refill when pinned at 100% CP). A jump is a
  5% impulse on the legs' reserve, refused when exhausted, out of fuel, or when
  it would cross the exhaustion threshold.
- **Refill pools (`ReserveRefillFastLegsPct`, `ReserveRefillSlowLegsPct`,
  and the same pair for arms and back)** — each group's
  deficit split 30/70 between a fast-closing share (τ ≈ 45 s;
  phosphocreatine rebuild) and a slow-closing share (τ ≈ 550 s; metabolite
  clearance), reproducing the measured biphasic refill (Ferguson 2010).
  Refill is oxidative and independent of fuel state — starved
  refill from empty runs at the fed rate; the starvation penalty is on
  sprint work and glycogen, not on rest recovery.
- **Strength (`StrengthPoolPctOf(group, pool)`)** — three
  pools per group, nine persisted
  pools. Strength = 100 minus the sum of the three pools. Groups
  start fresh: pools empty, strength 100. Fast
  clears on a 9-min tau, mid on 45 min, slow on 42 h; build-up splits
  between them by the intensity the deficit was earned at. Scales the
  group's sustainable limit and caps its single efforts. Food does not
  restore strength; rest does, and sleep is simply the longest rest a
  character takes — its pools run on the world clock like every other process,
  so a night of sleep is a long stretch of recovery.
- **Coupling (`CouplingArmedOf(group)`, `CouplingTimerMinOf(group)`)** —
  an armed flag and the remaining 15-min countdown per drained source group,
  held through `SetCoupling` and carried with the rest of the body through a
  save.
- **Exhaustion (`Exhausted`, computed per group)** — no flag, nothing
  persisted: a group is exhausted exactly while its tank sits at the 2%
  floor, and the read lifts the moment the tank climbs off it. While
  exhausted, locomotion is capped at the fastest pace sustainable at 100% of
  the group's current critical-power line (Poole 2016); easing below critical
  power or resting opens sub-CP recovery margin and lifts the tank off the floor.
- **Glycogen store (`GlycogenStorePct`, the `GlycogenStore` object)** —
  whole-body, its own subsystem object. Drains on the world clock from combined
  metabolic watts (activity + shivering) scaled to `EffectiveVo2maxWatts`,
  tapering smoothly below 20% toward a 5% structural floor; concurrent absorbed
  exogenous carbohydrate spares up to 20% of muscle glycogen burn below 60%
  store (Coyle et al. 1986). Refuels at rest or asleep strictly from available
  dietary carbohydrate (plus gentle postprandial hepatic redistribution within
  6 h of eating; fat and protein never convert into muscle glycogen) in real-food
  mode, or at `AwakeGlycogenPctPerHour` (2.5%/h) / `SleepGlycogenPctPerHour`
  (7.0%/h) in ambient-fed mode.
- **Strength-pool recovery** — acute neuromuscular pools (fast 9 min and mid
  45 min) recover continuously at rest regardless of stomach contents; structural
  slow-pool (42 h) repair scales continuously with energy availability (floored
  at 0.35 so an empty stomach overnight slows repair without freezing it). [D]
- **Muscle damage (`EimdPct`)** — a legs condition: eccentric damage from
  downhill braking. Accrues on every descent, at any grade below zero, at
  `0.45·(1 + 0.5·load/mass)·v·|grade|` per world-clock hour of descent, damped by
  prior damage (×(1 − E/200), the repeated-bout effect); decays on a 32 h
  world-clock tau; cuts the legs' ceiling and CP while present, and adds a
  running-economy penalty on the run curve of `0.13·E`, saturating at +7%
  (Assumpção et al. 2013, ScientificWorldJournal 2013:189149). Arms never
  accrue it; the back's share of descent work demands strength instead.

Force demands: the legs carry all locomotion — walking, running,
climbing, ladders, jumping, sprinting. The arms carry fighting,
pulling, hauling, and hand carries. The back carries loaded carriage — a
pack pulls the torso backward and the back extensors hold it upright every
step — and heavy lifts. Metabolic watts split separately, by activity type
(see Watt allocation under Computed values).

## Computed values

- **Ceiling per group** — how full a group's reserve tank can be.
  Legs: `max(20, min(100, glycogen × (1 − 0.5·E/100)))`. Arms and back:
  `max(20, min(100, glycogen))` — damage is legs-only. A fully-fueled
  body's ceiling is its tank's own full: the W′ recorded figures — the 819 W limit,
  the 13 kJ tank — were calibrated from exhaustion measurements of
  fully-fueled systems, so full fuel is the state the tank's own full was
  measured at, and the ceiling scales down one-for-one as the store
  depletes, so depleted fuel genuinely caps the refill [D]. Refills never
  exceed the ceiling; when the ceiling drops, the reserve eases down to it.
- **Sustainable line per group** — the drain boundary for that group's
  tank, compared against the watts the act allocates to that group. Legs:
  `0.85 × CriticalPowerWatts` (696.4 W fresh) so locomotion's 85% leg share
  reaches critical power at exact 70% VO₂max (819.3 W whole-body). Arms: 130 W
  gross metabolic (~30 W mechanical upper-body endurance at ~22% efficiency;
  Dekerle et al. 2002 / Nakamura et al. 2008). Back: 160 W gross metabolic so
  unloaded flat sprinting stays aerobic for the trunk while heavy pack climbs
  (> 1,600 W) and fighting (220 W back share) drain postural back reserves.
  Modulated by lean mass (`LeanMassKg / 68 kg`), substrate (quadratic, endpoint
  −15%), thermal/hydration vitals, and circadian phase; scaled by the working
  group's strength (proportional). The legs' line also carries muscle damage
  (−0.4·E/100). Effort above the line drains that group's tank; effort below it
  lets the tank refill proportionally to `(line − effort) / line`.
- **Circadian** — symmetric cosine, peak ~17:00, ±5%.
- **Cross-group coupling** — after a group's tank is severely drained, the
  other groups' usable reserve is temporarily reduced: the body withdraws
  drive earlier. Anchors: exhausting one leg cuts the rested leg's
  endurance time −49% (individual range −33% to −75%, Amann 2013); −38%
  when the first leg is fatigued by electrical stimulation with no central
  drive involved (Laginestra 2021); arm work shrinks the legs' usable
  work-above-CP by ~32% with the critical power itself unchanged (Johnson
  2014). A group triggers the penalty when its tank falls to 2% or its
  strength falls to 10. The penalty is then 38% of the others' usable
  reserve, scaled by the drained group's mass — legs 1.0, back 0.6, arms
  0.4; handgrip-scale fatigue transfers almost nothing — applied largest active
  partner first, with each further drained group adding half its penalty, capped
  at −60%. Usable reserve = tank × (1 − penalty). The exhaustion flag reads the
  actual tank; act refusal reads the group's own current MVC strength directly
  (never reduced by cross-limb coupling); the jump refusal reads the legs' usable
  reserve. The decay is a 15-min countdown from the last trigger — re-triggering
  resets it — persisted as an armed flag and remaining time per drained group.
  The coupling never touches strength: the rested limb's maximum force is
  unchanged, while its usable work-above-CP falls; the underlying tanks drain
  and refill by their own rules.
- **Hard limits** — all active pace limits intersect by taking the minimum
  (never bypassing strength, exhaustion, or carry caps):
  - Peak short-burst ceiling: `1.65 × EffectiveVo2maxWatts`.
  - Low-glycogen taper below 35% toward `0.35 ×` asked pace; out-of-fuel
    (glycogen $\le 20\%$ or liver $\le 5\text{ g}$ with glycogen $< 30\%$) also
    caps whole-body power at fat-oxidation ceiling `0.42 × EffectiveVo2maxWatts`.
  - Leg-strength taper below 75% down to a `0.45` floor.
  - Exhaustion: when any group sits at the 2% floor, locomotion caps at the
    fastest sustainable pace at 100% of that group's current sustainable line.
  - Moving hand carry: capped by the minimum of the legs (55%), arms (20%), and
    back (25%) sustainable lines through the hand-carry allocation, scaled by
    the leg-strength taper.
- **Two-curve locomotion** — Pandolf (walk) and Minetti 2002 (run); the
  cheaper curve is used at the current speed, which is where the walk/run
  transition falls. Unloaded, the published recorded figures are the energetic
  cost-curve crossing at 2.24 m/s and the preferred transition at 2.06 m/s
  (Hreljac 1993); the model's loaded crossing sits above them, the right
  direction for load carriage. Effort is floored at the resting metabolic
  rate, 8.33% of VO2max-power — 1 MET, 3.5 ml/kg/min, the Compendium
  convention (measured 80-kg resting metabolic rate runs 85-90 W, about
  7.5%). Terrain multiplier and speed caps per surface.
- **Terrain.** The multiplier scales the movement term of the locomotion
  equation, and nothing else: the standing term and the load term are the
  same on any surface, as the published equation has them. The multipliers:
  grass 1.00, dirt 1.00, rock and stone 1.10, gravel 1.06, forest 1.22,
  sand 1.91, mud 1.64, ice 1.20, snow 2.50. Soule & Goldman 1972 measured
  the published set against blacktop — treadmill 1.0, dirt road 1.1, light
  brush 1.2, heavy brush 1.5, swampy bog 1.8, loose sand 2.1. The model's
  baseline is grass, and rebasing the set onto grass (grass 1.00 against
  the published blacktop 1.1) is the model's design decision: dirt and
  grass share the published 1.1, so both sit at 1.00; the light- and
  heavy-brush coefficients rebased to 1.09 and 1.36 bracket the chosen
  forest 1.22; the bog coefficient rebased is mud 1.64. Sand 1.91 rebases
  Lejeune et al. 1998's measured walking cost of 2.1-2.7× a hard surface.
  Snow 2.50 at 15 cm of footprint depression (Pandolf, Haisman & Goldman
  1976; published soft-snow factors 15/25/35 cm = 2.5/3.3/4.1), kept on
  its published blacktop basis — 2.27 on the grass basis the others use.
  Gravel 1.06 rebases Kowalsky 2021's measured 1.16-1.17× a sidewalk.
  Rock and stone have no published coefficient; their 1.10 is chosen. Ice
  uses 1.20 — a chosen penalty, never cheaper than grass: low friction
  raises knee and hip work for stabilisation (Whitmore 2016) and slippery
  ground demands coactivation above the minimum-energy level (Koo 2023).
  Speed caps per surface are chosen values.
- **Watt allocation** — an act's metabolic watts split across the groups
  by activity type, legs/arms/back: locomotion (walking, running, climbing)
  85/5/10; hauling and pulling 45/30/25; carrying in the hands
  55/20/25; combat 40/35/25 and uses 0.75 × VO2max through that split —
  sustained continuous fighting, not all-out rounds: bout-averaged boxing
  measures 0.75-0.80 %VO2max and contest rounds 0.92-1.01 (Finlay et al.
  2018, as reported in El-Ashker et al. 2018). At the reference body the
  arms take about 307 W against a 130 W limit (20 kJ metabolic tank), so
  sustained fighting empties the arms' tank in about 111 s, while
  the legs' share (351 W) sits well below their 696 W limit. Pulling and hauling
  cost about 3.5 METs sustained; carrying in
  the hands uses locomotion watts through Pandolf's load term plus the
  grip cost. Isometric
  holds and strikes cost almost no metabolic watt; their cost is the strength
  demand and the endurance clock.
- **Tick order** — one pass per tick: advance the clock; update the
  coupling; compute each group's sustainable
  line, ceiling, and usable reserve; use each act's watts through the
  allocation and its demand through the strength law; apply glycogen burn,
  damage build-up and decay, and glycogen refuel; run strength and reserve
  recovery; ease the tanks down to their ceilings.

## Strength

Each muscle group's strength is a percent of fresh max (legs recorded figure to the knee
extensors, arms to grip, back to the back extensors). Strength is a condition,
not a tank: nothing spends it directly. It falls under force and heals with
time, on a clock between the minutes-scale reserve and the days-scale damage.

- **Demand.** Every activity puts a force demand on its group, as a percent
  of fresh max: the profile over one
  movement cycle weighted so repeated peaks count above their arithmetic
  average — the 2.1-norm of the cycle profile. The table's value is the
  act's demand at its reference pace and load: the walking values sit at
  brisk-pace references of about 1.3–1.6 m/s, the run values at the
  run-crossover speeds, and a walk on a grade of 10% or more takes the
  steep-ground row instead of the level one, uphill or down.
  Sustained holds demand their level
  directly; gait-class cycles demand about 0.35-0.45 of the per-stride peak
  (the reference paper's arithmetic stride averages run 22-34% of the peak
  at its measured speeds, so the band used sits at the top of that range
  and above it at brisk pace — Grimmer 2023). The 0.40 sits above that
  measured band; it is a deliberate margin, not the measured average.
  The table's rows come in two kinds: the drivable acts, which an input
  names and whose rows demand through the loss law, and the calibration
  rows — literature recorded figures with no input mapping, demanded directly by the
  tests that pin their published protocols.
  Reference demands are listed with the per-cycle peak in parentheses.
  Level walking: 5 (5-15) — surface EMG of the hip and knee muscles peaks
  at 5-15% of maximal isometric EMG at heel-strike during level walking
  (Ericson 1986), and the model's value 5 sits at the bottom of that band.
  Loaded march with a 25 kg pack:
  20 (Son 2013 reads the vastus medialis at 45.7% of maximal activation
  under a 20%-bodyweight pack, and the +36% per 20% bodyweight EMG response
  carried forward from the same measurement lands near 55% at the
  31%-bodyweight pack — the table's 20 is its own value, not scaled from
  that reading).
  Steep grade ±15%:
  20 (walking up 9 degrees, about a 15% grade: rectus femoris to 165% and
  vastus medialis to 366% of their level-walking activation — Franz & Kram
  2012. At the level-walk recorded figure of 5 that spans 8-18; the table sets 20,
  just above the vastus-medialis reading. The eccentric braking of the
  descent costs muscle damage instead.)
  ladder up 20 legs and
  25 arms;
  pulling a 23 kg cart 21 arms (Kao 2015 reads finger flexor activation at
  57% and extensor digitorum at 63% of maximal voluntary EMG, and pulling
  is the harder direction of the two — the table's 21 is its own value, not
  scaled from those readings); a 20 kg one-hand carry 45 arms (minimum
  grip = load ÷ twice the friction coefficient, held at roughly double the
  minimum — Seo 2009 — a short-burst act near grip capacity); a farmer's
  carry 25 kg per hand 55 arms and 15 back (multifidus 14-16%,
  longissimus 14-16%, Ellestad 2024); loaded
  carriage on the back 16 (the back extensors hold the pack upright every
  step; the value is the model's, since no measurement covers hours of it);
  multi-day field work averages 13.9 legs, set
  against Grenier et al. 2012's measured knee-extensor MVC loss of
  −10.2 ± 3.6% after a 21-h simulated military mission carrying 27-43 kg
  (PLoS One 7(8):e43586): 21 h at this demand costs about 10 points of
  strength, which is the measurement the row reproduces;
  a combat strike demands legs 50, back 50, arms 60 — discrete near-maximal
  efforts, so the higher loss applies — set against measured strike impact
  forces of 2-4 bodyweights (Xu 2025), near-maximal
  recruitment of the whole kinetic chain for a tenth of a second. Kulmala's
  level-walking 20.5% of maximal knee effort is a force-based effort, not
  muscle activation on this scale — taken at face value it would drain
  walking against the measured zero, so it does not enter the table.
  The values themselves are the model's: physiology supplies the recorded figures
  they are tied to, not the point values. The sources are also not one
  instrument — Ericson, Son, Kao and Ellestad measured surface EMG as a
  percent of maximal activation, Hortobágyi and Kulmala measured joint
  moments against a maximal force, and Seo is a friction calculation. The
  table mixes those scales, and the mixing is deliberate: each row is
  governed by whichever measurement is closest to the act's own demand.

- **Loss.** The drain never reaches zero: below 12% of fresh max it falls to
  a small straight-line trickle. The 12% where the superlinear curve begins
  is the model's choice, not a measured threshold: blood flow does keep pace below
  ~10% of max (Sjøgaard 1988), but low-force work is not free — an hour at
  5% MVC costs 12% of maximal force with perfusion steady (Sjøgaard 1986) —
  and the published asymptotes, below which holding time stops having a
  limit, sit at 8-15% MVC (Rohmert 1960) and 6.1-9.4% per joint
  (Frey-Law, Looft & Heitsman 2012). Two
  hours of unloaded walking cost no measurable force (Blacker
  2013). Demand D is always percent of fresh max; the endurance clock and
  the refusal compare it with current capacity (D ÷ current strength).
  The slow yield runs
  `1200 · ((D/100 − 0.12)/0.88)^2.12 + 0.24` points per hour — superlinear, and
  it does not stop at the floor. Below 12% of max a demand is charged a trickle
  that rises straight from zero at 0.02 points an hour per point of demand, so
  light work costs a little every hour instead of nothing and a small demand held
  all day still shows up. The 0.24 is what the curve stands at when demand reaches
  the floor, so the two meet without a step. The march at demand 20 costs about
  7.7 points an hour in the yield, 8.5 once the build-up premium is applied, and
  maximal effort costs 1200. Total build-up multiplies the slow yield by
  κ = `1 + 2.5·(D/100)²` — 1.1 at the march, 3.5 at maximal effort — and
  splits it between three pools. Strength never falls below zero; build-up
  beyond empty is lost, and in practice a maximal hold ends on the
  endurance rule long before the scale runs out. Discrete near-maximal
  efforts — strikes, jumps, maximal lifts, peaks at or above 85% of fresh
  max with rest between — demand 2.2×. Intermittent maximal contractions
  reach the same force-time integral in half the contraction time that a
  sustained effort needs (12 × 5 s matches a 120 s maximal contraction —
  Skurvydas 2016), but at matched impulse that paper found the same
  prolonged force depression either way, so the 2.2× is this model's
  figure and not one the paper supplies. The day's walked hours cost
  measured force where the demand law charges less: walked leg strength loss
  is floored at `1.4` points per hour (`max(LawRate, 1.4)` integrated in one
  exponential pass), the force half of the occupational whole-day band — hours
  of light movement still leave the legs measurably weaker by the day's end. The 1.4 keeps a two-hour walk under the
  measurement noise (Blacker 2013) and a ten-hour walking day near the
  measured −10% scale of a mission-length day's knee-extensor loss
  (Grenier 2012, PLoS One 7(8):e43586), whose moving hours sit above the
  floor and ride the demand law on top of it. A demand
  above current strength is refused at
  initiation — never for acts at or below the floor, which stay available
  at any strength, paced by the metabolic exhaustion cap instead; the
  endurance clock reads a hold's intensity against current
  capacity, so the same demand fails sooner on weakened
  legs. Eccentric braking costs no strength here — it does
  muscle damage.

- **Recovery.** The deficit lives in three pools. The fast pool clears with
  τ ≈ 9 min, the mid pool with τ ≈ 45 min, the slow pool with τ ≈ 42 h —
  always, work or rest; sleep is the longest rest a character takes. The split
  is interpolated linearly between two published recorded figures. At demand 20 the
  share is 0.91 slow, fixed at by Blacker 2010's loaded march — −13 acute, −10
  at 24 h, cleared by 48–72 h: the model gives 14.8 acute and 8.6 at 24 h
  against the measured 10 (±11), a test pins it. At demand 100 the share is
  0.50 slow, fixed at by Khassetarash et al. 2022 — one near-maximal eccentric
  bout costs knee-extensor MVC −16.5%, still significantly reduced at 48 h
  and resolved by 72 h: with the slow pool at share f3, the residual is
  f3·D·e^(−t/42 h), so 48 h leaves 0.319·f3·16.5 (a significant 2–4 points
  at f3 = 0.50) and 72 h leaves 0.180·f3·16.5 (about 1.5, at the noise
  floor); Bontemps et al. 2020 puts full recovery of hard bouts at 4–5 days,
  which the 42-hour tau meets. A test pins the whole course. The march at 62%
  demand derives 0.70 — consecutive loaded days on short rations leave
  mornings progressively sore and slower, because the 42-hour pool carries
  what sleep does not clear. One published course the split does not
  reproduce stays on record: the deep intermittent deficit (Michaud 2024;
  elbow flexors, seven subjects) measured 51.2 → 32.4 at 10 min → 18.1 at
  1 h → 7.1 at 24 h; the split gives 39.4 at 10 min, 28.0 at 1 h and 14.5 at
  24 h, because an intermittent-contraction protocol and an eccentric bout
  disagree at the same demand, and the model sits with the bout. The split
  runs `0.91 − 0.005125·(demand − 20)` to the slow pool, `0.55` of the rest
  to the fast pool and `0.45` to the mid pool, held to the recorded figure range.
  Every pool runs on the world clock, like every other process in the body.

- **Endurance.** A held target above the 12% floor fails on
  `T = 25 s · (0.88/(x − 0.12))^2.5`, where x is the demand as a fraction of
  current capacity. The rule stands in for the published power law — hold
  `T = a · (intensity)^b`, fitted per joint, with no asymptote of its own
  (Frey Law & Avin 2010) — and its constants are this model's. What it
  returns: 25 s at a maximal demand — the scale constant's own value, and
  the shortest hold the rule produces; exactly 3 min at 52% demand;
  22 min at 30%; and past an hour by 20%. Below the floor the rule is
  undefined and is not evaluated — the clock only runs on targets above it.
  Rhythmic work does
  not clock this rule at all: its unloaded phases clear the metabolite clock,
  and the model takes that clearing as complete over a rest interval (Looft
  2018 — a fitted recovery multiplier for zero-load intervals, 5-26× across
  ankle, knee and elbow, not a measured rate).

- **Effect.** The sustainable limit scales with the working group's strength —
  the stride force is fixed by bodyweight and load while the force supply has
  fallen, and movement energetics are unchanged by fatigue (Grenier 2012):
  fatigue removes capacity, it does not make steps cost more — tired muscle
  needs more of itself recruited for the same force, so the sustainable
  fraction of maximum stays roughly constant and the line in watts scales
  with strength. Single efforts —
  carry limits, hauls, lifts, fights — cap at the acting group's current
  strength; a demand above it is refused at initiation, and sustained acts
  re-check every tick. Pace caps intersect as the minimum of terrain cap,
  out of fuel slow, exhaustion cap, and — on a moving hand carry — the carry
  act's own cap (see Hard limits). The exhaustion cap re-solves each tick
  against the tank, so the pace settles at what the tank holds and lifts
  when the tank climbs off the floor. Jumping draws on the legs'
  reserve: measured jump height barely drops under fatigue — 92% at exhaustion
  after prolonged cycling, and the drop did not recover over 30 min of rest (McIntyre 2012)
  — and was unchanged after a maximal 20 km march carrying 46 kg, while that
  march did cut marksmanship accuracy 26% and grenade throw 9%
  (Knapik 1991).

- **Damage stacking.** On the day after a march with descents, strength loss
  and muscle damage both reduce leg performance. The two losses are distinct processes:
  the strength deficit is reversible functional impairment (excitation–
  contraction coupling and drive, clearing within days), while muscle damage is
  structural repair on its own 32 h clock. They are measured with different
  markers — force capacity and twitch ratios versus creatine kinase and
  soreness. Pure eccentric work (100 drop jumps hold −65% for an hour)
  costs the damage state, not the strength law.

- **Anchors.** 2 h at 6.5 km/h with 25 kg costs ~15% leg strength, the same
  walk unloaded no measurable force (Blacker 2013); recovery −13% acute,
  −10% at 24 h, cleared
  by 48–72 h (Blacker 2010). A 21-h mission costs 10 (Grenier 2012). The
  measured 30/60/120-s sustained-maximal
  protocols leave one-hour low-frequency deficits of 10/20/~60; the raw
  yield prices the same 30/60/120 s of maximal work at 10/20/40 points —
  the figure a test pins — and 12×5-s
  maximal bouts reach the 120-s case's force-time integral in half the
  contraction time (Skurvydas 2016). A long intermittent
  protocol starts at a 51.2 deficit (48.8% force remaining) and recovers
  to 32.4 at 10 min, 18.1 at 1 h, 7.1 at 24 h. Maximal holds fail inside a
  minute, the endurance rule's own reading of the published curves.

- **Diary.** Strength shows its own observable facts: the heaviest mass
  the character can currently carry, acts refused for lack of force, and
  body-part lines (the grip's, the back's). The legs own words
  distinguishes force loss from the felt words — nothing in the felt
  vocabulary says "weak"; lost force renders as the carry figure and the
  refusals, and the words render how the body feels.

  The felt is five components, each a fixed at table mapping a reading of
  the group's own state to words that sound like feeling, not a gauge —
  a value reads its band as [floor, next floor), and the thresholds are
  rendering choices [D]:

  - **Wind** — the supra-line drain rate (the group's share of the last
    tick's effort above its own limit, in watts, positive part) to the
    breath's words: unremarked at or under 20 W, "breathing hard" from 20 W,
    "gasping — can't get enough air" from 80 W, "breathless — nothing left in
    the lungs" from 180 W, and "empty — every breath burns" from 320 W. At rest,
    in sleep, and at or under the line the drain is zero and the wind is silent.
  - **Muscle** — the group's strength (`StrengthPct`) to the legs'
    words: "strong" at 93-100, "heavy" at 75-93, "legs like lead" at
    60-75, "empty — nothing left in them" below 60.
  - **Reserve** — the legs' fuel store (`GlycogenStorePct`) to the
    tank's words: silent above 70, "the legs are tired — running low" at
    40-70, "the legs are heavy and worn" at 20-40, "running on nothing"
    below 20. [D]
  - **Day** — the day's walked hours since sleep to the miles' own
    words: silent under 6 h, "feeling the miles" at 6-8, "heavy from the
    day's miles" at 8-10, "worn" at 10+. [D]
  - **Sore** — the legs' damage (`EimdPct`) to the ache's words:
    unremarked under 3, "a dull ache" at 3-8, "sore — aching with every
    step" at 8-15, "wrecked — everything aches" at 15+. The arms and
    back have no damage condition and read zero; the legs alone carry
    the descent in their felt.
  - **Hunger** — the stomach, not the store: hunger tracks the meals
    that stopped coming, well before the muscle glycogen runs low. Silent
    while food is on board or the store is above 45, "hungry — it has
    been hours since food" at 25-45 store, "starving — the stomach is
    empty and has been for hours" below 25. [D] It speaks in the status,
    not in the legs' felt.

  `DescribeFelt` on the group reads the five components off its own
  state into the structured `FeltAnswer` — word and band per component;
  the felt read itself, data, not prose. The composition (`FeltProse`)
  renders the answer as the hiker's words: the worst component leads;
  complaints phrase soft when mild ("legs feel heavy") and hard when
  severe ("legs are empty — nothing left in them"), the lead band's word
  standing alone ("legs like lead"); every component gets its word,
  positives included — the complete report of a body with nothing to
  complain of reads "legs feel fresh and strong", the wind's top band as
  "fresh", the muscle's as "strong"; and soreness under its first
  threshold is the only silence in the vocabularies. The clauses join
  with semicolons, and equals keep the vocabulary's own wind, muscle,
  sore order. The part lines speak the same tables at the same
  thresholds in their own part's words ("the grip is like lead", "the
  back is empty — nothing left in it").

  Within a band the bank holds variant phrasings — plain rewordings of
  the band's own word, the table's word the first of them — and the seed
  picks among them. The seed is the state's own numbers (the drain, the
  tank, the strength, the damage), folded deterministically per row: the
  same state always speaks the same words, and consecutive rows in one
  band, whose numbers moved, draw different phrases — identical verbatim
  strings across many rows stop reading generated. No language model, no
  wall clock.

  The phrase bank's special voices select the same way. The morning rows
  compose the waking prose from what yesterday did to the legs — the
  descent's soreness, the marches already in them, the fresh-and-fed
  all-clear — one thought per morning, and nothing trails: the wake is
  rest, and the wind's channel is silent. The slots guard a first
  morning: no yesterday, no descent and no march named; the sleep row
  and the next 06:00 row carry the same line. The tank-out drops to a slow walk
  speak the out of fuel in feeling's words ("the legs have gone hollow —
  a slow walk"). The wrecked composite weaves a wrecked day into one
  sentence ("wrecked — everything aches, legs like lead, breathing
  hard"). The bank's phrasings are UI copy, reviewed as a design
  artifact.

  The capability line names a body part only when one of its components
  bottoms out at its table's worst band, and never repeats the legs'
  line — the Legs column carries it; the higher bands' part words
  belong to the per-group status lines. The night's sleep row renders
  one felt statement — the morning line the next 06:00 row opens with —
  and nothing else, so no second quantity reads against the line. The
  diary's food cell shows the meal on its hour — the first of the block
  it was packed into — and the hours after read as an em-dash, so a
  repeated meal text never reads as a claim the character ate it four
  times.

## Baseline capacities

`Energy` defines the reference survivor's baseline physiological constants:

- `Vo2maxMlPerKgMin` (`42.0` ml/kg/min, yielding `Vo2maxWatts` ≈ 1,170 W at the
  80 kg reference `MassKg`), `CriticalPowerFreshWatts` (`0.70 × Vo2maxWatts` ≈
  819 W), `GlycogenStoreG` (200 g working-muscle glycogen), `StrengthFreshPct`
  (100% fresh max per muscle group), `CpChoLossFrac` (0.15 substrate depletion
  ceiling on critical power), and `EimdCostFrac` (0.13 downhill running-economy
  slope, saturating at `EimdCostMaxFrac` = 0.07).
- Live effective capacities (`EffectiveVo2maxWatts`, `CriticalPowerWatts`, and
  per-group sustainable limits) scale dynamically from these baselines by lean
  body mass (`LeanMassKg / 68 kg`), muscle-group strength, EIMD, substrate,
  circadian phase, thermal/hydration strain (`vitals-systems-design.md`), and
  acute hypobaric altitude scaling of `VO2max` and `CriticalPower` above
  ~1,500 m ASL (`body-design.md`, `vitals-systems-design.md`).
- Capacities = what the body *can* do under current physiology and altitude;
  stores = what it *has right now*.

## Sleep

- Sleep dilates the clock 20× and integrates every physiological process —
  reserves (at resting recovery margin), glycogen refuel, strength-pool
  clearing, muscle damage healing, thermoregulation (with +1.15 clo curled
  bedding insulation), hydration, and cardio — smoothly on the dilated world
  clock. Nothing snaps instantaneously on waking.

## Inputs the system consumes

Signals the model needs from the shell, handed to `Perform` in the
`SimContext` and the act records:

- Surface type underfoot — from the world system.
- Fuel availability — from the intake/matter system, as the fuel
  fraction the refuel rates scale by.
- Sleep state — from the sleep system.
- Time of day — from the world clock.
- The act itself — its asked pace, its grade, the mass on the pack or
  in the hand, the ladder's vertical rate — is the act record's own
  fields, named per act. The body lowers each act onto its force demands
  and metabolic watts itself; the shell names the act, never the demand.
