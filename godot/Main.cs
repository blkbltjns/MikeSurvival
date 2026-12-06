using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.Model;
using MikeSurvival.WalkSim;

namespace MikeSurvival.Godot;

/// <summary>The dev walk playground's root. Builds the 1.6 km rolling
/// multi-terrain route, translates interactive controls into World activities
/// and Body acts (pack weight, water can, eating, jumping, resting, sleeping,
/// cruise, time speed, weather), steps the real model, and repaints the scene
/// and HUD.</summary>
public partial class Main : Node2D
{
    /// <summary>World scale: 1 metre is 44 pixels.</summary>
    private const float PixelsPerMetrePx = 44.0f;

    /// <summary>How far above the survivor's feet the camera looks.</summary>
    private const float CameraAboveFeetPx = 124.0f;

    private static readonly PixelsPerMetre DrawScale =
        PixelsPerMetre.Create(PixelsPerMetrePx);

    private const float BaseGroundY = 400.0f;
    private const float GroundOverrunPx = 1200.0f;
    private const float WalkCycleMetres = 1.4f;
    private const float WalkPhasePerPx =
        (float)(2.0 * Math.PI / (WalkCycleMetres * PixelsPerMetrePx));
    private const float WalkSwingPerSec = 6.0f;
    private const double MaxFrameSec = 0.5;
    private const double RowWorldSeconds = 15.0 * 60.0;
    private const double CarryKg = 20.0;
    private const double MealKcal = 600.0;
    private const double DrinkWaterL = 0.5;
    private const double ElectrolyteSodiumKg = 0.0005; // 500 mg Na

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

    private static readonly string[] TerrainSurfaces =
        { "grass", "dirt", "rock", "snow", "gravel", "road", "sand", "mud" };

    private const float CustomRouteLengthMeters = 1600f;
    private const float SlopeStepPct = 2f;
    private const float MinSlopePct = -16f;
    private const float MaxSlopePct = 16f;

    /// <summary>1.6 km rolling multi-terrain route mixing all eight surfaces and
    /// steep climbs/descents frequently (first slope at 20 m; every surface within
    /// the first 500 m).</summary>
    private static readonly (float LengthM, float GradePct, string Surface)[]
        RouteSegments =
    {
        (20f, 0f, "grass"),
        (50f, 7f, "dirt"),
        (70f, 12f, "rock"),
        (60f, 5f, "snow"),
        (75f, -11f, "rock"),
        (55f, -6f, "gravel"),
        (50f, -4f, "sand"),
        (50f, 0f, "mud"),
        (70f, 0f, "road"),
        (60f, 6f, "grass"),
        (65f, 9f, "dirt"),
        (80f, -8f, "gravel"),
        (55f, -3f, "mud"),
        (95f, 14f, "rock"),
        (80f, 6f, "snow"),
        (90f, -12f, "rock"),
        (65f, -7f, "dirt"),
        (60f, -4f, "sand"),
        (60f, 0f, "grass"),
        (85f, -2f, "road"),
        (65f, 8f, "gravel"),
        (75f, 10f, "snow"),
        (85f, -10f, "dirt"),
        (80f, -5f, "grass"),
    };

    private World _world = null!;
    private readonly SessionRecorder _recorder = new SessionRecorder();
    private readonly Dictionary<Key, bool> _keyWasDown = new Dictionary<Key, bool>();

    private double _timeScale = 1.0;
    private int _timeScaleIndex;
    private bool _paused;
    private int _presetIndex = 2;
    private int _packIndex;
    private int _clothingIndex = 1;
    private double _tempOffsetC;
    private bool _carrying;
    private bool _cruise;
    private double _cruiseDir = 1.0;
    private double _faceDir;
    private int _weatherIndex;
    private bool _customTerrainActive;
    private int _customSurfaceIndex;
    private float _customGradePct;
    private string _notice = "";
    private double _noticeTimerSec;

    private string _shotPath = "";
    private int _shotFrames = 90;
    private int _shotFrame;

    private string _intent = "";
    private bool _intentChosen;
    private double _lastRowWorldSeconds;

    private Vector2[] _groundPoints = Array.Empty<Vector2>();
    private Vector2[] _drawGroundPoints = Array.Empty<Vector2>();
    private readonly Backdrop _backdrop = new Backdrop();
    private readonly SkyLayer _sky = new SkyLayer();
    private readonly GroundRenderer _ground = new GroundRenderer();
    private readonly GroundShadow _shadow = new GroundShadow();
    private readonly GroundProps _groundProps = new GroundProps();
    private readonly Foreground _foreground = new Foreground();
    private readonly Grade _grade = new Grade();
    private readonly WeatherLayer _weatherScene = new WeatherLayer();
    private Node2D _player = new Node2D();
    private PlayerFigure _figure = null!;
    private WalkHud _hud = new WalkHud();
    private AudioController _audio = new AudioController();
    private float _prevPlayerX;

    private WeatherState _weather = WeatherState.Clear;
    private float _windPhase;
    private Dictionary<string, string> _args = new Dictionary<string, string>();

    public override void _Ready()
    {
        ParseArgs();
        RenderingServer.SetDefaultClearColor(Palette.At(6.0).SkyHorizon);
        BuildWorld();
        BuildSky();
        BuildBackdrop();
        BuildGround();
        BuildPlayer();
        _foreground.Build();
        AddChild(_foreground);
        AddChild(_grade);
        BuildWeather();
        _hud.Layer = 10;
        AddChild(_hud);
        _hud.Initialize(GetViewport().GetVisibleRect().Size, _world.Route);
        AddChild(_audio);
        if (_args.TryGetValue("--scale", out string scaleText)
            && int.TryParse(scaleText, out int scaleIndex))
            ScaleTime(Math.Clamp(scaleIndex, 0, TimeScales.Length - 1)
                - _timeScaleIndex);
        if (_args.TryGetValue("--autowalk", out string presetText)
            && int.TryParse(presetText, out int presetIndex))
            _presetIndex = Math.Clamp(presetIndex, 0,
                PacePresets.Ordered.Length - 1);
        _recorder.Open();
        RefreshIntent();
        JumpToHour();
        _lastRowWorldSeconds = Readout().ElapsedWorldSeconds;
        if (_args.TryGetValue("--shot", out string shotPath))
        {
            _shotPath = shotPath;
            if (_args.TryGetValue("--shot-frames", out string framesText)
                && int.TryParse(framesText, out int frames))
                _shotFrames = frames;
        }
        if (_args.ContainsKey("--stats"))
            _hud.SetInspectorOpen(true);
        _hud.Update(Readout(), _timeScale, _paused, _cruise, PresetName(),
            _weather.Describe(), _notice, 0.0);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton mb && mb.Pressed)
        {
            if (mb.ButtonIndex == MouseButton.WheelUp)
                ScaleTime(1);
            else if (mb.ButtonIndex == MouseButton.WheelDown)
                ScaleTime(-1);
        }
    }

    private void JumpToHour()
    {
        if (!_args.TryGetValue("--hour", out string hourText)
            || !double.TryParse(hourText, out double hour)) return;
        double NowHours = _world.HourOfDay.Hours().ToDisplayDouble();
        double RemainingSec = ((hour - NowHours) % 24.0 + 24.0) % 24.0 * 3600.0;
        while (RemainingSec > 0.5)
        {
            double ChunkSec = Math.Min(RemainingSec, 300.0);
            _world.Advance(Second.Create(ChunkSec));
            RemainingSec -= ChunkSec;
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

    private void BuildWorld()
    {
        var stretches = new List<Stretch>();
        foreach ((float LengthM, float GradeValue, string Surface) in RouteSegments)
            stretches.Add(new Stretch(Meter.Create(LengthM),
                GradePct.Pct(GradeValue), Surface));
        var route = new Route(stretches);
        _world = new World(route, WorldSeconds.Seconds(0.25))
        {
            // Start in real-survival mode (meals-only + real hydration) so food,
            // heat, water, sodium, and cardio can all be felt live; F toggles ambient mode.
            FoodFraction = FoodFraction.Fraction(0.0),
            AmbientHydration = false,
        };
        ApplyClothingPreset();
        if (_args.TryGetValue("--start-m", out string startText)
            && double.TryParse(startText, out double startM))
        {
            Meter Start = Meter.Create(startM < 0.0 ? 0.0 : startM);
            _world.State.PositionMeters = Start > route.TotalMeters
                ? route.TotalMeters : Start;
        }
    }

    public override void _Process(double delta)
    {
        if (_noticeTimerSec > 0.0)
        {
            _noticeTimerSec -= delta;
            if (_noticeTimerSec <= 0.0) _notice = "";
        }

        bool autowalk = _args.ContainsKey("--autowalk");
        if (!autowalk) ReadControls();
        else _faceDir = 1.0;

        if (_cruise && _world.AtRouteEnd && _world.CurrentActivity is Idling)
        {
            // In cruise mode, turn around at either end so multi-hour testing
            // runs continuously without manual ping-ponging.
            _cruiseDir = _world.State.PositionMeters >= _world.Route.TotalMeters
                ? -1.0 : 1.0;
            _faceDir = _cruiseDir;
            _intentChosen = true;
        }

        RefreshIntent();
        UpdateWorldEnvironment();

        if (!_paused)
            _world.Advance(Second.Create(Math.Min(delta, MaxFrameSec) * _timeScale));

        WorldReadout readout = Readout();
        PlaceFigure();
        _figure.Carrying = _carrying;
        _figure.PackKg = CurrentPackKg();
        _figure.IsSleeping = readout.IsSleeping;
        _figure.IsResting = readout.IsResting;
        if (_faceDir != 0.0) _figure.Facing = _faceDir;
        _figure.QueueRedraw();

        if (readout.ElapsedWorldSeconds - _lastRowWorldSeconds >= RowWorldSeconds)
        {
            _lastRowWorldSeconds = readout.ElapsedWorldSeconds;
            _recorder.Row(readout);
        }
        if (_recorder.Opened && JustPressed(Key.L))
        {
            _recorder.WriteNow(readout);
            ShowNotice("wrote session log row");
        }

        _hud.Update(readout, _timeScale, _paused, _cruise, PresetName(),
            _weather.Describe(), _notice, delta);
        _audio.UpdateAudio(readout, _weather, _windPhase, _timeScale, _paused, delta);
        UpdateScene(readout, _paused ? 0.0 : delta);

        if (_shotPath.Length > 0 && ++_shotFrame >= _shotFrames)
            SaveShotAndQuit();
    }

    private async void SaveShotAndQuit()
    {
        string Path = _shotPath;
        _shotPath = "";
        await ToSignal(RenderingServer.Singleton,
            RenderingServer.SignalName.FramePostDraw);
        Image Shot = GetViewport().GetTexture().GetImage();
        Shot.SavePng(Path);
        GetTree().Quit();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest)
        {
            _recorder.Dispose();
            GetTree().Quit();
        }
    }

    private double CurrentPackKg() => PackPresetsKg[_packIndex];

    private WorldReadout Readout() => WorldReadout.Read(_world,
        LoadKg.From(Kilogram.Create(_carrying ? CarryKg : 0.0)),
        LoadKg.From(Kilogram.Create(CurrentPackKg())));

    private void RefreshIntent()
    {
        string wanted = IntentSignature();
        if (wanted == _intent && !_intentChosen)
            return;
        _intent = wanted;
        _intentChosen = false;

        LoadKg carry = LoadKg.From(Kilogram.Create(_carrying ? CarryKg : 0.0));
        LoadKg pack = LoadKg.From(Kilogram.Create(CurrentPackKg()));
        if (_faceDir == 0.0)
            _world.SetIntent(new Idling(carry));
        else
            _world.SetIntent(new Locomotion(
                MikeSurvival.Model.SpeedMps.Create(Meter.Create(PresetSpeedMps()),
                    Second.Create(1.0)),
                _faceDir > 0.0 ? 1 : -1, carry, pack));
    }

    private string IntentSignature()
        => $"{_faceDir:0}|{_presetIndex}|{_packIndex}|{_carrying}";

    private void PlaceFigure()
    {
        float x = _world.PositionMeters.Pixels(DrawScale);
        float y = SurfaceYAt(x);
        _player.Position = new Vector2(x, y);

        float travelledPx = x - _prevPlayerX;
        bool walking = _world.CurrentActivity.Moves
            && _world.CreditedSpeedMps > SpeedMps.Zero && !_paused;
        if (walking && MathF.Abs(travelledPx) > 0.01f)
        {
            _figure.WalkPhase = WrapPhase(
                _figure.WalkPhase + travelledPx * WalkPhasePerPx);
            _figure.WalkSwingAmount = Mathf.MoveToward(_figure.WalkSwingAmount, 1.0f,
                WalkSwingPerSec * (float)GetProcessDeltaTime());
        }
        else
        {
            _figure.WalkSwingAmount = Mathf.MoveToward(_figure.WalkSwingAmount, 0.0f,
                WalkSwingPerSec * (float)GetProcessDeltaTime());
        }
        _prevPlayerX = x;
    }

    private void ReadControls()
    {
        if (JustPressed(Key.Escape))
        {
            _recorder.Dispose();
            GetTree().Quit();
            return;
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
        if (JustPressed(Key.P))
        {
            _packIndex = (_packIndex + 1) % PackPresetsKg.Length;
            _intentChosen = true;
            _audio.PlayCloth();
            ShowNotice(CurrentPackKg() > 0.5
                ? $"pack: {CurrentPackKg():0} kg" : "pack removed");
        }
        if (JustPressed(Key.C))
        {
            _carrying = !_carrying;
            _intentChosen = true;
            ShowNotice(_carrying ? "picked up 20 kg water can" : "set water can down");
        }
        if (JustPressed(Key.E))
        {
            PerformResult ate = _world.Body.Perform(new Eat(EnergyKcal.Kcal(Fraction.Of(MealKcal))));
            if (ate.Performed) _audio.PlayEat();
            ShowNotice(ate.Performed ? $"ate {MealKcal:0} kcal meal" : ate.RefusalReason);
        }
        bool pressedD = JustPressed(Key.D);
        if (pressedD)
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
            _world.FoodFraction = nowAmbient
                ? FoodFraction.Full : FoodFraction.Fraction(0.0);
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
        if (JustPressed(Key.W))
        {
            _weatherIndex = (_weatherIndex + 1) % WeatherCycle.Length;
            WeatherKind kind = WeatherCycle[_weatherIndex];
            _weather = new WeatherState(kind, kind == WeatherKind.Clear ? 0f : 0.65f);
            ShowNotice($"weather: {_weather.Describe()}");
        }
        if (JustPressed(Key.B))
        {
            if (Input.IsKeyPressed(Key.Shift))
            {
                ResetToMixedRoute();
            }
            else
            {
                EnsureCustomTerrainInitialized();
                _customSurfaceIndex = (_customSurfaceIndex + 1) % TerrainSurfaces.Length;
                ApplyCustomTerrain($"biome: {TerrainSurfaces[_customSurfaceIndex]} (grade {_customGradePct:+0;-0;0}%) · N for mixed route");
            }
        }
        if (JustPressed(Key.Up))
        {
            EnsureCustomTerrainInitialized();
            _customGradePct = Math.Clamp(_customGradePct + SlopeStepPct, MinSlopePct, MaxSlopePct);
            ApplyCustomTerrain($"slope: {_customGradePct:+0;-0;0}% ({TerrainSurfaces[_customSurfaceIndex]}) · N for mixed route");
        }
        if (JustPressed(Key.Down))
        {
            EnsureCustomTerrainInitialized();
            _customGradePct = Math.Clamp(_customGradePct - SlopeStepPct, MinSlopePct, MaxSlopePct);
            ApplyCustomTerrain($"slope: {_customGradePct:+0;-0;0}% ({TerrainSurfaces[_customSurfaceIndex]}) · N for mixed route");
        }
        if (JustPressed(Key.N))
        {
            ResetToMixedRoute();
        }

        if (JustPressed(Key.Key1)) SetPreset(0);
        if (JustPressed(Key.Key2)) SetPreset(1);
        if (JustPressed(Key.Key3)) SetPreset(2);
        if (JustPressed(Key.Key4)) SetPreset(3);
        if (JustPressed(Key.Key5)) SetPreset(4);

        if (JustPressed(Key.T))
        {
            _cruise = !_cruise;
            if (_cruise && _presetIndex == 0) _presetIndex = 2;
            _faceDir = _cruise ? _cruiseDir : 0.0;
            _intentChosen = true;
            ShowNotice(_cruise ? "cruise walk on" : "cruise walk off");
        }

        if (JustPressed(Key.Z))
        {
            _cruise = false;
            GiveIntent(new SleepingUntil(_world.HourOfDay.HoursLater(WorldHours.Hours(8.0)),
                LoadKg.From(Kilogram.Create(_carrying ? CarryKg : 0.0))));
            ShowNotice("sleeping 8 hours");
        }
        if (JustPressed(Key.R))
        {
            _cruise = false;
            GiveIntent(new RestingUntil(GroupKind.Legs, ReserveTankPct.Pct(60.0)));
            ShowNotice("resting until legs tank reaches 60%");
        }

        if (JustPressed(Key.Equal) || JustPressed(Key.KpAdd)) ScaleTime(1);
        if (JustPressed(Key.Minus) || JustPressed(Key.KpSubtract)) ScaleTime(-1);

        bool left = Input.IsKeyPressed(Key.A) || Input.IsKeyPressed(Key.Left);
        bool right = Input.IsKeyPressed(Key.D) || Input.IsKeyPressed(Key.Right);
        if (JustPressed(Key.A) || pressedD
            || JustPressed(Key.Left) || JustPressed(Key.Right))
        {
            _cruise = false;
            _intentChosen = true;
        }
        if (left && !right)
        {
            _faceDir = -1.0;
            _cruiseDir = -1.0;
        }
        else if (right && !left)
        {
            _faceDir = 1.0;
            _cruiseDir = 1.0;
        }
        else if (_cruise)
        {
            _faceDir = _cruiseDir;
        }
        else
        {
            _faceDir = 0.0;
        }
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
        // Diurnal air-temperature swing: ~4 °C cooler at 04:00, ~4 °C warmer at 15:00.
        double diurnalC = 4.0 * Math.Cos(2.0 * Math.PI * (hour - 15.0) / 24.0);
        // Daylight solar load peaking around 600 W/m² at noon on a clear day.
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

    private void ShowNotice(string text)
    {
        _notice = text;
        _noticeTimerSec = 2.6;
    }

    private void GiveIntent(Activity activity)
    {
        _faceDir = 0.0;
        _world.SetIntent(activity);
        _intent = IntentSignature();
        _intentChosen = false;
    }

    private void SetPreset(int index)
    {
        if (index == _presetIndex) return;
        _presetIndex = index;
        _intentChosen = true;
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
        _timeScaleIndex = Math.Clamp(_timeScaleIndex + direction, 0,
            TimeScales.Length - 1);
        _timeScale = TimeScales[_timeScaleIndex];
    }

    private double PresetSpeedMps() => PacePresets.Ordered[_presetIndex].SpeedMps;
    private string PresetName() => PacePresets.Ordered[_presetIndex].Name;

    private float SurfaceYAt(float x)
    {
        for (int i = 0; i + 1 < _groundPoints.Length; i++)
        {
            Vector2 from = _groundPoints[i];
            Vector2 to = _groundPoints[i + 1];
            if (x >= from.X && x <= to.X)
            {
                float span = to.X - from.X;
                return Mathf.Lerp(from.Y, to.Y,
                    span <= 0.0f ? 0.0f : (x - from.X) / span);
            }
        }
        return x <= _groundPoints[0].X ? _groundPoints[0].Y
            : _groundPoints[_groundPoints.Length - 1].Y;
    }

    private void BuildGround()
    {
        var points = new List<Vector2>();
        Route route = _world.Route;
        for (int i = 0; i < route.Stretches.Count; i++)
        {
            Meter At = route.StartOfStretch(i);
            points.Add(new Vector2(At.Pixels(DrawScale),
                BaseGroundY - route.ElevationAt(At).Pixels(DrawScale)));
        }
        Meter End = route.TotalMeters;
        points.Add(new Vector2(End.Pixels(DrawScale),
            BaseGroundY - route.ElevationAt(End).Pixels(DrawScale)));
        _groundPoints = points.ToArray();

        var drawn = new List<Vector2>
        {
            new Vector2(_groundPoints[0].X - GroundOverrunPx, _groundPoints[0].Y),
        };
        drawn.AddRange(_groundPoints);
        drawn.Add(new Vector2(_groundPoints[_groundPoints.Length - 1].X
            + GroundOverrunPx, _groundPoints[_groundPoints.Length - 1].Y));
        _drawGroundPoints = drawn.ToArray();

        _ground.Build(_world.Route, _drawGroundPoints, PixelsPerMetrePx);
        if (_ground.GetParent() is null) AddChild(_ground);
        if (_shadow.GetParent() is null) AddChild(_shadow);

        _groundProps.Build(_drawGroundPoints, PixelsPerMetrePx);
        if (_groundProps.GetParent() is null) AddChild(_groundProps);
        _ground.QueueRedraw();
        _groundProps.QueueRedraw();
    }

    private void EnsureCustomTerrainInitialized()
    {
        if (_customTerrainActive) return;
        _customTerrainActive = true;
        int found = Array.IndexOf(TerrainSurfaces, (_world.SurfaceName ?? "grass").ToLowerInvariant());
        _customSurfaceIndex = found >= 0 ? found : 0;
        double liveGrade = Readout().LiveGradePct;
        _customGradePct = (float)Math.Clamp(Math.Round(liveGrade / SlopeStepPct) * SlopeStepPct, MinSlopePct, MaxSlopePct);
    }

    private void ApplyCustomTerrain(string noticeText)
    {
        string surface = TerrainSurfaces[_customSurfaceIndex];
        var route = new Route(new[]
        {
            new Stretch(Meter.Create(CustomRouteLengthMeters),
                GradePct.Pct(_customGradePct), surface),
        });
        ApplyRouteLive(route);
        ShowNotice(noticeText);
    }

    private void ResetToMixedRoute()
    {
        bool wasCustom = _customTerrainActive;
        _customTerrainActive = false;
        var stretches = new List<Stretch>(RouteSegments.Length);
        foreach ((float LengthM, float GradeValue, string Surface) in RouteSegments)
            stretches.Add(new Stretch(Meter.Create(LengthM),
                GradePct.Pct(GradeValue), Surface));
        ApplyRouteLive(new Route(stretches));
        ShowNotice(wasCustom ? "route: mixed rolling terrain" : "route: already on mixed terrain");
    }

    private void ApplyRouteLive(Route newRoute)
    {
        _world.ReplaceRoute(newRoute);
        BuildGround();
        _hud.SetRoute(newRoute);
        PlaceFigure();
        _backdrop.Position = new Vector2(0f, _player.Position.Y);
    }

    private void BuildPlayer()
    {
        _figure = new PlayerFigure();
        _player.AddChild(_figure);

        var camera = new Camera2D { PositionSmoothingEnabled = false };
        camera.Position = new Vector2(0f, -CameraAboveFeetPx);
        _player.AddChild(camera);

        _player.Position = new Vector2(
            _world.PositionMeters.Pixels(DrawScale), BaseGroundY);
        _prevPlayerX = _player.Position.X;
        AddChild(_player);
        camera.MakeCurrent();
        _backdrop.Position = new Vector2(0f, _player.Position.Y);
    }

    private void BuildSky()
    {
        var SkyCanvas = new CanvasLayer { Layer = -20 };
        SkyCanvas.AddChild(_sky);
        AddChild(SkyCanvas);
    }

    private void BuildBackdrop()
    {
        _backdrop.Build();
        AddChild(_backdrop);
    }

    private void BuildWeather()
    {
        WeatherKind Kind = WeatherKind.Clear;
        if (_args.TryGetValue("--weather", out string name))
            Kind = name.ToLowerInvariant() switch
            {
                "wind" => WeatherKind.Wind,
                "rain" => WeatherKind.Rain,
                "snow" => WeatherKind.Snow,
                "storm" => WeatherKind.Storm,
                _ => WeatherKind.Clear,
            };
        _weatherIndex = Array.IndexOf(WeatherCycle, Kind);
        if (_weatherIndex < 0) _weatherIndex = 0;
        float Intensity = Kind == WeatherKind.Clear ? 0f : 0.6f;
        if (_args.TryGetValue("--weather-intensity", out string intensityText)
            && float.TryParse(intensityText, out float parsed))
            Intensity = Mathf.Clamp(parsed, 0f, 1f);
        _weather = new WeatherState(Kind, Intensity);
        _weatherScene.Build();
        var Canvas = new CanvasLayer { Layer = 4 };
        Canvas.AddChild(_weatherScene);
        AddChild(Canvas);
    }

    private void UpdateScene(WorldReadout readout, double delta)
    {
        double Hour = readout.HourOfDay;
        Palette.Key Look = Palette.At(Hour, _weather.Overcast);
        Vector2 ViewSize = GetViewport().GetVisibleRect().Size;

        _windPhase += (float)delta * (0.7f + 1.1f * _weather.Wind);
        float WindStrength = _weather.Wind
            * (0.70f + 0.30f * MathF.Sin(_windPhase * 0.31f));

        _sky.Update(Hour, Look, _player.Position.X, ViewSize);
        _backdrop.Position = new Vector2(0f, _player.Position.Y);
        _backdrop.Update(_player.Position.X, Hour, Look, ViewSize.X);
        _weatherScene.Update(Look, ViewSize, delta, _weather, _windPhase);

        _ground.Update(Hour, Look, _player.Position.X, ViewSize.X);
        _shadow.Update(_player.Position.X,
            _ground.SurfaceYAt(_player.Position.X), Hour);
        _groundProps.Update(Look, _windPhase, WindStrength,
            _player.Position.X, ViewSize.X);
        _foreground.Update(_player.Position.X, Look, ViewSize.Y, _windPhase,
            WindStrength);
        _grade.Update(Look);

        _figure.Look = Look;
        _figure.SunSide = Palette.Azimuth(Hour) >= 0.5 ? 1f : -1f;
        _figure.GradePct = readout.ActualGradePct;
        _figure.LegsStrengthFrac = readout.LegsStrengthPct / 100.0;
        _figure.PaceKmh = readout.CreditedPaceKmh;
        _figure.OutOfFuel = readout.OutOfFuel;
    }

    private static float WrapPhase(float phase)
    {
        if (phase is > 1024.0f or < -1024.0f)
            phase %= MathF.PI * 2.0f;
        return phase;
    }
}
