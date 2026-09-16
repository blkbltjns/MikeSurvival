using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.Model;
using MikeSurvival.WalkSim;

namespace MikeSurvival.Godot;

/// <summary>The dev walk playground's root, over the world model. The scene
/// builds the strip from the world's own route — the drawn profile is the
/// route's elevations, so the ground the figure stands on and the ground the
/// body is billed for are one thing — reads the controls into an activity,
/// hands the world the frame's real seconds, and repaints the HUD from a read
/// of the world and the body.
///
/// The world owns time and position: it bills the body in fixed world steps,
/// lands steps exactly on the events between them (the ground changing
/// underfoot, the route running out, the hour a sleep ends at), and moves the
/// survivor by the pace the body was credited. The dev time scale multiplies
/// how fast real seconds reach the world; it never changes the step. A stall
/// (window drag, breakpoint) is clamped, so the world never leaps.
///
/// The figure is a view: it stands where the world's read puts it, walks a
/// cycle driven by the distance the world billed, and eases to stillness when
/// it stops. The camera is locked to it, so the world streams past.</summary>
public partial class Main : Node2D
{
    /// <summary>World scale: 1 metre is 24 pixels.</summary>
    private const float PixelsPerMetrePx = 24.0f;

    /// <summary>The draw scale, as the model's own display unit.</summary>
    private static readonly PixelsPerMetre DrawScale =
        PixelsPerMetre.Create(PixelsPerMetrePx);

    private const float BaseGroundY = 400.0f;

    /// <summary>The drawn ground runs this many pixels flat past both ends of
    /// the strip, so the camera locked to the survivor never shows a void at
    /// the ends.</summary>
    private const float GroundOverrunPx = 1200.0f;

    /// <summary>A darker soil band this many pixels deep just under the
    /// surface line, so the grade reads at a glance.</summary>
    private const float TopsoilPx = 14.0f;

    /// <summary>One full walk cycle per this many metres travelled.</summary>
    private const float WalkCycleMetres = 1.4f;

    /// <summary>Walk-cycle radians per pixel of travel.</summary>
    private const float WalkPhasePerPx =
        (float)(2.0 * Math.PI / (WalkCycleMetres * PixelsPerMetrePx));

    /// <summary>How fast the walk cycle eases in and out, per second.</summary>
    private const float WalkSwingPerSec = 6.0f;

    /// <summary>The real seconds one frame may hand the world. A stall —
    /// window drag, breakpoint, GC pause — reports one huge delta; clamping it
    /// pauses the dev clock instead of dumping a pile of world time in at
    /// once. Real hitches stay under the clamp, so they still catch up.</summary>
    private const double MaxFrameSec = 0.5;

    /// <summary>How much world time passes between session-log rows.</summary>
    private const double RowWorldSeconds = 15.0 * 60.0;

    /// <summary>The one-hand water can, the timeline's carry act.</summary>
    private const double CarryKg = 20.0;

    private static readonly double[] TimeScales =
        { 1.0, 2.0, 5.0, 10.0, 20.0, 60.0, 120.0 };

    private static readonly Color SkyColor = new Color(0.62f, 0.70f, 0.80f);
    private static readonly Color SurfaceLineColor =
        new Color(0.80f, 0.73f, 0.58f);
    private static readonly Color EarthColor = new Color(0.40f, 0.31f, 0.22f);
    private static readonly Color TopsoilColor = new Color(0.32f, 0.25f, 0.17f);

    /// <summary>The test strip: flat road, a hill up, a descent, then a long
    /// flat — lengths in metres, grades in percent. The dev walk's own ground,
    /// built into the world's route at startup.</summary>
    private static readonly (float LengthM, float GradePct)[] RouteSegments =
    {
        (100f, 0f),
        (60f, 8f),
        (80f, -6f),
        (200f, 0f),
    };

    /// <summary>The surface the dev strip is billed as: a listed surface
    /// whose factor and cap match the neutral fallback, so the strip tests
    /// grade and pace rather than terrain.</summary>
    private const string SurfaceName = "road";
    private World _world = null!;
    private readonly SessionRecorder _recorder = new SessionRecorder();
    private readonly Dictionary<Key, bool> _keyWasDown = new Dictionary<Key, bool>();

    private double _timeScale = 1.0;
    private int _timeScaleIndex = 0;
    private int _presetIndex = 2;
    private bool _carrying;
    private double _faceDir;

    /// <summary>What the survivor has been asked to do, as a signature: the
    /// world is only given a new intent when this changes or a fresh decision
    /// is made, so a held key does not commit the pending time every frame.</summary>
    private string _intent = "";

    /// <summary>Whether this frame made a decision the world should hear —
    /// a key pressed, a preset chosen, the can picked up. A held key is not a
    /// decision, and neither is the world finishing what it was told to do.</summary>
    private bool _intentChosen;

    /// <summary>The world time the last session-log row was written at.</summary>
    private double _lastRowWorldSeconds;

    private Vector2[] _groundPoints = Array.Empty<Vector2>();
    private Vector2[] _drawGroundPoints = Array.Empty<Vector2>();
    private readonly RidgeLayer _ridge = new RidgeLayer();
    private readonly GroundProps _groundProps = new GroundProps();
    private Node2D _player = new Node2D();
    private PlayerFigure _figure = new PlayerFigure();
    private WalkHud _hud = new WalkHud();
    private float _prevPlayerX;

    private Dictionary<string, string> _args = new Dictionary<string, string>();

    public override void _Ready()
    {
        ParseArgs();
        RenderingServer.SetDefaultClearColor(SkyColor);
        BuildWorld();
        BuildRidge();
        BuildGround();
        BuildPlayer();
        AddChild(_hud);
        _hud.Initialize(GetViewport().GetVisibleRect().Size);
        if (_args.TryGetValue("--scale", out string scaleText)
            && int.TryParse(scaleText, out int scaleIndex))
            ScaleTime(Math.Clamp(scaleIndex, 0, TimeScales.Length - 1)
                - _timeScaleIndex);
        if (_args.TryGetValue("--autowalk", out string presetText)
            && int.TryParse(presetText, out int presetIndex))
            _presetIndex = Math.Clamp(presetIndex, 0,
                PacePresets.Ordered.Length - 1);
        _lastRowWorldSeconds = WorldReadout.Read(_world, LoadKg.Zero)
            .ElapsedWorldSeconds;
        _recorder.Open();
        RefreshIntent();
        _hud.Update(Readout(), _timeScale, PresetName(), 0.0);
    }

    /// <summary>Reads the dev headless flags off the command line: OS.GetCmdlineUserArgs
    /// carries them only after a "--" separator; the editor run supplies none.
    /// Unknown flags are ignored.</summary>
    private void ParseArgs()
    {
        string[] raw = OS.GetCmdlineUserArgs();
        for (int i = 0; i < raw.Length; i++)
        {
            string arg = raw[i];
            if (!arg.StartsWith("--")) continue;
            int eq = arg.IndexOf('=');
            if (eq > 0) _args[arg[..eq]] = arg[(eq + 1)..];
            else if (i + 1 < raw.Length && !raw[i + 1].StartsWith("--"))
                _args[arg] = raw[++i];
        }
    }

    /// <summary>Builds the world: the dev strip as a route, a fresh body, and
    /// the clock at 06:00. The strip's grades are the route's, so the drawn
    /// ground is the ground the body is billed for.</summary>
    private void BuildWorld()
    {
        var stretches = new List<Stretch>();
        foreach ((float LengthM, float GradeValue) in RouteSegments)
            stretches.Add(new Stretch(Meter.Create(LengthM),
                GradePct.Pct(GradeValue), SurfaceName));
        var route = new Route(stretches);
        _world = new World(route);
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
        bool autowalk = _args.ContainsKey("--autowalk");
        if (!autowalk) ReadControls();
        else _faceDir = 1.0;

        RefreshIntent();

        // The dev clock pauses on a stall: one frame hands the world at most
        // MaxFrameSec of real seconds, scaled by the DEV time scale. The world
        // bills whole steps out of what it is given, so the step never shrinks
        // to a frame and frames cannot change the outcome.
        _world.Advance(Second.Create(Math.Min(delta, MaxFrameSec) * _timeScale));

        PlaceFigure();
        _figure.Carrying = _carrying;
        _figure.Facing = _faceDir;
        _figure.QueueRedraw();

        WorldReadout readout = Readout();
        if (readout.ElapsedWorldSeconds - _lastRowWorldSeconds >= RowWorldSeconds)
        {
            _lastRowWorldSeconds = readout.ElapsedWorldSeconds;
            _recorder.Row(readout);
        }
        if (_recorder.Opened && JustPressed(Key.L)) _recorder.WriteNow(readout);

        _hud.Update(readout, _timeScale, PresetName(), delta);
        _ridge.Position = RidgePosition();
    }

    public override void _Notification(int what)
    {
        // The quit paths that do not pass through ReadControls — the window's
        // close button, the OS — still close the recorder cleanly.
        if (what == NotificationWMCloseRequest)
        {
            _recorder.Close();
            GetTree().Quit();
        }
    }

    private WorldReadout Readout() => WorldReadout.Read(_world,
        LoadKg.From(Kilogram.Create(_carrying ? CarryKg : 0.0)));

    /// <summary>Hands the world the survivor's intent when there is a decision
    /// to hand over: the world commits the pending time whenever it is given a
    /// new intent, which is right for a decision and wrong for a held key.
    /// An intent the world has finished — a walk that arrived — stays finished
    /// until the survivor decides something new.</summary>
    private void RefreshIntent()
    {
        string wanted = IntentSignature();
        if (wanted == _intent && !_intentChosen)
            return;
        _intent = wanted;
        _intentChosen = false;

        LoadKg carry = LoadKg.From(Kilogram.Create(_carrying ? CarryKg : 0.0));
        if (_faceDir == 0.0)
            _world.SetIntent(new Idling(carry));
        else
            _world.SetIntent(new Locomotion(
                MikeSurvival.Model.SpeedMps.Create(Meter.Create(PresetSpeedMps()),
                    Second.Create(1.0)),
                _faceDir > 0.0 ? 1 : -1, carry));
    }

    /// <summary>What the controls currently ask for, as one comparable line:
    /// direction, preset, and whether the can is up.</summary>
    private string IntentSignature()
        => $"{_faceDir:0}|{_presetIndex}|{_carrying}";

    /// <summary>Puts the figure where the world's read says the survivor is,
    /// on the drawn ground.</summary>
    private void PlaceFigure()
    {
        float x = _world.PositionMeters.Pixels(DrawScale);
        float y = SurfaceYAt(x);
        _player.Position = new Vector2(x, y - 22f);

        // The walk cycle runs on the distance the world billed and eases to
        // stillness when the walking stops.
        float travelledPx = x - _prevPlayerX;
        bool walking = _world.CurrentActivity.Moves
            && _world.CreditedSpeedMps > SpeedMps.Zero;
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
            _recorder.Close();
            GetTree().Quit();
            return;
        }
        if (JustPressed(Key.C))
        {
            _carrying = !_carrying;
            _intentChosen = true;
        }

        if (JustPressed(Key.Key1)) SetPreset(0);
        if (JustPressed(Key.Key2)) SetPreset(1);
        if (JustPressed(Key.Key3)) SetPreset(2);
        if (JustPressed(Key.Key4)) SetPreset(3);
        if (JustPressed(Key.Key5)) SetPreset(4);

        // Sleep and rest are activities like any other: the world ends them
        // on their own condition, and a movement key takes them back.
        if (JustPressed(Key.Z))
        {
            GiveIntent(new SleepingUntil(_world.HourOfDay.HoursLater(WorldHours.Hours(8.0)),
                LoadKg.From(Kilogram.Create(_carrying ? CarryKg : 0.0))));
        }
        if (JustPressed(Key.R))
            GiveIntent(new RestingUntil(GroupKind.Legs, ReserveTankPct.Pct(60.0)));

        if (JustPressed(Key.Equal) || JustPressed(Key.KpAdd)) ScaleTime(1);
        if (JustPressed(Key.Minus) || JustPressed(Key.KpSubtract)) ScaleTime(-1);

        bool left = Input.IsKeyPressed(Key.A) || Input.IsKeyPressed(Key.Left);
        bool right = Input.IsKeyPressed(Key.D) || Input.IsKeyPressed(Key.Right);
        if (JustPressed(Key.A) || JustPressed(Key.D)
            || JustPressed(Key.Left) || JustPressed(Key.Right))
            _intentChosen = true;
        if (left && !right) _faceDir = -1.0;
        else if (right && !left) _faceDir = 1.0;
        else _faceDir = 0.0;
    }

    /// <summary>An activity the survivor chose directly — sleep, rest — which
    /// the movement keys take back over. The intent in force is set to match,
    /// so the frame's own refresh does not immediately overrule it.</summary>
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
        _timeScaleIndex = Math.Clamp(_timeScaleIndex + direction, 0,
            TimeScales.Length - 1);
        _timeScale = TimeScales[_timeScaleIndex];
    }

    private double PresetSpeedMps() => PacePresets.Ordered[_presetIndex].SpeedMps;

    private string PresetName() => PacePresets.Ordered[_presetIndex].Name;

    /// <summary>The ground surface's y at x, lerped inside its segment; the
    /// strip's ends hold their edge value. The profile is the world's route,
    /// so this only reads the same geometry the body is billed for.</summary>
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

    /// <summary>Builds the drawn profile from the world's route: one point per
    /// stretch start, then the route's end, with each point's height the
    /// elevation the grades put the ground at.</summary>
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

        var ground = new Node2D();

        // The drawn ground runs flat past both ends of the strip so the
        // camera, locked to the survivor, never shows a void at the ends.
        var drawn = new List<Vector2>
        {
            new Vector2(_groundPoints[0].X - GroundOverrunPx, BaseGroundY),
        };
        drawn.AddRange(_groundPoints);
        drawn.Add(new Vector2(_groundPoints[_groundPoints.Length - 1].X
            + GroundOverrunPx, BaseGroundY));
        _drawGroundPoints = drawn.ToArray();

        // Earth fills under the whole profile — the hill's bump included —
        // so grade reads as slope, with a darker soil band hugging the
        // surface line.
        float deepY = BaseGroundY + 600.0f;
        var fillPoints = new List<Vector2>(_drawGroundPoints);
        fillPoints.Add(new Vector2(
            _drawGroundPoints[_drawGroundPoints.Length - 1].X, deepY));
        fillPoints.Add(new Vector2(_drawGroundPoints[0].X, deepY));
        ground.AddChild(new Polygon2D
        {
            Polygon = fillPoints.ToArray(),
            Color = EarthColor,
        });

        var bandPoints = new List<Vector2>(_drawGroundPoints);
        for (int i = _drawGroundPoints.Length - 1; i >= 0; i--)
            bandPoints.Add(new Vector2(_drawGroundPoints[i].X,
                _drawGroundPoints[i].Y + TopsoilPx));
        ground.AddChild(new Polygon2D
        {
            Polygon = bandPoints.ToArray(),
            Color = TopsoilColor,
        });

        ground.AddChild(new Line2D
        {
            Points = _drawGroundPoints,
            Width = 6.0f,
            DefaultColor = SurfaceLineColor,
        });
        AddChild(ground);

        // The surface's seeded features and the 100 m posts ride the drawn
        // profile, so the world's own scroll carries them past the camera.
        _groundProps.Build(_drawGroundPoints, PixelsPerMetrePx);
        AddChild(_groundProps);
    }

    private void BuildPlayer()
    {
        _figure = new PlayerFigure();
        _player.AddChild(_figure);

        // Locked to the survivor: no smoothing and no edge limits, so the
        // character sits at the centre of the view for the whole walk and the
        // world streams past.
        var camera = new Camera2D { PositionSmoothingEnabled = false };
        _player.AddChild(camera);

        _player.Position = new Vector2(
            _world.PositionMeters.Pixels(DrawScale), BaseGroundY - 22f);
        _prevPlayerX = _player.Position.X;
        AddChild(_player);
        // MakeCurrent requires the camera to be inside the tree; the player
        // goes in first so the call never fires on a tree-less camera.
        camera.MakeCurrent();
        _ridge.Position = RidgePosition();
    }

    /// <summary>The distant ridge behind the strip, added before the ground
    /// so the ground draws over its base.</summary>
    private void BuildRidge()
    {
        _ridge.Build();
        AddChild(_ridge);
    }

    /// <summary>The ridge follows the camera at a fraction of its speed:
    /// horizontally at the scroll factor, vertically locked to the view.</summary>
    private Vector2 RidgePosition() => new Vector2(
        _player.Position.X * (1.0f - RidgeLayer.ScrollFactor),
        _player.Position.Y);

    /// <summary>Folds the walk phase back into one turn once it has run far
    /// past a full turn.</summary>
    private static float WrapPhase(float phase)
    {
        if (phase is > 1024.0f or < -1024.0f)
            phase %= MathF.PI * 2.0f;
        return phase;
    }
}
