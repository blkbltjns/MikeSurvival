using System;

namespace MikeSurvival.Model;

/// <summary>Thread-safe immutable snapshot of player-placed <see cref="DynamicWaterField"/> logs and boulders.</summary>
public readonly struct DynamicWaterObstacleSnapshot
{
    public DynamicWaterLogObstacle[] Logs { get; }
    public DynamicWaterBoulderObstacle[] Boulders { get; }
    public int ObstacleRevision { get; }

    public DynamicWaterObstacleSnapshot(
        DynamicWaterLogObstacle[] logs,
        DynamicWaterBoulderObstacle[] boulders,
        int obstacleRevision)
    {
        Logs = logs ?? Array.Empty<DynamicWaterLogObstacle>();
        Boulders = boulders ?? Array.Empty<DynamicWaterBoulderObstacle>();
        ObstacleRevision = obstacleRevision;
    }
}

/// <summary>Published watershed readout at a world (X, Z) coordinate.</summary>
public readonly struct DynamicWaterSample
{
    public Meter BedElevMeters { get; }
    public Meter ObstacleLiftMeters { get; }
    public Meter WaterDepthMeters { get; }
    public Meter WaterSurfaceMeters => BedElevMeters + WaterDepthMeters;
    public SpeedMps VelXMps { get; }
    public SpeedMps VelZMps { get; }
    public SpeedMps SpeedMps { get; }
    public FroudeNumber FroudeNumber { get; }
    public Fraction TurbulenceFrac { get; }
    public bool IsWet => WaterDepthMeters.Meters() > Fraction.Zero;

    public DynamicWaterSample(
        Meter bedElevMeters,
        Meter waterDepthMeters,
        SpeedMps velXMps,
        SpeedMps velZMps,
        SpeedMps speedMps,
        FroudeNumber froudeNumber,
        Fraction turbulenceFrac,
        Meter obstacleLiftMeters = default)
    {
        ObstacleLiftMeters = obstacleLiftMeters;
        BedElevMeters = bedElevMeters;
        WaterDepthMeters = waterDepthMeters;
        VelXMps = velXMps;
        VelZMps = velZMps;
        SpeedMps = speedMps;
        FroudeNumber = froudeNumber;
        TurbulenceFrac = turbulenceFrac;
    }
}

/// <summary>GPU-facing turbulent water cell snapshot driving 3D spray, splash, and foam particles.</summary>
public readonly struct DynamicWaterTurbulenceEmitter
{
    public Meter XMeters { get; }
    public Meter YMeters { get; }
    public Meter ZMeters { get; }
    public SpeedMps VelXMps { get; }
    public SpeedMps VelYMps { get; }
    public SpeedMps VelZMps { get; }
    public Fraction TurbulenceFrac { get; }
    public FroudeNumber FroudeNumber { get; }
    public Meter DepthMeters { get; }
    public SpeedMps SpeedMps { get; }
    public bool IsHydraulicJump { get; }

    public DynamicWaterTurbulenceEmitter(
        Meter xMeters,
        Meter yMeters,
        Meter zMeters,
        SpeedMps velXMps,
        SpeedMps velYMps,
        SpeedMps velZMps,
        Fraction turbulenceFrac,
        FroudeNumber froudeNumber,
        Meter depthMeters,
        SpeedMps speedMps,
        bool isHydraulicJump)
    {
        XMeters = xMeters;
        YMeters = yMeters;
        ZMeters = zMeters;
        VelXMps = velXMps;
        VelYMps = velYMps;
        VelZMps = velZMps;
        TurbulenceFrac = turbulenceFrac;
        FroudeNumber = froudeNumber;
        DepthMeters = depthMeters;
        SpeedMps = speedMps;
        IsHydraulicJump = isHydraulicJump;
    }
}

/// <summary>Metadata snapshot for one allocated sparse 16 m × 16 m dynamic water block.</summary>
public readonly struct DynamicWaterBlockSnapshot
{
    public int Bx { get; }
    public int Bz { get; }
    public Meter OriginXMeters { get; }
    public Meter OriginZMeters { get; }
    public Meter SpanMeters { get; }
    public Meter CellSizeMeters { get; }
    public int BlockCells { get; }
    public int Version { get; }
    public bool HasWater { get; }
    public int WetCellCount { get; }
    public int BlockBedRevision { get; }

    public DynamicWaterBlockSnapshot(
        int bx,
        int bz,
        Meter originXMeters,
        Meter originZMeters,
        Meter spanMeters,
        Meter cellSizeMeters,
        int blockCells,
        int version,
        bool hasWater,
        int wetCellCount,
        int blockBedRevision = 0)
    {
        Bx = bx;
        Bz = bz;
        OriginXMeters = originXMeters;
        OriginZMeters = originZMeters;
        SpanMeters = spanMeters;
        CellSizeMeters = cellSizeMeters;
        BlockCells = blockCells;
        Version = version;
        HasWater = hasWater;
        WetCellCount = wetCellCount;
        BlockBedRevision = blockBedRevision;
    }
}

/// <summary>Placed cylindrical log with a specified open fraction.</summary>
public readonly struct DynamicWaterLogObstacle
{
    public int Id { get; }
    /// <summary>Zero for player-placed flow-displacing logs; non-zero cell tag for visual-only fallen-log spray tags.</summary>
    public int SourceTag { get; }
    /// <summary>True when this log is a visual/turbulence tag that does not displace watershed water.</summary>
    public bool IsVisualOnly => SourceTag != 0;
    public Meter StartXMeters { get; }
    public Meter StartZMeters { get; }
    public Meter EndXMeters { get; }
    public Meter EndZMeters { get; }
    public Meter RadiusMeters { get; }
    /// <summary>Fraction of the footprint open to flow.</summary>
    public Fraction UnderGapFrac { get; }
    public Meter CenterYMeters { get; }

    public DynamicWaterLogObstacle(
        int id,
        int sourceTag,
        Meter startXMeters,
        Meter startZMeters,
        Meter endXMeters,
        Meter endZMeters,
        Meter radiusMeters,
        Fraction underGapFrac,
        Meter centerYMeters)
    {
        Id = id;
        SourceTag = sourceTag;
        StartXMeters = startXMeters;
        StartZMeters = startZMeters;
        EndXMeters = endXMeters;
        EndZMeters = endZMeters;
        RadiusMeters = radiusMeters;
        UnderGapFrac = underGapFrac;
        CenterYMeters = centerYMeters;
    }
}

/// <summary>Placed boulder with a half-ellipsoidal profile.</summary>
public readonly struct DynamicWaterBoulderObstacle
{
    public int Id { get; }
    public int SourceTag { get; }
    public Meter CenterXMeters { get; }
    public Meter CenterZMeters { get; }
    public Meter RadiusMeters { get; }
    public Meter HeightMeters { get; }
    public Meter BaseBedMeters { get; }

    public DynamicWaterBoulderObstacle(
        int id,
        int sourceTag,
        Meter centerXMeters,
        Meter centerZMeters,
        Meter radiusMeters,
        Meter heightMeters,
        Meter baseBedMeters)
    {
        Id = id;
        SourceTag = sourceTag;
        CenterXMeters = centerXMeters;
        CenterZMeters = centerZMeters;
        RadiusMeters = radiusMeters;
        HeightMeters = heightMeters;
        BaseBedMeters = baseBedMeters;
    }
}
