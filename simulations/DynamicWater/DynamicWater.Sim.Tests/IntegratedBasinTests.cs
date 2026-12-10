using System;
using System.Collections.Generic;
using Xunit;

namespace DynamicWater.Sim.Tests;

public sealed class IntegratedBasinTests
{
    private static void StepSeconds(SparseShallowWaterSim sim, double totalSeconds, double stepDt = 0.05)
    {
        int steps = (int)Math.Ceiling(totalSeconds / stepDt);
        for (int i = 0; i < steps; i++)
            sim.Step(stepDt);
    }

    [Fact]
    public void IntegratedBasin_CarvesPreferentiallyInFractureZonesAndExhumesBuriedBoulders()
    {
        var geology = new RockiesGeologyField(seed: 20260412);
        var weather = new RockiesAnnualWeather(
            seed: 42,
            baseElevAslMeters: RockiesAnnualWeather.DefaultBaseElevAslMeters,
            startDayOfYear: 121.0, // May 1
            startHourOfDay: 11.0)
        {
            Override = AnnualWeatherOverride.SpringUpslopeStorm
        };

        var sim = new SparseShallowWaterSim(
            (x, z) => geology.SampleAt(x, z).SurfaceElevMeters,
            cellSizeMeters: 0.25,
            blockCells: 64)
        {
            OpenOutflowMaxX = true,
            Morfac = 800.0,
            WeatherTimeScale = 600.0
        };

        sim.EnableGeologyWatershedMode(
            geology,
            weather,
            initialSubsurfaceSatFrac: 0.80,
            seedSpringSnowpack: true);

        int initialExhumed = sim.ExhumedBoulderCount;
        int initialBoulders = sim.Boulders.Count;
        int initialObstacleRev = sim.ObstacleRevision;
        int initialFieldExhumed = 0;
        for (int i = 0; i < geology.BuriedBoulders.Count; i++)
        {
            if (geology.BuriedBoulders[i].IsExhumed)
                initialFieldExhumed++;
        }

        Assert.True(initialExhumed > 0, "Expected pre-protruding lag boulders to activate on initialization.");
        Assert.Equal(initialExhumed, initialBoulders);

        // Run intense spring storm + snowmelt runoff so valley/trough channels incise and uncover buried glacial boulders.
        StepSeconds(sim, 22.0, stepDt: 0.05);

        SimStats stats = sim.LastStats;
        Assert.False(double.IsNaN(stats.TotalVolumeM3) || double.IsInfinity(stats.TotalVolumeM3));
        Assert.False(double.IsNaN(stats.MaxSpeedMps) || double.IsInfinity(stats.MaxSpeedMps));
        Assert.True(stats.TotalVolumeM3 > 0.5, $"Expected active surface water in basin, got {stats.TotalVolumeM3:F4} m^3");

        double minSoilDelta = double.MaxValue;
        double maxBedrockIncisionInFracture = 0.0;
        double maxBedrockIncisionOnHardRib = 0.0;

        for (double z = 2.0; z <= 46.0; z += 0.5)
        {
            for (double x = 2.0; x <= 62.0; x += 0.5)
            {
                sim.SampleWatershedCellDetails(
                    x, z,
                    out double bedrockAfter,
                    out double soilAfter,
                    out double initSoil,
                    out _,
                    out _,
                    out _,
                    out _);

                double soilDelta = soilAfter - initSoil;
                if (soilDelta < minSoilDelta)
                    minSoilDelta = soilDelta;

                GeologySample orig = geology.SampleAt(x, z);
                double bedrockDrop = orig.BedrockElevMeters - bedrockAfter;
                if (orig.FractureWeaknessFrac >= 0.55 && bedrockDrop > maxBedrockIncisionInFracture)
                    maxBedrockIncisionInFracture = bedrockDrop;
                if (orig.RockTensileStrengthMpa >= 12.0 && orig.FractureWeaknessFrac < 0.25 && bedrockDrop > maxBedrockIncisionOnHardRib)
                    maxBedrockIncisionOnHardRib = bedrockDrop;
            }
        }

        Assert.True(minSoilDelta < -0.15, $"Expected measurable channel incision into regolith/till, got minSoilDelta={minSoilDelta:F3} m");
        Assert.True(sim.ExhumedBoulderCount > initialExhumed,
            $"Expected buried boulders to exhume as channels carve: initial={initialExhumed}, after={sim.ExhumedBoulderCount}");
        Assert.True(sim.Boulders.Count > initialBoulders,
            $"Expected newly exhumed boulders added as active BoulderObstacles: initial={initialBoulders}, after={sim.Boulders.Count}");
        Assert.True(sim.ObstacleRevision > initialObstacleRev);

        // Verify immutable geology field's boulder list was not mutated by sim exhumation.
        int fieldExhumedAfter = 0;
        for (int i = 0; i < geology.BuriedBoulders.Count; i++)
        {
            if (geology.BuriedBoulders[i].IsExhumed)
                fieldExhumedAfter++;
        }
        Assert.Equal(initialFieldExhumed, fieldExhumedAfter);

        // Verify bedrock incision is faster in weakened fracture bands than on hard granite dikes whenever bedrock is reached.
        if (maxBedrockIncisionInFracture > 0.0 || maxBedrockIncisionOnHardRib > 0.0)
        {
            Assert.True(maxBedrockIncisionInFracture >= maxBedrockIncisionOnHardRib,
                $"Expected fracture zone bedrock incision ({maxBedrockIncisionInFracture:F5} m) >= hard granite rib ({maxBedrockIncisionOnHardRib:F5} m)");
        }

        var emitters = new List<TurbulenceEmitter>();
        sim.CollectTurbulenceEmitters(emitters, minIntensityFrac: 0.16f);
        Assert.NotEmpty(emitters);
    }

    [Fact]
    public void IntegratedBasin_MultiSeasonCycle_AccumulatesWinterSnowAndMeltsInSpring()
    {
        var geology = new RockiesGeologyField(seed: 20260412);
        var weather = new RockiesAnnualWeather(
            seed: 42,
            baseElevAslMeters: RockiesAnnualWeather.DefaultBaseElevAslMeters,
            startDayOfYear: 15.0, // Jan 15 Winter
            startHourOfDay: 10.0)
        {
            Override = AnnualWeatherOverride.WinterSnowstorm
        };

        var sim = new SparseShallowWaterSim(
            (x, z) => geology.SampleAt(x, z).SurfaceElevMeters,
            cellSizeMeters: 0.25,
            blockCells: 64)
        {
            OpenOutflowMaxX = true,
            Morfac = 1.0,
            WeatherTimeScale = 3600.0 // 1 hour per sim second
        };

        sim.EnableGeologyWatershedMode(
            geology,
            weather,
            initialSubsurfaceSatFrac: 0.55,
            seedSpringSnowpack: true);

        double initialSweM3 = sim.ComputeTotalSnowSweVolumeM3();
        Assert.True(initialSweM3 > 100.0 && initialSweM3 < 900.0,
            $"Expected light winter snowpack volume (100-900 m^3), got {initialSweM3:F1} m^3");

        // 1. Run 4 seconds (= 4 hours) of WinterSnowstorm at 3600x -> snowpack must grow.
        StepSeconds(sim, 4.0, stepDt: 0.05);
        double winterPeakSweM3 = sim.ComputeTotalSnowSweVolumeM3();
        Assert.True(winterPeakSweM3 > initialSweM3 + 15.0,
            $"Expected winter storm to accumulate snow SWE: initial={initialSweM3:F2} m^3, after={winterPeakSweM3:F2} m^3");

        // 2. Jump to warm midday Spring (May 15, 13:00, ClearWarm) -> snowpack melts and surface runoff rises.
        weather.Reset(startDayOfYear: 135.0, startHourOfDay: 13.0);
        weather.Override = AnnualWeatherOverride.ClearWarm;
        double surfaceVolBeforeMelt = sim.ComputeTotalVolumeM3();

        StepSeconds(sim, 8.0, stepDt: 0.05); // 8 hours of warm spring afternoon melt

        double springSweM3 = sim.ComputeTotalSnowSweVolumeM3();
        double surfaceVolAfterMelt = sim.ComputeTotalVolumeM3();
        Assert.True(springSweM3 < winterPeakSweM3 - 10.0,
            $"Expected warm spring melt to reduce snowpack SWE: peak={winterPeakSweM3:F2} m^3, after={springSweM3:F2} m^3");
        Assert.True(surfaceVolAfterMelt + sim.TotalOutflowVolumeM3 > surfaceVolBeforeMelt + 1.0,
            $"Expected spring snowmelt to produce surface runoff + outflow: before={surfaceVolBeforeMelt:F2}, after={surfaceVolAfterMelt:F2}, outflow={sim.TotalOutflowVolumeM3:F2}");
    }

    [Fact]
    public void IntegratedBasin_HighTimeScaleSummerMonsoon_RemainsStableWithoutCflBlowup()
    {
        var geology = new RockiesGeologyField(seed: 20260412);
        var weather = new RockiesAnnualWeather(
            seed: 42,
            baseElevAslMeters: RockiesAnnualWeather.DefaultBaseElevAslMeters,
            startDayOfYear: 201.0, // Jul 20 Summer
            startHourOfDay: 14.0)
        {
            Override = AnnualWeatherOverride.SummerMonsoonStorm
        };

        var sim = new SparseShallowWaterSim(
            (x, z) => geology.SampleAt(x, z).SurfaceElevMeters,
            cellSizeMeters: 0.25,
            blockCells: 64)
        {
            OpenOutflowMaxX = true,
            Morfac = 200.0,
            WeatherTimeScale = 21600.0 // 6 hours/sec -> 1 day every 4 sec
        };

        sim.EnableGeologyWatershedMode(
            geology,
            weather,
            initialSubsurfaceSatFrac: 0.70,
            seedSpringSnowpack: true);

        StepSeconds(sim, 4.0, stepDt: 0.05);

        SimStats stats = sim.LastStats;
        Assert.False(double.IsNaN(stats.TotalVolumeM3) || double.IsInfinity(stats.TotalVolumeM3));
        Assert.False(double.IsNaN(stats.MaxSpeedMps) || double.IsInfinity(stats.MaxSpeedMps));
        Assert.True(stats.MaxSpeedMps <= 12.5, $"Expected finite bounded flow speed, got {stats.MaxSpeedMps:F2} m/s");
        Assert.True(stats.TotalVolumeM3 > 0.5, $"Expected monsoon runoff in basin, got {stats.TotalVolumeM3:F3} m^3");
    }
}
