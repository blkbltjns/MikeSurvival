using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class SeasonalWaterTests
{
    [Fact]
    public void ColdLoadAndSeasonalReplay_KeepOpenRockCanopyEmptyThroughWinterAndThaw()
    {
        const int side = 16;
        var area = AreaM2.SquareMeters(4 * side * side);
        var basin = new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(3,1), Meter.Zero, Meter.Zero, side, side, WorldGrid.L0Meters,
            area, area, side*side, side-1, side-1, Meter.Create(3500), Meter.Create(3500), Meter.Create(3500));
        var open = new UnifiedCell2mStatic(Meter.Create(3500), Meter.Zero, Fraction.Zero, Fraction.One,
            Fraction.Zero, Fraction.Zero, Fraction.One, LeafAreaIndex.Of(Fraction.Zero), Meter.Zero,
            true, Meter.Create(0.0021));
        var grid = new UnifiedBasinStaticGrid(basin, Enumerable.Repeat(open, side * side).ToArray());
        var weather = new RockiesWeatherModel(20260412, startDayOfYear: Fraction.Of(121), startHourOfDay: HourOfDay.Hours(7.5));
        using var gpu = new GpuWatershedCompute();
        gpu.LoadAndSpinUpWatershed(() => grid, weather, 274, 121, 7.5, 0);
        var cold = gpu.ReadBackFullDynamicState();
        Assert.Equal(637, gpu.LastSeasonalSubmissions);
        Assert.All(cold, cell =>
        {
            Assert.Equal(0, cell.CanopyStoreMeters.Meters().ToDisplayDouble());
            Assert.True(cell.SweMeters > Meter.Zero);
            Assert.True(cell.LossAccumMeters > Meter.Zero);
        });
        gpu.LoadSubBasin(grid);
        gpu.RunWinterSpinupGpu(weather, 274, 121, 7.5, basin.Id, 0);
        Assert.Equal(cold, gpu.ReadBackFullDynamicState());
    }

    [Fact]
    public void FirstWinterStorm_ClosesWaterBudgetAcrossTheChangeInSeasonalCadence()
    {
        const int firstDay = 311, days = 10;
        const int side = 32;
        const double pondMeters = 0.03125;
        var area = AreaM2.SquareMeters(4 * side * side);
        // Center (0,0) samples a weather lattice node, so the precipitation
        // budget can use independent weather samples without interpolation.
        var basin = new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(2,1), Meter.Create(-1), Meter.Create(-1), side, side, WorldGrid.L0Meters,
            area, area, side*side, side-1, side-1, Meter.Create(3500), Meter.Create(3500), Meter.Create(3500));
        var rock = new UnifiedCell2mStatic(Meter.Create(3500), Meter.Zero, Fraction.Zero, Fraction.One,
            Fraction.Zero, Fraction.Zero, Fraction.One, LeafAreaIndex.Of(Fraction.Zero), Meter.Zero,
            true, Meter.Create(0.0021));
        var water = new UnifiedCell2mDynamic(Meter.Zero, Meter.Zero, Meter.Create(pondMeters),
            Meter.Zero, Fraction.Zero, Fraction.Zero, Meter.Zero, Meter.Zero);
        var weather = new RockiesWeatherModel(20260412, startDayOfYear: Fraction.Of(firstDay),
            startHourOfDay: HourOfDay.Hours(0)) { Override = RockiesWeatherOverride.WinterSnowstorm };
        using var gpu = new GpuWatershedCompute();
        var initial = new UnifiedCell2mDynamic[side * side];
        initial[0] = water;
        gpu.LoadSubBasin(new UnifiedBasinStaticGrid(basin, Enumerable.Repeat(rock, side * side).ToArray()), initial);
        var summary = gpu.BuildClimateSummary2mGpu(weather, firstDay, days);
        var result = gpu.ReadBackFullDynamicState()[0];

        // Nine days of six-hour intervals followed by one day of twelve-hour intervals.
        double precipitationMeters = 0;
        for (int hour = 0; hour < 24 * days;)
        {
            int duration = hour < 9 * 24 ? 6 : 12;
            var sample = weather.SampleAt(Meter.Zero, Meter.Zero, Meter.Create(2800),
                WorldTimeSeconds.Seconds((hour + duration / 2) * 3600));
            precipitationMeters += sample.PrecipRateMmPerHour.ToDisplayDouble() * duration / 1000;
            hour += duration;
        }

        Assert.Equal(38, gpu.LastSeasonalSubmissions);
        Assert.True(precipitationMeters > 0);
        // The pond is observed once, then drains. The adjacent bare
        // rock receives the same winter snow without a standing pond.
        Assert.Equal(1.0 / 38, summary[0].StandingWaterFrac.ToDisplayDouble(), 7);
        Assert.Equal(Fraction.Zero, summary[1].StandingWaterFrac);
        Assert.True(result.SweMeters > Meter.Zero);
        Assert.Equal(Meter.Zero, result.SurfaceDepthMeters);
        Assert.True(result.LossAccumMeters >= Meter.Create(pondMeters));
        double accounted = (result.SweMeters + result.LossAccumMeters).Meters().ToDisplayDouble();
        // FP32 weather rates, snow and sublimation accumulate over 38 intervals.
        Assert.InRange(Math.Abs(accounted - precipitationMeters - pondMeters),
            0, 2e-5 * (precipitationMeters + pondMeters));
    }
}
