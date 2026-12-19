using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public class SurfaceStorageTests
{
    private const int CenterSubcellIndex = 2 * 4 + 2;

    [Fact]
    public void DrySoilReceivingRunoff_AbsorbsLiquidAndReleasesTemporaryVolumes()
    {
        const int row = 15;
        int source = WatershedExperiment.CellIndex(15, row);
        int toe = source + 1;
        var e = new WatershedExperiment((x, z) => z == row && x == 15
            ? WatershedExperiment.Bed(2801)
            : z == row && x == 16 ? WatershedExperiment.Bed(2800, regolithDepthMeters: 1)
            : WatershedExperiment.Bed(2802));
        e.Initial[source] = WatershedExperiment.Store(0.0001);

        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(e.Grid, e.Initial);
        gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        gpu.PublishResidentHydrology();
        UnifiedCell2mDynamic[] end = gpu.ReadBackFullDynamicState();

        Assert.True(end[toe].SoilWaterMeters.Meters() > Fraction.Zero);
        Assert.Equal(Fraction.Zero, end[toe].SurfaceDepthMeters.Meters());
        Assert.False(gpu.TryReadWetDepths(
            WatershedExperiment.CellCenterMeters(16),
            WatershedExperiment.CellCenterMeters(row),
            new Meter[16]));
        e.AssertWaterBalance(end);
    }

    [Fact]
    public void PoreWaterStaysCoarse_ThinSurfaceFilmsSplitEvenBelowOneMicrometer()
    {
        // Isolated impermeable rock hollows surrounded by unsaturated soil.
        // Compare initial water, an added film and an empty control across a tile seam.
        var e = new WatershedExperiment((x, z) => z == 15 && x is 15 or 17 or 19
            ? WatershedExperiment.Bed(2800)
            : WatershedExperiment.Bed(2802, regolithDepthMeters: 1));
        for (int i = 0; i < e.Initial.Length; i++)
        {
            if (e.Grid.Cells[i].RegolithDepthMeters > Meter.Zero)
                e.Initial[i] = WatershedExperiment.Store(soilWaterMeters: 0.15);
        }

        const double initialFilmMeters = 2.5e-7, addedFilmMeters = 1e-5;
        e.Initial[WatershedExperiment.CellIndex(15, 15)] = WatershedExperiment.Store(initialFilmMeters);

        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(e.Grid, e.Initial);
        Assert.True(gpu.ApplyWaterDepth2m(
            WatershedExperiment.CellCenterMeters(17),
            WatershedExperiment.CellCenterMeters(15),
            Meter.Create(addedFilmMeters), null, Fraction.One));
        gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        gpu.PublishResidentHydrology();

        UnifiedCell2mDynamic[] state = gpu.ReadBackFullDynamicState();
        var depths = new Meter[16];
        UnifiedCell2mDynamic upland = state[WatershedExperiment.CellIndex(4, 4)];
        Assert.True(upland.SoilWaterMeters > Meter.Zero);
        Assert.Equal(0d, upland.SurfaceDepthMeters.Meters().ToDisplayDouble());
        Assert.False(gpu.TryReadWetDepths(WatershedExperiment.CellCenterMeters(4), WatershedExperiment.CellCenterMeters(4), depths));
        Assert.False(gpu.TrySampleSurfaceStageAt(WatershedExperiment.CellCenterMeters(4), WatershedExperiment.CellCenterMeters(4), out _));
        Assert.False(gpu.TryReadWetDepths(WatershedExperiment.CellCenterMeters(19), WatershedExperiment.CellCenterMeters(15), depths));

        // Meter equality rounds to a micrometer. Check the actual depths.
        foreach (var (x, filmMeters) in new[] { (15, initialFilmMeters), (17, addedFilmMeters) })
        {
            UnifiedCell2mDynamic parent = state[WatershedExperiment.CellIndex(x, 15)];
            Assert.InRange(parent.SurfaceDepthMeters.Meters().ToDisplayDouble(), 0.999 * filmMeters, 1.001 * filmMeters);
            Assert.True(gpu.TryReadWetDepths(WatershedExperiment.CellCenterMeters(x), WatershedExperiment.CellCenterMeters(15), depths));
            Assert.True(gpu.TrySampleSurfaceStageAt(WatershedExperiment.CellCenterMeters(x), WatershedExperiment.CellCenterMeters(15), out Meter stage));
            Assert.InRange(stage.Meters().ToDisplayDouble() - 2800, 0.999 * filmMeters, 1.001 * filmMeters);
            Assert.All(depths, d => Assert.InRange(d.Meters().ToDisplayDouble(), 0.999 * filmMeters, 1.001 * filmMeters));
        }
    }

    [Fact]
    public void ThinFilm_RemainsWetThroughTerrainProjectionAndAdditionalWaterInput()
    {
        using TerrainField terrain = TestTerrainCache.CreateWithCachedStageB();
        using var flood = new LiveFlood(terrain);

        // The station is at the parent center, inside subcell (2, 2) = index 2 * 4 + 2.
        var children = new Meter[16];
        Meter stationX = Meter.Zero, stationZ = Meter.Zero;
        WaterSample stationFlow = default;
        bool foundStation = false;
        foreach ((Meter sx, Meter sz, WaterSample sf) in flood.Stations)
        {
            if (sf.WaterDepthMeters > Meter.Create(0.01)
                && terrain.TrySampleUnified2mSurfaceWater(sx, sz, out Meter column, out _, out _, out _)
                && flood.Gpu.TryReadWetDepths(sx, sz, children)
                && children[CenterSubcellIndex] > sf.WaterDepthMeters
                && column > sf.WaterDepthMeters
                && column - sf.WaterDepthMeters < Meter.Create(0.1)
                && sf.WaterDepthMeters == terrain.SampleWatershedWater(sx, sz).WaterDepthMeters)
            {
                stationX = sx;
                stationZ = sz;
                stationFlow = sf;
                foundStation = true;
                break;
            }
        }
        Assert.True(foundStation, "Expected a flooded station with subcell depth exceeding mean parent depth.");

        Meter remainingMeters = Meter.Create(2.5e-7);
        // Withdraw the fraction of the water that lowers the measured
        // local surface to a quarter micrometer above the terrain.
        Assert.True(terrain.TrySampleUnified2mSurfaceWater(stationX, stationZ, out Meter stockMeters, out _, out _, out _));
        Fraction withdrawFraction = (stationFlow.WaterDepthMeters - remainingMeters) / children[CenterSubcellIndex];
        Assert.True(flood.Gpu.ApplyWaterDepth2m(stationX, stationZ, -(stockMeters * withdrawFraction), null, Fraction.One));
        flood.Gpu.PublishResidentHydrology();

        double SampleFilmMeters()
        {
            Assert.True(terrain.SampleWatershedWater(stationX, stationZ).IsSubmerged);
            Assert.True(terrain.DynamicWater.TrySampleDynamic(stationX, stationZ, out DynamicWaterSample point));
            Assert.True(point.IsWet);
            return point.WaterDepthMeters.Meters().ToDisplayDouble();
        }

        double beforeMeters = SampleFilmMeters();
        Assert.InRange(beforeMeters, 2.4e-7, 2.6e-7);
        // A 1 m radius circular water pulse covers pi / 4 (~78.5%) of the 2 m x 2 m parent footprint,
        // so adding 2e-7 m across the disk raises the parent mean by ~1.57e-7 m.
        terrain.DynamicWater.AddWaterVolume(stationX, stationZ, Meter.Create(1), Meter.Create(2e-7));
        double afterMeters = SampleFilmMeters();
        Assert.InRange(afterMeters - beforeMeters, 1.4e-7, 1.8e-7);
    }

    [Fact]
    public void RockBench_PartialFreezeRetainsLiquid_FullFreezeReleasesSlots_ThawRestoresVolume()
    {
        // The uniform film covers four tiles. There is no soil or other water source.
        const double filmMeters = 1e-5;
        static bool OnBench(int x, int z) => x is >= 10 and <= 20 && z is >= 10 and <= 20;
        var e = new WatershedExperiment((x, z) => WatershedExperiment.Bed(OnBench(x, z) ? 2800 : 2802));
        for (int i = 0; i < e.Initial.Length; i++)
        {
            if (OnBench(i % WatershedExperiment.Side, i / WatershedExperiment.Side))
                e.Initial[i] = WatershedExperiment.Store(filmMeters);
        }

        var cold = new RockiesWeatherModel(20260412, startDayOfYear: Fraction.Of(20), startHourOfDay: HourOfDay.Hours(2))
        {
            Override = RockiesWeatherOverride.FreezingNight,
        };
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(e.Grid, e.Initial);
        var depths = new Meter[16];
        for (int minute = 0; minute < 4; minute++)
        {
            bool freezing = minute is 1 or 2;
            RockiesWeatherModel forcing = freezing ? cold : WatershedExperiment.SummerNoon();
            WorldTimeSeconds time = WorldTimeSeconds.Seconds(60 * minute);
            RockiesWeatherSample weather = forcing.SampleAt(
                WatershedExperiment.CellCenterMeters(15),
                WatershedExperiment.CellCenterMeters(15),
                Meter.Create(2800),
                time);
            Assert.Equal(PrecipRateMmPerHour.Zero, weather.PrecipRateMmPerHour);
            Assert.Equal(freezing, weather.AirTempC < TempC.C(0));

            gpu.AdvanceCanonicalMinutes(1, forcing, time);
            gpu.PublishResidentHydrology();
            UnifiedCell2mDynamic[] state = gpu.ReadBackFullDynamicState();
            e.AssertWaterBalance(state);
            for (int z = 10; z <= 20; z++)
            for (int x = 10; x <= 20; x++)
            {
                UnifiedCell2mDynamic cell = state[WatershedExperiment.CellIndex(x, z)];
                double liquidMeters = cell.SurfaceDepthMeters.Meters().ToDisplayDouble();
                double iceMeters = cell.IceThicknessMeters.Meters().ToDisplayDouble();
                bool active = gpu.TryReadWetDepths(WatershedExperiment.CellCenterMeters(x), WatershedExperiment.CellCenterMeters(z), depths);
                Assert.InRange(liquidMeters + 0.917 * iceMeters, 0.999 * filmMeters, 1.001 * filmMeters);
                if (minute == 2)
                {
                    Assert.True(liquidMeters == 0 && !active,
                        $"Frozen cell ({x},{z}) retained {liquidMeters:R} m of water, ice {iceMeters:R} m, slot active {active}.");
                }
                else
                {
                    Assert.True(active && liquidMeters > 0);
                    if (minute == 1) Assert.True(iceMeters > 0 && liquidMeters < filmMeters);
                    else Assert.Equal(0d, iceMeters);
                    Assert.All(depths, d => Assert.InRange(d.Meters().ToDisplayDouble(), 0.999 * liquidMeters, 1.001 * liquidMeters));
                }
            }
            double atCenterMeters = gpu.SampleSurfaceIceMeters(
                WatershedExperiment.CellCenterMeters(15),
                WatershedExperiment.CellCenterMeters(15)).Meters().ToDisplayDouble();
            Assert.Equal(freezing, atCenterMeters > 0);
            Assert.Equal(minute != 2, gpu.TrySampleSurfaceStageAt(
                WatershedExperiment.CellCenterMeters(15),
                WatershedExperiment.CellCenterMeters(15),
                out _));
        }
    }
}
