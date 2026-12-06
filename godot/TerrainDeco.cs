using System;
using System.Collections.Generic;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>The strip's surface decoration, drawn in world coordinates from a
/// seeded layout: jittered grass tufts, rocks or surface ticks every ~7 m,
/// pebbles in the soil, and a distance post with a label every 100 m. All
/// features are anchored to their world position and laid out once.</summary>
public partial class GroundProps : Node2D
{
    private const int Seed = 1732;

    /// <summary>Spacing of the surface-feature stations, in metres.</summary>
    private const float StationSpacingM = 7.0f;

    /// <summary>Each station's feature sits within this far of the station,
    /// in metres.</summary>
    private const float StationJitterM = 2.0f;

    /// <summary>Spacing of the pebble stations, in metres.</summary>
    private const float PebbleSpacingM = 3.5f;

    /// <summary>Spacing of the distance posts, in metres.</summary>
    private const float PostSpacingM = 100.0f;

    /// <summary>Surface features keep this far from a post, in metres.</summary>
    private const float MarkerClearanceM = 4.0f;

    private static readonly float[] TuftLeans = { -0.35f, 0.0f, 0.35f };

    private static readonly Color GrassColor = new Color(0.30f, 0.52f, 0.24f);
    private static readonly Color RockColor = new Color(0.52f, 0.49f, 0.44f);
    private static readonly Color MarkColor = new Color(0.30f, 0.23f, 0.15f);
    private static readonly Color PebbleColor = new Color(0.30f, 0.23f, 0.16f);
    private static readonly Color PostColor = new Color(0.35f, 0.25f, 0.16f);
    private static readonly Color PostPlateColor = new Color(0.90f, 0.87f, 0.78f);
    private static readonly Color PostTextColor = new Color(0.16f, 0.13f, 0.10f);

    private readonly List<(Vector2 Pos, float Angle, float Height)> _tufts
        = new List<(Vector2 Pos, float Angle, float Height)>();
    private readonly List<(Vector2 Pos, float HalfWidth, float Height)> _rocks
        = new List<(Vector2 Pos, float HalfWidth, float Height)>();
    private readonly List<(Vector2 Pos, float Angle)> _marks
        = new List<(Vector2 Pos, float Angle)>();
    private readonly List<(Vector2 Pos, float Radius)> _pebbles
        = new List<(Vector2 Pos, float Radius)>();
    private readonly List<(float X, float SurfaceY)> _posts
        = new List<(float X, float SurfaceY)>();

    private Palette.Key _look = Palette.At(6.0);
    private float _windPhase;
    private float _windStrength;

    /// <summary>How much beyond the frame's edges a prop still draws, and the
    /// window this frame's update set.</summary>
    private const float CullMarginPx = 120.0f;
    private float _viewLeft;
    private float _viewRight;

    /// <summary>This frame's light and wind, so the ground's detail turns
    /// with the day and its blades bend with the gusts.</summary>
    public void Update(Palette.Key look, float windPhase, float windStrength,
        float viewCentreX, float viewWidthPx)
    {
        _look = look;
        _windPhase = windPhase;
        _windStrength = windStrength;
        _viewLeft = viewCentreX - viewWidthPx * 0.5f - CullMarginPx;
        _viewRight = viewCentreX + viewWidthPx * 0.5f + CullMarginPx;
        QueueRedraw();
    }

    /// <summary>Lays out every feature once from the ground's drawn
    /// profile.</summary>
    public void Build(Vector2[] groundPoints, float metrePx)
    {
        _tufts.Clear();
        _rocks.Clear();
        _marks.Clear();
        _pebbles.Clear();
        _posts.Clear();
        foreach (Node child in GetChildren())
        {
            RemoveChild(child);
            child.QueueFree();
        }
        float firstXM = groundPoints[0].X / metrePx;
        float lastXM = groundPoints[groundPoints.Length - 1].X / metrePx;
        var random = new Random(Seed);

        for (float stationM = firstXM; stationM <= lastXM;
            stationM += StationSpacingM)
        {
            float featureM = stationM + Jitter(random, StationJitterM);
            if (NearMarker(featureM)) continue;
            float x = featureM * metrePx;
            float y = SurfaceYAt(x, groundPoints);
            float angle = SurfaceAngleAt(x, groundPoints);
            float roll = random.Next(6);
            if (roll <= 2)
            {
                _tufts.Add((new Vector2(x, y), angle,
                    7f + 5f * (float)random.NextDouble()));
            }
            else if (roll <= 4)
            {
                _rocks.Add((new Vector2(x, y),
                    3.5f + 3f * (float)random.NextDouble(),
                    3.5f + 4f * (float)random.NextDouble()));
            }
            else
            {
                _marks.Add((new Vector2(x, y), angle));
            }
        }

        for (float stationM = firstXM; stationM <= lastXM;
            stationM += PebbleSpacingM)
        {
            float x = (stationM + Jitter(random, 1.5f)) * metrePx;
            float depthPx = 12f + 58f * (float)random.NextDouble();
            _pebbles.Add((new Vector2(x, SurfaceYAt(x, groundPoints) + depthPx),
                1.5f + 2f * (float)random.NextDouble()));
        }

        int markerStepM = (int)PostSpacingM;
        int firstMarkerM = (int)MathF.Ceiling(firstXM / PostSpacingM)
            * markerStepM;
        for (int metres = firstMarkerM; metres <= lastXM;
            metres += markerStepM)
        {
            float x = metres * metrePx;
            float surfaceY = SurfaceYAt(x, groundPoints);
            _posts.Add((x, surfaceY));
            AddChild(MarkerLabel($"{metres} m", x, surfaceY));
        }
    }

    public override void _Draw()
    {
        Color Pebble = Palette.Lit(PebbleColor, _look);
        Color Mark = Palette.Lit(MarkColor, _look);
        Color Rock = Palette.Lit(RockColor, _look);
        Color Grass = Palette.Lit(GrassColor, _look);
        Color Post = Palette.Lit(PostColor, _look);
        Color Plate = Palette.Lit(PostPlateColor, _look);

        foreach (var (pos, radius) in _pebbles)
        {
            if (pos.X < _viewLeft || pos.X > _viewRight) continue;
            DrawCircle(pos, radius, Pebble);
        }

        foreach (var (pos, angle) in _marks)
        {
            if (pos.X < _viewLeft || pos.X > _viewRight) continue;
            var normal = new Vector2(MathF.Sin(angle), -MathF.Cos(angle));
            DrawLine(pos - normal * 3f, pos + normal * 5f, Mark, 2.5f,
                true);
        }

        foreach (var (pos, halfWidth, height) in _rocks)
        {
            if (pos.X < _viewLeft || pos.X > _viewRight) continue;
            DrawColoredPolygon(new[]
            {
                pos + new Vector2(-halfWidth, 0f),
                pos + new Vector2(-halfWidth * 0.5f, -height),
                pos + new Vector2(halfWidth * 0.6f, -height * 0.75f),
                pos + new Vector2(halfWidth, 0f),
            }, Rock);
        }

        foreach (var (pos, angle, height) in _tufts)
        {
            if (pos.X < _viewLeft || pos.X > _viewRight) continue;
            // The gust leans the whole tuft, strongest at the tip.
            float Bend = MathF.Sin(_windPhase * 1.3f + pos.X * 0.013f)
                * _windStrength * height * 0.42f;
            foreach (float lean in TuftLeans)
            {
                var blade = new Vector2(MathF.Sin(angle + lean),
                    -MathF.Cos(angle + lean));
                var Tip = pos + blade * height;
                DrawLine(pos, Tip + new Vector2(Bend, 0f), Grass, 2f, true);
            }
        }

        foreach (var (x, surfaceY) in _posts)
        {
            if (x < _viewLeft || x > _viewRight) continue;
            DrawRect(new Rect2(x - 3f, surfaceY - 80f, 6f, 80f), Post);
            DrawRect(new Rect2(x - 31f, surfaceY - 104f, 62f, 24f), Post);
            DrawRect(new Rect2(x - 29f, surfaceY - 102f, 58f, 20f),
                Plate);
        }
    }

    /// <summary>The post's label, centred on the plate above the post, in
    /// the deco's own world coordinates.</summary>
    private static Label MarkerLabel(string text, float x, float surfaceY)
    {
        var label = new Label
        {
            Text = text,
            Position = new Vector2(x - 29f, surfaceY - 102f),
            Size = new Vector2(58f, 20f),
        };
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.AddThemeFontSizeOverride("font_size", 13);
        label.AddThemeColorOverride("font_color", PostTextColor);
        return label;
    }

    private static bool NearMarker(float xM)
        => MathF.Abs(xM - MathF.Round(xM / PostSpacingM) * PostSpacingM)
            < MarkerClearanceM;

    private static float Jitter(Random random, float rangeM)
        => (float)(random.NextDouble() * 2.0 - 1.0) * rangeM;

    private static float SurfaceYAt(float x, Vector2[] points)
    {
        for (int i = 0; i + 1 < points.Length; i++)
        {
            if (x < points[i].X || x > points[i + 1].X) continue;
            float span = points[i + 1].X - points[i].X;
            return Mathf.Lerp(points[i].Y, points[i + 1].Y,
                span <= 0.0f ? 0.0f : (x - points[i].X) / span);
        }
        return points[points.Length - 1].Y;
    }

    private static float SurfaceAngleAt(float x, Vector2[] points)
    {
        for (int i = 0; i + 1 < points.Length; i++)
        {
            if (x < points[i].X || x > points[i + 1].X) continue;
            return MathF.Atan2(points[i + 1].Y - points[i].Y,
                points[i + 1].X - points[i].X);
        }
        return 0.0f;
    }
}
