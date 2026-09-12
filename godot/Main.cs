using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.WalkSim;

namespace MikeSurvival.Godot;

/// <summary>The dev walk playground's root. Builds the side-view strip, the
/// survivor's figure and the HUD from code, reads the controls, feeds the
/// survivor's intent and the ground's grade into the WalkSim bridge, steps the
/// bridge one world-clock minute at a time on the dev time scale, and repaints
/// the HUD from the latest snapshot every frame. The camera is locked to the
/// survivor so the world streams past: the ground renders as a filled profile
/// under a distinct surface line with seeded surface features and 100 m posts,
/// a distant ridge scrolls behind at a fraction of the camera's speed, and the
/// figure walks with a distance-driven cycle.</summary>
public partial class Main : Node2D
{
    /// <summary>World scale: 1 metre is 24 pixels.</summary>
    private const float MetrePx = 24.0f;

    private const float BaseGroundY = 400.0f;
    private const float GravityPps2 = 900.0f;
    private const float PlayerMarginPx = 24.0f;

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
        (float)(2.0 * Math.PI / (WalkCycleMetres * MetrePx));

    /// <summary>How fast the walk cycle eases in and out, per second.</summary>
    private const float WalkAmpPerSec = 6.0f;

    /// <summary>One step is one world-clock minute: 60 real seconds awake, the
    /// harness timeline's step. The dev time scale multiplies how fast real
    /// seconds feed the accumulator, never the step size.</summary>
    private const double StepMinuteSec = 60.0;

    private static readonly double[] TimeScales =
        { 1.0, 2.0, 5.0, 10.0, 20.0, 60.0, 120.0 };

    private static readonly Color SkyColor = new Color(0.62f, 0.70f, 0.80f);
    private static readonly Color SurfaceLineColor =
        new Color(0.80f, 0.73f, 0.58f);
    private static readonly Color EarthColor = new Color(0.40f, 0.31f, 0.22f);
    private static readonly Color TopsoilColor = new Color(0.32f, 0.25f, 0.17f);

    /// <summary>The test strip: flat road, a hill up, a descent, then a long
    /// flat — lengths in metres, grades in percent.</summary>
    private static readonly (float LengthM, float GradePct)[] StripSegments =
    {
        (100f, 0f),
        (60f, 8f),
        (80f, -6f),
        (200f, 0f),
    };

    private readonly WalkSimulator _sim = new WalkSimulator();
    private readonly Dictionary<Key, bool> _keyWasDown = new Dictionary<Key, bool>();

    private double _timeScale = 1.0;
    private int _timeScaleIndex = 0;
    private int _presetIndex = 2;
    private double _faceDir = 0.0;
    private double _stepAccumSec = 0.0;

    private Vector2[] _groundPoints = Array.Empty<Vector2>();
    private Vector2[] _drawGroundPoints = Array.Empty<Vector2>();
    private readonly RidgeLayer _ridge = new RidgeLayer();
    private readonly TerrainDeco _deco = new TerrainDeco();
    private CharacterBody2D _player = new CharacterBody2D();
    private PlayerFigure _figure = new PlayerFigure();
    private WalkHud _hud = new WalkHud();
    private float _prevPlayerX;

    public override void _Ready()
    {
        RenderingServer.SetDefaultClearColor(SkyColor);
        BuildRidge();
        BuildGround();
        BuildPlayer();
        AddChild(_hud);
        _hud.Initialize(GetViewport().GetVisibleRect().Size);
        _hud.Update(_sim.Latest, _timeScale, PresetName(), _sim.Carrying);
    }

    public override void _Process(double delta)
    {
        ReadControls();

        double targetSpeedMps = 0.0;
        bool left = Input.IsKeyPressed(Key.A) || Input.IsKeyPressed(Key.Left);
        bool right = Input.IsKeyPressed(Key.D) || Input.IsKeyPressed(Key.Right);
        if (left && !right)
        {
            targetSpeedMps = PresetSpeedMps();
            _faceDir = -1.0;
        }
        else if (right && !left)
        {
            targetSpeedMps = PresetSpeedMps();
            _faceDir = 1.0;
        }
        else
        {
            _faceDir = 0.0;
        }

        _sim.SetTargetSpeedMps(targetSpeedMps);
        _sim.SetGradePct(GradeUnderPlayer());
        _figure.Carrying = _sim.Carrying;
        _figure.Facing = _faceDir;
        _figure.QueueRedraw();

        _stepAccumSec += delta * _timeScale;
        while (_stepAccumSec >= StepMinuteSec)
        {
            _sim.Step();
            _stepAccumSec -= StepMinuteSec;
        }

        _hud.Update(_sim.Latest, _timeScale, PresetName(), _sim.Carrying);
    }

    public override void _PhysicsProcess(double delta)
    {
        float velocityX = (float)(_sim.TargetSpeedMps * _faceDir) * MetrePx;
        Vector2 velocity = VelocityOfPlayer(velocityX, delta);
        _player.Velocity = velocity;
        _player.MoveAndSlide();
        float clampedX = Mathf.Clamp(_player.Position.X, PlayerMarginPx,
            _groundPoints[_groundPoints.Length - 1].X - PlayerMarginPx);
        _player.Position = new Vector2(clampedX, _player.Position.Y);

        // The walk cycle runs on the distance the body actually moved and
        // eases to still when the movement stops.
        float travelledPx = clampedX - _prevPlayerX;
        if (MathF.Abs(travelledPx) > 0.01f)
        {
            _figure.WalkPhase = WrapPhase(
                _figure.WalkPhase + travelledPx * WalkPhasePerPx);
            _figure.WalkAmp = Mathf.MoveToward(_figure.WalkAmp, 1.0f,
                WalkAmpPerSec * (float)delta);
        }
        else
        {
            _figure.WalkAmp = Mathf.MoveToward(_figure.WalkAmp, 0.0f,
                WalkAmpPerSec * (float)delta);
        }
        _prevPlayerX = clampedX;

        _ridge.Position = RidgePosition();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton button && button.Pressed)
        {
            if (button.ButtonIndex == MouseButton.WheelUp) ScaleTime(1);
            else if (button.ButtonIndex == MouseButton.WheelDown) ScaleTime(-1);
        }
    }

    private Vector2 VelocityOfPlayer(float velocityX, double delta)
    {
        float velocityY = _player.IsOnFloor()
            ? 0.0f
            : _player.Velocity.Y + GravityPps2 * (float)delta;
        return new Vector2(velocityX, velocityY);
    }

    private void ReadControls()
    {
        if (JustPressed(Key.Escape))
        {
            GetTree().Quit();
            return;
        }
        if (JustPressed(Key.C)) _sim.ToggleCarry();

        if (JustPressed(Key.Key1)) _presetIndex = 0;
        if (JustPressed(Key.Key2)) _presetIndex = 1;
        if (JustPressed(Key.Key3)) _presetIndex = 2;
        if (JustPressed(Key.Key4)) _presetIndex = 3;
        if (JustPressed(Key.Key5)) _presetIndex = 4;

        if (JustPressed(Key.Equal) || JustPressed(Key.KpAdd)) ScaleTime(1);
        if (JustPressed(Key.Minus) || JustPressed(Key.KpSubtract)) ScaleTime(-1);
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

    private double PresetSpeedMps() => PacePresetsMps.Ordered[_presetIndex].SpeedMps;

    private string PresetName() => PacePresetsMps.Ordered[_presetIndex].Name;

    /// <summary>The grade of the ground under the survivor, in percent,
    /// positive uphill in the direction of travel. Screen y runs down, so an
    /// uphill-to-the-right segment has a falling y and a positive grade.</summary>
    private double GradeUnderPlayer()
    {
        if (_faceDir == 0.0 || _groundPoints.Length < 2) return 0.0;
        float x = _player.Position.X;
        for (int i = 0; i + 1 < _groundPoints.Length; i++)
        {
            Vector2 from = _groundPoints[i];
            Vector2 to = _groundPoints[i + 1];
            if (x >= from.X && x <= to.X)
            {
                double slope = (to.Y - from.Y) / (to.X - from.X);
                return -slope * 100.0 * _faceDir;
            }
        }
        return 0.0;
    }

    private void BuildGround()
    {
        var points = new List<Vector2> { new Vector2(0f, BaseGroundY) };
        foreach ((float LengthM, float GradePct) in StripSegments)
        {
            Vector2 last = points[points.Count - 1];
            float nextX = last.X + LengthM * MetrePx;
            float nextY = last.Y - GradePct / 100.0f * LengthM * MetrePx;
            points.Add(new Vector2(nextX, nextY));
        }
        _groundPoints = points.ToArray();

        var ground = new StaticBody2D();
        for (int i = 0; i + 1 < _groundPoints.Length; i++)
        {
            var segment = new SegmentShape2D
            {
                A = _groundPoints[i],
                B = _groundPoints[i + 1],
            };
            var shape = new CollisionShape2D { Shape = segment };
            ground.AddChild(shape);
        }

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
        var fill = new Polygon2D
        {
            Polygon = fillPoints.ToArray(),
            Color = EarthColor,
        };
        ground.AddChild(fill);

        var bandPoints = new List<Vector2>(_drawGroundPoints);
        for (int i = _drawGroundPoints.Length - 1; i >= 0; i--)
            bandPoints.Add(new Vector2(_drawGroundPoints[i].X,
                _drawGroundPoints[i].Y + TopsoilPx));
        var topsoil = new Polygon2D
        {
            Polygon = bandPoints.ToArray(),
            Color = TopsoilColor,
        };
        ground.AddChild(topsoil);

        var line = new Line2D
        {
            Points = _drawGroundPoints,
            Width = 6.0f,
            DefaultColor = SurfaceLineColor,
        };
        ground.AddChild(line);

        AddChild(ground);

        // The surface's seeded features and the 100 m posts ride the drawn
        // profile, so the world's own scroll carries them past the camera.
        _deco.Build(_drawGroundPoints, MetrePx);
        AddChild(_deco);
    }

    private void BuildPlayer()
    {
        var shape = new RectangleShape2D { Size = new Vector2(20f, 70f) };
        var collision = new CollisionShape2D
        {
            Shape = shape,
            Position = new Vector2(0f, -13f),
        };
        _player.AddChild(collision);
        _figure = new PlayerFigure();
        _player.AddChild(_figure);

        // Locked to the survivor: no smoothing and no edge limits, so the
        // character sits at the centre of the view for the whole walk and
        // the world streams past.
        var camera = new Camera2D { PositionSmoothingEnabled = false };
        _player.AddChild(camera);

        _player.Position = new Vector2(240f, BaseGroundY - 22f);
        _player.FloorSnapLength = 8.0f;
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
