# event Field — Train of Thought

The conversation as it actually unfolded: what was asked, what was
answered, where the pushback landed, and what each turn changed. Mike's
moves are marked **M**, the answers **R**. Companion files:
`design.md` (the settled design), `thoughts.md` (the conclusions by
topic). This file is the journey between them.

---

## 1. The tangent that opened everything: "the premise may be flawed"

**M:** The event-driven premise may only work for events. A simulator
has to know specific values at specific times — everything on screen
needs position at frame X, appearance at frame Z. Maybe game engines
compensate for the frame-by-frame, so maybe it's not a big deal.

**R:** The event field is the physics; rendering is a read-only query
stream. A frame never advances the world — it asks "where is everything
at time t?" and between events every value is a closed-form formula of
elapsed time. Game engines interpolate between physics ticks because a
tick sim can't answer arbitrary timestamps; this design can, exactly.
Off-screen actors are lazy evaluation, not cheating. The time-scale
slider becomes trivial.

**Where this left the design:** the event field turned out to be the
*right* physics for a renderer — the compensation Mike remembered
(interpolation) is for the other kind of simulator.

---

## 2. "That works for linear trajectories — what about non-linear ones?"

**M:** Rate × time is the linear case. What about curved trajectories?

**R:** The line was never linear-vs-curved; it's closed-form-vs-not. An
exponential tau recovery is one Exp() call per frame; a quadratic
coupling is two multiplies. Curvature never becomes error because the
frame evaluates the law at its own timestamp. And where no closed form
exists, the renderer inherits the physics' answer — the staircase marks.

**M:** What is staircase form?

**R:** A curve replaced by small flat steps: thresholds planted in the
quantity (every whole percent, say), rate held constant between marks.
Each step is trivially invertible; the marks are real events in the same
calendar; exactness is a dial.

---

## 3. Pivoting to build: "is it all true so far?"

**M:** Forgetting >1 actors for now — the formulas are roughly
invertible to solve for time, and physics engines can take crazy
formulas. True?

**R:** Yes, with two footnotes: invertibility is per-shape, classified
at design time (the two-tau refill being the known staircase case); and
physics engines tolerate crazy formulas by *marching*, never by
inverting — our upside is that when a formula inverts, we skip marching
entirely.

**M:** Is it worth inverting, or can physics engines just throw crazy
shit at the GPU so fast it doesn't matter?

**R:** Wrong tool: our problem has no GPU-shaped mass (one survivor, a
few dozen dimensions), brute force still has to *detect* thresholds by
sampling — speed doesn't fix polling — and closed-form jumps are
deterministic while mass-stepped floating point drifts. GPU draws, CPU
decides.

**M:** I meant the physics engine — the thing that says "this thing is
happening at this specific time."

**R:** Game physics engines don't actually deliver that. They sample at
step boundaries; events fire "sometime in the last 16 ms." When they
genuinely need the exact time (bullets vs walls), they solve for it —
continuous collision detection / time-of-impact is root-finding on
closed-form pieces, the same math. The industry's own rule: sample when
you can afford approximation, invert when you need the moment. Our
luxury: almost everything is invertible, so almost nothing needs
sampling.

---

## 4. The dependency graph and layer-by-layer inversion

**M:** Δt → a → [b, c], a tree of relationships. Can we invert at every
layer and just plug the *number* into the next layer? We don't need to
carry every variable back to t?

**R:** Yes — the inverse of a composition is the composition of the
inverses in reverse order. `h⁻¹(V)` is a number; feed it to `g⁻¹`; feed
that to `f⁻¹`; out comes Δt. Each layer uses one standard backwards move
(division, log, quadratic formula). Conditions: each layer monotone on
the piece (guaranteed by piece structure), and an event reading *several*
parents has no single chain — its parents' closed forms compose into one
small equation in Δt, solved once per piece.

**M:** But deep in the graph we don't know if we've crossed a threshold
until we evaluate it, correct?

**R:** Correct — and evaluating *is* the solve. Per piece each event
resolves to one of three outcomes: crossing inside the piece (a
candidate for the minimum), crossing beyond the horizon (drops out;
re-solves after the kink), or no crossing (monotone away from the
threshold). Once per event per piece — a few dozen arithmetic ops per
event — versus a tick engine's same uncertainty resolved by polling
every event every tick, forever.

**M:** So: stock all variables with thresholds, solve each for t (caching
along the way), take minimum t, that's the next event, calculate world
state there, do something next.

**R:** That's the whole engine, with one sharpening: only re-solve what
the last event dirtied — the sparse trigger map decides. And the loop is
stateless between events; "do something next" includes nothing at all if
nothing arrives.

---

## 5. Building it, and what the tests caught

**M:** Write tests to see if any of this actually works.

**R:** 15 tests. They caught two real bugs:

1. **Mixed units in the min().** Meter-based events returned *seconds*
   (meters ÷ m/s), hour-based events returned *hours*, and the minimum
   compared them as one quantity — the fuel floor (20.92 hours) beat a
   distance goal (714.29 *seconds*). Fixed by making every unit its own
   type on the main project's pattern: raw numbers enter only through
   base-unit factories, quantities compose through operators, every
   event returns `DurationHours`. The mistake became unrepresentable.
2. **an event-order bug in cursor advance** — the index bound had to
   short-circuit before indexing, or floating overshoot past the last
   boundary read off the map.

All 15 pass, with exact landings to 9–12 decimals: a 1 km walk stops at
exactly 1,000 m; hunger lands exactly on 5.0; the fuel floor at the
hand-computed 20.9203 h.

**M:** This is all gibberish to me. Explain plainly.

**R:** The plain version: normal simulations tick 60 times a second and
ask "did anything happen?"; ours figures out exactly when the next
important thing happens and jumps there. Thresholds are equations solved
backwards — "walking 5 km/h, when do I hit 12 km?" is 12 ÷ 5. Tests are
automatic checks against hand-computed answers. Two bugs were caught:
one compared seconds to hours (fixed by making units distinct types),
one stepped off the end of the road (fixed).

---

## 6. Frames, round two: after the experiment existed

**M:** So what happens between events in a GUI where we physically draw
the survivor walking — how do frames work?

**R:** Between events, position isn't unknown — it's a formula. The
simulation lands on an event and records state *and* rates: "4,000 m,
1.4 m/s, flat for 140 m." A frame is a question: 4,000 + 1.4 × 0.048 =
4,000.07 m. One multiply per visible thing. If a frame lands past the
next event, catch up on the queue first — usually zero events per frame.
Appearance is state-reads (limping when fatigue crosses a threshold,
stride from distance). Off-screen actors aren't evaluated; the
time-scale slider is free.

**M:** But 60 times a second we recalculate position, fatigue, etc.? That
misses the point.

**R:** "Recalculate" and "read" are different. The simulation recalculates
nothing between events; a frame reads — one stored number, one multiply.
A tick engine's per-frame bill is advancing the whole world and checking
every threshold; ours is a multiply and a draw. And reads are lazy per
consumer: the 3D model asks for position and stride every frame, the HUD
asks for fuel and hunger four times a second, nobody asks for anything
off screen. The point of the design was never "avoid multiplying" — it
was that the *decisions* happen exactly, at events, instead of being
polled with 16 ms of slop.

**M:** The character still has to actually move on screen.

**R:** Moving him on screen *is* the multiply. 23 mm of world per frame,
each one `start + speed × time`. Every design must compute a position
per frame to draw it — irreducible rent. The difference: tick engine
output = simulation; this design's output = arithmetic.

**M:** How do we know what to compute when a frame asks? We keep track
of the events and know by that?

**R:** Yes — the calendar is the switch. Every stored fact carries an
expiry: the next event's time. Frame inside the window: formula, done.
Frame past it: process due events (a catch-up service, never a
recompute-everything), then formula. Three categories of computation in
the whole system: state changes at events only; on-request reads by
formula, only when asked; and there is no third pile of "things to keep
fresh."

---

## 7. The rate-drift objection — the deepest one

**M:** Rate × time assumes a linear relationship. Velocity depends on
much higher-order equations.

**R:** The cache stores the *curve*, not just the straight line. In our
model fatigue rises steadily, so speed slides linearly and distance is
quadratic — at one minute, naive `rate × time` says 84.0 m, the
quadratic says **81.9 m**, and 81.9 is exact. Higher-order relationships
change what's cached (a curve instead of a line), not how the system
works; no-formula cases get the staircase.

**M:** This is too confusing right now. It seems like this whole thing
should be a memoization system: every factor cached unless changed, and
updated before any calculation uses it.

**R:** That is exactly what it is — and a better sentence than the ones
before it. Cache every quantity; dirty exactly its dependents on change
(the trigger map); recompute before use (the cascade). The events exist
for the one question memoization can't answer alone: *when does the
cache go stale?* Quantities drift on their own, so an event is the
statement "the cache stopped being valid here." events compute the next
expiry date; the cascade is the recompute; the queue is the sorted list
of expiries.

**M:** Fundamentally, a change in t causes a change in everything
variable. We skip most because they don't matter until a threshold. But
frame to frame we need velocity, which depends on ceiling speed, which
traces back to t through lots of factors. What are we saving?

**R:** Four things, honestly itemized: (1) the chain is already
collapsed — slope is a cached constant, fatigue is cached + one multiply,
so velocity is two multiplies, not a traversal; (2) the decisions
disappear from frames — no threshold polling, no state writes; (3) nobody-
asked quantities cost zero; (4) exactness as the bonus. The frame-time
work was never the target — it's irreducible rent in every design.

**M:** Four objections: isn't fatigue's *rate* itself time-varying?
Comparing values is cheap, so is polling really the expensive part? (3)
understood. (4) how does exactness apply?

**R:** Concessions where earned: (1) yes — coupled quantities cache the
exact formula, not a constant rate; the linear pair is the first rung.
(2) comparisons are cheap — the tick engine's real cost is *producing
fresh values to compare* (state churn), and our headline over it is
inexactness-avoidance, not CPU savings. (4) exactness earns its keep on
**simultaneous events** (a boundary and a hunger target 5 ms apart must
process in time order with each rates-swap applied — sampling gets one
of them wrong, and the errors are systematic, so they compound over
thousands of thresholds) and **reproducibility** (the judged diaries
need the same story every run, to the decimal).

**M:** So all we really gain is correctness? I was hoping for
performance.

**R:** Honest ledger: for the current experiment, correctness is the
entire realized gain. The performance story exists at scale: cost
proportional to *happenings* rather than world-size × tick-rate, and
time jumps are free (8 hours of sleep = one formula, not 1.7 million
ticks) — which memoization alone cannot buy, because memoized values
still need to know when they go stale, and only the event structure
answers that.

---

## 8. Observation, rendering, and the rejected per-frame interrupt

**M:** Maybe we only take stock when an interrupt can happen — waking
after a period, waking because hungry, coming into sight so we need to
observe it. Maybe there's an interrupt for every frame that must be
rendered? And if we observe something, we must recalculate it every
frame. Tear those apart if you can.

**R:** Half right, and the other half is the one false step:

- **Right:** waking interrupts (duration, hunger, danger) — sleep is
  three events and between them the sleeper costs zero. Coming into
  sight is a real event (separation crosses the view radius), firing
  twice (enters, leaves).
- **Wrong:** per-frame render interrupts. If frames entered the
  calendar, the queue would hold 60 events per second per visible thing
  — the tick engine rebuilt through the back door, with the monitor's
  refresh rate as the tick. A frame is not a world moment.
- **And the word trap:** observation makes us *evaluate* an actor 60
  times a second (the irreducible multiply); it never makes us
  *recalculate* (state churn, threshold solving — events only). The
  observed walker's calendar is identical to when it was off screen.

---

## 9. "We can't say just because it's the idea that reality must conform"

**M:** Stop — you were defending the idea by citing the idea. Compare
the concrete requirements of the simulation to the idea. If it doesn't
work, change the requirements or change the idea.

**R:** Redone as a real check, five requirements:

1. Position known at each frame's instant — passes (formula read).
2. *Correct* at the frame's instant — the original idea could not serve
   an arbitrary timestamp; it absorbed the requirement by growing the
   **catch-up rule**. The idea bent once, and the bend is load-bearing.
3. Smooth motion — passes, but as a per-law property to verify: position
   formulas must meet at boundaries.
4. Input affects the world within a frame — passes via **arrivals**
   (input enters the queue timestamped now). Another amendment.
5. **Sub-frame visibility — the genuine conflict.** events landing
   inside one 16 ms frame are processed by catch-up and drawn only as
   the final state; 60 samples cannot show 90 moments. The requirement
   itself must give: short effects get a minimum on-screen duration.
   That's a shell decision — and the standard one every game makes.

Ledger: three passes as-is, two by amendment, one requirement that
gives. The method — enumerate requirements, check each, mark failures —
is the method.

---

## 10. Slow-down, and the pieces clicking into place

**M:** Slow down — I've been drinking.

**R:** The short version: the world changes only at important moments;
between them, nothing is computed; to draw, ask "where is he" and a
formula answers. Nothing broken, nothing waiting.

**M:** Fine — if nothing happens between two frames, it doesn't need to
be computed. So there's a set of things that affect rendering, and those
are evaluated per frame.

**R:** Yes — the render set. Per frame: formula reads. Everything else:
only at events. The set's membership changes (walk on screen, walk off)
and joining/leaving are just two more events.

**M:** Position depends on velocity, which depends on... momentum?
Difference between user goal state and current state?

**R:** In our model: slope (cached constant until a boundary) and
tiredness (cached + slow rise). No momentum — the walker instantly moves
at what the formula says; the user's goal picks the *activity*, the body
decides the speed. A fancier model could add momentum as one more cached
number with its own slow change — the chain grows one step, the shape
never changes.

**M:** Tired changes with time.

**R:** Yes — the cache stores the number *plus its rule of motion*:
`20% and rising 6%/hour`. Per frame: one multiply. The cache reaches
forward to now in one step.

**M:** But the last important moment was at a different time — by
definition we must recompute.

**R:** We recompute, but "the cache" was never a photograph — it's the
number plus the drift. Recompute-by-rule is one multiply; what we avoid
is *re-derivation* (walking the chain from Δt). The chain was walked
once, at the event, and compressed into number-plus-slope pairs.

**M:** Apply the problem to higher orders — we cache the "higher orders"
but that's still a calculation, `operator(a,b,c) = z`. Is that really
beneficial?

**R:** The per-frame calculation can never be removed, and the cache
never claimed to. What gets memoized is not the answer — it's the
*flattened chain*: at the event, the depth-N tree was solved once and
compiled into one-step formulas of elapsed time. Per frame: evaluate the
flat formulas, depth 1. Compile at events; run the compiled program at
frames. Honest scale: small gain for one walker; the gain grows with
chain depth and with breadth (un-asked = un-evaluated).

**M:** So this is just: revisit every actor, every variable, but with
memoization?

**R:** No — the "every" is exactly what we cut. Tick engine: every actor,
every variable, every frame. This: asked-for values of visible things via
memoized formulas; everything else only at events. Two cuts: memoization
makes visits cheap; selectivity makes most visits not happen.

**M:** Benefit: visible actors get memoization; non-visible actors need
position checks to know if they become visible — same thing, unless
heuristics.

**R:** The second half has a miss that increases the benefit: becoming
visible is an *event*, not a scan — separation crossing the view radius
is solved and calendared like hunger. Zero per-frame work until it
fires. The camera-dependent case (the player turns) is shell state,
handled on camera movement by reading position formulas. Broad-phase
heuristics are optional optimizations for huge counts, not correctness.

---

## 11. Brains close the loop

**M:** But this doesn't work if non-actors have visibility — if a bear
sees another bear, all that shit needs to be calculated so the bears can
decide what to do. Is that fair?

**R:** Fair, and it's the same machinery with one new guest: the brain.
Sight is a threshold (separation crosses the sight radius — solved,
calendared). Firing wakes both bears and hands each an observation. The
decision is an **act** — the same shape as the player pressing a key. If
brains are LLMs, each decision is expensive — and the event structure is
what makes that affordable: bears think at moments, not per frame;
throttling ("think at most once per 5 s of world time") is one more
event, not counters and special cases. Bear-to-bear sight has nothing to
do with the player's screen: a bear fight in the next valley runs to
completion with zero frames, and the player might later walk over and
find the outcome.

**M:** So an act just needs a timeline to make another act, which is the
resolution. And that doesn't need to be 60fps.

**R:** Exactly — the loop closed: acts land on the calendar; acts
produce acts; the calendar doesn't care about frames. A late brain is
handled naturally too: the world keeps moving and the act lands
whenever the brain delivers, timestamped on arrival. (Bridge to cross
later: the details of asynchronous brain responses.)

---

## 12. Where the train stopped

The settled statements, in the order they were earned:

1. The world changes only at events; between them it is a formula.
2. A frame reads; it never moves the world.
3. The cache stores the rule of motion, not a photograph — linear,
   curve, or staircase.
4. Events are the cache-expiry rules for quantities that drift with
   time.
5. The render set is evaluated per frame; everything else only at
   events; visibility is an event, not a scan.
6. Acts land on the calendar; acts produce acts; the calendar doesn't
   care about frames.
7. Correctness now; laziness and time-jumps at scale; the multiply was
   never avoidable.
8. The idea survived its requirements check — three passes, two
   amendments (catch-up, arrivals), one requirement that gave (sub-frame
   visibility).

The open bridges, recorded where they were met: asynchronous brain
responses; sub-frame effect durations (shell decision); performance
claims waiting for a bigger world to matter in.

---

## Prototype session — the calendar world lands

M: Go — prototype the full picture in the subproject, overwrite what is
there. One hour, autonomous.

R: Built it as four pieces instead of rewriting the laws: `World.cs` (the
calendar: cache, pieces, events, acts, visibility, reads), the acts
(`WalkAct`/`RestAct`/`SleepAct`), `EventField.Demo` (frame loop over the
camera read), and `WorldTests` — 7 new tests beside the 15 law tests.
The laws and units survived untouched; the walk loop became the calendar's
commit.

R: The first run drew a bear at 19,843 m on a 10 km map and a survivor
frozen at 2,000 m. The bear's rule of motion added its speed instead of
approaching, and a boundary commit failed to roll the cursor on float
undershoot, so the next piece inherited the rock's slope on the flat. Both
fixes are design rules now (absolute frames; roll epsilon), not patches.

R: The tie rule surfaced the same way: a walk goal exactly at a boundary
left a 1e-9 meter remainder, below the event epsilon, and the survivor
walked 10,350 m on a 6 km goal. Commits now end acts on zero remainders.

R: Horizons drifted — a 3 h rest cap landed 25 minutes late because an
intervening sight event re-based it. Horizons moved to the absolute clock.
The sight solve then needed one frame of reference (absolute positions), and
the leave radius completed the enter/leave pair: the howl lands late, the
bear flees, and it drops out of the render set by formula, not by scan.

R: Final state: 22/22 tests green, demo day runs on 9 events. The
requirements-check claims that landed: frames are reads; visibility is an
event; time-jumps are free (the 8 h sleep never ticked); acts land on the
calendar and produce acts.
