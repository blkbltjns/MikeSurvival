using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class WatershedRoutingHistoryTests
{
    [Fact]
    public async Task PageMotion_RepositionsClipWithoutInvalidatingWaterUntilEditOrOutletSwitch()
    {
        using var gpu = new GpuWatershedCompute();
        var lake = new WatershedExperiment((x,z) => WatershedExperiment.Bed(2800));
        Array.Fill(lake.Initial, WatershedExperiment.Store(depth:0.12));
        var d = lake.Grid.Descriptor;
        gpu.LoadSubBasin(lake.Grid, lake.Initial);
        gpu.PreparePrimarySwitch(d.Id);
        gpu.PublishResidentHydrology();
        int original = gpu.PublicationRevision;
        var sun = WatershedExperiment.SummerNoon();
        async Task<GpuWatershedCompute.LiveClipmapSnapshot> Move(double x)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            gpu.PostCoalescedLiveRequest(new GpuWatershedCompute.CoalescedLiveRequest
                { WorldX = x, WorldZ = 15, SyncResidents = true, PublishHydrology = true, DoClip = true },
                request =>
                {
                    try
                    {
                        gpu.ExecuteAsyncLiveTickAndPack(request.WorldX,request.WorldZ,1,0,sun,
                            WorldTimeSeconds.Zero,request.PublishHydrology,request.DoClip);
                        done.TrySetResult();
                    }
                    catch (Exception e) { done.TrySetException(e); }
                });
            await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(gpu.TryConsumeLatestLiveClipmap(out var clip));
            return clip!;
        }
        var near = await Move(23);
        var within = await Move(25);
        var across = await Move(29); // x=27 m is the boundary between the first two L3 pages.
        Assert.True(across.OriginWorldXZ.X > within.OriginWorldXZ.X &&
                    within.OriginWorldXZ.X > near.OriginWorldXZ.X);
        Assert.Equal(original, gpu.PublicationRevision);
        Assert.True(gpu.UploadTerrainDelta2m(Meter.Create(29), Meter.Create(15), Meter.Create(0.02)));
        await Move(29);
        Assert.True(gpu.PublicationRevision > original);
        int edited = gpu.PublicationRevision;
        var next = new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(3,0),
            Meter.Create(162), Meter.Zero, 32, 32, WorldGrid.L0Meters, d.DrainageAreaM2,
            d.DrainageAreaM2, 1024, 0, 0, d.MinElevAslMeters, d.MaxElevAslMeters, d.PourPointElevAslMeters);
        gpu.PreparePrimarySwitch(next.Id);
        gpu.LoadAdditionalSubBasin(new UnifiedBasinStaticGrid(next, lake.Grid.Cells),lake.Initial);
        Assert.True(gpu.TrySetPrimaryResidentSubBasin(next.Id));
        await Move(177);
        Assert.True(gpu.PublicationRevision > edited);
        Assert.True(gpu.TrySampleSurfaceStageAt(Meter.Create(177), Meter.Create(15), out _));
        Assert.False(gpu.TrySampleSurfaceStageAt(Meter.Create(29), Meter.Create(15), out _));
    }

    [Fact]
    public async Task CrossingAndReturningBeforeDispatch_RoutesThroughBothWeatherIntervalsAtLatestPosition()
    {
        using var gpu = new GpuWatershedCompute();
        var lake = new WatershedExperiment((x,z) => WatershedExperiment.Bed(2800, soil: 0.2));
        var id = lake.Grid.Descriptor.Id;
        var cold = WatershedExperiment.SummerNoon();
        cold.Override = RockiesWeatherOverride.WinterSnowstorm;
        var sun = WatershedExperiment.SummerNoon();
        gpu.LoadSubBasin(lake.Grid, lake.Initial);
        gpu.AdvanceCanonicalMinutes(1, cold, WorldTimeSeconds.Zero);
        gpu.AdvanceCanonicalMinutes(1, sun, WorldTimeSeconds.Seconds(60));
        var expected = gpu.ReadBackFullDynamicState();
        Assert.True(WatershedExperiment.AccountedWaterM3(expected) > 0);

        gpu.LoadSubBasin(lake.Grid, lake.Initial);
        gpu.PreparePrimarySwitch(id);
        var forcing = new WatershedRoutingHistory(20260412, 170, 12, cold.Override)
            .WithWeather(1, 170, 12, sun.Override);
        using var gate = new ManualResetEventSlim();
        using var ready = new ManualResetEventSlim();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gpu.EnqueueLowPriorityWork(() =>
        {
            ready.Set();
            gate.Wait(TimeSpan.FromSeconds(10));
        });
        try
        {
            Assert.True(ready.Wait(TimeSpan.FromSeconds(10)));
            gpu.PostCoalescedLiveRequest(new GpuWatershedCompute.CoalescedLiveRequest
            {
                WorldX = 170, DeltaMinutes = 1, SyncResidents = true
            }, _ => done.TrySetException(new InvalidOperationException("Obsolete crossing dispatched.")));
            gpu.PostCoalescedLiveRequest(new GpuWatershedCompute.CoalescedLiveRequest
            {
                WorldX = 10, WorldZ = 10, StartMinuteForTick = 1, DeltaMinutes = 1
            }, request =>
            {
                try
                {
                    Assert.True(request.SyncResidents);
                    Assert.Equal(10, request.WorldX);
                    long last = request.StartMinuteForTick + request.DeltaMinutes - 1;
                    Assert.True(forcing.ReplayTo(gpu, id, last, () => false));
                    gpu.ExecuteAsyncLiveTickAndPack(request.WorldX,request.WorldZ,1,1,forcing.At(last),
                        WorldTimeSeconds.Seconds(last * 60),true,true);
                    done.TrySetResult();
                }
                catch (Exception ex) { done.TrySetException(ex); }
            });
        }
        finally { gate.Set(); }
        await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(2, gpu.GetCanonicalMinute(id));
        Assert.Equal(expected, gpu.ReadBackFullDynamicState());
    }

    [Fact]
    public void PausedWatershed_AfterInterruptedReplayMatchesContinuousWeatherAndPlayerEdit()
    {
        using var gpu = new GpuWatershedCompute();
        var lake = new WatershedExperiment((x,z) =>
            WatershedExperiment.Bed(x is 0 or 31 || z is 0 or 31 ? 2802 : 2800, soil: 0.1));
        for (int i = 0; i < lake.Initial.Length; i++)
            lake.Initial[i] = WatershedExperiment.Store(soil: 0.025, depth: i == 16 * 32 + 16 ? 0.07 : 0);
        var d = lake.Grid.Descriptor;
        void Begin()
        {
            gpu.LoadSubBasin(lake.Grid, lake.Initial);
            gpu.PreparePrimarySwitch(d.Id);
            gpu.PublishResidentHydrology();
            Assert.True(gpu.UploadTerrainDelta2m(d.CellCenterWorldXMeters(16),
                d.CellCenterWorldZMeters(16), Meter.Create(-0.012)));
        }
        Begin();
        var snow = WatershedExperiment.SummerNoon();
        snow.Override = RockiesWeatherOverride.WinterSnowstorm;
        var sun = WatershedExperiment.SummerNoon();
        gpu.AdvanceCanonicalMinutes(2, snow, WorldTimeSeconds.Zero);
        gpu.AdvanceCanonicalMinutes(2, sun, WorldTimeSeconds.Seconds(120));
        var uninterrupted = gpu.ReadBackFullDynamicState();
        Assert.True(WatershedExperiment.AccountedWaterM3(uninterrupted) >
                    WatershedExperiment.AccountedWaterM3(lake.Initial));

        Begin();
        var history = new WatershedRoutingHistory(20260412, 170, 12, RockiesWeatherOverride.Auto)
            .WithWeather(0, 170, 12, snow.Override)
            .WithWeather(2, 170, 12, sun.Override);
        Assert.Equal(RockiesWeatherOverride.Auto, history.EpochWeather.Override);
        Assert.True(history.ReplayTo(gpu, d.Id, 1, () => false));
        gpu.PublishResidentHydrology();
        var far = new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(3,0),
            Meter.Create(162), Meter.Zero, 32, 32, WorldGrid.L0Meters, d.DrainageAreaM2,
            d.DrainageAreaM2, 1024, 0, 0, d.MinElevAslMeters, d.MaxElevAslMeters, d.PourPointElevAslMeters);
        gpu.PreparePrimarySwitch(far.Id);
        gpu.LoadAdditionalSubBasin(new UnifiedBasinStaticGrid(far, lake.Grid.Cells), lake.Initial);
        Assert.True(gpu.TrySetPrimaryResidentSubBasin(far.Id));
        Assert.True(history.ReplayTo(gpu, far.Id, 3, () => false));
        Assert.Equal(1, gpu.GetCanonicalMinute(d.Id));
        gpu.PreparePrimarySwitch(d.Id);
        Assert.True(gpu.TrySetPrimaryResidentSubBasin(d.Id));
        Assert.False(history.ReplayTo(gpu, d.Id, 4, () => gpu.GetCanonicalMinute(d.Id) == 2));
        gpu.PreparePrimarySwitch(far.Id);
        Assert.True(gpu.TrySetPrimaryResidentSubBasin(far.Id));
        Assert.True(history.ReplayTo(gpu, far.Id, 4, () => false));
        Assert.Equal(2, gpu.GetCanonicalMinute(d.Id));
        gpu.PreparePrimarySwitch(d.Id);
        Assert.True(gpu.TrySetPrimaryResidentSubBasin(d.Id));
        Assert.True(history.ReplayTo(gpu, d.Id, 4, () => false));
        Assert.Equal(uninterrupted, gpu.ReadBackFullDynamicState());
        gpu.DiscardRoutingStates();
        Assert.Equal(-1, gpu.GetCanonicalMinute(d.Id));
        Assert.Equal(-1, gpu.GetCanonicalMinute(far.Id));
    }
}
