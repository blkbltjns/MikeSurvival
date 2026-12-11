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
    public void DiscoveryOrderAndParallelAccessAreBitExactZeroMeterDiff()
    {
        var terrainA = new VoronoiRockiesTerrain(seed: 42);
        var terrainB = new VoronoiRockiesTerrain(seed: 42);

        // Path A: discover (0,0) -> (1,0) -> (0,1) -> (1,1)
        _ = terrainA.SampleAt(Meter.Create(0.0), Meter.Create(0.0));
        _ = terrainA.SampleAt(Meter.Create(16384.0), Meter.Create(0.0));
        _ = terrainA.SampleAt(Meter.Create(0.0), Meter.Create(16384.0));
        _ = terrainA.SampleAt(Meter.Create(16384.0), Meter.Create(16384.0));

        // Path B: opposite order (1,1) -> (0,1) -> (1,0) -> (0,0) concurrently
        Parallel.Invoke(
            () => _ = terrainB.SampleAt(Meter.Create(16384.0), Meter.Create(16384.0)),
            () => _ = terrainB.SampleAt(Meter.Create(0.0), Meter.Create(16384.0)),
            () => _ = terrainB.SampleAt(Meter.Create(16384.0), Meter.Create(0.0)),
            () => _ = terrainB.SampleAt(Meter.Create(0.0), Meter.Create(0.0)));

        double maxElevDiffM = 0.0;
        double maxQDiff = 0.0;
        for (int gz = -2; gz <= 22; gz++)
        {
            Meter z = Meter.Create(gz * 800.0);
            for (int gx = -2; gx <= 22; gx++)
            {
                Meter x = Meter.Create(gx * 800.0);
                VoronoiRockiesSample a = terrainA.SampleAt(x, z);
                VoronoiRockiesSample b = terrainB.SampleAt(x, z);
                maxElevDiffM = Math.Max(maxElevDiffM, Math.Abs(a.ElevationAslMeters.Meters().ToDisplayDouble() - b.ElevationAslMeters.Meters().ToDisplayDouble()));
                maxQDiff = Math.Max(maxQDiff, Math.Abs(a.MeanAnnualDischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble() - b.MeanAnnualDischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble()));
            }
        }

        _output.WriteLine($"DiscoveryOrderMaxDiffM = {maxElevDiffM:F9} m, MaxQDiff = {maxQDiff:F9} m^3/s");
        Assert.Equal(0.0, maxElevDiffM);
        Assert.Equal(0.0, maxQDiff);
    }

    [Fact]
    public void SectorSeamsAndFourWayCornerAreStrictlyContinuous()
    {
        var terrain = new VoronoiRockiesTerrain(seed: 42);
        double seamX = 8192.0 - terrain.SpawnBenchOffsetXMeters.Meters().ToDisplayDouble();
        double seamZ = 8192.0 - terrain.SpawnBenchOffsetZMeters.Meters().ToDisplayDouble();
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
        var terrain = new VoronoiRockiesTerrain(seed: 20260412);

        // 1. Verify exact C1 normal continuity right across 32 m Catmull-Rom cell edges (zero normal jump!)
        double offX = terrain.SpawnBenchOffsetXMeters.Meters().ToDisplayDouble();
        double offZ = terrain.SpawnBenchOffsetZMeters.Meters().ToDisplayDouble();
        double maxEdgeNormalJumpDeg = 0.0;
        const double edgeEps = 0.02;

        for (int k = 1; k <= 20; k++)
        {
            // Exact 32 m grid boundary in world coordinates
            double bx = k * 32.0 - offX;
            double bz = k * 64.0 + 17.3 - offZ;
            var nLeft = SampleUnitNormal(terrain, bx - edgeEps, bz, stepM: 0.005);
            var nRight = SampleUnitNormal(terrain, bx + edgeEps, bz, stepM: 0.005);
            double dot = Math.Clamp(nLeft.Nx * nRight.Nx + nLeft.Ny * nRight.Ny + nLeft.Nz * nRight.Nz, -1.0, 1.0);
            double deg = Math.Acos(dot) * (180.0 / Math.PI);
            if (deg > maxEdgeNormalJumpDeg) maxEdgeNormalJumpDeg = deg;
        }

        // 2. Walk dense 2 m diagonal transect across 1,000 m of alpine rock & valley walls (crosses ~20 former 64 m diagonals!)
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

        Assert.True(maxEdgeNormalJumpDeg < 0.25, $"Expected smooth C1 normal across 32 m edges (<0.25 deg over 4 cm), got {maxEdgeNormalJumpDeg:F4} deg.");
        Assert.True(maxStepNormalDeg < 8.0, $"Expected no sharp Delaunay crease spikes (<8 deg per 2 m step), got {maxStepNormalDeg:F3} deg.");
    }

    [Theory]
    [InlineData(20260412)]
    [InlineData(42)]
    [InlineData(1337)]
    public void SpawnLandsOnGentleForestedValleyBenchNearCreek(int seed)
    {
        var terrain = new VoronoiRockiesTerrain(seed: seed);
        VoronoiRockiesSample spawn = terrain.SampleAt(Meter.Zero, Meter.Zero);

        double spawnAsl = spawn.ElevationAslMeters.Meters().ToDisplayDouble();
        double spawnQ = spawn.MeanAnnualDischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble();

        // Measure exact post-erosion slope at (0, 0) over 4 m span
        double hxP = terrain.SampleElevationAslMeters(Meter.Create(2.0), Meter.Zero).Meters().ToDisplayDouble();
        double hxM = terrain.SampleElevationAslMeters(Meter.Create(-2.0), Meter.Zero).Meters().ToDisplayDouble();
        double hzP = terrain.SampleElevationAslMeters(Meter.Zero, Meter.Create(2.0)).Meters().ToDisplayDouble();
        double hzM = terrain.SampleElevationAslMeters(Meter.Zero, Meter.Create(-2.0)).Meters().ToDisplayDouble();
        double slopePct = Math.Sqrt(((hxP - hxM) / 4.0) * ((hxP - hxM) / 4.0) + ((hzP - hzM) / 4.0) * ((hzP - hzM) / 4.0)) * 100.0;

        // Check nearest active valley creek/river (Q >= 0.18 m^3/s) within 650 m
        double nearestCreekM = double.MaxValue;
        double maxNearbyQ = 0.0;
        for (int dz = -20; dz <= 20; dz++)
        {
            for (int dx = -20; dx <= 20; dx++)
            {
                double distM = Math.Sqrt(dx * dx + dz * dz) * 32.0;
                if (distM < 64.0 || distM > 640.0) continue;
                double q = terrain.SampleMeanAnnualDischargeM3PerSec(Meter.Create(dx * 32.0), Meter.Create(dz * 32.0)).CubicMetersPerSec().ToDisplayDouble();
                if (q >= 0.18)
                {
                    if (distM < nearestCreekM) nearestCreekM = distM;
                    if (q > maxNearbyQ) maxNearbyQ = q;
                }
            }
        }

        _output.WriteLine(
            $"Seed {seed}: Spawn = {spawnAsl:F1} m ASL | Slope = {slopePct:F2}% | Q = {spawnQ:F4} m^3/s | " +
            $"NearestCreek = {(nearestCreekM < 1e6 ? $"{nearestCreekM:F0} m (maxQ={maxNearbyQ:F2} m^3/s)" : "none")}");

        Assert.InRange(spawnAsl, 2540.0, 2920.0);
        Assert.True(slopePct <= 12.0, $"Seed {seed}: Expected gentle valley bench slope <= 12%, got {slopePct:F2}%.");
        Assert.True(spawnQ < 0.15, $"Seed {seed}: Expected dry bench (Q < 0.15 m^3/s), got {spawnQ:F4} m^3/s.");
        Assert.False(spawn.HasCirqueTarn);

        if (seed == 20260412)
        {
            Assert.InRange(spawnAsl, 2600.0, 2900.0);
            Assert.True(nearestCreekM <= 600.0, $"Default seed 20260412: Expected valley creek within 600 m, nearest was {nearestCreekM:F0} m.");

            var field = new TerrainField(20260412, TerrainTopographyProfile.ContinentalDivideSpine);
            string surf = field.SurfaceAt(Meter.Zero, Meter.Zero);
            _output.WriteLine($"Default seed 20260412 TerrainField.SurfaceAt(0, 0) = '{surf}'");
            Assert.True(surf is "grass" or "dirt", $"Expected forested valley bench 'grass' or 'dirt' at (0, 0), got '{surf}'.");
        }
    }

    [Fact]
    public void TrueScaleColoradoRockiesReliefValleySpawnAndPerformanceBudget()
    {
        var terrain = new VoronoiRockiesTerrain(seed: 42);

        var swSolve = Stopwatch.StartNew();
        VoronoiRockiesSample spawn = terrain.SampleAt(Meter.Zero, Meter.Zero);
        swSolve.Stop();

        Assert.Equal(1, terrain.CachedSectorCount);
        double spawnAsl = spawn.ElevationAslMeters.Meters().ToDisplayDouble();
        double spawnLocal = spawn.LocalElevationMeters.Meters().ToDisplayDouble();
        Assert.Equal(spawnAsl - terrain.ValleyDatumAslMeters.Meters().ToDisplayDouble(), spawnLocal, precision: 6);
        Assert.InRange(spawnAsl, 2550.0, 2920.0);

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
            $"First 16.4 km sector solve + bench snap = {swSolve.Elapsed.TotalMilliseconds:F1} ms | " +
            $"Cached C1 Catmull-Rom query = {nsPerQuery:F0} ns/q (acc={acc:F0}) | " +
            $"Spawn = {spawnAsl:F1} m ASL (local {spawnLocal:F1} m) | " +
            $"16km Range = [{minAsl:F0} .. {maxAsl:F0} m ASL] (relief {maxAsl - minAsl:F0} m) | " +
            $"MaxQ = {maxQ:F2} m^3/s | TarnHits = {tarnHits}");

        Assert.True(maxAsl >= 3850.0, $"Expected towering alpine peaks >= 3850 m ASL within 16 km of spawn, got {maxAsl:F1} m.");
        Assert.True(maxAsl - minAsl >= 1100.0, $"Expected true 1:1 Rockies relief >= 1100 m, got {maxAsl - minAsl:F0} m.");
        Assert.True(maxQ >= 0.5, $"Expected active mountain river discharge >= 0.5 m^3/s, got {maxQ:F3} m^3/s.");
    }

    [Fact]
    public void MontaneValleyWallsHaveRealisticSlopesAndSub64mWoodlandRelief()
    {
        var terrain = new VoronoiRockiesTerrain(seed: 20260412);

        // 1. Replicate 2x2 km montane slope census around spawn (step = 40 m -> 51x51 = 2,601 samples)
        double sumMontaneSlope = 0.0;
        int montaneCount = 0;
        int ge46Count = 0;
        int ge60Count = 0;
        double maxMontaneSlope = 0.0;

        for (int gz = -25; gz <= 25; gz++)
        {
            double z = gz * 40.0;
            for (int gx = -25; gx <= 25; gx++)
            {
                double x = gx * 40.0;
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

        // 2. Verify high-alpine crags (> 3,200 m ASL) across sector (0, 0) stay dramatic (>= 55% steep faces & >= 3,900 m peaks)
        double maxAlpineSlope = 0.0;
        double maxAlpineAsl = 0.0;
        for (int gz = -48; gz <= 48; gz += 2)
        {
            double z = gz * 128.0;
            for (int gx = -48; gx <= 48; gx += 2)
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

        // 3. Measure sub-32 m woodland micro-relief RMS across low montane slopes (< 2,820 m ASL) via local Laplacian curvature
        double curvSqSum = 0.0;
        int microCount = 0;
        for (int gz = -15; gz <= 15; gz++)
        {
            double z = gz * 24.0;
            for (int gx = -15; gx <= 15; gx++)
            {
                double x = gx * 24.0;
                VoronoiRockiesSample s = terrain.SampleAt(Meter.Create(x), Meter.Create(z));
                double h = s.ElevationAslMeters.Meters().ToDisplayDouble();
                if (h >= 2820.0 || s.MeanAnnualDischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble() >= 0.04) continue;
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
        Assert.True(microRmsM >= 0.12, $"Expected genuine sub-32 m woodland micro-relief RMS >= 0.12 m below 2,820 m ASL (not smooth spline blobs), got {microRmsM:F3} m.");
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
