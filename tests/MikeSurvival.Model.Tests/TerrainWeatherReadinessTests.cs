using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class TerrainWeatherReadinessTests
{
    [Fact]
    public void RealTreeAcrossWatershedEdge_ResolvesOutsideWeatherLockAndPreservesBodyClock()
    {
        // Three small natural catchments. The first page owns trees whose exact
        // elevation uses positive interpolation weights on the western page.
        const int ix = -29, iz = -42;
        Meter x = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, ix);
        Meter z = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, iz);
        using var gpu = new GpuStageBCompute(new WatershedGpuBudget());
        using var field = new TerrainField(20260412);
        field.AttachStageBCompute(gpu);
        var stage = field.LocalFluvialErosion.StageBCoverage;
        using var other = new TerrainField(field);

        TerrainWorld AtSite(TerrainField site)
        {
            var state = new TerrainWorldState { PositionXMeters = x, PositionZMeters = z, HourOfDay = HourOfDay.Hours(12) };
            var world = new TerrainWorld(site, new BodyState(), state, new WorldClock(state.HourOfDay), WorldSeconds.Seconds(0.25))
            {
                UseDynamicWeather = true,
            };
            world.ResetWeather(Fraction.Of(274), state.HourOfDay);
            return world;
        }
        using var live = AtSite(field);
        using var reference = AtSite(other);
        var vegetation = field.GetCellFeatures(ix, iz);
        Assert.Equal(vegetation.Trees.ToArray(), other.GetCellFeatures(ix, iz).Trees.ToArray());
        Assert.Contains(vegetation.Trees.ToArray(), tree =>
            !stage.TrySampleSolvedAt(tree.XMeters, tree.ZMeters, false, out _));
        var baseline = live.Body.State.ToDictionary();

        // Hold the producer at real publication so even a fast GPU exposes the
        // concurrent epoch reset. The weather lock must be free here.
        using var committed = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        bool timedOut = false;
        void OnCommit(UnifiedSubBasinDescriptor basin)
        {
            committed.Set();
            timedOut = !release.Wait(TimeSpan.FromSeconds(5));
        }
        stage.SubBasinCommitted += OnCommit;
        live.StartAsyncWeatherWindWorker();
        try
        {
            Assert.False(live.TryPrepareLocalWeather());
            Assert.True(committed.Wait(TimeSpan.FromSeconds(5)));
            Assert.Equal(((long)ix - 1, (long)iz), live.PendingWeatherPage!.Value);
            foreach (var world in new[] { live, reference })
            {
                world.State.PositionZMeters = z + Meter.Create(0.25);
                world.ResetWeather(Fraction.Of(273), HourOfDay.Hours(13));
                world.Terrain.DynamicWater.ModifyBed(x, z, Meter.Create(2), Meter.Create(0.15));
            }
            live.SyncDynamicEnvironment();
            Assert.Equal(Second.Zero, live.Weather.SimTimeSeconds);
            Assert.Equal(WorldSeconds.Zero, live.State.ElapsedSeconds);
            Assert.Empty(live.Events);
            Assert.Equal(baseline, live.Body.State.ToDictionary());
        }
        finally
        {
            release.Set();
            stage.SubBasinCommitted -= OnCommit;
        }
        Assert.True(SpinWait.SpinUntil(live.TryPrepareLocalWeather, TimeSpan.FromSeconds(5)));
        Assert.False(timedOut);
        Assert.Equal(2, stage.TerrainSolvesCompleted);

        for (int i = 0; i < 8; ++i)
        {
            foreach (var world in new[] { live, reference })
            {
                if (i == 2) world.SetMovement(SpeedMps.Mps(Fraction.One), Fraction.One, Fraction.Zero, LoadKg.Zero, LoadKg.Zero);
                if (i == 4) world.Terrain.DynamicWater.ModifyBed(world.State.PositionXMeters,
                    world.State.PositionZMeters, Meter.Create(2), Meter.Create(0.30));
            }
            Assert.True(live.Advance(Second.Create(0.25), out var unspent));
            Assert.Equal(Second.Zero, unspent);
            reference.Advance(Second.Create(0.25));
            CheckEquivalent();
        }

        foreach (var world in new[] { live, reference })
        {
            world.State.PositionXMeters = x + Meter.Create(17.78);
            world.State.PositionZMeters = z;
            world.SetMovement(SpeedMps.Mps(Fraction.One), Fraction.Zero, Fraction.One, LoadKg.Zero, LoadKg.Zero);
        }
        Assert.True(live.Advance(Second.Create(0.1), out var carry));
        Assert.Equal(Second.Zero, carry);
        reference.Advance(Second.Create(0.1));
        live.SyncDynamicEnvironment();
        Assert.True(SpinWait.SpinUntil(live.TryPrepareLocalWeather, TimeSpan.FromSeconds(4)));
        var beforeWeather = live.Weather.SimTimeSeconds;
        live.SetWeatherHourOfDayWithinCurrentDay(HourOfDay.Hours(7));
        reference.SetWeatherHourOfDayWithinCurrentDay(HourOfDay.Hours(7));
        reference.ForceSyncDynamicEnvironmentNow();
        // A paused bridge refresh does not run the gameplay preflight.
        Assert.True(SpinWait.SpinUntil(() =>
        {
            live.SyncDynamicEnvironment();
            return live.Environment.Equals(reference.Environment);
        }, TimeSpan.FromSeconds(4)));
        Assert.Equal(beforeWeather, live.Weather.SimTimeSeconds);
        CheckEquivalent();
        Assert.True(live.TryPrepareLocalWeather());

        // A heading change after the host preflight projects east across a
        // second unresolved boundary. The frame spans two body steps.
        foreach (var world in new[] { live, reference })
            world.SetMovement(SpeedMps.Mps(Fraction.One), Fraction.One, Fraction.Zero, LoadKg.Zero, LoadKg.Zero);
        var caller = Thread.CurrentThread;
        Thread? publisher = null;
        committed.Reset();
        void Watch(UnifiedSubBasinDescriptor _)
        {
            publisher = Thread.CurrentThread;
            committed.Set();
        }
        stage.SubBasinCommitted += Watch;
        Second request = Second.Create(0.4);
        Second remaining;
        try
        {
            Assert.False(live.Advance(request, out remaining));
            Assert.Equal(request, remaining);
            Assert.True(committed.Wait(TimeSpan.FromSeconds(5)));
        }
        finally { stage.SubBasinCommitted -= Watch; }
        Assert.NotSame(caller, publisher);
        live.ShutdownAsyncWeatherWindWorker();
        Assert.Equal(3, stage.TerrainSolvesCompleted);
        CheckEquivalent();

        live.StartAsyncWeatherWindWorker();
        Assert.True(SpinWait.SpinUntil(() =>
        {
            var complete = live.Advance(remaining, out var retry);
            remaining = retry;
            return complete;
        }, TimeSpan.FromSeconds(5)));
        Assert.Equal(Second.Zero, remaining);
        reference.Advance(request);
        Assert.Equal(WorldSeconds.Seconds(2.5), live.State.ElapsedSeconds);
        Assert.Equal(WorldSeconds.Zero, live.State.PendingSeconds);
        CheckEquivalent();

        // A fresh substep, mode switch and idle frame must not contain any
        // repeated steering, loading debt or second copy of a transition.
        Assert.True(live.Advance(Second.Create(0.125), out carry));
        Assert.Equal(Second.Zero, carry);
        reference.Advance(Second.Create(0.125));
        live.SetIdle(LoadKg.Zero, LoadKg.Zero);
        reference.SetIdle(LoadKg.Zero, LoadKg.Zero);
        Assert.True(live.Advance(Second.Create(0.125), out carry));
        Assert.Equal(Second.Zero, carry);
        reference.Advance(Second.Create(0.125));
        CheckEquivalent();

        void CheckEquivalent()
        {
            Assert.Equal(reference.State.ToDictionary(), live.State.ToDictionary());
            Assert.Equal(reference.Weather.SimTimeSeconds, live.Weather.SimTimeSeconds);
            Assert.Equal(reference.Events, live.Events);
            Assert.Equal(reference.CurrentLocalWind, live.CurrentLocalWind);
            Assert.Equal(reference.CurrentMicroShelter, live.CurrentMicroShelter);
            Assert.Equal(reference.CurrentSnowSupport, live.CurrentSnowSupport);
            Assert.Equal(reference.CurrentPrecipitation, live.CurrentPrecipitation);
            Assert.Equal(reference.Environment, live.Environment);
            Assert.Equal(reference.Body.State.ToDictionary(), live.Body.State.ToDictionary());
        }
    }
}
