using System;

namespace MikeSurvival.Model;

/// <summary>Shared internal unit-typed math, interpolation, and deterministic hash helpers.</summary>
internal static class ModelMath
{
    private const double HashScale = 1.0 / (1UL << 53);
    private static readonly Fraction F2 = Fraction.Of(2.0);
    private static readonly Fraction F3 = Fraction.Of(3.0);

    internal static Fraction SmoothStepNormalized(Fraction t)
    {
        Fraction clamped = t.Limit01();
        return clamped * clamped * (F3 - F2 * clamped);
    }

    internal static Fraction SmoothStep(Fraction edge0, Fraction edge1, Fraction x)
    {
        if (edge1 <= edge0)
            return x >= edge1 ? Fraction.One : Fraction.Zero;
        if (x <= edge0)
            return Fraction.Zero;
        if (x >= edge1)
            return Fraction.One;
        return SmoothStepNormalized((x - edge0) / (edge1 - edge0));
    }

    internal static Fraction SmoothStep(Meter edge0, Meter edge1, Meter x)
    {
        if (edge1 <= edge0)
            return x >= edge1 ? Fraction.One : Fraction.Zero;
        if (x <= edge0)
            return Fraction.Zero;
        if (x >= edge1)
            return Fraction.One;
        return SmoothStepNormalized((x - edge0) / (edge1 - edge0));
    }

    internal static Fraction SmoothStep(TempC edge0, TempC edge1, TempC x)
    {
        if (edge1 <= edge0)
            return x >= edge1 ? Fraction.One : Fraction.Zero;
        if (x <= edge0)
            return Fraction.Zero;
        if (x >= edge1)
            return Fraction.One;
        return SmoothStepNormalized((x - edge0) / (edge1 - edge0));
    }

    internal static Fraction SmoothStep(SpeedMps edge0, SpeedMps edge1, SpeedMps x)
    {
        if (edge1 <= edge0)
            return x >= edge1 ? Fraction.One : Fraction.Zero;
        if (x <= edge0)
            return Fraction.Zero;
        if (x >= edge1)
            return Fraction.One;
        return SmoothStepNormalized((x - edge0) / (edge1 - edge0));
    }

    internal static Fraction SmoothStep(PrecipRateMmPerHour edge0, PrecipRateMmPerHour edge1, PrecipRateMmPerHour x)
    {
        if (edge1 <= edge0)
            return x >= edge1 ? Fraction.One : Fraction.Zero;
        if (x <= edge0)
            return Fraction.Zero;
        if (x >= edge1)
            return Fraction.One;
        return SmoothStepNormalized((x - edge0) / (edge1 - edge0));
    }

    internal static Fraction Lerp(Fraction a, Fraction b, Fraction t) => a + (b - a) * t;

    internal static ulong SplitMix64(ulong h)
    {
        unchecked
        {
            h ^= h >> 30;
            h *= 0xBF58476D1CE4E5B9UL;
            h ^= h >> 27;
            h *= 0x94D049BB133111EBUL;
            return h ^ (h >> 31);
        }
    }

    internal static Fraction Hash01(long x, long z, int seed)
    {
        unchecked
        {
            ulong h = (ulong)x * 0x9E3779B97F4A7C15UL
                ^ (ulong)z * 0xBF58476D1CE4E5B9UL
                ^ (ulong)(uint)seed * 0x94D049BB133111EBUL;
            return Fraction.Of((SplitMix64(h) >> 11) * HashScale);
        }
    }

    internal static Fraction HashUnit(int seed, int salt)
    {
        unchecked
        {
            uint x = (uint)(seed * 747796405) ^ (uint)(salt * 2891336453u) ^ 0x9E3779B9u;
            x = ((x >> 16) ^ x) * 0x45d9f3bu;
            x = ((x >> 16) ^ x) * 0x45d9f3bu;
            x = (x >> 16) ^ x;
            return Fraction.Of((x & 0x00FFFFFFu) / 16777216.0);
        }
    }

    internal static int CeilingSubsteps(Fraction ratio, int maxSubsteps)
    {
        if (ratio <= Fraction.One) return 1;
        int n = ratio.CeilingToInt();
        if (n < 1) return 1;
        return n > maxSubsteps ? maxSubsteps : n;
    }
}
