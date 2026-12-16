# Dynamic water

## One watershed state

Each 2 m footprint uses the same physical rules. Liquid flows between 0.5 m volumes. The solver prepares empty receiving volumes before a wet front reaches dry ground and releases them when no liquid remains. The GPU owns water depth, signed flow, soil moisture, snow, surface ice and mobile soil. See the unified watershed design for forcing and transport. The model queries the published state at the requested world coordinates. Without watershed coverage the terrain is dry. Geological runoff used to evolve the bed supplies no surface water.

A query compares published free surface with the point elevation of the eroded ground, explicit terrain edits and exposed rock geometry. A point reads the containing 0.5 m volume and its signed face flows once the wet mesh has been advanced. The section integral samples those same volumes. The 2 m summary remains the interface for soil and whole-cell budgets. Point Froude number uses local depth. Discharge integrates the signed normal flux across the measured section. Rock profiles come from the geological catalogue whether a display block is present or absent. Explicit obstacles displace water through the watershed bed boundary. Catalogued drag is independent of display registrations.

## Live display

During real-time routing, each completed group of hydraulic and sediment steps can supply the current basin's display. The worker takes the first available result, samples at most every 200 ms of wall time [D] and takes the final result. A read-only 160 m window [D] covers the retained blocks and their sampling margins. It contains the actual half-metre depth, flow and bed together with the parent state and ice. The renderer projects one immutable view at a time and skips superseded views. The terrain texture uses current values. Each display update reports the basin size and the number of parents scheduled for fast routing, including temporary receivers.

Basins advance in upstream order. A basin awaiting its inputs retains its last completed state. The complete minute supplies the shared environmental state and replaces all temporary display windows. Display timing and location never feed back into routing, basin exchange, catch-up or saved state.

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
therefore uses the published control bed, B = centre stage minus centre
signed depth. This applies equally to dry and wet centres. At intervening
posts it adds the bilinear interpolant of B minus point elevation at the
surrounding centres to the local point sample [D]. This retains relief
below the control spacing. The residual is zero outside supported squares
and where the bed has no measured patch. A shared halo and unchanged
unsplit perimeter keep adjacent meshes continuous.

Natural bed motion and player earthwork enter once. Rocks occlude through
their own geometry. The correction does not depend on whether a particular
post would be covered by water. It leaves reconstructed liquid volume,
stage and contact physics unchanged. A gameplay point contact still uses
its independent height query, so it can differ from the displayed bed.

Shared posts use the same world coordinates and centred quarter-metre
derivatives. At a coarser neighbour the fine strip connects directly to
the unsplit edge [D]. The display's camera and snow contact queries and
deadfall support fit use the actual triangles, including those transitions.
The snow repose distance follows the same one-sided signed depth planes as
the liquid mesh. A post on a shared face is an open-water contact when at
least one incident wet control has more than 5 mm of reconstructed water
there, the [snow surface exposure threshold](weather-design.md) [D]. The
test includes centres, edge midpoints and corners. The adjacent dry control
retains its own dry interior. A shallower film retains its storage without
removing the overlying snow. This is a surface classification at each
publication, separate from the energy balance and melt rate. Existing canopy,
ground cover and obstacle drift fields interpolate over the added posts.

The snow toe follows the continuous 5 mm contour inside each half-metre
square. For posts outside the wet footprint the nearest point is either
on a square edge, at a corner, or on the line segment cut by the depth
plane. The horizontal or vertical projection onto a straight square edge
is itself a quarter-metre post whenever it is on the wet part of the edge.
The renderer therefore takes the smaller of the Euclidean distance to the
open posts and the exact distance to the clipped segments. The 6 m repose
neighbourhood [D] uses a 7 m sampling halo, including samples across
chunk boundaries. A discontinuity between controls remains at their face.

The terrain cache records positive support, open-water posts and clipped
segments with their sampling halo. A publication with the same contacts
keeps the terrain mesh while water geometry updates. Bed edits and mobile sediment retain their dedicated
dirty-cell updates. This refinement has no effect on hydraulic volume,
physical snow, collisions in the simulation or saved world state.

## Interactions

- A circular dig or fill uses a smooth radial tool profile. The terrain retains its detailed footprint on world-aligned 0.25 m samples [D]. Each overlapping 2 m cell receives the signed displaced volume divided by its full area. The detailed ground profile and the watershed conveyance bed represent the same excavation. A physical query applies the terrain edit once.
- Added water is an explicit volume source. Each intersected 2 m cell receives the area-weighted depth. A rectangular fill specifies a target water elevation above the terrain datum. Its footprint fraction controls the fraction of the deficit filled in partially covered cells.
- A placed boulder occupies a half ellipsoid. A seated cylindrical log occupies the chord through each transverse slice with the specified open fraction removed [D]. Integrating occupied height over the footprint and dividing by the full hydraulic cell area gives solid displacement. Removing the object reverses that displacement without exporting water. Tagged display registrations have no physical effect.

## Presentation

The view caches 16 m blocks at 0.25 m spacing [D]. A focus update changes only the requested view. The default request extends 44 m, with a 54 m retention radius [D]. Blocks are reconstructed when the watershed publishes or an explicit interaction changes the geometry. Entering, leaving and revisiting the region have no effect on storage, momentum, sediment or time.

A [volume-preserving reconstruction](water-surface-reconstruction.md) supplies one-sided stage and signed depth over each half-metre control. The point grid supplies rock exposure, ice and ancillary presentation data. Physical point contacts remain independent of the display geometry.

Each near block spans 16 m. The shared GPU mesh has a separate quad for
each 0.5 m control. Two 34 × 34 RGBA floating-point textures cover the
32 × 32 controls and one neighbor on each side. One holds the free surface
intercept and two rises with the X velocity, the other the signed depth
intercept and two rises with the Z velocity. A quad's four corners reproduce
the entire affine surface, including its 0.25 m midpoints. The rasterizer
interpolates signed depth *before* clipping its nonpositive part, preserving
the projected control's wet area and integral. The detailed opaque terrain,
snow, boulders and logs occlude any part below the visible bed. A block
without a published control field leaves the outer watershed visible.

At each east and positive-Z face, one block owns the vertical strip between
the two surface traces, including at 16 m boundaries. The strip has zero
horizontal area. It is split at an interior change of sign of the elevation
difference and collapses where the traces coincide. Both signed depths must
be positive for a fragment to survive. There are no walls against dry cells.
The outer mesh uses the same block origin for its mask across origin shifts.

The 67 × 67 point image covers the 65 × 65 world-aligned nodes at 0.25 m
spacing plus a halo, with texel centers aligned to nodes. It provides
Froude number, turbulence and watershed ice. Snow uses water equivalent
and the weather model's bulk density. The terrain overlays show soil,
moisture and accumulated deposition. No separate armor state evolves
on the display grid.

The geometric normal follows the local free-surface plane. Adjacent wet
controls supply horizontal velocity gradients for the resolved strain.
A subpixel film fades optically over the first 4 mm of depth [D] without
changing its reconstructed elevations. The join between differing surface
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
Caustics use the world-space position of the same sampled point. Both meshes
use Snell refraction and unpolarized Fresnel reflection for an air to water
index ratio of 1/1.333. The transmitted ray intersects a local plane parallel
to the resolved surface through the opaque sample. One additional depth
projection [D] refines this estimate at uneven beds and submerged objects.
Within two projected displacements of the outgoing screen edge [D], a cubic
smoothstep continuously reduces the displacement to zero at the border.
The shader rejects off-screen, foreground and above-surface samples and keeps
the last valid sample, starting with the unshifted ray. Signed camera-axis depth is used for
occlusion tests and reflection intersections. Water depth, stage, surface
gradients and hydraulic diagnostics remain those of the published water state.
