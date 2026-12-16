using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class WatershedSpinupTests
{
    private static UnifiedCell2mStatic Rock(double elevation) => new(
        Meter.Create(elevation), Meter.Zero, Fraction.Zero, Fraction.One, Fraction.Zero,
        Fraction.Zero, Fraction.One, LeafAreaIndex.Of(Fraction.Zero), Meter.Zero, true, Meter.Create(0.0021));

    private static UnifiedCell2mDynamic Water(double depth) => new(
        Meter.Zero, Meter.Zero, Meter.Create(depth), Meter.Zero, Fraction.Zero, Fraction.Zero, Meter.Zero, Meter.Zero);

    [Theory]
    [InlineData(1,0)]
    [InlineData(-1,0)]
    [InlineData(0,1)]
    [InlineData(0,-1)]
    public void Outfall_OnlyDrainsTheWetFace(int sx,int sz)
    {
        var area=WorldGrid.L0AreaM2;
        using var gpu=new GpuWatershedCompute();
        var weather=new RockiesWeatherModel { Override=RockiesWeatherOverride.ClearWarm };
        var departure=Enumerable.Range(0,16).Select(k=>
            new BedDeparture(Meter.Create(sx*(k%4-1.5)+sz*(k/4-1.5)>0 ? 0.25 : -0.25),Meter.Zero)).ToArray();
        var bed=new RefinedBed(new Dictionary<int,RefinedBedPatch>{[0]=new(4,departure)});
        foreach(int direction in new[]{1,-1})
        {
            var basin=new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(0,1),
                Meter.Zero,Meter.Zero,1,1,WorldGrid.L0Meters,area,area,1,0,0,
                Meter.Create(2800),Meter.Create(2800),Meter.Create(2800),
                outletStepX:direction*sx,outletStepZ:direction*sz);
            gpu.LoadSubBasin(new UnifiedBasinStaticGrid(basin,[Rock(2800)],bed),[Water(0.1)]);
            gpu.AdvanceCanonicalMinutes(1,weather,WorldTimeSeconds.Zero);
            var end=Assert.Single(gpu.ReadBackFullDynamicState());
            double remaining=end.SurfaceDepthMeters.Meters().ToDisplayDouble();
            Assert.Equal(0.1,remaining+end.LossAccumMeters.Meters().ToDisplayDouble(),6);
            if(direction==1) Assert.Equal(0.1,remaining,6);
            else Assert.InRange(remaining,0,0.01);
        }
    }

    [Fact]
    public void LevelBed_OnlyAHeadDifferenceDrivesExchangeAcrossTileBoundary()
    {
        const int width = 32, count = width*16;
        var area = AreaM2.SquareMeters(count*4);
        var descriptor = new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(1,0), Meter.Zero, Meter.Zero, width, 16, WorldGrid.L0Meters,
            area,area,count,width-1,8,Meter.Create(2800),Meter.Create(2802),Meter.Create(2802));
        var cells = Enumerable.Repeat(Rock(2802), count).ToArray();
        for (int i=4; i<28; ++i) cells[8*width+i] = Rock(2800);
        var grid = new UnifiedBasinStaticGrid(descriptor,cells);
        using var gpu = new GpuWatershedCompute();
        var weather = new RockiesWeatherModel { Override=RockiesWeatherOverride.ClearWarm };
        foreach (bool gradient in new[] {false,true})
        {
            var initial = new UnifiedCell2mDynamic[count];
            for (int i=4; i<28; ++i)
                initial[8*width+i] = Water(gradient ? (i<16 ? 0.09375 : 0.03125) : 0.0625);
            gpu.LoadSubBasin(grid, initial);
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
            var end = gpu.ReadBackFullDynamicState();
            double Volume(int x) => end.Skip(8*width+x).Take(12).Sum(c=>c.SurfaceDepthMeters.Meters().ToDisplayDouble())*4;
            Assert.InRange(Math.Abs(Volume(4)+Volume(16)-6),0,1e-5);
            if (gradient)
                Assert.True(Volume(16) > 1.5);
            else
            {
                Assert.Equal(3,Volume(16),6);
                Assert.All(end, c=>Assert.Equal(Fraction.Zero,c.QxM2PerSec));
            }
        }
    }

    [Fact]
    public void WinterStorm_DepositsSameSnowAtGaugeInTwoDifferentBasinBoxes()
    {
        var weather = new RockiesWeatherModel { Override = RockiesWeatherOverride.WinterSnowstorm };
        using var gpu = new GpuWatershedCompute();
        double Gauge(int n, int offset)
        {
            var area = AreaM2.SquareMeters(n*n*4);
            var basin = new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(n, 0),
                Meter.Create(-offset*2), Meter.Zero, n, n, WorldGrid.L0Meters, area, area, n*n, n-1, 8,
                Meter.Create(3000), Meter.Create(3600), Meter.Create(3000));
            gpu.LoadSubBasin(new UnifiedBasinStaticGrid(basin, Enumerable.Repeat(Rock(3600),n*n).ToArray()));
            gpu.AdvanceCanonicalMinutes(5,weather,WorldTimeSeconds.Zero);
            return gpu.ReadBackFullDynamicState()[n*8+offset].SweMeters.Meters().ToDisplayDouble();
        }
        double snow = Gauge(16,0);
        Assert.True(snow>0);
        Assert.Equal(snow,Gauge(32,8),9);
    }


    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    public void RoutedPulse_TraversesNoncontiguousPagesWithTheSameHeadAndMomentum(bool south,bool sediment)
    {
        const int size=64;
        const int n=3*729;
        // Reversed storage order and a missing corner. The page boundary is
        // neither a tile boundary nor a change in physical bed or material.
        var area=AreaM2.SquareMeters(4*n);
        int Along(int a) => south ? size*a+12 : size*12+a;
        int outlet=Along(53);
        int px=outlet%size/27,pz=outlet/size/27;
        var desc=new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(px,pz),Meter.Zero,Meter.Zero,size,size,WorldGrid.L0Meters,
            area,area,n,outlet%size,outlet/size,Meter.Create(2800),Meter.Create(2802),Meter.Create(2802),maxL3Ix:1,maxL3Iz:1,interiorL3Cells:[(0,1),(1,0),(0,0)],pourPointL3Ix:px,pourPointL3Iz:pz);
        var cells=new UnifiedCell2mStatic[size*size];
        var initial=new UnifiedCell2mDynamic[size*size];
        for(int x=0;x<54;x++)
        for(int z=0;z<54;z++)
            if(x<27 || z<27) cells[z*size+x]=Rock(2802);
        for(int a=12;a<42;a++)
        {
            cells[Along(a)]=sediment ? new UnifiedCell2mStatic(
                Meter.Create(2800+(41-a)*0.02),Meter.Create(0.15),Fraction.Zero,Fraction.One,Fraction.Zero,
                Fraction.Zero,Fraction.One,LeafAreaIndex.Of(Fraction.Zero),Meter.Zero,true,Meter.Create(0.0021))
                : Rock(2800);
            if(a<27) initial[Along(a)]=Water(0.125);
        }
        var dense=new UnifiedBasinStaticGrid(desc,cells);
        var packed=new UnifiedBasinStaticGrid(desc,RefinedBed.Empty,(g,i)=>cells[g.Logical(i)]);
        var weather=new RockiesWeatherModel { Override=RockiesWeatherOverride.ClearWarm };
        using var gpu=new GpuWatershedCompute();
        Meter[] SedimentProfile()
        {
            gpu.PublishResidentHydrology();
            var change=new Meter[30*16];
            for (int a=12;a<42;a++)
                Assert.True(gpu.TryReadBedChanges(desc.CellCenterWorldXMeters(Along(a)%size),
                    desc.CellCenterWorldZMeters(Along(a)/size),change.AsSpan((a-12)*16,16)));
            return change;
        }
        gpu.LoadSubBasin(dense,initial);
        gpu.AdvanceCanonicalMinutes(1,weather,WorldTimeSeconds.Zero);
        if (sediment) gpu.AdvanceCanonicalMinutes(1,weather,WorldTimeSeconds.Seconds(60));
        var reference=gpu.ReadBackFullDynamicState();
        var bed=SedimentProfile();
        gpu.LoadSubBasin(packed,Enumerable.Range(0,n).Select(i=>initial[packed.Logical(i)]).ToArray());
        gpu.AdvanceCanonicalMinutes(1,weather,WorldTimeSeconds.Zero);
        if(sediment)
        {
            string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".bin");
            try
            {
                Assert.True(gpu.SaveToDiskCache(path,42,274,8,weather.Override,60));
                gpu.DiscardRoutingStates();
                Assert.True(gpu.TryLoadFromDiskCache(path,42,274,8,weather.Override,
                    Meter.Create(25),Meter.Create(25),out var loaded,out double seconds));
                Assert.Equal(60,seconds);
                Assert.Equal(desc.Id,loaded!.Id);
                gpu.AdvanceCanonicalMinutes(1,weather,WorldTimeSeconds.Seconds(seconds));
            }
            finally { File.Delete(path); }
        }
        var result=gpu.ReadBackFullDynamicState();
        double volume=result.Sum(c=>(c.SurfaceDepthMeters+c.SoilWaterMeters+c.LossAccumMeters).Meters().ToDisplayDouble())*4;
        Assert.InRange(Math.Abs(volume-7.5),0,2e-5);
        if (sediment)
        {
            var change=SedimentProfile();
            Assert.Equal(bed,change);
            Assert.Contains(change.Take(15*16),dz=>dz<Meter.Zero);
            Assert.Contains(change.Skip(15*16),dz=>dz>Meter.Zero);
            Assert.InRange(Math.Abs(change.Sum(dz=>dz.Meters().ToDisplayDouble())*0.25),0,1e-5);
        }
        else Assert.True(result[packed.Pack(Along(30))].SurfaceDepthMeters>Meter.Zero);
        for(int i=0;i<n;i++)
        {
            var expected=reference[packed.Logical(i)];
            Assert.Equal(expected.SurfaceDepthMeters,result[i].SurfaceDepthMeters);
            Assert.Equal(expected.SoilWaterMeters,result[i].SoilWaterMeters);
            Assert.Equal(expected.QxM2PerSec,result[i].QxM2PerSec);
            Assert.Equal(expected.QzM2PerSec,result[i].QzM2PerSec);
        }
    }

    [Theory]
    [InlineData(0.2, 0.0)]
    [InlineData(0.2, 0.0005)]
    [InlineData(0.02, 0.0)]
    public void SoilLens_FeedsAnUnmarkedDownslopeRillAcrossTileBoundary(double lensMeters, double toeMeters)
    {
        // A planar 1:4 rock slope. Neither rill alignment, discharge nor any
        // open water is supplied. The only available water is in a soil lens.
        const int width=32, height=16, count=width*height, lens=8*width+15;
        var area=AreaM2.SquareMeters(count*4);
        var descriptor=new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(1,0),Meter.Zero,Meter.Zero,width,height,WorldGrid.L0Meters,
            area,area,count,width-1,8,Meter.Create(2840),Meter.Create(2856),Meter.Create(2840));
        var cells=Enumerable.Range(0,count).Select(i=>Rock(2856-(i%width)*0.5)).ToArray();
        UnifiedCell2mStatic SoilAt(int index,double thickness) => new(cells[index].ElevAslMeters,
            Meter.Create(thickness),Fraction.Zero,Fraction.One,Fraction.Zero,Fraction.Zero,Fraction.One,
            LeafAreaIndex.Of(Fraction.Zero),Meter.Zero,true, Meter.Create(0.0021));
        cells[lens]=SoilAt(lens,lensMeters);
        cells[lens+1]=SoilAt(lens+1,toeMeters);
        var grid=new UnifiedBasinStaticGrid(descriptor,cells);
        var weather=new RockiesWeatherModel { Override=RockiesWeatherOverride.ClearWarm };
        using var gpu=new GpuWatershedCompute();
        foreach (bool saturated in new[] { false,true })
        {
            var initial=new UnifiedCell2mDynamic[count];
            var moisture=saturated ? UnifiedWatershedConstants.ThetaE : UnifiedWatershedConstants.ThetaWp;
            Meter stored=Meter.Create(lensMeters)*moisture;
            initial[lens]=new UnifiedCell2mDynamic(Meter.Zero,stored,Meter.Zero,Meter.Zero,
                Fraction.Zero,Fraction.Zero,Meter.Zero,Meter.Zero);
            gpu.LoadSubBasin(grid,initial);
            gpu.AdvanceCanonicalMinutes(1,weather,WorldTimeSeconds.Zero);
            var early=gpu.ReadBackFullDynamicState();
            // The whole first-minute supply from a 2 cm lens is less
            // than a micrometre of equivalent depth on its receiver.
            double unitFlux = lensMeters*lensMeters/(2*3600*2);
            if (toeMeters == 0 && saturated)
            {
                // Leading-order free seepage, integrated over the 2 m face.
                // Storage falls by less than 0.3% over this first minute.
                double supply = unitFlux*2*60;
                double released = 4*early.Sum(c => c.SurfaceDepthMeters.Meters().ToDisplayDouble());
                Assert.InRange(released, 0.99*supply, 1.01*supply);
            }
            int elapsedMinutes=1;
            if (toeMeters>0 && saturated)
            {
                // The fresh toe has empty pores. Over the first few minutes
                // the 0.2 m lens head falls by less than 1%. For the initial
                // head integrate Darcy flow through the contact and exposed
                // aperture. At 1 m/h, dx=2 m this is depth per minute.
                double head=0.5+toeMeters;
                double exposed=lensMeters-toeMeters;
                double input=(head*toeMeters+0.5*exposed*exposed)/(4*60);
                double capacity=toeMeters*UnifiedWatershedConstants.ThetaE.ToDisplayDouble();
                Assert.InRange(early[lens+1].SoilWaterMeters.Meters().ToDisplayDouble()/input,0.99,1.01);
                Assert.All(early,c=>Assert.Equal(0d,c.SurfaceDepthMeters.Meters().ToDisplayDouble()));
                int breakthrough=(int)Math.Ceiling(capacity/input);
                gpu.AdvanceCanonicalMinutes(breakthrough-1,weather,WorldTimeSeconds.Seconds(60));
                var filled=gpu.ReadBackFullDynamicState();
                double released=filled.Sum(c=>c.SurfaceDepthMeters.Meters().ToDisplayDouble());
                // Account for the decrease in lens discharge as its head
                // falls. Compare total transferred depth, including storage.
                Assert.InRange(filled[lens+1].SoilWaterMeters.Meters().ToDisplayDouble()/capacity,0.9999,1.0001);
                Assert.InRange((released+capacity)/(breakthrough*input),0.99,1.01);
                Assert.True(filled[lens+2].SurfaceDepthMeters.Meters() > Fraction.Zero);
                elapsedMinutes=breakthrough;
            }
            else Assert.Equal(saturated, early[lens+2].SurfaceDepthMeters.Meters() > Fraction.Zero);
            gpu.AdvanceCanonicalMinutes(8-elapsedMinutes,weather,WorldTimeSeconds.Seconds(60*elapsedMinutes));
            var end=gpu.ReadBackFullDynamicState();
            // Every loss, including vapor and terminal export, is in the ledger.
            double accounted=end.Sum(c=>(c.SoilWaterMeters+c.SurfaceDepthMeters+c.CanopyStoreMeters+
                c.SweMeters+c.LossAccumMeters).Meters().ToDisplayDouble())*4;
            Assert.InRange(Math.Abs(accounted-stored.Meters().ToDisplayDouble()*4),0,2e-6);
            double open=end.Sum(c=>c.SurfaceDepthMeters.Meters().ToDisplayDouble())*4;
            if (saturated)
            {
                Assert.InRange(open,1e-5,0.1);
                Assert.True(end[lens].SoilWaterMeters < stored);
                // Internal Manning travel time on the 1:4 slope, not
                // experimental evidence for continuous micron-scale flow.
                // Allow one extra 2 m parent cell length for L2 upwind front equilibration across lens+3.
                double normalDepth = Math.Pow(0.045*unitFlux/Math.Sqrt(0.25), 3.0/5.0);
                int arrivalMinutes = (int)Math.Ceiling(8*normalDepth/unitFlux/60);
                if (arrivalMinutes > 8)
                {
                    gpu.AdvanceCanonicalMinutes(arrivalMinutes-8,weather,WorldTimeSeconds.Seconds(8*60));
                    end=gpu.ReadBackFullDynamicState();
                    Assert.InRange(Math.Abs(WatershedExperiment.AccountedWaterM3(end)-4*stored.Meters().ToDisplayDouble()),0,2e-6);
                    Assert.InRange(end[lens+3].QxM2PerSec.ToDisplayDouble()/unitFlux,0.67,1.33);
                    Assert.InRange(end[lens+3].SurfaceDepthMeters.Meters().ToDisplayDouble()/normalDepth,0.67,1.33);
                }
                Assert.True(end[lens+3].QxM2PerSec > Fraction.Zero);
                Assert.True(end[lens+3].SurfaceDepthMeters > Meter.Zero);
            }
            else Assert.Equal(0,open);
        }
    }

    [Fact]
    public void DrySpillway_DrainsIdenticallyAcrossShiftedGroupsAndOddHydraulicBatches()
    {
        // The last of 241 hydraulic steps in each exchange must publish the
        // correct water bank. Padding moves the group seams by one parent
        // while all 16 channel cells retain their physical coordinates.
        UnifiedCell2mDynamic[] Drain(int padding, bool sparse)
        {
            int width = 19 + padding, height = 7 + padding, row = 3 + padding;
            int count = width * height, start = row * width + 3 + padding;
            var area = AreaM2.SquareMeters(count * 4);
            var origin = Meter.Create(-2 * padding);
            var basin = new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(0, 0),
                origin, origin, width, height, WorldGrid.L0Meters, area, area, count, width - 1, row,
                Meter.Create(2800), Meter.Create(2804), Meter.Create(2800), outletStepX: 1);
            var cells = Enumerable.Repeat(Rock(2804), count).ToArray();
            var initial = new UnifiedCell2mDynamic[count];
            for (int x = 0; x < 16; x++)
            {
                cells[start + x] = Rock(2800 + (15 - x) / 16.0);
                if (x < 10) initial[start + x] = Water(0.25);
            }
            using var gpu = new GpuWatershedCompute { ExerciseSparseStorage = sparse };
            gpu.LoadSubBasin(new UnifiedBasinStaticGrid(basin, cells), initial);
            gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero, 964);
            Assert.Equal(964, gpu.LastHydraulicSteps);
            var end = gpu.ReadBackFullDynamicState();
            Assert.True(end[start + 15].LossAccumMeters > Meter.Zero);
            Assert.InRange(Math.Abs(WatershedExperiment.AccountedWaterM3(end) - 10), 0, 1e-4);
            return end[start..(start + 16)];
        }

        Assert.Equal(Drain(0, false), Drain(1, true));
    }

    [Fact]
    public void FloodRelease_PreservesOutletVolumeAcrossHighFlowAndPartialBatches()
    {
        // A 128 m spillway drains a 2 m deep impoundment. The first minute alone
        // exports more than 4,294 cubic metres, followed by a long recession.
        const int w = 64, h = 16, minutes = 31;
        var area = AreaM2.SquareMeters(w*h*4);
        var basin = new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(1,1),
            Meter.Zero, Meter.Zero, w, h, WorldGrid.L0Meters, area, area, w*h, w/2, h-1,
            Meter.Create(2847), Meter.Create(2847), Meter.Create(2847),
            outflowCells: Enumerable.Range((h-1)*w,w).ToArray());
        var grid = new UnifiedBasinStaticGrid(basin, Enumerable.Repeat(Rock(2847),w*h).ToArray());
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(grid, Enumerable.Repeat(Water(2),w*h).ToArray());
        var weather = new RockiesWeatherModel { Override = RockiesWeatherOverride.ClearWarm };
        gpu.AdvanceCanonicalMinutes(1,weather,WorldTimeSeconds.Zero);
        double first = gpu.ReadBackFullDynamicState().Sum(c=>c.LossAccumMeters.Meters().ToDisplayDouble())*4;
        Assert.True(first > uint.MaxValue*1e-6, $"First minute exported {first} cubic metres.");
        gpu.AdvanceCanonicalMinutes(minutes,weather,WorldTimeSeconds.Seconds(60));
        var end=gpu.ReadBackFullDynamicState();
        double exported=end.Sum(c=>c.LossAccumMeters.Meters().ToDisplayDouble())*4;
        double stored=end.Sum(c=>c.SurfaceDepthMeters.Meters().ToDisplayDouble())*4;
        Assert.True(exported>first);
        Assert.InRange(Math.Abs(exported+stored-w*h*8),0,0.5);
    }
}
