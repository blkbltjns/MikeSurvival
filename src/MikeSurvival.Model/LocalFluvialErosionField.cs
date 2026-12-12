using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>Equilibrated two-layer regolith/bedrock and open-channel fluvial sample at a world (X, Z) coordinate.</summary>
public readonly struct LocalFluvialSample
{
    public Meter SurfaceElevMeters { get; }
    public Meter RegolithThicknessMeters { get; }
    public Meter BedrockElevMeters { get; }
    public DischargeM3PerSec DischargeM3PerSec { get; }
    public Meter WaterSurfaceMeters { get; }
    public Meter WaterDepthMeters { get; }
    public Meter ChannelHalfWidthMeters { get; }
    public Fraction FlowDirX { get; }
    public Fraction FlowDirZ { get; }
    public Fraction WetnessFrac { get; }
    public Meter BedCarveMeters { get; }
    public Meter DistToWaterMeters { get; }
    public SpeedMps CurrentSpeedMps { get; }
    public ChannelSlope SlopeFrac { get; }
    public FroudeNumber FroudeNumber { get; }
    public Meter BaseGrainD50Meters { get; }
    public Fraction BedrockErodibilityFrac { get; }
    public Fraction FractureWeaknessFrac { get; }
    internal bool IsStandingPond { get; }

    public bool IsSubmerged => WaterDepthMeters > Meter.Zero && DischargeM3PerSec > DischargeM3PerSec.Zero;

    public LocalFluvialSample(
        Meter surfaceElevMeters,
        Meter regolithThicknessMeters,
        Meter bedrockElevMeters,
        DischargeM3PerSec dischargeM3PerSec,
        Meter waterSurfaceMeters,
        Meter waterDepthMeters,
        Meter channelHalfWidthMeters,
        Fraction flowDirX,
        Fraction flowDirZ,
        Fraction wetnessFrac,
        Meter bedCarveMeters,
        Meter distToWaterMeters,
        SpeedMps currentSpeedMps,
        ChannelSlope slopeFrac,
        FroudeNumber froudeNumber,
        Meter baseGrainD50Meters,
        Fraction bedrockErodibilityFrac,
        Fraction fractureWeaknessFrac)
        : this(
            surfaceElevMeters, regolithThicknessMeters, bedrockElevMeters,
            dischargeM3PerSec, waterSurfaceMeters, waterDepthMeters, channelHalfWidthMeters,
            flowDirX, flowDirZ, wetnessFrac, bedCarveMeters, distToWaterMeters,
            currentSpeedMps, slopeFrac, froudeNumber, baseGrainD50Meters,
            bedrockErodibilityFrac, fractureWeaknessFrac, isStandingPond: false)
    {
    }

    internal LocalFluvialSample(
        Meter surfaceElevMeters,
        Meter regolithThicknessMeters,
        Meter bedrockElevMeters,
        DischargeM3PerSec dischargeM3PerSec,
        Meter waterSurfaceMeters,
        Meter waterDepthMeters,
        Meter channelHalfWidthMeters,
        Fraction flowDirX,
        Fraction flowDirZ,
        Fraction wetnessFrac,
        Meter bedCarveMeters,
        Meter distToWaterMeters,
        SpeedMps currentSpeedMps,
        ChannelSlope slopeFrac,
        FroudeNumber froudeNumber,
        Meter baseGrainD50Meters,
        Fraction bedrockErodibilityFrac,
        Fraction fractureWeaknessFrac,
        bool isStandingPond)
    {
        SurfaceElevMeters = surfaceElevMeters;
        RegolithThicknessMeters = regolithThicknessMeters;
        BedrockElevMeters = bedrockElevMeters;
        DischargeM3PerSec = dischargeM3PerSec;
        WaterSurfaceMeters = waterSurfaceMeters;
        WaterDepthMeters = waterDepthMeters;
        ChannelHalfWidthMeters = channelHalfWidthMeters;
        FlowDirX = flowDirX;
        FlowDirZ = flowDirZ;
        WetnessFrac = wetnessFrac;
        BedCarveMeters = bedCarveMeters;
        DistToWaterMeters = distToWaterMeters;
        CurrentSpeedMps = currentSpeedMps;
        SlopeFrac = slopeFrac;
        FroudeNumber = froudeNumber;
        BaseGrainD50Meters = baseGrainD50Meters;
        BedrockErodibilityFrac = bedrockErodibilityFrac;
        FractureWeaknessFrac = fractureWeaknessFrac;
        IsStandingPond = isStandingPond;
    }
}

/// <summary>
/// Continuous 2 m natural sub-basin Stage B fluvial erosion-to-equilibrium facade backed by
/// <see cref="StageBCoverageManager"/> (SPACE two-layer regolith/bedrock incision, nonlinear
/// Roering hillslope diffusion, and open-channel hydraulics).
/// </summary>
public sealed class LocalFluvialErosionField
{
    public static readonly Meter LocalTileCoreSpanMeters = WorldGrid.L3Meters; // 54 m
    public static readonly Meter LocalCellSizeMeters = WorldGrid.L0Meters;     // 2 m
    public static readonly Meter MesoCellSizeMeters = WorldGrid.L2Meters;      // 18 m

    private static readonly DischargeM3PerSec CreekBaseQM3PerSec = DischargeM3PerSec.M3PerSec(Fraction.Of(0.10));
    private static readonly DischargeM3PerSec RiverBaseQM3PerSec = DischargeM3PerSec.M3PerSec(Fraction.Of(0.65));
    private static readonly Meter MinChannelWidthMeters = Meter.Create(0.35);
    private static readonly Meter StandingPondNominalWidthMeters = Meter.Create(4.0);
    private static readonly Fraction F2 = Fraction.Of(2.0);

    /// <summary>Continuous 2 m natural sub-basin Stage B coverage manager.</summary>
    public StageBCoverageManager StageBCoverage { get; }

    internal LocalFluvialErosionField(TerrainField terrain)
    {
        if (terrain is null) throw new ArgumentNullException(nameof(terrain));
        StageBCoverage = new StageBCoverageManager(terrain.VoronoiTerrain, terrain.Geology, terrain.ValleyDatumAslMeters);
    }

    internal LocalFluvialErosionField(StageBCoverageManager sharedStageBCoverage)
    {
        StageBCoverage = sharedStageBCoverage ?? throw new ArgumentNullException(nameof(sharedStageBCoverage));
    }

    public bool TryGetSolvedStageBSubBasin(UnifiedSubBasinId id, out StageBSubBasinOutput? output)
        => StageBCoverage.TryGetSolvedSubBasin(id, out output);

    public bool IsStageBSubBasinSolved(UnifiedSubBasinId id)
        => StageBCoverage.IsSubBasinSolved(id);

    public bool TryGetStageBL3Container(long l3x, long l3z, out StageBL3Container? container)
        => StageBCoverage.TryGetL3Container(l3x, l3z, out container);

    public bool TrySampleStageBCarved2mCell(long globalL0X, long globalL0Z, out Meter surfLocalM, out Meter regolithM)
        => StageBCoverage.TrySampleCarved2mCell(globalL0X, globalL0Z, out surfLocalM, out regolithM);

    public LocalFluvialSample SampleAt(Meter xMeters, Meter zMeters)
        => StageBCoverage.SampleAt(xMeters, zMeters, includeGeology: true, flowScaleFrac: Fraction.One);

    internal LocalFluvialSample SampleAtFastHydrology(Meter xMeters, Meter zMeters)
        => StageBCoverage.SampleAt(xMeters, zMeters, includeGeology: false, flowScaleFrac: Fraction.One);

    internal LocalFluvialSample SampleAtFastHydrology(Meter xMeters, Meter zMeters, Fraction watershedFlowScaleFrac)
        => StageBCoverage.SampleAt(xMeters, zMeters, includeGeology: false, flowScaleFrac: watershedFlowScaleFrac);

    public Meter SampleErodedElevationMeters(Meter xMeters, Meter zMeters)
        => StageBCoverage.SampleElevationLocalMeters(xMeters, zMeters);

    internal Meter SampleBedElevationForLakeRim(Meter xMeters, Meter zMeters)
        => StageBCoverage.SampleElevationLocalMeters(xMeters, zMeters);

    internal void SampleGeologyState(
        Meter xMeters,
        Meter zMeters,
        out Meter regolithThicknessMeters,
        out Meter bedrockElevMeters,
        out Meter baseGrainD50Meters,
        out Fraction bedrockErodibilityFrac,
        out Fraction fractureWeaknessFrac)
        => StageBCoverage.SampleGeologyState(
            xMeters, zMeters,
            out regolithThicknessMeters, out bedrockElevMeters, out baseGrainD50Meters,
            out bedrockErodibilityFrac, out fractureWeaknessFrac);

    internal WaterSample ToWaterSample(in LocalFluvialSample s, Meter bedElevMeters)
    {
        if (s.IsSubmerged)
        {
            WaterKind kind = s.IsStandingPond ? WaterKind.Tarn : ClassifyStreamKind(s.DischargeM3PerSec);
            Meter depth = Meter.Max(Meter.Zero, s.WaterSurfaceMeters - bedElevMeters);
            if (depth > Meter.Zero)
            {
                return new WaterSample(
                    kind,
                    s.WaterSurfaceMeters,
                    depth,
                    s.IsStandingPond
                        ? StandingPondNominalWidthMeters
                        : Meter.Max(MinChannelWidthMeters, s.ChannelHalfWidthMeters * F2),
                    s.BedCarveMeters,
                    s.IsStandingPond ? SpeedMps.Zero : s.CurrentSpeedMps,
                    s.DischargeM3PerSec,
                    s.IsStandingPond ? Fraction.Zero : s.FlowDirX,
                    s.IsStandingPond ? Fraction.Zero : s.FlowDirZ,
                    Fraction.One,
                    s.IsStandingPond ? ChannelSlope.Zero : s.SlopeFrac,
                    s.IsStandingPond ? FroudeNumber.Zero : s.FroudeNumber);
            }
        }

        return new WaterSample(
            WaterKind.None,
            bedElevMeters,
            Meter.Zero,
            Meter.Zero,
            s.BedCarveMeters,
            SpeedMps.Zero,
            DischargeM3PerSec.Zero,
            Fraction.Zero,
            Fraction.Zero,
            s.WetnessFrac,
            ChannelSlope.Zero,
            FroudeNumber.Zero);
    }

    public void CollectStreamSegmentsInBounds(
        Meter minXMeters,
        Meter minZMeters,
        Meter maxXMeters,
        Meter maxZMeters,
        List<StreamReachSegment> destination)
    {
        if (destination is null) throw new ArgumentNullException(nameof(destination));
        StageBCoverage.CollectStreamSegmentsInBounds(minXMeters, minZMeters, maxXMeters, maxZMeters, destination);
    }

    public NearestStreamSample FindNearestStream(
        Meter xMeters,
        Meter zMeters,
        Meter maxSearchRadiusMeters)
        => StageBCoverage.FindNearestStream(xMeters, zMeters, maxSearchRadiusMeters);

    private static WaterKind ClassifyStreamKind(DischargeM3PerSec q)
    {
        if (q >= RiverBaseQM3PerSec) return WaterKind.River;
        if (q >= CreekBaseQM3PerSec) return WaterKind.Creek;
        return WaterKind.Rill;
    }
}
