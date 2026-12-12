using System;
using System.Collections.Generic;
using System.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace MikeSurvival.Model.Tests;

public sealed class UnifiedWatershedPartitionTests
{
    private readonly ITestOutputHelper _output;

    public UnifiedWatershedPartitionTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Theory]
    [InlineData(20260412)]
    [InlineData(1337)]
    [InlineData(42)]
    public void PartitionAroundSpawn_ConservesArea_HasZeroUpslopeEdges_ZeroSideLeaks_AndFitsVramBudget(int seed)
    {
        var voronoi = new VoronoiRockiesTerrain(seed);
        var sw = Stopwatch.StartNew();
        UnifiedWatershedPartitionResult result = UnifiedWatershedPartition.PartitionAroundSpawn(voronoi);
        sw.Stop();

        double totalSqMi = result.FullWatershedAreaM2.SquareMeters().ToDisplayDouble()
                         / UnifiedWatershedConstants.SqMiAreaM2.SquareMeters().ToDisplayDouble();
        double areaErrM2 = result.AreaConservationErrorM2.SquareMeters().ToDisplayDouble();
        double maxVramMb = (result.MaxDenseBBox2mCells * 128.0) / (1024.0 * 1024.0);
        IReadOnlyList<UnifiedSubBasinDescriptor> execOrder = result.GetUpstreamExecutionOrder(result.TargetSubBasin.Id);

        _output.WriteLine(
            $"Seed={seed}: subBasins={result.SubBasins.Count}, totalArea={totalSqMi:F2} sq mi, " +
            $"areaErr={areaErrM2:E3} m^2, " +
            $"upslopeEdges={result.UpslopeEdgeCount}, sideLeaks={result.SideLeakCount}, " +
            $"maxDenseCells={result.MaxDenseBBox2mCells:N0} ({maxVramMb:F1} MB @ 128B/cell), " +
            $"target={result.TargetSubBasin.GridWidth}x{result.TargetSubBasin.GridHeight}, " +
            $"upstreamChain={execOrder.Count}, elapsed={sw.ElapsedMilliseconds} ms");

        Assert.Equal(27, UnifiedWatershedConstants.Cells2mPerL3);
        Assert.NotEmpty(result.SubBasins);
        Assert.True(areaErrM2 < 1e-6,
            $"Area conservation error must be ~0, got {areaErrM2:E3} m^2");
        Assert.Equal(0, result.UpslopeEdgeCount);
        Assert.Equal(0, result.SideLeakCount);
        Assert.True(result.MaxDenseBBox2mCells <= UnifiedWatershedConstants.PartitionMaxBBox2mCells,
            $"Max dense BBox 2m cells {result.MaxDenseBBox2mCells:N0} exceeded ceiling {UnifiedWatershedConstants.PartitionMaxBBox2mCells:N0}");

        var seenIds = new HashSet<UnifiedSubBasinId>();
        double sumDrainageAreaM2 = 0.0;
        foreach (UnifiedSubBasinDescriptor b in result.SubBasins)
        {
            Assert.True(b.Id.IsValid);
            Assert.True(seenIds.Add(b.Id), $"Duplicate sub-basin ID {b.Id}");
            Assert.True(b.GridWidth > 0 && b.GridWidth % UnifiedWatershedConstants.TileSize == 0,
                $"GridWidth {b.GridWidth} must be a positive multiple of TileSize ({UnifiedWatershedConstants.TileSize})");
            Assert.True(b.GridHeight > 0 && b.GridHeight % UnifiedWatershedConstants.TileSize == 0,
                $"GridHeight {b.GridHeight} must be a positive multiple of TileSize ({UnifiedWatershedConstants.TileSize})");
            Assert.InRange(b.PourPointCellX, 0, b.GridWidth - 1);
            Assert.InRange(b.PourPointCellZ, 0, b.GridHeight - 1);
            Assert.True(b.InBasinCellCount > 0 && b.InBasinCellCount <= b.TotalGridCellCount);
            double localAreaM2 = b.DrainageAreaM2.SquareMeters().ToDisplayDouble();
            double totalUpAreaM2 = b.TotalUpstreamDrainageAreaM2.SquareMeters().ToDisplayDouble();
            Assert.True(localAreaM2 > 0.0);
            Assert.True(totalUpAreaM2 >= localAreaM2 - 1e-6);
            Assert.True(b.TotalBankfullRunoffM3PerSec > DischargeM3PerSec.Zero,
                $"Expected positive conserved TotalBankfullRunoffM3PerSec for sub-basin {b.Id}, got {b.TotalBankfullRunoffM3PerSec}.");
            Assert.True(b.MinElevAslMeters <= b.PourPointElevAslMeters + Meter.Create(1e-3));
            Assert.True(b.PourPointElevAslMeters <= b.MaxElevAslMeters + Meter.Create(1e-3));

            var upSet = new HashSet<UnifiedSubBasinId>(b.UpstreamSubBasinIds);
            Assert.Equal(b.UpstreamSubBasinIds.Length, b.UpstreamEntryCells.Length);
            foreach (UnifiedUpstreamEntryCell entry in b.UpstreamEntryCells)
            {
                Assert.Contains(entry.UpstreamId, upSet);
                Assert.InRange(entry.CellX, 0, b.GridWidth - 1);
                Assert.InRange(entry.CellZ, 0, b.GridHeight - 1);
            }

            sumDrainageAreaM2 += localAreaM2;
        }

        Assert.True(Math.Abs(sumDrainageAreaM2 - result.FullWatershedAreaM2.SquareMeters().ToDisplayDouble()) < 1e-3);

        // Verify topological execution order: every upstream sub-basin appears strictly before its downstream consumer
        Assert.NotEmpty(execOrder);
        Assert.Equal(result.TargetSubBasin.Id, execOrder[execOrder.Count - 1].Id);
        var orderIndex = new Dictionary<UnifiedSubBasinId, int>(execOrder.Count);
        for (int i = 0; i < execOrder.Count; i++)
            orderIndex[execOrder[i].Id] = i;

        for (int i = 0; i < execOrder.Count; i++)
        {
            UnifiedSubBasinDescriptor cur = execOrder[i];
            foreach (UnifiedSubBasinId upId in cur.UpstreamSubBasinIds)
            {
                Assert.True(orderIndex.TryGetValue(upId, out int upIdx),
                    $"Upstream sub-basin {upId} missing from execution order of {cur.Id}");
                Assert.True(upIdx < i,
                    $"Upstream sub-basin {upId} (idx {upIdx}) must precede downstream {cur.Id} (idx {i})");
            }
        }
    }

    [Theory]
    [InlineData(20260412)]
    [InlineData(1337)]
    [InlineData(42)]
    public void PartitionAroundSpawn_IsBitIdenticalAcrossIndependentRuns(int seed)
    {
        UnifiedWatershedPartitionResult runA = UnifiedWatershedPartition.PartitionAroundSpawn(new VoronoiRockiesTerrain(seed));
        UnifiedWatershedPartitionResult runB = UnifiedWatershedPartition.PartitionAroundSpawn(new VoronoiRockiesTerrain(seed));

        Assert.Equal(runA.SubBasins.Count, runB.SubBasins.Count);
        Assert.Equal(runA.TargetSubBasin.Id, runB.TargetSubBasin.Id);
        Assert.Equal(runA.FullWatershedAreaM2, runB.FullWatershedAreaM2);
        Assert.Equal(runA.MaxDenseBBox2mCells, runB.MaxDenseBBox2mCells);

        for (int i = 0; i < runA.SubBasins.Count; i++)
        {
            UnifiedSubBasinDescriptor a = runA.SubBasins[i];
            UnifiedSubBasinDescriptor b = runB.SubBasins[i];
            Assert.Equal(a.Id, b.Id);
            Assert.Equal(a.DownstreamSubBasinId, b.DownstreamSubBasinId);
            Assert.Equal(a.OriginXMeters, b.OriginXMeters);
            Assert.Equal(a.OriginZMeters, b.OriginZMeters);
            Assert.Equal(a.GridWidth, b.GridWidth);
            Assert.Equal(a.GridHeight, b.GridHeight);
            Assert.Equal(a.DrainageAreaM2, b.DrainageAreaM2);
            Assert.Equal(a.InBasinCellCount, b.InBasinCellCount);
            Assert.Equal(a.PourPointCellX, b.PourPointCellX);
            Assert.Equal(a.PourPointCellZ, b.PourPointCellZ);
            Assert.Equal(a.UpstreamSubBasinIds, b.UpstreamSubBasinIds);
        }
    }

    [Fact]
    public void BuildStatic2mBasinGrid_IsFastColdAndWarm_AndPhysicallyValid_ForSpawnTargetSubBasin()
    {
        const int seed = 20260412;
        var terrainField = new TerrainField(seed);
        VoronoiRockiesTerrain voronoi = terrainField.VoronoiTerrain;

        // 1. Measure COLD PartitionAroundSpawn + COLD BuildStatic2mBasinGrid via TerrainField overload (never triggers synchronous Stage B solves)
        var swColdPart = Stopwatch.StartNew();
        UnifiedWatershedPartitionResult part = UnifiedWatershedPartition.PartitionAroundSpawn(terrainField);
        swColdPart.Stop();

        UnifiedSubBasinDescriptor target = part.TargetSubBasin;

        var swColdBuild = Stopwatch.StartNew();
        UnifiedBasinStaticGrid coldGrid = UnifiedWatershedPartition.BuildStatic2mBasinGrid(terrainField, target);
        swColdBuild.Stop();

        // 2. Measure WARM PartitionAroundSpawn + WARM BuildStatic2mBasinGrid via TerrainField overload
        var swWarmPart = Stopwatch.StartNew();
        UnifiedWatershedPartitionResult warmPart = UnifiedWatershedPartition.PartitionAroundSpawn(terrainField);
        swWarmPart.Stop();

        var swWarmBuild = Stopwatch.StartNew();
        UnifiedBasinStaticGrid grid = UnifiedWatershedPartition.BuildStatic2mBasinGrid(terrainField, target);
        swWarmBuild.Stop();

        UnifiedBasinStaticGrid directGrid = UnifiedWatershedPartition.BuildStatic2mBasinGrid(voronoi, terrainField.Geology, target);

        double areaSqMi = target.DrainageAreaM2.SquareMeters().ToDisplayDouble()
                        / UnifiedWatershedConstants.SqMiAreaM2.SquareMeters().ToDisplayDouble();
        double msPerSqMi = swWarmBuild.Elapsed.TotalMilliseconds / Math.Max(0.01, areaSqMi);
        double totalWarmMs = swWarmPart.Elapsed.TotalMilliseconds + swWarmBuild.Elapsed.TotalMilliseconds;

        Assert.Equal(target.Id, warmPart.TargetSubBasin.Id);
        Assert.Equal(target.GridWidth * target.GridHeight, grid.Cells.Length);
        Assert.Equal(coldGrid.Cells.Length, grid.Cells.Length);

        long inBasinCount = 0;
        double minElev = double.PositiveInfinity, maxElev = double.NegativeInfinity;
        double minReg = double.PositiveInfinity, maxReg = double.NegativeInfinity;
        double minDrift = double.PositiveInfinity, maxDrift = double.NegativeInfinity;
        double maxCanopy = 0.0, maxLai = 0.0;
        LeafAreaIndex oneLai = LeafAreaIndex.Of(1.0);

        for (int i = 0; i < grid.Cells.Length; i++)
        {
            UnifiedCell2mStatic c = grid.Cells[i];
            if (!c.InBasin) continue;
            inBasinCount++;

            double elev = c.ElevAslMeters.Meters().ToDisplayDouble();
            double reg = c.RegolithDepthMeters.Meters().ToDisplayDouble();
            double nx = c.NormalX.ToDisplayDouble();
            double ny = c.NormalY.ToDisplayDouble();
            double nz = c.NormalZ.ToDisplayDouble();
            double nLen = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            double drift = c.WindDriftMultFrac.ToDisplayDouble();
            double canopy = c.CanopyShadeFrac.ToDisplayDouble();
            double snowPass = c.CanopySnowPassFrac.ToDisplayDouble();
            double lai = (c.TreeLai / oneLai).ToDisplayDouble();
            double rootM = c.RootDepthMeters.Meters().ToDisplayDouble();

            Assert.InRange(elev, 2000.0, 5000.0);
            Assert.True(reg >= 0.0 && !double.IsNaN(reg));
            Assert.InRange(nLen, 0.9999, 1.0001);
            Assert.True(ny > 0.0);
            Assert.InRange(drift, 0.55 - 1e-6, 1.45 + 1e-6);
            Assert.InRange(canopy, 0.0, 1.0);
            Assert.InRange(snowPass, 0.55 - 1e-6, 1.0 + 1e-6);
            Assert.True(lai >= 0.0);
            Assert.True(rootM >= 0.0 && rootM <= reg + 1e-6);

            if (elev < minElev) minElev = elev;
            if (elev > maxElev) maxElev = elev;
            if (reg < minReg) minReg = reg;
            if (reg > maxReg) maxReg = reg;
            if (drift < minDrift) minDrift = drift;
            if (drift > maxDrift) maxDrift = drift;
            if (canopy > maxCanopy) maxCanopy = canopy;
            if (lai > maxLai) maxLai = lai;
        }

        // Verify unanchored origin (0, 0) falls inside TargetSubBasin with valid physical elevation and relief
        Assert.True(target.TryWorldToCell(Meter.Zero, Meter.Zero, out int spawnCx, out int spawnCz),
            "Origin (0, 0) must fall inside TargetSubBasin grid bounds.");
        UnifiedCell2mStatic spawnCell = grid.Cells[spawnCz * target.GridWidth + spawnCx];
        Assert.True(spawnCell.InBasin, "Origin (0, 0) cell must have InBasin == true.");
        double spawnElevM = spawnCell.ElevAslMeters.Meters().ToDisplayDouble();
        Assert.InRange(spawnElevM, minElev - 1e-3, maxElev + 1e-3);

        _output.WriteLine(
            $"PartitionAroundSpawn: cold={swColdPart.Elapsed.TotalMilliseconds:F1} ms, warm={swWarmPart.Elapsed.TotalMilliseconds:F1} ms | " +
            $"BuildStatic2mBasinGrid: cold={swColdBuild.Elapsed.TotalMilliseconds:F1} ms, warm={swWarmBuild.Elapsed.TotalMilliseconds:F1} ms ({msPerSqMi:F1} ms/sq mi), " +
            $"totalWarm={totalWarmMs:F1} ms | {target.GridWidth}x{target.GridHeight} ({inBasinCount:N0} in-basin cells, {areaSqMi:F2} sq mi) | " +
            $"originElev={spawnElevM:F1} m, bankfullQ={target.TotalBankfullRunoffM3PerSec} | " +
            $"elev=[{minElev:F1}, {maxElev:F1}] m, regolith=[{minReg:F2}, {maxReg:F2}] m, " +
            $"windDrift=[{minDrift:F2}, {maxDrift:F2}], maxCanopy={maxCanopy:F2}, maxLAI={maxLai:F2}");

        Assert.Equal(target.InBasinCellCount, inBasinCount);
        Assert.True(maxElev - minElev > 100.0, $"Expected genuine alpine relief (>100 m), got {maxElev - minElev:F1} m");
        // Verify genuine Winstral windward scour (<0.90) & leeward shelter (>1.05) on the spawn sub-basin,
        // and strong alpine leeward cornice drift (>1.10) on the highest-relief alpine sub-basin in the partition.
        double alpineMaxDrift = maxDrift;
        if (alpineMaxDrift <= 1.10)
        {
            UnifiedSubBasinDescriptor? highBasin = null;
            double bestMaxElev = maxElev;
            foreach (UnifiedSubBasinDescriptor sb in part.SubBasins)
            {
                double e = sb.MaxElevAslMeters.Meters().ToDisplayDouble();
                if (e > bestMaxElev)
                {
                    bestMaxElev = e;
                    highBasin = sb;
                }
            }
            if (highBasin is not null)
            {
                UnifiedBasinStaticGrid highGrid = UnifiedWatershedPartition.BuildStatic2mBasinGrid(voronoi, terrainField.Geology, highBasin);
                for (int i = 0; i < highGrid.Cells.Length; i++)
                {
                    if (!highGrid.Cells[i].InBasin) continue;
                    double d = highGrid.Cells[i].WindDriftMultFrac.ToDisplayDouble();
                    if (d > alpineMaxDrift) alpineMaxDrift = d;
                }
            }
        }
        Assert.True(minDrift < 0.90 && maxDrift > 1.05 && alpineMaxDrift > 1.10,
            $"Expected genuine Winstral windward scour (<0.90) & leeward drift (spawn>1.05, alpine>1.10), got spawn=[{minDrift:F2}, {maxDrift:F2}], alpineMax={alpineMaxDrift:F2}");
        Assert.True(swWarmPart.Elapsed.TotalMilliseconds < 1000.0,
            $"Warm PartitionAroundSpawn took {swWarmPart.Elapsed.TotalMilliseconds:F1} ms (expected < 1000 ms; target < 500 ms)");
        Assert.True(swColdBuild.Elapsed.TotalMilliseconds < 1500.0,
            $"Cold BuildStatic2mBasinGrid(TerrainField) took {swColdBuild.Elapsed.TotalMilliseconds:F1} ms (expected < 1500 ms; must not trigger synchronous Stage B solves)");
        Assert.True(swWarmBuild.Elapsed.TotalMilliseconds < 1000.0,
            $"Warm BuildStatic2mBasinGrid(TerrainField) took {swWarmBuild.Elapsed.TotalMilliseconds:F1} ms (expected < 1000 ms; target < 800 ms)");
        Assert.True(totalWarmMs < 2500.0,
            $"Total warm PartitionAroundSpawn + BuildStatic2mBasinGrid took {totalWarmMs:F1} ms (expected < 2500 ms)");

        // Verify cold, warm, and direct (Voronoi, Geology) builds are bit-identical
        for (int i = 0; i < grid.Cells.Length; i += 97)
        {
            Assert.Equal(coldGrid.Cells[i].ElevAslMeters, grid.Cells[i].ElevAslMeters);
            Assert.Equal(coldGrid.Cells[i].RegolithDepthMeters, grid.Cells[i].RegolithDepthMeters);
            Assert.Equal(directGrid.Cells[i].ElevAslMeters, grid.Cells[i].ElevAslMeters);
            Assert.Equal(directGrid.Cells[i].RegolithDepthMeters, grid.Cells[i].RegolithDepthMeters);
            Assert.Equal(directGrid.Cells[i].WindDriftMultFrac, grid.Cells[i].WindDriftMultFrac);
        }
    }

    [Fact]
    public void SubBasinMouthHydrograph_InterpolatesWrapsAndClampsAccurately()
    {
        var id = UnifiedSubBasinId.FromPourPoint(12, -34);
        Assert.True(id.IsValid);
        Assert.True(UnifiedSubBasinId.FromPourPoint(0, 0).IsValid);

        var hydro = new SubBasinMouthHydrograph(id, capacityMinutes: 10);
        Assert.False(hydro.HasSamples);
        Assert.Equal(0.0, hydro.SampleOutflow(WorldTimeSeconds.Seconds(60.0)).CubicMetersPerSec().ToDisplayDouble(), 12);

        // Record minutes 5, 6, and 8 (minute 7 should be filled conservatively with minute 6 value)
        hydro.RecordOutflow(WorldTimeSeconds.Seconds(5 * 60.0), DischargeM3PerSec.M3PerSec(Fraction.Of(2.0)));
        hydro.RecordOutflow(WorldTimeSeconds.Seconds(6 * 60.0), DischargeM3PerSec.M3PerSec(Fraction.Of(4.0)));
        hydro.RecordOutflow(WorldTimeSeconds.Seconds(8 * 60.0), DischargeM3PerSec.M3PerSec(Fraction.Of(8.0)));

        // Clamp before earliest (minute 0 -> 2.0 m^3/s)
        Assert.Equal(2.0, hydro.SampleOutflow(WorldTimeSeconds.Seconds(0.0)).CubicMetersPerSec().ToDisplayDouble(), 9);
        // Linear interpolation between earliest minute 5 (2.0) and minute 6 (4.0) at 5.5 min -> 3.0 m^3/s
        Assert.Equal(3.0, hydro.SampleOutflow(WorldTimeSeconds.Seconds(5.5 * 60.0)).CubicMetersPerSec().ToDisplayDouble(), 9);
        // Conservative gap fill at minute 7 -> 4.0 m^3/s, and linear interp at 7.5 min -> 6.0 m^3/s
        Assert.Equal(4.0, hydro.SampleOutflow(WorldTimeSeconds.Seconds(7.0 * 60.0)).CubicMetersPerSec().ToDisplayDouble(), 9);
        Assert.Equal(6.0, hydro.SampleOutflow(WorldTimeSeconds.Seconds(7.5 * 60.0)).CubicMetersPerSec().ToDisplayDouble(), 9);
        // Clamp past latest (minute 12 -> 8.0 m^3/s)
        Assert.Equal(8.0, hydro.SampleOutflow(WorldTimeSeconds.Seconds(12.0 * 60.0)).CubicMetersPerSec().ToDisplayDouble(), 9);

        // Wrap ring buffer beyond 10-minute capacity (minutes 9..20)
        for (int m = 9; m <= 20; m++)
            hydro.RecordOutflow(WorldTimeSeconds.Seconds(m * 60.0), DischargeM3PerSec.M3PerSec(Fraction.Of(m)));

        Assert.Equal(10, hydro.SampleCount);
        Assert.Equal(11 * 60.0, hydro.EarliestTimeSec.Seconds().ToDisplayDouble(), 9);
        Assert.Equal(20 * 60.0, hydro.LatestTimeSec.Seconds().ToDisplayDouble(), 9);
        Assert.Equal(11.0, hydro.SampleOutflow(WorldTimeSeconds.Seconds(5.0 * 60.0)).CubicMetersPerSec().ToDisplayDouble(), 9);
        Assert.Equal(15.25, hydro.SampleOutflow(WorldTimeSeconds.Seconds(15.25 * 60.0)).CubicMetersPerSec().ToDisplayDouble(), 9);
        Assert.Equal(20.0, hydro.SampleOutflow(WorldTimeSeconds.Seconds(99.0 * 60.0)).CubicMetersPerSec().ToDisplayDouble(), 9);
    }

    [Fact]
    public void TerrainField_Unified2mHydrologyBridge_Routes2mQueriesAndTerrainDeltas()
    {
        TerrainField terrain = TestTerrainCache.CreateWithCachedStageB(20260412);

        // Two points 18 m (~60 ft) apart inside the SAME centered L3 (54 m) cell (0, 0) [-27, +27)
        Meter dryX = Meter.Create(-9.0);
        Meter dryZ = Meter.Zero;
        Meter wetX = Meter.Create(9.0);
        Meter wetZ = Meter.Zero;
        Assert.Equal(WorldGrid.WorldToCoord(WorldGridLevel.L3, dryX), WorldGrid.WorldToCoord(WorldGridLevel.L3, wetX));
        Meter outsideX = Meter.Create(5000.0);
        Meter outsideZ = Meter.Create(5000.0);

        // 1. Detached fallback behavior
        Assert.Null(terrain.Unified2mHydrology);
        Assert.False(terrain.TrySampleUnified2mSurfaceWater(dryX, dryZ, out _, out _, out _, out _));
        Assert.False(terrain.TrySampleUnified2mClimateSummary(dryX, dryZ, out _));
        double fallbackDrySat = terrain.SampleSoilSaturationFrac(dryX, dryZ).ToDisplayDouble();
        double fallbackAuthSat = terrain.SampleAuthoritative2mSoilSaturationFrac(dryX, dryZ).ToDisplayDouble();
        Assert.InRange(fallbackDrySat, 0.0, 1.0);
        Assert.Equal(fallbackDrySat, fallbackAuthSat, 9);

        // 2. Attach authoritative 2 m source BEFORE lazy Ecohydrology initialization
        int revBeforeAttach = terrain.WaterStageRevision;
        var source = new StubUnified2mHydrologySource(dryX, dryZ, wetX, wetZ);
        terrain.AttachUnified2mHydrology(source);
        Assert.Same(source, terrain.Unified2mHydrology);
        Assert.True(terrain.WaterStageRevision > revBeforeAttach);

        // Verify lazy Ecohydrology getter automatically binds both 2 m providers
        Assert.NotNull(terrain.Ecohydrology.Local2mSoilSaturationProvider);
        Assert.NotNull(terrain.Ecohydrology.ClimateSummary2mProvider);
        Assert.Equal(0.14, terrain.Ecohydrology.Local2mSoilSaturationProvider!(dryX, dryZ).ToDisplayDouble(), 9);
        Assert.Equal(0.91, terrain.Ecohydrology.Local2mSoilSaturationProvider!(wetX, wetZ).ToDisplayDouble(), 9);
        Assert.Equal(0.82, terrain.Ecohydrology.ClimateSummary2mProvider!(wetX, wetZ).MeanGrowingSeasonSoilSatFrac.ToDisplayDouble(), 9);

        // Verify distinct 2 m soil saturation inside same L3 (54 m) container
        Assert.Equal(0.14, terrain.SampleSoilSaturationFrac(dryX, dryZ).ToDisplayDouble(), 9);
        Assert.Equal(0.91, terrain.SampleSoilSaturationFrac(wetX, wetZ).ToDisplayDouble(), 9);
        Assert.Equal(0.14, terrain.SampleAuthoritative2mSoilSaturationFrac(dryX, dryZ).ToDisplayDouble(), 9);
        Assert.Equal(0.91, terrain.SampleAuthoritative2mSoilSaturationFrac(wetX, wetZ).ToDisplayDouble(), 9);

        // Verify distinct 2 m snow SWE
        Assert.True(terrain.TrySampleWatershedSnowSweMeters(dryX, dryZ, out Meter drySwe));
        Assert.True(terrain.TrySampleWatershedSnowSweMeters(wetX, wetZ, out Meter wetSwe));
        Assert.Equal(0.0, drySwe.Meters().ToDisplayDouble(), 9);
        Assert.Equal(0.38, wetSwe.Meters().ToDisplayDouble(), 9);

        // Verify 2 m surface water depth, velocity & direction
        Assert.True(terrain.TrySampleUnified2mSurfaceWater(
            wetX, wetZ,
            out Meter wetDepth, out SpeedMps wetSpeed, out Fraction dirX, out Fraction dirZ));
        Assert.Equal(0.24, wetDepth.Meters().ToDisplayDouble(), 9);
        Assert.Equal(0.65, wetSpeed.Mps().ToDisplayDouble(), 9);
        Assert.Equal(0.6, dirX.ToDisplayDouble(), 9);
        Assert.Equal(0.8, dirZ.ToDisplayDouble(), 9);

        // Verify 2 m climate summary
        Assert.True(terrain.TrySampleUnified2mClimateSummary(wetX, wetZ, out UnifiedCell2mClimateSummary wetClim));
        Assert.Equal(0.82, wetClim.MeanGrowingSeasonSoilSatFrac.ToDisplayDouble(), 9);
        Assert.Equal(0.12, wetClim.StandingWaterFrac.ToDisplayDouble(), 9);

        // Verify out-of-bounds cell cleanly falls back when source returns false
        Assert.False(terrain.TrySampleUnified2mSurfaceWater(outsideX, outsideZ, out _, out _, out _, out _));
        Assert.InRange(terrain.SampleSoilSaturationFrac(outsideX, outsideZ).ToDisplayDouble(), 0.0, 1.0);

        // Verify 2 m terrain delta forwarding + WaterStageRevision bump
        int revBeforeDelta = terrain.WaterStageRevision;
        terrain.ApplyUnifiedTerrainDelta2m(wetX, wetZ, Meter.Create(-0.45));
        Assert.Equal(1, source.DeltaCount);
        Assert.Equal(wetX, source.LastDeltaX);
        Assert.Equal(wetZ, source.LastDeltaZ);
        Assert.Equal(-0.45, source.LastDeltaElev.Meters().ToDisplayDouble(), 9);
        Assert.True(terrain.WaterStageRevision > revBeforeDelta);

        // 3. Detach restores full fallback cleanly and clears both Ecohydrology 2 m providers
        terrain.AttachUnified2mHydrology(null);
        Assert.Null(terrain.Unified2mHydrology);
        Assert.Null(terrain.Ecohydrology.Local2mSoilSaturationProvider);
        Assert.Null(terrain.Ecohydrology.ClimateSummary2mProvider);
        Assert.False(terrain.TrySampleUnified2mSurfaceWater(wetX, wetZ, out _, out _, out _, out _));
        Assert.Equal(fallbackDrySat, terrain.SampleSoilSaturationFrac(dryX, dryZ).ToDisplayDouble(), 9);

        // 4. Re-attaching after Ecohydrology is already initialized immediately rebinds both providers
        terrain.AttachUnified2mHydrology(source);
        Assert.NotNull(terrain.Ecohydrology.Local2mSoilSaturationProvider);
        Assert.NotNull(terrain.Ecohydrology.ClimateSummary2mProvider);
        Assert.Equal(0.91, terrain.Ecohydrology.Local2mSoilSaturationProvider!(wetX, wetZ).ToDisplayDouble(), 9);
        terrain.AttachUnified2mHydrology(null);
        Assert.Null(terrain.Ecohydrology.Local2mSoilSaturationProvider);
        Assert.Null(terrain.Ecohydrology.ClimateSummary2mProvider);
    }

    private sealed class StubUnified2mHydrologySource : IUnified2mHydrologySource
    {
        private readonly Meter _dryX, _dryZ, _wetX, _wetZ;
        public int DeltaCount { get; private set; }
        public Meter LastDeltaX { get; private set; }
        public Meter LastDeltaZ { get; private set; }
        public Meter LastDeltaElev { get; private set; }

        public StubUnified2mHydrologySource(Meter dryX, Meter dryZ, Meter wetX, Meter wetZ)
        {
            _dryX = dryX; _dryZ = dryZ; _wetX = wetX; _wetZ = wetZ;
        }

        public bool TrySampleAt(
            Meter xMeters, Meter zMeters,
            out Meter snowSweMeters, out Fraction soilSaturationFrac,
            out Meter surfaceDepthMeters, out SpeedMps flowSpeedMps,
            out Fraction flowDirXFrac, out Fraction flowDirZFrac)
        {
            if (xMeters == _dryX && zMeters == _dryZ)
            {
                snowSweMeters = Meter.Zero;
                soilSaturationFrac = Fraction.Of(0.14);
                surfaceDepthMeters = Meter.Zero;
                flowSpeedMps = SpeedMps.Zero;
                flowDirXFrac = Fraction.Zero;
                flowDirZFrac = Fraction.Zero;
                return true;
            }
            if (xMeters == _wetX && zMeters == _wetZ)
            {
                snowSweMeters = Meter.Create(0.38);
                soilSaturationFrac = Fraction.Of(0.91);
                surfaceDepthMeters = Meter.Create(0.24);
                flowSpeedMps = SpeedMps.Mps(Fraction.Of(0.65));
                flowDirXFrac = Fraction.Of(0.6);
                flowDirZFrac = Fraction.Of(0.8);
                return true;
            }
            snowSweMeters = Meter.Zero;
            soilSaturationFrac = Fraction.Zero;
            surfaceDepthMeters = Meter.Zero;
            flowSpeedMps = SpeedMps.Zero;
            flowDirXFrac = Fraction.Zero;
            flowDirZFrac = Fraction.Zero;
            return false;
        }

        public bool TrySampleSurfaceStageAt(Meter xMeters, Meter zMeters, out Meter waterSurfaceAslMeters)
        {
            waterSurfaceAslMeters = Meter.Zero;
            return false;
        }

        public bool TrySampleClimateSummary(Meter xMeters, Meter zMeters, out UnifiedCell2mClimateSummary summary)
        {
            if (xMeters == _wetX && zMeters == _wetZ)
            {
                summary = new UnifiedCell2mClimateSummary(
                    Fraction.Of(0.82), Fraction.Of(0.58), Fraction.Of(0.45), Fraction.Of(0.12));
                return true;
            }
            summary = default;
            return false;
        }

        public void ApplyTerrainDelta2m(Meter xMeters, Meter zMeters, Meter deltaElevMeters)
        {
            DeltaCount++;
            LastDeltaX = xMeters;
            LastDeltaZ = zMeters;
            LastDeltaElev = deltaElevMeters;
        }
    }

    private sealed class MutablePatchUnified2mSource : IUnified2mHydrologySource
    {
        private readonly double _cx, _cz, _halfRadiusM;
        public bool IsWet { get; set; }
        public Meter DepthMeters { get; set; } = Meter.Create(0.26);
        public SpeedMps SpeedMpsVal { get; set; } = SpeedMps.Mps(Fraction.Of(0.55));
        /// <summary>Bed elevation ASL at a point; the patch reports a flat water stage = bed(center) + depth.</summary>
        public Func<Meter, Meter, Meter>? BedAslProvider { get; set; }

        public MutablePatchUnified2mSource(Meter centerX, Meter centerZ, double halfRadiusM)
        {
            _cx = centerX.Meters().ToDisplayDouble();
            _cz = centerZ.Meters().ToDisplayDouble();
            _halfRadiusM = halfRadiusM;
        }

        public bool TrySampleSurfaceStageAt(Meter xMeters, Meter zMeters, out Meter waterSurfaceAslMeters)
        {
            waterSurfaceAslMeters = Meter.Zero;
            double dx = Math.Abs(xMeters.Meters().ToDisplayDouble() - _cx);
            double dz = Math.Abs(zMeters.Meters().ToDisplayDouble() - _cz);
            if (!IsWet || BedAslProvider is null || dx > _halfRadiusM || dz > _halfRadiusM)
                return false;
            waterSurfaceAslMeters = BedAslProvider(Meter.Create(_cx), Meter.Create(_cz)) + DepthMeters;
            return true;
        }

        public bool TrySampleAt(
            Meter xMeters, Meter zMeters,
            out Meter snowSweMeters, out Fraction soilSaturationFrac,
            out Meter surfaceDepthMeters, out SpeedMps flowSpeedMps,
            out Fraction flowDirXFrac, out Fraction flowDirZFrac)
        {
            double dx = Math.Abs(xMeters.Meters().ToDisplayDouble() - _cx);
            double dz = Math.Abs(zMeters.Meters().ToDisplayDouble() - _cz);
            if (dx <= _halfRadiusM && dz <= _halfRadiusM)
            {
                snowSweMeters = Meter.Zero;
                soilSaturationFrac = IsWet ? Fraction.Of(0.95) : Fraction.Of(0.20);
                surfaceDepthMeters = IsWet ? DepthMeters : Meter.Zero;
                flowSpeedMps = IsWet ? SpeedMpsVal : SpeedMps.Zero;
                flowDirXFrac = IsWet ? Fraction.Of(0.6) : Fraction.Zero;
                flowDirZFrac = IsWet ? Fraction.Of(0.8) : Fraction.Zero;
                return true;
            }
            snowSweMeters = Meter.Zero;
            soilSaturationFrac = Fraction.Zero;
            surfaceDepthMeters = Meter.Zero;
            flowSpeedMps = SpeedMps.Zero;
            flowDirXFrac = Fraction.Zero;
            flowDirZFrac = Fraction.Zero;
            return false;
        }

        public bool TrySampleClimateSummary(Meter xMeters, Meter zMeters, out UnifiedCell2mClimateSummary summary)
        {
            summary = default;
            return false;
        }

        public void ApplyTerrainDelta2m(Meter xMeters, Meter zMeters, Meter deltaElevMeters) { }
    }

    [Fact]
    public void Unified2mHydrologySource_NewlyFormedWetCell_SurfacesThroughWaterAtAndWakesDynamicWaterBlock()
    {
        TerrainField terrain = TestTerrainCache.CreateWithCachedStageB(20260412);

        // Locate a genuinely dry upland site clear of any static creek or lake.
        Meter dryX = Meter.Create(112.0);
        Meter dryZ = Meter.Create(112.0);
        bool foundDry = false;
        for (int z = -200; z <= 200 && !foundDry; z += 16)
        {
            for (int x = -200; x <= 200 && !foundDry; x += 16)
            {
                Meter mx = Meter.Create(x + 8.0);
                Meter mz = Meter.Create(z + 8.0);
                bool allDry = true;
                for (int oz = -8; oz <= 8 && allDry; oz += 4)
                {
                    for (int ox = -8; ox <= 8 && allDry; ox += 4)
                    {
                        if (terrain.SampleStaticWater(mx + Meter.Create(ox), mz + Meter.Create(oz)).WaterDepthMeters > Meter.Create(0.001))
                            allDry = false;
                    }
                }
                if (allDry)
                {
                    dryX = mx;
                    dryZ = mz;
                    foundDry = true;
                }
            }
        }
        Assert.True(foundDry, "Expected a dry 16x16 m upland patch within [-200..200]^2.");

        // 1. Attach live 2 m hydrology source initially reporting dry -> WaterAt is dry, block stays unallocated.
        var source = new MutablePatchUnified2mSource(dryX, dryZ, halfRadiusM: 4.5)
        {
            IsWet = false,
            BedAslProvider = (x, z) => terrain.ElevationAt(x, z) + terrain.ValleyDatumAslMeters,
        };
        terrain.AttachUnified2mHydrology(source);
        Assert.False(terrain.WaterAt(dryX, dryZ).IsSubmerged);
        terrain.DynamicWater.UpdateFocus(dryX, dryZ, Meter.Create(10.0), WorldGrid.L3Meters);
        Assert.False(terrain.DynamicWater.TrySampleDynamic(dryX, dryZ, out _));

        // 2. New 2 m runoff/ponding forms at (dryX, dryZ) and notifies TerrainField -> WaterAt immediately surfaces
        //    the wet 2 m cell and DynamicWaterField wakes & warm-seeds the covering 16 m block!
        source.IsWet = true;
        terrain.AttachUnified2mHydrology(source);

        WaterSample farLiveWater = terrain.WaterAt(dryX, dryZ);
        Assert.True(farLiveWater.IsSubmerged, "Newly formed 2 m wet cell must surface through TerrainField.WaterAt.");
        Assert.InRange(farLiveWater.WaterDepthMeters.Meters().ToDisplayDouble(), 0.20, 0.30);
        Assert.True(farLiveWater.CurrentSpeedMps > SpeedMps.Mps(Fraction.Of(0.40)));

        terrain.DynamicWater.UpdateFocus(dryX, dryZ, Meter.Create(10.0), WorldGrid.L3Meters);
        Assert.True(terrain.DynamicWater.HasActiveBlocks,
            "DynamicWaterField must wake an active block covering a newly formed 2 m wet cell.");
        Assert.True(terrain.DynamicWater.TrySampleDynamic(dryX, dryZ, out DynamicWaterSample dynBeforeStep));
        Assert.True(dynBeforeStep.WaterDepthMeters > Meter.Create(0.10),
            $"Expected woken DynamicWater block to seed depth > 0.10 m from 2 m source, got {dynBeforeStep.WaterDepthMeters}.");

        terrain.DynamicWater.Step(Second.Create(0.05));
        WaterSample postStepWater = terrain.WaterAt(dryX, dryZ);
        Assert.True(postStepWater.IsSubmerged && postStepWater.WaterDepthMeters > Meter.Create(0.05));
    }
}
