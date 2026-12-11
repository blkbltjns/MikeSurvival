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
/// Geology-first lazy macro-tile hydrology solver over an unbounded terrain heightfield.
/// Solves 3,072 m × 3,072 m core tiles on a 24 m world-aligned lattice with a 768 m (32-cell) overlap
/// apron on every side using an exact depression hierarchy and steady-state Fill–Spill–Merge water balance
/// (Barnes, Callaghan &amp; Wickert 2020, 2021; Winter 1999; Rosenberry et al. 2015; Farnsworth et al. 1982).
/// Every depression fills strictly to its verified continuous spill saddle (or seepage-evaporation
/// equilibrium) and spills cleanly downhill without artificial radius, depth, or climb caps. Active
/// stream reaches initiate by slope-area threshold (Montgomery &amp; Dietrich 1988, 1992) and solve
/// closed-form mountain open-channel hydraulics (Hey &amp; Thorne 1986; Rickenmann &amp; Recking 2011; Chow 1959).
/// </summary>
public sealed class HydrologyField
{
    private const int CellSizeInt = 24;
    private const int CoreCells = 128;                       // 128 * 24 m = 3,072 m core tile
    private const int ApronCells = 32;                       // 32 * 24 m = 768 m overlap apron per side
    private const int GridSide = CoreCells + ApronCells * 2; // 192 × 192 = 36,864 cells
    private const int BucketSizeInt = 64;
    private const int BucketCount = CoreCells * CellSizeInt / BucketSizeInt; // 48 × 48

    // Shared typed Fraction constants (zero bare doubles in model math).
    private static readonly Fraction FCellSize = Fraction.Of(24.0);
    private static readonly Fraction FCellAreaM2 = Fraction.Of(CellSizeInt * CellSizeInt); // 576 m^2
    private static readonly Fraction FTileSpan = Fraction.Of(CoreCells * 24.0);            // 3,072 m
    private static readonly Fraction FHalfTileSpan = Fraction.Of(CoreCells * 12.0);        // 1,536 m
    private static readonly Fraction FBucketSize = Fraction.Of(64.0);

    // Published Colorado Front Range snowmelt runoff yield (Caine 1996; Green Lakes Valley LTER):
    // 450 L/s/km^2 (~38.9 mm/day) lower subalpine peak snowmelt scaling to 1,040 L/s/km^2 (90 mm/day)
    // in high-alpine snowmelt catchments above 85–215 m.
    private static readonly Fraction FBaseCellRunoff = Fraction.Of(450.0 * 1e-9 * CellSizeInt * CellSizeInt);
    private static readonly Fraction FAlpineRunoffGain = Fraction.Of((1040.0 - 450.0) / 450.0);

    // Published steady-state open-water lake loss (Rosenberry et al. 2015 median lakebed infiltration
    // 0.006 m/day + Farnsworth et al. 1982 NOAA NWS 33 Rocky Mountain lake evaporation 0.005 m/day = 0.011 m/day).
    private static readonly Fraction FLakeLossM3PerSecPerCell = Fraction.Of((0.011 / 86400.0) * CellSizeInt * CellSizeInt);

    // Montgomery & Dietrich (1988, Nature 336, 232-234) channel-head initiation threshold A * S^2 >= 1,000 m^2,
    // plus saturation-zone valley perennial flow threshold (0.022 m^3/s) and stream-order display thresholds.
    private static readonly Fraction FChannelInitAS2 = Fraction.Of(1000.0);
    private static readonly Fraction FMinRillQ = Fraction.Of(0.022);
    private static readonly Fraction FMinCreekQ = Fraction.Of(0.10);
    private static readonly Fraction FMinRiverQ = Fraction.Of(0.65);

    private static readonly Fraction FRimContainmentMargin = Fraction.Of(0.18);
    // Minimum resolvable incised alluvial bed half-width (1.30 m full channel trough) so 1 m terrain
    // meshes resolve a continuous smooth channel without sub-Nyquist jagged ridges [D].
    internal static readonly Fraction MinResolvableBedHalfWidthFraction = Fraction.Of(0.65);
    // Alluvial bank containment slope tan(26 deg) ~= 0.4877 (<= tan(28 deg) = 0.5317) [D].
    private static readonly Fraction FBankContainmentSlope = Fraction.Of(0.4877);
    // Peak snowmelt depth expansion factor: 2.50^0.40 - 1 ~= 0.443 (RockiesWeatherModel.SampleRunoffMultiplierFrac max 2.50).
    private static readonly Fraction FPeakRunoffDepthExcessFrac = Fraction.Of(0.443);
    private static readonly Fraction FConvexBrowSubdivideMeters = Fraction.Of(0.18);
    private static readonly Fraction FCliffBrowDropThreshold = Fraction.Of(0.95);
    private static readonly Fraction FSeamBlendHalfWidth = Fraction.Of(12.0);
    private static readonly Fraction FCollectTileSearchPad = Fraction.Of(16.0);
    private static readonly Fraction FMaxSubSegmentLength = Fraction.Of(8.0);
    private static readonly Fraction FMaxChordSag = Fraction.Of(0.22);

    private static readonly Fraction F0_0015 = Fraction.Of(0.0015);
    private static readonly Fraction F0_005 = Fraction.Of(0.005);
    private static readonly Fraction F0_01 = Fraction.Of(0.01);
    private static readonly Fraction F0_010 = Fraction.Of(0.010);
    private static readonly Fraction F0_015 = Fraction.Of(0.015);
    private static readonly Fraction F0_02 = Fraction.Of(0.02);
    private static readonly Fraction F0_03 = Fraction.Of(0.03);
    private static readonly Fraction F0_04 = Fraction.Of(0.04);
    private static readonly Fraction F0_05 = Fraction.Of(0.05);
    private static readonly Fraction F0_06 = Fraction.Of(0.06);
    private static readonly Fraction F0_10 = Fraction.Of(0.10);
    private static readonly Fraction F0_12 = Fraction.Of(0.12);
    private static readonly Fraction F0_14 = Fraction.Of(0.14);
    private static readonly Fraction F0_15 = Fraction.Of(0.15);
    private static readonly Fraction F0_16 = Fraction.Of(0.16);
    private static readonly Fraction F0_18 = Fraction.Of(0.18);
    private static readonly Fraction F0_22 = Fraction.Of(0.22);
    private static readonly Fraction F0_25 = Fraction.Of(0.25);
    private static readonly Fraction F0_30 = Fraction.Of(0.30);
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
    private static readonly Fraction F0_60 = Fraction.Of(0.60);
    private static readonly Fraction F0_65 = Fraction.Of(0.65);
    private static readonly Fraction F0_70 = Fraction.Of(0.70);
    private static readonly Fraction F0_75 = Fraction.Of(0.75);
    private static readonly Fraction F0_85 = Fraction.Of(0.85);
    private static readonly Fraction F0_90 = Fraction.Of(0.90);
    private static readonly Fraction F0_95 = Fraction.Of(0.95);
    private static readonly Fraction F1_05 = Fraction.Of(1.05);
    private static readonly Fraction F1_15 = Fraction.Of(1.15);
    private static readonly Fraction F1_2 = Fraction.Of(1.2);
    private static readonly Fraction F1_45 = Fraction.Of(1.45);
    private static readonly Fraction F1_5 = Fraction.Of(1.5);
    private static readonly Fraction F1_85 = Fraction.Of(1.85);
    private static readonly Fraction F2 = Fraction.Of(2.0);
    private static readonly Fraction F2_25 = Fraction.Of(2.25);
    private static readonly Fraction F2_35 = Fraction.Of(2.35);
    private static readonly Fraction F2_4 = Fraction.Of(2.4);
    private static readonly Fraction F3 = Fraction.Of(3.0);
    private static readonly Fraction F3_5 = Fraction.Of(3.5);
    private static readonly Fraction F4 = Fraction.Of(4.0);
    private static readonly Fraction F4_5 = Fraction.Of(4.5);
    private static readonly Fraction F4_84 = Fraction.Of(4.84);
    private static readonly Fraction F5 = Fraction.Of(5.0);
    private static readonly Fraction F6 = Fraction.Of(6.0);
    private static readonly Fraction F7_4 = Fraction.Of(7.4);
    private static readonly Fraction F8 = Fraction.Of(8.0);
    private static readonly Fraction F9 = Fraction.Of(9.0);
    private static readonly Fraction F16 = Fraction.Of(16.0);
    private static readonly Fraction F24 = Fraction.Of(24.0);
    private static readonly Fraction F45 = Fraction.Of(45.0);
    private static readonly Fraction F85 = Fraction.Of(85.0);
    private static readonly Fraction F215 = Fraction.Of(215.0);
    private static readonly Meter TrueRockiesAlpineRunoffLowAslMeters = Meter.Create(3120.0);
    private static readonly Meter TrueRockiesAlpineRunoffHighAslMeters = Meter.Create(3600.0);
    private static readonly Fraction F1e_4 = Fraction.Of(1e-4);
    private static readonly Fraction F1e_6 = Fraction.Of(1e-6);
    private static readonly Fraction F1e_9 = Fraction.Of(1e-9);
    private static readonly Fraction F1e6 = Fraction.Of(1_000_000.0);
    private static readonly Fraction FMaxElev = Fraction.Of(1e9);
    private static readonly Fraction FNegInf = Fraction.Of(-1e12);
    private static readonly Fraction FNeg0_25 = Fraction.Of(-0.25);

    // Published open-channel hydraulics constants:
    // - Hey & Thorne (1986) Type III gravel-bed width (5–50% riparian trees/shrubs): W = 2.73 * Q^0.50
    // - Rickenmann & Recking (2011, WRR 47 W07538, 2,890 field reaches):
    //   U** = 1.443 * (q**)^0.6 * (1 + (q** / 43.78)^0.8214)^(-0.2435)
    // - Colorado Front Range cobble-boulder D84 = 0.14 m (Jarrett 1984 Table 1: 0.09–0.40 m)
    private static readonly Fraction FGravity = Fraction.Of(9.80665);
    private static readonly Fraction FHeyThorneWidthCoeff = Fraction.Of(2.73);
    private static readonly Fraction FRrD84Meters = Fraction.Of(0.14);
    private static readonly Fraction FRrD84Cubed = Fraction.Of(0.14 * 0.14 * 0.14);
    private static readonly Fraction FRrCoeff = Fraction.Of(1.443);
    private static readonly Fraction FRrExpLow = Fraction.Of(0.6);
    private static readonly Fraction FRrTransQ = Fraction.Of(43.78);
    private static readonly Fraction FRrTransPow = Fraction.Of(0.8214);
    private static readonly Fraction FRrTransExp = Fraction.Of(-0.2435);
    private static readonly Fraction FHydTwoThirds = Fraction.Of(2.0 / 3.0);
    private static readonly DischargeM3PerSec HydMinPosQ = DischargeM3PerSec.M3PerSec(1e-6);
    private static readonly ChannelSlope HydMinPosSlope = ChannelSlope.Ratio(1e-5);

    // 8-connected neighbor distances in integer-scaled weights (10000000 cardinal, 14142136 diagonal)
    // for exact D8 steepest-descent comparison on micrometer elevations.
    private static readonly long[] Dist8Scale =
    {
        14142136L, 10000000L, 14142136L,
        10000000L,
        14142136L, 10000000L, 14142136L,
        10000000L,
    };

    private static readonly Fraction[] ValleyPolyOffsets =
    {
        Fraction.Zero,
        Fraction.Of(-2.5), Fraction.Of(2.5),
        Fraction.Of(-5.5), Fraction.Of(5.5),
        Fraction.Of(-9.0), Fraction.Of(9.0),
        Fraction.Of(-12.5), Fraction.Of(12.5),
        Fraction.Of(-16.5), Fraction.Of(16.5),
        Fraction.Of(-20.5), Fraction.Of(20.5),
    };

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

    private readonly TerrainField? _terrain;
    private readonly Func<Meter, Meter, Meter>? _customRawElevation;
    private readonly int _seed;
    private readonly ConcurrentDictionary<(int Tx, int Tz), Lazy<HydrologyTile>> _tiles
        = new ConcurrentDictionary<(int Tx, int Tz), Lazy<HydrologyTile>>();

    internal HydrologyField(TerrainField terrain)
    {
        _terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        _seed = terrain.Seed;
    }

    /// <summary>Creates a standalone hydrology solver over any arbitrary continuous elevation field.</summary>
    internal HydrologyField(Func<Meter, Meter, Meter> rawElevationSampler, int seed = 20260412)
    {
        _customRawElevation = rawElevationSampler ?? throw new ArgumentNullException(nameof(rawElevationSampler));
        _seed = seed;
    }

    private Fraction SampleRawElevation(Fraction x, Fraction z)
        => _terrain != null
            ? _terrain.SampleRawHeightFraction(x, z)
            : _customRawElevation!(Meter.Meters(x), Meter.Meters(z)).Meters();

    private Fraction SampleRawAtGridMeters(int xMeters, int zMeters)
        => _terrain != null
            ? _terrain.SampleRawHeightAtGridMeters(xMeters, zMeters)
            : _customRawElevation!(Meter.Create(xMeters), Meter.Create(zMeters)).Meters();

    /// <summary>Number of solved 3 km × 3 km macro-tiles currently cached.</summary>
    public int CachedTileCount => _tiles.Count;

    /// <summary>Evaluates complete hydrology (lakes, tarns, rills, creeks, rivers, bed carve, and shoreline wetness) at (X, Z).</summary>
    public WaterSample SampleAt(Meter XMeters, Meter ZMeters)
    {
        if (_terrain != null)
            return _terrain.SampleStaticWater(XMeters, ZMeters);

        Fraction x = XMeters.Meters();
        Fraction z = ZMeters.Meters();
        Fraction rawElev = SampleRawElevation(x, z);
        return SampleInternal(x, z, rawElev);
    }

    internal WaterSample SampleAtRaw(Meter XMeters, Meter ZMeters, Meter RawElevationMeters)
    {
        if (_terrain != null)
            return _terrain.SampleStaticWater(XMeters, ZMeters);

        return SampleInternal(XMeters.Meters(), ZMeters.Meters(), RawElevationMeters.Meters());
    }

    internal DischargeM3PerSec SampleMacroTileDischargeAt(
        Meter xMeters,
        Meter zMeters,
        int inwardDirX,
        int inwardDirZ)
    {
        double xd = xMeters.Meters().ToDisplayDouble();
        double zd = zMeters.Meters().ToDisplayDouble();
        Fraction x = Fraction.Of(xd);
        Fraction z = Fraction.Of(zd);
        int tx = WorldToTileCoord(x);
        int tz = WorldToTileCoord(z);
        HydrologyTile tile = GetOrBuildTile(tx, tz);
        double coreMinX = tile.OriginX.ToDisplayDouble() + ApronCells * CellSizeInt;
        double coreMinZ = tile.OriginZ.ToDisplayDouble() + ApronCells * CellSizeInt;
        int bx = Math.Clamp((int)Math.Floor((xd - coreMinX) / BucketSizeInt), 0, BucketCount - 1);
        int bz = Math.Clamp((int)Math.Floor((zd - coreMinZ) / BucketSizeInt), 0, BucketCount - 1);

        double maxQ = 0.0;
        for (int dbz = -1; dbz <= 1; dbz++)
        {
            int nbz = bz + dbz;
            if ((uint)nbz >= BucketCount) continue;
            for (int dbx = -1; dbx <= 1; dbx++)
            {
                int nbx = bx + dbx;
                if ((uint)nbx >= BucketCount) continue;
                StreamSegment[]? segs = tile.Buckets[nbz * BucketCount + nbx];
                if (segs == null) continue;
                for (int i = 0; i < segs.Length; i++)
                {
                    ref readonly StreamSegment seg = ref segs[i];
                    double ax = seg.Ax.ToDisplayDouble();
                    double az = seg.Az.ToDisplayDouble();
                    double abx = seg.Bx.ToDisplayDouble() - ax;
                    double abz = seg.Bz.ToDisplayDouble() - az;
                    if (inwardDirX * abx + inwardDirZ * abz <= 0.0)
                        continue;

                    double abLenSq = abx * abx + abz * abz;
                    double t = abLenSq > 1e-6
                        ? Math.Clamp(((xd - ax) * abx + (zd - az) * abz) / abLenSq, 0.0, 1.0)
                        : 0.0;
                    double cx = ax + t * abx;
                    double cz = az + t * abz;
                    if (Math.Abs(cx - xd) <= 8.5 && Math.Abs(cz - zd) <= 8.5)
                    {
                        double aq = seg.AQ.ToDisplayDouble();
                        double bq = seg.BQ.ToDisplayDouble();
                        double q = aq + t * (bq - aq);
                        if (q > maxQ) maxQ = q;
                    }
                }
            }
        }
        return DischargeM3PerSec.M3PerSec(maxQ);
    }

    internal Meter SampleBedCarveMeters(Meter XMeters, Meter ZMeters, Meter RawElevationMeters)
    {
        if (_terrain != null)
            return _terrain.LocalFluvialErosion.SampleAt(XMeters, ZMeters).BedCarveMeters;

        return Meter.Meters(SampleCarveOnly(XMeters.Meters(), ZMeters.Meters(), RawElevationMeters.Meters()));
    }

    internal bool TryIsPointInStandingLake(Meter xMeters, Meter zMeters, Meter groundElevMeters, bool checkErodedRim = true)
    {
        Meter macroDelta = _terrain != null ? _terrain.SampleMacroCarveOffsetMeters(xMeters, zMeters) : Meter.Zero;
        return TrySampleStandingLakeAt(
            xMeters, zMeters, groundElevMeters, macroDelta, Meter.Zero,
            out _, out _, checkErodedRim);
    }

    internal bool TrySampleStandingLakeAt(
        Meter xMeters,
        Meter zMeters,
        Meter groundElevMeters,
        Meter macroDeltaMeters,
        Meter bedCarveMeters,
        out WaterSample lakeSample,
        out Fraction lakeShoreWetnessFrac,
        bool checkErodedRim = true)
    {
        Fraction x = xMeters.Meters();
        Fraction z = zMeters.Meters();

        // On true 1:1 Voronoi Rockies terrain, genuine standing tarns are solved directly in
        // high-alpine glacial cirques (>= 3,400 m ASL) by VoronoiRockiesTerrain; bypassing the
        // coarse 24 m HydrologyField depression filler prevents phantom breached valley tarns.
        if (_terrain is { IsTrueScaleRockies: true, VoronoiTerrain: { } voronoi })
        {
            if (!voronoi.TrySampleCirqueTarnSurfaceAslMeters(xMeters, zMeters, out Meter tarnSurfAslM, out Meter tarnDepthM)
                || tarnDepthM <= Meter.Zero)
            {
                lakeSample = default;
                lakeShoreWetnessFrac = Fraction.Zero;
                return false;
            }

            Meter localSurfM = tarnSurfAslM - _terrain.ValleyDatumAslMeters;
            Meter effDepthM = localSurfM - groundElevMeters;
            if (effDepthM <= Meter.Zero)
            {
                lakeSample = default;
                lakeShoreWetnessFrac = Fraction.Zero;
                return false;
            }

            lakeShoreWetnessFrac = Fraction.One;
            lakeSample = new WaterSample(
                WaterKind.Tarn,
                localSurfM,
                effDepthM,
                LakeNominalWidth,
                bedCarveMeters,
                LakeDriftSpeed,
                LakeMinDischarge,
                Fraction.Zero,
                Fraction.Zero,
                Fraction.One,
                ChannelSlope.Zero,
                FroudeNumber.Zero);
            return true;
        }

        int tx = WorldToTileCoord(x);
        int tz = WorldToTileCoord(z);
        HydrologyTile tile = GetOrBuildTile(tx, tz);

        if (!TryGetLakeSurfaceInQuad(tile, x, z, out Fraction lakeSurfaceY, out bool lakeIsTarn))
        {
            lakeSample = default;
            lakeShoreWetnessFrac = Fraction.Zero;
            return false;
        }

        Fraction rawElev = SampleRawElevation(x, z);
        Fraction rawDepth = lakeSurfaceY - rawElev;
        Fraction shiftedSurface = (lakeSurfaceY + macroDeltaMeters.Meters()).LimitTo(F0_5, FMaxElev);

        // If 2 m fluvial erosion or Fastscape valley carving lowered/tilted any confining rim within ±6 m,
        // fast-path skip when all ±2 m / ±4 m / ±6 m neighbors are level submerged raw lakes, otherwise relax
        // across a zero-alloc 9×9 (2 m) patch so breached or canyon-captured tarns drain cleanly.
        if (checkErodedRim && rawDepth > Fraction.Zero && _terrain != null)
        {
            Meter minElevM = Meter.Meters(F0_5);
            Meter maxElevM = Meter.Meters(FMaxElev);
            Meter shiftedSurfM = Meter.Meters(shiftedSurface);
            Meter m0_15 = Meter.Create(0.15);
            Meter m0_20 = Meter.Create(0.20);
            Meter m0_30 = Meter.Create(0.30);
            Meter m2 = Meter.Create(2.0);
            Meter m4 = Meter.Create(4.0);
            Meter m6 = Meter.Create(6.0);
            bool hasMacroCarve = macroDeltaMeters != Meter.Zero;
            bool nearDryEdge = false;

            for (int idx = 0; idx < 16; idx++)
            {
                Meter ox = idx switch
                {
                    0 => m2, 1 => -m2, 4 => m4, 5 => -m4, 8 => m2, 9 => -m2, 10 => m2, 11 => -m2,
                    12 => m6, 13 => -m6, _ => Meter.Zero
                };
                Meter oz = idx switch
                {
                    2 => m2, 3 => -m2, 6 => m4, 7 => -m4, 8 => m2, 9 => m2, 10 => -m2, 11 => -m2,
                    14 => m6, 15 => -m6, _ => Meter.Zero
                };
                Meter sxM = xMeters + ox;
                Meter szM = zMeters + oz;
                Meter nbMacro = hasMacroCarve ? _terrain.SampleMacroCarveOffsetMeters(sxM, szM) : Meter.Zero;
                Fraction sxF = sxM.Meters();
                Fraction szF = szM.Meters();
                HydrologyTile pt = GetOrBuildTile(WorldToTileCoord(sxF), WorldToTileCoord(szF));
                if (!TryGetLakeSurfaceInQuad(pt, sxF, szF, out Fraction lyF, out _)
                    || lyF <= SampleRawElevation(sxF, szF)
                    || (Meter.Meters(lyF) + nbMacro) < shiftedSurfM - m0_15)
                {
                    nearDryEdge = true;
                    break;
                }
            }

            if (nearDryEdge)
            {
                const int pSpan = 9;
                const int pHalf = 4;
                Span<Meter> pGround = stackalloc Meter[pSpan * pSpan];
                Span<Meter> pSurf = stackalloc Meter[pSpan * pSpan];
                Span<bool> pLake = stackalloc bool[pSpan * pSpan];

                for (int dz = -pHalf; dz <= pHalf; dz++)
                {
                    Meter szM = zMeters + m2 * Fraction.Of(dz);
                    Fraction szF = szM.Meters();
                    int row = (dz + pHalf) * pSpan;
                    for (int dx = -pHalf; dx <= pHalf; dx++)
                    {
                        int ci = row + (dx + pHalf);
                        Meter sxM = xMeters + m2 * Fraction.Of(dx);
                        Fraction sxF = sxM.Meters();
                        Meter g = (dx == 0 && dz == 0)
                            ? groundElevMeters
                            : _terrain.LocalFluvialErosion.SampleBedElevationForLakeRim(sxM, szM);
                        pGround[ci] = g;

                        HydrologyTile pt = GetOrBuildTile(WorldToTileCoord(sxF), WorldToTileCoord(szF));
                        if (TryGetLakeSurfaceInQuad(pt, sxF, szF, out Fraction lyF, out _)
                            && lyF > SampleRawElevation(sxF, szF))
                        {
                            Meter nbMacro = hasMacroCarve ? _terrain.SampleMacroCarveOffsetMeters(sxM, szM) : Meter.Zero;
                            Meter lyM = (Meter.Meters(lyF) + nbMacro).LimitTo(minElevM, maxElevM);
                            if (lyM > g)
                            {
                                pSurf[ci] = lyM;
                                pLake[ci] = true;
                                continue;
                            }
                        }
                        pSurf[ci] = g;
                        pLake[ci] = false;
                    }
                }

                // Propagate breached-rim drainage across both dry rim cells and lowered lake neighbors
                // so a carved canyon breach drains the full connected pocket rather than stalling at cell 1.
                for (int pass = 0; pass < 8; pass++)
                {
                    for (int pz = 1; pz < pSpan - 1; pz++)
                    {
                        int row = pz * pSpan;
                        for (int px = 1; px < pSpan - 1; px++)
                        {
                            int ci = row + px;
                            if (!pLake[ci]) continue;

                            Meter curSurf = pSurf[ci];
                            Meter minDry = maxElevM;
                            Meter minLakeSurf = curSurf;

                            int n0 = ci - 1, n1 = ci + 1, n2 = ci - pSpan, n3 = ci + pSpan;
                            if (!pLake[n0]) { if (pGround[n0] < minDry) minDry = pGround[n0]; }
                            else if (pSurf[n0] < minLakeSurf) minLakeSurf = pSurf[n0];

                            if (!pLake[n1]) { if (pGround[n1] < minDry) minDry = pGround[n1]; }
                            else if (pSurf[n1] < minLakeSurf) minLakeSurf = pSurf[n1];

                            if (!pLake[n2]) { if (pGround[n2] < minDry) minDry = pGround[n2]; }
                            else if (pSurf[n2] < minLakeSurf) minLakeSurf = pSurf[n2];

                            if (!pLake[n3]) { if (pGround[n3] < minDry) minDry = pGround[n3]; }
                            else if (pSurf[n3] < minLakeSurf) minLakeSurf = pSurf[n3];

                            Meter nextSurf = minLakeSurf;
                            if (minDry < curSurf - m0_30)
                            {
                                if (minDry < nextSurf) nextSurf = minDry;
                            }

                            if (nextSurf < curSurf)
                            {
                                pSurf[ci] = nextSurf;
                                if (nextSurf <= pGround[ci])
                                    pLake[ci] = false;
                            }
                        }
                    }
                }

                int centerIdx = pHalf * pSpan + pHalf;
                bool breachedDrained = hasMacroCarve
                    && pSurf[centerIdx] < shiftedSurfM - m0_30
                    && (pSurf[centerIdx] - groundElevMeters) < m0_20;
                shiftedSurface = (pLake[centerIdx] && !breachedDrained)
                    ? pSurf[centerIdx].LimitTo(minElevM, maxElevM).Meters()
                    : groundElevMeters.Meters();
            }
        }

        Fraction groundM = groundElevMeters.Meters();
        Fraction depth = shiftedSurface - groundM;

        if (rawDepth > Fraction.Zero && depth > Fraction.Zero)
        {
            lakeShoreWetnessFrac = Fraction.One;
            lakeSample = new WaterSample(
                lakeIsTarn ? WaterKind.Tarn : WaterKind.Lake,
                Meter.Meters(shiftedSurface),
                Meter.Meters(depth),
                LakeNominalWidth,
                bedCarveMeters,
                LakeDriftSpeed,
                LakeMinDischarge,
                Fraction.Zero,
                Fraction.Zero,
                Fraction.One,
                ChannelSlope.Zero,
                FroudeNumber.Zero);
            return true;
        }

        lakeShoreWetnessFrac = rawDepth > Fraction.Of(-0.42)
            ? (Fraction.One - ModelMath.SmoothStep(Fraction.Zero, F0_42, -rawDepth)) * F0_48
            : Fraction.Zero;
        lakeSample = default;
        return false;
    }

    /// <summary>
    /// Collects every unique stream sub-segment overlapping [minXMeters, maxXMeters] × [minZMeters, maxZMeters],
    /// enforcing single-tile ownership by segment midpoint, canonical undirected deduplication, and smooth
    /// seam endpoint blending across tile borders.
    /// </summary>
    public void CollectStreamSegmentsInBounds(
        Meter minXMeters,
        Meter minZMeters,
        Meter maxXMeters,
        Meter maxZMeters,
        List<StreamReachSegment> destination)
    {
        if (destination == null) throw new ArgumentNullException(nameof(destination));
        if (_terrain != null)
        {
            _terrain.LocalFluvialErosion.CollectStreamSegmentsInBounds(minXMeters, minZMeters, maxXMeters, maxZMeters, destination);
            return;
        }

        Fraction minX = minXMeters.Meters();
        Fraction minZ = minZMeters.Meters();
        Fraction maxX = maxXMeters.Meters();
        Fraction maxZ = maxZMeters.Meters();
        if (maxX < minX) (minX, maxX) = (maxX, minX);
        if (maxZ < minZ) (minZ, maxZ) = (maxZ, minZ);

        // Pad tile search bounds by 16 m so segments overlapping the query box whose midpoint belongs to
        // an adjacent macro-tile are still collected from their single owning tile.
        int tx0 = WorldToTileCoord(minX - FCollectTileSearchPad);
        int tx1 = WorldToTileCoord(maxX + FCollectTileSearchPad);
        int tz0 = WorldToTileCoord(minZ - FCollectTileSearchPad);
        int tz1 = WorldToTileCoord(maxZ + FCollectTileSearchPad);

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
            Fraction coreMinZ = TileCoreMin(tz);
            Fraction coreMaxZ = coreMinZ + FTileSpan;
            int bz0 = ClampedBucketAxis(minZ, coreMinZ);
            int bz1 = ClampedBucketAxis(maxZ, coreMinZ);

            for (int tx = tx0; tx <= tx1; tx++)
            {
                HydrologyTile tile = GetOrBuildTile(tx, tz);
                Fraction coreMinX = TileCoreMin(tx);
                Fraction coreMaxX = coreMinX + FTileSpan;
                int bx0 = ClampedBucketAxis(minX, coreMinX);
                int bx1 = ClampedBucketAxis(maxX, coreMinX);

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
                            SnapEndpointNearMacroSeam(seg.Ax, seg.Az, ref aWaterY, ref aWidth, ref aDepth);
                            SnapEndpointNearMacroSeam(seg.Bx, seg.Bz, ref bWaterY, ref bWidth, ref bDepth);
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
        Fraction px, Fraction pz,
        ref Fraction waterY, ref Fraction widthM, ref Fraction meanDepthM)
    {
        int ptx = WorldToTileCoord(px);
        int ptz = WorldToTileCoord(pz);
        ComputeSeamBlend(ptx, ptz, px, pz, out int ntx, out Fraction wx, out int ntz, out Fraction wz);
        if (wx <= Fraction.Zero && wz <= Fraction.Zero)
            return;

        Fraction rawP = SampleRawElevation(px, pz);
        ComputeSeamWeights(wx, wz, out Fraction w00, out Fraction w10, out Fraction w01, out Fraction w11);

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
            Fraction blendedW = sumWidth / sumW;
            Fraction blendedD = sumDepth / sumW;
            if (blendedW > Fraction.Zero) widthM = blendedW;
            if (blendedD > Fraction.Zero) meanDepthM = blendedD;
            if (!anyLake)
            {
                Fraction maxGround = rawP - BankFreeboardM(meanDepthM * F1_5);
                if (waterY > maxGround)
                    waterY = maxGround.LimitTo(F0_55, FMaxElev);
            }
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

        StreamSegment[]? segs = GetBucketSegments(tile, tx, tz, x, z);
        if (segs == null || segs.Length == 0)
            return;

        Fraction localWeight = Fraction.Zero;
        Fraction localY = Fraction.Zero;
        Fraction localW = Fraction.Zero;
        Fraction localD = Fraction.Zero;

        for (int i = 0; i < segs.Length; i++)
        {
            ref readonly StreamSegment seg = ref segs[i];
            ProjectPointToSegment(in seg, x, z, out Fraction t, out Fraction dSq);
            Fraction reach = seg.MaxHalfWidthM + F0_60;
            if (dSq > reach * reach)
                continue;

            Fraction w = Fraction.One / (dSq + F0_01);
            Fraction width = seg.AWidthM + (seg.BWidthM - seg.AWidthM) * t;
            Fraction depth = seg.AMeanDepthM + (seg.BMeanDepthM - seg.AMeanDepthM) * t;
            Fraction wy = seg.AWaterY + (seg.BWaterY - seg.AWaterY) * t;
            Fraction maxY = (rawElev - BankFreeboardM(depth * F1_5)).LimitTo(F0_55, FMaxElev);
            if (wy > maxY) wy = maxY;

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
        if (_terrain != null)
            return _terrain.LocalFluvialErosion.FindNearestStream(xMeters, zMeters, maxSearchRadiusMeters);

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

        int tx0 = WorldToTileCoord(minX);
        int tx1 = WorldToTileCoord(maxX);
        int tz0 = WorldToTileCoord(minZ);
        int tz1 = WorldToTileCoord(maxZ);

        Fraction bestDistSq = maxR * maxR;
        bool found = false;
        Fraction bestQ = Fraction.Zero;
        Fraction bestSpeed = Fraction.Zero;
        Fraction bestFroude = Fraction.Zero;
        Fraction bestWidth = Fraction.Zero;

        for (int tz = tz0; tz <= tz1; tz++)
        {
            Fraction coreMinZ = TileCoreMin(tz);
            int bz0 = ClampedBucketAxis(minZ, coreMinZ);
            int bz1 = ClampedBucketAxis(maxZ, coreMinZ);

            for (int tx = tx0; tx <= tx1; tx++)
            {
                HydrologyTile tile = GetOrBuildTile(tx, tz);
                Fraction coreMinX = TileCoreMin(tx);
                int bx0 = ClampedBucketAxis(minX, coreMinX);
                int bx1 = ClampedBucketAxis(maxX, coreMinX);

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
                            ProjectPointToSegment(in seg, x, z, out Fraction t, out Fraction dSq);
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
        if (_terrain != null)
            return _terrain.LocalFluvialErosion.SampleSegmentCenterlinesInMacroTile(tileX, tileZ);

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
    /// Closed-form coupled open-channel mountain hydraulics solver operating strictly on typed units
    /// with zero artificial velocity, depth, width, or roughness caps:
    /// - Hey &amp; Thorne (1986) Type III gravel-bed channel width (5–50% riparian trees/shrubs): W = 2.73 * Q^0.50.
    /// - Rickenmann &amp; Recking (2011, Water Resources Research 47, W07538, fitted to 2,890 gravel/boulder field reaches)
    ///   with Colorado Front Range cobble-boulder D84 = 0.14 m (Jarrett 1984 Table 1):
    ///   q** = q / sqrt(g * S * D84^3), U** = 1.443 * (q**)^0.6 * (1 + (q** / 43.78)^0.8214)^(-0.2435),
    ///   V = U** * sqrt(g * S * D84), D = q / V (exact mass continuity Q = W * D * V).
    /// - Chow (1959) Table 2-1 parabolic cross-section: centerline depth H = 1.5 * D, A = W * D,
    ///   wetted perimeter P = W + 8 * H^2 / (3 * W), hydraulic radius Rh = A / P.
    /// - Exact Manning equivalent roughness n = Rh^(2/3) * S^(1/2) / V and Froude number Fr = V / sqrt(g * D).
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
        DischargeM3PerSec qPos = DischargeM3PerSec.Max(discharge, HydMinPosQ);
        ChannelSlope sPos = bedSlope > HydMinPosSlope ? bedSlope : HydMinPosSlope;
        Fraction qFrac = qPos.CubicMetersPerSec();
        Fraction sFrac = sPos.RiseOverRun();

        Fraction widthFrac = FHeyThorneWidthCoeff * qFrac.Sqrt();
        Fraction unitQ = qFrac / widthFrac;
        Fraction gs = FGravity * sFrac;
        Fraction qStarStar = unitQ / (gs * FRrD84Cubed).Sqrt();
        Fraction transTerm = (Fraction.One + (qStarStar / FRrTransQ).Pow(FRrTransPow)).Pow(FRrTransExp);
        Fraction uStarStar = FRrCoeff * qStarStar.Pow(FRrExpLow) * transTerm;

        Fraction vFrac = uStarStar * (gs * FRrD84Meters).Sqrt();
        Fraction dFrac = unitQ / vFrac;
        Fraction hCenter = dFrac * F1_5;
        Fraction wettedPerimeter = widthFrac + (F8 * hCenter * hCenter) / (F3 * widthFrac);
        Fraction rh = (widthFrac * dFrac) / wettedPerimeter;
        Fraction nEq = rh.Pow(FHydTwoThirds) * sFrac.Sqrt() / vFrac;

        widthMeters = Meter.Meters(widthFrac);
        meanDepthMeters = Meter.Meters(dFrac);
        centerDepthMeters = Meter.Meters(hCenter);
        velocityMps = SpeedMps.Mps(vFrac);
        roughness = ManningRoughness.Of(nEq);
        froude = FroudeNumber.From(velocityMps, meanDepthMeters);
    }

    private static WaterKind ClassifyStreamKind(Fraction dischargeM3PerSec)
        => dischargeM3PerSec >= FMinRiverQ
            ? WaterKind.River
            : (dischargeM3PerSec >= FMinCreekQ ? WaterKind.Creek : WaterKind.Rill);

    private HydrologyTile GetOrBuildTile(int tx, int tz)
    {
        if (_tiles.TryGetValue((tx, tz), out Lazy<HydrologyTile>? hit))
            return hit.Value;
        return _tiles.GetOrAdd(
            (tx, tz),
            key => new Lazy<HydrologyTile>(() => BuildTile(key.Tx, key.Tz), System.Threading.LazyThreadSafetyMode.ExecutionAndPublication)).Value;
    }

    private static Fraction SegmentMaxOuterSpan(in StreamSegment seg)
    {
        Fraction maxWaterHalfW = seg.MaxHalfWidthM;
        Fraction maxBedHalfW = maxWaterHalfW.Max(MinResolvableBedHalfWidthFraction);
        Fraction maxCenterDepth = F1_5 * seg.AMeanDepthM.Max(seg.BMeanDepthM);
        Fraction maxFreeboard = BankFreeboardM(maxCenterDepth);
        Fraction maxBankCrest = maxBedHalfW + maxFreeboard / FBankContainmentSlope;
        return maxBankCrest + F1_45 + maxWaterHalfW * F0_85;
    }

    private static Fraction ComputeSegmentCarve(
        in StreamSegment seg,
        Fraction x, Fraction z, Fraction rawElev,
        bool hasLakeRimFloor, Fraction lakeRimFloorY)
    {
        ProjectPointToSegment(in seg, x, z, out Fraction t, out Fraction dSq);
        Fraction maxOuterSpan = SegmentMaxOuterSpan(in seg);
        if (dSq >= maxOuterSpan * maxOuterSpan)
            return Fraction.Zero;

        Fraction d = dSq.Sqrt();
        Fraction waterHalfW = (seg.AWidthM + (seg.BWidthM - seg.AWidthM) * t) * F0_5;
        Fraction bedHalfW = waterHalfW.Max(MinResolvableBedHalfWidthFraction);
        Fraction centerDepth = F1_5 * (seg.AMeanDepthM + (seg.BMeanDepthM - seg.AMeanDepthM) * t);
        Fraction freeboard = BankFreeboardM(centerDepth);
        Fraction bankCrest = bedHalfW + freeboard / FBankContainmentSlope;
        Fraction outerSpan = bankCrest + F1_45 + waterHalfW * F0_85;
        if (d >= outerSpan)
            return Fraction.Zero;

        Fraction waterY = seg.AWaterY + (seg.BWaterY - seg.AWaterY) * t;

        Fraction targetBedY;
        Fraction bankWeight;
        if (d <= bedHalfW)
        {
            // Smooth concave U/trapezoidal alluvial bed (flat cobble thalweg core + parabolic sidewalls).
            Fraction u = d / bedHalfW;
            Fraction profile;
            if (u <= F0_30)
            {
                profile = Fraction.One;
            }
            else
            {
                Fraction s = (u - F0_30) / F0_70;
                profile = (Fraction.One - s * s).Limit01();
            }
            targetBedY = waterY - centerDepth * profile;
            bankWeight = Fraction.One;
        }
        else
        {
            Fraction bankRise = (d - bedHalfW) * FBankContainmentSlope;
            targetBedY = waterY + bankRise;
            // Prevent dry bank-halo carving from depressing a dry lake-adjacent rim below lake level.
            if (hasLakeRimFloor && targetBedY < lakeRimFloorY)
                targetBedY = lakeRimFloorY;
            bankWeight = d <= bankCrest
                ? Fraction.One
                : Fraction.One - ModelMath.SmoothStep(bankCrest, outerSpan, d);
        }

        // Physical incised alluvial bed recession: zero raised aqueduct walls, and full micro-hummock cancellation
        // inside the confining banks tapering smoothly to hillslope micro-relief across [bankCrest, outerSpan].
        return ((rawElev - targetBedY) * bankWeight).LimitTo(Fraction.Zero, FMaxElev);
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
        int tx = WorldToTileCoord(x);
        int tz = WorldToTileCoord(z);
        Fraction c0 = SampleCarveInTile(tx, tz, x, z, rawElev);

        // Smooth C1 cross-fade within ±12 m of macro-tile seams so multi-kilometer upstream discharge
        // differences never create a carve step across x = ±1536 or z = ±1536.
        ComputeSeamBlend(tx, tz, x, z, out int ntx, out Fraction wx, out int ntz, out Fraction wz);
        if (wx <= Fraction.Zero && wz <= Fraction.Zero)
            return c0;

        ComputeSeamWeights(wx, wz, out Fraction w00, out Fraction w10, out Fraction w01, out Fraction w11);
        return BlendCarveAcrossSeam(tx, tz, ntx, ntz, w00, w10, w01, w11, x, z, rawElev, c0);
    }

    private static int WorldToTileCoord(Fraction coord)
        => ((coord + FHalfTileSpan) / FTileSpan).FloorToInt();

    private static Fraction TileCoreMin(int tileCoord)
        => Fraction.Of(tileCoord) * FTileSpan - FHalfTileSpan;

    private static int ClampedBucketAxis(Fraction coord, Fraction coreMin)
        => Math.Clamp(((coord - coreMin) / FBucketSize).FloorToInt(), 0, BucketCount - 1);

    private static StreamSegment[]? GetBucketSegments(HydrologyTile tile, int tx, int tz, Fraction x, Fraction z)
    {
        int bx = ClampedBucketAxis(x, TileCoreMin(tx));
        int bz = ClampedBucketAxis(z, TileCoreMin(tz));
        return tile.Buckets[bz * BucketCount + bx];
    }

    private static void ProjectPointToSegment(
        in StreamSegment seg,
        Fraction x,
        Fraction z,
        out Fraction t,
        out Fraction distSq)
        => ProjectPointToSegment(in seg, x, z, out t, out distSq, out _, out _, out _);

    private static void ProjectPointToSegment(
        in StreamSegment seg,
        Fraction x,
        Fraction z,
        out Fraction t,
        out Fraction distSq,
        out Fraction segDx,
        out Fraction segDz,
        out Fraction lenSq)
    {
        segDx = seg.Bx - seg.Ax;
        segDz = seg.Bz - seg.Az;
        lenSq = segDx * segDx + segDz * segDz;
        t = lenSq > F1e_6
            ? (((x - seg.Ax) * segDx + (z - seg.Az) * segDz) / lenSq).Limit01()
            : Fraction.Zero;
        Fraction cx = seg.Ax + segDx * t;
        Fraction cz = seg.Az + segDz * t;
        distSq = (x - cx) * (x - cx) + (z - cz) * (z - cz);
    }

    private static void ComputeSeamWeights(
        Fraction wx, Fraction wz,
        out Fraction w00, out Fraction w10, out Fraction w01, out Fraction w11)
    {
        Fraction invWx = Fraction.One - wx;
        Fraction invWz = Fraction.One - wz;
        w00 = invWx * invWz;
        w10 = wx * invWz;
        w01 = invWx * wz;
        w11 = wx * wz;
    }

    private Fraction BlendCarveAcrossSeam(
        int tx, int tz, int ntx, int ntz,
        Fraction w00, Fraction w10, Fraction w01, Fraction w11,
        Fraction x, Fraction z, Fraction rawElev, Fraction c0)
    {
        Fraction total = c0 * w00;
        if (w10 > Fraction.Zero) total = total + SampleCarveInTile(ntx, tz, x, z, rawElev) * w10;
        if (w01 > Fraction.Zero) total = total + SampleCarveInTile(tx, ntz, x, z, rawElev) * w01;
        if (w11 > Fraction.Zero) total = total + SampleCarveInTile(ntx, ntz, x, z, rawElev) * w11;
        return total;
    }

    private static void ComputeSeamBlend(
        int tx, int tz, Fraction x, Fraction z,
        out int neighborTx, out Fraction weightX,
        out int neighborTz, out Fraction weightZ)
    {
        ComputeAxisSeamBlend(tx, x, out neighborTx, out weightX);
        ComputeAxisSeamBlend(tz, z, out neighborTz, out weightZ);
    }

    private static void ComputeAxisSeamBlend(
        int tileCoord, Fraction coord,
        out int neighborCoord, out Fraction weight)
    {
        Fraction coreMin = TileCoreMin(tileCoord);
        Fraction coreMax = coreMin + FTileSpan;
        neighborCoord = tileCoord;
        weight = Fraction.Zero;
        Fraction dLow = coord - coreMin;
        Fraction dHigh = coreMax - coord;
        if (dLow < FSeamBlendHalfWidth)
        {
            neighborCoord = tileCoord - 1;
            weight = F0_5 * (Fraction.One - ModelMath.SmoothStep(Fraction.Zero, FSeamBlendHalfWidth, dLow));
        }
        else if (dHigh < FSeamBlendHalfWidth)
        {
            neighborCoord = tileCoord + 1;
            weight = F0_5 * (Fraction.One - ModelMath.SmoothStep(Fraction.Zero, FSeamBlendHalfWidth, dHigh));
        }
    }

    private Fraction SampleCarveInTile(int tx, int tz, Fraction x, Fraction z, Fraction rawElev)
    {
        HydrologyTile tile = GetOrBuildTile(tx, tz);
        StreamSegment[]? segs = GetBucketSegments(tile, tx, tz, x, z);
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
        int tx = WorldToTileCoord(x);
        int tz = WorldToTileCoord(z);
        ComputeSeamBlend(tx, tz, x, z, out int ntx, out Fraction wx, out int ntz, out Fraction wz);
        if (wx <= Fraction.Zero && wz <= Fraction.Zero)
            return SampleInSingleTile(tx, tz, x, z, rawElev, hasOverrideCarve: false, overrideCarve: Fraction.Zero);

        // Inside the ±12 m macro-tile seam blend band, compute the exact blended bed carve first
        // (matching SampleCarveOnly identically) and cross-fade stream/lake water state seamlessly.
        ComputeSeamWeights(wx, wz, out Fraction w00, out Fraction w10, out Fraction w01, out Fraction w11);
        Fraction c0 = SampleCarveInTile(tx, tz, x, z, rawElev);
        Fraction blendedCarve = BlendCarveAcrossSeam(tx, tz, ntx, ntz, w00, w10, w01, w11, x, z, rawElev, c0);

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
                : (Fraction.One - ModelMath.SmoothStep(Fraction.Zero, F0_42, -lakeDepth)) * F0_85);

        // 2. Evaluate stream / creek / river segments in this 64 m spatial bucket.
        StreamSegment[]? segs = GetBucketSegments(tile, tx, tz, x, z);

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
                ProjectPointToSegment(in seg, x, z, out Fraction t, out Fraction dSq, out Fraction sdx, out Fraction sdz, out Fraction lenSq);
                Fraction bankOuter = SegmentMaxOuterSpan(in seg);
                if (dSq >= bankOuter * bankOuter)
                    continue;

                Fraction d = dSq.Sqrt();
                Fraction widthM = seg.AWidthM + (seg.BWidthM - seg.AWidthM) * t;
                Fraction halfW = widthM * F0_5;
                Fraction bedHalfW = halfW.Max(MinResolvableBedHalfWidthFraction);
                Fraction q = seg.AQ + (seg.BQ - seg.AQ) * t;
                Fraction waterY = seg.AWaterY + (seg.BWaterY - seg.AWaterY) * t;

                Fraction vertDist = (carvedElev - waterY).Abs();
                if (vertDist < F0_85)
                {
                    Fraction vGate = Fraction.One - ModelMath.SmoothStep(F0_15, F0_85, vertDist);
                    Fraction hGate = Fraction.One - ModelMath.SmoothStep(bedHalfW * F0_90, bedHalfW + F1_45, d);
                    Fraction wEdge = F0_48 * hGate * vGate;
                    if (wEdge > streamWetness)
                        streamWetness = wEdge;
                }

                Fraction chanReach = bedHalfW * F1_05;
                bool carvedBelowWater = carvedElev < waterY - F0_005 && d <= bedHalfW + F0_45;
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

    private static Fraction BankFreeboardM(Fraction centerDepth)
        => (centerDepth * FPeakRunoffDepthExcessFrac + F0_10).LimitTo(F0_16, F0_55);

    private Fraction SampleConfiningRaw(
        Fraction x,
        Fraction z,
        Fraction centerRaw,
        Fraction perpX,
        Fraction perpZ,
        Fraction bedHalfW,
        Fraction freeboard)
    {
        Fraction rim1 = bedHalfW + F0_15;
        Fraction rim2 = bedHalfW + freeboard / FBankContainmentSlope;
        Fraction minRim = centerRaw;
        Fraction rL1 = SampleRawElevation(x - perpX * rim1, z - perpZ * rim1);
        if (rL1 < minRim) minRim = rL1;
        Fraction rR1 = SampleRawElevation(x + perpX * rim1, z + perpZ * rim1);
        if (rR1 < minRim) minRim = rR1;
        Fraction rL2 = SampleRawElevation(x - perpX * rim2, z - perpZ * rim2);
        if (rL2 < minRim) minRim = rL2;
        Fraction rR2 = SampleRawElevation(x + perpX * rim2, z + perpZ * rim2);
        if (rR2 < minRim) minRim = rR2;
        return minRim;
    }

    private readonly struct CachedRimEdge
    {
        public readonly Fraction MinElev;
        public readonly int MinXInt;
        public readonly int MinZInt;
        public readonly bool Refined;

        public CachedRimEdge(Fraction minElev, int minXInt, int minZInt, bool refined)
        {
            MinElev = minElev;
            MinXInt = minXInt;
            MinZInt = minZInt;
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
        public readonly int ExistingMinXInt;
        public readonly int ExistingMinZInt;

        public RimEdgeProbeJob(
            long edgeKey, int ni, int ni2, Fraction minCorner,
            bool refineOnly, Fraction existingMin, int existingMinXInt, int existingMinZInt)
        {
            EdgeKey = edgeKey;
            Ni = ni;
            Ni2 = ni2;
            MinCorner = minCorner;
            RefineOnly = refineOnly;
            ExistingMin = existingMin;
            ExistingMinXInt = existingMinXInt;
            ExistingMinZInt = existingMinZInt;
        }
    }

    /// <summary>
    /// Verifies the entire dry outer rim perimeter of a candidate basin at 4–6 m spacing along every
    /// unique outer dry-to-dry quad edge between consecutive clockwise 8-neighbors so no narrow alpine
    /// couloir can ever be dammed into a hanging pool. Reuses tile-wide cached edge minima across
    /// iterations, evaluates uncached rim edges in parallel, and reports the exact world coordinates
    /// of the lowest continuous rim notch.
    /// </summary>
    private Fraction VerifyBasinRimSurfaceStrict(
        List<int> compCells, bool[] inComponent,
        HashSet<long> seenEdgesThisPass,
        Dictionary<long, CachedRimEdge> rimEdgeCache,
        List<RimEdgeProbeJob> probeJobs,
        Fraction[] raw, int originXInt, int originZInt,
        Fraction surfaceElev, Fraction minAllowedRim,
        out int rimMinXInt, out int rimMinZInt)
    {
        seenEdgesThisPass.Clear();
        probeJobs.Clear();
        Fraction verifiedSurface = surfaceElev;
        rimMinXInt = int.MinValue;
        rimMinZInt = int.MinValue;
        Fraction roughGate = surfaceElev + F9;
        Fraction fineGate = surfaceElev + F1_5;

        // Pass 1 (zero noise evaluations): check all dry corners and cached rim edges first.
        // Immediately bail out if a dry corner or cached rim already disqualifies the basin.
        for (int k = 0; k < compCells.Count; k++)
        {
            int ci = compCells[k];
            int cx = ci % GridSide;
            int cz = ci / GridSide;

            bool IsDiagBehindWall(int dir)
            {
                if ((dir & 1) != 0)
                    return false;
                int nx = cx + Dx8[dir];
                int nz = cz + Dz8[dir];
                if ((uint)nx >= (uint)GridSide || (uint)nz >= (uint)GridSide)
                    return false;
                int niDiag = nz * GridSide + nx;
                if (raw[niDiag] >= surfaceElev)
                    return false;
                int w1 = cz * GridSide + nx;
                int w2 = nz * GridSide + cx;
                if (inComponent[w1] || inComponent[w2])
                    return false;
                if (raw[w1] < surfaceElev || raw[w2] < surfaceElev)
                    return false;
                Fraction midE = SampleRawAtGridMeters(
                    originXInt + cx * CellSizeInt + Dx8[dir] * (CellSizeInt / 2),
                    originZInt + cz * CellSizeInt + Dz8[dir] * (CellSizeInt / 2));
                return midE >= surfaceElev;
            }

            for (int d = 0; d < 8; d++)
            {
                int nx = cx + Dx8[d];
                int nz = cz + Dz8[d];
                if ((uint)nx >= (uint)GridSide || (uint)nz >= (uint)GridSide) continue;
                int ni = nz * GridSide + nx;
                if (inComponent[ni]) continue;

                bool niBlocked = IsDiagBehindWall(d);
                Fraction r1 = raw[ni];
                if (!niBlocked && r1 < verifiedSurface)
                {
                    verifiedSurface = r1;
                    rimMinXInt = originXInt + nx * CellSizeInt;
                    rimMinZInt = originZInt + nz * CellSizeInt;
                    if (verifiedSurface < minAllowedRim)
                        return verifiedSurface;
                }

                int dNext = (d + 1) & 7;
                int nx2 = cx + Dx8[dNext];
                int nz2 = cz + Dz8[dNext];
                if ((uint)nx2 >= (uint)GridSide || (uint)nz2 >= (uint)GridSide) continue;
                int ni2 = nz2 * GridSide + nx2;
                if (inComponent[ni2]) continue;

                int eNi = ni;
                int eNi2 = ni2;
                int eNx = nx;
                int eNz = nz;
                int eNx2 = nx2;
                int eNz2 = nz2;
                if (niBlocked)
                {
                    // Diagonal corner ni sits behind dry walls (w1, w2); verify the cutoff diagonal w1 <-> w2 instead.
                    int wOther = (nx2 == cx) ? (cz * GridSide + nx) : (nz * GridSide + cx);
                    eNi = wOther;
                    eNx = eNi % GridSide;
                    eNz = eNi / GridSide;
                    if (inComponent[eNi]) continue;
                }
                else if (IsDiagBehindWall(dNext))
                {
                    int wOther = (nx == cx) ? (cz * GridSide + nx2) : (nz2 * GridSide + cx);
                    eNi2 = wOther;
                    eNx2 = eNi2 % GridSide;
                    eNz2 = eNi2 / GridSide;
                    if (inComponent[eNi2]) continue;
                }

                int a = eNi < eNi2 ? eNi : eNi2;
                int b = eNi < eNi2 ? eNi2 : eNi;
                long edgeKey = ((long)a << 20) | (uint)b;
                if (!seenEdgesThisPass.Add(edgeKey))
                    continue;

                // If both 2x2 quads sharing this cardinal dry-to-dry edge already belong to this lake
                // (an internal submerged narrows between two lobes of the same basin), TryGetLakeSurfaceInQuad
                // reports identical lakeSurface on both sides, so this edge is interior, not an outer rim.
                if (eNx == eNx2)
                {
                    int otherX = 2 * eNx - cx;
                    if ((uint)otherX < (uint)GridSide)
                    {
                        int q1 = eNz * GridSide + otherX;
                        int q2 = eNz2 * GridSide + otherX;
                        if (inComponent[q1] || inComponent[q2])
                            continue;
                    }
                }
                else if (eNz == eNz2)
                {
                    int otherZ = 2 * eNz - cz;
                    if ((uint)otherZ < (uint)GridSide)
                    {
                        int q1 = otherZ * GridSide + eNx;
                        int q2 = otherZ * GridSide + eNx2;
                        if (inComponent[q1] || inComponent[q2])
                            continue;
                    }
                }

                Fraction er1 = raw[eNi];
                Fraction r2 = raw[eNi2];
                Fraction minCorner = er1 < r2 ? er1 : r2;
                if (minCorner < roughGate)
                {
                    if (rimEdgeCache.TryGetValue(edgeKey, out CachedRimEdge cached))
                    {
                        if (cached.MinElev < verifiedSurface)
                        {
                            verifiedSurface = cached.MinElev;
                            rimMinXInt = cached.MinXInt;
                            rimMinZInt = cached.MinZInt;
                            if (verifiedSurface < minAllowedRim)
                                return verifiedSurface;
                        }
                        if (!cached.Refined && (cached.MinElev < fineGate || minCorner < fineGate))
                            probeJobs.Add(new RimEdgeProbeJob(edgeKey, eNi, eNi2, minCorner, true, cached.MinElev, cached.MinXInt, cached.MinZInt));
                    }
                    else
                    {
                        probeJobs.Add(new RimEdgeProbeJob(edgeKey, eNi, eNi2, minCorner, false, FMaxElev, originXInt, originZInt));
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
                rimMinXInt = res.MinXInt;
                rimMinZInt = res.MinZInt;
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
            {
                verifiedSurface = res.MinElev;
                rimMinXInt = res.MinXInt;
                rimMinZInt = res.MinZInt;
            }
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

        Fraction bestElev = job.RefineOnly ? job.ExistingMin : FMaxElev;
        int bestX = job.RefineOnly ? job.ExistingMinXInt : x1;
        int bestZ = job.RefineOnly ? job.ExistingMinZInt : z1;

        void SamplePoint(int px, int pz)
        {
            Fraction v = SampleRawAtGridMeters(px, pz);
            if (v < bestElev)
            {
                bestElev = v;
                bestX = px;
                bestZ = pz;
            }
        }

        if (job.RefineOnly)
        {
            SamplePoint(x1 + dx / 6, z1 + dz / 6);
            SamplePoint(x1 + dx / 3, z1 + dz / 3);
            SamplePoint(x1 + (dx * 2) / 3, z1 + (dz * 2) / 3);
            SamplePoint(x1 + (dx * 5) / 6, z1 + (dz * 5) / 6);
            return new CachedRimEdge(bestElev, bestX, bestZ, true);
        }

        SamplePoint(x1 + dx / 4, z1 + dz / 4);
        SamplePoint(x1 + dx / 2, z1 + dz / 2);
        SamplePoint(x1 + (dx * 3) / 4, z1 + (dz * 3) / 4);
        bool refined = false;
        if (bestElev < fineGate || job.MinCorner < fineGate)
        {
            SamplePoint(x1 + dx / 6, z1 + dz / 6);
            SamplePoint(x1 + dx / 3, z1 + dz / 3);
            SamplePoint(x1 + (dx * 2) / 3, z1 + (dz * 2) / 3);
            SamplePoint(x1 + (dx * 5) / 6, z1 + (dz * 5) / 6);
            refined = true;
        }
        return new CachedRimEdge(bestElev, bestX, bestZ, refined);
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
        var order = new int[n];
        Parallel.For(0, GridSide, iz =>
        {
            int wz = originZInt + iz * CellSizeInt;
            int row = iz * GridSide;
            for (int ix = 0; ix < GridSide; ix++)
            {
                int wx = originXInt + ix * CellSizeInt;
                int idx = row + ix;
                Fraction elev = SampleRawAtGridMeters(wx, wz);
                raw[idx] = elev;
                rawUm[idx] = (elev * F1e6).RoundToLong();
                order[idx] = idx;
            }
        });

        // 2. Pure strictly-downhill D8 flow direction on rawUm[] (ZERO uphill links anywhere, and lazily
        //    rejecting any chosen edge whose 12 m midpoint crosses a > 1.75 m topographic divide).
        var d8 = new int[n];
        Array.Fill(d8, -1);
        Parallel.For(1, GridSide - 1, iz =>
        {
            int wzCell = originZInt + iz * CellSizeInt;
            int row = iz * GridSide;
            for (int ix = 1; ix < GridSide - 1; ix++)
            {
                int wxCell = originXInt + ix * CellSizeInt;
                int i = row + ix;
                long ce = rawUm[i];
                long midBarrierLimit = ce + 1_750_000L;
                long keyI = GlobalCellKey(baseGx, baseGz, ix, iz);
                int blockedMask = 0;
                int finalTarget = -1;
                while (true)
                {
                    int bestDir = -1;
                    int bestTarget = -1;
                    long bestDrop = 0;
                    long bestDist = 1;
                    for (int d = 0; d < 8; d++)
                    {
                        if ((blockedMask & (1 << d)) != 0)
                            continue;
                        int nx = ix + Dx8[d];
                        int nz = iz + Dz8[d];
                        int ni = nz * GridSide + nx;
                        long drop = ce - rawUm[ni];
                        if (drop > 0L || (drop == 0L && GlobalCellKey(baseGx, baseGz, nx, nz) < keyI))
                        {
                            long dist = Dist8Scale[d];
                            if (bestTarget < 0 || drop * bestDist > bestDrop * dist)
                            {
                                bestDrop = drop;
                                bestDist = dist;
                                bestTarget = ni;
                                bestDir = d;
                            }
                        }
                    }

                    if (bestTarget < 0)
                        break;

                    int midX = wxCell + Dx8[bestDir] * (CellSizeInt / 2);
                    int midZ = wzCell + Dz8[bestDir] * (CellSizeInt / 2);
                    long midUm = (SampleRawAtGridMeters(midX, midZ) * F1e6).RoundToLong();
                    if (midUm <= midBarrierLimit)
                    {
                        finalTarget = bestTarget;
                        break;
                    }
                    blockedMask |= 1 << bestDir;
                }
                d8[i] = finalTarget;
            }
        });

        // Memoized D8 terminus (strict local minimum or tile-apron boundary cell) in O(N).
        var terminus = new int[n];
        Array.Fill(terminus, -1);
        var traceBuf = new List<int>(64);
        for (int i = 0; i < n; i++)
        {
            if (terminus[i] >= 0) continue;
            traceBuf.Clear();
            int cur = i;
            while (cur >= 0 && terminus[cur] < 0)
            {
                traceBuf.Add(cur);
                int nxt = d8[cur];
                if (nxt < 0)
                {
                    terminus[cur] = cur;
                    break;
                }
                cur = nxt;
            }
            int termCell = terminus[cur];
            for (int k = 0; k < traceBuf.Count; k++)
                terminus[traceBuf[k]] = termCell;
        }

        // 3. Exact Depression Hierarchy via ascending Union-Find (Barnes, Callaghan & Wickert 2020, Part 2).
        //    Zero artificial basin-radius, search-radius, depth, or climb caps.
        Array.Sort(order, (a, b) =>
        {
            int cmp = rawUm[a].CompareTo(rawUm[b]);
            if (cmp != 0) return cmp;
            return GlobalCellKey(baseGx, baseGz, a % GridSide, a / GridSide)
                .CompareTo(GlobalCellKey(baseGx, baseGz, b % GridSide, b / GridSide));
        });

        var dsuParent = new int[n];
        var active = new bool[n];
        var compNode = new int[n];
        var cellDep = new int[n];
        for (int i = 0; i < n; i++)
        {
            dsuParent[i] = i;
            compNode[i] = -2;
            cellDep[i] = -1;
        }

        int FindRoot(int x)
        {
            while (dsuParent[x] != x)
            {
                dsuParent[x] = dsuParent[dsuParent[x]];
                x = dsuParent[x];
            }
            return x;
        }

        var depSpillElev = new List<Fraction>(1024);
        var depSpillCell = new List<int>(1024);
        var depSpillOutCell = new List<int>(1024);
        var depParent = new List<int>(1024);
        var depMinElev = new List<Fraction>(1024);
        var depSeedCell = new List<int>(1024);
        var depChildren = new List<List<int>>(1024);
        var depOwnCells = new List<List<int>>(1024);
        var depIsOcean = new List<bool>(1024);

        int NewDep(int seedCell, Fraction minElev, bool isOcean)
        {
            int id = depSpillElev.Count;
            depSpillElev.Add(FMaxElev);
            depSpillCell.Add(-1);
            depSpillOutCell.Add(-1);
            depParent.Add(-1);
            depMinElev.Add(minElev);
            depSeedCell.Add(seedCell);
            depChildren.Add(new List<int>(2));
            depOwnCells.Add(new List<int>(8));
            depIsOcean.Add(isOcean);
            return id;
        }

        int oceanNode = NewDep(-1, FNegInf, true);
        var distinctRoots = new List<(int Root, int NbrCell)>(8);

        for (int k = 0; k < n; k++)
        {
            int u = order[k];
            int ux = u % GridSide;
            int uz = u / GridSide;
            bool isBorder = ux == 0 || ux == GridSide - 1 || uz == 0 || uz == GridSide - 1;
            active[u] = true;

            distinctRoots.Clear();
            for (int d = 0; d < 8; d++)
            {
                int vx = ux + Dx8[d];
                int vz = uz + Dz8[d];
                if ((uint)vx >= (uint)GridSide || (uint)vz >= (uint)GridSide) continue;
                int v = vz * GridSide + vx;
                if (!active[v]) continue;
                int r = FindRoot(v);
                bool seen = false;
                for (int j = 0; j < distinctRoots.Count; j++)
                {
                    if (distinctRoots[j].Root == r)
                    {
                        if (rawUm[v] < rawUm[distinctRoots[j].NbrCell])
                            distinctRoots[j] = (r, v);
                        seen = true;
                        break;
                    }
                }
                if (!seen)
                    distinctRoots.Add((r, v));
            }

            if (isBorder)
            {
                compNode[u] = oceanNode;
                for (int j = 0; j < distinctRoots.Count; j++)
                {
                    int r = distinctRoots[j].Root;
                    int rn = compNode[r];
                    if (rn != oceanNode)
                    {
                        depSpillElev[rn] = raw[u];
                        depSpillCell[rn] = u;
                        depSpillOutCell[rn] = u;
                        depParent[rn] = oceanNode;
                        depChildren[oceanNode].Add(rn);
                    }
                    dsuParent[r] = u;
                }
                compNode[u] = oceanNode;
                cellDep[u] = oceanNode;
            }
            else if (distinctRoots.Count == 0)
            {
                int dn = NewDep(u, raw[u], false);
                compNode[u] = dn;
                depOwnCells[dn].Add(u);
                cellDep[u] = dn;
            }
            else if (distinctRoots.Count == 1)
            {
                int r = distinctRoots[0].Root;
                int rn = compNode[r];
                dsuParent[u] = r;
                if (rn != oceanNode)
                    depOwnCells[rn].Add(u);
                cellDep[u] = rn;
            }
            else
            {
                int oceanRoot = -1;
                int oceanNbr = -1;
                for (int j = 0; j < distinctRoots.Count; j++)
                {
                    if (compNode[distinctRoots[j].Root] == oceanNode)
                    {
                        oceanRoot = distinctRoots[j].Root;
                        oceanNbr = distinctRoots[j].NbrCell;
                        break;
                    }
                }

                if (oceanRoot >= 0)
                {
                    for (int j = 0; j < distinctRoots.Count; j++)
                    {
                        int r = distinctRoots[j].Root;
                        int rn = compNode[r];
                        if (rn != oceanNode)
                        {
                            depSpillElev[rn] = raw[u];
                            depSpillCell[rn] = u;
                            depSpillOutCell[rn] = oceanNbr;
                            depParent[rn] = oceanNode;
                            depChildren[oceanNode].Add(rn);
                        }
                        if (r != oceanRoot)
                            dsuParent[r] = oceanRoot;
                    }
                    dsuParent[u] = oceanRoot;
                    cellDep[u] = oceanNode;
                }
                else
                {
                    Fraction minE = raw[u];
                    int deepestIdx = 0;
                    for (int j = 0; j < distinctRoots.Count; j++)
                    {
                        int rn = compNode[distinctRoots[j].Root];
                        if (depMinElev[rn] < minE)
                        {
                            minE = depMinElev[rn];
                            deepestIdx = j;
                        }
                    }
                    int parentDep = NewDep(depSeedCell[compNode[distinctRoots[deepestIdx].Root]], minE, false);
                    for (int j = 0; j < distinctRoots.Count; j++)
                    {
                        int r = distinctRoots[j].Root;
                        int rn = compNode[r];
                        depSpillElev[rn] = raw[u];
                        depSpillCell[rn] = u;
                        int otherIdx = j != deepestIdx ? deepestIdx : (deepestIdx == 0 ? 1 : 0);
                        depSpillOutCell[rn] = distinctRoots[otherIdx].NbrCell;
                        depParent[rn] = parentDep;
                        depChildren[parentDep].Add(rn);
                        dsuParent[r] = u;
                    }
                    compNode[u] = parentDep;
                    depOwnCells[parentDep].Add(u);
                    cellDep[u] = parentDep;
                }
            }
        }

        // 3b. Local snowmelt runoff (Caine 1996, Green Lakes Valley) and steady-state Fill-Spill-Merge
        //     water balance (Barnes, Callaghan & Wickert 2021; Rosenberry et al. 2015; Farnsworth et al. 1982).
        var localQ = new Fraction[n];
        if (_terrain is { IsTrueScaleRockies: true } trueScaleTerrain)
        {
            RockiesGeologyField geology = trueScaleTerrain.Geology;
            for (int i = 0; i < n; i++)
            {
                Meter aslM = geology.SampleEffectiveAslMeters(Meter.Meters(raw[i]));
                if (aslM <= TrueRockiesAlpineRunoffLowAslMeters)
                {
                    localQ[i] = FBaseCellRunoff;
                }
                else
                {
                    Fraction alpineRunoff = Fraction.One
                        + FAlpineRunoffGain * ModelMath.SmoothStep(TrueRockiesAlpineRunoffLowAslMeters, TrueRockiesAlpineRunoffHighAslMeters, aslM);
                    localQ[i] = FBaseCellRunoff * alpineRunoff;
                }
            }
        }
        else
        {
            for (int i = 0; i < n; i++)
            {
                if (rawUm[i] <= 85_000_000L)
                {
                    localQ[i] = FBaseCellRunoff;
                }
                else
                {
                    Fraction alpineRunoff = Fraction.One + FAlpineRunoffGain * ModelMath.SmoothStep(F85, F215, raw[i]);
                    localQ[i] = FBaseCellRunoff * alpineRunoff;
                }
            }
        }

        int numDeps = depSpillElev.Count;
        var depSubtreeCount = new int[numDeps];
        var depLossAtSpill = new Fraction[numDeps];
        var depInflowQ = new Fraction[numDeps];
        for (int i = 0; i < n; i++)
        {
            int ld = cellDep[terminus[i]];
            if (ld >= 0 && !depIsOcean[ld])
                depInflowQ[ld] = depInflowQ[ld] + localQ[i];
        }

        var postOrder = new List<int>(numDeps);
        var dfsStack = new Stack<(int Node, bool Expanded)>(numDeps);
        dfsStack.Push((oceanNode, false));
        while (dfsStack.Count > 0)
        {
            var (u, expanded) = dfsStack.Pop();
            if (expanded)
            {
                postOrder.Add(u);
                continue;
            }
            dfsStack.Push((u, true));
            List<int> chList = depChildren[u];
            for (int j = 0; j < chList.Count; j++)
                dfsStack.Push((chList[j], false));
        }

        // Exact O(N) subtree cell counts: every cell assigned to depression d or its children
        // entered the ascending Union-Find at or below depSpillElev[d] (Barnes, Callaghan & Wickert 2020).
        for (int idx = 0; idx < postOrder.Count; idx++)
        {
            int d = postOrder[idx];
            if (depIsOcean[d]) continue;
            int cnt = depOwnCells[d].Count;
            List<int> chList = depChildren[d];
            for (int j = 0; j < chList.Count; j++)
                cnt += depSubtreeCount[chList[j]];
            depSubtreeCount[d] = cnt;
            depLossAtSpill[d] = FLakeLossM3PerSecPerCell * Fraction.Of(cnt);
        }

        var depPendingQ = new Fraction[numDeps];
        Array.Copy(depInflowQ, depPendingQ, numDeps);
        var depRoutedQ = new Fraction[numDeps];
        var depSpillQ = new Fraction[numDeps];
        var depFull = new bool[numDeps];
        var depMerged = new bool[numDeps];
        var workQueue = new Queue<int>(numDeps);
        var inWork = new bool[numDeps];
        for (int d = 1; d < numDeps; d++)
        {
            if (depChildren[d].Count == 0 && depPendingQ[d] > Fraction.Zero)
            {
                workQueue.Enqueue(d);
                inWork[d] = true;
            }
        }

        while (workQueue.Count > 0)
        {
            int d = workQueue.Dequeue();
            inWork[d] = false;
            if (depIsOcean[d] || depMerged[d]) continue;

            Fraction excess = depPendingQ[d] - depLossAtSpill[d];
            if (excess <= F1e_9) continue;

            depFull[d] = true;
            int p = depParent[d];
            if (depIsOcean[p])
            {
                depRoutedQ[d] = excess;
                depSpillQ[d] = excess;
                continue;
            }

            List<int> sibs = depChildren[p];
            bool allSibsFull = true;
            for (int j = 0; j < sibs.Count; j++)
            {
                if (!depFull[sibs[j]])
                {
                    allSibsFull = false;
                    break;
                }
            }

            if (allSibsFull)
            {
                Fraction totalP = depInflowQ[p];
                for (int j = 0; j < sibs.Count; j++)
                {
                    int sib = sibs[j];
                    totalP = totalP + (depPendingQ[sib] - depRoutedQ[sib]);
                    depMerged[sib] = true;
                    depSpillQ[sib] = Fraction.Zero;
                }
                depPendingQ[p] = totalP;
                if (!inWork[p])
                {
                    workQueue.Enqueue(p);
                    inWork[p] = true;
                }
            }
            else
            {
                Fraction deltaQ = excess - depRoutedQ[d];
                if (deltaQ > F1e_9)
                {
                    depRoutedQ[d] = excess;
                    depSpillQ[d] = excess;
                    int outC = depSpillOutCell[d];
                    int recvDep = outC >= 0 ? cellDep[terminus[outC]] : -1;
                    while (recvDep >= 0 && !depIsOcean[recvDep] && depMerged[recvDep])
                        recvDep = depParent[recvDep];
                    if (recvDep >= 0 && !depIsOcean[recvDep])
                    {
                        depPendingQ[recvDep] = depPendingQ[recvDep] + deltaQ;
                        if (!inWork[recvDep])
                        {
                            workQueue.Enqueue(recvDep);
                            inWork[recvDep] = true;
                        }
                    }
                }
            }
        }

        // 3c. Continuous 4–6 m rim verification of every standing lake/pond and exact downhill spillway hookup.
        //     Ensures zero perched water sheets overhang narrower continuous saddles while routing every
        //     overflowing basin's discharge cleanly out of its lowest shoreline notch.
        var inComp = new bool[n];
        var compCells = new List<int>(128);
        var seenEdgesThisPass = new HashSet<long>(128);
        var rimEdgeCache = new Dictionary<long, CachedRimEdge>(2048);
        var probeJobs = new List<RimEdgeProbeJob>(128);
        var lakeOutletInject = new List<(int ShoreCell, int OutCell, Fraction Q, (Fraction X, Fraction Z)[]? Waypoints)>(256);
        var subGridPitLinks = new List<(int PitCell, int OutCell, (Fraction X, Fraction Z)[]? Waypoints)>(256);
        var couloirWaypoints = new Dictionary<int, (Fraction X, Fraction Z)[]>();
        var bfsStamp = new int[n];
        int bfsStampId = 0;
        var endorheicBuf = new List<int>(128);
        var subtreeStack = new Stack<int>(64);
        // Track per-lake component IDs so watershed chainage propagates cleanly through lakes/tarns
        // to their spillway outlets (keeping continuous headwater-to-mouth stream distance).
        var lakeCompId = new int[n];
        Array.Fill(lakeCompId, -1);
        int nextLakeCompId = 0;

        bool TryTraceSubGridCouloir(
            int startCell, int notchXInt, int notchZInt, Fraction ceilingElev,
            Fraction competitorBarrierElev,
            bool[]? excludedComp,
            out int targetCell, out (Fraction X, Fraction Z)[]? waypoints, out Fraction barrierElev)
        {
            targetCell = -1;
            waypoints = null;
            barrierElev = FMaxElev;
            if (notchXInt == int.MinValue || notchZInt == int.MinValue)
                return false;
            int startX = originXInt + (startCell % GridSide) * CellSizeInt;
            int startZ = originZInt + (startCell / GridSide) * CellSizeInt;
            if (Math.Abs(notchXInt - startX) > CellSizeInt * 2 || Math.Abs(notchZInt - startZ) > CellSizeInt * 2)
                return false;
            Fraction startNotchE = SampleRawAtGridMeters(notchXInt, notchZInt);
            if (startNotchE > ceilingElev + F0_45 || startNotchE >= competitorBarrierElev)
                return false;

            // Lowest-barrier min-max search on a 6 m sub-grid around the rim notch with exact
            // branch-and-bound pruning against the competing 24 m lattice barrier (zero invented caps).
            var visited = new Dictionary<long, int>(96);
            var nodeXs = new List<int>(96) { notchXInt };
            var nodeZs = new List<int>(96) { notchZInt };
            var nodeParent = new List<int>(96) { -1 };
            var open = new List<(int Id, Fraction Barrier)>(96) { (0, startNotchE) };
            visited[((long)notchXInt << 32) ^ (uint)notchZInt] = 0;

            int goalId = -1;
            int goalCell = -1;
            int expansions = 0;
            while (open.Count > 0 && expansions++ < 96)
            {
                int bestIdx = 0;
                Fraction bestB = open[0].Barrier;
                for (int i = 1; i < open.Count; i++)
                {
                    if (open[i].Barrier < bestB)
                    {
                        bestB = open[i].Barrier;
                        bestIdx = i;
                    }
                }
                int id = open[bestIdx].Id;
                Fraction curB = bestB;
                int last = open.Count - 1;
                open[bestIdx] = open[last];
                open.RemoveAt(last);
                if (curB >= competitorBarrierElev)
                    break;

                int cx = nodeXs[id];
                int cz = nodeZs[id];
                if (id > 0)
                {
                    int cgx = Math.Clamp((cx - originXInt + CellSizeInt / 2) / CellSizeInt, 0, GridSide - 1);
                    int cgz = Math.Clamp((cz - originZInt + CellSizeInt / 2) / CellSizeInt, 0, GridSide - 1);
                    int cIdx = cgz * GridSide + cgx;
                    bool isExcluded = cIdx == startCell || (excludedComp != null && excludedComp[cIdx]);
                    if (!isExcluded)
                    {
                        bool atBorder = cgx <= 1 || cgx >= GridSide - 2 || cgz <= 1 || cgz >= GridSide - 2;
                        if (atBorder || hasLake[cIdx] || raw[cIdx] <= ceilingElev + F0_45)
                        {
                            goalId = id;
                            goalCell = cIdx;
                            barrierElev = curB;
                            break;
                        }
                    }
                }

                for (int dir = 0; dir < 8; dir++)
                {
                    int nx = cx + Dx8[dir] * 6;
                    int nz = cz + Dz8[dir] * 6;
                    if (Math.Abs(nx - notchXInt) > 72 || Math.Abs(nz - notchZInt) > 72)
                        continue;
                    int gx = (nx - originXInt + CellSizeInt / 2) / CellSizeInt;
                    int gz = (nz - originZInt + CellSizeInt / 2) / CellSizeInt;
                    if ((uint)gx >= (uint)GridSide || (uint)gz >= (uint)GridSide) continue;
                    long key = ((long)nx << 32) ^ (uint)nz;
                    if (visited.ContainsKey(key)) continue;
                    Fraction ne = SampleRawAtGridMeters(nx, nz);
                    Fraction nb = ne > curB ? ne : curB;
                    if (nb >= competitorBarrierElev) continue;
                    int nid = nodeXs.Count;
                    visited[key] = nid;
                    nodeXs.Add(nx);
                    nodeZs.Add(nz);
                    nodeParent.Add(id);
                    open.Add((nid, nb));
                }
            }

            if (goalId < 0 || goalCell < 0)
                return false;

            var rev = new List<(Fraction X, Fraction Z)>(16);
            int p = nodeParent[goalId];
            while (p >= 0)
            {
                rev.Add((Fraction.Of(nodeXs[p]), Fraction.Of(nodeZs[p])));
                p = nodeParent[p];
            }
            if (rev.Count == 0)
                rev.Add((Fraction.Of(notchXInt), Fraction.Of(notchZInt)));
            rev.Reverse();
            targetCell = goalCell;
            waypoints = rev.ToArray();
            return true;
        }

        void ExtractBasinSubCells(int depId, long ceilingUm)
        {
            compCells.Clear();
            subtreeStack.Clear();
            subtreeStack.Push(depId);
            while (subtreeStack.Count > 0)
            {
                int curD = subtreeStack.Pop();
                List<int> own = depOwnCells[curD];
                for (int j = 0; j < own.Count; j++)
                {
                    int c = own[j];
                    if (rawUm[c] < ceilingUm)
                        compCells.Add(c);
                }
                List<int> chList = depChildren[curD];
                for (int j = 0; j < chList.Count; j++)
                    subtreeStack.Push(chList[j]);
            }
        }

        for (int d = 1; d < numDeps; d++)
        {
            if (depMerged[d]) continue;
            bool overflows = depFull[d];
            if (!overflows && depPendingQ[d] <= Fraction.Zero) continue;
            if (depSubtreeCount[d] <= 0) continue;

            Fraction targetSurf;
            if (overflows)
            {
                targetSurf = depSpillElev[d];
            }
            else
            {
                // Seepage-evaporation equilibrium level where cumulative lake loss equals inflow Q.
                endorheicBuf.Clear();
                subtreeStack.Clear();
                subtreeStack.Push(d);
                while (subtreeStack.Count > 0)
                {
                    int curD = subtreeStack.Pop();
                    endorheicBuf.AddRange(depOwnCells[curD]);
                    List<int> chList = depChildren[curD];
                    for (int j = 0; j < chList.Count; j++)
                        subtreeStack.Push(chList[j]);
                }
                endorheicBuf.Sort((a, b) => rawUm[a].CompareTo(rawUm[b]));

                Fraction qIn = depPendingQ[d];
                Fraction cumLoss = Fraction.Zero;
                targetSurf = depMinElev[d];
                for (int i = 0; i < endorheicBuf.Count; i++)
                {
                    cumLoss = cumLoss + FLakeLossM3PerSecPerCell;
                    targetSurf = raw[endorheicBuf[i]];
                    if (cumLoss >= qIn)
                    {
                        if (i + 1 < endorheicBuf.Count)
                        {
                            Fraction mid = (raw[endorheicBuf[i]] + raw[endorheicBuf[i + 1]]) * F0_5;
                            targetSurf = mid.Min(depSpillElev[d]);
                        }
                        break;
                    }
                }
            }

            int seedCell = depSeedCell[d];
            Fraction seedRaw = depMinElev[d];
            Fraction verifiedSurf = targetSurf;
            int lastRimMinX = int.MinValue;
            int lastRimMinZ = int.MinValue;
            bool rimVerified = false;
            for (int iter = 0; iter < 6; iter++)
            {
                ExtractBasinSubCells(d, (verifiedSurf * F1e6).RoundToLong());
                if (compCells.Count == 0)
                    break;

                for (int k = 0; k < compCells.Count; k++)
                    inComp[compCells[k]] = true;
                Fraction rimMin = VerifyBasinRimSurfaceStrict(
                    compCells, inComp, seenEdgesThisPass, rimEdgeCache, probeJobs,
                    raw, originXInt, originZInt, verifiedSurf + FRimContainmentMargin, seedRaw + F0_05,
                    out int rimX, out int rimZ);
                for (int k = 0; k < compCells.Count; k++)
                    inComp[compCells[k]] = false;
                if (rimX != int.MinValue)
                {
                    lastRimMinX = rimX;
                    lastRimMinZ = rimZ;
                }

                Fraction nextSurf = verifiedSurf.Min(rimMin - FRimContainmentMargin);
                if (nextSurf <= seedRaw + F0_04)
                {
                    compCells.Clear();
                    break;
                }
                bool lowered = nextSurf < verifiedSurf - F0_02;
                int prevCount = compCells.Count;
                verifiedSurf = nextSurf;
                ExtractBasinSubCells(d, (verifiedSurf * F1e6).RoundToLong());
                if (compCells.Count == 0)
                    break;
                if (!lowered && compCells.Count == prevCount)
                {
                    rimVerified = true;
                    break;
                }
            }

            if (rimVerified && compCells.Count > 0)
            {
                bool isTarn = verifiedSurf >= F45 || compCells.Count < 12;
                int thisLakeId = nextLakeCompId++;
                for (int k = 0; k < compCells.Count; k++)
                {
                    int ci = compCells[k];
                    hasLake[ci] = true;
                    lakeSurface[ci] = verifiedSurf;
                    lakeIsTarn[ci] = isTarn;
                    lakeCompId[ci] = thisLakeId;
                    inComp[ci] = true;
                }

                if (overflows && depSpillQ[d] > F1e_9)
                {
                    // Find the lowest dry 8-neighbor on the verified rim perimeter so the outlet stream
                    // emerges smoothly from the exact lowest saddle/notch without climbing any rim crest.
                    int bestShore = -1;
                    int bestOut = -1;
                    long bestOutUm = long.MaxValue;
                    int gridOut = depSpillOutCell[d];

                    for (int k = 0; k < compCells.Count; k++)
                    {
                        int ci = compCells[k];
                        int cx = ci % GridSide;
                        int cz = ci / GridSide;
                        for (int dir = 0; dir < 8; dir++)
                        {
                            int nx = cx + Dx8[dir];
                            int nz = cz + Dz8[dir];
                            if ((uint)nx >= (uint)GridSide || (uint)nz >= (uint)GridSide) continue;
                            int ni = nz * GridSide + nx;
                            if (inComp[ni]) continue;
                            long rni = rawUm[ni];
                            if (ni == gridOut && rni <= (verifiedSurf * F1e6).RoundToLong() + 250_000L)
                            {
                                bestShore = ci;
                                bestOut = ni;
                                bestOutUm = long.MinValue;
                                break;
                            }
                            if (rni < bestOutUm)
                            {
                                bestOutUm = rni;
                                bestShore = ci;
                                bestOut = ni;
                            }
                        }
                        if (bestOutUm == long.MinValue)
                            break;
                    }

                    (Fraction X, Fraction Z)[]? outletWaypoints = null;
                    if (bestOut >= 0 && raw[bestOut] > verifiedSurf + F0_60 && lastRimMinX != int.MinValue)
                    {
                        // Sub-grid rim notch lowered the lake below every 24 m dry grid neighbor:
                        // trace continuous 6 m steepest descent out of the exact notch instead of tunneling over a ridge.
                        int notchShore = bestShore;
                        long bestShoreDistSq = long.MaxValue;
                        for (int k = 0; k < compCells.Count; k++)
                        {
                            int ci = compCells[k];
                            long ddx = (originXInt + (ci % GridSide) * CellSizeInt) - lastRimMinX;
                            long ddz = (originZInt + (ci / GridSide) * CellSizeInt) - lastRimMinZ;
                            long dSq = ddx * ddx + ddz * ddz;
                            if (dSq < bestShoreDistSq)
                            {
                                bestShoreDistSq = dSq;
                                notchShore = ci;
                            }
                        }
                        if (TryTraceSubGridCouloir(notchShore, lastRimMinX, lastRimMinZ, verifiedSurf + F0_25, raw[bestOut], inComp, out int couloirOut, out var wps, out _))
                        {
                            bestShore = notchShore;
                            bestOut = couloirOut;
                            outletWaypoints = wps;
                        }
                    }

                    if (bestShore >= 0 && bestOut >= 0)
                        lakeOutletInject.Add((bestShore, bestOut, depSpillQ[d], outletWaypoints));
                }

                for (int k = 0; k < compCells.Count; k++)
                    inComp[compCells[k]] = false;
            }
            else if (overflows && depSpillQ[d] > F1e_9)
            {
                // Find the lowest 24 m dry neighbor first as the exact branch-and-bound competitor,
                // then trace the 6 m continuous couloir through the verified rim notch if strictly lower.
                int sx = seedCell % GridSide;
                int sz = seedCell / GridSide;
                int bestNbr = -1;
                long bestNbrUm = long.MaxValue;
                for (int dir = 0; dir < 8; dir++)
                {
                    int nx = sx + Dx8[dir];
                    int nz = sz + Dz8[dir];
                    if ((uint)nx >= (uint)GridSide || (uint)nz >= (uint)GridSide) continue;
                    int ni = nz * GridSide + nx;
                    if (rawUm[ni] < bestNbrUm)
                    {
                        bestNbrUm = rawUm[ni];
                        bestNbr = ni;
                    }
                }
                Fraction bestNbrElev = bestNbr >= 0 ? raw[bestNbr] : FMaxElev;
                if (TryTraceSubGridCouloir(seedCell, lastRimMinX, lastRimMinZ, seedRaw + F0_25, bestNbrElev, null, out int couloirOut, out var wps, out _))
                {
                    subGridPitLinks.Add((seedCell, couloirOut, wps));
                }
                else if (bestNbr >= 0)
                {
                    subGridPitLinks.Add((seedCell, bestNbr, null));
                }
            }
        }

        // 4. Build final strictly-downhill flow graph & run O(N) Kahn topological flow accumulation
        //    with exact mass conservation (dry slopes accumulate localQ + lake outlet spillQ; lake interiors
        //    do not double-count incoming Q because FSM already solved their exact outflow).
        for (int i = 0; i < n; i++)
            flowTo[i] = hasLake[i] ? -1 : d8[i];

        bool WouldCreateCycle(int src, int dst)
        {
            int cur = dst;
            int guard = 0;
            while (cur >= 0 && guard++ < n)
            {
                if (cur == src) return true;
                cur = flowTo[cur];
            }
            return false;
        }

        // Wire any remaining interior dry pit (which survived rim-trimming only because a continuous
        // sub-grid drainage notch existed below its 24 m lattice elevation) cleanly along the lowest-barrier
        // strictly-acyclic exit path so zero active channels terminate abruptly on dry land.
        var pathCheckStamp = new int[n];
        int pathCheckId = 0;
        bool WouldCreateCycleOnPath(int[] parentArr, int targetCell)
        {
            pathCheckId++;
            int p = parentArr[targetCell];
            while (p >= 0)
            {
                pathCheckStamp[p] = pathCheckId;
                p = parentArr[p];
            }
            int cur = targetCell;
            int guard = 0;
            while (cur >= 0 && guard++ < n)
            {
                if (pathCheckStamp[cur] == pathCheckId)
                    return true;
                cur = flowTo[cur];
            }
            return false;
        }

        // Hook up verified sub-grid couloir pit links, then resolve any remaining dry interior pits.
        for (int i = 0; i < subGridPitLinks.Count; i++)
        {
            var (pitCell, outCell, wps) = subGridPitLinks[i];
            if (!hasLake[pitCell] && flowTo[pitCell] < 0 && !WouldCreateCycle(pitCell, outCell))
            {
                flowTo[pitCell] = outCell;
                if (wps != null && wps.Length > 0)
                    couloirWaypoints[pitCell] = wps;
            }
        }

        var pitParent = new int[n];
        var pitHeapCell = new int[256];
        var pitHeapBarrier = new long[256];
        for (int iz = 2; iz < GridSide - 2; iz++)
        {
            int row = iz * GridSide;
            for (int ix = 2; ix < GridSide - 2; ix++)
            {
                int pit = row + ix;
                if (hasLake[pit] || flowTo[pit] >= 0)
                    continue;

                // If all eight 24 m neighbors sit > 1.0 m above this dry pit (e.g. a sibling pocket left dry
                // after rim verification of a merged depression), resolve its true lowest continuous saddle
                // on the 6 m sub-grid before falling back to the coarse 24 m lattice.
                long minNbrUm = long.MaxValue;
                for (int dir = 0; dir < 8; dir++)
                {
                    int ni = (iz + Dz8[dir]) * GridSide + (ix + Dx8[dir]);
                    if (rawUm[ni] < minNbrUm)
                        minNbrUm = rawUm[ni];
                }
                if (minNbrUm > rawUm[pit] + 1_000_000L)
                {
                    int pitXInt = originXInt + ix * CellSizeInt;
                    int pitZInt = originZInt + iz * CellSizeInt;
                    Fraction minNbrElev = Fraction.Of(minNbrUm) / F1e6;
                    if (TryTraceSubGridCouloir(pit, pitXInt, pitZInt, raw[pit], minNbrElev, null, out int cOut, out var cWps, out _)
                        && !WouldCreateCycle(pit, cOut))
                    {
                        flowTo[pit] = cOut;
                        if (cWps != null && cWps.Length > 0)
                            couloirWaypoints[pit] = cWps;
                        continue;
                    }
                }

                // Lowest-barrier min-max binary-heap search (O(K log K), always exits through the true
                // lowest saddle/notch while verifying full-path acyclicity).
                int heapCount = 0;
                bfsStampId++;
                bfsStamp[pit] = bfsStampId;
                pitParent[pit] = -1;
                pitHeapCell[0] = pit;
                pitHeapBarrier[0] = rawUm[pit];
                heapCount = 1;

                int escapeCell = -1;
                while (heapCount > 0)
                {
                    int u = pitHeapCell[0];
                    long uB = pitHeapBarrier[0];
                    heapCount--;
                    if (heapCount > 0)
                    {
                        int lastC = pitHeapCell[heapCount];
                        long lastB = pitHeapBarrier[heapCount];
                        int idxH = 0;
                        while (true)
                        {
                            int left = (idxH << 1) + 1;
                            if (left >= heapCount) break;
                            int right = left + 1;
                            int smallest = (right < heapCount && pitHeapBarrier[right] < pitHeapBarrier[left]) ? right : left;
                            if (lastB <= pitHeapBarrier[smallest]) break;
                            pitHeapCell[idxH] = pitHeapCell[smallest];
                            pitHeapBarrier[idxH] = pitHeapBarrier[smallest];
                            idxH = smallest;
                        }
                        pitHeapCell[idxH] = lastC;
                        pitHeapBarrier[idxH] = lastB;
                    }

                    int ux = u % GridSide;
                    int uz = u / GridSide;
                    if (u != pit && (hasLake[u] || ux <= 1 || ux >= GridSide - 2 || uz <= 1 || uz >= GridSide - 2 || flowTo[u] >= 0)
                        && !WouldCreateCycleOnPath(pitParent, u))
                    {
                        escapeCell = u;
                        break;
                    }
                    for (int dir = 0; dir < 8; dir++)
                    {
                        int nx = ux + Dx8[dir];
                        int nz = uz + Dz8[dir];
                        if ((uint)nx >= (uint)GridSide || (uint)nz >= (uint)GridSide) continue;
                        int ni = nz * GridSide + nx;
                        if (bfsStamp[ni] == bfsStampId) continue;
                        bfsStamp[ni] = bfsStampId;
                        pitParent[ni] = u;
                        long vB = rawUm[ni] > uB ? rawUm[ni] : uB;
                        if (heapCount == pitHeapCell.Length)
                        {
                            Array.Resize(ref pitHeapCell, pitHeapCell.Length * 2);
                            Array.Resize(ref pitHeapBarrier, pitHeapBarrier.Length * 2);
                        }
                        int pos = heapCount++;
                        while (pos > 0)
                        {
                            int par = (pos - 1) >> 1;
                            if (pitHeapBarrier[par] <= vB) break;
                            pitHeapCell[pos] = pitHeapCell[par];
                            pitHeapBarrier[pos] = pitHeapBarrier[par];
                            pos = par;
                        }
                        pitHeapCell[pos] = ni;
                        pitHeapBarrier[pos] = vB;
                    }
                }
                if (escapeCell >= 0)
                {
                    int cur = escapeCell;
                    int prev = pitParent[cur];
                    while (prev >= 0)
                    {
                        flowTo[prev] = cur;
                        cur = prev;
                        prev = pitParent[cur];
                    }
                }
            }
        }

        var discharge = new Fraction[n];
        var contribAreaM2 = new Fraction[n];
        for (int i = 0; i < n; i++)
        {
            if (!hasLake[i])
            {
                discharge[i] = localQ[i];
                contribAreaM2[i] = FCellAreaM2;
            }
        }

        // Hook up verified lake shoreline outlet links (checking acyclicity before wiring).
        var lakeOutletFallbackComp = new int[n];
        Array.Fill(lakeOutletFallbackComp, -1);
        for (int i = 0; i < lakeOutletInject.Count; i++)
        {
            var (shoreCell, outCell, spillQ, wps) = lakeOutletInject[i];
            if (hasLake[outCell])
                continue;
            if (flowTo[shoreCell] < 0 && !WouldCreateCycle(shoreCell, outCell))
            {
                flowTo[shoreCell] = outCell;
                if (wps != null && wps.Length > 0)
                    couloirWaypoints[shoreCell] = wps;
                discharge[shoreCell] = discharge[shoreCell] + spillQ;
                contribAreaM2[shoreCell] = contribAreaM2[shoreCell] + (spillQ / FBaseCellRunoff) * FCellAreaM2;
            }
            else
            {
                discharge[outCell] = discharge[outCell] + spillQ;
                contribAreaM2[outCell] = contribAreaM2[outCell] + (spillQ / FBaseCellRunoff) * FCellAreaM2;
                if (lakeCompId[shoreCell] >= 0)
                    lakeOutletFallbackComp[outCell] = lakeCompId[shoreCell];
            }
        }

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

        // Montgomery & Dietrich (1988, 1992) channel-head initiation: once A * S^2 >= 1,000 m^2
        // (or valley saturation Q >= 0.022 m^3/s), the channel persists monotonically downstream.
        var isChannelCell = new bool[n];
        while (topoHead < topoTail)
        {
            int c = topoOrder[topoHead++];
            int dst = flowTo[c];
            if (dst >= 0)
            {
                if (!hasLake[c])
                {
                    Fraction cellDrop = (raw[c] - raw[dst]).LimitTo(Fraction.Zero, FMaxElev);
                    int ddx = (dst % GridSide) - (c % GridSide);
                    int ddz = (dst / GridSide) - (c / GridSide);
                    Fraction stepLen = (ddx != 0 && ddz != 0) ? Dist8[0] : FCellSize;
                    Fraction slope = cellDrop / stepLen;
                    if (discharge[c] >= FMinRillQ
                        || (contribAreaM2[c] * slope * slope >= FChannelInitAS2 && discharge[c] >= FMinRillQ * F0_85))
                    {
                        isChannelCell[c] = true;
                    }
                }
                else if (discharge[c] >= FMinRillQ)
                {
                    isChannelCell[c] = true;
                }

                if (!hasLake[dst])
                {
                    discharge[dst] = discharge[dst] + discharge[c];
                    contribAreaM2[dst] = contribAreaM2[dst] + contribAreaM2[c];
                    if (isChannelCell[c])
                        isChannelCell[dst] = true;
                }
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
                if (!isChannelCell[c] || discharge[c] < F0_010) continue;
                int dst = flowTo[c];
                if (dst < 0) continue;
                isStreamNode[c] = true;
                isStreamNode[dst] = true;
            }
        }

        var nodeX = new Fraction[n];
        var nodeZ = new Fraction[n];
        var nodeRaw = new Fraction[n];
        var nodeConfiningRaw = new Fraction[n];
        var nodeFreeboard = new Fraction[n];
        var nodeWaterY = new Fraction[n];
        var bestUpstream = new int[n];
        var bestUpstreamQ = new Fraction[n];
        var chainUpstream = new int[n];
        var chainUpstreamQ = new Fraction[n];
        var streamInCount = new int[n];
        var geomUpstream = new int[n];
        var geomUpstreamElev = new Fraction[n];
        var nodeChainDist = new Fraction[n];
        Array.Fill(bestUpstream, -1);
        Array.Fill(chainUpstream, -1);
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
                    nodeConfiningRaw[idx] = raw[idx];
                    nodeWaterY[idx] = lakeSurface[idx];
                }
                else
                {
                    long gix = baseGx + ix;
                    long giz = baseGz + iz;
                    Fraction bestX = wx;
                    Fraction bestZ = wz;
                    Fraction bestRaw = raw[idx];

                    // Snap deterministically into the true local valley thalweg (8-dir coarse + fine step)
                    // without ever climbing up onto steeper sidewalls or dropping below the downstream node's floor.
                    int dstCell = flowTo[idx];
                    Fraction floorBound = dstCell >= 0
                        ? (hasLake[dstCell] ? lakeSurface[dstCell] : raw[dstCell] - F0_15)
                        : FNegInf;
                    Fraction cardStep = F4_5;
                    Fraction diagStep = Fraction.Of(3.2);
                    for (int d = 0; d < 8; d++)
                    {
                        Fraction step = (Dx8[d] != 0 && Dz8[d] != 0) ? diagStep : cardStep;
                        Fraction cxCand = wx + Fraction.Of(Dx8[d]) * step;
                        Fraction czCand = wz + Fraction.Of(Dz8[d]) * step;
                        Fraction rCand = SampleRawElevation(cxCand, czCand);
                        if (rCand < bestRaw && rCand >= floorBound)
                        {
                            bestRaw = rCand;
                            bestX = cxCand;
                            bestZ = czCand;
                        }
                    }

                    Fraction fineCard = F2;
                    Fraction fineDiag = Fraction.Of(1.4);
                    Fraction baseX = bestX;
                    Fraction baseZ = bestZ;
                    for (int d = 0; d < 8; d++)
                    {
                        Fraction step = (Dx8[d] != 0 && Dz8[d] != 0) ? fineDiag : fineCard;
                        Fraction cxCand = baseX + Fraction.Of(Dx8[d]) * step;
                        Fraction czCand = baseZ + Fraction.Of(Dz8[d]) * step;
                        Fraction rCand = SampleRawElevation(cxCand, czCand);
                        if (rCand < bestRaw && rCand >= floorBound)
                        {
                            bestRaw = rCand;
                            bestX = cxCand;
                            bestZ = czCand;
                        }
                    }

                    Fraction jx = (ModelMath.Hash01(gix, giz, _seed ^ 0x51A3) - F0_5) * F2_4;
                    Fraction jz = (ModelMath.Hash01(gix, giz, _seed ^ 0x2B97) - F0_5) * F2_4;
                    Fraction jRaw = SampleRawElevation(bestX + jx, bestZ + jz);
                    if (jRaw <= bestRaw && jRaw >= floorBound)
                    {
                        bestX = bestX + jx;
                        bestZ = bestZ + jz;
                        bestRaw = jRaw;
                    }

                    nodeX[idx] = bestX;
                    nodeZ[idx] = bestZ;
                    nodeRaw[idx] = bestRaw;

                    Fraction qPos = discharge[idx].LimitTo(FMinRillQ, FMaxElev);
                    Fraction estMeanDepth = (F0_14 * qPos.Pow(F0_36)).LimitTo(F0_06, F0_90);
                    Fraction estCenterDepth = estMeanDepth * F1_5;
                    Fraction freeboard = BankFreeboardM(estCenterDepth);
                    Fraction estBedHalfW = (FHeyThorneWidthCoeff * qPos.Pow(F0_5) * F0_5).Max(MinResolvableBedHalfWidthFraction);

                    Fraction perpX = Fraction.Zero;
                    Fraction perpZ = Fraction.One;
                    if (dstCell >= 0)
                    {
                        Fraction dxFlow = (originX + Fraction.Of((dstCell % GridSide) * CellSizeInt)) - bestX;
                        Fraction dzFlow = (originZ + Fraction.Of((dstCell / GridSide) * CellSizeInt)) - bestZ;
                        Fraction lenFlow = (dxFlow * dxFlow + dzFlow * dzFlow).Sqrt();
                        if (lenFlow > F1e_4)
                        {
                            perpX = -dzFlow / lenFlow;
                            perpZ = dxFlow / lenFlow;
                        }
                    }

                    Fraction confiningRaw = SampleConfiningRaw(
                        bestX, bestZ, bestRaw, perpX, perpZ, estBedHalfW, freeboard);
                    nodeConfiningRaw[idx] = confiningRaw;
                    nodeFreeboard[idx] = freeboard;
                    nodeWaterY[idx] = (confiningRaw - freeboard).LimitTo(F0_55, FMaxElev);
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

            if (discharge[c] > chainUpstreamQ[dst])
            {
                chainUpstreamQ[dst] = discharge[c];
                chainUpstream[dst] = c;
            }
            if (!aLake)
            {
                if (discharge[c] >= FMinRillQ)
                    streamInCount[dst]++;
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
                    nodeWaterY[dst] = maxDown.LimitTo(F0_55, FMaxElev);
            }
        }

        // Reverse smoothing pass: ensure upstream nodes stay >= downstream while remaining strictly below confining banks.
        for (int p = topoTail - 1; p >= 0; p--)
        {
            int c = topoOrder[p];
            if (!isStreamNode[c] || hasLake[c]) continue;
            int dst = flowTo[c];
            if (dst < 0 || !isStreamNode[dst]) continue;
            if (nodeWaterY[c] < nodeWaterY[dst] + F0_01)
            {
                Fraction lifted = nodeWaterY[dst] + F0_01;
                Fraction maxBankY = (nodeConfiningRaw[c] - nodeFreeboard[c]).LimitTo(F0_55, FMaxElev);
                nodeWaterY[c] = lifted.Min(maxBankY);
            }
        }

        // Cumulative chain distance from headwaters along dominant stems, propagating inlet chainage
        // across chained standing lakes/tarns to their spillway outlets.
        var lakeMaxInChain = new Fraction[Math.Max(1, nextLakeCompId)];
        for (int pass = 0; pass < 4; pass++)
        {
            for (int p = 0; p < topoTail; p++)
            {
                int c = topoOrder[p];
                if (!isStreamNode[c]) continue;
                if (hasLake[c])
                {
                    int lid = lakeCompId[c];
                    nodeChainDist[c] = lid >= 0 ? lakeMaxInChain[lid] : Fraction.Zero;
                    continue;
                }
                int up = chainUpstream[c];
                if (up >= 0)
                {
                    Fraction ddx = nodeX[c] - nodeX[up];
                    Fraction ddz = nodeZ[c] - nodeZ[up];
                    nodeChainDist[c] = nodeChainDist[up] + (ddx * ddx + ddz * ddz).Sqrt();
                }
                else if (lakeOutletFallbackComp[c] >= 0)
                {
                    nodeChainDist[c] = lakeMaxInChain[lakeOutletFallbackComp[c]];
                }
                else
                {
                    nodeChainDist[c] = Fraction.Zero;
                }

                int dst = flowTo[c];
                if (dst >= 0 && hasLake[dst])
                {
                    int lid = lakeCompId[dst];
                    if (lid >= 0 && nodeChainDist[c] > lakeMaxInChain[lid])
                        lakeMaxInChain[lid] = nodeChainDist[c];
                }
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
            var ptX = new Fraction[20];
            var ptZ = new Fraction[20];
            var ptRaw = new Fraction[20];
            var ptWaterY = new Fraction[20];
            var ptArc = new Fraction[20];
            var ptInLake = new bool[20];

            for (int ix = cMin; ix <= cMax; ix++)
            {
                int c = row + ix;
                Fraction qA = discharge[c];
                if (!isChannelCell[c] || qA < F0_010)
                    continue;
                int dst = flowTo[c];
                if (dst < 0)
                    continue;

                bool aLake = hasLake[c];
                bool bLake = hasLake[dst];
                if (aLake && bLake)
                    continue;
                // A single isolated shoreline cell with no upstream channel entering a lake/tarn is sheet runoff,
                // not a multi-reach stream (avoids emitting 2 m shoreline stubs around alpine tarns).
                if (!aLake && bLake && chainUpstream[c] < 0)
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

                // Confluence discharge physics: incoming tributaries hold their own upstream Q all the
                // way into the confluence (never pre-inflating before they meet), and the outgoing stem
                // widens smoothly downstream of the join from dominantIncomingQ to combined discharge[c].
                bool startIsConfluence = !aLake && streamInCount[c] >= 2 && bestUpstreamQ[c] >= FMinRillQ;
                bool endIsConfluence = !bLake && streamInCount[dst] >= 2;
                Fraction qLinkStart = startIsConfluence ? bestUpstreamQ[c] : qA;
                Fraction qLinkMid = qA;
                Fraction qLinkEnd = endIsConfluence ? qA : (qA > discharge[dst] ? qA : discharge[dst]);
                Fraction qB = qLinkEnd;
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
                if (!aLake)
                {
                    Fraction maxA = (nodeConfiningRaw[c] - nodeFreeboard[c]).LimitTo(F0_55, FMaxElev);
                    if (aWater > maxA) aWater = maxA;
                }
                if (!bLake)
                {
                    Fraction maxB = (nodeConfiningRaw[dst] - nodeFreeboard[dst]).LimitTo(F0_55, FMaxElev);
                    if (bWater > maxB) bWater = maxB;
                }
                if (bWater > aWater)
                {
                    if (!aLake)
                    {
                        Fraction maxA = (nodeConfiningRaw[c] - nodeFreeboard[c]).LimitTo(F0_55, FMaxElev);
                        aWater = bWater.Min(maxA);
                    }
                    if (bWater > aWater)
                        bWater = aWater;
                }

                int subCount;
                Fraction invSub;
                if (couloirWaypoints.TryGetValue(c, out (Fraction X, Fraction Z)[]? wps) && wps.Length > 0)
                {
                    // Route directly through the traced continuous sub-grid couloir floor, skipping
                    // any waypoint nearly coincident (< 2.0 m) with start/end nodes so links join with zero gap.
                    ptX[0] = ax;
                    ptZ[0] = az;
                    ptRaw[0] = rawA;
                    ptWaterY[0] = aWater;
                    int kept = 0;
                    for (int k = 0; k < wps.Length && kept < 16; k++)
                    {
                        Fraction wxp = wps[k].X;
                        Fraction wzp = wps[k].Z;
                        Fraction daSq = (wxp - ax) * (wxp - ax) + (wzp - az) * (wzp - az);
                        Fraction dbSq = (wxp - bx) * (wxp - bx) + (wzp - bz) * (wzp - bz);
                        if (daSq < F4 || dbSq < F4)
                            continue;
                        kept++;
                        ptX[kept] = wxp;
                        ptZ[kept] = wzp;
                        ptRaw[kept] = SampleRawElevation(wxp, wzp);
                    }
                    subCount = kept + 1;
                    invSub = Fraction.One / Fraction.Of(subCount);
                    ptX[subCount] = bx;
                    ptZ[subCount] = bz;
                    ptRaw[subCount] = rawB;
                    ptWaterY[subCount] = bWater;
                }
                else
                {
                    // Pure-geometry valley-guided polyline (identical across macro-tile seams!):
                    // damped Hermite centerline refined by minimum-barrier cross-valley DP checking
                    // both knot and chord-midpoint raw elevation so channels route naturally around rock spurs.
                    ComputeNodeTangent(c, dst, geomUpstream[c], flowTo[c], nodeX, nodeZ, segDx / segLen, segDz / segLen, out Fraction tax, out Fraction taz);
                    ComputeNodeTangent(dst, flowTo[dst], geomUpstream[dst], flowTo[dst], nodeX, nodeZ, segDx / segLen, segDz / segLen, out Fraction tbx, out Fraction tbz);
                    Fraction tangentScale = segLen * F0_25;

                    Fraction rawDrop = (rawA - rawB).Abs();
                    if (aLake ^ bLake)
                    {
                        // Fine ~3.0–3.8 m spacing on shoreline-crossing links so we trim cleanly at the shore
                        // and keep at most one gentle ~2–4 m shoreline transition sub-segment.
                        subCount = Math.Clamp((segLen / F3_5).CeilingToInt(), 6, 10);
                    }
                    else
                    {
                        subCount = Math.Clamp((segLen / F6).CeilingToInt(), 4, 7);
                        if (rawDrop > F4_5 && subCount < 6)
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
                    invSub = Fraction.One / Fraction.Of(subCount);

                    if (aLake ^ bLake)
                    {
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
                            Fraction rawLinear = rawA + (rawB - rawA) * u;

                            Fraction bestPx = hx;
                            Fraction bestPz = hz;
                            Fraction bestPRaw = SampleRawElevation(hx, hz);
                            Fraction bestScore = TroughFitScore(bestPRaw, rawLinear, Fraction.Zero);
                            if (bestScore > F0_35)
                            {
                                for (int oi = 1; oi <= 4; oi++)
                                {
                                    Fraction off = ValleyPolyOffsets[oi];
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

                            ptX[k] = bestPx;
                            ptZ[k] = bestPz;
                            ptRaw[k] = bestPRaw;
                        }
                    }
                    else
                    {
                        int numOff = ValleyPolyOffsets.Length;
                        int interiorCount = subCount - 1;
                        var candX = new Fraction[subCount + 1, numOff];
                        var candZ = new Fraction[subCount + 1, numOff];
                        var candRaw = new Fraction[subCount + 1, numOff];
                        var sliceRefRaw = new Fraction[subCount + 1];
                        sliceRefRaw[0] = rawA;
                        sliceRefRaw[subCount] = rawB;
                        candX[0, 0] = ax;
                        candZ[0, 0] = az;
                        candRaw[0, 0] = rawA;
                        candX[subCount, 0] = bx;
                        candZ[subCount, 0] = bz;
                        candRaw[subCount, 0] = rawB;

                        bool anySpur = false;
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
                            Fraction rawLin = rawA + (rawB - rawA) * u;
                            sliceRefRaw[k] = rawLin;

                            Fraction centerRaw = SampleRawElevation(hx, hz);
                            candX[k, 0] = hx;
                            candZ[k, 0] = hz;
                            candRaw[k, 0] = centerRaw;
                            if (centerRaw - rawLin > F0_15 || centerRaw - rawA > F0_12)
                                anySpur = true;
                        }

                        if (!anySpur)
                        {
                            for (int k = 1; k < subCount; k++)
                            {
                                ptX[k] = candX[k, 0];
                                ptZ[k] = candZ[k, 0];
                                ptRaw[k] = candRaw[k, 0];
                            }
                        }
                        else
                        {
                            // Center cross-valley candidate slices along the straight chord when skirting a spur
                            // so ±20.5 m offsets search symmetrically around the ridge without Hermite tangent overshoot.
                            u = Fraction.Zero;
                            for (int k = 1; k < subCount; k++)
                            {
                                u = u + invSub;
                                Fraction lx = ax + segDx * u;
                                Fraction lz = az + segDz * u;
                                candX[k, 0] = lx;
                                candZ[k, 0] = lz;
                                candRaw[k, 0] = SampleRawElevation(lx, lz);
                                for (int oi = 1; oi < numOff; oi++)
                                {
                                    Fraction off = ValleyPolyOffsets[oi];
                                    Fraction cxCand = lx + basePerpX * off;
                                    Fraction czCand = lz + basePerpZ * off;
                                    candX[k, oi] = cxCand;
                                    candZ[k, oi] = czCand;
                                    candRaw[k, oi] = SampleRawElevation(cxCand, czCand);
                                }
                            }

                            var dpCost = new Fraction[subCount, numOff];
                            var dpPrev = new int[subCount, numOff];
                            Fraction ridgeCeil = rawA + F0_12;
                            Fraction maxLatStep = F9;
                            Fraction linkUnitX = segDx / segLen;
                            Fraction linkUnitZ = segDz / segLen;
                            Fraction q1Frac = Fraction.Of(0.25);
                            Fraction q3Frac = Fraction.Of(0.75);

                            Fraction EdgeBarrierCost(
                                Fraction x0, Fraction z0, Fraction r0, Fraction ref0, Fraction off0,
                                Fraction x1, Fraction z1, Fraction r1, Fraction ref1, Fraction off1)
                            {
                                Fraction latJump = (off1 - off0).Abs();
                                if (latJump > maxLatStep)
                                    return FMaxElev;
                                Fraction forwardProj = (x1 - x0) * linkUnitX + (z1 - z0) * linkUnitZ;
                                if (forwardProj < F0_5)
                                    return FMaxElev;

                                Fraction dxE = x1 - x0;
                                Fraction dzE = z1 - z0;
                                Fraction rQ1 = SampleRawElevation(x0 + dxE * q1Frac, z0 + dzE * q1Frac);
                                Fraction rMid = SampleRawElevation((x0 + x1) * F0_5, (z0 + z1) * F0_5);
                                Fraction rQ3 = SampleRawElevation(x0 + dxE * q3Frac, z0 + dzE * q3Frac);

                                Fraction dRef = ref1 - ref0;
                                Fraction refMid = ref0 + dRef * F0_5;

                                Fraction peakRaw = r1.Max(rQ1).Max(rMid).Max(rQ3);
                                Fraction uphillClimb = (peakRaw - r0).LimitTo(Fraction.Zero, FMaxElev);
                                Fraction aboveStart = (peakRaw - ridgeCeil).LimitTo(Fraction.Zero, FMaxElev);
                                Fraction riseVsChord = ((r1 - ref1).Max(rMid - refMid)).LimitTo(Fraction.Zero, FMaxElev);
                                return uphillClimb * F6
                                    + aboveStart * F6
                                    + riseVsChord * F0_40
                                    + latJump * latJump * F0_015
                                    + off1.Abs() * F0_01;
                            }

                            for (int i = 0; i < numOff; i++)
                            {
                                dpPrev[1, i] = 0;
                                dpCost[1, i] = EdgeBarrierCost(
                                    ax, az, rawA, sliceRefRaw[0], Fraction.Zero,
                                    candX[1, i], candZ[1, i], candRaw[1, i], sliceRefRaw[1], ValleyPolyOffsets[i]);
                            }

                            for (int k = 2; k < subCount; k++)
                            {
                                for (int i = 0; i < numOff; i++)
                                {
                                    Fraction best = FMaxElev;
                                    int bestPrev = 0;
                                    for (int j = 0; j < numOff; j++)
                                    {
                                        Fraction edge = EdgeBarrierCost(
                                            candX[k - 1, j], candZ[k - 1, j], candRaw[k - 1, j], sliceRefRaw[k - 1], ValleyPolyOffsets[j],
                                            candX[k, i], candZ[k, i], candRaw[k, i], sliceRefRaw[k], ValleyPolyOffsets[i]);
                                        Fraction total = dpCost[k - 1, j] + edge;
                                        if (total < best)
                                        {
                                            best = total;
                                            bestPrev = j;
                                        }
                                    }
                                    dpCost[k, i] = best;
                                    dpPrev[k, i] = bestPrev;
                                }
                            }

                            int bestLast = 0;
                            Fraction bestTotal = FMaxElev;
                            for (int j = 0; j < numOff; j++)
                            {
                                Fraction tail = EdgeBarrierCost(
                                    candX[interiorCount, j], candZ[interiorCount, j], candRaw[interiorCount, j], sliceRefRaw[interiorCount], ValleyPolyOffsets[j],
                                    bx, bz, rawB, sliceRefRaw[subCount], Fraction.Zero);
                                Fraction total = dpCost[interiorCount, j] + tail;
                                if (total < bestTotal)
                                {
                                    bestTotal = total;
                                    bestLast = j;
                                }
                            }

                            int curOff = bestLast;
                            for (int k = interiorCount; k >= 1; k--)
                            {
                                ptX[k] = candX[k, curOff];
                                ptZ[k] = candZ[k, curOff];
                                ptRaw[k] = candRaw[k, curOff];
                                curOff = dpPrev[k, curOff];
                            }
                        }
                    }
                }

                // Classify which knots sit inside a standing lake basin so lake interiors are trimmed cleanly
                // and dry/shoreline knots strictly obey waterY <= raw + 0.16 without lifting into mid-air.
                if (linkNearLake)
                {
                    for (int k = 0; k <= subCount; k++)
                    {
                        if (k == 0)
                        {
                            ptInLake[0] = aLake;
                            continue;
                        }
                        if (k == subCount)
                        {
                            ptInLake[subCount] = bLake;
                            continue;
                        }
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

                Fraction estMidQ = ((qA + qB) * F0_5).LimitTo(FMinRillQ, FMaxElev);
                Fraction estMidMeanDepth = (F0_14 * estMidQ.Pow(F0_36)).LimitTo(F0_06, F0_90);
                Fraction estMidCenterDepth = estMidMeanDepth * F1_5;
                Fraction linkFreeboard = BankFreeboardM(estMidCenterDepth);
                Fraction estMidBedHalfW = (FHeyThorneWidthCoeff * estMidQ.Pow(F0_5) * F0_5).Max(MinResolvableBedHalfWidthFraction);

                ptArc[0] = Fraction.Zero;
                for (int k = 1; k <= subCount; k++)
                {
                    Fraction dkx = ptX[k] - ptX[k - 1];
                    Fraction dkz = ptZ[k] - ptZ[k - 1];
                    ptArc[k] = ptArc[k - 1] + (dkx * dkx + dkz * dkz).Sqrt();
                }

                // Longitudinal hydraulic grading: follow a continuous downhill grade between endpoints
                // while never exceeding confining bank elevation minus seasonal bankfull freeboard.
                for (int k = 1; k < subCount; k++)
                {
                    if (ptInLake[k])
                        continue;

                    Fraction tdx = ptX[k + 1] - ptX[k - 1];
                    Fraction tdz = ptZ[k + 1] - ptZ[k - 1];
                    Fraction tLen = (tdx * tdx + tdz * tdz).Sqrt();
                    Fraction pX = tLen > F1e_4 ? -tdz / tLen : Fraction.Zero;
                    Fraction pZ = tLen > F1e_4 ? tdx / tLen : Fraction.One;

                    Fraction confiningRaw = SampleConfiningRaw(
                        ptX[k], ptZ[k], ptRaw[k], pX, pZ, estMidBedHalfW, linkFreeboard);
                    Fraction natWater = (confiningRaw - linkFreeboard).LimitTo(F0_55, FMaxElev);
                    Fraction hi = (ptWaterY[k - 1] - F0_005).Min(natWater);

                    Fraction remTotal = ptArc[subCount] - ptArc[k - 1];
                    Fraction remStep = ptArc[k] - ptArc[k - 1];
                    Fraction tStep = remTotal > F1e_4 ? (remStep / remTotal).Limit01() : Fraction.Zero;
                    Fraction gradedTarget = ptWaterY[k - 1] + (bWater - ptWaterY[k - 1]) * tStep;
                    // Cut straight through local bumps <= 0.85 m while hugging steep convex mountain spurs/cliffs
                    // without tunneling deep vertical slot chasms.
                    Fraction profileTarget = gradedTarget.Max(natWater - F0_85);
                    Fraction lo = bWater + F0_005 * Fraction.Of(subCount - k);
                    Fraction wy = hi >= lo ? profileTarget.LimitTo(lo, hi) : hi;
                    ptWaterY[k] = wy.LimitTo(F0_55, FMaxElev);
                }

                // For lake inlets (!aLake && bLake), ensure the last dry bank knot meets the lake surface
                // smoothly without rising above ground.
                if (!aLake && bLake)
                {
                    Fraction targetLakeY = lakeSurface[dst];
                    for (int k = subCount - 1; k >= 0; k--)
                    {
                        if (!ptInLake[k])
                        {
                            if (ptWaterY[k] < targetLakeY)
                                ptWaterY[k] = targetLakeY.Min((ptRaw[k] - F0_02).LimitTo(F0_55, FMaxElev));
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
                Fraction chainCursor = nodeChainDist[c];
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

                    Fraction EvalLinkQ(Fraction f)
                    {
                        if (!startIsConfluence)
                            return qLinkStart + (qLinkEnd - qLinkStart) * f;
                        // Widen smoothly over the first 45% downstream of the confluence merge.
                        if (f < F0_45)
                            return qLinkStart + (qLinkMid - qLinkStart) * (f / F0_45);
                        Fraction rem = (f - F0_45) / F0_55;
                        return qLinkMid + (qLinkEnd - qLinkMid) * rem;
                    }
                    Fraction q0 = EvalLinkQ(fracK);
                    Fraction q1 = EvalLinkQ(nextFracK);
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
            if (!hasLake[c] && linkSegs[0].AWaterY < resolvedNodeY[c])
                resolvedNodeY[c] = linkSegs[0].AWaterY;
            if (!hasLake[c] && resolvedNodeY[c] < linkSegs[0].AWaterY)
            {
                Fraction capY = resolvedNodeY[c];
                for (int i = 0; i < linkSegs.Count; i++)
                {
                    StreamSegment s = linkSegs[i];
                    if (s.AWaterY <= capY)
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
                    resolvedNodeY[dst] = endY;
            }
        }

        // Align all incoming tributary terminal endpoints smoothly down to resolvedNodeY[dst]
        // so consecutive reaches and confluences meet with zero vertical water-surface step.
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
            Fraction targetY = resolvedNodeY[dst];
            if (linkSegs[lastIdx].BWaterY > targetY)
            {
                // Ramp smoothly over the final up to 2 sub-segments into the confluence water level.
                int startBlend = Math.Max(0, lastIdx - 1);
                Fraction yTop = linkSegs[startBlend].AWaterY;
                if (yTop < targetY)
                    yTop = targetY;
                int span = lastIdx - startBlend + 1;
                for (int i = startBlend; i <= lastIdx; i++)
                {
                    Fraction f0 = Fraction.Of(i - startBlend) / Fraction.Of(span);
                    Fraction f1 = Fraction.Of(i - startBlend + 1) / Fraction.Of(span);
                    Fraction segA = i == startBlend ? linkSegs[i].AWaterY : (yTop + (targetY - yTop) * f0);
                    Fraction segB = i == lastIdx ? targetY : (yTop + (targetY - yTop) * f1);
                    if (segB > segA) segB = segA;
                    linkSegs[i] = linkSegs[i].WithWaterY(segA, segB);
                }
            }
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

        Fraction midQ = ((q0 + q1) * F0_5).LimitTo(FMinRillQ, FMaxElev);
        Fraction midMeanDepth = (F0_14 * midQ.Pow(F0_36)).LimitTo(F0_06, F0_90);
        Fraction midFreeboard = BankFreeboardM(midMeanDepth * F1_5);
        Fraction midBedHalfW = (FHeyThorneWidthCoeff * midQ.Pow(F0_5) * F0_5).Max(MinResolvableBedHalfWidthFraction);
        Fraction perpX = -dz / len;
        Fraction perpZ = dx / len;
        Fraction confiningMid = inLakeMid
            ? rawMid
            : SampleConfiningRaw(mx, mz, rawMid, perpX, perpZ, midBedHalfW, midFreeboard);
        Fraction maxMidWaterY = (confiningMid - midFreeboard).LimitTo(F0_55, FMaxElev);

        bool tooLong = len > FMaxSubSegmentLength;
        bool concaveSag = !inLakeMid && (myLinear > maxMidWaterY + F0_04);
        bool isCliffDrop = (y0 - y1) > FCliffBrowDropThreshold && (rawMid - myLinear) > F0_5;
        bool convexBrow = !inLakeMid && (rawMid - myLinear > FConvexBrowSubdivideMeters) && (isCliffDrop || len >= F3_5);

        if ((tooLong || concaveSag || convexBrow) && depth < 5 && len >= F0_60)
        {
            Fraction ym;
            if (inLakeMid)
            {
                ym = midLakeY.Min(y0);
            }
            else if (isCliffDrop)
            {
                // True steep canyon cliff brow / waterfall lip: hug the lower cliff shoulder without floating.
                ym = maxMidWaterY.LimitTo(y1, y0);
            }
            else
            {
                // Local dirt hummock / convex bump or graded reach: cut smoothly along the graded hydraulic
                // line, lowering only where confining bank rims drop below the graded chord.
                ym = myLinear.Min(maxMidWaterY).Max(maxMidWaterY - F0_95).LimitTo(y1, y0).Min(maxMidWaterY).LimitTo(F0_55, y0);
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

        // Final micro-cliff leaf guard: keep water surface strictly below confining bank rims without overshooting.
        if (!inLakeMid && y0 > y1 && ((y0 + y1) * F0_5 > maxMidWaterY))
        {
            Fraction cappedY1 = maxMidWaterY.LimitTo(F0_55, y0);
            if (cappedY1 < y1)
                y1 = cappedY1;
        }

        dest.Add(BuildStreamSegment(0, x0, z0, y0, q0, x1, z1, y1, q1, ch0, ch1));
    }

    private static Fraction TroughFitScore(Fraction rawElev, Fraction rawLinear, Fraction offsetMeters)
    {
        Fraction riseAbove = (rawElev - rawLinear).LimitTo(Fraction.Zero, FMaxElev);
        // Water follows the lowest natural gully trough: strongly avoid climbing over rock ribs/spires
        // above the chord while only lightly favoring small lateral offsets so streams curve cleanly around outcrops.
        Fraction excessRise = (riseAbove - F0_25).LimitTo(Fraction.Zero, FMaxElev);
        return excessRise * F4_5 + riseAbove * F0_90 + offsetMeters.Abs() * F0_06;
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
        Fraction aWidth = wMid * r0.Sqrt();
        Fraction bWidth = wMid * r1.Sqrt();
        Fraction aMeanDepth = dMid * r0.Pow(F0_38);
        Fraction bMeanDepth = dMid * r1.Pow(F0_38);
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
        Fraction pad = SegmentMaxOuterSpan(in seg) + F0_60;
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
}
