using System;
using System.Runtime.CompilerServices;

namespace MikeSurvival.Godot;

/// <summary>
/// Pure, Godot-independent spatial hashing and inhomogeneous 2D Poisson point-process
/// placement math shared by far-ring tree impostors, cell features, and model tests.
/// </summary>
public static class FarRingSpatialDistribution
{
    public const int MaxSlotsPerCell = 4;
    public const int AreaScaledMaxSlotsPerCell = 12; // [D] supports area-scaled Poisson counts on outer impostor bands
    public const float MaxCellLambda = 1.35f;
    public const float CanopyClosureDecayPerLai = 0.58f;
    public const float CanopyClosureLambdaScale = 1.12f;

    private const float InvTwoPow24 = 1.0f / 16777216.0f;

    /// <summary>
    /// Deterministic string hash (FNV-1a followed by the Murmur3 fmix32 finalizer)
    /// to eliminate sequential row/decade autocorrelation across procedural feature IDs.
    /// </summary>
    public static uint StableHash(string id)
    {
        uint h = 2166136261u;
        for (int i = 0; i < id.Length; i++)
            h = (h ^ id[i]) * 16777619u;
        h ^= h >> 16;
        h *= 0x85EBCA6Bu;
        h ^= h >> 13;
        h *= 0xC2B2AE35u;
        h ^= h >> 16;
        return h;
    }

    /// <summary>SplitMix64 bit-avalanche mixer.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Mix64(ulong x)
    {
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
        return x ^ (x >> 31);
    }

    /// <summary>
    /// Deterministic 64-bit hash keyed by ring salt, integer cell index, slot index, and random stream.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong HashFarImpostor(ulong ringSalt, int ix, int iz, uint slot, uint stream)
    {
        ulong z = ringSalt + (ulong)(uint)ix * 0x9E3779B97F4A7C15UL;
        z = Mix64(z ^ ((ulong)(uint)iz * 0xD6E8FEB86659FD93UL));
        return Mix64(z + (((ulong)slot << 32) | stream) * 0x9E3779B97F4A7C15UL);
    }

    /// <summary>Maps the low 24 bits of a 64-bit hash uniformly into [0, 1).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float ToUnitFloat24(ulong hash)
        => (hash & 0xFFFFFFUL) * InvTwoPow24;

    /// <summary>Computes the Poisson intensity upper bound for a far-ring grid cell from total tree LAI.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float ComputeCellLambda(float totalTreeLai)
    {
        if (totalTreeLai <= 0.0f)
            return 0.0f;
        float canopyClosure = 1.0f - MathF.Exp(-CanopyClosureDecayPerLai * totalTreeLai);
        return Math.Clamp(canopyClosure * CanopyClosureLambdaScale, 0.0f, MaxCellLambda);
    }

    /// <summary>
    /// Computes the area-scaled Poisson intensity upper bound for a far-ring grid cell of the given spacing.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float ComputeCellLambdaForSpacing(
        float totalTreeLai,
        float spacingMeters,
        float refSpacingMeters = 6.2f,
        float maxLambda = MaxCellLambda)
    {
        if (totalTreeLai <= 0.0f || spacingMeters <= 0.0f || refSpacingMeters <= 0.0f || maxLambda <= 0.0f)
            return 0.0f;
        float ratio = spacingMeters / refSpacingMeters;
        float canopyClosure = 1.0f - MathF.Exp(-CanopyClosureDecayPerLai * totalTreeLai);
        return Math.Clamp(canopyClosure * CanopyClosureLambdaScale * ratio * ratio, 0.0f, maxLambda);
    }

    /// <summary>
    /// Draws a truncated Poisson slot count in [0, maxSlots] for far-ring cell (ix, iz).
    /// </summary>
    public static int SamplePoissonSlotCount(
        ulong ringSalt,
        int ix,
        int iz,
        float cellLambda,
        int maxSlots = MaxSlotsPerCell,
        float maxLambda = MaxCellLambda)
    {
        if (cellLambda <= 0.0f || maxSlots <= 0 || maxLambda <= 0.0f)
            return 0;

        float clampedLambda = Math.Clamp(cellLambda, 0.0f, maxLambda);
        float uCount = ToUnitFloat24(HashFarImpostor(ringSalt, ix, iz, 0u, 0u));
        float p = MathF.Exp(-clampedLambda);
        float cdf = p;
        int kCount = 0;
        while (kCount < maxSlots && uCount >= cdf)
        {
            kCount++;
            p *= clampedLambda / kCount;
            cdf += p;
        }
        return kCount;
    }

    /// <summary>
    /// Draws an independent uniform [0, 1) x [0, 1) position inside far-ring cell (ix, iz) for the given slot.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static (float Ux, float Uz) SampleCellSlotOffset(ulong ringSalt, int ix, int iz, uint slot)
    {
        ulong hPos = HashFarImpostor(ringSalt, ix, iz, slot, 1u);
        return ((hPos & 0xFFFFFFUL) * InvTwoPow24, ((hPos >> 24) & 0xFFFFFFUL) * InvTwoPow24);
    }

    /// <summary>Draws a uniform [0, 1) thinning or attribute roll for a far-ring slot and stream index.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float SampleThinningRoll(ulong ringSalt, int ix, int iz, uint slot, uint stream = 2u)
        => ToUnitFloat24(HashFarImpostor(ringSalt, ix, iz, slot, stream));
}
