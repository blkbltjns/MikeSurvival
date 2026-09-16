# event Field — Thoughts

The conclusions by topic: the questions asked, the answers reached, and
the examples that shaped them. For the chronological journey — what was
asked, what was answered, where the pushback landed — see
`train-of-thought.md`. The design doc (`design.md`) states the settled
design; this file keeps the reasoning and the dead ends worth
remembering.

---

## 1. The question that started this: what happens between events?

The simulation computes the world only at events. But a screen draws 60
times a second. If nothing is computed between events, what is the screen
drawing?

The answer: **between events, where everything is isn't unknown — it's a
formula.** When the simulation lands on an event it records the state and
the rates in effect: "he's at 4,000 meters, walking 1.4 m/s, flat for 140
more meters." So "where is he 0.048 seconds after that?" is one
multiplication: 4,000 + 1.4 × 0.048 = 4,000.07 meters. Exactly.

A frame is a question, not a step. The shell converts wall-clock time to
world time, asks each visible thing for its value at that instant, gets
formula answers, draws. The simulation's calendar never learns that a
frame happened.

Game engines interpolate between physics ticks because a tick-based sim
has no idea where anything was between ticks. Here the formula *is* the
between-ticks answer, so the read is exact at any timestamp. Frame-perfect
for free.

---

## 2. "But position must be evaluated every frame"

Yes — and that is fine. Walking at 1.4 m/s at 60 fps means the survivor
moves 23 millimeters of world per frame. Frame 1: 4,000.000 m. Frame 2:
4,000.023 m. The smooth walking motion on screen *is* the sequence of
these read-offs. Evaluating the formula is what movement is.

Even the walk-cycle animation is a read: stride phase = distance walked ÷
stride length. One division.

The comparison that matters: a tick engine produces the position by
integrating physics and updating state 60 times a second, then draws.
This design produces it by one multiply, then draws. Same pixels,
vastly different machinery behind them. And drawing one sprite on the
GPU costs thousands of times more than the multiply that decides where
it goes — the render was always going to dwarf position-finding in any
design.

---

## 3. The objection: "velocity depends on things that trace back to time"

Velocity depends on slope and fatigue. Slope doesn't trace back to time
at all — it's a cached constant until a boundary event. Fatigue traces
back to time through one term: `cached + rate × elapsed`. The chain is
already collapsed by the cache: at the last event, the long dependency
walk was done once and its results were written down as (value, rate)
pairs. A frame's velocity read is two multiplies, not a re-derivation
through the graph.

The distinction that does the work here: **recompute vs re-derive.**

- *Re-derive* = start from Δt and walk the whole chain, following every
  branch. What a tick engine does 60 times a second.
- *Recompute* = advance a cached number by its rule of motion. One
  multiply.

Frames recompute. Only events re-derive.

---

## 4. The objection: "the cache assumes a linear relationship"

Right — `value + rate × time` is only correct when the rate truly holds
still. Velocity in the coupled model does not: fatigue rises 6%/h scaled
by current speed, and speed falls as fatigue rises, so the rate itself
slides.

The fix: the cache stores the **exact formula of elapsed time**, not a
straight line. Walking speed from rest: `v(t) = 1.4 − 0.00117·t` (m/s),
so distance — the running total — is `s(t) = 1.4·t − 0.00058·t²`. At one
minute the naive `rate × time` says 84.0 m; the quadratic says **81.9 m**
— and 81.9 is exact, because the sliding rate was integrated once, in
closed form, at design time. A frame at 60.016 s plugs into the same
quadratic. The millisecond variation isn't lost by the frame interval —
it's inside the formula the frame evaluates.

Three rungs, depending on how the rate varies:

1. **Constant rate** — running total is `rate × time`. Division and
   multiplication.
2. **Rate varies by law** — running total is the integral: quadratic,
   exponential, etc. One closed-form formula, exact, one evaluation per
   frame.
3. **No closed-form running total** (the two-pool refill, a sum of two
   exponentials) — the **staircase**: plant thresholds in the quantity,
   hold the rate constant between marks, re-derive at each mark. Bounded
   approximation, exact in the limit, our choice of step size.

What's forbidden is a rate that varies with no describable source. Every
variation comes from a parameter that swapped (an event), a law (an
integral), or a staircase (planted marks). If you can't say which of the
three produces the wobble, the wobble isn't part of the model yet.

---

## 5. The synthesis: it's a memoization system

The whole machine restated in one sentence: **cache every quantity;
dirty exactly its dependents on change; recompute before use.**

- "Cached" — the state: position, fuel, hunger, fatigue, slope.
- "Dirty exactly its dependents" — the trigger map.
- "Recompute before use" — the cascade.

The events exist to answer the one question memoization can't answer by
itself: **when does the cache go stale?** In a spreadsheet, cells change
only when edited — invalidation is obvious. Our quantities drift on their
own. An event is the statement "the cached values stopped being valid
here." Solving the events computes the next expiry date; the cascade is
the recompute; the queue is the sorted list of upcoming expiries.

Tax-return analogy: once a year you trace everything and write a number
on a form. All year, when someone asks "what's your income?", you read
the form. The event is doing the taxes; the frame is reading the form.

---

## 6. The objection: "everything traces back to Δt — how do we avoid visiting all of it every frame?"

We don't avoid visiting what the screen asks for — we avoid visiting
everything else, and we make each visit cheap.

- At the last event: the full tree walk happened once, and its results
  were flattened into one-step formulas of elapsed time.
- At each frame: only asked-for values are read, each one multiply.

The tick engine re-walks the tree every frame for every variable of every
actor. The memoized design walks it a few times per minute and flattens
the results. The benefit is not "no calculation per frame" — that's
impossible. The benefit is that the per-frame calculation is *flat*
(depth 1) instead of a traversal (depth N), and that un-asked variables
cost zero.

Compile analogy: the event is the compile step (expensive, walks
everything, rare); the frame runs the compiled program (cheap, flat).

So the per-frame cost is honestly `operator(a, b, c) = z` — and the whole
design is the machinery that guarantees a, b, and c are always one step
from t instead of a tree. That guarantee is the benefit.

---

## 7. The honest performance ledger

For the experiment as it stands — one walker, five quantities — the
realized gain is **correctness**, and a benchmark wouldn't show more.
The performance story exists but shows up at scale:

- **Cost proportional to happenings, not to world size × tick rate.** A
  tick engine's bill is paid every frame regardless of whether anything
  happens — a hundred sleeping actors still get integrated 60 times a
  second. This design's bill is the number of events. A city of a
  thousand actors asleep: nearly nothing.
- **Time jumps are free.** Sleep 8 hours: one formula, not 1.7 million
  ticks. Half an hour of quiet walking: the three events that occur, not
  108,000 integrations. In a survival game about waiting out the cold,
  this is the difference between the time system being possible and
  being unaffordable. Memoization alone can't buy this — memoized values
  still need to know *when* they go stale, and only the event structure
  answers that.
- **The per-frame reads were never going to be cheaper than a multiply
  in any design.** They are the irreducible rent of drawing something.

Two cuts, not one: **memoization** makes each visit cheap; **selectivity**
(only visible actors, only asked-for variables) makes most visits not
happen at all. Memoization alone with "every actor, every variable" is
just the tick engine with a speed-up.

---

## 8. Visibility, observation, and why frames are not interrupts

Half-insight, half-dead-end, worth keeping separate:

**Right:** "take stock only when an interrupt can happen." Waking after a
period — a duration event. Waking because hungry — a hunger event. Sleep
is three events and between them the sleeper costs literally zero.

**Right:** "it is now in sight so we need to observe it." Coming into
view is a world fact — separation crosses the view radius — so it's a
event, solved in closed form, parked in the calendar. When it fires, the
actor joins the render set. Two calendar entries (enters, leaves), not
sixty per second.

**Wrong:** "an interrupt for every frame that must be rendered." If
frames entered the calendar as events, the queue would hold 60 events
per second per visible thing — the tick engine rebuilt through the back
door, with the monitor's refresh rate as the tick. A frame is not a
world moment: drawing the survivor doesn't change him. Reads stay
outside the queue.

**And the distinction that makes observation cheap: evaluate vs
recalculate.** An observed actor is *evaluated* 60 times a second (the
irreducible multiply). It is never *recalculated* by observation — its
calendar is identical to when it was off screen, its cache valid until
the same expiry. The bear's body model cannot tell whether anyone is
watching.

---

## 9. Requirements vs the idea: the honest comparison

The idea — world computes only at events; frames only read — was checked
against the concrete requirements of drawing a walking survivor:

1. **Position known at each frame's instant** — passes: formula read.
2. **Correct at the frame's instant, not just plausibly placed** — the
   idea as originally stated could not serve an arbitrary-timestamp read.
   It absorbed the requirement by growing the **catch-up rule**: if a
   frame lands past an event's time, process due events first, then
   read. The idea bent once here, and the bend is load-bearing.
3. **Smooth motion, no snapping at boundaries** — passes, but as a
   property to verify per law: position formulas must meet at boundaries
   (they do — both equal the boundary position). A law with a position
   discontinuity would violate the requirement, and the fix belongs in
   the law layer.
4. **Input affects the world within a frame** — passes via **arrivals**:
   input enters the queue timestamped now, catch-up runs, next frame
   evaluates with the new rates. Another amendment the idea had to make.
5. **Sub-frame visibility — the genuine conflict.** If events land
   inside one 16 ms frame, the frame's catch-up processes all of them
   and draws only the final state. 60 samples cannot show 90 moments —
   that's arithmetic, not a bug. The requirement itself must give:
   short effects get a minimum on-screen duration (one frame), and
   sub-frame motion is not shown. This is the standard resolution every
   game makes, and it's a shell/tone decision.

Ledger: three passes as-is, two passes by amendment, one requirement
that gives. The method — enumerate the requirements, check each, mark
the failures — is the method; defending the idea by citing the idea is
not.

---

## 10. Brains: acts on the calendar

"Bear A sees bear B, so all that needs to be calculated so they can
decide what to do" — fair, and it's the same machinery with one new
guest: the brain.

- **Sight is a threshold.** Separation crosses the sight radius — solved,
  timed, calendared. When it fires: wake both bears, hand each an
  observation.
- **The decision is an act** — the same shape as the player pressing a
  key. It arrives at a moment, changes intents, new events get solved.
- **An act just needs a timeline to make another act, which is the
  resolution.** Acts land on the calendar; acts produce acts; the chain
  runs identically at 60 fps, 30 fps, unwatched, or fast-forwarded,
  because it lives on the calendar, not on the clock.

The honest cost note: if brains are LLMs, each decision is a model call
— potentially expensive. The event structure is what makes that
affordable: **bears think at moments, not per frame.** One decision per
meaningful event; throttle by adding an event ("this bear thinks at most
once every 5 s of world time"). Rate-limiting in a tick engine takes
counters and special cases; here it's one more threshold.

And a late brain is handled naturally: the world keeps moving, the act
lands whenever the brain delivers, timestamped on arrival. Late thoughts
are late arrivals. **Bridge to cross later:** the details of asynchronoous
brain responses and whether the world waits.

Two untanglings worth keeping:

- Bear-to-bear sight has nothing to do with the player's screen. The
  render read-set is about what the *camera* sees. A bear fight in the
  next valley runs to completion — sight, decisions, outcome — with zero
  frames. The player might later walk over and find the result.
- Non-visible actors don't need per-frame position checks to know when
  they become visible — becoming visible is an event, not a scan. The
  only camera-dependent case (the player turns around) is shell state:
  the shell reads position formulas on camera movement. Still not a
  per-actor, per-frame tax. Broad-phase heuristics (spatial partitions)
  are optional optimizations for huge actor counts, not correctness.

---

## 11. The one-sentence versions

- The world changes only at events; between them it is a formula.
- A frame reads; it never moves the world.
- The cache stores the rule of motion, not a photograph.
- Events are the cache-expiry rules for quantities that drift with time.
- Acts land on the calendar; acts produce acts; the calendar doesn't
  care about frames.
- Correctness now, laziness and time-jumps at scale, and the multiply
  was never avoidable.

---

## 12. What the prototype shook out

The prototype (calendar world, acts, visibility, demo) confirmed the design
and surfaced four rules that only appear in code:

- **A read never crosses a boundary.** Reads clamp at the piece end; if a
  query lands past the next event the caller advances the calendar first.
  The alternative — letting a read roll the cursor — turns every frame into
  a state change, which is the tick engine again.
- **The commit owns the ties.** A goal that coincides with a stretch
  boundary leaves a float remainder smaller than any event will fire; the
  commit checks for the zero remainder and ends the act itself. events
  solve crossings; commits decide ties.
- **Horizons are instants, not durations.** A cap stored as "3 hours from
  act-open" drifts by every intervening event; stored as an absolute hour it
  cannot.
- **One frame of reference per comparison.** The first sight solve compared
  the bear's absolute map position against a within-stretch offset and
  produced a meeting 4.7 km long. Separations compare absolute position
  (stretch prefix + offset) against absolute position.

The demo day: walk 6 km over two boundaries, rest, an 8 h sleep that is one
formula, a howl that lands 7 minutes late and startles the bear into
leaving, then the walk to town — nine events total, every drawn line between
them a multiply. The enter/leave pair (sight radius in, leave radius out)
are the same event at two thresholds, which is the visibility claim from the
requirements check, landed.
