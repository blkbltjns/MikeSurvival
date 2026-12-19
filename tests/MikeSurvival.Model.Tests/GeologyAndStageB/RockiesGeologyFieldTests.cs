using System;
using System.Collections.Generic;
using System.Linq;

namespace MikeSurvival.Model.Tests;

/// <summary>
/// Pure-CPU shared Stage A Voronoi terrain fixture for deterministic geology unit tests.
/// </summary>
public sealed class RockiesGeologyVoronoiFixture : IDisposable
{
    public VoronoiRockiesTerrain Voronoi { get; } = new(seed: 20260412);
    public Func<Meter, Meter, Meter> SampleLocalElevMeters =>
        (x, z) => Voronoi.SampleElevationAslMeters(x, z) - Voronoi.ValleyDatumAslMeters;
    public Meter ValleyDatumAslMeters => Voronoi.ValleyDatumAslMeters;

    public void Dispose() => Voronoi.Dispose();
}

public sealed class RockiesGeologyFieldTests : IClassFixture<RockiesGeologyVoronoiFixture>
{
    private readonly RockiesGeologyVoronoiFixture _fixture;

    public RockiesGeologyFieldTests(RockiesGeologyVoronoiFixture fixture)
    {
        _fixture = fixture;
    }

    private Func<Meter, Meter, Meter> RealRockiesElev => _fixture.SampleLocalElevMeters;
    private Meter RealRockiesDatum => _fixture.ValleyDatumAslMeters;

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
                Assert.Equal(a.RegolithDepthMeters, b.RegolithDepthMeters);
                Assert.Equal(a.SurfaceElevMeters, b.SurfaceElevMeters);
                Assert.Equal(a.RockTensileStrengthMpa, b.RockTensileStrengthMpa);
                Assert.Equal(a.FractureWeaknessFrac, b.FractureWeaknessFrac);
                Assert.Equal(a.BedrockErodibilityFactor, b.BedrockErodibilityFactor);
                Assert.Equal(a.BaseGrainD50Meters, b.BaseGrainD50Meters);
                Assert.Equal(a.EffectiveAslMeters, b.EffectiveAslMeters);

                if (Math.Abs(a.RockTensileStrengthMpa.Mpa().ToDisplayDouble() - other.RockTensileStrengthMpa.Mpa().ToDisplayDouble()) > 0.05)
                    anySeedDifference = true;
            }
        }

        Assert.True(anySeedDifference, "Expected different world seeds to yield distinct lithology.");
    }

    [Fact]
    public void HardGraniteRibs_HaveHigherTensileStrengthAndLowerErodibilityThanFractureZones()
    {
        var field = new RockiesGeologyField(seed: 20260412, sampleElevationMeters: RealRockiesElev, valleyDatumAslMeters: RealRockiesDatum);

        double maxRibStrengthMpa = double.MinValue;
        double minErodibilityOnRib = double.MaxValue;
        double minFaultStrengthMpa = double.MaxValue;
        double maxFaultFractureFrac = double.MinValue;
        double maxErodibilityInFault = double.MinValue;
        int ribSampleCount = 0;
        int faultSampleCount = 0;

        for (double x = -360.0; x <= 360.0; x += 6.0)
        {
            for (double z = -360.0; z <= 360.0; z += 6.0)
            {
                RockiesGeologySample sample = field.SampleAt(Meter.Create(x), Meter.Create(z));
                double fractureFrac = sample.FractureWeaknessFrac.ToDisplayDouble();
                double tensileMpa = sample.RockTensileStrengthMpa.Mpa().ToDisplayDouble();
                double erodibilityFactor = sample.BedrockErodibilityFactor.ToDisplayDouble();

                if (tensileMpa >= 12.0 && fractureFrac < 0.10)
                {
                    ribSampleCount++;
                    maxRibStrengthMpa = Math.Max(maxRibStrengthMpa, tensileMpa);
                    minErodibilityOnRib = Math.Min(minErodibilityOnRib, erodibilityFactor);
                }

                if (fractureFrac >= 0.80)
                {
                    faultSampleCount++;
                    maxFaultFractureFrac = Math.Max(maxFaultFractureFrac, fractureFrac);
                    minFaultStrengthMpa = Math.Min(minFaultStrengthMpa, tensileMpa);
                    maxErodibilityInFault = Math.Max(maxErodibilityInFault, erodibilityFactor);
                }
            }
        }

        Assert.True(ribSampleCount > 0, "Expected at least one intact granite rib sample (tensile >= 12 MPa, fracture < 0.10).");
        Assert.True(faultSampleCount > 0, "Expected at least one fracture zone sample (fracture >= 0.80).");
        Assert.InRange(maxRibStrengthMpa, 12.0, 15.0);
        Assert.InRange(minFaultStrengthMpa, 1.5, 3.9);
        Assert.True(maxFaultFractureFrac >= 0.80, $"Expected strong fault weakness >= 0.80, got {maxFaultFractureFrac:F3}");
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

        double northRegolithSumMeters = 0.0;
        double southRegolithSumMeters = 0.0;
        int pairs = 0;

        for (double x = -300.0; x <= 300.0; x += 60.0)
        {
            // North-facing side (z < 0, e.g. -60 m): slope descends toward -Z (North).
            // South-facing side (z > 0, e.g. +60 m): slope descends toward +Z (South).
            RockiesGeologySample northFacing = field.SampleAt(Meter.Create(x), Meter.Create(-60.0));
            RockiesGeologySample southFacing = field.SampleAt(Meter.Create(x), Meter.Create(60.0));

            double northDepthMeters = northFacing.RegolithDepthMeters.Meters().ToDisplayDouble();
            double southDepthMeters = southFacing.RegolithDepthMeters.Meters().ToDisplayDouble();
            Assert.True(northDepthMeters > southDepthMeters + 0.15,
                $"At x={x}: expected north-facing regolith ({northDepthMeters:F2} m) > south-facing ({southDepthMeters:F2} m)");

            northRegolithSumMeters += northDepthMeters;
            southRegolithSumMeters += southDepthMeters;
            pairs++;
        }

        Assert.True(northRegolithSumMeters / pairs > southRegolithSumMeters / pairs + 0.25);
    }

    [Fact]
    public void Incision_ReleasesProlateCoresWithoutCreatingRockVolume()
    {
        var geology = new RockiesGeologyField(seed: 20260412, sampleElevationMeters: RealRockiesElev, valleyDatumAslMeters: RealRockiesDatum);
        var cores = new List<GeologyBuriedBoulder>();
        geology.CollectBuriedBouldersInBounds(Meter.Create(-108), Meter.Create(-108), Meter.Create(108), Meter.Create(108), cores);
        int settledCount = 0;
        foreach (var core in cores)
        {
            Meter partlyBuried = core.BaseElevMeters + core.HeightMeters * Fraction.Of(0.5);
            Assert.True(RockiesGeologyField.ShouldExhume(core, partlyBuried));
            Assert.Equal(core, core.SettleAtBed(partlyBuried));
            if (core.HeightMeters <= core.RadiusMeters * Fraction.Of(2)) continue;

            Meter bedElevMeters = core.BaseElevMeters - Meter.Create(0.05);
            var resting = core.SettleAtBed(bedElevMeters);
            Assert.Equal(core.Id, resting.Id);
            Assert.Equal(bedElevMeters, resting.BaseElevMeters);
            Assert.True(resting.HeightMeters < core.HeightMeters);
            Assert.True(resting.RadiusMeters > core.RadiusMeters);
            Assert.Equal(resting, resting.SettleAtBed(bedElevMeters));
            var beforeVolume = AreaM2.FromRect(core.RadiusMeters, core.RadiusMeters) * core.HeightMeters;
            var afterVolume = AreaM2.FromRect(resting.RadiusMeters, resting.RadiusMeters) * resting.HeightMeters;
            Assert.InRange((afterVolume / beforeVolume).ToDisplayDouble(), 1.0 - 1e-12, 1.0 + 1e-12);
            settledCount++;
        }
        Assert.True(settledCount > 0);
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
            double radiusMeters = boulder.RadiusMeters.Meters().ToDisplayDouble();
            double heightMeters = boulder.HeightMeters.Meters().ToDisplayDouble();
            Assert.InRange(radiusMeters, 0.08, 3.0); // whole cores fit their 6 m parent panel
            Assert.InRange(heightMeters, 0.06, fieldA.SampleAt(boulder.XMeters, boulder.ZMeters)
                .RegolithDepthMeters.Meters().ToDisplayDouble());
            Assert.Equal(boulder.BaseElevMeters + boulder.HeightMeters, boulder.TopElevMeters);

            if (radiusMeters < 0.22) sawCobble = true;
            else if (radiusMeters < 0.45) sawMedium = true;
            else sawBoulder = true;

            RockiesGeologySample ground = fieldA.SampleAt(boulder.XMeters, boulder.ZMeters);
            Assert.True(boulder.BaseElevMeters >= ground.BedrockElevMeters);
            Assert.True(boulder.TopElevMeters <= ground.SurfaceElevMeters);
            if (ground.SurfaceElevMeters - boulder.TopElevMeters > boulder.BaseElevMeters - ground.BedrockElevMeters)
                sawDeepCore = true;
            Meter threshMeters = Meter.Min(Meter.Create(0.10), boulder.HeightMeters * Fraction.Of(0.35));
            Assert.False(RockiesGeologyField.ShouldExhume(boulder, boulder.TopElevMeters - threshMeters * Fraction.Of(0.5)));
            Assert.True(RockiesGeologyField.ShouldExhume(boulder, boulder.TopElevMeters - threshMeters - Meter.Create(0.02)));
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
}
