using System;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace MikeSurvival.Model.Tests;

public sealed class VoronoiRockiesTerrainTests
{
    private readonly ITestOutputHelper _output;

    public VoronoiRockiesTerrainTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void SameWalkSequenceAndConcurrentReadsAreBitExactZeroMeterDiff()
    {
        using var terrainA = new VoronoiRockiesTerrain(seed: 42);
        using var terrainB = new VoronoiRockiesTerrain(seed: 42);

        // Execute the exact same multi-strip walk sequence across two independent instances.
        (double X, double Z)[] walk =
        {
            (0.0, 0.0),
            (7200.0, 0.0),
            (7200.0, 7200.0),
            (0.0, 7200.0),
        };
        foreach ((double wx, double wz) in walk)
        {
            terrainA.EnsureL8CoverageAround(Meter.Create(wx), Meter.Create(wz));
            terrainB.EnsureL8CoverageAround(Meter.Create(wx), Meter.Create(wz));
        }

        Assert.Equal(terrainA.CachedFrozenL3NodeCount, terrainB.CachedFrozenL3NodeCount);
        Assert.Equal(0, terrainA.PendingSolveQueueCount);
        Assert.Equal(0, terrainB.PendingSolveQueueCount);

        double maxElevDiffMeters = 0.0;
        double maxDischargeDiffM3PerSec = 0.0;
        object maxLock = new();

        // Verify concurrent reads across the entire walked frozen region produce bit-exact 0.000000 m diff.
        Parallel.For(-6, 16, gz =>
        {
            double localMaxElev = 0.0;
            double localMaxQ = 0.0;
            Meter z = Meter.Create(gz * 800.0);
            for (int gx = -6; gx <= 15; gx++)
            {
                Meter x = Meter.Create(gx * 800.0);
                VoronoiRockiesSample a = terrainA.SampleAt(x, z);
                VoronoiRockiesSample b = terrainB.SampleAt(x, z);
                localMaxElev = Math.Max(localMaxElev, Math.Abs(a.ElevationAslMeters.Meters().ToDisplayDouble() - b.ElevationAslMeters.Meters().ToDisplayDouble()));
                localMaxQ = Math.Max(localMaxQ, Math.Abs(a.MeanAnnualDischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble() - b.MeanAnnualDischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble()));
            }
            lock (maxLock)
            {
                if (localMaxElev > maxElevDiffMeters) maxElevDiffMeters = localMaxElev;
                if (localMaxQ > maxDischargeDiffM3PerSec) maxDischargeDiffM3PerSec = localMaxQ;
            }
        });

        _output.WriteLine($"SameWalkParallelMaxDiffM = {maxElevDiffMeters:F9} m, MaxQDiff = {maxDischargeDiffM3PerSec:F9} m^3/s, FrozenL3={terrainA.CachedFrozenL3NodeCount}");
        Assert.Equal(0.0, maxElevDiffMeters);
        Assert.Equal(0.0, maxDischargeDiffM3PerSec);
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void OverlappingExplorationWindowsAndReversedRoutesProduceTheSameTerrain()
    {
        using var walking = new VoronoiRockiesTerrain(42);
        using var preloaded = new VoronoiRockiesTerrain(42);
        walking.EnsureRegionSolved(Meter.Create(9000), Meter.Create(9800), Meter.Zero, Meter.Create(800));
        preloaded.EnsureRegionSolved(Meter.Create(8500), Meter.Create(10300), Meter.Create(-500), Meter.Create(1300));

        // Reach a second catchment from opposite directions, across negative coordinates.
        walking.SampleAt(Meter.Create(-12500), Meter.Create(-11300));
        walking.SampleAt(Meter.Create(-9000), Meter.Create(-8400));
        preloaded.SampleAt(Meter.Create(-9000), Meter.Create(-8400));
        preloaded.SampleAt(Meter.Create(-12500), Meter.Create(-11300));

        foreach ((int x, int z) in new[] { (9050, 300), (9450, 300), (-9000, -8400), (-12500, -11300),
                                           (-11050, -11050), (-11080, -11080) })
        {
            var a = walking.SampleAt(Meter.Create(x), Meter.Create(z));
            var b = preloaded.SampleAt(Meter.Create(x), Meter.Create(z));
            Assert.Equal(a.ElevationAslMeters, b.ElevationAslMeters);
            Assert.Equal(a.DrainageAreaM2, b.DrainageAreaM2);
            Assert.Equal(a.MeanAnnualDischargeM3PerSec, b.MeanAnnualDischargeM3PerSec);
        }
    }

    [Fact]
    public void TarnMarginsHaveContinuousGroundAndReportOnlyWaterAboveTheBed()
    {
        using var terrain = new VoronoiRockiesTerrain(46);

        // Locate an emergent high-alpine cirque tarn on seed 46 (probing the expected northern alpine basin first,
        // then falling back to a coarse alpine scan so terrain solver updates never break the physical invariant).
        double centerXMeters = 2150.0, centerZMeters = -6250.0;
        bool foundTarn = false;
        for (int wz = -6450; wz <= -6050 && !foundTarn; wz += 16)
        for (int wx = 1900; wx <= 2400 && !foundTarn; wx += 16)
        {
            if (terrain.SampleAt(Meter.Create(wx), Meter.Create(wz)).HasCirqueTarn)
            {
                centerXMeters = wx;
                centerZMeters = wz;
                foundTarn = true;
            }
        }
        if (!foundTarn)
        {
            for (int gz = -60; gz <= 60 && !foundTarn; gz++)
            for (int gx = -60; gx <= 60 && !foundTarn; gx++)
            {
                double wx = gx * 128.0, wz = gz * 128.0;
                if (terrain.SampleAt(Meter.Create(wx), Meter.Create(wz)).HasCirqueTarn)
                {
                    centerXMeters = wx;
                    centerZMeters = wz;
                    foundTarn = true;
                }
            }
        }
        Assert.True(foundTarn, "Expected at least one emergent cirque tarn on seed 46.");

        int wetCount = 0, dryCount = 0;
        double wetEdgeX = 0.0, dryEdgeX = 0.0, edgeZ = 0.0;
        bool foundMarginPair = false;
        for (int dz = -200; dz <= 200; dz += 4)
        {
            double wz = centerZMeters + dz;
            bool prevWet = false;
            double prevX = 0.0;
            for (int dx = -250; dx <= 250; dx += 4)
            {
                double wx = centerXMeters + dx;
                var point = terrain.SampleAt(Meter.Create(wx), Meter.Create(wz));
                Assert.Equal(point.HasCirqueTarn, terrain.IsKnownHorizonTarn(Meter.Create(wx), Meter.Create(wz)));
                if (point.HasCirqueTarn)
                {
                    Assert.True(point.CirqueTarnSurfaceAslMeters > point.ElevationAslMeters);
                    Assert.Equal(point.CirqueTarnSurfaceAslMeters - point.ElevationAslMeters, point.CirqueTarnDepthMeters);
                    wetCount++;
                }
                else
                {
                    dryCount++;
                }

                if (dx > -250 && !foundMarginPair && point.HasCirqueTarn != prevWet)
                {
                    wetEdgeX = point.HasCirqueTarn ? wx : prevX;
                    dryEdgeX = point.HasCirqueTarn ? prevX : wx;
                    edgeZ = wz;
                    foundMarginPair = true;
                }
                prevWet = point.HasCirqueTarn;
                prevX = wx;
            }
        }

        Assert.True(wetCount > 0 && dryCount > 0, $"Expected both wet ({wetCount}) and dry ({dryCount}) margin samples.");
        Assert.True(foundMarginPair, "Expected a wet-to-dry cirque tarn shoreline transition.");

        // Bisect down to sub-micrometer across the tarn margin to verify ground elevation has no seam step.
        double loX = wetEdgeX, hiX = dryEdgeX;
        for (int iter = 0; iter < 30; iter++)
        {
            double midX = 0.5 * (loX + hiX);
            if (terrain.SampleAt(Meter.Create(midX), Meter.Create(edgeZ)).HasCirqueTarn)
                loX = midX;
            else
                hiX = midX;
        }
        Meter zMargin = Meter.Create(edgeZ);
        Meter wetGround = terrain.SampleElevationAslMeters(Meter.Create(loX), zMargin);
        Meter dryGround = terrain.SampleElevationAslMeters(Meter.Create(hiX), zMargin);
        Assert.True((wetGround - dryGround).Meters().Abs() < Fraction.Of(0.00001),
            $"Ground elevation jumped across tarn margin at z={edgeZ:F1} m: {wetGround} vs {dryGround}.");
        Assert.False(terrain.IsKnownHorizonTarn(Meter.Create(hiX), zMargin));
    }

    [Fact]
    public void FrozenTerrainIsImmutableAcrossDirectionalStripGrowthAndLoopClosure()
    {
        using var terrain = new VoronoiRockiesTerrain(seed: 42);

        // 1. Freeze an initial L8 square around (0, 0) and snapshot interior + near-frontier samples.
        terrain.EnsureL8CoverageAround(Meter.Zero, Meter.Zero);
        int initialFrozenNodes = terrain.CachedFrozenL3NodeCount;
        Assert.True(initialFrozenNodes > 0);

        double halfL8Meters = WorldGrid.HalfSideMeters(WorldGridLevel.L8).Meters().ToDisplayDouble(); // 6,561 m
        var frozenSnapshot = new (double XMeters, double ZMeters, double ElevAslMeters, double DischargeM3PerSec)[11 * 11];
        int k = 0;
        for (int iz = -5; iz <= 5; iz++)
        {
            double z = iz * 1200.0;
            for (int ix = -5; ix <= 5; ix++)
            {
                double x = ix * 1200.0;
                VoronoiRockiesSample s = terrain.SampleAt(Meter.Create(x), Meter.Create(z));
                frozenSnapshot[k++] = (x, z, s.ElevationAslMeters.Meters().ToDisplayDouble(), s.MeanAnnualDischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble());
            }
        }

        // 2. Grow new strips sequentially on East, North, West, South, and close a full loop around the core.
        double stripSpanMeters = WorldGrid.L6Meters.Meters().ToDisplayDouble(); // 1,458 m
        terrain.EnsureRegionSolved(Meter.Create(halfL8Meters - 100.0), Meter.Create(halfL8Meters + stripSpanMeters), Meter.Create(-halfL8Meters), Meter.Create(halfL8Meters));
        terrain.EnsureRegionSolved(Meter.Create(-halfL8Meters), Meter.Create(halfL8Meters + stripSpanMeters), Meter.Create(halfL8Meters - 100.0), Meter.Create(halfL8Meters + stripSpanMeters));
        terrain.EnsureRegionSolved(Meter.Create(-halfL8Meters - stripSpanMeters), Meter.Create(-halfL8Meters + 100.0), Meter.Create(-halfL8Meters), Meter.Create(halfL8Meters + stripSpanMeters));
        terrain.EnsureRegionSolved(Meter.Create(-halfL8Meters - stripSpanMeters), Meter.Create(halfL8Meters + stripSpanMeters), Meter.Create(-halfL8Meters - stripSpanMeters), Meter.Create(-halfL8Meters + 100.0));

        Assert.True(terrain.CachedFrozenL3NodeCount > initialFrozenNodes);

        // 3. Previously frozen nodes must remain permanently immutable (exact 0.000000 m diff).
        double maxImmutabilityElevDiffMeters = 0.0;
        double maxImmutabilityQDiffM3PerSec = 0.0;
        for (int i = 0; i < frozenSnapshot.Length; i++)
        {
            var snap = frozenSnapshot[i];
            VoronoiRockiesSample after = terrain.SampleAt(Meter.Create(snap.XMeters), Meter.Create(snap.ZMeters));
            maxImmutabilityElevDiffMeters = Math.Max(maxImmutabilityElevDiffMeters, Math.Abs(after.ElevationAslMeters.Meters().ToDisplayDouble() - snap.ElevAslMeters));
            maxImmutabilityQDiffM3PerSec = Math.Max(maxImmutabilityQDiffM3PerSec, Math.Abs(after.MeanAnnualDischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble() - snap.DischargeM3PerSec));
        }

        // 4. Crossing all 4 frozen-to-new growth frontiers must maintain C0/C1 continuity (0.2 mm step + +/-2 mm kink residual).
        double maxFrontierTightStepMeters = 0.0;
        double maxFrontierKinkResidualMeters = 0.0;
        for (int i = -10; i <= 10; i++)
        {
            double alongMeters = i * 600.0;
            MeasureSeamContinuity(terrain, isXSeam: true, halfL8Meters, alongMeters, ref maxFrontierTightStepMeters, ref maxFrontierKinkResidualMeters);
            MeasureSeamContinuity(terrain, isXSeam: true, -halfL8Meters, alongMeters, ref maxFrontierTightStepMeters, ref maxFrontierKinkResidualMeters);
            MeasureSeamContinuity(terrain, isXSeam: false, halfL8Meters, alongMeters, ref maxFrontierTightStepMeters, ref maxFrontierKinkResidualMeters);
            MeasureSeamContinuity(terrain, isXSeam: false, -halfL8Meters, alongMeters, ref maxFrontierTightStepMeters, ref maxFrontierKinkResidualMeters);
        }

        _output.WriteLine(
            $"FrozenImmutability: maxElevDiff={maxImmutabilityElevDiffMeters:F9} m, maxQDiff={maxImmutabilityQDiffM3PerSec:F9} m^3/s | " +
            $"4-side frontier max 0.2mm step={maxFrontierTightStepMeters:F6} m, max kink={maxFrontierKinkResidualMeters:F6} m | " +
            $"FrozenL3={initialFrozenNodes} -> {terrain.CachedFrozenL3NodeCount}");
        Assert.Equal(0.0, maxImmutabilityElevDiffMeters);
        Assert.Equal(0.0, maxImmutabilityQDiffM3PerSec);
        Assert.True(maxFrontierTightStepMeters < 0.002,
            $"Expected smooth continuity (<0.002 m over 0.2 mm) across all 4 growth frontiers, got {maxFrontierTightStepMeters:F6} m.");
        Assert.True(maxFrontierKinkResidualMeters < 0.005,
            $"Expected smooth kink residual (<0.005 m across +/-2 mm) across all 4 growth frontiers, got {maxFrontierKinkResidualMeters:F6} m.");
    }

    [Fact]
    public void FifoQueueAndFlushBatchingDrainCleanlyWithZeroGaps()
    {
        using var terrain = new VoronoiRockiesTerrain(seed: 42);
        terrain.EnsureL8CoverageAround(Meter.Zero, Meter.Zero);

        // Enqueue 6 progressive strip requests along a walk East.
        double halfL8Meters = WorldGrid.HalfSideMeters(WorldGridLevel.L8).Meters().ToDisplayDouble();
        for (int step = 1; step <= 6; step++)
        {
            double x0 = halfL8Meters + (step - 1) * 400.0;
            double x1 = x0 + 600.0;
            terrain.EnqueueRegionSolved(Meter.Create(x0), Meter.Create(x1), Meter.Create(-1200.0), Meter.Create(1200.0));
        }

        // Synchronous barrier on the final strip guarantees all earlier FIFO items have drained cleanly.
        terrain.EnsureRegionSolved(
            Meter.Create(halfL8Meters + 2000.0), Meter.Create(halfL8Meters + 2600.0),
            Meter.Create(-1200.0), Meter.Create(1200.0));

        Assert.Equal(0, terrain.PendingSolveQueueCount);

        // Verify zero gaps or non-finite samples anywhere along the flushed 2,600 m corridor.
        int checkedPoints = 0;
        for (double x = halfL8Meters - 200.0; x <= halfL8Meters + 2600.0; x += 200.0)
        {
            for (double z = -1000.0; z <= 1000.0; z += 500.0)
            {
                VoronoiRockiesSample s = terrain.SampleAt(Meter.Create(x), Meter.Create(z));
                double elevAslMeters = s.ElevationAslMeters.Meters().ToDisplayDouble();
                double dischargeM3PerSec = s.MeanAnnualDischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble();
                Assert.True(double.IsFinite(elevAslMeters) && elevAslMeters >= 2300.0 && elevAslMeters <= 4800.0,
                    $"Unexpected elevation {elevAslMeters:F1} m at ({x:F0},{z:F0}).");
                Assert.True(double.IsFinite(dischargeM3PerSec) && dischargeM3PerSec >= 0.0);
                checkedPoints++;
            }
        }
        Assert.True(checkedPoints >= 60);
    }

    [Fact]
    public void SectorSeamsAndFourWayCornerAreStrictlyContinuous()
    {
        using var terrain = new VoronoiRockiesTerrain(seed: 42);
        double seamXMeters = WorldGrid.HalfSideMeters(WorldGridLevel.L8).Meters().ToDisplayDouble(); // 6,561.0 m
        double seamZMeters = WorldGrid.HalfSideMeters(WorldGridLevel.L8).Meters().ToDisplayDouble(); // 6,561.0 m
        double maxTightStepMeters = 0.0;
        double maxKinkResidualMeters = 0.0;

        // Walk right across the exact physical X sector seam (sectors (0,0) <-> (1,0)).
        for (int i = -10; i <= 10; i++)
            MeasureSeamContinuity(terrain, isXSeam: true, seamXMeters, i * 650.0, ref maxTightStepMeters, ref maxKinkResidualMeters);

        // Walk across the exact physical Z sector seam and 4-sector corner.
        for (int i = -5; i <= 5; i++)
            MeasureSeamContinuity(terrain, isXSeam: false, seamZMeters, seamXMeters + i * 250.0, ref maxTightStepMeters, ref maxKinkResidualMeters);

        _output.WriteLine($"Max 0.2 mm step = {maxTightStepMeters:F6} m, max +/-2 mm kink residual = {maxKinkResidualMeters:F6} m across sector seams & 4-way corner");
        Assert.True(maxTightStepMeters < 0.002, $"Expected continuous seam (<0.002 m over 0.2 mm), measured {maxTightStepMeters:F6} m.");
        Assert.True(maxKinkResidualMeters < 0.005, $"Expected smooth kink residual (<0.005 m across +/-2 mm), measured {maxKinkResidualMeters:F6} m.");
    }

    [Fact]
    public void SurfaceIsSmoothC1WithoutDelaunayCreaseSpikes()
    {
        using var terrain = new VoronoiRockiesTerrain(seed: 20260412);

        // 1. Verify exact C1 normal continuity right across L2 = 18 m Catmull-Rom cell edges.
        double maxEdgeNormalJumpDeg = 0.0;
        const double edgeEpsMeters = 0.02;

        for (int k = 1; k <= 20; k++)
        {
            double bx = k * 18.0;
            double bz = k * 54.0 + 11.3;
            var nLeft = SampleUnitNormal(terrain, bx - edgeEpsMeters, bz, stepMeters: 0.005);
            var nRight = SampleUnitNormal(terrain, bx + edgeEpsMeters, bz, stepMeters: 0.005);
            double dot = Math.Clamp(nLeft.Nx * nRight.Nx + nLeft.Ny * nRight.Ny + nLeft.Nz * nRight.Nz, -1.0, 1.0);
            double deg = Math.Acos(dot) * (180.0 / Math.PI);
            if (deg > maxEdgeNormalJumpDeg) maxEdgeNormalJumpDeg = deg;
        }

        // 2. Walk dense 2 m diagonal transect across 1,000 m of alpine rock & valley walls.
        double maxStepNormalDeg = 0.0;
        double sumStepNormalDeg = 0.0;
        const int steps = 500;
        var prevN = SampleUnitNormal(terrain, 2200.0, 1800.0, stepMeters: 0.5);
        for (int s = 1; s <= steps; s++)
        {
            double x = 2200.0 + s * 1.41421356;
            double z = 1800.0 + s * 1.41421356;
            var curN = SampleUnitNormal(terrain, x, z, stepMeters: 0.5);
            double dot = Math.Clamp(prevN.Nx * curN.Nx + prevN.Ny * curN.Ny + prevN.Nz * curN.Nz, -1.0, 1.0);
            double deg = Math.Acos(dot) * (180.0 / Math.PI);
            if (deg > maxStepNormalDeg) maxStepNormalDeg = deg;
            sumStepNormalDeg += deg;
            prevN = curN;
        }
        double meanStepNormalDeg = sumStepNormalDeg / steps;

        _output.WriteLine(
            $"C1 Continuity: Max 4cm cross-edge normal jump = {maxEdgeNormalJumpDeg:F4} deg | " +
            $"1000 m 2m-step diagonal transect: mean = {meanStepNormalDeg:F3} deg, max = {maxStepNormalDeg:F3} deg");

        Assert.True(maxEdgeNormalJumpDeg < 0.25, $"Expected smooth C1 normal across 18 m edges (<0.25 deg over 4 cm), got {maxEdgeNormalJumpDeg:F4} deg.");
        Assert.True(maxStepNormalDeg < 8.0, $"Expected no sharp Delaunay crease spikes (<8 deg per 2 m step), got {maxStepNormalDeg:F3} deg.");
    }

    [Fact]
    public void UnanchoredOriginSamplesNaturalRockiesVarietyWithoutForcedBenchAnchor()
    {
        int[] seeds = { 20260412, 42, 1337, 7777, 9001, 314159 };
        double minOriginAslMeters = double.MaxValue;
        double maxOriginAslMeters = double.MinValue;
        double maxOriginSlopePct = 0.0;

        foreach (int seed in seeds)
        {
            using var terrain = new VoronoiRockiesTerrain(seed: seed);
            VoronoiRockiesSample origin = terrain.SampleAt(Meter.Zero, Meter.Zero);

            double originAslMeters = origin.ElevationAslMeters.Meters().ToDisplayDouble();
            double originDischargeM3PerSec = origin.MeanAnnualDischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble();
            var (gx, gz) = SampleGradient(terrain, 0.0, 0.0, stepMeters: 2.0);
            double slopePct = Math.Sqrt(gx * gx + gz * gz) * 100.0;

            Assert.True(double.IsFinite(originAslMeters));
            Assert.InRange(originAslMeters, 2400.0, 4600.0);
            Assert.True(double.IsFinite(originDischargeM3PerSec) && originDischargeM3PerSec >= 0.0);
            Assert.True(terrain.CachedFrozenL3NodeCount > 0);

            if (originAslMeters < minOriginAslMeters) minOriginAslMeters = originAslMeters;
            if (originAslMeters > maxOriginAslMeters) maxOriginAslMeters = originAslMeters;
            if (slopePct > maxOriginSlopePct) maxOriginSlopePct = slopePct;

            _output.WriteLine($"Seed {seed}: Origin(0,0) = {originAslMeters:F1} m ASL | Slope = {slopePct:F2}% | Q = {originDischargeM3PerSec:F4} m^3/s");
        }

        // Unanchored (0, 0) lands naturally across genuine Rockies relief (not clamped to a narrow gentle valley bench).
        Assert.True(maxOriginAslMeters - minOriginAslMeters >= 300.0,
            $"Expected unanchored origin variety across seeds (>= 300 m ASL spread), got [{minOriginAslMeters:F1}..{maxOriginAslMeters:F1}] m.");
        Assert.True(maxOriginSlopePct > 12.0,
            $"Expected unanchored seeds to include mountain slopes steeper than old 12% bench cap, got max {maxOriginSlopePct:F2}%.");
    }

    private static void MeasureSeamContinuity(
        VoronoiRockiesTerrain terrain,
        bool isXSeam,
        double seamCoordMeters,
        double alongCoordMeters,
        ref double maxTightStepMeters,
        ref double maxKinkResidualMeters)
    {
        const double tightHalfMeters = 0.0001;
        const double kinkHalfMeters = 0.002;
        double Sample(double acrossOffsetMeters) => isXSeam
            ? terrain.SampleElevationAslMeters(Meter.Create(seamCoordMeters + acrossOffsetMeters), Meter.Create(alongCoordMeters)).Meters().ToDisplayDouble()
            : terrain.SampleElevationAslMeters(Meter.Create(alongCoordMeters), Meter.Create(seamCoordMeters + acrossOffsetMeters)).Meters().ToDisplayDouble();

        double tightStepMeters = Math.Abs(Sample(tightHalfMeters) - Sample(-tightHalfMeters));
        double hLeft = Sample(-kinkHalfMeters);
        double hCenter = Sample(0.0);
        double hRight = Sample(kinkHalfMeters);
        double kinkResidualMeters = Math.Abs((hRight - hCenter) - (hCenter - hLeft));

        maxTightStepMeters = Math.Max(maxTightStepMeters, tightStepMeters);
        maxKinkResidualMeters = Math.Max(maxKinkResidualMeters, kinkResidualMeters);
    }

    private static (double Gx, double Gz) SampleGradient(VoronoiRockiesTerrain terrain, double xMeters, double zMeters, double stepMeters)
    {
        double hxP = terrain.SampleElevationAslMeters(Meter.Create(xMeters + stepMeters), Meter.Create(zMeters)).Meters().ToDisplayDouble();
        double hxM = terrain.SampleElevationAslMeters(Meter.Create(xMeters - stepMeters), Meter.Create(zMeters)).Meters().ToDisplayDouble();
        double hzP = terrain.SampleElevationAslMeters(Meter.Create(xMeters), Meter.Create(zMeters + stepMeters)).Meters().ToDisplayDouble();
        double hzM = terrain.SampleElevationAslMeters(Meter.Create(xMeters), Meter.Create(zMeters - stepMeters)).Meters().ToDisplayDouble();
        return ((hxP - hxM) / (2.0 * stepMeters), (hzP - hzM) / (2.0 * stepMeters));
    }

    private static (double Nx, double Ny, double Nz) SampleUnitNormal(VoronoiRockiesTerrain terrain, double xMeters, double zMeters, double stepMeters)
    {
        var (gx, gz) = SampleGradient(terrain, xMeters, zMeters, stepMeters);
        double invLen = 1.0 / Math.Sqrt(gx * gx + 1.0 + gz * gz);
        return (-gx * invLen, invLen, -gz * invLen);
    }
}
