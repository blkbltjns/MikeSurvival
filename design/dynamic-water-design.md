# Dynamic water

## One watershed state

Each 2 m footprint uses the same physical rules. Liquid flows across the [adaptive wet mesh](live-watershed.md). The solver prepares empty receiving volumes before a wet front reaches dry ground and releases them when no liquid remains. The GPU owns water depth, signed flow, soil moisture, snow, surface ice and mobile soil. The model queries the published state at the requested world coordinates. Outside that publication the liquid state is unavailable. Geological runoff used to evolve the bed supplies no surface water.

A query compares published free surface with the point elevation of the eroded ground, explicit terrain edits and exposed rock geometry. A point reads the containing 0.5 m volume and its signed face flows once the wet mesh has been advanced. The section integral samples those same volumes. The 2 m summary remains the interface for soil and whole-cell budgets. Point Froude number uses local depth. Discharge integrates the signed normal flux across the measured section. Rock profiles come from the geological catalogue whether a display block is present or absent. Explicit obstacles displace water through the watershed bed boundary. Catalogued drag is independent of display registrations.

## Live display

During real-time routing, each completed group of hydraulic and sediment steps can supply the current basin's display. The worker takes the first available result, samples at most every 200 ms of wall time [D] and takes the final result. A read-only 160 m window [D] covers the retained blocks and their sampling margins. It contains the actual half-metre depth, flow and bed together with the parent state and ice. The renderer projects one immutable view at a time and skips superseded views. The terrain texture uses current values. Each display update reports the basin size and the number of parents scheduled for fast routing, including temporary receivers.

The active footprint advances through each elapsed minute. A paused footprint retains its completed state until [catch-up](live-watershed.md#scheduling-and-recovery). The complete minute supplies the shared environmental state and replaces temporary display windows. Display timing and location never feed back into routing, catch-up or saved state.

## Ground at the water margin

The near terrain mesh resolves the bed independently of the liquid surface.
For each one-metre square with a positive half-metre control and a one-metre
transition around it, the two near detail tiers sample the eroded point
elevation at 0.25 m spacing [D]. Odd quarter-metre coordinates are control
centres. The remaining coordinates include face midpoints and corners.
The watershed supplies a flag for a measured fine bed patch. Its erosion
columns are departures from their containing 2 m mean. Adding such a
departure to an interpolated coarse height would count the coarse grade
twice. At each refined control centre in a supported square, the display
therefore uses the natural control bed B. It derives B from centre stage
minus centre signed depth, excluding the parent-scale solid displacement
of explicit earthwork and obstacles. This applies equally to dry and wet
centres. At intervening posts it adds the bilinear interpolant of B minus
the unedited point elevation at the surrounding centres to the detailed
local point sample [D]. This retains relief
below the control spacing. The residual is zero outside supported squares
and where the bed has no measured patch. A shared halo and unchanged
unsplit perimeter keep adjacent meshes continuous.

Natural bed motion and player earthwork enter once. Both displayed meshes
omit detailed earthwork only while computing the centre residual. The
full quarter-metre edit remains at each point. Rocks and timber occlude
through their own geometry. The correction does not depend on whether a particular
post would be covered by water. It leaves reconstructed liquid volume,
stage and contact physics unchanged. A gameplay point contact still uses
its independent height query, so it can differ from the displayed bed.

Shared posts use the same world coordinates and centred quarter-metre
derivatives. At a coarser neighbour the fine strip connects directly to
the unsplit edge [D]. At a shared refined boundary the downward terrain
skirt follows every quarter-metre post, including its snow attributes.
Its faces remain outside the surface triangle lookup. The display's camera and snow contact queries and
deadfall support fit use the actual triangles, including those transitions.
The snow repose distance follows the exposed liquid interval over the
registered bare ground, measured before adding snow. At each post, the
registered stage minus that ground is at most the native signed depth
because the translated bed lies on or below ground. The same bound holds
inside each triangle by linear interpolation. A post on a shared face is
an open-water contact when at least one incident wet control has more than
5 mm of exposed water there, the [snow surface exposure threshold](weather-design.md) [D]. The
test includes centres, edge midpoints and corners. The adjacent dry control
retains its own dry interior. A shallower film retains its storage without
removing the overlying snow. This is a surface classification at each
publication, separate from the energy balance and melt rate. Existing canopy,
ground cover and obstacle drift fields interpolate over the added posts.

The snow toe follows the continuous 5 mm contour across the eight triangles
of each half-metre control. For posts outside the wet footprint the nearest
point is either on a control edge, at a corner, or on a segment cut by the exposure
plane. The horizontal or vertical projection onto a straight square edge
is itself a quarter-metre post whenever it is on the wet part of the edge.
The renderer therefore takes the smaller of the Euclidean distance to the
open posts and the exact distance to the clipped segments. The 6 m repose
neighbourhood [D] uses a 7 m sampling halo, including samples across
chunk boundaries. A discontinuity between controls remains at their face.

The terrain cache records positive support, open-water posts and clipped
segments with their sampling halo. A publication with the same contacts
keeps the terrain mesh while water geometry updates. When the supported
metres change, the replacement mesh and its anchored features publish
together. Bed edits and mobile sediment use dedicated dirty-cell updates
with the same placement rule. This refinement has no effect on hydraulic volume,
physical snow, collisions in the simulation or saved world state.

## Interactions

The game submits one action to the routing worker for the complete set of
2 m columns under its footprint. Each affected column must have exactly one
public owner at the same completed minute. Check the integrated footprint,
including all occupied columns of a removed object. A storage page edge adds
no restriction. If support is incomplete, decline the action before changing
any water, ground sample, inventory or object. Once accepted, the worker
publishes the entire change together. The terrain retains the detailed edit
and the worker retains the corresponding [ordered inputs](watershed-streaming-design.md#2-watershed-discovery-and-scheduling).

- A circular dig or fill uses a smooth radial tool profile. The terrain retains its detailed footprint on world-aligned 0.25 m samples [D]. Each overlapping 2 m cell receives the signed displaced volume divided by its full area. The detailed ground profile and the watershed conveyance bed represent the same excavation. A physical query applies the terrain edit once.
- Added water is an explicit volume source. Each intersected 2 m cell receives the area-weighted depth. A rectangular fill specifies a target water elevation above the terrain datum. Its footprint fraction controls the fraction of the deficit filled in partially covered cells.
- A placed boulder occupies a half ellipsoid. A seated cylindrical log occupies the chord through each transverse slice with the specified open fraction removed [D]. Integrating occupied height over the footprint and dividing by the full hydraulic cell area gives solid displacement. Removing the object reverses that displacement without exporting water. Tagged display registrations have no physical effect.

## Presentation

The view caches 16 m blocks at 0.25 m spacing [D]. A focus update changes only the requested view. The default request extends 44 m, with a 54 m retention radius [D]. Blocks are reconstructed when the watershed publishes or an explicit interaction changes the geometry. Entering, leaving and revisiting the region have no effect on storage, momentum, sediment or time.

A [volume-preserving reconstruction](water-surface-reconstruction.md) supplies one-sided stage and signed depth over each half-metre control. The point grid supplies rock exposure, ice and ancillary presentation data. Physical point contacts remain independent of the display geometry.

Each near block spans 16 m. The shared GPU mesh has a separate 3 × 3 patch for
each 0.5 m control. Two 34 × 34 RGBA floating-point textures cover the
32 × 32 controls and one neighbor on each side. One holds the free surface
intercept and two rises with the X velocity, the other the signed depth
intercept and two rises with the Z velocity. Each 0.25 m square has the
same diagonal as the registered shoreline mesh. The rasterizer
interpolates signed depth *before* clipping its nonpositive part, preserving
the projected control's wet area and integral. The detailed opaque terrain,
snow, boulders and logs occlude any part below the visible bed. A block
without a published control field leaves the outer watershed visible.

For display, register liquid columns to the detailed bare ground G [D].
At each post, the native bed is B = η − h. Of the one to four incident
traces, group wet vertical intervals connected by positive overlap,
including transitive overlap. Each group translates downward by
`max(0, max(B) − G)`. This is the smallest common rigid translation that
puts all lower ends of the group on or below G without raising any free
surface. The shared displacement preserves head differences within each
group. Disjoint films remain independent. The piecewise linear translation
preserves h, including its sign, so each control's integral of positive
depth is unchanged. The visible fraction can be smaller where terrain or
snow covers liquid. The registration encodes no additional wave slope:
reflection normals and advection use the published hydraulic planes and
velocities. Point interactions and the camera continue to use their own
contact queries.

At each east and positive-Z face, one block owns the vertical strip between
the two surface traces, including at 16 m boundaries. The strip has zero
horizontal area. Each 0.25 m segment splits at an interior change of sign of the registered elevation
difference and collapses where the traces coincide. Both signed depths must
be positive. At height y the strip must also clear each one-sided bed:
`hᵢ + (y − ηᵢ) > 0` for both traces i. These two affine tests remain exact
across a crossing of the bed profiles. The vertical extent therefore cannot
exceed the higher column's water depth, even at a step in the bed.
The outward normal points from the
higher trace towards the lower trace. Only the outward side is visible.
The upper surface already accounts for transmission over its inside face.
There are no walls against dry cells.
The outer mesh uses the same block origin for its mask across origin shifts.

The 67 × 67 point image covers the 65 × 65 world-aligned nodes at 0.25 m
spacing plus a halo, with texel centers aligned to nodes. One immutable
block publication supplies ice, point terrain and the hydraulic controls.
The renderer removes obstacle lift from the point samples and uses the
same interpolated refined-bed offsets as the shore mesh. Two half-floats
encode coarse height and its residual so absolute elevation does not
quantize the contact to decimetres. Each refined centre contributes an
offset only if its world-aligned metre contains a positive liquid volume.
The common projection evaluates the four half-metre controls of that metre
using the publication halo, including dry centres on either side of a
block boundary.

The near liquid shader uses a local optical approximation [D] to the
[hydraulic mean depth](https://www.usbr.gov/tsc/techreferences/mands/wmm/chap02_11.html)
and [Froude number](https://www.usbr.gov/tsc/techreferences/mands/wmm/chap02_12.html).
At a surface post the incident control traces represent equal-width strips.
Each occupies the vertical interval from its hydraulic bed to its stage.
A neighboring strip contributes only where these intervals overlap.
For a diagonal trace, take the larger common interval through either
face neighbor. A dry corner cannot carry momentum between channels.

The owning wet strip has unit width. Scale each neighbor's width by the
overlap as a fraction of the thinner column and by
`4 c₁ c₂ / (c₁ + c₂)²`, with `cᵢ = √(g hᵢ)`. This is the
[linear long-wave energy transmission at normal incidence over a submerged step](https://www.pmel.noaa.gov/pubs/PDF/mofj2168/mofj2168.pdf#page=14).
Its use as an optical weight [D] gives full coupling at equal depths
and stages and tends continuously to zero as either strip dries.
The face velocity differences used for strain have the same weights.

For effective widths `wᵢ`, interpolate both depth `D = Σ(wᵢ hᵢ) / Σwᵢ`
and unit discharge `q = Σ(wᵢ hᵢ uᵢ) / Σwᵢ` across each triangle.
Dry posts contribute zero to both. Advection uses `q / D`. For optical
Froude number, divide its speed by `√(g D f)`, where `f` is the signed
owning depth divided by the interpolation of its positive vertex depths.
This factor is one inside fully wet triangles and tends to zero at
a partially wet triangle's contact line. The owning trace still controls
coverage, mixing length and foam eligibility. A vertical join carries
no horizontal area and cannot generate foam.
The separate physical point diagnostics retain their own depths and
velocities. Snow uses water equivalent
and the weather model's bulk density. The terrain overlays show soil,
moisture and accumulated deposition. No separate armor state evolves
on the display grid.

The geometric normal follows the local free-surface plane. Adjacent wet
controls supply horizontal velocity gradients for the resolved strain.
Subpixel coverage follows the pixel footprint without changing the
reconstructed elevations. The join between differing surface
traces is unresolved at subcell scale. Its rough reflection uses the
projected hemispherical mean of the unpolarized dielectric Fresnel
reflectance [D]. Integrating against 2μ dμ, where μ is the cosine of
incidence, gives 0.066406 for an air-to-water index ratio of 1:1.333.
The same weighting gives 2/(2 + 0.55) for the sky gradient. The remaining
fraction transmits the attenuated bed and scattered light.

The near surface uses the two Fresnel polarizations for both reflected scene
radiance and the solar highlight. Its reflection ray starts at 5 cm [D] for
partially immersed logs and stones, then samples successively larger distances.
The shader refines the first depth crossing and uses the reflected sky pixel
where the projected sky direction is visible. Outside the frame it uses the
weather-dependent sky gradient. Flow perturbs the reflected direction through
the advected slopes. It does not reduce the reflected intensity a second time.
The opaque bed keeps its wet substrate color and roughness under the resolved
water surface. The 2 m puddle sheen fades out within 1 m of open water [D].

Surface roughness for spray and whitewater uses the symmetric horizontal strain rate of wet neighbors. Following Prandtl mixing-length scaling, unresolved velocity is 0.4 times the smaller of depth and sample spacing times the strain rate [D]. Its ratio to shallow-water wave speed is a dimensionless optical roughness. Supercritical to subcritical transitions along the flow identify hydraulic jumps. These visual diagnostics cannot feed back into transport.

The near water blocks and outer water meshes share the same screen-space optics.
The renderer unprojects the opaque depth buffer in the camera's view coordinates.
For surface point P and sampled submerged point B, Beer–Lambert transmission in
each color channel is exp(−k |B−P|), with extinction k in inverse metres [D].
Both meshes use Snell refraction and unpolarized Fresnel reflection for an air to water
index ratio of 1/1.333. The transmitted ray intersects a local plane parallel
to the resolved surface through the opaque sample. One additional depth
projection [D] refines this estimate at uneven beds and submerged objects.
Within two projected displacements of the outgoing screen edge [D], a cubic
smoothstep continuously reduces the displacement to zero at the border.
The shader rejects off-screen, foreground and above-surface samples and keeps
the last valid sample, starting with the unshifted ray. Signed camera-axis depth is used for
occlusion tests and reflection intersections. Water depth, stage, surface
gradients and hydraulic diagnostics remain those of the published water state.

Reflection and transmission share the velocity-advected surface normal.
Fresnel partitions radiance once. Pixel coverage is separate [D]. At the
near waterline, coverage follows the screen derivatives of signed depth
and the optical path to the opaque surface. This preserves the grazing
reflection of resolved shallow water. The outer water mesh also uses its
geometric overlap mask.

### Motion of unresolved surface detail

[Dolcetti et al. (2016)](https://eprints.whiterose.ac.uk/id/eprint/108067/)
distinguish stationary bed responses from patterns moving with the current
in shallow rough channels. The resolved surface stays on the published
stage. Both meshes use the signed horizontal water velocity as a local
approximation to the transporting velocity of unresolved slopes and
existing foam [D]. This optical approximation does not resolve a dispersive
wave spectrum or produce new wakes.

Sample the periodic maps along the local characteristic `x − u (t − tj)`
from the two adjacent reference times tj. A 0.5 s interval [D] bounds
deformation in nonuniform flow. Each reference time selects a translation
of the same tile using integer steps 24243 and 12449 modulo 65521 and
65519 [D]. These phase indices depend only on elapsed simulation time.
The optical clock reads `State.ElapsedSeconds + State.PendingSeconds`.
The pending part is world time already accepted between fixed steps.
A completed step transfers that duration from pending to elapsed without
changing their sum. Reading this time advances no physical state.
The renderer sends the two residues and fractional interval separately
to retain precision. The outer lake oscillation receives the same time
reduced modulo its common period `2π / 0.15` seconds. Pausing fixes all
these phases. A 200 m origin shift spans integer periods of each moving
texture, including the fine foam basis (109, 82) cycles per 200 m [D].

Normalize the pair of complementary cubic smoothstep weights to unit
Euclidean length [D] to preserve variance for uncorrelated samples. Each
reference enters and leaves at zero weight with zero time derivative.
For a travel distance d over one interval, retain a stationary component
with weight `r = 2^(−(d/ℓ)²)` and use `sqrt(1 − r²)` for the moving
component [D]. The half-correlation distance ℓ comes from the first
half-height crossing of the azimuthally averaged spatial autocorrelation
of each decoded slope map. The broad and fine distances are 0.10005 m
and 0.02099 m respectively. At zero velocity the slopes are stationary.

### Radiance through liquid

The [opaque scene copy](https://docs.godotengine.org/en/stable/tutorials/shaders/screen-reading_shaders.html#behind-the-scenes)
contains linear light before tone mapping, including shadows and the
substrate's own wet-soil albedo. Its opaque pass illuminates the ground
without a liquid interface. For a camera above the surface and a finite
opaque sample below it, approximate this sample as diffuse bed radiance
`L₀ = ρwet Eair / π` [D]. The bed is locally horizontal [D]. This also
approximates submerged portions of rough wood and rocks. The screen copy
does not separate specular, direct and diffuse light.

Use the [radiance law for refraction](https://pbr-book.org/4ed/Reflection_Models/Dielectric_BSDF)
with water index `n = 1.333`. At entry the factor n² in radiance cancels
the contraction of projected solid angle in Snell's window. The bed
irradiance therefore receives the incident flux transmission. For the
combined illumination use an isotropic incident hemisphere [D]. With
`w(μ) = 2μ (1 − F(μ))` and `μt = sqrt(1 − (1 − μ²)/n²)`, integrating over
μ from 0 to 1 gives `T = ∫w dμ = 0.933594`. The mean refracted path to a
sample h metres below the surface is `h ∫(w/μt) dμ / T = 1.193033 h`.
Evaluate the incident Beer–Lambert factor at that mean path [D].

For the return segment of length s, the bed contributes
`T L₀ exp(−k (1.193033 h + s))` below the surface. Add in-water scattered
radiance there. The [water-leaving radiance](https://oceandata.sci.gsfc.nasa.gov/files/resources/docs/technical/protocols_ver4_voli.pdf#page=28)
is this sum times `(1 − Fview)/n²`. The exit factor applies once. Diffuse
upward flux has escape fraction `T/n² = 0.525409`. The remainder is
internally reflected. This single bed reflection approximation [D] omits
subsequent returns, which matter most over bright bottoms.

Keep camera airlight outside both water paths, approximating its contribution
in the scene copy with the fog at the interface [D]. Surface reflection,
foam, ice and geometric coverage keep their own terms. The directional
light pass at the liquid or ice surface applies the engine's shadow visibility
to direct highlights, sunlit foam and ice. The same sun direction drives
the cloud-shadow projection and the highlights. Indirect light, resolved
reflections and the submerged scene retain their own visibility.
