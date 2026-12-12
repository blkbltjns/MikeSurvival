using System;
using System.Collections.Generic;

namespace MikeSurvival.Model.Tests;

public sealed class MicroShelterFieldTests
{
    private static LocalWindSample MakeAmbientWind(double windXMps, double windZMps)
    {
        double speed = Math.Sqrt(windXMps * windXMps + windZMps * windZMps);
        double azRad = speed > 1e-6 ? Math.Atan2(windXMps, -windZMps) : 0.0;
        if (azRad < 0.0) azRad += Math.PI * 2.0;

        return new LocalWindSample(
            windXMps: SpeedMps.Mps(Fraction.Of(windXMps)),
            windZMps: SpeedMps.Mps(Fraction.Of(windZMps)),
            speedMps: SpeedMps.Mps(Fraction.Of(speed)),
            windAzimuthRad: AngleRad.Radians(azRad),
            shelterIndexSxRad: AngleRad.Zero,
            topographicWeightFrac: Fraction.One,
            thermalSlopeSpeedMps: SpeedMps.Mps(Fraction.Zero),
            snowDriftMultiplierFrac: Fraction.One,
            character: LocalWindCharacter.Valley);
    }

    [Fact]
    public void SolidBoulder_CreatesShortLeePocket_FlankWrapAroundJet_AndWakeTurbulence()
    {
        // Wind blows strictly East (+X) at 10 m/s across a 2 m × 2 m × 2 m solid granite boulder at origin.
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
        Assert.True(leePocket.MeanWindSpeedMps < SpeedMps.Mps(Fraction.Of(5.0)),
            $"Expected < 5.0 m/s (< 0.5x) in 1.0 H lee pocket, got {leePocket.MeanWindSpeedMps}");
        Assert.True(leePocket.TurbulenceIntensityFrac > Fraction.Of(0.18),
            $"Expected elevated wake turbulence (> 0.18) behind solid boulder, got {leePocket.TurbulenceIntensityFrac}");

        Assert.True(flankJet.IsInWrapAroundJet, "Expected flank corridor to be flagged in wrap-around jet.");
        Assert.True(flankJet.MeanWindSpeedMps > SpeedMps.Mps(Fraction.Of(11.5)),
            $"Expected > 11.5 m/s (> 1.15x) in lateral flank jet, got {flankJet.MeanWindSpeedMps}");
    }

    [Fact]
    public void PorousConiferWindbreak_SheltersFartherDownwindWithLowerTurbulenceThanSolidWall()
    {
        LocalWindSample ambient = MakeAmbientWind(10.0, 0.0);
        Meter height = Meter.Create(2.5);
        Meter wideCrossSection = Meter.Create(16.0); // W/H = 6.4 (wide windbreak)
        Meter thickness = Meter.Create(2.0);

        var solidWall = new List<MicroObstacle>
        {
            new MicroObstacle(
                Meter.Zero, Meter.Zero, Meter.Zero,
                wideCrossSection, thickness, height,
                AngleRad.Zero, Fraction.Zero, Fraction.Of(0.20)),
        };

        var porousConifer = new List<MicroObstacle>
        {
            new MicroObstacle(
                Meter.Zero, Meter.Zero, Meter.Zero,
                wideCrossSection, thickness, height,
                AngleRad.Zero, Fraction.Of(0.45), Fraction.Of(0.14)),
        };

        // 10 H downwind = 25.0 m behind the 2.5 m barrier.
        Meter x10H = Meter.Create(25.0);
        MicroShelterSample solid10H = MicroShelterField.Evaluate(
            x10H, Meter.Zero, Meter.Zero, Meter.Create(1.6),
            ambient, Fraction.Zero, Fraction.One, Fraction.Zero, solidWall);
        MicroShelterSample porous10H = MicroShelterField.Evaluate(
            x10H, Meter.Zero, Meter.Zero, Meter.Create(1.6),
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

        Meter leeX = Meter.Create(0.9);
        MicroShelterSample crouching = MicroShelterField.Evaluate(
            leeX, Meter.Zero, Meter.Zero, Meter.Create(0.55),
            ambient, Fraction.Zero, Fraction.One, Fraction.Zero, fallenLog);
        MicroShelterSample standing = MicroShelterField.Evaluate(
            leeX, Meter.Zero, Meter.Zero, Meter.Create(1.60),
            ambient, Fraction.Zero, Fraction.One, Fraction.Zero, fallenLog);

        Assert.True(crouching.MeanWindSpeedMps < standing.MeanWindSpeedMps * Fraction.Of(0.65),
            $"Expected crouching body ({crouching.MeanWindSpeedMps}) to get substantially stronger log shelter than standing ({standing.MeanWindSpeedMps}).");
        Assert.True(crouching.MeanWindSpeedMps < SpeedMps.Mps(Fraction.Of(4.0)),
            $"Expected crouching behind 0.65 m log to halve 8 m/s wind, got {crouching.MeanWindSpeedMps}");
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
        double matchedMean = wakeSample.MeanWindSpeedMps.Mps().ToDisplayDouble();
        MicroShelterSample openMatched = MicroShelterField.Evaluate(
            Meter.Zero, Meter.Zero, Meter.Zero, Meter.Create(1.6),
            MakeAmbientWind(matchedMean, 0.0), Fraction.Zero, Fraction.One, Fraction.Zero, Array.Empty<MicroObstacle>());

        Assert.True(wakeSample.TurbulenceIntensityFrac > openMatched.TurbulenceIntensityFrac + Fraction.Of(0.15),
            $"Expected strong excess wake turbulence in solid-wall shear zone, got {wakeSample.TurbulenceIntensityFrac}");
        Assert.True(wakeSample.EffectiveConvectiveWindMps > openMatched.EffectiveConvectiveWindMps * Fraction.Of(1.15),
            $"Expected turbulent wake convective wind ({wakeSample.EffectiveConvectiveWindMps}) > matched calm open flow ({openMatched.EffectiveConvectiveWindMps}).");
    }
}
