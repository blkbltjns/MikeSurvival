using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Godot;
using MikeSurvival.GpuCompute;
using MikeSurvival.Model;
using MikeSurvival.WalkSim;

namespace MikeSurvival.Godot;

/// <summary>3D terrain playground root. Drives <see cref="TerrainWorld"/> with
/// WASD movement, mouse look, and a fixed behind-the-back isometric camera,
/// while running the existing HUD, inspector, audio, weather, and recorder.</summary>
public partial class Main : Node3D
{
    private const float CameraBackDistanceM = 3.8f;
    private const float CameraShoulderRightM = 0.45f;
    private const float CameraPivotHeightM = 1.55f;
    private const float CameraDefaultPitchDeg = -10.0f;
    private const float CameraMinPitchDeg = -48.0f;
    private const float CameraMaxPitchDeg = 35.0f;
    private const float CameraFovDeg = 62.0f;
    private const float MouseSensitivityRadPerPx = 0.0030f;
    private const float KeyTurnRadPerSec = 2.0f;
    private const float HudPanelWidthPx = 396.0f;

    private const double MaxFrameSec = 0.5;
    private const double RowWorldSeconds = 15.0 * 60.0;
    private const double CarryKg = 20.0;
    private const double MealKcal = 600.0;
    private const double DrinkWaterL = 0.5;
    private const double ElectrolyteSodiumKg = 0.0005;

    private static readonly double[] TimeScales =
        { 1.0, 2.0, 5.0, 10.0, 20.0, 60.0, 120.0 };

    private static readonly double[] PackPresetsKg =
        { 0.0, 5.0, 16.0, 25.0 };

    private static readonly (string Name, double DryClo, double Windproof, double Waterproof)[]
        ClothingPresets =
    {
        ("light kit", 0.55, 0.15, 0.05),
        ("trail kit", 0.95, 0.30, 0.15),
        ("winter shell", 2.20, 0.80, 0.85),
        ("arctic parka", 3.40, 0.90, 0.85),
    };

    private TerrainWorld _world = null!;
    private readonly SessionRecorder _recorder = new SessionRecorder();
    private readonly Dictionary<Key, bool> _keyWasDown = new Dictionary<Key, bool>();

    private TerrainStreamer3D _streamer = null!;
    private DynamicWaterRenderer3D _dynamicWaterRenderer = null!;
    private TurbulenceParticles3D _turbulenceParticles = null!;
    private LightningVisuals3D _lightningVisuals = null!;
    private bool _hasLastLightningPollTime;
    private WorldTimeSeconds _lastLightningPollTime;
    private readonly List<EcoLightningStrikeEvent> _liveLightningEvents = new List<EcoLightningStrikeEvent>(4);
    private readonly List<(CellCoord Coord, double DelaySec)> _pendingLightningCellRefreshes = new List<(CellCoord, double)>(4);
    private ulong _bridgeLightningCounter;
    private Survivor3D _survivor = null!;
    private Node3D _cameraYawRig = null!;
    private Node3D _cameraPitchRig = null!;
    private Camera3D _camera = null!;
    private SkyMotion _skyMotion;
    private DirectionalLight3D _sunLight = null!;
    private WorldEnvironment _worldEnv = null!;
    private Sky _sky = null!;
    private RockiesSkyClouds3D _skyClouds = null!;
    private readonly Vector4[] _activeCloudFlashes = new Vector4[4];
    private Precipitation3D _precipitation3D = null!;
    private SnowTracks3D _snowTracks3D = null!;
    private SnowDeformMesh3D _snowDeformMesh3D = null!;
    private SnowClods3D _snowClods3D = null!;
    private SnowDeformMesh3D.SampleBaseSnowSurface _sampleSnowDeformSurfaceDelegate;
    private WalkHud _hud = new WalkHud();
    private WatershedGenOverlay _watershedOverlay = new WatershedGenOverlay();
    private AudioController _audio = new AudioController();

    private float _yawRad;
    private float _pitchRad = Mathf.DegToRad(CameraDefaultPitchDeg);
    private bool _mouseLocked;
    private bool _dragLooking;
    private Vector2? _lastMousePos;
    private bool _ignoringWarp;
    private Vector2 _warpTarget;
    private Vector2 _preWarpPos;
    private ulong _warpIgnoreUntilUsec;
    private double _lastOdometerM;

    private double _timeScale = 1.0;
    private int _timeScaleIndex;
    private bool _paused;
    private int _presetIndex = 2;
    private int _packIndex;
    private double _customPackKg = -1.0;
    private int _clothingIndex = 1;
    private double _tempOffsetC;
    private int _lastSnowpackRevision = -1;
    private double _snowLutSyncCooldownSec;
    private float _smoothedBootSinkM;
    private bool _hasSmoothedBootSink;
    private Func<double, double, double> _sampleTerrainElevationDelegate;
    private bool _isSnowBench;
    private SnowBenchMode _snowBench;
    private bool _carrying;
    private bool _cruise;
    private string _notice = "";
    private double _noticeTimerSec;
    private readonly Stopwatch _localTerrainWait = new();
    private Second _remainingGameplayTime = Second.Zero;
    private string _localTerrainError;

    private string _shotPath = "";
    private int _shotFrames = 45;
    private int _shotFrame;
    private LiveDevBridge _liveBridge;
    private ShowcaseDirector _showcase;
    private readonly List<ShowcaseLightningEvent> _dueShowcaseLightning = new List<ShowcaseLightningEvent>(4);
    private bool _showcaseCaptureInFlight;
    private Stopwatch _showcaseRenderSw;
    private Stopwatch _showcaseSteadySw;
    private int _showcaseSteadyStartFrame;
    private bool _hasShowcaseGroundYSmooth;
    private double _showcaseGroundYSmooth;

    private bool _noteCaptureInProgress;
    private bool _noteDialogOpen;
    private bool _pausedBeforeNote;
    private Image _pendingShotImage;
    private NoteSnapshot _pendingNoteSnapshot;

    private sealed class NoteSnapshot
    {
        public string TimestampHeading = "";
        public string ShotName = "";
        public double XMeters;
        public double ZMeters;
        public double ElevationMeters;
        public string CellText = "";
        public string SurfaceName = "";
        public double GradePct;
        public float YawDeg;
        public float PitchDeg;
        public int DayNumber;
        public string ClockTime = "";
        public string WeatherDesc = "";
    }

    private readonly List<CellCoord> _dirtyBedCells = new();
    private int _lastDirtyBedCellCount;
    private bool _quitting;

    private struct FramePerfMetrics
    {
        public double FrameMs, ViewportCpuMs, ViewportGpuMs;
        public double ProcessMs;
        public double RenderAndEngineMs;
        public double EnvMs;
        public double WorldAdvanceMs;
        public double ReadoutMs;
        public double StreamerMs;
        public double DynFocusMs;
        public double ParticlesMs;
        public double LightningPollMs;
        public double DirtyBedMs;
        public double CameraMs;
        public double DynRenderSyncMs;
        public double TerrainGridMs;
        public double MeshRebuildMs;
        public double SurfaceTexMs;
        public double MaskTexMs;
        public double ObstaclesMs;
        public double AtmoMs;
        public double HudMs;
        public double AudioMs;
        public double DrawCalls;
        public double Primitives;
        public double RenderObjects;
    }

    private int _perfFrameCount;
    private FramePerfMetrics _lastPerf;
    private FramePerfMetrics _sumPerf;
    private FramePerfMetrics _peakPerf;
    private bool _hasPrevProcessEnd;
    private long _prevProcessEndTicks;

    private void RecordPerfSample(in FramePerfMetrics s)
    {
        _lastPerf = s;
        _perfFrameCount++;
        _sumPerf.FrameMs += s.FrameMs;
        _sumPerf.ViewportCpuMs += s.ViewportCpuMs;
        _sumPerf.ViewportGpuMs += s.ViewportGpuMs;
        _sumPerf.ProcessMs += s.ProcessMs;
        _sumPerf.RenderAndEngineMs += s.RenderAndEngineMs;
        _sumPerf.EnvMs += s.EnvMs;
        _sumPerf.WorldAdvanceMs += s.WorldAdvanceMs;
        _sumPerf.ReadoutMs += s.ReadoutMs;
        _sumPerf.StreamerMs += s.StreamerMs;
        _sumPerf.DynFocusMs += s.DynFocusMs;
        _sumPerf.ParticlesMs += s.ParticlesMs;
        _sumPerf.LightningPollMs += s.LightningPollMs;
        _sumPerf.DirtyBedMs += s.DirtyBedMs;
        _sumPerf.CameraMs += s.CameraMs;
        _sumPerf.DynRenderSyncMs += s.DynRenderSyncMs;
        _sumPerf.TerrainGridMs += s.TerrainGridMs;
        _sumPerf.MeshRebuildMs += s.MeshRebuildMs;
        _sumPerf.SurfaceTexMs += s.SurfaceTexMs;
        _sumPerf.MaskTexMs += s.MaskTexMs;
        _sumPerf.ObstaclesMs += s.ObstaclesMs;
        _sumPerf.AtmoMs += s.AtmoMs;
        _sumPerf.HudMs += s.HudMs;
        _sumPerf.AudioMs += s.AudioMs;
        _sumPerf.DrawCalls += s.DrawCalls;
        _sumPerf.Primitives += s.Primitives;
        _sumPerf.RenderObjects += s.RenderObjects;

        _peakPerf.ViewportCpuMs = Math.Max(_peakPerf.ViewportCpuMs,s.ViewportCpuMs);
        _peakPerf.ViewportGpuMs = Math.Max(_peakPerf.ViewportGpuMs,s.ViewportGpuMs);
        _peakPerf.FrameMs = Math.Max(_peakPerf.FrameMs, s.FrameMs);
        _peakPerf.ProcessMs = Math.Max(_peakPerf.ProcessMs, s.ProcessMs);
        _peakPerf.RenderAndEngineMs = Math.Max(_peakPerf.RenderAndEngineMs, s.RenderAndEngineMs);
        _peakPerf.EnvMs = Math.Max(_peakPerf.EnvMs, s.EnvMs);
        _peakPerf.WorldAdvanceMs = Math.Max(_peakPerf.WorldAdvanceMs, s.WorldAdvanceMs);
        _peakPerf.ReadoutMs = Math.Max(_peakPerf.ReadoutMs, s.ReadoutMs);
        _peakPerf.StreamerMs = Math.Max(_peakPerf.StreamerMs, s.StreamerMs);
        _peakPerf.DynFocusMs = Math.Max(_peakPerf.DynFocusMs, s.DynFocusMs);
        _peakPerf.ParticlesMs = Math.Max(_peakPerf.ParticlesMs, s.ParticlesMs);
        _peakPerf.LightningPollMs = Math.Max(_peakPerf.LightningPollMs, s.LightningPollMs);
        _peakPerf.DirtyBedMs = Math.Max(_peakPerf.DirtyBedMs, s.DirtyBedMs);
        _peakPerf.CameraMs = Math.Max(_peakPerf.CameraMs, s.CameraMs);
        _peakPerf.DynRenderSyncMs = Math.Max(_peakPerf.DynRenderSyncMs, s.DynRenderSyncMs);
        _peakPerf.TerrainGridMs = Math.Max(_peakPerf.TerrainGridMs, s.TerrainGridMs);
        _peakPerf.MeshRebuildMs = Math.Max(_peakPerf.MeshRebuildMs, s.MeshRebuildMs);
        _peakPerf.SurfaceTexMs = Math.Max(_peakPerf.SurfaceTexMs, s.SurfaceTexMs);
        _peakPerf.MaskTexMs = Math.Max(_peakPerf.MaskTexMs, s.MaskTexMs);
        _peakPerf.ObstaclesMs = Math.Max(_peakPerf.ObstaclesMs, s.ObstaclesMs);
        _peakPerf.AtmoMs = Math.Max(_peakPerf.AtmoMs, s.AtmoMs);
        _peakPerf.HudMs = Math.Max(_peakPerf.HudMs, s.HudMs);
        _peakPerf.AudioMs = Math.Max(_peakPerf.AudioMs, s.AudioMs);
        _peakPerf.DrawCalls = Math.Max(_peakPerf.DrawCalls, s.DrawCalls);
        _peakPerf.Primitives = Math.Max(_peakPerf.Primitives, s.Primitives);
        _peakPerf.RenderObjects = Math.Max(_peakPerf.RenderObjects, s.RenderObjects);
    }

    private static Dictionary<string, object> SerializePerfMetrics(
        in FramePerfMetrics m,
        double scale,
        int frameCount = -1,
        object avg = null,
        object peak = null)
    {
        var dict = new Dictionary<string, object>(frameCount >= 0 ? 25 : 22);
        if (frameCount >= 0)
            dict["frame_count"] = frameCount;
        dict["viewport_gpu_ms"] = Math.Round(m.ViewportGpuMs * scale, 3);
        dict["viewport_cpu_ms"] = Math.Round(m.ViewportCpuMs * scale, 3);
        dict["frame_ms"] = Math.Round(m.FrameMs * scale, 3);
        dict["process_ms"] = Math.Round(m.ProcessMs * scale, 3);
        dict["render_and_engine_ms"] = Math.Round(m.RenderAndEngineMs * scale, 3);
        dict["env_ms"] = Math.Round(m.EnvMs * scale, 3);
        dict["world_advance_ms"] = Math.Round(m.WorldAdvanceMs * scale, 3);
        dict["readout_ms"] = Math.Round(m.ReadoutMs * scale, 3);
        dict["streamer_ms"] = Math.Round(m.StreamerMs * scale, 3);
        dict["dyn_focus_ms"] = Math.Round(m.DynFocusMs * scale, 3);
        dict["particles_ms"] = Math.Round(m.ParticlesMs * scale, 3);
        dict["lightning_poll_ms"] = Math.Round(m.LightningPollMs * scale, 3);
        dict["dirty_bed_ms"] = Math.Round(m.DirtyBedMs * scale, 3);
        dict["camera_ms"] = Math.Round(m.CameraMs * scale, 3);
        dict["dyn_render_sync_ms"] = Math.Round(m.DynRenderSyncMs * scale, 3);
        dict["terrain_grid_ms"] = Math.Round(m.TerrainGridMs * scale, 3);
        dict["mesh_rebuild_ms"] = Math.Round(m.MeshRebuildMs * scale, 3);
        dict["surface_tex_ms"] = Math.Round(m.SurfaceTexMs * scale, 3);
        dict["mask_tex_ms"] = Math.Round(m.MaskTexMs * scale, 3);
        dict["obstacles_ms"] = Math.Round(m.ObstaclesMs * scale, 3);
        dict["atmo_ms"] = Math.Round(m.AtmoMs * scale, 3);
        dict["hud_ms"] = Math.Round(m.HudMs * scale, 3);
        dict["audio_ms"] = Math.Round(m.AudioMs * scale, 3);
        dict["draw_calls"] = Math.Round(m.DrawCalls * scale, 1);
        dict["primitives"] = Math.Round(m.Primitives * scale, 1);
        dict["render_objects"] = Math.Round(m.RenderObjects * scale, 1);
        if (avg != null)
            dict["avg"] = avg;
        if (peak != null)
            dict["peak"] = peak;
        return dict;
    }

    private enum DynamicWaterTool
    {
        Off = 0,
        DropLog = 1,
        DropBoulder = 2,
        DigBed = 3,
        RaiseBerm = 4,
        RemoveObstacle = 5,
    }

    private DynamicWaterTool _waterTool = DynamicWaterTool.Off;
    private float _waterLogAngleDeg;
    private double _waterLogUnderGapFrac;
    private bool _waterBrushHeld;
    private double _waterBrushCooldownSec;
    private PanelContainer _waterBadgePanel = null!;
    private Label _waterBadgeLabel = null!;
    private ColorRect _pauseBackdrop = null!;
    private PanelContainer _envControlPanel = null!;
    private Label _envMonthLabel = null!;
    private HSlider _envMonthSlider = null!;
    private Label _envTimeLabel = null!;
    private HSlider _envTimeSlider = null!;
    private Label _envWeatherLabel = null!;
    private HSlider _envWeatherSlider = null!;
    private Label _envStatusLabel = null!;
    private Button _envApplyButton = null!;
    private Button _envResumeButton = null!;
    private Button _envExitButton = null!;
    private bool _pauseMenuOpen;
    private bool _syncingEnvSliders;
    private int _stagedMonthIndex;
    private double _stagedHour;
    private RockiesWeatherOverride _stagedWeatherOverride;
    private bool _hasStagedMonthChange;
    private bool _hasStagedTimeChange;
    private bool _hasStagedWeatherChange;
    private bool _envMonthDragging;
    private bool _envTimeDragging;
    private bool _envWeatherDragging;
    private Label _lodRealTreesLabel = null!;
    private HSlider _lodRealTreesSlider = null!;
    private Label _lodBouldersLabel = null!;
    private HSlider _lodBouldersSlider = null!;
    private Label _lodSmallRocksLabel = null!;
    private HSlider _lodSmallRocksSlider = null!;
    private Label _lodPlantsGrassLabel = null!;
    private HSlider _lodPlantsGrassSlider = null!;
    private Label _lodWaterFxLabel = null!;
    private HSlider _lodWaterFxSlider = null!;
    private bool _lodRealTreesDragging;
    private bool _lodBouldersDragging;
    private bool _lodSmallRocksDragging;
    private bool _lodPlantsGrassDragging;
    private bool _lodWaterFxDragging;
    private int _lodRealTreesIdx = 1;  // 324 m (6xL3)
    private int _lodBouldersIdx = 3;   // 4,374 m (L7)
    private int _lodSmallRocksIdx = 4; // 162 m (L4)
    private int _lodPlantsGrassIdx = 3;// 54 m (L3)
    private int _lodWaterFxIdx = 4;    // 162 m (L4)

    private static readonly (float Meters, string Label)[] LodRealTreesSteps =
    {
        (162.0f, "531 ft (L4)"),
        (324.0f, "1,063 ft (6Ã—L3)"),
        (486.0f, "0.30 mi (L5)"),
        (972.0f, "0.60 mi (2Ã—L5)"),
        (1458.0f, "0.91 mi (L6)"),
        (float.PositiveInfinity, "Infinite"),
    };

    private static readonly (float Meters, string Label)[] LodBouldersSteps =
    {
        (162.0f, "531 ft (L4)"),
        (486.0f, "0.30 mi (L5)"),
        (1458.0f, "0.91 mi (L6)"),
        (4374.0f, "2.72 mi (L7)"),
        (float.PositiveInfinity, "Infinite"),
    };

    private static readonly (float Meters, string Label)[] LodDetailSteps =
    {
        (0.0f, "Off"),
        (6.0f, "20 ft (L1)"),
        (18.0f, "59 ft (L2)"),
        (54.0f, "177 ft (L3)"),
        (162.0f, "531 ft (L4)"),
        (486.0f, "0.30 mi (L5)"),
        (float.PositiveInfinity, "Infinite"),
    };
    private double _lastMonthJumpMs;
    private Task _seasonJumpTask;
    private Stopwatch _seasonJumpSw;
    private string _seasonJumpTargetLabel = "";
    private bool _seasonJumpApplyWeather;
    private RockiesWeatherOverride _seasonJumpTargetWeather;
    private bool _seasonJumpCloseMenuOnDone;
    private int _envSyncGraceFrames;

    private static readonly (RockiesWeatherOverride Override, string Label)[] EnvWeatherPresets =
    {
        (RockiesWeatherOverride.Auto, "Auto"),
        (RockiesWeatherOverride.ClearWarm, "Clear Warm"),
        (RockiesWeatherOverride.ChinookWindstorm, "Chinook Wind"),
        (RockiesWeatherOverride.WindyRidge, "Windy Ridge"),
        (RockiesWeatherOverride.SpringUpslopeStorm, "Upslope Rain"),
        (RockiesWeatherOverride.SummerMonsoonStorm, "Thunderstorm"),
        (RockiesWeatherOverride.WinterSnowstorm, "Winter Snow"),
        (RockiesWeatherOverride.AlpineBlizzard, "Blizzard"),
        (RockiesWeatherOverride.FreezingNight, "Freezing Night"),
    };
    private double _lastRowWorldSeconds;
    private double _postIntroInputGuardSec;
    private enum WorldLoadingStage
    {
        None = 0,
        DiscoverWatershed = 1,
        BuildFarRing = 2,
        StartCells = 3,
        BuildCells = 4,
        InitializeDynamicWater = 5,
        InitializeGpuWatershed = 6,
        FinalizeAndEnter = 7,
    }
    private WorldLoadingStage _loadingStage = WorldLoadingStage.None;
    private double _loadingStageElapsedSec;
    private bool _loadingFarRingFromCache;

    // Unified 2 m Full-Watershed Vulkan GPU Compute state (dedicated Watershed2m-GPU & StageB-GPU threads)
    private GpuWatershedCompute _gpuWatershed;
    private GpuStageBCompute _gpuStageB;
    private WatershedGpuBudget _watershedBudget;
    private readonly GodotClipmapUploader _clipmapUploader = new();
    private int _lastStageBL0X = int.MinValue;
    private int _lastStageBL0Z = int.MinValue;
    private UnifiedSubBasinDescriptor _activeSubBasin;

    private volatile bool _watershedReadyForRouting;
    private bool _cliSkipWatershed;
    private bool SkipWatershed => _cliSkipWatershed || (_showcase != null && _showcase.SkipWatershed);

    private volatile int _loadingL7Done;
    private volatile int _loadingL7Total;
    private const string RoutingLoadPhase = "Preparing the starting watershed";
    private long _lastGpuCanonicalMinute = long.MinValue;
    private Task<System.Action> _pendingWaterProjection;
    private ILiveWaterView _projectedWater;
    private Meter _projectionX, _projectionZ;
    private int _projectionStage, _installedWaterRevision;
    private double _lastGpuClipOriginX = double.NaN;
    private double _lastGpuClipOriginZ = double.NaN;
    private double _lastPushedStreamerOriginX = double.NaN;
    private double _lastPushedStreamerOriginZ = double.NaN;
    private Task _gpuInitTask;
    private bool _loadingCellsFromCache;
    private WeatherState _weather = WeatherState.Clear;
    private float _windPhase;
    private Dictionary<string, string> _args = new Dictionary<string, string>();

    public override void _Ready()
    {
        ParseArgs();
        _cliSkipWatershed = _args.ContainsKey("--skip-watershed");
        int watershedGpuPercent=10;
        if (_args.TryGetValue("--watershed-gpu-percent",out string target) &&
            (!int.TryParse(target,out watershedGpuPercent) || watershedGpuPercent is <1 or >100))
            throw new ArgumentException("--watershed-gpu-percent requires an integer from 1 to 100.");
        _watershedBudget=new WatershedGpuBudget { TimePercent=watershedGpuPercent };
        if (_args.ContainsKey("--profile-watershed"))
            RenderingServer.ViewportSetMeasureRenderTime(GetViewport().GetViewportRid(), true);
        WildernessAssets.DisablePlayAssets = _args.ContainsKey("--no-play-assets");
        if (_args.TryGetValue("--bake-play-assets", out string bakeOutDirArg))
        {
            string outDir = string.IsNullOrWhiteSpace(bakeOutDirArg) || bakeOutDirArg == "1"
                ? WildernessAssets.DefaultPlayAssetsDir
                : bakeOutDirArg;
            int exitCode = WildernessAssets.BakePlayAssets(outDir);
            _quitting = true;
            SetProcess(false);
            SetPhysicsProcess(false);
            SetProcessInput(false);
            SetProcessUnhandledInput(false);
            _hud.Free();
            _watershedOverlay.Free();
            _audio.Free();
            GetTree().Quit(exitCode);
            return;
        }
        if (_args.ContainsKey("--verify-gpu-watershed"))
        {
            int exitCode = RunVerifyGpuWatershedCli();
            _quitting = true;
            SetProcess(false);
            SetPhysicsProcess(false);
            SetProcessInput(false);
            SetProcessUnhandledInput(false);
            _hud.Free();
            _watershedOverlay.Free();
            _audio.Free();
            GetTree().Quit(exitCode);
            return;
        }
        if (_args.ContainsKey("--verify-gpu-stageb"))
        {
            int exitCode = RunVerifyGpuStageBCli();
            _quitting = true;
            SetProcess(false);
            SetPhysicsProcess(false);
            SetProcessInput(false);
            SetProcessUnhandledInput(false);
            _hud.Free();
            _watershedOverlay.Free();
            _audio.Free();
            GetTree().Quit(exitCode);
            return;
        }
        if (_args.ContainsKey("--snow-bench"))
        {
            _isSnowBench = true;
            _snowBench = new SnowBenchMode();
            _snowBench.Initialize(this, _args);
            if (_args.TryGetValue("--shot", out string benchShotPath))
            {
                _shotPath = benchShotPath;
                if (_args.TryGetValue("--shot-frames", out string benchFramesText)
                    && int.TryParse(benchFramesText, out int benchFrames))
                    _shotFrames = benchFrames;
            }
            if (_args.TryGetValue("--live-bridge", out string benchBridgeVal))
            {
                int port = int.TryParse(benchBridgeVal, out int parsedPort) && parsedPort > 1024 ? parsedPort : 19876;
                _liveBridge = new LiveDevBridge(this, port);
            }
            _prevProcessEndTicks = Stopwatch.GetTimestamp();
            _hasPrevProcessEnd = true;
            return;
        }

        if (_args.TryGetValue("--showcase-script", out string showcasePath))
            _showcase = ShowcaseDirector.LoadFromFile(showcasePath);

        BuildWorld();
        // Run the same FIFO terrain request while the main thread loads mesh
        // assets. Both launch paths join it before using the regional surface.
        var (startX, startZ) = _world.ProjectedPositionMeters;
        _world.Terrain.EnqueueStageAL9CoverageAround(startX, startZ);
        BuildTerrain3D();
        BuildEnvironment3D();
        BuildSurvivorAndCamera();
        BuildWeatherOverlay();
        BuildWaterToolBadge();
        BuildEnvControlPanel();
        SyncEnvSlidersFromState();

        _hud.Layer = 10;
        AddChild(_hud);
        _hud.Initialize(GetViewport().GetVisibleRect().Size);
        AddChild(_watershedOverlay);
        _watershedOverlay.Initialize(GetViewport().GetVisibleRect().Size);
        AddChild(_audio);

        if (_showcase != null)
        {
            _timeScale = _showcase.TimeScale;
            _yawRad = Mathf.DegToRad((float)_showcase.InitialKeyframe.YawDeg);
            _pitchRad = Mathf.DegToRad((float)Math.Clamp(_showcase.InitialKeyframe.PitchDeg, -85.0, 85.0));
            _survivor.Visible = false;
            _hud.Visible = false;
            if (_waterBadgePanel != null) _waterBadgePanel.Visible = false;
            if (_pauseBackdrop != null) _pauseBackdrop.Visible = false;
            _audio.SuppressSurvivorAudio = true;
            _cameraYawRig.Position = Vector3.Zero;
            _cameraYawRig.Rotation = Vector3.Zero;
            _cameraPitchRig.Position = Vector3.Zero;
            _cameraPitchRig.Rotation = Vector3.Zero;
            _camera.Position = Vector3.Zero;
            _camera.Rotation = Vector3.Zero;
            if (_showcase.LodBoost)
            {
                _streamer.SetRealTreesLodMeters(_showcase.RealTreesLodMeters);
                _streamer.SetPlantsGrassLodMeters(_showcase.PlantsGrassLodMeters);
                _streamer.SetSmallRocksLodMeters(216.0f);
                _streamer.SetWaterFxLodMeters(216.0f);
                _turbulenceParticles?.SetWaterFxLodDistanceMeters(216.0f);
                _dynamicWaterRenderer?.SetWaterFxLodDistanceMeters(216.0f);
            }
        }
        else
        {
            if (_args.TryGetValue("--scale", out string scaleText)
                && int.TryParse(scaleText, out int scaleIndex))
                ScaleTime(Math.Clamp(scaleIndex, 0, TimeScales.Length - 1) - _timeScaleIndex);
            if (_args.TryGetValue("--autowalk", out string presetText)
                && int.TryParse(presetText, out int presetIndex))
                _presetIndex = Math.Clamp(presetIndex, 0, PacePresets.Ordered.Length - 1);
            if (_args.TryGetValue("--yaw", out string yawText)
                && float.TryParse(yawText, out float yawDeg))
                _yawRad = Mathf.DegToRad(yawDeg);
        }

        _world.SetHeading(Fraction.Of(_yawRad));
        if (!_args.ContainsKey("--shot") && !_args.ContainsKey("--live-bridge") && _showcase == null)
            _recorder.Open();
        _lastRowWorldSeconds = Readout().ElapsedWorldSeconds;
        _lastOdometerM = Readout().OdometerMeters;

        if (_args.TryGetValue("--shot", out string shotPath))
        {
            _shotPath = shotPath;
            if (_args.TryGetValue("--shot-frames", out string framesText)
                && int.TryParse(framesText, out int frames))
                _shotFrames = frames;
        }
        if (_args.ContainsKey("--stats"))
            _hud.SetInspectorOpen(true);
        if (_args.TryGetValue("--pack-kg", out string packKgText)
            && double.TryParse(packKgText, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedPackKg)
            && double.IsFinite(parsedPackKg))
        {
            _customPackKg = Math.Clamp(parsedPackKg, 0.0, 60.0);
        }
        // Recent-world startup cache is ON by default; --recent-world is accepted as explicit opt-in,
        // --fresh-world regenerates cleanly and refreshes the cache, and --no-world-cache disables both reads and writes.
        bool noWorldCache = _args.ContainsKey("--no-world-cache");
        bool freshWorld = _args.ContainsKey("--fresh-world");
        _streamer.UseWorldStartupCache = !noWorldCache && !_args.ContainsKey("--profile-cache-dir");
        _streamer.ForceFreshWorldStartup = freshWorld;

        (Meter initPx, Meter initPz) = _world.ProjectedPositionMeters;
        bool skipIntro = (_args.ContainsKey("--live-bridge") || _args.ContainsKey("--shot") || _showcase != null)
            && !_args.ContainsKey("--profile-loading-screen");
        if (skipIntro)
        {
            var swBoot = Stopwatch.StartNew();
            _world.Terrain.EnsureStageAL9CoverageAround(initPx, initPz);
            GD.Print($"[Main] Boot StageA-L9: {swBoot.ElapsedMilliseconds} ms");
            swBoot.Restart();
            _world.Terrain.EnsureStageBActiveSubBasinAround(initPx, initPz, waitForEcohydrologyIdle: false);
            GD.Print($"[Main] Boot StageB: {swBoot.ElapsedMilliseconds} ms (published pages={_world.Terrain.LocalFluvialErosion.StageBCoverage.CachedL3ContainerCount})");
            swBoot.Restart();
            UpdateWorldEnvironment(forceSync: true);
            _streamer.UpdateStreaming(_world, LookForward3D(), _timeScale, immediateBootstrap: true);
            GD.Print($"[Main] Boot Streamer: {swBoot.ElapsedMilliseconds} ms");
            swBoot.Restart();
            if (_showcase == null)
                PlaceSurvivorAndCamera(0f, 0.0, moving: false);
            UpdateAtmosphere(Readout(), 0.0);
            InitializeDynamicWaterAt(initPx, initPz);
            GD.Print($"[Main] Boot DynamicWater: {swBoot.ElapsedMilliseconds} ms");
            swBoot.Restart();
            if (SkipWatershed)
            {
                GD.Print(_cliSkipWatershed
                    ? "[Main] Skipping GPU watershed initialization (--skip-watershed)."
                    : "[Showcase] Skipping GPU watershed initialization (skip_watershed=true).");
            }
            else
            {
                InitializeGpuWatershedAt(initPx, initPz);
                GD.Print($"[Main] Boot GpuWatershed: {swBoot.ElapsedMilliseconds} ms");
                _watershedReadyForRouting = true;
                _world.Terrain.EnqueueStageBNeighborhoodAround(initPx, initPz);
                PushGpuWatershedClipmapToStreamer(initPx.Meters().ToDisplayDouble(), initPz.Meters().ToDisplayDouble(), 1.0f, force: true);
            }
            if (_showcase != null)
            {
                _showcase.ResolveKeyframeHeights(SampleShowcaseSurfaceYMeters);
                PlaceShowcaseCamera(_showcase.EvaluateAtMotionTime(0.0), deltaSec: 0.0);
                UpdateAtmosphere(Readout(), 0.0);
                _showcaseRenderSw = Stopwatch.StartNew();
            }
            _world.StartAsyncWeatherWindWorker();
            if (_showcase == null)
                UpdateHud(Readout(), _paused, 0.0);
        }
        else
        {
            UpdateWorldEnvironment(useRawElevation: true);
            SetMouseLocked(false);
            _watershedOverlay.StartWorldLoading(_world.Terrain, initPx, initPz, "Generating watershed topology...", 0.04f);
            _watershedOverlay.RefreshCurrentMapSnapshot();
            BeginWatershedWorldLoad();
            UpdateAtmosphere(Readout(), 0.0);
            UpdateHud(Readout(), _paused, 0.0);
        }

        if (_args.TryGetValue("--live-bridge", out string bridgeVal))
        {
            int port = int.TryParse(bridgeVal, out int parsedPort) && parsedPort > 1024 ? parsedPort : 19876;
            _liveBridge = new LiveDevBridge(this, port);
        }

        _prevProcessEndTicks = Stopwatch.GetTimestamp();
        _hasPrevProcessEnd = true;
    }

    private void InitializeDynamicWaterAt(Meter px, Meter pz)
    {
        _streamer.FlushPendingDynamicWaterObstacles(_world.Terrain.DynamicWater);
        _world.Terrain.DynamicWater.UpdateFocus(px, pz);
        _dynamicWaterRenderer.Sync(
            _world.Terrain.DynamicWater,
            _streamer.OriginXMeters,
            _streamer.OriginZMeters,
            px.Meters().ToDisplayDouble(),
            pz.Meters().ToDisplayDouble(),
            _world.Terrain);
        _turbulenceParticles.UpdateParticles(
            _world.Terrain.DynamicWater,
            _streamer.OriginXMeters,
            _streamer.OriginZMeters,
            px.Meters().ToDisplayDouble(),
            _world.Terrain.ElevationAt(px, pz).Meters().ToDisplayDouble(),
            pz.Meters().ToDisplayDouble(),
            0.05f);
    }

    private void BeginWatershedWorldLoad()
    {
        MarkPressedHotkeysAsDown();
        _postIntroInputGuardSec = 0.25;
        SetMouseLocked(false);
        _dragLooking = false;

        _loadingStage = WorldLoadingStage.DiscoverWatershed;
        _loadingStageElapsedSec = 0.0;
        _watershedOverlay.SetLoadingProgress(0.04f, "Generating watershed topology...");
    }

    private void StepWatershedWorldLoad(double delta)
    {
        switch (_loadingStage)
        {
            case WorldLoadingStage.DiscoverWatershed:
            {
                (Meter startPx, Meter startPz) = _world.ProjectedPositionMeters;
                _world.Terrain.EnsureStageAL9CoverageAround(startPx, startPz);
                _world.Terrain.EnsureStageBActiveSubBasinAround(startPx, startPz, waitForEcohydrologyIdle: false);
                UpdateWorldEnvironment();
                _streamer.Stage1DiscoverWatershed(_world);
                _watershedOverlay.RefreshCurrentMapSnapshot();
                _streamer.Stage2StartFarRingAsync(_world.Terrain, out _loadingFarRingFromCache);
                _loadingStage = WorldLoadingStage.BuildFarRing;
                _loadingStageElapsedSec = 0.0;
                _watershedOverlay.SetLoadingProgress(
                    0.12f,
                    _loadingFarRingFromCache ? "Loading cached horizon..." : "Generating distant mountain horizon...");
                break;
            }

            case WorldLoadingStage.BuildFarRing:
                _loadingStageElapsedSec += Math.Max(0.0, delta);
                if (_streamer.TryCompleteStagedFarRing())
                {
                    _watershedOverlay.SetLoadingProgress(0.28f, "Preparing terrain, forests & creeks...");
                    _loadingStage = WorldLoadingStage.StartCells;
                    _loadingStageElapsedSec = 0.0;
                }
                else
                {
                    float animP = 0.12f + 0.15f * (1f - MathF.Exp(-(float)_loadingStageElapsedSec * 0.85f));
                    _watershedOverlay.SetLoadingProgress(
                        animP,
                        _loadingFarRingFromCache ? "Loading cached horizon..." : "Generating distant mountain horizon...");
                }
                break;

            case WorldLoadingStage.StartCells:
            {
                _streamer.Stage3StartCells(_world, LookForward3D(), _timeScale,
                    out int totalCells, out _loadingCellsFromCache);
                string startVerb = _loadingCellsFromCache ? "Loading cached cells" : "Building terrain, forests & creeks";
                _watershedOverlay.SetLoadingProgress(0.28f,
                    string.Create(CultureInfo.InvariantCulture, $"{startVerb} (0 / {totalCells} cells)..."));
                _loadingStage = WorldLoadingStage.BuildCells;
                break;
            }

            case WorldLoadingStage.BuildCells:
            {
                bool done = _streamer.Stage3StepCells(_world, out int uploaded, out int total);
                float frac = total > 0 ? (float)uploaded / total : 1f;
                float p = 0.28f + 0.60f * frac;
                if (done)
                {
                    _watershedOverlay.SetLoadingProgress(0.88f, "Initializing dynamic creeks & snowpack...");
                    _loadingStage = WorldLoadingStage.InitializeDynamicWater;
                }
                else
                {
                    string stepVerb = _loadingCellsFromCache ? "Loading cached cells" : "Building terrain, forests & creeks";
                    _watershedOverlay.SetLoadingProgress(p,
                        string.Create(CultureInfo.InvariantCulture, $"{stepVerb} ({uploaded} / {total} cells)..."));
                }
                break;
            }

            case WorldLoadingStage.InitializeDynamicWater:
            {
                (Meter px, Meter pz) = _world.ProjectedPositionMeters;
                InitializeDynamicWaterAt(px, pz);
                if (SkipWatershed)
                {
                    GD.Print(_cliSkipWatershed
                        ? "[Main] Skipping GPU watershed initialization (--skip-watershed)."
                        : "[Showcase] Skipping GPU watershed initialization (skip_watershed=true).");
                    _watershedOverlay.SetLoadingProgress(0.96f, "Placing survivor & atmosphere...");
                    _loadingStage = WorldLoadingStage.FinalizeAndEnter;
                }
                else
                {
                    _loadingL7Done = 0;
                    _loadingL7Total = 0;
                    _watershedOverlay.SetLoadingProgress(0.88f, RoutingLoadPhase + "...");
                    _loadingStage = WorldLoadingStage.InitializeGpuWatershed;
                    _loadingStageElapsedSec = 0.0;
                    _gpuInitTask = Task.Run(() => InitializeGpuWatershedAt(px, pz));
                }
                break;
            }

            case WorldLoadingStage.InitializeGpuWatershed:
            {
                _loadingStageElapsedSec += Math.Max(0.0, delta);
                if (_gpuInitTask == null || _gpuInitTask.IsCompleted)
                {
                    if (_gpuInitTask != null)
                    {
                        _gpuInitTask.GetAwaiter().GetResult();
                        _gpuInitTask = null;
                    }
                    if (_args.ContainsKey("--profile-watershed"))
                        GD.Print($"[Main] Boot GpuWatershed: {Math.Round(_loadingStageElapsedSec * 1000)} ms (staged)");
                    _watershedReadyForRouting = true;
                    (Meter gpx, Meter gpz) = _world.ProjectedPositionMeters;
                    _world.Terrain.EnqueueStageBNeighborhoodAround(gpx, gpz);
                    PushGpuWatershedClipmapToStreamer(gpx.Meters().ToDisplayDouble(), gpz.Meters().ToDisplayDouble(), 1.0f, force: true);
                    _watershedOverlay.SetLoadingProgress(0.96f, "Placing survivor & atmosphere...");
                    _loadingStage = WorldLoadingStage.FinalizeAndEnter;
                }
                else
                {
                    int done = _loadingL7Done;
                    int total = _loadingL7Total;
                    string phase = RoutingLoadPhase;
                    float frac = total > 0 ? Math.Clamp((float)done / total, 0f, 1f) : (1f - MathF.Exp(-(float)_loadingStageElapsedSec * 0.55f));
                    float animP = 0.88f + 0.07f * frac;
                    string statusText = total > 0
                        ? string.Create(CultureInfo.InvariantCulture, $"{phase} ({done} / {total} watersheds)...")
                        : $"{phase}...";
                    _watershedOverlay.SetLoadingProgress(animP, statusText);
                }
                break;
            }

            case WorldLoadingStage.FinalizeAndEnter:
            {
                PlaceSurvivorAndCamera(0f, 0.0, moving: false);
                WorldReadout r = Readout();
                UpdateAtmosphere(r, 0.0);
                UpdateHud(r, _paused, 0.0);
                MarkPressedHotkeysAsDown();
                _postIntroInputGuardSec = 0.25;
                _loadingStage = WorldLoadingStage.None;
                _world.StartAsyncWeatherWindWorker();
                _watershedOverlay.SetLoadingProgress(1.0f, "Placing survivor & atmosphere...");
                _watershedOverlay.DismissIntro();
                break;
            }
        }
    }

    public override void _Input(InputEvent @event)
    {
        if (_quitting || _showcase != null || _liveBridge?.VisualLeaseActive == true || _liveBridge?.VisualFreezePending == true)
            return;

        if (_isSnowBench)
        {
            _snowBench.HandleInput(@event);
            return;
        }

        if (_watershedOverlay.IsIntroActive)
            return;

        if (_watershedOverlay.IsGameplayMapOpen)
        {
            if (@event is InputEventMouseButton || @event is InputEventMouseMotion)
                GetViewport().SetInputAsHandled();
            return;
        }

        if (_noteDialogOpen || _hud.NoteDialogOpen || _noteCaptureInProgress)
            return;

        if (_pauseMenuOpen)
        {
            if (@event is InputEventMouseButton pm && !pm.Pressed)
            {
                _dragLooking = false;
                _waterBrushHeld = false;
            }
            return;
        }

        Vector2 viewSize = GetViewport().GetVisibleRect().Size;
        float sceneRightEdge = viewSize.X - HudPanelWidthPx;

        if (@event is InputEventMouseButton mb)
        {
            if (!mb.Pressed)
            {
                _dragLooking = false;
                _waterBrushHeld = false;
            }
            bool inScene = mb.Position.X < sceneRightEdge;
            if (mb.ButtonIndex == MouseButton.Left)
            {
                if (_waterTool != DynamicWaterTool.Off)
                {
                    if (mb.Pressed && inScene && !_hud.InspectorOpen && !_localTerrainWait.IsRunning && _localTerrainError == null)
                    {
                        Vector2 aimPos = _mouseLocked
                            ? new Vector2(sceneRightEdge * 0.5f, viewSize.Y * 0.5f)
                            : mb.Position;
                        _waterBrushHeld = true;
                        _waterBrushCooldownSec = 0.07;
                        ApplyWaterToolAtScreenPos(aimPos, singleClick: true);
                    }
                    else if (!mb.Pressed)
                    {
                        _waterBrushHeld = false;
                    }
                    return;
                }

                if (mb.Pressed && inScene && !_hud.InspectorOpen)
                {
                    _dragLooking = true;
                    _lastMousePos = mb.Position;
                    if (!_mouseLocked)
                    {
                        SetMouseLocked(true);
                        ShowNotice("mouse look on (Esc for menu)");
                    }
                }
                else if (!mb.Pressed)
                {
                    _dragLooking = false;
                }
            }
            else if (mb.ButtonIndex == MouseButton.Right)
            {
                _dragLooking = mb.Pressed && inScene && !_hud.InspectorOpen;
                _lastMousePos = mb.Position;
            }
            else if (mb.ButtonIndex == MouseButton.WheelUp && mb.Pressed)
            {
                ScaleTime(1);
            }
            else if (mb.ButtonIndex == MouseButton.WheelDown && mb.Pressed)
            {
                ScaleTime(-1);
            }
        }
        else if (@event is InputEventMouseMotion mm)
        {
            if (_ignoringWarp)
            {
                if ((mm.Position.DistanceTo(_warpTarget) < 48f && mm.Position.DistanceTo(_preWarpPos) > 48f)
                    || mm.Position.DistanceTo(_warpTarget) < 16f)
                {
                    _ignoringWarp = false;
                    _lastMousePos = mm.Position;
                    return;
                }
                if (Time.GetTicksUsec() > _warpIgnoreUntilUsec)
                {
                    _ignoringWarp = false;
                    _lastMousePos = mm.Position;
                }
            }

            if ((_mouseLocked || _dragLooking) && !IsAnyEnvSliderDragging())
            {
                Vector2 delta = _lastMousePos.HasValue
                    ? mm.Position - _lastMousePos.Value
                    : mm.Relative;
                if (delta.LengthSquared() < 1e-6f && !_lastMousePos.HasValue)
                    delta = mm.Relative;

                if (_mouseLocked && delta.Length() > 110f)
                {
                    _lastMousePos = mm.Position;
                    return;
                }
                _lastMousePos = mm.Position;

                float dx = Mathf.Clamp(delta.X, -60f, 60f);
                float dy = Mathf.Clamp(delta.Y, -60f, 60f);
                _yawRad -= dx * MouseSensitivityRadPerPx;
                _pitchRad = Mathf.Clamp(
                    _pitchRad - dy * MouseSensitivityRadPerPx,
                    Mathf.DegToRad(CameraMinPitchDeg),
                    Mathf.DegToRad(CameraMaxPitchDeg));
                _world.SetHeading(Fraction.Of(_yawRad));

                // In ConfinedHidden mode (which works reliably on Windows Precision Touchpads
                // where Captured raw-HID input can drop motion), recenter cursor near edges.
                if (_mouseLocked && !_ignoringWarp && sceneRightEdge > 160f && viewSize.Y > 160f)
                {
                    if (mm.Position.X < 70f || mm.Position.X > sceneRightEdge - 70f
                        || mm.Position.Y < 70f || mm.Position.Y > viewSize.Y - 70f)
                    {
                        Vector2 center = new Vector2(sceneRightEdge * 0.5f, viewSize.Y * 0.5f);
                        _preWarpPos = mm.Position;
                        _warpTarget = center;
                        _ignoringWarp = true;
                        _warpIgnoreUntilUsec = Time.GetTicksUsec() + 60_000UL;
                        GetViewport().WarpMouse(center);
                    }
                }
            }
            else
            {
                _lastMousePos = mm.Position;
            }
        }
    }

    public override void _Process(double delta)
    {
        if (_quitting)
            return;

        if (_liveBridge?.VisualLeaseActive == true)
        {
            // Keep the rendered publication fixed, including cell uploads and camera collision.
            // Draws and localhost capture requests continue without stepping the world.
            _liveBridge.DrainOnMainThread();
            _hasPrevProcessEnd = false;
            return;
        }

        if (_isSnowBench)
        {
            _snowBench.Tick(delta);
            _liveBridge?.DrainOnMainThread();
            if (_shotPath.Length > 0 && ++_shotFrame >= _shotFrames)
                SaveShotAndQuit();
            _prevProcessEndTicks = Stopwatch.GetTimestamp();
            _hasPrevProcessEnd = true;
            return;
        }

        long processStartTicks = Stopwatch.GetTimestamp();
        double renderAndEngineMs = _hasPrevProcessEnd
            ? GodotMath.TicksToMs(processStartTicks - _prevProcessEndTicks)
            : 0.0;

        if (_seasonJumpTask != null)
        {
            if (_seasonJumpTask.IsCompleted)
            {
                _seasonJumpTask.GetAwaiter().GetResult();
                _seasonJumpTask = null;
                if (_seasonJumpSw != null)
                {
                    _seasonJumpSw.Stop();
                    _lastMonthJumpMs = _seasonJumpSw.Elapsed.TotalMilliseconds;
                }
                ResetLightningVisualAndAudioState();
                UpdateWorldEnvironment(forceSync: true);
                SyncSeasonalFoliageUniforms(useRawElevation: false);
                SyncSnowpackLutToStreamer(forceImmediate: true);
                (Meter syncPx, Meter syncPz) = _world.ProjectedPositionMeters;
                _world.Terrain.DynamicWater.UpdateFocus(syncPx, syncPz);
                _dynamicWaterRenderer.Sync(
                    _world.Terrain.DynamicWater,
                    _streamer.OriginXMeters,
                    _streamer.OriginZMeters,
                    syncPx.Meters().ToDisplayDouble(),
                    syncPz.Meters().ToDisplayDouble(),
                    _world.Terrain);
                PushGpuWatershedClipmapToStreamer(syncPx.Meters().ToDisplayDouble(), syncPz.Meters().ToDisplayDouble(), 1.0f, force: true);
                WorldReadout syncReadout = Readout();
                UpdateAtmosphere(syncReadout, 0.0);
                _streamer.UpdateStreaming(_world, LookForward3D(), _timeScale);
                _streamer.FlushPendingDynamicWaterObstacles(_world.Terrain.DynamicWater);
                SetPauseMenuInteractable(true);
                _hasStagedMonthChange = false;
                _hasStagedTimeChange = false;
                _hasStagedWeatherChange = false;
                SyncEnvSlidersFromState();
                if (_seasonJumpCloseMenuOnDone && _pauseMenuOpen)
                {
                    _seasonJumpCloseMenuOnDone = false;
                    ClosePauseMenu(lockMouse: true);
                }
                _envSyncGraceFrames = 1;
                UpdateHud(syncReadout, _paused || _pauseMenuOpen, 0.0);
                ShowNotice($"season: {_world.Weather.FormatDateTimeLabel()}");
            }
            if (_seasonJumpTask != null)
            {
                if (_noticeTimerSec > 0.0)
                {
                    _noticeTimerSec -= delta;
                    if (_noticeTimerSec <= 0.0) _notice = "";
                }
                UpdateEnvControlPanelVisibility();
                UpdatePauseMenuStatusText();
                UpdateWaterToolBadge();
                _liveBridge?.DrainOnMainThread();
                _prevProcessEndTicks = Stopwatch.GetTimestamp();
                _hasPrevProcessEnd = true;
                return;
            }
        }

        if (_watershedOverlay.IsIntroActive)
        {
            UpdateEnvControlPanelVisibility();
            StepWatershedWorldLoad(delta);
            _liveBridge?.DrainOnMainThread();
            _prevProcessEndTicks = Stopwatch.GetTimestamp();
            _hasPrevProcessEnd = true;
            return;
        }

        if (_postIntroInputGuardSec > 0.0)
            _postIntroInputGuardSec = Math.Max(0.0, _postIntroInputGuardSec - Math.Min(delta, 0.05));

        if (_noticeTimerSec > 0.0)
        {
            _noticeTimerSec -= delta;
            if (_noticeTimerSec <= 0.0) _notice = "";
        }

        bool isShowcase = _showcase != null;
        ShowcasePose showcasePose = default;
        ShowcasePreviewFrame dueShowcasePreview = null;
        bool simPaused;
        double elapsedWorldSec;
        bool noteBlocking = false;
        bool mapOpen = false;

        if (isShowcase)
        {
            showcasePose = _showcase.StepFrame(
                delta,
                _showcaseCaptureInFlight,
                _dueShowcaseLightning,
                out dueShowcasePreview,
                out double showcaseSimAdvanceSec,
                out bool showcaseQuit);
            if (showcaseQuit)
            {
                double wallSec = _showcaseRenderSw != null ? _showcaseRenderSw.Elapsed.TotalSeconds : 0.0;
                int frames = _showcase.RenderedFrames;
                double fps = wallSec > 1e-4 ? frames / wallSec : 0.0;
                string steadyInfo = "";
                if (_showcaseSteadySw != null && frames > _showcaseSteadyStartFrame)
                {
                    double steadySec = _showcaseSteadySw.Elapsed.TotalSeconds;
                    int steadyFrames = frames - _showcaseSteadyStartFrame;
                    double steadyFps = steadySec > 1e-4 ? steadyFrames / steadySec : 0.0;
                    steadyInfo = string.Create(CultureInfo.InvariantCulture,
                        $", steady({steadyFrames}f)={steadyFps:F2} fps");
                }
                GD.Print(string.Create(CultureInfo.InvariantCulture,
                    $"[Showcase] Finished {frames} frames in {wallSec:F2}s ({fps:F2} fps{steadyInfo}). Quitting cleanly."));
                QuitSim();
                return;
            }
            if (_showcaseSteadySw == null && _showcase.RenderedFrames >= 15)
            {
                _showcaseSteadyStartFrame = _showcase.RenderedFrames;
                _showcaseSteadySw = Stopwatch.StartNew();
            }

            _world.State.PositionXMeters = Meter.Create(showcasePose.X);
            _world.State.PositionZMeters = Meter.Create(showcasePose.Z);
            _yawRad = Mathf.DegToRad((float)showcasePose.YawDeg);
            _pitchRad = Mathf.DegToRad((float)showcasePose.PitchDeg);
            _world.SetHeading(Fraction.Of(_yawRad));
            _world.SetIdle(LoadKg.Zero, LoadKg.Zero);
            _survivor.Visible = false;
            _hud.Visible = false;
            if (_waterBadgePanel != null) _waterBadgePanel.Visible = false;
            if (_pauseBackdrop != null) _pauseBackdrop.Visible = false;

            simPaused = false;
            elapsedWorldSec = showcaseSimAdvanceSec;
        }
        else if (_liveBridge?.VisualFreezePending == true)
        {
            // Finish existing asynchronous terrain and water uploads before taking the snapshot.
            simPaused = true;
            elapsedWorldSec = 0.0;
        }
        else
        {
            bool ctrlHeld = Input.IsKeyPressed(Key.Ctrl);
            mapOpen = _watershedOverlay.IsGameplayMapOpen;
            noteBlocking = _noteDialogOpen || _hud.NoteDialogOpen || _noteCaptureInProgress;
            if (!noteBlocking && !mapOpen && JustPressed(Key.Escape))
            {
                if (_pauseMenuOpen)
                    ClosePauseMenu(lockMouse: true);
                else
                    OpenPauseMenu();
            }
            bool menuBlocking = _pauseMenuOpen || _envSyncGraceFrames > 0;
            if (!noteBlocking && !mapOpen && !_pauseMenuOpen)
            {
                bool f9Pressed = JustPressed(Key.F9);
                bool sPressed = JustPressed(Key.S);
                if (f9Pressed || (ctrlHeld && sPressed))
                {
                    BeginCaptureNoteAsync();
                    noteBlocking = true;
                }
            }

            bool autowalk = _args.ContainsKey("--autowalk");
            bool terrainReady = !menuBlocking && !noteBlocking && CheckLocalTerrain();
            if (!noteBlocking && !_pauseMenuOpen && ((terrainReady && _remainingGameplayTime == Second.Zero) || mapOpen))
            {
                if (autowalk && !mapOpen)
                {
                    ApplyMovementVector(0f, 1f);
                }
                else
                {
                    ReadControls(delta);
                }
            }

            simPaused = _paused || !terrainReady;
            elapsedWorldSec = simPaused ? 0.0 : Math.Min(delta, MaxFrameSec) * _timeScale;
        }

        long tWorld0 = Stopwatch.GetTimestamp();
        if (!simPaused && elapsedWorldSec > 0.0)
        {
            if (isShowcase && elapsedWorldSec > 600.0)
            {
                double nextHour = _world.Weather.HourOfDay.Hours().ToDisplayDouble() + elapsedWorldSec / 3600.0;
                AdvanceToHourOfDay(nextHour);
            }
            else if (isShowcase)
            {
                _world.Advance(Second.Create(elapsedWorldSec));
            }
            else
            {
                // Do not read a second batch of controls or add loading time
                // when finishing an already accepted frame.
                Second request = _remainingGameplayTime > Second.Zero
                    ? _remainingGameplayTime : Second.Create(elapsedWorldSec);
                if (!_world.Advance(request, out _remainingGameplayTime))
                {
                    BeginLocalTerrainWait();
                    simPaused = _remainingGameplayTime == request;
                }
                else EndLocalTerrainWait();
            }
        }
        double worldAdvanceMs = GodotMath.TicksToMs(Stopwatch.GetTimestamp() - tWorld0);

        long tEnv0 = Stopwatch.GetTimestamp();
        UpdateWorldEnvironment(forceSync: isShowcase && elapsedWorldSec > 600.0);
        double envMs = GodotMath.TicksToMs(Stopwatch.GetTimestamp() - tEnv0);

        if (!isShowcase && !noteBlocking && !mapOpen && !_pauseMenuOpen && _waterBrushHeld
            && !_localTerrainWait.IsRunning && _localTerrainError == null
            && (_waterTool == DynamicWaterTool.DigBed || _waterTool == DynamicWaterTool.RaiseBerm))
        {
            _waterBrushCooldownSec -= delta;
            if (_waterBrushCooldownSec <= 0.0)
            {
                _waterBrushCooldownSec = 0.065;
                Vector2 viewSize = GetViewport().GetVisibleRect().Size;
                float sceneRightEdge = viewSize.X - HudPanelWidthPx;
                Vector2 aimPos = _mouseLocked
                    ? new Vector2(sceneRightEdge * 0.5f, viewSize.Y * 0.5f)
                    : GetViewport().GetMousePosition();
                ApplyWaterToolAtScreenPos(aimPos, singleClick: false);
            }
        }

        long tReadout0 = Stopwatch.GetTimestamp();
        WorldReadout readout = Readout();
        double readoutMs = GodotMath.TicksToMs(Stopwatch.GetTimestamp() - tReadout0);

        long tStreamer0 = Stopwatch.GetTimestamp();
        _streamer.UpdateStreaming(_world, LookForward3D(), _timeScale);
        double streamerMs = GodotMath.TicksToMs(Stopwatch.GetTimestamp() - tStreamer0);

        (Meter dynPx, Meter dynPz) = _world.ProjectedPositionMeters;
        double dynWx = dynPx.Meters().ToDisplayDouble();
        double dynWz = dynPz.Meters().ToDisplayDouble();
        Meter dynElevM = _world.Terrain.ElevationAt(dynPx, dynPz);
        double dynWy = dynElevM.Meters().ToDisplayDouble();
        DynamicWaterField dynamicWater = _world.Terrain.DynamicWater;

        _dynamicWaterRenderer?.RebaseOrigin(_streamer.OriginXMeters, _streamer.OriginZMeters);
        _turbulenceParticles?.RebaseOrigin(_streamer.OriginXMeters, _streamer.OriginZMeters, dynWx, dynWy, dynWz);

        double particlesMs = 0.0;
        double lightningPollMs = 0.0;
        TickGpuWatershed(dynPx, dynPz, simPaused);
        long tFocus0 = Stopwatch.GetTimestamp();
        _streamer.FlushPendingDynamicWaterObstacles(dynamicWater);
        UpdateWaterProjection(dynamicWater,dynPx,dynPz);
        double dynFocusMs = GodotMath.TicksToMs(Stopwatch.GetTimestamp() - tFocus0);

        if (!simPaused)
        {
            long tParticles0 = Stopwatch.GetTimestamp();
            _cachedSnowMeltForParticles = CurrentSnowMeltFrac();
            _turbulenceParticles.UpdateParticles(
                dynamicWater,
                _streamer.OriginXMeters,
                _streamer.OriginZMeters,
                dynWx,
                dynWy,
                dynWz,
                (float)Math.Min(delta, 0.05),
                _sampleSnowSurfaceYDelegate ??= SampleSolidSnowSurfaceYMetersFast);
            particlesMs = GodotMath.TicksToMs(Stopwatch.GetTimestamp() - tParticles0);
        }

        long tDirtyBed0 = Stopwatch.GetTimestamp();
        dynamicWater.GetAndClearDirtyBedCells(_dirtyBedCells);
        _streamer.AppendWatershedBedChanges(_gpuWatershed, _dirtyBedCells);
        _lastDirtyBedCellCount = _dirtyBedCells.Count;
        if (_dirtyBedCells.Count > 0 || _streamer.HasPendingDirtyBedCells)
            _streamer.RebuildDirtyBedCells(_world, _dirtyBedCells);
        double dirtyBedMs = GodotMath.TicksToMs(Stopwatch.GetTimestamp() - tDirtyBed0);

        long tDynRender0 = Stopwatch.GetTimestamp();
        _dynamicWaterRenderer.Sync(
            dynamicWater,
            _streamer.OriginXMeters,
            _streamer.OriginZMeters,
            dynWx,
            dynWz,
            _world.Terrain);
        double dynRenderSyncMs = GodotMath.TicksToMs(Stopwatch.GetTimestamp() - tDynRender0);

        if (isShowcase && _dueShowcaseLightning.Count > 0)
        {
            for (int li = 0; li < _dueShowcaseLightning.Count; li++)
            {
                ShowcaseLightningEvent lev = _dueShowcaseLightning[li];
                BridgeTriggerLightning(
                    hasX: true, x: showcasePose.X + lev.DxM,
                    hasZ: true, z: showcasePose.Z + lev.DzM,
                    hasPeakKa: lev.PeakKa.HasValue, peakKa: lev.PeakKa ?? 0.0,
                    holdSec: (float)(lev.HoldSec ?? 0.0));
            }
            _dueShowcaseLightning.Clear();
        }

        if (!simPaused)
        {
            long tLight0 = Stopwatch.GetTimestamp();
            PollAndProcessLiveLightning(dynPx, dynPz);
            TickPendingLightningCellRefreshes(delta);
            lightningPollMs = GodotMath.TicksToMs(Stopwatch.GetTimestamp() - tLight0);
        }
        _lightningVisuals?.UpdateBolts(simPaused ? 0.0 : delta, _streamer.OriginXMeters, _streamer.OriginZMeters);

        float movedM = (float)Math.Max(0.0, readout.OdometerMeters - _lastOdometerM);
        _lastOdometerM = readout.OdometerMeters;
        bool moving = !isShowcase && _world.Moves && _world.CreditedSpeedMps > SpeedMps.Zero && !simPaused;

        long tCam0 = Stopwatch.GetTimestamp();
        if (isShowcase)
            PlaceShowcaseCamera(in showcasePose, delta);
        else
            PlaceSurvivorAndCamera(movedM, delta, moving);
        double cameraMs = GodotMath.TicksToMs(Stopwatch.GetTimestamp() - tCam0);

        long tAtmo0 = Stopwatch.GetTimestamp();
        UpdateAtmosphere(readout, simPaused ? 0.0 : delta);
        double atmoMs = GodotMath.TicksToMs(Stopwatch.GetTimestamp() - tAtmo0);

        TickBackgroundStageBCoverage(dynPx, dynPz);

        double hudMs = 0.0;
        if (!isShowcase)
        {
            UpdateWaterToolBadge();
            UpdateEnvControlPanelVisibility();
            UpdatePauseMenuStatusText();
            if (!_pauseMenuOpen)
                SyncEnvSlidersFromState();
            if (_envSyncGraceFrames > 0)
                _envSyncGraceFrames--;
            if (_watershedOverlay.IsGameplayMapOpen)
                _watershedOverlay.UpdateGameplayMap(_world.Terrain, dynPx, dynPz);

            if (readout.ElapsedWorldSeconds - _lastRowWorldSeconds >= RowWorldSeconds)
            {
                _lastRowWorldSeconds = readout.ElapsedWorldSeconds;
                _recorder.Row(readout);
            }
            if (!noteBlocking && !mapOpen && _recorder.Opened && JustPressed(Key.L))
            {
                _recorder.WriteNow(readout);
                ShowNotice("wrote session log row");
            }

            bool shownPaused = _noteCaptureInProgress ? _pausedBeforeNote : simPaused;
            long tHud0 = Stopwatch.GetTimestamp();
            UpdateHud(readout, shownPaused, delta);
            hudMs = GodotMath.TicksToMs(Stopwatch.GetTimestamp() - tHud0);
        }

        long tAudio0 = Stopwatch.GetTimestamp();
        PrecipitationDynamicsSample audioPrecip = _world.CurrentPrecipitation;
        double audioPrecipMmH = audioPrecip.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble();
        double audioRainFrac = 1.0 - Math.Clamp(audioPrecip.SnowFractionFrac.ToDisplayDouble(), 0.0, 1.0);
        float audioLocalWetness = (float)Math.Clamp(_world.Terrain.WaterAt(dynPx, dynPz).WetnessFrac.ToDisplayDouble(), 0.0, 1.0);
        _audio.UpdateAudio(
            readout, _weather, _windPhase, _timeScale, simPaused, delta,
            SampleNearbyStreamAudioGain(), audioPrecipMmH, audioRainFrac, audioLocalWetness);
        double audioMs = GodotMath.TicksToMs(Stopwatch.GetTimestamp() - tAudio0);

        double processMs = GodotMath.TicksToMs(Stopwatch.GetTimestamp() - processStartTicks);
        var perfSample = new FramePerfMetrics
        {
            FrameMs = renderAndEngineMs + processMs,
            ProcessMs = processMs,
            RenderAndEngineMs = renderAndEngineMs,
            EnvMs = envMs,
            WorldAdvanceMs = worldAdvanceMs,
            ReadoutMs = readoutMs,
            StreamerMs = streamerMs,
            DynFocusMs = dynFocusMs,
            ParticlesMs = particlesMs,
            LightningPollMs = lightningPollMs,
            DirtyBedMs = dirtyBedMs,
            CameraMs = cameraMs,
            DynRenderSyncMs = dynRenderSyncMs,
            TerrainGridMs = _dynamicWaterRenderer.LastTerrainGridMs,
            MeshRebuildMs = _dynamicWaterRenderer.LastMeshRebuildMs,
            SurfaceTexMs = _dynamicWaterRenderer.LastSurfaceTexMs,
            MaskTexMs = _dynamicWaterRenderer.LastMaskTexMs,
            ObstaclesMs = _dynamicWaterRenderer.LastObstaclesMs,
            AtmoMs = atmoMs,
            HudMs = hudMs,
            AudioMs = audioMs,
            DrawCalls = Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame),
            Primitives = Performance.GetMonitor(Performance.Monitor.RenderTotalPrimitivesInFrame),
            RenderObjects = Performance.GetMonitor(Performance.Monitor.RenderTotalObjectsInFrame),
        };
        if (_args.ContainsKey("--profile-watershed"))
        {
            var viewport = GetViewport().GetViewportRid();
            perfSample.ViewportGpuMs = RenderingServer.ViewportGetMeasuredRenderTimeGpu(viewport);
            perfSample.ViewportCpuMs = RenderingServer.ViewportGetMeasuredRenderTimeCpu(viewport);
        }
        if (!SkipWatershed)
            _watershedBudget.ReportFrame(perfSample.FrameMs,1000.0/(Engine.MaxFps>0 ? Engine.MaxFps : 60));
        RecordPerfSample(perfSample);

        _liveBridge?.DrainOnMainThread();

        if (dueShowcasePreview != null)
            CaptureShowcasePreviewAsync(dueShowcasePreview.Path);

        if (_shotPath.Length > 0 && ++_shotFrame >= _shotFrames)
            SaveShotAndQuit();

        _prevProcessEndTicks = Stopwatch.GetTimestamp();
        _hasPrevProcessEnd = true;
    }

    public override void _Notification(int what)
    {
        if (what == NotificationApplicationFocusOut)
        {
            SetMouseLocked(false);
            _dragLooking = false;
            _waterBrushHeld = false;
            _envMonthDragging = false;
            _envTimeDragging = false;
            _envWeatherDragging = false;
            _lodRealTreesDragging = false;
            _lodBouldersDragging = false;
            _lodSmallRocksDragging = false;
            _lodPlantsGrassDragging = false;
            _lodWaterFxDragging = false;
            ReleaseEnvSliderFocus();
        }
        else if (what == NotificationWMCloseRequest)
        {
            QuitSim();
        }
    }

    private float _meshErrorPixels = 1f;

    private long _profileRoutingResume;
    internal bool BridgeProfileRoutingGap(int seconds)
    {
        if (!_args.ContainsKey("--profile-watershed") || !_watershedReadyForRouting || seconds is < 0 or > 120)
            return false;
        System.Threading.Interlocked.Exchange(ref _profileRoutingResume,
            seconds == 0 ? 0 : Stopwatch.GetTimestamp() + Stopwatch.Frequency * seconds);
        return true;
    }

    private void ProfileRoutingMinute(UnifiedSubBasinId id, int n, int total, TimeSpan elapsed)
    {
        GD.Print($"[Routing] {id} minute {n}/{total} wall={elapsed.TotalMilliseconds:F1} ms yield={_gpuWatershed?.LastRoutingWait.TotalMilliseconds:F1} ms paced={_gpuWatershed?.LastPacedSubmissions}");
        if (n >= total || Stopwatch.GetTimestamp() >= System.Threading.Interlocked.Read(ref _profileRoutingResume))
            return;
        GD.Print("[Routing] profile gap started");
        while (!_quitting && Stopwatch.GetTimestamp() < System.Threading.Interlocked.Read(ref _profileRoutingResume))
            System.Threading.Thread.Sleep(10);
        GD.Print("[Routing] profile gap ended");
    }

    internal bool BridgeProfileRender(string omit)
    {
        if (!_args.ContainsKey("--profile-watershed") || _isSnowBench || !_watershedReadyForRouting
            || omit is not ("none" or "trees" or "rocks" or "plants" or "debris" or "ground" or "water" or "props" or "horizon"))
            return false;
        _streamer.ProfileRenderGroup(omit);
        _dynamicWaterRenderer.Visible = omit != "water";
        GD.Print($"[RenderProfile] omit={omit}");
        return true;
    }

    internal bool BridgeProfileMeshLod(float pixels)
    {
        if (!_args.ContainsKey("--profile-watershed") || !float.IsFinite(pixels) || pixels <= 0)
            return false;
        _meshErrorPixels = pixels;
        UpdateMeshLodThreshold();
        return true;
    }

    private bool _watchingWindowSize;

    // [D] Keep projected LOD transitions consistent across native resolutions.
    private void UpdateMeshLodThreshold()
    {
        Vector2I size = GetWindow().Size;
        if (size.X <= 0 || size.Y <= 0) return;
        GetViewport().MeshLodThreshold = _meshErrorPixels * Math.Max(1f, size.Y / 900f);
    }

    public override void _ExitTree()
    {
        if (_skyMotion != null)
        {
            if (IsInstanceValid(_camera))
                _camera.Compositor = null;
            _skyMotion.Release();
            _skyMotion = null;
        }
        if (_watchingWindowSize)
        {
            GetWindow().SizeChanged -= UpdateMeshLodThreshold;
            _watchingWindowSize = false;
        }
        ShutdownAllBackgroundSubsystems();
    }

    private void ShutdownAllBackgroundSubsystems()
    {
        _quitting = true;
        _world?.ShutdownAsyncWeatherWindWorker();

        // Cancel Stage B background queue first so in-flight startup/season tasks can unwind cleanly
        // before disposing _gpuStageB, _gpuWatershed, and terrain workers.
        try
        {
            _world?.Terrain?.LocalFluvialErosion.StageBCoverage?.DrainAndCancelBackgroundQueue();
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[Main] ShutdownAllBackgroundSubsystems StageB cancel failed: {ex.Message}");
        }

        WaitForBackgroundTaskOnShutdown(ref _gpuInitTask, "GpuInitTask", TimeSpan.FromSeconds(5.0));
        WaitForBackgroundTaskOnShutdown(ref _seasonJumpTask, "SeasonJumpTask", TimeSpan.FromSeconds(5.0));

        DisposeStageBCompute();
        DisposeGpuWatershed();
        _world?.Terrain?.ShutdownBackgroundWorkers();
    }

    private static void WaitForBackgroundTaskOnShutdown(ref Task task, string label, TimeSpan timeout)
    {
        Task t = task;
        if (t == null)
            return;
        try
        {
            if (!t.IsCompleted && !t.Wait(timeout))
                GD.PrintErr($"[Main] Shutdown timed out waiting {timeout.TotalSeconds:0.0}s for {label}.");
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[Main] Shutdown observed {label} fault: {ex.GetBaseException().Message}");
        }
        finally
        {
            if (t.IsCompleted)
                task = null;
        }
    }

    private void BuildWorld()
    {
        var field = new TerrainField();
        _gpuStageB = new GpuStageBCompute(_watershedBudget);
        field.AttachStageBCompute(_gpuStageB);
        GD.Print($"[Main] Attached GpuStageBCompute ({_gpuStageB.DeviceName}, {_gpuStageB.BackendName})");
        double startHour = 7.5;
        if (_showcase?.Script.Hour is double scHour && double.IsFinite(scHour))
        {
            startHour = ((scHour % 24.0) + 24.0) % 24.0;
        }
        else if (_args.TryGetValue("--hour", out string hourText)
            && double.TryParse(hourText, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedHour)
            && double.IsFinite(parsedHour))
        {
            startHour = ((parsedHour % 24.0) + 24.0) % 24.0;
        }

        double startDoy = double.NaN;
        if (_showcase?.Script.Doy is double scDoy && double.IsFinite(scDoy))
        {
            startDoy = Math.Clamp(scDoy, 1.0, 365.0);
        }
        else if (_args.TryGetValue("--doy", out string doyText)
            && double.TryParse(doyText, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedDoy)
            && double.IsFinite(parsedDoy))
        {
            startDoy = Math.Clamp(parsedDoy, 1.0, 365.0);
        }

        var worldState = new TerrainWorldState { HourOfDay = HourOfDay.Hours(startHour) };
        // TerrainWorld samples the starting surface in its constructor. That first
        // sample resolves the entire upstream bed of the selected catchment.
        if (_showcase != null)
        {
            worldState.PositionXMeters = Meter.Create(_showcase.InitialKeyframe.X);
            worldState.PositionZMeters = Meter.Create(_showcase.InitialKeyframe.Z);
        }
        else
        {
            if (_args.TryGetValue("--start-x", out string xText)
                && double.TryParse(xText, NumberStyles.Float, CultureInfo.InvariantCulture, out double sx)
                && double.IsFinite(sx))
                worldState.PositionXMeters = Meter.Create(sx);
            if (_args.TryGetValue("--start-z", out string zText)
                && double.TryParse(zText, NumberStyles.Float, CultureInfo.InvariantCulture, out double sz)
                && double.IsFinite(sz))
                worldState.PositionZMeters = Meter.Create(sz);
        }
        _world = new TerrainWorld(
            field,
            new BodyState(),
            worldState,
            new WorldClock(HourOfDay.Hours(startHour)),
            WorldSeconds.Seconds(0.25))
        {
            FoodFraction = _showcase != null ? FoodFraction.Full : FoodFraction.Fraction(0.0),
            AmbientHydration = _showcase != null,
            UseDynamicWeather = true,
        };
        if (_showcase != null)
            _world.SetIdle(LoadKg.Zero, LoadKg.Zero);
        if (double.IsFinite(startDoy))
            _world.ResetWeather(Fraction.Of(startDoy), HourOfDay.Hours(startHour));
        string initialWeatherName = !string.IsNullOrWhiteSpace(_showcase?.Script.Weather)
            ? _showcase.Script.Weather
            : (_args.TryGetValue("--weather", out string cliWeather) ? cliWeather : null);
        if (!string.IsNullOrWhiteSpace(initialWeatherName))
        {
            ParseWeatherSpec(initialWeatherName, out RockiesWeatherOverride initialOv, out _, out _);
            _world.SetWeatherOverride(initialOv);
        }
        ApplyClothingPreset();
        SyncEnvironmentFromRawElevation();
    }

    private void SyncEnvironmentFromRawElevation()
    {
        _world.ForceSyncDynamicEnvironmentNow();
    }

    private void BuildEnvironment3D()
    {
        // Deterministic 3D volumetric Rockies clouds + pressure-scaled alpine Rayleigh/Mie sky + night starfield
        // + 256x256 sun-projected ground CloudTransmittanceMap driven 1:1 by RockiesWeatherModel.
        _skyClouds = new RockiesSkyClouds3D { Name = "RockiesSkyClouds3D" };
        AddChild(_skyClouds);
        string bakedDir = !WildernessAssets.DisablePlayAssets
            ? ProjectSettings.GlobalizePath(WildernessAssets.DefaultPlayAssetsDir)
            : null;
        _skyClouds.Initialize(bakedDir);
        _streamer?.Assets?.RegisterSkyCloudShaders(
            _skyClouds.SkyMaterial?.Shader,
            ResourceLoader.Load<Shader>("res://Shaders/cloud_shadow_map.gdshader"));

        _sky = new Sky
        {
            SkyMaterial = _skyClouds.SkyMaterial,
            ProcessMode = Sky.ProcessModeEnum.Incremental,
        };

        var env = new global::Godot.Environment
        {
            BackgroundMode = global::Godot.Environment.BGMode.Sky,
            Sky = _sky,
            TonemapMode = global::Godot.Environment.ToneMapper.Agx,
            TonemapExposure = 0.82f,
            TonemapWhite = 6.0f,
            SsaoEnabled = false,
            SsaoRadius = 0.55f,
            SsaoIntensity = 0.55f,
            SsaoPower = 1.6f,
            SsaoDetail = 0.75f,
            SsaoHorizon = 0.06f,
            SsaoSharpness = 0.85f,
            SsilEnabled = false,
            SsilRadius = 4.5f,
            SsilIntensity = 0.85f,
            SsilSharpness = 0.85f,
            SsrEnabled = false,
            SsrMaxSteps = 48,
            SsrFadeIn = 0.15f,
            SsrFadeOut = 2.0f,
            SsrDepthTolerance = 0.25f,
            AmbientLightSource = global::Godot.Environment.AmbientSource.Sky,
            AmbientLightSkyContribution = 0.50f,
            AmbientLightColor = new Color(0.44f, 0.67f, 0.98f),
            FogEnabled = true,
            FogMode = global::Godot.Environment.FogModeEnum.Exponential,
            FogDensity = 0.000024f,
            FogAerialPerspective = 0.80f,
        };
        _worldEnv = new WorldEnvironment { Environment = env };
        AddChild(_worldEnv);

        UpdateMeshLodThreshold();
        GetWindow().SizeChanged += UpdateMeshLodThreshold;
        _watchingWindowSize = true;
        RenderingServer.DirectionalSoftShadowFilterSetQuality(RenderingServer.ShadowQuality.SoftLow);

        _sunLight = new DirectionalLight3D
        {
            ShadowEnabled = true,
            DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel2Splits,
            DirectionalShadowBlendSplits = true,
            DirectionalShadowMaxDistance = 324.0f,
            DirectionalShadowSplit1 = 18.0f / 324.0f,
            DirectionalShadowFadeStart = 0.85f,
            ShadowBias = 0.058f,
            ShadowNormalBias = 0.78f,
            DirectionalShadowPancakeSize = 40.0f,
            ShadowBlur = 1.05f,
        };
        AddChild(_sunLight);
    }

    private void BuildTerrain3D()
    {
        _world.Terrain.SpinUpEcohydrologyOnStageBCommit = true;

        _streamer = new TerrainStreamer3D();
        AddChild(_streamer);

        float aslDatumM = (float)_world.Terrain.ValleyDatumAslMeters.Meters().ToDisplayDouble();
        _streamer.Assets.SetTerrainAslMapping(aslDatumM, 1.0f, 0.0f);
        WildernessAssets.SetPropAslMapping(aslDatumM, 1.0f, 0.0f);

        _dynamicWaterRenderer = new DynamicWaterRenderer3D { Name = "DynamicWaterRenderer3D" };
        AddChild(_dynamicWaterRenderer);
        _dynamicWaterRenderer.InitializeMaterials(_streamer.Assets);

        _turbulenceParticles = new TurbulenceParticles3D { Name = "TurbulenceParticles3D" };
        AddChild(_turbulenceParticles);

        _lightningVisuals = new LightningVisuals3D { Name = "LightningVisuals3D" };
        AddChild(_lightningVisuals);

        ApplyAllLodSettings();
    }

    private void BuildSurvivorAndCamera()
    {
        _survivor = new Survivor3D();
        AddChild(_survivor);

        _cameraYawRig = new Node3D();
        AddChild(_cameraYawRig);

        _cameraPitchRig = new Node3D
        {
            Position = new Vector3(0f, CameraPivotHeightM, 0f),
        };
        _cameraYawRig.AddChild(_cameraPitchRig);

        // Over-the-shoulder perspective camera behind the survivor (+Z is behind when forward is -Z).
        _skyMotion = new SkyMotion();
        _camera = new Camera3D
        {
            Projection = Camera3D.ProjectionType.Perspective,
            Compositor = new Compositor { CompositorEffects = new() { _skyMotion } },
            Fov = CameraFovDeg,
            Near = 0.15f,
            Far = 72000.0f,
            Position = new Vector3(CameraShoulderRightM, 0.28f, CameraBackDistanceM),
        };
        _cameraPitchRig.AddChild(_camera);
        _camera.MakeCurrent();
    }

    private void BuildWeatherOverlay()
    {
        _precipitation3D = new Precipitation3D { Name = "Precipitation3D" };
        AddChild(_precipitation3D);
        _streamer?.Assets?.RegisterPrecipitationShaders(
            _precipitation3D.PrecipShader,
            _precipitation3D.GetPrecipMaterials(),
            _precipitation3D.SpindriftShader,
            _precipitation3D.SpindriftMaterial);
        _snowTracks3D = new SnowTracks3D();
        _snowDeformMesh3D = new SnowDeformMesh3D { Name = "SnowDeformMesh3D" };
        AddChild(_snowDeformMesh3D);
        _streamer?.Assets?.RegisterSnowDeformMaterial(_snowDeformMesh3D.Material);
        _snowClods3D = new SnowClods3D { Name = "SnowClods3D" };
        AddChild(_snowClods3D);
        _streamer?.Assets?.RegisterSnowClodsMaterial(_snowClods3D.Material);
        _snowDeformMesh3D.BindClodShadowTexture(_snowClods3D.ClodShadowTexture);

        WeatherKind kind = WeatherKind.Clear;
        float intensity = 0f;
        string weatherName = !string.IsNullOrWhiteSpace(_showcase?.Script.Weather)
            ? _showcase.Script.Weather
            : (_args.TryGetValue("--weather", out string cliWeatherName) ? cliWeatherName : null);
        if (!string.IsNullOrWhiteSpace(weatherName))
        {
            ParseWeatherSpec(weatherName, out RockiesWeatherOverride weatherOv, out kind, out intensity);
            _world.SetWeatherOverride(weatherOv);
        }

        if (_showcase?.Script.WeatherIntensity is double scIntensity && double.IsFinite(scIntensity))
            intensity = Mathf.Clamp((float)scIntensity, 0f, 1f);
        else if (_args.TryGetValue("--weather-intensity", out string intensityText)
            && float.TryParse(intensityText, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
            intensity = Mathf.Clamp(parsed, 0f, 1f);
        _weather = new WeatherState(kind, intensity);
    }

    private static void ParseWeatherSpec(
        string name,
        out RockiesWeatherOverride weatherOverride,
        out WeatherKind kind,
        out float defaultIntensity)
    {
        string lower = name.Trim().ToLowerInvariant();
        bool explicitThunderstorm = lower is "thunderstorm" or "tstorm" or "monsoon" or "lightning";
        kind = lower switch
        {
            "wind" or "chinook" => WeatherKind.Wind,
            "rain" or "upslope" => WeatherKind.Rain,
            "snow" or "snowstorm" => WeatherKind.Snow,
            "storm" or "blizzard" or "thunderstorm" or "tstorm" or "monsoon" or "lightning" => WeatherKind.Storm,
            _ => WeatherKind.Clear,
        };
        weatherOverride = lower switch
        {
            "auto" => RockiesWeatherOverride.Auto,
            "clear" => RockiesWeatherOverride.ClearWarm,
            "wind" => RockiesWeatherOverride.WindyRidge,
            "chinook" => RockiesWeatherOverride.ChinookWindstorm,
            "rain" or "upslope" => RockiesWeatherOverride.SpringUpslopeStorm,
            "thunderstorm" or "tstorm" or "monsoon" or "lightning" => RockiesWeatherOverride.SummerMonsoonStorm,
            "snow" or "snowstorm" => RockiesWeatherOverride.WinterSnowstorm,
            "storm" or "blizzard" => RockiesWeatherOverride.AlpineBlizzard,
            "freezing" or "freezing_night" => RockiesWeatherOverride.FreezingNight,
            _ => RockiesWeatherOverride.ClearWarm,
        };
        defaultIntensity = kind == WeatherKind.Clear ? 0f : (explicitThunderstorm ? 0.85f : 0.6f);
    }

    private double SampleShowcaseSurfaceYMeters(double wx, double wz)
    {
        Meter xm = Meter.Create(wx);
        Meter zm = Meter.Create(wz);
        double bareY = _streamer.TrySampleCellBareHeightMeters(wx, wz, out float renderedBareY)
            ? renderedBareY
            : SampleTerrainElevationNonSolvingMeters(wx, wz);
        float snowMelt = CurrentSnowMeltFrac();
        float snowM = SampleVisualSnowDepthMeters(xm, zm, wx, bareY, wz, snowMelt, out _);
        double surfaceY = bareY + snowM;
        if (_world.Terrain.TrySampleUnified2mSurfaceWater(xm, zm, out Meter waterD, out _, out _, out _))
        {
            double wd = waterD.Meters().ToDisplayDouble();
            if (wd > 0.005)
                surfaceY = Math.Max(surfaceY, bareY + wd);
        }
        return surfaceY;
    }

    private void PlaceShowcaseCamera(in ShowcasePose pose, double deltaSec)
    {
        Meter xm = Meter.Create(pose.X);
        Meter zm = Meter.Create(pose.Z);
        double groundY = _streamer.TrySampleCellBareHeightMeters(pose.X, pose.Z, out float renderedBareY)
            ? renderedBareY
            : SampleTerrainElevationNonSolvingMeters(pose.X, pose.Z);
        float snowMelt = CurrentSnowMeltFrac();
        float snowM = SampleVisualSnowDepthMeters(xm, zm, pose.X, groundY, pose.Z, snowMelt, out _);
        double surfaceY = groundY + snowM;
        if (_world.Terrain.TrySampleUnified2mSurfaceWater(xm, zm, out Meter waterD, out _, out _, out _))
        {
            double wd = waterD.Meters().ToDisplayDouble();
            if (wd > 0.005)
                surfaceY = Math.Max(surfaceY, groundY + wd);
        }

        double desiredWorldY;
        if (!_showcase.FollowTerrain && pose.HasResolvedWorldY)
        {
            desiredWorldY = pose.WorldY;
        }
        else
        {
            if (!_hasShowcaseGroundYSmooth || deltaSec <= 0.0)
            {
                _showcaseGroundYSmooth = surfaceY;
                _hasShowcaseGroundYSmooth = true;
            }
            else
            {
                double alpha = 1.0 - Math.Exp(-deltaSec / 0.35);
                _showcaseGroundYSmooth += (surfaceY - _showcaseGroundYSmooth) * Math.Clamp(alpha, 0.0, 1.0);
            }
            desiredWorldY = _showcaseGroundYSmooth + pose.AglM;
        }

        double minCamY = surfaceY + _showcase.MinClearanceM;
        double camWorldY = Math.Max(desiredWorldY, minCamY);

        float relX = (float)(pose.X - _streamer.OriginXMeters);
        float relZ = (float)(pose.Z - _streamer.OriginZMeters);
        _camera.GlobalPosition = new Vector3(relX, (float)camWorldY, relZ);
        _camera.GlobalBasis = Basis.FromEuler(new Vector3(_pitchRad, _yawRad, 0.0f), EulerOrder.Yxz);
        _camera.Fov = (float)pose.FovDeg;
    }

    private async void CaptureShowcasePreviewAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;
        _showcaseCaptureInFlight = true;
        try
        {
            string fullPath = System.IO.Path.GetFullPath(path);
            string dir = System.IO.Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
                System.IO.Directory.CreateDirectory(dir);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            if (!IsInstanceValid(this))
                return;
            Image shot = GetViewport().GetTexture().GetImage();
            if (shot != null)
            {
                Error err = fullPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                    ? shot.SavePng(fullPath)
                    : shot.SaveJpg(fullPath, 0.90f);
                shot.Dispose();
                GD.Print($"[Showcase] Saved preview frame -> {fullPath} ({err})");
            }
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[Showcase] Failed to save preview frame '{path}': {ex.Message}");
        }
        finally
        {
            _showcaseCaptureInFlight = false;
        }
    }

    private void PlaceSurvivorAndCamera(float movedM, double deltaSec, bool moving)
    {
        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        double wx = px.Meters().ToDisplayDouble();
        double wz = pz.Meters().ToDisplayDouble();
        // Ground visual avatar directly on the rendered cell triangle surface when loaded so retroactive
        // macro-watershed carving can never sink the survivor underground while a cell rebuilds.
        double wy = _streamer.TrySampleCellBareHeightMeters(wx, wz, out float renderedBareY)
            ? renderedBareY
            : _world.Terrain.ElevationAt(px, pz).Meters().ToDisplayDouble();

        float snowMelt = CurrentSnowMeltFrac();
        float snowDepthM = SampleVisualSnowDepthMeters(px, pz, wx, wy, wz, snowMelt, out bool submerged);
        float rawBootSinkM = (float)_world.CurrentSnowSupport.BootSinkageMeters.Meters().ToDisplayDouble();
        float maxSinkM = MathF.Max(0.0f, snowDepthM - 0.01f);
        float targetBootSinkM = submerged ? 0.0f : Math.Clamp(rawBootSinkM, 0.0f, maxSinkM);
        if (!_hasSmoothedBootSink || deltaSec <= 0.0)
        {
            _smoothedBootSinkM = targetBootSinkM;
            _hasSmoothedBootSink = true;
        }
        else
        {
            float alpha = 1.0f - MathF.Exp(-(float)deltaSec / 0.12f);
            _smoothedBootSinkM = Mathf.Lerp(_smoothedBootSinkM, targetBootSinkM, Math.Clamp(alpha, 0.0f, 1.0f));
        }
        float bootSinkM = Math.Clamp(_smoothedBootSinkM, 0.0f, maxSinkM);
        float snowStandOffsetM = submerged ? 0f : MathF.Max(0f, snowDepthM - bootSinkM);

        Vector3 pos = _streamer.WorldToLocal(wx, wy + snowStandOffsetM, wz);
        _survivor.Position = pos;
        _survivor.Rotation = new Vector3(0f, _yawRad, 0f);
        _survivor.UpdatePose(movedM, moving, CurrentPackKg(), _carrying,
            _world.IsSleeping, _world.IsResting, (float)deltaSec);

        _cameraYawRig.Position = pos;
        _cameraYawRig.Rotation = new Vector3(0f, _yawRad, 0f);
        _cameraPitchRig.Rotation = new Vector3(_pitchRad, 0f, 0f);

        // Keep the behind-the-back camera above the rendered snow-displaced terrain and pull forward
        // along the boom when an uphill convex ridge intrudes between the survivor's body and camera.
        _camera.Position = new Vector3(CameraShoulderRightM, 0.28f, CameraBackDistanceM);
        Vector3 desiredCamLocal = _camera.GlobalPosition;
        Vector3 torsoLocal = pos + new Vector3(0f, 1.35f, 0f);
        float waistY = MathF.Max(pos.Y + 0.55f, (float)wy + snowDepthM + 0.55f);
        Vector3 waistLocal = new Vector3(pos.X, MathF.Min(waistY, torsoLocal.Y - 0.15f), pos.Z);
        float boomLenM = torsoLocal.DistanceTo(desiredCamLocal);
        float pullT = 1.0f;
        if (boomLenM > 0.05f)
        {
            float minT = Math.Clamp(1.05f / boomLenM, 0.0f, 1.0f);
            const int losSamples = 10;
            float prevT = 0.0f;
            float prevClearanceM = MathF.Max(0.05f, waistLocal.Y - ((float)wy + snowDepthM + 0.10f));
            for (int i = 1; i <= losSamples; i++)
            {
                float t = (float)i / losSamples;
                Vector3 sampleTorso = torsoLocal.Lerp(desiredCamLocal, t);
                Vector3 sampleWaist = waistLocal.Lerp(desiredCamLocal, t);
                double sampleWorldX = sampleTorso.X + _streamer.OriginXMeters;
                double sampleWorldZ = sampleTorso.Z + _streamer.OriginZMeters;
                Meter sampleXm = Meter.Create(sampleWorldX);
                Meter sampleZm = Meter.Create(sampleWorldZ);
                double sampleGroundY = _streamer.TrySampleCellBareHeightMeters(sampleWorldX, sampleWorldZ, out float sampleBareY)
                    ? sampleBareY
                    : _world.Terrain.ElevationAt(sampleXm, sampleZm).Meters().ToDisplayDouble();
                float sampleSnowM = SampleVisualSnowDepthMeters(sampleXm, sampleZm, sampleWorldX, sampleGroundY, sampleWorldZ, snowMelt, out _);
                float surfY = (float)sampleGroundY + sampleSnowM;
                float torsoClearanceM = sampleTorso.Y - (surfY + 0.35f);
                float waistMarginM = Mathf.Lerp(0.10f, 0.32f, t);
                float waistClearanceM = sampleWaist.Y - (surfY + waistMarginM);
                float clearanceM = MathF.Min(torsoClearanceM, waistClearanceM);
                if (clearanceM < 0.0f)
                {
                    float denom = prevClearanceM - clearanceM;
                    float frac = denom > 1e-4f ? Math.Clamp(prevClearanceM / denom, 0.0f, 1.0f) : 0.0f;
                    float hitT = prevT + (t - prevT) * frac;
                    pullT = MathF.Max(minT, hitT * 0.95f);
                    break;
                }
                prevT = t;
                prevClearanceM = clearanceM;
            }
        }

        Vector3 camLocal = pullT < 0.999f ? torsoLocal.Lerp(desiredCamLocal, pullT) : desiredCamLocal;
        double camWorldX = camLocal.X + _streamer.OriginXMeters;
        double camWorldZ = camLocal.Z + _streamer.OriginZMeters;
        Meter camXm = Meter.Create(camWorldX);
        Meter camZm = Meter.Create(camWorldZ);
        double camGroundY = _streamer.TrySampleCellBareHeightMeters(camWorldX, camWorldZ, out float camRenderedBareY)
            ? camRenderedBareY
            : _world.Terrain.ElevationAt(camXm, camZm).Meters().ToDisplayDouble();
        float camSnowM = SampleVisualSnowDepthMeters(camXm, camZm, camWorldX, camGroundY, camWorldZ, snowMelt, out _);
        float minCamY = (float)camGroundY + camSnowM + 0.45f;
        if (camLocal.Y < minCamY)
            camLocal = new Vector3(camLocal.X, minCamY, camLocal.Z);
        if (pullT < 0.999f || camLocal.Y > desiredCamLocal.Y + 1e-5f)
            _camera.GlobalPosition = camLocal;
    }

    private float _cachedSnowMeltForParticles = 0.2f;
    private bool _wasLocalSnowActive;
    private Func<double, double, double> _sampleSnowSurfaceYDelegate;
    private Func<double, double, float> _sampleSnowCanopyShadeDelegate;
    private Func<double, double, Vector2> _samplePrecipSurfaceDelegate;
    private Action<double, double, double, List<Precipitation3D.PrecipObstacle>> _collectPrecipObstaclesDelegate;

    // Collects tree trunks, boulders, overhangs, and deadfall logs from the 3x3 cells around the precipitation volume
    // so Precipitation3D can splat a 128x128 (0.5 m/texel) solid-blocking & aerodynamic wake/deflection field.
    private void CollectPrecipObstaclesFast(
        double centerX,
        double centerZ,
        double halfSpanMeters,
        List<Precipitation3D.PrecipObstacle> dest)
    {
        double bound = halfSpanMeters + 14.0;
        double cellSize = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
        int minCx = (int)Math.Floor((centerX - bound) / cellSize);
        int maxCx = (int)Math.Floor((centerX + bound) / cellSize);
        int minCz = (int)Math.Floor((centerZ - bound) / cellSize);
        int maxCz = (int)Math.Floor((centerZ + bound) / cellSize);

        for (int cz = minCz; cz <= maxCz; cz++)
        {
            for (int cx = minCx; cx <= maxCx; cx++)
            {
                if (!_world.Cells.TryGet(new CellCoord(cx, cz), out CellState state) || state == null)
                    continue;

                List<WorldFeature> features = state.Features;
                for (int i = 0; i < features.Count; i++)
                {
                    WorldFeature f = features[i];
                    if (f.Kind is not (FeatureKind.ConiferTree
                        or FeatureKind.DeciduousTree
                        or FeatureKind.Boulder
                        or FeatureKind.RockOverhang
                        or FeatureKind.DeadfallLog))
                        continue;

                    double fx = f.XMeters.Meters().ToDisplayDouble();
                    double fz = f.ZMeters.Meters().ToDisplayDouble();
                    if (Math.Abs(fx - centerX) > bound || Math.Abs(fz - centerZ) > bound)
                        continue;

                    float h = MathF.Max(0.25f, (float)f.HeightMeters.Meters().ToDisplayDouble());
                    float s = MathF.Max(0.25f, (float)f.ScaleFrac.ToDisplayDouble());
                    double obsX = fx;
                    double obsZ = fz;
                    if (f.Kind == FeatureKind.RockOverhang)
                    {
                        float yaw = (float)f.YawRadians.ToDisplayDouble();
                        double shiftDist = 0.35 * s + 0.12 * Math.Max(2.0, h);
                        obsX = fx - shiftDist * Math.Sin(yaw);
                        obsZ = fz - shiftDist * Math.Cos(yaw);
                    }

                    float baseY = _streamer.TrySampleCellBareHeightMeters(obsX, obsZ, out float bareY)
                        ? bareY
                        : (float)_world.Terrain.ElevationAt(Meter.Create(obsX), Meter.Create(obsZ)).Meters().ToDisplayDouble();

                    switch (f.Kind)
                    {
                        case FeatureKind.ConiferTree:
                        {
                            float trunkR = Math.Clamp(
                                (float)WorldCellStore.EstimateTreeTrunkClearanceRadiusMeters(f.HeightMeters).Meters().ToDisplayDouble() * 0.70f,
                                0.16f, 0.52f);
                            float deadness = Math.Clamp((float)f.DeadnessFrac.ToDisplayDouble(), 0.0f, 1.0f);
                            float liveFrac = 1.0f - deadness;
                            float porosity = Math.Clamp(0.42f + 0.24f * MathF.Max(0.0f, deadness - 0.50f), 0.42f, 0.66f);
                            // Beer-Lambert single-crown spruce/fir peak LAI (Hedstrom & Pomeroy 1998): ~1.47-2.10 live -> 0.52-0.65 peak interception; 0 on dead snags.
                            float laiPeak = (1.47f + 0.63f * Math.Clamp((h - 5.0f) / 10.0f, 0.0f, 1.0f)) * liveFrac;
                            dest.Add(new Precipitation3D.PrecipObstacle(
                                obsX, obsZ, baseY,
                                solidRadiusMeters: trunkR + 0.12f,
                                solidHeightMeters: h * 0.85f,
                                canopyRadiusMeters: Math.Clamp(h * 0.18f, 1.2f, 3.4f),
                                canopyHeightMeters: h,
                                wakePorosityFrac: porosity,
                                overheadLaiPeak: laiPeak));
                            break;
                        }
                        case FeatureKind.DeciduousTree:
                        {
                            float trunkR = Math.Clamp(
                                (float)WorldCellStore.EstimateTreeTrunkClearanceRadiusMeters(f.HeightMeters).Meters().ToDisplayDouble() * 0.65f,
                                0.14f, 0.48f);
                            float deadness = Math.Clamp((float)f.DeadnessFrac.ToDisplayDouble(), 0.0f, 1.0f);
                            // Bare winter aspen branches intercept only ~8-12% of overhead snowfall.
                            float laiPeak = 0.22f * (1.0f - 0.5f * deadness);
                            dest.Add(new Precipitation3D.PrecipObstacle(
                                obsX, obsZ, baseY,
                                solidRadiusMeters: trunkR + 0.12f,
                                solidHeightMeters: h * 0.75f,
                                canopyRadiusMeters: Math.Clamp(h * 0.22f, 1.2f, 3.2f),
                                canopyHeightMeters: h,
                                wakePorosityFrac: 0.62f,
                                overheadLaiPeak: laiPeak));
                            break;
                        }
                        case FeatureKind.Boulder:
                        {
                            float solidH = (float)f.ExposedHeightMeters.Meters().ToDisplayDouble();
                            if (solidH < 0.35f) break;
                            float solidR = (float)f.RadiusMeters.Meters().ToDisplayDouble();
                            dest.Add(new Precipitation3D.PrecipObstacle(
                                obsX, obsZ, baseY,
                                solidRadiusMeters: solidR,
                                solidHeightMeters: solidH,
                                canopyRadiusMeters: solidR,
                                canopyHeightMeters: solidH,
                                wakePorosityFrac: 0.0f,
                                overheadLaiPeak: 0.0f));
                            break;
                        }
                        case FeatureKind.RockOverhang:
                        {
                            float rockR = (float)WorldCellStore.RockFootprintRadiusMeters(f).Meters().ToDisplayDouble();
                            float solidR = MathF.Max(1.1f, rockR * 0.78f) + 0.12f;
                            float solidH = MathF.Max(2.0f, h) * 0.92f;
                            dest.Add(new Precipitation3D.PrecipObstacle(
                                obsX, obsZ, baseY,
                                solidRadiusMeters: solidR,
                                solidHeightMeters: solidH,
                                canopyRadiusMeters: solidR,
                                canopyHeightMeters: solidH,
                                wakePorosityFrac: 0.0f,
                                overheadLaiPeak: 0.0f));
                            break;
                        }
                        case FeatureKind.DeadfallLog:
                        {
                            float solidR = Math.Clamp(0.35f + 0.12f * s, 0.35f, 0.60f) + 0.12f;
                            float solidH = Math.Clamp(0.45f + 0.16f * s, 0.45f, 0.75f);
                            dest.Add(new Precipitation3D.PrecipObstacle(
                                obsX, obsZ, baseY,
                                solidRadiusMeters: solidR,
                                solidHeightMeters: solidH,
                                canopyRadiusMeters: Math.Clamp(1.5f * s, 1.2f, 2.2f),
                                canopyHeightMeters: solidH,
                                wakePorosityFrac: 0.15f,
                                overheadLaiPeak: 0.0f));
                            break;
                        }
                    }
                }
            }
        }
    }

    // X = solid surface Y (open water surface over water), Y = local snow depth in meters; X = -10000 when no cell is loaded.
    private Vector2 SamplePrecipitationSurfaceFast(double wx, double wz)
    {
        if (!TrySampleSnowDepthFast(wx, wz, out float bareY, out float snowM, out float distToWaterM))
            return new Vector2(-10000.0f, 0.0f);

        if (distToWaterM <= 0.05f)
        {
            WaterSample ws = _world.Terrain.WaterAt(Meter.Create(wx), Meter.Create(wz));
            float waterDepthM = MathF.Max(0.0f, (float)ws.WaterDepthMeters.Meters().ToDisplayDouble());
            return new Vector2(bareY + waterDepthM, 0.0f);
        }

        return new Vector2(bareY + snowM, snowM);
    }

    private double SampleSolidSnowSurfaceYMetersFast(double wx, double wz)
    {
        if (!TrySampleSnowDepthFast(wx, wz, out float bareY, out float snowM, out _))
            return double.NegativeInfinity;
        return bareY + snowM;
    }

    private float SampleSnowCanopyShadeFast(double wx, double wz)
    {
        if (_streamer != null && _streamer.TrySampleCellSnowAndSurface(
                wx, wz,
                out _, out _, out _, out _, out _, out _,
                out float canopyShade))
        {
            return Math.Clamp(canopyShade, 0.0f, 1.0f);
        }
        return 0.0f;
    }

    private void SampleSnowDeformBaseSurfaceFast(
        double wx, double wz, out float y, out float depth, out float canopy, out float slope)
    {
        if (!_streamer.SnowTriangle(wx, wz, out var a, out var b, out var c))
        {
            y = float.NaN;
            depth = canopy = slope = 0;
            return;
        }
        Vector4 Corner(Vector3 p)
        {
            if (p.Y <= 0) return default;
            SampleSnowDeformCorner(p.X, p.Z, out float h, out float d, out float s, out float m);
            return new Vector4(h, d, s, m) * p.Y;
        }
        var v = Corner(a) + Corner(b) + Corner(c);
        y = v.X;
        depth = v.Y;
        canopy = v.Z;
        slope = v.W;
    }

    private void SampleSnowDeformCorner(
        double wx,
        double wz,
        out float surfaceYMeters,
        out float snowDepthMeters,
        out float canopyShade,
        out float slopeMask)
    {
        surfaceYMeters = float.NaN;
        snowDepthMeters = 0.0f;
        canopyShade = 0.0f;
        slopeMask = 0.0f;
        if (!_streamer.TrySampleCellSnowAndSurface(
                wx, wz,
                out float bareY,
                out Vector3 bareNorm,
                out float distToWaterM,
                out float treeWellDeficit,
                out float dripBermGain,
                out float emergentDriftMult,
                out float cellCanopyShade))
        {
            return;
        }

        canopyShade = Math.Clamp(cellCanopyShade, 0.0f, 1.0f);
        float cliffOk = GodotMath.SmoothStep01(0.52f, 0.78f, bareNorm.Y);
        if (_clipmapUploader.TryLocalSnow(wx, wz, out float filtered))
        {
            float full = MathF.Max(0, filtered) * MathF.Max(0.08f, 1f - treeWellDeficit + dripBermGain) * cliffOk;
            snowDepthMeters = distToWaterM >= 5.95f ? full : (float)SnowpackPhysics.ComputeCreekReposeSnowDepthMeters(
                Meter.Create(full), Meter.Create(distToWaterM)).Meters().ToDisplayDouble();
        }
        else if (cliffOk > 0.001f)
        {
            snowDepthMeters = ComputeVisualSnowDepthMeters(
                wx,
                wz,
                bareY,
                bareNorm,
                distToWaterM,
                treeWellDeficit,
                dripBermGain,
                emergentDriftMult,
                cellCanopyShade,
                _cachedSnowMeltForParticles);
        }
        surfaceYMeters = bareY + snowDepthMeters;
        slopeMask = cliffOk * GodotMath.SmoothStep01(0.015f, 0.045f, snowDepthMeters);
    }

    private bool TrySampleSnowDepthFast(double wx, double wz, out float bareY, out float snowM, out float distToWaterM)
    {
        snowM = 0.0f;
        if (!_streamer.TrySampleCellSnowAndSurface(
                wx, wz,
                out bareY,
                out Vector3 bareNorm,
                out distToWaterM,
                out float treeWellDeficit,
                out float dripBermGain,
                out float emergentDriftMult,
                out float canopyShade))
        {
            return false;
        }

        if (distToWaterM <= 0.05f)
            return true;

        bool hasGpuSwe = _world.Terrain.TrySampleWatershedSnowSweMeters(Meter.Create(wx), Meter.Create(wz), out Meter authSwe);
        if (!hasGpuSwe)
        {
            float elevAslM = BareYToApproxAslMeters(bareY);
            double flatSweM = _world.Weather.SampleSnowSweMeters(
                Meter.Create(elevAslM), Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
            if (flatSweM <= 0.001)
                return true;
        }
        else if (authSwe.Meters().ToDisplayDouble() <= 0.0005)
        {
            return true;
        }

        snowM = ComputeVisualSnowDepthMeters(
            wx,
            wz,
            bareY,
            bareNorm,
            distToWaterM,
            treeWellDeficit,
            dripBermGain,
            emergentDriftMult,
            canopyShade,
            _cachedSnowMeltForParticles);
        return true;
    }

    private float BareYToApproxAslMeters(float bareYMeters)
        => (float)(_world != null ? _world.Terrain.ValleyDatumAslMeters.Meters().ToDisplayDouble() : 2400.0) + bareYMeters;

    // Real SWE -> visual cover mapping: prefers authoritative 2 m GPU watershed SWE, falling back to Weather LUT only if unattached.
    private float SnowCoverFromModelSwe()
    {
        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        float sweM;
        if (_world.Terrain.TrySampleWatershedSnowSweMeters(px, pz, out Meter gpuSwe))
        {
            sweM = (float)gpuSwe.Meters().ToDisplayDouble();
        }
        else
        {
            if (!_streamer.TrySampleCellBareHeightMeters(
                    px.Meters().ToDisplayDouble(), pz.Meters().ToDisplayDouble(), out float bareY))
                return 0.0f;
            float elevAslM = BareYToApproxAslMeters(bareY);
            sweM = (float)_world.Weather.SampleSnowSweMeters(
                Meter.Create(elevAslM), Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        }
        if (sweM <= 0.0005f)
            return 0.0f;
        return 0.85f * GodotMath.SmoothStep01(0.0f, 0.24f, sweM);
    }

    private float CurrentSnowMeltFrac()
    {
        double tempC = _world.Environment.AmbientTempC.Celsius().ToDisplayDouble();
        return Math.Clamp(((float)tempC + 2.0f) / 8.0f, 0.08f, 1.0f);
    }

    private float SampleVisualSnowDepthMeters(
        Meter xm, Meter zm, double wx, double bareY, double wz, float snowMelt, out bool submerged)
    {
        float distToWaterM;
        float treeWellDeficit;
        float dripBermGain;
        float emergentDriftMult;
        float canopyShade;
        Vector3 bareNorm;

        if (_streamer.TrySampleCellSnowAndSurface(
                wx, wz,
                out _,
                out bareNorm,
                out distToWaterM,
                out treeWellDeficit,
                out dripBermGain,
                out emergentDriftMult,
                out canopyShade))
        {
            submerged = distToWaterM <= 0.001f;
            if (submerged)
                return 0.0f;
        }
        else
        {
            WaterSample ws = _world.Terrain.WaterAt(xm, zm);
            submerged = ws.WaterDepthMeters > SnowpackPhysics.OpenWaterSnowMeltDepthMeters;
            float wetness = (float)ws.WetnessFrac.ToDisplayDouble();
            if (submerged)
                return 0.0f;

            distToWaterM = 6.0f;
            bool nearWater = wetness > 0.005f || _world.Terrain.DynamicWater.HasActiveBlocks;
            if (!nearWater)
            {
                for (int dz = -6; dz <= 6 && !nearWater; dz++)
                {
                    Meter zmCheck = Meter.Create(wz + dz);
                    for (int dx = -6; dx <= 6; dx++)
                    {
                        if (dx == 0 && dz == 0)
                            continue;
                        WaterSample cws = _world.Terrain.WaterAt(Meter.Create(wx + dx), zmCheck);
                        if (cws.WaterDepthMeters > SnowpackPhysics.OpenWaterSnowMeltDepthMeters
                            || cws.WetnessFrac.ToDisplayDouble() > 0.005)
                        {
                            nearWater = true;
                            break;
                        }
                    }
                }
            }

            if (nearWater)
            {
                const float stepM = 0.5f;
                const int ringRadiusSteps = 12; // 12 * 0.5 m = 6.0 m
                const float maxRadiusSq = 6.0f * 6.0f;
                float minDistSq = 6.0f * 6.0f;
                for (int dz = -ringRadiusSteps; dz <= ringRadiusSteps; dz++)
                {
                    float distZ = dz * stepM;
                    float distZSq = distZ * distZ;
                    if (distZSq >= minDistSq)
                        continue;
                    Meter zmSample = Meter.Create(wz + distZ);
                    for (int dx = -ringRadiusSteps; dx <= ringRadiusSteps; dx++)
                    {
                        if (dx == 0 && dz == 0)
                            continue;
                        float distX = dx * stepM;
                        float distSq = distX * distX + distZSq;
                        if (distSq > maxRadiusSq || distSq >= minDistSq)
                            continue;
                        WaterSample bws = _world.Terrain.WaterAt(Meter.Create(wx + distX), zmSample);
                        if (bws.WaterDepthMeters > SnowpackPhysics.OpenWaterSnowMeltDepthMeters)
                            minDistSq = distSq;
                    }
                }
                if (minDistSq < 6.0f * 6.0f)
                    distToWaterM = MathF.Sqrt(minDistSq);
            }

            (Fraction dhdx, Fraction dhdz) = _world.Terrain.GradientAt(xm, zm);
            bareNorm = new Vector3(-(float)dhdx.ToDisplayDouble(), 1.0f, -(float)dhdz.ToDisplayDouble()).Normalized();
            if (GodotMath.SmoothStep01(0.52f, 0.78f, bareNorm.Y) <= 0.001f)
                return 0.0f;

            canopyShade = 0.0f;
            treeWellDeficit = 0.0f;
            dripBermGain = 0.0f;

            double cellSizeM = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
            CellCoord centerCoord = CellCoord.FromWorld(xm, zm);
            const float maxSearchRadiusM = 16.0f;
            const float maxSearchRadiusSq = maxSearchRadiusM * maxSearchRadiusM;
            var nearbyCells = new List<CellState>(4);
            for (int cdz = -1; cdz <= 1; cdz++)
            {
                for (int cdx = -1; cdx <= 1; cdx++)
                {
                    var cc = new CellCoord(centerCoord.CellX + cdx, centerCoord.CellZ + cdz);
                    double cMinX = cc.CellX * cellSizeM;
                    double cMinZ = cc.CellZ * cellSizeM;
                    double nearX = Math.Clamp(wx, cMinX, cMinX + cellSizeM);
                    double nearZ = Math.Clamp(wz, cMinZ, cMinZ + cellSizeM);
                    double bdx = wx - nearX;
                    double bdz = wz - nearZ;
                    if (bdx * bdx + bdz * bdz > maxSearchRadiusSq)
                        continue;
                    if (_world.Cells.TryGet(cc, out CellState cellState))
                        nearbyCells.Add(cellState);
                }
            }

            // Pass 1: accumulate canopy shade & conifer interception tree-well parameters before obstacle evaluation.
            for (int ci = 0; ci < nearbyCells.Count; ci++)
            {
                foreach (WorldFeature f in nearbyCells[ci].Features)
                {
                    if (f.Kind is not (FeatureKind.ConiferTree or FeatureKind.DeciduousTree))
                        continue;
                    float fx = (float)f.XMeters.Meters().ToDisplayDouble();
                    float fz = (float)f.ZMeters.Meters().ToDisplayDouble();
                    float dx = (float)wx - fx;
                    float dz = (float)wz - fz;
                    float distSq = dx * dx + dz * dz;
                    if (distSq > 8.0f * 8.0f)
                        continue;

                    float h = (float)f.HeightMeters.Meters().ToDisplayDouble();
                    if (h < 4.5f)
                        continue;
                    float s = (float)f.ScaleFrac.ToDisplayDouble();
                    float treeReach = MathF.Max(4.6f, MathF.Min(8.0f, h * 0.35f * MathF.Max(0.8f, s)));
                    if (distSq >= treeReach * treeReach)
                        continue;
                    if (WorldCellStore.IsWaterOrCarvedBedForWoody(_world.Terrain, f.XMeters, f.ZMeters))
                        continue;
                    if (f.Kind == FeatureKind.DeciduousTree
                        && !WorldCellStore.IsAspenSiteClearOfRockslide(_world.Terrain, f.XMeters, f.ZMeters))
                        continue;

                    float dist = MathF.Sqrt(distSq);
                    if (dist < 4.6f)
                    {
                        float canopyStrength = Math.Clamp(0.45f + h * 0.04f, 0.55f, 0.95f);
                        canopyShade = MathF.Min(1.0f, canopyShade + GodotMath.SmoothFalloff(dist, 4.6f) * canopyStrength * 0.65f);
                    }
                    if (f.Kind == FeatureKind.ConiferTree)
                    {
                        SnowpackPhysics.ComputeConiferCanopySnowFactors(
                            f.HeightMeters,
                            Fraction.Of(Math.Clamp(s, 0.5f, 1.6f)),
                            Fraction.Of(Math.Clamp((float)f.DeadnessFrac.ToDisplayDouble(), 0.0f, 1.0f)),
                            Meter.Create(dist),
                            out Fraction defFrac,
                            out Fraction bermFrac);
                        treeWellDeficit = MathF.Max(treeWellDeficit, (float)defFrac.ToDisplayDouble());
                        dripBermGain = MathF.Max(dripBermGain, (float)bermFrac.ToDisplayDouble());
                    }
                }
            }

            // Pass 2: accumulate Tabler (1975/2003) windward scour & lee snowdrift tails for nearby obstacles.
            Fraction winterWindDirX = SnowpackPhysics.PrevailingWinterWindDirXFrac;
            Fraction winterWindDirZ = SnowpackPhysics.PrevailingWinterWindDirZFrac;
            Fraction canopyShelterFracFallback = Fraction.Of(canopyShade);
            float obsScourMult = 1.0f;
            float obsLeeMax = 0.0f;
            float obsLeeSum = 0.0f;
            for (int ci = 0; ci < nearbyCells.Count; ci++)
            {
                foreach (WorldFeature f in nearbyCells[ci].Features)
                {
                    if (f.Kind is not (FeatureKind.Boulder or FeatureKind.RockOverhang or FeatureKind.DeadfallLog or FeatureKind.BrushPatch))
                        continue;
                    if (f.Kind == FeatureKind.BrushPatch
                        && WorldCellStore.IsWaterOrCarvedBedForWoody(
                            _world.Terrain, f.XMeters, f.ZMeters,
                            isRiparianShrub: f.EcoGuild == PlantGuild.RiparianShrub))
                        continue;

                    float fx = (float)f.XMeters.Meters().ToDisplayDouble();
                    float fz = (float)f.ZMeters.Meters().ToDisplayDouble();
                    float dx = (float)wx - fx;
                    float dz = (float)wz - fz;
                    if (dx * dx + dz * dz > maxSearchRadiusSq)
                        continue;

                    float h = (float)f.ExposedHeightMeters.Meters().ToDisplayDouble();
                    float s = (float)f.ScaleFrac.ToDisplayDouble();
                    if (!TerrainStreamer3D.TryGetObstacleDriftSpec(f.Kind, h, s, WorldCellStore.RockFootprintRadiusMeters(f).Meters().ToDisplayDouble(), out double obsW, out double obsL, out double obsH, out double porosity))
                        continue;

                    AngleRad yaw = f.Kind is FeatureKind.DeadfallLog or FeatureKind.RockOverhang
                        ? AngleRad.Radians(f.YawRadians)
                        : AngleRad.Zero;
                    float mult = (float)SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
                        xm,
                        zm,
                        f.XMeters,
                        f.ZMeters,
                        Meter.Create(obsW),
                        Meter.Create(obsL),
                        Meter.Create(obsH),
                        yaw,
                        Fraction.Of(porosity),
                        winterWindDirX,
                        winterWindDirZ,
                        canopyShelterFracFallback).ToDisplayDouble();
                    if (mult < 1.0f)
                    {
                        obsScourMult = MathF.Max(0.25f, obsScourMult * mult);
                    }
                    else if (mult > 1.0f)
                    {
                        float delta = mult - 1.0f;
                        obsLeeSum += delta;
                        if (delta > obsLeeMax)
                            obsLeeMax = delta;
                    }
                }
            }

            float topoDriftMult = (float)SnowpackPhysics.ComputeTopographicDriftMultiplierFrac(
                _world.Terrain, _world.Weather, xm, zm, canopyShelterFracFallback).ToDisplayDouble();
            float obsLeeAdd = obsLeeMax + 0.35f * (obsLeeSum - obsLeeMax);
            float obsMult = Math.Clamp(obsScourMult + MathF.Min(1.15f, obsLeeAdd), 0.25f, 2.15f);
            emergentDriftMult = Math.Clamp(topoDriftMult * obsMult, 0.15f, 2.15f);
        }

        return ComputeVisualSnowDepthMeters(
            wx,
            wz,
            bareY,
            bareNorm,
            distToWaterM,
            treeWellDeficit,
            dripBermGain,
            emergentDriftMult,
            canopyShade,
            snowMelt);
    }

    private float ComputeVisualSnowDepthMeters(
        double wx,
        double wz,
        double bareY,
        Vector3 bareNorm,
        float distToWaterM,
        float treeWellDeficit,
        float dripBermGain,
        float emergentDriftMult,
        float canopyShade,
        float snowMelt)
    {
        float cliffOk = GodotMath.SmoothStep01(0.52f, 0.78f, bareNorm.Y);
        if (cliffOk <= 0.001f)
            return 0.0f;

        float treeWellFactor = MathF.Max(0.08f, 1.0f - treeWellDeficit + dripBermGain);
        float dFull;
        if (_world != null && _world.Terrain.TrySampleWatershedSnowSweMeters(Meter.Create(wx), Meter.Create(wz), out Meter gpuSwe))
        {
            // Authoritative 2 m GPU snow depth (includes throughfall and 2 m slope/aspect Hock melt).
            float gpuSweM = (float)gpuSwe.Meters().ToDisplayDouble();
            if (gpuSweM <= 0.0005f)
                return 0.0f;
            float invSnowDensity = (float)(1000.0 / UnifiedWatershedConstants.SnowDensityKgM3.KgPerM3().ToDisplayDouble());
            dFull = MathF.Max(0.0f, gpuSweM * invSnowDensity * treeWellFactor) * cliffOk;
        }
        else
        {
            float elevAslM = BareYToApproxAslMeters((float)bareY);
            float pixelSweM = (float)_world.Weather.SampleSnowSweMeters(
                Meter.Create(elevAslM), Fraction.Of(bareNorm.X), Fraction.Of(bareNorm.Y), Fraction.Of(bareNorm.Z), Fraction.Of(canopyShade)).Meters().ToDisplayDouble();
            if (pixelSweM <= 0.001f)
                return 0.0f;
            float localSweM = MathF.Max(0.0f, pixelSweM * emergentDriftMult * treeWellFactor);
            float snowDensity = (float)UnifiedWatershedConstants.SnowDensityKgM3.KgPerM3().ToDisplayDouble();
            dFull = localSweM * (1000.0f / snowDensity) * cliffOk;
        }
        if (distToWaterM >= 5.95f)
            return dFull;
        return (float)SnowpackPhysics.ComputeCreekReposeSnowDepthMeters(
            Meter.Create(dFull), Meter.Create(distToWaterM)).Meters().ToDisplayDouble();
    }

    private Vector3 LookForward3D() => new Vector3(-MathF.Sin(_yawRad), 0f, -MathF.Cos(_yawRad));

    // Terrain preparation is a loading interval. No partial activity changes,
    // weather debt or body steps are accumulated while the required pages load.
    private bool CheckLocalTerrain()
    {
        if (_localTerrainError != null)
        {
            if (JustPressed(Key.Key0) || JustPressed(Key.Backspace))
            {
                _localTerrainError = null;
                _paused = false;
            }
            return false;
        }
        try
        {
            if (!_world.TryPrepareLocalWeather())
            {
                BeginLocalTerrainWait();
                return false;
            }
            if (_remainingGameplayTime == Second.Zero) EndLocalTerrainWait();
            else if (_world.PendingWeatherPage.HasValue) return false;
            return true;
        }
        catch (Exception error)
        {
            _localTerrainWait.Stop();
            _localTerrainError = error.Message;
            _paused = true;
            _waterBrushHeld = false;
            GD.PrintErr($"[Main] Local terrain preparation failed: {error}");
            return false;
        }
    }

    private void BeginLocalTerrainWait()
    {
        if (!_localTerrainWait.IsRunning) _localTerrainWait.Restart();
        _waterBrushHeld = false;
    }

    private void EndLocalTerrainWait()
    {
        if (!_localTerrainWait.IsRunning) return;
        _localTerrainWait.Stop();
        GD.Print($"[Main] Local terrain ready in {_localTerrainWait.Elapsed.TotalSeconds:F2} s");
    }

    private string ActiveNotice()
    {
        if (_localTerrainError != null) return "Local terrain failed. Press 0 to retry.";
        if (!_localTerrainWait.IsRunning) return _notice;
        string page = _world.PendingWeatherPage is { } p ? $" ({p.X}, {p.Z})" : "";
        return $"Preparing local terrain{page} Â· {_localTerrainWait.Elapsed.TotalSeconds:F1} s";
    }

    private double SampleTerrainElevationNonSolvingMeters(double wx, double wz)
    {
        Meter xm = Meter.Create(wx);
        Meter zm = Meter.Create(wz);
        StageBCoverageManager stageB = _world.Terrain.LocalFluvialErosion.StageBCoverage;
        double hMeters;
        if (stageB != null && stageB.TrySampleSolvedAt(xm, zm, includeGeology: false, out LocalFluvialSample solved))
            hMeters = solved.SurfaceElevMeters.Meters().ToDisplayDouble();
        else
            hMeters = _world.Terrain.RawElevationAt(xm, zm).Meters().ToDisplayDouble();
        if (_world.Terrain.DynamicWater.HasBedEdits)
            hMeters = Math.Clamp(hMeters + _world.Terrain.DynamicWater.SampleBedDeltaMeters(xm, zm).Meters().ToDisplayDouble(), 1.0, 20000.0);
        return hMeters;
    }

    private void UpdateGroundReflection(Meter px, Meter pz, Vector3 toSun, float skyMix)
    {
        var env = _worldEnv.Environment;
        env.AmbientLightSkyContribution = skyMix;
        if (_skyClouds == null) return;

        ShaderMaterial sky = _skyClouds.SkyMaterial;
        float daylight = GodotMath.SmoothStep01(0f, 0.16f, toSun.Y);
        double x = px.Meters().ToDisplayDouble(), z = pz.Meters().ToDisplayDouble();
        if (daylight == 0f || !_streamer.TryGroundReflection(_world, x, z, toSun, out Vector3 diffuse, out Vector3 beam))
        {
            sky.SetShaderParameter("u_ground_sky_factor", Vector4.Zero);
            return;
        }

        // Forward+ scales the constant color by ambient energy, and the sky
        // by background energy. Move the constant into the upper hemisphere
        // as the daylight probe takes over, preserving total skylight.
        env.AmbientLightSkyContribution = Mathf.Lerp(skyMix, 1f, daylight);
        Color fill = env.AmbientLightColor.SrgbToLinear() * env.AmbientLightEnergy;
        Color sun = _sunLight.LightColor.SrgbToLinear() * _sunLight.LightEnergy;
        Vector4 map = _skyClouds.CloudShadowOriginSpan;
        var uv = new Vector2((float)(x - _streamer.OriginXMeters) - map.X,
            (float)(z - _streamer.OriginZMeters) - map.Y) * map.Z;
        sky.SetShaderParameter("u_sky_fill", new Vector4(fill.R, fill.G, fill.B, skyMix));
        sky.SetShaderParameter("u_ground_sky_factor", new Vector4(diffuse.X, diffuse.Y, diffuse.Z, daylight));
        sky.SetShaderParameter("u_ground_beam", new Vector3(sun.R, sun.G, sun.B) * beam);
        sky.SetShaderParameter("u_ground_shadow_uv", uv);
    }

    private void UpdateAtmosphere(WorldReadout readout, double deltaSec)
    {
        (Meter cPx, Meter cPz) = _world.ProjectedPositionMeters;
        WorldTimeSeconds weatherTime = WorldTimeSeconds.Seconds(_world.Weather.SimTimeSeconds.Seconds());
        RockiesWeatherSample localWeather = _world.Weather.SampleAt(cPx, cPz, Meter.Create(readout.ElevationAslMeters), weatherTime);
        float overcast = (float)Math.Clamp(localWeather.CloudCoverFrac.ToDisplayDouble(), 0.0, 1.0);
        float sunDirX = (float)_world.Weather.SunDirX.ToDisplayDouble();
        float sunDirY = (float)_world.Weather.SunDirY.ToDisplayDouble();
        float sunDirZ = (float)_world.Weather.SunDirZ.ToDisplayDouble();
        double sunElevDeg = Math.Asin(Math.Clamp(sunDirY, -1.0, 1.0)) * (180.0 / Math.PI);
        Palette.Key look = Palette.AtSolarElevation(sunElevDeg, overcast);

        PrecipitationDynamicsSample precipSample = _world.CurrentPrecipitation;
        float precipRate = (float)precipSample.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble();
        float snowFrac = (float)precipSample.SnowFractionFrac.ToDisplayDouble();

        // Direct solar beam transmittance through cloud optical depth + falling precipitation (Kasten & Czeplak 1980; Warren 1982).
        float directBeamFrac = (1.0f - MathF.Pow(Math.Clamp(overcast, 0.0f, 1.0f), 1.8f))
            * MathF.Exp(-MathF.Max(0.0f, precipRate) * 0.35f);
        // Broken cumulus (overcast <= 0.65) keeps 100% blazing Colorado sunlight in clear gaps while per-pixel
        // u_cloud_shadow_tex casts drifting cloud shadows â€” dim global sun ONLY under solid overcast or storm!
        float solidOvercastDim = GodotMath.SmoothStep01(0.65f, 0.96f, overcast);
        float precipDim = 1.0f - MathF.Exp(-MathF.Max(0.0f, precipRate) * 0.35f);
        float globalSunBeamFrac = (1.0f - solidOvercastDim * 0.88f) * (1.0f - precipDim * 0.85f);

        float flashBoost = _lightningVisuals != null ? _lightningVisuals.CurrentFlashBoost : 0.0f;
        bool isThunderstorm = localWeather.ConvectiveStage != ConvectiveStage.None;
        float stormDarkT = isThunderstorm
            ? GodotMath.SmoothStep01(0.30f, 0.85f, overcast)
            : 0.0f;

        LunarState lunar = _world.Weather.CurrentLunarState;
        Vector3 trueSunDir = new Vector3(sunDirX, sunDirY, sunDirZ);
        trueSunDir = trueSunDir.LengthSquared() > 1e-6f ? trueSunDir.Normalized() : Vector3.Up;
        Vector3 moonDir = new Vector3(
            (float)lunar.MoonDirXFrac.ToDisplayDouble(),
            (float)lunar.MoonDirYFrac.ToDisplayDouble(),
            (float)lunar.MoonDirZFrac.ToDisplayDouble());
        moonDir = moonDir.LengthSquared() > 1e-6f ? moonDir.Normalized() : Vector3.Down;
        float moonFlux = (float)Math.Clamp(lunar.RelativeMoonlightFluxFrac.ToDisplayDouble(), 0.0, 1.0);
        float moonVisElev = GodotMath.SmoothStep01(0.02f, 0.16f, moonDir.Y);
        float nightCloudTrans = 1.0f - overcast * 0.85f;
        float effMoonLight = moonFlux * moonVisElev * nightCloudTrans * (1.0f - stormDarkT * 0.80f);

        float sunElev = sunDirY;
        float dayBlend = Mathf.Clamp((sunElev + 0.10f) / 0.18f, 0f, 1f);
        dayBlend = dayBlend * dayBlend * (3f - 2f * dayBlend);
        Vector3 dayDir = new Vector3(
            sunDirX,
            MathF.Max(sunDirY, 0.12f),
            sunDirZ).Normalized();
        Vector3 nightDir = moonDir.Y > 0.02f
            ? new Vector3(moonDir.X, MathF.Max(moonDir.Y, 0.14f), moonDir.Z).Normalized()
            : new Vector3(0.14f, 0.99f, 0.0f).Normalized();
        Vector3 toLight = nightDir.Lerp(dayDir, dayBlend).Normalized();
        if (MathF.Abs(toLight.Y) > 0.99f)
            toLight = new Vector3(0.14f, 0.99f, 0.0f).Normalized();
        _sunLight.Basis = Basis.LookingAt(-toLight, Vector3.Up);
        Color moonlight = new Color(0.66f, 0.76f, 0.96f);
        _sunLight.LightColor = moonlight.Lerp(look.Light, dayBlend);

        float dayEnergy = Mathf.Lerp(0.55f, 1.72f, Mathf.Clamp((sunElev + 0.04f) / 0.64f, 0f, 1f));
        float daySunEnergy = dayEnergy * globalSunBeamFrac;
        // Towering cumulonimbus thunderheads and heavy overcast storms block direct sunlight, while keeping a soft
        // diffuse daytime sky-key floor (~0.16-0.22) across ALL heavy-overcast regimes (blizzards, snowstorms, upslope,
        // monsoon) so foreground trees, rocks, and slopes retain readable 3D form.
        float heavyOvercastT = MathF.Max(stormDarkT, solidOvercastDim);
        if (stormDarkT > 0.001f)
            daySunEnergy *= (1.0f - stormDarkT * 0.82f);
        if (heavyOvercastT > 0.001f)
        {
            float diffuseKeyFloor = Mathf.Lerp(0.14f, 0.18f, Mathf.Clamp((sunElev - 0.04f) / 0.50f, 0f, 1f)) * heavyOvercastT;
            daySunEnergy = MathF.Max(daySunEnergy, diffuseKeyFloor);
        }
        float nightMoonEnergy = 0.38f * effMoonLight;
        _sunLight.LightEnergy = Mathf.Lerp(nightMoonEnergy, daySunEnergy, dayBlend);

        Color flashSkyTint = new Color(0.54f, 0.68f, 0.92f);
        if (flashBoost > 0.005f)
        {
            // Controlled cool electric rim flash without turning a dark storm back into bright midday sun.
            _sunLight.LightColor = _sunLight.LightColor.Lerp(new Color(0.76f, 0.88f, 1.0f), flashBoost * 0.68f);
            _sunLight.LightEnergy += flashBoost * (isThunderstorm ? 0.36f : 0.72f);
        }

        // Soften cast shadows smoothly into diffused storm flat-light under thick cumulonimbus / overcast,
        // and cast crisp silver moonlight shadows on clear bright-moon nights (0 on new moon / moon below horizon).
        float dayShadowOpacity = Mathf.Lerp(0.08f, 1.0f, GodotMath.SmoothStep01(0.08f, 0.55f, globalSunBeamFrac)) * (1.0f - stormDarkT * 0.75f);
        if (heavyOvercastT > 0.001f)
            dayShadowOpacity = MathF.Max(dayShadowOpacity, 0.12f * heavyOvercastT);
        float nightShadowOpacity = Mathf.Lerp(0.0f, 0.72f, effMoonLight);
        float baseShadowOpacity = Mathf.Lerp(nightShadowOpacity, dayShadowOpacity, dayBlend);
        _sunLight.ShadowOpacity = flashBoost > 0.005f
            ? MathF.Max(baseShadowOpacity, Mathf.Lerp(0.18f, isThunderstorm ? 0.34f : 0.75f, flashBoost))
            : baseShadowOpacity;

        // Pass exact world unit vector toward the active directional light and direct-beam fraction for snow radiosity & bounce.
        Vector3 sunDirWorld = _sunLight.Basis.Z.Normalized();
        float sunDirectFrac = sunElev > -0.05f
            ? globalSunBeamFrac * GodotMath.SmoothStep01(-0.05f, 0.08f, sunElev) * (1.0f - stormDarkT * 0.85f)
            : 0.0f;
        _streamer.Assets.TerrainMaterial.SetShaderParameter("u_sun_dir", sunDirWorld);
        _streamer.Assets.TerrainMaterial.SetShaderParameter("u_sun_direct_frac", sunDirectFrac);

        var env = _worldEnv.Environment;
        // [D] Camera gain in stops. Keep the nighttime and storm exposure references.
        float clearDayWeight = dayBlend * globalSunBeamFrac;
        env.TonemapExposure = 0.82f * MathF.Pow(2.0f, 0.55f * clearDayWeight);
        Color clearBlueGreyHaze = new Color(0.50f, 0.64f, 0.82f);
        float stormSnowVeil = Math.Clamp((precipRate / 4.0f) * snowFrac, 0.0f, 1.0f);
        float nightFogScale = Mathf.Lerp(0.045f, 0.18f, effMoonLight);
        float dayFogScale = Mathf.Lerp(nightFogScale, 0.92f, dayBlend);
        Color snowyHaze = new Color(0.80f, 0.85f, 0.91f) * dayFogScale;
        // Authentic dark brooding Rockies cumulonimbus slate-indigo tones (~0.05-0.07 linear) matching storm sky horizon.
        Color stormFogCol = new Color(0.25f, 0.28f, 0.32f) * dayFogScale;
        float stormFogBlend = Math.Clamp(stormDarkT / 0.90f, 0.0f, 1.0f);
        env.FogLightColor = look.Haze
            .Lerp(clearBlueGreyHaze, (1.0f - overcast) * 0.62f * dayBlend)
            .Lerp(snowyHaze, stormSnowVeil * (1.0f - stormDarkT * 0.75f) * 0.72f)
            .Lerp(stormFogCol, stormFogBlend);

        // In heavy overcast/whiteout, blend all 4 sky dome colors smoothly into env.FogLightColor so zenith,
        // sky horizon, ground horizon, and mountain fog form one seamless overcast dome with zero horizon stripe.
        float whiteoutSkyT = GodotMath.SmoothStep01(0.55f, 0.96f, overcast) * (0.55f + 0.45f * stormSnowVeil) * (1.0f - stormDarkT * 0.85f);
        Color fogDome = env.FogLightColor;
        Color thunderheadTop = new Color(0.06f, 0.08f, 0.14f) * dayFogScale;
        Color thunderheadHoriz = new Color(0.14f, 0.17f, 0.23f) * dayFogScale;
        Color baseSkyTop = look.SkyTop.Lerp(fogDome, whiteoutSkyT).Lerp(thunderheadTop, stormDarkT * 0.94f);
        Color baseSkyHoriz = look.SkyHorizon.Lerp(fogDome, whiteoutSkyT).Lerp(thunderheadHoriz, stormDarkT * 0.90f);
        Color skyTopCol = baseSkyTop.Lerp(flashSkyTint, flashBoost * 0.24f);
        Color skyHorizCol = baseSkyHoriz.Lerp(flashSkyTint, flashBoost * 0.16f);
        Color groundHorizCol = look.Haze.Lerp(fogDome, whiteoutSkyT).Lerp(stormFogCol, stormDarkT * 0.92f);
        Color groundBotCol = look.Haze.Darkened(0.45f).Lerp(fogDome, whiteoutSkyT * 0.85f).Lerp(thunderheadTop, stormDarkT * 0.88f);
        float daySkyEnergy = Mathf.Lerp(0.62f, 1.15f, Mathf.Clamp((sunElev + 0.05f) / 0.65f, 0f, 1f))
            * (1.0f - overcast * 0.22f) * (1.0f - stormDarkT * 0.54f);
        // Palette.At already carries dark night/twilight sky colors (0.02..0.19); keep nightSkyEnergy
        // gentle (0.28..0.64) so night & twilight skies are never double-darkened to crushed black.
        float nightSkyEnergy = Mathf.Lerp(0.28f, 0.64f, effMoonLight) * (1.0f - stormDarkT * 0.42f);
        float baseSkyEnergy = Mathf.Lerp(nightSkyEnergy, daySkyEnergy, dayBlend);
        float skyEnergyMult = baseSkyEnergy + flashBoost * 0.22f;

        // The terrain-following spindrift layer renders suspended surface snow.
        // Only falling particles attenuate the entire atmospheric column.
        EnvironmentState atmoEnv = _world.Environment;
        float sigmaClearPerM = (float)PrecipitationPhysics.ComputeClearAirExtinction(
            atmoEnv.RelativeHumidityFrac, atmoEnv.AmbientTempC, elevationAslMeters: Meter.Create(readout.ElevationAslMeters))
            .PerMeter().ToDisplayDouble();
        float sigmaPrecipPerM = (float)precipSample.FallingExtinctionPerMeter.PerMeter().ToDisplayDouble();
        float whiteoutSigmaPerM = 0.00165f * GodotMath.SmoothStep01(0.68f, 0.96f, overcast);
        // [D] 0.45 /m (about 8.7 m Koschmieder visibility) is the whiteout floor.
        env.FogDensity = Math.Clamp(sigmaClearPerM + sigmaPrecipPerM + whiteoutSigmaPerM, 0.000001f, 0.45f);
        // Airlight is the in-scattered horizon sky radiance, so clear air takes the sky colour in the view direction (0.80);
        // under dark storm cloud the fog light colour already equals the storm horizon radiance.
        env.FogAerialPerspective = Mathf.Lerp(0.80f, 0.12f, stormDarkT);
        // Clear-air slant extinction is already integrated in the daytime sky shader.
        env.FogSkyAffect = 1.0f - clearDayWeight;

        if (_skyClouds != null)
        {
            double cWx = cPx.Meters().ToDisplayDouble();
            double cWz = cPz.Meters().ToDisplayDouble();
            float valleyDatumAsl = (float)(readout.ElevationAslMeters - readout.ElevationMeters);
            int flashCount = _lightningVisuals != null
                ? _lightningVisuals.FillActiveCloudFlashes(_activeCloudFlashes, valleyDatumAsl)
                : 0;
            _skyClouds.UpdateFromWeather(
                _world.Weather,
                localWeather,
                cWx,
                cWz,
                readout.ElevationAslMeters,
                readout.ElevationMeters,
                _streamer.OriginXMeters,
                _streamer.OriginZMeters,
                trueSunDir,
                look.Light,
                dayEnergy,
                skyTopCol,
                skyHorizCol,
                groundHorizCol,
                groundBotCol,
                env.FogLightColor,
                env.FogDensity,
                sigmaClearPerM,
                skyEnergyMult,
                stormDarkT,
                flashBoost,
                deltaSec,
                _activeCloudFlashes.AsSpan(0, flashCount));
        }

        float snowCover = SnowCoverFromModelSwe();

        Color stormAmbient = new Color(0.26f, 0.30f, 0.36f);
        Color nightAmbientCol = new Color(0.10f, 0.15f, 0.28f).Lerp(new Color(0.28f, 0.38f, 0.58f), effMoonLight);
        env.AmbientLightColor = nightAmbientCol
            .Lerp(new Color(0.64f, 0.72f, 0.84f), dayBlend)
            .Lerp(stormAmbient, stormFogBlend)
            .Lerp(flashSkyTint, flashBoost * 0.22f);
        float baseDayAmbient = Mathf.Lerp(0.66f, 0.92f, overcast);
        float dayAmbientEnergy = Mathf.Lerp(baseDayAmbient, 0.38f, stormDarkT);
        // Starlight-only pitch dark (0.015) on new moon / below-horizon / heavy clouds up to 0.14 crisp silver moonlight + snow bounce!
        float nightAmbientEnergy = Mathf.Lerp(0.015f, 0.14f, effMoonLight) + snowCover * 0.045f * effMoonLight;
        env.AmbientLightEnergy = Mathf.Lerp(nightAmbientEnergy, dayAmbientEnergy, dayBlend) + flashBoost * 0.14f;
        UpdateGroundReflection(cPx, cPz, trueSunDir, Mathf.Lerp(0.50f, 0.62f, clearDayWeight));
        float snowMelt = Math.Clamp(((float)readout.AmbientTempC + 2.0f) / 8.0f, 0.08f, 1.0f);
        float snowFreshness = Math.Clamp(1.0f - snowMelt * 0.85f, 0.15f, 0.95f);
        if (precipRate > 0.05f && snowFrac > 0.35f)
        {
            float fallBoost = GodotMath.SmoothStep01(0.05f, 1.5f, precipRate) * snowFrac;
            snowFreshness = Math.Clamp(snowFreshness + (0.95f - snowFreshness) * fallBoost, 0.15f, 0.95f);
        }
        if (_snowTracks3D != null && _snowTracks3D.Tuning.SnowFreshness >= 0.0f)
        {
            snowFreshness = Math.Clamp(_snowTracks3D.Tuning.SnowFreshness, 0.0f, 1.0f);
        }
        _streamer.SetSnowCover(snowCover, snowMelt, snowFreshness);
        float synWindDirX = (float)_world.Weather.SynopticWindDirX.ToDisplayDouble();
        float synWindDirZ = (float)_world.Weather.SynopticWindDirZ.ToDisplayDouble();
        _streamer.SetWindState(
            synWindDirX,
            synWindDirZ,
            (float)_world.Weather.WindSpeedMps.Mps().ToDisplayDouble());
        SyncSnowpackLutToStreamer(forceImmediate: deltaSec <= 0.0);

        // Push live storm/overcast/night-attenuated sun & sky lighting uniforms to water, spray, and precipitation shaders.
        static Vector3 ToLinearVec3(Color c)
        {
            Color lin = GodotMath.ToLinearRgb(c);
            return new Vector3(lin.R, lin.G, lin.B);
        }

        Vector3 waterSunDir = _sunLight.Basis.Z.Normalized();
        Vector3 waterSunColor = ToLinearVec3(_sunLight.LightColor) * (_sunLight.LightEnergy * 0.68f);
        Color attenuatedSkyMid = look.SkyMid
            .Lerp(fogDome, whiteoutSkyT)
            .Lerp(thunderheadHoriz.Lerp(thunderheadTop, 0.5f), stormDarkT * 0.92f)
            .Lerp(flashSkyTint, flashBoost * 0.20f);
        float waterSkyScale = Math.Clamp(skyEnergyMult, 0.06f, 1.15f);
        Vector3 skyTopLin = ToLinearVec3(skyTopCol) * waterSkyScale;
        Vector3 skyMidLin = ToLinearVec3(attenuatedSkyMid) * waterSkyScale;
        Vector3 waterSkyZenith = skyTopLin * 0.72f + skyMidLin * 0.28f;
        Vector3 waterSkyHorizon = ToLinearVec3(skyHorizCol) * (0.78f * waterSkyScale);
        Vector3 waterFogColor = ToLinearVec3(env.FogLightColor);
        float waterFogDensity = env.FogDensity;

        PushHydrologyAtmosphereUniforms(
            WildernessAssets.HydrologyWaterMaterial,
            waterSunDir, waterSunColor, waterSkyZenith, waterSkyHorizon, waterFogColor, waterFogDensity);

        // The optical clock includes the world time accepted between fixed steps.
        WorldSeconds flowTime = _world.State.ElapsedSeconds + _world.State.PendingSeconds;
        _dynamicWaterRenderer?.SetFlowTime(flowTime.Seconds().ToDisplayDouble());
        _dynamicWaterRenderer?.SetAtmosphere(
            waterSunDir, waterSunColor, waterSkyZenith, waterSkyHorizon, waterFogColor, waterFogDensity);
        float spraySkySrgbScale = MathF.Pow(waterSkyScale, 1.0f / 2.2f);
        Color spraySkyCol = new Color(
            Math.Clamp(skyHorizCol.R * spraySkySrgbScale, 0.0f, 1.0f),
            Math.Clamp(skyHorizCol.G * spraySkySrgbScale, 0.0f, 1.0f),
            Math.Clamp(skyHorizCol.B * spraySkySrgbScale, 0.0f, 1.0f));
        _turbulenceParticles?.SetAtmosphere(_sunLight.LightColor, spraySkyCol, _sunLight.LightEnergy);

        _windPhase += (float)deltaSec * (1.2f + _weather.Wind * 2.2f);
        if (deltaSec > 0.0)
            _snowLutSyncCooldownSec = Math.Max(0.0, _snowLutSyncCooldownSec - deltaSec);

        // Use terrain+canopy scale wind (CurrentLocalWind) and aloft storm wind (SynopticWind) for 3D precipitation,
        // never point CurrentMicroShelter wind, so ducking behind one trunk shelters the survivor without calming the storm.
        double lwx = _world.CurrentLocalWind.WindXMps.Mps().ToDisplayDouble();
        double lwz = _world.CurrentLocalWind.WindZMps.Mps().ToDisplayDouble();
        double synSpeedMps = _world.Weather.WindSpeedMps.Mps().ToDisplayDouble();
        double swx = synWindDirX * synSpeedMps;
        double swz = synWindDirZ * synSpeedMps;

        // Multiple-scattering cloud/snow diffuse sky boost keeps snowflakes bright in overcast flat-light.
        float precipDiffuseGain = sunElev > -0.05f ? (1.0f + overcast * 0.45f) : 1.0f;
        // Upper-hemisphere storm radiance used by the sky cubemap, in scene-linear units.
        float stormSkyWeight = GodotMath.SmoothStep01(-0.07f, 0.10f, sunElev) * stormDarkT;
        Vector3 stormSkyDiffuse = new Vector3(0.045f, 0.052f, 0.065f) * stormSkyWeight;
        Vector3 camForward = -_camera.GlobalTransform.Basis.Z;
        _cachedSnowMeltForParticles = snowMelt;
        _precipitation3D?.UpdatePrecipitation(
            precipSample,
            _camera.GlobalPosition,
            camForward,
            _streamer.OriginXMeters,
            _streamer.OriginZMeters,
            (float)lwx,
            (float)lwz,
            (float)swx,
            (float)swz,
            waterSunDir,
            waterSunColor,
            waterSkyZenith.Max(stormSkyDiffuse) * precipDiffuseGain,
            waterSkyHorizon.Max(stormSkyDiffuse) * precipDiffuseGain,
            waterFogDensity,
            deltaSec,
            paused: deltaSec <= 0.0,
            sampleSurfaceMeters: _samplePrecipSurfaceDelegate ??= SamplePrecipitationSurfaceFast,
            collectObstacles: _collectPrecipObstaclesDelegate ??= CollectPrecipObstaclesFast,
            snowRevision: _world.Weather.SnowpackRevision);

        bool hasAnyLocalSnow = _world.CurrentSnowSupport.SnowDepthMeters > Meter.Create(0.002)
            || _world.SnowTracks.ActiveTrackCount > 0;
        if (hasAnyLocalSnow || _wasLocalSnowActive)
        {
            (Meter trackPx, Meter trackPz) = _world.ProjectedPositionMeters;
            _sampleTerrainElevationDelegate ??= SampleTerrainElevationNonSolvingMeters;
            _snowTracks3D?.Update(
                _world.SnowTracks,
                trackPx.Meters().ToDisplayDouble(),
                trackPz.Meters().ToDisplayDouble(),
                _streamer.OriginXMeters,
                _streamer.OriginZMeters,
                _streamer.Assets.TerrainMaterial,
                _sampleTerrainElevationDelegate);
            if (_snowClods3D != null)
            {
                _snowClods3D.Visible = hasAnyLocalSnow;
                _snowClods3D.SetSunDirection(sunDirWorld);
                _snowClods3D.Update(
                    _world.SnowTracks,
                    trackPx.Meters().ToDisplayDouble(),
                    trackPz.Meters().ToDisplayDouble(),
                    _streamer.OriginXMeters,
                    _streamer.OriginZMeters,
                    _sampleSnowSurfaceYDelegate ??= SampleSolidSnowSurfaceYMetersFast,
                    snowFreshness,
                    _snowTracks3D,
                    _sampleSnowCanopyShadeDelegate ??= SampleSnowCanopyShadeFast);
            }
            if (_snowDeformMesh3D != null)
            {
                _snowDeformMesh3D.Visible = hasAnyLocalSnow && _snowTracks3D?.HasNearDeformation == true;
                if (hasAnyLocalSnow)
                {
                    _snowDeformMesh3D.SetAtmosphere(sunDirWorld, sunDirectFrac, snowFreshness, snowMelt);
                    _snowDeformMesh3D.SetClodShadowEnabled(_snowClods3D != null && _snowClods3D.Tuning.Enabled);
                    _snowDeformMesh3D.Update(
                        trackPx.Meters().ToDisplayDouble(),
                        trackPz.Meters().ToDisplayDouble(),
                        _streamer.OriginXMeters,
                        _streamer.OriginZMeters,
                        _snowTracks3D,
                        _streamer.Assets.TerrainMaterial,
                        _sampleSnowDeformSurfaceDelegate ??= SampleSnowDeformBaseSurfaceFast, _streamer, _clipmapUploader.UploadRevision);
                }
                else
                {
                    _snowDeformMesh3D?.ReleaseTerrain();
                }
            }
            _wasLocalSnowActive = hasAnyLocalSnow;
        }
        else
        {
            if (_snowDeformMesh3D != null && _snowDeformMesh3D.Visible)
                _snowDeformMesh3D.Visible = false;
            if (_snowClods3D != null && _snowClods3D.Visible)
                _snowClods3D.Visible = false;
            _snowDeformMesh3D?.ReleaseTerrain();
        }
    }

    private static void PushHydrologyAtmosphereUniforms(
        ShaderMaterial mat,
        Vector3 sunDir,
        Vector3 sunColor,
        Vector3 skyZenith,
        Vector3 skyHorizon,
        Vector3 fogColor,
        float fogDensity)
    {
        if (mat == null) return;
        mat.SetShaderParameter("u_sun_dir", sunDir);
        mat.SetShaderParameter("u_sun_color", sunColor);
        mat.SetShaderParameter("u_sky_zenith", skyZenith);
        mat.SetShaderParameter("u_sky_horizon", skyHorizon);
        mat.SetShaderParameter("u_fog_color", fogColor);
        mat.SetShaderParameter("u_fog_density", fogDensity);
    }

    private void ReadControls(double deltaSec)
    {
        if (_watershedOverlay.IsGameplayMapOpen)
        {
            if (JustPressed(Key.M) || JustPressed(Key.Escape))
            {
                _watershedOverlay.CloseGameplayMap();
                _keyWasDown[Key.Escape] = Input.IsKeyPressed(Key.Escape);
                _keyWasDown[Key.M] = Input.IsKeyPressed(Key.M);
                ShowNotice("watershed map closed");
            }
            return;
        }

        if (JustPressed(Key.M))
        {
            (Meter mpx, Meter mpz) = _world.ProjectedPositionMeters;
            bool open = _watershedOverlay.ToggleGameplayMap(_world.Terrain, mpx, mpz);
            if (open)
            {
                SetMouseLocked(false);
                _dragLooking = false;
                _waterBrushHeld = false;
            }
            ShowNotice(open ? "watershed map open (M or Esc to close)" : "watershed map closed");
        }
        if (JustPressed(Key.X))
        {
            (Meter px, Meter pz) = _world.ProjectedPositionMeters;
            var near = _world.Cells.FindNearestFeature(px, pz, Meter.Create(10.0));
            if (near is { } found)
            {
                WorldFeature feat = found.Feature;
                string detail = !string.IsNullOrWhiteSpace(feat.Summary)
                    ? feat.Summary
                    : string.Create(CultureInfo.InvariantCulture,
                        $"{feat.EcoGuild?.ToString() ?? feat.Kind.ToString()} ({feat.HeightMeters.Meters().ToDisplayDouble():0.0} m)");
                ShowNotice(detail);
            }
            else
            {
                ShowNotice("nothing close enough to inspect (within 33 ft)");
            }
        }
        if (JustPressed(Key.Tab) || JustPressed(Key.I))
        {
            _hud.ToggleInspector();
            if (_hud.InspectorOpen) SetMouseLocked(false);
        }
        if (JustPressed(Key.V))
        {
            bool muted = _audio.ToggleMute();
            ShowNotice(muted ? "sound muted" : "sound on");
        }
        if (JustPressed(Key.Key0) || JustPressed(Key.Backspace))
        {
            _paused = !_paused;
            ShowNotice(_paused ? "paused" : "resumed");
        }
        if (JustPressed(Key.P))
        {
            _customPackKg = -1.0;
            _packIndex = (_packIndex + 1) % PackPresetsKg.Length;
            _audio.PlayCloth();
            ShowNotice(CurrentPackKg() > 0.5 ? $"pack: {CurrentPackKg() * 2.20462262:0} lb" : "pack removed");
        }
        if (JustPressed(Key.C))
        {
            _carrying = !_carrying;
            ShowNotice(_carrying ? "picked up 44 lb water can" : "set water can down");
        }
        if (JustPressed(Key.E))
        {
            PerformResult ate = _world.Body.Perform(new Eat(EnergyKcal.Kcal(Fraction.Of(MealKcal))));
            if (ate.Performed) _audio.PlayEat();
            ShowNotice(ate.Performed ? $"ate {MealKcal:0} kcal meal" : ate.RefusalReason);
        }
        if (JustPressed(Key.Q))
        {
            bool salted = Input.IsKeyPressed(Key.Shift);
            PerformResult drank = _world.Body.Perform(new Drink(
                VolumeL.L(DrinkWaterL),
                salted ? MassKg.From(Kilogram.Create(ElectrolyteSodiumKg)) : MassKg.Zero));
            if (drank.Performed) _audio.PlayDrink();
            double flOz = DrinkWaterL * 33.8140227;
            ShowNotice(drank.Performed
                ? (salted ? $"drank {flOz:0} fl oz electrolyte water (+500 mg Na)" : $"drank {flOz:0} fl oz water")
                : drank.RefusalReason);
        }
        if (JustPressed(Key.G))
        {
            _clothingIndex = (_clothingIndex + 1) % ClothingPresets.Length;
            ApplyClothingPreset();
            _audio.PlayCloth();
            var kit = ClothingPresets[_clothingIndex];
            ShowNotice($"gear: {kit.Name} ({kit.DryClo:0.00} clo)");
        }
        if (JustPressed(Key.F2))
        {
            bool nextLock = !_mouseLocked;
            SetMouseLocked(nextLock);
            if (!nextLock)
            {
                _dragLooking = false;
                _waterBrushHeld = false;
            }
            ShowNotice(nextLock ? "mouse look on (Esc for menu)" : "cursor free (F2 or click view to look)");
        }
        if (JustPressed(Key.K))
        {
            int idx = FindEnvWeatherPresetIndex(_world.Weather.Override);
            int nextIdx = (idx + 1) % EnvWeatherPresets.Length;
            ApplyEnvWeatherPreset(EnvWeatherPresets[nextIdx].Override, showNotice: true);
        }
        bool ctrlHeld = Input.IsKeyPressed(Key.Ctrl);

        if (JustPressed(Key.F4))
        {
            float[] seasonDays = { 15f, 121f, 201f, 274f }; // Jan 15, May 1, Jul 20, Oct 1
            float curDoy = (float)_world.Weather.DayOfYear.ToDisplayDouble();
            int nextSeasonIdx = 0;
            for (int i = 0; i < seasonDays.Length; i++)
            {
                if (curDoy < seasonDays[i] - 5f)
                {
                    nextSeasonIdx = i;
                    break;
                }
            }
            float curHour = (float)_world.Weather.HourOfDay.Hours().ToDisplayDouble();
            ShowNotice($"updating season: {CalendarMonthNames[GetMonthIndexFromDoy(seasonDays[nextSeasonIdx])]}...");
            StartBackgroundSeasonJump(seasonDays[nextSeasonIdx], curHour, closeMenuOnDone: false);
        }
        if (JustPressed(Key.Bracketleft))
        {
            _tempOffsetC = Math.Clamp(_tempOffsetC - 5.0, -35.0, 35.0);
            _world.WeatherTempOffsetC = TempC.C(_tempOffsetC);
            UpdateWorldEnvironment();
            double airC = _world.Environment.AmbientTempC.Celsius().ToDisplayDouble();
            double airF = airC * 9.0 / 5.0 + 32.0;
            ShowNotice($"air temp: {airF:+0;-0;0} Â°F ({airC:+0;-0;0} Â°C)");
        }
        if (JustPressed(Key.Bracketright))
        {
            _tempOffsetC = Math.Clamp(_tempOffsetC + 5.0, -35.0, 35.0);
            _world.WeatherTempOffsetC = TempC.C(_tempOffsetC);
            UpdateWorldEnvironment();
            double airC = _world.Environment.AmbientTempC.Celsius().ToDisplayDouble();
            double airF = airC * 9.0 / 5.0 + 32.0;
            ShowNotice($"air temp: {airF:+0;-0;0} Â°F ({airC:+0;-0;0} Â°C)");
        }
        if (JustPressed(Key.F))
        {
            bool nowAmbient = _world.FoodFraction.Fraction().ToDisplayDouble() <= 0.05;
            _world.FoodFraction = nowAmbient ? FoodFraction.Full : FoodFraction.Fraction(0.0);
            _world.AmbientHydration = nowAmbient;
            ShowNotice(nowAmbient ? "mode: ambient fed & hydrated" : "mode: real food & water");
        }
        if (JustPressed(Key.Space))
        {
            PerformResult jumped = _world.Body.Perform(new Jump(), new SimContext
            {
                SurfaceName = _world.SurfaceName,
                FoodFraction = _world.FoodFraction,
                HourOfDay = _world.HourOfDay,
            }, WorldHours.Zero);
            if (jumped.Performed) _audio.PlayJump();
            ShowNotice(jumped.Performed ? "jumped (-5% legs tank)" : jumped.RefusalReason);
        }

        if (JustPressed(Key.F5))
        {
            _waterTool = (DynamicWaterTool)(((int)_waterTool + 1) % 6);
            _waterBrushHeld = false;
            ShowNotice($"water tool: {FormatWaterToolName(_waterTool)}");
        }
        if (JustPressed(Key.F6))
        {
            _waterLogAngleDeg = (_waterLogAngleDeg + 15f) % 360f;
            ShowNotice($"log angle: {_waterLogAngleDeg:0}Â°");
        }
        if (JustPressed(Key.F7))
        {
            _waterLogUnderGapFrac = _waterLogUnderGapFrac > 0.05 ? 0.0 : 0.25;
            ShowNotice(_waterLogUnderGapFrac > 0.05 ? "log under-gap: 0.25 (leaky)" : "log under-gap: 0.0 (tight dam)");
        }
        if (JustPressed(Key.F8))
        {
            _dynamicWaterRenderer.DebugOverlayVisible = !_dynamicWaterRenderer.DebugOverlayVisible;
            ShowNotice(_dynamicWaterRenderer.DebugOverlayVisible
                ? "dynamic water debug overlay: on"
                : "dynamic water debug overlay: off");
        }

        if (!ctrlHeld)
        {
            if (JustPressed(Key.Key1)) _presetIndex = 0;
            if (JustPressed(Key.Key2)) _presetIndex = 1;
            if (JustPressed(Key.Key3)) _presetIndex = 2;
            if (JustPressed(Key.Key4)) _presetIndex = 3;
            if (JustPressed(Key.Key5)) _presetIndex = 4;
        }

        if (JustPressed(Key.T))
        {
            _cruise = !_cruise;
            if (_cruise && _presetIndex == 0) _presetIndex = 2;
            ShowNotice(_cruise ? "cruise walk on" : "cruise walk off");
        }
        if (JustPressed(Key.Z))
        {
            _cruise = false;
            _world.SleepUntil(
                _world.HourOfDay.HoursLater(WorldHours.Hours(8.0)),
                CurrentCarryKg(), CurrentPackLoad());
            ShowNotice("sleeping 8 hours");
            return;
        }
        if (JustPressed(Key.R))
        {
            _cruise = false;
            _world.RestUntil(GroupKind.Legs, ReserveTankPct.Pct(60.0), CurrentPackLoad());
            ShowNotice("resting until legs tank reaches 60%");
            return;
        }

        if (JustPressed(Key.Equal) || JustPressed(Key.KpAdd)) ScaleTime(1);
        if (JustPressed(Key.Minus) || JustPressed(Key.KpSubtract)) ScaleTime(-1);

        // Arrow keys also rotate/pitch smoothly (handy on laptop trackpads while holding WASD).
        float turnInput = (Input.IsKeyPressed(Key.Left) ? 1f : 0f)
            - (Input.IsKeyPressed(Key.Right) ? 1f : 0f);
        float pitchInput = (Input.IsKeyPressed(Key.Up) ? 1f : 0f)
            - (Input.IsKeyPressed(Key.Down) ? 1f : 0f);
        if (turnInput != 0f || pitchInput != 0f)
        {
            float dt = (float)Math.Min(deltaSec, 0.1);
            _yawRad += turnInput * KeyTurnRadPerSec * dt;
            _pitchRad = Mathf.Clamp(
                _pitchRad + pitchInput * (KeyTurnRadPerSec * 0.7f) * dt,
                Mathf.DegToRad(CameraMinPitchDeg),
                Mathf.DegToRad(CameraMaxPitchDeg));
            _world.SetHeading(Fraction.Of(_yawRad));
        }

        // WASD relative to facing yaw (skip while Ctrl is held so Ctrl+S etc. don't move the survivor).
        float forward = ctrlHeld ? 0f : (Input.IsKeyPressed(Key.W) ? 1f : 0f) - (Input.IsKeyPressed(Key.S) ? 1f : 0f);
        float strafe = ctrlHeld ? 0f : (Input.IsKeyPressed(Key.D) ? 1f : 0f) - (Input.IsKeyPressed(Key.A) ? 1f : 0f);

        if (forward != 0f || strafe != 0f)
        {
            _cruise = false;
            ApplyMovementVector(strafe, forward);
        }
        else if (_cruise)
        {
            ApplyMovementVector(0f, 1f);
        }
        else if (!_world.IsSleeping && !_world.IsResting)
        {
            _world.SetIdle(CurrentCarryKg(), CurrentPackLoad());
        }
    }

    private void ApplyMovementVector(float localRight, float localForward)
    {
        // Forward when yaw=0 is (0, -1); right is (1, 0).
        float sinY = MathF.Sin(_yawRad);
        float cosY = MathF.Cos(_yawRad);
        float worldX = localRight * cosY - localForward * sinY;
        float worldZ = -localRight * sinY - localForward * cosY;

        double paceMps = PresetSpeedMps();
        if (paceMps <= 1e-6)
        {
            _world.SetIdle(CurrentCarryKg(), CurrentPackLoad());
            return;
        }

        _world.SetMovement(
            SpeedMps.Create(Meter.Create(paceMps), Second.Create(1.0)),
            Fraction.Of(worldX),
            Fraction.Of(worldZ),
            CurrentCarryKg(),
            CurrentPackLoad());
    }

    private void SetMouseLocked(bool locked)
    {
        _mouseLocked = locked;
        _ignoringWarp = false;
        _lastMousePos = null;
        Input.MouseMode = locked
            ? Input.MouseModeEnum.ConfinedHidden
            : Input.MouseModeEnum.Visible;
    }

    private void ApplyClothingPreset()
    {
        var kit = ClothingPresets[_clothingIndex];
        _world.Body.State.Clothing.DryInsulationClo = Fraction.Of(kit.DryClo);
        _world.Body.State.Clothing.WindproofFrac = Fraction.Of(kit.Windproof);
        _world.Body.State.Clothing.WaterproofFrac = Fraction.Of(kit.Waterproof);
    }

    private void SyncSnowpackLutToStreamer(bool forceImmediate)
    {
        int rev = _world.Weather.SnowpackRevision;
        if (forceImmediate || (rev != _lastSnowpackRevision && _snowLutSyncCooldownSec <= 0.0))
        {
            _streamer.UpdateSnowpackLut(_world.Weather);
            _lastSnowpackRevision = rev;
            _snowLutSyncCooldownSec = 0.25;
        }
    }

    private void UpdateWorldEnvironment(bool useRawElevation = false, bool forceSync = false)
    {
        if (useRawElevation)
            SyncEnvironmentFromRawElevation();
        else if (forceSync)
            _world.ForceSyncDynamicEnvironmentNow();
        else if (_localTerrainError == null)
            _world.SyncDynamicEnvironment();
        SyncSeasonalFoliageUniforms(useRawElevation);
        double precipMmH = _world.Weather.PrecipRateMmPerHour.ToDisplayDouble();
        double rainFrac = _world.Weather.SampleRainFrac(_world.Environment.AmbientTempC).ToDisplayDouble();
        double dynWindMps = _world.Environment.WindSpeedMps.Mps().ToDisplayDouble();

        if (_world.Weather.Override == RockiesWeatherOverride.AlpineBlizzard)
        {
            _weather = new WeatherState(WeatherKind.Snow, 1.0f);
        }
        else if (_world.Weather.Override == RockiesWeatherOverride.SummerMonsoonStorm
            || _world.Weather.CurrentRegime == RockiesWeatherRegime.SummerMonsoonStorm)
        {
            float intensity = (float)Math.Clamp(precipMmH / 18.0, 0.55, 1.0);
            _weather = new WeatherState(WeatherKind.Storm, intensity);
        }
        else if (_world.Weather.Override == RockiesWeatherOverride.WindyRidge)
        {
            _weather = new WeatherState(WeatherKind.Wind, 0.95f);
        }
        else if (precipMmH > 0.1)
        {
            if (rainFrac < 0.35)
            {
                float intensity = (float)Math.Clamp(precipMmH / 6.0, 0.25, 1.0);
                _weather = new WeatherState(WeatherKind.Snow, intensity);
            }
            else if (_world.Weather.CurrentRegime == RockiesWeatherRegime.SummerMonsoonStorm
                || (dynWindMps >= 11.0 && precipMmH >= 8.0))
            {
                float intensity = (float)Math.Clamp(precipMmH / 24.0, 0.40, 1.0);
                _weather = new WeatherState(WeatherKind.Storm, intensity);
            }
            else
            {
                float intensity = (float)Math.Clamp(precipMmH / 10.0, 0.25, 1.0);
                _weather = new WeatherState(WeatherKind.Rain, intensity);
            }
        }
        else if (dynWindMps >= 6.5)
        {
            float intensity = (float)Math.Clamp((dynWindMps - 4.0) / 10.0, 0.25, 1.0);
            _weather = new WeatherState(WeatherKind.Wind, intensity);
        }
        else
        {
            _weather = WeatherState.Clear;
        }

        if (_showcase?.Script.WeatherIntensity is double scWi && double.IsFinite(scWi) && _weather.Kind != WeatherKind.Clear)
        {
            _weather = new WeatherState(_weather.Kind, (float)Math.Clamp(scWi, 0.0, 1.0));
        }
    }

    private void SyncSeasonalFoliageUniforms(bool useRawElevation)
    {
        if (_streamer == null || _streamer.Assets == null)
            return;

        float doy = Math.Clamp((float)_world.Weather.DayOfYear.ToDisplayDouble(), 1.0f, 365.0f);

        // Colorado Front Range (2,700-3,200 m) deciduous phenology fallback when Ecohydrology cell is unavailable,
        // plus spring/autumn chromatic tint curves:
        float aspenSpringRamp = GodotMath.SmoothStep01(106.0f, 162.0f, doy);
        float aspenAutumnDrop = 1.0f - GodotMath.SmoothStep01(258.0f, 300.0f, doy);
        float aspenLeafFrac = Math.Clamp(aspenSpringRamp * aspenAutumnDrop, 0.0f, 1.0f);
        float aspenSpringFrac = GodotMath.SmoothStep01(104.0f, 122.0f, doy) * (1.0f - GodotMath.SmoothStep01(148.0f, 176.0f, doy));
        float aspenAutumnFrac = GodotMath.SmoothStep01(240.0f, 270.0f, doy) * (1.0f - GodotMath.SmoothStep01(306.0f, 322.0f, doy));

        float shrubSpringRamp = GodotMath.SmoothStep01(100.0f, 154.0f, doy);
        float shrubAutumnDrop = 1.0f - GodotMath.SmoothStep01(260.0f, 304.0f, doy);
        float shrubLeafFrac = Math.Clamp(shrubSpringRamp * shrubAutumnDrop, 0.0f, 1.0f);
        float shrubSpringFrac = GodotMath.SmoothStep01(98.0f, 118.0f, doy) * (1.0f - GodotMath.SmoothStep01(142.0f, 168.0f, doy));
        float shrubAutumnFrac = GodotMath.SmoothStep01(242.0f, 272.0f, doy) * (1.0f - GodotMath.SmoothStep01(308.0f, 324.0f, doy));

        float springGreen = GodotMath.SmoothStep01(115.0f, 165.0f, doy);
        float autumnCure = GodotMath.SmoothStep01(215.0f, 282.0f, doy);
        float grassCuringFrac = Math.Clamp(0.90f - 0.76f * springGreen + 0.74f * autumnCure, 0.10f, 0.95f);
        float wildflowerBloomFrac = GodotMath.SmoothStep01(124.0f, 162.0f, doy) * (1.0f - GodotMath.SmoothStep01(246.0f, 276.0f, doy));

        if (!useRawElevation)
        {
            (Meter px, Meter pz) = _world.ProjectedPositionMeters;
            int subX = WorldGrid.WorldToCoord(WorldGridLevel.L3, px);
            int subZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, pz);
            if (_world.Terrain.HasEcohydrologyCell(subX, subZ))
            {
                EcoCellFeaturesView eco = _world.Terrain.GetCellFeatures(subX, subZ, materializeIfCompacted: false);
                WorldTimeSeconds worldNow = WorldTimeSeconds.Seconds(_world.Weather.SimTimeSeconds.Seconds());
                if (eco.LastUpdatedWorldTime > _world.Terrain.Ecohydrology.WaterYearStartWorldTime
                    && worldNow.SignedDeltaSeconds(eco.LastUpdatedWorldTime).Abs().ToDisplayDouble() <= 3.0 * 86400.0)
                {
                    aspenLeafFrac = Math.Clamp((float)eco.GuildPhenology[PlantGuild.QuakingAspen].ToDisplayDouble(), 0.0f, 1.0f);
                    shrubLeafFrac = Math.Clamp((float)eco.GuildPhenology[PlantGuild.RiparianShrub].ToDisplayDouble(), 0.0f, 1.0f);
                    grassCuringFrac = Math.Clamp((float)eco.GrassCuringFrac.ToDisplayDouble(), 0.08f, 0.96f);
                }
            }
        }

        _streamer.SetSeasonalFoliageState(
            aspenLeafFrac,
            aspenAutumnFrac,
            aspenSpringFrac,
            shrubLeafFrac,
            shrubAutumnFrac,
            shrubSpringFrac,
            grassCuringFrac,
            wildflowerBloomFrac);
    }

    private void AdvanceToHourOfDay(double targetHour)
    {
        double wrapped = ((targetHour % 24.0) + 24.0) % 24.0;
        _world.SetWeatherHourOfDayWithinCurrentDay(HourOfDay.Hours(wrapped));
        _world.State.HourOfDay = HourOfDay.Hours(wrapped);
    }

    private void ParseArgs()
    {
        string[] raw = OS.GetCmdlineUserArgs();
        for (int i = 0; i < raw.Length; i++)
        {
            string arg = raw[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal)) continue;
            int eq = arg.IndexOf('=');
            if (eq > 0) _args[arg[..eq]] = arg[(eq + 1)..];
            else if (i + 1 < raw.Length && !raw[i + 1].StartsWith("--", StringComparison.Ordinal))
                _args[arg] = raw[++i];
            else
                _args[arg] = "1";
        }
    }

    private async void SaveShotAndQuit()
    {
        string path = _shotPath;
        _shotPath = "";
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        Image shot = GetViewport().GetTexture().GetImage();
        if (path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase))
            shot.SaveJpg(path, 0.86f);
        else
            shot.SavePng(path);
        GetTree().Quit();
    }

    // -------------------------------------------------------------------------
    // Live dev-bridge hooks (used only when --live-bridge is active)
    // -------------------------------------------------------------------------

    internal WildernessAssets BridgeAssets => _isSnowBench ? _snowBench.Assets : _streamer.Assets;
    internal DynamicWaterField BridgeDynamicWater => _world.Terrain.DynamicWater;
    internal TerrainStreamer3D.PlacementTuning BridgeGetTuning() => _isSnowBench ? new TerrainStreamer3D.PlacementTuning() : _streamer.Tuning;
    internal Vector3 BridgeLookForward() => _isSnowBench ? _snowBench.LookForward() : LookForward3D();
    internal Vector3 BridgeWorldToLocal(double wx, double wy, double wz) => _isSnowBench ? new Vector3((float)wx, (float)wy, (float)wz) : _streamer.WorldToLocal(wx, wy, wz);

    internal void BridgeGetOriginXZ(out double ox, out double oz)
    {
        if (_isSnowBench || _streamer == null)
        {
            ox = 0.0;
            oz = 0.0;
            return;
        }
        ox = _streamer.OriginXMeters;
        oz = _streamer.OriginZMeters;
    }

    internal float BridgeSampleTerrainY(double wx, double wz)
        => _isSnowBench
            ? (float)_snowBench.SampleSurfaceYMeters(wx, wz)
            : (float)SampleTerrainElevationNonSolvingMeters(wx, wz);

    private float SampleNearbyStreamAudioGain()
    {
        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        float dynBoost = _turbulenceParticles != null
            ? _turbulenceParticles.ComputeNearbyAudioBoost(
                px.Meters().ToDisplayDouble(), pz.Meters().ToDisplayDouble())
            : 0.0f;

        // Kinetic power through each live 2 m face (0.5 rho h dx v^3).
        // Apply distance loss and convert received power to audio amplitude.
        double x = px.Meters().ToDisplayDouble(), z = pz.Meters().ToDisplayDouble();
        double step = UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble();
        const double radiusM = 28; // [D] audible sampling range
        double powerW = 0;
        for (double dz = -radiusM; dz <= radiusM; dz += step)
        for (double dx = -radiusM; dx <= radiusM; dx += step)
        {
            double distanceSq = dx*dx + dz*dz;
            if (distanceSq >= radiusM*radiusM) continue;
            if (!_world.Terrain.TrySampleUnified2mSurfaceWater(Meter.Create(x+dx), Meter.Create(z+dz),
                    out var depth, out var speed, out _, out _)) continue;
            double h = depth.Meters().ToDisplayDouble(), v = speed.Mps().ToDisplayDouble();
            if (h <= 0 || v <= 0) continue;
            double attenuation = (1.0 - distanceSq/(radiusM*radiusM))/(1.0 + distanceSq/(step*step));
            powerW += 0.5 * 1000.0 * h * step * v*v*v * attenuation;
        }
        const double referencePowerW = 250; // [D] field recording gain calibration
        double amplitude = Math.Sqrt(powerW/(powerW + referencePowerW));
        return Math.Clamp((float)amplitude + dynBoost, 0.0f, 1.0f);
    }

    internal void BridgeGetPlayerWorldXZ(out double wx, out double wz)
    {
        if (_isSnowBench)
        {
            wx = _snowBench.CameraXMeters;
            wz = _snowBench.CameraZMeters;
            return;
        }
        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        wx = px.Meters().ToDisplayDouble();
        wz = pz.Meters().ToDisplayDouble();
    }

    internal object BridgeGetStatus(int stagedPropCount)
    {
        if (_isSnowBench)
        {
            return new
            {
                ok = true,
                mode = "snow_bench",
                x = _snowBench.CameraXMeters,
                z = _snowBench.CameraZMeters,
                elevation_m = _snowBench.SampleSurfaceYMeters(_snowBench.CameraXMeters, _snowBench.CameraZMeters),
                surface = "snow",
                yaw_deg = _snowBench.YawDeg,
                pitch_deg = _snowBench.PitchDeg,
                hour = _snowBench.SunHour,
                fps = Engine.GetFramesPerSecond(),
                staged_props = stagedPropCount,
                snow_clods_visible = _snowBench.Clods3D.VisibleClodCount,
                shader_targets = new[] { "terrain", "snow_deform", "snow_clods" },
            };
        }

        WorldReadout r = Readout();
        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        DynamicWaterField dynamicWater = _world.Terrain.DynamicWater;
        double invCount = _perfFrameCount > 0 ? 1.0 / _perfFrameCount : 0.0;
        LunarState bridgeLunar = _world.Weather.CurrentLunarState;
        double mx = bridgeLunar.MoonDirXFrac.ToDisplayDouble();
        double my = bridgeLunar.MoonDirYFrac.ToDisplayDouble();
        double mz = bridgeLunar.MoonDirZFrac.ToDisplayDouble();
        var convBuf = new ConvectiveCloudCellInfo[6];
        int convN = _world.Weather.FillActiveConvectiveCells(px, pz, WorldTimeSeconds.Seconds(_world.Weather.SimTimeSeconds.Seconds()), convBuf);
        var convList = new object[convN];
        double curWx = px.Meters().ToDisplayDouble();
        double curWz = pz.Meters().ToDisplayDouble();
        for (int ci = 0; ci < convN; ci++)
        {
            double cx = convBuf[ci].CenterXMeters.Meters().ToDisplayDouble();
            double cz = convBuf[ci].CenterZMeters.Meters().ToDisplayDouble();
            double cdx = cx - curWx;
            double cdz = cz - curWz;
            convList[ci] = new
            {
                center_x = Math.Round(cx, 1),
                center_z = Math.Round(cz, 1),
                dist_m = Math.Round(Math.Sqrt(cdx * cdx + cdz * cdz), 1),
                yaw_deg = Math.Round(Math.Atan2(-cdx, -cdz) * (180.0 / Math.PI), 1),
                core_r_m = Math.Round(convBuf[ci].CoreRadiusMeters.Meters().ToDisplayDouble(), 1),
                stage = convBuf[ci].Stage.ToString(),
                peak_mm_h = Math.Round(convBuf[ci].PeakPrecipMmPerHour.MmPerHour().ToDisplayDouble(), 1),
            };
        }
        var liveWater = _gpuWatershed?.LiveWater;
        var liveWork = _gpuWatershed?.LiveWork ?? default;
        var station = dynamicWater.SampleNaturalPointWater(px,pz,liveWater);
        object ReadWetSection()
        {
            double u = station.FlowDirX.ToDisplayDouble(), v = station.FlowDirZ.ToDisplayDouble();
            double length = Math.Sqrt(u*u + v*v);
            if (!station.IsSubmerged || length < 1e-6) return new { available = false };
            u /= length;
            v /= length;
            const double step = 0.25;
            double width = 0, area = 0, peak = 0, flux = 0;
            bool truncated = false;
            for (int side = -1; side <= 1; side += 2)
            for (int k = side < 0 ? 0 : 1; k <= 60; k++)
            {
                double offset = side * k * step;
                var sample = k == 0 ? station : dynamicWater.SampleNaturalPointWater(
                    Meter.Create(curWx - v*offset), Meter.Create(curWz + u*offset),liveWater);
                double depth = sample.WaterDepthMeters.Meters().ToDisplayDouble();
                if (depth <= 0.005) break;
                truncated |= k == 60;
                width += step;
                area += depth * step;
                peak = Math.Max(peak, depth);
                flux += depth * step * sample.CurrentSpeedMps.Mps().ToDisplayDouble()
                    * (u*sample.FlowDirX.ToDisplayDouble() + v*sample.FlowDirZ.ToDisplayDouble());
            }
            return new { available = area > 0, truncated, width_m = width, area_m2 = area,
                mean_depth_m = width > 0 ? area/width : 0, peak_depth_m = peak,
                mean_speed_mps = area > 0 ? flux/area : 0, flux_m3s = flux, u, v };
        }
        // ViewportTexture dimensions include canvas stretch. Inspect the GPU allocation directly.
        var device = RenderingServer.GetRenderingDevice();
        var target = device != null
            ? RenderingServer.TextureGetRdTexture(GetViewport().GetTexture().GetRid()) : default;
        using var format = target.IsValid ? device.TextureGetFormat(target) : null;
        return new
        {
            ok = true,
            x = curWx,
            z = curWz,
            elevation_m = r.ElevationMeters,
            elevation_asl_m = r.ElevationAslMeters,
            surface = r.SurfaceName,
            grade_pct = r.ActualGradePct,
            camera_y_m = _camera.GlobalPosition.Y,
            fog_density_per_m = _worldEnv.Environment.FogDensity,
            spindrift_extinction_per_m = _world.CurrentPrecipitation.BlowingExtinctionPerMeter.PerMeter().ToDisplayDouble(),
            ground_grade_pct = _world.Terrain.SteepnessPctAt(px, pz).Percent().ToDisplayDouble(),
            yaw_deg = Mathf.RadToDeg(_yawRad),
            pitch_deg = Mathf.RadToDeg(_pitchRad),
            hour = _world.HourOfDay.Hours().ToDisplayDouble(),
            weather_regime = _world.Weather.CurrentRegime.ToString(),
            precipitation_mm_h = _world.CurrentPrecipitation.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble(),
            snow_fraction = _world.CurrentPrecipitation.SnowFractionFrac.ToDisplayDouble(),
            cloud_cover = Math.Round(_world.Weather.CloudCoverFrac.ToDisplayDouble(), 3),
            chinook_weight = Math.Round(_world.Weather.CurrentChinookWeightFrac.ToDisplayDouble(), 3),
            sun_elev_deg = Math.Round(Math.Asin(Math.Clamp(_world.Weather.SunDirY.ToDisplayDouble(), -1.0, 1.0)) * (180.0 / Math.PI), 2),
            moon_elev_deg = Math.Round(Math.Asin(Math.Clamp(my, -1.0, 1.0)) * (180.0 / Math.PI), 2),
            moon_yaw_deg = Math.Round(Math.Atan2(-mx, -mz) * (180.0 / Math.PI), 2),
            moon_illum = Math.Round(bridgeLunar.IlluminationFrac.ToDisplayDouble(), 3),
            moon_flux = Math.Round(bridgeLunar.RelativeMoonlightFluxFrac.ToDisplayDouble(), 3),
            conv_cells = convList,
            fps = Engine.GetFramesPerSecond(),
            frames_drawn = Engine.GetFramesDrawn(),
            window_mode = GetWindow().Mode.ToString(),
            window_width_px = GetWindow().Size.X,
            window_height_px = GetWindow().Size.Y,
            viewport_width_px = format?.Width,
            viewport_height_px = format?.Height,
            scale_3d = GetViewport().Scaling3DScale,
            taa = GetViewport().UseTaa,
            loaded_cells = _streamer.LoadedCellCount,
            assets_load_ms = Math.Round(_streamer.Assets.LastLoadMs, 1),
            assets_baked = _streamer.Assets.LoadedFromPlayAssets,
            staged_props = stagedPropCount,
            avatar_visible = _survivor.Visible,
            hud_visible = _hud.Visible,
            water_present = station.IsSubmerged,
            water_section = ReadWetSection(),
            ice_thickness_m = _gpuWatershed?.SampleSurfaceIceMeters(px,pz).Meters().ToDisplayDouble(),
            water_live_updates = _gpuWatershed?.LiveWaterUpdates ?? 0,
            water_live_step = liveWork.Step,
            water_active_parents = liveWork.ActiveParents,
            water_basin_parents = liveWork.BasinParents,
            water_display_revision = _installedWaterRevision,
            water_depth_m = station.WaterDepthMeters.Meters().ToDisplayDouble(),
            water_discharge_m3s = station.DischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble(),
            audio_missing_assets = _audio?.MissingAssetCount ?? -1,
            local_terrain_loading = _localTerrainWait.IsRunning,
            local_terrain_uncommitted_sec = _remainingGameplayTime.Seconds().ToDisplayDouble(),
            local_terrain_wait_ms = _localTerrainWait.ElapsedMilliseconds,
            local_terrain_error = _localTerrainError,
            local_terrain_page = _world.PendingWeatherPage?.ToString(),
            watershed_gpu_time = _watershedBudget.Time,
            watershed_gpu_memory = _watershedBudget.Memory,
            forest_preparation_bytes = _world.Terrain.ForestBaselineBytes,
            forest_preparation_failure = _world.Terrain.ForestPreparationFailure?.Message,
            stageb_job_id = _world.Terrain.LocalFluvialErosion.StageBCoverage.CurrentTerrainJob.Value,
            stageb_started = _world.Terrain.LocalFluvialErosion.StageBCoverage.TerrainSolvesStarted,
            stageb_completed = _world.Terrain.LocalFluvialErosion.StageBCoverage.TerrainSolvesCompleted,
            stageb_outstanding = _world.Terrain.LocalFluvialErosion.StageBCoverage.OutstandingNeighborhoodBasins,
            stageb_unsurveyed = _world.Terrain.LocalFluvialErosion.StageBCoverage.UndiscoveredSectorCount,
            stageb_ready_sectors = _world.Terrain.LocalFluvialErosion.StageBCoverage.PreparedSectorCount,
            stageb_preemptions = _world.Terrain.LocalFluvialErosion.StageBCoverage.InterruptedBackgroundSolves,
            stageb_device_blocked = _world.Terrain.LocalFluvialErosion.StageBCoverage.DeviceBlockedBasins,
            stageb_deferrals = _world.Terrain.LocalFluvialErosion.StageBCoverage.DeferredBackgroundSolves,
            stageb_solved_basins = _world.Terrain.LocalFluvialErosion.StageBCoverage.CachedSubBasinCount,
            stageb_bg_running = _world.Terrain.LocalFluvialErosion.StageBCoverage.IsBackgroundWorkerRunning,
            gpu_resident_basins = _gpuWatershed?.ResidentSubBasinCount ?? 0,
            gpu_resident_vram_mb = _gpuWatershed != null ? Math.Round(_gpuWatershed.AllocatedVramBytes / (1024.0 * 1024.0), 1) : 0.0,
            perf = SerializePerfMetrics(
                _lastPerf,
                1.0,
                frameCount: _perfFrameCount,
                avg: SerializePerfMetrics(_sumPerf, invCount),
                peak: SerializePerfMetrics(_peakPerf, 1.0)),
            dyn_water = new
            {
                active_blocks = _dynamicWaterRenderer.ActiveBlockCount,
                wet_blocks = _dynamicWaterRenderer.WetBlockCount,
                rebuilt_blocks = _dynamicWaterRenderer.RebuiltBlocksLastFrame,
                active_particles = _turbulenceParticles.ActiveParticleCount,
                emitter_count = _turbulenceParticles.LastEmitterCount,
                dirty_bed_cells = _lastDirtyBedCellCount,
                bed_revision = dynamicWater.BedRevision,
                surface_revision = dynamicWater.SurfaceStateRevision,
                water_stage_revision = _world.Terrain.WaterStageRevision,
                cell_feature_revision = _world.Terrain.CellFeatureRevision,
            },
            shader_targets = new[] { "sky", "cloud_shadow", "terrain", "snow_deform", "snow_clods", "dynamic_water", "water", "hydrology_water", "hydrology_stream", "wet_river_rock", "ground_seam_back", "ground_seam_double", "foliage_fade", "conifer_near", "conifer_far", "aspen_leaf", "deciduous_shrub", "grass_seasonal", "wildflower_seasonal", "precipitation_3d", "spindrift_3d" },
            asset_slots = new[]
            {
                "boulder", "outcrop", "scree", "grass", "shrub", "fast_shrub",
                "understory", "conifer", "aspen", "snag", "deadwood", "root",
                "exposed_root", "stump", "bark"
            },
        };
    }

    internal void BridgeSetVisibility(bool hasHideAvatar, bool hideAvatar, bool hasHideHud, bool hideHud)
    {
        if (_isSnowBench) return;
        if (hasHideAvatar) _survivor.Visible = !hideAvatar;
        if (hasHideHud)
        {
            _hud.Visible = !hideHud;
            if (hideHud && _pauseMenuOpen && _seasonJumpTask == null)
                ClosePauseMenu(lockMouse: false);
            UpdateEnvControlPanelVisibility();
        }
    }

    internal void BridgeSetWeather(string weatherName)
    {
        if (_isSnowBench || string.IsNullOrWhiteSpace(weatherName)) return;
        string lower = weatherName.Trim().ToLowerInvariant();
        bool explicitThunderstorm = lower is "thunderstorm" or "tstorm" or "monsoon" or "lightning";
        WeatherKind kind = lower switch
        {
            "wind" or "chinook" => WeatherKind.Wind,
            "rain" or "upslope" => WeatherKind.Rain,
            "snow" or "snowstorm" => WeatherKind.Snow,
            "storm" or "blizzard" or "thunderstorm" or "tstorm" or "monsoon" or "lightning" => WeatherKind.Storm,
            _ => WeatherKind.Clear,
        };
        _world.SetWeatherOverride(lower switch
        {
            "auto" => RockiesWeatherOverride.Auto,
            "clear" => RockiesWeatherOverride.ClearWarm,
            "wind" => RockiesWeatherOverride.WindyRidge,
            "chinook" => RockiesWeatherOverride.ChinookWindstorm,
            "rain" or "upslope" => RockiesWeatherOverride.SpringUpslopeStorm,
            "snow" or "snowstorm" => RockiesWeatherOverride.WinterSnowstorm,
            "thunderstorm" or "tstorm" or "monsoon" or "lightning" => RockiesWeatherOverride.SummerMonsoonStorm,
            "storm" or "blizzard" => RockiesWeatherOverride.AlpineBlizzard,
            "freezing" or "freezing_night" => RockiesWeatherOverride.FreezingNight,
            _ => RockiesWeatherOverride.Auto,
        });
        float intensity = kind == WeatherKind.Clear ? 0f : (explicitThunderstorm ? 0.85f : 0.6f);
        _weather = new WeatherState(kind, intensity);
        ResetLightningVisualAndAudioState();
        UpdateWorldEnvironment();
        UpdateAtmosphere(Readout(), 0.0);
        SyncEnvSlidersFromState();
    }

    internal void BridgeSetDayOfYear(double dayOfYear, bool hasHour, double targetHour)
    {
        if (_isSnowBench) return;
        float clampedDoy = (float)Math.Clamp(dayOfYear, 1.0, 365.0);
        float hour = hasHour ? (float)Math.Clamp(targetHour, 0.0, 23.99) : (float)_world.Weather.HourOfDay.Hours().ToDisplayDouble();
        JumpToDayAndHour(clampedDoy, hour);
    }

    internal void BridgeSetMouseLocked(bool locked)
    {
        SetMouseLocked(locked);
        if (!locked)
        {
            _dragLooking = false;
            _waterBrushHeld = false;
        }
    }

    internal object BridgeGetEnvSliders()
    {
        static object SliderRect(HSlider slider, Label label)
        {
            if (slider == null)
                return new { x = 0f, y = 0f, w = 0f, h = 0f, value = 0.0, label = "" };
            Rect2 r = slider.GetGlobalRect();
            return new
            {
                x = r.Position.X,
                y = r.Position.Y,
                w = r.Size.X,
                h = r.Size.Y,
                value = slider.Value,
                label = label != null ? label.Text : "",
            };
        }

        return new
        {
            panel_visible = _pauseMenuOpen && _envControlPanel != null && _envControlPanel.Visible,
            mouse_locked = _mouseLocked,
            drag_looking = _dragLooking,
            paused = _paused || _pauseMenuOpen,
            any_dragging = IsAnyEnvSliderDragging(),
            season_jump_busy = _seasonJumpTask != null,
            last_month_jump_ms = _lastMonthJumpMs,
            doy = _world != null ? (float)_world.Weather.DayOfYear.ToDisplayDouble() : 0f,
            hour = _world != null ? _world.Weather.HourOfDay.Hours().ToDisplayDouble() : 0.0,
            weather_override = _world != null ? _world.Weather.Override.ToString() : "",
            month = SliderRect(_envMonthSlider, _envMonthLabel),
            time = SliderRect(_envTimeSlider, _envTimeLabel),
            weather = SliderRect(_envWeatherSlider, _envWeatherLabel),
            real_trees = SliderRect(_lodRealTreesSlider, _lodRealTreesLabel),
        };
    }

    internal void BridgeSetHour(double targetHour)
    {
        if (_isSnowBench)
        {
            _snowBench.SetHour(targetHour);
            return;
        }
        AdvanceToHourOfDay(targetHour);
        UpdateWorldEnvironment();
        UpdateAtmosphere(Readout(), 0.0);
        SyncEnvSlidersFromState();
    }

    private void ResetLightningVisualAndAudioState()
    {
        _hasLastLightningPollTime = false;
        _pendingLightningCellRefreshes.Clear();
        _lightningVisuals?.Clear();
        _audio?.ClearPendingThunder();
    }

    private void TickPendingLightningCellRefreshes(double deltaSec)
    {
        if (_pendingLightningCellRefreshes.Count == 0)
            return;
        for (int i = _pendingLightningCellRefreshes.Count - 1; i >= 0; i--)
        {
            var entry = _pendingLightningCellRefreshes[i];
            double remaining = entry.DelaySec - deltaSec;
            if (remaining <= 0.0)
            {
                _pendingLightningCellRefreshes.RemoveAt(i);
                _streamer.RefreshLoadedCellImmediately(_world, entry.Coord);
            }
            else
            {
                _pendingLightningCellRefreshes[i] = (entry.Coord, remaining);
            }
        }
    }

    private void PollAndProcessLiveLightning(Meter playerXMeters, Meter playerZMeters)
    {
        WorldTimeSeconds nowTime = WorldTimeSeconds.Seconds(_world.Weather.SimTimeSeconds.Seconds());
        if (!_hasLastLightningPollTime || nowTime < _lastLightningPollTime)
        {
            _lastLightningPollTime = nowTime;
            _hasLastLightningPollTime = true;
            return;
        }
        if (nowTime <= _lastLightningPollTime)
            return;

        WorldTimeSeconds prevTime = _lastLightningPollTime;
        _lastLightningPollTime = nowTime;

        // Canonical cell strikes have integral second offsets. The horizon
        // schedule also falls on whole seconds. No event can fall in (prev, now]
        // unless this frame crossed at least one such boundary.
        if (prevTime.Seconds().FloorToLong() == nowTime.Seconds().FloorToLong())
            return;
        _liveLightningEvents.Clear();
        int count = _world.Terrain.PollLiveThunderstormStrikes(
            playerXMeters, playerZMeters, cellRadius: 10, prevTime, nowTime, _liveLightningEvents);
        for (int i = 0; i < count; i++)
            HandleLightningStrikeEvent(_liveLightningEvents[i], holdSec: 0.0f);

        // Visible storm-horizon distant strikes (~520 m .. 2,200 m, outside loaded eco cells):
        // Driven strictly by real Colorado Rockies mature convective CG flash density (Lopez & Holle 1986;
        // Orville & Huffines 2001: ~18-32 flashes/km^2/h) over deterministic 256 m outer storm sectors
        // without materializing distant eco cells.
        PollDistantHorizonThunderstormStrikes(playerXMeters, playerZMeters, prevTime, nowTime);
    }

    private void PollDistantHorizonThunderstormStrikes(
        Meter playerXMeters, Meter playerZMeters, WorldTimeSeconds prevTime, WorldTimeSeconds nowTime)
    {
        bool isConvectiveStorm = _world.Weather.Override == RockiesWeatherOverride.SummerMonsoonStorm
            || _world.Weather.CurrentRegime == RockiesWeatherRegime.SummerMonsoonStorm;
        if (!isConvectiveStorm)
            return;

        const double slotSec = 2.0;
        long firstSlot = (long)Math.Floor(prevTime.Seconds().ToDisplayDouble() / slotSec) + 1L;
        long lastSlot = (long)Math.Floor(nowTime.Seconds().ToDisplayDouble() / slotSec);
        if (lastSlot < firstSlot)
            return;
        // Cap catch-up burst on time-warp so at most 2 distant horizon bolts render simultaneously.
        if (lastSlot - firstSlot > 8)
            firstSlot = lastSlot - 8;

        double precipMmH = _world.Weather.PrecipRateMmPerHour.ToDisplayDouble();
        double flashDensityPerKm2Hr = Math.Clamp(16.0 + precipMmH * 1.15, 18.0, 34.0);
        const double sectorSpanM = 256.0;
        const double sectorAreaKm2 = (sectorSpanM * sectorSpanM) / 1_000_000.0;
        double probPerSectorSlot = flashDensityPerKm2Hr * sectorAreaKm2 * (slotSec / 3600.0);

        double px = playerXMeters.Meters().ToDisplayDouble();
        double pz = playerZMeters.Meters().ToDisplayDouble();
        int centerMx = (int)Math.Floor(px / sectorSpanM);
        int centerMz = (int)Math.Floor(pz / sectorSpanM);
        ulong worldSeed = (ulong)_world.Terrain.Seed;
        int emitted = 0;

        for (long slot = firstSlot; slot <= lastSlot && emitted < 2; slot++)
        {
            WorldTimeSeconds slotTime = WorldTimeSeconds.Seconds(Fraction.Of(slot * slotSec));
            for (int dz = -9; dz <= 9 && emitted < 2; dz++)
            {
                int mz = centerMz + dz;
                double cz = (mz + 0.5) * sectorSpanM;
                double dcz = cz - pz;
                for (int dx = -9; dx <= 9 && emitted < 2; dx++)
                {
                    int mx = centerMx + dx;
                    double cx = (mx + 0.5) * sectorSpanM;
                    double dcx = cx - px;
                    double distSq = dcx * dcx + dcz * dcz;
                    // Strictly outside loaded eco cell radius (~520 m) and inside visible mountain storm horizon (2.2 km).
                    if (distSq < 540.0 * 540.0 || distSq > 2200.0 * 2200.0)
                        continue;

                    ulong h = SplitMix64(
                        worldSeed ^ ((ulong)(uint)mx * 0x9E3779B97F4A7C15UL)
                        ^ ((ulong)(uint)mz * 0xBF58476D1CE4E5B9UL)
                        ^ ((ulong)slot * 0x94D049BB133111EBUL) ^ 0x484F52495A4F4E53UL);
                    double uRoll = (h >> 11) * (1.0 / (1UL << 53));
                    if (uRoll >= probPerSectorSlot)
                        continue;

                    // Pick highest of 3 deterministic probes inside the 256 m sector (ridges attract Rockies CG bolts).
                    double bestX = cx;
                    double bestZ = cz;
                    double bestElev = double.NegativeInfinity;
                    ulong ph = h;
                    for (int p = 0; p < 3; p++)
                    {
                        ph = SplitMix64(ph + 0x517CC1B727220A95UL);
                        double fx = ((ph >> 11) & 0xFFFFFUL) / (double)0x100000;
                        double fz = ((ph >> 32) & 0xFFFFFUL) / (double)0x100000;
                        double candX = (mx + 0.08 + fx * 0.84) * sectorSpanM;
                        double candZ = (mz + 0.08 + fz * 0.84) * sectorSpanM;
                        double candElev = _world.Terrain.SampleMacroElevationMeters(Meter.Create(candX), Meter.Create(candZ)).Meters().ToDisplayDouble();
                        if (candElev > bestElev)
                        {
                            bestElev = candElev;
                            bestX = candX;
                            bestZ = candZ;
                        }
                    }

                    // Reject shifted ridge probes that land inside the 640 m loaded eco ring (avoids double-counting
                    // flash density and guarantees SampleMacroElevationMeters stays above the 500 m non-materializing guard).
                    double bestDx = bestX - px;
                    double bestDz = bestZ - pz;
                    double bestDistSq = bestDx * bestDx + bestDz * bestDz;
                    if (bestDistSq < 680.0 * 680.0 || bestDistSq > 2200.0 * 2200.0)
                        continue;

                    // Berger (1975) log-normal peak CG current (~16..115 kA).
                    ulong kh = SplitMix64(h ^ 0xA24BAED4963EE407UL);
                    double uKa = (kh >> 11) * (1.0 / (1UL << 53));
                    double peakKa = Math.Clamp(18.0 * Math.Exp(uKa * 1.85), 16.0, 120.0);
                    double flashInt = Math.Clamp(0.55 + (peakKa / 120.0) * 0.45, 0.55, 1.0);
                    int subX = WorldGrid.WorldToCoord(WorldGridLevel.L3, Meter.Create(bestX));
                    int subZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, Meter.Create(bestZ));

                    var ev = new EcoLightningStrikeEvent(
                        strikeId: h != 0UL ? h : 1UL,
                        worldTime: slotTime,
                        subX: subX,
                        subZ: subZ,
                        worldXMeters: Meter.Create(bestX),
                        worldZMeters: Meter.Create(bestZ),
                        strikeHeightMeters: Meter.Zero,
                        hitTreeStableId: 0UL,
                        felledTree: false,
                        scarredSnag: false,
                        peakCurrentKiloAmps: Fraction.Of(peakKa),
                        flashIntensityFrac: Fraction.Of(flashInt));
                    HandleLightningStrikeEvent(ev, holdSec: 0.0f);
                    emitted++;
                }
            }
        }
    }

    private static ulong SplitMix64(ulong x)
    {
        x += 0x9E3779B97F4A7C15UL;
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
        return x ^ (x >> 31);
    }

    private (double DistanceM, double ThunderDelaySec, double AcousticGainFrac, bool CellRefreshed)
        HandleLightningStrikeEvent(in EcoLightningStrikeEvent ev, float holdSec)
    {
        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        double playerX = px.Meters().ToDisplayDouble();
        double playerZ = pz.Meters().ToDisplayDouble();
        double playerY = _world.Terrain.ElevationAt(px, pz).Meters().ToDisplayDouble();

        double sx = ev.WorldXMeters.Meters().ToDisplayDouble();
        double sz = ev.WorldZMeters.Meters().ToDisplayDouble();
        double horizDistApproxSq = (sx - playerX) * (sx - playerX) + (sz - playerZ) * (sz - playerZ);
        double groundY = (ev.HitTreeStableId == 0UL && horizDistApproxSq > 500.0 * 500.0)
            ? _world.Terrain.SampleMacroElevationMeters(ev.WorldXMeters, ev.WorldZMeters).Meters().ToDisplayDouble()
            : _world.Terrain.ElevationAt(ev.WorldXMeters, ev.WorldZMeters).Meters().ToDisplayDouble();
        double strikeY = groundY + ev.StrikeHeightMeters.Meters().ToDisplayDouble();

        double strikeAslM = BareYToApproxAslMeters((float)groundY);
        double lclAslM = _world.Weather.SampleLclCloudBaseAslMeters(
            ev.WorldXMeters, ev.WorldZMeters, Meter.Create(strikeAslM),
            WorldTimeSeconds.Seconds(_world.Weather.SimTimeSeconds.Seconds())).Meters().ToDisplayDouble();
        float lclAglM = (float)Math.Clamp(lclAslM - strikeAslM, 380.0, 2200.0);
        _lightningVisuals?.SpawnBolt(ev, groundY, _streamer.OriginXMeters, _streamer.OriginZMeters, playerX, playerZ, holdSec, lclAglM);

        double dx = sx - playerX;
        double dy = strikeY - playerY;
        double dz = sz - playerZ;
        double distM = Math.Sqrt(dx * dx + dy * dy + dz * dz);

        WorldSeconds delay = EcoLightningStrikeEvent.ComputeThunderDelay(Meter.Create(distM), _world.Environment.AmbientTempC);
        Fraction atten = EcoLightningStrikeEvent.ComputeThunderAttenuationFrac(Meter.Create(distM));
        double delaySec = delay.Seconds().ToDisplayDouble();
        double gainFrac = atten.ToDisplayDouble();

        Vector3 fwd = LookForward3D();
        Vector2 right2 = new Vector2(-fwd.Z, fwd.X);
        if (right2.LengthSquared() > 1e-6f) right2 = right2.Normalized();
        double horizDist = Math.Sqrt(dx * dx + dz * dz);
        float stereoPan = horizDist > 1.0
            ? Math.Clamp((float)((dx * right2.X + dz * right2.Y) / horizDist) * 0.85f, -0.85f, 0.85f)
            : 0.0f;

        _audio?.ScheduleLightningThunder(
            delaySec,
            (float)gainFrac,
            (float)distM,
            stereoPan,
            (float)ev.PeakCurrentKiloAmps.ToDisplayDouble(),
            hitTree: ev.HitTreeStableId != 0UL);

        bool refreshed = false;
        if (ev.HitTreeStableId != 0UL)
        {
            // Defer cell mesh rebuild by 0.22 s (matching return-stroke flash duration, or holdSec + 0.22 s on held bridge shots)
            // so the bolt visibly strikes the standing conifer trunk during the flash before shattering into stump + fallen log.
            double deferSec = Math.Max(0.22, (double)holdSec + 0.22);
            _pendingLightningCellRefreshes.Add((new CellCoord(ev.SubX, ev.SubZ), deferSec));
            refreshed = true;
        }

        return (distM, delaySec, gainFrac, refreshed);
    }

    internal object BridgeTriggerLightning(
        bool hasX, double x, bool hasZ, double z,
        bool hasPeakKa, double peakKa, float holdSec)
    {
        if (_isSnowBench)
            return new { ok = false, error = "Lightning trigger unavailable in snow_bench mode." };

        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        double targetX = hasX ? x : px.Meters().ToDisplayDouble() + LookForward3D().X * 28.0;
        double targetZ = hasZ ? z : pz.Meters().ToDisplayDouble() + LookForward3D().Z * 28.0;

        int centerSubX = WorldGrid.WorldToCoord(WorldGridLevel.L3, Meter.Create(targetX));
        int centerSubZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, Meter.Create(targetZ));

        // Pick the standing tree closest to (targetX, targetZ) across the target cell and immediate neighbors
        // (preferring tall visible trees >= 5 m within 22 m) so POST /lightning strikes right where requested!
        EcohydrologySubCellState bestCell = null;
        ulong bestTreeStableId = 0UL;
        double bestTallDistSq = double.PositiveInfinity;
        EcohydrologySubCellState bestAnyCell = null;
        ulong bestAnyTreeStableId = 0UL;
        double bestAnyDistSq = double.PositiveInfinity;

        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                EcohydrologySubCellState candCell = _world.Terrain.Ecohydrology.EnsureMaterialized(centerSubX + dx, centerSubZ + dz);
                lock (candCell)
                {
                    EcoTree[] trees = candCell.Trees;
                    if (trees == null || trees.Length == 0)
                        continue;
                    for (int ti = 0; ti < trees.Length; ti++)
                    {
                        double tx = trees[ti].XMeters.Meters().ToDisplayDouble();
                        double tz = trees[ti].ZMeters.Meters().ToDisplayDouble();
                        double ddx = tx - targetX;
                        double ddz = tz - targetZ;
                        double dSq = ddx * ddx + ddz * ddz;
                        if (dSq < bestAnyDistSq)
                        {
                            bestAnyDistSq = dSq;
                            bestAnyCell = candCell;
                            bestAnyTreeStableId = trees[ti].StableId;
                        }
                        if (trees[ti].HeightMeters.Meters().ToDisplayDouble() >= 5.0 && dSq <= 22.0 * 22.0 && dSq < bestTallDistSq)
                        {
                            bestTallDistSq = dSq;
                            bestCell = candCell;
                            bestTreeStableId = trees[ti].StableId;
                        }
                    }
                }
            }
        }

        EcohydrologySubCellState cell = bestCell ?? bestAnyCell ?? _world.Terrain.Ecohydrology.EnsureMaterialized(centerSubX, centerSubZ);
        ulong desiredTreeId = bestCell != null ? bestTreeStableId : bestAnyTreeStableId;

        WorldTimeSeconds nowTime = WorldTimeSeconds.Seconds(_world.Weather.SimTimeSeconds.Seconds());
        long baseSeq = unchecked((long)(++_bridgeLightningCounter));
        long timeRound = (long)Math.Round(nowTime.Seconds().ToDisplayDouble());
        ulong strikeHash = EcoDeterministicHash.Hash5(
            _world.Terrain.WorldSeed ^ 0x42524944UL,
            cell.SubX,
            cell.SubZ,
            baseSeq,
            timeRound);
        Fraction? peakOverride = hasPeakKa ? Fraction.Of(Math.Clamp(peakKa, 8.0, 180.0)) : null;

        EcoLightningStrikeEvent ev;
        lock (cell)
        {
            // Find a deterministic strikeHash whose Eriksson h^2 cumulative draw selects the closest requested tree
            // inside ApplyLightningStrikeToCell, preserving 100% real Model strike physics and mutations.
            EcoTree[] trees = cell.Trees;
            if (desiredTreeId != 0UL && trees != null && trees.Length > 1)
            {
                int targetIdx = -1;
                double hSum = 0.0;
                for (int i = 0; i < trees.Length; i++)
                {
                    if (trees[i].StableId == desiredTreeId)
                        targetIdx = i;
                    hSum += trees[i].HeightMeters.Meters().ToDisplayDouble();
                }

                if (targetIdx >= 0)
                {
                    Meter canopyMeanH = Meter.Create(hSum / trees.Length);
                    double totalW = 0.0;
                    double loW = 0.0;
                    double hiW = 0.0;
                    for (int i = 0; i < trees.Length; i++)
                    {
                        double w = EcohydrologyField.ComputeTreeAttractiveWeight(trees[i].HeightMeters, canopyMeanH).ToDisplayDouble();
                        if (i == targetIdx)
                            loW = totalW;
                        totalW += w;
                        if (i == targetIdx)
                            hiW = totalW;
                    }

                    if (totalW > 1e-9 && hiW > loW)
                    {
                        double loFrac = loW / totalW;
                        double hiFrac = hiW / totalW;
                        for (int attempt = 0; attempt < 32768; attempt++)
                        {
                            ulong candHash = EcoDeterministicHash.Hash5(
                                _world.Terrain.WorldSeed ^ 0x42524944UL,
                                cell.SubX,
                                cell.SubZ,
                                baseSeq * 65536L + attempt,
                                timeRound);
                            double u = EcoDeterministicHash.ToUnitFraction(
                                EcoDeterministicHash.FastMix(candHash ^ 0x11647002UL)).ToDisplayDouble();
                            if (u > loFrac && u <= hiFrac)
                            {
                                strikeHash = candHash;
                                break;
                            }
                        }
                    }
                }
            }

            EcoSiteCondition site = cell.CoreSiteCondition;
            ev = EcohydrologyField.ApplyLightningStrikeToCell(
                cell, _world.Terrain.WorldSeed, nowTime, strikeHash, in site, peakOverride);
        }

        var (distM, delaySec, gainFrac, refreshed) = HandleLightningStrikeEvent(ev, holdSec);
        UpdateAtmosphere(Readout(), 0.0);

        return new
        {
            ok = true,
            strike_id = ev.StrikeId,
            sub_x = ev.SubX,
            sub_z = ev.SubZ,
            strike_x = ev.WorldXMeters.Meters().ToDisplayDouble(),
            strike_z = ev.WorldZMeters.Meters().ToDisplayDouble(),
            strike_height_m = ev.StrikeHeightMeters.Meters().ToDisplayDouble(),
            hit_tree_id = ev.HitTreeStableId,
            felled_tree = ev.FelledTree,
            scarred_snag = ev.ScarredSnag,
            peak_current_ka = ev.PeakCurrentKiloAmps.ToDisplayDouble(),
            flash_intensity = ev.FlashIntensityFrac.ToDisplayDouble(),
            distance_m = distM,
            thunder_delay_s = delaySec,
            acoustic_gain = gainFrac,
            cell_refreshed = refreshed,
            active_bolts = _lightningVisuals != null ? _lightningVisuals.ActiveBoltCount : 0,
        };
    }

    internal void BridgeTeleport(
        bool hasX, double x, bool hasZ, double z,
        bool hasYaw, float yawDeg, bool hasPitch, float pitchDeg, bool rebuildAll)
    {
        if (_isSnowBench)
        {
            _snowBench.Teleport(hasX, x, hasZ, z, hasYaw, yawDeg, hasPitch, pitchDeg);
            return;
        }

        double prevX = _world.State.PositionXMeters.Meters().ToDisplayDouble();
        double prevZ = _world.State.PositionZMeters.Meters().ToDisplayDouble();
        if (hasX) _world.State.PositionXMeters = Meter.Create(x);
        if (hasZ) _world.State.PositionZMeters = Meter.Create(z);
        double nextX = _world.State.PositionXMeters.Meters().ToDisplayDouble();
        double nextZ = _world.State.PositionZMeters.Meters().ToDisplayDouble();
        double jumpDistM = Math.Sqrt((nextX - prevX) * (nextX - prevX) + (nextZ - prevZ) * (nextZ - prevZ));
        if (hasX || hasZ)
        {
            _world.Terrain.EnsureStageBActiveSubBasinAround(
                _world.State.PositionXMeters, _world.State.PositionZMeters,
                waitForEcohydrologyIdle: false);
            if (!SkipWatershed)
            {
                _world.Terrain.EnqueueStageBNeighborhoodAround(
                    _world.State.PositionXMeters, _world.State.PositionZMeters);
            }
        }
        if (hasYaw)
        {
            _yawRad = Mathf.DegToRad(yawDeg);
            _world.SetHeading(Fraction.Of(_yawRad));
        }
        if (hasPitch)
            _pitchRad = Mathf.Clamp(Mathf.DegToRad(pitchDeg), Mathf.DegToRad(CameraMinPitchDeg), Mathf.DegToRad(CameraMaxPitchDeg));

        if (rebuildAll || jumpDistM > 500.0)
            _streamer.RebuildLoadedCells(_world, LookForward3D(), _timeScale, radiusCells: 0, includeFar: true);
        else
            _streamer.UpdateStreaming(_world, LookForward3D(), _timeScale, immediateBootstrap: true);
        UpdateWorldEnvironment();
        WorldReadout r = Readout();
        PlaceSurvivorAndCamera(0f, 0.0, moving: false);
        UpdateAtmosphere(r, 0.0);
        UpdateHud(r, _paused, 0.0);
    }

    internal SnowTrackVisualTuning BridgeGetSnowTrackTuning()
        => _isSnowBench ? _snowBench.Tracks3D.Tuning : _snowTracks3D.Tuning;

    internal SnowClodTuning BridgeGetSnowClodTuning()
        => _isSnowBench ? _snowBench.Clods3D.Tuning : _snowClods3D.Tuning;

    internal bool BridgeIsSnowBench => _isSnowBench;

    internal SnowBenchMode BridgeSnowBench => _snowBench;

    internal void BridgeRefreshSnowTracks()
    {
        if (_isSnowBench)
        {
            _snowBench.RefreshTracksNow();
            return;
        }
        if (_snowTracks3D == null)
            return;

        _snowTracks3D.ForceRebuildAll();
        if (_snowTracks3D.Tuning.SnowFreshness >= 0.0f && _streamer?.Assets?.TerrainMaterial != null)
        {
            _streamer.Assets.TerrainMaterial.SetShaderParameter(
                "u_snow_freshness",
                Math.Clamp(_snowTracks3D.Tuning.SnowFreshness, 0.0f, 1.0f));
        }

        (Meter trackPx, Meter trackPz) = _world.ProjectedPositionMeters;
        _sampleTerrainElevationDelegate ??= SampleTerrainElevationNonSolvingMeters;
        _snowTracks3D.Update(
            _world.SnowTracks,
            trackPx.Meters().ToDisplayDouble(),
            trackPz.Meters().ToDisplayDouble(),
            _streamer.OriginXMeters,
            _streamer.OriginZMeters,
            _streamer.Assets.TerrainMaterial,
            _sampleTerrainElevationDelegate);
        if (_snowDeformMesh3D != null)
        {
            _snowDeformMesh3D.ForceRebuild();
            _snowDeformMesh3D.Update(
                trackPx.Meters().ToDisplayDouble(),
                trackPz.Meters().ToDisplayDouble(),
                _streamer.OriginXMeters,
                _streamer.OriginZMeters,
                _snowTracks3D,
                _streamer.Assets.TerrainMaterial,
                _sampleSnowDeformSurfaceDelegate ??= SampleSnowDeformBaseSurfaceFast, _streamer, _clipmapUploader.UploadRevision);
        }
        if (_snowClods3D != null)
        {
            _snowClods3D.ForceRebuild();
            float refreshFreshness = _snowTracks3D.Tuning.SnowFreshness >= 0.0f
                ? Math.Clamp(_snowTracks3D.Tuning.SnowFreshness, 0.0f, 1.0f)
                : 0.85f;
            _snowClods3D.Update(
                _world.SnowTracks,
                trackPx.Meters().ToDisplayDouble(),
                trackPz.Meters().ToDisplayDouble(),
                _streamer.OriginXMeters,
                _streamer.OriginZMeters,
                _sampleSnowSurfaceYDelegate ??= SampleSolidSnowSurfaceYMetersFast,
                refreshFreshness,
                _snowTracks3D,
                _sampleSnowCanopyShadeDelegate ??= SampleSnowCanopyShadeFast);
        }
    }

    internal int BridgeRebuildCells(int radiusCells, bool includeFar)
    {
        if (_isSnowBench) return 0;
        return _streamer.RebuildLoadedCells(_world, LookForward3D(), _timeScale, radiusCells, includeFar);
    }

    internal async System.Threading.Tasks.Task<string> BridgeCaptureShotAsync(string path)
    {
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        Image shot = GetViewport().GetTexture().GetImage();
        if (shot == null)
            return "Viewport image was null.";
        Error err = (path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase))
            ? shot.SaveJpg(path, 0.86f)
            : shot.SavePng(path);
        shot.Dispose();
        return err == Error.Ok ? "" : $"Image save failed ({err}).";
    }

    internal void BridgeQuit()
    {
        _quitting = true;
        _liveBridge?.Dispose();
        _recorder.Dispose();
        GetTree().Quit();
    }

    private async void BeginCaptureNoteAsync()
    {
        _noteCaptureInProgress = true;
        _pausedBeforeNote = _paused;
        _dragLooking = false;

        long tReadout0 = Stopwatch.GetTimestamp();
        WorldReadout readout = Readout();
        double readoutMs = GodotMath.TicksToMs(Stopwatch.GetTimestamp() - tReadout0);
        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        CellCoord cell = CellCoord.FromWorld(px, pz);
        DateTime now = DateTime.Now;
        var snap = new NoteSnapshot
        {
            TimestampHeading = now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            ShotName = $"shot_{now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)}.jpg",
            XMeters = readout.PositionXMeters,
            ZMeters = readout.PositionZMeters,
            ElevationMeters = readout.ElevationMeters,
            CellText = $"({cell.CellX}, {cell.CellZ})",
            SurfaceName = readout.SurfaceName,
            GradePct = readout.LiveGradePct,
            YawDeg = Mathf.Wrap(Mathf.RadToDeg(_yawRad), -180f, 180f),
            PitchDeg = Mathf.RadToDeg(_pitchRad),
            DayNumber = readout.DayNumber,
            ClockTime = readout.ClockTime,
            WeatherDesc = _weather.Describe(),
        };

        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        if (!IsInstanceValid(this)) return;

        Image img = GetViewport().GetTexture().GetImage();
        int width = img.GetWidth();
        int height = img.GetHeight();
        if (width > 1280)
        {
            int newHeight = Math.Max(1, (int)Math.Round(height * (1280.0 / width)));
            img.Resize(1280, newHeight, Image.Interpolation.Lanczos);
        }

        if (_pendingShotImage != null) _pendingShotImage.Dispose();
        _pendingShotImage = img;
        _pendingNoteSnapshot = snap;
        _noteCaptureInProgress = false;
        _noteDialogOpen = true;
        _paused = true;
        SetMouseLocked(false);

        double elevAslFt = readout.ElevationAslMeters * 3.2808399;
        string contextSummary = string.Create(CultureInfo.InvariantCulture,
            $"({snap.XMeters * 3.2808399:0}, {snap.ZMeters * 3.2808399:0}) ft Â· {elevAslFt:N0} ft elev Â· {snap.SurfaceName} Â· yaw {snap.YawDeg:0.0}Â° Â· {snap.ShotName}");
        _hud.OpenNoteDialog(contextSummary, SavePendingNote, CancelPendingNote);
    }

    private void SavePendingNote(string noteText)
    {
        Image img = _pendingShotImage;
        NoteSnapshot snap = _pendingNoteSnapshot;
        _pendingShotImage = null;
        _pendingNoteSnapshot = null;

        if (img != null && snap != null)
        {
            string notesDir = System.IO.Path.GetFullPath(
                System.IO.Path.Combine(ProjectSettings.GlobalizePath("res://"), "..", "notes"));
            System.IO.Directory.CreateDirectory(notesDir);

            string shotFullPath = System.IO.Path.Combine(notesDir, snap.ShotName);
            Error saveErr = img.SaveJpg(shotFullPath, 0.86f);
            img.Dispose();

            string rawNote = string.IsNullOrWhiteSpace(noteText) ? "(no comment)" : noteText.Trim();
            string[] noteLines = rawNote.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

            var sb = new StringBuilder();
            sb.AppendLine($"## {snap.TimestampHeading}");
            sb.AppendLine($"- **Screenshot:** `notes/{snap.ShotName}`");
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"- **Location:** `({snap.XMeters:0.0}, {snap.ZMeters:0.0}) m`, `{snap.ElevationMeters:0.0} m` elev, cell `{snap.CellText}`, surface `{snap.SurfaceName}`, grade `{snap.GradePct:+0.0;-0.0;0.0}%`"));
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"- **Camera:** yaw `{snap.YawDeg:0.0} deg`, pitch `{snap.PitchDeg:0.0} deg`, Day {snap.DayNumber} `{snap.ClockTime}`, weather `{snap.WeatherDesc}`"));
            sb.AppendLine("- **Note:**");
            foreach (string line in noteLines)
                sb.AppendLine($"  > {line}");
            sb.AppendLine();

            string feedbackPath = System.IO.Path.Combine(notesDir, "feedback.md");
            System.IO.File.AppendAllText(feedbackPath, sb.ToString(), Encoding.UTF8);

            ShowNotice(saveErr == Error.Ok
                ? $"saved note + shot -> notes/{snap.ShotName}"
                : $"note saved (shot err {saveErr}) -> notes/{snap.ShotName}");
        }

        FinishNoteDialog();
    }

    private void CancelPendingNote()
    {
        if (_pendingShotImage != null)
        {
            _pendingShotImage.Dispose();
            _pendingShotImage = null;
        }
        _pendingNoteSnapshot = null;
        ShowNotice("screenshot note cancelled");
        FinishNoteDialog();
    }

    private void FinishNoteDialog()
    {
        _paused = _pausedBeforeNote;
        _noteDialogOpen = false;
        _keyWasDown.Clear();
        if (Input.IsKeyPressed(Key.Escape)) _keyWasDown[Key.Escape] = true;
        if (Input.IsKeyPressed(Key.F9)) _keyWasDown[Key.F9] = true;
        if (Input.IsKeyPressed(Key.S)) _keyWasDown[Key.S] = true;
        _hud.CloseNoteDialog();
    }

    private double CurrentPackKg() => _customPackKg >= 0.0 ? _customPackKg : PackPresetsKg[_packIndex];
    private LoadKg CurrentCarryKg() => LoadKg.From(Kilogram.Create(_carrying ? CarryKg : 0.0));
    private LoadKg CurrentPackLoad() => LoadKg.From(Kilogram.Create(CurrentPackKg()));
    private WorldReadout Readout() => WorldReadout.Read(_world, CurrentCarryKg(), CurrentPackLoad());
    private static readonly int[] CalendarMonthDays = { 31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31 };
    private static readonly string[] CalendarMonthNames =
    {
        "Jan", "Feb", "Mar", "Apr", "May", "Jun",
        "Jul", "Aug", "Sep", "Oct", "Nov", "Dec",
    };

    private string HudSurfaceName(WorldReadout readout)
    {
        SnowSupportSample snow = _world.CurrentSnowSupport;
        double snowDepthM = snow.SnowDepthMeters.Meters().ToDisplayDouble();
        if (snowDepthM < 0.045)
            return readout.SurfaceName;
        double sinkM = snow.BootSinkageMeters.Meters().ToDisplayDouble();
        if (sinkM >= 0.25)
            return "deep snow";
        if (snowDepthM >= 0.20 && sinkM < 0.05)
            return "crusted snow";
        return "snow";
    }

    private void UpdateHud(WorldReadout readout, bool paused, double deltaSec)
    {
        _hud.Update(readout, _timeScale, paused, _cruise, HudWeatherText(),
            ActiveNotice(), deltaSec, HudDateText(), HudSurfaceName(readout));
    }

    private string HudDateText()
    {
        int doy = Math.Clamp((int)Math.Floor(_world.Weather.DayOfYear.ToDisplayDouble()), 1, 365);
        int dayOfMonth = doy;
        int monthIndex = 0;
        while (monthIndex < 11 && dayOfMonth > CalendarMonthDays[monthIndex])
        {
            dayOfMonth -= CalendarMonthDays[monthIndex];
            monthIndex++;
        }
        double hours = _world.Weather.HourOfDay.Hours().ToDisplayDouble();
        int totalMinutes = Math.Clamp((int)Math.Floor(hours * 60.0 + 1e-6), 0, 1439);
        int hour = totalMinutes / 60;
        int minute = totalMinutes % 60;
        return string.Create(CultureInfo.InvariantCulture,
            $"{CalendarMonthNames[monthIndex]} {dayOfMonth} Â· {hour:00}:{minute:00}");
    }

    private string HudWeatherText()
    {
        string regime = _world.Weather.Override switch
        {
            RockiesWeatherOverride.ChinookWindstorm => "Chinook Wind",
            RockiesWeatherOverride.AlpineBlizzard => "Blizzard",
            RockiesWeatherOverride.WindyRidge => "Windy Ridge",
            RockiesWeatherOverride.SummerMonsoonStorm => "Thunderstorm",
            RockiesWeatherOverride.FreezingNight => "Freezing Night",
            _ => _world.Weather.CurrentRegime switch
            {
                RockiesWeatherRegime.ClearHigh => _world.Weather.CurrentChinookWeightFrac.ToDisplayDouble() > 0.35
                    ? "Chinook Wind"
                    : (_weather.Kind == WeatherKind.Wind ? "Windy" : "Clear"),
                RockiesWeatherRegime.PartlyCloudy => _weather.Kind switch
                {
                    WeatherKind.Rain => "Showers",
                    WeatherKind.Snow => "Flurries",
                    _ => "Partly Cloudy",
                },
                RockiesWeatherRegime.WinterSnowstorm => "Snowstorm",
                RockiesWeatherRegime.SpringUpslopeStorm => _weather.Kind == WeatherKind.Snow
                    ? "Spring Snowstorm" : "Upslope Rain",
                RockiesWeatherRegime.SummerMonsoonStorm => "Thunderstorm",
                _ => _weather.Describe(),
            },
        };
        return string.Create(CultureInfo.InvariantCulture, $"{regime} Â· {_world.Weather.Season}");
    }
    private double PresetSpeedMps() => PacePresets.Ordered[_presetIndex].SpeedMps;

    private void ShowNotice(string text)
    {
        _notice = text;
        _noticeTimerSec = 2.6;
    }

    private static readonly Key[] TrackedHotkeys =
    {
        Key.Escape, Key.M, Key.F9, Key.Space, Key.Enter, Key.KpEnter, Key.Tab,
        Key.I, Key.K, Key.F2, Key.F4, Key.F5, Key.F6, Key.F7, Key.F8,
        Key.X, Key.O, Key.V, Key.Key0, Key.Backspace, Key.P, Key.C, Key.E, Key.Q,
        Key.G, Key.F, Key.T, Key.Z, Key.R, Key.L, Key.S,
        Key.Key1, Key.Key2, Key.Key3, Key.Key4, Key.Key5,
        Key.Equal, Key.KpAdd, Key.Minus, Key.KpSubtract, Key.Bracketleft, Key.Bracketright,
    };

    private void MarkPressedHotkeysAsDown()
    {
        foreach (Key k in TrackedHotkeys)
        {
            if (Input.IsKeyPressed(k))
                _keyWasDown[k] = true;
        }
    }

    private bool JustPressed(Key key)
    {
        bool now = Input.IsKeyPressed(key);
        _keyWasDown.TryGetValue(key, out bool wasDown);
        _keyWasDown[key] = now;
        if (_postIntroInputGuardSec > 0.0)
            return false;
        return now && !wasDown;
    }

    private void BuildWaterToolBadge()
    {
        var canvas = new CanvasLayer { Layer = 9 };
        AddChild(canvas);

        _waterBadgePanel = new PanelContainer
        {
            Position = new Vector2(16f, 16f),
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Visible = false,
        };
        var style = new StyleBoxFlat
        {
            BgColor = new Color(0.04f, 0.05f, 0.07f, 0.78f),
            BorderColor = new Color(0.72f, 0.76f, 0.80f, 0.35f),
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 4,
            CornerRadiusTopRight = 4,
            CornerRadiusBottomLeft = 4,
            CornerRadiusBottomRight = 4,
            ContentMarginLeft = 10f,
            ContentMarginRight = 10f,
            ContentMarginTop = 6f,
            ContentMarginBottom = 6f,
        };
        _waterBadgePanel.AddThemeStyleboxOverride("panel", style);
        canvas.AddChild(_waterBadgePanel);

        _waterBadgeLabel = new Label
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        _waterBadgeLabel.AddThemeFontSizeOverride("font_size", 12);
        _waterBadgeLabel.AddThemeColorOverride("font_color", new Color(0.92f, 0.95f, 0.98f));
        _waterBadgePanel.AddChild(_waterBadgeLabel);
    }

    private void BuildEnvControlPanel()
    {
        var canvas = new CanvasLayer { Layer = 15 };
        AddChild(canvas);

        _pauseBackdrop = new ColorRect
        {
            Color = new Color(0.02f, 0.03f, 0.05f, 0.54f),
            MouseFilter = Control.MouseFilterEnum.Stop,
            Visible = false,
        };
        _pauseBackdrop.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        canvas.AddChild(_pauseBackdrop);

        var center = new CenterContainer
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _pauseBackdrop.AddChild(center);

        _envControlPanel = new PanelContainer
        {
            CustomMinimumSize = new Vector2(360.0f, 0.0f),
            MouseFilter = Control.MouseFilterEnum.Stop,
            Visible = true,
        };
        var style = new StyleBoxFlat
        {
            BgColor = new Color(0.05f, 0.06f, 0.09f, 0.94f),
            BorderColor = new Color(0.70f, 0.76f, 0.84f, 0.38f),
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 8,
            CornerRadiusTopRight = 8,
            CornerRadiusBottomLeft = 8,
            CornerRadiusBottomRight = 8,
            ContentMarginLeft = 20.0f,
            ContentMarginRight = 20.0f,
            ContentMarginTop = 16.0f,
            ContentMarginBottom = 16.0f,
        };
        _envControlPanel.AddThemeStyleboxOverride("panel", style);
        center.AddChild(_envControlPanel);

        var root = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Stop };
        root.AddThemeConstantOverride("separation", 8);
        _envControlPanel.AddChild(root);

        var header = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        var title = new Label
        {
            Text = "Paused",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        title.AddThemeFontSizeOverride("font_size", 18);
        title.AddThemeColorOverride("font_color", new Color(0.95f, 0.97f, 1.0f));
        header.AddChild(title);

        var hint = new Label
        {
            Text = "Esc to resume",
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        hint.AddThemeFontSizeOverride("font_size", 11);
        hint.AddThemeColorOverride("font_color", new Color(0.62f, 0.68f, 0.76f));
        header.AddChild(hint);
        root.AddChild(header);

        root.AddChild(new HSeparator { MouseFilter = Control.MouseFilterEnum.Ignore });

        var envHeading = new Label
        {
            Text = "Environment",
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        envHeading.AddThemeFontSizeOverride("font_size", 12);
        envHeading.AddThemeColorOverride("font_color", new Color(0.72f, 0.79f, 0.88f));
        root.AddChild(envHeading);

        (_envMonthLabel, _envMonthSlider) = CreateEnvSliderRow(root, 1.0, 12.0, 1.0, rounded: true);
        _envMonthSlider.DragStarted += () => _envMonthDragging = true;
        _envMonthSlider.ValueChanged += OnEnvMonthSliderChanged;
        _envMonthSlider.DragEnded += OnEnvMonthDragEnded;

        (_envTimeLabel, _envTimeSlider) = CreateEnvSliderRow(root, 0.0, 23.9, 0.1, rounded: false);
        _envTimeSlider.DragStarted += () => _envTimeDragging = true;
        _envTimeSlider.ValueChanged += OnEnvTimeSliderChanged;
        _envTimeSlider.DragEnded += OnEnvTimeDragEnded;

        (_envWeatherLabel, _envWeatherSlider) = CreateEnvSliderRow(root, 0.0, EnvWeatherPresets.Length - 1, 1.0, rounded: true);
        _envWeatherSlider.DragStarted += () => _envWeatherDragging = true;
        _envWeatherSlider.ValueChanged += OnEnvWeatherSliderChanged;
        _envWeatherSlider.DragEnded += OnEnvWeatherDragEnded;

        _envStatusLabel = new Label
        {
            Text = "",
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        _envStatusLabel.AddThemeFontSizeOverride("font_size", 11);
        _envStatusLabel.AddThemeColorOverride("font_color", new Color(0.96f, 0.82f, 0.44f));
        root.AddChild(_envStatusLabel);

        root.AddChild(new HSeparator { MouseFilter = Control.MouseFilterEnum.Ignore });

        var lodHeading = new Label
        {
            Text = "LOD Distances",
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        lodHeading.AddThemeFontSizeOverride("font_size", 12);
        lodHeading.AddThemeColorOverride("font_color", new Color(0.72f, 0.79f, 0.88f));
        root.AddChild(lodHeading);

        (_lodRealTreesLabel, _lodRealTreesSlider) = CreateEnvSliderRow(root, 0.0, LodRealTreesSteps.Length - 1, 1.0, rounded: true);
        _lodRealTreesSlider.DragStarted += () => _lodRealTreesDragging = true;
        _lodRealTreesSlider.ValueChanged += OnLodRealTreesSliderChanged;
        _lodRealTreesSlider.DragEnded += _ => { _lodRealTreesDragging = false; _lodRealTreesSlider?.ReleaseFocus(); };

        (_lodBouldersLabel, _lodBouldersSlider) = CreateEnvSliderRow(root, 0.0, LodBouldersSteps.Length - 1, 1.0, rounded: true);
        _lodBouldersSlider.DragStarted += () => _lodBouldersDragging = true;
        _lodBouldersSlider.ValueChanged += OnLodBouldersSliderChanged;
        _lodBouldersSlider.DragEnded += _ => { _lodBouldersDragging = false; _lodBouldersSlider?.ReleaseFocus(); };

        (_lodSmallRocksLabel, _lodSmallRocksSlider) = CreateEnvSliderRow(root, 0.0, LodDetailSteps.Length - 1, 1.0, rounded: true);
        _lodSmallRocksSlider.DragStarted += () => _lodSmallRocksDragging = true;
        _lodSmallRocksSlider.ValueChanged += OnLodSmallRocksSliderChanged;
        _lodSmallRocksSlider.DragEnded += _ => { _lodSmallRocksDragging = false; _lodSmallRocksSlider?.ReleaseFocus(); };

        (_lodPlantsGrassLabel, _lodPlantsGrassSlider) = CreateEnvSliderRow(root, 0.0, LodDetailSteps.Length - 1, 1.0, rounded: true);
        _lodPlantsGrassSlider.DragStarted += () => _lodPlantsGrassDragging = true;
        _lodPlantsGrassSlider.ValueChanged += OnLodPlantsGrassSliderChanged;
        _lodPlantsGrassSlider.DragEnded += _ => { _lodPlantsGrassDragging = false; _lodPlantsGrassSlider?.ReleaseFocus(); };

        (_lodWaterFxLabel, _lodWaterFxSlider) = CreateEnvSliderRow(root, 0.0, LodDetailSteps.Length - 1, 1.0, rounded: true);
        _lodWaterFxSlider.DragStarted += () => _lodWaterFxDragging = true;
        _lodWaterFxSlider.ValueChanged += OnLodWaterFxSliderChanged;
        _lodWaterFxSlider.DragEnded += _ => { _lodWaterFxDragging = false; _lodWaterFxSlider?.ReleaseFocus(); };

        root.AddChild(new HSeparator { MouseFilter = Control.MouseFilterEnum.Ignore });

        var buttons = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        buttons.AddThemeConstantOverride("separation", 10);

        _envApplyButton = CreateMenuButton("Apply", new Color(0.18f, 0.34f, 0.52f, 0.95f), new Color(0.24f, 0.44f, 0.66f, 0.98f));
        _envApplyButton.Pressed += OnEnvApplyPressed;
        buttons.AddChild(_envApplyButton);

        _envResumeButton = CreateMenuButton("Resume", new Color(0.16f, 0.20f, 0.26f, 0.95f), new Color(0.23f, 0.28f, 0.36f, 0.98f));
        _envResumeButton.Pressed += () => ClosePauseMenu(lockMouse: true);
        buttons.AddChild(_envResumeButton);

        _envExitButton = CreateMenuButton("Exit Sim", new Color(0.36f, 0.14f, 0.15f, 0.95f), new Color(0.48f, 0.19f, 0.20f, 0.98f));
        _envExitButton.Pressed += QuitSim;
        buttons.AddChild(_envExitButton);

        root.AddChild(buttons);
    }

    private static Button CreateMenuButton(string text, Color normalBg, Color hoverBg)
    {
        var btn = new Button
        {
            Text = text,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0.0f, 34.0f),
            FocusMode = Control.FocusModeEnum.Click,
        };
        btn.AddThemeFontSizeOverride("font_size", 12);
        btn.AddThemeColorOverride("font_color", new Color(0.94f, 0.96f, 0.99f));
        btn.AddThemeColorOverride("font_disabled_color", new Color(0.55f, 0.58f, 0.63f));

        static StyleBoxFlat MakeBtnStyle(Color bg, Color border) => new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = border,
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 5,
            CornerRadiusTopRight = 5,
            CornerRadiusBottomLeft = 5,
            CornerRadiusBottomRight = 5,
            ContentMarginLeft = 10.0f,
            ContentMarginRight = 10.0f,
            ContentMarginTop = 6.0f,
            ContentMarginBottom = 6.0f,
        };

        btn.AddThemeStyleboxOverride("normal", MakeBtnStyle(normalBg, new Color(0.75f, 0.82f, 0.90f, 0.30f)));
        btn.AddThemeStyleboxOverride("hover", MakeBtnStyle(hoverBg, new Color(0.88f, 0.92f, 0.98f, 0.55f)));
        btn.AddThemeStyleboxOverride("pressed", MakeBtnStyle(normalBg.Darkened(0.18f), new Color(0.88f, 0.92f, 0.98f, 0.45f)));
        btn.AddThemeStyleboxOverride("disabled", MakeBtnStyle(new Color(0.11f, 0.13f, 0.16f, 0.72f), new Color(0.45f, 0.48f, 0.54f, 0.22f)));
        return btn;
    }

    private static (Label Label, HSlider Slider) CreateEnvSliderRow(
        VBoxContainer parent,
        double minVal,
        double maxVal,
        double step,
        bool rounded)
    {
        var label = new Label
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        label.AddThemeFontSizeOverride("font_size", 12);
        label.AddThemeColorOverride("font_color", new Color(0.86f, 0.90f, 0.95f));
        parent.AddChild(label);

        var slider = new HSlider
        {
            MinValue = minVal,
            MaxValue = maxVal,
            Step = step,
            Rounded = rounded,
            FocusMode = Control.FocusModeEnum.Click,
            MouseFilter = Control.MouseFilterEnum.Stop,
            CustomMinimumSize = new Vector2(316.0f, 18.0f),
        };
        parent.AddChild(slider);
        return (label, slider);
    }

    private bool IsAnyEnvSliderDragging()
        => _envMonthDragging || _envTimeDragging || _envWeatherDragging
        || _lodRealTreesDragging || _lodBouldersDragging || _lodSmallRocksDragging
        || _lodPlantsGrassDragging || _lodWaterFxDragging;

    private void ReleaseEnvSliderFocus()
    {
        _envMonthSlider?.ReleaseFocus();
        _envTimeSlider?.ReleaseFocus();
        _envWeatherSlider?.ReleaseFocus();
        _lodRealTreesSlider?.ReleaseFocus();
        _lodBouldersSlider?.ReleaseFocus();
        _lodSmallRocksSlider?.ReleaseFocus();
        _lodPlantsGrassSlider?.ReleaseFocus();
        _lodWaterFxSlider?.ReleaseFocus();
    }

    private void SetPauseMenuInteractable(bool enabled)
    {
        if (_envMonthSlider != null) _envMonthSlider.Editable = enabled;
        if (_envTimeSlider != null) _envTimeSlider.Editable = enabled;
        if (_envWeatherSlider != null) _envWeatherSlider.Editable = enabled;
        if (_lodRealTreesSlider != null) _lodRealTreesSlider.Editable = enabled;
        if (_lodBouldersSlider != null) _lodBouldersSlider.Editable = enabled;
        if (_lodSmallRocksSlider != null) _lodSmallRocksSlider.Editable = enabled;
        if (_lodPlantsGrassSlider != null) _lodPlantsGrassSlider.Editable = enabled;
        if (_lodWaterFxSlider != null) _lodWaterFxSlider.Editable = enabled;
        if (_envApplyButton != null) _envApplyButton.Disabled = !enabled;
        if (_envResumeButton != null) _envResumeButton.Disabled = !enabled;
    }

    private void OpenPauseMenu()
    {
        if (_pauseMenuOpen || _watershedOverlay.IsIntroActive) return;
        _pauseMenuOpen = true;
        SetMouseLocked(false);
        _dragLooking = false;
        _waterBrushHeld = false;
        _hasStagedMonthChange = false;
        _hasStagedTimeChange = false;
        _hasStagedWeatherChange = false;
        if (_world != null)
        {
            _stagedMonthIndex = GetMonthIndexFromDoy((float)_world.Weather.DayOfYear.ToDisplayDouble());
            _stagedHour = Math.Clamp(_world.Weather.HourOfDay.Hours().ToDisplayDouble(), 0.0, 23.9);
            _stagedWeatherOverride = _world.Weather.Override;
        }
        SetPauseMenuInteractable(_seasonJumpTask == null);
        SyncEnvSlidersFromState();
        UpdateEnvControlPanelVisibility();
        UpdatePauseMenuStatusText();
    }

    private void ClosePauseMenu(bool lockMouse)
    {
        if (!_pauseMenuOpen || _seasonJumpTask != null) return;
        _pauseMenuOpen = false;
        _envMonthDragging = false;
        _envTimeDragging = false;
        _envWeatherDragging = false;
        _lodRealTreesDragging = false;
        _lodBouldersDragging = false;
        _lodSmallRocksDragging = false;
        _lodPlantsGrassDragging = false;
        _lodWaterFxDragging = false;
        _hasStagedMonthChange = false;
        _hasStagedTimeChange = false;
        _hasStagedWeatherChange = false;
        ReleaseEnvSliderFocus();
        UpdateEnvControlPanelVisibility();
        if (lockMouse && !_hud.InspectorOpen && !_watershedOverlay.IsGameplayMapOpen && !_noteDialogOpen)
            SetMouseLocked(true);
    }

    private void QuitSim()
    {
        ShutdownAllBackgroundSubsystems();
        SetMouseLocked(false);
        _liveBridge?.Dispose();
        _recorder.Dispose();
        GetTree().Quit();
    }

    private void TickBackgroundStageBCoverage(Meter px, Meter pz)
    {
        if (_quitting || _world == null)
            return;

        TerrainField terrain = _world.Terrain;
        StageBCoverageManager stageB = terrain.LocalFluvialErosion.StageBCoverage;
        if (stageB == null)
            return;

        int l0x = WorldGrid.WorldToCoord(WorldGridLevel.L0, px);
        int l0z = WorldGrid.WorldToCoord(WorldGridLevel.L0, pz);
        bool movedL0 = l0x != _lastStageBL0X || l0z != _lastStageBL0Z;

        if (movedL0)
        {
            _lastStageBL0X = l0x;
            _lastStageBL0Z = l0z;
            terrain.EnqueueStageAL9CoverageAround(px, pz);
            if (!SkipWatershed)
                terrain.EnqueueStageBNeighborhoodAround(px, pz);
        }
        if (!SkipWatershed) stageB.ThrowIfBackgroundFaulted();
    }

    private void DisposeStageBCompute()
    {
        try { _world?.Terrain?.LocalFluvialErosion.StageBCoverage?.DrainAndCancelBackgroundQueue(); }
        catch (Exception ex) { GD.PrintErr($"[Main] DisposeStageBCompute cancel queue failed: {ex.Message}"); }
        try { _world?.Terrain?.LocalFluvialErosion.StageBCoverage?.Dispose(); }
        catch (Exception ex) { GD.PrintErr($"[Main] DisposeStageBCompute StageBCoverage dispose failed: {ex.Message}"); }
        try { _world?.Terrain?.AttachStageBCompute(null); }
        catch (Exception ex) { GD.PrintErr($"[Main] DisposeStageBCompute detach failed: {ex.Message}"); }
        try { _gpuStageB?.Dispose(); }
        catch (Exception ex) { GD.PrintErr($"[Main] DisposeStageBCompute GpuStageB dispose failed: {ex.Message}"); }
        _gpuStageB = null;
    }

    private int RunVerifyGpuStageBCli()
    {
        try
        {
            using var gpuStageB = new GpuStageBCompute();
            GD.Print($"[VERIFY-GPU-STAGEB] Device: {gpuStageB.DeviceName} ({gpuStageB.BackendName})");
            var sw = Stopwatch.StartNew();
            using var terrain = new TerrainField(Seed: 20260412);
            double tFieldMs = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            UnifiedWatershedPartitionResult partition = UnifiedWatershedPartition.PartitionAroundSpawn(terrain);
            // Fixed 4.942620 kmÂ² headwater used by the real Vulkan resource test.
            UnifiedSubBasinDescriptor target = partition.WatershedAtOutlet(terrain.VoronoiTerrain,-6,30);
            double partMs = sw.Elapsed.TotalMilliseconds;
            GD.Print($"[VERIFY-GPU-STAGEB] TerrainField={tFieldMs:F0}ms Partition={partMs:F0}ms Target={target.Id} ({target.GridWidth}x{target.GridHeight})");

            GpuStageBCompute.StageBInvariantResult res = gpuStageB.VerifyGpuPhysicalInvariants(terrain, target);
            GD.Print($"[VERIFY-GPU-STAGEB] {res.Summary}");
            GD.Print($"[VERIFY-GPU-STAGEB] GPU={res.GpuSolveMs:F1}ms Cells={res.InBasinCellCount:N0} PourQ={res.PourPointQ:F3} MaxCarve={res.MaxIncisionMeters:F3}m VRAM={gpuStageB.LastAllocatedVramBytes / (1024.0 * 1024.0):F1}MB");
            GD.Print(res.Passed ? "[VERIFY-GPU-STAGEB] PASS" : "[VERIFY-GPU-STAGEB] FAIL");
            return res.Passed ? 0 : 1;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[VERIFY-GPU-STAGEB] FAIL: {ex}");
            return 1;
        }
    }

    private int RunVerifyGpuWatershedCli()
    {
        try
        {
            using var gpuStageB = new GpuStageBCompute();
            using var gpu = new GpuWatershedCompute();
            GD.Print($"[VERIFY-GPU-WATERSHED] Device: {gpu.DeviceName}");
            GpuWatershedCompute.GpuInvariantResult inv = gpu.VerifyGpuMassConservation();
            GD.Print($"[VERIFY-GPU-WATERSHED] {inv.Summary}");
            if (!inv.Passed)
                return 1;

            var sw = Stopwatch.StartNew();
            var terrain = new TerrainField(Seed: 20260412);
            terrain.AttachStageBCompute(gpuStageB);
            var weather = new RockiesWeatherModel(seed: 20260412);
            weather.Reset(Fraction.Of(121.0), HourOfDay.Hours(8.0));
            double tFieldMs = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            UnifiedWatershedPartitionResult partition = terrain.LocalFluvialErosion.StageBCoverage.GetCanonicalSurvey(0,0);
            UnifiedSubBasinDescriptor target = partition.WatershedAt(terrain.VoronoiTerrain,0,0);
            double partMs = sw.Elapsed.TotalMilliseconds;
            double areaSqMi = target.DrainageAreaM2.SquareMeters().ToDisplayDouble() / 2589988.110336;
            GD.Print($"[VERIFY-GPU-WATERSHED] TerrainField={tFieldMs:F0}ms Partition={partMs:F0}ms Target={target.Id} ({target.GridWidth}x{target.GridHeight}, {areaSqMi:F2} sq mi)");
            sw.Restart();
            UnifiedBasinStaticGrid staticGrid = UnifiedWatershedPartition.BuildRoutingGrid(terrain, target);
            double buildMs = sw.Elapsed.TotalMilliseconds;
            GD.Print($"[VERIFY-GPU-WATERSHED] BuildRoutingGrid={buildMs:F0}ms");

            sw.Restart();
            gpu.LoadSubBasin(staticGrid);
            double loadMs = sw.Elapsed.TotalMilliseconds;
            GD.Print($"[VERIFY-GPU-WATERSHED] LoadSubBasin={loadMs:F0}ms VRAM={gpu.AllocatedVramBytes / (1024.0 * 1024.0):F1}MB");
            sw.Restart();
            gpu.RunWinterSpinupGpu(weather, startDayOfYear: 274, targetDayOfYear: 121, targetHourOfDay: 8.0);
            double spinMs = sw.Elapsed.TotalMilliseconds;
            GD.Print($"[VERIFY-GPU-WATERSHED] RunWinterSpinupGpu={spinMs:F0}ms");

            // Warm 1st tick then time steady-state 1minTick + 20 KB publication + clipPack (SimTime 0 = May 1 08:00 AM!)
            double simStartSec = 0.0;
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(simStartSec));
            sw.Restart();
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(simStartSec + 60.0));
            double tick1MinMs = sw.Elapsed.TotalMilliseconds;
            uint wetTiles = gpu.ReadActiveTileCount();
            string prof = gpu.ProfileOneCanonicalMinute(weather, WorldTimeSeconds.Seconds(simStartSec + 120.0));
            GD.Print($"[VERIFY-GPU-WATERSHED] Breakdown: {prof}");

            sw.Restart();
            gpu.PublishResidentHydrology();
            double publicationMs = sw.Elapsed.TotalMilliseconds;

            sw.Restart();
            var cliClipUploader = new GodotClipmapUploader();
            ImageTexture clipTex = cliClipUploader.PackAndUpload(gpu, 0.0, 0.0, 0.5f, out Vector2 clipOrigin, out float clipSpan);
            double clipMs = sw.Elapsed.TotalMilliseconds;
            GD.Print($"[VERIFY-GPU-WATERSHED] 1minTick={tick1MinMs:F2}ms (wetTiles={wetTiles}/{gpu.TotalTileCount}) publication={publicationMs:F3}ms clipPack={clipMs:F2}ms");
            double gpuMs = loadMs + spinMs + tick1MinMs + publicationMs + clipMs;

            terrain.AttachUnified2mHydrology(gpu);
            bool sampled = terrain.TrySampleUnified2mSurfaceWater(Meter.Zero, Meter.Zero, out Meter surfD, out SpeedMps spd, out _, out _);
            bool sweOk = terrain.TrySampleWatershedSnowSweMeters(Meter.Zero, Meter.Zero, out Meter sweM);
            Fraction sat = terrain.SampleAuthoritative2mSoilSaturationFrac(Meter.Zero, Meter.Zero);
            terrain.AttachUnified2mHydrology(null);

            // Fast disk cache save + reload round-trip (< 1.5 s reload!)
            string cachePath = GetGpuWatershedCachePath();
            sw.Restart();
            bool saved = gpu.SaveToDiskCache(cachePath, seed: 20260412, targetDayOfYear: 121, targetHourOfDay: 8.0, weatherOverride: weather.Override);
            double cacheSaveMs = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            UnifiedSubBasinDescriptor cachedDesc = null;
            bool loadedCache = saved && gpu.TryLoadFromDiskCache(
                cachePath, seed: 20260412,
                targetDayOfYear: 121, Meter.Zero, Meter.Zero, out cachedDesc,
                clearOthers: true, targetHourOfDay: 8.0, weatherOverride: weather.Override);
            double cacheLoadMs = sw.Elapsed.TotalMilliseconds;
            bool cacheMatch = false;
            if (loadedCache && cachedDesc != null)
            {
                gpu.PublishResidentHydrology();
                terrain.AttachUnified2mHydrology(gpu);
                bool cSweOk = terrain.TrySampleWatershedSnowSweMeters(Meter.Zero, Meter.Zero, out Meter cSweM);
                bool cSurfOk = terrain.TrySampleUnified2mSurfaceWater(Meter.Zero, Meter.Zero, out Meter cSurfD, out _, out _, out _);
                terrain.AttachUnified2mHydrology(null);
                cacheMatch = cSweOk && cSurfOk
                    && Math.Abs(cSweM.Meters().ToDisplayDouble() - sweM.Meters().ToDisplayDouble()) < 1e-4
                    && Math.Abs(cSurfD.Meters().ToDisplayDouble() - surfD.Meters().ToDisplayDouble()) < 1e-4;
            }
            GD.Print($"[VERIFY-GPU-WATERSHED] DiskCache save={cacheSaveMs:F0}ms load={cacheLoadMs:F0}ms match={cacheMatch} path={cachePath}");

            // Pick a verified dry montane probe cell (< 3,050 m ASL) inside the sub-basin if (0, 0) lands in
            // high-alpine/glaciated terrain (or directly inside a river channel), so seasonal snowmelt verification
            // holds at any observer-independent spawn elevation.
            double spawnElevAslM = terrain.ValleyDatumAslMeters.Meters().ToDisplayDouble()
                + terrain.ElevationAt(Meter.Zero, Meter.Zero).Meters().ToDisplayDouble();
            double meltProbeX = 0.0;
            double meltProbeZ = 0.0;
            double meltProbeElevAslM = spawnElevAslM;
            bool spawnInChannel = sampled && surfD > UnifiedWatershedConstants.SurfaceWetThresholdMeters;
            if (spawnElevAslM >= 3050.0 || spawnInChannel)
            {
                double bestElev = double.PositiveInfinity;
                int wGrid = target.GridWidth;
                int hGrid = target.GridHeight;
                for (int gz = 0; gz < hGrid; gz += 4)
                {
                    int row = gz * wGrid;
                    for (int gx = 0; gx < wGrid; gx += 4)
                    {
                        int packed = staticGrid.Pack(row + gx);
                        if (packed < 0) continue;
                        UnifiedCell2mStatic c = staticGrid.GetCell(packed);
                        if (!c.InBasin) continue;
                        double eAsl = c.ElevAslMeters.Meters().ToDisplayDouble();
                        if (eAsl < bestElev)
                        {
                            Meter cxm = target.CellCenterWorldXMeters(gx);
                            Meter czm = target.CellCenterWorldZMeters(gz);
                            if (!gpu.TrySampleAt(cxm, czm, out _, out _, out Meter probeDepth, out _, out _, out _)
                                || probeDepth > UnifiedWatershedConstants.SurfaceWetThresholdMeters) continue;
                            bestElev = eAsl;
                            meltProbeX = cxm.Meters().ToDisplayDouble();
                            meltProbeZ = czm.Meters().ToDisplayDouble();
                            meltProbeElevAslM = eAsl;
                        }
                    }
                }
            }

            double mayProbeSweMeters = sweM.Meters().ToDisplayDouble();
            double mayProbeSurfMeters = surfD.Meters().ToDisplayDouble();
            if (Math.Abs(meltProbeX) > 1e-3 || Math.Abs(meltProbeZ) > 1e-3)
            {
                gpu.PublishResidentHydrology();
                terrain.AttachUnified2mHydrology(gpu);
                if (terrain.TrySampleWatershedSnowSweMeters(Meter.Create(meltProbeX), Meter.Create(meltProbeZ), out Meter mayPSwe))
                    mayProbeSweMeters = mayPSwe.Meters().ToDisplayDouble();
                if (terrain.TrySampleUnified2mSurfaceWater(Meter.Create(meltProbeX), Meter.Create(meltProbeZ), out Meter mayPSurf, out _, out _, out _))
                    mayProbeSurfMeters = mayPSurf.Meters().ToDisplayDouble();
                terrain.AttachUnified2mHydrology(null);
            }

            // Verify Jul 15 (DOY 196, 14:00) seasonal re-spin melts montane probe bare (or reduces peak alpine SWE).
            sw.Restart();
            weather.Reset(Fraction.Of(196.0), HourOfDay.Hours(14.0));
            gpu.ResetDynamicStateToZero();
            gpu.RunWinterSpinupGpu(weather, startDayOfYear: 274, targetDayOfYear: 196, targetHourOfDay: 14.0);
            double julSpinMs = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
            double julTick1MinMs = sw.Elapsed.TotalMilliseconds;
            uint julWetTiles = gpu.ReadActiveTileCount();
            gpu.PublishResidentHydrology();
            terrain.AttachUnified2mHydrology(gpu);
            bool julSweOk = terrain.TrySampleWatershedSnowSweMeters(Meter.Create(meltProbeX), Meter.Create(meltProbeZ), out Meter julSweM);
            bool julSurfOk = terrain.TrySampleUnified2mSurfaceWater(Meter.Create(meltProbeX), Meter.Create(meltProbeZ), out Meter julSurfD, out _, out _, out _);
            Fraction julSat = terrain.SampleAuthoritative2mSoilSaturationFrac(Meter.Create(meltProbeX), Meter.Create(meltProbeZ));
            terrain.AttachUnified2mHydrology(null);
            double julSweMeters = julSweM.Meters().ToDisplayDouble();
            double julSurfMeters = julSurfD.Meters().ToDisplayDouble();
            bool julBareOk = julSweOk && julSurfOk && julSurfMeters < 0.05
                && (meltProbeElevAslM < 3050.0
                    ? julSweMeters < 0.002
                    : (julSweMeters < 0.002 || julSweMeters < mayProbeSweMeters * 0.85));
            GD.Print($"[VERIFY-GPU-WATERSHED] Jul15(DOY196 14:00) respin={julSpinMs:F0}ms 1minTick={julTick1MinMs:F2}ms(wetTiles={julWetTiles}/{gpu.TotalTileCount}) probe({meltProbeX:F0},{meltProbeZ:F0} @{meltProbeElevAslM:F0}mASL maySwe={mayProbeSweMeters:F3}m julSwe={julSweMeters:F4}m sat={julSat.ToDisplayDouble():F2} surf={julSurfMeters:F4}m) bareOk={julBareOk}");

            // Verify multi-subbasin ridgeline clipmap compositing across two adjacent sub-basins
            bool multiClipOk = gpu.VerifyMultiSubBasinRidgelineClipmap(
                out int compBasins, out int westWetTexels, out int eastWetTexels);
            GD.Print($"[VERIFY-GPU-WATERSHED] MultiSubBasinRidgelineClipmap: ok={multiClipOk} compositedBasins={compBasins} westWet={westWetTexels} eastWet={eastWetTexels}");

            double surfMeters = surfD.Meters().ToDisplayDouble();
            bool drySpawnOk = spawnInChannel ? (mayProbeSurfMeters < 0.05) : (surfMeters < 0.05);
            bool spinBudgetOk = spinMs < 6000.0;
            bool tickBudgetOk = tick1MinMs < 4.0;
            bool publicationOk = publicationMs < 2.0;
            bool cacheOk = loadedCache && cacheMatch && cacheLoadMs < 1500.0;

            bool ok = inv.Passed && sampled && sweOk && multiClipOk
                && clipTex != null && clipTex.GetWidth() == GpuWatershedCompute.ClipmapSizePx
                && drySpawnOk && spinBudgetOk && tickBudgetOk && publicationOk && cacheOk && julBareOk;
            GD.Print($"[VERIFY-GPU-WATERSHED] SubBasin={target.Id} ({target.GridWidth}x{target.GridHeight}, VRAM={gpu.AllocatedVramBytes / (1024.0 * 1024.0):F1}MB) staticBuild={buildMs:F1}ms gpuSpinup+Clip={gpuMs:F1}ms spawn(swe={sweM.Meters().ToDisplayDouble():F3}m, sat={sat.ToDisplayDouble():F2}, surf={surfMeters:F4}m, spd={spd.Mps().ToDisplayDouble():F2}m/s) clip={clipOrigin}/{clipSpan}m");
            GD.Print($"[VERIFY-GPU-WATERSHED] Checks: massInv={inv.Passed} drySpawn(<0.05m)={drySpawnOk} spin(<6s)={spinBudgetOk} 1minTick(<4ms)={tickBudgetOk} publication(<2ms)={publicationOk} cache(<1.5s)={cacheOk} jul15Bare(<0.002m)={julBareOk} multiRidgelineClip={multiClipOk}");
            GD.Print(ok ? "[VERIFY-GPU-WATERSHED] PASS" : "[VERIFY-GPU-WATERSHED] FAIL");
            return ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[VERIFY-GPU-WATERSHED] FAIL: {ex}");
            return 1;
        }
    }

    private static string GetGpuWatershedCachePath()
        => ProjectSettings.GlobalizePath("res://.world_cache/gpu_watershed_v1.bin");

    private string GetSubBasinWatershedCachePath(
        UnifiedSubBasinId basinId,
        int seed,
        int targetDoy,
        double targetHourOfDay,
        RockiesWeatherOverride weatherOverride)
    {
        int hourMin = GpuWatershedCompute.QuantizeCacheHourMinutes(targetHourOfDay);
        string root = _args.TryGetValue("--profile-cache-dir", out string dir)
            ? dir : ProjectSettings.GlobalizePath("res://.world_cache/basins");
        return System.IO.Path.Combine(root, string.Create(CultureInfo.InvariantCulture, $"basin_{seed}_d{targetDoy}_h{hourMin:D4}_w{(int)weatherOverride}_{basinId.Value:X16}.bin"));
    }

    private static void ComputeWeatherEpoch(
        RockiesWeatherModel weather,
        out int epochDoy,
        out double epochHour,
        out double simSec)
    {
        simSec = weather.SimTimeSeconds.Seconds().ToDisplayDouble();
        double curDoyFloor = Math.Floor(weather.DayOfYear.ToDisplayDouble());
        double curHour = weather.HourOfDay.Hours().ToDisplayDouble();
        double curAbsDays = (curDoyFloor - 1.0) + curHour / 24.0;
        double epochAbsDays = curAbsDays - simSec / 86400.0;
        double epochDayFloor = Math.Floor(epochAbsDays);
        epochHour = (epochAbsDays - epochDayFloor) * 24.0;
        if (epochHour < 0.0 || epochHour >= 24.0)
            epochHour = 0.0;
        double wrappedDay0 = ((epochDayFloor % 365.0) + 365.0) % 365.0;
        epochDoy = Math.Clamp((int)Math.Floor(wrappedDay0) + 1, 1, 365);
    }

    // Only the main thread changes the requested page during play. The worker
    // rechecks its immutable request before expensive work and at replay boundaries.
    private sealed record RoutingPage(long X, long Z)
    {
        public static RoutingPage At(Meter x, Meter z) =>
            new(WorldGrid.WorldToCoordLong(WorldGridLevel.L3, x),
                WorldGrid.WorldToCoordLong(WorldGridLevel.L3, z));
    }

    private volatile RoutingPage _requestedRoutingPage;
    private volatile RoutingPage _acceptedRoutingPage;
    private RoutingPage _projectionRoutingPage;
    private WatershedRoutingHistory _routingWeather;

    private void InitializeGpuWatershedAt(Meter px, Meter pz)
    {
        if (_world == null || SkipWatershed) return;
        _gpuWatershed ??= new GpuWatershedCompute(_watershedBudget);
        if (_args.ContainsKey("--profile-watershed"))
            _gpuWatershed.MinuteTiming = ProfileRoutingMinute;
        ComputeWeatherEpoch(_world.Weather,out int epochDay,out double epochHour,out double simSec);
        long minute=(long)Math.Floor(simSec/60);
        bool bypass=_args.ContainsKey("--fresh-world") || _args.ContainsKey("--no-world-cache");
        _routingWeather = new WatershedRoutingHistory(_world.Terrain.Seed, epochDay, epochHour, _world.Weather.Override);
        _requestedRoutingPage = RoutingPage.At(px,pz);
        if (!ActivateRoutingWatershed(_gpuWatershed, _world.Terrain, _requestedRoutingPage, bypass, _routingWeather,
                reportPrewarm: _args.ContainsKey("--prewarm-cache"))
            || !_routingWeather.ReplayTo(_gpuWatershed, _activeSubBasin.Id, minute, () => _quitting))
            return;
        _lastGpuCanonicalMinute=minute;
        _gpuWatershed.PublishResidentHydrology();
        _acceptedRoutingPage = _requestedRoutingPage;
        _world.Terrain.AttachUnified2mHydrology(_gpuWatershed);
        GD.Print($"[Main] Unified 2m GPU watershed on {_gpuWatershed.DeviceName}, primary {_activeSubBasin.Id}, resident {_gpuWatershed.AllocatedVramBytes/(1024.0*1024.0):F1} MB");
    }

    private bool ActivateRoutingWatershed(GpuWatershedCompute gpu, TerrainField terrain, RoutingPage page,
        bool bypass, WatershedRoutingHistory history, bool reportPrewarm = false)
    {
        bool Superseded() => _quitting || !ReferenceEquals(_requestedRoutingPage, page);
        if (Superseded()) return false;
        var partition = terrain.LocalFluvialErosion.StageBCoverage.GetCanonicalSurvey(page.X, page.Z);
        if (Superseded()) return false;
        var survey = partition.WatershedAt(terrain.VoronoiTerrain, page.X, page.Z);
        var target = survey.ForPublicationIn(WorldGrid.ParentCoord(page.X,WorldGrid.LevelsL7ToL3), WorldGrid.ParentCoord(page.Z,WorldGrid.LevelsL7ToL3));
        if (Superseded()) return false;
        if (_activeSubBasin?.Id == target.Id && gpu.HasLoadedBasin) return true;

        gpu.PreparePrimarySwitch(target.Id);
        _activeSubBasin = null;
        if (Superseded()) return false;
        _loadingL7Total = 1;
        _loadingL7Done = 0;
        int day = history.EpochDay;
        double hour = history.EpochHour;
        var weather = history.EpochWeather;
        var path = GetSubBasinWatershedCachePath(target.Id,terrain.Seed,day,hour,weather.Override);
        using var progress = reportPrewarm ? new CacheWarmProgress(gpu, [target], b =>
            gpu.HasRoutingState(b.Id) || (!bypass && GpuWatershedCompute.TryReadWatershedKey(
                path,terrain.Seed,day,hour,weather.Override,out var key,out double seconds)
                && key == b.Id && seconds == 0)) : null;
        if (!gpu.TrySetPrimaryResidentSubBasin(target.Id))
        {
            if (Superseded()) return false;
            if (bypass || !gpu.TryLoadInitialWatershed(path,terrain.Seed,day,hour,weather.Override,target))
            {
                if (Superseded()) return false;
                progress?.BeginSimulation(target);
                bool runStage2 = _showcase == null || !_showcase.Stage1OnlyWatershed;
                gpu.LoadAndSpinUpWatershed(() => UnifiedWatershedPartition.BuildRoutingGrid(terrain,survey),
                    weather,274,day,hour,0,runStage2: runStage2);
                if (runStage2 && !_args.ContainsKey("--no-world-cache"))
                    gpu.SaveToDiskCache(path,terrain.Seed,day,hour,weather.Override,0,target.Id);
            }
            if (!gpu.TrySetPrimaryResidentSubBasin(target.Id))
                throw new InvalidOperationException($"Missing active watershed {target.Id} after initialization.");
        }
        _activeSubBasin = target;
        _loadingL7Done = 1;
        progress?.FinishBasin(target);
        return !Superseded();
    }

    private void TickGpuWatershed(Meter px, Meter pz, bool simPaused)
    {
        if (SkipWatershed || _gpuWatershed == null || !_watershedReadyForRouting)
            return;

        // Fail fast if Watershed2m-GPU hit any unhandled error.
        _gpuWatershed.ThrowIfBackgroundFaulted();

        var page = _requestedRoutingPage;
        bool changedPage = page.X != WorldGrid.WorldToCoordLong(WorldGridLevel.L3,px)
            || page.Z != WorldGrid.WorldToCoordLong(WorldGridLevel.L3,pz);
        if (changedPage)
            _requestedRoutingPage = page = RoutingPage.At(px,pz);

        // During a switch keep the existing clipmap at its world coordinates.
        if (_streamer?.Assets != null)
        {
            bool uploadedNew = ReferenceEquals(page, _acceptedRoutingPage)
                && _clipmapUploader.TryUploadLatest(_gpuWatershed, out _, out _, out _, out _);
            ImageTexture liveTex = _clipmapUploader.Texture;
            Vector2 originWorldXZ = _clipmapUploader.OriginWorldXZ;
            float spanM = _clipmapUploader.SpanMeters;
            bool originShifted = double.IsNaN(_lastPushedStreamerOriginX)
                || Math.Abs(_streamer.OriginXMeters - _lastPushedStreamerOriginX) > 0.01
                || Math.Abs(_streamer.OriginZMeters - _lastPushedStreamerOriginZ) > 0.01;
            if ((uploadedNew || originShifted) && liveTex != null)
            {
                float relOriginX = (float)(originWorldXZ.X - _streamer.OriginXMeters);
                float relOriginZ = (float)(originWorldXZ.Y - _streamer.OriginZMeters);
                _streamer.Assets.SetTerrainSurfaceHydroClipmap(liveTex, relOriginX, relOriginZ, spanM, enabled: true);
                _lastPushedStreamerOriginX = _streamer.OriginXMeters;
                _lastPushedStreamerOriginZ = _streamer.OriginZMeters;
            }
        }

        double wx = px.Meters().ToDisplayDouble();
        double wz = pz.Meters().ToDisplayDouble();
        ComputeWeatherEpoch(_world.Weather, out int epochDoy, out double epochHour, out double simSec);
        long curMin = (long)Math.Floor(simSec / 60.0);
        int deltaMin = (!simPaused && curMin > _lastGpuCanonicalMinute && (_showcase == null || !_showcase.Stage1OnlyWatershed))
            ? (int)Math.Min(curMin - _lastGpuCanonicalMinute, 60L)
            : 0;
        long startMinForTick = _lastGpuCanonicalMinute;
        if (deltaMin > 0)
            _lastGpuCanonicalMinute += deltaMin;

        var history = _routingWeather = _routingWeather.WithWeather(curMin,epochDoy,epochHour,_world.Weather.Override);
        bool movedClip = double.IsNaN(_lastGpuClipOriginX)
            || Math.Abs(wx - _lastGpuClipOriginX) >= 2.0
            || Math.Abs(wz - _lastGpuClipOriginZ) >= 2.0;
        float minuteFraction = (float)Math.Clamp((simSec - Math.Floor(simSec / 60.0) * 60.0) / 60.0, 0.0, 1.0);

        if (deltaMin <= 0 && !movedClip && !changedPage)
            return;

        _lastGpuClipOriginX = wx;
        _lastGpuClipOriginZ = wz;
        GpuWatershedCompute gpu = _gpuWatershed;
        bool bypassCache = _args.ContainsKey("--fresh-world") || _args.ContainsKey("--no-world-cache");
        bool publishHydrology = deltaMin > 0 || changedPage;

        var liveReq = new GpuWatershedCompute.CoalescedLiveRequest
        {
            PlayerX = px,
            PlayerZ = pz,
            WorldX = wx,
            WorldZ = wz,
            InterpAlpha = 1f,
            DeltaMinutes = deltaMin,
            StartMinuteForTick = startMinForTick,
            SyncResidents = changedPage,
            PublishHydrology = publishHydrology,
            DoClip = true,
            BypassCache = bypassCache,
            Terrain = _world.Terrain,
        };

        // Leave the last tenth of the interval for publication and jitter [D].
        long routingDeadline = _timeScale == 1.0 && !simPaused
            ? Stopwatch.GetTimestamp() + (long)((0.9 - minuteFraction) * 60.0 * Stopwatch.Frequency)
            : 0;
        gpu.PostCoalescedLiveRequest(in liveReq, req =>
        {
            bool Superseded() => _quitting || !ReferenceEquals(_requestedRoutingPage, page);
            if (Superseded() || req.Terrain == null) return;
            if (req.SyncResidents &&
                !ActivateRoutingWatershed(gpu, req.Terrain, page, req.BypassCache, history)) return;

            // A move can overtake an unstarted or partly replayed request. Use the
            // destination's own clock, never the outgoing basin's requested time.
            long end = req.StartMinuteForTick + req.DeltaMinutes;
            int tick = req.DeltaMinutes > 0 ? 1 : 0;
            long first = end - tick;
            if (!history.ReplayTo(gpu, _activeSubBasin.Id, first, Superseded)) return;
            gpu.ExecuteAsyncLiveTickAndPack(
                req.WorldX, req.WorldZ, req.InterpAlpha, tick, history.At(first),
                WorldTimeSeconds.Seconds(first * 60.0),
                publishHydrology: req.PublishHydrology,
                repackClipmap: req.DoClip,
                routingDeadline: req.DeltaMinutes == 1 ? routingDeadline : 0);
            if (!Superseded()) _acceptedRoutingPage = page;
        });
    }

    private void PushGpuWatershedClipmapToStreamer(double wx, double wz, float interpAlpha, bool force)
    {
        if (_gpuWatershed == null || !_gpuWatershed.HasLoadedBasin || _streamer?.Assets == null)
            return;

        bool movedClip = double.IsNaN(_lastGpuClipOriginX)
            || Math.Abs(wx - _lastGpuClipOriginX) >= 2.0
            || Math.Abs(wz - _lastGpuClipOriginZ) >= 2.0;
        if (!force && !movedClip)
            return;

        ImageTexture tex = _clipmapUploader.PackAndUpload(_gpuWatershed, wx, wz, interpAlpha, out Vector2 originWorldXZ, out float spanM);
        float relOriginX = (float)(originWorldXZ.X - _streamer.OriginXMeters);
        float relOriginZ = (float)(originWorldXZ.Y - _streamer.OriginZMeters);
        _streamer.Assets.SetTerrainSurfaceHydroClipmap(tex, relOriginX, relOriginZ, spanM, enabled: true);
        _lastGpuClipOriginX = wx;
        _lastGpuClipOriginZ = wz;
        _lastPushedStreamerOriginX = _streamer.OriginXMeters;
        _lastPushedStreamerOriginZ = _streamer.OriginZMeters;
    }

    private void UpdateWaterProjection(DynamicWaterField water,Meter x,Meter z)
    {
        var live=_gpuWatershed?.LiveWater;
        if (_pendingWaterProjection != null)
        {
            if (!_pendingWaterProjection.IsCompleted) return;
            var install=_pendingWaterProjection.GetAwaiter().GetResult();
            _pendingWaterProjection=null;
            if (live != null && ReferenceEquals(_projectionRoutingPage, _requestedRoutingPage))
            {
                install();
                _installedWaterRevision=_projectedWater.PublicationRevision;
            }
        }
        if (!ReferenceEquals(_acceptedRoutingPage, _requestedRoutingPage)) return;
        if (live == null)
        {
            _projectedWater=null;
            _installedWaterRevision=0;
            water.UpdateFocus(x,z);
            return;
        }
        if (live==_projectedWater && _projectionStage==water.SurfaceStateRevision &&
            (x-_projectionX).Abs()<WorldGrid.L0Meters && (z-_projectionZ).Abs()<WorldGrid.L0Meters) return;
        _projectedWater=live;
        _projectionX=x;
        _projectionZ=z;
        _projectionStage=water.SurfaceStateRevision;
        _projectionRoutingPage = _requestedRoutingPage;
        _pendingWaterProjection=Task.Run(()=>water.PrepareFocus(x,z,live));
    }

    private void DisposeGpuWatershed()
    {
        _pendingWaterProjection?.GetAwaiter().GetResult();
        _pendingWaterProjection=null;
        _projectedWater=null;
        _watershedReadyForRouting = false;
        if (_world != null)
            _world.Terrain.AttachUnified2mHydrology(null);
        if (_gpuWatershed != null)
        {
            _gpuWatershed.Dispose();
            _gpuWatershed = null;
        }
    }

    private void UpdateEnvControlPanelVisibility()
    {
        if (_pauseBackdrop == null) return;
        _pauseBackdrop.Visible = _pauseMenuOpen
            && !_watershedOverlay.IsIntroActive
            && !_watershedOverlay.IsGameplayMapOpen
            && !_noteDialogOpen
            && !_hud.NoteDialogOpen;
    }

    private void UpdatePauseMenuStatusText()
    {
        if (_envStatusLabel == null) return;
        if (_seasonJumpTask != null)
        {
            int dots = _seasonJumpSw != null ? (((int)(_seasonJumpSw.Elapsed.TotalSeconds * 2.5)) % 3) + 1 : 3;
            string suffix = new string('.', dots);
            string monthTag = string.IsNullOrEmpty(_seasonJumpTargetLabel) ? "" : $" ({_seasonJumpTargetLabel})";
            _envStatusLabel.Text = $"Updating season{monthTag}{suffix}";
            _envStatusLabel.AddThemeColorOverride("font_color", new Color(0.96f, 0.82f, 0.44f));
            _envStatusLabel.Visible = true;
            return;
        }
        if (_pauseMenuOpen && (_hasStagedMonthChange || _hasStagedTimeChange || _hasStagedWeatherChange))
        {
            _envStatusLabel.Text = "Pending changes â€” click Apply";
            _envStatusLabel.AddThemeColorOverride("font_color", new Color(0.70f, 0.84f, 0.98f));
            _envStatusLabel.Visible = true;
            return;
        }
        _envStatusLabel.Visible = false;
    }

    private static int GetMonthIndexFromDoy(float dayOfYear)
    {
        int doy = Math.Clamp((int)Math.Floor(dayOfYear), 1, 365);
        int dayOfMonth = doy;
        int monthIndex = 0;
        while (monthIndex < 11 && dayOfMonth > CalendarMonthDays[monthIndex])
        {
            dayOfMonth -= CalendarMonthDays[monthIndex];
            monthIndex++;
        }
        return monthIndex;
    }

    private static float GetMidMonthDoy(int monthIndex)
    {
        int idx = Math.Clamp(monthIndex, 0, 11);
        int doy = 15;
        for (int i = 0; i < idx; i++)
            doy += CalendarMonthDays[i];
        return doy;
    }

    private static string Format12HourLabel(double hours24)
    {
        double wrapped = ((hours24 % 24.0) + 24.0) % 24.0;
        int totalMinutes = Math.Clamp((int)Math.Round(wrapped * 60.0), 0, 1439);
        int hour24 = totalMinutes / 60;
        int minute = totalMinutes % 60;
        string suffix = hour24 >= 12 ? "PM" : "AM";
        int hour12 = hour24 % 12;
        if (hour12 == 0) hour12 = 12;
        return string.Create(CultureInfo.InvariantCulture, $"{hour12}:{minute:00} {suffix}");
    }

    private static int FindEnvWeatherPresetIndex(RockiesWeatherOverride ov)
    {
        for (int i = 0; i < EnvWeatherPresets.Length; i++)
        {
            if (EnvWeatherPresets[i].Override == ov)
                return i;
        }
        return 0;
    }

    private void ApplyEnvWeatherPreset(RockiesWeatherOverride ov, bool showNotice)
    {
        _world.SetWeatherOverride(ov);
        ResetLightningVisualAndAudioState();
        UpdateWorldEnvironment(forceSync: true);
        UpdateAtmosphere(Readout(), 0.0);
        SyncEnvSlidersFromState();
        if (showNotice)
        {
            int idx = FindEnvWeatherPresetIndex(ov);
            PrecipitationDynamicsSample precip = _world.CurrentPrecipitation;
            ShowNotice($"weather: {EnvWeatherPresets[idx].Label} ({precip.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble():0.0} mm/h, vis {precip.VisibilityMeters.Meters().ToDisplayDouble():0} m)");
        }
    }

    private static float WaterYearDayOffset(float doy)
        => doy >= 274.0f ? (doy - 274.0f) : (doy + (365.0f - 274.0f));

    private void SyncEcohydrologyAfterCalendarJump(float prevDoy, float targetDoy)
    {
        if (_world == null)
            return;
        _world.Terrain.AttachWeather(_world.Weather);
        bool isBackwardCalendarJump = targetDoy < prevDoy
            || WaterYearDayOffset(targetDoy) < WaterYearDayOffset(prevDoy);
        if (isBackwardCalendarJump)
            _world.Terrain.Ecohydrology.ResetLoadedCellsToOct1Baseline();

        // Replay loaded local L3 cells around the survivor to the new calendar timestamp so phenology updates immediately.
        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        int centerSubX = WorldGrid.WorldToCoord(WorldGridLevel.L3, px);
        int centerSubZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, pz);
        WorldTimeSeconds worldNow = WorldTimeSeconds.Seconds(_world.Weather.SimTimeSeconds.Seconds());
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                int sx = centerSubX + dx;
                int sz = centerSubZ + dz;
                if (_world.Terrain.HasEcohydrologyCell(sx, sz))
                    _world.Terrain.Ecohydrology.JumpCellToWorldTime(sx, sz, worldNow);
            }
        }
    }

    private void StartBackgroundSeasonJump(float targetDoy, float targetHour, bool closeMenuOnDone = true)
    {
        if (_seasonJumpTask != null && !_seasonJumpTask.IsCompleted)
            return;
        _seasonJumpTargetLabel = CalendarMonthNames[GetMonthIndexFromDoy(targetDoy)];
        _seasonJumpCloseMenuOnDone = closeMenuOnDone;
        bool applyWeather = _seasonJumpApplyWeather;
        RockiesWeatherOverride targetWeather = _seasonJumpTargetWeather;
        _seasonJumpApplyWeather = false;
        float prevDoy = (float)_world.Weather.DayOfYear.ToDisplayDouble();
        SetPauseMenuInteractable(false);
        UpdatePauseMenuStatusText();
        _seasonJumpSw = Stopwatch.StartNew();
        _seasonJumpTask = Task.Run(() =>
        {
            if (_quitting || _world == null)
                return;
            _world.ResetWeather(Fraction.Of(targetDoy), HourOfDay.Hours(targetHour));
            if (applyWeather)
                _world.SetWeatherOverride(targetWeather);
            SyncEcohydrologyAfterCalendarJump(prevDoy, targetDoy);
            if (_quitting)
                return;
            RespinGpuWatershedToCurrentWeather();
        });
    }

    private void RespinGpuWatershedToCurrentWeather()
    {
        if (_quitting || SkipWatershed || _gpuWatershed == null || !_watershedReadyForRouting || _world == null)
            return;
        ComputeWeatherEpoch(_world.Weather,out int epochDoy,out double epochHour,out double simSec);
        var (px,pz) = _world.ProjectedPositionMeters;
        var page = _requestedRoutingPage = RoutingPage.At(px,pz);
        _gpuWatershed.DiscardRoutingStates();
        _activeSubBasin = null;
        _routingWeather = _routingWeather.WithCalendarReset(epochDoy,epochHour,_world.Weather.Override);
        long minute = (long)Math.Floor(simSec / 60.0);
        if (!ActivateRoutingWatershed(_gpuWatershed,_world.Terrain,page,true,_routingWeather)
            || !_routingWeather.ReplayTo(_gpuWatershed, _activeSubBasin.Id, minute, () => _quitting))
            return;
        _gpuWatershed.PublishResidentHydrology();
        _lastGpuCanonicalMinute = minute;
        _acceptedRoutingPage = page;
        _lastGpuClipOriginX = _lastGpuClipOriginZ = double.NaN;
    }

    private void JumpToDayAndHour(float targetDoy, float targetHour)
    {
        long t0 = Stopwatch.GetTimestamp();
        float prevDoy = (float)_world.Weather.DayOfYear.ToDisplayDouble();
        _world.ResetWeather(Fraction.Of(targetDoy), HourOfDay.Hours(targetHour));
        ResetLightningVisualAndAudioState();
        SyncEcohydrologyAfterCalendarJump(prevDoy, targetDoy);
        _world.SyncDynamicEnvironment();
        RespinGpuWatershedToCurrentWeather();
        UpdateWorldEnvironment();
        SyncSeasonalFoliageUniforms(useRawElevation: false);
        SyncSnowpackLutToStreamer(forceImmediate: true);
        (Meter syncPx, Meter syncPz) = _world.ProjectedPositionMeters;
        _world.Terrain.DynamicWater.UpdateFocus(syncPx, syncPz);
        _dynamicWaterRenderer.Sync(
            _world.Terrain.DynamicWater,
            _streamer.OriginXMeters,
            _streamer.OriginZMeters,
            syncPx.Meters().ToDisplayDouble(),
            syncPz.Meters().ToDisplayDouble(),
            _world.Terrain);
        PushGpuWatershedClipmapToStreamer(syncPx.Meters().ToDisplayDouble(), syncPz.Meters().ToDisplayDouble(), 1.0f, force: true);
        UpdateAtmosphere(Readout(), 0.0);
        _streamer.UpdateStreaming(_world, LookForward3D(), _timeScale);
        _streamer.FlushPendingDynamicWaterObstacles(_world.Terrain.DynamicWater);
        SyncEnvSlidersFromState();
        _lastMonthJumpMs = GodotMath.TicksToMs(Stopwatch.GetTimestamp() - t0);
    }

    private void OnEnvMonthSliderChanged(double val)
    {
        if (_syncingEnvSliders || _envMonthLabel == null) return;
        int monthIdx = Math.Clamp((int)Math.Round(val) - 1, 0, 11);
        _stagedMonthIndex = monthIdx;
        _hasStagedMonthChange = _world == null || monthIdx != GetMonthIndexFromDoy((float)_world.Weather.DayOfYear.ToDisplayDouble());
        _envMonthLabel.Text = $"Month: {CalendarMonthNames[monthIdx]}";
        UpdatePauseMenuStatusText();
    }

    private void OnEnvMonthDragEnded(bool valueChanged)
    {
        _envMonthDragging = false;
        _envMonthSlider?.ReleaseFocus();
    }

    private void OnEnvTimeSliderChanged(double val)
    {
        if (_syncingEnvSliders || _envTimeLabel == null) return;
        double wrapped = Math.Clamp(val, 0.0, 23.99);
        _stagedHour = wrapped;
        _hasStagedTimeChange = _world == null
            || Math.Abs(wrapped - _world.Weather.HourOfDay.Hours().ToDisplayDouble()) >= 0.05;
        _envTimeLabel.Text = $"Time: {Format12HourLabel(wrapped)}";
        UpdatePauseMenuStatusText();
    }

    private void OnEnvTimeDragEnded(bool valueChanged)
    {
        _envTimeDragging = false;
        _envTimeSlider?.ReleaseFocus();
    }

    private void OnEnvWeatherSliderChanged(double val)
    {
        if (_syncingEnvSliders || _envWeatherLabel == null) return;
        int idx = Math.Clamp((int)Math.Round(val), 0, EnvWeatherPresets.Length - 1);
        _stagedWeatherOverride = EnvWeatherPresets[idx].Override;
        _hasStagedWeatherChange = _world == null || _stagedWeatherOverride != _world.Weather.Override;
        _envWeatherLabel.Text = $"Weather: {EnvWeatherPresets[idx].Label}";
        UpdatePauseMenuStatusText();
    }

    private void OnEnvWeatherDragEnded(bool valueChanged)
    {
        _envWeatherDragging = false;
        _envWeatherSlider?.ReleaseFocus();
    }

    private void ApplyAllLodSettings()
    {
        float realTreesM = LodRealTreesSteps[_lodRealTreesIdx].Meters;
        if (_streamer != null)
        {
            _streamer.SetRealTreesLodMeters(realTreesM);
            _streamer.SetBouldersLodMeters(LodBouldersSteps[_lodBouldersIdx].Meters);
            _streamer.SetSmallRocksLodMeters(LodDetailSteps[_lodSmallRocksIdx].Meters);
            _streamer.SetPlantsGrassLodMeters(LodDetailSteps[_lodPlantsGrassIdx].Meters);
            _streamer.SetWaterFxLodMeters(LodDetailSteps[_lodWaterFxIdx].Meters);
        }
        float waterFxM = LodDetailSteps[_lodWaterFxIdx].Meters;
        _turbulenceParticles?.SetWaterFxLodDistanceMeters(waterFxM);
        _dynamicWaterRenderer?.SetWaterFxLodDistanceMeters(waterFxM);
    }

    private void OnLodRealTreesSliderChanged(double val)
    {
        if (_syncingEnvSliders || _lodRealTreesLabel == null) return;
        _lodRealTreesIdx = Math.Clamp((int)Math.Round(val), 0, LodRealTreesSteps.Length - 1);
        var step = LodRealTreesSteps[_lodRealTreesIdx];
        _lodRealTreesLabel.Text = $"Real Trees: {step.Label}";
        _streamer?.SetRealTreesLodMeters(step.Meters);
    }

    private void OnLodBouldersSliderChanged(double val)
    {
        if (_syncingEnvSliders || _lodBouldersLabel == null) return;
        _lodBouldersIdx = Math.Clamp((int)Math.Round(val), 0, LodBouldersSteps.Length - 1);
        var step = LodBouldersSteps[_lodBouldersIdx];
        _lodBouldersLabel.Text = $"Boulders & Outcrops: {step.Label}";
        _streamer?.SetBouldersLodMeters(step.Meters);
    }

    private void OnLodSmallRocksSliderChanged(double val)
    {
        if (_syncingEnvSliders || _lodSmallRocksLabel == null) return;
        _lodSmallRocksIdx = Math.Clamp((int)Math.Round(val), 0, LodDetailSteps.Length - 1);
        var step = LodDetailSteps[_lodSmallRocksIdx];
        _lodSmallRocksLabel.Text = $"Small Rocks: {step.Label}";
        _streamer?.SetSmallRocksLodMeters(step.Meters);
    }

    private void OnLodPlantsGrassSliderChanged(double val)
    {
        if (_syncingEnvSliders || _lodPlantsGrassLabel == null) return;
        _lodPlantsGrassIdx = Math.Clamp((int)Math.Round(val), 0, LodDetailSteps.Length - 1);
        var step = LodDetailSteps[_lodPlantsGrassIdx];
        _lodPlantsGrassLabel.Text = $"Plants & Grass: {step.Label}";
        _streamer?.SetPlantsGrassLodMeters(step.Meters);
    }

    private void OnLodWaterFxSliderChanged(double val)
    {
        if (_syncingEnvSliders || _lodWaterFxLabel == null) return;
        _lodWaterFxIdx = Math.Clamp((int)Math.Round(val), 0, LodDetailSteps.Length - 1);
        var step = LodDetailSteps[_lodWaterFxIdx];
        _lodWaterFxLabel.Text = $"Water FX: {step.Label}";
        _streamer?.SetWaterFxLodMeters(step.Meters);
        _turbulenceParticles?.SetWaterFxLodDistanceMeters(step.Meters);
        _dynamicWaterRenderer?.SetWaterFxLodDistanceMeters(step.Meters);
    }

    private void OnEnvApplyPressed()
    {
        if (_seasonJumpTask != null || _world == null) return;

        bool monthChanged = _hasStagedMonthChange && _stagedMonthIndex != GetMonthIndexFromDoy((float)_world.Weather.DayOfYear.ToDisplayDouble());
        bool timeChanged = _hasStagedTimeChange;
        bool weatherChanged = _hasStagedWeatherChange && _stagedWeatherOverride != _world.Weather.Override;

        if (monthChanged)
        {
            float targetDoy = GetMidMonthDoy(_stagedMonthIndex);
            float targetHour = timeChanged
                ? (float)Math.Clamp(_stagedHour, 0.0, 23.99)
                : (float)_world.Weather.HourOfDay.Hours().ToDisplayDouble();
            _seasonJumpApplyWeather = weatherChanged;
            _seasonJumpTargetWeather = _stagedWeatherOverride;
            StartBackgroundSeasonJump(targetDoy, targetHour, closeMenuOnDone: true);
            return;
        }

        if (weatherChanged)
        {
            _world.SetWeatherOverride(_stagedWeatherOverride);
            ResetLightningVisualAndAudioState();
        }
        if (timeChanged)
        {
            double wrapped = Math.Clamp(_stagedHour, 0.0, 23.99);
            _world.SetWeatherHourOfDayWithinCurrentDay(HourOfDay.Hours(wrapped));
            _world.State.HourOfDay = HourOfDay.Hours(wrapped);
        }
        if (weatherChanged || timeChanged)
        {
            UpdateWorldEnvironment(forceSync: true);
            UpdateAtmosphere(Readout(), 0.0);
        }

        _hasStagedMonthChange = false;
        _hasStagedTimeChange = false;
        _hasStagedWeatherChange = false;
        SyncEnvSlidersFromState();
        _envSyncGraceFrames = 1;
        ClosePauseMenu(lockMouse: true);
        if (weatherChanged)
        {
            int idx = FindEnvWeatherPresetIndex(_world.Weather.Override);
            ShowNotice($"weather: {EnvWeatherPresets[idx].Label}");
        }
        else if (timeChanged)
        {
            ShowNotice($"time: {Format12HourLabel(_world.Weather.HourOfDay.Hours().ToDisplayDouble())}");
        }
    }

    private void SyncEnvSlidersFromState()
    {
        UpdateEnvControlPanelVisibility();
        if (_envControlPanel == null || _world == null) return;

        _syncingEnvSliders = true;
        try
        {
            if (!_envMonthDragging && !_hasStagedMonthChange)
            {
                int monthIdx = GetMonthIndexFromDoy((float)_world.Weather.DayOfYear.ToDisplayDouble());
                double expectedMonth = monthIdx + 1;
                if (Math.Abs(_envMonthSlider.Value - expectedMonth) >= 0.001)
                    _envMonthSlider.Value = expectedMonth;
                _envMonthLabel.Text = $"Month: {CalendarMonthNames[monthIdx]}";
            }

            if (!_envTimeDragging && !_hasStagedTimeChange)
            {
                double curHour = Math.Clamp(_world.Weather.HourOfDay.Hours().ToDisplayDouble(), 0.0, 23.9);
                if (Math.Abs(_envTimeSlider.Value - curHour) >= 0.001)
                    _envTimeSlider.Value = curHour;
                _envTimeLabel.Text = $"Time: {Format12HourLabel(curHour)}";
            }

            if (!_envWeatherDragging && !_hasStagedWeatherChange)
            {
                int weatherIdx = FindEnvWeatherPresetIndex(_world.Weather.Override);
                if (Math.Abs(_envWeatherSlider.Value - weatherIdx) >= 0.001)
                    _envWeatherSlider.Value = weatherIdx;
                _envWeatherLabel.Text = $"Weather: {EnvWeatherPresets[weatherIdx].Label}";
            }

            if (!_lodRealTreesDragging && _lodRealTreesSlider != null)
            {
                if (Math.Abs(_lodRealTreesSlider.Value - _lodRealTreesIdx) >= 0.001)
                    _lodRealTreesSlider.Value = _lodRealTreesIdx;
                _lodRealTreesLabel.Text = $"Real Trees: {LodRealTreesSteps[_lodRealTreesIdx].Label}";
            }
            if (!_lodBouldersDragging && _lodBouldersSlider != null)
            {
                if (Math.Abs(_lodBouldersSlider.Value - _lodBouldersIdx) >= 0.001)
                    _lodBouldersSlider.Value = _lodBouldersIdx;
                _lodBouldersLabel.Text = $"Boulders & Outcrops: {LodBouldersSteps[_lodBouldersIdx].Label}";
            }
            if (!_lodSmallRocksDragging && _lodSmallRocksSlider != null)
            {
                if (Math.Abs(_lodSmallRocksSlider.Value - _lodSmallRocksIdx) >= 0.001)
                    _lodSmallRocksSlider.Value = _lodSmallRocksIdx;
                _lodSmallRocksLabel.Text = $"Small Rocks: {LodDetailSteps[_lodSmallRocksIdx].Label}";
            }
            if (!_lodPlantsGrassDragging && _lodPlantsGrassSlider != null)
            {
                if (Math.Abs(_lodPlantsGrassSlider.Value - _lodPlantsGrassIdx) >= 0.001)
                    _lodPlantsGrassSlider.Value = _lodPlantsGrassIdx;
                _lodPlantsGrassLabel.Text = $"Plants & Grass: {LodDetailSteps[_lodPlantsGrassIdx].Label}";
            }
            if (!_lodWaterFxDragging && _lodWaterFxSlider != null)
            {
                if (Math.Abs(_lodWaterFxSlider.Value - _lodWaterFxIdx) >= 0.001)
                    _lodWaterFxSlider.Value = _lodWaterFxIdx;
                _lodWaterFxLabel.Text = $"Water FX: {LodDetailSteps[_lodWaterFxIdx].Label}";
            }
        }
        finally
        {
            _syncingEnvSliders = false;
        }
    }

    private void UpdateWaterToolBadge()
    {
        if (_waterBadgePanel == null) return;
        bool show = _waterTool != DynamicWaterTool.Off || _dynamicWaterRenderer.DebugOverlayVisible;
        _waterBadgePanel.Visible = show;
        if (!show) return;

        _waterBadgePanel.Position = new Vector2(16.0f, 16.0f);

        string toolName = FormatWaterToolName(_waterTool);
        string debugTag = _dynamicWaterRenderer.DebugOverlayVisible
            ? $" Â· Debug {_dynamicWaterRenderer.WetBlockCount}/{_dynamicWaterRenderer.ActiveBlockCount} wet blocks Â· {_turbulenceParticles.ActiveParticleCount} ptcl"
            : "";
        _waterBadgeLabel.Text = $"Water [F5]: {toolName} Â· Log {_waterLogAngleDeg:0}Â° [F6] Â· Gap {_waterLogUnderGapFrac:0.00} [F7] Â· Overlay [F8]{debugTag}";
    }

    private static string FormatWaterToolName(DynamicWaterTool tool) => tool switch
    {
        DynamicWaterTool.DropLog => "Drop Log",
        DynamicWaterTool.DropBoulder => "Drop Boulder",
        DynamicWaterTool.DigBed => "Dig Bed",
        DynamicWaterTool.RaiseBerm => "Raise Berm",
        DynamicWaterTool.RemoveObstacle => "Remove Obstacle",
        _ => "Off",
    };

    private bool WaterToolAvailable(double x, double z)
    {
        if (!_watershedReadyForRouting || _seasonJumpTask != null ||
            !ReferenceEquals(_acceptedRoutingPage, _requestedRoutingPage)) return false;
        var (px,pz) = _world.ProjectedPositionMeters;
        if (RoutingPage.At(px,pz) != _requestedRoutingPage) return false;
        return _world.Terrain.TrySampleUnified2mSurfaceWater(
            Meter.Create(x), Meter.Create(z), out _, out _, out _, out _);
    }

    private void ApplyWaterToolAtScreenPos(Vector2 screenPos, bool singleClick)
    {
        if (!TryRaycastGroundOrWater(screenPos, out double wx, out double wz))
        {
            if (singleClick)
                ShowNotice("no terrain or water target in range");
            return;
        }

        if (!WaterToolAvailable(wx,wz))
        {
            if (singleClick) ShowNotice("water interaction waiting for local terrain");
            return;
        }
        try { ApplyWaterTool(wx, wz, singleClick); }
        catch (WaterInputUnavailableException)
        {
            if (singleClick) ShowNotice("water interaction needs the full target at one time");
        }
    }

    private void ApplyWaterTool(double wx, double wz, bool singleClick)
    {
        const double halfLen = 1.45, logRadius = 0.24, brushRadius = 1.25;
        DynamicWaterField dyn = _world.Terrain.DynamicWater;
        switch (_waterTool)
        {
            case DynamicWaterTool.DropLog when singleClick:
            {
                double rad = Mathf.DegToRad(_waterLogAngleDeg);
                double dx = Math.Cos(rad) * halfLen;
                double dz = Math.Sin(rad) * halfLen;
                dyn.AddLog(
                    Meter.Create(wx - dx),
                    Meter.Create(wz - dz),
                    Meter.Create(wx + dx),
                    Meter.Create(wz + dz),
                    Meter.Create(logRadius),
                    Fraction.Of(_waterLogUnderGapFrac));
                ShowNotice($"placed log ({_waterLogAngleDeg:0}Â°, gap {_waterLogUnderGapFrac:0.00})");
                break;
            }
            case DynamicWaterTool.DropBoulder when singleClick:
                dyn.AddBoulder(Meter.Create(wx), Meter.Create(wz));
                ShowNotice("placed river boulder");
                break;
            case DynamicWaterTool.DigBed:
                dyn.ModifyBed(
                    Meter.Create(wx),
                    Meter.Create(wz),
                    Meter.Create(brushRadius),
                    Meter.Create(singleClick ? -0.22 : -0.10));
                break;
            case DynamicWaterTool.RaiseBerm:
                dyn.ModifyBed(
                    Meter.Create(wx),
                    Meter.Create(wz),
                    Meter.Create(brushRadius),
                    Meter.Create(singleClick ? 0.22 : 0.10));
                break;
            case DynamicWaterTool.RemoveObstacle when singleClick:
                bool removed = dyn.RemoveNearestPlayerObstacle(Meter.Create(wx), Meter.Create(wz));
                ShowNotice(removed ? "removed player obstacle" : "no player obstacle within 8 ft");
                break;
        }
    }

    private bool TryRaycastGroundOrWater(Vector2 screenPos, out double worldX, out double worldZ)
    {
        Vector3 rayOrigin = _camera.ProjectRayOrigin(screenPos);
        Vector3 rayDir = _camera.ProjectRayNormal(screenPos);
        double ox = _streamer.OriginXMeters;
        double oz = _streamer.OriginZMeters;

        const float maxDistMeters = 85.0f;
        const float stepMeters = 0.25f;
        Vector3 prev = rayOrigin;
        for (float t = 0.5f; t <= maxDistMeters; t += stepMeters)
        {
            Vector3 p = rayOrigin + rayDir * t;
            double wx = p.X + ox;
            double wz = p.Z + oz;
            double groundY = _world.Terrain.ElevationAt(Meter.Create(wx), Meter.Create(wz)).Meters().ToDisplayDouble();
            double targetY = groundY;
            if (_world.Terrain.DynamicWater.TrySampleWater(Meter.Create(wx), Meter.Create(wz), out WaterSample dynWs)
                && dynWs.IsSubmerged)
            {
                double surfY = groundY + dynWs.WaterDepthMeters.Meters().ToDisplayDouble();
                if (surfY > targetY) targetY = surfY;
            }
            if (p.Y <= targetY)
            {
                Vector3 hit = (prev + p) * 0.5f;
                worldX = hit.X + ox;
                worldZ = hit.Z + oz;
                return true;
            }
            prev = p;
        }

        worldX = 0.0;
        worldZ = 0.0;
        return false;
    }

    private void ScaleTime(int direction)
    {
        _paused = false;
        _timeScaleIndex = Math.Clamp(_timeScaleIndex + direction, 0, TimeScales.Length - 1);
        _timeScale = TimeScales[_timeScaleIndex];
    }
}
