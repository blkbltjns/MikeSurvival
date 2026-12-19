# Body System — Design

## Scope

The body is the difficulty: every other system exists to protect it.

## Clock and persistence

- One world clock at 1:1 real time; every body-model integrator runs on it.
- World-frozen persistence: all body state restores exactly at load; nothing
  recovers while logged out.

## The five needs

A body stays alive only while five needs are met. Every modeled subsystem
serves at least one need.

1. **Intake** — everything that crosses into the body from outside: air
   (including altitude-scaled oxygen availability across true-scale Rockies
   elevation), water, and food. Modeled by macro-aware digestion
   (`NutritionStore`), stomach-capped fluid and sodium intake
   (`HydrationState`), and altitude oxygen/ventilation coupling
   (`EnvironmentState`, `CardioState`) — see
   [vitals-systems-design.md](vitals-systems-design.md).
2. **Energy conversion** — turning fuel and oxygen into usable cellular
   energy, continuously, at the rate demanded. Modeled by the energy system
   ([energy-system-design.md](energy-system-design.md)) and multi-day liver
   glycogen, fat, and lean tissue balance
   ([vitals-systems-design.md](vitals-systems-design.md)).
3. **Waste removal** — clearing what the body cannot keep: carbon dioxide,
   acid, urea, salts, and excess heat. Modeled by two-node thermoregulation
   (`ThermalState`), sweating, respiratory loss, and kidney fluid/sodium
   excretion ([vitals-systems-design.md](vitals-systems-design.md)).
4. **Physical limits** — the narrow ranges the chemistry itself requires:
   core temperature, blood sodium concentration, total body water, and
   altitude-scaled aerobic/cardiovascular ceiling (`ThermalState`,
   `HydrationState`, `BodyState`, `CardioState` — see
   [vitals-systems-design.md](vitals-systems-design.md)).
5. **Regulation and defense** — hormones, nerve signals, immunity, and
   clotting.

## High-altitude physiology

True-scale Colorado Front Range terrain spans `~2,450–4,450 m` above sea level
(ASL) above `ValleyDatumAslMeters = 2,400 m`. `EnvironmentState` supplies
`ElevationAslMeters` and standard-atmosphere altitude pressure
`StationPressureKpa`, which scale aerobic capacity (`VO2max` and critical power),
breathing drive, convective cooling, evaporative cooling, and respiratory heat
loss. Full altitude equations and primary citations live in
[vitals-systems-design.md](vitals-systems-design.md).

## The musculature

The body's force is produced by three muscle groups — legs, arms, and back.
They are the final stage of energy conversion: fuel and oxygen become force.
Each group carries its own anaerobic reserve for all-out effort and its own
force capacity; force work drains them, and rest restores them. The groups are
described with the energy system in
[energy-system-design.md](energy-system-design.md).
