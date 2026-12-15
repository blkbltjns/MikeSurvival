# Dynamic water

## One watershed state

Each 2 m footprint uses the same physical rules. Liquid flows between 0.5 m volumes. The solver prepares empty receiving volumes before a wet front reaches dry ground and releases them when no liquid remains. The GPU owns water depth, signed flow, soil moisture, snow, surface ice and mobile soil. See the unified watershed design for forcing and transport. The model queries the published state at the requested world coordinates. Without watershed coverage the terrain is dry. Geological runoff used to evolve the bed supplies no surface water.

A query compares published free surface with the point elevation of the eroded ground, explicit terrain edits and exposed rock geometry. A point reads the containing 0.5 m volume and its signed face flows once the wet mesh has been advanced. The section integral samples those same volumes. The 2 m summary remains the interface for soil and whole-cell budgets. Point Froude number uses local depth. Discharge integrates the signed normal flux across the measured section. Rock profiles come from the geological catalogue whether a display block is present or absent. Explicit obstacles displace water through the watershed bed boundary. Catalogued drag is independent of display registrations.

## Live display

During real-time routing, each completed group of hydraulic and sediment steps can supply the current basin's display. The worker takes the first available result, samples at most every 200 ms of wall time [D] and takes the final result. A read-only 160 m window [D] covers the retained blocks and their sampling margins. It contains the actual half-metre depth, flow and bed together with the parent state and ice. The renderer projects one immutable view at a time and skips superseded views. The terrain texture uses current values. Each display update reports the basin size and the number of parents scheduled for fast routing, including temporary receivers.

Basins advance in upstream order. A basin awaiting its inputs retains its last completed state. The complete minute supplies the shared environmental state and replaces all temporary display windows. Display timing and location never feed back into routing, basin exchange, catch-up or saved state.

## Interactions

- A circular dig or fill uses a smooth radial tool profile. The terrain retains its detailed footprint on world-aligned 0.25 m samples [D]. Each overlapping 2 m cell receives the signed displaced volume divided by its full area. The detailed ground profile and the watershed conveyance bed represent the same excavation. A physical query applies the terrain edit once.
- Added water is an explicit volume source. Each intersected 2 m cell receives the area-weighted depth. A rectangular fill specifies a target water elevation above the terrain datum. Its footprint fraction controls the fraction of the deficit filled in partially covered cells.
- A placed boulder occupies a half ellipsoid. A seated cylindrical log occupies the chord through each transverse slice with the specified open fraction removed [D]. Integrating occupied height over the footprint and dividing by the full hydraulic cell area gives solid displacement. Removing the object reverses that displacement without exporting water. Tagged display registrations have no physical effect.

## Presentation

The view caches 16 m blocks at 0.25 m spacing [D]. A focus update changes only the requested view. The default request extends 44 m, with a 54 m retention radius [D]. Blocks are reconstructed when the watershed publishes or an explicit interaction changes the geometry. Entering, leaving and revisiting the region have no effect on storage, momentum, sediment or time.

Adjacent meshes share their world-aligned 65 by 65 samples and a one-sample halo for centered derivatives. Water height and rock exposure are sampled from the same terrain and water data as the public point queries. Surface ice thickness comes from the watershed. Snow depth is inferred from water equivalent and the weather model's bulk density. Terrain overlays report soil stock, moisture and accumulated deposition. No separate armor state evolves on the display grid.

Surface roughness for spray and whitewater uses the symmetric horizontal strain rate of wet neighbors. Following Prandtl mixing-length scaling, unresolved velocity is 0.4 times the smaller of depth and sample spacing times the strain rate [D]. Its ratio to shallow-water wave speed is a dimensionless optical roughness. Supercritical to subcritical transitions along the flow identify hydraulic jumps. These visual diagnostics cannot feed back into transport.
