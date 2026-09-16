# Walk Shell — Design

A side-view 2D walk playground in Godot 4 .NET: the survivor walks the test
strip at a chosen pace and watches the body-model meters react. It is a dev
tool for feeling the model, not the simulator. The world it walks is the real
one — `MikeSurvival.Model`'s route, clock, and activities — so what the
playground shows is the model, not a rehearsal of it.

## Projects

- `src/MikeSurvival.Model` — the body model and the world, netstandard2.1.
  The world is specified in `world-design.md`.
- `src/MikeSurvival.WalkSim` — the bridge: a plain class library on the
  netstandard2.1 surface, no Godot references, unit-tested without the
  engine. It holds the dev walk's read model (`WorldReadout`) and its pace
  presets, and it is the tier allowed to read the body's internal state.
- `godot/` — the Godot project: `project.godot` (config_version=5,
  features "4.7" and ".NET", assembly name `MikeSurvival.Godot`), one
  hand-written scene `main.tscn` (format=3, a root Node2D with one script),
  and the C# behind it — `Main.cs`, `PlayerFigure.cs`, `TerrainDeco.cs`,
  `RidgeLayer.cs`, `WalkHud.cs`, `SessionRecorder.cs` — which build the
  world and the HUD from code.
- `tests/MikeSurvival.Model.Tests` — the model's suite: the body's laws, the
  world's own tests, and the bridge's read model.

Run: open `godot/project.godot` in Godot 4.7 (.NET edition) and press F5.
`dotnet build MikeSurvival.slnx` compiles everything, the Godot project
included.

## The bridge

`WorldReadout.Read(world, handCarryKg)` builds the whole read model from the
world and the body in one call, and the shell calls it once per rendered
frame: nothing is stored between frames, so a readout is never a projection
the body has moved on from.

It carries the world's rows — the clock label, what the survivor is doing, the
pace the body credited against the pace asked for, the actual grade and the
grade underfoot, the surface, position, elevation, the route left, the
odometer, and any refusal in force — and the body's rows: glycogen and the
refill cap, the legs' damage, each group's tank with its share of the step's
effort against that group's own sustainable limit, the watts split by the act
the world advanced, the legs' strength, and the capped or held group count.

`PacePresetsMps` is the dev walk's own data: the five paces the keys choose,
in metres per second. The world takes a pace; it does not know about keys.

## The world in the dev walk

The strip is a `Route` built at startup: 100 m of flat road, a 60 m hill at
+8%, an 80 m descent at −6%, then 200 m of flat — every stretch on the
model's neutral surface fallback, so the strip exercises grade and pace rather
than terrain. The route is the only source of the ground: the drawn profile is
the route's own elevations, and the grade and surface the body moves on
are read from the same route, so the ground under the figure is the ground in
the meters. The profile reaches the screen through the model's own display
door — `Meter.Pixels` at a `PixelsPerMetre` scale — so drawing never reaches
into a quantity for its raw number.

The grid is the world's, not the frame's. The shell hands the world the real
seconds of the frame — clamped so a stall (window drag, breakpoint) pauses the
dev clock instead of dumping world time in — multiplied by the DEV time scale,
and the world advances whole world-clock minutes out of it, shortening a step
only to land on an event. The dev time scale multiplies how fast real seconds
reach the world; it never changes the step.

The survivor is a view of the world's read: the figure stands where
`PositionMeters` puts it on the drawn profile, walks a distance-driven cycle
(one cycle per 1.4 m of advanced travel) that eases to stillness when the
walking stops, and carries or does not carry the 20 kg one-hand can in its
arm. The camera is a `Camera2D` parented to the figure, with no smoothing and
no edge limits, so the character sits at the centre of the view for the whole
walk and the world streams past.

The drawn ground runs flat past both ends of the strip so the centred camera
never shows a void at the ends. The earth fills under the whole profile with a
darker soil band hugging the surface line, so grade reads as slope. The
surface carries seeded, world-recorded figureed decoration: every ~7 m a jittered grass
tuft, rock, or surface tick, with pebbles scattered in the soil, and a
distance post with a label every 100 m so progress is readable. A distant
ridge silhouette scrolls at 0.3× of the camera's speed behind the strip.

## Controls

- A/D or Left/Right — walk in that direction at the selected pace.
- 1-5 — pace presets: 1 stand 0.0, 2 slow 1.0, 3 walk 1.4, 4 brisk
  1.8, 5 fast-march 2.4 m/s.
- C — toggle the 20 kg one-hand can.
- Z — sleep eight hours: an activity the world ends on the hour itself.
- R — rest, awake, until the legs' tank is back at 60%: an activity the world
  ends on the body's own state.
- L — append a row with the current state to the session log.
- +/- or mouse wheel — dev time scale, 1× to 120×.
- Esc — quit.

The shell gives the world an activity when the survivor decides something —
a key pressed, a preset chosen, the can picked up — and not while a key is
merely held: an intent is a decision, and the world commits the pending time
whenever it is handed a new one. An intent the world has finished (a walk that
arrived at the end of the strip) stays finished until the survivor decides
something new.

Headless verification drives the same scene with command-line user args
after `--`: `--autowalk <preset index>` walks right at that preset, and
`--start-m <metres>` and `--scale <index>` set the spawn and the dev time
scale.

## HUD

A right-side panel, updated once per rendered frame from a fresh readout:
clock and activity, credited speed against the pace asked for, the live grade
against the actual one, the pace preset, the DEV time scale, a glycogen bar
with the refill cap, the three tank bars with watts against line (a "!"
marks a group over its line), legs strength, muscle damage, the capped or held group
count, the carry state, and the world's own rows — where the survivor is, how
high the ground has taken them, what is left of the route, the surface, and
any refusal in force, in red when there is one. The controls are printed in
the panel footer.

One advanced world-clock minute can move a tank by most of its range, and at a
high dev time scale such minutes arrive in bunches, so the displayed bars and
percent figures ease toward the sim's values instead of snapping to them — an
exponential approach with a one-second tau, display-only: the world's numbers
are never rewritten, and the watts-against-line columns and flags stay on the
readout.

## Session log

The playground writes its own timeline file so a played session leaves numbers
behind: `user://logs/walk-session-<timestamp>.md` in the engine's user
directory, outside the repository. A row goes in every fifteen advanced
world-clock minutes and on the L key, in the harness timeline's column format —
time, doing, km/h, glycogen, ceiling, muscle damage, each group's tank against its line
with the line marked, strength, capped — plus the world's own columns: the
position in metres, the elevation, the surface, and the grade the body moved on.
The recorder reads readouts only; it never drives the world, and the
file closes cleanly on quit.

## Not in v1

No save or persistence in the playground, no enemies, no food, and no world
beyond the test strip. The world's own save shape (`WorldState`) exists for the
real shell to use.
