using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>Elevation, regolith and bedrock at a world coordinate.</summary>
public readonly struct LocalFluvialSample
{
    public Meter SurfaceElevMeters { get; }
    public Meter RegolithThicknessMeters { get; }
    public Meter BedrockElevMeters { get; }
    public Meter BedCarveMeters { get; }
    public Meter BaseGrainD50Meters { get; }
    public Fraction BedrockErodibilityFrac { get; }
    public Fraction FractureWeaknessFrac { get; }
    public LocalFluvialSample(Meter surface, Meter regolith, Meter bedrock, Meter carve,
        Meter grain, Fraction erodibility, Fraction weakness)
    {
        SurfaceElevMeters = surface;
        RegolithThicknessMeters = regolith;
        BedrockElevMeters = bedrock;
        BedCarveMeters = carve;
        BaseGrainD50Meters = grain;
        BedrockErodibilityFrac = erodibility;
        FractureWeaknessFrac = weakness;
    }
}
/// <summary>Physical terrain after erosion, weathering and sediment exchange.</summary>
public sealed class LocalFluvialErosionField
{
    public static readonly Meter LocalTileCoreSpanMeters = WorldGrid.L3Meters; // 54 m
    public static readonly Meter LocalCellSizeMeters = WorldGrid.L0Meters;     // 2 m
    public static readonly Meter MesoCellSizeMeters = WorldGrid.L2Meters;      // 18 m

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
        => StageBCoverage.SampleAt(xMeters, zMeters, includeGeology: true);

    internal LocalFluvialSample SampleSurfaceAndIncision(Meter xMeters, Meter zMeters)
        => StageBCoverage.SampleAt(xMeters, zMeters, includeGeology: false);


    public Meter SampleErodedElevationMeters(Meter xMeters, Meter zMeters)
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
}
