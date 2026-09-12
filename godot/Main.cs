using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.WalkSim;

namespace MikeSurvival.Godot;

/// <summary>The dev walk playground's root. Builds the side-view strip, the
/// survivor's figure and the HUD from code, reads the controls, feeds the
/// survivor's intent and the ground's grade into the WalkSim bridge, steps the
/// bridge one world-clock minute at a time on the dev time scale, and repaints
/// the HUD from the latest snapshot every frame.</summary>
public partial class Main : Node2D
{
    /// <summary>World scale: 1 metre is 24 pixels.</summary>
    private const float MetrePx = 24.0f;

    private const float BaseGroundY = 400.0f;
    private const float GravityPps2 = 900.0f;
    private const float PlayerMarginPx = 24.0f;

    /// <summary>One step is one world-clock minute: 60 real seconds awake, the
    /// harness timeline's step. The dev time scale multiplies how fast real
    /// seconds feed the accumulator, never the step size.</summary>
    private const double StepMinuteSec = 60.0;

    private static readonly double[] TimeScales =
        { 1.0, 2.0, 5.0, 10.0, 20.0, 60.0, 120.0 };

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
    private CharacterBody2D _player = new CharacterBody2D();
    private PlayerFigure _figure = new PlayerFigure();
    private WalkHud _hud = new WalkHud();

    public override void _Ready()
    {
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

        var line = new Line2D
        {
            Points = _groundPoints,
            Width = 4.0f,
            DefaultColor = new Color(0.55f, 0.5f, 0.42f),
        };
        ground.AddChild(line);

        var fill = new Polygon2D
        {
            Polygon = new[]
            {
                _groundPoints[0],
                _groundPoints[_groundPoints.Length - 1],
                new Vector2(_groundPoints[_groundPoints.Length - 1].X,
                    BaseGroundY + 600f),
                new Vector2(_groundPoints[0].X, BaseGroundY + 600f),
            },
            Color = new Color(0.22f, 0.2f, 0.17f),
        };
        ground.AddChild(fill);

        AddChild(ground);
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

        var camera = new Camera2D
        {
            LimitLeft = 0,
            LimitRight = (int)(_groundPoints[_groundPoints.Length - 1].X),
        };
        _player.AddChild(camera);

        _player.Position = new Vector2(240f, BaseGroundY - 22f);
        _player.FloorSnapLength = 8.0f;
        AddChild(_player);
        // MakeCurrent requires the camera to be inside the tree; the player
        // goes in first so the call never fires on a tree-less camera.
        camera.MakeCurrent();
    }
}
