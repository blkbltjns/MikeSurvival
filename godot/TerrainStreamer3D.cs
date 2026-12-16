using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MikeSurvival.Model;
using MikeSurvival.GpuCompute;

namespace MikeSurvival.Godot;

/// <summary>
/// Infinite 3D terrain and feature cell streamer with floating-origin rebasing.
/// Streams centered L3 (54 m Ãƒâ€” 54 m) cells around the survivor in three LOD tiers
/// (1 m hero / 2 m L0 near / 6 m L1 canopy horizon with vertical edge skirts) plus a
/// nested three-ring WorldGrid alpine horizon mesh out to L9/2 (19.7 km) with far-ring
/// tree impostors and resident geological blocks, prioritizes the camera look cone,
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
        public ArrayMesh NativeTerrain = null!;
        public Node3D FeaturesRoot = null!;
        public int LodStepM;
        public ushort OuterLod2EdgeMask;
        public int FeatureVersion;
        public int CellFeatureRevision;
        public int WaterStageRevision;
        public IUnified2mHydrologySource FeatureWaterSource = null!;
        public bool CellStageBReady;
        public double MinXMeters;
        public double MinZMeters;
        public int VSide;
        public float[] GridHeights = null!;
        public byte[] GridSurfaces = null!;
        public byte[] ShoreSupport = Array.Empty<byte>();
        public ShoreLookup Shore = null!;
        public Vector3[] GridNormals = null!;
        public float[] GridCustom1 = null!;
        public Vector2[] GridUvs2 = null!;
        public int ExposedRootCount;
        public int GrassTuftCount;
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
        public ushort OuterLod2EdgeMask;
        public int FeatureVersion;
        public int InFlightFeatureVersion;
        public int CellFeatureRevision;
        public int BedRevision;
        public int WaterStageRevision;
        public IUnified2mHydrologySource FeatureWaterSource = null!;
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
        public byte[] ShoreSupport = Array.Empty<byte>();
        public ShoreLookup Shore = null!;
        public byte[] GridSurfaces = null!;
        public WaterSample[] GridWaterSamples = null!;
        public bool CellHasAnyWater;
        public List<PreparedBucket> FeatureBuckets = new();
        public Vector3[] WaterVerts = null!;
        public Vector3[] WaterNormals = null!;
        public float[] WaterCustom0 = null!;
        public Vector2[] WaterUvs = null!;
        public Vector2[] WaterUvs2 = null!;
        public int[] WaterIndices = null!;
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
        public double RockRadiusM;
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
        public readonly List<DynamicLogSpec> Logs;

        public PendingDynamicObstacleOp(int cellTag, List<DynamicLogSpec> logs)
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
    private readonly Dictionary<CellCoord, (int TargetLod, int Version, int CellFeatureRev, bool StageBReady, int GridStep)> _desiredCells = new();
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
        public float RootStartYOffsetM { get; set; } = -0.05f;
        public float RootTipYOffsetM { get; set; } = -0.18f;
        public float GrassSpreadMult { get; set; } = 0.92f;
        public float GrassHeightMult { get; set; } = 1.08f;
        public float ShrubSpreadMult { get; set; } = 1.05f;
        public float ShrubHeightMult { get; set; } = 1.15f;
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

    // Fixed-view profiling only. Leave scene visibility and model state intact.
    internal void ProfileRenderGroup(string omit)
    {
        void Submit(VisualInstance3D node, string group)
        {
            if (!IsInstanceValid(node)) return;
            bool hidden = omit == group || (omit == "props" && group is "trees" or "rocks" or "plants" or "debris");
            RenderingServer.InstanceSetVisible(node.GetInstance(), !hidden && node.IsVisibleInTree());
        }

        foreach (var cell in _loaded.Values)
        {
            Submit(cell.TerrainMesh, "ground");
            foreach (var b in cell.LodBuckets)
                Submit(b.Node, b.Category switch
                {
                    BucketLodCategory.RealTree => "trees",
                    BucketLodCategory.LargeBoulder or BucketLodCategory.SmallRock => "rocks",
                    BucketLodCategory.PlantAndGrass => "plants",
                    BucketLodCategory.WaterFx => "water",
                    _ => "debris"
                });
        }
        Submit(_farRingMesh, "horizon");
        Submit(_coniferImpostors, "horizon");
        Submit(_decidImpostors, "horizon");
        foreach (var node in _farBoulderSectors) Submit(node, "horizon");
        foreach (var node in _farOutcropSectors) Submit(node, "horizon");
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
        _snagProfile = new LogProfile(_assets.FallenDeadSnag, upright: true);
        _trunkProfile = new LogProfile(_assets.DeadTreeTrunk, upright: false);
        _rootedProfile = new LogProfile(_assets.DeadTreeTrunk02, upright: false);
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
            SetFarRingPosition(farOffset);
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
        ushort outerMask = ComputeOuterLod2EdgeMask(coord, targetLod);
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
            _pendingDynObstacleOps.Add(new PendingDynamicObstacleOp(CellSourceTag(coord), null));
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

        // Track the published watershed revision for surface rebuilds.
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
            _pendingDynObstacleOps.Add(new PendingDynamicObstacleOp(CellSourceTag(coord), null));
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

            if (UseWorldStartupCache && buildCount > 0 && bootstrapTerrain.Unified2mHydrology == null)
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
            bool isPartial = cand.RebuildKind != CellRebuildKind.Full;
            bool isWaterOnly = cand.RebuildKind == CellRebuildKind.WaterOnly;
            bool isTerrainOnly = cand.RebuildKind == CellRebuildKind.TerrainOnly;
            int candLocalStageRev = world.Terrain.Unified2mHydrologyRevision;
            if (!_desiredCells.TryGetValue(cand.Coord, out var desired)
                || !ReferenceEquals(cand.FeatureWaterSource, world.Terrain.Unified2mHydrology)
                || desired.TargetLod != cand.LodStepM
                || (!isWaterOnly && GridStepMeters(cand.GridHeights) != desired.GridStep)
                || (!isPartial && desired.Version > 0 && desired.Version != cand.FeatureVersion)
                || (!isPartial && cand.LodStepM < 16 && desired.CellFeatureRev > 0 && desired.CellFeatureRev != cand.CellFeatureRevision)
                || (cand.CellStageBReady && (cand.WaterStageRevision != candLocalStageRev
                    || (isPartial && cand.InFlightWaterStageRevision != candLocalStageRev)))
                || cand.BedRevision != GetCellBedRevision(world.Terrain, cand.Coord, cellSize)
                || (!isWaterOnly && cand.OuterLod2EdgeMask != ComputeOuterLod2EdgeMask(cand.Coord, cand.LodStepM)))
            {
                _readyPending.RemoveAt(i);
                continue;
            }
            if (_loaded.TryGetValue(cand.Coord, out LoadedCell cur)
                && ((cur.CellStageBReady && !cand.CellStageBReady)
                    || (isPartial && !ReferenceEquals(cur.FeatureWaterSource, cand.FeatureWaterSource))
                    || (cur.LodStepM == cand.LodStepM
                        && ReferenceEquals(cur.FeatureWaterSource, cand.FeatureWaterSource)
                        && (isWaterOnly || GridStepMeters(cur.GridHeights) == GridStepMeters(cand.GridHeights))
                        && cur.OuterLod2EdgeMask == cand.OuterLod2EdgeMask
                        && cur.CellStageBReady == cand.CellStageBReady
                        && (isPartial || cand.LodStepM >= 16 || (cur.FeatureVersion == cand.FeatureVersion && cur.CellFeatureRevision == cand.CellFeatureRevision))
                        && (isTerrainOnly || cur.WaterStageRevision == cand.WaterStageRevision))))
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

        // A developer capture waits for all previously dispatched work to finish.
        // Resume speculative dispatch when the retained scene is released.
        if (DrainVisualWork) return;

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
            float[] waterOnlyHeights = canWaterOnly || canTerrainOnly ? loadedCell!.GridHeights : null!;
            byte[] previousSupport = canWaterOnly || canTerrainOnly ? loadedCell!.ShoreSupport : Array.Empty<byte>();
            int partialBedRev = (canWaterOnly || canTerrainOnly) ? GetCellBedRevision(world.Terrain, coord, cellSize) : 0;

            bool hasExistingState = world.Cells.TryGet(coord, out CellState existingState);
            ushort outerMask = ComputeOuterLod2EdgeMask(coord, targetLod);
            _inFlight.Add(key);
            Interlocked.Increment(ref _inFlightCount);
            if (targetLod >= 6)
                inFlightLod6++;
            if (isUnloadedCell && targetLod > 1)
                inFlightUnloadedNonLod1++;
            TerrainField terrain = world.Terrain;
            WorldCellStore cellStore = world.Cells;
            IUnified2mHydrologySource launchedSource = terrain.Unified2mHydrology!;
            bool needBgCellCreate = stageBReady && !hasExistingState;
            bool isStageAFallback = !stageBReady;

            _ = Task.Run(() =>
            {
                try
                {
                    if (_disposed)
                        return;
                    PreparedCell prepared;
                    byte[] nextSupport = canWaterOnly || canTerrainOnly
                        ? ReadShoreSupport(terrain, coord, targetLod, GridStepMeters(waterOnlyHeights), stageBReady)
                        : previousSupport;
                    bool movedBank = canWaterOnly && !previousSupport.AsSpan().SequenceEqual(nextSupport);
                    // A snow contour alone cannot move a feature. Changes to the
                    // refined bed or its stitched edges require new anchor heights.
                    bool refitAnchors = (canTerrainOnly && (previousSupport.Length != 0 || nextSupport.Length != 0))
                        || (movedBank && !SameShoreFootprint(previousSupport, nextSupport));
                    if (canWaterOnly && !movedBank)
                    {
                        prepared = PrepareCellWaterOnlyData(
                            terrain, coord, targetLod, outerMask, stateVersion, cellFeatureRev, partialBedRev, waterOnlyHeights, isStageAFallback);
                        prepared.InFlightFeatureVersion = stateVersion;
                        prepared.InFlightWaterStageRevision = launchedWaterStageRev;
                    }
                    else if (!refitAnchors && (canTerrainOnly || movedBank))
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
                        if (movedBank) prepared.RebuildKind = CellRebuildKind.WaterAndTerrain;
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
                    // Tag the request, even when its partial worker starts after an attachment.
                    prepared.FeatureWaterSource = launchedSource;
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
            world.Weather.HourOfDay.Hours().ToDisplayDouble(),
            world.Weather.Override);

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
        if (world.Terrain.Unified2mHydrology != null
            || !_startupCache.TryLoadCells(cacheKey, _cacheRegistry, out List<PreparedCell> rawCells))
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
            ushort expectedMask = ComputeOuterLod2EdgeMask(req.Coord, req.TargetLod);
            int expectedSide = CellSpanM / _desiredCells[req.Coord].GridStep + 1;
            if (!byCoord.TryGetValue(req.Coord, out PreparedCell cached)
                || cached.LodStepM != req.TargetLod
                || cached.GridHeights.Length != expectedSide * expectedSide
                || cached.OuterLod2EdgeMask != expectedMask
                || cached.CellStageBReady != req.StageBReady
                || cached.FeatureVersion != req.Version
                || cached.CellFeatureRevision != req.CellFeatureRev
                || cached.BedRevision != GetCellBedRevision(world.Terrain, req.Coord, cellSize)
                || cached.WaterStageRevision != currentWaterStageRev
                || !cached.ShoreSupport.AsSpan().SequenceEqual(ReadShoreSupport(world.Terrain, req.Coord,
                    req.TargetLod, _desiredCells[req.Coord].GridStep, req.StageBReady)))
            {
                return false;
            }
            matched.Add(cached);
        }

        // Water geometry belongs to the current publication, even on a terrain cache hit.
        Parallel.ForEach(matched, cell => PopulateCellWater(world.Terrain, cell, cell.GridHeights));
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
        // Track the published watershed revision for surface rebuilds.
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

        if (UseWorldStartupCache && world.Terrain.Unified2mHydrology == null
            && !_stagedCellsFromCache && _stagedFreshCellsForCache.Count == _stagedTotalCount && _stagedTotalCount > 0)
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

                int gridStep = StreamTerrainStep(world.Terrain, coord, targetLod, stageBReady);
                _desiredCells[coord] = (targetLod, stateVersion, cellFeatureRev, stageBReady, gridStep);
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
            ushort outerMask = ComputeOuterLod2EdgeMask(coord, targetLod);

            bool isLodUpgrade = !hasLoaded || existing.LodStepM > targetLod;
            bool isStageBUpgrade = hasLoaded && !existing.CellStageBReady && stageBReady;
            bool isVersionRebuildOnly = hasLoaded && existing.LodStepM == targetLod
                && targetLod < 16
                && stageBReady
                && (existing.FeatureVersion != stateVersion || existing.CellFeatureRevision != cellFeatureRev);
            bool isWaterStageStale = hasLoaded
                && existing.CellStageBReady
                && existing.WaterStageRevision != currentWaterStageRev;
            bool isOuterEdgeStale = hasLoaded && existing.LodStepM == targetLod && kv.Value.GridStep <= 2
                && existing.OuterLod2EdgeMask != outerMask;
            bool isFullRebuild = isLodUpgrade
                // Placement depends on the first published channel even if eco IDs are unchanged.
                || (hasLoaded && !ReferenceEquals(existing.FeatureWaterSource, world.Terrain.Unified2mHydrology))
                || (hasLoaded && (existing.LodStepM != targetLod || GridStepMeters(existing.GridHeights) != kv.Value.GridStep))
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

    private static int GridStepMeters(float[] heights)
        => CellSpanM / ((int)MathF.Sqrt(heights.Length) - 1);

    private static int StreamTerrainStep(TerrainField field, CellCoord coord, int lodStep, bool stageBReady)
    {
        if (lodStep == 1) return lodStep;
        if (field.Unified2mHydrology is not GpuWatershedCompute gpu) return lodStep;
        (Meter ox, Meter oz) = coord.OriginMeters();
        Meter span = WorldCellStore.CellSizeMeters;
        if (stageBReady && gpu.HasPublishedSurfaceWater(ox, oz, span)) return 1;
        if (lodStep > 2 && (gpu.HasPublishedSurfaceWater(ox - span, oz, span)
            || gpu.HasPublishedSurfaceWater(ox + span, oz, span)
            || gpu.HasPublishedSurfaceWater(ox, oz - span, span)
            || gpu.HasPublishedSurfaceWater(ox, oz + span, span)))
            return 2;
        return lodStep;
    }

    private ushort ComputeOuterLod2EdgeMask(CellCoord coord, int targetLod)
    {
        if (_desiredCells.TryGetValue(coord, out var here)) targetLod = here.GridStep;
        if (targetLod != 1 && targetLod != 2)
            return 0;

        bool IsOuter(int dx, int dz)
        {
            var nb = new CellCoord(coord.CellX + dx, coord.CellZ + dz);
            return !_desiredCells.TryGetValue(nb, out var d)
                || d.GridStep > targetLod;
        }

        ushort mask = 0;
        if (IsOuter(-1, 0)) mask |= 1 << 0;
        if (IsOuter( 1, 0)) mask |= 1 << 1;
        if (IsOuter( 0,-1)) mask |= 1 << 2;
        if (IsOuter( 0, 1)) mask |= 1 << 3;
        // A one-metre base uses bits 4â€“7 for transitions to an
        // unrefined one-metre neighbour. At two metres it stores the four
        // corner flags needed by ComputeLod2Fade.
        if (targetLod == 1)
        {
            bool Unrefined(int dx, int dz)
                => _desiredCells.TryGetValue(new CellCoord(coord.CellX + dx, coord.CellZ + dz), out var d)
                    && (d.TargetLod > 2 || !d.StageBReady);
            if (Unrefined(-1, 0)) mask |= 1 << 4;
            if (Unrefined( 1, 0)) mask |= 1 << 5;
            if (Unrefined( 0,-1)) mask |= 1 << 6;
            if (Unrefined( 0, 1)) mask |= 1 << 7;
            // A diagonal can be coarse even when both edge neighbours
            // refine. All four participants must retain the same corner.
            if (IsOuter(-1,-1) || Unrefined(-1,-1)) mask |= 1 << 8;
            if (IsOuter( 1,-1) || Unrefined( 1,-1)) mask |= 1 << 9;
            if (IsOuter(-1, 1) || Unrefined(-1, 1)) mask |= 1 << 10;
            if (IsOuter( 1, 1) || Unrefined( 1, 1)) mask |= 1 << 11;
            return mask;
        }
        if (IsOuter(-1,-1)) mask |= 1 << 4;
        if (IsOuter( 1,-1)) mask |= 1 << 5;
        if (IsOuter(-1, 1)) mask |= 1 << 6;
        if (IsOuter( 1, 1)) mask |= 1 << 7;
        return mask;
    }

    private (CellCoord Coord, int TargetLod, ushort OuterLod2EdgeMask, int StateVersion, int CellFeatureRev, WorldFeature[] Features, BorderTreeSample[] BorderTrees, BorderObstacleSample[] BorderObstacles, bool StageBReady)[]
        BuildCellSnapshots(TerrainField terrain, WorldCellStore cells, int buildCount)
    {
        var snapshots = new (CellCoord Coord, int TargetLod, ushort OuterLod2EdgeMask, int StateVersion, int CellFeatureRev, WorldFeature[] Features, BorderTreeSample[] BorderTrees, BorderObstacleSample[] BorderObstacles, bool StageBReady)[buildCount];
        for (int i = 0; i < buildCount; i++)
        {
            var (coord, targetLod, stateVersion, cellFeatureRev, _, _, _, stageBReady) = _buildScratch[i];
            WorldFeature[] featuresSnapshot = Array.Empty<WorldFeature>();
            BorderTreeSample[] borderTrees = Array.Empty<BorderTreeSample>();
            BorderObstacleSample[] borderObstacles = Array.Empty<BorderObstacleSample>();
            ushort outerMask = ComputeOuterLod2EdgeMask(coord, targetLod);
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

    internal uint SnowGeometryRevision { get; private set; }

    internal int SnowElement(double x, double z, out MeshInstance3D owner, out ArrayMesh mesh, out int west, out int north)
    {
        owner = null!;
        mesh = null!;
        west = north = 0;
        if (!_loaded.TryGetValue(CellCoord.FromWorld(Meter.Create(x), Meter.Create(z)), out var cell)) return 0;
        owner = cell.TerrainMesh;
        mesh = cell.NativeTerrain;
        west = (int)cell.MinXMeters;
        north = (int)cell.MinZMeters;
        if (cell.Shore?.QuarterGrid((int)(x - west), (int)(z - north)) == true) return 1;
        return 4 * (CellSpanM / (cell.VSide - 1));
    }

    // Return corners of an actual rendered terrain triangle. The opaque vertex
    // stage evaluates snow at those corners before raster interpolation.
    internal bool SnowTriangle(double x, double z, out Vector3 a, out Vector3 b, out Vector3 c)
    {
        a = b = c = default;
        if (!TryGetDisplaySurface(x, z, out var cell, out _, out int i, out int j, out int k, out int l,
            out float wi, out float wj, out float wk, out float wl)) return false;
        int side = cell.VSide;
        int step = CellSpanM / (side - 1);
        float fx = (float)(x - cell.MinXMeters) / step - i % side;
        float fz = (float)(z - cell.MinZMeters) / step - i / side;
        if (i != l)
        {
            var grid = cell.GridHeights;
            if (ShouldFlipQuadDiagonalAD(grid[i], grid[j], grid[k], grid[l]))
            {
                if (fz <= fx) { wi = 1 - fx; wj = fx - fz; wk = fz; k = l; }
                else { wi = 1 - fz; wj = fx; wk = fz - fx; j = l; }
            }
            else if (fx + fz <= 1) { wi = 1 - fx - fz; wj = fx; wk = fz; }
            else { wi = fx + fz - 1; wj = 1 - fz; wk = 1 - fx; i = l; }
        }
        Vector3 Corner(int index, float w)
        {
            Vector3 local = cell.Shore?.Point(index) ?? new Vector3(index % side * step, 0, index / side * step);
            return new Vector3((float)(cell.MinXMeters + local.X), w, (float)(cell.MinZMeters + local.Z));
        }
        a = Corner(i, wi);
        b = Corner(j, wj);
        c = Corner(k, wk);
        return true;
    }

    private bool TryGetDisplaySurface(
        double wx, double wz,
        out LoadedCell cell, out float bareHeightMeters,
        out int i00, out int i10, out int i01, out int i11,
        out float w00, out float w10, out float w01, out float w11)
    {
        CellCoord coord = CellCoord.FromWorld(Meter.Create(wx), Meter.Create(wz));
        if (!_loaded.TryGetValue(coord, out cell!)
            || cell.GridHeights == null
            || cell.GridCustom1 == null
            || cell.GridUvs2 == null
            || cell.GridNormals == null
            || cell.VSide < 2
            || cell.LodStepM <= 0)
        {
            bareHeightMeters = 0f;
            i00 = i10 = i01 = i11 = 0;
            w00 = w10 = w01 = w11 = 0f;
            return false;
        }

        int gridStep = CellSpanM / (cell.VSide - 1);
        double fx = (wx - cell.MinXMeters) / gridStep;
        double fz = (wz - cell.MinZMeters) / gridStep;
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
        float x = (float)(wx - cell.MinXMeters), z = (float)(wz - cell.MinZMeters);
        if (cell.Shore == null || !cell.Shore.Sample(x, z, out bareHeightMeters,
                ref i00, ref i10, ref i01, ref i11, ref w00, ref w10, ref w01, ref w11))
            bareHeightMeters = SampleGridTriangleHeight(cell.GridHeights, cell.VSide, 0f, gridStep, x, z, cell.GridCustom1);
        return true;
    }

    /// <summary>
    /// Samples bare terrain height, bare unit normal, and per-vertex snow state (CUSTOM1 + canopy shade)
    /// at world (wx, wz), including actual refined bank and transition triangles.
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
        if (!TryGetDisplaySurface(
                wx, wz, out LoadedCell cell, out bareHeightMeters,
                out int i00, out int i10, out int i01, out int i11,
                out float w00, out float w10, out float w01, out float w11))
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
        => TryGetDisplaySurface(wx, wz, out _, out bareHeightMeters, out _, out _, out _, out _,
            out _, out _, out _, out _);

    // Linear reflectances [D] from the terrain material means, including
    // meadow ribbons and the soil, gravel and damp-bank texture tints.
    private static Vector3 GroundReflectance(byte surface) => surface switch
    {
        SurfGrass => new Vector3(0.118f, 0.118f, 0.044f),
        SurfDirt => new Vector3(0.093f, 0.063f, 0.042f),
        SurfGravel => new Vector3(0.179f, 0.158f, 0.141f),
        SurfRoad => new Vector3(0.080f, 0.070f, 0.060f),
        SurfSand => new Vector3(0.051f, 0.043f, 0.032f),
        SurfMud => new Vector3(0.032f, 0.020f, 0.006f),
        _ => new Vector3(0.22f, 0.22f, 0.22f), // granite, including exposed snow-bed rock
    };

    // Projected solid angle of a horizontal patch is h² dA / (h² + r²)².
    // Keep the samples on the world grid while the probe moves and rebases.
    // Only read resident terrain and published snow, never request a cell.
    internal bool TryGroundReflection(TerrainWorld world, double xMeters, double zMeters,
        Vector3 toSun, out Vector3 skyFactor, out Vector3 sunFactor)
    {
        skyFactor = sunFactor = Vector3.Zero;
        const int spacingMeters = 2;
        const float heightSq = 2f * 2f;
        double xBase = Math.Floor(xMeters / spacingMeters) * spacingMeters;
        double zBase = Math.Floor(zMeters / spacingMeters) * spacingMeters;
        float total = 0f;
        float beamTrans = (float)RockiesWeatherModel.CanopySolarTransmittanceFrac.ToDisplayDouble();
        for (int j = -2; j <= 3; j++)
        for (int i = -2; i <= 3; i++)
        {
            double wx = xBase + i * spacingMeters, wz = zBase + j * spacingMeters;
            float dx = (float)(wx - xMeters), dz = (float)(wz - zMeters);
            float rSq = dx * dx + dz * dz;
            if (rSq >= 36f) continue;
            Meter xm = Meter.Create(wx), zm = Meter.Create(wz);
            if (!_loaded.TryGetValue(CellCoord.FromWorld(xm, zm), out LoadedCell cell)
                || cell.VSide < 2 || cell.GridSurfaces == null) continue;
            int step = CellSpanM / (cell.VSide - 1);
            // The 1 m and 2 m grids have coincident points at every probe sample.
            if (step != 1 && step != 2) continue;
            int k = (int)(wz - cell.MinZMeters) / step * cell.VSide + (int)(wx - cell.MinXMeters) / step;
            Vector3 n = cell.GridNormals[k];
            float crown = cell.GridUvs2[k].Y;
            Vector3 albedo = GroundReflectance(cell.GridSurfaces[k]);
            Meter swe = world.Terrain.TrySampleWatershedSnowSweMeters(xm, zm, out Meter published)
                ? published
                : world.Weather.SampleSnowSweMeters(world.Terrain.ValleyDatumAslMeters + Meter.Create(cell.GridHeights[k]),
                    Fraction.Of(n.X), Fraction.Of(n.Y), Fraction.Of(n.Z), Fraction.Of(crown));
            // Same local snow toe, density and slope shedding as the terrain shader.
            float depthMeters = (float)swe.Meters().ToDisplayDouble() * (1000f / 310f);
            float snow = GodotMath.SmoothStep01(0.008f, 0.045f, depthMeters)
                * GodotMath.SmoothStep01(0.56f, 0.74f, n.Y);
            albedo = albedo.Lerp(new Vector3(0.84f, 0.87f, 0.91f), snow);

            float distanceSq = heightSq + rSq;
            float weight = heightSq / (distanceSq * distanceSq)
                * (1f - GodotMath.SmoothStep01(4f, 6f, MathF.Sqrt(rSq)));
            // Closed-canopy diffuse sky view from the weather snow bands.
            skyFactor += albedo * (weight * 0.5f * (1f + n.Y) * Mathf.Lerp(1f, 0.48f, crown));
            sunFactor += albedo * (weight * MathF.Max(0f, n.Dot(toSun)) * Mathf.Lerp(1f, beamTrans, crown));
            total += weight;
        }
        if (total == 0f) return false;
        skyFactor /= total;
        sunFactor /= total;
        return true;
    }

    private void ApplyPreparedCell(PreparedCell prepared)
    {
        if (prepared.RebuildKind is CellRebuildKind.WaterOnly or CellRebuildKind.WaterAndTerrain)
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
            if (prepared.RebuildKind == CellRebuildKind.WaterOnly) return;
        }

        if (prepared.RebuildKind is CellRebuildKind.TerrainOnly or CellRebuildKind.WaterAndTerrain)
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
                terrainCell.NativeTerrain);
            terrainCell.NativeTerrain = updatedTerrainMesh;
            terrainCell.TerrainMesh.Mesh = updatedTerrainMesh;
            terrainCell.VSide = (int)MathF.Sqrt(prepared.GridHeights.Length);
            terrainCell.GridHeights = prepared.GridHeights;
            terrainCell.GridSurfaces = prepared.GridSurfaces;
            terrainCell.ShoreSupport = prepared.ShoreSupport;
            terrainCell.Shore = ShoreLookup.From(prepared);
            SnowGeometryRevision++;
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

        entry.NativeTerrain = terrainMesh;
        entry.TerrainMesh.Mesh = terrainMesh;
        entry.TerrainMesh.CastShadow = prepared.LodStepM == 1
            ? GeometryInstance3D.ShadowCastingSetting.On
            : GeometryInstance3D.ShadowCastingSetting.Off;
        entry.MinXMeters = minX;
        entry.MinZMeters = minZ;
        entry.VSide = (int)MathF.Sqrt(prepared.GridHeights.Length);
        entry.GridHeights = prepared.GridHeights;
        entry.GridSurfaces = prepared.GridSurfaces;
        entry.ShoreSupport = prepared.ShoreSupport;
        entry.Shore = ShoreLookup.From(prepared);
        SnowGeometryRevision++;
        entry.GridNormals = prepared.Normals;
        entry.GridCustom1 = prepared.Custom1;
        entry.GridUvs2 = prepared.Uvs2;
        entry.LodStepM = prepared.LodStepM;
        entry.OuterLod2EdgeMask = prepared.OuterLod2EdgeMask;

        foreach (Node child in entry.FeaturesRoot.GetChildren())
        {
            // QueueFree alone retains the sibling name until end of frame.
            // A later water-only update must find this exact replacement.
            entry.FeaturesRoot.RemoveChild(child);
            child.QueueFree();
        }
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
        entry.FeatureWaterSource = prepared.FeatureWaterSource;
        entry.CellStageBReady = prepared.CellStageBReady;

        if (_terrainRef != null)
        {
            int cellTag = CellSourceTag(prepared.Coord);
            _pendingDynObstacleOps.Add(new PendingDynamicObstacleOp(
                cellTag,
                prepared.DynamicLogs.Count > 0 ? prepared.DynamicLogs : null));
        }
    }

    /// <summary>Asynchronous, 1-cell-per-frame terrain and fitted-feature rebuild for L3 (54 m) cells affected by live bed changes.</summary>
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
            else if (!ReferenceEquals(ready.FeatureWaterSource, world.Terrain.Unified2mHydrology)
                || ready.BedRevision != GetCellBedRevision(world.Terrain, ready.Coord, dirtyCellSize))
            {
                if (_loaded.ContainsKey(ready.Coord) && _pendingDirtyBedSet.Add(ready.Coord))
                    _pendingDirtyBedCells.Enqueue(ready.Coord);
            }
            else if (_loaded.TryGetValue(ready.Coord, out LoadedCell entry) && entry.LodStepM == ready.LodStepM)
            {
                if (entry.FeatureVersion != ready.FeatureVersion
                    || entry.CellFeatureRevision != ready.CellFeatureRevision
                    || entry.CellStageBReady != ready.CellStageBReady
                    || entry.WaterStageRevision > ready.WaterStageRevision
                    || ready.OuterLod2EdgeMask != ComputeOuterLod2EdgeMask(ready.Coord, ready.LodStepM))
                {
                    if (_pendingDirtyBedSet.Add(ready.Coord))
                        _pendingDirtyBedCells.Enqueue(ready.Coord);
                }
                else
                    ApplyPreparedCell(ready);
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
            ushort outerMask = ComputeOuterLod2EdgeMask(coord, stepM);
            int featureVer = entry.FeatureVersion;
            int cellFeatureRev = entry.CellFeatureRevision;
            double cellSize = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
            WorldFeature[] featuresSnapshot = Array.Empty<WorldFeature>();
            if (stepM < 16 && entry.CellStageBReady)
            {
                if (!world.Cells.TryGet(coord, out CellState state))
                    continue; // A loaded cell awaiting a state is handled by the normal stream.
                featuresSnapshot = state.Features.ToArray();
            }
            TerrainField terrain = world.Terrain;
            WorldCellStore cellStore = world.Cells;
            int bedRev = GetCellBedRevision(terrain, coord, cellSize);
            bool isStageAFallback = !entry.CellStageBReady;
            IUnified2mHydrologySource dirtySource = world.Terrain.Unified2mHydrology!;

            _dirtyBedTaskInFlight = true;
            _ = Task.Run(() =>
            {
                var prepared = new PreparedCell
                {
                    Coord = coord,
                    LodStepM = stepM,
                    OuterLod2EdgeMask = outerMask,
                    FeatureVersion = featureVer,
                    FeatureWaterSource = dirtySource,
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
                    prepared = PrepareCellData(terrain, coord, stepM, outerMask, featureVer,
                        cellFeatureRev, featuresSnapshot, borderTrees, borderObstacles, isStageAFallback);
                    prepared.FeatureWaterSource = dirtySource;
                    prepared.BedRevision = bedRev;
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
                        if (f.Kind == FeatureKind.Boulder && f.HeightMeters.Meters().ToDisplayDouble() < 0.35)
                            continue;
                        if (!IsSiteClearForWoodyOrAspen(terrain, f.Kind, f.XMeters, f.ZMeters, f.EcoGuild))
                            continue;

                        obsList.Add(new BorderObstacleSample
                        {
                            Kind = f.Kind,
                            LocalX = (float)(wx - minX),
                            LocalZ = (float)(wz - minZ),
                            HeightM = (float)f.ExposedHeightMeters.Meters().ToDisplayDouble(),
                            RockRadiusM = WorldCellStore.RockFootprintRadiusMeters(f).Meters().ToDisplayDouble(),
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
        TerrainField terrain, CellCoord coord, int lodStepM, ushort outerLod2EdgeMask,
        int featureVersion, int cellFeatureRevision, int bedRevision, float[] existingGridHeights,
        bool isStageAFallback = false)
    {
        var prepared = new PreparedCell
        {
            Coord = coord,
            LodStepM = lodStepM,
            OuterLod2EdgeMask = outerLod2EdgeMask,
            FeatureVersion = featureVersion,
            CellFeatureRevision = cellFeatureRevision,
            BedRevision = bedRevision,
            RebuildKind = CellRebuildKind.WaterOnly,
            CellStageBReady = !isStageAFallback,
        };
        PopulateCellWater(terrain, prepared, existingGridHeights);
        return prepared;
    }

    private static void PopulateCellWater(TerrainField terrain, PreparedCell prepared, float[] existingGridHeights)
    {
        CellCoord coord = prepared.Coord;
        bool isStageAFallback = !prepared.CellStageBReady;
        int cellSize = (int)WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
        int gridStep = GridStepMeters(existingGridHeights);
        int cells = cellSize / gridStep;
        int vSide = cells + 1;
        (Meter ox, Meter oz) = coord.OriginMeters();
        double minX = ox.Meters().ToDisplayDouble();
        double minZ = oz.Meters().ToDisplayDouble();

        int waterStageRevision = terrain.Unified2mHydrologyRevision;
        var waterSamples = new WaterSample[vSide * vSide];
        for (int iz = 0; iz < vSide; iz++)
        {
            Meter zm = Meter.Create(minZ + iz * gridStep);
            int row = iz * vSide;
            for (int ix = 0; ix < vSide; ix++)
            {
                Meter xm = Meter.Create(minX + ix * gridStep);
                if (isStageAFallback)
                    terrain.SampleAvailableBedAndWatershedWater(xm, zm, out _, out waterSamples[row + ix]);
                else
                    waterSamples[row + ix] = terrain.SampleWatershedWater(xm, zm);
            }
        }

        prepared.WaterStageRevision = waterStageRevision;
        BuildCellWaterSurfaceMesh(terrain, vSide, cells, gridStep, minX, minZ, existingGridHeights, waterSamples, prepared, isStageAFallback);
    }

    private PreparedCell PrepareCellTerrainOnlyData(
        TerrainField terrain, CellCoord coord, int lodStepM, ushort outerLod2EdgeMask,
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
        TerrainField terrain, CellCoord coord, int lodStepM, ushort outerLod2EdgeMask, int featureVersion, int cellFeatureRevision,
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
            FeatureWaterSource = terrain.Unified2mHydrology!,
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

        // Preserve the footprints of the same physical rocks at each foliage LOD.
        WaterSample[] featureWaterSamples = prepared.GridWaterSamples;
        bool featureCellHasWater = prepared.CellHasAnyWater;
        if (lodStepM == 1)
        {
            PopulateHeroGroundCover(
                terrain, coord, prepared.GridHeights, prepared.GridSurfaces,
                featuresSnapshot, borderTrees, minX, minZ,
                prepared.FeatureBuckets, out int grassCount, allRockFootprints,
                treeFootprints, prepared.Custom1,
                featureWaterSamples, featureCellHasWater,
                smallRockBuckets, largeBoulderBuckets);
            prepared.GrassTuftCount = grassCount;
        }
        else
        {
            prepared.GrassTuftCount = 0;
            if (featuresSnapshot != null)
                AppendFeatureRockFootprints(featuresSnapshot, minX, minZ, allRockFootprints, treeFootprints);
        }

        foreach (WorldFeature f in featuresSnapshot)
        {
            if (lodStepM >= 2)
            {
                bool allowLod2Log = lodStepM == 2
                    && f.Kind == FeatureKind.DeadfallLog
                    && f.LengthMeters.Meters().ToDisplayDouble() >= 5.5
                    && f.DecayByte < 135;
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
            if (distantLod && f.IsSnag && h < 10.5f)
                continue;
            if (lodStepM == 2 && f.IsSnag && h < 5.0f)
                continue;
            if (distantLod && f.Kind == FeatureKind.Boulder && h < 0.28f)
                continue;

            float lx = (float)(f.XMeters.Meters().ToDisplayDouble() - minX);
            float lz = (float)(f.ZMeters.Meters().ToDisplayDouble() - minZ);
            if (f.Kind is FeatureKind.Boulder or FeatureKind.RockOverhang)
            {
                float featureRockRadius = EstimateFeatureRockRadiusM(f, h);
                if (!f.IsDepositedRock && IsOverlappingTreeFootprint(treeFootprints, lx, lz, featureRockRadius, RockTreeSafetyMarginM))
                    continue;
            }
            if (!IsSiteClearForWoodyOrAspen(terrain, f.Kind, f.XMeters, f.ZMeters, f.EcoGuild))
                continue;
            if (f.Kind is FeatureKind.TrailCairn or FeatureKind.AnimalSign or FeatureKind.RockOverhang
                or FeatureKind.TreeStump or FeatureKind.FallenStick
                && terrain.WaterAt(f.XMeters, f.ZMeters).IsSubmerged)
                continue;
            float y = SampleCellOrTerrainHeight(
                prepared.GridHeights, lodStepM, terrain, lx, lz, f.XMeters, f.ZMeters, prepared.Custom1);
            if (f.Kind is FeatureKind.Boulder or FeatureKind.RockOverhang or FeatureKind.BrushPatch
                && ShoreLookup.From(prepared) is { } surface && surface.TryHeight(lx, lz, out float anchorY))
                y = anchorY;
            if (allRockFootprints.Count > 0
                && f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree or FeatureKind.DeadfallLog
                    or FeatureKind.BrushPatch or FeatureKind.TreeStump or FeatureKind.FallenStick)
            {
                bool isTree = f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree;
                float objR = isTree
                    ? ComputeExactTreeTrunkOuterRadiusM(terrain, f, y)
                    : (f.Kind == FeatureKind.FallenStick ? 0.12f : 0.25f);
                if (IsInsideRockFootprint(allRockFootprints, lx, lz, 1.0f, isTree ? 0.0f : 0.35f, objR))
                    continue;
            }

            if (f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree
                or FeatureKind.TreeStump or FeatureKind.FallenStick
                && ShoreLookup.From(prepared) is { } shore && shore.TryHeight(lx, lz, out float rootY))
                y = rootY;
            var rootXform = new Transform3D(
                Basis.FromEuler(new Vector3(
                    (float)f.LeanFrac.ToDisplayDouble() * 0.55f,
                    (float)f.YawRadians.ToDisplayDouble(),
                    0f)),
                new Vector3(lx, y, lz));

            float s = (float)f.ScaleFrac.ToDisplayDouble();
            float dead = (float)f.DeadnessFrac.ToDisplayDouble();
            uint hash = f.SourceTreeStableId != 0
                ? StableHash($"{coord.CellX}_{coord.CellZ}_eco_t_{f.SourceTreeStableId:x}")
                : StableHash(f.Id);

            switch (f.Kind)
            {
                // All standing dead stems use the same bark-off mesh.
                case FeatureKind.DeciduousTree when f.IsSnag:
                case FeatureKind.ConiferTree:
                {
                    (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(f.XMeters, f.ZMeters);
                    float gx = (float)dhdx.ToDisplayDouble();
                    float gz = (float)dhdz.ToDisplayDouble();
                    float slope = MathF.Sqrt(gx * gx + gz * gz);
                    if (lodStepM > 1 && !f.IsSnag)
                        slope = MathF.Max(slope, SampleCellGridTriangleSlope(prepared.GridHeights, lx, lz, prepared.Custom1));
                    float radialJitter = 0.85f + (hash & 0xFFu) / 255.0f * 0.30f;
                    // Only a model-dead tree (DeadnessByte = 255) becomes a snag mesh; partial dieback of a living tree keeps its crown.
                    bool isSnag = f.IsSnag;
                    float guildCrownSpread = f.EcoGuild == PlantGuild.MontanePine ? 1.08f : 1.0f;
                    bool isKrummholz = h < KrummholzMaxHeightM && ToEffectiveAslM(terrain, y) >= 3350.0f;
                    float maxLeanRad = isSnag ? 0.22f : (isKrummholz ? KrummholzMaxLeanRad : (ToEffectiveAslM(terrain, y) >= 3350.0f ? 0.09f : 0.05f));
                    float leanRad = Math.Clamp((float)f.LeanFrac.ToDisplayDouble() * maxLeanRad, 0f, maxLeanRad);

                    WildernessAssets.MeshAsset treeAsset = PickConiferTreeAsset(ToEffectiveAslM(terrain, y), h, isSnag ? 1.0f : dead, hash, f.EcoGuild, useLod2Foliage: lodStepM == 2);
                    bool fit = !ReferenceEquals(treeAsset, _assets.ConiferSapling);
                    float collarDepth = isSnag ? SnagCollarDepthM(slope) : WildernessAssets.ConiferCollarSinkM + slope * 0.28f;
                    float crownRadius = isSnag && f.CrownRadiusMeters > Meter.Zero
                        ? (float)f.CrownRadiusMeters.Meters().ToDisplayDouble() : h * 0.21f * s;
                    float crownScale = crownRadius / (isSnag ? treeAsset.NativeMaxHorizRadiusM : ColoradoCrownRadiusM);
                    float stemScale = fit
                        ? (float)f.RadiusMeters.Meters().ToDisplayDouble() / (isSnag
                            ? SnagBoleRadiusAtBreastHeight(h, collarDepth)
                            : ColoradoBoleRadiusAtBreastHeight(h, collarDepth))
                        : crownScale;
                    // Pack the scale ratio without depending on HDR vertex colours.
                    float packedRatio = fit && stemScale > 0f && crownScale > 0f
                        ? stemScale / (stemScale + crownScale) : 0.5f;
                    if (distantLod && !isSnag && WildernessAssets.NearConiferImpostorMesh != null)
                    {
                        float impYaw = (float)f.YawRadians.ToDisplayDouble();
                        float impSpan = fit ? ColoradoHeightM * crownScale : h * radialJitter * guildCrownSpread;
                        Basis impBasis = Basis.FromEuler(new Vector3(leanRad, impYaw, 0f))
                            * Basis.Identity.Scaled(new Vector3(impSpan, fit ? h + collarDepth : h, impSpan));
                        var impXform = new Transform3D(impBasis, new Vector3(lx, y - collarDepth, lz));
                        Color impColor = ComputeConiferImpostorTint(hash, cureFrac: 0.25f);
                        // Match the mesh and crown breadth across the 2 m / 6 m handoff.
                        int row = fit ? Math.Max(0, Array.IndexOf(_assets.ConiferTreeVariants, treeAsset)) : 3;
                        impColor.A = (row + packedRatio) * 0.25f;
                        AddCellBucket(treeBuckets, lx, lz, WildernessAssets.NearConiferImpostorMesh, null!, impXform, splitSubCells: false,
                            colorBuckets: treeColors, instanceColor: impColor, hasInstanceColor: true);
                        break;
                    }
                    Basis treeBasis = Basis.FromEuler(new Vector3(
                        leanRad,
                        (float)f.YawRadians.ToDisplayDouble(),
                        0f));
                    float aboveGroundH = MathF.Max(0.2f, treeAsset.NativeHeightM - treeAsset.RootPlungeM);
                    float scaleY = (fit ? h + collarDepth : h) / aboveGroundH;
                    float sinkY = -(treeAsset.RootPlungeM * scaleY) - (distantLod && !isSnag
                        ? (0.55f + slope * 0.75f) : collarDepth);
                    var treeXform = new Transform3D(treeBasis, new Vector3(lx, y, lz)
                        + (isSnag ? treeBasis.Y : Vector3.Up) * sinkY);
                    float scaleXZ = fit ? crownScale : scaleY * radialJitter * guildCrownSpread;
                    bool hasConiferTint = isSnag || f.IsLightningScarred;
                    Color coniferTint = f.IsLightningScarred
                        ? new Color(0.56f, 0.52f, 0.49f, 0.20f)
                        : (distantLod
                            ? new Color(0.42f, 0.39f, 0.36f, 1.0f)
                            : (lodStepM >= 2
                                ? new Color(0.56f, 0.52f, 0.48f, 1.0f)
                                : new Color(0.68f, 0.64f, 0.59f, 1.0f)));
                    if (fit)
                    {
                        // The GLB stem is at local X=Z=0. Undo horizontal AABB centring
                        // so asymmetric crowns never offset the tree from its model site.
                        Vector3 rebase = treeAsset.Parts[0].LocalTransform.Origin;
                        treeXform.Origin -= treeBasis * new Vector3(rebase.X * scaleXZ, 0f, rebase.Z * scaleXZ);
                        if (!hasConiferTint) coniferTint = Colors.White;
                        // Reserve the lower half of the snag range for charred stems.
                        coniferTint.A = isSnag
                            ? (packedRatio + (f.IsLightningScarred ? 0f : 1f)) * 0.5f
                            : packedRatio;
                        hasConiferTint = true;
                    }
                    AddCellAssetToBuckets(treeBuckets, lx, lz, treeAsset, treeXform * ScaledLocal(
                        Vector3.Zero, Vector3.Zero, new Vector3(scaleXZ, scaleY, scaleXZ)), splitSubCells,
                        colorBuckets: treeColors, instanceColor: coniferTint, hasInstanceColor: hasConiferTint);
                    // Exposed roots on mature conifers, snags, and steep-bank conifers (gnarled downhill root spurs on steep eroded creek banks).
                    if (lodStepM == 1)
                        AddTreeRootsIfMature(rootBuckets, terrain, coord, prepared.GridHeights, f, treeAsset, treeBasis, fit ? stemScale : scaleXZ, sinkY, treeAsset.RootBarkMaterial, lx, y, lz, h, hash, lodStepM, prepared.Custom1, gx, gz, slope, allowNormalRoots: isSnag || slope > 0.14f || (hash % 10u) < 3u, stemCentered: fit, lookup: ShoreLookup.From(prepared));
                    break;
                }
                case FeatureKind.DeciduousTree:
                {
                    (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(f.XMeters, f.ZMeters);
                    float gx = (float)dhdx.ToDisplayDouble();
                    float gz = (float)dhdz.ToDisplayDouble();
                    float slope = MathF.Sqrt(gx * gx + gz * gz);
                    if (lodStepM > 1)
                        slope = MathF.Max(slope, SampleCellGridTriangleSlope(prepared.GridHeights, lx, lz, prepared.Custom1));
                    float radialJitter = 0.85f + ((hash >> 8) & 0xFFu) / 255.0f * 0.30f;

                    float maxLeanRad = ToEffectiveAslM(terrain, y) >= 3350.0f ? 0.09f : 0.05f;
                    float leanRad = Math.Clamp((float)f.LeanFrac.ToDisplayDouble() * maxLeanRad, 0f, maxLeanRad);
                    if (distantLod && WildernessAssets.NearDeciduousImpostorMesh != null)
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
                    WildernessAssets.MeshAsset treeAsset = PickDeciduousTreeAsset(hash, useLod2Foliage: lodStepM == 2);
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
                    bool hasAspenTint = f.IsLightningScarred;
                    Color aspenTint = f.IsLightningScarred
                        ? new Color(0.54f, 0.50f, 0.46f, 0.20f)
                        : (distantLod
                            ? new Color(0.42f, 0.39f, 0.36f, 1.0f)
                            : (lodStepM >= 2
                                ? new Color(0.56f, 0.52f, 0.48f, 1.0f)
                                : new Color(0.68f, 0.65f, 0.61f, 1.0f)));
                    AddCellAssetToBuckets(treeBuckets, lx, lz, treeAsset, treeXform * ScaledLocal(
                        Vector3.Zero, Vector3.Zero, new Vector3(scaleXZ, scaleY, scaleXZ)), splitSubCells,
                        colorBuckets: treeColors, instanceColor: aspenTint, hasInstanceColor: hasAspenTint);
                    if (lodStepM == 1)
                        AddTreeRootsIfMature(rootBuckets, terrain, coord, prepared.GridHeights, f, treeAsset, treeBasis, scaleXZ, sinkY, treeAsset.RootBarkMaterial, lx, y, lz, h, hash, lodStepM, prepared.Custom1, gx, gz, slope, allowNormalRoots: slope > 0.14f || (hash % 10u) < 3u, lookup: ShoreLookup.From(prepared));
                    break;
                }
                case FeatureKind.DeadfallLog:
                {
                    float yaw = (float)f.YawRadians.ToDisplayDouble();
                    float lenM = (float)f.LengthMeters.Meters().ToDisplayDouble();
                    float radM = (float)f.RadiusMeters.Meters().ToDisplayDouble();
                    if (!(lenM > 0 && radM > 0)) break;
                    double wx = f.XMeters.Meters().ToDisplayDouble();
                    double wz = f.ZMeters.Meters().ToDisplayDouble();
                    float rx = MathF.Cos(yaw), rz = MathF.Sin(yaw);
                    EcoFallenLogSource cause = f.FallCause ?? EcoFallenLogSource.Windthrow;
                    bool isAspen = f.EcoGuild == PlantGuild.QuakingAspen;
                    bool isCharred = f.IsCharred || cause == EcoFallenLogSource.LightningStrike;
                    byte decay = f.DecayByte;
                    float decayFrac = decay / 255.0f;
                    float collapseT = GodotMath.SmoothStep01(0.32f, 0.78f, decayFrac);
                    float effectiveLenM = MathF.Min(lenM, MathF.Max(2.2f, lenM * (1.0f - 0.25f * collapseT)));
                    float verticalFlatten = 1.0f - 0.36f * collapseT;
                    float horizontalScale = 1.0f - 0.08f * collapseT;
                    float extraSinkM = radM * 0.58f * collapseT;
                    float woodMoist = (float)f.WoodMoistureFrac.ToDisplayDouble();

                    // An intact trunk remains a single body across hollows.
                    bool intact = lenM >= 4.2f
                        && ((cause == EcoFallenLogSource.SnagFall || cause == EcoFallenLogSource.LightningStrike)
                            ? decay < 105 : decay < 90);
                    var profile = intact ? _snagProfile : (hash & 1u) == 0u ? _trunkProfile : _rootedProfile;
                    var placement = profile.Fit(prepared, terrain, minX, minZ, wx, wz, rx, rz, effectiveLenM, radM,
                        out Vector3 dir, out float renderedLogButtY,
                        verticalFlatten: verticalFlatten, horizontalScale: horizontalScale, extraSinkM: extraSinkM);
                    Vector3 up = new Vector3(-rz, 0, rx).Cross(dir);
                    float horizontal = MathF.Sqrt(dir.X*dir.X + dir.Z*dir.Z);

                    // Only the immersed portions interact with spray. Solid ice
                    // and snow cover are rendered separately from the trunk.
                    if (lodStepM == 1)
                    {
                        float effRadM = radM * verticalFlatten;
                        int count = (int)MathF.Ceiling(effectiveLenM / (float)DynamicWaterField.CellSizeMeters.Meters().ToDisplayDouble());
                        float step = effectiveLenM / count;
                        int start = -1;
                        double openSum = 0;
                        for (int k = 0; k <= count; k++)
                        {
                            if (k < count)
                            {
                                float d = (k + 0.5f) * step;
                                float lower = profile.LowerEdge(d/effectiveLenM) * (effRadM/profile.Radius);
                                Meter xM = Meter.Create(wx + dir.X*d + up.X*lower);
                                Meter zM = Meter.Create(wz + dir.Z*d + up.Z*lower);
                                terrain.DynamicWater.TrySampleDynamic(xM, zM, out var sample);
                                float underside = renderedLogButtY + dir.Y*d + horizontal*lower;
                                double immersed = sample.WaterSurfaceMeters.Meters().ToDisplayDouble() - underside;
                                double depth = sample.WaterDepthMeters.Meters().ToDisplayDouble();
                                if (depth > 0 && immersed > 0 && terrain.DynamicWater.SampleIceThicknessMeters(xM,zM) <= Meter.Zero)
                                {
                                    if (start < 0) start = k;
                                    openSum += 1.0 - Math.Min(depth, Math.Min(immersed, effRadM*2)) / depth;
                                    continue;
                                }
                            }
                            if (start < 0) continue;
                            prepared.DynamicLogs.Add(new DynamicLogSpec(
                                wx + dir.X * (start * step), wz + dir.Z * (start * step),
                                wx + dir.X * (k * step), wz + dir.Z * (k * step),
                                effRadM, openSum / (k - start)));
                            start = -1;
                            openSum = 0;
                        }
                    }

                    Color logTint;
                    if (intact)
                    {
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
                    }
                    else
                    {
                        float mossDecayT = GodotMath.SmoothStep01(0.35f, 0.80f, decayFrac);
                        if (isCharred)
                        {
                            logTint = new Color(
                                Mathf.Lerp(0.42f, 0.32f, mossDecayT),
                                Mathf.Lerp(0.39f, 0.30f, mossDecayT),
                                Mathf.Lerp(0.36f, 0.27f, mossDecayT),
                                0.20f);
                        }
                        else if (isAspen)
                        {
                            logTint = new Color(
                                Mathf.Lerp(0.98f, 0.48f, mossDecayT),
                                Mathf.Lerp(0.96f, 0.52f, mossDecayT),
                                Mathf.Lerp(0.90f, 0.38f, mossDecayT),
                                1.0f);
                        }
                        else
                        {
                            logTint = new Color(
                                Mathf.Lerp(0.84f, 0.44f, mossDecayT),
                                Mathf.Lerp(0.80f, 0.48f, mossDecayT),
                                Mathf.Lerp(0.72f, 0.34f, mossDecayT),
                                1.0f);
                        }
                    }
                    AddCellAssetToBuckets(
                        buckets, lx, lz, profile.Asset, placement, splitSubCells,
                        colorBuckets: bucketColors, instanceColor: logTint, hasInstanceColor: true);

                    // Windthrow pulls a dark earth/root plate flush onto the actual rendered butt-end
                    // (strictly attached to intact/moderate windthrow logs and never overlapping standing trees, rocks, or channels).
                    if (cause == EcoFallenLogSource.Windthrow && decay < 115 && _assets.PineRoots != null)
                    {
                        float plateSpanM = Math.Clamp(radM * 5.8f, 1.25f, 2.35f);
                        float plateRadiusM = plateSpanM * 0.45f;
                        if (terrain.IsClearOfFluvialChannel(f.XMeters, f.ZMeters, Meter.Create(plateRadiusM))
                            && !IsOverlappingTreeFootprint(treeFootprints, lx, lz, plateRadiusM, 0.35f)
                            && !IsInsideRockFootprint(allRockFootprints, lx, lz, 1.0f, 0.25f, plateRadiusM))
                        {
                            float rootScale = plateSpanM / MathF.Max(0.25f, _assets.PineRoots.NativeSpanM);
                            Vector3 rootFace = -dir;
                            Vector3 rootRight = up.Cross(rootFace);
                            if (rootRight.LengthSquared() < 1e-6f)
                                rootRight = Vector3.Right;
                            rootRight = rootRight.Normalized();
                            Vector3 rootUp = rootRight.Cross(rootFace).Normalized();
                            float spinA = (((hash >> 15) & 0xFFu) / 255.0f) * MathF.Tau;
                            Basis rootBasisA = new Basis(rootRight, rootFace, rootUp)
                                * Basis.FromEuler(new Vector3(0f, spinA, 0f));

                            Vector3 rootPosA = new Vector3(lx, renderedLogButtY, lz);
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
                    float targetH = h;
                    float radM = (float)f.RadiusMeters.Meters().ToDisplayDouble();
                    if (!(targetH > 0 && radM > 0)) break;
                    float scaleY = targetH / MathF.Max(0.18f, stumpAsset.NativeHeightM);
                    float scaleXZ = 2.6f * (2f * radM) / stumpAsset.NativeSpanM;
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

                    float yA = SampleHeroWorldHeight(prepared.GridHeights, lodStepM, terrain, minX, minZ, wx - rx * halfL, wz - rz * halfL, prepared.Custom1, ShoreLookup.From(prepared));
                    float yB = SampleHeroWorldHeight(prepared.GridHeights, lodStepM, terrain, minX, minZ, wx + rx * halfL, wz + rz * halfL, prepared.Custom1, ShoreLookup.From(prepared));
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
                    var variants = h < 1f && _assets.ScreeVariants.Length > 0
                        ? _assets.ScreeVariants : _assets.BoulderVariants;
                    var rockAsset = variants.Length > 0 ? variants[(int)(hash % (uint)variants.Length)] : _assets.Boulder01;
                    Vector3 scale = RockScale(rockAsset.NativeSizeM, 2f * (float)f.RadiusMeters.Meters().ToDisplayDouble(), h);
                    float burial = (float)f.BurialMeters.Meters().ToDisplayDouble();
                    var rockTargetBuckets = h < 1.0f ? smallRockBuckets : largeBoulderBuckets;
                    AddCellAssetToBuckets(rockTargetBuckets, lx, lz, rockAsset, rootXform * ScaledLocal(
                        new Vector3(0f, -burial, 0f),
                        Vector3.Zero,
                        scale), splitSubCells);
                    break;
                }
                case FeatureKind.RockOverhang:
                {
                    WildernessAssets.MeshAsset faceAsset = (_assets.GraniteOutcropVariants != null && _assets.GraniteOutcropVariants.Length > 0 && (hash & 1u) == 0u)
                        ? _assets.GraniteOutcropVariants[(int)((hash >> 1) % (uint)_assets.GraniteOutcropVariants.Length)]
                        : _assets.Boulder01;
                    (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(f.XMeters, f.ZMeters);
                    float gx = (float)dhdx.ToDisplayDouble();
                    float gz = (float)dhdz.ToDisplayDouble();
                    float slope = MathF.Sqrt(gx * gx + gz * gz);
                    if (lodStepM > 1)
                        slope = MathF.Max(slope, SampleCellGridTriangleSlope(prepared.GridHeights, lx, lz, prepared.Custom1));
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
                                isBranch ? brushAsset.NativeMaxHorizRadiusM * scaleX : (isRiparian ? 0.35f : 0.60f), prepared.Custom1, featureWaterSamples, featureCellHasWater,
                                allowRiparianBank: isRiparian))
                            continue;
                        // Offset stems can be a meter downhill from the parent.
                        // Attach each stem to its own ground triangle on a cutbank.
                        float stemX = subXform.Origin.X;
                        float stemZ = subXform.Origin.Z;
                        float stemY = ShoreLookup.From(prepared) is { } bank
                            && bank.TryHeight(stemX, stemZ, out float bankY)
                            ? bankY
                            : SampleCellOrTerrainHeight(prepared.GridHeights, lodStepM, terrain,
                                stemX, stemZ, Meter.Create(minX + stemX), Meter.Create(minZ + stemZ), prepared.Custom1);
                        subXform.Origin = new Vector3(stemX, stemY + yOff, stemZ);
                        AddCellAssetToBuckets(brushBuckets, lx, lz, brushAsset, subXform, splitSubCells);
                    }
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
        // Per-category biases complement the viewport-scaled mesh LOD threshold.
        // Dense photogrammetry rocks simplify sooner than tree silhouettes.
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
            castShadow: lodStepM <= 2,
            visibilityRangeEndM: visibilityRangeEndM,
            visibilityRangeEndMarginM: visibilityRangeEndMarginM,
            lodBias: featureLodBias,
            colorBuckets: treeColors,
            lodCategory: BucketLodCategory.RealTree,
            projectedCaster: WildernessAssets.NearConiferImpostorMesh);

        AppendBuckets(
            prepared.FeatureBuckets, largeBoulderBuckets,
            castShadow: lodStepM <= 2,
            visibilityRangeEndM: visibilityRangeEndM,
            visibilityRangeEndMarginM: visibilityRangeEndMarginM,
            lodBias: largeBoulderLodBias,
            lodCategory: BucketLodCategory.LargeBoulder);

        AppendBuckets(
            prepared.FeatureBuckets, smallRockBuckets,
            castShadow: lodStepM == 1,
            visibilityRangeEndM: lodStepM == 1 ? 162.0f : visibilityRangeEndM,
            visibilityRangeEndMarginM: 12.0f,
            lodBias: smallRockLodBias,
            lodCategory: BucketLodCategory.SmallRock);

        AppendBuckets(
            prepared.FeatureBuckets, brushBuckets,
            castShadow: castShadow,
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
            castShadow: castShadow,
            visibilityRangeEndM: 42.0f,
            visibilityRangeEndMarginM: 10.0f,
            lodBias: 0.55f,
            colorBuckets: stickColors);


        int cellRootCount = 0;
        foreach (var kv in rootBuckets)
            cellRootCount += kv.Value.Count;
        AppendBuckets(
            prepared.FeatureBuckets, rootBuckets,
            castShadow: castShadow,
            visibilityRangeEndM: 46.0f,
            visibilityRangeEndMarginM: 6.0f,
            lodBias: 1.20f);
        prepared.ExposedRootCount = cellRootCount;
    }

    private static float SampleCellOrTerrainHeight(
        float[] gridHeights, int lodStepM, TerrainField terrain, float lx, float lz, Meter xm, Meter zm, float[] custom1 = null!)
    {
        if (gridHeights != null && lodStepM > 0)
        {
            int cells = CellSpanM / GridStepMeters(gridHeights);
            int vSide = cells + 1;
            if (gridHeights.Length == vSide * vSide && lx >= 0f && lx <= CellSpanF && lz >= 0f && lz <= CellSpanF)
                return SampleCellGridTriangleHeight(gridHeights, lx, lz, custom1);
        }
        return (float)terrain.ElevationAt(xm, zm).Meters().ToDisplayDouble();
    }

    private void AddTreeRootsIfMature(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        TerrainField terrain, CellCoord coord, float[] gridHeights, WorldFeature tree,
        WildernessAssets.MeshAsset treeAsset, Basis treeBasis, float treeScaleXZ, float treeSinkY,
        Material rootBarkMat, float lx, float y, float lz, float h, uint hash, int lodStepM,
        float[] custom1 = null!, float gx = 0f, float gz = 0f, float slope = 0f, bool allowNormalRoots = true,
        bool stemCentered = false, ShoreLookup lookup = null!)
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
        Vector3 baseOff = tree.IsSnag ? Vector3.Zero : treeBasis * new Vector3(
            stemCentered ? 0f : treeAsset.NativeTrunkBaseOffsetXZ.X * treeScaleXZ,
            -treeSinkY,
            stemCentered ? 0f : treeAsset.NativeTrunkBaseOffsetXZ.Y * treeScaleXZ);
        double tx = tree.XMeters.Meters().ToDisplayDouble() + baseOff.X;
        double tz = tree.ZMeters.Meters().ToDisplayDouble() + baseOff.Z;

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
                sY = sXZ * 0.48f;
            }
            else
            {
                float tMat = Mathf.Clamp((h - 8.5f) / 10.0f, 0.0f, 1.0f);
                sXZ = Mathf.Clamp(0.68f + 0.16f * tMat + (float)rng.NextDouble() * 0.08f, 0.68f, 0.92f);
                sY = sXZ * 0.50f;
            }
            if (isBankSpur)
            {
                float spurStretch = 1.15f + (float)rng.NextDouble() * 0.40f;
                sXZ *= spurStretch;
                sY *= 1.15f + (float)rng.NextDouble() * 0.15f;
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

            float rStart = (-0.04f + (float)rng.NextDouble() * 0.08f) * sXZ;
            float collarFit = stemCentered && !tree.IsSnag ? treeScaleXZ / (h / ColoradoHeightM) : 1f;
            rStart *= collarFit;
            // The sculpted pine collar radius is 0.55Ã¢â‚¬â€œ0.78 m before scaling.
            // Embed the widest cross section just inside it and keep the same tip.
            bool pineCollar = tree.Kind == FeatureKind.ConiferTree && !tree.IsSnag;
            if (pineCollar)
            {
                float overlapM = MathF.Min(0.33f * treeScaleXZ, effLen * 0.25f);
                rStart += overlapM;
                effLen -= overlapM;
                sY *= 1.85f * collarFit;
            }
            double sx = tx + dx * rStart;
            double sz = tz + dz * rStart;
            double midX = sx + dx * (effLen * 0.45);
            double midZ = sz + dz * (effLen * 0.45);
            double tipX = sx + dx * (effLen * 0.90);
            double tipZ = sz + dz * (effLen * 0.90);

            float hStart = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, sx, sz, custom1, lookup);
            float hMid = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, midX, midZ, custom1, lookup);
            float hTip = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, tipX, tipZ, custom1, lookup);

            float mx0 = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, midX - 0.3, midZ, custom1, lookup);
            float mx1 = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, midX + 0.3, midZ, custom1, lookup);
            float mz0 = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, midX, midZ - 0.3, custom1, lookup);
            float mz1 = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, midX, midZ + 0.3, custom1, lookup);
            // Runner Y=0 is the soil plane, with the ends already curling below it.
            // Preserve the horizontal footprint used by the height samples on slopes.
            // Fit the lower supporting chord so neither the fork nor the tip bridges air.
            if (effLen <= 0f) continue;
            float along = MathF.Min((hMid - hStart) / (effLen * 0.45f), (hTip - hStart) / (effLen * 0.90f));
            float across = ((mx1 - mx0) * dz - (mz1 - mz0) * dx) / 0.6f;
            float widthScale = pineCollar ? sXZ * 1.22f * collarFit : sXZ;
            var b = new Basis(new Vector3(dz, across, -dx) * widthScale, Vector3.Up * sY,
                new Vector3(dx, along, dz) * (effLen / nativeLen));
            var origin = new Vector3((float)(sx - minX), hStart, (float)(sz - minZ));
            AddCellBucket(buckets, lx, lz, roots[idx], rootBarkMat ?? null!, new Transform3D(b, origin));
        }
    }

    private static float SampleHeroWorldHeight(
        float[] gridHeights, int lodStepM, TerrainField terrain, double minX, double minZ, double wx, double wz, float[] custom1 = null!, ShoreLookup lookup = null!)
    {
        float lx = (float)(wx - minX);
        float lz = (float)(wz - minZ);
        if (lookup != null && lookup.TryHeight(lx, lz, out float registeredY))
            return registeredY;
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

    // Understory light response. Forest-floor light is the BeerÃ¢â‚¬â€œLambert transmitted fraction through the
    // crown-shade mask and the cell canopy. Shade-tolerant understory (grouseberry/whortleberry, sedges, ferns,
    // forbs) persists at a small fraction of full light under spruceÃ¢â‚¬â€œfir, so density is floored, not cut off.
    private const float ShadeTolerantUnderstoryFloor = 0.20f;           // [D] minimum density multiplier in deep shade
    private const float WildflowerLightLowFrac = 0.35f;                 // [D] forbs need more light than sedges
    private const float WildflowerLightHighFrac = 0.80f;                // [D]
    private const float WildflowerShadeFloor = 0.08f;                   // [D]
    private const float RockSoilPocketMaxSlope = 0.55f;                 // rise/run (~29 deg): regolith does not rest on steeper rock
    private const float RockSoilPocketConcavityLowM = 0.02f;            // [D] neighbour-mean minus centre height where soil begins to collect
    private const float RockSoilPocketConcavityHighM = 0.15f;           // [D]
    private const float ConiferLitterRadiusBaseM = 0.8f;                // [D] trunk flare + duff mound
    private const float ConiferLitterRadiusPerHeightM = 0.09f;          // [D] spruceÃ¢â‚¬â€œfir crown radius ~ 0.1 x height (drip zone)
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
        TerrainField terrain, CellCoord coord, float[] gridHeights, byte[] cachedSurfaces,
        WorldFeature[] featuresSnapshot, BorderTreeSample[] borderTrees, double minX, double minZ,
        List<PreparedBucket> outputBuckets, out int grassCount,
        List<(float X, float Z, float Radius)> rockFootprints,
        List<(float X, float Z, float Radius)> treeFootprints = null!, float[] custom1 = null!,
        WaterSample[] waterSamples = null!, bool cellHasAnyWater = false,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> smallRockBuckets = null!,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> largeBoulderBuckets = null!)
    {
        var coverBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var coverColorBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Color>>();
        var grassCoverBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var grassColorBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Color>>();
        var wildflowerBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var wildflowerColorBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Color>>();
        var shrubCoverBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var twigBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var twigColorBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Color>>();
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
        bool hasCachedHeights = gridHeights != null && gridHeights.Length == gridSide * gridSide;
        bool hasCachedSurfs = cachedSurfaces != null && cachedSurfaces.Length == gridSide * gridSide;
        float[] heights = hasCachedHeights ? gridHeights! : new float[gridSide * gridSide];
        if (!hasCachedHeights || custom1 == null || custom1.Length < gridSide * gridSide * 4)
            custom1 = null!;
        byte[] surfaces = hasCachedSurfs ? cachedSurfaces! : new byte[gridSide * gridSide];
        var canopyShade = new float[gridSide * gridSide];
        var coniferShade = new float[gridSide * gridSide];
        var aspenShade = new float[gridSide * gridSide];

        for (int iz = 0; iz < gridSide; iz++)
        {
            Meter zm = Meter.Create(minZ + iz);
            int row = iz * gridSide;
            for (int ix = 0; ix < gridSide; ix++)
            {
                Meter xm = Meter.Create(minX + ix);
                float hVal = hasCachedHeights
                    ? heights[row + ix]
                    : (float)terrain.ElevationAt(xm, zm).Meters().ToDisplayDouble();
                if (!hasCachedHeights)
                    heights[row + ix] = hVal;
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
                if (rockFootprints.Count > 0
                    && f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree or FeatureKind.DeadfallLog or FeatureKind.BrushPatch)
                {
                    float objR = f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree
                        ? ComputeExactTreeTrunkOuterRadiusM(terrain, f, SampleCachedHeight(heights, fx, fz, custom1: custom1))
                        : 0.25f;
                    if (IsInsideRockFootprint(rockFootprints, fx, fz, 1.0f, 0f, objR))
                        continue;
                }
                float fh = (float)f.HeightMeters.Meters().ToDisplayDouble();
                if (f.Kind is FeatureKind.Boulder or FeatureKind.RockOverhang)
                {
                    float featureRockRadius = EstimateFeatureRockRadiusM(f, fh);
                    if (!f.IsDepositedRock && IsOverlappingTreeFootprint(treeFootprints, fx, fz, featureRockRadius, RockTreeSafetyMarginM))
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
                        int barkBits = 3 + collarRng.Next(2);
                        float barkMinR = f.IsSnag ? 0.25f : 0.45f;
                        float barkMaxR = f.IsSnag ? 1.55f : 2.25f;
                        for (int i = 0; i < barkBits; i++)
                        {
                            if (!TryPickCollarPoint(surfaces, fx, fz, barkMinR, barkMaxR, collarRng, out float bkx, out float bkz))
                                continue;
                            float bkyaw = (float)(collarRng.NextDouble() * MathF.Tau);
                            AddBarkDebrisCover(coverBuckets, heights, bkx, bkz, bkyaw, collarRng, custom1: custom1);
                        }
                        if (f.IsSnag)
                        {
                            int snagCollar = 2 + collarRng.Next(2);
                            for (int i = 0; i < snagCollar; i++)
                            {
                                if (!TryPickCollarPoint(surfaces, fx, fz, 0.25f, 0.95f, collarRng, out float px, out float pz))
                                    continue;
                                AddCollarPlant(coverBuckets, twigBuckets, heights, px, pz, collarRng, includeBark: true, rockFootprints: rockFootprints, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, coverColorBuckets: coverColorBuckets, coniferShade: coniferShade, cellGrassProd: cellGrassProd, ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                            }
                        }
                        else if (f.Kind == FeatureKind.DeciduousTree)
                        {
                            int count = 6 + collarRng.Next(4);
                            for (int i = 0; i < count; i++)
                            {
                                if (!TryPickCollarPoint(surfaces, fx, fz, 0.35f, 1.70f, collarRng, out float px, out float pz))
                                    continue;
                                AddCollarPlant(coverBuckets, twigBuckets, heights, px, pz, collarRng, includeBark: false, rockFootprints: rockFootprints, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, coverColorBuckets: coverColorBuckets, coniferShade: coniferShade, cellGrassProd: cellGrassProd, ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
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
                        int limbs = 3 + collarRng.Next(3);
                        float limbMinR = f.IsSnag ? 0.35f : 0.60f;
                        float limbMaxR = f.IsSnag ? 2.10f : 2.60f;
                        for (int i = 0; i < limbs; i++)
                        {
                            if (!TryPickCollarPoint(surfaces, fx, fz, limbMinR, limbMaxR, collarRng, out float lx2, out float lz2))
                                continue;
                            float lyaw = (float)(collarRng.NextDouble() * MathF.Tau);
                            AddDryBranchCover(twigBuckets, heights, lx2, lz2, lyaw, collarRng, 0.45f, 1.00f, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater, colorBuckets: twigColorBuckets);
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
                        if (fh < 0.35f) break;
                        float boulderRadius = (float)f.RadiusMeters.Meters().ToDisplayDouble();
                        bool nearWater = (!terrain.IsClearOfFluvialChannel(f.XMeters, f.ZMeters, Meter.Create(MathF.Max(0.5f, boulderRadius)))
                                || IsNearSubmergedWater(terrain, f.XMeters.Meters().ToDisplayDouble(), f.ZMeters.Meters().ToDisplayDouble(), 1.5f));

                        if (!nearWater && (groundSurf == SurfDirt || groundSurf == SurfGrass))
                        {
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

                        int count = 3 + collarRng.Next(3);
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
                        int logLimbs = 6 + collarRng.Next(4);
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
                            AddDryBranchCover(twigBuckets, heights, lx2, lz2, lyaw, collarRng, 0.45f, 1.05f, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater, colorBuckets: twigColorBuckets);
                        }
                        int logBark = 4 + collarRng.Next(3);
                        for (int i = 0; i < logBark; i++)
                        {
                            float along = (float)collarRng.NextDouble() * logLen;
                            float side = collarRng.NextDouble() < 0.5 ? 1.0f : -1.0f;
                            float off = side * (0.28f + (float)collarRng.NextDouble() * 0.95f);
                            float bkx = Math.Clamp(fx + dx * along + nx * off, 0.05f, CellSpanF - 0.05f);
                            float bkz = Math.Clamp(fz + dz * along + nz * off, 0.05f, CellSpanF - 0.05f);
                            byte bks = SampleCachedSurface(surfaces, bkx, bkz);
                            if (bks == SurfRoad || bks == SurfSnow || bks == SurfRock)
                                continue;
                            float bkyaw = (float)(collarRng.NextDouble() * MathF.Tau);
                            AddBarkDebrisCover(coverBuckets, heights, bkx, bkz, bkyaw, collarRng, custom1: custom1);
                        }
                        break;
                    }
                }
            }
        }

        // Vegetation in soil pockets bordering exposed rock.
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
                if (distToRockM > 2.5f)
                {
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

        // Biomass already responds to canopy shading. Redistribute this cell's
        // grass budget across crown gaps without reducing it a second time.
        float meanResponse = 0f;
        foreach (float shade in coniferShade)
            meanResponse += UnderstoryDensityScale(shade, ecoCanopyTrans);
        meanResponse /= coniferShade.Length;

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

                float siteDensityScale = cellGrassProd * UnderstoryDensityScale(cShade, ecoCanopyTrans) / meanResponse;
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

        // Pass 2: Continuous undergrowth and bush thickets.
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
            bool inThicket = thicketField > 0.50f;

            double roll = rng.NextDouble();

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
                    double pBranches = shadedGrass ? 0.035 : 0.004;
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
                    else if (roll < pShrub + pBranches)
                    {
                        if (TryPickClusterPoint(surfaces, cx, cz, 0.10f, 1.10f, rng, out float px, out float pz))
                        {
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddDryBranchCover(twigBuckets, heights, px, pz, yaw, rng, 0.35f, 0.85f, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater, colorBuckets: twigColorBuckets);
                        }
                    }
                    else if (roll < pShrub + pBranches + 0.16)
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
                    const double pTwigs = 0.085;
                    double pGrass = 0.22 * clumpMod * UnderstoryDensityScale(cShade, ecoCanopyTrans);
                    const double pBark = 0.028;
                    const double pRoot = 0.0;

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
                    else if (roll < pShrub + pTwigs)
                    {
                        if (TryPickClusterPoint(surfaces, cx, cz, 0.10f, 1.15f, rng, out float px, out float pz))
                        {
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddDryBranchCover(twigBuckets, heights, px, pz, yaw, rng, 0.35f, 0.85f, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater, colorBuckets: twigColorBuckets);
                        }
                    }
                    else if (roll < pShrub + pTwigs + pGrass)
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
                    else if (roll < pShrub + pTwigs + pGrass + pBark)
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
                    else if (roll < pShrub + pTwigs + pGrass + pBark + pRoot)
                    {
                        float yaw = (float)(rng.NextDouble() * MathF.Tau);
                        AddSingleRootCover(coverBuckets, heights, cx, cz, yaw, rng, 1.20f, 2.05f, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ,
                            rockFootprints: rockFootprints, treeFootprints: treeFootprints, checkTrees: true, colorBuckets: coverColorBuckets);
                    }
                    else if (_assets.ConiferSapling != null && roll < pShrub + pTwigs + pGrass + pBark + pRoot + 0.032)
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
                    float gShade = SampleCachedHeight(coniferShade, cx, cz);
                    double pGravelTwigs = gShade > 0.15f ? 0.095 : 0.055;
                    double pGravelBark = gShade > 0.15f ? 0.035 : 0.018;
                    if (roll < 0.16)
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
                    else if (roll < 0.23)
                    {
                        if (!IsInsideRockFootprint(rockFootprints, cx, cz, 0.68f))
                        {
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddShrubCover(shrubCoverBuckets, heights, cx, cz, yaw, rng,
                                minHeightM: 0.38f, maxHeightM: 0.74f, fastOnly: false, xzSpread: 1.18f, custom1: custom1,
                                terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
                        }
                    }
                    else if (roll < 0.23 + pGravelTwigs)
                    {
                        int pieces = 1 + (gShade > 0.15f ? rng.Next(2) : 0);
                        for (int i = 0; i < pieces; i++)
                        {
                            if (!TryPickClusterPoint(surfaces, cx, cz, 0.08f, 1.05f, rng, out float px, out float pz))
                                continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddDryBranchCover(twigBuckets, heights, px, pz, yaw, rng, 0.45f, 1.05f, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater, colorBuckets: twigColorBuckets);
                        }
                    }
                    else if (roll < 0.23 + pGravelTwigs + pGravelBark)
                    {
                        int pieces = 1 + rng.Next(2);
                        for (int i = 0; i < pieces; i++)
                        {
                            if (!TryPickClusterPoint(surfaces, cx, cz, 0.08f, 0.65f, rng, out float px, out float pz))
                                continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddBarkDebrisCover(coverBuckets, heights, px, pz, yaw, rng, custom1: custom1);
                        }
                    }
                    break;
                }
                case SurfRock:
                {
                    SampleCachedSlope(heights, cx, cz, out float dhdx, out float dhdz, custom1: custom1);
                    // Soil pockets on rock: regolith collects in convergent, gently sloped spots, so those carry sparse
                    // turf, cushion plants, and forbs (density set by cell grass LAI); steep convex rock stays bare.
                    float rockSlope = MathF.Sqrt(dhdx * dhdx + dhdz * dhdz);
                    float centerY = SampleCachedHeight(heights, cx, cz, custom1: custom1);
                    float elevAsl = ToEffectiveAslM(terrain, centerY);
                    if (rockSlope < RockSoilPocketMaxSlope)
                    {
                        const float pocketProbeM = 1.5f;
                        float pocketRimY = 0.25f * (
                            SampleCachedHeight(heights, Math.Clamp(cx + pocketProbeM, 0f, CellSpanF), cz, custom1: custom1)
                            + SampleCachedHeight(heights, Math.Clamp(cx - pocketProbeM, 0f, CellSpanF), cz, custom1: custom1)
                            + SampleCachedHeight(heights, cx, Math.Clamp(cz + pocketProbeM, 0f, CellSpanF), custom1: custom1)
                            + SampleCachedHeight(heights, cx, Math.Clamp(cz - pocketProbeM, 0f, CellSpanF), custom1: custom1));
                        float pocketSoil = GodotMath.SmoothStep01(RockSoilPocketConcavityLowM, RockSoilPocketConcavityHighM, pocketRimY - centerY)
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
                    if (elevAsl > 3150.0f || rockSlope >= 0.22f)
                    {
                        double screeProb = elevAsl > 3150.0f
                            ? (rockSlope < 0.70f ? 0.14 : 0.06)
                            : 0.08;
                        if (smallRockBuckets != null && _assets.ScreeVariants.Length > 0 && roll < screeProb)
                        {
                            int screeCount = 1 + rng.Next(3);
                            for (int i = 0; i < screeCount; i++)
                            {
                                float ang = (float)(rng.NextDouble() * MathF.Tau);
                                float dist = 0.15f + (float)rng.NextDouble() * 0.85f;
                                float sx = Math.Clamp(cx + MathF.Cos(ang) * dist, 0.20f, CellSpanF - 0.20f);
                                float sz = Math.Clamp(cz + MathF.Sin(ang) * dist, 0.20f, CellSpanF - 0.20f);
                                byte ss = SampleCachedSurface(surfaces, sx, sz);
                                if (ss != SurfRock && ss != SurfGravel)
                                    continue;
                                if (IsInsideRockFootprint(rockFootprints, sx, sz, 0.85f))
                                    continue;
                                if (!IsClearForHerbaceousGroundCover(terrain, minX, minZ, sx, sz, 0.45f, custom1, waterSamples, cellHasAnyWater))
                                    continue;

                                WildernessAssets.MeshAsset screeAsset = _assets.ScreeVariants[rng.Next(_assets.ScreeVariants.Length)];
                                float stoneH = 0.22f + (float)rng.NextDouble() * 0.63f;
                                float span = stoneH * (1.05f + (float)rng.NextDouble() * 0.45f);
                                Vector3 sc = RockScale(screeAsset.NativeSizeM, span, stoneH);
                                sc = new Vector3(
                                    sc.X * (0.90f + (float)rng.NextDouble() * 0.40f),
                                    sc.Y,
                                    sc.Z * (0.85f + (float)rng.NextDouble() * 0.45f));
                                SampleCachedSlope(heights, sx, sz, out float sdx, out float sdz, custom1: custom1);
                                float sSlope = MathF.Sqrt(sdx * sdx + sdz * sdz);
                                Vector3 sUp = Vector3.Up.Lerp(SlopeToNormal(sdx, sdz), 0.65f).Normalized();
                                float sYaw = (float)(rng.NextDouble() * MathF.Tau);
                                Basis sBasis = BasisAlignedToNormal(sUp, sYaw, sc);
                                float worldSpan = MathF.Max(sc.X * screeAsset.NativeSizeM.X, sc.Z * screeAsset.NativeSizeM.Z);
                                float slopeSink = ComputeMinRockSlopeSinkM(sSlope, worldSpan, MathF.Max(sc.X, sc.Z), screeAsset.NativeMaxHorizRadiusM, 0.65f);
                                float sy = SampleCachedHeight(heights, sx, sz, custom1: custom1);
                                float embedY = slopeSink + stoneH * 0.36f;
                                AddCellAssetToBuckets(smallRockBuckets, sx, sz, screeAsset, new Transform3D(sBasis, new Vector3(sx, sy - embedY, sz)), splitSubCells: true);
                            }
                        }
                        else if (largeBoulderBuckets != null
                            && (rockSlope >= 0.28f || (elevAsl > 3250.0f && rockSlope >= 0.16f))
                            && cx >= 1.5f && cx <= CellSpanF - 1.5f && cz >= 1.5f && cz <= CellSpanF - 1.5f)
                        {
                            double finProb = rockSlope >= 0.35f ? 0.012 : 0.006;
                            if (roll >= screeProb && roll < screeProb + finProb)
                            {
                                Meter fxm = Meter.Create(minX + cx);
                                Meter fzm = Meter.Create(minZ + cz);
                                if (terrain.IsClearOfFluvialChannel(fxm, fzm, Meter.Create(1.6))
                                    && !IsNearSubmergedWater(terrain, minX + cx, minZ + cz, 1.8f)
                                    && !IsInsideRockFootprint(rockFootprints, cx, cz, 1.15f, 0.60f)
                                    && !IsOverlappingTreeFootprint(treeFootprints, cx, cz, 1.40f, RockTreeSafetyMarginM))
                                {
                                    bool useOutcrop = _assets.GraniteOutcropVariants != null
                                        && _assets.GraniteOutcropVariants.Length > 0
                                        && rng.NextDouble() < 0.70;
                                    WildernessAssets.MeshAsset finAsset = useOutcrop
                                        ? _assets.GraniteOutcropVariants![rng.Next(_assets.GraniteOutcropVariants.Length)]
                                        : (_assets.BoulderVariants.Length > 0 ? _assets.BoulderVariants[rng.Next(_assets.BoulderVariants.Length)] : _assets.Boulder01);
                                    float finH = 1.2f + (float)rng.NextDouble() * 2.0f;
                                    float finScale = finH / MathF.Max(0.10f, finAsset.NativeHeightM);
                                    float finScaleXZ = finScale * (0.95f + (float)rng.NextDouble() * 0.25f);
                                    float targetSpan = finScaleXZ * finAsset.NativeSpanM;
                                    const float finUpBlend = 0.32f;
                                    float finSlopeSink = MathF.Max(
                                        MathF.Max(finH, targetSpan * 0.55f) * rockSlope * 0.68f,
                                        ComputeMinRockSlopeSinkM(rockSlope, targetSpan, finScaleXZ, finAsset.NativeMaxHorizRadiusM, finUpBlend));
                                    float finEmbedY = finSlopeSink + finH * 0.44f;
                                    Vector3 finUp = Vector3.Up.Lerp(SlopeToNormal(dhdx, dhdz), finUpBlend).Normalized();
                                    float finYaw = (float)(rng.NextDouble() * MathF.Tau);
                                    float finPitch = Mathf.DegToRad((float)(rng.NextDouble() * 14.0 - 4.0));
                                    Basis finBasis = BasisAlignedToNormal(finUp, finYaw, Vector3.One)
                                        * Basis.FromEuler(new Vector3(finPitch, 0f, 0f));
                                    var finXform = new Transform3D(finBasis, new Vector3(cx, centerY - finEmbedY, cz))
                                        * ScaledLocal(Vector3.Zero, Vector3.Zero, new Vector3(finScaleXZ, finScale, finScaleXZ));
                                    AddCellAssetToBuckets(largeBoulderBuckets, cx, cz, finAsset, finXform, splitSubCells: true);
                                    rockFootprints?.Add((cx, cz, MathF.Max(0.8f, finScaleXZ * finAsset.NativeMaxHorizRadiusM)));
                                }
                            }
                        }
                    }
                    break;
                }
                case SurfMud:
                case SurfSand:
                {
                    double branchProb = centerSurf == SurfSand ? 0.003 : 0.015;
                    if (roll < branchProb)
                    {
                        float yaw = (float)(rng.NextDouble() * MathF.Tau);
                        AddDryBranchCover(twigBuckets, heights, cx, cz, yaw, rng, 0.35f, 0.85f, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater, colorBuckets: twigColorBuckets);
                    }
                    else if (roll < branchProb + 0.44)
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

        grassCount = 0;
        foreach (var bucket in grassCoverBuckets.Values) grassCount += bucket.Count;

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
            castShadow: true, visibilityRangeEndM: 162.0f, visibilityRangeEndMarginM: 12.0f,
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
            outputBuckets, twigBuckets,
            castShadow: false, visibilityRangeEndM: 48.0f, visibilityRangeEndMarginM: 5.0f,
            lodBias: 1.0f, colorBuckets: twigColorBuckets);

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
        int expectedSurfLen = cellGridHeights.Length;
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
                float hVal = SampleCellGridTriangleHeight(cellGridHeights, lx, lz, custom1);
                heights[row + ix] = hVal;
                surfaces[row + ix] = hasCachedSurfs
                    ? SampleGridSurface(cachedSurfaces!, GridStepMeters(cellGridHeights), lx, lz)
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

        float y = SampleCellGridTriangleHeight(cellGridHeights, lx, lz, custom1);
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
            sampleHeight: (x, z) => SampleCellGridTriangleHeight(cellGridHeights, x, z, custom1),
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

    private static bool IsNearSubmergedWater(TerrainField terrain, double wx, double wz, float radiusM)
        => !terrain.IsClearForRiparianPlant(Meter.Create(wx), Meter.Create(wz), Meter.Create(radiusM));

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
        if (roll < 0.58)
        {
            AddUndergrowthCover(coverBuckets, heights, px, pz, yaw, rng, 0.14f, 0.32f,
                rockFootprints: rockFootprints, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
        }
        else if (roll < 0.95)
        {
            AddGrassTuftCover(coverBuckets, heights, px, pz, yaw, rng,
                minHeightM: 0.28f, maxHeightM: 0.68f, xzSpread: 1.15f, normalTilt: 0.50f,
                rockFootprints: rockFootprints, custom1: custom1,
                terrain: terrain, minX: minX, minZ: minZ, colorBuckets: coverColorBuckets,
                coniferShade: coniferShade, cellGrassProd: cellGrassProd,
                ecoCanopyTrans: ecoCanopyTrans, ecoGrassCuring: ecoGrassCuring,
                waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
        }
        else if (roll < 0.98)
        {
            AddDryBranchCover(woodBuckets, heights, px, pz, yaw, rng, 0.35f, 0.80f, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
        }
        else if (includeBark)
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

        if (rng.NextDouble() < 0.25 && TryPickClusterPoint(surfaces, cx, cz, 0.10f, 1.00f, rng, out float tx, out float tz))
        {
            float yaw = (float)(rng.NextDouble() * MathF.Tau);
            AddDryBranchCover(woodBuckets, heights, tx, tz, yaw, rng, 0.40f, 0.85f, custom1: custom1, terrain: terrain, minX: minX, minZ: minZ, waterSamples: waterSamples, cellHasAnyWater: cellHasAnyWater);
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
        => SampleCellGridTriangleHeight(heights, lx, lz, custom1);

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

    private static float SampleCellGridTriangleHeight(float[] gridHeights, float lx, float lz, float[] custom1 = null!)
    {
        int stepM = GridStepMeters(gridHeights);
        int cells = Math.Max(1, CellSpanM / stepM);
        int vSide = cells + 1;
        return SampleGridTriangleHeight(gridHeights, vSide, 0f, stepM, lx, lz, custom1);
    }

    private static float SampleCellGridTriangleSlope(float[] gridHeights, float lx, float lz, float[] custom1 = null!)
    {
        int stepM = GridStepMeters(gridHeights);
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

    // Mean ring radii from the bark-off mesh. The basal ring is at y = 0.
    private static readonly float[] SnagBoleRadiiM =
    {
        0.277288f, 0.251241f, 0.231850f, 0.216994f, 0.205412f, 0.196170f,
        0.188589f, 0.182292f, 0.176915f, 0.172127f, 0.167880f, 0.163790f,
        0.159801f, 0.156010f, 0.152347f, 0.148949f, 0.145930f, 0.142912f,
        0.139869f, 0.136780f, 0.133390f, 0.130553f, 0.127902f, 0.125308f,
        0.122754f, 0.120227f, 0.118014f, 0.116068f, 0.114130f, 0.112338f,
        0.110154f, 0.107701f, 0.105591f, 0.103492f, 0.101384f, 0.099287f,
        0.097269f, 0.095441f, 0.093647f, 0.091794f, 0.089954f, 0.087701f,
        0.085478f, 0.083238f, 0.080965f, 0.078688f, 0.076369f
    };

    private static float SnagCollarDepthM(float slope) => 0.30f + slope * 0.34f;

    private float SnagBoleRadiusAtBreastHeight(float heightM, float collarDepthM)
    {
        float nativeY = (1.37f + collarDepthM) * _assets.DeadSnag.NativeHeightM / (heightM + collarDepthM);
        float index = Math.Min(nativeY / 0.19680852f, SnagBoleRadiiM.Length - 1f);
        int i = Math.Min((int)index, SnagBoleRadiiM.Length - 2);
        return Mathf.Lerp(SnagBoleRadiiM[i], SnagBoleRadiiM[i + 1], index - i);
    }

    // Source metres, common to the three Colorado conifer forms.
    private const float ColoradoHeightM = 19.425f;
    private const float ColoradoCrownRadiusM = 3.561f;
    private static readonly float[] ColoradoBoleRadiiM =
    {
        0.52f, 0.488f, 0.461f, 0.448f, 0.431f, 0.416f, 0.406f, 0.397f,
        0.386f, 0.372f, 0.361f, 0.357f, 0.356f, 0.351f, 0.339f, 0.324f,
        0.310f, 0.300f, 0.290f, 0.278f, 0.265f, 0.255f, 0.249f, 0.244f,
        0.236f, 0.223f, 0.209f, 0.196f, 0.185f, 0.174f, 0.161f, 0.148f,
        0.136f, 0.127f, 0.117f, 0.105f, 0.094f,
    };

    private static float ColoradoBoleRadiusAtBreastHeight(float heightM, float collarDepthM)
    {
        // First measured ring at 0.511 m above the GLB origin, 0.457 m above
        // the model's lowest vertex to that origin. Ring pitch is 0.4802 m.
        float nativeY = (1.37f + collarDepthM) * ColoradoHeightM / (heightM + collarDepthM);
        float index = Math.Clamp((nativeY - 0.968f) / 0.4802f, 0f, ColoradoBoleRadiiM.Length - 1f);
        int i = Math.Min((int)index, ColoradoBoleRadiiM.Length - 2);
        return Mathf.Lerp(ColoradoBoleRadiiM[i], ColoradoBoleRadiiM[i + 1], index - i);
    }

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
            // The shared crown (2) fits both guilds. Visual variety never
            // assigns an individual species to a guild-level model record.
            if (ecoGuild == PlantGuild.SubalpineConifer)
                variantIdx = specRoll < 0.72f ? 1 : 2;
            else if (ecoGuild == PlantGuild.MontanePine)
                variantIdx = specRoll < 0.58f ? 0 : 2;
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
        if (f.IsSnag)
        {
            var (dx, dz) = terrain.GradientAt(f.XMeters, f.ZMeters);
            float slope = MathF.Sqrt((float)(dx * dx + dz * dz).ToDisplayDouble());
            float stemScale = (float)f.RadiusMeters.Meters().ToDisplayDouble()
                / SnagBoleRadiusAtBreastHeight(h, SnagCollarDepthM(slope));
            return stemScale * _assets.DeadSnag.NativeTrunkBaseRadiusM;
        }
        WildernessAssets.MeshAsset asset = isConifer
            ? PickConiferTreeAsset(ToEffectiveAslM(terrain, groundY), h, dead, hash, f.EcoGuild)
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
            return (float)f.RadiusMeters.Meters().ToDisplayDouble();
        }
        if (f.Kind == FeatureKind.RockOverhang)
        {
            WildernessAssets.MeshAsset faceAsset = (_assets.GraniteOutcropVariants != null && _assets.GraniteOutcropVariants.Length > 0 && (hash & 1u) == 0u)
                ? _assets.GraniteOutcropVariants[(int)((hash >> 1) % (uint)_assets.GraniteOutcropVariants.Length)]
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
            if (f.Kind == FeatureKind.Boulder && fh < 0.35f)
                continue;
            float rockRadius = EstimateFeatureRockRadiusM(f, fh);
            if (!f.IsDepositedRock && IsOverlappingTreeFootprint(treeFootprints, fx, fz, rockRadius, RockTreeSafetyMarginM))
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
        // Cell-local dry flags do not certify footprints crossing page boundaries.
        bool interior = lx >= fluvialClearanceM && lz >= fluvialClearanceM
            && lx <= CellSpanF - fluvialClearanceM && lz <= CellSpanF - fluvialClearanceM;
        if (interior && waterSamples != null && waterSamples.Length == CellGridSide * CellGridSide)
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

            bool nearWetGround = sub00 || sub10 || sub01 || sub11
                || (!allowRiparianBank
                    && (w00.WetnessFrac > OpenWaterWetnessThreshold || w10.WetnessFrac > OpenWaterWetnessThreshold
                        || w01.WetnessFrac > OpenWaterWetnessThreshold || w11.WetnessFrac > OpenWaterWetnessThreshold));

            if (!nearWetGround && custom1 != null && custom1.Length >= CellGridSide * CellGridSide * 4)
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
            : terrain.IsClearForUplandGroundCover(wxm, wzm, Meter.Create(fluvialClearanceM));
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
            ? (float)terrain.SampleWatershedWater(Meter.Create(minX + lx), Meter.Create(minZ + lz)).WetnessFrac.ToDisplayDouble()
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
        float wet = SampleCachedWaterWetnessFrac(waterSamples, cellHasAnyWater, lx, lz, terrain, minX, minZ);
        // At the saturation limit for upland grasses, the same standing
        // herbaceous area is occupied by flood-tolerant sedges [D].
        if (wet > 0.25f)
        {
            isRiparianBank = true;
            fluvialClearanceM = MathF.Min(fluvialClearanceM, 0.22f);
        }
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

    private void AddBarkDebrisCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng, float[] custom1 = null!)
    {
        if (_assets.BarkDebrisVariants.Length == 0) return;

        float y = SampleCachedHeight(heights, lx, lz, custom1: custom1);
        Vector3 normal = SampleCachedNormal(heights, lx, lz, custom1: custom1);
        WildernessAssets.MeshAsset bark = _assets.BarkDebrisVariants[rng.Next(_assets.BarkDebrisVariants.Length)];
        float targetSpan = 0.24f + (float)rng.NextDouble() * 0.20f;
        float scale = targetSpan / MathF.Max(0.05f, bark.NativeSpanM);
        Basis basis = BasisAlignedToNormal(normal, yaw, new Vector3(scale, scale, scale));
        Vector3 pos = new Vector3(lx, y - 0.002f, lz) - normal * 0.003f;
        AddCellAssetToBuckets(buckets, lx, lz, bark, new Transform3D(basis, pos), fineBatch: true);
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
            hasInstanceColor: true, fineBatch: true);
    }

    private void AddDryBranchCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng,
        float minLenM = 0.60f, float maxLenM = 1.60f, float[] custom1 = null!,
        TerrainField terrain = null!, double minX = 0.0, double minZ = 0.0,
        WaterSample[] waterSamples = null!, bool cellHasAnyWater = false,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Color>> colorBuckets = null!)
    {
        WildernessAssets.MeshAsset[] pool = _assets.DryBranchVariants;
        WildernessAssets.MeshAsset branch = (pool != null && pool.Length > 0)
            ? pool[rng.Next(pool.Length)]
            : _assets.DryBranches;
        if (branch == null) return;
        float targetSpan = minLenM + (float)rng.NextDouble() * (maxLenM - minLenM);
        float spanScale = targetSpan / MathF.Max(0.20f, branch.NativeSpanM);
        float clearanceM = branch.NativeMaxHorizRadiusM * spanScale;
        if (terrain != null && !IsClearForHerbaceousGroundCover(terrain, minX, minZ, lx, lz, clearanceM, custom1, waterSamples, cellHasAnyWater))
            return;

        float y = SampleCachedHeight(heights, lx, lz, custom1: custom1);
        Vector3 normal = SampleCachedNormal(heights, lx, lz, custom1: custom1);
        Basis basis = BasisAlignedToNormal(normal, yaw, new Vector3(spanScale, spanScale, spanScale));
        float sinkY = 0.002f + (1.0f - normal.Y) * 0.015f;
        AddCellAssetToBuckets(buckets, lx, lz, branch, new Transform3D(basis, new Vector3(lx, y - sinkY, lz)),
            colorBuckets: colorBuckets,
            instanceColor: new Color(0.95f, 0.90f, 0.82f, 0.60f),
            hasInstanceColor: colorBuckets != null,
            fineBatch: true);
    }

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
        h ^= h >> 16;
        h *= 0x85EBCA6Bu;
        h ^= h >> 13;
        h *= 0xC2B2AE35u;
        h ^= h >> 16;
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
        bool hasInstanceColor = false, bool fineBatch = false)
    {
        int cell = splitSubCells ? SubCellKey(lx, lz) : 0;
        if (fineBatch)
        {
            // Negative keys keep dense scanned ground cover out of whole-cell merges.
            int x = Math.Clamp((int)(lx / (CellSpanF / 6)), 0, 5);
            int z = Math.Clamp((int)(lz / (CellSpanF / 6)), 0, 5);
            cell = -1 - (x + 6 * z);
        }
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
        BucketLodCategory lodCategory = BucketLodCategory.Default, Mesh projectedCaster = null!)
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
            if (kv.Key.Cell >= 0 && lodCategory != BucketLodCategory.SmallRock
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
                CastShadow = castShadow || ReferenceEquals(kv.Key.Mesh, projectedCaster),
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
                    CastShadow = castShadow || ReferenceEquals(kv.Key.Mesh, projectedCaster),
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

    private static readonly Meter OpenWaterDepthThresholdMeters = SnowpackPhysics.OpenWaterSnowMeltDepthMeters;
    private static readonly Fraction OpenWaterWetnessThreshold = Fraction.Of(0.005);

    private static bool IsOpenLiquidWater(WaterSample ws)
        => ws.WaterDepthMeters > OpenWaterDepthThresholdMeters;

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
        double rockR,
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
                double diam = rockR * 2.0;
                widthM = diam;
                lengthM = diam;
                obsHeightM = heightM;
                porosityFrac = 0.0;
                return true;
            }
            case FeatureKind.RockOverhang:
            {
                double targetH = Math.Max(2.0, heightM);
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

    private static float ComputeLod2Fade(float vx, float vz, int cellSizeM, int stepM, ushort outerLod2EdgeMask)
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
        TerrainField field, double minX, double minZ, int cellSizeM, int stepM, ushort outerLod2EdgeMask,
        WorldFeature[] featuresSnapshot, BorderTreeSample[] borderTrees, BorderObstacleSample[] borderObstacles, PreparedCell output,
        bool isStageAFallback = false)
    {
        stepM = StreamTerrainStep(field, output.Coord, stepM, !isStageAFallback);
        output.ShoreSupport = ReadShoreSupport(field, output.Coord, output.LodStepM, stepM, !isStageAFallback,
            out var registeredGround);
        ShoreMesh shore = output.ShoreSupport.Length == 0 ? null! :
            new ShoreMesh(output.ShoreSupport, outerLod2EdgeMask, registeredGround);
        int cells = Math.Max(1, cellSizeM / stepM);
        int vSide = cells + 1;
        int gridVerts = vSide * vSide;
        // Edge skirt vertices (4 sides Ãƒâ€” vSide) prevent T-junction sky seams between 1 m / 2 m / 6 m LOD cells.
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
        // Same standing LAI as PopulateHeroGroundCover. Read resident cells
        // only, including at LODs where individual blades are no longer drawn.
        Span<float> cover = stackalloc float[9];
        cover.Fill(-1f);
        if (!isStageAFallback)
        {
            var ecology = field.Ecohydrology;
            for (int dz = 0; dz < 3; dz++)
            for (int dx = 0; dx < 3; dx++)
            {
                if (!ecology.TryGetCellSummary(output.Coord.CellX + dx - 1, output.Coord.CellZ + dz - 1, out var eco)) continue;
                float standingLai = MathF.Max((float)eco.GrassLai.Index().ToDisplayDouble(),
                    (float)(eco.GrassLiveBiomass + eco.GrassCuredBiomass).KgPerM2().ToDisplayDouble() * 14.5f);
                cover[dz * 3 + dx] = 1f - MathF.Exp(-0.5f * standingLai);
            }
        }
        // Evaluate shared corners in world order so adjoining cells (even
        // at different resolutions) interpolate exactly the same edge.
        static float Corner(ReadOnlySpan<float> c, int i)
            => c[i] < 0 || c[i + 1] < 0 || c[i + 3] < 0 || c[i + 4] < 0
                ? 0f : (c[i] + c[i + 1] + c[i + 3] + c[i + 4]) * 0.25f;
        float c00 = Corner(cover, 0), c10 = Corner(cover, 1);
        float c01 = Corner(cover, 3), c11 = Corner(cover, 4);
        float centerCover = MathF.Max(cover[4], 0f);
        var uvs = new Vector2[totalVerts];
        var uvs2 = new Vector2[totalVerts];
        var contactAo = new float[gridVerts];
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
        Array.Fill(contactAo, 1.0f);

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
                    field.SampleAvailableBedAndWatershedWater(xmH, zmH, out elevM, out wsH);
                else
                    field.SampleElevationAndWatershedWater(xmH, zmH, out elevM, out wsH);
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
                    || ws.WetnessFrac > OpenWaterWetnessThreshold))
                {
                    anyVertexWater = true;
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
                float u = (float)lx / cellSizeM, v = (float)lz / cellSizeM;
                float edgeCover = ((1f - u) * c00 + u * c10) * (1f - v) + ((1f - u) * c01 + u * c11) * v;
                custom3[idx * 4 + 1] = Mathf.Lerp(edgeCover, centerCover, 16f * u * (1f - u) * v * (1f - v));
                custom0[idx * 4 + 0] = w1.R;
                custom0[idx * 4 + 1] = w1.G;
                custom0[idx * 4 + 2] = w1.B;
                custom0[idx * 4 + 3] = w1.A;
                custom1[idx * 4 + 0] = (stepM >= 6 && IsOpenLiquidWater(ws)) ? 0.0f : 6.0f;
            }
        }

        // Compute Euclidean distance to open water for snow repose (depth > 0.005 m)
        // on a 0.5 m sub-grid for LOD1/LOD2, and a fast 2 m grid for LOD6 so water-edge snow never snaps
        // to binary 0/6 m sawtooth steps.
        const float maxWaterDistM = 6.0f;
        const int edtPadM = ShorePadM;
        const float subStepM = 0.5f;
        int side05 = (cellSizeM + edtPadM * 2) * 2 + 1;
        int edtPadSub = edtPadM * 2;
        bool anyEdtWater = false;
        if (!isStageAFallback && stepM >= 6 && (stepM % 2) == 0)
        {
            bool anyNearWater6 = false;
            for (int k = 0; k < paddedWaters.Length; k++)
            {
                ref readonly WaterSample pw = ref paddedWaters[k];
                if (IsOpenLiquidWater(pw)
                    || pw.WetnessFrac > OpenWaterWetnessThreshold)
                {
                    anyNearWater6 = true;
                    break;
                }
            }
            if (!anyNearWater6 && field.Unified2mHydrology is GpuWatershedCompute gpu)
                anyNearWater6 = gpu.HasPublishedSurfaceWater(
                    Meter.Create(minX - maxWaterDistM), Meter.Create(minZ - maxWaterDistM),
                    Meter.Create(cellSizeM + 2 * maxWaterDistM));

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
                                open = IsOpenLiquidWater(field.SampleWatershedWater(Meter.Create(minX + gx), zm2));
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
                                      || s01.WetnessFrac > Fraction.Of(0.02) || s11.WetnessFrac > Fraction.Of(0.02);
                            open = check && IsOpenLiquidWater(field.SampleWatershedWater(Meter.Create(minX + gx), zm2));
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
            int side025 = 2 * side05 - 1;
            double[] PointWaterSeeds()
            {
                int detectSide = cellSizeM + 1 + edtPadM * 2;
                var open1m = new bool[detectSide * detectSide];
                var nearWater1m = new bool[detectSide * detectSide];
                bool anyNearWater = false;
                bool anyOpenWater = false;

                for (int pz = 0; pz < detectSide; pz++)
                {
                    int gz = pz - edtPadM;
                    Meter zm = Meter.Create(minZ + gz);
                    int row = pz * detectSide;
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
                            wsCell = field.SampleWatershedWater(Meter.Create(minX + gx), zm);
                        }

                        bool open = IsOpenLiquidWater(wsCell);
                        if (open)
                        {
                            open1m[row + px] = true;
                            nearWater1m[row + px] = true;
                            anyOpenWater = true;
                            anyNearWater = true;
                        }
                        else if (wsCell.WetnessFrac > OpenWaterWetnessThreshold)
                        {
                            nearWater1m[row + px] = true;
                            anyNearWater = true;
                        }
                    }
                }

                if (!anyNearWater) return null!;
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
                                open = IsOpenLiquidWater(field.SampleWatershedWater(Meter.Create(wx05), zm05));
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

                if (!anyOpenWater) return null!;
                // Hydraulic heads are per 0.5 m subcell. Its uphill corner can be dry
                // while the centre is wet. Keep all sampled posts, and resolve those
                // partially wet shores at the centre as well for snow repose only.
                var seeds = new double[side025 * side025];
                Array.Fill(seeds, infSq);
                for (int sz = 0; sz < side05; sz++)
                {
                    int row = sz * side05;
                    int subRow = 2 * sz * side025;
                    Meter zCentre = Meter.Create(minZ - edtPadM + (sz + 0.5) * subStepM);
                    for (int sx = 0; sx < side05; sx++)
                    {
                        int p = row + sx;
                        int sub = subRow + 2 * sx;
                        seeds[sub] = distSq05[p];
                        if (sx + 1 == side05 || sz + 1 == side05)
                            continue;
                        bool open = distSq05[p] == 0;
                        if (open == (distSq05[p + 1] == 0)
                            && open == (distSq05[p + side05] == 0)
                            && open == (distSq05[p + side05 + 1] == 0))
                            continue;
                        Meter xCentre = Meter.Create(minX - edtPadM + (sx + 0.5) * subStepM);
                        if (IsOpenLiquidWater(field.SampleWatershedWater(xCentre, zCentre)))
                            seeds[sub + side025 + 1] = 0;
                    }
                }
                return seeds;
            }

            // Keep the entire padded stencil in a single projection, including
            // integer posts, dry cells and both sides of shared chunk edges.
            double[] distSq025 = UsesShoreProjection(field, output.LodStepM, stepM, !isStageAFallback)
                ? shore?.OpenWaterSeeds() : PointWaterSeeds();
            if (distSq025 != null)
            {
                anyEdtWater = true;
                Edt2D(distSq025, side025, side025);
                shore?.RefineDistances();

                // Nyquist 3x3 Gaussian pre-filtering on the 0.5 m EDT before downsampling to 1 m vertices,
                // keeping actual open water cells strictly 0.0 so wet-bank channels never smear shut.
                int len05 = side05 * side05;
                var dist05 = new float[len05];
                for (int sz = 0; sz < side05; sz++)
                for (int sx = 0; sx < side05; sx++)
                    dist05[sz * side05 + sx] = MathF.Sqrt((float)distSq025[2 * (sz * side025 + sx)]) * (0.5f * subStepM);

                var dist05Smooth = new float[len05];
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

        const int coarseStepM = 3;
        int coarseCells = Math.Max(1, cellSizeM / coarseStepM);
        int coarseSide = coarseCells + 3; // indices 0..coarseCells+2 correspond to -3..cellSizeM+3 m
        float[] coarseCanopyShade = stepM <= 2 ? new float[coarseSide * coarseSide] : null!;

        if (stepM <= 2)
        {
            void AccumulateTreeTerrain(float fx, float fz, float h, float scaleFrac, bool isConifer, float deadness)
            {
                if (h < 4.5f)
                    return;
                float canopyStrength = Math.Clamp(0.45f + h * 0.04f, 0.55f, 0.95f);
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
                    }
                }
            }

            Fraction winterWindDirX = SnowpackPhysics.PrevailingWinterWindDirXFrac;
            Fraction winterWindDirZ = SnowpackPhysics.PrevailingWinterWindDirZFrac;

            void AccumulateObstacleSnowDrifts(FeatureKind kind, float fx, float fz, float h, float s, float yaw, double rockRadiusM)
            {
                if (!TryGetObstacleDriftSpec(kind, h, s, rockRadiusM, out double obsW, out double obsL, out double obsH, out double porosity))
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
                            AccumulateTreeTerrain(fx, fz, h, s, isConifer: f.Kind == FeatureKind.ConiferTree, deadness: (float)f.DeadnessFrac.ToDisplayDouble());
                            break;
                        }
                        case FeatureKind.Boulder:
                        {
                            if (f.ExposedHeightMeters < Meter.Create(0.7)) break;
                            float radius = (float)f.RadiusMeters.Meters().ToDisplayDouble();
                            int x0 = Math.Max(0, (int)MathF.Floor((fx - radius) / stepM));
                            int x1 = Math.Min(cells, (int)MathF.Ceiling((fx + radius) / stepM));
                            int z0 = Math.Max(0, (int)MathF.Floor((fz - radius) / stepM));
                            int z1 = Math.Min(cells, (int)MathF.Ceiling((fz + radius) / stepM));
                            for (int iz = z0; iz <= z1; iz++)
                            {
                                float dz = iz * stepM - fz;
                                for (int ix = x0; ix <= x1; ix++)
                                {
                                    float dx = ix * stepM - fx;
                                    float dist = MathF.Sqrt(dx * dx + dz * dz);
                                    if (dist >= radius) continue;
                                    int idx = iz * vSide + ix;
                                    float ao = 1.0f - (1.0f - 0.50f) * GodotMath.SmoothFalloff(dist, radius);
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
                    }
                }
            }

            if (borderTrees != null)
            {
                for (int i = 0; i < borderTrees.Length; i++)
                {
                    BorderTreeSample bt = borderTrees[i];
                    AccumulateTreeTerrain(bt.LocalX, bt.LocalZ, bt.HeightM, bt.ScaleFrac, isConifer: bt.IsConifer, deadness: bt.Deadness);
                }
            }

            // Evaluate Tabler (1975/2003) obstacle windward scour & lee snowdrift tails after canopyShade is complete.
            if (featuresSnapshot != null)
            {
                foreach (WorldFeature f in featuresSnapshot)
                {
                    if (f.Kind is not (FeatureKind.Boulder or FeatureKind.RockOverhang or FeatureKind.DeadfallLog or FeatureKind.BrushPatch))
                        continue;
                    if (f.Kind == FeatureKind.Boulder && f.HeightMeters.Meters().ToDisplayDouble() < 0.35)
                        continue;
                    if (!IsSiteClearForWoodyOrAspen(field, f.Kind, f.XMeters, f.ZMeters, f.EcoGuild))
                        continue;

                    float fx = (float)(f.XMeters.Meters().ToDisplayDouble() - minX);
                    float fz = (float)(f.ZMeters.Meters().ToDisplayDouble() - minZ);
                    float h = (float)f.ExposedHeightMeters.Meters().ToDisplayDouble();
                    float s = (float)f.ScaleFrac.ToDisplayDouble();
                    float yaw = f.Kind is FeatureKind.DeadfallLog or FeatureKind.RockOverhang
                        ? (float)f.YawRadians.ToDisplayDouble()
                        : 0f;
                    AccumulateObstacleSnowDrifts(f.Kind, fx, fz, h, s, yaw, WorldCellStore.RockFootprintRadiusMeters(f).Meters().ToDisplayDouble());
                }
            }
            if (borderObstacles != null)
            {
                for (int i = 0; i < borderObstacles.Length; i++)
                {
                    BorderObstacleSample bo = borderObstacles[i];
                    AccumulateObstacleSnowDrifts(bo.Kind, bo.LocalX, bo.LocalZ, bo.HeightM, bo.ScaleFrac, bo.YawRadians, bo.RockRadiusM);
                }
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
                            ? 1.0f + (contactAo[i] - 1.0f) * lod2Fade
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
                if (shore != null && shore.Emit(ix, iz, totalVerts, indices)) continue;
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

        void AddBoundary(int a, int b, int lowA, int lowB)
        {
            if (shore == null) AddSkirtQuad(indices, a, b, lowA, lowB);
            else shore.EmitSkirt(indices, a, b, lowA, lowB);
        }
        for (int i = 0; i < cells; i++)
        {
            // North edge skirt
            AddBoundary(i, i + 1, skirtStart + i, skirtStart + i + 1);
            // South edge skirt
            AddBoundary(cells * vSide + i + 1, cells * vSide + i,
                skirtStart + vSide + i + 1, skirtStart + vSide + i);
            // West edge skirt
            AddBoundary((i + 1) * vSide, i * vSide,
                skirtStart + vSide * 2 + i + 1, skirtStart + vSide * 2 + i);
            // East edge skirt
            AddBoundary(i * vSide + cells, (i + 1) * vSide + cells,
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
        shore?.Complete(output);
        BuildCellWaterSurfaceMesh(field, vSide, cells, stepM, minX, minZ, gridHeights, waterSamples, output, isStageAFallback);
        if (stepM == 1)
        {
            output.GridWaterSamples = waterSamples;
            output.CellHasAnyWater = anyVertexWater
                || anyEdtWater
                || (output.WaterIndices != null && output.WaterIndices.Length > 0);
        }
    }

    private static bool IsActiveSurfaceWater(WaterSample ws)
        => ws.WaterDepthMeters > UnifiedWatershedConstants.SurfaceWetThresholdMeters;

    /// <summary>
    /// Builds ONE unified physical water-surface heightfield mesh covering all active surface water
    /// (rivers, creeks, rills, lakes, and tarns) directly from authoritative <see cref="WaterSample"/>
    /// elevations intersecting the carved terrain bed. Dry bank vertices extend the adjacent stage up to the ground.
    /// </summary>
    private static void BuildCellWaterSurfaceMesh(
        TerrainField field, int vSide, int cells, int stepM, double minX, double minZ,
        float[] gridHeights, WaterSample[] waterSamples, PreparedCell output, bool isStageAFallback = false)
    {
        bool anyWater = false;
        int gridVerts = vSide * vSide;
        for (int i = 0; i < gridVerts; i++)
        {
            if (IsActiveSurfaceWater(waterSamples[i]))
            {
                anyWater = true;
                break;
            }
        }
        if (!anyWater)
            return;

        // Include the four vertices of each quad that intersects the sampled water.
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
        var shorelineStage = new float[gridVerts];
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
                    float sampleDepth = (float)ws.WaterDepthMeters.Meters().ToDisplayDouble();
                    float depth = sampleDepth;
                    float spd = (float)ws.CurrentSpeedMps.Mps().ToDisplayDouble();
                    waterY[idx] = shorelineStage[idx] = wy;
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
                                field.SampleAvailableBedAndWatershedWater(
                                    Meter.Create(minX + nx * stepM), Meter.Create(minZ + nz * stepM), out _, out nb);
                            }
                            else
                            {
                                nb = field.SampleWatershedWater(Meter.Create(minX + nx * stepM), Meter.Create(minZ + nz * stepM));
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
                    float estY = cnt > 0 ? sumY / cnt : bedY;
                    shorelineStage[idx] = estY;
                    waterY[idx] = MathF.Min(estY, bedY);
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

        float SampleWaterNeighborY(int gxIdx, int gzIdx, float fallbackY, out bool wet)
        {
            WaterSample sample;
            if ((uint)gxIdx < (uint)vSide && (uint)gzIdx < (uint)vSide)
                sample = waterSamples[gzIdx * vSide + gxIdx];
            else
            {
                Meter xm = Meter.Create(minX + gxIdx * stepM);
                Meter zm = Meter.Create(minZ + gzIdx * stepM);
                if (isStageAFallback)
                    field.SampleAvailableBedAndWatershedWater(xm, zm, out _, out sample);
                else
                    sample = field.SampleWatershedWater(xm, zm);
            }
            wet = IsActiveSurfaceWater(sample);
            return wet ? SampleWaterSurfaceY(sample) : fallbackY;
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
                float yC = shorelineStage[idx];

                // Identical neighbor evaluator on interior and cell borders so shoreline/reach normals never seam.
                float yL = SampleWaterNeighborY(ix - 1, iz, yC, out bool wetL);
                float yR = SampleWaterNeighborY(ix + 1, iz, yC, out bool wetR);
                float yU = SampleWaterNeighborY(ix, iz - 1, yC, out bool wetU);
                float yD = SampleWaterNeighborY(ix, iz + 1, yC, out bool wetD);
                float gx = (yR - yL) / ((wetL && wetR ? 2.0f : 1.0f) * stepM);
                float gz = (yD - yU) / ((wetU && wetD ? 2.0f : 1.0f) * stepM);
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

    private const int FarRing3OuterHalfM = 19764;  // covers full L9/2 = 19,683 m (122 * 162 m)
    private const int FarRing3StepM = 162;         // L4 = 162 m (244 x 244 cells)
    private const int FarRing3InnerHoleSqM = 4050; // overlaps Ring 2 by 324 m
    private const int FarRing3Cells = (FarRing3OuterHalfM * 2) / FarRing3StepM; // 244
    private const int FarRing3VSide = FarRing3Cells + 1;                        // 245

    private const int FarRing4OuterHalfM = 58320;  // ~36 mi radius distant Front Range horizon (120 * 486 m)
    private const int FarRing4StepM = 243;         // half-L5 terrain sampling
    private const int FarRing4InnerHoleSqM = 19440;// overlaps Ring 3 by 324 m
    private const int FarRing4Cells = (FarRing4OuterHalfM * 2) / FarRing4StepM;
    private const int FarRing4VSide = FarRing4Cells + 1;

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

        // Ring 3 Distant Cordillera (L9/2 = 19.7 km @ L4 = 162 m step, 244x244 cells, innerHoleSquareM = 4,050 m)
        float[] ring3Heights = AddRingGrid(
            field, originX, originZ, ecoCache,
            outerHalfM: FarRing3OuterHalfM, stepM: FarRing3StepM, innerHoleSquareM: FarRing3InnerHoleSqM, innerHoleCircleM: 0f,
            verts, normals, tangents, colors, custom0, custom1, custom2, custom3, uvs, uvs2, indices,
            out bool[] ring3Active, skirtDepthM: 96.0f);

        // Ring 4 uses the same non-solving elevation field at half-L5 spacing.
        AddRingGrid(
            field, originX, originZ, ecoCache,
            outerHalfM: FarRing4OuterHalfM, stepM: FarRing4StepM, innerHoleSquareM: FarRing4InnerHoleSqM, innerHoleCircleM: 0f,
            verts, normals, tangents, colors, custom0, custom1, custom2, custom3, uvs, uvs2, indices,
            out _, skirtDepthM: 240.0f);

        PrepareFarImpostors(
            field, originX, originZ, ecoCache, innerHeights, innerActive, outerHeights, outerActive,
            out List<Transform3D> coniferXforms, out List<Color> coniferColors,
            out List<Transform3D> decidXforms, out List<Color> decidColors);

        PrepareFarBouldersAndOutcrops(
            field, originX, originZ, holeRadiusM,
            innerHeights, outerHeights, ring3Heights,
            _assets.Boulder01.NativeSizeM, GetFarOutcropAsset().NativeSizeM,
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
        SetFarRingPosition(farOffset);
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

    private void SetFarRingPosition(Vector3 offset)
    {
        _farRingMesh.Position = offset;
        // The ring selects quads by center. Its nearest corner can be half
        // a diagonal closer. Finish the grass handoff before any overlap.
        int step = _farRingBuiltHoleRadiusM > FarRing2InnerHoleSqM ? FarRing2StepM : FarRing1StepM;
        float innerEdge = _farRingBuiltHoleRadiusM - step * MathF.Sqrt(0.5f);
        _assets.TerrainMaterial.SetShaderParameter("u_grass_ring", new Vector4(offset.X, offset.Z, innerEdge - CellSpanF, innerEdge));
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
        int subZ,
        bool useHorizonElevation = false)
        => ecoCache.GetOrAdd((subX, subZ), key =>
        {
            EcoCompactedCellSummary eco = terrain.SampleFarCanopySummary(key.SubX, key.SubZ, useHorizonElevation);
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

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static ulong Mix64(ulong x)
        {
            x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
            x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
            return x ^ (x >> 31);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static ulong HashFarImpostor(ulong ringSalt, int ix, int iz, uint slot, uint stream)
        {
            ulong z = ringSalt + (ulong)(uint)ix * 0x9E3779B97F4A7C15UL;
            z = Mix64(z ^ ((ulong)(uint)iz * 0xD6E8FEB86659FD93UL));
            return Mix64(z + (((ulong)slot << 32) | stream) * 0x9E3779B97F4A7C15UL);
        }

        void PopulateRing(float spacingM, float minDistM, float maxDistM, int bandConiferCap, int bandDecidCap, ulong ringSalt)
        {
            int minIx = (int)MathF.Floor((float)(originX - maxDistM) / spacingM);
            int maxIx = (int)MathF.Ceiling((float)(originX + maxDistM) / spacingM);
            int minIz = (int)MathF.Floor((float)(originZ - maxDistM) / spacingM);
            int maxIz = (int)MathF.Ceiling((float)(originZ + maxDistM) / spacingM);
            float minSq = minDistM * minDistM;
            float maxSq = maxDistM * maxDistM;
            float cellMinR = MathF.Max(0.0f, minDistM - spacingM);
            float cellMaxR = maxDistM + spacingM;
            float cellMinSq = cellMinR * cellMinR;
            float cellMaxSq = cellMaxR * cellMaxR;
            float minSep = MathF.Min(1.35f, 0.18f * spacingM);
            float minSepSq = minSep * minSep;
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
                Span<float> placedLx = stackalloc float[4];
                Span<float> placedLz = stackalloc float[4];

                for (int ix = minIx; ix <= maxIx; ix++)
                {
                    double cx = (ix + 0.5) * spacingM;
                    double cz = (iz + 0.5) * spacingM;
                    float clx = (float)(cx - originX);
                    float clz = (float)(cz - originZ);
                    float cDistSq = clx * clx + clz * clz;
                    if (cDistSq < cellMinSq || cDistSq > cellMaxSq)
                        continue;

                    int subX = WorldGrid.WorldToCoord(WorldGridLevel.L3, Meter.Create(cx));
                    int subZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, Meter.Create(cz));
                    if (subX != lastSubX || subZ != lastSubZ)
                    {
                        lastSubX = subX;
                        lastSubZ = subZ;
                        lastEco = SampleCachedFarEco(terrain, ecoCache, subX, subZ);
                    }
                    float totalTreeLai = lastEco.ConiferLai + lastEco.AspenLai;
                    if (totalTreeLai <= 0.05f)
                        continue;

                    // Inhomogeneous 2D spatial Poisson point process thinned by exact point surface & slope:
                    // cellLambda sets the upper-bound mean stems per cell (capped at 4 slots/cell).
                    float cellCanopyClosure = 1.0f - MathF.Exp(-0.58f * totalTreeLai);
                    float cellLambda = Math.Clamp(cellCanopyClosure * 1.12f, 0.0f, 1.35f);
                    float uCount = (HashFarImpostor(ringSalt, ix, iz, 0u, 0u) & 0xFFFFFFUL) * (1.0f / 16777216.0f);
                    float p = MathF.Exp(-cellLambda);
                    float cdf = p;
                    int kCount = 0;
                    while (kCount < 4 && uCount >= cdf)
                    {
                        kCount++;
                        p *= cellLambda / kCount;
                        cdf += p;
                    }
                    if (kCount == 0)
                        continue;

                    int placedCount = 0;
                    for (uint slot = 0; slot < (uint)kCount; slot++)
                    {
                        ulong hPos = HashFarImpostor(ringSalt, ix, iz, slot, 1u);
                        float ux = (hPos & 0xFFFFFFUL) * (1.0f / 16777216.0f);
                        float uz = ((hPos >> 24) & 0xFFFFFFUL) * (1.0f / 16777216.0f);
                        double wx = (ix + (double)ux) * spacingM;
                        double wz = (iz + (double)uz) * spacingM;

                        float lx = (float)(wx - originX);
                        float lz = (float)(wz - originZ);
                        float distSq = lx * lx + lz * lz;
                        if (distSq < minSq || distSq >= maxSq)
                            continue;

                        bool tooClose = false;
                        for (int m = 0; m < placedCount; m++)
                        {
                            float dx = lx - placedLx[m];
                            float dz = lz - placedLz[m];
                            if (dx * dx + dz * dz < minSepSq)
                            {
                                tooClose = true;
                                break;
                            }
                        }
                        if (tooClose)
                            continue;

                        FarEcoCellSummary ptEco = lastEco;
                        int ptSubX = WorldGrid.WorldToCoord(WorldGridLevel.L3, Meter.Create(wx));
                        int ptSubZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, Meter.Create(wz));
                        if (ptSubX != lastSubX || ptSubZ != lastSubZ)
                            ptEco = SampleCachedFarEco(terrain, ecoCache, ptSubX, ptSubZ);
                        float ptTotalTreeLai = ptEco.ConiferLai + ptEco.AspenLai;
                        if (ptTotalTreeLai <= 0.05f)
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

                        float ptCanopyClosure = 1.0f - MathF.Exp(-0.58f * ptTotalTreeLai);
                        float closureScale = cellCanopyClosure > 1e-4f ? Math.Clamp(ptCanopyClosure / cellCanopyClosure, 0.0f, 1.0f) : 0.0f;
                        float surfFactor = surf == SurfDirt ? 1.0f
                            : surf == SurfGrass ? 0.84f
                            : 0.34f;
                        float slopeFactor = 1.0f - 0.45f * GodotMath.SmoothStep01(38.0f, 65.0f, slopePct);
                        float acceptProb = Math.Clamp(closureScale * surfFactor * slopeFactor, 0.0f, 1.0f);

                        float rollAccept = (HashFarImpostor(ringSalt, ix, iz, slot, 2u) & 0xFFFFFFUL) * (1.0f / 16777216.0f);
                        if (rollAccept >= acceptProb)
                            continue;

                        placedLx[placedCount] = lx;
                        placedLz[placedCount] = lz;
                        placedCount++;

                        float rollSpecies = (HashFarImpostor(ringSalt, ix, iz, slot, 3u) & 0xFFFFFFUL) * (1.0f / 16777216.0f);
                        float aspenShare = Math.Clamp(ptEco.AspenLai / ptTotalTreeLai, 0.0f, 1.0f);
                        bool isDecid = surf != SurfGravel && slopePct < 26.0f && aspenShare > 0.02f && rollSpecies < aspenShare;

                        float rollHeight = (HashFarImpostor(ringSalt, ix, iz, slot, 4u) & 0xFFFFFFUL) * (1.0f / 16777216.0f);
                        float rollYaw = (HashFarImpostor(ringSalt, ix, iz, slot, 5u) & 0xFFFFFFUL) * (1.0f / 16777216.0f) * MathF.Tau;
                        float radialScale = 0.94f + (HashFarImpostor(ringSalt, ix, iz, slot, 6u) & 0xFFFFFFUL) * (1.0f / 16777216.0f) * 0.12f;

                        // Drive stand height directly from EcoCompactedCellSummary guild mean height (already includes real krummholz factor).
                        float guildMeanH = isDecid
                            ? (ptEco.AspenMeanHeightM > 1.0f ? ptEco.AspenMeanHeightM : 9.5f)
                            : (ptEco.ConiferMeanHeightM > 1.0f ? ptEco.ConiferMeanHeightM : 12.0f);
                        float heightDispersion = 0.68f + rollHeight * 0.68f;
                        if (!isDecid && rollHeight > 0.90f)
                            heightDispersion += ((rollHeight - 0.90f) / 0.10f) * 0.16f;
                        float treeHeightM = guildMeanH * heightDispersion * (surf == SurfGravel ? 0.58f : 1.0f);
                        treeHeightM = Math.Clamp(treeHeightM, 2.2f, 23.0f);

                        float slopeSink = MathF.Min(1.2f, slopePct * 0.025f);
                        Basis b = Basis.FromEuler(new Vector3(0f, rollYaw, 0f)).Scaled(
                            new Vector3(treeHeightM * radialScale, treeHeightM, treeHeightM * radialScale));
                        var xform = new Transform3D(b, new Vector3(lx, meshY - 0.65f - slopeSink, lz));

                        uint tintHash = (uint)HashFarImpostor(ringSalt, ix, iz, slot, 7u);
                        uint prio = (uint)HashFarImpostor(ringSalt, ix, iz, slot, 8u);
                        int sec = AngularSectorIndex(lx, lz, AngularSectors);
                        if (isDecid)
                        {
                            localD ??= new List<(Transform3D, Color, uint, int)>(16);
                            localD.Add((xform, ComputeDeciduousImpostorTint(tintHash), prio, sec));
                        }
                        else
                        {
                            localC ??= new List<(Transform3D, Color, uint, int)>(64);
                            Color tint = ComputeConiferImpostorTint(tintHash, ptEco.GrassCuringFrac);
                            int atlasRow = treeHeightM < 6.5f && (tintHash & 1u) == 0u
                                ? 3 : (int)((tintHash >> 2) % 3u);
                            tint.A = (atlasRow + 0.5f) * 0.25f;
                            localC.Add((xform, tint, prio, sec));
                        }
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
        // so Real Trees = L6 / Infinite never lose distant forest canopies).
        PopulateRing(6.2f, 120.0f, 729.0f, bandConiferCap: 18000, bandDecidCap: 3600, 0x496D703036325F31UL);
        PopulateRing(11.0f, 729.0f, 1458.0f, bandConiferCap: 14000, bandDecidCap: 2800, 0x496D703131305F32UL);
        PopulateRing(17.5f, 1458.0f, 2600.0f, bandConiferCap: 10000, bandDecidCap: 1600, 0x496D703137355F33UL);

        coniferXforms = cXforms;
        coniferColors = cColors;
        decidXforms = dXforms;
        decidColors = dColors;
    }

    private static Vector3 RockScale(Vector3 size, float diameter, float height)
    {
        if (size.X <= 0 || size.Y <= 0 || size.Z <= 0)
            throw new InvalidOperationException($"Degenerate rock mesh bounds {size}.");
        return new Vector3(diameter / size.X, height / size.Y, diameter / size.Z);
    }

    private static void PrepareFarBouldersAndOutcrops(
        TerrainField terrain, double originX, double originZ, float holeRadiusM,
        float[] ring1Heights, float[] ring2Heights, float[] ring3Heights,
        Vector3 boulderSize, Vector3 outcropSize,
        out List<Transform3D> boulderXforms,
        out List<Transform3D> outcropXforms)
    {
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

        // A horizon build must never solve a new basin. Only project resident
        // deposits large enough to resolve at this distance [D].
        var stageB = terrain.LocalFluvialErosion.StageBCoverage;
        int x0 = WorldGrid.WorldToCoord(WorldGridLevel.L3, Meter.Create(originX));
        int z0 = WorldGrid.WorldToCoord(WorldGridLevel.L3, Meter.Create(originZ));
        const int extent = FarRing2OuterHalfM / CellSpanM + 1;
        for (int iz = z0 - extent; iz <= z0 + extent; iz++)
        for (int ix = x0 - extent; ix <= x0 + extent; ix++)
        {
            if (!stageB.TryGetL3Container(ix, iz, out var cell) || cell == null) continue;
            foreach (var deposit in cell.Rocks)
            {
                var block = deposit.Block;
                float lx = (float)(block.XMeters.Meters().ToDisplayDouble() - originX);
                float lz = (float)(block.ZMeters.Meters().ToDisplayDouble() - originZ);
                float distance = MathF.Sqrt(lx * lx + lz * lz);
                float span = 2f * (float)block.RadiusMeters.Meters().ToDisplayDouble();
                if (distance < holeRadiusM + 48f || distance > FarRing2OuterHalfM || span < distance / 600f) continue;
                if (!TrySampleFarHeightAndSlope(lx, lz, out float ground, out _, out _)) continue;
                float height = (float)block.HeightMeters.Meters().ToDisplayDouble();
                float burial = (float)block.BurialMeters.Meters().ToDisplayDouble();
                bool massive = span > 4f;
                Vector3 scale = RockScale(massive ? outcropSize : boulderSize, span, height);
                var basis = new Basis(Vector3.Up, (float)deposit.Parent.StrikeRad.Radians().ToDisplayDouble())
                    * Basis.Identity.Scaled(scale);
                (massive ? oList : bList).Add(new Transform3D(basis, new Vector3(lx, ground - burial, lz)));
            }
        }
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
        var paddedSurfs = new byte[hSide * hSide];
        bool nonSolvingHorizon = outerHalfM > 5000;
        bool ultraFarSilhouette = outerHalfM > 25000;
        Meter horizonStepM = Meter.Create(MathF.Min(stepM * 0.25f, 180.0f));
        Parallel.For(0, hSide, hz =>
        {
            double wz = originZ - outerHalfM + (hz - 1) * stepM;
            Meter zm = Meter.Create(wz);
            int row = hz * hSide;
            for (int hx = 0; hx < hSide; hx++)
            {
                double wx = originX - outerHalfM + (hx - 1) * stepM;
                Meter xm = Meter.Create(wx);
                if (nonSolvingHorizon)
                {
                    paddedHeights[row + hx] = (float)field.SampleHorizonElevationMeters(xm, zm).Meters().ToDisplayDouble();
                    paddedSurfs[row + hx] = EncodeSurface(field.SampleHorizonSurfaceAt(xm, zm, horizonStepM));
                }
                else
                {
                    paddedHeights[row + hx] = (float)field.SampleMacroElevationMeters(xm, zm).Meters().ToDisplayDouble();
                    paddedSurfs[row + hx] = EncodeSurface(field.SampleMacroSurfaceAt(xm, zm));
                }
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
                if (ultraFarSilhouette)
                {
                    // Centered world grid, so L5 index * 9 is its central L3.
                    subX = WorldGrid.WorldToCoord(WorldGridLevel.L5, farXm) * WorldGrid.L3PerL5Axis;
                    subZ = WorldGrid.WorldToCoord(WorldGridLevel.L5, farZm) * WorldGrid.L3PerL5Axis;
                }
                if (subX != lastSubX || subZ != lastSubZ)
                {
                    lastSubX = subX;
                    lastSubZ = subZ;
                    lastEco = SampleCachedFarEco(field, ecoCache, subX, subZ, nonSolvingHorizon);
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

                ringColors[idx] = w0;
                ringCustom0[idx4 + 0] = w1.R;
                ringCustom0[idx4 + 1] = w1.G;
                ringCustom0[idx4 + 2] = w1.B;
                ringCustom0[idx4 + 3] = w1.A;

                ringCustom1[idx4 + 0] = 6.0f; // outside the near-surface wetness blend
                ringCustom1[idx4 + 1] = Math.Clamp(coniferCover * 0.34f, 0.0f, 0.45f); // canopy_deficit
                ringCustom1[idx4 + 2] = Math.Clamp(coniferCover * 0.08f, 0.0f, 0.14f); // berm_gain
                ringCustom1[idx4 + 3] = 1.0f;                                          // emergent_drift_mult

                // Macro terrain has no local water or drift gradient.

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
