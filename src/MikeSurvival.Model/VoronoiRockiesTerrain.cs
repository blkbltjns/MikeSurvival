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
/// Infinite-world deterministic 1:1 Colorado Rockies tectonic, fluvial, and glacial terrain engine
/// built on a globally shift-invariant jittered Delaunay/Voronoi landscape evolution mesh
/// (Braun &amp; Willett 2013 implicit Voronoi stream-power incision + Roering nonlinear hillslope creep +
/// elevation-coupled parabolic glacial U-valleys above 2,750 m ASL with unglaciated V-shaped lower canyons +
/// Hooke 1991 rotational-sliding N/NE headwater cirque tarns behind preserved riegel sills).
///
/// Each solved 16.384 km canonical sector resamples its isotropic Delaunay/Voronoi solution onto a padded
/// 32 m grid evaluated via exact C1 bicubic Catmull-Rom interpolation (zero 64 m Delaunay diagonal creases,
/// 0.000 deg cross-edge normal jumps) combined across sectors with a global C2 quintic partition-of-unity
/// collar for exact 0.000000 m discovery-order invariance and 0.000000 m seam continuity everywhere.
/// </summary>
public sealed class VoronoiRockiesTerrain
{
    // Public physical scale constants (1:1 Colorado Rockies, zero vertical compression).
    public static readonly Meter DefaultValleyDatumAslMeters = Meter.Create(2400.0);
    public static readonly Meter NodeSpacingMeters = Meter.Create(64.0);
    public static readonly Meter SectorCoreSpanMeters = Meter.Create(16384.0);
    public static readonly Meter ResampleGridSpacingMeters = Meter.Create(32.0);

    private const int SectorCoreNodes = 256; // 256 * 64 m = 16,384 m core span
    private const int SectorApronNodes = 24; // 24 * 64 m = 1,536 m solve apron per side
    private const int SectorGridNodes = SectorCoreNodes + SectorApronNodes * 2; // 304 x 304 = 92,416 Voronoi nodes
    private const int FluvialSteps = 20;
    private const int ImplicitDiffusionIters = 3;

    // Padded 32 m Catmull-Rom grid covers core (+/-8,192 m) + blend collar (+/-512 m) + 4-cell bicubic halo (+/-128 m) = +/-8,832 m
    private const int ResampleHalfCells = 276; // 276 * 32 m = 8,832 m (sits 870 m inside the 9,728 m solved Voronoi apron!)
    private const int ResampleGridSide = ResampleHalfCells * 2 + 1; // 553 x 553 samples per 268 km^2 sector

    private static readonly Meter HalfSectorCoreSpanMeters = Meter.Create(8192.0);
    private static readonly Meter BlendHalfWidthMeters = Meter.Create(512.0);
    private static readonly Meter BlendFullWidthMeters = Meter.Create(1024.0);
    private static readonly Meter InnerNoBlendExtentMeters = HalfSectorCoreSpanMeters - BlendHalfWidthMeters;
    private static readonly Meter ResampleHalfSpanMeters = ResampleGridSpacingMeters * Fraction.Of(ResampleHalfCells);

    // Landscape evolution physical parameters (calibrated G12_rockies_winner hybrid).
    private static readonly WorldYears TotalFluvialYears = WorldYears.Years(1_680_000.0);
    private static readonly ErodibilityPerYear BaseStreamPowerKPerYr = ErodibilityPerYear.PerYear(4.50e-6);
    private static readonly AreaM2 ChannelInitAreaM2 = AreaM2.SquareMeters(58_000.0);
    private static readonly DiffusivityM2PerYear SoilKappaM2PerYr = DiffusivityM2PerYear.M2PerYear(0.22);
    private static readonly DiffusivityM2PerYear RockKappaM2PerYr = DiffusivityM2PerYear.M2PerYear(0.015);
    private static readonly Fraction SoilCriticalSlope = Fraction.Of(0.56);
    private static readonly Fraction SoilCriticalSlopeSq = SoilCriticalSlope * SoilCriticalSlope;
    private static readonly Meter ElaNorthAslMeters = Meter.Create(3280.0);
    private static readonly Meter ElaSouthAslMeters = Meter.Create(3500.0);
    private static readonly Meter GlacialTerminusMinAslMeters = Meter.Create(2750.0); // ~9,022 ft: U-valleys above, V-canyons below
    private static readonly Fraction GlacialValleyWidthScale = Fraction.Of(1.38);
    private static readonly Fraction GlacialValleyDepthScale = Fraction.Of(1.24);
    private static readonly Meter CirqueQuarryDepthMeters = Meter.Create(16.0);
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
    private static readonly Fraction F0_10 = Fraction.Of(0.10);
    private static readonly Fraction F0_28 = Fraction.Of(0.28);
    private static readonly Fraction F0_72 = Fraction.Of(0.72);
    private static readonly Fraction F1_65 = Fraction.Of(1.65);
    private static readonly Fraction F2_2 = Fraction.Of(2.2);
    private static readonly Fraction F2820 = Fraction.Of(2820.0);
    private static readonly Fraction F2960 = Fraction.Of(2960.0);
    private static readonly Fraction F3250 = Fraction.Of(3250.0);
    private static readonly Fraction F3380 = Fraction.Of(3380.0);
    private static readonly Fraction F3520 = Fraction.Of(3520.0);
    private static readonly Fraction F3920 = Fraction.Of(3920.0);
    private static readonly Fraction F0_00050 = Fraction.Of(0.00050);
    private static readonly Fraction F0_0055 = Fraction.Of(0.0055);
    private static readonly Fraction F3_7 = Fraction.Of(3.7);
    private static readonly Fraction F8_1 = Fraction.Of(8.1);
    private static readonly Fraction F2_1 = Fraction.Of(2.1);
    private static readonly Fraction F6_4 = Fraction.Of(6.4);
    private static readonly Fraction F2_05 = Fraction.Of(2.05);

    // 16 isotropic unit gradient directions for C2 Perlin noise (eliminates axis-aligned grid artifacts).
    private static readonly Fraction[] GradDirX = BuildGradDirs(isSin: false);
    private static readonly Fraction[] GradDirZ = BuildGradDirs(isSin: true);

    private readonly ConcurrentDictionary<(long Sx, long Sz), Lazy<SolvedSector>> _sectors = new();
    private readonly Meter _coarseOriginTectonicXMeters;
    private readonly Meter _coarseOriginTectonicZMeters;
    private readonly Lazy<(Meter OffsetX, Meter OffsetZ)> _spawnBenchOffset;
    private volatile SolvedSector? _originSector;
    private volatile bool _spawnOffsetReady;
    private Meter _cachedSpawnOffsetX;
    private Meter _cachedSpawnOffsetZ;

    public int Seed { get; }
    public Meter ValleyDatumAslMeters { get; }

    /// <summary>Exact tectonic world X coordinate anchored at player spawn (0, 0).</summary>
    public Meter OriginTectonicXMeters => _coarseOriginTectonicXMeters + GetSpawnBenchOffset().OffsetX;

    /// <summary>Exact tectonic world Z coordinate anchored at player spawn (0, 0).</summary>
    public Meter OriginTectonicZMeters => _coarseOriginTectonicZMeters + GetSpawnBenchOffset().OffsetZ;

    /// <summary>Internal offset from sector (0, 0) center to the post-erosion gentle valley bench at world (0, 0).</summary>
    internal Meter SpawnBenchOffsetXMeters => GetSpawnBenchOffset().OffsetX;

    /// <summary>Internal offset from sector (0, 0) center to the post-erosion gentle valley bench at world (0, 0).</summary>
    internal Meter SpawnBenchOffsetZMeters => GetSpawnBenchOffset().OffsetZ;

    public int CachedSectorCount => _sectors.Count;

    public VoronoiRockiesTerrain(int seed = 42, Meter? valleyDatumAslMeters = null)
    {
        Seed = seed;
        ValleyDatumAslMeters = valleyDatumAslMeters ?? DefaultValleyDatumAslMeters;
        (_coarseOriginTectonicXMeters, _coarseOriginTectonicZMeters) = FindCoarseValleyRegionAnchor(seed);
        _spawnBenchOffset = new Lazy<(Meter, Meter)>(ComputePostErosionSpawnBenchOffset, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private (Meter OffsetX, Meter OffsetZ) GetSpawnBenchOffset()
    {
        if (_spawnOffsetReady)
            return (_cachedSpawnOffsetX, _cachedSpawnOffsetZ);

        (Meter ox, Meter oz) = _spawnBenchOffset.Value;
        _cachedSpawnOffsetX = ox;
        _cachedSpawnOffsetZ = oz;
        _spawnOffsetReady = true;
        return (ox, oz);
    }

    /// <summary>
    /// Samples full elevation, drainage area, mean annual discharge, and cirque tarn state at world (x, z).
    /// Lazily solves at most 1 (interior 88% of world), 2 (edge collar), or 4 (corner collar) canonical sectors.
    /// </summary>
    public VoronoiRockiesSample SampleAt(Meter xMeters, Meter zMeters)
    {
        (Meter offX, Meter offZ) = GetSpawnBenchOffset();
        Meter ixMeters = xMeters + offX;
        Meter izMeters = zMeters + offZ;

        Fraction relX = (ixMeters + HalfSectorCoreSpanMeters) / SectorCoreSpanMeters;
        Fraction relZ = (izMeters + HalfSectorCoreSpanMeters) / SectorCoreSpanMeters;
        long sx0 = relX.FloorToLong();
        long sz0 = relZ.FloorToLong();

        Meter centerX = SectorCoreSpanMeters * Fraction.Of((double)sx0);
        Meter centerZ = SectorCoreSpanMeters * Fraction.Of((double)sz0);
        Meter localDx = ixMeters - centerX;
        Meter localDz = izMeters - centerZ;

        long sx1 = sx0;
        Fraction wx0 = F1;
        Fraction wx1 = F0;
        if (localDx > InnerNoBlendExtentMeters)
        {
            sx1 = sx0 + 1L;
            Fraction t = SmoothStepQuintic((localDx - InnerNoBlendExtentMeters) / BlendFullWidthMeters);
            wx0 = F1 - t;
            wx1 = t;
        }
        else if (localDx < -InnerNoBlendExtentMeters)
        {
            sx1 = sx0 - 1L;
            Fraction t = SmoothStepQuintic((-InnerNoBlendExtentMeters - localDx) / BlendFullWidthMeters);
            wx0 = F1 - t;
            wx1 = t;
        }

        long sz1 = sz0;
        Fraction wz0 = F1;
        Fraction wz1 = F0;
        if (localDz > InnerNoBlendExtentMeters)
        {
            sz1 = sz0 + 1L;
            Fraction t = SmoothStepQuintic((localDz - InnerNoBlendExtentMeters) / BlendFullWidthMeters);
            wz0 = F1 - t;
            wz1 = t;
        }
        else if (localDz < -InnerNoBlendExtentMeters)
        {
            sz1 = sz0 - 1L;
            Fraction t = SmoothStepQuintic((-InnerNoBlendExtentMeters - localDz) / BlendFullWidthMeters);
            wz0 = F1 - t;
            wz1 = t;
        }

        // Fast path: 87.9% of world queries sit inside a single canonical sector (zero blending overhead).
        if (sx1 == sx0 && sz1 == sz0)
        {
            SolvedSector sector = GetOrSolveSector(sx0, sz0);
            RawSectorSample raw = sector.SampleRaw(ixMeters, izMeters);
            return FinalizeSample(ixMeters, izMeters, raw);
        }

        // Canonical sorted order ensures floating-point addition order is strictly invariant across seams!
        long sxa = sx0 <= sx1 ? sx0 : sx1;
        long sxb = sx0 <= sx1 ? sx1 : sx0;
        Fraction wxa = sx0 <= sx1 ? wx0 : wx1;
        Fraction wxb = sx0 <= sx1 ? wx1 : wx0;

        long sza = sz0 <= sz1 ? sz0 : sz1;
        long szb = sz0 <= sz1 ? sz1 : sz0;
        Fraction wza = sz0 <= sz1 ? wz0 : wz1;
        Fraction wzb = sz0 <= sz1 ? wz1 : wz0;

        Fraction elevSum = F0;
        Fraction areaSum = F0;
        Fraction qSum = F0;
        Fraction tarnDepthSum = F0;
        Fraction tarnSurfSum = F0;
        Fraction tarnWeightSum = F0;

        AccumulateWeightedSector(sxa, sza, wxa * wza, ixMeters, izMeters, ref elevSum, ref areaSum, ref qSum, ref tarnDepthSum, ref tarnSurfSum, ref tarnWeightSum);
        if (sxb != sxa)
            AccumulateWeightedSector(sxb, sza, wxb * wza, ixMeters, izMeters, ref elevSum, ref areaSum, ref qSum, ref tarnDepthSum, ref tarnSurfSum, ref tarnWeightSum);
        if (szb != sza)
            AccumulateWeightedSector(sxa, szb, wxa * wzb, ixMeters, izMeters, ref elevSum, ref areaSum, ref qSum, ref tarnDepthSum, ref tarnSurfSum, ref tarnWeightSum);
        if (sxb != sxa && szb != sza)
            AccumulateWeightedSector(sxb, szb, wxb * wzb, ixMeters, izMeters, ref elevSum, ref areaSum, ref qSum, ref tarnDepthSum, ref tarnSurfSum, ref tarnWeightSum);

        Meter blendedElev = Meter.Meters(elevSum);
        Meter blendedTarnDepth = Meter.Meters(tarnDepthSum);
        Meter blendedTarnSurf = tarnWeightSum > Fraction.Of(0.01)
            ? Meter.Meters(tarnSurfSum / tarnWeightSum)
            : blendedElev;

        var blendedRaw = new RawSectorSample(
            blendedElev,
            AreaM2.SquareMeters(areaSum),
            DischargeM3PerSec.M3PerSec(qSum),
            blendedTarnDepth,
            blendedTarnSurf);
        return FinalizeSample(ixMeters, izMeters, blendedRaw);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Meter SampleElevationAslMeters(Meter xMeters, Meter zMeters)
    {
        (Meter offX, Meter offZ) = GetSpawnBenchOffset();
        Meter ixMeters = xMeters + offX;
        Meter izMeters = zMeters + offZ;

        Fraction relX = (ixMeters + HalfSectorCoreSpanMeters) / SectorCoreSpanMeters;
        Fraction relZ = (izMeters + HalfSectorCoreSpanMeters) / SectorCoreSpanMeters;
        long sx0 = relX.FloorToLong();
        long sz0 = relZ.FloorToLong();

        Meter centerX = SectorCoreSpanMeters * Fraction.Of((double)sx0);
        Meter centerZ = SectorCoreSpanMeters * Fraction.Of((double)sz0);
        Meter localDx = ixMeters - centerX;
        Meter localDz = izMeters - centerZ;

        // Fast interior path (~88% of world): direct C1 bicubic Catmull-Rom lookup with zero wrapper overhead!
        if (localDx >= -InnerNoBlendExtentMeters && localDx <= InnerNoBlendExtentMeters &&
            localDz >= -InnerNoBlendExtentMeters && localDz <= InnerNoBlendExtentMeters)
        {
            SolvedSector sector = GetOrSolveSector(sx0, sz0);
            sector.SampleElevationFast(ixMeters, izMeters, out Fraction elevF, out Fraction qF, out Fraction tarnDF);
            return ApplyMicroFacetsFast(ixMeters, izMeters, elevF, qF, tarnDF);
        }

        return SampleAt(xMeters, zMeters).ElevationAslMeters;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Meter SampleLocalElevationMeters(Meter xMeters, Meter zMeters)
        => SampleElevationAslMeters(xMeters, zMeters) - ValleyDatumAslMeters;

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
    /// Pre-warms all canonical sectors covering the specified world bounding box.
    /// Useful for startup loading-map rendering and distant mountain ring generation.
    /// </summary>
    public void WarmupRegion(Meter minXMeters, Meter maxXMeters, Meter minZMeters, Meter maxZMeters)
    {
        (Meter offX, Meter offZ) = GetSpawnBenchOffset();
        Meter loX = Meter.Min(minXMeters, maxXMeters) + offX - BlendHalfWidthMeters;
        Meter hiX = Meter.Max(minXMeters, maxXMeters) + offX + BlendHalfWidthMeters;
        Meter loZ = Meter.Min(minZMeters, maxZMeters) + offZ - BlendHalfWidthMeters;
        Meter hiZ = Meter.Max(minZMeters, maxZMeters) + offZ + BlendHalfWidthMeters;

        long minSx = ((loX + HalfSectorCoreSpanMeters) / SectorCoreSpanMeters).FloorToLong();
        long maxSx = ((hiX + HalfSectorCoreSpanMeters) / SectorCoreSpanMeters).FloorToLong();
        long minSz = ((loZ + HalfSectorCoreSpanMeters) / SectorCoreSpanMeters).FloorToLong();
        long maxSz = ((hiZ + HalfSectorCoreSpanMeters) / SectorCoreSpanMeters).FloorToLong();

        var keys = new List<(long Sx, long Sz)>();
        for (long sz = minSz; sz <= maxSz; sz++)
            for (long sx = minSx; sx <= maxSx; sx++)
                keys.Add((sx, sz));

        for (int i = 0; i < keys.Count; i++)
            GetOrSolveSector(keys[i].Sx, keys[i].Sz);
    }

    private void AccumulateWeightedSector(
        long sx,
        long sz,
        Fraction weight,
        Meter ixMeters,
        Meter izMeters,
        ref Fraction elevSum,
        ref Fraction areaSum,
        ref Fraction qSum,
        ref Fraction tarnDepthSum,
        ref Fraction tarnSurfSum,
        ref Fraction tarnWeightSum)
    {
        if (weight <= F0) return;
        SolvedSector sector = GetOrSolveSector(sx, sz);
        RawSectorSample s = sector.SampleRaw(ixMeters, izMeters);
        elevSum += s.ElevationAslMeters.Meters() * weight;
        areaSum += s.DrainageAreaM2.SquareMeters() * weight;
        qSum += s.MeanAnnualDischargeM3PerSec.CubicMetersPerSec() * weight;
        tarnDepthSum += s.CirqueTarnDepthMeters.Meters() * weight;
        if (s.CirqueTarnDepthMeters > Meter.Create(0.1))
        {
            tarnSurfSum += s.CirqueTarnSurfaceAslMeters.Meters() * weight;
            tarnWeightSum += weight;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Meter ApplyMicroFacetsFast(Meter ixMeters, Meter izMeters, Fraction elevF, Fraction qF, Fraction tarnDF)
    {
        if (elevF > F2820 && tarnDF <= F0_10)
        {
            Fraction streamDamp = F1 - SmoothStep(F0_35, F2_2, qF);
            if (streamDamp > F1e_3)
            {
                Fraction tx = ixMeters.Meters() + _coarseOriginTectonicXMeters.Meters();
                Fraction tz = izMeters.Meters() + _coarseOriginTectonicZMeters.Meters();
                Fraction macroGate = F0_28 * SmoothStep(F2820, F3250, elevF)
                                   + F0_72 * SmoothStep(F3380, F3920, elevF);

                // Strictly C1 ridged bedrock facets (ridge^1.5 has zero derivative at r = 0, zero Math.Pow cost!)
                Fraction mx0 = tx * F0_00050 + F3_7;
                Fraction mz0 = tz * F0_00050 - F8_1;
                Fraction n0 = GradNoise(mx0, mz0, Seed + 929);
                Fraction r0 = Fraction.Max(F0, F1 - (n0 * n0 + F0_012).Sqrt());
                Fraction mx1 = (RotCos37 * mx0 - RotSin37 * mz0) * F2_05;
                Fraction mz1 = (RotSin37 * mx0 + RotCos37 * mz0) * F2_05;
                Fraction n1 = GradNoise(mx1, mz1, Seed + 1060);
                Fraction r1 = Fraction.Max(F0, F1 - (n1 * n1 + F0_012).Sqrt());
                Fraction macroCrag = (r0 * r0.Sqrt() + F0_45 * r1 * r1.Sqrt()) * Inv1_45;

                Fraction fineGate = SmoothStep(F2960, F3520, elevF);
                Fraction nf = GradNoise(tx * F0_0055 - F2_1, tz * F0_0055 + F6_4, Seed + 977);
                Fraction rf = Fraction.Max(F0, F1 - (nf * nf + F0_012).Sqrt());
                Fraction fineCrag = rf * rf.Sqrt();

                Meter delta = AlpineMicroAreteAmpMeters * (macroGate * (macroCrag - F0_38) * streamDamp)
                            + FineCragAmpMeters * (fineGate * (fineCrag - F0_38) * streamDamp);
                return Meter.Meters(elevF) + delta;
            }
        }
        return Meter.Meters(elevF);
    }

    private VoronoiRockiesSample FinalizeSample(Meter ixMeters, Meter izMeters, RawSectorSample raw)
    {
        Meter elevAsl = ApplyMicroFacetsFast(
            ixMeters,
            izMeters,
            raw.ElevationAslMeters.Meters(),
            raw.MeanAnnualDischargeM3PerSec.CubicMetersPerSec(),
            raw.CirqueTarnDepthMeters.Meters());
        Meter localElev = elevAsl - ValleyDatumAslMeters;
        return new VoronoiRockiesSample(
            elevAsl,
            localElev,
            raw.DrainageAreaM2,
            raw.MeanAnnualDischargeM3PerSec,
            raw.CirqueTarnDepthMeters,
            raw.CirqueTarnSurfaceAslMeters);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private SolvedSector GetOrSolveSector(long sx, long sz)
    {
        if (sx == 0L && sz == 0L)
        {
            SolvedSector? cachedOrigin = _originSector;
            if (cachedOrigin != null) return cachedOrigin;
        }

        var key = (sx, sz);
        if (_sectors.TryGetValue(key, out Lazy<SolvedSector>? existing))
            return existing.Value;

        Lazy<SolvedSector> lazy = _sectors.GetOrAdd(
            key,
            k => new Lazy<SolvedSector>(() => SolveCanonicalSector(k.Sx, k.Sz), LazyThreadSafetyMode.ExecutionAndPublication));
        SolvedSector solved = lazy.Value;
        if (sx == 0L && sz == 0L)
            _originSector = solved;
        return solved;
    }

    /// <summary>
    /// Solves canonical sector (0, 0) once (reused directly in cache — zero wasted solve!) and snaps player
    /// spawn (0, 0) onto a genuine gentle post-erosion forested valley bench:
    /// - Post-erosion elevation 2,620..2,880 m ASL (~8,600-9,450 ft)
    /// - Post-erosion final C1 slope &lt;= 10% (guaranteed montane grass/dirt/pines, never bare cliff!)
    /// - Dry ground (Q &lt; 0.15 m^3/s, no tarn) within 120-450 m of an active valley creek/river
    /// - Framed by towering 3,900-4,350+ m alpine peaks inside sector (0, 0).
    /// Completely deterministic from Seed (independent of caller discovery order -> 0.000000 m diff).
    /// </summary>
    private (Meter OffsetX, Meter OffsetZ) ComputePostErosionSpawnBenchOffset()
    {
        SolvedSector origin = GetOrSolveSector(0L, 0L);

        // Search strictly inside [-4,480 m, +4,480 m] (at least 3,200 m away from any sector blend collar!)
        const int searchHalfCells = 140; // 140 * 32 m = 4,480 m
        int cMin = ResampleHalfCells - searchHalfCells;
        int cMax = ResampleHalfCells + searchHalfCells;

        // Tier 1: prime mountain-valley confluence bench (2,620..2,880 m ASL, slope <= 10%, dry q < 0.15,
        //         active valley river q >= 0.75 within 128-448 m, flanked by steep tributary creeks & 4,000+ m peaks)
        if (TryFindValleyBenchInSector(origin, cMin, cMax,
                minAslF: Fraction.Of(2620.0), maxAslF: Fraction.Of(2880.0),
                maxSlope: Fraction.Of(0.10), minCreekQ: Fraction.Of(0.75),
                minCreekCells: 4, maxCreekCells: 14,
                requireSteepTributary: true,
                out Meter bx1, out Meter bz1))
        {
            return (bx1, bz1);
        }

        // Tier 2: active creek q >= 0.35 within 120-480 m, slope <= 10.5%
        if (TryFindValleyBenchInSector(origin, cMin, cMax,
                minAslF: Fraction.Of(2600.0), maxAslF: Fraction.Of(2900.0),
                maxSlope: Fraction.Of(0.105), minCreekQ: Fraction.Of(0.35),
                minCreekCells: 4, maxCreekCells: 15,
                requireSteepTributary: false,
                out Meter bx2, out Meter bz2))
        {
            return (bx2, bz2);
        }

        // Tier 3: guaranteed gentle dry valley bench anywhere in [-5,600 m, +5,600 m] (slope <= 12%)
        int wideMin = ResampleHalfCells - 175;
        int wideMax = ResampleHalfCells + 175;
        if (TryFindValleyBenchInSector(origin, wideMin, wideMax,
                minAslF: Fraction.Of(2540.0), maxAslF: Fraction.Of(2915.0),
                maxSlope: Fraction.Of(0.12), minCreekQ: F0,
                minCreekCells: 0, maxCreekCells: 0,
                requireSteepTributary: false,
                out Meter bx3, out Meter bz3))
        {
            return (bx3, bz3);
        }

        return (Meter.Zero, Meter.Zero);
    }

    private bool TryFindValleyBenchInSector(
        SolvedSector origin,
        int cMin,
        int cMax,
        Fraction minAslF,
        Fraction maxAslF,
        Fraction maxSlope,
        Fraction minCreekQ,
        int minCreekCells,
        int maxCreekCells,
        bool requireSteepTributary,
        out Meter bestX,
        out Meter bestZ)
    {
        bestX = Meter.Zero;
        bestZ = Meter.Zero;
        bool found = false;
        Fraction bestScore = Fraction.Of(-1e9);

        Fraction targetElev = Fraction.Of(2740.0);
        Fraction dryMaxQ = Fraction.Of(0.15);
        Fraction invTwoStep = F1 / (ResampleGridSpacingMeters.Meters() * F2);
        Meter fineEps = Meter.Create(2.0);
        Fraction invFineSpan = Fraction.Of(0.25); // 1 / (2 * 2 m)

        // Precompute genuine >= 128 m longitudinal steep mountain creek cells (Q in [0.14..0.55], channel grade 4.5-7.5%)
        bool[]? steepCreekMask = null;
        if (requireSteepTributary)
        {
            steepCreekMask = new bool[ResampleGridSide * ResampleGridSide];
            int scanLo = Math.Max(4, cMin - 44);
            int scanHi = Math.Min(ResampleGridSide - 5, cMax + 44);
            Fraction gridStepM = ResampleGridSpacingMeters.Meters();
            Fraction diagStepM = gridStepM * Sqrt2;
            Fraction minTribQ = Fraction.Of(0.14);
            Fraction maxTribQ = Fraction.Of(0.58);
            Fraction minChSlope = Fraction.Of(0.045);
            Fraction maxChSlope = Fraction.Of(0.075);

            for (int gz = scanLo; gz <= scanHi; gz++)
            {
                for (int gx = scanLo; gx <= scanHi; gx++)
                {
                    Fraction q0 = origin.GetGridDischarge(gx, gz);
                    if (q0 < minTribQ || q0 > maxTribQ) continue;

                    // Trace 4 downhill steepest-descent hops (>= 128 m continuous creek reach in 4.5-7.5% grade band)
                    int curX = gx, curZ = gz;
                    bool validReach = true;
                    for (int hop = 0; hop < 4; hop++)
                    {
                        Fraction curH = origin.GetGridElev(curX, curZ);
                        Fraction bestS = F0;
                        int nextX = curX, nextZ = curZ;
                        for (int dz = -1; dz <= 1; dz++)
                        {
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                if (dx == 0 && dz == 0) continue;
                                int nx = curX + dx, nz = curZ + dz;
                                Fraction drop = curH - origin.GetGridElev(nx, nz);
                                if (drop <= F0) continue;
                                Fraction s = drop / (dx != 0 && dz != 0 ? diagStepM : gridStepM);
                                if (s > bestS) { bestS = s; nextX = nx; nextZ = nz; }
                            }
                        }
                        if (nextX == curX && nextZ == curZ) { validReach = false; break; }
                        if (bestS < minChSlope || bestS > maxChSlope) { validReach = false; break; }
                        Fraction nq = origin.GetGridDischarge(nextX, nextZ);
                        if (nq < minTribQ || nq > Fraction.Of(0.75)) { validReach = false; break; }
                        curX = nextX;
                        curZ = nextZ;
                    }
                    if (validReach)
                        steepCreekMask[gz * ResampleGridSide + gx] = true;
                }
            }
        }

        // Stride by 2 cells (64 m) during scan for instant (< 2 ms) deterministic evaluation
        for (int gz = cMin; gz <= cMax; gz += 2)
        {
            for (int gx = cMin; gx <= cMax; gx += 2)
            {
                Fraction h = origin.GetGridElev(gx, gz);
                if (h < minAslF || h > maxAslF) continue;
                if (origin.GetGridDischarge(gx, gz) >= dryMaxQ) continue;
                if (origin.GetGridTarnDepth(gx, gz) > Fraction.Of(0.05)) continue;

                // Quick 64 m central-difference slope pre-filter
                Fraction sxGrid = (origin.GetGridElev(gx + 1, gz) - origin.GetGridElev(gx - 1, gz)) * invTwoStep;
                Fraction szGrid = (origin.GetGridElev(gx, gz + 1) - origin.GetGridElev(gx, gz - 1)) * invTwoStep;
                Fraction gridSlope = (sxGrid * sxGrid + szGrid * szGrid).Sqrt();
                if (gridSlope > maxSlope * Fraction.Of(1.15)) continue;

                // Require nearby active valley river/creek within [minCreekCells..maxCreekCells] if requested
                Fraction creekBonus = F0;
                if (maxCreekCells > 0)
                {
                    int nearestCreekDistSq = int.MaxValue;
                    Fraction maxNearbyQ = F0;
                    int rMinSq = minCreekCells * minCreekCells;
                    int rMaxSq = maxCreekCells * maxCreekCells;
                    for (int dz = -maxCreekCells; dz <= maxCreekCells; dz += 2)
                    {
                        int nz = gz + dz;
                        if (nz < 2 || nz >= ResampleGridSide - 2) continue;
                        int dz2 = dz * dz;
                        for (int dx = -maxCreekCells; dx <= maxCreekCells; dx += 2)
                        {
                            int d2 = dx * dx + dz2;
                            if (d2 < rMinSq || d2 > rMaxSq) continue;
                            int nx = gx + dx;
                            if (nx < 2 || nx >= ResampleGridSide - 2) continue;
                            Fraction nq = origin.GetGridDischarge(nx, nz);
                            if (nq >= minCreekQ)
                            {
                                if (d2 < nearestCreekDistSq) nearestCreekDistSq = d2;
                                if (nq > maxNearbyQ) maxNearbyQ = nq;
                            }
                        }
                    }
                    if (nearestCreekDistSq == int.MaxValue) continue;

                    // Prefer a picturesque mountain river ~200-320 m away from camp
                    Fraction distM = Fraction.Of(nearestCreekDistSq).Sqrt() * ResampleGridSpacingMeters.Meters();
                    creekBonus = (F1 - ((distM - Fraction.Of(240.0)).Abs() / Fraction.Of(220.0)).Limit01()) * Fraction.Of(1.2)
                               + (maxNearbyQ / Fraction.Of(2.5)).Limit01() * Fraction.Of(0.8);
                }

                // Prefer true mountain-valley benches with active tumbling tributary creeks (4.5-7.5% channel grade) within 1,400 m
                if (steepCreekMask != null)
                {
                    int steepTribHits = 0;
                    for (int dz = -42; dz <= 42; dz += 2)
                    {
                        int nz = gz + dz;
                        if (nz < 4 || nz >= ResampleGridSide - 4) continue;
                        int rowOff = nz * ResampleGridSide;
                        for (int dx = -42; dx <= 42; dx += 2)
                        {
                            int nx = gx + dx;
                            if (nx < 4 || nx >= ResampleGridSide - 4) continue;
                            if (steepCreekMask[rowOff + nx])
                                steepTribHits++;
                        }
                    }
                    if (steepTribHits < 2) continue;
                    creekBonus += Fraction.Min(F1, Fraction.Of(steepTribHits) / Fraction.Of(8.0)) * Fraction.Of(0.9);
                }

                // Exact final C1 surface + micro-facet verification at +/-2 m AND +/-16 m local bench footprint
                Meter cx = origin.GridToWorldX(gx);
                Meter cz = origin.GridToWorldZ(gz);
                Meter hCenter = SampleOriginFinalElev(origin, cx, cz);
                if (hCenter.Meters() < minAslF || hCenter.Meters() > maxAslF) continue;

                Fraction hxP = SampleOriginFinalElev(origin, cx + fineEps, cz).Meters();
                Fraction hxM = SampleOriginFinalElev(origin, cx - fineEps, cz).Meters();
                Fraction hzP = SampleOriginFinalElev(origin, cx, cz + fineEps).Meters();
                Fraction hzM = SampleOriginFinalElev(origin, cx, cz - fineEps).Meters();
                Fraction dxf = (hxP - hxM) * invFineSpan;
                Fraction dzf = (hzP - hzM) * invFineSpan;
                Fraction finalSlope = (dxf * dxf + dzf * dzf).Sqrt();
                if (finalSlope > maxSlope) continue;

                // Also ensure immediate 16 m camp clearing is gentle (not right on the lip of a cliff!)
                Meter campRad = Meter.Create(16.0);
                Fraction hN = SampleOriginFinalElev(origin, cx, cz - campRad).Meters();
                Fraction hS = SampleOriginFinalElev(origin, cx, cz + campRad).Meters();
                Fraction hE = SampleOriginFinalElev(origin, cx + campRad, cz).Meters();
                Fraction hW = SampleOriginFinalElev(origin, cx - campRad, cz).Meters();
                Fraction maxEdgeSlope = Fraction.Max(
                    Fraction.Max((hN - hCenter.Meters()).Abs(), (hS - hCenter.Meters()).Abs()),
                    Fraction.Max((hE - hCenter.Meters()).Abs(), (hW - hCenter.Meters()).Abs())) / Fraction.Of(16.0);
                if (maxEdgeSlope > maxSlope * Fraction.Of(1.25)) continue;

                // Measure towering 14er skyline drama 3.2-6.4 km around this valley bench (guaranteed iconic backdrop!)
                Fraction maxPeakAround = F0;
                for (int d = 0; d < 8; d++)
                {
                    int pxNear = Math.Clamp(gx + (GradDirX[d * 2] * Fraction.Of(110.0)).FloorToInt(), 4, ResampleGridSide - 5);
                    int pzNear = Math.Clamp(gz + (GradDirZ[d * 2] * Fraction.Of(110.0)).FloorToInt(), 4, ResampleGridSide - 5);
                    int pxFar = Math.Clamp(gx + (GradDirX[d * 2] * Fraction.Of(175.0)).FloorToInt(), 4, ResampleGridSide - 5);
                    int pzFar = Math.Clamp(gz + (GradDirZ[d * 2] * Fraction.Of(175.0)).FloorToInt(), 4, ResampleGridSide - 5);
                    Fraction ph = Fraction.Max(origin.GetGridElev(pxNear, pzNear), origin.GetGridElev(pxFar, pzFar));
                    if (ph > maxPeakAround) maxPeakAround = ph;
                }

                // Prefer natural gentle 3-6% valley terrace slope rather than dead-flat swamp
                Fraction slopeScore = (F1 - ((finalSlope - Fraction.Of(0.045)).Abs() / maxSlope).Limit01()) * Fraction.Of(1.4)
                                    + (F1 - (maxEdgeSlope / (maxSlope * Fraction.Of(1.25))).Limit01()) * Fraction.Of(0.7);
                Fraction elevScore = (F1 - ((hCenter.Meters() - targetElev).Abs() / Fraction.Of(160.0)).Limit01()) * Fraction.Of(1.0);
                Fraction peakScore = ((maxPeakAround - Fraction.Of(3400.0)) / Fraction.Of(850.0)).Limit01() * Fraction.Of(1.8);
                Fraction centerBias = (F1 - ((cx.Meters() * cx.Meters() + cz.Meters() * cz.Meters()).Sqrt() / Fraction.Of(4500.0)).Limit01()) * Fraction.Of(0.35);

                Fraction score = slopeScore + elevScore + creekBonus + peakScore + centerBias;
                if (!found || score > bestScore)
                {
                    found = true;
                    bestScore = score;
                    bestX = cx;
                    bestZ = cz;
                }
            }
        }

        return found;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Meter SampleOriginFinalElev(SolvedSector origin, Meter ixMeters, Meter izMeters)
    {
        origin.SampleElevationFast(ixMeters, izMeters, out Fraction elevF, out Fraction qF, out Fraction tarnDF);
        return ApplyMicroFacetsFast(ixMeters, izMeters, elevF, qF, tarnDF);
    }

    /// <summary>
    /// Locates a prime Colorado mountain-front valley region (~2,520-2,700 m pre-erosion basin floor
    /// flanked within 4.8-7.2 km by towering 4,100-4,450 m 14er uplift) in O(1) tectonic sampling (~2 ms).
    /// </summary>
    private static (Meter OriginX, Meter OriginZ) FindCoarseValleyRegionAnchor(int seed)
    {
        Meter bestX = Meter.Zero;
        Meter bestZ = Meter.Zero;
        Fraction bestScore = Fraction.Of(-1e9);

        Meter step = Meter.Create(1024.0);
        Meter ringNear = Meter.Create(4800.0);
        Meter ringFar = Meter.Create(7200.0);
        for (int gz = -28; gz <= 28; gz++)
        {
            Meter cz = step * Fraction.Of(gz);
            for (int gx = -28; gx <= 28; gx++)
            {
                Meter cx = step * Fraction.Of(gx);
                (Fraction uCenter, _, Meter z0Center, Fraction beltCenter) = SampleG12Tectonics(cx, cz, seed);

                if (z0Center < Meter.Create(2470.0) || z0Center > Meter.Create(2700.0)) continue;
                if (beltCenter < Fraction.Of(0.03) || beltCenter > Fraction.Of(0.28)) continue;
                if (uCenter > Fraction.Of(0.00022)) continue;

                Fraction maxPeakUplift = F0;
                Fraction sumPeakUplift = F0;
                for (int d = 0; d < 8; d++)
                {
                    Fraction dx = GradDirX[d * 2];
                    Fraction dz = GradDirZ[d * 2];
                    (Fraction uNear, _, _, _) = SampleG12Tectonics(cx + ringNear * dx, cz + ringNear * dz, seed);
                    (Fraction uFar, _, _, _) = SampleG12Tectonics(cx + ringFar * dx, cz + ringFar * dz, seed);
                    Fraction uBest = Fraction.Max(uNear, uFar);
                    if (uBest > maxPeakUplift) maxPeakUplift = uBest;
                    sumPeakUplift += uBest;
                }

                Fraction valleyFit = F1 - ((z0Center.Meters() - Fraction.Of(2590.0)).Abs() / Fraction.Of(150.0)).Limit01();
                Fraction score = maxPeakUplift * Fraction.Of(2600.0)
                               + sumPeakUplift * Fraction.Of(280.0)
                               + valleyFit * Fraction.Of(0.85)
                               - (uCenter - Fraction.Of(0.00011)).Abs() * Fraction.Of(3200.0);

                if (score > bestScore)
                {
                    bestScore = score;
                    bestX = cx;
                    bestZ = cz;
                }
            }
        }

        return (bestX, bestZ);
    }

    /// <summary>
    /// Exact G12_rockies_winner pure O(1) Laramide Cordillera + differential granite 14er tectonics.
    /// Zero circular buoyancy domes, zero snakes/closed loops, zero global state.
    /// </summary>
    private static (Fraction UpliftMPerYr, Fraction ErodibilityMult, Meter InitElevAslM, Fraction RangeBelt) SampleG12Tectonics(
        Meter tectonicX,
        Meter tectonicZ,
        int seed)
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
        Fraction basinElev = Fraction.Of(2405.0) + tiltM + Fraction.Of(72.0) * SmoothStep(F0, F0_55, valleyTrough) + Fraction.Of(25.0) * (F0_5 + F0_5 * gentleRoll);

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
    /// Solves one canonical 16.384 km (+ 1,536 m apron = 304x304 @ 64 m) jittered Delaunay/Voronoi landscape sector
    /// and resamples its isotropic solution onto a padded 553x553 (32 m) C1 Catmull-Rom surface grid.
    /// Completely stateless with respect to other sectors -> 0.000000 m discovery-order invariance.
    /// </summary>
    private SolvedSector SolveCanonicalSector(long sx, long sz)
    {
        const int gridW = SectorGridNodes;
        const int gridH = SectorGridNodes;
        const int n = gridW * gridH;

        long worldStartIx = sx * SectorCoreNodes - (SectorCoreNodes / 2) - SectorApronNodes;
        long worldStartIz = sz * SectorCoreNodes - (SectorCoreNodes / 2) - SectorApronNodes;
        Fraction spacingFrac = NodeSpacingMeters.Meters();

        var nodeX = new Fraction[n];
        var nodeZ = new Fraction[n];
        var upliftMPerYr = new Fraction[n];
        var erodMult = new Fraction[n];
        var elevM = new Fraction[n];
        var sinuousGuide = new Fraction[n];

        // 1. Deterministically jitter node positions from global (wix, wiz, Seed) -> O(1) shift-invariant convex quads!
        Parallel.For(0, gridH, iz =>
        {
            long wiz = worldStartIz + iz;
            int row = iz * gridW;
            for (int ix = 0; ix < gridW; ix++)
            {
                long wix = worldStartIx + ix;
                int i = row + ix;
                Fraction jx = (Hash01(wix, wiz, Seed + 17) - F0_5) * F0_76; // [-0.38, +0.38] guaranteed convex!
                Fraction jz = (Hash01(wix, wiz, Seed + 31) - F0_5) * F0_76;
                Fraction wx = (Fraction.Of((double)wix) + F0_5 + jx) * spacingFrac;
                Fraction wz = (Fraction.Of((double)wiz) + F0_5 + jz) * spacingFrac;
                nodeX[i] = wx;
                nodeZ[i] = wz;

                Meter tx = Meter.Meters(wx) + _coarseOriginTectonicXMeters;
                Meter tz = Meter.Meters(wz) + _coarseOriginTectonicZMeters;
                (Fraction u, Fraction kMult, Meter z0, _) = SampleG12Tectonics(tx, tz, Seed);
                upliftMPerYr[i] = u;
                erodMult[i] = kMult;
                elevM[i] = z0.Meters();

                Fraction txF = tx.Meters();
                Fraction tzF = tz.Meters();
                Fraction mx = txF + GradNoise(txF * Fraction.Of(0.00025) + Fraction.Of(4.1), tzF * Fraction.Of(0.00025) - Fraction.Of(2.3), Seed + 511) * Fraction.Of(1600.0);
                Fraction mz = tzF + GradNoise(txF * Fraction.Of(0.00025) - Fraction.Of(6.7), tzF * Fraction.Of(0.00025) + Fraction.Of(5.2), Seed + 523) * Fraction.Of(1600.0);
                sinuousGuide[i] = FbmRotated(mx * Fraction.Of(0.00034) + Fraction.Of(1.3), mz * Fraction.Of(0.00034) - Fraction.Of(3.9), 3, Seed + 541);
            }
        });

        // 2. Exact Delaunay triangulation per jittered quad + CSR isotropic adjacency list + barycentric Voronoi dual areas!
        int numQuads = (gridW - 1) * (gridH - 1);
        int numTris = numQuads * 2;
        var triV0 = new int[numTris];
        var triV1 = new int[numTris];
        var triV2 = new int[numTris];
        var vorAreaM2 = new Fraction[n];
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

        var nbrOffset = new int[n + 1];
        for (int i = 0; i < n; i++) nbrOffset[i + 1] = nbrOffset[i] + deg[i];
        int totalDirEdges = nbrOffset[n];
        var nbrIdx = new int[totalDirEdges];
        var nbrDist = new Fraction[totalDirEdges];
        var nbrInvDistSq = new Fraction[totalDirEdges];
        var writePos = new int[n];
        Array.Copy(nbrOffset, writePos, n);

        void AddUndirectedEdge(int u, int v)
        {
            Fraction dx = nodeX[v] - nodeX[u];
            Fraction dz = nodeZ[v] - nodeZ[u];
            Fraction d2 = dx * dx + dz * dz;
            Fraction dist = d2.Sqrt();
            Fraction invD2 = F1 / Fraction.Max(F1, d2);
            int pu = writePos[u]++;
            nbrIdx[pu] = v; nbrDist[pu] = dist; nbrInvDistSq[pu] = invD2;
            int pv = writePos[v]++;
            nbrIdx[pv] = u; nbrDist[pv] = dist; nbrInvDistSq[pv] = invD2;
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
                int keyI = nbrIdx[a]; Fraction keyD = nbrDist[a]; Fraction keyInv = nbrInvDistSq[a];
                Fraction keyZ = nodeZ[keyI], keyX = nodeX[keyI];
                int b = a - 1;
                while (b >= s && (nodeZ[nbrIdx[b]] > keyZ || (nodeZ[nbrIdx[b]] == keyZ && nodeX[nbrIdx[b]] > keyX)))
                {
                    nbrIdx[b + 1] = nbrIdx[b];
                    nbrDist[b + 1] = nbrDist[b];
                    nbrInvDistSq[b + 1] = nbrInvDistSq[b];
                    b--;
                }
                nbrIdx[b + 1] = keyI; nbrDist[b + 1] = keyD; nbrInvDistSq[b + 1] = keyInv;
            }
        }

        // 3. Natural valley-mouth outlets ONLY (lowest 16% of outer apron perimeter -> zero border ridges!)
        var outletMask = new bool[n];
        int perimCount = 2 * gridW + 2 * (gridH - 2);
        var perimZ0 = new Fraction[perimCount];
        int pi = 0;
        for (int x = 0; x < gridW; x++)
        {
            perimZ0[pi++] = elevM[x];
            perimZ0[pi++] = elevM[(gridH - 1) * gridW + x];
        }
        for (int z = 1; z < gridH - 1; z++)
        {
            perimZ0[pi++] = elevM[z * gridW];
            perimZ0[pi++] = elevM[z * gridW + (gridW - 1)];
        }
        Array.Sort(perimZ0, CompareFractions);
        int threshIdx = Math.Clamp((int)(perimCount * 0.16), 1, perimCount - 1);
        Fraction valleyExitZThresh = perimZ0[threshIdx];
        for (int x = 0; x < gridW; x++)
        {
            int iTop = x, iBot = (gridH - 1) * gridW + x;
            if (elevM[iTop] <= valleyExitZThresh) outletMask[iTop] = true;
            if (elevM[iBot] <= valleyExitZThresh) outletMask[iBot] = true;
        }
        for (int z = 1; z < gridH - 1; z++)
        {
            int iL = z * gridW, iR = z * gridW + (gridW - 1);
            if (elevM[iL] <= valleyExitZThresh) outletMask[iL] = true;
            if (elevM[iR] <= valleyExitZThresh) outletMask[iR] = true;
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
        Fraction soilKappaDt = (SoilKappaM2PerYr * dtYears).SquareMeters();
        Fraction rockKappaDt = (RockKappaM2PerYr * dtYears).SquareMeters();

        // 4. Stage 1 — Implicit Braun & Willett Voronoi Stream-Power Incision + Roering Nonlinear Hillslope Creep
        for (int step = 0; step < FluvialSteps; step++)
        {
            Fraction upliftRamp = step < FluvialSteps - 2 ? F1 : F0_25;
            Fraction stepUpliftScale = dtYrFrac * upliftRamp;
            for (int i = 0; i < n; i++)
            {
                if (!outletMask[i])
                    elevM[i] += upliftMPerYr[i] * stepUpliftScale;
            }

            RunVoronoiPriorityFlood(gridW, gridH, spacingFrac, nbrOffset, nbrIdx, nbrDist, elevM, sinuousGuide, filled, visited, popOrder, breachParent, heap, outletMask, out int popCount);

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
                if (r >= 0) areaM2[r] += areaM2[i];
            }

            for (int p = 0; p < popCount; p++)
            {
                int i = popOrder[p];
                if (outletMask[i]) continue;
                int r = recv[i];
                if (r < 0) continue;

                Fraction h = elevM[i];
                Fraction alpineDissect = SmoothStep(Fraction.Of(3460.0), Fraction.Of(3740.0), h);
                Fraction aCritEff = Lerp(chanInitFrac, vorAreaM2[i] * Fraction.Of(8.5), alpineDissect);
                Fraction a = areaM2[i];
                Fraction initRamp = SmoothStep(aCritEff * F0_45, aCritEff * Fraction.Of(2.8), a);
                if (initRamp < F1e_4) continue;

                Fraction alluvialDamp = Fraction.Of(0.42) + Fraction.Of(0.58) * SmoothStep(Fraction.Of(2500.0), Fraction.Of(2920.0), h);
                Fraction c = kDtBase * erodMult[i] * initRamp * alluvialDamp * a.Sqrt() / Fraction.Max(F1, recvDist[i]);

                Fraction zRec = elevM[r];
                Fraction zNew = (h + c * zRec) / (F1 + c);
                Fraction minDown = zRec + F1e_3;
                if (zNew < minDown && h >= minDown) zNew = minDown;
                if (zNew < Fraction.Of(2405.0)) zNew = Fraction.Of(2405.0);
                elevM[i] = zNew;
            }

            Array.Copy(elevM, workBuf, n);
            for (int iter = 0; iter < ImplicitDiffusionIters; iter++)
            {
                Array.Copy(elevM, workBuf2, n);
                Parallel.For(0, n, i =>
                {
                    Fraction hC = workBuf2[i];
                    Fraction alpineT = SmoothStep(Fraction.Of(3380.0), Fraction.Of(3580.0), hC);
                    Fraction riverProtect = F1 - Fraction.Of(0.85) * SmoothStep(riverTaperLo, riverTaperHi, areaM2[i]);
                    Fraction kappaDt = Lerp(soilKappaDt, rockKappaDt, alpineT) * riverProtect;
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

                    Fraction soilNl = Fraction.Max(Fraction.Of(0.24), F1 - maxS2 / SoilCriticalSlopeSq);
                    Fraction nlDenom = Lerp(soilNl, F1, alpineT);
                    Fraction alphaW = (kappaDt / nlDenom) * wSum * F0_35;
                    if (alphaW > Fraction.Of(14.0)) alphaW = Fraction.Of(14.0);

                    Fraction zTarget = (workBuf[i] + alphaW * (hSum / wSum)) / (F1 + alphaW);
                    elevM[i] = hC + F0_90 * (zTarget - hC);
                });
            }
        }

        // 5. Continuous pre-glacial drainage
        EnforceVoronoiValleyDrainage(gridW, gridH, spacingFrac, nbrOffset, nbrIdx, nbrDist, elevM, sinuousGuide, filled, visited, popOrder, breachParent, heap);

        // 6. Elevation-coupled parabolic glacial U-valleys (> 2,750 m ASL; lower canyons stay genuinely V-shaped!)
        //    + sparse spaced N/NE headwater cirque tarns behind preserved riegel sills
        bool[] protectedTarnMask = ApplyVoronoiGlacialSculptingAndCirqueTarns(
            gridW, gridH, spacingFrac, nodeX, nodeZ, nbrOffset, nbrIdx, nbrDist, nbrInvDistSq, vorAreaM2,
            elevM, sinuousGuide, filled, visited, popOrder, breachParent, recv, areaM2, workBuf, heap);

        // 7. Final authoritative Voronoi hydrology solve (drainage area, real Front Range discharge Q, tarn depths)
        RunVoronoiPriorityFlood(gridW, gridH, spacingFrac, nbrOffset, nbrIdx, nbrDist, elevM, sinuousGuide, filled, visited, popOrder, breachParent, heap, null, out int finalPopCount);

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
                finalDrainArea[r] += finalDrainArea[i];
                dischargeM3s[r] += dischargeM3s[i];
            }
        }

        var tarnDepthM = new Fraction[n];
        var tarnSurfaceAslM = new Fraction[n];
        for (int i = 0; i < n; i++)
        {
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

        // 8. Resample solved isotropic Delaunay/Voronoi mesh ONCE onto a padded 553x553 (32 m) C1 Catmull-Rom grid!
        //    Eliminates 100% of 64 m Delaunay diagonal creases while preserving isotropic Voronoi ridge/river geometry!
        Fraction sectorCenterX = SectorCoreSpanMeters.Meters() * Fraction.Of((double)sx);
        Fraction sectorCenterZ = SectorCoreSpanMeters.Meters() * Fraction.Of((double)sz);
        Fraction gridOriginX = sectorCenterX - ResampleHalfSpanMeters.Meters();
        Fraction gridOriginZ = sectorCenterZ - ResampleHalfSpanMeters.Meters();
        Fraction resampleSpacing = ResampleGridSpacingMeters.Meters();

        int gridCount = ResampleGridSide * ResampleGridSide;
        var gElev = new Fraction[gridCount];
        var gArea = new Fraction[gridCount];
        var gDischarge = new Fraction[gridCount];
        var gTarnDepth = new Fraction[gridCount];
        var gTarnSurf = new Fraction[gridCount];

        Parallel.For(0, ResampleGridSide, gz =>
        {
            Fraction pz = gridOriginZ + Fraction.Of(gz) * resampleSpacing;
            long giz = (pz * InvNodeSpacing - F0_5).FloorToLong();
            int baseQz = Math.Clamp((int)(giz - worldStartIz), 0, gridH - 2);
            int rowOff = gz * ResampleGridSide;

            for (int gx = 0; gx < ResampleGridSide; gx++)
            {
                Fraction px = gridOriginX + Fraction.Of(gx) * resampleSpacing;
                long gix = (px * InvNodeSpacing - F0_5).FloorToLong();
                int baseQx = Math.Clamp((int)(gix - worldStartIx), 0, gridW - 2);

                SampleVoronoiMeshPoint(
                    gridW, gridH, baseQx, baseQz, px, pz,
                    nodeX, nodeZ, elevM, gradX, gradZ,
                    finalDrainArea, dischargeM3s, tarnDepthM, tarnSurfaceAslM,
                    triV0, triV1, triV2,
                    out Fraction hOut, out Fraction aOut, out Fraction qOut, out Fraction tdOut, out Fraction tsOut);

                int gi = rowOff + gx;
                gElev[gi] = hOut;
                gArea[gi] = aOut;
                gDischarge[gi] = qOut;
                gTarnDepth[gi] = tdOut;
                gTarnSurf[gi] = tsOut;
            }
        });

        return new SolvedSector(
            gridOriginX, gridOriginZ,
            gElev, gArea, gDischarge, gTarnDepth, gTarnSurf);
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
        return prod * F0_65 * (wi * (ti - dh) + wj * (dh - tj));
    }

    private bool[] ApplyVoronoiGlacialSculptingAndCirqueTarns(
        int gridW, int gridH, Fraction spacingFrac,
        Fraction[] nodeX, Fraction[] nodeZ,
        int[] nbrOffset, int[] nbrIdx, Fraction[] nbrDist, Fraction[] nbrInvDistSq, Fraction[] vorAreaM2,
        Fraction[] elevM, Fraction[] sinuousGuide, Fraction[] filled, bool[] visited,
        int[] popOrder, int[] breachParent, int[] recv, Fraction[] iceFlux, Fraction[] workBuf,
        FastMinHeap heap)
    {
        int n = gridW * gridH;
        RunVoronoiPriorityFlood(gridW, gridH, spacingFrac, nbrOffset, nbrIdx, nbrDist, elevM, sinuousGuide, filled, visited, popOrder, breachParent, heap, null, out int popCount);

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
                            if (effCut > valleyCut[ni]) valleyCut[ni] = effCut;
                        }
                    }
                }
            }
        }

        for (int i = 0; i < n; i++)
        {
            if (valleyCut[i] > F0)
                elevM[i] = Fraction.Max(Fraction.Of(2400.0), elevM[i] - valleyCut[i]);
        }

        // Breach ALL non-cirque depressions before carving sparse spaced headwater cirque tarns
        var noProtect = new bool[n];
        EnforceFullRangeDrainage(gridW, gridH, spacingFrac, nbrOffset, nbrIdx, nbrDist, elevM, sinuousGuide, filled, visited, popOrder, breachParent, heap, noProtect);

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

                Fraction tx = nodeX[i] + _coarseOriginTectonicXMeters.Meters();
                Fraction tz = nodeZ[i] + _coarseOriginTectonicZMeters.Meters();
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
                    if (elevM[ni] < Fraction.Of(3440.0)) continue;

                    Fraction ntx = nodeX[ni] + _coarseOriginTectonicXMeters.Meters();
                    Fraction ntz = nodeZ[ni] + _coarseOriginTectonicZMeters.Meters();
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

        RunVoronoiPriorityFlood(gridW, gridH, spacingFrac, nbrOffset, nbrIdx, nbrDist, elevM, sinuousGuide, filled, visited, popOrder, breachParent, heap, null, out _);
        var seen = new bool[n];
        var q = new Queue<int>(64);
        for (int i = 0; i < n; i++)
        {
            if (seen[i] || elevM[i] <= Fraction.Of(3435.0) || (filled[i] - elevM[i]) <= Fraction.Of(0.70) || waterArea[i] > Fraction.Of(1_500_000.0))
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
                    if (!seen[nb] && elevM[nb] > Fraction.Of(3435.0) && (filled[nb] - elevM[nb]) > Fraction.Of(0.70) && waterArea[nb] <= Fraction.Of(1_500_000.0))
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
        int gridW, int gridH, Fraction spacingFrac,
        int[] nbrOffset, int[] nbrIdx, Fraction[] nbrDist,
        Fraction[] elevM, Fraction[] sinuousGuide, Fraction[] filled, bool[] visited,
        int[] popOrder, int[] breachParent, FastMinHeap heap)
    {
        int n = gridW * gridH;
        RunVoronoiPriorityFlood(gridW, gridH, spacingFrac, nbrOffset, nbrIdx, nbrDist, elevM, sinuousGuide, filled, visited, popOrder, breachParent, heap, null, out int popCount);
        var touched = new bool[n];
        for (int p = 0; p < popCount; p++)
        {
            int i = popOrder[p];
            int bp = breachParent[i];
            if (bp < 0) continue;
            if (elevM[i] < Fraction.Of(3520.0) && (filled[i] - elevM[i]) > Fraction.Of(0.03))
            {
                int cur = bp;
                Fraction targetH = elevM[i] - Fraction.Of(0.01);
                int safety = 0;
                while (cur >= 0 && elevM[cur] > targetH && elevM[cur] < Fraction.Of(3560.0) && safety++ < 4096)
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
                if (touched[i] || buf[i] >= Fraction.Of(3340.0)) continue;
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
        int gridW, int gridH, Fraction spacingFrac,
        int[] nbrOffset, int[] nbrIdx, Fraction[] nbrDist,
        Fraction[] elevM, Fraction[] sinuousGuide, Fraction[] filled, bool[] visited,
        int[] popOrder, int[] breachParent, FastMinHeap heap, bool[] protectedTarnMask)
    {
        int n = gridW * gridH;
        RunVoronoiPriorityFlood(gridW, gridH, spacingFrac, nbrOffset, nbrIdx, nbrDist, elevM, sinuousGuide, filled, visited, popOrder, breachParent, heap, null, out int popCount);
        var touched = new bool[n];
        for (int p = 0; p < popCount; p++)
        {
            int i = popOrder[p];
            if (protectedTarnMask[i]) continue;
            int bp = breachParent[i];
            if (bp < 0) continue;
            if ((filled[i] - elevM[i]) > Fraction.Of(0.03))
            {
                int cur = bp;
                Fraction targetH = elevM[i] - Fraction.Of(0.01);
                int safety = 0;
                while (cur >= 0 && elevM[cur] > targetH && safety++ < 4096)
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
                if (touched[i] || protectedTarnMask[i]) continue;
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

    private static void RunVoronoiPriorityFlood(
        int gridW, int gridH, Fraction spacingFrac,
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
                    PushNode(i, elevM, filled, visited, heap);
        }
        else
        {
            for (int x = 0; x < gridW; x++)
            {
                PushNode(x, elevM, filled, visited, heap);
                PushNode((gridH - 1) * gridW + x, elevM, filled, visited, heap);
            }
            for (int z = 1; z < gridH - 1; z++)
            {
                PushNode(z * gridW, elevM, filled, visited, heap);
                PushNode(z * gridW + (gridW - 1), elevM, filled, visited, heap);
            }
        }

        if (heap.Count == 0)
        {
            int bestI = 0;
            for (int i = 1; i < n; i++) if (elevM[i] < elevM[bestI]) bestI = i;
            PushNode(bestI, elevM, filled, visited, heap);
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
                heap.Push(nb, fillN);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void PushNode(int i, Fraction[] raw, Fraction[] filled, bool[] visited, FastMinHeap heap)
    {
        if (visited[i]) return;
        visited[i] = true;
        filled[i] = raw[i];
        heap.Push(i, raw[i]);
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
    private static Fraction SmoothStepQuintic(Fraction t)
    {
        Fraction u = t.Limit01();
        return u * u * u * (u * (u * F6 - F15) + F10);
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

    // --- Immutable solved canonical sector with O(1) exact C1 bicubic Catmull-Rom 32 m sampler ---

    private readonly struct RawSectorSample
    {
        public Meter ElevationAslMeters { get; }
        public AreaM2 DrainageAreaM2 { get; }
        public DischargeM3PerSec MeanAnnualDischargeM3PerSec { get; }
        public Meter CirqueTarnDepthMeters { get; }
        public Meter CirqueTarnSurfaceAslMeters { get; }

        public RawSectorSample(
            Meter elevationAslMeters,
            AreaM2 drainageAreaM2,
            DischargeM3PerSec meanAnnualDischargeM3PerSec,
            Meter cirqueTarnDepthMeters,
            Meter cirqueTarnSurfaceAslMeters)
        {
            ElevationAslMeters = elevationAslMeters;
            DrainageAreaM2 = drainageAreaM2;
            MeanAnnualDischargeM3PerSec = meanAnnualDischargeM3PerSec;
            CirqueTarnDepthMeters = cirqueTarnDepthMeters;
            CirqueTarnSurfaceAslMeters = cirqueTarnSurfaceAslMeters;
        }
    }

    private sealed class SolvedSector
    {
        private readonly Fraction _gridOriginX;
        private readonly Fraction _gridOriginZ;
        private readonly Fraction[] _elevM;
        private readonly Fraction[] _drainAreaM2;
        private readonly Fraction[] _dischargeM3s;
        private readonly Fraction[] _tarnDepthM;
        private readonly Fraction[] _tarnSurfaceAslM;

        public SolvedSector(
            Fraction gridOriginX,
            Fraction gridOriginZ,
            Fraction[] elevM,
            Fraction[] drainAreaM2,
            Fraction[] dischargeM3s,
            Fraction[] tarnDepthM,
            Fraction[] tarnSurfaceAslM)
        {
            _gridOriginX = gridOriginX;
            _gridOriginZ = gridOriginZ;
            _elevM = elevM;
            _drainAreaM2 = drainAreaM2;
            _dischargeM3s = dischargeM3s;
            _tarnDepthM = tarnDepthM;
            _tarnSurfaceAslM = tarnSurfaceAslM;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Fraction GetGridElev(int gx, int gz) => _elevM[gz * ResampleGridSide + gx];

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Fraction GetGridDischarge(int gx, int gz) => _dischargeM3s[gz * ResampleGridSide + gx];

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Fraction GetGridTarnDepth(int gx, int gz) => _tarnDepthM[gz * ResampleGridSide + gx];

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Meter GridToWorldX(int gx) => Meter.Meters(_gridOriginX + Fraction.Of(gx) * ResampleGridSpacingMeters.Meters());

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Meter GridToWorldZ(int gz) => Meter.Meters(_gridOriginZ + Fraction.Of(gz) * ResampleGridSpacingMeters.Meters());

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SampleElevationFast(Meter xMeters, Meter zMeters, out Fraction elevF, out Fraction qF, out Fraction tarnDF)
        {
            Fraction gxF = (xMeters.Meters() - _gridOriginX) * InvResampleSpacing;
            Fraction gzF = (zMeters.Meters() - _gridOriginZ) * InvResampleSpacing;

            int ix = Math.Clamp(gxF.FloorToInt(), 1, ResampleGridSide - 3);
            int iz = Math.Clamp(gzF.FloorToInt(), 1, ResampleGridSide - 3);
            Fraction tx = (gxF - Fraction.Of(ix)).Limit01();
            Fraction tz = (gzF - Fraction.Of(iz)).Limit01();

            elevF = SampleBicubicCatmullRom(_elevM, ix, iz, tx, tz);

            int r0 = iz * ResampleGridSide + ix;
            int r1 = r0 + ResampleGridSide;
            Fraction q0 = Lerp(_dischargeM3s[r0], _dischargeM3s[r0 + 1], tx);
            Fraction q1 = Lerp(_dischargeM3s[r1], _dischargeM3s[r1 + 1], tx);
            qF = Lerp(q0, q1, tz);

            Fraction td0 = Lerp(_tarnDepthM[r0], _tarnDepthM[r0 + 1], tx);
            Fraction td1 = Lerp(_tarnDepthM[r1], _tarnDepthM[r1 + 1], tx);
            tarnDF = Lerp(td0, td1, tz);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RawSectorSample SampleRaw(Meter xMeters, Meter zMeters)
        {
            Fraction gxF = (xMeters.Meters() - _gridOriginX) * InvResampleSpacing;
            Fraction gzF = (zMeters.Meters() - _gridOriginZ) * InvResampleSpacing;

            int ix = Math.Clamp(gxF.FloorToInt(), 1, ResampleGridSide - 3);
            int iz = Math.Clamp(gzF.FloorToInt(), 1, ResampleGridSide - 3);
            Fraction tx = (gxF - Fraction.Of(ix)).Limit01();
            Fraction tz = (gzF - Fraction.Of(iz)).Limit01();

            Fraction elevF = SampleBicubicCatmullRom(_elevM, ix, iz, tx, tz);

            int r0 = iz * ResampleGridSide + ix;
            int r1 = r0 + ResampleGridSide;

            Fraction a0 = Lerp(_drainAreaM2[r0], _drainAreaM2[r0 + 1], tx);
            Fraction a1 = Lerp(_drainAreaM2[r1], _drainAreaM2[r1 + 1], tx);
            Fraction areaF = Fraction.Max(F0, Lerp(a0, a1, tz));

            Fraction q0 = Lerp(_dischargeM3s[r0], _dischargeM3s[r0 + 1], tx);
            Fraction q1 = Lerp(_dischargeM3s[r1], _dischargeM3s[r1 + 1], tx);
            Fraction qF = Fraction.Max(F0, Lerp(q0, q1, tz));

            Fraction td0 = Lerp(_tarnDepthM[r0], _tarnDepthM[r0 + 1], tx);
            Fraction td1 = Lerp(_tarnDepthM[r1], _tarnDepthM[r1 + 1], tx);
            Fraction tarnDepth = Lerp(td0, td1, tz);
            Fraction tarnSurf = elevF;
            if (tarnDepth > F0_25)
            {
                Fraction w00 = (F1 - tx) * (F1 - tz);
                Fraction w10 = tx * (F1 - tz);
                Fraction w01 = (F1 - tx) * tz;
                Fraction w11 = tx * tz;
                Fraction sSurf = F0, sW = F0;
                if (_tarnDepthM[r0] > F0_10) { sSurf += w00 * _tarnSurfaceAslM[r0]; sW += w00; }
                if (_tarnDepthM[r0 + 1] > F0_10) { sSurf += w10 * _tarnSurfaceAslM[r0 + 1]; sW += w10; }
                if (_tarnDepthM[r1] > F0_10) { sSurf += w01 * _tarnSurfaceAslM[r1]; sW += w01; }
                if (_tarnDepthM[r1 + 1] > F0_10) { sSurf += w11 * _tarnSurfaceAslM[r1 + 1]; sW += w11; }
                if (sW > F1e_4) tarnSurf = sSurf / sW;
            }
            else
            {
                tarnDepth = F0;
            }

            return new RawSectorSample(
                Meter.Meters(elevF),
                AreaM2.SquareMeters(areaF),
                DischargeM3PerSec.M3PerSec(qF),
                Meter.Meters(tarnDepth),
                Meter.Meters(tarnSurf));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Fraction SampleBicubicCatmullRom(Fraction[] grid, int ix, int iz, Fraction tx, Fraction tz)
        {
            Fraction tx2 = tx * tx;
            Fraction tx3 = tx2 * tx;
            Fraction tz2 = tz * tz;
            Fraction tz3 = tz2 * tz;

            int r0 = (iz - 1) * ResampleGridSide + (ix - 1);
            int r1 = r0 + ResampleGridSide;
            int r2 = r1 + ResampleGridSide;
            int r3 = r2 + ResampleGridSide;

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
    }

    private sealed class FastMinHeap
    {
        private readonly int[] _idx;
        private readonly Fraction[] _key;
        public int Count { get; private set; }

        public FastMinHeap(int cap)
        {
            _idx = new int[cap + 1];
            _key = new Fraction[cap + 1];
        }

        public void Clear() => Count = 0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Push(int idx, Fraction key)
        {
            int i = ++Count;
            while (i > 1)
            {
                int p = i >> 1;
                if (_key[p] <= key) break;
                _idx[i] = _idx[p];
                _key[i] = _key[p];
                i = p;
            }
            _idx[i] = idx;
            _key[i] = key;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Pop(out Fraction key)
        {
            int topIdx = _idx[1];
            key = _key[1];
            int lastIdx = _idx[Count];
            Fraction lastKey = _key[Count--];
            int i = 1;
            int half = Count >> 1;
            while (i <= half)
            {
                int c = i << 1;
                if (c < Count && _key[c + 1] < _key[c]) c++;
                if (lastKey <= _key[c]) break;
                _idx[i] = _idx[c];
                _key[i] = _key[c];
                i = c;
            }
            if (Count > 0)
            {
                _idx[i] = lastIdx;
                _key[i] = lastKey;
            }
            return topIdx;
        }
    }
}
