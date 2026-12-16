using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace MikeSurvival.Model.Tests;

/// <summary>
/// Shared fixture solving one Stage B natural sub-basin on Seed 1337 around (0, 0)
/// through the real Vulkan GPU <see cref="IStageBSubBasinCompute"/> watershed
/// pipeline (zero CPU erosion solving).
/// </summary>
public sealed class StageBSeed1337Fixture : IDisposable
{
    public const int Seed = 1337;

    public TerrainField Field { get; }
    public StageBSubBasinOutput OriginBasin { get; }
    public double SolveElapsedMs { get; }

    public StageBSeed1337Fixture()
    {
        Field = TestTerrainCache.CreateWithCachedStageB(Seed);
        var sw = Stopwatch.StartNew();
        OriginBasin = Field.LocalFluvialErosion.StageBCoverage.GetOrSolveBasinAt(Meter.Zero, Meter.Zero);
        sw.Stop();
        SolveElapsedMs = sw.Elapsed.TotalMilliseconds;
    }

    public void Dispose() => Field.Dispose();
}

/// <summary>
/// Focused coupled integration &amp; functional tests verifying the centered 3x3 WorldGrid (L0..L9),
/// continuous 2 m natural sub-basin Stage B engine, L6/L8 coverage orchestration, observer independence,
/// and coupling into the unified 2 m watershed hydrology solver.
/// </summary>
// xUnit solves a full GPU sub-basin before any selected test in this class,
// including the grid and missing-backend checks that never use the fixture.
public sealed class RevampIntegrationTests : IClassFixture<StageBSeed1337Fixture>
{
    private readonly StageBSeed1337Fixture _fixture;
    private readonly ITestOutputHelper _output;

    public RevampIntegrationTests(StageBSeed1337Fixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
    }

    // -------------------------------------------------------------------------
    // 1. Pure Math Closure: Centered 3x3 WorldGrid Hierarchy (L0..L9)
    // -------------------------------------------------------------------------
    [Fact]
    [Trait("Category", "LongRunning")]
    public void WorldGrid_Centered3x3Hierarchy_ClosesAcrossAllLevels()
    {
        long pow3 = 1;
        for (int k = 0; k < WorldGrid.LevelCount; k++)
        {
            var level = (WorldGridLevel)k;
            double expectedSide = 2.0 * pow3;
            double expectedHalf = pow3;
            double expectedArea = expectedSide * expectedSide;

            Assert.Equal(expectedSide, WorldGrid.SideMeters(level).Meters().ToDisplayDouble(), precision: 9);
            Assert.Equal(expectedHalf, WorldGrid.HalfSideMeters(level).Meters().ToDisplayDouble(), precision: 9);
            Assert.Equal(expectedArea, WorldGrid.AreaM2Of(level).SquareMeters().ToDisplayDouble(), precision: 6);

            // Centered half-open [min, max) closure across negative, zero, and positive coordinates
            for (int c = -5; c <= 5; c++)
            {
                Meter minM = WorldGrid.CoordMinMeters(level, c);
                Meter centerM = WorldGrid.CoordCenterMeters(level, c);
                Meter maxM = WorldGrid.CoordMaxMeters(level, c);

                Assert.Equal(c * expectedSide - expectedHalf, minM.Meters().ToDisplayDouble(), precision: 9);
                Assert.Equal(c * expectedSide, centerM.Meters().ToDisplayDouble(), precision: 9);
                Assert.Equal(c * expectedSide + expectedHalf, maxM.Meters().ToDisplayDouble(), precision: 9);

                Assert.Equal(c, WorldGrid.WorldToCoord(level, minM));
                Assert.Equal(c, WorldGrid.WorldToCoord(level, centerM));
                Assert.Equal(c, WorldGrid.WorldToCoord(level, maxM - Meter.Create(1e-4)));
                Assert.Equal(c + 1, WorldGrid.WorldToCoord(level, maxM));
                Assert.Equal(c - 1, WorldGrid.WorldToCoord(level, minM - Meter.Create(1e-4)));

                Assert.Equal((long)c, WorldGrid.WorldToCoordLong(level, minM));
                Assert.Equal((long)c, WorldGrid.WorldToCoordLong(level, centerM));
                Assert.Equal((long)c + 1L, WorldGrid.WorldToCoordLong(level, maxM));
            }

            // Exact 3x3 parent-child union closure for every parent in [-4..+4]
            if (k >= 1)
            {
                var childLevel = (WorldGridLevel)(k - 1);
                for (int p = -4; p <= 4; p++)
                {
                    int firstChild = WorldGrid.FirstChildCoord(p);
                    Assert.Equal(3 * p - 1, firstChild);
                    Assert.Equal(WorldGrid.CoordMinMeters(level, p), WorldGrid.CoordMinMeters(childLevel, firstChild));
                    Assert.Equal(WorldGrid.CoordMaxMeters(level, p), WorldGrid.CoordMaxMeters(childLevel, firstChild + 2));

                    for (int off = 0; off < 3; off++)
                    {
                        int ch = firstChild + off;
                        Assert.Equal(p, WorldGrid.ParentCoord(ch));
                        Assert.Equal((long)p, WorldGrid.ParentCoord((long)ch));
                        Assert.Equal(off, WorldGrid.LocalChildIndex(ch, 1));
                    }
                }
            }

            pow3 *= 3;
        }

        // Multi-level ancestor/descendant closure across negative & positive coordinates (e.g., L3->L5, L3->L6, L3->L7, L3->L8, L0->L3)
        int[] jumps = { 1, 2, 3, 4, 5 };
        foreach (int levelsUp in jumps)
        {
            int span = (int)Math.Pow(3, levelsUp);
            for (int p = -3; p <= 3; p++)
            {
                int first = WorldGrid.FirstDescendantCoord(p, levelsUp);
                Assert.Equal((long)first, WorldGrid.FirstDescendantCoord((long)p, levelsUp));
                Assert.Equal(p, WorldGrid.ParentCoord(first, levelsUp));
                Assert.Equal(p, WorldGrid.ParentCoord(first + span - 1, levelsUp));
                Assert.Equal(p - 1, WorldGrid.ParentCoord(first - 1, levelsUp));
                Assert.Equal(p + 1, WorldGrid.ParentCoord(first + span, levelsUp));
                Assert.Equal(0, WorldGrid.LocalChildIndex(first, levelsUp));
                Assert.Equal(span - 1, WorldGrid.LocalChildIndex(first + span - 1, levelsUp));
            }
        }
    }

    // -------------------------------------------------------------------------
    // 2. Real Continuous Stage B Sub-Basin: Zero Tile Seams & Runoff Closure
    // -------------------------------------------------------------------------
    [Fact]
    [Trait("Category", "LongRunning")]
    public void StageB_ContinuousNaturalSubBasin_EliminatesTileSeamsAndConservesBankfullRunoff()
    {
        TerrainField field = _fixture.Field;
        StageBSubBasinOutput basin = _fixture.OriginBasin;
        UnifiedSubBasinDescriptor desc = basin.Basin;

        var interiorL3 = new HashSet<(long L3x, long L3z)>(desc.InteriorL3Cells);
        Assert.True(interiorL3.Count >= 50, $"Expected multi-cell natural sub-basin, got {interiorL3.Count} L3 cells.");

        // 1. Strict C0 zero-seam elevation continuity across internal L3 (54 m) boundaries (both X and Z lines).
        //    Check both tight 0.2 mm bracket (zero step even on steep alpine granite cliffs) and slope-corrected
        //    kink residual across +/-2 mm so smooth steep faces never false-positive as seams.
        double maxInternalTightStepM = 0.0;
        double maxInternalSeamResidualM = 0.0;
        int checkedSeamProbes = 0;
        foreach ((long l3x, long l3z) in desc.InteriorL3Cells)
        {
            if (interiorL3.Contains((l3x + 1, l3z)))
            {
                double seamX = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, l3x).Meters().ToDisplayDouble();
                double z0 = WorldGrid.CoordMinMeters(WorldGridLevel.L3, l3z).Meters().ToDisplayDouble();
                for (double oz = 6.0; oz <= 48.0; oz += 14.0)
                {
                    Meter zp = Meter.Create(z0 + oz);
                    double yTightL = field.ElevationAt(Meter.Create(seamX - 0.0001), zp).Meters().ToDisplayDouble();
                    double yTightR = field.ElevationAt(Meter.Create(seamX + 0.0001), zp).Meters().ToDisplayDouble();
                    maxInternalTightStepM = Math.Max(maxInternalTightStepM, Math.Abs(yTightL - yTightR));

                    double yL = field.ElevationAt(Meter.Create(seamX - 0.002), zp).Meters().ToDisplayDouble();
                    double yC = field.ElevationAt(Meter.Create(seamX), zp).Meters().ToDisplayDouble();
                    double yR = field.ElevationAt(Meter.Create(seamX + 0.002), zp).Meters().ToDisplayDouble();
                    maxInternalSeamResidualM = Math.Max(maxInternalSeamResidualM, Math.Abs((yR - yC) - (yC - yL)));
                    checkedSeamProbes++;
                }
            }
            if (interiorL3.Contains((l3x, l3z + 1)))
            {
                double seamZ = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, l3z).Meters().ToDisplayDouble();
                double x0 = WorldGrid.CoordMinMeters(WorldGridLevel.L3, l3x).Meters().ToDisplayDouble();
                for (double ox = 6.0; ox <= 48.0; ox += 14.0)
                {
                    Meter xp = Meter.Create(x0 + ox);
                    double yTightU = field.ElevationAt(xp, Meter.Create(seamZ - 0.0001)).Meters().ToDisplayDouble();
                    double yTightD = field.ElevationAt(xp, Meter.Create(seamZ + 0.0001)).Meters().ToDisplayDouble();
                    maxInternalTightStepM = Math.Max(maxInternalTightStepM, Math.Abs(yTightU - yTightD));

                    double yU = field.ElevationAt(xp, Meter.Create(seamZ - 0.002)).Meters().ToDisplayDouble();
                    double yC = field.ElevationAt(xp, Meter.Create(seamZ)).Meters().ToDisplayDouble();
                    double yD = field.ElevationAt(xp, Meter.Create(seamZ + 0.002)).Meters().ToDisplayDouble();
                    maxInternalSeamResidualM = Math.Max(maxInternalSeamResidualM, Math.Abs((yD - yC) - (yC - yU)));
                    checkedSeamProbes++;
                }
            }
        }

        // 2. Real fluvial channel carving + upland granite/hillside variation outside trunk creeks
        double maxBedCarveM = 0.0;
        double minUplandRegM = double.PositiveInfinity;
        double maxUplandRegM = 0.0;
        int uplandCells = 0;
        int totalCells = basin.GridWidth * basin.GridHeight;
        for (int i = 0; i < totalCells; i++)
        {
            if (!basin.InBasinMask[i])
                continue;
            double carve = basin.BedCarveMeters[i].Meters().ToDisplayDouble();
            if (carve > maxBedCarveM) maxBedCarveM = carve;

            if (carve < 0.05)
            {
                double reg = basin.RegolithDepthMeters[i].Meters().ToDisplayDouble();
                if (reg < minUplandRegM) minUplandRegM = reg;
                if (reg > maxUplandRegM) maxUplandRegM = reg;
                uplandCells++;
            }
        }

        // 3. Conserved bankfull runoff at pour point vs canonical descriptor TotalBankfullRunoffM3PerSec
        double solvedPourQ = basin.PourPointBankfullOutflow.CubicMetersPerSec().ToDisplayDouble();
        double canonicalQ = desc.TotalBankfullRunoffM3PerSec.CubicMetersPerSec().ToDisplayDouble();
        double relRunoffDiff = Math.Abs(solvedPourQ - canonicalQ) / Math.Max(1e-9, canonicalQ);

        _output.WriteLine(
            $"Seed {StageBSeed1337Fixture.Seed} Stage B ({basin.GridWidth}x{basin.GridHeight}, solve={_fixture.SolveElapsedMs:F0} ms): " +
            $"seamProbes={checkedSeamProbes} max0.2mmStep={maxInternalTightStepM:F5} m maxSeamResidual={maxInternalSeamResidualM:F5} m | " +
            $"maxCarve={maxBedCarveM:F3} m, " +
            $"uplandReg=[{minUplandRegM:F3}..{maxUplandRegM:F3}] m (n={uplandCells}) | " +
            $"pourQ={solvedPourQ:F4} vs canonicalQ={canonicalQ:F4} m^3/s (relDiff={relRunoffDiff:P2})");

        Assert.True(checkedSeamProbes >= 400, $"Expected >= 400 internal L3 seam probes, got {checkedSeamProbes}.");
        Assert.True(maxInternalTightStepM < 0.002,
            $"Expected < 0.002 m over 0.2 mm across internal L3 borders, got {maxInternalTightStepM:F5} m.");
        Assert.True(maxInternalSeamResidualM < 0.005,
            $"Expected < 0.005 m seam kink residual across internal L3 borders, got {maxInternalSeamResidualM:F5} m.");
        Assert.True(maxBedCarveM > 0.20, $"Expected meaningful carved channel depth > 0.20 m, got {maxBedCarveM:F3} m.");
        Assert.True(uplandCells >= 1000 && (maxUplandRegM - minUplandRegM) > 0.15,
            $"Expected meaningful upland regolith variation outside trunk creeks, got [{minUplandRegM:F3}..{maxUplandRegM:F3}] m.");
        Assert.True(canonicalQ > 0.0 && solvedPourQ > 0.0,
            $"Expected positive bankfull outflows: solved={solvedPourQ:F4}, canonical={canonicalQ:F4}.");
        Assert.True(relRunoffDiff < 0.15,
            $"Expected Stage B PourPointBankfullOutflow ({solvedPourQ:F4} m^3/s) close to canonical TotalBankfullRunoff ({canonicalQ:F4} m^3/s), relDiff={relRunoffDiff:P2}.");
    }

    // -------------------------------------------------------------------------
    // 3. Bit-Exact Observer & Discovery-Order Independence for Real Stage B
    // -------------------------------------------------------------------------
    [Fact]
    [Trait("Category", "LongRunning")]
    public void StageB_SubBasinSolve_IsBitExactObserverIndependent()
    {
        TerrainField fieldA = _fixture.Field;
        StageBSubBasinOutput basinA = _fixture.OriginBasin;

        // Fresh independent TerrainField queried first at the farthest interior L3 cell of the same sub-basin
        // (uncached real Vulkan GPU Stage B compute to verify bit-exact observer independence)
        using var fieldB = new TerrainField(StageBSeed1337Fixture.Seed);
        fieldB.AttachStageBCompute(TestTerrainCache.CreateUncachedGpuStageBCompute());
        var cells = basinA.Basin.InteriorL3Cells
            .Where(p => StageBCoverageManager.OwnsPublicPage(basinA.Basin,p.Ix,p.Iz))
            .OrderBy(p => p.Ix*p.Ix + p.Iz*p.Iz).ToArray();
        (long farX, long farZ) = cells[cells.Length - 1];
        StageBSubBasinOutput basinB = fieldB.LocalFluvialErosion.StageBCoverage.GetOrSolveBasinAt(
            WorldGrid.CoordCenterMeters(WorldGridLevel.L3, farX),
            WorldGrid.CoordCenterMeters(WorldGridLevel.L3, farZ));

        Assert.Equal(basinA.Basin.Id, basinB.Basin.Id);
        Assert.Equal(basinA.PourPointBankfullOutflow, basinB.PourPointBankfullOutflow);

        double maxElevDiff = 0.0;
        double maxRegDiff = 0.0;
        double maxCarveDiff = 0.0;
        double maxQDiff = 0.0;

        int stride = Math.Max(1, cells.Length / 60);
        for (int i = cells.Length - 1; i >= 0; i -= stride)
        {
            (long l3x, long l3z) = cells[i];
            Meter wx = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, l3x);
            Meter wz = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, l3z);

            LocalFluvialSample sA = fieldA.LocalFluvialErosion.SampleAt(wx, wz);
            LocalFluvialSample sB = fieldB.LocalFluvialErosion.SampleAt(wx, wz);

            maxElevDiff = Math.Max(maxElevDiff, Math.Abs((sA.SurfaceElevMeters - sB.SurfaceElevMeters).Meters().ToDisplayDouble()));
            maxRegDiff = Math.Max(maxRegDiff, Math.Abs((sA.RegolithThicknessMeters - sB.RegolithThicknessMeters).Meters().ToDisplayDouble()));
            maxCarveDiff = Math.Max(maxCarveDiff, Math.Abs((sA.BedCarveMeters - sB.BedCarveMeters).Meters().ToDisplayDouble()));
            var pageA = fieldA.LocalFluvialErosion.StageBCoverage.GetOrSolveL3Container(l3x,l3z);
            var pageB = fieldB.LocalFluvialErosion.StageBCoverage.GetOrSolveL3Container(l3x,l3z);
            for (int j=0; j<StageBL3Container.CellCount; ++j)
                maxQDiff = Math.Max(maxQDiff, Math.Abs((pageA.BankfullDischargeM3PerSec[j] - pageB.BankfullDischargeM3PerSec[j]).CubicMetersPerSec().ToDisplayDouble()));
        }

        _output.WriteLine(
            $"Observer-independence diff across {cells.Length} L3 cells: " +
            $"elev={maxElevDiff:E3} m, reg={maxRegDiff:E3} m, carve={maxCarveDiff:E3} m, Q={maxQDiff:E3} m^3/s");

        Assert.Equal(0.0, maxElevDiff);
        Assert.Equal(0.0, maxRegDiff);
        Assert.Equal(0.0, maxCarveDiff);
        Assert.Equal(0.0, maxQDiff);
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void StageBCoverage_WithoutGpuBackend_ThrowsInvalidOperationException()
    {
        using var unattachedField = new TerrainField(20260412);
        Assert.Equal("Unattached", unattachedField.LocalFluvialErosion.StageBCoverage.ActiveBackendName);
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => unattachedField.LocalFluvialErosion.StageBCoverage.GetOrSolveBasinAt(Meter.Zero, Meter.Zero));
        Assert.Contains("GPU", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    // -------------------------------------------------------------------------
    // 4. Functional Orchestration: Two-Tier L9 Stage A + L7 Stage B (FIFO + independent outlets)
    // -------------------------------------------------------------------------
    [Fact]
    [Trait("Category", "LongRunning")]
    public void StageBCoverage_GuaranteesL7AndHandlesFifoQueueAcrossOutlets()
    {
        using var field = new TerrainField(20260412);
        field.AttachStageBCompute(TestTerrainCache.GetSharedGpuStageB());

        StageBCoverageManager stageB = field.LocalFluvialErosion.StageBCoverage;
        Assert.NotNull(stageB);
        Assert.True(stageB.HasGpuCompute);

        var committedBasins = new ConcurrentQueue<UnifiedSubBasinDescriptor>();
        stageB.SubBasinCommitted += committedBasins.Enqueue;

        // 1. Ensure Stage A L9 coverage around (0, 0)
        field.EnsureStageAL9CoverageAround(Meter.Zero, Meter.Zero);
        Assert.True(field.VoronoiTerrain!.CachedFrozenL3NodeCount >= 9);

        // 2. The first solve covers only the requested page's complete catchment.
        StageBCoverageStatus statusAfterActive = field.EnsureStageBActiveSubBasinAround(Meter.Zero, Meter.Zero);
        Assert.True(statusAfterActive.TotalL7Count >= 1);
        var survey = stageB.GetCanonicalSurvey(0,0);
        Assert.Equal(survey.TargetSubBasin.Id,Assert.Single(committedBasins).Id);
        Assert.Equal(committedBasins.Count, stageB.CachedSubBasinCount);

        // 3. Step lazy L7 expansion monotonically (2 sub-basins per call) to full L7 steady state with zero LRU thrash
        int prevSolvedL7 = statusAfterActive.SolvedL7Count;
        int targetCap = statusAfterActive.TotalL7Count;
        int stepsTaken = 0;

        while (prevSolvedL7 < targetCap && stepsTaken < 100)
        {
            StageBCoverageStatus st = field.StepLazyStageBL7(Meter.Zero, Meter.Zero, maxSubBasinsPerCall: 2);
            stepsTaken++;

            Assert.InRange(st.SolvedThisCall, 1, 2);
            Assert.Equal(prevSolvedL7 + st.SolvedThisCall, st.SolvedL7Count);
            Assert.Equal(st.SolvedL7Count,stageB.CachedSubBasinCount);
            prevSolvedL7 = st.SolvedL7Count;
        }

        Assert.Equal(targetCap, prevSolvedL7);

        // Each physical outlet commits exactly once, with full collar support.
        Assert.Equal(survey.SubBasins.Select(b => b.Id).OrderBy(id => id),
            committedBasins.Select(b => b.Id).OrderBy(id => id));
        Assert.Equal(81*81, stageB.CachedL3ContainerCount);
        foreach (var basin in committedBasins)
        {
            Assert.Single(basin.OutflowCells);
            Assert.True(survey.TryGetSubBasin(basin.Id,out var expected));
            Assert.Equal(expected!.InteriorL3Cells,basin.InteriorL3Cells);
        }

        // Additional call at steady state solves 0 basins (no LRU thrash / re-solving!)
        int solvesBeforeSteady = committedBasins.Count;
        StageBCoverageStatus steady = field.StepLazyStageBL7(Meter.Zero, Meter.Zero, maxSubBasinsPerCall: 2);
        Assert.Equal(0, steady.SolvedThisCall);
        Assert.Equal(solvesBeforeSteady, committedBasins.Count);
        Assert.Equal(stageB.CachedSubBasinCount, committedBasins.Count);
        Assert.True(stageB.IsL7ExpansionAtSteadyState);

        // 4. Verify strict FIFO queue + automatic flush-batching (>= 4 queued steps) and full sync L7 coverage at new position
        for (int step = 1; step <= 5; step++)
            field.EnqueueStageBL7CoverageAround(Meter.Create(step * 400.0), Meter.Zero);

        int progressCalls = 0;
        StageBCoverageStatus movedStatus = field.EnsureStageBL7CoverageAround(
            Meter.Create(2000.0), Meter.Zero,
            progressCallback: (_, _) => progressCalls++);
        Assert.Equal(0, stageB.PendingQueueCount);
        Assert.Equal(movedStatus.TotalL7Count,movedStatus.SolvedL7Count);
        Assert.True(stageB.IsL7ExpansionAtSteadyState);
        Assert.True(progressCalls >= 1);

        _output.WriteLine(
            $"Two-tier L9/L7 coverage: L7={steady.SolvedL7Count}/{steady.TotalL7Count} (cap={stageB.MaxCachedSubBasins}), " +
            $"in {stepsTaken} steps with {committedBasins.Count} commits.");
    }

    // -------------------------------------------------------------------------
    // 4b. Full Stages 1-4 Spin-Up Pipeline & Uniform L3 Container Retention
    // -------------------------------------------------------------------------
    [Fact]
    [Trait("Category", "LongRunning")]
    public void FullL7SpinUp_CompletesAllFourStagesAndRetainsUniformL3ContainersOnly()
    {
        // Part A: Verify StageBCoverageManager holds ZERO StageBSubBasinOutput fields (uniform L3 containers only!)
        FieldInfo[] managerFields = typeof(StageBCoverageManager).GetFields(
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        foreach (FieldInfo fi in managerFields)
        {
            Assert.DoesNotContain(nameof(StageBSubBasinOutput), fi.FieldType.FullName ?? string.Empty);
        }

        // Part B: Verify Stages 1 (Stage A L9) + 2 (Stage B -> uniform StageBL3Container) + 4 (300-yr Ecohydrology
        // via SubBasinCommitted hook) complete automatically together with zero recursion!
        using var field = new TerrainField(20260412)
        {
            SpinUpEcohydrologyOnStageBCommit = true,
        };
        field.AttachStageBCompute(TestTerrainCache.GetSharedGpuStageB());

        StageBCoverageManager stageB = field.LocalFluvialErosion.StageBCoverage;
        var committed = new List<UnifiedSubBasinDescriptor>();
        stageB.SubBasinCommitted += b => { lock (committed) committed.Add(b); };

        field.EnsureStageAL9CoverageAround(Meter.Zero, Meter.Zero);
        Assert.True(field.VoronoiTerrain!.CachedFrozenL3NodeCount >= 9, "Stage 1 (L9 Stage A) must cache frozen L3 nodes across the L9 footprint.");

        field.EnsureStageBActiveSubBasinAround(Meter.Zero, Meter.Zero);
        Assert.NotEmpty(committed);
        Assert.True(stageB.CachedL3ContainerCount > 0, "Stage 2 (Stage B) must unpack into uniform StageBL3Containers.");

        int verifiedL3Cells = 0;
        int matchedCanopyCells = 0;
        foreach (UnifiedSubBasinDescriptor basin in committed)
        {
            foreach ((long ix, long iz) in basin.InteriorL3Cells)
            {
                if (!StageBCoverageManager.OwnsPublicPage(basin,ix,iz))
                {
                    Assert.False(stageB.TryGetL3Container(ix,iz,out _));
                    continue;
                }
                Assert.True(stageB.TryGetL3Container(ix, iz, out StageBL3Container? container) && container is not null,
                    $"Expected uniform StageBL3Container at L3 ({ix},{iz}).");
                Assert.True(field.HasEcohydrologyCell((int)ix, (int)iz),
                    $"Stage 4 (300-yr Ecohydrology) must be spun up on committed L3 ({ix},{iz}).");
                verifiedL3Cells++;

                if (field.Ecohydrology.TryGetCellSummary((int)ix, (int)iz, out EcoCompactedCellSummary liveSummary))
                {
                    EcoCompactedCellSummary farSummary = field.SampleFarCanopySummary((int)ix, (int)iz);
                    Assert.Equal(liveSummary.ConiferLai, farSummary.ConiferLai);
                    Assert.Equal(liveSummary.AspenLai, farSummary.AspenLai);
                    matchedCanopyCells++;
                }
            }
        }

        Assert.True(verifiedL3Cells >= 50, $"Expected >= 50 L3 cells spun up across Stages 2+4, got {verifiedL3Cells}.");
        Assert.Equal(verifiedL3Cells, matchedCanopyCells);

        // Part C: Verify carved Stage B static 2 m grid builds cleanly from committed uniform L3 containers
        TerrainField realField = _fixture.Field;
        StageBSubBasinOutput realBasin = _fixture.OriginBasin;
        UnifiedBasinStaticGrid staticGrid = UnifiedWatershedPartition.BuildStatic2mBasinGrid(realField, realBasin.Basin);
        Assert.Equal(realBasin.Basin.GridWidth * realBasin.Basin.GridHeight, staticGrid.Cells.Length);
        Assert.True(realField.LocalFluvialErosion.StageBCoverage.CachedL3ContainerCount >= realBasin.Basin.InteriorL3Cells.Count(p => StageBCoverageManager.OwnsPublicPage(realBasin.Basin,p.Ix,p.Iz)));

        _output.WriteLine(
            $"Stages 1-4 verified: StageA frozenL3Nodes={field.VoronoiTerrain.CachedFrozenL3NodeCount}, " +
            $"StageB+Eco committedBasins={committed.Count} ({verifiedL3Cells} uniform L3 containers, 0 StageBSubBasinOutput fields), " +
            $"Static2m cells={staticGrid.Cells.Length}");
    }

    // -------------------------------------------------------------------------
    // 5. Coupled Integration: Solved Stage B -> BuildStatic2mBasinGrid
    // -------------------------------------------------------------------------
    [Fact]
    [Trait("Category", "LongRunning")]
    public void CoupledStageBToStatic2mGrid_PreservesCarvedElevationsRegolithAndIncision()
    {
        TerrainField field = _fixture.Field;
        StageBSubBasinOutput stageB = _fixture.OriginBasin;
        UnifiedSubBasinDescriptor desc = stageB.Basin;

        // Build 2 m static grid from TerrainField (must pick up already-solved Stage B elevation & regolith!)
        UnifiedBasinStaticGrid staticGrid = UnifiedWatershedPartition.BuildStatic2mBasinGrid(field, desc);
        Assert.Equal(desc.GridWidth * desc.GridHeight, staticGrid.Cells.Length);

        var expectedBlocks = desc.InteriorL3Cells.SelectMany(p => stageB.Rocks.At(p.Item1, p.Item2))
            .Select(r => r.Block.Id).OrderBy(id => id);
        Assert.NotEmpty(staticGrid.SurfaceBlocks);
        Assert.Equal(expectedBlocks, staticGrid.SurfaceBlocks.Select(b => b.Id).OrderBy(id => id));

        // Verify carved Stage B elevation & regolith flowed faithfully into the 2 m static grid
        double datumM = stageB.ValleyDatumAslMeters.Meters().ToDisplayDouble();
        double maxElevMatchErr = 0.0;
        double maxRegMatchErr = 0.0;
        int deepestCutX = -1, deepestCutZ = -1;
        double deepestCutCarve = 0.0;

        int w = desc.GridWidth;
        int h = desc.GridHeight;
        for (int gz = 0; gz < h; gz++)
        {
            int row = gz * w;
            for (int gx = 0; gx < w; gx++)
            {
                int idx = row + gx;
                if (!stageB.InBasinMask[idx])
                    continue;

                UnifiedCell2mStatic c = staticGrid.Cells[idx];
                Assert.True(c.InBasin);

                double expectedAsl = stageB.SurfaceElevLocalMeters[idx].Meters().ToDisplayDouble() + datumM;
                double actualAsl = c.ElevAslMeters.Meters().ToDisplayDouble();
                double expectedReg = stageB.RegolithDepthMeters[idx].Meters().ToDisplayDouble();
                double actualReg = c.RegolithDepthMeters.Meters().ToDisplayDouble();

                maxElevMatchErr = Math.Max(maxElevMatchErr, Math.Abs(actualAsl - expectedAsl));
                maxRegMatchErr = Math.Max(maxRegMatchErr, Math.Abs(actualReg - expectedReg));

                double carve = stageB.BedCarveMeters[idx].Meters().ToDisplayDouble();
                if (carve > deepestCutCarve
                    && gx >= 24 && gx < w - 24
                    && gz >= 24 && gz < h - 24)
                {
                    deepestCutCarve = carve;
                    deepestCutX = gx;
                    deepestCutZ = gz;
                }
            }
        }

        Assert.True(maxElevMatchErr < 1e-6, $"Stage B -> Static2m elevation mismatch {maxElevMatchErr:E3} m.");
        Assert.True(maxRegMatchErr < 1e-6, $"Stage B -> Static2m regolith mismatch {maxRegMatchErr:E3} m.");
        Assert.True(deepestCutX >= 0 && deepestCutCarve > 0.15,
            $"Expected an interior carved Stage B incision cell (>0.15 m carve), got max={deepestCutCarve:F3} m.");

        // Confirm the carved incision cell differs materially from uncarved raw Voronoi elevation
        Meter incisionWx = desc.OriginXMeters + desc.CellSizeMeters * (Fraction.Of(deepestCutX) + Fraction.Of(0.5));
        Meter incisionWz = desc.OriginZMeters + desc.CellSizeMeters * (Fraction.Of(deepestCutZ) + Fraction.Of(0.5));
        double rawVoronoiAsl = field.VoronoiTerrain.SampleElevationAslMeters(incisionWx, incisionWz).Meters().ToDisplayDouble();
        double carvedStaticAsl = staticGrid.Cells[deepestCutZ * w + deepestCutX].ElevAslMeters.Meters().ToDisplayDouble();
        double diffVsRawVoronoi = Math.Abs(rawVoronoiAsl - carvedStaticAsl);
        Assert.True(diffVsRawVoronoi > 0.10,
            $"Expected Stage B carved bed ({carvedStaticAsl:F2} m) to differ from uncarved Voronoi ({rawVoronoiAsl:F2} m).");

        _output.WriteLine(
            $"Coupled Stage B -> Static2m verified: elevErr={maxElevMatchErr:E2} m, regErr={maxRegMatchErr:E2} m, " +
            $"deepestCutCarve={deepestCutCarve:F2} m, diffVsRawVoronoi={diffVsRawVoronoi:F2} m");
    }

    // -------------------------------------------------------------------------
    // 6. Cross-L7 Boundary Stage B L3 Immutability & Cancel-Generation Recovery
    // -------------------------------------------------------------------------
    [Fact]
    [Trait("Category", "LongRunning")]
    public void StageBCoverage_CrossL7Boundary_NeverOverwritesCommittedL3Containers()
    {
        using var field = new TerrainField(20260412);
        field.AttachStageBCompute(TestTerrainCache.GetSharedGpuStageB());

        StageBCoverageManager stageB = field.LocalFluvialErosion.StageBCoverage;
        Meter halfL7 = WorldGrid.HalfSideMeters(WorldGridLevel.L7); // 2,187 m (exact L7 sector 0 <-> 1 boundary)

        // 1. Solve L7 sector (0, 0) near its eastern border and snapshot all committed L3 container references.
        Meter westOfBorder = halfL7 - Meter.Create(120.0);
        field.EnsureStageBActiveSubBasinAround(westOfBorder, Meter.Zero);

        long borderL3X = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, westOfBorder);
        var committedBefore = new Dictionary<(long L3x, long L3z), (StageBL3Container Container, Meter CenterElev)>();
        for (long lz = -40; lz <= 40; lz++)
        {
            for (long lx = borderL3X - 20; lx <= borderL3X + 20; lx++)
            {
                if (stageB.TryGetL3Container(lx, lz, out StageBL3Container? cont) && cont is not null)
                {
                    int centerIdx = (StageBL3Container.SideL0 / 2) * StageBL3Container.SideL0 + (StageBL3Container.SideL0 / 2);
                    committedBefore[(lx, lz)] = (cont, cont.SurfaceElevLocalMeters[centerIdx]);
                }
            }
        }
        Assert.NotEmpty(committedBefore);

        // 2. Cross into L7 sector (1, 0) and solve overlapping boundary sub-basins under the adjacent L7 partition.
        Meter eastOfBorder = halfL7 + Meter.Create(120.0);
        field.EnsureStageBActiveSubBasinAround(eastOfBorder, Meter.Zero);
        field.EnsureStageBActiveSubBasinAround(halfL7 + Meter.Create(1500.0), Meter.Zero);

        // 3. Every previously committed L3 container must remain strictly immutable (identical reference & data).
        int centerCellIdx = (StageBL3Container.SideL0 / 2) * StageBL3Container.SideL0 + (StageBL3Container.SideL0 / 2);
        foreach (KeyValuePair<(long L3x, long L3z), (StageBL3Container Container, Meter CenterElev)> kv in committedBefore)
        {
            Assert.True(stageB.TryGetL3Container(kv.Key.L3x, kv.Key.L3z, out StageBL3Container? after) && after is not null,
                $"Committed L3 container ({kv.Key.L3x}, {kv.Key.L3z}) disappeared after crossing L7 boundary.");
            Assert.Same(kv.Value.Container, after);
            Assert.Equal(kv.Value.CenterElev, after.SurfaceElevLocalMeters[centerCellIdx]);
        }

        _output.WriteLine(
            $"Cross-L7 L3 immutability verified across {committedBefore.Count} boundary containers ({stageB.CachedSubBasinCount} resident basins).");
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void StageBCoverage_DrainAndCancelBackgroundQueue_AllowsFutureRequestsCleanly()
    {
        using var field = new TerrainField(20260412);
        field.AttachStageBCompute(TestTerrainCache.GetSharedGpuStageB());
        StageBCoverageManager stageB = field.LocalFluvialErosion.StageBCoverage;

        for (int i = 1; i <= 6; i++)
            field.EnqueueStageBL7CoverageAround(Meter.Create(i * 300.0), Meter.Zero);

        stageB.DrainAndCancelBackgroundQueue();

        // Future coverage requests after DrainAndCancelBackgroundQueue must never be permanently bricked.
        StageBCoverageStatus afterCancel = field.EnsureStageBActiveSubBasinAround(Meter.Zero, Meter.Zero);
        Assert.True(afterCancel.SolvedL7Count >= 1);
        Assert.True(stageB.TryGetL3Container(0,0,out _));
        Assert.True(stageB.CachedL3ContainerCount > 0);
        Assert.True(stageB.CachedSubBasinCount >= 1);
    }
}
