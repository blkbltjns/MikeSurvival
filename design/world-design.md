# The World — Design

The world the survivor moves through: a route, a clock, the body, and what the
survivor is doing. It lives in `MikeSurvival.Model` beside the body, on the
same netstandard2.1 surface and under the same contract gate — every quantity
it shows or takes is a typed unit, and no member of its surface declares a raw
double.

## The route

`Route` is the ground: an ordered list of `Stretch` records, each a length, a
grade in route order (rise over run, positive where the ground climbs as
position increases), and the surface name the body's terrain table is keyed
by. The route answers where a position falls, how much stretch is left in a
direction of travel, the grade facing that direction, the surface underfoot,
and the height the grades put the ground at. It is immutable and inert: a
route never advances time and never moves.

Position is metres from the route's near end, held inside the route — a
position past either end reads the end. Walking back flips the sign of the
grade the body moves on, so the same ground costs what it costs in the
direction it is crossed.

## Time: steps and events

The body is a stepped integrator whose state depends on the order of its ticks
— coupling countdowns armed by drains, and
fast and slow refill pools are all path-dependent. Nothing in the world may
solve the body forward in closed form, so the world advances it in fixed steps
of its own `StepLength`. The recorded scenarios run a world-clock minute: the
harness timeline's step, and the coarsest that keeps the fast refill pool
honest. The walk playground runs a quarter second, because a step is also how
long a decision waits before the body acts on it — a survivor who holds a key
should walk, not stand until the next world minute — and a finer step is
strictly the more faithful integration of the same laws.

A frame hands the world the real seconds it took; the world adds them to
`WorldState.PendingSeconds` and advances whole steps out of what it has. The step
grid hangs on the world's own monotonic `ElapsedSeconds`, never on frames, so
the same span of world time leaves the same state however it was delivered.
Two clocks carry that: `HourOfDay` is the phase of the day, which wraps at
midnight and is what the body's circadian term and a planned wake hour read,
while `ElapsedSeconds` is the monotonic total, which never wraps.

A step is shortened only to land exactly on an event:

- **The ground changing underfoot** — the stretch edge ahead, at the pace the
  last step was credited. The pace is assumed constant across that one step,
  which is the same assumption the body's own step makes.
- **The route running out** — the same edge, at distance zero, which ends the
  activity.
- **An hour an activity ends at** — the instant is fixed when the activity
  opens, so an hour already past is sought in the day ahead rather than firing
  the moment it is reached.

Player intent is an event too: giving the world a new activity advances the
pending time to that instant at the old activity, then opens the new one. A
decision lands when it is made rather than at the next step.

Sleep dilates the clock — the world clock's own ×20 while the current activity
is sleep — but it never changes the step. Asleep, a real second is twenty
world seconds, so a frame advances twenty times as many steps; each is still one
world minute of body.

## Reads

Between steps the world is read, not advanced. `PositionMeters` projects the
pending time at the pace the last step was credited, held at the route and
at the next event; the elevation, surface, and distance-left reads follow the
projected position, while `SurfaceName` for the body's step is the ground
underfoot at the *settled* position. Every body quantity stands at its last
advanced value — the tanks do not interpolate — and a read never changes
anything, which the suite pins.

## Activities

`Activity` is what the survivor is doing: the pace asked for, the hand load
carried, whether the act moves the body, and — for the activities that end on
their own — the condition that ends it. `Locomotion` walks at a pace in a
direction until the world is told otherwise or the route runs out; `Idling`
stands, holding whatever the hands hold, and is what the world rests on with
an empty queue; `SleepingUntil` sleeps to an hour of day; `RestingUntil` rests,
awake, until a group's tank is back at a target.

Activities sit in a queue, so they need one shared type. The body's own acts
stay immutable records with compile-time overload dispatch: the world lowers a
`Locomotion` onto the walk act or the one-hand carry, an `Idling` onto the
stand or the sustained hold, and sleep onto the stand with the body asleep.
The activity is the survivor's intent, not the body's answer — the body's caps
still decide the pace, and the pace it credits is what moves the survivor.

The world keeps a bounded log of what happened: the ground changes, the
arrivals, the activities opening and ending, each stamped with the world
seconds it happened at. The session log and the tests read that log.

## Refusals

A refused act is not a stopped world. The body refuses an act at initiation
when its demand is above the strength floor and the group cannot pay it; the
world then advances the stand for that step, keeps the clock running, and reports
the refusal in plain words. Time passes whether or not the survivor can do
what they meant to.

## Persistence

`WorldState` is the world's whole save: the phase of the day, the monotonic
elapsed time, the position, the odometer, the direction, and the pending
seconds. It carries the same `Clone`, `ToDictionary`, and `FromDictionary`
shape as the body's state, so a session saves the body and the world as two
frozen dictionaries and restores both exactly. Nothing recovers while the
world is not being run.

## What the world is not

The world does not know about keys, cameras, pixels, or engines: the shell
maps its controls onto activities and draws the route's own elevations, so the
ground the figure stands on is the ground the body moves on. The world
also does not solve the body: there is no closed form for a tank, a pace cap,
or a hold, and the world never pretends otherwise. What it solves exactly is
the world's own geometry and clock — where the ground changes, when the route
ends, what hour it is — and those instants are exact to the microsecond.
