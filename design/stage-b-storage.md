# One continuous drainage on tiled GPU storage

The historical solve owns the [surveyed contributing land](watershed-footprint.md) upstream of the last in-core outlet. A single survey supplies coordinates, datum, and material state. Every 2 m cell has one logical row-major address, regardless of storage location. Adjoining cells exchange runoff, sediment, rock, creep, and granular flux by the same rules at interior tile edges as inside a workgroup. Only the exterior watershed boundary has a prescribed outlet control; there are no intermediate pour points, temporal histories, or internal head conditions.

## Allocation and addressing

Dense diagnostic grids of the evolved terrain expand the same compact survey as live routing, including its private upstream cells. Their slope stencils and rock inventory are independent of neighboring cached pages. A terrain survey without an attached historical backend describes only the Stage A surface. The terrain cache evicts whole inactive surveys, releasing their mapped fields once all outstanding readers finish.

Map the survey rectangle to 16 × 16 tiles. Reserve physical pages for tiles intersecting the watershed or its one-survey-cell exterior sampling ring (which provides inherited elevations for spatial stencils; only owned cells evolve, and page zero contains no active cells). The tile table stores a multiple-of-256 slot offset in its upper bits and tile activity flags in its low byte. Logical neighbors resolve in world coordinates first, then translate through the same table as the parent; missing tiles map to page zero. The inverse directory maps packed readback to survey coordinates.

The two float storage buffers contain eleven full-precision planes apiece, and a separate buffer holds flags and flow routes (stride = physical slot count). Material properties shared by the whole drainage use the parameter block. Read initial elevation once after preparing the surface; the second float buffer reuses temporary fields between ordered weathering, water, and sediment passes while soil and rock retain their own storage. Sparse refinement pools and the block ledger retain distinct allocations. Readback uses individual planes and bounded 64 MiB refined-column pages. Use the Vulkan storage-buffer range for each descriptor and fail explicitly if a solve exceeds a device limit (never silently reducing resolution or splitting physics).

## Immutable terrain publication and residency

Canonical ownership is fixed by the L7 sector and its in-core terminal coordinate: only a descriptor from this world's canonical survey can publish terrain or supply its live grid (explicit observation reaches solve directly for validation without entering the world cache). Keep the compact geological result for each resident watershed so private contributor data and publicly owned core data read through the same immutable reader; private contributor addresses never replace a neighboring sector's geography or trigger its ecological initialization.

The terrain publisher holds seven FP32 planes (initial elevation, bedrock, stock, grain, erodibility, fracture, and discharge), the exact 32-bit address and ownership flags, and used refined columns (`32 B` per allocated parent plus the column atlas). For canonical terrain residency, or when a packed result exceeds the .NET byte-array length limit, use a private temporary file with deletion on close and a read-only mapping. Write each plane and column page once after material accounting and geometry diagnostics, retaining only the tile directory, published field view, geological inventory, and outlet metadata.

An immutable page reader holds its backing store independently of the solver, borrowing the field view during a 54 m page read (`56 B/cell` across 7 typed scalar arrays in `StageBL3Container`), checking membership and ownership flags, and returning independent typed samples with shared immutable geological records. Concurrent readers finish safely after solver disposal, and the last reference releases the mapping. Temporary storage failure propagates with no reduced-precision substitute. Evict whole inactive catchments outside the active nine-sector neighborhood by least recent use, removing all their public addresses together; later requests reconstruct identically from the same survey.

The geological command queue releases captured callback work after each attempt completes so an idle worker holds neither duplicate readback data nor the input survey or packed cell flags.

## Scheduling

Compute workgroups follow the survey rectangle; empty tiles exit uniformly. Workgroups cover the real eight-neighbor stencil, including diagonals at page corners. Barrier-separated pair colors use global parity. Iterative network sweeps keep a dirty map on logical tiles and test convergence across the entire graph. Refinement resizes only between completed passes, with no numerical boundary at a storage page. Storage layout validation cases live in [stream-validation-design.md](stream-validation-design.md).

## Live routing and sampling

The live grid uses one 27 × 27 page for each owned survey cell ordered by the survey's interior list, with a two-dimensional directory storing `firstSlot + 1` (`0` outside). The historical atlas supplies carved surface, cover thickness, grain diameter, refined columns, and deposited blocks per page. Compute normals on demand using actual neighbors across page edges and one-sided differences at the exterior. Full static cell structs need not persist after upload; laboratory rectangular grids without survey pages use the identity address map.

All hydraulic, mobile-bed, and wet-subcell indices refer to packed parents. Width, height, interpolation, tile flags, and render windows use logical coordinates; translate pressure and elevation stencil neighbors individually. Each live observation uses one immutable snapshot including page addresses and the fine-cell pool, and terrain mesh rebuilds use the same mapping as physical bed samples.
