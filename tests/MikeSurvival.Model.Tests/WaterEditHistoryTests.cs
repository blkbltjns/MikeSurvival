using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class WaterEditHistoryTests
{
    private static readonly Meter X = Meter.Create(63), Z = Meter.Create(32), R = Meter.Create(1.25), D = Meter.Create(0.22);
    private static (UnifiedBasinStaticGrid Grid, UnifiedCell2mDynamic[] Water) Lake(int origin = -1, int width = 32, double bedAslMeters = 2500)
    {
        var bed = Enumerable.Repeat(WatershedExperiment.Bed(bedAslMeters, soil: 0.01), width*32).ToArray();
        var water = Enumerable.Repeat(WatershedExperiment.Store(depth: 0.125), width*32).ToArray();
        var h = Meter.Create(bedAslMeters);
        var area = AreaM2.SquareMeters(4*width*32);
        var desc = new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(origin, 0),
            Meter.Create(origin), Meter.Create(-1), width, 32, WorldGrid.L0Meters, area, area,
            width*32, 0, 0, h, h, h, outflowCells: []);
        return (new UnifiedBasinStaticGrid(desc, bed), water);
    }

    [Fact]
    public void UnsupportedFootprint_DoesNotMutateAnyGroundOrWater()
    {
        using var field = new TerrainField();
        using var gpu = new GpuWatershedCompute();
        var (grid, wet) = Lake();
        gpu.LoadSubBasin(grid, wet);
        gpu.PreparePrimarySwitch(grid.Descriptor.Id);
        gpu.PublishResidentHydrology();
        field.AttachUnified2mHydrology(gpu);
        var view = field.DynamicWater;
        var revision = gpu.PublicationRevision;
        var near = Meter.Create(62);
        Assert.True(gpu.TrySampleSurfaceStageAt(near, Z, out var before));
        Assert.Throws<WaterInputUnavailableException>(() => view.ModifyBed(X, Z, R, D));
        Assert.True(gpu.TrySampleSurfaceStageAt(near, Z, out var after));
        Assert.Throws<WaterInputUnavailableException>(() => view.AddWaterVolume(X, Z, R, D));
        var volume = WatershedExperiment.AccountedWaterM3(gpu.ReadBackFullDynamicState()) - WatershedExperiment.AccountedWaterM3(wet);
        Assert.Equal(before, after);
        Assert.Equal(0, volume);
        Assert.Equal(0, view.BedRevision);
        Assert.Equal(revision, gpu.PublicationRevision);
        Assert.Equal(Meter.Zero, view.SampleBedDeltaMeters(X, Z));
    }

    [Fact]
    public void RebuildAfterPageMotion_ReplaysEarthAndLiquidOnceInOrder()
    {
        using var field = new TerrainField();
        using var gpu = new GpuWatershedCompute();
        var view = field.DynamicWater;
        var (grid, wet) = Lake(width: 64);
        var id = grid.Descriptor.Id;
        var history = new WatershedRoutingHistory(field.Seed, 170, 12, RockiesWeatherOverride.ClearWarm);
        Meter west = Meter.Create(62), east = Meter.Create(64), seam = Meter.Create(27);
        Meter Stage(Meter x)
        {
            Assert.True(gpu.TrySampleSurfaceStageAt(x, Z, out var stage));
            return stage;
        }
        void Start(UnifiedBasinStaticGrid domain, UnifiedCell2mDynamic[] water, WatershedRoutingHistory timeline)
        {
            gpu.LoadSubBasin(domain, water);
            gpu.PreparePrimarySwitch(domain.Descriptor.Id);
            Assert.True(timeline.ReplayTo(gpu, domain.Descriptor.Id, 0, () => false));
            gpu.PublishResidentHydrology();
        }
        Start(grid, wet, history);
        field.AttachUnified2mHydrology(gpu);
        Meter initial = Stage(west);
        view.ModifyBed(X, Z, R, D);
        Meter raised = Stage(west);
        Assert.True(raised > initial);
        Assert.Equal(raised, Stage(east));
        var fineDelta = view.SampleBedDeltaMeters(X, Z);
        Assert.True(fineDelta > Meter.Zero);
        view.AddWaterVolume(seam, Z, R, D);
        Assert.True(WatershedExperiment.AccountedWaterM3(gpu.ReadBackFullDynamicState()) >
            WatershedExperiment.AccountedWaterM3(wet));
        gpu.AdvanceCanonicalMinutes(1, history.At(0), WorldTimeSeconds.Zero);
        gpu.PublishResidentHydrology();
        history = history.WithWeather(1, 170, 12, RockiesWeatherOverride.WinterSnowstorm);
        // A withdrawal followed by a refill is sensitive to order.
        view.AddWaterVolume(seam, Z, R, Meter.Create(-2));
        view.AddWaterVolume(seam, Z, R, Meter.Create(0.04));
        view.ModifyBed(seam, Z, R, D);
        var midpoint = gpu.ReadBackFullDynamicState();
        gpu.AdvanceCanonicalMinutes(1, history.At(1), WorldTimeSeconds.Seconds(60));
        gpu.PublishResidentHydrology();
        var uninterrupted = gpu.ReadBackFullDynamicState();

        gpu.DiscardRoutingStates();
        Start(grid, wet, history);
        Assert.Equal(raised, Stage(east));
        Assert.False(history.ReplayTo(gpu, id, 2, () => gpu.GetCanonicalMinute(id) == 1));
        Assert.Equal(midpoint, gpu.ReadBackFullDynamicState());
        var (far, farWet) = Lake(201);
        gpu.PreparePrimarySwitch(far.Descriptor.Id);
        gpu.LoadAdditionalSubBasin(far, farWet);
        Assert.True(gpu.TrySetPrimaryResidentSubBasin(far.Descriptor.Id));
        Assert.True(history.ReplayTo(gpu, far.Descriptor.Id, 0, () => false));
        Assert.Equal(farWet, gpu.ReadBackFullDynamicState());
        gpu.PreparePrimarySwitch(id);
        Assert.True(gpu.TrySetPrimaryResidentSubBasin(id));
        Assert.True(history.ReplayTo(gpu, id, 2, () => false));
        Assert.True(history.ReplayTo(gpu, id, 2, () => false));
        Assert.Equal(uninterrupted, gpu.ReadBackFullDynamicState());
        Assert.Equal(fineDelta, view.SampleBedDeltaMeters(X, Z));

        // A partial rebuild cannot replay only the western half of an action.
        gpu.DiscardRoutingStates();
        var (partial, partialWet) = Lake();
        gpu.LoadSubBasin(partial, partialWet);
        gpu.PreparePrimarySwitch(partial.Descriptor.Id);
        Assert.False(history.ReplayTo(gpu, partial.Descriptor.Id, 2, () => false, out var missing));
        Assert.True(missing.HasValue);
        Assert.Equal(east, missing.Value.XMeters);
        Assert.Equal(0, gpu.GetCanonicalMinute(partial.Descriptor.Id));
        Assert.Equal(partialWet, gpu.ReadBackFullDynamicState());
        Assert.Throws<WaterInputUnavailableException>(() => gpu.PublishResidentHydrology());
        gpu.DiscardRoutingStates();

        // The entire action remains available. A season change keeps its
        // displacement even when both storage origin and underlying bed change.
        var (shift, shiftWet) = Lake(-33, 64, 2501);
        Start(shift, shiftWet, history.WithCalendarReset(121, 14, RockiesWeatherOverride.Auto));
        Assert.Equal(raised + Meter.Create(1), Stage(east));
        Assert.Equal(shiftWet, gpu.ReadBackFullDynamicState());
        gpu.DiscardRoutingStates();
        field.AttachUnified2mHydrology(null);
        Start(shift, shiftWet, new WatershedRoutingHistory(field.Seed, 121, 14, RockiesWeatherOverride.Auto));
        Assert.Equal(initial + Meter.Create(1), Stage(east));
    }
}
