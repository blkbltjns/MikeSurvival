using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public class SurfaceStorageTests
{
    private static Meter Center(int cell) => Meter.Create(2 * cell + 1);

    [Fact]
    public void DrySoilReceivingRunoff_AbsorbsLiquidAndReleasesTemporaryVolumes()
    {
        const int row=15, source=row*32+15, toe=source+1;
        var e = new WatershedExperiment((x,z) => z==row && x==15
            ? WatershedExperiment.Bed(2801)
            : z==row && x==16 ? WatershedExperiment.Bed(2800,1)
            : WatershedExperiment.Bed(2802));
        e.Initial[source]=WatershedExperiment.Store(0.0001);
        using var gpu=new GpuWatershedCompute();
        gpu.LoadSubBasin(e.Grid,e.Initial);
        gpu.AdvanceCanonicalMinutes(1,WatershedExperiment.SummerNoon(),WorldTimeSeconds.Zero);
        gpu.PublishResidentHydrology();
        var end=gpu.ReadBackFullDynamicState();
        Assert.True(end[toe].SoilWaterMeters.Meters()>Fraction.Zero);
        Assert.Equal(Fraction.Zero,end[toe].SurfaceDepthMeters.Meters());
        Assert.False(gpu.TryReadWetDepths(Center(16),Center(row),new Meter[16]));
        e.AssertWaterBalance(end);
    }

    [Fact]
    public void PoreWaterStaysCoarse_ThinSurfaceFilmsSplitEvenBelowOneMicrometre()
    {
        // Isolated impermeable rock hollows surrounded by unsaturated soil.
        // Compare initial water, an added film and an empty control across a tile seam.
        var e = new WatershedExperiment((x, z) => z == 15 && x is 15 or 17 or 19
            ? WatershedExperiment.Bed(2800) : WatershedExperiment.Bed(2802, 1));
        for (int i = 0; i < e.Initial.Length; i++)
            if (e.Grid.Cells[i].RegolithDepthMeters > Meter.Zero)
                e.Initial[i] = WatershedExperiment.Store(soil: 0.15);
        const double initialFilm = 2.5e-7, addedFilm = 1e-5;
        e.Initial[15 * WatershedExperiment.Side + 15] = WatershedExperiment.Store(initialFilm);

        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(e.Grid, e.Initial);
        Assert.True(gpu.ApplyWaterDepth2m(Center(17), Center(15), Meter.Create(addedFilm), null, Fraction.One));
        gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        gpu.PublishResidentHydrology();
        var state = gpu.ReadBackFullDynamicState();
        var depths = new Meter[16];
        var upland = state[4 * WatershedExperiment.Side + 4];
        Assert.True(upland.SoilWaterMeters > Meter.Zero);
        Assert.Equal(0d, upland.SurfaceDepthMeters.Meters().ToDisplayDouble());
        Assert.False(gpu.TryReadWetDepths(Center(4), Center(4), depths));
        Assert.False(gpu.TrySampleSurfaceStageAt(Center(4), Center(4), out _));
        Assert.False(gpu.TryReadWetDepths(Center(19), Center(15), depths));

        // Meter equality rounds to a micrometre. Check the actual depths.
        foreach (var (x, film) in new[] { (15, initialFilm), (17, addedFilm) })
        {
            var parent = state[15 * WatershedExperiment.Side + x];
            Assert.InRange(parent.SurfaceDepthMeters.Meters().ToDisplayDouble(), 0.999 * film, 1.001 * film);
            Assert.True(gpu.TryReadWetDepths(Center(x), Center(15), depths));
            Assert.True(gpu.TrySampleSurfaceStageAt(Center(x), Center(15), out var stage));
            Assert.InRange(stage.Meters().ToDisplayDouble() - 2800, 0.999 * film, 1.001 * film);
            Assert.All(depths, d => Assert.InRange(d.Meters().ToDisplayDouble(), 0.999 * film, 1.001 * film));
        }
    }

    [Fact]
    public void ThinFilm_RemainsWetThroughTerrainProjectionAndAdditionalWaterInput()
    {
        using var terrain = TestTerrainCache.CreateWithCachedStageB();
        using var flood = new LiveFlood(terrain);

        // The station is at the parent center, inside child (2,2).
        var children = new Meter[16];
        var (x, z, flow) = flood.Stations.First(s =>
            s.Flow.WaterDepthMeters > Meter.Create(0.01)
            && terrain.TrySampleUnified2mSurfaceWater(s.X, s.Z, out var column, out _, out _, out _)
            && flood.Gpu.TryReadWetDepths(s.X, s.Z, children)
            && children[10] > s.Flow.WaterDepthMeters
            && column > s.Flow.WaterDepthMeters
            && column - s.Flow.WaterDepthMeters < Meter.Create(0.1)
            && s.Flow.WaterDepthMeters == terrain.SampleWatershedWater(s.X, s.Z).WaterDepthMeters);
        var remaining = Meter.Create(2.5e-7);
        // Withdraw the fraction of the water that lowers the measured
        // local surface to a quarter micrometre above the terrain.
        Assert.True(terrain.TrySampleUnified2mSurfaceWater(x, z, out var stock, out _, out _, out _));
        var fraction = (flow.WaterDepthMeters - remaining) / children[10];
        Assert.True(flood.Gpu.ApplyWaterDepth2m(x, z, -(stock * fraction), null, Fraction.One));
        flood.Gpu.PublishResidentHydrology();

        double Film()
        {
            Assert.True(terrain.SampleWatershedWater(x, z).IsSubmerged);
            Assert.True(terrain.DynamicWater.TrySampleDynamic(x, z, out var point));
            Assert.True(point.IsWet);
            return point.WaterDepthMeters.Meters().ToDisplayDouble();
        }

        double before = Film();
        Assert.InRange(before, 2.4e-7, 2.6e-7);
        terrain.DynamicWater.AddWaterVolume(x, z, Meter.Create(1), Meter.Create(2e-7));
        double after = Film();
        Assert.InRange(after - before, 1.4e-7, 1.8e-7);
    }

    [Fact]
    public void RockBench_PartialFreezeRetainsLiquid_FullFreezeReleasesSlots_ThawRestoresVolume()
    {
        // The uniform film covers four tiles. There is no soil or other water source.
        const double film = 1e-5;
        static bool OnBench(int x, int z) => x is >= 10 and <= 20 && z is >= 10 and <= 20;
        var e = new WatershedExperiment((x, z) => WatershedExperiment.Bed(OnBench(x, z) ? 2800 : 2802));
        for (int i = 0; i < e.Initial.Length; i++)
            if (OnBench(i % WatershedExperiment.Side, i / WatershedExperiment.Side))
                e.Initial[i] = WatershedExperiment.Store(film);
        var cold = new RockiesWeatherModel(20260412, startDayOfYear: Fraction.Of(20), startHourOfDay: HourOfDay.Hours(2))
        {
            Override = RockiesWeatherOverride.FreezingNight
        };
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(e.Grid, e.Initial);
        var depths = new Meter[16];
        for (int minute = 0; minute < 4; minute++)
        {
            bool freezing = minute is 1 or 2;
            var forcing = freezing ? cold : WatershedExperiment.SummerNoon();
            var time = WorldTimeSeconds.Seconds(60 * minute);
            var weather = forcing.SampleAt(Center(15), Center(15), Meter.Create(2800), time);
            Assert.Equal(Fraction.Zero, weather.PrecipRateMmPerHour);
            Assert.Equal(freezing, weather.AirTempC < TempC.C(0));

            gpu.AdvanceCanonicalMinutes(1, forcing, time);
            gpu.PublishResidentHydrology();
            var state = gpu.ReadBackFullDynamicState();
            e.AssertWaterBalance(state);
            for (int z = 10; z <= 20; z++)
            for (int x = 10; x <= 20; x++)
            {
                var cell = state[z * WatershedExperiment.Side + x];
                double liquid = cell.SurfaceDepthMeters.Meters().ToDisplayDouble();
                double ice = cell.IceThicknessMeters.Meters().ToDisplayDouble();
                bool active = gpu.TryReadWetDepths(Center(x), Center(z), depths);
                Assert.InRange(liquid + 0.917 * ice, 0.999 * film, 1.001 * film);
                if (minute == 2)
                {
                    Assert.True(liquid == 0 && !active,
                        $"Frozen cell ({x},{z}) retained {liquid:R} m of water, ice {ice:R} m, slot active {active}.");
                }
                else
                {
                    Assert.True(active && liquid > 0);
                    if (minute == 1) Assert.True(ice > 0 && liquid < film);
                    else Assert.Equal(0d, ice);
                    Assert.All(depths, d => Assert.InRange(d.Meters().ToDisplayDouble(), 0.999 * liquid, 1.001 * liquid));
                }
            }
            double atCenter = gpu.SampleSurfaceIceMeters(Center(15), Center(15)).Meters().ToDisplayDouble();
            Assert.Equal(freezing, atCenter > 0);
            Assert.Equal(minute != 2, gpu.TrySampleSurfaceStageAt(Center(15), Center(15), out _));
        }
    }
}
