using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

/// <summary>Classification of surface water bodies solved from terrain geology.</summary>
public enum WaterKind
{
    None,
    Rill,
    Creek,
    River,
    Tarn,
    Lake,
}

/// <summary>Hydrologic state at a single world coordinate, carrying typed quantities only.</summary>
public readonly struct WaterSample
{
    public WaterKind Kind { get; }
    public Meter WaterSurfaceMeters { get; }
    public Meter WaterDepthMeters { get; }
    public Meter ChannelWidthMeters { get; }
    public Meter BedCarveMeters { get; }
    public SpeedMps CurrentSpeedMps { get; }
    public DischargeM3PerSec DischargeM3PerSec { get; }
    public Fraction FlowDirX { get; }
    public Fraction FlowDirZ { get; }
    public Fraction WetnessFrac { get; }
    public ChannelSlope SlopeFrac { get; }
    public FroudeNumber FroudeNumber { get; }

    public bool IsSubmerged => Kind != WaterKind.None && WaterDepthMeters > Meter.Zero;

    public WaterSample(
        WaterKind Kind,
        Meter WaterSurfaceMeters,
        Meter WaterDepthMeters,
        Meter ChannelWidthMeters,
        Meter BedCarveMeters,
        SpeedMps CurrentSpeedMps,
        DischargeM3PerSec DischargeM3PerSec,
        Fraction FlowDirX,
        Fraction FlowDirZ,
        Fraction WetnessFrac,
        ChannelSlope SlopeFrac,
        FroudeNumber FroudeNumber)
    {
        this.Kind = Kind;
        this.WaterSurfaceMeters = WaterSurfaceMeters;
        this.WaterDepthMeters = WaterDepthMeters;
        this.ChannelWidthMeters = ChannelWidthMeters;
        this.BedCarveMeters = BedCarveMeters;
        this.CurrentSpeedMps = CurrentSpeedMps;
        this.DischargeM3PerSec = DischargeM3PerSec;
        this.FlowDirX = FlowDirX;
        this.FlowDirZ = FlowDirZ;
        this.WetnessFrac = WetnessFrac;
        this.SlopeFrac = SlopeFrac;
        this.FroudeNumber = FroudeNumber;
    }

    public static WaterSample Dry(Meter terrainElevationMeters)
        => new WaterSample(
            WaterKind.None,
            terrainElevationMeters,
            Meter.Zero,
            Meter.Zero,
            Meter.Zero,
            SpeedMps.Zero,
            DischargeM3PerSec.Zero,
            Fraction.Zero,
            Fraction.Zero,
            Fraction.Zero,
            ChannelSlope.Zero,
            FroudeNumber.Zero);
}

/// <summary>Sub-segment of a solved stream reach exported for spline ribbon meshing and telemetry.</summary>
public readonly struct StreamReachSegment
{
    public WaterKind Kind { get; }
    public Meter StartXMeters { get; }
    public Meter StartZMeters { get; }
    public Meter StartWaterSurfaceMeters { get; }
    public Meter StartWidthMeters { get; }
    public Meter StartMeanDepthMeters { get; }
    public Meter EndXMeters { get; }
    public Meter EndZMeters { get; }
    public Meter EndWaterSurfaceMeters { get; }
    public Meter EndWidthMeters { get; }
    public Meter EndMeanDepthMeters { get; }
    public Meter StartChainDistMeters { get; }
    public Meter EndChainDistMeters { get; }
    public SpeedMps CurrentSpeedMps { get; }
    public DischargeM3PerSec DischargeM3PerSec { get; }
    public ChannelSlope SlopeFrac { get; }
    public FroudeNumber FroudeNumber { get; }

    public StreamReachSegment(
        WaterKind kind,
        Meter startXMeters,
        Meter startZMeters,
        Meter startWaterSurfaceMeters,
        Meter startWidthMeters,
        Meter startMeanDepthMeters,
        Meter endXMeters,
        Meter endZMeters,
        Meter endWaterSurfaceMeters,
        Meter endWidthMeters,
        Meter endMeanDepthMeters,
        Meter startChainDistMeters,
        Meter endChainDistMeters,
        SpeedMps currentSpeedMps,
        DischargeM3PerSec dischargeM3PerSec,
        ChannelSlope slopeFrac,
        FroudeNumber froudeNumber)
    {
        Kind = kind;
        StartXMeters = startXMeters;
        StartZMeters = startZMeters;
        StartWaterSurfaceMeters = startWaterSurfaceMeters;
        StartWidthMeters = startWidthMeters;
        StartMeanDepthMeters = startMeanDepthMeters;
        EndXMeters = endXMeters;
        EndZMeters = endZMeters;
        EndWaterSurfaceMeters = endWaterSurfaceMeters;
        EndWidthMeters = endWidthMeters;
        EndMeanDepthMeters = endMeanDepthMeters;
        StartChainDistMeters = startChainDistMeters;
        EndChainDistMeters = endChainDistMeters;
        CurrentSpeedMps = currentSpeedMps;
        DischargeM3PerSec = dischargeM3PerSec;
        SlopeFrac = slopeFrac;
        FroudeNumber = froudeNumber;
    }
}

/// <summary>Exact point-to-segment nearest flowing stream query result.</summary>
public readonly struct NearestStreamSample
{
    public bool Found { get; }
    public WaterKind Kind { get; }
    public Meter DistanceMeters { get; }
    public DischargeM3PerSec DischargeM3PerSec { get; }
    public SpeedMps CurrentSpeedMps { get; }
    public FroudeNumber FroudeNumber { get; }
    public Meter ChannelWidthMeters { get; }

    public static NearestStreamSample None => new NearestStreamSample(
        false,
        WaterKind.None,
        Meter.Zero,
        DischargeM3PerSec.Zero,
        SpeedMps.Zero,
        FroudeNumber.Zero,
        Meter.Zero);

    public NearestStreamSample(
        bool found,
        WaterKind kind,
        Meter distanceMeters,
        DischargeM3PerSec dischargeM3PerSec,
        SpeedMps currentSpeedMps,
        FroudeNumber froudeNumber,
        Meter channelWidthMeters)
    {
        Found = found;
        Kind = kind;
        DistanceMeters = distanceMeters;
        DischargeM3PerSec = dischargeM3PerSec;
        CurrentSpeedMps = currentSpeedMps;
        FroudeNumber = froudeNumber;
        ChannelWidthMeters = channelWidthMeters;
    }
}

/// <summary>
/// Geology-first lazy macro-tile hydrology solver over an unbounded <see cref="TerrainField"/>.
/// Solves 3,072 m × 3,072 m core tiles on a 24 m world-aligned lattice with a 768 m (32-cell) overlap
/// apron on every side. Closed basins are solved locally from strict topographic minima within a
/// bounded radius strictly smaller than half the apron width so lakes, tarns, and spill outlets are
/// bit-for-bit identical across macro-tile boundaries; every rim is iteratively verified at 4–6 m
/// spacing so no perched water sheet can overhang lower dry ground. Non-lake pits breach deterministically
/// downhill without cycles, accumulating watershed snowmelt into continuous terrain-hugging spline
/// reaches with coupled parabolic open-channel hydraulics and recessed bed carving.
/// </summary>
public sealed class HydrologyField
{
    private const int CellSizeInt = 24;
    private const int CoreCells = 128;                       // 128 * 24 m = 3,072 m core tile
    private const int ApronCells = 32;                       // 32 * 24 m = 768 m overlap apron per side
    private const int GridSide = CoreCells + ApronCells * 2; // 192 × 192 = 36,864 cells
    private const int BucketSizeInt = 64;
    private const int BucketCount = CoreCells * CellSizeInt / BucketSizeInt; // 48 × 48

    // Bounded local basin & breach radii strictly inside ApronCells (11 + 13 + 2 = 26 < 32),
    // guaranteeing identical basin classification and outlets across all macro-tile borders.
    private const int MaxBasinRadiusCells = 11;              // 264 m radius (up to 528 m diameter)
    private const int MaxSearchRadiusCells = 13;             // 312 m ascending spill/breach search
    private const int SeedBorderMarginCells = 17;            // Covers core + 4-cell halo with full 13-cell search room
    private const int MinQualifyingLakeCells = 2;

    // Shared typed Fraction constants (zero runtime validation overhead, zero bare doubles in model math).
    private static readonly Fraction FCellSize = Fraction.Of(24.0);
    private static readonly Fraction FTileSpan = Fraction.Of(CoreCells * 24.0);       // 3,072 m
    private static readonly Fraction FHalfTileSpan = Fraction.Of(CoreCells * 12.0);   // 1,536 m
    private static readonly Fraction FApronSpan = Fraction.Of(ApronCells * 24.0);     // 768 m
    private static readonly Fraction FBucketSize = Fraction.Of(64.0);

    // Colorado spring-snowmelt specific runoff yield: 521 L/s per km^2 baseline (0.00030 m^3/s per 576 m^2 cell),
    // scaling up to 2.45x (~1,276 L/s per km^2) in high alpine snow basins above 85–215 m.
    private static readonly Fraction FBaseCellRunoff = Fraction.Of(0.00030);
    private static readonly Fraction FMinRillQ = Fraction.Of(0.022);
    private static readonly Fraction FMinCreekQ = Fraction.Of(0.10);
    private static readonly Fraction FMinRiverQ = Fraction.Of(0.65);

    private static readonly Fraction FMinQualifyingLakeDepth = Fraction.Of(0.58);
    private static readonly Fraction FMinSingleCellKettleDepth = Fraction.Of(1.20);
    private static readonly Fraction FMaxClosedLakeDepth = Fraction.Of(12.0);
    private static readonly Fraction FMaxTerminalValleyLakeDepth = Fraction.Of(4.2);
    private static readonly Fraction FRimSafetyMargin = Fraction.Of(0.18);
    private static readonly Fraction FSeamBlendHalfWidth = Fraction.Of(12.0);
    private static readonly Fraction FCollectTileSearchPad = Fraction.Of(16.0);
    private static readonly Fraction FMaxSubSegmentLength = Fraction.Of(8.0);
    private static readonly Fraction FMaxChordSag = Fraction.Of(0.22);

    private static readonly Fraction F0_0015 = Fraction.Of(0.0015);
    private static readonly Fraction F0_005 = Fraction.Of(0.005);
    private static readonly Fraction F0_01 = Fraction.Of(0.01);
    private static readonly Fraction F0_010 = Fraction.Of(0.010);
    private static readonly Fraction F0_02 = Fraction.Of(0.02);
    private static readonly Fraction F0_04 = Fraction.Of(0.04);
    private static readonly Fraction F0_05 = Fraction.Of(0.05);
    private static readonly Fraction F0_06 = Fraction.Of(0.06);
    private static readonly Fraction F0_10 = Fraction.Of(0.10);
    private static readonly Fraction F0_14 = Fraction.Of(0.14);
    private static readonly Fraction F0_15 = Fraction.Of(0.15);
    private static readonly Fraction F0_16 = Fraction.Of(0.16);
    private static readonly Fraction F0_18 = Fraction.Of(0.18);
    private static readonly Fraction F0_22 = Fraction.Of(0.22);
    private static readonly Fraction F0_25 = Fraction.Of(0.25);
    private static readonly Fraction F0_35 = Fraction.Of(0.35);
    private static readonly Fraction F0_36 = Fraction.Of(0.36);
    private static readonly Fraction F0_38 = Fraction.Of(0.38);
    private static readonly Fraction F0_40 = Fraction.Of(0.40);
    private static readonly Fraction F0_42 = Fraction.Of(0.42);
    private static readonly Fraction F0_44 = Fraction.Of(0.44);
    private static readonly Fraction F0_45 = Fraction.Of(0.45);
    private static readonly Fraction F0_48 = Fraction.Of(0.48);
    private static readonly Fraction F0_5 = Fraction.Of(0.5);
    private static readonly Fraction F0_55 = Fraction.Of(0.55);
    private static readonly Fraction F0_65 = Fraction.Of(0.65);
    private static readonly Fraction F0_75 = Fraction.Of(0.75);
    private static readonly Fraction F0_85 = Fraction.Of(0.85);
    private static readonly Fraction F0_90 = Fraction.Of(0.90);
    private static readonly Fraction F1_05 = Fraction.Of(1.05);
    private static readonly Fraction F1_15 = Fraction.Of(1.15);
    private static readonly Fraction F1_45 = Fraction.Of(1.45);
    private static readonly Fraction F1_5 = Fraction.Of(1.5);
    private static readonly Fraction F1_65 = Fraction.Of(1.65);
    private static readonly Fraction F1_85 = Fraction.Of(1.85);
    private static readonly Fraction F2 = Fraction.Of(2.0);
    private static readonly Fraction F2_25 = Fraction.Of(2.25);
    private static readonly Fraction F2_35 = Fraction.Of(2.35);
    private static readonly Fraction F2_4 = Fraction.Of(2.4);
    private static readonly Fraction F3 = Fraction.Of(3.0);
    private static readonly Fraction F3_5 = Fraction.Of(3.5);
    private static readonly Fraction F4_5 = Fraction.Of(4.5);
    private static readonly Fraction F5_5 = Fraction.Of(5.5);
    private static readonly Fraction F6_2 = Fraction.Of(6.2);
    private static readonly Fraction F7_4 = Fraction.Of(7.4);
    private static readonly Fraction F8 = Fraction.Of(8.0);
    private static readonly Fraction F9 = Fraction.Of(9.0);
    private static readonly Fraction F16 = Fraction.Of(16.0);
    private static readonly Fraction F20 = Fraction.Of(20.0);
    private static readonly Fraction F24 = Fraction.Of(24.0);
    private static readonly Fraction F45 = Fraction.Of(45.0);
    private static readonly Fraction F85 = Fraction.Of(85.0);
    private static readonly Fraction F215 = Fraction.Of(215.0);
    private static readonly Fraction FOneSixth = Fraction.Of(1.0 / 6.0);
    private static readonly Fraction FFiveSixths = Fraction.Of(5.0 / 6.0);
    private static readonly Fraction F1e_4 = Fraction.Of(1e-4);
    private static readonly Fraction F1e_6 = Fraction.Of(1e-6);
    private static readonly Fraction F1e_9 = Fraction.Of(1e-9);
    private static readonly Fraction F1e6 = Fraction.Of(1_000_000.0);
    private static readonly Fraction FMaxElev = Fraction.Of(1e9);
    private static readonly Fraction FNegInf = Fraction.Of(-1e12);
    private const double HashScaleDouble = 1.0 / (1UL << 53);

    private static readonly Fraction FHydWidthCoeff = Fraction.Of(2.75);
    private static readonly Fraction FHydDepthCoeff = Fraction.Of(0.24);
    private static readonly Fraction FHydSEffLo = Fraction.Of(0.002);
    private static readonly Fraction FHydSEffHi = Fraction.Of(0.048);
    private static readonly Fraction FHydCascadeCoeff = Fraction.Of(0.19);
    private static readonly Fraction FHydRhMin = Fraction.Of(0.006);
    private static readonly Fraction FHydNMin = Fraction.Of(0.032);
    private static readonly Fraction FHydNJarrettMax = Fraction.Of(0.088);
    private static readonly Fraction FHydNJarrettCoeff = Fraction.Of(0.32);
    private static readonly Fraction FHydRhExp = Fraction.Of(-0.16);
    private static readonly Fraction FHydTwoThirds = Fraction.Of(2.0 / 3.0);
    private static readonly Fraction FHydFour = Fraction.Of(4.0);
    private static readonly ChannelSlope HydMinSlope = ChannelSlope.Ratio(0.0005);
    private static readonly ChannelSlope HydMaxSlope = ChannelSlope.Ratio(0.65);
    private static readonly DischargeM3PerSec HydMinQ = DischargeM3PerSec.M3PerSec(0.005);
    private static readonly Fraction F0_30 = Fraction.Of(0.30);
    private static readonly Fraction F0_60 = Fraction.Of(0.60);
    private static readonly Fraction F1_10 = Fraction.Of(1.10);
    private static readonly Fraction F1_35 = Fraction.Of(1.35);
    private static readonly Fraction F4_84 = Fraction.Of(4.84);
    private static readonly Fraction F6 = Fraction.Of(6.0);
    private static readonly Fraction FNeg0_25 = Fraction.Of(-0.25);

    // 8-connected neighbor distances in integer-scaled weights (10000 for cardinal, 14142 for diagonal)
    // for fast exact D8 steepest-descent comparison on micrometer elevations.
    private static readonly long[] Dist8Scale =
    {
        14142136L, 10000000L, 14142136L,
        10000000L,
        14142136L, 10000000L, 14142136L,
        10000000L,
    };

    private static readonly Fraction[] TroughOffsets = { Fraction.Zero, Fraction.Of(-2.2), Fraction.Of(2.2) };
    private static readonly Fraction[] WideTroughOffsets = { Fraction.Of(-4.2), Fraction.Of(4.2) };

    // 8-connected neighbor offsets in clockwise order around a cell (consecutive pairs share an outer quad edge).
    private static readonly int[] Dx8 = { -1, 0, 1, 1, 1, 0, -1, -1 };
    private static readonly int[] Dz8 = { -1, -1, -1, 0, 1, 1, 1, 0 };
    private static readonly Fraction[] Dist8 =
    {
        Fraction.Of(1.4142135623730951 * 24.0), FCellSize, Fraction.Of(1.4142135623730951 * 24.0),
        FCellSize,
        Fraction.Of(1.4142135623730951 * 24.0), FCellSize, Fraction.Of(1.4142135623730951 * 24.0),
        FCellSize,
    };

    private static readonly SpeedMps LakeDriftSpeed = SpeedMps.Mps(F0_04);
    private static readonly DischargeM3PerSec LakeMinDischarge = DischargeM3PerSec.M3PerSec(F0_02);
    private static readonly Meter LakeNominalWidth = Meter.Meters(F24);

    private readonly TerrainField _terrain;
    private readonly int _seed;
    private readonly ConcurrentDictionary<(int Tx, int Tz), Lazy<HydrologyTile>> _tiles
        = new ConcurrentDictionary<(int Tx, int Tz), Lazy<HydrologyTile>>();

    internal HydrologyField(TerrainField terrain)
    {
        _terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        _seed = terrain.Seed;
    }

    private Fraction SampleRawElevation(Fraction x, Fraction z)
        => _terrain.SampleRawHeightFraction(x, z);

    /// <summary>Number of solved 3 km × 3 km macro-tiles currently cached.</summary>
    public int CachedTileCount => _tiles.Count;

    /// <summary>Evaluates complete hydrology (lakes, tarns, rills, creeks, rivers, bed carve, and shoreline wetness) at (X, Z).</summary>
    public WaterSample SampleAt(Meter XMeters, Meter ZMeters)
    {
        Fraction x = XMeters.Meters();
        Fraction z = ZMeters.Meters();
        Fraction rawElev = SampleRawElevation(x, z);
        return SampleInternal(x, z, rawElev);
    }

    internal WaterSample SampleAtRaw(Meter XMeters, Meter ZMeters, Meter RawElevationMeters)
        => SampleInternal(XMeters.Meters(), ZMeters.Meters(), RawElevationMeters.Meters());

    internal Meter SampleBedCarveMeters(Meter XMeters, Meter ZMeters, Meter RawElevationMeters)
        => Meter.Meters(SampleCarveOnly(XMeters.Meters(), ZMeters.Meters(), RawElevationMeters.Meters()));

    /// <summary>
    /// Collects every unique stream sub-segment overlapping [minXMeters, maxXMeters] × [minZMeters, maxZMeters],
    /// enforcing single-tile ownership by segment midpoint, canonical undirected deduplication, and smooth
    /// seam endpoint blending within ±12 m of macro-tile borders.
    /// </summary>
    public void CollectStreamSegmentsInBounds(
        Meter minXMeters,
        Meter minZMeters,
        Meter maxXMeters,
        Meter maxZMeters,
        List<StreamReachSegment> destination)
    {
        if (destination == null) throw new ArgumentNullException(nameof(destination));

        Fraction minX = minXMeters.Meters();
        Fraction minZ = minZMeters.Meters();
        Fraction maxX = maxXMeters.Meters();
        Fraction maxZ = maxZMeters.Meters();
        if (maxX < minX) (minX, maxX) = (maxX, minX);
        if (maxZ < minZ) (minZ, maxZ) = (maxZ, minZ);

        // Pad tile search bounds by 16 m so segments overlapping the query box whose midpoint belongs to
        // an adjacent macro-tile are still collected from their single owning tile.
        int tx0 = ((minX - FCollectTileSearchPad + FHalfTileSpan) / FTileSpan).FloorToInt();
        int tx1 = ((maxX + FCollectTileSearchPad + FHalfTileSpan) / FTileSpan).FloorToInt();
        int tz0 = ((minZ - FCollectTileSearchPad + FHalfTileSpan) / FTileSpan).FloorToInt();
        int tz1 = ((maxZ + FCollectTileSearchPad + FHalfTileSpan) / FTileSpan).FloorToInt();

        bool spansMultipleTiles = tx0 != tx1 || tz0 != tz1;
        var seenInTile = new HashSet<int>();
        HashSet<(long, long, long, long)>? seenAcrossTiles = spansMultipleTiles
            ? new HashSet<(long, long, long, long)>()
            : null;
        List<(Fraction MidX, Fraction MidZ, Fraction DirX, Fraction DirZ, int Tx, int Tz)>? seamGuard = spansMultipleTiles
            ? new List<(Fraction, Fraction, Fraction, Fraction, int, int)>(32)
            : null;

        for (int tz = tz0; tz <= tz1; tz++)
        {
            Fraction coreMinZ = Fraction.Of(tz) * FTileSpan - FHalfTileSpan;
            Fraction coreMaxZ = coreMinZ + FTileSpan;
            int bz0 = Math.Clamp(((minZ - coreMinZ) / FBucketSize).FloorToInt(), 0, BucketCount - 1);
            int bz1 = Math.Clamp(((maxZ - coreMinZ) / FBucketSize).FloorToInt(), 0, BucketCount - 1);

            for (int tx = tx0; tx <= tx1; tx++)
            {
                HydrologyTile tile = GetOrBuildTile(tx, tz);
                Fraction coreMinX = Fraction.Of(tx) * FTileSpan - FHalfTileSpan;
                Fraction coreMaxX = coreMinX + FTileSpan;
                int bx0 = Math.Clamp(((minX - coreMinX) / FBucketSize).FloorToInt(), 0, BucketCount - 1);
                int bx1 = Math.Clamp(((maxX - coreMinX) / FBucketSize).FloorToInt(), 0, BucketCount - 1);

                seenInTile.Clear();
                for (int bz = bz0; bz <= bz1; bz++)
                {
                    int row = bz * BucketCount;
                    for (int bx = bx0; bx <= bx1; bx++)
                    {
                        StreamSegment[]? segs = tile.Buckets[row + bx];
                        if (segs == null) continue;
                        for (int i = 0; i < segs.Length; i++)
                        {
                            ref readonly StreamSegment seg = ref segs[i];
                            if (!seenInTile.Add(seg.SegId))
                                continue;

                            // Single-tile ownership by segment midpoint: every midpoint belongs to exactly one tile's
                            // half-open core [coreMinX, coreMaxX) × [coreMinZ, coreMaxZ), eliminating cross-seam
                            // duplicate or opposite-direction overlapping ribbons.
                            Fraction midX = (seg.Ax + seg.Bx) * F0_5;
                            Fraction midZ = (seg.Az + seg.Bz) * F0_5;
                            if (midX < coreMinX || midX >= coreMaxX || midZ < coreMinZ || midZ >= coreMaxZ)
                                continue;

                            Fraction pad = seg.MaxHalfWidthM;
                            Fraction segMinX = seg.Ax.Min(seg.Bx);
                            Fraction segMaxX = seg.Ax.Max(seg.Bx);
                            if (segMaxX + pad < minX || segMinX - pad > maxX)
                                continue;
                            Fraction segMinZ = seg.Az.Min(seg.Bz);
                            Fraction segMaxZ = seg.Az.Max(seg.Bz);
                            if (segMaxZ + pad < minZ || segMinZ - pad > maxZ)
                                continue;

                            if (seenAcrossTiles != null)
                            {
                                // Canonical order-independent endpoint key quantized to 0.5 m.
                                long qax = (seg.Ax * F2).RoundToLong();
                                long qaz = (seg.Az * F2).RoundToLong();
                                long qbx = (seg.Bx * F2).RoundToLong();
                                long qbz = (seg.Bz * F2).RoundToLong();
                                var key = (qax < qbx || (qax == qbx && qaz <= qbz))
                                    ? (qax, qaz, qbx, qbz)
                                    : (qbx, qbz, qax, qaz);
                                if (!seenAcrossTiles.Add(key))
                                    continue;

                                // Guard against slightly shifted opposite-direction breached-pit ribbons near a macro-tile seam.
                                Fraction dxBorder = (midX - coreMinX).Min(coreMaxX - midX);
                                Fraction dzBorder = (midZ - coreMinZ).Min(coreMaxZ - midZ);
                                if (dxBorder.Min(dzBorder) < FSeamBlendHalfWidth)
                                {
                                    Fraction sdx = seg.Bx - seg.Ax;
                                    Fraction sdz = seg.Bz - seg.Az;
                                    Fraction sLen = (sdx * sdx + sdz * sdz).Sqrt();
                                    Fraction dirX = sLen > F1e_6 ? sdx / sLen : Fraction.Zero;
                                    Fraction dirZ = sLen > F1e_6 ? sdz / sLen : Fraction.Zero;
                                    bool conflictsWithNeighborTile = false;
                                    for (int g = 0; g < seamGuard!.Count; g++)
                                    {
                                        var prev = seamGuard[g];
                                        if (prev.Tx == tx && prev.Tz == tz) continue;
                                        Fraction dmx = midX - prev.MidX;
                                        Fraction dmz = midZ - prev.MidZ;
                                        if (dmx * dmx + dmz * dmz < F4_84
                                            && (dirX * prev.DirX + dirZ * prev.DirZ) < FNeg0_25)
                                        {
                                            conflictsWithNeighborTile = true;
                                            break;
                                        }
                                    }
                                    if (conflictsWithNeighborTile)
                                        continue;
                                    seamGuard.Add((midX, midZ, dirX, dirZ, tx, tz));
                                }
                            }

                            Fraction aWaterY = seg.AWaterY;
                            Fraction aWidth = seg.AWidthM;
                            Fraction aDepth = seg.AMeanDepthM;
                            Fraction bWaterY = seg.BWaterY;
                            Fraction bWidth = seg.BWidthM;
                            Fraction bDepth = seg.BMeanDepthM;

                            // Snap endpoints within ±12 m of a macro-tile border cleanly to the continuous
                            // seam-blended stream field so adjacent tile ribbons join with smooth Y and width.
                            SnapEndpointNearMacroSeam(tx, tz, seg.Ax, seg.Az, ref aWaterY, ref aWidth, ref aDepth);
                            SnapEndpointNearMacroSeam(tx, tz, seg.Bx, seg.Bz, ref bWaterY, ref bWidth, ref bDepth);
                            if (bWaterY > aWaterY)
                                bWaterY = aWaterY;

                            Fraction midQ = (seg.AQ + seg.BQ) * F0_5;
                            destination.Add(new StreamReachSegment(
                                ClassifyStreamKind(midQ),
                                Meter.Meters(seg.Ax),
                                Meter.Meters(seg.Az),
                                Meter.Meters(aWaterY),
                                Meter.Meters(aWidth),
                                Meter.Meters(aDepth),
                                Meter.Meters(seg.Bx),
                                Meter.Meters(seg.Bz),
                                Meter.Meters(bWaterY),
                                Meter.Meters(bWidth),
                                Meter.Meters(bDepth),
                                Meter.Meters(seg.StartChainDistM),
                                Meter.Meters(seg.EndChainDistM),
                                SpeedMps.Mps(seg.SpeedMps),
                                DischargeM3PerSec.M3PerSec(midQ),
                                ChannelSlope.Ratio(seg.Slope),
                                FroudeNumber.Of(seg.Froude)));
                        }
                    }
                }
            }
        }
    }

    private void SnapEndpointNearMacroSeam(
        int ownerTx, int ownerTz, Fraction px, Fraction pz,
        ref Fraction waterY, ref Fraction widthM, ref Fraction meanDepthM)
    {
        int ptx = ((px + FHalfTileSpan) / FTileSpan).FloorToInt();
        int ptz = ((pz + FHalfTileSpan) / FTileSpan).FloorToInt();
        ComputeSeamBlend(ptx, ptz, px, pz, out int ntx, out Fraction wx, out int ntz, out Fraction wz);
        if (wx <= Fraction.Zero && wz <= Fraction.Zero)
            return;

        Fraction rawP = SampleRawElevation(px, pz);
        Fraction w00 = (Fraction.One - wx) * (Fraction.One - wz);
        Fraction w10 = wx * (Fraction.One - wz);
        Fraction w01 = (Fraction.One - wx) * wz;
        Fraction w11 = wx * wz;

        Fraction sumW = Fraction.Zero;
        Fraction sumY = Fraction.Zero;
        Fraction sumWidth = Fraction.Zero;
        Fraction sumDepth = Fraction.Zero;
        bool anyLake = false;

        // Evaluate symmetric tile-blended stream state from (px, pz) across the ±24 m C1 seam band so
        // both adjacent tiles produce identical WaterY, Width, and Depth at every shared seam vertex.
        AccumulateEndpointTileStream(ptx, ptz, px, pz, rawP, w00, ref sumW, ref sumY, ref sumWidth, ref sumDepth, ref anyLake);
        if (w10 > Fraction.Zero)
            AccumulateEndpointTileStream(ntx, ptz, px, pz, rawP, w10, ref sumW, ref sumY, ref sumWidth, ref sumDepth, ref anyLake);
        if (w01 > Fraction.Zero)
            AccumulateEndpointTileStream(ptx, ntz, px, pz, rawP, w01, ref sumW, ref sumY, ref sumWidth, ref sumDepth, ref anyLake);
        if (w11 > Fraction.Zero)
            AccumulateEndpointTileStream(ntx, ntz, px, pz, rawP, w11, ref sumW, ref sumY, ref sumWidth, ref sumDepth, ref anyLake);

        if (sumW > Fraction.Zero)
        {
            waterY = sumY / sumW;
            if (!anyLake)
            {
                Fraction maxGround = rawP + F0_16;
                if (waterY > maxGround)
                    waterY = maxGround;
            }
            Fraction blendedW = sumWidth / sumW;
            Fraction blendedD = sumDepth / sumW;
            if (blendedW > Fraction.Zero) widthM = blendedW;
            if (blendedD > Fraction.Zero) meanDepthM = blendedD;
        }
    }

    private void AccumulateEndpointTileStream(
        int tx, int tz, Fraction x, Fraction z, Fraction rawElev, Fraction tileWeight,
        ref Fraction sumW, ref Fraction sumY, ref Fraction sumWidth, ref Fraction sumDepth, ref bool anyLake)
    {
        if (tileWeight <= Fraction.Zero)
            return;

        HydrologyTile tile = GetOrBuildTile(tx, tz);
        if (TryGetLakeSurfaceInQuad(tile, x, z, out Fraction lakeY, out _) && lakeY > rawElev)
        {
            anyLake = true;
            sumW = sumW + tileWeight;
            sumY = sumY + lakeY * tileWeight;
            return;
        }

        Fraction coreMinX = Fraction.Of(tx) * FTileSpan - FHalfTileSpan;
        Fraction coreMinZ = Fraction.Of(tz) * FTileSpan - FHalfTileSpan;
        int bx = Math.Clamp(((x - coreMinX) / FBucketSize).FloorToInt(), 0, BucketCount - 1);
        int bz = Math.Clamp(((z - coreMinZ) / FBucketSize).FloorToInt(), 0, BucketCount - 1);
        StreamSegment[]? segs = tile.Buckets[bz * BucketCount + bx];
        if (segs == null || segs.Length == 0)
            return;

        Fraction localWeight = Fraction.Zero;
        Fraction localY = Fraction.Zero;
        Fraction localW = Fraction.Zero;
        Fraction localD = Fraction.Zero;

        for (int i = 0; i < segs.Length; i++)
        {
            ref readonly StreamSegment seg = ref segs[i];
            Fraction dx = seg.Bx - seg.Ax;
            Fraction dz = seg.Bz - seg.Az;
            Fraction lenSq = dx * dx + dz * dz;
            Fraction t = lenSq > F1e_6
                ? (((x - seg.Ax) * dx + (z - seg.Az) * dz) / lenSq).Limit01()
                : Fraction.Zero;
            Fraction cx = seg.Ax + dx * t;
            Fraction cz = seg.Az + dz * t;
            Fraction dSq = (x - cx) * (x - cx) + (z - cz) * (z - cz);
            Fraction reach = seg.MaxHalfWidthM + F0_60;
            if (dSq > reach * reach)
                continue;

            Fraction w = Fraction.One / (dSq + F0_01);
            Fraction wy = seg.AWaterY + (seg.BWaterY - seg.AWaterY) * t;
            Fraction maxY = rawElev + F0_16;
            if (wy > maxY) wy = maxY;
            Fraction width = seg.AWidthM + (seg.BWidthM - seg.AWidthM) * t;
            Fraction depth = seg.AMeanDepthM + (seg.BMeanDepthM - seg.AMeanDepthM) * t;

            localWeight = localWeight + w;
            localY = localY + wy * w;
            localW = localW + width * w;
            localD = localD + depth * w;
        }

        if (localWeight > Fraction.Zero)
        {
            sumW = sumW + tileWeight;
            sumY = sumY + (localY / localWeight) * tileWeight;
            sumWidth = sumWidth + (localW / localWeight) * tileWeight;
            sumDepth = sumDepth + (localD / localWeight) * tileWeight;
        }
    }

    /// <summary>
    /// Computes exact point-to-segment distance across nearby 64 m spatial buckets within
    /// <paramref name="maxSearchRadiusMeters"/>, returning <see cref="NearestStreamSample.None"/> if none.
    /// </summary>
    public NearestStreamSample FindNearestStream(
        Meter xMeters,
        Meter zMeters,
        Meter maxSearchRadiusMeters)
    {
        Fraction x = xMeters.Meters();
        Fraction z = zMeters.Meters();
        Fraction maxR = maxSearchRadiusMeters.Meters();
        if (maxR < Fraction.Zero)
            return NearestStreamSample.None;

        Fraction searchPad = maxR + F8;
        Fraction minX = x - searchPad;
        Fraction maxX = x + searchPad;
        Fraction minZ = z - searchPad;
        Fraction maxZ = z + searchPad;

        int tx0 = ((minX + FHalfTileSpan) / FTileSpan).FloorToInt();
        int tx1 = ((maxX + FHalfTileSpan) / FTileSpan).FloorToInt();
        int tz0 = ((minZ + FHalfTileSpan) / FTileSpan).FloorToInt();
        int tz1 = ((maxZ + FHalfTileSpan) / FTileSpan).FloorToInt();

        Fraction bestDistSq = maxR * maxR;
        bool found = false;
        Fraction bestQ = Fraction.Zero;
        Fraction bestSpeed = Fraction.Zero;
        Fraction bestFroude = Fraction.Zero;
        Fraction bestWidth = Fraction.Zero;

        for (int tz = tz0; tz <= tz1; tz++)
        {
            Fraction coreMinZ = Fraction.Of(tz) * FTileSpan - FHalfTileSpan;
            int bz0 = Math.Clamp(((minZ - coreMinZ) / FBucketSize).FloorToInt(), 0, BucketCount - 1);
            int bz1 = Math.Clamp(((maxZ - coreMinZ) / FBucketSize).FloorToInt(), 0, BucketCount - 1);

            for (int tx = tx0; tx <= tx1; tx++)
            {
                HydrologyTile tile = GetOrBuildTile(tx, tz);
                Fraction coreMinX = Fraction.Of(tx) * FTileSpan - FHalfTileSpan;
                int bx0 = Math.Clamp(((minX - coreMinX) / FBucketSize).FloorToInt(), 0, BucketCount - 1);
                int bx1 = Math.Clamp(((maxX - coreMinX) / FBucketSize).FloorToInt(), 0, BucketCount - 1);

                for (int bz = bz0; bz <= bz1; bz++)
                {
                    int row = bz * BucketCount;
                    for (int bx = bx0; bx <= bx1; bx++)
                    {
                        StreamSegment[]? segs = tile.Buckets[row + bx];
                        if (segs == null) continue;
                        for (int i = 0; i < segs.Length; i++)
                        {
                            ref readonly StreamSegment seg = ref segs[i];
                            Fraction dx = seg.Bx - seg.Ax;
                            Fraction dz = seg.Bz - seg.Az;
                            Fraction lenSq = dx * dx + dz * dz;
                            Fraction t = lenSq > F1e_6
                                ? (((x - seg.Ax) * dx + (z - seg.Az) * dz) / lenSq).Limit01()
                                : Fraction.Zero;
                            Fraction cx = seg.Ax + dx * t;
                            Fraction cz = seg.Az + dz * t;
                            Fraction dSq = (x - cx) * (x - cx) + (z - cz) * (z - cz);
                            if (dSq <= bestDistSq)
                            {
                                bestDistSq = dSq;
                                found = true;
                                bestQ = seg.AQ + (seg.BQ - seg.AQ) * t;
                                bestSpeed = seg.SpeedMps;
                                bestFroude = seg.Froude;
                                bestWidth = seg.AWidthM + (seg.BWidthM - seg.AWidthM) * t;
                            }
                        }
                    }
                }
            }
        }

        if (!found)
            return NearestStreamSample.None;

        return new NearestStreamSample(
            true,
            ClassifyStreamKind(bestQ),
            Meter.Meters(bestDistSq.Sqrt()),
            DischargeM3PerSec.M3PerSec(bestQ),
            SpeedMps.Mps(bestSpeed),
            FroudeNumber.Of(bestFroude),
            Meter.Meters(bestWidth));
    }

    internal IReadOnlyList<(Meter XMeters, Meter ZMeters)> SampleSegmentCenterlinesInTile(int tileX, int tileZ)
    {
        HydrologyTile tile = GetOrBuildTile(tileX, tileZ);
        Fraction coreMinX = Fraction.Of(tileX) * FTileSpan - FHalfTileSpan + F16;
        Fraction coreMaxX = Fraction.Of(tileX) * FTileSpan + FHalfTileSpan - F16;
        Fraction coreMinZ = Fraction.Of(tileZ) * FTileSpan - FHalfTileSpan + F16;
        Fraction coreMaxZ = Fraction.Of(tileZ) * FTileSpan + FHalfTileSpan - F16;

        var seen = new HashSet<int>();
        var points = new List<(Meter, Meter)>();
        for (int i = 0; i < tile.Buckets.Length; i++)
        {
            StreamSegment[]? segs = tile.Buckets[i];
            if (segs == null) continue;
            for (int j = 0; j < segs.Length; j++)
            {
                ref readonly StreamSegment seg = ref segs[j];
                if (!seen.Add(seg.SegId))
                    continue;
                Fraction mx = (seg.Ax + seg.Bx) * F0_5;
                Fraction mz = (seg.Az + seg.Bz) * F0_5;
                if (mx >= coreMinX && mx <= coreMaxX && mz >= coreMinZ && mz <= coreMaxZ)
                    points.Add((Meter.Meters(mx), Meter.Meters(mz)));
            }
        }
        return points;
    }

    /// <summary>
    /// Coupled open-channel hydraulics solver operating strictly on typed units:
    /// - Regime gravel-bed width W (Leopold &amp; Maddock 1953 / Hey &amp; Thorne 1986), narrowing modestly on steep chutes.
    /// - Exact parabolic cross-section: centerline depth H = 1.5 * D (exact A = 2/3 * W * H = W * D),
    ///   parabolic wetted perimeter P = W + 8 * H^2 / (3 * W), hydraulic radius Rh = A / P.
    /// - Jarrett (1984) Colorado Front Range cobble/boulder Manning roughness n = 0.32 * S_eff^0.38 * Rh^-0.16
    ///   combined smoothly with Grant (1997) steep boulder-cascade spill resistance above S = 0.04 up to n = 0.18.
    /// - Manning's equation V = (1/n) * Rh^(2/3) * S^(1/2) coupled with continuity Q = W * D * V.
    /// - Froude number Fr = V / sqrt(g * D).
    /// Solves continuously down to Q = 0.005 m^3/s and S = 0.0005 without artificial clamping distortion.
    /// </summary>
    public static void SolveOpenChannelHydraulics(
        DischargeM3PerSec discharge,
        ChannelSlope bedSlope,
        out Meter widthMeters,
        out Meter meanDepthMeters,
        out Meter centerDepthMeters,
        out SpeedMps velocityMps,
        out ManningRoughness roughness,
        out FroudeNumber froude)
    {
        DischargeM3PerSec qClamped = DischargeM3PerSec.Max(discharge, HydMinQ);
        Fraction qFrac = qClamped.CubicMetersPerSec();
        ChannelSlope sClamped = bedSlope.LimitTo(HydMinSlope, HydMaxSlope);
        Fraction sFrac = sClamped.RiseOverRun();
        Fraction sqrtS = sFrac.Sqrt();

        Fraction widthFrac = (FHydWidthCoeff * qFrac.Sqrt()
            / (Fraction.One + F2_4 * sFrac).Pow(F0_14))
            .LimitTo(F0_35, F20);
        widthMeters = Meter.Meters(widthFrac);

        Fraction sEff = sFrac.LimitTo(FHydSEffLo, FHydSEffHi);
        Fraction sEffPow = sEff.Pow(F0_38);
        Fraction excessSlope = (sFrac - F0_04).LimitTo(Fraction.Zero, FMaxElev);
        Fraction nCascade = FHydCascadeCoeff * excessSlope;

        Fraction dFrac = (FHydDepthCoeff * qFrac.Pow(F0_38)
            / (Fraction.One + FHydFour * sFrac).Pow(F0_18))
            .LimitTo(F0_010, F3_5);

        Fraction nFrac = F0_05;
        Fraction threeW = F3 * widthFrac;
        for (int iter = 0; iter < 10; iter++)
        {
            Fraction hCenter = dFrac * F1_5;
            Fraction areaM2 = widthFrac * dFrac;
            Fraction wettedPerimeterM = widthFrac + (F8 * hCenter * hCenter) / threeW;
            Fraction rh = (areaM2 / wettedPerimeterM).LimitTo(FHydRhMin, FMaxElev);

            Fraction nJarrett = (FHydNJarrettCoeff * sEffPow * rh.LimitTo(F0_04, FMaxElev).Pow(FHydRhExp))
                .LimitTo(FHydNMin, FHydNJarrettMax);
            nFrac = (nJarrett + nCascade).LimitTo(FHydNMin, F0_18);

            Fraction vManning = (Fraction.One / nFrac) * rh.Pow(FHydTwoThirds) * sqrtS;
            Fraction dTarget = qFrac / (widthFrac * vManning.LimitTo(F0_02, FMaxElev)).LimitTo(F1e_6, FMaxElev);
            dFrac = (F0_5 * dFrac + F0_5 * dTarget).LimitTo(F0_010, F3_5);
        }

        meanDepthMeters = Meter.Meters(dFrac);
        centerDepthMeters = meanDepthMeters * F1_5;
        Fraction vFinalFrac = (qFrac / (widthFrac * dFrac).LimitTo(F1e_6, FMaxElev))
            .LimitTo(F0_02, F8);
        velocityMps = SpeedMps.Mps(vFinalFrac);
        roughness = ManningRoughness.Of(nFrac);
        froude = FroudeNumber.From(velocityMps, meanDepthMeters);
    }

    private static WaterKind ClassifyStreamKind(Fraction dischargeM3PerSec)
        => dischargeM3PerSec >= FMinRiverQ
            ? WaterKind.River
            : (dischargeM3PerSec >= FMinCreekQ ? WaterKind.Creek : WaterKind.Rill);

    private HydrologyTile GetOrBuildTile(int tx, int tz)
        => _tiles.GetOrAdd(
            (tx, tz),
            key => new Lazy<HydrologyTile>(() => BuildTile(key.Tx, key.Tz), System.Threading.LazyThreadSafetyMode.ExecutionAndPublication)).Value;

    private static Fraction SoftCapCarve(Fraction rawCarve)
    {
        if (rawCarve <= F1_65)
            return rawCarve;
        Fraction excess = rawCarve - F1_65;
        return F1_65 + F0_65 * (excess / (excess + F0_65)); // C1 smooth, strictly < 2.30 m everywhere.
    }

    private static Fraction ComputeSegmentCarve(
        in StreamSegment seg,
        Fraction x, Fraction z, Fraction rawElev,
        bool hasLakeRimFloor, Fraction lakeRimFloorY)
    {
        Fraction dx = seg.Bx - seg.Ax;
        Fraction dz = seg.Bz - seg.Az;
        Fraction lenSq = dx * dx + dz * dz;
        Fraction t = lenSq > F1e_6
            ? (((x - seg.Ax) * dx + (z - seg.Az) * dz) / lenSq).Limit01()
            : Fraction.Zero;
        Fraction cx = seg.Ax + dx * t;
        Fraction cz = seg.Az + dz * t;
        Fraction dSq = (x - cx) * (x - cx) + (z - cz) * (z - cz);
        Fraction bankOuter = seg.MaxHalfWidthM * F2_25 + F1_85;
        if (dSq >= bankOuter * bankOuter)
            return Fraction.Zero;

        Fraction d = dSq.Sqrt();
        Fraction halfW = (seg.AWidthM + (seg.BWidthM - seg.AWidthM) * t) * F0_5;
        Fraction centerDepth = F1_5 * (seg.AMeanDepthM + (seg.BMeanDepthM - seg.AMeanDepthM) * t);
        Fraction waterY = seg.AWaterY + (seg.BWaterY - seg.AWaterY) * t;
        // Never carve from a chord floating above an abrupt alpine ledge.
        Fraction maxWaterY = rawElev + F0_18;
        if (waterY > maxWaterY)
            waterY = maxWaterY;

        Fraction targetBedY;
        Fraction bankWeight;
        if (d <= halfW)
        {
            Fraction u = d / halfW.LimitTo(F0_10, FMaxElev);
            Fraction profile = Fraction.One - u * u;
            targetBedY = waterY - centerDepth * profile;
            bankWeight = Fraction.One;
        }
        else
        {
            Fraction outerSpan = halfW * F2_25 + F1_85;
            if (d >= outerSpan)
                return Fraction.Zero;
            bankWeight = Fraction.One - SmoothStep(halfW, outerSpan, d);
            Fraction bankLip = F0_06 * SmoothStep(halfW, halfW + F0_45, d);
            targetBedY = waterY + bankLip;
            // Prevent dry bank-halo carving from depressing a dry lake-adjacent rim below lake level.
            if (hasLakeRimFloor && targetBedY < lakeRimFloorY)
                targetBedY = lakeRimFloorY;
        }

        Fraction rawCarve = ((rawElev - targetBedY) * bankWeight).LimitTo(Fraction.Zero, FMaxElev);
        return SoftCapCarve(rawCarve);
    }

    private static bool TryGetLakeSurfaceInQuad(
        Fraction[] tileRaw, Fraction[] tileLakeSurface, bool[] tileHasLake, bool[]? tileLakeIsTarn,
        Fraction originX, Fraction originZ, Fraction x, Fraction z,
        out Fraction lakeSurfaceY, out bool lakeIsTarn)
    {
        lakeSurfaceY = Fraction.Zero;
        lakeIsTarn = false;
        Fraction gx = (x - originX) / FCellSize;
        Fraction gz = (z - originZ) / FCellSize;
        int ix0 = Math.Clamp(gx.FloorToInt(), 0, GridSide - 2);
        int iz0 = Math.Clamp(gz.FloorToInt(), 0, GridSide - 2);

        int lakeCorners = 0;
        Fraction candLs = FMaxElev;
        bool candTarn = false;
        for (int dz = 0; dz <= 1; dz++)
        {
            int row = (iz0 + dz) * GridSide;
            for (int dx = 0; dx <= 1; dx++)
            {
                int idx = row + ix0 + dx;
                if (tileHasLake[idx])
                {
                    Fraction ls = tileLakeSurface[idx];
                    if (lakeCorners == 0 || ls < candLs)
                    {
                        candLs = ls;
                        candTarn = tileLakeIsTarn != null && tileLakeIsTarn[idx];
                    }
                    lakeCorners++;
                }
            }
        }

        if (lakeCorners == 0)
            return false;

        Fraction rimMinAllowed = candLs - F0_05;
        for (int dz = 0; dz <= 1; dz++)
        {
            int row = (iz0 + dz) * GridSide;
            for (int dx = 0; dx <= 1; dx++)
            {
                int idx = row + ix0 + dx;
                if (!tileHasLake[idx] && tileRaw[idx] < rimMinAllowed)
                    return false;
            }
        }

        if (lakeCorners == 4)
        {
            int ixNear = Math.Clamp((int)gx.RoundToLong(), 0, GridSide - 1);
            int izNear = Math.Clamp((int)gz.RoundToLong(), 0, GridSide - 1);
            int nearIdx = izNear * GridSide + ixNear;
            if (tileHasLake[nearIdx])
            {
                lakeSurfaceY = tileLakeSurface[nearIdx];
                lakeIsTarn = tileLakeIsTarn != null && tileLakeIsTarn[nearIdx];
                return true;
            }
        }

        lakeSurfaceY = candLs;
        lakeIsTarn = candTarn;
        return true;
    }

    private static bool TryGetLakeSurfaceInQuad(
        HydrologyTile tile, Fraction x, Fraction z,
        out Fraction lakeSurfaceY, out bool lakeIsTarn)
        => TryGetLakeSurfaceInQuad(
            tile.RawElev, tile.LakeSurface, tile.HasLake, tile.LakeIsTarn,
            tile.OriginX, tile.OriginZ, x, z,
            out lakeSurfaceY, out lakeIsTarn);

    private Fraction SampleCarveOnly(Fraction x, Fraction z, Fraction rawElev)
    {
        int tx = ((x + FHalfTileSpan) / FTileSpan).FloorToInt();
        int tz = ((z + FHalfTileSpan) / FTileSpan).FloorToInt();
        Fraction c0 = SampleCarveInTile(tx, tz, x, z, rawElev);

        // Smooth C1 cross-fade within ±12 m of macro-tile seams so multi-kilometer upstream discharge
        // differences never create a carve step across x = ±1536 or z = ±1536.
        ComputeSeamBlend(tx, tz, x, z, out int ntx, out Fraction wx, out int ntz, out Fraction wz);
        if (wx <= Fraction.Zero && wz <= Fraction.Zero)
            return c0;

        Fraction w00 = (Fraction.One - wx) * (Fraction.One - wz);
        Fraction total = c0 * w00;
        if (wx > Fraction.Zero)
            total = total + SampleCarveInTile(ntx, tz, x, z, rawElev) * (wx * (Fraction.One - wz));
        if (wz > Fraction.Zero)
            total = total + SampleCarveInTile(tx, ntz, x, z, rawElev) * ((Fraction.One - wx) * wz);
        if (wx > Fraction.Zero && wz > Fraction.Zero)
            total = total + SampleCarveInTile(ntx, ntz, x, z, rawElev) * (wx * wz);
        return total;
    }

    private void ComputeSeamBlend(
        int tx, int tz, Fraction x, Fraction z,
        out int neighborTx, out Fraction weightX,
        out int neighborTz, out Fraction weightZ)
    {
        Fraction coreMinX = Fraction.Of(tx) * FTileSpan - FHalfTileSpan;
        Fraction coreMaxX = coreMinX + FTileSpan;
        Fraction coreMinZ = Fraction.Of(tz) * FTileSpan - FHalfTileSpan;
        Fraction coreMaxZ = coreMinZ + FTileSpan;

        neighborTx = tx;
        weightX = Fraction.Zero;
        Fraction dxLow = x - coreMinX;
        Fraction dxHigh = coreMaxX - x;
        if (dxLow < FSeamBlendHalfWidth)
        {
            neighborTx = tx - 1;
            weightX = F0_5 * (Fraction.One - SmoothStep(Fraction.Zero, FSeamBlendHalfWidth, dxLow));
        }
        else if (dxHigh < FSeamBlendHalfWidth)
        {
            neighborTx = tx + 1;
            weightX = F0_5 * (Fraction.One - SmoothStep(Fraction.Zero, FSeamBlendHalfWidth, dxHigh));
        }

        neighborTz = tz;
        weightZ = Fraction.Zero;
        Fraction dzLow = z - coreMinZ;
        Fraction dzHigh = coreMaxZ - z;
        if (dzLow < FSeamBlendHalfWidth)
        {
            neighborTz = tz - 1;
            weightZ = F0_5 * (Fraction.One - SmoothStep(Fraction.Zero, FSeamBlendHalfWidth, dzLow));
        }
        else if (dzHigh < FSeamBlendHalfWidth)
        {
            neighborTz = tz + 1;
            weightZ = F0_5 * (Fraction.One - SmoothStep(Fraction.Zero, FSeamBlendHalfWidth, dzHigh));
        }
    }

    private Fraction SampleCarveInTile(int tx, int tz, Fraction x, Fraction z, Fraction rawElev)
    {
        HydrologyTile tile = GetOrBuildTile(tx, tz);
        Fraction coreMinX = Fraction.Of(tx) * FTileSpan - FHalfTileSpan;
        Fraction coreMinZ = Fraction.Of(tz) * FTileSpan - FHalfTileSpan;
        int bx = Math.Clamp(((x - coreMinX) / FBucketSize).FloorToInt(), 0, BucketCount - 1);
        int bz = Math.Clamp(((z - coreMinZ) / FBucketSize).FloorToInt(), 0, BucketCount - 1);
        StreamSegment[]? segs = tile.Buckets[bz * BucketCount + bx];
        if (segs == null || segs.Length == 0)
            return Fraction.Zero;

        bool hasLakeQuad = TryGetLakeSurfaceInQuad(tile, x, z, out Fraction lakeSurfaceY, out _);
        bool hasLakeRimFloor = hasLakeQuad && rawElev >= lakeSurfaceY;
        Fraction lakeRimFloorY = lakeSurfaceY - F0_05;

        Fraction maxCarve = Fraction.Zero;
        for (int i = 0; i < segs.Length; i++)
        {
            Fraction desiredCarve = ComputeSegmentCarve(in segs[i], x, z, rawElev, hasLakeRimFloor, lakeRimFloorY);
            if (desiredCarve > maxCarve)
                maxCarve = desiredCarve;
        }
        return maxCarve;
    }

    private WaterSample SampleInternal(Fraction x, Fraction z, Fraction rawElev)
    {
        int tx = ((x + FHalfTileSpan) / FTileSpan).FloorToInt();
        int tz = ((z + FHalfTileSpan) / FTileSpan).FloorToInt();
        ComputeSeamBlend(tx, tz, x, z, out int ntx, out Fraction wx, out int ntz, out Fraction wz);
        if (wx <= Fraction.Zero && wz <= Fraction.Zero)
            return SampleInSingleTile(tx, tz, x, z, rawElev, hasOverrideCarve: false, overrideCarve: Fraction.Zero);

        // Inside the ±12 m macro-tile seam blend band, compute the exact blended bed carve first
        // (matching SampleCarveOnly identically) and cross-fade stream/lake water state seamlessly.
        Fraction w00 = (Fraction.One - wx) * (Fraction.One - wz);
        Fraction w10 = wx * (Fraction.One - wz);
        Fraction w01 = (Fraction.One - wx) * wz;
        Fraction w11 = wx * wz;

        Fraction blendedCarve = SampleCarveInTile(tx, tz, x, z, rawElev) * w00;
        if (w10 > Fraction.Zero) blendedCarve = blendedCarve + SampleCarveInTile(ntx, tz, x, z, rawElev) * w10;
        if (w01 > Fraction.Zero) blendedCarve = blendedCarve + SampleCarveInTile(tx, ntz, x, z, rawElev) * w01;
        if (w11 > Fraction.Zero) blendedCarve = blendedCarve + SampleCarveInTile(ntx, ntz, x, z, rawElev) * w11;

        WaterSample s00 = SampleInSingleTile(tx, tz, x, z, rawElev, true, blendedCarve);
        WaterSample s10 = w10 > Fraction.Zero ? SampleInSingleTile(ntx, tz, x, z, rawElev, true, blendedCarve) : s00;
        WaterSample s01 = w01 > Fraction.Zero ? SampleInSingleTile(tx, ntz, x, z, rawElev, true, blendedCarve) : s00;
        WaterSample s11 = w11 > Fraction.Zero ? SampleInSingleTile(ntx, ntz, x, z, rawElev, true, blendedCarve) : s00;

        Fraction finalGroundY = (rawElev - blendedCarve).LimitTo(F0_5, FMaxElev);

        // Lakes/tarns are invariant across seams; blend stream/lake water state across the 4 weighted samples.
        Fraction lakeW = Fraction.Zero, lakeSurfSum = Fraction.Zero, tarnW = Fraction.Zero;
        Fraction streamW = Fraction.Zero, streamSurfSum = Fraction.Zero, streamWidthSum = Fraction.Zero, streamQSum = Fraction.Zero;
        Fraction streamSpeedSum = Fraction.Zero, streamSlopeSum = Fraction.Zero, streamFroudeSum = Fraction.Zero;
        Fraction flowXSum = Fraction.Zero, flowZSum = Fraction.Zero, wetSum = Fraction.Zero;

        AccumulateSeamSample(in s00, w00, ref lakeW, ref lakeSurfSum, ref tarnW,
            ref streamW, ref streamSurfSum, ref streamWidthSum, ref streamQSum,
            ref streamSpeedSum, ref streamSlopeSum, ref streamFroudeSum,
            ref flowXSum, ref flowZSum, ref wetSum);
        AccumulateSeamSample(in s10, w10, ref lakeW, ref lakeSurfSum, ref tarnW,
            ref streamW, ref streamSurfSum, ref streamWidthSum, ref streamQSum,
            ref streamSpeedSum, ref streamSlopeSum, ref streamFroudeSum,
            ref flowXSum, ref flowZSum, ref wetSum);
        AccumulateSeamSample(in s01, w01, ref lakeW, ref lakeSurfSum, ref tarnW,
            ref streamW, ref streamSurfSum, ref streamWidthSum, ref streamQSum,
            ref streamSpeedSum, ref streamSlopeSum, ref streamFroudeSum,
            ref flowXSum, ref flowZSum, ref wetSum);
        AccumulateSeamSample(in s11, w11, ref lakeW, ref lakeSurfSum, ref tarnW,
            ref streamW, ref streamSurfSum, ref streamWidthSum, ref streamQSum,
            ref streamSpeedSum, ref streamSlopeSum, ref streamFroudeSum,
            ref flowXSum, ref flowZSum, ref wetSum);

        if (lakeW >= F0_5)
        {
            Fraction surf = lakeSurfSum / lakeW;
            Fraction depth = (surf - finalGroundY).LimitTo(Fraction.Zero, FMaxElev);
            if (depth > Fraction.Zero)
            {
                return new WaterSample(
                    tarnW >= lakeW * F0_5 ? WaterKind.Tarn : WaterKind.Lake,
                    Meter.Meters(surf),
                    Meter.Meters(depth),
                    LakeNominalWidth,
                    Meter.Meters(blendedCarve),
                    LakeDriftSpeed,
                    LakeMinDischarge,
                    Fraction.Zero,
                    Fraction.Zero,
                    Fraction.One,
                    ChannelSlope.Zero,
                    FroudeNumber.Zero);
            }
        }

        if (streamW > Fraction.Zero)
        {
            Fraction surf = streamSurfSum / streamW;
            Fraction depth = surf - finalGroundY;
            if (depth > Fraction.Zero && streamW >= F0_25)
            {
                Fraction q = streamQSum / streamW;
                Fraction fx = flowXSum / streamW;
                Fraction fz = flowZSum / streamW;
                Fraction fl = (fx * fx + fz * fz).Sqrt();
                if (fl > F1e_6) { fx = fx / fl; fz = fz / fl; }
                return new WaterSample(
                    ClassifyStreamKind(q),
                    Meter.Meters(surf),
                    Meter.Meters(depth),
                    Meter.Meters(streamWidthSum / streamW),
                    Meter.Meters(blendedCarve),
                    SpeedMps.Mps(streamSpeedSum / streamW),
                    DischargeM3PerSec.M3PerSec(q),
                    fx,
                    fz,
                    Fraction.One,
                    ChannelSlope.Ratio(streamSlopeSum / streamW),
                    FroudeNumber.Of(streamFroudeSum / streamW));
            }
        }

        return new WaterSample(
            WaterKind.None,
            Meter.Meters(finalGroundY),
            Meter.Zero,
            Meter.Zero,
            Meter.Meters(blendedCarve),
            SpeedMps.Zero,
            DischargeM3PerSec.Zero,
            Fraction.Zero,
            Fraction.Zero,
            wetSum.Limit01(),
            ChannelSlope.Zero,
            FroudeNumber.Zero);
    }

    private static void AccumulateSeamSample(
        in WaterSample s, Fraction w,
        ref Fraction lakeW, ref Fraction lakeSurfSum, ref Fraction tarnW,
        ref Fraction streamW, ref Fraction streamSurfSum, ref Fraction streamWidthSum, ref Fraction streamQSum,
        ref Fraction streamSpeedSum, ref Fraction streamSlopeSum, ref Fraction streamFroudeSum,
        ref Fraction flowXSum, ref Fraction flowZSum, ref Fraction wetSum)
    {
        if (w <= Fraction.Zero) return;
        wetSum = wetSum + s.WetnessFrac * w;
        if (s.Kind is WaterKind.Lake or WaterKind.Tarn)
        {
            lakeW = lakeW + w;
            lakeSurfSum = lakeSurfSum + s.WaterSurfaceMeters.Meters() * w;
            if (s.Kind == WaterKind.Tarn) tarnW = tarnW + w;
        }
        else if (s.Kind is WaterKind.Rill or WaterKind.Creek or WaterKind.River)
        {
            streamW = streamW + w;
            streamSurfSum = streamSurfSum + s.WaterSurfaceMeters.Meters() * w;
            streamWidthSum = streamWidthSum + s.ChannelWidthMeters.Meters() * w;
            streamQSum = streamQSum + s.DischargeM3PerSec.CubicMetersPerSec() * w;
            streamSpeedSum = streamSpeedSum + s.CurrentSpeedMps.Mps() * w;
            streamSlopeSum = streamSlopeSum + s.SlopeFrac.RiseOverRun() * w;
            streamFroudeSum = streamFroudeSum + s.FroudeNumber.Number() * w;
            flowXSum = flowXSum + s.FlowDirX * w;
            flowZSum = flowZSum + s.FlowDirZ * w;
        }
    }

    private WaterSample SampleInSingleTile(
        int tx, int tz, Fraction x, Fraction z, Fraction rawElev,
        bool hasOverrideCarve, Fraction overrideCarve)
    {
        HydrologyTile tile = GetOrBuildTile(tx, tz);

        // 1. Evaluate lake / alpine tarn basin strictly within verified 2×2 quads where NO dry corner drops
        // below the lake surface — mathematically preventing perched hanging water walls over cliffs.
        bool hasLakeSurface = TryGetLakeSurfaceInQuad(tile, x, z, out Fraction lakeSurfaceY, out bool lakeIsTarn);
        Fraction lakeDepth = hasLakeSurface ? (lakeSurfaceY - rawElev) : Fraction.Of(-100.0);
        Fraction lakeWetness = !hasLakeSurface
            ? Fraction.Zero
            : (lakeDepth > Fraction.Zero
                ? Fraction.One
                : (Fraction.One - SmoothStep(Fraction.Zero, F0_42, -lakeDepth)) * F0_85);

        // 2. Evaluate stream / creek / river segments in this 64 m spatial bucket.
        Fraction coreMinX = Fraction.Of(tx) * FTileSpan - FHalfTileSpan;
        Fraction coreMinZ = Fraction.Of(tz) * FTileSpan - FHalfTileSpan;
        int bx = Math.Clamp(((x - coreMinX) / FBucketSize).FloorToInt(), 0, BucketCount - 1);
        int bz = Math.Clamp(((z - coreMinZ) / FBucketSize).FloorToInt(), 0, BucketCount - 1);
        StreamSegment[]? segs = tile.Buckets[bz * BucketCount + bx];

        Fraction maxCarve = Fraction.Zero;
        Fraction streamWetness = Fraction.Zero;
        Fraction sumWeight = Fraction.Zero;
        Fraction sumWaterY = Fraction.Zero;
        Fraction sumWidth = Fraction.Zero;
        Fraction sumQ = Fraction.Zero;
        Fraction sumSlope = Fraction.Zero;
        Fraction sumSpeed = Fraction.Zero;
        Fraction sumFroude = Fraction.Zero;
        Fraction sumFlowX = Fraction.Zero;
        Fraction sumFlowZ = Fraction.Zero;
        Fraction carvedElev = rawElev.LimitTo(F0_5, FMaxElev);

        if (segs != null && segs.Length > 0)
        {
            if (!hasOverrideCarve)
            {
                bool hasLakeRimFloor = hasLakeSurface && rawElev >= lakeSurfaceY;
                Fraction lakeRimFloorY = lakeSurfaceY - F0_05;
                for (int i = 0; i < segs.Length; i++)
                {
                    Fraction desiredCarve = ComputeSegmentCarve(in segs[i], x, z, rawElev, hasLakeRimFloor, lakeRimFloorY);
                    if (desiredCarve > maxCarve)
                        maxCarve = desiredCarve;
                }
            }
            else
            {
                maxCarve = overrideCarve;
            }

            carvedElev = (rawElev - maxCarve).LimitTo(F0_5, FMaxElev);

            for (int i = 0; i < segs.Length; i++)
            {
                ref readonly StreamSegment seg = ref segs[i];
                Fraction sdx = seg.Bx - seg.Ax;
                Fraction sdz = seg.Bz - seg.Az;
                Fraction lenSq = sdx * sdx + sdz * sdz;
                Fraction t = lenSq > F1e_6
                    ? (((x - seg.Ax) * sdx + (z - seg.Az) * sdz) / lenSq).Limit01()
                    : Fraction.Zero;
                Fraction cx = seg.Ax + sdx * t;
                Fraction cz = seg.Az + sdz * t;
                Fraction dSq = (x - cx) * (x - cx) + (z - cz) * (z - cz);
                Fraction bankOuter = seg.MaxHalfWidthM * F2_25 + F1_85;
                if (dSq >= bankOuter * bankOuter)
                    continue;

                Fraction d = dSq.Sqrt();
                Fraction widthM = seg.AWidthM + (seg.BWidthM - seg.AWidthM) * t;
                Fraction halfW = widthM * F0_5;
                Fraction q = seg.AQ + (seg.BQ - seg.AQ) * t;
                Fraction waterY = seg.AWaterY + (seg.BWaterY - seg.AWaterY) * t;
                // Keep flowing water hugging steep rock ledges rather than floating in mid-air above concave cliff steps.
                Fraction maxW = rawElev + F0_18;
                if (waterY > maxW)
                    waterY = maxW;

                Fraction vertDist = (carvedElev - waterY).Abs();
                if (vertDist < F0_85)
                {
                    Fraction vGate = Fraction.One - SmoothStep(F0_15, F0_85, vertDist);
                    Fraction hGate = Fraction.One - SmoothStep(halfW * F0_90, halfW + F1_85, d);
                    Fraction wEdge = F0_48 * hGate * vGate;
                    if (wEdge > streamWetness)
                        streamWetness = wEdge;
                }

                Fraction chanReach = halfW * F1_15;
                bool carvedBelowWater = maxCarve > F0_25 && carvedElev < waterY - F0_01 && d <= halfW * F1_85 + Fraction.One;
                if (d <= chanReach || carvedBelowWater)
                {
                    Fraction effReach = chanReach.Max(d + F0_15).LimitTo(F0_10, FMaxElev);
                    Fraction u = Fraction.One - d / effReach;
                    Fraction w = u * u + F1e_4;
                    sumWeight = sumWeight + w;
                    sumWaterY = sumWaterY + waterY * w;
                    sumWidth = sumWidth + widthM * w;
                    sumQ = sumQ + q * w;
                    sumSlope = sumSlope + seg.Slope * w;
                    sumSpeed = sumSpeed + seg.SpeedMps * w;
                    sumFroude = sumFroude + seg.Froude * w;
                    Fraction invLen = lenSq > F1e_9 ? Fraction.One / lenSq.Sqrt() : Fraction.Zero;
                    sumFlowX = sumFlowX + (sdx * invLen) * w;
                    sumFlowZ = sumFlowZ + (sdz * invLen) * w;
                }
            }
        }
        else if (hasOverrideCarve)
        {
            maxCarve = overrideCarve;
            carvedElev = (rawElev - maxCarve).LimitTo(F0_5, FMaxElev);
        }

        Fraction finalCarve = maxCarve;
        Fraction finalGroundY = carvedElev;

        Fraction bestStreamWaterY = sumWeight > Fraction.Zero ? (sumWaterY / sumWeight) : finalGroundY;
        Fraction bestStreamDepth = sumWeight > Fraction.Zero ? (bestStreamWaterY - finalGroundY) : Fraction.Of(-100.0);
        Fraction bestStreamWidth = sumWeight > Fraction.Zero ? (sumWidth / sumWeight) : Fraction.Zero;
        Fraction bestStreamQ = sumWeight > Fraction.Zero ? (sumQ / sumWeight) : Fraction.Zero;
        Fraction bestStreamSlope = sumWeight > Fraction.Zero ? (sumSlope / sumWeight) : Fraction.Zero;
        Fraction bestStreamSpeed = sumWeight > Fraction.Zero ? (sumSpeed / sumWeight) : Fraction.Zero;
        Fraction bestStreamFroude = sumWeight > Fraction.Zero ? (sumFroude / sumWeight) : Fraction.Zero;
        Fraction bestFlowX = Fraction.Zero;
        Fraction bestFlowZ = Fraction.Zero;
        if (sumWeight > Fraction.Zero)
        {
            Fraction fx = sumFlowX / sumWeight;
            Fraction fz = sumFlowZ / sumWeight;
            Fraction fl = (fx * fx + fz * fz).Sqrt();
            if (fl > F1e_6)
            {
                bestFlowX = fx / fl;
                bestFlowZ = fz / fl;
            }
        }

        // Standing lakes/tarns only submerge ground inside the uncarved geological depression
        // (lakeSurfaceY > rawElev), preventing stream-carved dry rim lips from hanging over lower dry ground.
        bool hasLake = hasLakeSurface && (lakeSurfaceY > rawElev);
        bool hasStream = bestStreamDepth > Fraction.Zero;

        if (hasLake && (!hasStream || lakeSurfaceY >= bestStreamWaterY - F0_25))
        {
            Fraction depth = (lakeSurfaceY - finalGroundY).LimitTo(Fraction.Zero, FMaxElev);
            WaterKind kind = lakeIsTarn ? WaterKind.Tarn : WaterKind.Lake;
            return new WaterSample(
                kind,
                Meter.Meters(lakeSurfaceY),
                Meter.Meters(depth),
                LakeNominalWidth,
                Meter.Meters(finalCarve),
                LakeDriftSpeed,
                DischargeM3PerSec.M3PerSec(bestStreamQ.Max(F0_02)),
                bestFlowX,
                bestFlowZ,
                Fraction.One,
                ChannelSlope.Zero,
                FroudeNumber.Zero);
        }

        if (hasStream)
        {
            WaterKind kind = ClassifyStreamKind(bestStreamQ);
            return new WaterSample(
                kind,
                Meter.Meters(bestStreamWaterY),
                Meter.Meters(bestStreamDepth),
                Meter.Meters(bestStreamWidth),
                Meter.Meters(finalCarve),
                SpeedMps.Mps(bestStreamSpeed),
                DischargeM3PerSec.M3PerSec(bestStreamQ),
                bestFlowX,
                bestFlowZ,
                Fraction.One,
                ChannelSlope.Ratio(bestStreamSlope),
                FroudeNumber.Of(bestStreamFroude));
        }

        Fraction totalWetness = lakeWetness.Max(streamWetness).Limit01();
        if (finalCarve > F0_40 && totalWetness > F0_48)
            totalWetness = F0_48;

        Fraction dryWaterY = hasLakeSurface && lakeWetness >= streamWetness
            ? lakeSurfaceY
            : finalGroundY;
        return new WaterSample(
            WaterKind.None,
            Meter.Meters(dryWaterY),
            Meter.Zero,
            Meter.Zero,
            Meter.Meters(finalCarve),
            SpeedMps.Zero,
            DischargeM3PerSec.Zero,
            Fraction.Zero,
            Fraction.Zero,
            totalWetness,
            ChannelSlope.Zero,
            FroudeNumber.Zero);
    }

    private static bool MeetsBasinSizeAndDepth(int cellCount, Fraction depthM)
        => (cellCount >= MinQualifyingLakeCells && depthM >= FMinQualifyingLakeDepth)
            || (cellCount == 1 && depthM >= FMinSingleCellKettleDepth);

    private static Fraction BankFreeboardM(Fraction centerDepth)
        => (F0_16 + centerDepth * F0_22).LimitTo(F0_18, F0_44);

    private readonly struct CachedRimEdge
    {
        public readonly Fraction MinElev;
        public readonly bool Refined;

        public CachedRimEdge(Fraction minElev, bool refined)
        {
            MinElev = minElev;
            Refined = refined;
        }
    }

    private readonly struct RimEdgeProbeJob
    {
        public readonly long EdgeKey;
        public readonly int Ni;
        public readonly int Ni2;
        public readonly Fraction MinCorner;
        public readonly bool RefineOnly;
        public readonly Fraction ExistingMin;

        public RimEdgeProbeJob(long edgeKey, int ni, int ni2, Fraction minCorner, bool refineOnly, Fraction existingMin)
        {
            EdgeKey = edgeKey;
            Ni = ni;
            Ni2 = ni2;
            MinCorner = minCorner;
            RefineOnly = refineOnly;
            ExistingMin = existingMin;
        }
    }

    /// <summary>
    /// Verifies the entire dry outer rim perimeter of a candidate basin at 4–6 m spacing along every
    /// unique outer dry-to-dry quad edge between consecutive clockwise 8-neighbors so no narrow alpine
    /// couloir can ever be dammed into a hanging pool. Reuses tile-wide cached edge minima across
    /// iterations and evaluates uncached rim edges in parallel.
    /// </summary>
    private Fraction VerifyBasinRimSurfaceStrict(
        List<int> compCells, bool[] inComponent,
        HashSet<long> seenEdgesThisPass,
        Dictionary<long, CachedRimEdge> rimEdgeCache,
        List<RimEdgeProbeJob> probeJobs,
        Fraction[] raw, int originXInt, int originZInt,
        Fraction surfaceElev, Fraction minAllowedRim)
    {
        seenEdgesThisPass.Clear();
        probeJobs.Clear();
        Fraction verifiedSurface = surfaceElev;
        Fraction roughGate = surfaceElev + F9;
        Fraction fineGate = surfaceElev + F1_5;

        // Pass 1 (zero noise evaluations): check all dry corners and cached rim edges first.
        // Immediately bail out if a dry corner or cached rim already disqualifies the basin.
        for (int k = 0; k < compCells.Count; k++)
        {
            int ci = compCells[k];
            int cx = ci % GridSide;
            int cz = ci / GridSide;

            for (int d = 0; d < 8; d++)
            {
                int nx = cx + Dx8[d];
                int nz = cz + Dz8[d];
                if ((uint)nx >= (uint)GridSide || (uint)nz >= (uint)GridSide) continue;
                int ni = nz * GridSide + nx;
                if (inComponent[ni]) continue;

                Fraction r1 = raw[ni];
                if (r1 < verifiedSurface)
                {
                    verifiedSurface = r1;
                    if (verifiedSurface < minAllowedRim)
                        return verifiedSurface;
                }

                int dNext = (d + 1) & 7;
                int nx2 = cx + Dx8[dNext];
                int nz2 = cz + Dz8[dNext];
                if ((uint)nx2 >= (uint)GridSide || (uint)nz2 >= (uint)GridSide) continue;
                int ni2 = nz2 * GridSide + nx2;
                if (inComponent[ni2]) continue;

                int a = ni < ni2 ? ni : ni2;
                int b = ni < ni2 ? ni2 : ni;
                long edgeKey = ((long)a << 20) | (uint)b;
                if (!seenEdgesThisPass.Add(edgeKey))
                    continue;

                Fraction r2 = raw[ni2];
                Fraction minCorner = r1 < r2 ? r1 : r2;
                if (minCorner < roughGate)
                {
                    if (rimEdgeCache.TryGetValue(edgeKey, out CachedRimEdge cached))
                    {
                        if (cached.MinElev < verifiedSurface)
                        {
                            verifiedSurface = cached.MinElev;
                            if (verifiedSurface < minAllowedRim)
                                return verifiedSurface;
                        }
                        if (!cached.Refined && (cached.MinElev < fineGate || minCorner < fineGate))
                            probeJobs.Add(new RimEdgeProbeJob(edgeKey, ni, ni2, minCorner, true, cached.MinElev));
                    }
                    else
                    {
                        probeJobs.Add(new RimEdgeProbeJob(edgeKey, ni, ni2, minCorner, false, FMaxElev));
                    }
                }
            }
        }

        if (probeJobs.Count == 0)
            return verifiedSurface;

        // Fast pre-check on the single lowest-corner uncached rim edge for larger rims so doomed basins bail out fast.
        int jobCount = probeJobs.Count;
        int preChecks = jobCount > 6 ? 1 : 0;
        for (int p = 0; p < preChecks; p++)
        {
            int bestIdx = p;
            Fraction bestCorner = probeJobs[p].MinCorner;
            for (int j = p + 1; j < jobCount; j++)
            {
                if (probeJobs[j].MinCorner < bestCorner)
                {
                    bestCorner = probeJobs[j].MinCorner;
                    bestIdx = j;
                }
            }
            if (bestIdx != p)
                (probeJobs[p], probeJobs[bestIdx]) = (probeJobs[bestIdx], probeJobs[p]);

            CachedRimEdge res = EvaluateRimEdgeJob(probeJobs[p], originXInt, originZInt, fineGate);
            rimEdgeCache[probeJobs[p].EdgeKey] = res;
            if (res.MinElev < verifiedSurface)
            {
                verifiedSurface = res.MinElev;
                if (verifiedSurface < minAllowedRim)
                    return verifiedSurface;
            }
        }

        int remCount = jobCount - preChecks;
        if (remCount <= 0)
            return verifiedSurface;

        var results = new CachedRimEdge[remCount];
        if (remCount >= 4)
        {
            Parallel.For(0, remCount, i =>
                results[i] = EvaluateRimEdgeJob(probeJobs[preChecks + i], originXInt, originZInt, fineGate));
        }
        else
        {
            for (int i = 0; i < remCount; i++)
                results[i] = EvaluateRimEdgeJob(probeJobs[preChecks + i], originXInt, originZInt, fineGate);
        }

        for (int i = 0; i < remCount; i++)
        {
            CachedRimEdge res = results[i];
            rimEdgeCache[probeJobs[preChecks + i].EdgeKey] = res;
            if (res.MinElev < verifiedSurface)
                verifiedSurface = res.MinElev;
        }
        return verifiedSurface;
    }

    private CachedRimEdge EvaluateRimEdgeJob(
        in RimEdgeProbeJob job, int originXInt, int originZInt, Fraction fineGate)
    {
        int nx1 = job.Ni % GridSide;
        int nz1 = job.Ni / GridSide;
        int nx2 = job.Ni2 % GridSide;
        int nz2 = job.Ni2 / GridSide;
        int x1 = originXInt + nx1 * CellSizeInt;
        int z1 = originZInt + nz1 * CellSizeInt;
        int dx = (nx2 - nx1) * CellSizeInt; // always -24, 0, or +24 -> /4 (±6) and /6 (±4) are exact ints!
        int dz = (nz2 - nz1) * CellSizeInt;

        if (job.RefineOnly)
        {
            Fraction m16 = _terrain.SampleRawHeightAtGridMeters(x1 + dx / 6, z1 + dz / 6);
            Fraction m83 = _terrain.SampleRawHeightAtGridMeters(x1 + (dx * 5) / 6, z1 + (dz * 5) / 6);
            Fraction edgeMin = job.ExistingMin;
            Fraction extraMin = m16 < m83 ? m16 : m83;
            if (extraMin < edgeMin) edgeMin = extraMin;
            return new CachedRimEdge(edgeMin, true);
        }

        Fraction m25 = _terrain.SampleRawHeightAtGridMeters(x1 + dx / 4, z1 + dz / 4);
        Fraction m50 = _terrain.SampleRawHeightAtGridMeters(x1 + dx / 2, z1 + dz / 2);
        Fraction m75 = _terrain.SampleRawHeightAtGridMeters(x1 + (dx * 3) / 4, z1 + (dz * 3) / 4);
        Fraction min3 = m25.Min(m50).Min(m75);
        bool refined = false;
        if (min3 < fineGate || job.MinCorner < fineGate)
        {
            Fraction m16 = _terrain.SampleRawHeightAtGridMeters(x1 + dx / 6, z1 + dz / 6);
            Fraction m83 = _terrain.SampleRawHeightAtGridMeters(x1 + (dx * 5) / 6, z1 + (dz * 5) / 6);
            Fraction extraMin = m16 < m83 ? m16 : m83;
            if (extraMin < min3) min3 = extraMin;
            refined = true;
        }
        return new CachedRimEdge(min3, refined);
    }

    private static long GlobalCellKey(long baseGx, long baseGz, int ix, int iz)
    {
        long gx = baseGx + ix;
        long gz = baseGz + iz;
        return (gz << 32) ^ (gx & 0xFFFFFFFFL);
    }

    private HydrologyTile BuildTile(int tx, int tz)
    {
        int tileSpanInt = CoreCells * CellSizeInt;
        int halfTileSpanInt = tileSpanInt / 2;
        int apronSpanInt = ApronCells * CellSizeInt;
        int coreMinXInt = tx * tileSpanInt - halfTileSpanInt;
        int coreMinZInt = tz * tileSpanInt - halfTileSpanInt;
        int originXInt = coreMinXInt - apronSpanInt;
        int originZInt = coreMinZInt - apronSpanInt;
        Fraction coreMinX = Fraction.Of(coreMinXInt);
        Fraction coreMinZ = Fraction.Of(coreMinZInt);
        Fraction originX = Fraction.Of(originXInt);
        Fraction originZ = Fraction.Of(originZInt);
        long baseGx = originXInt / CellSizeInt;
        long baseGz = originZInt / CellSizeInt;

        int n = GridSide * GridSide;
        var raw = new Fraction[n];
        var rawUm = new long[n];
        var lakeSurface = new Fraction[n];
        var hasLake = new bool[n];
        var lakeIsTarn = new bool[n];
        var flowTo = new int[n];
        Array.Fill(flowTo, -1);

        // 1. Sample raw geological heightfield on the 24 m global lattice in parallel.
        Parallel.For(0, GridSide, iz =>
        {
            int wz = originZInt + iz * CellSizeInt;
            int row = iz * GridSide;
            for (int ix = 0; ix < GridSide; ix++)
            {
                int wx = originXInt + ix * CellSizeInt;
                Fraction elev = _terrain.SampleRawHeightAtGridMeters(wx, wz);
                raw[row + ix] = elev;
                rawUm[row + ix] = (elev * F1e6).RoundToLong();
            }
        });

        // 2. Local steepest-descent D8 flow direction on rawUm[] + collect strict local minima in parallel.
        var rowMinima = new List<int>?[GridSide];
        Parallel.For(1, GridSide - 1, iz =>
        {
            int row = iz * GridSide;
            bool inSeedZ = iz >= SeedBorderMarginCells && iz < GridSide - SeedBorderMarginCells;
            List<int>? localRowMin = null;
            for (int ix = 1; ix < GridSide - 1; ix++)
            {
                int i = row + ix;
                long ce = rawUm[i];
                long keyI = GlobalCellKey(baseGx, baseGz, ix, iz);
                int bestTarget = -1;
                long bestDrop = 0;
                long bestDist = 1;
                for (int d = 0; d < 8; d++)
                {
                    int nx = ix + Dx8[d];
                    int nz = iz + Dz8[d];
                    int ni = nz * GridSide + nx;
                    long drop = ce - rawUm[ni];
                    if (drop > 0L || (drop == 0L && GlobalCellKey(baseGx, baseGz, nx, nz) < keyI))
                    {
                        long dist = Dist8Scale[d];
                        // Compare drop / dist > bestDrop / bestDist via exact 64-bit cross-product (drop < 1e9, dist ~1.4e7 -> product < 2e16 << 9e18).
                        if (bestTarget < 0 || drop * bestDist > bestDrop * dist)
                        {
                            bestDrop = drop;
                            bestDist = dist;
                            bestTarget = ni;
                        }
                    }
                }
                flowTo[i] = bestTarget;
                if (bestTarget < 0 && inSeedZ
                    && ix >= SeedBorderMarginCells && ix < GridSide - SeedBorderMarginCells)
                {
                    localRowMin ??= new List<int>(8);
                    localRowMin.Add(i);
                }
            }
            rowMinima[iz] = localRowMin;
        });

        var localMinima = new List<int>(450);
        for (int iz = 1; iz < GridSide - 1; iz++)
        {
            if (rowMinima[iz] != null)
                localMinima.AddRange(rowMinima[iz]!);
        }

        // 3. Seamless bounded-radius closed-basin lake/tarn solver + cycle-free least-cost pit breaching.
        localMinima.Sort((a, b) =>
        {
            int cmp = rawUm[a].CompareTo(rawUm[b]);
            if (cmp != 0) return cmp;
            return GlobalCellKey(baseGx, baseGz, a % GridSide, a / GridSide)
                .CompareTo(GlobalCellKey(baseGx, baseGz, b % GridSide, b / GridSide));
        });

        var stamp = new int[n];
        var pathStamp = new int[n];
        var parent = new int[n];
        var inComp = new bool[n];
        var compCells = new List<int>(128);
        var pathList = new List<int>(64);
        var drainCandidates = new List<int>(128);
        var bfsQueue = new Queue<int>(128);
        var seenEdgesThisPass = new HashSet<long>(128);
        var rimEdgeCache = new Dictionary<long, CachedRimEdge>(2048);
        var probeJobs = new List<RimEdgeProbeJob>(128);
        var localHeap = new MinHeap(512);
        int stampId = 0;
        int pathStampId = 0;

        bool CreatesCycle(int target)
        {
            if (hasLake[target] && flowTo[target] < 0)
                return false;
            pathStampId++;
            int p = parent[target];
            while (p >= 0)
            {
                pathStamp[p] = pathStampId;
                p = parent[p];
            }
            int walk = target;
            int guard = 0;
            while (walk >= 0 && guard++ < n)
            {
                if (pathStamp[walk] == pathStampId)
                    return true;
                walk = flowTo[walk];
            }
            return false;
        }

        bool ExtractConnectedBasin(int seedCell, int sx, int sz, Fraction ceilingElev)
        {
            long ceilingUm = (ceilingElev * F1e6).RoundToLong();
            compCells.Clear();
            bfsQueue.Clear();
            stampId++;
            stamp[seedCell] = stampId;
            bfsQueue.Enqueue(seedCell);
            while (bfsQueue.Count > 0)
            {
                int c = bfsQueue.Dequeue();
                int cx = c % GridSide;
                int cz = c / GridSide;
                if (Math.Max(Math.Abs(cx - sx), Math.Abs(cz - sz)) > MaxBasinRadiusCells)
                    return false;
                compCells.Add(c);
                for (int d = 0; d < 8; d++)
                {
                    int nx = cx + Dx8[d];
                    int nz = cz + Dz8[d];
                    if ((uint)nx >= (uint)GridSide || (uint)nz >= (uint)GridSide) continue;
                    int ni = nz * GridSide + nx;
                    if (stamp[ni] == stampId) continue;
                    // Exact < ceilingElev guarantees EVERY dry 8-neighbor outside compCells has raw >= ceilingElev.
                    if (rawUm[ni] < ceilingUm)
                    {
                        stamp[ni] = stampId;
                        bfsQueue.Enqueue(ni);
                    }
                }
            }
            return true;
        }

        bool VerifyAndTrimBasin(int seedCell, int sx, int sz, Fraction seedRaw, Fraction initialSurface, out Fraction finalSurface)
        {
            finalSurface = initialSurface;
            if (!ExtractConnectedBasin(seedCell, sx, sz, finalSurface))
                return false;
            if (!MeetsBasinSizeAndDepth(compCells.Count, finalSurface - seedRaw))
                return false;

            bool rimVerified = false;
            for (int iter = 0; iter < 6; iter++)
            {
                for (int k = 0; k < compCells.Count; k++)
                    inComp[compCells[k]] = true;
                Fraction minReqDepth = compCells.Count >= MinQualifyingLakeCells
                    ? FMinQualifyingLakeDepth
                    : FMinSingleCellKettleDepth;
                Fraction minAllowedRim = seedRaw + minReqDepth + FRimSafetyMargin;
                Fraction rimMin = VerifyBasinRimSurfaceStrict(
                    compCells, inComp, seenEdgesThisPass, rimEdgeCache, probeJobs,
                    raw, originXInt, originZInt, finalSurface + FRimSafetyMargin, minAllowedRim);
                for (int k = 0; k < compCells.Count; k++)
                    inComp[compCells[k]] = false;

                Fraction nextSurface = finalSurface.Min(rimMin - FRimSafetyMargin);
                if (!MeetsBasinSizeAndDepth(compCells.Count, nextSurface - seedRaw))
                    return false;

                bool lowered = nextSurface < finalSurface - F0_02;
                finalSurface = nextSurface;
                int prevCount = compCells.Count;
                if (!ExtractConnectedBasin(seedCell, sx, sz, finalSurface))
                    return false;
                if (!MeetsBasinSizeAndDepth(compCells.Count, finalSurface - seedRaw))
                    return false;
                if (!lowered && compCells.Count == prevCount)
                {
                    rimVerified = true;
                    break;
                }
            }

            return rimVerified && MeetsBasinSizeAndDepth(compCells.Count, finalSurface - seedRaw);
        }

        void ReverseBreachPath(int target)
        {
            int cur = target;
            int prev = parent[cur];
            while (prev >= 0)
            {
                flowTo[prev] = cur;
                cur = prev;
                prev = parent[cur];
            }
        }

        for (int m = 0; m < localMinima.Count; m++)
        {
            int seed = localMinima[m];
            if (hasLake[seed] || flowTo[seed] >= 0)
                continue;

            int sx = seed % GridSide;
            int sz = seed / GridSide;
            Fraction seedRaw = raw[seed];
            long seedRawUm = rawUm[seed];
            long seedKey = GlobalCellKey(baseGx, baseGz, sx, sz);

            stampId++;
            localHeap.Clear();
            drainCandidates.Clear();
            stamp[seed] = stampId;
            parent[seed] = -1;
            localHeap.Push(seed, seedRawUm);

            Fraction waterLevel = seedRaw;
            long waterLevelUm = seedRawUm;
            bool escaped = false;
            int escapeTarget = -1;
            bool hasCapSurface = false;
            Fraction capSurface = Fraction.Zero;
            bool hitCap = false;

            while (localHeap.Count > 0)
            {
                int u = localHeap.Pop();
                long huUm = rawUm[u];
                int ux = u % GridSide;
                int uz = u / GridSide;

                bool isLower = u != seed
                    && (huUm < seedRawUm
                        || (huUm == seedRawUm && GlobalCellKey(baseGx, baseGz, ux, uz) < seedKey)
                        || (hasLake[u] && lakeSurface[u] < waterLevel));
                if (isLower && !CreatesCycle(u))
                {
                    escaped = true;
                    escapeTarget = u;
                    break;
                }

                int dist = Math.Max(Math.Abs(ux - sx), Math.Abs(uz - sz));
                // Record candidate drain exits in ascending elevation order; defer CreatesCycle() lazily
                // until the rare fallback breach branch instead of walking the downstream chain per cell.
                if (u != seed && dist >= 2
                    && (flowTo[u] >= 0 || hasLake[u] || dist >= MaxSearchRadiusCells))
                {
                    drainCandidates.Add(u);
                }

                if (ux <= 1 || ux >= GridSide - 2 || uz <= 1 || uz >= GridSide - 2 || dist > MaxSearchRadiusCells)
                {
                    if (huUm < waterLevelUm - 1L && !CreatesCycle(u))
                    {
                        escaped = true;
                        escapeTarget = u;
                        break;
                    }
                    hitCap = true;
                    if (!hasCapSurface)
                    {
                        hasCapSurface = true;
                        capSurface = raw[u];
                    }
                    break;
                }

                if (dist > MaxBasinRadiusCells && !hasCapSurface && huUm >= waterLevelUm - 1L)
                {
                    hasCapSurface = true;
                    capSurface = raw[u];
                }

                if (huUm - seedRawUm > 12_000_000L)
                {
                    hitCap = true;
                    if (!hasCapSurface)
                    {
                        hasCapSurface = true;
                        capSurface = raw[u].Min(seedRaw + FMaxTerminalValleyLakeDepth);
                    }
                    break;
                }

                if (huUm > waterLevelUm)
                {
                    waterLevelUm = huUm;
                    waterLevel = raw[u];
                }

                for (int d = 0; d < 8; d++)
                {
                    int vx = ux + Dx8[d];
                    int vz = uz + Dz8[d];
                    if ((uint)vx >= (uint)GridSide || (uint)vz >= (uint)GridSide) continue;
                    int v = vz * GridSide + vx;
                    if (stamp[v] == stampId) continue;
                    stamp[v] = stampId;
                    parent[v] = u;
                    localHeap.Push(v, rawUm[v]);
                }
            }

            if (escaped && escapeTarget >= 0)
            {
                Fraction spillElev = waterLevel;
                Fraction depth = spillElev - seedRaw;
                bool formedLake = false;

                if (depth >= FMinQualifyingLakeDepth && depth <= FMaxClosedLakeDepth
                    && VerifyAndTrimBasin(seed, sx, sz, seedRaw, spillElev, out Fraction verifiedSurface))
                {
                    for (int k = 0; k < compCells.Count; k++)
                        inComp[compCells[k]] = true;

                    pathList.Clear();
                    for (int xCell = escapeTarget; xCell >= 0; xCell = parent[xCell])
                        pathList.Add(xCell);

                    int spillExitIdx = -1;
                    for (int k = 0; k < pathList.Count; k++)
                    {
                        if (inComp[pathList[k]])
                        {
                            spillExitIdx = k;
                            break;
                        }
                    }

                    if (spillExitIdx > 0)
                    {
                        bool isTarn = verifiedSurface >= F45 || compCells.Count < 12;
                        for (int k = 0; k < compCells.Count; k++)
                        {
                            int ci = compCells[k];
                            hasLake[ci] = true;
                            lakeSurface[ci] = verifiedSurface;
                            lakeIsTarn[ci] = isTarn;
                        }

                        for (int k = spillExitIdx; k > 0; k--)
                            flowTo[pathList[k]] = pathList[k - 1];

                        int spillCell = pathList[spillExitIdx];
                        int lakeBfsStamp = ++stampId;
                        bfsQueue.Clear();
                        stamp[spillCell] = lakeBfsStamp;
                        bfsQueue.Enqueue(spillCell);
                        while (bfsQueue.Count > 0)
                        {
                            int c = bfsQueue.Dequeue();
                            int cx = c % GridSide;
                            int cz = c / GridSide;
                            for (int d = 0; d < 8; d++)
                            {
                                int nx = cx + Dx8[d];
                                int nz = cz + Dz8[d];
                                if ((uint)nx >= (uint)GridSide || (uint)nz >= (uint)GridSide) continue;
                                int ni = nz * GridSide + nx;
                                if (stamp[ni] == lakeBfsStamp || !inComp[ni]) continue;
                                stamp[ni] = lakeBfsStamp;
                                flowTo[ni] = c;
                                bfsQueue.Enqueue(ni);
                            }
                        }

                        formedLake = true;
                    }

                    for (int k = 0; k < compCells.Count; k++)
                        inComp[compCells[k]] = false;
                }

                if (!formedLake)
                    ReverseBreachPath(escapeTarget);
                continue;
            }

            // Oversized enclosed valley basin: form a bounded, rim-verified terminal lake if deep enough,
            // otherwise breach out through the lowest non-cycle drain candidate so NO stream ever dies on dry land.
            bool formedTerminal = false;
            if (hitCap && hasCapSurface)
            {
                Fraction targetSurf = capSurface.Min(seedRaw + FMaxTerminalValleyLakeDepth);
                if (targetSurf - seedRaw >= FMinQualifyingLakeDepth
                    && VerifyAndTrimBasin(seed, sx, sz, seedRaw, targetSurf, out Fraction verifiedSurface))
                {
                    bool isTarn = verifiedSurface >= F45 || compCells.Count < 12;
                    for (int k = 0; k < compCells.Count; k++)
                    {
                        int ci = compCells[k];
                        hasLake[ci] = true;
                        lakeSurface[ci] = verifiedSurface;
                        lakeIsTarn[ci] = isTarn;
                        flowTo[ci] = -1;
                    }
                    formedTerminal = true;
                }
            }

            if (!formedTerminal)
            {
                for (int k = 0; k < drainCandidates.Count; k++)
                {
                    int cand = drainCandidates[k];
                    if (!CreatesCycle(cand))
                    {
                        ReverseBreachPath(cand);
                        break;
                    }
                }
            }
        }

        // 3b. Guarantee zero remaining non-lake dry dead-end pits inside the core + 6-cell halo.
        int pitMin = Math.Max(2, ApronCells - 6);
        int pitMax = Math.Min(GridSide - 3, ApronCells + CoreCells + 6);
        for (int iz = pitMin; iz <= pitMax; iz++)
        {
            int row = iz * GridSide;
            for (int ix = pitMin; ix <= pitMax; ix++)
            {
                int seed = row + ix;
                if (flowTo[seed] >= 0 || hasLake[seed])
                    continue;

                stampId++;
                localHeap.Clear();
                stamp[seed] = stampId;
                parent[seed] = -1;
                localHeap.Push(seed, rawUm[seed]);
                int foundExit = -1;
                while (localHeap.Count > 0)
                {
                    int u = localHeap.Pop();
                    int ux = u % GridSide;
                    int uz = u / GridSide;
                    if (u != seed
                        && (flowTo[u] >= 0 || hasLake[u] || ux <= 1 || ux >= GridSide - 2 || uz <= 1 || uz >= GridSide - 2)
                        && !CreatesCycle(u))
                    {
                        foundExit = u;
                        break;
                    }
                    if (Math.Max(Math.Abs(ux - ix), Math.Abs(uz - iz)) > ApronCells - 3)
                        continue;
                    for (int d = 0; d < 8; d++)
                    {
                        int vx = ux + Dx8[d];
                        int vz = uz + Dz8[d];
                        if ((uint)vx >= (uint)GridSide || (uint)vz >= (uint)GridSide) continue;
                        int v = vz * GridSide + vx;
                        if (stamp[v] == stampId) continue;
                        stamp[v] = stampId;
                        parent[v] = u;
                        localHeap.Push(v, rawUm[v]);
                    }
                }
                if (foundExit >= 0)
                    ReverseBreachPath(foundExit);
            }
        }

        // 4. O(N) Kahn topological flow accumulation over flowTo[].
        var inDegree = new int[n];
        for (int i = 0; i < n; i++)
        {
            int dst = flowTo[i];
            if (dst >= 0)
                inDegree[dst]++;
        }

        var topoOrder = new int[n];
        int topoHead = 0;
        int topoTail = 0;
        for (int i = 0; i < n; i++)
        {
            if (inDegree[i] == 0)
                topoOrder[topoTail++] = i;
        }

        var discharge = new Fraction[n];
        for (int i = 0; i < n; i++)
        {
            if (rawUm[i] <= 85_000_000L)
            {
                discharge[i] = FBaseCellRunoff;
            }
            else
            {
                Fraction alpineRunoff = Fraction.One + F1_45 * SmoothStep(F85, F215, raw[i]);
                discharge[i] = FBaseCellRunoff * alpineRunoff;
            }
        }

        while (topoHead < topoTail)
        {
            int c = topoOrder[topoHead++];
            int dst = flowTo[c];
            if (dst >= 0)
            {
                discharge[dst] = discharge[dst] + discharge[c];
                if (--inDegree[dst] == 0)
                    topoOrder[topoTail++] = dst;
            }
        }

        // 5. Identify stream nodes across core + 3-cell halo, compute smooth deterministic node positions,
        // dominant upstream links, monotonic downhill water surfaces, and cumulative chain distances.
        var isStreamNode = new bool[n];
        int cMin = Math.Max(1, ApronCells - 3);
        int cMax = Math.Min(GridSide - 2, ApronCells + CoreCells + 3);
        for (int iz = cMin; iz <= cMax; iz++)
        {
            int row = iz * GridSide;
            for (int ix = cMin; ix <= cMax; ix++)
            {
                int c = row + ix;
                if (discharge[c] < FMinRillQ) continue;
                int dst = flowTo[c];
                if (dst < 0) continue;
                isStreamNode[c] = true;
                isStreamNode[dst] = true;
            }
        }

        var nodeX = new Fraction[n];
        var nodeZ = new Fraction[n];
        var nodeRaw = new Fraction[n];
        var nodeWaterY = new Fraction[n];
        var bestUpstream = new int[n];
        var bestUpstreamQ = new Fraction[n];
        var geomUpstream = new int[n];
        var geomUpstreamElev = new Fraction[n];
        var nodeChainDist = new Fraction[n];
        Array.Fill(bestUpstream, -1);
        Array.Fill(geomUpstream, -1);
        Array.Fill(geomUpstreamElev, FNegInf);

        // Compute deterministic node coordinates & initial water elevations in parallel.
        Parallel.For(0, GridSide, iz =>
        {
            Fraction wz = originZ + Fraction.Of(iz * CellSizeInt);
            int row = iz * GridSide;
            for (int ix = 0; ix < GridSide; ix++)
            {
                int idx = row + ix;
                if (!isStreamNode[idx]) continue;
                Fraction wx = originX + Fraction.Of(ix * CellSizeInt);
                if (hasLake[idx])
                {
                    nodeX[idx] = wx;
                    nodeZ[idx] = wz;
                    nodeRaw[idx] = raw[idx];
                    nodeWaterY[idx] = lakeSurface[idx];
                }
                else
                {
                    long gix = baseGx + ix;
                    long giz = baseGz + iz;
                    Fraction bestX = wx;
                    Fraction bestZ = wz;
                    Fraction bestRaw = raw[idx];

                    Fraction jx = (Hash01(gix, giz, _seed ^ 0x51A3) - F0_5) * F5_5;
                    Fraction jz = (Hash01(gix, giz, _seed ^ 0x2B97) - F0_5) * F5_5;
                    Fraction jRaw = SampleRawElevation(wx + jx, wz + jz);
                    if (jRaw <= bestRaw + F0_15)
                    {
                        bestX = wx + jx;
                        bestZ = wz + jz;
                        bestRaw = jRaw;
                    }

                    nodeX[idx] = bestX;
                    nodeZ[idx] = bestZ;
                    nodeRaw[idx] = bestRaw;

                    // Deterministic freeboard from Q (clamped tightly to [0.18, 0.36] so minor seam Q variance < 0.04 m).
                    Fraction estDepth = (F0_14 * discharge[idx].LimitTo(FMinRillQ, FMaxElev).Pow(F0_36)).LimitTo(F0_06, F0_90);
                    Fraction freeboard = BankFreeboardM(estDepth);
                    nodeWaterY[idx] = (bestRaw - freeboard).LimitTo(F0_55, FMaxElev);
                }
            }
        });

        // Topological forward pass: dominant upstream links + strict monotonic downhill nodeWaterY.
        for (int p = 0; p < topoTail; p++)
        {
            int c = topoOrder[p];
            if (!isStreamNode[c]) continue;
            int dst = flowTo[c];
            if (dst < 0 || !isStreamNode[dst]) continue;

            bool aLake = hasLake[c];
            bool bLake = hasLake[dst];

            if (!aLake)
            {
                if (discharge[c] > bestUpstreamQ[dst])
                {
                    bestUpstreamQ[dst] = discharge[c];
                    bestUpstream[dst] = c;
                }
                // Pure-geometry upstream choice (highest raw elevation among direct flowTo neighbors)
                // so Hermite tangents are 100% invariant to discharge across macro-tile boundaries.
                if (raw[c] > geomUpstreamElev[dst])
                {
                    geomUpstreamElev[dst] = raw[c];
                    geomUpstream[dst] = c;
                }
            }

            if (!bLake)
            {
                Fraction maxDown = nodeWaterY[c] - F0_02;
                if (nodeWaterY[dst] > maxDown)
                {
                    Fraction floorBound = nodeRaw[dst] - F1_05;
                    nodeWaterY[dst] = maxDown.Max(floorBound).LimitTo(F0_55, FMaxElev);
                }
            }
        }

        // Reverse smoothing pass: ensure upstream nodes stay >= downstream without floating above raw terrain.
        for (int p = topoTail - 1; p >= 0; p--)
        {
            int c = topoOrder[p];
            if (!isStreamNode[c] || hasLake[c]) continue;
            int dst = flowTo[c];
            if (dst < 0 || !isStreamNode[dst]) continue;
            if (nodeWaterY[c] < nodeWaterY[dst] + F0_01)
            {
                Fraction lifted = nodeWaterY[dst] + F0_01;
                nodeWaterY[c] = lifted.Min(nodeRaw[c] + F0_16);
            }
        }

        // Cumulative chain distance from headwaters / lake outlets along dominant stems.
        for (int p = 0; p < topoTail; p++)
        {
            int c = topoOrder[p];
            if (!isStreamNode[c]) continue;
            if (hasLake[c])
            {
                nodeChainDist[c] = Fraction.Zero;
                continue;
            }
            int up = bestUpstream[c];
            if (up >= 0 && !hasLake[up])
            {
                Fraction ddx = nodeX[c] - nodeX[up];
                Fraction ddz = nodeZ[c] - nodeZ[up];
                nodeChainDist[c] = nodeChainDist[up] + (ddx * ddx + ddz * ddz).Sqrt();
            }
            else
            {
                nodeChainDist[c] = Fraction.Zero;
            }
        }

        // 6. Subdivide every active stream link into smooth <= 8.0 m terrain-hugging Hermite sub-segments
        // in parallel across rows, with adaptive concave chord refinement and lake shoreline trimming.
        int rowSpan = cMax - cMin + 1;
        var cellSegments = new List<StreamSegment>?[n];

        Parallel.For(0, rowSpan, rIdx =>
        {
            int iz = cMin + rIdx;
            int row = iz * GridSide;
            var ptX = new Fraction[13];
            var ptZ = new Fraction[13];
            var ptRaw = new Fraction[13];
            var ptWaterY = new Fraction[13];
            var ptInLake = new bool[13];

            for (int ix = cMin; ix <= cMax; ix++)
            {
                int c = row + ix;
                Fraction qA = discharge[c];
                if (qA < FMinRillQ)
                    continue;
                int dst = flowTo[c];
                if (dst < 0)
                    continue;

                bool aLake = hasLake[c];
                bool bLake = hasLake[dst];
                if (aLake && bLake)
                    continue;

                // Quick neighborhood lake check so the ~95% of links far from any lake skip quad checks completely.
                bool linkNearLake = aLake || bLake;
                if (!linkNearLake)
                {
                    int dxDst = dst % GridSide;
                    int dzDst = dst / GridSide;
                    for (int d = 0; d < 8; d++)
                    {
                        int n1x = ix + Dx8[d], n1z = iz + Dz8[d];
                        if ((uint)n1x < (uint)GridSide && (uint)n1z < (uint)GridSide && hasLake[n1z * GridSide + n1x])
                        {
                            linkNearLake = true;
                            break;
                        }
                        int n2x = dxDst + Dx8[d], n2z = dzDst + Dz8[d];
                        if ((uint)n2x < (uint)GridSide && (uint)n2z < (uint)GridSide && hasLake[n2z * GridSide + n2x])
                        {
                            linkNearLake = true;
                            break;
                        }
                    }
                }

                Fraction qB = qA > discharge[dst] ? qA : discharge[dst];
                Fraction ax = nodeX[c];
                Fraction az = nodeZ[c];
                Fraction bx = nodeX[dst];
                Fraction bz = nodeZ[dst];
                Fraction segDx = bx - ax;
                Fraction segDz = bz - az;
                Fraction segLen = (segDx * segDx + segDz * segDz).Sqrt();
                if (segLen < Fraction.One)
                    continue;

                Fraction rawA = nodeRaw[c];
                Fraction rawB = nodeRaw[dst];
                Fraction aWater = nodeWaterY[c];
                Fraction bWater = nodeWaterY[dst];
                if (!aLake && aWater > rawA + F0_16)
                    aWater = rawA + F0_16;
                if (!bLake && bWater > rawB + F0_16)
                    bWater = rawB + F0_16;
                if (bWater > aWater)
                {
                    if (!aLake)
                        aWater = bWater.Min(rawA + F0_16);
                    if (bWater > aWater)
                        bWater = aWater;
                }

                // Pure-geometry Hermite tangents (identical across macro-tile seams!).
                ComputeNodeTangent(c, dst, geomUpstream[c], flowTo[c], nodeX, nodeZ, segDx / segLen, segDz / segLen, out Fraction tax, out Fraction taz);
                ComputeNodeTangent(dst, flowTo[dst], geomUpstream[dst], flowTo[dst], nodeX, nodeZ, segDx / segLen, segDz / segLen, out Fraction tbx, out Fraction tbz);
                Fraction tangentScale = segLen * F0_40;

                Fraction totalDrop = (aWater - bWater).Abs();
                int subCount;
                if (aLake ^ bLake)
                {
                    // Fine ~3.0–3.8 m spacing on shoreline-crossing links so we trim cleanly at the shore
                    // and keep at most one gentle ~2–4 m shoreline transition sub-segment.
                    subCount = Math.Clamp((segLen / F3_5).CeilingToInt(), 6, 10);
                }
                else
                {
                    subCount = Math.Clamp((segLen / F7_4).CeilingToInt(), 3, 6);
                    if (totalDrop > F4_5 && subCount < 6)
                        subCount = 6;
                }

                ptX[0] = ax;
                ptZ[0] = az;
                ptRaw[0] = rawA;
                ptWaterY[0] = aWater;
                ptX[subCount] = bx;
                ptZ[subCount] = bz;
                ptRaw[subCount] = rawB;
                ptWaterY[subCount] = bWater;

                Fraction basePerpX = -segDz / segLen;
                Fraction basePerpZ = segDx / segLen;
                Fraction invSub = Fraction.One / Fraction.Of(subCount);
                Fraction u = Fraction.Zero;

                for (int k = 1; k < subCount; k++)
                {
                    u = u + invSub;
                    Fraction u2 = u * u;
                    Fraction u3 = u2 * u;
                    Fraction h00 = F2 * u3 - F3 * u2 + Fraction.One;
                    Fraction h10 = u3 - F2 * u2 + u;
                    Fraction h01 = -F2 * u3 + F3 * u2;
                    Fraction h11 = u3 - u2;

                    Fraction hx = h00 * ax + h10 * (tax * tangentScale) + h01 * bx + h11 * (tbx * tangentScale);
                    Fraction hz = h00 * az + h10 * (taz * tangentScale) + h01 * bz + h11 * (tbz * tangentScale);
                    // Pure raw-terrain linear target so trough selection is 100% invariant to discharge across seams.
                    Fraction rawLinear = rawA + (rawB - rawA) * u;

                    Fraction bestPx = hx;
                    Fraction bestPz = hz;
                    Fraction bestPRaw = SampleRawElevation(hx, hz);
                    Fraction bestScore = TroughFitScore(bestPRaw, rawLinear, Fraction.Zero);
                    if (bestScore > F0_15)
                    {
                        for (int oi = 1; oi < TroughOffsets.Length; oi++)
                        {
                            Fraction off = TroughOffsets[oi];
                            Fraction cxCand = hx + basePerpX * off;
                            Fraction czCand = hz + basePerpZ * off;
                            Fraction rCand = SampleRawElevation(cxCand, czCand);
                            Fraction score = TroughFitScore(rCand, rawLinear, off);
                            if (score < bestScore)
                            {
                                bestScore = score;
                                bestPx = cxCand;
                                bestPz = czCand;
                                bestPRaw = rCand;
                            }
                        }
                        if (bestScore > F0_75)
                        {
                            for (int oi = 0; oi < WideTroughOffsets.Length; oi++)
                            {
                                Fraction off = WideTroughOffsets[oi];
                                Fraction cxCand = hx + basePerpX * off;
                                Fraction czCand = hz + basePerpZ * off;
                                Fraction rCand = SampleRawElevation(cxCand, czCand);
                                Fraction score = TroughFitScore(rCand, rawLinear, off);
                                if (score < bestScore)
                                {
                                    bestScore = score;
                                    bestPx = cxCand;
                                    bestPz = czCand;
                                    bestPRaw = rCand;
                                }
                            }
                        }
                    }

                    ptX[k] = bestPx;
                    ptZ[k] = bestPz;
                    ptRaw[k] = bestPRaw;
                }

                // Classify which knots sit inside a standing lake basin so lake interiors are trimmed cleanly
                // and dry/shoreline knots strictly obey waterY <= raw + 0.16 without lifting into mid-air.
                if (linkNearLake)
                {
                    for (int k = 0; k <= subCount; k++)
                    {
                        bool inStandingLake = TryGetLakeSurfaceInQuad(
                            raw, lakeSurface, hasLake, null, originX, originZ,
                            ptX[k], ptZ[k], out Fraction quadLakeY, out _)
                            && ptRaw[k] < quadLakeY;
                        ptInLake[k] = inStandingLake;
                        if (inStandingLake)
                            ptWaterY[k] = quadLakeY;
                    }
                }
                else
                {
                    for (int k = 0; k <= subCount; k++)
                        ptInLake[k] = false;
                }

                Fraction estMidDepth = (F0_14 * ((qA + qB) * F0_5).Pow(F0_36)).LimitTo(F0_06, F0_90);
                Fraction linkFreeboard = BankFreeboardM(estMidDepth);

                for (int k = 1; k < subCount; k++)
                {
                    if (ptInLake[k])
                        continue;

                    Fraction maxGround = ptRaw[k] + F0_16;
                    Fraction natWater = (ptRaw[k] - linkFreeboard).LimitTo(F0_55, FMaxElev);
                    Fraction hi = (ptWaterY[k - 1] - F0_005).Min(maxGround);
                    Fraction lo = bWater + F0_005 * Fraction.Of(subCount - k);
                    Fraction wy = hi >= lo ? natWater.LimitTo(lo, hi) : hi;
                    ptWaterY[k] = wy.LimitTo(F0_55, FMaxElev);
                }

                // For lake inlets (!aLake && bLake), ensure the last dry bank knot meets the lake surface
                // smoothly from above (within <= raw + 0.16) so the shoreline transition runs downhill into the lake.
                if (!aLake && bLake)
                {
                    Fraction targetLakeY = lakeSurface[dst];
                    for (int k = subCount - 1; k >= 0; k--)
                    {
                        if (!ptInLake[k])
                        {
                            if (ptWaterY[k] < targetLakeY)
                                ptWaterY[k] = targetLakeY.Min(ptRaw[k] + F0_16);
                            break;
                        }
                    }
                }

                // Strict monotonic downhill pass across every knot (StartWaterY >= EndWaterY),
                // lowering downstream knots rather than lifting upstream knots above terrain.
                for (int k = 1; k <= subCount; k++)
                {
                    if (ptWaterY[k] > ptWaterY[k - 1])
                        ptWaterY[k] = ptWaterY[k - 1];
                }

                var linkSegs = new List<StreamSegment>(subCount + 2);
                Fraction chainCursor = aLake ? Fraction.Zero : nodeChainDist[c];
                Fraction fracK = Fraction.Zero;
                for (int k = 0; k < subCount; k++)
                {
                    Fraction x0 = ptX[k];
                    Fraction z0 = ptZ[k];
                    Fraction r0 = ptRaw[k];
                    Fraction y0 = ptWaterY[k];
                    bool inL0 = ptInLake[k];

                    Fraction x1 = ptX[k + 1];
                    Fraction z1 = ptZ[k + 1];
                    Fraction r1 = ptRaw[k + 1];
                    Fraction y1 = ptWaterY[k + 1];
                    bool inL1 = ptInLake[k + 1];

                    Fraction nextFracK = fracK + invSub;
                    Fraction subLen = ((x1 - x0) * (x1 - x0) + (z1 - z0) * (z1 - z0)).Sqrt();
                    if (subLen < F0_25)
                    {
                        fracK = nextFracK;
                        continue;
                    }

                    Fraction q0 = qA + (qB - qA) * fracK;
                    Fraction q1 = qA + (qB - qA) * nextFracK;
                    Fraction nextChain = chainCursor + subLen;

                    // Skip sub-segments whose BOTH endpoints sit inside a standing lake basin (prevents z-fighting
                    // with lake meshes while preserving one ~2–4 m shoreline transition entering/exiting the lake).
                    if (inL0 && inL1)
                    {
                        chainCursor = nextChain;
                        fracK = nextFracK;
                        continue;
                    }

                    EmitTerrainHuggingSubSegment(
                        linkSegs,
                        raw, lakeSurface, hasLake, originX, originZ, linkNearLake,
                        x0, z0, r0, y0, q0, inL0, chainCursor,
                        x1, z1, r1, ref y1, q1, inL1, nextChain,
                        depth: 0);

                    // If concave chord subdivision lowered y1, propagate monotonically to remaining knots on this link.
                    if (y1 < ptWaterY[k + 1])
                    {
                        ptWaterY[k + 1] = y1;
                        for (int j = k + 2; j <= subCount; j++)
                        {
                            if (ptWaterY[j] > ptWaterY[j - 1])
                                ptWaterY[j] = ptWaterY[j - 1];
                        }
                    }

                    chainCursor = nextChain;
                    fracK = nextFracK;
                }

                if (linkSegs.Count > 0)
                    cellSegments[c] = linkSegs;
            }
        });

        // 6b. Topological water-surface continuity pass: if a mid-link gully lowered a link's exit water elevation
        // below nodeWaterY[dst], propagate that downward smoothly into outgoing segments and align incoming
        // tributary exits so consecutive reaches connect smoothly without floating ribbons or uphill runs.
        var resolvedNodeY = new Fraction[n];
        for (int i = 0; i < n; i++)
            resolvedNodeY[i] = nodeWaterY[i];

        for (int p = 0; p < topoTail; p++)
        {
            int c = topoOrder[p];
            List<StreamSegment>? linkSegs = cellSegments[c];
            if (linkSegs == null || linkSegs.Count == 0)
                continue;

            int dst = flowTo[c];
            if (!hasLake[c] && resolvedNodeY[c] < linkSegs[0].AWaterY
                && (linkSegs[0].AWaterY - resolvedNodeY[c]) <= F1_10)
            {
                Fraction capY = resolvedNodeY[c];
                for (int i = 0; i < linkSegs.Count; i++)
                {
                    StreamSegment s = linkSegs[i];
                    if (s.AWaterY <= capY || (s.AWaterY - capY) > F1_10)
                        break;
                    Fraction newA = capY;
                    Fraction newB = s.BWaterY < newA ? s.BWaterY : newA;
                    linkSegs[i] = s.WithWaterY(newA, newB);
                    capY = newB;
                }
            }

            if (dst >= 0 && !hasLake[dst])
            {
                Fraction endY = linkSegs[linkSegs.Count - 1].BWaterY;
                if (endY < resolvedNodeY[dst])
                {
                    Fraction floorY = (nodeRaw[dst] - F1_35).LimitTo(F0_55, FMaxElev);
                    Fraction clampedEnd = endY > floorY ? endY : floorY;
                    if (clampedEnd < resolvedNodeY[dst])
                        resolvedNodeY[dst] = clampedEnd;
                }
            }
        }

        // Align tributary terminal endpoints down to the resolved confluence water level (strictly downward only).
        for (int p = 0; p < topoTail; p++)
        {
            int c = topoOrder[p];
            List<StreamSegment>? linkSegs = cellSegments[c];
            if (linkSegs == null || linkSegs.Count == 0)
                continue;
            int dst = flowTo[c];
            if (dst < 0 || hasLake[dst])
                continue;
            int lastIdx = linkSegs.Count - 1;
            StreamSegment last = linkSegs[lastIdx];
            Fraction targetY = resolvedNodeY[dst];
            if (last.BWaterY > targetY && last.AWaterY >= targetY && (last.BWaterY - targetY) <= F1_10)
                linkSegs[lastIdx] = last.WithWaterY(last.AWaterY, targetY);
        }

        // Index all generated segments into 64 m spatial buckets with deterministic sequential SegIds.
        var bucketLists = new List<StreamSegment>?[BucketCount * BucketCount];
        int nextSegId = 1;
        for (int iz = cMin; iz <= cMax; iz++)
        {
            int row = iz * GridSide;
            for (int ix = cMin; ix <= cMax; ix++)
            {
                List<StreamSegment>? linkSegs = cellSegments[row + ix];
                if (linkSegs == null) continue;
                for (int i = 0; i < linkSegs.Count; i++)
                {
                    StreamSegment seg = linkSegs[i].WithSegId(nextSegId++);
                    IndexSegmentIntoBuckets(bucketLists, coreMinX, coreMinZ, in seg);
                }
            }
        }

        var buckets = new StreamSegment[]?[BucketCount * BucketCount];
        for (int i = 0; i < bucketLists.Length; i++)
        {
            if (bucketLists[i] != null)
                buckets[i] = bucketLists[i]!.ToArray();
        }

        return new HydrologyTile(originX, originZ, raw, lakeSurface, hasLake, lakeIsTarn, buckets);
    }

    private void EmitTerrainHuggingSubSegment(
        List<StreamSegment> dest,
        Fraction[] tileRaw, Fraction[] tileLakeSurface, bool[] tileHasLake,
        Fraction originX, Fraction originZ, bool linkNearLake,
        Fraction x0, Fraction z0, Fraction raw0, Fraction y0, Fraction q0, bool inLake0, Fraction ch0,
        Fraction x1, Fraction z1, Fraction raw1, ref Fraction y1, Fraction q1, bool inLake1, Fraction ch1,
        int depth)
    {
        if (inLake0 && inLake1)
            return;

        Fraction dx = x1 - x0;
        Fraction dz = z1 - z0;
        Fraction len = (dx * dx + dz * dz).Sqrt();
        if (len < F0_25)
            return;

        Fraction mx = (x0 + x1) * F0_5;
        Fraction mz = (z0 + z1) * F0_5;
        Fraction myLinear = (y0 + y1) * F0_5;
        Fraction rawMid = SampleRawElevation(mx, mz);
        bool inLakeMid = false;
        Fraction midLakeY = Fraction.Zero;
        if (linkNearLake)
        {
            inLakeMid = TryGetLakeSurfaceInQuad(
                tileRaw, tileLakeSurface, tileHasLake, null, originX, originZ,
                mx, mz, out midLakeY, out _)
                && rawMid < midLakeY;
        }

        bool tooLong = len > FMaxSubSegmentLength;
        bool concaveSag = !inLakeMid && (myLinear - rawMid > FMaxChordSag);

        if ((tooLong || concaveSag) && depth < 5 && len >= F0_60)
        {
            Fraction ym;
            if (inLakeMid)
            {
                ym = midLakeY.Min(y0);
            }
            else
            {
                Fraction maxMidGround = rawMid + F0_16;
                ym = myLinear.Min(maxMidGround).Min(y0).LimitTo(F0_55, FMaxElev);
            }

            if (ym < y1)
                y1 = ym;

            Fraction qMid = (q0 + q1) * F0_5;
            Fraction chMid = (ch0 + ch1) * F0_5;

            EmitTerrainHuggingSubSegment(
                dest,
                tileRaw, tileLakeSurface, tileHasLake, originX, originZ, linkNearLake,
                x0, z0, raw0, y0, q0, inLake0, ch0,
                mx, mz, rawMid, ref ym, qMid, inLakeMid, chMid,
                depth + 1);

            if (ym < y1)
                y1 = ym;

            EmitTerrainHuggingSubSegment(
                dest,
                tileRaw, tileLakeSurface, tileHasLake, originX, originZ, linkNearLake,
                mx, mz, rawMid, ym, qMid, inLakeMid, chMid,
                x1, z1, raw1, ref y1, q1, inLake1, ch1,
                depth + 1);
            return;
        }

        if (y1 > y0)
            y1 = y0;

        // Final micro-cliff leaf guard: ensure midpoint never floats > 0.30 m above raw terrain even on vertical ledges.
        if (!inLakeMid && ((y0 + y1) * F0_5 - rawMid) > F0_30)
        {
            Fraction targetSum = (rawMid + F0_25) * F2;
            Fraction cappedY1 = (targetSum - y0).LimitTo(F0_55, y0);
            if (cappedY1 < y1)
                y1 = cappedY1;
        }

        dest.Add(BuildStreamSegment(0, x0, z0, y0, q0, x1, z1, y1, q1, ch0, ch1));
    }

    private static Fraction TroughFitScore(Fraction rawElev, Fraction rawLinear, Fraction offsetMeters)
    {
        Fraction dropBelow = (rawLinear - rawElev).LimitTo(Fraction.Zero, FMaxElev);
        Fraction riseAbove = (rawElev - rawLinear).LimitTo(Fraction.Zero, FMaxElev);
        // Gently prefer natural valley troughs slightly below or at the chord while avoiding steep cliffs or high ridges.
        Fraction excessDrop = (dropBelow - F0_65).LimitTo(Fraction.Zero, FMaxElev);
        Fraction excessRise = (riseAbove - F0_45).LimitTo(Fraction.Zero, FMaxElev);
        return excessDrop * F3_5 + excessRise * F3 + riseAbove * F0_40 + offsetMeters.Abs() * F0_04;
    }

    private static void ComputeNodeTangent(
        int node,
        int fallbackNext,
        int upstream,
        int downstream,
        Fraction[] nodeX,
        Fraction[] nodeZ,
        Fraction fallbackDx,
        Fraction fallbackDz,
        out Fraction tx,
        out Fraction tz)
    {
        Fraction vx = Fraction.Zero;
        Fraction vz = Fraction.Zero;
        if (upstream >= 0)
        {
            Fraction dx = nodeX[node] - nodeX[upstream];
            Fraction dz = nodeZ[node] - nodeZ[upstream];
            Fraction l = (dx * dx + dz * dz).Sqrt();
            if (l > F1e_4) { vx = vx + dx / l; vz = vz + dz / l; }
        }
        int next = downstream >= 0 ? downstream : fallbackNext;
        if (next >= 0 && next != node)
        {
            Fraction dx = nodeX[next] - nodeX[node];
            Fraction dz = nodeZ[next] - nodeZ[node];
            Fraction l = (dx * dx + dz * dz).Sqrt();
            if (l > F1e_4) { vx = vx + dx / l; vz = vz + dz / l; }
        }
        Fraction vl = (vx * vx + vz * vz).Sqrt();
        if (vl > F1e_4)
        {
            tx = vx / vl;
            tz = vz / vl;
        }
        else
        {
            tx = fallbackDx;
            tz = fallbackDz;
        }
    }

    private static StreamSegment BuildStreamSegment(
        int segId,
        Fraction ax, Fraction az, Fraction aWaterY, Fraction aQ,
        Fraction bx, Fraction bz, Fraction bWaterY, Fraction bQ,
        Fraction startChainDistM, Fraction endChainDistM)
    {
        Fraction dx = bx - ax;
        Fraction dz = bz - az;
        Fraction len = (dx * dx + dz * dz).Sqrt();
        Fraction slope = len > F0_25 ? ((aWaterY - bWaterY) / len).LimitTo(F0_0015, FMaxElev) : F0_0015;
        Fraction midQ = ((aQ + bQ) * F0_5).LimitTo(F0_005, FMaxElev);

        SolveOpenChannelHydraulics(
            DischargeM3PerSec.M3PerSec(midQ), ChannelSlope.Ratio(slope),
            out Meter midW, out Meter midD, out _, out SpeedMps speedU, out _, out FroudeNumber froudeU);

        Fraction wMid = midW.Meters();
        Fraction dMid = midD.Meters();
        Fraction r0 = aQ.LimitTo(F0_005, FMaxElev) / midQ;
        Fraction r1 = bQ.LimitTo(F0_005, FMaxElev) / midQ;
        Fraction aWidth = (wMid * r0.Sqrt()).LimitTo(F0_35, F20);
        Fraction bWidth = (wMid * r1.Sqrt()).LimitTo(F0_35, F20);
        Fraction aMeanDepth = (dMid * r0.Pow(F0_38)).LimitTo(F0_010, F3_5);
        Fraction bMeanDepth = (dMid * r1.Pow(F0_38)).LimitTo(F0_010, F3_5);
        Fraction maxHalfW = aWidth.Max(bWidth) * F0_5;

        return new StreamSegment(
            segId,
            ax, az, aWaterY, aQ, aWidth, aMeanDepth,
            bx, bz, bWaterY, bQ, bWidth, bMeanDepth,
            startChainDistM, endChainDistM,
            maxHalfW, slope,
            speedU.Mps(),
            froudeU.Number());
    }

    private static void IndexSegmentIntoBuckets(
        List<StreamSegment>?[] buckets, Fraction coreMinX, Fraction coreMinZ, in StreamSegment seg)
    {
        Fraction pad = seg.MaxHalfWidthM * F2_35 + F2_4;
        Fraction minX = seg.Ax.Min(seg.Bx) - pad;
        Fraction maxX = seg.Ax.Max(seg.Bx) + pad;
        Fraction minZ = seg.Az.Min(seg.Bz) - pad;
        Fraction maxZ = seg.Az.Max(seg.Bz) + pad;

        int bx0 = Math.Max(0, ((minX - coreMinX) / FBucketSize).FloorToInt());
        int bx1 = Math.Min(BucketCount - 1, ((maxX - coreMinX) / FBucketSize).FloorToInt());
        int bz0 = Math.Max(0, ((minZ - coreMinZ) / FBucketSize).FloorToInt());
        int bz1 = Math.Min(BucketCount - 1, ((maxZ - coreMinZ) / FBucketSize).FloorToInt());

        for (int iz = bz0; iz <= bz1; iz++)
        {
            int row = iz * BucketCount;
            for (int ix = bx0; ix <= bx1; ix++)
            {
                int idx = row + ix;
                var list = buckets[idx];
                if (list == null)
                {
                    list = new List<StreamSegment>(4);
                    buckets[idx] = list;
                }
                list.Add(seg);
            }
        }
    }

    private static Fraction SmoothStep(Fraction edge0, Fraction edge1, Fraction x)
    {
        Fraction t = ((x - edge0) / (edge1 - edge0)).Limit01();
        return t * t * (F3 - F2 * t);
    }

    private static Fraction Hash01(long x, long z, int seed)
    {
        unchecked
        {
            ulong h = (ulong)x * 0x9E3779B97F4A7C15UL
                ^ (ulong)z * 0xBF58476D1CE4E5B9UL
                ^ (ulong)(uint)seed * 0x94D049BB133111EBUL;
            h ^= h >> 30;
            h *= 0xBF58476D1CE4E5B9UL;
            h ^= h >> 27;
            h *= 0x94D049BB133111EBUL;
            h ^= h >> 31;
            return Fraction.Of((h >> 11) * HashScaleDouble);
        }
    }

    private readonly struct StreamSegment
    {
        public readonly int SegId;
        public readonly Fraction Ax;
        public readonly Fraction Az;
        public readonly Fraction AWaterY;
        public readonly Fraction AQ;
        public readonly Fraction AWidthM;
        public readonly Fraction AMeanDepthM;
        public readonly Fraction Bx;
        public readonly Fraction Bz;
        public readonly Fraction BWaterY;
        public readonly Fraction BQ;
        public readonly Fraction BWidthM;
        public readonly Fraction BMeanDepthM;
        public readonly Fraction StartChainDistM;
        public readonly Fraction EndChainDistM;
        public readonly Fraction MaxHalfWidthM;
        public readonly Fraction Slope;
        public readonly Fraction SpeedMps;
        public readonly Fraction Froude;

        public StreamSegment(
            int segId,
            Fraction ax, Fraction az, Fraction aWaterY, Fraction aQ, Fraction aWidthM, Fraction aMeanDepthM,
            Fraction bx, Fraction bz, Fraction bWaterY, Fraction bQ, Fraction bWidthM, Fraction bMeanDepthM,
            Fraction startChainDistM, Fraction endChainDistM,
            Fraction maxHalfWidthM, Fraction slope, Fraction speedMps, Fraction froude)
        {
            SegId = segId;
            Ax = ax; Az = az; AWaterY = aWaterY; AQ = aQ; AWidthM = aWidthM; AMeanDepthM = aMeanDepthM;
            Bx = bx; Bz = bz; BWaterY = bWaterY; BQ = bQ; BWidthM = bWidthM; BMeanDepthM = bMeanDepthM;
            StartChainDistM = startChainDistM;
            EndChainDistM = endChainDistM;
            MaxHalfWidthM = maxHalfWidthM;
            Slope = slope;
            SpeedMps = speedMps;
            Froude = froude;
        }

        public StreamSegment WithSegId(int segId)
            => new StreamSegment(
                segId,
                Ax, Az, AWaterY, AQ, AWidthM, AMeanDepthM,
                Bx, Bz, BWaterY, BQ, BWidthM, BMeanDepthM,
                StartChainDistM, EndChainDistM,
                MaxHalfWidthM, Slope, SpeedMps, Froude);

        public StreamSegment WithWaterY(Fraction aWaterY, Fraction bWaterY)
            => new StreamSegment(
                SegId,
                Ax, Az, aWaterY, AQ, AWidthM, AMeanDepthM,
                Bx, Bz, bWaterY, BQ, BWidthM, BMeanDepthM,
                StartChainDistM, EndChainDistM,
                MaxHalfWidthM, Slope, SpeedMps, Froude);
    }

    private sealed class HydrologyTile
    {
        public readonly Fraction OriginX;
        public readonly Fraction OriginZ;
        public readonly Fraction[] RawElev;
        public readonly Fraction[] LakeSurface;
        public readonly bool[] HasLake;
        public readonly bool[] LakeIsTarn;
        public readonly StreamSegment[]?[] Buckets;

        public HydrologyTile(
            Fraction originX, Fraction originZ,
            Fraction[] rawElev, Fraction[] lakeSurface, bool[] hasLake, bool[] lakeIsTarn,
            StreamSegment[]?[] buckets)
        {
            OriginX = originX;
            OriginZ = originZ;
            RawElev = rawElev;
            LakeSurface = lakeSurface;
            HasLake = hasLake;
            LakeIsTarn = lakeIsTarn;
            Buckets = buckets;
        }
    }

    /// <summary>Zero-allocation binary min-heap for netstandard2.1 basin &amp; breach search.</summary>
    private sealed class MinHeap
    {
        private int[] _cells;
        private long[] _keys;
        public int Count { get; private set; }

        public MinHeap(int capacity)
        {
            _cells = new int[capacity];
            _keys = new long[capacity];
        }

        public void Clear() => Count = 0;

        public void Push(int cell, long key)
        {
            if (Count == _cells.Length)
            {
                int newCap = _cells.Length * 2;
                Array.Resize(ref _cells, newCap);
                Array.Resize(ref _keys, newCap);
            }
            int i = Count++;
            _cells[i] = cell;
            _keys[i] = key;
            while (i > 0)
            {
                int parent = (i - 1) >> 1;
                if (_keys[parent] <= _keys[i]) break;
                (_cells[parent], _cells[i]) = (_cells[i], _cells[parent]);
                (_keys[parent], _keys[i]) = (_keys[i], _keys[parent]);
                i = parent;
            }
        }

        public int Pop()
        {
            int top = _cells[0];
            int last = --Count;
            if (last > 0)
            {
                _cells[0] = _cells[last];
                _keys[0] = _keys[last];
                int i = 0;
                while (true)
                {
                    int left = (i << 1) + 1;
                    if (left >= last) break;
                    int right = left + 1;
                    int smallest = (right < last && _keys[right] < _keys[left]) ? right : left;
                    if (_keys[i] <= _keys[smallest]) break;
                    (_cells[i], _cells[smallest]) = (_cells[smallest], _cells[i]);
                    (_keys[i], _keys[smallest]) = (_keys[smallest], _keys[i]);
                    i = smallest;
                }
            }
            return top;
        }
    }
}
