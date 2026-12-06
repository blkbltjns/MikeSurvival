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
  and the C# behind it — which build the world, the look, and the readout
  from code. `Main.cs` holds the scene and the frame; `Palette.cs` holds the
  day's light; `SkyLayer.cs`, `Backdrop.cs`, `GroundRenderer.cs`,
  `TerrainDeco.cs`, and `Foreground.cs` draw the view; `PlayerFigure.cs`
  draws the survivor; `Grade.cs` washes the frame; `WalkHud.cs` is the
  readout with hover-over explanations on every row; `StatsInspector.cs`
  is the toggleable 3-column All-Stats Inspector and hover tooltip catalog
  covering all 41 modeled stats; `AudioController.cs` plays real field-recorded
  audio from `godot/audio/` (terrain footsteps, exertion breathing, heartbeat,
  weather loops, wildlife, and foley); `SessionRecorder.cs` writes the log. A fixed logical view
  (1600x900, `canvas_items` stretch) is set in `project.godot`, so the
  framing and the readout are the same on any window.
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

The strip is a `Route` built at startup: 24 rolling stretches totaling 1,600 m
that cycle frequently through all eight surfaces (`grass`, `dirt`, `rock`,
`snow`, `gravel`, `sand`, `mud`, `road`) and steep climbs and descents
(`+5%` to `+14%`, `-2%` to `-12%`). The first climb begins 20 m from spawn,
and every surface appears within the first 500 m, while the full mile-long
profile still supports sustained climbs, descents, and cruise runs. The route
is the only source of the ground: the drawn profile is the route's own
elevations, and the grade and surface the body moves on are read from the same
route, so the ground under the figure is the ground in the meters. The profile
reaches the screen through the model's own display door — `Meter.Pixels` at a
`PixelsPerMetre` scale — so drawing never reaches into a quantity for its raw
number.

The world's step is a quarter second here, where the recorded scenarios run a
world minute: a step is how long a decision waits before the body acts on it,
and holding a key has to walk now. Everything below the step is the model's
own.

The grid is the world's, not the frame's. The shell hands the world the real
seconds of the frame — limited so a stall (window drag, breakpoint) pauses the
dev clock instead of dumping world time in — multiplied by the DEV time scale,
and the world advances whole world-clock minutes out of it, shortening a step
only to land on an event. The dev time scale multiplies how fast real seconds
reach the world; it never changes the step.

The survivor is a view of the world's read: the figure stands where
`PositionMeters` puts it on the drawn profile, walks a distance-driven cycle
(one cycle per 1.4 m of advanced travel) that eases to stillness when the
walking stops, and carries or does not carry the 20 kg one-hand can in its
arm. The camera is a `Camera2D` parented to the figure, with no smoothing and
no edge limits, so the world streams past at the survivor's own pace; it looks
124 px above the feet, so the walk sits low in the frame and the country above
it has room. The drawn ground reaches well past both ends of the strip, so
the camera never shows a void at the ends.

## Controls

- A/D or Left/Right — walk in that direction at the selected pace.
- B — cycle biome/surface underfoot (`grass`, `dirt`, `rock`, `snow`, `gravel`,
  `road`, `sand`, `mud`) immediately on a live 1.6 km test stretch without
  resetting body state or clocks.
- Up / Down — adjust live slope grade in 2% steps from `-16%` to `+16%`.
- N (or `Shift+B`) — return to the mixed rolling 1.6 km route.
- T — toggle cruise (auto-walk, reversing cleanly at either end of the route).
- 1–5 — pace presets: 1 stand 0.0, 2 slow 1.0, 3 walk 1.4, 4 brisk
  1.8, 5 fast-march 2.4 m/s.
- P — cycle backpack load (0, 5, 16, 25 kg).
- C — toggle the 20 kg one-hand can.
- E — eat a 600 kcal meal.
- D — drink 0.5 L water (`Shift+D` drinks 0.5 L electrolyte water with 500 mg Na).
- G — cycle clothing kit (light 0.55 clo, trail 0.95 clo, winter shell 2.2 clo,
  arctic parka 3.4 clo).
- F — toggle between real food/water survival mode and ambient fed/hydrated mode.
- Space — jump (`Jump` act, 5% off the legs' tank or refusal).
- Z — sleep eight hours: an activity the world ends on the hour itself (or
  early on thermal wake-interrupt).
- R — rest, awake, until the legs' tank is back at 60%: an activity the world
  ends on the body's own state.
- W — cycle weather (clear, wind, rain, snow, storm), driving live ambient
  temperature, wind speed, humidity, precipitation, and solar load.
- [ / ] — nudge ambient air temperature down or up by 5 °C.
- Tab / I (or click **All Stats** on the HUD) — toggle the live 3-column
  All-Stats Inspector panel. Hovering any stat row on either the right HUD or
  the inspector displays a floating plain-English explanation of what the stat
  measures, what drives it, and its physiological thresholds.
- V — mute or unmute audio.
- L — append a row with the current state to the session log.
- +/- or mouse wheel — dev time scale, 1× to 120×; 0 or Backspace pauses.
- Esc — quit.

The shell gives the world an activity when the survivor decides something —
a key pressed, a preset chosen, the can picked up — and not while a key is
merely held: an intent is a decision, and the world commits the pending time
whenever it is handed a new one. An intent the world has finished (a walk that
arrived at the end of the strip) stays finished until the survivor decides
something new.

## The look

Every layer takes its colour from `Palette`, one table of keyframes through
the day interpolated by the world clock: the sky's three-stop gradient, the
sun's own colour and glow, the haze, the light that falls on the ground and
the body, the clouds, and how many stars show. A layer never carries a colour
of its own beyond its material, so the whole scene turns together and dawn,
noon, golden hour, and night each read as themselves.

The view behind the survivor is drawn in the order depth asks for: the sky in
its own canvas layer, which does not scroll; three bands of country at 0.12×,
0.30×, and 0.55× of the camera's speed — a snow-capped range, forested hills,
and a treeline of firs — each tinted by the day's light and washed toward the
haze by its distance, with the peaks faceted so the sun's side catches the
light and the far land goes to silhouette at night; then the ground.

The ground is drawn as material and depth. Each stretch of route takes its own
surface's colours — its lit top, its soil, its deep tone — from a table
covering every surface the model names, the soil falls from the lit body to
the deep tone in bands with a wandering seam between them, broad tonal patches
and stones keep a long surface from reading as one fill, and the boundary
between two surfaces is carried a little way into the next so ground changes
shade rather than cutting off. The surface itself carries a lit layer with an
organic lower edge and its own scatter by material — grass blades, gravel,
snow, sand, mud, rock — with the crest line the sun catches, and seeded props
above it: grass tufts, rocks, surface ticks, and a distance post with a label
every 100 m.

The survivor is a body rather than a symbol: hips, a tapering trunk,
shoulders, a neck and head, and two limbs apiece with knees and elbows, each
segment tapered, shaded by the hour and rimmed on the sun's side. The walk
cycle is distance-driven — the thighs swing, the swinging knee folds, the arms
answer opposite, the body rises over the planted leg — and the pose answers
the ground and the body's own state: a lean into a climb, a slouch as the legs
tire or the store runs out.

A dark bank of grass, reeds, and stones moves past in front at 1.45× of the
camera's speed, framing the walk from below. Above everything, a wash of the
hour's colour and a soft darkening at the frame's edges tie the layers into
one image; the readout sits above that so its figures stay crisp.

## Weather

`WeatherState` is the kind — clear, windy, rain, snow, or storm — and how hard
it is going, 0 to 1. It drives both the scene's look (overcast, wind sway,
rain streaks, snow flakes) and `World.Environment` (ambient temperature with
diurnal swing plus user `[` / `]` offset, wind speed, relative humidity,
precipitation wetness, and daylight solar load).

## Audio and biomechanical footstep cadence

`AudioController` plays real field- and studio-recorded audio from
`godot/audio/` (sources and licenses in `godot/audio/CREDITS.md`), driven
directly by `WorldReadout` and `WeatherState`:

- **Biomechanical footstep cadence** (research in
  `docs/research/gait-cadence-foley-review.md`): stride spacing is never a
  fixed metronome. Mean step length shortens on rougher and steeper terrain
  (`0.73 m` on `road` down to `0.60 m` on `rock`), modulated by a slow
  $1/f$-style pink-noise drift, terrain/slope/fatigue-scaled step-to-step
  variability (`2.5%` CV on `road` up to `18.5%` on `rock`, elevated further on
  steep descents and under leg fatigue), and paired foothold-adjustment steps
  (short stutter-step or brief reach followed by a compensating plant) on
  uneven ground. High dev time scales (`×5`–`×120`) cap audio cadence to a
  natural walking rhythm and soften volume.
- **Per-step acoustic diversity:** Each surface draws from a shuffle-bag of
  6–10 studio-isolated recordings routed through alternating left/right audio
  buses with subtle stereo pan, per-step low-pass tonal variation, left/right
  asymmetry, pack-weight pitch/gain shifts, and staggered (`14–56 ms`)
  probabilistic micro-detail layers (grit scuff, dry leaves, rain/mud
  splashes, heavy-pack cloth shift).
- **Vitals, weather, and diurnal/biome soundscape:** Live exertion breathing
  synced to `BreathingRateBpm` (steady above 18/min, heavy panting above
  30/min), faint heartbeat under extreme cardiac strain or tunnel vision, and
  action foley for eating, drinking, jumping, and gear changes. Environmental
  ambience responds to time of day, elevation, terrain, temperature, and wind:
  pure breeze crossfades into exposed alpine ridge wind on high `rock`/`snow`
  sections and howling storm wind above `5 m/s`, while a flowing valley creek
  fades in along the lower sandy/muddy reach (silenced below `-3 °C`). A
  four-phase diurnal cycle shifts from a lively dawn chorus (04:45–09:30) into
  a quieter midday bed with warm-meadow insects (`>= 17 °C`), evening/night
  valley chorus frogs (`>= 7 °C`) and crickets (`>= 6 °C`), and crisp cold-night
  stillness (`< 6 °C`). Dedicated stereo-panned, distance-filtered buses
  (`EnvOneShot`, `EnvCreak`) place non-bird and wildlife events off-center in
  the landscape: straining timber creaks in strong wind (`>= 5.2 m/s`), flushed
  wings when walking through woodland grass/dirt, pine red squirrels, ruffed
  grouse drumming, dawn/dusk elk bugles, alpine/cold-weather ravens, Great
  Horned Owls, distant coyotes, and wolf pack howls on cold nights.

Rain and snow are drawn in screen space in their own layer in front of the
world, so they pass the camera rather than sitting in the world: rain as
slanted streaks — darker than the pale sky above the horizon and lighter than
the soil below it, because rain reads by contrast and it falls across both —
and snow as drifting flakes that sway on the gust. A hard rain also lays a
grey veil over the far country. The gust itself is one clock in `Main`: a slow
swell on the weather's own wind that every sway in the scene reads, so the
grass, the reeds, and the slant of the rain move together.

## Headless verification

It drives the same scene with command-line user args after `--`:
`--autowalk <preset index>` walks right at that preset; `--start-m <metres>`,
`--scale <index>`, and `--hour <hour of day>` set the spawn, the dev time
scale, and the clock; `--weather <clear|wind|rain|snow|storm>` with
`--weather-intensity <0-1>` sets what the sky is doing; and `--shot <png
path>` with `--shot-frames <count>` renders that many frames, saves a still,
and quits, which is how the look is inspected without a person at the
keyboard.

## What a frame costs

Only what the camera can see is drawn. The strip is 1,600 m long, and the detail
laid along it — surface scatter, buried stones, tonal patches, grass tufts,
rocks, pebbles, posts, the near bank's clumps, the backdrop's firs and peaks —
is placed once and then culled each frame against the window the camera has on
it, which differs per layer by that layer's scroll fraction. A ground run off
the frame is skipped whole, and its surface layer is built only from the
samples on screen. Drawing every feature of the whole strip each frame cost
21,000 draw calls and left the walk at 2-3 frames a second; culled, it is
about 800 draw calls at 60.

## HUD

A translucent panel down the right edge, paired with a top-left route
elevation minimap (`RouteMinimap`), a bottom-left recent-event feed, and a
subtle dark edge overlay when tunnel vision rises, updated once per rendered
frame from a fresh readout: the day and clock with time speed and cruise state;
activity and actual pace (highlighted when capped) with air temperature;
position, elevation, walked distance, grade, and surface; the body's felt words
(legs, thermal, hydration, hunger, cardio, and taxed arms/back); cardio, heat,
clothing, and hydration readouts (heart rate BPM, breathing rate, core/skin
temp, shivering or sweat rate, clothing clo/wetness, dehydration bar, stomach
fluid, and plasma sodium mmol/L); fuel and body mass (glycogen with refill-cap
tick, liver glycogen, stomach kcal, live mass and fat mass); the three groups'
tanks with strength percent and live watts against their current degraded
sustainable limits; damage, cap count, max one-hand carry, and current load;
any vital warning, refusal, or out-of-fuel alarm; and the keybinding footer.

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

No save or persistence in the playground, no enemies, no inventory items
beyond test meal/drink/clothing toggles, and no world beyond the test strip.
The world's own save shape (`WorldState`) exists for the real shell to use.
