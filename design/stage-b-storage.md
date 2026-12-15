# One continuous drainage on tiled GPU storage

The historical solve owns the [surveyed contributing land](watershed-footprint.md) upstream of the last in-core outlet. A single survey supplies coordinates, datum and material state. Every 2 m cell has one logical row-major address, regardless of storage location. Adjoining cells exchange runoff, sediment, rock, creep and granular flux by exactly the same rules at interior tile edges as inside a workgroup. Only the exterior watershed boundary has a prescribed outlet control. There are no intermediate pour points, temporal histories or internal head conditions.

## Allocation and addressing

Dense diagnostic grids of the evolved terrain expand exactly the same compact survey as live routing, including its private upstream cells. Their slope stencils and rock inventory are independent of neighboring cached pages. A terrain survey without an attached historical backend describes only the Stage A surface. The terrain cache evicts whole inactive surveys, releasing their mapped fields once all outstanding readers finish.

Map the survey rectangle to 16 × 16 tiles. Reserve physical pages for tiles intersecting the watershed or its one-survey-cell exterior sampling ring. That ring provides inherited elevations for spatial stencils. Only owned cells evolve. Page zero contains no active cells. The tile table stores a multiple-of-256 slot offset in its upper bits and tile activity flags in its low byte. A logical neighbor is determined in world coordinates first, then translated with the same table as the parent. Missing tiles map to an inactive page. The inverse directory maps packed readback to survey coordinates.

The two float storage buffers contain eleven full-precision planes apiece. A separate buffer holds flags and flow routes. Their stride is the number of physical slots. Material properties shared by the whole drainage use the parameter block. Read initial elevation once after preparing the surface. The second float buffer reuses temporary fields between ordered weathering, water and sediment passes. The soil and rock arrays always retain their own storage. The sparse refinement pool and block ledger retain distinct allocations. Readback uses individual planes and bounded 64 MiB refined-column pages. Direct terrain publication works from the packed data.

Use the Vulkan storage-buffer range for each individual descriptor. Do not silently reduce spatial resolution, drop patches or split the drainage into independent physics when storage cannot be allocated. The terrain solve fails explicitly if it exceeds a device limit.

## Immutable terrain publication

The terrain publisher holds seven FP32 planes (initial elevation, bedrock, stock, grain, erodibility, fracture and discharge), the exact 32-bit address and ownership flags, and the used refined columns. Their packed size is 32 bytes per allocated parent plus the column atlas. For canonical terrain residency, or when a packed result exceeds the CLR byte-array length limit, use a private temporary file with deletion on close and a read-only mapping. Write each plane and each column page once after material accounting and geometry diagnostics. Retain only the tile directory, the published field view, the geological inventory and outlet metadata. No query writes or re-solves terrain. Smaller standalone solver publications use the same addressing on their managed arrays.

An immutable page reader holds its backing store independently of the solver. It borrows the field view for the duration of a 54 m page read, checks membership in both axes and ownership in the flags, and returns independent typed samples with shared immutable geological records. Concurrent readers can finish after solver disposal. The last reference releases the mapping through managed lifetime tracking. File-backed storage allows clean pages to leave physical memory under pressure while preserving every bit needed to reconstruct a page. This changes retained private memory, not peak memory while generating the geological solution. Temporary storage failure is reported, with no reduced-precision or regional substitute.

The geological command queue may keep its most recently consumed callback while waiting. After an attempt completes, release the captured work before signaling the caller. The idle worker therefore holds neither a second copy of the readback data nor the input survey or packed cell flags. Caller-held terrain remains readable until its own readers release it.

## Scheduling

Compute workgroups follow the survey rectangle. Empty tiles exit uniformly. Workgroups cover the real eight-neighbor stencil, including diagonals at page corners. Barrier-separated pair colors use global parity. Iterative network sweeps keep a dirty map on logical tiles and test convergence across the entire graph. Refinement resizes only between completed passes. There is no numerical boundary at a storage page.

Validation checks upstream area, outlet discharge, net sediment and grain moments, recomputed ground, paired slopes and bed contact. A partial rectangular tile, an interior void, a contact across a noncontiguous page and a whole-drainage outlet are storage cases. A change in storage order alone must preserve the physical answer.

## Live routing and sampling

The live grid uses one 27 × 27 page for each owned survey cell, ordered by the survey's interior list. A two-dimensional directory stores the first slot plus one, with zero outside. The historical atlas supplies the carved surface, cover thickness, grain diameter, refined columns and deposited blocks for each page. Compute normals on demand using the actual neighbors across page edges and one-sided differences at the exterior. Apply the same canopy equations as the static ecological survey. Full static cell structs need not persist after upload. Laboratory rectangular grids without survey pages use the identity address map.

All hydraulic, mobile-bed and wet-subcell indices refer to packed parents. Width, height, interpolation, tile flags and render windows use logical coordinates. Translate pressure and elevation stencil neighbors individually. Each live observation uses one immutable snapshot, including its page addresses and the fine-cell pool. A terrain mesh rebuild uses the same mapping as a physical bed sample.
