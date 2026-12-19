using System;
using System.Collections.Generic;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class SnowTrackFieldTests
{
    private const double EastHeadingYawRad = -Math.PI * 0.5;

    private static TerrainWorld CreateWinterTerrainWorld(
        TerrainField terrain,
        Meter startXMeters,
        Meter startZMeters,
        double startDayOfYear,
        double startHourOfDay,
        RockiesWeatherOverride weatherOverride)
    {
        var world = new TerrainWorld(
            terrain,
            startXMeters,
            startZMeters,
            new WorldClock(HourOfDay.Hours(startHourOfDay)),
            WorldSeconds.Seconds(0.25))
        {
            UseDynamicWeather = true,
        };
        world.Weather.Reset(startDayOfYear: Fraction.Of(startDayOfYear), startHourOfDay: HourOfDay.Hours(startHourOfDay));
        world.Weather.Override = weatherOverride;
        return world;
    }

    private static List<SnowTrackStamp> CopyTracksSortedByX(
        SnowTrackField tracks, Meter centerXMeters, Meter centerZMeters, Meter radiusMeters)
    {
        var list = new List<SnowTrackStamp>();
        tracks.CopyNearby(centerXMeters, centerZMeters, radiusMeters, list);
        list.Sort((a, b) => a.XMeters.Meters().ToDisplayDouble().CompareTo(b.XMeters.Meters().ToDisplayDouble()));
        return list;
    }

    [Fact]
    public void Step_FreshSnowfallInfill_PreservesPrintsLongerUnderLivingConiferThanOpenOrDeadSnag()
    {
        using TerrainField terrain = TestTerrainCache.CreateWithCachedStageB(42);
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: RockiesWeatherModel.DefaultBaseElevAslMeters,
            startDayOfYear: Fraction.Of(20.0),
            startHourOfDay: HourOfDay.Hours(14.0))
        {
            Override = RockiesWeatherOverride.WinterSnowstorm, // calm 0 m/s wind, 3.8-5.0 mm/h snow SWE
        };

        var cells = new WorldCellStore();
        Meter treeXMeters = Meter.Create(24.0);
        Meter treeZMeters = Meter.Create(24.0);
        Meter snagXMeters = Meter.Create(-10.0); // Inside centered cell (0, 0) [-27, +27) alongside tree and open clearing
        Meter snagZMeters = Meter.Create(24.0);
        Meter openXMeters = Meter.Create(8.0);
        Meter openZMeters = Meter.Create(8.0);

        CellCoord cellCoord = CellCoord.FromWorld(treeXMeters, treeZMeters);
        Assert.Equal(cellCoord, CellCoord.FromWorld(snagXMeters, snagZMeters));
        Assert.Equal(cellCoord, CellCoord.FromWorld(openXMeters, openZMeters));

        var cell = new CellState(cellCoord);
        cell.AddFeature(new WorldFeature
        {
            Id = "canopy-spruce",
            Kind = FeatureKind.ConiferTree,
            XMeters = treeXMeters,
            ZMeters = treeZMeters,
            HeightMeters = Meter.Create(16.0),
            ScaleFrac = Fraction.One,
            DeadnessFrac = Fraction.Zero,
        });
        cell.AddFeature(new WorldFeature
        {
            Id = "dead-snag",
            Kind = FeatureKind.ConiferTree,
            XMeters = snagXMeters,
            ZMeters = snagZMeters,
            HeightMeters = Meter.Create(16.0),
            ScaleFrac = Fraction.One,
            DeadnessFrac = Fraction.One,
        });
        cells.Commit(cell);

        var field = new SnowTrackField();
        DensityKgPerM3 snowDensity = DensityKgPerM3.KgPerM3(260.0);
        var support = new SnowSupportSample(
            Meter.Create(0.60), snowDensity, PressureKpa.Kpa(35.0), Meter.Create(0.18),
            TerrainMultiplier.Factor(2.7), Fraction.Zero);
        field.StampFootstep(openXMeters, openZMeters, AngleRad.Zero, false, support, snowDensity, WorldSeconds.Zero);
        field.StampFootstep(treeXMeters + Meter.Create(0.5), treeZMeters, AngleRad.Zero, true, support, snowDensity, WorldSeconds.Zero);
        field.StampFootstep(snagXMeters + Meter.Create(0.5), snagZMeters, AngleRad.Zero, true, support, snowDensity, WorldSeconds.Zero);

        // 2 hours of calm heavy snowfall: living canopy preserves print vs both open clearing and leafless dead snag.
        field.Step(Second.Create(2.0 * 3600.0), terrain, weather, cells);

        var openStamps = new List<SnowTrackStamp>();
        var canopyStamps = new List<SnowTrackStamp>();
        var snagStamps = new List<SnowTrackStamp>();
        field.CopyNearby(openXMeters, openZMeters, Meter.Create(2.0), openStamps);
        field.CopyNearby(treeXMeters, treeZMeters, Meter.Create(2.0), canopyStamps);
        field.CopyNearby(snagXMeters, snagZMeters, Meter.Create(2.0), snagStamps);

        Assert.Single(canopyStamps);
        double openDepthMeters = openStamps.Count > 0 ? openStamps[0].DepthMeters.Meters().ToDisplayDouble() : 0.0;
        double canopyDepthMeters = canopyStamps[0].DepthMeters.Meters().ToDisplayDouble();
        double snagDepthMeters = snagStamps.Count > 0 ? snagStamps[0].DepthMeters.Meters().ToDisplayDouble() : 0.0;
        Assert.True(canopyDepthMeters > openDepthMeters + 0.03,
            $"Expected living conifer print ({canopyDepthMeters:F3} m) deeper than open clearing ({openDepthMeters:F3} m).");
        Assert.True(canopyDepthMeters > snagDepthMeters + 0.03,
            $"Expected living conifer print ({canopyDepthMeters:F3} m) deeper than dead-snag print ({snagDepthMeters:F3} m).");
        Assert.True(canopyDepthMeters < 0.18, "Canopy print should still partially fill from throughfall.");
    }

    [Fact]
    public void Step_WindDriftInfill_IsZeroBelowBlowingSnowThreshold_AndFillsRapidlyInBlizzard()
    {
        using TerrainField terrain = TestTerrainCache.CreateWithCachedStageB(42);
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: RockiesWeatherModel.DefaultBaseElevAslMeters,
            startDayOfYear: Fraction.Of(20.0),
            startHourOfDay: HourOfDay.Hours(2.0));

        // Sub-threshold freezing night (no precip, low wind ~2.5 m/s < ~6.5 m/s threshold): exact zero drift infill.
        weather.Override = RockiesWeatherOverride.FreezingNight;
        var calmField = new SnowTrackField();
        DensityKgPerM3 snowDensity = DensityKgPerM3.KgPerM3(260.0);
        var support = new SnowSupportSample(
            Meter.Create(0.60), snowDensity, PressureKpa.Kpa(40.0), Meter.Create(0.15),
            TerrainMultiplier.Factor(2.5), Fraction.Zero);
        calmField.StampFootstep(Meter.Zero, Meter.Zero, AngleRad.Zero, false, support, snowDensity, WorldSeconds.Zero);

        calmField.Step(Second.Create(1800.0), terrain, weather, cells: null);
        var calmStamps = new List<SnowTrackStamp>();
        calmField.CopyNearby(Meter.Zero, Meter.Zero, Meter.Create(2.0), calmStamps);
        Assert.Single(calmStamps);
        // Zero snowfall, zero drift, zero melt -> depth is preserved identically (only Kelvin rounding softens edges).
        Assert.Equal(0.15, calmStamps[0].DepthMeters.Meters().ToDisplayDouble(), 5);

        // Exposed AlpineBlizzard: rapid wind-drift cavity trapping erases a 15 cm footprint within ~25-35 min.
        weather.Override = RockiesWeatherOverride.AlpineBlizzard;
        var blizzardField = new SnowTrackField();
        blizzardField.StampFootstep(Meter.Zero, Meter.Zero, AngleRad.Zero, false, support, snowDensity, WorldSeconds.Zero);

        blizzardField.Step(Second.Create(35.0 * 60.0), terrain, weather, cells: null);
        var blizzardStamps = new List<SnowTrackStamp>();
        blizzardField.CopyNearby(Meter.Zero, Meter.Zero, Meter.Create(2.0), blizzardStamps);
        double remainingDepthMeters = blizzardStamps.Count > 0 ? blizzardStamps[0].DepthMeters.Meters().ToDisplayDouble() : 0.0;
        Assert.True(remainingDepthMeters < 0.04,
            $"Expected AlpineBlizzard wind drift + snow to nearly/fully erase 15 cm footprint in 35 min, got {remainingDepthMeters:F3} m.");
    }

    [Fact]
    public void Step_MeltAblation_ShrinksExposedRimFasterAndErasesWhenSnowMeltsBare()
    {
        using TerrainField terrain = TestTerrainCache.CreateWithCachedStageB(42);
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: RockiesWeatherModel.DefaultBaseElevAslMeters,
            startDayOfYear: Fraction.Of(100.0),
            startHourOfDay: HourOfDay.Hours(13.0))
        {
            Override = RockiesWeatherOverride.ClearWarm,
        };

        var field = new SnowTrackField();
        DensityKgPerM3 ripeDensity = DensityKgPerM3.KgPerM3(400.0);
        var support = new SnowSupportSample(
            Meter.Create(0.50), ripeDensity, PressureKpa.Kpa(30.0), Meter.Create(0.20),
            TerrainMultiplier.Factor(2.9), Fraction.Zero);
        field.StampFootstep(Meter.Zero, Meter.Zero, AngleRad.Zero, false, support, ripeDensity, WorldSeconds.Zero);

        var before = new List<SnowTrackStamp>();
        field.CopyNearby(Meter.Zero, Meter.Zero, Meter.Create(2.0), before);
        double rimBeforeMeters = before[0].RimHeightMeters.Meters().ToDisplayDouble();
        double depthBeforeMeters = before[0].DepthMeters.Meters().ToDisplayDouble();

        field.Step(Second.Create(3600.0), terrain, weather, cells: null);
        var after = new List<SnowTrackStamp>();
        field.CopyNearby(Meter.Zero, Meter.Zero, Meter.Create(2.0), after);
        Assert.Single(after);

        double rimLossFrac = (rimBeforeMeters - after[0].RimHeightMeters.Meters().ToDisplayDouble()) / rimBeforeMeters;
        double depthLossFrac = (depthBeforeMeters - after[0].DepthMeters.Meters().ToDisplayDouble()) / depthBeforeMeters;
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
        using TerrainField terrain = TestTerrainCache.CreateWithCachedStageB(42);
        DensityKgPerM3 snowDensity = DensityKgPerM3.KgPerM3(280.0);
        var support = new SnowSupportSample(
            Meter.Create(0.60), snowDensity, PressureKpa.Kpa(45.0), Meter.Create(0.14),
            TerrainMultiplier.Factor(2.4), Fraction.Zero);

        var mildField = new SnowTrackField();
        var coldField = new SnowTrackField();
        mildField.StampFootstep(Meter.Zero, Meter.Zero, AngleRad.Zero, false, support, snowDensity, WorldSeconds.Zero);
        coldField.StampFootstep(Meter.Zero, Meter.Zero, AngleRad.Zero, false, support, snowDensity, WorldSeconds.Zero);

        // Single FreezingNight model at default base elevation with two explicit sub-freezing temperature offsets.
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: RockiesWeatherModel.DefaultBaseElevAslMeters,
            startDayOfYear: Fraction.Of(30.0),
            startHourOfDay: HourOfDay.Hours(2.0))
        {
            Override = RockiesWeatherOverride.FreezingNight,
        };

        Meter elevAslMeters = terrain.Geology.SampleEffectiveAslMeters(terrain.ElevationAt(Meter.Zero, Meter.Zero));
        double baseTempC = weather.SampleAirTempC(elevAslMeters).Celsius().ToDisplayDouble();
        TempDeltaC mildTempOffsetC = TempDeltaC.DeltaC(-5.0 - baseTempC);
        TempDeltaC frigidTempOffsetC = TempDeltaC.DeltaC(-25.0 - baseTempC);

        mildField.Step(Second.Create(12.0 * 3600.0), terrain, weather, cells: null, tempOffsetC: mildTempOffsetC);
        coldField.Step(Second.Create(12.0 * 3600.0), terrain, weather, cells: null, tempOffsetC: frigidTempOffsetC);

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
        using TerrainField terrain = TestTerrainCache.CreateWithCachedStageB(42);
        // Early-winter snowpack (DOY 345) has moderate flat base depth (< 0.65 m) so a 1.45x lee-drift
        // posthole sits cleanly below the 1.10 m human hip-sinkage cap, without pinning a magic seed.
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: RockiesWeatherModel.DefaultBaseElevAslMeters,
            startDayOfYear: Fraction.Of(345.0),
            startHourOfDay: HourOfDay.Hours(2.0))
        {
            Override = RockiesWeatherOverride.FreezingNight, // calm sub-freezing night, 0 precip, 0 melt
        };

        Meter probeXMeters = Meter.Zero;
        Meter probeZMeters = Meter.Zero;
        Meter localElevMeters = terrain.ElevationAt(probeXMeters, probeZMeters);
        Meter elevAslMeters = terrain.Geology.SampleEffectiveAslMeters(localElevMeters);
        Meter flatSweMeters = weather.SampleSnowSweMeters(elevAslMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero);
        double flatBaseDepthMeters = SnowpackPhysics.ConvertSweToDepthMeters(
            flatSweMeters, weather.DayOfYear, weather.SampleAirTempC(elevAslMeters)).Meters().ToDisplayDouble();
        if (flatBaseDepthMeters <= 0.12 || flatBaseDepthMeters >= 0.65)
        {
            UnifiedWatershedPartitionResult survey = terrain.StageBCoverage.GetCanonicalSurvey(0, 0);
            if (survey.TryGetSubBasinAtL3(0, 0, out UnifiedSubBasinDescriptor? originBasin) && originBasin is not null)
            {
                foreach ((long ix, long iz) in originBasin.InteriorL3Cells)
                {
                    Meter cx = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, ix);
                    Meter cz = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, iz);
                    Meter candElev = terrain.ElevationAt(cx, cz);
                    Meter candAsl = terrain.Geology.SampleEffectiveAslMeters(candElev);
                    Meter candSwe = weather.SampleSnowSweMeters(candAsl, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero);
                    double candDepth = SnowpackPhysics.ConvertSweToDepthMeters(
                        candSwe, weather.DayOfYear, weather.SampleAirTempC(candAsl)).Meters().ToDisplayDouble();
                    if (candDepth > 0.12 && candDepth < 0.65)
                    {
                        probeXMeters = cx;
                        probeZMeters = cz;
                        flatBaseDepthMeters = candDepth;
                        break;
                    }
                }
            }
        }
        Assert.InRange(flatBaseDepthMeters, 0.10, 0.65);

        // Posthole stamped in a 1.8x lee snowdrift deeper than flat base SWE.
        double driftSnowDepthMeters = flatBaseDepthMeters * 1.8;
        double postholeDepthMeters = flatBaseDepthMeters * 1.45;
        DensityKgPerM3 driftDensity = DensityKgPerM3.KgPerM3(240.0);
        var driftSupport = new SnowSupportSample(
            Meter.Create(driftSnowDepthMeters), driftDensity, PressureKpa.Kpa(12.0), Meter.Create(postholeDepthMeters),
            TerrainMultiplier.Factor(4.2), Fraction.Of(0.8));

        var field = new SnowTrackField();
        field.StampFootstep(probeXMeters, probeZMeters, AngleRad.Zero, false, driftSupport, driftDensity, WorldSeconds.Zero);

        // First 2 s Step must preserve the lee-drift posthole depth rather than truncating to flatBaseDepthMeters.
        field.Step(Second.Create(2.0), terrain, weather, cells: null);
        var stamps = new List<SnowTrackStamp>();
        field.CopyNearby(probeXMeters, probeZMeters, Meter.Create(2.0), stamps);
        Assert.Single(stamps);
        Assert.True(stamps[0].DepthMeters.Meters().ToDisplayDouble() > flatBaseDepthMeters * 1.35,
            $"Expected lee-drift posthole ({stamps[0].DepthMeters}) to remain deeper than flat base snow ({flatBaseDepthMeters:F3} m).");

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
            using TerrainField terrain = TestTerrainCache.CreateWithCachedStageB(20260412);
            // Start on dry meadow ground (100, 0) clear of the origin rill on the L2=18 m hydrology lattice.
            using TerrainWorld world = CreateWinterTerrainWorld(
                terrain, Meter.Create(100.0), Meter.Zero,
                startDayOfYear: 85.0, startHourOfDay: 12.0,
                weatherOverride: RockiesWeatherOverride.WinterSnowstorm);
            world.SyncDynamicEnvironment();

            // Heavy pack induces > 0.20 m sinkage across the walk for clear postholing instability.
            world.SetMovement(TestValues.Mps(1.2), Fraction.One, Fraction.Zero, LoadKg.Zero, TestValues.Kg(30.0));
            world.Advance(Second.Create(35.0));

            Assert.True(world.CurrentSnowSupport.BootSinkageMeters > Meter.Create(0.16),
                $"Expected deep postholing sinkage > 0.16 m, got {world.CurrentSnowSupport.BootSinkageMeters}.");

            return CopyTracksSortedByX(
                world.SnowTracks, world.State.PositionXMeters, world.State.PositionZMeters, Meter.Create(40.0));
        }

        List<SnowTrackStamp> runA = RunDeepPostholeWalk();
        List<SnowTrackStamp> runB = RunDeepPostholeWalk();

        Assert.True(runA.Count >= 8, $"Expected >= 8 posthole footsteps, got {runA.Count}.");
        Assert.Equal(runA.Count, runB.Count);

        double minStepDxMeters = double.MaxValue;
        double maxStepDxMeters = double.MinValue;
        double minDepthMeters = double.MaxValue;
        double maxDepthMeters = double.MinValue;
        double maxAbsLateralDevMeters = 0.0;
        double maxYawDevRad = 0.0;

        for (int i = 0; i < runA.Count; i++)
        {
            SnowTrackStamp a = runA[i];
            SnowTrackStamp b = runB[i];
            Assert.Equal(a.XMeters, b.XMeters);
            Assert.Equal(a.ZMeters, b.ZMeters);
            Assert.Equal(a.YawRadians, b.YawRadians);
            Assert.Equal(a.DepthMeters, b.DepthMeters);
            Assert.Equal(a.IsRightFoot, b.IsRightFoot);

            double yawDevRad = Math.Abs(a.YawRadians.Radians().ToDisplayDouble() - EastHeadingYawRad);
            Assert.True(yawDevRad <= 0.26 + 1e-6, $"Yaw splay {yawDevRad:F4} rad exceeded 0.26 rad ceiling.");
            if (yawDevRad > maxYawDevRad) maxYawDevRad = yawDevRad;

            double expectedBaseZMeters = a.IsRightFoot ? 0.11 : -0.11;
            double lateralDevMeters = Math.Abs(a.ZMeters.Meters().ToDisplayDouble() - expectedBaseZMeters);
            Assert.True(lateralDevMeters <= 0.065 + 1e-6, $"Lateral stance wobble {lateralDevMeters:F4} m exceeded 0.065 m ceiling.");
            if (lateralDevMeters > maxAbsLateralDevMeters) maxAbsLateralDevMeters = lateralDevMeters;

            double depthMeters = a.DepthMeters.Meters().ToDisplayDouble();
            if (depthMeters < minDepthMeters) minDepthMeters = depthMeters;
            if (depthMeters > maxDepthMeters) maxDepthMeters = depthMeters;

            if (i > 0)
            {
                double dxMeters = a.XMeters.Meters().ToDisplayDouble() - runA[i - 1].XMeters.Meters().ToDisplayDouble();
                if (dxMeters < minStepDxMeters) minStepDxMeters = dxMeters;
                if (dxMeters > maxStepDxMeters) maxStepDxMeters = dxMeters;
            }
        }

        Assert.True(maxYawDevRad > 0.01, $"Expected non-zero boot yaw splay during postholing, max was {maxYawDevRad:F4} rad.");
        Assert.True(maxAbsLateralDevMeters > 0.005, $"Expected non-zero lateral wobble during postholing, max was {maxAbsLateralDevMeters:F4} m.");
        Assert.True(maxStepDxMeters - minStepDxMeters > 0.02, $"Expected irregular stride spacing, min={minStepDxMeters:F3} m max={maxStepDxMeters:F3} m.");
        Assert.True(maxDepthMeters - minDepthMeters > 0.005, $"Expected uneven crust-failure depth modulation, min={minDepthMeters:F3} m max={maxDepthMeters:F3} m.");
    }

    [Fact]
    public void TerrainWorld_WalkingOnBrokenTrail_MovesFasterThanOnVirginDeepSnow()
    {
        using TerrainField terrain = TestTerrainCache.CreateWithCachedStageB(42);
        SpeedMps askPaceMps = TestValues.Mps(1.4);

        // Pick a gentle high-montane corridor with deep winter snow so virgin postholing vs broken trail is cleanly isolated.
        double startXMeters = 0.0;
        double startZMeters = 0.0;
        var candidates = new List<(int Gx, int Gz, int SolveCost, long DistSq)>();
        for (int gz = -2000; gz <= 2000; gz += 200)
        {
            for (int gx = -2000; gx <= 2000; gx += 200)
            {
                double rawAhead = terrain.RawElevationAt(Meter.Create(gx + 5.0), Meter.Create(gz)).Meters().ToDisplayDouble();
                double rawBehind = terrain.RawElevationAt(Meter.Create(gx - 5.0), Meter.Create(gz)).Meters().ToDisplayDouble();
                if (Math.Abs((rawAhead - rawBehind) * 10.0) > 8.5) continue;

                int cost = TestTerrainCache.EstimateStageBSolveCostL3Cells(terrain, Meter.Create(gx), Meter.Create(gz));
                candidates.Add((gx, gz, cost, (long)gx * gx + (long)gz * gz));
            }
        }
        candidates.Sort((a, b) =>
        {
            int cCmp = a.SolveCost.CompareTo(b.SolveCost);
            return cCmp != 0 ? cCmp : a.DistSq.CompareTo(b.DistSq);
        });

        TerrainWorld? probe = null;
        bool foundSite = false;
        try
        {
            foreach ((int gx, int gz, _, _) in candidates)
            {
                double gradePct = Math.Abs(terrain.GradeAlong(Meter.Create(gx), Meter.Create(gz), Fraction.One, Fraction.Zero).Percent().ToDisplayDouble());
                if (gradePct > 6.0) continue;
                if (probe is null)
                {
                    probe = CreateWinterTerrainWorld(
                        terrain, Meter.Create(gx), Meter.Create(gz),
                        startDayOfYear: 20.0, startHourOfDay: 12.0,
                        weatherOverride: RockiesWeatherOverride.WinterSnowstorm);
                }
                else
                {
                    probe.State.PositionXMeters = Meter.Create(gx);
                    probe.State.PositionZMeters = Meter.Create(gz);
                }
                probe.SyncDynamicEnvironment();
                if (probe.CurrentSnowSupport.BootSinkageMeters.Meters().ToDisplayDouble() >= 0.25)
                {
                    startXMeters = gx;
                    startZMeters = gz;
                    foundSite = true;
                    break;
                }
            }
        }
        finally
        {
            probe?.Dispose();
        }
        Assert.True(foundSite, "Expected a gentle deep-snow corridor on seed 42.");

        using TerrainField virginTerrain = TestTerrainCache.CreateWithCachedStageB(42);
        using TerrainWorld virginWorld = CreateWinterTerrainWorld(
            virginTerrain, Meter.Create(startXMeters), Meter.Create(startZMeters),
            startDayOfYear: 20.0, startHourOfDay: 12.0,
            weatherOverride: RockiesWeatherOverride.WinterSnowstorm);
        virginWorld.SyncDynamicEnvironment();
        virginWorld.SetMovement(askPaceMps, Fraction.One, Fraction.Zero, LoadKg.Zero, LoadKg.Zero);
        virginWorld.Advance(Second.Create(20.0));
        double virginOdometerMeters = virginWorld.State.OdometerMeters.Meters().ToDisplayDouble();

        using TerrainField trailTerrain = TestTerrainCache.CreateWithCachedStageB(42);
        using TerrainWorld trailWorld = CreateWinterTerrainWorld(
            trailTerrain, Meter.Create(startXMeters), Meter.Create(startZMeters),
            startDayOfYear: 20.0, startHourOfDay: 12.0,
            weatherOverride: RockiesWeatherOverride.WinterSnowstorm);
        trailWorld.SyncDynamicEnvironment();
        // Pre-break a continuous 30 cm posthole trail along +X.
        DensityKgPerM3 trailDensity = DensityKgPerM3.KgPerM3(250.0);
        var trailSupport = new SnowSupportSample(
            Meter.Create(0.65), trailDensity, PressureKpa.Kpa(15.0), Meter.Create(0.30),
            SnowpackPhysics.ComputeSnowTerrainMultiplier(Meter.Create(0.30)), Fraction.Zero);
        for (double x = startXMeters; x <= startXMeters + 25.0; x += 0.25)
        {
            trailWorld.SnowTracks.StampFootstep(
                Meter.Create(x), Meter.Create(startZMeters), AngleRad.Zero, ((int)((x - startXMeters) * 4) & 1) == 1,
                trailSupport, trailDensity, WorldSeconds.Zero);
        }
        trailWorld.SetMovement(askPaceMps, Fraction.One, Fraction.Zero, LoadKg.Zero, LoadKg.Zero);
        trailWorld.Advance(Second.Create(20.0));
        double trailOdometerMeters = trailWorld.State.OdometerMeters.Meters().ToDisplayDouble();

        Assert.True(trailOdometerMeters > virginOdometerMeters * 1.25,
            $"Expected broken-trail 20 s distance ({trailOdometerMeters:F2} m) clearly faster than virgin deep snow ({virginOdometerMeters:F2} m).");
    }
}
