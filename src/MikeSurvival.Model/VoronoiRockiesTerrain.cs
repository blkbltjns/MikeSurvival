using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

/// <summary>
/// Authoritative terrain, hydrology, and glacial cirque sample from <see cref="VoronoiRockiesTerrain"/>
/// at a continuous world (X, Z) coordinate in true 1:1 Colorado Rockies scale.
/// </summary>
public readonly struct VoronoiRockiesSample
{
    public Meter ElevationAslMeters { get; }
    public Meter LocalElevationMeters { get; }
    public AreaM2 DrainageAreaM2 { get; }
    public DischargeM3PerSec MeanAnnualDischargeM3PerSec { get; }
    public Meter CirqueTarnDepthMeters { get; }
    public Meter CirqueTarnSurfaceAslMeters { get; }
    public bool HasCirqueTarn => CirqueTarnDepthMeters > Meter.Create(0.25);

    public VoronoiRockiesSample(
        Meter elevationAslMeters,
        Meter localElevationMeters,
        AreaM2 drainageAreaM2,
        DischargeM3PerSec meanAnnualDischargeM3PerSec,
        Meter cirqueTarnDepthMeters,
        Meter cirqueTarnSurfaceAslMeters)
    {
        ElevationAslMeters = elevationAslMeters;
        LocalElevationMeters = localElevationMeters;
        DrainageAreaM2 = drainageAreaM2;
        MeanAnnualDischargeM3PerSec = meanAnnualDischargeM3PerSec;
        CirqueTarnDepthMeters = cirqueTarnDepthMeters;
        CirqueTarnSurfaceAslMeters = cirqueTarnSurfaceAslMeters;
    }
}

/// <summary>
/// Contiguous read-only patch of frozen <see cref="VoronoiRockiesTerrain"/> resampled L2 (18 m) grid samples
/// covering a requested world bounding box (plus 2-cell Catmull-Rom border), exported directly for GPU Stage B
/// compute with zero sector math and zero seam blending.
/// </summary>
public readonly struct VoronoiResamplePatchSnapshot
{
    public Meter GridOriginXMeters { get; }
    public Meter GridOriginZMeters { get; }
    public Meter GridSpacingMeters { get; }
    public int GridWidth { get; }
    public int GridHeight { get; }
    public Fraction[] ElevM { get; }
    public Fraction[] DischargeM3s { get; }
    public Fraction[] TarnDepthM { get; }

    public VoronoiResamplePatchSnapshot(
        Meter gridOriginXMeters,
        Meter gridOriginZMeters,
        Meter gridSpacingMeters,
        int gridWidth,
        int gridHeight,
        Fraction[] elevM,
        Fraction[] dischargeM3s,
        Fraction[] tarnDepthM)
    {
        GridOriginXMeters = gridOriginXMeters;
        GridOriginZMeters = gridOriginZMeters;
        GridSpacingMeters = gridSpacingMeters;
        GridWidth = gridWidth;
        GridHeight = gridHeight;
        ElevM = elevM;
        DischargeM3s = dischargeM3s;
        TarnDepthM = tarnDepthM;
    }
}

/// <summary>
/// Infinite-world deterministic 1:1 Colorado Rockies tectonic, fluvial, and glacial terrain engine
/// built on a globally shift-invariant jittered Delaunay/Voronoi landscape evolution mesh
/// (Braun &amp; Willett 2013 implicit Voronoi stream-power incision + Roering nonlinear hillslope creep +
/// elevation-coupled parabolic glacial U-valleys above 2,750 m ASL with unglaciated V-shaped lower canyons +
/// Hooke 1991 rotational-sliding N/NE headwater cirque tarns behind preserved riegel sills).
///
/// World-aligned solve domains use a fixed dependency order for their 27-node collars. Once solved,
/// their L3 nodes and resampled L2 surface remain immutable, including across exploration frontiers.
/// </summary>
public sealed class VoronoiRockiesTerrain : IDisposable
{
    // Public physical scale constants (1:1 Colorado Rockies, zero vertical compression, rooted in WorldGrid).
    public static readonly Meter DefaultValleyDatumAslMeters = Meter.Create(2400.0);
    public static readonly Meter NodeSpacingMeters = WorldGrid.L3Meters;             // 54 m
    public static readonly Meter PlayerSectorSpanMeters = WorldGrid.L8Meters;        // 13,122 m (243 x 243 L3 nodes)
    public static readonly Meter ResampleGridSpacingMeters = WorldGrid.L2Meters;     // 18 m (exact 3 x 3 sub-lattice of L3)

    private const int PlayerSectorNodes = WorldGrid.L3PerL8Axis;                     // 243 L3 nodes per L8 axis
    private const int SolveApronNodes = WorldGrid.L3PerL6Axis;                       // 27 L3 nodes = 1,458 m (L6) open solve apron
    private const int FrozenCollarNodes = WorldGrid.L3PerL6Axis;                     // 27 L3 nodes = 1,458 m (L6) frozen collar
    private const int L2PerL3Axis = 3;                                               // 54 m / 18 m = 3
    private const int L3PageSide = WorldGrid.L3PerL6Axis;                            // 27 x 27 L3 nodes = 1,458 m (L6) storage page
    private const int L3PageArea = L3PageSide * L3PageSide;                          // 729 nodes per L3 storage page
    private const int L2PageSide = 27;                                               // 27 x 27 L2 samples = 486 m (L5) storage page
    private const int L2PageArea = L2PageSide * L2PageSide;                          // 729 samples per L2 storage page
    private const int BatchFlushThreshold = 4;                                       // Auto-coalesce FIFO batch when >= 4 pending items
    private const int OuterSolveSpanNodes = PlayerSectorNodes / 3;                   // L7 per outer domain axis
    private const int MaxSolveSpanL3Nodes = PlayerSectorNodes + 8;                   // 251 L3 nodes (fits full L8 + Catmull-Rom stencil in 1 pass)
    private const int FluvialSteps = 20;
    private const int ImplicitDiffusionIters = 5;

    private static readonly Meter HalfL6Meters = WorldGrid.HalfSideMeters(WorldGridLevel.L6); // 729 m
    private static readonly Meter HalfL8Meters = WorldGrid.HalfSideMeters(WorldGridLevel.L8); // 6,561 m
    private static readonly Meter HalfL9Meters = WorldGrid.HalfSideMeters(WorldGridLevel.L9); // 19,683 m

    // Landscape evolution physical parameters (calibrated G12_rockies_winner hybrid).
    private static readonly WorldYears TotalFluvialYears = WorldYears.Years(1_680_000.0);
    private static readonly ErodibilityPerYear BaseStreamPowerKPerYr = ErodibilityPerYear.PerYear(4.50e-6);
    private static readonly AreaM2 ChannelInitAreaM2 = AreaM2.SquareMeters(58_000.0);
    private static readonly DiffusivityM2PerYear MontaneSoilKappaM2PerYr = DiffusivityM2PerYear.M2PerYear(0.88);
    private static readonly DiffusivityM2PerYear SoilKappaM2PerYr = DiffusivityM2PerYear.M2PerYear(0.24);
    private static readonly DiffusivityM2PerYear RockKappaM2PerYr = DiffusivityM2PerYear.M2PerYear(0.014);
    private static readonly Fraction SoilCriticalSlope = Fraction.Of(0.46);
    private static readonly Fraction SoilCriticalSlopeSq = SoilCriticalSlope * SoilCriticalSlope;
    private static readonly Meter ElaNorthAslMeters = Meter.Create(3280.0);
    private static readonly Meter ElaSouthAslMeters = Meter.Create(3500.0);
    private static readonly Meter GlacialTerminusMinAslMeters = Meter.Create(2750.0); // ~9,022 ft: U-valleys above, V-canyons below
    private static readonly Fraction GlacialValleyWidthScale = Fraction.Of(1.38);
    private static readonly Fraction GlacialValleyDepthScale = Fraction.Of(1.24);
    private static readonly Meter CirqueQuarryDepthMeters = Meter.Create(16.0);
    private static readonly Meter MontaneSpurAmpMeters = Meter.Create(3.4);
    private static readonly Meter MontaneKnollAmpMeters = Meter.Create(0.35);
    private static readonly Meter MontaneHummockAmpMeters = Meter.Zero;
    private static readonly Meter AlpineMicroAreteAmpMeters = Meter.Create(10.0);
    private static readonly Meter FineCragAmpMeters = Meter.Create(2.4);

    // Precomputed dimensionless constants (strict MikeSurvival.Units composition, zero bare double locals).
    private static readonly Fraction F0 = Fraction.Zero;
    private static readonly Fraction F1 = Fraction.One;
    private static readonly Fraction F2 = Fraction.Of(2.0);
    private static readonly Fraction F3 = Fraction.Of(3.0);
    private static readonly Fraction F4 = Fraction.Of(4.0);
    private static readonly Fraction F5 = Fraction.Of(5.0);
    private static readonly Fraction F6 = Fraction.Of(6.0);
    private static readonly Fraction F10 = Fraction.Of(10.0);
    private static readonly Fraction F15 = Fraction.Of(15.0);
    private static readonly Fraction F30 = Fraction.Of(30.0);
    private static readonly Fraction F0_5 = Fraction.Of(0.5);
    private static readonly Fraction F0_25 = Fraction.Of(0.25);
    private static readonly Fraction F0_35 = Fraction.Of(0.35);
    private static readonly Fraction F0_38 = Fraction.Of(0.38);
    private static readonly Fraction F0_45 = Fraction.Of(0.45);
    private static readonly Fraction F0_55 = Fraction.Of(0.55);
    private static readonly Fraction F0_60 = Fraction.Of(0.60);
    private static readonly Fraction F0_65 = Fraction.Of(0.65);
    private static readonly Fraction F0_76 = Fraction.Of(0.76);
    private static readonly Fraction F0_80 = Fraction.Of(0.80);
    private static readonly Fraction F0_90 = Fraction.Of(0.90);
    private static readonly Fraction InvThree = Fraction.Of(1.0 / 3.0);
    private static readonly Fraction InvTwoPow31 = Fraction.Of(1.0 / 2147483648.0);
    private static readonly Fraction Inv1_45 = Fraction.Of(1.0 / 1.45);
    private static readonly Fraction Sqrt2 = Fraction.Of(1.4142135623730951);
    private static readonly Fraction RotCos37 = Fraction.Of(0.8);
    private static readonly Fraction RotSin37 = Fraction.Of(0.6);
    private static readonly Fraction TrendCos = Fraction.Of(0.927);
    private static readonly Fraction TrendSin = Fraction.Of(0.375);
    private static readonly Fraction TinyEps = Fraction.Of(1e-12);
    private static readonly Fraction NegBaryEps = Fraction.Of(-1e-4);
    private static readonly Fraction InvNodeSpacing = F1 / NodeSpacingMeters.Meters();
    private static readonly Fraction InvResampleSpacing = F1 / ResampleGridSpacingMeters.Meters();
    private static readonly Fraction F1e_8 = Fraction.Of(1e-8);
    private static readonly Fraction F1e_4 = Fraction.Of(1e-4);
    private static readonly Fraction F1e_3 = Fraction.Of(1e-3);
    private static readonly Fraction F0_012 = Fraction.Of(0.012);
    private static readonly Fraction F0_04 = Fraction.Of(0.04);
    private static readonly Fraction F0_10 = Fraction.Of(0.10);
    private static readonly Fraction F0_20 = Fraction.Of(0.20);
    private static readonly Fraction F0_28 = Fraction.Of(0.28);
    private static readonly Fraction F0_72 = Fraction.Of(0.72);
    private static readonly Fraction F1_65 = Fraction.Of(1.65);
    private static readonly Fraction F2520 = Fraction.Of(2520.0);
    private static readonly Fraction F2920 = Fraction.Of(2920.0);
    private static readonly Fraction F2980 = Fraction.Of(2980.0);
    private static readonly Fraction F3060 = Fraction.Of(3060.0);
    private static readonly Fraction F3260 = Fraction.Of(3260.0);
    private static readonly Fraction F3380 = Fraction.Of(3380.0);
    private static readonly Fraction F3520 = Fraction.Of(3520.0);
    private static readonly Fraction F3920 = Fraction.Of(3920.0);
    private static readonly Fraction F0_00050 = Fraction.Of(0.00050);
    private static readonly Fraction F0_0045 = Fraction.Of(0.0045);
    private static readonly Fraction F0_0055 = Fraction.Of(0.0055);
    private static readonly Fraction F0_022 = Fraction.Of(0.022);
    private static readonly Fraction F0_055 = Fraction.Of(0.055);
    private static readonly Fraction F3_7 = Fraction.Of(3.7);
    private static readonly Fraction F8_1 = Fraction.Of(8.1);
    private static readonly Fraction F2_1 = Fraction.Of(2.1);
    private static readonly Fraction F6_4 = Fraction.Of(6.4);
    private static readonly Fraction F2_05 = Fraction.Of(2.05);
    private static readonly Fraction F4_3 = Fraction.Of(4.3);
    private static readonly Fraction F7_2 = Fraction.Of(7.2);
    private static readonly Fraction F1_9 = Fraction.Of(1.9);
    private static readonly Fraction F5_3 = Fraction.Of(5.3);

    // 16 isotropic unit gradient directions for C2 Perlin noise (eliminates axis-aligned grid artifacts).
    private static readonly Fraction[] GradDirX = BuildGradDirs(isSin: false);
    private static readonly Fraction[] GradDirZ = BuildGradDirs(isSin: true);

    // Sparse global storage (pure storage, zero solve boundaries!).
    // _l3Pages is owned exclusively by the single sequential FIFO solve consumer.
    private readonly ConcurrentDictionary<(long, long), IceQuarry> _iceHistory = new();
    internal bool TryIceHistory(long x, long z, out IceQuarry quarry) => _iceHistory.TryGetValue((x, z), out quarry);

    private readonly Dictionary<(long Px, long Pz), L3Page> _l3Pages = new();
    // _l2Pages supports lock-free O(1) concurrent readers while the FIFO worker publishes new samples.
    private readonly ConcurrentDictionary<(long Px, long Pz), L2Page> _l2Pages = new();
    private volatile L2Page? _lastL2Page;
    private int _frozenL3NodeCount;

    // Strict FIFO solve queue drained by a single dedicated StageA-L9 background worker thread (BelowNormal).
    private readonly object _queueLock = new();
    private readonly Queue<SolveRequest> _solveQueue = new();
    private readonly HashSet<(long X, long Z)> _solvedDomains = new(); // Single solve consumer.
    private Thread? _workerThread;
    private bool _workerStarted;
    private bool _drainRunning;
    private volatile bool _stopRequested;
    private bool _hasLastEnqueued;
    private (long MinIx, long MaxIx, long MinIz, long MaxIz) _lastEnqueuedL3Box;

    public int Seed { get; }
    public Meter ValleyDatumAslMeters { get; }

    /// <summary>Total number of committed, permanently frozen L3 (54 m) Voronoi nodes.</summary>
    public int CachedFrozenL3NodeCount => Volatile.Read(ref _frozenL3NodeCount);

    /// <summary>Current number of pending items waiting in the strict FIFO Stage A solve queue.</summary>
    public int PendingSolveQueueCount
    {
        get
        {
            lock (_queueLock)
                return _solveQueue.Count;
        }
    }

    public VoronoiRockiesTerrain(int seed = 42, Meter? valleyDatumAslMeters = null)
    {
        Seed = seed;
        ValleyDatumAslMeters = valleyDatumAslMeters ?? DefaultValleyDatumAslMeters;
    }

    /// <summary>
    /// Samples full elevation, drainage area, mean annual discharge, and cirque tarn state at world (x, z).
    /// Reads lock-free from continuous L2 (18 m) sparse pages via C1 bicubic Catmull-Rom interpolation
    /// (zero fixed world sectors, zero cross-fade seam blending). On first sample, freezes a full L8
    /// player sector; on subsequent frontier misses, incrementally solves an L6 strip seamlessly against
    /// the frozen collar.
    /// </summary>
    public VoronoiRockiesSample SampleAt(Meter xMeters, Meter zMeters)
    {
        Fraction gxF = xMeters.Meters() * InvResampleSpacing;
        Fraction gzF = zMeters.Meters() * InvResampleSpacing;
        long ix = gxF.FloorToLong();
        long iz = gzF.FloorToLong();
        Fraction tx = (gxF - gxF.Floor()).Limit01();
        Fraction tz = (gzF - gzF.Floor()).Limit01();

        if (!TrySampleRawL2(ix, iz, tx, tz, needFull: true, out Fraction elevF, out Fraction areaF, out Fraction qF, out Fraction tarnDepthF, out Fraction tarnSurfF))
        {
            EnsurePointCoverage(xMeters, zMeters);
            TrySampleRawL2(ix, iz, tx, tz, needFull: true, out elevF, out areaF, out qF, out tarnDepthF, out tarnSurfF);
        }

        Meter elevAsl = ApplyMicroFacetsFast(xMeters, zMeters, elevF, qF, tarnDepthF);
        Meter localElev = elevAsl - ValleyDatumAslMeters;
        Meter tarnDepth = SampleTarnDepthMeters(elevAsl, tarnDepthF, tarnSurfF);
        Meter tarnSurf = tarnDepth > Meter.Zero ? Meter.Meters(tarnSurfF) : elevAsl;

        return new VoronoiRockiesSample(
            elevAsl,
            localElev,
            AreaM2.SquareMeters(Fraction.Max(F0, areaF)),
            DischargeM3PerSec.M3PerSec(Fraction.Max(F0, qF)),
            tarnDepth,
            tarnSurf);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Meter SampleElevationAslMeters(Meter xMeters, Meter zMeters)
    {
        Fraction gxF = xMeters.Meters() * InvResampleSpacing;
        Fraction gzF = zMeters.Meters() * InvResampleSpacing;
        long ix = gxF.FloorToLong();
        long iz = gzF.FloorToLong();
        Fraction tx = (gxF - gxF.Floor()).Limit01();
        Fraction tz = (gzF - gzF.Floor()).Limit01();

        // Ultra-fast single-page lock-free C1 bicubic Catmull-Rom path (hits ~85%+ of queries).
        long px0 = WorldGrid.FloorDiv(ix - 1L, L2PageSide);
        long px1 = WorldGrid.FloorDiv(ix + 2L, L2PageSide);
        long pz0 = WorldGrid.FloorDiv(iz - 1L, L2PageSide);
        long pz1 = WorldGrid.FloorDiv(iz + 2L, L2PageSide);
        if (px0 == px1 && pz0 == pz1)
        {
            L2Page? page = GetL2PageFast(px0, pz0);
            if (page != null && page.IsFull)
            {
                int lix = (int)(ix - px0 * L2PageSide);
                int liz = (int)(iz - pz0 * L2PageSide);
                Fraction elevF = SampleBicubicCatmullRomPage(page.ElevM, lix, liz, tx, tz);
                int r0 = liz * L2PageSide + lix;
                int r1 = r0 + L2PageSide;
                Fraction sx = tx * tx * (F3 - F2 * tx);
                Fraction sz = tz * tz * (F3 - F2 * tz);
                Fraction q0 = Lerp(page.DischargeM3s[r0], page.DischargeM3s[r0 + 1], sx);
                Fraction q1 = Lerp(page.DischargeM3s[r1], page.DischargeM3s[r1 + 1], sx);
                Fraction qF = Lerp(q0, q1, sz);
                Fraction td0 = Lerp(page.TarnDepthM[r0], page.TarnDepthM[r0 + 1], sx);
                Fraction td1 = Lerp(page.TarnDepthM[r1], page.TarnDepthM[r1 + 1], sx);
                Fraction tarnDF = Lerp(td0, td1, sz);
                return ApplyMicroFacetsFast(xMeters, zMeters, elevF, qF, tarnDF);
            }
        }

        if (!TrySampleRawL2(ix, iz, tx, tz, needFull: false, out Fraction slowElev, out _, out Fraction slowQ, out Fraction slowTd, out _))
        {
            EnsurePointCoverage(xMeters, zMeters);
            TrySampleRawL2(ix, iz, tx, tz, needFull: false, out slowElev, out _, out slowQ, out slowTd, out _);
        }

        return ApplyMicroFacetsFast(xMeters, zMeters, slowElev, slowQ, slowTd);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Meter SampleLocalElevationMeters(Meter xMeters, Meter zMeters)
        => SampleElevationAslMeters(xMeters, zMeters) - ValleyDatumAslMeters;

    /// <summary>
    /// Lock-free, strictly non-solving horizon elevation query (local meters relative to datum):
    /// reads frozen Stage A L2 (18 m) Catmull-Rom pages wherever covered (within L9), and
    /// evaluates pure O(1) tectonic ridge/basin relief beyond L9 without queuing Voronoi strip solves.
    /// </summary>
    public Meter SampleHorizonElevationLocalMeters(Meter xMeters, Meter zMeters)
    {
        Fraction gxF = xMeters.Meters() * InvResampleSpacing;
        Fraction gzF = zMeters.Meters() * InvResampleSpacing;
        long ix = gxF.FloorToLong();
        long iz = gzF.FloorToLong();
        Fraction tx = (gxF - gxF.Floor()).Limit01();
        Fraction tz = (gzF - gzF.Floor()).Limit01();

        if (TrySampleRawL2(ix, iz, tx, tz, needFull: false, out Fraction slowElev, out _, out Fraction slowQ, out Fraction slowTd, out _))
        {
            Meter elevAsl = ApplyMicroFacetsFast(xMeters, zMeters, slowElev, slowQ, slowTd);
            return elevAsl - ValleyDatumAslMeters;
        }

        (Fraction upliftMPerYr, Fraction erodMult, Meter initElevAsl, _) =
            SampleG12Tectonics(xMeters, zMeters, Seed, ValleyDatumAslMeters);
        // Net tectonic uplift retention over TotalFluvialYears accounting for equilibrium stream/creep denudation.
        Fraction effectiveHorizonYears = TotalFluvialYears.Years() * Fraction.Of(0.58);
        Fraction resistScale = (Fraction.One / Fraction.Max(Fraction.Of(0.45), erodMult)).Pow(Fraction.Of(0.32));
        Fraction elevAslFrac = initElevAsl.Meters() + upliftMPerYr * effectiveHorizonYears * resistScale;
        return Meter.Meters(elevAslFrac) - ValleyDatumAslMeters;
    }

    /// <summary>Checks frozen lake coverage without starting a terrain solve.</summary>
    public bool IsKnownHorizonTarn(Meter xMeters, Meter zMeters)
    {
        if (!TrySampleFrozenHorizon(xMeters, zMeters, out Fraction elev, out _, out Fraction q,
                out Fraction support, out Fraction stage) || support <= F0_25)
            return false;

        return SampleTarnDepthMeters(ApplyMicroFacetsFast(xMeters, zMeters, elev, q, support),
            support, stage) > Meter.Zero;
    }

    /// <summary>Returns frozen drainage area, or zero where terrain has not been solved.</summary>
    public AreaM2 SampleKnownHorizonDrainageAreaM2(Meter xMeters, Meter zMeters)
        => TrySampleFrozenHorizon(xMeters, zMeters, out _, out Fraction area, out _, out _, out _)
            ? AreaM2.SquareMeters(Fraction.Max(F0, area)) : AreaM2.Zero;

    private bool TrySampleFrozenHorizon(Meter xMeters, Meter zMeters, out Fraction elev, out Fraction area,
        out Fraction discharge, out Fraction support, out Fraction stage)
    {
        Fraction gx = xMeters.Meters() * InvResampleSpacing;
        Fraction gz = zMeters.Meters() * InvResampleSpacing;
        long ix = gx.FloorToLong(), iz = gz.FloorToLong();
        return TrySampleRawL2(ix, iz, gx - Fraction.Of(ix), gz - Fraction.Of(iz), needFull: true,
            out elev, out area, out discharge, out support, out stage);
    }

    private static Meter SampleTarnDepthMeters(Meter bedAslMeters, Fraction support, Fraction stageAsl)
    {
        if (support <= F0_25) return Meter.Zero;
        Meter depth = Meter.Meters(stageAsl) - bedAslMeters;
        return depth > Meter.Meters(F0_25) ? depth : Meter.Zero;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AreaM2 SampleDrainageAreaM2(Meter xMeters, Meter zMeters)
        => SampleAt(xMeters, zMeters).DrainageAreaM2;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public DischargeM3PerSec SampleMeanAnnualDischargeM3PerSec(Meter xMeters, Meter zMeters)
        => SampleAt(xMeters, zMeters).MeanAnnualDischargeM3PerSec;

    public bool TrySampleCirqueTarnSurfaceAslMeters(
        Meter xMeters,
        Meter zMeters,
        out Meter waterSurfaceAslMeters,
        out Meter tarnDepthMeters)
    {
        VoronoiRockiesSample sample = SampleAt(xMeters, zMeters);
        if (sample.HasCirqueTarn)
        {
            waterSurfaceAslMeters = sample.CirqueTarnSurfaceAslMeters;
            tarnDepthMeters = sample.CirqueTarnDepthMeters;
            return true;
        }

        waterSurfaceAslMeters = sample.ElevationAslMeters;
        tarnDepthMeters = Meter.Zero;
        return false;
    }

    /// <summary>
    /// Ensures every L3 Voronoi node and L2 (18 m) C1 Catmull-Rom stencil covering
    /// [<paramref name="minXMeters"/>, <paramref name="maxXMeters"/>] x
    /// [<paramref name="minZMeters"/>, <paramref name="maxZMeters"/>] is solved and permanently frozen.
    /// Executes through the strict FIFO solve queue (with automatic queue-flush batching) and waits for completion.
    /// </summary>
    public void EnsureRegionSolved(Meter minXMeters, Meter maxXMeters, Meter minZMeters, Meter maxZMeters)
    {
        ComputeRequiredGridBounds(
            minXMeters, maxXMeters, minZMeters, maxZMeters,
            out long reqL2MinX, out long reqL2MaxX, out long reqL2MinZ, out long reqL2MaxZ,
            out long reqL3MinIx, out long reqL3MaxIx, out long reqL3MinIz, out long reqL3MaxIz);

        // Lock-free early exit when the entire requested L2 Catmull-Rom range is already 100% frozen.
        if (AreAllL2SamplesFrozen(reqL2MinX, reqL2MaxX, reqL2MinZ, reqL2MaxZ))
            return;

        TaskCompletionSource<bool> tcs;
        bool runHere;
        lock (_queueLock)
        {
            if (_stopRequested)
                throw new ObjectDisposedException(nameof(VoronoiRockiesTerrain));

            if (AreAllL2SamplesFrozen(reqL2MinX, reqL2MaxX, reqL2MinZ, reqL2MaxZ))
                return;

            tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _solveQueue.Enqueue(new SolveRequest(
                reqL2MinX, reqL2MaxX, reqL2MinZ, reqL2MaxZ,
                reqL3MinIx, reqL3MaxIx, reqL3MinIz, reqL3MaxIz,
                tcs));
            _hasLastEnqueued = true;
            _lastEnqueuedL3Box = (reqL3MinIx, reqL3MaxIx, reqL3MinIz, reqL3MaxIz);

            if (_workerStarted)
            {
                runHere = false;
                Monitor.PulseAll(_queueLock);
            }
            else if (!_drainRunning)
            {
                _drainRunning = true;
                runHere = true;
            }
            else
            {
                runHere = false;
            }
        }

        if (runHere)
        {
            DrainSolveQueueLoop(stopAfter: tcs);
        }

        tcs.Task.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Non-blocking fire-and-forget enqueue onto the strict FIFO Stage A solve queue for live walking.
    /// Deduplicates consecutive identical L3 bounding boxes and wakes the dedicated <c>StageA-L9</c>
    /// background worker thread.
    /// </summary>
    public void EnqueueRegionSolved(Meter minXMeters, Meter maxXMeters, Meter minZMeters, Meter maxZMeters)
    {
        ComputeRequiredGridBounds(
            minXMeters, maxXMeters, minZMeters, maxZMeters,
            out long reqL2MinX, out long reqL2MaxX, out long reqL2MinZ, out long reqL2MaxZ,
            out long reqL3MinIx, out long reqL3MaxIx, out long reqL3MinIz, out long reqL3MaxIz);

        if (AreAllL2SamplesFrozen(reqL2MinX, reqL2MaxX, reqL2MinZ, reqL2MaxZ))
            return;

        lock (_queueLock)
        {
            if (_stopRequested)
                return;
            if (AreAllL2SamplesFrozen(reqL2MinX, reqL2MaxX, reqL2MinZ, reqL2MaxZ))
                return;

            var l3Box = (reqL3MinIx, reqL3MaxIx, reqL3MinIz, reqL3MaxIz);
            if (_solveQueue.Count > 0 && _hasLastEnqueued && _lastEnqueuedL3Box == l3Box)
                return;

            _solveQueue.Enqueue(new SolveRequest(
                reqL2MinX, reqL2MaxX, reqL2MinZ, reqL2MaxZ,
                reqL3MinIx, reqL3MaxIx, reqL3MinIz, reqL3MaxIz,
                done: null));
            _hasLastEnqueued = true;
            _lastEnqueuedL3Box = l3Box;

            EnsureStageAWorkerStartedLocked();
            Monitor.PulseAll(_queueLock);
        }
    }

    private void EnsureStageAWorkerStartedLocked()
    {
        if (_workerStarted || _stopRequested)
            return;
        _workerStarted = true;
        _workerThread = new Thread(StageABackgroundWorkerLoop)
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "StageA-L9",
        };
        _workerThread.Start();
    }

    private void StageABackgroundWorkerLoop()
    {
        while (true)
        {
            List<TaskCompletionSource<bool>>? cancelledWaiters = null;
            lock (_queueLock)
            {
                while (!_stopRequested && (_solveQueue.Count == 0 || _drainRunning))
                {
                    Monitor.Wait(_queueLock);
                }
                if (_stopRequested)
                {
                    DrainAndCollectQueueWaitersLocked(ref cancelledWaiters);
                    _hasLastEnqueued = false;
                    Monitor.PulseAll(_queueLock);
                }
                else
                {
                    _drainRunning = true;
                }
            }

            if (_stopRequested)
            {
                CancelCollectedWaiters(cancelledWaiters);
                return;
            }

            DrainSolveQueueLoop(stopAfter: null);
        }
    }

    /// <summary>Stops and joins the dedicated <c>StageA-L9</c> background worker thread cleanly.</summary>
    public void Dispose()
    {
        Thread? worker;
        List<TaskCompletionSource<bool>>? cancelledWaiters = null;
        lock (_queueLock)
        {
            _stopRequested = true;
            DrainAndCollectQueueWaitersLocked(ref cancelledWaiters);
            _hasLastEnqueued = false;
            worker = _workerThread;
            Monitor.PulseAll(_queueLock);
        }

        CancelCollectedWaiters(cancelledWaiters);

        if (worker is not null && worker.IsAlive && Thread.CurrentThread != worker)
            worker.Join(TimeSpan.FromMilliseconds(5000));
    }

    private void DrainAndCollectQueueWaitersLocked(ref List<TaskCompletionSource<bool>>? cancelledWaiters)
    {
        while (_solveQueue.Count > 0)
        {
            TaskCompletionSource<bool>? done = _solveQueue.Dequeue().Done;
            if (done is not null)
            {
                cancelledWaiters ??= new List<TaskCompletionSource<bool>>();
                cancelledWaiters.Add(done);
            }
        }
    }

    private static void CancelCollectedWaiters(List<TaskCompletionSource<bool>>? cancelledWaiters)
    {
        if (cancelledWaiters is null)
            return;
        for (int i = 0; i < cancelledWaiters.Count; i++)
            cancelledWaiters[i].TrySetCanceled();
    }

    /// <summary>Pre-warms and freezes all terrain covering the specified world bounding box.</summary>
    public void WarmupRegion(Meter minXMeters, Meter maxXMeters, Meter minZMeters, Meter maxZMeters)
        => EnsureRegionSolved(minXMeters, maxXMeters, minZMeters, maxZMeters);

    /// <summary>Ensures an L8 (13,122 m) square centered on (<paramref name="xMeters"/>, <paramref name="zMeters"/>) is frozen.</summary>
    public void EnsureL8CoverageAround(Meter xMeters, Meter zMeters)
        => EnsureRegionSolved(xMeters - HalfL8Meters, xMeters + HalfL8Meters, zMeters - HalfL8Meters, zMeters + HalfL8Meters);

    /// <summary>Ensures an L9 (39,366 m) super-block centered on (<paramref name="xMeters"/>, <paramref name="zMeters"/>) is frozen.</summary>
    public void EnsureL9CoverageAround(Meter xMeters, Meter zMeters)
        => EnsureRegionSolved(xMeters - HalfL9Meters, xMeters + HalfL9Meters, zMeters - HalfL9Meters, zMeters + HalfL9Meters);

    /// <summary>Non-blocking FIFO enqueue of L8 (13,122 m) coverage centered on (<paramref name="xMeters"/>, <paramref name="zMeters"/>).</summary>
    public void EnqueueL8CoverageAround(Meter xMeters, Meter zMeters)
        => EnqueueRegionSolved(xMeters - HalfL8Meters, xMeters + HalfL8Meters, zMeters - HalfL8Meters, zMeters + HalfL8Meters);

    /// <summary>Non-blocking FIFO enqueue of L9 (39,366 m) coverage centered on (<paramref name="xMeters"/>, <paramref name="zMeters"/>).</summary>
    public void EnqueueL9CoverageAround(Meter xMeters, Meter zMeters)
        => EnqueueRegionSolved(xMeters - HalfL9Meters, xMeters + HalfL9Meters, zMeters - HalfL9Meters, zMeters + HalfL9Meters);

    /// <summary>
    /// Ensures the requested world bounding box (+36 m Catmull-Rom border) is frozen and exports ONE single
    /// contiguous L2 (18 m) resample grid patch covering the box with a +2-cell border on all sides.
    /// Zero sector lookup, zero seam blending.
    /// </summary>
    public VoronoiResamplePatchSnapshot ExportResamplePatch(
        Meter minXMeters, Meter maxXMeters, Meter minZMeters, Meter maxZMeters)
    {
        Meter loX = Meter.Min(minXMeters, maxXMeters);
        Meter hiX = Meter.Max(minXMeters, maxXMeters);
        Meter loZ = Meter.Min(minZMeters, maxZMeters);
        Meter hiZ = Meter.Max(minZMeters, maxZMeters);

        Meter pad = ResampleGridSpacingMeters * F2; // 36 m = 2 L2 cells
        EnsureRegionSolved(loX - pad, hiX + pad, loZ - pad, hiZ + pad);

        long minGix = (loX.Meters() * InvResampleSpacing).FloorToLong() - 2L;
        long maxGix = (hiX.Meters() * InvResampleSpacing).FloorToLong() + 3L;
        long minGiz = (loZ.Meters() * InvResampleSpacing).FloorToLong() - 2L;
        long maxGiz = (hiZ.Meters() * InvResampleSpacing).FloorToLong() + 3L;

        int width = (int)(maxGix - minGix + 1L);
        int height = (int)(maxGiz - minGiz + 1L);
        int count = width * height;

        var elevM = new Fraction[count];
        var dischargeM3s = new Fraction[count];
        var tarnDepthM = new Fraction[count];

        Parallel.For(0, height, rz =>
        {
            long giz = minGiz + rz;
            long pgZ = WorldGrid.FloorDiv(giz, L2PageSide);
            int lz = (int)(giz - pgZ * L2PageSide);
            int rowOff = rz * width;

            long cachedPgX = long.MinValue;
            L2Page? page = null;

            for (int rx = 0; rx < width; rx++)
            {
                long gix = minGix + rx;
                long pgX = WorldGrid.FloorDiv(gix, L2PageSide);
                if (pgX != cachedPgX)
                {
                    cachedPgX = pgX;
                    _l2Pages.TryGetValue((pgX, pgZ), out page);
                }

                if (page != null)
                {
                    int lx = (int)(gix - pgX * L2PageSide);
                    int idx = lz * L2PageSide + lx;
                    int dst = rowOff + rx;
                    elevM[dst] = page.ElevM[idx];
                    dischargeM3s[dst] = page.DischargeM3s[idx];
                    tarnDepthM[dst] = page.TarnDepthM[idx];
                }
            }
        });

        Fraction spacingF = ResampleGridSpacingMeters.Meters();
        return new VoronoiResamplePatchSnapshot(
            gridOriginXMeters: Meter.Meters(Fraction.Of((double)minGix) * spacingF),
            gridOriginZMeters: Meter.Meters(Fraction.Of((double)minGiz) * spacingF),
            gridSpacingMeters: ResampleGridSpacingMeters,
            gridWidth: width,
            gridHeight: height,
            elevM: elevM,
            dischargeM3s: dischargeM3s,
            tarnDepthM: tarnDepthM);
    }

    // --- FIFO Solve Queue Single-Consumer Drain Loop with Automatic Queue-Flush Batching ---

    private void EnsurePointCoverage(Meter xMeters, Meter zMeters)
    {
        EnsureRegionSolved(
            xMeters - HalfL6Meters, xMeters + HalfL6Meters,
            zMeters - HalfL6Meters, zMeters + HalfL6Meters);
    }

    private void DrainSolveQueueLoop(TaskCompletionSource<bool>? stopAfter)
    {
        var batch = new List<SolveRequest>(8);
        bool handedOff = false;

        try
        {
            while (true)
            {
                batch.Clear();
                SolveRequest first;
                int remainingAfterFirst;
                List<TaskCompletionSource<bool>>? cancelledWaiters = null;

                lock (_queueLock)
                {
                    if (_stopRequested)
                    {
                        DrainAndCollectQueueWaitersLocked(ref cancelledWaiters);
                        _drainRunning = false;
                        _hasLastEnqueued = false;
                        Monitor.PulseAll(_queueLock);
                        handedOff = true;
                    }
                    else if (_solveQueue.Count == 0)
                    {
                        _drainRunning = false;
                        _hasLastEnqueued = false;
                        Monitor.PulseAll(_queueLock);
                        handedOff = true;
                        return;
                    }
                    else
                    {
                        first = _solveQueue.Dequeue();
                        remainingAfterFirst = _solveQueue.Count;
                        if (remainingAfterFirst == 0)
                            _hasLastEnqueued = false;
                        goto Dequeued;
                    }
                }

                CancelCollectedWaiters(cancelledWaiters);
                return;

            Dequeued:

                batch.Add(first);
                bool hasUnfrozen = TryFindUnfrozenL3Bounds(
                    first.ReqL3MinIx, first.ReqL3MaxIx, first.ReqL3MinIz, first.ReqL3MaxIz,
                    out long combUnMinIx, out long combUnMaxIx, out long combUnMinIz, out long combUnMaxIz);

                bool firstTooBigToCoalesce = hasUnfrozen &&
                    ((combUnMaxIx - combUnMinIx + 1L) > MaxSolveSpanL3Nodes ||
                     (combUnMaxIz - combUnMinIz + 1L) > MaxSolveSpanL3Nodes);

                // Automatic queue-flush batching: coalesce consecutive FIFO items when >= BatchFlushThreshold
                // items are pending (or whenever multiple background items are waiting), keeping the coalesced
                // unfrozen bounding box strictly within MaxSolveSpanL3Nodes per axis.
                bool shouldCoalesce = !firstTooBigToCoalesce &&
                    (remainingAfterFirst >= BatchFlushThreshold - 1 || (stopAfter == null && remainingAfterFirst > 0));

                if (shouldCoalesce)
                {
                    while (true)
                    {
                        SolveRequest next;
                        lock (_queueLock)
                        {
                            if (_solveQueue.Count == 0)
                                break;
                            next = _solveQueue.Peek();
                        }

                        bool nextHasUnfrozen = TryFindUnfrozenL3Bounds(
                            next.ReqL3MinIx, next.ReqL3MaxIx, next.ReqL3MinIz, next.ReqL3MaxIz,
                            out long nMinIx, out long nMaxIx, out long nMinIz, out long nMaxIz);

                        long candMinIx = combUnMinIx;
                        long candMaxIx = combUnMaxIx;
                        long candMinIz = combUnMinIz;
                        long candMaxIz = combUnMaxIz;

                        if (nextHasUnfrozen)
                        {
                            if (!hasUnfrozen)
                            {
                                candMinIx = nMinIx; candMaxIx = nMaxIx;
                                candMinIz = nMinIz; candMaxIz = nMaxIz;
                            }
                            else
                            {
                                if (nMinIx < candMinIx) candMinIx = nMinIx;
                                if (nMaxIx > candMaxIx) candMaxIx = nMaxIx;
                                if (nMinIz < candMinIz) candMinIz = nMinIz;
                                if (nMaxIz > candMaxIz) candMaxIz = nMaxIz;
                            }

                            long spanX = candMaxIx - candMinIx + 1L;
                            long spanZ = candMaxIz - candMinIz + 1L;
                            if (spanX > MaxSolveSpanL3Nodes || spanZ > MaxSolveSpanL3Nodes)
                                break;
                        }

                        lock (_queueLock)
                        {
                            if (_solveQueue.Count == 0)
                                break;
                            batch.Add(_solveQueue.Dequeue());
                            if (_solveQueue.Count == 0)
                                _hasLastEnqueued = false;
                        }

                        if (nextHasUnfrozen)
                        {
                            hasUnfrozen = true;
                            combUnMinIx = candMinIx; combUnMaxIx = candMaxIx;
                            combUnMinIz = candMinIz; combUnMaxIz = candMaxIz;
                        }
                    }
                }

                Exception? batchError = null;
                bool batchCancelled = false;
                try
                {
                    if (_stopRequested)
                        throw new OperationCanceledException();

                    if (hasUnfrozen)
                    {
                        SolveAndCommitRegionOnConsumer(combUnMinIx, combUnMaxIx, combUnMinIz, combUnMaxIz);
                    }

                    // Ensure every coalesced request's L2 Catmull-Rom stencil is 100% present (handles rare
                    // island-bridge cases where all L3 nodes were already frozen before this call).
                    for (int bi = 0; bi < batch.Count; bi++)
                    {
                        if (_stopRequested)
                            throw new OperationCanceledException();

                        SolveRequest req = batch[bi];
                        if (!AreAllL2SamplesFrozen(req.ReqL2MinX, req.ReqL2MaxX, req.ReqL2MinZ, req.ReqL2MaxZ))
                        {
                            ResampleMissingL2FromFrozenL3(req.ReqL2MinX, req.ReqL2MaxX, req.ReqL2MinZ, req.ReqL2MaxZ);
                        }
                    }
                }
                catch (OperationCanceledException) when (_stopRequested)
                {
                    batchCancelled = true;
                }
                catch (Exception ex)
                {
                    batchError = ex;
                }

                bool completedStopTarget = false;
                for (int bi = 0; bi < batch.Count; bi++)
                {
                    TaskCompletionSource<bool>? done = batch[bi].Done;
                    if (done != null)
                    {
                        if (batchCancelled)
                            done.TrySetCanceled();
                        else if (batchError != null)
                            done.TrySetException(batchError);
                        else
                            done.TrySetResult(true);

                        if (stopAfter != null && ReferenceEquals(done, stopAfter))
                            completedStopTarget = true;
                    }
                }

                if (completedStopTarget)
                {
                    List<TaskCompletionSource<bool>>? stopWaiters = null;
                    lock (_queueLock)
                    {
                        _drainRunning = false;
                        if (_stopRequested)
                        {
                            DrainAndCollectQueueWaitersLocked(ref stopWaiters);
                            _hasLastEnqueued = false;
                        }
                        else if (_solveQueue.Count == 0)
                        {
                            _hasLastEnqueued = false;
                        }
                        else
                        {
                            EnsureStageAWorkerStartedLocked();
                        }
                        Monitor.PulseAll(_queueLock);
                        handedOff = true;
                    }
                    CancelCollectedWaiters(stopWaiters);
                    return;
                }
            }
        }
        finally
        {
            if (!handedOff)
            {
                List<TaskCompletionSource<bool>>? finallyWaiters = null;
                lock (_queueLock)
                {
                    if (_drainRunning)
                    {
                        _drainRunning = false;
                        if (_stopRequested)
                        {
                            DrainAndCollectQueueWaitersLocked(ref finallyWaiters);
                            _hasLastEnqueued = false;
                        }
                        else if (_solveQueue.Count == 0)
                        {
                            _hasLastEnqueued = false;
                        }
                        else
                        {
                            EnsureStageAWorkerStartedLocked();
                        }
                        Monitor.PulseAll(_queueLock);
                    }
                }
                CancelCollectedWaiters(finallyWaiters);
            }
        }
    }

    private void SolveAndCommitRegionOnConsumer(long unMinIx, long unMaxIx, long unMinIz, long unMaxIz)
    {
        ComputeRequiredGridBounds(-HalfL8Meters, HalfL8Meters, -HalfL8Meters, HalfL8Meters,
            out _, out _, out _, out _, out long coreMin, out long coreMax, out _, out _);
        long minX = DomainIndex(unMinIx, coreMin, coreMax);
        long maxX = DomainIndex(unMaxIx, coreMin, coreMax);
        long minZ = DomainIndex(unMinIz, coreMin, coreMax);
        long maxZ = DomainIndex(unMaxIz, coreMin, coreMax);

        for (long z = minZ; z <= maxZ; z++)
            for (long x = minX; x <= maxX; x++)
                EnsureDomain(x, z, coreMin, coreMax);
    }

    // The spawn domain includes the full L8 interpolation stencil. Each outer axis interval is L7.
    private static long DomainIndex(long node, long coreMin, long coreMax)
    {
        if (node < coreMin) return WorldGrid.FloorDiv(node - coreMin, OuterSolveSpanNodes);
        if (node > coreMax) return 1 + WorldGrid.FloorDiv(node - coreMax - 1, OuterSolveSpanNodes);
        return 0;
    }

    private static (long Min, long Max) DomainBounds(long index, long coreMin, long coreMax)
    {
        if (index == 0) return (coreMin, coreMax);
        long start = index < 0
            ? coreMin + index * OuterSolveSpanNodes
            : coreMax + 1 + (index - 1) * OuterSolveSpanNodes;
        return (start, start + OuterSolveSpanNodes - 1);
    }

    // Four parity classes give every touching domain a distinct rank, including at corners.
    // An apron is narrower than one domain, so only the eight immediate neighbors can supply
    // frozen boundaries. Lower ranks always exist before this solve. Higher ranks depend on
    // this one. Even a distant query has a dependency chain at most three levels deep.
    private static long DomainRank(long x, long z) => (x & 1L) + 2L * (z & 1L);

    private void EnsureDomain(long x, long z, long coreMin, long coreMax)
    {
        if (_stopRequested) throw new OperationCanceledException();
        if (_solvedDomains.Contains((x, z))) return;
        long rank = DomainRank(x, z);
        for (long nz = z - 1; nz <= z + 1; nz++)
            for (long nx = x - 1; nx <= x + 1; nx++)
                if (DomainRank(nx, nz) < rank)
                    EnsureDomain(nx, nz, coreMin, coreMax);

        var bx = DomainBounds(x, coreMin, coreMax);
        var bz = DomainBounds(z, coreMin, coreMax);
        SolveAndCommitStripOnConsumer(bx.Min, bx.Max, bz.Min, bz.Max);
        _solvedDomains.Add((x, z));
    }

    // --- Sparse Page Lookups & Lock-Free Catmull-Rom Sampling ---

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ComputeRequiredGridBounds(
        Meter minXMeters, Meter maxXMeters, Meter minZMeters, Meter maxZMeters,
        out long reqL2MinX, out long reqL2MaxX, out long reqL2MinZ, out long reqL2MaxZ,
        out long reqL3MinIx, out long reqL3MaxIx, out long reqL3MinIz, out long reqL3MaxIz)
    {
        Meter loX = Meter.Min(minXMeters, maxXMeters);
        Meter hiX = Meter.Max(minXMeters, maxXMeters);
        Meter loZ = Meter.Min(minZMeters, maxZMeters);
        Meter hiZ = Meter.Max(minZMeters, maxZMeters);

        // 4x4 Catmull-Rom L2 stencil covering every point in [loX, hiX] x [loZ, hiZ]
        reqL2MinX = (loX.Meters() * InvResampleSpacing).FloorToLong() - 1L;
        reqL2MaxX = (hiX.Meters() * InvResampleSpacing).FloorToLong() + 2L;
        reqL2MinZ = (loZ.Meters() * InvResampleSpacing).FloorToLong() - 1L;
        reqL2MaxZ = (hiZ.Meters() * InvResampleSpacing).FloorToLong() + 2L;

        // Every L2 sample touches Voronoi quads [FloorDiv(g,3)-1 .. FloorDiv(g,3)+1] -> vertices [-1..+2]
        // plus their 1-ring for C1 gradients -> [-2..+3] L3 nodes!
        reqL3MinIx = WorldGrid.FloorDiv(reqL2MinX, L2PerL3Axis) - 2L;
        reqL3MaxIx = WorldGrid.FloorDiv(reqL2MaxX, L2PerL3Axis) + 3L;
        reqL3MinIz = WorldGrid.FloorDiv(reqL2MinZ, L2PerL3Axis) - 2L;
        reqL3MaxIz = WorldGrid.FloorDiv(reqL2MaxZ, L2PerL3Axis) + 3L;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private L2Page? GetL2PageFast(long pgX, long pgZ)
    {
        L2Page? cached = _lastL2Page;
        if (cached != null && cached.Px == pgX && cached.Pz == pgZ)
            return cached;

        if (_l2Pages.TryGetValue((pgX, pgZ), out L2Page? page))
        {
            _lastL2Page = page;
            return page;
        }

        return null;
    }

    private bool AreAllL2SamplesFrozen(long minGix, long maxGix, long minGiz, long maxGiz)
    {
        long minPgX = WorldGrid.FloorDiv(minGix, L2PageSide);
        long maxPgX = WorldGrid.FloorDiv(maxGix, L2PageSide);
        long minPgZ = WorldGrid.FloorDiv(minGiz, L2PageSide);
        long maxPgZ = WorldGrid.FloorDiv(maxGiz, L2PageSide);

        for (long pgZ = minPgZ; pgZ <= maxPgZ; pgZ++)
        {
            long baseZ = pgZ * L2PageSide;
            int lz0 = minGiz > baseZ ? (int)(minGiz - baseZ) : 0;
            int lz1 = maxGiz < baseZ + L2PageSide - 1L ? (int)(maxGiz - baseZ) : L2PageSide - 1;

            for (long pgX = minPgX; pgX <= maxPgX; pgX++)
            {
                if (!_l2Pages.TryGetValue((pgX, pgZ), out L2Page? page))
                    return false;
                if (page.IsFull)
                    continue;

                long baseX = pgX * L2PageSide;
                int lx0 = minGix > baseX ? (int)(minGix - baseX) : 0;
                int lx1 = maxGix < baseX + L2PageSide - 1L ? (int)(maxGix - baseX) : L2PageSide - 1;

                for (int lz = lz0; lz <= lz1; lz++)
                {
                    int row = lz * L2PageSide;
                    for (int lx = lx0; lx <= lx1; lx++)
                    {
                        if (!Volatile.Read(ref page.HasSample[row + lx]))
                            return false;
                    }
                }
            }
        }

        return true;
    }

    private bool TryFindUnfrozenL3Bounds(
        long minIx, long maxIx, long minIz, long maxIz,
        out long unMinIx, out long unMaxIx, out long unMinIz, out long unMaxIz)
    {
        unMinIx = long.MaxValue;
        unMaxIx = long.MinValue;
        unMinIz = long.MaxValue;
        unMaxIz = long.MinValue;

        long minPgX = WorldGrid.FloorDiv(minIx, L3PageSide);
        long maxPgX = WorldGrid.FloorDiv(maxIx, L3PageSide);
        long minPgZ = WorldGrid.FloorDiv(minIz, L3PageSide);
        long maxPgZ = WorldGrid.FloorDiv(maxIz, L3PageSide);

        for (long pgZ = minPgZ; pgZ <= maxPgZ; pgZ++)
        {
            long baseZ = pgZ * L3PageSide;
            long clipMinZ = minIz > baseZ ? minIz : baseZ;
            long clipMaxZ = maxIz < baseZ + L3PageSide - 1L ? maxIz : baseZ + L3PageSide - 1L;

            for (long pgX = minPgX; pgX <= maxPgX; pgX++)
            {
                long baseX = pgX * L3PageSide;
                long clipMinX = minIx > baseX ? minIx : baseX;
                long clipMaxX = maxIx < baseX + L3PageSide - 1L ? maxIx : baseX + L3PageSide - 1L;

                if (!_l3Pages.TryGetValue((pgX, pgZ), out L3Page? page))
                {
                    if (clipMinX < unMinIx) unMinIx = clipMinX;
                    if (clipMaxX > unMaxIx) unMaxIx = clipMaxX;
                    if (clipMinZ < unMinIz) unMinIz = clipMinZ;
                    if (clipMaxZ > unMaxIz) unMaxIz = clipMaxZ;
                    continue;
                }

                if (page.IsFull)
                    continue;

                int lx0 = (int)(clipMinX - baseX);
                int lx1 = (int)(clipMaxX - baseX);
                int lz0 = (int)(clipMinZ - baseZ);
                int lz1 = (int)(clipMaxZ - baseZ);

                for (int lz = lz0; lz <= lz1; lz++)
                {
                    int row = lz * L3PageSide;
                    long wiz = baseZ + lz;
                    for (int lx = lx0; lx <= lx1; lx++)
                    {
                        if (!page.IsFrozen[row + lx])
                        {
                            long wix = baseX + lx;
                            if (wix < unMinIx) unMinIx = wix;
                            if (wix > unMaxIx) unMaxIx = wix;
                            if (wiz < unMinIz) unMinIz = wiz;
                            if (wiz > unMaxIz) unMaxIz = wiz;
                        }
                    }
                }
            }
        }

        return unMinIx <= unMaxIx && unMinIz <= unMaxIz;
    }

    private bool TrySampleRawL2(
        long ix, long iz, Fraction tx, Fraction tz, bool needFull,
        out Fraction elevF, out Fraction areaF, out Fraction qF, out Fraction tarnDepthF, out Fraction tarnSurfF)
    {
        elevF = areaF = qF = tarnDepthF = tarnSurfF = F0;

        Fraction tx2 = tx * tx;
        Fraction tx3 = tx2 * tx;
        Fraction tz2 = tz * tz;
        Fraction tz3 = tz2 * tz;

        Fraction c0 = F0, c1 = F0, c2 = F0, c3 = F0;
        Fraction q00 = F0, q10 = F0, q01 = F0, q11 = F0;
        Fraction td00 = F0, td10 = F0, td01 = F0, td11 = F0;
        Fraction a00 = F0, a10 = F0, a01 = F0, a11 = F0;
        Fraction ts00 = F0, ts10 = F0, ts01 = F0, ts11 = F0;

        for (int rz = 0; rz < 4; rz++)
        {
            long giz = iz - 1L + rz;
            long pgZ = WorldGrid.FloorDiv(giz, L2PageSide);
            int lz = (int)(giz - pgZ * L2PageSide);
            int rowOff = lz * L2PageSide;

            long cachedPgX = long.MinValue;
            L2Page? page = null;
            Fraction p0 = F0, p1 = F0, p2 = F0, p3 = F0;

            for (int rx = 0; rx < 4; rx++)
            {
                long gix = ix - 1L + rx;
                long pgX = WorldGrid.FloorDiv(gix, L2PageSide);
                if (pgX != cachedPgX)
                {
                    cachedPgX = pgX;
                    page = GetL2PageFast(pgX, pgZ);
                    if (page == null) return false;
                }

                int lx = (int)(gix - pgX * L2PageSide);
                int idx = rowOff + lx;
                if (!page!.IsFull && !Volatile.Read(ref page.HasSample[idx]))
                    return false;

                Fraction e = page.ElevM[idx];
                if (rx == 0) p0 = e;
                else if (rx == 1) p1 = e;
                else if (rx == 2) p2 = e;
                else p3 = e;

                if (rz == 1)
                {
                    if (rx == 1)
                    {
                        q00 = page.DischargeM3s[idx];
                        td00 = page.TarnDepthM[idx];
                        if (needFull) { a00 = page.DrainAreaM2[idx]; ts00 = page.TarnSurfaceAslM[idx]; }
                    }
                    else if (rx == 2)
                    {
                        q10 = page.DischargeM3s[idx];
                        td10 = page.TarnDepthM[idx];
                        if (needFull) { a10 = page.DrainAreaM2[idx]; ts10 = page.TarnSurfaceAslM[idx]; }
                    }
                }
                else if (rz == 2)
                {
                    if (rx == 1)
                    {
                        q01 = page.DischargeM3s[idx];
                        td01 = page.TarnDepthM[idx];
                        if (needFull) { a01 = page.DrainAreaM2[idx]; ts01 = page.TarnSurfaceAslM[idx]; }
                    }
                    else if (rx == 2)
                    {
                        q11 = page.DischargeM3s[idx];
                        td11 = page.TarnDepthM[idx];
                        if (needFull) { a11 = page.DrainAreaM2[idx]; ts11 = page.TarnSurfaceAslM[idx]; }
                    }
                }
            }

            Fraction cr = CatmullRom1D(p0, p1, p2, p3, tx, tx2, tx3);
            if (rz == 0) c0 = cr;
            else if (rz == 1) c1 = cr;
            else if (rz == 2) c2 = cr;
            else c3 = cr;
        }

        elevF = CatmullRom1D(c0, c1, c2, c3, tz, tz2, tz3);
        Fraction sx = tx * tx * (F3 - F2 * tx);
        Fraction sz = tz * tz * (F3 - F2 * tz);
        qF = Lerp(Lerp(q00, q10, sx), Lerp(q01, q11, sx), sz);
        tarnDepthF = Lerp(Lerp(td00, td10, sx), Lerp(td01, td11, sx), sz);

        if (needFull)
        {
            areaF = Lerp(Lerp(a00, a10, tx), Lerp(a01, a11, tx), tz);
            tarnSurfF = elevF;
            if (tarnDepthF > F0_25)
            {
                Fraction w00 = (F1 - tx) * (F1 - tz);
                Fraction w10 = tx * (F1 - tz);
                Fraction w01 = (F1 - tx) * tz;
                Fraction w11 = tx * tz;
                Fraction sSurf = F0, sW = F0;
                if (td00 > F0_10) { sSurf += w00 * ts00; sW += w00; }
                if (td10 > F0_10) { sSurf += w10 * ts10; sW += w10; }
                if (td01 > F0_10) { sSurf += w01 * ts01; sW += w01; }
                if (td11 > F0_10) { sSurf += w11 * ts11; sW += w11; }
                if (sW > F1e_4) tarnSurfF = sSurf / sW;
            }
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction SampleBicubicCatmullRomPage(Fraction[] grid, int lix, int liz, Fraction tx, Fraction tz)
    {
        Fraction tx2 = tx * tx;
        Fraction tx3 = tx2 * tx;
        Fraction tz2 = tz * tz;
        Fraction tz3 = tz2 * tz;

        int r0 = (liz - 1) * L2PageSide + (lix - 1);
        int r1 = r0 + L2PageSide;
        int r2 = r1 + L2PageSide;
        int r3 = r2 + L2PageSide;

        Fraction c0 = CatmullRom1D(grid[r0], grid[r0 + 1], grid[r0 + 2], grid[r0 + 3], tx, tx2, tx3);
        Fraction c1 = CatmullRom1D(grid[r1], grid[r1 + 1], grid[r1 + 2], grid[r1 + 3], tx, tx2, tx3);
        Fraction c2 = CatmullRom1D(grid[r2], grid[r2 + 1], grid[r2 + 2], grid[r2 + 3], tx, tx2, tx3);
        Fraction c3 = CatmullRom1D(grid[r3], grid[r3 + 1], grid[r3 + 2], grid[r3 + 3], tx, tx2, tx3);

        return CatmullRom1D(c0, c1, c2, c3, tz, tz2, tz3);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction CatmullRom1D(
        Fraction p0, Fraction p1, Fraction p2, Fraction p3,
        Fraction t, Fraction t2, Fraction t3)
    {
        return F0_5 * (
            F2 * p1
            + (-p0 + p2) * t
            + (F2 * p0 - F5 * p1 + F4 * p2 - p3) * t2
            + (-p0 + F3 * p1 - F3 * p2 + p3) * t3);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Meter ApplyMicroFacetsFast(Meter ixMeters, Meter izMeters, Fraction elevF, Fraction qF, Fraction tarnDF)
    {
        if (tarnDF < F0_25)
        {
            // Active mountain creeks & rivers (Q >= 0.04..0.20 m^3/s) scour smooth monotonic channels free of micro-noise
            Fraction streamDamp = F1 - SmoothStep(F0_04, F0_20, qF);
            if (streamDamp > F1e_3)
            {
                Fraction tx = ixMeters.Meters();
                Fraction tz = izMeters.Meters();

                // 1. Continuous C1 montane woodland relief (2,400 m ASL upward — stepped benches, rocky spurs, woodland knolls & hummocks)
                Fraction montaneRamp = F0_45 + F0_55 * SmoothStep(F2520, F2980, elevF);
                Fraction sx0 = tx * F0_0045 + F4_3;
                Fraction sz0 = tz * F0_0045 - F7_2;
                Fraction ns = GradNoise(sx0, sz0, Seed + 1117);
                Fraction rs = Fraction.Max(F0, F1 - (ns * ns + F0_012).Sqrt());
                Fraction spurVal = rs * rs.Sqrt() - F0_38;

                Fraction knollVal = GradNoise(tx * F0_022 - F1_9, tz * F0_022 + F5_3, Seed + 1151);
                Fraction hummockVal = GradNoise(tx * F0_055 + F6_4, tz * F0_055 - F3_7, Seed + 1187);

                Meter delta = (MontaneSpurAmpMeters * (spurVal * montaneRamp)
                             + MontaneKnollAmpMeters * (knollVal * montaneRamp)
                             + MontaneHummockAmpMeters * hummockVal) * streamDamp;

                // 2. High-subalpine to alpine granite bedrock facets & fractured crags (> 2,920 m ASL)
                if (elevF > F2920)
                {
                    Fraction macroGate = F0_28 * SmoothStep(F2920, F3260, elevF)
                                       + F0_72 * SmoothStep(F3380, F3920, elevF);

                    Fraction mx0 = tx * F0_00050 + F3_7;
                    Fraction mz0 = tz * F0_00050 - F8_1;
                    Fraction n0 = GradNoise(mx0, mz0, Seed + 929);
                    Fraction r0 = Fraction.Max(F0, F1 - (n0 * n0 + F0_012).Sqrt());
                    Fraction mx1 = (RotCos37 * mx0 - RotSin37 * mz0) * F2_05;
                    Fraction mz1 = (RotSin37 * mx0 + RotCos37 * mz0) * F2_05;
                    Fraction n1 = GradNoise(mx1, mz1, Seed + 1060);
                    Fraction r1 = Fraction.Max(F0, F1 - (n1 * n1 + F0_012).Sqrt());
                    Fraction macroCrag = (r0 * r0.Sqrt() + F0_45 * r1 * r1.Sqrt()) * Inv1_45;

                    Fraction fineGate = SmoothStep(F3060, F3520, elevF);
                    Fraction nf = GradNoise(tx * F0_0055 - F2_1, tz * F0_0055 + F6_4, Seed + 977);
                    Fraction rf = Fraction.Max(F0, F1 - (nf * nf + F0_012).Sqrt());
                    Fraction fineCrag = rf * rf.Sqrt();

                    delta += AlpineMicroAreteAmpMeters * (macroGate * (macroCrag - F0_38) * streamDamp)
                           + FineCragAmpMeters * (fineGate * (fineCrag - F0_38) * streamDamp);
                }

                if (tarnDF > F0)
                    delta *= F1 - SmoothStep(F0, F0_25, tarnDF);
                return Meter.Meters(elevF) + delta;
            }
        }
        return Meter.Meters(elevF);
    }

    // --- Tectonics & Growing Frozen-Terrain Strip Voronoi Solver ---

    /// <summary>
    /// Exact G12_rockies_winner pure O(1) Laramide Cordillera + differential granite 14er tectonics.
    /// Zero circular buoyancy domes, zero snakes/closed loops, zero global state.
    /// </summary>
    private static (Fraction UpliftMPerYr, Fraction ErodibilityMult, Meter InitElevAslM, Fraction RangeBelt) SampleG12Tectonics(
        Meter tectonicX,
        Meter tectonicZ,
        int seed,
        Meter valleyDatumAslMeters)
    {
        Fraction x = tectonicX.Meters();
        Fraction z = tectonicZ.Meters();
        int cordSeed = seed + 170;

        // 1. Exact G1 PASS 128 km elongated curved 3.0:1 Laramide Cordillera
        Fraction mwx = x + GradNoise(x * Fraction.Of(0.000014) + Fraction.Of(4.1), z * Fraction.Of(0.000014) - Fraction.Of(2.7), cordSeed + 19) * Fraction.Of(18000.0)
                         + GradNoise(x * Fraction.Of(0.000038) - Fraction.Of(1.9), z * Fraction.Of(0.000038) + Fraction.Of(5.3), cordSeed + 23) * Fraction.Of(4800.0);
        Fraction mwz = z + GradNoise(x * Fraction.Of(0.000014) - Fraction.Of(5.2), z * Fraction.Of(0.000014) + Fraction.Of(4.4), cordSeed + 29) * Fraction.Of(18000.0)
                         + GradNoise(x * Fraction.Of(0.000038) + Fraction.Of(4.7), z * Fraction.Of(0.000038) - Fraction.Of(3.1), cordSeed + 31) * Fraction.Of(4800.0);

        Fraction across = mwx * TrendCos + mwz * TrendSin;
        Fraction along = -mwx * TrendSin + mwz * TrendCos;

        Fraction beltWave = FbmRotated(across * Fraction.Of(0.000028) + F0_45, along * Fraction.Of(0.0000095) - F0_25, 3, cordSeed + 47);
        Fraction alongPass = FbmRotated(across * Fraction.Of(0.000012) - Fraction.Of(2.3), along * Fraction.Of(0.000026) + Fraction.Of(3.1), 2, cordSeed + 61);
        Fraction beltSignal = beltWave + Fraction.Of(0.24) * alongPass + Fraction.Of(0.14);

        Fraction rangeBelt = SmoothStep(Fraction.Of(-0.22), Fraction.Of(0.26), beltSignal);
        Fraction passMod = Fraction.Of(0.64) + Fraction.Of(0.36) * SmoothStep(Fraction.Of(-0.35), F0_45, alongPass);

        // Undulating intermontane sagebrush parks (2,420 - 2,710 m ASL — Middle Park / South Park)
        Fraction rwx = x + GradNoise(x * Fraction.Of(0.000080) + Fraction.Of(2.4), z * Fraction.Of(0.000080) - Fraction.Of(5.1), cordSeed + 67) * Fraction.Of(5600.0);
        Fraction rwz = z + GradNoise(x * Fraction.Of(0.000080) - Fraction.Of(6.3), z * Fraction.Of(0.000080) + Fraction.Of(3.8), cordSeed + 71) * Fraction.Of(5600.0);
        Fraction tiltM = Fraction.Max(F0, Fraction.Of(52.0) + Fraction.Of(0.00088) * (rwx * F0_80 - rwz * F0_60));
        Fraction valleyTrough = FbmRotated(rwx * Fraction.Of(0.000036) - Fraction.Of(4.1), rwz * Fraction.Of(0.000036) + Fraction.Of(2.6), 3, cordSeed + 73).Abs();
        Fraction gentleRoll = FbmRotated(rwx * Fraction.Of(0.00011) + Fraction.Of(2.8), rwz * Fraction.Of(0.00011) - Fraction.Of(5.3), 2, cordSeed + 89);
        Fraction basinElev = valleyDatumAslMeters.Meters() + Fraction.Of(5.0) + tiltM + Fraction.Of(72.0) * SmoothStep(F0, F0_55, valleyTrough) + Fraction.Of(25.0) * (F0_5 + F0_5 * gentleRoll);

        // 2. Exact G2 multi-ridged interior massifs + curved intersecting Precambrian shear troughs
        Fraction wx = x + GradNoise(x * Fraction.Of(0.000075) + Fraction.Of(4.3), z * Fraction.Of(0.000075) - Fraction.Of(5.7), seed + 141) * Fraction.Of(2700.0);
        Fraction wz = z + GradNoise(x * Fraction.Of(0.000075) - Fraction.Of(6.8), z * Fraction.Of(0.000075) + Fraction.Of(3.2), seed + 149) * Fraction.Of(2700.0);

        Fraction subMassif = F0_5 + F0_5 * FbmRotated(wx * Fraction.Of(0.000090) + Fraction.Of(1.8), wz * Fraction.Of(0.000090) - Fraction.Of(3.9), 3, seed + 241);
        Fraction ridges = ErodedRidgedMultifractal(
            wx * Fraction.Of(0.000136) + Fraction.Of(2.4),
            wz * Fraction.Of(0.000136) - Fraction.Of(7.1),
            octaves: 4, seed: seed + 293,
            lacunarity: Fraction.Of(2.08), gain: Fraction.Of(0.51), slopeDamp: Fraction.Of(0.62), ridgeSharpness: Fraction.Of(1.44));
        Fraction foothills = ErodedRidgedMultifractal(
            wx * Fraction.Of(0.00030) - Fraction.Of(4.1),
            wz * Fraction.Of(0.00030) + Fraction.Of(2.7),
            octaves: 3, seed: seed + 373,
            lacunarity: Fraction.Of(2.08), gain: Fraction.Of(0.48), slopeDamp: F0_60, ridgeSharpness: Fraction.Of(1.30));

        Fraction f1 = GradNoise(wx * Fraction.Of(0.00020) + Fraction.Of(3.1), wz * Fraction.Of(0.00015) - Fraction.Of(5.2), seed + 331).Abs();
        Fraction f2 = GradNoise(wx * Fraction.Of(0.00017) - Fraction.Of(5.8), wz * Fraction.Of(0.00022) + Fraction.Of(2.4), seed + 359).Abs();
        Fraction faultWeak = Fraction.Max(F1 - SmoothStep(F0, Fraction.Of(0.16), f1), F1 - SmoothStep(F0, Fraction.Of(0.16), f2));

        // 3. Standout 14er granite horns strictly via differential crystalline erodibility (0.55x K, zero circular buoyancy domes)
        Fraction hardCore = F0_5 + F0_5 * FbmRotated(wx * Fraction.Of(0.000085) - Fraction.Of(5.1), wz * Fraction.Of(0.000085) + Fraction.Of(3.7), 3, seed + 521);
        Fraction interiorMassif = rangeBelt * passMod * (Fraction.Of(0.52) + Fraction.Of(0.28) * subMassif + Fraction.Of(0.34) * ridges);
        Fraction uplift = Fraction.Of(0.000032) + Fraction.Of(0.00108) * interiorMassif + Fraction.Of(0.000085) * foothills * (F0_35 + F0_65 * rangeBelt);
        Fraction erodMult = Lerp(Fraction.Of(1.14), F0_55, SmoothStep(F0_35, F0_80, ridges * (F0_55 + F0_45 * hardCore))) + Fraction.Of(1.65) * faultWeak;

        Fraction micro = GradNoise(x * Fraction.Of(0.00052) - Fraction.Of(3.2), z * Fraction.Of(0.00052) + Fraction.Of(6.7), seed + 461) * Fraction.Of(13.0)
                       + GradNoise(x * Fraction.Of(0.0014) + Fraction.Of(7.4), z * Fraction.Of(0.0014) - Fraction.Of(2.1), seed + 467) * Fraction.Of(4.5);
        Fraction z0 = basinElev + Fraction.Of(275.0) * rangeBelt * (Fraction.Of(0.66) + Fraction.Of(0.34) * subMassif) + Fraction.Of(32.0) * foothills * rangeBelt - Fraction.Of(12.0) * faultWeak + micro;

        return (uplift, erodMult, Meter.Meters(z0), rangeBelt);
    }

    /// <summary>
    /// Solves one incremental strip [commitMinIx..commitMaxIx] x [commitMinIz..commitMaxIz] padded on all
    /// 4 sides by 27 L3 nodes (1,458 m = L6: capturing already-frozen terrain on frozen sides and a temporary
    /// open apron on unsolved outer sides), commits ONLY unfrozen nodes inside the commit box, and resamples
    /// newly completed L2 (18 m) C1 surface cells into sparse global pages.
    /// </summary>
    private void SolveAndCommitStripOnConsumer(long commitMinIx, long commitMaxIx, long commitMinIz, long commitMaxIz)
    {
        int padNodes = Math.Max(SolveApronNodes, FrozenCollarNodes); // 27 L3 nodes (1,458 m)
        long winMinIx = commitMinIx - padNodes;
        long winMaxIx = commitMaxIx + padNodes;
        long winMinIz = commitMinIz - padNodes;
        long winMaxIz = commitMaxIz + padNodes;

        int gridW = (int)(winMaxIx - winMinIx + 1L);
        int gridH = (int)(winMaxIz - winMinIz + 1L);
        int n = gridW * gridH;
        Fraction spacingFrac = NodeSpacingMeters.Meters();

        var nodeX = new Fraction[n];
        var nodeZ = new Fraction[n];
        var upliftMPerYr = new Fraction[n];
        var erodMult = new Fraction[n];
        var elevM = new Fraction[n];
        var sinuousGuide = new Fraction[n];
        var isFrozen = new bool[n];
        var frozenAreaM2 = new Fraction[n];
        var frozenDischargeM3s = new Fraction[n];
        var frozenTarnDepthM = new Fraction[n];
        var frozenTarnSurfM = new Fraction[n];

        // 1. Load already-frozen L3 nodes (immutable!) and initialize unfrozen nodes from global G12 tectonics.
        // Snapshot the touching L3Page grid once on the consumer thread so Parallel.For reads lock-free.
        long minPgX = WorldGrid.FloorDiv(winMinIx, L3PageSide);
        long maxPgX = WorldGrid.FloorDiv(winMaxIx, L3PageSide);
        long minPgZ = WorldGrid.FloorDiv(winMinIz, L3PageSide);
        long maxPgZ = WorldGrid.FloorDiv(winMaxIz, L3PageSide);
        int pgW = (int)(maxPgX - minPgX + 1L);
        int pgH = (int)(maxPgZ - minPgZ + 1L);
        var pageLookup = new L3Page?[pgW * pgH];
        for (int pz = 0; pz < pgH; pz++)
        {
            long pgZ = minPgZ + pz;
            int pRow = pz * pgW;
            for (int px = 0; px < pgW; px++)
            {
                _l3Pages.TryGetValue((minPgX + px, pgZ), out pageLookup[pRow + px]);
            }
        }

        Parallel.For(0, gridH, iz =>
        {
            long wiz = winMinIz + iz;
            long pgZ = WorldGrid.FloorDiv(wiz, L3PageSide);
            int lz = (int)(wiz - pgZ * L3PageSide);
            int pRowOff = (int)(pgZ - minPgZ) * pgW;
            int row = iz * gridW;

            for (int ix = 0; ix < gridW; ix++)
            {
                long wix = winMinIx + ix;
                int i = row + ix;
                Fraction jx = (Hash01(wix, wiz, Seed + 17) - F0_5) * F0_76; // [-0.38, +0.38] guaranteed convex!
                Fraction jz = (Hash01(wix, wiz, Seed + 31) - F0_5) * F0_76;
                Fraction wx = (Fraction.Of((double)wix) + jx) * spacingFrac;
                Fraction wz = (Fraction.Of((double)wiz) + jz) * spacingFrac;
                nodeX[i] = wx;
                nodeZ[i] = wz;

                Fraction mx = wx + GradNoise(wx * Fraction.Of(0.00025) + Fraction.Of(4.1), wz * Fraction.Of(0.00025) - Fraction.Of(2.3), Seed + 511) * Fraction.Of(1600.0);
                Fraction mz = wz + GradNoise(wx * Fraction.Of(0.00025) - Fraction.Of(6.7), wz * Fraction.Of(0.00025) + Fraction.Of(5.2), Seed + 523) * Fraction.Of(1600.0);
                sinuousGuide[i] = FbmRotated(mx * Fraction.Of(0.00034) + Fraction.Of(1.3), mz * Fraction.Of(0.00034) - Fraction.Of(3.9), 3, Seed + 541);

                long pgX = WorldGrid.FloorDiv(wix, L3PageSide);
                L3Page? pg = pageLookup[pRowOff + (int)(pgX - minPgX)];
                if (pg != null)
                {
                    int lx = (int)(wix - pgX * L3PageSide);
                    int pIdx = lz * L3PageSide + lx;
                    if (pg.IsFrozen[pIdx])
                    {
                        isFrozen[i] = true;
                        elevM[i] = pg.ElevM[pIdx];
                        frozenAreaM2[i] = pg.DrainAreaM2[pIdx];
                        frozenDischargeM3s[i] = pg.DischargeM3s[pIdx];
                        frozenTarnDepthM[i] = pg.TarnDepthM[pIdx];
                        frozenTarnSurfM[i] = pg.TarnSurfaceAslM[pIdx];
                        continue;
                    }
                }

                (Fraction u, Fraction kMult, Meter z0, _) = SampleG12Tectonics(Meter.Meters(wx), Meter.Meters(wz), Seed, ValleyDatumAslMeters);
                upliftMPerYr[i] = u;
                erodMult[i] = kMult;
                elevM[i] = z0.Meters();
            }
        });

        // 2. Exact Delaunay triangulation per jittered quad + CSR isotropic adjacency list + barycentric Voronoi dual areas!
        BuildDelaunayAdjacency(
            gridW, gridH, nodeX, nodeZ,
            out int[] triV0, out int[] triV1, out int[] triV2,
            out Fraction[] vorAreaM2, out int[] nbrOffset, out int[] nbrIdx,
            out Fraction[] nbrDist, out Fraction[] nbrInvDistSq);

        // 3. Perimeter outlets:
        //    - Open (unfrozen) outer edges: lowest 16% valley-mouth outlets (zero border ridges).
        //    - Frozen outer edges (far back of 27-node frozen collar): ALL frozen perimeter nodes are outlets
        //      so rivers draining from the new strip INTO frozen terrain exit smoothly without damming!
        var outletMask = new bool[n];
        var isPerimeter = new bool[n];
        var isFrozenPerim = new bool[n];
        int perimCount = 2 * gridW + 2 * (gridH - 2);
        var openPerimNodes = new int[perimCount];
        var openPerimZ0 = new Fraction[perimCount];
        int openPerimCount = 0;

        void RegisterPerim(int idx)
        {
            isPerimeter[idx] = true;
            if (isFrozen[idx])
            {
                outletMask[idx] = true;
                isFrozenPerim[idx] = true;
            }
            else
            {
                openPerimNodes[openPerimCount] = idx;
                openPerimZ0[openPerimCount] = elevM[idx];
                openPerimCount++;
            }
        }

        for (int x = 0; x < gridW; x++)
        {
            RegisterPerim(x);
            RegisterPerim((gridH - 1) * gridW + x);
        }
        for (int z = 1; z < gridH - 1; z++)
        {
            RegisterPerim(z * gridW);
            RegisterPerim(z * gridW + (gridW - 1));
        }

        if (openPerimCount > 0)
        {
            Array.Sort(openPerimZ0, 0, openPerimCount, Comparer<Fraction>.Create(CompareFractions));
            int threshIdx = openPerimCount == 1 ? 0 : Math.Clamp((openPerimCount * 16) / 100, 1, openPerimCount - 1);
            Fraction valleyExitZThresh = openPerimZ0[threshIdx];
            for (int pi = 0; pi < openPerimCount; pi++)
            {
                int idx = openPerimNodes[pi];
                if (elevM[idx] <= valleyExitZThresh)
                    outletMask[idx] = true;
            }
        }

        var filled = new Fraction[n];
        var visited = new bool[n];
        var popOrder = new int[n];
        var breachParent = new int[n];
        var recv = new int[n];
        var recvDist = new Fraction[n];
        var areaM2 = new Fraction[n];
        var workBuf = new Fraction[n];
        var workBuf2 = new Fraction[n];
        var heap = new FastMinHeap(n);

        WorldYears dtYears = TotalFluvialYears / Fraction.Of(FluvialSteps);
        Fraction dtYrFrac = dtYears.Years();
        Fraction kDtBase = BaseStreamPowerKPerYr * dtYears;
        Fraction chanInitFrac = ChannelInitAreaM2.SquareMeters();
        Fraction riverTaperLo = chanInitFrac * Fraction.Of(2.5);
        Fraction riverTaperHi = chanInitFrac * Fraction.Of(16.0);
        Fraction montaneKappaDt = (MontaneSoilKappaM2PerYr * dtYears).SquareMeters();
        Fraction soilKappaDt = (SoilKappaM2PerYr * dtYears).SquareMeters();
        Fraction rockKappaDt = (RockKappaM2PerYr * dtYears).SquareMeters();

        // 4. Stage 1 — Implicit Braun & Willett Voronoi Stream-Power Incision + Roering Nonlinear Hillslope Creep
        //    Frozen nodes NEVER change elevation, while participating in Priority-Flood, inbound/outbound drainage,
        //    and neighbor diffusion stencils so rivers and hillslopes flow seamlessly across the frozen edge!
        for (int step = 0; step < FluvialSteps; step++)
        {
            Fraction upliftRamp = step < FluvialSteps - 2 ? F1 : F0_25;
            Fraction stepUpliftScale = dtYrFrac * upliftRamp;
            for (int i = 0; i < n; i++)
            {
                if (!outletMask[i] && !isFrozen[i])
                    elevM[i] += upliftMPerYr[i] * stepUpliftScale;
            }

            RunVoronoiPriorityFlood(gridW, gridH, winMinIx, winMinIz, spacingFrac, nbrOffset, nbrIdx, nbrDist, elevM, sinuousGuide, filled, visited, popOrder, breachParent, heap, outletMask, out int popCount);

            Array.Fill(recv, -1);
            Parallel.For(0, n, i =>
            {
                if ((filled[i] - elevM[i]) > Fraction.Of(0.025) && breachParent[i] >= 0)
                {
                    int bp = breachParent[i];
                    recv[i] = bp;
                    Fraction dx = nodeX[bp] - nodeX[i], dz = nodeZ[bp] - nodeZ[i];
                    recvDist[i] = (dx * dx + dz * dz).Sqrt();
                    return;
                }

                Fraction e0 = filled[i];
                Fraction bestS = F0;
                int bestR = -1;
                Fraction bestD = spacingFrac;
                int s0 = nbrOffset[i], s1 = nbrOffset[i + 1];
                for (int e = s0; e < s1; e++)
                {
                    int nb = nbrIdx[e];
                    Fraction drop = e0 - filled[nb];
                    if (drop <= F0) continue;
                    Fraction d = nbrDist[e];
                    Fraction slp = drop / d;
                    if (slp > bestS) { bestS = slp; bestR = nb; bestD = d; }
                }
                if (bestR < 0 && breachParent[i] >= 0)
                {
                    bestR = breachParent[i];
                    Fraction dx = nodeX[bestR] - nodeX[i], dz = nodeZ[bestR] - nodeZ[i];
                    bestD = (dx * dx + dz * dz).Sqrt();
                }
                recv[i] = bestR;
                recvDist[i] = bestD;
            });

            Array.Copy(vorAreaM2, areaM2, n);
            for (int p = popCount - 1; p >= 0; p--)
            {
                int i = popOrder[p];
                int r = recv[i];
                if (r >= 0)
                {
                    // Seed real upstream frozen drainage area when frozen terrain drains inward into the collar or new strip!
                    if (isFrozen[i] && ((isFrozenPerim[i] && !isPerimeter[r]) || !isFrozen[r]))
                    {
                        if (frozenAreaM2[i] > areaM2[i])
                            areaM2[i] = frozenAreaM2[i];
                    }
                    areaM2[r] += areaM2[i];
                }
            }

            for (int p = 0; p < popCount; p++)
            {
                int i = popOrder[p];
                if (outletMask[i] || isFrozen[i]) continue;
                int r = recv[i];
                if (r < 0) continue;

                Fraction h = elevM[i];
                Fraction alpineDissect = SmoothStep(Fraction.Of(3460.0), Fraction.Of(3740.0), h);
                Fraction aCritEff = Lerp(chanInitFrac, vorAreaM2[i] * Fraction.Of(8.5), alpineDissect);
                Fraction a = areaM2[i];
                Fraction initRamp = SmoothStep(aCritEff * F0_45, aCritEff * Fraction.Of(2.8), a);
                if (initRamp < F1e_4) continue;

                Fraction alluvialDamp = Fraction.Of(0.36) + Fraction.Of(0.64) * SmoothStep(Fraction.Of(2560.0), Fraction.Of(3140.0), h);
                Fraction c = kDtBase * erodMult[i] * initRamp * alluvialDamp * a.Sqrt() / Fraction.Max(F1, recvDist[i]);

                Fraction zRec = elevM[r];
                Fraction zNew = (h + c * zRec) / (F1 + c);
                Fraction minDown = zRec + F1e_3;
                Fraction valleyFloorM = ValleyDatumAslMeters.Meters() + Fraction.Of(5.0);
                if (zNew < minDown && h >= minDown) zNew = minDown;
                if (zNew < valleyFloorM) zNew = valleyFloorM;
                elevM[i] = zNew;
            }

            Array.Copy(elevM, workBuf, n);
            for (int iter = 0; iter < ImplicitDiffusionIters; iter++)
            {
                Array.Copy(elevM, workBuf2, n);
                Parallel.For(0, n, i =>
                {
                    if (isFrozen[i]) return;
                    Fraction hC = workBuf2[i];
                    // Real Front Range elevation-coupled diffusivity: strong montane colluvial creep (< 3,120 m ASL ->
                    // 22-38% forested valley walls) transitioning to low-diffusivity crystalline granite (> 3,220 m -> 50-100%+ crags!)
                    Fraction montaneT = F1 - SmoothStep(Fraction.Of(2960.0), Fraction.Of(3160.0), hC);
                    Fraction alpineT = SmoothStep(Fraction.Of(3220.0), Fraction.Of(3460.0), hC);
                    Fraction riverProtect = F1 - Fraction.Of(0.85) * SmoothStep(riverTaperLo, riverTaperHi, areaM2[i]);
                    Fraction kappaDt = Lerp(Lerp(soilKappaDt, rockKappaDt, alpineT), montaneKappaDt, montaneT) * riverProtect;
                    if (kappaDt < Fraction.Of(1e-6)) return;

                    int s0 = nbrOffset[i], s1 = nbrOffset[i + 1];
                    Fraction wSum = F0, hSum = F0, maxS2 = F0;
                    for (int e = s0; e < s1; e++)
                    {
                        int nb = nbrIdx[e];
                        Fraction invD2 = nbrInvDistSq[e];
                        Fraction hNb = workBuf2[nb];
                        Fraction dh = hNb - hC;
                        Fraction s2 = (dh * dh) * invD2;
                        if (s2 > maxS2) maxS2 = s2;
                        wSum += invD2;
                        hSum += hNb * invD2;
                    }
                    if (wSum <= F0) return;

                    Fraction soilNl = Fraction.Max(Fraction.Of(0.20), F1 - maxS2 / SoilCriticalSlopeSq);
                    Fraction nlDenom = Lerp(soilNl, F1, alpineT);
                    Fraction alphaW = (kappaDt / nlDenom) * wSum * F0_35;
                    if (alphaW > Fraction.Of(28.0)) alphaW = Fraction.Of(28.0);

                    Fraction zTarget = (workBuf[i] + alphaW * (hSum / wSum)) / (F1 + alphaW);
                    elevM[i] = hC + F0_90 * (zTarget - hC);
                });
            }
        }

        // 5. Continuous pre-glacial drainage (strictly preserving frozen node elevations)
        EnforceVoronoiValleyDrainage(gridW, gridH, winMinIx, winMinIz, spacingFrac, nbrOffset, nbrIdx, nbrDist, elevM, isFrozen, sinuousGuide, filled, visited, popOrder, breachParent, heap);

        // 6. Elevation-coupled parabolic glacial U-valleys (> 2,750 m ASL; lower canyons stay genuinely V-shaped!)
        //    + sparse spaced N/NE headwater cirque tarns behind preserved riegel sills (strictly preserving frozen nodes)
        bool[] protectedTarnMask = ApplyVoronoiGlacialSculptingAndCirqueTarns(
            gridW, gridH, winMinIx, winMinIz, spacingFrac, nodeX, nodeZ, nbrOffset, nbrIdx, nbrDist, nbrInvDistSq, vorAreaM2,
            elevM, isFrozen, sinuousGuide, filled, visited, popOrder, breachParent, recv, areaM2, workBuf, heap, out IceQuarry[] iceHistory);

        // 7. Final authoritative Voronoi hydrology solve (drainage area, real Front Range discharge Q, gradients, tarn depths)
        RunVoronoiPriorityFlood(gridW, gridH, winMinIx, winMinIz, spacingFrac, nbrOffset, nbrIdx, nbrDist, elevM, sinuousGuide, filled, visited, popOrder, breachParent, heap, null, out int finalPopCount);

        var riverRecv = new int[n];
        Array.Fill(riverRecv, -1);
        var gradX = new Fraction[n];
        var gradZ = new Fraction[n];

        Parallel.For(0, n, i =>
        {
            Fraction e0 = filled[i];
            Fraction h0 = elevM[i];
            Fraction bestS = F0;
            int bestR = -1;
            Fraction gx = F0, gz = F0;
            int s0 = nbrOffset[i], s1 = nbrOffset[i + 1];
            int nodeDeg = s1 - s0;
            for (int e = s0; e < s1; e++)
            {
                int nb = nbrIdx[e];
                Fraction drop = e0 - filled[nb];
                if (drop > F0)
                {
                    Fraction slp = drop / nbrDist[e];
                    if (slp > bestS) { bestS = slp; bestR = nb; }
                }
                Fraction invD2 = nbrInvDistSq[e];
                Fraction dh = elevM[nb] - h0;
                gx += dh * (nodeX[nb] - nodeX[i]) * invD2;
                gz += dh * (nodeZ[nb] - nodeZ[i]) * invD2;
            }
            riverRecv[i] = bestR >= 0 ? bestR : breachParent[i];
            if (nodeDeg > 0)
            {
                Fraction sc = F2 / Fraction.Of(nodeDeg);
                gradX[i] = gx * sc;
                gradZ[i] = gz * sc;
            }
        });

        var finalDrainArea = new Fraction[n];
        var dischargeM3s = new Fraction[n];
        for (int i = 0; i < n; i++)
        {
            finalDrainArea[i] = vorAreaM2[i];
            Fraction elevT = ((elevM[i] - Fraction.Of(2650.0)) / Fraction.Of(1450.0)).Limit01();
            SpeedMps yieldMps = SpeedMps.Mps((Fraction.Of(0.018) + Fraction.Of(0.047) * elevT) * Fraction.Of(1e-6));
            dischargeM3s[i] = DischargeM3PerSec.FromRunoff(yieldMps, AreaM2.SquareMeters(vorAreaM2[i])).CubicMetersPerSec();
        }
        for (int p = finalPopCount - 1; p >= 0; p--)
        {
            int i = popOrder[p];
            int r = riverRecv[i];
            if (r >= 0)
            {
                if (isFrozen[i] && ((isFrozenPerim[i] && !isPerimeter[r]) || !isFrozen[r]))
                {
                    if (frozenAreaM2[i] > finalDrainArea[i])
                        finalDrainArea[i] = frozenAreaM2[i];
                    if (frozenDischargeM3s[i] > dischargeM3s[i])
                        dischargeM3s[i] = frozenDischargeM3s[i];
                }
                finalDrainArea[r] += finalDrainArea[i];
                dischargeM3s[r] += dischargeM3s[i];
            }
        }

        var tarnDepthM = new Fraction[n];
        var tarnSurfaceAslM = new Fraction[n];
        for (int i = 0; i < n; i++)
        {
            if (isFrozen[i])
            {
                // Preserve exact previously frozen hydrology/tarn attributes at frozen vertices for seamless triangle bridging.
                finalDrainArea[i] = frozenAreaM2[i];
                dischargeM3s[i] = frozenDischargeM3s[i];
                tarnDepthM[i] = frozenTarnDepthM[i];
                tarnSurfaceAslM[i] = frozenTarnSurfM[i];
                continue;
            }

            tarnSurfaceAslM[i] = elevM[i];
            if (protectedTarnMask[i])
            {
                Fraction d = Fraction.Max(F0, filled[i] - elevM[i]);
                if (d > F0_65)
                {
                    tarnDepthM[i] = d;
                    tarnSurfaceAslM[i] = filled[i];
                }
            }
        }

        // 8. Commit & Freeze ONLY unfrozen L3 nodes inside [commitMinIx..commitMaxIx] x [commitMinIz..commitMaxIz]
        //    (NEVER overwriting previously frozen nodes; open outer apron is discarded!).
        int localCommitMinX = (int)(commitMinIx - winMinIx);
        int localCommitMaxX = (int)(commitMaxIx - winMinIx);
        int localCommitMinZ = (int)(commitMinIz - winMinIz);
        int localCommitMaxZ = (int)(commitMaxIz - winMinIz);

        var nowFrozen = new bool[n];
        Array.Copy(isFrozen, nowFrozen, n);

        int newlyFrozenCount = 0;
        for (int iz = localCommitMinZ; iz <= localCommitMaxZ; iz++)
        {
            long wiz = winMinIz + iz;
            long pgZ = WorldGrid.FloorDiv(wiz, L3PageSide);
            int lz = (int)(wiz - pgZ * L3PageSide);
            int row = iz * gridW;

            long cachedPgX = long.MinValue;
            L3Page? page = null;

            for (int ix = localCommitMinX; ix <= localCommitMaxX; ix++)
            {
                int i = row + ix;
                if (isFrozen[i]) continue;

                long wix = winMinIx + ix;
                long pgX = WorldGrid.FloorDiv(wix, L3PageSide);
                if (pgX != cachedPgX)
                {
                    cachedPgX = pgX;
                    var key = (pgX, pgZ);
                    if (!_l3Pages.TryGetValue(key, out page))
                    {
                        page = new L3Page();
                        _l3Pages[key] = page;
                    }
                }

                int lx = (int)(wix - pgX * L3PageSide);
                int pIdx = lz * L3PageSide + lx;
                IceQuarry ice = iceHistory[i];
                if (ice.Present)
                    _iceHistory[(wix, wiz)] = ice;
                page!.ElevM[pIdx] = elevM[i];
                page.DrainAreaM2[pIdx] = finalDrainArea[i];
                page.DischargeM3s[pIdx] = dischargeM3s[i];
                page.TarnDepthM[pIdx] = tarnDepthM[i];
                page.TarnSurfaceAslM[pIdx] = tarnSurfaceAslM[i];
                page.GradX[pIdx] = gradX[i];
                page.GradZ[pIdx] = gradZ[i];
                page.IsFrozen[pIdx] = true;
                page.FrozenCount++;

                nowFrozen[i] = true;
                newlyFrozenCount++;
            }
        }

        if (newlyFrozenCount > 0)
            Interlocked.Add(ref _frozenL3NodeCount, newlyFrozenCount);

        // 9. Resample & commit every unfrozen L2 (18 m) sample whose full 6x6 L3 stencil (vertices + 1-ring)
        //    is now 100% permanently frozen inside this window (NEVER touching already-committed L2 samples
        //    and NEVER depending on discarded open-apron nodes!).
        long l2MinX = Math.Max((commitMinIx - 3L) * L2PerL3Axis, (winMinIx + 2L) * L2PerL3Axis);
        long l2MaxX = Math.Min((commitMaxIx + 2L) * L2PerL3Axis + (L2PerL3Axis - 1L), (winMaxIx - 3L) * L2PerL3Axis + (L2PerL3Axis - 1L));
        long l2MinZ = Math.Max((commitMinIz - 3L) * L2PerL3Axis, (winMinIz + 2L) * L2PerL3Axis);
        long l2MaxZ = Math.Min((commitMaxIz + 2L) * L2PerL3Axis + (L2PerL3Axis - 1L), (winMaxIz - 3L) * L2PerL3Axis + (L2PerL3Axis - 1L));

        ResampleWindowOntoL2Pages(
            winMinIx, winMinIz, gridW, gridH,
            l2MinX, l2MaxX, l2MinZ, l2MaxZ,
            nowFrozen,
            nodeX, nodeZ, elevM, gradX, gradZ,
            finalDrainArea, dischargeM3s, tarnDepthM, tarnSurfaceAslM,
            triV0, triV1, triV2);
    }

    /// <summary>
    /// Fallback resampler for the rare case where all L3 nodes in a region were already frozen across prior
    /// solves, yet an L2 bridge sample between islands still needs to be populated from frozen L3 data.
    /// </summary>
    private void ResampleMissingL2FromFrozenL3(long l2MinX, long l2MaxX, long l2MinZ, long l2MaxZ)
    {
        long winMinIx = WorldGrid.FloorDiv(l2MinX, L2PerL3Axis) - 2L;
        long winMaxIx = WorldGrid.FloorDiv(l2MaxX, L2PerL3Axis) + 3L;
        long winMinIz = WorldGrid.FloorDiv(l2MinZ, L2PerL3Axis) - 2L;
        long winMaxIz = WorldGrid.FloorDiv(l2MaxZ, L2PerL3Axis) + 3L;

        int gridW = (int)(winMaxIx - winMinIx + 1L);
        int gridH = (int)(winMaxIz - winMinIz + 1L);
        int n = gridW * gridH;
        Fraction spacingFrac = NodeSpacingMeters.Meters();

        var nodeX = new Fraction[n];
        var nodeZ = new Fraction[n];
        var elevM = new Fraction[n];
        var drainAreaM2 = new Fraction[n];
        var dischargeM3s = new Fraction[n];
        var tarnDepthM = new Fraction[n];
        var tarnSurfaceAslM = new Fraction[n];
        var nowFrozen = new bool[n];

        for (int iz = 0; iz < gridH; iz++)
        {
            long wiz = winMinIz + iz;
            long pgZ = WorldGrid.FloorDiv(wiz, L3PageSide);
            int lz = (int)(wiz - pgZ * L3PageSide);
            int row = iz * gridW;

            for (int ix = 0; ix < gridW; ix++)
            {
                long wix = winMinIx + ix;
                int i = row + ix;
                Fraction jx = (Hash01(wix, wiz, Seed + 17) - F0_5) * F0_76;
                Fraction jz = (Hash01(wix, wiz, Seed + 31) - F0_5) * F0_76;
                nodeX[i] = (Fraction.Of((double)wix) + jx) * spacingFrac;
                nodeZ[i] = (Fraction.Of((double)wiz) + jz) * spacingFrac;

                long pgX = WorldGrid.FloorDiv(wix, L3PageSide);
                if (_l3Pages.TryGetValue((pgX, pgZ), out L3Page? pg))
                {
                    int lx = (int)(wix - pgX * L3PageSide);
                    int pIdx = lz * L3PageSide + lx;
                    if (pg.IsFrozen[pIdx])
                    {
                        nowFrozen[i] = true;
                        elevM[i] = pg.ElevM[pIdx];
                        drainAreaM2[i] = pg.DrainAreaM2[pIdx];
                        dischargeM3s[i] = pg.DischargeM3s[pIdx];
                        tarnDepthM[i] = pg.TarnDepthM[pIdx];
                        tarnSurfaceAslM[i] = pg.TarnSurfaceAslM[pIdx];
                    }
                }
            }
        }

        BuildDelaunayAdjacency(
            gridW, gridH, nodeX, nodeZ,
            out int[] triV0, out int[] triV1, out int[] triV2,
            out _, out int[] nbrOffset, out int[] nbrIdx, out _, out Fraction[] nbrInvDistSq);

        var gradX = new Fraction[n];
        var gradZ = new Fraction[n];
        Parallel.For(0, n, i =>
        {
            Fraction h0 = elevM[i];
            Fraction gx = F0, gz = F0;
            int s0 = nbrOffset[i], s1 = nbrOffset[i + 1];
            int nodeDeg = s1 - s0;
            for (int e = s0; e < s1; e++)
            {
                int nb = nbrIdx[e];
                Fraction invD2 = nbrInvDistSq[e];
                Fraction dh = elevM[nb] - h0;
                gx += dh * (nodeX[nb] - nodeX[i]) * invD2;
                gz += dh * (nodeZ[nb] - nodeZ[i]) * invD2;
            }
            if (nodeDeg > 0)
            {
                Fraction sc = F2 / Fraction.Of(nodeDeg);
                gradX[i] = gx * sc;
                gradZ[i] = gz * sc;
            }
        });

        ResampleWindowOntoL2Pages(
            winMinIx, winMinIz, gridW, gridH,
            l2MinX, l2MaxX, l2MinZ, l2MaxZ,
            nowFrozen,
            nodeX, nodeZ, elevM, gradX, gradZ,
            drainAreaM2, dischargeM3s, tarnDepthM, tarnSurfaceAslM,
            triV0, triV1, triV2);
    }

    private void ResampleWindowOntoL2Pages(
        long winMinIx, long winMinIz, int gridW, int gridH,
        long l2MinX, long l2MaxX, long l2MinZ, long l2MaxZ,
        bool[] nowFrozen,
        Fraction[] nodeX, Fraction[] nodeZ, Fraction[] elevM, Fraction[] gradX, Fraction[] gradZ,
        Fraction[] drainAreaM2, Fraction[] dischargeM3s, Fraction[] tarnDepthM, Fraction[] tarnSurfaceAslM,
        int[] triV0, int[] triV1, int[] triV2)
    {
        if (l2MinX > l2MaxX || l2MinZ > l2MaxZ) return;

        // Build 2D prefix sum of nowFrozen so checking all 6x6 = 36 L3 stencil nodes is O(1)!
        int pW = gridW + 1;
        var prefix = new int[pW * (gridH + 1)];
        for (int iz = 0; iz < gridH; iz++)
        {
            int srcRow = iz * gridW;
            int curRow = (iz + 1) * pW;
            int prevRow = iz * pW;
            int rowSum = 0;
            for (int ix = 0; ix < gridW; ix++)
            {
                if (nowFrozen[srcRow + ix]) rowSum++;
                prefix[curRow + ix + 1] = prefix[prevRow + ix + 1] + rowSum;
            }
        }

        long minPgX = WorldGrid.FloorDiv(l2MinX, L2PageSide);
        long maxPgX = WorldGrid.FloorDiv(l2MaxX, L2PageSide);
        long minPgZ = WorldGrid.FloorDiv(l2MinZ, L2PageSide);
        long maxPgZ = WorldGrid.FloorDiv(l2MaxZ, L2PageSide);

        var workPages = new List<(long PgX, long PgZ, L2Page Page, bool IsNew)>(
            (int)((maxPgX - minPgX + 1L) * (maxPgZ - minPgZ + 1L)));

        for (long pgZ = minPgZ; pgZ <= maxPgZ; pgZ++)
        {
            for (long pgX = minPgX; pgX <= maxPgX; pgX++)
            {
                if (_l2Pages.TryGetValue((pgX, pgZ), out L2Page? existing))
                {
                    if (!existing.IsFull)
                        workPages.Add((pgX, pgZ, existing, false));
                }
                else
                {
                    workPages.Add((pgX, pgZ, new L2Page(pgX, pgZ), true));
                }
            }
        }

        if (workPages.Count == 0) return;

        Fraction resampleSpacing = ResampleGridSpacingMeters.Meters();
        var addedCounts = new int[workPages.Count];

        Parallel.For(0, workPages.Count, wi =>
        {
            (long pgX, long pgZ, L2Page page, _) = workPages[wi];
            long baseX = pgX * L2PageSide;
            long baseZ = pgZ * L2PageSide;
            int lx0 = l2MinX > baseX ? (int)(l2MinX - baseX) : 0;
            int lx1 = l2MaxX < baseX + L2PageSide - 1L ? (int)(l2MaxX - baseX) : L2PageSide - 1;
            int lz0 = l2MinZ > baseZ ? (int)(l2MinZ - baseZ) : 0;
            int lz1 = l2MaxZ < baseZ + L2PageSide - 1L ? (int)(l2MaxZ - baseZ) : L2PageSide - 1;

            int added = 0;
            for (int lz = lz0; lz <= lz1; lz++)
            {
                long giz = baseZ + lz;
                int baseQz = (int)(WorldGrid.FloorDiv(giz, L2PerL3Axis) - winMinIz);
                if (baseQz < 2 || baseQz > gridH - 4) continue;

                Fraction pz = Fraction.Of((double)giz) * resampleSpacing;
                int pz0 = (baseQz - 2) * pW;
                int pz1 = (baseQz + 4) * pW;
                int pRow = lz * L2PageSide;

                for (int lx = lx0; lx <= lx1; lx++)
                {
                    int idx = pRow + lx;
                    if (page.HasSample[idx]) continue;

                    long gix = baseX + lx;
                    int baseQx = (int)(WorldGrid.FloorDiv(gix, L2PerL3Axis) - winMinIx);
                    if (baseQx < 2 || baseQx > gridW - 4) continue;

                    // Require all 6x6 = 36 L3 vertices + 1-ring around this L2 sample to be permanently frozen.
                    int x0 = baseQx - 2;
                    int x1 = baseQx + 4;
                    int frozen36 = prefix[pz1 + x1] - prefix[pz0 + x1] - prefix[pz1 + x0] + prefix[pz0 + x0];
                    if (frozen36 != 36) continue;

                    Fraction px = Fraction.Of((double)gix) * resampleSpacing;
                    SampleVoronoiMeshPoint(
                        gridW, gridH, baseQx, baseQz, px, pz,
                        nodeX, nodeZ, elevM, gradX, gradZ,
                        drainAreaM2, dischargeM3s, tarnDepthM, tarnSurfaceAslM,
                        triV0, triV1, triV2,
                        out Fraction hOut, out Fraction aOut, out Fraction qOut, out Fraction tdOut, out Fraction tsOut);

                    page.ElevM[idx] = hOut;
                    page.DrainAreaM2[idx] = aOut;
                    page.DischargeM3s[idx] = qOut;
                    page.TarnDepthM[idx] = tdOut;
                    page.TarnSurfaceAslM[idx] = tsOut;
                    Volatile.Write(ref page.HasSample[idx], true);
                    added++;
                }
            }

            if (added > 0)
                Volatile.Write(ref page.SampleCount, page.SampleCount + added);
            addedCounts[wi] = added;
        });

        // Publish brand-new L2 pages after all their fields & SampleCount are populated!
        for (int wi = 0; wi < workPages.Count; wi++)
        {
            if (workPages[wi].IsNew && addedCounts[wi] > 0)
            {
                _l2Pages.TryAdd((workPages[wi].PgX, workPages[wi].PgZ), workPages[wi].Page);
            }
        }
    }

    private static void BuildDelaunayAdjacency(
        int gridW, int gridH, Fraction[] nodeX, Fraction[] nodeZ,
        out int[] triV0, out int[] triV1, out int[] triV2,
        out Fraction[] vorAreaM2, out int[] nbrOffset, out int[] nbrIdx,
        out Fraction[] nbrDist, out Fraction[] nbrInvDistSq)
    {
        int n = gridW * gridH;
        int numQuads = (gridW - 1) * (gridH - 1);
        int numTris = numQuads * 2;
        triV0 = new int[numTris];
        triV1 = new int[numTris];
        triV2 = new int[numTris];
        vorAreaM2 = new Fraction[n];
        var deg = new int[n];

        int tIdx = 0;
        for (int iz = 0; iz < gridH - 1; iz++)
        {
            int row0 = iz * gridW;
            int row1 = row0 + gridW;
            for (int ix = 0; ix < gridW - 1; ix++)
            {
                int a = row0 + ix;
                int b = a + 1;
                int c = row1 + ix + 1;
                int d = row1 + ix;

                bool useBD = ShouldFlipToBD(nodeX[a], nodeZ[a], nodeX[b], nodeZ[b], nodeX[c], nodeZ[c], nodeX[d], nodeZ[d]);
                if (!useBD)
                {
                    triV0[tIdx] = a; triV1[tIdx] = b; triV2[tIdx] = c; tIdx++;
                    triV0[tIdx] = a; triV1[tIdx] = c; triV2[tIdx] = d; tIdx++;

                    Fraction area1 = TriArea(nodeX[a], nodeZ[a], nodeX[b], nodeZ[b], nodeX[c], nodeZ[c]) * InvThree;
                    Fraction area2 = TriArea(nodeX[a], nodeZ[a], nodeX[c], nodeZ[c], nodeX[d], nodeZ[d]) * InvThree;
                    vorAreaM2[a] += area1 + area2;
                    vorAreaM2[b] += area1;
                    vorAreaM2[c] += area1 + area2;
                    vorAreaM2[d] += area2;
                    deg[a]++; deg[c]++;
                }
                else
                {
                    triV0[tIdx] = a; triV1[tIdx] = b; triV2[tIdx] = d; tIdx++;
                    triV0[tIdx] = b; triV1[tIdx] = c; triV2[tIdx] = d; tIdx++;

                    Fraction area1 = TriArea(nodeX[a], nodeZ[a], nodeX[b], nodeZ[b], nodeX[d], nodeZ[d]) * InvThree;
                    Fraction area2 = TriArea(nodeX[b], nodeZ[b], nodeX[c], nodeZ[c], nodeX[d], nodeZ[d]) * InvThree;
                    vorAreaM2[a] += area1;
                    vorAreaM2[b] += area1 + area2;
                    vorAreaM2[c] += area2;
                    vorAreaM2[d] += area1 + area2;
                    deg[b]++; deg[d]++;
                }

                deg[a]++; deg[b]++;
                deg[a]++; deg[d]++;
                if (ix == gridW - 2) { deg[b]++; deg[c]++; }
                if (iz == gridH - 2) { deg[d]++; deg[c]++; }
            }
        }

        nbrOffset = new int[n + 1];
        for (int i = 0; i < n; i++) nbrOffset[i + 1] = nbrOffset[i] + deg[i];
        int totalDirEdges = nbrOffset[n];
        nbrIdx = new int[totalDirEdges];
        nbrDist = new Fraction[totalDirEdges];
        nbrInvDistSq = new Fraction[totalDirEdges];
        var writePos = new int[n];
        Array.Copy(nbrOffset, writePos, n);

        int[] localNbrIdx = nbrIdx;
        Fraction[] localNbrDist = nbrDist;
        Fraction[] localNbrInvDistSq = nbrInvDistSq;

        void AddUndirectedEdge(int u, int v)
        {
            Fraction dx = nodeX[v] - nodeX[u];
            Fraction dz = nodeZ[v] - nodeZ[u];
            Fraction d2 = dx * dx + dz * dz;
            Fraction dist = d2.Sqrt();
            Fraction invD2 = F1 / Fraction.Max(F1, d2);
            int pu = writePos[u]++;
            localNbrIdx[pu] = v; localNbrDist[pu] = dist; localNbrInvDistSq[pu] = invD2;
            int pv = writePos[v]++;
            localNbrIdx[pv] = u; localNbrDist[pv] = dist; localNbrInvDistSq[pv] = invD2;
        }

        for (int iz = 0; iz < gridH - 1; iz++)
        {
            int row0 = iz * gridW;
            int row1 = row0 + gridW;
            for (int ix = 0; ix < gridW - 1; ix++)
            {
                int a = row0 + ix, b = a + 1, c = row1 + ix + 1, d = row1 + ix;
                AddUndirectedEdge(a, b);
                AddUndirectedEdge(a, d);
                if (ix == gridW - 2) AddUndirectedEdge(b, c);
                if (iz == gridH - 2) AddUndirectedEdge(d, c);

                int triBase = (iz * (gridW - 1) + ix) * 2;
                if (triV2[triBase] == c) AddUndirectedEdge(a, c);
                else AddUndirectedEdge(b, d);
            }
        }

        // Canonical neighbor sort by global (worldZ, worldX) for deterministic tie-breaking!
        for (int i = 0; i < n; i++)
        {
            int s = nbrOffset[i], e = nbrOffset[i + 1];
            for (int a = s + 1; a < e; a++)
            {
                int keyI = localNbrIdx[a]; Fraction keyD = localNbrDist[a]; Fraction keyInv = localNbrInvDistSq[a];
                Fraction keyZ = nodeZ[keyI], keyX = nodeX[keyI];
                int b = a - 1;
                while (b >= s && (nodeZ[localNbrIdx[b]] > keyZ || (nodeZ[localNbrIdx[b]] == keyZ && nodeX[localNbrIdx[b]] > keyX)))
                {
                    localNbrIdx[b + 1] = localNbrIdx[b];
                    localNbrDist[b + 1] = localNbrDist[b];
                    localNbrInvDistSq[b + 1] = localNbrInvDistSq[b];
                    b--;
                }
                localNbrIdx[b + 1] = keyI; localNbrDist[b + 1] = keyD; localNbrInvDistSq[b + 1] = keyInv;
            }
        }
    }

    private static void SampleVoronoiMeshPoint(
        int gridW, int gridH, int baseQx, int baseQz, Fraction px, Fraction pz,
        Fraction[] nodeX, Fraction[] nodeZ, Fraction[] elevM, Fraction[] gradX, Fraction[] gradZ,
        Fraction[] drainAreaM2, Fraction[] dischargeM3s, Fraction[] tarnDepthM, Fraction[] tarnSurfaceAslM,
        int[] triV0, int[] triV1, int[] triV2,
        out Fraction hOut, out Fraction aOut, out Fraction qOut, out Fraction tdOut, out Fraction tsOut)
    {
        if (TrySampleVoronoiQuad(gridW, baseQx, baseQz, px, pz, nodeX, nodeZ, elevM, gradX, gradZ, drainAreaM2, dischargeM3s, tarnDepthM, tarnSurfaceAslM, triV0, triV1, triV2, out hOut, out aOut, out qOut, out tdOut, out tsOut))
            return;

        for (int dz = -1; dz <= 1; dz++)
        {
            int qz = baseQz + dz;
            if ((uint)qz >= (uint)(gridH - 1)) continue;
            for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dz == 0) continue;
                int qx = baseQx + dx;
                if ((uint)qx >= (uint)(gridW - 1)) continue;
                if (TrySampleVoronoiQuad(gridW, qx, qz, px, pz, nodeX, nodeZ, elevM, gradX, gradZ, drainAreaM2, dischargeM3s, tarnDepthM, tarnSurfaceAslM, triV0, triV1, triV2, out hOut, out aOut, out qOut, out tdOut, out tsOut))
                    return;
            }
        }

        int fallbackIdx = baseQz * gridW + baseQx;
        hOut = elevM[fallbackIdx];
        aOut = drainAreaM2[fallbackIdx];
        qOut = dischargeM3s[fallbackIdx];
        tdOut = tarnDepthM[fallbackIdx];
        tsOut = tarnSurfaceAslM[fallbackIdx];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TrySampleVoronoiQuad(
        int gridW, int qx, int qz, Fraction px, Fraction pz,
        Fraction[] nodeX, Fraction[] nodeZ, Fraction[] elevM, Fraction[] gradX, Fraction[] gradZ,
        Fraction[] drainAreaM2, Fraction[] dischargeM3s, Fraction[] tarnDepthM, Fraction[] tarnSurfaceAslM,
        int[] triV0, int[] triV1, int[] triV2,
        out Fraction hOut, out Fraction aOut, out Fraction qOut, out Fraction tdOut, out Fraction tsOut)
    {
        int triBase = (qz * (gridW - 1) + qx) * 2;
        if (TrySampleVoronoiTriangle(triBase, px, pz, nodeX, nodeZ, elevM, gradX, gradZ, drainAreaM2, dischargeM3s, tarnDepthM, tarnSurfaceAslM, triV0, triV1, triV2, out hOut, out aOut, out qOut, out tdOut, out tsOut))
            return true;
        return TrySampleVoronoiTriangle(triBase + 1, px, pz, nodeX, nodeZ, elevM, gradX, gradZ, drainAreaM2, dischargeM3s, tarnDepthM, tarnSurfaceAslM, triV0, triV1, triV2, out hOut, out aOut, out qOut, out tdOut, out tsOut);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TrySampleVoronoiTriangle(
        int triIdx, Fraction px, Fraction pz,
        Fraction[] nodeX, Fraction[] nodeZ, Fraction[] elevM, Fraction[] gradX, Fraction[] gradZ,
        Fraction[] drainAreaM2, Fraction[] dischargeM3s, Fraction[] tarnDepthM, Fraction[] tarnSurfaceAslM,
        int[] triV0, int[] triV1, int[] triV2,
        out Fraction hOut, out Fraction aOut, out Fraction qOut, out Fraction tdOut, out Fraction tsOut)
    {
        int v0 = triV0[triIdx], v1 = triV1[triIdx], v2 = triV2[triIdx];
        Fraction x0 = nodeX[v0], z0 = nodeZ[v0];
        Fraction x1 = nodeX[v1], z1 = nodeZ[v1];
        Fraction x2 = nodeX[v2], z2 = nodeZ[v2];

        Fraction det = (z1 - z2) * (x0 - x2) + (x2 - x1) * (z0 - z2);
        if (det.Abs() < TinyEps)
        {
            hOut = aOut = qOut = tdOut = tsOut = F0;
            return false;
        }

        Fraction invDet = F1 / det;
        Fraction w0 = ((z1 - z2) * (px - x2) + (x2 - x1) * (pz - z2)) * invDet;
        if (w0 < NegBaryEps) { hOut = aOut = qOut = tdOut = tsOut = F0; return false; }
        Fraction w1 = ((z2 - z0) * (px - x2) + (x0 - x2) * (pz - z2)) * invDet;
        if (w1 < NegBaryEps) { hOut = aOut = qOut = tdOut = tsOut = F0; return false; }
        Fraction w2 = F1 - w0 - w1;
        if (w2 < NegBaryEps) { hOut = aOut = qOut = tdOut = tsOut = F0; return false; }

        if (w0 < F0) w0 = F0;
        if (w1 < F0) w1 = F0;
        if (w2 < F0) w2 = F0;
        Fraction wSum = w0 + w1 + w2;
        if (wSum > F0) { w0 /= wSum; w1 /= wSum; w2 /= wSum; }

        Fraction h0 = elevM[v0], h1 = elevM[v1], h2 = elevM[v2];
        Fraction hSmooth = w0 * h0 + w1 * h1 + w2 * h2
            + EdgeHermiteTerm(w0, w1, x0, z0, h0, gradX[v0], gradZ[v0], x1, z1, h1, gradX[v1], gradZ[v1])
            + EdgeHermiteTerm(w1, w2, x1, z1, h1, gradX[v1], gradZ[v1], x2, z2, h2, gradX[v2], gradZ[v2])
            + EdgeHermiteTerm(w2, w0, x2, z2, h2, gradX[v2], gradZ[v2], x0, z0, h0, gradX[v0], gradZ[v0]);

        Fraction minH = Fraction.Min(h0, Fraction.Min(h1, h2));
        Fraction maxH = Fraction.Max(h0, Fraction.Max(h1, h2));
        hOut = hSmooth.LimitTo(minH - F2, maxH + F2);
        aOut = Fraction.Max(F0, w0 * drainAreaM2[v0] + w1 * drainAreaM2[v1] + w2 * drainAreaM2[v2]);
        qOut = Fraction.Max(F0, w0 * dischargeM3s[v0] + w1 * dischargeM3s[v1] + w2 * dischargeM3s[v2]);

        Fraction td = w0 * tarnDepthM[v0] + w1 * tarnDepthM[v1] + w2 * tarnDepthM[v2];
        if (td > F0_25)
        {
            Fraction sSurf = F0, sW = F0;
            if (tarnDepthM[v0] > F0_10) { sSurf += w0 * tarnSurfaceAslM[v0]; sW += w0; }
            if (tarnDepthM[v1] > F0_10) { sSurf += w1 * tarnSurfaceAslM[v1]; sW += w1; }
            if (tarnDepthM[v2] > F0_10) { sSurf += w2 * tarnSurfaceAslM[v2]; sW += w2; }
            tdOut = td;
            tsOut = sW > F1e_4 ? sSurf / sW : hOut;
        }
        else
        {
            tdOut = F0;
            tsOut = hOut;
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction EdgeHermiteTerm(
        Fraction wi, Fraction wj,
        Fraction xi, Fraction zi, Fraction hi, Fraction gxi, Fraction gzi,
        Fraction xj, Fraction zj, Fraction hj, Fraction gxj, Fraction gzj)
    {
        Fraction prod = wi * wj;
        if (prod <= F1e_8) return F0;

        Fraction dx = xj - xi;
        Fraction dz = zj - zi;
        Fraction dh = hj - hi;
        Fraction maxTan = dh.Abs() * F1_65 + F1;
        Fraction ti = (gxi * dx + gzi * dz).LimitTo(-maxTan, maxTan);
        Fraction tj = (gxj * dx + gzj * dz).LimitTo(-maxTan, maxTan);
        // Suppress tangent smoothing on a daylighted alpine rock face. Shared
        // edges use the same two vertices regardless of triangle orientation.
        Fraction alpine = SmoothStep(StageBPhysicsConstants.FrostCrackLowAslMeters.Meters(),
            StageBPhysicsConstants.FrostCrackPeakAslMeters.Meters(), (hi + hj) * F0_5);
        Fraction smooth = F1;
        if (alpine > F0)
        {
            Fraction grade = dh.Abs() / (dx*dx + dz*dz).Sqrt();
            smooth -= alpine * SmoothStep(Fraction.Of(0.35), Fraction.Of(0.70), grade);
        }
        return prod * F0_65 * smooth * (wi * (ti - dh) + wj * (dh - tj));
    }

    private bool[] ApplyVoronoiGlacialSculptingAndCirqueTarns(
        int gridW, int gridH, long winMinIx, long winMinIz, Fraction spacingFrac,
        Fraction[] nodeX, Fraction[] nodeZ,
        int[] nbrOffset, int[] nbrIdx, Fraction[] nbrDist, Fraction[] nbrInvDistSq, Fraction[] vorAreaM2,
        Fraction[] elevM, bool[] isFrozen, Fraction[] sinuousGuide, Fraction[] filled, bool[] visited,
        int[] popOrder, int[] breachParent, int[] recv, Fraction[] iceFlux, Fraction[] workBuf,
        FastMinHeap heap, out IceQuarry[] iceHistory)
    {
        int n = gridW * gridH;
        RunVoronoiPriorityFlood(gridW, gridH, winMinIx, winMinIz, spacingFrac, nbrOffset, nbrIdx, nbrDist, elevM, sinuousGuide, filled, visited, popOrder, breachParent, heap, null, out int popCount);

        Array.Fill(recv, -1);
        var gradX = new Fraction[n];
        var gradZ = new Fraction[n];
        Parallel.For(0, n, i =>
        {
            Fraction e0 = filled[i];
            Fraction h0 = elevM[i];
            Fraction bestS = F0;
            int bestR = -1;
            Fraction gx = F0, gz = F0;
            int s0 = nbrOffset[i], s1 = nbrOffset[i + 1];
            int nodeDeg = s1 - s0;
            for (int e = s0; e < s1; e++)
            {
                int nb = nbrIdx[e];
                Fraction drop = e0 - filled[nb];
                if (drop > F0)
                {
                    Fraction slp = drop / nbrDist[e];
                    if (slp > bestS) { bestS = slp; bestR = nb; }
                }
                Fraction invD2 = nbrInvDistSq[e];
                Fraction dh = elevM[nb] - h0;
                gx += dh * (nodeX[nb] - nodeX[i]) * invD2;
                gz += dh * (nodeZ[nb] - nodeZ[i]) * invD2;
            }
            recv[i] = bestR >= 0 ? bestR : breachParent[i];
            if (nodeDeg > 0)
            {
                Fraction sc = F2 / Fraction.Of(nodeDeg);
                gradX[i] = gx * sc;
                gradZ[i] = gz * sc;
            }
        });

        var waterArea = new Fraction[n];
        Array.Copy(vorAreaM2, waterArea, n);
        Array.Clear(iceFlux, 0, n);
        Fraction elaSouthF = ElaSouthAslMeters.Meters();
        Fraction elaNorthF = ElaNorthAslMeters.Meters();
        for (int i = 0; i < n; i++)
        {
            Fraction slp = (gradX[i] * gradX[i] + gradZ[i] * gradZ[i]).Sqrt();
            Fraction leeNE = slp > Fraction.Of(0.02)
                ? ((gradZ[i] * F0_80 - gradX[i] * F0_60) / slp).LimitTo(-F1, F1)
                : F0;
            Fraction ela = Lerp(elaSouthF, elaNorthF, F0_5 + F0_5 * leeNE);
            Fraction b = ((elevM[i] - ela) * Fraction.Of(0.0028)).LimitTo(Fraction.Of(-1.45), Fraction.Of(1.85));
            iceFlux[i] = b * vorAreaM2[i];
        }
        for (int p = popCount - 1; p >= 0; p--)
        {
            int i = popOrder[p];
            int r = recv[i];
            if (r >= 0) waterArea[r] += waterArea[i];
            if (iceFlux[i] <= F0) { iceFlux[i] = F0; continue; }
            if (r >= 0) iceFlux[r] += iceFlux[i];
        }

        // High-elevation (> 2,750 m / ~9,000 ft) monotonic parabolic glacial U-valleys ONLY!
        // Lower unglaciated canyons (< 2,750 m) receive ZERO U-widening and remain genuinely V-shaped!
        iceHistory = new IceQuarry[n];
        var iceAxis = new int[n];
        Array.Fill(iceAxis, -1);
        Fraction[] valleyCut = workBuf;
        Array.Clear(valleyCut, 0, n);
        Fraction maxRadM = Fraction.Of(580.0);
        int maxRadNodes = Math.Clamp((maxRadM / spacingFrac).CeilingToInt(), 2, 16);
        Fraction glacTermLo = (GlacialTerminusMinAslMeters - Meter.Create(50.0)).Meters();
        Fraction glacTermHi = (GlacialTerminusMinAslMeters + Meter.Create(210.0)).Meters();
        Fraction minIceFlux = Fraction.Of(3.8e5);
        Fraction fullIceFlux = Fraction.Of(3.2e6);
        Fraction minHalfWidth = spacingFrac * F0_80;

        for (int iz = 1; iz < gridH - 1; iz++)
        {
            int row = iz * gridW;
            for (int ix = 1; ix < gridW - 1; ix++)
            {
                int i = row + ix;
                Fraction hVal = elevM[i];
                if (hVal < glacTermLo) continue;

                Fraction qIce = iceFlux[i];
                if (qIce <= minIceFlux) continue;

                Fraction termGate = SmoothStep(glacTermLo, glacTermHi, hVal);
                Fraction iceRamp = SmoothStep(minIceFlux, fullIceFlux, qIce);
                Fraction ratio = qIce / minIceFlux;
                Fraction halfWidthM = (Fraction.Of(155.0) * ratio.Pow(Fraction.Of(0.36))).LimitTo(Fraction.Of(155.0), Fraction.Of(500.0)) * GlacialValleyWidthScale;
                Fraction depthM = (Fraction.Of(24.0) * ratio.Pow(Fraction.Of(0.32))).LimitTo(Fraction.Of(9.0), Fraction.Of(135.0)) * GlacialValleyDepthScale * iceRamp * termGate;
                if (depthM < F2 || halfWidthM < minHalfWidth) continue;

                int rNodes = Math.Min(maxRadNodes, (halfWidthM / spacingFrac).CeilingToInt() + 1);
                iceAxis[i] = i;
                Fraction cx = nodeX[i], cz = nodeZ[i];
                Fraction floorZ = hVal;

                for (int dz = -rNodes; dz <= rNodes; dz++)
                {
                    int nz = iz + dz;
                    if ((uint)nz >= (uint)gridH) continue;
                    int nRow = nz * gridW;
                    for (int dx = -rNodes; dx <= rNodes; dx++)
                    {
                        int nx = ix + dx;
                        if ((uint)nx >= (uint)gridW) continue;
                        int ni = nRow + nx;
                        if (isFrozen[ni]) continue;

                        Fraction ddx = nodeX[ni] - cx, ddz = nodeZ[ni] - cz;
                        Fraction dist = (ddx * ddx + ddz * ddz).Sqrt();
                        if (dist >= halfWidthM) continue;

                        Fraction u = dist / halfWidthM;
                        Fraction uProfile = floorZ + depthM * u.Pow(F2_05);
                        Fraction cut = elevM[ni] - uProfile;
                        if (cut > F0)
                        {
                            Fraction w = F1 - u * u;
                            Fraction effCut = cut * w * w * F0_60;
                            if (effCut > valleyCut[ni])
                            {
                                valleyCut[ni] = effCut;
                                iceAxis[ni] = i;
                            }
                        }
                    }
                }
            }
        }

        // Simultaneous headwall retreat. Only a fresh ice-cut free face can
        // daylight a joint. Remove one panel per glacial episode [D], converting
        // horizontal retreat into vertical loss by the local wall gradient.
        var wallCut = new Fraction[n];
        for (int i = 0; i < n; i++)
        {
            if (isFrozen[i]) continue;
            for (int e = nbrOffset[i]; e < nbrOffset[i + 1]; e++)
            {
                int j = nbrIdx[e];
                if (valleyCut[j] <= valleyCut[i] || elevM[i] <= elevM[j]) continue;
                Fraction relief = elevM[i] - elevM[j] + valleyCut[j] - valleyCut[i];
                Fraction unstable = relief - nbrDist[e] * Fraction.Of(0.70); // tan(35 degrees) [D]
                if (unstable <= wallCut[i]) continue;
                Meter gap = JointBlock.IceWallRetreatMeters(Seed, Meter.Meters(nodeX[i]), Meter.Meters(nodeZ[i]));
                Fraction retreat = Fraction.Min(gap.Meters(), valleyCut[j] - valleyCut[i]);
                Fraction cut = Fraction.Min(unstable, retreat * relief / nbrDist[e]);
                if (cut <= wallCut[i]) continue;
                wallCut[i] = cut;
                if (valleyCut[i] == F0) iceAxis[i] = iceAxis[j];
            }
        }
        Fraction valleyDatumF = ValleyDatumAslMeters.Meters();
        for (int i = 0; i < n; i++)
        {
            if (isFrozen[i] || iceAxis[i] < 0) continue;
            Fraction before = elevM[i];
            elevM[i] = Fraction.Max(valleyDatumF, before - valleyCut[i] - wallCut[i]);
            int r = recv[iceAxis[i]];
            if (r < 0) r = i;
            iceHistory[i] = new IceQuarry(AreaM2.SquareMeters(vorAreaM2[i]) * Meter.Meters(before - elevM[i]),
                winMinIx + r % gridW, winMinIz + r / gridW);
        }

        // Breach ALL non-cirque depressions before carving sparse spaced headwater cirque tarns
        var noProtect = new bool[n];
        EnforceFullRangeDrainage(gridW, gridH, winMinIx, winMinIz, spacingFrac, nbrOffset, nbrIdx, nbrDist, elevM, isFrozen, sinuousGuide, filled, visited, popOrder, breachParent, heap, noProtect);

        // Sparse spaced N/NE headwater cirque tarns (Hooke 1991 rotational-sliding rock basin behind riegel sill)
        var protectedTarnMask = new bool[n];
        Fraction cirqueCellM = Fraction.Of(2800.0);
        var bestNodeByCell = new Dictionary<(long Cx, long Cz), (int NodeIdx, Fraction Score)>();
        for (int iz = 2; iz < gridH - 2; iz++)
        {
            int row = iz * gridW;
            for (int ix = 2; ix < gridW - 2; ix++)
            {
                int i = row + ix;
                if (isFrozen[i]) continue;
                Fraction h = elevM[i];
                if (h < Fraction.Of(3480.0) || h > Fraction.Of(3920.0)) continue;
                if (waterArea[i] < Fraction.Of(100_000.0) || waterArea[i] > Fraction.Of(1_500_000.0)) continue;
                Fraction qIce = iceFlux[i];
                if (qIce < Fraction.Of(6.0e4) || qIce > Fraction.Of(2.2e6)) continue;

                Fraction slp = (gradX[i] * gradX[i] + gradZ[i] * gradZ[i]).Sqrt();
                if (slp > Fraction.Of(0.48)) continue;

                int s0 = nbrOffset[i], s1 = nbrOffset[i + 1];
                Fraction nbAvg = F0;
                for (int e = s0; e < s1; e++) nbAvg += elevM[nbrIdx[e]];
                nbAvg = s1 > s0 ? nbAvg / Fraction.Of(s1 - s0) : h;
                if (h > nbAvg + Fraction.Of(1.5)) continue;

                Fraction neScore = slp > Fraction.Of(0.02)
                    ? F0_5 + F0_5 * ((gradZ[i] * F0_80 - gradX[i] * F0_60) / slp)
                    : F0_65;
                if (neScore < Fraction.Of(0.52)) continue;

                Fraction tx = nodeX[i];
                Fraction tz = nodeZ[i];
                long cx = (tx / cirqueCellM).FloorToLong();
                long cz = (tz / cirqueCellM).FloorToLong();
                if (Hash01(cx, cz, Seed + 811) > Fraction.Of(0.42)) continue;

                Fraction sc = neScore * F0_5
                            + (F1 - slp / Fraction.Of(0.48)) * F0_35
                            + ((nbAvg - h) / Fraction.Of(12.0)).Limit01() * Fraction.Of(0.15);
                var key = (cx, cz);
                if (!bestNodeByCell.TryGetValue(key, out var prev) || sc > prev.Score)
                    bestNodeByCell[key] = (i, sc);
            }
        }

        var cirqueKeys = new List<(long Cx, long Cz)>(bestNodeByCell.Keys);
        cirqueKeys.Sort((a, b) => a.Cz != b.Cz ? a.Cz.CompareTo(b.Cz) : a.Cx.CompareTo(b.Cx));

        Fraction quarryDepthBase = CirqueQuarryDepthMeters.Meters();
        for (int k = 0; k < cirqueKeys.Count; k++)
        {
            var key = cirqueKeys[k];
            int ci = bestNodeByCell[key].NodeIdx;
            int cix = ci % gridW, ciz = ci / gridW;
            Fraction wx = nodeX[ci], wz = nodeZ[ci], ch = elevM[ci];
            Fraction gx = gradX[ci], gz = gradZ[ci];
            Fraction gLen = (gx * gx + gz * gz).Sqrt();
            Fraction ax = gLen > F1e_4 ? gx / gLen : Fraction.Of(0.7071);
            Fraction az = gLen > F1e_4 ? gz / gLen : Fraction.Of(0.7071);

            Fraction radAlongM = Fraction.Max(spacingFrac * Fraction.Of(2.4), Fraction.Of(155.0) + Fraction.Of(65.0) * Hash01(key.Cx, key.Cz, Seed + 829));
            Fraction radCrossM = radAlongM * Fraction.Of(0.68);
            Fraction depth = quarryDepthBase * (F0_80 + Fraction.Of(0.40) * Hash01(key.Cx, key.Cz, Seed + 839));
            int rNodes = Math.Clamp((radAlongM * Fraction.Of(1.35) / spacingFrac).CeilingToInt() + 1, 3, 10);

            Fraction sillH = ch;
            for (int dz = -rNodes; dz <= rNodes; dz++)
            {
                int nz = ciz + dz;
                if ((uint)nz >= (uint)gridH) continue;
                int nRow = nz * gridW;
                for (int dx = -rNodes; dx <= rNodes; dx++)
                {
                    int nx = cix + dx;
                    if ((uint)nx >= (uint)gridW) continue;
                    int ni = nRow + nx;
                    Fraction rx = nodeX[ni] - wx, rz = nodeZ[ni] - wz;
                    Fraction pA = (rx * ax + rz * az) / radAlongM;
                    Fraction pC = (-rx * az + rz * ax) / radCrossM;
                    Fraction u2 = pA * pA + pC * pC;
                    if (u2 >= F0_72 && u2 <= Fraction.Of(1.25) && elevM[ni] < sillH)
                        sillH = elevM[ni];
                }
            }
            Fraction lipH = Fraction.Max(Fraction.Of(3445.0), sillH + Fraction.Of(2.5));

            for (int dz = -rNodes; dz <= rNodes; dz++)
            {
                int nz = ciz + dz;
                if ((uint)nz >= (uint)gridH) continue;
                int nRow = nz * gridW;
                for (int dx = -rNodes; dx <= rNodes; dx++)
                {
                    int nx = cix + dx;
                    if ((uint)nx >= (uint)gridW) continue;
                    int ni = nRow + nx;
                    if (isFrozen[ni] || elevM[ni] < Fraction.Of(3440.0)) continue;

                    Fraction ntx = nodeX[ni];
                    Fraction ntz = nodeZ[ni];
                    Fraction rx = nodeX[ni] - wx, rz = nodeZ[ni] - wz;
                    Fraction jx = rx + GradNoise(ntx * Fraction.Of(0.0042) + Fraction.Of(3.1), ntz * Fraction.Of(0.0042) - Fraction.Of(5.7), Seed + 853) * Fraction.Of(42.0);
                    Fraction jz = rz + GradNoise(ntx * Fraction.Of(0.0042) - Fraction.Of(6.4), ntz * Fraction.Of(0.0042) + Fraction.Of(2.9), Seed + 863) * Fraction.Of(42.0);
                    Fraction pAlong = (jx * ax + jz * az) / radAlongM;
                    Fraction pCross = (-jx * az + jz * ax) / radCrossM;
                    Fraction u2 = pAlong * pAlong + pCross * pCross;
                    if (u2 >= Fraction.Of(1.15)) continue;

                    if (u2 < Fraction.Of(0.78))
                    {
                        Fraction w = F1 - u2 / Fraction.Of(0.78);
                        Fraction targetFloor = lipH - depth * w * w.Sqrt();
                        Fraction valleyConform = F1 - SmoothStep(F10, Fraction.Of(48.0), Fraction.Max(F0, elevM[ni] - ch));
                        Fraction blended = Lerp(elevM[ni], Fraction.Min(elevM[ni], targetFloor), valleyConform);
                        elevM[ni] = Fraction.Max(Fraction.Of(3430.0), blended);
                    }
                    else
                    {
                        Fraction rimW = F1 - (u2 - Fraction.Of(0.96)).Abs() / Fraction.Of(0.19);
                        if (rimW > F0 && elevM[ni] < lipH)
                            elevM[ni] = Lerp(elevM[ni], lipH + Fraction.Of(1.5), rimW * Fraction.Of(0.85));
                    }
                }
            }
        }

        RunVoronoiPriorityFlood(gridW, gridH, winMinIx, winMinIz, spacingFrac, nbrOffset, nbrIdx, nbrDist, elevM, sinuousGuide, filled, visited, popOrder, breachParent, heap, null, out _);
        var seen = new bool[n];
        var q = new Queue<int>(64);
        for (int i = 0; i < n; i++)
        {
            if (seen[i] || isFrozen[i] || elevM[i] <= Fraction.Of(3435.0) || (filled[i] - elevM[i]) <= Fraction.Of(0.70) || waterArea[i] > Fraction.Of(1_500_000.0))
                continue;

            var comp = new List<int>(32);
            seen[i] = true;
            q.Enqueue(i);
            Fraction maxD = F0;
            while (q.Count > 0)
            {
                int cur = q.Dequeue();
                comp.Add(cur);
                Fraction d = filled[cur] - elevM[cur];
                if (d > maxD) maxD = d;
                int s0 = nbrOffset[cur], s1 = nbrOffset[cur + 1];
                for (int e = s0; e < s1; e++)
                {
                    int nb = nbrIdx[e];
                    if (!seen[nb] && !isFrozen[nb] && elevM[nb] > Fraction.Of(3435.0) && (filled[nb] - elevM[nb]) > Fraction.Of(0.70) && waterArea[nb] <= Fraction.Of(1_500_000.0))
                    {
                        seen[nb] = true;
                        q.Enqueue(nb);
                    }
                }
            }
            if (comp.Count >= 6 && maxD >= Fraction.Of(2.8))
            {
                for (int cIdx = 0; cIdx < comp.Count; cIdx++)
                    protectedTarnMask[comp[cIdx]] = true;
            }
        }

        return protectedTarnMask;
    }

    private static void EnforceVoronoiValleyDrainage(
        int gridW, int gridH, long winMinIx, long winMinIz, Fraction spacingFrac,
        int[] nbrOffset, int[] nbrIdx, Fraction[] nbrDist,
        Fraction[] elevM, bool[] isFrozen, Fraction[] sinuousGuide, Fraction[] filled, bool[] visited,
        int[] popOrder, int[] breachParent, FastMinHeap heap)
    {
        int n = gridW * gridH;
        RunVoronoiPriorityFlood(gridW, gridH, winMinIx, winMinIz, spacingFrac, nbrOffset, nbrIdx, nbrDist, elevM, sinuousGuide, filled, visited, popOrder, breachParent, heap, null, out int popCount);
        var touched = new bool[n];
        for (int p = 0; p < popCount; p++)
        {
            int i = popOrder[p];
            if (isFrozen[i]) continue;
            int bp = breachParent[i];
            if (bp < 0) continue;
            if (elevM[i] < Fraction.Of(3520.0) && (filled[i] - elevM[i]) > Fraction.Of(0.03))
            {
                int cur = bp;
                Fraction targetH = elevM[i] - Fraction.Of(0.01);
                int safety = 0;
                while (cur >= 0 && !isFrozen[cur] && elevM[cur] > targetH && elevM[cur] < Fraction.Of(3560.0) && safety++ < 4096)
                {
                    elevM[cur] = targetH;
                    touched[cur] = true;
                    targetH -= Fraction.Of(0.012);
                    cur = breachParent[cur];
                }
            }
        }

        var buf = new Fraction[n];
        for (int pass = 0; pass < 2; pass++)
        {
            Array.Copy(elevM, buf, n);
            for (int i = 0; i < n; i++)
            {
                if (isFrozen[i] || touched[i] || buf[i] >= Fraction.Of(3340.0)) continue;
                int s0 = nbrOffset[i], s1 = nbrOffset[i + 1];
                bool adjTouched = false;
                Fraction sum = F0;
                for (int e = s0; e < s1; e++)
                {
                    int nb = nbrIdx[e];
                    if (touched[nb]) adjTouched = true;
                    sum += buf[nb];
                }
                if (adjTouched && s1 > s0)
                {
                    Fraction avg = sum / Fraction.Of(s1 - s0);
                    if (avg < buf[i]) elevM[i] = buf[i] + Fraction.Of(0.40) * (avg - buf[i]);
                }
            }
        }
    }

    private static void EnforceFullRangeDrainage(
        int gridW, int gridH, long winMinIx, long winMinIz, Fraction spacingFrac,
        int[] nbrOffset, int[] nbrIdx, Fraction[] nbrDist,
        Fraction[] elevM, bool[] isFrozen, Fraction[] sinuousGuide, Fraction[] filled, bool[] visited,
        int[] popOrder, int[] breachParent, FastMinHeap heap, bool[] protectedTarnMask)
    {
        int n = gridW * gridH;
        RunVoronoiPriorityFlood(gridW, gridH, winMinIx, winMinIz, spacingFrac, nbrOffset, nbrIdx, nbrDist, elevM, sinuousGuide, filled, visited, popOrder, breachParent, heap, null, out int popCount);
        var touched = new bool[n];
        for (int p = 0; p < popCount; p++)
        {
            int i = popOrder[p];
            if (isFrozen[i] || protectedTarnMask[i]) continue;
            int bp = breachParent[i];
            if (bp < 0) continue;
            if ((filled[i] - elevM[i]) > Fraction.Of(0.03))
            {
                int cur = bp;
                Fraction targetH = elevM[i] - Fraction.Of(0.01);
                int safety = 0;
                while (cur >= 0 && !isFrozen[cur] && elevM[cur] > targetH && safety++ < 4096)
                {
                    if (protectedTarnMask[cur]) break;
                    elevM[cur] = targetH;
                    touched[cur] = true;
                    targetH -= Fraction.Of(0.012);
                    cur = breachParent[cur];
                }
            }
        }

        var buf = new Fraction[n];
        for (int pass = 0; pass < 2; pass++)
        {
            Array.Copy(elevM, buf, n);
            for (int i = 0; i < n; i++)
            {
                if (isFrozen[i] || touched[i] || protectedTarnMask[i]) continue;
                int s0 = nbrOffset[i], s1 = nbrOffset[i + 1];
                bool adjTouched = false;
                Fraction sum = F0;
                for (int e = s0; e < s1; e++)
                {
                    int nb = nbrIdx[e];
                    if (touched[nb]) adjTouched = true;
                    sum += buf[nb];
                }
                if (adjTouched && s1 > s0)
                {
                    Fraction avg = sum / Fraction.Of(s1 - s0);
                    if (avg < buf[i]) elevM[i] = buf[i] + F0_35 * (avg - buf[i]);
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long PackGlobalTie(long worldIx, long worldIz)
        => unchecked((worldIz << 32) | (uint)worldIx);

    private static void RunVoronoiPriorityFlood(
        int gridW, int gridH, long winMinIx, long winMinIz, Fraction spacingFrac,
        int[] nbrOffset, int[] nbrIdx, Fraction[] nbrDist,
        Fraction[] elevM, Fraction[] sinuousGuide, Fraction[] filled, bool[] visited,
        int[] popOrder, int[] breachParent, FastMinHeap heap, bool[]? outletMask, out int popCount)
    {
        int n = gridW * gridH;
        Array.Clear(visited, 0, n);
        Array.Fill(breachParent, -1);
        heap.Clear();

        if (outletMask != null)
        {
            for (int i = 0; i < n; i++)
                if (outletMask[i])
                    PushNode(i, winMinIx + (i % gridW), winMinIz + (i / gridW), elevM, filled, visited, heap);
        }
        else
        {
            for (int x = 0; x < gridW; x++)
            {
                PushNode(x, winMinIx + x, winMinIz, elevM, filled, visited, heap);
                PushNode((gridH - 1) * gridW + x, winMinIx + x, winMinIz + (gridH - 1), elevM, filled, visited, heap);
            }
            for (int z = 1; z < gridH - 1; z++)
            {
                PushNode(z * gridW, winMinIx, winMinIz + z, elevM, filled, visited, heap);
                PushNode(z * gridW + (gridW - 1), winMinIx + (gridW - 1), winMinIz + z, elevM, filled, visited, heap);
            }
        }

        if (heap.Count == 0)
        {
            int bestI = 0;
            for (int i = 1; i < n; i++) if (elevM[i] < elevM[bestI]) bestI = i;
            PushNode(bestI, winMinIx + (bestI % gridW), winMinIz + (bestI / gridW), elevM, filled, visited, heap);
        }

        popCount = 0;
        Fraction baseEps = Fraction.Of(1.6e-4) * (spacingFrac / Fraction.Of(32.0));
        Fraction invSpacing = F1 / spacingFrac;
        while (heap.Count > 0)
        {
            int cur = heap.Pop(out Fraction curE);
            popOrder[popCount++] = cur;
            int s0 = nbrOffset[cur], s1 = nbrOffset[cur + 1];
            for (int e = s0; e < s1; e++)
            {
                int nb = nbrIdx[e];
                if (visited[nb]) continue;
                visited[nb] = true;
                breachParent[nb] = cur;
                Fraction rawN = elevM[nb];
                Fraction stepW = nbrDist[e] * invSpacing;
                Fraction depthBelow = Fraction.Max(F0, curE - rawN);
                Fraction thalwegBias = F1 / (F1 + F0_35 * depthBelow);
                Fraction sinBias = F0_72 + Fraction.Of(0.56) * (F0_5 + F0_5 * sinuousGuide[nb]);
                Fraction minFill = curE + baseEps * stepW * thalwegBias * sinBias;
                Fraction fillN = rawN < minFill ? minFill : rawN;
                filled[nb] = fillN;
                heap.Push(nb, fillN, PackGlobalTie(winMinIx + (nb % gridW), winMinIz + (nb / gridW)));
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void PushNode(int i, long worldIx, long worldIz, Fraction[] raw, Fraction[] filled, bool[] visited, FastMinHeap heap)
    {
        if (visited[i]) return;
        visited[i] = true;
        filled[i] = raw[i];
        heap.Push(i, raw[i], PackGlobalTie(worldIx, worldIz));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ShouldFlipToBD(
        Fraction ax, Fraction az, Fraction bx, Fraction bz,
        Fraction cx, Fraction cz, Fraction dx, Fraction dz)
    {
        Fraction bax = ax - bx, baz = az - bz, bcx = cx - bx, bcz = cz - bz;
        Fraction dcx = cx - dx, dcz = cz - dz, dax = ax - dx, daz = az - dz;
        Fraction dotB = bax * bcx + baz * bcz;
        Fraction crsB = (bax * bcz - baz * bcx).Abs();
        Fraction dotD = dcx * dax + dcz * daz;
        Fraction crsD = (dcx * daz - dcz * dax).Abs();
        return (dotB * crsD + dotD * crsB) < F0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction TriArea(
        Fraction ax, Fraction az, Fraction bx, Fraction bz, Fraction cx, Fraction cz)
        => F0_5 * ((bx - ax) * (cz - az) - (cx - ax) * (bz - az)).Abs();

    private static int CompareFractions(Fraction a, Fraction b)
        => a < b ? -1 : (a > b ? 1 : 0);

    // --- Pure deterministic O(1) hash, noise, and multifractal math (strictly Fraction-typed) ---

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
    private static ulong Hash2D(long ix, long iz, int seed)
    {
        unchecked
        {
            ulong h = (ulong)ix * 0x9E3779B97F4A7C15UL
                    ^ (ulong)iz * 0xBF58476D1CE4E5B9UL
                    ^ (ulong)(uint)seed * 0x94D049BB133111EBUL;
            h ^= h >> 30;
            h *= 0xBF58476D1CE4E5B9UL;
            h ^= h >> 27;
            h *= 0x94D049BB133111EBUL;
            h ^= h >> 31;
            return h;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction Hash01(long ix, long iz, int seed)
    {
        int bits = (int)((Hash2D(ix, iz, seed) >> 33) & 0x7FFFFFFFUL);
        return Fraction.Of(bits) * InvTwoPow31;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction Lerp(Fraction a, Fraction b, Fraction t) => a + (b - a) * t;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction SmoothStep(Fraction e0, Fraction e1, Fraction x)
    {
        Fraction u = ((x - e0) / (e1 - e0)).Limit01();
        return u * u * (F3 - F2 * u);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction GradNoiseD(Fraction x, Fraction z, int seed, out Fraction dx, out Fraction dz)
    {
        long ix = x.FloorToLong();
        long iz = z.FloorToLong();
        Fraction fx = x - Fraction.Of((double)ix);
        Fraction fz = z - Fraction.Of((double)iz);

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

        dx = gLerpX + dux * (k1 + k3 * uz);
        dz = gLerpZ + duz * (k2 + k3 * ux);
        return val * Sqrt2;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction GradNoise(Fraction x, Fraction z, int seed)
        => GradNoiseD(x, z, seed, out _, out _);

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

    // --- Sparse Global Storage Pages & Strict FIFO Request Entry ---

    private readonly struct SolveRequest
    {
        public readonly long ReqL2MinX;
        public readonly long ReqL2MaxX;
        public readonly long ReqL2MinZ;
        public readonly long ReqL2MaxZ;
        public readonly long ReqL3MinIx;
        public readonly long ReqL3MaxIx;
        public readonly long ReqL3MinIz;
        public readonly long ReqL3MaxIz;
        public readonly TaskCompletionSource<bool>? Done;

        public SolveRequest(
            long reqL2MinX, long reqL2MaxX, long reqL2MinZ, long reqL2MaxZ,
            long reqL3MinIx, long reqL3MaxIx, long reqL3MinIz, long reqL3MaxIz,
            TaskCompletionSource<bool>? done)
        {
            ReqL2MinX = reqL2MinX;
            ReqL2MaxX = reqL2MaxX;
            ReqL2MinZ = reqL2MinZ;
            ReqL2MaxZ = reqL2MaxZ;
            ReqL3MinIx = reqL3MinIx;
            ReqL3MaxIx = reqL3MaxIx;
            ReqL3MinIz = reqL3MinIz;
            ReqL3MaxIz = reqL3MaxIz;
            Done = done;
        }
    }

    private sealed class L3Page
    {
        public readonly bool[] IsFrozen = new bool[L3PageArea];
        public readonly Fraction[] ElevM = new Fraction[L3PageArea];
        public readonly Fraction[] DrainAreaM2 = new Fraction[L3PageArea];
        public readonly Fraction[] DischargeM3s = new Fraction[L3PageArea];
        public readonly Fraction[] TarnDepthM = new Fraction[L3PageArea];
        public readonly Fraction[] TarnSurfaceAslM = new Fraction[L3PageArea];
        public readonly Fraction[] GradX = new Fraction[L3PageArea];
        public readonly Fraction[] GradZ = new Fraction[L3PageArea];
        public int FrozenCount;
        public bool IsFull => FrozenCount == L3PageArea;
    }

    private sealed class L2Page
    {
        public readonly long Px;
        public readonly long Pz;
        public readonly bool[] HasSample = new bool[L2PageArea];
        public readonly Fraction[] ElevM = new Fraction[L2PageArea];
        public readonly Fraction[] DrainAreaM2 = new Fraction[L2PageArea];
        public readonly Fraction[] DischargeM3s = new Fraction[L2PageArea];
        public readonly Fraction[] TarnDepthM = new Fraction[L2PageArea];
        public readonly Fraction[] TarnSurfaceAslM = new Fraction[L2PageArea];
        public int SampleCount;

        public bool IsFull => Volatile.Read(ref SampleCount) == L2PageArea;

        public L2Page(long px, long pz)
        {
            Px = px;
            Pz = pz;
        }
    }

    private sealed class FastMinHeap
    {
        private readonly int[] _idx;
        private readonly Fraction[] _key;
        private readonly long[] _tie;
        public int Count { get; private set; }

        public FastMinHeap(int cap)
        {
            _idx = new int[cap + 1];
            _key = new Fraction[cap + 1];
            _tie = new long[cap + 1];
        }

        public void Clear() => Count = 0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool Less(Fraction kA, long tA, Fraction kB, long tB)
            => kA < kB || (kA == kB && tA < tB);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Push(int idx, Fraction key, long tie)
        {
            int i = ++Count;
            while (i > 1)
            {
                int p = i >> 1;
                if (!Less(key, tie, _key[p], _tie[p])) break;
                _idx[i] = _idx[p];
                _key[i] = _key[p];
                _tie[i] = _tie[p];
                i = p;
            }
            _idx[i] = idx;
            _key[i] = key;
            _tie[i] = tie;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Pop(out Fraction key)
        {
            int topIdx = _idx[1];
            key = _key[1];
            int lastIdx = _idx[Count];
            Fraction lastKey = _key[Count];
            long lastTie = _tie[Count--];
            int i = 1;
            int half = Count >> 1;
            while (i <= half)
            {
                int c = i << 1;
                if (c < Count && Less(_key[c + 1], _tie[c + 1], _key[c], _tie[c])) c++;
                if (!Less(_key[c], _tie[c], lastKey, lastTie)) break;
                _idx[i] = _idx[c];
                _key[i] = _key[c];
                _tie[i] = _tie[c];
                i = c;
            }
            if (Count > 0)
            {
                _idx[i] = lastIdx;
                _key[i] = lastKey;
                _tie[i] = lastTie;
            }
            return topIdx;
        }
    }
}
