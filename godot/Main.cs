#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;
using Godot;
using MikeSurvival.GpuCompute;
using MikeSurvival.Model;
using MikeSurvival.WalkSim;

namespace MikeSurvival.Godot;

/// <summary>3D terrain playground root. Drives <see cref="TerrainWorld"/> with
/// WASD movement, mouse look, and a rotating third-person perspective camera,
/// while running the HUD, inspector, audio, weather, and session recorder.</summary>
public partial class Main : Node3D
{
    private const float CameraBackDistanceMeters = 3.8f;
    private const float CameraShoulderRightMeters = 0.45f;
    private const float CameraPivotHeightMeters = 1.55f;
    private const float CameraDefaultPitchDeg = -10.0f;
    private const float CameraMinPitchDeg = -48.0f;
    private const float CameraMaxPitchDeg = 35.0f;
    private const float CameraFovDeg = 62.0f;
    private const float KeyTurnRadPerSec = 2.0f;

    private const double MaxFrameSeconds = 0.5;
    private const double SessionLogIntervalSeconds = 15.0 * 60.0;
    private const double CarryKg = 20.0;
    private const double MealKcal = 600.0;
    private const double DrinkWaterL = 0.5;
    private const double ElectrolyteSodiumKg = 0.0005;
    private const string RoutingLoadPhase = "Preparing the starting watershed";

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

    private static readonly string[] CalendarMonthNames =
    {
        "Jan", "Feb", "Mar", "Apr", "May", "Jun",
        "Jul", "Aug", "Sep", "Oct", "Nov", "Dec",
    };

    private static readonly Key[] TrackedHotkeys =
    {
        Key.Escape, Key.M, Key.F9, Key.Space, Key.Tab,
        Key.I, Key.K, Key.F2, Key.F4, Key.F5, Key.F6, Key.F7, Key.F8,
        Key.X, Key.V, Key.Key0, Key.Backspace, Key.P, Key.C, Key.E, Key.Q,
        Key.G, Key.F, Key.T, Key.Z, Key.R, Key.L, Key.S,
        Key.Key1, Key.Key2, Key.Key3, Key.Key4, Key.Key5,
        Key.Equal, Key.KpAdd, Key.Minus, Key.KpSubtract, Key.Bracketleft, Key.Bracketright,
    };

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

    private TerrainWorld _world = null!;
    private readonly SessionRecorder _recorder = new();
    private readonly Dictionary<Key, bool> _keyWasDown = new();
    private readonly MouseLookController _mouseLook = new();
    private readonly FramePerfTracker _perfTracker = new();
    private readonly PauseEnvMenu _pauseMenu = new();
    private readonly WaterToolBadge _waterToolBadge = new();

    private TerrainStreamer3D _streamer = null!;
    private DynamicWaterRenderer3D _dynamicWaterRenderer = null!;
    private TurbulenceParticles3D _turbulenceParticles = null!;
    private LightningVisuals3D _lightningVisuals = null!;
    private bool _hasLastLightningPollTime;
    private WorldTimeSeconds _lastLightningPollTime;
    private readonly List<EcoLightningStrikeEvent> _liveLightningEvents = new(4);
    private readonly List<(CellCoord Coord, double DelaySeconds)> _pendingLightningCellRefreshes = new(4);
    private Survivor3D _survivor = null!;
    private Node3D _cameraYawRig = null!;
    private Node3D _cameraPitchRig = null!;
    private Camera3D _camera = null!;
    private SkyMotion? _skyMotion;
    private DirectionalLight3D _sunLight = null!;
    private WorldEnvironment _worldEnv = null!;
    private Sky _sky = null!;
    private RockiesSkyClouds3D _skyClouds = null!;
    private readonly Vector4[] _activeCloudFlashes = new Vector4[4];
    private Precipitation3D _precipitation3D = null!;
    private SnowTracks3D _snowTracks3D = null!;
    private SnowDeformMesh3D _snowDeformMesh3D = null!;
    private SnowClods3D _snowClods3D = null!;
    private SnowDeformMesh3D.SampleBaseSnowSurface? _sampleSnowDeformSurfaceDelegate;
    private WalkHud _hud = null!;
    private ScreenshotNoteDialog _noteDialog = null!;
    private FeedbackNoteCapture _noteCapture = null!;
    private WatershedGenOverlay _watershedOverlay = null!;
    private AudioController _audio = null!;
    private bool _pauseMenuOpen => _pauseMenu.IsOpen;
    private bool _noteDialogOpen => _noteCapture?.IsDialogOpen == true;
    private bool _noteCaptureInProgress => _noteCapture?.IsCaptureInProgress == true;

    private float _yawRad;
    private float _pitchRad = Mathf.DegToRad(CameraDefaultPitchDeg);
    private double _lastOdometerMeters;

    private double _timeScale = 1.0;
    private int _timeScaleIndex;
    private bool _paused;
    private int _presetIndex = PacePresets.WalkIndex;
    private int _packIndex;
    private double _customPackKg = -1.0;
    private int _clothingIndex = 1;
    private double _tempOffsetC;
    private int _lastSnowpackRevision = -1;
    private double _snowLutSyncCooldownSeconds;
    private float _smoothedBootSinkMeters;
    private bool _hasSmoothedBootSink;
    private Func<double, double, double>? _sampleTerrainElevationDelegate;
    private bool _isSnowBench;
    private SnowBenchMode? _snowBench;
    private bool _carrying;
    private bool _cruise;
    private string _notice = "";
    private double _noticeTimerSeconds;
    private readonly Stopwatch _localTerrainWait = new();
    private Second _remainingGameplayTime = Second.Zero;
    private string? _localTerrainError;

    private string _shotPath = "";
    private int _shotFrames = 45;
    private int _shotFrame;
    private LiveDevBridge? _liveBridge;
    private string? _liveBridgeToken;
    private readonly List<string> _liveBridgeAllowDirs = new();
    private bool _disablePlayAssets;
    private ShowcaseDirector? _showcase;
    private readonly List<ShowcaseLightningEvent> _dueShowcaseLightning = new(4);
    private bool _showcaseCaptureInFlight;
    private Stopwatch? _showcaseRenderSw;
    private Stopwatch? _showcaseSteadySw;
    private int _showcaseSteadyStartFrame;
    private bool _hasShowcaseGroundYSmooth;
    private double _showcaseGroundYSmoothMeters;

    private readonly List<CellCoord> _dirtyBedCells = new();
    private int _lastDirtyBedCellCount;
    private volatile bool _quitting;
    private bool _shutdownCompleted;

    private DynamicWaterTool _waterTool = DynamicWaterTool.Off;
    private float _waterLogAngleDeg;
    private double _waterLogUnderGapFrac;
    private bool _waterBrushHeld;
    private double _waterBrushCooldownSeconds;
    private double _lastMonthJumpMs;
    private Task? _seasonJumpTask;
    private Stopwatch? _seasonJumpSw;
    private string _seasonJumpTargetLabel = "";
    private bool _seasonJumpApplyWeather;
    private RockiesWeatherOverride _seasonJumpTargetWeather;
    private bool _seasonJumpCloseMenuOnDone;
    private int _envSyncGraceFrames;
    private double _lastRowWorldSeconds;
    private double _postIntroInputGuardSeconds;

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
    private double _loadingStageElapsedSeconds;
    private bool _loadingFarRingFromCache;

    private GpuWatershedCompute? _gpuWatershed;
    private GpuStageBCompute? _gpuStageB;
    private WatershedGpuBudget _watershedBudget = null!;
    private readonly GodotClipmapUploader _clipmapUploader = new();
    private int _lastStageBL0X = int.MinValue;
    private int _lastStageBL0Z = int.MinValue;
    private volatile UnifiedSubBasinDescriptor? _activeSubBasin;

    private volatile bool _watershedReadyForRouting;
    private bool _cliSkipWatershed;
    private bool SkipWatershed => _cliSkipWatershed || (_showcase != null && _showcase.SkipWatershed);

    private volatile int _loadingWatershedDone;
    private volatile int _loadingWatershedTotal;
    private long _lastGpuCanonicalMinute = long.MinValue;
    private Task<Action>? _pendingWaterProjection;
    private ILiveWaterView? _projectedWater;
    private Meter _projectionX, _projectionZ;
    private int _projectionStage, _installedWaterRevision;
    private double _lastGpuClipOriginXMeters = double.NaN;
    private double _lastGpuClipOriginZMeters = double.NaN;
    private double _lastPushedStreamerOriginXMeters = double.NaN;
    private double _lastPushedStreamerOriginZMeters = double.NaN;
    private Task<bool>? _gpuInitTask;
    private bool _loadingCellsFromCache;
    private WeatherState _weather = WeatherState.Clear;
    private float _windPhase;
    private readonly Dictionary<string, string?> _args = new();
    private float _meshErrorPixels = 1f;
    private long _profileRoutingResume;
    private bool _watchingWindowSize;
    private bool _hasGlobalRainWetness;
    private bool _hasGlobalWindDirXZ;

    private bool _wasLocalSnowActive;
    private Func<double, double, double>? _sampleSnowSurfaceYDelegate;
    private Func<double, double, float>? _sampleSnowCanopyShadeDelegate;
    private Func<double, double, Vector2>? _samplePrecipSurfaceDelegate;
    private Action<double, double, double, List<Precipitation3D.PrecipObstacle>>? _collectPrecipObstaclesDelegate;

    private volatile RoutingPage? _requestedRoutingPage;
    private volatile RoutingPage? _acceptedRoutingPage;
    private RoutingPage? _projectionRoutingPage;
    private volatile WatershedRoutingHistory? _routingWeather;

    public override void _Ready()
    {
        ParseArgs();
        _cliSkipWatershed = _args.ContainsKey("--skip-watershed");
        int watershedGpuPercent = 10;
        if (TryGetArgInt("--watershed-gpu-percent", out int parsedGpuPct))
        {
            if (parsedGpuPct is < 1 or > 100)
                throw new ArgumentException("--watershed-gpu-percent requires an integer from 1 to 100.");
            watershedGpuPercent = parsedGpuPct;
        }
        else if (_args.ContainsKey("--watershed-gpu-percent"))
        {
            throw new ArgumentException("--watershed-gpu-percent requires an integer from 1 to 100.");
        }

        _watershedBudget = new WatershedGpuBudget { TimePercent = watershedGpuPercent };
        if (_args.ContainsKey("--profile-watershed"))
            RenderingServer.ViewportSetMeasureRenderTime(GetViewport().GetViewportRid(), true);
        _disablePlayAssets = _args.ContainsKey("--no-play-assets");
        if (TryHandleCliOrBenchMode())
            return;

        _hud = new WalkHud();
        _noteDialog = new ScreenshotNoteDialog();
        _noteCapture = new FeedbackNoteCapture(_noteDialog);
        _watershedOverlay = new WatershedGenOverlay();
        _audio = new AudioController();

        if (TryGetArgValue("--showcase-script", out string showcasePath))
            _showcase = ShowcaseDirector.LoadFromFile(showcasePath);

        BuildWorld();
        (Meter startX, Meter startZ) = _world.ProjectedPositionMeters;
        _world.Terrain.EnqueueStageAL9CoverageAround(startX, startZ);
        BuildTerrain3D();
        BuildEnvironment3D();
        BuildSurvivorAndCamera();
        BuildPrecipitationAndSnow3D();
        BuildPauseAndWaterUi();

        Vector2 viewSize = GetViewport().GetVisibleRect().Size;
        _hud.Layer = 10;
        AddChild(_hud);
        _hud.Initialize(viewSize);
        _hud.InspectorToggled += OnInspectorToggled;

        AddChild(_noteDialog);
        _noteDialog.Initialize(viewSize);

        AddChild(_watershedOverlay);
        _watershedOverlay.Initialize(viewSize);
        AddChild(_audio);
        SyncEnvSlidersFromState();

        if (_showcase != null)
        {
            _timeScale = _showcase.TimeScale;
            _yawRad = Mathf.DegToRad((float)_showcase.InitialKeyframe.YawDegrees);
            _pitchRad = Mathf.DegToRad((float)Math.Clamp(_showcase.InitialKeyframe.PitchDegrees, -85.0, 85.0));
            _survivor.Visible = false;
            _hud.Visible = false;
            _waterToolBadge.SetVisible(false);
            _pauseMenu.SetPauseBackdropVisible(false);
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
            if (TryGetArgInt("--scale", out int scaleIndex))
                SetTimeScaleIndex(scaleIndex);
            if (TryGetArgInt("--autowalk", out int presetIndex))
                _presetIndex = Math.Clamp(presetIndex, 0, PacePresets.Ordered.Count - 1);
            if (TryGetArgFloat("--yaw", out float yawDeg))
                _yawRad = Mathf.DegToRad(yawDeg);
        }

        _world.SetHeading(AngleRad.Radians(_yawRad));
        if (!_args.ContainsKey("--shot") && !_args.ContainsKey("--live-bridge") && _showcase == null)
            _recorder.Open();
        WorldReadout initialReadout = Readout();
        _lastRowWorldSeconds = initialReadout.ElapsedWorldSeconds;
        _lastOdometerMeters = initialReadout.OdometerMeters;

        ParseShotArgs();
        if (_args.ContainsKey("--stats"))
            _hud.SetInspectorOpen(true);
        if (TryGetArgDouble("--pack-kg", out double parsedPackKg))
            _customPackKg = Math.Clamp(parsedPackKg, 0.0, 60.0);

        bool noWorldCache = _args.ContainsKey("--no-world-cache");
        bool freshWorld = _args.ContainsKey("--fresh-world");
        _streamer.UseWorldStartupCache = !noWorldCache && !_args.ContainsKey("--profile-cache-dir");
        _streamer.ForceFreshWorldStartup = freshWorld;

        (Meter initPx, Meter initPz) = _world.ProjectedPositionMeters;
        bool skipIntro = (_args.ContainsKey("--live-bridge") || _args.ContainsKey("--shot") || _showcase != null)
            && !_args.ContainsKey("--profile-loading-screen");
        if (skipIntro)
        {
            BootstrapImmediateStart(initPx, initPz);
        }
        else
        {
            UpdateWorldEnvironment(skipEcohydrology: true);
            _mouseLook.SetLocked(false);
            _watershedOverlay.StartWorldLoading(_world.Terrain, initPx, initPz, "Mapping surrounding valleys and rivers...", 0.04f);
            _watershedOverlay.RefreshCurrentMapSnapshot();
            BeginWatershedWorldLoad();
            WorldReadout bootReadout = Readout();
            UpdateAtmosphere(bootReadout, 0.0, forceSyncLut: true);
            UpdateHud(bootReadout, _paused, 0.0);
        }

        TryStartLiveBridge();
        _perfTracker.MarkProcessEnd();
    }

    private void BootstrapImmediateStart(Meter initPx, Meter initPz)
    {
        var swBoot = Stopwatch.StartNew();
        _world.Terrain.EnsureStageAL9CoverageAround(initPx, initPz);
        GD.Print($"[Main] Boot StageA-L9: {swBoot.ElapsedMilliseconds} ms");
        swBoot.Restart();
        _world.Terrain.EnsureStageBActiveSubBasinAround(initPx, initPz, waitForEcohydrologyIdle: false);
        GD.Print($"[Main] Boot StageB: {swBoot.ElapsedMilliseconds} ms (published pages={_world.Terrain.StageBCoverage.CachedL3ContainerCount})");
        swBoot.Restart();
        UpdateWorldEnvironment(forceSync: true);
        _streamer.UpdateStreaming(_world, LookForward3D(), _timeScale, immediateBootstrap: true);
        GD.Print($"[Main] Boot Streamer: {swBoot.ElapsedMilliseconds} ms");
        swBoot.Restart();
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
            if (InitializeGpuWatershedAt(initPx, initPz))
            {
                GD.Print($"[Main] Boot GpuWatershed: {swBoot.ElapsedMilliseconds} ms");
                _watershedReadyForRouting = true;
                _world.Terrain.EnqueueStageBNeighborhoodAround(initPx, initPz);
                PushGpuWatershedClipmapToStreamer(initPx.Meters().ToDisplayDouble(), initPz.Meters().ToDisplayDouble(), 1.0f, force: true);
            }
            else
            {
                GD.Print($"[Main] Boot GpuWatershed skipped/superseded: {swBoot.ElapsedMilliseconds} ms");
            }
        }

        // Place survivor and atmosphere AFTER GPU watershed snowpack is attached so frame 1 uses GPU snow height.
        if (_showcase != null)
        {
            _showcase.ResolveKeyframeHeights(SampleShowcaseSurfaceYMeters);
            PlaceShowcaseCamera(_showcase.EvaluateAtMotionTime(0.0), deltaSeconds: 0.0);
            UpdateAtmosphere(Readout(), 0.0, forceSyncLut: true);
            _showcaseRenderSw = Stopwatch.StartNew();
        }
        else
        {
            PlaceSurvivorAndCamera(0f, 0.0, moving: false);
            WorldReadout bootReadout = Readout();
            UpdateAtmosphere(bootReadout, 0.0, forceSyncLut: true);
            UpdateHud(bootReadout, _paused, 0.0);
        }
        _world.StartAsyncWeatherWindWorker();
    }

    private void BuildSurvivorAndCamera()
    {
        _survivor = new Survivor3D();
        AddChild(_survivor);

        _cameraYawRig = new Node3D();
        AddChild(_cameraYawRig);

        _cameraPitchRig = new Node3D
        {
            Position = new Vector3(0f, CameraPivotHeightMeters, 0f),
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
            Position = new Vector3(CameraShoulderRightMeters, 0.28f, CameraBackDistanceMeters),
        };
        _cameraPitchRig.AddChild(_camera);
        _camera.MakeCurrent();
    }

    // [D] Keep projected LOD transitions consistent across native resolutions.
    private void UpdateMeshLodThreshold()
    {
        Vector2I size = GetWindow().Size;
        if (size.X <= 0 || size.Y <= 0) return;
        GetViewport().MeshLodThreshold = _meshErrorPixels * Math.Max(1f, size.Y / 900f);
    }

    private void BeginWatershedWorldLoad()
    {
        MarkPressedHotkeysAsDown();
        _postIntroInputGuardSeconds = 0.25;
        _mouseLook.SetLocked(false);
        _mouseLook.CancelDrag();

        _loadingStage = WorldLoadingStage.DiscoverWatershed;
        _loadingStageElapsedSeconds = 0.0;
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
                _streamer.Stage1InitializeBasinCells(_world);
                _watershedOverlay.RefreshCurrentMapSnapshot();
                _streamer.Stage2StartFarRingAsync(_world.Terrain, out _loadingFarRingFromCache);
                _loadingStage = WorldLoadingStage.BuildFarRing;
                _loadingStageElapsedSeconds = 0.0;
                _watershedOverlay.SetLoadingProgress(
                    0.12f,
                    _loadingFarRingFromCache ? "Loading saved horizon..." : "Generating distant mountain horizon...");
                break;
            }

            case WorldLoadingStage.BuildFarRing:
                _loadingStageElapsedSeconds += Math.Max(0.0, delta);
                if (_streamer.TryCompleteStagedFarRing())
                {
                    _watershedOverlay.SetLoadingProgress(0.28f, "Preparing terrain, forests & creeks...");
                    _loadingStage = WorldLoadingStage.StartCells;
                    _loadingStageElapsedSeconds = 0.0;
                }
                else
                {
                    float animP = 0.12f + 0.15f * (1f - MathF.Exp(-(float)_loadingStageElapsedSeconds * 0.85f));
                    _watershedOverlay.SetLoadingProgress(
                        animP,
                        _loadingFarRingFromCache ? "Loading saved horizon..." : "Generating distant mountain horizon...");
                }
                break;

            case WorldLoadingStage.StartCells:
            {
                _streamer.Stage3StartCells(_world, LookForward3D(), _timeScale,
                    out int totalCells, out _loadingCellsFromCache);
                string startVerb = _loadingCellsFromCache ? "Loading saved terrain" : "Building terrain, forests & creeks";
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
                    string stepVerb = _loadingCellsFromCache ? "Loading saved terrain" : "Building terrain, forests & creeks";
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
                    _loadingWatershedDone = 0;
                    _loadingWatershedTotal = 0;
                    _watershedOverlay.SetLoadingProgress(0.88f, RoutingLoadPhase + "...");
                    _loadingStage = WorldLoadingStage.InitializeGpuWatershed;
                    _loadingStageElapsedSeconds = 0.0;
                    _gpuInitTask = Task.Run(() => InitializeGpuWatershedAt(px, pz));
                }
                break;
            }

            case WorldLoadingStage.InitializeGpuWatershed:
            {
                _loadingStageElapsedSeconds += Math.Max(0.0, delta);
                if (_gpuInitTask == null || _gpuInitTask.IsCompleted)
                {
                    bool gpuInitOk = false;
                    if (_gpuInitTask != null)
                    {
                        Task<bool> gpuTask = _gpuInitTask;
                        _gpuInitTask = null;
                        try
                        {
                            gpuInitOk = gpuTask.GetAwaiter().GetResult();
                        }
                        catch (Exception ex)
                        {
                            GD.PrintErr($"[Main] Fatal GPU watershed initialization error: {ex.GetBaseException()}");
                            QuitSim(1);
                            return;
                        }
                    }
                    if (_args.ContainsKey("--profile-watershed"))
                        GD.Print($"[Main] Boot GpuWatershed: {Math.Round(_loadingStageElapsedSeconds * 1000)} ms (staged)");
                    if (gpuInitOk)
                    {
                        _watershedReadyForRouting = true;
                        (Meter gpx, Meter gpz) = _world.ProjectedPositionMeters;
                        _world.Terrain.EnqueueStageBNeighborhoodAround(gpx, gpz);
                        PushGpuWatershedClipmapToStreamer(gpx.Meters().ToDisplayDouble(), gpz.Meters().ToDisplayDouble(), 1.0f, force: true);
                    }
                    _watershedOverlay.SetLoadingProgress(0.96f, "Placing survivor & atmosphere...");
                    _loadingStage = WorldLoadingStage.FinalizeAndEnter;
                }
                else
                {
                    int done = _loadingWatershedDone;
                    int total = _loadingWatershedTotal;
                    float frac = total > 0
                        ? Math.Clamp((float)done / total, 0f, 1f)
                        : (1f - MathF.Exp(-(float)_loadingStageElapsedSeconds * 0.55f));
                    float animP = 0.88f + 0.07f * frac;
                    _watershedOverlay.SetLoadingProgress(animP, $"{RoutingLoadPhase}...");
                }
                break;
            }

            case WorldLoadingStage.FinalizeAndEnter:
            {
                PlaceSurvivorAndCamera(0f, 0.0, moving: false);
                WorldReadout r = Readout();
                UpdateAtmosphere(r, 0.0, forceSyncLut: true);
                UpdateHud(r, _paused, 0.0);
                MarkPressedHotkeysAsDown();
                _postIntroInputGuardSeconds = 0.25;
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

        if (_isSnowBench && _snowBench != null)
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

        if (_noteDialogOpen || _noteCaptureInProgress)
            return;

        if (_pauseMenuOpen)
        {
            if (@event is InputEventMouseButton pm && !pm.Pressed)
            {
                _mouseLook.CancelDrag();
                _waterBrushHeld = false;
            }
            return;
        }

        Viewport vp = GetViewport();
        Vector2 viewSize = vp.GetVisibleRect().Size;
        float sceneRightEdge = viewSize.X - _hud.ActivePanelWidthPx;

        if (@event is InputEventMouseButton mb)
        {
            if (!mb.Pressed)
            {
                _mouseLook.CancelDrag();
                _waterBrushHeld = false;
            }
            bool inScene = mb.Position.X < sceneRightEdge;
            if (mb.ButtonIndex == MouseButton.Left)
            {
                if (_waterTool != DynamicWaterTool.Off)
                {
                    if (mb.Pressed && inScene && !_paused && !_hud.InspectorOpen && !_localTerrainWait.IsRunning && _localTerrainError == null)
                    {
                        Vector2 aimPos = _mouseLook.IsLocked
                            ? new Vector2(sceneRightEdge * 0.5f, viewSize.Y * 0.5f)
                            : mb.Position;
                        _waterBrushHeld = true;
                        _waterBrushCooldownSeconds = 0.07;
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
                    bool wasLocked = _mouseLook.IsLocked;
                    _mouseLook.BeginDrag(mb.Position, lockCursor: true);
                    if (!wasLocked)
                        ShowNotice("mouse look on (Esc for menu)");
                }
                else if (!mb.Pressed)
                {
                    _mouseLook.CancelDrag();
                }
            }
            else if (mb.ButtonIndex == MouseButton.Right)
            {
                if (mb.Pressed && inScene && !_hud.InspectorOpen)
                    _mouseLook.BeginDrag(mb.Position, lockCursor: false);
                else
                    _mouseLook.CancelDrag();
            }
            else if ((mb.ButtonIndex == MouseButton.WheelUp || mb.ButtonIndex == MouseButton.WheelDown) && mb.Pressed)
            {
                // Ignore scroll-wheel time scaling when hovering HUD, inspector, or any GUI control.
                bool overUi = !inScene || _hud.InspectorOpen || vp.GuiGetHoveredControl() != null;
                if (!overUi)
                    ScaleTime(mb.ButtonIndex == MouseButton.WheelUp ? 1 : -1);
            }
        }
        else if (@event is InputEventMouseMotion mm)
        {
            if (_mouseLook.TryProcessMouseMotion(
                mm, vp, viewSize, sceneRightEdge,
                _pauseMenu.IsAnyEnvSliderDragging(),
                Mathf.DegToRad(CameraMinPitchDeg),
                Mathf.DegToRad(CameraMaxPitchDeg),
                ref _yawRad,
                ref _pitchRad))
            {
                _world.SetHeading(AngleRad.Radians(_yawRad));
            }
        }
    }

    public override void _Process(double delta)
    {
        if (_quitting)
            return;

        if (_liveBridge?.VisualLeaseActive == true)
        {
            _liveBridge.DrainOnMainThread();
            _perfTracker.ResetPreviousFrameTimestamp();
            return;
        }

        if (_isSnowBench && _snowBench != null)
        {
            _snowBench.Tick(delta);
            _liveBridge?.DrainOnMainThread();
            if (_shotPath.Length > 0 && ++_shotFrame >= _shotFrames)
                SaveShotAndQuit();
            _perfTracker.MarkProcessEnd();
            return;
        }

        double renderAndEngineMs = _perfTracker.BeginProcessAndGetRenderAndEngineMs(out long processStartTicks);

        if (TickActiveModals(delta))
        {
            _perfTracker.MarkProcessEnd();
            return;
        }

        if (_postIntroInputGuardSeconds > 0.0)
            _postIntroInputGuardSeconds = Math.Max(0.0, _postIntroInputGuardSeconds - Math.Min(delta, 0.05));

        TickNoticeTimer(delta);

        if (!TickSimulationStep(
            delta,
            out bool isShowcase,
            out ShowcasePose showcasePose,
            out ShowcasePreviewFrame? dueShowcasePreview,
            out bool simPaused,
            out bool noteBlocking,
            out bool mapOpen,
            out double worldAdvanceMs,
            out double envMs))
        {
            _perfTracker.MarkProcessEnd();
            return;
        }

        TickVisualSync(
            delta,
            processStartTicks,
            renderAndEngineMs,
            worldAdvanceMs,
            envMs,
            isShowcase,
            in showcasePose,
            dueShowcasePreview,
            simPaused,
            noteBlocking,
            mapOpen);

        _perfTracker.MarkProcessEnd();
    }

    private void TickNoticeTimer(double delta)
    {
        if (_noticeTimerSeconds > 0.0)
        {
            _noticeTimerSeconds -= delta;
            if (_noticeTimerSeconds <= 0.0)
                _notice = "";
        }
    }

    private bool TickActiveModals(double delta)
    {
        if (_seasonJumpTask != null)
        {
            if (_seasonJumpTask.IsCompleted)
            {
                Task jumpTask = _seasonJumpTask;
                _seasonJumpTask = null;
                bool jumpSucceeded = false;
                try
                {
                    jumpTask.GetAwaiter().GetResult();
                    jumpSucceeded = true;
                }
                catch (Exception ex)
                {
                    GD.PrintErr($"[Main] Season jump failed: {ex.GetBaseException().Message}");
                    ShowNotice($"season jump failed: {ex.GetBaseException().Message}");
                }
                finally
                {
                    _pauseMenu.SetInteractable(true);
                }

                if (jumpSucceeded)
                {
                    if (_seasonJumpSw != null)
                    {
                        _seasonJumpSw.Stop();
                        _lastMonthJumpMs = _seasonJumpSw.Elapsed.TotalMilliseconds;
                    }
                    WorldReadout syncReadout = SyncVisualsAfterSeasonJump();
                    _pauseMenu.ClearStagedChanges();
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
                else
                {
                    _seasonJumpSw?.Stop();
                    _seasonJumpCloseMenuOnDone = false;
                    SyncEnvSlidersFromState();
                    UpdateHud(Readout(), _paused || _pauseMenuOpen, 0.0);
                }
                // Return cleanly so the completion frame never double-steps or discards synchronous water sync.
                return true;
            }

            TickNoticeTimer(delta);
            UpdateEnvControlPanelVisibility();
            UpdatePauseMenuStatusText();
            UpdateWaterToolBadge();
            if (!_pauseMenuOpen)
                UpdateHud(Readout(), true, delta);
            _liveBridge?.DrainOnMainThread();
            return true;
        }

        if (_watershedOverlay.IsIntroActive)
        {
            UpdateEnvControlPanelVisibility();
            StepWatershedWorldLoad(delta);
            _liveBridge?.DrainOnMainThread(startupLoadingOnly: true);
            return true;
        }

        return false;
    }

    private bool TickSimulationStep(
        double delta,
        out bool isShowcase,
        out ShowcasePose showcasePose,
        out ShowcasePreviewFrame? dueShowcasePreview,
        out bool simPaused,
        out bool noteBlocking,
        out bool mapOpen,
        out double worldAdvanceMs,
        out double envMs)
    {
        isShowcase = _showcase != null;
        showcasePose = default;
        dueShowcasePreview = null;
        noteBlocking = false;
        mapOpen = false;
        double elapsedWorldSeconds;

        if (_showcase != null)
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
                LogShowcaseFinished();
                QuitSim();
                simPaused = true;
                worldAdvanceMs = 0.0;
                envMs = 0.0;
                return false;
            }
            if (_showcaseSteadySw == null && _showcase.RenderedFrames >= 15)
            {
                _showcaseSteadyStartFrame = _showcase.RenderedFrames;
                _showcaseSteadySw = Stopwatch.StartNew();
            }

            _world.TeleportTo(Meter.Create(showcasePose.XMeters), Meter.Create(showcasePose.ZMeters));
            _yawRad = Mathf.DegToRad((float)showcasePose.YawDegrees);
            _pitchRad = Mathf.DegToRad((float)showcasePose.PitchDegrees);
            _world.SetHeading(AngleRad.Radians(_yawRad));
            _world.SetIdle(LoadKg.Zero, LoadKg.Zero);
            _survivor.Visible = false;
            _hud.Visible = false;
            _waterToolBadge.SetVisible(false);
            _pauseMenu.SetPauseBackdropVisible(false);

            simPaused = false;
            elapsedWorldSeconds = showcaseSimAdvanceSec;
        }
        else if (_liveBridge?.VisualFreezePending == true)
        {
            simPaused = true;
            elapsedWorldSeconds = 0.0;
        }
        else
        {
            bool ctrlHeld = Input.IsKeyPressed(Key.Ctrl);
            mapOpen = _watershedOverlay.IsGameplayMapOpen;
            noteBlocking = _noteDialogOpen || _noteCaptureInProgress;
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
            if (!noteBlocking && !_pauseMenuOpen)
            {
                if ((terrainReady && _remainingGameplayTime == Second.Zero) || mapOpen)
                {
                    if (autowalk && !mapOpen)
                        ApplyMovementVector(0f, 1f);
                    else
                        ReadControls(delta);
                }
                else if (_localTerrainWait.IsRunning || _localTerrainError != null)
                {
                    // Keep Stats Inspector accessible during local terrain wait or failure per design/shell-design.md.
                    if (JustPressed(Key.Tab) || JustPressed(Key.I))
                        _hud.ToggleInspector();
                }
            }

            if (_seasonJumpTask != null)
            {
                simPaused = true;
                worldAdvanceMs = 0.0;
                envMs = 0.0;
                return false;
            }

            simPaused = _paused || !terrainReady;
            elapsedWorldSeconds = simPaused ? 0.0 : Math.Min(delta, MaxFrameSeconds) * _timeScale;
        }

        long tWorld0 = Stopwatch.GetTimestamp();
        if (!simPaused && elapsedWorldSeconds > 0.0)
        {
            if (isShowcase && elapsedWorldSeconds > 600.0)
            {
                double nextHour = _world.Weather.HourOfDay.Hours().ToDisplayDouble() + elapsedWorldSeconds / 3600.0;
                AdvanceToHourOfDay(nextHour);
            }
            else if (isShowcase)
            {
                _world.Advance(Second.Create(elapsedWorldSeconds));
            }
            else
            {
                Second request = _remainingGameplayTime > Second.Zero
                    ? _remainingGameplayTime
                    : Second.Create(elapsedWorldSeconds);
                if (!_world.Advance(request, out _remainingGameplayTime))
                {
                    BeginLocalTerrainWait();
                    simPaused = _remainingGameplayTime == request;
                }
                else
                {
                    EndLocalTerrainWait();
                }
            }
        }
        worldAdvanceMs = GodotMath.StopwatchTicksToMilliseconds(Stopwatch.GetTimestamp() - tWorld0);

        long tEnv0 = Stopwatch.GetTimestamp();
        UpdateWorldEnvironment(forceSync: isShowcase && elapsedWorldSeconds > 600.0);
        envMs = GodotMath.StopwatchTicksToMilliseconds(Stopwatch.GetTimestamp() - tEnv0);

        TickHeldWaterBrush(delta, isShowcase, noteBlocking, mapOpen);
        return true;
    }

    private void LogShowcaseFinished()
    {
        if (_showcase == null) return;
        double wallSec = _showcaseRenderSw != null ? _showcaseRenderSw.Elapsed.TotalSeconds : 0.0;
        int frames = _showcase.RenderedFrames;
        double fps = wallSec > 1e-4 ? frames / wallSec : 0.0;
        string steadyInfo = "";
        if (_showcaseSteadySw != null && frames > _showcaseSteadyStartFrame)
        {
            double steadySec = _showcaseSteadySw.Elapsed.TotalSeconds;
            int steadyFrames = frames - _showcaseSteadyStartFrame;
            double steadyFps = steadySec > 1e-4 ? steadyFrames / steadySec : 0.0;
            steadyInfo = string.Create(CultureInfo.InvariantCulture, $", steady({steadyFrames}f)={steadyFps:F2} fps");
        }
        GD.Print(string.Create(CultureInfo.InvariantCulture,
            $"[Showcase] Finished {frames} frames in {wallSec:F2}s ({fps:F2} fps{steadyInfo}). Quitting cleanly."));
    }

    private void TickVisualSync(
        double delta,
        long processStartTicks,
        double renderAndEngineMs,
        double worldAdvanceMs,
        double envMs,
        bool isShowcase,
        in ShowcasePose showcasePose,
        ShowcasePreviewFrame? dueShowcasePreview,
        bool simPaused,
        bool noteBlocking,
        bool mapOpen)
    {
        long tReadout0 = Stopwatch.GetTimestamp();
        WorldReadout readout = Readout();
        double readoutMs = GodotMath.StopwatchTicksToMilliseconds(Stopwatch.GetTimestamp() - tReadout0);

        long tStreamer0 = Stopwatch.GetTimestamp();
        _streamer.UpdateStreaming(_world, LookForward3D(), _timeScale);
        double streamerMs = GodotMath.StopwatchTicksToMilliseconds(Stopwatch.GetTimestamp() - tStreamer0);

        (Meter dynPx, Meter dynPz) = _world.ProjectedPositionMeters;
        double dynWx = dynPx.Meters().ToDisplayDouble();
        double dynWz = dynPz.Meters().ToDisplayDouble();
        double dynWy = SampleTerrainElevationNonSolvingMeters(dynWx, dynWz);
        DynamicWaterField dynamicWater = _world.Terrain.DynamicWater;

        _dynamicWaterRenderer?.RebaseOrigin(_streamer.OriginXMeters, _streamer.OriginZMeters);
        _turbulenceParticles?.RebaseOrigin(_streamer.OriginXMeters, _streamer.OriginZMeters, dynWx, dynWy, dynWz);

        double particlesMs = 0.0;
        double lightningPollMs = 0.0;
        TickGpuWatershed(dynPx, dynPz, simPaused);
        long tFocus0 = Stopwatch.GetTimestamp();
        _streamer.FlushPendingDynamicWaterObstacles(dynamicWater);
        UpdateWaterProjection(dynamicWater, dynPx, dynPz);
        double dynFocusMs = GodotMath.StopwatchTicksToMilliseconds(Stopwatch.GetTimestamp() - tFocus0);

        if (!simPaused && _turbulenceParticles != null)
        {
            long tParticles0 = Stopwatch.GetTimestamp();
            _turbulenceParticles.UpdateParticles(
                dynamicWater,
                _streamer.OriginXMeters,
                _streamer.OriginZMeters,
                dynWx,
                dynWy,
                dynWz,
                (float)Math.Min(delta, 0.05),
                _sampleSnowSurfaceYDelegate ??= SampleSolidSnowSurfaceYMetersFast);
            particlesMs = GodotMath.StopwatchTicksToMilliseconds(Stopwatch.GetTimestamp() - tParticles0);
        }

        long tDirtyBed0 = Stopwatch.GetTimestamp();
        dynamicWater.GetAndClearDirtyBedCells(_dirtyBedCells);
        if (_gpuWatershed != null)
            _streamer.AppendWatershedBedChanges(_gpuWatershed, _dirtyBedCells);
        _lastDirtyBedCellCount = _dirtyBedCells.Count;
        if (_dirtyBedCells.Count > 0 || _streamer.HasPendingDirtyBedCells)
            _streamer.RebuildDirtyBedCells(_world, _dirtyBedCells);
        double dirtyBedMs = GodotMath.StopwatchTicksToMilliseconds(Stopwatch.GetTimestamp() - tDirtyBed0);

        double dynRenderSyncMs = 0.0;
        if (_dynamicWaterRenderer != null)
        {
            long tDynRender0 = Stopwatch.GetTimestamp();
            _dynamicWaterRenderer.Sync(
                dynamicWater,
                _streamer.OriginXMeters,
                _streamer.OriginZMeters,
                dynWx,
                dynWz,
                _world.Terrain);
            dynRenderSyncMs = GodotMath.StopwatchTicksToMilliseconds(Stopwatch.GetTimestamp() - tDynRender0);
        }

        if (isShowcase && _dueShowcaseLightning.Count > 0)
        {
            for (int li = 0; li < _dueShowcaseLightning.Count; li++)
            {
                ShowcaseLightningEvent lev = _dueShowcaseLightning[li];
                BridgeTriggerLightning(
                    hasX: true, x: showcasePose.XMeters + lev.DeltaXMeters,
                    hasZ: true, z: showcasePose.ZMeters + lev.DeltaZMeters,
                    hasPeakKa: lev.PeakCurrentKiloAmps.HasValue, peakCurrentKiloAmps: lev.PeakCurrentKiloAmps ?? 0.0,
                    holdSeconds: (float)(lev.HoldSeconds ?? 0.0));
            }
            _dueShowcaseLightning.Clear();
        }

        if (!simPaused && _lightningVisuals != null)
        {
            long tLight0 = Stopwatch.GetTimestamp();
            PollAndProcessLiveLightning(dynPx, dynPz);
            TickPendingLightningCellRefreshes(delta);
            lightningPollMs = GodotMath.StopwatchTicksToMilliseconds(Stopwatch.GetTimestamp() - tLight0);
        }
        _lightningVisuals?.UpdateBolts(simPaused ? 0.0 : delta, _streamer.OriginXMeters, _streamer.OriginZMeters);

        float movedMeters = (float)Math.Max(0.0, readout.OdometerMeters - _lastOdometerMeters);
        _lastOdometerMeters = readout.OdometerMeters;
        bool moving = !isShowcase && _world.IsMoving && _world.CreditedSpeedMps > SpeedMps.Zero && !simPaused;

        long tCam0 = Stopwatch.GetTimestamp();
        if (isShowcase)
            PlaceShowcaseCamera(in showcasePose, delta);
        else
            PlaceSurvivorAndCamera(movedMeters, delta, moving);
        double cameraMs = GodotMath.StopwatchTicksToMilliseconds(Stopwatch.GetTimestamp() - tCam0);

        long tAtmo0 = Stopwatch.GetTimestamp();
        UpdateAtmosphere(readout, simPaused ? 0.0 : delta);
        double atmoMs = GodotMath.StopwatchTicksToMilliseconds(Stopwatch.GetTimestamp() - tAtmo0);

        TickBackgroundStageBCoverage(dynPx, dynPz);

        double hudMs = 0.0;
        if (!isShowcase)
        {
            UpdateWaterToolBadge();
            UpdateEnvControlPanelVisibility();
            UpdatePauseMenuStatusText();
            if (_envSyncGraceFrames > 0)
                _envSyncGraceFrames--;
            if (_watershedOverlay.IsGameplayMapOpen)
                _watershedOverlay.UpdateGameplayMap(_world.Terrain, dynPx, dynPz);

            if (readout.ElapsedWorldSeconds - _lastRowWorldSeconds >= SessionLogIntervalSeconds)
            {
                _lastRowWorldSeconds = readout.ElapsedWorldSeconds;
                _recorder.Row(readout);
            }
            if (!noteBlocking && !mapOpen && !_pauseMenuOpen && _recorder.Opened && JustPressed(Key.L))
            {
                _recorder.WriteNow(readout);
                ShowNotice("wrote session log row");
            }

            bool shownPaused = _noteCaptureInProgress ? _noteCapture.PausedBeforeNote : simPaused;
            long tHud0 = Stopwatch.GetTimestamp();
            UpdateHud(readout, shownPaused, delta);
            hudMs = GodotMath.StopwatchTicksToMilliseconds(Stopwatch.GetTimestamp() - tHud0);
        }

        long tAudio0 = Stopwatch.GetTimestamp();
        PrecipitationDynamicsSample audioPrecip = _world.CurrentPrecipitation;
        double audioPrecipMmH = audioPrecip.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble();
        double audioRainFrac = 1.0 - Math.Clamp(audioPrecip.SnowFrac.ToDisplayDouble(), 0.0, 1.0);
        _world.Terrain.SampleAvailableBedAndWatershedWater(dynPx, dynPz, out _, out WaterSample audioWater);
        float audioLocalWetness = (float)Math.Clamp(audioWater.WetnessFrac.ToDisplayDouble(), 0.0, 1.0);
        double groundSnowDepthMeters = _world.CurrentSnowSupport.SnowDepthMeters.Meters().ToDisplayDouble();
        _audio.UpdateAudio(
            readout, _weather, _windPhase, _timeScale, simPaused, delta,
            SampleNearbyStreamAudioGain(), audioPrecipMmH, audioRainFrac, audioLocalWetness,
            groundSnowDepthMeters, HudSurfaceName(readout));
        double audioMs = GodotMath.StopwatchTicksToMilliseconds(Stopwatch.GetTimestamp() - tAudio0);

        double processMs = GodotMath.StopwatchTicksToMilliseconds(Stopwatch.GetTimestamp() - processStartTicks);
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
            MeshRebuildMs = _dynamicWaterRenderer?.LastMeshRebuildMs ?? 0.0,
            SurfaceTexMs = _dynamicWaterRenderer?.LastSurfaceTexMs ?? 0.0,
            MaskTexMs = _dynamicWaterRenderer?.LastMaskTexMs ?? 0.0,
            ObstaclesMs = _dynamicWaterRenderer?.LastObstaclesMs ?? 0.0,
            AtmoMs = atmoMs,
            HudMs = hudMs,
            AudioMs = audioMs,
            DrawCalls = Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame),
            Primitives = Performance.GetMonitor(Performance.Monitor.RenderTotalPrimitivesInFrame),
            RenderObjects = Performance.GetMonitor(Performance.Monitor.RenderTotalObjectsInFrame),
        };
        if (_args.ContainsKey("--profile-watershed"))
        {
            Rid viewport = GetViewport().GetViewportRid();
            perfSample.ViewportGpuMs = RenderingServer.ViewportGetMeasuredRenderTimeGpu(viewport);
            perfSample.ViewportCpuMs = RenderingServer.ViewportGetMeasuredRenderTimeCpu(viewport);
        }
        if (!SkipWatershed)
            _watershedBudget.ReportFrame(perfSample.FrameMs, 1000.0 / (Engine.MaxFps > 0 ? Engine.MaxFps : 60));
        _perfTracker.Record(in perfSample);

        _liveBridge?.DrainOnMainThread(startupLoadingOnly: _watershedOverlay.IsIntroActive || _gpuInitTask != null);

        if (dueShowcasePreview != null)
            CaptureShowcasePreviewAsync(dueShowcasePreview.Path);

        if (_shotPath.Length > 0 && ++_shotFrame >= _shotFrames)
            SaveShotAndQuit();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationApplicationFocusOut || what == NotificationWMWindowFocusOut)
        {
            if (_isSnowBench)
            {
                _snowBench?.OnFocusLost();
                return;
            }
            _mouseLook.OnFocusLost();
            _waterBrushHeld = false;
            _pauseMenu.ClearDraggingAndReleaseFocus();
        }
        else if (what == NotificationWMCloseRequest)
        {
            QuitSim();
        }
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
        if (_hud != null)
            _hud.InspectorToggled -= OnInspectorToggled;

        DisposeSurfaceIceMap();
        _snowClods3D?.AttachTerrainMaterial(null);
        _streamer?.Assets?.ResetGlobalShaderUniforms();
        if (_hasGlobalRainWetness)
        {
            RenderingServer.GlobalShaderParameterSet("u_rain_wetness", 0.0f);
            _hasGlobalRainWetness = false;
        }
        if (_hasGlobalWindDirXZ)
        {
            RenderingServer.GlobalShaderParameterSet("u_wind_dir_xz", Vector2.Right);
            _hasGlobalWindDirXZ = false;
        }

        ShutdownAllBackgroundSubsystems();
        _pauseMenu.Release();
        _waterToolBadge.Release();
        _clipmapUploader.Dispose();
        _liveBridge?.Dispose();
        _recorder.Dispose();
        _snowTracks3D?.Dispose();
        _snowBench?.Dispose();
        if (_sky != null && IsInstanceValid(_sky))
            _sky.SkyMaterial = null;
        if (_worldEnv != null && IsInstanceValid(_worldEnv))
            _worldEnv.Environment = null;
        RockiesSkyClouds3D.ReleaseStaticResources();
        BrightStarCatalog.ReleaseStaticResources();
        LightningVisuals3D.ReleaseStaticResources();
    }

    private void ShutdownAllBackgroundSubsystems()
    {
        _quitting = true;
        if (_shutdownCompleted)
            return;
        _shutdownCompleted = true;

        try { _streamer?.ShutdownBackgroundWorkers(TimeSpan.FromSeconds(5.0)); }
        catch (Exception ex) { GD.PrintErr($"[Main] ShutdownAllBackgroundSubsystems TerrainStreamer3D shutdown failed: {ex.Message}"); }

        try { _world?.ShutdownAsyncWeatherWindWorker(); }
        catch (Exception ex) { GD.PushWarning($"[Main] ShutdownAllBackgroundSubsystems weather/wind worker shutdown failed: {ex.Message}"); }

        try { _world?.Terrain?.StageBCoverage?.DrainAndCancelBackgroundQueue(); }
        catch (Exception ex) { GD.PrintErr($"[Main] ShutdownAllBackgroundSubsystems StageB cancel failed: {ex.Message}"); }

        bool gpuInitClean = WaitForBackgroundTaskOnShutdown(ref _gpuInitTask, "GpuInitTask", TimeSpan.FromSeconds(5.0));
        bool seasonJumpClean = WaitForBackgroundTaskOnShutdown(ref _seasonJumpTask, "SeasonJumpTask", TimeSpan.FromSeconds(5.0));

        bool waterProjClean = DisposeGpuWatershed(canDisposeGpuWatershed: gpuInitClean && seasonJumpClean);
        if (gpuInitClean && seasonJumpClean && waterProjClean)
        {
            DisposeStageBCompute();
            _world?.Terrain?.ShutdownBackgroundWorkers();
        }

        _noteCapture?.Dispose();
    }

    private static bool WaitForBackgroundTaskOnShutdown<TTask>(ref TTask? task, string label, TimeSpan timeout)
        where TTask : Task
    {
        TTask? t = task;
        if (t == null)
            return true;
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
        return t.IsCompleted;
    }

    private void PlaceSurvivorAndCamera(float movedMeters, double deltaSeconds, bool moving)
    {
        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        double wx = px.Meters().ToDisplayDouble();
        double wz = pz.Meters().ToDisplayDouble();
        double wy = _streamer.TrySampleCellBareHeightMeters(wx, wz, out float renderedBareY)
            ? renderedBareY
            : SampleTerrainElevationNonSolvingMeters(wx, wz);

        float snowDepthMeters = SampleVisualSnowDepthMeters(wx, wz, wy, out bool submerged);
        float rawBootSinkMeters = (float)_world.CurrentSnowSupport.BootSinkageMeters.Meters().ToDisplayDouble();
        float maxSinkMeters = MathF.Max(0.0f, snowDepthMeters - 0.01f);
        float targetBootSinkMeters = submerged ? 0.0f : Math.Clamp(rawBootSinkMeters, 0.0f, maxSinkMeters);
        if (!_hasSmoothedBootSink || deltaSeconds <= 0.0)
        {
            _smoothedBootSinkMeters = targetBootSinkMeters;
            _hasSmoothedBootSink = true;
        }
        else
        {
            float alpha = 1.0f - MathF.Exp(-(float)deltaSeconds / 0.12f);
            _smoothedBootSinkMeters = Mathf.Lerp(_smoothedBootSinkMeters, targetBootSinkMeters, Math.Clamp(alpha, 0.0f, 1.0f));
        }
        float bootSinkMeters = Math.Clamp(_smoothedBootSinkMeters, 0.0f, maxSinkMeters);
        float snowStandOffsetMeters = submerged ? 0f : MathF.Max(0f, snowDepthMeters - bootSinkMeters);

        Vector3 pos = _streamer.WorldToLocal(wx, wy + snowStandOffsetMeters, wz);
        _survivor.Position = pos;
        _survivor.Rotation = new Vector3(0f, _yawRad, 0f);
        _survivor.UpdatePose(movedMeters, moving, CurrentPackKg(), _carrying,
            _world.IsSleeping, _world.IsResting, (float)deltaSeconds);

        _cameraYawRig.Position = pos;
        _cameraYawRig.Rotation = new Vector3(0f, _yawRad, 0f);
        _cameraPitchRig.Rotation = new Vector3(_pitchRad, 0f, 0f);

        _camera.Position = new Vector3(CameraShoulderRightMeters, 0.28f, CameraBackDistanceMeters);
        Vector3 desiredCamLocal = _camera.GlobalPosition;
        Vector3 torsoLocal = pos + new Vector3(0f, 1.35f, 0f);
        float waistY = MathF.Max(pos.Y + 0.55f, (float)wy + snowDepthMeters + 0.55f);
        Vector3 waistLocal = new Vector3(pos.X, MathF.Min(waistY, torsoLocal.Y - 0.15f), pos.Z);
        float boomLenMeters = torsoLocal.DistanceTo(desiredCamLocal);
        float pullT = 1.0f;
        if (boomLenMeters > 0.05f)
        {
            float minT = Math.Clamp(1.05f / boomLenMeters, 0.0f, 1.0f);
            const int lineOfSightSamples = 10;
            float prevT = 0.0f;
            float prevClearanceMeters = MathF.Max(0.05f, waistLocal.Y - ((float)wy + snowDepthMeters + 0.10f));
            for (int i = 1; i <= lineOfSightSamples; i++)
            {
                float t = (float)i / lineOfSightSamples;
                Vector3 sampleTorso = torsoLocal.Lerp(desiredCamLocal, t);
                Vector3 sampleWaist = waistLocal.Lerp(desiredCamLocal, t);
                double sampleWorldX = sampleTorso.X + _streamer.OriginXMeters;
                double sampleWorldZ = sampleTorso.Z + _streamer.OriginZMeters;
                double sampleGroundY = _streamer.TrySampleCellBareHeightMeters(sampleWorldX, sampleWorldZ, out float sampleBareY)
                    ? sampleBareY
                    : SampleTerrainElevationNonSolvingMeters(sampleWorldX, sampleWorldZ);
                float sampleSnowMeters = SampleVisualSnowDepthMeters(sampleWorldX, sampleWorldZ, sampleGroundY, out _);
                float surfY = (float)sampleGroundY + sampleSnowMeters;
                float torsoClearanceMeters = sampleTorso.Y - (surfY + 0.35f);
                float waistMarginMeters = Mathf.Lerp(0.10f, 0.32f, t);
                float waistClearanceMeters = sampleWaist.Y - (surfY + waistMarginMeters);
                float clearanceMeters = MathF.Min(torsoClearanceMeters, waistClearanceMeters);
                if (clearanceMeters < 0.0f)
                {
                    float denom = prevClearanceMeters - clearanceMeters;
                    float frac = denom > 1e-4f ? Math.Clamp(prevClearanceMeters / denom, 0.0f, 1.0f) : 0.0f;
                    float hitT = prevT + (t - prevT) * frac;
                    pullT = MathF.Max(minT, hitT * 0.95f);
                    break;
                }
                prevT = t;
                prevClearanceMeters = clearanceMeters;
            }
        }

        Vector3 camLocal = pullT < 0.999f ? torsoLocal.Lerp(desiredCamLocal, pullT) : desiredCamLocal;
        double camWorldX = camLocal.X + _streamer.OriginXMeters;
        double camWorldZ = camLocal.Z + _streamer.OriginZMeters;
        double camGroundY = _streamer.TrySampleCellBareHeightMeters(camWorldX, camWorldZ, out float camRenderedBareY)
            ? camRenderedBareY
            : SampleTerrainElevationNonSolvingMeters(camWorldX, camWorldZ);
        float camSnowMeters = SampleVisualSnowDepthMeters(camWorldX, camWorldZ, camGroundY, out _);
        float minCamY = (float)camGroundY + camSnowMeters + 0.45f;
        if (camLocal.Y < minCamY)
            camLocal = new Vector3(camLocal.X, minCamY, camLocal.Z);
        if (pullT < 0.999f || camLocal.Y > desiredCamLocal.Y + 1e-5f)
            _camera.GlobalPosition = camLocal;
    }

    private Vector3 LookForward3D() => new Vector3(-MathF.Sin(_yawRad), 0f, -MathF.Cos(_yawRad));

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
        return $"Preparing local terrain{page} · {_localTerrainWait.Elapsed.TotalSeconds:F1} s";
    }

    private float SampleNearbyStreamAudioGain()
    {
        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        float dynBoost = _turbulenceParticles != null
            ? _turbulenceParticles.ComputeNearbyAudioBoost(
                px.Meters().ToDisplayDouble(), pz.Meters().ToDisplayDouble())
            : 0.0f;

        double powerW = _world.Terrain.SampleNearbyStreamKineticPowerW(px, pz, Meter.Create(28.0)).W().ToDisplayDouble();
        const double referencePowerW = 250; // [D] field recording gain calibration
        double amplitude = Math.Sqrt(powerW / (powerW + referencePowerW));
        return Math.Clamp((float)amplitude + dynBoost, 0.0f, 1.0f);
    }

    private void NudgeAmbientTemperatureC(double deltaC)
    {
        _tempOffsetC = Math.Clamp(_tempOffsetC + deltaC, -35.0, 35.0);
        _world.WeatherTempOffsetC = TempDeltaC.DeltaC(_tempOffsetC);
        UpdateWorldEnvironment(forceSync: true);
        double airC = _world.Environment.AmbientTempC.Celsius().ToDisplayDouble();
        double airF = DisplayUnits.CelsiusToFahrenheit(airC);
        ShowNotice(DisplayUnits.Inv($"air temp: {airF:+0;-0;0} °F ({airC:+0;-0;0} °C)"));
    }

    private void ReadControls(double deltaSeconds)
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
                _mouseLook.SetLocked(false);
                _mouseLook.CancelDrag();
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
                    : FormatFeatureFallback(feat);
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
        if (JustPressed(Key.F2))
        {
            bool nextLock = !_mouseLook.IsLocked;
            _mouseLook.SetLocked(nextLock);
            if (!nextLock)
            {
                _mouseLook.CancelDrag();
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
        if (JustPressed(Key.F4))
        {
            float[] seasonDays = { 15f, 121f, 201f, 274f };
            float currentDoy = (float)_world.Weather.DayOfYear.ToDisplayDouble();
            int nextSeasonIdx = 0;
            for (int i = 0; i < seasonDays.Length; i++)
            {
                if (currentDoy < seasonDays[i] - 5f)
                {
                    nextSeasonIdx = i;
                    break;
                }
            }
            float currentHour = (float)_world.Weather.HourOfDay.Hours().ToDisplayDouble();
            ShowNotice($"updating season: {CalendarMonthNames[GodotMath.GetMonthIndexFromDayOfYear(seasonDays[nextSeasonIdx])]}...");
            StartBackgroundSeasonJump(seasonDays[nextSeasonIdx], currentHour, closeMenuOnDone: false);
            return;
        }
        if (JustPressed(Key.Bracketleft))
            NudgeAmbientTemperatureC(-5.0);
        if (JustPressed(Key.Bracketright))
            NudgeAmbientTemperatureC(5.0);

        if (JustPressed(Key.F5))
        {
            _waterTool = (DynamicWaterTool)(((int)_waterTool + 1) % 6);
            _waterBrushHeld = false;
            ShowNotice($"water tool: {FormatWaterToolName(_waterTool)}");
        }
        if (JustPressed(Key.F6))
        {
            _waterLogAngleDeg = (_waterLogAngleDeg + 15f) % 360f;
            ShowNotice($"log angle: {_waterLogAngleDeg:0}°");
        }
        if (JustPressed(Key.F7))
        {
            _waterLogUnderGapFrac = _waterLogUnderGapFrac > 0.05 ? 0.0 : 0.25;
            ShowNotice(_waterLogUnderGapFrac > 0.05
                ? "gap under log: 25% (water passes under)"
                : "gap under log: 0% (tight dam)");
        }
        if (JustPressed(Key.F8))
        {
            _dynamicWaterRenderer.DebugOverlayVisible = !_dynamicWaterRenderer.DebugOverlayVisible;
            ShowNotice(_dynamicWaterRenderer.DebugOverlayVisible
                ? "dynamic water debug overlay: on"
                : "dynamic water debug overlay: off");
        }

        if (JustPressed(Key.Equal) || JustPressed(Key.KpAdd)) ScaleTime(1);
        if (JustPressed(Key.Minus) || JustPressed(Key.KpSubtract)) ScaleTime(-1);

        // Arrow keys rotate/pitch camera smoothly even while paused.
        float turnInput = (Input.IsKeyPressed(Key.Left) ? 1f : 0f) - (Input.IsKeyPressed(Key.Right) ? 1f : 0f);
        float pitchInput = (Input.IsKeyPressed(Key.Up) ? 1f : 0f) - (Input.IsKeyPressed(Key.Down) ? 1f : 0f);
        if (turnInput != 0f || pitchInput != 0f)
        {
            float dt = (float)Math.Min(deltaSeconds, 0.1);
            _yawRad += turnInput * KeyTurnRadPerSec * dt;
            _pitchRad = Mathf.Clamp(
                _pitchRad + pitchInput * (KeyTurnRadPerSec * 0.7f) * dt,
                Mathf.DegToRad(CameraMinPitchDeg),
                Mathf.DegToRad(CameraMaxPitchDeg));
            _world.SetHeading(AngleRad.Radians(_yawRad));
        }

        // Guard all survival body mutations while paused.
        if (_paused)
            return;

        bool ctrlHeld = Input.IsKeyPressed(Key.Ctrl);

        if (JustPressed(Key.P))
        {
            _customPackKg = -1.0;
            _packIndex = (_packIndex + 1) % PackPresetsKg.Length;
            _audio.PlayCloth();
            ShowNotice(CurrentPackKg() > 0.5 ? DisplayUnits.Inv($"pack: {DisplayUnits.KgToPounds(CurrentPackKg()):0} lb") : "pack removed");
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
                salted ? MassKg.Kg(ElectrolyteSodiumKg) : MassKg.Zero));
            if (drank.Performed) _audio.PlayDrink();
            double flOz = DisplayUnits.LitersToFluidOunces(DrinkWaterL);
            ShowNotice(drank.Performed
                ? (salted ? DisplayUnits.Inv($"drank {flOz:0} fl oz electrolyte water (+500 mg sodium)") : DisplayUnits.Inv($"drank {flOz:0} fl oz water"))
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
        if (JustPressed(Key.F))
        {
            bool nowAmbient = _world.FoodFraction.Fraction().ToDisplayDouble() <= 0.05;
            _world.FoodFraction = nowAmbient ? FoodFraction.Full : FoodFraction.Fraction(0.0);
            _world.AmbientHydration = nowAmbient;
            ShowNotice(nowAmbient ? "mode: unlimited food & water" : "mode: real food & water");
        }
        if (JustPressed(Key.Space))
        {
            PerformResult jumped = _world.Body.Perform(new Jump(), new SimContext
            {
                SurfaceName = _world.SurfaceName,
                FoodFraction = _world.FoodFraction,
                Sleeping = _world.IsSleeping,
                HourOfDay = _world.HourOfDay,
            });
            if (jumped.Performed) _audio.PlayJump();
            ShowNotice(jumped.Performed ? "jumped (-5% legs reserve)" : jumped.RefusalReason);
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
            if (_cruise && _presetIndex == PacePresets.StandIndex)
                _presetIndex = PacePresets.WalkIndex;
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
            ShowNotice("resting until legs reserve reaches 60%");
            return;
        }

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

    private void ApplyClothingPreset()
    {
        var kit = ClothingPresets[_clothingIndex];
        _world.Body.SetClothing(
            ThermalInsulationClo.Clo(kit.DryClo),
            Fraction.Of(kit.Windproof),
            Fraction.Of(kit.Waterproof));
    }

    private async void BeginCaptureNoteAsync()
    {
        _mouseLook.CancelDrag();
        _waterBrushHeld = false;
        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        await _noteCapture.BeginCaptureAsync(
            this,
            () => _quitting,
            Readout(),
            px,
            pz,
            _yawRad,
            _pitchRad,
            _weather.Describe(),
            _paused,
            paused => _paused = paused,
            () => _mouseLook.SetLocked(false),
            ShowNotice,
            OnNoteDialogFinished);
    }

    private void OnNoteDialogFinished()
    {
        _keyWasDown.Clear();
        MarkPressedHotkeysAsDown();
    }

    private void OnInspectorToggled(bool isOpen)
    {
        if (isOpen)
        {
            _mouseLook.SetLocked(false);
            _mouseLook.CancelDrag();
            _waterBrushHeld = false;
        }
    }

    private double CurrentPackKg() => _customPackKg >= 0.0 ? _customPackKg : PackPresetsKg[_packIndex];
    private LoadKg CurrentCarryKg() => LoadKg.Kg(_carrying ? CarryKg : 0.0);
    private LoadKg CurrentPackLoad() => LoadKg.Kg(CurrentPackKg());
    private WorldReadout Readout() => WorldReadout.Read(_world);

    private string HudSurfaceName(WorldReadout readout)
    {
        SnowSupportSample snow = _world.CurrentSnowSupport;
        double snowDepthMeters = snow.SnowDepthMeters.Meters().ToDisplayDouble();
        if (snowDepthMeters < 0.045)
            return readout.SurfaceName;
        double sinkMeters = snow.BootSinkageMeters.Meters().ToDisplayDouble();
        if (sinkMeters >= 0.25)
            return "deep snow";
        if (snowDepthMeters >= 0.20 && sinkMeters < 0.05)
            return "crusted snow";
        return "snow";
    }

    private void UpdateHud(WorldReadout readout, bool paused, double deltaSeconds)
    {
        _hud.Update(readout, _timeScale, paused, _cruise, HudWeatherText(),
            ActiveNotice(), deltaSeconds, HudDateText(), HudSurfaceName(readout));
    }

    private string HudDateText()
    {
        (int monthIndex, int dayOfMonth) = GodotMath.GetMonthAndDayFromDayOfYear(_world.Weather.DayOfYear.ToDisplayDouble());
        double hours = _world.Weather.HourOfDay.Hours().ToDisplayDouble();
        int totalMinutes = Math.Clamp((int)Math.Floor(hours * 60.0 + 1e-6), 0, 1439);
        int hour = totalMinutes / 60;
        int minute = totalMinutes % 60;
        return string.Create(CultureInfo.InvariantCulture,
            $"{CalendarMonthNames[monthIndex]} {dayOfMonth} · {hour:00}:{minute:00}");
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
        return string.Create(CultureInfo.InvariantCulture, $"{regime} · {_world.Weather.Season}");
    }

    private static string FormatFeatureFallback(WorldFeature feat)
    {
        string label = feat.EcoGuild switch
        {
            PlantGuild.SubalpineConifer => "spruce-fir conifer",
            PlantGuild.MontanePine => "montane pine",
            PlantGuild.QuakingAspen => "quaking aspen",
            PlantGuild.RiparianShrub => "riparian shrub",
            PlantGuild.DryShrub => "upland shrub",
            PlantGuild.MeadowGrass => "meadow grass",
            _ => feat.Kind switch
            {
                FeatureKind.ConiferTree => "conifer tree",
                FeatureKind.DeciduousTree => "aspen tree",
                FeatureKind.DeadfallLog => "fallen log",
                FeatureKind.Boulder => "boulder",
                FeatureKind.RockOverhang => "rock overhang",
                FeatureKind.BrushPatch => "brush patch",
                FeatureKind.TrailCairn => "trail cairn",
                FeatureKind.AnimalSign => "animal tracks",
                FeatureKind.TreeStump => "tree stump",
                FeatureKind.FallenStick => "fallen branch",
                _ => "wilderness feature",
            },
        };
        double heightFt = DisplayUnits.MetersToFeet(feat.HeightMeters.Meters().ToDisplayDouble());
        return DisplayUnits.Inv($"{label} ({heightFt:0.0} ft)");
    }

    private double PresetSpeedMps() => PacePresets.Ordered[_presetIndex].SpeedMps.Mps().ToDisplayDouble();

    private void ShowNotice(string text)
    {
        _notice = text;
        _noticeTimerSeconds = 2.6;
    }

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
        if (_postIntroInputGuardSeconds > 0.0)
            return false;
        return now && !wasDown;
    }

    private void BuildPauseAndWaterUi()
    {
        _waterToolBadge.Build(this);
        _pauseMenu.BuildEnvControlPanel(
            this,
            EnvWeatherPresets,
            CalendarMonthNames,
            () => _world == null
                ? null
                : ((float)_world.Weather.DayOfYear.ToDisplayDouble(),
                   _world.Weather.HourOfDay.Hours().ToDisplayDouble(),
                   _world.Weather.Override),
            OnEnvApply,
            OnLodChanged,
            () => ClosePauseMenu(lockMouse: true),
            () => QuitSim());
    }

    private void OpenPauseMenu()
    {
        if (_watershedOverlay.IsIntroActive) return;
        if (!_pauseMenu.TryOpen(_seasonJumpTask != null)) return;
        _mouseLook.SetLocked(false);
        _mouseLook.CancelDrag();
        _waterBrushHeld = false;
        SyncEnvSlidersFromState();
        UpdateEnvControlPanelVisibility();
        UpdatePauseMenuStatusText();
    }

    private void ClosePauseMenu(bool lockMouse)
    {
        if (!_pauseMenu.TryClose(_seasonJumpTask != null)) return;
        UpdateEnvControlPanelVisibility();
        if (lockMouse && !_hud.InspectorOpen && !_watershedOverlay.IsGameplayMapOpen && !_noteDialogOpen)
            _mouseLook.SetLocked(true);
    }

    private void QuitSim(int exitCode = 0)
    {
        ShutdownAllBackgroundSubsystems();
        _mouseLook.SetLocked(false);
        _liveBridge?.Dispose();
        _recorder.Dispose();
        GetTree().Quit(exitCode);
    }

    private void UpdateEnvControlPanelVisibility()
    {
        _pauseMenu.UpdateVisibility(
            _watershedOverlay.IsIntroActive,
            _watershedOverlay.IsGameplayMapOpen,
            _noteDialogOpen);
    }

    private void UpdatePauseMenuStatusText()
    {
        _pauseMenu.UpdateStatusText(
            _seasonJumpTask != null,
            _seasonJumpSw != null ? _seasonJumpSw.Elapsed.TotalSeconds : 1.2,
            _seasonJumpTargetLabel);
    }

    private void ApplyAllLodSettings()
    {
        if (_streamer != null)
        {
            _streamer.SetRealTreesLodMeters(_pauseMenu.RealTreesLodMeters);
            _streamer.SetBouldersLodMeters(_pauseMenu.BouldersLodMeters);
            _streamer.SetSmallRocksLodMeters(_pauseMenu.SmallRocksLodMeters);
            _streamer.SetPlantsGrassLodMeters(_pauseMenu.PlantsGrassLodMeters);
            _streamer.SetWaterFxLodMeters(_pauseMenu.WaterFxLodMeters);
        }
        float waterFxMeters = _pauseMenu.WaterFxLodMeters;
        _turbulenceParticles?.SetWaterFxLodDistanceMeters(waterFxMeters);
        _dynamicWaterRenderer?.SetWaterFxLodDistanceMeters(waterFxMeters);
    }

    private void OnLodChanged(PauseEnvMenu.LodKind kind, float meters)
    {
        switch (kind)
        {
            case PauseEnvMenu.LodKind.RealTrees:
                _streamer?.SetRealTreesLodMeters(meters);
                break;
            case PauseEnvMenu.LodKind.Boulders:
                _streamer?.SetBouldersLodMeters(meters);
                break;
            case PauseEnvMenu.LodKind.SmallRocks:
                _streamer?.SetSmallRocksLodMeters(meters);
                break;
            case PauseEnvMenu.LodKind.PlantsGrass:
                _streamer?.SetPlantsGrassLodMeters(meters);
                break;
            case PauseEnvMenu.LodKind.WaterFx:
                _streamer?.SetWaterFxLodMeters(meters);
                _turbulenceParticles?.SetWaterFxLodDistanceMeters(meters);
                _dynamicWaterRenderer?.SetWaterFxLodDistanceMeters(meters);
                break;
        }
    }

    private void OnEnvApply(EnvApplyRequest req)
    {
        if (_seasonJumpTask != null || _world == null) return;

        if (req.MonthIndex.HasValue)
        {
            float targetDoy = GetMidMonthDoy(req.MonthIndex.Value);
            float targetHour = req.HourOfDay.HasValue
                ? (float)Math.Clamp(req.HourOfDay.Value, 0.0, 23.99)
                : (float)_world.Weather.HourOfDay.Hours().ToDisplayDouble();
            _seasonJumpApplyWeather = req.WeatherOverride.HasValue;
            if (req.WeatherOverride.HasValue)
                _seasonJumpTargetWeather = req.WeatherOverride.Value;
            StartBackgroundSeasonJump(targetDoy, targetHour, closeMenuOnDone: true);
            return;
        }

        if (req.WeatherOverride.HasValue)
        {
            _world.SetWeatherOverride(req.WeatherOverride.Value);
            ResetLightningVisualAndAudioState();
        }
        if (req.HourOfDay.HasValue)
        {
            double wrapped = Math.Clamp(req.HourOfDay.Value, 0.0, 23.99);
            _world.SetWeatherHourOfDayWithinCurrentDay(HourOfDay.Hours(wrapped));
        }
        if (req.WeatherOverride.HasValue || req.HourOfDay.HasValue)
        {
            UpdateWorldEnvironment(forceSync: true);
            UpdateAtmosphere(Readout(), 0.0, forceSyncLut: true);
        }

        _pauseMenu.ClearStagedChanges();
        SyncEnvSlidersFromState();
        _envSyncGraceFrames = 1;
        ClosePauseMenu(lockMouse: true);
        if (req.WeatherOverride.HasValue)
        {
            int idx = FindEnvWeatherPresetIndex(_world.Weather.Override);
            ShowNotice($"weather: {EnvWeatherPresets[idx].Label}");
        }
        else if (req.HourOfDay.HasValue)
        {
            ShowNotice($"time: {GodotMath.Format12HourLabel(_world.Weather.HourOfDay.Hours().ToDisplayDouble())}");
        }
    }

    private void SyncEnvSlidersFromState()
    {
        UpdateEnvControlPanelVisibility();
        _pauseMenu.SyncEnvSlidersFromState();
    }

    private void SetTimeScaleIndex(int index)
    {
        _paused = false;
        _timeScaleIndex = Math.Clamp(index, 0, TimeScales.Length - 1);
        _timeScale = TimeScales[_timeScaleIndex];
    }

    private void ScaleTime(int direction) => SetTimeScaleIndex(_timeScaleIndex + direction);
}
