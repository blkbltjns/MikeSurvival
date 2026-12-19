using Xunit.Abstractions;

namespace MikeSurvival.Model.Tests;

public sealed class RockEvolutionUnitTests
{
    [Fact]
    public void JointIntervals_AtInteriorPointsHaveLengthWeightedResidence()
    {
        // Independent structural realizations at the same interior location.
        // Sum of two exponential(1.8 m) gaps follows Gamma(shape=2, scale=1.8 m):
        // E[L] = 3.6 m, P(L < 1.8 m) = 1 - 2/e, E[V] = 3.6^3 = 46.656 m^3.
        const int sampleCount = 50_000;
        double spanSumMeters = 0.0, widthSumMeters = 0.0, thicknessSumMeters = 0.0, volumeSumM3 = 0.0;
        int shortGapCount = 0;
        for (int seed = 0; seed < sampleCount; seed++)
        {
            var block = JointBlock.At(seed, Meter.Create(-251), Meter.Create(37), Fraction.Zero);
            spanSumMeters += block.LengthMeters.Meters().ToDisplayDouble();
            widthSumMeters += block.WidthMeters.Meters().ToDisplayDouble();
            thicknessSumMeters += block.ThicknessMeters.Meters().ToDisplayDouble();
            volumeSumM3 += block.VolumeM3.CubicMeters().ToDisplayDouble();
            if (block.ThicknessMeters < Meter.Create(1.8)) shortGapCount++;
        }
        Assert.InRange((spanSumMeters + widthSumMeters) / (2.0 * sampleCount), 3.54, 3.66);
        Assert.InRange(thicknessSumMeters / sampleCount, 3.54, 3.66);
        Assert.InRange(Math.Abs((double)shortGapCount / sampleCount - (1.0 - 2.0 / Math.E)), 0.0, 0.012);
        Assert.InRange(volumeSumM3 / sampleCount, 44.8, 48.6);
    }

    [Fact]
    public void BurialPreventsEntrainment_UntilScour_ThenThePulseCrossesAPageBoundary()
    {
        // A five percent stream. A fresh panel is covered by sediment
        // during the first competent flood and uncovered for the next one.
        using var terrain = new TerrainField(20260412);
        const int pageSide = StageBL3Container.SideL0, width = 2 * pageSide;
        var area = WorldGrid.L3AreaM2 * Fraction.Of(2);
        // Three intact joint prisms at one source. Search neighboring
        // structural panels for a real block that fits in a 2 m footprint.
        JointBlock Fabric(int x) => JointBlock.At(terrain.Geology.Seed,
            Meter.Create(2 * x + 1), Meter.Create(pageSide), Fraction.Zero);
        int location = Enumerable.Range(0, 4096).First(x => x % pageSide < pageSide - 1 &&
            Fabric(x).VolumeM3 >= VolumeM3.CubicMeters(0.02) && Fabric(x).VolumeM3 < VolumeM3.CubicMeters(1));
        const int first = 13 * width, last = first + width - 1;
        int source = first + location % pageSide;
        var basin = new UnifiedSubBasinDescriptor(
            UnifiedSubBasinId.FromRaw(1),
            new UnifiedSubBasinGridBounds(
                Meter.Create(2 * (location - location % pageSide)),
                Meter.Zero,
                width,
                pageSide,
                WorldGrid.L0Meters),
            area,
            width * pageSide,
            width - 1,
            13,
            Meter.Create(3000),
            Meter.Create(3006),
            Meter.Create(3000),
            [UnifiedOutletFace.FreeDrain(last)]);
        var input = new StageBSubBasinInput(basin, terrain.VoronoiTerrain, terrain.Geology, terrain.ValleyDatumAslMeters);
        VolumeM3 supplyVolumeM3 = Fabric(location).VolumeM3 * Fraction.Of(3);
        var release = new RockHistory.Panel(source, supplyVolumeM3 / WorldGrid.L0AreaM2, Fraction.Zero);
        var pulse = Enumerable.Range(first, width).ToDictionary(i => i,
            i => new RockHistory.Edge(i == last ? -1 : i + 1, Meter.Create(0.1))); // 2 m deep
        var quiet = new Dictionary<int, RockHistory.Edge>();
        RockInventory Route(bool reachesOutlet)
        {
            var history = new RockHistory(input, i => i >= 0 && i < width * pageSide);
            Meter Bed(int i) => Meter.Create(606.0 - (i % width) * 0.1);
            for (int step = 0; step < StageBPhysicsConstants.ErosionSteps; step++)
            {
                var flow = step == 1 || step == 2 ? pulse : quiet;
                if (!reachesOutlet && step == 2)
                    flow = pulse.Where(pair => pair.Key < first + pageSide + 1).ToDictionary(pair => pair.Key, pair => pair.Value);
                history.Advance(step, step == 0 ? [release] : [], flow,
                    i => Bed(i) + Meter.Create(step == 1 ? 0.3 : 0.0));
            }
            return history.Finish(Bed);
        }

        var escaped = Route(true);
        Assert.Equal(3, escaped.BouldersReleased);
        Assert.Equal(3, escaped.BouldersExported);
        Assert.True(escaped.ExportedVolumeM3 > VolumeM3.Zero);
        Assert.Equal(escaped.ExportedVolumeM3, escaped.BoulderExportVolumesM3[2]);
        Assert.Equal(0.0, escaped.DepositedVolumeM3.CubicMeters().ToDisplayDouble());
        Assert.Equal(supplyVolumeM3.CubicMeters().ToDisplayDouble(),
            (escaped.MatrixVolumeM3 + escaped.ExportedVolumeM3).CubicMeters().ToDisplayDouble(), 10);

        var receiver = Route(false);
        Assert.Equal(0.0, receiver.ExportedVolumeM3.CubicMeters().ToDisplayDouble());
        Assert.Equal(supplyVolumeM3.CubicMeters().ToDisplayDouble(),
            (receiver.DepositedVolumeM3 + receiver.MatrixVolumeM3).CubicMeters().ToDisplayDouble(), 10);
        var deposits = receiver.At(1, 0);
        Assert.NotEmpty(deposits);
        foreach (var p in deposits)
        {
            Assert.True(p.History.HasFlag(RockTransport.Bedload));
            Assert.Equal(0, p.ReleaseStep);
            Assert.Equal((first + pageSide + 1 - source) * 2, p.TravelMeters.Meters().ToDisplayDouble(), 8);
        }
    }

    [Fact]
    public void BedLoweringAndRedeposition_OnlyDetachedPanelsEnterTheRockBudget()
    {
        using var terrain = new TerrainField(20260412);
        const int pageSide = StageBL3Container.SideL0;
        const int cellCount = StageBL3Container.CellCount;
        var basin = new UnifiedSubBasinDescriptor(
            UnifiedSubBasinId.FromRaw(1),
            new UnifiedSubBasinGridBounds(Meter.Zero, Meter.Zero, pageSide, pageSide, WorldGrid.L0Meters),
            WorldGrid.L3AreaM2,
            cellCount,
            pageSide - 1,
            13,
            Meter.Create(3000),
            Meter.Create(3006),
            Meter.Create(3000),
            [UnifiedOutletFace.FreeDrain(13 * pageSide + pageSide - 1)]);
        var input = new StageBSubBasinInput(basin, terrain.VoronoiTerrain, terrain.Geology, terrain.ValleyDatumAslMeters);
        var history = new RockHistory(input, i => (uint)i < cellCount);
        var dry = new Dictionary<int, RockHistory.Edge>();
        var panel = new RockHistory.Panel(365, Meter.Create(2e-7), Fraction.Zero);
        // Continuum loss at every point. A thin panel at one refined face
        // contributes to the solid budget even below geometric rounding precision.
        for (int step = 0; step < StageBPhysicsConstants.ErosionSteps; step++)
            history.Advance(step, step == 0 ? [panel] : [], dry, _ => Meter.Create(605.0 - 0.1 * step));
        var inventory = history.Finish(_ => Meter.Create(604.0));
        Assert.Equal(8e-7, inventory.ReleasedVolumeM3.CubicMeters().ToDisplayDouble(), 13);
        Assert.Equal(inventory.ReleasedVolumeM3, inventory.MatrixVolumeM3);
        Assert.Equal(0, inventory.BouldersReleased);
        Assert.Equal(VolumeM3.Zero, inventory.DepositedVolumeM3);
    }
}

[Collection("VulkanGpu")]
public sealed class RockEvolutionTests(ITestOutputHelper output)
{
    private static List<UnifiedSubBasinDescriptor> FindGlaciatedBasins(
        TerrainField terrain,
        int requiredCount,
        bool requireOwnedCoreIce = false)
    {
        var stage = terrain.StageBCoverage;
        var candidates = new List<(UnifiedSubBasinDescriptor Basin, double TrappedIceM3)>();
        var seenIds = new HashSet<UnifiedSubBasinId>();

        for (long sz = -2; sz <= 2; sz++)
        for (long sx = -2; sx <= 2; sx++)
        {
            var survey = stage.GetCanonicalSurvey(sx * WorldGrid.L3PerL7Axis, sz * WorldGrid.L3PerL7Axis);
            foreach (var basin in survey.SubBasins)
            {
                if (!seenIds.Add(basin.Id))
                    continue;
                if (basin.InteriorL3Cells.Length < 4 || basin.InteriorL3Cells.Length > 2500)
                    continue;

                var inBasin = basin.InteriorL3Cells.ToHashSet();
                double trappedIceM3 = 0.0;
                bool hasOwnedCoreIce = false;
                var seen = new HashSet<(long, long)>();
                foreach (var cell in basin.InteriorL3Cells)
                {
                    if (!terrain.VoronoiTerrain.TryIceHistory(cell.Ix, cell.Iz, out var ice)
                        || ice.CutVolumeM3 <= VolumeM3.Zero)
                        continue;

                    // Trace glacial transport path identically to RockHistory.Ablate to confirm ice deposits inside basin.
                    var cur = cell;
                    var path = ice;
                    seen.Clear();
                    seen.Add(cur);
                    bool escaped = false;
                    while (true)
                    {
                        var next = (path.ReceiverX, path.ReceiverZ);
                        if (!inBasin.Contains(next)) { escaped = true; break; }
                        if (!seen.Add(next)) break;
                        cur = next;
                        if (!terrain.VoronoiTerrain.TryIceHistory(next.ReceiverX, next.ReceiverZ, out path)) break;
                    }
                    if (!escaped)
                    {
                        trappedIceM3 += ice.CutVolumeM3.CubicMeters().ToDisplayDouble();
                        if (StageBCoverageManager.OwnsPublicPage(basin, cur.Ix, cur.Iz))
                            hasOwnedCoreIce = true;
                    }
                }

                if (trappedIceM3 > 0.0 && (!requireOwnedCoreIce || hasOwnedCoreIce))
                    candidates.Add((basin, trappedIceM3));
            }
        }

        // Prefer compact basins with substantial trapped glacial volume so tests stay fast and exercise both quarrying and rockfall.
        return candidates
            .OrderBy(c => c.TrappedIceM3 >= 200.0 ? 0 : 1)
            .ThenBy(c => c.Basin.InteriorL3Cells.Length)
            .ThenByDescending(c => c.TrappedIceM3)
            .Select(c => c.Basin)
            .Take(requiredCount)
            .ToList();
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void GlaciatedTerrain_DeliversJointBlocks_AndBalancesSolidVolume()
    {
        using var terrain = new TerrainField(20260412);
        var glaciatedBasins = FindGlaciatedBasins(terrain, requiredCount: 2);
        Assert.Equal(2, glaciatedBasins.Count);

        RockTransport modes = default;
        var sources = new HashSet<long>();
        bool sameCellPair = false, closerThanGrid = false;
        foreach (var watershed in glaciatedBasins)
        {
            var field = TestTerrainCache.GetSharedGpuStageB().SolveSubBasin(new StageBSubBasinInput(
                watershed, terrain.VoronoiTerrain, terrain.Geology, terrain.ValleyDatumAslMeters));
            var rocks = field.Rocks;
            double brokenVolumeM3 = rocks.PanelReleaseVolumesM3.Sum(v => v.CubicMeters().ToDisplayDouble());
            Assert.True(rocks.QuarriedVolumeM3 > rocks.IceExportedVolumeM3);
            Assert.True(brokenVolumeM3 > 0.0);
            Assert.InRange(
                Math.Abs((rocks.ReleasedVolumeM3 - rocks.QuarriedVolumeM3).CubicMeters().ToDisplayDouble() - brokenVolumeM3) / brokenVolumeM3,
                0.0, 1e-8);
            double suppliedVolumeM3 = rocks.ReleasedVolumeM3.CubicMeters().ToDisplayDouble();
            double accountedVolumeM3 = (rocks.ExportedVolumeM3 + rocks.MatrixVolumeM3 + rocks.DepositedVolumeM3).CubicMeters().ToDisplayDouble();
            Assert.True(suppliedVolumeM3 > 0.0);
            Assert.InRange(Math.Abs(suppliedVolumeM3 - accountedVolumeM3) / suppliedVolumeM3, 0.0, 1e-9);
            double matrixVolumeM3 = field.Basin.InteriorL3Cells.Sum(p =>
                rocks.MatrixInL3VolumeM3(p.Item1, p.Item2).CubicMeters().ToDisplayDouble());
            Assert.InRange(Math.Abs(matrixVolumeM3 - rocks.MatrixVolumeM3.CubicMeters().ToDisplayDouble()) / suppliedVolumeM3, 0.0, 1e-9);
            var pages = StageBL3Container.UnpackFromSubBasinOutput(field);
            pages.Reverse();
            var restored = StageBL3Container.ReconstructSubBasinOutput(
                field.Basin, field.ValleyDatumAslMeters,
                field.PourPointBankfullOutflowM3PerSec, pages, rocks: field.Rocks);
            foreach (var page in pages)
                Assert.Equal(page.Rocks.Select(r => r.Block.Id),
                    restored.Rocks.At(page.L3X, page.L3Z).Select(r => r.Block.Id));

            double blockVolumeM3 = 0.0;
            int offCenterCount = 0;
            var occupied = new Dictionary<(int, int), List<GeologyBuriedBoulder>>();
            double maxRadiusMeters = 0.0;
            var counts = new Dictionary<RockTransport, int>();
            foreach (var (cx, cz) in field.Basin.InteriorL3Cells)
            foreach (var rock in rocks.At(cx, cz))
            {
                var b = rock.Block;
                Assert.True(sources.Add(b.Id), $"Repeated source {b.Id}.");
                if (rock.History.HasFlag(RockTransport.Quarrying)) Assert.Equal(-1, rock.ReleaseStep);
                else Assert.True(rocks.PanelReleaseVolumesM3[rock.ReleaseStep] >= rock.SolidVolumeM3);
                Assert.True(b.BurialMeters >= Meter.Zero && b.ExposedHeightMeters > Meter.Zero);
                double dxMeters = (b.XMeters - rock.SourceXMeters).Meters().ToDisplayDouble();
                double dzMeters = (b.ZMeters - rock.SourceZMeters).Meters().ToDisplayDouble();
                Assert.True(rock.TravelMeters.Meters().ToDisplayDouble() + 1e-6 >= Math.Sqrt(dxMeters * dxMeters + dzMeters * dzMeters));
                Assert.True(rock.SolidVolumeM3 <= rock.Parent.VolumeM3);
                Assert.True(field.Basin.TryWorldToCell(b.XMeters, b.ZMeters, out int col, out int row));
                var localBedMeters = new List<double>();
                for (int iz = Math.Max(0, row - 1); iz <= Math.Min(field.Basin.GridHeight - 1, row + 1); iz++)
                for (int ix = Math.Max(0, col - 1); ix <= Math.Min(field.GridWidth - 1, col + 1); ix++)
                    if (field.InBasinMask[iz * field.GridWidth + ix])
                        localBedMeters.Add(field.SurfaceElevLocalMeters[iz * field.GridWidth + ix].Meters().ToDisplayDouble());
                Assert.InRange((b.BaseElevMeters + b.BurialMeters).Meters().ToDisplayDouble(), localBedMeters.Min() - 1e-9, localBedMeters.Max() + 1e-9);
                double rMeters = b.RadiusMeters.Meters().ToDisplayDouble();
                double oxMeters = (b.XMeters - field.Basin.CellCenterWorldXMeters(col)).Meters().ToDisplayDouble();
                double ozMeters = (b.ZMeters - field.Basin.CellCenterWorldZMeters(row)).Meters().ToDisplayDouble();
                if (oxMeters * oxMeters + ozMeters * ozMeters > 0.01) offCenterCount++;
                int reach = 1 + (int)((maxRadiusMeters + rMeters) / field.Basin.CellSizeMeters.Meters().ToDisplayDouble());
                for (int iz = row - reach; iz <= row + reach; iz++)
                for (int ix = col - reach; ix <= col + reach; ix++)
                {
                    if (!occupied.TryGetValue((ix, iz), out var neighbors)) continue;
                    foreach (var other in neighbors)
                    {
                        double u = (b.XMeters - other.XMeters).Meters().ToDisplayDouble();
                        double v = (b.ZMeters - other.ZMeters).Meters().ToDisplayDouble();
                        double distanceMeters = Math.Sqrt(u * u + v * v);
                        Assert.True(distanceMeters >= rMeters + other.RadiusMeters.Meters().ToDisplayDouble());
                        sameCellPair |= ix == col && iz == row;
                        closerThanGrid |= distanceMeters < field.Basin.CellSizeMeters.Meters().ToDisplayDouble();
                    }
                }
                if (!occupied.TryGetValue((col, row), out var bucket)) occupied[(col, row)] = bucket = new();
                bucket.Add(b);
                maxRadiusMeters = Math.Max(maxRadiusMeters, rMeters);
                blockVolumeM3 += 2.0 * Math.PI / 3.0 * rMeters * rMeters * b.HeightMeters.Meters().ToDisplayDouble();
                modes |= rock.History;
                counts[rock.History] = counts.GetValueOrDefault(rock.History) + 1;
            }
            Assert.True(offCenterCount > 0, "All rocks snapped to grid centers in a basin with asymmetric erosion.");
            output.WriteLine($"{field.Basin.Id} supply {suppliedVolumeM3} m^3, broken {brokenVolumeM3} m^3, blocks {blockVolumeM3} m^3, export {rocks.ExportedVolumeM3}, {string.Join(", ", counts)}");
            Assert.InRange(Math.Abs(blockVolumeM3 - rocks.DepositedVolumeM3.CubicMeters().ToDisplayDouble()), 0.0, 1e-6);
        }
        Assert.True(sameCellPair, "No two exposed rocks shared a solver cell.");
        Assert.True(closerThanGrid, "No distinct rocks closer than the grid spacing.");
        Assert.True(modes.HasFlag(RockTransport.Rockfall));
        Assert.True(modes.HasFlag(RockTransport.Quarrying));
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void RoutingGrid_ReceivesTheSameGeologicalBlockAsTheWorldCell()
    {
        using var terrain = TestTerrainCache.CreateWithCachedStageB();
        var basin = Assert.Single(FindGlaciatedBasins(terrain, requiredCount: 1, requireOwnedCoreIce: true));
        var stage = terrain.StageBCoverage;
        var field = stage.GetOrSolveBasinAtL3(basin.PourPointL3Ix, basin.PourPointL3Iz);
        var surface = stage.GetWatershedSurface(field.Basin);
        var store = new WorldCellStore();
        VerifyDeposit(terrain, field, surface.ReadPage!,
            coord => store.GetOrCreateProcedural(terrain, coord).Features,
            corePagesOnly: true);
    }

    private static void VerifyDeposit(
        TerrainField terrain,
        StageBSubBasinOutput field,
        Func<long, long, UnifiedSubBasinId, StageBL3Container> page,
        Func<CellCoord, IEnumerable<WorldFeature>> features,
        bool corePagesOnly = false)
    {
        var b = field.Basin.InteriorL3Cells
            .Where(p => !corePagesOnly || StageBCoverageManager.OwnsPublicPage(field.Basin, p.Item1, p.Item2))
            .SelectMany(p => field.Rocks.At(p.Item1, p.Item2))
            .Select(r => r.Block)
            .First(r => r.RadiusMeters >= Meter.Create(0.45) && r.ExposedHeightMeters >= Meter.Create(0.38));
        var grid = UnifiedWatershedPartition.AssembleRoutingGrid(field.Basin, terrain.ValleyDatumAslMeters, page);
        var obstacle = Assert.Single(grid.SurfaceBlocks, o => o.Id == b.Id);
        Assert.Equal(b.XMeters, obstacle.XMeters);
        Assert.Equal(b.ZMeters, obstacle.ZMeters);
        Assert.Equal(b.RadiusMeters, obstacle.RadiusMeters);
        Assert.Equal(b.HeightMeters, obstacle.HeightMeters);
        Assert.Equal(b.ExposedHeightMeters, obstacle.ExposedHeightMeters);
        Assert.True(grid.Descriptor.TryWorldToCell(b.XMeters, b.ZMeters, out int col, out int row));
        Assert.True(grid.GetCell(grid.Pack(row * grid.GridWidth + col)).InBasin);
        var coord = new CellCoord(WorldGrid.WorldToCoord(WorldGridLevel.L3, b.XMeters),
            WorldGrid.WorldToCoord(WorldGridLevel.L3, b.ZMeters));
        var feature = Assert.Single(features(coord), f => f.Id == $"rock_{b.Id:x}");
        Assert.True(WorldFeature.FromDictionary(feature.ToDictionary()).IsDepositedRock);
        Assert.Equal(b.RadiusMeters, feature.RadiusMeters);
        Assert.Equal(b.HeightMeters, feature.HeightMeters);
        Assert.Equal(b.BurialMeters, feature.BurialMeters);
        Assert.Equal(b.XMeters, feature.XMeters);
        Assert.Equal(b.ZMeters, feature.ZMeters);
    }
}
