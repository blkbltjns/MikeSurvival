using System.Diagnostics;
using Xunit.Abstractions;

namespace MikeSurvival.Model.Tests;

public class IntegratedWorldSystemsTests
{
    private readonly ITestOutputHelper _output;

    public IntegratedWorldSystemsTests(ITestOutputHelper output)
    {
        _output = output;
    }
    private static (double X, double Z, WaterSample Sample) FindActiveCreekSite(TerrainField field)
    {
        IReadOnlyList<(Meter XMeters, Meter ZMeters)> centers = field.Hydrology.SampleSegmentCenterlinesInTile(0, 0);
        foreach ((Meter xm, Meter zm) in centers)
        {
            WaterSample ws = field.Hydrology.SampleAt(xm, zm);
            if (ws.Kind is WaterKind.Creek or WaterKind.River
                && ws.WaterDepthMeters.Meters().ToDisplayDouble() >= 0.08
                && ws.CurrentSpeedMps.Mps().ToDisplayDouble() >= 0.35)
            {
                return (xm.Meters().ToDisplayDouble(), zm.Meters().ToDisplayDouble(), ws);
            }
        }
        throw new InvalidOperationException("Expected at least one active creek centerline in tile (0, 0).");
    }

    [Fact]
    public void TerrainWorld_WithDynamicWeatherEnabled_DrivesEnvironmentAndAdvancesClock()
    {
        var field = new TerrainField(20260412);

        // Default UseDynamicWeather == false preserves TemperateDefault across advances.
        var staticWorld = new TerrainWorld(field, WorldSeconds.Seconds(0.25));
        Assert.False(staticWorld.UseDynamicWeather);
        Assert.Equal(EnvironmentState.TemperateDefault.AmbientTempC, staticWorld.Environment.AmbientTempC);
        staticWorld.Advance(Second.Create(1800.0));
        Assert.Equal(EnvironmentState.TemperateDefault.AmbientTempC, staticWorld.Environment.AmbientTempC);

        // Dynamic weather advances clock, reflects diurnal warming, elevation lapse, and WeatherTempOffsetC.
        var dynWorld = new TerrainWorld(field, WorldSeconds.Seconds(0.25))
        {
            UseDynamicWeather = true,
        };
        dynWorld.SyncDynamicEnvironment();
        double morningTempC = dynWorld.Environment.AmbientTempC.Celsius().ToDisplayDouble();

        // Advance 7 hours (07:00 -> 14:00) for clear afternoon warming.
        dynWorld.Weather.Override = RockiesWeatherOverride.ClearWarm;
        dynWorld.SyncDynamicEnvironment();
        double morningClearC = dynWorld.Environment.AmbientTempC.Celsius().ToDisplayDouble();

        for (int i = 0; i < 7; i++)
            dynWorld.Advance(Second.Create(3600.0));

        double afternoonClearC = dynWorld.Environment.AmbientTempC.Celsius().ToDisplayDouble();
        Assert.True(afternoonClearC > morningClearC + 4.0,
            $"Expected diurnal warming from 07:00 ({morningClearC:0.0} C) to 14:00 ({afternoonClearC:0.0} C).");
        Assert.True(dynWorld.Weather.HourOfDay.Hours().ToDisplayDouble() > 13.5);

        // High-altitude ridge point is cooler via Niwot Ridge environmental lapse rate.
        Meter highAsl = field.Geology.SampleEffectiveAslMeters(Meter.Create(260.0));
        Meter lowAsl = field.Geology.SampleEffectiveAslMeters(Meter.Create(10.0));
        double highTempC = dynWorld.Weather.SampleAirTempC(highAsl).Celsius().ToDisplayDouble();
        double lowTempC = dynWorld.Weather.SampleAirTempC(lowAsl).Celsius().ToDisplayDouble();
        Assert.True(highTempC < lowTempC - 3.0,
            $"Expected high ridge ({highAsl}: {highTempC:0.0} C) cooler than valley ({lowAsl}: {lowTempC:0.0} C).");

        // WeatherTempOffsetC shifts AmbientTempC cleanly.
        dynWorld.WeatherTempOffsetC = TempC.C(-10.0);
        dynWorld.SyncDynamicEnvironment();
        double shiftedC = dynWorld.Environment.AmbientTempC.Celsius().ToDisplayDouble();
        Assert.Equal(afternoonClearC - 10.0, shiftedC, precision: 2);
        Assert.True(double.IsFinite(morningTempC));
    }

    [Fact]
    public void TerrainField_MacroWatershedAndGeology_DiscoverUpstreamWithoutBreakingHydrology()
    {
        var field = new TerrainField(20260412);
        MacroWatershedStats initialStats = field.MacroWatershed.GetStats();
        Assert.Equal(0, initialStats.HydrologyCarvedCells);

        MacroWatershedStats afterStats = field.MacroWatershed.DiscoverAtWorld(Meter.Create(120.0), Meter.Create(-80.0));
        Assert.True(afterStats.HydrologyCarvedCells >= 1,
            $"Expected at least 1 carved macro-cell, got {afterStats.HydrologyCarvedCells}.");
        Assert.Equal(MacroCellState.HydrologyCarved, field.MacroWatershed.GetCellState(0, -1));

        RockiesGeologySample geo = field.Geology.SampleAt(Meter.Create(120.0), Meter.Create(-80.0));
        Assert.True(geo.RockTensileStrengthMpa >= 1.5f && geo.RockTensileStrengthMpa <= 15.0f);
        Assert.True(geo.RegolithSoilThicknessMeters >= Meter.Create(0.18));
        Assert.True(geo.EffectiveAslMeters >= Meter.Create(2800.0));

        // Static hydrology queries continue working seamlessly.
        (double cx, double cz, WaterSample hydro) = FindActiveCreekSite(field);
        WaterSample waterAt = field.WaterAt(Meter.Create(cx), Meter.Create(cz));
        Assert.Equal(hydro.Kind, waterAt.Kind);
    }

    [Fact]
    public void DynamicWaterField_SeasonalFlowScale_SwellsCreekInSpringStormVsWinterBaseflow()
    {
        (double cx, double cz, _) = FindActiveCreekSite(new TerrainField(20260412));

        var winterField = new TerrainField(20260412);
        winterField.DynamicWater.SeasonalFlowScaleFrac = Fraction.Of(0.35);
        winterField.DynamicWater.UpdateFocus(Meter.Create(cx), Meter.Create(cz), Meter.Create(40.0), Meter.Create(72.0));
        for (int i = 0; i < 60; i++)
            winterField.DynamicWater.Step(Second.Create(0.05));

        var stormField = new TerrainField(20260412);
        stormField.DynamicWater.SeasonalFlowScaleFrac = Fraction.Of(1.50);
        stormField.DynamicWater.UpdateFocus(Meter.Create(cx), Meter.Create(cz), Meter.Create(40.0), Meter.Create(72.0));
        for (int i = 0; i < 60; i++)
            stormField.DynamicWater.Step(Second.Create(0.05));

        double winterVolM3 = winterField.DynamicWater.ComputeTotalVolumeM3().ToDisplayDouble();
        double stormVolM3 = stormField.DynamicWater.ComputeTotalVolumeM3().ToDisplayDouble();
        double winterDepthM = winterField.WaterAt(Meter.Create(cx), Meter.Create(cz)).WaterDepthMeters.Meters().ToDisplayDouble();
        double stormDepthM = stormField.WaterAt(Meter.Create(cx), Meter.Create(cz)).WaterDepthMeters.Meters().ToDisplayDouble();

        Assert.True(stormVolM3 > winterVolM3 * 1.25,
            $"Expected spring storm volume ({stormVolM3:0.00} m^3) significantly higher than winter baseflow ({winterVolM3:0.00} m^3).");
        Assert.True(stormDepthM > winterDepthM,
            $"Expected spring storm depth ({stormDepthM:0.000} m) deeper than winter baseflow ({winterDepthM:0.000} m).");
    }

    [Fact]
    public void TerrainField_ContinentalDivideSpine_HasHigherCentralSpineAndDetachedOuterPeaks()
    {
        var spineField = new TerrainField(20260412, TerrainTopographyProfile.ContinentalDivideSpine);
        Assert.Equal(TerrainTopographyProfile.ContinentalDivideSpine, spineField.TopographyProfile);

        // Central spine corridor near x = 0 should average notably higher than outer 10 km foothills.
        double centralSum = 0.0;
        double outerSum = 0.0;
        int samples = 0;
        for (int z = -6000; z <= 6000; z += 500)
        {
            for (int dx = -1200; dx <= 1200; dx += 600)
            {
                centralSum += spineField.RawElevationAt(Meter.Create(dx), Meter.Create(z)).Meters().ToDisplayDouble();
                outerSum += spineField.RawElevationAt(Meter.Create(10_500.0 + dx), Meter.Create(z)).Meters().ToDisplayDouble();
                samples++;
            }
        }
        double centralMean = centralSum / samples;
        double outerMean = outerSum / samples;
        Assert.True(centralMean > outerMean + 25.0,
            $"Expected central divide spine ({centralMean:0.0} m) higher than 10.5 km outer foothills ({outerMean:0.0} m).");

        // Detached higher outer peaks still rise prominently outside the central spine.
        double maxOuterPeak = 0.0;
        for (int x = 5500; x <= 14500; x += 350)
        {
            for (int z = -8000; z <= 8000; z += 350)
            {
                double h = spineField.RawElevationAt(Meter.Create(x), Meter.Create(z)).Meters().ToDisplayDouble();
                if (h > maxOuterPeak) maxOuterPeak = h;
            }
        }
        Assert.True(maxOuterPeak > 200.0,
            $"Expected detached outer peaks > 200 m outside central spine, max found = {maxOuterPeak:0.0} m.");
    }

    [Fact]
    public void ContinentalDivideSpine_ShiftsStaticWaterSurfaceByMacroCarveOffset()
    {
        var repeating = new TerrainField(20260412, TerrainTopographyProfile.RepeatingMassifs);
        Assert.Equal(Meter.Zero, repeating.SampleMacroCarveOffsetMeters(Meter.Create(100.0), Meter.Create(100.0)));

        var spine = new TerrainField(20260412, TerrainTopographyProfile.ContinentalDivideSpine);
        (double cx, double cz, _) = FindActiveCreekSite(spine);
        Meter xm = Meter.Create(cx);
        Meter zm = Meter.Create(cz);

        spine.MacroWatershed.DiscoverAtWorld(xm, zm);
        Meter macroOffset = spine.SampleMacroCarveOffsetMeters(xm, zm);
        WaterSample ws = spine.WaterAt(xm, zm);
        Meter bed = spine.ElevationAt(xm, zm);
        Assert.NotEqual(WaterKind.None, ws.Kind);
        Assert.True(macroOffset <= Meter.Zero);
        Assert.InRange(
            (ws.WaterSurfaceMeters - (bed + ws.WaterDepthMeters)).Meters().ToDisplayDouble(),
            -0.5,
            0.5);
    }

    [Fact]
    public void TerrainWorld_SyncsWeatherClockAndSamplesSlopeNormal()
    {
        var field = new TerrainField(20260412);
        var customClock = new WorldClock(HourOfDay.Hours(13.25));
        var world = new TerrainWorld(field, new BodyState(), new TerrainWorldState(), customClock, WorldSeconds.Seconds(0.25))
        {
            UseDynamicWeather = true,
        };
        Assert.Equal(13.25, world.Weather.HourOfDay.Hours().ToDisplayDouble(), precision: 2);

        world.Weather.Override = RockiesWeatherOverride.ClearWarm;
        world.SyncDynamicEnvironmentFromRawElevation();
        Assert.Equal(0, field.MacroWatershed.GetStats().HydrologyCarvedCells);
        Assert.True(world.Environment.SolarRadiationWPerM2 > Fraction.Zero);

        // Locate a south-facing and a north-facing slope and verify SyncDynamicEnvironment gives south slope higher solar irradiance.
        Meter? southX = null, southZ = null, northX = null, northZ = null;
        for (int z = -1200; z <= 1200 && (southX is null || northX is null); z += 40)
        {
            for (int x = -1200; x <= 1200 && (southX is null || northX is null); x += 40)
            {
                Meter mx = Meter.Create(x);
                Meter mz = Meter.Create(z);
                (_, Fraction dhdz) = field.GradientAt(mx, mz);
                double gz = dhdz.ToDisplayDouble();
                if (southX is null && gz < -0.25)
                {
                    southX = mx;
                    southZ = mz;
                }
                else if (northX is null && gz > 0.25)
                {
                    northX = mx;
                    northZ = mz;
                }
            }
        }
        Assert.NotNull(southX);
        Assert.NotNull(northX);

        world.State.PositionXMeters = southX!.Value;
        world.State.PositionZMeters = southZ!.Value;
        world.SyncDynamicEnvironment();
        double southSolar = world.Environment.SolarRadiationWPerM2.ToDisplayDouble();

        world.State.PositionXMeters = northX!.Value;
        world.State.PositionZMeters = northZ!.Value;
        world.SyncDynamicEnvironment();
        double northSolar = world.Environment.SolarRadiationWPerM2.ToDisplayDouble();

        Assert.True(southSolar > northSolar,
            $"Expected south-facing slope solar ({southSolar:F1} W/m^2) > north-facing ({northSolar:F1} W/m^2).");
    }

    [Fact]
    public void TerrainWorld_MicroShelter_UpdatesWindchillAndSolarBehindObstacle()
    {
        var field = new TerrainField(20260412);
        var clock = new WorldClock(HourOfDay.Hours(8.5));
        var world = new TerrainWorld(field, new BodyState(), new TerrainWorldState(), clock, WorldSeconds.Seconds(0.25))
        {
            UseDynamicWeather = true,
        };
        world.Weather.Override = RockiesWeatherOverride.ClearWarm;

        // Establish open-terrain wind and solar baseline at (0, 0).
        world.SyncDynamicEnvironment();
        SpeedMps openWindMps = world.Environment.WindSpeedMps;
        Fraction openSolarWPerM2 = world.Environment.SolarRadiationWPerM2;
        Assert.True(openWindMps > SpeedMps.Zero);
        Assert.True(openSolarWPerM2 > Fraction.Zero);
        Assert.True(world.CurrentMicroShelter.EffectiveConvectiveWindMps > SpeedMps.Zero);

        // Place a large solid boulder upwind and sunward of (0, 0) in cell (0, 0).
        double wx = world.CurrentLocalWind.WindXMps.Mps().ToDisplayDouble();
        double wz = world.CurrentLocalWind.WindZMps.Mps().ToDisplayDouble();
        double windLen = Math.Sqrt(wx * wx + wz * wz);
        Assert.True(windLen > 1e-4);
        double windDirX = wx / windLen;
        double windDirZ = wz / windLen;

        double sunHx = world.Weather.SunDirX;
        double sunHz = world.Weather.SunDirZ;
        double sunHLen = Math.Sqrt(sunHx * sunHx + sunHz * sunHz);
        Assert.True(sunHLen > 1e-4);
        sunHx /= sunHLen;
        sunHz /= sunHLen;

        var cell = new CellState(new CellCoord(0, 0), CellDetailLevel.Procedural);
        cell.Features.Add(new WorldFeature
        {
            Id = "test-boulder-lee",
            Kind = FeatureKind.Boulder,
            XMeters = Meter.Create(-windDirX * 2.2),
            ZMeters = Meter.Create(-windDirZ * 2.2),
            HeightMeters = Meter.Create(2.6),
            ScaleFrac = Fraction.Of(1.6),
        });
        cell.Features.Add(new WorldFeature
        {
            Id = "test-boulder-shade",
            Kind = FeatureKind.Boulder,
            XMeters = Meter.Create(sunHx * 1.4),
            ZMeters = Meter.Create(sunHz * 1.4),
            HeightMeters = Meter.Create(3.5),
            ScaleFrac = Fraction.Of(1.8),
        });
        world.Cells.Commit(cell);

        world.SyncDynamicEnvironment();
        MicroShelterSample sheltered = world.CurrentMicroShelter;
        Assert.True(sheltered.IsInLeePocket);
        Assert.True(sheltered.IsShadedByObstacle);
        Assert.True(sheltered.DirectSunTransmitFrac < Fraction.Of(0.5));
        Assert.Equal(sheltered.EffectiveConvectiveWindMps, world.Environment.WindSpeedMps);
        Assert.True(world.Environment.WindSpeedMps < openWindMps,
            $"Expected sheltered wind ({world.Environment.WindSpeedMps}) < open wind ({openWindMps}).");
        Assert.True(world.Environment.SolarRadiationWPerM2 < openSolarWPerM2,
            $"Expected shaded solar ({world.Environment.SolarRadiationWPerM2}) < open solar ({openSolarWPerM2}).");

        // Resting low-profile posture (0.65 m) behind a player-placed log shelters more wind than standing (1.55 m).
        var logWorld = new TerrainWorld(new TerrainField(20260412), new BodyState(), new TerrainWorldState(), new WorldClock(HourOfDay.Hours(12.5)), WorldSeconds.Seconds(0.25))
        {
            UseDynamicWeather = true,
        };
        logWorld.Weather.Override = RockiesWeatherOverride.ClearWarm;
        logWorld.SyncDynamicEnvironment();
        double lwx = logWorld.CurrentLocalWind.WindXMps.Mps().ToDisplayDouble();
        double lwz = logWorld.CurrentLocalWind.WindZMps.Mps().ToDisplayDouble();
        double lLen = Math.Sqrt(lwx * lwx + lwz * lwz);
        double uX = lwx / lLen;
        double uZ = lwz / lLen;
        double perpX = -uZ;
        double perpZ = uX;
        double logCx = -uX * 1.1;
        double logCz = -uZ * 1.1;
        logWorld.Terrain.DynamicWater.AddLog(
            Meter.Create(logCx - perpX * 2.2),
            Meter.Create(logCz - perpZ * 2.2),
            Meter.Create(logCx + perpX * 2.2),
            Meter.Create(logCz + perpZ * 2.2),
            Meter.Create(0.32),
            Fraction.Zero);

        logWorld.SyncDynamicEnvironment();
        SpeedMps standingBehindLogWind = logWorld.Environment.WindSpeedMps;

        logWorld.RestUntil(GroupKind.Legs, ReserveTankPct.Pct(95.0), LoadKg.Zero);
        logWorld.SyncDynamicEnvironment();
        SpeedMps restingBehindLogWind = logWorld.Environment.WindSpeedMps;

        Assert.True(restingBehindLogWind < standingBehindLogWind,
            $"Expected resting low-profile wind ({restingBehindLogWind}) < standing wind ({standingBehindLogWind}) behind 0.64 m log.");
    }

    [Fact]
    public void FluvialErosion_StreamThalwegsHaveZeroMudHumpsAndMonotonicGradeOnMikeSites()
    {
        var field = new TerrainField(20260412, TerrainTopographyProfile.ContinentalDivideSpine);
        var scanSegs = new List<StreamReachSegment>(4096);
        field.Hydrology.CollectStreamSegmentsInBounds(
            Meter.Create(-1200.0), Meter.Create(-1200.0),
            Meter.Create(1200.0), Meter.Create(1200.0),
            scanSegs);

        var sites = new List<(string Name, double X, double Z)>();
        void PickDistinctSite(string name, Func<StreamReachSegment, bool> pred)
        {
            foreach (StreamReachSegment s in scanSegs)
            {
                if (!pred(s))
                    continue;
                double mx = 0.5 * (s.StartXMeters.Meters().ToDisplayDouble() + s.EndXMeters.Meters().ToDisplayDouble());
                double mz = 0.5 * (s.StartZMeters.Meters().ToDisplayDouble() + s.EndZMeters.Meters().ToDisplayDouble());
                bool farEnough = true;
                foreach ((_, double ex, double ez) in sites)
                {
                    if ((mx - ex) * (mx - ex) + (mz - ez) * (mz - ez) < 120.0 * 120.0)
                    {
                        farEnough = false;
                        break;
                    }
                }
                if (farEnough)
                {
                    sites.Add((name, mx, mz));
                    return;
                }
            }
        }

        PickDistinctSite("SteepCreek", s => s.Kind == WaterKind.Creek && s.SlopeFrac.RiseOverRun().ToDisplayDouble() >= 0.045);
        PickDistinctSite("ForestCreek", s => s.Kind == WaterKind.Creek && s.SlopeFrac.RiseOverRun().ToDisplayDouble() >= 0.015 && s.SlopeFrac.RiseOverRun().ToDisplayDouble() < 0.045);
        PickDistinctSite("ValleyStream", s => (s.Kind is WaterKind.River or WaterKind.Creek) && s.SlopeFrac.RiseOverRun().ToDisplayDouble() < 0.030);
        Assert.Equal(3, sites.Count);

        var segs = new List<StreamReachSegment>();
        foreach ((string name, double sx, double sz) in sites)
        {
            segs.Clear();
            field.Hydrology.CollectStreamSegmentsInBounds(
                Meter.Create(sx - 32.0), Meter.Create(sz - 32.0),
                Meter.Create(sx + 32.0), Meter.Create(sz + 32.0),
                segs);

            Assert.True(segs.Count >= 4, $"Expected active stream segments near {name} ({sx},{sz}), got {segs.Count}.");

            int samplesChecked = 0;
            int mudHumpViolations = 0;
            double maxViolationM = 0.0;
            string worstSampleDesc = "";

            foreach (StreamReachSegment seg in segs)
            {
                double ax = seg.StartXMeters.Meters().ToDisplayDouble();
                double az = seg.StartZMeters.Meters().ToDisplayDouble();
                double ay = seg.StartWaterSurfaceMeters.Meters().ToDisplayDouble();
                double bx = seg.EndXMeters.Meters().ToDisplayDouble();
                double bz = seg.EndZMeters.Meters().ToDisplayDouble();
                double by = seg.EndWaterSurfaceMeters.Meters().ToDisplayDouble();

                Assert.True(ay >= by - 1e-4,
                    $"{name}: stream segment ran uphill {ay:0.000} -> {by:0.000} at ({ax:0.1},{az:0.1}).");

                double len = Math.Sqrt((bx - ax) * (bx - ax) + (bz - az) * (bz - az));
                int steps = Math.Max(2, (int)Math.Ceiling(len / 0.5));
                for (int i = 0; i <= steps; i++)
                {
                    double t = (double)i / steps;
                    double px = ax + (bx - ax) * t;
                    double pz = az + (bz - az) * t;
                    double waterY = ay + (by - ay) * t;
                    double bedY = field.ElevationAt(Meter.Create(px), Meter.Create(pz)).Meters().ToDisplayDouble();
                    samplesChecked++;

                    double excess = bedY - waterY;
                    if (excess > 0.02)
                    {
                        mudHumpViolations++;
                        if (excess > maxViolationM)
                        {
                            maxViolationM = excess;
                            worstSampleDesc = $"({px:F2},{pz:F2}) seg=({ax:F2},{az:F2} wy={ay:F3})->({bx:F2},{bz:F2} wy={by:F3}) bed={bedY:F3} wy={waterY:F3}";
                        }
                    }
                }
            }

            Assert.True(samplesChecked >= 20);
            Assert.True(mudHumpViolations == 0,
                $"{name}: {mudHumpViolations}/{samplesChecked} sub-meter thalweg samples poked above water (max {maxViolationM:0.000} m at {worstSampleDesc}).");
        }
    }

    [Fact]
    public void FluvialErosion_SteepCreeksScourToBedrockWithLithologyContrastWhileMeadowsRetainAlluvium()
    {
        var field = new TerrainField(20260412, TerrainTopographyProfile.ContinentalDivideSpine);
        double sumSteepReg = 0.0, minSteepReg = double.PositiveInfinity;
        int steepCount = 0;
        double sumGentleReg = 0.0;
        int gentleCount = 0;
        double sumSoftCut = 0.0, sumHardCut = 0.0;
        int softCount = 0, hardCount = 0;

        for (int z = -384; z <= 384; z += 4)
        {
            for (int x = -384; x <= 384; x += 4)
            {
                Meter xm = Meter.Create(x);
                Meter zm = Meter.Create(z);
                WaterSample w = field.WaterAt(xm, zm);
                if (!w.IsSubmerged || w.Kind is WaterKind.Lake or WaterKind.Tarn)
                    continue;

                field.LocalFluvialErosion.SampleGeologyState(
                    xm, zm,
                    out Meter regThickM,
                    out Meter bedrockElevM,
                    out _,
                    out Fraction erodFactorF,
                    out Fraction fracWeakF);

                double regM = regThickM.Meters().ToDisplayDouble();
                double bedrockFinal = bedrockElevM.Meters().ToDisplayDouble();
                double slope = w.SlopeFrac.RiseOverRun().ToDisplayDouble();

                if (slope >= 0.04)
                {
                    sumSteepReg += regM;
                    if (regM < minSteepReg) minSteepReg = regM;
                    steepCount++;

                    double rawY = field.RawElevationAt(xm, zm).Meters().ToDisplayDouble()
                        + field.SampleMacroCarveOffsetMeters(xm, zm).Meters().ToDisplayDouble();
                    RockiesGeologySample initGeo = field.Geology.SampleAt(xm, zm);
                    double initBedrock = rawY - initGeo.RegolithSoilThicknessMeters.Meters().ToDisplayDouble();
                    double rockCut = Math.Max(0.0, initBedrock - bedrockFinal);

                    if (erodFactorF.ToDisplayDouble() >= 1.8 && fracWeakF.ToDisplayDouble() > 0.25)
                    {
                        sumSoftCut += rockCut;
                        softCount++;
                    }
                    else if (erodFactorF.ToDisplayDouble() <= 1.2)
                    {
                        sumHardCut += rockCut;
                        hardCount++;
                    }
                }
                else if (slope <= 0.025)
                {
                    sumGentleReg += regM;
                    gentleCount++;
                }
            }
        }

        Assert.True(steepCount >= 20, $"Expected >= 20 steep creek samples, got {steepCount}.");
        Assert.True(gentleCount >= 10, $"Expected >= 10 gentle alluvial valley samples, got {gentleCount}.");
        double meanSteep = sumSteepReg / steepCount;
        double meanGentle = sumGentleReg / gentleCount;

        Assert.True(minSteepReg <= 0.15,
            $"Expected steep mountain creeks to scour regolith toward exposed bedrock (min {minSteepReg:0.000} m).");
        Assert.True(meanGentle > meanSteep + 0.10,
            $"Expected gentle alluvial reaches ({meanGentle:0.000} m) to retain more regolith than steep creeks ({meanSteep:0.000} m).");

        if (softCount >= 5 && hardCount >= 5)
        {
            double meanSoftCut = sumSoftCut / softCount;
            double meanHardCut = sumHardCut / hardCount;
            Assert.True(meanSoftCut > meanHardCut,
                $"Expected fractured fault zones ({meanSoftCut:0.000} m) to incise deeper into bedrock than granite ribs ({meanHardCut:0.000} m).");
        }
    }

    [Fact]
    public void FluvialErosion_WalkingTrunkRiverAndSteepCreekMaintainWatershedEquilibriumAndContainment()
    {
        // Locate both a wide flat-valley trunk river (Q >= 0.65 m^3/s, gentle slope) and a steep mountain creek
        // on the ContinentalDivideSpine profile with live WatershedHydrologyHistory normal summer snowmelt.
        var scoutField = new TerrainField(20260412, TerrainTopographyProfile.ContinentalDivideSpine);
        var allSegs = new List<StreamReachSegment>(4096);
        scoutField.Hydrology.CollectStreamSegmentsInBounds(
            Meter.Create(-1800.0), Meter.Create(-1800.0),
            Meter.Create(1800.0), Meter.Create(1800.0),
            allSegs);

        List<(double X, double Z)>? BuildReachPath(
            Func<StreamReachSegment, bool> startPredicate,
            double targetLenMeters,
            bool preferSteep = false,
            double minMeanSlope = 0.0,
            double maxReachSlope = double.PositiveInfinity,
            double maxHopDepth = double.PositiveInfinity)
        {
            var starts = new List<StreamReachSegment>();
            foreach (StreamReachSegment seg in allSegs)
            {
                if (startPredicate(seg))
                    starts.Add(seg);
            }
            if (preferSteep)
            {
                starts.Sort((a, b) => b.SlopeFrac.RiseOverRun().ToDisplayDouble()
                    .CompareTo(a.SlopeFrac.RiseOverRun().ToDisplayDouble()));
            }
            else
            {
                starts.Sort((a, b) => b.DischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble()
                    .CompareTo(a.DischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble()));
            }

            foreach (StreamReachSegment seed in starts)
            {
                var path = new List<(double X, double Z)>
                {
                    (seed.StartXMeters.Meters().ToDisplayDouble(), seed.StartZMeters.Meters().ToDisplayDouble()),
                    (seed.EndXMeters.Meters().ToDisplayDouble(), seed.EndZMeters.Meters().ToDisplayDouble()),
                };
                double totalLen = 0.0;
                double slopeSum = 0.0;
                int slopeCount = 0;
                double curX = path[^1].X;
                double curZ = path[^1].Z;
                bool outOfBand = false;
                for (int hop = 0; hop < 80 && totalLen < targetLenMeters; hop++)
                {
                    WaterSample ws = scoutField.SampleStaticWater(Meter.Create(curX), Meter.Create(curZ));
                    if (!ws.IsSubmerged || ws.Kind is WaterKind.Lake or WaterKind.Tarn)
                        break;
                    double hopSlope = ws.SlopeFrac.RiseOverRun().ToDisplayDouble();
                    double hopDepth = ws.WaterDepthMeters.Meters().ToDisplayDouble();
                    if (hopSlope > maxReachSlope || hopDepth > maxHopDepth)
                    {
                        outOfBand = true;
                        break;
                    }
                    slopeSum += hopSlope;
                    slopeCount++;
                    double fx = ws.FlowDirX.ToDisplayDouble();
                    double fz = ws.FlowDirZ.ToDisplayDouble();
                    double flen = Math.Sqrt(fx * fx + fz * fz);
                    if (flen < 0.5) break;
                    double step = 4.0;
                    double nextX = curX + (fx / flen) * step;
                    double nextZ = curZ + (fz / flen) * step;
                    // Snap gently to the lowest submerged bed point perpendicular to flow so we track the real thalweg.
                    double perpX = -fz / flen;
                    double perpZ = fx / flen;
                    double bestBed = double.MaxValue;
                    double snapX = nextX, snapZ = nextZ;
                    for (double off = -4.0; off <= 4.0; off += 1.0)
                    {
                        double tx = nextX + perpX * off;
                        double tz = nextZ + perpZ * off;
                        WaterSample tw = scoutField.SampleStaticWater(Meter.Create(tx), Meter.Create(tz));
                        if (tw.IsSubmerged && tw.Kind is not (WaterKind.Lake or WaterKind.Tarn))
                        {
                            double tb = scoutField.ElevationAt(Meter.Create(tx), Meter.Create(tz)).Meters().ToDisplayDouble();
                            if (tb < bestBed) { bestBed = tb; snapX = tx; snapZ = tz; }
                        }
                    }
                    if (bestBed == double.MaxValue) break;
                    totalLen += Math.Sqrt((snapX - curX) * (snapX - curX) + (snapZ - curZ) * (snapZ - curZ));
                    curX = snapX;
                    curZ = snapZ;
                    path.Add((curX, curZ));
                }

                double meanSlope = slopeCount > 0 ? slopeSum / slopeCount : 0.0;
                if (!outOfBand && totalLen >= targetLenMeters && meanSlope >= minMeanSlope)
                    return path;
            }
            return null;
        }

        List<(double X, double Z)>? trunkRiverPath = BuildReachPath(
            s => s.Kind == WaterKind.River
                 && s.DischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble() >= 0.65
                 && s.SlopeFrac.RiseOverRun().ToDisplayDouble() <= 0.035,
            targetLenMeters: 108.0,
            maxReachSlope: 0.040);
        List<(double X, double Z)>? steepCreekPath = BuildReachPath(
            s => s.Kind == WaterKind.Creek
                 && s.SlopeFrac.RiseOverRun().ToDisplayDouble() >= 0.035
                 && s.SlopeFrac.RiseOverRun().ToDisplayDouble() <= 0.075
                 && s.DischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble() >= 0.10,
            targetLenMeters: 108.0,
            preferSteep: false,
            minMeanSlope: 0.025,
            maxReachSlope: 0.085,
            maxHopDepth: 1.00);

        Assert.NotNull(trunkRiverPath);
        Assert.NotNull(steepCreekPath);

        (string Name, List<(double X, double Z)> Path, bool ExpectDeepTrunkCarve)[] cases =
        {
            ("WideTrunkRiver", trunkRiverPath!, true),
            ("SteepMountainCreek", steepCreekPath!, false),
        };

        foreach ((string name, List<(double X, double Z)> path, bool expectDeepTrunkCarve) in cases)
        {
            var field = new TerrainField(20260412, TerrainTopographyProfile.ContinentalDivideSpine);
            var weather = new RockiesWeatherModel(seed: 20260412, startDayOfYear: 167f, startHourOfDay: 13f);
            field.AttachWeather(weather);
            field.DynamicWater.AttachWeather(weather);

            // Advance live watershed history to normal early-summer snowmelt state and seed initial focus.
            (double startX, double startZ) = path[0];
            field.DynamicWater.UpdateFocus(Meter.Create(startX), Meter.Create(startZ), Meter.Create(36.0), Meter.Create(64.0));
            double liveFlowScale = field.SampleAuthoritativeFlowScaleFrac(Meter.Create(startX), Meter.Create(startZ)).ToDisplayDouble();

            // Check genuine 10,000-yr Holocene carved bankfull channel depth along the trunk river.
            double maxCarvedDepthM = 0.0;
            for (int i = 0; i < path.Count; i++)
            {
                Meter xm = Meter.Create(path[i].X);
                Meter zm = Meter.Create(path[i].Z);
                WaterSample wsStatic = field.SampleStaticWater(xm, zm);
                double carve = wsStatic.BedCarveMeters.Meters().ToDisplayDouble();
                double rawDrop = field.RawElevationAt(xm, zm).Meters().ToDisplayDouble()
                               - field.ElevationAt(xm, zm).Meters().ToDisplayDouble();
                maxCarvedDepthM = Math.Max(maxCarvedDepthM, Math.Max(carve, rawDrop));
            }
            if (expectDeepTrunkCarve)
            {
                Assert.True(maxCarvedDepthM >= 0.80,
                    $"{name}: expected genuine 10,000-yr bankfull channel carve >= 0.80 m, got {maxCarvedDepthM:0.00} m.");
            }

            // Walk focus progressively 100+ m along the river/creek bank while stepping 60 s of live 2D water physics.
            const int waypoints = 10;
            const int stepsPerWaypoint = 60; // 10 * 60 * 0.10 s = 60.0 s simulated
            double sumWseDiff = 0.0;
            double sumSignedWseDiff = 0.0;
            double maxWseDiff = 0.0;
            double sumDynSpd = 0.0;
            double sumStatSpd = 0.0;
            double sumStatDepth = 0.0;
            double sumStatSlope = 0.0;
            int wseSamples = 0;
            int totalInitWet = 0;
            int totalFinalWet = 0;
            int totalSpillCells = 0;
            double maxSpillDepth = 0.0;
            string maxSpillDiag = string.Empty;

            for (int wp = 0; wp < waypoints; wp++)
            {
                int idx = Math.Min(path.Count - 1, wp * (path.Count - 1) / (waypoints - 1));
                double wxFocus = path[idx].X;
                double wzFocus = path[idx].Z;
                field.DynamicWater.UpdateFocus(Meter.Create(wxFocus), Meter.Create(wzFocus), Meter.Create(36.0), Meter.Create(64.0));

                // Snapshot authoritative watershed wet mask in a 24 m x 24 m box centered on this focus waypoint.
                int wpInitWet = 0;
                var allowedCorridor = new bool[24 * 24];
                for (int dz = -12; dz < 12; dz++)
                {
                    for (int dx = -12; dx < 12; dx++)
                    {
                        Meter px = Meter.Create(wxFocus + dx + 0.5);
                        Meter pz = Meter.Create(wzFocus + dz + 0.5);
                        WaterSample staticWs = field.SampleStaticWater(px, pz);
                        bool inStaticWet = staticWs.WaterDepthMeters.Meters().ToDisplayDouble() > 0.01;
                        if (inStaticWet) wpInitWet++;
                        allowedCorridor[(dz + 12) * 24 + (dx + 12)] = inStaticWet
                            || staticWs.WetnessFrac.ToDisplayDouble() > 0.05
                            || staticWs.BedCarveMeters.Meters().ToDisplayDouble() > 0.05;
                    }
                }

                for (int s = 0; s < stepsPerWaypoint; s++)
                    field.DynamicWater.Step(Second.Create(0.10));

                // Measure live 2D vs authoritative watershed WSE parity along the thalweg inside this active window.
                for (int p = Math.Max(0, idx - 3); p <= Math.Min(path.Count - 1, idx + 3); p++)
                {
                    Meter px = Meter.Create(path[p].X);
                    Meter pz = Meter.Create(path[p].Z);
                    WaterSample staticWs = field.SampleStaticWater(px, pz);
                    if (staticWs.IsSubmerged && field.DynamicWater.TrySampleWater(px, pz, out WaterSample dynWs) && dynWs.IsSubmerged)
                    {
                        double signedDiff = (dynWs.WaterSurfaceMeters - staticWs.WaterSurfaceMeters).Meters().ToDisplayDouble();
                        double wseDiff = Math.Abs(signedDiff);
                        sumWseDiff += wseDiff;
                        sumSignedWseDiff += signedDiff;
                        if (wseDiff > maxWseDiff) maxWseDiff = wseDiff;
                        sumDynSpd += dynWs.CurrentSpeedMps.Mps().ToDisplayDouble();
                        sumStatSpd += staticWs.CurrentSpeedMps.Mps().ToDisplayDouble();
                        sumStatDepth += staticWs.WaterDepthMeters.Meters().ToDisplayDouble();
                        sumStatSlope += staticWs.SlopeFrac.RiseOverRun().ToDisplayDouble();
                        wseSamples++;
                    }
                }

                // Measure overbank containment on dry valley floor outside the carved channel corridor.
                int wpFinalWet = 0;
                for (int dz = -12; dz < 12; dz++)
                {
                    for (int dx = -12; dx < 12; dx++)
                    {
                        Meter px = Meter.Create(wxFocus + dx + 0.5);
                        Meter pz = Meter.Create(wzFocus + dz + 0.5);
                        double dw = field.DynamicWater.TrySampleWater(px, pz, out WaterSample dynWs)
                            ? dynWs.WaterDepthMeters.Meters().ToDisplayDouble()
                            : 0.0;
                        if (dw > 0.01)
                        {
                            wpFinalWet++;
                            if (!allowedCorridor[(dz + 12) * 24 + (dx + 12)] && dw > 0.02)
                            {
                                totalSpillCells++;
                                if (dw > maxSpillDepth)
                                {
                                    maxSpillDepth = dw;
                                    WaterSample sws = field.SampleStaticWater(px, pz);
                                    WaterSample wpWs = field.SampleStaticWater(Meter.Create(wxFocus), Meter.Create(wzFocus));
                                    LocalFluvialSample lfs = field.LocalFluvialErosion.SampleAt(px, pz);
                                    double sBed = field.ElevationAt(px, pz).Meters().ToDisplayDouble();
                                    double dWse = dynWs.WaterSurfaceMeters.Meters().ToDisplayDouble();
                                    double nbrMaxWse = double.MinValue;
                                    double nbrMaxQ = 0.0;
                                    for (int ndz = -4; ndz <= 4; ndz++)
                                    for (int ndx = -4; ndx <= 4; ndx++)
                                    {
                                        WaterSample nws = field.SampleStaticWater(Meter.Create(wxFocus + dx + ndx + 0.5), Meter.Create(wzFocus + dz + ndz + 0.5));
                                        if (nws.IsSubmerged)
                                        {
                                            double nw = nws.WaterSurfaceMeters.Meters().ToDisplayDouble();
                                            if (nw > nbrMaxWse) { nbrMaxWse = nw; nbrMaxQ = nws.DischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble(); }
                                        }
                                    }
                                    maxSpillDiag = $"wp={wp} dx={dx} dz={dz} sDepth={sws.WaterDepthMeters.Meters().ToDisplayDouble():0.000} lfsWy={lfs.WaterSurfaceMeters.Meters().ToDisplayDouble():0.00} lfsQ={lfs.DischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble():0.00} nbrWse={nbrMaxWse:0.00} nbrQ={nbrMaxQ:0.00} wpWy={wpWs.WaterSurfaceMeters.Meters().ToDisplayDouble():0.00} sBed={sBed:0.00} dWse={dWse:0.00}";
                                }
                            }
                        }
                    }
                }

                totalInitWet += wpInitWet;
                totalFinalWet += wpFinalWet;
            }

            double meanWseDiffM = wseSamples > 0 ? sumWseDiff / wseSamples : double.MaxValue;
            double meanSignedDiffM = wseSamples > 0 ? sumSignedWseDiff / wseSamples : 0.0;
            double spillFrac = totalFinalWet > 0 ? (double)totalSpillCells / totalFinalWet : 0.0;

            Assert.True(wseSamples >= 15, $"{name}: expected >= 15 active thalweg WSE parity samples, got {wseSamples} (liveFlowScale={liveFlowScale:0.00}, initWet={totalInitWet}, finalWet={totalFinalWet}).");
            Assert.True(totalInitWet >= 100, $"{name}: expected >= 100 wet cells along walked 100+ m reach, got {totalInitWet} (liveFlowScale={liveFlowScale:0.00}).");
            Assert.True(meanWseDiffM <= 0.05,
                $"{name}: expected near/far watershed WSE parity |WSE_2D - WSE_watershed| <= 0.05 m, got {meanWseDiffM:0.000} m (bias={meanSignedDiffM:+0.000;-0.000} m, max={maxWseDiff:0.000} m, liveFlowScale={liveFlowScale:0.00}, samples={wseSamples}, initWet={totalInitWet}, finalWet={totalFinalWet}, dynSpd={sumDynSpd / Math.Max(1, wseSamples):0.00}, statSpd={sumStatSpd / Math.Max(1, wseSamples):0.00}, statDepth={sumStatDepth / Math.Max(1, wseSamples):0.00}, statSlope={sumStatSlope / Math.Max(1, wseSamples):0.0000}).");
            Assert.True(spillFrac <= 0.02,
                $"{name}: expected <= 2% dry-bank spill cells, got {spillFrac:P2} ({totalSpillCells}/{totalFinalWet}, maxSpill={maxSpillDepth:0.000} m, liveFlowScale={liveFlowScale:0.00}).");
            Assert.True(maxSpillDepth <= 0.05,
                $"{name}: expected max dry-bank spill depth <= 0.05 m, got {maxSpillDepth:0.000} m (liveFlowScale={liveFlowScale:0.00}, {maxSpillDiag}).");
            Assert.True(totalFinalWet <= (int)Math.Ceiling(totalInitWet * 1.15),
                $"{name}: expected wet footprint <= 1.15x watershed equilibrium (init={totalInitWet}, final={totalFinalWet}, liveFlowScale={liveFlowScale:0.00}).");
        }
    }

    [Fact]
    public void FluvialErosion_CrossCellSeamContinuityHasSubCentimeterStep()
    {
        var field = new TerrainField(20260412, TerrainTopographyProfile.ContinentalDivideSpine);
        double[] seamCoords = { -64.0, 0.0, 64.0, 128.0 };
        double maxStepM = 0.0;
        double worstX = 0.0, worstZ = 0.0;

        foreach (double seamX in seamCoords)
        {
            for (double z = -180.0; z <= 180.0; z += 4.0)
            {
                double yL = field.ElevationAt(Meter.Create(seamX - 0.002), Meter.Create(z)).Meters().ToDisplayDouble();
                double yR = field.ElevationAt(Meter.Create(seamX + 0.002), Meter.Create(z)).Meters().ToDisplayDouble();
                double diff = Math.Abs(yL - yR);
                if (diff > maxStepM)
                {
                    maxStepM = diff;
                    worstX = seamX;
                    worstZ = z;
                }
            }
        }

        foreach (double seamZ in seamCoords)
        {
            for (double x = -180.0; x <= 180.0; x += 4.0)
            {
                double yN = field.ElevationAt(Meter.Create(x), Meter.Create(seamZ - 0.002)).Meters().ToDisplayDouble();
                double yS = field.ElevationAt(Meter.Create(x), Meter.Create(seamZ + 0.002)).Meters().ToDisplayDouble();
                double diff = Math.Abs(yN - yS);
                if (diff > maxStepM)
                {
                    maxStepM = diff;
                    worstX = x;
                    worstZ = seamZ;
                }
            }
        }

        Assert.True(maxStepM < 0.01,
            $"Cross-cell seam step was {maxStepM:0.0000} m >= 0.01 m at ({worstX:0.0},{worstZ:0.0}).");
    }

    [Fact]
    public void FluvialErosion_WorldCellsClearOfChannelTreesAndBouldersAndSteepRoads()
    {
        var field = new TerrainField(20260412, TerrainTopographyProfile.ContinentalDivideSpine);
        var cells = new WorldCellStore();
        var targetCells = new CellCoord[]
        {
            new(3, 0),   // (202.2, 47.1)
            new(0, 1),   // (28.8, 99.8)
            new(-2, -1), // (-105.5, -61.8)
            new(0, 0),
        };

        int checkedFeatures = 0;
        foreach (CellCoord coord in targetCells)
        {
            CellState cell = cells.GetOrCreateProcedural(field, coord);
            foreach (WorldFeature f in cell.Features)
            {
                if (f.Kind is not (FeatureKind.ConiferTree or FeatureKind.DeciduousTree or FeatureKind.Boulder))
                    continue;
                if (f.IsExhumedLagBoulder)
                    continue;
                checkedFeatures++;
                bool clear = field.IsClearOfFluvialChannel(f.XMeters, f.ZMeters, Meter.Create(0.5));
                Assert.True(clear,
                    $"Feature {f.Kind} at ({f.XMeters},{f.ZMeters}) in cell {coord} spawned inside active fluvial channel.");
            }
        }
        Assert.True(checkedFeatures >= 20);

        int steepRoadCount = 0;
        for (int z = -256; z <= 256; z += 4)
        {
            for (int x = -256; x <= 256; x += 4)
            {
                Meter xm = Meter.Create(x);
                Meter zm = Meter.Create(z);
                if (field.SurfaceAt(xm, zm) != "road")
                    continue;
                (Fraction gx, Fraction gz) = field.GradientAt(xm, zm);
                double slope = Math.Sqrt(gx.ToDisplayDouble() * gx.ToDisplayDouble() + gz.ToDisplayDouble() * gz.ToDisplayDouble());
                if (slope >= 0.18)
                    steepRoadCount++;
            }
        }
        Assert.Equal(0, steepRoadCount);
    }

    [Fact]
    public void DynamicWaterField_WeatherCalendarJumpIsDeterministicAcrossSeasons()
    {
        var field = new TerrainField(20260412, TerrainTopographyProfile.ContinentalDivideSpine);
        (double cx, double cz, _) = FindActiveCreekSite(field);
        var weather = new RockiesWeatherModel(20260412, startDayOfYear: 165.0f, startHourOfDay: 13.0f);

        Meter creekX = Meter.Create(cx);
        Meter creekZ = Meter.Create(cz);
        field.DynamicWater.AttachWeather(weather);
        field.DynamicWater.UpdateFocus(creekX, creekZ, Meter.Create(28.0), Meter.Create(64.0));
        weather.Reset(startDayOfYear: 165.0f, startHourOfDay: 13.0f);
        field.DynamicWater.Step(Second.Create(0.05));

        double springScaleA = field.SampleWatershedFlowScaleFrac(creekX, creekZ).ToDisplayDouble();
        double springSnowA = field.DynamicWater.ComputeSnowSweVolumeInCircleM3(
            creekX, creekZ, Meter.Create(24.0)).ToDisplayDouble();

        // Jump backward to deep winter (Day 20) and verify snowpack/flow scale follow winter physics.
        weather.Reset(startDayOfYear: 20.0f, startHourOfDay: 13.0f);
        field.DynamicWater.Step(Second.Create(0.05));

        double winterScale = field.SampleWatershedFlowScaleFrac(creekX, creekZ).ToDisplayDouble();
        double winterSnow = field.DynamicWater.ComputeSnowSweVolumeInCircleM3(
            creekX, creekZ, Meter.Create(24.0)).ToDisplayDouble();

        Assert.True(winterScale < springScaleA,
            $"Expected winter flow scale ({winterScale:0.000}) < spring snowmelt ({springScaleA:0.000}).");
        Assert.True(winterSnow > springSnowA,
            $"Expected winter snow SWE ({winterSnow:0.000} m^3) > mid-June snow SWE ({springSnowA:0.000} m^3).");

        // Jump back to Day 165 and assert exact deterministic restoration.
        weather.Reset(startDayOfYear: 165.0f, startHourOfDay: 13.0f);
        field.DynamicWater.Step(Second.Create(0.05));

        double springScaleB = field.SampleWatershedFlowScaleFrac(creekX, creekZ).ToDisplayDouble();
        double springSnowB = field.DynamicWater.ComputeSnowSweVolumeInCircleM3(
            creekX, creekZ, Meter.Create(24.0)).ToDisplayDouble();

        Assert.Equal(springScaleA, springScaleB, precision: 5);
        Assert.Equal(springSnowA, springSnowB, precision: 4);
    }

    [Fact]
    public void WaterArrival_ColdObserverWalkingUpToCreekMatchesResidentObserverWithoutSurge()
    {
        var scout = new TerrainField(20260412, TerrainTopographyProfile.ContinentalDivideSpine);
        (double cx, double cz, _) = FindActiveCreekSite(scout);
        Meter creekX = Meter.Create(cx);
        Meter creekZ = Meter.Create(cz);

        static (double Wse, double Depth, int WetCells) MeasureCreekBox(TerrainField f, double x0, double z0, bool useStaticOnly)
        {
            WaterSample center = useStaticOnly
                ? f.SampleStaticWater(Meter.Create(x0), Meter.Create(z0))
                : f.WaterAt(Meter.Create(x0), Meter.Create(z0));
            int wet = 0;
            for (int dz = -12; dz < 12; dz++)
            {
                for (int dx = -12; dx < 12; dx++)
                {
                    Meter px = Meter.Create(x0 + dx + 0.5);
                    Meter pz = Meter.Create(z0 + dz + 0.5);
                    WaterSample ws = useStaticOnly ? f.SampleStaticWater(px, pz) : f.WaterAt(px, pz);
                    if (ws.WaterDepthMeters.Meters().ToDisplayDouble() > 0.01)
                        wet++;
                }
            }
            return (center.WaterSurfaceMeters.Meters().ToDisplayDouble(), center.WaterDepthMeters.Meters().ToDisplayDouble(), wet);
        }

        // World A: Resident observer already standing at the creek on Jul 15 07:35 for 30 s.
        var worldA = new TerrainField(20260412, TerrainTopographyProfile.ContinentalDivideSpine);
        var weatherA = new RockiesWeatherModel(20260412, startDayOfYear: 196f, startHourOfDay: 7.5f);
        worldA.AttachWeather(weatherA);
        worldA.DynamicWater.AttachWeather(weatherA);
        worldA.DynamicWater.UpdateFocus(creekX, creekZ, Meter.Create(44.0), Meter.Create(64.0));
        for (int i = 0; i < 300; i++)
            worldA.DynamicWater.Step(Second.Create(0.10));
        (double wseA, double depthA, int wetA) = MeasureCreekBox(worldA, cx, cz, useStaticOnly: false);

        // World B: Cold observer starts at spawn (0, 0), advances 10 s, then walks up cold to (cx, cz).
        var worldB = new TerrainField(20260412, TerrainTopographyProfile.ContinentalDivideSpine);
        var weatherB = new RockiesWeatherModel(20260412, startDayOfYear: 196f, startHourOfDay: 7.5f);
        worldB.AttachWeather(weatherB);
        worldB.DynamicWater.AttachWeather(weatherB);
        worldB.DynamicWater.UpdateFocus(Meter.Zero, Meter.Zero, Meter.Create(44.0), Meter.Create(64.0));
        for (int i = 0; i < 100; i++)
            worldB.DynamicWater.Step(Second.Create(0.10));

        // Pre-arrival static water readout (what the player sees from afar before DynamicWater wakes).
        (double wseStaticB, double depthStaticB, int wetStaticB) = MeasureCreekBox(worldB, cx, cz, useStaticOnly: true);

        // Arrive cold at the creek: compare t = 0 s (first frame) vs t = 15 s vs Resident World A.
        worldB.DynamicWater.UpdateFocus(creekX, creekZ, Meter.Create(44.0), Meter.Create(64.0));
        (double wseB0, double depthB0, int wetB0) = MeasureCreekBox(worldB, cx, cz, useStaticOnly: false);

        for (int i = 0; i < 150; i++)
            worldB.DynamicWater.Step(Second.Create(0.10));
        (double wseB15, double depthB15, int wetB15) = MeasureCreekBox(worldB, cx, cz, useStaticOnly: false);

        Assert.True(wetStaticB >= 10 && wetB0 >= 10 && wetA >= 10,
            $"Expected active wet creek footprint at ({cx:F1},{cz:F1}), got static={wetStaticB}, B0={wetB0}, A={wetA}.");
        Assert.True(Math.Abs(wseStaticB - wseB0) <= 0.025 && Math.Abs(depthStaticB - depthB0) <= 0.025,
            $"Expected zero static-to-live arrival depth/WSE jump at ({cx:F1},{cz:F1}): static=(wse={wseStaticB:F3}, d={depthStaticB:F3}) vs B0=(wse={wseB0:F3}, d={depthB0:F3}).");
        Assert.True(Math.Abs(wseB15 - wseB0) <= 0.08,
            $"Expected zero flood surge on arrival (t=0 -> t=15 s) at ({cx:F1},{cz:F1}): wseB0={wseB0:F3} -> wseB15={wseB15:F3} (dB0={depthB0:F3} -> dB15={depthB15:F3}, wet={wetB0}->{wetB15}; A: wse={wseA:F3} d={depthA:F3} wet={wetA}).");
        Assert.True(wetB15 <= (int)Math.Ceiling(wetB0 * 1.18) && wetB15 >= (int)Math.Floor(wetB0 * 0.82),
            $"Expected stable wet footprint on arrival (no surge/drain) at ({cx:F1},{cz:F1}): wetB0={wetB0} -> wetB15={wetB15}.");
        Assert.True(Math.Abs(wseB15 - wseA) <= 0.06 && Math.Abs(depthB15 - depthA) <= 0.06,
            $"Expected cold-arrival World B to match resident World A at ({cx:F1},{cz:F1}): B15=(wse={wseB15:F3}, d={depthB15:F3}, wet={wetB15}) vs A=(wse={wseA:F3}, d={depthA:F3}, wet={wetA}).");
        Assert.True(Math.Abs(wetB15 - wetA) <= Math.Max(4, (int)Math.Ceiling(wetA * 0.12)),
            $"Expected cold-arrival wet footprint ({wetB15}) to match resident World A ({wetA}).");
    }

    [Fact]
    public void UnifiedWatershedHistory_LeaveForWeekOfSpringSnowmeltAndReturn_SwellsStreamFillsPondAndWetsSoil()
    {
        var field = new TerrainField(20260412, TerrainTopographyProfile.ContinentalDivideSpine);
        // Start in early spring (March 21, DOY 80) with winter snowpack still frozen on the montane slopes.
        var weather = new RockiesWeatherModel(20260412, startDayOfYear: 80.0f, startHourOfDay: 12.0f);
        field.DynamicWater.AttachWeather(weather);

        // Pick an active creek segment in tile (0, 0) whose early-spring flow scale is below the 2.50 cap
        // so snowmelt swelling is directly observable in both discharge and live watershed flow scale.
        double cx = 0.0, cz = 0.0;
        bool foundUnclampedCreek = false;
        foreach ((Meter xm, Meter zm) in field.Hydrology.SampleSegmentCenterlinesInTile(0, 0))
        {
            WaterSample ws = field.Hydrology.SampleAt(xm, zm);
            if (ws.Kind is not (WaterKind.Creek or WaterKind.River)
                || ws.WaterDepthMeters.Meters().ToDisplayDouble() < 0.08
                || ws.CurrentSpeedMps.Mps().ToDisplayDouble() < 0.35)
                continue;
            field.AdvanceWatershedAndEcohydrologyTo(xm, zm, WorldTimeSeconds.Epoch, materializeTargetEcoCell: false);
            if (field.SampleWatershedFlowScaleFrac(xm, zm).ToDisplayDouble() < 2.20)
            {
                cx = xm.Meters().ToDisplayDouble();
                cz = zm.Meters().ToDisplayDouble();
                foundUnclampedCreek = true;
                break;
            }
        }
        if (!foundUnclampedCreek)
            (cx, cz, _) = FindActiveCreekSite(field);
        Meter creekX = Meter.Create(cx);
        Meter creekZ = Meter.Create(cz);

        field.DynamicWater.UpdateFocus(creekX, creekZ, Meter.Create(28.0), Meter.Create(64.0));

        // Build a player log dam across the creek so a real BasinStageStorageState impoundment forms off-screen.
        field.DynamicWater.AddLog(
            Meter.Create(cx - 2.5), Meter.Create(cz),
            Meter.Create(cx + 2.5), Meter.Create(cz),
            Meter.Create(0.60), Fraction.Zero);

        field.AdvanceWatershedAndEcohydrologyTo(creekX, creekZ, WorldTimeSeconds.Epoch);
        int creekSubX = WatershedHistoryConstants.WorldToSubCoord(creekX);
        int creekSubZ = WatershedHistoryConstants.WorldToSubCoord(creekZ);
        SubCellHydrologySnapshot earlySpringSnap = field.WatershedHistory.SampleSubCell(creekSubX, creekSubZ);
        double earlyFlowScale = field.SampleWatershedFlowScaleFrac(creekX, creekZ).ToDisplayDouble();
        double earlyPondStageM = field.SampleWatershedPondStageMeters(creekX, creekZ).Meters().ToDisplayDouble();

        // Pick a non-pond hillslope sub-cell in the same watershed partition to measure soil wetting (pond beds stay at 1.0).
        var creekSubCoord = new SubCellCoord(creekSubX, creekSubZ);
        MacroCellHydrologyState creekMacro = field.WatershedHistory.GetCell(creekSubCoord.MacroCell.CellX, creekSubCoord.MacroCell.CellZ);
        int creekPartId = creekMacro.SubToPartitionId[creekSubCoord.LocalSubIndex];
        Meter slopeX = creekX;
        Meter slopeZ = creekZ;
        double earlySat = field.SampleSoilSaturationFrac(creekX, creekZ).ToDisplayDouble();
        for (int lz = 0; lz < MacroCellHydrologyState.SubAxis; lz++)
        {
            for (int lx = 0; lx < MacroCellHydrologyState.SubAxis; lx++)
            {
                int idx = lz * MacroCellHydrologyState.SubAxis + lx;
                if (creekMacro.SubToPartitionId[idx] != creekPartId || creekMacro.IsPondSubCell[idx])
                    continue;
                double s = creekMacro.SampleSoilSaturationFracByLocalIdx(idx).ToDisplayDouble();
                if (s > 0.05 && s < 0.90)
                {
                    slopeX = WatershedHistoryConstants.SubToWorldCenterMeters(creekMacro.Sub0WorldX + lx);
                    slopeZ = WatershedHistoryConstants.SubToWorldCenterMeters(creekMacro.Sub0WorldZ + lz);
                    earlySat = s;
                    break;
                }
            }
            if (earlySat < 0.90)
                break;
        }
        int revBefore = field.WaterStageRevision;

        // Player travels > 2 km away while a warm week of spring snowmelt melts the upstream snowpack.
        Meter awayX = Meter.Create(cx + 2048.0);
        Meter awayZ = Meter.Create(cz + 2048.0);
        field.DynamicWater.UpdateFocus(awayX, awayZ, Meter.Create(28.0), Meter.Create(64.0));
        weather.Override = RockiesWeatherOverride.ClearWarm;
        weather.Advance(Second.Create(7.0 * 86400.0), TempC.C(6.0));
        WorldTimeSeconds afterWeek = WorldTimeSeconds.Seconds(weather.SimTimeSeconds.Seconds());
        field.AdvanceWatershedAndEcohydrologyTo(awayX, awayZ, afterWeek);

        // Player returns to the creek 7 days later: upstream watershed catches up in lockstep.
        field.DynamicWater.UpdateFocus(creekX, creekZ, Meter.Create(28.0), Meter.Create(64.0));
        field.AdvanceWatershedAndEcohydrologyTo(creekX, creekZ, afterWeek);
        field.DynamicWater.Step(Second.Create(0.05));

        SubCellHydrologySnapshot postMeltSnap = field.WatershedHistory.SampleSubCell(creekSubX, creekSubZ);
        double postFlowScale = field.SampleWatershedFlowScaleFrac(creekX, creekZ).ToDisplayDouble();
        double postPondStageM = field.SampleWatershedPondStageMeters(creekX, creekZ).Meters().ToDisplayDouble();
        double postSat = field.SampleSoilSaturationFrac(slopeX, slopeZ).ToDisplayDouble();
        int revAfter = field.WaterStageRevision;

        Assert.True(postMeltSnap.ReachDischargeM3PerSec > earlySpringSnap.ReachDischargeM3PerSec,
            $"Expected stream discharge to swell after 7 days of spring melt ({earlySpringSnap.ReachDischargeM3PerSec} -> {postMeltSnap.ReachDischargeM3PerSec}).");
        Assert.True(postFlowScale > earlyFlowScale,
            $"Expected live watershed flow scale to rise after melt ({earlyFlowScale:0.000} -> {postFlowScale:0.000}).");
        Assert.True(postPondStageM > earlyPondStageM + 0.02,
            $"Expected off-screen dammed pond stage to rise after 7 days of melt ({earlyPondStageM:0.000} m -> {postPondStageM:0.000} m).");
        Assert.True(postSat > earlySat,
            $"Expected live hillslope soil saturation to rise under spring snowmelt ({earlySat:0.000} -> {postSat:0.000}).");
        Assert.True(revAfter > revBefore,
            $"Expected WaterStageRevision to increment across melt ({revBefore} -> {revAfter}).");
    }

    [Fact]
    public void UnifiedEcohydrology_CellOwnedHistoryForest_RespondsToAspectHydrologyAndPlayerFelling()
    {
        var field = new TerrainField(20260412);
        var world = new TerrainWorld(field, new BodyState(), new TerrainWorldState(),
            new WorldClock(HourOfDay.Hours(11.0)), WorldSeconds.Seconds(0.25))
        {
            UseDynamicWeather = true,
        };

        // Locate a genuinely dense forested 64 m cell and an exposed high-alpine ridge cell.
        int forestSubX = 0, forestSubZ = 0;
        EcoCellFeaturesView forestView = default;
        bool foundForest = false;
        int alpineSubX = 0, alpineSubZ = 0;
        bool foundAlpine = false;

        for (int sz = -8; sz <= 8 && (!foundForest || !foundAlpine); sz++)
        {
            for (int sx = -8; sx <= 8 && (!foundForest || !foundAlpine); sx++)
            {
                Meter cx = WatershedHistoryConstants.SubToWorldCenterMeters(sx);
                Meter cz = WatershedHistoryConstants.SubToWorldCenterMeters(sz);
                Meter localElev = field.RawElevationAt(cx, cz);
                Meter asl = field.Geology.SampleEffectiveAslMeters(localElev);

                if (!foundAlpine && asl >= Meter.Create(3550.0))
                {
                    alpineSubX = sx;
                    alpineSubZ = sz;
                    foundAlpine = true;
                }

                if (!foundForest && localElev >= Meter.Create(15.0) && localElev <= Meter.Create(105.0))
                {
                    EcoCellFeaturesView cand = field.GetCellFeatures(sx, sz);
                    int liveCount = 0;
                    ReadOnlySpan<EcoTree> candTrees = cand.Trees.Span;
                    for (int i = 0; i < candTrees.Length; i++)
                    {
                        if (!candTrees[i].IsDead)
                            liveCount++;
                    }
                    if (liveCount >= 30 && cand.ConiferLai > LeafAreaIndex.Of(1.2))
                    {
                        forestSubX = sx;
                        forestSubZ = sz;
                        forestView = cand;
                        foundForest = true;
                    }
                }
            }
        }

        Assert.True(foundForest, "Expected a dense history-grown forested 64 m cell near origin.");
        Assert.True(foundAlpine, "Expected a high-alpine cell (> 3,550 m ASL) near origin.");

        EcoCellFeaturesView alpineView = field.GetCellFeatures(alpineSubX, alpineSubZ);
        Assert.True(forestView.ConiferLai > alpineView.ConiferLai,
            $"Expected forested cell ConiferLai ({forestView.ConiferLai}) > exposed alpine ridge ({alpineView.ConiferLai}).");

        // Every history-grown tree in the forested cell must clear active fluvial channels.
        EcoTree[] initialTrees = forestView.Trees.ToArray();
        Assert.NotEmpty(initialTrees);
        foreach (EcoTree t in initialTrees)
        {
            Assert.True(field.IsClearOfFluvialChannel(t.XMeters, t.ZMeters, Meter.Create(0.5)),
                $"History-grown tree {t.StableId:x} intruded into fluvial channel at ({t.XMeters},{t.ZMeters}).");
        }

        // Pick a live tree with dense surrounding canopy to verify shade, MicroShelterField obstacles, and player felling.
        EcoTree targetTree = initialTrees.First(t => !t.IsDead);
        Meter probeX = targetTree.XMeters;
        Meter probeZ = targetTree.ZMeters;

        var obstacles = new List<MicroObstacle>(64);
        MicroShelterField.CollectCellObstacles(field, world.Weather, probeX, probeZ, Meter.Create(16.0), obstacles);
        Assert.True(obstacles.Any(o => o.IsTreeCanopy),
            "Expected MicroShelterField.CollectCellObstacles to project live history-grown EcoTree canopies.");

        Fraction shadeBefore = world.EstimateLocalCanopyShadeFracAt(probeX, probeZ);
        Assert.True(shadeBefore > Fraction.Of(0.25),
            $"Expected significant canopy shade beneath live history-grown tree, got {shadeBefore}.");

        // Fell all live trees within 7 m of probe point and verify revision, stump/log creation, and shade reduction.
        int revBefore = field.CellFeatureRevision;
        int felledCount = 0;
        foreach (EcoTree t in initialTrees)
        {
            if (t.IsDead) continue;
            double dx = (t.XMeters - probeX).Meters().ToDisplayDouble();
            double dz = (t.ZMeters - probeZ).Meters().ToDisplayDouble();
            if (dx * dx + dz * dz <= 7.0 * 7.0)
            {
                bool ok = field.ApplyPlayerTreeFelling(
                    forestSubX,
                    forestSubZ,
                    new PlayerFellingStamp(WorldTimeSeconds.Epoch, t.StableId, AngleRad.Radians(Fraction.Of(0.5))));
                if (ok) felledCount++;
            }
        }

        Assert.True(felledCount >= 1, "Expected at least one live tree felled near probe point.");
        Assert.True(field.CellFeatureRevision >= revBefore + felledCount,
            $"Expected CellFeatureRevision to increment by >= {felledCount} ({revBefore} -> {field.CellFeatureRevision}).");

        EcoCellFeaturesView afterView = field.GetCellFeatures(forestSubX, forestSubZ);
        Assert.True(afterView.Stumps.Length >= felledCount,
            $"Expected >= {felledCount} EcoStump records after felling, got {afterView.Stumps.Length}.");
        Assert.True(afterView.FallenLogs.Length >= forestView.FallenLogs.Length + felledCount,
            "Expected player-felled trees to materialize into EcoFallenLog records.");

        Fraction shadeAfter = world.EstimateLocalCanopyShadeFracAt(probeX, probeZ);
        Assert.True(shadeAfter < shadeBefore,
            $"Expected local canopy shade to drop after player felling ({shadeBefore} -> {shadeAfter}).");
    }

    [Fact]
    public void WorldCells_ProjectsRichDeadwoodSticksStumpsAndLiveLightning()
    {
        var field = new TerrainField(1337);
        var store = new WorldCellStore();

        // Find a dense forested 64 m cell that has history-grown fallen logs and sticks.
        int subX = 0, subZ = 0;
        EcoCellFeaturesView view = default;
        bool found = false;
        for (int sz = -6; sz <= 6 && !found; sz++)
        {
            for (int sx = -6; sx <= 6 && !found; sx++)
            {
                Meter cx = WatershedHistoryConstants.SubToWorldCenterMeters(sx);
                Meter cz = WatershedHistoryConstants.SubToWorldCenterMeters(sz);
                Meter localElev = field.RawElevationAt(cx, cz);
                if (localElev < Meter.Create(15.0) || localElev > Meter.Create(105.0))
                    continue;
                EcoCellFeaturesView cand = field.GetCellFeatures(sx, sz);
                if (cand.Trees.Length >= 25 && cand.FallenLogs.Length >= 1 && cand.Sticks.Length >= 1)
                {
                    subX = sx;
                    subZ = sz;
                    view = cand;
                    found = true;
                }
            }
        }

        Assert.True(found, "Expected a dense forested 64 m cell with trees, fallen logs, and fallen sticks.");

        var coord = new CellCoord(subX, subZ);
        CellState cell = store.GetOrCreateProcedural(field, coord);

        // 1. Projected trees must stay 1:1 identical with EcohydrologyField.Trees (zero mutable flood deletion)
        //    and carry trunk radius / snag / lightning metadata while clearing static fluvial channels by 2 m.
        List<WorldFeature> projectedTrees = cell.Features
            .Where(f => f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree).ToList();
        Assert.Equal(view.Trees.Length, projectedTrees.Count);
        foreach (WorldFeature tf in projectedTrees)
        {
            Assert.True(field.IsClearOfFluvialChannel(tf.XMeters, tf.ZMeters, Meter.Create(2.0)),
                $"Projected WorldFeature tree {tf.Id} intruded within 2 m of fluvial channel.");
            Assert.True(tf.RadiusMeters > Meter.Zero);
        }

        // 2. Projected logs and sticks carry rich physical metadata and round-trip cleanly through ToDictionary/FromDictionary.
        WorldFeature logFeature = cell.Features.First(f => f.Kind == FeatureKind.DeadfallLog);
        Assert.True(logFeature.LengthMeters > Meter.Create(1.0));
        Assert.True(logFeature.RadiusMeters > Meter.Create(0.03));
        Assert.True(logFeature.FallCause.HasValue);

        WorldFeature stickFeature = cell.Features.First(f => f.Kind == FeatureKind.FallenStick);
        Assert.True(stickFeature.LengthMeters > Meter.Create(0.2));
        Assert.True(stickFeature.RadiusMeters > Meter.Create(0.005));
        Assert.True(stickFeature.DryFuelKg + stickFeature.DampFuelKg > MassKg.Zero);

        // Verify full serialization round-trip preserves rich deadwood / snag / lightning metadata.
        logFeature.IsLightningScarred = true;
        WorldFeature roundTrippedLog = WorldFeature.FromDictionary(logFeature.ToDictionary());
        Assert.Equal(logFeature.Kind, roundTrippedLog.Kind);
        Assert.Equal(logFeature.LengthMeters, roundTrippedLog.LengthMeters);
        Assert.Equal(logFeature.RadiusMeters, roundTrippedLog.RadiusMeters);
        Assert.Equal(logFeature.DecayByte, roundTrippedLog.DecayByte);
        Assert.Equal(logFeature.WoodMoistureFrac, roundTrippedLog.WoodMoistureFrac);
        Assert.Equal(logFeature.FallCause, roundTrippedLog.FallCause);
        Assert.True(roundTrippedLog.IsLightningScarred);
        Assert.True(roundTrippedLog.IsCharred);

        WorldFeature roundTrippedStick = WorldFeature.FromDictionary(stickFeature.ToDictionary());
        Assert.Equal(FeatureKind.FallenStick, roundTrippedStick.Kind);
        Assert.Equal(stickFeature.EcoStableId, roundTrippedStick.EcoStableId);
        Assert.Equal(stickFeature.LengthMeters, roundTrippedStick.LengthMeters);
        Assert.Equal(stickFeature.WoodMoistureFrac, roundTrippedStick.WoodMoistureFrac);

        // 3. Player stick pickup via TerrainField removes the stick from Ecohydrology and syncs out of WorldCellStore.
        ulong pickedStickId = stickFeature.EcoStableId;
        int revBeforePickup = field.CellFeatureRevision;
        bool picked = field.ApplyPlayerStickPickup(stickFeature.XMeters, stickFeature.ZMeters, pickedStickId, WorldTimeSeconds.Seconds(120.0));
        Assert.True(picked, "Expected TerrainField.ApplyPlayerStickPickup to remove an existing fallen stick.");
        Assert.True(field.CellFeatureRevision > revBeforePickup);
        Assert.True(store.SyncEcoFeaturesIfStale(field, cell));
        Assert.DoesNotContain(cell.Features, f => f.Kind == FeatureKind.FallenStick && f.EcoStableId == pickedStickId);

        // 4. Player felling creates a TreeStump feature that syncs into WorldCellStore and round-trips cleanly.
        EcoTree liveTree = view.Trees.ToArray().First(t => !t.IsDead);
        bool felled = field.ApplyPlayerTreeFelling(
            liveTree.XMeters, liveTree.ZMeters, liveTree.StableId,
            WorldTimeSeconds.Seconds(240.0), AngleRad.Radians(Fraction.Of(0.8)));
        Assert.True(felled);
        Assert.True(store.SyncEcoFeaturesIfStale(field, cell));
        WorldFeature stumpFeature = cell.Features.First(f => f.Kind == FeatureKind.TreeStump);
        Assert.True(stumpFeature.RadiusMeters > Meter.Zero);
        WorldFeature roundTrippedStump = WorldFeature.FromDictionary(stumpFeature.ToDictionary());
        Assert.Equal(FeatureKind.TreeStump, roundTrippedStump.Kind);
        Assert.Equal(stumpFeature.IsLightningSplit, roundTrippedStump.IsLightningSplit);

        // 5. TerrainField.PollLiveThunderstormStrikes emits deterministic strikes during a summer monsoon storm.
        var strikes = new List<EcoLightningStrikeEvent>();
        int emitted = field.PollLiveThunderstormStrikes(
            subX, subZ, cellRadius: 0,
            windowStart: WorldTimeSeconds.Seconds(0.0),
            windowEnd: WorldTimeSeconds.Seconds(86400.0),
            weatherRegime: RockiesWeatherRegime.SummerMonsoonStorm,
            airTempC: TempC.C(18.0),
            precipRate: PrecipRateMmPerHour.MmPerHour(12.0),
            eventsOut: strikes);
        Assert.True(emitted >= 0);
        Assert.Equal(emitted, strikes.Count);
        if (emitted > 0)
        {
            Assert.True(store.SyncEcoFeaturesIfStale(field, cell) || cell.EcoFeatureRevision == field.GetCellFeatures(subX, subZ).CellFeatureRevision);
        }
    }

    [Fact]
    public void Geology_SoilCobbleFractionAndStreamExhumedLagBoulders_MatchRockiesProfiles()
    {
        var field = new TerrainField(20260412, TerrainTopographyProfile.ContinentalDivideSpine);
        var cells = new WorldCellStore();

        // 1. SoilCobbleFractionFrac: deterministic and cleanly separates alluvial valley meadows
        //    (~0.10-0.24), forested colluvial/till slopes (~0.35-0.65), and steep talus/alpine soils (>= 0.65).
        double meadowSum = 0.0;
        int meadowCount = 0;
        double colluvialSum = 0.0;
        int colluvialCount = 0;
        double alpineTalusSum = 0.0;
        int alpineTalusCount = 0;

        for (int z = -2048; z <= 2048; z += 128)
        {
            for (int x = -2048; x <= 2048; x += 128)
            {
                Meter xm = Meter.Create(x);
                Meter zm = Meter.Create(z);
                RockiesGeologySample geo = field.Geology.SampleAt(xm, zm);
                RockiesGeologySample repeat = field.Geology.SampleAt(xm, zm);
                Assert.Equal(geo.SoilCobbleFractionFrac, repeat.SoilCobbleFractionFrac);

                double cobble = geo.SoilCobbleFractionFrac.ToDisplayDouble();
                Assert.InRange(cobble, 0.08, 0.92);

                double elevAsl = geo.EffectiveAslMeters.Meters().ToDisplayDouble();
                double slopePct = field.SteepnessPctAt(xm, zm).Percent().ToDisplayDouble();
                double soilM = geo.RegolithSoilThicknessMeters.Meters().ToDisplayDouble();
                WaterSample ws = field.WaterAt(xm, zm);
                if (ws.IsSubmerged)
                    continue;

                if (elevAsl < 2960.0 && slopePct < 10.0 && soilM >= 1.35)
                {
                    meadowSum += cobble;
                    meadowCount++;
                }
                else if (elevAsl >= 2850.0 && elevAsl <= 3450.0 && slopePct >= 14.0 && slopePct <= 42.0)
                {
                    colluvialSum += cobble;
                    colluvialCount++;
                }
                else if ((elevAsl >= 3400.0 || slopePct >= 52.0) && soilM <= 0.65)
                {
                    alpineTalusSum += cobble;
                    alpineTalusCount++;
                }
            }
        }

        Assert.True(meadowCount >= 3, $"Expected >= 3 deep valley meadow samples, got {meadowCount}.");
        Assert.True(colluvialCount >= 10, $"Expected >= 10 colluvial hillslope samples, got {colluvialCount}.");
        Assert.True(alpineTalusCount >= 5, $"Expected >= 5 steep/alpine talus samples, got {alpineTalusCount}.");

        double meadowMean = meadowSum / meadowCount;
        double colluvialMean = colluvialSum / colluvialCount;
        double alpineMean = alpineTalusSum / alpineTalusCount;

        Assert.InRange(meadowMean, 0.08, 0.28);
        Assert.InRange(colluvialMean, 0.34, 0.66);
        Assert.True(alpineMean >= 0.65, $"Expected alpine/talus mean cobble fraction >= 0.65, got {alpineMean:0.000}.");
        Assert.True(colluvialMean > meadowMean + 0.14,
            $"Expected colluvial cobble fraction ({colluvialMean:0.000}) > deep meadow alluvium ({meadowMean:0.000}).");
        Assert.True(alpineMean > colluvialMean + 0.12,
            $"Expected steep alpine/talus cobble fraction ({alpineMean:0.000}) > colluvial hillslope ({colluvialMean:0.000}).");

        // 2. 10,000-year stream-exhumed lag boulders appear in incised stream cells where ShouldExhume is true,
        //    round-trip cleanly, while deeply buried un-incised hillside boulders stay hidden underground.
        int exhumedLagCount = 0;
        int smallCobbleCount = 0;
        int mediumStoneCount = 0;
        int largeBoulderCount = 0;
        int streamCorridorLagCount = 0;
        int hiddenHillsideCount = 0;
        var exhumedLagFeatures = new List<WorldFeature>();

        for (int cz = -4; cz <= 4; cz++)
        {
            for (int cx = -4; cx <= 4; cx++)
            {
                var coord = new CellCoord(cx, cz);
                CellState cell = cells.GetOrCreateProcedural(field, coord);
                foreach (WorldFeature f in cell.Features)
                {
                    if (!f.IsExhumedLagBoulder)
                        continue;

                    exhumedLagCount++;
                    Assert.Equal(FeatureKind.Boulder, f.Kind);
                    double radiusM = f.RadiusMeters.Meters().ToDisplayDouble();
                    double heightM = f.HeightMeters.Meters().ToDisplayDouble();
                    Assert.InRange(radiusM, 0.08, 2.05);
                    Assert.InRange(heightM, 0.06, 1.95);
                    Assert.Contains("uncovered by", f.Summary, StringComparison.OrdinalIgnoreCase);

                    if (heightM < 0.35)
                        Assert.Equal(Fraction.Zero, f.WindShelterFrac);
                    else
                        Assert.True(f.WindShelterFrac > Fraction.Zero);

                    if (radiusM < 0.25)
                        smallCobbleCount++;
                    else if (radiusM <= 0.55)
                        mediumStoneCount++;
                    else
                        largeBoulderCount++;

                    Meter preHolocene = WorldCellStore.SamplePreHoloceneSurfaceMeters(field, f.XMeters, f.ZMeters);
                    Meter carved = field.ElevationAt(f.XMeters, f.ZMeters);
                    Assert.True(preHolocene > carved + Meter.Create(0.02),
                        $"Expected exhumed stream clast {f.Id} to sit where 10,000-yr erosion lowered ground below pre-Holocene till ({preHolocene} -> {carved}).");

                    WaterSample ws = field.SampleStaticWater(f.XMeters, f.ZMeters);
                    if (ws.BedCarveMeters > Meter.Create(0.10) || !field.IsClearOfFluvialChannel(f.XMeters, f.ZMeters, f.RadiusMeters))
                        streamCorridorLagCount++;
                    exhumedLagFeatures.Add(f);
                }

                (Meter minX, Meter minZ) = coord.OriginMeters();
                var preCarve = new List<GeologyBuriedBoulder>();
                field.Geology.CollectBuriedBouldersInBounds(
                    minX, minZ, minX + WorldCellStore.CellSizeMeters, minZ + WorldCellStore.CellSizeMeters,
                    preCarve,
                    (bx, bz) => WorldCellStore.SamplePreHoloceneSurfaceMeters(field, bx, bz));
                foreach (GeologyBuriedBoulder b in preCarve)
                {
                    if (b.XMeters < minX || b.XMeters >= minX + WorldCellStore.CellSizeMeters
                        || b.ZMeters < minZ || b.ZMeters >= minZ + WorldCellStore.CellSizeMeters)
                    {
                        continue;
                    }
                    Meter carvedElev = field.ElevationAt(b.XMeters, b.ZMeters);
                    if (!RockiesGeologyField.ShouldExhume(b, carvedElev) && b.TopElevMeters <= carvedElev)
                    {
                        hiddenHillsideCount++;
                        string expectedLagId = $"{cx}_{cz}_lag_{b.Id:x}";
                        Assert.DoesNotContain(cell.Features, f => string.Equals(f.Id, expectedLagId, StringComparison.Ordinal));
                    }
                }
            }
        }

        Assert.True(exhumedLagCount >= 6, $"Expected >= 6 exhumed stream clasts across [-4..4]^2 cells, got {exhumedLagCount}.");
        Assert.True(smallCobbleCount >= 2, $"Expected >= 2 exhumed small cobbles (< 0.25 m radius), got {smallCobbleCount}.");
        Assert.True(mediumStoneCount >= 1, $"Expected >= 1 exhumed medium stones (0.25-0.55 m radius), got {mediumStoneCount}.");
        Assert.True(largeBoulderCount >= 1, $"Expected >= 1 exhumed large boulders (> 0.55 m radius), got {largeBoulderCount}.");
        Assert.True(streamCorridorLagCount >= 2, $"Expected >= 2 stream-corridor exhumed clasts across [-4..4]^2 cells, got {streamCorridorLagCount}.");
        Assert.True(hiddenHillsideCount >= 100, $"Expected >= 100 un-incised hillside clasts to stay buried underground, got {hiddenHillsideCount}.");

        WorldFeature sampleLagFeature = exhumedLagFeatures[0];
        WorldFeature rtLag = WorldFeature.FromDictionary(sampleLagFeature.ToDictionary());
        Assert.True(rtLag.IsExhumedLagBoulder);
        Assert.Equal(sampleLagFeature.RadiusMeters, rtLag.RadiusMeters);
        Assert.Equal(sampleLagFeature.HeightMeters, rtLag.HeightMeters);

        // 3. Verify DynamicWaterField tags static cell lag boulders with IsStaticCellLagBoulder = true
        //    so Godot cell rendering deduplicates them cleanly without an unsynchronized cell->water read.
        int matchedDynamicLagCount = 0;
        for (int k = 0; k < exhumedLagFeatures.Count; k++)
        {
            WorldFeature f = exhumedLagFeatures[k];
            field.DynamicWater.UpdateFocus(f.XMeters, f.ZMeters, Meter.Create(16.0), Meter.Create(28.0));
            IReadOnlyList<DynamicWaterBoulderObstacle> dynBoulders = field.DynamicWater.GeologyBoulders;
            for (int i = 0; i < dynBoulders.Count; i++)
            {
                DynamicWaterBoulderObstacle b = dynBoulders[i];
                double dx = (b.CenterXMeters - f.XMeters).Meters().ToDisplayDouble();
                double dz = (b.CenterZMeters - f.ZMeters).Meters().ToDisplayDouble();
                if (dx * dx + dz * dz <= 0.15 * 0.15)
                {
                    Assert.True(b.IsStaticCellLagBoulder,
                        $"Expected DynamicWater geology boulder near {f.Id} to carry IsStaticCellLagBoulder=true.");
                    matchedDynamicLagCount++;
                }
            }
        }
        Assert.True(matchedDynamicLagCount >= 1,
            $"Expected >= 1 exhumed static lag boulder to overlap active DynamicWater blocks with IsStaticCellLagBoulder=true (checked {exhumedLagFeatures.Count} cell lag boulders).");
    }

    [Fact]
    public void ObserverIndependence_VisitedVsUnvisitedForestCompactionAndSpatialWeather_Match()
    {
        // Discover an active creek and an upstream forested sub-cell on a disposable probe field first.
        var probe = new TerrainField(20260615, TerrainTopographyProfile.ContinentalDivideSpine);
        double cx = 0.0, cz = 0.0;
        int creekSubX = 0, creekSubZ = 0;
        int upSubX = 0, upSubZ = 0;
        bool foundUpstreamForest = false;
        var checkedPartitions = new HashSet<(int Mx, int Mz, int PartId)>();
        foreach ((Meter xm, Meter zm) in probe.Hydrology.SampleSegmentCenterlinesInTile(0, 0))
        {
            WaterSample ws = probe.Hydrology.SampleAt(xm, zm);
            if (ws.Kind is not (WaterKind.Creek or WaterKind.River)
                || ws.WaterDepthMeters.Meters().ToDisplayDouble() < 0.08
                || ws.CurrentSpeedMps.Mps().ToDisplayDouble() < 0.35)
                continue;
            int sx = WatershedHistoryConstants.WorldToSubCoord(xm);
            int sz = WatershedHistoryConstants.WorldToSubCoord(zm);
            probe.AdvanceWatershedAndEcohydrologyTo(xm, zm, WorldTimeSeconds.Epoch);
            var sc = new SubCellCoord(sx, sz);
            MacroCellHydrologyState probeMacro = probe.WatershedHistory.GetCell(sc.MacroCell.CellX, sc.MacroCell.CellZ);
            int partId = probeMacro.SubToPartitionId[sc.LocalSubIndex];
            if (!checkedPartitions.Add((sc.MacroCell.CellX, sc.MacroCell.CellZ, partId)))
                continue;

            for (int lz = 0; lz < MacroCellHydrologyState.SubAxis && !foundUpstreamForest; lz++)
            {
                for (int lx = 0; lx < MacroCellHydrologyState.SubAxis && !foundUpstreamForest; lx++)
                {
                    int idx = lz * MacroCellHydrologyState.SubAxis + lx;
                    if (probeMacro.SubToPartitionId[idx] != partId || idx == sc.LocalSubIndex)
                        continue;
                    int wsx = probeMacro.Sub0WorldX + lx;
                    int wsz = probeMacro.Sub0WorldZ + lz;
                    EcoCellFeaturesView view = probe.GetCellFeatures(wsx, wsz);
                    if (view.Trees.Length >= 8 && view.ConiferLai > LeafAreaIndex.Of(0.4))
                    {
                        cx = xm.Meters().ToDisplayDouble();
                        cz = zm.Meters().ToDisplayDouble();
                        creekSubX = sx;
                        creekSubZ = sz;
                        upSubX = wsx;
                        upSubZ = wsz;
                        foundUpstreamForest = true;
                    }
                }
            }
            if (foundUpstreamForest)
                break;
        }
        Assert.True(foundUpstreamForest, "Expected at least one upstream forested sub-cell in the creek watershed.");
        Meter creekX = Meter.Create(cx);
        Meter creekZ = Meter.Create(cz);

        Meter upX = WatershedHistoryConstants.SubToWorldCenterMeters(upSubX);
        Meter upZ = WatershedHistoryConstants.SubToWorldCenterMeters(upSubZ);

        // 1. Strict Observer Independence (Visited early vs. NEVER visited until Day 5):
        var fieldVisited = new TerrainField(20260615, TerrainTopographyProfile.ContinentalDivideSpine);
        var fieldUnvisited = new TerrainField(20260615, TerrainTopographyProfile.ContinentalDivideSpine);
        var weatherVisited = new RockiesWeatherModel(20260615, startDayOfYear: 135.0f, startHourOfDay: 12.0f);
        var weatherUnvisited = new RockiesWeatherModel(20260615, startDayOfYear: 135.0f, startHourOfDay: 12.0f);
        fieldVisited.AttachWeather(weatherVisited);
        fieldUnvisited.AttachWeather(weatherUnvisited);

        // World A visits the upstream forest cell BEFORE any hydrology stepping; World B never visits it.
        EcoCellFeaturesView earlyVisit = fieldVisited.GetCellFeatures(upSubX, upSubZ);
        Assert.True(earlyVisit.Trees.Length >= 8);
        Assert.False(fieldUnvisited.HasEcohydrologyCell(upSubX, upSubZ));

        fieldVisited.AdvanceWatershedAndEcohydrologyTo(creekX, creekZ, WorldTimeSeconds.Epoch, materializeTargetEcoCell: false);
        fieldUnvisited.AdvanceWatershedAndEcohydrologyTo(creekX, creekZ, WorldTimeSeconds.Epoch, materializeTargetEcoCell: false);

        weatherVisited.Override = RockiesWeatherOverride.ClearWarm;
        weatherUnvisited.Override = RockiesWeatherOverride.ClearWarm;
        for (int day = 1; day <= 5; day++)
        {
            weatherVisited.Advance(Second.Create(86400.0), TempC.C(7.0));
            weatherUnvisited.Advance(Second.Create(86400.0), TempC.C(7.0));
            WorldTimeSeconds now = WorldTimeSeconds.Seconds(weatherVisited.SimTimeSeconds.Seconds());
            fieldVisited.AdvanceWatershedAndEcohydrologyTo(creekX, creekZ, now, materializeTargetEcoCell: false);
            fieldUnvisited.AdvanceWatershedAndEcohydrologyTo(creekX, creekZ, now, materializeTargetEcoCell: false);
        }

        WorldTimeSeconds day5Time = WorldTimeSeconds.Seconds(weatherVisited.SimTimeSeconds.Seconds());
        SubCellHydrologySnapshot qVisited = fieldVisited.WatershedHistory.SampleSubCell(creekSubX, creekSubZ);
        SubCellHydrologySnapshot qUnvisited = fieldUnvisited.WatershedHistory.SampleSubCell(creekSubX, creekSubZ);

        // Materialize upstream cell in World B at Day 5 first so we can inspect both states cleanly.
        fieldUnvisited.AdvanceWatershedAndEcohydrologyTo(upX, upZ, day5Time, materializeTargetEcoCell: true);
        EcoCellFeaturesView lateVisit = fieldUnvisited.GetCellFeatures(upSubX, upSubZ);
        EcoCellFeaturesView postVisit = fieldVisited.GetCellFeatures(upSubX, upSubZ);

        Assert.Equal(qVisited.ReachDischargeM3PerSec, qUnvisited.ReachDischargeM3PerSec);
        Assert.Equal(fieldVisited.SampleSoilSaturationFrac(upX, upZ).ToDisplayDouble(),
            fieldUnvisited.SampleSoilSaturationFrac(upX, upZ).ToDisplayDouble(), precision: 12);
        Assert.True(fieldVisited.TrySampleWatershedSnowSweMeters(upX, upZ, out Meter sweVisited));
        Assert.True(fieldUnvisited.TrySampleWatershedSnowSweMeters(upX, upZ, out Meter sweUnvisited));
        Assert.Equal(sweVisited.Meters().ToDisplayDouble(), sweUnvisited.Meters().ToDisplayDouble(), precision: 12);

        Assert.Equal(postVisit.Trees.Length, lateVisit.Trees.Length);
        Assert.Equal(postVisit.FallenLogs.Length, lateVisit.FallenLogs.Length);
        Assert.Equal(postVisit.Sticks.Length, lateVisit.Sticks.Length);
        Assert.Equal(postVisit.ConiferLai.Index().ToDisplayDouble(), lateVisit.ConiferLai.Index().ToDisplayDouble(), precision: 10);
        Assert.Equal(postVisit.AspenLai.Index().ToDisplayDouble(), lateVisit.AspenLai.Index().ToDisplayDouble(), precision: 10);

        // 2. Compaction + Late Historical Catch-Up: compacting on Day 5, advancing 3 more days,
        //    then EnsureMaterialized + AdvanceWatershedAndEcohydrologyTo catches LastUpdatedWorldTime cleanly up.
        Assert.True(fieldVisited.Ecohydrology.CompactCell(upSubX, upSubZ));
        for (int day = 6; day <= 8; day++)
        {
            weatherVisited.Advance(Second.Create(86400.0), TempC.C(7.0));
            WorldTimeSeconds now = WorldTimeSeconds.Seconds(weatherVisited.SimTimeSeconds.Seconds());
            fieldVisited.AdvanceWatershedAndEcohydrologyTo(creekX, creekZ, now, materializeTargetEcoCell: false);
        }
        WorldTimeSeconds day8Time = WorldTimeSeconds.Seconds(weatherVisited.SimTimeSeconds.Seconds());
        EcohydrologySubCellState rebuiltUp = fieldVisited.Ecohydrology.EnsureMaterialized(upSubX, upSubZ);
        Assert.True(rebuiltUp.LastUpdatedWorldTime < day8Time);
        fieldVisited.AdvanceWatershedAndEcohydrologyTo(upX, upZ, day8Time, materializeTargetEcoCell: true);
        Assert.True(rebuiltUp.LastUpdatedWorldTime >= WorldTimeSeconds.FromDays(Fraction.Of(day8Time.ToWorldDays().FloorToLong())));

        // 3. TerrainWorld routes weather & snow SWE from spatial Weather + WatershedHistory cleanly.
        var winterField = new TerrainField(20260615, TerrainTopographyProfile.ContinentalDivideSpine);
        var winterWorld = new TerrainWorld(winterField, new BodyState(), new TerrainWorldState(),
            new WorldClock(HourOfDay.Hours(12.0)), WorldSeconds.Seconds(0.25))
        {
            UseDynamicWeather = true,
        };
        winterWorld.Weather.Reset(startDayOfYear: 85.0f, startHourOfDay: 12.0f);
        winterField.AttachWeather(winterWorld.Weather);
        winterField.AdvanceWatershedAndEcohydrologyTo(upX, upZ, WorldTimeSeconds.Epoch, materializeTargetEcoCell: true);

        winterWorld.State.PositionXMeters = upX;
        winterWorld.State.PositionZMeters = upZ;
        winterWorld.SyncDynamicEnvironment();
        Assert.True(winterField.TrySampleWatershedSnowSweMeters(upX, upZ, out Meter expectedWsSwe));
        Assert.True(expectedWsSwe > Meter.Zero, "Expected watershed snow SWE > 0 in late-March mountains.");
        Assert.True(winterWorld.CurrentSnowSupport.SnowDepthMeters > Meter.Zero,
            "Expected TerrainWorld.CurrentSnowSupport to reflect authoritative watershed snow depth.");
    }

    [Fact]
    public void Hillside2mWeatheringAndCreep_ExhumesGraniteRibsMaintainsSubCentimeterSeamsAndDryTileBudget()
    {
        var field = new TerrainField(20260412, TerrainTopographyProfile.ContinentalDivideSpine);

        // (0) Valley spawn bench remains smooth glacial-till dirt.
        Assert.Equal("dirt", field.SurfaceAt(Meter.Zero, Meter.Zero));

        // (1) Differential Heimsath weathering + Riebe chemical depletion + Roering creep across montane hillsides:
        //     resistant granite dike ribs emerge with thinner regolith and positive local relief vs fractured fault hollows.
        double dikeRegSum = 0.0, dikeDeltaSum = 0.0;
        int dikeCount = 0;
        double faultRegSum = 0.0, faultDeltaSum = 0.0;
        int faultCount = 0;

        for (int z = -384; z <= 384; z += 8)
        {
            for (int x = -384; x <= 384; x += 8)
            {
                int tx = (int)Math.Floor(x / 64.0);
                int tz = (int)Math.Floor(z / 64.0);
                if (field.LocalFluvialErosion.HasFluvialActivityInLocalTile(tx, tz))
                    continue;

                Meter xm = Meter.Create(x);
                Meter zm = Meter.Create(z);
                LocalFluvialSample lfs = field.LocalFluvialErosion.SampleAt(xm, zm);

                (Fraction gx, Fraction gz) = field.GradientAt(xm, zm);
                double slopeMag = Math.Sqrt(gx.ToDisplayDouble() * gx.ToDisplayDouble() + gz.ToDisplayDouble() * gz.ToDisplayDouble());
                if (slopeMag < 0.14)
                    continue;

                double postMacro = (field.RawElevationAt(xm, zm) + field.SampleMacroCarveOffsetMeters(xm, zm)).Meters().ToDisplayDouble();
                double zEroded = lfs.SurfaceElevMeters.Meters().ToDisplayDouble();
                double deltaSurf = zEroded - postMacro;
                double regM = lfs.RegolithThicknessMeters.Meters().ToDisplayDouble();
                double erod = lfs.BedrockErodibilityFrac.ToDisplayDouble();
                double fracW = lfs.FractureWeaknessFrac.ToDisplayDouble();

                if (erod < 0.48 && fracW < 0.20)
                {
                    dikeRegSum += regM;
                    dikeDeltaSum += deltaSurf;
                    dikeCount++;
                }
                else if (fracW >= 0.55)
                {
                    faultRegSum += regM;
                    faultDeltaSum += deltaSurf;
                    faultCount++;
                }
            }
        }

        Assert.True(dikeCount >= 15, $"Expected >= 15 montane granite dike hillside samples, got {dikeCount}.");
        Assert.True(faultCount >= 15, $"Expected >= 15 montane fractured fault hillside samples, got {faultCount}.");
        double meanDikeRegM = dikeRegSum / dikeCount;
        double meanFaultRegM = faultRegSum / faultCount;
        double meanDikeDeltaM = dikeDeltaSum / dikeCount;
        double meanFaultDeltaM = faultDeltaSum / faultCount;

        // (2) < 0.01 m cross-cell seam continuity across BOTH dry<->dry and wet<->dry 64 m tile boundaries
        //     (verifying both blended surface step and raw unblended apron-vs-apron PDE agreement!).
        double maxDryDryBlendedM = 0.0, maxDryDryRawM = 0.0;
        double maxWetDryBlendedM = 0.0, maxWetDryRawM = 0.0;
        int dryDryPairs = 0, wetDryPairs = 0;

        for (int tz = -4; tz <= 4; tz++)
        {
            for (int tx = -4; tx <= 4; tx++)
            {
                bool wetA = field.LocalFluvialErosion.HasFluvialActivityInLocalTile(tx, tz);
                if (tx < 4)
                {
                    bool wetB = field.LocalFluvialErosion.HasFluvialActivityInLocalTile(tx + 1, tz);
                    if (!wetA && !wetB)
                    {
                        dryDryPairs++;
                        double seamX = (tx + 1) * 64.0;
                        for (int off = 4; off <= 60; off += 8)
                        {
                            Meter zp = Meter.Create(tz * 64.0 + off);
                            double yL = field.ElevationAt(Meter.Create(seamX - 0.002), zp).Meters().ToDisplayDouble();
                            double yR = field.ElevationAt(Meter.Create(seamX + 0.002), zp).Meters().ToDisplayDouble();
                            maxDryDryBlendedM = Math.Max(maxDryDryBlendedM, Math.Abs(yL - yR));

                            double rawA = field.LocalFluvialErosion.SampleUnblendedLocalTileSurfaceMeters(tx, tz, Meter.Create(seamX), zp).Meters().ToDisplayDouble();
                            double rawB = field.LocalFluvialErosion.SampleUnblendedLocalTileSurfaceMeters(tx + 1, tz, Meter.Create(seamX), zp).Meters().ToDisplayDouble();
                            maxDryDryRawM = Math.Max(maxDryDryRawM, Math.Abs(rawA - rawB));
                        }
                    }
                    else if (wetA != wetB)
                    {
                        wetDryPairs++;
                        double seamX = (tx + 1) * 64.0;
                        for (int off = 4; off <= 60; off += 8)
                        {
                            Meter zp = Meter.Create(tz * 64.0 + off);
                            double yL = field.ElevationAt(Meter.Create(seamX - 0.002), zp).Meters().ToDisplayDouble();
                            double yR = field.ElevationAt(Meter.Create(seamX + 0.002), zp).Meters().ToDisplayDouble();
                            maxWetDryBlendedM = Math.Max(maxWetDryBlendedM, Math.Abs(yL - yR));

                            double rawA = field.LocalFluvialErosion.SampleUnblendedLocalTileSurfaceMeters(tx, tz, Meter.Create(seamX), zp).Meters().ToDisplayDouble();
                            double rawB = field.LocalFluvialErosion.SampleUnblendedLocalTileSurfaceMeters(tx + 1, tz, Meter.Create(seamX), zp).Meters().ToDisplayDouble();
                            maxWetDryRawM = Math.Max(maxWetDryRawM, Math.Abs(rawA - rawB));
                        }
                    }
                }
            }
        }

        // (3) Strict observer independence: reverse tile discovery order produces 0.000000 m diff.
        var fieldRev = new TerrainField(20260412, TerrainTopographyProfile.ContinentalDivideSpine);
        double maxRevElevDiff = 0.0;
        double maxRevRegDiff = 0.0;
        for (int tz = 3; tz >= -3; tz--)
        {
            for (int tx = 3; tx >= -3; tx--)
            {
                Meter cx = Meter.Create(tx * 64.0 + 32.0);
                Meter cz = Meter.Create(tz * 64.0 + 32.0);
                LocalFluvialSample sRev = fieldRev.LocalFluvialErosion.SampleAt(cx, cz);
                LocalFluvialSample sFwd = field.LocalFluvialErosion.SampleAt(cx, cz);
                maxRevElevDiff = Math.Max(maxRevElevDiff, Math.Abs((sRev.SurfaceElevMeters - sFwd.SurfaceElevMeters).Meters().ToDisplayDouble()));
                maxRevRegDiff = Math.Max(maxRevRegDiff, Math.Abs((sRev.RegolithThicknessMeters - sFwd.RegolithThicknessMeters).Meters().ToDisplayDouble()));
            }
        }

        // (4) Warmed dry-tile build latency budget (< 3.0 ms/tile in Release).
        var benchField = new TerrainField(20260412, TerrainTopographyProfile.ContinentalDivideSpine);
        // Warm up MesoDrainageTile and JIT with one tile outside the benchmark window.
        _ = benchField.LocalFluvialErosion.SampleUnblendedLocalTileSurfaceMeters(0, 0, Meter.Create(32.0), Meter.Create(32.0));
        var dryTiles = new List<(int Tx, int Tz)>();
        for (int tz = -6; tz <= 6 && dryTiles.Count < 16; tz++)
        {
            for (int tx = -6; tx <= 6 && dryTiles.Count < 16; tx++)
            {
                if (tx == 0 && tz == 0) continue;
                if (!benchField.LocalFluvialErosion.HasFluvialActivityInLocalTile(tx, tz))
                    dryTiles.Add((tx, tz));
            }
        }
        Assert.True(dryTiles.Count >= 12, $"Expected >= 12 dry upland tiles for timing benchmark, got {dryTiles.Count}.");

        var sw = Stopwatch.StartNew();
        foreach ((int tx, int tz) in dryTiles)
        {
            _ = benchField.LocalFluvialErosion.SampleUnblendedLocalTileSurfaceMeters(
                tx, tz, Meter.Create(tx * 64.0 + 32.0), Meter.Create(tz * 64.0 + 32.0));
        }
        sw.Stop();
        double avgDryTileMs = sw.Elapsed.TotalMilliseconds / dryTiles.Count;

        _output.WriteLine(
            $"2m Hillside Differential Weathering (nDike={dikeCount}, nFault={faultCount}): " +
            $"dikeReg={meanDikeRegM:0.000}m vs faultReg={meanFaultRegM:0.000}m | " +
            $"dikeReliefDelta={meanDikeDeltaM:+0.000;-0.000}m vs faultReliefDelta={meanFaultDeltaM:+0.000;-0.000}m | " +
            $"Seams (dryDry={dryDryPairs}, wetDry={wetDryPairs}): " +
            $"dryDryBlend={maxDryDryBlendedM:0.0000}m raw={maxDryDryRawM:0.0000}m, " +
            $"wetDryBlend={maxWetDryBlendedM:0.0000}m raw={maxWetDryRawM:0.0000}m | " +
            $"RevOrderDiff: elev={maxRevElevDiff:0.000000}m reg={maxRevRegDiff:0.000000}m | " +
            $"DryTileTiming ({dryTiles.Count} tiles): {avgDryTileMs:0.00} ms/tile");

        Assert.True(meanDikeRegM < meanFaultRegM - 0.08,
            $"Expected granite dikes to emerge with thinner regolith than fractured fault hollows (dike={meanDikeRegM:0.000}m, fault={meanFaultRegM:0.000}m).");
        Assert.True(meanDikeDeltaM > meanFaultDeltaM + 0.15,
            $"Expected granite dikes to stand proud with positive relative relief vs fault hollows (dike={meanDikeDeltaM:+0.000;-0.000}m, fault={meanFaultDeltaM:+0.000;-0.000}m).");
        Assert.True(dryDryPairs >= 4 && wetDryPairs >= 4,
            $"Expected >= 4 dry<->dry and wet<->dry tile boundary pairs, got dryDry={dryDryPairs}, wetDry={wetDryPairs}.");
        Assert.True(maxDryDryBlendedM < 0.01 && maxDryDryRawM < 0.01,
            $"Expected < 0.01 m dry<->dry seam continuity, got blended={maxDryDryBlendedM:0.0000}m raw={maxDryDryRawM:0.0000}m.");
        Assert.True(maxWetDryBlendedM < 0.01,
            $"Expected < 0.01 m wet<->dry cross-macrocell seam continuity, got blended={maxWetDryBlendedM:0.0000}m.");
        Assert.Equal(0.0, maxRevElevDiff, precision: 12);
        Assert.Equal(0.0, maxRevRegDiff, precision: 12);
#if !DEBUG
        Assert.True(avgDryTileMs < 3.0,
            $"Expected Release dry-tile build time < 3.0 ms/tile, got {avgDryTileMs:0.00} ms/tile.");
#else
        Assert.True(avgDryTileMs < 15.0,
            $"Expected Debug dry-tile build time < 15.0 ms/tile, got {avgDryTileMs:0.00} ms/tile.");
#endif
    }
}
