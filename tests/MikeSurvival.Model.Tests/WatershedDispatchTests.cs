using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class WatershedDispatchTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LiveTick_RoutesOnlyPrimaryAndReplaysDeferredWeatherAndEditsOnEntry(bool page)
    {
        const int width=16, cells=width*width;
        var area=AreaM2.SquareMeters(4*cells);
        UnifiedBasinStaticGrid Lake(int index)
        {
            var d=new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(index,1),
                Meter.Create(50*index),Meter.Zero,width,width,WorldGrid.L0Meters,area,area,cells,0,0,
                Meter.Create(2800),Meter.Create(2803),Meter.Create(2803));
            var bed=Enumerable.Repeat(WatershedExperiment.Bed(2800,1),cells).ToArray();
            bed[0]=WatershedExperiment.Bed(2803);
            return new UnifiedBasinStaticGrid(d,bed);
        }
        var primary=Lake(0);
        var other=Lake(1);
        var a=primary.Descriptor.Id;
        var b=other.Descriptor.Id;
        var x=other.Descriptor.CellCenterWorldXMeters(7);
        var z=other.Descriptor.CellCenterWorldZMeters(7);
        var storm=new RockiesWeatherModel(20260412,startDayOfYear:Fraction.Of(200),
            startHourOfDay:HourOfDay.Hours(15)) { Override=RockiesWeatherOverride.SummerMonsoonStorm };
        var calm=WatershedExperiment.SummerNoon();
        using var gpu=new GpuWatershedCompute { ExerciseMappedPublication=page };
        void AddWater() => Assert.True(gpu.ApplyWaterDepth2m(x,z,Meter.Create(0.24),null,Fraction.One));
        void Tick(long minute, RockiesWeatherModel forcing)
        {
            var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            gpu.PostCoalescedLiveRequest(new GpuWatershedCompute.CoalescedLiveRequest
                { StartMinuteForTick=minute,DeltaMinutes=1 }, request =>
            {
                try
                {
                    gpu.ExecuteAsyncLiveTickAndPack(40,15,1,request.DeltaMinutes,forcing,
                        WorldTimeSeconds.Seconds(60*request.StartMinuteForTick),true,true);
                    done.SetResult();
                }
                catch (Exception ex) { done.SetException(ex); }
            });
            done.Task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
        }
        gpu.LoadSubBasin(other);
        AddWater();
        gpu.AdvanceCanonicalMinutes(1,storm,WorldTimeSeconds.Zero);
        gpu.AdvanceCanonicalMinutes(2,calm,WorldTimeSeconds.Seconds(60));
        var continuous=gpu.ReadBackFullDynamicState();
        Assert.True(WatershedExperiment.AccountedWaterM3(continuous)>0.96);

        gpu.LoadSubBasin(primary);
        gpu.LoadAdditionalSubBasin(other);
        AddWater();
        if (page) gpu.TrimResidentBasins([a,b],10,10,0);
        var routed=new List<UnifiedSubBasinId>();
        gpu.MinuteTiming=(id,_,_,_)=>routed.Add(id);
        Tick(0,storm);
        Tick(1,calm);
        Assert.Equal(new[]{a,a},routed);
        Assert.Equal(2,gpu.GetCanonicalMinute(a));
        Assert.Equal(0,gpu.GetCanonicalMinute(b));
        Assert.Equal(!page,gpu.HasResidentSubBasin(b));
        Assert.False(gpu.ApplyWaterDepth2m(x,z,Meter.Create(1),null,Fraction.One));
        Assert.False(gpu.TrySampleSurfaceStageAt(x,z,out _));
        Assert.True(gpu.TryConsumeLatestLiveClipmap(out var clip));
        Assert.Equal(1,clip!.CompositedBasinCount);
        gpu.PreparePrimarySwitch(b);
        Assert.False(gpu.HasResidentSubBasin(a));
        Assert.True(gpu.TrySetPrimaryResidentSubBasin(b));
        Assert.Throws<InvalidOperationException>(()=>gpu.AdvanceCanonicalMinutes(1,calm,WorldTimeSeconds.Seconds(60),basinId:b));
        gpu.AdvanceCanonicalMinutes(1,storm,WorldTimeSeconds.Zero,basinId:b);
        Assert.False(gpu.ApplyWaterDepth2m(x,z,Meter.Create(1),null,Fraction.One));
        Assert.False(gpu.ApplyObstacleHeight2m(x,z,Meter.Create(0.5)));
        gpu.AdvanceCanonicalMinutes(1,calm,WorldTimeSeconds.Seconds(60),basinId:b);
        Tick(2,calm);
        Assert.Equal(2,gpu.GetCanonicalMinute(a));
        Assert.Equal(3,gpu.GetCanonicalMinute(b));
        Assert.Equal(continuous,gpu.ReadBackFullDynamicState());
        AddWater();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InundatedLake_PreservesEveryHalfMeterDepthAndMovingWaveAcrossSnapshotAndReload(bool sparse)
    {
        // More than 32,768 inundated parents. A transient wave in a closed
        // lake crosses the packed storage blocks in arbitrary allocation order.
        const int width=256, height=144, cells=width*height;
        var area=AreaM2.SquareMeters(4*cells);
        var d=new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(1,1),
            Meter.Zero,Meter.Zero,width,height,WorldGrid.L0Meters,area,area,cells,0,0,
            Meter.Create(2800),Meter.Create(2804),Meter.Create(2804));
        var rock=Enumerable.Repeat(WatershedExperiment.Bed(2800),cells).ToArray();
        rock[0]=WatershedExperiment.Bed(2804);
        var initial=Enumerable.Repeat(WatershedExperiment.Store(depth:0.25),cells).ToArray();
        initial[0]=UnifiedCell2mDynamic.Dry;
        initial[width*72+190]=WatershedExperiment.Store(depth:0.45);
        var weather=WatershedExperiment.SummerNoon();
        using var gpu=new GpuWatershedCompute { ExerciseSparseStorage=sparse, ExerciseMappedPublication=sparse };
        Meter[] ReadLake()
        {
            gpu.PublishResidentHydrology();
            var depths=new Meter[16*cells];
            for(int i=1;i<cells;i++)
                Assert.True(gpu.TryReadWetDepths(d.CellCenterWorldXMeters(i%width),d.CellCenterWorldZMeters(i/width),
                    depths.AsSpan(16*i,16)));
            return depths;
        }
        string path=Path.Combine(Path.GetTempPath(),Path.GetRandomFileName());
        try
        {
            gpu.LoadSubBasin(new UnifiedBasinStaticGrid(d,rock),initial);
            int before=gpu.CommittedWetSlots;
            gpu.AdvanceCanonicalMinutes(1,weather,WorldTimeSeconds.Zero);
            if (sparse && gpu.SupportsSparseStorage)
                Assert.True(gpu.CommittedWetSlots>before);
            var depths=ReadLake();
            var first=gpu.ReadBackFullDynamicState();
            Assert.NotEqual(first[72*width+190].SurfaceDepthMeters,initial[72*width+190].SurfaceDepthMeters);
            Assert.InRange(Math.Abs(WatershedExperiment.AccountedWaterM3(initial)-WatershedExperiment.AccountedWaterM3(first)),
                0,4*cells*(MathF.BitIncrement(0.45f)-0.45f));
            Assert.True(gpu.SaveToDiskCache(path,20260412,170,12,weather.Override,60));
            gpu.AdvanceCanonicalMinutes(1,weather,WorldTimeSeconds.Seconds(60));
            var continuous=gpu.ReadBackFullDynamicState();
            Assert.True(gpu.TryLoadFromDiskCache(path,20260412,170,12,weather.Override,
                Meter.Create(382),Meter.Create(144),out _,out double elapsed));
            Assert.True(depths.AsSpan().SequenceEqual(ReadLake()));
            gpu.AdvanceCanonicalMinutes(1,weather,WorldTimeSeconds.Seconds(elapsed));
            Assert.Equal(continuous,gpu.ReadBackFullDynamicState());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task PagedLake_WithdrawalsPreservePreviousReadersAndSurviveEviction()
    {
        using var gpu=new GpuWatershedCompute { ExerciseMappedPublication=true };
        const int width=32,cells=width*width;
        var area=AreaM2.SquareMeters(4*cells);
        UnifiedBasinStaticGrid Lake(int number)
        {
            var d=new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(number,1),
                Meter.Create(100*number),Meter.Zero,width,width,WorldGrid.L0Meters,area,area,cells,0,0,
                Meter.Create(2800),Meter.Create(2803),Meter.Create(2803));
            var bed=Enumerable.Repeat(WatershedExperiment.Bed(2800),cells).ToArray();
            bed[0]=WatershedExperiment.Bed(2803);
            return new UnifiedBasinStaticGrid(d,bed);
        }
        var a=Lake(1);
        var b=Lake(2);
        var initial=Enumerable.Repeat(WatershedExperiment.Store(depth:0.25),cells).ToArray();
        initial[0]=UnifiedCell2mDynamic.Dry;
        gpu.LoadSubBasin(a,initial);
        gpu.LoadAdditionalSubBasin(b,initial);
        gpu.AdvanceAllResidentCanonicalMinutes(1,WatershedExperiment.SummerNoon(),WorldTimeSeconds.Zero,
            UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute);
        gpu.PublishResidentHydrology();
        var x=b.Descriptor.CellCenterWorldXMeters(12);
        var z=b.Descriptor.CellCenterWorldZMeters(12);
        var before=new Meter[16];
        Assert.True(gpu.TryReadWetDepths(x,z,before));
        using var entered=new ManualResetEventSlim(false);
        using var release=new ManualResetEventSlim(false);
        var observer=Task.Run(()=>gpu.VisitBedDeltaSnapshots((id,_,_,_,_,_,_,bed)=>
        {
            if (id!=b.Descriptor.Id) return;
            var first=bed.Span.ToArray();
            entered.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(30)));
            Assert.True(bed.Span.SequenceEqual(first));
        }));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(30)));
            gpu.TrimResidentBasins([a.Descriptor.Id,b.Descriptor.Id],100,0,0);
            Assert.False(gpu.HasResidentSubBasin(b.Descriptor.Id));
            Assert.True(gpu.ApplyWaterDepth2m(x,z,Meter.Create(-0.125),null,Fraction.One));
            var original=new Meter[16];
            Assert.True(gpu.TryReadWetDepths(x,z,original));
            Assert.Equal(before,original);
            gpu.PublishResidentHydrology();
            var after=new Meter[16];
            Assert.True(gpu.TryReadWetDepths(x,z,after));
            Assert.All(after,d=>Assert.Equal(Meter.Create(0.125),d));
            Assert.True(gpu.TrySetPrimaryResidentSubBasin(b.Descriptor.Id));
            gpu.PublishResidentHydrology();
            var restored=new Meter[16];
            Assert.True(gpu.TryReadWetDepths(x,z,restored));
            Assert.Equal(after,restored);
            gpu.DiscardRoutingStates();
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        finally { release.Set(); }
        await observer;
    }

    [Fact]
    public void RainOverDrySoil_IsCountedOnceWhenAnAdvancingPulseReachesIt()
    {
        var weather=new RockiesWeatherModel(20260412,startDayOfYear:Fraction.Of(200),
            startHourOfDay:HourOfDay.Hours(15)) { Override=RockiesWeatherOverride.SummerMonsoonStorm };
        var basin=new WatershedExperiment((x,z)=>WatershedExperiment.Bed(2600,1));
        using var gpu=new GpuWatershedCompute();
        gpu.LoadSubBasin(basin.Grid,basin.Initial);
        gpu.AdvanceCanonicalMinutes(1,weather,WorldTimeSeconds.Zero);
        var rainOnly=gpu.ReadBackFullDynamicState();
        double supplied=WatershedExperiment.AccountedWaterM3(rainOnly);
        Assert.True(supplied>0);
        Assert.All(rainOnly,c=>Assert.Equal(Meter.Zero,c.SurfaceDepthMeters));

        // The wave enters columns where all unponded rain can infiltrate.
        // A second credit on activation would add to this identical storm.
        for(int z=4;z<28;++z)
        for(int x=7;x<14;++x)
            basin.Initial[32*z+x]=WatershedExperiment.Store(depth:0.12);
        double expected=WatershedExperiment.AccountedWaterM3(basin.Initial)+supplied;
        gpu.LoadSubBasin(basin.Grid,basin.Initial);
        gpu.AdvanceCanonicalMinutes(1,weather,WorldTimeSeconds.Zero);
        var end=gpu.ReadBackFullDynamicState();
        const int receiver=16*32+17;
        Assert.True(end[receiver].SoilWaterMeters>rainOnly[receiver].SoilWaterMeters);
        Assert.InRange(Math.Abs(WatershedExperiment.AccountedWaterM3(end)-expected),0,1e-5*expected);
    }

    [Fact]
    public void LastL7Exit_UsesExternalControlAndPublishesOnlyItsCoreOnColdAndWarmLoad()
    {
        // This natural reach in L7 (0, 1) has 23 core pages, one external contributor and
        // an actual downstream receiver north of its last in-core page.
        const int seed=20260412;
        using var terrain=new TerrainField(seed);
        using var geology=new GpuStageBCompute();
        terrain.AttachStageBCompute(geology);
        var stage=terrain.LocalFluvialErosion.StageBCoverage;
        var survey=stage.GetCanonicalSurvey(6,41);
        var source=survey.WatershedAt(terrain.VoronoiTerrain,6,41);
        var domain=source.ForPublicationIn(0,1);
        Assert.Equal(UnifiedSubBasinId.FromPourPoint(6,41),domain.Id);
        Assert.Equal((0,-1),(domain.OutletStepX,domain.OutletStepZ));
        Assert.Equal(24,domain.InteriorL3Cells.Length);
        var external=Assert.Single(domain.InteriorL3Cells,p=>p.Iz < 41);
        Assert.DoesNotContain((6L,40L),domain.InteriorL3Cells);
        var grid=UnifiedWatershedPartition.BuildRoutingGrid(terrain,source);
        Assert.Equal(domain.PublicationSector,grid.Descriptor.PublicationSector);
        int throat=Assert.Single(domain.OutflowCells);
        int outlet=grid.Pack(throat);
        Assert.True(outlet>=0);
        Assert.Equal(-1,grid.Pack(throat-grid.GridWidth));
        var x=domain.CellCenterWorldXMeters(domain.PourPointCellX);
        var z=domain.CellCenterWorldZMeters(domain.PourPointCellZ);
        var control=terrain.VoronoiTerrain.SampleElevationAslMeters(x,z-WorldGrid.L0Meters);
        Assert.Equal(control,domain.OutletControlAslMeters);
        var ex=WorldGrid.CoordMinMeters(WorldGridLevel.L3,external.Ix)+Meter.Create(27);
        var ez=WorldGrid.CoordMinMeters(WorldGridLevel.L3,external.Iz)+Meter.Create(27);
        Assert.True(domain.TryWorldToCell(ex,ez,out int col,out int row));
        int feeder=grid.Pack(row*grid.GridWidth+col);
        Assert.True(feeder>=0);
        // A water column above the measured exterior sill can drain here.
        // A second pulse on the exterior contributor still evolves in the solve.
        var state=new UnifiedCell2mDynamic[grid.Count];
        state[outlet]=WatershedExperiment.Store(depth:0.2+Math.Max(0,
            (control-grid.GetCell(outlet).ElevAslMeters).Meters().ToDisplayDouble()));
        state[feeder]=WatershedExperiment.Store(depth:0.1);
        double inventory=WatershedExperiment.AccountedWaterM3(state);
        var weather=WatershedExperiment.SummerNoon();
        using var gpu=new GpuWatershedCompute();
        var path=Path.Combine(Path.GetTempPath(),Path.GetRandomFileName());
        UnifiedCell2mDynamic[] Minute()
        {
            gpu.AdvanceCanonicalMinutes(1,weather,WorldTimeSeconds.Zero);
            gpu.PublishResidentHydrology();
            Assert.True(gpu.TrySampleAt(x,z,out _,out _,out _,out _,out _,out _));
            Assert.False(gpu.TrySampleAt(ex,ez,out _,out _,out _,out _,out _,out _));
            return gpu.ReadBackFullDynamicState();
        }
        try
        {
            gpu.LoadSubBasin(grid,state);
            Assert.True(gpu.SaveToDiskCache(path,seed,170,12,weather.Override,0,domain.Id));
            var cold=Minute();
            Assert.True(cold[outlet].LossAccumMeters>Meter.Create(0.001));
            Assert.True(cold[feeder].SurfaceDepthMeters<state[feeder].SurfaceDepthMeters);
            Assert.InRange(Math.Abs(WatershedExperiment.AccountedWaterM3(cold)-inventory),0,inventory*1e-5);
            gpu.DiscardRoutingStates();
            Assert.False(gpu.TryLoadFromDiskCache(path,seed,170,12,weather.Override,ex,ez,out _,out _));
            Assert.True(gpu.TryLoadInitialWatershed(path,seed,170,12,weather.Override,domain));
            Assert.True(gpu.TrySetPrimaryResidentSubBasin(domain.Id));
            Assert.Equal(cold,Minute());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void AdjacentRealL7Exits_PagedTerrainAndWaterStillAppearTogether()
    {
        // Two independent one-page drainages along the southern L7 (0, -1) boundary.
        using var terrain=new TerrainField(20260412);
        using var geology=new GpuStageBCompute();
        terrain.AttachStageBCompute(geology);
        var survey=terrain.LocalFluvialErosion.StageBCoverage.GetCanonicalSurvey(-18,-41);
        using var gpu=new GpuWatershedCompute { ExerciseMappedPublication=true };
        var keep=new HashSet<UnifiedSubBasinId>();
        foreach (int page in new[] { -18, -17 })
        {
            var domain=survey.WatershedAt(terrain.VoronoiTerrain,page,-41);
            Assert.Single(domain.InteriorL3Cells);
            Assert.True(keep.Add(domain.Id));
            var grid=UnifiedWatershedPartition.BuildRoutingGrid(terrain,domain);
            var initial=Enumerable.Range(0,grid.Count).Select(i=>
                WatershedExperiment.Store(depth:page==-18 ? 0.02 : 0.05,snow:0.001*(1+i%11))).ToArray();
            if (page==-18) gpu.LoadSubBasin(grid,initial);
            else gpu.LoadAdditionalSubBasin(grid,initial);
        }
        gpu.PublishResidentHydrology();
        var edge=WorldGrid.CoordMinMeters(WorldGridLevel.L3,-17);
        var middle=WorldGrid.CoordMinMeters(WorldGridLevel.L3,-41)+Meter.Create(27);
        var x=edge.Meters().ToDisplayDouble();
        var z=middle.Meters().ToDisplayDouble();
        var reference=gpu.PackClipmap256Snapshot(x,z,1);
        Assert.Equal(2,reference.CompositedBasinCount);
        gpu.TrimResidentBasins(keep,x,z,0);
        Assert.False(gpu.HasResidentSubBasin(UnifiedSubBasinId.FromPourPoint(-17,-41)));
        gpu.PublishResidentHydrology();
        Assert.True(gpu.TrySampleAt(edge+Meter.Create(1),middle,out _,out _,out var depth,out _,out _,out _));
        Assert.InRange(depth.Meters().ToDisplayDouble(),0.049999,0.050001);
        var paged=gpu.PackClipmap256Snapshot(x,z,1);
        Assert.Equal(1,paged.ResidentBasinCount);
        Assert.Equal(2,paged.CompositedBasinCount);
        Assert.Equal(reference.Rgba16fBytes,paged.Rgba16fBytes);
    }

    [Fact]
    public void SurveyOverlap_PublishesEachChannelCellOnceInEitherLoadOrder()
    {
        // The same 48 m groove straddles two sector cores. Both surveys see
        // its entire bed. Different inflow pulses identify the source of each
        // published sample and expose accidental averaging or clipping.
        const int width=64, height=32, cells=2*729;
        var area=AreaM2.SquareMeters(4*cells);
        long right=WorldGrid.FirstDescendantCoord(1L,WorldGrid.LevelsL7ToL3),left=right-1;
        UnifiedSubBasinDescriptor Channel(long outlet)=>new(UnifiedSubBasinId.FromPourPoint(outlet,0),
            WorldGrid.CoordMinMeters(WorldGridLevel.L3,left),WorldGrid.CoordMinMeters(WorldGridLevel.L3,0L),
            width,height,WorldGrid.L0Meters,area,area,cells,outlet==left?0:53,10,Meter.Create(2800),Meter.Create(2802),
            Meter.Create(2802),left,right,0,0,left,0,[(right,0),(left,0)],outlet,0);
        var d=Channel(left);
        var grids=new UnifiedBasinStaticGrid[2];
        var pulses=new UnifiedCell2mDynamic[2][];
        for(int sector=0;sector<2;++sector)
        {
            var grid=grids[sector]=new UnifiedBasinStaticGrid(Channel(sector==0?left:right).ForPublicationIn(sector,0),RefinedBed.Empty,(g,i)=>
            {
                int k=g.Logical(i);
                return WatershedExperiment.Bed(k/width==10 && k%width is >=15 and <39 ? 2800 : 2802);
            });
            var pulse=pulses[sector]=new UnifiedCell2mDynamic[cells];
            for(int x=15;x<27;++x) pulse[grid.Pack(10*width+x)]=WatershedExperiment.Store(depth:sector==0 ? 0.1 : 0.3);
        }
        double z=d.CellCenterWorldZMeters(10).Meters().ToDisplayDouble();
        using var gpu=new GpuWatershedCompute();
        foreach(int first in new[]{0,1})
        {
            gpu.LoadSubBasin(grids[first],pulses[first]);
            gpu.LoadAdditionalSubBasin(grids[1-first],pulses[1-first]);
            gpu.AdvanceAllResidentCanonicalMinutes(1,WatershedExperiment.SummerNoon(),WorldTimeSeconds.Zero,
                UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute);
            gpu.PublishResidentHydrology();
            for(int sector=0;sector<2;++sector)
            {
                Assert.True(gpu.TrySetPrimaryResidentSubBasin(grids[sector].Descriptor.Id));
                var state=gpu.ReadBackFullDynamicState();
                Assert.True(state[grids[sector].Pack(10*width+30)].SurfaceDepthMeters>Meter.Create(0.001));
                double center=d.CellCenterWorldXMeters(sector==0 ? 24 : 30).Meters().ToDisplayDouble();
                var clip=gpu.PackClipmap256Snapshot(center,z,1f);
                for(int x=15+12*sector;x<27+12*sector;++x)
                {
                    var wx=d.CellCenterWorldXMeters(x);
                    var expected=state[grids[sector].Pack(10*width+x)].SurfaceDepthMeters;
                    Assert.True(gpu.TrySampleAt(wx,Meter.Create(z),out _,out _,out var water,out _,out _,out _));
                    Assert.Equal(expected,water);
                    int u=(int)((wx.Meters().ToDisplayDouble()-clip.OriginWorldXZ.X)/2);
                    int v=(int)((z-clip.OriginWorldXZ.Y)/2);
                    var drawn=BitConverter.ToHalf(clip.Rgba16fBytes,8*(v*GpuWatershedCompute.ClipmapSizePx+u)+4);
                    Assert.Equal((Half)expected.Meters().ToDisplayDouble(),drawn);
                }
            }
            // Exercise eviction on both sides of the core boundary. The second
            // survey still simulates the first survey's contributor cells.
            var primary=grids[first].Descriptor.Id;
            var secondary=grids[1-first].Descriptor.Id;
            Assert.True(gpu.TrySetPrimaryResidentSubBasin(primary));
            double edge=d.CellCenterWorldXMeters(27).Meters().ToDisplayDouble();
            var both=gpu.PackClipmap256Snapshot(edge,z,1f);
            gpu.TrimResidentBasins(new HashSet<UnifiedSubBasinId>{primary,secondary},edge,z,0);
            Assert.True(gpu.HasRoutingState(secondary));
            Assert.False(gpu.HasResidentSubBasin(secondary));
            var paged=gpu.PackClipmap256Snapshot(edge,z,1f);
            Assert.Equal(2,paged.CompositedBasinCount);
            Assert.Equal(both.Rgba16fBytes,paged.Rgba16fBytes);
            Assert.False(gpu.HasResidentSubBasin(secondary));
        }
    }

    [Fact]
    public void ConvergingReleases_FillInitiallyDryTileCornerWithoutDuplicatingWater()
    {
        // Four shallow pools drain into an initially dry crossing at (16,16).
        // The basin floor is impermeable and enclosed by a rock rim.
        var experiment = new WatershedExperiment((x, z) =>
            WatershedExperiment.Bed(x < 2 || z < 2 || x >= 30 || z >= 30 ? 2804 : 2800));
        for (int z = 4; z < 28; z++)
        for (int x = 4; x < 28; x++)
            if (Math.Abs(x - 16) >= 3 && Math.Abs(z - 16) >= 3)
                experiment.Initial[z * 32 + x] = WatershedExperiment.Store(depth: 0.25);

        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(experiment.Grid, experiment.Initial);
        gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        var end = gpu.ReadBackFullDynamicState();
        experiment.AssertWaterBalance(end);
        for (int z = 15; z <= 16; z++)
        for (int x = 15; x <= 16; x++)
            Assert.True(end[z * 32 + x].SurfaceDepthMeters > Meter.Create(0.01));
        Assert.Equal(Meter.Zero, end[0].LossAccumMeters);
        Assert.Equal(Meter.Zero, end[0].SurfaceDepthMeters);

        // At the minute boundary the water is still moving and the dry
        // rim's temporary slots have returned to the pool.
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            var weather = WatershedExperiment.SummerNoon();
            Assert.True(gpu.SaveToDiskCache(path, 20260412, 170, 12, weather.Override, cachedWorldTimeSec: 60));
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(60));
            var continuous = gpu.ReadBackFullDynamicState();
            Assert.True(gpu.TryLoadFromDiskCache(path, 20260412, 170, 12, weather.Override,
                Meter.Create(32), Meter.Create(32), out _, out double elapsed));
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(elapsed));
            var resumed = gpu.ReadBackFullDynamicState();
            experiment.AssertWaterBalance(resumed);
            Assert.Equal(continuous, resumed);
        }
        finally { File.Delete(path); File.Delete(path + ".tmp"); }
    }

    [Fact]
    public void DryTile_ReceivesWaterFromAdjacentRockAndReleasesItsWetStorage()
    {
        // The wet rock cell is on the left of a tile edge. The permeable
        // depression on the right is initially dry. There is no external supply.
        const int width=64, height=32, x=32, z=15;
        const int count=width*height, gauge=z*width+x;
        var area=AreaM2.SquareMeters(count*4);
        var basin=new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(2,1),
            Meter.Zero,Meter.Zero,width,height,WorldGrid.L0Meters,
            area,area,count,0,0,Meter.Create(2800),Meter.Create(2802),Meter.Create(2802));
        var cells=Enumerable.Repeat(WatershedExperiment.Bed(2802),count).ToArray();
        cells[gauge-1]=WatershedExperiment.Bed(2800.05);
        cells[gauge]=WatershedExperiment.Bed(2800,1);
        var initial=new UnifiedCell2mDynamic[count];
        initial[gauge-1]=WatershedExperiment.Store(depth:0.001);
        initial[gauge]=WatershedExperiment.Store(soil:0.15);
        using var gpu=new GpuWatershedCompute();
        gpu.LoadSubBasin(new UnifiedBasinStaticGrid(basin,cells),initial);
        gpu.AdvanceCanonicalMinutes(4,WatershedExperiment.SummerNoon(),WorldTimeSeconds.Zero);
        var final=gpu.ReadBackFullDynamicState();
        double waterChange=WatershedExperiment.AccountedWaterM3(final)-WatershedExperiment.AccountedWaterM3(initial);
        Assert.InRange(Math.Abs(waterChange),0,1e-6);
        Assert.True(final[gauge].SoilWaterMeters>initial[gauge].SoilWaterMeters);
        Assert.Equal(Meter.Zero,final[gauge].SurfaceDepthMeters);
        gpu.PublishResidentHydrology();
        Assert.False(gpu.TryReadWetDepths(basin.CellCenterWorldXMeters(x),basin.CellCenterWorldZMeters(z),new Meter[16]));
    }

    [Fact]
    public void RoutedPulse_PackedCachePreservesMinuteAndRejectsIncompleteReplacement()
    {
        const int width=64, height=32, cells=2*729;
        var area=AreaM2.SquareMeters(4*cells);
        var id=UnifiedSubBasinId.FromPourPoint(1,0);
        var descriptor=new UnifiedSubBasinDescriptor(id,
            Meter.Zero,Meter.Zero,width,height,WorldGrid.L0Meters,area,area,cells,53,10,
            Meter.Create(2800),Meter.Create(2802),Meter.Create(2802),
            maxL3Ix:1,interiorL3Cells:[(1,0),(0,0)],pourPointL3Ix:1,
            outletControlAslMeters:Meter.Create(2801),outletControlDistanceMeters:WorldGrid.L0Meters,outletStepX:1,
            publicationSector:(0,0));
        var grid=new UnifiedBasinStaticGrid(descriptor,RefinedBed.Empty,(g,i) =>
        {
            int k=g.Logical(i);
            bool groove=k/width==10 && k%width is >=18 and <42;
            return WatershedExperiment.Bed(groove ? 2800 : 2802);
        });
        var initial=new UnifiedCell2mDynamic[cells];
        for(int x=18;x<27;++x) initial[grid.Pack(10*width+x)]=WatershedExperiment.Store(depth:0.125);
        var weather=WatershedExperiment.SummerNoon();
        var path=Path.Combine(Path.GetTempPath(),Path.GetRandomFileName());
        using var gpu=new GpuWatershedCompute();
        try
        {
            gpu.LoadSubBasin(grid,initial);
            // Exercise the same epoch-zero cache path as a cold start.
            Assert.True(gpu.SaveToDiskCache(path,20260412,170,12,weather.Override,0,id));
            gpu.AdvanceCanonicalMinutes(1,weather,WorldTimeSeconds.Zero);
            var firstMinute=gpu.ReadBackFullDynamicState();
            gpu.DiscardRoutingStates();
            Assert.True(GpuWatershedCompute.TryReadWatershedKey(path,20260412,170,12,weather.Override,
                out var startId,out var startTime));
            Assert.Equal(id,startId);
            Assert.Equal(0d,startTime);
            Assert.True(gpu.TryLoadAdditionalFromDiskCache(path,20260412,170,12,weather.Override,
                out var startup,out var restoredTime));
            Assert.Equal(0d,restoredTime);
            Assert.Equal(descriptor.PublicationSector,startup!.PublicationSector);
            Assert.True(gpu.TrySetPrimaryResidentSubBasin(startId));
            gpu.AdvanceAllResidentCanonicalMinutes(1,weather,WorldTimeSeconds.Zero,
                UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute);
            Assert.Equal(firstMinute,gpu.ReadBackFullDynamicState());
            Assert.True(gpu.SaveToDiskCache(path,20260412,170,12,weather.Override,60));
            Assert.True(GpuWatershedCompute.TryReadWatershedKey(path,20260412,170,12,weather.Override,
                out var loadedId,out double time));
            Assert.Equal(id,loadedId);
            Assert.Equal(60d,time);
            Assert.False(GpuWatershedCompute.TryReadWatershedKey(path,20260412,170,11,weather.Override,
                out _,out _));
            gpu.AdvanceCanonicalMinutes(1,weather,WorldTimeSeconds.Seconds(60));
            var reference=gpu.ReadBackFullDynamicState();
            Assert.False(gpu.TryLoadInitialWatershed(path,20260412,170,12,weather.Override,descriptor));
            Assert.Equal(reference,gpu.ReadBackFullDynamicState());
            Assert.True(reference[grid.Pack(10*width+31)].SurfaceDepthMeters>Meter.Zero);
            Assert.True(gpu.TryLoadFromDiskCache(path,20260412,170,12,weather.Override,
                Meter.Create(63),Meter.Create(21),out var restored,out double seconds));
            Assert.Equal(descriptor.InteriorL3Cells,restored!.InteriorL3Cells);
            Assert.Equal(descriptor.OutletStepX,restored.OutletStepX);
            Assert.Equal(descriptor.PublicationSector,restored.PublicationSector);
            Assert.Equal(descriptor.OutletControlAslMeters,restored.OutletControlAslMeters);
            gpu.AdvanceCanonicalMinutes(1,weather,WorldTimeSeconds.Seconds(seconds));
            Assert.Equal(reference,gpu.ReadBackFullDynamicState());

            using (var file=File.OpenWrite(path)) file.SetLength(file.Length-1);
            Assert.False(gpu.TryLoadAdditionalFromDiskCache(path,20260412,170,12,weather.Override,out _,out _));
            Assert.Equal(reference,gpu.ReadBackFullDynamicState());
        }
        finally { File.Delete(path); }
    }
}
