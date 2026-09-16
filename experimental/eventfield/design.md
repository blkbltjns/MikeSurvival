# Event Field — Design

A simulation style where time is discovered, not ticked. The working name for
the experiment is event Field.

## The state space

The world is a set of dimensions — the tracked quantities. A point in the
state space assigns a value to every dimension; the simulation's state is one
such point. Time is one dimension among them, and the trajectory of the world
is a path through the space parameterized by it. Between events the
trajectory is known exactly, so there is nothing to simulate there: the world
lives at its events.

Dimensions come in three kinds:

- **Parameters** — select which rate law runs and what constants it carries
  (slope, surface). They change at discrete points; they are never integrated.
- **State** — the quantities that flow (fuel, hunger, fatigue, position,
  clock). Their update over an interval is closed-form.
- **Derived** — computed from other dimensions each time they are read or
  recomputed (walking speed from slope and fatigue).

## The cascade law

Every dimension is a closed-form step function of its parent dimensions and
the elapsed time:

    value(t + Δt) = f(parents(t), Δt)

A change at the root — a Δt — cascades once through the trigger graph in
topological order, and the cascade is one move: t and t + Δt are two points
in the state space joined by that edge. Because every update is closed-form,
the magnitude of Δt carries no error; one second and one hour are equally
exact. No dimension may depend on itself within one step — a dimension that
cannot be written as a closed-form step function of its parents is outside
this model until it is refactored into one.

## The trigger map

A sparse matrix over the dimensions: an edge from A to B means B's update
function reads A. The map is the spreadsheet's dependency graph. A change
entering at any dimension recomputes only the dirty subtree below it; a node
reachable by two paths computes once, which keeps the map a DAG and the
propagation terminating.

Interrupt conditions are dimensions in this map — boolean nodes whose parents
are the quantities they watch (`hunger ≥ target`, `walked ≥ 500 m`,
`fuel ≤ floor`). A trigger flipping from false to true is an event.

## Events

An event is a threshold crossing on a dimension: a dimension, a comparison, a
magic value, an effect — the magic value being where something happens.
Crossing one is the only thing that happens in this model. Hunger hits 6,
position reaches the end of a stretch, the pace ceiling crosses the asked
pace, the clock reaches an arrival time — all events. The earlier two-family
framing (crossings versus kinks) collapses: a kink is an event whose effect
is swapping another dimension's rate, not a different species of event.

The magic value comes from one of two places:

- **Solved from the trajectory** — the threshold is a target the dimension
  must reach, and the crossing time comes from inverting the dimension's
  update law (hunger target, fuel floor, walked-distance goal).
- **Read statically** — the value is a fact of the map, the schedule, or a
  law's own boundary (a stretch ends at 2,400 meters; a visitor arrives at
  18:00; the slope where Tobler's function crosses the pace ceiling). No
  inversion; a lookup.

Crossing has one of two effects: **flip** a boolean the walk consumes (the
goal stops the walk), or **swap** a parameter — slope, surface, sleep state —
whose change re-derives the rate laws downstream. An external act (an
arrival) is an event on the clock whose effect changes parameters; it
competes in the same minimum.

## The event loop

    stock the events → solve each for its crossing time → take the minimum →
    cascade to that instant → apply the effect → repeat

Per piece — the interval between two events — every event solves to one of
three outcomes: a crossing inside the piece (a candidate for the minimum), a
crossing beyond the piece's horizon (it drops out; the kink fires first and
the event re-solves against the new piece), or no crossing at all (the
trajectory is monotone away from the threshold).

Solving is cached by the trigger map: an event whose ancestors' rates did not
change keeps its previously solved crossing time; only the dirty subtree
re-solves after an event.

The loop is stateless between events. When nothing arrives and no event
crosses, the world waits and costs nothing — time does not flow where
nothing happens.

## Inversion

Solving an event means running the dimension's growth rule backwards: write
the forward rule, set it equal to the magic value, solve for the elapsed
time. Each forward shape has one standard backwards move:

| forward shape | backwards move |
|---|---|
| linear (constant rate) | division |
| fixed factor per hour (tau) | logarithm |
| quadratic (coupled rates) | quadratic formula |

Inversion composes: since the inverse of a composition is the composition of
the inverses in reverse order, an event deep in a chain solves layer by layer
with numbers — invert the event's own law at the magic value, feed the
resulting parent-target into the parent's inverse, and so on down to Δt. No
variable is carried symbolically back to time. Each layer must be monotone
on the piece, which the piece structure guarantees; where a dimension
reverses direction, the kink split it into two monotone pieces.

an event whose node reads several parents has no single chain: its parents'
closed forms compose into one small equation in Δt, solved once per piece.
The composed shape is still one of the standard moves in this model.

## Trajectory classification

Every law is classified at design time as **invertible** (solves back to
time exactly through the table above) or **staircase** (no closed inverse:
its continuous trajectory is replaced by planted thresholds in its own
output — piecewise-constant pieces, each trivially invertible, exact in the
limit of fine steps). The staircase thresholds are ordinary events in the
same minimum; nothing outside the law changes. The two-pool refill — a sum
of two exponentials, fast and slow — is the shape that staircases; sums of
different shapes have no closed inverse, while chains of the invertible
shapes compose fine.

## Evaluating between events

Any dimension at any time is a forward evaluation of its closed form from
the last event's state: `value(t) = f(t − lastEvent)`. Queries — a rendered
frame, an inspection — never advance the queue; they read. Curvature is not
error: the evaluation is exact at the time asked, and off-screen actors are
simply not evaluated.

## The walk, minimally

A first slice to make the style concrete.

World dimensions:

| dimension | kind | unit |
|---|---|---|
| clock | state | hours |
| position | state | meters along the route |
| slope | parameter | percent |
| surface | parameter | enum |

Body dimensions:

| dimension | kind | unit |
|---|---|---|
| fuel | state | percent of store |
| hunger | state | 0–10 |
| fatigue | state | percent |
| walking speed | derived | meters/second |

Trigger edges (sparse):

- slope → walking speed
- fatigue → walking speed
- walking speed → position, fuel drain rate, fatigue
- slope, surface, walking speed → fuel drain rate
- fuel drain rate → fuel
- fuel → hunger rate
- hunger rate → hunger
- hunger → hunger-target event
- position, walked distance → walked-distance event
- clock, walked duration → walked-duration event
- position → stretch-boundary event
- fuel → fuel-floor event

Every law in the walk is linear inside a piece — rates hold at their
start-of-piece values — so every event is a division, and the piece
boundary, not the clock, is what keeps the rates honest.

The map's route is an ordered list of stretches, each a length in meters, a
slope in percent, and a surface; the survivor's position is which stretch and
the meters into it. Town is the end of the last stretch.

## The calendar world

The prototype implements the loop as a world with one cache and one rule of
motion in effect. State is committed at events: on landing, the closed-form
laws carry every dimension forward by the solved Δt, the cursor rolls across
the stretch boundary, the rates re-derive from the new state, and the event
instant becomes the new cache timestamp. Between events the cache is valid
and every read is a formula over it.

A read is pure and bounded. Purity: it touches nothing — the cache, the
clock, the log, and the event counter are identical before and after any
number of reads, and repeated reads at the same instant return the same
values. Bounded: it never projects past the piece's next event — the rule
of motion is a closed formula only up to there, so a read whose instant
lies beyond the horizon clamps its elapsed time to the horizon and the
camera holds still until the loop lands on that event. Consequence for a
60 fps frame loop: consecutive reads differ by at most two frames' worth
of motion (one frame frozen at the horizon, one resuming from the event),
the world lands identically no matter the frame density, and a read at the
current clock is exactly the committed cache.

Two policies keep the loop honest against arithmetic dust, and both live in
the unit types, not the loop:

- **Sealed values** — the units live in their own assembly and the raw
  number inside every type is `internal`, so nothing outside the unit
  family can touch it: C#'s smallest friend unit is the assembly, and that
  boundary is compiler-enforced. Quantities enter through factories,
  compose through operators whose signatures carry the units
  (`MetersPerHour × DurationHours → Meter`), and leave only through named
  dimensionless doors: a percent's `Fraction()` and every division of one
  quantity by another return a `Fraction`, a real type with its own
  arithmetic whose `Exp` and `Log` host the transcendentals. Bare numbers
  appear only as named constants whose names carry their unit
  (`SpeedMps.FromKmh(6)`, `KcalPerKilometer.Kcal(60)`). No law, no read,
  no test touches a raw value; conversions between scales (m/s to m/h,
  meters to kilometers) live inside the operators that bridge them.
- **Comparisons round before they decide** — every comparison operator
  rounds both sides first: distances to the micrometer, times and percents
  to nine decimals (≈ 4 µs of clock). Stored values keep full precision;
  only the yes/no answers absorb the dust. `Equals` and `GetHashCode` are
  consistent with it.

The factory doors also check the domain, on the rounded value: fuel and
fatigue are 0–100, hunger 0–10, distances, speeds, durations and rates
non-negative, the clock 0–24. Walking fatigue saturates at 100 —
exhaustion is a ceiling, not an overshoot — so its law clamps before the
check. Operators between events keep full precision, so committed
round-off dust never trips a door.

Two commit rules are applications of that policy:

- **Boundary roll** — a boundary landing of 1,999.9999998 m compares equal
  to the 2,000 m stretch end, so the cursor rolls and a piece never
  inherits the previous stretch's slope.
- **Goal ties** — when an act's distance goal coincides with a boundary,
  the remainder rounds to zero; the commit sees the zero and ends the act
  at that event instead of waiting for an event that will never fire.

A piece's horizon lives on the absolute clock (`HorizonAt`), not as a
duration from act-open; events re-offer it from the current cache instant,
so intervening events cannot drift an act's end time.

## Acts and the brain

The survivor's decisions are a queue of acts — walk a distance, rest to a
fatigue target, sleep a planned stretch. Opening an act commits to a mode,
its own end conditions (a distance left, a wake hunger, a fatigue target),
and an absolute horizon. When the act ends — goal, horizon, or an internal
event — the next act opens; with no acts left the world rests on, which
costs nothing. Acts land on the same calendar as every other event: a late
arrival keeps its own landing time, the world does not wait for it, and its
effect is an ordinary parameter swap.

A walk carries a direction: toward town or back along the road. The body
pays the same either way — the odometer and the distance goal burn
magnitude, and the pace comes from the ground's grade — while the cursor
rolls the way it is travelling, crossing stretch boundaries in either
direction. Town and the road's start are events like any other, so arriving
ends the walk as an event. An act that opens with nowhere to go — a zero
goal, walking back from the start, walking on from town — settles at its
opening instant, because a zero-length delta could never be an event.

A player decision is an act landing now: the in-flight piece is committed
up to the read instant, the queue is replaced, and the chosen act opens.
No event can hide in that span, since the loop would already have landed
on it.

The map also carries the ground's profile: each stretch's grade lifts the
route by `length × grade`, so elevation at any position is the accumulated
climb. The simulation never reads it — it is the terrain the camera draws
and the height the walker stands at.

## Visibility

A second cursor — the bear — rides the same calendar with no body and no
brain: a map position, a speed, and a rule of motion (position decreases as
it walks toward town). Its sight crossing is an event like any other: the
separation to the survivor is piecewise-linear (closing at the sum of both
speeds while the survivor approaches), so the crossing is one division.
Crossing the sight radius in is an event — the bear joins the render set and
halts; opening past the leave radius out is another — it leaves the render
set. Enter and leave are the same primitive at two thresholds, and both
positions are absolute on the map (stretch prefix plus offset), never mixed
frames.

Frames read through one camera function: per frame the shell advances the
calendar to the frame's world time — processing every event up to it, in
order, exactly — then reads each visible thing's formula. The demo day runs
on nine processed events; every drawn line between them is one evaluation.

The visual demo (`EventField.Visual`) draws that split on screen: a dim
world-truth strip where everything is simulated always, above a camera
strip that is the render set — the bear exists there only between the
sight and leave events, and the ground where it approaches stays blank.
In-view and out-of-view status lines name the difference, sleep shows its
eight formula-held hours as one jump, and the footer counts frames read
against events processed. The renderer maps quantities to cells through
the named doors (`Meter.Cell`, `Fraction.Cells`); it never does raw
position math.

The playable demo (`godot/`) is the same engine as a game: a side-on road
profile — flat forest, a rock climb, more forest, town at ten kilometers —
with the walker drawn on the terrain at the height the grades put it, a
sky that follows the clock, and the body's fuel, fatigue and hunger on
screen. Holding a direction opens a walk act; resting, eating, sleeping
and starting a new day are act opens too. The bear is visible only inside
its sight events, and the truth strip along the bottom shows the whole
route with every cursor on it, in view or not.

It is built as an instrument for reading the model rather than as a game
with a score. Each body quantity is shown as its value, its rate per hour,
and the law that produced that rate in the numbers it used — the fuel row
prints the draining rate against resting metabolism plus the walking term,
the fatigue row prints either the walking rate scaled by pace or the tau
decay, hunger prints its emptiness factor. A chart carries the last three
hours of fuel, fatigue, hunger and pace with a tick where every event
landed, so the shape of the laws is visible while they run. A tracked panel
lists everything the world knows — landmarks and the bear — with its
distance, whether it is in the render set, and which side of the frame it
lies on. The ground itself is editable while playing: presets swap the
route, and the grade underfoot can be raised or lowered a percent at a
time — each edit is an event, the cache stays where it is, and the piece's
rates re-derive from the new ground.
