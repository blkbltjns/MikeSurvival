using Xunit.Abstractions;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class RockEvolutionTests(ITestOutputHelper output)
{
    [Fact]
    public void JointIntervals_AtInteriorPointsHaveLengthWeightedResidence()
    {
        // Independent structural realizations at the same interior location.
        // Mean, short-gap frequency and average block volume separately
        // check both the sampling convention and independence across axes.
        const int n=50000;
        double span=0,width=0,thickness=0,volume=0;
        int shortGaps=0;
        for(int seed=0;seed<n;seed++)
        {
            var block=JointBlock.At(seed,Meter.Create(-251),Meter.Create(37),Fraction.Zero);
            span+=block.LengthMeters.Meters().ToDisplayDouble();
            width+=block.WidthMeters.Meters().ToDisplayDouble();
            thickness+=block.ThicknessMeters.Meters().ToDisplayDouble();
            volume+=block.Volume.CubicMeters().ToDisplayDouble();
            if (block.ThicknessMeters<Meter.Create(1.8)) shortGaps++;
        }
        Assert.InRange((span+width)/(2*n),3.54,3.66);
        Assert.InRange(thickness/n,3.54,3.66);
        Assert.InRange(Math.Abs((double)shortGaps/n-(1-2/Math.E)),0,0.012);
        Assert.InRange(volume/n,44.8,48.6);
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void GlaciatedTerrain_DeliversJointBlocks_AndBalancesSolidVolume()
    {
        using var terrain = new TerrainField(20260412);
        var stage = terrain.LocalFluvialErosion.StageBCoverage;
        var modes = RockTransport.Residual;
        var sources = new HashSet<long>();
        bool sameCellPair = false, closerThanGrid = false;
        // Both surveyed outlets include a glacial margin in the contributing terrain.
        foreach (var (outletX,outletZ) in new[] { (-131,-24), (57,-113) })
        {
            var partition = stage.GetCanonicalSurvey(outletX, outletZ);
            var watershed = partition.WatershedAtOutlet(terrain.VoronoiTerrain, outletX, outletZ);
            var field = TestTerrainCache.GetSharedGpuStageB().SolveSubBasin(new StageBSubBasinInput(
                watershed, terrain.VoronoiTerrain, terrain.Geology, terrain.ValleyDatumAslMeters));
            var rocks = field.Rocks;
            double broken = rocks.PanelReleaseVolumesM3.Sum(v => v.CubicMeters().ToDisplayDouble());
            Assert.True(rocks.Quarried > rocks.IceExported);
            Assert.True(broken > 0);
            Assert.InRange(Math.Abs((rocks.Released-rocks.Quarried).CubicMeters().ToDisplayDouble()-broken)/broken,0,1e-8);
            double supplied = rocks.Released.CubicMeters().ToDisplayDouble();
            double accounted = (rocks.Exported + rocks.Matrix + rocks.Deposited).CubicMeters().ToDisplayDouble();
            Assert.True(supplied > 0);
            Assert.InRange(Math.Abs(supplied - accounted) / supplied, 0, 1e-9);
            double matrix = field.Basin.InteriorL3Cells.Sum(p =>
                rocks.MatrixInL3(p.Item1, p.Item2).CubicMeters().ToDisplayDouble());
            Assert.InRange(Math.Abs(matrix - rocks.Matrix.CubicMeters().ToDisplayDouble()) / supplied, 0, 1e-9);
            var pages = StageBL3Container.UnpackFromSubBasinOutput(field);
            pages.Reverse();
            var restored = StageBL3Container.ReconstructSubBasinOutput(field.Basin, field.ValleyDatumAslMeters,
                field.PourPointBankfullOutflow, pages);
            foreach (var page in pages)
                Assert.Equal(page.Rocks.Select(r => r.Block.Id),
                    restored.Rocks.At(page.L3X, page.L3Z).Select(r => r.Block.Id));
            double volume = 0;
            int offCenter = 0;
            var occupied = new Dictionary<(int, int), List<GeologyBuriedBoulder>>();
            double maxRadius = 0;
            var counts = new Dictionary<RockTransport,int>();
            foreach (var (cx, cz) in field.Basin.InteriorL3Cells)
            foreach (var rock in rocks.At(cx, cz))
            {
                var b = rock.Block;
                Assert.True(sources.Add(b.Id), $"Repeated source {b.Id}.");
                if (rock.History.HasFlag(RockTransport.Quarrying)) Assert.Equal(-1, rock.ReleaseStep);
                else Assert.True(rocks.PanelReleaseVolumesM3[rock.ReleaseStep] >= rock.SolidVolume);
                Assert.True(b.BurialMeters >= Meter.Zero && b.ExposedHeightMeters > Meter.Zero);
                double dx = (b.XMeters - rock.SourceXMeters).Meters().ToDisplayDouble();
                double dz = (b.ZMeters - rock.SourceZMeters).Meters().ToDisplayDouble();
                Assert.True(rock.TravelMeters.Meters().ToDisplayDouble() + 1e-6 >= Math.Sqrt(dx*dx + dz*dz));
                Assert.True(rock.SolidVolume <= rock.Parent.Volume);
                Assert.True(field.Basin.TryWorldToCell(b.XMeters,b.ZMeters,out int col,out int row));
                var localBed = new List<double>();
                for (int iz = Math.Max(0,row-1); iz <= Math.Min(field.Basin.GridHeight-1,row+1); iz++)
                for (int ix = Math.Max(0,col-1); ix <= Math.Min(field.GridWidth-1,col+1); ix++)
                    if (field.InBasinMask[iz*field.GridWidth+ix])
                        localBed.Add(field.SurfaceElevLocalMeters[iz*field.GridWidth+ix].Meters().ToDisplayDouble());
                Assert.InRange((b.BaseElevMeters+b.BurialMeters).Meters().ToDisplayDouble(),localBed.Min()-1e-9,localBed.Max()+1e-9);
                double r = b.RadiusMeters.Meters().ToDisplayDouble();
                double ox = (b.XMeters - field.Basin.CellCenterWorldXMeters(col)).Meters().ToDisplayDouble();
                double oz = (b.ZMeters - field.Basin.CellCenterWorldZMeters(row)).Meters().ToDisplayDouble();
                if (ox*ox + oz*oz > 0.01) offCenter++;
                int reach = 1 + (int)((maxRadius + r) / field.Basin.CellSizeMeters.Meters().ToDisplayDouble());
                for (int iz = row - reach; iz <= row + reach; iz++)
                for (int ix = col - reach; ix <= col + reach; ix++)
                {
                    if (!occupied.TryGetValue((ix, iz), out var neighbors)) continue;
                    foreach (var other in neighbors)
                    {
                        double u = (b.XMeters - other.XMeters).Meters().ToDisplayDouble();
                        double v = (b.ZMeters - other.ZMeters).Meters().ToDisplayDouble();
                        double distance = Math.Sqrt(u*u + v*v);
                        Assert.True(distance >= r + other.RadiusMeters.Meters().ToDisplayDouble());
                        sameCellPair |= ix == col && iz == row;
                        closerThanGrid |= distance < field.Basin.CellSizeMeters.Meters().ToDisplayDouble();
                    }
                }
                if (!occupied.TryGetValue((col,row), out var bucket)) occupied[(col,row)] = bucket = new();
                bucket.Add(b);
                maxRadius = Math.Max(maxRadius, r);
                volume += 2*Math.PI/3 * r*r*b.HeightMeters.Meters().ToDisplayDouble();
                modes |= rock.History;
                counts[rock.History] = counts.GetValueOrDefault(rock.History) + 1;
            }
            Assert.True(offCenter > 0, "All rocks snapped to grid centers in a basin with asymmetric erosion.");
            output.WriteLine($"{field.Basin.Id} supply {supplied} m³, broken {broken} m³, blocks {volume} m³, export {rocks.Exported}, {string.Join(", ", counts)}");
            Assert.InRange(Math.Abs(volume - rocks.Deposited.CubicMeters().ToDisplayDouble()), 0, 1e-6);
        }
        Assert.True(sameCellPair, "No two exposed rocks shared a solver cell.");
        Assert.True(closerThanGrid, "No distinct rocks closer than the grid spacing.");
        Assert.True(modes.HasFlag(RockTransport.Rockfall));
        Assert.True(modes.HasFlag(RockTransport.Quarrying));
    }

    [Fact]
    public void BurialPreventsEntrainment_UntilScour_ThenThePulseCrossesAPageBoundary()
    {
        // A five percent stream. A fresh panel is covered by sediment
        // during the first competent flood and uncovered for the next one.
        using var terrain = new TerrainField(20260412);
        const int n = 27, width = 2*n;
        var area = WorldGrid.L3AreaM2 * Fraction.Of(2);
        // Three intact joint prisms at one source. Search neighbouring
        // structural panels for a real block that fits in a 2 m footprint.
        JointBlock Fabric(int x) => JointBlock.At(terrain.Geology.Seed,
            Meter.Create(2*x+1),Meter.Create(27),Fraction.Zero);
        int location=Enumerable.Range(0,4096).First(x=>x%n<n-1 &&
            Fabric(x).Volume>=VolumeM3.CubicMeters(0.02) && Fabric(x).Volume<VolumeM3.CubicMeters(1));
        const int first=13*width, last=first+width-1;
        int source=first+location%n;
        var basin = new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromRaw(1),
            Meter.Create(2*(location-location%n)),Meter.Zero,width,n,WorldGrid.L0Meters,area,area,width*n,width-1,13,
            Meter.Create(3000),Meter.Create(3006),Meter.Create(3000));
        var input = new StageBSubBasinInput(basin,terrain.VoronoiTerrain,terrain.Geology,terrain.ValleyDatumAslMeters);
        VolumeM3 supply = Fabric(location).Volume * Fraction.Of(3);
        var release = new RockHistory.Panel(source,supply/WorldGrid.L0AreaM2,Fraction.Zero);
        var pulse = Enumerable.Range(first,width).ToDictionary(i=>i,
            i=>new RockHistory.Edge(i == last ? -1 : i+1,Meter.Create(0.1))); // 2 m deep
        var quiet = new Dictionary<int,RockHistory.Edge>();
        RockInventory Route(bool reachesOutlet)
        {
            var history = new RockHistory(input,i=>i>=0 && i<width*n);
            Meter Bed(int i) => Meter.Create(606.0-(i%width)*0.1);
            for (int step=0;step<StageBPhysicsConstants.ErosionSteps;step++)
            {
                var flow = step == 1 || step == 2 ? pulse : quiet;
                if (!reachesOutlet && step == 2)
                    flow = pulse.Where(pair=>pair.Key<first+n+1).ToDictionary(pair=>pair.Key,pair=>pair.Value);
                history.Advance(step,step == 0 ? [release] : [], flow,
                    i=>Bed(i)+Meter.Create(step == 1 ? 0.3 : 0));
            }
            return history.Finish(Bed);
        }
        var escaped = Route(true);
        Assert.Equal(3,escaped.BouldersReleased);
        Assert.Equal(3,escaped.BouldersExported);
        Assert.True(escaped.Exported > VolumeM3.Zero);
        Assert.Equal(escaped.Exported,escaped.BoulderExportVolumesM3[2]);
        Assert.Equal(0,escaped.Deposited.CubicMeters().ToDisplayDouble());
        Assert.Equal(supply.CubicMeters().ToDisplayDouble(),(escaped.Matrix+escaped.Exported).CubicMeters().ToDisplayDouble(),10);
        var receiver = Route(false);
        Assert.Equal(0,receiver.Exported.CubicMeters().ToDisplayDouble());
        Assert.Equal(supply.CubicMeters().ToDisplayDouble(),
            (receiver.Deposited+receiver.Matrix).CubicMeters().ToDisplayDouble(),10);
        var deposits = receiver.At(1,0);
        Assert.NotEmpty(deposits);
        foreach (var p in deposits)
        {
            Assert.True(p.History.HasFlag(RockTransport.Bedload));
            Assert.Equal(0,p.ReleaseStep);
            Assert.Equal((first+n+1-source)*2,p.TravelMeters.Meters().ToDisplayDouble(),8);
        }
    }

    [Fact]
    public void BedLoweringAndRedeposition_OnlyDetachedPanelsEnterTheRockBudget()
    {
        using var terrain = new TerrainField(20260412);
        var basin = new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromRaw(1),
            Meter.Zero,Meter.Zero,27,27,WorldGrid.L0Meters,WorldGrid.L3AreaM2,WorldGrid.L3AreaM2,
            729,26,13,Meter.Create(3000),Meter.Create(3006),Meter.Create(3000));
        var input = new StageBSubBasinInput(basin,terrain.VoronoiTerrain,terrain.Geology,terrain.ValleyDatumAslMeters);
        var history = new RockHistory(input,i=>(uint)i<729);
        var dry = new Dictionary<int,RockHistory.Edge>();
        var panel = new RockHistory.Panel(365,Meter.Create(2e-7),Fraction.Zero);
        // Continuum loss at every point. A thin panel at one refined face
        // contributes to the solid budget even below geometric rounding precision.
        for (int step=0;step<StageBPhysicsConstants.ErosionSteps;step++)
            history.Advance(step,step == 0 ? [panel] : [], dry, _=>Meter.Create(605-0.1*step));
        var inventory = history.Finish(_=>Meter.Create(604));
        Assert.Equal(8e-7,inventory.Released.CubicMeters().ToDisplayDouble(),13);
        Assert.Equal(inventory.Released,inventory.Matrix);
        Assert.Equal(0,inventory.BouldersReleased);
        Assert.Equal(VolumeM3.Zero,inventory.Deposited);
    }

    [Fact]
    public void RoutingGrid_ReceivesTheSameGeologicalBlockAsTheWorldCell()
    {
        using var terrain = TestTerrainCache.CreateWithCachedStageB();
        var stage = terrain.LocalFluvialErosion.StageBCoverage;
        var field = stage.GetOrSolveBasinAtL3(-131,-24);
        var surface = stage.GetWatershedSurface(field.Basin);
        var store = new WorldCellStore();
        VerifyDeposit(terrain,field,surface.ReadPage!,
            coord=>store.GetOrCreateProcedural(terrain,coord).Features,
            corePagesOnly:true);
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void GlacialReach_RoutingObstacleAndSavedFeatureShareTheSolvedPage()
    {
        using var terrain = new TerrainField(20260412);
        var partition=terrain.LocalFluvialErosion.StageBCoverage.GetCanonicalSurvey(-131,-24);
        var reach=partition.WatershedAtOutlet(terrain.VoronoiTerrain,-131,-24);
        var field=TestTerrainCache.GetSharedGpuStageB().SolveSubBasin(new StageBSubBasinInput(
            reach,terrain.VoronoiTerrain,terrain.Geology,terrain.ValleyDatumAslMeters){PublishPages=true});
        VerifyDeposit(terrain,field,field.ReadPage!,coord =>
        {
            var page=field.ReadPage!(coord.CellX,coord.CellZ,reach.Id);
            var features=new List<WorldFeature>();
            WorldCellStore.AppendDepositFeatures(page,features,new());
            return features;
        });
    }

    private static void VerifyDeposit(TerrainField terrain,StageBSubBasinOutput field,
        Func<long,long,UnifiedSubBasinId,StageBL3Container> page,
        Func<CellCoord,IEnumerable<WorldFeature>> features,
        bool corePagesOnly = false)
    {
        var b = field.Basin.InteriorL3Cells
            .Where(p => !corePagesOnly || StageBCoverageManager.OwnsPublicPage(field.Basin,p.Item1,p.Item2))
            .SelectMany(p => field.Rocks.At(p.Item1,p.Item2))
            .Select(r => r.Block)
            .First(r => r.RadiusMeters >= Meter.Create(0.45) && r.ExposedHeightMeters >= Meter.Create(0.38));
        var grid = UnifiedWatershedPartition.AssembleRoutingGrid(field.Basin,terrain.ValleyDatumAslMeters,page);
        var obstacle = Assert.Single(grid.SurfaceBlocks, o => o.Id == b.Id);
        Assert.Equal(b.XMeters, obstacle.XMeters);
        Assert.Equal(b.ZMeters, obstacle.ZMeters);
        Assert.Equal(b.RadiusMeters, obstacle.RadiusMeters);
        Assert.Equal(b.HeightMeters, obstacle.HeightMeters);
        Assert.Equal(b.ExposedHeightMeters, obstacle.ExposedHeightMeters);
        Assert.True(grid.Descriptor.TryWorldToCell(b.XMeters,b.ZMeters,out int col,out int row));
        Assert.True(grid.GetCell(grid.Pack(row*grid.GridWidth+col)).InBasin);
        var coord = new CellCoord(WorldGrid.WorldToCoord(WorldGridLevel.L3,b.XMeters),
            WorldGrid.WorldToCoord(WorldGridLevel.L3,b.ZMeters));
        var feature = Assert.Single(features(coord), f => f.Id == $"rock_{b.Id:x}");
        Assert.True(WorldFeature.FromDictionary(feature.ToDictionary()).IsDepositedRock);
        Assert.Equal(b.RadiusMeters, feature.RadiusMeters);
        Assert.Equal(b.HeightMeters, feature.HeightMeters);
        Assert.Equal(b.BurialMeters, feature.BurialMeters);
        Assert.Equal(b.XMeters, feature.XMeters);
        Assert.Equal(b.ZMeters, feature.ZMeters);
    }
}
