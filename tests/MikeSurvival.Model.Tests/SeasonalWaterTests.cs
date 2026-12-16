using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class SeasonalWaterTests
{
    [Fact]
    public void MorningShortwave_MeltsSnowAndIceOnOpposingSlopesAndClosesTheWaterBudget()
    {
        // ClearWarm has uniform weather across this lattice. The low morning sun
        // illuminates the east slope directly and the west slope by sky light alone.
        var weather = new RockiesWeatherModel(20260412, startDayOfYear: Fraction.Of(170),
            startHourOfDay: HourOfDay.Hours(7.5)) { Override = RockiesWeatherOverride.ClearWarm };
        const int side = WatershedExperiment.Side;
        var basin = new WatershedExperiment((x, z) =>
        {
            double nx = x < 10 ? -90.0 / 127 : x < 20 ? 0 : 90.0 / 127;
            return new UnifiedCell2mStatic(Meter.Create(2800), Meter.Create(z >= 20 ? 1 : 0),
                Fraction.Of(nx), Fraction.Of(Math.Sqrt(1 - nx*nx)), Fraction.Zero,
                Fraction.Zero, Fraction.One, LeafAreaIndex.Zero, Meter.Zero, true, Meter.Create(0.02));
        });
        for (int i = 0; i < basin.Initial.Length; i++)
            basin.Initial[i] = i / side < 10 ? WatershedExperiment.Store(snow: 0.04)
                : i / side < 20 ? new UnifiedCell2mDynamic(Meter.Zero, Meter.Zero, Meter.Zero, Meter.Zero,
                    Fraction.Zero, Fraction.Zero, Meter.Zero, Meter.Zero, Meter.Create(0.04))
                : WatershedExperiment.Store(soil: 0.207);

        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(basin.Grid, basin.Initial);
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
        var end = gpu.ReadBackFullDynamicState();
        basin.AssertWaterBalance(end);
        foreach (int x in new[] { 5, 15, 25 })
        {
            int i = 5 * side + x;
            var bed = basin.Grid.Cells[i];
            var sample = weather.SampleAt(Meter.Zero, Meter.Zero, bed.ElevAslMeters,
                WorldTimeSeconds.Zero, bed.NormalX, bed.NormalY, bed.NormalZ);
            double sunlight = sample.SolarRadiationWPerM2.ToDisplayDouble();
            double temperature = sample.AirTempC.Celsius().ToDisplayDouble();
            Assert.True(temperature > 0 && sunlight > 0);
            // No canopy or outlet on this snow-covered rock. The atmospheric
            // debit is sublimation, leaving the rest of the SWE loss as melt.
            double meltedMm = (basin.Initial[i].SweMeters - end[i].SweMeters - end[i].LossAccumMeters)
                .Meters().ToDisplayDouble() * 1000;
            double expectedMm = (4.5 + .008 * sunlight) * temperature / 1440;
            Assert.InRange(Math.Abs(meltedMm - expectedMm), 0, .00005);
        }

        int ice = 15 * side, soil = 25 * side;
        Assert.True(end[ice+25].IceThicknessMeters < end[ice+15].IceThicknessMeters);
        Assert.True(end[ice+15].IceThicknessMeters < end[ice+5].IceThicknessMeters);
        // A minute of soil evaporation can be less than the micrometre
        // resolution of Meter comparisons. Compare the unrounded ledger.
        Assert.True(end[soil+25].LossAccumMeters.Meters() > end[soil+15].LossAccumMeters.Meters());
        Assert.True(end[soil+15].LossAccumMeters.Meters() > end[soil+5].LossAccumMeters.Meters());
    }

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
