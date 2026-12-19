# Check a recorded reach before a basin bake

Use a small recorded section to test the proposed mechanism first. Freeze the failing input, record what the archive omits, and compare the same physical invariant against baseline and candidate GPU assemblies in separate build directories. Follow the skill's resource checks, with a single GPU owner and a bounded test process. From the repository root run

```powershell
dotnet test tests/MikeSurvival.Model.Tests --filter "FullyQualifiedName~StageBReceiverTests.RecordedCreek"
```

The inline fixture in [StageBReceiverTests.cs](../../../tests/MikeSurvival.Model.Tests/GeologyAndStageB/StageBReceiverTests.cs) covers four adjacent 2 m parents. It contains archived elevation, mean regolith, median grain diameter and sixteen ordered 0.5 m surface departures per parent, all in metres. No cache or Godot session is needed. The test subtracts a common datum and runs the production Vulkan incision and commit passes. The northward exits of three NE rays encounter higher ground. They must remain intact while the corner and eastern exits erode without undercutting their receiving beds. The committed sediment source must equal the density-adjusted integrated layer losses.

The prescribed NE axis, open exits, stationary neighbours, uniform cover within each parent, unit work weights and runoff equivalent to 10,000 m² isolate the crossing. These inputs cannot recover historical flow or fine layer partition from a terminal surface. Whole-basin evolution, downstream sediment export and appearance require separate checks. After the short test passes, compare isolated cold bakes at matching seed, epoch and settings. Keep both caches.

## Reproduce the frozen input

The source is a v38 startup archive, seed 20260412, day 121, minute 450, weather 0, basin 00000034FFFFFFD7. Its recorded SHA-256 is `20de0f43246076d57862e4ae2d6f537a88936cb9463a065aaa23e35fdf180ba6`. With the archived folder in `$archiveDir`, run

```powershell
$archive = Join-Path $archiveDir 'basin_20260412_d121_h0450_w0_00000034FFFFFFD7.bin'
python -B .agents/skills/godot-visual-iteration-loop/capture_creek.py $archive
```

The standard-library reader seeks only the selected records. Compare its stdout with the four tuples in the test. Nine significant digits preserve each binary32 value. For another failure, verify the archive version and field layout against the cache writer and channel packer, select the donor and receivers in flow order, and save a separate case. Keep the original inputs for the negative control.

## Observed snowbank cross-section

A separate v39 observation at the same epoch crosses the two ridges at Z 3380.25 m. This is a diagnostic snapshot for checking snow and water support. The incision test above does not impose this outcome. Heights use the valley datum, 2400 m below the absolute datum. Liquid is the conserved 0.5 m depth. Stage and velocity come from the matching water probe. Distance is the terrain post's `CUSTOM1.x` to the open-water footprint. SWE belongs to the containing 2 m parent.

| X m | Bed m | Stage m | Liquid mm | Vx m/s | Vz m/s | SWE mm | Distance m |
|---:|---:|---:|---:|---:|---:|---:|---:|
| -5341.25 | 447.947144 | 448.021790 | 74.661 | -0.000009 | -0.392558 | 105.839 | 0 |
| -5340.75 | 448.033813 | 448.034454 | 0.656 | 0.001509 | -0.003314 | 103.410 | 0.25 |
| -5340.25 | 447.806472 | 447.994049 | 187.580 | -0.000603 | -0.705408 | 103.410 | 0 |
| -5339.75 | 447.787144 | 447.995056 | 207.905 | -0.000004 | -0.755671 | 103.410 | 0 |
| -5339.25 | 448.046598 | 448.047180 | 0.581 | 0.000245 | -0.000812 | 103.410 | 0.25 |
| -5338.75 | 447.927490 | 448.042267 | 114.790 | 0.003724 | -0.458751 | 101.134 | 0 |

Both crests stand above adjacent centre stages and carry thin liquid films. Neither crest control reaches the [5 mm open-water threshold](../../../design/weather-design.md) anywhere on its reconstructed plane. The neighbouring control reaches it at the shared face. The 32° thickness rule therefore allows 156 mm of snow at both centres. A single 2 m SWE value shared by four controls cannot resolve snow survival on individual crests.
