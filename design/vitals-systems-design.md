# Vitals Systems — Design

Food digestion and multi-day energy balance, thermoregulation and clothing,
hydration and sodium balance, and cardiovascular readouts run inside
`MikeSurvival.Model` on the same 1:1 world clock as the musculature and
glycogen store. All literature citations and constant tags live in
`docs/research/nutrition-thermal-hydration-review.md`.

## Typed units

The vitals subsystems use physical-dimension quantity types from
`MikeSurvival.Units`:

- `VolumeL` — fluid volumes in litres (total body water, gut fluid, drinks,
  sweat, urine, respiratory and metabolic water).
- `TempC` — temperatures in degrees Celsius (ambient air, core, skin).
- `ConcentrationMmolL` — electrolyte concentrations in mmol/L (plasma and
  sweat sodium).
- `RateBpm` — physiological frequencies per minute (heart rate and breathing
  rate).
- `PressureKpa` — barometric station pressure in kilopascals (`~75.6 kPa` at
  `2,400 m` down to `~60.1 kPa` at `4,200 m` ASL).
- `Meter`, `MassKg`, `EnergyKcal`, `PowerW`, `SpeedMps`, `WorldHours`,
  `WorldSeconds`, and `Fraction` — shared across the model.

## Nutrition and multi-day energy balance

`NutritionStore` owns macro-aware stomach compartments (`StomachCarbKcal`,
`StomachFatKcal`, `StomachProteinKcal`), hepatic glycogen (`LiverGlycogenG`,
capacity 100 g), adipose mass (`FatMassKg`, baseline 12.0 kg, essential floor
3.2 kg), and fat-free lean mass (`LeanMassKg`, baseline 68.0 kg, survival floor
45.0 kg).

- **Acts:** `Eat(FoodKcal)` adds a 50/30/20 carb/fat/protein mixed meal;
  `EatMeal(CarbKcal, FatKcal, ProteinKcal, WaterL, SodiumMassKg)` adds an
  explicit macro meal with optional fluid and sodium. Both refuse if the
  stomach would exceed 2,500 kcal.
- **Gastric emptying:** Stomach macros clear proportionally at the harmonic
  mean of their macro rates (240 / 180 / 135 kcal/h for carb / protein / fat),
  slowed up to 40% above 70% `EffectiveVo2maxWatts`. Absorbed carbohydrate
  spares up to 20% of muscle glycogen burn during exercise and strictly gates
  muscle glycogen synthesis at rest (fat and protein never convert to muscle
  glycogen).
- **Liver glycogen:** Integrated by exact exponential ODE; replenished by
  absorbed dietary carbohydrate remaining after muscle refill; drained by
  $\max(\text{brain glucose rate}, \text{plasma exercise CHO rate})$ so
  exercise never double-counts basal brain glucose (5.0 g/h fed, tapering to
  1.7 g/h in ketotic fasting).
- **Tissue balance:** First-law energy accounting pays any shortfall from fat
  and lean mass using the Forbes–Hall partitioning equation
  ($C = 10.4\text{ kg}$, $\rho_F = 9{,}440\text{ kcal/kg}$,
  $\rho_L = 1{,}815\text{ kcal/kg}$) bounded by human maximal fat oxidation
  ($7.8\text{ mg/kg FFM/min}$, Venables et al. 2005, tapering smoothly via
  $\sqrt{\text{reserve fraction}}$ as fat nears the 3.2 kg essential floor).
  Caloric surpluses with dietary protein restore depleted lean mass symmetrically
  along Forbes–Hall before storing remainder as fat. Basal metabolic rate scales
  with organ/lean vs adipose tissue weights (97% lean / 3% fat; Wang et al. 2010).
- **Coupled outputs:** Substrate oxidation generates metabolic water
  ($0.12\text{ mL/kcal}$) and thermic-effect heat ($10\%$ of absorbed energy).
  Dynamic `BodyMassKg` updates from fat mass, lean mass, total body water delta,
  glycogen-bound water ($3\text{ g H}_2\text{O/g glycogen}$), and gut fluid plus
  stomach food mass. Lean mass scales `FreshVo2maxWatts` and `CriticalPowerWatts`.

## Thermoregulation, clothing, and environment

- **`EnvironmentState`** carries `AmbientTempC`, `WindSpeedMps`,
  `RelativeHumidityFrac`, `SolarRadiationWPerM2`, `PrecipitationFrac`,
  `ElevationAslMeters` (`Meter`, true-scale Colorado Front Range Rockies
  terrain `~2,450–4,450 m` ASL above `ValleyDatumAslMeters = 2,400 m`), and
  `StationPressureKpa` (`PressureKpa`, derived via standard barometric
  hypsometry from elevation ASL — `~75.6 kPa` at `2,400 m` down to `~60.1 kPa`
  at `4,200 m`, relative to standard sea-level pressure
  $P_0 = 101.325\ \text{kPa}$).
- **`ClothingState`** carries `DryInsulationClo`, `WindproofFrac`,
  `WaterproofFrac`, and live `WetnessFrac`. Effective insulation degrades with
  relative air speed (wind plus walking bellows pumping) and clothing wetness
  (up to 65% cut when soaked); $f_{cl} = 1 + 0.31\cdot\text{clo}$. Rain and
  unevaporated sweat wet clothing (conserved against a 1.8 L garment water
  capacity, Havenith et al. 1999); outer drying follows ISO 7933 Lewis-relation
  evaporative flux across mid-garment plus air-layer resistance (zero at 100% RH,
  suppressed during rain, and ice-sublimation limited below 0 °C).
- **`ThermalState`** solves a two-node core/skin heat balance with Gagge's
  dynamic vasoconstricted shell mass fraction in the core/skin thermal
  capacitances ($\alpha = 0.0418 + 0.745 / (\text{SKBF} + 0.585)$, clamped
  $[0.10, 0.35]$, $c_b = 3{,}470\text{ J/(kg}\cdot\text{K)}$,
  $A_d = 1.98\text{ m}^2$, upright solar factor $0.22$ awake / $0$ asleep,
  sleeping bedding bonus $+1.15\text{ clo}$) and an unconditionally stable 2×2
  implicit substep ($\le 30\text{ s}$, up to 1,440 substeps/call):
  - Metabolic heat equals total metabolic watts minus signed external mechanical
    work (positive uphill leaves the body; negative downhill eccentric braking
    dissipates as extra muscle heat).
  - Respiratory sensible and latent losses follow Fanger/Gagge ($0.0014$ and
    $0.0173$ coefficients on gross metabolic power inside each substep), scaled
    by barometric air density $(P / P_0)$, and feed respiratory water loss to
    `HydrationState`.
  - **Barometric altitude scaling:** Thin alpine air scales the convective heat
    transfer coefficient as $h_c(P) = h_{c,0}\cdot(P / P_0)^{0.55}$ and raises
    the Lewis evaporative relation inversely with station pressure as
    $L_R(P) = 16.5\cdot(P_0 / P)\ \text{K kPa}^{-1}$, boosting maximum
    evaporative capacity $E_{\max}$ in dry high-altitude air while reducing
    convective transfer and air-density respiratory heat loss.
  - Core-to-skin conductance combines passive tissue conductance
    ($5.28\text{ W/(m}^2\cdot\text{K)}$), active skin blood flow
    ($6.3\text{ L/(m}^2\cdot\text{h)}$ basal, $\text{CDIL} = 120$,
    $\text{CSTR} = 0.5$, capped at 90), and shivering muscle shell perfusion
    ($0.032\text{ W/K}$ per W of shivering, with shivering heat split 65% core /
    35% peripheral shell).
  - Regulatory sweating follows $\text{CSW} = 380\text{ g/(m}^2\cdot\text{h}\cdot\text{K)}$
    (Nadel et al. 1971 / Gagge 1986 exercise band) capped at 1.5 L/h and limited
    in cooling by ambient $E_{\max}$ (Lewis relation, humidity, wind, and
    clothing vapor permeability); insensible skin diffusion acts only on the
    unsweated fraction $0.06\cdot\max(0, E_{\max} - E_{\text{sweat}})$.
  - Shivering combines peripheral cold-receptor drive below 28.8 °C skin awake
    (27.8 °C asleep; strictly inhibited whenever core $\ge$ circadian `SetCore`)
    with Gagge's multiplicative core–skin cold drive ($19.4\text{ W/(m}^2\cdot\text{K}^2)$
    below `SetCore - 0.55 °C`), capped to 430 W BEFORE applying hypothermia CNS
    failure (32.5 °C to 30.5 °C), bonk fuel attenuation (0.55×), and dynamic
    exercise inhibition (> 220 W, Hong & Nadel 1979) identically in both
    `ShiveringWattsNow` and `ThermalState.Step`.
- **Effects and wake interrupts:** Core temperature above 38.2 °C or below
  35.5 °C cuts sustainable aerobic power and walking pace; cold skin/core
  reduces one-hand grip carry capacity. `World` wakes a sleeping survivor when
  core temperature crosses 35.5 °C (cold), shivering reaches 80 W, or core
  temperature crosses 39.0 °C (heat).

## Hydration and sodium balance

`HydrationState` tracks `TotalBodyWaterL` (baseline 48.0 L), effective osmotic
`TotalSodiumMmol` (baseline 6,720 mmol, plasma $[\text{Na}^+] = 140\text{ mmol/L}$),
and stomach fluid (`GutWaterL`, `GutSodiumMmol`).

- **`Drink(WaterL, SodiumMassKg)`** adds fluid and sodium to the stomach,
  refused above 1.2 L stomach capacity, and raises `ThirstReliefFrac`
  (oropharyngeal/gastric pre-absorptive thirst relief, $\tau = 1.25\text{ h}$).
  Intestinal absorption caps at 1.0 L/h.
- **Losses and gains:** Sweat removes water and sodium (40 mmol/L); respiratory
  and insensible losses remove pure water; urine (substepped at $\le 5\text{ min}$)
  adapts from obligatory minimum (0.021 L/h) under dehydration up to free-water
  diuresis (0.60 L/h) only when euhydrated/overhydrated (hypovolemic AVP
  overrides hyponatremic diuresis past 1.5% dehydration, with renal sodium
  conservation down to 2 mmol/L). Dry-meal gut sodium absorbs independently of
  `GutWaterL`. Metabolic water adds pure water.
- **Effects:** Dehydration beyond 2% body mass loss lowers aerobic ceiling,
  suppresses sweat past 3%, and contracts plasma volume ($2.5\times$ fractional
  TBW loss). Both hyponatremia ($< 134\text{ mmol/L}$, critical $\le 129$,
  collapsed $\le 124$) and hypernatremia ($> 148\text{ mmol/L}$, critical
  $\ge 155$, collapsed $\ge 162$) degrade performance and escalate `VitalStatus`;
  lean mass depletion ($\le 56 / 50 / 46\text{ kg}$) escalates starvation
  `VitalStatus`.

## Cardiovascular readouts and vital status

`CardioState` integrates three live readouts with exact exponential kinetics
(substepped at $\le 5\text{ s}$ for step-size invariance):

- **Heart rate (`HeartRateBpm`):** Bi-exponential cardiac kinetics — fast
  effort/vagal response ($\tau_{\text{rise}} = 30\text{ s}$,
  $\tau_{\text{fall}} = 85\text{ s}$) between resting (60 bpm awake, 52 bpm
  asleep) and max (190 bpm) using `FreshVo2maxWatts` intensity (avoiding
  thermal/dehydration drift double-counting) layered over a slow
  sympathetic/EPOC recovery tail (`SympatheticHrBpm`, up to +52 bpm,
  $\tau_{\text{on}} = 45\text{ s}$, $\tau_{\text{off}} = 420\text{ s}$, coupled
  to exertion intensity and anaerobic $W'$ leg-tank debt measured against
  `CeilingPct(Legs)`), plus thermal drift ($+8.5\text{ bpm}/^\circ\text{C}$
  above 37 °C), hypovolemic dehydration drift ($+5.5\text{ bpm}$ per % body mass
  lost), modest long-day drift, and continuous hypothermic bradycardia below
  34.5 °C.
- **Breathing rate (`BreathingRateBpm`):** Linear from 14/min (12 asleep) to
  30/min at the 65% VO₂max ventilatory threshold, then steep to 56/min at
  VO₂max (Phase II ventilatory kinetics: $\tau_{\text{rise}} = 50\text{ s}$,
  $\tau_{\text{fall}} = 65\text{ s}$), anchored from below during recovery by a
  continuous EPOC + anaerobic $W'$ oxygen-debt ventilatory tail, scaled upward
  by acute hypoxic ventilatory drive at elevation ASL, plus thermal hyperpnea
  above 38 °C.
- **High-altitude acute hypoxia (`BodyState` & `CardioState`):** Above ~1,500 m
  ASL (`EnvironmentState.ElevationAslMeters`), acute hypobaric hypoxia reduces
  aerobic capacity (`VO2max` and `CriticalPower`) by ~6.5% per 1,000 m (Fulco
  et al. 1998; Wehrlin & Hallén 2006) — yielding ~6% loss at the `2,400 m`
  valley datum and ~18% on `4,200 m` alpine ridges. Relative exercise
  intensity against the altitude-reduced aerobic ceiling raises heart rate and
  accelerates reserve drain, while hypoxic ventilatory drive amplifies
  `BreathingRateBpm` and respiratory water loss.
- **Tunnel vision (`TunnelVisionFrac`):** Rises near maximum aerobic intensity
  (amplified when the legs tank is low), core temperature above 39 °C,
  dehydration above 5%, or plasma sodium $< 132$ or $> 150\text{ mmol/L}$
  ($\tau = 25\text{ s}$).
- **`VitalStatus` (`Normal`, `Strained`, `Critical`, `Collapsed`)** and
  plain-English `ThermalFelt`, `HydrationFelt`, `CardioFelt`, `Hunger`, and
  `VitalWarning` fields surface directly on `BodyStatus`. Acute thermal or
  peak cardiovascular stress (core $< 35.5^\circ\text{C}$, shivering $> 100\text{ W}$,
  core $\ge 39.2^\circ\text{C}$, or HR $\ge 155\text{ bpm}$) suppresses mild
  and moderate hunger readouts, while severe depletion/starvation remains visible.

## Tick order and persistence

Each `Body.TakeStep` runs in fixed order: movement, pace-cap intersection,
metabolic watts, and reserve drain → stomach macro absorption → two-node
enthalpy-conserving thermoregulation and wet-bulb Lewis-relation clothing
wetness → combined muscle + plasma CHO burn (using substep-averaged shivering
and exogenous CHO sparing) → exact analytical eccentric muscle damage →
glycogen refuel (gated off during shivering), exact piecewise hepatic glycogen
ODE, and Forbes–Hall tissue balance → strength and coupling → sub-CP reserve
refill → substepped fluid and sodium balance → dynamic body mass → substepped
heart rate, breathing, and tunnel vision. `BodyState` persists all physiological
and thermal fields (including `ThermalShellAlphaFrac`) at
`CurrentSaveVersion = 2`.
