using System;
using System.Collections.Generic;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>The country behind the strip, in three bands that each scroll at
/// their own fraction of the camera: a far snow-capped range, rolling
/// forested hills, and a near treeline of firs. Every band is drawn from a
/// seeded skyline, tinted by the day's light and washed toward the horizon's
/// haze by its distance, which is what makes the depth read.</summary>
public partial class Backdrop : Node2D
{
    private const int Seed = 1732;

    /// <summary>The line the land sits on, in this node's own coordinates;
    /// Main keeps the node level with the camera. It sits just under the
    /// ground's own surface line, so no gap shows between the two.</summary>
    private const float HorizonY = 26.0f;

    /// <summary>How far below the horizon each band is filled before the
    /// ground draws over its base.</summary>
    private const float FillToY = 320.0f;

    /// <summary>The band geometry's own span, wide enough to cover the whole
    /// strip at every scroll fraction.</summary>
    private const float FromX = -2600.0f;
    private const float ToX = 9600.0f;

    /// <summary>One band of country.</summary>
    private sealed class Band
    {
        public float Factor;
        public Color Base;
        public float Haze;
        public Vector2[] Skyline = Array.Empty<Vector2>();
        public Vector2[] FilledSkyline = Array.Empty<Vector2>();
        public Vector2[] SnowCaps = Array.Empty<Vector2>();
        public List<(Vector2 Left, Vector2 Apex, Vector2 Right)> Peaks = new();
        public List<(float X, float Y, float Height, float Width, float Tint)>
            Firs = new();
    }

    private readonly List<Band> _bands = new List<Band>();
    private float _cameraX;

    /// <summary>The frame's width, which is what each band's own window onto
    /// the country is worked out from: a band drawn under its own scroll
    /// shows only a slice of itself, and only that slice is worth drawing.
    /// </summary>
    private float _viewWidthPx = 1600f;
    private double _hour = 6.0;
    private Palette.Key _look = Palette.At(6.0);

    /// <summary>Draws the three skylines once.</summary>
    public void Build()
    {
        _bands.Add(BuildFarRange());
        _bands.Add(BuildHills());
        _bands.Add(BuildTreeline());
    }

    /// <summary>Every frame's inputs: where the camera stands and the
    /// hour.</summary>
    public void Update(float cameraX, double hour, Palette.Key look,
        float viewWidthPx)
    {
        _cameraX = cameraX;
        _hour = hour;
        _look = look;
        _viewWidthPx = viewWidthPx;
        QueueRedraw();
    }

    private static Band BuildFarRange()
    {
        var Random = new Random(Seed);
        var Band = new Band
        {
            Factor = 0.12f,
            Base = new Color(0.46f, 0.50f, 0.58f),
            Haze = 0.70f,
        };
        var Points = new List<Vector2> { new Vector2(FromX, HorizonY) };
        var Caps = new List<Vector2>();
        float X = FromX;
        while (X < ToX)
        {
            float Width = 190f + 300f * (float)Random.NextDouble();
            float Height = 70f + 130f * (float)Random.NextDouble();
            float Apex = X + Width * 0.5f;
            var Peak = new Vector2(Apex, HorizonY - Height);
            var Saddle = new Vector2(Apex + Width * 0.5f,
                HorizonY - Height * 0.28f);
            var Foot = new Vector2(X, HorizonY - (Height * 0.28f
                + 18f * (float)Random.NextDouble()));
            Points.Add(Peak);
            Caps.Add(Peak);
            Band.Peaks.Add((Foot, Peak, Saddle));
            Points.Add(Saddle);
            X = Apex + Width * 0.5f;
        }
        Points.Add(new Vector2(ToX, HorizonY));
        Band.Skyline = Points.ToArray();
        Band.FilledSkyline = Filled(Band.Skyline);
        Band.SnowCaps = Caps.ToArray();
        return Band;
    }

    private static Band BuildHills()
    {
        var Random = new Random(Seed + 31);
        var Band = new Band
        {
            Factor = 0.30f,
            Base = new Color(0.30f, 0.38f, 0.36f),
            Haze = 0.42f,
        };
        var Points = new List<Vector2> { new Vector2(FromX, HorizonY) };
        float X = FromX;
        float Height = 40f;
        while (X < ToX)
        {
            float Step = 120f + 200f * (float)Random.NextDouble();
            Height += (float)(Random.NextDouble() * 2.0 - 1.0) * 34f;
            Height = Mathf.Clamp(Height, 22f, 118f);
            X += Step;
            Points.Add(new Vector2(X, HorizonY - Height));
        }
        Points.Add(new Vector2(ToX, HorizonY));
        Band.Skyline = Points.ToArray();
        Band.FilledSkyline = Filled(Band.Skyline);
        return Band;
    }

    private static Band BuildTreeline()
    {
        var Random = new Random(Seed + 97);
        var Band = new Band
        {
            Factor = 0.55f,
            Base = new Color(0.20f, 0.27f, 0.24f),
            Haze = 0.14f,
        };
        var Points = new List<Vector2> { new Vector2(FromX, HorizonY) };
        float X = FromX;
        while (X < ToX)
        {
            float Step = 90f + 160f * (float)Random.NextDouble();
            X += Step;
            Points.Add(new Vector2(X, HorizonY - (8f + 26f * (float)Random.NextDouble())));
        }
        Points.Add(new Vector2(ToX, HorizonY));
        Band.Skyline = Points.ToArray();
        Band.FilledSkyline = Filled(Band.Skyline);

        for (float TreeX = FromX + 30f; TreeX < ToX; TreeX += 26f)
        {
            // Gaps and pairs, so the treeline reads as woods rather than a
            // fence: some stations are skipped, some carry two trees.
            double Roll = Random.NextDouble();
            if (Roll < 0.22) continue;
            float Height = 20f + 46f * (float)Random.NextDouble();
            AddFir(Band, Random, TreeX, Height);
            if (Roll > 0.82)
                AddFir(Band, Random, TreeX + 13f, Height * 0.72f);
        }
        return Band;
    }

    private static void AddFir(Band band, Random random, float x, float height)
    {
        band.Firs.Add((x, SurfaceAt(band.Skyline, x) + 2f, height,
            height * (0.26f + 0.12f * (float)random.NextDouble()),
            (float)random.NextDouble()));
    }

    /// <summary>The stretch of a band the camera can see, worked out from the
    /// offset the band is drawn under.</summary>
    private float _viewLeft;
    private float _viewRight;

    public override void _Draw()
    {
        foreach (Band Band in _bands)
        {
            DrawSetTransform(new Vector2(_cameraX * (1.0f - Band.Factor), 0f),
                0f, Vector2.One);
            _viewLeft = _cameraX * Band.Factor - _viewWidthPx * 0.5f - 220f;
            _viewRight = _cameraX * Band.Factor + _viewWidthPx * 0.5f + 220f;
            Color Land = Palette.Hazy(Palette.Lit(Band.Base, _look), _look,
                HazeAt(Band.Haze));
            DrawColoredPolygon(Band.FilledSkyline, Land);
            DrawBandHaze(Band);

            // The peaks are faceted: the side the sun stands on catches the
            // light, the other falls into its own shadow.
            if (Band.Peaks.Count > 0)
            {
                bool SunRight = Palette.Azimuth(_hour) >= 0.5f;
                float PeakHaze = HazeAt(Band.Haze);
                Color Lit = Palette.Hazy(Palette.Lit(
                    Band.Base.Lerp(Colors.White, 0.12f), _look), _look,
                    PeakHaze);
                Color Shade = Palette.Hazy(Palette.Lit(
                    Band.Base.Lerp(Colors.Black, 0.17f), _look), _look,
                    PeakHaze);
                foreach (var (Left, Apex, Right) in Band.Peaks)
                {
                    if (Right.X < _viewLeft || Left.X > _viewRight) continue;
                    var Foot = new Vector2(Apex.X, MathF.Max(Left.Y, Right.Y));
                    DrawColoredPolygon(new[] { Left, Apex, Foot },
                        SunRight ? Shade : Lit);
                    DrawColoredPolygon(new[] { Apex, Right, Foot },
                        SunRight ? Lit : Shade);
                }
            }

            if (Band.SnowCaps.Length > 0)
            {
                Color Snow = Palette.Hazy(
                    Palette.Lit(new Color(0.90f, 0.92f, 0.96f), _look), _look,
                    HazeAt(Band.Haze) * 0.75f);
                foreach (var Apex in Band.SnowCaps)
                {
                    if (Apex.X < _viewLeft || Apex.X > _viewRight) continue;
                    DrawColoredPolygon(new[]
                    {
                        Apex + new Vector2(-13f, 16f),
                        Apex + new Vector2(13f, 16f),
                        Apex + new Vector2(4f, 3f),
                        Apex + new Vector2(-3f, 9f),
                        Apex + new Vector2(-8f, 2f),
                    }, Snow);
                }
            }

            // The crest the sun catches, which is what makes the far land
            // read as land and not as a hole cut out of the sky.
            Color Crest = Palette.Hazy(
                Palette.Lit(Band.Base.Lerp(Colors.White, 0.35f), _look), _look,
                HazeAt(Band.Haze) * 0.85f);
            DrawPolyline(Band.Skyline, Crest, 1.6f, true);

            foreach (var (X, Y, Height, Width, Tint) in Band.Firs)
            {
                if (X < _viewLeft || X > _viewRight) continue;
                DrawFir(X, Y, Height, Width,
                    Land.Lerp(Tint >= 0.5f ? Colors.Black : Land.Darkened(0.3f),
                        MathF.Abs(Tint - 0.5f) * 0.5f));
            }
        }
        DrawSetTransform(Vector2.Zero, 0f, Vector2.One);
    }

    /// <summary>How much air stands between the camera and a band: distance
    /// hazes a band by day, and at night the land goes to silhouette
    /// instead, so the far range does not glow while the sky is dark.</summary>
    private float HazeAt(float bandHaze)
    {
        float Daylight = Mathf.Clamp(Palette.Elevation(_hour) * 1.8f, 0.0f, 1.0f);
        return bandHaze * (0.28f + 0.72f * Daylight);
    }

    /// <summary>The band's own air: strips of haze thickening downward from
    /// its crest, so the land behind sits back into the distance instead of
    /// standing up as a flat wall.</summary>
    private void DrawBandHaze(Band band)
    {
        const int Strips = 9;
        float Strength = 0.10f + 0.30f * band.Haze;
        for (int i = 0; i < Strips; i++)
        {
            float T = i / (float)(Strips - 1);
            float Depth = 26f + T * 150f;
            DrawRect(new Rect2(FromX, HorizonY - 90f + Depth,
                ToX - FromX, 150f / Strips + 1f),
                new Color(_look.Haze.R, _look.Haze.G, _look.Haze.B,
                    Strength * (1.0f - T * 0.55f) / Strips * 2.2f));
        }
    }

    /// <summary>A fir: three stacked skirts over a stub of trunk.</summary>
    private void DrawFir(float x, float y, float height, float width, Color color)
    {
        DrawRect(new Rect2(x - 1.5f, y - height * 0.12f, 3f, height * 0.14f),
            color.Darkened(0.25f));
        DrawColoredPolygon(new[]
        {
            new Vector2(x - width, y - height * 0.28f),
            new Vector2(x + width, y - height * 0.28f),
            new Vector2(x, y - height * 0.66f),
        }, color);
        DrawColoredPolygon(new[]
        {
            new Vector2(x - width * 0.78f, y - height * 0.54f),
            new Vector2(x + width * 0.78f, y - height * 0.54f),
            new Vector2(x, y - height * 0.86f),
        }, color);
        DrawColoredPolygon(new[]
        {
            new Vector2(x - width * 0.52f, y - height * 0.78f),
            new Vector2(x + width * 0.52f, y - height * 0.78f),
            new Vector2(x, y - height),
        }, color);
    }

    /// <summary>A skyline closed into a fillable polygon down to the band's
    /// fill depth.</summary>
    private static Vector2[] Filled(Vector2[] skyline)
    {
        var Polygon = new Vector2[skyline.Length + 2];
        skyline.CopyTo(Polygon, 0);
        Polygon[skyline.Length] = new Vector2(skyline[^1].X, FillToY);
        Polygon[skyline.Length + 1] = new Vector2(skyline[0].X, FillToY);
        return Polygon;
    }

    /// <summary>The skyline's height at an x, lerped along its segment.</summary>
    private static float SurfaceAt(Vector2[] points, float x)
    {
        for (int i = 0; i + 1 < points.Length; i++)
        {
            if (x < points[i].X || x > points[i + 1].X) continue;
            float Span = points[i + 1].X - points[i].X;
            return Mathf.Lerp(points[i].Y, points[i + 1].Y,
                Span <= 0f ? 0f : (x - points[i].X) / Span);
        }
        return HorizonY;
    }
}
