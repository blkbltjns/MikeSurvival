# Walk Shell — Design

A side-view 2D walk playground in Godot 4 .NET: the survivor walks left or
right at a chosen pace and watches the body-model meters react. It is a dev
tool for feeling the model, not the simulator.

## Projects

- `src/MikeSurvival.Model` — the body model, netstandard2.1.
- `src/MikeSurvival.WalkSim` — the bridge: a plain class library on the
  netstandard2.1 surface, no Godot references, unit-tested without the
  engine.
- `godot/` — the Godot project: `project.godot` (config_version=5,
  features "4.7" and ".NET", assembly name `MikeSurvival.Godot`), one
  hand-written scene `main.tscn` (format=3, a root Node2D with one
  script), and the C# behind it — `Main.cs`, `PlayerFigure.cs`,
  `TerrainDeco.cs`, `RidgeLayer.cs`, `WalkHud.cs`, `SessionRecorder.cs` —
  which build the world and the HUD from code.
- `tests/MikeSurvival.Model.Tests/WalkSimTests.cs` — the bridge's xUnit
  tests.

Run: open `godot/project.godot` in Godot 4.7 (.NET edition) and press F5.
`dotnet build MikeSurvival.slnx` compiles everything, the Godot project
included.

## The bridge

`WalkSimulator` owns the character's `BodyState` and a `WorldClock`
(starting 06:00) and takes the survivor's intent:

- `SetTargetSpeedMps` — the selected pace, in m/s.
- `ToggleCarry` — picks up or puts down the 20 kg one-hand water can
  (`WalkSimulator.CarryKg`).
- `SetGradePct` — the grade of the ground under the character, positive
  uphill in the direction of travel.
- `Step` — advances one world-clock minute and returns the fresh `SimSnapshot`.

The act an intent maps to is the harness timeline's own mapping: walking
bills `ActKind.Walk` on the legs, with the grade choosing between the
level row and the steep-ground row through
`Energy.BilledDemandPct(ActKind.Walk, GroupKind.Legs, GradePct)`;
carrying the can adds
`Energy.BilledDemandPct(ActKind.OneHandCarry, GroupKind.Arms)` on the
arms — also while standing with it, a sustained hold — and standing
otherwise bills nothing. The can rides `SimInputs.LoadKg` and
`SimInputs.HandCarryKg` — the mass in one hand, which names the act:
above zero the movement is a hand carry, its watts split by the
hand-carry allocation. The surface is
"road", the timeline's own surface, which the model reads as its neutral
fallback; the hour is stamped off the world clock after it advances; and
the model is stepped one world-clock minute per `Step` — the timeline's step,
and the smallest step that keeps the 45-second fast refill pool honest.

`SimSnapshot` is the HUD read model, the timeline's columns: `ClockTime`
("06:15"), `Doing` (standing, walking, or carrying), `SpeedKph` (the pace
the caps left), `GlycogenPct`, `CeilingPct`, `EimdPct`, the three tanks
`LegsPct`/`ArmsPct`/`TrunkPct`, each with its watts against its own
sustainable line (`LegsWatts`/`LegsLineWatts` and the same pair for arms
and trunk), `StrengthPct` (legs), `CappedCount` (groups exhausted or
holding the pace cap), `GradePct`, and `TargetSpeedMps` (the pace asked
for, before the caps). The playground is a dev-tier consumer of the
model, the bench's sibling: it reads the body's state at the moment of
display — the snapshot is rebuilt from the body state and the step's own
figures on every `Step` — and never stores a projection of the body off
to the side.

## The world

One strip, 1 metre = 24 pixels: 100 m of flat road, a 60 m hill up at
+8%, an 80 m descent at −6%, then 200 m of flat. The ground is a chain of
static segments built from one slope table. The grade fed to the bridge
for a billed minute is the distance-weighted mean over the ground the
survivor covered while that minute passed — the surface-height drop over
the walk since the last billed minute, with the direction of travel
carrying the sign — so a hill crossing lands its share in whatever
minute's billing window covers it and a stretch straddling a boundary
bills its actual mix, never a slope sampled at one end. The HUD's grade
readout shows the segment grade underfoot live, next to the billed
figure; the session log carries the billed one.

The camera is a `Camera2D` parented to the character, with no smoothing and
no edge limits, so the character sits at the centre of the view for the
whole walk and the world streams past. The drawn ground runs flat past both
ends of the strip so the centred camera never shows a void at the ends.

The ground renders as a filled earth polygon under a distinct surface line,
with a darker soil band hugging the line, so grade reads as slope. The
surface carries seeded, world-anchored decoration: every ~7 m a jittered
grass tuft, rock, or surface tick, with pebbles scattered in the soil, and
a distance post with a label every 100 m (0 m, 100 m, 200 m, …) so progress
is readable. A distant ridge silhouette scrolls at 0.3× of the camera's
speed behind the strip.

The character is a `CharacterBody2D` with a code-drawn figure; it moves at
the selected pace, while the HUD's speed reading shows the pace the model
credited — the gap is the caps' work, and it is visible. The figure walks
with a distance-driven cycle: the legs swing half a cycle apart, the free
arm swings against them, the body bobs, and the cycle eases to stillness
when the survivor stands. One cycle passes per 1.4 m of travel; the
carrying arm holds the can steady while the free arm swings.

## Controls

- A/D or Left/Right — walk in that direction at the selected pace.
- 1-5 — pace presets: 1 stand 0.0, 2 shuffle 1.0, 3 walk 1.4, 4 brisk
  1.8, 5 fast-march 2.4 m/s.
- C — toggle the 20 kg one-hand can.
- L — append a row with the current state to the session log.
- +/- or mouse wheel — dev time scale, 1× to 120×.
- Esc — quit.

Headless verification drives the same scene with command-line user args
after `--`: `--autowalk <preset index>` walks right at that preset, and
`--start-m <metres>` and `--scale <index>` set the spawn and the dev time
scale.

## HUD

A right-side panel, updated once per rendered frame from the latest
snapshot: clock, act, credited speed against target, the live grade
against the billed one, the pace preset, the DEV time scale, a glycogen
bar with the tank ceiling, the three tank bars with watts against line (a
"!" marks a group over its line), legs strength, EIMD, the capped/latched
group count, the carry state, and a bonk-floor warning when glycogen is
at or below 20%. The controls are printed in the panel footer.

One billed world-clock minute can move a tank by most of its range, and
at a high dev time scale such minutes arrive in bunches, so the displayed
bars and percent figures ease toward the sim's values instead of snapping
to them — an exponential approach with a one-second tau, display-only:
the sim's numbers are never rewritten, and the watts-against-line columns
and flags stay on the snapshot.

## Session log

The playground writes its own timeline file so a played session leaves
numbers behind: `user://logs/walk-session-<timestamp>.md` in the engine's
user directory, outside the repository. A row goes in every fifteen
billed sim-minutes and on the L key, in the harness timeline's column
format — time, doing, km/h, glycogen, ceiling, EIMD, each group's tank
against its line with the line marked, strength, capped — plus the grade
the model was billed. The recorder reads snapshots only; it never drives
the simulation, and the file closes cleanly on quit.

## Time

World time runs 1:1 with real time. The dev time scale multiplies how fast
real seconds feed the one-world-clock-minute step accumulator; it never
changes the step itself. It is marked DEV in the HUD — a dev tool, not the
simulator's clock. One frame contributes at most half a second of real
seconds and at most five billed minutes; what a stall (window drag,
breakpoint) reports beyond that pauses the dev clock instead of billing
a pile of minutes at once.

## Not in v1

No save or persistence, no enemies, no food or sleep, and no world beyond
the test strip.
