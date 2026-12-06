using System;
using System.Collections.Generic;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>The sky: a gradient that turns with the hour, the sun or moon
/// standing where the clock puts it with its own glow, stars by night, and
/// clouds drifting across. Drawn in screen space inside its own canvas layer,
/// so it never scrolls with the strip; the clouds and the sun take a small
/// parallax off the camera instead, which is what sells the distance.</summary>
public partial class SkyLayer : Node2D
{
    private const int GradientStrips = 96;
    private const int Seed = 90210;

    /// <summary>How many stars the night sky holds.</summary>
    private const int StarCount = 190;

    /// <summary>How many clouds drift across, and how wide each one is.</summary>
    private const int CloudCount = 6;

    /// <summary>The cloud band's height, as a fraction of the sky.</summary>
    private const float CloudBandTop = 0.18f;
    private const float CloudBandBottom = 0.62f;

    private readonly List<(Vector2 Unit, float Size, float Twinkle)> _stars
        = new List<(Vector2, float, float)>();
    private readonly List<(float UnitX, float UnitY, float Scale, float Speed,
        float Alpha)> _clouds = new List<(float, float, float, float, float)>();

    private double _hour = 6.0;
    private Palette.Key _look = Palette.At(6.0);
    private float _cameraX;
    private Vector2 _viewSize = new Vector2(1152f, 648f);

    public override void _Ready()
    {
        BuildStars();
        BuildClouds();
    }

    /// <summary>Every frame's inputs: the clock, the hour's light as the
    /// weather leaves it, where the camera stands for the clouds' parallax,
    /// and the view.</summary>
    public void Update(double hour, Palette.Key look, float cameraX,
        Vector2 viewSize)
    {
        _hour = hour;
        _look = look;
        _cameraX = cameraX;
        _viewSize = viewSize;
        QueueRedraw();
    }

    private void BuildStars()
    {
        var Random = new Random(Seed);
        for (int i = 0; i < StarCount; i++)
        {
            _stars.Add((new Vector2((float)Random.NextDouble(),
                (float)Math.Pow(Random.NextDouble(), 1.4)),
                0.6f + 1.6f * (float)Random.NextDouble(),
                (float)Random.NextDouble() * MathF.Tau));
        }
    }

    private void BuildClouds()
    {
        var Random = new Random(Seed + 7);
        for (int i = 0; i < CloudCount; i++)
        {
            _clouds.Add(((float)Random.NextDouble(),
                CloudBandTop + (CloudBandBottom - CloudBandTop)
                    * (float)Random.NextDouble(),
                0.6f + 1.5f * (float)Random.NextDouble(),
                0.004f + 0.012f * (float)Random.NextDouble(),
                0.18f + 0.22f * (float)Random.NextDouble()));
        }
    }

    public override void _Draw()
    {
        Palette.Key Look = _look;
        float Width = _viewSize.X;
        float Height = _viewSize.Y;
        float HorizonY = Height * 0.5f + 30f;

        DrawGradient(Look, Width, HorizonY);
        DrawStars(Look, Width, HorizonY);
        DrawClouds(Look, Width, HorizonY);
        DrawSunOrMoon(Look, Width, Height, HorizonY);
        DrawHorizonGlow(Look, Width, HorizonY);
    }

    /// <summary>The sky's own gradient: top to mid to horizon, in strips, so
    /// the colour turns all the way down.</summary>
    private void DrawGradient(Palette.Key Look, float width, float horizonY)
    {
        float StripHeight = horizonY / GradientStrips + 1.0f;
        for (int i = 0; i < GradientStrips; i++)
        {
            float T = i / (float)(GradientStrips - 1);
            float Y = T * horizonY;
            Color Sky = T < 0.5f
                ? Look.SkyTop.Lerp(Look.SkyMid, T * 2.0f)
                : Look.SkyMid.Lerp(Look.SkyHorizon, (T - 0.5f) * 2.0f);
            DrawRect(new Rect2(0f, Y, width, StripHeight + 1.0f), Sky);
        }
        // Below the horizon the sky keeps the horizon's own colour, so no
        // seam shows where the far ground has not reached yet.
        DrawRect(new Rect2(0f, horizonY, width, _viewSize.Y - horizonY + 4f),
            Look.SkyHorizon);
    }

    private void DrawStars(Palette.Key Look, float width, float horizonY)
    {
        if (Look.StarAlpha <= 0.02f) return;
        float Time = (float)(_hour * 3600.0) * 0.05f;
        foreach (var (unit, size, twinkle) in _stars)
        {
            float Y = unit.Y * horizonY * 0.94f;
            float Twinkle = 0.72f + 0.28f * MathF.Sin(Time * 1.7f + twinkle);
            DrawCircle(new Vector2(unit.X * width, Y), size,
                new Color(0.95f, 0.96f, 1.0f, Look.StarAlpha * Twinkle));
        }
        // Three brighter stars carry a cross, the way a night sky reads.
        for (int i = 0; i < 3 && i < _stars.Count; i++)
        {
            var (unit, size, _) = _stars[i * 37 % _stars.Count];
            var At = new Vector2(unit.X * width, unit.Y * horizonY * 0.94f);
            float Arm = size * 3.2f;
            Color Sparkle = new Color(0.97f, 0.98f, 1.0f, Look.StarAlpha * 0.5f);
            DrawLine(At - new Vector2(Arm, 0f), At + new Vector2(Arm, 0f),
                Sparkle, 1.0f, true);
            DrawLine(At - new Vector2(0f, Arm), At + new Vector2(0f, Arm),
                Sparkle, 1.0f, true);
        }
    }

    /// <summary>A fair-weather cumulus: a cluster of soft tops sitting on a
    /// flat base, drifting on its own speed and taking a small parallax off
    /// the camera.</summary>
    private void DrawClouds(Palette.Key Look, float width,
        float horizonY)
    {
        if (Look.Cloud.A > 0.02f && Look.Cloud.V > 0.02f)
        {
            foreach (var (unitX, unitY, scale, speed, alpha) in _clouds)
            {
                float Drift = (float)(_hour * 3600.0) * speed * 0.01f;
                float X = ((unitX * width * 1.6f - Drift
                    - _cameraX * 0.03f) % (width * 1.8f) + width * 1.8f)
                    % (width * 1.8f) - width * 0.4f;
                float BaseY = (CloudBandTop + (unitY - CloudBandTop) * 0.9f)
                    * horizonY;
                float HalfWidth = 74f * scale * (0.75f + unitY * 0.5f);
                float Lift = HalfWidth * 0.40f;
                var Shade = new Color(Look.Cloud.R, Look.Cloud.G, Look.Cloud.B,
                    alpha * 0.30f);
                // Tops: the tallest in the middle, falling away to the sides.
                for (int i = 0; i <= 6; i++)
                {
                    float T = i / 6.0f;
                    float Along = (T - 0.5f) * 2f;
                    float Crown = MathF.Sqrt(MathF.Max(0f, 1f - Along * Along));
                    float Radius = Lift * (0.42f + 0.58f * Crown);
                    DrawCircle(new Vector2(X + Along * HalfWidth,
                        BaseY - Radius * 0.72f), Radius, Shade);
                }
                // The underside: flat, and a shade darker than the tops.
                DrawRect(new Rect2(X - HalfWidth * 0.86f, BaseY - Lift * 0.20f,
                    HalfWidth * 1.72f, Lift * 0.20f),
                    new Color(Look.Cloud.R, Look.Cloud.G, Look.Cloud.B,
                        alpha * 0.38f));
                // The lit crown, where the sun catches the top of the bank.
                DrawCircle(new Vector2(X - HalfWidth * 0.30f, BaseY - Lift * 0.78f),
                    Lift * 0.30f,
                    new Color(Look.Sun.R, Look.Sun.G, Look.Sun.B, alpha * 0.06f));
            }
        }
    }

    /// <summary>The sun by day, the moon by night, standing at the clock's
    /// own place across the sky with a wide soft glow.</summary>
    private void DrawSunOrMoon(Palette.Key Look, float width, float height,
        float horizonY)
    {
        bool SunUp = Palette.SunIsUp(_hour);
        double BodyHour = SunUp ? _hour : _hour + 12.0;
        float Elevation = Palette.Elevation(BodyHour);
        float Azimuth = Palette.Azimuth(BodyHour);
        float X = width * (0.12f + 0.76f * Azimuth);
        float Y = horizonY - Elevation * height * 0.46f;
        var At = new Vector2(X, Y);
        Color Body = SunUp ? Look.Sun : new Color(0.88f, 0.90f, 0.97f);
        Color Glow = SunUp ? Look.SunGlow : new Color(0.55f, 0.62f, 0.82f);

        float Radius = SunUp ? 26f : 19f;
        for (int i = 26; i >= 1; i--)
        {
            float T = i / 26.0f;
            DrawCircle(At, Radius * (1.0f + T * 5.0f),
                new Color(Glow.R, Glow.G, Glow.B,
                    0.030f * MathF.Pow(1.0f - T, 1.6f) + 0.004f));
        }
        DrawCircle(At, Radius * 1.5f,
            new Color(Glow.R, Glow.G, Glow.B, 0.16f));
        DrawCircle(At, Radius, Body);
        if (!SunUp)
        {
            // The moon's own markings, faint, so it is not a flat disc.
            DrawCircle(At + new Vector2(-Radius * 0.30f, -Radius * 0.22f),
                Radius * 0.26f, Body.Lerp(Look.SkyTop, 0.30f));
            DrawCircle(At + new Vector2(Radius * 0.34f, Radius * 0.28f),
                Radius * 0.18f, Body.Lerp(Look.SkyTop, 0.22f));
        }
    }

    /// <summary>The warm band the sun leaves along the horizon as it rises
    /// and sets, strongest when the sun is nearest the horizon.</summary>
    private void DrawHorizonGlow(Palette.Key Look, float width, float horizonY)
    {
        float Flat = 1.0f - MathF.Min(1.0f, MathF.Abs(Palette.Elevation(_hour))
            * 2.2f);
        if (Flat <= 0.02f) return;
        // Many thin bands, each fading as it rises, so the glow has no edges
        // of its own.
        const int Bands = 26;
        for (int i = 0; i < Bands; i++)
        {
            float T = i / (float)(Bands - 1);
            float BandHeight = 3f + T * 74f;
            float Alpha = 0.30f * Flat * MathF.Pow(1.0f - T, 1.5f) / 3.4f;
            DrawRect(new Rect2(0f, horizonY - BandHeight, width, BandHeight + 1f),
                new Color(Look.SunGlow.R, Look.SunGlow.G, Look.SunGlow.B, Alpha));
        }
    }
}
