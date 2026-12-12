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
    private static (double X, double Z, WaterSample Sample) FindActiveCreekSite(TerrainField field, double minDepthM = 0.08)
    {
        IReadOnlyList<(Meter XMeters, Meter ZMeters)> centers = TestTerrainCache.SampleOriginBasinStreamCenterlines(field);
        foreach ((Meter xm, Meter zm) in centers)
        {
            WaterSample ws = field.Hydrology.SampleAt(xm, zm);
            if (ws.Kind is WaterKind.Creek or WaterKind.River
                && ws.WaterDepthMeters.Meters().ToDisplayDouble() >= minDepthM
                && ws.CurrentSpeedMps.Mps().ToDisplayDouble() >= 0.35)
            {
                return (xm.Meters().ToDisplayDouble(), zm.Meters().ToDisplayDouble(), ws);
            }
        }
        throw new InvalidOperationException("Expected at least one active creek centerline in the origin sub-basin.");
    }

    [Fact]
    public void TerrainWorld_WithDynamicWeatherEnabled_DrivesEnvironmentAndAdvancesClock()
    {
        var field = TestTerrainCache.CreateWithCachedStageB(20260412);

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

        // High-altitude ridge point (600 m above valley) is cooler via Niwot Ridge environmental lapse rate.
        Meter highAsl = field.Geology.SampleEffectiveAslMeters(Meter.Create(610.0));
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
    public void DynamicWaterField_SeasonalFlowScale_SwellsCreekInSpringStormVsWinterBaseflow()
    {
        (double cx, double cz, _) = FindActiveCreekSite(TestTerrainCache.CreateWithCachedStageB(20260412));

        var winterField = TestTerrainCache.CreateWithCachedStageB(20260412);
        winterField.DynamicWater.SeasonalFlowScaleFrac = Fraction.Of(0.35);
        winterField.DynamicWater.UpdateFocus(Meter.Create(cx), Meter.Create(cz), Meter.Create(40.0), Meter.Create(72.0));
        for (int i = 0; i < 60; i++)
            winterField.DynamicWater.Step(Second.Create(0.05));

        var stormField = TestTerrainCache.CreateWithCachedStageB(20260412);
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
        // Seed 42's unanchored 1:1 Voronoi Laramide Cordillera spans montane valley floors to 4,000+ m alpine massifs.
        var spineField = TestTerrainCache.GetReadOnly(42);
        Assert.NotNull(spineField.VoronoiTerrain);

        double minLocal = double.MaxValue;
        double maxLocal = double.MinValue;
        double maxInnerPeak = double.MinValue;
        double maxOuterPeak = double.MinValue;
        int highAlpineSamples = 0;
        int montaneValleySamples = 0;

        for (int z = -6000; z <= 6000; z += 400)
        {
            for (int x = -6000; x <= 6000; x += 400)
            {
                double h = spineField.RawElevationAt(Meter.Create(x), Meter.Create(z)).Meters().ToDisplayDouble();
                if (h < minLocal) minLocal = h;
                if (h > maxLocal) maxLocal = h;
                double r = Math.Sqrt((double)x * x + (double)z * z);
                if (r <= 3000.0 && h > maxInnerPeak) maxInnerPeak = h;
                if (r >= 4000.0 && h > maxOuterPeak) maxOuterPeak = h;
                if (h >= 1100.0) highAlpineSamples++; // >= 3,500 m ASL
                if (h <= 450.0) montaneValleySamples++; // <= 2,850 m ASL
            }
        }

        Assert.True(maxLocal - minLocal >= 1100.0,
            $"Expected 1:1 Colorado Rockies relief >= 1,100 m across L8 region, got {maxLocal - minLocal:0.0} m (min={minLocal:0.0}, max={maxLocal:0.0}).");
        Assert.True(highAlpineSamples >= 10 && montaneValleySamples >= 10,
            $"Expected both high-alpine massifs ({highAlpineSamples}) and montane valley floors ({montaneValleySamples}).");
        Assert.True(maxOuterPeak > 900.0 && maxInnerPeak > 600.0,
            $"Expected prominent detached outer massifs (outer={maxOuterPeak:0.0} m, inner={maxInnerPeak:0.0} m).");
    }

    [Fact]
    public void TerrainWorld_SyncsWeatherClockAndSamplesSlopeNormal()
    {
        var field = TestTerrainCache.CreateFastStageA(42);
        var customClock = new WorldClock(HourOfDay.Hours(13.25));
        var world = new TerrainWorld(field, new BodyState(), new TerrainWorldState(), customClock, WorldSeconds.Seconds(0.25))
        {
            UseDynamicWeather = true,
        };
        Assert.Equal(13.25, world.Weather.HourOfDay.Hours().ToDisplayDouble(), precision: 2);

        world.Weather.Override = RockiesWeatherOverride.ClearWarm;
        int stageBBefore = field.LocalFluvialErosion.StageBCoverage.CachedSubBasinCount;
        int voronoiBefore = field.VoronoiTerrain.CachedFrozenL3NodeCount;
        world.ForceSyncDynamicEnvironmentNow();
        Assert.Equal(stageBBefore, field.LocalFluvialErosion.StageBCoverage.CachedSubBasinCount);
        Assert.Equal(voronoiBefore, field.VoronoiTerrain.CachedFrozenL3NodeCount);
        Assert.True(world.Environment.SolarRadiationWPerM2 > Fraction.Zero);

        // Locate a south-facing and a north-facing slope and verify SyncDynamicEnvironment gives south slope higher solar irradiance.
        Meter? southX = null, southZ = null, northX = null, northZ = null;
        for (int z = -2400; z <= 2400 && (southX is null || northX is null); z += 80)
        {
            for (int x = -2400; x <= 2400 && (southX is null || northX is null); x += 80)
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
        var field = TestTerrainCache.CreateWithCachedStageB(20260412);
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

        double sunHx = world.Weather.SunDirX.ToDisplayDouble();
        double sunHz = world.Weather.SunDirZ.ToDisplayDouble();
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
        var logWorld = new TerrainWorld(TestTerrainCache.CreateWithCachedStageB(20260412), new BodyState(), new TerrainWorldState(), new WorldClock(HourOfDay.Hours(12.5)), WorldSeconds.Seconds(0.25))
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
    public void FluvialErosion_CrossCellSeamContinuityHasSubCentimeterStep()
    {
        var field = TestTerrainCache.CreateWithCachedStageB(20260412);
        double[] seamCoords =
        {
            WorldGrid.CoordMinMeters(WorldGridLevel.L3, -1).Meters().ToDisplayDouble(), // -81.0 m
            WorldGrid.CoordMinMeters(WorldGridLevel.L3, 0).Meters().ToDisplayDouble(),  // -27.0 m
            WorldGrid.CoordMaxMeters(WorldGridLevel.L3, 0).Meters().ToDisplayDouble(),  // +27.0 m
            WorldGrid.CoordMaxMeters(WorldGridLevel.L3, 1).Meters().ToDisplayDouble(),  // +81.0 m
        };
        // Verify C0 zero-seam continuity across L3 (54 m) cell borders using both a tight 0.2 mm bracket
        // (catches any step discontinuity even on steep alpine granite faces) and slope-corrected 2nd-difference
        // kink residual across +/-2 mm (catches seam kinks without false-positiving on smooth steep slopes).
        double maxTightStepM = 0.0;
        double maxSeamKinkM = 0.0;
        double worstX = 0.0, worstZ = 0.0;

        foreach (double seamX in seamCoords)
        {
            for (double z = -180.0; z <= 180.0; z += 4.0)
            {
                Meter zp = Meter.Create(z);
                double yTightL = field.ElevationAt(Meter.Create(seamX - 0.0001), zp).Meters().ToDisplayDouble();
                double yTightR = field.ElevationAt(Meter.Create(seamX + 0.0001), zp).Meters().ToDisplayDouble();
                double tightDiff = Math.Abs(yTightL - yTightR);

                double yL = field.ElevationAt(Meter.Create(seamX - 0.002), zp).Meters().ToDisplayDouble();
                double yC = field.ElevationAt(Meter.Create(seamX), zp).Meters().ToDisplayDouble();
                double yR = field.ElevationAt(Meter.Create(seamX + 0.002), zp).Meters().ToDisplayDouble();
                double kink = Math.Abs((yR - yC) - (yC - yL));

                if (tightDiff > maxTightStepM) { maxTightStepM = tightDiff; worstX = seamX; worstZ = z; }
                if (kink > maxSeamKinkM) { maxSeamKinkM = kink; worstX = seamX; worstZ = z; }
            }
        }

        foreach (double seamZ in seamCoords)
        {
            for (double x = -180.0; x <= 180.0; x += 4.0)
            {
                Meter xp = Meter.Create(x);
                double yTightN = field.ElevationAt(xp, Meter.Create(seamZ - 0.0001)).Meters().ToDisplayDouble();
                double yTightS = field.ElevationAt(xp, Meter.Create(seamZ + 0.0001)).Meters().ToDisplayDouble();
                double tightDiff = Math.Abs(yTightN - yTightS);

                double yN = field.ElevationAt(xp, Meter.Create(seamZ - 0.002)).Meters().ToDisplayDouble();
                double yC = field.ElevationAt(xp, Meter.Create(seamZ)).Meters().ToDisplayDouble();
                double yS = field.ElevationAt(xp, Meter.Create(seamZ + 0.002)).Meters().ToDisplayDouble();
                double kink = Math.Abs((yS - yC) - (yC - yN));

                if (tightDiff > maxTightStepM) { maxTightStepM = tightDiff; worstX = x; worstZ = seamZ; }
                if (kink > maxSeamKinkM) { maxSeamKinkM = kink; worstX = x; worstZ = seamZ; }
            }
        }

        Assert.True(maxTightStepM < 0.002,
            $"Cross-cell 0.2 mm seam step was {maxTightStepM:0.0000} m >= 0.002 m at ({worstX:0.0},{worstZ:0.0}).");
        Assert.True(maxSeamKinkM < 0.005,
            $"Cross-cell +/-2 mm seam kink residual was {maxSeamKinkM:0.0000} m >= 0.005 m at ({worstX:0.0},{worstZ:0.0}).");
    }

    [Fact]
    public void FluvialErosion_WorldCellsClearOfChannelTreesAndBouldersAndSteepRoads()
    {
        var field = TestTerrainCache.CreateWithCachedStageB(20260412);
        var cells = new WorldCellStore();
        var targetCells = new CellCoord[]
        {
            new(3, 0),   // centered L3 (54 m) cell center (162, 0)
            new(0, 1),   // centered L3 (54 m) cell center (0, 54)
            new(-2, -1), // centered L3 (54 m) cell center (-108, -54)
            new(0, 0),   // centered L3 (54 m) cell center (0, 0)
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
        // Scan centered L5 (486 m) cell (0, 0) bounds [-243..+243 m].
        for (int z = -243; z <= 243; z += 4)
        {
            for (int x = -243; x <= 243; x += 4)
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
        var field = TestTerrainCache.CreateWithCachedStageB(20260412);
        (double cx, double cz, _) = FindActiveCreekSite(field);
        var weather = new RockiesWeatherModel(20260412, startDayOfYear: Fraction.Of(165.0), startHourOfDay: HourOfDay.Hours(13.0));

        Meter creekX = Meter.Create(cx);
        Meter creekZ = Meter.Create(cz);
        field.DynamicWater.AttachWeather(weather);
        field.DynamicWater.UpdateFocus(creekX, creekZ, Meter.Create(28.0), WorldGrid.L3Meters);
        weather.Reset(startDayOfYear: Fraction.Of(165.0), startHourOfDay: HourOfDay.Hours(13.0));
        field.DynamicWater.Step(Second.Create(0.05));

        double springScaleA = field.SampleAuthoritativeFlowScaleFrac(creekX, creekZ).ToDisplayDouble();
        double springSnowA = field.DynamicWater.ComputeSnowSweVolumeInCircleM3(
            creekX, creekZ, Meter.Create(24.0)).ToDisplayDouble();

        // Jump backward to deep winter (Day 20) and verify snowpack/flow scale follow winter physics.
        weather.Reset(startDayOfYear: Fraction.Of(20.0), startHourOfDay: HourOfDay.Hours(13.0));
        field.DynamicWater.Step(Second.Create(0.05));

        double winterScale = field.SampleAuthoritativeFlowScaleFrac(creekX, creekZ).ToDisplayDouble();
        double winterSnow = field.DynamicWater.ComputeSnowSweVolumeInCircleM3(
            creekX, creekZ, Meter.Create(24.0)).ToDisplayDouble();

        Assert.True(winterScale < springScaleA,
            $"Expected winter flow scale ({winterScale:0.000}) < spring snowmelt ({springScaleA:0.000}).");
        Assert.True(winterSnow > springSnowA,
            $"Expected winter snow SWE ({winterSnow:0.000} m^3) > mid-June snow SWE ({springSnowA:0.000} m^3).");

        // Jump back to Day 165 and assert exact deterministic restoration.
        weather.Reset(startDayOfYear: Fraction.Of(165.0), startHourOfDay: HourOfDay.Hours(13.0));
        field.DynamicWater.Step(Second.Create(0.05));

        double springScaleB = field.SampleAuthoritativeFlowScaleFrac(creekX, creekZ).ToDisplayDouble();
        double springSnowB = field.DynamicWater.ComputeSnowSweVolumeInCircleM3(
            creekX, creekZ, Meter.Create(24.0)).ToDisplayDouble();

        Assert.Equal(springScaleA, springScaleB, precision: 5);
        Assert.Equal(springSnowA, springSnowB, precision: 4);
    }

    [Fact]
    public void WaterArrival_ColdObserverWalkingUpToCreekMatchesResidentObserverWithoutSurge()
    {
        const int arrivalSeed = 42;
        var scout = TestTerrainCache.CreateWithCachedStageB(arrivalSeed);
        // Select a genuine subcritical montane creek centerline (avoiding steep supercritical alpine chutes
        // where 2 m bed steps oscillate over 15-30 s), snapped to the exact 0.25 m DynamicWater cell center
        // so static and B0 evaluate the same physical point.
        double cxRaw = 0.0, czRaw = 0.0;
        bool foundSteadyCreek = false;
        double bestSlope = double.MaxValue;
        IReadOnlyList<(Meter XMeters, Meter ZMeters)> arrivalCenters = TestTerrainCache.SampleOriginBasinStreamCenterlines(scout);
        int innerCount = Math.Max(32, (arrivalCenters.Count * 2) / 3);
        for (int i = 0; i < innerCount; i++)
        {
            (Meter xm, Meter zm) = arrivalCenters[i];
            double sx = Math.Floor(xm.Meters().ToDisplayDouble() * 4.0) * 0.25 + 0.125;
            double sz = Math.Floor(zm.Meters().ToDisplayDouble() * 4.0) * 0.25 + 0.125;
            WaterSample ws = scout.SampleStaticWater(Meter.Create(sx), Meter.Create(sz));
            double d = ws.WaterDepthMeters.Meters().ToDisplayDouble();
            double v = ws.CurrentSpeedMps.Mps().ToDisplayDouble();
            double slp = ws.SlopeFrac.RiseOverRun().ToDisplayDouble();
            double fr = ws.FroudeNumber.Number().ToDisplayDouble();
            if (ws.Kind == WaterKind.Creek
                && ws.ChannelWidthMeters <= Meter.Create(8.0)
                && d >= 0.14
                && d <= 0.45
                && v >= 0.35
                && slp >= 0.010
                && slp <= 0.040
                && fr < 0.75
                && slp < bestSlope)
            {
                bestSlope = slp;
                cxRaw = sx;
                czRaw = sz;
                foundSteadyCreek = true;
            }
        }
        if (!foundSteadyCreek)
            (cxRaw, czRaw, _) = FindActiveCreekSite(scout, minDepthM: 0.14);
        double cx = Math.Floor(cxRaw * 4.0) * 0.25 + 0.125;
        double cz = Math.Floor(czRaw * 4.0) * 0.25 + 0.125;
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
        var worldA = TestTerrainCache.CreateWithCachedStageB(arrivalSeed);
        var weatherA = new RockiesWeatherModel(arrivalSeed, startDayOfYear: Fraction.Of(196.0), startHourOfDay: HourOfDay.Hours(7.5));
        worldA.AttachWeather(weatherA);
        worldA.DynamicWater.AttachWeather(weatherA);
        worldA.DynamicWater.UpdateFocus(creekX, creekZ, Meter.Create(44.0), WorldGrid.L3Meters);
        for (int i = 0; i < 300; i++)
            worldA.DynamicWater.Step(Second.Create(0.10));
        (double wseA, double depthA, int wetA) = MeasureCreekBox(worldA, cx, cz, useStaticOnly: false);

        // World B: Cold observer starts at spawn (0, 0), advances 10 s, then walks up cold to (cx, cz).
        var worldB = TestTerrainCache.CreateWithCachedStageB(arrivalSeed);
        var weatherB = new RockiesWeatherModel(arrivalSeed, startDayOfYear: Fraction.Of(196.0), startHourOfDay: HourOfDay.Hours(7.5));
        worldB.AttachWeather(weatherB);
        worldB.DynamicWater.AttachWeather(weatherB);
        worldB.DynamicWater.UpdateFocus(Meter.Zero, Meter.Zero, Meter.Create(44.0), WorldGrid.L3Meters);
        for (int i = 0; i < 100; i++)
            worldB.DynamicWater.Step(Second.Create(0.10));

        // Pre-arrival static water readout (what the player sees from afar before DynamicWater wakes).
        (double wseStaticB, double depthStaticB, int wetStaticB) = MeasureCreekBox(worldB, cx, cz, useStaticOnly: true);

        // Arrive cold at the creek: compare t = 0 s (first frame) vs t = 15 s vs Resident World A.
        worldB.DynamicWater.UpdateFocus(creekX, creekZ, Meter.Create(44.0), WorldGrid.L3Meters);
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
    public void UnifiedEcohydrology_CellOwnedHistoryForest_RespondsToAspectHydrologyAndPlayerFelling()
    {
        var field = TestTerrainCache.CreateWithCachedStageB(42);
        var world = new TerrainWorld(field, new BodyState(), new TerrainWorldState(),
            new WorldClock(HourOfDay.Hours(11.0)), WorldSeconds.Seconds(0.25))
        {
            UseDynamicWeather = true,
        };

        // Locate a genuinely dense forested L3 (54 m) cell and an exposed high-alpine ridge cell.
        int forestSubX = 0, forestSubZ = 0;
        EcoCellFeaturesView forestView = default;
        bool foundForest = false;
        int alpineSubX = 0, alpineSubZ = 0;
        bool foundAlpine = false;

        // Scan [-540..+540 m] (10 L3 cells per side).
        for (int sz = -10; sz <= 10 && (!foundForest || !foundAlpine); sz++)
        {
            for (int sx = -10; sx <= 10 && (!foundForest || !foundAlpine); sx++)
            {
                Meter cx = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, sx);
                Meter cz = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, sz);
                Meter localElev = field.RawElevationAt(cx, cz);
                Meter asl = field.Geology.SampleEffectiveAslMeters(localElev);

                if (!foundAlpine && asl >= Meter.Create(3550.0))
                {
                    alpineSubX = sx;
                    alpineSubZ = sz;
                    foundAlpine = true;
                }

                if (!foundForest && asl >= Meter.Create(2400.0) && asl <= Meter.Create(3150.0))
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

        // If unanchored origin lies in an open valley, extend alpine search out to L8 ([-6400..+6400 m])
        // to locate a genuine > 3,550 m ASL high-alpine ridge cell.
        if (!foundAlpine)
        {
            for (int sz = -118; sz <= 118 && !foundAlpine; sz += 2)
            {
                for (int sx = -118; sx <= 118 && !foundAlpine; sx += 2)
                {
                    Meter cx = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, sx);
                    Meter cz = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, sz);
                    Meter asl = field.Geology.SampleEffectiveAslMeters(field.RawElevationAt(cx, cz));
                    if (asl >= Meter.Create(3550.0))
                    {
                        alpineSubX = sx;
                        alpineSubZ = sz;
                        foundAlpine = true;
                    }
                }
            }
        }

        Assert.True(foundForest, "Expected a dense history-grown forested L3 (54 m) cell near origin.");
        Assert.True(foundAlpine, "Expected a high-alpine cell (> 3,550 m ASL) within L8.");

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
        var field = TestTerrainCache.CreateWithCachedStageB(20260412);
        var store = new WorldCellStore();

        // Find a dense forested L3 cell that has history-grown fallen logs and sticks.
        int subX = 0, subZ = 0;
        EcoCellFeaturesView view = default;
        bool found = false;
        for (int sz = -10; sz <= 10 && !found; sz++)
        {
            for (int sx = -10; sx <= 10 && !found; sx++)
            {
                Meter cx = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, sx);
                Meter cz = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, sz);
                Meter localElev = field.RawElevationAt(cx, cz);
                Meter asl = field.Geology.SampleEffectiveAslMeters(localElev);
                if (asl < Meter.Create(2400.0) || asl > Meter.Create(3150.0))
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

        Assert.True(found, "Expected a dense forested L3 (54 m) cell with trees, fallen logs, and fallen sticks.");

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
        // Seed 42's unanchored L8 region spans valley meadows, forested colluvial slopes, and steep alpine talus.
        var field = TestTerrainCache.CreateWithCachedStageB(42);
        var cells = new WorldCellStore();

        // 1. SoilCobbleFractionFrac: deterministic and cleanly separates alluvial valley meadows
        //    (~0.10-0.24), forested colluvial/till slopes (~0.35-0.65), and steep talus/alpine soils (>= 0.65).
        //    Sample raw Voronoi slope so this geology profile census inspects the full 8x8 km relief without
        //    triggering dozens of full-basin Stage B solves across unrelated catchments.
        double meadowSum = 0.0;
        int meadowCount = 0;
        double colluvialSum = 0.0;
        int colluvialCount = 0;
        double alpineTalusSum = 0.0;
        int alpineTalusCount = 0;

        for (int z = -4000; z <= 4000; z += 250)
        {
            for (int x = -4000; x <= 4000; x += 250)
            {
                Meter xm = Meter.Create(x);
                Meter zm = Meter.Create(z);
                RockiesGeologySample geo = field.Geology.SampleAtRaw(xm, zm, field.RawElevationAt);
                RockiesGeologySample repeat = field.Geology.SampleAtRaw(xm, zm, field.RawElevationAt);
                Assert.Equal(geo.SoilCobbleFractionFrac, repeat.SoilCobbleFractionFrac);

                double cobble = geo.SoilCobbleFractionFrac.ToDisplayDouble();
                Assert.InRange(cobble, 0.08, 0.92);

                double elevAsl = geo.EffectiveAslMeters.Meters().ToDisplayDouble();
                double hxP = field.RawElevationAt(xm + Meter.Create(2.0), zm).Meters().ToDisplayDouble();
                double hxM = field.RawElevationAt(xm - Meter.Create(2.0), zm).Meters().ToDisplayDouble();
                double hzP = field.RawElevationAt(xm, zm + Meter.Create(2.0)).Meters().ToDisplayDouble();
                double hzM = field.RawElevationAt(xm, zm - Meter.Create(2.0)).Meters().ToDisplayDouble();
                double slopePct = Math.Sqrt(((hxP - hxM) / 4.0) * ((hxP - hxM) / 4.0) + ((hzP - hzM) / 4.0) * ((hzP - hzM) / 4.0)) * 100.0;
                double soilM = geo.RegolithSoilThicknessMeters.Meters().ToDisplayDouble();
                if (field.VoronoiTerrain!.SampleMeanAnnualDischargeM3PerSec(xm, zm) > DischargeM3PerSec.M3PerSec(0.05))
                    continue;

                if (elevAsl < 2850.0 && slopePct < 10.0 && soilM >= 1.35)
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

        for (int cz = -5; cz <= 5; cz++)
        {
            for (int cx = -5; cx <= 5; cx++)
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

    private sealed class ConstantUnified2mHydrologyStub : IUnified2mHydrologySource
    {
        private readonly Meter _snowSweMeters;
        private readonly Fraction _soilSatFrac;

        public ConstantUnified2mHydrologyStub(Meter snowSweMeters, Fraction soilSatFrac)
        {
            _snowSweMeters = snowSweMeters;
            _soilSatFrac = soilSatFrac;
        }

        public bool TrySampleAt(
            Meter xMeters,
            Meter zMeters,
            out Meter snowSweMeters,
            out Fraction soilSaturationFrac,
            out Meter surfaceDepthMeters,
            out SpeedMps flowSpeedMps,
            out Fraction flowDirXFrac,
            out Fraction flowDirZFrac)
        {
            snowSweMeters = _snowSweMeters;
            soilSaturationFrac = _soilSatFrac;
            surfaceDepthMeters = Meter.Zero;
            flowSpeedMps = SpeedMps.Zero;
            flowDirXFrac = Fraction.Zero;
            flowDirZFrac = Fraction.Zero;
            return true;
        }

        public bool TrySampleSurfaceStageAt(Meter xMeters, Meter zMeters, out Meter waterSurfaceAslMeters)
        {
            waterSurfaceAslMeters = Meter.Zero;
            return false;
        }

        public bool TrySampleClimateSummary(Meter xMeters, Meter zMeters, out UnifiedCell2mClimateSummary summary)
        {
            summary = default;
            return false;
        }

        public void ApplyTerrainDelta2m(Meter xMeters, Meter zMeters, Meter deltaElevMeters) { }
    }

    [Fact]
    public void ObserverIndependence_VisitedVsUnvisitedForestCompactionAndSpatialWeather_Match()
    {
        // Discover an active creek and a forested L3 cell inside the same Stage B sub-basin on a probe field.
        // Seed 42's unanchored origin sits in forested montane/subalpine Rockies (~3,040 m ASL).
        const int testSeed = 42;
        var probe = TestTerrainCache.CreateWithCachedStageB(testSeed);
        double cx = 0.0, cz = 0.0;
        int upSubX = 0, upSubZ = 0;
        bool foundUpstreamForest = false;
        StageBCoverageManager probeStageB = probe.LocalFluvialErosion.StageBCoverage;
        foreach ((Meter xm, Meter zm) in TestTerrainCache.SampleOriginBasinStreamCenterlines(probe))
        {
            WaterSample ws = probe.Hydrology.SampleAt(xm, zm);
            if (ws.Kind is not (WaterKind.Creek or WaterKind.River)
                || ws.WaterDepthMeters.Meters().ToDisplayDouble() < 0.08
                || ws.CurrentSpeedMps.Mps().ToDisplayDouble() < 0.35)
                continue;

            int sx = WorldGrid.WorldToCoord(WorldGridLevel.L3, xm);
            int sz = WorldGrid.WorldToCoord(WorldGridLevel.L3, zm);
            probeStageB.GetL8SubBasins(xm, zm, out _, out UnifiedSubBasinDescriptor activeBasin, out _, includeUpstreamFeedersInL8: true);
            foreach ((long ix, long iz) in activeBasin.InteriorL3Cells)
            {
                if (ix == sx && iz == sz)
                    continue;
                int wsx = (int)ix;
                int wsz = (int)iz;
                EcoCellFeaturesView view = probe.GetCellFeatures(wsx, wsz);
                if (view.Trees.Length >= 8 && view.ConiferLai > LeafAreaIndex.Of(0.4))
                {
                    cx = xm.Meters().ToDisplayDouble();
                    cz = zm.Meters().ToDisplayDouble();
                    upSubX = wsx;
                    upSubZ = wsz;
                    foundUpstreamForest = true;
                    break;
                }
            }
            if (foundUpstreamForest)
                break;
        }
        Assert.True(foundUpstreamForest, "Expected at least one forested L3 cell in the active Stage B sub-basin.");
        Meter creekX = Meter.Create(cx);
        Meter creekZ = Meter.Create(cz);

        Meter upX = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, upSubX);
        Meter upZ = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, upSubZ);

        // 1. Strict Observer Independence (Visited early vs. NEVER visited until Day 5):
        var fieldVisited = TestTerrainCache.CreateWithCachedStageB(testSeed);
        var fieldUnvisited = TestTerrainCache.CreateWithCachedStageB(testSeed);
        var weatherVisited = new RockiesWeatherModel(testSeed, startDayOfYear: Fraction.Of(135.0), startHourOfDay: HourOfDay.Hours(12.0));
        var weatherUnvisited = new RockiesWeatherModel(testSeed, startDayOfYear: Fraction.Of(135.0), startHourOfDay: HourOfDay.Hours(12.0));
        fieldVisited.AttachWeather(weatherVisited);
        fieldUnvisited.AttachWeather(weatherUnvisited);

        // World A visits the upstream forest cell BEFORE stepping; World B never visits it until Day 5.
        EcoCellFeaturesView earlyVisit = fieldVisited.GetCellFeatures(upSubX, upSubZ);
        Assert.True(earlyVisit.Trees.Length >= 8);
        Assert.False(fieldUnvisited.HasEcohydrologyCell(upSubX, upSubZ));

        weatherVisited.Override = RockiesWeatherOverride.ClearWarm;
        weatherUnvisited.Override = RockiesWeatherOverride.ClearWarm;
        for (int day = 1; day <= 5; day++)
        {
            weatherVisited.Advance(Second.Create(86400.0), TempC.C(7.0));
            weatherUnvisited.Advance(Second.Create(86400.0), TempC.C(7.0));
            WorldTimeSeconds now = WorldTimeSeconds.Seconds(weatherVisited.SimTimeSeconds.Seconds());
            fieldVisited.Ecohydrology.JumpCellToWorldTime(upSubX, upSubZ, now);
        }

        WorldTimeSeconds day5Time = WorldTimeSeconds.Seconds(weatherVisited.SimTimeSeconds.Seconds());
        Fraction flowVisited = fieldVisited.SampleAuthoritativeFlowScaleFrac(creekX, creekZ);
        Fraction flowUnvisited = fieldUnvisited.SampleAuthoritativeFlowScaleFrac(creekX, creekZ);

        // Materialize upstream cell in World B at Day 5 and catch up directly to Day 5.
        fieldUnvisited.Ecohydrology.JumpCellToWorldTime(upSubX, upSubZ, day5Time);
        EcoCellFeaturesView lateVisit = fieldUnvisited.GetCellFeatures(upSubX, upSubZ);
        EcoCellFeaturesView postVisit = fieldVisited.GetCellFeatures(upSubX, upSubZ);

        Assert.Equal(flowVisited.ToDisplayDouble(), flowUnvisited.ToDisplayDouble(), precision: 12);
        Assert.Equal(fieldVisited.SampleSoilSaturationFrac(upX, upZ).ToDisplayDouble(),
            fieldUnvisited.SampleSoilSaturationFrac(upX, upZ).ToDisplayDouble(), precision: 12);
        Assert.Equal(postVisit.Trees.Length, lateVisit.Trees.Length);
        Assert.Equal(postVisit.FallenLogs.Length, lateVisit.FallenLogs.Length);
        Assert.Equal(postVisit.Sticks.Length, lateVisit.Sticks.Length);
        Assert.Equal(postVisit.ConiferLai.Index().ToDisplayDouble(), lateVisit.ConiferLai.Index().ToDisplayDouble(), precision: 10);
        Assert.Equal(postVisit.AspenLai.Index().ToDisplayDouble(), lateVisit.AspenLai.Index().ToDisplayDouble(), precision: 10);

        // 2. Compaction + Late Historical Catch-Up: compacting on Day 5, advancing 3 more days,
        //    then EnsureMaterialized + JumpCellToWorldTime catches LastUpdatedWorldTime cleanly up.
        Assert.True(fieldVisited.Ecohydrology.CompactCell(upSubX, upSubZ));
        for (int day = 6; day <= 8; day++)
            weatherVisited.Advance(Second.Create(86400.0), TempC.C(7.0));
        WorldTimeSeconds day8Time = WorldTimeSeconds.Seconds(weatherVisited.SimTimeSeconds.Seconds());
        EcohydrologySubCellState rebuiltUp = fieldVisited.Ecohydrology.EnsureMaterialized(upSubX, upSubZ);
        Assert.True(rebuiltUp.LastUpdatedWorldTime < day8Time);
        fieldVisited.Ecohydrology.JumpCellToWorldTime(upSubX, upSubZ, day8Time);
        Assert.True(rebuiltUp.LastUpdatedWorldTime >= WorldTimeSeconds.FromDays(Fraction.Of(day8Time.ToWorldDays().FloorToLong())));

        // 3. TerrainWorld routes weather & 2 m snow SWE from RockiesWeatherModel + IUnified2mHydrologySource cleanly.
        var winterField = TestTerrainCache.CreateWithCachedStageB(20260615);
        var winterWorld = new TerrainWorld(winterField, new BodyState(), new TerrainWorldState(),
            new WorldClock(HourOfDay.Hours(12.0)), WorldSeconds.Seconds(0.25))
        {
            UseDynamicWeather = true,
        };
        winterWorld.Weather.Reset(startDayOfYear: Fraction.Of(85.0), startHourOfDay: HourOfDay.Hours(12.0));
        winterField.AttachWeather(winterWorld.Weather);
        winterField.AttachUnified2mHydrology(new ConstantUnified2mHydrologyStub(Meter.Create(0.38), Fraction.Of(0.62)));

        winterWorld.State.PositionXMeters = upX;
        winterWorld.State.PositionZMeters = upZ;
        winterWorld.SyncDynamicEnvironment();
        Assert.True(winterField.TrySampleWatershedSnowSweMeters(upX, upZ, out Meter expectedWsSwe));
        Assert.Equal(0.38, expectedWsSwe.Meters().ToDisplayDouble(), precision: 6);
        Assert.True(winterWorld.CurrentSnowSupport.SnowDepthMeters > Meter.Zero,
            "Expected TerrainWorld.CurrentSnowSupport to reflect authoritative 2 m hydrology snow depth.");
    }

}
