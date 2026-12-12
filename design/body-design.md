# Body System — Design

## Scope

The body is the difficulty: every other system exists to
protect it.

## Clock and persistence

- One world clock at 1:1 real time; every body-model integrator runs on it.
- World-frozen persistence: all body state restores exactly at load; nothing
  recovers while logged out.

## The five needs

A body stays alive only while five needs are met. Every modeled subsystem
serves at least one need.

1. **Intake** — everything that crosses into the body from outside: air
   (including barometric oxygen availability across true-scale Rockies
   altitude), water, food. Modeled by macro-aware digestion (`NutritionStore`),
   gastric-capped fluid and sodium intake (`HydrationState`), and hypobaric
   oxygen/ventilation coupling (`EnvironmentState`, `CardioState`) —
   `vitals-systems-design.md`.
2. **Energy conversion** — turning fuel and oxygen into usable cellular
   energy, continuously, at the rate demanded. Modeled by the energy
   system (`energy-system-design.md`) and multi-day hepatic glycogen, fat,
   and lean tissue balance (`vitals-systems-design.md`).
3. **Waste removal** — clearing what the body cannot keep: carbon dioxide,
   acid, urea, salts, excess heat. Modeled by two-node thermoregulation
   (`ThermalState`), sweating, respiratory loss, and renal fluid/sodium
   excretion (`vitals-systems-design.md`).
4. **Physical limits** — the narrow ranges the chemistry itself requires:
   core temperature, plasma sodium concentration, total body water, and
   altitude-scaled aerobic/cardiovascular ceiling (`ThermalState`,
   `HydrationState`, `BodyState`, `CardioState` — `vitals-systems-design.md`).
5. **Regulation and defense** — hormones, nerve signals, immunity, clotting.

## High-altitude barometric and hypoxic physiology

True-scale Colorado Front Range Rockies terrain spans `~2,450–4,450 m` ASL
above `ValleyDatumAslMeters = 2,400 m` (local `Y = 0`). `EnvironmentState`
supplies `ElevationAslMeters` (`Meter`) and `StationPressureKpa`
(`PressureKpa`, derived via standard barometric hypsometry from elevation ASL —
`~75.6 kPa` at `2,400 m` down to `~60.1 kPa` at `4,200 m`, relative to standard
sea-level pressure $P_0 = 101.325\ \text{kPa}$):

- **Acute hypobaric hypoxia (`BodyState` & `CardioState`):** Above ~1,500 m
  ASL, reduced inspired oxygen pressure scales aerobic capacity (`VO2max` and
  `CriticalPower`) downward by ~6.5% per 1,000 m (Fulco et al. 1998; Wehrlin &
  Hallén 2006) — roughly ~6% reduction at `2,400 m` and ~18% at `4,200 m` —
  while hypoxic ventilatory drive elevates breathing rate and respiratory
  effort for any given metabolic demand.
- **Barometric thermal exchange (`ThermalState`):** Lower station pressure
  scales convective heat transfer as $h_c(P) = h_{c,0}\cdot(P / P_0)^{0.55}$,
  raises the Lewis evaporative coefficient as
  $L_R(P) = 16.5\cdot(P_0 / P)\ \text{K kPa}^{-1}$ (increasing evaporative
  cooling capacity in dry, thin alpine air), and scales respiratory sensible
  and latent heat exchange by air density $(P / P_0)$. Full formulations live
  in `vitals-systems-design.md`.

## The musculature

The body's force is produced by three muscle groups — legs, arms, and
back. They are the final stage of energy conversion: fuel and oxygen
become force. Each group carries its own reserve for all-out effort and
its own force capacity; force work drains them, rest restores them. The
groups are described with the energy system — `energy-system-design.md`.
