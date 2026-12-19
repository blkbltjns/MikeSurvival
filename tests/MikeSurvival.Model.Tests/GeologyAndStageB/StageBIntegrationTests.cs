using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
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
        OriginBasin = Field.StageBCoverage.GetOrSolveBasinAt(Meter.Zero, Meter.Zero);
        sw.Stop();
        SolveElapsedMs = sw.Elapsed.TotalMilliseconds;
    }

    public void Dispose() => Field.Dispose();
}

/// <summary>
/// Focused coupled integration tests verifying continuous 2 m natural sub-basin Stage B carving,
/// L7/L9 coverage orchestration, observer independence, forest spin-up integration, and
/// coupling into the unified 2 m watershed static grid.
/// </summary>
[Collection("VulkanGpu")]
public sealed class StageBIntegrationTests : IClassFixture<StageBSeed1337Fixture>
{
    private readonly StageBSeed1337Fixture _fixture;
    private readonly ITestOutputHelper _output;

    public StageBIntegrationTests(StageBSeed1337Fixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
    }

    // -------------------------------------------------------------------------
    // 1. Real Continuous Stage B Sub-Basin: Zero Tile Seams & Runoff Closure
    // -------------------------------------------------------------------------
    [Fact]
    [Trait("Category", "LongRunning")]
    public void StageB_ContinuousNaturalSubBasin_EliminatesTileSeamsAndConservesBankfullRunoff()
    {
        TerrainField field = _fixture.Field;
        StageBSubBasinOutput basin = _fixture.OriginBasin;
        UnifiedSubBasinDescriptor desc = basin.Basin;

        var interiorL3 = new HashSet<(long L3x, long L3z)>(
            desc.InteriorL3Cells.Where(cell => StageBCoverageManager.OwnsPublicPage(desc, cell.Ix, cell.Iz)));
        Assert.True(interiorL3.Count >= 50, $"Expected multi-cell natural sub-basin, got {interiorL3.Count} L3 cells.");

        // 1. Strict C0 zero-seam elevation continuity across internal L3 (54 m) boundaries (both X and Z lines).
        double maxInternalTightStepMeters = 0.0;
        double maxInternalSeamResidualMeters = 0.0;
        int checkedSeamProbes = 0;
        foreach ((long l3x, long l3z) in interiorL3)
        {
            if (interiorL3.Contains((l3x + 1, l3z)))
            {
                double seamXMeters = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, l3x).Meters().ToDisplayDouble();
                double z0Meters = WorldGrid.CoordMinMeters(WorldGridLevel.L3, l3z).Meters().ToDisplayDouble();
                for (double oz = 6.0; oz <= 48.0; oz += 14.0)
                {
                    Meter zp = Meter.Create(z0Meters + oz);
                    double yTightL = field.ElevationAt(Meter.Create(seamXMeters - 0.0001), zp).Meters().ToDisplayDouble();
                    double yTightR = field.ElevationAt(Meter.Create(seamXMeters + 0.0001), zp).Meters().ToDisplayDouble();
                    maxInternalTightStepMeters = Math.Max(maxInternalTightStepMeters, Math.Abs(yTightL - yTightR));

                    double yL = field.ElevationAt(Meter.Create(seamXMeters - 0.002), zp).Meters().ToDisplayDouble();
                    double yC = field.ElevationAt(Meter.Create(seamXMeters), zp).Meters().ToDisplayDouble();
                    double yR = field.ElevationAt(Meter.Create(seamXMeters + 0.002), zp).Meters().ToDisplayDouble();
                    maxInternalSeamResidualMeters = Math.Max(maxInternalSeamResidualMeters, Math.Abs((yR - yC) - (yC - yL)));
                    checkedSeamProbes++;
                }
            }
            if (interiorL3.Contains((l3x, l3z + 1)))
            {
                double seamZMeters = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, l3z).Meters().ToDisplayDouble();
                double x0Meters = WorldGrid.CoordMinMeters(WorldGridLevel.L3, l3x).Meters().ToDisplayDouble();
                for (double ox = 6.0; ox <= 48.0; ox += 14.0)
                {
                    Meter xp = Meter.Create(x0Meters + ox);
                    double yTightU = field.ElevationAt(xp, Meter.Create(seamZMeters - 0.0001)).Meters().ToDisplayDouble();
                    double yTightD = field.ElevationAt(xp, Meter.Create(seamZMeters + 0.0001)).Meters().ToDisplayDouble();
                    maxInternalTightStepMeters = Math.Max(maxInternalTightStepMeters, Math.Abs(yTightU - yTightD));

                    double yU = field.ElevationAt(xp, Meter.Create(seamZMeters - 0.002)).Meters().ToDisplayDouble();
                    double yC = field.ElevationAt(xp, Meter.Create(seamZMeters)).Meters().ToDisplayDouble();
                    double yD = field.ElevationAt(xp, Meter.Create(seamZMeters + 0.002)).Meters().ToDisplayDouble();
                    maxInternalSeamResidualMeters = Math.Max(maxInternalSeamResidualMeters, Math.Abs((yD - yC) - (yC - yU)));
                    checkedSeamProbes++;
                }
            }
        }

        // 2. Real fluvial channel carving + upland granite/hillside variation outside trunk creeks.
        double maxBedCarveMeters = 0.0;
        double minUplandRegMeters = double.PositiveInfinity;
        double maxUplandRegMeters = 0.0;
        int uplandCells = 0;
        int totalCells = basin.GridWidth * basin.GridHeight;
        for (int i = 0; i < totalCells; i++)
        {
            if (!basin.InBasinMask[i])
                continue;
            double carveMeters = basin.BedCarveMeters[i].Meters().ToDisplayDouble();
            if (carveMeters > maxBedCarveMeters) maxBedCarveMeters = carveMeters;

            if (carveMeters < 0.05)
            {
                double regMeters = basin.RegolithDepthMeters[i].Meters().ToDisplayDouble();
                if (regMeters < minUplandRegMeters) minUplandRegMeters = regMeters;
                if (regMeters > maxUplandRegMeters) maxUplandRegMeters = regMeters;
                uplandCells++;
            }
        }

        // 3. GPU-measured outlet outflow conservation against canonical TotalBankfullRunoffM3PerSec.
        Assert.NotEmpty(basin.OutletResults);
        double gpuOutletSumM3PerSec = basin.OutletResults.Sum(o => o.FinalOutflowM3PerSec.CubicMetersPerSec().ToDisplayDouble());
        double solvedPourQM3PerSec = basin.PourPointBankfullOutflowM3PerSec.CubicMetersPerSec().ToDisplayDouble();
        double canonicalQM3PerSec = desc.TotalBankfullRunoffM3PerSec.CubicMetersPerSec().ToDisplayDouble();
        double gpuRelDiff = Math.Abs(gpuOutletSumM3PerSec - canonicalQM3PerSec) / Math.Max(1e-9, canonicalQM3PerSec);
        double pourRelDiff = Math.Abs(solvedPourQM3PerSec - canonicalQM3PerSec) / Math.Max(1e-9, canonicalQM3PerSec);

        _output.WriteLine(
            $"Seed {StageBSeed1337Fixture.Seed} Stage B ({basin.GridWidth}x{basin.GridHeight}, solve={_fixture.SolveElapsedMs:F0} ms): " +
            $"seamProbes={checkedSeamProbes} max0.2mmStep={maxInternalTightStepMeters:F5} m maxSeamResidual={maxInternalSeamResidualMeters:F5} m | " +
            $"maxCarve={maxBedCarveMeters:F3} m, " +
            $"uplandReg=[{minUplandRegMeters:F3}..{maxUplandRegMeters:F3}] m (n={uplandCells}) | " +
            $"gpuOutletQ={gpuOutletSumM3PerSec:F4} vs canonicalQ={canonicalQM3PerSec:F4} m^3/s (relDiff={gpuRelDiff:E2})");

        Assert.True(checkedSeamProbes >= 400, $"Expected >= 400 internal L3 seam probes, got {checkedSeamProbes}.");
        Assert.True(maxInternalTightStepMeters < 0.002,
            $"Expected < 0.002 m over 0.2 mm across internal L3 borders, got {maxInternalTightStepMeters:F5} m.");
        Assert.True(maxInternalSeamResidualMeters < 0.005,
            $"Expected < 0.005 m seam kink residual across internal L3 borders, got {maxInternalSeamResidualMeters:F5} m.");
        Assert.True(maxBedCarveMeters > 0.20, $"Expected meaningful carved channel depth > 0.20 m, got {maxBedCarveMeters:F3} m.");
        Assert.True(uplandCells >= 1000 && (maxUplandRegMeters - minUplandRegMeters) > 0.15,
            $"Expected meaningful upland regolith variation outside trunk creeks, got [{minUplandRegMeters:F3}..{maxUplandRegMeters:F3}] m.");
        Assert.True(canonicalQM3PerSec > 0.0 && gpuOutletSumM3PerSec > 0.0 && solvedPourQM3PerSec > 0.0,
            $"Expected positive bankfull outflows: gpuOutlets={gpuOutletSumM3PerSec:F4}, solved={solvedPourQM3PerSec:F4}, canonical={canonicalQM3PerSec:F4}.");
        Assert.True(gpuRelDiff <= 1e-5,
            $"Expected GPU OutletResults sum ({gpuOutletSumM3PerSec:F6} m^3/s) to conserve canonical TotalBankfullRunoff ({canonicalQM3PerSec:F6} m^3/s) within 1e-5, got {gpuRelDiff:E3}.");
        Assert.True(pourRelDiff <= 1e-5,
            $"Expected PourPointBankfullOutflowM3PerSec ({solvedPourQM3PerSec:F6} m^3/s) to match canonical runoff ({canonicalQM3PerSec:F6} m^3/s) within 1e-5, got {pourRelDiff:E3}.");
    }

    // -------------------------------------------------------------------------
    // 2. Bit-Exact Observer & Discovery-Order Independence for Real Stage B
    // -------------------------------------------------------------------------
    [Fact]
    [Trait("Category", "LongRunning")]
    public void StageB_SubBasinSolve_IsBitExactObserverIndependent()
    {
        TerrainField fieldA = _fixture.Field;
        StageBSubBasinOutput basinA = _fixture.OriginBasin;

        // Fresh independent TerrainField queried first at the farthest interior L3 cell of the same sub-basin
        // (uncached real Vulkan GPU Stage B compute to verify bit-exact observer independence).
        using var fieldB = new TerrainField(StageBSeed1337Fixture.Seed);
        fieldB.AttachStageBCompute(TestTerrainCache.GetSharedGpuStageB());
        var cells = basinA.Basin.InteriorL3Cells
            .Where(p => StageBCoverageManager.OwnsPublicPage(basinA.Basin, p.Ix, p.Iz))
            .OrderBy(p => p.Ix * p.Ix + p.Iz * p.Iz).ToArray();
        (long farX, long farZ) = cells[^1];
        StageBSubBasinOutput basinB = fieldB.StageBCoverage.GetOrSolveBasinAt(
            WorldGrid.CoordCenterMeters(WorldGridLevel.L3, farX),
            WorldGrid.CoordCenterMeters(WorldGridLevel.L3, farZ));

        Assert.Equal(basinA.Basin.Id, basinB.Basin.Id);
        Assert.Equal(basinA.PourPointBankfullOutflowM3PerSec, basinB.PourPointBankfullOutflowM3PerSec);

        double maxElevDiffMeters = 0.0;
        double maxRegDiffMeters = 0.0;
        double maxCarveDiffMeters = 0.0;
        double maxQDiffM3PerSec = 0.0;

        int stride = Math.Max(1, cells.Length / 60);
        for (int i = cells.Length - 1; i >= 0; i -= stride)
        {
            (long l3x, long l3z) = cells[i];
            Meter wx = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, l3x);
            Meter wz = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, l3z);

            LocalFluvialSample sA = fieldA.StageBCoverage.SampleAt(wx, wz, includeGeology: true);
            LocalFluvialSample sB = fieldB.StageBCoverage.SampleAt(wx, wz, includeGeology: true);

            maxElevDiffMeters = Math.Max(maxElevDiffMeters, Math.Abs((sA.SurfaceElevMeters - sB.SurfaceElevMeters).Meters().ToDisplayDouble()));
            maxRegDiffMeters = Math.Max(maxRegDiffMeters, Math.Abs((sA.RegolithDepthMeters - sB.RegolithDepthMeters).Meters().ToDisplayDouble()));
            maxCarveDiffMeters = Math.Max(maxCarveDiffMeters, Math.Abs((sA.BedCarveMeters - sB.BedCarveMeters).Meters().ToDisplayDouble()));
            var pageA = fieldA.StageBCoverage.GetOrSolveL3Container(l3x, l3z);
            var pageB = fieldB.StageBCoverage.GetOrSolveL3Container(l3x, l3z);
            for (int j = 0; j < StageBL3Container.CellCount; ++j)
                maxQDiffM3PerSec = Math.Max(maxQDiffM3PerSec, Math.Abs((pageA.BankfullDischargeM3PerSec[j] - pageB.BankfullDischargeM3PerSec[j]).CubicMetersPerSec().ToDisplayDouble()));
        }

        _output.WriteLine(
            $"Observer-independence diff across {cells.Length} L3 cells: " +
            $"elev={maxElevDiffMeters:E3} m, reg={maxRegDiffMeters:E3} m, carve={maxCarveDiffMeters:E3} m, Q={maxQDiffM3PerSec:E3} m^3/s");

        Assert.Equal(0.0, maxElevDiffMeters);
        Assert.Equal(0.0, maxRegDiffMeters);
        Assert.Equal(0.0, maxCarveDiffMeters);
        Assert.Equal(0.0, maxQDiffM3PerSec);
    }

    // -------------------------------------------------------------------------
    // 3. Functional Orchestration: Two-Tier L9 Stage A + L7 Stage B Coverage
    // -------------------------------------------------------------------------
    [Fact]
    [Trait("Category", "LongRunning")]
    public void StageBCoverage_GuaranteesL7AndHandlesFifoQueueAcrossOutlets()
    {
        using var field = new TerrainField(20260412);
        field.AttachStageBCompute(TestTerrainCache.GetSharedGpuStageB());

        StageBCoverageManager stageB = field.StageBCoverage;
        Assert.NotNull(stageB);
        Assert.True(stageB.HasGpuCompute);

        var committedBasins = new ConcurrentQueue<UnifiedSubBasinDescriptor>();
        stageB.SubBasinCommitted += committedBasins.Enqueue;

        // 1. Ensure Stage A L9 coverage around (0, 0).
        field.EnsureStageAL9CoverageAround(Meter.Zero, Meter.Zero);
        Assert.True(field.VoronoiTerrain!.CachedFrozenL3NodeCount >= 9);

        // 2. The first solve covers only the requested page's complete catchment.
        StageBCoverageStatus statusAfterActive = field.EnsureStageBActiveSubBasinAround(Meter.Zero, Meter.Zero);
        Assert.True(statusAfterActive.TotalL7Count >= 1);
        var survey = stageB.GetCanonicalSurvey(0, 0);
        Assert.Equal(survey.TargetSubBasin.Id, Assert.Single(committedBasins).Id);
        Assert.Equal(committedBasins.Count, stageB.CachedSubBasinCount);

        // 3. Step lazy L7 expansion monotonically (2 sub-basins per call) to full L7 steady state with zero LRU thrash.
        int prevSolvedL7 = statusAfterActive.SolvedL7Count;
        int targetCap = statusAfterActive.TotalL7Count;
        int stepsTaken = 0;

        while (prevSolvedL7 < targetCap && stepsTaken < 100)
        {
            StageBCoverageStatus st = field.StepLazyStageBL7(Meter.Zero, Meter.Zero, maxSubBasinsPerCall: 2);
            stepsTaken++;

            Assert.InRange(st.SolvedThisCall, 1, 2);
            Assert.Equal(prevSolvedL7 + st.SolvedThisCall, st.SolvedL7Count);
            Assert.Equal(st.SolvedL7Count, stageB.CachedSubBasinCount);
            prevSolvedL7 = st.SolvedL7Count;
        }

        Assert.Equal(targetCap, prevSolvedL7);

        // Each physical outlet commits exactly once, with full collar support.
        Assert.Equal(survey.SubBasins.Select(b => b.Id).OrderBy(id => id),
            committedBasins.Select(b => b.Id).OrderBy(id => id));
        Assert.Equal(WorldGrid.L3PerL7Axis * WorldGrid.L3PerL7Axis, stageB.CachedL3ContainerCount);
        foreach (var basin in committedBasins)
        {
            Assert.Single(basin.OutflowCells);
            Assert.True(survey.TryGetSubBasin(basin.Id, out var expected));
            Assert.Equal(expected!.InteriorL3Cells, basin.InteriorL3Cells);
        }

        // Additional call at steady state solves 0 basins (no LRU thrash / re-solving).
        int solvesBeforeSteady = committedBasins.Count;
        StageBCoverageStatus steady = field.StepLazyStageBL7(Meter.Zero, Meter.Zero, maxSubBasinsPerCall: 2);
        Assert.Equal(0, steady.SolvedThisCall);
        Assert.Equal(solvesBeforeSteady, committedBasins.Count);
        Assert.Equal(stageB.CachedSubBasinCount, committedBasins.Count);
        Assert.True(stageB.IsL7ExpansionAtSteadyState);

        // 4. Advance past the L7 half-side (2,187 m) into L7 sector (1, 0) so the queue discovers and solves new basins.
        for (int step = 1; step <= 5; step++)
            field.EnqueueStageBL7CoverageAround(Meter.Create(step * 600.0), Meter.Zero);

        int progressCalls = 0;
        StageBCoverageStatus movedStatus = field.EnsureStageBL7CoverageAround(
            Meter.Create(3000.0), Meter.Zero,
            progressCallback: (_, _) => progressCalls++);
        Assert.Equal(0, stageB.PendingQueueCount);
        Assert.Equal(movedStatus.TotalL7Count, movedStatus.SolvedL7Count);
        Assert.True(stageB.IsL7ExpansionAtSteadyState);
        Assert.True(progressCalls >= 1);
        Assert.True(committedBasins.Count > solvesBeforeSteady,
            $"Expected crossing into L7 sector (1, 0) to commit new basins beyond {solvesBeforeSteady}, got {committedBasins.Count}.");

        _output.WriteLine(
            $"Two-tier L9/L7 coverage: L7={steady.SolvedL7Count}/{steady.TotalL7Count} (cap={stageB.MaxCachedSubBasins}), " +
            $"in {stepsTaken} steps with {committedBasins.Count} total commits across sectors (0,0) and (1,0).");
    }

    // -------------------------------------------------------------------------
    // 4. Stage A + Stage B + 300-Year Forest Spin-Up Pipeline & Packed L3 Retention
    // -------------------------------------------------------------------------
    [Fact]
    [Trait("Category", "LongRunning")]
    public void FullL7SpinUp_CompletesStageAStageBAndForestHistoryWithPackedL3Retention()
    {
        // Verify Stage A (L9), Stage B (uniform 54 m L3 containers), and 300-year forest spin-up
        // (via SubBasinCommitted hook) complete together without retaining dense rectangular buffers.
        using var field = new TerrainField(20260412)
        {
            SpinUpEcohydrologyOnStageBCommit = true,
        };
        field.AttachStageBCompute(TestTerrainCache.GetSharedGpuStageB());

        StageBCoverageManager stageB = field.StageBCoverage;
        var committed = new List<UnifiedSubBasinDescriptor>();
        stageB.SubBasinCommitted += b => { lock (committed) committed.Add(b); };

        field.EnsureStageAL9CoverageAround(Meter.Zero, Meter.Zero);
        Assert.True(field.VoronoiTerrain!.CachedFrozenL3NodeCount >= 9, "Stage A L9 must cache frozen L3 nodes across the L9 footprint.");

        field.EnsureStageBActiveSubBasinAround(Meter.Zero, Meter.Zero);
        Assert.NotEmpty(committed);
        Assert.True(stageB.CachedL3ContainerCount > 0, "Stage B must unpack into uniform StageBL3Containers.");

        // Behavioral packed-page retention check: cached publications must retain ReadPage handles only, never dense arrays.
        foreach (UnifiedSubBasinDescriptor basin in committed)
        {
            StageBSubBasinOutput packedSurface = stageB.GetWatershedSurface(basin);
            Assert.Empty(packedSurface.SurfaceElevLocalMeters);
            Assert.Empty(packedSurface.RegolithDepthMeters);
            Assert.NotNull(packedSurface.ReadPage);
        }

        int verifiedL3Cells = 0;
        int matchedCanopyCells = 0;
        foreach (UnifiedSubBasinDescriptor basin in committed)
        {
            foreach ((long ix, long iz) in basin.InteriorL3Cells)
            {
                if (!StageBCoverageManager.OwnsPublicPage(basin, ix, iz))
                {
                    Assert.False(stageB.TryGetL3Container(ix, iz, out _));
                    continue;
                }
                Assert.True(stageB.TryGetL3Container(ix, iz, out StageBL3Container? container) && container is not null,
                    $"Expected uniform StageBL3Container at L3 ({ix},{iz}).");
                Assert.True(field.HasEcohydrologyCell((int)ix, (int)iz),
                    $"300-year forest history must be spun up on committed L3 ({ix},{iz}).");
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

        Assert.True(verifiedL3Cells >= 50, $"Expected >= 50 L3 cells spun up across Stage B + forest history, got {verifiedL3Cells}.");
        Assert.Equal(verifiedL3Cells, matchedCanopyCells);

        // Verify carved Stage B static 2 m grid builds cleanly from committed uniform L3 containers.
        TerrainField realField = _fixture.Field;
        StageBSubBasinOutput realBasin = _fixture.OriginBasin;
        UnifiedBasinStaticGrid staticGrid = UnifiedWatershedPartition.BuildStatic2mBasinGrid(realField, realBasin.Basin);
        Assert.Equal(realBasin.Basin.GridWidth * realBasin.Basin.GridHeight, staticGrid.Cells.Length);
        Assert.True(realField.StageBCoverage.CachedL3ContainerCount >= realBasin.Basin.InteriorL3Cells.Count(p => StageBCoverageManager.OwnsPublicPage(realBasin.Basin, p.Ix, p.Iz)));

        _output.WriteLine(
            $"Stage A + Stage B + forest spin-up verified: StageA frozenL3Nodes={field.VoronoiTerrain.CachedFrozenL3NodeCount}, " +
            $"committedBasins={committed.Count} ({verifiedL3Cells} uniform L3 containers, 0 dense cached publications), " +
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

        // Build 2 m static grid from TerrainField (must pick up already-solved Stage B elevation & regolith).
        UnifiedBasinStaticGrid staticGrid = UnifiedWatershedPartition.BuildStatic2mBasinGrid(field, desc);
        Assert.Equal(desc.GridWidth * desc.GridHeight, staticGrid.Cells.Length);

        var expectedBlocks = desc.InteriorL3Cells.SelectMany(p => stageB.Rocks.At(p.Item1, p.Item2))
            .Select(r => r.Block.Id).OrderBy(id => id);
        Assert.NotEmpty(staticGrid.SurfaceBlocks);
        Assert.Equal(expectedBlocks, staticGrid.SurfaceBlocks.Select(b => b.Id).OrderBy(id => id));

        // Verify carved Stage B elevation & regolith flowed faithfully into the 2 m static grid.
        double datumAslMeters = stageB.ValleyDatumAslMeters.Meters().ToDisplayDouble();
        double maxElevMatchErrMeters = 0.0;
        double maxRegMatchErrMeters = 0.0;
        int deepestCutX = -1, deepestCutZ = -1;
        double deepestCutCarveMeters = 0.0;

        int width = desc.GridWidth;
        int height = desc.GridHeight;
        for (int gz = 0; gz < height; gz++)
        {
            int row = gz * width;
            for (int gx = 0; gx < width; gx++)
            {
                int idx = row + gx;
                if (!stageB.InBasinMask[idx])
                    continue;

                UnifiedCell2mStatic c = staticGrid.Cells[idx];
                Assert.True(c.InBasin);

                double expectedAslMeters = stageB.SurfaceElevLocalMeters[idx].Meters().ToDisplayDouble() + datumAslMeters;
                double actualAslMeters = c.ElevAslMeters.Meters().ToDisplayDouble();
                double expectedRegMeters = stageB.RegolithDepthMeters[idx].Meters().ToDisplayDouble();
                double actualRegMeters = c.RegolithDepthMeters.Meters().ToDisplayDouble();

                maxElevMatchErrMeters = Math.Max(maxElevMatchErrMeters, Math.Abs(actualAslMeters - expectedAslMeters));
                maxRegMatchErrMeters = Math.Max(maxRegMatchErrMeters, Math.Abs(actualRegMeters - expectedRegMeters));

                double carveMeters = stageB.BedCarveMeters[idx].Meters().ToDisplayDouble();
                if (carveMeters > deepestCutCarveMeters
                    && gx >= 24 && gx < width - 24
                    && gz >= 24 && gz < height - 24)
                {
                    deepestCutCarveMeters = carveMeters;
                    deepestCutX = gx;
                    deepestCutZ = gz;
                }
            }
        }

        Assert.True(maxElevMatchErrMeters < 1e-6, $"Stage B -> Static2m elevation mismatch {maxElevMatchErrMeters:E3} m.");
        Assert.True(maxRegMatchErrMeters < 1e-6, $"Stage B -> Static2m regolith mismatch {maxRegMatchErrMeters:E3} m.");
        Assert.True(deepestCutX >= 0 && deepestCutCarveMeters > 0.15,
            $"Expected an interior carved Stage B incision cell (>0.15 m carve), got max={deepestCutCarveMeters:F3} m.");

        // Confirm the carved incision cell differs materially from uncarved raw Voronoi elevation.
        Meter incisionWx = desc.OriginXMeters + desc.CellSizeMeters * (Fraction.Of(deepestCutX) + Fraction.Of(0.5));
        Meter incisionWz = desc.OriginZMeters + desc.CellSizeMeters * (Fraction.Of(deepestCutZ) + Fraction.Of(0.5));
        double rawVoronoiAslMeters = field.VoronoiTerrain.SampleElevationAslMeters(incisionWx, incisionWz).Meters().ToDisplayDouble();
        double carvedStaticAslMeters = staticGrid.Cells[deepestCutZ * width + deepestCutX].ElevAslMeters.Meters().ToDisplayDouble();
        double diffVsRawVoronoiMeters = Math.Abs(rawVoronoiAslMeters - carvedStaticAslMeters);
        Assert.True(diffVsRawVoronoiMeters > 0.10,
            $"Expected Stage B carved bed ({carvedStaticAslMeters:F2} m) to differ from uncarved Voronoi ({rawVoronoiAslMeters:F2} m).");

        _output.WriteLine(
            $"Coupled Stage B -> Static2m verified: elevErr={maxElevMatchErrMeters:E2} m, regErr={maxRegMatchErrMeters:E2} m, " +
            $"deepestCutCarve={deepestCutCarveMeters:F2} m, diffVsRawVoronoi={diffVsRawVoronoiMeters:F2} m");
    }

    // -------------------------------------------------------------------------
    // 6. Cross-L7 Boundary Stage B L3 Immutability
    // -------------------------------------------------------------------------
    [Fact]
    [Trait("Category", "LongRunning")]
    public void StageBCoverage_CrossL7Boundary_NeverOverwritesCommittedL3Containers()
    {
        using var field = new TerrainField(20260412);
        field.AttachStageBCompute(TestTerrainCache.GetSharedGpuStageB());

        StageBCoverageManager stageB = field.StageBCoverage;
        Meter halfL7Meters = WorldGrid.HalfSideMeters(WorldGridLevel.L7); // 2,187 m (exact L7 sector 0 <-> 1 boundary)

        // 1. Solve L7 sector (0, 0) near its eastern border and snapshot all committed L3 container references.
        Meter westOfBorderMeters = halfL7Meters - Meter.Create(120.0);
        field.EnsureStageBActiveSubBasinAround(westOfBorderMeters, Meter.Zero);

        long borderL3X = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, westOfBorderMeters);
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
        Meter eastOfBorderMeters = halfL7Meters + Meter.Create(120.0);
        field.EnsureStageBActiveSubBasinAround(eastOfBorderMeters, Meter.Zero);
        field.EnsureStageBActiveSubBasinAround(halfL7Meters + Meter.Create(1500.0), Meter.Zero);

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
}
