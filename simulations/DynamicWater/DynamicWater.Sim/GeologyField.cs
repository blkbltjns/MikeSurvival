using System;
using System.Collections.Generic;

namespace DynamicWater.Sim;

/// <summary>Static geologic and regolith properties sampled at a world (X, Z) point.</summary>
public readonly struct GeologySample
{
    public double BedrockElevMeters { get; }
    public double InitialSoilThicknessMeters { get; }
    public double SurfaceElevMeters => BedrockElevMeters + InitialSoilThicknessMeters;
    public double RockTensileStrengthMpa { get; }
    public double FractureWeaknessFrac { get; }
    public double BedrockErodibilityFactor { get; }
    public double BaseGrainD50Meters { get; }
    public double EffectiveAslMeters { get; }

    public GeologySample(
        double bedrockElevMeters,
        double initialSoilThicknessMeters,
        double rockTensileStrengthMpa,
        double fractureWeaknessFrac,
        double baseGrainD50Meters,
        double effectiveAslMeters)
    {
        BedrockElevMeters = bedrockElevMeters;
        InitialSoilThicknessMeters = Math.Max(0.0, initialSoilThicknessMeters);
        RockTensileStrengthMpa = Math.Max(0.5, rockTensileStrengthMpa);
        FractureWeaknessFrac = Clamp(fractureWeaknessFrac, 0.0, 1.0);
        BedrockErodibilityFactor = ComputeBedrockErodibilityFactor(RockTensileStrengthMpa, FractureWeaknessFrac);
        BaseGrainD50Meters = Math.Max(0.001, baseGrainD50Meters);
        EffectiveAslMeters = effectiveAslMeters;
    }

    /// <summary>
    /// Computes dimensionless bedrock erodibility anchored to Sklar &amp; Dietrich (2004)
    /// 7.0 MPa baseline (sigma_T^-2 scaling) and Whipple et al. (2000) / Molnar et al. (2007)
    /// fracture-plucking enhancement.
    /// </summary>
    public static double ComputeBedrockErodibilityFactor(double rockTensileStrengthMpa, double fractureWeaknessFrac)
    {
        double clampedStrengthMpa = Math.Max(0.5, rockTensileStrengthMpa);
        double clampedFractureFrac = Clamp(fractureWeaknessFrac, 0.0, 1.0);
        double ratio = 7.0 / clampedStrengthMpa;
        return ratio * ratio * (1.0 + 3.5 * clampedFractureFrac);
    }

    private static double Clamp(double value, double min, double max)
        => value < min ? min : (value > max ? max : value);
}

/// <summary>Immobile glacial-till or colluvial lag boulder embedded in soil or resting on bedrock.</summary>
public sealed class BuriedBoulder
{
    public int Id { get; }
    public double XMeters { get; }
    public double ZMeters { get; }
    public double BaseElevMeters { get; }
    public double RadiusMeters { get; }
    public double HeightMeters { get; }
    public double TopElevMeters => BaseElevMeters + HeightMeters;
    public bool IsExhumed { get; set; }

    public BuriedBoulder(
        int id,
        double xMeters,
        double zMeters,
        double baseElevMeters,
        double radiusMeters,
        double heightMeters,
        bool isExhumed = false)
    {
        Id = id;
        XMeters = xMeters;
        ZMeters = zMeters;
        BaseElevMeters = baseElevMeters;
        RadiusMeters = radiusMeters;
        HeightMeters = heightMeters;
        IsExhumed = isExhumed;
    }
}

/// <summary>Spatial geology, regolith, and buried boulder catalog over a rectangular basin.</summary>
public interface IGeologyField
{
    double WidthMeters { get; }
    double LengthMeters { get; }
    GeologySample SampleAt(double xMeters, double zMeters);
    double SampleEffectiveAslMeters(double localElevMeters);
    IReadOnlyList<BuriedBoulder> BuriedBoulders { get; }
}

/// <summary>
/// Deterministic Colorado Front Range alpine-to-subalpine glaciated basin geology model.
/// Models an uncarved U-shaped cirque and trough (+X = East valley outlet, +Z = South wall),
/// cross-cutting granite dikes, weakened Precambrian/Laramide fracture traces, aspect- and
/// curvature-controlled regolith over Pinedale glacial till, and exhumable lag boulders.
/// </summary>
public sealed class RockiesGeologyField : IGeologyField
{
    private const double MinLocalElevForAslMeters = 3.0;
    private const double MaxLocalElevForAslMeters = 28.0;
    private const double ValleyAslMeters = 3020.0;
    private const double RidgeAslMeters = 3620.0;

    private readonly struct RockRib
    {
        public readonly double StartU;
        public readonly double StartV;
        public readonly double EndU;
        public readonly double EndV;
        public readonly double HalfWidthMeters;
        public readonly double PeakStrengthMpa;
        public readonly double BenchHeightMeters;
        public readonly double CurveAmplitudeMeters;
        public readonly double CurvePhase;

        public RockRib(
            double startU,
            double startV,
            double endU,
            double endV,
            double halfWidthMeters,
            double peakStrengthMpa,
            double benchHeightMeters,
            double curveAmplitudeMeters,
            double curvePhase)
        {
            StartU = startU;
            StartV = startV;
            EndU = endU;
            EndV = endV;
            HalfWidthMeters = halfWidthMeters;
            PeakStrengthMpa = peakStrengthMpa;
            BenchHeightMeters = benchHeightMeters;
            CurveAmplitudeMeters = curveAmplitudeMeters;
            CurvePhase = curvePhase;
        }
    }

    private readonly struct FractureTrace
    {
        public readonly double StartU;
        public readonly double StartV;
        public readonly double EndU;
        public readonly double EndV;
        public readonly double HalfWidthMeters;
        public readonly double PeakWeaknessFrac;
        public readonly double WanderAmplitudeMeters;
        public readonly double WanderPhase;

        public FractureTrace(
            double startU,
            double startV,
            double endU,
            double endV,
            double halfWidthMeters,
            double peakWeaknessFrac,
            double wanderAmplitudeMeters,
            double wanderPhase)
        {
            StartU = startU;
            StartV = startV;
            EndU = endU;
            EndV = endV;
            HalfWidthMeters = halfWidthMeters;
            PeakWeaknessFrac = peakWeaknessFrac;
            WanderAmplitudeMeters = wanderAmplitudeMeters;
            WanderPhase = wanderPhase;
        }
    }

    private readonly RockRib[] _graniteRibs;
    private readonly FractureTrace[] _fractureTraces;
    private readonly double _phaseA;
    private readonly double _phaseB;
    private readonly double _phaseC;
    private readonly IReadOnlyList<BuriedBoulder> _buriedBoulders;

    public double WidthMeters { get; }
    public double LengthMeters { get; }
    public int Seed { get; }
    public IReadOnlyList<BuriedBoulder> BuriedBoulders => _buriedBoulders;

    public RockiesGeologyField(
        double widthMeters = 64.0,
        double lengthMeters = 48.0,
        int seed = 20260412)
    {
        if (widthMeters <= 0.0 || double.IsNaN(widthMeters) || double.IsInfinity(widthMeters))
            throw new ArgumentOutOfRangeException(nameof(widthMeters), "Width must be finite and positive.");
        if (lengthMeters <= 0.0 || double.IsNaN(lengthMeters) || double.IsInfinity(lengthMeters))
            throw new ArgumentOutOfRangeException(nameof(lengthMeters), "Length must be finite and positive.");

        WidthMeters = widthMeters;
        LengthMeters = lengthMeters;
        Seed = seed;

        var rng = new DeterministicRng(seed);
        _phaseA = rng.NextDouble(0.0, 2.0 * Math.PI);
        _phaseB = rng.NextDouble(0.0, 2.0 * Math.PI);
        _phaseC = rng.NextDouble(0.0, 2.0 * Math.PI);

        // 3 oblique crystalline granite dikes crossing the basin to force steps and benches.
        _graniteRibs = new[]
        {
            new RockRib(
                startU: 0.18 + rng.NextDouble(-0.02, 0.02),
                startV: -1.05,
                endU: 0.33 + rng.NextDouble(-0.02, 0.02),
                endV: 1.05,
                halfWidthMeters: 1.85,
                peakStrengthMpa: 14.3,
                benchHeightMeters: 0.72,
                curveAmplitudeMeters: 0.85,
                curvePhase: rng.NextDouble(0.0, Math.PI)),
            new RockRib(
                startU: 0.56 + rng.NextDouble(-0.02, 0.02),
                startV: -1.05,
                endU: 0.43 + rng.NextDouble(-0.02, 0.02),
                endV: 1.05,
                halfWidthMeters: 2.05,
                peakStrengthMpa: 13.8,
                benchHeightMeters: 0.64,
                curveAmplitudeMeters: 0.95,
                curvePhase: rng.NextDouble(0.0, Math.PI)),
            new RockRib(
                startU: 0.71 + rng.NextDouble(-0.02, 0.02),
                startV: -1.05,
                endU: 0.83 + rng.NextDouble(-0.02, 0.02),
                endV: 1.05,
                halfWidthMeters: 1.75,
                peakStrengthMpa: 13.1,
                benchHeightMeters: 0.48,
                curveAmplitudeMeters: 0.75,
                curvePhase: rng.NextDouble(0.0, Math.PI))
        };

        // 2 intersecting Precambrian/Laramide fault and joint traces steering differential weathering.
        _fractureTraces = new[]
        {
            new FractureTrace(
                startU: 0.04,
                startV: -0.44 + rng.NextDouble(-0.05, 0.05),
                endU: 0.96,
                endV: 0.20 + rng.NextDouble(-0.05, 0.05),
                halfWidthMeters: 1.75,
                peakWeaknessFrac: 0.94,
                wanderAmplitudeMeters: 1.15,
                wanderPhase: rng.NextDouble(0.0, 2.0 * Math.PI)),
            new FractureTrace(
                startU: 0.08,
                startV: 0.54 + rng.NextDouble(-0.05, 0.05),
                endU: 0.90,
                endV: -0.34 + rng.NextDouble(-0.05, 0.05),
                halfWidthMeters: 1.65,
                peakWeaknessFrac: 0.90,
                wanderAmplitudeMeters: 1.05,
                wanderPhase: rng.NextDouble(0.0, 2.0 * Math.PI))
        };

        _buriedBoulders = Array.AsReadOnly(GenerateBuriedBoulders(ref rng));
    }

    public GeologySample SampleAt(double xMeters, double zMeters)
    {
        double clampedX = Clamp(xMeters, 0.0, WidthMeters);
        double clampedZ = Clamp(zMeters, 0.0, LengthMeters);

        EvaluateLithology(
            clampedX,
            clampedZ,
            out double ribStrengthBoostMpa,
            out double ribBenchMeters,
            out double fractureIntensity,
            out double bedrockDipMeters);

        double centerBedrock = EvaluateBedrockElev(
            clampedX, clampedZ, ribBenchMeters, bedrockDipMeters);

        // Central finite differences on bedrock elevation for slope, aspect, and curvature.
        const double eps = 0.5;
        double xMinus = Clamp(clampedX - eps, 0.0, WidthMeters);
        double xPlus = Clamp(clampedX + eps, 0.0, WidthMeters);
        double zMinus = Clamp(clampedZ - eps, 0.0, LengthMeters);
        double zPlus = Clamp(clampedZ + eps, 0.0, LengthMeters);

        double elevXMinus = EvaluateBedrockAtPoint(xMinus, clampedZ);
        double elevXPlus = EvaluateBedrockAtPoint(xPlus, clampedZ);
        double elevZMinus = EvaluateBedrockAtPoint(clampedX, zMinus);
        double elevZPlus = EvaluateBedrockAtPoint(clampedX, zPlus);

        double spanX = Math.Max(1e-6, xPlus - xMinus);
        double spanZ = Math.Max(1e-6, zPlus - zMinus);
        double dx = (elevXPlus - elevXMinus) / spanX;
        double dz = (elevZPlus - elevZMinus) / spanZ;
        double slopeMag = Math.Sqrt(dx * dx + dz * dz);

        // Profile/plan curvature proxy: negative = convex ridge crest, positive = concave hollow.
        double d2x = (elevXPlus + elevXMinus - 2.0 * centerBedrock) / (eps * eps);
        double d2z = (elevZPlus + elevZMinus - 2.0 * centerBedrock) / (eps * eps);
        double laplacian = d2x + d2z;

        // +Z is South wall, -Z is North wall: dz > 0 means slope descends toward North (-Z).
        double northness = dz / Math.Sqrt(dx * dx + dz * dz + 0.04);

        double u = clampedX / WidthMeters;
        double halfLength = 0.5 * LengthMeters;
        double v = (clampedZ - halfLength) / halfLength;

        // Host biotite gneiss (~8.6-9.8 MPa) + hard granite dikes (12.5-14.6 MPa), weakened across faults.
        double hostStrengthMpa = 9.1 + 0.55 * Math.Sin(0.16 * clampedX + _phaseA) * Math.Cos(0.14 * clampedZ + _phaseB);
        double intactStrengthMpa = hostStrengthMpa + ribStrengthBoostMpa;
        double rockTensileStrengthMpa = Clamp(intactStrengthMpa * (1.0 - 0.78 * fractureIntensity), 1.8, 15.0);

        double baseJointingFrac = 0.04 + 0.05 * (0.5 + 0.5 * Math.Sin(0.23 * clampedX + 0.19 * clampedZ + _phaseC));
        double fractureWeaknessFrac = Clamp(baseJointingFrac + fractureIntensity * (1.0 - baseJointingFrac), 0.0, 1.0);

        double soilThicknessMeters = ComputeInitialSoilThicknessMeters(
            clampedX,
            clampedZ,
            u,
            v,
            centerBedrock,
            slopeMag,
            laplacian,
            northness,
            fractureWeaknessFrac,
            out double tillWeight);

        double baseGrainD50Meters = ComputeBaseGrainD50Meters(
            u,
            v,
            slopeMag,
            ribStrengthBoostMpa,
            tillWeight);

        double surfaceElevMeters = centerBedrock + soilThicknessMeters;
        double effectiveAslMeters = SampleEffectiveAslMeters(surfaceElevMeters);

        return new GeologySample(
            centerBedrock,
            soilThicknessMeters,
            rockTensileStrengthMpa,
            fractureWeaknessFrac,
            baseGrainD50Meters,
            effectiveAslMeters);
    }

    public double SampleEffectiveAslMeters(double localElevMeters)
    {
        double frac = (localElevMeters - MinLocalElevForAslMeters) /
                      (MaxLocalElevForAslMeters - MinLocalElevForAslMeters);
        return ValleyAslMeters + frac * (RidgeAslMeters - ValleyAslMeters);
    }

    /// <summary>
    /// Returns true when a buried boulder has not yet been marked exhumed and surrounding
    /// bed erosion lowers the bed below TopElevMeters - 0.10 m.
    /// </summary>
    public bool ShouldExhume(BuriedBoulder boulder, double currentBedElevMeters)
    {
        if (boulder is null)
            throw new ArgumentNullException(nameof(boulder));

        return !boulder.IsExhumed && currentBedElevMeters < boulder.TopElevMeters - 0.10;
    }

    private double EvaluateBedrockAtPoint(double xMeters, double zMeters)
    {
        EvaluateLithology(
            xMeters,
            zMeters,
            out _,
            out double ribBenchMeters,
            out _,
            out double bedrockDipMeters);
        return EvaluateBedrockElev(xMeters, zMeters, ribBenchMeters, bedrockDipMeters);
    }

    private double EvaluateBedrockElev(
        double xMeters,
        double zMeters,
        double ribBenchMeters,
        double bedrockDipMeters)
    {
        double u = xMeters / WidthMeters;
        double halfLength = 0.5 * LengthMeters;
        double v = (zMeters - halfLength) / halfLength;
        double absV = Math.Abs(v);

        // Broad uncarved longitudinal spine descending West (headwall) -> East (valley floor).
        double spineElev = 1.8 + 16.0 * Math.Pow(1.0 - u, 1.55) + 3.7 * Math.Exp(-u * u / 0.055);

        // Glacial U-trough cross-section that turns convex at ridge crests (absV > 0.89).
        double troughShape = Math.Pow(absV, 2.3) * (1.8 - 0.8 * absV);
        double wallAmp = 4.6 + 1.2 * (1.0 - u);
        double wallElev = wallAmp * troughShape;

        // Subtle organic bedrock lobes from headwall/flanks (kept smooth so no pre-cut stream channel exists).
        double macroUndulation =
            0.34 * Math.Sin(0.11 * xMeters + _phaseA) * Math.Cos(0.13 * zMeters + _phaseB) +
            0.22 * Math.Cos(0.19 * xMeters - 0.17 * zMeters + _phaseC);

        return spineElev + wallElev + macroUndulation + ribBenchMeters - bedrockDipMeters;
    }

    private void EvaluateLithology(
        double xMeters,
        double zMeters,
        out double ribStrengthBoostMpa,
        out double ribBenchMeters,
        out double fractureIntensity,
        out double bedrockDipMeters)
    {
        double maxRibMask = 0.0;
        double peakRibBoost = 0.0;
        double totalBench = 0.0;

        for (int i = 0; i < _graniteRibs.Length; i++)
        {
            RockRib rib = _graniteRibs[i];
            double dist = DistanceToCurvedSegment(
                xMeters,
                zMeters,
                rib.StartU * WidthMeters,
                (0.5 + 0.5 * rib.StartV) * LengthMeters,
                rib.EndU * WidthMeters,
                (0.5 + 0.5 * rib.EndV) * LengthMeters,
                rib.CurveAmplitudeMeters,
                rib.CurvePhase);

            double ratio = dist / rib.HalfWidthMeters;
            double mask = Math.Exp(-ratio * ratio);
            if (mask > maxRibMask)
            {
                maxRibMask = mask;
                peakRibBoost = (rib.PeakStrengthMpa - 9.1) * mask;
            }
            totalBench += rib.BenchHeightMeters * mask;
        }

        double maxFracture = 0.0;
        double combinedFracture = 0.0;

        for (int i = 0; i < _fractureTraces.Length; i++)
        {
            FractureTrace trace = _fractureTraces[i];
            double dist = DistanceToCurvedSegment(
                xMeters,
                zMeters,
                trace.StartU * WidthMeters,
                (0.5 + 0.5 * trace.StartV) * LengthMeters,
                trace.EndU * WidthMeters,
                (0.5 + 0.5 * trace.EndV) * LengthMeters,
                trace.WanderAmplitudeMeters,
                trace.WanderPhase);

            double ratio = dist / trace.HalfWidthMeters;
            double intensity = trace.PeakWeaknessFrac * Math.Exp(-ratio * ratio);
            if (intensity > maxFracture)
                maxFracture = intensity;
            combinedFracture += intensity * (1.0 - combinedFracture);
        }

        ribStrengthBoostMpa = peakRibBoost;
        ribBenchMeters = totalBench * (1.0 - 0.55 * maxFracture);
        fractureIntensity = Clamp(Math.Max(maxFracture, combinedFracture), 0.0, 1.0);
        bedrockDipMeters = 0.24 * fractureIntensity;
    }

    private double ComputeInitialSoilThicknessMeters(
        double xMeters,
        double zMeters,
        double u,
        double v,
        double bedrockElevMeters,
        double slopeMag,
        double laplacian,
        double northness,
        double fractureWeaknessFrac,
        out double tillWeight)
    {
        // Hillslope regolith calibrated to Gordon Gulch CZO:
        // ~0.3-0.5 m south-facing (northness < 0), ~0.7-1.0+ m north-facing (northness > 0).
        double baseHillslope = 0.65;
        double aspectDelta = 0.32 * northness;
        double slopeRetention = 1.0 / (1.0 + 0.55 * slopeMag);
        double curvatureAdjustment = -0.18 * Clamp(-laplacian * 2.5, -0.45, 1.0);
        double alpineThinning = -0.18 * SmoothStep(15.0, 25.0, bedrockElevMeters);
        double fractureWeathering = 0.22 * fractureWeaknessFrac;

        double regolithMeters =
            (baseHillslope + aspectDelta) * slopeRetention +
            curvatureAdjustment +
            alpineThinning +
            fractureWeathering;

        regolithMeters = Clamp(regolithMeters, 0.18, 1.25);

        // Pinedale glacial till & lower-valley alluvium across the U-shaped lower trough.
        double longWeight = SmoothStep(0.24, 0.70, u);
        double latWeight = Math.Exp(-Math.Pow(Math.Abs(v) / 0.44, 2.4));
        double gentleSlopeWeight = Math.Exp(-Math.Pow(slopeMag / 0.45, 2.0));
        tillWeight = longWeight * latWeight * gentleSlopeWeight;

        double tillHummock = 1.0 + 0.12 * Math.Sin(0.27 * xMeters + _phaseB) * Math.Cos(0.29 * zMeters + _phaseC);
        double tillMeters = 1.72 * tillWeight * tillHummock;

        return Clamp(regolithMeters + tillMeters, 0.18, 2.80);
    }

    private static double ComputeBaseGrainD50Meters(
        double u,
        double v,
        double slopeMag,
        double ribStrengthBoostMpa,
        double tillWeight)
    {
        // Finer alluvium (0.004-0.010 m) along the lower valley floor; coarser (0.012-0.025 m) on rocky slopes/till.
        double alluvialFloorWeight = SmoothStep(0.50, 0.85, u) * Math.Exp(-Math.Pow(Math.Abs(v) / 0.28, 2.2));
        double rockySlopeWeight = Clamp(slopeMag * 1.15 + Clamp(ribStrengthBoostMpa / 5.0, 0.0, 1.0) * 0.45, 0.0, 1.0);
        double coarseMix = Clamp(0.55 * rockySlopeWeight + 0.35 * (1.0 - alluvialFloorWeight) + 0.20 * tillWeight * (1.0 - alluvialFloorWeight), 0.0, 1.0);
        return 0.005 + 0.019 * coarseMix;
    }

    private BuriedBoulder[] GenerateBuriedBoulders(ref DeterministicRng rng)
    {
        const int targetBuriedCount = 20;
        const int targetProtrudingCount = 4;
        var list = new List<BuriedBoulder>(targetBuriedCount + targetProtrudingCount);

        int nextId = 1;
        int attempts = 0;

        // 1) Buried glacial-till boulders across mid-to-lower slopes and valley trough.
        while (list.Count < targetBuriedCount && attempts < 600)
        {
            attempts++;
            double bx = rng.NextDouble(WidthMeters * 0.22, WidthMeters * 0.94);
            double bz = rng.NextDouble(LengthMeters * 0.18, LengthMeters * 0.82);

            GeologySample sample = SampleAt(bx, bz);
            if (sample.InitialSoilThicknessMeters < 0.65)
                continue;

            double radiusMeters = rng.NextDouble(0.45, 1.25);
            if (HasOverlap(list, bx, bz, radiusMeters, marginMeters: 0.55))
                continue;

            double maxAllowableHeight = Math.Min(0.95, sample.InitialSoilThicknessMeters - 0.14);
            if (maxAllowableHeight < 0.40)
                continue;

            double heightMeters = rng.NextDouble(0.40, maxAllowableHeight);
            double maxBurialDepth = Math.Min(0.90, sample.InitialSoilThicknessMeters - heightMeters - 0.02);
            if (maxBurialDepth < 0.08)
                continue;

            double burialDepth = rng.NextDouble(0.08, maxBurialDepth);
            double topElev = sample.SurfaceElevMeters - burialDepth;
            double baseElev = topElev - heightMeters;

            if (baseElev < sample.BedrockElevMeters + 0.01)
                continue;

            list.Add(new BuriedBoulder(
                nextId++,
                bx,
                bz,
                baseElev,
                radiusMeters,
                heightMeters,
                isExhumed: false));
        }

        // 2) Partially protruding lag boulders on steeper upper/mid rocky chutes (present on Day 1).
        int protrudingAdded = 0;
        int chuteAttempts = 0;
        while (protrudingAdded < targetProtrudingCount && chuteAttempts < 300)
        {
            chuteAttempts++;
            double bx = rng.NextDouble(WidthMeters * 0.14, WidthMeters * 0.58);
            double sideSign = (protrudingAdded % 2 == 0) ? -1.0 : 1.0;
            double bz = LengthMeters * 0.5 + sideSign * rng.NextDouble(LengthMeters * 0.14, LengthMeters * 0.34);

            GeologySample sample = SampleAt(bx, bz);
            double radiusMeters = rng.NextDouble(0.50, 1.15);
            if (HasOverlap(list, bx, bz, radiusMeters, marginMeters: 0.60))
                continue;

            double minHeightForProtrusion = Math.Max(0.48, sample.InitialSoilThicknessMeters + 0.16);
            if (minHeightForProtrusion > 0.95)
                continue;

            double heightMeters = rng.NextDouble(minHeightForProtrusion, 0.95);
            double baseElev = sample.BedrockElevMeters + 0.02;

            list.Add(new BuriedBoulder(
                nextId++,
                bx,
                bz,
                baseElev,
                radiusMeters,
                heightMeters,
                isExhumed: true));
            protrudingAdded++;
        }

        return list.ToArray();
    }

    private static bool HasOverlap(
        List<BuriedBoulder> existing,
        double xMeters,
        double zMeters,
        double radiusMeters,
        double marginMeters)
    {
        for (int i = 0; i < existing.Count; i++)
        {
            BuriedBoulder other = existing[i];
            double dx = xMeters - other.XMeters;
            double dz = zMeters - other.ZMeters;
            double minDist = radiusMeters + other.RadiusMeters + marginMeters;
            if (dx * dx + dz * dz < minDist * minDist)
                return true;
        }
        return false;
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
        double t = Clamp((apx * abx + apz * abz) / abLenSq, 0.0, 1.0);

        double abLen = Math.Sqrt(abLenSq);
        double nx = -abz / abLen;
        double nz = abx / abLen;

        // Lateral curve vanishes at segment endpoints for clean domain-spanning continuity.
        double offset = curveAmpMeters * Math.Sin(Math.PI * t + curvePhase) * Math.Sin(Math.PI * t);
        double cx = ax + t * abx + offset * nx;
        double cz = az + t * abz + offset * nz;

        double dx = px - cx;
        double dz = pz - cz;
        return Math.Sqrt(dx * dx + dz * dz);
    }

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        double t = Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    private static double Clamp(double value, double min, double max)
        => value < min ? min : (value > max ? max : value);

    private struct DeterministicRng
    {
        private ulong _state;

        public DeterministicRng(int seed)
        {
            _state = unchecked((ulong)(long)seed) ^ 0x9E3779B97F4A7C15UL;
            if (_state == 0UL)
                _state = 0xD1B54A32D192ED03UL;
        }

        public double NextDouble(double minInclusive, double maxExclusive)
        {
            double unit = NextUnitDouble();
            return minInclusive + unit * (maxExclusive - minInclusive);
        }

        private double NextUnitDouble()
        {
            _state += 0x9E3779B97F4A7C15UL;
            ulong z = _state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            z ^= z >> 31;
            return (z >> 11) * (1.0 / (1UL << 53));
        }
    }
}
