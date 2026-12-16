# Watershed implementation and verification

## What determines where water flows

Terrain generation evolves rock and soil under long-term runoff. It returns a bed and its material properties. The game obtains surface water from the watershed simulation. There is no generated watercourse map. A dry slope can become a watercourse when rain, snowmelt or seepage supplies more water than can infiltrate or drain away.

The watershed maintains soil, snow, ice, bulk bed displacement and surface totals on 2 m footprints. When liquid is present, the GPU routes it on a 4 × 4 grid of 0.5 m squares. Before exchanging flow, the GPU also prepares empty receiving squares on the other side of the wet boundary. A dry footprint with wet soil alone stores no continuing fine surface state. The 2 m total is the average depth of the sixteen squares. The water budget counts that volume once.

| Process | Resolution | Check |
|---|---|---|
| Geological erosion | 2 m routing with adaptive 0.5 m or 0.25 m rock and soil columns | Compare calculated incision profiles to the local grain diameter. Check outlet continuity, receiver controls and sediment balance. |
| Rain, infiltration, snow and ice | 2 m soil and weather ledger with local liquid supply | Freeze, thaw, dry infiltration, perched lenses and water equivalent |
| Surface flow | 0.5 m in wet cells and their immediate receivers | Verify a low groove across a tile boundary, blocked banks, a resting lake and conservation during paging |
| Live sediment | 0.5 m face transport and bed balance | Measure both sides of a flooded divide, a quiescent control and solid loss against downstream storage |
| Player actions | Displaced solid volume or water input in the watershed | Compare excavations, obstacle removal, and added water before and after moving the view |
| Presentation | 0.25 m display samples from published water and terrain | Check views and signed transects at identical simulated times |

## Limits

- Neighboring sub-basins exchange minute-integrated water, momentum and sediment through paired 2 m boundary records. Backwater cannot propagate upstream through this one-way boundary.
- The groundwater store represents shallow perched soil water. It omits deep fractured aquifers and subsurface exchange across basin cuts.
- Live bedrock incision and time-dependent surface armoring are absent. Geological erosion resolves rock loss during generation.
- The GPU reserves a pool sufficient for all in-basin cells to flood. Only activated cells use a slot. The instantaneous allocation can include dry neighbors. Checkpoints store the pool through its high-water mark.
- The fine hydraulic mesh has a fixed 0.0625 s step. Large storms, deep water stability, full-world startup time, VRAM use, and gameplay frame times need separate measurements. A passing small-basin test establishes no performance guarantee.

See [surface water](../design/hydrology-design.md), [geological bed refinement](../design/erosion-refinement-design.md), [bedload](../design/live-bedload-design.md), [water queries](../design/dynamic-water-design.md), and [validation](../design/stream-validation-design.md).
