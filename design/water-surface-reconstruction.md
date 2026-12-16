# Conservative display of watershed water

## Read-only field

One [published watershed](live-watershed.md) supplies every block in a focus update. The renderer borrows the completed host state or its immutable live window. No extra GPU readback or hydraulic stepping occurs. Only canonical basin ownership can supply a control. A missing publication or an input awaiting the first hydraulic step supplies no resolved control.

Player earthworks and obstacles can modify a shared static elevation in place. The worker marks the affected basin before changing its elevation and stamps each publication with the matching terrain revision. The reader checks that revision before and after sampling each overlapping basin. A stale or interrupted read returns an unavailable square until a fresh publication is captured. This also protects slopes that depend on an edited neighbor.

The display reads the same half-metre samples as the physical wet-grid query. A sample carries mean bed B including the mobile displacement once, mean liquid depth H and the velocity from signed unit discharges. For a coarser active cell the query distributes its depth over equal child areas as in the hydraulic publication. This does not imply new measurements at finer scale. A positive H represents liquid even below one micrometre. Zero depth remains dry throughout the control. Ice and explicit rock geometry keep their existing separate observations.

The publication identifies controls with a resolved erosion patch. The
[displayed bed](dynamic-water-design.md#ground-at-the-water-margin) uses
this flag to register the fine erosion departures against their parent
mean, without applying a second coarse grade to a sampled column.

The hydraulic bed B includes the footprint average of player earthworks
and solid obstacles. The display retains each affected parent's original
static elevation on its first edit, sharing that sparse record across
residency changes. Subtract the actual change of that elevation from B
only for terrain registration. Compare this natural control bed to the
point elevation without local earthwork. Both include natural mobile
material. Interpolate their difference and apply it to the edited ground.
This preserves a local cut or fill at its own coordinates. A placed log
or boulder displaces water and appears through its own geometry. Its
footprint average never lifts the surrounding terrain.

## Surface and depth

The aim is to preserve liquid volume and still-water equilibrium when drawing a sloping wet front. Follow the wet/dry reconstruction principles of [Bollermann et al.](https://doi.org/10.1007/s10915-012-9677-5) and [finite-volume reconstruction on rectangular grids](https://doi.org/10.1016/j.apnum.2024.01.012). The local affine fits and slope choices here are display assumptions [D].

Use coordinates u,v from −½ to ½ measured in fractions of one control width about its center. In each direction limit the bed rise by minmod of the two adjacent differences. Use zero if the slopes disagree in sign or either neighbor is unavailable. The resulting bed plane has mean B. Find an equivalent horizontal level for each wet control by fitting its volume on this plane. Limit the two rises of that level in the same manner using only wet neighbors. These are the stage rises. Subtract the bed rises to obtain the two signed depth rises X and Z. Solve again for center signed depth C so that

    integral over the unit square of max(0, C + X u + Z v) du dv = H.

The two stages of reconstruction preserve uniform thin layers on planar slopes and a stationary lake when the input depths integrate its plane. A partial cell can have a dry center. Its wet edge still contributes the correct volume. At a dry neighbor the level gradient normal to that face is zero. The method performs no lateral transfer and makes no change to any solved height.

## Inverse storage

The full square is wet for H ≥ (|X| + |Z|)/2. Then C = H. Otherwise divide lengths by A = max(|X|, |Z|), set r = min(|X|, |Z|)/A, t = H/A and L = (1 + r)/2. Reflect axes to put the deepest corner at the origin. The integrand in units of A is the positive part of d − u − r v on [0,1]², with d = C/A + L. Direct integration gives the following inverse.

* A wet triangle for t ≤ r²/6 gives C/A = (6 r t)^(1/3) − L.
* A wet trapezoid for r²/6 < t ≤ (1 − r)/2 + r²/6 gives C/A = √(2 t − r²/12) − ½. This includes one-dimensional slopes.
* A dry triangle in the remaining case gives C/A = L − q where q − q³/(6r) = L − t. This function increases with derivative at least ½ on [0,r]. Newton steps from r converge to its unique root.

## Geometry and contacts

The terrain mesh can request a square of controls entirely independently of the active water blocks. Both use the same reconstruction. The first center is a quarter metre east and south of the specified outer corner. Two extra rings supply neighboring data to the kernel. The caller supplies reusable output storage and the kernel borrows scratch arrays. A missing or stale source clears the affected output, including samples retained in a reused buffer.

A 16 m block contains 32 × 32 controls, with a one-control halo retained on all sides. A 38 × 38 source region includes two more rings for the successive slope estimates. Each block independently reconstructs identical coefficients for common world positions. The 34 × 34 result carries a signed depth plane and a stage plane relative to the valley datum. The latter has center B + C minus that datum. Before rendering, integrate positive depth over the entire 0.5 m square to obtain 0.25 H m³ when H is expressed in metres. Distinct one-sided traces can meet at a hydraulic step. A vertical joining face has zero horizontal area and contributes no volume.

The [display](dynamic-water-design.md) uses signed depth within each control and tests visibility against the separately sampled ground and obstacles. Projection of a finite-volume mean and evaluation of point ground do not commute on a sharp bank. An opaque bank or stone can hide liquid. Apparent pixel thickness is not a storage measure. Public point contacts still compare the containing sample's published level with actual point terrain and exposed rock, so at a steep face they can differ from the displayed reconstruction. The display never feeds back into contact, plant exposure, snow, discharge, bed evolution, storage or cache state.
