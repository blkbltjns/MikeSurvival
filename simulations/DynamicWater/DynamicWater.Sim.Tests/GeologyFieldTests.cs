using System;
using System.Collections.Generic;
using Xunit;

namespace DynamicWater.Sim.Tests;

public sealed class GeologyFieldTests
{
    [Fact]
    public void RockiesGeologyField_IsDeterministicForSameSeed()
    {
        var fieldA = new RockiesGeologyField(seed: 20260412);
        var fieldB = new RockiesGeologyField(seed: 20260412);
        var fieldOther = new RockiesGeologyField(seed: 99991111);

        Assert.Equal(64.0, fieldA.WidthMeters);
        Assert.Equal(48.0, fieldA.LengthMeters);
        Assert.Equal(fieldA.BuriedBoulders.Count, fieldB.BuriedBoulders.Count);

        for (int ix = 0; ix <= 16; ix++)
        {
            double x = ix * (fieldA.WidthMeters / 16.0);
            for (int iz = 0; iz <= 12; iz++)
            {
                double z = iz * (fieldA.LengthMeters / 12.0);
                GeologySample a = fieldA.SampleAt(x, z);
                GeologySample b = fieldB.SampleAt(x, z);

                Assert.Equal(a.BedrockElevMeters, b.BedrockElevMeters);
                Assert.Equal(a.InitialSoilThicknessMeters, b.InitialSoilThicknessMeters);
                Assert.Equal(a.SurfaceElevMeters, b.SurfaceElevMeters);
                Assert.Equal(a.RockTensileStrengthMpa, b.RockTensileStrengthMpa);
                Assert.Equal(a.FractureWeaknessFrac, b.FractureWeaknessFrac);
                Assert.Equal(a.BedrockErodibilityFactor, b.BedrockErodibilityFactor);
                Assert.Equal(a.BaseGrainD50Meters, b.BaseGrainD50Meters);
                Assert.Equal(a.EffectiveAslMeters, b.EffectiveAslMeters);
            }
        }

        for (int i = 0; i < fieldA.BuriedBoulders.Count; i++)
        {
            BuriedBoulder ba = fieldA.BuriedBoulders[i];
            BuriedBoulder bb = fieldB.BuriedBoulders[i];
            Assert.Equal(ba.Id, bb.Id);
            Assert.Equal(ba.XMeters, bb.XMeters);
            Assert.Equal(ba.ZMeters, bb.ZMeters);
            Assert.Equal(ba.BaseElevMeters, bb.BaseElevMeters);
            Assert.Equal(ba.RadiusMeters, bb.RadiusMeters);
            Assert.Equal(ba.HeightMeters, bb.HeightMeters);
            Assert.Equal(ba.IsExhumed, bb.IsExhumed);
        }

        Assert.NotEqual(fieldA.BuriedBoulders[0].XMeters, fieldOther.BuriedBoulders[0].XMeters);
    }

    [Fact]
    public void HardGraniteRibs_HaveHigherTensileStrengthAndLowerErodibilityThanFractureZones()
    {
        var field = new RockiesGeologyField();

        double maxStrengthMpa = double.MinValue;
        double minErodibilityOnRib = double.MaxValue;
        double minStrengthMpa = double.MaxValue;
        double maxFractureFrac = double.MinValue;
        double maxErodibilityInFault = double.MinValue;

        for (double x = 1.0; x < field.WidthMeters; x += 1.0)
        {
            for (double z = 1.0; z < field.LengthMeters; z += 1.0)
            {
                GeologySample sample = field.SampleAt(x, z);

                // Verify Sklar & Dietrich (2004) sigma_T^-2 + Whipple/Molnar plucking formula everywhere.
                double expectedErodibility =
                    Math.Pow(7.0 / sample.RockTensileStrengthMpa, 2.0) *
                    (1.0 + 3.5 * sample.FractureWeaknessFrac);
                Assert.InRange(
                    sample.BedrockErodibilityFactor,
                    expectedErodibility - 1e-9,
                    expectedErodibility + 1e-9);

                if (sample.RockTensileStrengthMpa > maxStrengthMpa)
                {
                    maxStrengthMpa = sample.RockTensileStrengthMpa;
                    minErodibilityOnRib = sample.BedrockErodibilityFactor;
                }

                if (sample.FractureWeaknessFrac > maxFractureFrac)
                {
                    maxFractureFrac = sample.FractureWeaknessFrac;
                    minStrengthMpa = Math.Min(minStrengthMpa, sample.RockTensileStrengthMpa);
                    maxErodibilityInFault = Math.Max(maxErodibilityInFault, sample.BedrockErodibilityFactor);
                }
            }
        }

        Assert.InRange(maxStrengthMpa, 12.0, 15.0);
        Assert.InRange(minStrengthMpa, 1.5, 4.0);
        Assert.True(maxFractureFrac >= 0.85, $"Expected strong fault core weakness >= 0.85, got {maxFractureFrac:F3}");
        Assert.True(
            maxErodibilityInFault > minErodibilityOnRib * 25.0,
            $"Expected fracture-zone erodibility ({maxErodibilityInFault:F2}) >> granite rib erodibility ({minErodibilityOnRib:F3})");
    }

    [Fact]
    public void SoilThickness_IsThinnerOnUpperConvexRidgesAndThickerInValleyTill()
    {
        var field = new RockiesGeologyField();

        // Upper convex ridge crests near headwall flanks.
        GeologySample northWestRidge = field.SampleAt(4.0, 2.5);
        GeologySample southWestRidge = field.SampleAt(4.0, 45.5);

        // Lower U-shaped valley floor filled with Pinedale glacial till.
        GeologySample valleyMid = field.SampleAt(48.0, 24.0);
        GeologySample valleyLower = field.SampleAt(58.0, 24.0);

        Assert.InRange(northWestRidge.SurfaceElevMeters, 23.0, 29.0);
        Assert.InRange(southWestRidge.SurfaceElevMeters, 23.0, 29.0);
        Assert.InRange(valleyLower.SurfaceElevMeters, 3.0, 5.2);

        Assert.InRange(northWestRidge.InitialSoilThicknessMeters, 0.18, 0.55);
        Assert.InRange(southWestRidge.InitialSoilThicknessMeters, 0.18, 0.55);

        Assert.InRange(valleyMid.InitialSoilThicknessMeters, 1.40, 2.80);
        Assert.InRange(valleyLower.InitialSoilThicknessMeters, 1.40, 2.80);

        Assert.True(
            valleyLower.InitialSoilThicknessMeters > northWestRidge.InitialSoilThicknessMeters * 3.0,
            $"Expected valley till ({valleyLower.InitialSoilThicknessMeters:F2} m) > 3x upper ridge regolith ({northWestRidge.InitialSoilThicknessMeters:F2} m)");

        // Valley floor alluvium should be finer than steep rocky ridge substrate.
        Assert.True(
            valleyLower.BaseGrainD50Meters < northWestRidge.BaseGrainD50Meters,
            $"Expected valley floor D50 ({valleyLower.BaseGrainD50Meters:F4} m) finer than ridge D50 ({northWestRidge.BaseGrainD50Meters:F4} m)");
    }

    [Fact]
    public void NorthFacingSlopes_HoldThickerRegolithThanSouthFacingSlopes()
    {
        var field = new RockiesGeologyField();

        double[] sampleXs = { 22.0, 32.0, 42.0 };
        int pairsChecked = 0;

        foreach (double x in sampleXs)
        {
            // North side of valley (z = 8) slopes downhill toward +Z (South-facing).
            // South side of valley (z = 40) slopes downhill toward -Z (North-facing).
            double zSouthFacing = 8.0;
            double zNorthFacing = 40.0;

            double dzAtSouthFacing =
                field.SampleAt(x, zSouthFacing + 0.5).BedrockElevMeters -
                field.SampleAt(x, zSouthFacing - 0.5).BedrockElevMeters;
            double dzAtNorthFacing =
                field.SampleAt(x, zNorthFacing + 0.5).BedrockElevMeters -
                field.SampleAt(x, zNorthFacing - 0.5).BedrockElevMeters;

            Assert.True(dzAtSouthFacing < 0.0, $"Expected z={zSouthFacing} to face South (dz < 0), got {dzAtSouthFacing:F3}");
            Assert.True(dzAtNorthFacing > 0.0, $"Expected z={zNorthFacing} to face North (dz > 0), got {dzAtNorthFacing:F3}");

            GeologySample southFacing = field.SampleAt(x, zSouthFacing);
            GeologySample northFacing = field.SampleAt(x, zNorthFacing);

            Assert.InRange(southFacing.InitialSoilThicknessMeters, 0.25, 0.60);
            Assert.InRange(northFacing.InitialSoilThicknessMeters, 0.65, 1.25);
            Assert.True(
                northFacing.InitialSoilThicknessMeters > southFacing.InitialSoilThicknessMeters + 0.20,
                $"At x={x}: expected north-facing regolith ({northFacing.InitialSoilThicknessMeters:F2} m) > south-facing ({southFacing.InitialSoilThicknessMeters:F2} m)");

            pairsChecked++;
        }

        Assert.Equal(3, pairsChecked);
    }

    [Fact]
    public void BuriedBoulders_RestAboveBedrockAndExhumeWhenSoilErodes()
    {
        var field = new RockiesGeologyField();
        IReadOnlyList<BuriedBoulder> boulders = field.BuriedBoulders;

        Assert.InRange(boulders.Count, 18, 28);

        int buriedCount = 0;
        BuriedBoulder? sampleBuried = null;

        foreach (BuriedBoulder boulder in boulders)
        {
            Assert.InRange(boulder.RadiusMeters, 0.45, 1.35);
            Assert.InRange(boulder.HeightMeters, 0.40, 1.05);

            GeologySample ground = field.SampleAt(boulder.XMeters, boulder.ZMeters);
            Assert.True(
                boulder.BaseElevMeters >= ground.BedrockElevMeters - 1e-6,
                $"Boulder {boulder.Id} base ({boulder.BaseElevMeters:F2} m) below bedrock ({ground.BedrockElevMeters:F2} m)");

            if (!boulder.IsExhumed)
            {
                buriedCount++;
                sampleBuried ??= boulder;
                Assert.True(
                    boulder.TopElevMeters < ground.SurfaceElevMeters,
                    $"Buried boulder {boulder.Id} top ({boulder.TopElevMeters:F2} m) must sit below initial surface ({ground.SurfaceElevMeters:F2} m)");
                Assert.False(field.ShouldExhume(boulder, ground.SurfaceElevMeters));
            }
        }

        Assert.True(buriedCount >= 14, $"Expected at least 14 initially buried boulders, got {buriedCount}");
        Assert.NotNull(sampleBuried);

        // Not yet exhumed when bed is only slightly above TopElevMeters - 0.10 m.
        Assert.False(field.ShouldExhume(sampleBuried!, sampleBuried!.TopElevMeters - 0.05));

        // Exhumed once surrounding bed erodes below TopElevMeters - 0.10 m.
        Assert.True(field.ShouldExhume(sampleBuried!, sampleBuried!.TopElevMeters - 0.15));

        sampleBuried!.IsExhumed = true;
        Assert.False(field.ShouldExhume(sampleBuried!, sampleBuried!.TopElevMeters - 0.50));
    }

    [Fact]
    public void EffectiveAslMeters_MapsMonotonicallyFromSubalpineToAlpine()
    {
        var field = new RockiesGeologyField();

        double valleyAsl = field.SampleEffectiveAslMeters(3.0);
        double ridgeAsl = field.SampleEffectiveAslMeters(28.0);

        Assert.InRange(valleyAsl, 3019.0, 3021.0);
        Assert.InRange(ridgeAsl, 3619.0, 3621.0);

        double prevAsl = double.MinValue;
        for (double elev = 0.0; elev <= 30.0; elev += 2.5)
        {
            double asl = field.SampleEffectiveAslMeters(elev);
            Assert.True(asl > prevAsl, $"Expected monotonic increase at elev={elev}: {asl} <= {prevAsl}");
            prevAsl = asl;
        }

        GeologySample sample = field.SampleAt(18.0, 30.0);
        Assert.Equal(field.SampleEffectiveAslMeters(sample.SurfaceElevMeters), sample.EffectiveAslMeters);
    }
}
