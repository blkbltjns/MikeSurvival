using System;
using System.Collections.Generic;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>The strip's surface decoration, drawn in world coordinates from a
/// seeded layout: every ~7 m along the drawn ground a jittered grass tuft,
/// rock or surface tick, pebbles scattered in the soil, and a distance post
/// with a label every 100 m. Everything is anchored to its world position and
/// laid out once, so the world's own scroll carries it past the camera.</summary>
public partial class TerrainDeco : Node2D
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
    private const float MarkerSpacingM = 100.0f;

    /// <summary>Surface features keep this far from a post, in metres.</summary>
    private const float MarkerClearanceM = 4.0f;

    private static readonly Color GrassColor = new Color(0.30f, 0.52f, 0.24f);
    private static readonly Color RockColor = new Color(0.52f, 0.49f, 0.44f);
    private static readonly Color TickColor = new Color(0.30f, 0.23f, 0.15f);
    private static readonly Color PebbleColor = new Color(0.30f, 0.23f, 0.16f);
    private static readonly Color PostColor = new Color(0.35f, 0.25f, 0.16f);
    private static readonly Color PostPlateColor = new Color(0.90f, 0.87f, 0.78f);
    private static readonly Color PostTextColor = new Color(0.16f, 0.13f, 0.10f);

    private readonly List<(Vector2 Pos, float Angle, float Height)> _tufts
        = new List<(Vector2 Pos, float Angle, float Height)>();
    private readonly List<(Vector2 Pos, float HalfWidth, float Height)> _rocks
        = new List<(Vector2 Pos, float HalfWidth, float Height)>();
    private readonly List<(Vector2 Pos, float Angle)> _ticks
        = new List<(Vector2 Pos, float Angle)>();
    private readonly List<(Vector2 Pos, float Radius)> _pebbles
        = new List<(Vector2 Pos, float Radius)>();
    private readonly List<(float X, float SurfaceY)> _markers
        = new List<(float X, float SurfaceY)>();

    /// <summary>Lays out every feature once from the ground's drawn profile,
    /// which may run past the strip's ends: features ride it everywhere,
    /// posts mark only the whole hundreds of metres.</summary>
    public void Build(Vector2[] groundPoints, float metrePx)
    {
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
                _ticks.Add((new Vector2(x, y), angle));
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

        int markerStepM = (int)MarkerSpacingM;
        int firstMarkerM = (int)MathF.Ceiling(firstXM / MarkerSpacingM)
            * markerStepM;
        for (int metres = firstMarkerM; metres <= lastXM;
            metres += markerStepM)
        {
            float x = metres * metrePx;
            float surfaceY = SurfaceYAt(x, groundPoints);
            _markers.Add((x, surfaceY));
            AddChild(MarkerLabel($"{metres} m", x, surfaceY));
        }
    }

    public override void _Draw()
    {
        foreach (var (pos, radius) in _pebbles)
            DrawCircle(pos, radius, PebbleColor);

        foreach (var (pos, angle) in _ticks)
        {
            var normal = new Vector2(MathF.Sin(angle), -MathF.Cos(angle));
            DrawLine(pos - normal * 3f, pos + normal * 5f, TickColor, 2.5f,
                true);
        }

        foreach (var (pos, halfWidth, height) in _rocks)
        {
            DrawColoredPolygon(new[]
            {
                pos + new Vector2(-halfWidth, 0f),
                pos + new Vector2(-halfWidth * 0.5f, -height),
                pos + new Vector2(halfWidth * 0.6f, -height * 0.75f),
                pos + new Vector2(halfWidth, 0f),
            }, RockColor);
        }

        foreach (var (pos, angle, height) in _tufts)
        {
            foreach (float lean in new[] { -0.35f, 0.0f, 0.35f })
            {
                var blade = new Vector2(MathF.Sin(angle + lean),
                    -MathF.Cos(angle + lean));
                DrawLine(pos, pos + blade * height, GrassColor, 2f, true);
            }
        }

        foreach (var (x, surfaceY) in _markers)
        {
            DrawRect(new Rect2(x - 3f, surfaceY - 80f, 6f, 80f), PostColor);
            DrawRect(new Rect2(x - 31f, surfaceY - 104f, 62f, 24f), PostColor);
            DrawRect(new Rect2(x - 29f, surfaceY - 102f, 58f, 20f),
                PostPlateColor);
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
        => MathF.Abs(xM - MathF.Round(xM / MarkerSpacingM) * MarkerSpacingM)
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
