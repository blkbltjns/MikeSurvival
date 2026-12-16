# Continuous historical watershed

Use the fixed [L7 footprint](watershed-footprint.md). Follow each surveyed drainage to the last 54 m square in the core before its final exit. Trace all its incoming paths, including paths outside the core that enter or re-enter it. Exclude land downstream of that exit and unrelated drainage outside the core. Each resulting catchment is one physical initial value problem [D]. Every core square belongs to exactly one catchment. No artificial outlet sits on an internal crossing of the core boundary.

## Exterior condition

Resolve the ground on a 2 m lattice throughout each catchment. The survey fixes the divide and downstream exit for 10,000 years [D]. Along the final outward face compare the 27 pairs of adjacent Stage A ground samples. Select the lowest paired sill, the minimum of the larger elevation in each pair. The exterior member at 2 m supplies a fixed receiving ground elevation for the historical and live solvers [D]. This is an imposed terrain condition without downstream backwater history. The external sample adds neither tributary area nor sediment. Geological reference discharge is the integrated runoff from owned cells. The measured exit discharge and its sediment and grain-size series belong to this one catchment.

Each land cell contributes its own runoff. Adjacent elevations, sediment, runoff, soil and fractured rock follow the [river](stage-b-rivers.md), [material](stage-b-materials.md) and [block](stage-b-clasts.md) equations across all storage boundaries. A tributary can join anywhere consistent with the evolving relief. The extent cannot represent capture from beyond the initial survey or long-term change in the external receiving bed.

## Publication and residency

Canonical ownership is fixed by the L7 sector and its in-core terminal coordinate. Only a descriptor from this world's canonical survey can publish terrain or supply its live grid. An explicitly selected observation reach can be solved directly for validation, without admission to the world cache. The queue orders the active watershed first and other watersheds by proximity. This controls scheduling only. Each solve already contains its tributaries.

Keep the compact geological result for each resident watershed. It supplies private contributor data and publicly owned core data through the same immutable reader. Register all in-core addresses together and materialize typed 54 m terrain pages only on demand. A mapped result remains available for live assembly and diagnostic reconstruction while the catchment is resident. Private contributor addresses never replace a neighboring sector's geography or trigger its ecological initialization. A public bilinear read requires the canonical page for every contributing corner. Exposed terrain, normals and runoff never depend on whether another catchment has already run.

Protect the requested L7 sector while it is being populated. Capacity limits are eviction targets for inactive watersheds. Evict entire catchments in least-recently-used order, including their public address index. Readers already holding a page or compact solution can finish. A later request can reconstruct the same terrain deterministically from the same survey. Startup terrain meshes and live water states are keyed to this footprint.
