# Hydrology handoff for Gemini • 2026-12-14

**User stopped work for quota. No test or GPU relaunch requested.** Third GPU worker stopped during first exchange. Preserve the dirty tree and scratch outputs. Do not roll back unrelated work, reset git, erase caches or assume current shader binaries match saved outputs. Read AGENTS.md and inspect git status and diffs before editing. Repo E:/dev/MikeSurvival.

## Production status

The soil adjustment touched design/live-watershed.md, src/MikeSurvival.GpuCompute/Shaders/watershed_2m_bedload.glsl (balanced binary reduction of 16 bounded bed displacements), and tests/MikeSurvival.Model.Tests/DivergingBedloadTests.cs. **New thin-stock case FAILS on both original and modified shaders.** It requires full parent exhaustion but only 8 of 16 lanes exhausted at 9.0542446e−5 m. Both builds and four existing cases passed. No successful regression proof yet. Verify genuine all-lane exhaustion and a pre/post difference before claiming the test works. V37 cache unchanged by the soil adjustment, so previously computed bad parent means may persist. No commits by this group. GL3 and local timestep work below is scratch only.

## Goal and evidence

Time-step-consistent coupled pressure, momentum, soil and sediment integrals on real terrain. Preserve nonnegative inventories, signed shared transfers, weather, groundwater and 1:1 clocks. Changing methods between rates confounds diagnosis. A prior screen used 33% differences, including separate deposition and erosion. Check hotspots too.

Scratch root E:/dev/MikeSurvival-experiment-transfer-20261214-1014.

- creek-hour/coupled/README.md and analysis/README.md — 304.8 m, 156 cells, steady and 2% inlet ripple every 5 s. One hour at 1 and 8 Hz. Coupled three-node Gauss–Legendre with independent FP64 DOP853 same-grid reference reduced terminal ripple bed L1 discrepancy from 54.1% to 0.0633%. Spatial ripple attenuation remains significant.
- real8/resize — 98.105904 km² storm checkpoint next4m05-m10.input, minute 10→11 on uniform 0.5 m cells. exactVRimLocal is 480-step comparator. replica-check.md confirms physical replay despite slot reorder. See nine-pair.md, guarded-accuracy.md, curve-accuracy.md.
- real8/resize/gl3/README.md, safe-physics.md, clock.md, simpler/README.md — full-area 16-sweep coupled GL3 and Radau attempts failed before first step commit. Stiff thin films, dry sills, donor stocks, shared pressure and stage positivity matter. Even 0.125 s guarded GL3 produced 1,820 negative candidate endpoints.

## Latest full minute and unfinished work

E:/dev/MikeSurvival-experiment-transfer-20261214-1014/real8/resize/gl3/repair

Read design.md, strict.md, repair.py, pre2.glsl, face.glsl, stress.py, strict.py. Only eligible face momentum uses GL3 with frozen midpoint-predicted head, aperture and transverse flow. Stiff, reversing, drying and unconverged contacts use backward drag. Shared donor scaling precedes directional Wong–Parker quadrature. Volume uses mean q separately from endpoint momentum. Exner, uptake and groundwater remain split. This is **not fully coupled GL3**.

first-physics.md and timing.md describe the 775-step first run. GL3 handled 83.5% of gross crossing volume. Tiny negative soil after substrate depletion motivated the balanced mean.

**second is latest complete strict run.** Prior q consistently projected onto supported contacts. See second/result.csv, second/minute.csv, second-audit.log, second/paired-spatial.csv, second/m11/report.bin and sites.bin. No negative endpoint fields or seam discrepancies. 233 × 0.125 s then 494 × 0.0625 s = 60 s. At 29.125 s parent (5358,1886) lane 15 rose from 0.517 to 0.862 m, triggering 16 Hz. Wall 131.38 s. Water residual +2.127 m³ on 13,453.86 m³ rain. Against old 8 Hz, L1 differences 1.07% depth, 7.67% stored q (different time levels), 30.24% signed bed, 26.34% scour and ~34.14% deposition. Worst depth gap 0.612 m. Both method and clock changed.

**third canceled, incomplete.** Intended same method with minimum 16 Hz plus source.glsl recording five real 21×21-parent initial patches. No valid source.bin, paired result, or independent basin reference. fp64/design.md only. Preserve incomplete folder. No automatic retries. Historical launcher syntax was python repair.py third, which refuses existing m11. Any future run requires fresh authorization and unique output handling, one GPU job at a time, ≥8,675 MiB free GPU and adequate E: disk. For available results only, python trace.py reads the five hotspot histories. strict-pair.py third needs completed third. Project regression command is dotnet test tests/MikeSurvival.Model.Tests --filter FullyQualifiedName~DivergingBedloadTests.

Open math problem: integrate shared pressure, both momentum components, continuity, wetting, nonlinear transport and changing stock inside the same time interval. Verify actual stage defects and endpoint positivity without clipping. Check timestep refinement against equal physical inputs and a converged independent local solution with a causal halo.
