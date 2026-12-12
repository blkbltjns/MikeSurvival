using System;

namespace MikeSurvival.Model.Tests;

public sealed class SnowpackPhysicsTests
{
    [Fact]
    public void CreekReposeSnowDepth_IsZeroAtOpenWater_RisesWithinAngleOfRepose_AndConvergesToFullDepth()
    {
        Meter fullDepth = Meter.Create(1.0);
        double tanRepose = SnowpackPhysics.SnowAngleOfReposeTanFrac.ToDisplayDouble();

        // Open water (dist = 0) melts falling snow completely.
        Assert.Equal(Meter.Zero, SnowpackPhysics.ComputeCreekReposeSnowDepthMeters(fullDepth, Meter.Zero));

        // Bank snowpack rises monotonically with local slope <= tan(32°) and converges smoothly to fullDepth.
        double prevDepth = 0.0;
        double prevDist = 0.0;
        for (double dist = 0.1; dist <= 3.0; dist += 0.1)
        {
            double depth = SnowpackPhysics.ComputeCreekReposeSnowDepthMeters(fullDepth, Meter.Create(dist))
                .Meters().ToDisplayDouble();

            Assert.True(depth <= dist * tanRepose + 1e-6,
                $"Bank snow depth {depth:F4} m at dist={dist:F2} m exceeds tan(32°) envelope ({dist * tanRepose:F4} m).");
            Assert.True(depth <= 1.0 + 1e-6,
                $"Bank snow depth {depth:F4} m exceeds fullSnowDepth 1.0 m.");
            Assert.True(depth >= prevDepth - 1e-9,
                $"Bank snow depth decreased from {prevDepth:F4} to {depth:F4} m.");
            double localSlope = (depth - prevDepth) / (dist - prevDist);
            Assert.True(localSlope <= tanRepose + 1e-4,
                $"Local bank snow slope {localSlope:F4} exceeds tan(32°)={tanRepose:F4}.");

            prevDepth = depth;
            prevDist = dist;
        }

        // Beyond d_full / tan(32°) + creep shoulder (~2.16 m), depth converges to fullDepth.
        Meter farDepth = SnowpackPhysics.ComputeCreekReposeSnowDepthMeters(fullDepth, Meter.Create(2.5));
        Assert.Equal(fullDepth, farDepth);
    }

    [Fact]
    public void CreekReposeSnowDepth_ThinSnowpackTapersNarrowlyAndSmoothlyWithoutKink()
    {
        Meter thinFull = Meter.Create(0.20);
        Meter deepFull = Meter.Create(1.00);

        Meter thinAt06 = SnowpackPhysics.ComputeCreekReposeSnowDepthMeters(thinFull, Meter.Create(0.60));
        Meter deepAt06 = SnowpackPhysics.ComputeCreekReposeSnowDepthMeters(deepFull, Meter.Create(0.60));

        Assert.Equal(thinFull, thinAt06);
        Assert.True(deepAt06 < Meter.Create(0.45) && deepAt06 < deepFull * Fraction.Of(0.50),
            $"Expected deep snowpack at 0.60 m bank offset to remain repose-limited, got {deepAt06}");

        // Thin snowpack below 6 cm rises smoothly from shoreline without a bare-strip kink.
        Meter veryThin = Meter.Create(0.04);
        double prev = 0.0;
        for (double dist = 0.005; dist <= 0.12; dist += 0.005)
        {
            double d = SnowpackPhysics.ComputeCreekReposeSnowDepthMeters(veryThin, Meter.Create(dist))
                .Meters().ToDisplayDouble();
            Assert.True(d > 0.0 && d >= prev,
                $"Expected positive monotonic rise at dist={dist:F3} m for thin pack, got {d:F5} (prev {prev:F5}).");
            prev = d;
        }
    }

    [Fact]
    public void SolidBoulder_CreatesWindwardScour_LeeDriftTail_AndDecaysToOnePastSixPointFiveH()
    {
        // 2 m × 2 m × 2 m solid boulder at origin; wind blowing strictly East (+X).
        Meter size = Meter.Create(2.0);
        Meter height = Meter.Create(2.0);
        Fraction windX = Fraction.One;
        Fraction windZ = Fraction.Zero;

        // Windward toe (x = -1.44 m): horseshoe vortex scour (< 1.0).
        Fraction windwardToe = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(-1.44), Meter.Zero,
            Meter.Zero, Meter.Zero, size, size, height,
            AngleRad.Zero, Fraction.Zero, windX, windZ, Fraction.Zero);
        Assert.True(windwardToe < Fraction.Of(0.60),
            $"Expected strong exposed windward scour (< 0.60), got {windwardToe}");
        Assert.True(windwardToe >= Fraction.Of(0.25),
            $"Expected bounded windward scour (>= 0.25), got {windwardToe}");

        // Lee drift peak near ~1.6 H downwind (x = +3.2 m): > 1.0 drift tail.
        Fraction leePeak = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(3.2), Meter.Zero,
            Meter.Zero, Meter.Zero, size, size, height,
            AngleRad.Zero, Fraction.Zero, windX, windZ, Fraction.Zero);
        Assert.True(leePeak > Fraction.Of(1.40),
            $"Expected substantial lee snowdrift peak (> 1.40) behind 2 m boulder, got {leePeak}");

        // Tapered decay: farther downwind at 4.0 H (8.0 m) should be > 1.0 but < leePeak.
        Fraction leeMid = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(8.0), Meter.Zero,
            Meter.Zero, Meter.Zero, size, size, height,
            AngleRad.Zero, Fraction.Zero, windX, windZ, Fraction.Zero);
        Assert.True(leeMid > Fraction.One && leeMid < leePeak,
            $"Expected monotonically decaying lee drift tail at 4 H, got {leeMid} vs peak {leePeak}");

        // Past 6.5 H (x = 13.5 m = 6.75 H), drift decays completely back to 1.0.
        Fraction farLee = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(13.5), Meter.Zero,
            Meter.Zero, Meter.Zero, size, size, height,
            AngleRad.Zero, Fraction.Zero, windX, windZ, Fraction.Zero);
        Assert.Equal(Fraction.One, farLee);
    }

    [Fact]
    public void ShelteredCanopy_ReducesObstacleDriftAndScourAmplitudeComparedToExposedAlpine()
    {
        Meter size = Meter.Create(2.0);
        Meter height = Meter.Create(2.0);

        Fraction exposedScour = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(-1.44), Meter.Zero,
            Meter.Zero, Meter.Zero, size, size, height,
            AngleRad.Zero, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero);
        Fraction shelteredScour = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(-1.44), Meter.Zero,
            Meter.Zero, Meter.Zero, size, size, height,
            AngleRad.Zero, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.One);

        Fraction exposedDrift = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(3.2), Meter.Zero,
            Meter.Zero, Meter.Zero, size, size, height,
            AngleRad.Zero, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero);
        Fraction shelteredDrift = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(3.2), Meter.Zero,
            Meter.Zero, Meter.Zero, size, size, height,
            AngleRad.Zero, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.One);

        Assert.True(shelteredScour > exposedScour,
            $"Expected canopy shelter to weaken windward scour ({shelteredScour} > {exposedScour}).");
        Assert.True(shelteredDrift < exposedDrift,
            $"Expected canopy shelter to weaken lee drift ({shelteredDrift} < {exposedDrift}).");
        Assert.True(Math.Abs(shelteredDrift.ToDisplayDouble() - 1.0) < Math.Abs(exposedDrift.ToDisplayDouble() - 1.0) * 0.30,
            $"Expected sheltered drift perturbation << exposed drift perturbation.");
    }

    [Fact]
    public void PorousBrushObstacle_TrapsDownwindSnowWithMinimalWindwardScour()
    {
        Meter size = Meter.Create(2.0);
        Meter height = Meter.Create(1.0);
        Fraction porosity = Fraction.Of(0.45);

        Fraction windward = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(-1.2), Meter.Zero,
            Meter.Zero, Meter.Zero, size, size, height,
            AngleRad.Zero, porosity, Fraction.One, Fraction.Zero, Fraction.Zero);
        Fraction leeTrap = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(1.4), Meter.Zero,
            Meter.Zero, Meter.Zero, size, size, height,
            AngleRad.Zero, porosity, Fraction.One, Fraction.Zero, Fraction.Zero);

        Assert.True(windward >= Fraction.Of(0.90),
            $"Expected minimal windward scour for porous brush (>= 0.90), got {windward}");
        Assert.True(leeTrap > Fraction.Of(1.20),
            $"Expected porous brush snow-fence trapping (> 1.20), got {leeTrap}");
    }

    [Fact]
    public void TopographicDriftMultiplier_ScoursExposedRidges_DriftsLeeHollows_AndDampsUnderDenseCanopy()
    {
        TerrainField terrain = TestTerrainCache.CreateFastStageA(42);
        // Calm warm May morning weather: winter snowpack drifts on the ground must still reflect
        // prevailing winter WNW blowing-snow storms rather than transient calm morning air.
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: Meter.Create(3200.0),
            startDayOfYear: RockiesWeatherModel.DefaultStartDayOfYear,
            startHourOfDay: RockiesWeatherModel.DefaultStartHourOfDay);
        weather.Override = RockiesWeatherOverride.ClearWarm;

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
                    terrain, null, xm, zm, Fraction.One).ToDisplayDouble();

                if (openDrift < minOpenDrift) minOpenDrift = openDrift;
                if (openDrift > maxOpenDrift) maxOpenDrift = openDrift;
                double canopyDev = Math.Abs(canopyDrift - 1.0);
                if (canopyDev > maxCanopyDev) maxCanopyDev = canopyDev;
            }
        }

        Assert.True(minOpenDrift < 0.90,
            $"Expected exposed ridge windward scour (< 0.90) even on calm May morning, got min={minOpenDrift:F3}");
        Assert.True(maxOpenDrift > 1.10,
            $"Expected lee hollow snowdrift accumulation (> 1.10) even on calm May morning, got max={maxOpenDrift:F3}");
        Assert.True(maxCanopyDev < 0.12,
            $"Expected dense canopy drift multiplier damped near 1.0 (max dev < 0.12), got {maxCanopyDev:F3}");
    }

    [Fact]
    public void LivingConiferCanopy_ConservesUnloadedSnowMass_AndFormsSpringTrunkMeltOnlyWhenMelting()
    {
        Meter height = Meter.Create(18.0);
        Fraction scale = Fraction.One;
        Fraction deadness = Fraction.Zero;
        double crownR = Math.Clamp(0.21 * 18.0 * 1.0, 0.75, 2.8);

        // Numerical area integration across [0, 1.65 R_c] to verify exact mass conservation:
        // unloaded berm volume == f_unload (0.65) * intercepted crown deficit volume (Molotch et al. 2007).
        double deficitVolume = 0.0;
        double bermVolume = 0.0;
        double maxBerm = 0.0;
        double maxDeficit = 0.0;
        const int steps = 400;
        double rMax = 1.70 * crownR;
        double dr = rMax / steps;
        for (int i = 0; i < steps; i++)
        {
            double r = (i + 0.5) * dr;
            SnowpackPhysics.ComputeConiferCanopySnowFactors(
                height, scale, deadness, Meter.Create(r),
                out Fraction deficitFrac, out Fraction bermFrac);
            double d = deficitFrac.ToDisplayDouble();
            double b = bermFrac.ToDisplayDouble();
            double ringArea = 2.0 * Math.PI * r * dr;
            deficitVolume += d * ringArea;
            bermVolume += b * ringArea;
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
        Meter trunkR = Meter.Create(0.35);
        Assert.Equal(Fraction.Zero, SnowpackPhysics.ComputeTrunkRadiativeMeltFrac(trunkR, Meter.Create(0.45), Fraction.Zero));
        Fraction springCollar = SnowpackPhysics.ComputeTrunkRadiativeMeltFrac(trunkR, Meter.Create(0.50), Fraction.One);
        Assert.True(springCollar > Fraction.Of(0.50), $"Expected strong spring trunk melt collar, got {springCollar}");
        Assert.Equal(Fraction.Zero, SnowpackPhysics.ComputeTrunkRadiativeMeltFrac(trunkR, Meter.Create(1.05), Fraction.One));
    }

    [Fact]
    public void WeakSnowAroundBoulderOrLog_YieldsDeeperBootSinkageAndHigherPandolfCostThanWindPackedLeeSlab()
    {
        Meter snowDepth = Meter.Create(0.90);
        DensityKgPerM3 bulkDensity = DensityKgPerM3.KgPerM3(310.0);
        MassKg bodyMass = MassKg.From(Kilogram.Create(78.0));
        LoadKg packLoad = LoadKg.From(Kilogram.Create(14.0));

        // 1. Firm wind-packed lee slab away from obstacles.
        SnowSupportSample windSlab = SnowpackPhysics.EvaluateSnowSupport(
            snowDepth,
            bulkDensity,
            emergentDriftMultFrac: Fraction.Of(1.55),
            obstacleWeaknessFrac: Fraction.Zero,
            springMeltFrac: Fraction.Zero,
            bodyMassKg: bodyMass,
            externalLoadKg: packLoad);

        // 2. Weak depth-hoar / void snow next to granite boulder.
        Fraction boulderWeak = SnowpackPhysics.EvaluateObstacleSnowWeaknessFrac(
            Meter.Create(1.25), Meter.Zero,
            Meter.Zero, Meter.Zero,
            Meter.Create(2.0), Meter.Create(2.0), Meter.Create(2.0),
            AngleRad.Zero, isRockOrLog: true, springMeltFrac: Fraction.Zero);
        Assert.True(boulderWeak > Fraction.Of(0.50), $"Expected strong boulder depth-hoar weakness, got {boulderWeak}");

        SnowSupportSample weakPocket = SnowpackPhysics.EvaluateSnowSupport(
            snowDepth,
            bulkDensity,
            emergentDriftMultFrac: Fraction.One,
            obstacleWeaknessFrac: boulderWeak,
            springMeltFrac: Fraction.Zero,
            bodyMassKg: bodyMass,
            externalLoadKg: packLoad);

        Assert.True(weakPocket.CompressiveStrengthKpa < windSlab.CompressiveStrengthKpa);
        Assert.True(weakPocket.BootSinkageMeters > windSlab.BootSinkageMeters + Meter.Create(0.20),
            $"Expected deeper post-holing beside boulder ({weakPocket.BootSinkageMeters}) vs wind slab ({windSlab.BootSinkageMeters}).");
        Assert.True(weakPocket.PandolfTerrainMultiplier > windSlab.PandolfTerrainMultiplier,
            $"Expected higher Pandolf multiplier beside boulder ({weakPocket.PandolfTerrainMultiplier}) vs wind slab ({windSlab.PandolfTerrainMultiplier}).");

        // Bare ground (< 0.02 m) returns neutral Pandolf multiplier 1.0.
        SnowSupportSample bare = SnowpackPhysics.EvaluateSnowSupport(
            Meter.Create(0.015), bulkDensity, Fraction.One, Fraction.Zero, Fraction.Zero, bodyMass, packLoad);
        Assert.Equal(TerrainMultiplier.Fraction(Fraction.One), bare.PandolfTerrainMultiplier);
    }

    [Fact]
    public void IsothermalRottenSpringSnow_SupportsMorningCrustAndPostholesDeepInAfternoon()
    {
        Meter deepSpringPack = Meter.Create(0.85);
        DensityKgPerM3 ripeDensity = DensityKgPerM3.KgPerM3(420.0);
        MassKg bodyMass = MassKg.Kg(Fraction.Of(80.0));
        LoadKg dayPack = LoadKg.Kg(Fraction.Of(10.0));

        // Morning frozen crust (springMeltFrac = 0): firm support with shallow <= 5 cm prints.
        SnowSupportSample morningCrust = SnowpackPhysics.EvaluateSnowSupport(
            deepSpringPack, ripeDensity, Fraction.One, Fraction.Zero, Fraction.Zero, bodyMass, dayPack);
        // Afternoon isothermal wet snow (springMeltFrac = 0.90): severe bond loss drives knee-to-thigh postholing (>= 0.50 m).
        SnowSupportSample afternoonRotten = SnowpackPhysics.EvaluateSnowSupport(
            deepSpringPack, ripeDensity, Fraction.One, Fraction.Zero, Fraction.Of(0.90), bodyMass, dayPack);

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
        Meter logW = Meter.Create(0.6);
        Meter logL = Meter.Create(4.0);
        Meter logH = Meter.Create(0.6);

        // Point (0.4, 1.8) is right alongside the rotated log (0.1 m from log surface) -> strong weakness.
        Fraction besideRotated = SnowpackPhysics.EvaluateObstacleSnowWeaknessFrac(
            Meter.Create(0.4), Meter.Create(1.8),
            Meter.Zero, Meter.Zero, logW, logL, logH, yaw90, isRockOrLog: true, Fraction.Zero);
        // Point (1.8, 0.0) would be next to an unrotated log along X, but is 1.5 m perpendicular to the rotated log -> 0 weakness.
        Fraction offRotated = SnowpackPhysics.EvaluateObstacleSnowWeaknessFrac(
            Meter.Create(1.8), Meter.Zero,
            Meter.Zero, Meter.Zero, logW, logL, logH, yaw90, isRockOrLog: true, Fraction.Zero);

        Assert.True(besideRotated > Fraction.Of(0.55), $"Expected strong weakness beside rotated log, got {besideRotated}");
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
            $"Expected smooth porosity blend across 0.20, got jump {p19:F3} -> {p21:F3}");

        // Tall 10 m overhang lee tail is clamped <= 16 m.
        Fraction tallFar = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            Meter.Create(16.5), Meter.Zero,
            Meter.Zero, Meter.Zero, Meter.Create(3.0), Meter.Create(4.0), Meter.Create(10.0),
            AngleRad.Zero, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero);
        Assert.Equal(Fraction.One, tallFar);
    }

    [Fact]
    public void MicroShelterField_ShorelineTapering_IsSmoothForThinSnowpack()
    {
        TerrainField field = TestTerrainCache.GetReadOnly(20260412);
        // Late-spring low-elevation weather warmed to thin snowpack (< 0.23 m) before crossing a creek bank.
        var weather = new RockiesWeatherModel(seed: 42, baseElevAslMeters: Meter.Create(2820.0), startDayOfYear: Fraction.Of(145.0), startHourOfDay: HourOfDay.Hours(14.0));
        weather.Override = RockiesWeatherOverride.ClearWarm;
        for (int h = 0; h < 240; h++)
        {
            weather.Advance(Second.Create(3600.0));
            double dFlat = MicroShelterField.ComputeSnowDepthFromSweMeters(
                weather, Meter.Create(2820.0), Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
            if (dFlat > 0.04 && dFlat < 0.22)
                break;
        }

        IReadOnlyList<(Meter XMeters, Meter ZMeters)> centers = TestTerrainCache.SampleOriginBasinStreamCenterlines(field);
        Meter creekX = centers[0].XMeters;
        Meter creekZ = centers[0].ZMeters;
        for (int i = 0; i < centers.Count; i++)
        {
            if (field.WaterAt(centers[i].XMeters, centers[i].ZMeters).WaterDepthMeters > SnowpackPhysics.OpenWaterSnowMeltDepthMeters)
            {
                creekX = centers[i].XMeters;
                creekZ = centers[i].ZMeters;
                break;
            }
        }

        // Probe both +X and +Z bank directions and verify adjacent 0.15 m steps have zero stair-step cliffs.
        foreach ((double dx, double dz) in new[] { (1.0, 0.0), (0.0, 1.0) })
        {
            double prevDepth = MicroShelterField.ComputeSnowSurfaceDepthMeters(
                field, weather, creekX, creekZ, field.ElevationAt(creekX, creekZ)).Meters().ToDisplayDouble();
            for (double off = 0.15; off <= 3.0; off += 0.15)
            {
                Meter qx = creekX + Meter.Create(dx * off);
                Meter qz = creekZ + Meter.Create(dz * off);
                double d = MicroShelterField.ComputeSnowSurfaceDepthMeters(
                    field, weather, qx, qz, field.ElevationAt(qx, qz)).Meters().ToDisplayDouble();
                Assert.True(Math.Abs(d - prevDepth) <= 0.16,
                    $"Expected smooth shoreline taper without stair-step cliffs at offset={off:F2} m ({prevDepth:F3} -> {d:F3} m).");
                prevDepth = d;
            }
        }
    }

    [Fact]
    public void TerrainWorld_SnowSupport_ModulatesPandolfLocomotionCostInWeakSnow()
    {
        TerrainField field = TestTerrainCache.CreateFastStageA(20260412);
        SpeedMps gentlePace = SpeedMps.Create(Meter.Create(0.8), Second.Create(1.0));

        // Start on dry meadow ground (100, 0) clear of the origin rill on the L2=18 m hydrology lattice.
        Meter startX = Meter.Create(100.0);
        Meter startZ = Meter.Zero;
        var openWorld = new TerrainWorld(field, new BodyState(),
            new TerrainWorldState { PositionXMeters = startX, PositionZMeters = startZ },
            new WorldClock(HourOfDay.Hours(11.0)), WorldSeconds.Seconds(0.25))
        {
            UseDynamicWeather = true,
        };
        openWorld.Weather.Reset(startDayOfYear: Fraction.Of(45.0), startHourOfDay: HourOfDay.Hours(11.0));
        openWorld.Weather.Override = RockiesWeatherOverride.WinterSnowstorm;
        openWorld.SyncDynamicEnvironment();

        var weakWorld = new TerrainWorld(field, new BodyState(),
            new TerrainWorldState { PositionXMeters = startX, PositionZMeters = startZ },
            new WorldClock(HourOfDay.Hours(11.0)), WorldSeconds.Seconds(0.25))
        {
            UseDynamicWeather = true,
        };
        weakWorld.Weather.Reset(startDayOfYear: Fraction.Of(45.0), startHourOfDay: HourOfDay.Hours(11.0));
        weakWorld.Weather.Override = RockiesWeatherOverride.WinterSnowstorm;
        var cell = new CellState(CellCoord.FromWorld(startX, startZ), CellDetailLevel.Procedural);
        cell.Features.Add(new WorldFeature
        {
            Id = "test-depth-hoar-boulder",
            Kind = FeatureKind.Boulder,
            XMeters = startX,
            ZMeters = startZ + Meter.Create(1.4),
            HeightMeters = Meter.Create(2.0),
            ScaleFrac = Fraction.One,
        });
        weakWorld.Cells.Commit(cell);
        weakWorld.SyncDynamicEnvironment();

        Assert.True(openWorld.CurrentSnowSupport.SnowDepthMeters >= Meter.Create(0.10));
        Assert.True(weakWorld.CurrentSnowSupport.WeakZoneFrac > openWorld.CurrentSnowSupport.WeakZoneFrac);
        Assert.True(weakWorld.CurrentSnowSupport.BootSinkageMeters > openWorld.CurrentSnowSupport.BootSinkageMeters);
        Assert.True(weakWorld.CurrentSnowSupport.PandolfTerrainMultiplier > openWorld.CurrentSnowSupport.PandolfTerrainMultiplier);

        openWorld.SetMovement(gentlePace, Fraction.One, Fraction.Zero, LoadKg.Zero, LoadKg.Zero);
        weakWorld.SetMovement(gentlePace, Fraction.One, Fraction.Zero, LoadKg.Zero, LoadKg.Zero);
        openWorld.Advance(Second.Create(1.0));
        weakWorld.Advance(Second.Create(1.0));

        Assert.NotNull(openWorld.LastTick);
        Assert.NotNull(weakWorld.LastTick);
        Assert.True(weakWorld.LastTick!.EffortWatts > openWorld.LastTick!.EffortWatts,
            $"Expected weak-snow walking effort ({weakWorld.LastTick!.EffortWatts}) > open-snow effort ({openWorld.LastTick!.EffortWatts}).");
    }

    [Fact]
    public void GaitAndBody_OverrideTerrainMultiplier_DoesNotDoubleApplyLoadSinkage()
    {
        MassKg mass = Energy.MassKg;
        LoadKg pack = LoadKg.Kg(Fraction.Of(25.0));
        SpeedMps pace = SpeedMps.Create(Meter.Create(1.0), Second.Create(1.0));
        GradePct grade = GradePct.Pct(0.0);
        TerrainMultiplier overrideMult = TerrainMultiplier.Fraction(Fraction.Of(2.5));

        PowerW directNoDoubleCount = Gait.CostWatts(
            mass, pack, pace, grade, Fraction.One, EimdPct.Zero, overrideMult,
            TerrainIncludesLoadSinkage: true);
        PowerW doubleCounted = Gait.CostWatts(
            mass, pack, pace, grade, Fraction.One, EimdPct.Zero, overrideMult,
            TerrainIncludesLoadSinkage: false);

        Assert.True(directNoDoubleCount < doubleCounted,
            $"Expected non-double-counted effort ({directNoDoubleCount}) < double-counted ({doubleCounted}).");

        var body = new Body();
        var ctx = new SimContext
        {
            SurfaceName = "snow",
            OverrideTerrainMultiplier = overrideMult,
        };
        PerformResult result = body.Perform(new Walk(pace, grade, pack), ctx, WorldHours.Hours(1.0 / 3600.0));
        Assert.True(result.Performed);
        Assert.NotNull(result.Tick);
        Assert.Equal(directNoDoubleCount.W().ToDisplayDouble(), result.Tick!.EffortWatts.W().ToDisplayDouble(), precision: 4);

        var estBody = new Body();
        (SpeedMps estPace, PowerW estEffort) = estBody.EstimateLocomotion(
            pace, grade, pack, LoadKg.Zero, "snow", HourOfDay.Hours(12.0), overrideMult);
        Assert.Equal(pace.Mps().ToDisplayDouble(), estPace.Mps().ToDisplayDouble(), precision: 4);
        Assert.Equal(directNoDoubleCount.W().ToDisplayDouble(), estEffort.W().ToDisplayDouble(), precision: 4);
    }

    [Fact]
    public void ComputeSnowTerrainMultiplier_MatchesRichmond2019CubicCurveAndCapsAtHipSinkage()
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
            Assert.Equal(expectedEta, eta.Fraction().ToDisplayDouble(), precision: 4);
        }

        // Extreme snowpack depth (> 1.10 m) stays bounded at hip sinkage (<= 110 cm) and finite in Body locomotion.
        SnowSupportSample extreme = SnowpackPhysics.EvaluateSnowSupport(
            Meter.Create(3.5),
            DensityKgPerM3.KgPerM3(140.0),
            Fraction.One,
            Fraction.Of(0.8),
            Fraction.Zero,
            MassKg.Kg(Fraction.Of(80.0)),
            LoadKg.Kg(Fraction.Of(20.0)));
        Assert.True(extreme.BootSinkageMeters <= Meter.Create(1.10));
        TerrainMultiplier etaAt110 = SnowpackPhysics.ComputeSnowTerrainMultiplier(Meter.Create(1.10));
        Assert.Equal(etaAt110.Fraction().ToDisplayDouble(), extreme.PandolfTerrainMultiplier.Fraction().ToDisplayDouble(), precision: 4);

        var body = new Body();
        (SpeedMps estPace, PowerW estEffort) = body.EstimateLocomotion(
            SpeedMps.Mps(Fraction.Of(1.5)),
            GradePct.Pct(0.0),
            LoadKg.Kg(Fraction.Of(20.0)),
            LoadKg.Zero,
            "snow",
            HourOfDay.Hours(12.0),
            extreme.PandolfTerrainMultiplier,
            SnowpackPhysics.ComputeSnowKinematicMaxSpeedMps(extreme.BootSinkageMeters, DensityKgPerM3.KgPerM3(140.0)));
        Assert.True(double.IsFinite(estPace.Mps().ToDisplayDouble()) && estPace > SpeedMps.Zero);
        Assert.True(double.IsFinite(estEffort.W().ToDisplayDouble()) && estEffort > PowerW.Zero);
    }

    [Fact]
    public void ComputeSnowKinematicMaxSpeedMps_ReducesMonotonicallyFromFirmCrustToDeepPostholing()
    {
        DensityKgPerM3 density = DensityKgPerM3.KgPerM3(350.0);
        SpeedMps firmCrust = SnowpackPhysics.ComputeSnowKinematicMaxSpeedMps(Meter.Create(0.02), density);
        SpeedMps shallow = SnowpackPhysics.ComputeSnowKinematicMaxSpeedMps(Meter.Create(0.15), density);
        SpeedMps knee = SnowpackPhysics.ComputeSnowKinematicMaxSpeedMps(Meter.Create(0.30), density);
        SpeedMps deep = SnowpackPhysics.ComputeSnowKinematicMaxSpeedMps(Meter.Create(0.60), density);
        SpeedMps waist = SnowpackPhysics.ComputeSnowKinematicMaxSpeedMps(Meter.Create(0.80), density);

        Assert.Equal(5.30, firmCrust.Mps().ToDisplayDouble(), precision: 3);
        Assert.True(firmCrust > shallow);
        Assert.True(shallow > knee);
        Assert.True(knee > deep);
        Assert.True(deep > waist);
        Assert.True(deep <= SpeedMps.Mps(Fraction.Of(0.40)),
            $"Expected 60 cm sinkage max kinematic speed <= 0.40 m/s, got {deep}.");
        Assert.True(waist >= SpeedMps.Mps(Fraction.Of(0.12)),
            $"Expected 80 cm sinkage max kinematic speed >= 0.12 m/s crawl floor, got {waist}.");
    }

    [Fact]
    public void TerrainWorld_DeepPostholingSnow_CapsBurstBelowTwoKmhAndSustainsAtpAerobicBand()
    {
        TerrainField field = TestTerrainCache.CreateFastStageA(42);
        // Locate a flat high-montane corridor with deep mid-winter powder sustaining >= 0.40 m postholing
        // across the full 180 s aerobic march with a 15 kg pack.
        Meter startX = Meter.Create(100.0);
        Meter startZ = Meter.Zero;
        var probe = new TerrainWorld(field, new BodyState(), new TerrainWorldState(),
            new WorldClock(HourOfDay.Hours(11.0)), WorldSeconds.Seconds(0.25))
        { UseDynamicWeather = true };
        probe.Weather.Reset(startDayOfYear: Fraction.Of(25.0), startHourOfDay: HourOfDay.Hours(12.0));
        probe.Weather.Override = RockiesWeatherOverride.WinterSnowstorm;
        probe.SetMovement(SpeedMps.Zero, Fraction.One, Fraction.Zero, LoadKg.Zero, LoadKg.Kg(Fraction.Of(15.0)));
        bool foundCorridor = false;
        for (int gz = -3600; gz <= 3600 && !foundCorridor; gz += 120)
        {
            for (int gx = -3600; gx <= 3600 && !foundCorridor; gx += 120)
            {
                double g0 = Math.Abs(field.GradeAlong(Meter.Create(gx), Meter.Create(gz), Fraction.One, Fraction.Zero).Percent().ToDisplayDouble());
                double g1 = Math.Abs(field.GradeAlong(Meter.Create(gx + 20.0), Meter.Create(gz), Fraction.One, Fraction.Zero).Percent().ToDisplayDouble());
                double g2 = Math.Abs(field.GradeAlong(Meter.Create(gx + 40.0), Meter.Create(gz), Fraction.One, Fraction.Zero).Percent().ToDisplayDouble());
                if (g0 > 2.5 || g1 > 2.5 || g2 > 2.5) continue;
                probe.State.PositionXMeters = Meter.Create(gx);
                probe.State.PositionZMeters = Meter.Create(gz);
                probe.SyncDynamicEnvironment();
                double s0 = probe.CurrentSnowSupport.BootSinkageMeters.Meters().ToDisplayDouble();
                if (s0 < 0.42 || s0 > 0.58) continue;
                probe.State.PositionXMeters = Meter.Create(gx + 35.0);
                probe.SyncDynamicEnvironment();
                double s1 = probe.CurrentSnowSupport.BootSinkageMeters.Meters().ToDisplayDouble();
                if (s1 >= 0.40 && s1 <= 0.60)
                {
                    startX = Meter.Create(gx);
                    startZ = Meter.Create(gz);
                    foundCorridor = true;
                }
            }
        }
        Assert.True(foundCorridor, "Expected a flat deep-powder postholing corridor on seed 42.");

        var world = new TerrainWorld(field, new BodyState(),
            new TerrainWorldState { PositionXMeters = startX, PositionZMeters = startZ },
            new WorldClock(HourOfDay.Hours(11.0)), WorldSeconds.Seconds(0.25))
        {
            UseDynamicWeather = true,
        };
        world.Weather.Reset(startDayOfYear: Fraction.Of(25.0), startHourOfDay: HourOfDay.Hours(12.0));
        world.Weather.Override = RockiesWeatherOverride.WinterSnowstorm;
        world.SetMovement(SpeedMps.Zero, Fraction.One, Fraction.Zero, LoadKg.Zero, LoadKg.Kg(Fraction.Of(15.0)));
        world.SyncDynamicEnvironment();

        Assert.True(world.CurrentSnowSupport.BootSinkageMeters >= Meter.Create(0.40),
            $"Expected >= 0.40 m postholing sinkage, got {world.CurrentSnowSupport.BootSinkageMeters}.");

        // Attempt a brisk 1.5 m/s (5.4 km/h) walk with a 15 kg pack: immediate burst is well below 2.0 km/h.
        world.SetMovement(
            SpeedMps.Mps(Fraction.Of(1.5)),
            Fraction.One,
            Fraction.Zero,
            LoadKg.Zero,
            LoadKg.Kg(Fraction.Of(15.0)));
        Assert.True(world.CreditedSpeedMps.Kmh().ToDisplayDouble() < 2.0,
            $"Expected initial postholing burst < 2.0 km/h, got {world.CreditedSpeedMps.Kmh():F2} km/h.");

        // Advance 180 s so W' drains to sustainable aerobic critical power in deep snow; speed settles in ATP 3-90.97 0.5-1.0 km/h band.
        world.Advance(Second.Create(180.0));
        double sustainedKmh = world.CreditedSpeedMps.Kmh().ToDisplayDouble();
        Assert.InRange(sustainedKmh, 0.35, 1.15);
    }
}
