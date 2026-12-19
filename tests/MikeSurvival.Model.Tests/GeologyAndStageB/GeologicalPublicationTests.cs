using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class GeologicalPublicationTests
{
    private const int PageSide = StageBL3Container.SideL0;
    private const int PageCellCount = StageBL3Container.CellCount;

    private static (UnifiedSubBasinDescriptor West, UnifiedSubBasinDescriptor East) FindAdjacentSinglePagePair(
        TerrainField terrain,
        StageBCoverageManager stage)
    {
        // Discover two adjacent single-page border watersheds in the same L7 sector whose exterior
        // outlet faces remain exterior when merged, and where West's pour-point cell splits discharge
        // between its exterior sill and a lower in-basin neighbor inside the combined 2-page domain.
        for (long sz = -2; sz <= 2; sz++)
        for (long sx = -2; sx <= 2; sx++)
        {
            var survey = stage.GetCanonicalSurvey(sx * WorldGrid.L3PerL7Axis, sz * WorldGrid.L3PerL7Axis);
            var singlePages = new Dictionary<(long Ix, long Iz), UnifiedSubBasinDescriptor>();
            foreach (var b in survey.SubBasins)
            {
                if (b.InteriorL3Cells.Length == 1 && b.OutletFaces.Count == 1)
                    singlePages[b.InteriorL3Cells[0]] = b;
            }

            foreach (var ((ix, iz), west) in singlePages.OrderBy(k => k.Key.Iz).ThenBy(k => k.Key.Ix))
            {
                if (!singlePages.TryGetValue((ix + 1, iz), out var east))
                    continue;
                if (west.OutletStepX == 1 || east.OutletStepX == -1)
                    continue;
                if (west.OutletSillAslMeters is not Meter westSill || westSill >= west.PourPointElevAslMeters)
                    continue;
                if (east.OutletSillAslMeters is not Meter eastSill || eastSill >= east.PourPointElevAslMeters)
                    continue;

                // Confirm West's pour-point 2 m cell has at least one strictly lower 8-neighbor inside [west, east]
                // so runoff genuinely splits between the exterior outlet face and the interior domain.
                Meter px = west.CellCenterWorldXMeters(west.PourPointCellX);
                Meter pz = west.CellCenterWorldZMeters(west.PourPointCellZ);
                Meter pElev = terrain.VoronoiTerrain.SampleElevationAslMeters(px, pz);
                Meter minX = WorldGrid.CoordMinMeters(WorldGridLevel.L3, ix);
                Meter maxX = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, ix + 1);
                Meter minZ = WorldGrid.CoordMinMeters(WorldGridLevel.L3, iz);
                Meter maxZ = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, iz);
                bool hasLowerInteriorNeighbor = false;
                for (int dz = -1; dz <= 1 && !hasLowerInteriorNeighbor; dz++)
                for (int dx = -1; dx <= 1 && !hasLowerInteriorNeighbor; dx++)
                {
                    if (dx == 0 && dz == 0) continue;
                    Meter nx = px + WorldGrid.L0Meters * Fraction.Of(dx);
                    Meter nz = pz + WorldGrid.L0Meters * Fraction.Of(dz);
                    if (nx < minX || nx >= maxX || nz < minZ || nz >= maxZ) continue;
                    if (terrain.VoronoiTerrain.SampleElevationAslMeters(nx, nz) < pElev)
                        hasLowerInteriorNeighbor = true;
                }
                if (hasLowerInteriorNeighbor)
                    return (west, east);
            }
        }
        throw new InvalidOperationException("No adjacent single-page border watersheds with split discharge found.");
    }

    private static (UnifiedWatershedPartitionResult Sector, UnifiedSubBasinDescriptor Basin) FindCompactBasinWithExternalContributor(
        StageBCoverageManager stage,
        UnifiedSubBasinId excludeId)
    {
        UnifiedWatershedPartitionResult? bestSector = null;
        UnifiedSubBasinDescriptor? bestBasin = null;
        for (long sz = -2; sz <= 2; sz++)
        for (long sx = -2; sx <= 2; sx++)
        {
            var sector = stage.GetCanonicalSurvey(sx * WorldGrid.L3PerL7Axis, sz * WorldGrid.L3PerL7Axis);
            foreach (var b in sector.SubBasins)
            {
                if (b.Id == excludeId || b.InteriorL3Cells.Length < 2 || b.InteriorL3Cells.Length > 120)
                    continue;
                if (!b.InteriorL3Cells.Any(p => !StageBCoverageManager.OwnsPublicPage(b, p.Ix, p.Iz)))
                    continue;
                if (bestBasin is null || b.InteriorL3Cells.Length < bestBasin.InteriorL3Cells.Length)
                {
                    bestSector = sector;
                    bestBasin = b;
                }
            }
        }
        return bestSector is not null && bestBasin is not null
            ? (bestSector, bestBasin)
            : throw new InvalidOperationException("No compact sub-basin with an external contributor found.");
    }

    [Fact]
    public void TwoSurveyedExits_ShareSoilAndRunoff_AndInternalContactsCannotExport()
    {
        using var terrain = new TerrainField(20260412);
        var stage = terrain.StageBCoverage;
        var (a, b) = FindAdjacentSinglePagePair(terrain, stage);
        var west = Assert.Single(a.InteriorL3Cells);
        var east = Assert.Single(b.InteriorL3Cells);
        Assert.Equal((west.Ix + 1, west.Iz), east);

        const int tileSize = GpuStageBCompute.TileSize;
        int w = ((4 * PageSide + tileSize - 1) / tileSize) * tileSize; // 112
        int h = ((3 * PageSide + tileSize - 1) / tileSize) * tileSize; // 96
        long x0 = west.Ix - 1, z0 = west.Iz - 1;
        int Cell(UnifiedSubBasinDescriptor d) => checked((int)(d.PourPointCellX + PageSide * (d.OriginL3Ix - x0)
            + w * (d.PourPointCellZ + PageSide * (d.OriginL3Iz - z0))));
        var exitA = Assert.Single(a.OutletFaces) with { LogicalCell = Cell(a) };
        var exitB = Assert.Single(b.OutletFaces) with { LogicalCell = Cell(b) };

        // Pick an interior contact cell on the shared West/East L3 seam distinct from exitA.
        int contactRow = 13;
        while (2 * PageSide - 1 + (PageSide + contactRow) * w == exitA.LogicalCell)
            contactRow = (contactRow + 1) % PageSide;
        var contact = new UnifiedOutletFace(
            2 * PageSide - 1 + (PageSide + contactRow) * w,
            1, 0,
            terrain.VoronoiTerrain.SampleElevationAslMeters(
                WorldGrid.CoordMinMeters(WorldGridLevel.L3, east.Ix) + Meter.Create(1),
                WorldGrid.CoordMinMeters(WorldGridLevel.L3, east.Iz) + Meter.Create(2 * contactRow + 1)),
            WorldGrid.L0Meters);
        var area = WorldGrid.L3AreaM2 * Fraction.Of(2);
        UnifiedSubBasinDescriptor Domain(params UnifiedOutletFace[] faces) => new(
            a.Id,
            new UnifiedSubBasinGridBounds(
                WorldGrid.CoordMinMeters(WorldGridLevel.L3, x0),
                WorldGrid.CoordMinMeters(WorldGridLevel.L3, z0),
                w, h, WorldGrid.L0Meters),
            area,
            2L * PageCellCount,
            Cell(a) % w,
            Cell(a) / w,
            Meter.Min(a.MinElevAslMeters, b.MinElevAslMeters),
            Meter.Max(a.MaxElevAslMeters, b.MaxElevAslMeters),
            a.PourPointElevAslMeters,
            faces,
            new UnifiedSubBasinL3Extent(
                west.Ix, east.Ix, west.Iz, east.Iz,
                x0, z0, west.Ix, west.Iz, [west, east]),
            a.TotalBankfullRunoffM3PerSec + b.TotalBankfullRunoffM3PerSec);

        Assert.Throws<ArgumentException>(() => Domain(exitA, exitA with { StepX = 1, StepZ = 0 }));
        GpuStageBCompute gpu = TestTerrainCache.GetSharedGpuStageB();
        StageBSubBasinOutput Solve(UnifiedSubBasinDescriptor d) =>
            gpu.SolveSubBasin(new StageBSubBasinInput(d, terrain.VoronoiTerrain, terrain.Geology, terrain.ValleyDatumAslMeters));
        Assert.Throws<ArgumentException>(() => Solve(Domain(contact)));
        var one = Solve(a);
        var two = Solve(b);
        var combined = Solve(Domain(exitB, contact, exitA));
        var replay = Solve(Domain(exitA, exitB));
        Assert.Equal(combined.BankfullDischargeM3PerSec, replay.BankfullDischargeM3PerSec);
        Assert.Equal(combined.SurfaceElevLocalMeters, replay.SurfaceElevLocalMeters);
        Assert.Equal(2, combined.OutletResults.Count);
        Assert.DoesNotContain(combined.OutletResults, x => x.Face == contact);
        var split = Assert.Single(combined.OutletResults, x => x.Face == exitA);
        var through = combined.BankfullDischargeM3PerSec[Cell(a)];
        Assert.True(split.FinalOutflowM3PerSec > DischargeM3PerSec.Zero && split.FinalOutflowM3PerSec < through);
        Assert.True(through < combined.PourPointBankfullOutflowM3PerSec);
        double qM3PerSec = combined.OutletResults.Sum(c => c.FinalOutflowM3PerSec.CubicMetersPerSec().ToDisplayDouble());
        double totalM3PerSec = combined.PourPointBankfullOutflowM3PerSec.CubicMetersPerSec().ToDisplayDouble();
        Assert.InRange(Math.Abs(qM3PerSec - totalM3PerSec), 0.0, totalM3PerSec * 1e-6);

        Meter Height(StageBSubBasinOutput data, long page, int x, int z) => data.SurfaceElevLocalMeters[
            (int)((west.Iz - data.Basin.OriginL3Iz) * PageSide + z) * data.GridWidth + (int)((page - data.Basin.OriginL3Ix) * PageSide + x)];
        double MedianJumpMeters(StageBSubBasinOutput left, StageBSubBasinOutput right) =>
            Enumerable.Range(0, PageSide).Select(z => Math.Abs((Height(left, west.Ix, PageSide - 1, z) - Height(right, east.Ix, 0, z))
                .Meters().ToDisplayDouble())).Order().ElementAt(PageSide / 2);
        // Both halves are low-energy hillslopes. Exchange smooths the artificial
        // stock discontinuity without exporting sediment through the controls.
        Assert.True(MedianJumpMeters(combined, combined) < MedianJumpMeters(one, two) / 2.0);
        Assert.All(combined.SedimentExportVolumesM3, v => Assert.Equal(VolumeM3.Zero, v));
        Assert.Throws<ArgumentException>(() => stage.GetWatershedSurface(combined.Basin));
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void LastCoreExit_PublishesOnlyItsCoreAndRetainsTheOutsideContributor()
    {
        using var terrain = new TerrainField(20260412);
        var stage = terrain.StageBCoverage;
        var partition = stage.GetCanonicalSurvey(0, 0);
        var large = partition.WatershedAt(0, 0);
        Assert.True(large.InteriorL3Cells.Length >= 10);
        Assert.Equal((long)large.InteriorL3Cells.Length * PageCellCount, large.InBasinCellCount);
        Assert.Equal(1, Math.Abs(large.OutletStepX) + Math.Abs(large.OutletStepZ));

        var (sector, basin) = FindCompactBasinWithExternalContributor(stage, excludeId: large.Id);
        var externalContributors = basin.InteriorL3Cells
            .Where(p => !StageBCoverageManager.OwnsPublicPage(basin, p.Ix, p.Iz))
            .ToArray();
        int ownedCoreCount = basin.InteriorL3Cells.Length - externalContributors.Length;
        Assert.True(ownedCoreCount >= 1 && externalContributors.Length >= 1);
        var contributor = externalContributors[0];
        Assert.Equal((basin.PourPointL3Ix, basin.PourPointL3Iz), sector.Exterior(contributor.Ix, contributor.Iz));

        // The immediate downstream cell across the physical sector exit cannot drain back into the sector.
        long outsideX = basin.PourPointL3Ix + basin.OutletStepX;
        long outsideZ = basin.PourPointL3Iz + basin.OutletStepZ;
        Assert.False(sector.TryGetOutlet(outsideX, outsideZ, out _));

        // An internal sub-catchment outlet (not a sector exit) and a descriptor carrying an explicit PublicationSector
        // must both be rejected by GetWatershedSurface without populating the cache.
        var internalCell = large.InteriorL3Cells.First(p =>
            StageBCoverageManager.OwnsPublicPage(large, p.Ix, p.Iz)
            && (p.Ix != large.PourPointL3Ix || p.Iz != large.PourPointL3Iz));
        Assert.Throws<ArgumentException>(() => stage.GetWatershedSurface(
            partition.WatershedAtOutlet(internalCell.Ix, internalCell.Iz)));
        long basinSectorX = WorldGrid.ParentCoord(basin.PourPointL3Ix, WorldGrid.LevelsL7ToL3);
        long basinSectorZ = WorldGrid.ParentCoord(basin.PourPointL3Iz, WorldGrid.LevelsL7ToL3);
        Assert.Throws<ArgumentException>(() => stage.GetWatershedSurface(basin.ForPublicationIn(basinSectorX, basinSectorZ)));
        Assert.Equal(0, stage.CachedSubBasinCount);

        foreach (var domain in new[] { basin, large })
        {
            // Measure the lowest paired sill along the actual exit face using
            // the immediately adjacent 2 m receiver across the edge.
            int sx = domain.OutletStepX, sz = domain.OutletStepZ;
            Meter x0 = WorldGrid.CoordMinMeters(WorldGridLevel.L3, domain.PourPointL3Ix);
            Meter z0 = WorldGrid.CoordMinMeters(WorldGridLevel.L3, domain.PourPointL3Iz);
            var control = Enumerable.Range(0, PageSide).Select(k =>
            {
                int lx = sx == 0 ? k : (sx < 0 ? 0 : PageSide - 1);
                int lz = sz == 0 ? k : (sz < 0 ? 0 : PageSide - 1);
                var x = x0 + Meter.Create(2 * lx + 1);
                var z = z0 + Meter.Create(2 * lz + 1);
                var inside = terrain.VoronoiTerrain.SampleElevationAslMeters(x, z);
                var outside = terrain.VoronoiTerrain.SampleElevationAslMeters(
                    x + WorldGrid.L0Meters * Fraction.Of(sx), z + WorldGrid.L0Meters * Fraction.Of(sz));
                return (x, z, inside, outside);
            }).OrderBy(p => Meter.Max(p.inside, p.outside).Meters().ToDisplayDouble()).First();
            Assert.Equal(control.x, domain.CellCenterWorldXMeters(domain.PourPointCellX));
            Assert.Equal(control.z, domain.CellCenterWorldZMeters(domain.PourPointCellZ));
            Assert.Equal(control.inside, domain.PourPointElevAslMeters);
            Assert.Equal(control.outside, domain.OutletSillAslMeters);
            Assert.Equal(WorldGrid.L0Meters, domain.OutletControlDistanceMeters);
        }

        // Dedicated GpuStageBCompute so LastGeologicOutflowM3PerSec reflects strictly this basin solve.
        using var gpu = new GpuStageBCompute();
        terrain.AttachStageBCompute(gpu);
        int commits = 0;
        stage.SubBasinCommitted += _ => Interlocked.Increment(ref commits);
        var status = terrain.EnsureStageBActiveSubBasinAround(
            basin.CellCenterWorldXMeters(basin.PourPointCellX), basin.CellCenterWorldZMeters(basin.PourPointCellZ));
        Assert.True(status.IsActiveWatershedSolved);
        Assert.Equal(sector.SubBasins.Count, status.TotalL7Count);
        Assert.Equal(1, status.SolvedL7Count);
        var solution = stage.GetWatershedSurface(basin);
        double expectedOutflowM3PerSec = DischargeM3PerSec.FromRunoff(
            StageBPhysicsConstants.FormativeRunoffRateMps,
            WorldGrid.L3AreaM2 * Fraction.Of(basin.InteriorL3Cells.Length)).CubicMetersPerSec().ToDisplayDouble();
        Assert.InRange(
            Math.Abs(gpu.LastGeologicOutflowM3PerSec.CubicMetersPerSec().ToDisplayDouble() - expectedOutflowM3PerSec),
            0.0, expectedOutflowM3PerSec * 1e-5);
        Assert.Equal(ownedCoreCount, stage.CachedL3ContainerCount);
        Assert.False(stage.TryGetL3Container(contributor.Ix, contributor.Iz, out _));
        Assert.False(stage.TryGetL3Container(outsideX, outsideZ, out _));
        Assert.True(stage.TryGetL3Container(basin.PourPointL3Ix, basin.PourPointL3Iz, out var core));
        Assert.Equal(basin.Id, core!.SourceBasinId);
        Assert.Throws<ArgumentException>(() => solution.ReadPage!(basin.PourPointL3Ix, basin.PourPointL3Iz, large.Id));
        var external = solution.ReadPage!(contributor.Ix, contributor.Iz, basin.Id);
        // Force GC to verify the solved sub-basin publication stays alive through the cache without holding transient buffers.
        GC.Collect();
        Assert.True(stage.TryGetSolvedSubBasin(basin.Id, out var dense));
        Assert.Equal(basin.InBasinCellCount, dense!.InBasinMask.LongCount(v => v));
        Assert.Equal(solution.SedimentExportVolumesM3, dense.SedimentExportVolumesM3);
        var route = UnifiedWatershedPartition.BuildRoutingGrid(terrain, basin);
        int start = Array.IndexOf(basin.InteriorL3Cells, contributor) * PageCellCount;
        Assert.Equal(external.SurfaceElevLocalMeters[0] + terrain.ValleyDatumAslMeters, route.GetCell(start).ElevAslMeters);
        var rectangle = UnifiedWatershedPartition.BuildStatic2mBasinGrid(terrain, basin);
        Assert.Equal(route.GetCell(start), rectangle.GetCell(route.Logical(start)));
        Assert.Equal(1, commits);
        Assert.Equal(1, stage.CachedSubBasinCount);
        Assert.False(stage.TryGetL3Container(contributor.Ix, contributor.Iz, out _));
    }

    [Fact]
    public void WholeSurveyEviction_KeepsOutstandingReaderAndRebuildsExactCore()
    {
        using var terrain = new TerrainField(20260412);
        using var stage = new StageBCoverageManager(terrain.VoronoiTerrain, terrain.Geology,
            terrain.ValleyDatumAslMeters, maxCachedSubBasins: 1);
        stage.AttachGpuCompute(TestTerrainCache.GetSharedGpuStageB());

        // Discover two distinct single-page basins in one canonical L7 sector.
        UnifiedSubBasinDescriptor? a = null, b = null;
        for (long sz = -2; sz <= 2 && b is null; sz++)
        for (long sx = -2; sx <= 2 && b is null; sx++)
        {
            var survey = stage.GetCanonicalSurvey(sx * WorldGrid.L3PerL7Axis, sz * WorldGrid.L3PerL7Axis);
            var singles = survey.SubBasins.Where(d => d.InteriorL3Cells.Length == 1).Take(2).ToArray();
            if (singles.Length == 2)
            {
                a = singles[0];
                b = singles[1];
            }
        }
        Assert.NotNull(a);
        Assert.NotNull(b);
        var pageA = Assert.Single(a!.InteriorL3Cells);
        var pageB = Assert.Single(b!.InteriorL3Cells);

        var outstanding = stage.GetWatershedSurface(a);
        stage.GetWatershedSurface(b);
        Assert.False(stage.IsSubBasinSolved(a.Id));
        Assert.False(stage.TryGetL3Container(pageA.Ix, pageA.Iz, out _));
        Assert.True(stage.TryGetL3Container(pageB.Ix, pageB.Iz, out _));
        // Force GC to prove an outstanding page reader retains its backing storage after LRU eviction.
        GC.Collect();
        var retained = outstanding.ReadPage!(pageA.Ix, pageA.Iz, a.Id);
        var replay = stage.GetWatershedSurface(a);
        Assert.NotSame(outstanding, replay);
        Assert.True(stage.TryGetL3Container(pageA.Ix, pageA.Iz, out var rebuilt));
        Assert.Equal(retained.SurfaceElevLocalMeters, rebuilt!.SurfaceElevLocalMeters);
        Assert.Equal(retained.RegolithDepthMeters, rebuilt.RegolithDepthMeters);
        Assert.Equal(retained.BankfullDischargeM3PerSec, rebuilt.BankfullDischargeM3PerSec);
        Assert.Equal(outstanding.SedimentExportVolumesM3, replay.SedimentExportVolumesM3);
        Assert.False(stage.IsSubBasinSolved(b.Id));
        Assert.Equal(1, stage.CachedL3ContainerCount);
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void GeologicalPublication_ConcurrentReadersRetainExactTerrainAfterSolverDisposal()
    {
        using var terrain = new TerrainField(20260412);
        var partition = terrain.StageBCoverage.GetL7SubBasins(
            Meter.Zero, Meter.Zero, out _, out _);
        // Select a compact multi-page surveyed basin from sector (0, 0) for managed vs mapped parity testing.
        var survey = partition.SubBasins
            .Where(d => d.InteriorL3Cells.Length is >= 2 and <= 64)
            .OrderBy(d => d.InteriorL3Cells.Length)
            .First();

        StageBSubBasinOutput Solve(bool map)
        {
            // Dedicated GpuStageBCompute so we explicitly verify published pages survive solver disposal.
            using var gpu = new GpuStageBCompute { ExerciseMappedGeology = map };
            var (output, command) = Submit(gpu);
            // A published solve must permit collection of the completed
            // command's private input while the worker and pages remain live.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.False(command.IsAlive);
            GC.KeepAlive(gpu);
            return output;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        (StageBSubBasinOutput, WeakReference) Submit(GpuStageBCompute gpu)
        {
            var input = new StageBSubBasinInput(survey, terrain.VoronoiTerrain, terrain.Geology,
                terrain.ValleyDatumAslMeters) { PublishPages = true };
            return (gpu.SolveSubBasin(input), new WeakReference(input));
        }

        var managed = Solve(false);
        var mapped = Solve(true);
        Assert.Equal(managed.SedimentExportVolumesM3, mapped.SedimentExportVolumesM3);
        Assert.Equal(managed.SedimentExportSizesMeters, mapped.SedimentExportSizesMeters);
        Assert.True(mapped.PourPointBankfullOutflowM3PerSec > DischargeM3PerSec.Zero);
        Assert.Throws<InvalidOperationException>(() => mapped.ReadPage!(
            survey.OriginL3Ix - 1, survey.OriginL3Iz, survey.Id));

        int pageCount = survey.InteriorL3Cells.Length;
        Assert.True(pageCount > 1);
        Parallel.For(0, pageCount * 2, i =>
        {
            var (x, z) = survey.InteriorL3Cells[i < pageCount ? i : 2 * pageCount - i - 1];
            var a = managed.ReadPage!(x, z, survey.Id);
            var b = mapped.ReadPage!(x, z, survey.Id);
            Assert.Equal(a.SurfaceElevLocalMeters, b.SurfaceElevLocalMeters);
            Assert.Equal(a.RegolithDepthMeters, b.RegolithDepthMeters);
            Assert.Equal(a.GrainD50Meters, b.GrainD50Meters);
            Assert.Equal(a.BedrockErodibilityFactor, b.BedrockErodibilityFactor);
            Assert.Equal(a.FractureWeaknessFrac, b.FractureWeaknessFrac);
            Assert.Equal(a.BankfullDischargeM3PerSec, b.BankfullDischargeM3PerSec);
            Assert.Equal(a.BedCarveMeters, b.BedCarveMeters);
            Assert.Equal(a.Rocks.Select(r => r.Block.Id), b.Rocks.Select(r => r.Block.Id));
            Assert.Equal(a.Columns.Patches.Count, b.Columns.Patches.Count);
            foreach (var (cell, left) in a.Columns.Patches)
            {
                var right = b.Columns.Patches[cell];
                Assert.Equal(left.Side, right.Side);
                for (int j = 0; j < left.Side * left.Side; ++j) Assert.Equal(left[j], right[j]);
            }
        });
    }
}
