using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// Infinite 3D terrain and feature cell streamer with floating-origin rebasing.
/// Streams centered L3 (54 m x 54 m) cells around the survivor in three LOD tiers
/// (1 m near / 2 m mid / 6 m canopy horizon with vertical edge skirts) plus a nested
/// four-ring WorldGrid alpine horizon mesh out to 58.3 km with far-ring tree impostors
/// and resident geological blocks, prioritizes the camera look cone, prepares terrain
/// and feature buckets on background threads, and stays synced with ecohydrology and
/// watershed stage revisions.
/// </summary>
public partial class TerrainStreamer3D : Node3D
{
    private const int CellSpanM = 54;
    private const float CellSpanF = 54.0f;
    private const int CellGridSide = CellSpanM + 1; // 55
    private const int DefaultLoadRadiusCells = 6;   // 6 * 54 m = 324 m
    private const int MinLoadRadiusCells = 4;       // 4 * 54 m = 216 m (covers L4 = 162 m)
    private const int MaxLoadRadiusCells = 27;      // 27 * 54 m = 1,458 m (L6)
    private const int InfiniteLoadRadiusCells = 32; // 32 * 54 m = 1,728 m (full near-to-mid 3D canopy horizon)
    private const int MaxConcurrentBackgroundBuilds = 4;
    private const int MaxUploadsPerFrame = 1;
    private const double FloatingOriginThresholdM = 54.0;
    private const double FarRingRebuildDriftM = 270.0; // 5 * L3 (54 m): rebase O(1) on 54 m shifts, rebuild only on >= 270 m drift
    private const float EdgeSkirtDepthM = 10.0f;
    private const float MinFarRingHoleRadiusM = 180.0f;
    private const float FarRingSkirtDepthM = 48.0f;

    private const int FarRing1OuterHalfM = 1458;   // L6 = 1,458 m
    private const int FarRing1StepM = 27;          // 108 x 108 cells
    private const int FarRing1Cells = (FarRing1OuterHalfM * 2) / FarRing1StepM; // 108
    private const int FarRing1VSide = FarRing1Cells + 1;                        // 109

    private const int FarRing2OuterHalfM = 4374;   // L7 = 4,374 m
    private const int FarRing2StepM = 54;          // L3 = 54 m (162 x 162 cells)
    private const int FarRing2InnerSquareHalfM = 1350; // overlaps Ring 1 by 108 m
    private const int FarRing2Cells = (FarRing2OuterHalfM * 2) / FarRing2StepM; // 162
    private const int FarRing2VSide = FarRing2Cells + 1;                        // 163

    private const int FarRing3OuterHalfM = 19764;  // covers full L9/2 = 19,683 m (122 * 162 m)
    private const int FarRing3StepM = 162;         // L4 = 162 m (244 x 244 cells)
    private const int FarRing3InnerSquareHalfM = 4050; // overlaps Ring 2 by 324 m
    private const int FarRing3Cells = (FarRing3OuterHalfM * 2) / FarRing3StepM; // 244
    private const int FarRing3VSide = FarRing3Cells + 1;                        // 245

    private const int FarRing4OuterHalfM = 58320;  // ~36 mi radius distant Front Range horizon
    private const int FarRing4StepM = 243;         // half-L5 terrain sampling
    private const int FarRing4InnerSquareHalfM = 19440;// overlaps Ring 3 by 324 m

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
        public ArrayMesh NativeTerrain = null!;
        public Node3D FeaturesRoot = null!;
        public int LodStepM;
        public CellBoundaryMask BoundaryMask;
        public int FeatureVersion;
        public int CellFeatureRevision;
        public int WaterStageRevision;
        public IUnified2mHydrologySource? FeatureWaterSource;
        public bool HasDetailedTerrainData;
        public double MinXMeters;
        public double MinZMeters;
        public int VSide;
        public float[] GridHeights = null!;
        public byte[] GridSurfaces = null!;
        public ShoreSupportData ShoreSupport = ShoreSupportData.Empty;
        public ShoreLookup? Shore;
        public Vector3[] GridNormals = null!;
        public float[] GridCustom1 = null!;
        public float[] GridCustom3 = null!;
        public Vector2[] GridUvs2 = null!;
        public int ExposedRootCount;
        public int GrassTuftCount;
        public List<(MultiMeshInstance3D Node, BucketLodCategory Category, float BaseVisEndM, float BaseVisMarginM)> LodBuckets = new();
    }

    internal sealed class PreparedBucket
    {
        public Mesh Mesh = null!;
        public Material? Material;
        public List<Transform3D> Transforms = null!;
        public List<Color>? Colors;
        public bool CastShadow;
        public float VisibilityRangeEndM;
        public float VisibilityRangeEndMarginM;
        public float LodBias;
        public BucketLodCategory LodCategory = BucketLodCategory.Default;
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
        WaterAndTerrain = 3,
    }

    internal sealed class PreparedCell
    {
        public CellCoord Coord;
        public int LodStepM;
        public CellBoundaryMask BoundaryMask;
        public int FeatureVersion;
        public int InFlightFeatureVersion;
        public int CellFeatureRevision;
        public int BedRevision;
        public int WaterStageRevision;
        public IUnified2mHydrologySource? FeatureWaterSource;
        public int InFlightWaterStageRevision;
        public int RebuildGeneration;
        public CellRebuildKind RebuildKind;
        public bool HasDetailedTerrainData;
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
        public int TopTriangleIndexCount;
        public float[] GridHeights = null!;
        public ShoreSupportData ShoreSupport = ShoreSupportData.Empty;
        public ShoreLookup? Shore;
        public byte[] GridSurfaces = null!;
        public WaterSample[]? GridWaterSamples;
        public bool CellHasAnyWater;
        public List<PreparedBucket> FeatureBuckets = new();
        public Vector3[]? WaterVerts;
        public Vector3[]? WaterNormals;
        public float[]? WaterCustom0;
        public Vector2[]? WaterUvs2;
        public int[]? WaterIndices;
        public int ExposedRootCount;
        public int GrassTuftCount;
        public List<DynamicLogSpec> DynamicLogs = new();
    }

    private struct BorderTreeSample
    {
        public float LocalX;
        public float LocalZ;
        public float HeightM;
        public float ScaleFrac;
        public float RadiusMeters;
        public bool IsConifer;
        public bool IsSnag;
        public float Deadness;
    }

    private struct BorderObstacleSample
    {
        public WorldFeature Feature;
        public float LocalX;
        public float LocalZ;
        public float YawRadians;
    }

    internal sealed class PreparedFarRing
    {
        public double OriginXMeters;
        public double OriginZMeters;
        public float HoleRadiusM;
        public int WeatherResetRevision;
        public int RebuildGeneration;
        public bool FromCache;
        public bool HasCompleteStageBData;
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
        public readonly List<DynamicLogSpec>? Logs;

        public PendingDynamicObstacleOp(int cellTag, List<DynamicLogSpec>? logs)
        {
            CellTag = cellTag;
            Logs = logs;
        }
    }

    private readonly List<PendingDynamicObstacleOp> _pendingDynObstacleOps = new();

    /// <summary>
    /// Flushes deferred cell log obstacle removals and registrations into <see cref="DynamicWaterField"/>.
    /// The main thread maintains these visual obstacles for the spray renderer.
    /// </summary>
    public void FlushPendingDynamicWaterObstacles(DynamicWaterField dyn)
    {
        if (dyn == null || _pendingDynObstacleOps.Count == 0)
            return;

        for (int opIdx = 0; opIdx < _pendingDynObstacleOps.Count; opIdx++)
        {
            PendingDynamicObstacleOp op = _pendingDynObstacleOps[opIdx];
            dyn.RemoveObstaclesByTag(op.CellTag);
            if (op.Logs != null)
            {
                for (int i = 0; i < op.Logs.Count; i++)
                {
                    DynamicLogSpec log = op.Logs[i];
                    dyn.AddVisualLogTag(
                        op.CellTag,
                        Meter.Create(log.StartXMeters),
                        Meter.Create(log.StartZMeters),
                        Meter.Create(log.EndXMeters),
                        Meter.Create(log.EndZMeters),
                        Meter.Create(log.RadiusMeters),
                        Fraction.Of(log.UnderGapFrac));
                }
            }
        }
        _pendingDynObstacleOps.Clear();
    }

    private readonly Dictionary<CellCoord, LoadedCell> _loaded = new();
    private readonly Dictionary<CellCoord, (int TargetLod, int Version, int CellFeatureRev, bool HasDetailedTerrainData, int GridStep)> _desiredCells = new();
    private readonly List<CellCoord> _unloadScratch = new();
    private readonly List<(CellCoord Coord, int TargetLod, int Version, int CellFeatureRev, float Priority, bool IsNearLodUpgrade, CellRebuildKind RebuildKind, bool HasDetailedTerrainData)> _buildScratch = new();
    private readonly HashSet<(CellCoord Coord, int Lod, int Version, int WaterStageRev, int RebuildGen)> _inFlight = new();
    private readonly List<(CellCoord Coord, int Lod, int Version, int WaterStageRev, int RebuildGen)> _inFlightRemoveScratch = new();
    private readonly ConcurrentQueue<PreparedCell> _readyQueue = new();
    private readonly List<PreparedCell> _readyPending = new();
    private readonly ConcurrentQueue<PreparedFarRing> _readyFarRing = new();
    private readonly Queue<CellCoord> _pendingDirtyBedCells = new();
    private readonly HashSet<CellCoord> _pendingDirtyBedSet = new();
    private readonly ConcurrentQueue<PreparedCell> _readyDirtyBedQueue = new();
    private readonly List<CellCoord> _stagedBootstrapCoords = new();
    private readonly ConcurrentQueue<PreparedCell> _stagedReadyQueue = new();
    private readonly List<PreparedCell> _stagedFreshCellsForCache = new();
    private WorldStartupCache? _startupCache;
    private WorldStartupCache.AssetRegistry? _cacheRegistry;
    private WorldStartupCache.CacheKey _stagedCacheKey;
    private bool _stagedCellsFromCache;
    private int _stagedTotalCount;
    private int _stagedUploadedCount;
    private int _stagedNextIndex;
    private bool _dirtyBedTaskInFlight;
    private int _inFlightCount;
    private bool _farRingInFlight;
    private int _rebuildGeneration;
    private int _lastWeatherResetRevision = -1;
    private bool _hasPrevPlayerPos;
    private double _prevPlayerX;
    private double _prevPlayerZ;
    private Vector2 _lastMoveDir2 = Vector2.Zero;
    private volatile bool _disposed;
    private int _activeBackgroundTasks;
    private readonly ManualResetEventSlim _allBackgroundTasksDone = new ManualResetEventSlim(true);
    private readonly object _bgTrackLock = new();
    private bool _bgEventDisposed;

    private Task RunTrackedBackgroundTask(Action work)
    {
        lock (_bgTrackLock)
        {
            if (_disposed || _bgEventDisposed)
                return Task.CompletedTask;
            if (_activeBackgroundTasks++ == 0)
                _allBackgroundTasksDone.Reset();
        }

        try
        {
            return Task.Run(() =>
            {
                try
                {
                    if (!_disposed)
                        work();
                }
                finally
                {
                    lock (_bgTrackLock)
                    {
                        if (--_activeBackgroundTasks == 0 && !_bgEventDisposed)
                            _allBackgroundTasksDone.Set();
                    }
                }
            });
        }
        catch
        {
            lock (_bgTrackLock)
            {
                if (--_activeBackgroundTasks == 0 && !_bgEventDisposed)
                    _allBackgroundTasksDone.Set();
            }
            throw;
        }
    }

    public bool UseWorldStartupCache { get; set; } = true;
    public bool ForceFreshWorldStartup { get; set; }
    public bool DisablePlayAssets { get; set; }

    private WildernessAssets _assets = null!;
    private MeshInstance3D _farRingMesh = null!;
    private MultiMeshInstance3D _coniferImpostors = null!;
    private MultiMeshInstance3D _deciduousImpostors = null!;
    private readonly List<MultiMeshInstance3D> _farBoulderSectors = new(16);
    private readonly List<MultiMeshInstance3D> _farOutcropSectors = new(24);
    private bool _farRingInitialized;
    private bool _farRingDirty;
    private double _farRingOriginX;
    private double _farRingOriginZ;
    private StandardMaterial3D _trackMat = null!;
    private Mesh _trackMesh = null!;
    private TerrainField? _terrainRef;
    private Image? _snowLutImage;
    private ImageTexture? _snowLutTexture;
    private readonly Meter[] _snowLutBuffer =
        new Meter[RockiesWeatherModel.SnowpackTableElevBands * RockiesWeatherModel.SnowpackTableChannels];

    public float RealTreesLodMeters { get; private set; } = 324.0f;
    public float BouldersLodMeters { get; private set; } = 4374.0f;
    public float SmallRocksLodMeters { get; private set; } = 162.0f;
    public float PlantsGrassLodMeters { get; private set; } = 54.0f;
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
        public float GrassSpreadMult { get; set; } = 0.92f;
        public float GrassHeightMult { get; set; } = 1.08f;
        public float ShrubSpreadMult { get; set; } = 1.05f;
        public float ShrubHeightMult { get; set; } = 1.15f;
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
        _assets?.SetPropSnowCover(snowCover, snowMelt);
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
        _assets?.SetSeasonalFoliageState(
            aspenLeafFrac, aspenAutumnFrac, aspenSpringFrac,
            shrubLeafFrac, shrubAutumnFrac, shrubSpringFrac,
            grassCuringFrac, wildflowerBloomFrac);
    }

    public void SetWindState(Vector2 windDirXZ)
    {
        Vector2 dir = windDirXZ.LengthSquared() > 1e-6f ? windDirXZ.Normalized() : Vector2.Right;
        if (ProjectSettings.HasSetting("shader_globals/u_wind_dir_xz"))
            RenderingServer.GlobalShaderParameterSet("u_wind_dir_xz", dir);
    }

    public void SetWindState(float windDirX, float windDirZ)
        => SetWindState(new Vector2(windDirX, windDirZ));

    public void UpdateSnowpackLut(RockiesWeatherModel? weather)
    {
        if (weather == null || _assets == null || _assets.TerrainMaterial == null)
            return;

        const int channels = RockiesWeatherModel.SnowpackTableChannels;
        const int bands = RockiesWeatherModel.SnowpackTableElevBands;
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

        float minElevM = (float)RockiesWeatherModel.SnowpackTableMinElevAslMeters.Meters().ToDisplayDouble();
        float maxElevM = (float)RockiesWeatherModel.SnowpackTableMaxElevAslMeters.Meters().ToDisplayDouble();
        _assets.TerrainMaterial.SetShaderParameter("u_snow_lut_min_elev_m", minElevM);
        _assets.TerrainMaterial.SetShaderParameter("u_snow_lut_max_elev_m", maxElevM);
        _assets.TerrainMaterial.SetShaderParameter("u_snow_lut_enabled", 1.0f);
        _assets.SetPropSnowLut(_snowLutTexture, minElevM, maxElevM, enabled: true);
    }

    public void SetRealTreesLodMeters(float meters)
    {
        RealTreesLodMeters = meters;
        int desiredRadius = float.IsPositiveInfinity(meters)
            ? InfiniteLoadRadiusCells
            : Math.Clamp((int)MathF.Ceiling(meters / CellSpanF), MinLoadRadiusCells, MaxLoadRadiusCells);
        _loadRadiusCells = desiredRadius;

        float maxCellDistM = _loadRadiusCells * CellSpanF;
        float effHandoffDistM = float.IsPositiveInfinity(meters)
            ? maxCellDistM
            : MathF.Min(meters, maxCellDistM);
        float impostorFadeInM = MathF.Max(110.0f, effHandoffDistM - 48.0f);
        float impostorFadeOutM = float.IsPositiveInfinity(meters)
            ? 2600.0f
            : MathF.Min(2600.0f, MathF.Max(1320.0f, impostorFadeInM + 720.0f));
        _assets?.SetFarTreeImpostorFadeMeters(impostorFadeInM, fadeOutMeters: impostorFadeOutM);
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

    private void ApplyFarRockSectorLod(
        List<MultiMeshInstance3D> sectors,
        float maxRangeCapM,
        float minMarginM,
        float maxMarginM)
    {
        for (int i = 0; i < sectors.Count; i++)
        {
            MultiMeshInstance3D mmi = sectors[i];
            if (!GodotObject.IsInstanceValid(mmi)) continue;
            bool hasInstances = mmi.Multimesh != null && mmi.Multimesh.InstanceCount > 0;
            if (!hasInstances || BouldersLodMeters <= 0f)
            {
                mmi.Visible = false;
                continue;
            }

            mmi.Visible = true;
            if (float.IsPositiveInfinity(BouldersLodMeters))
            {
                mmi.VisibilityRangeEnd = 0f;
                mmi.VisibilityRangeEndMargin = 0f;
                mmi.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Disabled;
            }
            else
            {
                float endM = float.IsPositiveInfinity(maxRangeCapM)
                    ? BouldersLodMeters
                    : MathF.Min(BouldersLodMeters, maxRangeCapM);
                mmi.VisibilityRangeEnd = endM;
                mmi.VisibilityRangeEndMargin = MathF.Max(minMarginM, MathF.Min(maxMarginM, endM * 0.12f));
                mmi.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self;
            }
        }
    }

    private void ApplyBoulderLodToFarRing()
    {
        ApplyFarRockSectorLod(_farBoulderSectors, maxRangeCapM: 2600.0f, minMarginM: 24.0f, maxMarginM: 180.0f);
        ApplyFarRockSectorLod(_farOutcropSectors, maxRangeCapM: float.PositiveInfinity, minMarginM: 32.0f, maxMarginM: 240.0f);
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

    // Fixed-view profiling only. Leaves scene visibility and model state intact.
    internal void ProfileRenderGroup(string omit)
    {
        void Submit(VisualInstance3D? node, string group)
        {
            if (node == null || !IsInstanceValid(node)) return;
            bool hidden = omit == group || (omit == "props" && group is "trees" or "rocks" or "plants" or "debris");
            RenderingServer.InstanceSetVisible(node.GetInstance(), !hidden && node.IsVisibleInTree());
        }

        foreach (LoadedCell cell in _loaded.Values)
        {
            Submit(cell.TerrainMesh, "ground");
            foreach (var b in cell.LodBuckets)
            {
                Submit(b.Node, b.Category switch
                {
                    BucketLodCategory.RealTree => "trees",
                    BucketLodCategory.LargeBoulder or BucketLodCategory.SmallRock => "rocks",
                    BucketLodCategory.PlantAndGrass => "plants",
                    BucketLodCategory.WaterFx => "water",
                    _ => "debris"
                });
            }
        }
        Submit(_farRingMesh, "horizon");
        Submit(_coniferImpostors, "horizon");
        Submit(_deciduousImpostors, "horizon");
        foreach (MultiMeshInstance3D node in _farBoulderSectors) Submit(node, "horizon");
        foreach (MultiMeshInstance3D node in _farOutcropSectors) Submit(node, "horizon");
    }

    private bool IsVertexShrinkingFoliageBucket(MultiMeshInstance3D mmi)
    {
        if (_assets == null)
            return false;
        Shader? grassShader = _assets.GrassSeasonalShader;
        Shader? wildflowerShader = _assets.WildflowerSeasonalShader;
        if (grassShader == null && wildflowerShader == null)
            return false;

        bool MatchesVertexShrinkShader(Material? mat)
        {
            if (mat is not ShaderMaterial sm || sm.Shader == null)
                return false;
            if ((grassShader != null && ReferenceEquals(sm.Shader, grassShader))
                || (wildflowerShader != null && ReferenceEquals(sm.Shader, wildflowerShader)))
            {
                return true;
            }
            string path = sm.Shader.ResourcePath ?? "";
            return string.Equals(path, "res://Shaders/grass_seasonal.gdshader", StringComparison.OrdinalIgnoreCase)
                || string.Equals(path, "res://Shaders/wildflower_seasonal.gdshader", StringComparison.OrdinalIgnoreCase);
        }

        if (mmi.MaterialOverride != null)
            return MatchesVertexShrinkShader(mmi.MaterialOverride);

        Mesh? mesh = mmi.Multimesh?.Mesh;
        if (mesh == null)
            return false;
        int surfaceCount = mesh.GetSurfaceCount();
        if (surfaceCount <= 0)
            return false;
        for (int s = 0; s < surfaceCount; s++)
        {
            if (!MatchesVertexShrinkShader(mesh.SurfaceGetMaterial(s)))
                return false;
        }
        return true;
    }

    private void ApplyLodToBucketNode(MultiMeshInstance3D mmi, BucketLodCategory category, float baseEndM, float baseMarginM)
    {
        bool isVertexShrinkFoliage = category == BucketLodCategory.PlantAndGrass && IsVertexShrinkingFoliageBucket(mmi);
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
                if (isVertexShrinkFoliage)
                {
                    // Grass and wildflowers vertex-shrink to zero area by u_fade_end; avoid Godot screen-door dither.
                    mmi.VisibilityRangeEndMargin = 0f;
                    mmi.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Disabled;
                }
                else
                {
                    mmi.VisibilityRangeEndMargin = baseMarginM > 0f ? baseMarginM : MathF.Max(6.0f, MathF.Min(24.0f, baseEndM * 0.12f));
                    mmi.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self;
                }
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
        // Close-range high-poly Boulder01/GraniteOutcrop cell buckets hand off to the lightweight
        // 80-tri far-ring rock proxies at baseEndM (216-270 m) so heavy meshes never render at km distances.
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
        // Add the bucket's horizontal AABB half-diagonal so edge instances do not pop out early.
        Aabb aabb = mmi.Multimesh != null ? mmi.Multimesh.GetAabb() : mmi.GetAabb();
        float aabbHalfRadius = 0.5f * MathF.Sqrt(aabb.Size.X * aabb.Size.X + aabb.Size.Z * aabb.Size.Z);
        if (isVertexShrinkFoliage)
        {
            // Grass and wildflowers smoothly vertex-shrink to zero area by u_fade_end; disable screen-door fade.
            mmi.VisibilityRangeEnd = overrideDistM + aabbHalfRadius;
            mmi.VisibilityRangeEndMargin = 0f;
            mmi.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Disabled;
            return;
        }
        float effectiveEnd = overrideDistM + MathF.Min(aabbHalfRadius, 27.0f);
        mmi.VisibilityRangeEnd = effectiveEnd;
        mmi.VisibilityRangeEndMargin = category == BucketLodCategory.SmallRock && overrideDistM <= 27.0f
            ? MathF.Max(4.0f, MathF.Min(MathF.Max(baseMarginM, overrideDistM * 0.15f), 12.0f))
            : MathF.Max(8.0f, MathF.Min(MathF.Max(baseMarginM, overrideDistM * 0.12f), 40.0f));
        mmi.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self;
    }

    public override void _Ready()
    {
        _assets = WildernessAssets.LoadAll(DisablePlayAssets);
        _assets.BindOptionalWoodOverrides();
        _snagProfile = new LogProfile(_assets.FallenDeadSnag);
        _pineRemnants = new PineRemnants(_assets);
        _assets.SetFoliageWorldOrigin((float)OriginXMeters, (float)OriginZMeters);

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

        _deciduousImpostors = new MultiMeshInstance3D
        {
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            CustomAabb = impostorBounds,
            Visible = false,
        };
        AddChild(_deciduousImpostors);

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

    public void ShutdownBackgroundWorkers(TimeSpan? timeout = null)
    {
        bool waitNeeded;
        lock (_bgTrackLock)
        {
            _disposed = true;
            waitNeeded = !_bgEventDisposed && _activeBackgroundTasks > 0;
        }

        if (waitNeeded)
        {
            bool completed = _allBackgroundTasksDone.Wait(timeout ?? TimeSpan.FromSeconds(5.0));
            if (!completed)
            {
                int remaining;
                lock (_bgTrackLock)
                    remaining = _activeBackgroundTasks;
                GD.PrintErr($"[TerrainStreamer3D] Shutdown timed out waiting for {remaining} background worker(s).");
            }
        }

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

    public override void _ExitTree()
    {
        ShutdownBackgroundWorkers();
        ClearBedTracking();

        ShaderMaterial? terrainMat = _assets?.TerrainMaterial;
        if (terrainMat != null && IsInstanceValid(terrainMat))
            terrainMat.SetShaderParameter("u_snow_lut_tex", default(Variant));
        _assets?.ClearPropSnowLut();
        if (_snowLutTexture != null && IsInstanceValid(_snowLutTexture))
            _snowLutTexture.Dispose();
        _snowLutTexture = null;
        if (_snowLutImage != null && IsInstanceValid(_snowLutImage))
            _snowLutImage.Dispose();
        _snowLutImage = null;

        foreach (LoadedCell cell in _loaded.Values)
        {
            if (IsInstanceValid(cell.TerrainMesh))
                cell.TerrainMesh.Mesh = null;
            if (IsInstanceValid(cell.NativeTerrain))
                cell.NativeTerrain.Dispose();
            cell.NativeTerrain = null!;
        }
        _loaded.Clear();

        if (IsInstanceValid(_farRingMesh))
        {
            Mesh? farMesh = _farRingMesh.Mesh;
            _farRingMesh.Mesh = null;
            if (farMesh != null && IsInstanceValid(farMesh))
                farMesh.Dispose();
        }

        bool noActiveBg;
        lock (_bgTrackLock)
        {
            noActiveBg = _activeBackgroundTasks == 0;
            if (!_bgEventDisposed && noActiveBg)
            {
                _bgEventDisposed = true;
                _allBackgroundTasksDone.Dispose();
            }
        }
        if (noActiveBg)
        {
            _pineRemnants?.Dispose();
            _pineRemnants = null!;
            _assets?.Dispose();
            _assets = null!;
            if (IsInstanceValid(_trackMesh))
                _trackMesh.Dispose();
            _trackMesh = null!;
            if (IsInstanceValid(_trackMat))
                _trackMat.Dispose();
            _trackMat = null!;
        }
    }

    /// <summary>Converts 64-bit world coordinates to floating-origin local Godot Vector3.</summary>
    public Vector3 WorldToLocal(double worldX, double worldY, double worldZ)
        => new Vector3((float)(worldX - OriginXMeters), (float)worldY, (float)(worldZ - OriginZMeters));

    /// <summary>
    /// Rebases the floating origin if the survivor has walked far from local (0, 0),
    /// shifting all loaded cell roots atomically with zero mesh rebuilds.
    /// </summary>
    public bool RebaseOriginIfNeeded(double playerWorldX, double playerWorldZ)
    {
        double dx = playerWorldX - OriginXMeters;
        double dz = playerWorldZ - OriginZMeters;
        if (dx * dx + dz * dz <= FloatingOriginThresholdM * FloatingOriginThresholdM)
            return false;

        double cellSize = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
        OriginXMeters = Math.Round(playerWorldX / cellSize) * cellSize;
        OriginZMeters = Math.Round(playerWorldZ / cellSize) * cellSize;
        _assets?.SetFoliageWorldOrigin((float)OriginXMeters, (float)OriginZMeters);

        foreach (LoadedCell cell in _loaded.Values)
        {
            (Meter ox, Meter oz) = cell.Coord.OriginMeters();
            cell.Root.Position = WorldToLocal(ox.Meters().ToDisplayDouble(), 0.0, oz.Meters().ToDisplayDouble());
        }
        if (_farRingInitialized && double.IsFinite(_farRingOriginX) && double.IsFinite(_farRingOriginZ))
        {
            var farOffset = new Vector3(
                (float)(_farRingOriginX - OriginXMeters),
                0f,
                (float)(_farRingOriginZ - OriginZMeters));
            SetFarRingPosition(farOffset);
            _coniferImpostors.Position = farOffset;
            _deciduousImpostors.Position = farOffset;
            for (int i = 0; i < _farBoulderSectors.Count; i++)
                if (GodotObject.IsInstanceValid(_farBoulderSectors[i])) _farBoulderSectors[i].Position = farOffset;
            for (int i = 0; i < _farOutcropSectors.Count; i++)
                if (GodotObject.IsInstanceValid(_farOutcropSectors[i])) _farOutcropSectors[i].Position = farOffset;
        }
        return true;
    }

    internal static readonly Mesh.ArrayFormat TerrainMeshFormatFlags = (Mesh.ArrayFormat)(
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

    internal static ArrayMesh BuildTerrainArrayMesh(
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
        ArrayMesh? reuseMesh = null)
    {
        var arrays = BuildTerrainSurfaceArrays(
            verts, normals, tangents, colors, uvs, uvs2, custom0, custom1, custom2, custom3, indices);
        ArrayMesh mesh = reuseMesh ?? new ArrayMesh();
        if (reuseMesh != null)
            mesh.ClearSurfaces();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays, null, null, TerrainMeshFormatFlags);
        return mesh;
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
}
