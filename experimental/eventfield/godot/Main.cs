using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using EventField;

// The event field, playable. You are a walker on a road profile: flat
// forest, a rock climb, more forest, town at ten kilometers. Hold a
// direction to walk; the body pays for it — Tobler's slope law slows the
// climb, fatigue grows and slows you further, the store drains, hunger
// rises, and a meal is the only thing that puts the store back.
//
// Every frame advances the calendar one frame's worth of world time and
// then reads. The state itself only moves at events, and the footer counts
// frames read against events processed. The main view is the camera (the
// bear exists there only between its sight and leave events, with an edge
// marker while it is out of view); the strip along the bottom is world
// truth. The renderer maps quantities to screen coordinates only through
// the named doors (Meter.Pixels, Fraction.Cells).

namespace EventFieldGodot;

public partial class Main : Node2D
{
    private World _world = null!;
    private double _timeScale = 120;    // sim seconds per wall second (2 min/s)
    private bool _paused;
    private bool _townReached;
    private double _sleepHold;
    private int _frames;
    private string _banner = "";
    private string _flash = "";
    private double _flashLeft;
    private int _lastLogCount;
    private int _walkDir;               // 0 standing, +1 toward town, -1 back
    private Hour _now = Hour.Create(7.0);
    private double _hintLeft;
    private string? _shotPath;
    private double _shotAge;

    private const float Ppm = 4f;          // pixels per meter, both axes
    private const float Zoom = 0.55f;
    private const float SightMeters = 150f;
    private const float FigureScale = 1.7f;

    private Camera2D _cam = null!;
    private Sky _sky = null!;
    private Hud _hud = null!;
    private Label _clock = null!, _act = null!, _view = null!, _next = null!,
        _log = null!, _footer = null!, _bannerLabel = null!, _flashLabel = null!,
        _hint = null!;

    /// <summary>One sampled instant of the body, for the rolling chart.</summary>
    public readonly record struct Sample(
        double Hours, double Fuel, double Fatigue, double Hunger, double Speed);

    /// <summary>The chart's samples and the instants at which events landed,
    /// so the curves can be read against what caused them.</summary>
    public List<Sample> Samples { get; } = new();
    public List<double> Ticks { get; } = new();
    public bool ShowGraph { get; private set; }
    public bool ShowHelp { get; private set; }
    public bool ShowLaws { get; private set; }
    private double _lastSampleHours;
    private int _lastTickEvents;
    private int _preset;

    public override void _Ready()
    {
        RenderingServer.SetDefaultClearColor(new Color(0.05f, 0.07f, 0.12f));
        ResetDay();

        // Debug flags: --at=HH jumps the clock (to look at a later state),
        // --shot=path saves one frame and quits; F12 saves one by hand.
        foreach (string arg in OS.GetCmdlineArgs())
        {
            if (arg.StartsWith("--at=", StringComparison.Ordinal)
                && double.TryParse(arg[5..], out double at))
            {
                double target = Math.Clamp(at, 7.0, 23.9);
                // Walk the clock there in two-minute steps, sampling as it
                // goes, so the chart already carries the morning's shape.
                while (_now.ToTimeSpan().TotalHours < target)
                {
                    double next = Math.Min(_now.ToTimeSpan().TotalHours + 1.0 / 30.0, target);
                    _now = Hour.Create(next);
                    _world.AdvanceTo(_now);
                    TakeSample();
                }
            }
            else if (arg.StartsWith("--shot=", StringComparison.Ordinal))
            {
                _shotPath = arg[7..];
            }
        }

        var skyLayer = new CanvasLayer { Layer = -1 };
        _sky = new Sky(this);
        skyLayer.AddChild(_sky);
        AddChild(skyLayer);

        _cam = new Camera2D
        {
            Zoom = new Vector2(Zoom, Zoom),
        };
        AddChild(_cam);

        var ui = new CanvasLayer { Layer = 10 };
        AddChild(ui);
        _clock = MakeLabel(ui, 20, 10, 40, Colors.White);
        _act = MakeLabel(ui, 170, 14, 20, new Color(0.98f, 0.94f, 0.80f));
        _view = MakeLabel(ui, 170, 40, 18, new Color(0.68f, 0.94f, 1f));
        _next = MakeLabel(ui, 170, 64, 18, new Color(0.84f, 0.84f, 0.90f));
        _flashLabel = MakeLabel(ui, 22, 468, 19, new Color(1f, 0.88f, 0.45f));
        _log = MakeLabel(ui, 22, 496, 16, new Color(0.90f, 0.90f, 0.94f));
        _footer = MakeLabel(ui, 20, 690, 17, new Color(0.90f, 0.90f, 0.94f));
        _bannerLabel = MakeLabel(ui, 200, 150, 36, new Color(1f, 0.90f, 0.50f));
        _hint = MakeLabel(ui, 200, 520, 18, new Color(0.95f, 0.95f, 1f));
        _hint.Text = "";
        _hintLeft = 0;

        var hudLayer = new CanvasLayer { Layer = 10 };
        _hud = new Hud(this);
        hudLayer.AddChild(_hud);
        AddChild(hudLayer);
    }

    /// <summary>Rebuild the day: the scripted life the brain lives until
    /// the player takes over.</summary>
    private void ResetDay()
    {
        var map = new Map([
            new Stretch(Meter.Create(3_000), SlopePct.Pct(0), Surface.Forest),
            new Stretch(Meter.Create(2_000), SlopePct.Pct(12), Surface.Rock),
            new Stretch(Meter.Create(5_000), SlopePct.Pct(0), Surface.Forest),
        ]);

        _world = new World
        {
            Map = map,
            SightRadiusMeters = Meter.Create(150),
            LeaveRadiusMeters = Meter.Create(2_000),
            BearCachePosition = Meter.Create(7_500),
            BearSpeed = SpeedMps.Mps(1.0),
            LateArrivalAt = Hour.Create(8.7),
            LateArrivalWhat = "a wolf howls in the distance (the act landed 7 min late)",
        };

        _world.Brain.Enqueue(new WalkAct(Meter.Create(6_000)));
        _world.Brain.Enqueue(new RestAct(FatiguePct.Pct(20), DurationHours.Hours(3)));
        _world.Brain.Enqueue(new SleepAct(DurationHours.Hours(8), HungerRating.Rating(8)));
        _world.Brain.Enqueue(new WalkAct(Meter.Create(4_000)));

        _world.Begin(Hour.Create(7), WorldState.Start(Hour.Create(7)), BodyState.Fresh, Meter.Zero);

        _now = Hour.Create(7.0);
        _paused = false;
        _townReached = false;
        _sleepHold = 0;
        _frames = 0;
        _banner = "";
        _flash = "";
        _flashLeft = 0;
        _lastLogCount = 0;
        _walkDir = 0;
    }

    private static Label MakeLabel(CanvasLayer ui, float x, float y, int size, Color color)
    {
        var l = new Label { Position = new Vector2(x, y) };
        l.AddThemeFontSizeOverride("font_size", size);
        l.AddThemeColorOverride("font_color", color);
        // A dark outline keeps every label readable over sky and ground.
        l.AddThemeConstantOverride("outline_size", 6);
        l.AddThemeColorOverride("font_outline_color", new Color(0.02f, 0.02f, 0.04f));
        ui.AddChild(l);
        return l;
    }

    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Echo: false } key)
            return;

        // Movement keys are player decisions: each lands as an event at the
        // frame's instant and opens an act. Walking keeps going until it is
        // stopped or the goal is reached, so the clock can run while you
        // watch the numbers.
        if (key.Keycode is Key.D or Key.Right or Key.A or Key.Left)
        {
            if (!key.Pressed)
                return;
            int dir = key.Keycode is Key.D or Key.Right ? 1 : -1;
            if (_walkDir == dir)
                StopWalk();
            else
                StartWalk(dir);
            return;
        }
        if (!key.Pressed)
            return;

        switch (key.Keycode)
        {
            case Key.S:
                StopWalk();
                break;
            case Key.E:
                if (!_paused) Interrupt(new RestAct(FatiguePct.Pct(20), DurationHours.Hours(3)));
                break;
            case Key.F:
                if (!_paused) Interrupt(new EatAct(FuelPct.Pct(90), DurationHours.Hours(0.5)));
                break;
            case Key.Z:
                if (!_paused) Interrupt(new SleepAct(DurationHours.Hours(8), HungerRating.Rating(8)));
                break;
            case Key.R:
                ResetDay();
                break;
            case Key.H:
                ShowHelp = !ShowHelp;
                break;
            case Key.G:
                ShowGraph = !ShowGraph;
                break;
            case Key.V:
                ShowLaws = !ShowLaws;
                break;
            case Key.M:
                CyclePreset();
                break;
            case Key.Bracketleft:
                NudgeSlope(-1.0);
                break;
            case Key.Bracketright:
                NudgeSlope(1.0);
                break;
            case Key.Space:
                _paused = !_paused;
                break;
            case Key.Up:
                _timeScale = Math.Min(3840, _timeScale * 2);
                break;
            case Key.Down:
                _timeScale = Math.Max(30, _timeScale / 2);
                break;
            case Key.F12:
                SaveShot("user://eventfield.png");
                break;
            case Key.Escape:
                GetTree().Quit();
                break;
        }
    }

    /// <summary>Ground presets, so the shape of the laws can be felt by
    /// walking three different roads.</summary>
    private static readonly (string Name, (double Length, double Slope, Surface Surface)[] Parts)[] Presets =
    {
        ("the day", new (double, double, Surface)[]
        {
            (3_000, 0, Surface.Forest), (2_000, 12, Surface.Rock), (5_000, 0, Surface.Forest),
        }),
        ("all flat", new (double, double, Surface)[]
        {
            (10_000, 0, Surface.Forest),
        }),
        ("the climb", new (double, double, Surface)[]
        {
            (1_000, 0, Surface.Forest), (4_000, 20, Surface.Rock), (5_000, 0, Surface.Forest),
        }),
        ("rolling", new (double, double, Surface)[]
        {
            (2_000, 6, Surface.Forest), (2_000, -4, Surface.Grass), (2_500, 15, Surface.Rock),
            (3_500, -8, Surface.Road),
        }),
    };

    private void CyclePreset()
    {
        _preset = (_preset + 1) % Presets.Length;
        ApplyPreset(_preset);
    }

    private void ApplyPreset(int index)
    {
        var (name, parts) = Presets[index];
        var stretches = new List<Stretch>();
        foreach (var (length, slope, surface) in parts)
            stretches.Add(new Stretch(Meter.Create(length), SlopePct.Pct(slope), surface));
        _world.Remap(new Map(stretches), $"{name} — {stretches.Count} stretches");
    }

    /// <summary>Change the grade of the ground under the walker's feet, live.</summary>
    private void NudgeSlope(double delta)
    {
        var map = _world.Map;
        int index = _world.PieceWorld.StretchIndex;
        var old = map.Stretches[index];
        double slope = old.SlopePercent.Fraction().Pixels(100.0) + delta;
        slope = Math.Clamp(slope, -25.0, 25.0);
        var stretches = new List<Stretch>(map.Stretches);
        stretches[index] = new Stretch(old.LengthMeters, SlopePct.Pct(slope), old.Surface);
        _world.Remap(new Map(stretches),
            $"the {old.Surface} stretch underfoot is now {slope:0}%");
    }

    private void StartWalk(int dir)    {
        if (_paused || _walkDir == dir)
            return;
        Meter goal = dir > 0
            ? _world.PieceWorld.DistanceToTownMeters(_world.Map)
            : _world.AbsolutePositionAt(_now);
        Interrupt(new WalkAct(goal, dir));
        _walkDir = dir;
    }

    private void StopWalk()
    {
        if (_walkDir == 0)
            return;
        _walkDir = 0;
        Interrupt(new StopAct());
    }

    private void Interrupt(Act act)
    {
        _sleepHold = 0;
        _banner = "";
        _world.Interrupt(_now, act);
    }

    public override void _Process(double delta)
    {
        if (!_paused)
        {
            // The night holds: a sleeping world has no events inside, so
            // the banner shows while the field is static, then the loop
            // jumps straight to the wake event.
            if (_world.Mode == Mode.Sleeping && _sleepHold == 0)
            {
                _sleepHold = 1.6;
                _banner = "THE NIGHT HOLDS — no events inside: eight hours are one formula";
            }
            if (_sleepHold > 0)
            {
                _sleepHold -= delta;
                if (_sleepHold <= 0)
                {
                    _sleepHold = 0;
                    _banner = "";
                    var (wake, _) = _world.NextEvent();
                    if (wake.IsFinite)
                    {
                        _world.AdvanceTo(_world.CacheClock + wake);
                        _now = _world.CacheClock;
                    }
                }
            }
            else
            {
                _now += DurationHours.Hours(Math.Min(delta * _timeScale / 3600.0, 0.2));
                if (_now > Hour.Create(23.99))
                    _now = Hour.Create(23.99);
                _world.AdvanceTo(_now);

                if (_world.ReadTotalWalkedAt(_now) >= Meter.Create(9_999))
                {
                    _townReached = true;
                    _walkDir = 0;
                    _banner = $"TOWN — arrived {Clock(_now)} · R for a new day";
                }
            }
            _frames++;
        }

        // Sample the body for the rolling chart: twice a sim-minute.
        double hours = _now.ToTimeSpan().TotalHours;
        if (hours - _lastSampleHours >= 1.0 / 30.0 || Samples.Count == 0)
            TakeSample();
        if (_world.EventsProcessed > _lastTickEvents)
        {
            _lastTickEvents = _world.EventsProcessed;
            Ticks.Add(hours);
            while (Ticks.Count > 60)
                Ticks.RemoveAt(0);
        }

        if (_world.Log.Count > _lastLogCount)
        {
            _flash = _world.Log[^1].TrimStart();
            _flashLeft = 2.5;
            _lastLogCount = _world.Log.Count;
        }
        if (_flashLeft > 0)
        {
            _flashLeft -= delta;
            if (_flashLeft <= 0)
                _flash = "";
        }

        UpdateUi(delta);
        FollowWalker();
        QueueRedraw();
        _sky.QueueRedraw();
        _hud.QueueRedraw();

        if (_shotPath is not null)
        {
            _shotAge += delta;
            if (_shotAge > 1.2)
            {
                SaveShot(_shotPath);
                GetTree().Quit();
            }
        }
    }

    /// <summary>One sample of the body, for the chart.</summary>
    private void TakeSample()
    {
        _lastSampleHours = _now.ToTimeSpan().TotalHours;
        Samples.Add(new Sample(
            _lastSampleHours,
            _world.ReadFuelAt(_now).Fraction().Pixels(100.0),
            _world.ReadFatigueAt(_now).Fraction().Pixels(100.0),
            (_world.ReadHungerAt(_now) / HungerRating.Rating(10.0)).Pixels(100.0),
            (_world.PieceSpeed / Equations.WalkingCeiling).Pixels(100.0)));
        while (Samples.Count > 420)
            Samples.RemoveAt(0);
    }

    private void SaveShot(string path)
    {
        var image = GetViewport().GetTexture().GetImage();
        image.SavePng(path);
        GD.Print($"saved {path}");
    }

    /// <summary>Something the world knows about: a name, where it is, and
    /// whether it is in the render set. The camera draws render-set things
    /// that fall on screen, and marks the ones that do not; things outside
    /// the render set are never drawn, only reported.</summary>
    public readonly record struct Tracked(string Name, Meter Position, Color Color, bool InRenderSet);

    /// <summary>Everything worth locating right now. The bear is one entry;
    /// landmarks are others. Anything the world tracks belongs here.</summary>
    public List<Tracked> TrackedThings()
    {
        var list = new List<Tracked>
        {
            new("road start", Meter.Zero, new Color(0.78f, 0.86f, 0.78f), true),
            new("TOWN", _world.Map.TotalMeters, new Color(1f, 0.85f, 0.4f), true),
        };
        Meter bear = _world.ReadBearPositionAt(_now);
        list.Add(_world.BearInSight
            ? new Tracked("BEAR", bear, new Color(0.95f, 0.30f, 0.22f), true)
            : new Tracked("bear — not in view", bear, new Color(0.66f, 0.66f, 0.72f), false));
        return list;
    }

    /// <summary>Where the camera is looking, in world pixels. Main owns
    /// this value so the HUD's tracking math and the rendered view agree by
    /// construction.</summary>
    public Vector2 ViewCenter { get; private set; }

    private void FollowWalker()
    {
        var vp = GetViewportRect().Size;
        Meter position = _world.AbsolutePositionAt(_now);
        Meter elevation = _world.Map.ElevationAt(position);
        float lookAhead = _walkDir < 0 ? -80f : 110f;

        // Never show sky past the route's ends: the ground fills the frame.
        float half = vp.X / (2f * Zoom);
        float route = _world.Map.TotalMeters.Pixels(Ppm);
        float targetX = position.Pixels(Ppm) + lookAhead;
        targetX = Math.Clamp(targetX, 0f, route);

        ViewCenter = new Vector2(targetX, -elevation.Pixels(Ppm) - 30f);
        _cam.Position = ViewCenter;
    }

    private void UpdateUi(double delta)
    {
        var vp = GetViewportRect().Size;
        Hour now = _now;
        Meter position = _world.AbsolutePositionAt(now);
        Meter elevation = _world.Map.ElevationAt(position);
        Meter toTown = _world.PieceWorld.DistanceToTownMeters(_world.Map);

        _clock.Text = Clock(now) + (_paused ? "   PAUSED" : "");
        _act.Text = _world.Mode == Mode.Walking
            ? $"{(_world.PieceDirection < 0 ? "walking back" : "walking to town")} · " +
              $"{_world.PieceSpeed:0.00} m/s · {position:0} m out · {elevation:0} m up"
            : $"{_world.DescribeCurrentAct()} · {position:0} m out · {elevation:0} m up";

        var (nextDelta, nextWhat) = _world.NextEvent();
        _next.Text = $"route {_world.Map.TotalMeters:0} m · ground {_world.Map.Stretches[_world.PieceWorld.StretchIndex].Surface} " +
            $"at {_world.Map.Stretches[_world.PieceWorld.StretchIndex].SlopePercent:0}% · " +
            $"{_world.PieceWorld.DistanceToTownMeters(_world.Map):0} m to town";
        _ = (nextDelta, nextWhat);

        bool sight = _world.BearInSight;
        int survivorCell = _world.ReadTotalWalkedAt(now).Cell(5);
        int bearCell = _world.ReadBearPositionAt(now).Cell(5);
        double gap = Math.Abs(bearCell - survivorCell) * 5;
        _view.Text = sight
            ? $"BEAR IN VIEW at {_world.ReadBearPositionAt(now):0} m — it has halted"
            : $"no bear in view — it is {(bearCell > survivorCell ? "ahead" : "behind")} at {gap:0} m · " +
              $"{toTown:0} m to town";

        _flashLabel.Text = _flash;
        _flashLabel.Position = new Vector2(22, 468);

        int shown = Math.Min(4, _world.Log.Count);
        _log.Text = string.Join("\n", _world.Log.Skip(_world.Log.Count - shown));
        _log.Position = new Vector2(22, 496);

        _footer.Text = "D walk · A walk back · S stop · E rest · F eat · Z sleep · M ground · [ ] grade · " +
            "V laws · G chart · H help · space pause · up/down time · F12 shot · esc quit" +
            $"        {_frames} frames read · {_world.EventsProcessed} events · {_timeScale / 60:0.#} sim-min/s";
        _footer.Position = new Vector2(20, vp.Y - 28);

        _bannerLabel.Position = new Vector2(vp.X / 2 - 380, 150);
        _bannerLabel.Text = _banner;

        if (_hintLeft > 0)
        {
            _hintLeft -= delta;
            _hint.Position = new Vector2(vp.X / 2 - 470, 96);
            _hint.Modulate = new Color(1, 1, 1, (float)Math.Clamp(_hintLeft / 3.0, 0, 1));
            if (_hintLeft <= 0)
                _hint.Text = "";
        }    }

    private static string Clock(Hour t) => t.ToTimeSpan().ToString(@"hh\:mm");

    /// <summary>A position on the route, clamped into it: the renderer may
    /// ask about a cursor that has walked off the road, and a Meter cannot
    /// be negative.</summary>
    private Meter RouteMeters(double meters) =>
        Meter.Create(Math.Clamp(meters, 0.0, _world.Map.TotalMeters.Pixels(1f)));

    // ---------- the world, drawn ----------

    public override void _Draw()
    {
        var map = _world.Map;
        Meter position = _world.AbsolutePositionAt(_now);
        Meter elevation = map.ElevationAt(position);
        Hour now = _now;

        DrawTerrain(map);
        DrawDecorations(map);
        DrawTown();

        float survivorX = position.Pixels(Ppm);
        float survivorY = -elevation.Pixels(Ppm);
        Meter bearPosition = _world.ReadBearPositionAt(now);
        bool bearOnRoad = bearPosition >= Meter.Zero && bearPosition <= map.TotalMeters;
        float bearX = bearPosition.Pixels(Ppm);
        float bearY = -map.ElevationAt(bearPosition).Pixels(Ppm);

        DrawSightZone(map, survivorX, survivorY);
        if (Mode_IsWalking())
            DrawGoalMarker(map);

        // The render set: the bear is drawn here only while in sight.
        if (_world.BearInSight && bearOnRoad)
            DrawBear(bearX, bearY);

        DrawWalker(survivorX, survivorY);
    }

    private bool Mode_IsWalking() => _world.Mode == Mode.Walking;

    /// <summary>The sight threshold as a tint on the ground itself: the
    /// stretch of road where the bear would be seen, with its edges marked.
    /// A ring would swallow the screen; the ground is what is being watched.</summary>
    private void DrawSightZone(Map map, float survivorX, float survivorY)
    {
        float half = _world.SightRadiusMeters.Pixels(Ppm);
        const float step = 6f;
        var surface = new List<Vector2>();
        for (float x = survivorX - half; x <= survivorX + half; x += step)
            surface.Add(new Vector2(x, -map.ElevationAt(RouteMeters(x / Ppm)).Pixels(Ppm)));

        var poly = new List<Vector2>(surface);
        for (int i = surface.Count - 1; i >= 0; i--)
            poly.Add(new Vector2(surface[i].X, surface[i].Y + 34));
        DrawColoredPolygon(poly.ToArray(), new Color(0.45f, 0.88f, 1f, 0.17f));

        for (int side = -1; side <= 1; side += 2)
        {
            float x = survivorX + side * half;
            float y = -map.ElevationAt(RouteMeters(x / Ppm)).Pixels(Ppm);
            DrawLine(new Vector2(x, y - 4), new Vector2(x, y + 34),
                new Color(0.45f, 0.88f, 1f, 0.75f), 3f);
        }
        DrawString(ThemeDB.FallbackFont, new Vector2(survivorX - half, survivorY + 62), "sight 150 m",
            HorizontalAlignment.Center, half * 2, 18, new Color(0.78f, 0.96f, 1f, 0.95f));
    }

    /// <summary>The line the current walk is aiming at.</summary>
    private void DrawGoalMarker(Map map)
    {
        Meter goal = _world.PieceDirection < 0 ? Meter.Zero : map.TotalMeters;
        float x = goal.Pixels(Ppm);
        float y = -map.ElevationAt(goal).Pixels(Ppm);
        for (float yy = y - 220; yy < y; yy += 22)
            DrawLine(new Vector2(x, yy), new Vector2(x, yy + 12), new Color(1f, 0.85f, 0.4f, 0.5f), 3f);
        DrawString(ThemeDB.FallbackFont, new Vector2(x - 90, y - 244), "goal",
            HorizontalAlignment.Center, 180, 20, new Color(1f, 0.85f, 0.4f, 0.9f));
    }

    private void DrawTerrain(Map map)
    {
        const float step = 25f;
        const float bottom = 2_400;

        // The road continues past both ends, so the camera never shows a
        // void where the route stops.
        var first = map.Stretches[0];
        var last = map.Stretches[map.Stretches.Count - 1];
        DrawSkirt(-1, first.SlopePercent, first.Surface);
        DrawSkirt(1, last.SlopePercent, last.Surface);

        Meter walked = Meter.Zero;
        foreach (var s in map.Stretches)
        {
            var color = s.Surface == Surface.Rock
                ? new Color(0.255f, 0.240f, 0.225f)
                : new Color(0.105f, 0.190f, 0.110f);
            var crust = s.Surface == Surface.Rock
                ? new Color(0.30f, 0.285f, 0.265f)
                : new Color(0.145f, 0.245f, 0.145f);
            var line = s.Surface == Surface.Rock
                ? new Color(0.58f, 0.55f, 0.50f)
                : new Color(0.34f, 0.66f, 0.32f);

            var pts = new List<Vector2>();
            float startM = walked.Pixels(1f);
            float lengthM = s.LengthMeters.Pixels(1f);
            for (float m = 0; m <= lengthM + 1; m += step)
            {
                Meter abs = Meter.Create(startM + Math.Min(m, lengthM));
                pts.Add(new Vector2(abs.Pixels(Ppm), -map.ElevationAt(abs).Pixels(Ppm)));
            }

            var fill = new List<Vector2>(pts) { new(pts[^1].X, bottom), new(pts[0].X, bottom) };
            DrawColoredPolygon(fill.ToArray(), color);

            // A crust under the surface, so the ground reads as depth.
            var crustPoly = new List<Vector2>();
            foreach (var p in pts)
                crustPoly.Add(p);
            for (int i = pts.Count - 1; i >= 0; i--)
                crustPoly.Add(new Vector2(pts[i].X, pts[i].Y + 26));
            DrawColoredPolygon(crustPoly.ToArray(), crust);

            for (int i = 0; i + 1 < pts.Count; i++)
                DrawLine(pts[i], pts[i + 1], line, 6f);

            float midX = (pts[0].X + pts[^1].X) / 2;
            float midY = (pts[0].Y + pts[^1].Y) / 2;
            if (Math.Abs(pts[^1].X - pts[0].X) > 260)
                DrawString(ThemeDB.FallbackFont, new Vector2(midX - 120, midY + 74),
                    s.Surface.ToString().ToUpperInvariant(),
                    HorizontalAlignment.Center, 240, 26, new Color(1, 1, 1, 0.26f));

            walked += s.LengthMeters;
        }
    }

    /// <summary>Ground continuing past the route: the first stretch's grade
    /// carried on backwards, the last one's forwards.</summary>
    private void DrawSkirt(int side, SlopePct slope, Surface surface)
    {
        const float span = 900f;
        const float bottom = 2_400;
        Meter anchor = side < 0 ? Meter.Zero : _world.Map.TotalMeters;
        float x = anchor.Pixels(Ppm);
        float y = -_world.Map.ElevationAt(anchor).Pixels(Ppm);
        double grade = slope.Fraction().Pixels(1.0);
        var color = surface == Surface.Rock
            ? new Color(0.255f, 0.240f, 0.225f)
            : new Color(0.105f, 0.190f, 0.110f);
        var line = surface == Surface.Rock
            ? new Color(0.58f, 0.55f, 0.50f)
            : new Color(0.34f, 0.66f, 0.32f);

        var pts = new List<Vector2>();
        for (int i = 0; i <= 12; i++)
        {
            float d = i / 12f * span * side;
            pts.Add(new Vector2(x + d, y - (float)(d * Ppm * grade)));
        }
        if (side < 0)
            pts.Reverse();   // fills want one consistent winding
        var fill = new List<Vector2>(pts)
        {
            new(pts[^1].X, bottom),
            new(pts[0].X, bottom),
        };
        DrawColoredPolygon(fill.ToArray(), color);
        for (int i = 0; i + 1 < pts.Count; i++)
            DrawLine(pts[i], pts[i + 1], line, 6f);
    }

    private void DrawDecorations(Map map)
    {
        var font = ThemeDB.FallbackFont;

        for (int km = 1; km <= 9; km++)
        {
            Meter at = Meter.Create(km * 1_000);
            float x = at.Pixels(Ppm);
            float y = -map.ElevationAt(at).Pixels(Ppm);
            DrawLine(new Vector2(x, y), new Vector2(x, y - 52), new Color(0.82f, 0.79f, 0.72f, 0.9f), 4f);
            DrawRect(new Rect2(x - 40, y - 84, 80, 32), new Color(0.08f, 0.08f, 0.10f, 0.85f));
            DrawRect(new Rect2(x - 40, y - 84, 80, 32), new Color(1, 1, 1, 0.18f), false, 2f);
            DrawString(font, new Vector2(x - 40, y - 60), $"{km} km",
                HorizontalAlignment.Center, 80, 20, new Color(0.97f, 0.97f, 0.90f));
        }

        Meter walked = Meter.Zero;
        for (int s = 0; s < map.Stretches.Count; s++)
        {
            var stretch = map.Stretches[s];
            float length = stretch.LengthMeters.Pixels(1f);
            if (stretch.Surface == Surface.Forest)
            {
                for (float m = 45; m < length - 25; m += 55)
                {
                    float jitter = (s * 37 + (int)m) % 41 - 20;
                    float x = (walked.Pixels(1f) + m + jitter) * Ppm;
                    float y = -map.ElevationAt(RouteMeters(x / Ppm)).Pixels(Ppm);
                    DrawPine(x, y, 46 + (s * 13 + (int)m) % 26);
                }
            }
            else if (stretch.Surface == Surface.Rock)
            {
                for (float m = 40; m < length - 25; m += 90)
                {
                    float jitter = (s * 53 + (int)m) % 61 - 30;
                    float x = (walked.Pixels(1f) + m + jitter) * Ppm;
                    float y = -map.ElevationAt(RouteMeters(x / Ppm)).Pixels(Ppm);
                    float r = 9 + (int)m % 7;
                    DrawColoredPolygon(new[]
                    {
                        new Vector2(x - r, y), new Vector2(x - r * 0.5f, y - r * 1.1f),
                        new Vector2(x + r * 0.4f, y - r * 0.9f), new Vector2(x + r, y),
                    }, new Color(0.44f, 0.42f, 0.40f));
                    DrawLine(new Vector2(x - r, y), new Vector2(x + r, y),
                        new Color(0.30f, 0.28f, 0.27f), 2f);
                }
            }

            // Ground texture: grass tufts on the forest, grit on the rock,
            // so the ground does not read as one flat slab.
            bool forest = stretch.Surface == Surface.Forest;
            for (float m = 12; m < length - 8; m += 26)
            {
                float jitter = (s * 29 + (int)m) % 19 - 9;
                float x = (walked.Pixels(1f) + m + jitter) * Ppm;
                float y = -map.ElevationAt(RouteMeters(x / Ppm)).Pixels(Ppm);
                if (forest)
                {
                    var tuft = new Color(0.22f, 0.42f, 0.20f, 0.9f);
                    DrawLine(new Vector2(x, y), new Vector2(x - 3, y - 9), tuft, 2f);
                    DrawLine(new Vector2(x, y), new Vector2(x + 1, y - 11), tuft, 2f);
                    DrawLine(new Vector2(x, y), new Vector2(x + 5, y - 8), tuft, 2f);
                }
                else
                {
                    DrawCircle(new Vector2(x, y + 3), 2 + (int)m % 3, new Color(0.34f, 0.32f, 0.30f, 0.9f));
                }
            }
            walked += stretch.LengthMeters;
        }
    }

    private void DrawPine(float x, float groundY, int height)
    {
        var trunk = new Color(0.26f, 0.18f, 0.11f);
        var needles = new Color(0.105f, 0.315f, 0.165f);
        float h = height;
        DrawRect(new Rect2(x - 3, groundY - h * 0.22f, 6, h * 0.22f), trunk);
        DrawColoredPolygon(new[]
        {
            new Vector2(x, groundY - h), new Vector2(x - h * 0.28f, groundY - h * 0.42f),
            new Vector2(x + h * 0.28f, groundY - h * 0.42f),
        }, needles);
        DrawColoredPolygon(new[]
        {
            new Vector2(x, groundY - h * 0.82f), new Vector2(x - h * 0.36f, groundY - h * 0.16f),
            new Vector2(x + h * 0.36f, groundY - h * 0.16f),
        }, needles.Darkened(0.10f));
    }

    private void DrawTown()
    {
        var map = _world.Map;
        Meter gate = map.TotalMeters;
        float x = gate.Pixels(Ppm);
        float y = -map.ElevationAt(gate).Pixels(Ppm);
        var gold = new Color(1f, 0.85f, 0.4f);

        for (int i = 0; i < 3; i++)
        {
            float hx = x - 60 - i * 150;
            float hy = -map.ElevationAt(RouteMeters(hx / Ppm)).Pixels(Ppm);
            float w = 90, hh = 70;
            DrawRect(new Rect2(hx - w / 2, hy - hh, w, hh), new Color(0.30f, 0.26f, 0.24f));
            DrawColoredPolygon(new[]
            {
                new Vector2(hx - w / 2 - 12, hy - hh), new Vector2(hx, hy - hh - 46),
                new Vector2(hx + w / 2 + 12, hy - hh),
            }, new Color(0.45f, 0.23f, 0.19f));
            DrawRect(new Rect2(hx - 14, hy - hh + 26, 28, 26), new Color(1f, 0.86f, 0.5f, 0.9f));
            DrawRect(new Rect2(hx - 14, hy - hh + 26, 28, 26), new Color(0, 0, 0, 0.4f), false, 2f);
        }

        DrawLine(new Vector2(x, y), new Vector2(x, y - 130), new Color(0.85f, 0.85f, 0.85f), 4f);
        DrawColoredPolygon(new[]
        {
            new Vector2(x, y - 130), new Vector2(x + 62, y - 112), new Vector2(x, y - 94),
        }, gold);
        DrawString(ThemeDB.FallbackFont, new Vector2(x - 130, y + 62), "TOWN",
            HorizontalAlignment.Center, 260, 30, gold);
    }

    private void DrawWalker(float x, float y)
    {
        const float S = FigureScale;
        var jacket = new Color(0.88f, 0.32f, 0.22f);
        var skin = new Color(0.93f, 0.79f, 0.63f);
        var hair = new Color(0.22f, 0.15f, 0.10f);
        var trousers = new Color(0.20f, 0.22f, 0.32f);
        bool walking = _world.Mode == Mode.Walking;
        float phase = _world.ReadTotalWalkedAt(_world.CacheClock).Pixels(0.001) * 9f;
        float swing = walking ? MathF.Sin(phase) * 9f * S : 0f;
        float hip = y - 12 * S;

        DrawCircle(new Vector2(x, y - 1), 16 * S, new Color(0, 0, 0, 0.22f));

        DrawLine(new Vector2(x, hip), new Vector2(x + swing, y), trousers, 5 * S);
        DrawLine(new Vector2(x, hip), new Vector2(x - swing, y), trousers.Darkened(0.18f), 5 * S);
        DrawLine(new Vector2(x, hip), new Vector2(x, y - 30 * S), jacket, 9 * S);
        DrawLine(new Vector2(x, y - 27 * S), new Vector2(x - swing * 0.8f, y - 16 * S), jacket, 4.5f * S);
        DrawLine(new Vector2(x, y - 27 * S), new Vector2(x + swing * 0.8f, y - 16 * S),
            jacket.Darkened(0.18f), 4.5f * S);
        DrawRect(new Rect2(x - 5 * S, y - 40 * S, 10 * S, 14 * S), new Color(0.30f, 0.24f, 0.18f));
        DrawCircle(new Vector2(x, y - 36 * S), 8.5f * S, skin);
        DrawArc(new Vector2(x, y - 36 * S), 8.5f * S, MathF.PI, MathF.Tau, 20, hair, 5f * S);

        if (_world.Mode == Mode.Sleeping)
        {
            DrawString(ThemeDB.FallbackFont, new Vector2(x - 60, y - 74 * S), "z Z z",
                HorizontalAlignment.Center, 120, 26, new Color(0.88f, 0.92f, 1f));
        }
        else if (!walking)
        {
            DrawString(ThemeDB.FallbackFont, new Vector2(x - 80, y - 72 * S),
                _world.Mode == Mode.Resting ? "resting" : "standing",
                HorizontalAlignment.Center, 160, 18, new Color(1, 1, 1, 0.62f));
        }
    }

    private void DrawBear(float x, float y)
    {
        var fur = new Color(0.42f, 0.23f, 0.15f);
        var dark = new Color(0.24f, 0.13f, 0.09f);
        DrawCircle(new Vector2(x, y - 2), 22, new Color(0, 0, 0, 0.22f));
        DrawCircle(new Vector2(x + 2, y - 20), 18, fur);
        DrawCircle(new Vector2(x - 16, y - 34), 11, fur);
        DrawCircle(new Vector2(x - 21, y - 44), 5, dark);
        DrawCircle(new Vector2(x - 9, y - 44), 5, dark);
        DrawCircle(new Vector2(x - 24, y - 33), 2.6f, dark);
        DrawLine(new Vector2(x - 8, y - 4), new Vector2(x - 8, y - 1), dark, 7f);
        DrawLine(new Vector2(x + 12, y - 4), new Vector2(x + 12, y - 1), dark, 7f);
    }

    // ---------- sky, sun, moon, stars ----------

    private partial class Sky : Node2D
    {
        private readonly Main _main;
        private static readonly (double Hour, Color Top, Color Bottom)[] Palette =
        {
            (0.0, new Color(0.02f, 0.03f, 0.09f), new Color(0.05f, 0.06f, 0.12f)),
            (5.0, new Color(0.02f, 0.03f, 0.09f), new Color(0.05f, 0.06f, 0.12f)),
            (7.0, new Color(0.26f, 0.36f, 0.58f), new Color(0.90f, 0.58f, 0.36f)),
            (9.0, new Color(0.28f, 0.50f, 0.84f), new Color(0.64f, 0.80f, 0.94f)),
            (16.0, new Color(0.28f, 0.50f, 0.84f), new Color(0.64f, 0.80f, 0.94f)),
            (19.0, new Color(0.18f, 0.20f, 0.38f), new Color(0.92f, 0.48f, 0.22f)),
            (21.0, new Color(0.02f, 0.03f, 0.09f), new Color(0.05f, 0.06f, 0.12f)),
            (24.0, new Color(0.02f, 0.03f, 0.09f), new Color(0.05f, 0.06f, 0.12f)),
        };

        public Sky(Main main) => _main = main;

        public override void _Draw()
        {
            var vp = GetViewportRect().Size;
            double h = _main._world.CacheClock.ToTimeSpan().TotalHours;
            (Color top, Color bottom) = SkyColors(h);
            float night = h <= 5.0 ? 1f
                : h < 7.0 ? (float)(1.0 - (h - 5.0) / 2.0)
                : h <= 18.5 ? 0f
                : h < 21.0 ? (float)((h - 18.5) / 2.5)
                : 1f;

            const int bands = 32;
            for (int i = 0; i < bands; i++)
            {
                float t0 = i / (float)bands;
                DrawRect(new Rect2(0, vp.Y * t0, vp.X, vp.Y / bands + 1), top.Lerp(bottom, t0));
            }

            if (night > 0.02f)
            {
                for (int i = 0; i < 110; i++)
                {
                    float sx = (i * 733) % 1000 / 1000f * vp.X;
                    float sy = (i * 419) % 420 / 1000f * vp.Y;
                    float tw = 0.5f + 0.5f * MathF.Abs(MathF.Sin(i * 1.7f + (float)h * 2));
                    DrawCircle(new Vector2(sx, sy), 1.5f, new Color(1, 1, 1, night * tw * 0.9f));
                }
            }

            if (h >= 5.5 && h <= 19.5)
            {
                float t = (float)((h - 5.5) / 14.0);
                var p = new Vector2(vp.X * t, vp.Y * 0.60f - MathF.Sin(MathF.PI * t) * vp.Y * 0.46f);
                DrawCircle(p, 62, new Color(1f, 0.86f, 0.52f, 0.10f));
                DrawCircle(p, 30, new Color(1f, 0.93f, 0.66f));
            }
            else
            {
                float nh = h > 19.5 ? (float)(h - 19.5) : (float)(h + 4.5);
                float t = nh / 10.0f;
                var p = new Vector2(vp.X * t, vp.Y * 0.55f - MathF.Sin(MathF.PI * t) * vp.Y * 0.4f);
                DrawCircle(p, 56, new Color(0.78f, 0.84f, 1f, 0.08f));
                DrawCircle(p, 26, new Color(0.90f, 0.92f, 0.97f));
                DrawCircle(p + new Vector2(9, -6), 21, top.Lerp(bottom, 0.18f));
            }
        }

        private static (Color Top, Color Bottom) SkyColors(double h)
        {
            for (int i = 0; i + 1 < Palette.Length; i++)
            {
                if (h < Palette[i + 1].Hour)
                {
                    float t = (float)((h - Palette[i].Hour) / (Palette[i + 1].Hour - Palette[i].Hour));
                    return (Palette[i].Top.Lerp(Palette[i + 1].Top, t),
                        Palette[i].Bottom.Lerp(Palette[i + 1].Bottom, t));
                }
            }
            return (Palette[^1].Top, Palette[^1].Bottom);
        }
    }

    // ---------- HUD: everything the body and the world know ----------

    private partial class Hud : Node2D
    {
        private readonly Main _main;

        public Hud(Main main) => _main = main;

        public override void _Draw()
        {
            var w = _main._world;
            var vp = GetViewportRect().Size;
            var font = ThemeDB.FallbackFont;
            // The frame's instant, not the cache's: the cache only moves at
            // events, so reading it would freeze the whole panel.
            Hour now = _main._now;

            // The top bar holds everything that is not the body, so the
            // middle of the screen stays world.
            Panel(new Rect2(0, 0, vp.X, 96));
            Meter position = w.AbsolutePositionAt(_main._now);

            // ---------- the body: value and rate, laws on demand ----------
            FuelPct fuel = w.ReadFuelAt(now);
            FatiguePct fatigue = w.ReadFatigueAt(now);
            HungerRating hunger = w.ReadHungerAt(now);
            SlopePct grade = w.Map.Stretches[w.PieceWorld.StretchIndex].SlopePercent;            Fraction fuelFrac = fuel / FuelPct.Pct(100.0);
            Fraction fatigueFrac = fatigue / FatiguePct.Pct(100.0);
            Fraction pace = w.PieceSpeed / Equations.WalkingCeiling;
            Fraction gradeFactor = Fraction.One + grade.Fraction();
            Fraction perHour = Fraction.One / (Equations.FatigueRecoveryTau / DurationHours.Hours(1.0));
            KcalPerHour effort = Equations.EffortKcalPerKilometer * gradeFactor
                * MetersPerHour.From(w.PieceSpeed);
            bool walking = w.Mode == Mode.Walking;
            bool laws = _main.ShowLaws;

            string state =
                fuel < FuelPct.Pct(20) ? "STARVING"
                : fatigue > FatiguePct.Pct(70) ? "EXHAUSTED"
                : hunger > HungerRating.Rating(7) ? "RAVENOUS"
                : fatigue > FatiguePct.Pct(35) ? "tired"
                : fuel < FuelPct.Pct(55) ? "peckish"
                : "fresh";

            float bodyH = laws ? 196 : 126;
            Panel(new Rect2(16, 104, 580, bodyH));
            DrawString(font, new Vector2(30, 128), state,
                HorizontalAlignment.Left, -1, 22,
                state == "fresh" ? new Color(0.6f, 0.95f, 0.6f) : new Color(1f, 0.80f, 0.45f));
            DrawString(font, new Vector2(168, 128),
                laws ? "the body — value, rate, law" : "the body — press V for the laws",
                HorizontalAlignment.Left, -1, 15, new Color(0.75f, 0.75f, 0.82f));

            float rowY = 154;
            float step = laws ? 46 : 26;
            Row(rowY, laws, "FUEL", fuelFrac, new Color(0.35f, 0.85f, 0.45f),
                $"{fuel:0.0}%", $"{w.PieceFuelRate:0.00} %/h",
                $"{w.PieceDrain:0.0} kcal/h = {Equations.RestingMetabolism:0.0} resting + {effort:0.0} walking" +
                $" ({Equations.EffortKcalPerKilometer:0} kcal/km × grade {gradeFactor:0.00} × {w.PieceSpeed:0.00} m/s)");
            Row(rowY + step, laws, "FATIGUE", fatigueFrac, new Color(0.98f, 0.85f, 0.35f),
                $"{fatigue:0.0}%",
                walking ? $"+{(Equations.WalkFatigueRate * pace):0.00} %/h"
                    : $"−{(fatigue * perHour):0.00} %/h",
                walking
                    ? $"{Equations.WalkFatigueRate:0.0} %/h at the ceiling × pace {pace:0.00}"
                    : $"decay on the {Equations.FatigueRecoveryTau:0.0} h tau: {fatigue:0.0} × e^(−Δt/{Equations.FatigueRecoveryTau:0.0})");
            Row(rowY + step * 2, laws, "HUNGER", hunger / HungerRating.Rating(10.0), new Color(0.98f, 0.52f, 0.35f),
                $"{hunger:0.0}/10", $"{w.PieceHungerRate:0.00} /h",
                $"{Equations.HungerRiseAtEmpty:0.00} /h × (1 − fuel {fuelFrac:0.000})");
            Row(rowY + step * 3, laws, "SPEED", pace, new Color(0.55f, 0.88f, 1f),
                $"{w.PieceSpeed:0.00} m/s", $"cap {Equations.WalkingCeiling:0.00}",
                $"Tobler({grade:0}%) {Equations.ToblerSpeedMps(grade):0.00} × (1 − 0.5 × fatigue {fatigueFrac:0.000})");

            // What happens next, in one line.
            var (delta, what) = w.NextEvent();
            float nextY = 104 + bodyH + 6;
            Panel(new Rect2(16, nextY, 580, laws ? 60 : 34));
            DrawString(font, new Vector2(30, nextY + 24), "NEXT", HorizontalAlignment.Left, -1, 16,
                new Color(0.78f, 0.78f, 0.85f));
            DrawString(font, new Vector2(102, nextY + 25),
                delta.IsFinite
                    ? $"{Clock(now + delta)}  {what}  ({delta.ToTimeSpan().TotalMinutes:0} min)"
                    : "nothing queued — this piece runs on",
                HorizontalAlignment.Left, -1, 18, new Color(1f, 0.92f, 0.62f));
            if (laws)
                DrawString(font, new Vector2(102, nextY + 48), EffectOf(what),
                    HorizontalAlignment.Left, -1, 14, new Color(0.76f, 0.76f, 0.82f));

            // What the world knows, as one line in the top bar, right-aligned.
            var tracked = _main.TrackedThings();
            float tx = vp.X - 30;
            for (int i = tracked.Count - 1; i >= 0; i--)
            {
                var thing = tracked[i];
                Meter distance = (thing.Position - position).Abs();
                string label = $"{thing.Name} {distance:0} m";
                float labelW = label.Length * 9.6f + 34;
                tx -= labelW;
                float screenX = (thing.Position.Pixels(Main.Ppm) - _main.ViewCenter.X)
                    * Main.Zoom + vp.X / 2f;
                bool leftOfFrame = screenX < vp.X / 2f;
                var color = thing.InRenderSet ? thing.Color : new Color(0.76f, 0.76f, 0.82f);

                DrawString(font, new Vector2(tx + 26, 36), label,
                    HorizontalAlignment.Left, -1, 17, color);
                float tipX = tx + 12;
                if (thing.InRenderSet)
                {
                    DrawColoredPolygon(new[]
                    {
                        new Vector2(tipX - (leftOfFrame ? -9 : 9), 23),
                        new Vector2(tipX - (leftOfFrame ? -9 : 9), 37),
                        new Vector2(tipX, 30),
                    }, color);
                }
                else
                {
                    DrawPolyline(new[]
                    {
                        new Vector2(tipX - (leftOfFrame ? -9 : 9), 23),
                        new Vector2(tipX, 30),
                        new Vector2(tipX - (leftOfFrame ? -9 : 9), 37),
                        new Vector2(tipX - (leftOfFrame ? -9 : 9), 23),
                    }, color, 2f);
                }
            }
            DrawString(font, new Vector2(vp.X - 500, 70),
                "G chart · H help · V laws · M ground · [ ] grade",
                HorizontalAlignment.Left, -1, 15, new Color(0.76f, 0.76f, 0.82f));

            // The chart and the help card are overlays, off by default so the
            // world keeps the screen.
            if (_main.ShowGraph)
            {
                float graphX = 620, graphW = vp.X - 650;
                float graphY = 110, graphH = 230;
                Panel(new Rect2(graphX, graphY, graphW, graphH));
                DrawString(font, new Vector2(graphX + 16, graphY + 26),
                    "THE LAST 3 HOURS — fuel, fatigue, hunger, pace",
                    HorizontalAlignment.Left, -1, 16, new Color(0.82f, 0.82f, 0.88f));
                Chart(graphX + 18, graphY + 38, graphW - 36, graphH - 70);
            }
            if (_main.ShowHelp)
            {
                float helpX = 620, helpY = 356;
                Panel(new Rect2(helpX, helpY, vp.X - 650, 214));
                string[] lines =
                {
                    "D  walk to town (press again to stop)     A  walk back",
                    "S  stop     E  rest to fatigue 20%     F  eat to 90%     Z  sleep",
                    "M  next ground preset      [ ]  grade underfoot ±1%",
                    "G  chart     V  laws     H  this card     R  new day",
                    "space pause     up / down  time     F12  screenshot     esc  quit",
                    "Every key lands as an event: the piece commits to now, then the",
                    "new act opens.",
                    "Walking keeps going, so you can watch the numbers run.",
                };
                for (int i = 0; i < lines.Length; i++)
                    DrawString(font, new Vector2(helpX + 18, helpY + 30 + i * 22), lines[i],
                        HorizontalAlignment.Left, -1, 16,
                        i >= lines.Length - 2 ? new Color(0.78f, 0.78f, 0.84f)
                            : new Color(0.95f, 0.95f, 0.99f));
            }

            // The truth strip: the whole route's profile, everything on it.
            const float margin = 20;
            float stripH = 66;
            float stripY = vp.Y - 100;
            float stripW = vp.X - margin * 2;
            var map = w.Map;
            float ppmX = stripW / map.TotalMeters.Pixels(1f);
            Meter maxElev = map.ElevationAt(map.TotalMeters);
            float stripBase = stripY + stripH - 20;
            float elevScale = maxElev > Meter.Zero ? 44 / maxElev.Pixels(1f) : 1f;

            Panel(new Rect2(margin, stripY, stripW, stripH));
            DrawString(font, new Vector2(margin + 10, stripY + 22),
                "WORLD TRUTH — the whole route, everything simulated always",
                HorizontalAlignment.Left, -1, 15, new Color(0.78f, 0.78f, 0.84f));

            float GroundY(float x) =>
                stripBase - map.ElevationAt(Meter.Create(Math.Clamp(x, 0, stripW) / ppmX)).Pixels(1f) * elevScale;

            Meter walked = Meter.Zero;
            foreach (var s in map.Stretches)
            {
                var color = s.Surface == Surface.Rock
                    ? new Color(0.34f, 0.31f, 0.29f)
                    : new Color(0.13f, 0.24f, 0.14f);
                float x0 = walked.Pixels(1f) * ppmX;
                float x1 = (walked + s.LengthMeters).Pixels(1f) * ppmX;
                var band = new List<Vector2>();
                for (float x = x0; x <= x1; x += 6)
                    band.Add(new Vector2(margin + x, GroundY(x)));
                var fill = new List<Vector2>(band)
                {
                    new(margin + x1, stripY + stripH - 2),
                    new(margin + x0, stripY + stripH - 2),
                };
                DrawColoredPolygon(fill.ToArray(), color);
                for (int i = 0; i + 1 < band.Count; i++)
                    DrawLine(band[i], band[i + 1], new Color(0.55f, 0.75f, 0.55f), 2f);
                walked += s.LengthMeters;
            }

            Meter bear = w.ReadBearPositionAt(now);
            Meter bearClamped = bear < Meter.Zero ? Meter.Zero
                : bear > map.TotalMeters ? map.TotalMeters : bear;
            float sx = margin + position.Pixels(1f) * ppmX;
            float bx = margin + bearClamped.Pixels(1f) * ppmX;
            float sightHalf = w.SightRadiusMeters.Pixels(1f) * ppmX;

            DrawRect(new Rect2(sx - sightHalf, stripY + 20, sightHalf * 2, stripH - 22),
                new Color(0.5f, 0.9f, 1f, 0.20f));
            DrawCircle(new Vector2(bx, GroundY(bearClamped.Pixels(1f)) - 5), 5,
                bear < Meter.Zero || bear > map.TotalMeters
                    ? new Color(0.6f, 0.25f, 0.2f)
                    : new Color(0.95f, 0.28f, 0.18f));
            DrawCircle(new Vector2(sx, GroundY(position.Pixels(1f)) - 5), 5.5f, Colors.White);

            DrawString(font, new Vector2(margin + 6, stripY + stripH - 5), "0 km",
                HorizontalAlignment.Left, -1, 14, new Color(0.78f, 0.78f, 0.84f));
            DrawString(font, new Vector2(vp.X - 150, stripY + stripH - 5), "10 km — TOWN",
                HorizontalAlignment.Left, -1, 14, new Color(0.95f, 0.86f, 0.55f));
        }

        /// <summary>One measured row: a bar, the value, its rate, and the law
        /// written underneath in the numbers it used.</summary>
        private void Row(float y, bool laws, string label, Fraction fraction, Color color,
            string value, string rate, string law)
        {
            var font = ThemeDB.FallbackFont;
            const float barX = 30;
            float cellW = laws ? 4.5f : 3.4f;
            int fill = fraction.Cells(30);
            DrawRect(new Rect2(barX, y - 12, 30 * cellW, laws ? 16 : 13), new Color(1, 1, 1, 0.14f));
            DrawRect(new Rect2(barX, y - 12, fill * cellW, laws ? 16 : 13), color);
            DrawRect(new Rect2(barX, y - 12, 30 * cellW, laws ? 16 : 13),
                new Color(0, 0, 0, 0.45f), false, 1f);
            DrawString(font, new Vector2(barX + 148, y), label,
                HorizontalAlignment.Left, -1, 16, new Color(0.88f, 0.88f, 0.94f));
            DrawString(font, new Vector2(barX + 254, y), value,
                HorizontalAlignment.Left, -1, 19, Colors.White);
            DrawString(font, new Vector2(barX + 372, y), rate,
                HorizontalAlignment.Left, -1, 17, color);
            if (laws)
                DrawString(font, new Vector2(barX + 12, y + 18), law,
                    HorizontalAlignment.Left, -1, 14, new Color(0.76f, 0.76f, 0.82f));
        }

        /// <summary>The chart: four series over the last three hours, with a
        /// tick for every event that landed.</summary>
        private void Chart(float x, float y, float width, float height)
        {
            var font = ThemeDB.FallbackFont;
            var samples = _main.Samples;
            if (samples.Count < 2)
            {
                DrawString(font, new Vector2(x + 6, y + 22), "collecting…",
                    HorizontalAlignment.Left, -1, 16, new Color(0.75f, 0.75f, 0.82f));
                return;
            }

            double hours = _main._world.CacheClock.ToTimeSpan().TotalHours;
            double from = hours - 3.0;
            DrawRect(new Rect2(x, y, width, height), new Color(0, 0, 0, 0.35f));
            for (int g = 0; g <= 4; g++)
            {
                float gy = y + height - height * g / 4f;
                DrawLine(new Vector2(x, gy), new Vector2(x + width, gy),
                    new Color(1, 1, 1, g == 0 ? 0.25f : 0.08f), 1f);
                DrawString(font, new Vector2(x - 0, gy + 5), $"{g * 25}",
                    HorizontalAlignment.Left, -1, 13, new Color(0.66f, 0.66f, 0.72f));
            }

            foreach (double tick in _main.Ticks)
            {
                if (tick < from || tick > hours)
                    continue;
                float tx = x + (float)((tick - from) / 3.0) * width;
                DrawLine(new Vector2(tx, y), new Vector2(tx, y + height),
                    new Color(1f, 0.85f, 0.45f, 0.30f), 1f);
            }

            Line(samples, s => s.Fuel, new Color(0.35f, 0.85f, 0.45f));
            Line(samples, s => s.Fatigue, new Color(0.95f, 0.82f, 0.32f));
            Line(samples, s => s.Hunger * 10.0, new Color(0.95f, 0.48f, 0.32f));
            Line(samples, s => s.Speed / 1.4 * 100.0, new Color(0.45f, 0.85f, 1f));

            DrawString(font, new Vector2(x + 4, y + height + 18),
                $"{From(from)} →  now",
                HorizontalAlignment.Left, -1, 14, new Color(0.72f, 0.72f, 0.78f));

            void Line(List<Sample> data, Func<Sample, double> pick, Color color)
            {
                var pts = new List<Vector2>();
                foreach (var s in data)
                {
                    if (s.Hours < from)
                        continue;
                    float px = x + (float)((s.Hours - from) / 3.0) * width;
                    float py = y + height - (float)Math.Clamp(pick(s) / 100.0, 0, 1) * height;
                    pts.Add(new Vector2(px, py));
                }
                for (int i = 0; i + 1 < pts.Count; i++)
                    DrawLine(pts[i], pts[i + 1], color, 2f);
                if (pts.Count > 0)
                    DrawCircle(pts[^1], 3.5f, color);
            }
        }

        private static string From(double hours)
        {
            var span = TimeSpan.FromHours(hours);
            return span.ToString(@"hh\:mm");
        }

        private static string Clock(Hour t) => t.ToTimeSpan().ToString(@"hh\:mm");

        /// <summary>What an event will do when it lands — the model's own
        /// vocabulary, so the panel teaches the rules while you play.</summary>
        private static string EffectOf(string what) => what switch
        {
            "" => "the piece runs on: one formula, no state change",
            "reaches the walk goal" => "the walk act ends; the next act opens",
            "arrives at town" => "the walk act ends; town is reached",
            "reaches the road's start" => "the walk act ends; the road begins here",
            "runs out of food" => "the store hits empty: hunger rises fastest",
            "recovers enough to move on" => "the rest act ends on its fatigue target",
            "the rest ends on its own" => "the rest act ends on its cap",
            "wakes at the planned hour" => "the sleep act ends",
            "the planned sleep is over" => "the sleep act ends",
            "the meal is eaten" => "the meal act ends; the store is back up",
            "the bear comes into sight" => "the bear joins the render set and halts",
            "the bear is lost from sight" => "the bear leaves the render set",
            "the bear reaches the road's start" => "the bear stops walking",
            _ when what.StartsWith("reaches the end of", StringComparison.Ordinal)
                => "the piece re-derives: new grade, new speed, drain and fatigue rate",
            _ when what.StartsWith("reaches the start of", StringComparison.Ordinal)
                => "the piece re-derives: new grade, new speed, drain and fatigue rate",
            _ when what.Contains("late", StringComparison.OrdinalIgnoreCase)
                => "the late act lands now, not when it was due",
            _ => "an ordinary event: the effect is a parameter swap",
        };


        private void Panel(Rect2 rect)
        {
            DrawRect(rect, new Color(0.03f, 0.04f, 0.06f, 0.86f));
            DrawRect(rect, new Color(1, 1, 1, 0.16f), false, 2f);
        }

        private void Bar(float y, string label, Fraction fraction, Color color, string value)
        {
            const int cells = 46;
            const float x0 = 30, cellW = 5.4f;
            int fill = fraction.Cells(cells);
            var font = ThemeDB.FallbackFont;
            DrawString(font, new Vector2(x0, y + 12), label,
                HorizontalAlignment.Left, -1, 13, new Color(0.85f, 0.85f, 0.9f));
            float barX = x0 + 82;
            DrawRect(new Rect2(barX, y, cells * cellW, 15), new Color(1, 1, 1, 0.10f));
            DrawRect(new Rect2(barX, y, fill * cellW, 15), color);
            DrawRect(new Rect2(barX, y, cells * cellW, 15), new Color(0, 0, 0, 0.4f), false, 1f);
            DrawString(font, new Vector2(barX + cells * cellW + 10, y + 13), value,
                HorizontalAlignment.Left, -1, 13, new Color(0.92f, 0.92f, 0.92f));
        }
    }
}
