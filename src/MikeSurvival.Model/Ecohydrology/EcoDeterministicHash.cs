using System;
using System.Runtime.CompilerServices;

namespace MikeSurvival.Model;

/// <summary>
/// Pure deterministic 64-bit SplitMix hashing keyed strictly by <c>worldSeed</c> and canonical
/// global coordinates (zero wall-clock state, strictly typed units).
/// </summary>
public static class EcoDeterministicHash
{
    private static readonly Fraction Inv24 = Fraction.One / Fraction.Of(1 << 24);
    private static readonly Fraction Inv16 = Fraction.One / Fraction.Of(65536);
    private static readonly Fraction Scale26 = Fraction.Of(1 << 26);
    private static readonly Fraction Inv53 = Fraction.One / (Fraction.Of(1 << 27) * Scale26);
    private static readonly Fraction Scale255 = Fraction.Of(255.0);
    private static readonly Fraction Half = Fraction.Of(0.5);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Mix64(ulong z) => ModelMath.SplitMix64(z);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong FastMix(ulong z)
    {
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        return z ^ (z >> 27);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Hash5(ulong seed, long a, long b, long c, long d)
    {
        ulong h = seed ^ 0x9E3779B97F4A7C15UL;
        h = Mix64(h ^ (ulong)a);
        h = Mix64(h ^ (ulong)b);
        h = Mix64(h ^ (ulong)c);
        h = Mix64(h ^ (ulong)d);
        return h;
    }

    /// <summary>Exact 53-bit uniform fraction in [0, 1) composed purely through <see cref="Fraction"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction ToUnitFraction(ulong h)
    {
        int top27 = (int)((h >> 37) & 0x7FFFFFFUL);
        int bot26 = (int)((h >> 11) & 0x3FFFFFFUL);
        return (Fraction.Of(top27) * Scale26 + Fraction.Of(bot26)) * Inv53;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction Low24ToFraction(ulong h) => Fraction.Of((int)(h & 0xFFFFFFUL)) * Inv24;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction Slice16ToFraction(ulong h, int rightShift) => Fraction.Of((int)((h >> rightShift) & 0xFFFFUL)) * Inv16;

    /// <summary>Rounds a unit fraction in [0, 1] to a quantized byte in [0, 255].</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static byte FractionToByte(Fraction value) =>
        (byte)Math.Clamp((value * Scale255 + Half).FloorToInt(), 0, 255);
}
