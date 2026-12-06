using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>The ground the survivor walks on, drawn as material and depth:
/// each stretch of route takes its own surface's colours, the soil falls from
/// the lit body to a deep tone in bands, the surface carries a lit layer with
/// an organic lower edge and its own scatter — gravel, grass, snow, sand —
/// and broad tonal patches and buried stones keep a long stretch from reading
/// as one fill. The whole ground is tinted by the hour, so dawn and dusk
/// reach it like they reach the sky. Only the runs and the detail the camera
/// can see are drawn, which is what keeps a long strip at a frame's cost.
/// </summary>
public partial class GroundRenderer : Node2D
{
    private const int Seed = 5150;

    /// <summary>How deep the drawn soil goes, in pixels: shallow enough that
    /// the fall to the deep tone happens inside the frame, which is what
    /// gives the ground its weight.</summary>
    private const float SoilDepthPx = 210.0f;

    /// <summary>How many bands the soil's depth gradient is cut into.</summary>
    private const int DepthBands = 14;

    /// <summary>The lit surface layer's thickness, in pixels.</summary>
    private const float SurfaceLayerPx = 8.0f;

    /// <summary>How far apart the surface layer's own samples are, in
    /// pixels.</summary>
    private const float SurfaceSamplePx = 19.0f;

    /// <summary>How much beyond the frame's own edges a feature still draws,
    /// so nothing pops in at the edge.</summary>
    private const float CullMarginPx = 90.0f;

    /// <summary>What a surface is made of: the colour in the light, the
    /// colour of the soil just below it, the colour deep down, and what
    /// scatters along its top.</summary>
    private sealed record GroundMaterial(Color Top, Color Body, Color Deep, Fringe Kind);

    private enum Fringe { None, Grass, Gravel, Snow, Sand, Rock, Mud }

    private static readonly Dictionary<string, GroundMaterial> Materials = new()
    {
        ["road"] = new GroundMaterial(new Color(0.58f, 0.50f, 0.41f),
            new Color(0.45f, 0.37f, 0.29f), new Color(0.24f, 0.19f, 0.15f),
            Fringe.Gravel),
        ["grass"] = new GroundMaterial(new Color(0.38f, 0.56f, 0.29f),
            new Color(0.34f, 0.28f, 0.19f), new Color(0.17f, 0.14f, 0.10f),
            Fringe.Grass),
        ["dirt"] = new GroundMaterial(new Color(0.54f, 0.42f, 0.30f),
            new Color(0.43f, 0.33f, 0.23f), new Color(0.23f, 0.17f, 0.12f),
            Fringe.Mud),
        ["rock"] = new GroundMaterial(new Color(0.52f, 0.50f, 0.47f),
            new Color(0.41f, 0.39f, 0.37f), new Color(0.21f, 0.20f, 0.19f),
            Fringe.Rock),
        ["stone"] = new GroundMaterial(new Color(0.60f, 0.59f, 0.56f),
            new Color(0.47f, 0.46f, 0.44f), new Color(0.25f, 0.24f, 0.23f),
            Fringe.Rock),
        ["gravel"] = new GroundMaterial(new Color(0.54f, 0.52f, 0.48f),
            new Color(0.43f, 0.41f, 0.38f), new Color(0.23f, 0.22f, 0.20f),
            Fringe.Gravel),
        ["forest"] = new GroundMaterial(new Color(0.31f, 0.39f, 0.25f),
            new Color(0.29f, 0.24f, 0.17f), new Color(0.14f, 0.12f, 0.09f),
            Fringe.Grass),
        ["snow"] = new GroundMaterial(new Color(0.93f, 0.95f, 0.98f),
            new Color(0.79f, 0.84f, 0.91f), new Color(0.48f, 0.55f, 0.68f),
            Fringe.Snow),
        ["ice"] = new GroundMaterial(new Color(0.76f, 0.86f, 0.93f),
            new Color(0.62f, 0.75f, 0.85f), new Color(0.34f, 0.45f, 0.60f),
            Fringe.Snow),
        ["sand"] = new GroundMaterial(new Color(0.86f, 0.79f, 0.59f),
            new Color(0.75f, 0.67f, 0.48f), new Color(0.42f, 0.37f, 0.26f),
            Fringe.Sand),
        ["mud"] = new GroundMaterial(new Color(0.35f, 0.29f, 0.22f),
            new Color(0.27f, 0.22f, 0.16f), new Color(0.13f, 0.11f, 0.08f),
            Fringe.Mud),
    };

    /// <summary>One stretch of ground: its x span, its material, the two
    /// points that carry its straight length, the surface layer's own
    /// samples, and the detail laid along it.</summary>
    private sealed class Run
    {
        public float X0;
        public float X1;
        public GroundMaterial Material = Materials["dirt"];
        public List<Vector2> Profile = new();
        public List<Vector2> Surface = new();
        public List<(float X, float Y, float Scale)> Scatter = new();
        public List<(float X, float Y, float Radius)> Buried = new();
        public List<(float X, float Y, float RadiusX, float RadiusY, float Tint)>
            Patches = new();
    }

    private readonly List<Run> _runs = new List<Run>();
    private readonly Vector2[] _patchPolygon = new Vector2[18];
    private Palette.Key _look = Palette.At(6.0);
    private float _lightStrength = 1f;
    private float _viewLeft;
    private float _viewRight;

    /// <summary>Lays out the ground from the route and the drawn profile:
    /// one run per stretch, with its detail placed once.</summary>
    public void Build(Route route, Vector2[] profile, float metrePx)
    {
        _runs.Clear();
        var Random = new Random(Seed);
        var Scale = PixelsPerMetre.Create(metrePx);
        for (int i = 0; i < route.Stretches.Count; i++)
        {
            Stretch Stretch = route.Stretches[i];
            float X0 = route.StartOfStretch(i).Pixels(Scale);
            float X1 = (i + 1 < route.Stretches.Count
                ? route.StartOfStretch(i + 1)
                : route.TotalMeters).Pixels(Scale);
            var Run = new Run
            {
                X0 = X0,
                X1 = X1,
                Material = Materials.TryGetValue(Stretch.SurfaceName,
                    out GroundMaterial Found) ? Found : Materials["dirt"],
            };

            // A stretch of route holds one grade, so its length of ground is
            // a straight line: two points carry it, and the shapes built on
            // it stay simple.
            Run.Profile.Add(new Vector2(X0, SampleAt(profile, X0)));
            Run.Profile.Add(new Vector2(X1, SampleAt(profile, X1)));

            // The surface layer is sampled along the run instead, because its
            // lower edge wanders and needs points to wander between.
            for (float X = X0; X < X1; X += SurfaceSamplePx)
                Run.Surface.Add(new Vector2(X, SampleAt(profile, X)));
            Run.Surface.Add(new Vector2(X1, SampleAt(profile, X1)));

            for (float X = X0 + 4f; X < X1; X += 13f + 11f * (float)Random.NextDouble())
            {
                float Y = SampleAt(profile, X);
                Run.Scatter.Add((X, Y, 0.5f + (float)Random.NextDouble()));
            }

            for (float X = X0 + 12f; X < X1; X += 34f + 50f * (float)Random.NextDouble())
            {
                float Y = SampleAt(profile, X);
                Run.Patches.Add((X, Y + 14f + 70f * (float)Random.NextDouble(),
                    22f + 44f * (float)Random.NextDouble(),
                    8f + 20f * (float)Random.NextDouble(),
                    (float)Random.NextDouble() * 2f - 1f));
            }

            // Stones sitting in the soil, where the light still reaches them,
            // so the ground below the surface is not an empty fill.
            for (float X = X0 + 8f; X < X1; X += 26f + 40f * (float)Random.NextDouble())
            {
                float Y = SampleAt(profile, X);
                Run.Buried.Add((X, Y + 7f + 26f * (float)Random.NextDouble(),
                    2.2f + 4.4f * (float)Random.NextDouble()));
            }
            _runs.Add(Run);
        }
    }

    /// <summary>This frame's light and the window onto the strip: what the
    /// camera can see is all that gets drawn.</summary>
    public void Update(double hour, Palette.Key look, float viewCentreX,
        float viewWidthPx)
    {
        _look = look;
        float Elevation = Palette.Elevation(hour);
        _lightStrength = Mathf.Clamp(Elevation * 1.6f + 0.35f, 0.12f, 1.0f);
        _viewLeft = viewCentreX - viewWidthPx * 0.5f - CullMarginPx;
        _viewRight = viewCentreX + viewWidthPx * 0.5f + CullMarginPx;
        QueueRedraw();
    }

    /// <summary>The ground's own height at a world x: what the survivor's
    /// feet stand on, and where a shadow falls.</summary>
    public float SurfaceYAt(float x)
    {
        foreach (Run Run in _runs)
        {
            if (x < Run.Profile[0].X || x > Run.Profile[^1].X) continue;
            float Span = Run.Profile[1].X - Run.Profile[0].X;
            return Mathf.Lerp(Run.Profile[0].Y, Run.Profile[1].Y,
                Span <= 0f ? 0f : (x - Run.Profile[0].X) / Span);
        }
        return _runs.Count > 0 ? _runs[0].Profile[0].Y : 0f;
    }

    public override void _Draw()
    {
        for (int i = 0; i < _runs.Count; i++)
        {
            Run Run = _runs[i];
            // A run off the frame is skipped whole; the strip is long and the
            // frame is short.
            if (Run.X1 < _viewLeft || Run.X0 > _viewRight) continue;
            Color Top = Palette.Lit(Run.Material.Top, _look);
            Color Body = Palette.Lit(Run.Material.Body, _look);
            Color Deep = Palette.Lit(Run.Material.Deep, _look);

            DrawDepthBands(Run, Top, Body, Deep);
            DrawBuried(Run, Body);
            DrawPatches(Run, Top, Body);
            DrawSurfaceLayer(Run, Top, Body);
            DrawCrest(Run, Top);
            DrawScatter(Run, Top, Body);
            DrawSeamBlend(Run, i);
        }
    }

    /// <summary>Stones sitting in the soil just under the surface, catching a
    /// little of the light.</summary>
    private void DrawBuried(Run run, Color body)
    {
        Color Stone = body.Lerp(Colors.White, 0.20f);
        Color StoneDark = body.Lerp(Colors.Black, 0.30f);
        foreach (var (X, Y, Radius) in run.Buried)
        {
            if (X < _viewLeft || X > _viewRight) continue;
            DrawCircle(new Vector2(X, Y + Radius * 0.5f), Radius, StoneDark);
            DrawCircle(new Vector2(X - Radius * 0.25f, Y - Radius * 0.15f),
                Radius * 0.82f, Stone);
        }
    }

    /// <summary>Carries one material a little way into the next, fading as it
    /// goes, so the boundary between two surfaces reads as ground changing
    /// rather than as a cut.</summary>
    private void DrawSeamBlend(Run run, int index)
    {
        const int Steps = 9;
        const float WidthPx = 26.0f;
        if (index + 1 >= _runs.Count) return;
        Run Next = _runs[index + 1];
        Color Leaving = Palette.Lit(run.Material.Body, _look);
        float StartX = Next.X0;
        float Slope = (Next.Profile[1].Y - Next.Profile[0].Y)
            / Mathf.Max(1f, Next.Profile[1].X - Next.Profile[0].X);
        float DeepY = Next.Profile[0].Y + 420f;
        for (int i = 0; i < Steps; i++)
        {
            float T = i / (float)Steps;
            float X0 = StartX + T * WidthPx;
            float X1 = StartX + (i + 1) / (float)Steps * WidthPx;
            if (X1 < _viewLeft || X0 > _viewRight) continue;
            DrawShape(new[]
            {
                new Vector2(X0, Next.Profile[0].Y + (X0 - StartX) * Slope),
                new Vector2(X1, Next.Profile[0].Y + (X1 - StartX) * Slope),
                new Vector2(X1, DeepY),
                new Vector2(X0, DeepY),
            }, new Color(Leaving.R, Leaving.G, Leaving.B,
                0.75f * (1.0f - T) * (1.0f - T)));
        }
    }

    /// <summary>The soil's depth: bands from the surface down, the colour
    /// falling from the lit body to the deep tone, and then the deep tone
    /// carried off the bottom of the view.</summary>
    private void DrawDepthBands(Run run, Color top, Color body, Color deep)
    {
        for (int Band = 0; Band < DepthBands; Band++)
        {
            float From = DepthOf(Band / (float)DepthBands);
            float To = DepthOf((Band + 1) / (float)DepthBands);
            float T = Band / (float)(DepthBands - 1);
            Color Fill = T < 0.35f
                ? top.Lerp(body, T / 0.35f)
                : body.Lerp(deep, (T - 0.35f) / 0.65f);
            DrawShape(BandPolygon(run.Profile, From, To), Fill);
            // The strata: a soft seam where one band of soil meets the next,
            // wandering with the ground rather than ruling it off.
            if (Band is > 0 and < 5)
                DrawPolyline(WanderingSeam(run.Profile, From, Band),
                    Fill.Lerp(Colors.Black, 0.22f), 1.3f, true);
        }
        DrawShape(BandPolygon(run.Profile, SoilDepthPx, 2400f), deep);
    }

    /// <summary>The profile carried down by a depth, wandering a little, so
    /// the bands of soil are not ruled lines.</summary>
    private static Vector2[] WanderingSeam(List<Vector2> profile, float depth,
        int band)
    {
        var Seam = new Vector2[profile.Count];
        for (int i = 0; i < profile.Count; i++)
        {
            float X = profile[i].X;
            float Wander = MathF.Sin(X * 0.061f + band * 1.7f) * 2.6f
                + MathF.Sin(X * 0.019f + band * 0.9f) * 4.4f;
            Seam[i] = new Vector2(X, profile[i].Y + depth + Wander);
        }
        return Seam;
    }

    /// <summary>The lit surface itself: the top of the material with an
    /// organic lower edge, brightest where the sun stands.</summary>
    private void DrawSurfaceLayer(Run run, Color top, Color body)
    {
        var Random = new Random(Seed + (int)run.X0);
        var Polygon = new List<Vector2>();
        var Edge = new List<Vector2>();
        foreach (Vector2 At in run.Surface)
        {
            float Wiggle = (float)(Random.NextDouble() * 2.0 - 1.0) * 3.2f;
            if (At.X < _viewLeft - SurfaceSamplePx
                || At.X > _viewRight + SurfaceSamplePx) continue;
            Polygon.Add(At);
            Edge.Add(new Vector2(At.X, At.Y + SurfaceLayerPx + Wiggle));
        }
        if (Polygon.Count < 2) return;
        for (int i = Edge.Count - 1; i >= 0; i--) Polygon.Add(Edge[i]);
        Color Lit = top.Lerp(Colors.White, 0.10f * _lightStrength);
        DrawShape(Polygon.ToArray(), Lit);
        // The dark seam under the lit layer, which is what gives it thickness:
        // a band of even thickness following the same wiggly edge.
        var Seam = new List<Vector2>();
        for (int i = Edge.Count - 1; i >= 0; i--)
            Seam.Add(new Vector2(Edge[i].X, Edge[i].Y));
        for (int i = 0; i < Edge.Count; i++)
            Seam.Add(new Vector2(Edge[i].X, Edge[i].Y + 3.6f));
        DrawShape(Seam.ToArray(), body.Lerp(Colors.Black, 0.30f));
    }

    /// <summary>The lit lip of the surface: the line the sun catches, which
    /// is what separates the ground from the country behind it.</summary>
    private void DrawCrest(Run run, Color top)
    {
        Color Crest = top.Lerp(Colors.White, 0.30f * _lightStrength);
        for (int i = 0; i + 1 < run.Profile.Count; i++)
            DrawLine(run.Profile[i], run.Profile[i + 1], Crest, 2.0f, true);
    }

    /// <summary>Broad tonal patches worked into the soil, so a long stretch
    /// of one material still moves under the eye.</summary>
    private void DrawPatches(Run run, Color top, Color body)
    {
        foreach (var (X, Y, RadiusX, RadiusY, Tint) in run.Patches)
        {
            if (X + RadiusX < _viewLeft || X - RadiusX > _viewRight) continue;
            for (int i = 0; i < _patchPolygon.Length; i++)
            {
                float T = i / (float)_patchPolygon.Length * MathF.Tau;
                _patchPolygon[i] = new Vector2(X + MathF.Cos(T) * RadiusX,
                    Y + MathF.Sin(T) * RadiusY);
            }
            Color TintColor = Tint >= 0f
                ? body.Lerp(Colors.Black, 0.24f * Tint)
                : top.Lerp(body, 0.5f).Lerp(Colors.White, 0.26f * -Tint);
            DrawShape(_patchPolygon,
                new Color(TintColor.R, TintColor.G, TintColor.B, 0.09f));
        }
    }

    /// <summary>What lies on the surface: grass blades, gravel, snow, sand by
    /// the material's own kind.</summary>
    private void DrawScatter(Run run, Color top, Color body)
    {
        var Random = new Random(Seed + 991 + (int)run.X0);
        Color Light = top.Lerp(Colors.White, 0.42f * _lightStrength);
        Color Dark = body.Lerp(Colors.Black, 0.34f);
        foreach (var (X, Y, Scale) in run.Scatter)
        {
            if (X < _viewLeft || X > _viewRight) continue;
            switch (run.Material.Kind)
            {
                case Fringe.Grass:
                    for (int Blade = -1; Blade <= 1; Blade++)
                    {
                        float Lean = Blade * 0.32f
                            + (float)(Random.NextDouble() * 2.0 - 1.0) * 0.2f;
                        float Height = (5f + 7f * (float)Random.NextDouble())
                            * Scale;
                        DrawLine(new Vector2(X + Blade * 1.6f, Y),
                            new Vector2(X + Blade * 1.6f + Lean * Height,
                                Y - Height), Blade == 0 ? Light : top, 1.6f,
                            true);
                    }
                    break;
                case Fringe.Gravel:
                case Fringe.Rock:
                    for (int Stone = 0; Stone < 4; Stone++)
                    {
                        float SX = X + (float)(Random.NextDouble() * 2.0 - 1.0) * 5f;
                        float SY = Y + (float)Random.NextDouble() * 6.0f;
                        float Radius = (0.7f + 1.9f * (float)Random.NextDouble())
                            * Scale;
                        DrawCircle(new Vector2(SX, SY), Radius, Dark);
                        DrawCircle(new Vector2(SX - Radius * 0.35f,
                            SY - Radius * 0.4f), Radius * 0.5f, Light);
                    }
                    break;
                case Fringe.Snow:
                    DrawCircle(new Vector2(X, Y - 1.5f * Scale), 2.6f * Scale,
                        Light);
                    break;
                case Fringe.Sand:
                    DrawLine(new Vector2(X - 5f * Scale, Y + 1.5f * Scale),
                        new Vector2(X + 5f * Scale, Y + 1.5f * Scale),
                        Dark, 1.2f, true);
                    break;
                case Fringe.Mud:
                    DrawCircle(new Vector2(X, Y + 1.0f), 2.2f * Scale, Dark);
                    break;
            }
        }
    }

    /// <summary>A band of the soil between two depths below the profile.</summary>
    private static Vector2[] BandPolygon(List<Vector2> profile, float from,
        float to)
    {
        var Polygon = new Vector2[profile.Count * 2];
        for (int i = 0; i < profile.Count; i++)
        {
            Polygon[i] = new Vector2(profile[i].X, profile[i].Y + from);
            Polygon[Polygon.Length - 1 - i] = new Vector2(profile[i].X,
                profile[i].Y + to);
        }
        return Polygon;
    }

    /// <summary>A depth's distance below the surface: fine near the top,
    /// coarse deep down, so the gradient reads where the eye is.</summary>
    private static float DepthOf(float t) => SoilDepthPx * MathF.Pow(t, 1.7f);

    private static float SampleAt(Vector2[] points, float x)
    {
        for (int i = 0; i + 1 < points.Length; i++)
        {
            if (x < points[i].X || x > points[i + 1].X) continue;
            float Span = points[i + 1].X - points[i].X;
            return Mathf.Lerp(points[i].Y, points[i + 1].Y,
                Span <= 0f ? 0f : (x - points[i].X) / Span);
        }
        return points[^1].Y;
    }

    /// <summary>Draws a polygon, skipping the ones with no shape: a band of
    /// soil can pinch to a sliver where the ground turns, and a polygon with
    /// no area has nothing to triangulate.</summary>
    private void DrawShape(Vector2[] polygon, Color color)
    {
        if (polygon.Length < 3) return;
        double TwiceArea = 0.0;
        for (int i = 0; i < polygon.Length; i++)
        {
            Vector2 A = polygon[i];
            Vector2 B = polygon[(i + 1) % polygon.Length];
            if (A.DistanceSquaredTo(B) < 0.0001f)
            {
                ReportSkip("repeated point", polygon);
                return;
            }
            TwiceArea += (double)A.X * B.Y - (double)B.X * A.Y;
        }
        if (System.Math.Abs(TwiceArea) < 0.5)
        {
            ReportSkip("no area", polygon);
            return;
        }
        DrawColoredPolygon(polygon, color);
    }

    /// <summary>Names the first few polygons the ground declines to draw, so
    /// a shape that pinches to nothing is seen rather than guessed at.</summary>
    private static void ReportSkip(string why, Vector2[] polygon)
    {
        if (_skips++ > 5) return;
        GD.PrintErr($"ground skipped a {why} polygon of {polygon.Length} " +
            $"points near {polygon[0]}");
    }

    private static int _skips;
}
