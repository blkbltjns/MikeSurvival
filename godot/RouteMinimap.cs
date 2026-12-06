using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>Compact elevation-profile strip in the top-left corner showing
/// each terrain stretch, its grade shape, and the survivor's live position
/// along the route.</summary>
public partial class RouteMinimap : Control
{
    private const float BoxWidth = 300f;
    private const float BoxHeight = 76f;
    private const float PadX = 12f;
    private const float TopPad = 20f;
    private const float BottomPad = 14f;

    private static readonly Color BgColor = new Color(0.04f, 0.05f, 0.07f, 0.66f);
    private static readonly Color BorderColor = new Color(0.72f, 0.76f, 0.80f, 0.30f);
    private static readonly Color MarkerColor = new Color(0.98f, 0.86f, 0.34f);
    private static readonly Color TextDim = new Color(0.74f, 0.78f, 0.82f);

    private sealed record Segment(Vector2 From, Vector2 To, Color Fill, Color Top);

    private readonly List<Segment> _segments = new();
    private double _totalMeters = 1.0;
    private double _minElev;
    private double _maxElev = 1.0;
    private double _positionMeters;
    private double _elevationMeters;
    private Label _headerLabel = null!;

    public void Build(Route route)
    {
        Position = new Vector2(20f, 20f);
        Size = new Vector2(BoxWidth, BoxHeight);

        if (_headerLabel is null)
        {
            _headerLabel = new Label
            {
                Position = new Vector2(PadX, 4f),
                Text = "ROUTE PROFILE",
            };
            _headerLabel.AddThemeFontSizeOverride("font_size", 11);
            _headerLabel.AddThemeColorOverride("font_color", TextDim);
            AddChild(_headerLabel);
        }

        _segments.Clear();
        _totalMeters = Math.Max(1.0, route.TotalMeters.Meters().ToDisplayDouble());

        var raw = new List<(double X, double Elev, string Surface)>();
        _minElev = double.PositiveInfinity;
        _maxElev = double.NegativeInfinity;
        for (int i = 0; i < route.Stretches.Count; i++)
        {
            Meter at = route.StartOfStretch(i);
            double x = at.Meters().ToDisplayDouble();
            double e = route.ElevationAt(at).Meters().ToDisplayDouble();
            _minElev = Math.Min(_minElev, e);
            _maxElev = Math.Max(_maxElev, e);
            raw.Add((x, e, route.Stretches[i].SurfaceName));
        }
        double endE = route.ElevationAt(route.TotalMeters).Meters().ToDisplayDouble();
        _minElev = Math.Min(_minElev, endE);
        _maxElev = Math.Max(_maxElev, endE);
        raw.Add((_totalMeters, endE, route.Stretches[^1].SurfaceName));

        if (_maxElev - _minElev < 5.0)
            _maxElev = _minElev + 5.0;

        for (int i = 0; i + 1 < raw.Count; i++)
        {
            Vector2 from = Plot(raw[i].X, raw[i].Elev);
            Vector2 to = Plot(raw[i + 1].X, raw[i + 1].Elev);
            Color top = SurfaceColor(raw[i].Surface);
            Color fill = new Color(top.R * 0.45f, top.G * 0.45f, top.B * 0.45f, 0.72f);
            _segments.Add(new Segment(from, to, fill, top));
        }
    }

    public void UpdatePosition(double positionMeters, double elevationMeters,
        string surfaceName)
    {
        _positionMeters = positionMeters;
        _elevationMeters = elevationMeters;
        _headerLabel.Text =
            $"ROUTE  ·  {positionMeters:0} / {_totalMeters:0} m  ·  {surfaceName}";
        QueueRedraw();
    }

    public override void _Draw()
    {
        var rect = new Rect2(Vector2.Zero, Size);
        DrawRect(rect, BgColor, filled: true);
        DrawRect(rect, BorderColor, filled: false, width: 1f);

        float baseY = BoxHeight - BottomPad;
        foreach (Segment seg in _segments)
        {
            if (seg.From.Y < baseY - 0.5f || seg.To.Y < baseY - 0.5f)
            {
                DrawColoredPolygon(new[]
                {
                    seg.From,
                    seg.To,
                    new Vector2(seg.To.X, baseY),
                    new Vector2(seg.From.X, baseY),
                }, seg.Fill);
            }
            DrawLine(seg.From, seg.To, seg.Top, 2.0f, antialiased: true);
        }

        Vector2 marker = Plot(_positionMeters, _elevationMeters);
        DrawLine(new Vector2(marker.X, TopPad), new Vector2(marker.X, baseY),
            new Color(MarkerColor.R, MarkerColor.G, MarkerColor.B, 0.45f), 1.0f);
        DrawCircle(marker, 3.8f, MarkerColor);
    }

    private Vector2 Plot(double xMeters, double elevMeters)
    {
        float innerW = BoxWidth - PadX * 2f;
        float innerH = BoxHeight - TopPad - BottomPad;
        float u = (float)Math.Clamp(xMeters / _totalMeters, 0.0, 1.0);
        float v = (float)Math.Clamp((elevMeters - _minElev) / (_maxElev - _minElev), 0.0, 1.0);
        return new Vector2(PadX + u * innerW, TopPad + (1f - v) * innerH);
    }

    private static Color SurfaceColor(string surface) => surface switch
    {
        "grass" => new Color(0.42f, 0.70f, 0.36f),
        "dirt" => new Color(0.64f, 0.48f, 0.32f),
        "rock" or "stone" => new Color(0.62f, 0.65f, 0.70f),
        "snow" or "ice" => new Color(0.84f, 0.90f, 0.96f),
        "gravel" => new Color(0.56f, 0.54f, 0.50f),
        "road" => new Color(0.46f, 0.48f, 0.52f),
        "sand" => new Color(0.82f, 0.72f, 0.46f),
        "mud" => new Color(0.44f, 0.34f, 0.24f),
        "forest" => new Color(0.28f, 0.54f, 0.32f),
        _ => new Color(0.55f, 0.60f, 0.55f),
    };
}
