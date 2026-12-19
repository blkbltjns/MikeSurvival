using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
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

    [Fact]
    public void L7_ContainsExactlyTheReverseClosure_IncludingExcursionsReturningToTheCore()
    {
        using var terrain = new TerrainField(20260412);
        StageBCoverageManager coverage = terrain.StageBCoverage;
        UnifiedWatershedPartitionResult p = coverage.GetCanonicalSurvey(0, 0);
        var owner = new Dictionary<(long X, long Z), UnifiedSubBasinDescriptor>();
        foreach (UnifiedSubBasinDescriptor domain in p.SubBasins)
        {
            foreach ((long Ix, long Iz) key in domain.InteriorL3Cells)
                owner.Add(key, domain);
            (long X, long Z)? next = p.Ground.Receiver(domain.PourPointL3Ix, domain.PourPointL3Iz);
            Assert.Equal((domain.PourPointL3Ix + domain.OutletStepX, domain.PourPointL3Iz + domain.OutletStepZ), next);
            Assert.False(p.TryGetOutlet(next!.Value.X, next.Value.Z, out _));
        }

        // Walk every receiver path directly to the survey perimeter. This
        // oracle uses neither flood order, label propagation nor reverse edges.
        long coreHalfExtent = WorldGrid.L3PerL7Axis / 2;
        bool InCore(long x, long z) => Math.Abs(x) <= coreHalfExtent && Math.Abs(z) <= coreHalfExtent;
        int core = 0, outside = 0, returns = 0;
        for (int z = -67; z <= 67; z++)
        for (int x = -67; x <= 67; x++)
        {
            (long X, long Z)? last = null, step = (x, z);
            while (step is { } here)
            {
                if (InCore(here.X, here.Z)) last = here;
                step = p.Ground.Receiver(here.X, here.Z);
            }
            Assert.Equal(last.HasValue, p.TryGetOutlet(x, z, out (long X, long Z) label));
            Assert.Equal(last.HasValue, owner.TryGetValue((x, z), out UnifiedSubBasinDescriptor? actual));
            Assert.Equal(last.HasValue, p.TryGetSubBasinAtL3(x, z, out UnifiedSubBasinDescriptor? resolved));
            Assert.Same(actual, resolved);
            if (!last.HasValue) continue;
            Assert.Equal(last.Value, label);
            Assert.Equal(last.Value, (actual!.PourPointL3Ix, actual.PourPointL3Iz));
            if (InCore(x, z))
            {
                core++;
                (long X, long Z) receiver = p.Ground.Receiver(x, z)!.Value;
                if (!InCore(receiver.X, receiver.Z) && (x, z) != label) returns++;
            }
            else
            {
                outside++;
            }
        }

        long l3CellsPerL7 = (long)WorldGrid.L3PerL7Axis * WorldGrid.L3PerL7Axis;
        double l3AreaM2 = WorldGrid.L3AreaM2.SquareMeters().ToDisplayDouble();
        Assert.Equal(l3CellsPerL7, core);
        Assert.True(returns > 0);
        Assert.True(outside > 0);
        Assert.Equal((core + outside) * l3AreaM2, p.FullWatershedAreaM2.SquareMeters().ToDisplayDouble());
        Assert.True(p.SubBasins.Count > 1);
        Assert.Same(p, coverage.GetCanonicalSurvey(coreHalfExtent, -coreHalfExtent));
        Assert.Same(owner[(0, 0)], p.TargetSubBasin);

        // Follow the downstream receiver path from the spawn basin's pour point to the first exterior
        // cell outside the reverse closure; that exterior outlet must strictly contain (0, 0).
        (long X, long Z) exteriorOutlet = p.Ground.Receiver(
            p.TargetSubBasin.PourPointL3Ix, p.TargetSubBasin.PourPointL3Iz)!.Value;
        while (p.Ground.Receiver(exteriorOutlet.X, exteriorOutlet.Z) is { } downstream
               && Math.Abs(downstream.X) <= 67 && Math.Abs(downstream.Z) <= 67)
        {
            exteriorOutlet = downstream;
        }
        Assert.False(p.TryGetOutlet(exteriorOutlet.X, exteriorOutlet.Z, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => p.Exterior(exteriorOutlet.X, exteriorOutlet.Z));
        UnifiedSubBasinDescriptor fixedSurvey = p.WatershedAtOutlet(exteriorOutlet.X, exteriorOutlet.Z);
        Assert.Contains((0L, 0L), fixedSurvey.InteriorL3Cells);
        Assert.True(fixedSurvey.InBasinCellCount > p.TargetSubBasin.InBasinCellCount);
        Assert.Equal(0, coverage.CachedSubBasinCount);
    }

    [Fact]
    public void L7_BoxAcrossBorderKeepsEachSectorsOwnOutletAndPagesInEitherDiscoveryOrder()
    {
        using var terrain = new TerrainField(20260412);
        StageBCoverageManager stage = terrain.StageBCoverage;
        long westEdgeL3 = WorldGrid.L3PerL7Axis / 2;
        long eastEdgeL3 = westEdgeL3 + 1;
        UnifiedWatershedPartitionResult east = stage.GetCanonicalSurvey(eastEdgeL3, 0);
        UnifiedWatershedPartitionResult west = stage.GetCanonicalSurvey(westEdgeL3, 0);

        Meter borderXMeters = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, westEdgeL3);
        UnifiedWatershedPartitionResult span = UnifiedWatershedPartition.PartitionCoverageBox(
            terrain.VoronoiTerrain,
            borderXMeters - Meter.Create(1.0),
            borderXMeters + Meter.Create(1.0),
            Meter.Zero,
            Meter.Zero);

        Assert.Equal(2, span.SubBasins.Count);
        Assert.NotEqual(west.Exterior(westEdgeL3, 0), east.Exterior(eastEdgeL3, 0));
        foreach (var (x, sector) in new[] { (westEdgeL3, west), (eastEdgeL3, east) })
        {
            UnifiedSubBasinDescriptor expected = sector.WatershedAt(x, 0);
            Assert.True(span.TryGetSubBasinAtL3(x, 0, out UnifiedSubBasinDescriptor? found));
            Assert.Equal(expected.Id, found!.Id);
            Assert.Equal(expected.InteriorL3Cells, found.InteriorL3Cells);
            Assert.Equal(expected.OutletSillAslMeters, found.OutletSillAslMeters);
            Assert.Equal(expected.Id, span.WatershedAt(x, 0).Id);
            Assert.Equal(
                WorldGrid.ParentCoord(x, WorldGrid.LevelsL7ToL3),
                WorldGrid.ParentCoord(found.PourPointL3Ix, WorldGrid.LevelsL7ToL3));
        }
        Assert.Equal(0, stage.CachedSubBasinCount);
    }

    [Theory]
    [InlineData(20260412)]
    [InlineData(1337)]
    [InlineData(42)]
    public void PartitionAroundSpawn_ConservesArea_HasZeroUpslopeEdges_ZeroSideLeaks_AndFitsStorageExtent(int seed)
    {
        using var voronoi = new VoronoiRockiesTerrain(seed);
        var sw = Stopwatch.StartNew();
        UnifiedWatershedPartitionResult result = UnifiedWatershedPartition.PartitionAroundSpawn(voronoi);
        sw.Stop();

        double totalSqMi = result.FullWatershedAreaM2.SquareMeters().ToDisplayDouble() / 2_589_988.110336;
        double areaErrM2 = result.AreaConservationErrorM2.SquareMeters().ToDisplayDouble();

        _output.WriteLine(
            $"Seed={seed}: subBasins={result.SubBasins.Count}, totalArea={totalSqMi:F2} sq mi, " +
            $"areaErr={areaErrM2:E3} m^2, " +
            $"upslopeEdges={result.UpslopeEdgeCount}, sideLeaks={result.SideLeakCount}, " +
            $"maxStorageRectangleCells={result.MaxDenseBBox2mCells:N0}, " +
            $"target={result.TargetSubBasin.GridWidth}x{result.TargetSubBasin.GridHeight}, " +
            $"elapsed={sw.ElapsedMilliseconds} ms");

        Assert.Equal(WorldGrid.L0PerL3Axis, UnifiedWatershedConstants.L0PerL3Axis);
        Assert.True(areaErrM2 < 1e-6, $"Area conservation error must be ~0, got {areaErrM2:E3} m^2");
        Assert.Equal(0, result.UpslopeEdgeCount);
        Assert.Equal(0, result.SideLeakCount);

        UnifiedSubBasinDescriptor target = Assert.Single(result.SubBasins);
        Assert.Equal(result.TargetSubBasin, target);
        Assert.InRange(result.MaxDenseBBox2mCells, 1L, (long)int.MaxValue);

        Assert.True(target.Id.IsValid);
        Assert.True(target.GridWidth > 0 && target.GridWidth % UnifiedWatershedConstants.TileSize == 0,
            $"GridWidth {target.GridWidth} must be a positive multiple of TileSize ({UnifiedWatershedConstants.TileSize})");
        Assert.True(target.GridHeight > 0 && target.GridHeight % UnifiedWatershedConstants.TileSize == 0,
            $"GridHeight {target.GridHeight} must be a positive multiple of TileSize ({UnifiedWatershedConstants.TileSize})");
        Assert.InRange(target.PourPointCellX, 0, target.GridWidth - 1);
        Assert.InRange(target.PourPointCellZ, 0, target.GridHeight - 1);
        Assert.True(target.InBasinCellCount > 0 && target.InBasinCellCount <= target.TotalGridCellCount);
        double localAreaM2 = target.DrainageAreaM2.SquareMeters().ToDisplayDouble();
        Assert.True(localAreaM2 > 0.0);
        Assert.True(target.TotalBankfullRunoffM3PerSec > DischargeM3PerSec.Zero,
            $"Expected positive conserved TotalBankfullRunoffM3PerSec for sub-basin {target.Id}, got {target.TotalBankfullRunoffM3PerSec}.");
        Assert.True(target.MinElevAslMeters <= target.PourPointElevAslMeters + Meter.Create(1e-3));
        Assert.True(target.PourPointElevAslMeters <= target.MaxElevAslMeters + Meter.Create(1e-3));
        Assert.Single(target.OutflowCells);
        Assert.NotNull(target.OutletSillAslMeters);
        Assert.True(Math.Abs(localAreaM2 - result.FullWatershedAreaM2.SquareMeters().ToDisplayDouble()) < 1e-3);
    }

    [Theory]
    [InlineData(20260412)]
    [InlineData(1337)]
    [InlineData(42)]
    public void PartitionAroundSpawn_IsBitIdenticalAcrossIndependentRuns(int seed)
    {
        using var voronoiA = new VoronoiRockiesTerrain(seed);
        using var voronoiB = new VoronoiRockiesTerrain(seed);
        UnifiedWatershedPartitionResult runA = UnifiedWatershedPartition.PartitionAroundSpawn(voronoiA);
        UnifiedWatershedPartitionResult runB = UnifiedWatershedPartition.PartitionAroundSpawn(voronoiB);

        Assert.Equal(runA.SubBasins.Count, runB.SubBasins.Count);
        Assert.Equal(runA.TargetSubBasin.Id, runB.TargetSubBasin.Id);
        Assert.Equal(runA.FullWatershedAreaM2, runB.FullWatershedAreaM2);
        Assert.Equal(runA.MaxDenseBBox2mCells, runB.MaxDenseBBox2mCells);

        for (int i = 0; i < runA.SubBasins.Count; i++)
        {
            UnifiedSubBasinDescriptor a = runA.SubBasins[i];
            UnifiedSubBasinDescriptor b = runB.SubBasins[i];
            Assert.Equal(a.Id, b.Id);
            Assert.Equal(a.InteriorL3Cells, b.InteriorL3Cells);
            Assert.Equal(a.OriginXMeters, b.OriginXMeters);
            Assert.Equal(a.OriginZMeters, b.OriginZMeters);
            Assert.Equal(a.GridWidth, b.GridWidth);
            Assert.Equal(a.GridHeight, b.GridHeight);
            Assert.Equal(a.DrainageAreaM2, b.DrainageAreaM2);
            Assert.Equal(a.InBasinCellCount, b.InBasinCellCount);
            Assert.Equal(a.PourPointCellX, b.PourPointCellX);
            Assert.Equal(a.PourPointCellZ, b.PourPointCellZ);
            Assert.Equal(a.OutletSillAslMeters, b.OutletSillAslMeters);
        }
    }

    [Fact]
    public void BuildStatic2mBasinGrid_IsFastColdAndWarm_AndPhysicallyValid_ForSurveyedHeadwater()
    {
        const int seed = 20260412;
        using var terrainField = new TerrainField(seed);
        VoronoiRockiesTerrain voronoi = terrainField.VoronoiTerrain;

        // 1. Cold PartitionAroundSpawn + dynamic discovery of a medium-sized surveyed headwater (~100k..1.2M 2 m cells)
        var swColdPart = Stopwatch.StartNew();
        UnifiedWatershedPartitionResult part = UnifiedWatershedPartition.PartitionAroundSpawn(terrainField);
        swColdPart.Stop();

        UnifiedSubBasinDescriptor target = DiscoverSurveyedHeadwater(terrainField.StageBCoverage, part);
        long outletIx = target.PourPointL3Ix;
        long outletIz = target.PourPointL3Iz;

        var swColdBuild = Stopwatch.StartNew();
        UnifiedBasinStaticGrid coldGrid = UnifiedWatershedPartition.BuildStatic2mBasinGrid(terrainField, target);
        swColdBuild.Stop();

        // 2. Warm PartitionAroundSpawn + warm BuildStatic2mBasinGrid (must not trigger any Stage B basin solves)
        var swWarmPart = Stopwatch.StartNew();
        UnifiedWatershedPartitionResult warmPart = UnifiedWatershedPartition.PartitionAroundSpawn(terrainField);
        swWarmPart.Stop();

        var swWarmBuild = Stopwatch.StartNew();
        UnifiedBasinStaticGrid grid = UnifiedWatershedPartition.BuildStatic2mBasinGrid(terrainField, target);
        swWarmBuild.Stop();

        UnifiedBasinStaticGrid directGrid = UnifiedWatershedPartition.BuildStatic2mBasinGrid(voronoi, terrainField.Geology, target);

        double areaSqMi = target.DrainageAreaM2.SquareMeters().ToDisplayDouble() / 2_589_988.110336;
        double msPerSqMi = swWarmBuild.Elapsed.TotalMilliseconds / Math.Max(0.01, areaSqMi);
        double totalWarmMs = swWarmPart.Elapsed.TotalMilliseconds + swWarmBuild.Elapsed.TotalMilliseconds;

        Assert.Equal(target.Id, terrainField.StageBCoverage.GetCanonicalSurvey(outletIx, outletIz).WatershedAtOutlet(outletIx, outletIz).Id);
        Assert.Equal(target.GridWidth * target.GridHeight, grid.Cells.Length);
        Assert.Equal(coldGrid.Cells.Length, grid.Cells.Length);

        long inBasinCount = 0;
        double minElev = double.PositiveInfinity, maxElev = double.NegativeInfinity;
        double minReg = double.PositiveInfinity, maxReg = double.NegativeInfinity;
        double maxCanopy = 0.0, maxLai = 0.0;
        LeafAreaIndex oneLai = LeafAreaIndex.Of(1.0);

        for (int i = 0; i < grid.Cells.Length; i++)
        {
            UnifiedCell2mStatic c = grid.Cells[i];
            Assert.Equal(coldGrid.Cells[i], c);
            Assert.Equal(directGrid.Cells[i], c);
            if (!c.InBasin) continue;
            inBasinCount++;

            double elev = c.ElevAslMeters.Meters().ToDisplayDouble();
            double reg = c.RegolithDepthMeters.Meters().ToDisplayDouble();
            double nx = c.NormalXFrac.ToDisplayDouble();
            double ny = c.NormalYFrac.ToDisplayDouble();
            double nz = c.NormalZFrac.ToDisplayDouble();
            double nLen = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            double canopy = c.CanopyShadeFrac.ToDisplayDouble();
            double snowPass = c.CanopySnowPassFrac.ToDisplayDouble();
            double lai = (c.TreeLai / oneLai).ToDisplayDouble();
            double rootM = c.RootDepthMeters.Meters().ToDisplayDouble();

            Assert.InRange(elev, 2000.0, 5000.0);
            Assert.True(reg >= 0.0 && !double.IsNaN(reg));
            Assert.InRange(nLen, 0.9999, 1.0001);
            Assert.True(ny > 0.0);
            Assert.InRange(canopy, 0.0, 1.0);
            Assert.InRange(snowPass, 0.55 - 1e-6, 1.0 + 1e-6);
            Assert.True(lai >= 0.0);
            Assert.True(rootM >= 0.0 && rootM <= reg + 1e-6);

            if (elev < minElev) minElev = elev;
            if (elev > maxElev) maxElev = elev;
            if (reg < minReg) minReg = reg;
            if (reg > maxReg) maxReg = reg;
            if (canopy > maxCanopy) maxCanopy = canopy;
            if (lai > maxLai) maxLai = lai;
        }

        UnifiedCell2mStatic outletCell = grid.Cells[Assert.Single(target.OutflowCells)];
        Assert.True(outletCell.InBasin);
        double outletElevM = outletCell.ElevAslMeters.Meters().ToDisplayDouble();
        Assert.InRange(outletElevM, minElev - 1e-3, maxElev + 1e-3);

        _output.WriteLine(
            $"PartitionAroundSpawn: cold={swColdPart.Elapsed.TotalMilliseconds:F1} ms, warm={swWarmPart.Elapsed.TotalMilliseconds:F1} ms | " +
            $"BuildStatic2mBasinGrid: cold={swColdBuild.Elapsed.TotalMilliseconds:F1} ms, warm={swWarmBuild.Elapsed.TotalMilliseconds:F1} ms ({msPerSqMi:F1} ms/sq mi), " +
            $"totalWarm={totalWarmMs:F1} ms | {target.GridWidth}x{target.GridHeight} ({inBasinCount:N0} in-basin cells, {areaSqMi:F2} sq mi) | " +
            $"outlet=({outletIx},{outletIz}) elev={outletElevM:F1} m, bankfullQ={target.TotalBankfullRunoffM3PerSec} | " +
            $"elev=[{minElev:F1}, {maxElev:F1}] m, regolith=[{minReg:F2}, {maxReg:F2}] m, " +
            $"maxCanopy={maxCanopy:F2}, maxLAI={maxLai:F2}");

        Assert.Equal(target.InBasinCellCount, inBasinCount);
        Assert.True(maxElev - minElev > 100.0, $"Headwater relief {maxElev - minElev:F1} m");
        Assert.Equal(0, terrainField.StageBCoverage.CachedSubBasinCount);
    }

    [Fact]
    public void Watershed_ContainsAllContributorsAndOneExteriorFace()
    {
        using var terrain = new TerrainField(20260412);
        UnifiedWatershedPartitionResult survey = UnifiedWatershedPartition.PartitionAroundSpawn(terrain);
        UnifiedSubBasinDescriptor domain = survey.WatershedAt(0, 0);
        (long X, long Z) exterior = survey.Exterior(0, 0);

        Assert.Equal(exterior, (domain.PourPointL3Ix, domain.PourPointL3Iz));
        Assert.Equal(1, Math.Abs(domain.OutletStepX) + Math.Abs(domain.OutletStepZ));
        Assert.Equal(WorldGrid.L0Meters, domain.OutletControlDistanceMeters);
        Assert.Single(domain.OutflowCells);
        Assert.Equal(domain.InteriorL3Cells.Length * (long)StageBL3Container.CellCount, domain.InBasinCellCount);

        HashSet<(long Ix, long Iz)> covered = domain.InteriorL3Cells.ToHashSet();
        Assert.Equal(covered.Count, domain.InteriorL3Cells.Length);
        Assert.Contains((0L, 0L), covered);
        Assert.DoesNotContain((exterior.X + domain.OutletStepX, exterior.Z + domain.OutletStepZ), covered);
        Assert.All(covered, cell => Assert.Equal(exterior, survey.Exterior(cell.Ix, cell.Iz)));
    }

    [Fact]
    public void Confluence_SharesOnePhysicalDomainRegardlessOfTheDiscoveryPoint()
    {
        using var terrain = new TerrainField(20260412);
        UnifiedWatershedPartitionResult survey = UnifiedWatershedPartition.PartitionAroundSpawn(terrain);
        UnifiedSubBasinDescriptor first = survey.WatershedAt(0, 0);
        (long Ix, long Iz) farthest = first.InteriorL3Cells.MaxBy(c => c.Ix * c.Ix + c.Iz * c.Iz);
        Assert.NotEqual((0L, 0L), farthest);

        UnifiedSubBasinDescriptor second = survey.WatershedAt(farthest.Ix, farthest.Iz);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal(first.OutletSillAslMeters, second.OutletSillAslMeters);
        Assert.Equal(first.InteriorL3Cells, second.InteriorL3Cells);
        Assert.Equal(first.DrainageAreaM2, second.DrainageAreaM2);
        Assert.Equal(
            DischargeM3PerSec.FromRunoff(StageBPhysicsConstants.FormativeRunoffRateMps, first.DrainageAreaM2),
            first.TotalBankfullRunoffM3PerSec);
    }

    private static UnifiedSubBasinDescriptor DiscoverSurveyedHeadwater(
        StageBCoverageManager stage,
        UnifiedWatershedPartitionResult spawnPart)
    {
        const long targetCellCount = 500_000L;
        UnifiedSubBasinDescriptor? best = null;
        long bestDiff = long.MaxValue;

        void Consider(UnifiedSubBasinDescriptor candidate)
        {
            if (candidate.InBasinCellCount < 50_000L || candidate.InBasinCellCount > 1_500_000L)
                return;
            long diff = Math.Abs(candidate.InBasinCellCount - targetCellCount);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                best = candidate;
            }
        }

        foreach (UnifiedSubBasinDescriptor b in spawnPart.SubBasins)
            Consider(b);

        foreach ((int sx, int sz) in new[] { (0, 0), (1, 0), (-1, 0), (0, 1), (0, -1) })
        {
            UnifiedWatershedPartitionResult survey = stage.GetCanonicalSurvey(
                sx * WorldGrid.L3PerL7Axis,
                sz * WorldGrid.L3PerL7Axis);
            foreach (UnifiedSubBasinDescriptor b in survey.SubBasins)
                Consider(b);
        }

        if (best is not null)
            return best;

        // Fall back to the largest sub-basin in the origin canonical survey if all are outside [50k, 1.5M].
        UnifiedWatershedPartitionResult originSurvey = stage.GetCanonicalSurvey(0, 0);
        return originSurvey.SubBasins.OrderByDescending(b => b.InBasinCellCount).First();
    }
}
