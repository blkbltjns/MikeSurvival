using System;
using System.Collections.Generic;

namespace MikeSurvival.Model.Tests;

/// <summary>Coupled system-invariant tests for Colorado Rockies storms, fronts,
/// blizzards, convective cells, Chinooks, and spatial orographic advection
/// (<c>design/weather-design.md</c> §12).</summary>
public sealed class RockiesStormSystemsTests
{
    private static readonly Meter C1ElevMeters = RockiesWeatherModel.DefaultBaseElevAslMeters;
    private static readonly Meter D1ElevMeters = Meter.Create(3739.0);

    /// <summary>Verifies alpine blizzard snowbands and surface-layer turbulent wind gusts (Kaimal et al. 1972; Wieringa 1973).</summary>
    [Fact]
    public void AlpineBlizzard_ProducesHeavySnowbandRatesAndTurbulentWindGustsWithVeering()
    {
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(20.0),
            startHourOfDay: HourOfDay.Hours(14.0))
        {
            Override = RockiesWeatherOverride.AlpineBlizzard,
        };

        double minWindMps = double.MaxValue;
        double maxWindMps = 0.0;
        double sumWindMps = 0.0;
        double minAzimuthRad = double.MaxValue;
        double maxAzimuthRad = double.MinValue;
        double minRateMmPerHour = double.MaxValue;
        double maxRateMmPerHour = 0.0;

        // Sample every 0.5 s over 60 s (covers the 47 s Kaimal gust period and verifies 30 s surge dynamics).
        int steps = 120;
        double minWindFirst30SecMps = double.MaxValue;
        double maxWindFirst30SecMps = 0.0;
        for (int i = 0; i <= steps; i++)
        {
            double windMps = weather.WindSpeedMps.Mps().ToDisplayDouble();
            double azimuthRad = weather.SurfaceWindAzimuthRadians.Radians().ToDisplayDouble();
            double rateMmPerHour = weather.CurrentPrecipRateMmPerHour.MmPerHour().ToDisplayDouble();

            minWindMps = Math.Min(minWindMps, windMps);
            maxWindMps = Math.Max(maxWindMps, windMps);
            sumWindMps += windMps;
            minAzimuthRad = Math.Min(minAzimuthRad, azimuthRad);
            maxAzimuthRad = Math.Max(maxAzimuthRad, azimuthRad);
            minRateMmPerHour = Math.Min(minRateMmPerHour, rateMmPerHour);
            maxRateMmPerHour = Math.Max(maxRateMmPerHour, rateMmPerHour);

            if (i <= 60)
            {
                minWindFirst30SecMps = Math.Min(minWindFirst30SecMps, windMps);
                maxWindFirst30SecMps = Math.Max(maxWindFirst30SecMps, windMps);
            }

            if (i < steps)
                weather.Advance(Second.Create(0.5));
        }

        double meanWindMps = sumWindMps / (steps + 1);
        double veerSpanDeg = (maxAzimuthRad - minAzimuthRad) * (180.0 / Math.PI);

        Assert.InRange(minRateMmPerHour, 5.5, 8.5);
        Assert.InRange(maxRateMmPerHour, 5.5, 8.5);
        Assert.InRange(meanWindMps, 18.0, 22.0);
        Assert.True(maxWindFirst30SecMps - minWindFirst30SecMps > 8.0,
            $"Expected significant 30 s gust range in AlpineBlizzard, got {minWindFirst30SecMps:F1}..{maxWindFirst30SecMps:F1} m/s.");
        Assert.True(maxWindMps >= 25.5, $"Expected blizzard gust peak >= 25.5 m/s, got {maxWindMps:F1} m/s.");
        Assert.True(minWindMps <= 16.0 && minWindMps > 8.0, $"Expected blizzard lull in (8, 16] m/s, got {minWindMps:F1} m/s.");
        Assert.True(veerSpanDeg >= 12.0, $"Expected crosswind gust veering >= 12 deg over 60 s, got {veerSpanDeg:F1} deg.");

        // Confirm zero-wind WinterSnowstorm (0.0 m/s, 3.8-5.0 mm/h) and SpringUpslopeStorm (0.0 m/s, 5.5-10.5 mm/h).
        weather.Reset(startDayOfYear: Fraction.Of(20.0), startHourOfDay: HourOfDay.Hours(14.0));
        weather.Override = RockiesWeatherOverride.WinterSnowstorm;
        Assert.InRange(weather.CurrentPrecipRateMmPerHour.MmPerHour().ToDisplayDouble(), 3.8, 5.0);
        Assert.Equal(SpeedMps.Zero, weather.WindSpeedMps);

        weather.Override = RockiesWeatherOverride.SpringUpslopeStorm;
        Assert.InRange(weather.CurrentPrecipRateMmPerHour.MmPerHour().ToDisplayDouble(), 5.5, 10.5);
        Assert.Equal(SpeedMps.Zero, weather.WindSpeedMps);
    }

    [Fact]
    public void SynopticColdFrontPassage_ProducesPressureFallClockwiseWindVeerCoolingSquallAndRebound()
    {
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(45.0),
            startHourOfDay: HourOfDay.Hours(0.0));

        bool foundFront = weather.TryFindNextColdFrontPassageTime(
            WorldTimeSeconds.FromDays(1.0),
            WorldSeconds.Seconds(30.0 * 86400.0),
            out WorldTimeSeconds frontTime);
        Assert.True(foundFront, "Expected at least one synoptic cold front within 30 winter/spring days.");

        double preMaxSeaLevelPressureKpa = double.MinValue;
        double minPassageSeaLevelPressureKpa = double.MaxValue;
        double postMaxSeaLevelPressureKpa = double.MinValue;
        double minPreTendencyKpaPerHour = double.MaxValue;
        double maxPostTendencyKpaPerHour = double.MinValue;
        double maxPreWarmTempC = double.MinValue;
        double minPostColdTempC = double.MaxValue;
        double maxSquallPrecipMmPerHour = 0.0;
        bool sawPreFrontal = false;
        bool sawPassage = false;
        bool sawPostFrontal = false;

        // Sample across [frontTime - 16h, frontTime + 14h] at 30-minute cadence.
        for (int halfHr = -32; halfHr <= 28; halfHr++)
        {
            WorldTimeSeconds t = halfHr >= 0
                ? frontTime + WorldSeconds.Seconds(halfHr * 1800.0)
                : frontTime - WorldSeconds.Seconds(-halfHr * 1800.0);
            RockiesWeatherSample sample = weather.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, t);
            double seaLevelPressureKpa = sample.SeaLevelPressureKpa.Kpa().ToDisplayDouble();
            double tendencyKpaPerHour = sample.PressureTendencyKpaPerHour.KpaPerHour().ToDisplayDouble();
            double tempC = sample.AirTempC.Celsius().ToDisplayDouble();
            double precipMmPerHour = sample.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble();

            if (sample.FrontPhase == SynopticFrontPhase.PreFrontal) sawPreFrontal = true;
            if (sample.FrontPhase == SynopticFrontPhase.FrontalPassage) sawPassage = true;
            if (sample.FrontPhase == SynopticFrontPhase.PostFrontal) sawPostFrontal = true;

            if (halfHr <= -2)
            {
                preMaxSeaLevelPressureKpa = Math.Max(preMaxSeaLevelPressureKpa, seaLevelPressureKpa);
                minPreTendencyKpaPerHour = Math.Min(minPreTendencyKpaPerHour, tendencyKpaPerHour);
                maxPreWarmTempC = Math.Max(maxPreWarmTempC, tempC);
            }

            if (halfHr >= -2 && halfHr <= 3)
            {
                minPassageSeaLevelPressureKpa = Math.Min(minPassageSeaLevelPressureKpa, seaLevelPressureKpa);
                maxSquallPrecipMmPerHour = Math.Max(maxSquallPrecipMmPerHour, precipMmPerHour);
            }

            if (halfHr >= 4)
            {
                postMaxSeaLevelPressureKpa = Math.Max(postMaxSeaLevelPressureKpa, seaLevelPressureKpa);
                maxPostTendencyKpaPerHour = Math.Max(maxPostTendencyKpaPerHour, tendencyKpaPerHour);
                minPostColdTempC = Math.Min(minPostColdTempC, tempC);
            }
        }

        // Measure clockwise wind azimuth veer from 3 h pre-frontal (SW) to 3 h post-frontal (NW/N).
        RockiesWeatherSample preWind = weather.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, frontTime - WorldSeconds.Seconds(3.0 * 3600.0));
        RockiesWeatherSample postWind = weather.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, frontTime + WorldSeconds.Seconds(3.0 * 3600.0));
        double preAzimuthDeg = Math.Atan2(preWind.SurfaceWindDirXFrac.ToDisplayDouble(), -preWind.SurfaceWindDirZFrac.ToDisplayDouble()) * (180.0 / Math.PI);
        if (preAzimuthDeg < 0.0) preAzimuthDeg += 360.0;
        double postAzimuthDeg = Math.Atan2(postWind.SurfaceWindDirXFrac.ToDisplayDouble(), -postWind.SurfaceWindDirZFrac.ToDisplayDouble()) * (180.0 / Math.PI);
        if (postAzimuthDeg < 0.0) postAzimuthDeg += 360.0;
        double clockwiseVeerDeg = ((postAzimuthDeg - preAzimuthDeg) % 360.0 + 360.0) % 360.0;

        double preDropKpa = preMaxSeaLevelPressureKpa - minPassageSeaLevelPressureKpa;
        double postReboundKpa = postMaxSeaLevelPressureKpa - minPassageSeaLevelPressureKpa;
        double tempPlungeC = maxPreWarmTempC - minPostColdTempC;

        Assert.True(sawPreFrontal && sawPassage && sawPostFrontal,
            $"Expected full PreFrontal/FrontalPassage/PostFrontal sequence (got pre={sawPreFrontal}, pass={sawPassage}, post={sawPostFrontal}).");
        Assert.True(preDropKpa >= 0.30, $"Expected pre-frontal pressure fall >= 0.30 kPa, got {preDropKpa:F3} kPa.");
        Assert.True(minPreTendencyKpaPerHour < -0.02, $"Expected negative pre-frontal pressure tendency, got {minPreTendencyKpaPerHour:F4} kPa/h.");
        Assert.InRange(clockwiseVeerDeg, 45.0, 150.0);
        Assert.True(tempPlungeC >= 6.0, $"Expected post-frontal cooling >= 6.0 C, got {tempPlungeC:F2} C.");
        Assert.True(maxSquallPrecipMmPerHour >= 1.5, $"Expected frontal squall band >= 1.5 mm/h, got {maxSquallPrecipMmPerHour:F2} mm/h.");
        Assert.True(postReboundKpa >= 0.30, $"Expected post-frontal pressure rebound >= 0.30 kPa, got {postReboundKpa:F3} kPa.");
        Assert.True(maxPostTendencyKpaPerHour > 0.02, $"Expected positive post-frontal pressure tendency, got {maxPostTendencyKpaPerHour:F4} kPa/h.");
    }

    [Fact]
    public void ConvectiveStormLifecycle_EvolvesThroughCumulusMatureGraupelGustFrontAndPositiveCgAnvil()
    {
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(200.0),
            startHourOfDay: HourOfDay.Hours(14.0))
        {
            Override = RockiesWeatherOverride.SummerMonsoonStorm,
        };

        // 1. Stage 1 (Cumulus): t = -32 min, sample directly at the advected cell center.
        WorldTimeSeconds tCumulus = WorldTimeSeconds.Seconds(-32.0 * 60.0);
        Span<ConvectiveCloudCellInfo> nearestBuffer = stackalloc ConvectiveCloudCellInfo[1];
        Assert.Equal(1, weather.FillActiveConvectiveCells(Meter.Zero, Meter.Zero, tCumulus, nearestBuffer));
        ConvectiveCloudCellInfo cumulusCell = nearestBuffer[0];
        RockiesWeatherSample cumulus = weather.SampleAt(cumulusCell.CenterXMeters, cumulusCell.CenterZMeters, C1ElevMeters, tCumulus);
        Assert.Equal(ConvectiveStage.Cumulus, cumulusCell.Stage);
        Assert.Equal(ConvectiveStage.Cumulus, cumulus.ConvectiveStage);
        Assert.True(cumulus.CloudCoverFrac.ToDisplayDouble() >= 0.70,
            $"Expected Cumulus cloud thickening >= 0.70, got {cumulus.CloudCoverFrac}.");
        Assert.True(cumulus.SeaLevelPressureKpa.Kpa().ToDisplayDouble() < 101.325 - 0.06,
            $"Expected Cumulus sub-cloud pressure dip, got {cumulus.SeaLevelPressureKpa}.");
        Assert.Equal(0.0, cumulus.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble(), 3);

        // 2. Stage 2 (Mature): t = 0 at (0, 0) — heavy core, freezing-level graupel, cold pool,
        //    Bohm (1989) graupel fall speed, leading radial gust front via RockiesWindField, and peak -CG lightning.
        WorldTimeSeconds tMature = WorldTimeSeconds.Zero;
        RockiesWeatherSample mature = weather.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, tMature);
        Assert.Equal(ConvectiveStage.Mature, mature.ConvectiveStage);
        Assert.True(mature.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble() >= 25.0,
            $"Expected Mature convective core >= 25 mm/h, got {mature.PrecipRateMmPerHour}.");
        Assert.InRange(mature.GraupelFrac.ToDisplayDouble(), 0.10, 0.45);
        Assert.True(mature.GraupelRateMmPerHour.MmPerHour().ToDisplayDouble() > 3.0);
        Assert.InRange(mature.ColdPoolTempDeltaC.DeltaC().ToDisplayDouble(), -10.0, -4.0);
        Assert.True(mature.ConvectiveFlashDensityPerKm2PerHour.PerKm2PerHour().ToDisplayDouble() >= 4.0);
        Assert.InRange(mature.PositiveCgFrac.ToDisplayDouble(), 0.04, 0.15); // 85-96% -CG

        // Coupled PrecipitationPhysics graupel evaluation (Bohm 1989: 4-14 mm, 4-14 m/s fall speed).
        PrecipitationDynamicsSample micro = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: mature.PrecipRateMmPerHour,
            airTempC: mature.AirTempC,
            relativeHumidityFrac: mature.RelativeHumidityFrac,
            localWindSpeedMps: mature.WindSpeedMps,
            turbulenceIntensityFrac: Fraction.Of(0.25),
            groundSnowDepthMeters: Meter.Zero,
            graupelFrac: mature.GraupelFrac,
            stationPressureKpa: mature.StationPressureKpa);
        Assert.InRange(micro.GraupelDiameterMeters.Meters().ToDisplayDouble(), 0.004, 0.014);
        Assert.InRange(micro.GraupelFallSpeedMps.Mps().ToDisplayDouble(), 4.0, 14.0);

        // Leading radial outflow gust front 1-4 km ahead of the core (along steering vector ENE) coupled into RockiesWindField.
        double steerX = 0.93969262;
        double steerZ = -0.34202014;
        Meter gustFrontXMeters = Meter.Create(steerX * 3200.0);
        Meter gustFrontZMeters = Meter.Create(steerZ * 3200.0);
        RockiesWeatherSample gustFrontAtm = weather.SampleAt(gustFrontXMeters, gustFrontZMeters, C1ElevMeters, tMature);
        Assert.True(gustFrontAtm.OutflowGustFrontSpeedMps.Mps().ToDisplayDouble() >= 12.0,
            $"Expected leading density-current gust front >= 12 m/s 3.2 km ahead of core, got {gustFrontAtm.OutflowGustFrontSpeedMps}.");

        Meter FlatC1Terrain(Meter xMeters, Meter zMeters) => C1ElevMeters;
        LocalWindSample localGust = RockiesWindField.SampleAt(
            FlatC1Terrain, weather, gustFrontXMeters, gustFrontZMeters, Fraction.Zero, elevationsAreAsl: true);
        Assert.True(localGust.SpeedMps.Mps().ToDisplayDouble() >= 12.0,
            $"Expected RockiesWindField to carry convective outflow gust front >= 12 m/s, got {localGust.SpeedMps}.");
        double radialDot = (localGust.WindXMps.Mps().ToDisplayDouble() * steerX
                          + localGust.WindZMps.Mps().ToDisplayDouble() * steerZ)
                          / localGust.SpeedMps.Mps().ToDisplayDouble();
        Assert.True(radialDot > 0.70, $"Expected gust front to blow radially outward ahead of core (dot={radialDot:F2}).");

        // 3. Stage 3 (DissipatingAnvil): t = +28 min at advected cell center — trailing rain & 25-45% +CG polarity.
        WorldTimeSeconds tAnvil = WorldTimeSeconds.Seconds(28.0 * 60.0);
        Assert.Equal(1, weather.FillActiveConvectiveCells(
            Meter.Create(steerX * 10000.0), Meter.Create(steerZ * 10000.0), tAnvil, nearestBuffer));
        ConvectiveCloudCellInfo anvilCell = nearestBuffer[0];
        RockiesWeatherSample anvil = weather.SampleAt(anvilCell.CenterXMeters, anvilCell.CenterZMeters, C1ElevMeters, tAnvil);
        Assert.Equal(ConvectiveStage.DissipatingAnvil, anvilCell.Stage);
        Assert.Equal(ConvectiveStage.DissipatingAnvil, anvil.ConvectiveStage);
        Assert.InRange(anvil.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble(), 1.0, 6.0);
        Assert.InRange(anvil.PositiveCgFrac.ToDisplayDouble(), 0.25, 0.45);
        Assert.True(anvil.PositiveCgFrac > mature.PositiveCgFrac * Fraction.Of(2.5));

        // Berger (1975) / Rakov & Uman (2003): +CG upper-tail currents (50-150 kA) exceed -CG median (~30 kA).
        double posSumKiloAmps = 0.0;
        double negSumKiloAmps = 0.0;
        for (int i = 0; i < 64; i++)
        {
            double posKiloAmps = RockiesWeatherModel.SampleLightningPeakCurrentKiloAmps(42, 100 + i * 2, isPositiveCg: true).KiloAmps().ToDisplayDouble();
            double negKiloAmps = RockiesWeatherModel.SampleLightningPeakCurrentKiloAmps(42, 100 + i * 2, isPositiveCg: false).KiloAmps().ToDisplayDouble();
            Assert.InRange(posKiloAmps, 50.0, 150.0);
            Assert.InRange(negKiloAmps, 5.0, 180.0);
            posSumKiloAmps += posKiloAmps;
            negSumKiloAmps += negKiloAmps;
        }
        Assert.True(posSumKiloAmps / 64.0 > negSumKiloAmps / 64.0 + 30.0,
            $"Expected +CG mean current ({posSumKiloAmps / 64.0:F1} kA) >> -CG mean ({negSumKiloAmps / 64.0:F1} kA).");
    }

    [Fact]
    public void ChinookWindstorm_ProducesAdiabaticWarmingDrynessRidgeGalesSublimationAndWindthrowHazard()
    {
        var calmBaseline = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(20.0),
            startHourOfDay: HourOfDay.Hours(12.0))
        {
            Override = RockiesWeatherOverride.FreezingNight,
        };

        var chinook = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(20.0),
            startHourOfDay: HourOfDay.Hours(12.0))
        {
            Override = RockiesWeatherOverride.ChinookWindstorm,
        };

        RockiesWeatherSample calmC1 = calmBaseline.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, WorldTimeSeconds.Zero);
        RockiesWeatherSample chinookC1 = chinook.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, WorldTimeSeconds.Zero);
        RockiesWeatherSample chinookD1 = chinook.SampleAt(Meter.Zero, Meter.Zero, D1ElevMeters, WorldTimeSeconds.Zero);

        double warmingC = (chinookC1.AirTempC - calmC1.AirTempC).ToDisplayDouble();
        Assert.Equal(RockiesWeatherRegime.ChinookWindstorm, chinook.CurrentRegime);
        Assert.True(warmingC >= 8.0, $"Expected Chinook dry-adiabatic warming >= +8 C, got +{warmingC:F2} C.");
        Assert.True(chinookC1.RelativeHumidityFrac.ToDisplayDouble() <= 0.25,
            $"Expected Chinook RH <= 0.25, got {chinookC1.RelativeHumidityFrac}.");
        Assert.Equal(0.0, chinookC1.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble(), 6);
        Assert.True(chinookD1.WindSpeedMps.Mps().ToDisplayDouble() >= 24.0,
            $"Expected Chinook alpine ridge wind >= 24 m/s at D1 (3,739 m), got {chinookD1.WindSpeedMps}.");

        // Exposed ridge gusts via RockiesWindField exceed 24 m/s on alpine ridges.
        Meter ExposedAlpineRidge(Meter xMeters, Meter zMeters)
        {
            double x = xMeters.Meters().ToDisplayDouble();
            return Meter.Create(3620.0 + 120.0 * Math.Exp(-(x * x) / (70.0 * 70.0)));
        }
        LocalWindSample ridgeChinookWind = RockiesWindField.SampleAt(ExposedAlpineRidge, chinook, Meter.Zero, Meter.Zero, Fraction.Zero, elevationsAreAsl: true);
        LocalWindSample ridgeCalmWind = RockiesWindField.SampleAt(ExposedAlpineRidge, calmBaseline, Meter.Zero, Meter.Zero, Fraction.Zero, elevationsAreAsl: true);
        Assert.True(ridgeChinookWind.SpeedMps.Mps().ToDisplayDouble() >= 24.0,
            $"Expected Chinook exposed ridge local wind >= 24 m/s, got {ridgeChinookWind.SpeedMps}.");

        // Coupled aerodynamic snowpack sublimation at high-alpine D1 (3,739 m, sub-freezing so pure sublimation, zero melt):
        // Chinook wind + low RH accelerates SWE sublimation >= 3x over calm baseline.
        double calmStartSweMeters = calmBaseline.SampleSnowSweMeters(D1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double chinookStartSweMeters = chinook.SampleSnowSweMeters(D1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        for (int h = 0; h < 18; h++)
        {
            // Keep both strictly sub-freezing at D1 (-6 C offset) to isolate pure Hood (1999) sublimation.
            calmBaseline.Advance(Second.Create(3600.0), TempDeltaC.DeltaC(-6.0));
            chinook.Advance(Second.Create(3600.0), TempDeltaC.DeltaC(-6.0));
        }
        double calmSublimMeters = calmStartSweMeters - calmBaseline.SampleSnowSweMeters(D1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double chinookSublimMeters = chinookStartSweMeters - chinook.SampleSnowSweMeters(D1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        Assert.True(chinookSublimMeters > calmSublimMeters * 3.0 && chinookSublimMeters > 0.0005,
            $"Expected Chinook snowpack sublimation ({chinookSublimMeters * 1000.0:F3} mm) >= 3x calm baseline ({calmSublimMeters * 1000.0:F3} mm).");

        // Coupled Gardiner (2000) windthrow / snag-toppling hazard in EcohydrologyField.
        SpeedMps ridgeSnagCritMps = EcohydrologyField.ComputeSnagCriticalWindSpeedMps(
            dbhMeters: Meter.Create(0.24), heightMeters: Meter.Create(17.0),
            guild: PlantGuild.SubalpineConifer,
            yearsSinceDeath: WorldYears.Years(16.0), maxSnagLifeYears: WorldYears.Years(25.0),
            rootAnchorageFrac: Fraction.Of(0.35));
        Assert.True(ridgeChinookWind.SpeedMps > ridgeSnagCritMps,
            $"Expected Chinook ridge wind ({ridgeChinookWind.SpeedMps}) to exceed Gardiner u_crit ({ridgeSnagCritMps}).");
        Assert.True(ridgeCalmWind.SpeedMps < ridgeSnagCritMps * Fraction.Of(0.75),
            $"Expected calm baseline ridge wind ({ridgeCalmWind.SpeedMps}) well below Gardiner u_crit ({ridgeSnagCritMps}).");

        int chinookToppled = 0;
        int calmToppled = 0;
        for (ulong i = 0; i < 64; i++)
        {
            if (EcohydrologyField.EvaluateSnagToppling(
                    worldSeed: 42UL, snagStableId: 1000UL + i, periodKey: 7L,
                    dbhMeters: Meter.Create(0.24), heightMeters: Meter.Create(17.0),
                    guild: PlantGuild.SubalpineConifer,
                    yearsSinceDeath: WorldYears.Years(16.0), maxSnagLifeYears: WorldYears.Years(25.0),
                    rootAnchorageFrac: Fraction.Of(0.35),
                    gustSpeedMps: ridgeChinookWind.SpeedMps,
                    dtYears: WorldYears.Years(1.0 / 365.0)))
                chinookToppled++;

            if (EcohydrologyField.EvaluateSnagToppling(
                    worldSeed: 42UL, snagStableId: 1000UL + i, periodKey: 7L,
                    dbhMeters: Meter.Create(0.24), heightMeters: Meter.Create(17.0),
                    guild: PlantGuild.SubalpineConifer,
                    yearsSinceDeath: WorldYears.Years(16.0), maxSnagLifeYears: WorldYears.Years(25.0),
                    rootAnchorageFrac: Fraction.Of(0.35),
                    gustSpeedMps: ridgeCalmWind.SpeedMps,
                    dtYears: WorldYears.Years(1.0 / 365.0)))
                calmToppled++;
        }
        Assert.Equal(0, calmToppled);
        Assert.True(chinookToppled >= 20,
            $"Expected Chinook ridge gusts ({ridgeChinookWind.SpeedMps}) to trigger substantial Gardiner windthrow/snag-fall, got {chinookToppled}/64.");
    }

    [Fact]
    public void SpatialStormAdvection_OrographicContrastAndThunderCountdown()
    {
        var storm = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(205.0),
            startHourOfDay: HourOfDay.Hours(15.0))
        {
            Override = RockiesWeatherOverride.SummerMonsoonStorm,
        };

        // 1. Spatial storm localization: upstream headwater at (0, 0) gets slammed (>= 30 mm/h)
        //    while downstream valley 6 km south at (0, +6,144 m) stays dry (< 1 mm/h).
        RockiesWeatherSample headwaterCore = storm.SampleAt(Meter.Zero, Meter.Zero, Meter.Create(3650.0), WorldTimeSeconds.Zero);
        RockiesWeatherSample dryValley = storm.SampleAt(Meter.Zero, Meter.Create(6144.0), Meter.Create(2850.0), WorldTimeSeconds.Zero);
        Assert.True(headwaterCore.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble() >= 30.0,
            $"Expected localized upstream storm core >= 30 mm/h, got {headwaterCore.PrecipRateMmPerHour}.");
        Assert.True(dryValley.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble() < 1.0,
            $"Expected downstream valley 6 km away to stay dry (< 1 mm/h), got {dryValley.PrecipRateMmPerHour}.");
        Assert.True(dryValley.CloudCoverFrac.ToDisplayDouble() < 0.45,
            $"Expected downstream valley under partly sunny sky, got cloud={dryValley.CloudCoverFrac}.");

        // Production CreateRockiesTickFrameBuilder automatically switches to spatial sampling on active storm ticks.
        WatershedTickWeatherFrameBuilder prodFrameBuilder = WatershedWeatherSamplers.CreateRockiesTickFrameBuilder(storm);
        WatershedTickWeatherFrame stormFrame = prodFrameBuilder(
            WorldTimeSeconds.Seconds(-1800.0), WorldSeconds.Seconds(3600.0), isDailyTick: false);
        WatershedWeatherForcing frameHeadwater = stormFrame.EvaluateAt(
            Meter.Zero, Meter.Zero, Meter.Create(3650.0), Fraction.Zero, Fraction.One, Fraction.Zero);
        WatershedWeatherForcing frameValley = stormFrame.EvaluateAt(
            Meter.Zero, Meter.Create(6144.0), Meter.Create(2850.0), Fraction.Zero, Fraction.One, Fraction.Zero);
        double frameHeadwaterMmPerHour = (frameHeadwater.RainRateMps.Mps() + frameHeadwater.SnowSweRateMps.Mps()).ToDisplayDouble() * 3600.0 * 1000.0;
        double frameValleyMmPerHour = (frameValley.RainRateMps.Mps() + frameValley.SnowSweRateMps.Mps()).ToDisplayDouble() * 3600.0 * 1000.0;
        Assert.True(frameHeadwaterMmPerHour >= 25.0 && frameValleyMmPerHour < 1.0,
            $"Expected production tick frame builder to resolve spatial storm contrast (headwater={frameHeadwaterMmPerHour:F1} mm/h vs valley={frameValleyMmPerHour:F2} mm/h).");

        // Spatial SampleEnvironmentAt reflects local storm core vs dry valley 6 km away.
        EnvironmentState envCore = storm.SampleEnvironmentAt(
            Meter.Zero, Meter.Zero, C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, WorldTimeSeconds.Zero);
        EnvironmentState envValley = storm.SampleEnvironmentAt(
            Meter.Zero, Meter.Create(6144.0), C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, WorldTimeSeconds.Zero);
        Assert.True(envCore.PrecipitationFrac > Fraction.Of(0.50) && envValley.PrecipitationFrac < Fraction.Of(0.05));
        Assert.True((envValley.AmbientTempC - envCore.AmbientTempC).ToDisplayDouble() >= 4.0,
            $"Expected spatial SampleEnvironmentAt to capture downdraft cold pool (valley={envValley.AmbientTempC} vs core={envCore.AmbientTempC}).");

        // 2. Smith & Barstad (2004) windward orographic enhancement (> 1.2) vs lee rain shadow (< 0.8).
        Fraction windXFrac = headwaterCore.SurfaceWindDirXFrac;
        Fraction windZFrac = headwaterCore.SurfaceWindDirZFrac;
        RockiesWeatherSample windward = storm.SampleAt(
            Meter.Zero, Meter.Zero, Meter.Create(3650.0), WorldTimeSeconds.Zero,
            Fraction.Zero, Fraction.One, Fraction.Zero,
            mesoSlopeDhDxFrac: windXFrac * Fraction.Of(0.10),
            mesoSlopeDhDzFrac: windZFrac * Fraction.Of(0.10));
        RockiesWeatherSample leeward = storm.SampleAt(
            Meter.Zero, Meter.Zero, Meter.Create(3650.0), WorldTimeSeconds.Zero,
            Fraction.Zero, Fraction.One, Fraction.Zero,
            mesoSlopeDhDxFrac: -windXFrac * Fraction.Of(0.10),
            mesoSlopeDhDzFrac: -windZFrac * Fraction.Of(0.10));
        Assert.True(windward.OrographicMultiplierFrac.ToDisplayDouble() > 1.20,
            $"Expected windward M_oro > 1.20, got {windward.OrographicMultiplierFrac}.");
        Assert.True(leeward.OrographicMultiplierFrac.ToDisplayDouble() < 0.80,
            $"Expected lee rain-shadow M_oro < 0.80, got {leeward.OrographicMultiplierFrac}.");
        Assert.True(windward.PrecipRateMmPerHour > leeward.PrecipRateMmPerHour * Fraction.Of(1.6));

        // 3. Ideal-gas acoustic thunder countdown (dt = d / c_s) shrinks monotonically as the advected cell approaches.
        double speedOfSoundMps = RockiesWeatherModel.ComputeSpeedOfSoundMps(headwaterCore.AirTempC).Mps().ToDisplayDouble();
        Assert.InRange(speedOfSoundMps, 325.0, 345.0);
        double[] approachMinutes = { -18.0, -12.0, -6.0, -2.0 };
        double prevDelaySeconds = double.MaxValue;
        Span<ConvectiveCloudCellInfo> nearestBuffer = stackalloc ConvectiveCloudCellInfo[1];
        for (int i = 0; i < approachMinutes.Length; i++)
        {
            WorldTimeSeconds tApproach = WorldTimeSeconds.Seconds(approachMinutes[i] * 60.0);
            Assert.Equal(1, storm.FillActiveConvectiveCells(Meter.Zero, Meter.Zero, tApproach, nearestBuffer));
            double cxMeters = nearestBuffer[0].CenterXMeters.Meters().ToDisplayDouble();
            double czMeters = nearestBuffer[0].CenterZMeters.Meters().ToDisplayDouble();
            double distanceMeters = Math.Sqrt(cxMeters * cxMeters + czMeters * czMeters);
            TempC localTempC = storm.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, tApproach).AirTempC;
            double delaySeconds = RockiesWeatherModel.ComputeThunderDelaySeconds(Meter.Create(distanceMeters), localTempC).Seconds().ToDisplayDouble();
            Assert.True(delaySeconds < prevDelaySeconds - 2.0,
                $"Expected monotonically shrinking thunder delay as storm approaches: step {i} delay={delaySeconds:F2} s vs prev={prevDelaySeconds:F2} s.");
            prevDelaySeconds = delaySeconds;
        }
    }

    [Fact]
    public void NaturalSummerMonsoonTracks_AreTiledAcrossDistantRegionsWithoutOriginAnchoring()
    {
        var summer = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(195.0),
            startHourOfDay: HourOfDay.Hours(15.0));

        (Meter ProbeX, Meter ProbeZ)[] farRegions =
        {
            (Meter.Zero, Meter.Zero),
            (Meter.Create(18_000.0), Meter.Create(-14_000.0)),
            (Meter.Create(-24_000.0), Meter.Create(21_000.0)),
        };

        var cells = new ConvectiveCloudCellInfo[6];
        int regionsWithMonsoonCells = 0;
        var uniqueNearestCenters = new HashSet<(int CellXKm, int CellZKm)>();
        foreach ((Meter px, Meter pz) in farRegions)
        {
            bool sawCellInRegion = false;
            for (int day = 0; day < 25; day++)
            {
                WorldTimeSeconds t = WorldTimeSeconds.FromDays(day);
                int count = summer.FillActiveConvectiveCells(px, pz, t, cells);
                if (count > 0)
                {
                    sawCellInRegion = true;
                    double dxMeters = (cells[0].CenterXMeters - px).Meters().ToDisplayDouble();
                    double dzMeters = (cells[0].CenterZMeters - pz).Meters().ToDisplayDouble();
                    Assert.True(Math.Sqrt(dxMeters * dxMeters + dzMeters * dzMeters) <= 35_000.0 + 1e-3);
                    uniqueNearestCenters.Add((
                        (int)Math.Round(cells[0].CenterXMeters.Meters().ToDisplayDouble() / 1000.0),
                        (int)Math.Round(cells[0].CenterZMeters.Meters().ToDisplayDouble() / 1000.0)));
                }
            }
            if (sawCellInRegion)
                regionsWithMonsoonCells++;
        }

        Assert.Equal(farRegions.Length, regionsWithMonsoonCells);
        Assert.True(uniqueNearestCenters.Count >= 6,
            $"Expected unanchored monsoon storm cells distributed across distant regions & days, got only {uniqueNearestCenters.Count} distinct centers.");
    }
}
