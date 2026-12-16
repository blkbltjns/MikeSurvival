using System;
using System.Runtime.CompilerServices;

namespace MikeSurvival.Model;

/// <summary>
/// Discrete levels of the centered 3x3 power-of-3 spatial hierarchy rooted at <see cref="L0"/> (2 m).
/// At every level <c>k</c>, cell side length is <c>2 * 3^k</c> metres, cell <c>(0, 0)</c> is centered
/// at world <c>(0, 0)</c>, and every parent cell <c>p</c> is the exact union of children
/// <c>{3p - 1, 3p, 3p + 1}</c> along each axis.
/// </summary>
public enum WorldGridLevel : byte
{
    L0 = 0,
    L1 = 1,
    L2 = 2,
    L3 = 3,
    L4 = 4,
    L5 = 5,
    L6 = 6,
    L7 = 7,
    L8 = 8,
    L9 = 9,
}

/// <summary>
/// Single source of truth for the centered 3x3 power-of-3 spatial hierarchy rooted at <c>L0 = 2 m</c>.
/// Every spatial grid across topography, hydrology, ecohydrology, and chunk streaming derives its
/// cell extents and parent/child coordinate conversions from this class.
/// </summary>
public static class WorldGrid
{
    public const int LevelCount = 10;

    /// <summary>L0 (2 m) — ground-truth resolution of ecohydrology, 2 m hydrology, and Stage B.</summary>
    public static readonly Meter L0Meters = Meter.Create(2.0);
    /// <summary>L1 (6 m = 3x3 L0).</summary>
    public static readonly Meter L1Meters = Meter.Create(6.0);
    /// <summary>L2 (18 m = 3x3 L1) — Voronoi C1 resample, eco micro-tile.</summary>
    public static readonly Meter L2Meters = Meter.Create(18.0);
    /// <summary>L3 (54 m = 3x3 L2 = 27x27 L0) — Container / streamed chunk / Voronoi node spacing / Partition D8 lattice / WorldCellStore / Ecohydrology container.</summary>
    public static readonly Meter L3Meters = Meter.Create(54.0);
    /// <summary>L4 (162 m = 3x3 L3).</summary>
    public static readonly Meter L4Meters = Meter.Create(162.0);
    /// <summary>L5 (486 m = 3x3 L4 = 9x9 L3) — Voronoi blend half-width.</summary>
    public static readonly Meter L5Meters = Meter.Create(486.0);
    /// <summary>L6 (1,458 m = 3x3 L5 = 27x27 L3) — Watershed collar / Voronoi apron.</summary>
    public static readonly Meter L6Meters = Meter.Create(1458.0);
    /// <summary>L7 (4,374 m = 3x3 L6 = 81x81 L3) — Canonical watershed / Stage B sector.</summary>
    public static readonly Meter L7Meters = Meter.Create(4374.0);
    /// <summary>L8 (13,122 m = 3x3 L7 = 243x243 L3) — Stage A coverage floor.</summary>
    public static readonly Meter L8Meters = Meter.Create(13122.0);
    /// <summary>L9 (39,366 m = 3x3 L8) — 3x3 Stage A super-block.</summary>
    public static readonly Meter L9Meters = Meter.Create(39366.0);

    public static readonly AreaM2 L0AreaM2 = AreaM2.SquareMeters(4.0);
    public static readonly AreaM2 L2AreaM2 = AreaM2.SquareMeters(324.0);
    public static readonly AreaM2 L3AreaM2 = AreaM2.SquareMeters(2916.0);

    public const int Cells2mPerL3 = 27;
    public const int L3PerL5Axis = 9;
    public const int L3PerL6Axis = 27;
    public const int L3PerL7Axis = 81;
    public const int LevelsL7ToL3 = 4;
    public const int L3PerL8Axis = 243;

    private static readonly Meter[] SideByLevel =
    {
        L0Meters,
        L1Meters,
        L2Meters,
        L3Meters,
        L4Meters,
        L5Meters,
        L6Meters,
        L7Meters,
        L8Meters,
        L9Meters,
    };

    private static readonly Meter[] HalfSideByLevel =
    {
        Meter.Create(1.0),
        Meter.Create(3.0),
        Meter.Create(9.0),
        Meter.Create(27.0),
        Meter.Create(81.0),
        Meter.Create(243.0),
        Meter.Create(729.0),
        Meter.Create(2187.0),
        Meter.Create(6561.0),
        Meter.Create(19683.0),
    };

    private static readonly AreaM2[] AreaByLevel =
    {
        AreaM2.SquareMeters(4.0),
        AreaM2.SquareMeters(36.0),
        AreaM2.SquareMeters(324.0),
        AreaM2.SquareMeters(2916.0),
        AreaM2.SquareMeters(26244.0),
        AreaM2.SquareMeters(236196.0),
        AreaM2.SquareMeters(2125764.0),
        AreaM2.SquareMeters(19131876.0),
        AreaM2.SquareMeters(172186884.0),
        AreaM2.SquareMeters(1549681956.0),
    };

    private static readonly int[] Pow3TableInt =
    {
        1, 3, 9, 27, 81, 243, 729, 2187, 6561, 19683,
    };

    private static readonly long[] Pow3TableLong =
    {
        1L, 3L, 9L, 27L, 81L, 243L, 729L, 2187L, 6561L, 19683L,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter SideMeters(WorldGridLevel level)
    {
        int idx = (int)level;
        if ((uint)idx >= LevelCount)
            throw new ArgumentOutOfRangeException(nameof(level));
        return SideByLevel[idx];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter HalfSideMeters(WorldGridLevel level)
    {
        int idx = (int)level;
        if ((uint)idx >= LevelCount)
            throw new ArgumentOutOfRangeException(nameof(level));
        return HalfSideByLevel[idx];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 AreaM2Of(WorldGridLevel level)
    {
        int idx = (int)level;
        if ((uint)idx >= LevelCount)
            throw new ArgumentOutOfRangeException(nameof(level));
        return AreaByLevel[idx];
    }

    /// <summary>Euclidean integer floor division safe for negative coordinates.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long FloorDiv(long a, long b)
    {
        long q = a / b;
        long r = a % b;
        if (r != 0 && ((a ^ b) < 0))
            q--;
        return q;
    }

    /// <summary>Euclidean integer floor division for 32-bit signed coordinates.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FloorDiv(int a, int b)
    {
        int q = a / b;
        int r = a % b;
        if (r != 0 && ((a ^ b) < 0))
            q--;
        return q;
    }

    /// <summary>Maps a world coordinate (m) to its centered cell coordinate at <paramref name="level"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int WorldToCoord(WorldGridLevel level, Meter worldCoordMeters)
    {
        int idx = (int)level;
        if ((uint)idx >= LevelCount)
            throw new ArgumentOutOfRangeException(nameof(level));
        return ((worldCoordMeters + HalfSideByLevel[idx]) / SideByLevel[idx]).FloorToInt();
    }

    /// <summary>Maps a world coordinate (m) to its centered 64-bit cell coordinate at <paramref name="level"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long WorldToCoordLong(WorldGridLevel level, Meter worldCoordMeters)
    {
        int idx = (int)level;
        if ((uint)idx >= LevelCount)
            throw new ArgumentOutOfRangeException(nameof(level));
        return ((worldCoordMeters + HalfSideByLevel[idx]) / SideByLevel[idx]).FloorToLong();
    }

    /// <summary>World center coordinate (m) of cell <paramref name="coord"/> at <paramref name="level"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter CoordCenterMeters(WorldGridLevel level, int coord)
        => SideMeters(level) * Fraction.Of(coord);

    /// <summary>World center coordinate (m) of 64-bit cell <paramref name="coord"/> at <paramref name="level"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter CoordCenterMeters(WorldGridLevel level, long coord)
        => SideMeters(level) * Fraction.Of((double)coord);

    /// <summary>Inclusive minimum world coordinate (m) of cell <paramref name="coord"/> at <paramref name="level"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter CoordMinMeters(WorldGridLevel level, int coord)
    {
        int idx = (int)level;
        if ((uint)idx >= LevelCount)
            throw new ArgumentOutOfRangeException(nameof(level));
        return SideByLevel[idx] * Fraction.Of(coord) - HalfSideByLevel[idx];
    }

    /// <summary>Inclusive minimum world coordinate (m) of 64-bit cell <paramref name="coord"/> at <paramref name="level"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter CoordMinMeters(WorldGridLevel level, long coord)
    {
        int idx = (int)level;
        if ((uint)idx >= LevelCount)
            throw new ArgumentOutOfRangeException(nameof(level));
        return SideByLevel[idx] * Fraction.Of((double)coord) - HalfSideByLevel[idx];
    }

    /// <summary>Exclusive maximum world coordinate (m) of cell <paramref name="coord"/> at <paramref name="level"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter CoordMaxMeters(WorldGridLevel level, int coord)
    {
        int idx = (int)level;
        if ((uint)idx >= LevelCount)
            throw new ArgumentOutOfRangeException(nameof(level));
        return SideByLevel[idx] * Fraction.Of(coord) + HalfSideByLevel[idx];
    }

    /// <summary>Exclusive maximum world coordinate (m) of 64-bit cell <paramref name="coord"/> at <paramref name="level"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter CoordMaxMeters(WorldGridLevel level, long coord)
    {
        int idx = (int)level;
        if ((uint)idx >= LevelCount)
            throw new ArgumentOutOfRangeException(nameof(level));
        return SideByLevel[idx] * Fraction.Of((double)coord) + HalfSideByLevel[idx];
    }

    /// <summary>Maps a child coordinate one level up to its centered parent coordinate.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ParentCoord(int childCoord)
        => FloorDiv(childCoord + 1, 3);

    /// <summary>Maps a 64-bit child coordinate one level up to its centered parent coordinate.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ParentCoord(long childCoord)
        => FloorDiv(childCoord + 1L, 3L);

    /// <summary>Maps a child coordinate <paramref name="levelsUp"/> levels up to its centered ancestor coordinate.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ParentCoord(int childCoord, int levelsUp)
    {
        int pow3 = Pow3Int(levelsUp);
        int half = (pow3 - 1) / 2;
        return FloorDiv(childCoord + half, pow3);
    }

    /// <summary>Maps a 64-bit child coordinate <paramref name="levelsUp"/> levels up to its centered ancestor coordinate.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ParentCoord(long childCoord, int levelsUp)
    {
        long pow3 = Pow3Long(levelsUp);
        long half = (pow3 - 1L) / 2L;
        return FloorDiv(childCoord + half, pow3);
    }

    /// <summary>First (lowest) immediate child coordinate inside <paramref name="parentCoord"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FirstChildCoord(int parentCoord)
        => parentCoord * 3 - 1;

    /// <summary>First (lowest) immediate 64-bit child coordinate inside <paramref name="parentCoord"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long FirstChildCoord(long parentCoord)
        => parentCoord * 3L - 1L;

    /// <summary>First (lowest) descendant coordinate <paramref name="levelsDown"/> levels below <paramref name="ancestorCoord"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FirstDescendantCoord(int ancestorCoord, int levelsDown)
    {
        int pow3 = Pow3Int(levelsDown);
        return ancestorCoord * pow3 - (pow3 - 1) / 2;
    }

    /// <summary>First (lowest) 64-bit descendant coordinate <paramref name="levelsDown"/> levels below <paramref name="ancestorCoord"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long FirstDescendantCoord(long ancestorCoord, int levelsDown)
    {
        long pow3 = Pow3Long(levelsDown);
        return ancestorCoord * pow3 - (pow3 - 1L) / 2L;
    }

    /// <summary>Zero-based local index in <c>[0 .. 3^levelsUp - 1]</c> of <paramref name="childCoord"/> within its ancestor.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int LocalChildIndex(int childCoord, int levelsUp)
        => childCoord - FirstDescendantCoord(ParentCoord(childCoord, levelsUp), levelsUp);

    /// <summary>Zero-based local index in <c>[0 .. 3^levelsUp - 1]</c> of 64-bit <paramref name="childCoord"/> within its ancestor.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int LocalChildIndex(long childCoord, int levelsUp)
        => (int)(childCoord - FirstDescendantCoord(ParentCoord(childCoord, levelsUp), levelsUp));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Pow3Int(int levels)
    {
        if ((uint)levels >= (uint)Pow3TableInt.Length)
            throw new ArgumentOutOfRangeException(nameof(levels), "Levels must be in [0..9].");
        return Pow3TableInt[levels];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long Pow3Long(int levels)
    {
        if ((uint)levels >= (uint)Pow3TableLong.Length)
            throw new ArgumentOutOfRangeException(nameof(levels), "Levels must be in [0..9].");
        return Pow3TableLong[levels];
    }
}
