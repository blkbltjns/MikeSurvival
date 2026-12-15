using System;
using System.Collections.Generic;

namespace MikeSurvival.Model.Tests;

public sealed class RockiesGeologyFieldTests
{
    private static Func<Meter, Meter, Meter> RealRockiesElev => TestTerrainCache.GetReadOnly(20260412).RawElevationAt;
    private static Meter RealRockiesDatum => TestTerrainCache.GetReadOnly(20260412).ValleyDatumAslMeters;

    [Fact]
    public void InfiniteWorldSampling_IsDeterministicAcrossPositiveAndNegativeCoordinates()
    {
        var fieldA = new RockiesGeologyField(seed: 20260412, sampleElevationMeters: RealRockiesElev, valleyDatumAslMeters: RealRockiesDatum);
        var fieldB = new RockiesGeologyField(seed: 20260412, sampleElevationMeters: RealRockiesElev, valleyDatumAslMeters: RealRockiesDatum);
        var fieldOther = new RockiesGeologyField(seed: 99991111, sampleElevationMeters: RealRockiesElev, valleyDatumAslMeters: RealRockiesDatum);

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

                if (Math.Abs(a.RockTensileStrengthMpa.ToDisplayDouble() - other.RockTensileStrengthMpa.ToDisplayDouble()) > 0.05)
                    anySeedDifference = true;
            }
        }

        Assert.True(anySeedDifference, "Expected different world seeds to yield distinct lithology.");
    }

    [Fact]
    public void HardGraniteRibs_HaveHigherTensileStrengthAndLowerErodibilityThanFractureZones()
    {
        var field = new RockiesGeologyField(seed: 20260412, sampleElevationMeters: RealRockiesElev, valleyDatumAslMeters: RealRockiesDatum);

        double maxStrengthMpa = double.MinValue;
        double minErodibilityOnRib = double.MaxValue;
        double minStrengthMpa = double.MaxValue;
        double maxFractureFrac = double.MinValue;
        double maxErodibilityInFault = double.MinValue;

        for (double x = -360.0; x <= 360.0; x += 6.0)
        {
            for (double z = -360.0; z <= 360.0; z += 6.0)
            {
                RockiesGeologySample sample = field.SampleAt(Meter.Create(x), Meter.Create(z));
                double frac = sample.FractureWeaknessFrac.ToDisplayDouble();
                double tensileMpa = sample.RockTensileStrengthMpa.ToDisplayDouble();
                double erod = sample.BedrockErodibilityFactor.ToDisplayDouble();

                if (tensileMpa > maxStrengthMpa)
                {
                    maxStrengthMpa = tensileMpa;
                    minErodibilityOnRib = erod;
                }

                if (frac > maxFractureFrac)
                {
                    maxFractureFrac = frac;
                    minStrengthMpa = Math.Min(minStrengthMpa, tensileMpa);
                    maxErodibilityInFault = Math.Max(maxErodibilityInFault, erod);
                }
            }
        }

        Assert.InRange(maxStrengthMpa, 12.0, 15.0);
        Assert.InRange(minStrengthMpa, 1.5, 3.9);
        Assert.True(maxFractureFrac >= 0.80, $"Expected strong fault weakness >= 0.80, got {maxFractureFrac:F3}");
        Assert.True(
            maxErodibilityInFault > minErodibilityOnRib * 20.0,
            $"Expected fracture-zone erodibility ({maxErodibilityInFault:F2}) >> granite rib erodibility ({minErodibilityOnRib:F3})");
    }

    [Fact]
    public void NorthFacingSlopes_HoldThickerRegolithThanSouthFacingSlopes()
    {
        // Pure east-west ridge along Z = 0 at realistic Colorado Front Range montane ASL (~2,900-2,980 m):
        // height peaks at Z = 0, slopes down toward -Z (North) and +Z (South).
        static Meter EastWestRidgeElev(Meter _, Meter z)
        {
            double zm = z.Meters().ToDisplayDouble();
            double h = 2900.0 + 80.0 * Math.Exp(-(zm * zm) / (2.0 * 90.0 * 90.0));
            return Meter.Create(h);
        }

        var field = new RockiesGeologyField(
            seed: 20260412,
            sampleElevationMeters: EastWestRidgeElev,
            valleyDatumAslMeters: RockiesGeologyField.DefaultValleyDatumAslMeters);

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
    public void Incision_ReleasesProlateCoresWithoutCreatingRockVolume()
    {
        var geology = new RockiesGeologyField(seed: 20260412, sampleElevationMeters: RealRockiesElev, valleyDatumAslMeters: RealRockiesDatum);
        var cores = new List<GeologyBuriedBoulder>();
        geology.CollectBuriedBouldersInBounds(Meter.Create(-108), Meter.Create(-108), Meter.Create(108), Meter.Create(108), cores);
        int settled = 0;
        foreach (var core in cores)
        {
            Meter partlyBuried = core.BaseElevMeters + core.HeightMeters * Fraction.Of(0.5);
            Assert.True(RockiesGeologyField.ShouldExhume(core, partlyBuried));
            Assert.Equal(core, core.SettleAtBed(partlyBuried));
            if (core.HeightMeters <= core.RadiusMeters * Fraction.Of(2)) continue;

            Meter bed = core.BaseElevMeters - Meter.Create(0.05);
            var resting = core.SettleAtBed(bed);
            Assert.Equal(core.Id, resting.Id);
            Assert.Equal(bed, resting.BaseElevMeters);
            Assert.True(resting.HeightMeters < core.HeightMeters);
            Assert.True(resting.RadiusMeters > core.RadiusMeters);
            Assert.Equal(resting, resting.SettleAtBed(bed));
            var before = AreaM2.FromRect(core.RadiusMeters, core.RadiusMeters) * core.HeightMeters;
            var after = AreaM2.FromRect(resting.RadiusMeters, resting.RadiusMeters) * resting.HeightMeters;
            Assert.InRange((after / before).ToDisplayDouble(), 1 - 1e-12, 1 + 1e-12);
            settled++;
        }
        Assert.True(settled > 0);
    }

    [Fact]
    public void CollectBuriedBouldersInBounds_IsDeterministicAcrossSignedWorldCells()
    {
        var fieldA = new RockiesGeologyField(seed: 20260412, sampleElevationMeters: RealRockiesElev, valleyDatumAslMeters: RealRockiesDatum);
        var fieldB = new RockiesGeologyField(seed: 20260412, sampleElevationMeters: RealRockiesElev, valleyDatumAslMeters: RealRockiesDatum);

        var negA = new List<GeologyBuriedBoulder>();
        var negB = new List<GeologyBuriedBoulder>();
        fieldA.CollectBuriedBouldersInBounds(Meter.Create(-108.0), Meter.Create(-108.0), Meter.Create(0.0), Meter.Create(0.0), negA);
        fieldB.CollectBuriedBouldersInBounds(Meter.Create(-108.0), Meter.Create(-108.0), Meter.Create(0.0), Meter.Create(0.0), negB);

        Assert.True(negA.Count >= 4, $"Expected multiple deterministic boulders in [-108..0]^2, got {negA.Count}");
        Assert.Equal(negA.Count, negB.Count);
        for (int i = 0; i < negA.Count; i++)
            Assert.Equal(negA[i], negB[i]);

        var pos = new List<GeologyBuriedBoulder>();
        fieldA.CollectBuriedBouldersInBounds(Meter.Create(108.0), Meter.Create(108.0), Meter.Create(216.0), Meter.Create(216.0), pos);
        Assert.True(pos.Count >= 4, $"Expected multiple deterministic boulders in [108..216]^2, got {pos.Count}");

        bool sawCobble = false;
        bool sawMedium = false;
        bool sawBoulder = false;
        bool sawDeepCore = false;
        foreach (GeologyBuriedBoulder boulder in negA)
        {
            double rM = boulder.RadiusMeters.Meters().ToDisplayDouble();
            double hM = boulder.HeightMeters.Meters().ToDisplayDouble();
            Assert.InRange(rM, 0.08, 3.0); // whole cores fit their 6 m parent panel
            Assert.InRange(hM, 0.06, fieldA.SampleAt(boulder.XMeters, boulder.ZMeters)
                .RegolithSoilThicknessMeters.Meters().ToDisplayDouble());
            Assert.Equal(boulder.BaseElevMeters + boulder.HeightMeters, boulder.TopElevMeters);

            if (rM < 0.22) sawCobble = true;
            else if (rM < 0.45) sawMedium = true;
            else sawBoulder = true;

            RockiesGeologySample ground = fieldA.SampleAt(boulder.XMeters, boulder.ZMeters);
            Assert.True(boulder.BaseElevMeters >= ground.BedrockElevMeters);
            Assert.True(boulder.TopElevMeters <= ground.SurfaceElevMeters);
            if (ground.SurfaceElevMeters - boulder.TopElevMeters > boulder.BaseElevMeters - ground.BedrockElevMeters)
                sawDeepCore = true;
            Meter thresh = Meter.Min(Meter.Create(0.10), boulder.HeightMeters * Fraction.Of(0.35));
            Assert.False(RockiesGeologyField.ShouldExhume(boulder, boulder.TopElevMeters - thresh * Fraction.Of(0.5)));
            Assert.True(RockiesGeologyField.ShouldExhume(boulder, boulder.TopElevMeters - thresh - Meter.Create(0.02)));
        }

        Assert.True(sawCobble, "Expected buried cobbles (< 0.22 m radius) in jointed mantle.");
        Assert.True(sawMedium, "Expected buried medium creek stones (0.22-0.45 m radius) in jointed mantle.");
        Assert.True(sawDeepCore, "Expected corestones in the lower half of the mantle too.");
        Assert.True(sawBoulder, "Expected buried lag boulders (>= 0.45 m radius) in jointed mantle.");

        // Include opposing source panels in one catalog. They must remain
        // independently addressable when the player uncovers either core.
        var catalog = new List<GeologyBuriedBoulder>();
        fieldA.CollectBuriedBouldersInBounds(Meter.Create(-216), Meter.Create(-216),
            Meter.Create(216), Meter.Create(216), catalog);
        var ids = new HashSet<long>();
        foreach (var core in catalog)
            Assert.True(ids.Add(core.Id), $"Repeated core ID {core.Id} at ({core.XMeters}, {core.ZMeters}).");
        foreach (var core in negA.Concat(pos))
            Assert.Contains(core.Id, ids);
    }

    [Fact]
    public void SampleAt_SurfaceElevMetersNeverOvershootsTerrainSurface()
    {
        static Meter FlatBench(Meter _, Meter __) => Meter.Create(2850.0);
        var field = new RockiesGeologyField(
            seed: 20260412,
            sampleElevationMeters: FlatBench,
            valleyDatumAslMeters: RockiesGeologyField.DefaultValleyDatumAslMeters);

        for (double x = -360.0; x <= 360.0; x += 12.0)
        {
            for (double z = -360.0; z <= 360.0; z += 12.0)
            {
                RockiesGeologySample s = field.SampleAt(Meter.Create(x), Meter.Create(z));
                Assert.True(s.SurfaceElevMeters <= Meter.Create(2850.0) + Meter.Create(1e-6),
                    $"Geology SurfaceElevMeters ({s.SurfaceElevMeters}) overshot terrain datum 2850.0 m at ({x}, {z}).");
            }
        }
    }

    [Fact]
    public void TerrainField_AnchorsBuriedBouldersToCarvedElevation()
    {
        TerrainField spine = TestTerrainCache.CreateWithCachedStageB(20260412);
        // Buried geology boulders must sit below carved static surface.
        var boulders = new List<GeologyBuriedBoulder>();
        spine.Geology.CollectBuriedBouldersInBounds(Meter.Create(-108.0), Meter.Create(-108.0), Meter.Create(108.0), Meter.Create(108.0), boulders);
        Assert.NotEmpty(boulders);
        foreach (GeologyBuriedBoulder b in boulders)
        {
            Meter staticGround = spine.ElevationAt(b.XMeters, b.ZMeters);
            Assert.True(b.TopElevMeters <= staticGround + Meter.Create(0.05),
                $"Buried boulder top ({b.TopElevMeters}) floated above static ground ({staticGround}).");
        }
    }
}
