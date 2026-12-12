using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// Infinite 3D terrain and feature cell streamer with floating-origin rebasing.
/// Streams centered L3 (54 m × 54 m) cells around the survivor in three LOD tiers
/// (1 m hero / 2 m L0 near / 6 m L1 canopy horizon with vertical edge skirts) plus a
/// nested three-ring WorldGrid alpine horizon mesh out to L9/2 (19.7 km) with far-ring
/// tree impostors, large boulders, and granite monoliths, prioritizes the camera look cone,
/// prepares cell terrain and feature buckets on background threads, grounds rooted 3D trees
/// and biome ground cover on <see cref="TerrainField"/>, and stays synced with cell-owned
/// ecohydrology and watershed stage revisions.
/// </summary>
public partial class TerrainStreamer3D : Node3D
{
    private const int CellSpanM = 54;
    private const float CellSpanF = 54.0f;
    private const int CellGridSide = CellSpanM + 1; // 55
    private const int DefaultLoadRadiusCells = 6;  // 6 * 54 m = 324 m
    private const int MinLoadRadiusCells = 4;      // 4 * 54 m = 216 m (covers L4 = 162 m)
    private const int MaxLoadRadiusCells = 27;     // 27 * 54 m = 1,458 m (L6)
    private const int InfiniteLoadRadiusCells = 32;// 32 * 54 m = 1,728 m (full near-to-mid 3D canopy horizon)
    private const int MaxConcurrentBackgroundBuilds = 4;
    private const int MaxUploadsPerFrame = 1;
    private const double FloatingOriginThresholdM = 54.0;
    private const double FarRingRebuildDriftM = 270.0; // 5 * L3 (54 m): rebase O(1) on 54 m shifts, rebuild only on >= 270 m drift
    private const float EdgeSkirtDepthM = 10.0f;
    private const float MinFarRingHoleRadiusM = 180.0f;
    private const float FarRingSkirtDepthM = 48.0f;

    private int _loadRadiusCells = DefaultLoadRadiusCells;
    private float _farRingBuiltHoleRadiusM = MinFarRingHoleRadiusM;
    private float LoadMaxDistCells => _loadRadiusCells + 0.5f;
    private float UnloadRadiusCells => LoadMaxDistCells + 0.8f;
    private float CurrentFarRingHoleRadiusM
        => Math.Clamp((_loadRadiusCells - 0.5f) * CellSpanF, MinFarRingHoleRadiusM, FarRing2OuterHalfM - 324.0f);

    internal enum BucketLodCategory : byte
    {
        Default = 0,
        RealTree = 1,
        LargeBoulder = 2,
        SmallRock = 3,
        PlantAndGrass = 4,
        WaterFx = 5,
    }

    private sealed class LoadedCell
    {
        public CellCoord Coord;
        public Node3D Root = null!;
        public MeshInstance3D TerrainMesh = null!;
        public Node3D FeaturesRoot = null!;
        public int LodStepM;
        public byte OuterLod2EdgeMask;
        public int FeatureVersion;
        public int CellFeatureRevision;
        public int WaterStageRevision;
        public bool CellStageBReady;
        public bool HasWaterMeshes;
        public double MinXMeters;
        public double MinZMeters;
        public int VSide;
        public float[] GridHeights = null!;
        public Vector3[] GridNormals = null!;
        public float[] GridCustom1 = null!;
        public Vector2[] GridUvs2 = null!;
        public int ExposedRootCount;
        public int GrassTuftCount;
        public List<DynamicBoulderSpec> DynamicBoulders = new();
        public List<DynamicLogSpec> DynamicLogs = new();
        public List<(MultiMeshInstance3D Node, BucketLodCategory Category, float BaseVisEndM, float BaseVisMarginM)> LodBuckets = new();
    }

    internal sealed class PreparedBucket
    {
        public Mesh Mesh = null!;
        public Material Material = null!;
        public List<Transform3D> Transforms = null!;
        public List<Color> Colors = null!;
        public bool CastShadow;
        public float VisibilityRangeEndM;
        public float VisibilityRangeEndMarginM;
        public float LodBias;
        public BucketLodCategory LodCategory = BucketLodCategory.Default;
    }

    internal readonly struct DynamicBoulderSpec
    {
        public readonly double XMeters;
        public readonly double ZMeters;
        public readonly double RadiusMeters;
        public readonly double HeightMeters;

        public DynamicBoulderSpec(double xMeters, double zMeters, double radiusMeters, double heightMeters)
        {
            XMeters = xMeters;
            ZMeters = zMeters;
            RadiusMeters = radiusMeters;
            HeightMeters = heightMeters;
        }
    }

    internal readonly struct DynamicLogSpec
    {
        public readonly double StartXMeters;
        public readonly double StartZMeters;
        public readonly double EndXMeters;
        public readonly double EndZMeters;
        public readonly double RadiusMeters;
        public readonly double UnderGapFrac;

        public DynamicLogSpec(
            double startXMeters,
            double startZMeters,
            double endXMeters,
            double endZMeters,
            double radiusMeters,
            double underGapFrac)
        {
            StartXMeters = startXMeters;
            StartZMeters = startZMeters;
            EndXMeters = endXMeters;
            EndZMeters = endZMeters;
            RadiusMeters = radiusMeters;
            UnderGapFrac = underGapFrac;
        }
    }

    internal enum CellRebuildKind : byte
    {
        Full = 0,
        WaterOnly = 1,
        TerrainOnly = 2,
    }

    internal sealed class PreparedCell
    {
        public CellCoord Coord;
        public int LodStepM;
        public byte OuterLod2EdgeMask;
        public int FeatureVersion;
        public int InFlightFeatureVersion;
        public int CellFeatureRevision;
        public int BedRevision;
        public int WaterStageRevision;
        public int InFlightWaterStageRevision;
        public CellRebuildKind RebuildKind;
        public bool CellStageBReady;
        public bool Failed;
        public string ErrorMessage = "";
        public Vector3[] Verts = null!;
        public Vector3[] Normals = null!;
        public float[] Tangents = null!;
        public Color[] Colors = null!;
        public float[] Custom0 = null!;
        public float[] Custom1 = null!;
        public float[] Custom2 = null!;
        public float[] Custom3 = null!;
        public Vector2[] Uvs = null!;
        public Vector2[] Uvs2 = null!;
        public int[] Indices = null!;
        public float[] GridHeights = null!;
        public byte[] GridSurfaces = null!;
        public WaterSample[] GridWaterSamples = null!;
        public bool CellHasAnyWater;
        public List<PreparedBucket> FeatureBuckets = new();
        public bool HasStandingWater;
        public Vector3[] WaterVerts = null!;
        public Vector3[] WaterNormals = null!;
        public float[] WaterCustom0 = null!;
        public Vector2[] WaterUvs = null!;
        public Vector2[] WaterUvs2 = null!;
        public int[] WaterIndices = null!;
        public int ExposedRootCount;
        public int GrassTuftCount;
        public List<DynamicBoulderSpec> DynamicBoulders = new();
        public List<DynamicLogSpec> DynamicLogs = new();
    }

    private struct BorderTreeSample
    {
        public float LocalX;
        public float LocalZ;
        public float HeightM;
        public float ScaleFrac;
        public bool IsConifer;
        public float Deadness;
    }

    private struct BorderObstacleSample
    {
        public FeatureKind Kind;
        public float LocalX;
        public float LocalZ;
        public float HeightM;
        public float ScaleFrac;
        public float YawRadians;
    }

    internal sealed class PreparedFarRing
    {
        public double OriginXMeters;
        public double OriginZMeters;
        public float HoleRadiusM;
        public int WeatherResetRevision;
        public Vector3[] Verts = null!;
        public Vector3[] Normals = null!;
        public float[] Tangents = null!;
        public Color[] Colors = null!;
        public float[] Custom0 = null!;
        public float[] Custom1 = null!;
        public float[] Custom2 = null!;
        public float[] Custom3 = null!;
        public Vector2[] Uvs = null!;
        public Vector2[] Uvs2 = null!;
        public int[] Indices = null!;
        public int TriangleCount;
        public List<Transform3D> ConiferXforms = null!;
        public List<Color> ConiferColors = null!;
        public List<Transform3D> DecidXforms = null!;
        public List<Color> DecidColors = null!;
        public List<Transform3D> BoulderXforms = null!;
        public List<Transform3D> OutcropXforms = null!;
        public bool Failed;
        public string ErrorMessage = "";
    }

    private readonly struct PendingDynamicObstacleOp
    {
        public readonly int CellTag;
        public readonly List<DynamicBoulderSpec> Boulders;
        public readonly List<DynamicLogSpec> Logs;

        public PendingDynamicObstacleOp(int cellTag, List<DynamicBoulderSpec> boulders, List<DynamicLogSpec> logs)
        {
            CellTag = cellTag;
            Boulders = boulders;
            Logs = logs;
        }
    }

    private readonly List<PendingDynamicObstacleOp> _pendingDynObstacleOps = new();

    public bool HasPendingDynamicWaterObstacles => _pendingDynObstacleOps.Count > 0;

    /// <summary>
    /// Flushes deferred cell boulder/log obstacle removals and registrations into <see cref="DynamicWaterField"/>.
    /// Must be called while holding <c>_dynWaterStepLock</c> (or before the background DynamicWater worker starts).
    /// </summary>
    public void FlushPendingDynamicWaterObstacles(DynamicWaterField dyn)
    {
        if (dyn == null || _pendingDynObstacleOps.Count == 0)
            return;

        for (int opIdx = 0; opIdx < _pendingDynObstacleOps.Count; opIdx++)
        {
            PendingDynamicObstacleOp op = _pendingDynObstacleOps[opIdx];
            dyn.RemoveObstaclesByTag(op.CellTag);
            if (op.Boulders != null)
            {
                for (int i = 0; i < op.Boulders.Count; i++)
                {
                    DynamicBoulderSpec b = op.Boulders[i];
                    dyn.AddBoulder(
                        Meter.Create(b.XMeters),
                        Meter.Create(b.ZMeters),
                        Meter.Create(b.RadiusMeters),
                        Meter.Create(b.HeightMeters),
                        sourceTag: op.CellTag);
                }
            }
            if (op.Logs != null)
            {
                for (int i = 0; i < op.Logs.Count; i++)
                {
                    DynamicLogSpec log = op.Logs[i];
                    dyn.AddLog(
                        Meter.Create(log.StartXMeters),
                        Meter.Create(log.StartZMeters),
                        Meter.Create(log.EndXMeters),
                        Meter.Create(log.EndZMeters),
                        Meter.Create(log.RadiusMeters),
                        Fraction.Of(log.UnderGapFrac),
                        sourceTag: op.CellTag);
                }
            }
        }
        _pendingDynObstacleOps.Clear();
    }

    private readonly Dictionary<CellCoord, LoadedCell> _loaded = new();
    private readonly Dictionary<CellCoord, (int TargetLod, int Version, int CellFeatureRev, bool StageBReady)> _desiredCells = new();
    private readonly List<CellCoord> _unloadScratch = new();
    private readonly List<(CellCoord Coord, int TargetLod, int Version, int CellFeatureRev, float Priority, bool IsNearLodUpgrade, CellRebuildKind RebuildKind, bool StageBReady)> _buildScratch = new();
    private readonly HashSet<(CellCoord Coord, int Lod, int Version, int WaterStageRev)> _inFlight = new();
    private readonly List<(CellCoord Coord, int Lod, int Version, int WaterStageRev)> _inFlightRemoveScratch = new();
    private readonly ConcurrentQueue<PreparedCell> _readyQueue = new();
    private readonly List<PreparedCell> _readyPending = new();
    private readonly ConcurrentQueue<PreparedFarRing> _readyFarRing = new();
    private readonly Queue<CellCoord> _pendingDirtyBedCells = new();
    private readonly HashSet<CellCoord> _pendingDirtyBedSet = new();
    private readonly ConcurrentQueue<PreparedCell> _readyDirtyBedQueue = new();
    private readonly List<CellCoord> _stagedBootstrapCoords = new();
    private readonly ConcurrentQueue<PreparedCell> _stagedReadyQueue = new();
    private readonly List<PreparedCell> _stagedFreshCellsForCache = new();
    private WorldStartupCache _startupCache = null!;
    private WorldStartupCache.AssetRegistry _cacheRegistry = null!;
    private WorldStartupCache.CacheKey _stagedCacheKey;
    private bool _stagedFarRingFromCache;
    private bool _stagedCellsFromCache;
    private int _stagedTotalCount;
    private int _stagedUploadedCount;
    private int _stagedNextIndex;
    private bool _dirtyBedTaskInFlight;
    private int _inFlightCount;
    private bool _farRingInFlight;
    private int _lastWeatherResetRevision = -1;
    private bool _hasPrevPlayerPos;
    private double _prevPlayerX;
    private double _prevPlayerZ;
    private Vector2 _lastMoveDir2 = Vector2.Zero;
    private volatile bool _disposed;

    public bool UseWorldStartupCache { get; set; } = true;
    public bool ForceFreshWorldStartup { get; set; }

    private WildernessAssets _assets = null!;
    private MeshInstance3D _farRingMesh = null!;
    private MultiMeshInstance3D _coniferImpostors = null!;
    private MultiMeshInstance3D _decidImpostors = null!;
    private readonly List<MultiMeshInstance3D> _farBoulderSectors = new(16);
    private readonly List<MultiMeshInstance3D> _farOutcropSectors = new(24);
    private bool _farRingInitialized;
    private bool _farRingDirty;
    private double _farRingOriginX;
    private double _farRingOriginZ;
    private StandardMaterial3D _trackMat = null!;
    private Mesh _trackMesh = null!;
    private TerrainField _terrainRef = null!;
    private Image _snowLutImage;
    private ImageTexture _snowLutTexture;
    private readonly Meter[] _snowLutBuffer = new Meter[RockiesWeatherModel.SnowLutElevBands * RockiesWeatherModel.SnowLutChannels];

    public float RealTreesLodMeters { get; private set; } = 324.0f;
    public float BouldersLodMeters { get; private set; } = 4374.0f;
    public float SmallRocksLodMeters { get; private set; } = 162.0f;
    public float PlantsGrassLodMeters { get; private set; } = 162.0f;
    public float WaterFxLodMeters { get; private set; } = 162.0f;

    public int FarBoulderCount { get; private set; }
    public int FarOutcropCount { get; private set; }

    private static int CellSourceTag(CellCoord coord)
        => (1 << 30) | ((coord.CellX & 0x7FFF) << 15) | (coord.CellZ & 0x7FFF);

    public WildernessAssets Assets => _assets;
    public double OriginXMeters { get; private set; }
    public double OriginZMeters { get; private set; }
    public int LoadedCellCount => _loaded.Count;
    public bool HasPendingDirtyBedCells => _pendingDirtyBedCells.Count > 0 || !_readyDirtyBedQueue.IsEmpty || _dirtyBedTaskInFlight;
    public int FarRingTriangleCount { get; private set; }
    public int FarConiferImpostorCount { get; private set; }
    public int FarDeciduousImpostorCount { get; private set; }

    public sealed class PlacementTuning
    {
        public float ConiferRootMinHeightM { get; set; } = 5.8f;
        public float RootScaleMult { get; set; } = 1.0f;
        public float RootStartYOffsetM { get; set; } = -0.05f;
        public float RootTipYOffsetM { get; set; } = -0.18f;
        public float GrassSpreadMult { get; set; } = 0.92f;
        public float GrassHeightMult { get; set; } = 1.08f;
        public float ShrubSpreadMult { get; set; } = 1.05f;
        public float ShrubHeightMult { get; set; } = 1.15f;
        public float RockSinkFracOffset { get; set; } = 0.12f;
        public float WaterLevelOffsetM { get; set; } = -0.06f;
        public float WaterRimRadiusMult { get; set; } = 1.0f;
        public float WaterScaleMult { get; set; } = 1.04f;
    }

    public PlacementTuning Tuning { get; } = new PlacementTuning();

    public void SetSnowCover(float snowCover, float snowMelt = 0.5f, float snowFreshness = 0.75f)
    {
        if (_assets != null && _assets.TerrainMaterial != null)
        {
            _assets.TerrainMaterial.SetShaderParameter("u_snow_cover", snowCover);
            _assets.TerrainMaterial.SetShaderParameter("u_snow_melt", snowMelt);
            _assets.TerrainMaterial.SetShaderParameter("u_snow_freshness", snowFreshness);
        }
        WildernessAssets.SetPropSnowCover(snowCover, snowMelt);
    }

    public void SetSeasonalFoliageState(
        float aspenLeafFrac,
        float aspenAutumnFrac,
        float aspenSpringFrac,
        float shrubLeafFrac,
        float shrubAutumnFrac,
        float shrubSpringFrac,
        float grassCuringFrac,
        float wildflowerBloomFrac)
    {
        if (_assets != null && _assets.TerrainMaterial != null)
            _assets.TerrainMaterial.SetShaderParameter("u_grass_curing_frac", grassCuringFrac);
        WildernessAssets.SetSeasonalFoliageState(
            aspenLeafFrac, aspenAutumnFrac, aspenSpringFrac,
            shrubLeafFrac, shrubAutumnFrac, shrubSpringFrac,
            grassCuringFrac, wildflowerBloomFrac);
    }

    public void SetWindState(float windDirX, float windDirZ, float windSpeedMps)
    {
        if (_assets != null && _assets.TerrainMaterial != null)
        {
            Vector2 dir = new Vector2(windDirX, windDirZ);
            dir = dir.LengthSquared() > 1e-6f ? dir.Normalized() : new Vector2(0.97f, 0.24f);
            _assets.TerrainMaterial.SetShaderParameter("u_wind_dir_xz", dir);
            _assets.TerrainMaterial.SetShaderParameter("u_wind_speed_mps", windSpeedMps);
        }
    }

    public void UpdateSnowpackLut(RockiesWeatherModel weather)
    {
        if (weather == null || _assets == null || _assets.TerrainMaterial == null)
            return;

        const int channels = RockiesWeatherModel.SnowLutChannels;
        const int bands = RockiesWeatherModel.SnowLutElevBands;
        weather.FillSnowpackLutSweMeters(_snowLutBuffer);

        if (_snowLutImage == null)
            _snowLutImage = Image.CreateEmpty(channels, bands, false, Image.Format.Rf);

        for (int b = 0; b < bands; b++)
        {
            int row = b * channels;
            for (int c = 0; c < channels; c++)
                _snowLutImage.SetPixel(c, b, new Color((float)_snowLutBuffer[row + c].Meters().ToDisplayDouble(), 0f, 0f, 1f));
        }

        if (_snowLutTexture == null)
        {
            _snowLutTexture = ImageTexture.CreateFromImage(_snowLutImage);
            _assets.TerrainMaterial.SetShaderParameter("u_snow_lut_tex", _snowLutTexture);
        }
        else
        {
            _snowLutTexture.Update(_snowLutImage);
        }

        float minElevM = (float)weather.SnowLutMinElevAslMeters.Meters().ToDisplayDouble();
        float maxElevM = (float)weather.SnowLutMaxElevAslMeters.Meters().ToDisplayDouble();
        _assets.TerrainMaterial.SetShaderParameter("u_snow_lut_min_elev_m", minElevM);
        _assets.TerrainMaterial.SetShaderParameter("u_snow_lut_max_elev_m", maxElevM);
        _assets.TerrainMaterial.SetShaderParameter("u_snow_lut_enabled", 1.0f);
        WildernessAssets.SetPropSnowLut(_snowLutTexture, minElevM, maxElevM, enabled: true);
    }

    public void ClearSnowpackLut()
    {
        if (_assets != null && _assets.TerrainMaterial != null)
            _assets.TerrainMaterial.SetShaderParameter("u_snow_lut_enabled", 0.0f);
        WildernessAssets.SetPropSnowLut(null!, 2400.0f, 4500.0f, enabled: false);
    }

    public void SetRealTreesLodMeters(float meters)
    {
        RealTreesLodMeters = meters;
        int desiredRadius = float.IsPositiveInfinity(meters)
            ? InfiniteLoadRadiusCells
            : Math.Clamp((int)MathF.Ceiling(meters / CellSpanF), MinLoadRadiusCells, MaxLoadRadiusCells);
        _loadRadiusCells = desiredRadius;

        float maxChunkDistM = _loadRadiusCells * CellSpanF;
        float effHandoffDistM = float.IsPositiveInfinity(meters)
            ? maxChunkDistM
            : MathF.Min(meters, maxChunkDistM);
        float impostorFadeInM = MathF.Max(110.0f, effHandoffDistM - 48.0f);
        float impostorFadeOutM = float.IsPositiveInfinity(meters)
            ? 2600.0f
            : MathF.Min(2600.0f, MathF.Max(1320.0f, impostorFadeInM + 720.0f));
        WildernessAssets.SetFarTreeImpostorFadeMeters(impostorFadeInM, fadeOutMeters: impostorFadeOutM);
        if (_assets?.TerrainMaterial != null && GodotObject.IsInstanceValid(_assets.TerrainMaterial))
            _assets.TerrainMaterial.SetShaderParameter("u_impostor_fade_in_m", impostorFadeInM);
        RefreshAllLoadedBucketLod();
    }

    public void SetBouldersLodMeters(float meters)
    {
        BouldersLodMeters = meters;
        ApplyBoulderLodToFarRing();
        RefreshAllLoadedBucketLod();
    }

    public void SetSmallRocksLodMeters(float meters)
    {
        SmallRocksLodMeters = meters;
        RefreshAllLoadedBucketLod();
    }

    public void SetPlantsGrassLodMeters(float meters)
    {
        PlantsGrassLodMeters = meters;
        _assets?.SetPlantsAndGrassFadeMeters(meters);
        RefreshAllLoadedBucketLod();
    }

    public void SetWaterFxLodMeters(float meters)
    {
        WaterFxLodMeters = meters;
        RefreshAllLoadedBucketLod();
    }

    private void ApplyBoulderLodToFarRing()
    {
        for (int i = 0; i < _farBoulderSectors.Count; i++)
        {
            MultiMeshInstance3D mmi = _farBoulderSectors[i];
            if (!GodotObject.IsInstanceValid(mmi)) continue;
            bool hasInstances = mmi.Multimesh != null && mmi.Multimesh.InstanceCount > 0;
            if (!hasInstances || BouldersLodMeters <= 0f)
            {
                mmi.Visible = false;
            }
            else
            {
                mmi.Visible = true;
                if (float.IsPositiveInfinity(BouldersLodMeters))
                {
                    mmi.VisibilityRangeEnd = 0f;
                    mmi.VisibilityRangeEndMargin = 0f;
                    mmi.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Disabled;
                }
                else
                {
                    float endM = MathF.Min(BouldersLodMeters, 2600.0f);
                    mmi.VisibilityRangeEnd = endM;
                    mmi.VisibilityRangeEndMargin = MathF.Max(24.0f, MathF.Min(180.0f, endM * 0.12f));
                    mmi.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self;
                }
            }
        }

        for (int i = 0; i < _farOutcropSectors.Count; i++)
        {
            MultiMeshInstance3D mmi = _farOutcropSectors[i];
            if (!GodotObject.IsInstanceValid(mmi)) continue;
            bool hasInstances = mmi.Multimesh != null && mmi.Multimesh.InstanceCount > 0;
            if (!hasInstances || BouldersLodMeters <= 0f)
            {
                mmi.Visible = false;
            }
            else
            {
                mmi.Visible = true;
                if (float.IsPositiveInfinity(BouldersLodMeters))
                {
                    mmi.VisibilityRangeEnd = 0f;
                    mmi.VisibilityRangeEndMargin = 0f;
                    mmi.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Disabled;
                }
                else
                {
                    mmi.VisibilityRangeEnd = BouldersLodMeters;
                    mmi.VisibilityRangeEndMargin = MathF.Max(32.0f, MathF.Min(240.0f, BouldersLodMeters * 0.12f));
                    mmi.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self;
                }
            }
        }
    }

    private void RefreshAllLoadedBucketLod()
    {
        foreach (LoadedCell cell in _loaded.Values)
        {
            for (int i = 0; i < cell.LodBuckets.Count; i++)
            {
                var b = cell.LodBuckets[i];
                if (GodotObject.IsInstanceValid(b.Node))
                    ApplyLodToBucketNode(b.Node, b.Category, b.BaseVisEndM, b.BaseVisMarginM);
            }
        }
    }

    private void ApplyLodToBucketNode(MultiMeshInstance3D mmi, BucketLodCategory category, float baseEndM, float baseMarginM)
    {
        float overrideDistM = category switch
        {
            BucketLodCategory.RealTree => RealTreesLodMeters,
            BucketLodCategory.LargeBoulder => BouldersLodMeters,
            BucketLodCategory.SmallRock => SmallRocksLodMeters,
            BucketLodCategory.PlantAndGrass => PlantsGrassLodMeters,
            BucketLodCategory.WaterFx => WaterFxLodMeters,
            _ => float.NaN,
        };

        if (float.IsNaN(overrideDistM))
        {
            mmi.Visible = true;
            if (baseEndM > 0f)
            {
                mmi.VisibilityRangeEnd = baseEndM;
                mmi.VisibilityRangeEndMargin = baseMarginM > 0f ? baseMarginM : MathF.Max(6.0f, MathF.Min(24.0f, baseEndM * 0.12f));
                mmi.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self;
            }
            else
            {
                mmi.VisibilityRangeEnd = 0f;
                mmi.VisibilityRangeEndMargin = 0f;
                mmi.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Disabled;
            }
            return;
        }

        if (overrideDistM <= 0f)
        {
            mmi.Visible = false;
            mmi.VisibilityRangeEnd = 0f;
            mmi.VisibilityRangeEndMargin = 0f;
            mmi.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Disabled;
            return;
        }

        mmi.Visible = true;
        // Close-range high-poly Boulder01/GraniteOutcrop chunk buckets hand off cleanly to the lightweight
        // 80-tri far-ring rock proxies at baseEndM (216-270 m) so 66k-tri rocks never render at km distances.
        if (category == BucketLodCategory.LargeBoulder && baseEndM > 0f)
        {
            float cappedEnd = float.IsPositiveInfinity(overrideDistM)
                ? baseEndM
                : MathF.Min(overrideDistM, baseEndM);
            if (!float.IsPositiveInfinity(overrideDistM))
            {
                Aabb lbAabb = mmi.Multimesh != null ? mmi.Multimesh.GetAabb() : mmi.GetAabb();
                float lbHalfRadius = 0.5f * MathF.Sqrt(lbAabb.Size.X * lbAabb.Size.X + lbAabb.Size.Z * lbAabb.Size.Z);
                cappedEnd = MathF.Min(baseEndM, cappedEnd + MathF.Min(lbHalfRadius, 27.0f));
            }
            mmi.VisibilityRangeEnd = cappedEnd;
            mmi.VisibilityRangeEndMargin = MathF.Max(8.0f, MathF.Min(MathF.Max(baseMarginM, cappedEnd * 0.12f), 40.0f));
            mmi.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self;
            return;
        }
        if (float.IsPositiveInfinity(overrideDistM))
        {
            mmi.VisibilityRangeEnd = 0f;
            mmi.VisibilityRangeEndMargin = 0f;
            mmi.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Disabled;
            return;
        }

        // Godot tests VisibilityRangeEnd from the camera to the MultiMesh AABB center.
        // Always add the bucket's horizontal AABB half-diagonal (clamped to 27 m for 54 m cells / 2x2 sub-quadrants)
        // whenever overrideDistM is finite so rocks/plants near the bucket edge never pop out prematurely.
        Aabb aabb = mmi.Multimesh != null ? mmi.Multimesh.GetAabb() : mmi.GetAabb();
        float aabbHalfRadius = 0.5f * MathF.Sqrt(aabb.Size.X * aabb.Size.X + aabb.Size.Z * aabb.Size.Z);
        float effectiveEnd = overrideDistM + MathF.Min(aabbHalfRadius, 27.0f);
        mmi.VisibilityRangeEnd = effectiveEnd;
        mmi.VisibilityRangeEndMargin = category == BucketLodCategory.SmallRock && overrideDistM <= 27.0f
            ? MathF.Max(4.0f, MathF.Min(MathF.Max(baseMarginM, overrideDistM * 0.15f), 12.0f))
            : MathF.Max(8.0f, MathF.Min(MathF.Max(baseMarginM, overrideDistM * 0.12f), 40.0f));
        mmi.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self;
    }

    public override void _Ready()
    {
        _assets = new WildernessAssets();
        _assets.LoadAll();
        WildernessAssets.SetFoliageWorldOrigin((float)OriginXMeters, (float)OriginZMeters);

        _farRingMesh = new MeshInstance3D
        {
            MaterialOverride = _assets.TerrainMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        AddChild(_farRingMesh);

        var impostorBounds = new Aabb(new Vector3(-4500f, -500f, -4500f), new Vector3(9000f, 3500f, 9000f));
        _coniferImpostors = new MultiMeshInstance3D
        {
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            CustomAabb = impostorBounds,
            Visible = false,
        };
        AddChild(_coniferImpostors);

        _decidImpostors = new MultiMeshInstance3D
        {
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            CustomAabb = impostorBounds,
            Visible = false,
        };
        AddChild(_decidImpostors);

        SetRealTreesLodMeters(RealTreesLodMeters);
        SetBouldersLodMeters(BouldersLodMeters);
        SetPlantsGrassLodMeters(PlantsGrassLodMeters);

        _trackMat = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.17f, 0.14f, 0.11f),
            Roughness = 0.98f,
            Metallic = 0.0f,
            MetallicSpecular = 0.02f,
        };

        _trackMesh = BuildOrganicTrackMesh();
    }

    /// <summary>
    /// Builds a low-profile rounded cloven hoof-scrape mesh (flush to terrain) replacing the old
    /// flat rectangular BoxMesh that read as brown bricks on foreground grass/dirt.
    /// </summary>
    private static ArrayMesh BuildOrganicTrackMesh()
    {
        var verts = new List<Vector3>(64);
        var normals = new List<Vector3>(64);
        var indices = new List<int>(128);

        void AddToeOval(float cx, float cz, float rx, float rz, float h)
        {
            const int segs = 10;
            int centerIdx = verts.Count;
            verts.Add(new Vector3(cx, h, cz));
            normals.Add(Vector3.Up);
            int ringStart = verts.Count;
            for (int i = 0; i < segs; i++)
            {
                float a = (i / (float)segs) * MathF.Tau;
                float ca = MathF.Cos(a);
                float sa = MathF.Sin(a);
                // Slightly pointed front hoof tip (+Z) and rounded heel (-Z).
                float tipPinch = sa > 0f ? (1.0f - 0.28f * sa) : 1.0f;
                verts.Add(new Vector3(cx + ca * rx * tipPinch, 0.0f, cz + sa * rz));
                normals.Add(new Vector3(ca * 0.35f, 0.94f, sa * 0.35f).Normalized());
            }
            for (int i = 0; i < segs; i++)
            {
                int a = ringStart + i;
                int b = ringStart + ((i + 1) % segs);
                indices.Add(centerIdx);
                indices.Add(b);
                indices.Add(a);
            }
        }

        // Cloven elk/deer hoof print pair: thin (0.006 m) rounded ovals that hug bare soil.
        AddToeOval(-0.020f, 0.0f, 0.017f, 0.044f, 0.006f);
        AddToeOval(0.020f, 0.0f, 0.017f, 0.044f, 0.006f);

        var arrays = new global::Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = normals.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    public override void _ExitTree()
    {
        _disposed = true;
        _inFlight.Clear();
        _desiredCells.Clear();
        _readyPending.Clear();
        _pendingDirtyBedCells.Clear();
        _pendingDirtyBedSet.Clear();
        while (_readyDirtyBedQueue.TryDequeue(out _)) { }
        while (_readyQueue.TryDequeue(out _)) { }
        while (_readyFarRing.TryDequeue(out _)) { }
        while (_stagedReadyQueue.TryDequeue(out _)) { }
        _stagedBootstrapCoords.Clear();
    }

    /// <summary>Converts 64-bit world coordinates to floating-origin local Godot Vector3.</summary>
    public Vector3 WorldToLocal(double worldX, double worldY, double worldZ)
        => new Vector3((float)(worldX - OriginXMeters), (float)worldY, (float)(worldZ - OriginZMeters));

    /// <summary>Rebases the floating origin if the survivor has walked far from local (0, 0),
    /// shifting all loaded cell roots atomically with zero mesh rebuilds.</summary>
    public bool RebaseOriginIfNeeded(double playerWorldX, double playerWorldZ)
    {
        double dx = playerWorldX - OriginXMeters;
        double dz = playerWorldZ - OriginZMeters;
        if (dx * dx + dz * dz <= FloatingOriginThresholdM * FloatingOriginThresholdM)
            return false;

        double cellSize = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
        OriginXMeters = Math.Round(playerWorldX / cellSize) * cellSize;
        OriginZMeters = Math.Round(playerWorldZ / cellSize) * cellSize;
        WildernessAssets.SetFoliageWorldOrigin((float)OriginXMeters, (float)OriginZMeters);

        foreach (LoadedCell cell in _loaded.Values)
        {
            (Meter ox, Meter oz) = cell.Coord.OriginMeters();
            cell.Root.Position = WorldToLocal(
                ox.Meters().ToDisplayDouble(), 0.0, oz.Meters().ToDisplayDouble());
        }
        if (_farRingInitialized && double.IsFinite(_farRingOriginX) && double.IsFinite(_farRingOriginZ))
        {
            var farOffset = new Vector3(
                (float)(_farRingOriginX - OriginXMeters),
                0f,
                (float)(_farRingOriginZ - OriginZMeters));
            _farRingMesh.Position = farOffset;
            _coniferImpostors.Position = farOffset;
            _decidImpostors.Position = farOffset;
            for (int i = 0; i < _farBoulderSectors.Count; i++)
                if (GodotObject.IsInstanceValid(_farBoulderSectors[i])) _farBoulderSectors[i].Position = farOffset;
            for (int i = 0; i < _farOutcropSectors.Count; i++)
                if (GodotObject.IsInstanceValid(_farOutcropSectors[i])) _farOutcropSectors[i].Position = farOffset;
        }
        return true;
    }

    private void RemoveInFlightForCoord(CellCoord coord)
    {
        if (_inFlight.Count == 0)
            return;
        _inFlightRemoveScratch.Clear();
        foreach (var key in _inFlight)
        {
            if (key.Coord == coord)
                _inFlightRemoveScratch.Add(key);
        }
        foreach (var key in _inFlightRemoveScratch)
            _inFlight.Remove(key);
    }

    /// <summary>Streams cells around the survivor, prioritizes the look cone,
    /// prepares cells on background workers, and uploads completed meshes
    /// with a strict per-frame budget.</summary>
    /// <summary>
    /// Synchronously refreshes a single loaded L3 (54 m) cell whose cell-owned ecohydrology features
    /// were mutated live (for example, a thunderstorm lightning strike felling a tree).
    /// </summary>
    public bool RefreshLoadedCellImmediately(TerrainWorld world, CellCoord coord)
    {
        if (world == null || !_loaded.TryGetValue(coord, out LoadedCell existing))
            return false;

        _terrainRef = world.Terrain;
        CellState state = world.Cells.GetOrCreateProcedural(world.Terrain, coord);
        int targetLod = existing.LodStepM;
        byte outerMask = ComputeOuterLod2EdgeMask(coord, targetLod);
        int cellFeatureRev = GetCellCellFeatureRevision(world.Terrain, coord);
        bool isStageAFallback = !IsStageBNeighborhoodReady(
            world.Terrain.LocalFluvialErosion.StageBCoverage, coord.CellX, coord.CellZ);
        WorldFeature[] featuresSnapshot = (!isStageAFallback && targetLod < 16) ? state.Features.ToArray() : Array.Empty<WorldFeature>();
        BorderTreeSample[] borderTrees = Array.Empty<BorderTreeSample>();
        BorderObstacleSample[] borderObstacles = Array.Empty<BorderObstacleSample>();
        if (!isStageAFallback)
        {
            CollectBorderFeatures(
                world.Terrain, world.Cells, coord, targetLod,
                out borderTrees, out borderObstacles);
        }

        PreparedCell prepared = PrepareCellData(
            world.Terrain, coord, targetLod, outerMask, state.Version, cellFeatureRev,
            featuresSnapshot, borderTrees, borderObstacles, isStageAFallback);
        if (prepared.Failed)
            return false;

        ApplyPreparedCell(prepared);
        return true;
    }

    public int RebuildLoadedCells(
        TerrainWorld world, Vector3 lookForward, double timeScale,
        int radiusCells = 2, bool includeFar = false)
    {
        _terrainRef = world.Terrain;
        (Meter px, Meter pz) = world.ProjectedPositionMeters;
        CellCoord center = CellCoord.FromWorld(px, pz);
        var toClear = new List<CellCoord>();
        foreach (CellCoord coord in _loaded.Keys)
        {
            if (radiusCells <= 0)
            {
                toClear.Add(coord);
            }
            else
            {
                int dx = Math.Abs(coord.CellX - center.CellX);
                int dz = Math.Abs(coord.CellZ - center.CellZ);
                if (dx <= radiusCells && dz <= radiusCells)
                    toClear.Add(coord);
            }
        }
        foreach (CellCoord coord in toClear)
        {
            _pendingDynObstacleOps.Add(new PendingDynamicObstacleOp(CellSourceTag(coord), null, null));
            _loaded[coord].Root.QueueFree();
            _loaded.Remove(coord);
            RemoveInFlightForCoord(coord);
        }
        _readyPending.Clear();
        _pendingDirtyBedCells.Clear();
        _pendingDirtyBedSet.Clear();
        while (_readyDirtyBedQueue.TryDequeue(out _)) { }
        while (_readyQueue.TryDequeue(out _)) { }
        if (includeFar)
        {
            _farRingInitialized = false;
            _farRingDirty = true;
            _farRingInFlight = false;
            while (_readyFarRing.TryDequeue(out _)) { }
        }
        UpdateStreaming(world, lookForward, timeScale, immediateBootstrap: true);
        return toClear.Count;
    }

    public void UpdateStreaming(
        TerrainWorld world, Vector3 lookForward, double timeScale, bool immediateBootstrap = false)
    {
        _terrainRef = world.Terrain;
        (Meter px, Meter pz) = world.ProjectedPositionMeters;
        double playerX = px.Meters().ToDisplayDouble();
        double playerZ = pz.Meters().ToDisplayDouble();
        if (!immediateBootstrap && _hasPrevPlayerPos)
        {
            double mdx = playerX - _prevPlayerX;
            double mdz = playerZ - _prevPlayerZ;
            if (mdx * mdx + mdz * mdz > 1e-6)
                _lastMoveDir2 = new Vector2((float)mdx, (float)mdz).Normalized();
        }
        _prevPlayerX = playerX;
        _prevPlayerZ = playerZ;
        _hasPrevPlayerPos = true;
        bool rebased = RebaseOriginIfNeeded(playerX, playerZ);
        CellCoord center = CellCoord.FromWorld(px, pz);
        double cellSize = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();

        // Stage A/B background workers drive continuous watershed coverage.
        List<CellCoord> bootstrapCoords = immediateBootstrap
            ? new List<CellCoord>((_loadRadiusCells * 2 + 1) * (_loadRadiusCells * 2 + 1))
            : null;
        if (bootstrapCoords != null)
            CollectLoadRadiusCoords(center, bootstrapCoords);

        // Track Unified2mHydrologyRevision (NOT WaterStageRevision, which increments on every 0.5 mm DynamicWater ripple!).
        int currentWaterStageRev = world.Terrain.Unified2mHydrologyRevision;
        int currentWeatherResetRev = world.Weather.ResetRevision;
        bool weatherResetChanged = _lastWeatherResetRevision >= 0 && currentWeatherResetRev != _lastWeatherResetRevision;
        if (weatherResetChanged)
        {
            _farRingDirty = true;
        }
        _lastWeatherResetRevision = currentWeatherResetRev;

        float desiredFarHoleM = CurrentFarRingHoleRadiusM;
        if (_readyFarRing.TryDequeue(out PreparedFarRing readyFar))
        {
            _farRingInFlight = false;
            if (readyFar.Failed)
            {
                GD.PrintErr($"[TerrainStreamer3D] Far ring build failed: {readyFar.ErrorMessage}");
            }
            else
            {
                float builtHole = readyFar.HoleRadiusM > 0f ? readyFar.HoleRadiusM : desiredFarHoleM;
                double rdx = readyFar.OriginXMeters - OriginXMeters;
                double rdz = readyFar.OriginZMeters - OriginZMeters;
                if (MathF.Abs(builtHole - desiredFarHoleM) <= 1.0f
                    && (rdx * rdx + rdz * rdz) < FarRingRebuildDriftM * FarRingRebuildDriftM
                    && readyFar.WeatherResetRevision == currentWeatherResetRev)
                {
                    readyFar.HoleRadiusM = builtHole;
                    ApplyPreparedFarRing(readyFar);
                }
            }
        }

        double farDriftX = OriginXMeters - _farRingOriginX;
        double farDriftZ = OriginZMeters - _farRingOriginZ;
        bool farRingOutOfDate = !_farRingInitialized
            || _farRingDirty
            || !double.IsFinite(_farRingOriginX)
            || !double.IsFinite(_farRingOriginZ)
            || (farDriftX * farDriftX + farDriftZ * farDriftZ) >= FarRingRebuildDriftM * FarRingRebuildDriftM
            || MathF.Abs(_farRingBuiltHoleRadiusM - desiredFarHoleM) > 1.0f;
        if (farRingOutOfDate)
        {
            // Never stall the main thread with a synchronous PrepareFarRingData once the initial far ring exists.
            if (immediateBootstrap || !_farRingInitialized)
            {
                EnsureStartupCacheReady();
                WorldStartupCache.CacheKey cacheKey = BuildStartupCacheKey(world, center);
                PreparedFarRing farData;
                if (immediateBootstrap && UseWorldStartupCache && !ForceFreshWorldStartup
                    && _startupCache.TryLoadFarRing(cacheKey, out PreparedFarRing cachedFar))
                {
                    cachedFar.HoleRadiusM = desiredFarHoleM;
                    cachedFar.WeatherResetRevision = currentWeatherResetRev;
                    farData = cachedFar;
                }
                else
                {
                    farData = PrepareFarRingData(world.Terrain, OriginXMeters, OriginZMeters, desiredFarHoleM);
                    farData.WeatherResetRevision = currentWeatherResetRev;
                    if (immediateBootstrap && UseWorldStartupCache && !farData.Failed)
                    {
                        WorldStartupCache cacheRef = _startupCache;
                        PreparedFarRing saveFar = farData;
                        _ = Task.Run(() => cacheRef.SaveFarRingAtomic(cacheKey, saveFar));
                    }
                }
                ApplyPreparedFarRing(farData);
                _farRingInitialized = true;
            }
            else if (!_farRingInFlight)
            {
                StartFarRingTask(world.Terrain, OriginXMeters, OriginZMeters, desiredFarHoleM, weatherResetRevision: currentWeatherResetRev);
            }
        }

        // 1. Unload distant cell meshes (committed state remains safe in WorldCellStore).
        _unloadScratch.Clear();
        float unloadSq = UnloadRadiusCells * UnloadRadiusCells;
        bool hasPendingFarOrigin = _farRingInitialized
            && double.IsFinite(_farRingOriginX)
            && double.IsFinite(_farRingOriginZ)
            && (Math.Abs(_farRingOriginX - OriginXMeters) > 0.01
                || Math.Abs(_farRingOriginZ - OriginZMeters) > 0.01);
        float activeHoleRadiusM = _farRingInitialized ? _farRingBuiltHoleRadiusM : desiredFarHoleM;
        double holeGuardSq = (activeHoleRadiusM + 12.0) * (activeHoleRadiusM + 12.0);
        foreach (CellCoord coord in _loaded.Keys)
        {
            float dx = coord.CellX - center.CellX;
            float dz = coord.CellZ - center.CellZ;
            double cxWorld = coord.CellX * cellSize;
            double czWorld = coord.CellZ * cellSize;
            double relCx = cxWorld - OriginXMeters;
            double relCz = czWorld - OriginZMeters;
            bool guardsFarRingHole = relCx * relCx + relCz * relCz < holeGuardSq;
            if (hasPendingFarOrigin)
            {
                double oldRelCx = cxWorld - _farRingOriginX;
                double oldRelCz = czWorld - _farRingOriginZ;
                if (oldRelCx * oldRelCx + oldRelCz * oldRelCz < holeGuardSq)
                    guardsFarRingHole = true;
            }
            if (dx * dx + dz * dz > unloadSq && !guardsFarRingHole)
                _unloadScratch.Add(coord);
        }
        foreach (CellCoord coord in _unloadScratch)
        {
            _pendingDynObstacleOps.Add(new PendingDynamicObstacleOp(CellSourceTag(coord), null, null));
            _loaded[coord].Root.QueueFree();
            _loaded.Remove(coord);
            RemoveInFlightForCoord(coord);
        }

        if (immediateBootstrap && bootstrapCoords != null)
        {
            var stageBReadyBootstrap = new List<CellCoord>(bootstrapCoords.Count);
            StageBCoverageManager stageBCov = world.Terrain.LocalFluvialErosion.StageBCoverage;
            for (int i = 0; i < bootstrapCoords.Count; i++)
            {
                CellCoord c = bootstrapCoords[i];
                if (IsStageBNeighborhoodReady(stageBCov, c.CellX, c.CellZ))
                    stageBReadyBootstrap.Add(c);
            }
            if (stageBReadyBootstrap.Count > 0)
                world.Cells.EnsureProceduralBatch(world.Terrain, stageBReadyBootstrap);
        }

        float playerCellX = (float)(playerX / cellSize);
        float playerCellZ = (float)(playerZ / cellSize);
        CollectDesiredAndBuildCells(
            world, lookForward, timeScale,
            center, playerX, playerZ, cellSize, currentWaterStageRev, immediateBootstrap);

        if (immediateBootstrap)
        {
            EnsureStartupCacheReady();
            WorldStartupCache.CacheKey cacheKey = BuildStartupCacheKey(world, center);
            if (UseWorldStartupCache && !ForceFreshWorldStartup
                && TryLoadValidatedCachedCells(cacheKey, world, center, cellSize, currentWaterStageRev, out List<PreparedCell> cachedCells))
            {
                for (int i = 0; i < cachedCells.Count; i++)
                    ApplyPreparedCell(cachedCells[i]);
                LogBootstrapLod1Totals();
                return;
            }

            int buildCount = _buildScratch.Count;
            var snapshots = BuildCellSnapshots(world.Terrain, world.Cells, buildCount);

            var preparedAll = new PreparedCell[buildCount];
            TerrainField bootstrapTerrain = world.Terrain;
            Parallel.For(0, buildCount, i =>
            {
                var s = snapshots[i];
                preparedAll[i] = PrepareCellData(
                    bootstrapTerrain, s.Coord, s.TargetLod, s.OuterLod2EdgeMask, s.StateVersion, s.CellFeatureRev, s.Features, s.BorderTrees, s.BorderObstacles, isStageAFallback: !s.StageBReady);
            });

            for (int i = 0; i < buildCount; i++)
                ApplyPreparedCell(preparedAll[i]);

            if (UseWorldStartupCache && buildCount > 0)
            {
                WorldStartupCache cacheRef = _startupCache;
                WorldStartupCache.AssetRegistry regRef = _cacheRegistry;
                PreparedCell[] saveArr = preparedAll;
                _ = Task.Run(() => cacheRef.SaveCellsAtomic(cacheKey, regRef, saveArr));
            }

            LogBootstrapLod1Totals();
            return;
        }

        // 3. Drain ready builds, prioritizing near LOD1 upgrades ahead of distant or feature/stage refreshes.
        while (_readyQueue.TryDequeue(out PreparedCell dequeued))
        {
            _inFlight.Remove((dequeued.Coord, dequeued.LodStepM, dequeued.InFlightFeatureVersion, dequeued.InFlightWaterStageRevision));
            if (dequeued.Failed)
            {
                GD.PrintErr($"[TerrainStreamer3D] Background cell ({dequeued.Coord.CellX},{dequeued.Coord.CellZ}) failed: {dequeued.ErrorMessage}");
                continue;
            }
            _readyPending.Add(dequeued);
        }

        for (int i = _readyPending.Count - 1; i >= 0; i--)
        {
            PreparedCell cand = _readyPending[i];
            bool candHasWater = cand.WaterIndices != null && cand.WaterIndices.Length > 0;
            bool isPartial = cand.RebuildKind != CellRebuildKind.Full;
            bool isWaterOnly = cand.RebuildKind == CellRebuildKind.WaterOnly;
            bool isTerrainOnly = cand.RebuildKind == CellRebuildKind.TerrainOnly;
            int candLocalStageRev = world.Terrain.Unified2mHydrologyRevision;
            if (!_desiredCells.TryGetValue(cand.Coord, out var desired)
                || desired.TargetLod != cand.LodStepM
                || (!isPartial && desired.Version > 0 && desired.Version != cand.FeatureVersion)
                || (!isPartial && cand.LodStepM < 16 && desired.CellFeatureRev > 0 && desired.CellFeatureRev != cand.CellFeatureRevision)
                || ((candHasWater || isWaterOnly) && !isTerrainOnly && cand.WaterStageRevision != candLocalStageRev)
                || (!isWaterOnly && cand.BedRevision != GetCellBedRevision(world.Terrain, cand.Coord, cellSize))
                || (!isWaterOnly && cand.OuterLod2EdgeMask != ComputeOuterLod2EdgeMask(cand.Coord, cand.LodStepM)))
            {
                _readyPending.RemoveAt(i);
                continue;
            }
            if (_loaded.TryGetValue(cand.Coord, out LoadedCell cur)
                && ((cur.CellStageBReady && !cand.CellStageBReady)
                    || (cur.LodStepM == cand.LodStepM
                        && cur.OuterLod2EdgeMask == cand.OuterLod2EdgeMask
                        && cur.CellStageBReady == cand.CellStageBReady
                        && (isPartial || cand.LodStepM >= 16 || (cur.FeatureVersion == cand.FeatureVersion && cur.CellFeatureRevision == cand.CellFeatureRevision))
                        && (isTerrainOnly || !cur.HasWaterMeshes || cur.WaterStageRevision == cand.WaterStageRevision))))
            {
                _readyPending.RemoveAt(i);
            }
        }

        float ReadyUploadScore(PreparedCell p)
        {
            ComputeCellApproachMetrics(
                p.Coord, playerX, playerZ, playerCellX, playerCellZ, cellSize,
                out _, out _, out float pDist, out float pBorderM);
            bool loaded = _loaded.TryGetValue(p.Coord, out LoadedCell cur);
            bool upgrade = !loaded || cur.LodStepM > p.LodStepM;
            bool isNear = pDist <= 1.82f || pBorderM <= 74.0f;
            bool nearLod1Upgrade = upgrade && p.LodStepM == 1 && isNear;
            float bonus = nearLod1Upgrade ? -25.0f
                : (upgrade && isNear) ? -15.0f
                : upgrade ? -5.0f
                : 6.0f;
            return pDist + bonus;
        }

        if (_readyPending.Count > 1)
            _readyPending.Sort((a, b) => ReadyUploadScore(a).CompareTo(ReadyUploadScore(b)));

        int uploads = 0;
        while (_readyPending.Count > 0)
        {
            PreparedCell ready = _readyPending[0];
            ComputeCellApproachMetrics(
                ready.Coord, playerX, playerZ, playerCellX, playerCellZ, cellSize,
                out _, out _, out float pDist, out float pBorderM);
            bool loaded = _loaded.TryGetValue(ready.Coord, out LoadedCell cur);
            bool isNearLod1Upgrade = (!loaded || cur.LodStepM > ready.LodStepM)
                && ready.LodStepM == 1
                && (pDist <= 1.82f || pBorderM <= 74.0f);
            bool isFastUpload = isNearLod1Upgrade;
            bool isTiny = ready.LodStepM >= 6;

            if (uploads >= MaxUploadsPerFrame && !isTiny && !isFastUpload)
                break;
            if (uploads >= 2)
                break;

            _readyPending.RemoveAt(0);
            ApplyPreparedCell(ready);
            uploads++;
            if (!isTiny && !isFastUpload)
                break;
        }

        // 4. Dispatch highest-priority builds: when any near LOD1 upgrade is queued, reserve
        //    MaxConcurrentBackgroundBuilds - 1 (3 of 4) slots for near LOD1 upgrades and cap
        //    concurrent LOD8 builds at 1 so distant terrain never starves near cells.
        bool anyNearLod1Queued = false;
        for (int i = 0; i < _buildScratch.Count; i++)
        {
            var b = _buildScratch[i];
            if (b.IsNearLodUpgrade && b.TargetLod == 1)
            {
                int localStageRev = currentWaterStageRev;
                bool alreadyInFlight = _inFlight.Contains((b.Coord, b.TargetLod, b.Version, localStageRev))
                    || (b.Version == 1 && _inFlight.Contains((b.Coord, b.TargetLod, 0, localStageRev)));
                if (!alreadyInFlight)
                {
                    anyNearLod1Queued = true;
                    break;
                }
            }
        }
        int inFlightLod6 = 0;
        int inFlightUnloadedNonLod1 = 0;
        foreach (var k in _inFlight)
        {
            if (k.Lod >= 6)
                inFlightLod6++;
            if (k.Lod > 1 && !_loaded.ContainsKey(k.Coord))
                inFlightUnloadedNonLod1++;
        }

        foreach (var (coord, targetLod, stateVersion, cellFeatureRev, _, isNearLodUpgrade, rebuildKind, stageBReady) in _buildScratch)
        {
            int inFlightNow = Volatile.Read(ref _inFlightCount);
            if (inFlightNow >= MaxConcurrentBackgroundBuilds)
                break;
            bool isNearLod1Upgrade = isNearLodUpgrade && targetLod == 1;
            bool isUnloadedCell = !_loaded.ContainsKey(coord);
            bool allowUnloadedHorizonSlot = isUnloadedCell && !isNearLod1Upgrade && inFlightUnloadedNonLod1 < 2;
            if (anyNearLod1Queued && !isNearLod1Upgrade && !allowUnloadedHorizonSlot && inFlightNow >= 1)
                continue;
            if (!isNearLodUpgrade && !allowUnloadedHorizonSlot && inFlightNow >= MaxConcurrentBackgroundBuilds - 1)
                continue;
            int maxLod6 = isUnloadedCell ? 2 : 1;
            if (targetLod >= 6 && inFlightLod6 >= maxLod6)
                continue;

            int launchedWaterStageRev = currentWaterStageRev;
            var key = (coord, targetLod, stateVersion, launchedWaterStageRev);
            if (_inFlight.Contains(key)
                || (stateVersion == 1 && _inFlight.Contains((coord, targetLod, 0, launchedWaterStageRev))))
                continue;

            bool hasLoadedCell = _loaded.TryGetValue(coord, out LoadedCell loadedCell);
            bool canWaterOnly = rebuildKind == CellRebuildKind.WaterOnly
                && hasLoadedCell
                && loadedCell!.LodStepM == targetLod
                && loadedCell.GridHeights != null;
            bool canTerrainOnly = rebuildKind == CellRebuildKind.TerrainOnly
                && hasLoadedCell
                && loadedCell!.LodStepM == targetLod;
            float[] waterOnlyHeights = canWaterOnly ? loadedCell!.GridHeights : null!;
            int partialBedRev = (canWaterOnly || canTerrainOnly) ? GetCellBedRevision(world.Terrain, coord, cellSize) : 0;

            bool hasExistingState = world.Cells.TryGet(coord, out CellState existingState);
            byte outerMask = ComputeOuterLod2EdgeMask(coord, targetLod);
            _inFlight.Add(key);
            Interlocked.Increment(ref _inFlightCount);
            if (targetLod >= 6)
                inFlightLod6++;
            if (isUnloadedCell && targetLod > 1)
                inFlightUnloadedNonLod1++;
            TerrainField terrain = world.Terrain;
            WorldCellStore cellStore = world.Cells;
            bool needBgCellCreate = stageBReady && !hasExistingState;
            bool isStageAFallback = !stageBReady;

            _ = Task.Run(() =>
            {
                try
                {
                    if (_disposed)
                        return;
                    PreparedCell prepared;
                    if (canWaterOnly)
                    {
                        prepared = PrepareCellWaterOnlyData(
                            terrain, coord, targetLod, outerMask, stateVersion, cellFeatureRev, partialBedRev, waterOnlyHeights, isStageAFallback);
                        prepared.InFlightFeatureVersion = stateVersion;
                        prepared.InFlightWaterStageRevision = launchedWaterStageRev;
                    }
                    else if (canTerrainOnly)
                    {
                        WorldFeature[] workerFeatures = !isStageAFallback && targetLod <= 2 && existingState != null
                            ? existingState.Features.ToArray()
                            : Array.Empty<WorldFeature>();
                        BorderTreeSample[] workerBorderTrees = Array.Empty<BorderTreeSample>();
                        BorderObstacleSample[] workerBorderObstacles = Array.Empty<BorderObstacleSample>();
                        if (!isStageAFallback)
                        {
                            CollectBorderFeatures(
                                terrain, cellStore, coord, targetLod,
                                out workerBorderTrees, out workerBorderObstacles);
                        }
                        prepared = PrepareCellTerrainOnlyData(
                            terrain, coord, targetLod, outerMask, stateVersion, cellFeatureRev, partialBedRev,
                            workerFeatures, workerBorderTrees, workerBorderObstacles, isStageAFallback);
                        prepared.InFlightFeatureVersion = stateVersion;
                        prepared.InFlightWaterStageRevision = launchedWaterStageRev;
                    }
                    else
                    {
                        WorldFeature[] workerFeatures = Array.Empty<WorldFeature>();
                        int workerStateVersion = stateVersion;
                        int workerCellFeatureRev = cellFeatureRev;
                        BorderTreeSample[] workerBorderTrees = Array.Empty<BorderTreeSample>();
                        BorderObstacleSample[] workerBorderObstacles = Array.Empty<BorderObstacleSample>();
                        if (!isStageAFallback)
                        {
                            if (needBgCellCreate)
                            {
                                CellState created = cellStore.GetOrCreateProcedural(terrain, coord);
                                workerStateVersion = created.Version;
                                if (targetLod < 16)
                                {
                                    workerFeatures = created.Features.ToArray();
                                    workerCellFeatureRev = GetCellCellFeatureRevision(terrain, coord);
                                }
                            }
                            else if (targetLod < 16 && existingState != null)
                            {
                                cellStore.SyncEcoFeaturesIfStale(terrain, existingState);
                                workerStateVersion = existingState.Version;
                                workerFeatures = existingState.Features.ToArray();
                                workerCellFeatureRev = GetCellCellFeatureRevision(terrain, coord);
                            }
                            CollectBorderFeatures(
                                terrain, cellStore, coord, targetLod,
                                out workerBorderTrees, out workerBorderObstacles);
                        }
                        prepared = PrepareCellData(
                            terrain, coord, targetLod, outerMask, workerStateVersion, workerCellFeatureRev, workerFeatures, workerBorderTrees, workerBorderObstacles, isStageAFallback);
                        prepared.InFlightFeatureVersion = stateVersion;
                        prepared.InFlightWaterStageRevision = launchedWaterStageRev;
                    }
                    if (!_disposed)
                        _readyQueue.Enqueue(prepared);
                }
                catch (Exception ex)
                {
                    if (!_disposed)
                    {
                        _readyQueue.Enqueue(new PreparedCell
                        {
                            Coord = coord,
                            LodStepM = targetLod,
                            FeatureVersion = stateVersion,
                            InFlightFeatureVersion = stateVersion,
                            CellFeatureRevision = cellFeatureRev,
                            InFlightWaterStageRevision = launchedWaterStageRev,
                            Failed = true,
                            ErrorMessage = ex.Message,
                        });
                    }
                }
                finally
                {
                    Interlocked.Decrement(ref _inFlightCount);
                }
            });
        }
    }

    private void EnsureStartupCacheReady()
    {
        if (_startupCache == null)
            _startupCache = new WorldStartupCache(WorldStartupCache.DefaultCacheDir());
        if (_cacheRegistry == null)
            _cacheRegistry = new WorldStartupCache.AssetRegistry(_assets, _trackMesh, _trackMat);
    }

    private WorldStartupCache.CacheKey BuildStartupCacheKey(TerrainWorld world, CellCoord center)
        => new WorldStartupCache.CacheKey(
            world.Terrain.Seed,
            center.CellX,
            center.CellZ,
            _loadRadiusCells,
            WorldGrid.L3Meters.Meters().ToDisplayDouble(),
            OriginXMeters,
            OriginZMeters,
            world.Weather.DayOfYear.ToDisplayDouble(),
            world.Weather.HourOfDay.Hours().ToDisplayDouble());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetCellCellFeatureRevision(TerrainField terrain, CellCoord coord)
        => terrain.HasEcohydrologyCell(coord.CellX, coord.CellZ)
            ? terrain.GetCellFeatures(coord.CellX, coord.CellZ, materializeIfCompacted: false).CellFeatureRevision
            : 0;

    private bool TryLoadValidatedCachedCells(
        in WorldStartupCache.CacheKey cacheKey,
        TerrainWorld world,
        CellCoord center,
        double cellSize,
        int currentWaterStageRev,
        out List<PreparedCell> orderedCells)
    {
        orderedCells = null!;
        if (!_startupCache.TryLoadCells(cacheKey, _cacheRegistry, out List<PreparedCell> rawCells))
            return false;

        var byCoord = new Dictionary<CellCoord, PreparedCell>(rawCells.Count);
        for (int i = 0; i < rawCells.Count; i++)
            byCoord[rawCells[i].Coord] = rawCells[i];

        if (_buildScratch.Count == 0 || byCoord.Count < _buildScratch.Count)
            return false;

        var matched = new List<PreparedCell>(_buildScratch.Count);
        for (int i = 0; i < _buildScratch.Count; i++)
        {
            var req = _buildScratch[i];
            byte expectedMask = ComputeOuterLod2EdgeMask(req.Coord, req.TargetLod);
            if (!byCoord.TryGetValue(req.Coord, out PreparedCell cached)
                || cached.LodStepM != req.TargetLod
                || cached.OuterLod2EdgeMask != expectedMask)
            {
                return false;
            }
            cached.FeatureVersion = req.Version;
            cached.CellFeatureRevision = req.CellFeatureRev;
            cached.BedRevision = GetCellBedRevision(world.Terrain, req.Coord, cellSize);
            cached.WaterStageRevision = currentWaterStageRev;
            cached.CellStageBReady = req.StageBReady;
            matched.Add(cached);
        }

        orderedCells = matched;
        return true;
    }

    public void Stage1DiscoverWatershed(TerrainWorld world)
    {
        _terrainRef = world.Terrain;
        (Meter px, Meter pz) = world.ProjectedPositionMeters;
        double playerX = px.Meters().ToDisplayDouble();
        double playerZ = pz.Meters().ToDisplayDouble();
        RebaseOriginIfNeeded(playerX, playerZ);
        CellCoord center = CellCoord.FromWorld(px, pz);
        EnsureStartupCacheReady();
        _stagedCacheKey = BuildStartupCacheKey(world, center);
        _lastWeatherResetRevision = world.Weather.ResetRevision;

        CollectLoadRadiusCoords(center, _stagedBootstrapCoords);
    }

    public void Stage2StartFarRingAsync(TerrainField terrain, out bool fromCache)
    {
        while (_readyFarRing.TryDequeue(out _)) { }
        EnsureStartupCacheReady();
        WorldStartupCache.CacheKey cacheKey = _stagedCacheKey;
        bool tryCache = UseWorldStartupCache && !ForceFreshWorldStartup && _startupCache.HasMatchingFarRingHeader(cacheKey);
        _stagedFarRingFromCache = tryCache;
        fromCache = tryCache;

        StartFarRingTask(
            terrain, OriginXMeters, OriginZMeters, CurrentFarRingHoleRadiusM,
            tryCache: tryCache, cacheRef: _startupCache, cacheKey: cacheKey, allowSave: UseWorldStartupCache);
    }

    private void CollectLoadRadiusCoords(CellCoord center, List<CellCoord> output)
    {
        output.Clear();
        int loadR = _loadRadiusCells;
        float loadMaxD = LoadMaxDistCells;
        for (int dz = -loadR; dz <= loadR; dz++)
        {
            for (int dx = -loadR; dx <= loadR; dx++)
            {
                if (MathF.Sqrt(dx * dx + dz * dz) > loadMaxD)
                    continue;
                output.Add(new CellCoord(center.CellX + dx, center.CellZ + dz));
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ComputeCellApproachMetrics(
        CellCoord coord,
        double playerX,
        double playerZ,
        float playerCellX,
        float playerCellZ,
        double cellSize,
        out float cdx,
        out float cdz,
        out float contDist,
        out float borderDistM)
    {
        cdx = coord.CellX - playerCellX;
        cdz = coord.CellZ - playerCellZ;
        contDist = MathF.Sqrt(cdx * cdx + cdz * cdz);
        double halfCell = cellSize * 0.5;
        double cellMinX = coord.CellX * cellSize - halfCell;
        double cellMaxX = cellMinX + cellSize;
        double cellMinZ = coord.CellZ * cellSize - halfCell;
        double cellMaxZ = cellMinZ + cellSize;
        double borderDx = playerX < cellMinX ? (cellMinX - playerX) : (playerX > cellMaxX ? (playerX - cellMaxX) : 0.0);
        double borderDz = playerZ < cellMinZ ? (cellMinZ - playerZ) : (playerZ > cellMaxZ ? (playerZ - cellMaxZ) : 0.0);
        borderDistM = (float)Math.Sqrt(borderDx * borderDx + borderDz * borderDz);
    }

    private void StartFarRingTask(
        TerrainField terrain,
        double targetOx,
        double targetOz,
        float holeRadiusM,
        bool tryCache = false,
        WorldStartupCache cacheRef = null!,
        WorldStartupCache.CacheKey cacheKey = default,
        bool allowSave = false,
        int weatherResetRevision = 0)
    {
        _farRingInFlight = true;
        _ = Task.Run(() =>
        {
            try
            {
                if (_disposed)
                    return;
                PreparedFarRing farData;
                if (tryCache && cacheRef != null && cacheRef.TryLoadFarRing(cacheKey, out PreparedFarRing cachedFar))
                {
                    cachedFar.HoleRadiusM = holeRadiusM;
                    cachedFar.WeatherResetRevision = weatherResetRevision;
                    farData = cachedFar;
                }
                else
                {
                    if (tryCache)
                        _stagedFarRingFromCache = false;
                    farData = PrepareFarRingData(terrain, targetOx, targetOz, holeRadiusM);
                    farData.WeatherResetRevision = weatherResetRevision;
                    if (allowSave && cacheRef != null && !_disposed && !farData.Failed)
                    {
                        PreparedFarRing saveFar = farData;
                        _ = Task.Run(() => cacheRef.SaveFarRingAtomic(cacheKey, saveFar));
                    }
                }
                if (!_disposed)
                    _readyFarRing.Enqueue(farData);
            }
            catch (Exception ex)
            {
                if (!_disposed)
                {
                    _readyFarRing.Enqueue(new PreparedFarRing
                    {
                        OriginXMeters = targetOx,
                        OriginZMeters = targetOz,
                        HoleRadiusM = holeRadiusM,
                        WeatherResetRevision = weatherResetRevision,
                        Failed = true,
                        ErrorMessage = ex.Message,
                    });
                }
            }
        });
    }

    public bool TryCompleteStagedFarRing()
    {
        if (!_readyFarRing.TryDequeue(out PreparedFarRing readyFar))
            return false;

        _farRingInFlight = false;
        if (readyFar.Failed)
        {
            GD.PrintErr($"[TerrainStreamer3D] Staged far ring build failed: {readyFar.ErrorMessage}");
        }
        else
        {
            ApplyPreparedFarRing(readyFar);
            _farRingInitialized = true;
            if (_stagedFarRingFromCache)
                GD.Print("[TerrainStreamer3D] Loaded far-ring horizon from recent-world cache.");
        }
        return true;
    }

    public void Stage3StartCells(
        TerrainWorld world, Vector3 lookForward, double timeScale, out int totalCells, out bool fromCache)
    {
        _terrainRef = world.Terrain;
        (Meter px, Meter pz) = world.ProjectedPositionMeters;
        double playerX = px.Meters().ToDisplayDouble();
        double playerZ = pz.Meters().ToDisplayDouble();
        CellCoord center = CellCoord.FromWorld(px, pz);
        double cellSize = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
        // Track Unified2mHydrologyRevision (NOT WaterStageRevision, which increments on every 0.5 mm DynamicWater ripple!).
        int currentWaterStageRev = world.Terrain.Unified2mHydrologyRevision;
        EnsureStartupCacheReady();
        _stagedCacheKey = BuildStartupCacheKey(world, center);
        _lastWeatherResetRevision = world.Weather.ResetRevision;

        var stageBReadyBootstrap = new List<CellCoord>(_stagedBootstrapCoords.Count);
        StageBCoverageManager stageBCov = world.Terrain.LocalFluvialErosion.StageBCoverage;
        for (int i = 0; i < _stagedBootstrapCoords.Count; i++)
        {
            CellCoord c = _stagedBootstrapCoords[i];
            if (IsStageBNeighborhoodReady(stageBCov, c.CellX, c.CellZ))
                stageBReadyBootstrap.Add(c);
        }
        if (stageBReadyBootstrap.Count > 0)
            world.Cells.EnsureProceduralBatch(world.Terrain, stageBReadyBootstrap);
        CollectDesiredAndBuildCells(
            world, lookForward, timeScale,
            center, playerX, playerZ, cellSize, currentWaterStageRev, immediateBootstrap: true);

        int buildCount = _buildScratch.Count;
        totalCells = buildCount;
        _stagedTotalCount = buildCount;
        _stagedUploadedCount = 0;
        _stagedNextIndex = 0;
        _stagedFreshCellsForCache.Clear();
        while (_stagedReadyQueue.TryDequeue(out _)) { }

        if (buildCount <= 0)
        {
            _stagedCellsFromCache = false;
            fromCache = false;
            return;
        }

        if (UseWorldStartupCache && !ForceFreshWorldStartup
            && TryLoadValidatedCachedCells(_stagedCacheKey, world, center, cellSize, currentWaterStageRev, out List<PreparedCell> cachedCells))
        {
            _stagedCellsFromCache = true;
            fromCache = true;
            for (int i = 0; i < cachedCells.Count; i++)
                _stagedReadyQueue.Enqueue(cachedCells[i]);
            GD.Print($"[TerrainStreamer3D] Loaded {cachedCells.Count} startup cells from recent-world cache.");
            return;
        }

        _stagedCellsFromCache = false;
        fromCache = false;
        var snapshots = BuildCellSnapshots(world.Terrain, world.Cells, buildCount);

        TerrainField terrain = world.Terrain;
        int workerCount = Math.Clamp(System.Environment.ProcessorCount, 1, buildCount);
        for (int w = 0; w < workerCount; w++)
        {
            _ = Task.Run(() =>
            {
                while (!_disposed)
                {
                    int idx = Interlocked.Increment(ref _stagedNextIndex) - 1;
                    if (idx >= buildCount)
                        break;

                    var s = snapshots[idx];
                    try
                    {
                        PreparedCell prepared = PrepareCellData(
                            terrain, s.Coord, s.TargetLod, s.OuterLod2EdgeMask, s.StateVersion, s.CellFeatureRev, s.Features, s.BorderTrees, s.BorderObstacles, isStageAFallback: !s.StageBReady);
                        if (!_disposed)
                            _stagedReadyQueue.Enqueue(prepared);
                    }
                    catch (Exception ex)
                    {
                        if (!_disposed)
                        {
                            _stagedReadyQueue.Enqueue(new PreparedCell
                            {
                                Coord = s.Coord,
                                LodStepM = s.TargetLod,
                                FeatureVersion = s.StateVersion,
                                CellFeatureRevision = s.CellFeatureRev,
                                Failed = true,
                                ErrorMessage = ex.Message,
                            });
                        }
                    }
                }
            });
        }
    }

    public bool Stage3StepCells(TerrainWorld world, out int uploadedCount, out int totalCount)
    {
        int maxPerFrame = _stagedCellsFromCache ? 16 : 6;
        double budgetMs = _stagedCellsFromCache ? 40.0 : 25.0;
        int uploads = 0;
        long uploadStartTicks = Stopwatch.GetTimestamp();
        while (uploads < maxPerFrame && _stagedReadyQueue.TryDequeue(out PreparedCell ready))
        {
            if (ready.Failed)
            {
                GD.PrintErr($"[TerrainStreamer3D] Staged cell ({ready.Coord.CellX},{ready.Coord.CellZ}) failed: {ready.ErrorMessage}");
            }
            else
            {
                ApplyPreparedCell(ready);
                if (UseWorldStartupCache && !_stagedCellsFromCache)
                    _stagedFreshCellsForCache.Add(ready);
            }

            _stagedUploadedCount++;
            uploads++;
            if (uploads >= 4 && Stopwatch.GetElapsedTime(uploadStartTicks).TotalMilliseconds > budgetMs)
                break;
        }

        uploadedCount = _stagedUploadedCount;
        totalCount = _stagedTotalCount;
        if (_stagedUploadedCount < _stagedTotalCount)
            return false;

        if (UseWorldStartupCache && !_stagedCellsFromCache && _stagedFreshCellsForCache.Count == _stagedTotalCount && _stagedTotalCount > 0)
        {
            WorldStartupCache cacheRef = _startupCache;
            WorldStartupCache.AssetRegistry regRef = _cacheRegistry;
            WorldStartupCache.CacheKey cacheKey = _stagedCacheKey;
            var saveSnapshot = new List<PreparedCell>(_stagedFreshCellsForCache);
            _ = Task.Run(() => cacheRef.SaveCellsAtomic(cacheKey, regRef, saveSnapshot));
        }
        _stagedFreshCellsForCache.Clear();

        _stagedBootstrapCoords.Clear();
        LogBootstrapLod1Totals();
        return true;
    }

    private static bool IsStageBNeighborhoodReady(StageBCoverageManager stageB, int cellX, int cellZ)
    {
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                if (!stageB.TryGetL3Container(cellX + dx, cellZ + dz, out _))
                    return false;
            }
        }
        return true;
    }

    private void CollectDesiredAndBuildCells(
        TerrainWorld world, Vector3 lookForward, double timeScale,
        CellCoord center, double playerX, double playerZ, double cellSize,
        int currentWaterStageRev, bool immediateBootstrap = false)
    {
        _desiredCells.Clear();
        _buildScratch.Clear();
        Vector2 fwd2 = new Vector2(lookForward.X, lookForward.Z);
        if (fwd2.LengthSquared() > 1e-4f) fwd2 = fwd2.Normalized();
        bool isMoving = world.Moves && world.CreditedSpeedMps > SpeedMps.Zero;
        Vector2 moveDir2 = _lastMoveDir2.LengthSquared() > 0.1f ? _lastMoveDir2 : fwd2;
        float effSpeedMps = isMoving
            ? (float)(world.CreditedSpeedMps.Mps().ToDisplayDouble() * Math.Max(1.0, timeScale))
            : 0f;
        float speedBoost01 = isMoving ? Math.Clamp(effSpeedMps / 4.5f, 0.35f, 1.0f) : 0f;
        float playerCellX = (float)(playerX / cellSize);
        float playerCellZ = (float)(playerZ / cellSize);

        int loadR = _loadRadiusCells;
        float loadMaxD = LoadMaxDistCells;
        float lod2RadiusCells = float.IsPositiveInfinity(RealTreesLodMeters)
            ? 5.5f
            : Math.Clamp((RealTreesLodMeters * 0.55f) / CellSpanF, 2.25f, 5.5f);
        for (int dz = -loadR; dz <= loadR; dz++)
        {
            for (int dx = -loadR; dx <= loadR; dx++)
            {
                float gridDist = MathF.Sqrt(dx * dx + dz * dz);
                if (gridDist > loadMaxD) continue;

                var coord = new CellCoord(center.CellX + dx, center.CellZ + dz);
                ComputeCellApproachMetrics(
                    coord, playerX, playerZ, playerCellX, playerCellZ, cellSize,
                    out float cdx, out float cdz, out float contDist, out float borderDistM);

                bool hasLoaded = _loaded.TryGetValue(coord, out LoadedCell existing);
                bool stageBReady = IsStageBNeighborhoodReady(world.Terrain.LocalFluvialErosion.StageBCoverage, coord.CellX, coord.CellZ);
                float forwardExtendM = 0f;
                if (isMoving && contDist > 1e-3f && moveDir2.LengthSquared() > 0.1f)
                {
                    float dirX = cdx / contDist;
                    float dirZ = cdz / contDist;
                    float moveDot = moveDir2.X * dirX + moveDir2.Y * dirZ;
                    float fwdDot = fwd2.LengthSquared() > 0.1f ? (fwd2.X * dirX + fwd2.Y * dirZ) : moveDot;
                    float coneDot = MathF.Max(moveDot, fwdDot * 0.85f);
                    float coneWeight = GodotMath.SmoothStep01(0.15f, 0.85f, coneDot);
                    forwardExtendM = 30.0f * speedBoost01 * coneWeight;
                }
                float lod1BorderLimitM = 42.0f + forwardExtendM;
                bool wantLod1 = contDist <= 1.45f
                    || borderDistM <= lod1BorderLimitM
                    || (hasLoaded && existing.LodStepM == 1 && contDist <= 1.72f);
                bool wantLod2 = !wantLod1 && (contDist <= lod2RadiusCells
                    || (hasLoaded && existing.LodStepM <= 2 && contDist <= lod2RadiusCells + 0.30f));
                int targetLod = wantLod1 ? 1
                    : wantLod2 ? 2
                    : 6;

                int cellFeatureRev = (stageBReady && targetLod < 16)
                    ? GetCellCellFeatureRevision(world.Terrain, coord)
                    : (hasLoaded ? existing.CellFeatureRevision : 0);
                int stateVersion = 0;
                if (stageBReady && world.Cells.TryGet(coord, out CellState state))
                {
                    if (targetLod < 16)
                    {
                        if (immediateBootstrap)
                            world.Cells.SyncEcoFeaturesIfStale(world.Terrain, state);
                        stateVersion = state.Version;
                    }
                }

                _desiredCells[coord] = (targetLod, stateVersion, cellFeatureRev, stageBReady);
            }
        }

        foreach (var kv in _desiredCells)
        {
            CellCoord coord = kv.Key;
            int targetLod = kv.Value.TargetLod;
            int stateVersion = kv.Value.Version;
            int cellFeatureRev = kv.Value.CellFeatureRev;
            bool stageBReady = kv.Value.StageBReady;

            ComputeCellApproachMetrics(
                coord, playerX, playerZ, playerCellX, playerCellZ, cellSize,
                out float cdx, out float cdz, out float contDist, out float borderDistM);
            (Meter cOx, Meter cOz) = coord.OriginMeters();
            double cellMinX = cOx.Meters().ToDisplayDouble();
            double cellMinZ = cOz.Meters().ToDisplayDouble();

            bool hasLoaded = _loaded.TryGetValue(coord, out LoadedCell existing);
            byte outerMask = ComputeOuterLod2EdgeMask(coord, targetLod);

            bool isLodUpgrade = !hasLoaded || existing.LodStepM > targetLod;
            bool isStageBUpgrade = hasLoaded && !existing.CellStageBReady && stageBReady;
            bool isVersionRebuildOnly = hasLoaded && existing.LodStepM == targetLod
                && targetLod < 16
                && stageBReady
                && (existing.FeatureVersion != stateVersion || existing.CellFeatureRevision != cellFeatureRev);
            bool isWaterStageStale = hasLoaded && existing.HasWaterMeshes
                && existing.CellStageBReady
                && existing.WaterStageRevision != currentWaterStageRev;
            bool isOuterEdgeStale = hasLoaded && existing.LodStepM == targetLod && targetLod <= 2
                && existing.OuterLod2EdgeMask != outerMask;
            bool isFullRebuild = isLodUpgrade
                || (hasLoaded && existing.LodStepM != targetLod)
                || isVersionRebuildOnly
                || isStageBUpgrade;
            bool isTerrainOnlyRefresh = !isFullRebuild && isOuterEdgeStale;
            bool isWaterOnlyRefresh = !isFullRebuild && !isTerrainOnlyRefresh && isWaterStageStale;
            bool needsBuild = isFullRebuild || isTerrainOnlyRefresh || isWaterOnlyRefresh;

            if (needsBuild)
            {
                bool isNearLodUpgrade = isLodUpgrade && (targetLod == 1 || contDist <= 1.82f || borderDistM <= 74.0f);
                float coneBonus = contDist <= 1.25f ? -4.0f
                    : (contDist > 1e-3f && fwd2.LengthSquared() > 0.1f)
                        ? -1.6f * fwd2.Dot(new Vector2(cdx, cdz) / contDist)
                        : 0f;
                // Strictly prioritize near LOD1/LOD2 upgrades ahead of distant cells and eco/stage refreshes.
                float tierBonus = (isNearLodUpgrade && targetLod == 1) ? -25.0f
                    : isNearLodUpgrade ? -16.0f
                    : isLodUpgrade ? -6.0f
                    : isStageBUpgrade ? -2.0f
                    : (isVersionRebuildOnly || isWaterStageStale || isTerrainOnlyRefresh) ? 6.0f
                    : 0f;
                CellRebuildKind rebuildKind = isTerrainOnlyRefresh ? CellRebuildKind.TerrainOnly
                    : isWaterOnlyRefresh ? CellRebuildKind.WaterOnly
                    : CellRebuildKind.Full;
                _buildScratch.Add((coord, targetLod, stateVersion, cellFeatureRev, contDist + coneBonus + tierBonus, isNearLodUpgrade, rebuildKind, stageBReady));
            }
        }

        _buildScratch.Sort((a, b) => a.Priority.CompareTo(b.Priority));
    }

    private byte ComputeOuterLod2EdgeMask(CellCoord coord, int targetLod)
    {
        if (targetLod != 1 && targetLod != 2)
            return 0;

        bool IsOuter(int dx, int dz)
        {
            var nb = new CellCoord(coord.CellX + dx, coord.CellZ + dz);
            return !_desiredCells.TryGetValue(nb, out var d)
                || (targetLod == 1 ? d.TargetLod >= 2 : d.TargetLod > 2);
        }

        byte mask = 0;
        if (IsOuter(-1, 0)) mask |= 1 << 0;
        if (IsOuter( 1, 0)) mask |= 1 << 1;
        if (IsOuter( 0,-1)) mask |= 1 << 2;
        if (IsOuter( 0, 1)) mask |= 1 << 3;
        if (IsOuter(-1,-1)) mask |= 1 << 4;
        if (IsOuter( 1,-1)) mask |= 1 << 5;
        if (IsOuter(-1, 1)) mask |= 1 << 6;
        if (IsOuter( 1, 1)) mask |= 1 << 7;
        return mask;
    }

    private (CellCoord Coord, int TargetLod, byte OuterLod2EdgeMask, int StateVersion, int CellFeatureRev, WorldFeature[] Features, BorderTreeSample[] BorderTrees, BorderObstacleSample[] BorderObstacles, bool StageBReady)[]
        BuildCellSnapshots(TerrainField terrain, WorldCellStore cells, int buildCount)
    {
        var snapshots = new (CellCoord Coord, int TargetLod, byte OuterLod2EdgeMask, int StateVersion, int CellFeatureRev, WorldFeature[] Features, BorderTreeSample[] BorderTrees, BorderObstacleSample[] BorderObstacles, bool StageBReady)[buildCount];
        for (int i = 0; i < buildCount; i++)
        {
            var (coord, targetLod, stateVersion, cellFeatureRev, _, _, _, stageBReady) = _buildScratch[i];
            WorldFeature[] featuresSnapshot = Array.Empty<WorldFeature>();
            BorderTreeSample[] borderTrees = Array.Empty<BorderTreeSample>();
            BorderObstacleSample[] borderObstacles = Array.Empty<BorderObstacleSample>();
            byte outerMask = ComputeOuterLod2EdgeMask(coord, targetLod);
            if (stageBReady)
            {
                if (targetLod < 16 && cells.TryGet(coord, out CellState state))
                    featuresSnapshot = state.Features.ToArray();
                CollectBorderFeatures(
                    terrain, cells, coord, targetLod,
                    out borderTrees, out borderObstacles);
            }
            snapshots[i] = (coord, targetLod, outerMask, stateVersion, cellFeatureRev, featuresSnapshot, borderTrees, borderObstacles, stageBReady);
        }
        return snapshots;
    }

    private void LogBootstrapLod1Totals()
    {
        int totalRoots = 0;
        int totalGrass = 0;
        foreach (LoadedCell c in _loaded.Values)
        {
            if (c.LodStepM == 1)
            {
                totalRoots += c.ExposedRootCount;
                totalGrass += c.GrassTuftCount;
            }
        }
        GD.Print($"[TerrainStreamer3D] Bootstrap LOD1 totals: cells={_loaded.Count}, exposedRoots={totalRoots}, grassTufts={totalGrass}");
    }

    private static readonly Mesh.ArrayFormat TerrainMeshFormatFlags = (Mesh.ArrayFormat)(
        ((long)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom0Shift)
        | (long)Mesh.ArrayFormat.FormatCustom0
        | ((long)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom1Shift)
        | (long)Mesh.ArrayFormat.FormatCustom1
        | ((long)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom2Shift)
        | (long)Mesh.ArrayFormat.FormatCustom2
        | ((long)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom3Shift)
        | (long)Mesh.ArrayFormat.FormatCustom3);

    private static readonly Mesh.ArrayFormat WaterMeshFormatFlags = (Mesh.ArrayFormat)(
        ((long)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom0Shift)
        | (long)Mesh.ArrayFormat.FormatCustom0);

    private static ArrayMesh BuildTerrainArrayMesh(
        Vector3[] verts,
        Vector3[] normals,
        float[] tangents,
        Color[] colors,
        Vector2[] uvs,
        Vector2[] uvs2,
        float[] custom0,
        float[] custom1,
        float[] custom2,
        float[] custom3,
        int[] indices,
        ArrayMesh reuseMesh = null!)
    {
        var arrays = BuildTerrainSurfaceArrays(
            verts, normals, tangents, colors, uvs, uvs2, custom0, custom1, custom2, custom3, indices);
        ArrayMesh mesh = reuseMesh ?? new ArrayMesh();
        if (reuseMesh != null)
            mesh.ClearSurfaces();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays, null, null, TerrainMeshFormatFlags);
        return mesh;
    }

    private static void AddWaterSurfaceMesh(
        Node3D parent,
        string name,
        Vector3[] verts,
        Vector3[] normals,
        float[] tangents,
        float[] custom0,
        Vector2[] uvs,
        Vector2[] uvs2,
        int[] indices,
        Material material)
    {
        var arrays = new global::Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        if (tangents != null)
            arrays[(int)Mesh.ArrayType.Tangent] = tangents;
        arrays[(int)Mesh.ArrayType.Custom0] = custom0;
        arrays[(int)Mesh.ArrayType.TexUV] = uvs;
        arrays[(int)Mesh.ArrayType.TexUV2] = uvs2;
        arrays[(int)Mesh.ArrayType.Index] = indices;

        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays, null, null, WaterMeshFormatFlags);
        parent.AddChild(new MeshInstance3D
        {
            Name = name,
            Mesh = mesh,
            MaterialOverride = material,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        });
    }

    private static global::Godot.Collections.Array BuildTerrainSurfaceArrays(
        Vector3[] verts,
        Vector3[] normals,
        float[] tangents,
        Color[] colors,
        Vector2[] uvs,
        Vector2[] uvs2,
        float[] custom0,
        float[] custom1,
        float[] custom2,
        float[] custom3,
        int[] indices)
    {
        var arrays = new global::Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.Tangent] = tangents;
        arrays[(int)Mesh.ArrayType.Color] = colors;
        arrays[(int)Mesh.ArrayType.TexUV] = uvs;
        arrays[(int)Mesh.ArrayType.TexUV2] = uvs2;
        arrays[(int)Mesh.ArrayType.Custom0] = custom0;
        arrays[(int)Mesh.ArrayType.Custom1] = custom1;
        arrays[(int)Mesh.ArrayType.Custom2] = custom2;
        arrays[(int)Mesh.ArrayType.Custom3] = custom3;
        arrays[(int)Mesh.ArrayType.Index] = indices;
        return arrays;
    }

    private bool TryGetBilinearCell(
        double wx, double wz,
        out LoadedCell cell,
        out int i00, out int i10, out int i01, out int i11,
        out float w00, out float w10, out float w01, out float w11)
    {
        CellCoord coord = CellCoord.FromWorld(Meter.Create(wx), Meter.Create(wz));
        if (!_loaded.TryGetValue(coord, out cell!)
            || cell.GridCustom1 == null
            || cell.GridUvs2 == null
            || cell.GridNormals == null
            || cell.VSide < 2
            || cell.LodStepM <= 0)
        {
            i00 = i10 = i01 = i11 = 0;
            w00 = w10 = w01 = w11 = 0f;
            return false;
        }

        double fx = (wx - cell.MinXMeters) / cell.LodStepM;
        double fz = (wz - cell.MinZMeters) / cell.LodStepM;
        int maxCell = cell.VSide - 2;
        int ix0 = Math.Clamp((int)Math.Floor(fx), 0, maxCell);
        int iz0 = Math.Clamp((int)Math.Floor(fz), 0, maxCell);
        float tx = Math.Clamp((float)(fx - ix0), 0.0f, 1.0f);
        float tz = Math.Clamp((float)(fz - iz0), 0.0f, 1.0f);

        i00 = iz0 * cell.VSide + ix0;
        i10 = i00 + 1;
        i01 = (iz0 + 1) * cell.VSide + ix0;
        i11 = i01 + 1;
        float omx = 1.0f - tx;
        float omz = 1.0f - tz;
        w00 = omx * omz;
        w10 = tx * omz;
        w01 = omx * tz;
        w11 = tx * tz;
        return true;
    }

    /// <summary>
    /// Samples bare terrain height, bare unit normal, and per-vertex snow state (CUSTOM1 + canopy shade)
    /// at world (wx, wz) via a single O(1) bilinear lookup into the loaded cell grid.
    /// </summary>
    public bool TrySampleCellSnowAndSurface(
        double wx, double wz,
        out float bareHeightMeters,
        out Vector3 bareNormal,
        out float distToWaterM,
        out float treeWellDeficit,
        out float dripBermGain,
        out float emergentDriftMult,
        out float canopyShade)
    {
        if (!TryGetBilinearCell(
                wx, wz,
                out LoadedCell cell,
                out int i00, out int i10, out int i01, out int i11,
                out float w00, out float w10, out float w01, out float w11)
            || cell.GridHeights == null)
        {
            bareHeightMeters = 0f;
            bareNormal = Vector3.Up;
            distToWaterM = 6.0f;
            treeWellDeficit = 0.0f;
            dripBermGain = 0.0f;
            emergentDriftMult = 1.0f;
            canopyShade = 0.0f;
            return false;
        }

        float[] c1 = cell.GridCustom1;
        bareHeightMeters = SampleGridTriangleHeight(
            cell.GridHeights, cell.VSide, 0f, cell.LodStepM,
            (float)(wx - cell.MinXMeters), (float)(wz - cell.MinZMeters), c1);

        Vector3[] nrms = cell.GridNormals;
        Vector3 blended = nrms[i00] * w00 + nrms[i10] * w10 + nrms[i01] * w01 + nrms[i11] * w11;
        bareNormal = blended.LengthSquared() > 1e-8f ? blended.Normalized() : Vector3.Up;

        int k00 = i00 * 4;
        int k10 = i10 * 4;
        int k01 = i01 * 4;
        int k11 = i11 * 4;
        distToWaterM = c1[k00 + 0] * w00 + c1[k10 + 0] * w10 + c1[k01 + 0] * w01 + c1[k11 + 0] * w11;
        treeWellDeficit = c1[k00 + 1] * w00 + c1[k10 + 1] * w10 + c1[k01 + 1] * w01 + c1[k11 + 1] * w11;
        dripBermGain = c1[k00 + 2] * w00 + c1[k10 + 2] * w10 + c1[k01 + 2] * w01 + c1[k11 + 2] * w11;
        emergentDriftMult = c1[k00 + 3] * w00 + c1[k10 + 3] * w10 + c1[k01 + 3] * w01 + c1[k11 + 3] * w11;

        Vector2[] u2 = cell.GridUvs2;
        canopyShade = u2[i00].Y * w00 + u2[i10].Y * w10 + u2[i01].Y * w01 + u2[i11].Y * w11;
        return true;
    }

    /// <summary>
    /// Samples the rendered bare terrain height (m) at world (wx, wz) using the exact
    /// contour-aligned mesh triangle diagonal of the loaded cell height grid.
    /// </summary>
    public bool TrySampleCellBareHeightMeters(double wx, double wz, out float bareHeightMeters)
    {
        if (!TryGetBilinearCell(
                wx, wz,
                out LoadedCell cell,
                out _, out _, out _, out _,
                out _, out _, out _, out _)
            || cell.GridHeights == null)
        {
            bareHeightMeters = 0f;
            return false;
        }

        bareHeightMeters = SampleGridTriangleHeight(
            cell.GridHeights,
            cell.VSide,
            0f,
            cell.LodStepM,
            (float)(wx - cell.MinXMeters),
            (float)(wz - cell.MinZMeters),
            cell.GridCustom1);
        return true;
    }

    private void ApplyPreparedCell(PreparedCell prepared)
    {
        if (prepared.RebuildKind == CellRebuildKind.WaterOnly)
        {
            if (!_loaded.TryGetValue(prepared.Coord, out LoadedCell waterCell) || waterCell.LodStepM != prepared.LodStepM)
                return;

            Node oldWater = waterCell.FeaturesRoot.GetNodeOrNull("HydrologyWater");
            if (oldWater != null)
            {
                waterCell.FeaturesRoot.RemoveChild(oldWater);
                oldWater.QueueFree();
            }

            if (prepared.WaterVerts != null && prepared.WaterIndices != null
                && prepared.WaterIndices.Length > 0 && WildernessAssets.HydrologyWaterMaterial != null)
            {
                AddWaterSurfaceMesh(
                    waterCell.FeaturesRoot, "HydrologyWater",
                    prepared.WaterVerts, prepared.WaterNormals, null!, prepared.WaterCustom0,
                    prepared.WaterUvs, prepared.WaterUvs2, prepared.WaterIndices,
                    WildernessAssets.HydrologyWaterMaterial);
            }

            waterCell.WaterStageRevision = prepared.WaterStageRevision;
            waterCell.HasWaterMeshes = prepared.WaterIndices != null && prepared.WaterIndices.Length > 0;
            return;
        }

        if (prepared.RebuildKind == CellRebuildKind.TerrainOnly)
        {
            if (!_loaded.TryGetValue(prepared.Coord, out LoadedCell terrainCell) || terrainCell.LodStepM != prepared.LodStepM)
                return;

            ArrayMesh updatedTerrainMesh = BuildTerrainArrayMesh(
                prepared.Verts,
                prepared.Normals,
                prepared.Tangents,
                prepared.Colors,
                prepared.Uvs,
                prepared.Uvs2,
                prepared.Custom0,
                prepared.Custom1,
                prepared.Custom2,
                prepared.Custom3,
                prepared.Indices,
                terrainCell.TerrainMesh.Mesh as ArrayMesh);
            if (terrainCell.TerrainMesh.Mesh is not ArrayMesh)
                terrainCell.TerrainMesh.Mesh = updatedTerrainMesh;
            int tCells = Math.Max(1, (int)WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble() / prepared.LodStepM);
            terrainCell.VSide = tCells + 1;
            terrainCell.GridHeights = prepared.GridHeights;
            terrainCell.GridNormals = prepared.Normals;
            terrainCell.GridCustom1 = prepared.Custom1;
            terrainCell.GridUvs2 = prepared.Uvs2;
            terrainCell.OuterLod2EdgeMask = prepared.OuterLod2EdgeMask;
            return;
        }

        (Meter ox, Meter oz) = prepared.Coord.OriginMeters();
        double minX = ox.Meters().ToDisplayDouble();
        double minZ = oz.Meters().ToDisplayDouble();

        ArrayMesh terrainMesh = BuildTerrainArrayMesh(
            prepared.Verts,
            prepared.Normals,
            prepared.Tangents,
            prepared.Colors,
            prepared.Uvs,
            prepared.Uvs2,
            prepared.Custom0,
            prepared.Custom1,
            prepared.Custom2,
            prepared.Custom3,
            prepared.Indices);

        if (!_loaded.TryGetValue(prepared.Coord, out LoadedCell entry))
        {
            var root = new Node3D
            {
                Position = WorldToLocal(minX, 0.0, minZ),
            };
            var meshNode = new MeshInstance3D
            {
                MaterialOverride = _assets.TerrainMaterial,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.On,
            };
            var featuresRoot = new Node3D();
            root.AddChild(meshNode);
            root.AddChild(featuresRoot);
            AddChild(root);

            entry = new LoadedCell
            {
                Coord = prepared.Coord,
                Root = root,
                TerrainMesh = meshNode,
                FeaturesRoot = featuresRoot,
            };
            _loaded[prepared.Coord] = entry;
        }

        int cells = Math.Max(1, (int)WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble() / prepared.LodStepM);
        entry.TerrainMesh.Mesh = terrainMesh;
        entry.TerrainMesh.CastShadow = prepared.LodStepM == 1
            ? GeometryInstance3D.ShadowCastingSetting.On
            : GeometryInstance3D.ShadowCastingSetting.Off;
        entry.MinXMeters = minX;
        entry.MinZMeters = minZ;
        entry.VSide = cells + 1;
        entry.GridHeights = prepared.GridHeights;
        entry.GridNormals = prepared.Normals;
        entry.GridCustom1 = prepared.Custom1;
        entry.GridUvs2 = prepared.Uvs2;
        entry.LodStepM = prepared.LodStepM;
        entry.OuterLod2EdgeMask = prepared.OuterLod2EdgeMask;

        foreach (Node child in entry.FeaturesRoot.GetChildren())
            child.QueueFree();
        entry.LodBuckets.Clear();

        foreach (PreparedBucket b in prepared.FeatureBuckets)
        {
            MultiMeshInstance3D mmi = AddMultiMeshBucket(
                entry.FeaturesRoot, b.Mesh, b.Material, b.Transforms,
                colors: b.Colors,
                castShadow: b.CastShadow,
                visibilityRangeEndM: b.VisibilityRangeEndM,
                visibilityRangeEndMarginM: b.VisibilityRangeEndMarginM,
                lodBias: b.LodBias);
            if (mmi != null)
            {
                ApplyLodToBucketNode(mmi, b.LodCategory, b.VisibilityRangeEndM, b.VisibilityRangeEndMarginM);
                entry.LodBuckets.Add((mmi, b.LodCategory, b.VisibilityRangeEndM, b.VisibilityRangeEndMarginM));
            }
        }

        if (prepared.WaterVerts != null && prepared.WaterIndices != null
            && prepared.WaterIndices.Length > 0 && WildernessAssets.HydrologyWaterMaterial != null)
        {
            AddWaterSurfaceMesh(
                entry.FeaturesRoot, "HydrologyWater",
                prepared.WaterVerts, prepared.WaterNormals, null!, prepared.WaterCustom0,
                prepared.WaterUvs, prepared.WaterUvs2, prepared.WaterIndices,
                WildernessAssets.HydrologyWaterMaterial);
        }

        entry.ExposedRootCount = prepared.ExposedRootCount;
        entry.GrassTuftCount = prepared.GrassTuftCount;
        entry.FeatureVersion = prepared.LodStepM >= 16 ? -1 : prepared.FeatureVersion;
        entry.CellFeatureRevision = prepared.LodStepM >= 16 ? -1 : prepared.CellFeatureRevision;
        entry.WaterStageRevision = prepared.WaterStageRevision;
        entry.CellStageBReady = prepared.CellStageBReady;
        entry.HasWaterMeshes = prepared.WaterIndices != null && prepared.WaterIndices.Length > 0;

        if (_terrainRef != null)
        {
            int cellTag = CellSourceTag(prepared.Coord);
            _pendingDynObstacleOps.Add(new PendingDynamicObstacleOp(
                cellTag,
                prepared.DynamicBoulders.Count > 0 ? prepared.DynamicBoulders : null,
                prepared.DynamicLogs.Count > 0 ? prepared.DynamicLogs : null));
        }
    }

    /// <summary>Asynchronous, 1-cell-per-frame terrain-mesh-only rebuild for L3 (54 m) cells affected by live DynamicWater bed edits.</summary>
    public void RebuildDirtyBedCells(TerrainWorld world, IReadOnlyList<CellCoord> dirtyCoords)
    {
        if (world == null)
            return;

        _terrainRef = world.Terrain;
        if (dirtyCoords != null)
        {
            for (int i = 0; i < dirtyCoords.Count; i++)
            {
                CellCoord coord = dirtyCoords[i];
                if (_loaded.ContainsKey(coord) && _pendingDirtyBedSet.Add(coord))
                    _pendingDirtyBedCells.Enqueue(coord);
            }
        }

        if (_readyDirtyBedQueue.TryDequeue(out PreparedCell ready))
        {
            _dirtyBedTaskInFlight = false;
            double dirtyCellSize = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
            if (ready.Failed)
            {
                GD.PrintErr($"[TerrainStreamer3D] Dirty-bed cell ({ready.Coord.CellX},{ready.Coord.CellZ}) failed: {ready.ErrorMessage}");
            }
            else if (ready.BedRevision != GetCellBedRevision(world.Terrain, ready.Coord, dirtyCellSize))
            {
                if (_loaded.ContainsKey(ready.Coord) && _pendingDirtyBedSet.Add(ready.Coord))
                    _pendingDirtyBedCells.Enqueue(ready.Coord);
            }
            else if (_loaded.TryGetValue(ready.Coord, out LoadedCell entry) && entry.LodStepM == ready.LodStepM)
            {
                ArrayMesh builtMesh = BuildTerrainArrayMesh(
                    ready.Verts,
                    ready.Normals,
                    ready.Tangents,
                    ready.Colors,
                    ready.Uvs,
                    ready.Uvs2,
                    ready.Custom0,
                    ready.Custom1,
                    ready.Custom2,
                    ready.Custom3,
                    ready.Indices,
                    entry.TerrainMesh.Mesh as ArrayMesh);
                if (entry.TerrainMesh.Mesh is not ArrayMesh)
                    entry.TerrainMesh.Mesh = builtMesh;
                int cells = Math.Max(1, (int)WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble() / ready.LodStepM);
                entry.VSide = cells + 1;
                entry.GridHeights = ready.GridHeights;
                entry.GridNormals = ready.Normals;
                entry.GridCustom1 = ready.Custom1;
                entry.GridUvs2 = ready.Uvs2;
            }
        }

        if (_dirtyBedTaskInFlight || _pendingDirtyBedCells.Count == 0)
            return;

        while (_pendingDirtyBedCells.Count > 0)
        {
            CellCoord coord = _pendingDirtyBedCells.Dequeue();
            _pendingDirtyBedSet.Remove(coord);
            if (!_loaded.TryGetValue(coord, out LoadedCell entry))
                continue;

            int stepM = entry.LodStepM;
            byte outerMask = ComputeOuterLod2EdgeMask(coord, stepM);
            int featureVer = entry.FeatureVersion;
            double cellSize = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
            (Meter ox, Meter oz) = coord.OriginMeters();
            double minX = ox.Meters().ToDisplayDouble();
            double minZ = oz.Meters().ToDisplayDouble();

            WorldFeature[] featuresSnapshot = Array.Empty<WorldFeature>();
            if (stepM <= 2 && world.Cells.TryGet(coord, out CellState state))
                featuresSnapshot = state.Features.ToArray();
            TerrainField terrain = world.Terrain;
            WorldCellStore cellStore = world.Cells;
            int bedRev = GetCellBedRevision(terrain, coord, cellSize);
            bool isStageAFallback = !entry.CellStageBReady;

            _dirtyBedTaskInFlight = true;
            _ = Task.Run(() =>
            {
                var prepared = new PreparedCell
                {
                    Coord = coord,
                    LodStepM = stepM,
                    OuterLod2EdgeMask = outerMask,
                    FeatureVersion = featureVer,
                    BedRevision = bedRev,
                    CellStageBReady = !isStageAFallback,
                };
                try
                {
                    if (_disposed)
                        return;
                    BorderTreeSample[] borderTrees = Array.Empty<BorderTreeSample>();
                    BorderObstacleSample[] borderObstacles = Array.Empty<BorderObstacleSample>();
                    if (!isStageAFallback)
                    {
                        CollectBorderFeatures(
                            terrain, cellStore, coord, stepM,
                            out borderTrees, out borderObstacles);
                    }
                    PrepareTerrainCellArrays(
                        terrain,
                        minX,
                        minZ,
                        (int)cellSize,
                        stepM,
                        outerMask,
                        (!isStageAFallback && stepM <= 2) ? featuresSnapshot : null!,
                        borderTrees,
                        borderObstacles,
                        prepared,
                        isStageAFallback);
                    if (!_disposed)
                        _readyDirtyBedQueue.Enqueue(prepared);
                }
                catch (Exception ex)
                {
                    prepared.Failed = true;
                    prepared.ErrorMessage = ex.Message;
                    if (!_disposed)
                        _readyDirtyBedQueue.Enqueue(prepared);
                }
            });
            break;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsSiteClearForWoodyOrAspen(
        TerrainField terrain, FeatureKind kind, Meter xMeters, Meter zMeters, PlantGuild? ecoGuild = null)
    {
        if (kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree or FeatureKind.BrushPatch
            && WorldCellStore.IsWaterOrCarvedBedForWoody(
                terrain, xMeters, zMeters,
                isRiparianShrub: kind == FeatureKind.BrushPatch && ecoGuild == PlantGuild.RiparianShrub))
            return false;
        if (kind == FeatureKind.DeciduousTree
            && !WorldCellStore.IsAspenSiteClearOfRockslide(terrain, xMeters, zMeters))
            return false;
        return true;
    }

    private static void CollectBorderFeatures(
        TerrainField terrain,
        WorldCellStore cells,
        CellCoord coord,
        int targetLod,
        out BorderTreeSample[] borderTrees,
        out BorderObstacleSample[] borderObstacles)
    {
        if (targetLod >= 16)
        {
            borderTrees = Array.Empty<BorderTreeSample>();
            borderObstacles = Array.Empty<BorderObstacleSample>();
            return;
        }

        bool includeObstacles = targetLod <= 2;

        (Meter ox, Meter oz) = coord.OriginMeters();
        double minX = ox.Meters().ToDisplayDouble();
        double minZ = oz.Meters().ToDisplayDouble();
        double cellSize = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
        double maxX = minX + cellSize;
        double maxZ = minZ + cellSize;
        const double treeMarginM = 16.0;
        const double obstacleMarginM = 16.0;
        var treeList = new List<BorderTreeSample>();
        var obsList = new List<BorderObstacleSample>();

        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dz == 0)
                    continue;
                var neighborCoord = new CellCoord(coord.CellX + dx, coord.CellZ + dz);
                if (!cells.TryGet(neighborCoord, out CellState neighborState))
                    continue;

                foreach (WorldFeature f in neighborState.Features)
                {
                    double wx = f.XMeters.Meters().ToDisplayDouble();
                    double wz = f.ZMeters.Meters().ToDisplayDouble();
                    double dxBox = wx < minX ? minX - wx : (wx > maxX ? wx - maxX : 0.0);
                    double dzBox = wz < minZ ? minZ - wz : (wz > maxZ ? wz - maxZ : 0.0);
                    double distSq = dxBox * dxBox + dzBox * dzBox;

                    if (f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree)
                    {
                        if (distSq > treeMarginM * treeMarginM)
                            continue;
                        if (!IsSiteClearForWoodyOrAspen(terrain, f.Kind, f.XMeters, f.ZMeters, f.EcoGuild))
                            continue;

                        treeList.Add(new BorderTreeSample
                        {
                            LocalX = (float)(wx - minX),
                            LocalZ = (float)(wz - minZ),
                            HeightM = (float)f.HeightMeters.Meters().ToDisplayDouble(),
                            ScaleFrac = (float)f.ScaleFrac.ToDisplayDouble(),
                            IsConifer = f.Kind == FeatureKind.ConiferTree,
                            Deadness = (float)f.DeadnessFrac.ToDisplayDouble(),
                        });
                    }
                    else if (includeObstacles && f.Kind is FeatureKind.Boulder or FeatureKind.RockOverhang or FeatureKind.DeadfallLog or FeatureKind.BrushPatch)
                    {
                        if (distSq > obstacleMarginM * obstacleMarginM)
                            continue;
                        if (f.Kind == FeatureKind.Boulder && f.IsExhumedLagBoulder && f.HeightMeters.Meters().ToDisplayDouble() < 0.35)
                            continue;
                        if (!IsSiteClearForWoodyOrAspen(terrain, f.Kind, f.XMeters, f.ZMeters, f.EcoGuild))
                            continue;

                        obsList.Add(new BorderObstacleSample
                        {
                            Kind = f.Kind,
                            LocalX = (float)(wx - minX),
                            LocalZ = (float)(wz - minZ),
                            HeightM = (float)f.HeightMeters.Meters().ToDisplayDouble(),
                            ScaleFrac = (float)f.ScaleFrac.ToDisplayDouble(),
                            YawRadians = (float)f.YawRadians.ToDisplayDouble(),
                        });
                    }
                }
            }
        }

        borderTrees = treeList.Count == 0 ? Array.Empty<BorderTreeSample>() : treeList.ToArray();
        borderObstacles = obsList.Count == 0 ? Array.Empty<BorderObstacleSample>() : obsList.ToArray();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetCellBedRevision(TerrainField terrain, CellCoord coord, double cellSize)
    {
        (Meter ox, Meter oz) = coord.OriginMeters();
        double minX = ox.Meters().ToDisplayDouble();
        double minZ = oz.Meters().ToDisplayDouble();
        return terrain.DynamicWater.GetMaxBedRevisionInBounds(
            ox, Meter.Create(minX + cellSize),
            oz, Meter.Create(minZ + cellSize));
    }

    private static PreparedCell PrepareCellWaterOnlyData(
        TerrainField terrain, CellCoord coord, int lodStepM, byte outerLod2EdgeMask,
        int featureVersion, int cellFeatureRevision, int bedRevision, float[] existingGridHeights,
        bool isStageAFallback = false)
    {
        int cellSize = (int)WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
        int cells = Math.Max(1, cellSize / lodStepM);
        int vSide = cells + 1;
        (Meter ox, Meter oz) = coord.OriginMeters();
        double minX = ox.Meters().ToDisplayDouble();
        double minZ = oz.Meters().ToDisplayDouble();

        var waterSamples = new WaterSample[vSide * vSide];
        for (int iz = 0; iz < vSide; iz++)
        {
            Meter zm = Meter.Create(minZ + iz * lodStepM);
            int row = iz * vSide;
            for (int ix = 0; ix < vSide; ix++)
            {
                Meter xm = Meter.Create(minX + ix * lodStepM);
                if (isStageAFallback)
                    terrain.SampleStageAFallbackElevationAndStaticWater(xm, zm, out _, out waterSamples[row + ix]);
                else
                    waterSamples[row + ix] = terrain.WaterAt(xm, zm);
            }
        }

        var prepared = new PreparedCell
        {
            Coord = coord,
            LodStepM = lodStepM,
            OuterLod2EdgeMask = outerLod2EdgeMask,
            FeatureVersion = featureVersion,
            CellFeatureRevision = cellFeatureRevision,
            BedRevision = bedRevision,
            WaterStageRevision = terrain.Unified2mHydrologyRevision,
            RebuildKind = CellRebuildKind.WaterOnly,
            CellStageBReady = !isStageAFallback,
        };
        BuildCellWaterSurfaceMesh(terrain, vSide, cells, lodStepM, minX, minZ, existingGridHeights, waterSamples, prepared, isStageAFallback);
        return prepared;
    }

    private PreparedCell PrepareCellTerrainOnlyData(
        TerrainField terrain, CellCoord coord, int lodStepM, byte outerLod2EdgeMask,
        int featureVersion, int cellFeatureRevision, int bedRevision,
        WorldFeature[] featuresSnapshot, BorderTreeSample[] borderTrees, BorderObstacleSample[] borderObstacles,
        bool isStageAFallback = false)
    {
        double size = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
        (Meter ox, Meter oz) = coord.OriginMeters();
        double minX = ox.Meters().ToDisplayDouble();
        double minZ = oz.Meters().ToDisplayDouble();

        var prepared = new PreparedCell
        {
            Coord = coord,
            LodStepM = lodStepM,
            OuterLod2EdgeMask = outerLod2EdgeMask,
            FeatureVersion = featureVersion,
            CellFeatureRevision = cellFeatureRevision,
            BedRevision = bedRevision,
            WaterStageRevision = terrain.Unified2mHydrologyRevision,
            RebuildKind = CellRebuildKind.TerrainOnly,
            CellStageBReady = !isStageAFallback,
        };
        PrepareTerrainCellArrays(
            terrain,
            minX,
            minZ,
            (int)size,
            lodStepM,
            outerLod2EdgeMask,
            (!isStageAFallback && lodStepM <= 2) ? featuresSnapshot : null!,
            borderTrees,
            borderObstacles,
            prepared,
            isStageAFallback);
        return prepared;
    }

    private PreparedCell PrepareCellData(
        TerrainField terrain, CellCoord coord, int lodStepM, byte outerLod2EdgeMask, int featureVersion, int cellFeatureRevision,
        WorldFeature[] featuresSnapshot, BorderTreeSample[] borderTrees, BorderObstacleSample[] borderObstacles,
        bool isStageAFallback = false)
    {
        double size = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
        (Meter ox, Meter oz) = coord.OriginMeters();
        double minX = ox.Meters().ToDisplayDouble();
        double minZ = oz.Meters().ToDisplayDouble();

        var prepared = new PreparedCell
        {
            Coord = coord,
            LodStepM = lodStepM,
            OuterLod2EdgeMask = outerLod2EdgeMask,
            FeatureVersion = featureVersion,
            CellFeatureRevision = cellFeatureRevision,
            BedRevision = terrain.DynamicWater.GetMaxBedRevisionInBounds(
                ox, Meter.Create(minX + size), oz, Meter.Create(minZ + size)),
            WaterStageRevision = terrain.Unified2mHydrologyRevision,
            CellStageBReady = !isStageAFallback,
        };

        PrepareTerrainCellArrays(
            terrain,
            minX,
            minZ,
            (int)size,
            lodStepM,
            outerLod2EdgeMask,
            (!isStageAFallback && lodStepM <= 2) ? featuresSnapshot : null!,
            borderTrees,
            borderObstacles,
            prepared,
            isStageAFallback);

        if (lodStepM >= 16 || isStageAFallback)
        {
            if (lodStepM >= 16)
                prepared.FeatureVersion = -1;
            return prepared;
        }

        PrepareCellFeatures(terrain, coord, lodStepM, featuresSnapshot, borderTrees, prepared, minX, minZ);
        return prepared;
    }

    private void PrepareCellFeatures(
        TerrainField terrain, CellCoord coord, int lodStepM,
        WorldFeature[] featuresSnapshot, BorderTreeSample[] borderTrees, PreparedCell prepared, double minX, double minZ)
    {
        var buckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var bucketColors = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Color>>();
        var treeBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var treeColors = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Color>>();
        var largeBoulderBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var smallRockBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var brushBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var nonShadowBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var nonShadowColors = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Color>>();
        var stickBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var stickColors = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Color>>();
        var rootBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var waterBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var monolithFootprints = new List<(float X, float Z, float Radius)>(16);
        var allRockFootprints = new List<(float X, float Z, float Radius)>(64);
        var treeFootprints = new List<(float X, float Z, float Radius)>(
            (featuresSnapshot?.Length ?? 0) + (borderTrees?.Length ?? 0));

        if (featuresSnapshot != null)
        {
            foreach (WorldFeature f in featuresSnapshot)
            {
                if (f.Kind is not (FeatureKind.ConiferTree or FeatureKind.DeciduousTree))
                    continue;
                if (!IsSiteClearForWoodyOrAspen(terrain, f.Kind, f.XMeters, f.ZMeters, f.EcoGuild))
                    continue;
                float tx = (float)(f.XMeters.Meters().ToDisplayDouble() - minX);
                float tz = (float)(f.ZMeters.Meters().ToDisplayDouble() - minZ);
                float ty = SampleCellOrTerrainHeight(prepared.GridHeights, lodStepM, terrain, tx, tz, f.XMeters, f.ZMeters, prepared.Custom1);
                treeFootprints.Add((tx, tz, ComputeExactTreeTrunkOuterRadiusM(terrain, f, ty)));
            }
        }
        if (borderTrees != null)
        {
            for (int i = 0; i < borderTrees.Length; i++)
            {
                BorderTreeSample bt = borderTrees[i];
                treeFootprints.Add((bt.LocalX, bt.LocalZ, EstimateBorderTreeTrunkOuterRadiusM(bt.HeightM, bt.IsConifer)));
            }
        }

        bool splitSubCells = lodStepM == 1;
        bool distantLod = lodStepM >= 6;

        // Populate ground cover & giant rockfall monoliths FIRST so we record all giant boulder
        // footprints and prevent any tree, snag, deadfall log, or brush patch from poking through solid rock!
        WaterSample[] featureWaterSamples = prepared.GridWaterSamples;
        bool featureCellHasWater = prepared.CellHasAnyWater;
        if (lodStepM == 1)
        {
            bool hasStandingWater = prepared.HasStandingWater;
            PopulateHeroGroundCover(
                terrain, coord, prepared.GridHeights, prepared.GridSurfaces, hasStandingWater,
                featuresSnapshot, borderTrees, minX, minZ,
                prepared.FeatureBuckets, out int grassCount, monolithFootprints,
                prepared.DynamicBoulders, treeFootprints, prepared.Custom1,
                featureWaterSamples, featureCellHasWater, allRockFootprints);
            prepared.GrassTuftCount = grassCount;
        }
        else
        {
            prepared.GrassTuftCount = 0;
            if (lodStepM == 2 || lodStepM == 6)
            {
                PopulateNearAlpineOutcrops(
                    terrain, coord, prepared.GridHeights, prepared.GridSurfaces, lodStepM, minX, minZ, prepared.FeatureBuckets,
                    monolithFootprints, treeFootprints, prepared.Custom1);
            }
            if (lodStepM == 2)
            {
                if (featuresSnapshot != null)
                    AppendFeatureRockFootprints(featuresSnapshot, minX, minZ, monolithFootprints);
                PopulateLod2RiparianBoulders(
                    terrain, coord, prepared.GridHeights, prepared.GridSurfaces, lodStepM, minX, minZ,
                    prepared.FeatureBuckets, monolithFootprints, treeFootprints, prepared.Custom1);
            }
        }

        foreach (WorldFeature f in featuresSnapshot)
        {
            if (lodStepM >= 2)
            {
                bool allowLod2Log = lodStepM == 2
                    && f.Kind == FeatureKind.DeadfallLog
                    && (f.LengthMeters.Meters().ToDisplayDouble() >= 4.5 || f.DecayByte < 140);
                bool allowLod2Stump = lodStepM == 2 && f.Kind == FeatureKind.TreeStump;
                if (!allowLod2Log && !allowLod2Stump
                    && f.Kind is not (FeatureKind.ConiferTree or FeatureKind.DeciduousTree
                        or FeatureKind.Boulder or FeatureKind.RockOverhang))
                    continue;
            }

            float h = (float)f.HeightMeters.Meters().ToDisplayDouble();
            // Keep saplings & subalpine krummholz visible at LOD6; only drop tiny < 2.2 m seedlings.
            if (distantLod && f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree && h < 2.2f)
                continue;
            if (distantLod && f.Kind == FeatureKind.Boulder && f.IsExhumedLagBoulder && h < 0.28f)
                continue;

            float lx = (float)(f.XMeters.Meters().ToDisplayDouble() - minX);
            float lz = (float)(f.ZMeters.Meters().ToDisplayDouble() - minZ);
            if (f.Kind is FeatureKind.Boulder or FeatureKind.RockOverhang)
            {
                float featureRockRadius = EstimateFeatureRockRadiusM(f, h);
                if (IsOverlappingTreeFootprint(treeFootprints, lx, lz, featureRockRadius, RockTreeSafetyMarginM))
                    continue;
                if (f.Kind == FeatureKind.Boulder && !f.IsExhumedLagBoulder
                    && !terrain.IsClearOfFluvialChannel(f.XMeters, f.ZMeters, Meter.Create(MathF.Max(0.6f, featureRockRadius))))
                    continue;
            }
            if (!IsSiteClearForWoodyOrAspen(terrain, f.Kind, f.XMeters, f.ZMeters, f.EcoGuild))
                continue;
            if (f.Kind is FeatureKind.TrailCairn or FeatureKind.AnimalSign or FeatureKind.RockOverhang
                or FeatureKind.TreeStump or FeatureKind.FallenStick
                && terrain.WaterAt(f.XMeters, f.ZMeters).IsSubmerged)
                continue;
            if (f.Kind == FeatureKind.Boulder && !f.IsExhumedLagBoulder
                && IsNearSubmergedWater(terrain, f.XMeters.Meters().ToDisplayDouble(), f.ZMeters.Meters().ToDisplayDouble(), 1.5f))
                continue;
            float y = SampleCellOrTerrainHeight(
                prepared.GridHeights, lodStepM, terrain, lx, lz, f.XMeters, f.ZMeters, prepared.Custom1);
            if ((monolithFootprints.Count > 0 || allRockFootprints.Count > 0)
                && f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree or FeatureKind.DeadfallLog
                    or FeatureKind.BrushPatch or FeatureKind.TreeStump or FeatureKind.FallenStick)
            {
                bool isTree = f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree;
                float objR = isTree
                    ? ComputeExactTreeTrunkOuterRadiusM(terrain, f, y)
                    : (f.Kind == FeatureKind.FallenStick ? 0.12f : 0.25f);
                if (IsInsideRockFootprint(monolithFootprints, lx, lz, 1.0f, 0.50f, objR)
                    || (!isTree && IsInsideRockFootprint(allRockFootprints, lx, lz, 1.0f, 0.35f, objR)))
                    continue;
            }

            var rootXform = new Transform3D(
                Basis.FromEuler(new Vector3(
                    (float)f.LeanFrac.ToDisplayDouble() * 0.55f,
                    (float)f.YawRadians.ToDisplayDouble(),
                    0f)),
                new Vector3(lx, y, lz));

            float s = (float)f.ScaleFrac.ToDisplayDouble();
            float dead = (float)f.DeadnessFrac.ToDisplayDouble();
            uint hash = StableHash(f.Id);

            switch (f.Kind)
            {
                case FeatureKind.ConiferTree:
                {
                    (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(f.XMeters, f.ZMeters);
                    float gx = (float)dhdx.ToDisplayDouble();
                    float gz = (float)dhdz.ToDisplayDouble();
                    float slope = MathF.Sqrt(gx * gx + gz * gz);
                    if (lodStepM > 1)
                        slope = MathF.Max(slope, SampleCellGridTriangleSlope(prepared.GridHeights, lodStepM, lx, lz, prepared.Custom1));
                    float radialJitter = 0.85f + (hash & 0xFFu) / 255.0f * 0.30f;
                    // Only a model-dead tree (DeadnessByte = 255) becomes a snag mesh; partial dieback of a living tree keeps its crown.
                    bool isSnag = f.IsSnag;
                    float guildCrownSpread = f.EcoGuild == PlantGuild.MontanePine ? 1.08f : 1.0f;
                    bool isKrummholz = h < KrummholzMaxHeightM && ToEffectiveAslM(terrain, y) >= 3350.0f;
                    float maxLeanRad = isSnag ? 0.16f : (isKrummholz ? KrummholzMaxLeanRad : (ToEffectiveAslM(terrain, y) >= 3350.0f ? 0.09f : 0.05f));
                    float leanRad = Math.Clamp((float)f.LeanFrac.ToDisplayDouble() * maxLeanRad, 0f, maxLeanRad);

                    if (distantLod && !isSnag && WildernessAssets.NearConiferImpostorMesh != null)
                    {
                        float impYaw = (float)f.YawRadians.ToDisplayDouble();
                        float impRadial = (0.94f + ((hash >> 8) & 0xFFu) / 255.0f * 0.12f) * guildCrownSpread;
                        float impSpan = h * impRadial;
                        Basis impBasis = Basis.FromEuler(new Vector3(leanRad, impYaw, 0f))
                            * Basis.Identity.Scaled(new Vector3(impSpan, h, impSpan));
                        var impXform = new Transform3D(impBasis, new Vector3(lx, y - 0.55f - slope * 0.75f, lz));
                        Color impColor = ComputeConiferImpostorTint(hash, cureFrac: 0.25f);
                        AddCellBucket(treeBuckets, lx, lz, WildernessAssets.NearConiferImpostorMesh, null!, impXform, splitSubCells: false,
                            colorBuckets: treeColors, instanceColor: impColor, hasInstanceColor: true);
                        break;
                    }
                    WildernessAssets.MeshAsset treeAsset = PickConiferTreeAsset(ToEffectiveAslM(terrain, y), h, isSnag ? 1.0f : dead, hash, f.EcoGuild, useLod2Foliage: lodStepM == 2);
                    Basis treeBasis = Basis.FromEuler(new Vector3(
                        leanRad,
                        (float)f.YawRadians.ToDisplayDouble(),
                        0f));
                    float aboveGroundH = MathF.Max(0.2f, treeAsset.NativeHeightM - treeAsset.RootPlungeM);
                    float scaleY = h / aboveGroundH;
                    float sinkY = -(treeAsset.RootPlungeM * scaleY) - (distantLod
                        ? (0.55f + slope * 0.75f)
                        : (0.22f + slope * 0.28f));
                    var treeXform = new Transform3D(treeBasis, new Vector3(lx, y + sinkY, lz));
                    float scaleXZ = scaleY * radialJitter * guildCrownSpread;
                    bool hasConiferTint = f.IsLightningScarred;
                    Color coniferTint = hasConiferTint
                        ? new Color(0.56f, 0.52f, 0.49f, 0.20f)
                        : Colors.White;
                    AddCellAssetToBuckets(treeBuckets, lx, lz, treeAsset, treeXform * ScaledLocal(
                        Vector3.Zero, Vector3.Zero, new Vector3(scaleXZ, scaleY, scaleXZ)), splitSubCells,
                        colorBuckets: treeColors, instanceColor: coniferTint, hasInstanceColor: hasConiferTint);
                    // Exposed roots on mature conifers and steep-bank conifers (gnarled downhill root spurs on steep eroded creek banks).
                    if (lodStepM == 1)
                        AddTreeRootsIfMature(rootBuckets, terrain, coord, prepared.GridHeights, f, treeAsset.RootBarkMaterial, lx, y, lz, h, hash, lodStepM, prepared.Custom1, gx, gz, slope, allowNormalRoots: slope > 0.14f || (hash % 10u) < 3u);
                    break;
                }
                case FeatureKind.DeciduousTree:
                {
                    (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(f.XMeters, f.ZMeters);
                    float gx = (float)dhdx.ToDisplayDouble();
                    float gz = (float)dhdz.ToDisplayDouble();
                    float slope = MathF.Sqrt(gx * gx + gz * gz);
                    if (lodStepM > 1)
                        slope = MathF.Max(slope, SampleCellGridTriangleSlope(prepared.GridHeights, lodStepM, lx, lz, prepared.Custom1));
                    float radialJitter = 0.85f + ((hash >> 8) & 0xFFu) / 255.0f * 0.30f;

                    bool isSnag = f.IsSnag;
                    float maxLeanRad = isSnag ? 0.16f : (ToEffectiveAslM(terrain, y) >= 3350.0f ? 0.09f : 0.05f);
                    float leanRad = Math.Clamp((float)f.LeanFrac.ToDisplayDouble() * maxLeanRad, 0f, maxLeanRad);
                    if (distantLod && !isSnag && WildernessAssets.NearDeciduousImpostorMesh != null)
                    {
                        float impYaw = (float)f.YawRadians.ToDisplayDouble();
                        float impRadial = 0.94f + ((hash >> 8) & 0xFFu) / 255.0f * 0.12f;
                        float impSpan = h * impRadial;
                        Basis impBasis = Basis.FromEuler(new Vector3(leanRad, impYaw, 0f))
                            * Basis.Identity.Scaled(new Vector3(impSpan, h, impSpan));
                        var impXform = new Transform3D(impBasis, new Vector3(lx, y - 0.55f - slope * 0.75f, lz));
                        Color impColor = ComputeDeciduousImpostorTint(hash);
                        AddCellBucket(treeBuckets, lx, lz, WildernessAssets.NearDeciduousImpostorMesh, null!, impXform, splitSubCells: false,
                            colorBuckets: treeColors, instanceColor: impColor, hasInstanceColor: true);
                        break;
                    }
                    WildernessAssets.MeshAsset treeAsset = isSnag && _assets.DeadSnag != null
                        ? _assets.DeadSnag
                        : PickDeciduousTreeAsset(hash, useLod2Foliage: lodStepM == 2);
                    Basis treeBasis = Basis.FromEuler(new Vector3(
                        leanRad,
                        (float)f.YawRadians.ToDisplayDouble(),
                        0f));
                    float aboveGroundH = MathF.Max(0.2f, treeAsset.NativeHeightM - treeAsset.RootPlungeM);
                    float scaleY = h / aboveGroundH;
                    float sinkY = -(treeAsset.RootPlungeM * scaleY) - (distantLod
                        ? (0.55f + slope * 0.75f)
                        : (0.22f + slope * 0.28f));
                    var treeXform = new Transform3D(treeBasis, new Vector3(lx, y + sinkY, lz));
                    float scaleXZ = scaleY * radialJitter;
                    bool hasAspenTint = isSnag || f.IsLightningScarred;
                    Color aspenTint = f.IsLightningScarred
                        ? new Color(0.54f, 0.50f, 0.46f, 0.20f)
                        : new Color(0.80f, 0.78f, 0.75f, 1.0f);
                    AddCellAssetToBuckets(treeBuckets, lx, lz, treeAsset, treeXform * ScaledLocal(
                        Vector3.Zero, Vector3.Zero, new Vector3(scaleXZ, scaleY, scaleXZ)), splitSubCells,
                        colorBuckets: treeColors, instanceColor: aspenTint, hasInstanceColor: hasAspenTint);
                    if (lodStepM == 1)
                        AddTreeRootsIfMature(rootBuckets, terrain, coord, prepared.GridHeights, f, treeAsset.RootBarkMaterial, lx, y, lz, h, hash, lodStepM, prepared.Custom1, gx, gz, slope, allowNormalRoots: slope > 0.14f || (hash % 10u) < 3u);
                    break;
                }
                case FeatureKind.DeadfallLog:
                {
                    float yaw = (float)f.YawRadians.ToDisplayDouble();
                    float lenM = f.LengthMeters.Meters().ToDisplayDouble() > 0.5
                        ? Math.Clamp((float)f.LengthMeters.Meters().ToDisplayDouble(), 2.2f, 26.0f)
                        : Math.Clamp(3.6f * s, 3.0f, 10.0f);
                    float radM = f.RadiusMeters.Meters().ToDisplayDouble() > 0.02
                        ? Math.Clamp((float)f.RadiusMeters.Meters().ToDisplayDouble(), 0.07f, 0.58f)
                        : 0.16f;
                    double wx = f.XMeters.Meters().ToDisplayDouble();
                    double wz = f.ZMeters.Meters().ToDisplayDouble();
                    // Matches EcohydrologyField: (XMeters, ZMeters) is the trunk base and trunk extends along (cos(yaw), sin(yaw)).
                    float rx = MathF.Cos(yaw);
                    float rz = MathF.Sin(yaw);

                    // Prevent fallen trunks from rigidly overhanging or bridging across open fluvial creeks / steep snowbanks:
                    // probe along the trunk span and trim length cleanly before any incised channel edge.
                    bool midInChannel = !terrain.IsClearOfFluvialChannel(Meter.Create(wx + rx * (lenM * 0.5f)), Meter.Create(wz + rz * (lenM * 0.5f)), Meter.Create(0.35));
                    bool tipInChannel = !terrain.IsClearOfFluvialChannel(Meter.Create(wx + rx * lenM), Meter.Create(wz + rz * lenM), Meter.Create(0.35));
                    if (midInChannel || tipInChannel)
                    {
                        float clearLenM = 0.0f;
                        const int probeSteps = 8;
                        for (int ps = 1; ps <= probeSteps; ps++)
                        {
                            float probeD = lenM * (ps / (float)probeSteps);
                            if (!terrain.IsClearOfFluvialChannel(Meter.Create(wx + rx * probeD), Meter.Create(wz + rz * probeD), Meter.Create(0.35)))
                                break;
                            clearLenM = probeD;
                        }
                        if (clearLenM < 2.2f)
                            break;
                        lenM = clearLenM;
                    }

                    double tipWx = wx + rx * lenM;
                    double tipWz = wz + rz * lenM;
                    double midWx = wx + rx * (lenM * 0.5f);
                    double midWz = wz + rz * (lenM * 0.5f);

                    SampleLogUpperHull(
                        prepared.GridHeights, lodStepM, terrain, minX, minZ, prepared.Custom1,
                        wx, wz, rx, rz, lenM, maxAbsSlope: 0.45f,
                        out float fittedSlopePerM, out float hullBaseY, out float maxHollowGapM);
                    (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(Meter.Create(midWx), Meter.Create(midWz));
                    Vector3 up = new Vector3(
                        -(float)dhdx.ToDisplayDouble(),
                        1.0f,
                        -(float)dhdz.ToDisplayDouble()).Normalized();

                    Vector3 dir = new Vector3(rx, fittedSlopePerM, rz).Normalized();

                    EcoFallenLogSource cause = f.FallCause ?? EcoFallenLogSource.Windthrow;
                    bool isAspen = f.EcoGuild == PlantGuild.QuakingAspen;
                    bool isCharred = f.IsCharred || cause == EcoFallenLogSource.LightningStrike;
                    byte decay = f.DecayByte;
                    float woodMoist = (float)f.WoodMoistureFrac.ToDisplayDouble();

                    // Drop into slope-hugging segmented logs whenever a single rigid trunk would span too high over a hollow.
                    bool terrainFitsRigidTrunk = maxHollowGapM <= 0.38f;
                    WildernessAssets.MeshAsset fallenAsset = _assets.FallenDeadSnag;
                    bool useFullTreeMesh = fallenAsset != null
                        && terrainFitsRigidTrunk
                        && lenM >= 4.2f
                        && ((cause == EcoFallenLogSource.SnagFall || cause == EcoFallenLogSource.LightningStrike)
                            ? decay < 160
                            : decay < 130);

                    float renderedLogButtY = hullBaseY + radM * 0.90f;
                    if (useFullTreeMesh)
                    {
                        WildernessAssets.MeshAsset snagAsset = fallenAsset;
                        Vector3 rightAxis = dir.Cross(up);
                        if (rightAxis.LengthSquared() < 1e-6f)
                            rightAxis = dir.Cross(Vector3.Right);
                        rightAxis = rightAxis.Normalized();
                        Vector3 orthoUp = rightAxis.Cross(dir).Normalized();

                        // Keep FallenDeadSnag's trimmed (-Z) underside facing DOWN (-orthoUp) with small natural roll jitter
                        // so lateral/upper branches fan outward and upward while zero underside "stilts" prop the trunk up.
                        float rollJitter = ((((hash >> 7) & 0xFFu) / 255.0f) - 0.5f) * 0.46f;
                        Basis tippedBasis = new Basis(rightAxis, dir, orthoUp)
                            * Basis.FromEuler(new Vector3(0f, rollJitter, 0f));

                        float scaleY = lenM / MathF.Max(0.25f, snagAsset.NativeHeightM);
                        float nativeTrunkR = MathF.Max(0.12f, snagAsset.NativeTrunkBaseRadiusM);
                        float scaleXZ = Math.Clamp(radM / nativeTrunkR, scaleY * 0.48f, scaleY * 1.42f);

                        // Seat on the 5-point upper convex hull with subtle ~10% radius soil settle so sloped ridges never bury the trunk.
                        float seatY = hullBaseY + radM * 0.90f;
                        renderedLogButtY = seatY;
                        Vector3 basePos = new Vector3(lx, seatY, lz);

                        Color logTint;
                        if (isCharred)
                        {
                            logTint = new Color(0.46f, 0.42f, 0.39f, 0.20f);
                        }
                        else if (isAspen)
                        {
                            float dryLift = 1.0f - woodMoist * 0.12f;
                            logTint = new Color(1.22f * dryLift, 1.18f * dryLift, 1.12f * dryLift, 1.0f);
                        }
                        else if (cause == EcoFallenLogSource.SnagFall)
                        {
                            logTint = new Color(1.02f, 1.03f, 1.05f, 1.0f);
                        }
                        else
                        {
                            // Fresh windthrow / player-felled conifer: darker greenwood bark lightening as it seasons.
                            float seasonT = Math.Clamp(1.0f - (woodMoist - 0.16f) / 0.45f, 0.0f, 1.0f);
                            logTint = new Color(
                                Mathf.Lerp(0.76f, 0.92f, seasonT),
                                Mathf.Lerp(0.70f, 0.86f, seasonT),
                                Mathf.Lerp(0.62f, 0.78f, seasonT),
                                1.0f);
                        }

                        AddCellAssetToBuckets(
                            buckets, lx, lz, snagAsset,
                            new Transform3D(tippedBasis * Basis.Identity.Scaled(new Vector3(scaleXZ, scaleY, scaleXZ)), basePos),
                            splitSubCells,
                            colorBuckets: bucketColors,
                            instanceColor: logTint,
                            hasInstanceColor: true);
                    }
                    else
                    {
                        // Mid-to-heavy decay nurse logs (or concave-slope windthrow): segment long trunks cleanly along the slope.
                        int segCount = Math.Clamp((int)MathF.Round(lenM / 3.8f), 1, 5);
                        float segLenM = lenM / segCount;
                        float decayT = Math.Clamp((decay - 100.0f) / 155.0f, 0.0f, 1.0f);
                        Color nurseTint;
                        if (isCharred)
                        {
                            nurseTint = new Color(0.42f, 0.39f, 0.36f, 0.20f);
                        }
                        else if (isAspen)
                        {
                            nurseTint = new Color(
                                Mathf.Lerp(1.06f, 0.78f, decayT),
                                Mathf.Lerp(1.04f, 0.79f, decayT),
                                Mathf.Lerp(0.98f, 0.68f, decayT),
                                1.0f);
                        }
                        else
                        {
                            nurseTint = new Color(
                                Mathf.Lerp(0.88f, 0.68f, decayT),
                                Mathf.Lerp(0.84f, 0.70f, decayT),
                                Mathf.Lerp(0.76f, 0.56f, decayT),
                                1.0f);
                        }

                        for (int segIdx = 0; segIdx < segCount; segIdx++)
                        {
                            WildernessAssets.MeshAsset logAsset = ((hash + (uint)segIdx) & 1u) == 0u
                                ? _assets.DeadTreeTrunk
                                : _assets.DeadTreeTrunk02;

                            float t0 = segIdx * segLenM;
                            float t1 = t0 + segLenM * (segCount > 1 ? 0.96f : 1.0f);
                            float segSpan = MathF.Max(0.4f, t1 - t0);
                            float tMid = 0.5f * (t0 + t1);
                            float taper = MathF.Max(0.48f, 1.0f - (tMid / MathF.Max(1.0f, lenM)) * 0.45f);
                            double segAx = wx + rx * t0;
                            double segAz = wz + rz * t0;
                            double segMx = wx + rx * tMid;
                            double segMz = wz + rz * tMid;

                            SampleLogUpperHull(
                                prepared.GridHeights, lodStepM, terrain, minX, minZ, prepared.Custom1,
                                segAx, segAz, rx, rz, segSpan, maxAbsSlope: 0.50f,
                                out float segSlopePerM, out float segHullBaseY, out _);
                            Vector3 segDir = new Vector3(rx, segSlopePerM, rz).Normalized();

                            Basis basis = AlignLongestAxisToSlope(logAsset.NativeSizeM, segDir, up, out float nativeLenM);
                            float scaleL = segSpan / MathF.Max(0.15f, nativeLenM);
                            float nativeCross = MathF.Min(logAsset.NativeSizeM.X, MathF.Min(logAsset.NativeSizeM.Y, logAsset.NativeSizeM.Z));
                            float targetDiam = Math.Clamp(radM * 2.0f * taper, 0.16f, 1.10f);
                            float scaleR = Math.Clamp(targetDiam / MathF.Max(0.10f, nativeCross), scaleL * 0.42f, scaleL * 1.45f);
                            Vector3 segScale = ScaleAlongLongestAxis(logAsset.NativeSizeM, scaleL, scaleR);

                            // DeadTreeTrunk origin rests on minY = 0; settle only ~10% of radius (up to ~20% for soft nurse logs) into soil.
                            float segHullMidY = segHullBaseY + segSlopePerM * (0.5f * segSpan);
                            float sinkFrac = Mathf.Lerp(0.05f, 0.12f, decayT);
                            float logEmbed = sinkFrac * targetDiam;
                            if (segIdx == 0)
                                renderedLogButtY = segHullBaseY + (0.5f * targetDiam) * 0.90f;
                            float segLx = (float)(segMx - minX);
                            float segLz = (float)(segMz - minZ);
                            Vector3 pos = new Vector3(segLx, segHullMidY, segLz) - up * logEmbed;
                            AddCellAssetToBuckets(
                                nonShadowBuckets, segLx, segLz, logAsset,
                                new Transform3D(basis * Basis.Identity.Scaled(segScale), pos),
                                splitSubCells,
                                colorBuckets: nonShadowColors,
                                instanceColor: nurseTint,
                                hasInstanceColor: true);
                        }
                    }

                    // Windthrow pulls a dark earth/root plate flush onto the actual rendered butt-end
                    // (strictly attached to intact/moderate windthrow logs and never overlapping standing trees, rocks, or channels).
                    if (cause == EcoFallenLogSource.Windthrow && decay < 145 && _assets.PineRoots != null)
                    {
                        float plateSpanM = Math.Clamp(radM * 5.8f, 1.25f, 2.35f);
                        float plateRadiusM = plateSpanM * 0.45f;
                        if (terrain.IsClearOfFluvialChannel(f.XMeters, f.ZMeters, Meter.Create(plateRadiusM))
                            && !IsOverlappingTreeFootprint(treeFootprints, lx, lz, plateRadiusM, 0.35f)
                            && !IsInsideRockFootprint(allRockFootprints, lx, lz, 1.0f, 0.25f, plateRadiusM))
                        {
                            float rootScale = plateSpanM / MathF.Max(0.25f, _assets.PineRoots.NativeSpanM);
                            Vector3 rootFace = (-dir + up * 0.22f).Normalized();
                            Vector3 rootRight = up.Cross(rootFace);
                            if (rootRight.LengthSquared() < 1e-6f)
                                rootRight = Vector3.Right;
                            rootRight = rootRight.Normalized();
                            Vector3 rootUp = rootFace.Cross(rootRight).Normalized();
                            float spinA = (((hash >> 15) & 0xFFu) / 255.0f) * MathF.Tau;
                            Basis rootBasisA = new Basis(rootRight, rootFace, rootUp)
                                * Basis.FromEuler(new Vector3(0f, spinA, 0f));

                            Vector3 rootPosA = new Vector3(
                                lx - dir.X * 0.10f,
                                renderedLogButtY + plateSpanM * 0.20f,
                                lz - dir.Z * 0.10f);
                            Color rootPlateTint = isCharred
                                ? new Color(0.32f, 0.29f, 0.27f, 0.20f)
                                : new Color(0.46f, 0.38f, 0.31f, 1.0f);
                            AddCellAssetToBuckets(
                                buckets, lx, lz, _assets.PineRoots,
                                new Transform3D(rootBasisA * Basis.Identity.Scaled(new Vector3(rootScale, rootScale * 1.75f, rootScale * 1.05f)), rootPosA),
                                splitSubCells,
                                colorBuckets: bucketColors,
                                instanceColor: rootPlateTint,
                                hasInstanceColor: true);
                        }
                    }

                    if (lodStepM == 1)
                    {
                        NearestStreamSample nearStream = terrain.Hydrology.FindNearestStream(Meter.Create(midWx), Meter.Create(midWz), Meter.Create(10.0));
                        if (nearStream.Found)
                        {
                            double dynRadius = Math.Clamp(radM, 0.14, 0.42);
                            double dynGap = maxHollowGapM > 0.06f ? Math.Clamp(maxHollowGapM * 0.55f, 0.04f, 0.28f) : 0.02;
                            prepared.DynamicLogs.Add(new DynamicLogSpec(
                                wx, wz,
                                tipWx, tipWz,
                                dynRadius, dynGap));
                        }
                    }
                    break;
                }
                case FeatureKind.TreeStump:
                {
                    WildernessAssets.MeshAsset stumpAsset = _assets.StumpVariants.Length > 0
                        ? _assets.StumpVariants[(int)(hash % (uint)_assets.StumpVariants.Length)]
                        : _assets.TreeStump;
                    if (stumpAsset == null)
                        break;

                    (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(f.XMeters, f.ZMeters);
                    float gx = (float)dhdx.ToDisplayDouble();
                    float gz = (float)dhdz.ToDisplayDouble();
                    float slope = MathF.Sqrt(gx * gx + gz * gz);

                    // tree_stump_01/02 include wide flared buttress roots (~2.6x trunk diameter in NativeSpanM),
                    // so scale XZ to preserve true tree trunk diameter and stand prominently beside snapped/felled logs.
                    float targetH = Math.Clamp(MathF.Max(h, 0.55f), 0.55f, 1.45f);
                    float radM = f.RadiusMeters.Meters().ToDisplayDouble() > 0.02
                        ? Math.Clamp((float)f.RadiusMeters.Meters().ToDisplayDouble(), 0.14f, 0.58f)
                        : 0.26f;
                    float scaleY = targetH / MathF.Max(0.18f, stumpAsset.NativeHeightM);
                    float scaleXZ = Math.Clamp((radM * 4.8f) / MathF.Max(0.25f, stumpAsset.NativeSpanM), 0.55f, 2.20f);
                    float yaw = (float)f.YawRadians.ToDisplayDouble();
                    float splitTilt = f.IsLightningSplit ? (0.10f + ((hash >> 8) & 0x3Fu) / 63.0f * 0.09f) : 0.0f;
                    Basis stumpBasis = Basis.FromEuler(new Vector3(splitTilt, yaw, splitTilt * 0.55f))
                        * Basis.Identity.Scaled(new Vector3(scaleXZ, scaleY, scaleXZ));
                    float stumpEmbed = 0.14f * targetH + slope * radM * 0.45f;

                    float decayT = f.DecayByte / 255.0f;
                    Color stumpTint;
                    if (f.IsLightningSplit || f.IsCharred)
                        stumpTint = new Color(0.45f, 0.41f, 0.38f, 0.20f);
                    else if (f.EcoGuild == PlantGuild.QuakingAspen)
                        stumpTint = new Color(1.16f - decayT * 0.22f, 1.13f - decayT * 0.18f, 1.07f - decayT * 0.24f, 1.0f);
                    else
                        stumpTint = new Color(0.95f - decayT * 0.22f, 0.92f - decayT * 0.16f, 0.85f - decayT * 0.24f, 1.0f);

                    AddCellAssetToBuckets(
                        buckets, lx, lz, stumpAsset,
                        new Transform3D(stumpBasis, new Vector3(lx, y - stumpEmbed, lz)),
                        splitSubCells,
                        colorBuckets: bucketColors,
                        instanceColor: stumpTint,
                        hasInstanceColor: true);
                    break;
                }
                case FeatureKind.FallenStick:
                {
                    if (lodStepM != 1)
                        break;
                    WildernessAssets.MeshAsset stickAsset = _assets.DryBranchVariants.Length > 0
                        ? _assets.DryBranchVariants[(int)(hash % (uint)_assets.DryBranchVariants.Length)]
                        : _assets.DryBranches;
                    if (stickAsset == null)
                        break;

                    float yaw = (float)f.YawRadians.ToDisplayDouble();
                    float lenM = f.LengthMeters.Meters().ToDisplayDouble() > 0.1
                        ? Math.Clamp((float)f.LengthMeters.Meters().ToDisplayDouble(), 0.35f, 2.0f)
                        : Math.Clamp(0.95f * s, 0.40f, 1.80f);
                    float radM = f.RadiusMeters.Meters().ToDisplayDouble() > 0.005
                        ? Math.Clamp((float)f.RadiusMeters.Meters().ToDisplayDouble(), 0.012f, 0.065f)
                        : 0.028f;
                    double wx = f.XMeters.Meters().ToDisplayDouble();
                    double wz = f.ZMeters.Meters().ToDisplayDouble();
                    float rx = MathF.Cos(yaw);
                    float rz = MathF.Sin(yaw);
                    float halfL = lenM * 0.48f;
                    // Gate fallen sticks strictly out of active river/creek water (center + both tips).
                    if (!IsClearForHerbaceousGroundCover(terrain, minX, minZ, lx, lz, 0.45f, prepared.Custom1, featureWaterSamples, featureCellHasWater)
                        || !IsClearForHerbaceousGroundCover(terrain, minX, minZ, lx - rx * halfL, lz - rz * halfL, 0.30f, prepared.Custom1, featureWaterSamples, featureCellHasWater)
                        || !IsClearForHerbaceousGroundCover(terrain, minX, minZ, lx + rx * halfL, lz + rz * halfL, 0.30f, prepared.Custom1, featureWaterSamples, featureCellHasWater))
                        break;

                    float yA = SampleHeroWorldHeight(prepared.GridHeights, lodStepM, terrain, minX, minZ, wx - rx * halfL, wz - rz * halfL, prepared.Custom1);
                    float yB = SampleHeroWorldHeight(prepared.GridHeights, lodStepM, terrain, minX, minZ, wx + rx * halfL, wz + rz * halfL, prepared.Custom1);
                    (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(f.XMeters, f.ZMeters);
                    Vector3 up = new Vector3(-(float)dhdx.ToDisplayDouble(), 1.0f, -(float)dhdz.ToDisplayDouble()).Normalized();
                    Vector3 chord = new Vector3(rx * 2.0f * halfL, yB - yA, rz * 2.0f * halfL);
                    Vector3 dir = chord.LengthSquared() > 1e-6f ? chord.Normalized() : new Vector3(rx, 0f, rz).Normalized();

                    Basis basis = AlignLongestAxisToSlope(stickAsset.NativeSizeM, dir, up, out float nativeLenM);
                    float scaleL = lenM / MathF.Max(0.15f, nativeLenM);
                    float nativeCross = MathF.Min(stickAsset.NativeSizeM.X, MathF.Min(stickAsset.NativeSizeM.Y, stickAsset.NativeSizeM.Z));
                    float scaleR = Math.Clamp((radM * 2.4f) / MathF.Max(0.03f, nativeCross), scaleL * 0.55f, scaleL * 1.55f);
                    Vector3 stickScale = ScaleAlongLongestAxis(stickAsset.NativeSizeM, scaleL, scaleR);

                    // Flush 3-point terrain grounding so curved dry branches settle solidly into grass/duff with zero floating gap.
                    float endAvgY = 0.5f * (yA + yB);
                    float endLowY = MathF.Min(yA, yB);
                    float baseY = MathF.Min(y, endLowY * 0.35f + endAvgY * 0.65f);
                    float sinkY = Math.Clamp(radM * 0.95f + 0.018f, 0.025f, 0.065f);
                    Vector3 stickPos = new Vector3(lx, baseY, lz) - up * sinkY;

                    // Tint by Nelson/Fosberg wood moisture (darker damp vs lighter dry weathered grey-brown) & decay;
                    // alpha 0.60 (or 0.20 if charred) enables > 0.08 m snowpack burial in GroundSeamShader.
                    float moist = Math.Clamp((float)f.WoodMoistureFrac.ToDisplayDouble(), 0.0f, 1.0f);
                    float decayT = f.DecayByte / 255.0f;
                    float wetDark = Mathf.Lerp(1.02f, 0.58f, moist);
                    float r = wetDark * Mathf.Lerp(0.96f, 0.80f, decayT);
                    float g = wetDark * Mathf.Lerp(0.92f, 0.78f, decayT);
                    float b = wetDark * Mathf.Lerp(0.84f, 0.68f, decayT);
                    if (f.EcoGuild == PlantGuild.QuakingAspen)
                    {
                        r *= 1.10f;
                        g *= 1.08f;
                        b *= 1.04f;
                    }
                    Color stickColor = f.IsCharred
                        ? new Color(0.42f, 0.39f, 0.37f, 0.20f)
                        : new Color(r, g, b, 0.60f);

                    AddCellAssetToBuckets(
                        stickBuckets, lx, lz, stickAsset,
                        new Transform3D(basis * Basis.Identity.Scaled(stickScale), stickPos),
                        splitSubCells,
                        colorBuckets: stickColors,
                        instanceColor: stickColor,
                        hasInstanceColor: true);
                    break;
                }
                case FeatureKind.Boulder:
                {
                    WildernessAssets.MeshAsset rockAsset = _assets.BoulderVariants.Length > 0
                        ? _assets.BoulderVariants[(int)(hash % (uint)_assets.BoulderVariants.Length)]
                        : _assets.Boulder01;
                    (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(f.XMeters, f.ZMeters);
                    float gx = (float)dhdx.ToDisplayDouble();
                    float gz = (float)dhdz.ToDisplayDouble();
                    float slope = MathF.Sqrt(gx * gx + gz * gz);
                    if (lodStepM > 1)
                        slope = MathF.Max(slope, SampleCellGridTriangleSlope(prepared.GridHeights, lodStepM, lx, lz, prepared.Custom1));
                    float scale;
                    float xzScale;
                    float embedFrac;
                    if (f.IsExhumedLagBoulder)
                    {
                        // Preserve exact power-law clast size from 5-inch stream cobbles (0.06 m) up to 13-ft erratics (2.05 m).
                        float targetH = MathF.Max(0.05f, h);
                        float targetRadius = (float)f.RadiusMeters.Meters().ToDisplayDouble();
                        scale = targetH / MathF.Max(0.05f, rockAsset.NativeHeightM);
                        xzScale = targetRadius > 0.01f
                            ? (targetRadius * 2.0f) / MathF.Max(0.05f, rockAsset.NativeSpanM)
                            : scale * (0.90f + ((hash >> 4) & 0x1Fu) / 31.0f * 0.25f);
                        float baseEmbed = targetH < 0.35f ? 0.32f : 0.44f;
                        embedFrac = Math.Clamp(baseEmbed + ((hash >> 9) & 0x1Fu) / 31.0f * 0.12f + Tuning.RockSinkFracOffset * 0.5f, 0.24f, 0.62f);
                    }
                    else
                    {
                        float targetH = MathF.Max(0.55f, h);
                        float maxSpanScale = (targetH * 2.4f) / MathF.Max(0.05f, rockAsset.NativeSpanM);
                        scale = MathF.Min(targetH / MathF.Max(0.05f, rockAsset.NativeHeightM), maxSpanScale);
                        xzScale = scale * (0.90f + ((hash >> 4) & 0x1Fu) / 31.0f * 0.25f);
                        embedFrac = Math.Clamp(0.46f + ((hash >> 9) & 0x1Fu) / 31.0f * 0.12f + Tuning.RockSinkFracOffset, 0.30f, 0.72f);
                    }
                    float worldH = scale * rockAsset.NativeHeightM;
                    float worldSpan = xzScale * rockAsset.NativeSpanM;
                    float slopeSink = MathF.Max(
                        slope * 0.48f * MathF.Max(worldH, worldSpan * 0.55f),
                        ComputeMinRockSlopeSinkM(slope, worldSpan, xzScale, rockAsset.NativeMaxHorizRadiusM, upBlend: 0.0f));
                    var rockTargetBuckets = worldH < 1.0f ? smallRockBuckets : largeBoulderBuckets;
                    AddCellAssetToBuckets(rockTargetBuckets, lx, lz, rockAsset, rootXform * ScaledLocal(
                        new Vector3(0f, -embedFrac * worldH - slopeSink, 0f),
                        Vector3.Zero,
                        new Vector3(xzScale, scale, xzScale)), splitSubCells);
                    break;
                }
                case FeatureKind.RockOverhang:
                {
                    // Use solid closed 3D boulders/outcrops instead of open 1-sided RockFace01/02 cliff sheets!
                    WildernessAssets.MeshAsset faceAsset = (_assets.GraniteOutcropVariants != null && _assets.GraniteOutcropVariants.Length > 0 && (hash & 1u) == 0u)
                        ? _assets.GraniteOutcropVariants[0]
                        : _assets.Boulder01;
                    (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(f.XMeters, f.ZMeters);
                    float gx = (float)dhdx.ToDisplayDouble();
                    float gz = (float)dhdz.ToDisplayDouble();
                    float slope = MathF.Sqrt(gx * gx + gz * gz);
                    if (lodStepM > 1)
                        slope = MathF.Max(slope, SampleCellGridTriangleSlope(prepared.GridHeights, lodStepM, lx, lz, prepared.Custom1));
                    float targetH = MathF.Max(2.0f, h);
                    float scale = targetH / faceAsset.NativeHeightM;
                    float scaleXZ = scale * 1.08f;
                    float targetSpan = scaleXZ * faceAsset.NativeSpanM;
                    const float upBlend = 0.35f;
                    float forwardShiftM = -0.35f * s;
                    float slopeSink = MathF.Max(
                        MathF.Max(targetH, targetSpan * 0.55f) * slope * 0.65f,
                        ComputeMinRockSlopeSinkM(slope, targetSpan, scaleXZ, faceAsset.NativeMaxHorizRadiusM, upBlend, MathF.Abs(forwardShiftM)));
                    float embedY = slopeSink + targetH * 0.44f;
                    Vector3 slopeNormal = new Vector3(-gx, 1.0f, -gz).Normalized();
                    Vector3 rockUp = Vector3.Up.Lerp(slopeNormal, upBlend).Normalized();
                    Basis overhangBasis = BasisAlignedToNormal(rockUp, (float)f.YawRadians.ToDisplayDouble(), Vector3.One)
                        * Basis.FromEuler(new Vector3(Mathf.DegToRad(12f), 0f, 0f));
                    var overhangXform = new Transform3D(overhangBasis, new Vector3(lx, y - embedY, lz));
                    AddCellAssetToBuckets(largeBoulderBuckets, lx, lz, faceAsset, overhangXform * ScaledLocal(
                        new Vector3(0f, 0f, forwardShiftM),
                        Vector3.Zero,
                        new Vector3(scaleXZ, scale, scale)), splitSubCells);
                    break;
                }
                case FeatureKind.BrushPatch:
                {
                    bool isRiparian = f.EcoGuild == PlantGuild.RiparianShrub;
                    bool isDryShrub = f.EcoGuild == PlantGuild.DryShrub;
                    int count = (isRiparian ? 3 : 2) + (int)(hash & 1u);
                    int fastLen = _assets.FastShrubVariants.Length;
                    int ripOffset = _assets.ShrubVariants.Length > fastLen ? fastLen : 0;
                    int ripSpan = Math.Max(1, _assets.ShrubVariants.Length - ripOffset);
                    for (int i = 0; i < count; i++)
                    {
                        uint subHash = StableHash($"{f.Id}_{i}");
                        uint pick = (subHash >> 2) % 3u;
                        WildernessAssets.MeshAsset brushAsset;
                        float scaleX;
                        float scaleY;
                        bool isBranch = false;
                        if (isRiparian && _assets.ShrubVariants.Length > 0)
                        {
                            // Emergent willow/alder bank brush: taller leafy clusters with lush understory skirt.
                            if (pick < 2u || _assets.UnderstoryVariants.Length == 0)
                            {
                                int ripIdx = ripOffset + (int)((subHash >> 5) % (uint)ripSpan);
                                brushAsset = _assets.ShrubVariants[ripIdx];
                                float targetH = Math.Clamp(h * (0.72f + (subHash & 0x1Fu) / 31.0f * 0.36f), 0.52f, 1.85f);
                                scaleY = targetH / MathF.Max(0.15f, brushAsset.NativeHeightM);
                                float xzSpread = 1.20f + (((subHash >> 10) & 0x1Fu) / 31.0f) * 0.28f;
                                scaleX = scaleY * xzSpread;
                            }
                            else
                            {
                                brushAsset = _assets.UnderstoryVariants[(int)((subHash >> 5) % (uint)_assets.UnderstoryVariants.Length)];
                                float targetH = Math.Clamp(h * (0.26f + (subHash & 0x1Fu) / 31.0f * 0.16f), 0.18f, 0.42f);
                                float maxSpan = targetH * 1.55f;
                                scaleY = MathF.Min(
                                    targetH / MathF.Max(0.03f, brushAsset.NativeHeightM),
                                    maxSpan / MathF.Max(0.06f, brushAsset.NativeSpanM));
                                scaleX = scaleY;
                            }
                        }
                        else if (isDryShrub)
                        {
                            // Emergent sagebrush/juniper/upland dry brush: compact woody stems and dry twigs.
                            if (pick < 2u && fastLen > 0)
                            {
                                brushAsset = _assets.FastShrubVariants[(int)((subHash >> 5) % (uint)fastLen)];
                                float targetH = Math.Clamp(h * (0.50f + (subHash & 0x1Fu) / 31.0f * 0.26f), 0.32f, 0.85f);
                                scaleY = targetH / MathF.Max(0.15f, brushAsset.NativeHeightM);
                                float xzSpread = 1.05f + (((subHash >> 10) & 0x1Fu) / 31.0f) * 0.22f;
                                scaleX = scaleY * xzSpread;
                            }
                            else
                            {
                                brushAsset = _assets.DryBranches;
                                scaleY = Math.Clamp(0.80f * s, 0.58f, 1.15f) / brushAsset.NativeSpanM;
                                scaleX = scaleY;
                                isBranch = true;
                            }
                        }
                        else if (pick == 0u && _assets.ShrubVariants.Length > 0)
                        {
                            brushAsset = _assets.ShrubVariants[(int)((subHash >> 5) % (uint)_assets.ShrubVariants.Length)];
                            float targetH = Math.Clamp(h * (0.55f + (subHash & 0x1Fu) / 31.0f * 0.25f), 0.38f, 0.92f);
                            scaleY = targetH / MathF.Max(0.15f, brushAsset.NativeHeightM);
                            float xzSpread = 1.15f + (((subHash >> 10) & 0x1Fu) / 31.0f) * 0.20f;
                            scaleX = scaleY * xzSpread;
                        }
                        else if (pick == 1u && _assets.UnderstoryVariants.Length > 0)
                        {
                            brushAsset = _assets.UnderstoryVariants[(int)((subHash >> 5) % (uint)_assets.UnderstoryVariants.Length)];
                            float targetH = Math.Clamp(h * (0.20f + (subHash & 0x1Fu) / 31.0f * 0.15f), 0.14f, 0.32f);
                            float maxSpan = targetH * 1.45f;
                            scaleY = MathF.Min(
                                targetH / MathF.Max(0.03f, brushAsset.NativeHeightM),
                                maxSpan / MathF.Max(0.06f, brushAsset.NativeSpanM));
                            scaleX = scaleY;
                        }
                        else
                        {
                            brushAsset = _assets.DryBranches;
                            scaleY = Math.Clamp(0.85f * s, 0.65f, 1.25f) / brushAsset.NativeSpanM;
                            scaleX = scaleY;
                            isBranch = true;
                        }

                        float ang = i * 2.15f + ((subHash >> 8) & 0xFFu) / 255.0f * 0.9f;
                        float radius = (0.35f + ((subHash >> 16) & 0xFu) / 15.0f * 0.45f) * Math.Clamp(s, 0.7f, 1.3f);
                        float instYaw = ((subHash >> 20) & 0xFFu) / 255.0f * MathF.Tau;
                        float yOff = isBranch ? -0.065f : -0.03f;
                        Transform3D subXform = rootXform * ScaledLocal(
                            new Vector3(MathF.Cos(ang) * radius, yOff, MathF.Sin(ang) * radius),
                            new Vector3(0f, instYaw, 0f),
                            new Vector3(scaleX, scaleY, scaleX));
                        if (!IsClearForHerbaceousGroundCover(
                                terrain, minX, minZ, subXform.Origin.X, subXform.Origin.Z,
                                isBranch ? 0.50f : 0.60f, prepared.Custom1, featureWaterSamples, featureCellHasWater))
                            continue;
                        AddCellAssetToBuckets(brushBuckets, lx, lz, brushAsset, subXform, splitSubCells);
                    }
                    break;
                }
                case FeatureKind.WaterSeep:
                {
                    if (WildernessAssets.WaterSeepMesh == null || WildernessAssets.WaterSeepMaterial == null)
                        break;
                    float rRim = 1.45f * Math.Clamp(s, 0.8f, 1.3f) * Tuning.WaterRimRadiusMult;
                    float minRimY = float.PositiveInfinity;
                    for (int i = 0; i < 8; i++)
                    {
                        float ang = i * (MathF.Tau / 8.0f);
                        float px = lx + MathF.Cos(ang) * rRim;
                        float pz = lz + MathF.Sin(ang) * rRim;
                        float rimY = SampleCellOrTerrainHeight(
                            prepared.GridHeights, lodStepM, terrain, px, pz,
                            Meter.Create(minX + px), Meter.Create(minZ + pz), prepared.Custom1);
                        if (rimY < minRimY)
                            minRimY = rimY;
                    }
                    float waterY = minRimY + Tuning.WaterLevelOffsetM;
                    float waterScale = rRim * Tuning.WaterScaleMult;
                    var waterXform = new Transform3D(
                        Basis.FromEuler(new Vector3(0f, (float)f.YawRadians.ToDisplayDouble(), 0f))
                            * Basis.Identity.Scaled(new Vector3(waterScale, 1.0f, waterScale)),
                        new Vector3(lx, waterY, lz));
                    AddCellBucket(
                        waterBuckets, lx, lz,
                        WildernessAssets.WaterSeepMesh, WildernessAssets.WaterSeepMaterial,
                        waterXform, splitSubCells);
                    break;
                }
                case FeatureKind.TrailCairn:
                {
                    float yCursor = -0.03f * s;
                    for (int i = 0; i < 3; i++)
                    {
                        float stoneH = (0.34f - i * 0.08f) * s;
                        float scale = stoneH / _assets.Boulder01.NativeHeightM;
                        AddCellAssetToBuckets(nonShadowBuckets, lx, lz, _assets.Boulder01, rootXform * ScaledLocal(
                            new Vector3(0f, yCursor, 0f),
                            new Vector3(0f, i * 1.35f, 0f),
                            new Vector3(scale * 1.15f, scale * 0.85f, scale * 1.05f)), splitSubCells);
                        yCursor += stoneH * 0.72f;
                    }
                    break;
                }
                case FeatureKind.AnimalSign:
                {
                    if (lodStepM != 1)
                        break;
                    float trackYaw = (float)f.YawRadians.ToDisplayDouble();
                    float fwdX = MathF.Sin(trackYaw);
                    float fwdZ = MathF.Cos(trackYaw);
                    float sideX = fwdZ;
                    float sideZ = -fwdX;
                    for (int i = 0; i < 4; i++)
                    {
                        float lat = i % 2 == 0 ? -0.14f : 0.14f;
                        float along = i * 0.52f - 0.78f;
                        float tx = Math.Clamp(lx + fwdX * along + sideX * lat, 0.1f, CellSpanF - 0.1f);
                        float tz = Math.Clamp(lz + fwdZ * along + sideZ * lat, 0.1f, CellSpanF - 0.1f);
                        byte ts = SampleCachedSurface(prepared.GridSurfaces, tx, tz);
                        if (ts == SurfRock || ts == SurfSnow || ts == SurfRoad
                            || !terrain.IsClearOfFluvialChannel(Meter.Create(minX + tx), Meter.Create(minZ + tz), Meter.Create(0.35)))
                            continue;
                        float ty = SampleCachedHeight(prepared.GridHeights, tx, tz, custom1: prepared.Custom1);
                        Vector3 tn = SampleCachedNormal(prepared.GridHeights, tx, tz, custom1: prepared.Custom1);
                        Basis tBasis = BasisAlignedToNormal(tn, trackYaw, Vector3.One);
                        AddCellBucket(nonShadowBuckets, tx, tz, _trackMesh, _trackMat,
                            new Transform3D(tBasis, new Vector3(tx, ty + 0.002f, tz)), splitSubCells);
                    }
                    break;
                }
            }
        }
        prepared.GridWaterSamples = null!;

        bool castShadow = lodStepM == 1;
        float visibilityRangeEndM = lodStepM >= 6 ? 340.0f
            : lodStepM == 2 ? 240.0f
            : 0f;
        float visibilityRangeEndMarginM = lodStepM >= 6 ? 25.0f : 0f;
        // Balanced with MeshLodThreshold = 1.0f & 25-deg solid normal-merge angle:
        // ~1.3-1.8 px geometric error in LOD1 (sub-pixel under TAA, zero visible popping) while keeping
        // 53k-101k tri photogrammetry rocks/logs/stumps lean in distant LOD2 (75-240 m) & LOD6 (240-340 m).
        float featureLodBias = lodStepM == 1 ? 1.0f
            : lodStepM == 2 ? 0.65f
            : 0.35f;
        float largeBoulderLodBias = lodStepM == 1 ? 0.80f
            : lodStepM == 2 ? 0.28f
            : 0.12f;
        float smallRockLodBias = lodStepM == 1 ? 0.55f
            : lodStepM == 2 ? 0.18f
            : 0.08f;

        AppendBuckets(
            prepared.FeatureBuckets, treeBuckets,
            castShadow: castShadow,
            visibilityRangeEndM: visibilityRangeEndM,
            visibilityRangeEndMarginM: visibilityRangeEndMarginM,
            lodBias: featureLodBias,
            colorBuckets: treeColors,
            lodCategory: BucketLodCategory.RealTree);

        AppendBuckets(
            prepared.FeatureBuckets, largeBoulderBuckets,
            castShadow: lodStepM <= 2,
            visibilityRangeEndM: visibilityRangeEndM,
            visibilityRangeEndMarginM: visibilityRangeEndMarginM,
            lodBias: largeBoulderLodBias,
            lodCategory: BucketLodCategory.LargeBoulder);

        AppendBuckets(
            prepared.FeatureBuckets, smallRockBuckets,
            castShadow: false,
            visibilityRangeEndM: lodStepM == 1 ? 162.0f : visibilityRangeEndM,
            visibilityRangeEndMarginM: 12.0f,
            lodBias: smallRockLodBias,
            lodCategory: BucketLodCategory.SmallRock);

        AppendBuckets(
            prepared.FeatureBuckets, brushBuckets,
            castShadow: false,
            visibilityRangeEndM: lodStepM == 1 ? 162.0f : visibilityRangeEndM,
            visibilityRangeEndMarginM: 12.0f,
            lodBias: 1.0f,
            lodCategory: BucketLodCategory.PlantAndGrass);

        AppendBuckets(
            prepared.FeatureBuckets, buckets,
            castShadow: castShadow,
            visibilityRangeEndM: visibilityRangeEndM,
            visibilityRangeEndMarginM: visibilityRangeEndMarginM,
            lodBias: featureLodBias,
            colorBuckets: bucketColors);

        AppendBuckets(
            prepared.FeatureBuckets, nonShadowBuckets,
            castShadow: false,
            visibilityRangeEndM: lodStepM == 1 ? 110.0f : visibilityRangeEndM,
            visibilityRangeEndMarginM: lodStepM == 1 ? 12.0f : visibilityRangeEndMarginM,
            lodBias: featureLodBias,
            colorBuckets: nonShadowColors);

        AppendBuckets(
            prepared.FeatureBuckets, stickBuckets,
            castShadow: false,
            visibilityRangeEndM: 42.0f,
            visibilityRangeEndMarginM: 10.0f,
            lodBias: 0.55f,
            colorBuckets: stickColors);

        AppendBuckets(
            prepared.FeatureBuckets, waterBuckets,
            castShadow: false,
            visibilityRangeEndM: visibilityRangeEndM,
            visibilityRangeEndMarginM: visibilityRangeEndMarginM,
            lodBias: featureLodBias,
            lodCategory: BucketLodCategory.WaterFx);

        int cellRootCount = 0;
        foreach (var kv in rootBuckets)
            cellRootCount += kv.Value.Count;
        AppendBuckets(
            prepared.FeatureBuckets, rootBuckets,
            castShadow: false,
            visibilityRangeEndM: 46.0f,
            visibilityRangeEndMarginM: 6.0f,
            lodBias: 0.55f);
        prepared.ExposedRootCount = cellRootCount;
    }

    private static float SampleCellOrTerrainHeight(
        float[] gridHeights, int lodStepM, TerrainField terrain, float lx, float lz, Meter xm, Meter zm, float[] custom1 = null!)
    {
        if (gridHeights != null && lodStepM > 0)
        {
            int cells = Math.Max(1, CellSpanM / lodStepM);
            int vSide = cells + 1;
            if (gridHeights.Length == vSide * vSide && lx >= 0f && lx <= CellSpanF && lz >= 0f && lz <= CellSpanF)
                return SampleCellGridTriangleHeight(gridHeights, lodStepM, lx, lz, custom1);
        }
        return (float)terrain.ElevationAt(xm, zm).Meters().ToDisplayDouble();
    }

    private static void SampleLogUpperHull(
        float[] gridHeights, int lodStepM, TerrainField terrain,
        double minX, double minZ, float[] custom1,
        double ax, double az, float rx, float rz, float lenM, float maxAbsSlope,
        out float slopePerM, out float hullBaseY, out float maxHollowGapM)
    {
        const int n = 5;
        Span<float> ys = stackalloc float[n];
        double sumD = 0.0;
        double sumY = 0.0;
        for (int k = 0; k < n; k++)
        {
            float d = lenM * (k * 0.25f);
            float y = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, ax + rx * d, az + rz * d, custom1);
            ys[k] = y;
            sumD += d;
            sumY += y;
        }
        double meanD = sumD / n;
        double meanY = sumY / n;
        double num = 0.0;
        double den = 0.0;
        for (int k = 0; k < n; k++)
        {
            double dd = lenM * (k * 0.25f) - meanD;
            num += dd * (ys[k] - meanY);
            den += dd * dd;
        }
        double rawSlope = den > 1e-6 ? num / den : 0.0;
        slopePerM = Math.Clamp((float)rawSlope, -maxAbsSlope, maxAbsSlope);

        float maxIntercept = float.NegativeInfinity;
        for (int k = 0; k < n; k++)
        {
            float d = lenM * (k * 0.25f);
            float b = ys[k] - slopePerM * d;
            if (b > maxIntercept)
                maxIntercept = b;
        }
        hullBaseY = maxIntercept;
        float maxGap = 0f;
        for (int k = 0; k < n; k++)
        {
            float d = lenM * (k * 0.25f);
            float gap = (hullBaseY + slopePerM * d) - ys[k];
            if (gap > maxGap)
                maxGap = gap;
        }
        maxHollowGapM = maxGap;
    }

    private void AddTreeRootsIfMature(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        TerrainField terrain, CellCoord coord, float[] gridHeights, WorldFeature tree,
        Material rootBarkMat, float lx, float y, float lz, float h, uint hash, int lodStepM,
        float[] custom1 = null!, float gx = 0f, float gz = 0f, float slope = 0f, bool allowNormalRoots = true)
    {
        if (lodStepM != 1 || h < 3.2f)
            return;

        bool nearChannel = !terrain.IsClearOfFluvialChannel(tree.XMeters, tree.ZMeters, Meter.Create(2.6));
        if (!allowNormalRoots && slope <= 0.16f && !nearChannel)
            return;

        Mesh[] roots = WildernessAssets.ExposedRootVariants;
        if (roots == null || roots.Length == 0)
            return;

        (Meter ox, Meter oz) = coord.OriginMeters();
        double minX = ox.Meters().ToDisplayDouble();
        double minZ = oz.Meters().ToDisplayDouble();
        double tx = tree.XMeters.Meters().ToDisplayDouble();
        double tz = tree.ZMeters.Meters().ToDisplayDouble();

        float downhillDropM = 0f;
        float downDirX = 0f;
        float downDirZ = 1f;
        if (slope > 0.04f)
        {
            float invS = 1.0f / slope;
            downDirX = -gx * invS;
            downDirZ = -gz * invS;
            float hDown = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, tx + downDirX * 1.5, tz + downDirZ * 1.5, custom1);
            downhillDropM = y - hDown;
        }
        if (nearChannel)
        {
            ReadOnlySpan<float> probeDx = stackalloc float[] { 1f, -1f, 0f, 0f };
            ReadOnlySpan<float> probeDz = stackalloc float[] { 0f, 0f, 1f, -1f };
            for (int k = 0; k < 4; k++)
            {
                float hProbe = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, tx + probeDx[k] * 1.8, tz + probeDz[k] * 1.8, custom1);
                float drop = y - hProbe;
                if (drop > downhillDropM)
                {
                    downhillDropM = drop;
                    downDirX = probeDx[k];
                    downDirZ = probeDz[k];
                }
            }
        }
        bool isSteepErodedBank = slope > 0.28f
            || downhillDropM > 0.42f
            || (slope > 0.16f && nearChannel);

        bool allowMatureRoots = allowNormalRoots && h >= Tuning.ConiferRootMinHeightM;
        bool allowBankRoots = isSteepErodedBank && h >= 3.2f;
        if (!allowMatureRoots && !allowBankRoots)
            return;

        bool isMedium = h < 8.5f;
        int rootCount = allowMatureRoots
            ? (isMedium ? 3 + (int)(hash % 2u) : 4 + (int)(hash % 2u))
            : 0;
        int bankSpurCount = allowBankRoots ? 3 + (int)((hash >> 5) % 3u) : 0;
        int totalRoots = rootCount + bankSpurCount;
        int startVariant = (int)((hash >> 3) % (uint)roots.Length);
        float baseYaw = ((hash >> 10) & 0xFFu) / 255.0f * MathF.Tau;
        float downhillYaw = MathF.Atan2(downDirX, downDirZ);
        var rng = new Random((int)StableHash($"eroots_{tree.Id}"));

        for (int i = 0; i < totalRoots; i++)
        {
            bool isBankSpur = i >= rootCount;
            int idx = (startVariant + i) % roots.Length;
            float nativeLen = WildernessAssets.ExposedRootLengthsM[idx];
            float sXZ;
            float sY;
            if (isMedium)
            {
                float tMed = Mathf.Clamp((h - 4.0f) / 4.5f, 0.0f, 1.0f);
                sXZ = Mathf.Clamp(0.46f + 0.16f * tMed + (float)rng.NextDouble() * 0.04f, 0.46f, 0.66f);
                sY = sXZ * 0.82f;
            }
            else
            {
                float tMat = Mathf.Clamp((h - 8.5f) / 10.0f, 0.0f, 1.0f);
                sXZ = Mathf.Clamp(0.68f + 0.16f * tMat + (float)rng.NextDouble() * 0.08f, 0.68f, 0.92f);
                sY = sXZ * 0.86f;
            }
            if (isBankSpur)
            {
                float spurStretch = 1.15f + (float)rng.NextDouble() * 0.40f;
                sXZ *= spurStretch;
                sY *= 0.95f + (float)rng.NextDouble() * 0.20f;
            }
            sXZ *= Tuning.RootScaleMult;
            sY *= Tuning.RootScaleMult;
            float effLen = nativeLen * sXZ;

            float yaw;
            if (isBankSpur)
            {
                float bankFrac = bankSpurCount > 1 ? ((float)(i - rootCount) / (bankSpurCount - 1) - 0.5f) : 0f;
                yaw = downhillYaw + bankFrac * 1.90f + ((float)rng.NextDouble() * 2.0f - 1.0f) * 0.22f;
            }
            else
            {
                yaw = baseYaw + i * (MathF.Tau / Math.Max(1, rootCount)) + ((float)rng.NextDouble() * 2.0f - 1.0f) * 0.45f;
            }
            float dx = MathF.Sin(yaw);
            float dz = MathF.Cos(yaw);

            float rStart = (0.04f + (float)rng.NextDouble() * 0.06f) * sXZ;
            double sx = tx + dx * rStart;
            double sz = tz + dz * rStart;
            double midX = sx + dx * (effLen * 0.45);
            double midZ = sz + dz * (effLen * 0.45);
            double tipX = sx + dx * (effLen * 0.90);
            double tipZ = sz + dz * (effLen * 0.90);

            float hTrunk = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, tx, tz, custom1);
            float hStart = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, sx, sz, custom1);
            float hMid = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, midX, midZ, custom1);
            float hTip = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, tipX, tipZ, custom1);

            float mx0 = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, midX - 0.3, midZ, custom1);
            float mx1 = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, midX + 0.3, midZ, custom1);
            float mz0 = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, midX, midZ - 0.3, custom1);
            float mz1 = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, midX, midZ + 0.3, custom1);
            Vector3 midNormal = new Vector3(-(mx1 - mx0) / 0.6f, 1.0f, -(mz1 - mz0) / 0.6f).Normalized();

            float yStart = Mathf.Max(hTrunk, hStart) + Tuning.RootStartYOffsetM + (isBankSpur ? 0.06f : 0f);
            float yTip = hTip + (isBankSpur ? -0.10f : Tuning.RootTipYOffsetM);
            float chordMid = 0.5f * (yStart + yTip);
            float gapMid = chordMid - hMid;
            if (gapMid > 0.04f)
            {
                float sink = Mathf.Min(gapMid * 0.70f, isBankSpur ? 0.18f : 0.12f);
                yStart -= sink;
                yTip -= sink;
            }

            Vector3 forward = new Vector3(dx * effLen * 0.90f, yTip - yStart, dz * effLen * 0.90f).Normalized();
            Vector3 upHint = (midNormal * 0.65f + Vector3.Up * 0.35f).Normalized();
            Vector3 right = upHint.Cross(forward);
            if (right.LengthSquared() < 1e-6f)
                right = Vector3.Right;
            right = right.Normalized();
            Vector3 up = forward.Cross(right).Normalized();

            var b = new Basis(right * sXZ, up * sY, forward * sXZ);
            var origin = new Vector3((float)(sx - minX), yStart, (float)(sz - minZ));
            AddCellBucket(buckets, lx, lz, roots[idx], rootBarkMat ?? null!, new Transform3D(b, origin));
        }
    }

    private static float SampleHeroWorldHeight(
        float[] gridHeights, int lodStepM, TerrainField terrain, double minX, double minZ, double wx, double wz, float[] custom1 = null!)
    {
        float lx = (float)(wx - minX);
        float lz = (float)(wz - minZ);
        return SampleCellOrTerrainHeight(gridHeights, lodStepM, terrain, lx, lz, Meter.Create(wx), Meter.Create(wz), custom1);
    }

    private const byte SurfGrass = 0;
    private const byte SurfDirt = 1;
    private const byte SurfRock = 2;
    private const byte SurfSnow = 3;
    private const byte SurfGravel = 4;
    private const byte SurfRoad = 5;
    private const byte SurfSand = 6;
    private const byte SurfMud = 7;

    // Understory light response. Forest-floor light is the Beer–Lambert transmitted fraction through the
    // crown-shade mask and the cell canopy. Shade-tolerant understory (grouseberry/whortleberry, sedges, ferns,
    // forbs) persists at a small fraction of full light under spruce–fir, so density is floored, not cut off.
    private const float ShadeTolerantUnderstoryFloor = 0.20f;           // [D] minimum density multiplier in deep shade
    private const float WildflowerLightLowFrac = 0.35f;                 // [D] forbs need more light than sedges
    private const float WildflowerLightHighFrac = 0.80f;                // [D]
    private const float WildflowerShadeFloor = 0.08f;                   // [D]
    private const float RockSoilPocketMaxSlope = 0.55f;                 // rise/run (~29 deg): regolith does not rest on steeper rock
    private const float RockSoilPocketConcavityLowM = 0.02f;            // [D] neighbour-mean minus centre height where soil begins to collect
    private const float RockSoilPocketConcavityHighM = 0.15f;           // [D]
    private const float ConiferLitterRadiusBaseM = 0.8f;                // [D] trunk flare + duff mound
    private const float ConiferLitterRadiusPerHeightM = 0.09f;          // [D] spruce–fir crown radius ~ 0.1 x height (drip zone)
    private const float ConiferLitterRadiusMinM = 1.2f;                 // [D]
    private const float ConiferLitterRadiusMaxM = 3.2f;                 // [D]
    private const float ConiferLitterMaxCover = 0.60f;                  // [D] fraction of ground under the crown that is duff at the trunk
    private const float ConiferLitterPatchCellM = 1.5f;                 // [D] patch scale of duff vs. moss/forb/grass mosaic
    private const float KrummholzMaxHeightM = 4.0f;                     // [D] wind-stunted stems at treeline
    private const float KrummholzMaxLeanRad = 0.20f;                    // [D] wind-flagging lean

    private static float UnderstoryLightFraction(float crownShade, float cellCanopyTransmittance)
        => Math.Clamp((1.0f - crownShade) * (0.5f + 0.5f * cellCanopyTransmittance), 0.0f, 1.0f);

    private static float UnderstoryDensityScale(float crownShade, float cellCanopyTransmittance)
        => ShadeTolerantUnderstoryFloor + (1.0f - ShadeTolerantUnderstoryFloor) * UnderstoryLightFraction(crownShade, cellCanopyTransmittance);

    private static float WildflowerLightResponse(float crownShade, float cellCanopyTransmittance)
        => MathF.Max(WildflowerShadeFloor,
            GodotMath.SmoothStep01(WildflowerLightLowFrac, WildflowerLightHighFrac, UnderstoryLightFraction(crownShade, cellCanopyTransmittance)));

    /// <summary>Expected instance count to integer by the site's own seeded RNG (deterministic, no threshold cutoff).</summary>
    private static int StochasticRound(float expected, Random rng)
        => Math.Max(0, (int)MathF.Floor(expected + (float)rng.NextDouble()));

    /// <summary>Position-keyed bilinear value noise in [0,1] (seam-consistent across cells; no per-object state).</summary>
    private static float WorldValueNoise01(double wx, double wz, float cellM)
    {
        double gx = wx / cellM;
        double gz = wz / cellM;
        int ix = (int)Math.Floor(gx);
        int iz = (int)Math.Floor(gz);
        float fx = (float)(gx - ix);
        float fz = (float)(gz - iz);
        fx = fx * fx * (3.0f - 2.0f * fx);
        fz = fz * fz * (3.0f - 2.0f * fz);
        static float Corner(int cx, int cz)
        {
            uint h = (uint)(cx * 73856093) ^ (uint)(cz * 19349663);
            h ^= h >> 13;
            h *= 0x5bd1e995u;
            h ^= h >> 15;
            return (h & 0xFFFFu) / 65535.0f;
        }
        float a = Corner(ix, iz);
        float b = Corner(ix + 1, iz);
        float c = Corner(ix, iz + 1);
        float d = Corner(ix + 1, iz + 1);
        float top = a + (b - a) * fx;
        float bottom = c + (d - c) * fx;
        return top + (bottom - top) * fz;
    }

    private static byte EncodeSurface(string surf) => surf switch
    {
        "grass" => SurfGrass,
        "dirt" => SurfDirt,
        "rock" => SurfRock,
        "snow" => SurfSnow,
        "gravel" => SurfGravel,
        "road" => SurfRoad,
        "sand" => SurfSand,
        "mud" => SurfMud,
        _ => SurfGrass,
    };

    private void PopulateHeroGroundCover(
        TerrainField terrain, CellCoord coord, float[] gridHeights, byte[] cachedSurfaces, bool hasStandingWater,
        WorldFeature[] featuresSnapshot, BorderTreeSample[] borderTrees, double minX, double minZ,
        List<PreparedBucket> outputBuckets, out int grassCount,
        List<(float X, float Z, float Radius)> monolithFootprints = null!,
        List<DynamicBoulderSpec> dynamicBoulders = null!,
        List<(float X, float Z, float Radius)> treeFootprints = null!, float[] custom1 = null!,
        WaterSample[] waterSamples = null!, bool cellHasAnyWater = false,
        List<(float X, float Z, float Radius)> allRockFootprintsOut = null!)
    {
        var coverBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var coverColorBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Color>>();
        var grassCoverBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var grassColorBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Color>>();
        var wildflowerBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var wildflowerColorBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Color>>();
        var shrubCoverBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var stumpBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var twigBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var screeCoverBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var largeScreeCoverBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var cragCoverBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var monolithBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var rockFootprints = allRockFootprintsOut ?? new List<(float X, float Z, float Radius)>(64);
        EcoCellFeaturesView cellEco = terrain.GetCellFeatures(coord.CellX, coord.CellZ, materializeIfCompacted: false);
        float ecoGrassLai = (float)cellEco.GrassLai.Index().ToDisplayDouble();
        float ecoStandingGrassLai = MathF.Max(
            ecoGrassLai,
            (float)((cellEco.GrassLiveBiomass + cellEco.GrassCuredBiomass).KgPerM2().ToDisplayDouble()) * 14.5f);
        float cellGrassProd = Math.Clamp(ecoStandingGrassLai / 2.0f, 0.38f, 1.28f);
        float ecoCanopyTrans = Math.Clamp((float)cellEco.CanopyTransmittance.ToDisplayDouble(), 0.08f, 1.0f);
        float ecoGrassCuring = Math.Clamp((float)cellEco.GrassCuringFrac.ToDisplayDouble(), 0.05f, 0.95f);
        const int cellSpanM = CellSpanM;
        const int gridSide = cellSpanM + 1;
        bool hasMounded = gridHeights != null && gridHeights.Length == gridSide * gridSide;
        bool hasCachedSurfs = cachedSurfaces != null && cachedSurfaces.Length == gridSide * gridSide;
        float[] heights = hasMounded ? gridHeights! : new float[gridSide * gridSide];
        if (!hasMounded || custom1 == null || custom1.Length < gridSide * gridSide * 4)
            custom1 = null!;
        byte[] surfaces = hasCachedSurfs ? cachedSurfaces! : new byte[gridSide * gridSide];
        var canopyShade = new float[gridSide * gridSide];
        var coniferShade = new float[gridSide * gridSide];
        var aspenShade = new float[gridSide * gridSide];

        float minElev = float.PositiveInfinity;
        float maxElev = float.NegativeInfinity;
        for (int iz = 0; iz < gridSide; iz++)
        {
            Meter zm = Meter.Create(minZ + iz);
            int row = iz * gridSide;
            for (int ix = 0; ix < gridSide; ix++)
            {
                Meter xm = Meter.Create(minX + ix);
                float hVal = hasMounded
                    ? heights[row + ix]
                    : (float)terrain.ElevationAt(xm, zm).Meters().ToDisplayDouble();
                if (!hasMounded)
                    heights[row + ix] = hVal;
                if (hVal < minElev)
                    minElev = hVal;
                if (hVal > maxElev)
                    maxElev = hVal;
                if (!hasCachedSurfs)
                    surfaces[row + ix] = EncodeSurface(terrain.SurfaceAt(xm, zm));
            }
        }

        // Build per-vertex canopy shade masks separately for conifers and aspens (including neighbor border trees)
        // so conifer stands keep dark needle duff while sunlit aspen groves grow lush meadow grass.
        void AccumulateTreeShade(float fx, float fz, float fh, bool isConifer)
        {
            float canopyStrength = Math.Clamp(0.45f + fh * 0.04f, 0.55f, 0.95f);
            int x0 = Math.Max(0, (int)MathF.Floor(fx - 4.6f));
            int x1 = Math.Min(cellSpanM, (int)MathF.Ceiling(fx + 4.6f));
            int z0 = Math.Max(0, (int)MathF.Floor(fz - 4.6f));
            int z1 = Math.Min(cellSpanM, (int)MathF.Ceiling(fz + 4.6f));
            float[] speciesShade = isConifer ? coniferShade : aspenShade;
            for (int iz = z0; iz <= z1; iz++)
            {
                float dz = iz - fz;
                for (int ix = x0; ix <= x1; ix++)
                {
                    float dx = ix - fx;
                    float dist = MathF.Sqrt(dx * dx + dz * dz);
                    if (dist >= 4.6f)
                        continue;
                    int idx = iz * gridSide + ix;
                    float add = GodotMath.SmoothFalloff(dist, 4.6f) * canopyStrength * 0.65f;
                    canopyShade[idx] = MathF.Min(1.0f, canopyShade[idx] + add);
                    speciesShade[idx] = MathF.Min(1.0f, speciesShade[idx] + add);
                }
            }
        }

        if (featuresSnapshot != null)
        {
            foreach (WorldFeature f in featuresSnapshot)
            {
                if (f.Kind is not (FeatureKind.ConiferTree or FeatureKind.DeciduousTree))
                    continue;
                if (!IsSiteClearForWoodyOrAspen(terrain, f.Kind, f.XMeters, f.ZMeters, f.EcoGuild))
                    continue;
                float fh = (float)f.HeightMeters.Meters().ToDisplayDouble();
                if (fh < 4.5f)
                    continue;
                float fx = (float)(f.XMeters.Meters().ToDisplayDouble() - minX);
                float fz = (float)(f.ZMeters.Meters().ToDisplayDouble() - minZ);
                AccumulateTreeShade(fx, fz, fh, f.Kind == FeatureKind.ConiferTree);
            }
        }
        if (borderTrees != null)
        {
            for (int i = 0; i < borderTrees.Length; i++)
            {
                BorderTreeSample bt = borderTrees[i];
                if (bt.HeightM >= 4.5f)
                    AccumulateTreeShade(bt.LocalX, bt.LocalZ, bt.HeightM, bt.IsConifer);
            }
        }

        if (ToEffectiveAslM(terrain, maxElev) > 3120.0f)
        {
            AddAlpineBedrockOutcropRibs(
                cragCoverBuckets, largeScreeCoverBuckets, surfaces, heights,
                coord, minX, minZ, isHero: true, rockFootprints: rockFootprints, treeFootprints: treeFootprints,
                monolithFootprints: monolithFootprints, custom1: custom1, terrain: terrain);
        }

        // Giant glacial erratic boulders & rockfall piles occur from valley floors all the way up mountain slopes.
        AddWoodlandRockfallPiles(
            terrain, monolithBuckets, cragCoverBuckets, largeScreeCoverBuckets, screeCoverBuckets,
            shrubCoverBuckets, coverBuckets, twigBuckets, surfaces, heights,
            coord, minX, minZ, isHero: true, rockFootprints: rockFootprints, monolithFootprints: monolithFootprints,
            grassBuckets: grassCoverBuckets, coniferShade: coniferShade, treeFootprints: treeFootprints, custom1: custom1,
            grassColorBuckets: grassColorBuckets, coverColorBuckets: coverColorBuckets,
            cellGrassProd: cellGrassProd, ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring,
            waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);

        if (featuresSnapshot != null)
            AppendFeatureRockFootprints(featuresSnapshot, minX, minZ, rockFootprints, treeFootprints);

        // Pass 1: Object-anchored collar growth wrapping trees, boulders, overhangs, and deadfall logs.
        if (featuresSnapshot != null)
        {
            foreach (WorldFeature f in featuresSnapshot)
            {
                float fx = (float)(f.XMeters.Meters().ToDisplayDouble() - minX);
                float fz = (float)(f.ZMeters.Meters().ToDisplayDouble() - minZ);
                if (fx < 0.1f || fx > CellSpanF - 0.1f || fz < 0.1f || fz > CellSpanF - 0.1f)
                    continue;
                if (monolithFootprints != null && monolithFootprints.Count > 0
                    && f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree or FeatureKind.DeadfallLog or FeatureKind.BrushPatch)
                {
                    float objR = f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree
                        ? ComputeExactTreeTrunkOuterRadiusM(terrain, f, SampleCachedHeight(heights, fx, fz, custom1: custom1))
                        : 0.25f;
                    if (IsInsideRockFootprint(monolithFootprints, fx, fz, 1.0f, 0.50f, objR))
                        continue;
                }
                float fh = (float)f.HeightMeters.Meters().ToDisplayDouble();
                if (f.Kind is FeatureKind.Boulder or FeatureKind.RockOverhang)
                {
                    float featureRockRadius = EstimateFeatureRockRadiusM(f, fh);
                    if (IsOverlappingTreeFootprint(treeFootprints, fx, fz, featureRockRadius, RockTreeSafetyMarginM))
                        continue;
                    if (f.Kind == FeatureKind.Boulder && !f.IsExhumedLagBoulder
                        && (!terrain.IsClearOfFluvialChannel(f.XMeters, f.ZMeters, Meter.Create(MathF.Max(0.6f, featureRockRadius)))
                            || IsNearSubmergedWater(terrain, f.XMeters.Meters().ToDisplayDouble(), f.ZMeters.Meters().ToDisplayDouble(), 1.5f)))
                        continue;
                }
                if (!IsSiteClearForWoodyOrAspen(terrain, f.Kind, f.XMeters, f.ZMeters, f.EcoGuild))
                    continue;
                byte groundSurf = SampleCachedSurface(surfaces, fx, fz);
                if (groundSurf == SurfSnow || groundSurf == SurfRoad)
                    continue;

                var collarRng = new Random((int)StableHash($"collar_{f.Id}"));

                switch (f.Kind)
                {
                    case FeatureKind.ConiferTree:
                    case FeatureKind.DeciduousTree:
                    {
                        if (groundSurf == SurfRock) break;
                        if (f.Kind == FeatureKind.DeciduousTree)
                        {
                            int baseTufts = 5 + collarRng.Next(4);
                            for (int i = 0; i < baseTufts; i++)
                            {
                                if (!TryPickCollarPoint(surfaces, fx, fz, 0.28f, 1.25f, collarRng, out float gx, out float gz))
                                    continue;
                                float gyaw = (float)(collarRng.NextDouble() * MathF.Tau);
                                float gSpread = 1.75f + (float)collarRng.NextDouble() * 0.50f;
                                AddGrassTuftCover(grassCoverBuckets, heights, gx, gz, gyaw, collarRng,
                                    minHeightM: 0.28f, maxHeightM: 0.62f, xzSpread: gSpread, normalTilt: 0.45f,
                                    rockFootprints: rockFootprints, custom1: custom1,
                                    terrain: terrain, minX: minX, minZ: minZ, colorBuckets: grassColorBuckets,
                                    coniferShade: coniferShade, cellGrassProd: cellGrassProd,
                                    ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring,
                                    waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                            }
                        }
                        if (fh < 4.5f) break;
                        if (f.Kind == FeatureKind.ConiferTree)
                        {
                            // Mature Colorado conifer drip-zone: fallen pine limbs, bark flakes, and small granite pebbles/cobbles
                            // instead of lush meadow grass right around the trunk base.
                            int pinePebbles = 4 + collarRng.Next(4);
                            for (int i = 0; i < pinePebbles; i++)
                            {
                                if (!TryPickCollarPoint(surfaces, fx, fz, 0.45f, 2.55f, collarRng, out float rx, out float rz))
                                    continue;
                                float ryaw = (float)(collarRng.NextDouble() * MathF.Tau);
                                AddScreeRockCover(screeCoverBuckets, heights, rx, rz, ryaw, collarRng, 0.10f, 0.28f, sinkFrac: 0.56f, treeFootprints: treeFootprints, custom1: custom1);
                            }
                            int barkBits = 3 + collarRng.Next(3);
                            for (int i = 0; i < barkBits; i++)
                            {
                                if (!TryPickCollarPoint(surfaces, fx, fz, 0.40f, 2.20f, collarRng, out float bkx, out float bkz))
                                    continue;
                                float bkyaw = (float)(collarRng.NextDouble() * MathF.Tau);
                                AddBarkDebrisCover(coverBuckets, heights, bkx, bkz, bkyaw, collarRng, custom1: custom1);
                            }
                        }
                        else
                        {
                            int count = 6 + collarRng.Next(4);
                            for (int i = 0; i < count; i++)
                            {
                                if (!TryPickCollarPoint(surfaces, fx, fz, 0.35f, 1.70f, collarRng, out float px, out float pz))
                                    continue;
                                AddCollarPlant(coverBuckets, twigBuckets, heights, px, pz, collarRng, includeBark: true, rockFootprints: rockFootprints, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, coverColorBuckets: coverColorBuckets, coniferShade: coniferShade, cellGrassProd: cellGrassProd, ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                            }
                        }
                        // Moss/fern/forb understory around the trunk and grass in the crown-skirt gaps: shaded, moist ground keeps
                        // living cover; counts follow crown shade, water wetness, and the cell's understory light (no threshold).
                        float cfShade = SampleCachedHeight(coniferShade, fx, fz);
                        float cfWet = SampleCachedWaterWetnessFrac(waterSamples, cellHasAnyWater, fx, fz, terrain, minX, minZ);
                        int cfFloorPlants = StochasticRound(4.0f * (0.6f + 0.4f * cfShade) * (1.0f + 2.0f * Math.Clamp(cfWet * 4.0f, 0.0f, 1.0f)), collarRng);
                        for (int i = 0; i < cfFloorPlants; i++)
                        {
                            if (!TryPickCollarPoint(surfaces, fx, fz, 0.35f, 2.60f, collarRng, out float cfx, out float cfz))
                                continue;
                            float cfyaw = (float)(collarRng.NextDouble() * MathF.Tau);
                            AddUndergrowthCover(coverBuckets, heights, cfx, cfz, cfyaw, collarRng, 0.14f, 0.30f,
                                rockFootprints: rockFootprints, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                        int cfSkirtTufts = StochasticRound(3.0f * cellGrassProd * UnderstoryDensityScale(cfShade, ecoCanopyTrans), collarRng);
                        for (int i = 0; i < cfSkirtTufts; i++)
                        {
                            if (!TryPickCollarPoint(surfaces, fx, fz, 1.40f, 3.40f, collarRng, out float cgx, out float cgz))
                                continue;
                            float cgyaw = (float)(collarRng.NextDouble() * MathF.Tau);
                            AddGrassTuftCover(grassCoverBuckets, heights, cgx, cgz, cgyaw, collarRng,
                                minHeightM: 0.18f, maxHeightM: 0.46f, xzSpread: 1.20f, normalTilt: 0.50f,
                                rockFootprints: rockFootprints, custom1: custom1,
                                terrain: terrain, minX: minX, minZ: minZ, colorBuckets: grassColorBuckets,
                                coniferShade: coniferShade, cellGrassProd: cellGrassProd,
                                ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring,
                                waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                        int limbs = (f.Kind == FeatureKind.ConiferTree ? 3 : 2) + collarRng.Next(3);
                        for (int i = 0; i < limbs; i++)
                        {
                            if (!TryPickCollarPoint(surfaces, fx, fz, 0.65f, 2.40f, collarRng, out float lx2, out float lz2))
                                continue;
                            float lyaw = (float)(collarRng.NextDouble() * MathF.Tau);
                            AddDryBranchCover(twigBuckets, heights, lx2, lz2, lyaw, collarRng, 1.40f, 2.40f, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                        if (collarRng.NextDouble() < 0.45
                            && TryPickCollarPoint(surfaces, fx, fz, 0.85f, 1.65f, collarRng, out float bx, out float bz)
                            && !IsInsideRockFootprint(rockFootprints, bx, bz, 0.68f))
                        {
                            float yaw = (float)(collarRng.NextDouble() * MathF.Tau);
                            AddShrubCover(shrubCoverBuckets, heights, bx, bz, yaw, collarRng,
                                minHeightM: 0.42f, maxHeightM: 0.88f, fastOnly: false, xzSpread: 1.20f, custom1: custom1,
                                terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                        if (_assets.ConiferSapling != null
                            && collarRng.NextDouble() < 0.26
                            && TryPickCollarPoint(surfaces, fx, fz, 0.90f, 2.10f, collarRng, out float sx, out float sz))
                        {
                            float syaw = (float)(collarRng.NextDouble() * MathF.Tau);
                            AddSaplingCover(shrubCoverBuckets, heights, sx, sz, syaw, collarRng,
                                minHeightM: 0.75f, maxHeightM: 1.75f, rockFootprints: rockFootprints, treeFootprints: treeFootprints, custom1: custom1,
                                terrain: terrain, minX: minX, minZ: minZ);
                        }
                        break;
                    }
                    case FeatureKind.Boulder:
                    {
                        // Small stream-exhumed cobbles (< 0.35 m) render as crisp individual rocks with zero scree aprons or shrubs.
                        if (f.IsExhumedLagBoulder && fh < 0.35f)
                            break;

                        SampleCachedSlope(heights, fx, fz, out float dhdx, out float dhdz, custom1: custom1);
                        float slope = MathF.Sqrt(dhdx * dhdx + dhdz * dhdz);
                        uint bHash = StableHash(f.Id);
                        WildernessAssets.MeshAsset bAsset = _assets.BoulderVariants.Length > 0
                            ? _assets.BoulderVariants[(int)(bHash % (uint)_assets.BoulderVariants.Length)]
                            : _assets.Boulder01;
                        float boulderRadius;
                        if (f.IsExhumedLagBoulder)
                        {
                            float exRadius = (float)f.RadiusMeters.Meters().ToDisplayDouble();
                            boulderRadius = exRadius > 0.01f ? exRadius : MathF.Max(0.15f, fh * 0.9f);
                        }
                        else
                        {
                            float bTargetH = MathF.Max(0.55f, fh);
                            float bMaxSpanScale = (bTargetH * 2.4f) / MathF.Max(0.05f, bAsset.NativeSpanM);
                            float bScale = MathF.Min(bTargetH / MathF.Max(0.05f, bAsset.NativeHeightM), bMaxSpanScale);
                            float bXzScale = bScale * (0.90f + ((bHash >> 4) & 0x1Fu) / 31.0f * 0.25f);
                            boulderRadius = MathF.Max(0.45f, 0.5f * bXzScale * bAsset.NativeSpanM);
                        }

                        bool exhumedInOrNearWater = f.IsExhumedLagBoulder
                            && (!terrain.IsClearOfFluvialChannel(f.XMeters, f.ZMeters, Meter.Create(MathF.Max(0.5f, boulderRadius)))
                                || IsNearSubmergedWater(terrain, f.XMeters.Meters().ToDisplayDouble(), f.ZMeters.Meters().ToDisplayDouble(), 1.5f));

                        if (!exhumedInOrNearWater)
                        {
                            AddOutcropSpallCluster(
                                screeCoverBuckets, largeScreeCoverBuckets, surfaces, heights,
                                fx, fz, MathF.Max(0.40f, boulderRadius * 0.70f), MathF.Max(1.30f, boulderRadius * 1.40f), collarRng, treeFootprints, custom1: custom1);

                            if (groundSurf == SurfRock || groundSurf == SurfGravel || (groundSurf == SurfDirt && slope > 0.18f))
                                AddDownhillScreeApron(screeCoverBuckets, largeScreeCoverBuckets, surfaces, heights, fx, fz, dhdx, dhdz, collarRng, treeFootprints, custom1: custom1);
                        }

                        if (!exhumedInOrNearWater && (groundSurf == SurfDirt || groundSurf == SurfGrass))
                        {
                            int companions = 2 + collarRng.Next(3);
                            for (int i = 0; i < companions; i++)
                            {
                                if (!TryPickCollarPoint(surfaces, fx, fz, MathF.Max(1.20f, boulderRadius * 1.15f), MathF.Max(3.60f, boulderRadius * 2.40f), collarRng, out float rx, out float rz))
                                    continue;
                                float ryaw = (float)(collarRng.NextDouble() * MathF.Tau);
                                AddRockOutcropCover(cragCoverBuckets, heights, rx, rz, ryaw, collarRng,
                                    minSpanM: 0.45f, maxSpanM: 1.35f, sinkFrac: 0.48f,
                                    screeBuckets: screeCoverBuckets, largeScreeBuckets: largeScreeCoverBuckets, surfaces: surfaces,
                                    rockFootprints: rockFootprints, treeFootprints: treeFootprints, custom1: custom1);
                            }

                            int count = 5 + collarRng.Next(4);
                            float collarMin = MathF.Max(0.55f, boulderRadius * 0.85f);
                            float collarMax = MathF.Max(1.60f, boulderRadius * 1.35f);
                            for (int i = 0; i < count; i++)
                            {
                                if (!TryPickCollarPoint(surfaces, fx, fz, collarMin, collarMax, collarRng, out float px, out float pz))
                                    continue;
                                AddCollarPlant(coverBuckets, twigBuckets, heights, px, pz, collarRng, includeBark: false, rockFootprints: rockFootprints, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, coverColorBuckets: coverColorBuckets, coniferShade: coniferShade, cellGrassProd: cellGrassProd, ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                            }
                            if (collarRng.NextDouble() < 0.55
                                && TryPickCollarPoint(surfaces, fx, fz, MathF.Max(0.75f, boulderRadius * 0.90f), MathF.Max(1.65f, boulderRadius * 1.45f), collarRng, out float bx, out float bz)
                                && !IsInsideRockFootprint(rockFootprints, bx, bz, 0.68f))
                            {
                                float yaw = (float)(collarRng.NextDouble() * MathF.Tau);
                                AddShrubCover(shrubCoverBuckets, heights, bx, bz, yaw, collarRng,
                                    minHeightM: 0.40f, maxHeightM: 0.85f, fastOnly: false, xzSpread: 1.20f, custom1: custom1,
                                    terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                            }
                        }
                        break;
                    }
                    case FeatureKind.WaterSeep:
                    {
                        float seepScale = Math.Clamp((float)f.ScaleFrac.ToDisplayDouble(), 0.7f, 1.5f);
                        uint seepHash = StableHash(f.Id);
                        float seepSeed = (seepHash & 0xFFFFu) / 65535.0f * MathF.Tau;
                        float rBase = 1.6f + 0.5f * seepScale;

                        float SeepRadiusAt(float ang)
                            => rBase * (0.86f + 0.14f * MathF.Sin(3.0f * ang + seepSeed) + 0.08f * MathF.Cos(5.0f * ang));

                        int cobbles = 10 + collarRng.Next(7);
                        for (int i = 0; i < cobbles; i++)
                        {
                            float ang = (float)(collarRng.NextDouble() * MathF.Tau);
                            float r0 = SeepRadiusAt(ang);
                            float r = r0 * (0.55f + (float)collarRng.NextDouble() * 0.60f);
                            float px = Math.Clamp(fx + MathF.Cos(ang) * r, 0.05f, CellSpanF - 0.05f);
                            float pz = Math.Clamp(fz + MathF.Sin(ang) * r, 0.05f, CellSpanF - 0.05f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow)
                                continue;
                            float pyaw = (float)(collarRng.NextDouble() * MathF.Tau);
                            AddScreeRockCover(screeCoverBuckets, heights, px, pz, pyaw, collarRng,
                                0.16f, 0.44f, sinkFrac: 0.52f, treeFootprints: treeFootprints, custom1: custom1);
                        }

                        int sedges = 20 + collarRng.Next(11);
                        for (int i = 0; i < sedges; i++)
                        {
                            float ang = (float)(collarRng.NextDouble() * MathF.Tau);
                            float r0 = SeepRadiusAt(ang);
                            float r = r0 * (0.90f + (float)collarRng.NextDouble() * 0.65f);
                            float px = Math.Clamp(fx + MathF.Cos(ang) * r, 0.05f, CellSpanF - 0.05f);
                            float pz = Math.Clamp(fz + MathF.Sin(ang) * r, 0.05f, CellSpanF - 0.05f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow)
                                continue;
                            float pyaw = (float)(collarRng.NextDouble() * MathF.Tau);
                            float spread = 1.45f + (float)collarRng.NextDouble() * 0.45f;
                            AddGrassTuftCover(grassCoverBuckets, heights, px, pz, pyaw, collarRng,
                                minHeightM: 0.26f, maxHeightM: 0.56f, xzSpread: spread, normalTilt: 0.35f,
                                rockFootprints: rockFootprints, custom1: custom1,
                                terrain: terrain, minX: minX, minZ: minZ, colorBuckets: grassColorBuckets,
                                coniferShade: coniferShade, cellGrassProd: cellGrassProd,
                                ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring,
                                isRiparianBank: true, fluvialClearanceM: 0.25f, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }

                        int rimHerbs = 8 + collarRng.Next(5);
                        for (int i = 0; i < rimHerbs; i++)
                        {
                            float ang = (float)(collarRng.NextDouble() * MathF.Tau);
                            float r0 = SeepRadiusAt(ang);
                            float r = r0 * (1.00f + (float)collarRng.NextDouble() * 0.65f);
                            float px = Math.Clamp(fx + MathF.Cos(ang) * r, 0.05f, CellSpanF - 0.05f);
                            float pz = Math.Clamp(fz + MathF.Sin(ang) * r, 0.05f, CellSpanF - 0.05f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow)
                                continue;
                            float pyaw = (float)(collarRng.NextDouble() * MathF.Tau);
                            AddUndergrowthCover(coverBuckets, heights, px, pz, pyaw, collarRng, 0.14f, 0.32f,
                                rockFootprints: rockFootprints, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }

                        int wetShrubs = 2 + collarRng.Next(3);
                        for (int i = 0; i < wetShrubs; i++)
                        {
                            float ang = (float)(collarRng.NextDouble() * MathF.Tau);
                            float r0 = SeepRadiusAt(ang);
                            float r = r0 * (1.00f + (float)collarRng.NextDouble() * 0.65f);
                            float px = Math.Clamp(fx + MathF.Cos(ang) * r, 0.05f, CellSpanF - 0.05f);
                            float pz = Math.Clamp(fz + MathF.Sin(ang) * r, 0.05f, CellSpanF - 0.05f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow || IsInsideRockFootprint(rockFootprints, px, pz, 0.68f))
                                continue;
                            float pyaw = (float)(collarRng.NextDouble() * MathF.Tau);
                            AddShrubCover(shrubCoverBuckets, heights, px, pz, pyaw, collarRng,
                                minHeightM: 0.32f, maxHeightM: 0.68f, fastOnly: false, xzSpread: 1.25f, custom1: custom1,
                                terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                        break;
                    }
                    case FeatureKind.RockOverhang:
                    {
                        SampleCachedSlope(heights, fx, fz, out float dhdx, out float dhdz, custom1: custom1);
                        float slope = MathF.Sqrt(dhdx * dhdx + dhdz * dhdz);
                        if (groundSurf == SurfRock || groundSurf == SurfGravel || (groundSurf == SurfDirt && slope > 0.18f))
                            AddDownhillScreeApron(screeCoverBuckets, largeScreeCoverBuckets, surfaces, heights, fx, fz, dhdx, dhdz, collarRng, treeFootprints, custom1: custom1);
                        break;
                    }
                    case FeatureKind.DeadfallLog:
                    {
                        if (groundSurf == SurfRock) break;
                        float yaw = (float)f.YawRadians.ToDisplayDouble();
                        float s = (float)f.ScaleFrac.ToDisplayDouble();
                        float logLen = f.LengthMeters.Meters().ToDisplayDouble() > 0.5
                            ? Math.Clamp((float)f.LengthMeters.Meters().ToDisplayDouble(), 2.5f, 18.0f)
                            : Math.Clamp(3.6f * s, 3.0f, 9.0f);
                        float dx = MathF.Cos(yaw);
                        float dz = MathF.Sin(yaw);
                        float nx = -dz;
                        float nz = dx;

                        int count = 8 + collarRng.Next(6);
                        for (int i = 0; i < count; i++)
                        {
                            float along = (float)collarRng.NextDouble() * logLen;
                            float side = (i & 1) == 0 ? 1.0f : -1.0f;
                            float off = side * (0.28f + (float)collarRng.NextDouble() * 0.85f);
                            float px = Math.Clamp(fx + dx * along + nx * off, 0.05f, CellSpanF - 0.05f);
                            float pz = Math.Clamp(fz + dz * along + nz * off, 0.05f, CellSpanF - 0.05f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow || ps == SurfRock)
                                continue;
                            AddCollarPlant(coverBuckets, twigBuckets, heights, px, pz, collarRng, includeBark: true, rockFootprints: rockFootprints, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, coverColorBuckets: coverColorBuckets, coniferShade: coniferShade, cellGrassProd: cellGrassProd, ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                        int logBushes = 1 + collarRng.Next(2);
                        for (int i = 0; i < logBushes; i++)
                        {
                            float along = (float)collarRng.NextDouble() * (logLen * 0.90f);
                            float side = collarRng.NextDouble() < 0.5 ? 1.0f : -1.0f;
                            float off = side * (0.45f + (float)collarRng.NextDouble() * 0.65f);
                            float bx = Math.Clamp(fx + dx * along + nx * off, 0.05f, CellSpanF - 0.05f);
                            float bz = Math.Clamp(fz + dz * along + nz * off, 0.05f, CellSpanF - 0.05f);
                            byte bs = SampleCachedSurface(surfaces, bx, bz);
                            if (bs == SurfRoad || bs == SurfSnow || bs == SurfRock || IsInsideRockFootprint(rockFootprints, bx, bz, 0.68f))
                                continue;
                            float byaw = (float)(collarRng.NextDouble() * MathF.Tau);
                            AddShrubCover(shrubCoverBuckets, heights, bx, bz, byaw, collarRng,
                                minHeightM: 0.42f, maxHeightM: 0.88f, fastOnly: false, xzSpread: 1.20f, custom1: custom1,
                                terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                        int logLimbs = 4 + collarRng.Next(4);
                        for (int i = 0; i < logLimbs; i++)
                        {
                            float along = ((float)collarRng.NextDouble() * 1.12f - 0.06f) * logLen;
                            float side = collarRng.NextDouble() < 0.5 ? 1.0f : -1.0f;
                            float off = side * (0.35f + (float)collarRng.NextDouble() * 1.65f);
                            float lx2 = Math.Clamp(fx + dx * along + nx * off, 0.05f, CellSpanF - 0.05f);
                            float lz2 = Math.Clamp(fz + dz * along + nz * off, 0.05f, CellSpanF - 0.05f);
                            byte ls = SampleCachedSurface(surfaces, lx2, lz2);
                            if (ls == SurfRoad || ls == SurfSnow || ls == SurfRock)
                                continue;
                            float lyaw = (float)(collarRng.NextDouble() * MathF.Tau);
                            AddDryBranchCover(twigBuckets, heights, lx2, lz2, lyaw, collarRng, 0.85f, 1.95f, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                        break;
                    }
                }
            }
        }

        // Pass 1d-a: Rock/Dirt Border Escarpment Ledges (collected before grass passes so grass never clips ledges).
        var placedBorderOutcrops = new List<(float X, float Z)>(32);
        for (int iz = 1; iz < cellSpanM; iz += 2)
        {
            for (int ix = 1; ix < cellSpanM; ix += 2)
            {
                byte cellSurf = surfaces[iz * gridSide + ix];
                if (cellSurf != SurfRock)
                    continue;

                float sumX = 0f;
                float sumZ = 0f;
                bool hasOrganicNeighbor = false;
                for (int oz = -2; oz <= 2; oz++)
                {
                    int nz = Math.Clamp(iz + oz, 0, cellSpanM);
                    for (int ox = -2; ox <= 2; ox++)
                    {
                        int dSq = ox * ox + oz * oz;
                        if (dSq == 0 || dSq > 4)
                            continue;
                        int nx = Math.Clamp(ix + ox, 0, cellSpanM);
                        byte nSurf = surfaces[nz * gridSide + nx];
                        if (nSurf == SurfDirt || nSurf == SurfGrass)
                        {
                            float invD = 1.0f / MathF.Sqrt(dSq);
                            sumX += ox * invD;
                            sumZ += oz * invD;
                            hasOrganicNeighbor = true;
                        }
                    }
                }

                if (!hasOrganicNeighbor)
                    continue;

                var rockBorderRng = new Random((int)StableHash($"rock_border_a_{coord.CellX}_{coord.CellZ}_{ix}_{iz}"));

                float normLen = MathF.Sqrt(sumX * sumX + sumZ * sumZ);
                float ex = normLen > 1e-4f ? sumX / normLen : 1f;
                float ez = normLen > 1e-4f ? sumZ / normLen : 0f;

                float wx = (float)minX + ix;
                float wz = (float)minZ + iz;
                float organicProb = Math.Clamp(
                    0.43f + 0.14f * MathF.Sin(wx * 0.41f - wz * 0.37f) * MathF.Cos(wx * 0.19f + wz * 0.29f),
                    0.28f, 0.56f);
                if (rockBorderRng.NextDouble() >= organicProb)
                    continue;

                float lx = Math.Clamp(ix + ex * 0.45f + ((float)rockBorderRng.NextDouble() - 0.5f) * 0.75f, 0.15f, CellSpanF - 0.15f);
                float lz = Math.Clamp(iz + ez * 0.45f + ((float)rockBorderRng.NextDouble() - 0.5f) * 0.75f, 0.15f, CellSpanF - 0.15f);
                byte ledgeSurf = SampleCachedSurface(surfaces, lx, lz);
                if (ledgeSurf == SurfRoad || ledgeSurf == SurfSnow)
                    continue;

                bool tooClose = false;
                for (int p = 0; p < placedBorderOutcrops.Count; p++)
                {
                    float dx = lx - placedBorderOutcrops[p].X;
                    float dz = lz - placedBorderOutcrops[p].Z;
                    if (dx * dx + dz * dz < 1.35f * 1.35f)
                    {
                        tooClose = true;
                        break;
                    }
                }
                if (tooClose)
                    continue;

                WildernessAssets.MeshAsset ledge = PickFracturedGraniteAsset(rockBorderRng);
                if (ledge == null)
                    continue;

                float tx = -ez;
                float tz = ex;
                float baseYaw = ledge.NativeSizeM.X >= ledge.NativeSizeM.Z
                    ? MathF.Atan2(-tz, tx)
                    : MathF.Atan2(tx, tz);
                float flip = rockBorderRng.NextDouble() < 0.5 ? MathF.PI : 0f;
                float yaw = baseYaw + flip + ((float)rockBorderRng.NextDouble() * 2.0f - 1.0f) * 0.28f;

                float targetSpan = 1.4f + (float)rockBorderRng.NextDouble() * 1.8f;
                float targetHeight = 0.60f + (float)rockBorderRng.NextDouble() * 0.72f;
                float scaleXZ = targetSpan / MathF.Max(0.05f, ledge.NativeSpanM);
                float scaleY = MathF.Min(targetHeight / MathF.Max(0.05f, ledge.NativeHeightM), scaleXZ * 0.82f);
                float worldH = scaleY * ledge.NativeHeightM;
                float embedFrac = Math.Clamp(0.50f + (float)rockBorderRng.NextDouble() * 0.08f + Tuning.RockSinkFracOffset * 0.5f, 0.42f, 0.72f);

                float y = SampleCachedHeight(heights, lx, lz, custom1: custom1);
                SampleCachedSlope(heights, lx, lz, out float ldx, out float ldz, custom1: custom1);
                float lSlope = MathF.Sqrt(ldx * ldx + ldz * ldz);
                Vector3 normal = new Vector3(-ldx, 1.0f, -ldz).Normalized();
                Vector3 up = Vector3.Up.Lerp(normal, 0.50f).Normalized();
                float slopeSink = lSlope * 0.46f * MathF.Max(worldH, targetSpan * 0.55f);
                float exactLedgeOuterR = scaleXZ * ledge.NativeMaxHorizRadiusM;
                if (!IsOverlappingTreeFootprint(treeFootprints, lx, lz, exactLedgeOuterR, RockTreeSafetyMarginM))
                {
                    Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scaleXZ, scaleY, scaleXZ));
                    AddCellAssetToBuckets(
                        cragCoverBuckets, lx, lz, ledge,
                        new Transform3D(basis, new Vector3(lx, y - embedFrac * worldH - slopeSink, lz)),
                        splitSubCells: true);
                    placedBorderOutcrops.Add((lx, lz));
                    rockFootprints.Add((lx, lz, exactLedgeOuterR));
                    AddOutcropSpallCluster(
                        screeCoverBuckets, largeScreeCoverBuckets, surfaces, heights,
                        lx, lz, 0.45f, MathF.Max(1.10f, targetSpan * 0.72f), rockBorderRng, treeFootprints, custom1: custom1);
                }
            }
        }

        // Pass 1d-b: Spilled Talus/Scree Apron & border vegetation outside rock/gravel margins.
        for (int iz = 1; iz < cellSpanM; iz += 2)
        {
            for (int ix = 1; ix < cellSpanM; ix += 2)
            {
                byte cellSurf = surfaces[iz * gridSide + ix];
                if (cellSurf != SurfDirt && cellSurf != SurfGrass)
                    continue;

                int minRockDistSq = int.MaxValue;
                int minGravelDistSq = int.MaxValue;
                for (int oz = -5; oz <= 5; oz++)
                {
                    int nz = Math.Clamp(iz + oz, 0, cellSpanM);
                    for (int ox = -5; ox <= 5; ox++)
                    {
                        int dSq = ox * ox + oz * oz;
                        if (dSq == 0 || dSq > 25)
                            continue;
                        int nx = Math.Clamp(ix + ox, 0, cellSpanM);
                        byte nSurf = surfaces[nz * gridSide + nx];
                        if (nSurf == SurfRock && dSq < minRockDistSq)
                            minRockDistSq = dSq;
                        else if (nSurf == SurfGravel && dSq <= 9 && dSq < minGravelDistSq)
                            minGravelDistSq = dSq;
                    }
                }

                if (minRockDistSq == int.MaxValue && minGravelDistSq == int.MaxValue)
                    continue;

                var rockBorderRng = new Random((int)StableHash($"rock_border_b_{coord.CellX}_{coord.CellZ}_{ix}_{iz}"));

                float distToRockM = minRockDistSq != int.MaxValue
                    ? Math.Clamp(MathF.Sqrt(minRockDistSq), 1.0f, 5.0f)
                    : Math.Clamp(MathF.Sqrt(minGravelDistSq), 1.0f, 3.0f);
                float taper = Math.Clamp(1.0f - (distToRockM - 1.0f) / 4.5f, 0.05f, 1.0f);

                if (distToRockM <= 2.5f)
                {
                    int blockCount = 1 + rockBorderRng.Next(3);
                    for (int b = 0; b < blockCount; b++)
                    {
                        if (b > 0 && rockBorderRng.NextDouble() > 0.55 + 0.45 * taper)
                            continue;
                        float px = Math.Clamp(ix + ((float)rockBorderRng.NextDouble() - 0.5f) * 1.75f, 0.05f, CellSpanF - 0.05f);
                        float pz = Math.Clamp(iz + ((float)rockBorderRng.NextDouble() - 0.5f) * 1.75f, 0.05f, CellSpanF - 0.05f);
                        byte ps = SampleCachedSurface(surfaces, px, pz);
                        if (ps == SurfRoad || ps == SurfSnow)
                            continue;
                        float yaw = (float)(rockBorderRng.NextDouble() * MathF.Tau);
                            AddScreeRockCover(largeScreeCoverBuckets, heights, px, pz, yaw, rockBorderRng,
                                0.35f, 1.05f, sinkFrac: 0.49f, treeFootprints: treeFootprints, custom1: custom1);
                    }

                    int cobbleCount = 3 + rockBorderRng.Next(4);
                    for (int k = 0; k < cobbleCount; k++)
                    {
                        if (k >= 2 && rockBorderRng.NextDouble() > 0.45 + 0.55 * taper)
                            continue;
                        float px = Math.Clamp(ix + ((float)rockBorderRng.NextDouble() - 0.5f) * 1.85f, 0.05f, CellSpanF - 0.05f);
                        float pz = Math.Clamp(iz + ((float)rockBorderRng.NextDouble() - 0.5f) * 1.85f, 0.05f, CellSpanF - 0.05f);
                        byte ps = SampleCachedSurface(surfaces, px, pz);
                        if (ps == SurfRoad || ps == SurfSnow)
                            continue;
                        float yaw = (float)(rockBorderRng.NextDouble() * MathF.Tau);
                        AddScreeRockCover(screeCoverBuckets, heights, px, pz, yaw, rockBorderRng,
                            0.15f, 0.44f, sinkFrac: 0.50f, treeFootprints: treeFootprints, custom1: custom1);
                    }
                }
                else
                {
                    if (rockBorderRng.NextDouble() < 0.25 + 0.80 * taper)
                    {
                        int screeCount = Math.Max(1, (int)MathF.Round((2 + rockBorderRng.Next(3)) * (0.45f + 0.65f * taper)));
                        for (int k = 0; k < screeCount; k++)
                        {
                            float px = Math.Clamp(ix + ((float)rockBorderRng.NextDouble() - 0.5f) * 1.85f, 0.05f, CellSpanF - 0.05f);
                            float pz = Math.Clamp(iz + ((float)rockBorderRng.NextDouble() - 0.5f) * 1.85f, 0.05f, CellSpanF - 0.05f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow)
                                continue;
                            float yaw = (float)(rockBorderRng.NextDouble() * MathF.Tau);
                            AddScreeRockCover(screeCoverBuckets, heights, px, pz, yaw, rockBorderRng,
                                0.12f, 0.36f, sinkFrac: 0.52f, treeFootprints: treeFootprints, custom1: custom1);
                        }
                    }

                    if (rockBorderRng.NextDouble() < 0.52)
                    {
                        int tufts = 1 + (rockBorderRng.NextDouble() < 0.45 ? 1 : 0);
                        for (int t = 0; t < tufts; t++)
                        {
                            float px = Math.Clamp(ix + ((float)rockBorderRng.NextDouble() - 0.5f) * 1.65f, 0.05f, CellSpanF - 0.05f);
                            float pz = Math.Clamp(iz + ((float)rockBorderRng.NextDouble() - 0.5f) * 1.65f, 0.05f, CellSpanF - 0.05f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow || ps == SurfRock)
                                continue;
                            float yaw = (float)(rockBorderRng.NextDouble() * MathF.Tau);
                            AddGrassTuftCover(grassCoverBuckets, heights, px, pz, yaw, rockBorderRng,
                                minHeightM: 0.20f, maxHeightM: 0.46f, xzSpread: 1.15f, normalTilt: 0.48f,
                                rockFootprints: rockFootprints, custom1: custom1,
                                terrain: terrain, minX: minX, minZ: minZ, colorBuckets: grassColorBuckets,
                                coniferShade: coniferShade, cellGrassProd: cellGrassProd,
                                ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring,
                                waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                    }

                    if (rockBorderRng.NextDouble() < 0.11)
                    {
                        float px = Math.Clamp(ix + ((float)rockBorderRng.NextDouble() - 0.5f) * 1.50f, 0.05f, CellSpanF - 0.05f);
                        float pz = Math.Clamp(iz + ((float)rockBorderRng.NextDouble() - 0.5f) * 1.50f, 0.05f, CellSpanF - 0.05f);
                        byte ps = SampleCachedSurface(surfaces, px, pz);
                        if (ps != SurfRoad && ps != SurfSnow && ps != SurfRock && !IsInsideRockFootprint(rockFootprints, px, pz, 0.68f))
                        {
                            float yaw = (float)(rockBorderRng.NextDouble() * MathF.Tau);
                            AddShrubCover(shrubCoverBuckets, heights, px, pz, yaw, rockBorderRng,
                                minHeightM: 0.38f, maxHeightM: 0.78f, fastOnly: false, xzSpread: 1.18f, custom1: custom1,
                                terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                    }
                }
            }
        }

        // Pass 1b: Lush overhanging forest growth bordering worn trail (SurfRoad) edges.
        for (int iz = 1; iz < cellSpanM; iz += 2)
        {
            for (int ix = 1; ix < cellSpanM; ix += 2)
            {
                byte cellSurf = surfaces[iz * gridSide + ix];
                if (cellSurf != SurfDirt && cellSurf != SurfGrass)
                    continue;

                bool nearRoad = false;
                for (int oz = -2; oz <= 2 && !nearRoad; oz++)
                {
                    int nz = Math.Clamp(iz + oz, 0, cellSpanM);
                    for (int ox = -2; ox <= 2; ox++)
                    {
                        int nx = Math.Clamp(ix + ox, 0, cellSpanM);
                        if (surfaces[nz * gridSide + nx] == SurfRoad)
                        {
                            nearRoad = true;
                            break;
                        }
                    }
                }
                if (!nearRoad)
                    continue;

                var trailRng = new Random((int)StableHash($"trail_border_{coord.CellX}_{coord.CellZ}_{ix}_{iz}"));

                float bx = ix + (float)(trailRng.NextDouble() - 0.5) * 1.4f;
                float bz = iz + (float)(trailRng.NextDouble() - 0.5) * 1.4f;
                bx = Math.Clamp(bx, 0.1f, CellSpanF - 0.1f);
                bz = Math.Clamp(bz, 0.1f, CellSpanF - 0.1f);
                byte bSurf = SampleCachedSurface(surfaces, bx, bz);
                if (bSurf == SurfRoad || bSurf == SurfSnow)
                    continue;

                int borderTufts = 3 + trailRng.Next(3);
                for (int t = 0; t < borderTufts; t++)
                {
                    if (!TryPickClusterPoint(surfaces, bx, bz, 0.05f, 0.75f, trailRng, out float px, out float pz))
                        continue;
                    float yaw = (float)(trailRng.NextDouble() * MathF.Tau);
                    float spread = 1.35f + 0.35f * (float)trailRng.NextDouble();
                    AddGrassTuftCover(grassCoverBuckets, heights, px, pz, yaw, trailRng,
                        minHeightM: 0.34f, maxHeightM: 0.78f, xzSpread: spread, normalTilt: 0.48f,
                        rockFootprints: rockFootprints, custom1: custom1,
                        terrain: terrain, minX: minX, minZ: minZ, colorBuckets: grassColorBuckets,
                        coniferShade: coniferShade, cellGrassProd: cellGrassProd,
                        ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring,
                        waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                }

                int borderFerns = 1 + trailRng.Next(3);
                for (int u = 0; u < borderFerns; u++)
                {
                    if (!TryPickClusterPoint(surfaces, bx, bz, 0.08f, 0.75f, trailRng, out float px, out float pz))
                        continue;
                    float yaw = (float)(trailRng.NextDouble() * MathF.Tau);
                    AddUndergrowthCover(coverBuckets, heights, px, pz, yaw, trailRng, 0.14f, 0.32f,
                        rockFootprints: rockFootprints, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                }

                if (trailRng.NextDouble() < 0.38 && !IsInsideRockFootprint(rockFootprints, bx, bz, 0.68f))
                {
                    float syaw = (float)(trailRng.NextDouble() * MathF.Tau);
                    AddShrubCover(shrubCoverBuckets, heights, bx, bz, syaw, trailRng,
                        minHeightM: 0.40f, maxHeightM: 0.90f, fastOnly: false, xzSpread: 1.24f, custom1: custom1,
                        terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                }
            }
        }

        // Pass 1c: Continuous layered Colorado woodland & meadow understory carpet.
        const float cellStepM = 1.45f;
        int cellCount = (int)MathF.Floor(cellSpanM / cellStepM);
        for (int czIdx = 0; czIdx < cellCount; czIdx++)
        {
            for (int cxIdx = 0; cxIdx < cellCount; cxIdx++)
            {
                var meadowRng = new Random((int)StableHash($"meadow_carpet_{coord.CellX}_{coord.CellZ}_{cxIdx}_{czIdx}"));
                float cx = Math.Clamp((cxIdx + 0.15f + (float)meadowRng.NextDouble() * 0.70f) * cellStepM, 0.1f, CellSpanF - 0.1f);
                float cz = Math.Clamp((czIdx + 0.15f + (float)meadowRng.NextDouble() * 0.70f) * cellStepM, 0.1f, CellSpanF - 0.1f);
                byte surf = SampleCachedSurface(surfaces, cx, cz);
                if (surf != SurfGrass && surf != SurfDirt)
                    continue;

                float shade = SampleCachedHeight(canopyShade, cx, cz);
                float cShade = SampleCachedHeight(coniferShade, cx, cz);
                float aShade = SampleCachedHeight(aspenShade, cx, cz);

                int tufts;
                float minH;
                float maxH;
                float spreadMin;
                float spreadMax;

                // Under conifer crowns density falls smoothly with understory light (see UnderstoryDensityScale);
                // shade-tolerant sedges, forbs, and ferns persist in spruce-fir instead of being cut off.
                bool inAspenGrove = aShade > 0.08f && cShade < 0.26f;
                if (inAspenGrove || (surf == SurfGrass && shade <= 0.30f))
                {
                    tufts = 6 + meadowRng.Next(4);
                    minH = 0.28f;
                    maxH = 0.64f;
                    spreadMin = 1.85f;
                    spreadMax = 2.55f;
                }
                else if (surf == SurfGrass)
                {
                    tufts = 4 + meadowRng.Next(3);
                    minH = 0.24f;
                    maxH = 0.54f;
                    spreadMin = 1.65f;
                    spreadMax = 2.15f;
                }
                else if (surf == SurfDirt)
                {
                    tufts = 2 + meadowRng.Next(3);
                    minH = 0.20f;
                    maxH = 0.46f;
                    spreadMin = 1.45f;
                    spreadMax = 1.95f;
                }
                else
                {
                    continue;
                }

                float siteDensityScale = Math.Clamp(cellGrassProd * UnderstoryDensityScale(cShade, ecoCanopyTrans), 0.0f, 1.35f);
                tufts = StochasticRound(tufts * siteDensityScale, meadowRng);

                int spawnedTufts = 0;
                for (int t = 0; t < tufts; t++)
                {
                    if (!TryPickClusterPoint(surfaces, cx, cz, 0.05f, 0.95f, meadowRng, out float px, out float pz))
                        continue;
                    byte ps = SampleCachedSurface(surfaces, px, pz);
                    if (ps != SurfGrass && ps != SurfDirt)
                        continue;
                    float yaw = (float)(meadowRng.NextDouble() * MathF.Tau);
                    float spread = spreadMin + (float)meadowRng.NextDouble() * (spreadMax - spreadMin);
                    AddGrassTuftCover(grassCoverBuckets, heights, px, pz, yaw, meadowRng,
                        minHeightM: minH, maxHeightM: maxH, xzSpread: spread, normalTilt: 0.48f,
                        rockFootprints: rockFootprints, custom1: custom1,
                        terrain: terrain, minX: minX, minZ: minZ, colorBuckets: grassColorBuckets,
                        coniferShade: coniferShade, cellGrassProd: cellGrassProd,
                        ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring,
                        waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                    spawnedTufts++;
                }

                // Forest-floor mosaic: ferns, forbs, and moss-type cushions favour shade and moisture, so they fill
                // the gaps between tufts beneath crowns and on wet ground (wetness from the water sample).
                float crownCover = MathF.Max(cShade, aShade);
                if (crownCover > 0.08f)
                {
                    float floorWet = SampleCachedWaterWetnessFrac(waterSamples, cellHasAnyWater, cx, cz, terrain, minX, minZ);
                    float pFloorPlants = Math.Clamp(0.30f * crownCover * (1.0f + 2.0f * floorWet), 0.0f, 0.75f);
                    if (meadowRng.NextDouble() < pFloorPlants)
                    {
                        int floorPlants = 2 + meadowRng.Next(3);
                        for (int fp = 0; fp < floorPlants; fp++)
                        {
                            if (!TryPickClusterPoint(surfaces, cx, cz, 0.10f, 0.90f, meadowRng, out float fpx, out float fpz))
                                continue;
                            byte fps = SampleCachedSurface(surfaces, fpx, fpz);
                            if (fps != SurfGrass && fps != SurfDirt)
                                continue;
                            float fyaw = (float)(meadowRng.NextDouble() * MathF.Tau);
                            AddUndergrowthCover(coverBuckets, heights, fpx, fpz, fyaw, meadowRng, 0.14f, 0.30f,
                                rockFootprints: rockFootprints, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                    }
                }

                if (spawnedTufts >= 3 && meadowRng.NextDouble() < 0.14
                    && TryPickClusterPoint(surfaces, cx, cz, 0.08f, 0.38f, meadowRng, out float hx, out float hz))
                {
                    byte hs = SampleCachedSurface(surfaces, hx, hz);
                    if (hs == SurfGrass || hs == SurfDirt)
                    {
                        float hyaw = (float)(meadowRng.NextDouble() * MathF.Tau);
                        AddUndergrowthCover(coverBuckets, heights, hx, hz, hyaw, meadowRng, 0.14f, 0.28f,
                            rockFootprints: rockFootprints, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                    }
                }

                if ((inAspenGrove || surf == SurfGrass)
                    && meadowRng.NextDouble() < (inAspenGrove ? 0.09 : 0.05)
                    && TryPickClusterPoint(surfaces, cx, cz, 0.05f, 0.70f, meadowRng, out float sbx, out float sbz))
                {
                    byte sbs = SampleCachedSurface(surfaces, sbx, sbz);
                    if ((sbs == SurfGrass || sbs == SurfDirt) && !IsInsideRockFootprint(rockFootprints, sbx, sbz, 0.68f))
                    {
                        float syaw = (float)(meadowRng.NextDouble() * MathF.Tau);
                        AddShrubCover(shrubCoverBuckets, heights, sbx, sbz, syaw, meadowRng,
                            minHeightM: 0.35f, maxHeightM: 0.75f, fastOnly: false, xzSpread: 1.22f, custom1: custom1,
                            terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                    }
                }
                else if (surf == SurfDirt && cShade < 0.65f && meadowRng.NextDouble() < 0.22)
                {
                    int wShrubs = 1 + (meadowRng.NextDouble() < 0.45 ? 1 : 0);
                    for (int sIdx = 0; sIdx < wShrubs; sIdx++)
                    {
                        if (!TryPickClusterPoint(surfaces, cx, cz, 0.05f, 0.80f, meadowRng, out float wsbx, out float wsbz))
                            continue;
                        byte sbs = SampleCachedSurface(surfaces, wsbx, wsbz);
                        if ((sbs == SurfDirt || sbs == SurfGrass) && !IsInsideRockFootprint(rockFootprints, wsbx, wsbz, 0.68f))
                        {
                            float syaw = (float)(meadowRng.NextDouble() * MathF.Tau);
                            float sSpread = 1.25f + (float)meadowRng.NextDouble() * 0.30f;
                            AddShrubCover(shrubCoverBuckets, heights, wsbx, wsbz, syaw, meadowRng,
                                minHeightM: 0.34f, maxHeightM: 0.78f, fastOnly: false, xzSpread: sSpread, custom1: custom1,
                                terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                    }
                }
            }
        }

        // Pass 2: Continuous undergrowth, developed bush thickets, alpine boulders & talus.
        uint coverSeed = StableHash($"groundcover_{coord.CellX}_{coord.CellZ}");
        var posRng = new Random((int)coverSeed);
        const int clusterCount = 2800;

        for (int c = 0; c < clusterCount; c++)
        {
            float cx = (float)(posRng.NextDouble() * cellSpanM);
            float cz = (float)(posRng.NextDouble() * cellSpanM);
            int siteSeed = posRng.Next();
            byte centerSurf = SampleCachedSurface(surfaces, cx, cz);
            if (centerSurf == SurfRoad || centerSurf == SurfSnow)
                continue;

            var rng = new Random(siteSeed);

            float wx = (float)minX + cx;
            float wz = (float)minZ + cz;
            float clump = Math.Clamp(
                0.50f
                + 0.30f * MathF.Sin(wx * 0.21f + wz * 0.15f)
                + 0.20f * MathF.Cos(wx * 0.49f - wz * 0.43f),
                0.10f, 1.0f);
            float thicketField = Math.Clamp(
                0.48f
                + 0.34f * MathF.Sin(wx * 0.095f + wz * 0.065f)
                + 0.22f * MathF.Cos(wx * 0.21f - wz * 0.17f),
                0.0f, 1.0f);
            float talusField = Math.Clamp(
                0.48f
                + 0.32f * MathF.Sin(wx * 0.075f + wz * 0.055f)
                + 0.22f * MathF.Cos(wx * 0.19f - wz * 0.16f),
                0.0f, 1.0f);
            bool inThicket = thicketField > 0.50f;

            double roll = rng.NextDouble();
            const double pRockyPocket = 0.026;

            switch (centerSurf)
            {
                case SurfGrass:
                {
                    double pShrub = inThicket ? 0.16 : 0.08;
                    bool shadedGrass = inThicket
                        || SampleCachedSurface(surfaces, Math.Clamp(cx - 3f, 0f, CellSpanF), cz) == SurfDirt
                        || SampleCachedSurface(surfaces, Math.Clamp(cx + 3f, 0f, CellSpanF), cz) == SurfDirt
                        || SampleCachedSurface(surfaces, cx, Math.Clamp(cz - 3f, 0f, CellSpanF)) == SurfDirt
                        || SampleCachedSurface(surfaces, cx, Math.Clamp(cz + 3f, 0f, CellSpanF)) == SurfDirt;
                    double pBranches = shadedGrass ? 0.15 : 0.022;
                    if (roll < pShrub)
                    {
                        if (inThicket)
                        {
                            AddThicketCluster(shrubCoverBuckets, coverBuckets, twigBuckets, surfaces, heights, cx, cz, rng, rockFootprints, treeFootprints, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                        else
                        {
                            int bushes = 1 + (rng.NextDouble() < 0.35 ? 1 : 0);
                            for (int i = 0; i < bushes; i++)
                            {
                                if (!TryPickClusterPoint(surfaces, cx, cz, 0.0f, 0.85f, rng, out float px, out float pz))
                                    continue;
                                if (IsInsideRockFootprint(rockFootprints, px, pz, 0.68f))
                                    continue;
                                float yaw = (float)(rng.NextDouble() * MathF.Tau);
                                AddShrubCover(shrubCoverBuckets, heights, px, pz, yaw, rng,
                                    minHeightM: 0.35f, maxHeightM: 0.75f, fastOnly: false, xzSpread: 1.20f, custom1: custom1,
                                    terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                            }
                        }
                    }
                    else if (roll < pShrub + pRockyPocket)
                    {
                        AddWoodlandRockyPocket(cragCoverBuckets, screeCoverBuckets, largeScreeCoverBuckets, coverBuckets,
                            surfaces, heights, cx, cz, rng, rockFootprints, treeFootprints, custom1: custom1,
                            terrain: terrain, minX: minX, minZ: minZ, coverColorBuckets: coverColorBuckets,
                            coniferShade: coniferShade, cellGrassProd: cellGrassProd, ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring,
                            waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                    }
                    else if (roll < pShrub + pRockyPocket + pBranches)
                    {
                        int sticks = 1 + rng.Next(3);
                        for (int i = 0; i < sticks; i++)
                        {
                            if (!TryPickClusterPoint(surfaces, cx, cz, 0.10f, 1.10f, rng, out float px, out float pz))
                                continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddDryBranchCover(twigBuckets, heights, px, pz, yaw, rng, 0.60f, 1.60f, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                    }
                    else if (roll < pShrub + pRockyPocket + pBranches + 0.16)
                    {
                        int plants = 3 + rng.Next(3);
                        for (int i = 0; i < plants; i++)
                        {
                            if (!TryPickClusterPoint(surfaces, cx, cz, 0.12f, 0.90f, rng, out float px, out float pz))
                                continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddUndergrowthCover(coverBuckets, heights, px, pz, yaw, rng, 0.14f, 0.32f,
                                rockFootprints: rockFootprints, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                    }
                    break;
                }
                case SurfDirt:
                {
                    float clumpMod = Math.Clamp(0.65f + 0.45f * clump, 0.50f, 1.05f);
                    float cShade = SampleCachedHeight(coniferShade, cx, cz);
                    double pShrub = inThicket ? 0.26 : 0.16;
                    const double pTwigs = 0.16;
                    double pGrass = 0.22 * clumpMod * UnderstoryDensityScale(cShade, ecoCanopyTrans);
                    const double pBark = 0.022;
                    const double pRoot = 0.020;
                    const double pStump = 0.008;
                    const double pPebble = 0.055;

                    if (roll < pShrub)
                    {
                        if (inThicket && rng.NextDouble() < 0.72)
                        {
                            AddThicketCluster(shrubCoverBuckets, coverBuckets, twigBuckets, surfaces, heights, cx, cz, rng, rockFootprints, treeFootprints, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                        else
                        {
                            int bushes = 1 + rng.Next(3);
                            for (int i = 0; i < bushes; i++)
                            {
                                if (!TryPickClusterPoint(surfaces, cx, cz, 0.0f, 0.95f, rng, out float px, out float pz))
                                    continue;
                                if (IsInsideRockFootprint(rockFootprints, px, pz, 0.68f))
                                    continue;
                                float yaw = (float)(rng.NextDouble() * MathF.Tau);
                                AddShrubCover(shrubCoverBuckets, heights, px, pz, yaw, rng,
                                    minHeightM: 0.32f, maxHeightM: 0.85f, fastOnly: false, xzSpread: 1.20f, custom1: custom1,
                                    terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                            }
                            int anchoredHerbs = 1 + rng.Next(2);
                            for (int i = 0; i < anchoredHerbs; i++)
                            {
                                if (!TryPickCollarPoint(surfaces, cx, cz, 0.10f, 0.55f, rng, out float px, out float pz))
                                    continue;
                                float yaw = (float)(rng.NextDouble() * MathF.Tau);
                                AddUndergrowthCover(coverBuckets, heights, px, pz, yaw, rng, 0.14f, 0.30f,
                                    rockFootprints: rockFootprints, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                            }
                        }
                    }
                    else if (roll < pShrub + pRockyPocket)
                    {
                        AddWoodlandRockyPocket(cragCoverBuckets, screeCoverBuckets, largeScreeCoverBuckets, coverBuckets,
                            surfaces, heights, cx, cz, rng, rockFootprints, treeFootprints, custom1: custom1,
                            terrain: terrain, minX: minX, minZ: minZ, coverColorBuckets: coverColorBuckets,
                            coniferShade: coniferShade, cellGrassProd: cellGrassProd, ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring,
                            waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                    }
                    else if (roll < pShrub + pRockyPocket + pTwigs)
                    {
                        int sticks = 1 + rng.Next(3);
                        for (int i = 0; i < sticks; i++)
                        {
                            if (!TryPickClusterPoint(surfaces, cx, cz, 0.10f, 1.15f, rng, out float px, out float pz))
                                continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddDryBranchCover(twigBuckets, heights, px, pz, yaw, rng, 0.60f, 1.60f, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                    }
                    else if (roll < pShrub + pRockyPocket + pTwigs + pGrass)
                    {
                        int tufts = 3 + rng.Next(3);
                        int spawned = 0;
                        for (int i = 0; i < tufts; i++)
                        {
                            if (!TryPickClusterPoint(surfaces, cx, cz, 0.15f, 0.95f, rng, out float px, out float pz))
                                continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            float spread = 1.15f + 0.35f * (float)rng.NextDouble();
                            AddGrassTuftCover(grassCoverBuckets, heights, px, pz, yaw, rng,
                                minHeightM: 0.18f, maxHeightM: 0.46f, xzSpread: spread, normalTilt: 0.55f,
                                rockFootprints: rockFootprints, custom1: custom1,
                                terrain: terrain, minX: minX, minZ: minZ, colorBuckets: grassColorBuckets,
                                coniferShade: coniferShade, cellGrassProd: cellGrassProd,
                                ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring,
                                waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                            spawned++;
                        }
                        if (spawned >= 2 && rng.NextDouble() < 0.45)
                        {
                            int tucked = 1 + rng.Next(2);
                            for (int i = 0; i < tucked; i++)
                            {
                                if (!TryPickClusterPoint(surfaces, cx, cz, 0.08f, 0.42f, rng, out float hx, out float hz))
                                    continue;
                                float hyaw = (float)(rng.NextDouble() * MathF.Tau);
                                AddUndergrowthCover(coverBuckets, heights, hx, hz, hyaw, rng, 0.14f, 0.30f,
                                    rockFootprints: rockFootprints, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                            }
                        }
                    }
                    else if (roll < pShrub + pRockyPocket + pTwigs + pGrass + pBark)
                    {
                        int pieces = 1 + rng.Next(2);
                        for (int i = 0; i < pieces; i++)
                        {
                            if (!TryPickClusterPoint(surfaces, cx, cz, 0.10f, 0.65f, rng, out float px, out float pz))
                                continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddBarkDebrisCover(coverBuckets, heights, px, pz, yaw, rng, custom1: custom1);
                        }
                    }
                    else if (roll < pShrub + pRockyPocket + pTwigs + pGrass + pBark + pRoot)
                    {
                        float yaw = (float)(rng.NextDouble() * MathF.Tau);
                        AddSingleRootCover(coverBuckets, heights, cx, cz, yaw, rng, 1.20f, 2.05f, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ,
                            rockFootprints: rockFootprints, treeFootprints: treeFootprints, checkTrees: true, colorBuckets: coverColorBuckets);
                        if (rng.NextDouble() < 0.50 && TryPickClusterPoint(surfaces, cx, cz, 0.25f, 0.90f, rng, out float sx, out float sz))
                        {
                            float syaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddMossyForestStoneCover(screeCoverBuckets, heights, sx, sz, syaw, rng, treeFootprints, custom1: custom1);
                        }
                    }
                    else if (roll < pShrub + pRockyPocket + pTwigs + pGrass + pBark + pRoot + pStump)
                    {
                        float yaw = (float)(rng.NextDouble() * MathF.Tau);
                        AddStumpCover(stumpBuckets, heights, cx, cz, yaw, rng, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ);
                        if (_assets.SingleRoot != null && TryPickCollarPoint(surfaces, cx, cz, 0.45f, 0.95f, rng, out float rx, out float rz))
                            AddSingleRootCover(coverBuckets, heights, rx, rz, yaw + 0.8f, rng, 1.20f, 1.85f, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ,
                                rockFootprints: rockFootprints, treeFootprints: treeFootprints, checkTrees: true, colorBuckets: coverColorBuckets);
                        int collarCount = 3 + rng.Next(3);
                        for (int i = 0; i < collarCount; i++)
                        {
                            if (!TryPickCollarPoint(surfaces, cx, cz, 0.25f, 0.85f, rng, out float px, out float pz))
                                continue;
                            AddCollarPlant(coverBuckets, twigBuckets, heights, px, pz, rng, includeBark: false, rockFootprints: rockFootprints, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, coverColorBuckets: coverColorBuckets, coniferShade: coniferShade, cellGrassProd: cellGrassProd, ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                    }
                    else if (roll < pShrub + pRockyPocket + pTwigs + pGrass + pBark + pRoot + pStump + pPebble)
                    {
                        int stones = 1 + rng.Next(2);
                        for (int i = 0; i < stones; i++)
                        {
                            float px = cx;
                            float pz = cz;
                            if (i > 0 && !TryPickClusterPoint(surfaces, cx, cz, 0.20f, 0.80f, rng, out px, out pz))
                                continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddMossyForestStoneCover(screeCoverBuckets, heights, px, pz, yaw, rng, treeFootprints, custom1: custom1);
                        }
                    }
                    else if (_assets.ConiferSapling != null && roll < pShrub + pRockyPocket + pTwigs + pGrass + pBark + pRoot + pStump + pPebble + 0.032)
                    {
                        float yaw = (float)(rng.NextDouble() * MathF.Tau);
                        AddSaplingCover(shrubCoverBuckets, heights, cx, cz, yaw, rng,
                            minHeightM: 0.65f, maxHeightM: 1.85f, rockFootprints: rockFootprints, treeFootprints: treeFootprints, custom1: custom1,
                            terrain: terrain, minX: minX, minZ: minZ);
                    }
                    break;
                }
                case SurfGravel:
                {
                    SampleCachedSlope(heights, cx, cz, out float dhdx, out float dhdz, custom1: custom1);
                    float downYaw = (dhdx * dhdx + dhdz * dhdz) > 1e-5f
                        ? MathF.Atan2(-dhdz, -dhdx)
                        : (float)(rng.NextDouble() * MathF.Tau);
                    if (roll < 0.022)
                    {
                        float yaw = (float)(rng.NextDouble() * MathF.Tau);
                        AddRockOutcropCover(cragCoverBuckets, heights, cx, cz, yaw, rng,
                            minSpanM: 0.70f, maxSpanM: 1.65f, sinkFrac: 0.48f,
                            screeBuckets: screeCoverBuckets, largeScreeBuckets: largeScreeCoverBuckets, surfaces: surfaces,
                            rockFootprints: rockFootprints, treeFootprints: treeFootprints, custom1: custom1);
                        int largeHugging = 2 + rng.Next(3);
                        for (int i = 0; i < largeHugging; i++)
                        {
                            if (!TryPickClusterPoint(surfaces, cx, cz, 0.55f, 1.55f, rng, out float px, out float pz))
                                continue;
                            float syaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddScreeRockCover(largeScreeCoverBuckets, heights, px, pz, syaw, rng, 0.35f, 1.15f, sinkFrac: 0.50f, treeFootprints: treeFootprints, custom1: custom1);
                        }
                    }
                    else if (talusField > 0.36f && roll < 0.022 + 0.19)
                    {
                        int blocks = 2 + rng.Next(3);
                        for (int i = 0; i < blocks; i++)
                        {
                            float ang = downYaw + ((float)rng.NextDouble() * 2.0f - 1.0f) * 0.70f;
                            float r = 0.25f + (float)rng.NextDouble() * 1.85f;
                            float px = Math.Clamp(cx + MathF.Cos(ang) * r, 0.05f, CellSpanF - 0.05f);
                            float pz = Math.Clamp(cz + MathF.Sin(ang) * r, 0.05f, CellSpanF - 0.05f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow) continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddScreeRockCover(largeScreeCoverBuckets, heights, px, pz, yaw, rng, 0.35f, 1.35f, sinkFrac: 0.50f, treeFootprints: treeFootprints, custom1: custom1);
                        }
                    }
                    else if (talusField > 0.34f && roll < 0.022 + 0.19 + 0.44)
                    {
                        int cobbles = 4 + rng.Next(6);
                        for (int i = 0; i < cobbles; i++)
                        {
                            float ang = downYaw + ((float)rng.NextDouble() * 2.0f - 1.0f) * 0.75f;
                            float r = 0.15f + (float)rng.NextDouble() * 1.95f;
                            float px = Math.Clamp(cx + MathF.Cos(ang) * r, 0.05f, CellSpanF - 0.05f);
                            float pz = Math.Clamp(cz + MathF.Sin(ang) * r, 0.05f, CellSpanF - 0.05f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow) continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddScreeRockCover(screeCoverBuckets, heights, px, pz, yaw, rng, 0.14f, 0.50f, sinkFrac: 0.48f, treeFootprints: treeFootprints, custom1: custom1);
                        }
                    }
                    else if (roll < 0.022 + 0.19 + 0.44 + 0.16)
                    {
                        int tufts = 1 + rng.Next(2);
                        for (int i = 0; i < tufts; i++)
                        {
                            if (!TryPickClusterPoint(surfaces, cx, cz, 0.10f, 0.65f, rng, out float px, out float pz))
                                continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddGrassTuftCover(grassCoverBuckets, heights, px, pz, yaw, rng,
                                minHeightM: 0.22f, maxHeightM: 0.50f, xzSpread: 1.15f, normalTilt: 0.50f,
                                rockFootprints: rockFootprints, custom1: custom1,
                                terrain: terrain, minX: minX, minZ: minZ, colorBuckets: grassColorBuckets,
                                coniferShade: coniferShade, cellGrassProd: cellGrassProd,
                                ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring,
                                waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                    }
                    else if (roll < 0.022 + 0.19 + 0.44 + 0.16 + 0.07)
                    {
                        if (!IsInsideRockFootprint(rockFootprints, cx, cz, 0.68f))
                        {
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddShrubCover(shrubCoverBuckets, heights, cx, cz, yaw, rng,
                                minHeightM: 0.38f, maxHeightM: 0.74f, fastOnly: false, xzSpread: 1.18f, custom1: custom1,
                                terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                    }
                    break;
                }
                case SurfRock:
                {
                    SampleCachedSlope(heights, cx, cz, out float dhdx, out float dhdz, custom1: custom1);
                    float downYaw = (dhdx * dhdx + dhdz * dhdz) > 1e-5f
                        ? MathF.Atan2(-dhdz, -dhdx)
                        : (float)(rng.NextDouble() * MathF.Tau);
                    if (roll < 0.026)
                    {
                        float yaw = (float)(rng.NextDouble() * MathF.Tau);
                        AddRockOutcropCover(cragCoverBuckets, heights, cx, cz, yaw, rng,
                            minSpanM: 0.80f, maxSpanM: 2.30f, sinkFrac: 0.48f,
                            screeBuckets: screeCoverBuckets, largeScreeBuckets: largeScreeCoverBuckets, surfaces: surfaces,
                            rockFootprints: rockFootprints, treeFootprints: treeFootprints, custom1: custom1);
                        int largeHugging = 2 + rng.Next(3);
                        for (int i = 0; i < largeHugging; i++)
                        {
                            if (!TryPickClusterPoint(surfaces, cx, cz, 0.60f, 1.65f, rng, out float px, out float pz))
                                continue;
                            float syaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddScreeRockCover(largeScreeCoverBuckets, heights, px, pz, syaw, rng, 0.35f, 1.30f, sinkFrac: 0.50f, treeFootprints: treeFootprints, custom1: custom1);
                        }
                    }
                    else if (talusField > 0.38f && roll < 0.026 + 0.18)
                    {
                        int blocks = 2 + rng.Next(3);
                        for (int i = 0; i < blocks; i++)
                        {
                            float ang = downYaw + ((float)rng.NextDouble() * 2.0f - 1.0f) * 0.65f;
                            float r = 0.30f + (float)rng.NextDouble() * 2.10f;
                            float px = Math.Clamp(cx + MathF.Cos(ang) * r, 0.05f, CellSpanF - 0.05f);
                            float pz = Math.Clamp(cz + MathF.Sin(ang) * r, 0.05f, CellSpanF - 0.05f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow) continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddScreeRockCover(largeScreeCoverBuckets, heights, px, pz, yaw, rng, 0.35f, 1.35f, sinkFrac: 0.50f, treeFootprints: treeFootprints, custom1: custom1);
                        }
                    }
                    else if (talusField > 0.36f && roll < 0.026 + 0.18 + 0.40)
                    {
                        int cobbles = 5 + rng.Next(5);
                        for (int i = 0; i < cobbles; i++)
                        {
                            float ang = downYaw + ((float)rng.NextDouble() * 2.0f - 1.0f) * 0.70f;
                            float r = 0.25f + (float)rng.NextDouble() * 2.20f;
                            float px = Math.Clamp(cx + MathF.Cos(ang) * r, 0.05f, CellSpanF - 0.05f);
                            float pz = Math.Clamp(cz + MathF.Sin(ang) * r, 0.05f, CellSpanF - 0.05f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow) continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddScreeRockCover(screeCoverBuckets, heights, px, pz, yaw, rng, 0.14f, 0.50f, sinkFrac: 0.48f, treeFootprints: treeFootprints, custom1: custom1);
                        }
                    }
                    else if (roll < 0.08)
                    {
                        int cobbles = 2 + rng.Next(2);
                        for (int i = 0; i < cobbles; i++)
                        {
                            if (!TryPickClusterPoint(surfaces, cx, cz, 0.12f, 0.75f, rng, out float px, out float pz))
                                continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddScreeRockCover(screeCoverBuckets, heights, px, pz, yaw, rng, 0.14f, 0.48f, sinkFrac: 0.48f, treeFootprints: treeFootprints, custom1: custom1);
                        }
                    }
                    // Soil pockets on rock: regolith collects in convergent, gently sloped spots, so those carry sparse
                    // turf, cushion plants, and forbs (density set by cell grass LAI); steep convex rock stays bare.
                    float rockSlope = MathF.Sqrt(dhdx * dhdx + dhdz * dhdz);
                    if (rockSlope < RockSoilPocketMaxSlope)
                    {
                        const float pocketProbeM = 1.5f;
                        float pocketCenterY = SampleCachedHeight(heights, cx, cz, custom1: custom1);
                        float pocketRimY = 0.25f * (
                            SampleCachedHeight(heights, Math.Clamp(cx + pocketProbeM, 0f, CellSpanF), cz, custom1: custom1)
                            + SampleCachedHeight(heights, Math.Clamp(cx - pocketProbeM, 0f, CellSpanF), cz, custom1: custom1)
                            + SampleCachedHeight(heights, cx, Math.Clamp(cz + pocketProbeM, 0f, CellSpanF), custom1: custom1)
                            + SampleCachedHeight(heights, cx, Math.Clamp(cz - pocketProbeM, 0f, CellSpanF), custom1: custom1));
                        float pocketSoil = GodotMath.SmoothStep01(RockSoilPocketConcavityLowM, RockSoilPocketConcavityHighM, pocketRimY - pocketCenterY)
                            * (1.0f - rockSlope / RockSoilPocketMaxSlope);
                        if (rng.NextDouble() < pocketSoil * MathF.Min(1.0f, cellGrassProd))
                        {
                            int pocketPlants = 2 + rng.Next(3);
                            for (int i = 0; i < pocketPlants; i++)
                            {
                                if (!TryPickClusterPoint(surfaces, cx, cz, 0.05f, 0.65f, rng, out float ppx, out float ppz))
                                    continue;
                                float ppyaw = (float)(rng.NextDouble() * MathF.Tau);
                                if (rng.NextDouble() < 0.55)
                                    AddGrassTuftCover(grassCoverBuckets, heights, ppx, ppz, ppyaw, rng,
                                        minHeightM: 0.10f, maxHeightM: 0.26f, xzSpread: 1.05f, normalTilt: 0.50f,
                                        rockFootprints: rockFootprints, custom1: custom1,
                                        terrain: terrain, minX: minX, minZ: minZ, colorBuckets: grassColorBuckets,
                                        coniferShade: coniferShade, cellGrassProd: cellGrassProd,
                                        ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring,
                                        waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                                else
                                    AddUndergrowthCover(coverBuckets, heights, ppx, ppz, ppyaw, rng, 0.14f, 0.20f,
                                        rockFootprints: rockFootprints, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ,
                                        waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                            }
                        }
                    }
                    break;
                }
                case SurfMud:
                case SurfSand:
                {
                    double branchProb = centerSurf == SurfSand ? 0.02 : 0.10;
                    if (roll < 0.24)
                    {
                        int cobbles = 1 + rng.Next(3);
                        for (int ci = 0; ci < cobbles; ci++)
                        {
                            float px = Math.Clamp(cx + ((float)rng.NextDouble() - 0.5f) * 1.4f, 0.15f, CellSpanF - 0.15f);
                            float pz = Math.Clamp(cz + ((float)rng.NextDouble() - 0.5f) * 1.4f, 0.15f, CellSpanF - 0.15f);
                            if (SampleCachedSurface(surfaces, px, pz) == SurfRoad) continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddScreeRockCover(screeCoverBuckets, heights, px, pz, yaw, rng, 0.12f, 0.38f, sinkFrac: 0.42f, treeFootprints: treeFootprints, custom1: custom1);
                        }
                    }
                    else if (roll < 0.24 + branchProb)
                    {
                        float yaw = (float)(rng.NextDouble() * MathF.Tau);
                        AddDryBranchCover(twigBuckets, heights, cx, cz, yaw, rng, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                    }
                    else if (roll < 0.24 + branchProb + 0.44)
                    {
                        int tufts = 2 + rng.Next(3);
                        for (int i = 0; i < tufts; i++)
                        {
                            if (!TryPickClusterPoint(surfaces, cx, cz, 0.10f, 0.85f, rng, out float px, out float pz))
                                continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddGrassTuftCover(grassCoverBuckets, heights, px, pz, yaw, rng,
                                minHeightM: 0.26f, maxHeightM: 0.64f, xzSpread: 1.22f, normalTilt: 0.38f,
                                rockFootprints: rockFootprints, custom1: custom1,
                                terrain: terrain, minX: minX, minZ: minZ, colorBuckets: grassColorBuckets,
                                coniferShade: coniferShade, cellGrassProd: cellGrassProd,
                                ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring,
                                isRiparianBank: true, fluvialClearanceM: 0.25f, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                        if (centerSurf == SurfMud && rng.NextDouble() < 0.22 && !IsInsideRockFootprint(rockFootprints, cx, cz, 0.68f))
                        {
                            float syaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddShrubCover(shrubCoverBuckets, heights, cx, cz, syaw, rng,
                                minHeightM: 0.50f, maxHeightM: 1.05f, fastOnly: false, xzSpread: 1.40f, custom1: custom1,
                                terrain: terrain, minX: minX, minZ: minZ, riparianOnly: true, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                    }
                    break;
                }
            }
        }

        // Pass 1e: Rocky Colorado riverbanks, emergent mid-stream rapid boulders (wet-shaded), cobble beds,
        // driftwood (dry bank only), & riparian sedge/shrubs — covering BOTH standing lakes/tarns AND every
        // stream segment (including narrow 0.55 m rills that fall between 2 m grid points).
        Material wetRockMat = WildernessAssets.WetRiverRockMaterial;

        // Pass 1e-a: Lake & tarn shoreline dressing on 2 m grid (standing water only; streams dressed by spline below).
        for (int rz = 1; rz < CellSpanM; rz += 2)
        {
            bool nearCellEdgeZ = rz <= 5 || rz >= CellSpanM - 5;
            double wz = minZ + rz;
            for (int rx = 1; rx < CellSpanM; rx += 2)
            {
                // When this cell contains no standing-water mesh, only cells within 5 m of the cell edge
                // can possibly sit within 3.5 m of a lake/tarn in an adjacent cell.
                if (!hasStandingWater && !nearCellEdgeZ && rx > 5 && rx < CellSpanM - 5)
                    continue;
                double wx = minX + rx;
                WaterSample ws = terrain.WaterAt(Meter.Create(wx), Meter.Create(wz));
                bool isStanding = ws.Kind is WaterKind.Lake or WaterKind.Tarn;
                float wet = (float)ws.WetnessFrac.ToDisplayDouble();
                float carveM = (float)ws.BedCarveMeters.Meters().ToDisplayDouble();
                if (!isStanding)
                {
                    if (ws.Kind is WaterKind.Rill or WaterKind.Creek or WaterKind.River)
                        continue;
                    if (wet < 0.14f || carveM > 0.02f)
                        continue;

                    // Strictly require an adjacent standing Lake/Tarn within 3.5 m and zero nearby stream reaches
                    // so Pass 1e-a never double-dresses stream banks owned by Pass 1e-b.
                    bool nearStanding =
                        terrain.WaterAt(Meter.Create(wx + 3.5), Meter.Create(wz)).Kind is WaterKind.Lake or WaterKind.Tarn
                        || terrain.WaterAt(Meter.Create(wx - 3.5), Meter.Create(wz)).Kind is WaterKind.Lake or WaterKind.Tarn
                        || terrain.WaterAt(Meter.Create(wx), Meter.Create(wz + 3.5)).Kind is WaterKind.Lake or WaterKind.Tarn
                        || terrain.WaterAt(Meter.Create(wx), Meter.Create(wz - 3.5)).Kind is WaterKind.Lake or WaterKind.Tarn
                        || terrain.WaterAt(Meter.Create(wx + 2.47), Meter.Create(wz + 2.47)).Kind is WaterKind.Lake or WaterKind.Tarn
                        || terrain.WaterAt(Meter.Create(wx - 2.47), Meter.Create(wz + 2.47)).Kind is WaterKind.Lake or WaterKind.Tarn
                        || terrain.WaterAt(Meter.Create(wx + 2.47), Meter.Create(wz - 2.47)).Kind is WaterKind.Lake or WaterKind.Tarn
                        || terrain.WaterAt(Meter.Create(wx - 2.47), Meter.Create(wz - 2.47)).Kind is WaterKind.Lake or WaterKind.Tarn;
                    if (!nearStanding)
                        continue;
                    if (terrain.Hydrology.FindNearestStream(Meter.Create(wx), Meter.Create(wz), Meter.Create(4.5)).Found)
                        continue;
                }

                var ripRng = new Random((int)StableHash($"riparian_a_{coord.CellX}_{coord.CellZ}_{rx}_{rz}"));

                if (ws.IsSubmerged)
                {
                    double depthM = ws.WaterDepthMeters.Meters().ToDisplayDouble();
                    if (depthM < 0.55 && ripRng.NextDouble() < 0.52)
                    {
                        float px = Math.Clamp(rx + ((float)ripRng.NextDouble() - 0.5f) * 1.6f, 0.2f, CellSpanF - 0.2f);
                        float pz = Math.Clamp(rz + ((float)ripRng.NextDouble() - 0.5f) * 1.6f, 0.2f, CellSpanF - 0.2f);
                        if (SampleCachedSurface(surfaces, px, pz) != SurfRoad
                            && !terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz)))
                        {
                            float pyaw = (float)(ripRng.NextDouble() * MathF.Tau);
                            AddScreeRockCover(screeCoverBuckets, heights, px, pz, pyaw, ripRng,
                                0.24f, 0.65f, sinkFrac: 0.36f, materialOverride: wetRockMat, treeFootprints: treeFootprints, custom1: custom1);
                        }
                    }
                }
                else
                {
                    bool nearWater = wet >= 0.16f;
                    if (ripRng.NextDouble() < (nearWater ? 0.36 : 0.22))
                    {
                        float px = Math.Clamp(rx + ((float)ripRng.NextDouble() - 0.5f) * 1.5f, 0.4f, CellSpanF - 0.4f);
                        float pz = Math.Clamp(rz + ((float)ripRng.NextDouble() - 0.5f) * 1.5f, 0.4f, CellSpanF - 0.4f);
                        if (SampleCachedSurface(surfaces, px, pz) != SurfRoad
                            && !terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz)))
                        {
                            float pyaw = (float)(ripRng.NextDouble() * MathF.Tau);
                            AddRiverRockCover(cragCoverBuckets, heights, px, pz, pyaw, ripRng,
                                minSpanM: 0.65f, maxSpanM: 1.85f, sinkFrac: 0.34f, rockFootprints: rockFootprints,
                                materialOverride: wet >= 0.45f ? wetRockMat : null, treeFootprints: treeFootprints, custom1: custom1);
                        }
                    }
                    int bankCobbles = nearWater ? (2 + ripRng.Next(3)) : (1 + ripRng.Next(3));
                    for (int ci = 0; ci < bankCobbles; ci++)
                    {
                        float px = Math.Clamp(rx + ((float)ripRng.NextDouble() - 0.5f) * 1.9f, 0.2f, CellSpanF - 0.2f);
                        float pz = Math.Clamp(rz + ((float)ripRng.NextDouble() - 0.5f) * 1.9f, 0.2f, CellSpanF - 0.2f);
                        if (SampleCachedSurface(surfaces, px, pz) == SurfRoad
                            || terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz)))
                            continue;
                        float pyaw = (float)(ripRng.NextDouble() * MathF.Tau);
                        AddScreeRockCover(screeCoverBuckets, heights, px, pz, pyaw, ripRng,
                            0.20f, 0.62f, sinkFrac: 0.36f, materialOverride: wet >= 0.45f ? wetRockMat : null, treeFootprints: treeFootprints, custom1: custom1);
                    }
                    if (nearWater && ripRng.NextDouble() < 0.18)
                    {
                        float px = Math.Clamp(rx + ((float)ripRng.NextDouble() - 0.5f) * 1.5f, 0.3f, CellSpanF - 0.3f);
                        float pz = Math.Clamp(rz + ((float)ripRng.NextDouble() - 0.5f) * 1.5f, 0.3f, CellSpanF - 0.3f);
                        if (SampleCachedSurface(surfaces, px, pz) != SurfRoad
                            && !terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz))
                            && !terrain.WaterAt(Meter.Create(minX + px), Meter.Create(minZ + pz)).IsSubmerged)
                        {
                            float pyaw = (float)(ripRng.NextDouble() * MathF.Tau);
                            AddDryBranchCover(twigBuckets, heights, px, pz, pyaw, ripRng, 0.70f, 1.80f, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                    }
                    if (ripRng.NextDouble() < (nearWater ? 0.40 : 0.22))
                    {
                        float px = Math.Clamp(rx + ((float)ripRng.NextDouble() - 0.5f) * 1.6f, 0.3f, CellSpanF - 0.3f);
                        float pz = Math.Clamp(rz + ((float)ripRng.NextDouble() - 0.5f) * 1.6f, 0.3f, CellSpanF - 0.3f);
                        if (SampleCachedSurface(surfaces, px, pz) != SurfRoad
                            && !terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz))
                            && !terrain.WaterAt(Meter.Create(minX + px), Meter.Create(minZ + pz)).IsSubmerged)
                        {
                            float pyaw = (float)(ripRng.NextDouble() * MathF.Tau);
                            AddShrubCover(shrubCoverBuckets, heights, px, pz, pyaw, ripRng,
                                minHeightM: 0.60f, maxHeightM: 1.30f, fastOnly: false, xzSpread: 1.52f, custom1: custom1,
                                terrain: terrain, minX: minX, minZ: minZ, riparianOnly: true, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                    }
                    if (nearWater && ripRng.NextDouble() < 0.68)
                    {
                        int sedgeCount = 2 + ripRng.Next(3);
                        for (int si = 0; si < sedgeCount; si++)
                        {
                            float px = Math.Clamp(rx + ((float)ripRng.NextDouble() - 0.5f) * 1.8f, 0.2f, CellSpanF - 0.2f);
                            float pz = Math.Clamp(rz + ((float)ripRng.NextDouble() - 0.5f) * 1.8f, 0.2f, CellSpanF - 0.2f);
                            if (SampleCachedSurface(surfaces, px, pz) == SurfRoad
                                || terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz))
                                || terrain.WaterAt(Meter.Create(minX + px), Meter.Create(minZ + pz)).IsSubmerged)
                                continue;
                            float pyaw = (float)(ripRng.NextDouble() * MathF.Tau);
                            AddGrassTuftCover(grassCoverBuckets, heights, px, pz, pyaw, ripRng,
                                minHeightM: 0.26f, maxHeightM: 0.58f, xzSpread: 1.28f, normalTilt: 0.35f,
                                rockFootprints: rockFootprints, custom1: custom1,
                                terrain: terrain, minX: minX, minZ: minZ, colorBuckets: grassColorBuckets,
                                coniferShade: coniferShade, cellGrassProd: cellGrassProd,
                                ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring,
                                isRiparianBank: true, fluvialClearanceM: 0.25f, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                    }
                }
            }
        }

        // Pass 1e-b: Direct spline-segment dressing for every rill, creek, and river in this cell.
        var ripSegs = new List<StreamReachSegment>(128);
        terrain.Hydrology.CollectStreamSegmentsInBounds(
            Meter.Create(minX - 3.0), Meter.Create(minZ - 3.0),
            Meter.Create(minX + CellSpanM + 3.0), Meter.Create(minZ + CellSpanM + 3.0),
            ripSegs);
        // Large rapid & bank boulders shared deterministically with LOD2 so creek boulders never pop on LOD2 -> LOD1.
        AddStreamLargeBoulders(
            terrain, coord, ripSegs, surfaces, heights, minX, minZ, wetRockMat,
            cragCoverBuckets, rockFootprints, treeFootprints, custom1, dynamicBoulders, splitSubCells: true);

        for (int sIdx = 0; sIdx < ripSegs.Count; sIdx++)
        {
            StreamReachSegment seg = ripSegs[sIdx];
            double sx = seg.StartXMeters.Meters().ToDisplayDouble();
            double sz = seg.StartZMeters.Meters().ToDisplayDouble();
            double ex = seg.EndXMeters.Meters().ToDisplayDouble();
            double ez = seg.EndZMeters.Meters().ToDisplayDouble();
            double segDx = ex - sx;
            double segDz = ez - sz;
            double segLen = Math.Sqrt(segDx * segDx + segDz * segDz);
            if (segLen < 0.05) continue;

            float dirX = (float)(segDx / segLen);
            float dirZ = (float)(segDz / segLen);
            float rightX = dirZ;
            float rightZ = -dirX;

            float startW = (float)seg.StartWidthMeters.Meters().ToDisplayDouble();
            float endW = (float)seg.EndWidthMeters.Meters().ToDisplayDouble();
            float startD = (float)seg.StartMeanDepthMeters.Meters().ToDisplayDouble();
            float endD = (float)seg.EndMeanDepthMeters.Meters().ToDisplayDouble();

            int steps = Math.Max(1, (int)Math.Round(segLen / 1.45));
            for (int st = 0; st < steps; st++)
            {
                float t = (st + 0.5f) / steps;
                float cx = (float)(sx + segDx * t - minX);
                float cz = (float)(sz + segDz * t - minZ);
                if (cx < -3.0f || cx > CellSpanF + 3.0f || cz < -3.0f || cz > CellSpanF + 3.0f)
                    continue;

                float widthM = Math.Max(0.45f, startW + (endW - startW) * t);
                float halfW = 0.5f * widthM;
                float meanDepthM = Math.Max(0.04f, startD + (endD - startD) * t);

                // 2) Wet bed & immediate waterline cobbles (strictly gated to wider rivers >= 2.2 m).
                var bedRng = new Random((int)StableHash($"rip_bed_{coord.CellX}_{coord.CellZ}_{sIdx}_{st}"));
                if (widthM >= 2.2f && meanDepthM < 0.90f && bedRng.NextDouble() < 0.78)
                {
                    int bedCobbles = 2 + bedRng.Next(3);
                    for (int ci = 0; ci < bedCobbles; ci++)
                    {
                        float lat = ((float)bedRng.NextDouble() - 0.5f) * (widthM + 0.35f);
                        float along = ((float)bedRng.NextDouble() - 0.5f) * 1.35f;
                        float px = cx + rightX * lat + dirX * along;
                        float pz = cz + rightZ * lat + dirZ * along;
                        if (px < 0.25f || px > CellSpanF - 0.25f || pz < 0.25f || pz > CellSpanF - 0.25f) continue;
                        if (SampleCachedSurface(surfaces, px, pz) == SurfRoad
                            || terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz)))
                            continue;
                        float pyaw = (float)(bedRng.NextDouble() * MathF.Tau);
                        float cobMin = Math.Clamp(0.16f + widthM * 0.04f, 0.18f, 0.32f);
                        float cobMax = Math.Clamp(0.38f + widthM * 0.09f, 0.42f, 0.76f);
                        AddScreeRockCover(screeCoverBuckets, heights, px, pz, pyaw, bedRng,
                            cobMin, cobMax, sinkFrac: 0.32f, materialOverride: wetRockMat, treeFootprints: treeFootprints, custom1: custom1);
                    }
                }

                // 3) Both left & right armored banks: cobbles, dry-checked driftwood, willow shrubs & dense riparian sedge.
                for (int side = -1; side <= 1; side += 2)
                {
                    var sideRng = new Random((int)StableHash($"rip_detail_{coord.CellX}_{coord.CellZ}_{sIdx}_{st}_{side}"));

                    // Bank cobbles (strictly outside narrow < 2.2 m creek channels).
                    int cobCount = widthM < 2.2f ? (1 + sideRng.Next(2)) : (2 + sideRng.Next(3));
                    for (int ci = 0; ci < cobCount; ci++)
                    {
                        float bankOff = halfW + (widthM < 2.2f ? 0.65f : 0.25f) + (float)sideRng.NextDouble() * (1.10f + widthM * 0.25f);
                        float along = ((float)sideRng.NextDouble() - 0.5f) * 1.45f;
                        float px = cx + rightX * (side * bankOff) + dirX * along;
                        float pz = cz + rightZ * (side * bankOff) + dirZ * along;
                        if (px < 0.25f || px > CellSpanF - 0.25f || pz < 0.25f || pz > CellSpanF - 0.25f) continue;
                        if (SampleCachedSurface(surfaces, px, pz) == SurfRoad
                            || terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz)))
                            continue;
                        if (widthM < 2.2f
                            && !terrain.IsClearForRiparianPlant(Meter.Create(minX + px), Meter.Create(minZ + pz), Meter.Create(0.25)))
                            continue;
                        bool isSplashLine = bankOff < halfW + 0.65f;
                        float pyaw = (float)(sideRng.NextDouble() * MathF.Tau);
                        AddScreeRockCover(screeCoverBuckets, heights, px, pz, pyaw, sideRng,
                            0.20f, 0.58f, sinkFrac: 0.36f,
                            materialOverride: isSplashLine ? wetRockMat : null, treeFootprints: treeFootprints, custom1: custom1);
                    }

                    // Washed-up driftwood strictly checked against !IsSubmerged, !SurfRoad, & !IsTrailAt.
                    if (sideRng.NextDouble() < 0.18)
                    {
                        float bankOff = halfW + 0.45f + (float)sideRng.NextDouble() * 1.45f;
                        float along = ((float)sideRng.NextDouble() - 0.5f) * 1.4f;
                        float px = cx + rightX * (side * bankOff) + dirX * along;
                        float pz = cz + rightZ * (side * bankOff) + dirZ * along;
                        if (px >= 0.35f && px <= CellSpanF - 0.35f && pz >= 0.35f && pz <= CellSpanF - 0.35f
                            && SampleCachedSurface(surfaces, px, pz) != SurfRoad
                            && !terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz))
                            && !terrain.WaterAt(Meter.Create(minX + px), Meter.Create(minZ + pz)).IsSubmerged)
                        {
                            float pyaw = MathF.Atan2(dirX, dirZ) + ((float)sideRng.NextDouble() - 0.5f) * 0.85f;
                            AddDryBranchCover(twigBuckets, heights, px, pz, pyaw, sideRng, 0.70f, 1.80f, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                    }

                    // Willow-like bank shrubs strictly on dry/moist non-trail bank (1-2 clustered stems for natural thickets).
                    if (sideRng.NextDouble() < 0.52)
                    {
                        int shrubCluster = sideRng.NextDouble() < 0.40 ? 2 : 1;
                        for (int shi = 0; shi < shrubCluster; shi++)
                        {
                            float bankOff = halfW + 0.45f + (float)sideRng.NextDouble() * 2.35f;
                            float along = ((float)sideRng.NextDouble() - 0.5f) * 1.4f;
                            float px = cx + rightX * (side * bankOff) + dirX * along;
                            float pz = cz + rightZ * (side * bankOff) + dirZ * along;
                            if (px >= 0.35f && px <= CellSpanF - 0.35f && pz >= 0.35f && pz <= CellSpanF - 0.35f
                                && SampleCachedSurface(surfaces, px, pz) != SurfRoad
                                && !terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz))
                                && !terrain.WaterAt(Meter.Create(minX + px), Meter.Create(minZ + pz)).IsSubmerged)
                            {
                                float pyaw = (float)(sideRng.NextDouble() * MathF.Tau);
                                AddShrubCover(shrubCoverBuckets, heights, px, pz, pyaw, sideRng,
                                    minHeightM: 0.58f, maxHeightM: 1.32f, fastOnly: false, xzSpread: 1.50f, custom1: custom1,
                                    terrain: terrain, minX: minX, minZ: minZ, riparianOnly: true, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                            }
                        }
                    }

                    // Dense riparian sedges & grass tufts along bank edges (strictly clear of active water channel).
                    if (sideRng.NextDouble() < 0.88)
                    {
                        int sedgeCount = 3 + sideRng.Next(4);
                        for (int si = 0; si < sedgeCount; si++)
                        {
                            float bankOff = halfW + 0.25f + (float)sideRng.NextDouble() * 2.25f;
                            float along = ((float)sideRng.NextDouble() - 0.5f) * 1.5f;
                            float px = cx + rightX * (side * bankOff) + dirX * along;
                            float pz = cz + rightZ * (side * bankOff) + dirZ * along;
                            if (px < 0.25f || px > CellSpanF - 0.25f || pz < 0.25f || pz > CellSpanF - 0.25f) continue;
                            if (SampleCachedSurface(surfaces, px, pz) == SurfRoad
                                || terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz)))
                                continue;
                            float pyaw = (float)(sideRng.NextDouble() * MathF.Tau);
                            AddGrassTuftCover(grassCoverBuckets, heights, px, pz, pyaw, sideRng,
                                minHeightM: 0.26f, maxHeightM: 0.64f, xzSpread: 1.28f, normalTilt: 0.35f,
                                rockFootprints: rockFootprints, custom1: custom1,
                                terrain: terrain, minX: minX, minZ: minZ, colorBuckets: grassColorBuckets,
                                coniferShade: coniferShade, cellGrassProd: cellGrassProd,
                                ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring,
                                isRiparianBank: true, fluvialClearanceM: 0.22f, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                    }
                }
            }
        }

        int cellGrassCount = 0;
        foreach (var kv in grassCoverBuckets)
            cellGrassCount += kv.Value.Count;
        grassCount = cellGrassCount;

        // Pass 1c-wf: Bunched Colorado alpine wildflower drifts in sunlit meadows & aspen groves
        // (clusters of 6-14 leafy flowering plants of a dominant species per drift, never single random sticks!).
        if (_assets.WildflowerVariants.Length > 0)
        {
            uint wfSeed = StableHash($"wildflower_drifts_{coord.CellX}_{coord.CellZ}");
            var wfCountRng = new Random((int)wfSeed);
            int driftAttempts = StochasticRound((10 + wfCountRng.Next(7)) * MathF.Min(1.0f, cellGrassProd), wfCountRng);
            for (int d = 0; d < driftAttempts; d++)
            {
                var wfRng = new Random((int)StableHash($"wildflower_drift_{coord.CellX}_{coord.CellZ}_{d}"));
                float dx = 3.0f + (float)wfRng.NextDouble() * (CellSpanF - 6.0f);
                float dz = 3.0f + (float)wfRng.NextDouble() * (CellSpanF - 6.0f);
                byte dSurf = SampleCachedSurface(surfaces, dx, dz);
                if (dSurf != SurfGrass && dSurf != SurfDirt)
                    continue;
                float dcShade = SampleCachedHeight(coniferShade, dx, dz);
                if (wfRng.NextDouble() >= WildflowerLightResponse(dcShade, ecoCanopyTrans))
                    continue;

                int primarySpecies = wfRng.Next(_assets.WildflowerVariants.Length);
                int secondarySpecies = wfRng.Next(_assets.WildflowerVariants.Length);
                float driftRadius = 1.35f + (float)wfRng.NextDouble() * 2.25f;
                float driftAngle = (float)(wfRng.NextDouble() * MathF.Tau);
                float driftCos = MathF.Cos(driftAngle);
                float driftSin = MathF.Sin(driftAngle);
                float aspect = 1.15f + (float)wfRng.NextDouble() * 0.75f;
                int clumpCount = 6 + wfRng.Next(9);

                for (int c = 0; c < clumpCount; c++)
                {
                    var plantRng = new Random(wfRng.Next());
                    // Concentrate plants toward the heart of each natural wildflower bunch
                    float rNorm = MathF.Pow((float)plantRng.NextDouble(), 0.72f);
                    float ang = (float)(plantRng.NextDouble() * MathF.Tau);
                    float lxOff = MathF.Cos(ang) * rNorm * driftRadius * aspect;
                    float lzOff = MathF.Sin(ang) * rNorm * driftRadius;
                    float px = Math.Clamp(dx + lxOff * driftCos - lzOff * driftSin, 0.25f, CellSpanF - 0.25f);
                    float pz = Math.Clamp(dz + lxOff * driftSin + lzOff * driftCos, 0.25f, CellSpanF - 0.25f);
                    byte plantSurf = SampleCachedSurface(surfaces, px, pz);
                    if (plantSurf != SurfGrass && plantSurf != SurfDirt)
                        continue;
                    if (plantRng.NextDouble() >= WildflowerLightResponse(SampleCachedHeight(coniferShade, px, pz), ecoCanopyTrans))
                        continue;
                    if (IsInsideRockFootprint(rockFootprints, px, pz, 0.55f))
                        continue;
                    if (!IsClearForHerbaceousGroundCover(terrain, minX, minZ, px, pz, 0.45f, custom1, waterSamples, cellHasAnyWater))
                        continue;

                    int spIdx = plantRng.NextDouble() < 0.80 ? primarySpecies : secondarySpecies;
                    WildernessAssets.MeshAsset wf = _assets.WildflowerVariants[spIdx];
                    float py = SampleCachedHeight(heights, px, pz, custom1: custom1);
                    Vector3 n = SampleCachedNormal(heights, px, pz, custom1: custom1);
                    Vector3 up = Vector3.Up.Lerp(n, 0.42f).Normalized();
                    float targetH = (0.30f + (float)plantRng.NextDouble() * 0.22f) * Tuning.GrassHeightMult;
                    float scY = targetH / MathF.Max(0.10f, wf.NativeHeightM);
                    float scXZ = scY * (0.88f + (float)plantRng.NextDouble() * 0.28f); // 1:1 botanical proportions!
                    float pyaw = (float)(plantRng.NextDouble() * MathF.Tau);
                    Basis b = BasisAlignedToNormal(up, pyaw, new Vector3(scXZ, scY, scXZ));
                    float wfDry = Math.Clamp(0.48f + Math.Clamp(n.Z, -1.0f, 1.0f) * 0.25f, 0.15f, 0.90f);
                    float wfShade = SampleCachedHeight(coniferShade, px, pz);
                    var wfColor = new Color(wfDry, (float)plantRng.NextDouble(), Math.Clamp(wfShade, 0.0f, 1.0f), 0.0f);
                    AddCellAssetToBuckets(wildflowerBuckets, px, pz, wf, new Transform3D(b, new Vector3(px, py - 0.03f, pz)),
                        colorBuckets: wildflowerColorBuckets, instanceColor: wfColor, hasInstanceColor: true);
                }
            }
        }

        AppendBuckets(
            outputBuckets, grassCoverBuckets,
            castShadow: false, visibilityRangeEndM: 162.0f, visibilityRangeEndMarginM: 12.0f,
            lodBias: 1.0f, colorBuckets: grassColorBuckets, lodCategory: BucketLodCategory.PlantAndGrass);

        AppendBuckets(
            outputBuckets, wildflowerBuckets,
            castShadow: false, visibilityRangeEndM: 162.0f, visibilityRangeEndMarginM: 12.0f,
            lodBias: 1.0f, colorBuckets: wildflowerColorBuckets, lodCategory: BucketLodCategory.PlantAndGrass);

        // UnderstoryVariants has no hardware LODs (always full detail); 0.50f cleanly decimates
        // 50k-tri bark debris & 61k-tri single roots that share coverBuckets.
        AppendBuckets(
            outputBuckets, coverBuckets,
            castShadow: false, visibilityRangeEndM: 162.0f, visibilityRangeEndMarginM: 12.0f,
            lodBias: 0.50f, colorBuckets: coverColorBuckets, lodCategory: BucketLodCategory.PlantAndGrass);

        AppendBuckets(
            outputBuckets, shrubCoverBuckets,
            castShadow: false, visibilityRangeEndM: 162.0f, visibilityRangeEndMarginM: 12.0f,
            lodBias: 1.0f, lodCategory: BucketLodCategory.PlantAndGrass);

        AppendBuckets(
            outputBuckets, stumpBuckets,
            castShadow: false, visibilityRangeEndM: 80.0f, visibilityRangeEndMarginM: 8.0f,
            lodBias: 0.55f);

        AppendBuckets(
            outputBuckets, twigBuckets,
            castShadow: false, visibilityRangeEndM: 48.0f, visibilityRangeEndMarginM: 5.0f,
            lodBias: 0.55f);

        AppendBuckets(
            outputBuckets, screeCoverBuckets,
            castShadow: false, visibilityRangeEndM: 162.0f, visibilityRangeEndMarginM: 12.0f,
            lodBias: 0.55f, lodCategory: BucketLodCategory.SmallRock);

        AppendBuckets(
            outputBuckets, largeScreeCoverBuckets,
            castShadow: false, visibilityRangeEndM: 162.0f, visibilityRangeEndMarginM: 12.0f,
            lodBias: 0.65f, lodCategory: BucketLodCategory.SmallRock);

        AppendBuckets(
            outputBuckets, cragCoverBuckets,
            castShadow: true, visibilityRangeEndM: 216.0f, visibilityRangeEndMarginM: 24.0f,
            lodBias: 0.85f, lodCategory: BucketLodCategory.LargeBoulder);

        AppendBuckets(
            outputBuckets, monolithBuckets,
            castShadow: true, visibilityRangeEndM: 270.0f, visibilityRangeEndMarginM: 32.0f,
            lodBias: 1.15f, lodCategory: BucketLodCategory.LargeBoulder);
    }

    private void AddStreamLargeBoulders(
        TerrainField terrain,
        CellCoord coord,
        List<StreamReachSegment> ripSegs,
        byte[] surfaces,
        float[] heights,
        double minX,
        double minZ,
        Material wetRockMat,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> cragCoverBuckets,
        List<(float X, float Z, float Radius)> rockFootprints,
        List<(float X, float Z, float Radius)> treeFootprints,
        float[] custom1,
        List<DynamicBoulderSpec> dynamicBoulders,
        bool splitSubCells)
    {
        for (int sIdx = 0; sIdx < ripSegs.Count; sIdx++)
        {
            StreamReachSegment seg = ripSegs[sIdx];
            double sx = seg.StartXMeters.Meters().ToDisplayDouble();
            double sz = seg.StartZMeters.Meters().ToDisplayDouble();
            double ex = seg.EndXMeters.Meters().ToDisplayDouble();
            double ez = seg.EndZMeters.Meters().ToDisplayDouble();
            double segDx = ex - sx;
            double segDz = ez - sz;
            double segLen = Math.Sqrt(segDx * segDx + segDz * segDz);
            if (segLen < 0.05) continue;

            float dirX = (float)(segDx / segLen);
            float dirZ = (float)(segDz / segLen);
            float rightX = dirZ;
            float rightZ = -dirX;

            float startW = (float)seg.StartWidthMeters.Meters().ToDisplayDouble();
            float endW = (float)seg.EndWidthMeters.Meters().ToDisplayDouble();
            float startD = (float)seg.StartMeanDepthMeters.Meters().ToDisplayDouble();
            float endD = (float)seg.EndMeanDepthMeters.Meters().ToDisplayDouble();
            float froude = (float)seg.FroudeNumber.Number().ToDisplayDouble();

            int steps = Math.Max(1, (int)Math.Round(segLen / 1.45));
            for (int st = 0; st < steps; st++)
            {
                float t = (st + 0.5f) / steps;
                float cx = (float)(sx + segDx * t - minX);
                float cz = (float)(sz + segDz * t - minZ);
                if (cx < -3.0f || cx > CellSpanF + 3.0f || cz < -3.0f || cz > CellSpanF + 3.0f)
                    continue;

                float widthM = Math.Max(0.45f, startW + (endW - startW) * t);
                float halfW = 0.5f * widthM;
                float meanDepthM = Math.Max(0.04f, startD + (endD - startD) * t);

                // 1) Emergent mid-stream rapid boulders strictly excluded from narrow creeks (widthM < 2.2 m).
                float midSpanMin = Math.Clamp(0.12f + widthM * 0.22f, 0.35f, 0.85f);
                float midSpanMax = Math.Clamp(0.28f + widthM * 0.42f, 0.65f, 1.90f);
                double rapidChance = Math.Clamp(0.18 + widthM * 0.07 + froude * 0.14, 0.18, 0.52);
                var rapidRng = new Random((int)StableHash($"rip_boulder_{coord.CellX}_{coord.CellZ}_{sIdx}_{st}_0"));
                if (widthM >= 2.2f && meanDepthM < 1.50f && rapidRng.NextDouble() < rapidChance)
                {
                    float lat = ((float)rapidRng.NextDouble() - 0.5f) * widthM * 0.72f;
                    float px = cx + rightX * lat;
                    float pz = cz + rightZ * lat;
                    if (px >= 0.4f && px <= CellSpanF - 0.4f && pz >= 0.4f && pz <= CellSpanF - 0.4f
                        && SampleCachedSurface(surfaces, px, pz) != SurfRoad
                        && !terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz))
                        && terrain.WaterAt(Meter.Create(minX + px), Meter.Create(minZ + pz)).Kind is not (WaterKind.Lake or WaterKind.Tarn))
                    {
                        float pyaw = (float)(rapidRng.NextDouble() * MathF.Tau);
                        AddRiverRockCover(cragCoverBuckets, heights, px, pz, pyaw, rapidRng,
                            minSpanM: midSpanMin, maxSpanM: midSpanMax, sinkFrac: 0.24f,
                            rockFootprints: rockFootprints, materialOverride: wetRockMat,
                            out float placedSpanM, out float placedExposedH, treeFootprints: treeFootprints, custom1: custom1, splitSubCells: splitSubCells);
                        if (dynamicBoulders != null && placedSpanM > 0f)
                        {
                            dynamicBoulders.Add(new DynamicBoulderSpec(
                                minX + px,
                                minZ + pz,
                                Math.Clamp(placedSpanM * 0.48f, 0.28f, 1.35f),
                                Math.Clamp(placedExposedH, 0.18f, 1.10f)));
                        }
                    }
                }

                // 2) Left & right bank granite boulders (>= 0.42 m), placed deterministically in BOTH LOD2 and LOD1.
                for (int side = -1; side <= 1; side += 2)
                {
                    var bankRng = new Random((int)StableHash($"rip_boulder_{coord.CellX}_{coord.CellZ}_{sIdx}_{st}_{side}"));
                    double bankBoulderChance = widthM < 2.2f ? 0.24 : 0.52;
                    if (bankRng.NextDouble() < bankBoulderChance)
                    {
                        float bMin = Math.Clamp(0.40f + widthM * 0.14f, 0.42f, 0.85f);
                        float bMax = Math.Clamp(0.95f + widthM * 0.32f, 1.05f, 2.10f);
                        float bSpan = bMin + (float)bankRng.NextDouble() * (bMax - bMin);
                        float bankOff = halfW + 0.35f + 0.45f * bSpan
                            + (float)bankRng.NextDouble() * Math.Clamp(0.65f + widthM * 0.25f, 0.70f, 1.80f);
                        float along = ((float)bankRng.NextDouble() - 0.5f) * 1.35f;
                        float px = cx + rightX * (side * bankOff) + dirX * along;
                        float pz = cz + rightZ * (side * bankOff) + dirZ * along;
                        if (px >= 0.4f && px <= CellSpanF - 0.4f && pz >= 0.4f && pz <= CellSpanF - 0.4f
                            && SampleCachedSurface(surfaces, px, pz) != SurfRoad
                            && !terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz))
                            && (widthM >= 2.2f || terrain.IsClearOfFluvialChannel(Meter.Create(minX + px), Meter.Create(minZ + pz), Meter.Create(MathF.Max(0.6f, 0.55f * bSpan)))))
                        {
                            bool isSplashLine = (bankOff - 0.45f * bSpan) < halfW + 0.85f;
                            float pyaw = (float)(bankRng.NextDouble() * MathF.Tau);
                            AddRiverRockCover(cragCoverBuckets, heights, px, pz, pyaw, bankRng,
                                minSpanM: bSpan, maxSpanM: bSpan, sinkFrac: 0.34f,
                                rockFootprints: rockFootprints,
                                materialOverride: isSplashLine ? wetRockMat : null, treeFootprints: treeFootprints, custom1: custom1, splitSubCells: splitSubCells);
                        }
                    }
                }
            }
        }
    }

    private void PopulateLod2RiparianBoulders(
        TerrainField terrain, CellCoord coord, float[] cellGridHeights, byte[] cachedSurfaces, int lodStepM,
        double minX, double minZ, List<PreparedBucket> outputBuckets,
        List<(float X, float Z, float Radius)> monolithFootprints = null!,
        List<(float X, float Z, float Radius)> treeFootprints = null!,
        float[] custom1 = null!)
    {
        var ripSegs = new List<StreamReachSegment>(64);
        terrain.Hydrology.CollectStreamSegmentsInBounds(
            Meter.Create(minX - 3.0), Meter.Create(minZ - 3.0),
            Meter.Create(minX + CellSpanM + 3.0), Meter.Create(minZ + CellSpanM + 3.0),
            ripSegs);
        if (ripSegs.Count == 0)
            return;

        const int cellSpanM = CellSpanM;
        const int gridSide = cellSpanM + 1;
        int expectedSurfLen = ((cellSpanM / lodStepM) + 1) * ((cellSpanM / lodStepM) + 1);
        bool hasCachedSurfs = cachedSurfaces != null && cachedSurfaces.Length == expectedSurfLen;
        var heights = new float[gridSide * gridSide];
        var surfaces = new byte[gridSide * gridSide];
        for (int iz = 0; iz < gridSide; iz++)
        {
            Meter zm = Meter.Create(minZ + iz);
            int row = iz * gridSide;
            for (int ix = 0; ix < gridSide; ix++)
            {
                Meter xm = Meter.Create(minX + ix);
                heights[row + ix] = SampleCellGridTriangleHeight(cellGridHeights, lodStepM, ix, iz, custom1);
                surfaces[row + ix] = hasCachedSurfs
                    ? SampleGridSurface(cachedSurfaces!, lodStepM, ix, iz)
                    : EncodeSurface(terrain.SurfaceAt(xm, zm));
            }
        }

        var cragCoverBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        AddStreamLargeBoulders(
            terrain, coord, ripSegs, surfaces, heights, minX, minZ, WildernessAssets.WetRiverRockMaterial,
            cragCoverBuckets, monolithFootprints, treeFootprints, custom1: null!, dynamicBoulders: null!, splitSubCells: false);
        if (cragCoverBuckets.Count > 0)
        {
            AppendBuckets(
                outputBuckets, cragCoverBuckets,
                castShadow: true, visibilityRangeEndM: 216.0f, visibilityRangeEndMarginM: 24.0f,
                lodBias: 0.30f, lodCategory: BucketLodCategory.LargeBoulder);
        }
    }

    private void PopulateNearAlpineOutcrops(
        TerrainField terrain, CellCoord coord, float[] cellGridHeights, byte[] cachedSurfaces, int lodStepM,
        double minX, double minZ, List<PreparedBucket> outputBuckets,
        List<(float X, float Z, float Radius)> monolithFootprints = null!,
        List<(float X, float Z, float Radius)> treeFootprints = null!,
        float[] custom1 = null!)
    {
        const int cellSpanM = CellSpanM;
        const int gridSide = cellSpanM + 1;

        float coarseMinElev = float.PositiveInfinity;
        float coarseMaxElev = float.NegativeInfinity;
        float coarseMaxRockfall = 0.0f;
        for (int iz = 0; iz <= cellSpanM; iz += 9)
        {
            double wz = minZ + iz;
            for (int ix = 0; ix <= cellSpanM; ix += 9)
            {
                double wx = minX + ix;
                float h = SampleCellGridTriangleHeight(cellGridHeights, lodStepM, ix, iz, custom1);
                if (h < coarseMinElev)
                    coarseMinElev = h;
                if (h > coarseMaxElev)
                    coarseMaxElev = h;
                float rf = SampleRockfallField((float)wx, (float)wz);
                if (rf > coarseMaxRockfall)
                    coarseMaxRockfall = rf;
            }
        }
        bool mightHaveAlpine = lodStepM <= 2 && ToEffectiveAslM(terrain, coarseMaxElev) > 3150.0f;
        bool mightHaveRockfall = coarseMaxRockfall > 0.14f;
        if (!mightHaveAlpine && !mightHaveRockfall)
            return;

        int expectedSurfLen = ((cellSpanM / lodStepM) + 1) * ((cellSpanM / lodStepM) + 1);
        bool hasCachedSurfs = cachedSurfaces != null && cachedSurfaces.Length == expectedSurfLen;
        var heights = new float[gridSide * gridSide];
        var surfaces = new byte[gridSide * gridSide];
        float minElev = float.PositiveInfinity;
        float maxElev = float.NegativeInfinity;
        for (int iz = 0; iz < gridSide; iz++)
        {
            Meter zm = Meter.Create(minZ + iz);
            int row = iz * gridSide;
            for (int ix = 0; ix < gridSide; ix++)
            {
                Meter xm = Meter.Create(minX + ix);
                float hVal = SampleCellGridTriangleHeight(cellGridHeights, lodStepM, ix, iz, custom1);
                heights[row + ix] = hVal;
                if (hVal < minElev)
                    minElev = hVal;
                if (hVal > maxElev)
                    maxElev = hVal;
                surfaces[row + ix] = hasCachedSurfs
                    ? SampleGridSurface(cachedSurfaces!, lodStepM, ix, iz)
                    : EncodeSurface(terrain.SurfaceAt(xm, zm));
            }
        }

        var cragCoverBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var monolithBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();

        if (lodStepM <= 2 && ToEffectiveAslM(terrain, maxElev) > 3150.0f)
        {
            AddAlpineBedrockOutcropRibs(
                cragCoverBuckets, null!, surfaces, heights,
                coord, minX, minZ, isHero: false, rockFootprints: monolithFootprints, treeFootprints: treeFootprints,
                monolithFootprints: monolithFootprints, terrain: terrain);
        }

        AddWoodlandRockfallPiles(
            terrain, monolithBuckets, lodStepM <= 2 ? cragCoverBuckets : null!, null!, null!, null!, null!, null!,
            surfaces, heights, coord, minX, minZ, isHero: false,
            rockFootprints: monolithFootprints, monolithFootprints: monolithFootprints,
            treeFootprints: treeFootprints);

        if (lodStepM <= 2)
        {
            AppendBuckets(
                outputBuckets, cragCoverBuckets,
                castShadow: true, visibilityRangeEndM: 216.0f, visibilityRangeEndMarginM: 24.0f,
                lodBias: 0.30f, lodCategory: BucketLodCategory.LargeBoulder);
        }

        AppendBuckets(
            outputBuckets, monolithBuckets,
            castShadow: lodStepM <= 2, visibilityRangeEndM: 270.0f, visibilityRangeEndMarginM: 32.0f,
            lodBias: lodStepM <= 2 ? 0.45f : 0.18f, lodCategory: BucketLodCategory.LargeBoulder);
    }

    private const float MidRangeShrubReferenceLai = 1.0f; // [D] shrub-guild LAI at which mid-range shrub clusters are fully accepted

    private void PopulateMidRangeUnderstory(
        TerrainField terrain, CellCoord coord, float[] cellGridHeights, byte[] cachedSurfaces, int lodStepM,
        double minX, double minZ, List<PreparedBucket> outputBuckets,
        List<(float X, float Z, float Radius)> rockFootprints = null!, float[] custom1 = null!)
    {
        if (_assets.FastShrubVariants.Length == 0 && _assets.ConiferSapling == null)
            return;

        const int coarseStepM = 6;
        const int coarseSide = (CellSpanM / coarseStepM) + 1; // 10
        int expectedSurfLen = ((CellSpanM / lodStepM) + 1) * ((CellSpanM / lodStepM) + 1);
        bool hasCachedSurfs = cachedSurfaces != null && cachedSurfaces.Length == expectedSurfLen;
        var heights = new float[coarseSide * coarseSide];
        var surfaces = new byte[coarseSide * coarseSide];

        for (int iz = 0; iz < coarseSide; iz++)
        {
            float lz = iz * coarseStepM;
            Meter zm = Meter.Create(minZ + lz);
            int row = iz * coarseSide;
            for (int ix = 0; ix < coarseSide; ix++)
            {
                float lx = ix * coarseStepM;
                Meter xm = Meter.Create(minX + lx);
                float hVal = SampleCellGridTriangleHeight(cellGridHeights, lodStepM, lx, lz, custom1);
                heights[row + ix] = hVal;
                surfaces[row + ix] = hasCachedSurfs
                    ? SampleGridSurface(cachedSurfaces!, lodStepM, lx, lz)
                    : EncodeSurface(terrain.SurfaceAt(xm, zm));
            }
        }

        EcoCellFeaturesView cellEco = terrain.GetCellFeatures(coord.CellX, coord.CellZ, materializeIfCompacted: false);
        // Shrub cluster acceptance follows the cell's woody-understory LAI (dry-upland + riparian shrub guilds), not elevation.
        float shrubLai = (float)(cellEco.GuildLai[PlantGuild.DryShrub].Index().ToDisplayDouble()
            + cellEco.GuildLai[PlantGuild.RiparianShrub].Index().ToDisplayDouble());
        float shrubAcceptance = Math.Clamp(shrubLai / MidRangeShrubReferenceLai, 0.0f, 1.0f);

        var buckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        uint seed = StableHash($"mid_understory_{coord.CellX}_{coord.CellZ}");
        var rng = new Random((int)seed);
        const int clusterCount = 180;

        for (int c = 0; c < clusterCount; c++)
        {
            float cx = 0.5f + (float)rng.NextDouble() * (CellSpanF - 1.0f);
            float cz = 0.5f + (float)rng.NextDouble() * (CellSpanF - 1.0f);
            byte surf = SampleCoarseSurface(surfaces, cx, cz);
            if (surf != SurfDirt && surf != SurfGrass)
                continue;

            if (rng.NextDouble() >= shrubAcceptance)
                continue;

            float wx = (float)minX + cx;
            float wz = (float)minZ + cz;
            float thicketField = Math.Clamp(
                0.48f
                + 0.34f * MathF.Sin(wx * 0.095f + wz * 0.065f)
                + 0.22f * MathF.Cos(wx * 0.21f - wz * 0.17f),
                0.0f, 1.0f);
            bool inThicket = thicketField > 0.50f;

            if (inThicket)
            {
                int bushes = 1 + (rng.NextDouble() < 0.45 ? 1 : 0);
                for (int i = 0; i < bushes; i++)
                {
                    float px = cx;
                    float pz = cz;
                    if (i > 0)
                    {
                        float ang = (float)(rng.NextDouble() * MathF.Tau);
                        float r = 0.45f + (float)rng.NextDouble() * 1.15f;
                        px = Math.Clamp(cx + MathF.Cos(ang) * r, 0.2f, CellSpanF - 0.2f);
                        pz = Math.Clamp(cz + MathF.Sin(ang) * r, 0.2f, CellSpanF - 0.2f);
                        byte ps = SampleCoarseSurface(surfaces, px, pz);
                        if (ps != SurfDirt && ps != SurfGrass)
                            continue;
                    }
                    AddMidRangeShrub(terrain, minX, minZ, buckets, heights, cellGridHeights, lodStepM, px, pz, rng, 0.48f, 0.92f, xzSpread: 1.25f, rockFootprints: rockFootprints, custom1: custom1);
                }
            }
            else
            {
                double roll = rng.NextDouble();
                if (roll < 0.48)
                    AddMidRangeShrub(terrain, minX, minZ, buckets, heights, cellGridHeights, lodStepM, cx, cz, rng, 0.40f, 0.82f, xzSpread: 1.20f, rockFootprints: rockFootprints, custom1: custom1);
            }
        }

        AppendBuckets(
            outputBuckets, buckets,
            castShadow: false, visibilityRangeEndM: 162.0f, visibilityRangeEndMarginM: 12.0f,
            lodBias: 1.0f, lodCategory: BucketLodCategory.PlantAndGrass);
    }

    private void AddMidRangeShrub(
        TerrainField terrain, double minX, double minZ,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float[] cellGridHeights, int lodStepM,
        float lx, float lz, Random rng, float minHeightM, float maxHeightM, float xzSpread,
        List<(float X, float Z, float Radius)> rockFootprints = null!, float[] custom1 = null!)
    {
        if (_assets.FastShrubVariants.Length == 0)
            return;
        if (IsInsideRockFootprint(rockFootprints, lx, lz, 0.68f))
            return;
        if (terrain != null && !terrain.IsClearOfFluvialChannel(Meter.Create(minX + lx), Meter.Create(minZ + lz), Meter.Create(0.6)))
            return;

        float y = SampleCellGridTriangleHeight(cellGridHeights, lodStepM, lx, lz, custom1);
        Vector3 normal = SampleCoarseNormal(heights, lx, lz);
        float yaw = (float)(rng.NextDouble() * MathF.Tau);
        AddShrubTransform(buckets, _assets.FastShrubVariants, y, normal, lx, lz, yaw, rng, minHeightM, maxHeightM, xzSpread, splitSubCells: false);
    }

    private void AddMidRangeSapling(
        TerrainField terrain, double minX, double minZ,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float[] cellGridHeights, int lodStepM,
        float lx, float lz, Random rng, float minHeightM, float maxHeightM,
        List<(float X, float Z, float Radius)> rockFootprints = null!, float[] custom1 = null!)
    {
        AddSaplingCoverCore(
            buckets, lx, lz,
            sampleYaw: true, fixedYaw: 0f,
            rng, minHeightM, maxHeightM,
            rockFootprints, treeFootprints: null!,
            sampleHeight: (x, z) => SampleCellGridTriangleHeight(cellGridHeights, lodStepM, x, z, custom1),
            sampleSlope: (float x, float z, out float dx, out float dz) => SampleCoarseSlope(heights, x, z, out dx, out dz),
            splitSubCells: false,
            terrain: terrain, minX: minX, minZ: minZ);
    }

    private static byte SampleCoarseSurface(byte[] surfaces, float lx, float lz)
        => SampleGridSurface(surfaces, stepM: 6, lx, lz);

    private static float SampleCoarseHeight(float[] heights, float lx, float lz)
    {
        const int coarseCells = CellSpanM / 6; // 9
        const int coarseSide = coarseCells + 1; // 10
        float gx = Math.Clamp(lx / 6.0f, 0f, (float)coarseCells);
        float gz = Math.Clamp(lz / 6.0f, 0f, (float)coarseCells);
        int ix = Math.Min(coarseCells - 1, (int)gx);
        int iz = Math.Min(coarseCells - 1, (int)gz);
        float fx = gx - ix;
        float fz = gz - iz;
        int row0 = iz * coarseSide + ix;
        int row1 = row0 + coarseSide;
        float h0 = heights[row0] + (heights[row0 + 1] - heights[row0]) * fx;
        float h1 = heights[row1] + (heights[row1 + 1] - heights[row1]) * fx;
        return h0 + (h1 - h0) * fz;
    }

    private static void SampleCoarseSlope(float[] heights, float lx, float lz, out float dhdx, out float dhdz)
        => SampleStridedSlope(heights, fdStep: 2.0f, coarseBilinear: true, lx, lz, out dhdx, out dhdz);

    private static Vector3 SampleCoarseNormal(float[] heights, float lx, float lz)
    {
        SampleCoarseSlope(heights, lx, lz, out float dhdx, out float dhdz);
        return SlopeToNormal(dhdx, dhdz);
    }

    private static float SampleRockfallField(float wx, float wz)
    {
        float o0 = RockfallValueNoise(wx * 0.0105f + 13.7f, wz * 0.0105f - 8.4f, 4129);
        float o1 = RockfallValueNoise(wx * 0.0215f - 5.3f, wz * 0.0215f + 19.1f, 9277);
        return o0 * 0.68f + o1 * 0.32f;
    }

    private static float RockfallValueNoise(float x, float z, int seed)
    {
        int x0 = (int)MathF.Floor(x);
        int z0 = (int)MathF.Floor(z);
        float fx = x - x0;
        float fz = z - z0;
        float u = fx * fx * (3.0f - 2.0f * fx);
        float v = fz * fz * (3.0f - 2.0f * fz);
        float v00 = RockfallHash01(x0, z0, seed);
        float v10 = RockfallHash01(x0 + 1, z0, seed);
        float v01 = RockfallHash01(x0, z0 + 1, seed);
        float v11 = RockfallHash01(x0 + 1, z0 + 1, seed);
        float nx0 = v00 + (v10 - v00) * u;
        float nx1 = v01 + (v11 - v01) * u;
        return nx0 + (nx1 - nx0) * v;
    }

    private static float RockfallHash01(int x, int z, int seed)
    {
        unchecked
        {
            uint h = (uint)x * 0x9E3779B1u ^ (uint)z * 0x85EBCA77u ^ (uint)seed * 0xC2B2AE3Du;
            h ^= h >> 16;
            h *= 0x7FEB352Du;
            h ^= h >> 15;
            h *= 0x846CA68Bu;
            h ^= h >> 16;
            return (h & 0x00FFFFFFu) * (1.0f / 16777216.0f);
        }
    }

    private static bool IsPointWaterOrRoadBlocked(
        TerrainField terrain, double px, double pz,
        byte[] cachedSurfaces = null!, double minX = 0.0, double minZ = 0.0)
    {
        Meter xm = Meter.Create(px);
        Meter zm = Meter.Create(pz);
        if (terrain.IsTrailAt(xm, zm))
            return true;
        if (cachedSurfaces != null)
        {
            float lx = (float)(px - minX);
            float lz = (float)(pz - minZ);
            if (lx >= 0f && lx <= CellSpanF && lz >= 0f && lz <= CellSpanF)
            {
                byte cs = SampleCachedSurface(cachedSurfaces, lx, lz);
                if (cs == SurfRoad || cs == SurfMud)
                    return true;
                WaterSample wsIn = terrain.WaterAt(xm, zm);
                return wsIn.IsSubmerged
                    || wsIn.WetnessFrac.ToDisplayDouble() > 0.18
                    || wsIn.BedCarveMeters.Meters().ToDisplayDouble() > 0.12;
            }
        }
        string surf = terrain.SurfaceAt(xm, zm);
        if (surf == "road" || surf == "mud")
            return true;
        WaterSample ws = terrain.WaterAt(xm, zm);
        return ws.IsSubmerged
            || ws.WetnessFrac.ToDisplayDouble() > 0.18
            || ws.BedCarveMeters.Meters().ToDisplayDouble() > 0.12;
    }

    private static bool IsFootprintClearOfWaterAndRoad(
        TerrainField terrain, double wx, double wz, float radiusM,
        byte[] cachedSurfaces = null!, double minX = 0.0, double minZ = 0.0)
    {
        if (IsPointWaterOrRoadBlocked(terrain, wx, wz, cachedSurfaces, minX, minZ))
            return false;

        float innerR = radiusM * 0.5f;
        if (innerR > 0.25f)
        {
            const int innerAngles = 12;
            for (int i = 0; i < innerAngles; i++)
            {
                float ang = i * (MathF.Tau / innerAngles);
                if (IsPointWaterOrRoadBlocked(terrain, wx + MathF.Cos(ang) * innerR, wz + MathF.Sin(ang) * innerR, cachedSurfaces, minX, minZ))
                    return false;
            }
        }

        if (radiusM > 0.25f)
        {
            const int midAngles = 16;
            for (int i = 0; i < midAngles; i++)
            {
                float ang = i * (MathF.Tau / midAngles);
                if (IsPointWaterOrRoadBlocked(terrain, wx + MathF.Cos(ang) * radiusM, wz + MathF.Sin(ang) * radiusM, cachedSurfaces, minX, minZ))
                    return false;
            }
        }

        float outerR = radiusM + 1.8f;
        const int outerAngles = 16;
        for (int i = 0; i < outerAngles; i++)
        {
            float ang = i * (MathF.Tau / outerAngles);
            if (IsPointWaterOrRoadBlocked(terrain, wx + MathF.Cos(ang) * outerR, wz + MathF.Sin(ang) * outerR, cachedSurfaces, minX, minZ))
                return false;
        }

        return true;
    }

    private static bool IsNearSubmergedWater(TerrainField terrain, double wx, double wz, float radiusM)
    {
        if (terrain.WaterAt(Meter.Create(wx), Meter.Create(wz)).IsSubmerged)
            return true;
        const int angles = 8;
        for (int i = 0; i < angles; i++)
        {
            float ang = i * (MathF.Tau / angles);
            if (terrain.WaterAt(Meter.Create(wx + MathF.Cos(ang) * radiusM), Meter.Create(wz + MathF.Sin(ang) * radiusM)).IsSubmerged)
                return true;
        }
        return false;
    }

    private void AddWoodlandRockfallPiles(
        TerrainField terrain,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> monolithBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> cragBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> largeScreeBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> screeBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> shrubBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> coverBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> woodBuckets,
        byte[] surfaces, float[] heights, CellCoord coord, double minX, double minZ, bool isHero,
        List<(float X, float Z, float Radius)> rockFootprints = null!,
        List<(float X, float Z, float Radius)> monolithFootprints = null!,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> grassBuckets = null!,
        float[] coniferShade = null!,
        List<(float X, float Z, float Radius)> treeFootprints = null!, float[] custom1 = null!,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Color>> grassColorBuckets = null!,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Color>> coverColorBuckets = null!,
        float cellGrassProd = 1.0f, float ecoCanopyTrans = 0.7f, float ecoGrassCuring = 0.25f,
        WaterSample[] waterSamples = null!, bool cellHasAnyWater = false)
    {
        uint cellSeed = StableHash($"woodland_rockfall_{coord.CellX}_{coord.CellZ}");
        var cellRng = new Random((int)cellSeed);
        int maxCenters = 2 + cellRng.Next(3);
        const float minSpacingSq = 15.0f * 15.0f;
        const int candidateCount = 56;

        var placed = new List<(float X, float Z)>(maxCenters);

        for (int i = 0; i < candidateCount && placed.Count < maxCenters; i++)
        {
            float cx = 5.5f + (float)cellRng.NextDouble() * (CellSpanF - 11.0f);
            float cz = 5.5f + (float)cellRng.NextDouble() * (CellSpanF - 11.0f);
            uint siteSeed = StableHash($"rockfall_pile_{coord.CellX}_{coord.CellZ}_{i}");
            var siteRng = new Random((int)siteSeed);

            float y = SampleCachedHeight(heights, cx, cz, custom1: custom1);
            if (ToEffectiveAslM(terrain, y) >= 4100.0f)
                continue;

            byte surf = SampleCachedSurface(surfaces, cx, cz);
            if (surf == SurfRoad || surf == SurfSnow || surf == SurfMud)
                continue;

            float wx = (float)minX + cx;
            float wz = (float)minZ + cz;
            if (SampleRockfallField(wx, wz) <= 0.20f)
                continue;

            bool tooClose = false;
            for (int p = 0; p < placed.Count; p++)
            {
                float dx = cx - placed[p].X;
                float dz = cz - placed[p].Z;
                if (dx * dx + dz * dz < minSpacingSq)
                {
                    tooClose = true;
                    break;
                }
            }
            if (tooClose)
                continue;

            // Gigantic Colorado glacial erratics & rockfall monoliths (up on mountains AND rolled into valley floors!):
            // ~18% colossal landmark monoliths (20-28m span, 14-20m tall),
            // ~42% house-sized (14-22m span, 10-15.5m tall),
            // ~40% bus-sized (9.5-14.5m span, 6.5-10.0m tall).
            double sizeTier = siteRng.NextDouble();
            float primarySpan;
            float primaryHeight;
            if (sizeTier < 0.18)
            {
                primarySpan = 20.0f + (float)siteRng.NextDouble() * 8.0f;
                primaryHeight = 14.0f + (float)siteRng.NextDouble() * 6.0f;
            }
            else if (sizeTier < 0.60)
            {
                primarySpan = 14.0f + (float)siteRng.NextDouble() * 8.0f;
                primaryHeight = 10.0f + (float)siteRng.NextDouble() * 5.5f;
            }
            else
            {
                primarySpan = 9.5f + (float)siteRng.NextDouble() * 5.0f;
                primaryHeight = 6.5f + (float)siteRng.NextDouble() * 3.5f;
            }

            if (!IsFootprintClearOfWaterAndRoad(terrain, minX + cx, minZ + cz, primarySpan * 0.55f + 2.0f, surfaces, minX, minZ))
                continue;

            // ~68% of giant clusters have 2-3 huge boulders that rolled down and collided/wedged against each other!
            int monolithCount = 1 + (siteRng.NextDouble() < 0.68 ? (siteRng.NextDouble() < 0.38 ? 2 : 1) : 0);
            float collideBaseAng = (float)(siteRng.NextDouble() * MathF.Tau);
            bool primaryRejectedByTree = false;
            for (int m = 0; m < monolithCount; m++)
            {
                float targetSpan;
                float targetHeight;
                float mx = cx;
                float mz = cz;
                if (m == 0)
                {
                    targetSpan = primarySpan;
                    targetHeight = primaryHeight;
                }
                else
                {
                    // Second/third boulder wedged tightly against the primary boulder where they stopped each other
                    float frac = m == 1 ? (0.55f + (float)siteRng.NextDouble() * 0.30f) : (0.38f + (float)siteRng.NextDouble() * 0.24f);
                    targetSpan = MathF.Max(5.5f, primarySpan * frac);
                    targetHeight = MathF.Max(4.2f, primaryHeight * frac);
                    float mAng = collideBaseAng + (m == 2 ? (1.15f + (float)siteRng.NextDouble() * 0.9f) : 0f);
                    float mDist = 0.42f * (primarySpan + targetSpan) * (0.82f + (float)siteRng.NextDouble() * 0.20f);
                    mx = Math.Clamp(cx + MathF.Cos(mAng) * mDist, 3.0f, CellSpanF - 3.0f);
                    mz = Math.Clamp(cz + MathF.Sin(mAng) * mDist, 3.0f, CellSpanF - 3.0f);
                    byte ms = SampleCachedSurface(surfaces, mx, mz);
                    if (ms == SurfRoad || ms == SurfSnow || ms == SurfMud)
                        continue;
                    if (!IsFootprintClearOfWaterAndRoad(terrain, minX + mx, minZ + mz, targetSpan * 0.55f + 2.0f, surfaces, minX, minZ))
                        continue;
                }

                WildernessAssets.MeshAsset rock = PickAlpineOutcropAsset(siteRng);
                if (rock == null)
                {
                    if (m == 0) { primaryRejectedByTree = true; break; }
                    continue;
                }

                float scaleXZ = targetSpan / MathF.Max(0.05f, rock.NativeSpanM);
                SampleCachedSlope(heights, mx, mz, out float rdhdx, out float rdhdz, custom1: custom1);
                float rSlope = MathF.Sqrt(rdhdx * rdhdx + rdhdz * rdhdz);
                float scaleY = targetHeight / MathF.Max(0.05f, rock.NativeHeightM);
                scaleY = MathF.Min(scaleY, scaleXZ * 1.15f);
                float worldH = scaleY * rock.NativeHeightM;
                float exactRockOuterR = MathF.Max(scaleXZ * rock.NativeMaxHorizRadiusM, scaleXZ * rock.NativeSpanM * 0.55f)
                    + rSlope * worldH * 0.22f;
                if (IsOverlappingTreeFootprint(treeFootprints, mx, mz, exactRockOuterR, RockTreeSafetyMarginM))
                {
                    if (m == 0) { primaryRejectedByTree = true; break; }
                    continue;
                }
                if (m == 0)
                    placed.Add((cx, cz));

                float my = SampleCachedHeight(heights, mx, mz, custom1: custom1);
                Vector3 normal = new Vector3(-rdhdx, 1.0f, -rdhdz).Normalized();
                // Ground cleanly without burying the towering monolith: 36-44% base embed + downhill slope drop
                const float upBlend = 0.22f;
                Vector3 up = Vector3.Up.Lerp(normal, upBlend).Normalized();
                float yaw = (float)(siteRng.NextDouble() * MathF.Tau);
                float embedFrac = 0.36f + (float)siteRng.NextDouble() * 0.08f;
                float slopeSink = MathF.Max(
                    rSlope * 0.62f * (targetSpan * 0.50f),
                    ComputeMinRockSlopeSinkM(rSlope, targetSpan, scaleXZ, rock.NativeMaxHorizRadiusM, upBlend));

                Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scaleXZ, scaleY, scaleXZ));
                AddCellAssetToBuckets(
                    monolithBuckets, mx, mz, rock,
                    new Transform3D(basis, new Vector3(mx, my - embedFrac * worldH - slopeSink, mz)),
                    splitSubCells: isHero);
                rockFootprints?.Add((mx, mz, exactRockOuterR));
                if (monolithFootprints != null && !ReferenceEquals(monolithFootprints, rockFootprints))
                    monolithFootprints.Add((mx, mz, exactRockOuterR));
            }
            if (primaryRejectedByTree)
                continue;

            // Ring of medium-large companion boulders (2.2-6.2m) piled & scattered around the giant monoliths
            int companionCount = cragBuckets != null ? (6 + siteRng.Next(5)) : 0;
            float compMinR = MathF.Max(4.2f, primarySpan * 0.42f);
            float compMaxR = MathF.Max(11.5f, primarySpan * 0.90f + 4.5f);
            for (int c = 0; c < companionCount; c++)
            {
                var compRng = new Random(siteRng.Next());
                if (!TryPickClusterPoint(surfaces, cx, cz, compMinR, compMaxR, compRng, out float px, out float pz))
                    continue;
                if (!IsFootprintClearOfWaterAndRoad(terrain, minX + px, minZ + pz, 3.0f, surfaces, minX, minZ))
                    continue;
                float cyaw = (float)(compRng.NextDouble() * MathF.Tau);
                AddRockOutcropCover(
                    cragBuckets!, heights, px, pz, cyaw, compRng,
                    minSpanM: 2.2f, maxSpanM: 6.2f, sinkFrac: 0.44f, splitSubCells: isHero,
                    screeBuckets: isHero ? screeBuckets : null!,
                    largeScreeBuckets: isHero ? largeScreeBuckets : null!,
                    surfaces: surfaces,
                    rockFootprints: rockFootprints,
                    treeFootprints: treeFootprints, custom1: custom1,
                    monolithFootprints: monolithFootprints);
            }

            if (isHero)
            {
                // Generous multi-size skirt of spalled boulders, cobbles & angular rocks of every size around the pile
                int talusCount = 22 + siteRng.Next(12);
                float talusMinR = MathF.Max(3.6f, primarySpan * 0.38f);
                float talusMaxR = MathF.Max(15.0f, primarySpan * 1.15f + 5.5f);
                for (int t = 0; t < talusCount; t++)
                {
                    if (!TryPickClusterPoint(surfaces, cx, cz, talusMinR, talusMaxR, siteRng, out float tx, out float tz))
                        continue;
                    float tyaw = (float)(siteRng.NextDouble() * MathF.Tau);
                    double sizeRoll = siteRng.NextDouble();
                    if (largeScreeBuckets != null && sizeRoll < 0.52)
                        AddScreeRockCover(largeScreeBuckets, heights, tx, tz, tyaw, siteRng, 0.70f, 1.85f, sinkFrac: 0.46f, treeFootprints: treeFootprints, custom1: custom1);
                    else if (screeBuckets != null)
                        AddScreeRockCover(screeBuckets, heights, tx, tz, tyaw, siteRng, 0.24f, 0.78f, sinkFrac: 0.48f, treeFootprints: treeFootprints, custom1: custom1);
                }

                int collarCount = 12 + siteRng.Next(8);
                for (int b = 0; b < collarCount; b++)
                {
                    if (!TryPickCollarPoint(surfaces, cx, cz, compMinR, compMaxR, siteRng, out float bx, out float bz))
                        continue;
                    float byaw = (float)(siteRng.NextDouble() * MathF.Tau);
                    double roll = siteRng.NextDouble();
                    if (shrubBuckets != null && roll < 0.30 && !IsInsideRockFootprint(rockFootprints, bx, bz, 0.68f))
                    {
                        AddShrubCover(shrubBuckets, heights, bx, bz, byaw, siteRng,
                            minHeightM: 0.42f, maxHeightM: 0.88f, fastOnly: false, xzSpread: 1.22f, custom1: custom1,
                            terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                    }
                    else if (coverBuckets != null && roll < 0.75)
                    {
                        AddUndergrowthCover(coverBuckets, heights, bx, bz, byaw, siteRng, 0.14f, 0.32f,
                            rockFootprints: rockFootprints, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                    }
                    else if (woodBuckets != null || coverBuckets != null)
                    {
                        AddDryBranchCover(woodBuckets ?? coverBuckets!, heights, bx, bz, byaw, siteRng, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                    }
                }

                // Soften the boulder-to-grass base seam with tall hugging meadow grass tufts around the exact rock perimeter
                if (grassBuckets != null)
                {
                    int seamTufts = 16 + siteRng.Next(9);
                    float seamMinR = MathF.Max(2.2f, primarySpan * 0.42f);
                    float seamMaxR = MathF.Max(4.5f, primarySpan * 0.66f);
                    for (int g = 0; g < seamTufts; g++)
                    {
                        if (!TryPickCollarPoint(surfaces, cx, cz, seamMinR, seamMaxR, siteRng, out float gx, out float gz))
                            continue;
                        byte gs = SampleCachedSurface(surfaces, gx, gz);
                        if (gs != SurfGrass && gs != SurfDirt)
                            continue;
                        if (coniferShade != null && SampleCachedHeight(coniferShade, gx, gz) >= 0.26f)
                            continue;
                        float gyaw = (float)(siteRng.NextDouble() * MathF.Tau);
                        AddGrassTuftCover(grassBuckets, heights, gx, gz, gyaw, siteRng,
                            minHeightM: 0.28f, maxHeightM: 0.58f, xzSpread: 1.65f, normalTilt: 0.45f, custom1: custom1,
                            terrain: terrain, minX: minX, minZ: minZ, colorBuckets: grassColorBuckets ?? coverColorBuckets,
                            coniferShade: coniferShade, cellGrassProd: cellGrassProd,
                            ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring,
                            waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                    }
                }
            }
        }
    }

    private void AddAlpineBedrockOutcropRibs(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> cragBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> screeBuckets,
        byte[] surfaces, float[] heights, CellCoord coord, double minX, double minZ, bool isHero,
        List<(float X, float Z, float Radius)> rockFootprints = null!,
        List<(float X, float Z, float Radius)> treeFootprints = null!,
        List<(float X, float Z, float Radius)> monolithFootprints = null!, float[] custom1 = null!,
        TerrainField terrain = null!)
    {
        uint outcropSeed = StableHash($"alpine_outcrop_{coord.CellX}_{coord.CellZ}");
        var outcropRng = new Random((int)outcropSeed);
        int maxOutcrops = isHero ? 12 + outcropRng.Next(9) : 5 + outcropRng.Next(5);
        const float minWidthM = 3.8f;
        const float maxWidthM = 8.5f;
        const float minHeightM = 2.2f;
        const float maxHeightM = 4.8f;
        const float minSpacingSq = 5.5f * 5.5f;
        const int candidateCount = 90;

        var placed = new List<(float X, float Z)>(maxOutcrops);

        for (int i = 0; i < candidateCount && placed.Count < maxOutcrops; i++)
        {
            float lx = 0.5f + (float)outcropRng.NextDouble() * (CellSpanF - 1.0f);
            float lz = 0.5f + (float)outcropRng.NextDouble() * (CellSpanF - 1.0f);
            uint siteSeed = StableHash($"alpine_rib_{coord.CellX}_{coord.CellZ}_{i}");
            var ribRng = new Random((int)siteSeed);

            byte surf = SampleCachedSurface(surfaces, lx, lz);
            float y = SampleCachedHeight(heights, lx, lz, custom1: custom1);
            float yAsl = ToEffectiveAslM(terrain, y);
            SampleCachedSlope(heights, lx, lz, out float dhdx, out float dhdz, custom1: custom1);
            float slope = MathF.Sqrt(dhdx * dhdx + dhdz * dhdz);

            bool surfaceMatch = surf == SurfRock || (surf == SurfGravel && yAsl >= 3150.0f && slope >= 0.16f);
            if (!surfaceMatch)
                continue;

            float wx = (float)minX + lx;
            float wz = (float)minZ + lz;
            float talusField = Math.Clamp(
                0.48f
                + 0.32f * MathF.Sin(wx * 0.075f + wz * 0.055f)
                + 0.22f * MathF.Cos(wx * 0.19f - wz * 0.16f),
                0.0f, 1.0f);

            bool steepFace = slope >= 0.24f;
            bool ridgeShoulder = yAsl >= 3300.0f && talusField > 0.42f;
            if (!steepFace && !ridgeShoulder)
                continue;

            bool tooClose = false;
            for (int p = 0; p < placed.Count; p++)
            {
                float dx = lx - placed[p].X;
                float dz = lz - placed[p].Z;
                if (dx * dx + dz * dz < minSpacingSq)
                {
                    tooClose = true;
                    break;
                }
            }
            if (tooClose)
                continue;

            WildernessAssets.MeshAsset rock = PickAlpineOutcropAsset(ribRng);
            if (rock == null)
                continue;

            Vector3 normal = new Vector3(-dhdx, 1.0f, -dhdz).Normalized();
            Vector3 up = Vector3.Up.Lerp(normal, 0.45f).Normalized();

            // Contour strike vector (-dhdz, dhdx) aligns rib formation along geological strata.
            float strikeX = -dhdz;
            float strikeZ = dhdx;
            float strikeLenSq = strikeX * strikeX + strikeZ * strikeZ;
            float yaw;
            if (strikeLenSq > 1e-5f)
            {
                float baseYaw = rock.NativeSizeM.X >= rock.NativeSizeM.Z
                    ? MathF.Atan2(-strikeZ, strikeX)
                    : MathF.Atan2(strikeX, strikeZ);
                float flip = ribRng.NextDouble() < 0.5 ? MathF.PI : 0f;
                yaw = baseYaw + flip + ((float)ribRng.NextDouble() * 2.0f - 1.0f) * 0.32f;
            }
            else
            {
                yaw = (float)(ribRng.NextDouble() * MathF.Tau);
            }

            bool giantRib = ribRng.NextDouble() < 0.22;
            float targetSpan = giantRib
                ? 7.8f + (float)ribRng.NextDouble() * 4.6f
                : minWidthM + (float)ribRng.NextDouble() * (maxWidthM - minWidthM);
            float targetHeight = giantRib
                ? 4.8f + (float)ribRng.NextDouble() * 3.0f
                : minHeightM + (float)ribRng.NextDouble() * (maxHeightM - minHeightM);
            float scaleXZ = targetSpan / MathF.Max(0.05f, rock.NativeSpanM);
            float scaleY = targetHeight / MathF.Max(0.05f, rock.NativeHeightM);
            scaleY = MathF.Min(scaleY, scaleXZ * 1.22f);
            float worldH = scaleY * rock.NativeHeightM;
            float exactRockOuterR = MathF.Max(scaleXZ * rock.NativeMaxHorizRadiusM, scaleXZ * rock.NativeSpanM * 0.55f)
                + slope * worldH * 0.22f;
            if (IsOverlappingTreeFootprint(treeFootprints, lx, lz, exactRockOuterR, RockTreeSafetyMarginM))
                continue;
            float embedFrac = 0.48f + (float)ribRng.NextDouble() * 0.08f;
            float slopeSink = MathF.Max(
                slope * 0.46f * MathF.Max(worldH, targetSpan * 0.55f),
                ComputeMinRockSlopeSinkM(slope, targetSpan, scaleXZ, rock.NativeMaxHorizRadiusM, upBlend: 0.45f));
            float embeddedY = y - embedFrac * worldH - slopeSink;

            Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scaleXZ, scaleY, scaleXZ));
            AddCellAssetToBuckets(cragBuckets, lx, lz, rock, new Transform3D(basis, new Vector3(lx, embeddedY, lz)), splitSubCells: isHero);
            placed.Add((lx, lz));
            rockFootprints?.Add((lx, lz, exactRockOuterR));
            if (monolithFootprints != null && !ReferenceEquals(monolithFootprints, rockFootprints))
                monolithFootprints.Add((lx, lz, exactRockOuterR));

            if (isHero && screeBuckets != null)
            {
                var down = new Vector2(-dhdx, -dhdz);
                float downYaw = down.LengthSquared() > 1e-5f
                    ? MathF.Atan2(down.Y, down.X)
                    : (float)(ribRng.NextDouble() * MathF.Tau);
                int screeCount = 6 + ribRng.Next(5);
                for (int s = 0; s < screeCount; s++)
                {
                    float ang = downYaw + ((float)ribRng.NextDouble() * 2.0f - 1.0f) * 1.05f;
                    float dist = 0.42f * targetSpan + (float)ribRng.NextDouble() * 2.20f;
                    float px = Math.Clamp(lx + MathF.Cos(ang) * dist, 0.05f, CellSpanF - 0.05f);
                    float pz = Math.Clamp(lz + MathF.Sin(ang) * dist, 0.05f, CellSpanF - 0.05f);
                    byte ps = SampleCachedSurface(surfaces, px, pz);
                    if (ps == SurfRoad || ps == SurfSnow)
                        continue;
                    float syaw = (float)(ribRng.NextDouble() * MathF.Tau);
                    AddScreeRockCover(screeBuckets, heights, px, pz, syaw, ribRng, 0.25f, 0.95f, sinkFrac: 0.42f, treeFootprints: treeFootprints, custom1: custom1);
                }
            }
        }
    }

    private WildernessAssets.MeshAsset PickAlpineOutcropAsset(Random rng)
    {
        // Use ONLY high-detail craggy sculpted solid boulders for giant monoliths
        // (never smooth low-detail RockMoss01 or open-skirt RockMoss02!).
        if (_assets.Rock09 != null && rng.NextDouble() < 0.25)
            return _assets.Rock09;
        return _assets.Boulder01;
    }

    private void AddDownhillScreeApron(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> screeBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> largeScreeBuckets,
        byte[] surfaces, float[] heights, float fx, float fz, float dhdx, float dhdz, Random rng,
        List<(float X, float Z, float Radius)> treeFootprints = null!, float[] custom1 = null!)
    {
        var down = new Vector2(-dhdx, -dhdz);
        float downYaw = down.LengthSquared() > 1e-5f
            ? MathF.Atan2(down.Y, down.X)
            : (float)(rng.NextDouble() * MathF.Tau);

        int count = 14 + rng.Next(9);
        for (int i = 0; i < count; i++)
        {
            float ang;
            float r;
            if (i < count * 2 / 5)
            {
                // Tight collar ring around boulder base, gently biased downhill.
                ang = downYaw + ((float)rng.NextDouble() * 2.0f - 1.0f) * 2.15f;
                r = 0.60f + (float)rng.NextDouble() * 1.40f;
            }
            else
            {
                // Downhill talus apron fanning 1.0–4.6 m downslope.
                ang = downYaw + ((float)rng.NextDouble() * 2.0f - 1.0f) * 0.95f;
                r = 1.00f + (float)rng.NextDouble() * 3.60f;
            }

            float px = Math.Clamp(fx + MathF.Cos(ang) * r, 0.05f, CellSpanF - 0.05f);
            float pz = Math.Clamp(fz + MathF.Sin(ang) * r, 0.05f, CellSpanF - 0.05f);
            byte s = SampleCachedSurface(surfaces, px, pz);
            if (s == SurfRoad || s == SurfSnow)
                continue;

            float yaw = (float)(rng.NextDouble() * MathF.Tau);
            if (rng.NextDouble() < 0.35)
                AddScreeRockCover(largeScreeBuckets, heights, px, pz, yaw, rng, 0.35f, 1.35f, sinkFrac: 0.44f, treeFootprints: treeFootprints, custom1: custom1);
            else
                AddScreeRockCover(screeBuckets, heights, px, pz, yaw, rng, 0.14f, 0.50f, sinkFrac: 0.42f, treeFootprints: treeFootprints, custom1: custom1);
        }
    }

    private void AddWoodlandRockyPocket(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> cragBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> screeBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> largeScreeBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> coverBuckets,
        byte[] surfaces, float[] heights, float cx, float cz, Random rng,
        List<(float X, float Z, float Radius)> rockFootprints = null!,
        List<(float X, float Z, float Radius)> treeFootprints = null!, float[] custom1 = null!,
        TerrainField terrain = null!, double minX = 0.0, double minZ = 0.0,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Color>> coverColorBuckets = null!,
        float[] coniferShade = null!, float cellGrassProd = 1.0f, float ecoCanopyTrans = 0.7f, float ecoGrassCuring = 0.25f,
        WaterSample[] waterSamples = null!, bool cellHasAnyWater = false)
    {
        int rocks = 1 + rng.Next(2);
        for (int i = 0; i < rocks; i++)
        {
            float rx = cx;
            float rz = cz;
            if (i > 0 && !TryPickClusterPoint(surfaces, cx, cz, 0.45f, 1.30f, rng, out rx, out rz))
                continue;
            float ryaw = (float)(rng.NextDouble() * MathF.Tau);
            AddRockOutcropCover(cragBuckets, heights, rx, rz, ryaw, rng,
                minSpanM: 0.45f, maxSpanM: 1.35f, sinkFrac: 0.48f,
                screeBuckets: screeBuckets, largeScreeBuckets: largeScreeBuckets, surfaces: surfaces,
                rockFootprints: rockFootprints, treeFootprints: treeFootprints, custom1: custom1);
        }

        int hugging = 2 + rng.Next(3);
        for (int i = 0; i < hugging; i++)
        {
            if (!TryPickClusterPoint(surfaces, cx, cz, 0.40f, 1.25f, rng, out float px, out float pz))
                continue;
            float pyaw = (float)(rng.NextDouble() * MathF.Tau);
            double plantRoll = rng.NextDouble();
            if (plantRoll < 0.58)
                AddUndergrowthCover(coverBuckets, heights, px, pz, pyaw, rng, 0.14f, 0.32f,
                    rockFootprints: rockFootprints, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
            else
                AddGrassTuftCover(coverBuckets, heights, px, pz, pyaw, rng,
                    minHeightM: 0.28f, maxHeightM: 0.65f, xzSpread: 1.15f, normalTilt: 0.50f,
                    rockFootprints: rockFootprints, custom1: custom1,
                    terrain: terrain, minX: minX, minZ: minZ, colorBuckets: coverColorBuckets,
                    coniferShade: coniferShade, cellGrassProd: cellGrassProd,
                    ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring,
                    waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
        }
    }

    private static bool TryPickCollarPoint(
        byte[] surfaces, float cx, float cz, float minRadius, float maxRadius,
        Random rng, out float px, out float pz)
    {
        float ang = (float)(rng.NextDouble() * MathF.Tau);
        float r = minRadius + (float)rng.NextDouble() * (maxRadius - minRadius);
        px = Math.Clamp(cx + MathF.Cos(ang) * r, 0.05f, CellSpanF - 0.05f);
        pz = Math.Clamp(cz + MathF.Sin(ang) * r, 0.05f, CellSpanF - 0.05f);
        byte s = SampleCachedSurface(surfaces, px, pz);
        return s != SurfRoad && s != SurfSnow && s != SurfRock;
    }

    private void AddCollarPlant(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> coverBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> woodBuckets,
        float[] heights, float px, float pz, Random rng, bool includeBark,
        List<(float X, float Z, float Radius)> rockFootprints = null!, float[] custom1 = null!,
        TerrainField terrain = null!, double minX = 0.0, double minZ = 0.0,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Color>> coverColorBuckets = null!,
        float[] coniferShade = null!, float cellGrassProd = 1.0f, float ecoCanopyTrans = 0.7f, float ecoGrassCuring = 0.25f,
        WaterSample[] waterSamples = null!, bool cellHasAnyWater = false)
    {
        float yaw = (float)(rng.NextDouble() * MathF.Tau);
        double roll = rng.NextDouble();
        if (roll < 0.52)
        {
            AddUndergrowthCover(coverBuckets, heights, px, pz, yaw, rng, 0.14f, 0.32f,
                rockFootprints: rockFootprints, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
        }
        else if (roll < 0.82)
        {
            AddGrassTuftCover(coverBuckets, heights, px, pz, yaw, rng,
                minHeightM: 0.28f, maxHeightM: 0.68f, xzSpread: 1.15f, normalTilt: 0.50f,
                rockFootprints: rockFootprints, custom1: custom1,
                terrain: terrain, minX: minX, minZ: minZ, colorBuckets: coverColorBuckets,
                coniferShade: coniferShade, cellGrassProd: cellGrassProd,
                ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring,
                waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
        }
        else if (!includeBark || roll < 0.955)
        {
            AddDryBranchCover(woodBuckets, heights, px, pz, yaw, rng, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
        }
        else
        {
            AddBarkDebrisCover(coverBuckets, heights, px, pz, yaw, rng, custom1: custom1);
        }
    }

    private void AddThicketCluster(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> shrubBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> coverBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> woodBuckets,
        byte[] surfaces, float[] heights, float cx, float cz, Random rng,
        List<(float X, float Z, float Radius)> rockFootprints = null!,
        List<(float X, float Z, float Radius)> treeFootprints = null!, float[] custom1 = null!,
        TerrainField terrain = null!, double minX = 0.0, double minZ = 0.0,
        WaterSample[] waterSamples = null!, bool cellHasAnyWater = false)
    {
        int bushes = 2 + rng.Next(2);
        for (int i = 0; i < bushes; i++)
        {
            if (!TryPickClusterPoint(surfaces, cx, cz, 0.0f, 1.15f, rng, out float px, out float pz))
                continue;
            if (IsInsideRockFootprint(rockFootprints, px, pz, 0.68f))
                continue;
            float yaw = (float)(rng.NextDouble() * MathF.Tau);
            float xzSpread = 1.15f + 0.20f * (float)rng.NextDouble();
            AddShrubCover(shrubBuckets, heights, px, pz, yaw, rng,
                minHeightM: 0.38f, maxHeightM: 0.85f, fastOnly: false, xzSpread: xzSpread, custom1: custom1,
                terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
        }

        int underPlants = 3 + rng.Next(3);
        for (int i = 0; i < underPlants; i++)
        {
            if (!TryPickClusterPoint(surfaces, cx, cz, 0.15f, 1.25f, rng, out float px, out float pz))
                continue;
            float yaw = (float)(rng.NextDouble() * MathF.Tau);
            AddUndergrowthCover(coverBuckets, heights, px, pz, yaw, rng, 0.14f, 0.32f,
                rockFootprints: rockFootprints, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
        }

        if (_assets.ConiferSapling != null && rng.NextDouble() < 0.30
            && TryPickClusterPoint(surfaces, cx, cz, 0.25f, 1.25f, rng, out float sx, out float sz))
        {
            float syaw = (float)(rng.NextDouble() * MathF.Tau);
            AddSaplingCover(shrubBuckets, heights, sx, sz, syaw, rng, minHeightM: 0.65f, maxHeightM: 1.85f,
                rockFootprints: rockFootprints, treeFootprints: treeFootprints, custom1: custom1,
                terrain: terrain, minX: minX, minZ: minZ);
        }

        if (TryPickClusterPoint(surfaces, cx, cz, 0.10f, 1.00f, rng, out float tx, out float tz))
        {
            float yaw = (float)(rng.NextDouble() * MathF.Tau);
            AddDryBranchCover(woodBuckets, heights, tx, tz, yaw, rng, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
        }
    }

    private static bool TryPickClusterPoint(
        byte[] surfaces, float cx, float cz, float minRadius, float maxRadius,
        Random rng, out float px, out float pz)
    {
        float ang = (float)(rng.NextDouble() * MathF.Tau);
        float r = minRadius + (float)rng.NextDouble() * (maxRadius - minRadius);
        px = Math.Clamp(cx + MathF.Cos(ang) * r, 0.05f, CellSpanF - 0.05f);
        pz = Math.Clamp(cz + MathF.Sin(ang) * r, 0.05f, CellSpanF - 0.05f);
        byte s = SampleCachedSurface(surfaces, px, pz);
        return s != SurfRoad && s != SurfSnow;
    }

    public bool IsCellLoadedNear(CellCoord coord)
        => _loaded.TryGetValue(coord, out LoadedCell cell) && cell.LodStepM <= 2;

    private static byte SampleGridSurface(byte[] surfaces, int stepM, float lx, float lz)
    {
        int cells = CellSpanM / stepM;
        float invStep = 1.0f / stepM;
        int ix = Math.Clamp((int)MathF.Round(lx * invStep), 0, cells);
        int iz = Math.Clamp((int)MathF.Round(lz * invStep), 0, cells);
        return surfaces[iz * (cells + 1) + ix];
    }

    private static byte SampleCachedSurface(byte[] surfaces, float lx, float lz)
        => SampleGridSurface(surfaces, stepM: 1, lx, lz);

    private static float SampleCachedHeight(float[] heights, float lx, float lz, float[] custom1 = null!)
        => SampleCellGridTriangleHeight(heights, 1, lx, lz, custom1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool ShouldFlipQuadDiagonalAD(float h00, float h10, float h01, float h11)
    {
        // Thalweg-aligned diagonal rule (slope-invariant discrete curvature): any planar slope gives
        // (h00 + h11) == (h10 + h01), so choosing the strictly lower diagonal sum aligns triangle edges
        // along concave stream bottoms while the 2 mm hysteresis avoids noisy diagonal creases on planar steep slopes.
        return (h00 + h11) < (h10 + h01) - 2e-3f;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float InterpolateQuadTriangleHeight(
        float h00, float h10, float h01, float h11, float fx, float fz)
    {
        if (ShouldFlipQuadDiagonalAD(h00, h10, h01, h11))
        {
            return fz <= fx
                ? h00 + fx * (h10 - h00) + fz * (h11 - h10)
                : h00 + fx * (h11 - h01) + fz * (h01 - h00);
        }
        if (fx + fz <= 1.0f)
            return h00 + fx * (h10 - h00) + fz * (h01 - h00);
        return h11 + (1.0f - fx) * (h01 - h11) + (1.0f - fz) * (h10 - h11);
    }

    private static float SampleCellGridTriangleHeight(float[] gridHeights, int stepM, float lx, float lz, float[] custom1 = null!)
    {
        int cells = Math.Max(1, CellSpanM / stepM);
        int vSide = cells + 1;
        return SampleGridTriangleHeight(gridHeights, vSide, 0f, stepM, lx, lz, custom1);
    }

    private static float SampleCellGridTriangleSlope(float[] gridHeights, int stepM, float lx, float lz, float[] custom1 = null!)
    {
        int cells = Math.Max(1, CellSpanM / stepM);
        int vSide = cells + 1;
        SampleGridTriangleHeightAndSlope(gridHeights, vSide, 0f, stepM, lx, lz, out float gx, out float gz, custom1);
        return MathF.Sqrt(gx * gx + gz * gz);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float SampleGridTriangleHeight(
        float[] grid, int vSide, float outerHalfM, float stepM, float lx, float lz, float[] custom1 = null!)
        => SampleGridTriangleHeightAndSlope(grid, vSide, outerHalfM, stepM, lx, lz, out _, out _, custom1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float SampleGridTriangleHeightAndSlope(
        float[] grid, int vSide, float outerHalfM, float stepM, float lx, float lz,
        out float dhdx, out float dhdz, float[] custom1 = null!)
    {
        float gx = (lx + outerHalfM) / stepM;
        float gz = (lz + outerHalfM) / stepM;
        int ix = Math.Clamp((int)MathF.Floor(gx), 0, vSide - 2);
        int iz = Math.Clamp((int)MathF.Floor(gz), 0, vSide - 2);
        float fx = Math.Clamp(gx - ix, 0f, 1f);
        float fz = Math.Clamp(gz - iz, 0f, 1f);
        int i00 = iz * vSide + ix;
        int i10 = i00 + 1;
        int i01 = i00 + vSide;
        int i11 = i01 + 1;
        float h00 = grid[i00];
        float h10 = grid[i10];
        float h01 = grid[i01];
        float h11 = grid[i11];
        float invStep = 1.0f / stepM;
        if (ShouldFlipQuadDiagonalAD(h00, h10, h01, h11))
        {
            if (fz <= fx)
            {
                dhdx = (h10 - h00) * invStep;
                dhdz = (h11 - h10) * invStep;
                return h00 + fx * (h10 - h00) + fz * (h11 - h10);
            }
            dhdx = (h11 - h01) * invStep;
            dhdz = (h01 - h00) * invStep;
            return h00 + fx * (h11 - h01) + fz * (h01 - h00);
        }
        if (fx + fz <= 1.0f)
        {
            dhdx = (h10 - h00) * invStep;
            dhdz = (h01 - h00) * invStep;
            return h00 + fx * (h10 - h00) + fz * (h01 - h00);
        }
        dhdx = (h11 - h01) * invStep;
        dhdz = (h11 - h10) * invStep;
        return h11 + (1.0f - fx) * (h01 - h11) + (1.0f - fz) * (h10 - h11);
    }

    private static void SampleStridedSlope(
        float[] heights, float fdStep, bool coarseBilinear, float lx, float lz,
        out float dhdx, out float dhdz, float[] custom1 = null!)
    {
        float x0 = MathF.Max(0f, lx - fdStep);
        float x1 = MathF.Min(CellSpanF, lx + fdStep);
        float z0 = MathF.Max(0f, lz - fdStep);
        float z1 = MathF.Min(CellSpanF, lz + fdStep);
        float hx1 = coarseBilinear ? SampleCoarseHeight(heights, x1, lz) : SampleCachedHeight(heights, x1, lz, custom1: custom1);
        float hx0 = coarseBilinear ? SampleCoarseHeight(heights, x0, lz) : SampleCachedHeight(heights, x0, lz, custom1: custom1);
        float hz1 = coarseBilinear ? SampleCoarseHeight(heights, lx, z1) : SampleCachedHeight(heights, lx, z1, custom1: custom1);
        float hz0 = coarseBilinear ? SampleCoarseHeight(heights, lx, z0) : SampleCachedHeight(heights, lx, z0, custom1: custom1);
        dhdx = (hx1 - hx0) / MathF.Max(0.1f, x1 - x0);
        dhdz = (hz1 - hz0) / MathF.Max(0.1f, z1 - z0);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector3 SlopeToNormal(float dhdx, float dhdz)
        => new Vector3(-dhdx, 1.0f, -dhdz).Normalized();

    private static void SampleCachedSlope(float[] heights, float lx, float lz, out float dhdx, out float dhdz, float[] custom1 = null!)
        => SampleStridedSlope(heights, fdStep: 0.85f, coarseBilinear: false, lx, lz, out dhdx, out dhdz, custom1: custom1);

    private static Vector3 SampleCachedNormal(float[] heights, float lx, float lz, float[] custom1 = null!)
    {
        SampleCachedSlope(heights, lx, lz, out float dhdx, out float dhdz, custom1: custom1);
        return SlopeToNormal(dhdx, dhdz);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float ToEffectiveAslM(TerrainField terrain, float localYM)
        => (float)(terrain != null ? terrain.ValleyDatumAslMeters.Meters().ToDisplayDouble() : 2400.0) + localYM;

    private WildernessAssets.MeshAsset PickConiferTreeAsset(
        float elevAslM, float h, float dead, uint hash, PlantGuild? ecoGuild = null, bool useLod2Foliage = false)
    {
        if (dead >= 1.0f)
            return _assets.DeadSnag;
        if (h < 6.5f && _assets.ConiferSapling != null && (hash & 1u) == 0u)
            return _assets.ConiferSapling;
        WildernessAssets.MeshAsset[] variants = (useLod2Foliage && _assets.ConiferTreeLod2Variants.Length == _assets.ConiferTreeVariants.Length)
            ? _assets.ConiferTreeLod2Variants
            : _assets.ConiferTreeVariants;
        if (variants.Length >= 3)
        {
            float specRoll = ((hash >> 2) & 0xFFu) / 255.0f;
            int variantIdx;
            if (ecoGuild == PlantGuild.SubalpineConifer)
                variantIdx = specRoll < 0.72f ? 1 : (specRoll < 0.90f ? 0 : 2);
            else if (ecoGuild == PlantGuild.MontanePine)
                variantIdx = specRoll < 0.58f ? 0 : (specRoll < 0.88f ? 2 : 1);
            else
                variantIdx = elevAslM < 3270.0f
                    ? (specRoll < 0.55f ? 1 : (specRoll < 0.92f ? 0 : 2))
                    : (specRoll < 0.50f ? 1 : (specRoll < 0.82f ? 0 : 2));
            return variants[variantIdx];
        }
        if (variants.Length >= 2)
        {
            float specRoll = ((hash >> 2) & 0xFFu) / 255.0f;
            if (ecoGuild == PlantGuild.SubalpineConifer)
                return variants[specRoll < 0.85f ? 0 : 1];
            if (ecoGuild == PlantGuild.MontanePine)
                return variants[specRoll < 0.85f ? 1 : 0];
            return variants[specRoll < 0.80f ? 0 : 1];
        }
        if (variants.Length == 1)
            return variants[0];
        return _assets.ConiferTree;
    }

    private WildernessAssets.MeshAsset PickDeciduousTreeAsset(uint hash, bool useLod2Foliage = false)
    {
        WildernessAssets.MeshAsset[] variants = (useLod2Foliage && _assets.DeciduousTreeLod2Variants.Length == _assets.DeciduousTreeVariants.Length)
            ? _assets.DeciduousTreeLod2Variants
            : _assets.DeciduousTreeVariants;
        if (variants.Length >= 2)
            return variants[(int)((hash >> 4) & 1u)];
        if (variants.Length == 1)
            return variants[0];
        return _assets.DeciduousTree;
    }

    private const float RockTreeSafetyMarginM = 0.60f;

    private float ComputeExactTreeTrunkOuterRadiusM(TerrainField terrain, WorldFeature f, float groundY)
    {
        float h = (float)f.HeightMeters.Meters().ToDisplayDouble();
        float dead = (float)f.DeadnessFrac.ToDisplayDouble();
        uint hash = StableHash(f.Id);
        bool isConifer = f.Kind == FeatureKind.ConiferTree;
        WildernessAssets.MeshAsset asset = isConifer
            ? PickConiferTreeAsset(ToEffectiveAslM(terrain, groundY), h, f.IsSnag ? 1.0f : dead, hash, f.EcoGuild)
            : PickDeciduousTreeAsset(hash);
        float guildCrownSpread = isConifer
            ? (f.EcoGuild == PlantGuild.MontanePine ? 1.08f : 1.0f)
            : 1.0f;
        float radialJitter = isConifer
            ? (0.85f + (hash & 0xFFu) / 255.0f * 0.30f) * guildCrownSpread
            : 0.85f + ((hash >> 8) & 0xFFu) / 255.0f * 0.30f;
        float aboveGroundH = MathF.Max(0.2f, asset.NativeHeightM - asset.RootPlungeM);
        float scaleXZ = (h / aboveGroundH) * radialJitter;
        return scaleXZ * asset.NativeTrunkBaseRadiusM;
    }

    private float EstimateBorderTreeTrunkOuterRadiusM(float heightM, bool isConifer)
    {
        float maxRatio = 0f;
        if (isConifer)
        {
            foreach (var v in _assets.ConiferTreeVariants)
                if (v != null) maxRatio = MathF.Max(maxRatio, v.NativeTrunkBaseRadiusM / MathF.Max(0.2f, v.NativeHeightM - v.RootPlungeM));
            if (_assets.ConiferTree != null)
                maxRatio = MathF.Max(maxRatio, _assets.ConiferTree.NativeTrunkBaseRadiusM / MathF.Max(0.2f, _assets.ConiferTree.NativeHeightM - _assets.ConiferTree.RootPlungeM));
            if (heightM < 6.5f && _assets.ConiferSapling != null)
                maxRatio = MathF.Max(maxRatio, _assets.ConiferSapling.NativeTrunkBaseRadiusM / MathF.Max(0.2f, _assets.ConiferSapling.NativeHeightM - _assets.ConiferSapling.RootPlungeM));
        }
        else
        {
            foreach (var v in _assets.DeciduousTreeVariants)
                if (v != null) maxRatio = MathF.Max(maxRatio, v.NativeTrunkBaseRadiusM / MathF.Max(0.2f, v.NativeHeightM - v.RootPlungeM));
            if (_assets.DeciduousTree != null)
                maxRatio = MathF.Max(maxRatio, _assets.DeciduousTree.NativeTrunkBaseRadiusM / MathF.Max(0.2f, _assets.DeciduousTree.NativeHeightM - _assets.DeciduousTree.RootPlungeM));
        }
        return heightM * maxRatio * 1.15f;
    }

    private float EstimateFeatureRockRadiusM(WorldFeature f, float heightM)
    {
        uint hash = StableHash(f.Id);
        if (f.Kind == FeatureKind.Boulder)
        {
            if (f.IsExhumedLagBoulder)
            {
                float exRadius = (float)f.RadiusMeters.Meters().ToDisplayDouble();
                if (exRadius > 0.01f)
                    return exRadius;
                return MathF.Max(0.05f, heightM * 0.95f);
            }
            WildernessAssets.MeshAsset rockAsset = _assets.BoulderVariants.Length > 0
                ? _assets.BoulderVariants[(int)(hash % (uint)_assets.BoulderVariants.Length)]
                : _assets.Boulder01;
            float targetH = MathF.Max(0.55f, heightM);
            float maxSpanScale = (targetH * 2.4f) / MathF.Max(0.05f, rockAsset.NativeSpanM);
            float scale = MathF.Min(targetH / MathF.Max(0.05f, rockAsset.NativeHeightM), maxSpanScale);
            float xzScale = scale * (0.90f + ((hash >> 4) & 0x1Fu) / 31.0f * 0.25f);
            return xzScale * rockAsset.NativeMaxHorizRadiusM;
        }
        if (f.Kind == FeatureKind.RockOverhang)
        {
            WildernessAssets.MeshAsset faceAsset = (_assets.GraniteOutcropVariants != null && _assets.GraniteOutcropVariants.Length > 0 && (hash & 1u) == 0u)
                ? _assets.GraniteOutcropVariants[0]
                : _assets.Boulder01;
            float targetH = MathF.Max(2.0f, heightM);
            float scale = targetH / MathF.Max(0.05f, faceAsset.NativeHeightM);
            float s = (float)f.ScaleFrac.ToDisplayDouble();
            float lean = (float)f.LeanFrac.ToDisplayDouble() * 0.55f;
            float totalTilt = Mathf.DegToRad(12f) + lean;
            float rx = scale * 1.08f * faceAsset.NativeMaxHorizRadiusM;
            float rz = scale * faceAsset.NativeMaxHorizRadiusM;
            float zShift = (-0.28f * targetH) * MathF.Sin(lean) + (-0.35f * s) * MathF.Cos(lean);
            float zExtent = rz * MathF.Abs(MathF.Cos(totalTilt)) + targetH * MathF.Abs(MathF.Sin(totalTilt)) + MathF.Abs(zShift);
            return MathF.Max(rx, zExtent);
        }
        return 0f;
    }

    private void AppendFeatureRockFootprints(
        WorldFeature[] featuresSnapshot,
        double minX,
        double minZ,
        List<(float X, float Z, float Radius)> rockFootprints,
        List<(float X, float Z, float Radius)> treeFootprints = null!)
    {
        foreach (WorldFeature f in featuresSnapshot)
        {
            if (f.Kind != FeatureKind.Boulder && f.Kind != FeatureKind.RockOverhang)
                continue;
            float fx = (float)(f.XMeters.Meters().ToDisplayDouble() - minX);
            float fz = (float)(f.ZMeters.Meters().ToDisplayDouble() - minZ);
            if (fx < -4.0f || fx > CellSpanF + 4.0f || fz < -4.0f || fz > CellSpanF + 4.0f)
                continue;
            float fh = (float)f.HeightMeters.Meters().ToDisplayDouble();
            if (f.Kind == FeatureKind.Boulder && f.IsExhumedLagBoulder && fh < 0.35f)
                continue;
            float rockRadius = EstimateFeatureRockRadiusM(f, fh);
            if (IsOverlappingTreeFootprint(treeFootprints, fx, fz, rockRadius, RockTreeSafetyMarginM))
                continue;
            rockFootprints.Add((fx, fz, rockRadius));
        }
    }

    private static bool IsOverlappingTreeFootprint(
        List<(float X, float Z, float Radius)> treeFootprints,
        float lx,
        float lz,
        float rockRadiusM,
        float marginM = 0f)
    {
        if (treeFootprints == null || treeFootprints.Count == 0)
            return false;
        for (int i = 0; i < treeFootprints.Count; i++)
        {
            var tf = treeFootprints[i];
            float r = rockRadiusM + tf.Radius + marginM;
            float dx = lx - tf.X;
            float dz = lz - tf.Z;
            if (dx * dx + dz * dz < r * r)
                return true;
        }
        return false;
    }

    private static bool IsInsideRockFootprint(
        List<(float X, float Z, float Radius)> rockFootprints,
        float lx,
        float lz,
        float radiusScale = 0.72f,
        float extraMarginM = 0.0f,
        float objectRadiusM = 0.0f)
    {
        if (rockFootprints == null)
            return false;
        for (int i = 0; i < rockFootprints.Count; i++)
        {
            var fp = rockFootprints[i];
            float r = fp.Radius * radiusScale + objectRadiusM + extraMarginM;
            if (r <= 0f) continue;
            float dx = lx - fp.X;
            float dz = lz - fp.Z;
            if (dx * dx + dz * dz < r * r)
                return true;
        }
        return false;
    }

    private static bool IsClearForHerbaceousGroundCover(
        TerrainField terrain, double minX, double minZ, float lx, float lz,
        float fluvialClearanceM = 0.35f, float[] custom1 = null!,
        WaterSample[] waterSamples = null!, bool cellHasAnyWater = false,
        bool allowRiparianBank = false)
    {
        if (waterSamples != null && !cellHasAnyWater)
            return true;

        if (waterSamples != null && waterSamples.Length == CellGridSide * CellGridSide)
        {
            int x0 = Math.Clamp((int)MathF.Floor(lx), 0, CellSpanM);
            int z0 = Math.Clamp((int)MathF.Floor(lz), 0, CellSpanM);
            int x1 = Math.Min(CellSpanM, x0 + 1);
            int z1 = Math.Min(CellSpanM, z0 + 1);
            int i00 = z0 * CellGridSide + x0;
            int i10 = z0 * CellGridSide + x1;
            int i01 = z1 * CellGridSide + x0;
            int i11 = z1 * CellGridSide + x1;

            ref readonly WaterSample w00 = ref waterSamples[i00];
            ref readonly WaterSample w10 = ref waterSamples[i10];
            ref readonly WaterSample w01 = ref waterSamples[i01];
            ref readonly WaterSample w11 = ref waterSamples[i11];

            bool sub00 = w00.IsSubmerged || w00.WaterDepthMeters > OpenWaterDepthThresholdMeters;
            bool sub10 = w10.IsSubmerged || w10.WaterDepthMeters > OpenWaterDepthThresholdMeters;
            bool sub01 = w01.IsSubmerged || w01.WaterDepthMeters > OpenWaterDepthThresholdMeters;
            bool sub11 = w11.IsSubmerged || w11.WaterDepthMeters > OpenWaterDepthThresholdMeters;
            if (sub00 && sub10 && sub01 && sub11)
                return false;

            bool anyWaterOrCarve = sub00 || sub10 || sub01 || sub11
                || (!allowRiparianBank
                    && (w00.WetnessFrac > OpenWaterWetnessThreshold || w10.WetnessFrac > OpenWaterWetnessThreshold
                        || w01.WetnessFrac > OpenWaterWetnessThreshold || w11.WetnessFrac > OpenWaterWetnessThreshold
                        || w00.BedCarveMeters > Meter.Create(0.02) || w10.BedCarveMeters > Meter.Create(0.02)
                        || w01.BedCarveMeters > Meter.Create(0.02) || w11.BedCarveMeters > Meter.Create(0.02)));

            if (!anyWaterOrCarve && custom1 != null && custom1.Length >= CellGridSide * CellGridSide * 4)
            {
                float d00 = custom1[i00 * 4];
                float d10 = custom1[i10 * 4];
                float d01 = custom1[i01 * 4];
                float d11 = custom1[i11 * 4];
                float minDistM = MathF.Min(MathF.Min(d00, d10), MathF.Min(d01, d11));
                float fastMargin = allowRiparianBank ? 0.5f : 2.5f;
                if (minDistM >= fluvialClearanceM + fastMargin)
                    return true;
            }
        }

        if (terrain == null)
            return true;
        Meter wxm = Meter.Create(minX + lx);
        Meter wzm = Meter.Create(minZ + lz);
        return allowRiparianBank
            ? terrain.IsClearForRiparianPlant(wxm, wzm, Meter.Create(fluvialClearanceM))
            : terrain.IsClearOfFluvialChannel(wxm, wzm, Meter.Create(fluvialClearanceM));
    }

    private static float SampleCachedWaterWetnessFrac(
        WaterSample[] waterSamples, bool cellHasAnyWater, float lx, float lz,
        TerrainField terrain, double minX, double minZ)
    {
        if (waterSamples != null)
        {
            if (!cellHasAnyWater)
                return 0.0f;
            if (waterSamples.Length == CellGridSide * CellGridSide)
            {
                float cx = Math.Clamp(lx, 0.0f, CellSpanF);
                float cz = Math.Clamp(lz, 0.0f, CellSpanF);
                int x0 = Math.Min(CellSpanM - 1, (int)MathF.Floor(cx));
                int z0 = Math.Min(CellSpanM - 1, (int)MathF.Floor(cz));
                int x1 = x0 + 1;
                int z1 = z0 + 1;
                float tx = cx - x0;
                float tz = cz - z0;
                float w00 = (float)waterSamples[z0 * CellGridSide + x0].WetnessFrac.ToDisplayDouble();
                float w10 = (float)waterSamples[z0 * CellGridSide + x1].WetnessFrac.ToDisplayDouble();
                float w01 = (float)waterSamples[z1 * CellGridSide + x0].WetnessFrac.ToDisplayDouble();
                float w11 = (float)waterSamples[z1 * CellGridSide + x1].WetnessFrac.ToDisplayDouble();
                float a = w00 + (w10 - w00) * tx;
                float b = w01 + (w11 - w01) * tx;
                return a + (b - a) * tz;
            }
        }
        return terrain != null
            ? (float)terrain.WaterAt(Meter.Create(minX + lx), Meter.Create(minZ + lz)).WetnessFrac.ToDisplayDouble()
            : 0.0f;
    }

    private void AddGrassTuftCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw,
        Random rng, float minHeightM, float maxHeightM, float xzSpread, float normalTilt,
        List<(float X, float Z, float Radius)> rockFootprints = null!, float[] custom1 = null!,
        TerrainField terrain = null!, double minX = 0.0, double minZ = 0.0,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Color>> colorBuckets = null!,
        float[] coniferShade = null!,
        float cellGrassProd = 1.0f, float ecoCanopyTrans = 0.7f, float ecoGrassCuring = 0.25f,
        bool isRiparianBank = false, float fluvialClearanceM = 0.35f,
        WaterSample[] waterSamples = null!, bool cellHasAnyWater = false)
    {
        if (_assets.GrassTuftVariants.Length == 0) return;
        if (IsInsideRockFootprint(rockFootprints, lx, lz, 0.72f)) return;
        if (terrain != null && !IsClearForHerbaceousGroundCover(terrain, minX, minZ, lx, lz, fluvialClearanceM, custom1, waterSamples, cellHasAnyWater, allowRiparianBank: isRiparianBank))
            return;

        float y = SampleCachedHeight(heights, lx, lz, custom1: custom1);
        Vector3 normal = SampleCachedNormal(heights, lx, lz, custom1: custom1);
        Vector3 up = Vector3.Up.Lerp(normal, normalTilt).Normalized();
        WildernessAssets.MeshAsset tuft = _assets.GrassTuftVariants[rng.Next(_assets.GrassTuftVariants.Length)];

        float cShade = coniferShade != null ? SampleCachedHeight(coniferShade, lx, lz) : 0.0f;
        float elevAslM = terrain != null ? ToEffectiveAslM(terrain, y) : (2400.0f + y);
        float alpineScale = 1.0f - 0.52f * GodotMath.SmoothStep01(3250.0f, 3580.0f, elevAslM);
        float lightScale = Math.Clamp(0.48f + 0.58f * (1.0f - cShade) * (0.5f + 0.5f * ecoCanopyTrans), 0.42f, 1.18f);
        float siteScale = isRiparianBank
            ? 1.12f
            : Math.Clamp((0.72f + 0.38f * cellGrassProd) * lightScale * alpineScale, 0.36f, 1.30f);

        float targetH = (minHeightM + (float)rng.NextDouble() * (maxHeightM - minHeightM)) * Tuning.GrassHeightMult * siteScale;
        float scaleY = targetH / MathF.Max(0.12f, tuft.NativeHeightM);
        float scaleXZ = scaleY * xzSpread * Tuning.GrassSpreadMult;
        Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scaleXZ, scaleY, scaleXZ));

        float southness = Math.Clamp(normal.Z, -1.0f, 1.0f);
        float wet = SampleCachedWaterWetnessFrac(waterSamples, cellHasAnyWater, lx, lz, terrain, minX, minZ);
        float drynessBias = (isRiparianBank || wet > 0.08f)
            ? Math.Clamp(0.08f + (1.0f - Math.Clamp(wet * 4.0f, 0.0f, 1.0f)) * 0.12f, 0.06f, 0.22f)
            : Math.Clamp(0.48f + southness * 0.28f + (ecoGrassCuring - 0.35f) * 0.22f - cShade * 0.18f, 0.16f, 0.94f);
        float hueVar = (float)rng.NextDouble();
        var instColor = new Color(drynessBias, hueVar, Math.Clamp(cShade, 0.0f, 1.0f), 0.0f);

        AddCellAssetToBuckets(buckets, lx, lz, tuft, new Transform3D(basis, new Vector3(lx, y - 0.03f, lz)),
            colorBuckets: colorBuckets, instanceColor: instColor, hasInstanceColor: true);
    }

    private void AddUndergrowthCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng, float minHeightM, float maxHeightM,
        List<(float X, float Z, float Radius)> rockFootprints = null!, float[] custom1 = null!,
        TerrainField terrain = null!, double minX = 0.0, double minZ = 0.0,
        WaterSample[] waterSamples = null!, bool cellHasAnyWater = false)
    {
        WildernessAssets.MeshAsset[] pool = _assets.UnderstoryVariants.Length > 0
            ? _assets.UnderstoryVariants
            : _assets.NettleVariants;
        if (pool.Length == 0) return;
        if (IsInsideRockFootprint(rockFootprints, lx, lz, 0.68f)) return;
        if (terrain != null && !IsClearForHerbaceousGroundCover(terrain, minX, minZ, lx, lz, 0.35f, custom1, waterSamples, cellHasAnyWater))
            return;

        float y = SampleCachedHeight(heights, lx, lz, custom1: custom1);
        Vector3 normal = SampleCachedNormal(heights, lx, lz, custom1: custom1);
        Vector3 up = Vector3.Up.Lerp(normal, 0.50f).Normalized();
        WildernessAssets.MeshAsset plant = pool[rng.Next(pool.Length)];
        float clampedMin = Math.Clamp(minHeightM, 0.14f, 0.32f);
        float clampedMax = Math.Clamp(maxHeightM, clampedMin, 0.32f);
        float targetH = clampedMin + (float)rng.NextDouble() * (clampedMax - clampedMin);
        float maxSpan = targetH * 1.45f;
        float scale = MathF.Min(
            targetH / MathF.Max(0.03f, plant.NativeHeightM),
            maxSpan / MathF.Max(0.06f, plant.NativeSpanM));
        Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scale, scale, scale));
        AddCellAssetToBuckets(buckets, lx, lz, plant, new Transform3D(basis, new Vector3(lx, y - 0.03f, lz)));
    }

    private delegate float SampleHeightFn(float lx, float lz);
    private delegate void SampleSlopeFn(float lx, float lz, out float dhdx, out float dhdz);

    private void AddSaplingCoverCore(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float lx, float lz, bool sampleYaw, float fixedYaw, Random rng, float minHeightM, float maxHeightM,
        List<(float X, float Z, float Radius)> rockFootprints,
        List<(float X, float Z, float Radius)> treeFootprints,
        SampleHeightFn sampleHeight, SampleSlopeFn sampleSlope, bool splitSubCells,
        TerrainField terrain = null!, double minX = 0.0, double minZ = 0.0)
    {
        if (_assets.ConiferSapling == null) return;

        float targetH = minHeightM + (float)rng.NextDouble() * (maxHeightM - minHeightM);
        float aboveGroundH = MathF.Max(0.2f, _assets.ConiferSapling.NativeHeightM - _assets.ConiferSapling.RootPlungeM);
        float scaleY = targetH / aboveGroundH;
        float scaleXZ = scaleY * (0.90f + 0.22f * (float)rng.NextDouble());
        float saplingTrunkOuterR = scaleXZ * _assets.ConiferSapling.NativeTrunkBaseRadiusM;
        if (IsInsideRockFootprint(rockFootprints, lx, lz, 1.0f, 0f, saplingTrunkOuterR)) return;
        float clearanceRadiusM = MathF.Max(0.8f, saplingTrunkOuterR);
        if (terrain != null && !terrain.IsClearOfFluvialChannel(Meter.Create(minX + lx), Meter.Create(minZ + lz), Meter.Create(clearanceRadiusM)))
            return;

        float y = sampleHeight(lx, lz);
        sampleSlope(lx, lz, out float dhdx, out float dhdz);
        float slope = MathF.Sqrt(dhdx * dhdx + dhdz * dhdz);
        Vector3 normal = SlopeToNormal(dhdx, dhdz);
        Vector3 up = Vector3.Up.Lerp(normal, 0.05f).Normalized();
        float yaw = sampleYaw ? (float)(rng.NextDouble() * MathF.Tau) : fixedYaw;
        float sinkY = -(_assets.ConiferSapling.RootPlungeM * scaleY) - 0.04f - slope * 0.16f;
        Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scaleXZ, scaleY, scaleXZ));
        AddCellAssetToBuckets(buckets, lx, lz, _assets.ConiferSapling, new Transform3D(basis, new Vector3(lx, y + sinkY, lz)), splitSubCells);
        treeFootprints?.Add((lx, lz, saplingTrunkOuterR));
    }

    private void AddSaplingCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng, float minHeightM, float maxHeightM,
        List<(float X, float Z, float Radius)> rockFootprints = null!,
        List<(float X, float Z, float Radius)> treeFootprints = null!, float[] custom1 = null!,
        TerrainField terrain = null!, double minX = 0.0, double minZ = 0.0)
    {
        AddSaplingCoverCore(
            buckets, lx, lz,
            sampleYaw: false, fixedYaw: yaw,
            rng, minHeightM, maxHeightM,
            rockFootprints, treeFootprints,
            sampleHeight: (x, z) => SampleCachedHeight(heights, x, z, custom1: custom1),
            sampleSlope: (float x, float z, out float dx, out float dz) => SampleCachedSlope(heights, x, z, out dx, out dz, custom1: custom1),
            splitSubCells: true,
            terrain: terrain, minX: minX, minZ: minZ);
    }

    private void AddShrubTransform(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        WildernessAssets.MeshAsset[] pool, float y, Vector3 normal, float lx, float lz, float yaw,
        Random rng, float minHeightM, float maxHeightM, float xzSpread, bool splitSubCells)
    {
        Vector3 up = Vector3.Up.Lerp(normal, 0.35f).Normalized();
        WildernessAssets.MeshAsset shrub = pool[rng.Next(pool.Length)];
        float clampedMin = Math.Clamp(minHeightM, 0.30f, 0.92f);
        float clampedMax = Math.Clamp(maxHeightM, clampedMin, 0.92f);
        float targetH = (clampedMin + (float)rng.NextDouble() * (clampedMax - clampedMin)) * Tuning.ShrubHeightMult;
        float scaleY = targetH / MathF.Max(0.15f, shrub.NativeHeightM);
        float clampedSpread = Math.Clamp(xzSpread, 1.15f, 1.55f);
        float scaleXZ = scaleY * clampedSpread * Tuning.ShrubSpreadMult * (0.95f + 0.10f * (float)rng.NextDouble());
        Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scaleXZ, scaleY, scaleXZ));
        AddCellAssetToBuckets(buckets, lx, lz, shrub, new Transform3D(basis, new Vector3(lx, y - 0.05f, lz)), splitSubCells);
    }

    private void AddShrubCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng, float minHeightM, float maxHeightM,
        bool fastOnly = false, float xzSpread = 1.20f, float[] custom1 = null!,
        TerrainField terrain = null!, double minX = 0.0, double minZ = 0.0, bool riparianOnly = false,
        WaterSample[] waterSamples = null!, bool cellHasAnyWater = false)
    {
        WildernessAssets.MeshAsset[] pool = (riparianOnly && _assets.RiparianShrubVariants.Length > 0)
            ? _assets.RiparianShrubVariants
            : (fastOnly && _assets.FastShrubVariants.Length > 0)
                ? _assets.FastShrubVariants
                : _assets.ShrubVariants;
        if (pool.Length == 0) return;
        if (terrain != null && !IsClearForHerbaceousGroundCover(terrain, minX, minZ, lx, lz, riparianOnly ? 0.30f : 0.6f, custom1, waterSamples, cellHasAnyWater, allowRiparianBank: riparianOnly))
            return;

        float y = SampleCachedHeight(heights, lx, lz, custom1: custom1);
        Vector3 normal = SampleCachedNormal(heights, lx, lz, custom1: custom1);
        AddShrubTransform(buckets, pool, y, normal, lx, lz, yaw, rng, minHeightM, maxHeightM, xzSpread, splitSubCells: true);
    }

    private void AddStumpCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng, float[] custom1 = null!,
        TerrainField terrain = null!, double minX = 0.0, double minZ = 0.0)
    {
        WildernessAssets.MeshAsset[] pool = _assets.StumpVariants;
        WildernessAssets.MeshAsset stump = (pool != null && pool.Length > 0)
            ? pool[rng.Next(pool.Length)]
            : _assets.TreeStump;
        if (stump == null) return;
        if (terrain != null && !terrain.IsClearOfFluvialChannel(Meter.Create(minX + lx), Meter.Create(minZ + lz), Meter.Create(0.9)))
            return;

        float y = SampleCachedHeight(heights, lx, lz, custom1: custom1);
        SampleCachedSlope(heights, lx, lz, out float sdx, out float sdz, custom1: custom1);
        float slope = MathF.Sqrt(sdx * sdx + sdz * sdz);
        Vector3 normal = new Vector3(-sdx, 1.0f, -sdz).Normalized();
        Vector3 up = Vector3.Up.Lerp(normal, 0.36f).Normalized();
        float targetH = 0.45f + (float)rng.NextDouble() * 0.60f;
        float scaleY = targetH / MathF.Max(0.15f, stump.NativeHeightM);
        float scaleXZ = scaleY * (0.92f + 0.20f * (float)rng.NextDouble());
        float worldRadius = 0.5f * scaleXZ * stump.NativeSpanM;
        float slopeSink = slope * 0.52f * worldRadius;
        Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scaleXZ, scaleY, scaleXZ));
        AddCellAssetToBuckets(buckets, lx, lz, stump, new Transform3D(basis, new Vector3(lx, y - 0.24f * targetH - slopeSink, lz)));
    }

    private WildernessAssets.MeshAsset PickFracturedGraniteAsset(Random rng)
    {
        // Never spawn open 1-sided cliff-face sheets (RockFace01/RockFace02) in the open;
        // use only full-3D closed solid granite boulders and outcrops.
        double roll = rng.NextDouble();
        WildernessAssets.MeshAsset[] outcrops = _assets.GraniteOutcropVariants;
        if (roll < 0.45 && outcrops != null && outcrops.Length > 0)
            return outcrops[rng.Next(outcrops.Length)];
        if (roll < 0.82 && _assets.Boulder01 != null)
            return _assets.Boulder01;
        if (_assets.Rock09 != null)
            return _assets.Rock09;
        if (outcrops != null && outcrops.Length > 0)
            return outcrops[rng.Next(outcrops.Length)];
        return _assets.Boulder01;
    }

    private void AddOutcropSpallCluster(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> screeBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> largeScreeBuckets,
        byte[] surfaces, float[] heights, float lx, float lz,
        float minRadiusM, float maxRadiusM, Random rng,
        List<(float X, float Z, float Radius)> treeFootprints = null!, float[] custom1 = null!)
    {
        if (screeBuckets == null)
            return;
        int count = 5 + rng.Next(6);
        for (int i = 0; i < count; i++)
        {
            float ang = (float)(rng.NextDouble() * MathF.Tau);
            float r = minRadiusM + (float)rng.NextDouble() * (maxRadiusM - minRadiusM);
            float px = Math.Clamp(lx + MathF.Cos(ang) * r, 0.05f, CellSpanF - 0.05f);
            float pz = Math.Clamp(lz + MathF.Sin(ang) * r, 0.05f, CellSpanF - 0.05f);
            if (surfaces != null)
            {
                byte ps = SampleCachedSurface(surfaces, px, pz);
                if (ps == SurfRoad || ps == SurfSnow)
                    continue;
            }
            float syaw = (float)(rng.NextDouble() * MathF.Tau);
            float sinkFrac = 0.42f + (float)rng.NextDouble() * 0.10f;
            bool isLarge = largeScreeBuckets != null && rng.NextDouble() < 0.28;
            float minSpan = isLarge ? 0.34f : 0.12f;
            float maxSpan = isLarge ? 0.52f : 0.36f;
            AddScreeRockCover(
                isLarge ? largeScreeBuckets! : screeBuckets,
                heights, px, pz, syaw, rng, minSpan, maxSpan, sinkFrac: sinkFrac, treeFootprints: treeFootprints, custom1: custom1);
        }
    }

    private bool AddGraniteRockCore(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng,
        float minSpanM, float maxSpanM, float sinkFrac,
        float upBlend, float scaleYMin, float scaleYRange, float sinkMin, float sinkMax,
        float maxSlope, float slopeSinkScale, bool splitSubCells,
        Material materialOverride,
        List<(float X, float Z, float Radius)> rockFootprints,
        List<(float X, float Z, float Radius)> treeFootprints,
        float[] custom1,
        out float targetSpan,
        out float exposedHeightM,
        List<(float X, float Z, float Radius)> monolithFootprints = null!)
    {
        WildernessAssets.MeshAsset crag = PickFracturedGraniteAsset(rng);
        if (crag == null)
        {
            targetSpan = 0f;
            exposedHeightM = 0f;
            return false;
        }

        targetSpan = minSpanM + (float)rng.NextDouble() * (maxSpanM - minSpanM);
        float scale = targetSpan / MathF.Max(0.05f, crag.NativeSpanM);
        SampleCachedSlope(heights, lx, lz, out float dhdx, out float dhdz, custom1: custom1);
        float slope = MathF.Sqrt(dhdx * dhdx + dhdz * dhdz);
        float scaleY = scale * (scaleYMin + scaleYRange * (float)rng.NextDouble());
        float worldH = scaleY * crag.NativeHeightM;
        float exactRockOuterR = MathF.Max(scale * crag.NativeMaxHorizRadiusM, scale * crag.NativeSpanM * 0.55f)
            + slope * worldH * 0.22f;
        if (IsOverlappingTreeFootprint(treeFootprints, lx, lz, exactRockOuterR, RockTreeSafetyMarginM))
        {
            targetSpan = 0f;
            exposedHeightM = 0f;
            return false;
        }

        float y = SampleCachedHeight(heights, lx, lz, custom1: custom1);
        Vector3 normal = SlopeToNormal(dhdx, dhdz);
        Vector3 up = Vector3.Up.Lerp(normal, upBlend).Normalized();
        float effSink = Math.Clamp(sinkFrac + ((float)rng.NextDouble() - 0.5f) * 0.06f, sinkMin, sinkMax);
        float effSlope = maxSlope > 0f ? MathF.Min(slope, maxSlope) : slope;
        float slopeSink = MathF.Max(
            effSlope * MathF.Max(slopeSinkScale * worldH, 0.58f * (targetSpan * 0.50f)),
            ComputeMinRockSlopeSinkM(slope, targetSpan, scale, crag.NativeMaxHorizRadiusM, upBlend));
        Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scale, scaleY, scale));
        AddCellAssetToBuckets(
            buckets, lx, lz, crag,
            new Transform3D(basis, new Vector3(lx, y - effSink * worldH - slopeSink, lz)),
            splitSubCells: splitSubCells, materialOverride: materialOverride);
        rockFootprints?.Add((lx, lz, exactRockOuterR));
        if (monolithFootprints != null && !ReferenceEquals(monolithFootprints, rockFootprints) && targetSpan >= 1.2f)
            monolithFootprints.Add((lx, lz, exactRockOuterR));
        exposedHeightM = MathF.Max(0.15f, worldH * (1.0f - effSink));
        return true;
    }

    private void AddRockOutcropCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng,
        float minSpanM = 0.75f, float maxSpanM = 2.20f, float sinkFrac = 0.48f,
        bool splitSubCells = true,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> screeBuckets = null!,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> largeScreeBuckets = null!,
        byte[] surfaces = null!,
        List<(float X, float Z, float Radius)> rockFootprints = null!,
        List<(float X, float Z, float Radius)> treeFootprints = null!, float[] custom1 = null!,
        List<(float X, float Z, float Radius)> monolithFootprints = null!)
    {
        if (!AddGraniteRockCore(
                buckets, heights, lx, lz, yaw, rng, minSpanM, maxSpanM, sinkFrac,
                upBlend: 0.55f, scaleYMin: 0.85f, scaleYRange: 0.30f, sinkMin: 0.44f, sinkMax: 0.56f,
                maxSlope: 0f, slopeSinkScale: 0.60f, splitSubCells: splitSubCells,
                materialOverride: null!, rockFootprints: rockFootprints, treeFootprints: treeFootprints,
                custom1: custom1, out float targetSpan, out _, monolithFootprints: monolithFootprints))
        {
            return;
        }

        int spallSeed = rng.Next();
        if (screeBuckets != null)
        {
            AddOutcropSpallCluster(
                screeBuckets, largeScreeBuckets, surfaces, heights,
                lx, lz, 0.35f, MathF.Max(0.95f, targetSpan * 0.75f), new Random(spallSeed), treeFootprints, custom1: custom1);
        }
    }

    private void AddRiverRockCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng,
        float minSpanM, float maxSpanM, float sinkFrac,
        List<(float X, float Z, float Radius)> rockFootprints = null!,
        Material materialOverride = null!,
        List<(float X, float Z, float Radius)> treeFootprints = null!, float[] custom1 = null!,
        bool splitSubCells = true)
        => AddRiverRockCover(buckets, heights, lx, lz, yaw, rng, minSpanM, maxSpanM, sinkFrac, rockFootprints, materialOverride, out _, out _, treeFootprints, custom1: custom1, splitSubCells: splitSubCells);

    private void AddRiverRockCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng,
        float minSpanM, float maxSpanM, float sinkFrac,
        List<(float X, float Z, float Radius)> rockFootprints,
        Material materialOverride,
        out float placedSpanM,
        out float placedExposedHeightM,
        List<(float X, float Z, float Radius)> treeFootprints = null!, float[] custom1 = null!,
        bool splitSubCells = true)
    {
        AddGraniteRockCore(
            buckets, heights, lx, lz, yaw, rng, minSpanM, maxSpanM, sinkFrac,
            upBlend: 0.30f, scaleYMin: 0.72f, scaleYRange: 0.34f, sinkMin: 0.32f, sinkMax: 0.48f,
            maxSlope: 0.75f, slopeSinkScale: 0.58f, splitSubCells: splitSubCells,
            materialOverride: materialOverride, rockFootprints: rockFootprints, treeFootprints: treeFootprints,
            custom1: custom1, out placedSpanM, out placedExposedHeightM);
    }

    private void AddBarkDebrisCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng, float[] custom1 = null!)
    {
        if (_assets.BarkDebrisVariants.Length == 0) return;

        float y = SampleCachedHeight(heights, lx, lz, custom1: custom1);
        Vector3 normal = SampleCachedNormal(heights, lx, lz, custom1: custom1);
        WildernessAssets.MeshAsset bark = _assets.BarkDebrisVariants[rng.Next(_assets.BarkDebrisVariants.Length)];
        float targetSpan = 0.18f + (float)rng.NextDouble() * 0.18f;
        float scale = targetSpan / MathF.Max(0.05f, bark.NativeSpanM);
        Basis basis = BasisAlignedToNormal(normal, yaw, new Vector3(scale, scale, scale));
        Vector3 pos = new Vector3(lx, y - 0.012f, lz) - normal * 0.018f;
        AddCellAssetToBuckets(buckets, lx, lz, bark, new Transform3D(basis, pos));
    }

    private void AddSingleRootCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng, float minLenM, float maxLenM, float[] custom1 = null!,
        TerrainField terrain = null!, double minX = 0.0, double minZ = 0.0,
        List<(float X, float Z, float Radius)> rockFootprints = null!,
        List<(float X, float Z, float Radius)> treeFootprints = null!,
        bool checkTrees = false,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Color>> colorBuckets = null!)
    {
        if (_assets.SingleRoot == null) return;
        if (terrain != null && !terrain.IsClearOfFluvialChannel(Meter.Create(minX + lx), Meter.Create(minZ + lz), Meter.Create(0.9)))
            return;
        if (IsInsideRockFootprint(rockFootprints, lx, lz, 1.0f, 0.35f, 0.55f))
            return;
        if (checkTrees && IsOverlappingTreeFootprint(treeFootprints, lx, lz, 0.65f, 0.35f))
            return;

        float y = SampleCachedHeight(heights, lx, lz, custom1: custom1);
        Vector3 normal = SampleCachedNormal(heights, lx, lz, custom1: custom1);
        Vector3 rawDir = new Vector3(MathF.Cos(yaw), 0f, MathF.Sin(yaw));
        float targetLen = minLenM + (float)rng.NextDouble() * (maxLenM - minLenM);
        float halfLen = 0.45f * targetLen;
        float bx = Math.Clamp(lx - rawDir.X * halfLen, 0.1f, CellSpanF - 0.1f);
        float bz = Math.Clamp(lz - rawDir.Z * halfLen, 0.1f, CellSpanF - 0.1f);
        float fx = Math.Clamp(lx + rawDir.X * halfLen, 0.1f, CellSpanF - 0.1f);
        float fz = Math.Clamp(lz + rawDir.Z * halfLen, 0.1f, CellSpanF - 0.1f);
        float yBack = SampleCachedHeight(heights, bx, bz, custom1: custom1);
        float yFwd = SampleCachedHeight(heights, fx, fz, custom1: custom1);
        Vector3 chord = new Vector3(fx - bx, yFwd - yBack, fz - bz);
        Vector3 dir = chord.LengthSquared() > 1e-5f
            ? chord.Normalized()
            : normal.Cross(Vector3.Right).Normalized();

        Basis basis = AlignLongestAxisToSlope(_assets.SingleRoot.NativeSizeM, dir, normal, out float nativeLenM);
        float scale = targetLen / MathF.Max(0.2f, nativeLenM);
        float groundedY = MathF.Min(y, 0.5f * (yBack + yFwd)) - 0.08f;
        AddCellAssetToBuckets(
            buckets, lx, lz, _assets.SingleRoot,
            new Transform3D(basis * Basis.Identity.Scaled(new Vector3(scale, scale, scale)), new Vector3(lx, groundedY, lz)),
            colorBuckets: colorBuckets,
            instanceColor: new Color(0.54f, 0.45f, 0.38f, 1.0f),
            hasInstanceColor: true);
    }

    private void AddDryBranchCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng,
        float minLenM = 0.60f, float maxLenM = 1.60f, float[] custom1 = null!,
        TerrainField terrain = null!, double minX = 0.0, double minZ = 0.0,
        WaterSample[] waterSamples = null!, bool cellHasAnyWater = false)
    {
        WildernessAssets.MeshAsset[] pool = _assets.DryBranchVariants;
        WildernessAssets.MeshAsset branch = (pool != null && pool.Length > 0)
            ? pool[rng.Next(pool.Length)]
            : _assets.DryBranches;
        if (branch == null) return;
        float clearanceM = MathF.Max(0.45f, maxLenM * 0.38f);
        if (terrain != null && !IsClearForHerbaceousGroundCover(terrain, minX, minZ, lx, lz, clearanceM, custom1, waterSamples, cellHasAnyWater))
            return;

        float y = SampleCachedHeight(heights, lx, lz, custom1: custom1);
        Vector3 normal = SampleCachedNormal(heights, lx, lz, custom1: custom1);
        float targetSpan = minLenM + (float)rng.NextDouble() * (maxLenM - minLenM);
        float scale = targetSpan / MathF.Max(0.20f, branch.NativeSpanM);
        Basis basis = BasisAlignedToNormal(normal, yaw, new Vector3(scale, scale, scale));
        float sinkY = 0.065f + (1.0f - normal.Y) * 0.10f;
        AddCellAssetToBuckets(buckets, lx, lz, branch, new Transform3D(basis, new Vector3(lx, y - sinkY, lz)));
    }

    private void AddMossyForestStoneCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> screeBuckets,
        float[] heights, float lx, float lz, float yaw, Random rng,
        List<(float X, float Z, float Radius)> treeFootprints = null!, float[] custom1 = null!)
    {
        // Never use open-skirt RockMoss02 on sloped forest floors; use solid RockMoss01 or scree cobbles.
        if (_assets.RockMoss01 != null && rng.NextDouble() < 0.42)
        {
            WildernessAssets.MeshAsset stone = _assets.RockMoss01;
            float targetSpan = 0.16f + (float)rng.NextDouble() * 0.22f;
            float scale = targetSpan / MathF.Max(0.05f, stone.NativeSpanM);
            if (IsOverlappingTreeFootprint(treeFootprints, lx, lz, scale * stone.NativeMaxHorizRadiusM, 0.25f))
                return;
            float y = SampleCachedHeight(heights, lx, lz, custom1: custom1);
            Vector3 normal = SampleCachedNormal(heights, lx, lz, custom1: custom1);
            var jitterAxis = new Vector3(
                ((float)rng.NextDouble() - 0.5f) * 0.30f,
                1.0f,
                ((float)rng.NextDouble() - 0.5f) * 0.30f).Normalized();
            Vector3 up = normal.Lerp(jitterAxis, 0.25f).Normalized();
            float scaleY = scale * (0.78f + 0.26f * (float)rng.NextDouble());
            float worldH = scaleY * stone.NativeHeightM;
            float embedFrac = 0.52f + (float)rng.NextDouble() * 0.06f;
            float stoneSlope = MathF.Sqrt(MathF.Max(0f, 1f - normal.Y * normal.Y)) / MathF.Max(0.25f, normal.Y);
            float slopeSink = MathF.Max(
                stoneSlope * 0.44f * targetSpan,
                ComputeMinRockSlopeSinkM(stoneSlope, targetSpan, scale, stone.NativeMaxHorizRadiusM, upBlend: 0.75f));
            Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scale, scaleY, scale));
            AddCellAssetToBuckets(screeBuckets, lx, lz, stone,
                new Transform3D(basis, new Vector3(lx, y - embedFrac * worldH - slopeSink, lz)));
            return;
        }

        AddScreeRockCover(screeBuckets, heights, lx, lz, yaw, rng, 0.16f, 0.38f, sinkFrac: 0.55f, treeFootprints: treeFootprints, custom1: custom1);
    }

    private void AddScreeRockCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng,
        float minSpanM, float maxSpanM, float sinkFrac = 0.50f,
        Material materialOverride = null!,
        List<(float X, float Z, float Radius)> treeFootprints = null!, float[] custom1 = null!)
    {
        WildernessAssets.MeshAsset[] pool = _assets.ScreeVariants;
        WildernessAssets.MeshAsset scree = (pool != null && pool.Length > 0)
            ? pool[rng.Next(pool.Length)]
            : _assets.ScreeRock;
        if (scree == null) return;

        float targetSpan = minSpanM + (float)rng.NextDouble() * (maxSpanM - minSpanM);
        float scale = targetSpan / MathF.Max(0.05f, scree.NativeSpanM);
        if (IsOverlappingTreeFootprint(treeFootprints, lx, lz, scale * scree.NativeMaxHorizRadiusM, 0.25f))
            return;

        float y = SampleCachedHeight(heights, lx, lz, custom1: custom1);
        Vector3 normal = SampleCachedNormal(heights, lx, lz, custom1: custom1);
        var jitterAxis = new Vector3(
            ((float)rng.NextDouble() - 0.5f) * 0.36f,
            1.0f,
            ((float)rng.NextDouble() - 0.5f) * 0.36f).Normalized();
        Vector3 up = normal.Lerp(jitterAxis, 0.28f).Normalized();
        float scaleY = scale * (0.82f + 0.28f * (float)rng.NextDouble());
        float worldH = scaleY * scree.NativeHeightM;
        float embedFrac = MathF.Max(0.42f, sinkFrac - 0.04f) + (float)rng.NextDouble() * 0.13f + Tuning.RockSinkFracOffset;
        embedFrac = Math.Clamp(embedFrac, 0.25f, 0.78f);
        float screeSlope = MathF.Sqrt(MathF.Max(0f, 1f - normal.Y * normal.Y)) / MathF.Max(0.25f, normal.Y);
        float slopeSink = MathF.Max(
            screeSlope * 0.44f * targetSpan,
            ComputeMinRockSlopeSinkM(screeSlope, targetSpan, scale, scree.NativeMaxHorizRadiusM, upBlend: 0.72f));
        Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scale, scaleY, scale));
        AddCellAssetToBuckets(buckets, lx, lz, scree, new Transform3D(basis, new Vector3(lx, y - embedFrac * worldH - slopeSink, lz)), materialOverride: materialOverride);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float ComputeMinRockSlopeSinkM(
        float slope, float worldSpan, float scaleXZ, float nativeMaxHorizRadiusM, float upBlend, float extraOffsetM = 0f)
    {
        float footRadiusM = MathF.Max(worldSpan * 0.55f, scaleXZ * nativeMaxHorizRadiusM);
        return slope * (footRadiusM + extraOffsetM) * (1.0f - upBlend * 0.35f);
    }

    private static Basis BasisAlignedToNormal(Vector3 up, float yawRad, Vector3 scale)
    {
        Vector3 forward = new Vector3(MathF.Sin(yawRad), 0f, MathF.Cos(yawRad));
        Vector3 right = up.Cross(forward);
        if (right.LengthSquared() < 1e-6f)
            right = up.Cross(Vector3.Right);
        right = right.Normalized();
        forward = right.Cross(up).Normalized();
        return new Basis(right * scale.X, up * scale.Y, forward * scale.Z);
    }

    private static Vector3 ScaleAlongLongestAxis(Vector3 nativeSizeM, float scaleL, float scaleR)
    {
        if (nativeSizeM.X >= nativeSizeM.Y && nativeSizeM.X >= nativeSizeM.Z)
            return new Vector3(scaleL, scaleR, scaleR);
        if (nativeSizeM.Z >= nativeSizeM.Y)
            return new Vector3(scaleR, scaleR, scaleL);
        return new Vector3(scaleR, scaleL, scaleR);
    }

    private static Basis AlignLongestAxisToSlope(Vector3 nativeSizeM, Vector3 dir, Vector3 up, out float nativeLenM)
    {
        if (nativeSizeM.X >= nativeSizeM.Y && nativeSizeM.X >= nativeSizeM.Z)
        {
            nativeLenM = nativeSizeM.X;
            Vector3 zAxis = dir.Cross(up).Normalized();
            Vector3 orthoUp = zAxis.Cross(dir).Normalized();
            return new Basis(dir, orthoUp, zAxis);
        }
        if (nativeSizeM.Z >= nativeSizeM.Y)
        {
            nativeLenM = nativeSizeM.Z;
            Vector3 xAxis = up.Cross(dir).Normalized();
            Vector3 orthoUp = dir.Cross(xAxis).Normalized();
            return new Basis(xAxis, orthoUp, dir);
        }
        nativeLenM = nativeSizeM.Y;
        Vector3 logX = up.Cross(dir).Normalized();
        Vector3 logZ = logX.Cross(dir).Normalized();
        var b = new Basis(logX, dir, logZ);
        return b.Determinant() < 0f ? new Basis(-logX, dir, logZ) : b;
    }

    private static uint StableHash(string id)
    {
        uint h = 2166136261u;
        for (int i = 0; i < id.Length; i++)
            h = (h ^ id[i]) * 16777619u;
        return h;
    }

    private static int SubCellKey(float lx, float lz)
    {
        int cx = Math.Clamp((int)(lx / (CellSpanF * 0.5f)), 0, 1);
        int cz = Math.Clamp((int)(lz / (CellSpanF * 0.5f)), 0, 1);
        return (cz << 1) | cx;
    }

    private static void AddCellAssetToBuckets(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float lx, float lz,
        WildernessAssets.MeshAsset asset,
        Transform3D instanceXform,
        bool splitSubCells = true,
        Material materialOverride = null!,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Color>> colorBuckets = null!,
        Color instanceColor = default,
        bool hasInstanceColor = false)
    {
        int cell = splitSubCells ? SubCellKey(lx, lz) : 0;
        foreach ((Mesh mesh, Transform3D local) in asset.Parts)
            AddCellBucket(buckets, cell, mesh, materialOverride, instanceXform * local, colorBuckets, instanceColor, hasInstanceColor);
    }

    private static void AddCellBucket(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float lx, float lz,
        Mesh mesh, Material material, Transform3D xform,
        bool splitSubCells = true,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Color>> colorBuckets = null!,
        Color instanceColor = default,
        bool hasInstanceColor = false)
        => AddCellBucket(buckets, splitSubCells ? SubCellKey(lx, lz) : 0, mesh, material, xform, colorBuckets, instanceColor, hasInstanceColor);

    private static void AddCellBucket(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        int cell, Mesh mesh, Material material, Transform3D xform,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Color>> colorBuckets = null!,
        Color instanceColor = default,
        bool hasInstanceColor = false)
    {
        var key = (cell, mesh, material);
        if (!buckets.TryGetValue(key, out List<Transform3D> list))
        {
            list = new List<Transform3D>();
            buckets[key] = list;
        }
        list.Add(xform);
        if (colorBuckets != null && hasInstanceColor)
        {
            if (!colorBuckets.TryGetValue(key, out List<Color> colList))
            {
                colList = new List<Color>(list.Count);
                colorBuckets[key] = colList;
            }
            while (colList.Count < list.Count - 1)
                colList.Add(Colors.White);
            colList.Add(instanceColor);
        }
    }

    private const int SubCellSplitInstanceThreshold = 96;

    private static void AppendBuckets(
        List<PreparedBucket> output,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        bool castShadow, float visibilityRangeEndM, float visibilityRangeEndMarginM, float lodBias,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Color>> colorBuckets = null!,
        BucketLodCategory lodCategory = BucketLodCategory.Default)
    {
        if (buckets.Count == 0)
            return;

        // Only keep 2x2 sub-cell MultiMesh splits when a (Mesh, Material) pair has enough
        // instances across the cell to justify up to 4 draw calls; merge sparser pairs into
        // a single cell MultiMesh to slash draw calls while keeping dense foliage culling tight.
        var totals = new Dictionary<(Mesh Mesh, Material Material), (int Count, int CellCount)>();
        foreach (var kv in buckets)
        {
            int count = kv.Value.Count;
            if (count == 0)
                continue;
            var mmKey = (kv.Key.Mesh, kv.Key.Material);
            if (totals.TryGetValue(mmKey, out var cur))
                totals[mmKey] = (cur.Count + count, cur.CellCount + 1);
            else
                totals[mmKey] = (count, 1);
        }

        Dictionary<(Mesh Mesh, Material Material), List<Transform3D>> merged = null!;
        Dictionary<(Mesh Mesh, Material Material), List<Color>> mergedColors = null!;
        foreach (var kv in buckets)
        {
            if (kv.Value.Count == 0)
                continue;
            var mmKey = (kv.Key.Mesh, kv.Key.Material);
            var info = totals[mmKey];
            // Keep SmallRock buckets split into 2x2 (27 m) sub-quadrants so tight L1/L2 LOD sliders
            // never cull rocks near the player's feet due to full-cell 54 m AABB centers.
            if (lodCategory != BucketLodCategory.SmallRock
                && info.CellCount > 1
                && info.Count <= SubCellSplitInstanceThreshold)
            {
                merged ??= new Dictionary<(Mesh Mesh, Material Material), List<Transform3D>>();
                if (!merged.TryGetValue(mmKey, out List<Transform3D> combined))
                {
                    combined = new List<Transform3D>(info.Count);
                    merged[mmKey] = combined;
                }
                combined.AddRange(kv.Value);
                if (colorBuckets != null
                    && colorBuckets.TryGetValue(kv.Key, out List<Color> cList)
                    && cList.Count > 0)
                {
                    while (cList.Count < kv.Value.Count)
                        cList.Add(Colors.White);
                    mergedColors ??= new Dictionary<(Mesh Mesh, Material Material), List<Color>>();
                    if (!mergedColors.TryGetValue(mmKey, out List<Color> combColors))
                    {
                        combColors = new List<Color>(info.Count);
                        mergedColors[mmKey] = combColors;
                    }
                    int priorCount = combined.Count - kv.Value.Count;
                    while (combColors.Count < priorCount)
                        combColors.Add(Colors.White);
                    combColors.AddRange(cList);
                }
                else if (mergedColors != null && mergedColors.TryGetValue(mmKey, out List<Color> existingCombColors))
                {
                    while (existingCombColors.Count < combined.Count)
                        existingCombColors.Add(Colors.White);
                }
                continue;
            }

            List<Color> bucketColors = null!;
            if (colorBuckets != null
                && colorBuckets.TryGetValue(kv.Key, out List<Color> rawColors)
                && rawColors.Count > 0)
            {
                while (rawColors.Count < kv.Value.Count)
                    rawColors.Add(Colors.White);
                bucketColors = rawColors;
            }

            output.Add(new PreparedBucket
            {
                Mesh = kv.Key.Mesh,
                Material = kv.Key.Material,
                Transforms = kv.Value,
                Colors = bucketColors,
                CastShadow = castShadow,
                VisibilityRangeEndM = visibilityRangeEndM,
                VisibilityRangeEndMarginM = visibilityRangeEndMarginM,
                LodBias = lodBias,
                LodCategory = lodCategory,
            });
        }

        if (merged != null)
        {
            foreach (var kv in merged)
            {
                List<Color> mColors = (mergedColors != null
                    && mergedColors.TryGetValue(kv.Key, out List<Color> rawMergedColors)
                    && rawMergedColors.Count == kv.Value.Count)
                    ? rawMergedColors
                    : null!;

                output.Add(new PreparedBucket
                {
                    Mesh = kv.Key.Mesh,
                    Material = kv.Key.Material,
                    Transforms = kv.Value,
                    Colors = mColors,
                    CastShadow = castShadow,
                    VisibilityRangeEndM = visibilityRangeEndM,
                    VisibilityRangeEndMarginM = visibilityRangeEndMarginM,
                    LodBias = lodBias,
                    LodCategory = lodCategory,
                });
            }
        }
    }

    private static Transform3D ScaledLocal(Vector3 pos, Vector3 rotRad, Vector3 scale)
        => new Transform3D(Basis.FromEuler(rotRad) * Basis.Identity.Scaled(scale), pos);

    private static MultiMeshInstance3D AddMultiMeshBucket(
        Node3D parent, Mesh mesh, Material material, List<Transform3D> transforms,
        List<Color> colors = null!,
        bool castShadow = true, float visibilityRangeEndM = 0f, float visibilityRangeEndMarginM = 0f,
        float lodBias = 1.0f)
    {
        if (transforms.Count == 0) return null!;

        bool useColors = colors != null && colors.Count == transforms.Count;
        var mm = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = useColors,
            Mesh = mesh,
            InstanceCount = transforms.Count,
        };
        for (int i = 0; i < transforms.Count; i++)
        {
            mm.SetInstanceTransform(i, transforms[i]);
            if (useColors)
                mm.SetInstanceColor(i, colors![i]);
        }

        var mmi = new MultiMeshInstance3D
        {
            Multimesh = mm,
            LodBias = lodBias,
            CastShadow = castShadow
                ? GeometryInstance3D.ShadowCastingSetting.On
                : GeometryInstance3D.ShadowCastingSetting.Off,
        };
        if (visibilityRangeEndM > 0f)
        {
            mmi.VisibilityRangeEnd = visibilityRangeEndM;
            mmi.VisibilityRangeEndMargin = visibilityRangeEndMarginM > 0f
                ? visibilityRangeEndMarginM
                : MathF.Max(6.0f, MathF.Min(24.0f, visibilityRangeEndM * 0.12f));
            mmi.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self;
        }
        if (material != null)
            mmi.MaterialOverride = material;

        parent.AddChild(mmi);
        return mmi;
    }

    private static float SegmentDistance2D(float px, float pz, float ax, float az, float bx, float bz)
    {
        float abx = bx - ax;
        float abz = bz - az;
        float lenSq = abx * abx + abz * abz;
        if (lenSq <= 1e-6f)
            return MathF.Sqrt((px - ax) * (px - ax) + (pz - az) * (pz - az));
        float t = Math.Clamp(((px - ax) * abx + (pz - az) * abz) / lenSq, 0f, 1f);
        float cx = ax + abx * t;
        float cz = az + abz * t;
        return MathF.Sqrt((px - cx) * (px - cx) + (pz - cz) * (pz - cz));
    }

    private static readonly Meter OpenWaterDepthThresholdMeters = Meter.Create(0.005);
    private static readonly Fraction OpenWaterWetnessThreshold = Fraction.Of(0.005);

    private static bool IsOpenLiquidWater(WaterSample ws)
        => ws.IsSubmerged || ws.WaterDepthMeters > OpenWaterDepthThresholdMeters;

    // Exact 1D squared Euclidean distance transform (Felzenszwalb & Huttenlocher 2012) in double precision.
    private static void Edt1D(double[] f, int offset, int stride, int n, double[] d, int[] v, double[] z)
    {
        int k = 0;
        v[0] = 0;
        z[0] = double.NegativeInfinity;
        z[1] = double.PositiveInfinity;
        for (int q = 1; q < n; q++)
        {
            double fq = f[offset + q * stride];
            double s;
            while (true)
            {
                int r = v[k];
                double fr = f[offset + r * stride];
                s = ((fq + (double)q * q) - (fr + (double)r * r)) / (2.0 * (q - r));
                if (s > z[k])
                    break;
                k--;
            }
            k++;
            v[k] = q;
            z[k] = s;
            z[k + 1] = double.PositiveInfinity;
        }
        k = 0;
        for (int q = 0; q < n; q++)
        {
            while (z[k + 1] < q)
                k++;
            int r = v[k];
            double dx = q - r;
            d[q] = dx * dx + f[offset + r * stride];
        }
    }

    private static void Edt2D(double[] grid, int width, int height)
    {
        int maxDim = Math.Max(width, height);
        var d = new double[maxDim];
        var v = new int[maxDim];
        var z = new double[maxDim + 1];

        for (int row = 0; row < height; row++)
        {
            int rowOff = row * width;
            Edt1D(grid, rowOff, 1, width, d, v, z);
            for (int col = 0; col < width; col++)
                grid[rowOff + col] = d[col];
        }

        for (int col = 0; col < width; col++)
        {
            Edt1D(grid, col, width, height, d, v, z);
            for (int row = 0; row < height; row++)
                grid[row * width + col] = d[row];
        }
    }

    internal static bool TryGetObstacleDriftSpec(
        FeatureKind kind,
        float heightM,
        float scaleFrac,
        out double widthM,
        out double lengthM,
        out double obsHeightM,
        out double porosityFrac)
    {
        switch (kind)
        {
            case FeatureKind.Boulder:
            {
                if (heightM < 0.35f)
                {
                    widthM = 0.0;
                    lengthM = 0.0;
                    obsHeightM = 0.0;
                    porosityFrac = 1.0;
                    return false;
                }
                double rockR = WorldCellStore.EstimateRockLandmarkRadiusMeters(
                    FeatureKind.Boulder, Meter.Create(heightM), Fraction.Of(scaleFrac)).Meters().ToDisplayDouble();
                double diam = Math.Max(0.65, rockR * 1.65);
                widthM = diam;
                lengthM = diam;
                obsHeightM = Math.Max(0.35, heightM * 0.85);
                porosityFrac = 0.0;
                return true;
            }
            case FeatureKind.RockOverhang:
            {
                double targetH = Math.Max(2.0, heightM);
                double rockR = WorldCellStore.EstimateRockLandmarkRadiusMeters(
                    FeatureKind.RockOverhang, Meter.Create(heightM), Fraction.Of(scaleFrac)).Meters().ToDisplayDouble();
                widthM = Math.Max(1.8, rockR * 1.3);
                lengthM = Math.Max(2.4, rockR * 1.8);
                obsHeightM = targetH * 0.92;
                porosityFrac = 0.0;
                return true;
            }
            case FeatureKind.DeadfallLog:
            {
                double logLen = Math.Clamp(3.6 * scaleFrac, 3.0, 4.5);
                double logDiam = Math.Clamp(0.45 + 0.16 * scaleFrac, 0.45, 0.75);
                widthM = logDiam;
                lengthM = logLen;
                obsHeightM = logDiam;
                porosityFrac = 0.0;
                return true;
            }
            case FeatureKind.BrushPatch:
            {
                double brushDiam = Math.Clamp(1.6 + 0.9 * scaleFrac, 1.4, 3.6);
                double brushH = Math.Clamp(heightM * 0.75, 0.55, 1.45);
                widthM = brushDiam;
                lengthM = brushDiam;
                obsHeightM = brushH;
                porosityFrac = 0.45;
                return true;
            }
            default:
                widthM = 0.0;
                lengthM = 0.0;
                obsHeightM = 0.0;
                porosityFrac = 0.0;
                return false;
        }
    }

    private static float ComputeLod2Fade(float vx, float vz, int cellSizeM, int stepM, byte outerLod2EdgeMask)
    {
        if (stepM != 2 || outerLod2EdgeMask == 0)
            return 1.0f;

        float minDist = float.PositiveInfinity;
        if ((outerLod2EdgeMask & (1 << 0)) != 0) minDist = MathF.Min(minDist, vx);
        if ((outerLod2EdgeMask & (1 << 1)) != 0) minDist = MathF.Min(minDist, cellSizeM - vx);
        if ((outerLod2EdgeMask & (1 << 2)) != 0) minDist = MathF.Min(minDist, vz);
        if ((outerLod2EdgeMask & (1 << 3)) != 0) minDist = MathF.Min(minDist, cellSizeM - vz);
        if ((outerLod2EdgeMask & (1 << 4)) != 0) minDist = MathF.Min(minDist, MathF.Sqrt(vx * vx + vz * vz));
        if ((outerLod2EdgeMask & (1 << 5)) != 0) minDist = MathF.Min(minDist, MathF.Sqrt((cellSizeM - vx) * (cellSizeM - vx) + vz * vz));
        if ((outerLod2EdgeMask & (1 << 6)) != 0) minDist = MathF.Min(minDist, MathF.Sqrt(vx * vx + (cellSizeM - vz) * (cellSizeM - vz)));
        if ((outerLod2EdgeMask & (1 << 7)) != 0) minDist = MathF.Min(minDist, MathF.Sqrt((cellSizeM - vx) * (cellSizeM - vx) + (cellSizeM - vz) * (cellSizeM - vz)));
        return GodotMath.SmoothStep01(0.0f, 12.0f, minDist);
    }

    private static void PrepareTerrainCellArrays(
        TerrainField field, double minX, double minZ, int cellSizeM, int stepM, byte outerLod2EdgeMask,
        WorldFeature[] featuresSnapshot, BorderTreeSample[] borderTrees, BorderObstacleSample[] borderObstacles, PreparedCell output,
        bool isStageAFallback = false)
    {
        int cells = Math.Max(1, cellSizeM / stepM);
        int vSide = cells + 1;
        int gridVerts = vSide * vSide;
        // Edge skirt vertices (4 sides × vSide) prevent T-junction sky seams between 1 m / 2 m / 6 m LOD cells.
        int skirtVerts = vSide * 4;
        int totalVerts = gridVerts + skirtVerts;

        var verts = new Vector3[totalVerts];
        var normals = new Vector3[totalVerts];
        var tangents = new float[totalVerts * 4];
        var colors = new Color[totalVerts];
        var custom0 = new float[totalVerts * 4];
        var custom1 = new float[totalVerts * 4];
        var custom2 = new float[totalVerts * 4];
        var custom3 = new float[totalVerts * 4];
        var uvs = new Vector2[totalVerts];
        var uvs2 = new Vector2[totalVerts];
        var contactAo = new float[gridVerts];
        var wetnessAo = new float[gridVerts];
        // 1-ring padded snow-multiplier grid (pSide = vSide + 2) for world-continuous central-difference CUSTOM2.zw normals.
        int pSide = vSide + 2;
        int pGridVerts = pSide * pSide;
        var paddedCanopyShade = new float[pGridVerts];
        var paddedConiferDeficit = stepM <= 2 ? new float[pGridVerts] : null!;
        var paddedConiferDripBerm = stepM <= 2 ? new float[pGridVerts] : null!;
        var trunkMeltProx = stepM <= 2 ? new float[gridVerts] : null!;
        var paddedObsScourMult = stepM <= 2 ? new float[pGridVerts] : null!;
        var paddedObsLeeMax = stepM <= 2 ? new float[pGridVerts] : null!;
        var paddedObsLeeSum = stepM <= 2 ? new float[pGridVerts] : null!;
        if (paddedObsScourMult != null)
            Array.Fill(paddedObsScourMult, 1.0f);
        var gridHeights = new float[gridVerts];
        var waterSamples = new WaterSample[gridVerts];
        var gridSurfaces = new byte[gridVerts];
        float[] organicFloorWeights = stepM == 1 ? new float[gridVerts] : null!;
        Array.Fill(contactAo, 1.0f);
        Array.Fill(wetnessAo, 1.0f);

        // Single-pass padded elevation + water grid so vertex heights, central-difference normals,
        // padded surface classification (zero redundant 13x SurfaceAt gradient taps!), waterSamples,
        // and EDT 1 m border lookups all reuse one LocalFluvialErosion lookup per grid point.
        int surfPad = stepM == 1 ? 3 : (stepM == 2 ? 1 : 0);
        int hwPad = stepM == 1 ? (surfPad + 2) : (stepM == 2 ? (surfPad + 1) : 1);
        int hSide = vSide + hwPad * 2;
        var paddedHeights = new float[hSide * hSide];
        var paddedWaters = new WaterSample[hSide * hSide];
        for (int hz = 0; hz < hSide; hz++)
        {
            Meter zmH = Meter.Create(minZ + (hz - hwPad) * stepM);
            int hRow = hz * hSide;
            for (int hx = 0; hx < hSide; hx++)
            {
                Meter xmH = Meter.Create(minX + (hx - hwPad) * stepM);
                Meter elevM;
                WaterSample wsH;
                if (isStageAFallback)
                    field.SampleStageAFallbackElevationAndStaticWater(xmH, zmH, out elevM, out wsH);
                else
                    field.SampleElevationAndStaticWater(xmH, zmH, out elevM, out wsH);
                paddedHeights[hRow + hx] = (float)elevM.Meters().ToDisplayDouble();
                paddedWaters[hRow + hx] = wsH;
            }
        }
        float invTwoStepM = 1.0f / (2.0f * stepM);

        // Pre-classify padded surface grid directly from paddedHeights & paddedWaters (zero extra ElevationAt/WaterAt).
        int surfSide = vSide + surfPad * 2;
        byte[] paddedSurfs = surfPad > 0 ? new byte[surfSide * surfSide] : null!;
        if (surfPad > 0)
        {
            int padDelta = hwPad - surfPad;
            for (int sz = 0; sz < surfSide; sz++)
            {
                int hz = sz + padDelta;
                Meter zmS = Meter.Create(minZ + (sz - surfPad) * stepM);
                int sRow = sz * surfSide;
                int hRow = hz * hSide;
                int hRowM1 = (hz - 1) * hSide;
                int hRowP1 = (hz + 1) * hSide;
                int hRowM2 = stepM == 1 ? (hz - 2) * hSide : hRowM1;
                int hRowP2 = stepM == 1 ? (hz + 2) * hSide : hRowP1;

                for (int sx = 0; sx < surfSide; sx++)
                {
                    int hx = sx + padDelta;
                    Meter xmS = Meter.Create(minX + (sx - surfPad) * stepM);
                    int hIdx = hRow + hx;
                    float hC = paddedHeights[hIdx];
                    float dhdx1 = (paddedHeights[hRow + (hx + 1)] - paddedHeights[hRow + (hx - 1)]) * invTwoStepM;
                    float dhdz1 = (paddedHeights[hRowP1 + hx] - paddedHeights[hRowM1 + hx]) * invTwoStepM;
                    float coarseDhDx;
                    float coarseDhDz;
                    float fineSlopePct;
                    float oneMeterSlopePct = MathF.Sqrt(dhdx1 * dhdx1 + dhdz1 * dhdz1) * 100.0f;
                    if (stepM == 1)
                    {
                        float dhdx2 = (paddedHeights[hRow + (hx + 2)] - paddedHeights[hRow + (hx - 2)]) * 0.25f;
                        float dhdz2 = (paddedHeights[hRowP2 + hx] - paddedHeights[hRowM2 + hx]) * 0.25f;
                        coarseDhDx = 0.5f * (dhdx1 + dhdx2);
                        coarseDhDz = 0.5f * (dhdz1 + dhdz2);
                        float maxStepDx = MathF.Max(MathF.Abs(paddedHeights[hRow + (hx + 1)] - hC), MathF.Abs(hC - paddedHeights[hRow + (hx - 1)]));
                        float maxStepDz = MathF.Max(MathF.Abs(paddedHeights[hRowP1 + hx] - hC), MathF.Abs(hC - paddedHeights[hRowM1 + hx]));
                        float localMag = MathF.Sqrt(maxStepDx * maxStepDx + maxStepDz * maxStepDz) * 100.0f;
                        fineSlopePct = 0.5f * (oneMeterSlopePct + localMag);
                    }
                    else
                    {
                        coarseDhDx = dhdx1;
                        coarseDhDz = dhdz1;
                        fineSlopePct = oneMeterSlopePct;
                    }

                    paddedSurfs[sRow + sx] = EncodeSurface(field.ClassifySurfaceAtHeightAndSlopes(
                        xmS, zmS, Meter.Create(hC), in paddedWaters[hIdx],
                        Fraction.Of(coarseDhDx), Fraction.Of(coarseDhDz),
                        Fraction.Of(fineSlopePct), Fraction.Of(oneMeterSlopePct)));
                }
            }
        }

        bool anyVertexWater = false;
        for (int iz = 0; iz < vSide; iz++)
        {
            double lz = iz * stepM;
            double wz = minZ + lz;
            Meter zm = Meter.Create(wz);
            int hRow = (iz + hwPad) * hSide;
            int hRowUp = (iz + hwPad + 1) * hSide;
            int hRowDn = (iz + hwPad - 1) * hSide;
            for (int ix = 0; ix < vSide; ix++)
            {
                double lx = ix * stepM;
                double wx = minX + lx;
                Meter xm = Meter.Create(wx);
                int hx = ix + hwPad;
                float y = paddedHeights[hRow + hx];
                float gx = (paddedHeights[hRow + hx + 1] - paddedHeights[hRow + hx - 1]) * invTwoStepM;
                float gz = (paddedHeights[hRowUp + hx] - paddedHeights[hRowDn + hx]) * invTwoStepM;

                int idx = iz * vSide + ix;
                WaterSample ws = paddedWaters[hRow + hx];
                Color w0;
                Color w1;
                if (surfPad > 0)
                {
                    int psx = ix + surfPad;
                    int psz = iz + surfPad;
                    byte cSurf = paddedSurfs[psz * surfSide + psx];
                    gridSurfaces[idx] = cSurf;
                    SurfaceWeightsFromByte(cSurf, out Color c0, out Color c1);
                    if (stepM == 1)
                    {
                        SurfaceWeightsFromByte(paddedSurfs[psz * surfSide + (psx + 1)], out Color e10, out Color e11);
                        SurfaceWeightsFromByte(paddedSurfs[psz * surfSide + (psx - 1)], out Color w10, out Color w11);
                        SurfaceWeightsFromByte(paddedSurfs[(psz + 1) * surfSide + psx], out Color s10, out Color s11);
                        SurfaceWeightsFromByte(paddedSurfs[(psz - 1) * surfSide + psx], out Color n10, out Color n11);
                        SurfaceWeightsFromByte(paddedSurfs[psz * surfSide + (psx + 2)], out Color e20, out Color e21);
                        SurfaceWeightsFromByte(paddedSurfs[psz * surfSide + (psx - 2)], out Color w20, out Color w21);
                        SurfaceWeightsFromByte(paddedSurfs[(psz + 2) * surfSide + psx], out Color s20, out Color s21);
                        SurfaceWeightsFromByte(paddedSurfs[(psz - 2) * surfSide + psx], out Color n20, out Color n21);
                        w0 = (c0 * 2.0f + (e10 + w10 + s10 + n10) * 0.5f + (e20 + w20 + s20 + n20) * 0.5f) / 6.0f;
                        w1 = (c1 * 2.0f + (e11 + w11 + s11 + n11) * 0.5f + (e21 + w21 + s21 + n21) * 0.5f) / 6.0f;
                    }
                    else
                    {
                        SurfaceWeightsFromByte(paddedSurfs[psz * surfSide + (psx + 1)], out Color e0, out Color e1);
                        SurfaceWeightsFromByte(paddedSurfs[psz * surfSide + (psx - 1)], out Color w_0, out Color w_1);
                        SurfaceWeightsFromByte(paddedSurfs[(psz + 1) * surfSide + psx], out Color s0, out Color s1);
                        SurfaceWeightsFromByte(paddedSurfs[(psz - 1) * surfSide + psx], out Color n0, out Color n1);
                        w0 = (c0 * 2.0f + e0 + w_0 + s0 + n0) / 6.0f;
                        w1 = (c1 * 2.0f + e1 + w_1 + s1 + n1) / 6.0f;
                    }
                }
                else
                {
                    float slopePctLod8 = MathF.Sqrt(gx * gx + gz * gz) * 100.0f;
                    byte cSurf = EncodeSurface(field.ClassifySurfaceAtHeightAndSlopes(
                        xm, zm, Meter.Create(y), in ws,
                        Fraction.Of(gx), Fraction.Of(gz),
                        Fraction.Of(slopePctLod8), Fraction.Of(slopePctLod8)));
                    gridSurfaces[idx] = cSurf;
                    SurfaceWeightsFromByte(cSurf, out Color c0, out Color c1);
                    double tapM = stepM * 0.85;
                    SurfaceWeights(field.SampleMacroSurfaceAt(Meter.Create(wx + tapM), zm), out Color e0, out Color e1);
                    SurfaceWeights(field.SampleMacroSurfaceAt(Meter.Create(wx - tapM), zm), out Color w_0, out Color w_1);
                    SurfaceWeights(field.SampleMacroSurfaceAt(xm, Meter.Create(wz + tapM)), out Color s0, out Color s1);
                    SurfaceWeights(field.SampleMacroSurfaceAt(xm, Meter.Create(wz - tapM)), out Color n0, out Color n1);
                    w0 = (c0 * 2.0f + e0 + w_0 + s0 + n0) / 6.0f;
                    w1 = (c1 * 2.0f + e1 + w_1 + s1 + n1) / 6.0f;
                }
                waterSamples[idx] = ws;
                if (stepM == 1 && (ws.IsSubmerged
                    || ws.WaterDepthMeters > OpenWaterDepthThresholdMeters
                    || ws.WetnessFrac > OpenWaterWetnessThreshold
                    || ws.BedCarveMeters > Meter.Create(0.02)))
                {
                    anyVertexWater = true;
                }
                float wetness = (float)ws.WetnessFrac.ToDisplayDouble();
                if (wetness > 0.02f)
                {
                    float wAo = Math.Clamp(1.0f - 0.26f * wetness, 0.74f, 1.0f);
                    wetnessAo[idx] = wAo;
                    contactAo[idx] = MathF.Min(contactAo[idx], wAo);
                }

                if (stepM == 1)
                {
                    float edgeDist = MathF.Min(MathF.Min(ix, cells - ix), MathF.Min(iz, cells - iz));
                    float borderTaper = edgeDist > 0f ? GodotMath.SmoothStep01(0.0f, 2.5f, edgeDist) : 0f;
                    float surfWeight = 0f;
                    if ((w0.R > 0.5f || w0.G > 0.5f) && wetness <= 0.15f && !ws.IsSubmerged && ws.BedCarveMeters.Meters().ToDisplayDouble() <= 0.04)
                    {
                        int psx = ix + surfPad;
                        int psz = iz + surfPad;
                        int organicCount = 0;
                        byte sE = paddedSurfs[psz * surfSide + (psx + 2)];
                        byte sW = paddedSurfs[psz * surfSide + (psx - 2)];
                        byte sS = paddedSurfs[(psz + 2) * surfSide + psx];
                        byte sN = paddedSurfs[(psz - 2) * surfSide + psx];
                        if (sE == SurfDirt || sE == SurfGrass) organicCount++;
                        if (sW == SurfDirt || sW == SurfGrass) organicCount++;
                        if (sS == SurfDirt || sS == SurfGrass) organicCount++;
                        if (sN == SurfDirt || sN == SurfGrass) organicCount++;
                        float w4 = organicCount * 0.25f;
                        surfWeight = (w4 * w4) * borderTaper;
                    }
                    organicFloorWeights[idx] = surfWeight;
                }

                gridHeights[idx] = y;
                verts[idx] = new Vector3((float)lx, y, (float)lz);
                normals[idx] = new Vector3(-gx, 1.0f, -gz).Normalized();

                Vector3 tan = new Vector3(1.0f, gx, 0.0f).Normalized();
                tangents[idx * 4 + 0] = tan.X;
                tangents[idx * 4 + 1] = tan.Y;
                tangents[idx * 4 + 2] = tan.Z;
                tangents[idx * 4 + 3] = -1.0f;

                uvs[idx] = new Vector2((float)(wx / 8.0), (float)(wz / 8.0));

                colors[idx] = w0;
                custom0[idx * 4 + 0] = w1.R;
                custom0[idx * 4 + 1] = w1.G;
                custom0[idx * 4 + 2] = w1.B;
                custom0[idx * 4 + 3] = w1.A;
                custom1[idx * 4 + 0] = (stepM >= 6 && IsOpenLiquidWater(ws)) ? 0.0f : 6.0f;
            }
        }

        // Compute Euclidean distance to nearest open liquid water (IsSubmerged || WaterDepthMeters > 0.005 m)
        // on a 0.5 m sub-grid for LOD1/LOD2, and a fast 2 m grid for LOD6 so water-edge snow never snaps
        // to binary 0/6 m sawtooth steps.
        const float maxWaterDistM = 6.0f;
        const int edtPadM = 7;
        const float subStepM = 0.5f;
        int side05 = (cellSizeM + edtPadM * 2) * 2 + 1;
        int edtPadSub = edtPadM * 2;
        float[] dist05Smooth = null!;
        bool anyEdtWater = false;
        if (!isStageAFallback && stepM >= 6 && (stepM % 2) == 0)
        {
            bool anyNearWater6 = false;
            for (int k = 0; k < paddedWaters.Length; k++)
            {
                ref readonly WaterSample pw = ref paddedWaters[k];
                if (IsOpenLiquidWater(pw)
                    || pw.WetnessFrac > OpenWaterWetnessThreshold
                    || pw.BedCarveMeters > Meter.Create(0.02))
                {
                    anyNearWater6 = true;
                    break;
                }
            }
            if (!anyNearWater6)
            {
                anyNearWater6 = field.Hydrology.FindNearestStream(
                    Meter.Create(minX + cellSizeM * 0.5),
                    Meter.Create(minZ + cellSizeM * 0.5),
                    Meter.Create(cellSizeM * 0.75 + 6.0)).Found;
            }

            if (anyNearWater6)
            {
                const int edtPad2M = 6;
                const float subStep2M = 2.0f;
                int side2m = (cellSizeM + edtPad2M * 2) / 2 + 1;
                int edtPad2 = edtPad2M / 2;
                const double infSq2 = 1e9;
                var distSq2m = new double[side2m * side2m];
                bool anyOpen2m = false;

                for (int sz = 0; sz < side2m; sz++)
                {
                    int gz = -edtPad2M + sz * 2;
                    Meter zm2 = Meter.Create(minZ + gz);
                    int row2 = sz * side2m;
                    int hgz = (int)MathF.Floor((float)gz / stepM) + hwPad;
                    int hgz0 = Math.Clamp(hgz, 0, hSide - 1);
                    int hgz1 = Math.Clamp(hgz + 1, 0, hSide - 1);
                    for (int sx = 0; sx < side2m; sx++)
                    {
                        int gx = -edtPad2M + sx * 2;
                        bool open;
                        if ((gx % stepM) == 0 && (gz % stepM) == 0)
                        {
                            int hgxExact = gx / stepM + hwPad;
                            int hgzExact = gz / stepM + hwPad;
                            if ((uint)hgxExact < (uint)hSide && (uint)hgzExact < (uint)hSide)
                            {
                                open = IsOpenLiquidWater(paddedWaters[hgzExact * hSide + hgxExact]);
                            }
                            else
                            {
                                open = IsOpenLiquidWater(field.WaterAt(Meter.Create(minX + gx), zm2));
                            }
                        }
                        else
                        {
                            int hgx = (int)MathF.Floor((float)gx / stepM) + hwPad;
                            int hgx0 = Math.Clamp(hgx, 0, hSide - 1);
                            int hgx1 = Math.Clamp(hgx + 1, 0, hSide - 1);
                            WaterSample s00 = paddedWaters[hgz0 * hSide + hgx0];
                            WaterSample s10 = paddedWaters[hgz0 * hSide + hgx1];
                            WaterSample s01 = paddedWaters[hgz1 * hSide + hgx0];
                            WaterSample s11 = paddedWaters[hgz1 * hSide + hgx1];
                            bool check = IsOpenLiquidWater(s00) || IsOpenLiquidWater(s10)
                                      || IsOpenLiquidWater(s01) || IsOpenLiquidWater(s11)
                                      || s00.WetnessFrac > Fraction.Of(0.02) || s10.WetnessFrac > Fraction.Of(0.02)
                                      || s01.WetnessFrac > Fraction.Of(0.02) || s11.WetnessFrac > Fraction.Of(0.02)
                                      || s00.BedCarveMeters > Meter.Create(0.01) || s10.BedCarveMeters > Meter.Create(0.01)
                                      || s01.BedCarveMeters > Meter.Create(0.01) || s11.BedCarveMeters > Meter.Create(0.01);
                            open = check && IsOpenLiquidWater(field.WaterAt(Meter.Create(minX + gx), zm2));
                        }
                        if (open)
                            anyOpen2m = true;
                        distSq2m[row2 + sx] = open ? 0.0 : infSq2;
                    }
                }

                if (anyOpen2m)
                {
                    anyEdtWater = true;
                    Edt2D(distSq2m, side2m, side2m);
                    int len2 = side2m * side2m;
                    var dist2m = new float[len2];
                    for (int k = 0; k < len2; k++)
                        dist2m[k] = MathF.Sqrt((float)distSq2m[k]) * subStep2M;

                    int step2 = stepM / 2;
                    for (int iz = 0; iz < vSide; iz++)
                    {
                        int sz = edtPad2 + iz * step2;
                        int row2 = sz * side2m;
                        for (int ix = 0; ix < vSide; ix++)
                        {
                            int sx = edtPad2 + ix * step2;
                            int cIdx = row2 + sx;
                            int idx = iz * vSide + ix;
                            float distToWaterM = MathF.Min(maxWaterDistM, dist2m[cIdx]);
                            custom1[idx * 4 + 0] = distToWaterM;
                            if (distToWaterM < 6.0f)
                            {
                                float dL = dist2m[cIdx - 1];
                                float dR = dist2m[cIdx + 1];
                                float dD = dist2m[cIdx - side2m];
                                float dU = dist2m[cIdx + side2m];
                                float gxDist = (dR - dL) * 0.25f;
                                float gzDist = (dU - dD) * 0.25f;
                                float lenSq = gxDist * gxDist + gzDist * gzDist;
                                if (lenSq > 1.0f)
                                {
                                    float invLen = 1.0f / MathF.Sqrt(lenSq);
                                    gxDist *= invLen;
                                    gzDist *= invLen;
                                }
                                float gFade = 1.0f - GodotMath.SmoothStep01(5.5f, 6.0f, distToWaterM);
                                custom2[idx * 4 + 0] = gxDist * gFade;
                                custom2[idx * 4 + 1] = gzDist * gFade;
                            }
                        }
                    }
                }
            }
        }
        else if (!isStageAFallback && stepM < 6)
        {
            int detectSide = cellSizeM + 1 + edtPadM * 2;
            var open1m = new bool[detectSide * detectSide];
            var nearWater1m = new bool[detectSide * detectSide];
            bool anyNearWater = false;
            bool anyOpenWater = false;

            const double dynBlockSpan = DynamicWaterField.BlockSpanMeters;
            int dynBx0 = (int)Math.Floor((minX - edtPadM) / dynBlockSpan);
            int dynBx1 = (int)Math.Floor((minX + cellSizeM + edtPadM) / dynBlockSpan);
            int dynBz0 = (int)Math.Floor((minZ - edtPadM) / dynBlockSpan);
            int dynBz1 = (int)Math.Floor((minZ + cellSizeM + edtPadM) / dynBlockSpan);
            int dynBSideX = dynBx1 - dynBx0 + 1;
            int dynBSideZ = dynBz1 - dynBz0 + 1;
            bool[] wetDynBlocks = null!;
            bool hasWetDynBlockInCell = false;
            if (field.DynamicWater.HasActiveBlocks)
            {
                var dynSnaps = new List<DynamicWaterBlockSnapshot>(32);
                field.DynamicWater.CopyActiveBlockSnapshots(dynSnaps);
                for (int s = 0; s < dynSnaps.Count; s++)
                {
                    DynamicWaterBlockSnapshot snap = dynSnaps[s];
                    if (!snap.HasWater) continue;
                    if (snap.Bx < dynBx0 || snap.Bx > dynBx1 || snap.Bz < dynBz0 || snap.Bz > dynBz1) continue;
                    wetDynBlocks ??= new bool[dynBSideX * dynBSideZ];
                    wetDynBlocks[(snap.Bz - dynBz0) * dynBSideX + (snap.Bx - dynBx0)] = true;
                    hasWetDynBlockInCell = true;
                }
            }

            for (int pz = 0; pz < detectSide; pz++)
            {
                int gz = pz - edtPadM;
                Meter zm = Meter.Create(minZ + gz);
                int row = pz * detectSide;
                int dynBz = (int)Math.Floor((minZ + gz) / dynBlockSpan);
                bool validDynZ = hasWetDynBlockInCell && dynBz >= dynBz0 && dynBz <= dynBz1;
                int dynRow = validDynZ ? (dynBz - dynBz0) * dynBSideX : 0;
                for (int px = 0; px < detectSide; px++)
                {
                    int gx = px - edtPadM;
                    WaterSample wsCell;
                    int hgx = gx / stepM + hwPad;
                    int hgz = gz / stepM + hwPad;
                    if ((gx % stepM) == 0 && (gz % stepM) == 0
                        && (uint)hgx < (uint)hSide && (uint)hgz < (uint)hSide)
                    {
                        wsCell = paddedWaters[hgz * hSide + hgx];
                    }
                    else
                    {
                        wsCell = field.WaterAt(Meter.Create(minX + gx), zm);
                    }

                    bool inWetDynBlock = false;
                    if (validDynZ)
                    {
                        int dynBx = (int)Math.Floor((minX + gx) / dynBlockSpan);
                        if (dynBx >= dynBx0 && dynBx <= dynBx1)
                            inWetDynBlock = wetDynBlocks[dynRow + (dynBx - dynBx0)];
                    }

                    bool open = IsOpenLiquidWater(wsCell);
                    if (open)
                    {
                        open1m[row + px] = true;
                        nearWater1m[row + px] = true;
                        anyOpenWater = true;
                        anyNearWater = true;
                    }
                    else if (wsCell.WetnessFrac > OpenWaterWetnessThreshold || inWetDynBlock)
                    {
                        nearWater1m[row + px] = true;
                        anyNearWater = true;
                    }
                }
            }

            if (anyNearWater)
            {
                anyEdtWater = true;
                const double infSq = 1e9;
                var distSq05 = new double[side05 * side05];

                for (int sz = 0; sz < side05; sz++)
                {
                    double wz05 = minZ - edtPadM + sz * subStepM;
                    Meter zm05 = Meter.Create(wz05);
                    int row05 = sz * side05;
                    int pz0 = sz >> 1;
                    int pz1 = Math.Min(detectSide - 1, (sz + 1) >> 1);
                    for (int sx = 0; sx < side05; sx++)
                    {
                        bool open;
                        if ((sx & 1) == 0 && (sz & 1) == 0)
                        {
                            open = open1m[pz0 * detectSide + (sx >> 1)];
                        }
                        else
                        {
                            int px0 = sx >> 1;
                            int px1 = Math.Min(detectSide - 1, (sx + 1) >> 1);
                            bool check = nearWater1m[pz0 * detectSide + px0]
                                      || nearWater1m[pz0 * detectSide + px1]
                                      || nearWater1m[pz1 * detectSide + px0]
                                      || nearWater1m[pz1 * detectSide + px1];
                            if (check)
                            {
                                double wx05 = minX - edtPadM + sx * subStepM;
                                open = IsOpenLiquidWater(field.WaterAt(Meter.Create(wx05), zm05));
                                if (open)
                                    anyOpenWater = true;
                            }
                            else
                            {
                                open = false;
                            }
                        }
                        distSq05[row05 + sx] = open ? 0.0 : infSq;
                    }
                }

                if (anyOpenWater)
                {
                    Edt2D(distSq05, side05, side05);

                    // Nyquist 3x3 Gaussian pre-filtering on the 0.5 m EDT before downsampling to 1 m vertices,
                    // keeping actual open water cells strictly 0.0 so wet-bank channels never smear shut.
                    int len05 = side05 * side05;
                    var dist05 = new float[len05];
                    for (int k = 0; k < len05; k++)
                        dist05[k] = MathF.Sqrt((float)distSq05[k]) * subStepM;

                    dist05Smooth = new float[len05];
                    for (int sz = 0; sz < side05; sz++)
                    {
                        int row05 = sz * side05;
                        if (sz == 0 || sz == side05 - 1)
                        {
                            for (int sx = 0; sx < side05; sx++)
                                dist05Smooth[row05 + sx] = dist05[row05 + sx];
                            continue;
                        }

                        int rowDn = row05 - side05;
                        int rowUp = row05 + side05;
                        dist05Smooth[row05] = dist05[row05];
                        dist05Smooth[row05 + side05 - 1] = dist05[row05 + side05 - 1];
                        for (int sx = 1; sx < side05 - 1; sx++)
                        {
                            int cIdx = row05 + sx;
                            if (dist05[cIdx] <= 1e-6f)
                            {
                                dist05Smooth[cIdx] = 0.0f;
                                continue;
                            }
                            float sum =
                                dist05[rowDn + sx - 1] + 2.0f * dist05[rowDn + sx] + dist05[rowDn + sx + 1] +
                                2.0f * dist05[cIdx - 1] + 4.0f * dist05[cIdx] + 2.0f * dist05[cIdx + 1] +
                                dist05[rowUp + sx - 1] + 2.0f * dist05[rowUp + sx] + dist05[rowUp + sx + 1];
                            dist05Smooth[cIdx] = sum * (1.0f / 16.0f);
                        }
                    }

                    for (int iz = 0; iz < vSide; iz++)
                    {
                        int sz = edtPadSub + iz * stepM * 2;
                        int row05 = sz * side05;
                        for (int ix = 0; ix < vSide; ix++)
                        {
                            int sx = edtPadSub + ix * stepM * 2;
                            int cIdx = row05 + sx;
                            int idx = iz * vSide + ix;
                            float rawDistM = dist05Smooth[cIdx];
                            float distToWaterM = MathF.Min(maxWaterDistM, rawDistM);
                            custom1[idx * 4 + 0] = distToWaterM;

                            if (distToWaterM < 6.0f)
                            {
                                float dL = dist05Smooth[cIdx - 1];
                                float dR = dist05Smooth[cIdx + 1];
                                float dD = dist05Smooth[cIdx - side05];
                                float dU = dist05Smooth[cIdx + side05];
                                // Central difference with h = 0.5 m gives 2 * h = 1.0 m.
                                float gxDist = dR - dL;
                                float gzDist = dU - dD;
                                float lenSq = gxDist * gxDist + gzDist * gzDist;
                                if (lenSq > 1.0f)
                                {
                                    float invLen = 1.0f / MathF.Sqrt(lenSq);
                                    gxDist *= invLen;
                                    gzDist *= invLen;
                                }
                                float gFade = 1.0f - GodotMath.SmoothStep01(5.5f, 6.0f, distToWaterM);
                                custom2[idx * 4 + 0] = gxDist * gFade;
                                custom2[idx * 4 + 1] = gzDist * gFade;
                            }
                        }
                    }
                }
            }
        }

        const int coarseStepM = 3;
        int coarseCells = Math.Max(1, cellSizeM / coarseStepM);
        int coarseSide = coarseCells + 3; // indices 0..coarseCells+2 correspond to -3..cellSizeM+3 m
        float[] coarseCanopyShade = stepM <= 2 ? new float[coarseSide * coarseSide] : null!;

        if (stepM <= 2)
        {
            float[] treeMounds = stepM == 1 ? new float[gridVerts] : null!;
            float[] seepCarves = stepM == 1 ? new float[gridVerts] : null!;

            void AccumulateTreeTerrain(float fx, float fz, float h, float scaleFrac, uint treeHash, bool allowMound, bool isConifer, float deadness)
            {
                if (h < 4.5f)
                    return;
                float canopyStrength = Math.Clamp(0.45f + h * 0.04f, 0.55f, 0.95f);
                bool addMound = allowMound && h >= 5.5f;
                float moundRadius = 0f;
                float moundHeight = 0f;
                if (addMound)
                {
                    moundRadius = 1.6f + ((treeHash >> 4) & 0xFFu) / 255.0f * 1.2f;
                    moundHeight = 0.08f + ((treeHash >> 12) & 0xFFu) / 255.0f * 0.07f;
                }
                float trunkRadiusM = Math.Clamp(0.05f + h * 0.015f * Math.Clamp(scaleFrac, 0.7f, 1.4f), 0.06f, 0.45f);
                float treeReach = MathF.Max(4.6f, MathF.Min(8.0f, h * 0.35f * MathF.Max(0.8f, scaleFrac)));
                Meter treeHeightM = Meter.Create(h);
                Fraction crownScaleF = Fraction.Of(Math.Clamp(scaleFrac, 0.5f, 1.6f));
                Fraction deadnessF = Fraction.Of(Math.Clamp(deadness, 0.0f, 1.0f));
                Meter trunkRadM = Meter.Create(trunkRadiusM);

                int cx0 = Math.Max(0, (int)MathF.Floor((fx - 4.6f) / coarseStepM) + 1);
                int cx1 = Math.Min(coarseSide - 1, (int)MathF.Ceiling((fx + 4.6f) / coarseStepM) + 1);
                int cz0 = Math.Max(0, (int)MathF.Floor((fz - 4.6f) / coarseStepM) + 1);
                int cz1 = Math.Min(coarseSide - 1, (int)MathF.Ceiling((fz + 4.6f) / coarseStepM) + 1);
                for (int cz = cz0; cz <= cz1; cz++)
                {
                    float cdz = (cz - 1) * coarseStepM - fz;
                    int cRow = cz * coarseSide;
                    for (int cx = cx0; cx <= cx1; cx++)
                    {
                        float cdx = (cx - 1) * coarseStepM - fx;
                        float cDist = MathF.Sqrt(cdx * cdx + cdz * cdz);
                        if (cDist >= 4.6f) continue;
                        int cIdx = cRow + cx;
                        coarseCanopyShade[cIdx] = MathF.Min(1.0f, coarseCanopyShade[cIdx] + GodotMath.SmoothFalloff(cDist, 4.6f) * canopyStrength * 0.65f);
                    }
                }

                int x0 = Math.Max(-1, (int)MathF.Floor((fx - treeReach) / stepM));
                int x1 = Math.Min(cells + 1, (int)MathF.Ceiling((fx + treeReach) / stepM));
                int z0 = Math.Max(-1, (int)MathF.Floor((fz - treeReach) / stepM));
                int z1 = Math.Min(cells + 1, (int)MathF.Ceiling((fz + treeReach) / stepM));
                for (int iz = z0; iz <= z1; iz++)
                {
                    float vz = iz * stepM;
                    float dz = vz - fz;
                    bool inZ = iz >= 0 && iz <= cells;
                    for (int ix = x0; ix <= x1; ix++)
                    {
                        float vx = ix * stepM;
                        float dx = vx - fx;
                        float dist = MathF.Sqrt(dx * dx + dz * dz);
                        if (dist >= treeReach) continue;

                        int pIdx = (iz + 1) * pSide + (ix + 1);
                        if (dist < 4.6f)
                        {
                            paddedCanopyShade[pIdx] = MathF.Min(1.0f, paddedCanopyShade[pIdx] + GodotMath.SmoothFalloff(dist, 4.6f) * canopyStrength * 0.65f);
                        }

                        Meter distM = Meter.Create(dist);
                        if (isConifer && paddedConiferDeficit != null)
                        {
                            SnowpackPhysics.ComputeConiferCanopySnowFactors(
                                treeHeightM, crownScaleF, deadnessF, distM,
                                out Fraction deficitFrac, out Fraction bermGainFrac);
                            float deficit = (float)deficitFrac.ToDisplayDouble();
                            float bermGain = (float)bermGainFrac.ToDisplayDouble();
                            if (deficit > 0.0001f)
                                paddedConiferDeficit[pIdx] = MathF.Max(paddedConiferDeficit[pIdx], deficit);
                            if (bermGain > 0.0001f && paddedConiferDripBerm != null)
                                paddedConiferDripBerm[pIdx] = MathF.Max(paddedConiferDripBerm[pIdx], bermGain);
                        }

                        if (!inZ || ix < 0 || ix > cells)
                            continue;

                        int idx = iz * vSide + ix;
                        // Conifer needle-duff collar: litter replaces part of the grass within the crown-drip radius only,
                        // as a smooth, patchy mosaic (max ConiferLitterMaxCover at the trunk), leaving grass, moss, and forbs.
                        float litterRadiusM = Math.Clamp(
                            ConiferLitterRadiusBaseM + ConiferLitterRadiusPerHeightM * h,
                            ConiferLitterRadiusMinM, ConiferLitterRadiusMaxM);
                        if (isConifer && dist < litterRadiusM && colors[idx].R > 0.001f)
                        {
                            float litterPatch = 0.45f + 0.55f * WorldValueNoise01(minX + vx, minZ + vz, ConiferLitterPatchCellM);
                            float duffShift = GodotMath.SmoothFalloff(dist, litterRadiusM) * ConiferLitterMaxCover * litterPatch;
                            float moved = colors[idx].R * duffShift;
                            colors[idx] = new Color(colors[idx].R - moved, colors[idx].G + moved, colors[idx].B, colors[idx].A);
                        }
                        if (trunkMeltProx != null && dist < 3.5f)
                        {
                            float trunkMelt = (float)SnowpackPhysics.ComputeTrunkRadiativeMeltFrac(
                                trunkRadM, distM, Fraction.One).ToDisplayDouble();
                            if (trunkMelt > 0.0001f)
                                trunkMeltProx[idx] = MathF.Max(trunkMeltProx[idx], trunkMelt);
                        }
                        if (dist < 1.9f)
                        {
                            float ao = 1.0f - (1.0f - 0.48f) * GodotMath.SmoothFalloff(dist, 1.9f);
                            contactAo[idx] = MathF.Min(contactAo[idx], ao);
                        }
                        if (addMound && dist < moundRadius)
                        {
                            float edgeDist = MathF.Min(
                                MathF.Min(vx, cellSizeM - vx),
                                MathF.Min(vz, cellSizeM - vz));
                            if (edgeDist > 0f)
                            {
                                float borderTaper = GodotMath.SmoothStep01(0.0f, 2.5f, edgeDist);
                                float moundDelta = GodotMath.SmoothFalloff(dist, moundRadius) * moundHeight * borderTaper * organicFloorWeights[idx];
                                treeMounds[idx] = MathF.Min(0.22f, treeMounds[idx] + moundDelta);
                            }
                        }
                    }
                }
            }

            Fraction winterWindDirX = SnowpackPhysics.PrevailingWinterWindDirXFrac;
            Fraction winterWindDirZ = SnowpackPhysics.PrevailingWinterWindDirZFrac;

            void AccumulateObstacleSnowDrifts(FeatureKind kind, float fx, float fz, float h, float s, float yaw)
            {
                if (!TryGetObstacleDriftSpec(kind, h, s, out double obsW, out double obsL, out double obsH, out double porosity))
                    return;

                float reach = MathF.Min(16.0f, MathF.Max(2.5f, (float)(0.5 * Math.Max(obsW, obsL) + 6.2 * Math.Min(obsH, 2.5))));
                int x0 = Math.Max(-1, (int)MathF.Floor((fx - reach) / stepM));
                int x1 = Math.Min(cells + 1, (int)MathF.Ceiling((fx + reach) / stepM));
                int z0 = Math.Max(-1, (int)MathF.Floor((fz - reach) / stepM));
                int z1 = Math.Min(cells + 1, (int)MathF.Ceiling((fz + reach) / stepM));
                Meter obsXM = Meter.Create(minX + fx);
                Meter obsZM = Meter.Create(minZ + fz);
                Meter obsWM = Meter.Create(obsW);
                Meter obsLM = Meter.Create(obsL);
                Meter obsHM = Meter.Create(obsH);
                Fraction obsPorosity = Fraction.Of(porosity);

                for (int iz = z0; iz <= z1; iz++)
                {
                    float vz = iz * stepM;
                    Meter qzM = Meter.Create(minZ + vz);
                    int pRow = (iz + 1) * pSide;
                    for (int ix = x0; ix <= x1; ix++)
                    {
                        float vx = ix * stepM;
                        int pIdx = pRow + (ix + 1);
                        float mult = (float)SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
                            Meter.Create(minX + vx),
                            qzM,
                            obsXM,
                            obsZM,
                            obsWM,
                            obsLM,
                            obsHM,
                            AngleRad.Radians(yaw),
                            obsPorosity,
                            winterWindDirX,
                            winterWindDirZ,
                            Fraction.Of(paddedCanopyShade[pIdx])).ToDisplayDouble();
                        if (mult < 1.0f)
                        {
                            paddedObsScourMult[pIdx] = MathF.Max(0.25f, paddedObsScourMult[pIdx] * mult);
                        }
                        else if (mult > 1.0f)
                        {
                            float delta = mult - 1.0f;
                            paddedObsLeeSum[pIdx] += delta;
                            if (delta > paddedObsLeeMax[pIdx])
                                paddedObsLeeMax[pIdx] = delta;
                        }
                    }
                }
            }

            if (featuresSnapshot != null)
            {
                foreach (WorldFeature f in featuresSnapshot)
                {
                    float fx = (float)(f.XMeters.Meters().ToDisplayDouble() - minX);
                    float fz = (float)(f.ZMeters.Meters().ToDisplayDouble() - minZ);
                    float h = (float)f.HeightMeters.Meters().ToDisplayDouble();
                    float s = (float)f.ScaleFrac.ToDisplayDouble();

                    switch (f.Kind)
                    {
                        case FeatureKind.ConiferTree:
                        case FeatureKind.DeciduousTree:
                        {
                            if (!IsSiteClearForWoodyOrAspen(field, f.Kind, f.XMeters, f.ZMeters, f.EcoGuild))
                                break;
                            AccumulateTreeTerrain(fx, fz, h, s, StableHash(f.Id), allowMound: stepM == 1, isConifer: f.Kind == FeatureKind.ConiferTree, deadness: (float)f.DeadnessFrac.ToDisplayDouble());
                            break;
                        }
                        case FeatureKind.Boulder:
                        {
                            if (h < 0.7f) break;
                            int x0 = Math.Max(0, (int)MathF.Floor((fx - 1.6f) / stepM));
                            int x1 = Math.Min(cells, (int)MathF.Ceiling((fx + 1.6f) / stepM));
                            int z0 = Math.Max(0, (int)MathF.Floor((fz - 1.6f) / stepM));
                            int z1 = Math.Min(cells, (int)MathF.Ceiling((fz + 1.6f) / stepM));
                            for (int iz = z0; iz <= z1; iz++)
                            {
                                float dz = iz * stepM - fz;
                                for (int ix = x0; ix <= x1; ix++)
                                {
                                    float dx = ix * stepM - fx;
                                    float dist = MathF.Sqrt(dx * dx + dz * dz);
                                    if (dist >= 1.6f) continue;
                                    int idx = iz * vSide + ix;
                                    float ao = 1.0f - (1.0f - 0.50f) * GodotMath.SmoothFalloff(dist, 1.6f);
                                    contactAo[idx] = MathF.Min(contactAo[idx], ao);
                                }
                            }
                            break;
                        }
                        case FeatureKind.DeadfallLog:
                        {
                            float yaw = (float)f.YawRadians.ToDisplayDouble();
                            float halfLen = Math.Clamp(3.6f * s, 3.0f, 4.5f) * 0.5f;
                            float ldx = MathF.Cos(yaw) * halfLen;
                            float ldz = -MathF.Sin(yaw) * halfLen;
                            float ax = fx - ldx, az = fz - ldz;
                            float bx = fx + ldx, bz = fz + ldz;
                            float reach = halfLen + 1.2f;
                            int x0 = Math.Max(0, (int)MathF.Floor((fx - reach) / stepM));
                            int x1 = Math.Min(cells, (int)MathF.Ceiling((fx + reach) / stepM));
                            int z0 = Math.Max(0, (int)MathF.Floor((fz - reach) / stepM));
                            int z1 = Math.Min(cells, (int)MathF.Ceiling((fz + reach) / stepM));
                            for (int iz = z0; iz <= z1; iz++)
                            {
                                float vz = iz * stepM;
                                for (int ix = x0; ix <= x1; ix++)
                                {
                                    float vx = ix * stepM;
                                    float dist = SegmentDistance2D(vx, vz, ax, az, bx, bz);
                                    if (dist >= 1.2f) continue;
                                    int idx = iz * vSide + ix;
                                    float ao = 1.0f - (1.0f - 0.46f) * GodotMath.SmoothFalloff(dist, 1.2f);
                                    contactAo[idx] = MathF.Min(contactAo[idx], ao);
                                }
                            }
                            break;
                        }
                        case FeatureKind.BrushPatch:
                        {
                            if (!IsSiteClearForWoodyOrAspen(field, f.Kind, f.XMeters, f.ZMeters, f.EcoGuild))
                                break;
                            int x0 = Math.Max(0, (int)MathF.Floor((fx - 1.6f) / stepM));
                            int x1 = Math.Min(cells, (int)MathF.Ceiling((fx + 1.6f) / stepM));
                            int z0 = Math.Max(0, (int)MathF.Floor((fz - 1.6f) / stepM));
                            int z1 = Math.Min(cells, (int)MathF.Ceiling((fz + 1.6f) / stepM));
                            for (int iz = z0; iz <= z1; iz++)
                            {
                                float dz = iz * stepM - fz;
                                for (int ix = x0; ix <= x1; ix++)
                                {
                                    float dx = ix * stepM - fx;
                                    float dist = MathF.Sqrt(dx * dx + dz * dz);
                                    if (dist >= 1.6f) continue;
                                    int idx = iz * vSide + ix;
                                    float ao = 1.0f - (1.0f - 0.62f) * GodotMath.SmoothFalloff(dist, 1.6f);
                                    contactAo[idx] = MathF.Min(contactAo[idx], ao);
                                }
                            }
                            break;
                        }
                        case FeatureKind.WaterSeep:
                        {
                            if (stepM != 1)
                                break;
                            float seepScale = Math.Clamp(s, 0.7f, 1.5f);
                            uint seepHash = StableHash(f.Id);
                            float seepSeed = (seepHash & 0xFFFFu) / 65535.0f * MathF.Tau;
                            float maxReach = (1.6f + 0.5f * seepScale) * 1.08f + 1.55f;
                            int x0 = Math.Max(0, (int)MathF.Floor(fx - maxReach));
                            int x1 = Math.Min(cells, (int)MathF.Ceiling(fx + maxReach));
                            int z0 = Math.Max(0, (int)MathF.Floor(fz - maxReach));
                            int z1 = Math.Min(cells, (int)MathF.Ceiling(fz + maxReach));
                            for (int iz = z0; iz <= z1; iz++)
                            {
                                float dz = iz - fz;
                                for (int ix = x0; ix <= x1; ix++)
                                {
                                    float dx = ix - fx;
                                    float dist = MathF.Sqrt(dx * dx + dz * dz);
                                    float ang = MathF.Atan2(dz, dx);
                                    float r0 = (1.6f + 0.5f * seepScale)
                                        * (0.86f + 0.14f * MathF.Sin(3.0f * ang + seepSeed) + 0.08f * MathF.Cos(5.0f * ang));
                                    if (dist >= r0 + 1.50f)
                                        continue;

                                    int idx = iz * vSide + ix;
                                    if (dist < r0)
                                    {
                                        float bowl = GodotMath.SmoothFalloff(dist, r0);
                                        float edgeDist = MathF.Min(MathF.Min(ix, cells - ix), MathF.Min(iz, cells - iz));
                                        float borderTaper = edgeDist > 0f ? GodotMath.SmoothStep01(0.0f, 2.5f, edgeDist) : 0f;
                                        float depth = 0.30f * bowl * borderTaper;
                                        seepCarves[idx] = MathF.Max(seepCarves[idx], depth);
                                    }

                                    float mudBlend = dist <= r0 + 0.55f
                                        ? 1.0f
                                        : GodotMath.SmoothFalloff(dist - (r0 + 0.55f), 0.95f);
                                    float keep = 1.0f - mudBlend;
                                    colors[idx] = new Color(
                                        colors[idx].R * keep,
                                        colors[idx].G * keep,
                                        colors[idx].B * keep,
                                        colors[idx].A * keep);
                                    int c4 = idx * 4;
                                    custom0[c4 + 0] *= keep;
                                    custom0[c4 + 1] *= keep;
                                    custom0[c4 + 2] *= keep;
                                    custom0[c4 + 3] = custom0[c4 + 3] * keep + mudBlend;

                                    float aoFalloff = dist <= r0 * 0.75f
                                        ? 1.0f
                                        : GodotMath.SmoothFalloff(dist - r0 * 0.75f, r0 + 1.50f - r0 * 0.75f);
                                    float ao = 1.0f - (1.0f - 0.48f) * aoFalloff;
                                    contactAo[idx] = MathF.Min(contactAo[idx], ao);
                                }
                            }
                            break;
                        }
                    }
                }
            }

            if (borderTrees != null)
            {
                for (int i = 0; i < borderTrees.Length; i++)
                {
                    BorderTreeSample bt = borderTrees[i];
                    AccumulateTreeTerrain(bt.LocalX, bt.LocalZ, bt.HeightM, bt.ScaleFrac, 0u, allowMound: false, isConifer: bt.IsConifer, deadness: bt.Deadness);
                }
            }

            // Evaluate Tabler (1975/2003) obstacle windward scour & lee snowdrift tails after canopyShade is complete.
            if (featuresSnapshot != null)
            {
                foreach (WorldFeature f in featuresSnapshot)
                {
                    if (f.Kind is not (FeatureKind.Boulder or FeatureKind.RockOverhang or FeatureKind.DeadfallLog or FeatureKind.BrushPatch))
                        continue;
                    if (f.Kind == FeatureKind.Boulder && f.IsExhumedLagBoulder && f.HeightMeters.Meters().ToDisplayDouble() < 0.35)
                        continue;
                    if (!IsSiteClearForWoodyOrAspen(field, f.Kind, f.XMeters, f.ZMeters, f.EcoGuild))
                        continue;

                    float fx = (float)(f.XMeters.Meters().ToDisplayDouble() - minX);
                    float fz = (float)(f.ZMeters.Meters().ToDisplayDouble() - minZ);
                    float h = (float)f.HeightMeters.Meters().ToDisplayDouble();
                    float s = (float)f.ScaleFrac.ToDisplayDouble();
                    float yaw = f.Kind is FeatureKind.DeadfallLog or FeatureKind.RockOverhang
                        ? (float)f.YawRadians.ToDisplayDouble()
                        : 0f;
                    AccumulateObstacleSnowDrifts(f.Kind, fx, fz, h, s, yaw);
                }
            }
            if (borderObstacles != null)
            {
                for (int i = 0; i < borderObstacles.Length; i++)
                {
                    BorderObstacleSample bo = borderObstacles[i];
                    AccumulateObstacleSnowDrifts(bo.Kind, bo.LocalX, bo.LocalZ, bo.HeightM, bo.ScaleFrac, bo.YawRadians);
                }
            }

            if (stepM == 1)
            {
                for (int iz = 0; iz < vSide; iz++)
                {
                    double wz = minZ + iz;
                    int row = iz * vSide;
                    for (int ix = 0; ix < vSide; ix++)
                    {
                        int i = row + ix;
                        WaterSample ws = waterSamples[i];
                        float distToWaterM = custom1[i * 4 + 0];
                        bool nearStream = distToWaterM < 2.5f
                            || ws.WetnessFrac.ToDisplayDouble() > 0.15
                            || ws.BedCarveMeters.Meters().ToDisplayDouble() > 0.04;
                        float bankFade = nearStream ? 0.0f : GodotMath.SmoothStep01(2.5f, 3.5f, distToWaterM);
                        float hummock = (organicFloorWeights[i] > 0f && bankFade > 0f)
                            ? organicFloorWeights[i] * bankFade * SampleForestFloorHummockNoiseM(minX + ix, wz)
                            : 0f;
                        float mound = seepCarves[i] > 0f ? 0f : treeMounds[i] * bankFade;
                        float delta = hummock + mound - seepCarves[i];
                        if (delta != 0f)
                            verts[i] = new Vector3(verts[i].X, verts[i].Y + delta, verts[i].Z);
                    }
                }

                float SampleBorderTapY(int gx, int gz)
                {
                    if (gx >= 0 && gx <= cells && gz >= 0 && gz <= cells)
                        return verts[gz * vSide + gx].Y;

                    float baseH = paddedHeights[(gz + hwPad) * hSide + (gx + hwPad)];
                    if (dist05Smooth != null)
                    {
                        float dWater = dist05Smooth[(edtPadSub + gz * 2) * side05 + (edtPadSub + gx * 2)];
                        if (dWater < 2.5f)
                            return baseH;
                    }

                    int psx = gx + surfPad;
                    int psz = gz + surfPad;
                    byte cSurf = paddedSurfs[psz * surfSide + psx];
                    if (cSurf != SurfDirt && cSurf != SurfGrass)
                        return baseH;

                    int organicCount = 0;
                    byte sE = paddedSurfs[psz * surfSide + (psx + 2)];
                    byte sW = paddedSurfs[psz * surfSide + (psx - 2)];
                    byte sS = paddedSurfs[(psz + 2) * surfSide + psx];
                    byte sN = paddedSurfs[(psz - 2) * surfSide + psx];
                    if (sE == SurfDirt || sE == SurfGrass) organicCount++;
                    if (sW == SurfDirt || sW == SurfGrass) organicCount++;
                    if (sS == SurfDirt || sS == SurfGrass) organicCount++;
                    if (sN == SurfDirt || sN == SurfGrass) organicCount++;
                    float w4 = organicCount * 0.25f;
                    float orgW = w4 * w4;
                    if (orgW <= 0f)
                        return baseH;

                    float bankFade = 1.0f;
                    if (dist05Smooth != null)
                    {
                        float dWater = dist05Smooth[(edtPadSub + gz * 2) * side05 + (edtPadSub + gx * 2)];
                        bankFade = GodotMath.SmoothStep01(2.5f, 3.5f, dWater);
                    }
                    return baseH + orgW * bankFade * SampleForestFloorHummockNoiseM(minX + gx, minZ + gz);
                }

                // Recompute vertex normals & tangents after forest-floor micro-hummock, tree-mound, and seep displacement.
                for (int iz = 0; iz < vSide; iz++)
                {
                    for (int ix = 0; ix < vSide; ix++)
                    {
                        int idx = iz * vSide + ix;
                        float gx = (SampleBorderTapY(ix + 1, iz) - SampleBorderTapY(ix - 1, iz)) * 0.5f;
                        float gz = (SampleBorderTapY(ix, iz + 1) - SampleBorderTapY(ix, iz - 1)) * 0.5f;

                        normals[idx] = new Vector3(-gx, 1.0f, -gz).Normalized();
                        Vector3 tan = new Vector3(1.0f, gx, 0.0f).Normalized();
                        tangents[idx * 4 + 0] = tan.X;
                        tangents[idx * 4 + 1] = tan.Y;
                        tangents[idx * 4 + 2] = tan.Z;
                        tangents[idx * 4 + 3] = -1.0f;
                    }
                }

                for (int i = 0; i < gridVerts; i++)
                    gridHeights[i] = verts[i].Y;
            }
        }

        // Sample SnowTran-3D + Winstral Sx topographic snowdrift multiplier on a 10x10 (L1 = 6 m) grid
        // for LOD1/LOD2, and skip completely on LOD6 (stepM >= 6, using 1.0f), then compute totalSnowMult
        // on the 1-ring padded grid so CUSTOM2.zw uses world-continuous central differences.
        var paddedTotalSnowMult = new float[pGridVerts];
        if (stepM <= 2)
        {
            const int topoStepM = 6;
            int topoCells = Math.Max(1, cellSizeM / topoStepM);
            int topoSide = topoCells + 1;
            var coarseTopo = new float[topoSide * topoSide];
            for (int tz = 0; tz < topoSide; tz++)
            {
                float lz = tz * topoStepM;
                Meter zm = Meter.Create(minZ + lz);
                int tRow = tz * topoSide;
                int cRow = (tz * 2 + 1) * coarseSide;
                for (int tx = 0; tx < topoSide; tx++)
                {
                    float lx = tx * topoStepM;
                    float fade = ComputeLod2Fade(lx, lz, cellSizeM, stepM, outerLod2EdgeMask);
                    float shade = coarseCanopyShade[cRow + (tx * 2 + 1)] * fade;
                    coarseTopo[tRow + tx] = (float)SnowpackPhysics.ComputeTopographicDriftMultiplierFrac(
                        field, null, Meter.Create(minX + lx), zm, Fraction.Of(shade)).ToDisplayDouble();
                }
            }

            float invTopoStep = 1.0f / topoStepM;
            for (int iz = -1; iz <= cells + 1; iz++)
            {
                float vz = iz * stepM;
                float fz = Math.Clamp(vz * invTopoStep, 0.0f, (float)topoCells);
                int tz0 = Math.Min(topoSide - 2, (int)MathF.Floor(fz));
                int tz1 = tz0 + 1;
                float tz = fz - tz0;
                int tRow0 = tz0 * topoSide;
                int tRow1 = tz1 * topoSide;
                int pz = iz + 1;
                int pRow = pz * pSide;
                bool inZ = iz >= 0 && iz <= cells;
                for (int ix = -1; ix <= cells + 1; ix++)
                {
                    float vx = ix * stepM;
                    float fx = Math.Clamp(vx * invTopoStep, 0.0f, (float)topoCells);
                    int tx0 = Math.Min(topoSide - 2, (int)MathF.Floor(fx));
                    int tx1 = tx0 + 1;
                    float tx = fx - tx0;
                    float v00 = coarseTopo[tRow0 + tx0];
                    float v10 = coarseTopo[tRow0 + tx1];
                    float v01 = coarseTopo[tRow1 + tx0];
                    float v11 = coarseTopo[tRow1 + tx1];
                    float top = v00 + (v10 - v00) * tx;
                    float bot = v01 + (v11 - v01) * tx;
                    float topoVal = top + (bot - top) * tz;

                    int px = ix + 1;
                    int pIdx = pRow + px;
                    float lod2Fade = ComputeLod2Fade(vx, vz, cellSizeM, stepM, outerLod2EdgeMask);
                    float deficit = paddedConiferDeficit != null ? paddedConiferDeficit[pIdx] * lod2Fade : 0f;
                    float bermGain = paddedConiferDripBerm != null ? paddedConiferDripBerm[pIdx] * lod2Fade : 0f;

                    float obsMultRaw = 1.0f;
                    if (paddedObsScourMult != null)
                    {
                        float leeAdd = paddedObsLeeMax[pIdx] + 0.35f * (paddedObsLeeSum[pIdx] - paddedObsLeeMax[pIdx]);
                        obsMultRaw = Math.Clamp(paddedObsScourMult[pIdx] + MathF.Min(1.15f, leeAdd), 0.25f, 2.15f);
                    }
                    float obsMult = 1.0f + (obsMultRaw - 1.0f) * lod2Fade;
                    float emergentDriftMult = Math.Clamp(topoVal * obsMult, 0.15f, 2.15f);
                    float treeWellFactor = MathF.Max(0.08f, 1.0f - deficit + bermGain);
                    paddedTotalSnowMult[pIdx] = emergentDriftMult * treeWellFactor;

                    if (inZ && ix >= 0 && ix <= cells)
                    {
                        int i = iz * vSide + ix;
                        float ao = lod2Fade < 0.9999f
                            ? wetnessAo[i] + (contactAo[i] - wetnessAo[i]) * lod2Fade
                            : contactAo[i];
                        uvs2[i] = new Vector2(ao, paddedCanopyShade[pIdx] * lod2Fade);
                        custom1[i * 4 + 1] = deficit;
                        custom1[i * 4 + 2] = bermGain;
                        custom1[i * 4 + 3] = emergentDriftMult;
                        custom3[i * 4 + 0] = trunkMeltProx != null ? trunkMeltProx[i] * lod2Fade : 0f;
                    }
                }
            }
        }
        else
        {
            for (int iz = -1; iz <= cells + 1; iz++)
            {
                int pRow = (iz + 1) * pSide;
                bool inZ = iz >= 0 && iz <= cells;
                for (int ix = -1; ix <= cells + 1; ix++)
                {
                    const float emergentDriftMult = 1.0f;
                    paddedTotalSnowMult[pRow + (ix + 1)] = emergentDriftMult;

                    if (inZ && ix >= 0 && ix <= cells)
                    {
                        int i = iz * vSide + ix;
                        uvs2[i] = new Vector2(contactAo[i], 0f);
                        custom1[i * 4 + 1] = 0f;
                        custom1[i * 4 + 2] = 0f;
                        custom1[i * 4 + 3] = emergentDriftMult;
                    }
                }
            }
        }

        // World-continuous central-difference spatial gradient of totalSnowMult (CUSTOM2.zw) for analytical snow surface normals.
        float invTwoStep = 1.0f / (2.0f * stepM);
        for (int iz = 0; iz < vSide; iz++)
        {
            int pz = iz + 1;
            int pRow = pz * pSide;
            int pRowDn = (pz - 1) * pSide;
            int pRowUp = (pz + 1) * pSide;
            int row = iz * vSide;
            for (int ix = 0; ix < vSide; ix++)
            {
                int px = ix + 1;
                int c4 = (row + ix) * 4;
                custom2[c4 + 2] = (paddedTotalSnowMult[pRow + px + 1] - paddedTotalSnowMult[pRow + px - 1]) * invTwoStep;
                custom2[c4 + 3] = (paddedTotalSnowMult[pRowUp + px] - paddedTotalSnowMult[pRowDn + px]) * invTwoStep;
            }
        }

        // Stitch LOD1 (1 m) outer boundary edges facing LOD2+ (>= 2 m) neighbors onto the exact 2 m chord
        // (step = 2 vertices), and LOD2 (2 m) outer boundary edges facing LOD6 (6 m) neighbors onto the 6 m chord
        // (step = 3 vertices) so 1 m <-> 2 m <-> 6 m transitions are crack-free with zero T-junction gaps.
        if (stepM == 1 && outerLod2EdgeMask != 0 && (cells % 2) == 0)
        {
            // West edge (ix = 0, bit 0)
            if ((outerLod2EdgeMask & (1 << 0)) != 0)
            {
                for (int iz = 0; iz < cells; iz += 2)
                {
                    int i0 = iz * vSide;
                    int i2 = (iz + 2) * vSide;
                    int i1 = (iz + 1) * vSide;
                    verts[i1].Y = gridHeights[i1] = 0.5f * (verts[i0].Y + verts[i2].Y);
                }
            }
            // East edge (ix = cells, bit 1)
            if ((outerLod2EdgeMask & (1 << 1)) != 0)
            {
                for (int iz = 0; iz < cells; iz += 2)
                {
                    int i0 = iz * vSide + cells;
                    int i2 = (iz + 2) * vSide + cells;
                    int i1 = (iz + 1) * vSide + cells;
                    verts[i1].Y = gridHeights[i1] = 0.5f * (verts[i0].Y + verts[i2].Y);
                }
            }
            // North edge (iz = 0, bit 2)
            if ((outerLod2EdgeMask & (1 << 2)) != 0)
            {
                for (int ix = 0; ix < cells; ix += 2)
                    verts[ix + 1].Y = gridHeights[ix + 1] = 0.5f * (verts[ix].Y + verts[ix + 2].Y);
            }
            // South edge (iz = cells, bit 3)
            if ((outerLod2EdgeMask & (1 << 3)) != 0)
            {
                int row = cells * vSide;
                for (int ix = 0; ix < cells; ix += 2)
                    verts[row + ix + 1].Y = gridHeights[row + ix + 1] = 0.5f * (verts[row + ix].Y + verts[row + ix + 2].Y);
            }
        }
        else if (stepM == 2 && outerLod2EdgeMask != 0 && (cells % 3) == 0)
        {
            // West edge (ix = 0, bit 0)
            if ((outerLod2EdgeMask & (1 << 0)) != 0)
            {
                for (int iz = 0; iz < cells; iz += 3)
                {
                    int i0 = iz * vSide;
                    int i3 = (iz + 3) * vSide;
                    float y0 = verts[i0].Y;
                    float y3 = verts[i3].Y;
                    int i1 = (iz + 1) * vSide;
                    int i2 = (iz + 2) * vSide;
                    verts[i1].Y = gridHeights[i1] = y0 + (y3 - y0) * (1.0f / 3.0f);
                    verts[i2].Y = gridHeights[i2] = y0 + (y3 - y0) * (2.0f / 3.0f);
                }
            }
            // East edge (ix = cells, bit 1)
            if ((outerLod2EdgeMask & (1 << 1)) != 0)
            {
                for (int iz = 0; iz < cells; iz += 3)
                {
                    int i0 = iz * vSide + cells;
                    int i3 = (iz + 3) * vSide + cells;
                    float y0 = verts[i0].Y;
                    float y3 = verts[i3].Y;
                    int i1 = (iz + 1) * vSide + cells;
                    int i2 = (iz + 2) * vSide + cells;
                    verts[i1].Y = gridHeights[i1] = y0 + (y3 - y0) * (1.0f / 3.0f);
                    verts[i2].Y = gridHeights[i2] = y0 + (y3 - y0) * (2.0f / 3.0f);
                }
            }
            // North edge (iz = 0, bit 2)
            if ((outerLod2EdgeMask & (1 << 2)) != 0)
            {
                for (int ix = 0; ix < cells; ix += 3)
                {
                    int i0 = ix;
                    int i3 = ix + 3;
                    float y0 = verts[i0].Y;
                    float y3 = verts[i3].Y;
                    verts[ix + 1].Y = gridHeights[ix + 1] = y0 + (y3 - y0) * (1.0f / 3.0f);
                    verts[ix + 2].Y = gridHeights[ix + 2] = y0 + (y3 - y0) * (2.0f / 3.0f);
                }
            }
            // South edge (iz = cells, bit 3)
            if ((outerLod2EdgeMask & (1 << 3)) != 0)
            {
                int row = cells * vSide;
                for (int ix = 0; ix < cells; ix += 3)
                {
                    int i0 = row + ix;
                    int i3 = row + ix + 3;
                    float y0 = verts[i0].Y;
                    float y3 = verts[i3].Y;
                    verts[row + ix + 1].Y = gridHeights[row + ix + 1] = y0 + (y3 - y0) * (1.0f / 3.0f);
                    verts[row + ix + 2].Y = gridHeights[row + ix + 2] = y0 + (y3 - y0) * (2.0f / 3.0f);
                }
            }
        }

        // Skirt indices: north (iz=0), south (iz=cells), west (ix=0), east (ix=cells)
        int skirtStart = gridVerts;
        for (int i = 0; i < vSide; i++)
        {
            CopySkirtVertex(i, skirtStart + i, verts, normals, tangents, colors, custom0, custom1, custom2, custom3, uvs, uvs2);
            CopySkirtVertex(cells * vSide + i, skirtStart + vSide + i, verts, normals, tangents, colors, custom0, custom1, custom2, custom3, uvs, uvs2);
            CopySkirtVertex(i * vSide, skirtStart + vSide * 2 + i, verts, normals, tangents, colors, custom0, custom1, custom2, custom3, uvs, uvs2);
            CopySkirtVertex(i * vSide + cells, skirtStart + vSide * 3 + i, verts, normals, tangents, colors, custom0, custom1, custom2, custom3, uvs, uvs2);
        }

        var indices = new List<int>(cells * cells * 6 + cells * 4 * 6);
        for (int iz = 0; iz < cells; iz++)
        {
            for (int ix = 0; ix < cells; ix++)
            {
                int a = iz * vSide + ix;
                int b = a + 1;
                int c = a + vSide;
                int d = c + 1;
                if (ShouldFlipQuadDiagonalAD(verts[a].Y, verts[b].Y, verts[c].Y, verts[d].Y))
                {
                    indices.Add(a); indices.Add(b); indices.Add(d);
                    indices.Add(a); indices.Add(d); indices.Add(c);
                }
                else
                {
                    indices.Add(a); indices.Add(b); indices.Add(c);
                    indices.Add(b); indices.Add(d); indices.Add(c);
                }
            }
        }

        for (int i = 0; i < cells; i++)
        {
            // North edge skirt
            AddSkirtQuad(indices, i, i + 1, skirtStart + i, skirtStart + i + 1);
            // South edge skirt
            AddSkirtQuad(indices, cells * vSide + i + 1, cells * vSide + i,
                skirtStart + vSide + i + 1, skirtStart + vSide + i);
            // West edge skirt
            AddSkirtQuad(indices, (i + 1) * vSide, i * vSide,
                skirtStart + vSide * 2 + i + 1, skirtStart + vSide * 2 + i);
            // East edge skirt
            AddSkirtQuad(indices, i * vSide + cells, (i + 1) * vSide + cells,
                skirtStart + vSide * 3 + i, skirtStart + vSide * 3 + i + 1);
        }

        output.Verts = verts;
        output.Normals = normals;
        output.Tangents = tangents;
        output.Colors = colors;
        output.Custom0 = custom0;
        output.Custom1 = custom1;
        output.Custom2 = custom2;
        output.Custom3 = custom3;
        output.Uvs = uvs;
        output.Uvs2 = uvs2;
        output.Indices = indices.ToArray();
        output.GridHeights = gridHeights;
        output.GridSurfaces = gridSurfaces;
        BuildCellWaterSurfaceMesh(field, vSide, cells, stepM, minX, minZ, gridHeights, waterSamples, output, isStageAFallback);
        if (stepM == 1)
        {
            output.GridWaterSamples = waterSamples;
            output.CellHasAnyWater = anyVertexWater
                || anyEdtWater
                || (output.WaterIndices != null && output.WaterIndices.Length > 0);
        }
    }

    private static bool IsStandingWater(WaterSample ws)
        => ws.IsSubmerged && (ws.Kind == WaterKind.Lake || ws.Kind == WaterKind.Tarn);

    private static bool IsActiveSurfaceWater(WaterSample ws)
        => ws.IsSubmerged && ws.Kind != WaterKind.None && ws.WaterDepthMeters > Meter.Create(0.004);

    /// <summary>
    /// Builds ONE unified physical water-surface heightfield mesh covering all active surface water
    /// (rivers, creeks, rills, lakes, and tarns) directly from authoritative <see cref="WaterSample"/>
    /// elevations intersecting the carved terrain bed, with 1-ring dry bank edges tucked cleanly below terrain.
    /// </summary>
    private static void BuildCellWaterSurfaceMesh(
        TerrainField field, int vSide, int cells, int stepM, double minX, double minZ,
        float[] gridHeights, WaterSample[] waterSamples, PreparedCell output, bool isStageAFallback = false)
    {
        bool anyWater = false;
        bool anyStanding = false;
        int gridVerts = vSide * vSide;
        for (int i = 0; i < gridVerts; i++)
        {
            if (IsActiveSurfaceWater(waterSamples[i]))
            {
                anyWater = true;
                if (IsStandingWater(waterSamples[i]))
                    anyStanding = true;
            }
        }
        output.HasStandingWater = anyStanding;
        if (!anyWater)
            return;

        // Track which vertices belong to at least one wetted cell (active water + 1-ring shoreline bank tuck).
        var usedVert = new bool[gridVerts];
        var cellMask = new bool[cells * cells];
        int wettedCells = 0;
        for (int iz = 0; iz < cells; iz++)
        {
            int row = iz * vSide;
            int crow = iz * cells;
            for (int ix = 0; ix < cells; ix++)
            {
                int i00 = row + ix;
                int i10 = i00 + 1;
                int i01 = i00 + vSide;
                int i11 = i01 + 1;
                if (IsActiveSurfaceWater(waterSamples[i00]) || IsActiveSurfaceWater(waterSamples[i10])
                    || IsActiveSurfaceWater(waterSamples[i01]) || IsActiveSurfaceWater(waterSamples[i11]))
                {
                    cellMask[crow + ix] = true;
                    usedVert[i00] = true;
                    usedVert[i10] = true;
                    usedVert[i01] = true;
                    usedVert[i11] = true;
                    wettedCells++;
                }
            }
        }
        if (wettedCells == 0)
            return;

        var waterY = new float[gridVerts];
        var waterDepth = new float[gridVerts];
        var waterSpeed = new float[gridVerts];
        var waterFroude = new float[gridVerts];
        var waterAlpha = new float[gridVerts];
        var waterVel = new Vector2[gridVerts];

        static float SampleWaterSurfaceY(WaterSample wsLocal)
            => (float)wsLocal.WaterSurfaceMeters.Meters().ToDisplayDouble();

        for (int iz = 0; iz < vSide; iz++)
        {
            int row = iz * vSide;
            for (int ix = 0; ix < vSide; ix++)
            {
                int idx = row + ix;
                if (!usedVert[idx]) continue;

                WaterSample ws = waterSamples[idx];
                float bedY = gridHeights[idx];
                if (IsActiveSurfaceWater(ws))
                {
                    float wy = SampleWaterSurfaceY(ws);
                    float geomDepth = MathF.Max(0.0f, wy - bedY);
                    float sampleDepth = (float)ws.WaterDepthMeters.Meters().ToDisplayDouble();
                    float depth = MathF.Max(geomDepth, sampleDepth);
                    float spd = (float)ws.CurrentSpeedMps.Mps().ToDisplayDouble();
                    waterY[idx] = wy;
                    waterDepth[idx] = depth;
                    waterSpeed[idx] = spd;
                    waterFroude[idx] = (float)ws.FroudeNumber.Number().ToDisplayDouble();
                    waterAlpha[idx] = GodotMath.SmoothStep01(0.004f, 0.045f, depth);
                    waterVel[idx] = new Vector2(
                        (float)ws.FlowDirX.ToDisplayDouble() * spd,
                        (float)ws.FlowDirZ.ToDisplayDouble() * spd);
                }
                else
                {
                    float sumY = 0f, sumSpd = 0f, sumFr = 0f, sumVx = 0f, sumVz = 0f;
                    int cnt = 0;
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        int nz = iz + dz;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = ix + dx;
                            WaterSample nb;
                            if (nx >= 0 && nx < vSide && nz >= 0 && nz < vSide)
                            {
                                nb = waterSamples[nz * vSide + nx];
                            }
                            else if (isStageAFallback)
                            {
                                field.SampleStageAFallbackElevationAndStaticWater(
                                    Meter.Create(minX + nx * stepM), Meter.Create(minZ + nz * stepM), out _, out nb);
                            }
                            else
                            {
                                nb = field.SampleStaticWater(Meter.Create(minX + nx * stepM), Meter.Create(minZ + nz * stepM));
                            }
                            if (!IsActiveSurfaceWater(nb)) continue;
                            float nSpd = (float)nb.CurrentSpeedMps.Mps().ToDisplayDouble();
                            sumY += SampleWaterSurfaceY(nb);
                            sumSpd += nSpd;
                            sumFr += (float)nb.FroudeNumber.Number().ToDisplayDouble();
                            sumVx += (float)nb.FlowDirX.ToDisplayDouble() * nSpd;
                            sumVz += (float)nb.FlowDirZ.ToDisplayDouble() * nSpd;
                            cnt++;
                        }
                    }
                    // Keep dry shoreline vertices level into rising cutbanks and strictly >= 8 cm below
                    // low/flat dry banks so water intersects terrain organically with zero bank-sheen lip or flat bar.
                    float estY = cnt > 0 ? (sumY / cnt) : (bedY - 0.08f);
                    waterY[idx] = MathF.Min(estY, bedY - 0.08f);
                    waterDepth[idx] = 0.0f;
                    waterSpeed[idx] = cnt > 0 ? sumSpd / cnt : 0f;
                    waterFroude[idx] = cnt > 0 ? sumFr / cnt : 0f;
                    waterAlpha[idx] = 0.0f;
                    waterVel[idx] = cnt > 0 ? new Vector2(sumVx / cnt, sumVz / cnt) : Vector2.Zero;
                }
            }
        }

        // Pack only used water vertices with unclamped RgbaFloat Custom0 and consistent world normals.
        var remap = new int[gridVerts];
        Array.Fill(remap, -1);
        var wVerts = new List<Vector3>(wettedCells * 2);
        var wNormals = new List<Vector3>(wettedCells * 2);
        var wCustom0 = new List<float>(wettedCells * 8);
        var wUvs = new List<Vector2>(wettedCells * 2);
        var wUvs2 = new List<Vector2>(wettedCells * 2);

        float SampleWaterNeighborY(int gxIdx, int gzIdx, float fallbackY)
        {
            if (gxIdx >= 0 && gxIdx < vSide && gzIdx >= 0 && gzIdx < vSide)
            {
                int nIdx = gzIdx * vSide + gxIdx;
                if (usedVert[nIdx])
                    return waterY[nIdx];
            }
            double nwx = minX + gxIdx * stepM;
            double nwz = minZ + gzIdx * stepM;
            Meter nwxM = Meter.Create(nwx);
            Meter nwzM = Meter.Create(nwz);
            WaterSample nws;
            if (isStageAFallback)
                field.SampleStageAFallbackElevationAndStaticWater(nwxM, nwzM, out _, out nws);
            else
                nws = field.SampleStaticWater(nwxM, nwzM);
            if (IsActiveSurfaceWater(nws))
                return SampleWaterSurfaceY(nws);

            float sY = 0f;
            int sCnt = 0;
            for (int dz = -1; dz <= 1; dz++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    Meter sWxM = Meter.Create(nwx + dx * stepM);
                    Meter sWzM = Meter.Create(nwz + dz * stepM);
                    WaterSample nb;
                    if (isStageAFallback)
                        field.SampleStageAFallbackElevationAndStaticWater(sWxM, sWzM, out _, out nb);
                    else
                        nb = field.SampleStaticWater(sWxM, sWzM);
                    if (!IsActiveSurfaceWater(nb)) continue;
                    sY += SampleWaterSurfaceY(nb);
                    sCnt++;
                }
            }
            if (sCnt <= 0)
                return fallbackY;
            float nbBedY;
            if (isStageAFallback)
            {
                field.SampleStageAFallbackElevationAndStaticWater(nwxM, nwzM, out Meter nbBedM, out _);
                nbBedY = (float)nbBedM.Meters().ToDisplayDouble();
            }
            else
            {
                nbBedY = (float)field.ElevationAt(nwxM, nwzM).Meters().ToDisplayDouble();
            }
            return MathF.Min(sY / sCnt, nbBedY - 0.08f);
        }

        for (int iz = 0; iz < vSide; iz++)
        {
            float lz = iz * stepM;
            double wz = minZ + lz;
            int row = iz * vSide;
            for (int ix = 0; ix < vSide; ix++)
            {
                int idx = row + ix;
                if (!usedVert[idx]) continue;

                float lx = ix * stepM;
                double wx = minX + lx;
                float yC = waterY[idx];

                // Identical neighbor evaluator on interior and cell borders so shoreline/reach normals never seam.
                float yL = SampleWaterNeighborY(ix - 1, iz, yC);
                float yR = SampleWaterNeighborY(ix + 1, iz, yC);
                float yU = SampleWaterNeighborY(ix, iz - 1, yC);
                float yD = SampleWaterNeighborY(ix, iz + 1, yC);
                float gx = (yR - yL) / (2.0f * stepM);
                float gz = (yD - yU) / (2.0f * stepM);
                Vector3 nrm = new Vector3(-gx, 1.0f, -gz).Normalized();

                remap[idx] = wVerts.Count;
                wVerts.Add(new Vector3(lx, waterY[idx], lz));
                wNormals.Add(nrm);
                wCustom0.Add(waterDepth[idx]);
                wCustom0.Add(waterSpeed[idx]);
                wCustom0.Add(waterFroude[idx]);
                wCustom0.Add(waterAlpha[idx]);
                wUvs.Add(new Vector2((float)(wx / 8.0), (float)(wz / 8.0)));
                wUvs2.Add(waterVel[idx]);
            }
        }

        var wIndices = new List<int>(wettedCells * 6);
        float maxQuadJumpY = MathF.Max(2.2f, 2.0f * stepM);
        for (int iz = 0; iz < cells; iz++)
        {
            int row = iz * vSide;
            int crow = iz * cells;
            for (int ix = 0; ix < cells; ix++)
            {
                if (!cellMask[crow + ix]) continue;
                int i00 = row + ix;
                int i10 = i00 + 1;
                int i01 = i00 + vSide;
                int i11 = i01 + 1;
                float minY = MathF.Min(MathF.Min(waterY[i00], waterY[i10]), MathF.Min(waterY[i01], waterY[i11]));
                float maxY = MathF.Max(MathF.Max(waterY[i00], waterY[i10]), MathF.Max(waterY[i01], waterY[i11]));
                if (maxY - minY > maxQuadJumpY) continue;
                int v00 = remap[i00];
                int v10 = remap[i10];
                int v01 = remap[i01];
                int v11 = remap[i11];
                if (ShouldFlipQuadDiagonalAD(gridHeights[i00], gridHeights[i10], gridHeights[i01], gridHeights[i11]))
                {
                    wIndices.Add(v00); wIndices.Add(v10); wIndices.Add(v11);
                    wIndices.Add(v00); wIndices.Add(v11); wIndices.Add(v01);
                }
                else
                {
                    wIndices.Add(v00); wIndices.Add(v10); wIndices.Add(v01);
                    wIndices.Add(v10); wIndices.Add(v11); wIndices.Add(v01);
                }
            }
        }

        output.WaterVerts = wVerts.ToArray();
        output.WaterNormals = wNormals.ToArray();
        output.WaterCustom0 = wCustom0.ToArray();
        output.WaterUvs = wUvs.ToArray();
        output.WaterUvs2 = wUvs2.ToArray();
        output.WaterIndices = wIndices.ToArray();
    }

    private static bool IsOrganicFloorSurface(string surface)
        => surface == "dirt" || surface == "grass";

    private static float SampleOrganicFloorWeight(TerrainField field, double wx, double wz)
    {
        int organicCount = 0;
        if (IsOrganicFloorSurface(field.SurfaceAt(Meter.Create(wx + 2.0), Meter.Create(wz)))) organicCount++;
        if (IsOrganicFloorSurface(field.SurfaceAt(Meter.Create(wx - 2.0), Meter.Create(wz)))) organicCount++;
        if (IsOrganicFloorSurface(field.SurfaceAt(Meter.Create(wx), Meter.Create(wz + 2.0)))) organicCount++;
        if (IsOrganicFloorSurface(field.SurfaceAt(Meter.Create(wx), Meter.Create(wz - 2.0)))) organicCount++;
        float w4 = organicCount * 0.25f;
        return w4 * w4;
    }

    private static float SampleForestFloorHummockNoiseM(double wx, double wz)
    {
        float x = (float)wx;
        float z = (float)wz;
        float m1 = MathF.Sin(x * 0.98f + z * 0.58f);
        float m2 = MathF.Cos(x * -0.52f + z * 1.02f + 1.37f);
        float m3 = MathF.Sin(x * 0.34f - z * 1.09f + 2.81f);
        float mediumMounds = 0.11f * (0.42f * m1 + 0.35f * m2 + 0.23f * m3);

        float r1 = MathF.Sin(x * 2.15f - z * 1.48f + 0.65f);
        float r2 = MathF.Cos(x * 1.32f + z * 2.26f + 2.11f);
        float r3 = MathF.Sin(x * -2.41f - z * 1.03f + 4.19f);
        float duffRipples = 0.055f * (0.40f * r1 + 0.35f * r2 + 0.25f * r3);

        return mediumMounds + duffRipples;
    }

    private static float SampleForestFloorMicroReliefM(TerrainField field, double wx, double wz)
    {
        Meter xm = Meter.Create(wx);
        Meter zm = Meter.Create(wz);
        WaterSample ws = field.WaterAt(xm, zm);
        if (ws.IsSubmerged
            || ws.WetnessFrac.ToDisplayDouble() > 0.15
            || ws.BedCarveMeters.Meters().ToDisplayDouble() > 0.04)
            return 0f;
        string surf = field.SurfaceAt(xm, zm);
        if (!IsOrganicFloorSurface(surf))
            return 0f;
        return SampleOrganicFloorWeight(field, wx, wz) * SampleForestFloorHummockNoiseM(wx, wz);
    }

    private static void SampleBlendedSurfaceWeights(TerrainField field, double wx, double wz, int stepM, out Color w0, out Color w1)
    {
        // Widen hard 1m vertex surface boundaries into a ~3m organic transition band so the terrain
        // shader's multi-scale height-blend can interlock grass clumps, dirt, gravel scree, and rock cleanly.
        SurfaceWeights(field.SurfaceAt(Meter.Create(wx), Meter.Create(wz)), out Color c0, out Color c1);
        if (stepM > 2)
        {
            w0 = c0;
            w1 = c1;
            return;
        }
        const double r = 1.65;
        SurfaceWeights(field.SurfaceAt(Meter.Create(wx + r), Meter.Create(wz)), out Color e0, out Color e1);
        SurfaceWeights(field.SurfaceAt(Meter.Create(wx - r), Meter.Create(wz)), out Color w_0, out Color w_1);
        SurfaceWeights(field.SurfaceAt(Meter.Create(wx), Meter.Create(wz + r)), out Color s0, out Color s1);
        SurfaceWeights(field.SurfaceAt(Meter.Create(wx), Meter.Create(wz - r)), out Color n0, out Color n1);
        w0 = (c0 * 2.0f + e0 + w_0 + s0 + n0) / 6.0f;
        w1 = (c1 * 2.0f + e1 + w_1 + s1 + n1) / 6.0f;
    }

    private static void SurfaceWeightsFromByte(byte surf, out Color w0, out Color w1)
    {
        w0 = new Color(0f, 0f, 0f, 0f);
        w1 = new Color(0f, 0f, 0f, 0f);
        switch (surf)
        {
            case SurfGrass:  w0.R = 1f; break;
            case SurfDirt:   w0.G = 1f; break;
            case SurfRock:   w0.B = 1f; break;
            case SurfSnow:   w0.A = 1f; break;
            case SurfGravel: w1.R = 1f; break;
            case SurfRoad:   w1.G = 1f; break;
            case SurfSand:   w1.B = 1f; break;
            case SurfMud:    w1.A = 1f; break;
            default:         w0.R = 1f; break;
        }
    }

    private static void SurfaceWeights(string surface, out Color w0, out Color w1)
        => SurfaceWeightsFromByte(EncodeSurface(surface), out w0, out w1);

    private static void CopySkirtVertex(
        int src, int dst, Vector3[] verts, Vector3[] normals,
        float[] tangents, Color[] colors, float[] custom0, float[] custom1, float[] custom2, float[] custom3, Vector2[] uvs, Vector2[] uvs2)
    {
        verts[dst] = verts[src] + new Vector3(0f, -EdgeSkirtDepthM, 0f);
        normals[dst] = normals[src];
        colors[dst] = colors[src];
        uvs[dst] = uvs[src];
        uvs2[dst] = uvs2[src];
        int s4 = src * 4;
        int d4 = dst * 4;
        tangents[d4 + 0] = tangents[s4 + 0];
        tangents[d4 + 1] = tangents[s4 + 1];
        tangents[d4 + 2] = tangents[s4 + 2];
        tangents[d4 + 3] = tangents[s4 + 3];
        custom0[d4 + 0] = custom0[s4 + 0];
        custom0[d4 + 1] = custom0[s4 + 1];
        custom0[d4 + 2] = custom0[s4 + 2];
        custom0[d4 + 3] = custom0[s4 + 3];
        custom1[d4 + 0] = custom1[s4 + 0];
        custom1[d4 + 1] = custom1[s4 + 1];
        custom1[d4 + 2] = custom1[s4 + 2];
        custom1[d4 + 3] = custom1[s4 + 3];
        custom2[d4 + 0] = custom2[s4 + 0];
        custom2[d4 + 1] = custom2[s4 + 1];
        custom2[d4 + 2] = custom2[s4 + 2];
        custom2[d4 + 3] = custom2[s4 + 3];
        custom3[d4 + 0] = custom3[s4 + 0];
        custom3[d4 + 1] = custom3[s4 + 1];
        custom3[d4 + 2] = custom3[s4 + 2];
        custom3[d4 + 3] = custom3[s4 + 3];
    }

    private static void AddSkirtQuad(List<int> indices, int topA, int topB, int botA, int botB)
    {
        indices.Add(topA); indices.Add(botA); indices.Add(topB);
        indices.Add(topB); indices.Add(botA); indices.Add(botB);
    }

    private const int FarRing1OuterHalfM = 1458;   // L6 = 1,458 m
    private const int FarRing1StepM = 27;          // 108 x 108 cells
    private const int FarRing1Cells = (FarRing1OuterHalfM * 2) / FarRing1StepM; // 108
    private const int FarRing1VSide = FarRing1Cells + 1;                        // 109

    private const int FarRing2OuterHalfM = 4374;   // L7 = 4,374 m
    private const int FarRing2StepM = 54;          // L3 = 54 m (162 x 162 cells)
    private const int FarRing2InnerHoleSqM = 1350; // overlaps Ring 1 by 108 m
    private const int FarRing2Cells = (FarRing2OuterHalfM * 2) / FarRing2StepM; // 162
    private const int FarRing2VSide = FarRing2Cells + 1;                        // 163

    private const int FarRing3OuterHalfM = 19764;  // covers full L9/2 = 19,683 m (61 * 324 m)
    private const int FarRing3StepM = 324;         // 2 * L4 = 324 m (122 x 122 cells)
    private const int FarRing3InnerHoleSqM = 4050; // overlaps Ring 2 by 324 m
    private const int FarRing3Cells = (FarRing3OuterHalfM * 2) / FarRing3StepM; // 122
    private const int FarRing3VSide = FarRing3Cells + 1;                        // 123

    private const int FarRing4OuterHalfM = 58320;  // ~36 mi radius distant Front Range horizon (120 * 972 m)
    private const int FarRing4StepM = 972;         // 120 x 120 cells (121 x 121 vertices, ~28.8k tris)
    private const int FarRing4InnerHoleSqM = 19440;// overlaps Ring 3 by 324 m
    private const int FarRing4Cells = (FarRing4OuterHalfM * 2) / FarRing4StepM; // 120
    private const int FarRing4VSide = FarRing4Cells + 1;                        // 121

    private PreparedFarRing PrepareFarRingData(
        TerrainField field, double originX, double originZ, float holeRadiusM)
    {
        var verts = new List<Vector3>(72000);
        var normals = new List<Vector3>(72000);
        var tangents = new List<float>(288000);
        var colors = new List<Color>(72000);
        var custom0 = new List<float>(288000);
        var custom1 = new List<float>(288000);
        var custom2 = new List<float>(288000);
        var custom3 = new List<float>(288000);
        var uvs = new List<Vector2>(72000);
        var uvs2 = new List<Vector2>(72000);
        var indices = new List<int>(380000);

        var ecoCache = new ConcurrentDictionary<(int SubX, int SubZ), FarEcoCellSummary>();

        // Ring 1 (L6 = 1,458 m @ 27 m step, 108x108 cells)
        float[] innerHeights = AddRingGrid(
            field, originX, originZ, ecoCache,
            outerHalfM: FarRing1OuterHalfM, stepM: FarRing1StepM, innerHoleSquareM: 0, innerHoleCircleM: holeRadiusM,
            verts, normals, tangents, colors, custom0, custom1, custom2, custom3, uvs, uvs2, indices,
            out bool[] innerActive);

        // Ring 2 (L7 = 4,374 m @ L3 = 54 m step, 162x162 cells, innerHoleSquareM = 1,350 m; also honors dynamic holeRadiusM at L6/Infinite)
        float[] outerHeights = AddRingGrid(
            field, originX, originZ, ecoCache,
            outerHalfM: FarRing2OuterHalfM, stepM: FarRing2StepM, innerHoleSquareM: FarRing2InnerHoleSqM, innerHoleCircleM: holeRadiusM,
            verts, normals, tangents, colors, custom0, custom1, custom2, custom3, uvs, uvs2, indices,
            out bool[] outerActive, skirtDepthM: 96.0f);

        // Ring 3 Distant Cordillera (L9/2 = 19.7 km @ 2*L4 = 324 m step, 122x122 cells, innerHoleSquareM = 4,050 m)
        float[] ring3Heights = AddRingGrid(
            field, originX, originZ, ecoCache,
            outerHalfM: FarRing3OuterHalfM, stepM: FarRing3StepM, innerHoleSquareM: FarRing3InnerHoleSqM, innerHoleCircleM: 0f,
            verts, normals, tangents, colors, custom0, custom1, custom2, custom3, uvs, uvs2, indices,
            out bool[] ring3Active, skirtDepthM: 96.0f);

        // Ring 4 Outer Macro Range (58.3 km / ~36 mi radius @ 972 m step, 120x120 cells, innerHoleSquareM = 19,440 m)
        AddRingGrid(
            field, originX, originZ, ecoCache,
            outerHalfM: FarRing4OuterHalfM, stepM: FarRing4StepM, innerHoleSquareM: FarRing4InnerHoleSqM, innerHoleCircleM: 0f,
            verts, normals, tangents, colors, custom0, custom1, custom2, custom3, uvs, uvs2, indices,
            out _, skirtDepthM: 240.0f);

        PrepareFarImpostors(
            field, originX, originZ, ecoCache, innerHeights, innerActive, outerHeights, outerActive,
            out List<Transform3D> coniferXforms, out List<Color> coniferColors,
            out List<Transform3D> decidXforms, out List<Color> decidColors);

        float boulderNativeH = _assets?.Boulder01 != null ? MathF.Max(0.2f, _assets.Boulder01.NativeHeightM) : 1.0f;
        float boulderNativeSpan = _assets?.Boulder01 != null ? MathF.Max(0.2f, _assets.Boulder01.NativeSpanM) : 1.0f;
        float boulderNativeMaxHorizR = _assets?.Boulder01 != null ? MathF.Max(boulderNativeSpan * 0.55f, _assets.Boulder01.NativeMaxHorizRadiusM) : boulderNativeSpan * 0.55f;
        WildernessAssets.MeshAsset outcropAsset = GetFarOutcropAsset();
        float outcropNativeH = outcropAsset != null ? MathF.Max(0.2f, outcropAsset.NativeHeightM) : 2.0f;
        float outcropNativeSpan = outcropAsset != null ? MathF.Max(0.2f, outcropAsset.NativeSpanM) : 2.0f;
        float outcropNativeMaxHorizR = outcropAsset != null ? MathF.Max(outcropNativeSpan * 0.55f, outcropAsset.NativeMaxHorizRadiusM) : outcropNativeSpan * 0.55f;

        PrepareFarBouldersAndOutcrops(
            field, originX, originZ, holeRadiusM,
            innerHeights, outerHeights, ring3Heights,
            boulderNativeH, boulderNativeSpan, boulderNativeMaxHorizR,
            outcropNativeH, outcropNativeSpan, outcropNativeMaxHorizR,
            out List<Transform3D> boulderXforms,
            out List<Transform3D> outcropXforms);

        return new PreparedFarRing
        {
            OriginXMeters = originX,
            OriginZMeters = originZ,
            HoleRadiusM = holeRadiusM,
            Verts = verts.ToArray(),
            Normals = normals.ToArray(),
            Tangents = tangents.ToArray(),
            Colors = colors.ToArray(),
            Custom0 = custom0.ToArray(),
            Custom1 = custom1.ToArray(),
            Custom2 = custom2.ToArray(),
            Custom3 = custom3.ToArray(),
            Uvs = uvs.ToArray(),
            Uvs2 = uvs2.ToArray(),
            Indices = indices.ToArray(),
            TriangleCount = indices.Count / 3,
            ConiferXforms = coniferXforms,
            ConiferColors = coniferColors,
            DecidXforms = decidXforms,
            DecidColors = decidColors,
            BoulderXforms = boulderXforms,
            OutcropXforms = outcropXforms,
        };
    }

    private WildernessAssets.MeshAsset GetFarOutcropAsset()
    {
        if (_assets == null || _assets.GraniteOutcropVariants == null || _assets.GraniteOutcropVariants.Length == 0 || _assets.GraniteOutcropVariants[0] == null)
            throw new InvalidOperationException("GraniteOutcropVariants[0] must be loaded for far-ring outcrops.");
        return _assets.GraniteOutcropVariants[0];
    }

    private void ApplyPreparedFarRing(PreparedFarRing prepared)
    {
        ArrayMesh mesh = BuildTerrainArrayMesh(
            prepared.Verts,
            prepared.Normals,
            prepared.Tangents,
            prepared.Colors,
            prepared.Uvs,
            prepared.Uvs2,
            prepared.Custom0,
            prepared.Custom1,
            prepared.Custom2,
            prepared.Custom3,
            prepared.Indices);

        _farRingOriginX = prepared.OriginXMeters;
        _farRingOriginZ = prepared.OriginZMeters;
        _farRingBuiltHoleRadiusM = prepared.HoleRadiusM > 0f ? prepared.HoleRadiusM : CurrentFarRingHoleRadiusM;
        _farRingDirty = false;

        var farOffset = new Vector3(
            (float)(_farRingOriginX - OriginXMeters),
            0f,
            (float)(_farRingOriginZ - OriginZMeters));
        _farRingMesh.Position = farOffset;
        _coniferImpostors.Position = farOffset;
        _decidImpostors.Position = farOffset;

        _farRingMesh.Mesh = mesh;
        FarRingTriangleCount = prepared.TriangleCount;

        AssignImpostorMultiMesh(
            _coniferImpostors, WildernessAssets.ConiferImpostorMesh,
            prepared.ConiferXforms, prepared.ConiferColors);
        AssignImpostorMultiMesh(
            _decidImpostors, WildernessAssets.DeciduousImpostorMesh,
            prepared.DecidXforms, prepared.DecidColors);
        FarConiferImpostorCount = prepared.ConiferXforms.Count;
        FarDeciduousImpostorCount = prepared.DecidXforms.Count;

        ArrayMesh farBoulderMesh = WildernessAssets.FarBoulderProxyMesh
            ?? throw new InvalidOperationException("WildernessAssets.FarBoulderProxyMesh is not initialized.");
        ArrayMesh farOutcropMesh = WildernessAssets.FarOutcropProxyMesh
            ?? throw new InvalidOperationException("WildernessAssets.FarOutcropProxyMesh is not initialized.");

        RebuildFarRockSectors(
            _farBoulderSectors, farBoulderMesh, prepared.BoulderXforms,
            radialSplitsM: new[] { 486.0f, 1458.0f }, angularSectors: 8, namePrefix: "FarBoulderSector", positionOffset: farOffset);
        RebuildFarRockSectors(
            _farOutcropSectors, farOutcropMesh, prepared.OutcropXforms,
            radialSplitsM: new[] { 486.0f, 1458.0f, 4374.0f }, angularSectors: 8, namePrefix: "FarOutcropSector", positionOffset: farOffset);
        FarBoulderCount = prepared.BoulderXforms?.Count ?? 0;
        FarOutcropCount = prepared.OutcropXforms?.Count ?? 0;
        ApplyBoulderLodToFarRing();

        GD.Print($"[TerrainStreamer3D] Far horizon rebuilt (hole={_farRingBuiltHoleRadiusM:F0}m): tris={FarRingTriangleCount}, conifer={FarConiferImpostorCount}, decid={FarDeciduousImpostorCount}, boulders={FarBoulderCount}({_farBoulderSectors.Count} sectors, 80-tri proxy), outcrops={FarOutcropCount}({_farOutcropSectors.Count} sectors, 80-tri proxy)");
    }

    private readonly struct FarEcoCellSummary
    {
        public readonly float ConiferLai;
        public readonly float AspenLai;
        public readonly float ConiferMeanHeightM;
        public readonly float AspenMeanHeightM;
        public readonly float PhenologyFrac;
        public readonly float GrassCuringFrac;

        public FarEcoCellSummary(
            float coniferLai,
            float aspenLai,
            float coniferMeanHeightM,
            float aspenMeanHeightM,
            float phenologyFrac,
            float grassCuringFrac)
        {
            ConiferLai = coniferLai;
            AspenLai = aspenLai;
            ConiferMeanHeightM = coniferMeanHeightM;
            AspenMeanHeightM = aspenMeanHeightM;
            PhenologyFrac = phenologyFrac;
            GrassCuringFrac = grassCuringFrac;
        }
    }

    private static FarEcoCellSummary SampleCachedFarEco(
        TerrainField terrain,
        ConcurrentDictionary<(int SubX, int SubZ), FarEcoCellSummary> ecoCache,
        int subX,
        int subZ)
        => ecoCache.GetOrAdd((subX, subZ), key =>
        {
            EcoCompactedCellSummary eco = terrain.HasEcohydrologyCell(key.SubX, key.SubZ)
                && terrain.Ecohydrology.TryGetCellSummary(key.SubX, key.SubZ, out EcoCompactedCellSummary spunEco)
                    ? spunEco
                    : terrain.SampleFarCanopySummary(key.SubX, key.SubZ);
            float subLai = (float)eco.GuildLai[PlantGuild.SubalpineConifer].Index().ToDisplayDouble();
            float pineLai = (float)eco.GuildLai[PlantGuild.MontanePine].Index().ToDisplayDouble();
            float coniferLai = subLai + pineLai;
            float subH = (float)eco.GuildMeanHeight[PlantGuild.SubalpineConifer].Meters().ToDisplayDouble();
            float pineH = (float)eco.GuildMeanHeight[PlantGuild.MontanePine].Meters().ToDisplayDouble();
            float coniferMeanH = coniferLai > 1e-4f
                ? (subLai * subH + pineLai * pineH) / coniferLai
                : MathF.Max(subH, pineH);
            float aspenMeanH = (float)eco.GuildMeanHeight[PlantGuild.QuakingAspen].Meters().ToDisplayDouble();
            return new FarEcoCellSummary(
                coniferLai,
                (float)eco.AspenLai.Index().ToDisplayDouble(),
                coniferMeanH,
                aspenMeanH,
                (float)eco.PhenologyFrac.ToDisplayDouble(),
                (float)eco.GrassCuringFrac.ToDisplayDouble());
        });

    private static Color ComputeDeciduousImpostorTint(uint h3)
    {
        float t1 = (h3 & 0xFFu) / 255.0f;
        float t2 = ((h3 >> 8) & 0xFFu) / 255.0f;
        return new Color(
            0.74f + t1 * 0.12f,
            0.75f + (t1 * 0.5f + t2 * 0.5f) * 0.11f,
            0.66f + t2 * 0.10f);
    }

    private static Color ComputeConiferImpostorTint(uint h3, float cureFrac)
    {
        float t1 = (h3 & 0xFFu) / 255.0f;
        float t2 = ((h3 >> 8) & 0xFFu) / 255.0f;
        float tTint = ((h3 >> 16) & 0xFFu) / 255.0f;
        float cureWarm = Math.Clamp(cureFrac, 0.0f, 1.0f) * 0.04f;
        Color cTint;
        if (tTint < 0.09f)
        {
            float v = 0.64f + t1 * 0.14f;
            cTint = new Color(v * 1.02f, v * 0.98f, v * 0.93f);
        }
        else if (tTint < 0.38f)
        {
            cTint = new Color(
                0.62f + t1 * 0.14f,
                0.65f + t2 * 0.13f,
                0.50f + t1 * 0.12f);
        }
        else if (tTint < 0.72f)
        {
            cTint = new Color(
                0.48f + t1 * 0.12f,
                0.57f + t2 * 0.13f,
                0.53f + t1 * 0.12f);
        }
        else
        {
            cTint = new Color(
                0.54f + t1 * 0.12f,
                0.63f + (t1 * 0.5f + t2 * 0.5f) * 0.13f,
                0.54f + t2 * 0.12f);
        }
        return new Color(
            Math.Clamp(cTint.R + cureWarm, 0f, 0.95f),
            Math.Clamp(cTint.G + cureWarm * 0.45f, 0f, 0.95f),
            Math.Clamp(cTint.B - cureWarm * 0.35f, 0f, 0.95f));
    }

    private static int AngularSectorIndex(float lx, float lz, int sectorCount)
    {
        float ang = MathF.Atan2(lz, lx);
        if (ang < 0f) ang += MathF.Tau;
        return Math.Clamp((int)(ang / MathF.Tau * sectorCount), 0, sectorCount - 1);
    }

    private static void PrepareFarImpostors(
        TerrainField terrain, double originX, double originZ,
        ConcurrentDictionary<(int SubX, int SubZ), FarEcoCellSummary> ecoCache,
        float[] innerHeights, bool[] innerActive, float[] outerHeights, bool[] outerActive,
        out List<Transform3D> coniferXforms, out List<Color> coniferColors,
        out List<Transform3D> decidXforms, out List<Color> decidColors)
    {
        const int AngularSectors = 8;
        var cXforms = new List<Transform3D>(42000);
        var cColors = new List<Color>(42000);
        var dXforms = new List<Transform3D>(8000);
        var dColors = new List<Color>(8000);

        const int innerCells = FarRing1Cells;
        const int innerVSide = FarRing1VSide;
        const float innerOuter = FarRing1OuterHalfM;
        const float innerStep = FarRing1StepM;
        const int outerCells = FarRing2Cells;
        const int outerVSide = FarRing2VSide;
        const float outerOuter = FarRing2OuterHalfM;
        const float outerStep = FarRing2StepM;
        const float innerHoleSq = FarRing2InnerHoleSqM;

        float SampleRingHeight(float sx, float sz)
        {
            if (MathF.Abs(sx) < innerHoleSq && MathF.Abs(sz) < innerHoleSq)
                return SampleGridTriangleHeight(innerHeights, innerVSide, innerOuter, innerStep, sx, sz);
            if (MathF.Abs(sx) < innerOuter && MathF.Abs(sz) < innerOuter)
            {
                int iIx = Math.Clamp((int)MathF.Floor((sx + innerOuter) / innerStep), 0, innerCells - 1);
                int iIz = Math.Clamp((int)MathF.Floor((sz + innerOuter) / innerStep), 0, innerCells - 1);
                int oIx = Math.Clamp((int)MathF.Floor((sx + outerOuter) / outerStep), 0, outerCells - 1);
                int oIz = Math.Clamp((int)MathF.Floor((sz + outerOuter) / outerStep), 0, outerCells - 1);
                bool inAct = innerActive[iIz * innerCells + iIx];
                bool outAct = outerActive[oIz * outerCells + oIx];
                float innerY = SampleGridTriangleHeight(innerHeights, innerVSide, innerOuter, innerStep, sx, sz);
                float outerY = SampleGridTriangleHeight(outerHeights, outerVSide, outerOuter, outerStep, sx, sz);
                if (inAct && (!outAct || innerY <= outerY))
                    return innerY;
                return outerY;
            }
            return SampleGridTriangleHeight(outerHeights, outerVSide, outerOuter, outerStep, sx, sz);
        }

        void PopulateRing(float spacingM, float minDistM, float maxDistM, int bandConiferCap, int bandDecidCap, string ringTag)
        {
            int minIx = (int)MathF.Floor((float)(originX - maxDistM) / spacingM);
            int maxIx = (int)MathF.Ceiling((float)(originX + maxDistM) / spacingM);
            int minIz = (int)MathF.Floor((float)(originZ - maxDistM) / spacingM);
            int maxIz = (int)MathF.Ceiling((float)(originZ + maxDistM) / spacingM);
            float minSq = minDistM * minDistM;
            float maxSq = maxDistM * maxDistM;
            int rowCount = maxIz - minIz + 1;
            var rowConifers = new List<(Transform3D Xf, Color Col, uint Prio, int Sec)>[rowCount];
            var rowDecids = new List<(Transform3D Xf, Color Col, uint Prio, int Sec)>[rowCount];

            Parallel.For(0, rowCount, rowIdx =>
            {
                int iz = minIz + rowIdx;
                List<(Transform3D Xf, Color Col, uint Prio, int Sec)> localC = null!;
                List<(Transform3D Xf, Color Col, uint Prio, int Sec)> localD = null!;
                int lastSubX = int.MinValue;
                int lastSubZ = int.MinValue;
                FarEcoCellSummary lastEco = default;

                for (int ix = minIx; ix <= maxIx; ix++)
                {
                    uint h = StableHash($"{ringTag}_{ix}_{iz}");
                    float jx = (((h & 0xFFu) / 255.0f) - 0.5f) * 0.84f * spacingM;
                    float jz = ((((h >> 8) & 0xFFu) / 255.0f) - 0.5f) * 0.84f * spacingM;
                    double wx = (ix + 0.5) * spacingM + jx;
                    double wz = (iz + 0.5) * spacingM + jz;

                    float lx = (float)(wx - originX);
                    float lz = (float)(wz - originZ);
                    float distSq = lx * lx + lz * lz;
                    if (distSq < minSq || distSq >= maxSq)
                        continue;

                    int subX = WorldGrid.WorldToCoord(WorldGridLevel.L3, Meter.Create(wx));
                    int subZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, Meter.Create(wz));
                    if (subX != lastSubX || subZ != lastSubZ)
                    {
                        lastSubX = subX;
                        lastSubZ = subZ;
                        lastEco = SampleCachedFarEco(terrain, ecoCache, subX, subZ);
                    }
                    float totalTreeLai = lastEco.ConiferLai + lastEco.AspenLai;
                    if (totalTreeLai <= 0.05f)
                        continue;

                    float meshY;
                    float gx;
                    float gz;
                    if (MathF.Abs(lx) < innerHoleSq && MathF.Abs(lz) < innerHoleSq)
                    {
                        // innerHeights covers the full Ring 1 grid even inside the carved terrain hole,
                        // keeping GPU impostor handoff smooth across every Real Trees LOD setting.
                        meshY = SampleGridTriangleHeightAndSlope(innerHeights, innerVSide, innerOuter, innerStep, lx, lz, out gx, out gz);
                    }
                    else if (MathF.Abs(lx) < innerOuter && MathF.Abs(lz) < innerOuter)
                    {
                        int iIx = Math.Clamp((int)MathF.Floor((lx + innerOuter) / innerStep), 0, innerCells - 1);
                        int iIz = Math.Clamp((int)MathF.Floor((lz + innerOuter) / innerStep), 0, innerCells - 1);
                        int oIx = Math.Clamp((int)MathF.Floor((lx + outerOuter) / outerStep), 0, outerCells - 1);
                        int oIz = Math.Clamp((int)MathF.Floor((lz + outerOuter) / outerStep), 0, outerCells - 1);
                        bool inAct = innerActive[iIz * innerCells + iIx];
                        bool outAct = outerActive[oIz * outerCells + oIx];
                        float innerY = SampleGridTriangleHeightAndSlope(innerHeights, innerVSide, innerOuter, innerStep, lx, lz, out float igx, out float igz);
                        float outerY = SampleGridTriangleHeightAndSlope(outerHeights, outerVSide, outerOuter, outerStep, lx, lz, out float ogx, out float ogz);
                        if (inAct && (!outAct || innerY <= outerY))
                        {
                            meshY = innerY;
                            gx = igx;
                            gz = igz;
                        }
                        else
                        {
                            meshY = outerY;
                            gx = ogx;
                            gz = ogz;
                        }
                    }
                    else if (MathF.Abs(lx) < outerOuter && MathF.Abs(lz) < outerOuter)
                    {
                        meshY = SampleGridTriangleHeightAndSlope(outerHeights, outerVSide, outerOuter, outerStep, lx, lz, out gx, out gz);
                    }
                    else
                    {
                        continue;
                    }

                    float slopePct = MathF.Sqrt(gx * gx + gz * gz) * 100.0f;
                    if (slopePct >= 65.0f)
                        continue;

                    Meter impXm = Meter.Create(wx);
                    Meter impZm = Meter.Create(wz);
                    byte surf = EncodeSurface(terrain.SampleMacroSurfaceAt(impXm, impZm));
                    if (surf == SurfSnow || surf == SurfRock || surf == SurfSand || surf == SurfRoad || surf == SurfMud)
                        continue;
                    if (terrain.IsFarMacroWater(impXm, impZm))
                        continue;
                    if (surf == SurfGravel && slopePct >= 58.0f)
                        continue;
                    if (!(surf == SurfGrass || surf == SurfDirt || surf == SurfGravel))
                        continue;

                    // Suppress isolated ridge-crest trees on exposed high-altitude wind-scoured convexities.
                    float elevAsl = ToEffectiveAslM(terrain, meshY);
                    if (elevAsl > 3260.0f)
                    {
                        float probeM = (MathF.Abs(lx) < innerHoleSq && MathF.Abs(lz) < innerHoleSq) ? innerStep : outerStep;
                        float hN = SampleRingHeight(lx, lz - probeM);
                        float hS = SampleRingHeight(lx, lz + probeM);
                        float hE = SampleRingHeight(lx + probeM, lz);
                        float hW = SampleRingHeight(lx - probeM, lz);
                        float laplacian = (hN + hS + hE + hW) * 0.25f - meshY;
                        if (laplacian < -1.2f)
                            continue;
                    }

                    // Stand density derived cleanly from Beer-Lambert canopy closure of EcoCompactedCellSummary LAI.
                    float canopyClosure = 1.0f - MathF.Exp(-0.58f * totalTreeLai);
                    float surfFactor = surf == SurfDirt ? 1.0f
                        : surf == SurfGrass ? 0.84f
                        : 0.34f;
                    float slopeFactor = 1.0f - 0.45f * GodotMath.SmoothStep01(38.0f, 65.0f, slopePct);
                    float acceptProb = Math.Clamp(canopyClosure * surfFactor * slopeFactor, 0.0f, 0.96f);

                    float rollAccept = ((h >> 16) & 0xFFu) / 255.0f;
                    if (rollAccept >= acceptProb)
                        continue;

                    uint h2 = StableHash($"{ringTag}_b_{ix}_{iz}");
                    float rollSpecies = (h2 & 0xFFu) / 255.0f;
                    float aspenShare = Math.Clamp(lastEco.AspenLai / totalTreeLai, 0.0f, 1.0f);
                    bool isDecid = surf != SurfGravel && slopePct < 26.0f && aspenShare > 0.02f && rollSpecies < aspenShare;

                    float rollHeight = ((h2 >> 8) & 0xFFu) / 255.0f;
                    float rollYaw = ((h2 >> 16) & 0xFFu) / 255.0f * MathF.Tau;
                    float radialScale = 0.94f + (((h2 >> 24) & 0xFFu) / 255.0f) * 0.12f;

                    // Drive stand height directly from EcoCompactedCellSummary guild mean height (already includes real krummholz factor).
                    float guildMeanH = isDecid
                        ? (lastEco.AspenMeanHeightM > 1.0f ? lastEco.AspenMeanHeightM : 9.5f)
                        : (lastEco.ConiferMeanHeightM > 1.0f ? lastEco.ConiferMeanHeightM : 12.0f);
                    float heightDispersion = 0.68f + rollHeight * 0.68f;
                    if (!isDecid && rollHeight > 0.90f)
                        heightDispersion += ((rollHeight - 0.90f) / 0.10f) * 0.16f;
                    float treeHeightM = guildMeanH * heightDispersion * (surf == SurfGravel ? 0.58f : 1.0f);
                    treeHeightM = Math.Clamp(treeHeightM, 2.2f, 23.0f);

                    float slopeSink = MathF.Min(1.2f, slopePct * 0.025f);
                    Basis b = Basis.FromEuler(new Vector3(0f, rollYaw, 0f)).Scaled(
                        new Vector3(treeHeightM * radialScale, treeHeightM, treeHeightM * radialScale));
                    var xform = new Transform3D(b, new Vector3(lx, meshY - 0.65f - slopeSink, lz));

                    uint h3 = StableHash($"{ringTag}_c_{ix}_{iz}");
                    int sec = AngularSectorIndex(lx, lz, AngularSectors);
                    if (isDecid)
                    {
                        localD ??= new List<(Transform3D, Color, uint, int)>(16);
                        localD.Add((xform, ComputeDeciduousImpostorTint(h3), h3, sec));
                    }
                    else
                    {
                        localC ??= new List<(Transform3D, Color, uint, int)>(64);
                        localC.Add((xform, ComputeConiferImpostorTint(h3, lastEco.GrassCuringFrac), h3, sec));
                    }
                }

                rowConifers[rowIdx] = localC;
                rowDecids[rowIdx] = localD;
            });

            // Sector-partitioned deterministic hash-priority budgeting guarantees balanced 360-degree coverage
            // across all compass directions (eliminating the old N->S row-order cap truncation).
            static void EmitBalancedSectors(
                List<(Transform3D Xf, Color Col, uint Prio, int Sec)>[] rows,
                int bandCap,
                List<Transform3D> dstXforms,
                List<Color> dstColors)
            {
                var secBuckets = new List<(Transform3D Xf, Color Col, uint Prio)>[AngularSectors];
                for (int r = 0; r < rows.Length; r++)
                {
                    var rl = rows[r];
                    if (rl == null) continue;
                    for (int k = 0; k < rl.Count; k++)
                    {
                        var item = rl[k];
                        secBuckets[item.Sec] ??= new List<(Transform3D, Color, uint)>(256);
                        secBuckets[item.Sec].Add((item.Xf, item.Col, item.Prio));
                    }
                }
                int perSectorCap = Math.Max(1, bandCap / AngularSectors);
                for (int s = 0; s < AngularSectors; s++)
                {
                    var list = secBuckets[s];
                    if (list == null || list.Count == 0) continue;
                    int take = list.Count;
                    if (take > perSectorCap)
                    {
                        list.Sort((a, b) => a.Prio.CompareTo(b.Prio));
                        take = perSectorCap;
                    }
                    for (int k = 0; k < take; k++)
                    {
                        dstXforms.Add(list[k].Xf);
                        dstColors.Add(list[k].Col);
                    }
                }
            }

            EmitBalancedSectors(rowConifers, bandConiferCap, cXforms, cColors);
            EmitBalancedSectors(rowDecids, bandDecidCap, dXforms, dColors);
        }

        // Three concentric impostor rings spanning 120 m out to 2,600 m (matches impostorFadeOutM = 2,600 m
        // so Real Trees & Real Water = L6 / Infinite never lose distant forest canopies).
        PopulateRing(6.2f, 120.0f, 729.0f, bandConiferCap: 18000, bandDecidCap: 3600, "imp62");
        PopulateRing(11.0f, 729.0f, 1458.0f, bandConiferCap: 14000, bandDecidCap: 2800, "imp110");
        PopulateRing(17.5f, 1458.0f, 2600.0f, bandConiferCap: 10000, bandDecidCap: 1600, "imp175");

        coniferXforms = cXforms;
        coniferColors = cColors;
        decidXforms = dXforms;
        decidColors = dColors;
    }

    private static void PrepareFarBouldersAndOutcrops(
        TerrainField terrain, double originX, double originZ, float holeRadiusM,
        float[] ring1Heights, float[] ring2Heights, float[] ring3Heights,
        float boulderNativeH, float boulderNativeSpan, float boulderNativeMaxHorizR,
        float outcropNativeH, float outcropNativeSpan, float outcropNativeMaxHorizR,
        out List<Transform3D> boulderXforms,
        out List<Transform3D> outcropXforms)
    {
        const int AngularSectors = 8;
        var bList = new List<Transform3D>(4096);
        var oList = new List<Transform3D>(4096);

        bool TrySampleFarHeightAndSlope(float lx, float lz, out float meshY, out float gx, out float gz)
        {
            float absX = MathF.Abs(lx);
            float absZ = MathF.Abs(lz);
            if (absX < FarRing2InnerHoleSqM && absZ < FarRing2InnerHoleSqM)
            {
                meshY = SampleGridTriangleHeightAndSlope(ring1Heights, FarRing1VSide, FarRing1OuterHalfM, FarRing1StepM, lx, lz, out gx, out gz);
                return true;
            }
            if (absX < FarRing3InnerHoleSqM && absZ < FarRing3InnerHoleSqM)
            {
                meshY = SampleGridTriangleHeightAndSlope(ring2Heights, FarRing2VSide, FarRing2OuterHalfM, FarRing2StepM, lx, lz, out gx, out gz);
                return true;
            }
            if (absX < FarRing3OuterHalfM && absZ < FarRing3OuterHalfM)
            {
                meshY = SampleGridTriangleHeightAndSlope(ring3Heights, FarRing3VSide, FarRing3OuterHalfM, FarRing3StepM, lx, lz, out gx, out gz);
                return true;
            }
            meshY = gx = gz = 0f;
            return false;
        }

        void PopulateBand(
            float spacingM, float minDistM, float maxDistM,
            bool isOutcrop, float minH, float maxH, float nativeH, float nativeSpan, float nativeMaxHorizR,
            int bandCap, string tag, List<Transform3D> dst)
        {
            int minIx = (int)MathF.Floor((float)(originX - maxDistM) / spacingM);
            int maxIx = (int)MathF.Ceiling((float)(originX + maxDistM) / spacingM);
            int minIz = (int)MathF.Floor((float)(originZ - maxDistM) / spacingM);
            int maxIz = (int)MathF.Ceiling((float)(originZ + maxDistM) / spacingM);
            float minSq = minDistM * minDistM;
            float maxSq = maxDistM * maxDistM;
            int rowCount = maxIz - minIz + 1;
            var rowLists = new List<(Transform3D Xf, uint Prio, int Sec)>[rowCount];

            Parallel.For(0, rowCount, rowIdx =>
            {
                int iz = minIz + rowIdx;
                List<(Transform3D Xf, uint Prio, int Sec)> local = null!;
                for (int ix = minIx; ix <= maxIx; ix++)
                {
                    uint h = StableHash($"{tag}_{ix}_{iz}");
                    float jx = (((h & 0xFFu) / 255.0f) - 0.5f) * 0.80f * spacingM;
                    float jz = ((((h >> 8) & 0xFFu) / 255.0f) - 0.5f) * 0.80f * spacingM;
                    double wx = (ix + 0.5) * spacingM + jx;
                    double wz = (iz + 0.5) * spacingM + jz;

                    float lx = (float)(wx - originX);
                    float lz = (float)(wz - originZ);
                    float distSq = lx * lx + lz * lz;
                    if (distSq < minSq || distSq >= maxSq)
                        continue;

                    if (!TrySampleFarHeightAndSlope(lx, lz, out float meshY, out float gx, out float gz))
                        continue;

                    float slope = MathF.Sqrt(gx * gx + gz * gz);
                    float slopePct = slope * 100.0f;
                    float elevAsl = ToEffectiveAslM(terrain, meshY);
                    float rockfall = SampleRockfallField((float)wx, (float)wz);

                    if (isOutcrop)
                    {
                        bool highAlpine = elevAsl >= 3250.0f;
                        bool steepCrag = slopePct >= 34.0f || (elevAsl >= 3050.0f && slopePct >= 22.0f);
                        bool rockCluster = rockfall >= 0.62f;
                        if (!highAlpine && !steepCrag && !rockCluster)
                            continue;
                    }
                    else
                    {
                        if (rockfall < 0.44f && slopePct < 24.0f && elevAsl < 3180.0f)
                            continue;
                    }

                    Meter xm = Meter.Create(wx);
                    Meter zm = Meter.Create(wz);
                    if (terrain.IsFarMacroWater(xm, zm))
                        continue;
                    byte surf = EncodeSurface(terrain.SampleMacroSurfaceAt(xm, zm));
                    if (surf == SurfRoad || surf == SurfMud)
                        continue;

                    float prob;
                    if (isOutcrop)
                    {
                        prob = surf == SurfRock ? 0.55f
                            : elevAsl >= 3450.0f ? 0.42f
                            : steepCragProb(slopePct, rockfall);
                    }
                    else
                    {
                        prob = (surf == SurfRock || surf == SurfGravel) ? 0.46f
                            : Math.Clamp((rockfall - 0.36f) * 1.1f + (slopePct > 28f ? 0.16f : 0f), 0.08f, 0.48f);
                    }

                    static float steepCragProb(float sPct, float rf)
                        => Math.Clamp(0.14f + (sPct - 20f) * 0.010f + MathF.Max(0f, rf - 0.55f) * 0.9f, 0.10f, 0.50f);

                    float roll = ((h >> 16) & 0xFFu) / 255.0f;
                    if (roll >= prob)
                        continue;

                    uint h2 = StableHash($"{tag}_s_{ix}_{iz}");
                    float rH = (h2 & 0xFFu) / 255.0f;
                    float yaw = ((h2 >> 8) & 0xFFu) / 255.0f * MathF.Tau;
                    float tiltX = ((((h2 >> 16) & 0x3Fu) / 63.0f) - 0.5f) * 0.24f;
                    float aspectXZ = 0.85f + (((h2 >> 22) & 0x3Fu) / 63.0f) * 0.45f;

                    float targetH = minH + rH * rH * (maxH - minH);
                    float scaleY = targetH / nativeH;
                    float scaleXZ = scaleY * aspectXZ;
                    float targetSpan = scaleXZ * nativeSpan;
                    const float upBlend = 0.35f;
                    float slopeSink = MathF.Max(
                        MathF.Max(targetH, targetSpan * 0.55f) * slope * 0.65f,
                        ComputeMinRockSlopeSinkM(slope, targetSpan, scaleXZ, nativeMaxHorizR, upBlend));
                    float embedY = slopeSink + targetH * (isOutcrop ? 0.44f : 0.38f);

                    Vector3 slopeNormal = new Vector3(-gx, 1.0f, -gz).Normalized();
                    Vector3 rockUp = Vector3.Up.Lerp(slopeNormal, upBlend).Normalized();
                    Basis b = BasisAlignedToNormal(rockUp, yaw, Vector3.One)
                        * Basis.FromEuler(new Vector3(tiltX, 0f, 0f))
                        * Basis.Identity.Scaled(new Vector3(scaleXZ, scaleY, scaleXZ));
                    int sec = AngularSectorIndex(lx, lz, AngularSectors);
                    local ??= new List<(Transform3D, uint, int)>(16);
                    local.Add((new Transform3D(b, new Vector3(lx, meshY - embedY, lz)), h2, sec));
                }
                rowLists[rowIdx] = local;
            });

            var secBuckets = new List<(Transform3D Xf, uint Prio)>[AngularSectors];
            for (int r = 0; r < rowCount; r++)
            {
                var rl = rowLists[r];
                if (rl == null) continue;
                for (int k = 0; k < rl.Count; k++)
                {
                    var item = rl[k];
                    secBuckets[item.Sec] ??= new List<(Transform3D, uint)>(128);
                    secBuckets[item.Sec].Add((item.Xf, item.Prio));
                }
            }
            int perSectorCap = Math.Max(1, bandCap / AngularSectors);
            for (int s = 0; s < AngularSectors; s++)
            {
                var list = secBuckets[s];
                if (list == null || list.Count == 0) continue;
                int take = list.Count;
                if (take > perSectorCap)
                {
                    list.Sort((a, b) => a.Prio.CompareTo(b.Prio));
                    take = perSectorCap;
                }
                for (int k = 0; k < take; k++)
                    dst.Add(list[k].Xf);
            }
        }

        // Never spawn far rock proxies inside loaded chunks or inside FarRing1's -3.5 m inner collar depression
        // (holeRadiusM + 44 m): gate strictly >= holeRadiusM + 48 m with per-band, per-sector budgets.
        float boulderMinM = MathF.Max(315.0f, holeRadiusM + 48.0f);
        float outcropMinM = MathF.Max(335.0f, holeRadiusM + 48.0f);
        if (boulderMinM < 1458.0f)
            PopulateBand(44.0f, boulderMinM, 1458.0f, isOutcrop: false, minH: 1.55f, maxH: 3.60f, boulderNativeH, boulderNativeSpan, boulderNativeMaxHorizR, bandCap: 3600, "fbld1", bList);
        if (boulderMinM < 2600.0f)
            PopulateBand(72.0f, MathF.Max(1458.0f, boulderMinM), 2600.0f, isOutcrop: false, minH: 2.10f, maxH: 4.60f, boulderNativeH, boulderNativeSpan, boulderNativeMaxHorizR, bandCap: 2400, "fbld2", bList);

        if (outcropMinM < 1458.0f)
            PopulateBand(78.0f, outcropMinM, 1458.0f, isOutcrop: true, minH: 4.0f, maxH: 10.5f, outcropNativeH, outcropNativeSpan, outcropNativeMaxHorizR, bandCap: 2000, "fout1", oList);
        if (outcropMinM < 4374.0f)
            PopulateBand(148.0f, MathF.Max(1458.0f, outcropMinM), 4374.0f, isOutcrop: true, minH: 5.5f, maxH: 16.0f, outcropNativeH, outcropNativeSpan, outcropNativeMaxHorizR, bandCap: 2200, "fout2", oList);
        PopulateBand(440.0f, MathF.Max(4374.0f, outcropMinM), 19683.0f, isOutcrop: true, minH: 9.0f, maxH: 24.0f, outcropNativeH, outcropNativeSpan, outcropNativeMaxHorizR, bandCap: 1800, "fout3", oList);

        boulderXforms = bList;
        outcropXforms = oList;
    }

    private void RebuildFarRockSectors(
        List<MultiMeshInstance3D> sectors,
        Mesh proxyMesh,
        List<Transform3D> xforms,
        float[] radialSplitsM,
        int angularSectors,
        string namePrefix,
        Vector3 positionOffset)
    {
        for (int i = 0; i < sectors.Count; i++)
        {
            if (GodotObject.IsInstanceValid(sectors[i]))
                sectors[i].QueueFree();
        }
        sectors.Clear();

        if (proxyMesh == null || xforms == null || xforms.Count == 0)
            return;

        int radialBands = radialSplitsM.Length + 1;
        int totalBuckets = radialBands * angularSectors;
        var buckets = new List<Transform3D>[totalBuckets];

        for (int i = 0; i < xforms.Count; i++)
        {
            Transform3D xf = xforms[i];
            Vector3 p = xf.Origin;
            float dist = MathF.Sqrt(p.X * p.X + p.Z * p.Z);
            int rBand = 0;
            while (rBand < radialSplitsM.Length && dist >= radialSplitsM[rBand])
                rBand++;
            float ang = MathF.Atan2(p.Z, p.X);
            if (ang < 0f) ang += MathF.Tau;
            int aSec = Math.Clamp((int)(ang / MathF.Tau * angularSectors), 0, angularSectors - 1);
            int bIdx = rBand * angularSectors + aSec;
            buckets[bIdx] ??= new List<Transform3D>(64);
            buckets[bIdx].Add(xf);
        }

        Aabb meshAabb = proxyMesh.GetAabb();
        Vector3 mMin = meshAabb.Position;
        Vector3 mMax = meshAabb.Position + meshAabb.Size;
        Vector3[] localCorners =
        {
            new(mMin.X, mMin.Y, mMin.Z), new(mMax.X, mMin.Y, mMin.Z),
            new(mMin.X, mMax.Y, mMin.Z), new(mMax.X, mMax.Y, mMin.Z),
            new(mMin.X, mMin.Y, mMax.Z), new(mMax.X, mMin.Y, mMax.Z),
            new(mMin.X, mMax.Y, mMax.Z), new(mMax.X, mMax.Y, mMax.Z),
        };

        for (int bIdx = 0; bIdx < totalBuckets; bIdx++)
        {
            List<Transform3D> list = buckets[bIdx];
            if (list == null || list.Count == 0)
                continue;

            var mm = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                UseColors = false,
                Mesh = proxyMesh,
                InstanceCount = list.Count,
            };

            Vector3 bMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            Vector3 bMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            for (int i = 0; i < list.Count; i++)
            {
                Transform3D xf = list[i];
                mm.SetInstanceTransform(i, xf);
                for (int c = 0; c < 8; c++)
                {
                    Vector3 wp = xf * localCorners[c];
                    if (wp.X < bMin.X) bMin.X = wp.X;
                    if (wp.Y < bMin.Y) bMin.Y = wp.Y;
                    if (wp.Z < bMin.Z) bMin.Z = wp.Z;
                    if (wp.X > bMax.X) bMax.X = wp.X;
                    if (wp.Y > bMax.Y) bMax.Y = wp.Y;
                    if (wp.Z > bMax.Z) bMax.Z = wp.Z;
                }
            }

            var tightAabb = new Aabb(bMin, (bMax - bMin).Max(new Vector3(0.5f, 0.5f, 0.5f)));
            var mmi = new MultiMeshInstance3D
            {
                Name = $"{namePrefix}_{bIdx}",
                Multimesh = mm,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                CustomAabb = tightAabb,
                Position = positionOffset,
                Visible = true,
            };
            AddChild(mmi);
            sectors.Add(mmi);
        }
    }

    private static void AssignImpostorMultiMesh(
        MultiMeshInstance3D mmi, ArrayMesh mesh, List<Transform3D> xforms, List<Color> colors)
    {
        if (mmi == null)
            return;
        if (mesh == null || xforms.Count == 0)
        {
            mmi.Visible = false;
            mmi.Multimesh = null!;
            return;
        }

        var mm = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            Mesh = mesh,
            InstanceCount = xforms.Count,
        };
        for (int i = 0; i < xforms.Count; i++)
        {
            mm.SetInstanceTransform(i, xforms[i]);
            mm.SetInstanceColor(i, colors[i]);
        }
        mmi.Multimesh = mm;
        mmi.CustomAabb = new Aabb(new Vector3(-4000f, -200f, -4000f), new Vector3(8000f, 2600f, 8000f));
        mmi.Visible = true;
    }

    private static float[] AddRingGrid(
        TerrainField field, double originX, double originZ,
        ConcurrentDictionary<(int SubX, int SubZ), FarEcoCellSummary> ecoCache,
        int outerHalfM, int stepM, int innerHoleSquareM, float innerHoleCircleM,
        List<Vector3> verts, List<Vector3> normals, List<float> tangents,
        List<Color> colors, List<float> custom0, List<float> custom1, List<float> custom2, List<float> custom3, List<Vector2> uvs, List<Vector2> uvs2,
        List<int> indices, out bool[] active, float skirtDepthM = FarRingSkirtDepthM)
    {
        int cells = (outerHalfM * 2) / stepM;
        int vSide = cells + 1;
        int vertCount = vSide * vSide;
        int baseVert = verts.Count;
        var gridHeights = new float[vertCount];
        int hSide = vSide + 2;
        var paddedHeights = new float[hSide * hSide];
        var paddedWater = new byte[hSide * hSide];
        var paddedSurfs = new byte[hSide * hSide];
        Parallel.For(0, hSide, hz =>
        {
            double wz = originZ - outerHalfM + (hz - 1) * stepM;
            Meter zm = Meter.Create(wz);
            int row = hz * hSide;
            for (int hx = 0; hx < hSide; hx++)
            {
                double wx = originX - outerHalfM + (hx - 1) * stepM;
                Meter xm = Meter.Create(wx);
                paddedHeights[row + hx] = (float)field.SampleMacroElevationMeters(xm, zm).Meters().ToDisplayDouble();
                paddedWater[row + hx] = field.IsFarMacroWater(xm, zm) ? (byte)1 : (byte)0;
                paddedSurfs[row + hx] = EncodeSurface(field.SampleMacroSurfaceAt(xm, zm));
            }
        });

        var ringVerts = new Vector3[vertCount];
        var ringNormals = new Vector3[vertCount];
        var ringTangents = new float[vertCount * 4];
        var ringColors = new Color[vertCount];
        var ringCustom0 = new float[vertCount * 4];
        var ringCustom1 = new float[vertCount * 4];
        var ringCustom2 = new float[vertCount * 4];
        var ringCustom3 = new float[vertCount * 4];
        var ringUvs = new Vector2[vertCount];
        var ringUvs2 = new Vector2[vertCount];
        float invTwoStepM = 1.0f / (2.0f * stepM);

        Parallel.For(0, vSide, iz =>
        {
            double lz = -outerHalfM + iz * stepM;
            double wz = originZ + lz;
            int hRow = (iz + 1) * hSide;
            int hRowUp = (iz + 2) * hSide;
            int hRowDn = iz * hSide;
            int vRow = iz * vSide;
            int lastSubX = int.MinValue;
            int lastSubZ = int.MinValue;
            FarEcoCellSummary lastEco = default;

            for (int ix = 0; ix < vSide; ix++)
            {
                double lx = -outerHalfM + ix * stepM;
                double wx = originX + lx;
                int idx = vRow + ix;
                int hx = ix + 1;
                float macroY = paddedHeights[hRow + hx];
                // Keep true undepressed macro height in gridHeights so far impostors & rocks placed inside
                // the inner overlap collar sit on the real terrain surface rather than sinking by 3.5 m.
                gridHeights[idx] = macroY;
                float y = macroY;
                if (innerHoleCircleM > 0f && innerHoleCircleM < outerHalfM)
                {
                    float rSq = (float)(lx * lx + lz * lz);
                    float depressOuterM = innerHoleCircleM + MathF.Max(44.0f, stepM * 1.5f);
                    if (rSq < depressOuterM * depressOuterM)
                    {
                        float rDist = MathF.Sqrt(rSq);
                        y -= 3.5f * (1.0f - GodotMath.SmoothStep01(innerHoleCircleM + 8.0f, depressOuterM, rDist));
                    }
                }
                float gx = (paddedHeights[hRow + hx + 1] - paddedHeights[hRow + hx - 1]) * invTwoStepM;
                float gz = (paddedHeights[hRowUp + hx] - paddedHeights[hRowDn + hx]) * invTwoStepM;

                ringVerts[idx] = new Vector3((float)lx, y, (float)lz);
                ringNormals[idx] = new Vector3(-gx, 1.0f, -gz).Normalized();
                Vector3 tan = new Vector3(1.0f, gx, 0.0f).Normalized();
                int idx4 = idx * 4;
                ringTangents[idx4 + 0] = tan.X;
                ringTangents[idx4 + 1] = tan.Y;
                ringTangents[idx4 + 2] = tan.Z;
                ringTangents[idx4 + 3] = -1.0f;

                ringUvs[idx] = new Vector2((float)(wx / 8.0), (float)(wz / 8.0));

                Meter farXm = Meter.Create(wx);
                Meter farZm = Meter.Create(wz);
                int subX = WorldGrid.WorldToCoord(WorldGridLevel.L3, farXm);
                int subZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, farZm);
                if (subX != lastSubX || subZ != lastSubZ)
                {
                    lastSubX = subX;
                    lastSubZ = subZ;
                    lastEco = SampleCachedFarEco(field, ecoCache, subX, subZ);
                }

                float coniferCover = 1.0f - MathF.Exp(-0.52f * lastEco.ConiferLai);
                float totalCanopyCover = 1.0f - MathF.Exp(-0.46f * (lastEco.ConiferLai + lastEco.AspenLai));
                float canopyShade = Math.Clamp(0.68f * totalCanopyCover, 0.0f, 0.85f);
                float contactAo = Math.Clamp(1.0f - 0.20f * coniferCover, 0.72f, 1.0f);
                ringUvs2[idx] = new Vector2(contactAo, canopyShade);

                SurfaceWeightsFromByte(paddedSurfs[hRow + hx], out Color c0, out Color c1);
                SurfaceWeightsFromByte(paddedSurfs[hRow + hx + 1], out Color e0, out Color e1);
                SurfaceWeightsFromByte(paddedSurfs[hRow + hx - 1], out Color w_0, out Color w_1);
                SurfaceWeightsFromByte(paddedSurfs[hRowUp + hx], out Color s0, out Color s1);
                SurfaceWeightsFromByte(paddedSurfs[hRowDn + hx], out Color n0, out Color n1);
                Color w0 = (c0 * 2.0f + e0 + w_0 + s0 + n0) / 6.0f;
                Color w1 = (c1 * 2.0f + e1 + w_1 + s1 + n1) / 6.0f;
                // Shift meadow grass (w0.R) toward pine-needle duff (w0.G) under conifers to match loaded chunk ground tone.
                if (coniferCover > 0.02f && w0.R > 0.001f)
                {
                    float moved = w0.R * (coniferCover * 0.58f);
                    w0 = new Color(w0.R - moved, w0.G + moved, w0.B, w0.A);
                }

                bool isWater = paddedWater[hRow + hx] != 0;
                int wE = paddedWater[hRow + hx + 1];
                int wW = paddedWater[hRow + hx - 1];
                int wS = paddedWater[hRowUp + hx];
                int wN = paddedWater[hRowDn + hx];
                bool nearWater = !isWater && (wE + wW + wS + wN) > 0;
                if (nearWater)
                {
                    float wetAdd = 0.24f;
                    float keep = 1.0f - wetAdd;
                    w0 = new Color(w0.R * keep, w0.G * keep, w0.B * keep, w0.A * keep);
                    w1 = new Color(w1.R * keep, w1.G * keep, w1.B * keep, w1.A * keep + wetAdd);
                }

                ringColors[idx] = w0;
                ringCustom0[idx4 + 0] = w1.R;
                ringCustom0[idx4 + 1] = w1.G;
                ringCustom0[idx4 + 2] = w1.B;
                ringCustom0[idx4 + 3] = w1.A;

                float distWaterM = isWater ? 0.0f : (nearWater ? 2.4f : 6.0f);
                ringCustom1[idx4 + 0] = distWaterM;
                ringCustom1[idx4 + 1] = Math.Clamp(coniferCover * 0.34f, 0.0f, 0.45f); // canopy_deficit
                ringCustom1[idx4 + 2] = Math.Clamp(coniferCover * 0.08f, 0.0f, 0.14f); // berm_gain
                ringCustom1[idx4 + 3] = 1.0f;                                          // emergent_drift_mult

                // CUSTOM2.xy = water distance gradient pointing away from water; CUSTOM2.zw = snow drift grad (0 on macro).
                float wgX = nearWater ? (wW - wE) : 0.0f;
                float wgZ = nearWater ? (wN - wS) : 0.0f;
                float wgLen = MathF.Sqrt(wgX * wgX + wgZ * wgZ);
                if (wgLen > 1e-4f)
                {
                    wgX /= wgLen;
                    wgZ /= wgLen;
                }
                ringCustom2[idx4 + 0] = wgX;
                ringCustom2[idx4 + 1] = wgZ;
                ringCustom2[idx4 + 2] = 0.0f;
                ringCustom2[idx4 + 3] = 0.0f;

                // CUSTOM3.x = trunk radiative melt proximity under conifer canopy.
                ringCustom3[idx4 + 0] = Math.Clamp(coniferCover * 0.16f, 0.0f, 0.25f);
                ringCustom3[idx4 + 1] = 0.0f;
                ringCustom3[idx4 + 2] = 0.0f;
                ringCustom3[idx4 + 3] = 0.0f;
            }
        });

        verts.AddRange(ringVerts);
        normals.AddRange(ringNormals);
        tangents.AddRange(ringTangents);
        colors.AddRange(ringColors);
        custom0.AddRange(ringCustom0);
        custom1.AddRange(ringCustom1);
        custom2.AddRange(ringCustom2);
        custom3.AddRange(ringCustom3);
        uvs.AddRange(ringUvs);
        uvs2.AddRange(ringUvs2);

        active = new bool[cells * cells];
        for (int iz = 0; iz < cells; iz++)
        {
            float cz = -outerHalfM + (iz + 0.5f) * stepM;
            for (int ix = 0; ix < cells; ix++)
            {
                float cx = -outerHalfM + (ix + 0.5f) * stepM;
                bool skip = (innerHoleSquareM > 0 && MathF.Abs(cx) < innerHoleSquareM && MathF.Abs(cz) < innerHoleSquareM)
                    || (innerHoleCircleM > 0f && cx * cx + cz * cz < innerHoleCircleM * innerHoleCircleM);
                if (skip) continue;

                active[iz * cells + ix] = true;
                int i00 = baseVert + iz * vSide + ix;
                int i10 = i00 + 1;
                int i01 = i00 + vSide;
                int i11 = i01 + 1;
                if (ShouldFlipQuadDiagonalAD(verts[i00].Y, verts[i10].Y, verts[i01].Y, verts[i11].Y))
                {
                    indices.Add(i00); indices.Add(i10); indices.Add(i11);
                    indices.Add(i00); indices.Add(i11); indices.Add(i01);
                }
                else
                {
                    indices.Add(i00); indices.Add(i10); indices.Add(i01);
                    indices.Add(i10); indices.Add(i11); indices.Add(i01);
                }
            }
        }

        // Inner boundary downward skirts prevent any T-junction or LOD seam at hole edges.
        var skirtVertMap = new Dictionary<int, int>();
        int GetSkirtVert(int srcIdx)
        {
            if (skirtVertMap.TryGetValue(srcIdx, out int dst))
                return dst;
            dst = verts.Count;
            skirtVertMap[srcIdx] = dst;
            verts.Add(verts[srcIdx] + new Vector3(0f, -skirtDepthM, 0f));
            normals.Add(normals[srcIdx]);
            colors.Add(colors[srcIdx]);
            uvs.Add(uvs[srcIdx]);
            uvs2.Add(uvs2[srcIdx]);
            int s4 = srcIdx * 4;
            tangents.Add(tangents[s4 + 0]);
            tangents.Add(tangents[s4 + 1]);
            tangents.Add(tangents[s4 + 2]);
            tangents.Add(tangents[s4 + 3]);
            custom0.Add(custom0[s4 + 0]);
            custom0.Add(custom0[s4 + 1]);
            custom0.Add(custom0[s4 + 2]);
            custom0.Add(custom0[s4 + 3]);
            custom1.Add(custom1[s4 + 0]);
            custom1.Add(custom1[s4 + 1]);
            custom1.Add(custom1[s4 + 2]);
            custom1.Add(custom1[s4 + 3]);
            custom2.Add(custom2[s4 + 0]);
            custom2.Add(custom2[s4 + 1]);
            custom2.Add(custom2[s4 + 2]);
            custom2.Add(custom2[s4 + 3]);
            custom3.Add(custom3[s4 + 0]);
            custom3.Add(custom3[s4 + 1]);
            custom3.Add(custom3[s4 + 2]);
            custom3.Add(custom3[s4 + 3]);
            return dst;
        }

        for (int iz = 0; iz < cells; iz++)
        {
            for (int ix = 0; ix < cells; ix++)
            {
                if (!active[iz * cells + ix]) continue;
                int i00 = baseVert + iz * vSide + ix;
                int i10 = i00 + 1;
                int i01 = i00 + vSide;
                int i11 = i01 + 1;

                if (iz > 0 && !active[(iz - 1) * cells + ix])
                    AddSkirtQuad(indices, i00, i10, GetSkirtVert(i00), GetSkirtVert(i10));
                if (iz + 1 < cells && !active[(iz + 1) * cells + ix])
                    AddSkirtQuad(indices, i11, i01, GetSkirtVert(i11), GetSkirtVert(i01));
                if (ix > 0 && !active[iz * cells + (ix - 1)])
                    AddSkirtQuad(indices, i01, i00, GetSkirtVert(i01), GetSkirtVert(i00));
                if (ix + 1 < cells && !active[iz * cells + (ix + 1)])
                    AddSkirtQuad(indices, i10, i11, GetSkirtVert(i10), GetSkirtVert(i11));
            }
        }

        return gridHeights;
    }
}
