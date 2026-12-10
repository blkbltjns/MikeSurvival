namespace MikeSurvival.Model;

/// <summary>Live dynamic shallow-water readout at a world (X, Z) coordinate.</summary>
public readonly struct DynamicWaterSample
{
    public Meter BedElevMeters { get; }
    public Meter WaterDepthMeters { get; }
    public Meter WaterSurfaceMeters => BedElevMeters + WaterDepthMeters;
    public Fraction VelXMps { get; }
    public Fraction VelZMps { get; }
    public SpeedMps SpeedMps { get; }
    public FroudeNumber FroudeNumber { get; }
    public Fraction TurbulenceFrac { get; }
    public bool IsWet => WaterDepthMeters > MinWetDepthMeters;

    private static readonly Meter MinWetDepthMeters = Meter.Create(0.002);

    public DynamicWaterSample(
        Meter bedElevMeters,
        Meter waterDepthMeters,
        Fraction velXMps,
        Fraction velZMps,
        SpeedMps speedMps,
        FroudeNumber froudeNumber,
        Fraction turbulenceFrac)
    {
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
    public float XMeters { get; }
    public float YMeters { get; }
    public float ZMeters { get; }
    public float VelXMps { get; }
    public float VelYMps { get; }
    public float VelZMps { get; }
    public float TurbulenceFrac { get; }
    public float FroudeNumber { get; }
    public float DepthMeters { get; }
    public float SpeedMps { get; }
    public bool IsHydraulicJump { get; }

    public DynamicWaterTurbulenceEmitter(
        float xMeters,
        float yMeters,
        float zMeters,
        float velXMps,
        float velYMps,
        float velZMps,
        float turbulenceFrac,
        float froudeNumber,
        float depthMeters,
        float speedMps,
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
    public float OriginXMeters { get; }
    public float OriginZMeters { get; }
    public float SpanMeters { get; }
    public float CellSizeMeters { get; }
    public int BlockCells { get; }
    public int Version { get; }
    public bool IsAwake { get; }
    public bool HasWater { get; }
    public int WetCellCount { get; }
    public int BlockBedRevision { get; }

    public DynamicWaterBlockSnapshot(
        int bx,
        int bz,
        float originXMeters,
        float originZMeters,
        float spanMeters,
        float cellSizeMeters,
        int blockCells,
        int version,
        bool isAwake,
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
        IsAwake = isAwake;
        HasWater = hasWater;
        WetCellCount = wetCellCount;
        BlockBedRevision = blockBedRevision;
    }
}

/// <summary>Solid log obstacle rasterized onto cell edges with optional under-log leakage.</summary>
public readonly struct DynamicWaterLogObstacle
{
    public int Id { get; }
    public int SourceTag { get; }
    public Meter StartXMeters { get; }
    public Meter StartZMeters { get; }
    public Meter EndXMeters { get; }
    public Meter EndZMeters { get; }
    public Meter RadiusMeters { get; }
    /// <summary>0 = tightly seated against bed (full weir), up to 0.5 = under-log leakage fraction.</summary>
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

/// <summary>Solid boulder obstacle raising the local bed smoothly (submerged pour-over or emergent rock).</summary>
public readonly struct DynamicWaterBoulderObstacle
{
    public int Id { get; }
    public int SourceTag { get; }
    public Meter CenterXMeters { get; }
    public Meter CenterZMeters { get; }
    public Meter RadiusMeters { get; }
    public Meter HeightMeters { get; }
    public Meter BaseBedMeters { get; }
    public bool IsStaticChunkLagBoulder { get; }

    public DynamicWaterBoulderObstacle(
        int id,
        int sourceTag,
        Meter centerXMeters,
        Meter centerZMeters,
        Meter radiusMeters,
        Meter heightMeters,
        Meter baseBedMeters,
        bool isStaticChunkLagBoulder = false)
    {
        Id = id;
        SourceTag = sourceTag;
        CenterXMeters = centerXMeters;
        CenterZMeters = centerZMeters;
        RadiusMeters = radiusMeters;
        HeightMeters = heightMeters;
        BaseBedMeters = baseBedMeters;
        IsStaticChunkLagBoulder = isStaticChunkLagBoulder;
    }
}

/// <summary>Diagnostic telemetry for the active dynamic water simulation window.</summary>
public readonly struct DynamicWaterStats
{
    public int AllocatedBlocks { get; }
    public int AwakeBlocks { get; }
    public int WetCellCount { get; }
    public int TurbulentCellCount { get; }
    public Fraction TotalVolumeM3 { get; }
    public SpeedMps MaxSpeedMps { get; }
    public FroudeNumber MaxFroudeNumber { get; }
    public Second SimTimeSeconds { get; }
    public Fraction LastStepMs { get; }
    public int LastSubsteps { get; }

    public DynamicWaterStats(
        int allocatedBlocks,
        int awakeBlocks,
        int wetCellCount,
        int turbulentCellCount,
        Fraction totalVolumeM3,
        SpeedMps maxSpeedMps,
        FroudeNumber maxFroudeNumber,
        Second simTimeSeconds,
        Fraction lastStepMs,
        int lastSubsteps)
    {
        AllocatedBlocks = allocatedBlocks;
        AwakeBlocks = awakeBlocks;
        WetCellCount = wetCellCount;
        TurbulentCellCount = turbulentCellCount;
        TotalVolumeM3 = totalVolumeM3;
        MaxSpeedMps = maxSpeedMps;
        MaxFroudeNumber = maxFroudeNumber;
        SimTimeSeconds = simTimeSeconds;
        LastStepMs = lastStepMs;
        LastSubsteps = lastSubsteps;
    }
}

/// <summary>Per-cell snowpack, soil, armoring, and subsurface moisture state at a world (X, Z) coordinate.</summary>
public readonly struct DynamicWaterSurfaceSample
{
    public Meter SnowDepthMeters { get; }
    public Fraction SubsurfaceWetnessFrac { get; }
    public Fraction ArmorFrac { get; }
    public Meter SoilThicknessMeters { get; }
    public Meter DepositMeters { get; }

    public DynamicWaterSurfaceSample(
        Meter snowDepthMeters,
        Fraction subsurfaceWetnessFrac,
        Fraction armorFrac,
        Meter soilThicknessMeters,
        Meter depositMeters)
    {
        SnowDepthMeters = snowDepthMeters;
        SubsurfaceWetnessFrac = subsurfaceWetnessFrac;
        ArmorFrac = armorFrac;
        SoilThicknessMeters = soilThicknessMeters;
        DepositMeters = depositMeters;
    }
}
