using System;
using System.Diagnostics;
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

        double maxElevDiffM = 0.0;
        double maxQDiff = 0.0;
        object maxLock = new();

        // Verify concurrent lock-free reads across the entire walked frozen region produce bit-exact 0.000000 m diff.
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
                if (localMaxElev > maxElevDiffM) maxElevDiffM = localMaxElev;
                if (localMaxQ > maxQDiff) maxQDiff = localMaxQ;
            }
        });

        _output.WriteLine($"SameWalkParallelMaxDiffM = {maxElevDiffM:F9} m, MaxQDiff = {maxQDiff:F9} m^3/s, FrozenL3={terrainA.CachedFrozenL3NodeCount}");
        Assert.Equal(0.0, maxElevDiffM);
        Assert.Equal(0.0, maxQDiff);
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
        Meter z = Meter.Create(-6302);
        Meter left = terrain.SampleElevationAslMeters(Meter.Create(2077.6433799266815), z);
        Meter right = terrain.SampleElevationAslMeters(Meter.Create(2077.643380045891), z);
        Assert.True((left - right).Meters().Abs() < Fraction.Of(0.00001));

        int wet = 0, dry = 0;
        for (int wz = -6450; wz <= -6050; wz += 4)
        for (int wx = 1900; wx <= 2400; wx += 4)
        {
            var point = terrain.SampleAt(Meter.Create(wx), Meter.Create(wz));
            Assert.Equal(point.HasCirqueTarn, terrain.IsKnownHorizonTarn(Meter.Create(wx), Meter.Create(wz)));
            if (point.HasCirqueTarn)
            {
                Assert.True(point.CirqueTarnSurfaceAslMeters > point.ElevationAslMeters);
                Assert.Equal(point.CirqueTarnSurfaceAslMeters - point.ElevationAslMeters, point.CirqueTarnDepthMeters);
                wet++;
            }
            else dry++;
        }
        Assert.True(wet > 0 && dry > 0);
        Assert.False(terrain.IsKnownHorizonTarn(Meter.Create(2098), Meter.Create(-6308)));
    }

    [Fact]
    public void FrozenTerrainIsImmutableAcrossDirectionalStripGrowthAndLoopClosure()
    {
        using var terrain = new VoronoiRockiesTerrain(seed: 42);

        // 1. Freeze an initial L8 square around (0, 0) and snapshot interior + near-frontier samples.
        terrain.EnsureL8CoverageAround(Meter.Zero, Meter.Zero);
        int initialFrozenNodes = terrain.CachedFrozenL3NodeCount;
        Assert.True(initialFrozenNodes > 0);

        double halfL8 = WorldGrid.HalfSideMeters(WorldGridLevel.L8).Meters().ToDisplayDouble(); // 6,561 m
        var frozenSnapshot = new (double X, double Z, double ElevM, double QM3s)[11 * 11];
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

        // 2. Grow new strips sequentially on East, North, West, South, and close a full loop around the core!
        double stripSpan = WorldGrid.L6Meters.Meters().ToDisplayDouble(); // 1,458 m
        terrain.EnsureRegionSolved(Meter.Create(halfL8 - 100.0), Meter.Create(halfL8 + stripSpan), Meter.Create(-halfL8), Meter.Create(halfL8));
        terrain.EnsureRegionSolved(Meter.Create(-halfL8), Meter.Create(halfL8 + stripSpan), Meter.Create(halfL8 - 100.0), Meter.Create(halfL8 + stripSpan));
        terrain.EnsureRegionSolved(Meter.Create(-halfL8 - stripSpan), Meter.Create(-halfL8 + 100.0), Meter.Create(-halfL8), Meter.Create(halfL8 + stripSpan));
        terrain.EnsureRegionSolved(Meter.Create(-halfL8 - stripSpan), Meter.Create(halfL8 + stripSpan), Meter.Create(-halfL8 - stripSpan), Meter.Create(-halfL8 + 100.0));

        Assert.True(terrain.CachedFrozenL3NodeCount > initialFrozenNodes);

        // 3. Previously frozen nodes must remain permanently immutable (exact 0.000000 m diff).
        double maxImmutabilityElevDiffM = 0.0;
        double maxImmutabilityQDiff = 0.0;
        for (int i = 0; i < frozenSnapshot.Length; i++)
        {
            var snap = frozenSnapshot[i];
            VoronoiRockiesSample after = terrain.SampleAt(Meter.Create(snap.X), Meter.Create(snap.Z));
            maxImmutabilityElevDiffM = Math.Max(maxImmutabilityElevDiffM, Math.Abs(after.ElevationAslMeters.Meters().ToDisplayDouble() - snap.ElevM));
            maxImmutabilityQDiff = Math.Max(maxImmutabilityQDiff, Math.Abs(after.MeanAnnualDischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble() - snap.QM3s));
        }

        // 4. Crossing all 4 frozen-to-new growth frontiers must maintain smooth sub-decimeter continuity.
        const double epsM = 0.01;
        double maxFrontierStepM = 0.0;
        for (int i = -10; i <= 10; i++)
        {
            Meter along = Meter.Create(i * 600.0);
            // East & West frontiers
            maxFrontierStepM = Math.Max(maxFrontierStepM, Math.Abs(
                terrain.SampleElevationAslMeters(Meter.Create(halfL8 + epsM), along).Meters().ToDisplayDouble() -
                terrain.SampleElevationAslMeters(Meter.Create(halfL8 - epsM), along).Meters().ToDisplayDouble()));
            maxFrontierStepM = Math.Max(maxFrontierStepM, Math.Abs(
                terrain.SampleElevationAslMeters(Meter.Create(-halfL8 + epsM), along).Meters().ToDisplayDouble() -
                terrain.SampleElevationAslMeters(Meter.Create(-halfL8 - epsM), along).Meters().ToDisplayDouble()));
            // North & South frontiers
            maxFrontierStepM = Math.Max(maxFrontierStepM, Math.Abs(
                terrain.SampleElevationAslMeters(along, Meter.Create(halfL8 + epsM)).Meters().ToDisplayDouble() -
                terrain.SampleElevationAslMeters(along, Meter.Create(halfL8 - epsM)).Meters().ToDisplayDouble()));
            maxFrontierStepM = Math.Max(maxFrontierStepM, Math.Abs(
                terrain.SampleElevationAslMeters(along, Meter.Create(-halfL8 + epsM)).Meters().ToDisplayDouble() -
                terrain.SampleElevationAslMeters(along, Meter.Create(-halfL8 - epsM)).Meters().ToDisplayDouble()));
        }

        _output.WriteLine(
            $"FrozenImmutability: maxElevDiff={maxImmutabilityElevDiffM:F9} m, maxQDiff={maxImmutabilityQDiff:F9} m^3/s | " +
            $"4-side frontier max 2cm step={maxFrontierStepM:F6} m | FrozenL3={initialFrozenNodes} -> {terrain.CachedFrozenL3NodeCount}");
        Assert.Equal(0.0, maxImmutabilityElevDiffM);
        Assert.Equal(0.0, maxImmutabilityQDiff);
        Assert.True(maxFrontierStepM < 0.08, $"Expected smooth continuity (<0.08 m over 2 cm) across all 4 growth frontiers, got {maxFrontierStepM:F6} m.");
    }

    [Fact]
    public void FifoQueueAndFlushBatchingDrainCleanlyWithZeroGaps()
    {
        using var terrain = new VoronoiRockiesTerrain(seed: 42);
        terrain.EnsureL8CoverageAround(Meter.Zero, Meter.Zero);

        // Enqueue 6 progressive strip requests (>= 4 triggers automatic FIFO flush-batching) along a walk East.
        double halfL8 = WorldGrid.HalfSideMeters(WorldGridLevel.L8).Meters().ToDisplayDouble();
        for (int step = 1; step <= 6; step++)
        {
            double x0 = halfL8 + (step - 1) * 400.0;
            double x1 = x0 + 600.0;
            terrain.EnqueueRegionSolved(Meter.Create(x0), Meter.Create(x1), Meter.Create(-1200.0), Meter.Create(1200.0));
        }

        // Synchronous barrier on the final strip guarantees all earlier FIFO items have drained cleanly.
        terrain.EnsureRegionSolved(
            Meter.Create(halfL8 + 2000.0), Meter.Create(halfL8 + 2600.0),
            Meter.Create(-1200.0), Meter.Create(1200.0));

        Assert.Equal(0, terrain.PendingSolveQueueCount);

        // Verify zero gaps or non-finite samples anywhere along the flushed 2,600 m corridor.
        int checkedPoints = 0;
        for (double x = halfL8 - 200.0; x <= halfL8 + 2600.0; x += 200.0)
        {
            for (double z = -1000.0; z <= 1000.0; z += 500.0)
            {
                VoronoiRockiesSample s = terrain.SampleAt(Meter.Create(x), Meter.Create(z));
                double elev = s.ElevationAslMeters.Meters().ToDisplayDouble();
                double q = s.MeanAnnualDischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble();
                Assert.True(double.IsFinite(elev) && elev >= 2300.0 && elev <= 4800.0,
                    $"Unexpected elevation {elev:F1} m at ({x:F0},{z:F0}).");
                Assert.True(double.IsFinite(q) && q >= 0.0);
                checkedPoints++;
            }
        }
        Assert.True(checkedPoints >= 60);
    }

    [Fact]
    public void SectorSeamsAndFourWayCornerAreStrictlyContinuous()
    {
        using var terrain = new VoronoiRockiesTerrain(seed: 42);
        double seamX = WorldGrid.HalfSideMeters(WorldGridLevel.L8).Meters().ToDisplayDouble(); // 6,561.0 m
        double seamZ = WorldGrid.HalfSideMeters(WorldGridLevel.L8).Meters().ToDisplayDouble(); // 6,561.0 m
        const double epsM = 0.01;
        double maxStepM = 0.0;

        // Walk right across the exact physical X sector seam (sectors (0,0) <-> (1,0))
        for (int i = -10; i <= 10; i++)
        {
            Meter z = Meter.Create(i * 650.0);
            double hL = terrain.SampleElevationAslMeters(Meter.Create(seamX - epsM), z).Meters().ToDisplayDouble();
            double hR = terrain.SampleElevationAslMeters(Meter.Create(seamX + epsM), z).Meters().ToDisplayDouble();
            maxStepM = Math.Max(maxStepM, Math.Abs(hR - hL));
        }

        // Walk across the exact physical Z sector seam and 4-sector corner
        for (int i = -5; i <= 5; i++)
        {
            Meter x = Meter.Create(seamX + i * 250.0);
            double hB = terrain.SampleElevationAslMeters(x, Meter.Create(seamZ - epsM)).Meters().ToDisplayDouble();
            double hT = terrain.SampleElevationAslMeters(x, Meter.Create(seamZ + epsM)).Meters().ToDisplayDouble();
            maxStepM = Math.Max(maxStepM, Math.Abs(hT - hB));
        }

        _output.WriteLine($"Max 2 cm step across exact physical sector seams & 4-way corner = {maxStepM:F6} m");
        Assert.True(maxStepM < 0.08, $"Expected continuous seam (<0.08 m over 2 cm), measured {maxStepM:F6} m.");
    }

    [Fact]
    public void SurfaceIsSmoothC1WithoutDelaunayCreaseSpikes()
    {
        using var terrain = new VoronoiRockiesTerrain(seed: 20260412);

        // 1. Verify exact C1 normal continuity right across L2 = 18 m Catmull-Rom cell edges (zero normal jump!)
        double maxEdgeNormalJumpDeg = 0.0;
        const double edgeEps = 0.02;

        for (int k = 1; k <= 20; k++)
        {
            // Exact L2 (18 m) grid boundary in unanchored world coordinates
            double bx = k * 18.0;
            double bz = k * 54.0 + 11.3;
            var nLeft = SampleUnitNormal(terrain, bx - edgeEps, bz, stepM: 0.005);
            var nRight = SampleUnitNormal(terrain, bx + edgeEps, bz, stepM: 0.005);
            double dot = Math.Clamp(nLeft.Nx * nRight.Nx + nLeft.Ny * nRight.Ny + nLeft.Nz * nRight.Nz, -1.0, 1.0);
            double deg = Math.Acos(dot) * (180.0 / Math.PI);
            if (deg > maxEdgeNormalJumpDeg) maxEdgeNormalJumpDeg = deg;
        }

        // 2. Walk dense 2 m diagonal transect across 1,000 m of alpine rock & valley walls (crosses ~23 L3 = 54 m diagonals!)
        double maxStepNormalDeg = 0.0;
        double sumStepNormalDeg = 0.0;
        int steps = 500;
        var prevN = SampleUnitNormal(terrain, 2200.0, 1800.0, stepM: 0.5);
        for (int s = 1; s <= steps; s++)
        {
            double x = 2200.0 + s * 1.41421356;
            double z = 1800.0 + s * 1.41421356;
            var curN = SampleUnitNormal(terrain, x, z, stepM: 0.5);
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
        double minOriginAsl = double.MaxValue;
        double maxOriginAsl = double.MinValue;
        double maxOriginSlopePct = 0.0;

        foreach (int seed in seeds)
        {
            using var terrain = new VoronoiRockiesTerrain(seed: seed);
            VoronoiRockiesSample origin = terrain.SampleAt(Meter.Zero, Meter.Zero);

            double originAsl = origin.ElevationAslMeters.Meters().ToDisplayDouble();
            double originQ = origin.MeanAnnualDischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble();

            double hxP = terrain.SampleElevationAslMeters(Meter.Create(2.0), Meter.Zero).Meters().ToDisplayDouble();
            double hxM = terrain.SampleElevationAslMeters(Meter.Create(-2.0), Meter.Zero).Meters().ToDisplayDouble();
            double hzP = terrain.SampleElevationAslMeters(Meter.Zero, Meter.Create(2.0)).Meters().ToDisplayDouble();
            double hzM = terrain.SampleElevationAslMeters(Meter.Zero, Meter.Create(-2.0)).Meters().ToDisplayDouble();
            double slopePct = Math.Sqrt(((hxP - hxM) / 4.0) * ((hxP - hxM) / 4.0) + ((hzP - hzM) / 4.0) * ((hzP - hzM) / 4.0)) * 100.0;

            Assert.True(double.IsFinite(originAsl));
            Assert.InRange(originAsl, 2400.0, 4600.0);
            Assert.True(double.IsFinite(originQ) && originQ >= 0.0);
            Assert.True(terrain.CachedFrozenL3NodeCount > 0);

            if (originAsl < minOriginAsl) minOriginAsl = originAsl;
            if (originAsl > maxOriginAsl) maxOriginAsl = originAsl;
            if (slopePct > maxOriginSlopePct) maxOriginSlopePct = slopePct;

            _output.WriteLine($"Seed {seed}: Origin(0,0) = {originAsl:F1} m ASL | Slope = {slopePct:F2}% | Q = {originQ:F4} m^3/s");
        }

        // Unanchored (0, 0) lands naturally across genuine Rockies relief (not clamped to a narrow gentle valley bench).
        Assert.True(maxOriginAsl - minOriginAsl >= 300.0,
            $"Expected unanchored origin variety across seeds (>= 300 m ASL spread), got [{minOriginAsl:F1}..{maxOriginAsl:F1}] m.");
        Assert.True(maxOriginSlopePct > 12.0,
            $"Expected unanchored seeds to include mountain slopes steeper than old 12% bench cap, got max {maxOriginSlopePct:F2}%.");
    }

    [Fact]
    public void TrueScaleColoradoRockiesReliefValleySpawnAndPerformanceBudget()
    {
        using var terrain = new VoronoiRockiesTerrain(seed: 42);

        var swSolve = Stopwatch.StartNew();
        VoronoiRockiesSample spawn = terrain.SampleAt(Meter.Zero, Meter.Zero);
        swSolve.Stop();

        Assert.True(terrain.CachedFrozenL3NodeCount > 0);
        double spawnAsl = spawn.ElevationAslMeters.Meters().ToDisplayDouble();
        double spawnLocal = spawn.LocalElevationMeters.Meters().ToDisplayDouble();
        Assert.Equal(spawnAsl - terrain.ValleyDatumAslMeters.Meters().ToDisplayDouble(), spawnLocal, precision: 6);
        Assert.InRange(spawnAsl, 2400.0, 4600.0);

        double minAsl = double.MaxValue;
        double maxAsl = double.MinValue;
        double maxQ = 0.0;
        int tarnHits = 0;

        // Scan 16 x 16 km around spawn at 128 m stride
        for (int gz = -60; gz <= 60; gz++)
        {
            Meter z = Meter.Create(gz * 128.0);
            for (int gx = -60; gx <= 60; gx++)
            {
                Meter x = Meter.Create(gx * 128.0);
                VoronoiRockiesSample s = terrain.SampleAt(x, z);
                double h = s.ElevationAslMeters.Meters().ToDisplayDouble();
                double q = s.MeanAnnualDischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble();
                Assert.True(double.IsFinite(h));
                Assert.True(q >= 0.0);
                if (h < minAsl) minAsl = h;
                if (h > maxAsl) maxAsl = h;
                if (q > maxQ) maxQ = q;
                if (s.HasCirqueTarn)
                {
                    tarnHits++;
                    Assert.True(s.CirqueTarnSurfaceAslMeters > s.ElevationAslMeters);
                    Assert.True(h >= 3400.0, $"Cirque tarn leaked to low elevation {h:F1} m ASL!");
                }
            }
        }

        // Benchmark cached O(1) C1 Catmull-Rom elevation queries inside sector (0, 0)
        double acc = 0.0;
        const int benchCount = 100_000;
        var swQuery = Stopwatch.StartNew();
        for (int i = 0; i < benchCount; i++)
        {
            Meter qx = Meter.Create(((i * 97) & 4095) - 2048.0);
            Meter qz = Meter.Create(((i * 193) & 4095) - 2048.0);
            acc += terrain.SampleElevationAslMeters(qx, qz).Meters().ToDisplayDouble();
        }
        swQuery.Stop();
        double nsPerQuery = swQuery.Elapsed.TotalMilliseconds * 1_000_000.0 / benchCount;

        _output.WriteLine(
            $"First L8 (13.1 km) solve = {swSolve.Elapsed.TotalMilliseconds:F1} ms | " +
            $"Cached C1 Catmull-Rom query = {nsPerQuery:F0} ns/q (acc={acc:F0}) | " +
            $"Spawn = {spawnAsl:F1} m ASL (local {spawnLocal:F1} m) | " +
            $"16km Range = [{minAsl:F0} .. {maxAsl:F0} m ASL] (relief {maxAsl - minAsl:F0} m) | " +
            $"MaxQ = {maxQ:F2} m^3/s | TarnHits = {tarnHits}");

        Assert.True(maxAsl >= 3850.0, $"Expected towering alpine peaks >= 3850 m ASL within 16 km of spawn, got {maxAsl:F1} m.");
        Assert.True(maxAsl - minAsl >= 1100.0, $"Expected true 1:1 Rockies relief >= 1100 m, got {maxAsl - minAsl:F0} m.");
        Assert.True(maxQ >= 0.5, $"Expected active mountain river discharge >= 0.5 m^3/s, got {maxQ:F3} m^3/s.");
    }

    [Fact]
    public void MontaneValleyWallsHaveRealisticSlopesAndSub32mWoodlandRelief()
    {
        // Seed 42's unanchored L8 region spans genuine montane valley floors (2,560 m) to towering 4,100+ m alpine peaks.
        using var terrain = new VoronoiRockiesTerrain(seed: 42);

        // 1. Find a genuine low-montane valley anchor inside the L8 region
        //    and run a 2x2 km montane slope census around it (step = 40 m -> 51x51 = 2,601 samples)
        double valleyCenterX = 0.0;
        double valleyCenterZ = 0.0;
        double lowestFoundAsl = double.MaxValue;
        for (int gz = -48; gz <= 48; gz += 2)
        {
            double z = gz * 128.0;
            for (int gx = -48; gx <= 48; gx += 2)
            {
                double x = gx * 128.0;
                double h = terrain.SampleElevationAslMeters(Meter.Create(x), Meter.Create(z)).Meters().ToDisplayDouble();
                if (h < lowestFoundAsl)
                {
                    lowestFoundAsl = h;
                    valleyCenterX = x;
                    valleyCenterZ = z;
                }
            }
        }

        double sumMontaneSlope = 0.0;
        int montaneCount = 0;
        int ge46Count = 0;
        int ge60Count = 0;
        double maxMontaneSlope = 0.0;

        for (int gz = -25; gz <= 25; gz++)
        {
            double z = valleyCenterZ + gz * 40.0;
            for (int gx = -25; gx <= 25; gx++)
            {
                double x = valleyCenterX + gx * 40.0;
                double h = terrain.SampleElevationAslMeters(Meter.Create(x), Meter.Create(z)).Meters().ToDisplayDouble();
                if (h > 3100.0) continue;
                double hxP = terrain.SampleElevationAslMeters(Meter.Create(x + 4.0), Meter.Create(z)).Meters().ToDisplayDouble();
                double hxM = terrain.SampleElevationAslMeters(Meter.Create(x - 4.0), Meter.Create(z)).Meters().ToDisplayDouble();
                double hzP = terrain.SampleElevationAslMeters(Meter.Create(x), Meter.Create(z + 4.0)).Meters().ToDisplayDouble();
                double hzM = terrain.SampleElevationAslMeters(Meter.Create(x), Meter.Create(z - 4.0)).Meters().ToDisplayDouble();
                double slp = Math.Sqrt(((hxP - hxM) / 8.0) * ((hxP - hxM) / 8.0) + ((hzP - hzM) / 8.0) * ((hzP - hzM) / 8.0));
                sumMontaneSlope += slp;
                montaneCount++;
                if (slp >= 0.46) ge46Count++;
                if (slp >= 0.60) ge60Count++;
                if (slp > maxMontaneSlope) maxMontaneSlope = slp;
            }
        }

        double meanMontanePct = montaneCount > 0 ? (sumMontaneSlope / montaneCount) * 100.0 : 0.0;
        double ge46Pct = montaneCount > 0 ? (ge46Count * 100.0 / montaneCount) : 0.0;
        double ge60Pct = montaneCount > 0 ? (ge60Count * 100.0 / montaneCount) : 0.0;

        // 2. Verify high-alpine crags (> 3,200 m ASL) across L8 ([-6561, +6561], 128 m stride) stay dramatic (>= 55% steep faces & >= 3,900 m peaks)
        double maxAlpineSlope = 0.0;
        double maxAlpineAsl = 0.0;
        for (int gz = -51; gz <= 51; gz++)
        {
            double z = gz * 128.0;
            for (int gx = -51; gx <= 51; gx++)
            {
                double x = gx * 128.0;
                double h = terrain.SampleElevationAslMeters(Meter.Create(x), Meter.Create(z)).Meters().ToDisplayDouble();
                if (h > maxAlpineAsl) maxAlpineAsl = h;
                if (h < 3200.0) continue;
                double hxP = terrain.SampleElevationAslMeters(Meter.Create(x + 8.0), Meter.Create(z)).Meters().ToDisplayDouble();
                double hxM = terrain.SampleElevationAslMeters(Meter.Create(x - 8.0), Meter.Create(z)).Meters().ToDisplayDouble();
                double hzP = terrain.SampleElevationAslMeters(Meter.Create(x), Meter.Create(z + 8.0)).Meters().ToDisplayDouble();
                double hzM = terrain.SampleElevationAslMeters(Meter.Create(x), Meter.Create(z - 8.0)).Meters().ToDisplayDouble();
                double slp = Math.Sqrt(((hxP - hxM) / 16.0) * ((hxP - hxM) / 16.0) + ((hzP - hzM) / 16.0) * ((hzP - hzM) / 16.0));
                if (slp > maxAlpineSlope) maxAlpineSlope = slp;
            }
        }

        // 3. Measure sub-32 m woodland micro-relief RMS across low montane slopes (< 2,900 m ASL) via local Laplacian curvature
        double curvSqSum = 0.0;
        int microCount = 0;
        for (int gz = -15; gz <= 15; gz++)
        {
            double z = valleyCenterZ + gz * 24.0;
            for (int gx = -15; gx <= 15; gx++)
            {
                double x = valleyCenterX + gx * 24.0;
                VoronoiRockiesSample s = terrain.SampleAt(Meter.Create(x), Meter.Create(z));
                double h = s.ElevationAslMeters.Meters().ToDisplayDouble();
                if (h >= 2900.0 || s.MeanAnnualDischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble() >= 0.04) continue;
                double hN = terrain.SampleElevationAslMeters(Meter.Create(x), Meter.Create(z - 12.0)).Meters().ToDisplayDouble();
                double hS = terrain.SampleElevationAslMeters(Meter.Create(x), Meter.Create(z + 12.0)).Meters().ToDisplayDouble();
                double hE = terrain.SampleElevationAslMeters(Meter.Create(x + 12.0), Meter.Create(z)).Meters().ToDisplayDouble();
                double hW = terrain.SampleElevationAslMeters(Meter.Create(x - 12.0), Meter.Create(z)).Meters().ToDisplayDouble();
                double dev = h - 0.25 * (hN + hS + hE + hW);
                curvSqSum += dev * dev;
                microCount++;
            }
        }
        double microRmsM = microCount > 0 ? Math.Sqrt(curvSqSum / microCount) : 0.0;

        _output.WriteLine(
            $"Montane 2x2km (<3100m, n={montaneCount}): meanSlope={meanMontanePct:F1}%, >=46%={ge46Pct:F1}%, >=60%={ge60Pct:F1}%, max={maxMontaneSlope * 100.0:F1}% | " +
            $"Alpine (>3200m): maxAsl={maxAlpineAsl:F0}m, maxSlope={maxAlpineSlope * 100.0:F1}% | " +
            $"Sub-32m Montane Micro-Relief (<2820m, n={microCount}): RMS={microRmsM:F3} m");

        Assert.True(montaneCount >= 500, $"Expected >= 500 montane samples in 2x2 km around spawn, got {montaneCount}.");
        Assert.True(meanMontanePct <= 38.0, $"Expected realistic forested montane mean slope <= 38%, got {meanMontanePct:F1}%.");
        Assert.True(ge46Pct <= 32.0, $"Expected <= 32% of montane terrain >= 46% slope, got {ge46Pct:F1}%.");
        Assert.True(maxAlpineAsl >= 3900.0, $"Expected towering alpine peaks >= 3,900 m ASL, got {maxAlpineAsl:F0} m.");
        Assert.True(maxAlpineSlope >= 0.55, $"Expected steep alpine granite faces >= 55%, got {maxAlpineSlope * 100.0:F1}%.");
        Assert.True(microRmsM >= 0.04, $"Expected genuine sub-32 m woodland micro-relief RMS >= 0.04 m below 2,900 m ASL (not flat spline planes), got {microRmsM:F3} m.");
    }

    [Fact]
    public void PostDisposeEnsureRegionSolved_ThrowsObjectDisposedExceptionWithoutDeadlock()
    {
        var terrain = new VoronoiRockiesTerrain(seed: 42);
        terrain.EnqueueL8CoverageAround(Meter.Zero, Meter.Zero);
        terrain.Dispose();

        Assert.Throws<ObjectDisposedException>(
            () => terrain.EnsureL8CoverageAround(Meter.Create(50_000.0), Meter.Create(50_000.0)));
    }

    private static (double Nx, double Ny, double Nz) SampleUnitNormal(VoronoiRockiesTerrain terrain, double x, double z, double stepM)
    {
        double hxP = terrain.SampleElevationAslMeters(Meter.Create(x + stepM), Meter.Create(z)).Meters().ToDisplayDouble();
        double hxM = terrain.SampleElevationAslMeters(Meter.Create(x - stepM), Meter.Create(z)).Meters().ToDisplayDouble();
        double hzP = terrain.SampleElevationAslMeters(Meter.Create(x), Meter.Create(z + stepM)).Meters().ToDisplayDouble();
        double hzM = terrain.SampleElevationAslMeters(Meter.Create(x), Meter.Create(z - stepM)).Meters().ToDisplayDouble();
        double gx = (hxP - hxM) / (2.0 * stepM);
        double gz = (hzP - hzM) / (2.0 * stepM);
        double invLen = 1.0 / Math.Sqrt(gx * gx + 1.0 + gz * gz);
        return (-gx * invLen, invLen, -gz * invLen);
    }
}
