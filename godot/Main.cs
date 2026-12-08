using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Godot;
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

    private static readonly WeatherKind[] WeatherCycle =
        { WeatherKind.Clear, WeatherKind.Wind, WeatherKind.Rain, WeatherKind.Snow, WeatherKind.Storm };

    private TerrainWorld _world = null!;
    private readonly SessionRecorder _recorder = new SessionRecorder();
    private readonly Dictionary<Key, bool> _keyWasDown = new Dictionary<Key, bool>();

    private TerrainStreamer3D _streamer = null!;
    private LlmWorldAuthor _llmAuthor = null!;
    private Survivor3D _survivor = null!;
    private Node3D _cameraYawRig = null!;
    private Node3D _cameraPitchRig = null!;
    private Camera3D _camera = null!;
    private DirectionalLight3D _sunLight = null!;
    private WorldEnvironment _worldEnv = null!;
    private Sky _sky = null!;
    private PanoramaSkyMaterial _panoramaSkyMat = null!;
    private ProceduralSkyMaterial _proceduralSkyMat = null!;
    private bool _hasHdriSky;
    private WeatherLayer _weatherScene = new WeatherLayer();
    private WalkHud _hud = new WalkHud();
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
    private int _clothingIndex = 1;
    private double _tempOffsetC;
    private bool _carrying;
    private bool _cruise;
    private int _weatherIndex;
    private string _notice = "";
    private double _noticeTimerSec;

    private string _shotPath = "";
    private int _shotFrames = 45;
    private int _shotFrame;
    private LiveDevBridge _liveBridge;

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
        public string ChunkText = "";
        public string SurfaceName = "";
        public double GradePct;
        public float YawDeg;
        public float PitchDeg;
        public int DayNumber;
        public string ClockTime = "";
        public string WeatherDesc = "";
    }

    private double _lastRowWorldSeconds;
    private WeatherState _weather = WeatherState.Clear;
    private float _windPhase;
    private Dictionary<string, string> _args = new Dictionary<string, string>();

    public override void _Ready()
    {
        ParseArgs();
        BuildWorld();
        BuildTerrain3D();
        BuildEnvironment3D();
        BuildSurvivorAndCamera();
        BuildWeatherOverlay();

        _hud.Layer = 10;
        AddChild(_hud);
        _hud.Initialize(GetViewport().GetVisibleRect().Size, route: null);
        AddChild(_audio);

        if (_args.TryGetValue("--scale", out string scaleText)
            && int.TryParse(scaleText, out int scaleIndex))
            ScaleTime(Math.Clamp(scaleIndex, 0, TimeScales.Length - 1) - _timeScaleIndex);
        if (_args.TryGetValue("--autowalk", out string presetText)
            && int.TryParse(presetText, out int presetIndex))
            _presetIndex = Math.Clamp(presetIndex, 0, PacePresets.Ordered.Length - 1);
        if (_args.TryGetValue("--yaw", out string yawText)
            && float.TryParse(yawText, out float yawDeg))
            _yawRad = Mathf.DegToRad(yawDeg);

        _world.SetHeading(Fraction.Of(_yawRad));
        if (!_args.ContainsKey("--shot") && !_args.ContainsKey("--live-bridge"))
            _recorder.Open();
        JumpToHour();
        _lastRowWorldSeconds = Readout().ElapsedWorldSeconds;
        _lastOdometerM = Readout().OdometerMeters;

        if (_args.TryGetValue("--shot", out string shotPath))
        {
            _shotPath = shotPath;
            if (_args.TryGetValue("--shot-frames", out string framesText)
                && int.TryParse(framesText, out int frames))
                _shotFrames = frames;
        }
        if (_args.ContainsKey("--no-llm"))
            _llmAuthor.Enabled = false;
        if (_args.ContainsKey("--stats"))
            _hud.SetInspectorOpen(true);

        UpdateWorldEnvironment();
        _streamer.UpdateStreaming(_world, LookForward3D(), _llmAuthor, _timeScale,
            _weather.Describe(), Readout().AmbientTempC, immediateBootstrap: true);
        PlaceSurvivorAndCamera(0f, 0.0, moving: false);
        UpdateAtmosphere(Readout(), 0.0);
        _hud.Update(Readout(), _timeScale, _paused, _cruise, PresetName(),
            _weather.Describe(), ActiveNotice(), 0.0, CurrentLlmStatus());

        if (_args.TryGetValue("--live-bridge", out string bridgeVal))
        {
            int port = int.TryParse(bridgeVal, out int parsedPort) && parsedPort > 1024 ? parsedPort : 19876;
            _liveBridge = new LiveDevBridge(this, port);
        }
    }

    public override void _Input(InputEvent @event)
    {
        if (_noteDialogOpen || _hud.NoteDialogOpen || _noteCaptureInProgress)
            return;

        Vector2 viewSize = GetViewport().GetVisibleRect().Size;
        float sceneRightEdge = viewSize.X - HudPanelWidthPx;

        if (@event is InputEventMouseButton mb)
        {
            bool inScene = mb.Position.X < sceneRightEdge;
            if (mb.ButtonIndex == MouseButton.Left)
            {
                if (mb.Pressed && inScene && !_hud.InspectorOpen)
                {
                    _dragLooking = true;
                    _lastMousePos = mb.Position;
                    if (!_mouseLocked)
                    {
                        SetMouseLocked(true);
                        ShowNotice("mouse look on (Esc to free cursor)");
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

            if (_mouseLocked || _dragLooking)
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
        if (_noticeTimerSec > 0.0)
        {
            _noticeTimerSec -= delta;
            if (_noticeTimerSec <= 0.0) _notice = "";
        }

        bool noteBlocking = _noteDialogOpen || _hud.NoteDialogOpen || _noteCaptureInProgress;
        if (!noteBlocking && JustPressed(Key.F9))
        {
            BeginCaptureNoteAsync();
            noteBlocking = true;
        }

        bool autowalk = _args.ContainsKey("--autowalk");
        if (!noteBlocking)
        {
            if (autowalk)
            {
                ApplyMovementVector(0f, 1f);
            }
            else
            {
                ReadControls(delta);
            }
        }

        bool simPaused = _paused || noteBlocking;
        UpdateWorldEnvironment();

        if (!simPaused)
            _world.Advance(Second.Create(Math.Min(delta, MaxFrameSec) * _timeScale));

        _llmAuthor.DrainCompleted(_world.Terrain, _world.Chunks, ShowNotice, _world.NoteEvent);
        WorldReadout readout = Readout();
        _streamer.UpdateStreaming(_world, LookForward3D(), _llmAuthor, _timeScale,
            _weather.Describe(), readout.AmbientTempC);

        float movedM = (float)Math.Max(0.0, readout.OdometerMeters - _lastOdometerM);
        _lastOdometerM = readout.OdometerMeters;
        bool moving = _world.Moves && _world.CreditedSpeedMps > SpeedMps.Zero && !simPaused;

        PlaceSurvivorAndCamera(movedM, delta, moving);
        UpdateAtmosphere(readout, simPaused ? 0.0 : delta);

        if (readout.ElapsedWorldSeconds - _lastRowWorldSeconds >= RowWorldSeconds)
        {
            _lastRowWorldSeconds = readout.ElapsedWorldSeconds;
            _recorder.Row(readout);
        }
        if (!noteBlocking && _recorder.Opened && JustPressed(Key.L))
        {
            _recorder.WriteNow(readout);
            ShowNotice("wrote session log row");
        }

        bool shownPaused = _noteCaptureInProgress ? _pausedBeforeNote : simPaused;
        _hud.Update(readout, _timeScale, shownPaused, _cruise, PresetName(),
            _weather.Describe(), ActiveNotice(), delta, CurrentLlmStatus());
        _audio.UpdateAudio(readout, _weather, _windPhase, _timeScale, simPaused, delta, SampleNearbyStreamAudioGain());

        _liveBridge?.DrainOnMainThread();

        if (_shotPath.Length > 0 && ++_shotFrame >= _shotFrames)
            SaveShotAndQuit();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationApplicationFocusOut)
        {
            SetMouseLocked(false);
            _dragLooking = false;
        }
        else if (what == NotificationWMCloseRequest)
        {
            SetMouseLocked(false);
            _liveBridge?.Dispose();
            _llmAuthor?.Dispose();
            _recorder.Dispose();
            GetTree().Quit();
        }
    }

    private void BuildWorld()
    {
        var field = new TerrainField();
        _world = new TerrainWorld(field, WorldSeconds.Seconds(0.25))
        {
            FoodFraction = FoodFraction.Fraction(0.0),
            AmbientHydration = false,
        };
        ApplyClothingPreset();

        if (_args.TryGetValue("--start-x", out string xText)
            && double.TryParse(xText, out double sx))
            _world.State.PositionXMeters = Meter.Create(sx);
        if (_args.TryGetValue("--start-z", out string zText)
            && double.TryParse(zText, out double sz))
            _world.State.PositionZMeters = Meter.Create(sz);
    }

    private void BuildEnvironment3D()
    {
        ImageTexture clearHdri = _streamer.Assets.ClearSkyHdri;
        _hasHdriSky = clearHdri != null;

        _proceduralSkyMat = new ProceduralSkyMaterial
        {
            SkyCurve = 0.28f,
            GroundCurve = 0.15f,
        };
        _panoramaSkyMat = new PanoramaSkyMaterial
        {
            Panorama = clearHdri,
            Filter = true,
        };
        _sky = new Sky
        {
            SkyMaterial = _hasHdriSky ? (Material)_panoramaSkyMat : _proceduralSkyMat,
        };

        var env = new global::Godot.Environment
        {
            BackgroundMode = global::Godot.Environment.BGMode.Sky,
            Sky = _sky,
            TonemapMode = global::Godot.Environment.ToneMapper.Aces,
            TonemapExposure = 1.05f,
            TonemapWhite = 6.0f,
            SsaoEnabled = true,
            SsaoRadius = 1.15f,
            SsaoIntensity = 2.6f,
            SsaoPower = 1.6f,
            SsaoDetail = 0.75f,
            SsaoHorizon = 0.06f,
            SsaoSharpness = 0.85f,
            SsilEnabled = true,
            SsilRadius = 4.5f,
            SsilIntensity = 0.85f,
            SsilSharpness = 0.85f,
            SsrEnabled = false,
            SsrMaxSteps = 48,
            SsrFadeIn = 0.15f,
            SsrFadeOut = 2.0f,
            SsrDepthTolerance = 0.25f,
            AmbientLightSource = global::Godot.Environment.AmbientSource.Sky,
            AmbientLightSkyContribution = 0.45f,
            FogEnabled = true,
            FogMode = global::Godot.Environment.FogModeEnum.Exponential,
            FogDensity = 0.00028f,
            FogAerialPerspective = 0.80f,
        };
        _worldEnv = new WorldEnvironment { Environment = env };
        AddChild(_worldEnv);

        _sunLight = new DirectionalLight3D
        {
            ShadowEnabled = true,
            DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel2Splits,
            DirectionalShadowMaxDistance = 115.0f,
            DirectionalShadowSplit1 = 0.22f,
            DirectionalShadowFadeStart = 0.82f,
            ShadowBias = 0.025f,
            ShadowNormalBias = 1.1f,
            ShadowBlur = 1.3f,
        };
        AddChild(_sunLight);
    }

    private void BuildTerrain3D()
    {
        _llmAuthor = new LlmWorldAuthor();
        _streamer = new TerrainStreamer3D();
        AddChild(_streamer);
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
        _camera = new Camera3D
        {
            Projection = Camera3D.ProjectionType.Perspective,
            Fov = CameraFovDeg,
            Near = 0.1f,
            Far = 6500.0f,
            Position = new Vector3(CameraShoulderRightM, 0.28f, CameraBackDistanceM),
        };
        _cameraPitchRig.AddChild(_camera);
        _camera.MakeCurrent();
    }

    private void BuildWeatherOverlay()
    {
        WeatherKind kind = WeatherKind.Clear;
        if (_args.TryGetValue("--weather", out string name))
            kind = name.ToLowerInvariant() switch
            {
                "wind" => WeatherKind.Wind,
                "rain" => WeatherKind.Rain,
                "snow" => WeatherKind.Snow,
                "storm" => WeatherKind.Storm,
                _ => WeatherKind.Clear,
            };
        _weatherIndex = Array.IndexOf(WeatherCycle, kind);
        if (_weatherIndex < 0) _weatherIndex = 0;

        float intensity = kind == WeatherKind.Clear ? 0f : 0.6f;
        if (_args.TryGetValue("--weather-intensity", out string intensityText)
            && float.TryParse(intensityText, out float parsed))
            intensity = Mathf.Clamp(parsed, 0f, 1f);
        _weather = new WeatherState(kind, intensity);
        _weatherScene.Build();

        var canvas = new CanvasLayer { Layer = 4 };
        canvas.AddChild(_weatherScene);
        AddChild(canvas);
    }

    private void PlaceSurvivorAndCamera(float movedM, double deltaSec, bool moving)
    {
        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        double wx = px.Meters().ToDisplayDouble();
        double wz = pz.Meters().ToDisplayDouble();
        double wy = _world.Terrain.ElevationAt(px, pz).Meters().ToDisplayDouble();

        Vector3 pos = _streamer.WorldToLocal(wx, wy, wz);
        _survivor.Position = pos;
        _survivor.Rotation = new Vector3(0f, _yawRad, 0f);
        _survivor.UpdatePose(movedM, moving, CurrentPackKg(), _carrying,
            _world.IsSleeping, _world.IsResting, (float)deltaSec);

        _cameraYawRig.Position = pos;
        _cameraYawRig.Rotation = new Vector3(0f, _yawRad, 0f);
        _cameraPitchRig.Rotation = new Vector3(_pitchRad, 0f, 0f);

        // Keep the behind-the-back camera above the terrain when looking up on slopes.
        _camera.Position = new Vector3(CameraShoulderRightM, 0.28f, CameraBackDistanceM);
        Vector3 camLocal = _camera.GlobalPosition;
        double camWorldX = camLocal.X + _streamer.OriginXMeters;
        double camWorldZ = camLocal.Z + _streamer.OriginZMeters;
        float minCamY = (float)_world.Terrain.ElevationAt(
            Meter.Create(camWorldX), Meter.Create(camWorldZ)).Meters().ToDisplayDouble() + 0.45f;
        if (camLocal.Y < minCamY)
            _camera.GlobalPosition = new Vector3(camLocal.X, minCamY, camLocal.Z);
    }

    private Vector3 LookForward3D() => new Vector3(-MathF.Sin(_yawRad), 0f, -MathF.Cos(_yawRad));

    private string ActiveNotice()
    {
        if (_notice.Length > 0) return _notice;
        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        var near = _world.Chunks.FindNearestFeature(px, pz, Meter.Create(10.0));
        if (near is { } found)
        {
            string kindName = LlmWorldAuthor.PrettyKind(found.Feature.Kind);
            double dist = found.DistanceMeters.Meters().ToDisplayDouble();
            return found.Feature.IsInspected
                ? $"{kindName} ({dist:0.#} m) — X to review"
                : $"{kindName} ({dist:0.#} m) — press X to inspect";
        }
        return "";
    }

    private string CurrentLlmStatus()
    {
        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        ChunkCoord coord = ChunkCoord.FromWorld(px, pz);
        _world.Chunks.TryGet(coord, out ChunkState currentChunk);
        return _llmAuthor.StatusText(currentChunk);
    }

    private void UpdateAtmosphere(WorldReadout readout, double deltaSec)
    {
        double hour = readout.HourOfDay;
        Palette.Key look = Palette.At(hour, _weather.Overcast);

        float sunElev = Palette.Elevation(hour);
        float sunAz = Palette.Azimuth(hour);
        float pitchDeg = Mathf.Clamp(sunElev * 65f, 12f, 75f);
        float yawDeg = Mathf.Lerp(-75f, 75f, sunAz);
        _sunLight.RotationDegrees = new Vector3(-pitchDeg, yawDeg, 0f);
        _sunLight.LightColor = look.Light;
        float dayEnergy = sunElev > -0.05f
            ? Mathf.Lerp(0.45f, 1.68f, Mathf.Clamp((sunElev + 0.05f) / 0.65f, 0f, 1f))
            : 0.22f;
        _sunLight.LightEnergy = dayEnergy * (1.0f - _weather.Overcast * 0.55f);

        if (_hasHdriSky)
        {
            ImageTexture targetHdri = (_weather.Overcast > 0.45f && _streamer.Assets.OvercastSkyHdri != null)
                ? _streamer.Assets.OvercastSkyHdri
                : _streamer.Assets.ClearSkyHdri;
            if (_panoramaSkyMat.Panorama != targetHdri)
                _panoramaSkyMat.Panorama = targetHdri;
            _panoramaSkyMat.EnergyMultiplier = sunElev > -0.05f
                ? Mathf.Lerp(0.35f, 1.05f, Mathf.Clamp((sunElev + 0.05f) / 0.65f, 0f, 1f)) * (1.0f - _weather.Overcast * 0.35f)
                : 0.14f;
        }
        else
        {
            _proceduralSkyMat.SkyTopColor = look.SkyTop;
            _proceduralSkyMat.SkyHorizonColor = look.SkyHorizon;
            _proceduralSkyMat.GroundHorizonColor = look.Haze;
            _proceduralSkyMat.GroundBottomColor = look.Haze.Darkened(0.45f);
        }

        var env = _worldEnv.Environment;
        Color clearBlueGreyHaze = new Color(0.50f, 0.64f, 0.82f);
        env.FogLightColor = look.Haze.Lerp(clearBlueGreyHaze, (1.0f - _weather.Overcast) * 0.62f);
        env.FogDensity = Mathf.Lerp(0.00028f, 0.0040f, _weather.Overcast);
        env.AmbientLightEnergy = sunElev > -0.05f
            ? Mathf.Lerp(0.52f, 0.72f, _weather.Overcast)
            : 0.24f;

        float snowCover = _weather.Kind == WeatherKind.Snow
            ? 0.72f
            : (_weather.Kind == WeatherKind.Storm && readout.AmbientTempC <= 1.0 ? 0.38f : 0.0f);
        _streamer.SetSnowCover(snowCover);

        // Push live sun & sky lighting uniforms to unshaded energy-conserving water shaders.
        static Vector3 ToLinearRgb(Color c) => new Vector3(
            MathF.Pow(MathF.Max(c.R, 0f), 2.2f),
            MathF.Pow(MathF.Max(c.G, 0f), 2.2f),
            MathF.Pow(MathF.Max(c.B, 0f), 2.2f));

        Vector3 waterSunDir = _sunLight.Basis.Z.Normalized();
        Vector3 waterSunColor = ToLinearRgb(_sunLight.LightColor) * (_sunLight.LightEnergy * 0.68f);
        Vector3 skyTopLin = ToLinearRgb(look.SkyTop);
        Vector3 skyMidLin = ToLinearRgb(look.SkyMid);
        Vector3 waterSkyZenith = skyTopLin * 0.72f + skyMidLin * 0.28f;
        Vector3 waterSkyHorizon = ToLinearRgb(look.SkyHorizon) * 0.78f;
        Vector3 waterFogColor = ToLinearRgb(env.FogLightColor);
        float waterFogDensity = env.FogDensity;

        ShaderMaterial lakeWaterMat = WildernessAssets.HydrologyWaterMaterial;
        if (lakeWaterMat != null)
        {
            lakeWaterMat.SetShaderParameter("u_sun_dir", waterSunDir);
            lakeWaterMat.SetShaderParameter("u_sun_color", waterSunColor);
            lakeWaterMat.SetShaderParameter("u_sky_zenith", waterSkyZenith);
            lakeWaterMat.SetShaderParameter("u_sky_horizon", waterSkyHorizon);
            lakeWaterMat.SetShaderParameter("u_fog_color", waterFogColor);
            lakeWaterMat.SetShaderParameter("u_fog_density", waterFogDensity);
        }
        ShaderMaterial streamWaterMat = WildernessAssets.HydrologyStreamMaterial;
        if (streamWaterMat != null)
        {
            streamWaterMat.SetShaderParameter("u_sun_dir", waterSunDir);
            streamWaterMat.SetShaderParameter("u_sun_color", waterSunColor);
            streamWaterMat.SetShaderParameter("u_sky_zenith", waterSkyZenith);
            streamWaterMat.SetShaderParameter("u_sky_horizon", waterSkyHorizon);
            streamWaterMat.SetShaderParameter("u_fog_color", waterFogColor);
            streamWaterMat.SetShaderParameter("u_fog_density", waterFogDensity);
        }

        _windPhase += (float)deltaSec * (1.2f + _weather.Wind * 2.2f);
        _weatherScene.Update(look, GetViewport().GetVisibleRect().Size,
            deltaSec, _weather, _windPhase);
    }

    private void ReadControls(double deltaSec)
    {
        if (JustPressed(Key.Escape))
        {
            if (_mouseLocked)
            {
                SetMouseLocked(false);
                ShowNotice("cursor free (click view to look, Esc again to quit)");
                return;
            }
            _liveBridge?.Dispose();
            _llmAuthor?.Dispose();
            _recorder.Dispose();
            GetTree().Quit();
            return;
        }
        if (JustPressed(Key.X))
        {
            (Meter px, Meter pz) = _world.ProjectedPositionMeters;
            var near = _world.Chunks.FindNearestFeature(px, pz, Meter.Create(10.0));
            if (near is { } found)
            {
                _llmAuthor.RequestInspection(_world.Terrain, _world.Chunks,
                    found.Coord, found.Feature, _weather.Describe(),
                    Readout().AmbientTempC, ShowNotice);
            }
            else
            {
                ShowNotice("nothing close enough to inspect (within 10 m)");
            }
        }
        if (JustPressed(Key.O))
        {
            if (!_llmAuthor.Available)
            {
                ShowNotice("LLM authoring unavailable (no OPENROUTER_API_KEY)");
            }
            else
            {
                _llmAuthor.Enabled = !_llmAuthor.Enabled;
                ShowNotice(_llmAuthor.Enabled
                    ? $"LLM world authoring on ({_llmAuthor.ModelName})"
                    : "LLM world authoring off (procedural only)");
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
            _packIndex = (_packIndex + 1) % PackPresetsKg.Length;
            _audio.PlayCloth();
            ShowNotice(CurrentPackKg() > 0.5 ? $"pack: {CurrentPackKg():0} kg" : "pack removed");
        }
        if (JustPressed(Key.C))
        {
            _carrying = !_carrying;
            ShowNotice(_carrying ? "picked up 20 kg water can" : "set water can down");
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
            ShowNotice(drank.Performed
                ? (salted ? $"drank {DrinkWaterL:0.0} L electrolyte water (+500 mg Na)" : $"drank {DrinkWaterL:0.0} L water")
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
        if (JustPressed(Key.K))
        {
            _weatherIndex = (_weatherIndex + 1) % WeatherCycle.Length;
            WeatherKind kind = WeatherCycle[_weatherIndex];
            _weather = new WeatherState(kind, kind == WeatherKind.Clear ? 0f : 0.65f);
            ShowNotice($"weather: {_weather.Describe()}");
        }
        if (JustPressed(Key.Bracketleft))
        {
            _tempOffsetC = Math.Clamp(_tempOffsetC - 5.0, -35.0, 35.0);
            UpdateWorldEnvironment();
            ShowNotice($"air temp: {_world.Environment.AmbientTempC.Celsius().ToDisplayDouble():+0;-0;0} °C");
        }
        if (JustPressed(Key.Bracketright))
        {
            _tempOffsetC = Math.Clamp(_tempOffsetC + 5.0, -35.0, 35.0);
            UpdateWorldEnvironment();
            ShowNotice($"air temp: {_world.Environment.AmbientTempC.Celsius().ToDisplayDouble():+0;-0;0} °C");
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

        if (JustPressed(Key.Key1)) _presetIndex = 0;
        if (JustPressed(Key.Key2)) _presetIndex = 1;
        if (JustPressed(Key.Key3)) _presetIndex = 2;
        if (JustPressed(Key.Key4)) _presetIndex = 3;
        if (JustPressed(Key.Key5)) _presetIndex = 4;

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

        // WASD relative to facing yaw
        float forward = (Input.IsKeyPressed(Key.W) ? 1f : 0f) - (Input.IsKeyPressed(Key.S) ? 1f : 0f);
        float strafe = (Input.IsKeyPressed(Key.D) ? 1f : 0f) - (Input.IsKeyPressed(Key.A) ? 1f : 0f);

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

    private void UpdateWorldEnvironment()
    {
        double hour = _world.HourOfDay.Hours().ToDisplayDouble();
        double diurnalC = 4.0 * Math.Cos(2.0 * Math.PI * (hour - 15.0) / 24.0);
        double sunElev = Math.Max(0.0, Math.Sin(Math.PI * (hour - 6.0) / 12.0));

        (double baseTempC, double windMps, double rh, double precip, double cloudCut) =
            _weather.Kind switch
            {
                WeatherKind.Wind => (12.0, 9.0, 0.45, 0.0, 0.35),
                WeatherKind.Rain => (9.0, 5.0, 0.90, 0.70, 0.85),
                WeatherKind.Snow => (-5.0, 6.0, 0.80, 0.50, 0.85),
                WeatherKind.Storm => (-10.0, 14.0, 0.92, 0.90, 0.95),
                _ => (18.0, 1.0, 0.48, 0.0, 0.0),
            };

        double solarW = 620.0 * sunElev * (1.0 - cloudCut);
        _world.Environment = new EnvironmentState
        {
            AmbientTempC = TempC.C(baseTempC + diurnalC + _tempOffsetC),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(windMps)),
            RelativeHumidityFrac = Fraction.Of(rh),
            SolarRadiationWPerM2 = Fraction.Of(solarW),
            PrecipitationFrac = Fraction.Of(precip),
        };
    }

    private void JumpToHour()
    {
        if (!_args.TryGetValue("--hour", out string hourText)
            || !double.TryParse(hourText, out double hour)) return;
        double nowHours = _world.HourOfDay.Hours().ToDisplayDouble();
        double remainingSec = ((hour - nowHours) % 24.0 + 24.0) % 24.0 * 3600.0;
        while (remainingSec > 0.5)
        {
            double chunkSec = Math.Min(remainingSec, 300.0);
            _world.Advance(Second.Create(chunkSec));
            remainingSec -= chunkSec;
        }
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

    internal WildernessAssets BridgeAssets => _streamer.Assets;
    internal TerrainStreamer3D.PlacementTuning BridgeGetTuning() => _streamer.Tuning;
    internal Vector3 BridgeLookForward() => LookForward3D();
    internal Vector3 BridgeWorldToLocal(double wx, double wy, double wz) => _streamer.WorldToLocal(wx, wy, wz);

    internal float BridgeSampleTerrainY(double wx, double wz)
        => (float)_world.Terrain.ElevationAt(Meter.Create(wx), Meter.Create(wz)).Meters().ToDisplayDouble();

    private float SampleNearbyStreamAudioGain()
    {
        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        NearestStreamSample nearest = _world.Terrain.Hydrology.FindNearestStream(px, pz, Meter.Create(28.0));
        if (!nearest.Found)
            return 0.0f;

        double distM = Math.Max(0.0, nearest.DistanceMeters.Meters().ToDisplayDouble());
        double halfWidthM = 0.5 * Math.Max(0.0, nearest.ChannelWidthMeters.Meters().ToDisplayDouble());
        double bankDistM = Math.Max(0.0, distM - halfWidthM);
        double q = Math.Max(0.0, nearest.DischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble());
        double speed = Math.Max(0.0, nearest.CurrentSpeedMps.Mps().ToDisplayDouble());
        double fr = Math.Max(0.0, nearest.FroudeNumber.Number().ToDisplayDouble());

        double reachM = 6.5 + 3.5 * Math.Min(Math.Sqrt(q), 2.5);
        float distAtten = (float)(1.0 / (1.0 + (bankDistM * bankDistM) / (reachM * reachM)));
        float edgeFade = (float)Math.Clamp(1.0 - Math.Max(0.0, (distM - 22.0) / 6.0), 0.0, 1.0);
        float power = (float)Math.Clamp(0.18 + 0.34 * Math.Sqrt(q) + 0.20 * speed + 0.30 * fr, 0.14, 1.0);
        return Math.Clamp(power * distAtten * edgeFade, 0.0f, 1.0f);
    }

    internal void BridgeGetPlayerWorldXZ(out double wx, out double wz)
    {
        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        wx = px.Meters().ToDisplayDouble();
        wz = pz.Meters().ToDisplayDouble();
    }

    internal object BridgeGetStatus(int stagedPropCount)
    {
        WorldReadout r = Readout();
        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        return new
        {
            ok = true,
            x = px.Meters().ToDisplayDouble(),
            z = pz.Meters().ToDisplayDouble(),
            elevation_m = r.ElevationMeters,
            surface = r.SurfaceName,
            grade_pct = r.ActualGradePct,
            yaw_deg = Mathf.RadToDeg(_yawRad),
            pitch_deg = Mathf.RadToDeg(_pitchRad),
            hour = _world.HourOfDay.Hours().ToDisplayDouble(),
            fps = Engine.GetFramesPerSecond(),
            loaded_chunks = _streamer.LoadedChunkCount,
            staged_props = stagedPropCount,
            avatar_visible = _survivor.Visible,
            hud_visible = _hud.Visible,
            water_kind = _world.Terrain.WaterAt(px, pz).Kind.ToString(),
            water_depth_m = _world.Terrain.WaterAt(px, pz).WaterDepthMeters.Meters().ToDisplayDouble(),
            water_discharge_m3s = _world.Terrain.WaterAt(px, pz).DischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble(),
            shader_targets = new[] { "terrain", "water", "hydrology_water", "hydrology_stream", "wet_river_rock", "ground_seam_back", "ground_seam_double" },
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
        if (hasHideAvatar) _survivor.Visible = !hideAvatar;
        if (hasHideHud) _hud.Visible = !hideHud;
    }

    internal void BridgeSetHour(double targetHour)
    {
        double nowHours = _world.HourOfDay.Hours().ToDisplayDouble();
        double remainingSec = ((targetHour - nowHours) % 24.0 + 24.0) % 24.0 * 3600.0;
        while (remainingSec > 0.5)
        {
            double chunkSec = Math.Min(remainingSec, 300.0);
            _world.Advance(Second.Create(chunkSec));
            remainingSec -= chunkSec;
        }
        UpdateWorldEnvironment();
        UpdateAtmosphere(Readout(), 0.0);
    }

    internal void BridgeTeleport(
        bool hasX, double x, bool hasZ, double z,
        bool hasYaw, float yawDeg, bool hasPitch, float pitchDeg, bool rebuildAll)
    {
        if (hasX) _world.State.PositionXMeters = Meter.Create(x);
        if (hasZ) _world.State.PositionZMeters = Meter.Create(z);
        if (hasYaw)
        {
            _yawRad = Mathf.DegToRad(yawDeg);
            _world.SetHeading(Fraction.Of(_yawRad));
        }
        if (hasPitch)
            _pitchRad = Mathf.Clamp(Mathf.DegToRad(pitchDeg), Mathf.DegToRad(CameraMinPitchDeg), Mathf.DegToRad(CameraMaxPitchDeg));

        WorldReadout r = Readout();
        if (rebuildAll)
            _streamer.RebuildLoadedChunks(_world, LookForward3D(), _llmAuthor, _timeScale, _weather.Describe(), r.AmbientTempC, radiusChunks: 0, includeFar: true);
        else
            _streamer.UpdateStreaming(_world, LookForward3D(), _llmAuthor, _timeScale, _weather.Describe(), r.AmbientTempC, immediateBootstrap: true);
        PlaceSurvivorAndCamera(0f, 0.0, moving: false);
        UpdateAtmosphere(r, 0.0);
        _hud.Update(r, _timeScale, _paused, _cruise, PresetName(), _weather.Describe(), ActiveNotice(), 0.0, CurrentLlmStatus());
    }

    internal int BridgeRebuildChunks(int radiusChunks, bool includeFar)
    {
        WorldReadout r = Readout();
        return _streamer.RebuildLoadedChunks(_world, LookForward3D(), _llmAuthor, _timeScale,
            _weather.Describe(), r.AmbientTempC, radiusChunks, includeFar);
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
        _liveBridge?.Dispose();
        _llmAuthor?.Dispose();
        _recorder.Dispose();
        GetTree().Quit();
    }

    private async void BeginCaptureNoteAsync()
    {
        _noteCaptureInProgress = true;
        _pausedBeforeNote = _paused;
        _dragLooking = false;

        WorldReadout readout = Readout();
        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        ChunkCoord chunk = ChunkCoord.FromWorld(px, pz);
        DateTime now = DateTime.Now;
        var snap = new NoteSnapshot
        {
            TimestampHeading = now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            ShotName = $"shot_{now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)}.jpg",
            XMeters = readout.PositionXMeters,
            ZMeters = readout.PositionZMeters,
            ElevationMeters = readout.ElevationMeters,
            ChunkText = $"({chunk.ChunkX}, {chunk.ChunkZ})",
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

        string contextSummary = string.Create(CultureInfo.InvariantCulture,
            $"({snap.XMeters:0.0}, {snap.ZMeters:0.0}) m · {snap.ElevationMeters:0.0} m elev · {snap.SurfaceName} · yaw {snap.YawDeg:0.0}° · {snap.ShotName}");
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
                $"- **Location:** `({snap.XMeters:0.0}, {snap.ZMeters:0.0}) m`, `{snap.ElevationMeters:0.0} m` elev, chunk `{snap.ChunkText}`, surface `{snap.SurfaceName}`, grade `{snap.GradePct:+0.0;-0.0;0.0}%`"));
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
        _hud.CloseNoteDialog();
    }

    private double CurrentPackKg() => PackPresetsKg[_packIndex];
    private LoadKg CurrentCarryKg() => LoadKg.From(Kilogram.Create(_carrying ? CarryKg : 0.0));
    private LoadKg CurrentPackLoad() => LoadKg.From(Kilogram.Create(CurrentPackKg()));
    private WorldReadout Readout() => WorldReadout.Read(_world, CurrentCarryKg(), CurrentPackLoad());
    private double PresetSpeedMps() => PacePresets.Ordered[_presetIndex].SpeedMps;
    private string PresetName() => PacePresets.Ordered[_presetIndex].Name;

    private void ShowNotice(string text)
    {
        _notice = text;
        _noticeTimerSec = 2.6;
    }

    private bool JustPressed(Key key)
    {
        bool now = Input.IsKeyPressed(key);
        _keyWasDown.TryGetValue(key, out bool wasDown);
        _keyWasDown[key] = now;
        return now && !wasDown;
    }

    private void ScaleTime(int direction)
    {
        _paused = false;
        _timeScaleIndex = Math.Clamp(_timeScaleIndex + direction, 0, TimeScales.Length - 1);
        _timeScale = TimeScales[_timeScaleIndex];
    }
}
