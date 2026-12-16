# Which land contributes to an L7 sector?

The half-open boundaries of the centered WorldGrid L7 sector enclose
81 × 81 L3 pages (`6,561` L3 pages). A page represents 54 × 54 m and contains 27 × 27 two-metre
columns. The sector is 4,374 m wide. Its coordinates determine who can
publish each page and where to sample the initial survey. A storage edge
can cross a hillside or a stream. It carries no evidence of a natural divide.

## What changes when coverage grows

When adding a page, reaching an L7 edge or filling a diagonal neighbor,
request the missing public results. Leave existing neighbors alone [D].
Growth triggers no regrading, smoothing, rerouting, historical replay or
transfer of water, sediment or vegetation into those cells. A private
copy used in another survey cannot replace the public cell.

The stored geological result supplies the starting ground. Normal physical
time still advances. Within each solve, erosion, deposition and explicit
earthworks can move a crest, open a channel or change a flow path. The
evolving bed, water and soil state determine the next exchanges. The survey
labels below identify the finite area the game solves and stores. They
do not prescribe a permanent route for runoff through that area.

At a page edge, a bilinear terrain observation can need samples from two
pages, or from four at a corner. Each positive weight requires its owner's
sample. A read restricted to completed pages reports the observation
unavailable until every such sample exists. A display using preliminary
terrain can then show a different height. Completing the interpolation
leaves all stored heights unchanged. [Local weather](stage-b-scheduling.md#terrain-needed-for-local-weather)
waits for the required samples before committing the affected step.

On reentry, join queued or in-flight work, reuse a completed publication
or restore the retained state at its own clock. A missing evicted baseline
can be reconstructed from the same inputs. [Chronological catch-up](watershed-streaming-design.md#2-watershed-discovery-and-scheduling)
accounts for elapsed forcing and accepted player actions on the requested
state. It never rewinds a neighbor because more land became available.

## Survey and publication

Stage A provides one elevation at each L3 center. The survey extends 27 pages
(one L6 collar, `1,458 m`) beyond each edge of the requested sector, forming a
`135 × 135` L3 (`7,290 m`) survey. Priority-Flood starts at the survey
perimeter, uses four faces and a 0.0001 m rise across filled flats [D].
The steepest descending filled grade selects the page receiver with fixed
north, west, east, south tie order. The survey perimeter drains outwards [D].
The resulting directed forest defines contributing land at page resolution.
Its edges need not match the channels that develop during erosion.

For each surveyed page follow its receivers to the survey perimeter. Its
label is the **last page inside the core** on that path, including itself.
If there is no such page, omit it. Compute the labels once in increasing
flood order, since a receiver precedes every donor. Outside pages on a path
that leaves the core and returns are included. Every included page has the
same label as all its donors. Its receiver has that label too, except at
the final in-core outlet. Land below that outlet, including tributaries
joining only below it, cannot affect membership.

Each label gives one connected set of survey pages. Enumerating donors
backwards from its outlet yields exactly the pages bearing that label. All
labels together cover the core once plus every outside page draining into
it on this survey. The requested location selects which catchment is needed
first. A point or box query can request a subset of the labels. A full sector
enumeration includes all labels. Discovery does not run a physical solve.
For boxes spanning multiple sectors, select the labels independently in
each sector. The published member of any requested page comes from its
own sector, including when a neighboring label contains it as a contributor.
The sum of the domains' drainage areas counts such overlapping land in
each independent problem. The core area counts each world page once.
The explicit fixed-outlet API can delineate arbitrary upstream study areas
on the same receiver forest without changing the canonical labels.

## Limits of the finite domain

The game requests one surveyed footprint per in-core outlet. The
receiver direction selects the terminal face. Among its 27 adjacent pairs
of real 2 m elevations choose the minimum of the higher elevation of each
pair, breaking ties in increasing coordinate order. The outside elevation
and 2 m spacing give the sampled open-boundary control. This is a finite
upstream model [D]. There is no simulated continuation into downstream
terrain to supply backwater or sediment return. All upstream river reaches
within the footprint advance together in both geological and live solves.

Every shared face within an assembled grid uses the physical equations,
including faces across page edges. The [historical](stage-b-network.md)
and [live](live-watershed.md#physical-exit-faces) solvers also accept
connected grids with several distinct exterior controls. An exit whose
receiver belongs to that grid becomes an ordinary interior connection.
Publishing adjacent game footprints does not assemble such a grid.
Separate solutions exchange no water, sediment or slope material across
their common edge. This finite-domain limitation can leave an artificial
step or constrain a stream where the survey split crosses a slope.

Neighboring surveys can include overlapping contributing land. Only the
sector owning a world page publishes its state. A collar page can be needed
for a different sector's calculation. That does not transfer publication
ownership or persistent state. A larger or shifted survey can change
depression levels and flow directions. In particular, by construction no
perimeter sink can contribute to the interior. An empty outer row alone
cannot establish that upstream land beyond this finite survey is irrelevant.
