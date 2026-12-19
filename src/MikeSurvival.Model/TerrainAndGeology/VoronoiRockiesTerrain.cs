using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

internal readonly struct IceQuarry
{
    internal readonly bool Present;
    internal readonly VolumeM3 CutVolumeM3;
    internal readonly long ReceiverX, ReceiverZ;

    internal IceQuarry(VolumeM3 cutVolumeM3, long receiverX, long receiverZ)
        => (Present, CutVolumeM3, ReceiverX, ReceiverZ) = (true, cutVolumeM3, receiverX, receiverZ);
}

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
    public Meter[] ElevationAslMeters { get; }
    public DischargeM3PerSec[] DischargeM3PerSec { get; }
    public Meter[] TarnDepthMeters { get; }

    public VoronoiResamplePatchSnapshot(
        Meter gridOriginXMeters,
        Meter gridOriginZMeters,
        Meter gridSpacingMeters,
        int gridWidth,
        int gridHeight,
        Meter[] elevationAslMeters,
        DischargeM3PerSec[] dischargeM3PerSec,
        Meter[] tarnDepthMeters)
    {
        GridOriginXMeters = gridOriginXMeters;
        GridOriginZMeters = gridOriginZMeters;
        GridSpacingMeters = gridSpacingMeters;
        GridWidth = gridWidth;
        GridHeight = gridHeight;
        ElevationAslMeters = elevationAslMeters;
        DischargeM3PerSec = dischargeM3PerSec;
        TarnDepthMeters = tarnDepthMeters;
    }
}

/// <summary>
/// Infinite-world deterministic 1:1 Colorado Rockies tectonic, fluvial, and glacial terrain engine
/// built on a globally shift-invariant jittered Delaunay/Voronoi landscape evolution mesh
/// (Braun &amp; Willett 2013 implicit Voronoi stream-power incision + Roering nonlinear hillslope creep +
/// elevation-coupled parabolic glacial U-valleys above 2,750 m ASL with unglaciated V-shaped lower canyons +
/// Hooke 1991 rotational-sliding N/NE headwater cirque tarns behind preserved crystalline riegel sills).
///
/// World-aligned solve domains use a fixed 4-rank dependency order for their 27-node collars. Once solved,
/// their L3 nodes and resampled L2 surface remain immutable, including across exploration frontiers.
/// </summary>
public sealed partial class VoronoiRockiesTerrain : IDisposable
{
    // Public physical scale constants (1:1 Colorado Rockies, zero vertical compression, rooted in WorldGrid).
    public static readonly Meter DefaultValleyDatumAslMeters = Meter.Create(2400.0);
    public static readonly Meter NodeSpacingMeters = WorldGrid.L3Meters;             // 54 m
    public static readonly Meter ResampleGridSpacingMeters = WorldGrid.L2Meters;     // 18 m (exact 3 x 3 sub-lattice of L3)

    private const int SolveApronNodes = WorldGrid.L3PerL6Axis;                       // 27 L3 nodes = 1,458 m (L6) open solve apron
    private const int FrozenCollarNodes = WorldGrid.L3PerL6Axis;                     // 27 L3 nodes = 1,458 m (L6) frozen collar
    private const int L2PerL3Axis = 3;                                               // 54 m / 18 m = 3
    private const int L3PageSide = WorldGrid.L3PerL6Axis;                            // 27 x 27 L3 nodes = 1,458 m (L6) storage page
    private const int L3PageArea = L3PageSide * L3PageSide;                          // 729 nodes per L3 storage page
    private const int L2PageSide = WorldGrid.L3PerL5Axis * L2PerL3Axis;              // 27 x 27 L2 samples = 486 m (L5) storage page
    private const int L2PageArea = L2PageSide * L2PageSide;                          // 729 samples per L2 storage page
    private const int OuterSolveSpanNodes = WorldGrid.L3PerL7Axis;                   // 81 L3 nodes (L7) per outer domain axis
    private const int FluvialSteps = 20;
    private const int ImplicitDiffusionIters = 5;

    private static readonly Meter HalfL8Meters = WorldGrid.HalfSideMeters(WorldGridLevel.L8); // 6,561 m
    private static readonly Meter HalfL9Meters = WorldGrid.HalfSideMeters(WorldGridLevel.L9); // 19,683 m

    // Precomputed canonical spawn-domain L3 node span (covers the full L8 interpolation stencil).
    private static readonly long CoreMinL3Ix;
    private static readonly long CoreMaxL3Ix;

    static VoronoiRockiesTerrain()
    {
        ComputeRequiredGridBounds(
            -HalfL8Meters, HalfL8Meters, -HalfL8Meters, HalfL8Meters,
            out _, out _, out _, out _,
            out CoreMinL3Ix, out CoreMaxL3Ix, out _, out _);
    }

    // Landscape evolution physical parameters (Colorado Front Range / Rockies hybrid).
    private static readonly WorldYears TotalFluvialYears = WorldYears.Years(1_680_000.0);
    private static readonly ErodibilityPerYear BaseStreamPowerKPerYear = ErodibilityPerYear.PerYear(4.50e-6);
    private static readonly AreaM2 ChannelInitAreaM2 = AreaM2.SquareMeters(58_000.0);
    private static readonly DiffusivityM2PerYear MontaneSoilKappaM2PerYear = DiffusivityM2PerYear.M2PerYear(0.88);
    private static readonly DiffusivityM2PerYear SoilKappaM2PerYear = DiffusivityM2PerYear.M2PerYear(0.24);
    private static readonly DiffusivityM2PerYear RockKappaM2PerYear = DiffusivityM2PerYear.M2PerYear(0.014);
    private static readonly Fraction SoilCriticalSlope = Fraction.Of(0.46);
    private static readonly Fraction SoilCriticalSlopeSq = SoilCriticalSlope * SoilCriticalSlope;
    private static readonly Meter ElaNorthAslMeters = Meter.Create(3280.0);
    private static readonly Meter ElaSouthAslMeters = Meter.Create(3500.0);
    private static readonly Meter GlacialTerminusMinAslMeters = Meter.Create(2750.0); // ~9,022 ft: U-valleys above, V-canyons below
    private static readonly Fraction GlacialValleyWidthScale = Fraction.Of(1.38);
    private static readonly Fraction GlacialValleyDepthScale = Fraction.Of(1.24);
    private static readonly Meter CirqueQuarryDepthMeters = Meter.Create(16.0);

    // Micro-facet & tarn domain constants.
    private static readonly Meter MontaneSpurAmplitudeMeters = Meter.Create(3.4);
    private static readonly Meter MontaneKnollAmplitudeMeters = Meter.Create(0.35);
    private static readonly Meter AlpineMicroAreteAmplitudeMeters = Meter.Create(10.0);
    private static readonly Meter FineCragAmplitudeMeters = Meter.Create(2.4);
    private static readonly Meter TarnSupportThresholdMeters = Meter.Create(0.25);
    private static readonly Meter TarnSupportWeightMinMeters = Meter.Create(0.10);
    private static readonly DischargeM3PerSec StreamScourLowDischargeM3PerSec = DischargeM3PerSec.M3PerSec(0.04);
    private static readonly DischargeM3PerSec StreamScourHighDischargeM3PerSec = DischargeM3PerSec.M3PerSec(0.20);
    private static readonly Meter MontaneReliefLowAslMeters = Meter.Create(2520.0);
    private static readonly Meter MontaneReliefHighAslMeters = Meter.Create(2980.0);
    private static readonly Meter AlpineCragLowAslMeters = Meter.Create(2920.0);
    private static readonly Meter AlpineCragMidAslMeters = Meter.Create(3260.0);
    private static readonly Meter AlpineCragHighLowAslMeters = Meter.Create(3380.0);
    private static readonly Meter AlpineCragPeakAslMeters = Meter.Create(3920.0);
    private static readonly Meter FineCragLowAslMeters = Meter.Create(3060.0);
    private static readonly Meter FineCragHighAslMeters = Meter.Create(3520.0);

    // Core dimensionless numerical constants (strict MikeSurvival.Units composition).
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
    private static readonly Fraction F0_72 = Fraction.Of(0.72);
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
    private static readonly Fraction InvResampleSpacing = F1 / ResampleGridSpacingMeters.Meters();
    private static readonly Fraction F1e_8 = Fraction.Of(1e-8);
    private static readonly Fraction F1e_4 = Fraction.Of(1e-4);
    private static readonly Fraction F1e_3 = Fraction.Of(1e-3);
    private static readonly Fraction F0_012 = Fraction.Of(0.012);
    private static readonly Fraction F0_28 = Fraction.Of(0.28);
    private static readonly Fraction F1_65 = Fraction.Of(1.65);

    // 16 isotropic unit gradient directions for C2 Perlin noise (eliminates axis-aligned grid artifacts).
    private static readonly Fraction[] GradDirX = BuildGradDirs(isSin: false);
    private static readonly Fraction[] GradDirZ = BuildGradDirs(isSin: true);

    // Sparse global storage (pure storage, zero solve boundaries).
    // _l3Pages is owned exclusively by the single sequential FIFO solve consumer.
    private readonly ConcurrentDictionary<(long, long), IceQuarry> _iceHistory = new();
    internal bool TryIceHistory(long x, long z, out IceQuarry quarry) => _iceHistory.TryGetValue((x, z), out quarry);

    private readonly Dictionary<(long Px, long Pz), L3Page> _l3Pages = new();
    // _l2Pages supports lock-free O(1) concurrent readers while the FIFO worker publishes new samples.
    private readonly ConcurrentDictionary<(long Px, long Pz), L2Page> _l2Pages = new();
    private static long s_nextInstanceId;
    [ThreadStatic]
    private static (long InstanceId, L2Page? Page) t_lastL2Page;
    private readonly long _instanceId = Interlocked.Increment(ref s_nextInstanceId);
    private int _frozenL3NodeCount;

    public int Seed { get; }
    public Meter ValleyDatumAslMeters { get; }

    /// <summary>Total number of committed, permanently frozen L3 (54 m) Voronoi nodes.</summary>
    public int CachedFrozenL3NodeCount => Volatile.Read(ref _frozenL3NodeCount);

    public VoronoiRockiesTerrain(int seed = 42, Meter? valleyDatumAslMeters = null)
    {
        Seed = seed;
        ValleyDatumAslMeters = valleyDatumAslMeters ?? DefaultValleyDatumAslMeters;
    }

    /// <summary>
    /// Samples full elevation, drainage area, mean annual discharge, and cirque tarn state at world (x, z).
    /// Reads lock-free from continuous L2 (18 m) sparse pages via C1 bicubic Catmull-Rom interpolation.
    /// On cache misses, solves the covering canonical 4-rank Voronoi domain(s) against any frozen 27-node collar.
    /// </summary>
    public VoronoiRockiesSample SampleAt(Meter xMeters, Meter zMeters)
    {
        WorldToL2Cell(xMeters, zMeters, out long worldL2X, out long worldL2Z, out Fraction tx, out Fraction tz);

        if (!TrySampleRawL2(
                worldL2X, worldL2Z, tx, tz, needFull: true,
                out Meter elevAsl, out AreaM2 areaM2, out DischargeM3PerSec qM3s,
                out Meter tarnSupportMeters, out Meter tarnSurfAslMeters))
        {
            EnsurePointCoverage(xMeters, zMeters);
            if (!TrySampleRawL2(
                    worldL2X, worldL2Z, tx, tz, needFull: true,
                    out elevAsl, out areaM2, out qM3s, out tarnSupportMeters, out tarnSurfAslMeters))
            {
                throw new InvalidOperationException(
                    $"Stage A L2 sample at ({xMeters}, {zMeters}) remained unfrozen after EnsurePointCoverage.");
            }
        }

        Meter finalElevAsl = ApplyMicroFacetsFast(xMeters, zMeters, elevAsl, qM3s, tarnSupportMeters);
        Meter localElev = finalElevAsl - ValleyDatumAslMeters;
        Meter tarnDepth = SampleTarnDepthMeters(finalElevAsl, tarnSupportMeters, tarnSurfAslMeters);
        Meter tarnSurf = tarnDepth > Meter.Zero ? tarnSurfAslMeters : finalElevAsl;

        return new VoronoiRockiesSample(
            finalElevAsl,
            localElev,
            areaM2,
            qM3s,
            tarnDepth,
            tarnSurf);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Meter SampleElevationAslMeters(Meter xMeters, Meter zMeters)
    {
        WorldToL2Cell(xMeters, zMeters, out long worldL2X, out long worldL2Z, out Fraction tx, out Fraction tz);

        // Ultra-fast single-page lock-free C1 bicubic Catmull-Rom path (hits ~85%+ of queries).
        long px0 = WorldGrid.FloorDiv(worldL2X - 1L, L2PageSide);
        long px1 = WorldGrid.FloorDiv(worldL2X + 2L, L2PageSide);
        long pz0 = WorldGrid.FloorDiv(worldL2Z - 1L, L2PageSide);
        long pz1 = WorldGrid.FloorDiv(worldL2Z + 2L, L2PageSide);
        if (px0 == px1 && pz0 == pz1)
        {
            L2Page? page = GetL2PageFast(px0, pz0);
            if (page != null && page.IsFull)
            {
                int localL2X = (int)(worldL2X - px0 * L2PageSide);
                int localL2Z = (int)(worldL2Z - pz0 * L2PageSide);
                Meter elevAsl = SampleBicubicCatmullRomPage(page.ElevationAslMeters, localL2X, localL2Z, tx, tz);
                int r0 = localL2Z * L2PageSide + localL2X;
                int r1 = r0 + L2PageSide;
                Fraction sx = tx * tx * (F3 - F2 * tx);
                Fraction sz = tz * tz * (F3 - F2 * tz);
                Fraction q0 = ModelMath.Lerp(page.DischargeM3PerSec[r0].CubicMetersPerSec(), page.DischargeM3PerSec[r0 + 1].CubicMetersPerSec(), sx);
                Fraction q1 = ModelMath.Lerp(page.DischargeM3PerSec[r1].CubicMetersPerSec(), page.DischargeM3PerSec[r1 + 1].CubicMetersPerSec(), sx);
                DischargeM3PerSec qM3s = DischargeM3PerSec.M3PerSec(Fraction.Max(F0, ModelMath.Lerp(q0, q1, sz)));
                Fraction td0 = ModelMath.Lerp(page.TarnDepthMeters[r0].Meters(), page.TarnDepthMeters[r0 + 1].Meters(), sx);
                Fraction td1 = ModelMath.Lerp(page.TarnDepthMeters[r1].Meters(), page.TarnDepthMeters[r1 + 1].Meters(), sx);
                Meter tarnSupport = Meter.Meters(Fraction.Max(F0, ModelMath.Lerp(td0, td1, sz)));
                return ApplyMicroFacetsFast(xMeters, zMeters, elevAsl, qM3s, tarnSupport);
            }
        }

        if (!TrySampleRawL2(
                worldL2X, worldL2Z, tx, tz, needFull: false,
                out Meter slowElev, out _, out DischargeM3PerSec slowQ, out Meter slowTd, out _))
        {
            EnsurePointCoverage(xMeters, zMeters);
            if (!TrySampleRawL2(
                    worldL2X, worldL2Z, tx, tz, needFull: false,
                    out slowElev, out _, out slowQ, out slowTd, out _))
            {
                throw new InvalidOperationException(
                    $"Stage A L2 elevation sample at ({xMeters}, {zMeters}) remained unfrozen after EnsurePointCoverage.");
            }
        }

        return ApplyMicroFacetsFast(xMeters, zMeters, slowElev, slowQ, slowTd);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Meter SampleLocalElevationMeters(Meter xMeters, Meter zMeters)
        => SampleElevationAslMeters(xMeters, zMeters) - ValleyDatumAslMeters;

    /// <summary>
    /// Lock-free, strictly non-solving horizon elevation query (local meters relative to datum):
    /// reads frozen Stage A L2 (18 m) Catmull-Rom pages wherever covered, and evaluates pure O(1)
    /// tectonic ridge/basin relief beyond solved domains without queuing Voronoi solves.
    /// </summary>
    public Meter SampleHorizonElevationLocalMeters(Meter xMeters, Meter zMeters)
    {
        WorldToL2Cell(xMeters, zMeters, out long worldL2X, out long worldL2Z, out Fraction tx, out Fraction tz);

        if (TrySampleRawL2(
                worldL2X, worldL2Z, tx, tz, needFull: false,
                out Meter slowElev, out _, out DischargeM3PerSec slowQ, out Meter slowTd, out _))
        {
            Meter elevAsl = ApplyMicroFacetsFast(xMeters, zMeters, slowElev, slowQ, slowTd);
            return elevAsl - ValleyDatumAslMeters;
        }

        (Fraction upliftMPerYear, Fraction erodMult, Meter initElevAsl) =
            SampleMountainBeltTectonics(xMeters, zMeters, Seed, ValleyDatumAslMeters);
        // Net tectonic uplift retention over TotalFluvialYears accounting for equilibrium stream/creep denudation.
        Fraction effectiveHorizonYears = TotalFluvialYears.Years() * Fraction.Of(0.58);
        Fraction resistScale = (F1 / Fraction.Max(F0_45, erodMult)).Pow(Fraction.Of(0.32));
        Meter elevAslEst = initElevAsl + Meter.Meters(upliftMPerYear * effectiveHorizonYears * resistScale);
        return elevAslEst - ValleyDatumAslMeters;
    }

    /// <summary>Checks frozen lake coverage without starting a terrain solve.</summary>
    public bool IsKnownHorizonTarn(Meter xMeters, Meter zMeters)
    {
        WorldToL2Cell(xMeters, zMeters, out long worldL2X, out long worldL2Z, out Fraction tx, out Fraction tz);
        if (!TrySampleRawL2(
                worldL2X, worldL2Z, tx, tz, needFull: true,
                out Meter elev, out _, out DischargeM3PerSec q,
                out Meter tarnSupport, out Meter tarnStage)
            || tarnSupport <= TarnSupportThresholdMeters)
        {
            return false;
        }

        return SampleTarnDepthMeters(
            ApplyMicroFacetsFast(xMeters, zMeters, elev, q, tarnSupport),
            tarnSupport, tarnStage) > Meter.Zero;
    }

    /// <summary>Returns frozen drainage area via a lightweight 2×2 L2 lookup, or zero where terrain has not been solved.</summary>
    public AreaM2 SampleKnownHorizonDrainageAreaM2(Meter xMeters, Meter zMeters)
        => TrySampleFrozenL2DrainageArea(xMeters, zMeters, out AreaM2 areaM2) ? areaM2 : AreaM2.Zero;

    private static Meter SampleTarnDepthMeters(Meter bedAslMeters, Meter tarnSupportMeters, Meter stageAslMeters)
    {
        if (tarnSupportMeters <= TarnSupportThresholdMeters) return Meter.Zero;
        Meter depth = stageAslMeters - bedAslMeters;
        return depth > TarnSupportThresholdMeters ? depth : Meter.Zero;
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

        long minWorldL2X = (loX.Meters() * InvResampleSpacing).FloorToLong() - 2L;
        long maxWorldL2X = (hiX.Meters() * InvResampleSpacing).FloorToLong() + 3L;
        long minWorldL2Z = (loZ.Meters() * InvResampleSpacing).FloorToLong() - 2L;
        long maxWorldL2Z = (hiZ.Meters() * InvResampleSpacing).FloorToLong() + 3L;

        int width = checked((int)(maxWorldL2X - minWorldL2X + 1L));
        int height = checked((int)(maxWorldL2Z - minWorldL2Z + 1L));
        int count = checked(width * height);

        var elevationAslMeters = new Meter[count];
        var dischargeM3PerSec = new DischargeM3PerSec[count];
        var tarnDepthMeters = new Meter[count];

        Parallel.For(0, height, rz =>
        {
            long worldL2Z = minWorldL2Z + rz;
            long pageZ = WorldGrid.FloorDiv(worldL2Z, L2PageSide);
            int localL2Z = (int)(worldL2Z - pageZ * L2PageSide);
            int rowOff = rz * width;

            long cachedPageX = long.MinValue;
            L2Page? page = null;

            for (int rx = 0; rx < width; rx++)
            {
                long worldL2X = minWorldL2X + rx;
                long pageX = WorldGrid.FloorDiv(worldL2X, L2PageSide);
                if (pageX != cachedPageX)
                {
                    cachedPageX = pageX;
                    _l2Pages.TryGetValue((pageX, pageZ), out page);
                }

                int localL2X = (int)(worldL2X - pageX * L2PageSide);
                int idx = localL2Z * L2PageSide + localL2X;
                if (page == null || (!page.IsFull && !Volatile.Read(ref page.HasSample[idx])))
                {
                    throw new InvalidOperationException(
                        $"Stage A L2 resample page ({pageX}, {pageZ}) sample ({worldL2X}, {worldL2Z}) missing after EnsureRegionSolved.");
                }

                int dst = rowOff + rx;
                elevationAslMeters[dst] = page.ElevationAslMeters[idx];
                dischargeM3PerSec[dst] = page.DischargeM3PerSec[idx];
                tarnDepthMeters[dst] = page.TarnDepthMeters[idx];
            }
        });

        return new VoronoiResamplePatchSnapshot(
            gridOriginXMeters: ResampleGridSpacingMeters * Fraction.Of(minWorldL2X),
            gridOriginZMeters: ResampleGridSpacingMeters * Fraction.Of(minWorldL2Z),
            gridSpacingMeters: ResampleGridSpacingMeters,
            gridWidth: width,
            gridHeight: height,
            elevationAslMeters: elevationAslMeters,
            dischargeM3PerSec: dischargeM3PerSec,
            tarnDepthMeters: tarnDepthMeters);
    }
}
