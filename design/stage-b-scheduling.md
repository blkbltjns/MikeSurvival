# Scheduling geological terrain

## Scope

A game focus identifies its centered L7 sector. Prepare this sector and
the eight touching sectors in the background, including diagonal neighbors.
A sector is a scheduling unit. Each job covers a [surveyed footprint](watershed-footprint.md)
including its contributors. The [Stage A window](geology-design.md) is
independent. Its 39,366 m L9 width spans nine L7 widths. It supplies no
additional filter on neighboring jobs. Scheduling cannot change any step,
resolution or input.
The explicit single-sector coverage and single-outlet foreground APIs
retain their own completion criteria. No terrain request advances water.

Track geological publication, [forest preparation](ecohydrology-design.md)
and [water catch-up](live-watershed.md#scheduling-and-recovery) separately.
The background workers prepare the historical terrain and forest baselines
even if the player stays in one sector. The active water state advances
in play. An inactive state catches up through its missing minutes on demand.
Whether the workers can finish before entry depends on the work remaining,
travel speed, simulation rate and available GPU time.

The host submits the latest focus. The terrain worker coalesces movement
and keeps working when stationary. It checks the requested outlet first.
It then chooses an eligible sector with the least weighted service.
Survey an unknown sector on its first turn. In a surveyed sector choose
the nearest eligible missing catchment by distance to its bounding box.
Ties use fixed coordinates and IDs.
Charge the elapsed time of each newly completed background job divided by its
sector's weight. Measure wall time including pacing [D]. Use weight eight
for the current sector and one for each neighbor [D]. If all nine stay
eligible and busy, the long-run shares are half the background service
for the center and one sixteenth for each neighbor. Unused shares go to
unfinished work. Retain service for
overlapping sectors across a move. Admit new sectors at the current
minimum. Never restart the order on each frame.

On a move, carry forward outstanding demand for overlapping sectors.
Recheck the resident publication before starting a solve. A request for
another page of the same canonical footprint joins its in-flight solve.
The forest worker shares initialization by public page coordinate and
historical inputs. A retained live population or player edit takes
precedence over a prepared baseline. Deduplication applies to repeated
requests for the same job. Separate finite surveys can still calculate
overlapping private contributors. [Growth](watershed-footprint.md#what-changes-when-coverage-grows)
never schedules extra physical work on accepted neighbors.

For a fixed set of nine continuously eligible, backlogged sectors, let
T bound the duration of a completed background job. At the start of a
neighbor's turn its weighted service is minimal. After that job each
other sector of weight w can receive at most wT of service plus one
final job of at most T before the neighbor is selected again. This gives
23T across the seven other neighbors and the center, or 24T including
the neighbor's next job. This bounds charged service between consecutive
completions. It excludes discovery, deferred and interrupted attempts,
foreground work and dispatch overhead. A move can change weights and
eligibility while retaining unequal service totals. There is no wall-time
deadline for an individual sector.

## Foreground and pacing

A synchronous terrain miss or a missing active outlet takes precedence.
If it needs the same solve, finish that solve at foreground speed.
Otherwise release the speculative workspace at a synchronized boundary
and retry the unfinished job from its deterministic initial state. Keep
partial results invisible. Priority changes, memory reclamation,
cancellation and shutdown can interrupt a pacing wait. Pausing the
gameplay clock alone leaves terrain preparation eligible. A GPU
command already submitted, host preparation and
publication work can delay interruption.

Split long background command lists at existing barriers and fence before
yielding. Preserve color order, reduction epochs and convergence checks.
Target 1.8 ms of work per submission group [D] using measured elapsed time.
Share one GPU time budget between the live-water and historical Vulkan
devices. Read a timestamp pair after the existing submission fence, with
the physical device's valid bits and timestamp period. On a queue without
timestamps, use submission-to-fence elapsed wall time and report the
measurement method. Charge both devices, including transfers, from the
same rolling second. Time in concurrent queues can overlap so these
charges estimate demand, not hardware utilization. Use 10% by default
[D], configurable via `--watershed-gpu-percent` from 1 to 100. Active water, synchronous startup, direct
terrain reads and urgent switches proceed even over budget and charge
their work. Only speculative packets wait for available time. Do not start another
speculative packet while the live worker is servicing an active request. Charge a
second short-term budget to smooth bursts. Reduce background service if
the measured frame time exceeds its target [D]. If the foreground alone
consumes the allowance the background waits, then resumes when time is
available. Report background time, active time, overruns and measurement
source. A single dispatch, preparation, mapping, publication or driver
stall can exceed the packet target. Report missing basins among surveyed sectors separately from the count of undiscovered sectors. An in-flight job is included in outstanding work until publication. No guarantee on display frame time
follows from a GPU time budget.

Use the shared memory accounting for admission. When capacity is
insufficient, defer just that candidate, retry after a cooldown and
continue trying other eligible jobs. Retain no partial terrain.

## Terrain needed for local weather

A single tree may stand on one L3 page while its ground elevation depends on
positive interpolation weights on another. Identify missing pages along the
actual observation path, including the [local shelter](micro-shelter-design.md)
obstacles. Each column must come from its owning sector. A private upstream
contributor cannot supply public heights. Request the exact missing page
through the foreground path. Release the weather synchronization lock before
waiting for any terrain solve. Terrain demand never advances the event clock.

The weather worker coalesces requests after a wait. It discards incomplete
observations and checks the latest position, weather epoch, vegetation and
water inputs again. A live bed or water publication invalidates spatial
results. An observation with no elapsed time updates local wind, shelter,
snow, precipitation and exposure only when the position, terrain, weather,
activity and loads still match. Its cache is separate from the body step.

After steering, project the actual duration offered by the frame, including
previously charged fractional time. Check that projection before accepting
a fractional interval and again at each body step or activity boundary.
The integration thread evaluates the ordinary atmospheric and snow snapshot
for that step privately. Other readers retain the committed state. Evaluate
the local conditions against the proposed snapshot and a copy of the body's
weather cache. Publish the forecast and cache only when the observation
succeeds, then commit the corresponding clock and body interval once.
Discard a failed proposal and request the exact missing page on the worker.
Retain committed steps, the pending activity transition and the unspent
duration. A loading interval may span several complete catchments. Expose
it separately from gameplay frame time.

## Residency

Publish each immutable surface through a temporary read-only mapping.
Keep the current nine sectors protected from inactive-result eviction,
including while their neighbors are being populated. The count of
mapped catchments can exceed the inactive cache target. A separate
bounded cache of 4,096 decoded pages [D] limits retained managed arrays.
A page can always be decoded again from its mapping. Existing readers
hold their own references. Entering a sector replays the addresses of
its already resident catchments for independent forest scheduling.

For seed 20260412 the nine sectors around the origin hold 472 outlets,
59,049 public pages and 87,483 total pages including private contributors.
The mapped scalar planes use about 2.4 GB before refined columns. They
consume temporary storage with the lifetime of each mapping. The
decoded-page target corresponds to about 160 MiB of scalar arrays before
rocks and refined columns. One speculative watershed may be in flight.

## Device memory and admission

Historical terrain and [live water](live-watershed.md) share an allocation ledger. Count the actual size of each successful device-local `VkDeviceMemory` allocation until it is freed, including local staging and transfers. Count sparse backing blocks only once when allocated. Reserved addresses and memory on a separate host heap do not consume this allowance. Report the current and peak totals, pending requests, planned live growth and deferrals. The GPU time target does not set a memory ceiling.

Consult the [Vulkan heap budget and usage](https://docs.vulkan.org/refpages/latest/refpages/source/VkPhysicalDeviceMemoryBudgetPropertiesEXT.html) on the selected local storage heap. Subtract the larger of driver-reported usage and local watershed allocations from the driver budget. The driver value estimates current process use and may include the same allocations. Without the extension, subtract measured allocations from advertised heap size and report that external pressure is unknown. Neither estimate guarantees future allocation success. Allow for a burst of foreground demand equal to the smaller of 1 GiB and one tenth of heap size [D]. Deduct pending allocations and the unallocated portion of any current live load plan. Live work and immediate terrain demand retain priority. On Windows retain at least 1 GiB of host commit headroom [D] for speculative terrain admission.

For each speculative outlet, check the required field banks against known pressure before materializing the CPU survey. Confirm any rejection against a fresh sample. Then check the larger simultaneous workspace of survey preparation and erosion, including the clast journal, packed halo, routing tables and initial column store. Recheck driver pressure on actual allocations, including alignment and growth while old and new buffers coexist. Release the workspace on interruption. A foreground request for the same outlet joins the existing solve. Skip a deferred candidate for five seconds [D] while serving other eligible outlets. One job can remain deferred while pressure persists. Retain cooldown across moves, dropping expired entries and outlets outside the active ring.

Announce a live load before checking capacity. When its demand conflicts with resident speculative buffers, request their release and wait outside the ledger lock. The historical worker checks even during GPU pacing waits. It finishes an already-promoted foreground solve or releases the whole speculative workspace at the next safe boundary. Check the live load against fresh capacity after release. Retire the load reservation on success or error. Recoverable host or device memory exhaustion during speculative storage creation, allocation or binding defers the outlet. A speculative job exceeding the device's descriptor range remains blocked for its time in the ring and reports an explicit count. Device loss, command errors, solver invariant violations and foreground failures propagate.
