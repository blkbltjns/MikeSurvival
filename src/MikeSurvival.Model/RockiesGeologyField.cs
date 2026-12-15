using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>Static Colorado Front Range geologic and regolith properties at a world (X, Z) point.</summary>
public readonly struct RockiesGeologySample
{
    private static readonly Fraction MinRockTensileMpa = Fraction.Of(0.5);
    private static readonly Meter MinBaseGrainD50Meters = Meter.Create(0.001);
    private static readonly Fraction DefaultSoilCobbleFrac = Fraction.Of(0.42);
    private static readonly Fraction MinSoilCobbleFrac = Fraction.Of(0.08);
    private static readonly Fraction MaxSoilCobbleFrac = Fraction.Of(0.92);

    public Meter BedrockElevMeters { get; }
    public Meter RegolithSoilThicknessMeters { get; }
    public Meter SurfaceElevMeters => BedrockElevMeters + RegolithSoilThicknessMeters;
    public Fraction RockTensileStrengthMpa { get; }
    public Fraction FractureWeaknessFrac { get; }
    public Fraction BedrockErodibilityFactor { get; }
    public Meter BaseGrainD50Meters { get; }
    public Meter EffectiveAslMeters { get; }
    public Fraction SoilCobbleFractionFrac { get; }

    public RockiesGeologySample(
        Meter bedrockElevMeters,
        Meter regolithSoilThicknessMeters,
        Fraction rockTensileStrengthMpa,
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
            DefaultSoilCobbleFrac)
    {
    }

    public RockiesGeologySample(
        Meter bedrockElevMeters,
        Meter regolithSoilThicknessMeters,
        Fraction rockTensileStrengthMpa,
        Fraction fractureWeaknessFrac,
        Meter baseGrainD50Meters,
        Meter effectiveAslMeters,
        Fraction soilCobbleFractionFrac)
    {
        BedrockElevMeters = bedrockElevMeters;
        RegolithSoilThicknessMeters = Meter.Max(Meter.Zero, regolithSoilThicknessMeters);
        RockTensileStrengthMpa = Fraction.Max(MinRockTensileMpa, rockTensileStrengthMpa);
        FractureWeaknessFrac = fractureWeaknessFrac.Limit01();
        BedrockErodibilityFactor = RockiesGeologyField.ComputeBedrockErodibilityFactor(
            RockTensileStrengthMpa,
            FractureWeaknessFrac);
        BaseGrainD50Meters = Meter.Max(MinBaseGrainD50Meters, baseGrainD50Meters);
        EffectiveAslMeters = effectiveAslMeters;
        SoilCobbleFractionFrac = soilCobbleFractionFrac.LimitTo(MinSoilCobbleFrac, MaxSoilCobbleFrac);
    }
}

/// <summary>Deterministic glacial-till or colluvial lag boulder indexed by centered L3 (54 m) world cell.</summary>
public readonly struct GeologyBuriedBoulder
{
    public long Id { get; }
    // The high bit separates deposited blocks from residual corestones.
    public bool IsDeposit => Id < 0;
    public Meter XMeters { get; }
    public Meter ZMeters { get; }
    public Meter BaseElevMeters { get; }
    public Meter RadiusMeters { get; }
    public Meter HeightMeters { get; }
    public Meter BurialMeters { get; }
    public Meter ExposedHeightMeters => HeightMeters - BurialMeters;
    public Meter TopElevMeters => BaseElevMeters + HeightMeters;

    /// <summary>Free prolate cores lower their center of mass on release [D].
    /// Circularize the resting ellipse without changing its area or solid volume.</summary>
    public GeologyBuriedBoulder SettleAtBed(Meter bedElevationMeters)
    {
        Meter diameter = RadiusMeters * Fraction.Of(2);
        if (IsDeposit || bedElevationMeters > BaseElevMeters || HeightMeters <= diameter)
            return this;
        Meter radius = RadiusMeters * (HeightMeters / diameter).Sqrt();
        return new GeologyBuriedBoulder(Id, XMeters, ZMeters, bedElevationMeters, radius, diameter);
    }

    public GeologyBuriedBoulder(
        long id,
        Meter xMeters,
        Meter zMeters,
        Meter baseElevMeters,
        Meter radiusMeters,
        Meter heightMeters,
        Meter burialMeters = default)
    {
        Id = id;
        XMeters = xMeters;
        ZMeters = zMeters;
        BaseElevMeters = baseElevMeters;
        RadiusMeters = radiusMeters;
        HeightMeters = heightMeters;
        BurialMeters = burialMeters;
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
    public static readonly Meter DefaultValleyDatumAslMeters = Meter.Create(2400.0);

    private static readonly Fraction LithologyCellSpanFrac = Fraction.Of(180.0);
    private static readonly Meter BoulderCellSpanMeters = Meter.Create(54.0); // WorldGrid.L3Meters (54 m)
    private static readonly Meter MaxBoulderRadiusMarginMeters = Meter.Create(3.0);
    private static readonly Meter FiniteDiffStepMeters = Meter.Create(1.0);
    private static readonly Fraction TwoPiFrac = Fraction.Of(2.0 * Math.PI);
    private static readonly Fraction PiFrac = Fraction.Pi;
    private static readonly Fraction HalfFrac = Fraction.Of(0.5);
    private static readonly Fraction UnitHashScaleFrac = Fraction.Of(1.0 / (1UL << 53));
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

    private static readonly Meter TrueRockiesValleyLowAslMeters = Meter.Create(2780.0);
    private static readonly Meter TrueRockiesAlluvialHighAslMeters = Meter.Create(3060.0);
    private static readonly Meter TrueRockiesValleyHighAslMeters = Meter.Create(3140.0);
    private static readonly Meter TrueRockiesAlpineLowAslMeters = Meter.Create(3250.0);
    private static readonly Meter TrueRockiesAlpineHighAslMeters = Meter.Create(3650.0);

    private readonly Func<Meter, Meter, Meter>? _sampleElevMeters;
    private readonly Meter _valleyDatumAslMeters;
    private readonly Fraction _phaseAFrac;
    private readonly Fraction _phaseBFrac;
    private readonly Fraction _phaseCFrac;

    public int Seed { get; }
    public Meter? ValleyDatumAslMeters => _valleyDatumAslMeters;

    public RockiesGeologyField(
        int seed,
        Func<Meter, Meter, Meter> sampleElevationMeters,
        Meter? valleyDatumAslMeters = null)
    {
        Seed = seed;
        _sampleElevMeters = sampleElevationMeters ?? throw new ArgumentNullException(nameof(sampleElevationMeters));
        _valleyDatumAslMeters = valleyDatumAslMeters ?? DefaultValleyDatumAslMeters;
        _phaseAFrac = ModelMath.HashUnit(seed, 101) * TwoPiFrac;
        _phaseBFrac = ModelMath.HashUnit(seed, 203) * TwoPiFrac;
        _phaseCFrac = ModelMath.HashUnit(seed, 307) * TwoPiFrac;
    }

    /// <summary>
    /// Computes dimensionless bedrock erodibility anchored to Sklar &amp; Dietrich (2004)
    /// 7.0 MPa baseline (sigma_T^-2 scaling) and Whipple et al. (2000) / Molnar et al. (2007)
    /// fracture-plucking enhancement.
    /// </summary>
    public static Fraction ComputeBedrockErodibilityFactor(
        Fraction rockTensileStrengthMpa,
        Fraction fractureWeaknessFrac)
    {
        Fraction clampedStrengthMpa = Fraction.Max(MinErodTensileMpaFrac, rockTensileStrengthMpa);
        Fraction clampedFractureFrac = fractureWeaknessFrac.Limit01();
        Fraction ratio = BaselineTensileMpaFrac / clampedStrengthMpa;
        return ratio * ratio * (Fraction.One + FracturePluckCoeffFrac * clampedFractureFrac);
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
            for (int cx = minCx; cx <= maxCx; cx++)
            {
                if (TryBuildCellRib(cx, cz, out LithologyRibSegment ribSeg)
                    && ribSeg.MaxX >= minX && ribSeg.MinX <= maxX
                    && ribSeg.MaxZ >= minZ && ribSeg.MinZ <= maxZ)
                {
                    ribs.Add(ribSeg);
                }

                if (TryBuildCellFault(cx, cz, out LithologyFaultSegment faultSeg)
                    && faultSeg.MaxX >= minX && faultSeg.MinX <= maxX
                    && faultSeg.MaxZ >= minZ && faultSeg.MinZ <= maxZ)
                {
                    faults.Add(faultSeg);
                }
            }
        }

        return new TileLithologyContext(
            ribs.Count == 0 ? Array.Empty<LithologyRibSegment>() : ribs.ToArray(),
            faults.Count == 0 ? Array.Empty<LithologyFaultSegment>() : faults.ToArray());
    }

    private bool TryBuildCellRib(int cx, int cz, out LithologyRibSegment seg)
    {
        if (HashCellUnitFrac(Seed, cx, cz, 11) >= Fraction.Of(0.72))
        {
            seg = default;
            return false;
        }

        Fraction ox = LithologyCellSpanFrac * Fraction.Of(cx);
        Fraction oz = LithologyCellSpanFrac * Fraction.Of(cz);
        Fraction ax = ox + LithologyCellSpanFrac * HashCellUnitFrac(Seed, cx, cz, 12);
        Fraction az = oz + LithologyCellSpanFrac * (Fraction.Of(0.05) + Fraction.Of(0.25) * HashCellUnitFrac(Seed, cx, cz, 13));
        Fraction bx = ox + LithologyCellSpanFrac * HashCellUnitFrac(Seed, cx, cz, 14);
        Fraction bz = oz + LithologyCellSpanFrac * (Fraction.Of(0.70) + Fraction.Of(0.25) * HashCellUnitFrac(Seed, cx, cz, 15));
        Fraction halfW = Fraction.Of(10.0) + Fraction.Of(6.0) * HashCellUnitFrac(Seed, cx, cz, 16);
        Fraction peakMpa = Fraction.Of(12.8) + Fraction.Of(2.0) * HashCellUnitFrac(Seed, cx, cz, 17);
        Fraction benchM = Fraction.Of(0.45) + Fraction.Of(0.35) * HashCellUnitFrac(Seed, cx, cz, 18);
        Fraction curveAmp = Fraction.Of(8.0) * (HashCellUnitFrac(Seed, cx, cz, 19) - HalfFrac);
        Fraction curvePhase = PiFrac * HashCellUnitFrac(Seed, cx, cz, 20);

        seg = new LithologyRibSegment(
            ax, az, bx, bz, halfW, peakMpa - HostStrengthBaseMpaFrac, benchM, curveAmp, curvePhase);
        return true;
    }

    private bool TryBuildCellFault(int cx, int cz, out LithologyFaultSegment seg)
    {
        if (HashCellUnitFrac(Seed, cx, cz, 31) >= Fraction.Of(0.65))
        {
            seg = default;
            return false;
        }

        Fraction ox = LithologyCellSpanFrac * Fraction.Of(cx);
        Fraction oz = LithologyCellSpanFrac * Fraction.Of(cz);
        Fraction ax = ox + LithologyCellSpanFrac * (Fraction.Of(0.05) + Fraction.Of(0.25) * HashCellUnitFrac(Seed, cx, cz, 32));
        Fraction az = oz + LithologyCellSpanFrac * HashCellUnitFrac(Seed, cx, cz, 33);
        Fraction bx = ox + LithologyCellSpanFrac * (Fraction.Of(0.70) + Fraction.Of(0.25) * HashCellUnitFrac(Seed, cx, cz, 34));
        Fraction bz = oz + LithologyCellSpanFrac * HashCellUnitFrac(Seed, cx, cz, 35);
        Fraction halfW = Fraction.Of(8.5) + Fraction.Of(5.5) * HashCellUnitFrac(Seed, cx, cz, 36);
        Fraction peakWeak = Fraction.Of(0.87) + Fraction.Of(0.08) * HashCellUnitFrac(Seed, cx, cz, 37);
        Fraction wanderAmp = Fraction.Of(7.0) * (HashCellUnitFrac(Seed, cx, cz, 38) - HalfFrac);
        Fraction wanderPhase = TwoPiFrac * HashCellUnitFrac(Seed, cx, cz, 39);

        seg = new LithologyFaultSegment(
            ax, az, bx, bz, halfW, peakWeak, wanderAmp, wanderPhase);
        return true;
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
            AccumulateRibSegment(x, z, in seg, ref maxRibMask, ref peakRibBoost, ref totalBench);
        }

        Fraction maxFracture = Fraction.Zero;
        Fraction combinedFracture = Fraction.Zero;
        LithologyFaultSegment[] faults = ctx.Faults;
        for (int i = 0; i < faults.Length; i++)
        {
            ref readonly LithologyFaultSegment seg = ref faults[i];
            if (x < seg.MinX || x > seg.MaxX || z < seg.MinZ || z > seg.MaxZ)
                continue;
            AccumulateFaultSegment(x, z, in seg, ref maxFracture, ref combinedFracture);
        }

        Fraction fractureIntensity = Fraction.Max(maxFracture, combinedFracture).Limit01();
        ribBenchMeters = Meter.Meters(totalBench * (Fraction.One - RibBenchFaultDampFrac * maxFracture));
        bedrockDipMeters = Meter.Meters(BedrockDipCoeffMetersFrac * fractureIntensity);

        EvaluateRockStrengthAndFracture(
            x, z, peakRibBoost, fractureIntensity,
            out Fraction tensileMpa, out fractureWeaknessFrac);

        bedrockErodibilityFactorFrac = ComputeBedrockErodibilityFactor(tensileMpa, fractureWeaknessFrac);

        effectiveAslMeters = SampleEffectiveAslMeters(centerSurfaceMeters);
        regolithSoilThicknessMeters = ComputeRegolithThicknessMeters(
            x, z, effectiveAslMeters,
            slopeMagFrac, laplacianPerMeterFrac, northnessFrac, fractureWeaknessFrac,
            out tillWeightFrac);
        baseGrainD50Meters = ComputeBaseGrainD50Meters(
            effectiveAslMeters, slopeMagFrac, peakRibBoost, tillWeightFrac);
    }

    private static void AccumulateRibSegment(
        Fraction x,
        Fraction z,
        in LithologyRibSegment seg,
        ref Fraction maxRibMask,
        ref Fraction peakRibBoost,
        ref Fraction totalBench)
    {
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

    private static void AccumulateFaultSegment(
        Fraction x,
        Fraction z,
        in LithologyFaultSegment seg,
        ref Fraction maxFracture,
        ref Fraction combinedFracture)
    {
        Fraction dist = DistanceToCurvedSegmentFrac(
            x, z, seg.Ax, seg.Az, seg.Abx, seg.Abz, seg.InvAbLenSq, seg.Nx, seg.Nz, seg.WanderAmp, seg.WanderPhase);
        Fraction ratio = dist * seg.InvHalfW;
        Fraction intensity = seg.PeakWeak * (-(ratio * ratio)).Exp();
        if (intensity > maxFracture)
            maxFracture = intensity;
        combinedFracture = combinedFracture + intensity * (Fraction.One - combinedFracture);
    }

    private void EvaluateRockStrengthAndFracture(
        Fraction x,
        Fraction z,
        Fraction peakRibBoostMpa,
        Fraction fractureIntensity,
        out Fraction tensileMpa,
        out Fraction fractureWeaknessFrac)
    {
        // Host biotite gneiss (~8.6-9.8 MPa) + hard granite dikes (12.0-14.8 MPa), weakened across faults.
        Fraction hostStrengthMpa = HostStrengthBaseMpaFrac
            + HostStrengthAmpMpaFrac * (Fraction.Of(0.018) * x + _phaseAFrac).Sin() * (Fraction.Of(0.016) * z + _phaseBFrac).Cos();
        Fraction intactStrengthMpa = hostStrengthMpa + peakRibBoostMpa;
        tensileMpa = (intactStrengthMpa * (Fraction.One - FaultStrengthDropFrac * fractureIntensity))
            .LimitTo(MinTensileMpaFrac, MaxTensileMpaFrac);

        Fraction baseJointing = Fraction.Of(0.04)
            + Fraction.Of(0.05) * (HalfFrac + HalfFrac * (Fraction.Of(0.025) * x + Fraction.Of(0.021) * z + _phaseCFrac).Sin());
        fractureWeaknessFrac = (baseJointing + fractureIntensity * (Fraction.One - baseJointing)).Limit01();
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
            return Fraction.Of(ModelMath.SplitMix64(z) >> 11) * UnitHashScaleFrac;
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
            xMeters,
            zMeters,
            centerSurfaceMeters,
            slopeMagFrac,
            laplacianPerMeterFrac,
            northnessFrac);

    private RockiesGeologySample SampleAtCore(
        Meter xMeters,
        Meter zMeters,
        Func<Meter, Meter, Meter>? elevSampler)
    {
        Meter centerSurface = SampleElevationMeters(xMeters, zMeters, elevSampler);

        // Central finite differences on terrain surface for slope, aspect (-Z is North), and curvature.
        Meter elevXMinus = SampleElevationMeters(xMeters - FiniteDiffStepMeters, zMeters, elevSampler);
        Meter elevXPlus = SampleElevationMeters(xMeters + FiniteDiffStepMeters, zMeters, elevSampler);
        Meter elevZMinus = SampleElevationMeters(xMeters, zMeters - FiniteDiffStepMeters, elevSampler);
        Meter elevZPlus = SampleElevationMeters(xMeters, zMeters + FiniteDiffStepMeters, elevSampler);

        Meter twoEps = FiniteDiffStepMeters * Fraction.Of(2.0);
        Fraction dx = (elevXPlus - elevXMinus) / twoEps;
        Fraction dz = (elevZPlus - elevZMinus) / twoEps;
        Fraction slopeMag = (dx * dx + dz * dz).Sqrt();

        Fraction epsSq = FiniteDiffStepMeters.Meters() * FiniteDiffStepMeters.Meters();
        Fraction d2x = (elevXPlus + elevXMinus - centerSurface * Fraction.Of(2.0)).Meters() / epsSq;
        Fraction d2z = (elevZPlus + elevZMinus - centerSurface * Fraction.Of(2.0)).Meters() / epsSq;
        Fraction laplacian = d2x + d2z;

        // -Z is North: positive dz means slope descends toward North (-Z).
        Fraction northness = dz / (dx * dx + dz * dz + Fraction.Of(0.04)).Sqrt();

        return SampleAtWithSurface(xMeters, zMeters, centerSurface, slopeMag, laplacian, northness);
    }

    private RockiesGeologySample SampleAtWithSurface(
        Meter xMeters,
        Meter zMeters,
        Meter centerSurfaceM,
        Fraction slopeF,
        Fraction lapF,
        Fraction northF)
    {
        Fraction x = xMeters.Meters();
        Fraction z = zMeters.Meters();

        int cx0 = (x / LithologyCellSpanFrac).FloorToInt();
        int cz0 = (z / LithologyCellSpanFrac).FloorToInt();

        Fraction maxRibMask = Fraction.Zero;
        Fraction peakRibBoost = Fraction.Zero;
        Fraction totalBench = Fraction.Zero;
        Fraction maxFracture = Fraction.Zero;
        Fraction combinedFracture = Fraction.Zero;

        for (int dzCell = -1; dzCell <= 1; dzCell++)
        {
            int cz = cz0 + dzCell;
            for (int dxCell = -1; dxCell <= 1; dxCell++)
            {
                int cx = cx0 + dxCell;
                if (TryBuildCellRib(cx, cz, out LithologyRibSegment ribSeg))
                    AccumulateRibSegment(x, z, in ribSeg, ref maxRibMask, ref peakRibBoost, ref totalBench);
                if (TryBuildCellFault(cx, cz, out LithologyFaultSegment faultSeg))
                    AccumulateFaultSegment(x, z, in faultSeg, ref maxFracture, ref combinedFracture);
            }
        }

        Fraction fractureIntensity = Fraction.Max(maxFracture, combinedFracture).Limit01();
        Meter ribBenchM = Meter.Meters(totalBench * (Fraction.One - RibBenchFaultDampFrac * maxFracture));
        Meter bedrockDipM = Meter.Meters(BedrockDipCoeffMetersFrac * fractureIntensity);

        EvaluateRockStrengthAndFracture(
            x, z, peakRibBoost, fractureIntensity,
            out Fraction rockTensileStrengthMpa, out Fraction fracWeakF);

        Meter effectiveAsl = SampleEffectiveAslMeters(centerSurfaceM);

        Meter soilThicknessM = ComputeRegolithThicknessMeters(
            x,
            z,
            effectiveAsl,
            slopeF,
            lapF,
            northF,
            fracWeakF,
            out Fraction tillWeightF);

        Meter baseGrainD50M = ComputeBaseGrainD50Meters(
            effectiveAsl,
            slopeF,
            peakRibBoost,
            tillWeightF);

        // Underlying bedrock datum reflects lithologic ribs and fault notches cleanly without overshooting ground surface
        // and without imposing any artificial local-Y floor clamp.
        Meter maxBedrockElev = centerSurfaceM - soilThicknessM;
        Meter bedrockElev = Meter.Min(
            maxBedrockElev,
            maxBedrockElev + ribBenchM * Fraction.Of(0.35) - bedrockDipM * Fraction.Of(0.25));

        Fraction soilCobbleFrac = ComputeSoilCobbleFractionFrac(
            xMeters,
            zMeters,
            effectiveAsl,
            slopeF,
            lapF,
            soilThicknessM.Meters(),
            peakRibBoost,
            fracWeakF,
            tillWeightF);

        return new RockiesGeologySample(
            bedrockElevMeters: bedrockElev,
            regolithSoilThicknessMeters: soilThicknessM,
            rockTensileStrengthMpa: rockTensileStrengthMpa,
            fractureWeaknessFrac: fracWeakF,
            baseGrainD50Meters: baseGrainD50M,
            effectiveAslMeters: effectiveAsl,
            soilCobbleFractionFrac: soilCobbleFrac);
    }

    public Meter SampleEffectiveAslMeters(Meter localElevMeters)
        => _valleyDatumAslMeters + localElevMeters;

    internal static Meter MapLocalOrAslElevationMeters(Meter elevMeters, Meter? valleyDatumAslMeters = null)
    {
        if (elevMeters >= AslPassThroughThresholdMeters)
            return elevMeters;

        return (valleyDatumAslMeters ?? DefaultValleyDatumAslMeters) + elevMeters;
    }

    /// <summary>
    /// Deterministically populates <paramref name="destination"/> with all residual corestones whose circular footprint intersects [minXMeters, maxXMeters] x [minZMeters, maxZMeters].
    /// </summary>
    public void CollectBuriedBouldersInBounds(
        Meter minXMeters,
        Meter minZMeters,
        Meter maxXMeters,
        Meter maxZMeters,
        List<GeologyBuriedBoulder> destination)
        => CollectBuriedBouldersInBounds(minXMeters, minZMeters, maxXMeters, maxZMeters, destination, surfaceElevationSampler: null);

    /// <summary>
    /// Deterministically populates <paramref name="destination"/> with all residual corestones whose circular footprint intersects [minXMeters, maxXMeters] x [minZMeters, maxZMeters],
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

        if (maxXMeters < minXMeters || maxZMeters < minZMeters)
            return;

        int minCx = WorldGrid.WorldToCoord(WorldGridLevel.L3, minXMeters - MaxBoulderRadiusMarginMeters);
        int maxCx = WorldGrid.WorldToCoord(WorldGridLevel.L3, maxXMeters + MaxBoulderRadiusMarginMeters);
        int minCz = WorldGrid.WorldToCoord(WorldGridLevel.L3, minZMeters - MaxBoulderRadiusMarginMeters);
        int maxCz = WorldGrid.WorldToCoord(WorldGridLevel.L3, maxZMeters + MaxBoulderRadiusMarginMeters);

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
                    if (b.XMeters + b.RadiusMeters >= minXMeters
                        && b.XMeters - b.RadiusMeters <= maxXMeters
                        && b.ZMeters + b.RadiusMeters >= minZMeters
                        && b.ZMeters - b.RadiusMeters <= maxZMeters)
                    {
                        destination.Add(b);
                    }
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
        Meter halfSpan = BoulderCellSpanMeters * HalfFrac;
        Meter originX = BoulderCellSpanMeters * Fraction.Of(cx) - halfSpan;
        Meter originZ = BoulderCellSpanMeters * Fraction.Of(cz) - halfSpan;

        // Residual corestones in the pre-incision mantle. Axis lengths come
        // from the joint fabric, and the stone cannot exceed either the solid
        // fraction of its parent prism or the depth of weathered bedrock.
        Meter pitch = Meter.Create(6);
        for (int iz = 0; iz < 9; iz++)
        for (int ix = 0; ix < 9; ix++)
        {
            long px = cx * 9L + ix, pz = cz * 9L + iz;
            long id = JointBlock.Key(Seed, px, pz, 11) & long.MaxValue;
            // Unresolved joint intercept within this sampling panel [D].
            Meter x = originX + pitch * (Fraction.Of(ix) + JointBlock.Draw(JointBlock.Key(Seed, px, pz, 12)));
            Meter z = originZ + pitch * (Fraction.Of(iz) + JointBlock.Draw(JointBlock.Key(Seed, px, pz, 13)));
            RockiesGeologySample ground = surfaceElevationSampler != null
                ? SampleAtRaw(x, z, surfaceElevationSampler)
                : SampleAt(x, z);
            Meter soil = ground.RegolithSoilThicknessMeters;
            JointBlock parent = JointBlock.At(Seed, x, z, ground.FractureWeaknessFrac);
            Meter radius = Meter.Create(0.5) *
                (parent.LengthMeters.Meters() * parent.WidthMeters.Meters()).Sqrt();
            Meter height = Meter.Min(parent.ThicknessMeters, soil);
            if (height >= soil || height < Meter.Create(0.06) || radius < Meter.Create(0.08)) continue;
            // Count only whole cores within a representative panel. Intersected
            // cores and the fines surrounding them stay in the bulk soil.
            Meter x0 = originX + pitch * Fraction.Of(ix);
            Meter z0 = originZ + pitch * Fraction.Of(iz);
            if (x - radius < x0 || x + radius > x0 + pitch || z - radius < z0 || z + radius > z0 + pitch) continue;
            VolumeM3 coarse = (AreaM2.FromRect(pitch, pitch) * soil) * ground.SoilCobbleFractionFrac;
            VolumeM3 volume = (AreaM2.FromRect(radius, radius) * height) * Fraction.Of(2 * Math.PI / 3);
            if (volume > coarse) continue;
            Meter burial = (soil - height) * JointBlock.Draw(JointBlock.Key(Seed, px, pz, 14));
            cellBoulders.Add(new GeologyBuriedBoulder(id, x, z, ground.SurfaceElevMeters - burial - height, radius, height));
        }
    }

    private static Meter SampleElevationMeters(Meter xMeters, Meter zMeters, Func<Meter, Meter, Meter>? elevSampler)
    {
        if (elevSampler is null)
            throw new InvalidOperationException("RockiesGeologyField requires a real terrain elevation sampler.");
        return elevSampler(xMeters, zMeters);
    }

    private Meter ComputeRegolithThicknessMeters(
        Fraction xMeters,
        Fraction zMeters,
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
        Fraction alpineMask = ModelMath.SmoothStep(TrueRockiesAlpineLowAslMeters, TrueRockiesAlpineHighAslMeters, effectiveAslMeters);
        Fraction alpineThinning = Fraction.Of(-0.22) * alpineMask;
        Fraction fractureWeathering = Fraction.Of(0.22) * fractureWeaknessFrac;

        Fraction regolithMeters =
            ((baseHillslope + aspectDelta) * slopeRetention +
            curvatureAdjustment +
            alpineThinning +
            fractureWeathering).LimitTo(Fraction.Of(0.18), Fraction.Of(1.25));

        // Pinedale glacial till & lower-valley alluvium in low-gradient valley floors.
        Fraction valleyFloorWeight = Fraction.One - ModelMath.SmoothStep(TrueRockiesValleyLowAslMeters, TrueRockiesValleyHighAslMeters, effectiveAslMeters);
        Fraction slopeRatio = slopeMag / Fraction.Of(0.28);
        Fraction gentleSlopeWeight = (-(slopeRatio * slopeRatio)).Exp();
        tillWeight = valleyFloorWeight * gentleSlopeWeight;

        Fraction tillHummock = Fraction.One
            + Fraction.Of(0.12)
            * (Fraction.Of(0.09) * xMeters + _phaseBFrac).Sin()
            * (Fraction.Of(0.11) * zMeters + _phaseCFrac).Cos();
        Fraction tillMeters = Fraction.Of(1.72) * tillWeight * tillHummock;

        return Meter.Meters((regolithMeters + tillMeters).LimitTo(Fraction.Of(0.18), Fraction.Of(2.80)));
    }

    private static Meter ComputeBaseGrainD50Meters(
        Meter effectiveAslMeters,
        Fraction slopeMag,
        Fraction ribStrengthBoostMpa,
        Fraction tillWeight)
    {
        Fraction alluvialMask = Fraction.One - ModelMath.SmoothStep(TrueRockiesValleyLowAslMeters, TrueRockiesAlluvialHighAslMeters, effectiveAslMeters);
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
        Meter effectiveAslMeters,
        Fraction slopeMag,
        Fraction laplacian,
        Fraction soilThicknessM,
        Fraction ribStrengthBoostMpa,
        Fraction fractureWeaknessFrac,
        Fraction tillWeight)
    {
        // Deep concave valley meadow alluvium (~0.10-0.22): low elevation, gentle slope, thick fine fill.
        Fraction lowValley = Fraction.One - ModelMath.SmoothStep(TrueRockiesValleyLowAslMeters, TrueRockiesAlluvialHighAslMeters, effectiveAslMeters);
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
        Fraction alpineZone = ModelMath.SmoothStep(TrueRockiesAlpineLowAslMeters, TrueRockiesAlpineHighAslMeters, effectiveAslMeters);
        Fraction ribExposure = (ribStrengthBoostMpa / Fraction.Of(5.0)).Limit01();

        Fraction textureRipple = Fraction.Of(0.035)
            * (xMeters.Meters() * Fraction.Of(0.052) + _phaseAFrac).Sin()
            * (zMeters.Meters() * Fraction.Of(0.047) + _phaseBFrac).Cos();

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

}
