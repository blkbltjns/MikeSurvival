using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using DynamicWater.Sim;
using Godot;

namespace DynamicWaterSandbox;

/// <summary>
/// Standalone Godot 4.7 Forward+ sandbox driving <see cref="SparseShallowWaterSim"/>:
/// - Smooth terrain mesh synced live to <see cref="SparseShallowWaterSim.BedRevision"/>
/// - Unified heightfield water mesh + Forward+ refractive shader + whitewater turbulence foam
/// - Real 3D ballistic turbulence spray &amp; boulder-boil mist particles (<see cref="TurbulenceParticles3D"/>)
/// - Placed log bark cylinders &amp; granite boulder domes matching exact solver geometry
/// - Free-fly camera, interactive tools, block/emitter debug overlay, and <c>--live-bridge</c> HTTP server
/// </summary>
public sealed partial class DynamicWaterSandboxMain : Node3D
{
    private const int GridCellsX = 256;
    private const int GridCellsZ = 192;
    private const double CellSizeMeters = 0.25;
    private const double DomainWidthMeters = GridCellsX * CellSizeMeters;
    private const double DomainDepthMeters = GridCellsZ * CellSizeMeters;

    private enum ToolMode
    {
        DropLog = 1,
        DropBoulder = 2,
        DigBed = 3,
        RaiseBerm = 4,
        RemoveObstacle = 5
    }

    private enum SandboxMode
    {
        RockiesWatershed = 0,
        PreCarvedCreek = 1,
        MacroChunkDiscovery = 2
    }

    private static readonly double[] MorfacPresets = { 0.0, 1.0, 50.0, 200.0, 1000.0 };
    private static readonly double[] TimeScalePresets = { 1.0, 60.0, 600.0, 3600.0, 21600.0 };
    private static readonly (string Name, double DayOfYear, double HourOfDay)[] SeasonPresets =
    {
        ("Winter", 15.0, 10.0),
        ("Spring", 121.0, 7.0),
        ("Summer", 201.0, 12.0),
        ("Autumn", 274.0, 10.0)
    };

    private SparseShallowWaterSim _sim = null!;
    private RockiesGeologyField? _geology;
    private RockiesAnnualWeather? _annualWeather;
    private MacroWatershedStreamer? _macroStreamer;
    private MacroGroundTruthResult? _macroGroundTruth;
    private bool _macroShowGroundTruthOverlay;
    private double _macroLastGroundTruthErrorFrac;
    private int _macroRevision;
    private int _syncedMacroRevision = -1;
    private Camera3D _camera = null!;
    private DirectionalLight3D _sunLight = null!;
    private ProceduralSkyMaterial _skyMat = null!;
    private Godot.Environment _worldEnv = null!;
    private MeshInstance3D _terrainMeshInst = null!;
    private MeshInstance3D _waterMeshInst = null!;
    private Node3D _obstaclesRoot = null!;
    private TurbulenceParticles3D _particles = null!;
    private MeshInstance3D _debugMeshInst = null!;
    private Label _hudLabel = null!;
    private LiveBridgeServer? _bridge;

    private ShaderMaterial _terrainMat = null!;
    private ShaderMaterial _waterMat = null!;
    private StandardMaterial3D _logMat = null!;
    private StandardMaterial3D _boulderMat = null!;
    private StandardMaterial3D _debugMat = null!;

    private readonly float[] _bedFieldMeters = new float[GridCellsX * GridCellsZ];
    private readonly float[] _depthFieldMeters = new float[GridCellsX * GridCellsZ];
    private readonly float[] _velXFieldMps = new float[GridCellsX * GridCellsZ];
    private readonly float[] _velZFieldMps = new float[GridCellsX * GridCellsZ];
    private readonly float[] _turbFieldFrac = new float[GridCellsX * GridCellsZ];

    private readonly float[] _snowFieldMeters = new float[GridCellsX * GridCellsZ];
    private readonly float[] _soilFieldMeters = new float[GridCellsX * GridCellsZ];
    private readonly float[] _armorFieldFrac = new float[GridCellsX * GridCellsZ];
    private readonly float[] _depositFieldMeters = new float[GridCellsX * GridCellsZ];
    private readonly float[] _wetnessFieldFrac = new float[GridCellsX * GridCellsZ];
    private readonly float[] _rockStrengthFieldMpa = new float[GridCellsX * GridCellsZ];
    private readonly float[] _fractureFieldFrac = new float[GridCellsX * GridCellsZ];

    private readonly float[] _flowRgbaBuffer = new float[GridCellsX * GridCellsZ * 4];
    private readonly byte[] _flowByteBuffer = new byte[GridCellsX * GridCellsZ * 4 * sizeof(float)];
    private Image _flowImage = null!;
    private ImageTexture _flowTexture = null!;

    private readonly float[] _groundRgbaBuffer = new float[GridCellsX * GridCellsZ * 4];
    private readonly byte[] _groundByteBuffer = new byte[GridCellsX * GridCellsZ * 4 * sizeof(float)];
    private Image _groundImage = null!;
    private ImageTexture _groundTexture = null!;

    private readonly float[] _lithologyRgbaBuffer = new float[GridCellsX * GridCellsZ * 4];
    private readonly byte[] _lithologyByteBuffer = new byte[GridCellsX * GridCellsZ * 4 * sizeof(float)];
    private Image _lithologyImage = null!;
    private ImageTexture _lithologyTexture = null!;

    private ArrayMesh _terrainMesh = null!;
    private ArrayMesh _waterMesh = null!;
    private readonly Vector3[] _terrainVerts = new Vector3[GridCellsX * GridCellsZ];
    private readonly Vector3[] _terrainNormals = new Vector3[GridCellsX * GridCellsZ];
    private readonly Vector2[] _terrainUvs = new Vector2[GridCellsX * GridCellsZ];
    private readonly Vector3[] _waterVerts = new Vector3[GridCellsX * GridCellsZ];
    private readonly Vector3[] _waterNormals = new Vector3[GridCellsX * GridCellsZ];
    private readonly Vector2[] _waterUvs = new Vector2[GridCellsX * GridCellsZ];
    private readonly int[] _gridIndices = new int[(GridCellsX - 1) * (GridCellsZ - 1) * 6];

    private readonly List<TurbulenceEmitter> _debugEmitters = new(512);
    private readonly List<(double MinX, double MinZ, double Span, bool IsAwake, int WetCells)> _debugBlocks = new(32);

    private int _syncedBedRevision = -1;
    private int _syncedObstacleRevision = -1;
    private int _syncedLogCount = -1;
    private int _syncedBoulderCount = -1;

    private SandboxMode _mode = SandboxMode.RockiesWatershed;
    private int _morfacIndex = 3; // 200x default
    private int _timeScaleIndex = 2; // 600x default
    private int _seasonIndex = 1; // Spring (May 1) default
    private AnnualWeatherOverride _weatherOverride = AnnualWeatherOverride.Auto;

    private ToolMode _currentTool = ToolMode.DropLog;
    private float _logAngleRadians;
    private double _logUnderGapFrac;
    private double _inflowDischargeM3PerSec = 0.65;
    private bool _paused;
    private bool _showDebugOverlay;
    private float _visualTimeSeconds;

    private float _camYawRadians;
    private float _camPitchRadians;
    private bool _rightMouseHeld;
    private bool _leftMouseHeld;
    private float _brushCooldownSeconds;

    public override void _Ready()
    {
        SetupLightingAndSky();
        SetupCamera();
        SetupMaterials();
        BuildBaseMeshes();
        SetupObstaclesAndDebugNodes();
        SetupHud();

        ResetValley();
        ResetCameraForMode();
        ParseCommandLineArgs();
    }

    public override void _ExitTree()
    {
        _bridge?.Dispose();
        _bridge = null;
    }

    public override void _Process(double delta)
    {
        _bridge?.Poll();

        float dt = Math.Clamp((float)delta, 0.0005f, 0.05f);
        UpdateCameraInput(dt);
        HandleContinuousMouseBrush(dt);

        if (!_paused)
        {
            _visualTimeSeconds += dt;
            if (_mode != SandboxMode.MacroChunkDiscovery)
            {
                _sim.Step(dt);
                _particles.UpdateParticles(_sim, dt);
            }
        }

        if (_mode == SandboxMode.MacroChunkDiscovery)
            SyncMacroToVisuals();
        else
            SyncSimulationToVisuals();
        UpdateHudText();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton mb)
        {
            if (mb.ButtonIndex == MouseButton.Right)
            {
                _rightMouseHeld = mb.Pressed;
                Input.MouseMode = mb.Pressed ? Input.MouseModeEnum.Captured : Input.MouseModeEnum.Visible;
            }
            else if (mb.ButtonIndex == MouseButton.Left)
            {
                _leftMouseHeld = mb.Pressed;
                if (mb.Pressed)
                {
                    ApplyToolAtCursor(singleClick: true);
                    _brushCooldownSeconds = 0.08f;
                }
            }
        }
        else if (@event is InputEventMouseMotion mm && _rightMouseHeld)
        {
            _camYawRadians -= mm.Relative.X * 0.0028f;
            _camPitchRadians = Math.Clamp(_camPitchRadians - mm.Relative.Y * 0.0028f, -1.42f, 1.42f);
            ApplyCameraOrientation();
        }
        else if (@event is InputEventKey key && key.Pressed && !key.Echo)
        {
            switch (key.Keycode)
            {
                case Key.Key1: _currentTool = ToolMode.DropLog; break;
                case Key.Key2: _currentTool = ToolMode.DropBoulder; break;
                case Key.Key3: _currentTool = ToolMode.DigBed; break;
                case Key.Key4: _currentTool = ToolMode.RaiseBerm; break;
                case Key.Key5: _currentTool = ToolMode.RemoveObstacle; break;
                case Key.R: _logAngleRadians += MathF.PI / 8.0f; break;
                case Key.G:
                    if (_mode == SandboxMode.MacroChunkDiscovery)
                    {
                        _macroShowGroundTruthOverlay = !_macroShowGroundTruthOverlay;
                        RebuildMacroDebugOverlay();
                    }
                    else
                    {
                        _logUnderGapFrac = _logUnderGapFrac > 0.01 ? 0.0 : 0.35;
                    }
                    break;
                case Key.M:
                    _mode = (SandboxMode)(((int)_mode + 1) % 3);
                    ResetValley();
                    if (_mode == SandboxMode.MacroChunkDiscovery)
                        DiscoverMacroCell(13, 4);
                    ResetCameraForMode();
                    break;
                case Key.C:
                    _morfacIndex = (_morfacIndex + 1) % MorfacPresets.Length;
                    ApplyWatershedSpeedSettings();
                    break;
                case Key.T:
                    _timeScaleIndex = (_timeScaleIndex + 1) % TimeScalePresets.Length;
                    ApplyWatershedSpeedSettings();
                    break;
                case Key.W when !_rightMouseHeld:
                    _weatherOverride = (AnnualWeatherOverride)(((int)_weatherOverride + 1) % 6);
                    if (_annualWeather != null)
                        _annualWeather.Override = _weatherOverride;
                    break;
                case Key.N:
                    _seasonIndex = (_seasonIndex + 1) % SeasonPresets.Length;
                    if (_mode == SandboxMode.RockiesWatershed && _annualWeather != null)
                    {
                        var (_, doy, hour) = SeasonPresets[_seasonIndex];
                        _annualWeather.Reset(doy, hour);
                        _sim.WakeAllBlocks();
                    }
                    break;
                case Key.Bracketleft:
                    _inflowDischargeM3PerSec = Math.Max(0.0, Math.Round(_inflowDischargeM3PerSec - 0.10, 2));
                    _sim.SetPrimaryInflowDischarge(_inflowDischargeM3PerSec);
                    break;
                case Key.Bracketright:
                    _inflowDischargeM3PerSec = Math.Min(2.50, Math.Round(_inflowDischargeM3PerSec + 0.10, 2));
                    _sim.SetPrimaryInflowDischarge(_inflowDischargeM3PerSec);
                    break;
                case Key.P: _paused = !_paused; break;
                case Key.V:
                    _showDebugOverlay = !_showDebugOverlay;
                    _debugMeshInst.Visible = _showDebugOverlay;
                    break;
                case Key.Space: ResetValley(); break;
                case Key.Escape:
                    if (_rightMouseHeld)
                    {
                        _rightMouseHeld = false;
                        Input.MouseMode = Input.MouseModeEnum.Visible;
                    }
                    break;
            }
        }
    }

    public string BuildStatusJson()
    {
        if (_mode == SandboxMode.MacroChunkDiscovery && _macroStreamer != null)
        {
            MacroStreamerStats ms = _macroStreamer.LastStats;
            var macroPayload = new
            {
                fps = Math.Round(Engine.GetFramesPerSecond(), 1),
                mode = "MacroChunkDiscovery",
                totalMacroCells = ms.TotalMacroCells,
                carvedCells = ms.HydrologyCarvedCells,
                topoOnlyCells = ms.TopographyModeledCells,
                undiscoveredCells = ms.UndiscoveredCells,
                targetDischargeM3ps = Math.Round(ms.LastTargetDischargeM3PerSec, 4),
                groundTruthErrorFrac = Math.Round(_macroLastGroundTruthErrorFrac, 6),
                lastDiscoveryMs = Math.Round(ms.LastDiscoveryMs, 3),
                detachedPeaksCaptured = ms.DetachedPeaksCapturedCount,
                activeLakeSpillways = ms.ActiveLakeSpillwaysCount
            };
            return JsonSerializer.Serialize(macroPayload);
        }

        SimStats stats = _sim.LastStats;
        int sleepingBlocks = Math.Max(0, stats.AllocatedBlocks - stats.AwakeBlocks);
        var payload = new
        {
            fps = Math.Round(Engine.GetFramesPerSecond(), 1),
            simTimeSec = Math.Round(stats.SimTimeSeconds, 3),
            activeBlocks = stats.AwakeBlocks,
            sleepingBlocks,
            activeParticles = _particles.ActiveParticleCount,
            emitterCount = _particles.LastEmitterCount,
            inflowM3ps = Math.Round(_inflowDischargeM3PerSec, 3),
            lastStepMs = Math.Round(stats.LastStepMs, 3),
            wetCells = stats.WetCellCount,
            obstacleCounts = new
            {
                logs = _sim.Logs.Count,
                boulders = _sim.Boulders.Count,
                exhumedBoulders = _sim.ExhumedBoulderCount
            }
        };
        return JsonSerializer.Serialize(payload);
    }

    public string ExecuteBridgeAction(JsonElement root)
    {
        string action = root.TryGetProperty("action", out JsonElement aEl) ? aEl.GetString() ?? "" : "";
        switch (action)
        {
            case "camera":
                if (root.TryGetProperty("pos", out JsonElement posEl) && posEl.GetArrayLength() == 3)
                {
                    _camera.GlobalPosition = new Vector3(
                        posEl[0].GetSingle(), posEl[1].GetSingle(), posEl[2].GetSingle());
                }
                if (root.TryGetProperty("lookAt", out JsonElement lookEl) && lookEl.GetArrayLength() == 3)
                {
                    var target = new Vector3(
                        lookEl[0].GetSingle(), lookEl[1].GetSingle(), lookEl[2].GetSingle());
                    _camera.LookAt(target, Vector3.Up);
                    Vector3 rot = _camera.Rotation;
                    _camPitchRadians = rot.X;
                    _camYawRadians = rot.Y;
                }
                break;

            case "drop_log":
            {
                double x0 = GetDoubleOrDefault(root, "x0", 30.0);
                double zCenter = TestValleyTerrain.ChannelCenterZ(x0);
                double z0 = GetDoubleOrDefault(root, "z0", zCenter - 1.35);
                double x1 = GetDoubleOrDefault(root, "x1", x0);
                double z1 = GetDoubleOrDefault(root, "z1", zCenter + 1.35);
                double radius = GetDoubleOrDefault(root, "radius", 0.32);
                double underGap = GetDoubleOrDefault(root, "underGap", 0.0);
                _sim.AddLog(x0, z0, x1, z1, radius, underGap);
                break;
            }

            case "drop_boulder":
            {
                double x = GetDoubleOrDefault(root, "x", 20.0);
                double z = GetDoubleOrDefault(root, "z", TestValleyTerrain.ChannelCenterZ(x));
                double radius = GetDoubleOrDefault(root, "radius", 0.90);
                double height = GetDoubleOrDefault(root, "height", 0.30);
                _sim.AddBoulder(x, z, radius, height);
                break;
            }

            case "dig_trench":
            {
                double x0 = GetDoubleOrDefault(root, "x0", 28.5);
                double z0 = GetDoubleOrDefault(root, "z0", TestValleyTerrain.ChannelCenterZ(x0));
                double x1 = GetDoubleOrDefault(root, "x1", 34.5);
                double z1 = GetDoubleOrDefault(root, "z1", 15.0);
                double radius = GetDoubleOrDefault(root, "radius", 1.35);
                double depth = GetDoubleOrDefault(root, "depth", 0.85);
                double len = Math.Sqrt((x1 - x0) * (x1 - x0) + (z1 - z0) * (z1 - z0));
                // Fine 0.14 m brush spacing eliminates circular stamp scallops along angled cuts.
                double stepDist = 0.14;
                int steps = Math.Max(12, (int)Math.Ceiling(len / stepDist));
                double actualSpacing = len / steps;
                // Smoothstep integral along a line is ~0.914 * R / spacing for overlapping stamps.
                double overlapFactor = Math.Max(1.0, (0.914 * radius) / Math.Max(0.05, actualSpacing));
                double perStampDelta = -Math.Abs(depth) / overlapFactor;
                for (int i = 0; i <= steps; i++)
                {
                    double f = i / (double)steps;
                    _sim.ModifyBed(x0 + (x1 - x0) * f, z0 + (z1 - z0) * f, radius, perStampDelta);
                }
                break;
            }

            case "set_inflow":
                _inflowDischargeM3PerSec = Math.Clamp(GetDoubleOrDefault(root, "discharge", _inflowDischargeM3PerSec), 0.0, 2.5);
                _sim.SetPrimaryInflowDischarge(_inflowDischargeM3PerSec);
                break;

            case "step_seconds":
            {
                double seconds = Math.Clamp(GetDoubleOrDefault(root, "seconds", 1.0), 0.0, 60.0);
                int steps = (int)Math.Ceiling(seconds / 0.05);
                for (int i = 0; i < steps; i++)
                {
                    _sim.Step(0.05);
                    _particles.UpdateParticles(_sim, 0.05f);
                    _visualTimeSeconds += 0.05f;
                }
                break;
            }

            case "reset":
                ResetValley();
                break;

            case "mode_macro":
                _mode = SandboxMode.MacroChunkDiscovery;
                ResetValley();
                DiscoverMacroCell(
                    (int)GetDoubleOrDefault(root, "cellX", 13.0),
                    (int)GetDoubleOrDefault(root, "cellZ", 4.0));
                ResetCameraForMode();
                break;

            case "discover_cell":
                if (_mode != SandboxMode.MacroChunkDiscovery)
                {
                    _mode = SandboxMode.MacroChunkDiscovery;
                    ResetValley();
                    ResetCameraForMode();
                }
                DiscoverMacroCell(
                    (int)GetDoubleOrDefault(root, "cellX", 13.0),
                    (int)GetDoubleOrDefault(root, "cellZ", 4.0));
                break;

            case "toggle_ground_truth":
                _macroShowGroundTruthOverlay = !_macroShowGroundTruthOverlay;
                if (_mode == SandboxMode.MacroChunkDiscovery)
                    RebuildMacroDebugOverlay();
                break;

            case "toggle_debug":
                if (root.TryGetProperty("enabled", out JsonElement enEl))
                    _showDebugOverlay = enEl.GetBoolean();
                else
                    _showDebugOverlay = !_showDebugOverlay;
                _debugMeshInst.Visible = _showDebugOverlay;
                break;

            default:
                return JsonSerializer.Serialize(new { ok = false, error = $"unknown action '{action}'" });
        }

        if (_mode == SandboxMode.MacroChunkDiscovery)
            SyncMacroToVisuals();
        else
            SyncSimulationToVisuals();
        return $"{{\"ok\":true,\"status\":{BuildStatusJson()}}}";
    }

    private void ResetValley()
    {
        _particles.ClearAll();
        _syncedBedRevision = -1;
        _syncedObstacleRevision = -1;
        _syncedLogCount = -1;
        _syncedBoulderCount = -1;
        _syncedMacroRevision = -1;

        if (_mode == SandboxMode.MacroChunkDiscovery)
        {
            _geology = null;
            _annualWeather = null;
            _macroStreamer ??= new MacroWatershedStreamer(seed: 20260418);
            _macroStreamer.Reset();
            _macroGroundTruth ??= _macroStreamer.SolveFullMapGroundTruth();
            _macroLastGroundTruthErrorFrac = 0.0;
            _macroRevision++;

            foreach (Node child in _obstaclesRoot.GetChildren())
                child.QueueFree();

            _terrainMat.SetShaderParameter("watershed_mode", 2.0f);
            _waterMat.SetShaderParameter("macro_mode", 1.0f);
            _debugMeshInst.Visible = true;
            SyncMacroToVisuals();
            return;
        }

        _waterMat.SetShaderParameter("macro_mode", 0.0f);
        _debugMeshInst.Visible = _showDebugOverlay;

        if (_mode == SandboxMode.RockiesWatershed)
        {
            _geology = new RockiesGeologyField(DomainWidthMeters, DomainDepthMeters, seed: 20260412);
            var (_, startDoy, startHour) = SeasonPresets[_seasonIndex];
            _annualWeather = new RockiesAnnualWeather(
                seed: 42,
                baseElevAslMeters: RockiesAnnualWeather.DefaultBaseElevAslMeters,
                startDayOfYear: startDoy,
                startHourOfDay: startHour)
            {
                Override = _weatherOverride
            };
            _sim = new SparseShallowWaterSim(
                (x, z) => _geology.SampleAt(x, z).SurfaceElevMeters,
                cellSizeMeters: CellSizeMeters,
                blockCells: 64,
                minDomainXMeters: 0.0,
                maxDomainXMeters: DomainWidthMeters,
                minDomainZMeters: 0.0,
                maxDomainZMeters: DomainDepthMeters)
            {
                OpenOutflowMaxX = true
            };

            _sim.EnableGeologyWatershedMode(
                _geology,
                _annualWeather,
                initialSubsurfaceSatFrac: 0.65,
                seedSpringSnowpack: true);

            // Warm-start with moderate time scale so reset stays crisp even when 21600x is selected.
            double morfac = MorfacPresets[_morfacIndex];
            _sim.Morfac = morfac;
            _sim.CarvingEnabled = morfac > 0.0;
            _sim.WeatherTimeScale = Math.Min(TimeScalePresets[_timeScaleIndex], 600.0);

            UploadLithologyTexture();
            _terrainMat.SetShaderParameter("watershed_mode", 1.0f);

            for (int i = 0; i < 160; i++)
            {
                _sim.Step(0.05);
                if (i >= 135)
                    _particles.UpdateParticles(_sim, 0.05f);
            }

            ApplyWatershedSpeedSettings();
        }
        else
        {
            _geology = null;
            _annualWeather = null;
            _inflowDischargeM3PerSec = 0.65;
            _sim = new SparseShallowWaterSim(
                TestValleyTerrain.SampleElevationMeters,
                cellSizeMeters: CellSizeMeters,
                blockCells: 64,
                minDomainXMeters: 0.0,
                maxDomainXMeters: DomainWidthMeters,
                minDomainZMeters: 0.0,
                maxDomainZMeters: DomainDepthMeters)
            {
                OpenOutflowMaxX = true,
                EnableSleep = true
            };

            _sim.SetInflows(TestValleyTerrain.DefaultInflow(_inflowDischargeM3PerSec));
            // Pre-place submerged pour-over boulder in the upper riffle (x ≈ 20 m) for immediate hydraulic jump & spray.
            _sim.AddBoulder(20.0, TestValleyTerrain.ChannelCenterZ(20.0), radiusMeters: 0.90, heightMeters: 0.34);

            _terrainMat.SetShaderParameter("watershed_mode", 0.0f);

            // Warm-start ~16 s of creek flow and ~1.5 s of ballistic turbulence particles so the scene is alive immediately.
            for (int i = 0; i < 320; i++)
            {
                _sim.Step(0.05);
                if (i >= 290)
                    _particles.UpdateParticles(_sim, 0.05f);
            }
        }

        SyncSimulationToVisuals();
    }

    private void UploadLithologyTexture()
    {
        int cellCount = GridCellsX * GridCellsZ;
        _sim.CopyGeologyVisualRect(0.0, 0.0, GridCellsX, GridCellsZ, _rockStrengthFieldMpa, _fractureFieldFrac);
        for (int i = 0; i < cellCount; i++)
        {
            int dst = i * 4;
            _lithologyRgbaBuffer[dst] = _rockStrengthFieldMpa[i];
            _lithologyRgbaBuffer[dst + 1] = _fractureFieldFrac[i];
            _lithologyRgbaBuffer[dst + 2] = 0f;
            _lithologyRgbaBuffer[dst + 3] = 1f;
        }
        Buffer.BlockCopy(_lithologyRgbaBuffer, 0, _lithologyByteBuffer, 0, _lithologyByteBuffer.Length);
        _lithologyImage.SetData(GridCellsX, GridCellsZ, false, Image.Format.Rgbaf, _lithologyByteBuffer);
        _lithologyTexture.Update(_lithologyImage);
    }

    private void ApplyWatershedSpeedSettings()
    {
        if (!_sim.WatershedEnabled) return;
        double morfac = MorfacPresets[_morfacIndex];
        _sim.Morfac = morfac;
        _sim.CarvingEnabled = morfac > 0.0;
        _sim.WeatherTimeScale = TimeScalePresets[_timeScaleIndex];
    }

    private void ResetCameraForMode()
    {
        if (_mode == SandboxMode.MacroChunkDiscovery)
        {
            _camera.GlobalPosition = new Vector3(32.0f, 44.0f, 64.0f);
            _camera.LookAt(new Vector3(32.0f, 5.5f, 24.0f), Vector3.Up);
        }
        else if (_mode == SandboxMode.RockiesWatershed)
        {
            _camera.GlobalPosition = new Vector3(58.0f, 22.0f, 35.5f);
            _camera.LookAt(new Vector3(24.0f, 10.5f, 24.0f), Vector3.Up);
        }
        else
        {
            _camera.GlobalPosition = new Vector3(28.5f, 8.2f, 34.0f);
            _camera.LookAt(new Vector3(20.0f, 3.6f, (float)TestValleyTerrain.ChannelCenterZ(20.0)), Vector3.Up);
        }
        Vector3 rot = _camera.Rotation;
        _camPitchRadians = rot.X;
        _camYawRadians = rot.Y;
    }

    private void SetupLightingAndSky()
    {
        _sunLight = new DirectionalLight3D
        {
            Name = "SunLight",
            LightColor = new Color(1.0f, 0.95f, 0.87f),
            LightEnergy = 1.35f,
            ShadowEnabled = true,
            DirectionalShadowMaxDistance = 110.0f
        };
        _sunLight.RotationDegrees = new Vector3(-42f, -38f, 0f);
        AddChild(_sunLight);

        _skyMat = new ProceduralSkyMaterial
        {
            SkyTopColor = new Color(0.20f, 0.42f, 0.70f),
            SkyHorizonColor = new Color(0.60f, 0.72f, 0.82f),
            GroundBottomColor = new Color(0.14f, 0.13f, 0.11f),
            GroundHorizonColor = new Color(0.36f, 0.35f, 0.32f),
            SunAngleMax = 30.0f
        };
        var sky = new Sky { SkyMaterial = _skyMat };
        _worldEnv = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Sky,
            Sky = sky,
            AmbientLightSource = Godot.Environment.AmbientSource.Sky,
            AmbientLightSkyContribution = 0.45f,
            TonemapMode = Godot.Environment.ToneMapper.Aces,
            SsaoEnabled = true,
            SsilEnabled = true
        };
        var worldEnv = new WorldEnvironment
        {
            Name = "WorldEnvironment",
            Environment = _worldEnv
        };
        AddChild(worldEnv);
    }

    private void SetupCamera()
    {
        _camera = new Camera3D
        {
            Name = "FlyCamera",
            Fov = 54.0f,
            Near = 0.08f,
            Far = 250.0f
        };
        AddChild(_camera);
        _camera.GlobalPosition = new Vector3(28.5f, 8.2f, 34.0f);
        _camera.LookAt(new Vector3(20.0f, 3.6f, (float)TestValleyTerrain.ChannelCenterZ(20.0)), Vector3.Up);
        Vector3 rot = _camera.Rotation;
        _camPitchRadians = rot.X;
        _camYawRadians = rot.Y;
    }

    private void SetupMaterials()
    {
        _flowImage = Image.CreateEmpty(GridCellsX, GridCellsZ, false, Image.Format.Rgbaf);
        _flowTexture = ImageTexture.CreateFromImage(_flowImage);

        _groundImage = Image.CreateEmpty(GridCellsX, GridCellsZ, false, Image.Format.Rgbaf);
        _groundTexture = ImageTexture.CreateFromImage(_groundImage);

        _lithologyImage = Image.CreateEmpty(GridCellsX, GridCellsZ, false, Image.Format.Rgbaf);
        _lithologyTexture = ImageTexture.CreateFromImage(_lithologyImage);

        var terrainShader = GD.Load<Shader>("res://Shaders/terrain.gdshader");
        _terrainMat = new ShaderMaterial { Shader = terrainShader };
        _terrainMat.SetShaderParameter("flow_map", _flowTexture);
        _terrainMat.SetShaderParameter("ground_map", _groundTexture);
        _terrainMat.SetShaderParameter("lithology_map", _lithologyTexture);
        _terrainMat.SetShaderParameter("domain_size", new Vector2((float)DomainWidthMeters, (float)DomainDepthMeters));

        var waterShader = GD.Load<Shader>("res://Shaders/water.gdshader");
        _waterMat = new ShaderMaterial { Shader = waterShader };
        _waterMat.SetShaderParameter("flow_map", _flowTexture);
        _waterMat.SetShaderParameter("domain_size", new Vector2((float)DomainWidthMeters, (float)DomainDepthMeters));

        var barkNoise = new FastNoiseLite
        {
            NoiseType = FastNoiseLite.NoiseTypeEnum.Perlin,
            Frequency = 0.08f
        };
        var barkTex = new NoiseTexture2D
        {
            Width = 256,
            Height = 256,
            Noise = barkNoise,
            ColorRamp = new Gradient
            {
                Colors = new[] { new Color(0.34f, 0.22f, 0.13f), new Color(0.56f, 0.39f, 0.24f) },
                Offsets = new[] { 0.0f, 1.0f }
            }
        };
        _logMat = new StandardMaterial3D
        {
            AlbedoTexture = barkTex,
            Roughness = 0.88f,
            Uv1Scale = new Vector3(1.5f, 4.0f, 1.5f),
            SpecularMode = BaseMaterial3D.SpecularModeEnum.SchlickGgx
        };

        var rockNoise = new FastNoiseLite
        {
            NoiseType = FastNoiseLite.NoiseTypeEnum.Cellular,
            Frequency = 0.12f
        };
        var rockTex = new NoiseTexture2D
        {
            Width = 256,
            Height = 256,
            Noise = rockNoise,
            ColorRamp = new Gradient
            {
                Colors = new[] { new Color(0.22f, 0.21f, 0.20f), new Color(0.40f, 0.38f, 0.35f) },
                Offsets = new[] { 0.0f, 1.0f }
            }
        };
        _boulderMat = new StandardMaterial3D
        {
            AlbedoTexture = rockTex,
            Roughness = 0.72f,
            Uv1Triplanar = true,
            SpecularMode = BaseMaterial3D.SpecularModeEnum.SchlickGgx
        };

        _debugMat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            VertexColorUseAsAlbedo = true,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha
        };
    }

    private void BuildBaseMeshes()
    {
        // Precompute shared triangle indices for the 256 x 192 heightfield grids.
        int ptr = 0;
        for (int iz = 0; iz < GridCellsZ - 1; iz++)
        {
            int row0 = iz * GridCellsX;
            int row1 = (iz + 1) * GridCellsX;
            for (int ix = 0; ix < GridCellsX - 1; ix++)
            {
                int a = row0 + ix;
                int b = row0 + ix + 1;
                int c = row1 + ix;
                int d = row1 + ix + 1;
                _gridIndices[ptr++] = a;
                _gridIndices[ptr++] = b;
                _gridIndices[ptr++] = c;
                _gridIndices[ptr++] = b;
                _gridIndices[ptr++] = d;
                _gridIndices[ptr++] = c;
            }
        }

        _terrainMesh = new ArrayMesh();
        _terrainMeshInst = new MeshInstance3D
        {
            Name = "TerrainMesh",
            Mesh = _terrainMesh,
            MaterialOverride = _terrainMat,
            CustomAabb = new Aabb(new Vector3(0f, -2f, 0f), new Vector3((float)DomainWidthMeters, 38f, (float)DomainDepthMeters))
        };
        AddChild(_terrainMeshInst);

        _waterMesh = new ArrayMesh();
        _waterMeshInst = new MeshInstance3D
        {
            Name = "WaterMesh",
            Mesh = _waterMesh,
            MaterialOverride = _waterMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            CustomAabb = new Aabb(new Vector3(0f, -2f, 0f), new Vector3((float)DomainWidthMeters, 38f, (float)DomainDepthMeters))
        };
        AddChild(_waterMeshInst);
    }

    private void SetupObstaclesAndDebugNodes()
    {
        _obstaclesRoot = new Node3D { Name = "Obstacles" };
        AddChild(_obstaclesRoot);

        _particles = new TurbulenceParticles3D { Name = "TurbulenceParticles3D" };
        AddChild(_particles);

        _debugMeshInst = new MeshInstance3D
        {
            Name = "DebugOverlay",
            Mesh = new ImmediateMesh(),
            MaterialOverride = _debugMat,
            Visible = false,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        AddChild(_debugMeshInst);
    }

    private void SetupHud()
    {
        var canvas = new CanvasLayer { Name = "HudCanvas" };
        AddChild(canvas);

        var panel = new PanelContainer
        {
            Position = new Vector2(12f, 12f),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        var style = new StyleBoxFlat
        {
            BgColor = new Color(0.06f, 0.08f, 0.11f, 0.72f),
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
            ContentMarginLeft = 10,
            ContentMarginRight = 10,
            ContentMarginTop = 8,
            ContentMarginBottom = 8
        };
        panel.AddThemeStyleboxOverride("panel", style);
        canvas.AddChild(panel);

        _hudLabel = new Label
        {
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _hudLabel.AddThemeFontSizeOverride("font_size", 13);
        _hudLabel.AddThemeColorOverride("font_color", new Color(0.92f, 0.95f, 0.98f));
        panel.AddChild(_hudLabel);
    }

    private void SyncSimulationToVisuals()
    {
        _sim.CopyFieldRect(
            0.0, 0.0, GridCellsX, GridCellsZ,
            _bedFieldMeters, _depthFieldMeters, _velXFieldMps, _velZFieldMps, _turbFieldFrac);

        // Upload RGBA32F flow texture (vx, vz, turbulence, depth).
        int cellCount = GridCellsX * GridCellsZ;
        for (int i = 0; i < cellCount; i++)
        {
            int dst = i * 4;
            _flowRgbaBuffer[dst] = _velXFieldMps[i];
            _flowRgbaBuffer[dst + 1] = _velZFieldMps[i];
            _flowRgbaBuffer[dst + 2] = _turbFieldFrac[i];
            _flowRgbaBuffer[dst + 3] = _depthFieldMeters[i];
        }
        Buffer.BlockCopy(_flowRgbaBuffer, 0, _flowByteBuffer, 0, _flowByteBuffer.Length);
        _flowImage.SetData(GridCellsX, GridCellsZ, false, Image.Format.Rgbaf, _flowByteBuffer);
        _flowTexture.Update(_flowImage);

        _terrainMat.SetShaderParameter("time_sec", _visualTimeSeconds);
        _waterMat.SetShaderParameter("time_sec", _visualTimeSeconds);

        if (_sim.WatershedEnabled)
        {
            _sim.CopyWatershedVisualRect(
                0.0, 0.0, GridCellsX, GridCellsZ,
                _snowFieldMeters, _soilFieldMeters, _armorFieldFrac, _depositFieldMeters, _wetnessFieldFrac);
            for (int i = 0; i < cellCount; i++)
            {
                int dst = i * 4;
                _groundRgbaBuffer[dst] = _snowFieldMeters[i];
                _groundRgbaBuffer[dst + 1] = _soilFieldMeters[i];
                _groundRgbaBuffer[dst + 2] = _armorFieldFrac[i];
                _groundRgbaBuffer[dst + 3] = _wetnessFieldFrac[i];
            }
            Buffer.BlockCopy(_groundRgbaBuffer, 0, _groundByteBuffer, 0, _groundByteBuffer.Length);
            _groundImage.SetData(GridCellsX, GridCellsZ, false, Image.Format.Rgbaf, _groundByteBuffer);
            _groundTexture.Update(_groundImage);
        }

        UpdateWeatherLighting();

        if (_syncedBedRevision != _sim.BedRevision)
        {
            RebuildTerrainMesh();
            _syncedBedRevision = _sim.BedRevision;
        }

        RebuildWaterMesh();

        if (_syncedObstacleRevision != _sim.ObstacleRevision ||
            _syncedLogCount != _sim.Logs.Count ||
            _syncedBoulderCount != _sim.Boulders.Count)
        {
            RebuildObstacleMeshes();
            _syncedObstacleRevision = _sim.ObstacleRevision;
            _syncedLogCount = _sim.Logs.Count;
            _syncedBoulderCount = _sim.Boulders.Count;
        }

        if (_showDebugOverlay)
            RebuildDebugOverlay();
    }

    private void UpdateWeatherLighting()
    {
        if (_annualWeather == null || _mode != SandboxMode.RockiesWatershed)
        {
            _sunLight.RotationDegrees = new Vector3(-42f, -38f, 0f);
            _sunLight.LightColor = new Color(1.0f, 0.95f, 0.87f);
            _sunLight.LightEnergy = 1.35f;
            _skyMat.SkyTopColor = new Color(0.20f, 0.42f, 0.70f);
            _skyMat.SkyHorizonColor = new Color(0.60f, 0.72f, 0.82f);
            _worldEnv.AmbientLightSkyContribution = 0.45f;
            return;
        }

        float cloud = (float)Math.Clamp(_annualWeather.CloudCoverFrac, 0.0, 1.0);
        float sunY = (float)_annualWeather.SunDirY;
        bool isDay = sunY > 0.02f;

        Vector3 sunVec = new Vector3((float)_annualWeather.SunDirX, Math.Max(0.14f, sunY), (float)_annualWeather.SunDirZ).Normalized();
        _sunLight.GlobalTransform = new Transform3D(Basis.LookingAt(-sunVec, Vector3.Up), Vector3.Zero);

        if (isDay)
        {
            float lowSun = Math.Clamp(1.0f - sunY * 2.5f, 0.0f, 1.0f);
            Color clearSunCol = new Color(1.0f, 0.96f - 0.16f * lowSun, 0.90f - 0.28f * lowSun);
            Color stormSunCol = new Color(0.76f, 0.80f, 0.86f);
            _sunLight.LightColor = clearSunCol.Lerp(stormSunCol, cloud * 0.75f);
            float clearEnergy = 0.75f + 0.70f * Math.Clamp(sunY * 1.4f, 0.0f, 1.0f);
            _sunLight.LightEnergy = clearEnergy * (1.0f - 0.65f * MathF.Pow(cloud, 1.2f));

            Color clearTop = new Color(0.16f, 0.38f, 0.72f);
            Color clearHor = new Color(0.58f, 0.72f, 0.85f).Lerp(new Color(0.84f, 0.64f, 0.50f), lowSun * 0.45f);
            Color stormTop = new Color(0.24f, 0.28f, 0.34f);
            Color stormHor = new Color(0.45f, 0.49f, 0.54f);
            _skyMat.SkyTopColor = clearTop.Lerp(stormTop, cloud * 0.85f);
            _skyMat.SkyHorizonColor = clearHor.Lerp(stormHor, cloud * 0.85f);
            _worldEnv.AmbientLightSkyContribution = 0.48f + 0.18f * cloud;
        }
        else
        {
            // Keep enough crisp alpine twilight/moonlight so creeks dropping to baseflow at night stay clearly visible.
            _sunLight.LightColor = new Color(0.50f, 0.63f, 0.88f);
            _sunLight.LightEnergy = 0.40f * (1.0f - 0.45f * cloud);
            _skyMat.SkyTopColor = new Color(0.05f, 0.09f, 0.18f);
            _skyMat.SkyHorizonColor = new Color(0.14f, 0.19f, 0.29f);
            _worldEnv.AmbientLightSkyContribution = 0.68f;
        }
    }

    private void RebuildTerrainMesh()
    {
        float half = (float)(CellSizeMeters * 0.5);
        float dx = (float)CellSizeMeters;
        for (int iz = 0; iz < GridCellsZ; iz++)
        {
            float wz = iz * dx + half;
            int row = iz * GridCellsX;
            for (int ix = 0; ix < GridCellsX; ix++)
            {
                float wx = ix * dx + half;
                int idx = row + ix;
                _terrainVerts[idx] = new Vector3(wx, _bedFieldMeters[idx], wz);
                _terrainUvs[idx] = new Vector2(_depositFieldMeters[idx], 0f);
            }
        }

        float inv2Dx = 1.0f / (2.0f * dx);
        for (int iz = 0; iz < GridCellsZ; iz++)
        {
            int zM = Math.Max(0, iz - 1);
            int zP = Math.Min(GridCellsZ - 1, iz + 1);
            int row = iz * GridCellsX;
            for (int ix = 0; ix < GridCellsX; ix++)
            {
                int xM = Math.Max(0, ix - 1);
                int xP = Math.Min(GridCellsX - 1, ix + 1);
                float hL = _bedFieldMeters[row + xM];
                float hR = _bedFieldMeters[row + xP];
                float hD = _bedFieldMeters[zM * GridCellsX + ix];
                float hU = _bedFieldMeters[zP * GridCellsX + ix];
                _terrainNormals[row + ix] = new Vector3((hL - hR) * inv2Dx, 1.0f, (hD - hU) * inv2Dx).Normalized();
            }
        }

        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = _terrainVerts;
        arrays[(int)Mesh.ArrayType.Normal] = _terrainNormals;
        arrays[(int)Mesh.ArrayType.TexUV] = _terrainUvs;
        arrays[(int)Mesh.ArrayType.Index] = _gridIndices;

        _terrainMesh.ClearSurfaces();
        _terrainMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
    }

    private void RebuildWaterMesh()
    {
        float half = (float)(CellSizeMeters * 0.5);
        float dx = (float)CellSizeMeters;

        for (int iz = 0; iz < GridCellsZ; iz++)
        {
            float wz = iz * dx + half;
            int row = iz * GridCellsX;
            for (int ix = 0; ix < GridCellsX; ix++)
            {
                float wx = ix * dx + half;
                int idx = row + ix;
                float d = _depthFieldMeters[idx];
                float b = _bedFieldMeters[idx];

                float y;
                if (d > 0.0012f)
                {
                    y = b + d;
                }
                else
                {
                    // Extend wet-surface plane smoothly across shoreline cells so GPU Z-buffer clips cleanly against banks.
                    float sumW = 0f;
                    int wetNbrs = 0;
                    int z0 = Math.Max(0, iz - 1);
                    int z1 = Math.Min(GridCellsZ - 1, iz + 1);
                    int x0 = Math.Max(0, ix - 1);
                    int x1 = Math.Min(GridCellsX - 1, ix + 1);
                    for (int nz = z0; nz <= z1; nz++)
                    {
                        int nRow = nz * GridCellsX;
                        for (int nx = x0; nx <= x1; nx++)
                        {
                            int nIdx = nRow + nx;
                            float nd = _depthFieldMeters[nIdx];
                            if (nd > 0.0012f)
                            {
                                sumW += _bedFieldMeters[nIdx] + nd;
                                wetNbrs++;
                            }
                        }
                    }

                    if (wetNbrs > 0)
                    {
                        float avgW = sumW / wetNbrs;
                        y = Math.Min(avgW, b - 0.005f);
                    }
                    else
                    {
                        y = b - 0.08f;
                    }
                }

                _waterVerts[idx] = new Vector3(wx, y, wz);
                _waterUvs[idx] = new Vector2(d, _turbFieldFrac[idx]);
            }
        }

        float inv2Dx = 1.0f / (2.0f * dx);
        for (int iz = 0; iz < GridCellsZ; iz++)
        {
            int zM = Math.Max(0, iz - 1);
            int zP = Math.Min(GridCellsZ - 1, iz + 1);
            int row = iz * GridCellsX;
            for (int ix = 0; ix < GridCellsX; ix++)
            {
                int xM = Math.Max(0, ix - 1);
                int xP = Math.Min(GridCellsX - 1, ix + 1);
                float yL = _waterVerts[row + xM].Y;
                float yR = _waterVerts[row + xP].Y;
                float yD = _waterVerts[zM * GridCellsX + ix].Y;
                float yU = _waterVerts[zP * GridCellsX + ix].Y;
                _waterNormals[row + ix] = new Vector3((yL - yR) * inv2Dx, 1.0f, (yD - yU) * inv2Dx).Normalized();
            }
        }

        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = _waterVerts;
        arrays[(int)Mesh.ArrayType.Normal] = _waterNormals;
        arrays[(int)Mesh.ArrayType.TexUV] = _waterUvs;
        arrays[(int)Mesh.ArrayType.Index] = _gridIndices;

        _waterMesh.ClearSurfaces();
        _waterMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
    }

    private void RebuildObstacleMeshes()
    {
        foreach (Node child in _obstaclesRoot.GetChildren())
            child.QueueFree();

        IReadOnlyList<LogObstacle> logs = _sim.Logs;
        for (int i = 0; i < logs.Count; i++)
        {
            LogObstacle log = logs[i];
            var p0 = new Vector3((float)log.StartXMeters, (float)log.CenterYMeters, (float)log.StartZMeters);
            var p1 = new Vector3((float)log.EndXMeters, (float)log.CenterYMeters, (float)log.EndZMeters);
            Vector3 diff = p1 - p0;
            float lengthMeters = Math.Max(0.1f, diff.Length());

            var cyl = new CylinderMesh
            {
                TopRadius = (float)log.RadiusMeters,
                BottomRadius = (float)log.RadiusMeters,
                Height = lengthMeters,
                RadialSegments = 18,
                Rings = 2
            };

            var inst = new MeshInstance3D
            {
                Name = $"Log_{log.Id}",
                Mesh = cyl,
                MaterialOverride = _logMat
            };
            _obstaclesRoot.AddChild(inst);

            Vector3 mid = (p0 + p1) * 0.5f;
            Vector3 dir = diff / lengthMeters;
            // Default CylinderMesh axis is +Y; align +Y with dir.
            Vector3 right = dir.Cross(Vector3.Up);
            if (right.LengthSquared() < 1e-6f)
                right = Vector3.Right;
            right = right.Normalized();
            Vector3 forward = right.Cross(dir).Normalized();
            inst.GlobalTransform = new Transform3D(new Basis(right, dir, forward), mid);
        }

        IReadOnlyList<BoulderObstacle> boulders = _sim.Boulders;
        for (int i = 0; i < boulders.Count; i++)
        {
            BoulderObstacle b = boulders[i];
            Mesh rockMesh = BuildBoulderDomeMesh(b);
            var inst = new MeshInstance3D
            {
                Name = $"Boulder_{b.Id}",
                Mesh = rockMesh,
                MaterialOverride = _boulderMat,
                Position = new Vector3((float)b.CenterXMeters, (float)b.BaseBedMeters, (float)b.CenterZMeters)
            };
            _obstaclesRoot.AddChild(inst);
        }
    }

    private static ArrayMesh BuildBoulderDomeMesh(BoulderObstacle boulder)
    {
        const int rings = 10;
        const int segs = 20;
        float rMax = (float)boulder.RadiusMeters;
        float hMax = (float)boulder.HeightMeters;

        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);

        var verts = new Vector3[(rings + 1) * (segs + 1)];
        for (int ir = 0; ir <= rings; ir++)
        {
            float frac = ir / (float)rings;
            float r = rMax * frac;
            float u = Math.Max(0f, 1.0f - frac * frac);
            float baseH = hMax * MathF.Sqrt(u);
            for (int iseg = 0; iseg <= segs; iseg++)
            {
                float ang = iseg / (float)segs * MathF.Tau;
                // Subtle natural granite facet perturbation while honoring exact dome footprint & crest.
                float facet = 1.0f + 0.045f * MathF.Sin(ang * 3.0f + boulder.Id) * MathF.Sin(frac * MathF.PI);
                float x = r * MathF.Cos(ang);
                float z = r * MathF.Sin(ang);
                float y = baseH * facet + (1.0f - frac) * 0.015f;
                verts[ir * (segs + 1) + iseg] = new Vector3(x, y, z);
            }
        }

        for (int ir = 0; ir < rings; ir++)
        {
            for (int iseg = 0; iseg < segs; iseg++)
            {
                int a = ir * (segs + 1) + iseg;
                int b = a + 1;
                int c = a + (segs + 1);
                int d = c + 1;
                st.AddVertex(verts[a]);
                st.AddVertex(verts[b]);
                st.AddVertex(verts[c]);
                st.AddVertex(verts[b]);
                st.AddVertex(verts[d]);
                st.AddVertex(verts[c]);
            }
        }
        st.GenerateNormals();
        return st.Commit();
    }

    private void RebuildDebugOverlay()
    {
        if (_debugMeshInst.Mesh is not ImmediateMesh im) return;
        im.ClearSurfaces();

        _sim.CollectBlockStates(_debugBlocks);
        _sim.CollectTurbulenceEmitters(_debugEmitters, minIntensityFrac: 0.16f);

        if (_debugBlocks.Count == 0 && _debugEmitters.Count == 0) return;

        im.SurfaceBegin(Mesh.PrimitiveType.Lines);
        for (int i = 0; i < _debugBlocks.Count; i++)
        {
            var (minX, minZ, span, isAwake, _) = _debugBlocks[i];
            Color col = isAwake ? new Color(0.15f, 0.95f, 0.55f, 0.9f) : new Color(0.45f, 0.55f, 0.70f, 0.55f);
            float y0 = (float)_sim.SampleBedElevationMeters(minX + span * 0.5, minZ + span * 0.5) + 0.05f;
            float y1 = y0 + 2.2f;
            float x0 = (float)minX;
            float z0 = (float)minZ;
            float x1 = x0 + (float)span;
            float z1 = z0 + (float)span;

            im.SurfaceSetColor(col);
            AddWireBox(im, x0, y0, z0, x1, y1, z1);
        }

        for (int i = 0; i < _debugEmitters.Count; i++)
        {
            TurbulenceEmitter e = _debugEmitters[i];
            Color c = e.IsHydraulicJump ? new Color(1.0f, 0.25f, 0.15f, 0.95f) : new Color(1.0f, 0.88f, 0.20f, 0.85f);
            im.SurfaceSetColor(c);
            var p = new Vector3(e.WorldXMeters, e.WorldYMeters + 0.04f, e.WorldZMeters);
            im.SurfaceAddVertex(p);
            im.SurfaceAddVertex(p + new Vector3(e.VelXMps * 0.25f, e.VelYMps * 0.25f, e.VelZMps * 0.25f));
        }
        im.SurfaceEnd();
    }

    private static void AddWireBox(ImmediateMesh im, float x0, float y0, float z0, float x1, float y1, float z1)
    {
        var p000 = new Vector3(x0, y0, z0);
        var p100 = new Vector3(x1, y0, z0);
        var p010 = new Vector3(x0, y1, z0);
        var p110 = new Vector3(x1, y1, z0);
        var p001 = new Vector3(x0, y0, z1);
        var p101 = new Vector3(x1, y0, z1);
        var p011 = new Vector3(x0, y1, z1);
        var p111 = new Vector3(x1, y1, z1);

        void Seg(Vector3 a, Vector3 b) { im.SurfaceAddVertex(a); im.SurfaceAddVertex(b); }
        Seg(p000, p100); Seg(p100, p101); Seg(p101, p001); Seg(p001, p000);
        Seg(p010, p110); Seg(p110, p111); Seg(p111, p011); Seg(p011, p010);
        Seg(p000, p010); Seg(p100, p110); Seg(p101, p111); Seg(p001, p011);
    }

    private void UpdateCameraInput(float dt)
    {
        Vector3 forward = -_camera.GlobalTransform.Basis.Z;
        Vector3 right = _camera.GlobalTransform.Basis.X;
        Vector3 move = Vector3.Zero;

        if (_rightMouseHeld)
        {
            if (Input.IsKeyPressed(Key.W)) move += forward;
            if (Input.IsKeyPressed(Key.S)) move -= forward;
            if (Input.IsKeyPressed(Key.D)) move += right;
            if (Input.IsKeyPressed(Key.A)) move -= right;
            if (Input.IsKeyPressed(Key.E)) move += Vector3.Up;
            if (Input.IsKeyPressed(Key.Q)) move += Vector3.Down;
        }
        if (Input.IsKeyPressed(Key.Up)) move += forward;
        if (Input.IsKeyPressed(Key.Down)) move -= forward;
        if (Input.IsKeyPressed(Key.Right)) move += right;
        if (Input.IsKeyPressed(Key.Left)) move -= right;

        if (move.LengthSquared() > 1e-6f)
        {
            float speedMps = Input.IsKeyPressed(Key.Shift) ? 16.0f : 7.5f;
            _camera.GlobalPosition += move.Normalized() * speedMps * dt;
        }
    }

    private void ApplyCameraOrientation()
    {
        var basis = Basis.FromEuler(new Vector3(_camPitchRadians, _camYawRadians, 0f), EulerOrder.Yxz);
        _camera.GlobalTransform = new Transform3D(basis, _camera.GlobalPosition);
    }

    private void HandleContinuousMouseBrush(float dt)
    {
        if (!_leftMouseHeld) return;
        if (_currentTool != ToolMode.DigBed && _currentTool != ToolMode.RaiseBerm) return;

        _brushCooldownSeconds -= dt;
        if (_brushCooldownSeconds <= 0f)
        {
            ApplyToolAtCursor(singleClick: false);
            _brushCooldownSeconds = 0.05f;
        }
    }

    private void ApplyToolAtCursor(bool singleClick)
    {
        if (_mode == SandboxMode.MacroChunkDiscovery)
        {
            if (singleClick && _macroStreamer != null && TryRaycastMacroTabletop(out Vector3 macroHit))
            {
                int cellX = Math.Clamp((int)(macroHit.X / 4.0f), 0, _macroStreamer.MacroCellsX - 1);
                int cellZ = Math.Clamp((int)(macroHit.Z / 4.0f), 0, _macroStreamer.MacroCellsZ - 1);
                DiscoverMacroCell(cellX, cellZ);
            }
            return;
        }

        if (!TryRaycastTerrain(out Vector3 hitPos)) return;

        switch (_currentTool)
        {
            case ToolMode.DropLog when singleClick:
            {
                double halfLenMeters = 1.45;
                double dx = Math.Cos(_logAngleRadians) * halfLenMeters;
                double dz = Math.Sin(_logAngleRadians) * halfLenMeters;
                _sim.AddLog(hitPos.X - dx, hitPos.Z - dz, hitPos.X + dx, hitPos.Z + dz, radiusMeters: 0.28, underGapFrac: _logUnderGapFrac);
                break;
            }
            case ToolMode.DropBoulder when singleClick:
                _sim.AddBoulder(hitPos.X, hitPos.Z, radiusMeters: 0.90, heightMeters: 0.28);
                break;
            case ToolMode.DigBed:
                _sim.ModifyBed(hitPos.X, hitPos.Z, radiusMeters: 1.15, deltaMeters: singleClick ? -0.18 : -0.09);
                break;
            case ToolMode.RaiseBerm:
                _sim.ModifyBed(hitPos.X, hitPos.Z, radiusMeters: 1.15, deltaMeters: singleClick ? 0.18 : 0.09);
                break;
            case ToolMode.RemoveObstacle when singleClick:
                _sim.RemoveNearestObstacle(hitPos.X, hitPos.Z, maxRadiusMeters: 2.5);
                break;
        }
    }

    private bool TryRaycastTerrain(out Vector3 hitMeters)
    {
        Vector2 mousePos = GetViewport().GetMousePosition();
        Vector3 rayOrigin = _camera.ProjectRayOrigin(mousePos);
        Vector3 rayDir = _camera.ProjectRayNormal(mousePos);

        const float maxDistMeters = 120.0f;
        const float stepMeters = 0.25f;
        Vector3 prev = rayOrigin;
        for (float t = 0.25f; t <= maxDistMeters; t += stepMeters)
        {
            Vector3 p = rayOrigin + rayDir * t;
            if (p.X >= 0f && p.X <= (float)DomainWidthMeters && p.Z >= 0f && p.Z <= (float)DomainDepthMeters)
            {
                float bedY = (float)_sim.SampleBedElevationMeters(p.X, p.Z);
                if (p.Y <= bedY)
                {
                    hitMeters = (prev + p) * 0.5f;
                    hitMeters.Y = (float)_sim.SampleBedElevationMeters(hitMeters.X, hitMeters.Z);
                    return true;
                }
            }
            prev = p;
        }
        hitMeters = Vector3.Zero;
        return false;
    }

    private void DiscoverMacroCell(int cellX, int cellZ)
    {
        if (_macroStreamer == null) return;
        int cx = Math.Clamp(cellX, 0, _macroStreamer.MacroCellsX - 1);
        int cz = Math.Clamp(cellZ, 0, _macroStreamer.MacroCellsZ - 1);
        _macroStreamer.DiscoverCell(cx, cz);
        _macroGroundTruth ??= _macroStreamer.SolveFullMapGroundTruth();
        _macroLastGroundTruthErrorFrac = _macroStreamer.ComputeMaxRelativeDischargeErrorFrac(_macroGroundTruth);
        _macroRevision++;
        SyncMacroToVisuals();
    }

    private void SyncMacroToVisuals()
    {
        if (_macroStreamer == null) return;

        _terrainMat.SetShaderParameter("time_sec", _visualTimeSeconds);
        _waterMat.SetShaderParameter("time_sec", _visualTimeSeconds);

        if (_syncedMacroRevision == _macroRevision)
            return;

        UpdateWeatherLighting();
        _syncedMacroRevision = _macroRevision;
        int? targetCx = _macroStreamer.LastTargetCellX;
        int? targetCz = _macroStreamer.LastTargetCellZ;

        for (int sz = 0; sz < GridCellsZ; sz++)
        {
            int cz = sz / MacroRangeTopography.SubCellsPerMacroAxis;
            int row = sz * GridCellsX;
            for (int sx = 0; sx < GridCellsX; sx++)
            {
                int cx = sx / MacroRangeTopography.SubCellsPerMacroAxis;
                int idx = row + sx;
                int dst = idx * 4;

                MacroCellState state = _macroStreamer.GetCellState(cx, cz);
                bool isTargetCell = targetCx.HasValue && targetCz.HasValue && cx == targetCx.Value && cz == targetCz.Value;

                if (state == MacroCellState.Undiscovered)
                {
                    _bedFieldMeters[idx] = 0.80f;
                    _depthFieldMeters[idx] = 0.0f;
                    _velXFieldMps[idx] = 0.0f;
                    _velZFieldMps[idx] = 0.0f;
                    _turbFieldFrac[idx] = 0.0f;
                    _depositFieldMeters[idx] = 0.0f;

                    _groundRgbaBuffer[dst] = 0.0f;
                    _groundRgbaBuffer[dst + 1] = 2400.0f;
                    _groundRgbaBuffer[dst + 2] = 0.0f;
                    _groundRgbaBuffer[dst + 3] = 0.0f;

                    _lithologyRgbaBuffer[dst] = 9.0f;
                    _lithologyRgbaBuffer[dst + 1] = 0.0f;
                    _lithologyRgbaBuffer[dst + 2] = 0.0f;
                    _lithologyRgbaBuffer[dst + 3] = isTargetCell ? 1.0f : 0.0f;
                    continue;
                }

                double rawElev = _macroStreamer.GetSubCellRawBedElevMeters(sx, sz);
                bool subCarved = _macroStreamer.IsSubCellCarved(sx, sz);
                double carvedDelta = subCarved ? _macroStreamer.GetSubCellCarvedBedDeltaMeters(sx, sz) : 0.0;
                double effElev = rawElev + carvedDelta;
                float tabletopY = Math.Max(0.4f, (float)((effElev - 2400.0) / 85.0));

                _bedFieldMeters[idx] = tabletopY;
                _depositFieldMeters[idx] = 0.0f;

                double q = subCarved ? _macroStreamer.GetSubCellDischargeM3PerSec(sx, sz) : 0.0;
                double lakeDepth = subCarved ? _macroStreamer.GetSubCellLakeDepthMeters(sx, sz) : 0.0;
                double lakeSurf = subCarved ? _macroStreamer.GetSubCellLakeSurfaceElevMeters(sx, sz) : rawElev;

                if (subCarved && lakeDepth > 0.05)
                {
                    float lakeTabletopY = (float)((lakeSurf - 2400.0) / 85.0);
                    _depthFieldMeters[idx] = Math.Max(0.06f, lakeTabletopY - tabletopY);
                    _turbFieldFrac[idx] = 0.14f;
                }
                else if (subCarved && q > 0.08)
                {
                    _depthFieldMeters[idx] = Math.Clamp(0.06f + 0.11f * MathF.Sqrt((float)q), 0.06f, 0.55f);
                    _turbFieldFrac[idx] = Math.Clamp(0.28f + 0.18f * MathF.Sqrt((float)q), 0.28f, 0.92f);
                }
                else
                {
                    _depthFieldMeters[idx] = 0.0f;
                    _turbFieldFrac[idx] = 0.0f;
                }

                int dnIdx = subCarved ? _macroStreamer.GetSubCellDownstreamIndex(sx, sz) : -1;
                if (dnIdx >= 0)
                {
                    int dnx = dnIdx % GridCellsX;
                    int dnz = dnIdx / GridCellsX;
                    float vx = dnx - sx;
                    float vz = dnz - sz;
                    float vLen = MathF.Sqrt(vx * vx + vz * vz);
                    if (vLen > 1e-4f)
                    {
                        float speedScale = 0.5f + Math.Clamp((float)Math.Sqrt(q) * 0.45f, 0.0f, 1.8f);
                        _velXFieldMps[idx] = (vx / vLen) * speedScale;
                        _velZFieldMps[idx] = (vz / vLen) * speedScale;
                    }
                    else
                    {
                        _velXFieldMps[idx] = 0.0f;
                        _velZFieldMps[idx] = 0.0f;
                    }
                }
                else
                {
                    _velXFieldMps[idx] = 0.0f;
                    _velZFieldMps[idx] = 0.0f;
                }

                _groundRgbaBuffer[dst] = state == MacroCellState.HydrologyCarved ? 1.0f : 0.5f;
                _groundRgbaBuffer[dst + 1] = (float)effElev;
                _groundRgbaBuffer[dst + 2] = (float)q;
                _groundRgbaBuffer[dst + 3] = (float)carvedDelta;

                _lithologyRgbaBuffer[dst] = (float)_macroStreamer.GetSubCellRockStrengthMpa(sx, sz);
                _lithologyRgbaBuffer[dst + 1] = (float)_macroStreamer.GetSubCellFractureWeaknessFrac(sx, sz);
                _lithologyRgbaBuffer[dst + 2] = (float)lakeDepth;
                _lithologyRgbaBuffer[dst + 3] = isTargetCell ? 1.0f : 0.0f;
            }
        }

        int cellCount = GridCellsX * GridCellsZ;
        for (int i = 0; i < cellCount; i++)
        {
            int dst = i * 4;
            _flowRgbaBuffer[dst] = _velXFieldMps[i];
            _flowRgbaBuffer[dst + 1] = _velZFieldMps[i];
            _flowRgbaBuffer[dst + 2] = _turbFieldFrac[i];
            _flowRgbaBuffer[dst + 3] = _depthFieldMeters[i];
        }

        Buffer.BlockCopy(_flowRgbaBuffer, 0, _flowByteBuffer, 0, _flowByteBuffer.Length);
        _flowImage.SetData(GridCellsX, GridCellsZ, false, Image.Format.Rgbaf, _flowByteBuffer);
        _flowTexture.Update(_flowImage);

        Buffer.BlockCopy(_groundRgbaBuffer, 0, _groundByteBuffer, 0, _groundByteBuffer.Length);
        _groundImage.SetData(GridCellsX, GridCellsZ, false, Image.Format.Rgbaf, _groundByteBuffer);
        _groundTexture.Update(_groundImage);

        Buffer.BlockCopy(_lithologyRgbaBuffer, 0, _lithologyByteBuffer, 0, _lithologyByteBuffer.Length);
        _lithologyImage.SetData(GridCellsX, GridCellsZ, false, Image.Format.Rgbaf, _lithologyByteBuffer);
        _lithologyTexture.Update(_lithologyImage);

        RebuildTerrainMesh();
        RebuildWaterMesh();
        RebuildMacroDebugOverlay();
    }

    private void RebuildMacroDebugOverlay()
    {
        if (_debugMeshInst.Mesh is not ImmediateMesh im || _macroStreamer == null)
            return;

        im.ClearSurfaces();
        im.SurfaceBegin(Mesh.PrimitiveType.Lines);

        // 1) Highlight selected target macro-cell in warm gold.
        if (_macroStreamer.LastTargetCellX.HasValue && _macroStreamer.LastTargetCellZ.HasValue)
        {
            int cx = _macroStreamer.LastTargetCellX.Value;
            int cz = _macroStreamer.LastTargetCellZ.Value;
            float x0 = cx * 4.0f;
            float z0 = cz * 4.0f;
            float x1 = x0 + 4.0f;
            float z1 = z0 + 4.0f;
            float yMid = SampleMacroTabletopHeight(x0 + 2.0f, z0 + 2.0f);
            im.SurfaceSetColor(new Color(1.0f, 0.82f, 0.18f, 0.96f));
            AddWireBox(im, x0 + 0.04f, Math.Max(0.85f, yMid - 1.5f), z0 + 0.04f, x1 - 0.04f, yMid + 2.8f, z1 - 0.04f);
        }

        // 2) Mark the two detached higher peaks with crisp vertical beacons.
        DrawDetachedPeakBeacon(im, _macroStreamer.Topography.EastDetachedPeakXMeters, _macroStreamer.Topography.EastDetachedPeakZMeters, new Color(1.0f, 0.40f, 0.85f, 0.95f));
        DrawDetachedPeakBeacon(im, _macroStreamer.Topography.WestDetachedPeakXMeters, _macroStreamer.Topography.WestDetachedPeakZMeters, new Color(1.0f, 0.40f, 0.85f, 0.95f));

        // 3) Optional full-map ground truth river network comparison overlay (toggled via G).
        if (_macroShowGroundTruthOverlay && _macroGroundTruth != null)
        {
            im.SurfaceSetColor(new Color(0.15f, 0.95f, 1.0f, 0.85f));
            float half = (float)(CellSizeMeters * 0.5);
            float dx = (float)CellSizeMeters;
            for (int sz = 0; sz < GridCellsZ; sz++)
            {
                for (int sx = 0; sx < GridCellsX; sx++)
                {
                    int idx = sz * GridCellsX + sx;
                    double q = _macroGroundTruth.DischargeM3PerSec[idx];
                    int dn = _macroGroundTruth.DownstreamSubIdx[idx];
                    if (q < 0.25 || dn < 0)
                        continue;

                    int dnx = dn % GridCellsX;
                    int dnz = dn / GridCellsX;
                    float y0 = (float)((_macroGroundTruth.FilledSurfaceElevMeters[idx] - 2400.0) / 85.0) + 0.28f;
                    float y1 = (float)((_macroGroundTruth.FilledSurfaceElevMeters[dn] - 2400.0) / 85.0) + 0.28f;
                    im.SurfaceAddVertex(new Vector3(sx * dx + half, y0, sz * dx + half));
                    im.SurfaceAddVertex(new Vector3(dnx * dx + half, y1, dnz * dx + half));
                }
            }
        }

        im.SurfaceEnd();
    }

    private void DrawDetachedPeakBeacon(ImmediateMesh im, double xMeters, double zMeters, Color col)
    {
        float tx = (float)(xMeters / 250.0);
        float tz = (float)(zMeters / 250.0);
        double peakAsl = _macroStreamer!.Topography.SampleAtMeters(xMeters, zMeters).RawBedElevMeters;
        float topY = (float)((peakAsl - 2400.0) / 85.0);
        im.SurfaceSetColor(col);
        im.SurfaceAddVertex(new Vector3(tx, topY, tz));
        im.SurfaceAddVertex(new Vector3(tx, topY + 3.2f, tz));
        im.SurfaceAddVertex(new Vector3(tx - 0.65f, topY + 2.4f, tz));
        im.SurfaceAddVertex(new Vector3(tx + 0.65f, topY + 2.4f, tz));
        im.SurfaceAddVertex(new Vector3(tx, topY + 2.4f, tz - 0.65f));
        im.SurfaceAddVertex(new Vector3(tx, topY + 2.4f, tz + 0.65f));
    }

    private float SampleMacroTabletopHeight(float xTabletop, float zTabletop)
    {
        int sx = Math.Clamp((int)(xTabletop / (float)CellSizeMeters), 0, GridCellsX - 1);
        int sz = Math.Clamp((int)(zTabletop / (float)CellSizeMeters), 0, GridCellsZ - 1);
        return _bedFieldMeters[sz * GridCellsX + sx];
    }

    private bool TryRaycastMacroTabletop(out Vector3 hitMeters)
    {
        Vector2 mousePos = GetViewport().GetMousePosition();
        Vector3 rayOrigin = _camera.ProjectRayOrigin(mousePos);
        Vector3 rayDir = _camera.ProjectRayNormal(mousePos);

        const float maxDistMeters = 180.0f;
        const float stepMeters = 0.20f;
        Vector3 prev = rayOrigin;
        for (float t = 0.25f; t <= maxDistMeters; t += stepMeters)
        {
            Vector3 p = rayOrigin + rayDir * t;
            if (p.X >= 0f && p.X <= (float)DomainWidthMeters && p.Z >= 0f && p.Z <= (float)DomainDepthMeters)
            {
                float bedY = SampleMacroTabletopHeight(p.X, p.Z);
                if (p.Y <= bedY)
                {
                    hitMeters = (prev + p) * 0.5f;
                    hitMeters.X = Math.Clamp(hitMeters.X, 0f, (float)DomainWidthMeters - 0.01f);
                    hitMeters.Z = Math.Clamp(hitMeters.Z, 0f, (float)DomainDepthMeters - 0.01f);
                    hitMeters.Y = SampleMacroTabletopHeight(hitMeters.X, hitMeters.Z);
                    return true;
                }
            }
            prev = p;
        }
        hitMeters = Vector3.Zero;
        return false;
    }

    private void UpdateHudText()
    {
        if (_mode == SandboxMode.MacroChunkDiscovery && _macroStreamer != null)
        {
            MacroStreamerStats ms = _macroStreamer.LastStats;
            double carvedPct = ms.TotalMacroCells > 0 ? 100.0 * ms.HydrologyCarvedCells / ms.TotalMacroCells : 0.0;
            double skippedPct = ms.TotalMacroCells > 0 ? 100.0 * ms.UndiscoveredCells / ms.TotalMacroCells : 0.0;
            double errPct = _macroLastGroundTruthErrorFrac * 100.0;
            string targetDesc = _macroStreamer.LastTargetCellX.HasValue && _macroStreamer.LastTargetCellZ.HasValue
                ? $"Cell ({_macroStreamer.LastTargetCellX},{_macroStreamer.LastTargetCellZ})"
                : "None";
            string gtState = _macroShowGroundTruthOverlay ? "ON" : "OFF";

            _hudLabel.Text =
                $"Mode: Macro Chunk Discovery (16x12 km | Click any cell to discover) | Target: {targetDesc}\n" +
                $"Discovered Carved: {ms.HydrologyCarvedCells} / {ms.TotalMacroCells} ({carvedPct:F1}%) | Topo-Only Pruned: {ms.TopographyModeledCells} | Undiscovered: {ms.UndiscoveredCells} ({skippedPct:F1}% skipped)\n" +
                $"Target Q: {ms.LastTargetDischargeM3PerSec:F2} m³/s | Ground-Truth Error: {errPct:F2}% | Discovery time: {ms.LastDiscoveryMs:F2} ms\n" +
                $"Detached Peaks: {ms.DetachedPeaksCapturedCount}/2 | Active Lakes: {ms.ActiveLakeSpillwaysCount} | GT Overlay: {gtState} | LMB Click Cell | G Ground-Truth | Space Reset | M Mode | RMB+WASD Fly";
            return;
        }

        SimStats st = _sim.LastStats;
        int sleeping = Math.Max(0, st.AllocatedBlocks - st.AwakeBlocks);
        string toolDesc = _currentTool switch
        {
            ToolMode.DropLog => $"1:Log (ang={(int)Math.Round(_logAngleRadians * 180.0 / Math.PI)}° gap={_logUnderGapFrac:F2})",
            ToolMode.DropBoulder => "2:Boulder",
            ToolMode.DigBed => "3:Dig Bed",
            ToolMode.RaiseBerm => "4:Raise Berm",
            ToolMode.RemoveObstacle => "5:Remove Obstacle",
            _ => ""
        };
        string pauseTag = _paused ? " [PAUSED]" : "";
        string modeDesc = _mode == SandboxMode.RockiesWatershed ? "Rockies Watershed" : "Pre-Carved Creek";

        if (_mode == SandboxMode.RockiesWatershed && _annualWeather != null && _geology != null)
        {
            double morfac = MorfacPresets[_morfacIndex];
            string morfacDesc = morfac > 0.0 ? $"{morfac:F0}x" : "Off";
            double timeScale = TimeScalePresets[_timeScaleIndex];
            double valleyTempC = _annualWeather.SampleAirTempC(_geology.SampleEffectiveAslMeters(3.5));
            double ridgeTempC = _annualWeather.SampleAirTempC(_geology.SampleEffectiveAslMeters(27.0));
            double rainFrac = _annualWeather.SampleRainFrac(valleyTempC);
            double precipMmH = _annualWeather.PrecipRateMmPerHour;
            string precipDesc = precipMmH > 0.05
                ? $"{precipMmH:F1} mm/h ({(rainFrac >= 0.5 ? "Rain" : "Snow")} {(int)Math.Round(rainFrac * 100)}%)"
                : "Dry";
            string dateStr = _annualWeather.FormatDateTimeLabel();

            _hudLabel.Text =
                $"{dateStr} ({_annualWeather.Season}) | {_annualWeather.CurrentRegime} ({_weatherOverride}) | Valley {valleyTempC:+0.0;-0.0;0.0}°C / Ridge {ridgeTempC:+0.0;-0.0;0.0}°C | Precip: {precipDesc}\n" +
                $"Mode: {modeDesc} | Exhumed Boulders: {_sim.ExhumedBoulderCount}/{_geology.BuriedBoulders.Count} | MORFAC: {morfacDesc} | Time: {timeScale:F0}x | FPS {Engine.GetFramesPerSecond():F0} | Step {st.LastStepMs:F2} ms{pauseTag}\n" +
                $"Blocks: {st.AwakeBlocks} active / {sleeping} sleeping | Particles: {_particles.ActiveParticleCount} | Tool: {toolDesc}\n" +
                $"RMB+WASD Fly | M Mode | C MORFAC | T Time | W Weather | N Season | 1-5 Tool | R/G Log | P Pause | V Debug | Space Reset";
        }
        else
        {
            _hudLabel.Text =
                $"Mode: {modeDesc} | FPS {Engine.GetFramesPerSecond():F0} | Step {st.LastStepMs:F2} ms | Sim {st.SimTimeSeconds:F1} s{pauseTag}\n" +
                $"Blocks: {st.AwakeBlocks} active / {sleeping} sleeping | Particles: {_particles.ActiveParticleCount} (emitters: {_particles.LastEmitterCount})\n" +
                $"Inflow Q: {_inflowDischargeM3PerSec:F2} m³/s | Tool: {toolDesc}\n" +
                $"RMB+WASD Fly | M Mode | 1-5 Tool | R Rotate | G Gap | [/] Q | P Pause | V Debug | Space Reset";
        }
    }

    private void ParseCommandLineArgs()
    {
        string[] args = OS.GetCmdlineUserArgs();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == "--live-bridge")
            {
                int port = 19847;
                if (i + 1 < args.Length && int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                    port = parsed;
                _bridge = new LiveBridgeServer(this, port);
                break;
            }
            if (arg.StartsWith("--live-bridge=", StringComparison.OrdinalIgnoreCase))
            {
                int port = 19847;
                if (int.TryParse(arg.Substring("--live-bridge=".Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                    port = parsed;
                _bridge = new LiveBridgeServer(this, port);
                break;
            }
        }
    }

    private static double GetDoubleOrDefault(JsonElement root, string name, double fallback)
        => root.TryGetProperty(name, out JsonElement el) && el.TryGetDouble(out double val) ? val : fallback;
}
