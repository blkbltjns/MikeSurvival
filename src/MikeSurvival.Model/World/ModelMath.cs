using System.Runtime.CompilerServices;

namespace MikeSurvival.Model;

/// <summary>Shared internal unit-typed math, interpolation, and deterministic hash helpers.</summary>
internal static class ModelMath
{
    private static readonly Fraction HashScale53Frac = Fraction.One / Fraction.Of(1L << 53);
    private static readonly Fraction HashScale24Frac = Fraction.One / Fraction.Of(16777216L);
    private static readonly Fraction SmoothCoeff2 = Fraction.Of(2.0);
    private static readonly Fraction SmoothCoeff3 = Fraction.Of(3.0);

    /// <summary>Hermite smoothstep supporting both ascending (<c>edge0 &lt; edge1</c>)
    /// and descending (<c>edge1 &lt; edge0</c>) transitions.</summary>
    internal static Fraction SmoothStep(Fraction edge0, Fraction edge1, Fraction x)
    {
        if (edge1 == edge0)
            return x >= edge1 ? Fraction.One : Fraction.Zero;
        Fraction t = ((x - edge0) / (edge1 - edge0)).Limit01();
        return t * t * (SmoothCoeff3 - SmoothCoeff2 * t);
    }

    internal static Fraction SmoothStep(Meter edge0, Meter edge1, Meter x)
        => SmoothStep(edge0.Meters(), edge1.Meters(), x.Meters());

    internal static Fraction SmoothStep(TempC edge0, TempC edge1, TempC x)
        => SmoothStep(edge0.Celsius(), edge1.Celsius(), x.Celsius());

    internal static Fraction SmoothStep(SpeedMps edge0, SpeedMps edge1, SpeedMps x)
        => SmoothStep(edge0.Mps(), edge1.Mps(), x.Mps());

    internal static Fraction SmoothStep(PrecipRateMmPerHour edge0, PrecipRateMmPerHour edge1, PrecipRateMmPerHour x)
        => SmoothStep(edge0.MmPerHour(), edge1.MmPerHour(), x.MmPerHour());

    internal static Fraction Lerp(Fraction a, Fraction b, Fraction t) => a + (b - a) * t;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong SplitMix64(ulong hash)
    {
        unchecked
        {
            hash ^= hash >> 30;
            hash *= 0xBF58476D1CE4E5B9UL;
            hash ^= hash >> 27;
            hash *= 0x94D049BB133111EBUL;
            return hash ^ (hash >> 31);
        }
    }

    /// <summary>Maps a 64-bit SplitMix64 hash uniformly into <c>[0, 1)</c> using the top 53 bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Fraction SplitMix64ToUnitFrac(ulong hash)
        => Fraction.Of((long)(hash >> 11)) * HashScale53Frac;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong Hash2D(long x, long z, int seed)
    {
        unchecked
        {
            ulong h = (ulong)x * 0x9E3779B97F4A7C15UL
                ^ (ulong)z * 0xBF58476D1CE4E5B9UL
                ^ (ulong)(uint)seed * 0x94D049BB133111EBUL;
            return SplitMix64(h);
        }
    }

    internal static Fraction Hash01(long x, long z, int seed)
        => SplitMix64ToUnitFrac(Hash2D(x, z, seed));

    internal static Fraction HashUnit(int seed, int salt)
    {
        unchecked
        {
            uint x = (uint)(seed * 747796405) ^ (uint)(salt * 2891336453u) ^ 0x9E3779B9u;
            x = ((x >> 16) ^ x) * 0x45d9f3bu;
            x = ((x >> 16) ^ x) * 0x45d9f3bu;
            x = (x >> 16) ^ x;
            return Fraction.Of((long)(x & 0x00FFFFFFu)) * HashScale24Frac;
        }
    }

    internal static int CeilingSubsteps(Fraction ratio, int maxSubsteps)
    {
        if (maxSubsteps <= 1 || ratio <= Fraction.One)
            return 1;
        if (!ratio.IsFinite() || ratio >= Fraction.Of(maxSubsteps))
            return maxSubsteps;
        int count = ratio.CeilingToInt();
        return count < 1 ? 1 : (count > maxSubsteps ? maxSubsteps : count);
    }
}
