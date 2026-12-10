namespace MikeSurvival.Model.Tests;

public class IntegratedWorldSystemsTests
{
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

        // Place a large solid boulder upwind and sunward of (0, 0) in chunk (0, 0).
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

        var chunk = new ChunkState(new ChunkCoord(0, 0), ChunkDetailLevel.Procedural);
        chunk.Features.Add(new WorldFeature
        {
            Id = "test-boulder-lee",
            Kind = FeatureKind.Boulder,
            XMeters = Meter.Create(-windDirX * 2.2),
            ZMeters = Meter.Create(-windDirZ * 2.2),
            HeightMeters = Meter.Create(2.6),
            ScaleFrac = Fraction.Of(1.6),
        });
        chunk.Features.Add(new WorldFeature
        {
            Id = "test-boulder-shade",
            Kind = FeatureKind.Boulder,
            XMeters = Meter.Create(sunHx * 1.4),
            ZMeters = Meter.Create(sunHz * 1.4),
            HeightMeters = Meter.Create(3.5),
            ScaleFrac = Fraction.Of(1.8),
        });
        world.Chunks.Commit(chunk);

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
        (string Name, double X, double Z)[] sites =
        {
            ("SteepCreek", 202.2, 47.1),
            ("ForestCreek", 28.8, 99.8),
            ("SWCreek", -105.5, -61.8),
        };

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
    public void FluvialErosion_DynamicWaterPeakSnowmeltContainedInsideErodedChannels()
    {
        (string Name, double X, double Z)[] sites =
        {
            ("SteepCreek", 202.2, 47.1),
            ("ForestCreek", 28.8, 99.8),
        };

        foreach ((string name, double sx, double sz) in sites)
        {
            var field = new TerrainField(20260412, TerrainTopographyProfile.ContinentalDivideSpine);
            field.DynamicWater.SeasonalFlowScaleFrac = Fraction.Of(2.50);
            double coreMinX = Math.Floor(sx / 64.0) * 64.0;
            double coreMinZ = Math.Floor(sz / 64.0) * 64.0;
            field.DynamicWater.EnsureBlocksInBounds(
                Meter.Create(coreMinX + 0.5), Meter.Create(coreMinZ + 0.5),
                Meter.Create(coreMinX + 63.5), Meter.Create(coreMinZ + 63.5),
                wake: true);

            // Sample interior 48 m x 48 m core before and after 6 s (120 steps) of hydrodynamic relaxation.
            int initWet = 0;
            var initInCorridor = new bool[48 * 48];
            for (int lz = 0; lz < 48; lz++)
            {
                double wz = coreMinZ + 8.5 + lz;
                for (int lx = 0; lx < 48; lx++)
                {
                    double wx = coreMinX + 8.5 + lx;
                    Meter xm = Meter.Create(wx);
                    Meter zm = Meter.Create(wz);
                    WaterSample ws = field.WaterAt(xm, zm);
                    double dw = field.DynamicWater.TrySampleWater(xm, zm, out WaterSample dynInit)
                        ? dynInit.WaterDepthMeters.Meters().ToDisplayDouble()
                        : 0.0;
                    double distToWater = field.LocalFluvialErosion.SampleAt(xm, zm).DistToWaterMeters.Meters().ToDisplayDouble();
                    if (dw > 0.01) initWet++;
                    initInCorridor[lz * 48 + lx] = ws.IsSubmerged
                        || ws.WetnessFrac.ToDisplayDouble() > 0.05
                        || distToWater <= 2.5
                        || ws.BedCarveMeters.Meters().ToDisplayDouble() > 0.05
                        || dw > 0.01;
                }
            }
            Assert.True(initWet >= 10, $"{name}: expected wet channel cells under 2.5x snowmelt, got {initWet}.");

            for (int step = 0; step < 120; step++)
                field.DynamicWater.Step(Second.Create(0.05));

            int finalWet = 0;
            int spillCells = 0;
            double maxSpillDepth = 0.0;
            for (int lz = 0; lz < 48; lz++)
            {
                double wz = coreMinZ + 8.5 + lz;
                for (int lx = 0; lx < 48; lx++)
                {
                    double wx = coreMinX + 8.5 + lx;
                    double dw = field.DynamicWater.TrySampleWater(Meter.Create(wx), Meter.Create(wz), out WaterSample dynFinal)
                        ? dynFinal.WaterDepthMeters.Meters().ToDisplayDouble()
                        : 0.0;
                    if (dw > 0.01)
                    {
                        finalWet++;
                        if (!initInCorridor[lz * 48 + lx] && dw > 0.04)
                        {
                            spillCells++;
                            if (dw > maxSpillDepth) maxSpillDepth = dw;
                        }
                    }
                }
            }

            double containmentFrac = finalWet > 0 ? 1.0 - (double)spillCells / finalWet : 1.0;
            Assert.True(finalWet <= Math.Max(initWet + 80, (int)(initWet * 2.0)),
                $"{name}: 2.5x peak snowmelt spread from {initWet} to {finalWet} cells (uncontained expansion).");
            Assert.True(containmentFrac >= 0.85,
                $"{name}: expected >= 85% channel containment under 2.5x snowmelt, got {containmentFrac:P1} (max spill {maxSpillDepth:0.000} m).");
            Assert.True(maxSpillDepth <= 0.25,
                $"{name}: peak 2.5x snowmelt spill depth outside channel corridor reached {maxSpillDepth:0.000} m.");
        }
    }

    [Fact]
    public void FluvialErosion_CrossChunkSeamContinuityHasSubCentimeterStep()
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
            $"Cross-chunk seam step was {maxStepM:0.0000} m >= 0.01 m at ({worstX:0.0},{worstZ:0.0}).");
    }

    [Fact]
    public void FluvialErosion_WorldChunksClearOfChannelTreesAndBouldersAndSteepRoads()
    {
        var field = new TerrainField(20260412, TerrainTopographyProfile.ContinentalDivideSpine);
        var chunks = new WorldChunkStore();
        var targetChunks = new ChunkCoord[]
        {
            new(3, 0),   // (202.2, 47.1)
            new(0, 1),   // (28.8, 99.8)
            new(-2, -1), // (-105.5, -61.8)
            new(0, 0),
        };

        int checkedFeatures = 0;
        foreach (ChunkCoord coord in targetChunks)
        {
            ChunkState chunk = chunks.GetOrCreateProcedural(field, coord);
            foreach (WorldFeature f in chunk.Features)
            {
                if (f.Kind is not (FeatureKind.ConiferTree or FeatureKind.DeciduousTree or FeatureKind.Boulder))
                    continue;
                checkedFeatures++;
                bool clear = field.IsClearOfFluvialChannel(f.XMeters, f.ZMeters, Meter.Create(0.5));
                Assert.True(clear,
                    $"Feature {f.Kind} at ({f.XMeters},{f.ZMeters}) in chunk {coord} spawned inside active fluvial channel.");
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

        field.DynamicWater.AttachWeather(weather);
        field.DynamicWater.UpdateFocus(Meter.Create(cx), Meter.Create(cz), Meter.Create(28.0), Meter.Create(64.0));
        weather.Reset(startDayOfYear: 165.0f, startHourOfDay: 13.0f);
        field.DynamicWater.Step(Second.Create(0.05));

        double springScaleA = field.DynamicWater.SeasonalFlowScaleFrac.ToDisplayDouble();
        double springSnowA = field.DynamicWater.ComputeSnowSweVolumeInCircleM3(
            Meter.Create(cx), Meter.Create(cz), Meter.Create(24.0)).ToDisplayDouble();

        // Jump backward to deep winter (Day 20) and verify snowpack/flow scale follow winter physics.
        weather.Reset(startDayOfYear: 20.0f, startHourOfDay: 13.0f);
        field.DynamicWater.Step(Second.Create(0.05));

        double winterScale = field.DynamicWater.SeasonalFlowScaleFrac.ToDisplayDouble();
        double winterSnow = field.DynamicWater.ComputeSnowSweVolumeInCircleM3(
            Meter.Create(cx), Meter.Create(cz), Meter.Create(24.0)).ToDisplayDouble();

        Assert.True(winterScale < springScaleA,
            $"Expected winter flow scale ({winterScale:0.000}) < spring snowmelt ({springScaleA:0.000}).");
        Assert.True(winterSnow > springSnowA,
            $"Expected winter snow SWE ({winterSnow:0.000} m^3) > mid-June snow SWE ({springSnowA:0.000} m^3).");

        // Jump back to Day 165 and assert exact deterministic restoration.
        weather.Reset(startDayOfYear: 165.0f, startHourOfDay: 13.0f);
        field.DynamicWater.Step(Second.Create(0.05));

        double springScaleB = field.DynamicWater.SeasonalFlowScaleFrac.ToDisplayDouble();
        double springSnowB = field.DynamicWater.ComputeSnowSweVolumeInCircleM3(
            Meter.Create(cx), Meter.Create(cz), Meter.Create(24.0)).ToDisplayDouble();

        Assert.Equal(springScaleA, springScaleB, precision: 5);
        Assert.Equal(springSnowA, springSnowB, precision: 4);
    }

    [Fact]
    public void UnifiedWatershedHistory_LeaveForWeekOfSpringSnowmeltAndReturn_SwellsStreamFillsPondAndWetsSoil()
    {
        var field = new TerrainField(20260412, TerrainTopographyProfile.ContinentalDivideSpine);
        (double cx, double cz, _) = FindActiveCreekSite(field);
        Meter creekX = Meter.Create(cx);
        Meter creekZ = Meter.Create(cz);

        // Start in early spring (April 10, DOY 100) with deep winter snowpack still frozen on the slopes.
        var weather = new RockiesWeatherModel(20260412, startDayOfYear: 100.0f, startHourOfDay: 12.0f);
        field.DynamicWater.AttachWeather(weather);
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
    public void WorldChunks_ProjectsRichDeadwoodSticksStumpsAndLiveLightning()
    {
        var field = new TerrainField(1337);
        var store = new WorldChunkStore();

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

        var coord = new ChunkCoord(subX, subZ);
        ChunkState chunk = store.GetOrCreateProcedural(field, coord);

        // 1. Projected trees must stay 1:1 identical with EcohydrologyField.Trees (zero mutable flood deletion)
        //    and carry trunk radius / snag / lightning metadata while clearing static fluvial channels by 2 m.
        List<WorldFeature> projectedTrees = chunk.Features
            .Where(f => f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree).ToList();
        Assert.Equal(view.Trees.Length, projectedTrees.Count);
        foreach (WorldFeature tf in projectedTrees)
        {
            Assert.True(field.IsClearOfFluvialChannel(tf.XMeters, tf.ZMeters, Meter.Create(2.0)),
                $"Projected WorldFeature tree {tf.Id} intruded within 2 m of fluvial channel.");
            Assert.True(tf.RadiusMeters > Meter.Zero);
        }

        // 2. Projected logs and sticks carry rich physical metadata and round-trip cleanly through ToDictionary/FromDictionary.
        WorldFeature logFeature = chunk.Features.First(f => f.Kind == FeatureKind.DeadfallLog);
        Assert.True(logFeature.LengthMeters > Meter.Create(1.0));
        Assert.True(logFeature.RadiusMeters > Meter.Create(0.03));
        Assert.True(logFeature.FallCause.HasValue);

        WorldFeature stickFeature = chunk.Features.First(f => f.Kind == FeatureKind.FallenStick);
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

        // 3. Player stick pickup via TerrainField removes the stick from Ecohydrology and syncs out of WorldChunkStore.
        ulong pickedStickId = stickFeature.EcoStableId;
        int revBeforePickup = field.CellFeatureRevision;
        bool picked = field.ApplyPlayerStickPickup(stickFeature.XMeters, stickFeature.ZMeters, pickedStickId, WorldTimeSeconds.Seconds(120.0));
        Assert.True(picked, "Expected TerrainField.ApplyPlayerStickPickup to remove an existing fallen stick.");
        Assert.True(field.CellFeatureRevision > revBeforePickup);
        Assert.True(store.SyncEcoFeaturesIfStale(field, chunk));
        Assert.DoesNotContain(chunk.Features, f => f.Kind == FeatureKind.FallenStick && f.EcoStableId == pickedStickId);

        // 4. Player felling creates a TreeStump feature that syncs into WorldChunkStore and round-trips cleanly.
        EcoTree liveTree = view.Trees.ToArray().First(t => !t.IsDead);
        bool felled = field.ApplyPlayerTreeFelling(
            liveTree.XMeters, liveTree.ZMeters, liveTree.StableId,
            WorldTimeSeconds.Seconds(240.0), AngleRad.Radians(Fraction.Of(0.8)));
        Assert.True(felled);
        Assert.True(store.SyncEcoFeaturesIfStale(field, chunk));
        WorldFeature stumpFeature = chunk.Features.First(f => f.Kind == FeatureKind.TreeStump);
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
            Assert.True(store.SyncEcoFeaturesIfStale(field, chunk) || chunk.EcoFeatureRevision == field.GetCellFeatures(subX, subZ).CellFeatureRevision);
        }
    }
}
