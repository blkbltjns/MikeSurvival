using System;

namespace DynamicWater.Sim;

/// <summary>Live hydrologic readout at a single world (X, Z) point.</summary>
public readonly struct DynamicWaterSample
{
    public double BedElevMeters { get; }
    public double WaterDepthMeters { get; }
    public double WaterSurfaceMeters => BedElevMeters + WaterDepthMeters;
    public double VelXMps { get; }
    public double VelZMps { get; }
    public double SpeedMps => Math.Sqrt(VelXMps * VelXMps + VelZMps * VelZMps);
    public double FroudeNumber { get; }
    public double TurbulenceFrac { get; }
    public bool IsWet => WaterDepthMeters > 0.002;

    public DynamicWaterSample(
        double bedElevMeters,
        double waterDepthMeters,
        double velXMps,
        double velZMps,
        double froudeNumber,
        double turbulenceFrac)
    {
        BedElevMeters = bedElevMeters;
        WaterDepthMeters = waterDepthMeters;
        VelXMps = velXMps;
        VelZMps = velZMps;
        FroudeNumber = froudeNumber;
        TurbulenceFrac = turbulenceFrac;
    }
}

/// <summary>A turbulent water cell emitting 3D spray, splash, and aerated-boil particles.</summary>
public readonly struct TurbulenceEmitter
{
    public float WorldXMeters { get; }
    public float WorldYMeters { get; }
    public float WorldZMeters { get; }
    public float VelXMps { get; }
    public float VelYMps { get; }
    public float VelZMps { get; }
    public float IntensityFrac { get; }
    public float FroudeNumber { get; }
    public bool IsHydraulicJump { get; }

    public TurbulenceEmitter(
        float worldXMeters,
        float worldYMeters,
        float worldZMeters,
        float velXMps,
        float velYMps,
        float velZMps,
        float intensityFrac,
        float froudeNumber,
        bool isHydraulicJump)
    {
        WorldXMeters = worldXMeters;
        WorldYMeters = worldYMeters;
        WorldZMeters = worldZMeters;
        VelXMps = velXMps;
        VelYMps = velYMps;
        VelZMps = velZMps;
        IntensityFrac = intensityFrac;
        FroudeNumber = froudeNumber;
        IsHydraulicJump = isHydraulicJump;
    }
}

/// <summary>Solid log obstacle rasterized onto cell edges with optional under-log leakage.</summary>
public readonly struct LogObstacle
{
    public int Id { get; }
    public double StartXMeters { get; }
    public double StartZMeters { get; }
    public double EndXMeters { get; }
    public double EndZMeters { get; }
    public double RadiusMeters { get; }
    /// <summary>0 = tightly seated against bed (full dam), 0..0.45 = rough leaky under-gap fraction.</summary>
    public double UnderGapFrac { get; }
    public double CenterYMeters { get; }

    public LogObstacle(
        int id,
        double startXMeters,
        double startZMeters,
        double endXMeters,
        double endZMeters,
        double radiusMeters,
        double underGapFrac,
        double centerYMeters)
    {
        Id = id;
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
public readonly struct BoulderObstacle
{
    public int Id { get; }
    public double CenterXMeters { get; }
    public double CenterZMeters { get; }
    public double RadiusMeters { get; }
    public double HeightMeters { get; }
    public double BaseBedMeters { get; }

    public BoulderObstacle(
        int id,
        double centerXMeters,
        double centerZMeters,
        double radiusMeters,
        double heightMeters,
        double baseBedMeters)
    {
        Id = id;
        CenterXMeters = centerXMeters;
        CenterZMeters = centerZMeters;
        RadiusMeters = radiusMeters;
        HeightMeters = heightMeters;
        BaseBedMeters = baseBedMeters;
    }
}

/// <summary>Upstream boundary water inflow source.</summary>
public readonly struct InflowSource
{
    public double CenterXMeters { get; }
    public double CenterZMeters { get; }
    public double HalfWidthMeters { get; }
    public double DischargeM3PerSec { get; }
    /// <summary>Optional forced injection velocity (+X m/s). Values &lt;= 0 auto-compute from discharge.</summary>
    public double InjectSpeedMps { get; }

    public InflowSource(
        double centerXMeters,
        double centerZMeters,
        double halfWidthMeters,
        double dischargeM3PerSec,
        double injectSpeedMps = -1.0)
    {
        CenterXMeters = centerXMeters;
        CenterZMeters = centerZMeters;
        HalfWidthMeters = halfWidthMeters;
        DischargeM3PerSec = dischargeM3PerSec;
        InjectSpeedMps = injectSpeedMps;
    }
}

/// <summary>Simulation diagnostics for HUD and tests.</summary>
public readonly struct SimStats
{
    public int AllocatedBlocks { get; }
    public int AwakeBlocks { get; }
    public int WetCellCount { get; }
    public int TurbulentCellCount { get; }
    public double TotalVolumeM3 { get; }
    public double MaxSpeedMps { get; }
    public double MaxFroude { get; }
    public double LastStepMs { get; }
    public int LastSubsteps { get; }
    public double SimTimeSeconds { get; }

    public SimStats(
        int allocatedBlocks,
        int awakeBlocks,
        int wetCellCount,
        int turbulentCellCount,
        double totalVolumeM3,
        double maxSpeedMps,
        double maxFroude,
        double lastStepMs,
        int lastSubsteps,
        double simTimeSeconds)
    {
        AllocatedBlocks = allocatedBlocks;
        AwakeBlocks = awakeBlocks;
        WetCellCount = wetCellCount;
        TurbulentCellCount = turbulentCellCount;
        TotalVolumeM3 = totalVolumeM3;
        MaxSpeedMps = maxSpeedMps;
        MaxFroude = maxFroude;
        LastStepMs = lastStepMs;
        LastSubsteps = lastSubsteps;
        SimTimeSeconds = simTimeSeconds;
    }
}
