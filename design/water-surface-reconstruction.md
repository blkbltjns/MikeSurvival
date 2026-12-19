# Conservative display of watershed water

*(See the 4-term terminology key — `control`, `post`, `trace`, `supported square` — at the top of [dynamic-water-design.md](dynamic-water-design.md).)*

## Read-only field

One [published watershed](live-watershed.md) supplies every block in a focus update. The renderer borrows the completed host state or its immutable live window. No extra GPU readback or hydraulic stepping occurs. Only canonical basin ownership can supply a control. A missing publication or an input awaiting the first hydraulic step supplies no resolved control.

Player earthworks and obstacles can modify a shared static elevation in place. The worker marks the affected basin before changing its elevation and stamps each publication with the matching terrain revision. The reader checks that revision before and after sampling each overlapping basin. A stale or interrupted read returns an unavailable square until a fresh publication is captured. This also protects slopes that depend on an edited neighbor.

The display reads the same half-meter samples (`WaterControlSample`) as the physical wet-grid query. A sample carries mean bed $B$ including the mobile displacement once, mean liquid depth $H$, and velocity from signed unit discharges. For a coarser active cell (`W1..W5`) the query distributes its depth over equal child areas as in the hydraulic publication; this does not imply new measurements at finer scale. A positive $H$ represents liquid even below one micrometer; zero depth remains dry throughout the control. Ice and explicit rock geometry keep their separate observations.

The publication identifies controls with a resolved erosion patch. The [displayed bed](dynamic-water-design.md#ground-at-the-water-margin) uses this flag to register fine erosion departures against their parent mean without applying a second coarse grade to a sampled column.

The hydraulic bed $B$ includes the footprint average of player earthworks and solid obstacles. The display retains each affected parent's original static elevation on its first edit, sharing that sparse record across residency changes. Subtract the actual change of that elevation from $B$ only for terrain registration, compare this natural control bed to point elevation without local earthwork (both including natural mobile material), and interpolate their difference onto edited ground so local cuts and fills remain exact and placed logs or boulders never lift surrounding terrain.

## Surface and depth

The aim is to preserve liquid volume and still-water equilibrium when drawing a sloping wet front, following wet/dry reconstruction principles ([Bollermann et al. 2012](https://doi.org/10.1007/s10915-012-9677-5); [finite-volume reconstruction on rectangular grids](https://doi.org/10.1016/j.apnum.2024.01.012); local affine fits and slope choices are display assumptions [D]).

Use coordinates $u, v \in [-1/2, 1/2]$ measured in fractions of one control width about its center. In each direction limit the bed rise by minmod of the two adjacent differences (zero if slopes disagree or either neighbor is unavailable). The resulting bed plane has mean $B$. Find an equivalent horizontal level for each wet control by fitting its volume on this plane, limit the two rises of that level using only wet neighbors to obtain stage rises (`sx`, `sz`), subtract the matching axis bed rises (`DepthRiseXMeters = sx - eq.BedRiseXMeters`, `DepthRiseZMeters = sz - eq.BedRiseZMeters`) for signed depth rises $X$ and $Z$, and solve for center signed depth $C$ so that

    integral over the unit square of max(0, C + X u + Z v) du dv = H.

This two-stage reconstruction preserves uniform thin layers on planar slopes and stationary lakes when input depths integrate a plane. A partial cell can have a dry center while its wet edge contributes exact volume; at a dry neighbor the normal level gradient is zero, with zero lateral transfer or modification of solved heights.

## Inverse storage

The full square is wet for $H \ge (|X| + |Z|)/2$, giving $C = H$. Otherwise divide lengths by $A = \max(|X|, |Z|)$, set $r = \min(|X|, |Z|)/A$, $t = H/A$, and $L = (1 + r)/2$. Reflect axes to place the deepest corner at the origin so the integrand in units of $A$ is $\max(0, d - u - r v)$ on $[0, 1]^2$ with $d = C/A + L$:

- A wet triangle ($t \le r^2/6$) gives $C/A = (6 r t)^{1/3} - L$.
- A wet trapezoid ($r^2/6 < t \le (1 - r)/2 + r^2/6$, including 1D slopes) gives $C/A = \sqrt{2t - r^2/12} - 1/2$.
- A dry triangle in the remaining case gives $C/A = L - q$ where $q - q^3/(6r) = L - t$ (derivative $\ge 1/2$ on $[0, r]$; Newton steps from $r$ converge uniquely).

## Geometry and contacts

The terrain mesh can request a square of controls independently of active water blocks using the same reconstruction. The first center sits a quarter meter east and south of the outer corner, with two extra rings supplying neighbor data and reusable output buffers cleared on missing or stale sources.

A `16 m` block contains `32 × 32` controls plus a one-control halo (`34 × 34` result built from a `38 × 38` source region), encoding signed depth and datum-relative stage planes (`center = B + C - ValleyDatumAslMeters`). Integrating positive depth over the `0.5 m` square yields `0.25 H` m³ ($H$ in meters). Distinct one-sided traces meet at a zero-area vertical joining face contributing no volume.

The [display](dynamic-water-design.md) tests visibility against separately sampled ground and obstacles; apparent pixel thickness is not a storage measure, and public point contacts compare the containing sample's published level with actual point terrain and exposed rock. The display never feeds back into contact, plant exposure, snow, discharge, bed evolution, storage, or cache state.
