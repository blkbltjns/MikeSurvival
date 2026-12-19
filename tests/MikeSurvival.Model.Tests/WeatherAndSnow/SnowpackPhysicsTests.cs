using System;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class SnowpackPhysicsTests
{
    [Fact]
    public void CreekReposeSnowDepth_IsZeroAtOpenWater_RisesWithinAngleOfRepose_AndConvergesToFullDepth()
    {
        Meter fullDepthMeters = Meter.Create(1.0);
        double tanRepose = SnowpackPhysics.SnowAngleOfReposeTanFrac.ToDisplayDouble();

        // Open water (dist = 0) melts falling snow completely.
        Assert.Equal(Meter.Zero, SnowpackPhysics.ComputeCreekReposeSnowDepthMeters(fullDepthMeters, Meter.Zero));

        // Bank snowpack rises monotonically with local slope <= tan(32 deg) and converges smoothly to fullDepth.
        double prevDepthMeters = 0.0;
        double prevDistMeters = 0.0;
        for (double distMeters = 0.1; distMeters <= 3.0; distMeters += 0.1)
        {
            double depthMeters = SnowpackPhysics.ComputeCreekReposeSnowDepthMeters(fullDepthMeters, Meter.Create(distMeters))
                .Meters().ToDisplayDouble();

            Assert.True(depthMeters <= distMeters * tanRepose + 1e-6,
                $"Bank snow depth {depthMeters:F4} m at dist={distMeters:F2} m exceeds tan(32 deg) envelope ({distMeters * tanRepose:F4} m).");
            Assert.True(depthMeters <= 1.0 + 1e-6,
                $"Bank snow depth {depthMeters:F4} m exceeds fullSnowDepth 1.0 m.");
            Assert.True(depthMeters >= prevDepthMeters - 1e-9,
                $"Bank snow depth decreased from {prevDepthMeters:F4} to {depthMeters:F4} m.");
            double localSlope = (depthMeters - prevDepthMeters) / (distMeters - prevDistMeters);
            Assert.True(localSlope <= tanRepose + 1e-4,
                $"Local bank snow slope {localSlope:F4} exceeds tan(32 deg)={tanRepose:F4}.");

            prevDepthMeters = depthMeters;
            prevDistMeters = distMeters;
        }

        // Beyond d_full / tan(32 deg) + creep shoulder (~2.16 m), depth converges to fullDepth.
        Meter farDepthMeters = SnowpackPhysics.ComputeCreekReposeSnowDepthMeters(fullDepthMeters, Meter.Create(2.5));
        Assert.Equal(fullDepthMeters, farDepthMeters);
    }

    [Fact]
    public void CreekReposeSnowDepth_ThinSnowpackTapersNarrowlyAndSmoothlyWithoutKink()
    {
        Meter thinFullMeters = Meter.Create(0.20);
        Meter deepFullMeters = Meter.Create(1.00);

        Meter thinAt06Meters = SnowpackPhysics.ComputeCreekReposeSnowDepthMeters(thinFullMeters, Meter.Create(0.60));
        Meter deepAt06Meters = SnowpackPhysics.ComputeCreekReposeSnowDepthMeters(deepFullMeters, Meter.Create(0.60));

        Assert.Equal(thinFullMeters, thinAt06Meters);
        Assert.True(deepAt06Meters < Meter.Create(0.45) && deepAt06Meters < deepFullMeters * Fraction.Of(0.50),
            $"Expected deep snowpack at 0.60 m bank offset to remain repose-limited, got {deepAt06Meters}.");

        // Thin snowpack below 6 cm rises smoothly from shoreline without a bare-strip kink.
        Meter veryThinMeters = Meter.Create(0.04);
        double prevDepthMeters = 0.0;
        for (double distMeters = 0.005; distMeters <= 0.12; distMeters += 0.005)
        {
            double depthMeters = SnowpackPhysics.ComputeCreekReposeSnowDepthMeters(veryThinMeters, Meter.Create(distMeters))
                .Meters().ToDisplayDouble();
            Assert.True(depthMeters > 0.0 && depthMeters >= prevDepthMeters,
                $"Expected positive monotonic rise at dist={distMeters:F3} m for thin pack, got {depthMeters:F5} (prev {prevDepthMeters:F5}).");
            prevDepthMeters = depthMeters;
        }
    }

    [Fact]
    public void SolidBoulder_CreatesWindwardScour_LeeDriftTail_AndDecaysToOnePastSixPointFiveH()
    {
        // 2 m x 2 m x 2 m solid boulder at origin; wind blowing strictly East (+X).
        Meter sizeMeters = Meter.Create(2.0);
        Meter heightMeters = Meter.Create(2.0);
        Fraction windXFrac = Fraction.One;
        Fraction windZFrac = Fraction.Zero;

        // Windward toe (x = -1.44 m): horseshoe vortex scour (< 1.0).
        Fraction windwardToe = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(-1.44), Meter.Zero,
            Meter.Zero, Meter.Zero, sizeMeters, sizeMeters, heightMeters,
            AngleRad.Zero, Fraction.Zero, windXFrac, windZFrac, Fraction.Zero);
        Assert.True(windwardToe < Fraction.Of(0.60),
            $"Expected strong exposed windward scour (< 0.60), got {windwardToe}.");
        Assert.True(windwardToe >= Fraction.Of(0.25),
            $"Expected bounded windward scour (>= 0.25), got {windwardToe}.");

        // Lee drift peak near ~1.6 H downwind (x = +3.2 m): > 1.0 drift tail.
        Fraction leePeak = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(3.2), Meter.Zero,
            Meter.Zero, Meter.Zero, sizeMeters, sizeMeters, heightMeters,
            AngleRad.Zero, Fraction.Zero, windXFrac, windZFrac, Fraction.Zero);
        Assert.True(leePeak > Fraction.Of(1.40),
            $"Expected substantial lee snowdrift peak (> 1.40) behind 2 m boulder, got {leePeak}.");

        // Tapered decay: farther downwind at 4.0 H (8.0 m) should be > 1.0 but < leePeak.
        Fraction leeMid = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(8.0), Meter.Zero,
            Meter.Zero, Meter.Zero, sizeMeters, sizeMeters, heightMeters,
            AngleRad.Zero, Fraction.Zero, windXFrac, windZFrac, Fraction.Zero);
        Assert.True(leeMid > Fraction.One && leeMid < leePeak,
            $"Expected monotonically decaying lee drift tail at 4 H, got {leeMid} vs peak {leePeak}.");

        // Past 6.5 H (x = 13.5 m = 6.75 H), drift decays completely back to 1.0.
        Fraction farLee = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(13.5), Meter.Zero,
            Meter.Zero, Meter.Zero, sizeMeters, sizeMeters, heightMeters,
            AngleRad.Zero, Fraction.Zero, windXFrac, windZFrac, Fraction.Zero);
        Assert.Equal(Fraction.One, farLee);
    }

    [Fact]
    public void ShelteredCanopy_ReducesObstacleDriftAndScourAmplitudeComparedToExposedAlpine()
    {
        Meter sizeMeters = Meter.Create(2.0);
        Meter heightMeters = Meter.Create(2.0);

        Fraction exposedScour = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(-1.44), Meter.Zero,
            Meter.Zero, Meter.Zero, sizeMeters, sizeMeters, heightMeters,
            AngleRad.Zero, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero);
        Fraction shelteredScour = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(-1.44), Meter.Zero,
            Meter.Zero, Meter.Zero, sizeMeters, sizeMeters, heightMeters,
            AngleRad.Zero, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.One);

        Fraction exposedDrift = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(3.2), Meter.Zero,
            Meter.Zero, Meter.Zero, sizeMeters, sizeMeters, heightMeters,
            AngleRad.Zero, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero);
        Fraction shelteredDrift = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(3.2), Meter.Zero,
            Meter.Zero, Meter.Zero, sizeMeters, sizeMeters, heightMeters,
            AngleRad.Zero, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.One);

        Assert.True(shelteredScour > exposedScour,
            $"Expected canopy shelter to weaken windward scour ({shelteredScour} > {exposedScour}).");
        Assert.True(shelteredDrift < exposedDrift,
            $"Expected canopy shelter to weaken lee drift ({shelteredDrift} < {exposedDrift}).");
        Assert.True(Math.Abs(shelteredDrift.ToDisplayDouble() - 1.0) < Math.Abs(exposedDrift.ToDisplayDouble() - 1.0) * 0.30,
            "Expected sheltered drift perturbation << exposed drift perturbation.");
    }

    [Fact]
    public void PorousBrushObstacle_TrapsDownwindSnowWithMinimalWindwardScour()
    {
        Meter sizeMeters = Meter.Create(2.0);
        Meter heightMeters = Meter.Create(1.0);
        Fraction porosityFrac = Fraction.Of(0.45);

        Fraction windward = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(-1.2), Meter.Zero,
            Meter.Zero, Meter.Zero, sizeMeters, sizeMeters, heightMeters,
            AngleRad.Zero, porosityFrac, Fraction.One, Fraction.Zero, Fraction.Zero);
        Fraction leeTrap = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(1.4), Meter.Zero,
            Meter.Zero, Meter.Zero, sizeMeters, sizeMeters, heightMeters,
            AngleRad.Zero, porosityFrac, Fraction.One, Fraction.Zero, Fraction.Zero);

        Assert.True(windward >= Fraction.Of(0.90),
            $"Expected minimal windward scour for porous brush (>= 0.90), got {windward}.");
        Assert.True(leeTrap > Fraction.Of(1.20),
            $"Expected porous brush snow-fence trapping (> 1.20), got {leeTrap}.");
    }

    [Fact]
    public void TopographicDriftMultiplier_ScoursExposedRidges_DriftsLeeHollows_AndDampsUnderDenseCanopy()
    {
        using TerrainField terrain = TestTerrainCache.CreateWithCachedStageB(42);
        // Calm warm May morning weather: winter snowpack drifts on the ground must still reflect
        // prevailing winter WNW blowing-snow storms rather than transient calm morning air.
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: Meter.Create(3200.0),
            startDayOfYear: RockiesWeatherModel.DefaultStartDayOfYear,
            startHourOfDay: RockiesWeatherModel.DefaultStartHourOfDay)
        {
            Override = RockiesWeatherOverride.ClearWarm,
        };

        double minOpenDrift = double.MaxValue;
        double maxOpenDrift = double.MinValue;
        double maxCanopyDev = 0.0;
        for (int z = -240; z <= 240; z += 40)
        {
            for (int x = -240; x <= 240; x += 40)
            {
                Meter xm = Meter.Create(x);
                Meter zm = Meter.Create(z);
                double openDrift = SnowpackPhysics.ComputeTopographicDriftMultiplierFrac(
                    terrain, weather, xm, zm, Fraction.Zero).ToDisplayDouble();
                double canopyDrift = SnowpackPhysics.ComputeTopographicDriftMultiplierFrac(
                    terrain, weather, xm, zm, Fraction.One).ToDisplayDouble();

                if (openDrift < minOpenDrift) minOpenDrift = openDrift;
                if (openDrift > maxOpenDrift) maxOpenDrift = openDrift;
                double canopyDev = Math.Abs(canopyDrift - 1.0);
                if (canopyDev > maxCanopyDev) maxCanopyDev = canopyDev;
            }
        }

        // Null-weather climatology fallback matches the same winter-prevailing drift physics.
        double nullWeatherOriginDrift = SnowpackPhysics.ComputeTopographicDriftMultiplierFrac(
            terrain, weather: null, Meter.Zero, Meter.Zero, Fraction.Zero).ToDisplayDouble();
        double withWeatherOriginDrift = SnowpackPhysics.ComputeTopographicDriftMultiplierFrac(
            terrain, weather, Meter.Zero, Meter.Zero, Fraction.Zero).ToDisplayDouble();
        Assert.Equal(withWeatherOriginDrift, nullWeatherOriginDrift, 6);

        Assert.True(minOpenDrift < 0.90,
            $"Expected exposed ridge windward scour (< 0.90) even on calm May morning, got min={minOpenDrift:F3}.");
        Assert.True(maxOpenDrift > 1.10,
            $"Expected lee hollow snowdrift accumulation (> 1.10) even on calm May morning, got max={maxOpenDrift:F3}.");
        Assert.True(maxCanopyDev < 0.12,
            $"Expected dense canopy drift multiplier damped near 1.0 (max dev < 0.12), got {maxCanopyDev:F3}.");
    }

    [Fact]
    public void LivingConiferCanopy_ConservesUnloadedSnowMass_AndFormsSpringTrunkMeltOnlyWhenMelting()
    {
        Meter heightMeters = Meter.Create(18.0);
        Fraction scaleFrac = Fraction.One;
        Fraction deadnessFrac = Fraction.Zero;
        double crownRadiusMeters = Math.Clamp(0.21 * 18.0 * 1.0, 0.75, 2.8);

        // Numerical area integration across [0, 1.65 R_c] to verify exact mass conservation:
        // unloaded berm volume == f_unload (0.65) * intercepted crown deficit volume (Molotch et al. 2007).
        double deficitVolume = 0.0;
        double bermVolume = 0.0;
        double maxBerm = 0.0;
        double maxDeficit = 0.0;
        const int steps = 400;
        double rMaxMeters = 1.70 * crownRadiusMeters;
        double drMeters = rMaxMeters / steps;
        for (int i = 0; i < steps; i++)
        {
            double rMeters = (i + 0.5) * drMeters;
            SnowpackPhysics.ComputeConiferCanopySnowFactors(
                heightMeters, scaleFrac, deadnessFrac, Meter.Create(rMeters),
                out Fraction deficitFrac, out Fraction bermFrac);
            double d = deficitFrac.ToDisplayDouble();
            double b = bermFrac.ToDisplayDouble();
            double ringAreaM2 = 2.0 * Math.PI * rMeters * drMeters;
            deficitVolume += d * ringAreaM2;
            bermVolume += b * ringAreaM2;
            if (d > maxDeficit) maxDeficit = d;
            if (b > maxBerm) maxBerm = b;
        }

        double expectedUnload = 0.65 * deficitVolume;
        Assert.True(deficitVolume > 0.5, "Expected substantial canopy interception volume on 18 m living conifer.");
        Assert.Equal(expectedUnload, bermVolume, precision: 2);
        // Pointwise peak berm stays strictly <= f_unload * C_I * areaRatio (0.65 * maxDeficit * 0.50).
        Assert.True(maxBerm <= 0.65 * maxDeficit * 0.50 + 1e-6,
            $"Expected peak drip berm ({maxBerm:F4}) <= f_unload * C_I * areaRatio ({0.65 * maxDeficit * 0.50:F4}).");

        // Trunk radiative melt collar (Sicart et al. 2004) must be strictly zero in dry mid-winter (springMeltFrac = 0)
        // and active within [trunkR, trunkR + 0.65 m] during spring melt.
        Meter trunkRadiusMeters = Meter.Create(0.35);
        Assert.Equal(Fraction.Zero, SnowpackPhysics.ComputeTrunkRadiativeMeltFrac(trunkRadiusMeters, Meter.Create(0.45), Fraction.Zero));
        Fraction springCollar = SnowpackPhysics.ComputeTrunkRadiativeMeltFrac(trunkRadiusMeters, Meter.Create(0.50), Fraction.One);
        Assert.True(springCollar > Fraction.Of(0.50), $"Expected strong spring trunk melt collar, got {springCollar}.");
        Assert.Equal(Fraction.Zero, SnowpackPhysics.ComputeTrunkRadiativeMeltFrac(trunkRadiusMeters, Meter.Create(1.05), Fraction.One));
    }

    [Fact]
    public void WeakSnowAroundBoulderOrLog_YieldsDeeperBootSinkageAndHigherSnowTerrainMultiplierThanWindPackedLeeSlab()
    {
        Meter snowDepthMeters = Meter.Create(0.90);
        DensityKgPerM3 bulkDensity = DensityKgPerM3.KgPerM3(310.0);
        MassKg bodyMassKg = MassKg.Kg(78.0);
        LoadKg packLoadKg = TestValues.Kg(14.0);

        // 1. Firm wind-packed lee slab away from obstacles.
        SnowSupportSample windSlab = SnowpackPhysics.EvaluateSnowSupport(
            snowDepthMeters,
            bulkDensity,
            emergentDriftMultFrac: Fraction.Of(1.55),
            obstacleWeaknessFrac: Fraction.Zero,
            springMeltFrac: Fraction.Zero,
            bodyMassKg: bodyMassKg,
            externalLoadKg: packLoadKg);

        // 2. Weak depth-hoar / void snow next to granite boulder.
        Fraction boulderWeaknessFrac = SnowpackPhysics.EvaluateObstacleSnowWeaknessFrac(
            Meter.Create(1.25), Meter.Zero,
            Meter.Zero, Meter.Zero,
            Meter.Create(2.0), Meter.Create(2.0), Meter.Create(2.0),
            AngleRad.Zero, isRockOrLog: true, springMeltFrac: Fraction.Zero);
        Assert.True(boulderWeaknessFrac > Fraction.Of(0.50), $"Expected strong boulder depth-hoar weakness, got {boulderWeaknessFrac}.");

        SnowSupportSample weakPocket = SnowpackPhysics.EvaluateSnowSupport(
            snowDepthMeters,
            bulkDensity,
            emergentDriftMultFrac: Fraction.One,
            obstacleWeaknessFrac: boulderWeaknessFrac,
            springMeltFrac: Fraction.Zero,
            bodyMassKg: bodyMassKg,
            externalLoadKg: packLoadKg);

        Assert.True(weakPocket.CompressiveStrengthKpa < windSlab.CompressiveStrengthKpa);
        Assert.True(weakPocket.BootSinkageMeters > windSlab.BootSinkageMeters + Meter.Create(0.20),
            $"Expected deeper post-holing beside boulder ({weakPocket.BootSinkageMeters}) vs wind slab ({windSlab.BootSinkageMeters}).");
        Assert.True(weakPocket.SnowTerrainMultiplier > windSlab.SnowTerrainMultiplier,
            $"Expected higher snow terrain multiplier beside boulder ({weakPocket.SnowTerrainMultiplier}) vs wind slab ({windSlab.SnowTerrainMultiplier}).");

        // Bare ground (< 0.02 m) returns neutral snow terrain multiplier 1.0.
        SnowSupportSample bare = SnowpackPhysics.EvaluateSnowSupport(
            Meter.Create(0.015), bulkDensity, Fraction.One, Fraction.Zero, Fraction.Zero, bodyMassKg, packLoadKg);
        Assert.Equal(TerrainMultiplier.One, bare.SnowTerrainMultiplier);
    }

    [Fact]
    public void IsothermalRottenSpringSnow_SupportsMorningCrustAndPostholesDeepInAfternoon()
    {
        Meter deepSpringPackMeters = Meter.Create(0.85);
        DensityKgPerM3 ripeDensity = DensityKgPerM3.KgPerM3(420.0);
        MassKg bodyMassKg = MassKg.Kg(80.0);
        LoadKg dayPackKg = TestValues.Kg(10.0);

        // Morning frozen crust (springMeltFrac = 0): firm support with shallow <= 5 cm prints.
        SnowSupportSample morningCrust = SnowpackPhysics.EvaluateSnowSupport(
            deepSpringPackMeters, ripeDensity, Fraction.One, Fraction.Zero, Fraction.Zero, bodyMassKg, dayPackKg);
        // Afternoon isothermal wet snow (springMeltFrac = 0.90): severe bond loss drives knee-to-thigh postholing (>= 0.50 m).
        SnowSupportSample afternoonRotten = SnowpackPhysics.EvaluateSnowSupport(
            deepSpringPackMeters, ripeDensity, Fraction.One, Fraction.Zero, Fraction.Of(0.90), bodyMassKg, dayPackKg);

        Assert.True(morningCrust.BootSinkageMeters <= Meter.Create(0.05),
            $"Expected shallow frozen morning crust print <= 5 cm, got {morningCrust.BootSinkageMeters}.");
        Assert.True(afternoonRotten.BootSinkageMeters >= Meter.Create(0.50),
            $"Expected deep >= 0.50 m afternoon isothermal posthole, got {afternoonRotten.BootSinkageMeters}.");
        Assert.True(afternoonRotten.CompressiveStrengthKpa < morningCrust.CompressiveStrengthKpa * Fraction.Of(0.40));
    }

    [Fact]
    public void RotatedDeadfallLogAndOverhang_ProjectYawProperly_AndBlendPorositySmoothlyAcrossZeroPointTwoZero()
    {
        // 4 m deadfall log rotated 90 degrees (yaw = pi/2), so its length runs along Z and width along X.
        AngleRad yaw90 = AngleRad.Radians(Math.PI * 0.5);
        Meter logWidthMeters = Meter.Create(0.6);
        Meter logLengthMeters = Meter.Create(4.0);
        Meter logHeightMeters = Meter.Create(0.6);

        // Point (0.4, 1.8) is right alongside the rotated log (0.1 m from log surface) -> strong weakness.
        Fraction besideRotated = SnowpackPhysics.EvaluateObstacleSnowWeaknessFrac(
            Meter.Create(0.4), Meter.Create(1.8),
            Meter.Zero, Meter.Zero, logWidthMeters, logLengthMeters, logHeightMeters, yaw90, isRockOrLog: true, Fraction.Zero);
        // Point (1.8, 0.0) would be next to an unrotated log along X, but is 1.5 m perpendicular to the rotated log -> 0 weakness.
        Fraction offRotated = SnowpackPhysics.EvaluateObstacleSnowWeaknessFrac(
            Meter.Create(1.8), Meter.Zero,
            Meter.Zero, Meter.Zero, logWidthMeters, logLengthMeters, logHeightMeters, yaw90, isRockOrLog: true, Fraction.Zero);

        Assert.True(besideRotated > Fraction.Of(0.55), $"Expected strong weakness beside rotated log, got {besideRotated}.");
        Assert.Equal(Fraction.Zero, offRotated);

        // Porosity transition across 0.10..0.35 must be continuous without a jump at 0.20.
        double p19 = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(-1.44), Meter.Zero,
            Meter.Zero, Meter.Zero, Meter.Create(2.0), Meter.Create(2.0), Meter.Create(2.0),
            AngleRad.Zero, Fraction.Of(0.19), Fraction.One, Fraction.Zero, Fraction.Zero).ToDisplayDouble();
        double p21 = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(-1.44), Meter.Zero,
            Meter.Zero, Meter.Zero, Meter.Create(2.0), Meter.Create(2.0), Meter.Create(2.0),
            AngleRad.Zero, Fraction.Of(0.21), Fraction.One, Fraction.Zero, Fraction.Zero).ToDisplayDouble();
        Assert.True(Math.Abs(p21 - p19) < 0.08,
            $"Expected smooth porosity blend across 0.20, got jump {p19:F3} -> {p21:F3}.");

        // Tall 10 m overhang lee tail is clamped <= 16 m.
        Fraction tallFar = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(16.5), Meter.Zero,
            Meter.Zero, Meter.Zero, Meter.Create(3.0), Meter.Create(4.0), Meter.Create(10.0),
            AngleRad.Zero, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero);
        Assert.Equal(Fraction.One, tallFar);
    }

    [Fact]
    public void TerrainWorld_SnowSupport_ModulatesLocomotionCostInWeakSnow()
    {
        using TerrainField openField = TestTerrainCache.CreateWithCachedStageB(20260412);
        using TerrainField weakField = TestTerrainCache.CreateWithCachedStageB(20260412);
        SpeedMps gentlePaceMps = TestValues.Mps(0.8);

        // Start on dry meadow ground (100, 0) clear of the origin rill on the L2=18 m hydrology lattice.
        Meter startXMeters = Meter.Create(100.0);
        Meter startZMeters = Meter.Zero;
        using var openWorld = new TerrainWorld(openField, startXMeters, startZMeters,
            new WorldClock(HourOfDay.Hours(11.0)), WorldSeconds.Seconds(0.25))
        {
            UseDynamicWeather = true,
        };
        openWorld.Weather.Reset(startDayOfYear: Fraction.Of(45.0), startHourOfDay: HourOfDay.Hours(11.0));
        openWorld.Weather.Override = RockiesWeatherOverride.WinterSnowstorm;
        openWorld.SyncDynamicEnvironment();

        using var weakWorld = new TerrainWorld(weakField, startXMeters, startZMeters,
            new WorldClock(HourOfDay.Hours(11.0)), WorldSeconds.Seconds(0.25))
        {
            UseDynamicWeather = true,
        };
        weakWorld.Weather.Reset(startDayOfYear: Fraction.Of(45.0), startHourOfDay: HourOfDay.Hours(11.0));
        weakWorld.Weather.Override = RockiesWeatherOverride.WinterSnowstorm;
        var cell = new CellState(CellCoord.FromWorld(startXMeters, startZMeters));
        cell.AddFeature(new WorldFeature
        {
            Id = "test-depth-hoar-boulder",
            Kind = FeatureKind.Boulder,
            RadiusMeters = Meter.Create(1.0),
            XMeters = startXMeters,
            ZMeters = startZMeters + Meter.Create(1.4),
            HeightMeters = Meter.Create(2.0),
            ScaleFrac = Fraction.One,
        });
        weakWorld.Cells.Commit(cell);
        weakWorld.SyncDynamicEnvironment();

        Assert.True(openWorld.CurrentSnowSupport.SnowDepthMeters >= Meter.Create(0.10));
        Assert.True(weakWorld.CurrentSnowSupport.WeakZoneFrac > openWorld.CurrentSnowSupport.WeakZoneFrac);
        Assert.True(weakWorld.CurrentSnowSupport.BootSinkageMeters > openWorld.CurrentSnowSupport.BootSinkageMeters);
        Assert.True(weakWorld.CurrentSnowSupport.SnowTerrainMultiplier > openWorld.CurrentSnowSupport.SnowTerrainMultiplier);

        openWorld.SetMovement(gentlePaceMps, Fraction.One, Fraction.Zero, LoadKg.Zero, LoadKg.Zero);
        weakWorld.SetMovement(gentlePaceMps, Fraction.One, Fraction.Zero, LoadKg.Zero, LoadKg.Zero);
        openWorld.Advance(Second.Create(1.0));
        weakWorld.Advance(Second.Create(1.0));

        Assert.NotNull(openWorld.LastTick);
        Assert.NotNull(weakWorld.LastTick);
        Assert.True(weakWorld.LastTick!.EffortWatts > openWorld.LastTick!.EffortWatts,
            $"Expected weak-snow walking effort ({weakWorld.LastTick!.EffortWatts}) > open-snow effort ({openWorld.LastTick!.EffortWatts}).");
    }

    /// <summary>Verifies cubic snow-sinkage locomotion terrain multiplier against Richmond et al. (2019).</summary>
    [Fact]
    public void ComputeSnowTerrainMultiplier_MatchesCubicSnowSinkageCurveAndCapsAtHipSinkage()
    {
        (double cm, double expectedEta)[] points =
        {
            (10.0, 2.8424),
            (20.0, 7.4444),
            (30.0, 18.0664),
            (40.0, 37.7084),
            (50.0, 69.3704),
        };

        foreach ((double cm, double expectedEta) in points)
        {
            TerrainMultiplier eta = SnowpackPhysics.ComputeSnowTerrainMultiplier(Meter.Create(cm / 100.0));
            Assert.Equal(expectedEta, eta.Factor().ToDisplayDouble(), precision: 4);
        }

        // Extreme snowpack depth (> 1.10 m) stays bounded at hip sinkage (<= 110 cm) and finite in Body locomotion.
        SnowSupportSample extreme = SnowpackPhysics.EvaluateSnowSupport(
            Meter.Create(3.5),
            DensityKgPerM3.KgPerM3(140.0),
            Fraction.One,
            Fraction.Of(0.8),
            Fraction.Zero,
            MassKg.Kg(80.0),
            TestValues.Kg(20.0));
        Assert.True(extreme.BootSinkageMeters <= Meter.Create(1.10));
        TerrainMultiplier etaAt110 = SnowpackPhysics.ComputeSnowTerrainMultiplier(Meter.Create(1.10));
        Assert.Equal(etaAt110.Factor().ToDisplayDouble(), extreme.SnowTerrainMultiplier.Factor().ToDisplayDouble(), precision: 4);

        var body = new Body();
        (SpeedMps estPaceMps, PowerW estEffortWatts) = body.EstimateLocomotion(
            TestValues.Mps(1.5),
            GradePct.Pct(0.0),
            TestValues.Kg(20.0),
            LoadKg.Zero,
            "snow",
            HourOfDay.Hours(12.0),
            extreme.SnowTerrainMultiplier,
            SnowpackPhysics.ComputeSnowKinematicMaxSpeedMps(extreme.BootSinkageMeters, DensityKgPerM3.KgPerM3(140.0)),
            overrideTerrainIncludesLoadSinkage: true);
        Assert.True(double.IsFinite(estPaceMps.Mps().ToDisplayDouble()) && estPaceMps > SpeedMps.Zero);
        Assert.True(double.IsFinite(estEffortWatts.W().ToDisplayDouble()) && estEffortWatts > PowerW.Zero);
    }

    [Fact]
    public void ComputeSnowKinematicMaxSpeedMps_ReducesMonotonicallyFromFirmCrustToDeepPostholing()
    {
        DensityKgPerM3 density = DensityKgPerM3.KgPerM3(350.0);
        SpeedMps firmCrustMps = SnowpackPhysics.ComputeSnowKinematicMaxSpeedMps(Meter.Create(0.02), density);
        SpeedMps shallowMps = SnowpackPhysics.ComputeSnowKinematicMaxSpeedMps(Meter.Create(0.15), density);
        SpeedMps kneeMps = SnowpackPhysics.ComputeSnowKinematicMaxSpeedMps(Meter.Create(0.30), density);
        SpeedMps deepMps = SnowpackPhysics.ComputeSnowKinematicMaxSpeedMps(Meter.Create(0.60), density);
        SpeedMps waistMps = SnowpackPhysics.ComputeSnowKinematicMaxSpeedMps(Meter.Create(0.80), density);

        Assert.Equal(5.30, firmCrustMps.Mps().ToDisplayDouble(), precision: 3);
        Assert.True(firmCrustMps > shallowMps);
        Assert.True(shallowMps > kneeMps);
        Assert.True(kneeMps > deepMps);
        Assert.True(deepMps > waistMps);
        Assert.True(deepMps <= TestValues.Mps(0.40),
            $"Expected 60 cm sinkage max kinematic speed <= 0.40 m/s, got {deepMps}.");
        Assert.True(waistMps >= TestValues.Mps(0.12),
            $"Expected 80 cm sinkage max kinematic speed >= 0.12 m/s crawl floor, got {waistMps}.");
    }
}
