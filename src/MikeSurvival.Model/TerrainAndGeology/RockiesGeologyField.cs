using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>Static Colorado Front Range geologic and regolith properties at a world (X, Z) point.</summary>
public readonly struct RockiesGeologySample
{
    private static readonly PressureMpa MinRockTensileMpa = PressureMpa.Mpa(0.5);
    private static readonly Meter MinBaseGrainD50Meters = Meter.Create(0.001);
    private static readonly Fraction MinSoilCobbleFrac = Fraction.Of(0.08);
    private static readonly Fraction MaxSoilCobbleFrac = Fraction.Of(0.92);

    public Meter BedrockElevMeters { get; }
    public Meter RegolithDepthMeters { get; }
    public Meter SurfaceElevMeters => BedrockElevMeters + RegolithDepthMeters;
    public PressureMpa RockTensileStrengthMpa { get; }
    public Fraction FractureWeaknessFrac { get; }
    public Fraction BedrockErodibilityFactor { get; }
    public Meter BaseGrainD50Meters { get; }
    public Meter EffectiveAslMeters { get; }
    public Fraction SoilCobbleFrac { get; }

    public RockiesGeologySample(
        Meter bedrockElevMeters,
        Meter regolithDepthMeters,
        PressureMpa rockTensileStrengthMpa,
        Fraction fractureWeaknessFrac,
        Meter baseGrainD50Meters,
        Meter effectiveAslMeters,
        Fraction soilCobbleFrac)
    {
        BedrockElevMeters = bedrockElevMeters;
        RegolithDepthMeters = Meter.Max(Meter.Zero, regolithDepthMeters);
        RockTensileStrengthMpa = PressureMpa.Max(MinRockTensileMpa, rockTensileStrengthMpa);
        FractureWeaknessFrac = fractureWeaknessFrac.Limit01();
        BedrockErodibilityFactor = RockiesGeologyField.ComputeBedrockErodibilityFactor(
            RockTensileStrengthMpa,
            FractureWeaknessFrac);
        BaseGrainD50Meters = Meter.Max(MinBaseGrainD50Meters, baseGrainD50Meters);
        EffectiveAslMeters = effectiveAslMeters;
        SoilCobbleFrac = soilCobbleFrac.LimitTo(MinSoilCobbleFrac, MaxSoilCobbleFrac);
    }
}

/// <summary>Deterministic glacial-till, colluvial lag, or transported boulder indexed by centered L3 (54 m) world cell.</summary>
public readonly struct GeologyBuriedBoulder
{
    public long Id { get; }
    public bool IsDeposit { get; }
    public Meter XMeters { get; }
    public Meter ZMeters { get; }
    public Meter BaseElevMeters { get; }
    public Meter RadiusMeters { get; }
    public Meter HeightMeters { get; }
    public Meter BurialMeters { get; }
    public Meter ExposedHeightMeters => Meter.Max(Meter.Zero, HeightMeters - BurialMeters);
    public Meter TopElevMeters => BaseElevMeters + HeightMeters;

    /// <summary>Exposed protrusion height above <paramref name="bedElevationMeters"/> for both residual corestones and deposits.</summary>
    public Meter ExposedHeightAtBed(Meter bedElevationMeters)
        => IsDeposit
            ? ExposedHeightMeters
            : Meter.Min(HeightMeters, Meter.Max(Meter.Zero, TopElevMeters - bedElevationMeters));

    /// <summary>
    /// Residual corestones whose support has been undercut drop to rest on <paramref name="bedElevationMeters"/>.
    /// Free prolate cores also lower their center of mass by tipping onto their side without changing solid volume [D].
    /// </summary>
    public GeologyBuriedBoulder SettleAtBed(Meter bedElevationMeters)
    {
        if (IsDeposit || bedElevationMeters > BaseElevMeters)
            return this;
        Meter diameter = RadiusMeters * Fraction.Of(2);
        if (HeightMeters > diameter)
        {
            Meter radius = RadiusMeters * (HeightMeters / diameter).Sqrt();
            return new GeologyBuriedBoulder(Id, XMeters, ZMeters, bedElevationMeters, radius, diameter, BurialMeters, isDeposit: false);
        }
        if (bedElevationMeters == BaseElevMeters)
            return this;
        return new GeologyBuriedBoulder(Id, XMeters, ZMeters, bedElevationMeters, RadiusMeters, HeightMeters, BurialMeters, isDeposit: false);
    }

    public GeologyBuriedBoulder(
        long id,
        Meter xMeters,
        Meter zMeters,
        Meter baseElevMeters,
        Meter radiusMeters,
        Meter heightMeters,
        Meter burialMeters = default,
        bool isDeposit = false)
    {
        Id = id;
        IsDeposit = isDeposit;
        XMeters = xMeters;
        ZMeters = zMeters;
        BaseElevMeters = baseElevMeters;
        RadiusMeters = radiusMeters;
        HeightMeters = heightMeters;
        BurialMeters = burialMeters;
    }
}

/// <summary>Exported crystalline granite dike segment for GPU Stage B lithology upload.</summary>
public readonly struct LithologyRibExport
{
    public Meter AxMeters { get; }
    public Meter AzMeters { get; }
    public Meter AbxMeters { get; }
    public Meter AbzMeters { get; }
    public Fraction InvAbLenSqPerM2 { get; }
    public Fraction NormalXFrac { get; }
    public Fraction NormalZFrac { get; }
    public Meter HalfWidthMeters { get; }
    public PressureMpa PeakBoostMpa { get; }
    public Meter CurveAmpMeters { get; }
    public AngleRad CurvePhaseRad { get; }
    public Meter MinXMeters { get; }
    public Meter MaxXMeters { get; }
    public Meter MinZMeters { get; }
    public Meter MaxZMeters { get; }

    internal LithologyRibExport(
        Meter axMeters, Meter azMeters, Meter abxMeters, Meter abzMeters,
        Fraction invAbLenSqPerM2, Fraction normalXFrac, Fraction normalZFrac,
        Meter halfWidthMeters, PressureMpa peakBoostMpa,
        Meter curveAmpMeters, AngleRad curvePhaseRad,
        Meter minXMeters, Meter maxXMeters, Meter minZMeters, Meter maxZMeters)
    {
        AxMeters = axMeters;
        AzMeters = azMeters;
        AbxMeters = abxMeters;
        AbzMeters = abzMeters;
        InvAbLenSqPerM2 = invAbLenSqPerM2;
        NormalXFrac = normalXFrac;
        NormalZFrac = normalZFrac;
        HalfWidthMeters = halfWidthMeters;
        PeakBoostMpa = peakBoostMpa;
        CurveAmpMeters = curveAmpMeters;
        CurvePhaseRad = curvePhaseRad;
        MinXMeters = minXMeters;
        MaxXMeters = maxXMeters;
        MinZMeters = minZMeters;
        MaxZMeters = maxZMeters;
    }
}

/// <summary>Exported fracture/fault zone segment for GPU Stage B lithology upload.</summary>
public readonly struct LithologyFaultExport
{
    public Meter AxMeters { get; }
    public Meter AzMeters { get; }
    public Meter AbxMeters { get; }
    public Meter AbzMeters { get; }
    public Fraction InvAbLenSqPerM2 { get; }
    public Fraction NormalXFrac { get; }
    public Fraction NormalZFrac { get; }
    public Meter HalfWidthMeters { get; }
    public Fraction PeakWeakFrac { get; }
    public Meter WanderAmpMeters { get; }
    public AngleRad WanderPhaseRad { get; }
    public Meter MinXMeters { get; }
    public Meter MaxXMeters { get; }
    public Meter MinZMeters { get; }
    public Meter MaxZMeters { get; }

    internal LithologyFaultExport(
        Meter axMeters, Meter azMeters, Meter abxMeters, Meter abzMeters,
        Fraction invAbLenSqPerM2, Fraction normalXFrac, Fraction normalZFrac,
        Meter halfWidthMeters, Fraction peakWeakFrac,
        Meter wanderAmpMeters, AngleRad wanderPhaseRad,
        Meter minXMeters, Meter maxXMeters, Meter minZMeters, Meter maxZMeters)
    {
        AxMeters = axMeters;
        AzMeters = azMeters;
        AbxMeters = abxMeters;
        AbzMeters = abzMeters;
        InvAbLenSqPerM2 = invAbLenSqPerM2;
        NormalXFrac = normalXFrac;
        NormalZFrac = normalZFrac;
        HalfWidthMeters = halfWidthMeters;
        PeakWeakFrac = peakWeakFrac;
        WanderAmpMeters = wanderAmpMeters;
        WanderPhaseRad = wanderPhaseRad;
        MinXMeters = minXMeters;
        MaxXMeters = maxXMeters;
        MinZMeters = minZMeters;
        MaxZMeters = maxZMeters;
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
    public static readonly Meter DefaultValleyDatumAslMeters = VoronoiRockiesTerrain.DefaultValleyDatumAslMeters;

    private static readonly Meter LithologyCellSpanMeters = Meter.Create(180.0);
    private static readonly Meter FiniteDiffStepMeters = Meter.Create(1.0);
    private static readonly Fraction TwoPi = Fraction.Of(2.0 * Math.PI);
    private static readonly Fraction Pi = Fraction.Pi;
    private static readonly Fraction HalfFrac = Fraction.Of(0.5);
    private static readonly Fraction LithologyReachMult = Fraction.Of(3.5);
    private static readonly PressureMpa HostStrengthBaseMpa = PressureMpa.Mpa(9.1);
    private static readonly PressureMpa HostStrengthAmpMpa = PressureMpa.Mpa(0.55);
    private static readonly PressureMpa BaselineTensileMpa = PressureMpa.Mpa(7.0);
    private static readonly PressureMpa MinTensileMpa = PressureMpa.Mpa(1.5);
    private static readonly PressureMpa MaxTensileMpa = PressureMpa.Mpa(15.0);
    private static readonly PressureMpa MinErodTensileMpa = PressureMpa.Mpa(0.5);
    private static readonly PressureMpa RibBoostNormScaleMpa = PressureMpa.Mpa(5.0);
    private static readonly Fraction FaultStrengthDropFrac = Fraction.Of(0.78);
    private static readonly Fraction FracturePluckCoeff = Fraction.Of(3.5);

    private static readonly Meter ValleyLowAslMeters = Meter.Create(2780.0);
    private static readonly Meter AlluvialHighAslMeters = Meter.Create(3060.0);
    private static readonly Meter ValleyHighAslMeters = Meter.Create(3140.0);
    private static readonly Meter AlpineLowAslMeters = Meter.Create(3250.0);
    private static readonly Meter AlpineHighAslMeters = Meter.Create(3650.0);

    private readonly Func<Meter, Meter, Meter> _sampleElevMeters;
    private readonly Meter _valleyDatumAslMeters;
    private readonly Fraction _phaseARad;
    private readonly Fraction _phaseBRad;
    private readonly Fraction _phaseCRad;

    public int Seed { get; }

    /// <summary>Seeded phase angle for the world-space regional background jointing field, shared with GPU Stage B.</summary>
    public AngleRad BaseJointingPhaseRad => AngleRad.Radians(_phaseCRad);

    public RockiesGeologyField(
        int seed,
        Func<Meter, Meter, Meter> sampleElevationMeters,
        Meter? valleyDatumAslMeters = null)
    {
        Seed = seed;
        _sampleElevMeters = sampleElevationMeters ?? throw new ArgumentNullException(nameof(sampleElevationMeters));
        _valleyDatumAslMeters = valleyDatumAslMeters ?? DefaultValleyDatumAslMeters;
        _phaseARad = ModelMath.HashUnit(seed, 101) * TwoPi;
        _phaseBRad = ModelMath.HashUnit(seed, 203) * TwoPi;
        _phaseCRad = ModelMath.HashUnit(seed, 307) * TwoPi;
    }

    /// <summary>
    /// Computes dimensionless bedrock erodibility anchored to Sklar &amp; Dietrich (2004)
    /// 7.0 MPa baseline (sigma_T^-2 scaling) and Whipple et al. (2000) / Molnar et al. (2007)
    /// fracture-plucking enhancement.
    /// </summary>
    public static Fraction ComputeBedrockErodibilityFactor(
        PressureMpa rockTensileStrengthMpa,
        Fraction fractureWeaknessFrac)
    {
        PressureMpa clampedStrengthMpa = PressureMpa.Max(MinErodTensileMpa, rockTensileStrengthMpa);
        Fraction clampedFractureFrac = fractureWeaknessFrac.Limit01();
        Fraction ratio = BaselineTensileMpa / clampedStrengthMpa;
        return ratio * ratio * (Fraction.One + FracturePluckCoeff * clampedFractureFrac);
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
        => SampleAtCore(xMeters, zMeters, elevSampler ?? throw new ArgumentNullException(nameof(elevSampler)));

    internal readonly struct CurvedSegmentGeometry
    {
        public readonly Meter AxMeters;
        public readonly Meter AzMeters;
        public readonly Meter AbxMeters;
        public readonly Meter AbzMeters;
        public readonly Fraction InvAbLenSqPerM2;
        public readonly Fraction NormalXFrac;
        public readonly Fraction NormalZFrac;
        public readonly Meter HalfWidthMeters;
        public readonly Meter CurveAmpMeters;
        public readonly AngleRad CurvePhaseRad;
        public readonly Meter MinXMeters;
        public readonly Meter MaxXMeters;
        public readonly Meter MinZMeters;
        public readonly Meter MaxZMeters;

        public CurvedSegmentGeometry(
            Meter axMeters, Meter azMeters, Meter bxMeters, Meter bzMeters,
            Meter halfWidthMeters, Meter curveAmpMeters, AngleRad curvePhaseRad)
        {
            AxMeters = axMeters;
            AzMeters = azMeters;
            AbxMeters = bxMeters - axMeters;
            AbzMeters = bzMeters - azMeters;
            Fraction abxF = AbxMeters.Meters();
            Fraction abzF = AbzMeters.Meters();
            Fraction abLenSq = abxF * abxF + abzF * abzF;
            if (abLenSq > Fraction.Of(1e-12))
            {
                InvAbLenSqPerM2 = Fraction.One / abLenSq;
                Fraction invLen = Fraction.One / abLenSq.Sqrt();
                NormalXFrac = -abzF * invLen;
                NormalZFrac = abxF * invLen;
            }
            else
            {
                InvAbLenSqPerM2 = Fraction.Zero;
                NormalXFrac = Fraction.Zero;
                NormalZFrac = Fraction.Zero;
            }
            HalfWidthMeters = halfWidthMeters;
            CurveAmpMeters = curveAmpMeters;
            CurvePhaseRad = curvePhaseRad;
            Meter pad = halfWidthMeters * LithologyReachMult + curveAmpMeters.Abs();
            MinXMeters = Meter.Min(axMeters, bxMeters) - pad;
            MaxXMeters = Meter.Max(axMeters, bxMeters) + pad;
            MinZMeters = Meter.Min(azMeters, bzMeters) - pad;
            MaxZMeters = Meter.Max(azMeters, bzMeters) + pad;
        }

        public bool Overlaps(Meter minX, Meter minZ, Meter maxX, Meter maxZ)
            => MaxXMeters >= minX && MinXMeters <= maxX && MaxZMeters >= minZ && MinZMeters <= maxZ;

        public bool ContainsPoint(Meter xMeters, Meter zMeters)
            => xMeters >= MinXMeters && xMeters <= MaxXMeters && zMeters >= MinZMeters && zMeters <= MaxZMeters;

        public Meter DistanceFrom(Meter pxMeters, Meter pzMeters)
        {
            if (InvAbLenSqPerM2 <= Fraction.Zero)
                return Meter.Hypot(pxMeters - AxMeters, pzMeters - AzMeters);

            Fraction apx = (pxMeters - AxMeters).Meters();
            Fraction apz = (pzMeters - AzMeters).Meters();
            Fraction t = ((apx * AbxMeters.Meters() + apz * AbzMeters.Meters()) * InvAbLenSqPerM2).Limit01();
            Fraction piT = Pi * t;
            Meter offset = CurveAmpMeters * (piT + CurvePhaseRad.Radians()).Sin() * piT.Sin();
            Meter cx = AxMeters + AbxMeters * t + offset * NormalXFrac;
            Meter cz = AzMeters + AbzMeters * t + offset * NormalZFrac;
            return Meter.Hypot(pxMeters - cx, pzMeters - cz);
        }
    }

    internal readonly struct LithologyRibSegment
    {
        public readonly CurvedSegmentGeometry Geom;
        public readonly PressureMpa PeakBoostMpa;

        public LithologyRibSegment(CurvedSegmentGeometry geom, PressureMpa peakBoostMpa)
        {
            Geom = geom;
            PeakBoostMpa = peakBoostMpa;
        }

        public LithologyRibExport ToExport() => new(
            Geom.AxMeters, Geom.AzMeters, Geom.AbxMeters, Geom.AbzMeters,
            Geom.InvAbLenSqPerM2, Geom.NormalXFrac, Geom.NormalZFrac,
            Geom.HalfWidthMeters, PeakBoostMpa,
            Geom.CurveAmpMeters, Geom.CurvePhaseRad,
            Geom.MinXMeters, Geom.MaxXMeters, Geom.MinZMeters, Geom.MaxZMeters);
    }

    internal readonly struct LithologyFaultSegment
    {
        public readonly CurvedSegmentGeometry Geom;
        public readonly Fraction PeakWeakFrac;

        public LithologyFaultSegment(CurvedSegmentGeometry geom, Fraction peakWeakFrac)
        {
            Geom = geom;
            PeakWeakFrac = peakWeakFrac;
        }

        public LithologyFaultExport ToExport() => new(
            Geom.AxMeters, Geom.AzMeters, Geom.AbxMeters, Geom.AbzMeters,
            Geom.InvAbLenSqPerM2, Geom.NormalXFrac, Geom.NormalZFrac,
            Geom.HalfWidthMeters, PeakWeakFrac,
            Geom.CurveAmpMeters, Geom.CurvePhaseRad,
            Geom.MinXMeters, Geom.MaxXMeters, Geom.MinZMeters, Geom.MaxZMeters);
    }

    internal sealed class TileLithologyContext
    {
        private readonly LithologyRibSegment[] _ribs;
        private readonly LithologyFaultSegment[] _faults;

        internal TileLithologyContext(LithologyRibSegment[] ribs, LithologyFaultSegment[] faults)
        {
            _ribs = ribs;
            _faults = faults;
        }

        internal ReadOnlySpan<LithologyRibSegment> Ribs => _ribs;
        internal ReadOnlySpan<LithologyFaultSegment> Faults => _faults;
    }

    /// <summary>
    /// Deterministically exports all granite dike ribs and fracture/fault segments overlapping
    /// [<paramref name="minXMeters"/>, <paramref name="maxXMeters"/>] x [<paramref name="minZMeters"/>, <paramref name="maxZMeters"/>]
    /// for single-source CPU/GPU Stage B lithology parity.
    /// </summary>
    public void ExportTileLithologySegments(
        Meter minXMeters,
        Meter minZMeters,
        Meter maxXMeters,
        Meter maxZMeters,
        out LithologyRibExport[] ribs,
        out LithologyFaultExport[] faults)
    {
        TileLithologyContext ctx = CreateTileLithologyContext(minXMeters, minZMeters, maxXMeters, maxZMeters);
        ReadOnlySpan<LithologyRibSegment> ribSpan = ctx.Ribs;
        ReadOnlySpan<LithologyFaultSegment> faultSpan = ctx.Faults;

        ribs = ribSpan.Length == 0 ? Array.Empty<LithologyRibExport>() : new LithologyRibExport[ribSpan.Length];
        for (int i = 0; i < ribSpan.Length; i++)
            ribs[i] = ribSpan[i].ToExport();

        faults = faultSpan.Length == 0 ? Array.Empty<LithologyFaultExport>() : new LithologyFaultExport[faultSpan.Length];
        for (int i = 0; i < faultSpan.Length; i++)
            faults[i] = faultSpan[i].ToExport();
    }

    internal TileLithologyContext CreateTileLithologyContext(
        Meter minXMeters,
        Meter minZMeters,
        Meter maxXMeters,
        Meter maxZMeters)
    {
        int minCx = (minXMeters / LithologyCellSpanMeters).FloorToInt() - 1;
        int maxCx = (maxXMeters / LithologyCellSpanMeters).FloorToInt() + 1;
        int minCz = (minZMeters / LithologyCellSpanMeters).FloorToInt() - 1;
        int maxCz = (maxZMeters / LithologyCellSpanMeters).FloorToInt() + 1;

        var ribs = new List<LithologyRibSegment>(8);
        var faults = new List<LithologyFaultSegment>(8);

        for (int cz = minCz; cz <= maxCz; cz++)
        {
            for (int cx = minCx; cx <= maxCx; cx++)
            {
                if (TryBuildCellRib(cx, cz, out LithologyRibSegment ribSeg)
                    && ribSeg.Geom.Overlaps(minXMeters, minZMeters, maxXMeters, maxZMeters))
                {
                    ribs.Add(ribSeg);
                }

                if (TryBuildCellFault(cx, cz, out LithologyFaultSegment faultSeg)
                    && faultSeg.Geom.Overlaps(minXMeters, minZMeters, maxXMeters, maxZMeters))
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

        Meter ox = LithologyCellSpanMeters * Fraction.Of(cx);
        Meter oz = LithologyCellSpanMeters * Fraction.Of(cz);
        Meter ax = ox + LithologyCellSpanMeters * HashCellUnitFrac(Seed, cx, cz, 12);
        Meter az = oz + LithologyCellSpanMeters * (Fraction.Of(0.05) + Fraction.Of(0.25) * HashCellUnitFrac(Seed, cx, cz, 13));
        Meter bx = ox + LithologyCellSpanMeters * HashCellUnitFrac(Seed, cx, cz, 14);
        Meter bz = oz + LithologyCellSpanMeters * (Fraction.Of(0.70) + Fraction.Of(0.25) * HashCellUnitFrac(Seed, cx, cz, 15));
        Meter halfW = Meter.Create(10.0) + Meter.Create(6.0) * HashCellUnitFrac(Seed, cx, cz, 16);
        PressureMpa peakMpa = PressureMpa.Mpa(12.8) + PressureMpa.Mpa(2.0) * HashCellUnitFrac(Seed, cx, cz, 17);
        Meter curveAmp = Meter.Create(8.0) * (HashCellUnitFrac(Seed, cx, cz, 19) - HalfFrac);
        AngleRad curvePhase = AngleRad.Radians(Pi * HashCellUnitFrac(Seed, cx, cz, 20));

        seg = new LithologyRibSegment(
            new CurvedSegmentGeometry(ax, az, bx, bz, halfW, curveAmp, curvePhase),
            peakMpa - HostStrengthBaseMpa);
        return true;
    }

    private bool TryBuildCellFault(int cx, int cz, out LithologyFaultSegment seg)
    {
        if (HashCellUnitFrac(Seed, cx, cz, 31) >= Fraction.Of(0.65))
        {
            seg = default;
            return false;
        }

        Meter ox = LithologyCellSpanMeters * Fraction.Of(cx);
        Meter oz = LithologyCellSpanMeters * Fraction.Of(cz);
        Meter ax = ox + LithologyCellSpanMeters * (Fraction.Of(0.05) + Fraction.Of(0.25) * HashCellUnitFrac(Seed, cx, cz, 32));
        Meter az = oz + LithologyCellSpanMeters * HashCellUnitFrac(Seed, cx, cz, 33);
        Meter bx = ox + LithologyCellSpanMeters * (Fraction.Of(0.70) + Fraction.Of(0.25) * HashCellUnitFrac(Seed, cx, cz, 34));
        Meter bz = oz + LithologyCellSpanMeters * HashCellUnitFrac(Seed, cx, cz, 35);
        Meter halfW = Meter.Create(8.5) + Meter.Create(5.5) * HashCellUnitFrac(Seed, cx, cz, 36);
        Fraction peakWeak = Fraction.Of(0.87) + Fraction.Of(0.08) * HashCellUnitFrac(Seed, cx, cz, 37);
        Meter wanderAmp = Meter.Create(7.0) * (HashCellUnitFrac(Seed, cx, cz, 38) - HalfFrac);
        AngleRad wanderPhase = AngleRad.Radians(TwoPi * HashCellUnitFrac(Seed, cx, cz, 39));

        seg = new LithologyFaultSegment(
            new CurvedSegmentGeometry(ax, az, bx, bz, halfW, wanderAmp, wanderPhase),
            peakWeak);
        return true;
    }

    internal void SampleTileGeologyFast(
        TileLithologyContext ctx,
        Meter xMeters,
        Meter zMeters,
        Meter centerSurfaceMeters,
        Fraction slopeMagFrac,
        CurvaturePerMeter laplacianPerMeter,
        Fraction northnessFrac,
        out Meter regolithDepthMeters,
        out Meter baseGrainD50Meters)
    {
        PressureMpa peakRibBoost = PressureMpa.Zero;
        ReadOnlySpan<LithologyRibSegment> ribs = ctx.Ribs;
        for (int i = 0; i < ribs.Length; i++)
        {
            ref readonly LithologyRibSegment seg = ref ribs[i];
            if (!seg.Geom.ContainsPoint(xMeters, zMeters))
                continue;
            AccumulateRibSegment(xMeters, zMeters, in seg, ref peakRibBoost);
        }

        Fraction maxFracture = Fraction.Zero;
        Fraction combinedFracture = Fraction.Zero;
        ReadOnlySpan<LithologyFaultSegment> faults = ctx.Faults;
        for (int i = 0; i < faults.Length; i++)
        {
            ref readonly LithologyFaultSegment seg = ref faults[i];
            if (!seg.Geom.ContainsPoint(xMeters, zMeters))
                continue;
            AccumulateFaultSegment(xMeters, zMeters, in seg, ref maxFracture, ref combinedFracture);
        }

        Fraction fractureIntensity = Fraction.Max(maxFracture, combinedFracture).Limit01();
        EvaluateRockStrengthAndFracture(
            xMeters, zMeters, peakRibBoost, fractureIntensity,
            out _, out Fraction fractureWeaknessFrac);

        Meter effectiveAslMeters = SampleEffectiveAslMeters(centerSurfaceMeters);
        regolithDepthMeters = ComputeRegolithDepthMeters(
            xMeters, zMeters, effectiveAslMeters,
            slopeMagFrac, laplacianPerMeter, northnessFrac, fractureWeaknessFrac,
            out Fraction tillWeightFrac);
        baseGrainD50Meters = ComputeBaseGrainD50Meters(
            effectiveAslMeters, slopeMagFrac, peakRibBoost, tillWeightFrac);
    }

    private static void AccumulateRibSegment(
        Meter xMeters,
        Meter zMeters,
        in LithologyRibSegment seg,
        ref PressureMpa peakRibBoost)
    {
        Meter dist = seg.Geom.DistanceFrom(xMeters, zMeters);
        Fraction ratio = dist / seg.Geom.HalfWidthMeters;
        Fraction mask = (-(ratio * ratio)).Exp();
        PressureMpa boost = seg.PeakBoostMpa * mask;
        if (boost > peakRibBoost)
            peakRibBoost = boost;
    }

    private static void AccumulateFaultSegment(
        Meter xMeters,
        Meter zMeters,
        in LithologyFaultSegment seg,
        ref Fraction maxFracture,
        ref Fraction combinedFracture)
    {
        Meter dist = seg.Geom.DistanceFrom(xMeters, zMeters);
        Fraction ratio = dist / seg.Geom.HalfWidthMeters;
        Fraction intensity = seg.PeakWeakFrac * (-(ratio * ratio)).Exp();
        if (intensity > maxFracture)
            maxFracture = intensity;
        combinedFracture = combinedFracture + intensity * (Fraction.One - combinedFracture);
    }

    private void EvaluateRockStrengthAndFracture(
        Meter xMeters,
        Meter zMeters,
        PressureMpa peakRibBoostMpa,
        Fraction fractureIntensity,
        out PressureMpa tensileMpa,
        out Fraction fractureWeaknessFrac)
    {
        Fraction x = xMeters.Meters();
        Fraction z = zMeters.Meters();

        // Host biotite gneiss (~8.6-9.8 MPa) + hard granite dikes (12.0-14.8 MPa), weakened across faults.
        PressureMpa hostStrengthMpa = PressureMpa.Mpa(
            HostStrengthBaseMpa.Mpa()
            + HostStrengthAmpMpa.Mpa() * (Fraction.Of(0.018) * x + _phaseARad).Sin() * (Fraction.Of(0.016) * z + _phaseBRad).Cos());
        PressureMpa intactStrengthMpa = hostStrengthMpa + peakRibBoostMpa;
        tensileMpa = (intactStrengthMpa * (Fraction.One - FaultStrengthDropFrac * fractureIntensity))
            .LimitTo(MinTensileMpa, MaxTensileMpa);

        Fraction baseJointing = Fraction.Of(0.04)
            + Fraction.Of(0.05) * (HalfFrac + HalfFrac * (Fraction.Of(0.025) * x + Fraction.Of(0.021) * z + _phaseCRad).Sin());
        fractureWeaknessFrac = (baseJointing + fractureIntensity * (Fraction.One - baseJointing)).Limit01();
    }

    private static Fraction HashCellUnitFrac(int seed, int cx, int cz, int salt)
    {
        unchecked
        {
            ulong z = (ulong)(uint)seed * 0x9E3779B97F4A7C15UL
                    ^ (ulong)(uint)cx * 0xBF58476D1CE4E5B9UL
                    ^ (ulong)(uint)cz * 0x94D049BB133111EBUL
                    ^ (ulong)(uint)salt * 0xD1B54A32D192ED03UL;
            return ModelMath.SplitMix64ToUnitFrac(ModelMath.SplitMix64(z));
        }
    }

    internal RockiesGeologySample SampleAtPrecomputedSurface(
        Meter xMeters,
        Meter zMeters,
        Meter centerSurfaceMeters,
        Fraction slopeMagFrac,
        CurvaturePerMeter laplacianPerMeter,
        Fraction northnessFrac)
        => SampleAtWithSurface(
            xMeters,
            zMeters,
            centerSurfaceMeters,
            slopeMagFrac,
            laplacianPerMeter,
            northnessFrac);

    private RockiesGeologySample SampleAtCore(
        Meter xMeters,
        Meter zMeters,
        Func<Meter, Meter, Meter> elevSampler)
    {
        Meter centerSurface = elevSampler(xMeters, zMeters);

        // Central finite differences on terrain surface for slope, aspect (-Z is North), and curvature.
        Meter elevXMinus = elevSampler(xMeters - FiniteDiffStepMeters, zMeters);
        Meter elevXPlus = elevSampler(xMeters + FiniteDiffStepMeters, zMeters);
        Meter elevZMinus = elevSampler(xMeters, zMeters - FiniteDiffStepMeters);
        Meter elevZPlus = elevSampler(xMeters, zMeters + FiniteDiffStepMeters);

        Meter twoEps = FiniteDiffStepMeters * Fraction.Of(2.0);
        Fraction dx = (elevXPlus - elevXMinus) / twoEps;
        Fraction dz = (elevZPlus - elevZMinus) / twoEps;
        Fraction slopeMag = (dx * dx + dz * dz).Sqrt();

        Fraction epsSq = FiniteDiffStepMeters.Meters() * FiniteDiffStepMeters.Meters();
        Fraction d2x = (elevXPlus + elevXMinus - centerSurface * Fraction.Of(2.0)).Meters() / epsSq;
        Fraction d2z = (elevZPlus + elevZMinus - centerSurface * Fraction.Of(2.0)).Meters() / epsSq;
        CurvaturePerMeter laplacian = CurvaturePerMeter.PerMeter(d2x + d2z);

        // -Z is North: positive dz means slope descends toward North (-Z).
        Fraction northness = dz / (dx * dx + dz * dz + Fraction.Of(0.04)).Sqrt();

        return SampleAtWithSurface(xMeters, zMeters, centerSurface, slopeMag, laplacian, northness);
    }

    private RockiesGeologySample SampleAtWithSurface(
        Meter xMeters,
        Meter zMeters,
        Meter centerSurfaceM,
        Fraction slopeF,
        CurvaturePerMeter laplacian,
        Fraction northF)
    {
        int cx0 = (xMeters / LithologyCellSpanMeters).FloorToInt();
        int cz0 = (zMeters / LithologyCellSpanMeters).FloorToInt();

        PressureMpa peakRibBoost = PressureMpa.Zero;
        Fraction maxFracture = Fraction.Zero;
        Fraction combinedFracture = Fraction.Zero;

        for (int dzCell = -1; dzCell <= 1; dzCell++)
        {
            int cz = cz0 + dzCell;
            for (int dxCell = -1; dxCell <= 1; dxCell++)
            {
                int cx = cx0 + dxCell;
                if (TryBuildCellRib(cx, cz, out LithologyRibSegment ribSeg))
                    AccumulateRibSegment(xMeters, zMeters, in ribSeg, ref peakRibBoost);
                if (TryBuildCellFault(cx, cz, out LithologyFaultSegment faultSeg))
                    AccumulateFaultSegment(xMeters, zMeters, in faultSeg, ref maxFracture, ref combinedFracture);
            }
        }

        Fraction fractureIntensity = Fraction.Max(maxFracture, combinedFracture).Limit01();

        EvaluateRockStrengthAndFracture(
            xMeters, zMeters, peakRibBoost, fractureIntensity,
            out PressureMpa rockTensileStrengthMpa, out Fraction fracWeakF);

        Meter effectiveAsl = SampleEffectiveAslMeters(centerSurfaceM);
        Meter soilThicknessM = ComputeRegolithDepthMeters(
            xMeters, zMeters, effectiveAsl,
            slopeF, laplacian, northF, fracWeakF,
            out Fraction tillWeightF);
        Meter baseGrainD50M = ComputeBaseGrainD50Meters(
            effectiveAsl, slopeF, peakRibBoost, tillWeightF);

        // Geology modifies material properties only (parity with SampleTileGeologyFast and GPU Stage B);
        // bedrock sits directly below the regolith cover so SurfaceElevMeters == centerSurfaceM identically.
        Meter bedrockElev = centerSurfaceM - soilThicknessM;

        Fraction soilCobbleFrac = ComputeSoilCobbleFrac(
            xMeters, zMeters, effectiveAsl,
            slopeF, laplacian, soilThicknessM,
            peakRibBoost, fracWeakF, tillWeightF);

        return new RockiesGeologySample(
            bedrockElevMeters: bedrockElev,
            regolithDepthMeters: soilThicknessM,
            rockTensileStrengthMpa: rockTensileStrengthMpa,
            fractureWeaknessFrac: fracWeakF,
            baseGrainD50Meters: baseGrainD50M,
            effectiveAslMeters: effectiveAsl,
            soilCobbleFrac: soilCobbleFrac);
    }

    public Meter SampleEffectiveAslMeters(Meter localElevMeters)
        => _valleyDatumAslMeters + localElevMeters;

    /// <summary>
    /// Deterministically populates <paramref name="destination"/> with all residual corestones
    /// belonging to the single centered L3 (54 m) world cell (<paramref name="cx"/>, <paramref name="cz"/>).
    /// </summary>
    public void CollectBuriedBouldersInL3Cell(
        int cx,
        int cz,
        List<GeologyBuriedBoulder> destination,
        Func<Meter, Meter, Meter>? surfaceElevationSampler = null)
    {
        if (destination is null)
            throw new ArgumentNullException(nameof(destination));

        GenerateCellBoulders(cx, cz, destination, surfaceElevationSampler);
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

        // Every corestone fits wholly inside its 6 m panel (and thus inside its 54 m L3 cell),
        // so no exterior halo is required; step back exact L3 upper-edge bounds to avoid querying the adjacent cell.
        int minCx = WorldGrid.WorldToCoord(WorldGridLevel.L3, minXMeters);
        int maxCx = WorldGrid.WorldToCoord(WorldGridLevel.L3, maxXMeters);
        if (maxXMeters > minXMeters && maxXMeters == WorldGrid.CoordMinMeters(WorldGridLevel.L3, maxCx))
            maxCx--;

        int minCz = WorldGrid.WorldToCoord(WorldGridLevel.L3, minZMeters);
        int maxCz = WorldGrid.WorldToCoord(WorldGridLevel.L3, maxZMeters);
        if (maxZMeters > minZMeters && maxZMeters == WorldGrid.CoordMinMeters(WorldGridLevel.L3, maxCz))
            maxCz--;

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
        Meter originX = WorldGrid.CoordMinMeters(WorldGridLevel.L3, cx);
        Meter originZ = WorldGrid.CoordMinMeters(WorldGridLevel.L3, cz);

        // Residual corestones in the pre-incision mantle. Axis lengths come
        // from the joint fabric, and the stone cannot exceed either the solid
        // fraction of its parent prism or the depth of weathered bedrock.
        Meter pitch = JointBlock.PanelMeters;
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
            Meter soil = ground.RegolithDepthMeters;
            JointBlock parent = JointBlock.At(Seed, x, z, ground.FractureWeaknessFrac);
            Meter radius = AreaM2.FromRect(parent.LengthMeters, parent.WidthMeters).Sqrt() * HalfFrac;
            Meter height = parent.ThicknessMeters;
            if (height >= soil || height < Meter.Create(0.06) || radius < Meter.Create(0.08)) continue;
            // Count only whole cores within a representative panel. Intersected
            // cores and the fines surrounding them stay in the bulk soil.
            Meter x0 = originX + pitch * Fraction.Of(ix);
            Meter z0 = originZ + pitch * Fraction.Of(iz);
            if (x - radius < x0 || x + radius > x0 + pitch || z - radius < z0 || z + radius > z0 + pitch) continue;
            VolumeM3 coarse = (AreaM2.FromRect(pitch, pitch) * soil) * ground.SoilCobbleFrac;
            VolumeM3 volume = (AreaM2.FromRect(radius, radius) * height) * Fraction.Of(2 * Math.PI / 3);
            if (volume > coarse) continue;
            Meter burial = (soil - height) * JointBlock.Draw(JointBlock.Key(Seed, px, pz, 14));
            cellBoulders.Add(new GeologyBuriedBoulder(
                id, x, z, ground.SurfaceElevMeters - burial - height, radius, height,
                burialMeters: burial, isDeposit: false));
        }
    }

    private Meter ComputeRegolithDepthMeters(
        Meter xMeters,
        Meter zMeters,
        Meter effectiveAslMeters,
        Fraction slopeMag,
        CurvaturePerMeter laplacian,
        Fraction northness,
        Fraction fractureWeaknessFrac,
        out Fraction tillWeight)
    {
        // Hillslope regolith calibrated to Gordon Gulch CZO:
        // ~0.3-0.5 m south-facing (northness < 0), ~0.7-1.1 m north-facing (northness > 0).
        Meter baseHillslope = Meter.Create(0.66);
        Meter aspectDelta = Meter.Create(0.34) * northness;
        Fraction slopeRetention = Fraction.One / (Fraction.One + Fraction.Of(0.55) * slopeMag);
        Meter curvatureAdjustment = Meter.Create(-0.18) * (-laplacian.PerMeter() * Fraction.Of(2.5)).LimitTo(Fraction.Of(-0.45), Fraction.One);
        Fraction alpineMask = ModelMath.SmoothStep(AlpineLowAslMeters, AlpineHighAslMeters, effectiveAslMeters);
        Meter alpineThinning = Meter.Create(-0.22) * alpineMask;
        Meter fractureWeathering = Meter.Create(0.22) * fractureWeaknessFrac;

        Meter regolithMeters =
            ((baseHillslope + aspectDelta) * slopeRetention +
            curvatureAdjustment +
            alpineThinning +
            fractureWeathering).LimitTo(Meter.Create(0.18), Meter.Create(1.25));

        // Pinedale glacial till & lower-valley alluvium in low-gradient valley floors.
        Fraction valleyFloorWeight = Fraction.One - ModelMath.SmoothStep(ValleyLowAslMeters, ValleyHighAslMeters, effectiveAslMeters);
        Fraction slopeRatio = slopeMag / Fraction.Of(0.28);
        Fraction gentleSlopeWeight = (-(slopeRatio * slopeRatio)).Exp();
        tillWeight = valleyFloorWeight * gentleSlopeWeight;

        Fraction tillHummock = Fraction.One
            + Fraction.Of(0.12)
            * (Fraction.Of(0.09) * xMeters.Meters() + _phaseBRad).Sin()
            * (Fraction.Of(0.11) * zMeters.Meters() + _phaseCRad).Cos();
        Meter tillMeters = Meter.Create(1.72) * (tillWeight * tillHummock);

        return (regolithMeters + tillMeters).LimitTo(Meter.Create(0.18), Meter.Create(2.80));
    }

    private static Meter ComputeBaseGrainD50Meters(
        Meter effectiveAslMeters,
        Fraction slopeMag,
        PressureMpa ribStrengthBoostMpa,
        Fraction tillWeight)
    {
        Fraction alluvialMask = Fraction.One - ModelMath.SmoothStep(ValleyLowAslMeters, AlluvialHighAslMeters, effectiveAslMeters);
        Fraction slopeRatio = slopeMag / Fraction.Of(0.22);
        Fraction alluvialFloorWeight = alluvialMask * (-(slopeRatio * slopeRatio)).Exp();
        Fraction rockySlopeWeight = (slopeMag * Fraction.Of(1.15) + (ribStrengthBoostMpa / RibBoostNormScaleMpa).Limit01() * Fraction.Of(0.45)).Limit01();
        Fraction coarseMix = (Fraction.Of(0.55) * rockySlopeWeight
            + Fraction.Of(0.35) * (Fraction.One - alluvialFloorWeight)
            + Fraction.Of(0.20) * tillWeight * (Fraction.One - alluvialFloorWeight)).Limit01();
        return Meter.Create(0.005) + Meter.Create(0.019) * coarseMix;
    }

    private Fraction ComputeSoilCobbleFrac(
        Meter xMeters,
        Meter zMeters,
        Meter effectiveAslMeters,
        Fraction slopeMag,
        CurvaturePerMeter laplacian,
        Meter soilThicknessMeters,
        PressureMpa ribStrengthBoostMpa,
        Fraction fractureWeaknessFrac,
        Fraction tillWeight)
    {
        // Deep concave valley meadow alluvium (~0.10-0.22): low elevation, gentle slope, thick fine fill.
        Fraction lowValley = Fraction.One - ModelMath.SmoothStep(ValleyLowAslMeters, AlluvialHighAslMeters, effectiveAslMeters);
        Fraction slopeRatioFlat = slopeMag / Fraction.Of(0.15);
        Fraction flatSlope = (-(slopeRatioFlat * slopeRatioFlat)).Exp();
        Fraction deepFill = ModelMath.SmoothStep(Meter.Create(0.85), Meter.Create(1.85), soilThicknessMeters);
        // Positive Laplacian = concave valley (ramps 0.75 on convex ridges to 1.0 in concave valleys).
        Fraction concaveBias = Fraction.Of(0.75)
            + Fraction.Of(0.25) * ModelMath.SmoothStep(Fraction.Of(-0.02), Fraction.Of(0.08), laplacian.PerMeter());
        Fraction alluvialMeadowWeight = (lowValley * flatSlope * deepFill * concaveBias).Limit01();

        // Forested colluvial hillslopes and Pinedale glacial till (~0.35-0.65).
        Fraction colluvialSlope = ModelMath.SmoothStep(Fraction.Of(0.10), Fraction.Of(0.46), slopeMag);
        Fraction moraineTillWeight = tillWeight * (Fraction.One - alluvialMeadowWeight);

        // Talus aprons, granite dike exposures, and thin alpine ridge soils (~0.65-0.90).
        Fraction talusSlope = ModelMath.SmoothStep(Fraction.Of(0.45), Fraction.Of(0.85), slopeMag);
        Fraction thinRegolith = Fraction.One - ModelMath.SmoothStep(Meter.Create(0.20), Meter.Create(0.75), soilThicknessMeters);
        Fraction alpineZone = ModelMath.SmoothStep(AlpineLowAslMeters, AlpineHighAslMeters, effectiveAslMeters);
        Fraction ribExposure = (ribStrengthBoostMpa / RibBoostNormScaleMpa).Limit01();

        Fraction textureRipple = Fraction.Of(0.035)
            * (xMeters.Meters() * Fraction.Of(0.052) + _phaseARad).Sin()
            * (zMeters.Meters() * Fraction.Of(0.047) + _phaseBRad).Cos();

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
