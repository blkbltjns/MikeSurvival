# Vitals Systems — Design

Food digestion and multi-day energy balance, thermoregulation and clothing,
hydration and sodium balance, and cardiovascular readouts run inside
`MikeSurvival.Model` on the same 1:1 world clock as the musculature and
glycogen store. All literature citations and constant tags live in
`docs/research/nutrition-thermal-hydration-review.md`.

## Typed units

The vitals subsystems use physical-dimension quantity types from
`MikeSurvival.Units`:

- `VolumeL` — fluid volumes in liters (total body water, stomach fluid, drinks,
  sweat, urine, respiratory and metabolic water).
- `TempC` and `TempDeltaC` — temperatures and temperature differences in
  degrees Celsius (ambient air, core, skin, offsets).
- `SoluteMmol` and `ConcentrationMmolL` — electrolyte totals in mmol and
  concentrations in mmol/L (blood and sweat sodium).
- `RateBpm` — heart rate in beats per minute (heart rate only).
- `BreathingRatePerMin` — respiratory frequency in breaths per minute.
- `PressureKpa` — standard-atmosphere altitude station pressure in kilopascals
  (`~75.6 kPa` at `2,400 m` down to `~60.1 kPa` at `4,200 m` above sea level
  (ASL)).
- `Meter`, `MassKg`, `MassG`, `EnergyKcal`, `PowerW`, `SpeedMps`,
  `ThermalInsulationClo`, `WorldHours`, `WorldSeconds`, and `Fraction` — shared
  across the model.

## Nutrition and multi-day energy balance

`NutritionStore` owns macro-aware stomach compartments (`StomachCarbKcal`,
`StomachFatKcal`, `StomachProteinKcal`), liver glycogen (`LiverGlycogenMassG`,
capacity 100 g), fat mass (`FatMassKg`, baseline 12.0 kg, essential floor
3.2 kg), and fat-free lean mass (`LeanMassKg`, baseline 68.0 kg, survival floor
45.0 kg).

- **Acts:** `Eat(FoodKcal)` adds a 50/30/20 carbohydrate/fat/protein mixed
  meal; `EatMeal(CarbKcal, FatKcal, ProteinKcal, WaterL, SodiumMassKg)` adds an
  explicit macro meal with optional fluid and sodium. Both refuse if the
  stomach would exceed 2,500 kcal.
- **Gastric emptying:** Stomach macros clear proportionally at the harmonic
  mean of their macro rates (240 / 180 / 135 kcal/h for carbohydrate / protein
  / fat), slowed up to 40% above 70% `EffectiveVo2maxWatts`. Absorbed
  carbohydrate covers blood glucose demand first and spares up to 20% of muscle
  glycogen burn during exercise; at rest or asleep (shivering $< 30\text{ W}$),
  dietary carbohydrate refuels muscle glycogen up to 100%, dietary protein
  gluconeogenesis (protein-to-glucose conversion) refills up to a 75% ceiling
  across the 55-point span from the 20% floor ($\sim 1.5\%/\text{h}$ initial
  rate), and slow fasted Cori/gluconeogenic recovery ($\sim 0.7\%/\text{h}$ up
  to a 35% ceiling) prevents permanent out-of-fuel lockout (fat never converts
  directly to muscle glycogen).
- **Liver glycogen:** Integrated by exact exponential ODE; replenished by
  absorbed dietary carbohydrate remaining after muscle refill and by dietary
  protein/glycerol gluconeogenesis (capped at $6.0\text{ g/h}$ and a $65\text{ g}$
  liver ceiling); drained by $\max(\text{brain glucose rate}, \text{blood exercise carbohydrate rate})$
  so exercise never double-counts basal brain glucose (5.0 g/h fed, tapering to
  1.7 g/h in ketotic fasting).
- **Tissue balance:** First-law energy accounting pays any shortfall from fat
  and lean mass using the Forbes–Hall partitioning equation
  ($C = 10.4\text{ kg}$, $\rho_F = 9{,}440\text{ kcal/kg}$,
  $\rho_L = 1{,}815\text{ kcal/kg}$) bounded by human maximal fat oxidation
  ($7.8\text{ mg/kg fat-free mass/min}$, Venables et al. 2005, tapering smoothly
  via $\sqrt{\text{reserve fraction}}$ as fat nears the 3.2 kg essential floor).
  Caloric surpluses with dietary protein restore depleted lean mass symmetrically
  along Forbes–Hall, bounded by a dietary protein-to-lean synthesis cap [D],
  before storing the remainder as fat. Basal metabolic rate scales with
  organ/lean vs. fat tissue weights (97% lean / 3% fat; Wang et al. 2010).
- **Coupled outputs:** Substrate oxidation generates metabolic water
  ($0.12\text{ mL/kcal}$) and digestion heat (thermic effect of food, $10\%$ of
  absorbed energy). Dynamic `BodyMassKg` updates from fat mass, lean mass, total
  body water delta, glycogen-bound water ($3\text{ g H}_2\text{O/g glycogen}$),
  and stomach fluid plus stomach food mass. Lean mass scales `FreshVo2maxWatts`
  and `CriticalPowerWatts`.

## Thermoregulation, clothing, and environment

- **`EnvironmentState`** carries `AmbientTempC`, `WindSpeedMps`,
  `RelativeHumidityFrac`, `SolarRadiationWPerM2`, `PrecipitationFrac`,
  `ElevationAslMeters` (`Meter`, true-scale Colorado Front Range Rockies
  terrain `~2,450–4,450 m` ASL above `ValleyDatumAslMeters = 2,400 m`), and
  `StationPressureKpa` (`PressureKpa`, derived via standard-atmosphere altitude
  pressure from elevation ASL — `~75.6 kPa` at `2,400 m` down to `~60.1 kPa` at
  `4,200 m`, relative to standard sea-level pressure
  $P_0 = 101.325\ \text{kPa}$).
- **`ClothingState`** carries `DryInsulationClo`, `WindproofFrac`,
  `WaterproofFrac`, and live `WetnessFrac`. Effective insulation
  (`ThermalState.EffectiveInsulationNow`) degrades with relative air speed
  (wind plus walking bellows pumping) and clothing wetness (up to 65% cut when
  soaked, floored at 0 clo when naked); $f_{cl} = 1 + 0.31\cdot\text{clo}$.
  Rain and unevaporated sweat wet clothing (conserved against a 1.8 L garment
  water capacity, Havenith et al. 1999); outer drying follows ISO 7933
  Lewis-relation evaporative flux across mid-garment plus air-layer resistance
  (gated on having clothing, zero at 100% relative humidity, suppressed during
  rain, and ice-sublimation limited below 0 °C).
- **`ThermalState`** solves a two-node core/skin heat balance with Gagge's
  (1971) dynamic vasoconstricted shell mass fraction $\alpha$ entering the
  core/skin thermal capacitances only — with no convective core-to-skin mass
  transfer — ($\alpha = 0.0418 + 0.745 / (\text{skin blood flow} + 0.585)$,
  clamped $[0.10, 0.35]$, $c_b = 3{,}470\text{ J/(kg}\cdot\text{K)}$, dynamic
  DuBois body surface area
  $A_d = 1.98 \cdot (\max(\text{BodyMassKg}, 20\text{ kg}) / 80\text{ kg})^{0.425}\text{ m}^2$,
  basal core heat from `NutritionStore.BasalWatts(sleeping)`, upright solar
  factor $0.22$ awake / $0$ asleep, sleeping bedding bonus $+1.15\text{ clo}$)
  and an unconditionally stable 2×2 implicit substep ($\le 30\text{ s}$, up to
  1,440 substeps/call):
  - **Venous muscle-heat lag (`MuscleHeatBufferJ`):** Exercise heat routes
    through a 180 s skeletal-muscle-to-core venous lag buffer
    (`MuscleHeatBufferJ`, persisted at `CurrentSaveVersion` in [dev-plan.md#format-versions](dev-plan.md#format-versions)) before entering
    the core node.
  - Metabolic heat equals total metabolic watts minus signed external mechanical
    work (positive uphill leaves the body; negative downhill braking dissipates
    as extra muscle heat).
  - Respiratory sensible and latent losses follow Fanger/Gagge ($0.0014$ and
    $0.0173$ coefficients on gross metabolic power inside each substep), scaled
    by air density $(P / P_0)$, and feed respiratory water loss to
    `HydrationState`.
  - **High-altitude barometric heat exchange:** Thin alpine air scales the
    convective heat transfer coefficient as
    $h_c(P) = h_{c,0}\cdot(P / P_0)^{0.55}$ and raises the Lewis evaporative
    relation inversely with station pressure as
    $L_R(P) = 16.5\cdot(P_0 / P)\ \text{K kPa}^{-1}$, boosting maximum
    evaporative capacity $E_{\max}$ in dry high-altitude air while reducing
    convective transfer and air-density respiratory heat loss.
  - Core-to-skin conductance combines passive tissue conductance
    ($5.28\text{ W/(m}^2\cdot\text{K)}$), active skin blood flow
    ($6.3\text{ L/(m}^2\cdot\text{h)}$ basal, vasodilation coefficient $120$,
    vasoconstriction coefficient $0.5$, capped at 90), and shivering muscle
    shell perfusion ($0.032\text{ W/K}$ per W of shivering, with shivering heat
    split 65% core / 35% peripheral shell).
  - Regulatory sweating follows $380\text{ g/(m}^2\cdot\text{h}\cdot\text{K)}$
    (Nadel et al. 1971 / Gagge 1986 exercise band) capped at 1.5 L/h and limited
    in cooling by ambient $E_{\max}$ (Lewis relation, humidity, wind, and
    clothing vapor permeability); insensible skin diffusion acts only on the
    unsweated fraction $0.06\cdot\max(0, E_{\max} - E_{\text{sweat}})$.
  - Shivering combines peripheral cold-receptor drive below 28.8 °C skin awake
    (27.8 °C asleep; strictly inhibited whenever core $\ge$ circadian `SetCore`)
    with Gagge's multiplicative core–skin cold drive ($19.4\text{ W/(m}^2\cdot\text{K}^2)$
    below `SetCore - 0.55 °C`), capped to 430 W before applying hypothermia
    central nervous system failure (32.5 °C to 30.5 °C), out-of-fuel attenuation
    (0.55×), and dynamic exercise inhibition (> 220 W, Hong & Nadel 1979)
    identically in both `ShiveringWattsNow` and `ThermalState.Step`.
- **Effects and wake interrupts:** Core temperature above 38.2 °C or below
  35.5 °C cuts sustainable aerobic power and walking pace; cold skin/core
  reduces one-hand grip carry capacity. `World` wakes a sleeping survivor when
  core temperature crosses 35.5 °C (cold), shivering reaches 80 W, or core
  temperature crosses 39.0 °C (heat).

## Hydration and sodium balance

`HydrationState` tracks `TotalBodyWaterL` (baseline 48.0 L), effective osmotic
`TotalSodiumMmol` (baseline 6,720 mmol, blood sodium $[\text{Na}^+] = 140\text{ mmol/L}$),
stomach fluid (`GutWaterL`, `GutSodiumMmol`), and reference tissue masses
`ReferenceLeanMassKg` (initial 68.0 kg) and `ReferenceFatMassKg` (initial 12.0 kg).
Dynamic normally hydrated targets scale with lean mass:
$\text{NormalBodyWaterLiters} = 48.0\text{ L} \cdot \max(\text{ReferenceLeanMassKg}, 20\text{ kg}) / 68.0\text{ kg}$
and $\text{NormalSodiumMmol} = 140\text{ mmol/L} \cdot \text{NormalBodyWaterLiters}$.
During lean mass changes, tissue water ($48/68\text{ L/kg fat-free mass}$) and
isotonic exchangeable cation ($140\text{ mmol/L}$) are released or absorbed
evenly per 5-minute substep so blood $[\text{Na}^+]$ remains invariant, and
`BodyState.RecomputeDynamicMass` computes
`WaterDeltaKg = TotalBodyWaterL - NormalBodyWaterLiters` without double-counting
tissue water loss.

- **`Drink(WaterL, SodiumMassKg)`** adds fluid and sodium to the stomach,
  refused above 1.2 L stomach capacity, and raises `ThirstReliefFrac`
  (mouth/throat and stomach pre-absorptive thirst relief, $\tau = 1.25\text{ h}$).
  Intestinal absorption caps at 1.0 L/h.
- **Losses and gains:** Sweat removes water and sodium (40 mmol/L); respiratory
  and insensible losses remove pure water; urine (substepped at $\le 5\text{ min}$)
  adapts from obligatory minimum (0.021 L/h) under dehydration up to free-water
  high-volume urination (0.60 L/h) only when normally hydrated or overhydrated
  (low-volume antidiuretic hormone (AVP) overrides low-sodium water excretion
  past 1.5% dehydration, with kidney sodium conservation down to 2 mmol/L).
  Kidney `VolumeGate` scales as $0.025 \cdot \text{NormalBodyWaterLiters}$
  ($1.2\text{ L}$ at $48.0\text{ L}$), and water/sodium clamp bounds scale with
  $\text{NormalBodyWaterLiters} / 48.0\text{ L}$. Dry-meal stomach sodium
  absorbs independently of `GutWaterL`. Metabolic water adds pure water. When
  `AmbientHydration` is enabled, `ReferenceLeanMassKg` and `ReferenceFatMassKg`
  sync to current body composition and fluid/sodium relax toward dynamic
  `NormalBodyWaterLiters` and `NormalSodiumMmol`.
- **Effects and unified clinical tiers:** Dehydration percent (water deficit
  below `NormalBodyWaterLiters` as a percent of
  $\max(\text{ReferenceLeanMassKg} + \text{ReferenceFatMassKg}, 40\text{ kg})$)
  beyond 2% lowers aerobic ceiling, suppresses sweat past 3%, and contracts
  blood volume ($2.5\times$ fractional total body water loss relative to
  `NormalBodyWaterLiters`). Unified clinical threshold constants shared across
  `ThermalState`, `HydrationState`, `NutritionStore`, and `BodyState.EvaluateVitals`
  govern both low blood sodium (hyponatremia: $\le 134\text{ mmol/L}$ strained,
  $\le 129$ critical, $\le 124$ collapsed) and high blood sodium (hypernatremia:
  $\ge 148\text{ mmol/L}$ strained, $\ge 155$ critical, $\ge 162$ collapsed) as
  well as lean mass depletion ($\le 56 / 50 / 46\text{ kg}$ starvation tiers).

## Cardiovascular readouts, altitude hypoxia, and vital status

`CardioState` integrates three live readouts with exact exponential kinetics
(substepped at $\le 5\text{ s}$ for step-size invariance):

- **Heart rate (`HeartRateBpm`, `RateBpm`):** Bi-exponential cardiac kinetics —
  fast effort/vagal response ($\tau_{\text{rise}} = 30\text{ s}$,
  $\tau_{\text{fall}} = 85\text{ s}$) between resting (60 bpm awake, 52 bpm
  asleep) and max (190 bpm) using `FreshVo2maxWatts` intensity (avoiding
  thermal/dehydration drift double-counting) layered over a slow
  post-exercise oxygen debt (EPOC) recovery tail (`PostExerciseHrTailBpm`, up
  to +52 bpm, $\tau_{\text{on}} = 45\text{ s}$, $\tau_{\text{off}} = 420\text{ s}$,
  coupled to exertion intensity and anaerobic reserve (W′) leg debt measured
  against `CeilingPct(Legs)`), plus thermal drift ($+8.5\text{ bpm}/^\circ\text{C}$
  above 37 °C), awake cold-skin sympathetic drive (up to $+15\text{ bpm}$ below
  30.5 °C skin, fading below 34.5 °C core), dehydration drift ($+5.5\text{ bpm}$
  per % body mass lost), modest long-day drift, and continuous hypothermic
  slowed heart rate below 34.5 °C.
- **Breathing rate (`BreathingRateBreathsPerMin`, `BreathingRatePerMin`):**
  Linear from 14 breaths/min (12 asleep) to 30 breaths/min at the 65% VO₂max
  ventilatory threshold, then steep to 56 breaths/min at VO₂max (Phase II
  ventilatory kinetics: $\tau_{\text{rise}} = 50\text{ s}$,
  $\tau_{\text{fall}} = 65\text{ s}$), anchored from below during recovery by a
  continuous EPOC + anaerobic reserve oxygen-debt ventilatory tail, scaled
  upward by acute high-altitude low-oxygen ventilatory drive at elevation ASL,
  plus awake cold-skin drive (up to $+4\text{ breaths/min}$ below 30.5 °C skin,
  fading below 34.5 °C core), thermal deep rapid breathing above 38 °C, and
  hypothermic slowed breathing ($-4\text{ breaths/min}$ per °C below 33.5 °C
  core).
- **High-altitude low-oxygen air (acute hypobaric hypoxia, `BodyState` &
  `CardioState`):** Above ~1,500 m ASL (`EnvironmentState.ElevationAslMeters`),
  reduced inspired oxygen pressure cuts aerobic capacity (`VO2max` and
  `CriticalPower`) by ~6.5% per 1,000 m (Fulco et al. 1998; Wehrlin & Hallén
  2006) — yielding ~6% loss at the `2,400 m` valley datum and ~18% on `4,200 m`
  alpine ridges. Relative exercise intensity against the altitude-reduced
  aerobic ceiling raises heart rate and accelerates reserve drain, while
  low-oxygen ventilatory drive amplifies `BreathingRateBreathsPerMin` and
  respiratory water loss.
- **Tunnel vision (`TunnelVisionPct`, 0–100):** Rises near maximum aerobic
  intensity (amplified when the legs reserve is low), core temperature above
  39 °C, dehydration above 5%, or blood sodium $< 132$ or $> 150\text{ mmol/L}$
  ($\tau = 25\text{ s}$).
- **`VitalStatus` (`Normal`, `Strained`, `Critical`, `Collapsed`)** and
  plain-English `ThermalFelt`, `HydrationFelt`, `CardioFelt`, `Hunger`, and
  `VitalWarning` fields surface directly on `BodyStatus`. `Hunger` stays silent
  while `StomachFoodKcal > 50 kcal`, reads `"hungry"` at `HoursSinceMeal >= 6 h`
  or `GlycogenStorePct <= 45%`, `"gnawing hunger"` at `LiverGlycogenPct <= 10%`
  and `HoursSinceMeal >= 12 h`, and `"very hungry — weak and hollow"` at
  `GlycogenStorePct <= 25%` or (`LiverGlycogenPct <= 10%` and
  `HoursSinceMeal >= 24 h`). Acute thermal or peak cardiovascular stress
  (core $< 35.5^\circ\text{C}$, shivering $> 100\text{ W}$, core
  $\ge 39.2^\circ\text{C}$, or heart rate $\ge 155\text{ bpm}$) suppresses mild
  and moderate hunger readouts, while severe depletion/starvation remains
  visible.

## Tick order and persistence

Each `Body.TakeStep` runs in fixed order: movement, pace-cap intersection,
metabolic watts, and reserve drain → stomach macro absorption → two-node
enthalpy-conserving thermoregulation (with `MuscleHeatBufferJ` venous lag) and
wet-bulb Lewis-relation clothing wetness → combined muscle + blood carbohydrate
burn (using substep-averaged shivering and dietary carbohydrate sparing) →
exact analytical downhill muscle damage → glycogen refuel (gated off during
shivering), exact piecewise liver glycogen ODE, and Forbes–Hall tissue balance
→ strength and coupling → below-critical-power reserve refill → substepped
fluid and sodium balance → dynamic body mass → substepped heart rate,
breathing, and tunnel vision. `BodyState` persists all physiological and
thermal fields (including `MuscleHeatBufferJ`, `MuscleDamagePct`, and
`PostExerciseHrTailBpm`) at `CurrentSaveVersion` ([dev-plan.md#format-versions](dev-plan.md#format-versions)).
