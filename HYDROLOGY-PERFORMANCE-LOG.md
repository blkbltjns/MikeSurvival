# Hydrology performance log

This is a record of measurements through 2026-12-14. Current mechanics belong in the [live watershed design](design/live-watershed.md) and [storage design](design/watershed-cache.md). The linked experiment files are local archives on the benchmark machine. The results and scope below remain useful without those files.

## What to reuse

1. **Prioritize data reuse at fixed physics.** Fusing surface calculations, compacting tile edges and listing sediment work cut a full storm minute at 16 Hz from 248.228 to 62.558 wall seconds in the final instrumented port, with matching clocks and endpoint hashes. The prototype took 57.634 s. See [the measured scope](#current-production-benchmark) before extrapolating. The historical 21.605 s result used an older drag law and a different workload.
2. **Keep sparse membership separate from cell resolution.** The largest storm trial with coarsening removed 75.5% of the control volumes yet paid more elapsed time. Fine terrain, contact, transport, infiltration and scheduling costs survived. Measure the full coupled advance.
3. **Retain FP32 for feedback.** Lossless static packing and storage reused after its last reader saved 290.62 MiB on measured payloads. Coarse dynamic formats lost real increments even where a single snapshot looked accurate.
4. **Preserve the stability check.** A dry startup with little mobile sediment gives a misleading picture of clock sensitivity. Use a moving bed, a storm, an advancing wet contact and an outlet when deciding whether a change is safe.

## What the numbers mean

The main device was a GeForce RTX 4070 SUPER. Unless specified, times are wall seconds per **60 simulated seconds** and exclude restoration, compilation, rendering and final downloads. Shared GPU loads varied. Single pairs establish scale. Small differences need repeated, order-reversed runs. Do not add savings from different baselines.

- **Wall** includes synchronization and host delays. **Vulkan** timestamps bracket GPU commands and can include preemption. Some historical phases were sampled every 13th call and extrapolated. **Process GPU** is Windows WDDM engine time attributed to this PID on one node via D3DKMT. It can omit work on other engines, waits and time spent on other applications. All three measures overlap. The difference between elapsed and process times cannot isolate CPU overhead. [Timing method][e1] · [process and Vulkan comparison][e2].
- **Matched** means equality for the recorded fields and inputs. Early six-hash checks cover parent state, mouth, supply/loss, coarse bed and ice, fine water and fine bed ordered by physical owner. They do not prove identical trajectories, transient scratch, or other inputs. **Experimental** means the method, grid or numerical answer changed. **Rejected** records the failure for that implementation.
- **L1** below sums absolute differences at paired physical sites and divides by the reference sum of magnitudes. Signed discharge counts east and south faces once. Bed error uses signed changes from the same initial bed. Final net scour adds local lowering only. Gross movement counts each transfer even if it is later reversed. A 33% screen in some trials was an exploratory aggregate target [D]. It cannot certify local accuracy.

## Workload and user-visible cost

| Scope | Evidence and limits |
|---|---|
| [Central L8 drainage][e3] | Seed 20260412. The tested outlet (−44, −121) spans 33,644 pages, 24,526,476 two-metre parents and 98.105904 km², including upstream-only land. It is one of 80 [drainages][e4]. Historical terrain formation has [separate timings and budgets][e5]. |
| [First dry minute][e6] | The seasonal start has zero liquid on the surface. Groundwater emergence and near-saturated soil leave 3,238,336 wet parents. Peak allocation reaches 4,006,563 including drained cells and possible receivers. The common **dry benchmark** advances the next minute from that checkpoint. Dry weather still has moving water. |
| [Headwater fixture][e7] | A saved 669,222-parent branch with 25 outlets is useful for rapid comparisons. Original and subsequent storm costs were 2,315 and 298 ms with different wet membership and physics. The [pass breakdown][e8] explains the added donor and shear work. This fixture cannot substitute for the complete owner in gameplay. |
| [Live pacing][e9] | In a stationary Godot creek scene with two loaded basins, 3840 × 2160 output upscaled from 2560 × 1440, storm routing FPS went from 30.3 to 46.2 when work yielded to graphics. Overall averages moved from 45.7 to 47.7. The time allowed for rendering counts toward worker wall time. [Catch-up][e10] and [ordinary routing][e11] have different workloads. |

## Current production benchmark

The [scratch harness][e12] restored the minute-10 storm state with a reader accepting its older header, and reused the archived forcing. Each row covers exactly **one 15 s physical exchange** on 98.105904 km² with 240 steps at 16 Hz. These are single observations with timestamps on every dispatch. Bytes below are the solver’s tracked allocations at the end of advance (the D record, including shared resources).

| Matched run | Wall s | Process GPU s | Vulkan sum s | Continuity Vulkan s | Tracked bytes |
|---|---:|---:|---:|---:|---:|
| [Production control before fusion][e13] | 55.226 | 50.433 | 54.955 | 29.354 | 5,516,087,472 |
| [Parallel continuity][e14] | 31.488 | 27.381 | 31.233 | 5.819 | 5,516,087,472 |
| [Fused tile][e15] | 21.612 | 17.565 | 21.366 | In tile | 6,848,155,872 |
| [Fused with sediment list][e84] | 18.694 | 15.664 | 18.472 | In tile | 6,850,737,024 |
| [Fused with compact edge storage][e85] | 16.893 | 12.217 | 16.588 | In tile | 6,411,948,240 |
| [Fused with compact edges and sediment list][e86] | **14.145** | **11.116** | **13.868** | In tile | **6,415,014,080** |

The [phase 2 change][e16] assigned a lane per child, retained ascending-order compensated reductions and left the outlet calculation serial. It saved 43.0% wall time at equal allocation. The [fused tile][e17] computes adjacent contacts, donor limits, shear and continuity together. [Variable edge storage][e87] reserves 0, 8 or 12 shared positions per parent. The [sediment list][e88] includes mobile parents, possible receivers, existing bed records and outlets. It uses the inactive portion of the slot stack. The two sediment passes took 0.011 s combined on this workload with the list vs 2.94 s on compact tiles alone. Enrollment cost is included in the tile.

The combined trial took 74.4% less wall time than the control (3.90× throughput) with 899 MB more tracked memory. Parent state, loss, tile flags, mouth, coarse bed and ice, and physically ordered wet and fine bed hashes matched in [all six trials][e89]. Each ended with 8,486,406 live wet slots. Raw pool bytes differ because parallel allocation order changes. The [independent bounds check][e90] found 15 tiny negative soil values inherited from the checkpoint and none at the first three runs’ endpoints. The snapshots exclude transient per-slot rounding buffers. This comparison alone cannot establish parity for every intermediate state, sustained throughput or performance with rendering.

The **full simulated minute** advanced four 15 s exchanges of 240 steps each. The [baseline](file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/cell-profile-1659/fullbase/result.csv) took 248.228 s wall, 226.573 s process GPU and 247.223 s summed Vulkan. The [combined prototype](file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/cell-profile-1659/fullfast/result.csv) took 57.634, 46.101 and 56.827 s respectively. That is 4.31× wall throughput, with tracked memory rising from 5,566,419,120 to 6,465,345,728 bytes. The [comparison](file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/cell-profile-1659/compare.py) matched the seven hashes, all four clock records and slot counts, including 8,677,678 live wet slots. This was a standalone run with a warmed, restored storm. Its 2.37 s margin over real time leaves little room for rendering or other basins.

The production port uses the combined tile and sediment list. An [initial integration check](file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/continuity-opt/integration.log) caught a failure on grids with fewer than four terrain tiles. A buffer padded to a minimum of 16 bytes overstated the mask count and moved the group origins out of range. The shader now starts the origin list exactly after ⌈width/4⌉ × ⌈height/4⌉ masks. Release GPU tests passed all [four affected cases](file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/continuity-opt/smalltests.log) and [19 other focused cases](file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/continuity-opt/largechecks.log). They include rain and infiltration budgets, a dry flume with a live outlet across shifted grid seams and four odd batches of 241 steps, dense and sparse reloads, page boundaries, oblique drag, and partial and complete sediment depletion. The [review](file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/continuity-opt/review.md) documents the memory and stock checks. This was targeted testing on one Vulkan device.

The [final port recheck](file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/cell-profile-1659/fullport/result.csv) repeated that storm minute with the corrected group indexing and per-step clock telemetry. It matched all seven hashes, the occupancy counts and all 960 intervals of the baseline. At 62.558 s wall, 49.670 s process GPU and 61.008 s summed Vulkan with 6,465,345,728 tracked bytes, this run was **3.97× as fast as the baseline**. Its elapsed time exceeded real time by 2.56 s. Neither measurement establishes real-time operation with the game rendering.

Two other runs distinguish the effect of clock and workload.

- **Changed clock, experimental.** A [4 Hz minimum](file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/cell-profile-1659/fullfour/result.csv) produced **zero 4 Hz steps**. At the first depth check 0.594 m exceeded the 0.204 m limit for 0.25 s. All 480 accepted steps ran at 8 Hz. Time was 29.563 s wall, 25.729 s process GPU and 29.054 s summed Vulkan. Against the final 16 Hz run, [paired endpoint differences](file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/cell-profile-1659/clock.md) were 0.788% for fine depth, 7.102% for signed face flow and 27.387% for signed bed change during the minute. Scour and deposition differed by 23.644% and 31.129% spatially. The largest local depth and bed differences reached **556 mm and 278 mm**. Both runs exported zero through the outlet and had about 2.13 m³ water imbalance against 13,454 m³ of precipitation. Small differences in total storage do not establish local agreement. The production minimum remains 16 Hz.
- **Dry weather, 16 Hz.** The [final dry run](file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/cell-profile-1659/dryport/result.csv) took 26.845 s wall, 17.597 s process GPU and 26.084 s summed Vulkan with 4,217,198,784 tracked bytes. The [cross-check](file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/cell-profile-1659/drycompare.py) matched the 3,289,185 live wet slots and all six comparable field hashes against the [earlier tiled vector run][e28] at 26.561 s. The loss check hashes the trailing loss bytes in the archived supply buffer. There is no paired tile-flag hash in that archive. These separate runs used different instrumentation and do not establish a timing advantage.

The [benchmark scripts and data dictionary](file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/cell-profile-1659/README.md) describe the saved timings. All six 15 s trials retain their CSVs and hashes. The 17 duplicate short-run payloads were removed. All full-minute comparisons retain their spatial data.

## Fixed-clock routing and ordering

| Change | Outcome | Evidence |
|---|---|---|
| Reuse static slopes during a wet slot's lifetime, then combine continuity and infiltration | **Matched.** Dry minute 45.388 → 36.084 → 35.560 s. Slopes cost 8 bytes per committed wet slot. Recompute on admission. Retain mobile bed changes. | [Timings and hashes][e18] |
| Replace independent component drag with vector Manning resistance | **Physics correction.** A uniform diagonal slope gave 0.694 vs 0.583 m/s with componentwise drag, about 41% excess shear. In separate full runs, V36 took 35.697 s and the initial V37 vector implementation took 51.535 s. | [Directional control][e19] · [production][e20] |
| Exchange only 14 predictor words per parent and combine resistance work | **Matched V37.** Recomputing the south direction took 51.694 s. Saved edges plus the atomic flag fix took 47.552 s, down from 51.535 s, with 960 fewer dispatches. The final estimate assigns 9.94 s to prediction, 10.80 to resistance, 10.70 to donor and shear, 9.88 to continuity and 4.41 to sediment. | [Alternatives][e21] · [final run][e22] |
| Separate perimeter pass | **Matched, slower at scale.** Saved 7–8% on the branch but raised full time 35.437 → 36.530 s. | [Strip][e23] · [seam checks][e24] |
| Contiguous 16 × 16 hydraulic tiles | **Matched earlier control.** 35.465 → 26.842 s. Hydraulic work fell 29.26 → 15.03 s, while sediment donation and state publication rose 2.39 → 7.91 s. | [Tiling][e25] |
| Alternate water banks instead of copying results | **Matched tiled control.** 26.747 → 21.605 s. Perimeter-only staging saved 160 MiB but took 27.303 s. A 16 × 8 shape took 27.362 s. The vector implementation later matched V37 at 26.561 s in a separate measurement. | [Five variants][e26] · [vector verification][e27] · [vector timing][e28] |
| Compact inactive sediment work | **Mixed.** Active lists cut donor time 14.18 → 7.28 ms but increased continuity 93.00 → 104.78 ms on the creek. A different exact skip combined with alternating storage took 21.496 vs 21.605 s on the full dry run, within likely noise. **Rejected** fused donor differed at 1,417 bed and 15 depth positions in one step. | [Compaction][e29] · [donor diagnostics][e30] |
| Skip wholly dry groups or reuse previous drag | Dry screening eliminated 9.30% of group updates on the branch under clear forcing and zero in rain. Signed supply or credit persisted on all dry parent steps there. Alternating internal drag reuse cost 7–8% more. | [Dry gate][e31] · [drag reuse][e32] |
| Topological breadth-first order | **Rejected.** Median 1,957 breadth levels per dry tick. Warm branch time increased from 195 ms to 20.36 s. The simultaneous remainder still needs explicit handling. | [GPU traversal][e33] · [graph][e34] · [reversals][e35] |
| Fuse motion detection into proposals | **Matched** local water and flows, 7.5–13.3% saved on 256 m lateral-only extracts. No coupled full-basin claim. | [Dispatch][e36] |

## Cell size, storage and activation

| Trial | Result and consequence |
|---|---|
| [Five resolutions][e37] and [geometry rebuild][e38] | On the warm headwater the 2 m grid exported 2.93 m³ vs 34.36 m³ at 0.5 m. Terrain averages can close narrow paths. Rebuilding only changed profiles can save work after the bed settles, at the cost of finding those changes. Preserve physical sills. [Fresh-slot volume reconstruction][e39] also needs actual displaced heights. |
| [Flow cutoffs][e40] and [oriented strips][e41] | **Rejected.** Low net perimeter flow can hide interior motion. Common-stage or common-film reconstruction changed fronts. Oblique strips cost more on real creek extracts. Unprotected strips moved water across blocked sills. |
| [Compacted leaves][e42] | Earlier **lateral only** experiment, with stationary bed. Changing resolution reduced an indirect all-fine control from 48.692 to 19.200 s, but regular tiled water took 16.117 s. The packed solver reserved 9.185 GB vs 5.207 GB tiled. |
| [One layout per second][e43] | **Lateral only**, vector drag. Rebuilding each tick took 32.282 s at the higher cutoff. Once per second took 21.051 s vs 20.528 s tiled fine. One dry neighbor can temporarily block advances. The full 16-step reach took 43.679 s in the lower-cutoff case. The separate [coupled check][e44] retained fine backing. |
| [Coupled storm minute 11][e45] at 480 steps | All-device uniform took 53.016 s. Compact all-fine took 38.424 s, moderate 39.428 s and aggressive 39.759 s. Mean volumes were 147.83, 79.83 and 36.18 million in the compact runs. [GPU hydraulic estimates][e46] **rose** from 29.39 to 30.22 and 30.88 s. Bed remained about 6.3 s. Classification cost about 1.55 s. The fine backing, perimeter segments and velocity reconstruction still execute. |
| [Coupled accuracy][e47] | Compact packing reproduced the corresponding mixed outputs. Moderate and aggressive depth / face flow / signed bed L1 vs original uniform were 0.93 / 1.73 / 1.89% and 2.10 / 5.93 / 6.35%. Largest depth gaps were 237 and 345 mm. Raw discharge interpolation produced a 15.87 m cut. Velocity interpolation with a donor check eliminated that extreme in this test. **Reject** the unguarded interpolation. |

**Practical distinction.** At minute 10 the [size estimate][e48] gave 77.4 M vs 145.9 M volumes yet only 256 MiB fewer with per-leaf ownership and remap buffers. The actual compact runs retained 16-lane backing. They reduced the alternate record by staging only the tile edge. The all-fine and mixed runs used 7,013 and 6,997 MiB respectively, vs 7,334 MiB original. Credit the measured saving to layout.

## Clock, delivery and bed response

All reduced rates, pressure methods and interpolation rules in this section are **experimental**. Each clock comparison uses a common starting state within that row.

| Test | What was measured |
|---|---|
| [Headwater clock sweep][e49] | In 9 morning minutes 4 / 8 / 16 / 64 Hz delivered 66 / 161 / 191 / 192 m³. Most missing delivery stayed on the ground. Closely matched storage totals alone can hide a transit error. |
| [One-second infiltration][e50], [four-litre test][e51] | Infiltration reuse raised large dry time 35.475 → 36.178 s. Holding discharge on alternate ticks under 4 L per parent took 22.84 vs 21.61 s. Without a change guard the largest bed gap was 743 mm. Drag simplification also [failed to save time][e52]. |
| [16 vs 2 Hz creek hour][e53] | **Rejected.** With the wave check disabled, storm outlet delivery was 171 vs 1,582 m³ and terminal surface storage rose 1,408 m³. Both clocks rebuilt the layout once a second. The [ordinary stability guard][e54] immediately refined the slow run. |
| [Implicit pressure][e55] | Storm hour at 4 Hz delivered 1.14% less than 16 Hz while scour fell 34.89% and gross movement fell 82.71%. First three clear minutes at 4 vs 16 Hz took 10.11 vs 12.06 s wall and 4.38 vs 7.79 s process GPU. Only 4 Hz completed the implicit storm hour. [Raw archive][e56] · [sediment audit][e57]. |
| [Incoming credit][e58] and [solid availability][e59] | On a two-second, 64 m diagonal test, two simultaneous credit sweeps restored 1.95 m/s from 1.414 m/s at 4 Hz. Sediment credit helped only where stock ran out. On a thicker bed with no stock limit the 4 Hz trial still moved 32% less than 16 Hz. |
| [Multirate wave study][e60] | Holding the bed between solves hid within-step lag. [Updating it every tick][e61] while refreshing transport coefficients at 1 Hz and integrated intake at 0.5 Hz passed the 10 s periodic 8 Hz wave screen. On the [full dry minute][e62], paired wall time rose 13.547 → 14.280 s vs ordinary 8 Hz. Most films had no mobile sediment to reuse. |
| [Uniform clock, dry][e63] | A separate reversed-order comparison gave 6.965 vs 13.723 s for 4 and 8 Hz. At 4 Hz vs 16 Hz, depth / flow / bed errors were 0.483 / 0.985 / 15.783%. Six of only 14 changed bed sites exceeded 33% locally. |
| [Storm start][e64] and [continuation][e65] | The first tested minute took 9.723 / 18.850 / 37.659 s at 4 / 8 / 16 Hz. In the 15 completed minutes at nominal 4 Hz, only 383 of 8,722 steps were 0.25 s. The guard required 4,529 half-steps and 3,810 quarter-steps. Wall total was 968.53 s for 900 simulated seconds. Storage placement also changed after minute 5. No 30-minute forecast follows. |
| [Local clocks][e66] | Storm minute 11. A 0.25 s ceiling had 29.27% signed bed error vs fixed 8 Hz and cost 73.60 vs 38.42 s. At 0.5 s the result was 34.64% and 61.60 s. Selection, 16 Hz event dispatch and fine bed work still ran. [Interpolating shear][e67] did not get any local-clock case below 33%. |
| [Repeatability][e68] and [9 Hz][e69] | The 8 Hz repeat matched. Switching that same solver to 9 Hz moved depth / flow / bed by 0.47 / 4.99 / 14.05% L1. Local sediment differences can exceed whole-domain differences by orders of magnitude. The baseline is a reproducible numerical comparison. |
| [Coupled collocation on the straight creek][e70] | A saturated 304.8 m channel with a 5 s inlet ripple gave a 0.0633% final bed discrepancy between 1 and 8 Hz. [Independent smooth solution][e71]. This does not establish validity on dry terrain, changing contact, or exhausted bed. |
| [Full storm collocation][e72] | **Rejected** full coupled trials at the first step. A separate [local face repair][e73] completed 775 steps in [108.787 s][e74] vs 480 in 38.424 s. Boundary fingerprints agreed. Signed bed L1 still reached 31.44% with 184 mm maximum local bed error. Method and actual clock both changed. |

## Precision and memory

- **Measured lossless packing.** [Terrain, channel profiles and transient supply][e75] saved 93.50, 103.56 and 93.56 MiB respectively before alignment. All 24,526,476 terrain records and 62,585 channel profiles passed a CPU word audit. Keep the wide fallback and separate loss carry. Reuse the retired infiltration word only after the final old-front reader.
- **Memory accounting.** The [storm allocation ledger][e76] and [dynamic][e77] and [static][e78] ranges distinguish capacity, live slots, required addressing and signed precision. Moving bed means into existing patches could save about 96 MiB at this occupancy. [Bed reuse][e79] is an estimate. No timing or implementation claim.
- **Rejected blanket FP16.** [Periodic tests][e80] saved 8.5–8.7% compute time on two deeper cases with FP16 storage but lost water. Half math generated invalid sediment flux on the first 2 mm film step. Half discharge alone changed erosion locations. [Fixed-point wet storage][e81] needs range checks and carry. [Wider soil and bed scales][e82] lost small increments. Two extra bytes of residual restored them at the original memory cost on the test.
- **Encoding only.** [Shared parent bases][e83] with scaled residuals and fallback cut the minute-10 absolute depth-volume error from 8.464 to 0.752 m³ vs direct half. Unprotected mean residuals yielded 1,566,393 negative depths. A single encode/decode does not test cumulative drift.

## Recording another result

Record the source revision or scratch copy, saved start and forcing, physical duration, accepted clocks, memory placement, instrumentation, order and repeat count. Compare owner-ordered physical fields as well as water, sediment and loss balances. Report clock changes and failures, including rejected runs. For differences, include maxima, regional errors, outlet timing and the absolute moving quantity behind each percentage. A balanced ledger cannot by itself detect a blocked face, a dry film carrying old momentum or canceling erosion and deposition.

[e1]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/compact/implicit/timing.md
[e2]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/timing.md
[e3]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/history.md
[e4]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/C-domains.csv
[e5]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/fullbudget.md
[e6]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/dry-minute.md
[e7]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/timing/README.md
[e8]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/qperf/README.md
[e9]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/water-scheduling.md
[e10]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/creek-performance.md
[e11]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/creek-routing-performance.md
[e12]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/cell-profile-1659/design.md
[e13]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/cell-profile-1659/b1/result.csv
[e14]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/cell-profile-1659/cont/result.csv
[e15]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/cell-profile-1659/fused/result.csv
[e16]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/continuity-opt/design.md
[e17]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/cell-profile-1659/fusion/apply.py
[e18]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/opt/summary.md
[e19]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/compact/strips/resistance.md
[e20]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/compact/production/README.md
[e21]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/compact/production/paired.md
[e22]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/compact/production/final/result.csv
[e23]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/strip/README.md
[e24]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/fusion-validation/REPORT.md
[e25]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/tiles/README.md
[e26]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/experiments/README.md
[e27]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/physics.md
[e28]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/control/result.csv
[e29]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/bed-fast/README.md
[e30]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/experiments/sediment.md
[e31]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/dry-gates/README.md
[e32]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/reuse/README.md
[e33]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/bfs/README.md
[e34]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/graph/README.md
[e35]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/flow-reversals/REPORT.md
[e36]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/compact/dispatch/README.md
[e37]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/five-grids/NOTES.md
[e38]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/five-grids/geometry/README.md
[e39]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/volume-check/README.md
[e40]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/cutoff/README.md
[e41]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/compact/strips/README.md
[e42]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/compact/full/README.md
[e43]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/compact/once/README.md
[e44]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/compact/once-coupled/README.md
[e45]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/resize/README.md
[e46]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/resize/costs.csv
[e47]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/resize/accuracy.md
[e48]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/mix-memory.md
[e49]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/water-time-step.md
[e50]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/intake/README.md
[e51]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/volume-time/result.md
[e52]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/volume-drag/README.md
[e53]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/compact/hour-coupled/README.md
[e54]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/compact/twohz-coupled/README.md
[e55]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/compact/implicit/README.md
[e56]: file:///E:/dev/MikeSurvival-experiment-implicit
[e57]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/compact/implicit/test/erosion.md
[e58]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/compact/transfer/README.md
[e59]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/compact/transfer-sediment/README.md
[e60]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/compact/transfer-sediment/diagnosis/parcels/integral/schedule/README.md
[e61]: file:///C:/Users/miket/.codex/visualizations/2026/12/12/01a26b0f-f687-73d1-b3c3-e9be01e93ce3/stage-b-audit/network/l8/compact/transfer-sediment/diagnosis/parcels/integral/schedule/tangent/README.md
[e62]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/README.md
[e63]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/README4.md
[e64]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/storm.md
[e65]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/long-timing.md
[e66]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/resize/time.md
[e67]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/resize/curve-results.md
[e68]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/resize/replica-check.md
[e69]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/resize/nine-pair.md
[e70]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/creek-hour/coupled/README.md
[e71]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/creek-hour/coupled/analysis/README.md
[e72]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/resize/gl3/README.md
[e73]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/resize/gl3/repair/first-physics.md
[e74]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/resize/gl3/repair/timing.md
[e75]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/terrain/README.md
[e76]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/memory10-ledger.md
[e77]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/memory10-dynamic.md
[e78]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/memory10-static.md
[e79]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/deltas/bed-reuse.md
[e80]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/half/README.md
[e81]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/half/fixed/README.md
[e82]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/half/fixed/revised/README.md
[e83]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/deltas/results.md
[e84]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/cell-profile-1659/grain/result.csv
[e85]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/cell-profile-1659/compactcheck/result.csv
[e86]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/cell-profile-1659/compactgcheck/result.csv
[e87]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/cell-profile-1659/fusion/compact.py
[e88]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/cell-profile-1659/bed/design.md
[e89]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/cell-profile-1659/compare.py
[e90]: file:///E:/dev/MikeSurvival-experiment-transfer-20261214-1014/continuity-opt/limits-fused.csv
