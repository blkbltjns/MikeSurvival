using System;
using System.Collections.Generic;

namespace MikeSurvival.Model.Tests;

public sealed class RockiesGeologyFieldTests
{
    [Fact]
    public void InfiniteWorldSampling_IsDeterministicAcrossPositiveAndNegativeCoordinates()
    {
        var fieldA = new RockiesGeologyField(seed: 20260412);
        var fieldB = new RockiesGeologyField(seed: 20260412);
        var fieldOther = new RockiesGeologyField(seed: 99991111);

        double[] coords = { -2400.0, -735.5, -120.0, 0.0, 185.25, 1140.0, 2650.0 };
        bool anySeedDifference = false;

        foreach (double x in coords)
        {
            foreach (double z in coords)
            {
                Meter xm = Meter.Create(x);
                Meter zm = Meter.Create(z);

                RockiesGeologySample a = fieldA.SampleAt(xm, zm);
                RockiesGeologySample b = fieldB.SampleAt(xm, zm);
                RockiesGeologySample other = fieldOther.SampleAt(xm, zm);

                Assert.Equal(a.BedrockElevMeters, b.BedrockElevMeters);
                Assert.Equal(a.RegolithSoilThicknessMeters, b.RegolithSoilThicknessMeters);
                Assert.Equal(a.SurfaceElevMeters, b.SurfaceElevMeters);
                Assert.Equal(a.RockTensileStrengthMpa, b.RockTensileStrengthMpa);
                Assert.Equal(a.FractureWeaknessFrac, b.FractureWeaknessFrac);
                Assert.Equal(a.BedrockErodibilityFactor, b.BedrockErodibilityFactor);
                Assert.Equal(a.BaseGrainD50Meters, b.BaseGrainD50Meters);
                Assert.Equal(a.EffectiveAslMeters, b.EffectiveAslMeters);

                if (Math.Abs(a.RockTensileStrengthMpa - other.RockTensileStrengthMpa) > 0.05f)
                    anySeedDifference = true;
            }
        }

        Assert.True(anySeedDifference, "Expected different world seeds to yield distinct lithology.");
    }

    [Fact]
    public void HardGraniteRibs_HaveHigherTensileStrengthAndLowerErodibilityThanFractureZones()
    {
        var field = new RockiesGeologyField(seed: 20260412);

        float maxStrengthMpa = float.MinValue;
        float minErodibilityOnRib = float.MaxValue;
        float minStrengthMpa = float.MaxValue;
        double maxFractureFrac = double.MinValue;
        float maxErodibilityInFault = float.MinValue;

        for (double x = -360.0; x <= 360.0; x += 6.0)
        {
            for (double z = -360.0; z <= 360.0; z += 6.0)
            {
                RockiesGeologySample sample = field.SampleAt(Meter.Create(x), Meter.Create(z));
                double frac = sample.FractureWeaknessFrac.ToDisplayDouble();

                if (sample.RockTensileStrengthMpa > maxStrengthMpa)
                {
                    maxStrengthMpa = sample.RockTensileStrengthMpa;
                    minErodibilityOnRib = sample.BedrockErodibilityFactor;
                }

                if (frac > maxFractureFrac)
                {
                    maxFractureFrac = frac;
                    minStrengthMpa = Math.Min(minStrengthMpa, sample.RockTensileStrengthMpa);
                    maxErodibilityInFault = Math.Max(maxErodibilityInFault, sample.BedrockErodibilityFactor);
                }
            }
        }

        Assert.InRange(maxStrengthMpa, 12.0f, 15.0f);
        Assert.InRange(minStrengthMpa, 1.5f, 3.9f);
        Assert.True(maxFractureFrac >= 0.80, $"Expected strong fault weakness >= 0.80, got {maxFractureFrac:F3}");
        Assert.True(
            maxErodibilityInFault > minErodibilityOnRib * 20f,
            $"Expected fracture-zone erodibility ({maxErodibilityInFault:F2}) >> granite rib erodibility ({minErodibilityOnRib:F3})");
    }

    [Fact]
    public void NorthFacingSlopes_HoldThickerRegolithThanSouthFacingSlopes()
    {
        // Pure east-west ridge along Z = 0: height peaks at Z = 0, slopes down toward -Z (North) and +Z (South).
        static Meter EastWestRidgeElev(Meter _, Meter z)
        {
            double zm = z.Meters().ToDisplayDouble();
            double h = 80.0 * Math.Exp(-(zm * zm) / (2.0 * 90.0 * 90.0)) + 20.0;
            return Meter.Create(h);
        }

        var field = new RockiesGeologyField(seed: 20260412, sampleElevationMeters: EastWestRidgeElev);

        double northRegolithSum = 0.0;
        double southRegolithSum = 0.0;
        int pairs = 0;

        for (double x = -300.0; x <= 300.0; x += 60.0)
        {
            // North-facing side (z < 0, e.g. -60 m): slope descends toward -Z (North).
            // South-facing side (z > 0, e.g. +60 m): slope descends toward +Z (South).
            RockiesGeologySample northFacing = field.SampleAt(Meter.Create(x), Meter.Create(-60.0));
            RockiesGeologySample southFacing = field.SampleAt(Meter.Create(x), Meter.Create(60.0));

            double nThick = northFacing.RegolithSoilThicknessMeters.Meters().ToDisplayDouble();
            double sThick = southFacing.RegolithSoilThicknessMeters.Meters().ToDisplayDouble();
            Assert.True(nThick > sThick + 0.15,
                $"At x={x}: expected north-facing regolith ({nThick:F2} m) > south-facing ({sThick:F2} m)");

            northRegolithSum += nThick;
            southRegolithSum += sThick;
            pairs++;
        }

        Assert.True(northRegolithSum / pairs > southRegolithSum / pairs + 0.25);
    }

    [Fact]
    public void CollectBuriedBouldersInBounds_IsDeterministicAcrossSignedWorldChunks()
    {
        var fieldA = new RockiesGeologyField(seed: 20260412);
        var fieldB = new RockiesGeologyField(seed: 20260412);

        var negA = new List<GeologyBuriedBoulder>();
        var negB = new List<GeologyBuriedBoulder>();
        fieldA.CollectBuriedBouldersInBounds(Meter.Create(-128.0), Meter.Create(-128.0), Meter.Create(0.0), Meter.Create(0.0), negA);
        fieldB.CollectBuriedBouldersInBounds(Meter.Create(-128.0), Meter.Create(-128.0), Meter.Create(0.0), Meter.Create(0.0), negB);

        Assert.True(negA.Count >= 4, $"Expected multiple deterministic boulders in [-128..0]^2, got {negA.Count}");
        Assert.Equal(negA.Count, negB.Count);
        for (int i = 0; i < negA.Count; i++)
            Assert.Equal(negA[i], negB[i]);

        var pos = new List<GeologyBuriedBoulder>();
        fieldA.CollectBuriedBouldersInBounds(Meter.Create(128.0), Meter.Create(64.0), Meter.Create(256.0), Meter.Create(192.0), pos);
        Assert.True(pos.Count >= 4, $"Expected multiple deterministic boulders in [128..256]x[64..192], got {pos.Count}");

        bool sawCobble = false;
        bool sawMedium = false;
        bool sawBoulder = false;
        foreach (GeologyBuriedBoulder boulder in negA)
        {
            double rM = boulder.RadiusMeters.Meters().ToDisplayDouble();
            double hM = boulder.HeightMeters.Meters().ToDisplayDouble();
            Assert.InRange(rM, 0.08, 2.05);
            Assert.InRange(hM, 0.06, 1.95);
            Assert.Equal(boulder.BaseElevMeters + boulder.HeightMeters, boulder.TopElevMeters);

            if (rM < 0.22) sawCobble = true;
            else if (rM < 0.45) sawMedium = true;
            else sawBoulder = true;

            RockiesGeologySample ground = fieldA.SampleAt(boulder.XMeters, boulder.ZMeters);
            Assert.True(boulder.BaseElevMeters >= ground.BedrockElevMeters);
            Meter thresh = Meter.Min(Meter.Create(0.10), boulder.HeightMeters * Fraction.Of(0.35));
            Assert.False(RockiesGeologyField.ShouldExhume(boulder, boulder.TopElevMeters - thresh * Fraction.Of(0.5)));
            Assert.True(RockiesGeologyField.ShouldExhume(boulder, boulder.TopElevMeters - thresh - Meter.Create(0.02)));
        }

        Assert.True(sawCobble, "Expected buried cobbles (< 0.22 m radius) in power-law till spectrum.");
        Assert.True(sawMedium, "Expected buried medium creek stones (0.22-0.45 m radius) in power-law till spectrum.");
        Assert.True(sawBoulder, "Expected buried lag boulders (>= 0.45 m radius) in power-law till spectrum.");

        // Different chunk coordinates must produce distinct boulder IDs.
        Assert.NotEqual(negA[0].Id, pos[0].Id);
    }

    [Fact]
    public void SampleAt_SurfaceElevMetersNeverOvershootsTerrainSurface()
    {
        static Meter FlatBench(Meter _, Meter __) => Meter.Create(25.0);
        var field = new RockiesGeologyField(seed: 20260412, sampleElevationMeters: FlatBench);

        for (double x = -360.0; x <= 360.0; x += 12.0)
        {
            for (double z = -360.0; z <= 360.0; z += 12.0)
            {
                RockiesGeologySample s = field.SampleAt(Meter.Create(x), Meter.Create(z));
                Assert.True(s.SurfaceElevMeters <= Meter.Create(25.0) + Meter.Create(1e-6),
                    $"Geology SurfaceElevMeters ({s.SurfaceElevMeters}) overshot terrain datum 25.0 m at ({x}, {z}).");
            }
        }
    }

    [Fact]
    public void TerrainField_AnchorsBuriedBouldersToCarvedElevation()
    {
        var spine = new TerrainField(20260412, TerrainTopographyProfile.ContinentalDivideSpine);
        // Pick a point and discover macro watershed; geology boulders must sit below carved static surface.
        Meter x0 = Meter.Create(0.0);
        Meter z0 = Meter.Create(0.0);
        spine.MacroWatershed.DiscoverAtWorld(x0, z0);

        var boulders = new List<GeologyBuriedBoulder>();
        spine.Geology.CollectBuriedBouldersInBounds(Meter.Create(-128.0), Meter.Create(-128.0), Meter.Create(128.0), Meter.Create(128.0), boulders);
        Assert.NotEmpty(boulders);
        foreach (GeologyBuriedBoulder b in boulders)
        {
            Meter staticGround = spine.ElevationAt(b.XMeters, b.ZMeters);
            Assert.True(b.TopElevMeters <= staticGround + Meter.Create(0.05),
                $"Buried boulder top ({b.TopElevMeters}) floated above static ground ({staticGround}).");
        }
    }
}
