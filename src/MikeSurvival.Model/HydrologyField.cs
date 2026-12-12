using System;
using System.Collections.Generic;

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
/// Hydrology facade over <see cref="TerrainField"/> combining Stage A glacial cirque tarns,
/// Stage B continuous 2 m stream channels, and closed-form mountain open-channel hydraulics
/// (Hey &amp; Thorne 1986; Rickenmann &amp; Recking 2011; Chow 1959).
/// </summary>
public sealed class HydrologyField
{
    // Minimum resolvable incised alluvial bed half-width (1.30 m full channel trough) so 1 m terrain
    // meshes resolve a continuous smooth channel without sub-Nyquist jagged ridges [D].
    internal static readonly Fraction MinResolvableBedHalfWidthFraction = Fraction.Of(0.65);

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
    private static readonly Fraction F1_5 = Fraction.Of(1.5);
    private static readonly Fraction F3 = Fraction.Of(3.0);
    private static readonly Fraction F8 = Fraction.Of(8.0);
    private static readonly DischargeM3PerSec HydMinPosQ = DischargeM3PerSec.M3PerSec(1e-6);
    private static readonly ChannelSlope HydMinPosSlope = ChannelSlope.Ratio(1e-5);

    private static readonly SpeedMps LakeDriftSpeed = SpeedMps.Mps(Fraction.Of(0.04));
    private static readonly DischargeM3PerSec LakeMinDischarge = DischargeM3PerSec.M3PerSec(Fraction.Of(0.02));
    private static readonly Meter LakeNominalWidth = WorldGrid.L2Meters;

    private readonly TerrainField _terrain;

    internal HydrologyField(TerrainField terrain)
    {
        _terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
    }

    /// <summary>Evaluates complete hydrology (cirque tarns, rills, creeks, rivers, bed carve, and shoreline wetness) at (X, Z).</summary>
    public WaterSample SampleAt(Meter XMeters, Meter ZMeters)
        => _terrain.SampleStaticWater(XMeters, ZMeters);

    /// <summary>
    /// Samples high-alpine glacial cirque tarns solved in Stage A <see cref="VoronoiRockiesTerrain"/>.
    /// </summary>
    internal bool TrySampleStandingLakeAt(
        Meter xMeters,
        Meter zMeters,
        Meter groundElevMeters,
        Meter bedCarveMeters,
        out WaterSample lakeSample,
        out Fraction lakeShoreWetnessFrac)
    {
        if (!_terrain.VoronoiTerrain.TrySampleCirqueTarnSurfaceAslMeters(xMeters, zMeters, out Meter tarnSurfAslM, out Meter tarnDepthM)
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

    /// <summary>Collects every unique stream sub-segment overlapping [minXMeters, maxXMeters] × [minZMeters, maxZMeters].</summary>
    public void CollectStreamSegmentsInBounds(
        Meter minXMeters,
        Meter minZMeters,
        Meter maxXMeters,
        Meter maxZMeters,
        List<StreamReachSegment> destination)
    {
        if (destination is null) throw new ArgumentNullException(nameof(destination));
        _terrain.LocalFluvialErosion.CollectStreamSegmentsInBounds(minXMeters, minZMeters, maxXMeters, maxZMeters, destination);
    }

    /// <summary>Computes exact point-to-segment nearest flowing stream within <paramref name="maxSearchRadiusMeters"/>.</summary>
    public NearestStreamSample FindNearestStream(
        Meter xMeters,
        Meter zMeters,
        Meter maxSearchRadiusMeters)
        => _terrain.LocalFluvialErosion.FindNearestStream(xMeters, zMeters, maxSearchRadiusMeters);

    /// <summary>
    /// Cell-mean depth of the bankfull parabolic cross-section (width <paramref name="widthMeters"/>, centre depth
    /// <paramref name="centerDepthMeters"/>, Chow 1959 parabola) averaged over one grid cell of side
    /// <paramref name="cellSizeMeters"/> whose centre lies <paramref name="axisOffsetMeters"/> from the channel axis.
    /// Conserves the sub-grid cross-section area (A = W D = Q / V): the thalweg cell of a channel narrower than a cell
    /// holds (2/3) H W / dx, a wide channel holds H (1 - (dx / W)^2 / 3). Zero beyond W/2 + dx/2.
    /// </summary>
    public static Meter CellMeanBankfullDepth(
        Meter widthMeters,
        Meter centerDepthMeters,
        Meter cellSizeMeters,
        Meter axisOffsetMeters)
    {
        Fraction b = widthMeters.Meters() * Fraction.Of(0.5);
        if (b <= Fraction.Zero) return Meter.Zero;
        Fraction half = cellSizeMeters.Meters() * Fraction.Of(0.5);
        Fraction r = axisOffsetMeters.Meters().Abs();
        Fraction lo = Fraction.Max(r - half, Fraction.Zero - b);
        Fraction hi = Fraction.Min(r + half, b);
        if (hi <= lo) return Meter.Zero;
        Fraction inv3b2 = Fraction.One / (Fraction.Of(3.0) * b * b);
        Fraction primHi = hi - hi * hi * hi * inv3b2;
        Fraction primLo = lo - lo * lo * lo * inv3b2;
        return Meter.Meters(centerDepthMeters.Meters() * (primHi - primLo) / cellSizeMeters.Meters());
    }

    /// <summary>Rickenmann &amp; Recking (2011) velocity law coefficient (shared verbatim with Stage B GLSL).</summary>
    public static Fraction RrCoefficient => FRrCoeff;
    /// <summary>Rickenmann &amp; Recking (2011) low-q** exponent.</summary>
    public static Fraction RrLowExponent => FRrExpLow;
    /// <summary>Rickenmann &amp; Recking (2011) transition q** (dimensionless).</summary>
    public static Fraction RrTransitionQStar => FRrTransQ;
    /// <summary>Rickenmann &amp; Recking (2011) transition power.</summary>
    public static Fraction RrTransitionPower => FRrTransPow;
    /// <summary>Rickenmann &amp; Recking (2011) transition exponent.</summary>
    public static Fraction RrTransitionExponent => FRrTransExp;
    /// <summary>Colorado Front Range cobble-boulder D84 (Jarrett 1984).</summary>
    public static Meter RrD84 => Meter.Meters(FRrD84Meters);

    /// <summary>
    /// Solves published mountain open-channel hydraulic geometry for discharge Q and bed slope S:
    /// - Hey &amp; Thorne (1986) Type III gravel/cobble width: W = 2.73 * Q^0.50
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
}
