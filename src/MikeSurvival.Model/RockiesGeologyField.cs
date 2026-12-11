using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>Static Colorado Front Range geologic and regolith properties at a world (X, Z) point.</summary>
public readonly struct RockiesGeologySample
{
    public Meter BedrockElevMeters { get; }
    public Meter RegolithSoilThicknessMeters { get; }
    public Meter SurfaceElevMeters => BedrockElevMeters + RegolithSoilThicknessMeters;
    public float RockTensileStrengthMpa { get; }
    public Fraction FractureWeaknessFrac { get; }
    public float BedrockErodibilityFactor { get; }
    public Meter BaseGrainD50Meters { get; }
    public Meter EffectiveAslMeters { get; }
    public Fraction SoilCobbleFractionFrac { get; }

    public RockiesGeologySample(
        Meter bedrockElevMeters,
        Meter regolithSoilThicknessMeters,
        float rockTensileStrengthMpa,
        Fraction fractureWeaknessFrac,
        Meter baseGrainD50Meters,
        Meter effectiveAslMeters)
        : this(
            bedrockElevMeters,
            regolithSoilThicknessMeters,
            rockTensileStrengthMpa,
            fractureWeaknessFrac,
            baseGrainD50Meters,
            effectiveAslMeters,
            Fraction.Of(0.42))
    {
    }

    public RockiesGeologySample(
        Meter bedrockElevMeters,
        Meter regolithSoilThicknessMeters,
        float rockTensileStrengthMpa,
        Fraction fractureWeaknessFrac,
        Meter baseGrainD50Meters,
        Meter effectiveAslMeters,
        Fraction soilCobbleFractionFrac)
    {
        BedrockElevMeters = bedrockElevMeters;
        RegolithSoilThicknessMeters = Meter.Max(Meter.Zero, regolithSoilThicknessMeters);
        RockTensileStrengthMpa = Math.Max(0.5f, rockTensileStrengthMpa);
        FractureWeaknessFrac = fractureWeaknessFrac.Limit01();
        BedrockErodibilityFactor = RockiesGeologyField.ComputeBedrockErodibilityFactor(
            RockTensileStrengthMpa,
            FractureWeaknessFrac);
        BaseGrainD50Meters = Meter.Max(Meter.Create(0.001), baseGrainD50Meters);
        EffectiveAslMeters = effectiveAslMeters;
        SoilCobbleFractionFrac = soilCobbleFractionFrac.LimitTo(Fraction.Of(0.08), Fraction.Of(0.92));
    }
}

/// <summary>Deterministic glacial-till or colluvial lag boulder indexed by 64 m world cell.</summary>
public readonly struct GeologyBuriedBoulder
{
    public long Id { get; }
    public Meter XMeters { get; }
    public Meter ZMeters { get; }
    public Meter BaseElevMeters { get; }
    public Meter RadiusMeters { get; }
    public Meter HeightMeters { get; }
    public Meter TopElevMeters => BaseElevMeters + HeightMeters;

    public GeologyBuriedBoulder(
        long id,
        Meter xMeters,
        Meter zMeters,
        Meter baseElevMeters,
        Meter radiusMeters,
        Meter heightMeters)
    {
        Id = id;
        XMeters = xMeters;
        ZMeters = zMeters;
        BaseElevMeters = baseElevMeters;
        RadiusMeters = radiusMeters;
        HeightMeters = heightMeters;
    }
}

/// <summary>
/// Infinite-world deterministic Colorado Front Range geology layer:
/// - Hard crystalline granite dikes (12-15 MPa) vs host biotite gneiss (8-10 MPa) vs
///   Precambrian/Laramide fracture &amp; fault bands (1.5-3.8 MPa)
/// - Sklar &amp; Dietrich (2001, 2004) sigma_T^-2 + Whipple et al. (2000) / Molnar et al. (2007)
///   fracture-plucking bedrock erodibility factor
/// - Aspect- and curvature-aware Gordon Gulch CZO regolith + Pinedale valley till thickness
/// - Cell-indexed deterministic buried boulder catalog queryable across arbitrary bounds
/// </summary>
public sealed class RockiesGeologyField
{
    private const double LithologyCellSpanMeters = 180.0;
    private const double BoulderCellSpanMeters = 64.0;
    private static readonly Fraction LithologyCellSpanFrac = Fraction.Of(180.0);
    private static readonly Fraction TwoPiFrac = Fraction.Of(2.0 * Math.PI);
    private static readonly Fraction PiFrac = Fraction.Of(Math.PI);
    private static readonly Fraction LithologyReachMultFrac = Fraction.Of(3.5);
    private static readonly Fraction HostStrengthBaseMpaFrac = Fraction.Of(9.1);
    private static readonly Fraction HostStrengthAmpMpaFrac = Fraction.Of(0.55);
    private static readonly Fraction BaselineTensileMpaFrac = Fraction.Of(7.0);
    private static readonly Fraction MinTensileMpaFrac = Fraction.Of(1.5);
    private static readonly Fraction MaxTensileMpaFrac = Fraction.Of(15.0);
    private static readonly Fraction MinErodTensileMpaFrac = Fraction.Of(0.5);
    private static readonly Fraction FaultStrengthDropFrac = Fraction.Of(0.78);
    private static readonly Fraction FracturePluckCoeffFrac = Fraction.Of(3.5);
    private static readonly Fraction RibBenchFaultDampFrac = Fraction.Of(0.55);
    private static readonly Fraction BedrockDipCoeffMetersFrac = Fraction.Of(0.24);
    private static readonly Meter AslPassThroughThresholdMeters = Meter.Create(1500.0);
    private static readonly Meter MinLocalElevForAslMeters = Meter.Create(3.0);
    private static readonly Meter MaxLocalElevForAslMeters = Meter.Create(280.0);
    private static readonly Meter ValleyAslMeters = Meter.Create(2820.0);
    private static readonly Meter RidgeAslMeters = Meter.Create(3820.0);
    private static readonly Fraction MaxLocalToAslScaleFrac = Fraction.Of(1.4);

    private static readonly Meter TrueRockiesValleyLowAslMeters = Meter.Create(2780.0);
    private static readonly Meter TrueRockiesAlluvialHighAslMeters = Meter.Create(3060.0);
    private static readonly Meter TrueRockiesValleyHighAslMeters = Meter.Create(3140.0);
    private static readonly Meter TrueRockiesAlpineLowAslMeters = Meter.Create(3250.0);
    private static readonly Meter TrueRockiesAlpineHighAslMeters = Meter.Create(3650.0);

    private readonly Func<Meter, Meter, Meter>? _sampleElevMeters;
    private readonly Meter? _valleyDatumAslMeters;
    private readonly double _phaseA;
    private readonly double _phaseB;
    private readonly double _phaseC;
    private readonly Fraction _phaseAFrac;
    private readonly Fraction _phaseBFrac;
    private readonly Fraction _phaseCFrac;

    public int Seed { get; }
    public Meter? ValleyDatumAslMeters => _valleyDatumAslMeters;

    public RockiesGeologyField(
        int seed = 20260412,
        Func<Meter, Meter, Meter>? sampleElevationMeters = null,
        Meter? valleyDatumAslMeters = null)
    {
        Seed = seed;
        _sampleElevMeters = sampleElevationMeters;
        _valleyDatumAslMeters = valleyDatumAslMeters;
        _phaseAFrac = ModelMath.HashUnit(seed, 101) * TwoPiFrac;
        _phaseBFrac = ModelMath.HashUnit(seed, 203) * TwoPiFrac;
        _phaseCFrac = ModelMath.HashUnit(seed, 307) * TwoPiFrac;
        _phaseA = ModelMath.HashUnit(seed, 101).ToDisplayDouble() * 2.0 * Math.PI;
        _phaseB = ModelMath.HashUnit(seed, 203).ToDisplayDouble() * 2.0 * Math.PI;
        _phaseC = ModelMath.HashUnit(seed, 307).ToDisplayDouble() * 2.0 * Math.PI;
    }

    /// <summary>
    /// Computes dimensionless bedrock erodibility anchored to Sklar &amp; Dietrich (2004)
    /// 7.0 MPa baseline (sigma_T^-2 scaling) and Whipple et al. (2000) / Molnar et al. (2007)
    /// fracture-plucking enhancement.
    /// </summary>
    public static float ComputeBedrockErodibilityFactor(
        float rockTensileStrengthMpa,
        Fraction fractureWeaknessFrac)
    {
        double clampedStrengthMpa = Math.Max(0.5, rockTensileStrengthMpa);
        double clampedFractureFrac = Math.Clamp(fractureWeaknessFrac.ToDisplayDouble(), 0.0, 1.0);
        double ratio = 7.0 / clampedStrengthMpa;
        return (float)(ratio * ratio * (1.0 + 3.5 * clampedFractureFrac));
    }

    /// <summary>
    /// Returns true when surrounding bed erosion lowers the surface below
    /// <c>TopElevMeters - min(0.10 m, 0.35 * HeightMeters)</c> so small cobbles uncover
    /// proportionally faster than large glacial erratics.
    /// </summary>
    public static bool ShouldExhume(GeologyBuriedBoulder boulder, Meter currentBedElevMeters)
    {
        Meter thresh = Meter.Min(Meter.Create(0.10), boulder.HeightMeters * Fraction.Of(0.35));
        return currentBedElevMeters < boulder.TopElevMeters - thresh;
    }

    public RockiesGeologySample SampleAt(Meter xMeters, Meter zMeters)
        => SampleAtCore(xMeters, zMeters, _sampleElevMeters);

    internal RockiesGeologySample SampleAtRaw(
        Meter xMeters,
        Meter zMeters,
        Func<Meter, Meter, Meter> elevSampler)
        => SampleAtCore(xMeters, zMeters, elevSampler);

    internal readonly struct LithologyRibSegment
    {
        public readonly Fraction Ax;
        public readonly Fraction Az;
        public readonly Fraction Abx;
        public readonly Fraction Abz;
        public readonly Fraction InvAbLenSq;
        public readonly Fraction Nx;
        public readonly Fraction Nz;
        public readonly Fraction InvHalfW;
        public readonly Fraction PeakBoostMpa;
        public readonly Fraction BenchMeters;
        public readonly Fraction CurveAmp;
        public readonly Fraction CurvePhase;
        public readonly Fraction MinX;
        public readonly Fraction MaxX;
        public readonly Fraction MinZ;
        public readonly Fraction MaxZ;

        public LithologyRibSegment(
            Fraction ax, Fraction az, Fraction bx, Fraction bz,
            Fraction halfW, Fraction peakBoostMpa, Fraction benchMeters,
            Fraction curveAmp, Fraction curvePhase)
        {
            Ax = ax;
            Az = az;
            Abx = bx - ax;
            Abz = bz - az;
            Fraction abLenSq = Abx * Abx + Abz * Abz;
            if (abLenSq > Fraction.Of(1e-12))
            {
                InvAbLenSq = Fraction.One / abLenSq;
                Fraction invLen = Fraction.One / abLenSq.Sqrt();
                Nx = -Abz * invLen;
                Nz = Abx * invLen;
            }
            else
            {
                InvAbLenSq = Fraction.Zero;
                Nx = Fraction.Zero;
                Nz = Fraction.Zero;
            }
            InvHalfW = Fraction.One / halfW;
            PeakBoostMpa = peakBoostMpa;
            BenchMeters = benchMeters;
            CurveAmp = curveAmp;
            CurvePhase = curvePhase;
            Fraction pad = halfW * LithologyReachMultFrac + curveAmp.Abs();
            MinX = Fraction.Min(ax, bx) - pad;
            MaxX = Fraction.Max(ax, bx) + pad;
            MinZ = Fraction.Min(az, bz) - pad;
            MaxZ = Fraction.Max(az, bz) + pad;
        }
    }

    internal readonly struct LithologyFaultSegment
    {
        public readonly Fraction Ax;
        public readonly Fraction Az;
        public readonly Fraction Abx;
        public readonly Fraction Abz;
        public readonly Fraction InvAbLenSq;
        public readonly Fraction Nx;
        public readonly Fraction Nz;
        public readonly Fraction InvHalfW;
        public readonly Fraction PeakWeak;
        public readonly Fraction WanderAmp;
        public readonly Fraction WanderPhase;
        public readonly Fraction MinX;
        public readonly Fraction MaxX;
        public readonly Fraction MinZ;
        public readonly Fraction MaxZ;

        public LithologyFaultSegment(
            Fraction ax, Fraction az, Fraction bx, Fraction bz,
            Fraction halfW, Fraction peakWeak, Fraction wanderAmp, Fraction wanderPhase)
        {
            Ax = ax;
            Az = az;
            Abx = bx - ax;
            Abz = bz - az;
            Fraction abLenSq = Abx * Abx + Abz * Abz;
            if (abLenSq > Fraction.Of(1e-12))
            {
                InvAbLenSq = Fraction.One / abLenSq;
                Fraction invLen = Fraction.One / abLenSq.Sqrt();
                Nx = -Abz * invLen;
                Nz = Abx * invLen;
            }
            else
            {
                InvAbLenSq = Fraction.Zero;
                Nx = Fraction.Zero;
                Nz = Fraction.Zero;
            }
            InvHalfW = Fraction.One / halfW;
            PeakWeak = peakWeak;
            WanderAmp = wanderAmp;
            WanderPhase = wanderPhase;
            Fraction pad = halfW * LithologyReachMultFrac + wanderAmp.Abs();
            MinX = Fraction.Min(ax, bx) - pad;
            MaxX = Fraction.Max(ax, bx) + pad;
            MinZ = Fraction.Min(az, bz) - pad;
            MaxZ = Fraction.Max(az, bz) + pad;
        }
    }

    internal sealed class TileLithologyContext
    {
        public readonly LithologyRibSegment[] Ribs;
        public readonly LithologyFaultSegment[] Faults;

        public TileLithologyContext(LithologyRibSegment[] ribs, LithologyFaultSegment[] faults)
        {
            Ribs = ribs;
            Faults = faults;
        }
    }

    internal TileLithologyContext CreateTileLithologyContext(
        Meter minXMeters,
        Meter minZMeters,
        Meter maxXMeters,
        Meter maxZMeters)
    {
        Fraction minX = minXMeters.Meters();
        Fraction minZ = minZMeters.Meters();
        Fraction maxX = maxXMeters.Meters();
        Fraction maxZ = maxZMeters.Meters();

        int minCx = (minX / LithologyCellSpanFrac).FloorToInt() - 1;
        int maxCx = (maxX / LithologyCellSpanFrac).FloorToInt() + 1;
        int minCz = (minZ / LithologyCellSpanFrac).FloorToInt() - 1;
        int maxCz = (maxZ / LithologyCellSpanFrac).FloorToInt() + 1;

        var ribs = new List<LithologyRibSegment>(8);
        var faults = new List<LithologyFaultSegment>(8);

        for (int cz = minCz; cz <= maxCz; cz++)
        {
            Fraction oz = LithologyCellSpanFrac * Fraction.Of(cz);
            for (int cx = minCx; cx <= maxCx; cx++)
            {
                Fraction ox = LithologyCellSpanFrac * Fraction.Of(cx);

                if (HashCellUnitFrac(Seed, cx, cz, 11) < Fraction.Of(0.72))
                {
                    Fraction ax = ox + LithologyCellSpanFrac * HashCellUnitFrac(Seed, cx, cz, 12);
                    Fraction az = oz + LithologyCellSpanFrac * (Fraction.Of(0.05) + Fraction.Of(0.25) * HashCellUnitFrac(Seed, cx, cz, 13));
                    Fraction bx = ox + LithologyCellSpanFrac * HashCellUnitFrac(Seed, cx, cz, 14);
                    Fraction bz = oz + LithologyCellSpanFrac * (Fraction.Of(0.70) + Fraction.Of(0.25) * HashCellUnitFrac(Seed, cx, cz, 15));
                    Fraction halfW = Fraction.Of(10.0) + Fraction.Of(6.0) * HashCellUnitFrac(Seed, cx, cz, 16);
                    Fraction peakMpa = Fraction.Of(12.8) + Fraction.Of(2.0) * HashCellUnitFrac(Seed, cx, cz, 17);
                    Fraction benchM = Fraction.Of(0.45) + Fraction.Of(0.35) * HashCellUnitFrac(Seed, cx, cz, 18);
                    Fraction curveAmp = Fraction.Of(8.0) * (HashCellUnitFrac(Seed, cx, cz, 19) - Fraction.Of(0.5));
                    Fraction curvePhase = PiFrac * HashCellUnitFrac(Seed, cx, cz, 20);

                    var seg = new LithologyRibSegment(
                        ax, az, bx, bz, halfW, peakMpa - HostStrengthBaseMpaFrac, benchM, curveAmp, curvePhase);
                    if (seg.MaxX >= minX && seg.MinX <= maxX && seg.MaxZ >= minZ && seg.MinZ <= maxZ)
                        ribs.Add(seg);
                }

                if (HashCellUnitFrac(Seed, cx, cz, 31) < Fraction.Of(0.65))
                {
                    Fraction ax = ox + LithologyCellSpanFrac * (Fraction.Of(0.05) + Fraction.Of(0.25) * HashCellUnitFrac(Seed, cx, cz, 32));
                    Fraction az = oz + LithologyCellSpanFrac * HashCellUnitFrac(Seed, cx, cz, 33);
                    Fraction bx = ox + LithologyCellSpanFrac * (Fraction.Of(0.70) + Fraction.Of(0.25) * HashCellUnitFrac(Seed, cx, cz, 34));
                    Fraction bz = oz + LithologyCellSpanFrac * HashCellUnitFrac(Seed, cx, cz, 35);
                    Fraction halfW = Fraction.Of(8.5) + Fraction.Of(5.5) * HashCellUnitFrac(Seed, cx, cz, 36);
                    Fraction peakWeak = Fraction.Of(0.87) + Fraction.Of(0.08) * HashCellUnitFrac(Seed, cx, cz, 37);
                    Fraction wanderAmp = Fraction.Of(7.0) * (HashCellUnitFrac(Seed, cx, cz, 38) - Fraction.Of(0.5));
                    Fraction wanderPhase = TwoPiFrac * HashCellUnitFrac(Seed, cx, cz, 39);

                    var seg = new LithologyFaultSegment(
                        ax, az, bx, bz, halfW, peakWeak, wanderAmp, wanderPhase);
                    if (seg.MaxX >= minX && seg.MinX <= maxX && seg.MaxZ >= minZ && seg.MinZ <= maxZ)
                        faults.Add(seg);
                }
            }
        }

        return new TileLithologyContext(
            ribs.Count == 0 ? Array.Empty<LithologyRibSegment>() : ribs.ToArray(),
            faults.Count == 0 ? Array.Empty<LithologyFaultSegment>() : faults.ToArray());
    }

    internal void SampleTileGeologyFast(
        TileLithologyContext ctx,
        Meter xMeters,
        Meter zMeters,
        Meter centerSurfaceMeters,
        Fraction slopeMagFrac,
        Fraction laplacianPerMeterFrac,
        Fraction northnessFrac,
        out Meter effectiveAslMeters,
        out Meter regolithSoilThicknessMeters,
        out Meter ribBenchMeters,
        out Meter bedrockDipMeters,
        out Meter baseGrainD50Meters,
        out Fraction bedrockErodibilityFactorFrac,
        out Fraction fractureWeaknessFrac,
        out Fraction tillWeightFrac)
    {
        Fraction x = xMeters.Meters();
        Fraction z = zMeters.Meters();

        Fraction maxRibMask = Fraction.Zero;
        Fraction peakRibBoost = Fraction.Zero;
        Fraction totalBench = Fraction.Zero;
        LithologyRibSegment[] ribs = ctx.Ribs;
        for (int i = 0; i < ribs.Length; i++)
        {
            ref readonly LithologyRibSegment seg = ref ribs[i];
            if (x < seg.MinX || x > seg.MaxX || z < seg.MinZ || z > seg.MaxZ)
                continue;
            Fraction dist = DistanceToCurvedSegmentFrac(
                x, z, seg.Ax, seg.Az, seg.Abx, seg.Abz, seg.InvAbLenSq, seg.Nx, seg.Nz, seg.CurveAmp, seg.CurvePhase);
            Fraction ratio = dist * seg.InvHalfW;
            Fraction mask = (-(ratio * ratio)).Exp();
            if (mask > maxRibMask)
            {
                maxRibMask = mask;
                peakRibBoost = seg.PeakBoostMpa * mask;
            }
            totalBench = totalBench + seg.BenchMeters * mask;
        }

        Fraction maxFracture = Fraction.Zero;
        Fraction combinedFracture = Fraction.Zero;
        LithologyFaultSegment[] faults = ctx.Faults;
        for (int i = 0; i < faults.Length; i++)
        {
            ref readonly LithologyFaultSegment seg = ref faults[i];
            if (x < seg.MinX || x > seg.MaxX || z < seg.MinZ || z > seg.MaxZ)
                continue;
            Fraction dist = DistanceToCurvedSegmentFrac(
                x, z, seg.Ax, seg.Az, seg.Abx, seg.Abz, seg.InvAbLenSq, seg.Nx, seg.Nz, seg.WanderAmp, seg.WanderPhase);
            Fraction ratio = dist * seg.InvHalfW;
            Fraction intensity = seg.PeakWeak * (-(ratio * ratio)).Exp();
            if (intensity > maxFracture)
                maxFracture = intensity;
            combinedFracture = combinedFracture + intensity * (Fraction.One - combinedFracture);
        }

        Fraction fractureIntensity = Fraction.Max(maxFracture, combinedFracture).Limit01();
        ribBenchMeters = Meter.Meters(totalBench * (Fraction.One - RibBenchFaultDampFrac * maxFracture));
        bedrockDipMeters = Meter.Meters(BedrockDipCoeffMetersFrac * fractureIntensity);

        Fraction hostStrengthMpa = HostStrengthBaseMpaFrac
            + HostStrengthAmpMpaFrac * (Fraction.Of(0.018) * x + _phaseAFrac).Sin() * (Fraction.Of(0.016) * z + _phaseBFrac).Cos();
        Fraction intactStrengthMpa = hostStrengthMpa + peakRibBoost;
        Fraction tensileMpa = (intactStrengthMpa * (Fraction.One - FaultStrengthDropFrac * fractureIntensity))
            .LimitTo(MinTensileMpaFrac, MaxTensileMpaFrac);

        Fraction baseJointing = Fraction.Of(0.04)
            + Fraction.Of(0.05) * (Fraction.Of(0.5) + Fraction.Of(0.5) * (Fraction.Of(0.025) * x + Fraction.Of(0.021) * z + _phaseCFrac).Sin());
        fractureWeaknessFrac = (baseJointing + fractureIntensity * (Fraction.One - baseJointing)).Limit01();

        Fraction erodRatio = BaselineTensileMpaFrac / Fraction.Max(MinErodTensileMpaFrac, tensileMpa);
        bedrockErodibilityFactorFrac = erodRatio * erodRatio * (Fraction.One + FracturePluckCoeffFrac * fractureWeaknessFrac);

        effectiveAslMeters = SampleEffectiveAslMeters(centerSurfaceMeters);
        regolithSoilThicknessMeters = ComputeRegolithThicknessMeters(
            x, z, centerSurfaceMeters, effectiveAslMeters,
            slopeMagFrac, laplacianPerMeterFrac, northnessFrac, fractureWeaknessFrac,
            out tillWeightFrac);
        baseGrainD50Meters = ComputeBaseGrainD50Meters(
            centerSurfaceMeters, effectiveAslMeters, slopeMagFrac, peakRibBoost, tillWeightFrac);
    }

    private static Fraction DistanceToCurvedSegmentFrac(
        Fraction px,
        Fraction pz,
        Fraction ax,
        Fraction az,
        Fraction abx,
        Fraction abz,
        Fraction invAbLenSq,
        Fraction nx,
        Fraction nz,
        Fraction curveAmp,
        Fraction curvePhase)
    {
        if (invAbLenSq <= Fraction.Zero)
        {
            Fraction dx0 = px - ax;
            Fraction dz0 = pz - az;
            return (dx0 * dx0 + dz0 * dz0).Sqrt();
        }

        Fraction apx = px - ax;
        Fraction apz = pz - az;
        Fraction t = ((apx * abx + apz * abz) * invAbLenSq).Limit01();
        Fraction piT = PiFrac * t;
        Fraction offset = curveAmp * (piT + curvePhase).Sin() * piT.Sin();
        Fraction cx = ax + t * abx + offset * nx;
        Fraction cz = az + t * abz + offset * nz;
        Fraction dx = px - cx;
        Fraction dz = pz - cz;
        return (dx * dx + dz * dz).Sqrt();
    }

    private static Fraction HashCellUnitFrac(int seed, int cx, int cz, int salt)
    {
        unchecked
        {
            ulong z = (ulong)(uint)seed * 0x9E3779B97F4A7C15UL
                    ^ (ulong)(uint)cx * 0xBF58476D1CE4E5B9UL
                    ^ (ulong)(uint)cz * 0x94D049BB133111EBUL
                    ^ (ulong)(uint)salt * 0xD1B54A32D192ED03UL;
            return Fraction.Of(ModelMath.SplitMix64(z) >> 11) * Fraction.Of(1.0 / (1UL << 53));
        }
    }

    internal RockiesGeologySample SampleAtPrecomputedSurface(
        Meter xMeters,
        Meter zMeters,
        Meter centerSurfaceMeters,
        Fraction slopeMagFrac,
        Fraction laplacianPerMeterFrac,
        Fraction northnessFrac)
        => SampleAtWithSurface(
            xMeters.Meters().ToDisplayDouble(),
            zMeters.Meters().ToDisplayDouble(),
            centerSurfaceMeters.Meters().ToDisplayDouble(),
            slopeMagFrac.ToDisplayDouble(),
            laplacianPerMeterFrac.ToDisplayDouble(),
            northnessFrac.ToDisplayDouble());

    private RockiesGeologySample SampleAtCore(
        Meter xMeters,
        Meter zMeters,
        Func<Meter, Meter, Meter>? elevSampler)
    {
        double x = xMeters.Meters().ToDisplayDouble();
        double z = zMeters.Meters().ToDisplayDouble();

        double centerSurface = SampleElevationDouble(x, z, elevSampler);

        // Central finite differences on terrain surface for slope, aspect (-Z is North), and curvature.
        const double eps = 1.0;
        double elevXMinus = SampleElevationDouble(x - eps, z, elevSampler);
        double elevXPlus = SampleElevationDouble(x + eps, z, elevSampler);
        double elevZMinus = SampleElevationDouble(x, z - eps, elevSampler);
        double elevZPlus = SampleElevationDouble(x, z + eps, elevSampler);

        double dx = (elevXPlus - elevXMinus) / (2.0 * eps);
        double dz = (elevZPlus - elevZMinus) / (2.0 * eps);
        double slopeMag = Math.Sqrt(dx * dx + dz * dz);

        double d2x = (elevXPlus + elevXMinus - 2.0 * centerSurface) / (eps * eps);
        double d2z = (elevZPlus + elevZMinus - 2.0 * centerSurface) / (eps * eps);
        double laplacian = d2x + d2z;

        // -Z is North: positive dz means slope descends toward North (-Z).
        double northness = dz / Math.Sqrt(dx * dx + dz * dz + 0.04);

        return SampleAtWithSurface(x, z, centerSurface, slopeMag, laplacian, northness);
    }

    private RockiesGeologySample SampleAtWithSurface(
        double x,
        double z,
        double centerSurface,
        double slopeMag,
        double laplacian,
        double northness)
    {
        EvaluateLithology(
            x,
            z,
            out double ribStrengthBoostMpa,
            out double ribBenchMeters,
            out double fractureIntensity,
            out double bedrockDipMeters);

        // Host biotite gneiss (~8.6-9.8 MPa) + hard granite dikes (12.0-14.8 MPa), weakened across faults.
        double hostStrengthMpa = 9.1 + 0.55 * Math.Sin(0.018 * x + _phaseA) * Math.Cos(0.016 * z + _phaseB);
        double intactStrengthMpa = hostStrengthMpa + ribStrengthBoostMpa;
        double rockTensileStrengthMpa = Math.Clamp(intactStrengthMpa * (1.0 - 0.78 * fractureIntensity), 1.5, 15.0);

        double baseJointingFrac = 0.04 + 0.05 * (0.5 + 0.5 * Math.Sin(0.025 * x + 0.021 * z + _phaseC));
        double fractureWeaknessFrac = Math.Clamp(baseJointingFrac + fractureIntensity * (1.0 - baseJointingFrac), 0.0, 1.0);

        Meter centerSurfaceM = Meter.Create(centerSurface);
        Meter effectiveAsl = SampleEffectiveAslMeters(centerSurfaceM);
        Fraction xF = Fraction.Of(x);
        Fraction zF = Fraction.Of(z);
        Fraction slopeF = Fraction.Of(slopeMag);
        Fraction lapF = Fraction.Of(laplacian);
        Fraction northF = Fraction.Of(northness);
        Fraction fracWeakF = Fraction.Of(fractureWeaknessFrac);

        Meter soilThicknessM = ComputeRegolithThicknessMeters(
            xF,
            zF,
            centerSurfaceM,
            effectiveAsl,
            slopeF,
            lapF,
            northF,
            fracWeakF,
            out Fraction tillWeightF);

        Meter baseGrainD50M = ComputeBaseGrainD50Meters(
            centerSurfaceM,
            effectiveAsl,
            slopeF,
            Fraction.Of(ribStrengthBoostMpa),
            tillWeightF);

        // Underlying bedrock datum reflects lithologic ribs and fault notches cleanly, without overshooting ground surface.
        Meter ribBenchM = Meter.Create(ribBenchMeters);
        Meter bedrockDipM = Meter.Create(bedrockDipMeters);
        Meter minBedrockM = Meter.Create(0.2);
        Meter maxBedrockElev = Meter.Max(minBedrockM, centerSurfaceM - soilThicknessM);
        Meter bedrockElev = (centerSurfaceM - soilThicknessM + ribBenchM * Fraction.Of(0.35) - bedrockDipM * Fraction.Of(0.25))
            .LimitTo(minBedrockM, maxBedrockElev);
        Fraction soilCobbleFrac = ComputeSoilCobbleFractionFrac(
            Meter.Create(x),
            Meter.Create(z),
            centerSurfaceM,
            effectiveAsl,
            slopeF,
            lapF,
            soilThicknessM.Meters(),
            Fraction.Of(ribStrengthBoostMpa),
            fracWeakF,
            tillWeightF);

        return new RockiesGeologySample(
            bedrockElevMeters: bedrockElev,
            regolithSoilThicknessMeters: soilThicknessM,
            rockTensileStrengthMpa: (float)rockTensileStrengthMpa,
            fractureWeaknessFrac: fracWeakF,
            baseGrainD50Meters: baseGrainD50M,
            effectiveAslMeters: effectiveAsl,
            soilCobbleFractionFrac: soilCobbleFrac);
    }

    public Meter SampleEffectiveAslMeters(Meter localElevMeters)
    {
        if (_valleyDatumAslMeters is { } datum)
            return datum + localElevMeters;
        return MapLocalOrAslElevationMeters(localElevMeters);
    }

    internal static Meter MapLocalOrAslElevationMeters(Meter elevMeters)
    {
        if (elevMeters >= AslPassThroughThresholdMeters)
            return elevMeters;

        Fraction frac = ((elevMeters - MinLocalElevForAslMeters) / (MaxLocalElevForAslMeters - MinLocalElevForAslMeters))
            .LimitTo(Fraction.Zero, MaxLocalToAslScaleFrac);
        return ValleyAslMeters + (RidgeAslMeters - ValleyAslMeters) * frac;
    }

    /// <summary>
    /// Deterministically populates <paramref name="destination"/> with all buried glacial-till and
    /// colluvial lag boulders whose circular footprint intersects [minXMeters, maxXMeters] x [minZMeters, maxZMeters].
    /// </summary>
    public void CollectBuriedBouldersInBounds(
        Meter minXMeters,
        Meter minZMeters,
        Meter maxXMeters,
        Meter maxZMeters,
        List<GeologyBuriedBoulder> destination)
        => CollectBuriedBouldersInBounds(minXMeters, minZMeters, maxXMeters, maxZMeters, destination, surfaceElevationSampler: null);

    /// <summary>
    /// Deterministically populates <paramref name="destination"/> with all buried glacial-till and
    /// colluvial lag boulders whose circular footprint intersects [minXMeters, maxXMeters] x [minZMeters, maxZMeters],
    /// optionally anchoring overburden depth to an explicit pre-carve <paramref name="surfaceElevationSampler"/>.
    /// </summary>
    public void CollectBuriedBouldersInBounds(
        Meter minXMeters,
        Meter minZMeters,
        Meter maxXMeters,
        Meter maxZMeters,
        List<GeologyBuriedBoulder> destination,
        Func<Meter, Meter, Meter>? surfaceElevationSampler)
    {
        if (destination is null)
            throw new ArgumentNullException(nameof(destination));

        double minX = minXMeters.Meters().ToDisplayDouble();
        double minZ = minZMeters.Meters().ToDisplayDouble();
        double maxX = maxXMeters.Meters().ToDisplayDouble();
        double maxZ = maxZMeters.Meters().ToDisplayDouble();
        if (maxX < minX || maxZ < minZ)
            return;

        const double maxRadiusMargin = 2.4;
        int minCx = (int)Math.Floor((minX - maxRadiusMargin) / BoulderCellSpanMeters);
        int maxCx = (int)Math.Floor((maxX + maxRadiusMargin) / BoulderCellSpanMeters);
        int minCz = (int)Math.Floor((minZ - maxRadiusMargin) / BoulderCellSpanMeters);
        int maxCz = (int)Math.Floor((maxZ + maxRadiusMargin) / BoulderCellSpanMeters);

        var cellBoulders = new List<GeologyBuriedBoulder>(64);
        for (int cz = minCz; cz <= maxCz; cz++)
        {
            for (int cx = minCx; cx <= maxCx; cx++)
            {
                cellBoulders.Clear();
                GenerateCellBoulders(cx, cz, cellBoulders, surfaceElevationSampler);
                for (int i = 0; i < cellBoulders.Count; i++)
                {
                    GeologyBuriedBoulder b = cellBoulders[i];
                    double bx = b.XMeters.Meters().ToDisplayDouble();
                    double bz = b.ZMeters.Meters().ToDisplayDouble();
                    double r = b.RadiusMeters.Meters().ToDisplayDouble();
                    if (bx + r >= minX && bx - r <= maxX && bz + r >= minZ && bz - r <= maxZ)
                        destination.Add(b);
                }
            }
        }
    }

    private void GenerateCellBoulders(
        int cx,
        int cz,
        List<GeologyBuriedBoulder> cellBoulders,
        Func<Meter, Meter, Meter>? surfaceElevationSampler)
    {
        double originX = cx * BoulderCellSpanMeters;
        double originZ = cz * BoulderCellSpanMeters;

        ulong rngState = SeedCellState(Seed, cx, cz);
        long baseId = EncodeCellBaseId(cx, cz);

        // Power-law Rockies glacial-till / colluvial clast size spectrum (~48-60 per 64x64 m cell):
        // ~4% rare huge glacial erratics (0-2), ~16% lag boulders, ~25% medium creek stones, ~55% cobbles.
        int targetBuriedCount = 48 + (int)Math.Floor(NextRange(ref rngState, 0.0, 1.0) * 13.0);
        int attempts = 0;
        int localIndex = 0;

        while (cellBoulders.Count < targetBuriedCount && attempts < 420)
        {
            attempts++;

            double tierRoll = NextRange(ref rngState, 0.0, 1.0);
            double minRadiusM;
            double maxRadiusM;
            double minHeightM;
            double maxHeightCapM;
            double minSoilM;
            double overlapMarginM;

            if (tierRoll < 0.04)
            {
                // Rare huge glacial erratics (~4%, 0-2 per cell)
                minRadiusM = 1.15;
                maxRadiusM = 2.05;
                minHeightM = 1.00;
                maxHeightCapM = 1.95;
                minSoilM = 1.15;
                overlapMarginM = 0.75;
            }
            else if (tierRoll < 0.20)
            {
                // Classic lag boulders (~16%)
                minRadiusM = 0.45;
                maxRadiusM = 1.15;
                minHeightM = 0.38;
                maxHeightCapM = 1.00;
                minSoilM = 0.55;
                overlapMarginM = 0.45;
            }
            else if (tierRoll < 0.45)
            {
                // Medium creek rocks / fieldstones (~25%)
                minRadiusM = 0.22;
                maxRadiusM = 0.45;
                minHeightM = 0.20;
                maxHeightCapM = 0.42;
                minSoilM = 0.35;
                overlapMarginM = 0.18;
            }
            else
            {
                // Cobbles & small stones (~55%)
                minRadiusM = 0.08;
                maxRadiusM = 0.22;
                minHeightM = 0.06;
                maxHeightCapM = 0.20;
                minSoilM = 0.22;
                overlapMarginM = 0.08;
            }

            // Right-skewed power-law draw inside the tier band so smaller clasts remain more frequent than larger ones.
            double uSize = NextRange(ref rngState, 0.0, 1.0);
            double radiusM = minRadiusM + (maxRadiusM - minRadiusM) * (uSize * uSize);
            double insetM = Math.Max(0.4, radiusM + 0.35);
            double bx = NextRange(ref rngState, originX + insetM, originX + BoulderCellSpanMeters - insetM);
            double bz = NextRange(ref rngState, originZ + insetM, originZ + BoulderCellSpanMeters - insetM);

            RockiesGeologySample ground = surfaceElevationSampler != null
                ? SampleAtRaw(Meter.Create(bx), Meter.Create(bz), surfaceElevationSampler)
                : SampleAt(Meter.Create(bx), Meter.Create(bz));
            double soilM = ground.RegolithSoilThicknessMeters.Meters().ToDisplayDouble();
            if (soilM < minSoilM)
                continue;

            if (HasLocalOverlap(cellBoulders, bx, bz, radiusM, overlapMarginM))
                continue;

            double maxHeight = Math.Min(maxHeightCapM, soilM - 0.06);
            if (maxHeight < minHeightM)
                continue;

            double heightM = NextRange(ref rngState, minHeightM, maxHeight);
            double minBurial = Math.Min(0.06, Math.Max(0.02, heightM * 0.25));
            double maxBurial = Math.Min(0.85, soilM - heightM - 0.01);
            if (maxBurial < minBurial)
                continue;

            double burialDepth = NextRange(ref rngState, minBurial, maxBurial);
            double surfaceM = ground.SurfaceElevMeters.Meters().ToDisplayDouble();
            double bedrockM = ground.BedrockElevMeters.Meters().ToDisplayDouble();
            double topElev = surfaceM - burialDepth;
            double baseElev = topElev - heightM;
            if (baseElev < bedrockM + 0.01)
                continue;

            localIndex++;
            cellBoulders.Add(new GeologyBuriedBoulder(
                id: baseId + localIndex,
                xMeters: Meter.Create(bx),
                zMeters: Meter.Create(bz),
                baseElevMeters: Meter.Create(baseElev),
                radiusMeters: Meter.Create(radiusM),
                heightMeters: Meter.Create(heightM)));
        }
    }

    private static bool HasLocalOverlap(
        List<GeologyBuriedBoulder> existing,
        double xMeters,
        double zMeters,
        double radiusMeters,
        double marginMeters)
    {
        for (int i = 0; i < existing.Count; i++)
        {
            GeologyBuriedBoulder other = existing[i];
            double dx = xMeters - other.XMeters.Meters().ToDisplayDouble();
            double dz = zMeters - other.ZMeters.Meters().ToDisplayDouble();
            double minDist = radiusMeters + other.RadiusMeters.Meters().ToDisplayDouble() + marginMeters;
            if (dx * dx + dz * dz < minDist * minDist)
                return true;
        }
        return false;
    }

    private double SampleElevationDouble(double xMeters, double zMeters, Func<Meter, Meter, Meter>? elevSampler)
    {
        if (elevSampler != null)
            return elevSampler(Meter.Create(xMeters), Meter.Create(zMeters)).Meters().ToDisplayDouble();

        // Fallback infinite glacial valley-and-ridge relief for standalone geology queries.
        double valleyWave = 42.0 * (1.0 - Math.Cos(zMeters * (2.0 * Math.PI / 520.0) + _phaseA * 0.25));
        double ridgeWave = 24.0 * Math.Sin(xMeters * (2.0 * Math.PI / 640.0) + _phaseB * 0.35);
        double undulation = 3.5 * Math.Sin(0.022 * xMeters + _phaseA) * Math.Cos(0.019 * zMeters + _phaseC);
        return 6.0 + valleyWave + ridgeWave + undulation;
    }

    private void EvaluateLithology(
        double xMeters,
        double zMeters,
        out double ribStrengthBoostMpa,
        out double ribBenchMeters,
        out double fractureIntensity,
        out double bedrockDipMeters)
    {
        int cx0 = (int)Math.Floor(xMeters / LithologyCellSpanMeters);
        int cz0 = (int)Math.Floor(zMeters / LithologyCellSpanMeters);

        double maxRibMask = 0.0;
        double peakRibBoost = 0.0;
        double totalBench = 0.0;
        double maxFracture = 0.0;
        double combinedFracture = 0.0;

        for (int dz = -1; dz <= 1; dz++)
        {
            int cz = cz0 + dz;
            for (int dx = -1; dx <= 1; dx++)
            {
                int cx = cx0 + dx;
                double ox = cx * LithologyCellSpanMeters;
                double oz = cz * LithologyCellSpanMeters;

                // Granite dike rib per lithology cell (~72% occurrence).
                double hRib = HashCellUnit(Seed, cx, cz, 11);
                if (hRib < 0.72)
                {
                    double ax = ox + LithologyCellSpanMeters * HashCellUnit(Seed, cx, cz, 12);
                    double az = oz + LithologyCellSpanMeters * (0.05 + 0.25 * HashCellUnit(Seed, cx, cz, 13));
                    double bx = ox + LithologyCellSpanMeters * HashCellUnit(Seed, cx, cz, 14);
                    double bz = oz + LithologyCellSpanMeters * (0.70 + 0.25 * HashCellUnit(Seed, cx, cz, 15));
                    double halfW = 10.0 + 6.0 * HashCellUnit(Seed, cx, cz, 16);
                    double peakMpa = 12.8 + 2.0 * HashCellUnit(Seed, cx, cz, 17);
                    double benchM = 0.45 + 0.35 * HashCellUnit(Seed, cx, cz, 18);
                    double curveAmp = 8.0 * (HashCellUnit(Seed, cx, cz, 19) - 0.5);
                    double curvePhase = Math.PI * HashCellUnit(Seed, cx, cz, 20);

                    double dist = DistanceToCurvedSegment(xMeters, zMeters, ax, az, bx, bz, curveAmp, curvePhase);
                    double ratio = dist / halfW;
                    double mask = Math.Exp(-ratio * ratio);
                    if (mask > maxRibMask)
                    {
                        maxRibMask = mask;
                        peakRibBoost = (peakMpa - 9.1) * mask;
                    }
                    totalBench += benchM * mask;
                }

                // Precambrian/Laramide fault/fracture trace per lithology cell (~65% occurrence).
                double hFault = HashCellUnit(Seed, cx, cz, 31);
                if (hFault < 0.65)
                {
                    double ax = ox + LithologyCellSpanMeters * (0.05 + 0.25 * HashCellUnit(Seed, cx, cz, 32));
                    double az = oz + LithologyCellSpanMeters * HashCellUnit(Seed, cx, cz, 33);
                    double bx = ox + LithologyCellSpanMeters * (0.70 + 0.25 * HashCellUnit(Seed, cx, cz, 34));
                    double bz = oz + LithologyCellSpanMeters * HashCellUnit(Seed, cx, cz, 35);
                    double halfW = 8.5 + 5.5 * HashCellUnit(Seed, cx, cz, 36);
                    double peakWeak = 0.87 + 0.08 * HashCellUnit(Seed, cx, cz, 37);
                    double wanderAmp = 7.0 * (HashCellUnit(Seed, cx, cz, 38) - 0.5);
                    double wanderPhase = 2.0 * Math.PI * HashCellUnit(Seed, cx, cz, 39);

                    double dist = DistanceToCurvedSegment(xMeters, zMeters, ax, az, bx, bz, wanderAmp, wanderPhase);
                    double ratio = dist / halfW;
                    double intensity = peakWeak * Math.Exp(-ratio * ratio);
                    if (intensity > maxFracture)
                        maxFracture = intensity;
                    combinedFracture += intensity * (1.0 - combinedFracture);
                }
            }
        }

        ribStrengthBoostMpa = peakRibBoost;
        ribBenchMeters = totalBench * (1.0 - 0.55 * maxFracture);
        fractureIntensity = Math.Clamp(Math.Max(maxFracture, combinedFracture), 0.0, 1.0);
        bedrockDipMeters = 0.24 * fractureIntensity;
    }

    private Meter ComputeRegolithThicknessMeters(
        Fraction xMeters,
        Fraction zMeters,
        Meter elevMeters,
        Meter effectiveAslMeters,
        Fraction slopeMag,
        Fraction laplacian,
        Fraction northness,
        Fraction fractureWeaknessFrac,
        out Fraction tillWeight)
    {
        // Hillslope regolith calibrated to Gordon Gulch CZO:
        // ~0.3-0.5 m south-facing (northness < 0), ~0.7-1.1 m north-facing (northness > 0).
        Fraction baseHillslope = Fraction.Of(0.66);
        Fraction aspectDelta = Fraction.Of(0.34) * northness;
        Fraction slopeRetention = Fraction.One / (Fraction.One + Fraction.Of(0.55) * slopeMag);
        Fraction curvatureAdjustment = Fraction.Of(-0.18) * (-laplacian * Fraction.Of(2.5)).LimitTo(Fraction.Of(-0.45), Fraction.One);
        Fraction alpineMask = _valleyDatumAslMeters.HasValue
            ? ModelMath.SmoothStep(TrueRockiesAlpineLowAslMeters, TrueRockiesAlpineHighAslMeters, effectiveAslMeters)
            : ModelMath.SmoothStep(Meter.Create(110.0), Meter.Create(210.0), elevMeters);
        Fraction alpineThinning = Fraction.Of(-0.22) * alpineMask;
        Fraction fractureWeathering = Fraction.Of(0.22) * fractureWeaknessFrac;

        Fraction regolithMeters =
            ((baseHillslope + aspectDelta) * slopeRetention +
            curvatureAdjustment +
            alpineThinning +
            fractureWeathering).LimitTo(Fraction.Of(0.18), Fraction.Of(1.25));

        // Pinedale glacial till & lower-valley alluvium in low-gradient valley floors.
        Fraction valleyFloorWeight = Fraction.One - (_valleyDatumAslMeters.HasValue
            ? ModelMath.SmoothStep(TrueRockiesValleyLowAslMeters, TrueRockiesValleyHighAslMeters, effectiveAslMeters)
            : ModelMath.SmoothStep(Meter.Create(8.0), Meter.Create(42.0), elevMeters));
        Fraction slopeRatio = slopeMag / Fraction.Of(0.28);
        Fraction gentleSlopeWeight = (-(slopeRatio * slopeRatio)).Exp();
        tillWeight = valleyFloorWeight * gentleSlopeWeight;

        Fraction tillHummock = Fraction.One
            + Fraction.Of(0.12)
            * (Fraction.Of(0.09) * xMeters + Fraction.Of(_phaseB)).Sin()
            * (Fraction.Of(0.11) * zMeters + Fraction.Of(_phaseC)).Cos();
        Fraction tillMeters = Fraction.Of(1.72) * tillWeight * tillHummock;

        return Meter.Meters((regolithMeters + tillMeters).LimitTo(Fraction.Of(0.18), Fraction.Of(2.80)));
    }

    private Meter ComputeBaseGrainD50Meters(
        Meter elevMeters,
        Meter effectiveAslMeters,
        Fraction slopeMag,
        Fraction ribStrengthBoostMpa,
        Fraction tillWeight)
    {
        Fraction alluvialMask = Fraction.One - (_valleyDatumAslMeters.HasValue
            ? ModelMath.SmoothStep(TrueRockiesValleyLowAslMeters, TrueRockiesAlluvialHighAslMeters, effectiveAslMeters)
            : ModelMath.SmoothStep(Meter.Create(8.0), Meter.Create(32.0), elevMeters));
        Fraction slopeRatio = slopeMag / Fraction.Of(0.22);
        Fraction alluvialFloorWeight = alluvialMask * (-(slopeRatio * slopeRatio)).Exp();
        Fraction rockySlopeWeight = (slopeMag * Fraction.Of(1.15) + (ribStrengthBoostMpa / Fraction.Of(5.0)).Limit01() * Fraction.Of(0.45)).Limit01();
        Fraction coarseMix = (Fraction.Of(0.55) * rockySlopeWeight
            + Fraction.Of(0.35) * (Fraction.One - alluvialFloorWeight)
            + Fraction.Of(0.20) * tillWeight * (Fraction.One - alluvialFloorWeight)).Limit01();
        return Meter.Meters(Fraction.Of(0.005) + Fraction.Of(0.019) * coarseMix);
    }

    private Fraction ComputeSoilCobbleFractionFrac(
        Meter xMeters,
        Meter zMeters,
        Meter elevMeters,
        Meter effectiveAslMeters,
        Fraction slopeMag,
        Fraction laplacian,
        Fraction soilThicknessM,
        Fraction ribStrengthBoostMpa,
        Fraction fractureWeaknessFrac,
        Fraction tillWeight)
    {
        // Deep concave valley meadow alluvium (~0.10-0.22): low elevation, gentle slope, thick fine fill.
        Fraction lowValley = Fraction.One - (_valleyDatumAslMeters.HasValue
            ? ModelMath.SmoothStep(TrueRockiesValleyLowAslMeters, TrueRockiesAlluvialHighAslMeters, effectiveAslMeters)
            : ModelMath.SmoothStep(Meter.Create(8.0), Meter.Create(32.0), elevMeters));
        Fraction slopeRatioFlat = slopeMag / Fraction.Of(0.15);
        Fraction flatSlope = (-(slopeRatioFlat * slopeRatioFlat)).Exp();
        Fraction deepFill = ModelMath.SmoothStep(Fraction.Of(0.85), Fraction.Of(1.85), soilThicknessM);
        Fraction concaveBias = Fraction.Of(0.75)
            + Fraction.Of(0.25) * ModelMath.SmoothStep(Fraction.Of(0.02), Fraction.Of(-0.08), laplacian);
        Fraction alluvialMeadowWeight = (lowValley * flatSlope * deepFill * concaveBias).Limit01();

        // Forested colluvial hillslopes and Pinedale glacial till (~0.35-0.65).
        Fraction colluvialSlope = ModelMath.SmoothStep(Fraction.Of(0.10), Fraction.Of(0.46), slopeMag);
        Fraction moraineTillWeight = tillWeight * (Fraction.One - alluvialMeadowWeight);

        // Talus aprons, granite dike exposures, and thin alpine ridge soils (~0.65-0.90).
        Fraction talusSlope = ModelMath.SmoothStep(Fraction.Of(0.45), Fraction.Of(0.85), slopeMag);
        Fraction thinRegolith = Fraction.One - ModelMath.SmoothStep(Fraction.Of(0.20), Fraction.Of(0.75), soilThicknessM);
        Fraction alpineZone = _valleyDatumAslMeters.HasValue
            ? ModelMath.SmoothStep(TrueRockiesAlpineLowAslMeters, TrueRockiesAlpineHighAslMeters, effectiveAslMeters)
            : ModelMath.SmoothStep(Fraction.Of(105.0), Fraction.Of(185.0), elevMeters.Meters());
        Fraction ribExposure = (ribStrengthBoostMpa / Fraction.Of(5.0)).Limit01();

        Fraction textureRipple = Fraction.Of(0.035)
            * (xMeters.Meters() * Fraction.Of(0.052) + Fraction.Of(_phaseA)).Sin()
            * (zMeters.Meters() * Fraction.Of(0.047) + Fraction.Of(_phaseB)).Cos();

        Fraction rawCobble = Fraction.Of(0.32)
            - Fraction.Of(0.21) * alluvialMeadowWeight
            + Fraction.Of(0.21) * colluvialSlope
            + Fraction.Of(0.17) * moraineTillWeight
            + Fraction.Of(0.24) * talusSlope
            + Fraction.Of(0.16) * thinRegolith
            + Fraction.Of(0.10) * alpineZone
            + Fraction.Of(0.08) * ribExposure
            + Fraction.Of(0.04) * fractureWeaknessFrac
            + textureRipple;

        return rawCobble.LimitTo(Fraction.Of(0.08), Fraction.Of(0.92));
    }

    private static double DistanceToCurvedSegment(
        double px,
        double pz,
        double ax,
        double az,
        double bx,
        double bz,
        double curveAmpMeters,
        double curvePhase)
    {
        double abx = bx - ax;
        double abz = bz - az;
        double abLenSq = abx * abx + abz * abz;
        if (abLenSq <= 1e-12)
        {
            double dx0 = px - ax;
            double dz0 = pz - az;
            return Math.Sqrt(dx0 * dx0 + dz0 * dz0);
        }

        double apx = px - ax;
        double apz = pz - az;
        double t = Math.Clamp((apx * abx + apz * abz) / abLenSq, 0.0, 1.0);

        double abLen = Math.Sqrt(abLenSq);
        double nx = -abz / abLen;
        double nz = abx / abLen;

        double offset = curveAmpMeters * Math.Sin(Math.PI * t + curvePhase) * Math.Sin(Math.PI * t);
        double cx = ax + t * abx + offset * nx;
        double cz = az + t * abz + offset * nz;

        double dx = px - cx;
        double dz = pz - cz;
        return Math.Sqrt(dx * dx + dz * dz);
    }

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    private static double HashCellUnit(int seed, int cx, int cz, int salt)
    {
        unchecked
        {
            ulong z = (ulong)(uint)seed * 0x9E3779B97F4A7C15UL
                    ^ (ulong)(uint)cx * 0xBF58476D1CE4E5B9UL
                    ^ (ulong)(uint)cz * 0x94D049BB133111EBUL
                    ^ (ulong)(uint)salt * 0xD1B54A32D192ED03UL;
            return (ModelMath.SplitMix64(z) >> 11) * (1.0 / (1UL << 53));
        }
    }

    private static ulong SeedCellState(int seed, int cx, int cz)
    {
        unchecked
        {
            ulong s = (ulong)(long)seed * 0x9E3779B97F4A7C15UL
                    ^ (ulong)(uint)cx * 0xBF58476D1CE4E5B9UL
                    ^ (ulong)(uint)cz * 0x94D049BB133111EBUL;
            return s == 0UL ? 0xD1B54A32D192ED03UL : s;
        }
    }

    private static long EncodeCellBaseId(int cx, int cz)
    {
        unchecked
        {
            // Pack signed 24-bit cx/cz + 16-bit local boulder index cleanly into positive 63-bit ID.
            long ux = (cx + 8_000_000L) & 0xFFFFFFL;
            long uz = (cz + 8_000_000L) & 0xFFFFFFL;
            return ((ux << 24) | uz) << 12;
        }
    }

    private static double NextRange(ref ulong state, double minInclusive, double maxExclusive)
    {
        unchecked
        {
            state += 0x9E3779B97F4A7C15UL;
            double unit = (ModelMath.SplitMix64(state) >> 11) * (1.0 / (1UL << 53));
            return minInclusive + unit * (maxExclusive - minInclusive);
        }
    }
}
