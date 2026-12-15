using System;
using System.Collections.Generic;

namespace MikeSurvival.Model.Tests;

public sealed class SnowTrackFieldTests
{
    private static readonly Meter C1ElevMeters = Meter.Create(3022.0);

    [Fact]
    public void Step_FreshSnowfallInfill_PreservesPrintsLongerUnderLivingConiferThanOpenOrDeadSnag()
    {
        var terrain = TestTerrainCache.CreateWithCachedStageB(2026);
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(20.0),
            startHourOfDay: HourOfDay.Hours(14.0));
        weather.Override = RockiesWeatherOverride.WinterSnowstorm; // calm 0 m/s wind, 3.8-5.0 mm/h snow SWE

        var cells = new WorldCellStore();
        Meter treeX = Meter.Create(24.0);
        Meter treeZ = Meter.Create(24.0);
        Meter snagX = Meter.Create(40.0);
        Meter snagZ = Meter.Create(24.0);
        Meter openX = Meter.Create(8.0);
        Meter openZ = Meter.Create(8.0);

        CellCoord treeCellCoord = CellCoord.FromWorld(treeX, treeZ);
        var cell = new CellState(treeCellCoord, CellDetailLevel.Procedural);
        cell.Features.Add(new WorldFeature
        {
            Id = "canopy-spruce",
            Kind = FeatureKind.ConiferTree,
            XMeters = treeX,
            ZMeters = treeZ,
            HeightMeters = Meter.Create(16.0),
            ScaleFrac = Fraction.One,
            DeadnessFrac = Fraction.Zero,
        });
        cell.Features.Add(new WorldFeature
        {
            Id = "dead-snag",
            Kind = FeatureKind.ConiferTree,
            XMeters = snagX,
            ZMeters = snagZ,
            HeightMeters = Meter.Create(16.0),
            ScaleFrac = Fraction.One,
            DeadnessFrac = Fraction.One,
        });
        cells.Commit(cell);

        var field = new SnowTrackField();
        var support = new SnowSupportSample(
            Meter.Create(0.60), PressureKpa.Kpa(35.0), Meter.Create(0.18), TerrainMultiplier.Fraction(Fraction.Of(2.7)), Fraction.Zero);
        field.StampFootstep(openX, openZ, AngleRad.Zero, false, support, DensityKgPerM3.KgPerM3(260.0), WorldSeconds.Zero);
        field.StampFootstep(treeX + Meter.Create(0.5), treeZ, AngleRad.Zero, true, support, DensityKgPerM3.KgPerM3(260.0), WorldSeconds.Zero);
        field.StampFootstep(snagX + Meter.Create(0.5), snagZ, AngleRad.Zero, true, support, DensityKgPerM3.KgPerM3(260.0), WorldSeconds.Zero);

        // 2 hours of calm heavy snowfall: living canopy preserves print vs both open clearing and leafless dead snag.
        field.Step(Second.Create(2.0 * 3600.0), terrain, weather, cells);

        var openStamps = new List<SnowTrackStamp>();
        var canopyStamps = new List<SnowTrackStamp>();
        var snagStamps = new List<SnowTrackStamp>();
        field.CopyNearby(openX, openZ, Meter.Create(2.0), openStamps);
        field.CopyNearby(treeX, treeZ, Meter.Create(2.0), canopyStamps);
        field.CopyNearby(snagX, snagZ, Meter.Create(2.0), snagStamps);

        Assert.Single(canopyStamps);
        double openDepth = openStamps.Count > 0 ? openStamps[0].DepthMeters.Meters().ToDisplayDouble() : 0.0;
        double canopyDepth = canopyStamps[0].DepthMeters.Meters().ToDisplayDouble();
        double snagDepth = snagStamps.Count > 0 ? snagStamps[0].DepthMeters.Meters().ToDisplayDouble() : 0.0;
        Assert.True(canopyDepth > openDepth + 0.03,
            $"Expected living conifer print ({canopyDepth:F3} m) deeper than open clearing ({openDepth:F3} m).");
        Assert.True(canopyDepth > snagDepth + 0.03,
            $"Expected living conifer print ({canopyDepth:F3} m) deeper than dead-snag print ({snagDepth:F3} m).");
        Assert.True(canopyDepth < 0.18, "Canopy print should still partially fill from throughfall.");
    }

    [Fact]
    public void Step_WindDriftInfill_IsZeroBelowSaltationThreshold_AndFillsRapidlyInBlizzard()
    {
        var terrain = TestTerrainCache.CreateWithCachedStageB(42);
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(20.0),
            startHourOfDay: HourOfDay.Hours(2.0));

        // Sub-threshold freezing night (no precip, low wind ~2.5 m/s < ~6.5 m/s threshold): exact zero drift infill.
        weather.Override = RockiesWeatherOverride.FreezingNight;
        var calmField = new SnowTrackField();
        var support = new SnowSupportSample(
            Meter.Create(0.60), PressureKpa.Kpa(40.0), Meter.Create(0.15), TerrainMultiplier.Fraction(Fraction.Of(2.5)), Fraction.Zero);
        calmField.StampFootstep(Meter.Zero, Meter.Zero, AngleRad.Zero, false, support, DensityKgPerM3.KgPerM3(260.0), WorldSeconds.Zero);

        calmField.Step(Second.Create(1800.0), terrain, weather, cells: null);
        var calmStamps = new List<SnowTrackStamp>();
        calmField.CopyNearby(Meter.Zero, Meter.Zero, Meter.Create(2.0), calmStamps);
        Assert.Single(calmStamps);
        // Zero snowfall, zero drift, zero melt -> depth is preserved identically (only Kelvin rounding softens edges).
        Assert.Equal(0.15, calmStamps[0].DepthMeters.Meters().ToDisplayDouble(), 5);

        // Exposed AlpineBlizzard: rapid wind-drift cavity trapping erases a 15 cm footprint within ~25-35 min.
        weather.Override = RockiesWeatherOverride.AlpineBlizzard;
        var blizzardField = new SnowTrackField();
        blizzardField.StampFootstep(Meter.Zero, Meter.Zero, AngleRad.Zero, false, support, DensityKgPerM3.KgPerM3(260.0), WorldSeconds.Zero);

        blizzardField.Step(Second.Create(35.0 * 60.0), terrain, weather, cells: null);
        var blizStamps = new List<SnowTrackStamp>();
        blizzardField.CopyNearby(Meter.Zero, Meter.Zero, Meter.Create(2.0), blizStamps);
        double remainingDepth = blizStamps.Count > 0 ? blizStamps[0].DepthMeters.Meters().ToDisplayDouble() : 0.0;
        Assert.True(remainingDepth < 0.04,
            $"Expected AlpineBlizzard wind drift + snow to nearly/fully erase 15 cm footprint in 35 min, got {remainingDepth:F3} m.");
    }

    [Fact]
    public void Step_MeltAblation_ShrinksExposedRimFasterAndErasesWhenSnowMeltsBare()
    {
        var terrain = TestTerrainCache.CreateWithCachedStageB(77);
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(100.0),
            startHourOfDay: HourOfDay.Hours(13.0));
        weather.Override = RockiesWeatherOverride.ClearWarm;

        var field = new SnowTrackField();
        var support = new SnowSupportSample(
            Meter.Create(0.50), PressureKpa.Kpa(30.0), Meter.Create(0.20), TerrainMultiplier.Fraction(Fraction.Of(2.9)), Fraction.Zero);
        field.StampFootstep(Meter.Zero, Meter.Zero, AngleRad.Zero, false, support, DensityKgPerM3.KgPerM3(400.0), WorldSeconds.Zero);

        var before = new List<SnowTrackStamp>();
        field.CopyNearby(Meter.Zero, Meter.Zero, Meter.Create(2.0), before);
        double rimBefore = before[0].WallRimHeightMeters.Meters().ToDisplayDouble();
        double depthBefore = before[0].DepthMeters.Meters().ToDisplayDouble();

        field.Step(Second.Create(3600.0), terrain, weather, cells: null);
        var after = new List<SnowTrackStamp>();
        field.CopyNearby(Meter.Zero, Meter.Zero, Meter.Create(2.0), after);
        Assert.Single(after);

        double rimLossFrac = (rimBefore - after[0].WallRimHeightMeters.Meters().ToDisplayDouble()) / rimBefore;
        double depthLossFrac = (depthBefore - after[0].DepthMeters.Meters().ToDisplayDouble()) / depthBefore;
        Assert.True(rimLossFrac > depthLossFrac,
            $"Expected exposed rim fractional melt loss ({rimLossFrac:F3}) > cavity depth loss ({depthLossFrac:F3}).");
        Assert.True(after[0].EdgeSharpnessFrac < Fraction.Of(0.6));

        // Summer bare ground (0 m snowpack) erases the track immediately on Step.
        weather.Reset(startDayOfYear: Fraction.Of(215.0), startHourOfDay: HourOfDay.Hours(14.0));
        weather.Override = RockiesWeatherOverride.ClearWarm;
        field.Step(Second.Create(60.0), terrain, weather, cells: null);
        Assert.Equal(0, field.ActiveTrackCount);
    }

    [Fact]
    public void Step_KelvinCurvatureRounding_SoftensFasterNearFreezingThanDeepCold()
    {
        var terrain = TestTerrainCache.CreateWithCachedStageB(99);
        var support = new SnowSupportSample(
            Meter.Create(0.60), PressureKpa.Kpa(45.0), Meter.Create(0.14), TerrainMultiplier.Fraction(Fraction.Of(2.4)), Fraction.Zero);

        var mildField = new SnowTrackField();
        var coldField = new SnowTrackField();
        mildField.StampFootstep(Meter.Zero, Meter.Zero, AngleRad.Zero, false, support, DensityKgPerM3.KgPerM3(280.0), WorldSeconds.Zero);
        coldField.StampFootstep(Meter.Zero, Meter.Zero, AngleRad.Zero, false, support, DensityKgPerM3.KgPerM3(280.0), WorldSeconds.Zero);

        // Both under FreezingNight (0 precip, 2.5 m/s sub-threshold wind), using two base elevations to separate sub-freezing temperatures cleanly.
        var warmNight = new RockiesWeatherModel(seed: 42, baseElevAslMeters: Meter.Create(3300.0), startDayOfYear: Fraction.Of(30.0), startHourOfDay: HourOfDay.Hours(2.0));
        warmNight.Override = RockiesWeatherOverride.FreezingNight;
        var frigidNight = new RockiesWeatherModel(seed: 42, baseElevAslMeters: Meter.Create(1800.0), startDayOfYear: Fraction.Of(30.0), startHourOfDay: HourOfDay.Hours(2.0));
        frigidNight.Override = RockiesWeatherOverride.FreezingNight;

        Meter elevAsl = terrain.Geology.SampleEffectiveAslMeters(terrain.ElevationAt(Meter.Zero, Meter.Zero));
        double tA = warmNight.SampleAirTempC(elevAsl).Celsius().ToDisplayDouble();
        double tB = frigidNight.SampleAirTempC(elevAsl).Celsius().ToDisplayDouble();
        RockiesWeatherModel warmerFreezing = tA > tB ? warmNight : frigidNight;
        RockiesWeatherModel colderFreezing = tA > tB ? frigidNight : warmNight;

        double warmerC = warmerFreezing.SampleAirTempC(elevAsl).Celsius().ToDisplayDouble();
        double colderC = colderFreezing.SampleAirTempC(elevAsl).Celsius().ToDisplayDouble();
        Assert.True(warmerC < 0.0, $"Expected sub-freezing temp, got {warmerC:F2} C.");
        Assert.True(warmerC > colderC + 5.0, $"Expected > 5 C separation ({warmerC:F2} vs {colderC:F2} C).");

        mildField.Step(Second.Create(12.0 * 3600.0), terrain, warmerFreezing, cells: null);
        coldField.Step(Second.Create(12.0 * 3600.0), terrain, colderFreezing, cells: null);

        var mildStamps = new List<SnowTrackStamp>();
        var coldStamps = new List<SnowTrackStamp>();
        mildField.CopyNearby(Meter.Zero, Meter.Zero, Meter.Create(2.0), mildStamps);
        coldField.CopyNearby(Meter.Zero, Meter.Zero, Meter.Create(2.0), coldStamps);

        Assert.Single(mildStamps);
        Assert.Single(coldStamps);
        Assert.True(mildStamps[0].EdgeSharpnessFrac < coldStamps[0].EdgeSharpnessFrac,
            $"Expected warmer sub-freezing sharpness ({mildStamps[0].EdgeSharpnessFrac}) < deep-cold sharpness ({coldStamps[0].EdgeSharpnessFrac}).");
    }

    [Fact]
    public void Step_PreservesDeepPostholeInLeeDrift_WithoutTruncatingToFlatBaseSwe()
    {
        var terrain = TestTerrainCache.CreateWithCachedStageB(2026);
        // Early-winter snowpack (DOY 325) has moderate flat base depth (< 0.65 m) so a 1.45x lee-drift
        // posthole sits cleanly below the 1.10 m human hip-sinkage cap.
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(325.0),
            startHourOfDay: HourOfDay.Hours(2.0));
        weather.Override = RockiesWeatherOverride.FreezingNight; // calm sub-freezing night, 0 precip, 0 melt

        Meter localElev = terrain.ElevationAt(Meter.Zero, Meter.Zero);
        Meter elevAsl = terrain.Geology.SampleEffectiveAslMeters(localElev);
        double flatBaseDepthM = MicroShelterField.ComputeSnowDepthFromSweMeters(
            weather, elevAsl, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        Assert.True(flatBaseDepthM > 0.10, $"Expected winter snowpack, got {flatBaseDepthM:F3} m.");

        // Posthole stamped in a 1.8x lee snowdrift deeper than flat base SWE.
        double driftSnowDepthM = flatBaseDepthM * 1.8;
        double postholeDepthM = flatBaseDepthM * 1.45;
        var driftSupport = new SnowSupportSample(
            Meter.Create(driftSnowDepthM), PressureKpa.Kpa(12.0), Meter.Create(postholeDepthM),
            TerrainMultiplier.Fraction(Fraction.Of(4.2)), Fraction.Of(0.8));

        var field = new SnowTrackField();
        field.StampFootstep(Meter.Zero, Meter.Zero, AngleRad.Zero, false, driftSupport, DensityKgPerM3.KgPerM3(240.0), WorldSeconds.Zero);

        // First 2 s Step must preserve the lee-drift posthole depth rather than truncating to flatBaseDepthM.
        field.Step(Second.Create(2.0), terrain, weather, cells: null);
        var stamps = new List<SnowTrackStamp>();
        field.CopyNearby(Meter.Zero, Meter.Zero, Meter.Create(2.0), stamps);
        Assert.Single(stamps);
        Assert.True(stamps[0].DepthMeters.Meters().ToDisplayDouble() > flatBaseDepthM * 1.35,
            $"Expected lee-drift posthole ({stamps[0].DepthMeters}) to remain deeper than flat base snow ({flatBaseDepthM:F3} m).");

        // Still erases cleanly when snowpack melts bare in summer.
        weather.Reset(startDayOfYear: Fraction.Of(215.0), startHourOfDay: HourOfDay.Hours(14.0));
        weather.Override = RockiesWeatherOverride.ClearWarm;
        field.Step(Second.Create(2.0), terrain, weather, cells: null);
        Assert.Equal(0, field.ActiveTrackCount);
    }

    [Fact]
    public void TerrainWorld_DeepPostholing_ProducesDeterministicIrregularGaitAndDepthVariation()
    {
        static List<SnowTrackStamp> RunDeepPostholeWalk()
        {
            var terrain = TestTerrainCache.CreateWithCachedStageB(20260412);
            // Start on dry meadow ground (100, 0) clear of the origin rill on the L2=18 m hydrology lattice.
            var world = new TerrainWorld(terrain, new BodyState(),
                new TerrainWorldState { PositionXMeters = Meter.Create(100.0), PositionZMeters = Meter.Zero },
                new WorldClock(HourOfDay.Hours(11.0)), WorldSeconds.Seconds(0.25))
            {
                UseDynamicWeather = true,
            };
            world.Weather.Reset(startDayOfYear: Fraction.Of(85.0), startHourOfDay: HourOfDay.Hours(12.0));
            world.Weather.Override = RockiesWeatherOverride.WinterSnowstorm;
            world.SyncDynamicEnvironment();

            // Heavy pack induces > 0.20 m sinkage across the walk for clear postholing instability.
            world.SetMovement(
                SpeedMps.Mps(Fraction.Of(1.2)),
                Fraction.One,
                Fraction.Zero,
                LoadKg.Zero,
                LoadKg.Kg(Fraction.Of(30.0)));
            world.Advance(Second.Create(35.0));

            Assert.True(world.CurrentSnowSupport.BootSinkageMeters > Meter.Create(0.16),
                $"Expected deep postholing sinkage > 0.16 m, got {world.CurrentSnowSupport.BootSinkageMeters}.");

            var list = new List<SnowTrackStamp>();
            world.SnowTracks.CopyNearby(world.State.PositionXMeters, world.State.PositionZMeters, Meter.Create(40.0), list);
            list.Sort((a, b) => a.XMeters.Meters().ToDisplayDouble().CompareTo(b.XMeters.Meters().ToDisplayDouble()));
            return list;
        }

        List<SnowTrackStamp> runA = RunDeepPostholeWalk();
        List<SnowTrackStamp> runB = RunDeepPostholeWalk();

        Assert.True(runA.Count >= 8, $"Expected >= 8 posthole footsteps, got {runA.Count}.");
        Assert.Equal(runA.Count, runB.Count);

        const double baseYaw = -Math.PI * 0.5;
        double minStepDx = double.MaxValue;
        double maxStepDx = double.MinValue;
        double minDepth = double.MaxValue;
        double maxDepth = double.MinValue;
        double maxAbsLateralDev = 0.0;
        double maxYawDev = 0.0;

        for (int i = 0; i < runA.Count; i++)
        {
            SnowTrackStamp a = runA[i];
            SnowTrackStamp b = runB[i];
            Assert.Equal(a.XMeters, b.XMeters);
            Assert.Equal(a.ZMeters, b.ZMeters);
            Assert.Equal(a.YawRadians, b.YawRadians);
            Assert.Equal(a.DepthMeters, b.DepthMeters);
            Assert.Equal(a.IsRightFoot, b.IsRightFoot);

            double yawDev = Math.Abs(a.YawRadians.Radians().ToDisplayDouble() - baseYaw);
            Assert.True(yawDev <= 0.26 + 1e-6, $"Yaw splay {yawDev:F4} rad exceeded 0.26 rad ceiling.");
            if (yawDev > maxYawDev) maxYawDev = yawDev;

            double expectedBaseZ = a.IsRightFoot ? 0.11 : -0.11;
            double latDev = Math.Abs(a.ZMeters.Meters().ToDisplayDouble() - expectedBaseZ);
            Assert.True(latDev <= 0.065 + 1e-6, $"Lateral stance wobble {latDev:F4} m exceeded 0.065 m ceiling.");
            if (latDev > maxAbsLateralDev) maxAbsLateralDev = latDev;

            double depth = a.DepthMeters.Meters().ToDisplayDouble();
            if (depth < minDepth) minDepth = depth;
            if (depth > maxDepth) maxDepth = depth;

            if (i > 0)
            {
                double dx = a.XMeters.Meters().ToDisplayDouble() - runA[i - 1].XMeters.Meters().ToDisplayDouble();
                if (dx < minStepDx) minStepDx = dx;
                if (dx > maxStepDx) maxStepDx = dx;
            }
        }

        Assert.True(maxYawDev > 0.01, $"Expected non-zero boot yaw splay during postholing, max was {maxYawDev:F4} rad.");
        Assert.True(maxAbsLateralDev > 0.005, $"Expected non-zero lateral wobble during postholing, max was {maxAbsLateralDev:F4} m.");
        Assert.True(maxStepDx - minStepDx > 0.02, $"Expected irregular stride spacing, min={minStepDx:F3} m max={maxStepDx:F3} m.");
        Assert.True(maxDepth - minDepth > 0.005, $"Expected uneven crust-failure depth modulation, min={minDepth:F3} m max={maxDepth:F3} m.");
    }

    [Fact]
    public void TerrainWorld_ShallowSnowBelowTwelveCmSinkage_KeepsSteadyRegularStridesAndAlignedYaw()
    {
        var terrain = TestTerrainCache.CreateWithCachedStageB(20260412);
        // Start on dry meadow ground (100, 0) clear of the origin rill on the L2=18 m hydrology lattice.
        var world = new TerrainWorld(terrain, new BodyState(),
            new TerrainWorldState { PositionXMeters = Meter.Create(100.0), PositionZMeters = Meter.Zero },
            new WorldClock(HourOfDay.Hours(2.0)), WorldSeconds.Seconds(0.25))
        {
            UseDynamicWeather = true,
        };
        // Ripe frozen spring crust at night (high bulk density, springMeltFrac = 0): sinkage <= 0.12 m, >= 0.005 m.
        // Locate a dry ground point along z = 0 where late-spring snowpack sits in the firm crust band.
        world.Weather.Reset(startDayOfYear: Fraction.Of(95.0), startHourOfDay: HourOfDay.Hours(2.0));
        world.Weather.Override = RockiesWeatherOverride.FreezingNight;
        bool foundCrust = false;
        for (double sx = 100.0; sx <= 2500.0 && !foundCrust; sx += 100.0)
        {
            world.State.PositionXMeters = Meter.Create(sx);
            world.State.PositionZMeters = Meter.Zero;
            world.SyncDynamicEnvironment();
            double s = world.CurrentSnowSupport.BootSinkageMeters.Meters().ToDisplayDouble();
            if (s >= 0.005 && s <= 0.12)
                foundCrust = true;
        }
        if (!foundCrust)
            world.SyncDynamicEnvironment();

        double initSinkage = world.CurrentSnowSupport.BootSinkageMeters.Meters().ToDisplayDouble();
        Assert.InRange(initSinkage, 0.005, 0.12);

        world.SetMovement(SpeedMps.Mps(Fraction.Of(1.2)), Fraction.One, Fraction.Zero, LoadKg.Zero, LoadKg.Zero);
        world.Advance(Second.Create(10.0));

        var stamps = new List<SnowTrackStamp>();
        world.SnowTracks.CopyNearby(world.State.PositionXMeters, world.State.PositionZMeters, Meter.Create(25.0), stamps);
        stamps.Sort((a, b) => a.XMeters.Meters().ToDisplayDouble().CompareTo(b.XMeters.Meters().ToDisplayDouble()));
        Assert.True(stamps.Count >= 6, $"Expected >= 6 firm-snow footprints, got {stamps.Count}.");

        const double baseYaw = -Math.PI * 0.5;
        double? firstStride = null;
        for (int i = 0; i < stamps.Count; i++)
        {
            SnowTrackStamp s = stamps[i];
            Assert.Equal(baseYaw, s.YawRadians.Radians().ToDisplayDouble(), 5);
            double expectedZ = s.IsRightFoot ? 0.11 : -0.11;
            Assert.Equal(expectedZ, s.ZMeters.Meters().ToDisplayDouble(), 5);
            if (i > 0)
            {
                double dx = s.XMeters.Meters().ToDisplayDouble() - stamps[i - 1].XMeters.Meters().ToDisplayDouble();
                firstStride ??= dx;
                Assert.Equal(firstStride.Value, dx, 3);
            }
        }
    }

    [Fact]
    public void TerrainWorld_WalkingOnBrokenTrail_MovesFasterThanOnVirginDeepSnow()
    {
        var terrain = TestTerrainCache.CreateWithCachedStageB(42);
        SpeedMps askPace = SpeedMps.Mps(Fraction.Of(1.4));

        // Pick a gentle high-montane corridor with deep winter snow so virgin postholing vs broken trail is cleanly isolated.
        double startX = 0.0, startZ = 0.0;
        var probe = new TerrainWorld(terrain) { UseDynamicWeather = true };
        probe.Weather.Reset(startDayOfYear: Fraction.Of(20.0), startHourOfDay: HourOfDay.Hours(12.0));
        probe.Weather.Override = RockiesWeatherOverride.WinterSnowstorm;
        bool foundSite = false;
        for (int gz = -2000; gz <= 2000 && !foundSite; gz += 200)
        {
            for (int gx = -2000; gx <= 2000 && !foundSite; gx += 200)
            {
                double grade = Math.Abs(terrain.GradeAlong(Meter.Create(gx), Meter.Create(gz), Fraction.One, Fraction.Zero).Percent().ToDisplayDouble());
                if (grade > 6.0) continue;
                probe.State.PositionXMeters = Meter.Create(gx);
                probe.State.PositionZMeters = Meter.Create(gz);
                probe.SyncDynamicEnvironment();
                if (probe.CurrentSnowSupport.BootSinkageMeters.Meters().ToDisplayDouble() >= 0.25)
                {
                    startX = gx;
                    startZ = gz;
                    foundSite = true;
                }
            }
        }
        Assert.True(foundSite, "Expected a gentle deep-snow corridor on seed 42.");

        var virginWorld = new TerrainWorld(
            terrain,
            new BodyState(),
            new TerrainWorldState { PositionXMeters = Meter.Create(startX), PositionZMeters = Meter.Create(startZ) },
            new WorldClock(HourOfDay.Hours(12.0)),
            WorldSeconds.Seconds(0.25))
        { UseDynamicWeather = true };
        virginWorld.Weather.Reset(startDayOfYear: Fraction.Of(20.0), startHourOfDay: HourOfDay.Hours(12.0));
        virginWorld.Weather.Override = RockiesWeatherOverride.WinterSnowstorm;
        virginWorld.SyncDynamicEnvironment();
        virginWorld.SetMovement(askPace, Fraction.One, Fraction.Zero, LoadKg.Zero, LoadKg.Zero);
        virginWorld.Advance(Second.Create(20.0));
        double virginOdomM = virginWorld.State.OdometerMeters.Meters().ToDisplayDouble();

        var trailWorld = new TerrainWorld(
            terrain,
            new BodyState(),
            new TerrainWorldState { PositionXMeters = Meter.Create(startX), PositionZMeters = Meter.Create(startZ) },
            new WorldClock(HourOfDay.Hours(12.0)),
            WorldSeconds.Seconds(0.25))
        { UseDynamicWeather = true };
        trailWorld.Weather.Reset(startDayOfYear: Fraction.Of(20.0), startHourOfDay: HourOfDay.Hours(12.0));
        trailWorld.Weather.Override = RockiesWeatherOverride.WinterSnowstorm;
        trailWorld.SyncDynamicEnvironment();
        // Pre-break a continuous 30 cm posthole trail along +X.
        var trailSupport = new SnowSupportSample(
            Meter.Create(0.65), PressureKpa.Kpa(15.0), Meter.Create(0.30),
            SnowpackPhysics.ComputeSnowTerrainMultiplier(Meter.Create(0.30)), Fraction.Zero);
        for (double x = startX; x <= startX + 25.0; x += 0.25)
        {
            trailWorld.SnowTracks.StampFootstep(
                Meter.Create(x), Meter.Create(startZ), AngleRad.Zero, ((int)((x - startX) * 4) & 1) == 1,
                trailSupport, DensityKgPerM3.KgPerM3(250.0), WorldSeconds.Zero);
        }
        trailWorld.SetMovement(askPace, Fraction.One, Fraction.Zero, LoadKg.Zero, LoadKg.Zero);
        trailWorld.Advance(Second.Create(20.0));
        double trailOdomM = trailWorld.State.OdometerMeters.Meters().ToDisplayDouble();

        Assert.True(trailOdomM > virginOdomM * 1.25,
            $"Expected broken-trail 20 s distance ({trailOdomM:F2} m) clearly faster than virgin deep snow ({virginOdomM:F2} m).");
    }
}
