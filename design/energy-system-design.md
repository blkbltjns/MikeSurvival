# Energy System — Design

The energy system turns fuel and oxygen into force, and puts a cost on every
effort against the body's real limits. Its finite anaerobic reserves sit per
muscle group, and its carbohydrate fuel store is shared.

## Typed unit values

Every physical quantity stored, passed, or returned in `src/MikeSurvival.Model`
carries its unit of measure as a `[Unit]` struct defined in
`src/MikeSurvival.Units/Units.cs` (under `namespace MikeSurvival.Model`).

- **Base SI units (`[BaseUnit]`):** `Meter` and `Second`, plus validated
  domain constructors on every quantity type (`MassKg.Kg`, `LoadKg.Kg`,
  `AreaM2.SquareMeters`, `TempC.C`, `PowerW.W`, `SpeedMps.Mps`,
  `ReserveTankPct.Pct`, `MuscleDamagePct.Pct`, `BreathingRatePerMin.BreathsPerMin`,
  `RateBpm.Bpm` for heart rate only, and domain structs across physiology,
  hydrology, weather, geology, and ecohydrology).
- **Dimensionless `Fraction`:** Plain dimensionless figures (exponents,
  intensity ratios, interpolation table coefficients, share fractions) enter
  through `Fraction.Of(...)`. Physics equations compose through typed operators
  (`SpeedMps * WorldSeconds -> Meter`, `Meter * Meter -> AreaM2`,
  `PowerW * WorldHours -> EnergyJ`, `VolumeM3 * DensityKgPerM3 -> MassKg`) and
  read dimensionless values via unit-named conversion methods (`Seconds()`,
  `Days()`, `Meters()`, `Kg()`, `Percent()`, `Liters()`, `LitersPerHour()`,
  `Factor()`, `Ratio()`) returning `Fraction`, then reconstruct typed results
  through the matching static factory. Methods named `To<Unit>()` always return
  a `[Unit]` struct.
- **Strict encapsulation and boundary unwrapping:** Every `[Unit]` struct hides
  its internal numeric `Value` (`NoUnitTypeExposesItsRawValue`), and
  `MikeSurvival.Units` has no `InternalsVisibleTo` grants. Inside
  `src/MikeSurvival.Model/`, bare `double` and `float` declarations and
  `.ToDisplayDouble()` calls are prohibited and enforced at compile time by
  `MSU001` and at test time by `ContractGateTests`
  (`NoModelMemberDeclaresABareDouble`,
  `ModelPhysicsFilesDoNotCallToDisplayDouble`,
  `ToSerializedNumberAppearsOnlyInSaveCodec`) and `UnitTypeContractTests`
  (`WatershedAndEcohydrologyUnitsComposeDimensionally`). UI, shell, and harness boundary
  code in `godot/` and `harness/` unwraps via `Fraction.ToDisplayDouble()`;
  persistence unwraps exclusively through `Fraction.ToSerializedNumber()` in
  `Persistence/SaveCodec.cs`.
- **Deterministic comparisons and exact extrema:** Arithmetic preserves exact
  operand order. `Fraction` uses exact IEEE-754 comparisons. Fixed-scale
  physical quantity types use bounded 6-digit or 9-digit rounded comparisons
  (falling back to exact IEEE-754 above `4,500,000` or `4,500,000,000`) so
  floating-point rounding noise never flips a threshold, while `Min`, `Max`,
  and `LimitTo` always compare exact raw values so extrema are lossless and
  monotonic. Factories reject `NaN`, infinities, and out-of-domain inputs.

## Terminology — scientific terms to model terms

| Scientific term | Model term | Plain definition |
|---|---|---|
| Anaerobic work capacity above critical power (W′) | `ReserveLegsPct`, `ReserveArmsPct`, `ReserveBackPct` | Each muscle group holds its own finite metabolic reserve behind all-out effort — legs 44.2 kJ, arms 20 kJ, back 8 kJ (converted from 13 kJ mechanical ergometer W′ at human gross muscular efficiency $\eta \approx 0.25$; Burnley, Davison & Baker 2011 measured whole-body mechanical W′ = 16.0 ± 4.8 kJ → ~64 kJ metabolic; legs hold their 0.85 locomotion share of 52 kJ so time-to-exhaustion at any above-critical-power pace equals $52\text{ kJ}/(P - \text{CP})$). Empties in ~87 s at 121% VO₂max; refills in minutes below critical power. Drains only from its own group's work. |
| Biphasic reconstitution (Ferguson 2010) | `ReserveRefillFastLegsPct`, `ReserveRefillSlowLegsPct` (and the arms and back pair) | Each group's reserve deficit splits 30/70 between a fast-closing share ($\tau \approx 45\text{ s}$) and a slow-closing share ($\tau \approx 550\text{ s}$) — fitted parameters reproducing Ferguson et al. (2010): 37% back at 2 min, 65% at 6 min, 86% at 15 min ($t_{1/2} \approx 234\text{ s}$; the fit reproduces 41.6 / 63.6 / 86.4%). |
| Phosphocreatine (PCr) | (component of fast refill) | The instant chemical reserve that rebuilds ATP without oxygen for the first seconds of all-out effort; rebuilt using oxygen within minutes. |
| Muscle glycogen | `GlycogenStorePct` | 800 kcal of stored carbohydrate — 200 g of working-muscle glycogen — shared whole-body fuel for sustained work (baseline concentration 75–102 mmol/kg wet weight, Solem, Clauss & Jensen 2025; 12–15 kg working muscle gives 156–240 g; whole-body muscle glycogen runs 300–500 g). Full digestion, carbohydrate sparing, protein gluconeogenesis (up to 75% across the 55-point span from 20%), and fasted Cori recovery rules live in [vitals-systems-design.md](vitals-systems-design.md). |
| Downhill muscle damage (exercise-induced muscle damage) | `MuscleDamagePct` | Microtears and temporary force loss from eccentric (braking) downhill work. A legs-only condition: walking downhill raises rectus femoris activation to 310% and vastus medialis to 246% of level walking while medial gastrocnemius falls (Franz & Kram 2012); maximal voluntary contraction (MVC) loss runs −14% to −55% across 37 studies (Bontemps et al. 2020), recovering over 4–5 days (modeled by a 32 h monophasic decay). At matched 60% VO₂max, creatine kinase is unchanged after uphill walking and +207% at 24 h after downhill (Pokora et al. 2014). Cuts legs' refill cap and critical power while present, and drives the legs' sore felt component. |
| Eccentric loading | (described in place) | Muscle working while lengthening — braking, lowering, walking downhill. Cheap in energy, hard on fibers. |
| Critical power (sustainable power limit) | `CriticalPowerWatts` | The highest effort the body can hold indefinitely without draining anaerobic reserve; ≈ 819 W for the 80 kg reference (`0.70 × Vo2maxWatts`, inside the published 60–80% band; Poole et al. 2016). Scales with the working group's strength and altitude. |
| Below / above critical power | (described in place) | Below critical power: sustainable, burns glycogen and fat only. Above it: also drains the working group's anaerobic reserve. |
| VO₂max (maximal aerobic power) | `Vo2maxMlPerKgMin` | The body's maximum oxygen-powered output — the aerobic ceiling; ≈ 1,170 W for the reference. The 42 mL/kg/min reference sits mid-band in untrained-male norms of 35–48 mL/kg/min at ages 18–30 (Shvartz & Reibold 1990). |
| Carbohydrate crossover | (described in place) | The exercise intensity where fuel use shifts from mostly fat to mostly carbohydrate. Tables anchor to van Loon et al. (2001) at 44, 57, and 72% VO₂max: total carbohydrate 46, 51, and 76% of energy, muscle glycogen 35, 38, and 58% of energy (~76% of oxidized carbohydrate). The easy end (25% VO₂max) and ceiling are design choices following Romijn et al. (1993). |
| Circadian rhythm | `BodyRhythm` | Daily internal performance rhythm: ±5%, peak ~17:00, trough ~05:00 (published daily swing runs 2–10%, peaking 16:00–20:00; Douglas, Hesketh & Esser 2020). |
| Pandolf (1977) / Minetti (2002) | (described in place) | Published equations for walking and running energy cost; the model selects whichever is cheaper at the current speed and grade. On descents ($g < 0$), walking switches continuously at 0% grade to Minetti's (2002) walking polynomial so downhill cost never goes negative and soft terrain always stays costlier than hard ground. Soft surfaces ramp a load-sinkage penalty across terrain multipliers `1.25–1.64` (reaching full penalty at `>= 1.64`, unless `SimContext.OverrideTerrainIncludesLoadSinkage` is true); loaded running adds a bounce penalty. |
| Repeated-bout effect | `(1 − E/200)` | Prior downhill damage halves subsequent damage over 3–6 weeks (16.5% vs. 8.4%, Khassetarash et al. 2022; McHugh 2003). |
| Time constant ($\tau$) | (described in place) | Characteristic time of exponential change: after one $\tau$, ~63% of the change has occurred. |
| Neuromuscular fatigue | `StrengthLevelLegsPct`, `StrengthLevelArmsPct`, `StrengthLevelBackPct` | Current force capacity of a muscle group as a percent of fresh maximal voluntary contraction (MVC). Falls under heavy muscular force and recovers over hours. |
| Perfusion threshold | (described in place) | Sustained demand below ~10% of max keeps pace with blood flow (Sjøgaard 1988); at higher sustained intensities tissue oxygenation falls to about a third of rest at maximal effort (McNeil 2015). Even 5% MVC for an hour costs 12% maximal force (Sjøgaard 1986). The modeled drain floor at 12% of max sits at the shallow end of published asymptotes (6.1–15% MVC) [D]. |
| Non-local muscle fatigue | (described in place) | Exhausting one muscle group temporarily reduces other groups' usable endurance (−38% to −49% immediately after exhaustive work, clearing within ~15 min; Amann 2013) without draining their underlying reserve or strength. |

## The muscle groups

The body's state consists of three muscle groups — **legs**, **arms**, and
**back** — each a first-class object (`MuscleGroup`), alongside the shared
carbohydrate fuel store (`GlycogenStore`), which owns `StorePct`, burn/refuel
transitions, and `IsAtMuscleFloor`. Each subsystem owns its state and
transitions; `BodyState` owns cross-group orchestration in the tick's fixed
order.

Each `MuscleGroup` owns its anaerobic reserve, biphasic refill pools, three
strength-deficit pools, coupling countdown, and structured felt read
(`DescribeFelt` returning the 3-field `FeltAnswer(Breath, Muscle, Sore)`):

- **Breath** comes from the group's above-limit drain rate on the last tick
  (effort above that group's sustainable power limit, silent at rest, in sleep,
  and at or below the limit), capped by live respiratory rate (`< 36`, `< 45`,
  and `< 51` breaths/min prevent severe breathlessness phrasing when actual
  ventilation is still moderate).
- **Muscle** comes from the group's strength (`StrengthPct`) — and for legs,
  the worst of strength, glycogen reserve (`ReserveBands`), and walked hours
  since sleep (`DayBands`).
- **Sore** comes from downhill muscle damage (`MuscleDamagePct`) for legs;
  arms and back accrue no downhill damage and always read zero.

Intra-group transitions run `ApplyReserveDrain`, `StepReserve`,
`ApplyStrengthLoss`, `StepStrength`, and `StepCoupling`. Exhaustion carries no
stored flag: it is read directly from whether `ReservePct <= 2%`.

`BodyState` holds the three groups and owns what crosses between them:
metabolic watt allocation by activity type, force-demand routing, per-group
reserve ceilings (from shared glycogen and leg damage), cross-group coupling
penalties, whole-body aggregates, cloning, and persistence. `GroupKind`
identifies legs, arms, and back. These state types are internal to
`MikeSurvival.Model` and read by tests and harness (via `InternalsVisibleTo`).

## Where the laws live

- `MuscleGroup` owns the strength yield, build-up premium, hourly loss, and
  intra-group recovery laws.
- `Gait` owns the walking and running energy-cost curves, the terrain surface
  table, and locomotion cost queries.
- `GlycogenStore` owns substrate crossover interpolation (`Interpolate`),
  muscle glycogen burn, and refuel transitions.
- `Demand` owns the force-demand tables and activity classes.
- `BodyRhythm` owns the circadian performance rhythm.
- `BodyState` owns ambient food supply scaling (`FuelFactor`) and cross-group
  solves (watt split, sustainable limits, pace caps, and demand routing).
- `Energy` holds the constants surface: published coefficients with citations,
  lookup tables, reference body mass (`Energy.ReferenceBodyMassKg = 80 kg`),
  reserve sizes, and the VO₂-to-watts conversion.

## The body's public API

The model's public surface is `Body`. The internal state machinery
(`BodyState`, `MuscleGroup`, `GlycogenStore`) stays internal to
`MikeSurvival.Model` and is accessed by tests and harness via
`InternalsVisibleTo`.

Callers drive `Body` through overloaded `Perform` methods, one immutable record
per act:

- **Timed physical acts** (advance `WorldHours`):
  - `Stand` — resting upright or asleep.
  - `Walk(AskedPaceMps, GradePct, PackKg)` and `March(AskedPaceMps, GradePct, PackKg)` — locomotion with an optional pack (`March` is an explicit loaded-march alias sharing the unified locomotion/pack law).
  - `HandCarry(AskedPaceMps, GradePct, CarriedKg, PackKg = default)` — one-hand carry optionally combined with a backpack; at zero or near-zero pace it blends smoothly across `[0, 3 kg]` carried load into a standing sustained grip hold (eliminating any cliff at 1 mg).
- **Zero-time instantaneous acts** (advance no world time):
  - `Jump` — instantaneous 5% impulse on legs' reserve; refused while asleep (`SimContext.Sleeping`), when legs are exhausted, when out of fuel, or when the impulse would cross the 2% exhaustion floor.
  - `Eat(FoodKcal)` — adds a 50/30/20 mixed meal to the stomach; refused above 2,500 kcal stomach capacity.
  - `EatMeal(CarbKcal, FatKcal, ProteinKcal, WaterL, SodiumMassKg)` — adds an explicit macro meal with optional fluid and sodium.
  - `Drink(WaterL, SodiumMassKg)` — adds fluid and optional sodium to the stomach; refused above 1.2 L stomach fluid capacity.

Every timed `Perform` call takes `SimContext`:

- `SurfaceName` — ground surface key (default `"grass"`; unknown keys fall back to `"road"`).
- `FoodFraction` — ambient food availability scaling refuel and recovery when not tracking real stomach meals.
- `AmbientHydration` — whether hydration relaxes ambiently or strictly via `Drink` / `EatMeal`.
- `Sleeping` — whether the survivor is asleep.
- `HourOfDay` — nullable clock hour for circadian rhythm (`null` = circadian-neutral).
- `Environment` — `EnvironmentState` carrying air temperature, wind, humidity, solar radiation, precipitation, elevation ASL, and station pressure.
- `OverrideTerrainMultiplier` — optional dynamic terrain cost multiplier (e.g., 3D Rockies snow sinkage from [weather-design.md](weather-design.md) §7).
- `OverrideMaxSpeedMps` — optional dynamic kinematic speed ceiling (e.g., deep-snow leg extraction).
- `OverrideTerrainIncludesLoadSinkage` — boolean telling `Gait` not to apply the generic soft-terrain load-sinkage penalty a second time when `OverrideTerrainMultiplier` already incorporates load-dependent boot sinkage (`true` in `TerrainWorld` snow).

`Perform` returns `PerformResult` (whether performed, plain-English refusal
reason `"too fatigued right now: ..."` / `"too fatigued for: ..."` when
refused, credited speed, and tick `Snapshot`). Refused acts advance no world
time and change no state; acts at or below the 12% strength floor stay
available at any strength.

`GetStatus()` returns composite felt status: deterministic band-based plain
words per muscle group (`LegsFelt`, `ArmsFelt`, `BackFelt` — with limb words
kept breath-free so arms/back lines never leak breathing clauses), `Hunger`,
`OutOfFuel`, exhaustion wording, heaviest one-hand carry mass, capability
line, and vital status/feel fields from [vitals-systems-design.md](vitals-systems-design.md).
Persistence uses public `ToDictionary()` and `FromDictionary(...)`.

## Tracked state

Persisted per character, integrating 1:1 on the world clock:

- **Anaerobic reserve (`ReserveLegsPct`, `ReserveArmsPct`, `ReserveBackPct`):**
  Short-term metabolic reserve above critical power (legs 44.2 kJ, arms 20 kJ,
  back 8 kJ; whole-body metabolic W′ = 52 kJ from 13 kJ mechanical W′ at
  $\eta = 0.25$). Starts at 100%, never refills past the group ceiling. Drains
  at `100 · (effort − limit)` J/s divided by tank joules. Refills below the
  limit proportionally to `(limit − effort) / limit` (Skiba et al. 2012).
- **Refill pools (`ReserveRefillFast*Pct`, `ReserveRefillSlow*Pct`):**
  Deficit split 30/70 between fast ($\tau \approx 45\text{ s}$) and slow
  ($\tau \approx 550\text{ s}$) oxidative pools (Ferguson 2010), independent of
  glycogen level.
- **Strength (`StrengthPoolPctOf(group, pool)`):** Three persisted deficit
  pools per group (fast $\tau = 9\text{ min}$, mid $\tau = 45\text{ min}$, slow
  $\tau = 42\text{ h}$). `StrengthPct = 100 − (Fast + Middle + Slow)`. Acute
  fast and mid pools recover continuously at rest regardless of stomach
  contents; structural slow-pool repair scales continuously with energy
  availability (floored at 0.35 so fasting overnight slows repair without
  freezing it) [D].
- **Coupling (`CouplingArmedOf`, `CouplingTimerMinOf`):** Armed flag and
  15-min countdown per drained source group.
- **Exhaustion (`Exhausted`):** Computed directly as `ReservePct <= 2%`. While
  exhausted, locomotion caps at the fastest pace sustainable at 100% of that
  group's current sustainable limit (Poole 2016).
- **Glycogen store (`GlycogenStorePct`):** Shared whole-body working-muscle
  glycogen (200 g / 800 kcal). Drains from combined activity + shivering watts
  scaled to `EffectiveVo2maxWatts`, tapering exponentially below 20% toward a
  5% structural floor; refuels at rest or asleep (when active exercise is
  absent and shivering $< 30\text{ W}$) from dietary carbohydrate, protein
  gluconeogenesis (75% ceiling across the 55-point span from 20%), and slow
  fasted Cori recovery (35% ceiling) in real-food mode — see
  [vitals-systems-design.md](vitals-systems-design.md) — or at
  `AwakeGlycogenPctPerHour` (2.5%/h) / `SleepGlycogenPctPerHour` (7.0%/h) in
  ambient-fed mode.
- **Downhill muscle damage (`MuscleDamagePct`):** Legs-only eccentric damage
  accruing on descents at `0.45 · (1 + 0.5 · load / mass) · v · |grade|` per
  world hour, damped by repeated-bout protection `(1 − E / 200)`, decaying on a
  32 h $\tau$. Cuts legs' reserve ceiling and critical power, and adds a
  running-economy penalty `0.13 · E` saturating at +7% (Assumpção et al. 2013).

## Computed values

- **Ceiling per group:** Legs: `max(20, min(100, glycogen × (1 − 0.5 · E / 100)))`.
  Arms and back: `max(20, min(100, glycogen))`. The W′ reference figures — the
  819 W critical-power limit and the 52 kJ whole-body / 44.2 kJ legs metabolic
  reserve (from 13 kJ mechanical W′) — were calibrated on fully fueled bodies, so
  the ceiling scales down one-for-one as glycogen depletes [D]. When the
  ceiling drops, reserves ease down toward it.
- **Sustainable power limit per group:** Legs `0.85 × CriticalPowerWatts`
  (696.4 W fresh), arms `130 W` gross metabolic (Dekerle et al. 2002; Nakamura
  et al. 2008), back `160 W` gross metabolic. Scaled by lean mass
  (`LeanMassKg / 68 kg`), substrate availability (quadratic, −15% endpoint),
  thermal/hydration/altitude vitals ([vitals-systems-design.md](vitals-systems-design.md)),
  circadian rhythm (±5%, peak ~17:00), group strength, and (for legs) muscle
  damage (`−0.4 · E / 100`).
- **Cross-group coupling:** Triggered when a group's reserve hits 2% or its
  strength falls to 10%. Cuts other groups' usable reserve by `38%` scaled by
  source mass (legs `1.0`, back `0.6`, arms `0.4`), largest active partner
  first, each additional drained group adding half its penalty, capped at −60%
  (Amann 2013; Laginestra 2021; Johnson 2014). Persists on a 15-min countdown.
  Applies to usable reserve and `Jump` refusal; never reduces MVC strength or
  underlying reserve pools.
- **Hard pace limits** (all active caps intersect via minimum):
  - Peak short-burst ceiling: `1.65 × EffectiveVo2maxWatts`.
  - Low-glycogen taper below 35% toward `0.35 ×` asked pace; out-of-fuel
    (glycogen $\le 20\%$ or liver $\le 5\text{ g}$ with glycogen $< 30\%$) also
    caps whole-body power at `0.42 × EffectiveVo2maxWatts`.
  - Leg-strength taper below 75% down to a `0.45` floor.
  - Exhaustion: fastest sustainable pace at 100% of the exhausted group's limit.
  - Moving hand carry: capped by the minimum of the blended legs, arms, and
    back sustainable limits scaled by the leg-strength taper.
- **Two-curve locomotion:** Pandolf (1977) walking and Minetti (2002) running;
  cheaper curve wins (unloaded crossing ~2.24 m/s, preferred transition ~2.06
  m/s, Hreljac 1993). Effort floors at mass-scaled resting metabolic rate (1
  MET). Soft terrain multipliers ramp load-sinkage smoothly over `[1.25, 1.64]`
  (bypassed when `OverrideTerrainIncludesLoadSinkage` is true).
- **Terrain table (static 1D `Route` basis):** Multipliers scale the movement
  term only (Soule & Goldman 1972 rebased to grass = 1.00 [D]):
  - `road`: `1.00`, max speed `6.0 m/s`
  - `grass`: `1.00`, max speed `5.6 m/s`
  - `dirt`: `1.00`, max speed `5.6 m/s`
  - `gravel`: `1.06` (Kowalsky 2021), max speed `5.4 m/s`
  - `rock` / `stone`: `1.10` [D], max speed `5.8 m/s`
  - `ice`: `1.20` [D] (stabilization coactivation, Whitmore 2016; Koo 2023), max speed `5.8 m/s`
  - `forest`: `1.22` (Soule & Goldman 1972 brush bracket), max speed `4.5 m/s`
  - `mud`: `1.64` (Soule & Goldman 1972 bog rebased), max speed `4.8 m/s`
  - `sand`: `1.91` (Lejeune et al. 1998 rebased), max speed `5.2 m/s`
  - `snow`: `2.50` [D] (15 cm footprint depression, Pandolf, Haisman & Goldman 1976; max speed `5.3 m/s` — used for 1D `Route` scenarios; in 3D Rockies play, `TerrainWorld` overrides this via `SimContext.OverrideTerrainMultiplier` and `OverrideMaxSpeedMps` with dynamic Richmond snow-sinkage physics from [weather-design.md](weather-design.md) §7).
- **Watt allocation (legs / arms / back):** Locomotion (walking, running,
  climbing) `85 / 5 / 10`; hauling and pulling `45 / 30 / 25`; moving hand
  carry blends smoothly across `0–5 kg` carried mass from `85 / 5 / 10` to
  `55 / 20 / 25` (plus grip cost); sustained standing hand carry blends across
  `0–3 kg` carried mass into an arms grip hold (`< 30 W` active exercise does
  not block resting glycogen refuel). Isometric holds cost almost no metabolic
  watts; their cost is force demand and ischemic fatigue scaling.
- **Tick order:** Advance clock → update coupling → compute sustainable limits,
  ceilings, and usable reserves → apply metabolic watts and force demands →
  apply glycogen burn, downhill damage accrual/decay, and refuel → run strength
  and reserve recovery → ease reserves down to ceilings.

## Strength

Each muscle group's strength is a percent of fresh MVC (legs are calibrated to
the knee extensors, arms to grip, back to the back extensors). Strength is a
condition, not a reserve: it falls under force demand and heals on a clock
between the minutes-scale reserve and the days-scale muscle damage.

- **Demand:** Every activity applies a force demand as a percent of fresh max
  (2.1-norm over the movement cycle). Walking leg demand combines the `5%`
  level-walk baseline (Ericson 1986) with the pack-load increment and
  continuous grade increment `gradeAdd = min(15, (|grade| / 15) * 11)` in
  quadrature (uphill or down), giving **`16%` unloaded leg demand at 15%
  grade** (Franz & Kram 2012: rectus femoris 165% and vastus medialis 366% of
  level walking) and saturating at **`20%`** at 25 kg flat (Son 2013) or
  grades `>= 20.5%`. Other reference rows: pulling a 23 kg cart `21%` arms
  (Kao 2015); 20 kg one-hand carry `45%` arms (Seo 2009); 25 kg/hand farmer's
  carry `55%` arms / `15%` back (Ellestad 2024); loaded pack carriage on back
  `16%` back [D]; multi-day field work `13.9%` legs (matching Grenier et al.
  2012: −10.2 ± 3.6% knee-extensor MVC after a 21 h 27–43 kg mission).
  Gait-class cycles use `0.40` of per-stride peak (top of Grimmer 2023's
  22–34% stride-average band) [D].
- **Loss and isometric occlusion:** Below the `12%` floor [D] (Sjøgaard 1986,
  1988; Rohmert 1960; Frey-Law, Looft & Heitsman 2012), demand pays a linear
  trickle of `0.02` points/h per point of demand (`0.24` points/h at `12%`).
  Above `12%`, the superlinear yield runs
  `1200 · ((D/100 − 0.12) / 0.88)^2.12 + 0.24` points/h, multiplied by accrual
  premium $\kappa = 1 + 2.5\,(D/100)^2$ (and `2.2×` for discrete near-maximal
  efforts $\ge 85\%$ [D], cf. Skurvydas 2016). Sustained isometric holds
  (such as standing hand carries) scale fatigue rate by intramuscular occlusion
  `(1 + 1.7 · IsometricFrac)` and shift deficit allocation toward acute pools
  by blending `SlowShare` linearly toward `0.15` (`DynamicSlowShare * (1 − Iso) + 0.15 * Iso`) [D].
  When `Fast + Middle + Slow` would exceed 100%, excess trims from the newly
  added `Slow` dose first (never erasing pre-existing decayed `Slow`), then
  `Middle`, then `Fast`. Walked leg strength loss floors at `1.4` points/h
  integrated in one exponential pass (keeping a 2 h walk under Blacker 2013
  noise and a 10 h day near Grenier 2012's −10% mission loss). Demands above
  current strength are refused at initiation (exempting acts $\le 12\%$ floor)
  and re-checked every tick on sustained holds.
- **Recovery:** Deficit splits across fast ($\tau = 9\text{ min}$), mid
  ($\tau = 45\text{ min}$), and slow ($\tau = 42\text{ h}$) pools. Dynamic
  work interpolates the slow share linearly between two published anchors:
  `0.91` slow at demand `20` (calibrated to Blacker 2010's loaded march: −13%
  acute, −10% at 24 h, cleared 48–72 h; model gives 14.8 / 8.6) and `0.50` slow
  at demand `100` (calibrated to Khassetarash et al. 2022: −16.5% acute,
  resolving by 72 h; Bontemps et al. 2020 puts full recovery at 4–5 days).
  Specifically `slow = 0.91 − 0.005125 · (demand − 20)`, with `55%` of the
  remainder to fast and `45%` to mid, clamped to the calibrated `[20, 100]`
  demand range. (Note: Michaud 2024's intermittent elbow-flexor protocol
  recovers faster than the eccentric bout curve; the model follows the bout
  anchor.)
- **Damage stacking:** Strength deficit (reversible functional impairment) and
  downhill muscle damage (structural 32 h repair) stack as distinct processes
  on leg performance after descents.
- **Felt components and diary:** Lost force renders through carry limits and
  refusals, while felt words describe sensation. `MuscleGroup.DescribeFelt`
  returns the 3-field `FeltAnswer(Breath, Muscle, Sore)` from fixed lookup
  tables (thresholds are rendering choices [D]):
  - **Breath** (above-limit drain watts, silent at rest/sleep/sub-limit, capped
    by live breathing rate `< 36 / 45 / 51` breaths/min): unremarked `< 20 W`,
    `"breathing hard"` `>= 20 W`, `"gasping — can't get enough air"` `>= 80 W`,
    `"breathless — can't fill the lungs"` `>= 180 W`, `"starved of air — every
    breath burns"` `>= 320 W`.
  - **Muscle** (`StrengthPct`): `"strong"` `93–100`, `"heavy"` `75–93`,
    `"legs like lead"` `60–75`, `"spent — nothing left in them"` `< 60`.
    For legs, `DescribeFelt` combines strength with two additional leg-only
    lookup tables — **Reserve** (`GlycogenStorePct`: silent `>= 70%`, tired
    `40–70%`, heavy and worn `20–40%`, running on nothing `< 20%` [D]) and
    **Day** (walked hours since sleep: silent `< 6 h`, feeling the miles
    `6–8 h`, heavy from miles `8–10 h`, worn through `10+ h` [D]) — taking the
    worst band for the muscle component.
  - **Sore** (`MuscleDamagePct`, legs only): unremarked `< 3%`, `"a dull ache"`
    `3–8%`, `"sore — aching with every step"` `8–15%`, `"wrecked — everything
    aches"` `15%+`.

  **Hunger** is a separate status field (outside the muscle-group felt
  components) defined canonically in
  [vitals-systems-design.md](vitals-systems-design.md).

  `FeltProse` renders `FeltAnswer` deterministically from band indices alone —
  one stable plain-English phrase per band combination with zero float-hash
  flickering between ticks. The worst component leads; arms and back lines stay
  breath-free (`"the grip is like lead"`, `"the back is spent — nothing left in
  it"`). All-clear reads `"legs feel fresh and strong"`; out-of-fuel slow-walk
  reads `"the legs have gone hollow — a slow walk"`.

## Baseline capacities

`Energy` defines the reference survivor's baseline constants:
`Vo2maxMlPerKgMin = 42.0` (~1,170 W at `Energy.ReferenceBodyMassKg = 80 kg`),
`CriticalPowerFreshWatts = 0.70 × Vo2maxWatts` (~819 W),
`GlycogenStoreMassG = 200 g`, `StrengthFreshPct = 100%`, `CriticalPowerGlycogenLossFrac = 0.15`,
and downhill running-economy slope `0.13` saturating at `+7%`. Live effective
capacities scale dynamically with lean mass, group strength, muscle damage,
substrate, circadian rhythm, thermal/hydration strain, and high-altitude
low-oxygen air ([vitals-systems-design.md](vitals-systems-design.md)).

## Sleep

Sleep runs wall-clock playback fast-forward (`SleepTimeMultiplier = 20×`) so a
night passes without real-time waiting, while every physiological equation —
reserves, glycogen refuel, strength-pool clearing, muscle damage healing,
thermoregulation (+1.15 clo curled bedding insulation), hydration, and
cardiovascular kinetics — integrates strictly 1:1 on simulated world time
([world-design.md](world-design.md)). Nothing snaps instantaneously on waking.
