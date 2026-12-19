using System.Runtime.CompilerServices;

namespace MikeSurvival.Model;

public sealed partial class VoronoiRockiesTerrain
{
    // --- Pure deterministic O(1) hash, noise, multifractal, and micro-facet math ---

    private static readonly Fraction SpurNoiseFreq = Fraction.Of(0.0045);
    private static readonly Fraction KnollNoiseFreq = Fraction.Of(0.022);
    private static readonly Fraction MacroCragNoiseFreq = Fraction.Of(0.00050);
    private static readonly Fraction FineCragNoiseFreq = Fraction.Of(0.0055);
    private static readonly Fraction MacroCragOctaveLacunarity = Fraction.Of(2.05);

    private static Fraction[] BuildGradDirs(bool isSin)
    {
        var dirs = new Fraction[16];
        Fraction step = Fraction.Pi * F2 / Fraction.Of(16);
        for (int i = 0; i < 16; i++)
        {
            Fraction ang = step * Fraction.Of(i);
            dirs[i] = isSin ? ang.Sin() : ang.Cos();
        }
        return dirs;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Hash2D(long ix, long iz, int seed) => ModelMath.Hash2D(ix, iz, seed);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction Hash01(long ix, long iz, int seed)
    {
        int bits = (int)((Hash2D(ix, iz, seed) >> 33) & 0x7FFFFFFFUL);
        return Fraction.Of(bits) * InvTwoPow31;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction GradNoiseD(Fraction x, Fraction z, int seed, out Fraction dx, out Fraction dz)
    {
        long ix = x.FloorToLong();
        long iz = z.FloorToLong();
        Fraction fx = x - Fraction.Of(ix);
        Fraction fz = z - Fraction.Of(iz);

        Fraction ux = fx * fx * fx * (fx * (fx * F6 - F15) + F10);
        Fraction uz = fz * fz * fz * (fz * (fz * F6 - F15) + F10);
        Fraction dux = F30 * fx * fx * (fx * (fx - F2) + F1);
        Fraction duz = F30 * fz * fz * (fz * (fz - F2) + F1);

        int h00 = (int)(Hash2D(ix, iz, seed) & 15UL);
        int h10 = (int)(Hash2D(ix + 1L, iz, seed) & 15UL);
        int h01 = (int)(Hash2D(ix, iz + 1L, seed) & 15UL);
        int h11 = (int)(Hash2D(ix + 1L, iz + 1L, seed) & 15UL);

        Fraction gx00 = GradDirX[h00], gz00 = GradDirZ[h00];
        Fraction gx10 = GradDirX[h10], gz10 = GradDirZ[h10];
        Fraction gx01 = GradDirX[h01], gz01 = GradDirZ[h01];
        Fraction gx11 = GradDirX[h11], gz11 = GradDirZ[h11];

        Fraction n00 = gx00 * fx + gz00 * fz;
        Fraction n10 = gx10 * (fx - F1) + gz10 * fz;
        Fraction n01 = gx01 * fx + gz01 * (fz - F1);
        Fraction n11 = gx11 * (fx - F1) + gz11 * (fz - F1);

        Fraction k0 = n00;
        Fraction k1 = n10 - n00;
        Fraction k2 = n01 - n00;
        Fraction k3 = n00 - n10 - n01 + n11;

        Fraction val = k0 + k1 * ux + k2 * uz + k3 * ux * uz;
        Fraction gLerpX = gx00 + (gx10 - gx00) * ux + (gx01 - gx00) * uz + (gx00 - gx10 - gx01 + gx11) * ux * uz;
        Fraction gLerpZ = gz00 + (gz10 - gz00) * ux + (gz01 - gz00) * uz + (gz00 - gz10 - gz01 + gz11) * ux * uz;

        // Scale analytical derivatives by Sqrt2 to match the scaled return value (val * Sqrt2).
        dx = (gLerpX + dux * (k1 + k3 * uz)) * Sqrt2;
        dz = (gLerpZ + duz * (k2 + k3 * ux)) * Sqrt2;
        return val * Sqrt2;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction GradNoise(Fraction x, Fraction z, int seed)
    {
        long ix = x.FloorToLong();
        long iz = z.FloorToLong();
        Fraction fx = x - Fraction.Of(ix);
        Fraction fz = z - Fraction.Of(iz);

        Fraction ux = fx * fx * fx * (fx * (fx * F6 - F15) + F10);
        Fraction uz = fz * fz * fz * (fz * (fz * F6 - F15) + F10);

        int h00 = (int)(Hash2D(ix, iz, seed) & 15UL);
        int h10 = (int)(Hash2D(ix + 1L, iz, seed) & 15UL);
        int h01 = (int)(Hash2D(ix, iz + 1L, seed) & 15UL);
        int h11 = (int)(Hash2D(ix + 1L, iz + 1L, seed) & 15UL);

        Fraction n00 = GradDirX[h00] * fx + GradDirZ[h00] * fz;
        Fraction n10 = GradDirX[h10] * (fx - F1) + GradDirZ[h10] * fz;
        Fraction n01 = GradDirX[h01] * fx + GradDirZ[h01] * (fz - F1);
        Fraction n11 = GradDirX[h11] * (fx - F1) + GradDirZ[h11] * (fz - F1);

        Fraction nx0 = n00 + (n10 - n00) * ux;
        Fraction nx1 = n01 + (n11 - n01) * ux;
        return (nx0 + (nx1 - nx0) * uz) * Sqrt2;
    }

    private static Fraction FbmRotated(Fraction x, Fraction z, int octaves, int seed)
    {
        Fraction lacunarity = Fraction.Of(2.03);
        Fraction sum = F0;
        Fraction amp = F1;
        Fraction norm = F0;
        Fraction cx = x, cz = z;
        for (int o = 0; o < octaves; o++)
        {
            sum += amp * GradNoise(cx, cz, seed + o * 101);
            norm += amp;
            amp *= F0_5;
            Fraction nx = (RotCos37 * cx - RotSin37 * cz) * lacunarity + Fraction.Of(13.7);
            Fraction nz = (RotSin37 * cx + RotCos37 * cz) * lacunarity - Fraction.Of(9.3);
            cx = nx; cz = nz;
        }
        return sum / norm;
    }

    private static Fraction ErodedRidgedMultifractal(
        Fraction x, Fraction z, int octaves, int seed,
        Fraction lacunarity, Fraction gain, Fraction slopeDamp, Fraction ridgeSharpness)
    {
        Fraction sum = F0;
        Fraction amp = F1;
        Fraction norm = F0;
        Fraction dSumX = F0, dSumZ = F0;
        Fraction cx = x, cz = z;
        Fraction m00 = F1, m01 = F0, m10 = F0, m11 = F1;
        Fraction weight = F1;

        for (int o = 0; o < octaves; o++)
        {
            Fraction n = GradNoiseD(cx, cz, seed + o * 131, out Fraction gx, out Fraction gz);
            Fraction absN = (n * n + F0_012).Sqrt();
            Fraction ridge = Fraction.Max(F0, F1 - absN);
            Fraction rPow = ridge.Pow(ridgeSharpness);

            Fraction dRidgeDn = -n / absN;
            Fraction ldx = dRidgeDn * gx;
            Fraction ldz = dRidgeDn * gz;

            dSumX += amp * (m00 * ldx + m10 * ldz);
            dSumZ += amp * (m01 * ldx + m11 * ldz);

            Fraction gradSq = dSumX * dSumX + dSumZ * dSumZ;
            Fraction erosionDamp = F1 / (F1 + slopeDamp * gradSq);

            sum += amp * (rPow * weight * erosionDamp);
            norm += amp;

            weight = (Fraction.Of(0.32) + Fraction.Of(0.95) * ridge).LimitTo(F0_25, F1);
            amp *= gain;

            Fraction nx = (RotCos37 * cx - RotSin37 * cz) * lacunarity + Fraction.Of(17.3);
            Fraction nz = (RotSin37 * cx + RotCos37 * cz) * lacunarity - Fraction.Of(11.9);
            cx = nx; cz = nz;

            Fraction nm00 = (RotCos37 * m00 - RotSin37 * m10) * lacunarity;
            Fraction nm01 = (RotCos37 * m01 - RotSin37 * m11) * lacunarity;
            Fraction nm10 = (RotSin37 * m00 + RotCos37 * m10) * lacunarity;
            Fraction nm11 = (RotSin37 * m01 + RotCos37 * m11) * lacunarity;
            m00 = nm00; m01 = nm01; m10 = nm10; m11 = nm11;
        }
        return sum / norm;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Meter ApplyMicroFacetsFast(
        Meter worldXMeters,
        Meter worldZMeters,
        Meter elevAslMeters,
        DischargeM3PerSec dischargeM3PerSec,
        Meter tarnSupportMeters)
    {
        if (tarnSupportMeters < TarnSupportThresholdMeters)
        {
            // Active mountain creeks & rivers (Q >= 0.04..0.20 m^3/s) scour smooth monotonic channels free of micro-noise.
            Fraction streamDamp = F1 - ModelMath.SmoothStep(
                StreamScourLowDischargeM3PerSec.CubicMetersPerSec(),
                StreamScourHighDischargeM3PerSec.CubicMetersPerSec(),
                dischargeM3PerSec.CubicMetersPerSec());
            if (streamDamp > F1e_3)
            {
                Fraction worldX = worldXMeters.Meters();
                Fraction worldZ = worldZMeters.Meters();

                // 1. Continuous C1 montane woodland relief (2,400 m ASL upward — stepped benches, rocky spurs & woodland knolls).
                Fraction montaneRamp = F0_45 + F0_55 * ModelMath.SmoothStep(MontaneReliefLowAslMeters, MontaneReliefHighAslMeters, elevAslMeters);
                Fraction sx0 = worldX * SpurNoiseFreq + Fraction.Of(4.3);
                Fraction sz0 = worldZ * SpurNoiseFreq - Fraction.Of(7.2);
                Fraction ns = GradNoise(sx0, sz0, Seed + 1117);
                Fraction rs = Fraction.Max(F0, F1 - (ns * ns + F0_012).Sqrt());
                Fraction spurVal = rs * rs.Sqrt() - F0_38;

                Fraction knollVal = GradNoise(worldX * KnollNoiseFreq - Fraction.Of(1.9), worldZ * KnollNoiseFreq + Fraction.Of(5.3), Seed + 1151);

                Meter delta = (MontaneSpurAmplitudeMeters * (spurVal * montaneRamp)
                             + MontaneKnollAmplitudeMeters * (knollVal * montaneRamp)) * streamDamp;

                // 2. High-subalpine to alpine granite bedrock facets & fractured crags (> 2,920 m ASL).
                if (elevAslMeters > AlpineCragLowAslMeters)
                {
                    Fraction macroGate = F0_28 * ModelMath.SmoothStep(AlpineCragLowAslMeters, AlpineCragMidAslMeters, elevAslMeters)
                                       + F0_72 * ModelMath.SmoothStep(AlpineCragHighLowAslMeters, AlpineCragPeakAslMeters, elevAslMeters);

                    Fraction mx0 = worldX * MacroCragNoiseFreq + Fraction.Of(3.7);
                    Fraction mz0 = worldZ * MacroCragNoiseFreq - Fraction.Of(8.1);
                    Fraction n0 = GradNoise(mx0, mz0, Seed + 929);
                    Fraction r0 = Fraction.Max(F0, F1 - (n0 * n0 + F0_012).Sqrt());
                    Fraction mx1 = (RotCos37 * mx0 - RotSin37 * mz0) * MacroCragOctaveLacunarity;
                    Fraction mz1 = (RotSin37 * mx0 + RotCos37 * mz0) * MacroCragOctaveLacunarity;
                    Fraction n1 = GradNoise(mx1, mz1, Seed + 1060);
                    Fraction r1 = Fraction.Max(F0, F1 - (n1 * n1 + F0_012).Sqrt());
                    Fraction macroCrag = (r0 * r0.Sqrt() + F0_45 * r1 * r1.Sqrt()) * Inv1_45;

                    Fraction fineGate = ModelMath.SmoothStep(FineCragLowAslMeters, FineCragHighAslMeters, elevAslMeters);
                    Fraction nf = GradNoise(worldX * FineCragNoiseFreq - Fraction.Of(2.1), worldZ * FineCragNoiseFreq + Fraction.Of(6.4), Seed + 977);
                    Fraction rf = Fraction.Max(F0, F1 - (nf * nf + F0_012).Sqrt());
                    Fraction fineCrag = rf * rf.Sqrt();

                    delta += AlpineMicroAreteAmplitudeMeters * (macroGate * (macroCrag - F0_38) * streamDamp)
                           + FineCragAmplitudeMeters * (fineGate * (fineCrag - F0_38) * streamDamp);
                }

                if (tarnSupportMeters > Meter.Zero)
                    delta *= F1 - ModelMath.SmoothStep(Meter.Zero, TarnSupportThresholdMeters, tarnSupportMeters);
                return elevAslMeters + delta;
            }
        }
        return elevAslMeters;
    }
}
