# Which land contributes to an L7 sector?

The half-open boundaries of the centered WorldGrid L7 sector enclose
81 × 81 L3 pages (`6,561` L3 pages). A page represents 54 × 54 m and contains 27 × 27 two-metre
columns. The sector is 4,374 m wide. Its fixed coordinates determine the
physical problem. Camera location and cache contents determine neither the
extent nor the drainage boundary.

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

Each label gives one continuous physical catchment. Enumerating donors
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

The outlet coordinates identify the canonical sector and catchment. The
receiver direction selects the terminal face. Among its 27 adjacent pairs
of real 2 m elevations choose the minimum of the higher elevation of each
pair, breaking ties in increasing coordinate order. The outside elevation
and 2 m spacing give the sampled open-boundary control. This is a finite
upstream model [D]. There is no simulated continuation into downstream
terrain to supply backwater or sediment return. All upstream river reaches
within the catchment advance together in both geological and live solves.

Neighboring surveys can include overlapping contributing land. Only the
sector owning a world page publishes its state. A collar page can be needed
for a different sector's calculation. That does not transfer publication
ownership or persistent state. A larger or shifted survey can change
depression levels and flow directions. In particular, by construction no
perimeter sink can contribute to the interior. An empty outer row alone
cannot establish that upstream land beyond this finite survey is irrelevant.
