using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using Xunit;
using Xunit.Abstractions;

namespace MikeSurvival.Model.Tests;

/// <summary>
/// Shared fixture solving one Stage B natural sub-basin on Seed 1337 around (0, 0)
/// through the real Vulkan GPU <see cref="IStageBSubBasinCompute"/> + shared <see cref="StageBSubBasinSolver.FinalizeFromSolvedFields"/>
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

        // Multi-level ancestor/descendant closure across negative & positive coordinates (e.g., L3->L5, L3->L6, L3->L8, L0->L3)
        int[] jumps = { 1, 2, 3, 5 };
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
        int wetChannelCells = 0;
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

            if (basin.WaterDepthMeters[i] > Meter.Zero && basin.BaseDischargeM3PerSec[i] > DischargeM3PerSec.Zero)
            {
                wetChannelCells++;
            }
            else if (carve < 0.05)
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
            $"maxCarve={maxBedCarveM:F3} m, wetCells={wetChannelCells} | " +
            $"uplandReg=[{minUplandRegM:F3}..{maxUplandRegM:F3}] m (n={uplandCells}) | " +
            $"pourQ={solvedPourQ:F4} vs canonicalQ={canonicalQ:F4} m^3/s (relDiff={relRunoffDiff:P2})");

        Assert.True(checkedSeamProbes >= 400, $"Expected >= 400 internal L3 seam probes, got {checkedSeamProbes}.");
        Assert.True(maxInternalTightStepM < 0.002,
            $"Expected < 0.002 m over 0.2 mm across internal L3 borders, got {maxInternalTightStepM:F5} m.");
        Assert.True(maxInternalSeamResidualM < 0.005,
            $"Expected < 0.005 m seam kink residual across internal L3 borders, got {maxInternalSeamResidualM:F5} m.");
        Assert.True(maxBedCarveM > 0.20, $"Expected meaningful carved channel depth > 0.20 m, got {maxBedCarveM:F3} m.");
        Assert.True(wetChannelCells >= 50, $"Expected >= 50 active carved channel cells, got {wetChannelCells}.");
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
    public void StageB_SubBasinSolve_IsBitExactObserverIndependent()
    {
        TerrainField fieldA = _fixture.Field;
        StageBSubBasinOutput basinA = _fixture.OriginBasin;

        // Fresh independent TerrainField queried first at the farthest interior L3 cell of the same sub-basin
        // (uncached real Vulkan GPU Stage B compute to verify bit-exact observer independence)
        using var fieldB = new TerrainField(StageBSeed1337Fixture.Seed);
        fieldB.AttachStageBCompute(TestTerrainCache.CreateUncachedGpuStageBCompute());
        (long ix, long iz)[] cells = basinA.Basin.InteriorL3Cells;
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
            maxQDiff = Math.Max(maxQDiff, Math.Abs((sA.DischargeM3PerSec - sB.DischargeM3PerSec).CubicMetersPerSec().ToDisplayDouble()));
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
    public void StageBCoverage_WithoutGpuBackend_ThrowsInvalidOperationException()
    {
        using var unattachedField = new TerrainField(20260412);
        Assert.Equal("Unattached", unattachedField.LocalFluvialErosion.StageBCoverage.ActiveBackendName);
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => unattachedField.LocalFluvialErosion.StageBCoverage.GetOrSolveBasinAt(Meter.Zero, Meter.Zero));
        Assert.Contains("GPU", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    // -------------------------------------------------------------------------
    // 4. Functional Orchestration: Two-Tier L9 Stage A + L8 Stage B (FIFO + Feeders)
    // -------------------------------------------------------------------------
    [Fact]
    public void StageBCoverage_GuaranteesL8AndHandlesFifoQueueAndFeeders()
    {
        using var field = new TerrainField(20260412);
        var fastCompute = new LightweightTestStageBCompute();
        field.AttachStageBCompute(fastCompute);

        StageBCoverageManager stageB = field.LocalFluvialErosion.StageBCoverage;
        Assert.NotNull(stageB);
        Assert.Equal("Test-FastStageB", stageB.ActiveBackendName);

        var committedBasins = new ConcurrentQueue<UnifiedSubBasinId>();
        stageB.SubBasinCommitted += b => committedBasins.Enqueue(b.Id);

        // 1. Ensure Stage A L9 coverage around (0, 0)
        field.EnsureStageAL9CoverageAround(Meter.Zero, Meter.Zero);
        Assert.True(field.VoronoiTerrain!.CachedFrozenL3NodeCount >= 9);

        // 2. Ensure player's active Stage B sub-basin + L8-bounded upstream feeders in topological order
        StageBCoverageStatus statusAfterActive = field.EnsureStageBActiveSubBasinAround(Meter.Zero, Meter.Zero, includeUpstreamFeedersInL8: true);
        Assert.True(statusAfterActive.TotalL8Count >= 1);
        Assert.Equal(stageB.TotalUpstreamFeederCount, stageB.SolvedUpstreamFeederCount);
        Assert.Equal(1 + stageB.SolvedUpstreamFeederCount, fastCompute.SolveCount);
        Assert.Equal(fastCompute.SolveCount, stageB.CachedSubBasinCount);
        Assert.Equal(fastCompute.SolveCount, committedBasins.Count);

        // 3. Step lazy L8 expansion monotonically (2 sub-basins per call) to full L8 steady state with zero LRU thrash
        int prevSolvedL8 = statusAfterActive.SolvedL8Count;
        int targetCap = Math.Min(statusAfterActive.TotalL8Count, stageB.MaxCachedSubBasins);
        int stepsTaken = 0;

        while (prevSolvedL8 < targetCap && stepsTaken < 100)
        {
            StageBCoverageStatus st = field.StepLazyStageBL8(Meter.Zero, Meter.Zero, maxSubBasinsPerCall: 2);
            stepsTaken++;

            Assert.InRange(st.SolvedThisCall, 1, 2);
            Assert.Equal(prevSolvedL8 + st.SolvedThisCall, st.SolvedL8Count);
            Assert.True(stageB.CachedSubBasinCount <= stageB.MaxCachedSubBasins);
            prevSolvedL8 = st.SolvedL8Count;
        }

        Assert.Equal(targetCap, prevSolvedL8);

        // Verify strict upstream-before-downstream topological solve order across all solved L8 sub-basins
        var solveIndexById = new Dictionary<UnifiedSubBasinId, int>();
        int orderIdx = 0;
        foreach (UnifiedSubBasinId id in fastCompute.SolveOrder)
            solveIndexById[id] = orderIdx++;
        foreach (KeyValuePair<UnifiedSubBasinId, UnifiedSubBasinId[]> kv in fastCompute.UpstreamIdsByBasin)
        {
            int downstreamIdx = solveIndexById[kv.Key];
            foreach (UnifiedSubBasinId upId in kv.Value)
            {
                if (solveIndexById.TryGetValue(upId, out int upstreamIdx))
                {
                    Assert.True(upstreamIdx < downstreamIdx,
                        $"Expected upstream feeder {upId} (idx={upstreamIdx}) solved before downstream {kv.Key} (idx={downstreamIdx}).");
                }
            }
        }

        // Additional call at steady state solves 0 basins (no LRU thrash / re-solving!)
        int solvesBeforeSteady = fastCompute.SolveCount;
        StageBCoverageStatus steady = field.StepLazyStageBL8(Meter.Zero, Meter.Zero, maxSubBasinsPerCall: 2);
        Assert.Equal(0, steady.SolvedThisCall);
        Assert.Equal(solvesBeforeSteady, fastCompute.SolveCount);
        Assert.Equal(stageB.CachedSubBasinCount, fastCompute.SolveCount);
        Assert.True(stageB.IsL8ExpansionAtSteadyState);

        // 4. Verify strict FIFO queue + automatic flush-batching (>= 4 queued steps) and full sync L8 coverage at new position
        for (int step = 1; step <= 5; step++)
            field.EnqueueStageBL8CoverageAround(Meter.Create(step * 400.0), Meter.Zero);

        int progressCalls = 0;
        StageBCoverageStatus movedStatus = field.EnsureStageBL8CoverageAround(
            Meter.Create(2000.0), Meter.Zero, includeUpstreamFeedersInL8: true,
            progressCallback: (_, _) => progressCalls++);
        Assert.Equal(0, stageB.PendingQueueCount);
        Assert.True(movedStatus.SolvedL8Count >= Math.Min(movedStatus.TotalL8Count, stageB.MaxCachedSubBasins));
        Assert.Equal(stageB.TotalUpstreamFeederCount, stageB.SolvedUpstreamFeederCount);
        Assert.True(stageB.IsL8ExpansionAtSteadyState);
        Assert.True(progressCalls >= 1);

        _output.WriteLine(
            $"Two-tier L9/L8 coverage: L8={steady.SolvedL8Count}/{steady.TotalL8Count} (cap={stageB.MaxCachedSubBasins}), " +
            $"feeders={stageB.SolvedUpstreamFeederCount}/{stageB.TotalUpstreamFeederCount}, " +
            $"in {stepsTaken} steps, totalSolves={fastCompute.SolveCount}, uniqueBasins={fastCompute.SolvedIds.Count}, committedEvents={committedBasins.Count}");
        Assert.True(fastCompute.SolvedIds.Count <= fastCompute.SolveCount);
    }

    // -------------------------------------------------------------------------
    // 4b. Full Stages 1-4 Spin-Up Pipeline & Uniform L3 Container Retention
    // -------------------------------------------------------------------------
    [Fact]
    public void FullL8SpinUp_CompletesAllFourStagesAndRetainsUniformL3ContainersOnly()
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
        var fastCompute = new LightweightTestStageBCompute();
        field.AttachStageBCompute(fastCompute);

        StageBCoverageManager stageB = field.LocalFluvialErosion.StageBCoverage;
        var committed = new List<UnifiedSubBasinDescriptor>();
        stageB.SubBasinCommitted += b => { lock (committed) committed.Add(b); };

        field.EnsureStageAL9CoverageAround(Meter.Zero, Meter.Zero);
        Assert.True(field.VoronoiTerrain!.CachedFrozenL3NodeCount >= 9, "Stage 1 (L9 Stage A) must cache frozen L3 nodes across the L9 footprint.");

        field.EnsureStageBActiveSubBasinAround(Meter.Zero, Meter.Zero, includeUpstreamFeedersInL8: true);
        Assert.NotEmpty(committed);
        Assert.True(stageB.CachedL3ContainerCount > 0, "Stage 2 (Stage B) must unpack into uniform StageBL3Containers.");

        int verifiedL3Cells = 0;
        int matchedCanopyCells = 0;
        foreach (UnifiedSubBasinDescriptor basin in committed)
        {
            foreach ((long ix, long iz) in basin.InteriorL3Cells)
            {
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
        Assert.True(realField.LocalFluvialErosion.StageBCoverage.CachedL3ContainerCount >= realBasin.Basin.InteriorL3Cells.Length);

        _output.WriteLine(
            $"Stages 1-4 verified: StageA frozenL3Nodes={field.VoronoiTerrain.CachedFrozenL3NodeCount}, " +
            $"StageB+Eco committedBasins={committed.Count} ({verifiedL3Cells} uniform L3 containers, 0 StageBSubBasinOutput fields), " +
            $"Static2m cells={staticGrid.Cells.Length}");
    }

    // -------------------------------------------------------------------------
    // 5. Coupled Integration: Solved Stage B -> BuildStatic2mBasinGrid
    // -------------------------------------------------------------------------
    [Fact]
    public void CoupledStageBToStatic2mGrid_PreservesCarvedElevationsRegolithAndThalwegs()
    {
        TerrainField field = _fixture.Field;
        StageBSubBasinOutput stageB = _fixture.OriginBasin;
        UnifiedSubBasinDescriptor desc = stageB.Basin;

        // Build 2 m static grid from TerrainField (must pick up already-solved Stage B elevation & regolith!)
        UnifiedBasinStaticGrid staticGrid = UnifiedWatershedPartition.BuildStatic2mBasinGrid(field, desc);
        Assert.Equal(desc.GridWidth * desc.GridHeight, staticGrid.Cells.Length);

        // Verify carved Stage B elevation & regolith flowed faithfully into the 2 m static grid
        double datumM = stageB.ValleyDatumAslMeters.Meters().ToDisplayDouble();
        double maxElevMatchErr = 0.0;
        double maxRegMatchErr = 0.0;
        int bestThalwegX = -1, bestThalwegZ = -1;
        double bestThalwegCarve = 0.0;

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
                if (carve > bestThalwegCarve
                    && stageB.IsThalweg[idx]
                    && gx >= 24 && gx < w - 24
                    && gz >= 24 && gz < h - 24)
                {
                    bestThalwegCarve = carve;
                    bestThalwegX = gx;
                    bestThalwegZ = gz;
                }
            }
        }

        Assert.True(maxElevMatchErr < 1e-6, $"Stage B -> Static2m elevation mismatch {maxElevMatchErr:E3} m.");
        Assert.True(maxRegMatchErr < 1e-6, $"Stage B -> Static2m regolith mismatch {maxRegMatchErr:E3} m.");
        Assert.True(bestThalwegX >= 0 && bestThalwegCarve > 0.15,
            $"Expected an interior carved Stage B thalweg cell (>0.15 m carve), got max={bestThalwegCarve:F3} m.");

        // Confirm the carved thalweg cell differs materially from uncarved raw Voronoi elevation
        Meter thalwegWx = desc.OriginXMeters + desc.CellSizeMeters * (Fraction.Of(bestThalwegX) + Fraction.Of(0.5));
        Meter thalwegWz = desc.OriginZMeters + desc.CellSizeMeters * (Fraction.Of(bestThalwegZ) + Fraction.Of(0.5));
        double rawVoronoiAsl = field.VoronoiTerrain.SampleElevationAslMeters(thalwegWx, thalwegWz).Meters().ToDisplayDouble();
        double carvedStaticAsl = staticGrid.Cells[bestThalwegZ * w + bestThalwegX].ElevAslMeters.Meters().ToDisplayDouble();
        double diffVsRawVoronoi = Math.Abs(rawVoronoiAsl - carvedStaticAsl);
        Assert.True(diffVsRawVoronoi > 0.10,
            $"Expected Stage B carved bed ({carvedStaticAsl:F2} m) to differ from uncarved Voronoi ({rawVoronoiAsl:F2} m).");

        _output.WriteLine(
            $"Coupled Stage B -> Static2m verified: elevErr={maxElevMatchErr:E2} m, regErr={maxRegMatchErr:E2} m, " +
            $"bestThalwegCarve={bestThalwegCarve:F2} m, diffVsRawVoronoi={diffVsRawVoronoi:F2} m");
    }

    // -------------------------------------------------------------------------
    // 6. Cross-L8 Boundary Stage B L3 Immutability & Cancel-Generation Recovery
    // -------------------------------------------------------------------------
    [Fact]
    public void StageBCoverage_CrossL8Boundary_NeverOverwritesCommittedL3Containers()
    {
        using var field = new TerrainField(20260412);
        var fastCompute = new LightweightTestStageBCompute();
        field.AttachStageBCompute(fastCompute);

        StageBCoverageManager stageB = field.LocalFluvialErosion.StageBCoverage;
        Meter halfL8 = WorldGrid.HalfSideMeters(WorldGridLevel.L8); // 6,561 m (exact L8 sector 0 <-> 1 boundary)

        // 1. Solve L8 sector (0, 0) near its eastern border and snapshot all committed L3 container references.
        Meter westOfBorder = halfL8 - Meter.Create(120.0);
        field.EnsureStageBActiveSubBasinAround(westOfBorder, Meter.Zero, includeUpstreamFeedersInL8: true);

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

        // 2. Cross into L8 sector (1, 0) and solve overlapping boundary sub-basins under the adjacent L8 partition.
        Meter eastOfBorder = halfL8 + Meter.Create(120.0);
        field.EnsureStageBActiveSubBasinAround(eastOfBorder, Meter.Zero, includeUpstreamFeedersInL8: true);
        field.EnsureStageBActiveSubBasinAround(halfL8 + Meter.Create(1500.0), Meter.Zero, includeUpstreamFeedersInL8: true);

        // 3. Every previously committed L3 container must remain strictly immutable (identical reference & data).
        int centerCellIdx = (StageBL3Container.SideL0 / 2) * StageBL3Container.SideL0 + (StageBL3Container.SideL0 / 2);
        foreach (KeyValuePair<(long L3x, long L3z), (StageBL3Container Container, Meter CenterElev)> kv in committedBefore)
        {
            Assert.True(stageB.TryGetL3Container(kv.Key.L3x, kv.Key.L3z, out StageBL3Container? after) && after is not null,
                $"Committed L3 container ({kv.Key.L3x}, {kv.Key.L3z}) disappeared after crossing L8 boundary.");
            Assert.Same(kv.Value.Container, after);
            Assert.Equal(kv.Value.CenterElev, after.SurfaceElevLocalMeters[centerCellIdx]);
        }

        _output.WriteLine(
            $"Cross-L8 L3 immutability verified across {committedBefore.Count} boundary containers (total solves={fastCompute.SolveCount}).");
    }

    [Fact]
    public void StageBCoverage_DrainAndCancelBackgroundQueue_AllowsFutureRequestsCleanly()
    {
        using var field = new TerrainField(20260412);
        var fastCompute = new LightweightTestStageBCompute();
        field.AttachStageBCompute(fastCompute);
        StageBCoverageManager stageB = field.LocalFluvialErosion.StageBCoverage;

        for (int i = 1; i <= 6; i++)
            field.EnqueueStageBL8CoverageAround(Meter.Create(i * 300.0), Meter.Zero);

        stageB.DrainAndCancelBackgroundQueue();

        // Future coverage requests after DrainAndCancelBackgroundQueue must never be permanently bricked.
        StageBCoverageStatus afterCancel = field.EnsureStageBActiveSubBasinAround(Meter.Zero, Meter.Zero, includeUpstreamFeedersInL8: true);
        Assert.True(afterCancel.SolvedL8Count >= 1);
        Assert.Equal(stageB.TotalUpstreamFeederCount, stageB.SolvedUpstreamFeederCount);
        Assert.True(stageB.CachedL3ContainerCount > 0);
        Assert.True(fastCompute.SolveCount >= 1);
    }

    // -------------------------------------------------------------------------
    // Lightweight IStageBSubBasinCompute for testing L6/L8 orchestration loop
    // without burning minutes of CPU solving dozens of full 2M-cell basins.
    // -------------------------------------------------------------------------
    private sealed class LightweightTestStageBCompute : IStageBSubBasinCompute
    {
        private int _solveCount;
        public int SolveCount => _solveCount;
        public ConcurrentDictionary<UnifiedSubBasinId, int> SolvedIds { get; } = new();
        public ConcurrentQueue<UnifiedSubBasinId> SolveOrder { get; } = new();
        public ConcurrentDictionary<UnifiedSubBasinId, UnifiedSubBasinId[]> UpstreamIdsByBasin { get; } = new();
        public string BackendName => "Test-FastStageB";

        public StageBSubBasinOutput SolveSubBasin(StageBSubBasinInput input)
        {
            System.Threading.Interlocked.Increment(ref _solveCount);
            SolvedIds.AddOrUpdate(input.Basin.Id, 1, (_, c) => c + 1);
            SolveOrder.Enqueue(input.Basin.Id);
            UpstreamIdsByBasin[input.Basin.Id] = input.Basin.UpstreamSubBasinIds;

            UnifiedSubBasinDescriptor d = input.Basin;
            int n = d.GridWidth * d.GridHeight;
            var elev = new Meter[n];
            var reg = new Meter[n];
            var bed = new Meter[n];
            var d50 = new Meter[n];
            var erod = new Fraction[n];
            var fracW = new Fraction[n];
            var qBank = new DischargeM3PerSec[n];
            var mask = new bool[n];
            var qBase = new DischargeM3PerSec[n];
            var wy = new Meter[n];
            var wd = new Meter[n];
            var hw = new Meter[n];
            var fx = new Fraction[n];
            var fz = new Fraction[n];
            var wet = new Fraction[n];
            var carve = new Meter[n];
            var distW = new Meter[n];
            var spd = new SpeedMps[n];
            var slp = new ChannelSlope[n];
            var fr = new FroudeNumber[n];
            var pond = new bool[n];
            var thalweg = new bool[n];

            Meter baseLocal = Meter.Max(StageBPhysicsConstants.MinElevMeters, d.PourPointElevAslMeters - input.ValleyDatumAslMeters);
            for (int i = 0; i < n; i++)
            {
                elev[i] = baseLocal;
                bed[i] = baseLocal;
                d50[i] = StageBPhysicsConstants.MinD50Meters;
                erod[i] = Fraction.One;
            }

            return new StageBSubBasinOutput(
                d, input.ValleyDatumAslMeters,
                elev, reg, bed, d50, erod, fracW, qBank, mask,
                d.TotalBankfullRunoffM3PerSec,
                qBase, wy, wd, hw, fx, fz, wet, carve, distW, spd, slp, fr, pond, thalweg,
                new Dictionary<(long L3x, long L3z), StreamReachSegment[]>(),
                new HashSet<(long L3x, long L3z)>());
        }
    }
}
