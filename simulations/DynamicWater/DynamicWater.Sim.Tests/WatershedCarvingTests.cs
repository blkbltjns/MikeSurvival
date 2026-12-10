using System;
using System.Diagnostics;
using Xunit;

namespace DynamicWater.Sim.Tests;

public sealed class WatershedCarvingTests
{
    private static void StepSeconds(SparseShallowWaterSim sim, double totalSeconds, double stepDt = 0.05)
    {
        int steps = (int)Math.Ceiling(totalSeconds / stepDt);
        for (int i = 0; i < steps; i++)
            sim.Step(stepDt);
    }

    [Fact]
    public void RockiesSpringWeather_DiurnalCycleLapseSolarAndRainSnowPhase()
    {
        var weather = new RockiesSpringWeather(seed: 42, baseElevAslMeters: 3020.0);

        // Starts May 1 (DOY 121) at 07:00.
        Assert.Equal(121, weather.DayOfYear);
        Assert.InRange(weather.HourOfDay, 6.99, 7.01);

        // Advance 8 hours -> 15:00 clear afternoon peak (> +6 C at 3,020 m).
        weather.Advance(8.0 * 3600.0);
        Assert.InRange(weather.HourOfDay, 14.99, 15.01);
        double afternoonValleyC = weather.SampleAirTempC(3020.0);
        double afternoonRidgeC = weather.SampleAirTempC(3580.0);
        Assert.True(afternoonValleyC > 6.0, $"Expected afternoon valley temp > +6 C, got {afternoonValleyC:F2} C");
        Assert.True(afternoonRidgeC < afternoonValleyC - 2.0,
            $"Expected ridge ({afternoonRidgeC:F2} C) colder than valley ({afternoonValleyC:F2} C)");

        // Advance 14 hours -> 05:00 May 2 clear pre-dawn trough (< 0 C at 3,020 m).
        weather.Advance(14.0 * 3600.0);
        Assert.InRange(weather.HourOfDay, 4.99, 5.01);
        double dawnValleyC = weather.SampleAirTempC(3020.0);
        double dawnRidgeC = weather.SampleAirTempC(3580.0);
        Assert.True(dawnValleyC < 0.0, $"Expected pre-dawn valley temp < 0 C, got {dawnValleyC:F2} C");
        Assert.True(dawnRidgeC < dawnValleyC - 1.5,
            $"Expected ridge ({dawnRidgeC:F2} C) colder than valley ({dawnValleyC:F2} C)");

        // Night solar irradiance at 00:00 must be 0; midday clear-sky solar irradiance at 12:00 must exceed 800 W/m^2.
        weather.Reset(0.0);
        weather.Override = WeatherOverride.ClearWarm;
        weather.Advance(17.0 * 3600.0); // 07:00 + 17h = 00:00 midnight
        Assert.Equal(0.0, weather.SampleSlopeSolarWPerM2(0.0, 1.0, 0.0));

        weather.Advance(12.0 * 3600.0); // 12:00 solar noon
        double noonIrradiance = weather.SampleSlopeSolarWPerM2(0.0, 1.0, 0.0);
        Assert.True(noonIrradiance > 800.0, $"Expected clear midday irradiance > 800 W/m^2, got {noonIrradiance:F1}");

        // Jennings et al. (2018) continental rain/snow phase partitioning.
        double warmRainFrac = RockiesSpringWeather.SampleRainFrac(4.0, 0.60);
        double coldRainFrac = RockiesSpringWeather.SampleRainFrac(-1.0, 0.60);
        Assert.True(warmRainFrac > 0.85, $"Expected mostly rain at +4 C, got {warmRainFrac:F2}");
        Assert.True(coldRainFrac < 0.05, $"Expected snow at -1 C, got {coldRainFrac:F2}");

        // Dry air pushes 50% rain/snow threshold well above 0 C.
        double dryT50RainFracAtZero = RockiesSpringWeather.SampleRainFrac(0.0, 0.25);
        double dryAt2C = RockiesSpringWeather.SampleRainFrac(2.0, 0.25);
        Assert.True(dryT50RainFracAtZero < 0.05);
        Assert.True(dryAt2C < 0.5, $"Expected dry-air T50 > 2.0 C so 2 C is still mostly snow, got rainFrac={dryAt2C:F2}");
    }

    [Fact]
    public void HockSnowmelt_SouthSlopeMeltsFasterThanNorthAndStopsBelowFreezing()
    {
        var terrain = new UncarvedWatershedTerrain(seed: 101);
        var weather = new RockiesSpringWeather(seed: 42);
        weather.Override = WeatherOverride.ClearWarm;
        // Advance from 07:00 to 12:00 solar noon.
        weather.Advance(5.0 * 3600.0);

        var sim = new SparseShallowWaterSim(
            terrain.SampleElevationMeters,
            cellSizeMeters: 0.25,
            blockCells: 64)
        {
            OpenOutflowMaxX = true
        };
        sim.EnableWatershedMode(
            terrain,
            weather,
            enableCarving: false,
            morfac: 0.0,
            weatherTimeScale: 600.0,
            initialSubsurfaceSaturationFrac: 0.0,
            initializeSnowpack: false);

        // Pick symmetric north-shoulder (south-facing, nz > 0) and south-shoulder (north-facing, nz < 0) spots
        // at matched local elevation/ASL so aspect irradiance is the separating driver.
        const double x = 18.0;
        const double zSouthFacing = 8.0;
        const double zNorthFacing = 40.0;
        const double initSwe = 0.40;
        sim.ConfigureWatershedCircle(x, zSouthFacing, radiusMeters: 1.5, snowSweMeters: initSwe);
        sim.ConfigureWatershedCircle(x, zNorthFacing, radiusMeters: 1.5, snowSweMeters: initSwe);

        StepSeconds(sim, 3.0, stepDt: 0.05); // 30 minutes of midday clear-sky melt

        sim.SampleWatershedCellDetails(x, zSouthFacing, out _, out _, out _, out double sweSouthAfter, out _, out _, out _);
        sim.SampleWatershedCellDetails(x, zNorthFacing, out _, out _, out _, out double sweNorthAfter, out _, out _, out _);

        double meltedSouth = initSwe - sweSouthAfter;
        double meltedNorth = initSwe - sweNorthAfter;
        Assert.True(meltedSouth > 0.002, $"Expected measurable midday snowmelt on south slope, got {meltedSouth:F5} m");
        Assert.True(meltedSouth > meltedNorth * 1.12,
            $"Expected south-facing slope to melt strictly faster than north-facing: south={meltedSouth:F5} m, north={meltedNorth:F5} m");

        // Switch to freezing conditions (T <= 0 C): melt must stop completely.
        weather.Override = WeatherOverride.FreezingNight;
        double sweBeforeFreeze = sweSouthAfter;
        StepSeconds(sim, 3.0, stepDt: 0.05);
        sim.SampleWatershedCellDetails(x, zSouthFacing, out _, out _, out _, out double sweAfterFreeze, out _, out _, out _);
        Assert.Equal(sweBeforeFreeze, sweAfterFreeze, precision: 7);
    }

    [Fact]
    public void InfiltrationAndDarcySeepage_BedrockShedsRunoffAndHollowExfiltratesSpring()
    {
        var terrain = new UncarvedWatershedTerrain(seed: 101);

        // 1. Exposed bedrock sheds surface runoff while unsaturated sandy loam infiltrates into subsurface storage.
        var weatherRock = new RockiesSpringWeather(seed: 42) { Override = WeatherOverride.FreezingNight };
        var weatherSoil = new RockiesSpringWeather(seed: 42) { Override = WeatherOverride.FreezingNight };

        var bedrockSim = new SparseShallowWaterSim(terrain.SampleElevationMeters, 0.25, 64) { OpenOutflowMaxX = false };
        bedrockSim.EnableWatershedMode(terrain, weatherRock, enableCarving: false, morfac: 0.0, weatherTimeScale: 600.0, initializeSnowpack: false);
        bedrockSim.ConfigureWatershedCircle(32.0, 24.0, radiusMeters: 3.0, soilThicknessMeters: 0.0, subsurfaceWaterMeters: 0.0);

        var soilSim = new SparseShallowWaterSim(terrain.SampleElevationMeters, 0.25, 64) { OpenOutflowMaxX = false };
        soilSim.EnableWatershedMode(terrain, weatherSoil, enableCarving: false, morfac: 0.0, weatherTimeScale: 600.0, initializeSnowpack: false);
        soilSim.ConfigureWatershedCircle(32.0, 24.0, radiusMeters: 3.0, soilThicknessMeters: 1.5, subsurfaceWaterMeters: 0.0);

        bedrockSim.AddWaterVolume(32.0, 24.0, radiusMeters: 2.5, depthMeters: 0.04);
        soilSim.AddWaterVolume(32.0, 24.0, radiusMeters: 2.5, depthMeters: 0.04);

        StepSeconds(bedrockSim, 1.0, stepDt: 0.05);
        StepSeconds(soilSim, 1.0, stepDt: 0.05);

        double rockSurfaceVol = bedrockSim.ComputeTotalVolumeM3();
        double soilSurfaceVol = soilSim.ComputeTotalVolumeM3();
        double soilSubVol = soilSim.ComputeTotalSubsurfaceVolumeM3();

        Assert.True(soilSubVol > 0.10, $"Expected infiltration into sandy loam subsurface storage, got {soilSubVol:F4} m^3");
        Assert.True(rockSurfaceVol > soilSurfaceVol + 0.10,
            $"Expected exposed bedrock to retain more immediate surface runoff than porous soil: rock={rockSurfaceVol:F4}, soil={soilSurfaceVol:F4}");

        // 2. Darcy lateral seepage drives subsurface water downhill into a thin-soil hollow and exfiltrates (Dunne spring).
        var seepWeather = new RockiesSpringWeather(seed: 42) { Override = WeatherOverride.FreezingNight };
        var seepSim = new SparseShallowWaterSim(terrain.SampleElevationMeters, 0.25, 64) { OpenOutflowMaxX = false };
        seepSim.EnableWatershedMode(terrain, seepWeather, enableCarving: false, morfac: 0.0, weatherTimeScale: 3600.0, initializeSnowpack: false);

        // Uphill saturated reservoir (x = 24, z = 24) draining east into a bedrock-pinched thin-soil sill (x = 28, z = 24).
        seepSim.ConfigureWatershedCircle(24.0, 24.0, radiusMeters: 2.5, soilThicknessMeters: 1.8, subsurfaceWaterMeters: 0.72);
        seepSim.ConfigureWatershedCircle(28.0, 24.0, radiusMeters: 1.5, soilThicknessMeters: 0.22, subsurfaceWaterMeters: 0.088);

        double initialTotalWaterM3 = seepSim.ComputeTotalVolumeM3() + seepSim.ComputeTotalSubsurfaceVolumeM3();
        Assert.False(seepSim.SampleAt(27.5, 24.0).IsWet, "Hollow must start dry on the surface before Darcy seepage.");

        StepSeconds(seepSim, 4.0, stepDt: 0.05); // 4 hours of Darcy seepage at 3600x

        double surfaceVolAfter = seepSim.ComputeTotalVolumeM3();
        double totalWaterAfterM3 = surfaceVolAfter + seepSim.ComputeTotalSubsurfaceVolumeM3();
        double massErr = Math.Abs(totalWaterAfterM3 - initialTotalWaterM3) / initialTotalWaterM3;
        Assert.True(massErr < 1e-4, $"Darcy + Dunne seepage must conserve water mass: relErr={massErr:E3}");
        Assert.True(surfaceVolAfter > 0.02, $"Expected Dunne exfiltration spring water on surface, got {surfaceVolAfter:F4} m^3");
    }

    [Fact]
    public void FluvialCarving_UncarvedWatershedCarvesChannelRespectsBedrockArmorsAndSlumps()
    {
        var terrain = new UncarvedWatershedTerrain(seed: 101);
        var weather = new RockiesSpringWeather(seed: 42);
        weather.Override = WeatherOverride.UpslopeStorm;
        weather.Advance(6.0 * 3600.0); // Warm afternoon storm (~13:00)

        var sim = new SparseShallowWaterSim(terrain.SampleElevationMeters, 0.25, 64) { OpenOutflowMaxX = true };
        sim.EnableWatershedMode(
            terrain,
            weather,
            enableCarving: true,
            morfac: 600.0,
            weatherTimeScale: 600.0,
            initialSubsurfaceSaturationFrac: 0.75,
            initializeSnowpack: true);

        // Run ~12 seconds of storm + snowmelt runoff with MORFAC = 600x.
        StepSeconds(sim, 12.0, stepDt: 0.05);

        double minSoilDelta = double.MaxValue;
        double maxDeposit = 0.0;
        double maxArmorInScour = 0.0;
        double minBedMinusBedrock = double.MaxValue;
        double maxSoilBankSlope = 0.0;
        double tanRepose = Math.Tan(32.0 * Math.PI / 180.0);

        for (double z = 2.0; z <= 46.0; z += 0.5)
        {
            for (double x = 2.0; x <= 62.0; x += 0.5)
            {
                sim.SampleWatershedCellDetails(
                    x, z,
                    out double bedrock,
                    out double soil,
                    out double initSoil,
                    out _,
                    out _,
                    out double armor,
                    out _);

                double bedElev = sim.SampleBedElevationMeters(x, z);
                double bedAboveBedrock = bedElev - bedrock;
                if (bedAboveBedrock < minBedMinusBedrock)
                    minBedMinusBedrock = bedAboveBedrock;

                double delta = soil - initSoil;
                if (delta < minSoilDelta)
                    minSoilDelta = delta;
                if (delta > maxDeposit)
                    maxDeposit = delta;
                if (delta < -0.02 && armor > maxArmorInScour)
                    maxArmorInScour = armor;

                // Check soil bank slope between adjacent thick-soil cells (ignoring thin soil veneer on bedrock cliffs).
                if (soil > 0.12 && x < 61.0)
                {
                    sim.SampleWatershedCellDetails(x + 0.25, z, out _, out double soilR, out _, out _, out _, out _, out _);
                    if (soilR > 0.12)
                    {
                        double bedR = sim.SampleBedElevationMeters(x + 0.25, z);
                        double slope = Math.Abs(bedR - bedElev) / 0.25;
                        if (slope > maxSoilBankSlope)
                            maxSoilBankSlope = slope;
                    }
                }
            }
        }

        Assert.True(minSoilDelta < -0.05, $"Expected measurable carved channel (minSoilDelta < -0.05 m), got {minSoilDelta:F4} m");
        Assert.True(minBedMinusBedrock >= -0.02, $"Carving must not cut below bedrock (min bed-bedrock={minBedMinusBedrock:F4} m)");
        Assert.True(maxArmorInScour > 0.12, $"Expected Parker bed armoring in scoured channel, got maxArmor={maxArmorInScour:F3}");
        Assert.True(maxDeposit > 0.004, $"Expected downstream/bank sediment deposition, got maxDeposit={maxDeposit:F4} m");
        Assert.True(maxSoilBankSlope <= tanRepose + 0.18,
            $"Expected slumping to keep soil banks near 32 deg angle of repose ({tanRepose:F3}), got maxSlope={maxSoilBankSlope:F3}");
    }

    [Fact]
    public void Performance_WatershedStepWithAllTwelveBlocks_RemainsInteractive()
    {
        var terrain = new UncarvedWatershedTerrain(seed: 101);
        var weather = new RockiesSpringWeather(seed: 42) { Override = WeatherOverride.ClearWarm };
        weather.Advance(5.0 * 3600.0);

        var sim = new SparseShallowWaterSim(terrain.SampleElevationMeters, 0.25, 64) { OpenOutflowMaxX = true };
        sim.EnableWatershedMode(terrain, weather, enableCarving: true, morfac: 200.0, weatherTimeScale: 600.0, initialSubsurfaceSaturationFrac: 0.55);

        StepSeconds(sim, 3.0, stepDt: 0.05);

        const int ticks = 30;
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < ticks; i++)
            sim.Step(1.0 / 60.0);
        sw.Stop();

        double avgMs = sw.Elapsed.TotalMilliseconds / ticks;
        Assert.True(avgMs < 12.0, $"Expected 12-block watershed step < 12 ms/tick for interactive FPS, got {avgMs:F2} ms/tick");
    }
}
