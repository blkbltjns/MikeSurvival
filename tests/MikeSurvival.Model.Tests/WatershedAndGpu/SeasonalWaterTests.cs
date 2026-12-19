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
        var weather = new RockiesWeatherModel(
            20260412,
            startDayOfYear: Fraction.Of(170),
            startHourOfDay: HourOfDay.Hours(7.5))
        {
            Override = RockiesWeatherOverride.ClearWarm,
        };
        const int side = WatershedExperiment.Side;
        double fieldCapacityFrac = UnifiedWatershedConstants.ThetaFcFrac.ToDisplayDouble();
        double hockTempFactor = UnifiedWatershedConstants.HockMeltFactor.ToDisplayDouble();
        double hockRadFactor = UnifiedWatershedConstants.HockRadiationMeltFactor.ToDisplayDouble();

        // 90.0 / 127 is an exact signed 8-bit normalized (snorm8) normal component so GPU packing introduces zero quantization drift.
        const double quantizedNormalX = 90.0 / 127.0;
        var basin = new WatershedExperiment((x, z) =>
        {
            double nx = x < 10 ? -quantizedNormalX : x < 20 ? 0.0 : quantizedNormalX;
            return new UnifiedCell2mStatic(
                elevAslMeters: Meter.Create(2800),
                regolithDepthMeters: Meter.Create(z >= 20 ? 1 : 0),
                normalXFrac: Fraction.Of(nx),
                normalYFrac: Fraction.Of(Math.Sqrt(1.0 - nx * nx)),
                normalZFrac: Fraction.Zero,
                canopyShadeFrac: Fraction.Zero,
                canopySnowPassFrac: Fraction.One,
                treeLai: LeafAreaIndex.Zero,
                rootDepthMeters: Meter.Zero,
                inBasin: true,
                d50Meters: Meter.Create(0.02));
        });
        for (int i = 0; i < basin.Initial.Length; i++)
        {
            basin.Initial[i] = i / side < 10
                ? WatershedExperiment.Store(snowWaterEquivalentMeters: 0.04)
                : i / side < 20
                    ? WatershedExperiment.Store(iceThicknessMeters: 0.04)
                    : WatershedExperiment.Store(soilWaterMeters: fieldCapacityFrac);
        }

        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(basin.Grid, basin.Initial);
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
        UnifiedCell2mDynamic[] end = gpu.ReadBackFullDynamicState();
        basin.AssertWaterBalance(end);

        foreach (int x in new[] { 5, 15, 25 })
        {
            int i = 5 * side + x;
            UnifiedCell2mStatic bed = basin.Grid.Cells[i];
            RockiesWeatherSample sample = weather.SampleAt(
                Meter.Zero, Meter.Zero, bed.ElevAslMeters,
                WorldTimeSeconds.Zero, bed.NormalXFrac, bed.NormalYFrac, bed.NormalZFrac);
            double sunlight = sample.SolarRadiationWPerM2.WPerM2().ToDisplayDouble();
            double temperature = sample.AirTempC.Celsius().ToDisplayDouble();
            Assert.True(temperature > 0 && sunlight > 0);

            // No canopy or outlet on this snow-covered rock. The atmospheric
            // debit is sublimation, leaving the rest of the snow water equivalent loss as melt.
            double meltedMm = (basin.Initial[i].SnowWaterEquivalentMeters - end[i].SnowWaterEquivalentMeters - end[i].LossAccumMeters)
                .Meters().ToDisplayDouble() * 1000.0;
            double expectedMm = (hockTempFactor + hockRadFactor * sunlight) * temperature / 1440.0;
            Assert.InRange(Math.Abs(meltedMm - expectedMm), 0, 0.00005);
        }

        int ice = 15 * side, soil = 25 * side;
        Assert.True(end[ice + 25].IceThicknessMeters < end[ice + 15].IceThicknessMeters);
        Assert.True(end[ice + 15].IceThicknessMeters < end[ice + 5].IceThicknessMeters);
        // A minute of soil evaporation can be less than the micrometer
        // resolution of Meter comparisons. Compare the unrounded ledger.
        Assert.True(end[soil + 25].LossAccumMeters.Meters() > end[soil + 15].LossAccumMeters.Meters());
        Assert.True(end[soil + 15].LossAccumMeters.Meters() > end[soil + 5].LossAccumMeters.Meters());
    }

    [Fact]
    public void ColdLoadAndSeasonalReplay_KeepOpenRockCanopyEmptyThroughWinterAndThaw()
    {
        const int side = 16;
        UnifiedSubBasinDescriptor basin = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(3, 1),
            originXMeters: Meter.Zero,
            originZMeters: Meter.Zero,
            gridWidth: side,
            gridHeight: side,
            minElevAslMeters: Meter.Create(3500),
            maxElevAslMeters: Meter.Create(3500),
            pourPointElevAslMeters: Meter.Create(3500),
            pourPointCellX: side - 1,
            pourPointCellZ: side - 1);
        UnifiedCell2mStatic open = WatershedExperiment.Rock(3500);
        var grid = new UnifiedBasinStaticGrid(basin, Enumerable.Repeat(open, side * side).ToArray());
        var weather = new RockiesWeatherModel(
            20260412,
            startDayOfYear: Fraction.Of(121),
            startHourOfDay: HourOfDay.Hours(7.5));

        using var gpu = new GpuWatershedCompute();
        gpu.LoadAndSpinUpWatershed(() => grid, weather, 274, 121, 7.5, 0);
        UnifiedCell2mDynamic[] cold = gpu.ReadBackFullDynamicState();

        Assert.All(cold, cell =>
        {
            Assert.Equal(0, cell.CanopyStoreMeters.Meters().ToDisplayDouble());
            Assert.True(cell.SnowWaterEquivalentMeters > Meter.Zero);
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
        // Center (0,0) samples a weather lattice node, so the precipitation
        // budget can use independent weather samples without interpolation.
        UnifiedSubBasinDescriptor basin = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(2, 1),
            originXMeters: Meter.Create(-1),
            originZMeters: Meter.Create(-1),
            gridWidth: side,
            gridHeight: side,
            minElevAslMeters: Meter.Create(3500),
            maxElevAslMeters: Meter.Create(3500),
            pourPointElevAslMeters: Meter.Create(3500),
            pourPointCellX: side - 1,
            pourPointCellZ: side - 1);
        UnifiedCell2mStatic rock = WatershedExperiment.Rock(3500);
        UnifiedCell2mDynamic water = WatershedExperiment.Store(surfaceDepthMeters: pondMeters);
        var weather = new RockiesWeatherModel(
            20260412,
            startDayOfYear: Fraction.Of(firstDay),
            startHourOfDay: HourOfDay.Hours(0))
        {
            Override = RockiesWeatherOverride.WinterSnowstorm,
        };

        using var gpu = new GpuWatershedCompute();
        var initial = new UnifiedCell2mDynamic[side * side];
        initial[0] = water;
        gpu.LoadSubBasin(new UnifiedBasinStaticGrid(basin, Enumerable.Repeat(rock, side * side).ToArray()), initial);
        UnifiedCell2mClimateSummary[] summary = gpu.BuildClimateSummary2mGpu(weather, firstDay, days);
        UnifiedCell2mDynamic result = gpu.ReadBackFullDynamicState()[0];

        // Nine days of six-hour intervals followed by one day of twelve-hour intervals (9 * 4 + 1 * 2 = 38).
        // The weather lattice evaluates synoptic precipitation at the 2,800 m reference elevation before elevation adjustment.
        double precipitationMeters = 0;
        for (int hour = 0; hour < 24 * days;)
        {
            int duration = hour < 9 * 24 ? 6 : 12;
            RockiesWeatherSample sample = weather.SampleAt(
                Meter.Zero, Meter.Zero, Meter.Create(2800),
                WorldTimeSeconds.Seconds((hour + duration / 2) * 3600));
            precipitationMeters += sample.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble() * duration / 1000.0;
            hour += duration;
        }

        Assert.True(precipitationMeters > 0);
        // The pond is observed once, then drains. The adjacent bare
        // rock receives the same winter snow without a standing pond.
        Assert.Equal(1.0 / 38, summary[0].StandingWaterFrac.ToDisplayDouble(), 7);
        Assert.Equal(Fraction.Zero, summary[1].StandingWaterFrac);
        Assert.True(result.SnowWaterEquivalentMeters > Meter.Zero);
        Assert.Equal(Meter.Zero, result.SurfaceDepthMeters);
        Assert.True(result.LossAccumMeters >= Meter.Create(pondMeters));
        double accountedMeters = (result.SnowWaterEquivalentMeters + result.LossAccumMeters).Meters().ToDisplayDouble();
        // FP32 weather rates, snow and sublimation accumulate over 38 intervals.
        Assert.InRange(Math.Abs(accountedMeters - precipitationMeters - pondMeters),
            0, 2e-5 * (precipitationMeters + pondMeters));
    }
}
