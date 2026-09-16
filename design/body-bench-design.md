# Body Bench — Design

The manual testing interface over the body simulation: drive the body,
set its state by hand, inspect it, and compare two runs of it, in plain
words. It runs as a console REPL, and the same command layer runs saved
scripts headless — what you type by hand is what a script holds.

## The command layer

The layer is `src/MikeSurvival.BodyBench`, a plain C# library on the
netstandard2.1 API surface that references the model and nothing else. It
parses one line of text into a typed command, runs it against a session, and
returns plain-words lines. The console app `harness/MikeSurvival.BenchCli`
(net10.0) is the only other piece: no arguments is the REPL, `run <file>` is
a headless script run. The model has no act scheduler — each tick the caller
names the act and performs it — so the layer owns that naming in one place:
the intent, what the commands have set, maps to the tick's act record under
one convention.

### The act mapping

- **Marching** — a pack on the back and a pace asked for: the `March` act,
  whose composite drain is the loaded march on the legs (20) and the pack's
  carriage on the back (16), the march-day demand pair the recorded days
  show. Needs a pack; refuses the can in hand.
- **Walking** — the `Walk` act on the legs, the grade choosing between the
  level and steep-ground rows. Walks with the can in hand too.
- **The 20 kg one-hand can** — the `HandCarry` act while the can is in
  hand, moving or standing: the arms drain the carry while it moves and the
  sustained grip hold while it stands. One load at a time — the pack on
  the back or the can in hand — so the march and the carry refuse each
  other.
- **Standing under a load drains nothing.** The pack costs no demand; only
  the can in hand keeps draining its hold.
- **Ladder** (0.5 m/s vertical) **and fighting** — their own acts, draining
  their metabolic effort only; their force demands have no mapping.
- **The jump** — the `Jump` act: instantaneous, no world time, 5% off the
  legs' tank, refused when the legs are exhausted, the body is out of
  fuel, or the drop would take the legs' usable reserve past the 2% floor.
- **Fed or starving** is the fuel gate: fed refuels the glycogen store,
  at the full fed band or the fraction given (`fed 0.6`); starving stops
  the refuel. There are no meals; notes carry diary text only.

The act the intent maps to is what drains, not the pace the caps leave: a
capped march is still a march, however slow the legs make it.

### Time

The tick is the world time one step advances: 1 world-clock second (the
diaries' convention) or 1 world-clock minute (the timeline's), fixed at per
script. `ff` advances world time awake; `sleep` advances it asleep, with the
clock's 20× dilation and the tanks refilling to their caps on waking.
`clock` moves the hour only — the body's state is whatever its history made
it. There is no wall clock in the layer: `play` paces the ticks against the
console's clock, in the CLI, one world-clock minute per real second times
the multiplier, any key stopping it.

## Commands

```
drive     stand | walk <kmh> | march <kmh> | pace <kmh> | pack <kg> |
          carry on|off | grade <pct> (up 8 / down 15) | terrain <name> |
          ladder on|off | fight on|off | jump |
          sleep [8h | until 06:00] | wake | fed [frac] | starve |
          clock <hh:mm> |
          ff <2h | 30m | 1h30m> | step [n] | play [mult] / stop |
          tick <1s|1min>
set   set legs|arms|back <pct> | set tanks <pct> | set glycogen <pct> |
          set muscle damage <pct> | set strength <group> <pct> | reset | note <text>
inspect   state | can march <kmh> / carry / jump | watch [every 15m] /
          watch off | log [n] | export timeline|diary <name>
sessions  snap <name> | load <name> | snaps | fork <name> [as <session>] |
          sessions | use <a> | drop <a> | compare <a> <b> |
          ab <scriptA> vs <scriptB> from <snap>
scripts   run <name> | save <name>
meta      help [verb] | history | again | quit
```

Paces are typed in km/h and stored in m/s; loads in kg; grades in percent.
`terrain` names the model's surfaces — grass, dirt, rock, stone, gravel,
forest, snow, ice, sand, mud — and prints the surface's cost factor and
pace cap.

### Errors

Errors speak plainly and refuse before anything changes. An unknown verb
names its close commands. A bad number names what it isn't: `"abc" isn't a
speed. A speed is a number in km/h, like "walk 6.5".` A tank out of range
changes nothing and suggests the nearest end: `A tank reads 0 to 100. 120 is
above full — nothing changed; did you mean 100?` Backward time points at the
way back: `Time only moves forward here. To go back, load a snapshot:
"load <name>".`

## The session

One session holds the body, the world clock, the intent, the tick, the
totals (world time and distance), the act log, and the session's rows — one
row per advance, carrying the span, the act, the load, the distance, the
attached notes, and the end-of-span state and average watts. `state` prints
the one screen: clock and day, the act and load, the pace against what holds
it, the fuel store and damage behind the refill caps, one line per muscle
group (tank, watts against the fresh line, usable, strength), the flags, and
the capability report. `can` asks the model what the body can still do: the
march answers with the pace the legs' line supports and the time to the 2%
floor; the carry answers with the heaviest one-hand load; the jump answers
with its refusal when refused.

### The act log

Derived per tick from public reads only: the 2% exhaustion floor, once per
crossing; the 10% release; the held pace cap clearing the moment the body
stops moving awake; the 20% out-of-fuel floor with the pace it drops to a slow walk to; the
the cross-group hold arming on a drained group, with what the others can
still draw on and the 15-minute countdown; the pace held below the pace
asked for; muscle damage on the soreness thresholds; and act refusals with
their reasons. `log` prints the last of it; `watch` prints timeline-format
rows on a grid of world time while time advances.

## Snapshots, forks, compare

`snap` captures the session exactly — the body's state, the clock, the
intent, the tick, the totals — as plain key=value pairs, to memory and to
`artifacts/bench/snaps/<name>.txt`. `load` restores exactly: nothing
recovers, nothing is re-derived; the loaded session continues the
snapshot's timeline. `fork` clones a snapshot into a new session that
becomes active; the past stays put. `compare` samples two sessions on their
shared 15-minute grid and closes with a plain-words delta; sessions that
stepped at different ticks are refused. `ab` runs two scripts from one
snapshot in fresh sessions and prints one delta.

## Exports

`export timeline` and `export diary` write the session's rows in the
existing timeline and day-diary table formats to
`artifacts/bench/<name>.md`. A diary export pastes under the plausibility
header unchanged: separator, day title, the `Time | Terrain | Load | Pace |
Distance | Food | Legs` table, one row per span, the night as a slept row.

## Scripts and scenarios

A `.bench` script is the REPL's own syntax: one command per line, `#`
comments, an optional `# title:`. `run` executes a curated script from
`scenarios/` or any path through the same executor; `save` writes the
session's command history (meta commands dropped) to
`artifacts/bench/scripts/<name>.bench`. `scenarios/march-day.bench` holds
the three consecutive loaded march days on their rations — the march at
6.48 km/h (1.8 m/s, rendered 6.5) with a 16 kg pack 06:00–10:00, the 20 kg
water can hauled one-handed 11:00–12:00, asked at 3.96 km/h (1.1 m/s,
rendered 4.0) and credited at the carry act's own solve, camp to 22:00,
sleep to 06:00, on the harness's partial feeding (`fed 0.6`) — and its day
totals, 29.9 / 16.4 / 15.2 km with 25.9 / 13.4 / 11.7 km marching and the
water run at 3.96 / 2.99 / 3.51 km as the legs fail, are asserted in the
test suite. The harness stays the producer of the recorded artifacts.

## Determinism

Same model, same script, same numbers. No wall clock in the layer; the tick
fixed at per script; compare refusing mismatched ticks; a test runs the march
day twice and requires identical digits.

## Files

```
src/MikeSurvival.BodyBench/     the command layer (netstandard2.1, model only)
  BenchSession.cs               body + clock + bench state + totals + rows + log
  BenchState.cs                 the act mapping: bench state → act record
  SimCommand.cs                 typed commands
  CommandParser.cs              text → commands, plain-words refusals
  Executor.cs                   dispatch, sessions, snapshots, exports
  BenchEvents.cs                per-tick event derivation
  Snapshots.cs                  key=value snapshots, file save/load
  Compare.cs                    the shared grid and the delta
  ScriptFile.cs                 .bench load/save
  PlainWords.cs                 the shared plain-words renderers
  TimelineTable.cs              the timeline table format
  DiaryTable.cs                 the day-diary table format
harness/MikeSurvival.BenchCli/  the console (net10.0)
  Program.cs                    no args → REPL; run <file> → headless script
  Repl.cs                       the loop and the prompt
  PlayLoop.cs                   play's pacing — the wall clock lives here
scenarios/                      curated scripts, in-repo
artifacts/bench/                exports, snapshots, saved scripts
tests/MikeSurvival.Bench.Tests/ the suite (xUnit, net10.0)
```
