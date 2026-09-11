# Body System — Design

## Scope

The body is the game's difficulty system: every other system exists to
protect it.

## Clock and persistence

- One world clock at 1:1 real time; every body-model integrator runs on it.
- World-frozen persistence: all body state restores exactly at load; nothing
  recovers while logged out.

## The five needs

A body stays alive only while five needs are met. Every modeled subsystem
serves at least one need.

1. **Intake** — everything that crosses into the body from outside: air,
   water, food.
2. **Energy conversion** — turning fuel and oxygen into usable cellular
   energy, continuously, at the rate demanded. Modeled by the energy
   system — `energy-system-design.md`.
3. **Waste removal** — clearing what the body cannot keep: carbon dioxide,
   acid, urea, salts, excess heat.
4. **Physical limits** — the narrow ranges the chemistry itself requires:
   temperature, acidity, salt concentration. Nothing is consumed; the values
   must stay in bounds.
5. **Regulation and defense** — hormones, nerve signals, immunity, clotting.

## The musculature

The body's force is produced by three muscle groups — legs, arms, and
trunk. They are the final stage of energy conversion: fuel and oxygen
become force. Each group carries its own reserve for all-out effort and
its own force capacity; force work drains them, rest restores them. The
groups are described with the energy system — `energy-system-design.md`.
