using System;
using System.Collections.Generic;
using System.Linq;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class MicroShelterFieldTests
{
    private static LocalWindSample MakeAmbientWind(double windXMps, double windZMps)
    {
        double speedMps = Math.Sqrt(windXMps * windXMps + windZMps * windZMps);
        double azimuthRad = speedMps > 1e-6 ? Math.Atan2(windXMps, -windZMps) : 0.0;
        if (azimuthRad < 0.0) azimuthRad += Math.PI * 2.0;

        return new LocalWindSample(
            WindXMps: TestValues.Mps(windXMps),
            WindZMps: TestValues.Mps(windZMps),
            SpeedMps: TestValues.Mps(speedMps),
            WindAzimuthRadians: AngleRad.Radians(azimuthRad),
            UpwindShelterAngleRadians: AngleRad.Zero,
            TopographicWeightFrac: Fraction.One,
            ThermalSlopeSpeedMps: SpeedMps.Zero,
            SnowDriftMultiplierFrac: Fraction.One,
            Character: LocalWindCharacter.Valley);
    }

    [Fact]
    public void SolidBoulder_CreatesShortLeePocket_FlankWrapAroundJet_AndWakeTurbulence()
    {
        // Wind blows strictly East (+X) at 10 m/s across a 2 m x 2 m x 2 m solid granite boulder at origin.
        LocalWindSample ambient = MakeAmbientWind(10.0, 0.0);
        var boulder = new MicroObstacle(
            centerXMeters: Meter.Zero,
            centerZMeters: Meter.Zero,
            baseElevMeters: Meter.Zero,
            widthMeters: Meter.Create(2.0),
            lengthMeters: Meter.Create(2.0),
            heightMeters: Meter.Create(2.0),
            yawRadians: AngleRad.Zero,
            porosityFrac: Fraction.Zero,
            albedoFrac: Fraction.Of(0.22));
        var obstacles = new List<MicroObstacle> { boulder };

        // 1.0 H leeward pocket (x = 2.0 m, z = 0.0 m): sheltered < 0.5x ambient, elevated wake turbulence.
        MicroShelterSample leePocket = MicroShelterField.Evaluate(
            Meter.Create(2.0), Meter.Zero, Meter.Zero, Meter.Create(1.6),
            ambient, Fraction.Zero, Fraction.One, Fraction.Zero, obstacles);

        // Lateral flank (x = 0.5 m, z = 1.65 m): horseshoe wrap-around jet accelerates > 1.15x ambient.
        MicroShelterSample flankJet = MicroShelterField.Evaluate(
            Meter.Create(0.5), Meter.Zero, Meter.Create(1.65), Meter.Create(1.6),
            ambient, Fraction.Zero, Fraction.One, Fraction.Zero, obstacles);

        Assert.True(leePocket.IsInLeePocket, "Expected 1.0 H lee behind boulder to be flagged in lee pocket.");
        Assert.True(leePocket.MeanWindSpeedMps < TestValues.Mps(5.0),
            $"Expected < 5.0 m/s (< 0.5x) in 1.0 H lee pocket, got {leePocket.MeanWindSpeedMps}.");
        Assert.True(leePocket.TurbulenceIntensityFrac > Fraction.Of(0.18),
            $"Expected elevated wake turbulence (> 0.18) behind solid boulder, got {leePocket.TurbulenceIntensityFrac}.");

        Assert.True(flankJet.IsInWrapAroundJet, "Expected flank corridor to be flagged in wrap-around jet.");
        Assert.True(flankJet.MeanWindSpeedMps > TestValues.Mps(11.5),
            $"Expected > 11.5 m/s (> 1.15x) in lateral flank jet, got {flankJet.MeanWindSpeedMps}.");
    }

    [Fact]
    public void PorousConiferWindbreak_SheltersFartherDownwindWithLowerTurbulenceThanSolidWall()
    {
        LocalWindSample ambient = MakeAmbientWind(10.0, 0.0);
        Meter heightMeters = Meter.Create(2.5);
        Meter wideCrossSectionMeters = Meter.Create(16.0); // W/H = 6.4 (wide windbreak)
        Meter thicknessMeters = Meter.Create(2.0);

        var solidWall = new List<MicroObstacle>
        {
            new MicroObstacle(
                Meter.Zero, Meter.Zero, Meter.Zero,
                wideCrossSectionMeters, thicknessMeters, heightMeters,
                AngleRad.Zero, Fraction.Zero, Fraction.Of(0.20)),
        };

        var porousConifer = new List<MicroObstacle>
        {
            new MicroObstacle(
                Meter.Zero, Meter.Zero, Meter.Zero,
                wideCrossSectionMeters, thicknessMeters, heightMeters,
                AngleRad.Zero, Fraction.Of(0.45), Fraction.Of(0.14)),
        };

        // 10 H downwind = 25.0 m behind the 2.5 m barrier.
        Meter downwind10HMeters = Meter.Create(25.0);
        MicroShelterSample solid10H = MicroShelterField.Evaluate(
            downwind10HMeters, Meter.Zero, Meter.Zero, Meter.Create(1.6),
            ambient, Fraction.Zero, Fraction.One, Fraction.Zero, solidWall);
        MicroShelterSample porous10H = MicroShelterField.Evaluate(
            downwind10HMeters, Meter.Zero, Meter.Zero, Meter.Create(1.6),
            ambient, Fraction.Zero, Fraction.One, Fraction.Zero, porousConifer);

        Assert.True(porous10H.MeanWindSpeedMps < solid10H.MeanWindSpeedMps,
            $"Expected porous 0.45 windbreak at 10 H ({porous10H.MeanWindSpeedMps}) < solid wall ({solid10H.MeanWindSpeedMps}).");
        Assert.True(porous10H.TurbulenceIntensityFrac < solid10H.TurbulenceIntensityFrac,
            $"Expected lower wake turbulence behind porous windbreak ({porous10H.TurbulenceIntensityFrac}) than solid wall ({solid10H.TurbulenceIntensityFrac}).");
    }

    [Fact]
    public void LowFallenLog_SheltersCrouchingBodyMoreThanStandingBody()
    {
        LocalWindSample ambient = MakeAmbientWind(8.0, 0.0);
        // Log lying along Z (Yaw = pi/2 so length 4.0 m faces cross-wind across X flow).
        var fallenLog = new List<MicroObstacle>
        {
            new MicroObstacle(
                Meter.Zero, Meter.Zero, Meter.Zero,
                Meter.Create(0.65), Meter.Create(4.0), Meter.Create(0.65),
                AngleRad.Radians(Math.PI * 0.5), Fraction.Zero, Fraction.Of(0.18)),
        };

        Meter leeXMeters = Meter.Create(0.9);
        MicroShelterSample crouching = MicroShelterField.Evaluate(
            leeXMeters, Meter.Zero, Meter.Zero, Meter.Create(0.55),
            ambient, Fraction.Zero, Fraction.One, Fraction.Zero, fallenLog);
        MicroShelterSample standing = MicroShelterField.Evaluate(
            leeXMeters, Meter.Zero, Meter.Zero, Meter.Create(1.60),
            ambient, Fraction.Zero, Fraction.One, Fraction.Zero, fallenLog);

        Assert.True(crouching.MeanWindSpeedMps < standing.MeanWindSpeedMps * Fraction.Of(0.65),
            $"Expected crouching body ({crouching.MeanWindSpeedMps}) to get substantially stronger log shelter than standing ({standing.MeanWindSpeedMps}).");
        Assert.True(crouching.MeanWindSpeedMps < TestValues.Mps(4.0),
            $"Expected crouching behind 0.65 m log to halve 8 m/s wind, got {crouching.MeanWindSpeedMps}.");
    }

    [Fact]
    public void ObstacleAndSnowbank_BlockDirectSunAndSunlitSnowbankAddsReflectedGain()
    {
        LocalWindSample calm = MakeAmbientWind(1.0, 0.0);
        // Low southern sun (+Z South, elevation ~26.6 deg: sunDir = (0, 0.5, 1.0)).
        Fraction sunX = Fraction.Zero;
        Fraction sunY = Fraction.Of(0.5);
        Fraction sunZ = Fraction.One;

        // 1. Obstacle directly south (z = +3.0 m) between low sun and survivor at origin blocks direct sun.
        var graniteSouth = new List<MicroObstacle>
        {
            new MicroObstacle(
                Meter.Zero, Meter.Create(3.0), Meter.Zero,
                Meter.Create(3.0), Meter.Create(3.0), Meter.Create(3.0),
                AngleRad.Zero, Fraction.Zero, Fraction.Of(0.22)),
        };
        var snowbankSouth = new List<MicroObstacle>
        {
            new MicroObstacle(
                Meter.Zero, Meter.Create(3.0), Meter.Zero,
                Meter.Create(3.0), Meter.Create(3.0), Meter.Create(3.0),
                AngleRad.Zero, Fraction.Zero, Fraction.Of(0.72)),
        };

        MicroShelterSample shadedByGranite = MicroShelterField.Evaluate(
            Meter.Zero, Meter.Zero, Meter.Zero, Meter.Create(1.6),
            calm, sunX, sunY, sunZ, graniteSouth);
        MicroShelterSample shadedBySnowbank = MicroShelterField.Evaluate(
            Meter.Zero, Meter.Zero, Meter.Zero, Meter.Create(1.6),
            calm, sunX, sunY, sunZ, snowbankSouth);

        Assert.True(shadedByGranite.IsShadedByObstacle);
        Assert.Equal(Fraction.Zero, shadedByGranite.DirectSunTransmitFrac);
        Assert.Equal(Fraction.Zero, shadedBySnowbank.DirectSunTransmitFrac);
        Assert.True(shadedBySnowbank.SkyViewFactorFrac < Fraction.One);

        // 2. Obstacle directly north (z = -3.0 m): sunlit south-facing snowbank reflects far more than granite.
        var graniteNorth = new List<MicroObstacle>
        {
            new MicroObstacle(
                Meter.Zero, Meter.Create(-3.0), Meter.Zero,
                Meter.Create(3.0), Meter.Create(3.0), Meter.Create(3.0),
                AngleRad.Zero, Fraction.Zero, Fraction.Of(0.22)),
        };
        var snowbankNorth = new List<MicroObstacle>
        {
            new MicroObstacle(
                Meter.Zero, Meter.Create(-3.0), Meter.Zero,
                Meter.Create(3.0), Meter.Create(3.0), Meter.Create(3.0),
                AngleRad.Zero, Fraction.Zero, Fraction.Of(0.72)),
        };

        MicroShelterSample sunlitGranite = MicroShelterField.Evaluate(
            Meter.Zero, Meter.Zero, Meter.Zero, Meter.Create(1.6),
            calm, sunX, sunY, sunZ, graniteNorth);
        MicroShelterSample sunlitSnowbank = MicroShelterField.Evaluate(
            Meter.Zero, Meter.Zero, Meter.Zero, Meter.Create(1.6),
            calm, sunX, sunY, sunZ, snowbankNorth);

        Assert.Equal(Fraction.One, sunlitSnowbank.DirectSunTransmitFrac);
        Assert.True(sunlitSnowbank.ReflectedSolarGainFrac > sunlitGranite.ReflectedSolarGainFrac * Fraction.Of(2.5),
            $"Expected sunlit snowbank reflection ({sunlitSnowbank.ReflectedSolarGainFrac}) >> granite ({sunlitGranite.ReflectedSolarGainFrac}).");
    }

    [Fact]
    public void EffectiveConvectiveWind_PenalizesTurbulentWakeOverCalmFlowAtSameMeanSpeed()
    {
        var solidWall = new List<MicroObstacle>
        {
            new MicroObstacle(
                Meter.Zero, Meter.Zero, Meter.Zero,
                Meter.Create(16.0), Meter.Create(2.0), Meter.Create(2.5),
                AngleRad.Zero, Fraction.Zero, Fraction.Of(0.20)),
        };

        // Evaluate inside the turbulent shear reattachment wake at ~5 H (12.5 m) behind a solid wall.
        MicroShelterSample wakeSample = MicroShelterField.Evaluate(
            Meter.Create(12.5), Meter.Zero, Meter.Zero, Meter.Create(1.6),
            MakeAmbientWind(10.0, 0.0), Fraction.Zero, Fraction.One, Fraction.Zero, solidWall);

        // Open flow matched to the exact same MeanWindSpeedMps as the turbulent wake.
        double matchedMeanMps = wakeSample.MeanWindSpeedMps.Mps().ToDisplayDouble();
        MicroShelterSample openMatched = MicroShelterField.Evaluate(
            Meter.Zero, Meter.Zero, Meter.Zero, Meter.Create(1.6),
            MakeAmbientWind(matchedMeanMps, 0.0), Fraction.Zero, Fraction.One, Fraction.Zero, Array.Empty<MicroObstacle>());

        Assert.True(wakeSample.TurbulenceIntensityFrac > openMatched.TurbulenceIntensityFrac + Fraction.Of(0.15),
            $"Expected strong excess wake turbulence in solid-wall shear zone, got {wakeSample.TurbulenceIntensityFrac}.");
        Assert.True(wakeSample.EffectiveConvectiveWindMps > openMatched.EffectiveConvectiveWindMps * Fraction.Of(1.15),
            $"Expected turbulent wake convective wind ({wakeSample.EffectiveConvectiveWindMps}) > matched calm open flow ({openMatched.EffectiveConvectiveWindMps}).");
    }

    [Fact]
    public void MicroShelterField_ShorelineTapering_IsSmoothForThinSnowpack()
    {
        using TerrainField field = TestTerrainCache.CreateWithCachedStageB(20260412);
        using var flood = new LiveFlood(field);
        var (creekXMeters, creekZMeters, _) = flood.Stations.First(
            s => s.Flow.WaterDepthMeters > SnowpackPhysics.OpenWaterSnowMeltDepthMeters);
        Meter creekElevAslMeters = field.Geology.SampleEffectiveAslMeters(field.ElevationAt(creekXMeters, creekZMeters));

        // Warm spring weather evaluated at the creek's actual ASL elevation until the flat snowpack
        // reaches the thin-pack band (0.04..0.22 m).
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: creekElevAslMeters,
            startDayOfYear: Fraction.Of(75.0),
            startHourOfDay: HourOfDay.Hours(14.0))
        {
            Override = RockiesWeatherOverride.ClearWarm,
        };

        bool reachedThinBand = false;
        for (int hour = 0; hour < 600; hour++)
        {
            double flatDepthMeters = SnowpackPhysics.ComputeAuthoritativeUnclippedSnowDepthMeters(
                field, weather, creekXMeters, creekZMeters, creekElevAslMeters,
                Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
            if (flatDepthMeters > 0.04 && flatDepthMeters < 0.22)
            {
                reachedThinBand = true;
                break;
            }
            weather.Advance(Second.Create(3600.0), TempDeltaC.DeltaC(6.0));
        }
        Assert.True(reachedThinBand,
            $"Expected warm spring melt at creek ASL ({creekElevAslMeters}) to reach the thin snowpack band (0.04..0.22 m).");

        // Probe both +X and +Z bank directions and verify open water stays bare, adjacent bank holds positive thin snowpack,
        // and adjacent 0.15 m steps have zero stair-step cliffs.
        double maxBankDepthMeters = 0.0;
        foreach ((double dx, double dz) in new[] { (1.0, 0.0), (0.0, 1.0) })
        {
            double prevDepthMeters = SnowpackPhysics.ComputeAuthoritativeSnowSurfaceDepthMeters(
                field, weather, creekXMeters, creekZMeters, field.ElevationAt(creekXMeters, creekZMeters))
                .Meters().ToDisplayDouble();
            Assert.Equal(0.0, prevDepthMeters, 6);

            for (double offsetMeters = 0.15; offsetMeters <= 6.0; offsetMeters += 0.15)
            {
                Meter queryXMeters = creekXMeters + Meter.Create(dx * offsetMeters);
                Meter queryZMeters = creekZMeters + Meter.Create(dz * offsetMeters);
                double depthMeters = SnowpackPhysics.ComputeAuthoritativeSnowSurfaceDepthMeters(
                    field, weather, queryXMeters, queryZMeters, field.ElevationAt(queryXMeters, queryZMeters))
                    .Meters().ToDisplayDouble();
                Assert.True(Math.Abs(depthMeters - prevDepthMeters) <= 0.16,
                    $"Expected smooth shoreline taper without stair-step cliffs at offset={offsetMeters:F2} m ({prevDepthMeters:F3} -> {depthMeters:F3} m).");
                if (depthMeters > maxBankDepthMeters)
                    maxBankDepthMeters = depthMeters;
                prevDepthMeters = depthMeters;
            }
        }

        Assert.InRange(maxBankDepthMeters, 0.02, 0.25);
    }

    [Fact]
    public void SnowbankObstacles_FollowAttachedWatershedSnowSweConsistently()
    {
        using TerrainField terrain = TestTerrainCache.CreateWithCachedStageB(20260412);
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: RockiesWeatherModel.DefaultBaseElevAslMeters,
            startDayOfYear: Fraction.Of(45.0),
            startHourOfDay: HourOfDay.Hours(12.0));
        // Auto override so MicroShelterField queries authoritative 2 m watershed SWE when attached.
        weather.Advance(Second.Create(24.0 * 3600.0), TempDeltaC.DeltaC(-8.0));

        // Flat dry open patch around (100, 0).
        Meter centerXMeters = Meter.Create(100.0);
        Meter centerZMeters = Meter.Zero;
        Meter centerElevAslMeters = terrain.Geology.SampleEffectiveAslMeters(terrain.ElevationAt(centerXMeters, centerZMeters));
        Meter lutSweMeters = weather.SampleSnowSweMeters(centerElevAslMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero);
        Meter lutDepthMeters = SnowpackPhysics.ConvertSweToDepthMeters(
            lutSweMeters, weather.DayOfYear, weather.SampleAirTempC(centerElevAslMeters));
        Assert.True(lutDepthMeters > Meter.Create(0.20), $"Expected non-trivial winter LUT snow depth, got {lutDepthMeters}.");

        // Attach 2 m hydrology with 0.0 m SWE at center and 0.65 m SWE drift mound at explicit mound coordinates (centerX + 4 m, centerZ).
        Meter moundXMeters = centerXMeters + Meter.Create(4.0);
        var driftSource = new DriftMoundWatershedStub(moundXMeters, centerZMeters, Meter.Create(0.65));
        terrain.AttachUnified2mHydrology(driftSource);

        Meter centerSurfaceDepthMeters = SnowpackPhysics.ComputeAuthoritativeSnowSurfaceDepthMeters(
            terrain, weather, centerXMeters, centerZMeters, terrain.ElevationAt(centerXMeters, centerZMeters));
        Meter moundSurfaceDepthMeters = SnowpackPhysics.ComputeAuthoritativeSnowSurfaceDepthMeters(
            terrain, weather, moundXMeters, centerZMeters, terrain.ElevationAt(moundXMeters, centerZMeters));

        Assert.Equal(Meter.Zero, centerSurfaceDepthMeters);
        Assert.True(moundSurfaceDepthMeters > Meter.Create(1.0),
            $"Expected 0.65 m watershed SWE drift mound to yield > 1.0 m snow depth, got {moundSurfaceDepthMeters}.");

        var obstacles = new List<MicroObstacle>();
        MicroShelterField.CollectWorldObstacles(
            terrain, new WorldCellStore(), weather, centerXMeters, centerZMeters, Meter.Create(12.0), obstacles);

        MicroObstacle snowMound = Assert.Single(obstacles, o =>
            Math.Abs((o.CenterXMeters - moundXMeters).Meters().ToDisplayDouble()) < 0.25
            && Math.Abs((o.CenterZMeters - centerZMeters).Meters().ToDisplayDouble()) < 0.25);
        Assert.Equal(0.72, snowMound.AlbedoFrac.ToDisplayDouble(), 6);
        Assert.True(snowMound.HeightMeters >= moundSurfaceDepthMeters * Fraction.Of(0.5),
            $"Expected snowbank mound obstacle height ({snowMound.HeightMeters}) to reflect watershed SWE snowpack ({moundSurfaceDepthMeters}).");
    }

    private sealed class DriftMoundWatershedStub : Unified2mHydrologyStubBase
    {
        private readonly Meter _moundXMeters;
        private readonly Meter _moundZMeters;
        private readonly Meter _moundSweMeters;

        public DriftMoundWatershedStub(Meter moundXMeters, Meter moundZMeters, Meter moundSweMeters)
        {
            _moundXMeters = moundXMeters;
            _moundZMeters = moundZMeters;
            _moundSweMeters = moundSweMeters;
            BumpPublicationRevision();
        }

        public override bool TryApplyInputs(ReadOnlySpan<WaterColumnInput> inputs) => false;

        public override bool TrySampleAt(
            Meter xMeters, Meter zMeters,
            out Meter snowSweMeters, out Fraction soilSaturationFrac, out Meter surfaceDepthMeters,
            out SpeedMps flowSpeedMps, out Fraction flowDirXFrac, out Fraction flowDirZFrac)
        {
            double dxMeters = (xMeters - _moundXMeters).Meters().ToDisplayDouble();
            double dzMeters = (zMeters - _moundZMeters).Meters().ToDisplayDouble();
            snowSweMeters = (dxMeters * dxMeters + dzMeters * dzMeters) < 1.0 ? _moundSweMeters : Meter.Zero;
            soilSaturationFrac = Fraction.Of(0.45);
            surfaceDepthMeters = Meter.Zero;
            flowSpeedMps = SpeedMps.Zero;
            flowDirXFrac = Fraction.Zero;
            flowDirZFrac = Fraction.Zero;
            return true;
        }
    }
}
