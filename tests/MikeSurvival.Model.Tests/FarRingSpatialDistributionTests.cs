using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace MikeSurvival.Model.Tests;

public sealed class FarRingSpatialDistributionTests
{
    private static uint RawFnv1a(string id)
    {
        uint h = 2166136261u;
        for (int i = 0; i < id.Length; i++)
            h = (h ^ id[i]) * 16777619u;
        return h;
    }

    // Matches TerrainStreamer3D.StableHash (FNV-1a + Murmur3 fmix32 finalizer).
    private static uint StableHash(string id)
    {
        uint h = RawFnv1a(id);
        h ^= h >> 16;
        h *= 0x85EBCA6Bu;
        h ^= h >> 13;
        h *= 0xC2B2AE35u;
        h ^= h >> 16;
        return h;
    }

    // Matches TerrainStreamer3D Mix64 + HashFarImpostor (SplitMix64 64-bit mixer).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Mix64(ulong x)
    {
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
        return x ^ (x >> 31);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong HashFarImpostor(ulong ringSalt, int ix, int iz, uint slot, uint stream)
    {
        ulong z = ringSalt + (ulong)(uint)ix * 0x9E3779B97F4A7C15UL;
        z = Mix64(z ^ ((ulong)(uint)iz * 0xD6E8FEB86659FD93UL));
        return Mix64(z + (((ulong)slot << 32) | stream) * 0x9E3779B97F4A7C15UL);
    }

    private static double PearsonCorrelation(IReadOnlyList<double> xs, IReadOnlyList<double> ys)
    {
        int n = xs.Count;
        double meanX = 0.0;
        double meanY = 0.0;
        for (int i = 0; i < n; i++)
        {
            meanX += xs[i];
            meanY += ys[i];
        }
        meanX /= n;
        meanY /= n;

        double num = 0.0;
        double denX = 0.0;
        double denY = 0.0;
        for (int i = 0; i < n; i++)
        {
            double dx = xs[i] - meanX;
            double dy = ys[i] - meanY;
            num += dx * dy;
            denX += dx * dx;
            denY += dy * dy;
        }
        return num / Math.Sqrt(denX * denY);
    }

    [Fact]
    public void StableHash_WithMurmur3Finalizer_EliminatesConsecutiveRowAndDecadeAutocorrelation()
    {
        const int ixCount = 60;
        const int izCount = 20; // iz = 0..19 spans single-digit and 9 -> 10 decade boundary.
        const double invTwoPow32 = 1.0 / 4294967296.0;

        var rawCurr = new List<double>(ixCount * (izCount - 1));
        var rawNext = new List<double>(ixCount * (izCount - 1));
        var stableCurr = new List<double>(ixCount * (izCount - 1));
        var stableNext = new List<double>(ixCount * (izCount - 1));

        var stableDecade9 = new List<double>(200);
        var stableDecade10 = new List<double>(200);

        for (int ix = 0; ix < ixCount; ix++)
        {
            for (int iz = 0; iz < izCount - 1; iz++)
            {
                string a = $"site_{ix}_{iz}";
                string b = $"site_{ix}_{iz + 1}";

                rawCurr.Add(RawFnv1a(a) * invTwoPow32);
                rawNext.Add(RawFnv1a(b) * invTwoPow32);

                stableCurr.Add(StableHash(a) * invTwoPow32);
                stableNext.Add(StableHash(b) * invTwoPow32);
            }
        }

        for (int ix = 0; ix < 200; ix++)
        {
            stableDecade9.Add(StableHash($"site_{ix}_9") * invTwoPow32);
            stableDecade10.Add(StableHash($"site_{ix}_10") * invTwoPow32);
        }

        double rawLag1 = PearsonCorrelation(rawCurr, rawNext);
        double stableLag1 = PearsonCorrelation(stableCurr, stableNext);
        double decadeLag = PearsonCorrelation(stableDecade9, stableDecade10);

        // Raw FNV-1a advances by a tiny constant stride (16777619 / 2^32) per trailing digit,
        // creating strong row-to-row autocorrelation.
        Assert.True(Math.Abs(rawLag1) > 0.50,
            $"Expected raw FNV-1a lag-1 autocorrelation to be severe, got {rawLag1:F4}.");

        // Murmur3 fmix32 finalizer destroys consecutive row and decade correlation.
        Assert.InRange(stableLag1, -0.08, 0.08);
        Assert.InRange(decadeLag, -0.15, 0.15);
    }

    [Fact]
    public void HomogeneousSpatialPoisson2D_WithSplitMix64_PassesClarkEvansAndMeanCount()
    {
        const int gridSide = 48;
        const double spacingM = 10.0;
        const double domainM = gridSide * spacingM;
        const float cellLambda = 0.65f;
        const ulong ringSalt = 0x517CC1B727220A95UL;

        var pointsX = new List<double>((int)(gridSide * gridSide * cellLambda) + 64);
        var pointsZ = new List<double>((int)(gridSide * gridSide * cellLambda) + 64);
        var subCellBins = new int[25];

        for (int iz = 0; iz < gridSide; iz++)
        {
            for (int ix = 0; ix < gridSide; ix++)
            {
                float uCount = (HashFarImpostor(ringSalt, ix, iz, 0u, 0u) & 0xFFFFFFUL) * (1.0f / 16777216.0f);
                float p = MathF.Exp(-cellLambda);
                float cdf = p;
                int kCount = 0;
                while (kCount < 4 && uCount >= cdf)
                {
                    kCount++;
                    p *= cellLambda / kCount;
                    cdf += p;
                }

                for (uint slot = 0; slot < (uint)kCount; slot++)
                {
                    ulong hPos = HashFarImpostor(ringSalt, ix, iz, slot, 1u);
                    float ux = (hPos & 0xFFFFFFUL) * (1.0f / 16777216.0f);
                    float uz = ((hPos >> 24) & 0xFFFFFFUL) * (1.0f / 16777216.0f);

                    pointsX.Add((ix + (double)ux) * spacingM);
                    pointsZ.Add((iz + (double)uz) * spacingM);

                    int bx = Math.Clamp((int)(ux * 5.0f), 0, 4);
                    int bz = Math.Clamp((int)(uz * 5.0f), 0, 4);
                    subCellBins[bz * 5 + bx]++;
                }
            }
        }

        int n = pointsX.Count;
        double observedMeanPerCell = (double)n / (gridSide * gridSide);

        // Expected mean of Poisson(0.65) capped at 4 is 0.64954.
        Assert.InRange(observedMeanPerCell, cellLambda - 0.055, cellLambda + 0.055);

        // Sub-cell uniformity (5x5 chi-square, df = 24, p = 0.001 critical = 51.18): zero lattice clustering.
        double expectedBin = n / 25.0;
        double chiSq = 0.0;
        for (int b = 0; b < 25; b++)
        {
            double diff = subCellBins[b] - expectedBin;
            chiSq += (diff * diff) / expectedBin;
        }
        Assert.True(chiSq < 51.18, $"Sub-cell fractional coordinates failed uniformity chi-square ({chiSq:F2}).");

        // Toroidal Clark-Evans nearest-neighbor index R = 2 * sqrt(rho) * mean(r_nn), CSR => R ~ 1.0.
        double sumNn = 0.0;
        for (int i = 0; i < n; i++)
        {
            double xi = pointsX[i];
            double zi = pointsZ[i];
            double minDistSq = double.MaxValue;
            for (int j = 0; j < n; j++)
            {
                if (i == j) continue;
                double dx = Math.Abs(pointsX[j] - xi);
                double dz = Math.Abs(pointsZ[j] - zi);
                if (dx > domainM * 0.5) dx = domainM - dx;
                if (dz > domainM * 0.5) dz = domainM - dz;
                double d2 = dx * dx + dz * dz;
                if (d2 < minDistSq) minDistSq = d2;
            }
            sumNn += Math.Sqrt(minDistSq);
        }

        double meanNn = sumNn / n;
        double rho = n / (domainM * domainM);
        double expectedNn = 0.5 / Math.Sqrt(rho);
        double clarkEvansR = meanNn / expectedNn;

        Assert.InRange(clarkEvansR, 0.88, 1.12);
    }

    [Fact]
    public void InhomogeneousSpatialPoisson2D_ThinnedByContinuousIntensity_MatchesRegionalIntegrals()
    {
        const int gridSide = 48;
        const float upperBoundLambda = 1.20f;
        const ulong ringSalt = 0xA24BAED4963EE407UL;

        int lowHalfCount = 0;
        int highHalfCount = 0;
        double expectedLow = 0.0;
        double expectedHigh = 0.0;

        for (int iz = 0; iz < gridSide; iz++)
        {
            for (int ix = 0; ix < gridSide; ix++)
            {
                // Continuous linear intensity gradient across x in [0, 1]: lambda(x) = 0.25 + 0.90 * x.
                double cellCenterFrac = (ix + 0.5) / gridSide;
                double cellExpected = 0.25 + 0.90 * cellCenterFrac;
                if (ix < gridSide / 2) expectedLow += cellExpected;
                else expectedHigh += cellExpected;

                float uCount = (HashFarImpostor(ringSalt, ix, iz, 0u, 0u) & 0xFFFFFFUL) * (1.0f / 16777216.0f);
                float p = MathF.Exp(-upperBoundLambda);
                float cdf = p;
                int kCount = 0;
                while (kCount < 6 && uCount >= cdf)
                {
                    kCount++;
                    p *= upperBoundLambda / kCount;
                    cdf += p;
                }

                for (uint slot = 0; slot < (uint)kCount; slot++)
                {
                    ulong hPos = HashFarImpostor(ringSalt, ix, iz, slot, 1u);
                    float ux = (hPos & 0xFFFFFFUL) * (1.0f / 16777216.0f);
                    double xFrac = (ix + (double)ux) / gridSide;
                    float localLambda = (float)(0.25 + 0.90 * xFrac);
                    float acceptProb = Math.Clamp(localLambda / upperBoundLambda, 0.0f, 1.0f);

                    float rollAccept = (HashFarImpostor(ringSalt, ix, iz, slot, 2u) & 0xFFFFFFUL) * (1.0f / 16777216.0f);
                    if (rollAccept >= acceptProb)
                        continue;

                    if (xFrac < 0.5) lowHalfCount++;
                    else highHalfCount++;
                }
            }
        }

        // Standard deviation for Poisson count N is sqrt(N); allow 4 sigma for deterministic verification.
        double tolLow = 4.0 * Math.Sqrt(expectedLow);
        double tolHigh = 4.0 * Math.Sqrt(expectedHigh);
        Assert.InRange(lowHalfCount, expectedLow - tolLow, expectedLow + tolLow);
        Assert.InRange(highHalfCount, expectedHigh - tolHigh, expectedHigh + tolHigh);
        Assert.True(highHalfCount > lowHalfCount * 1.6,
            $"Expected high-intensity half ({highHalfCount}) to substantially exceed low-intensity half ({lowHalfCount}).");
    }
}
