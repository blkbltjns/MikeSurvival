using System;
using System.Collections.Generic;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>The far background: a distant ridge silhouette, drawn once from a
/// seeded skyline and positioned by Main at a fraction of the camera's speed,
/// so the walk reads as motion through depth while the strip itself streams
/// past at full speed.</summary>
public partial class RidgeLayer : Node2D
{
    /// <summary>Fraction of the camera's speed the ridge scrolls at.</summary>
    public const float ScrollFactor = 0.3f;

    private const int Seed = 1732;

    private static readonly Color RidgeColor = new Color(0.44f, 0.51f, 0.60f);

    /// <summary>The skyline's local x span, wide enough to cover the whole
    /// strip at the ridge's scroll factor.</summary>
    private const float FromX = -2000.0f;
    private const float ToX = 5000.0f;

    /// <summary>Peak heights above the horizon line, in pixels.</summary>
    private const float MinPeakPx = 15.0f;
    private const float MaxPeakPx = 110.0f;

    /// <summary>The horizon line's y in the ridge's local coordinates, which
    /// track the camera's centre, and how far below it the silhouette is
    /// filled before the ground draws over it.</summary>
    private const float HorizonY = -60.0f;
    private const float FillToY = 240.0f;

    private Vector2[] _skyline = Array.Empty<Vector2>();

    /// <summary>Draws the seeded skyline once.</summary>
    public void Build()
    {
        var random = new Random(Seed);
        var points = new List<Vector2> { new Vector2(FromX, HorizonY) };
        for (float x = FromX; x < ToX;)
        {
            x += 260f + 300f * (float)random.NextDouble();
            float height = MinPeakPx
                + (MaxPeakPx - MinPeakPx) * (float)random.NextDouble();
            points.Add(new Vector2(x, HorizonY - height));
        }
        points.Add(new Vector2(ToX, HorizonY));
        _skyline = points.ToArray();
    }

    public override void _Draw()
    {
        if (_skyline.Length < 2) return;
        var polygon = new Vector2[_skyline.Length + 2];
        _skyline.CopyTo(polygon, 0);
        polygon[_skyline.Length] = new Vector2(_skyline[_skyline.Length - 1].X,
            FillToY);
        polygon[_skyline.Length + 1] = new Vector2(_skyline[0].X, FillToY);
        DrawColoredPolygon(polygon, RidgeColor);
    }
}
