using System;
using System.Collections.Generic;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>The near bank the camera passes behind: a dark mass of grass and
/// reeds along the bottom of the frame, with the odd stone, moving faster
/// than the strip so the walk has something in front of it as well as behind
/// it. It is deliberately almost black and low, so it frames the view without
/// taking it.</summary>
public partial class Foreground : Node2D
{
    private const int Seed = 3312;

    /// <summary>How much faster than the strip the near bank moves.</summary>
    public const float ScrollFactor = 1.45f;

    /// <summary>The near bank's own span, wide enough to cover the strip at
    /// its faster scroll.</summary>
    private const float FromX = -3000.0f;
    private const float ToX = 22000.0f;

    private const float ClumpSpacingPx = 34.0f;

    private readonly List<(float X, float Height, float Width, int Blades,
        float Tint)> _clumps = new List<(float, float, float, int, float)>();
    private readonly List<(float X, float Y, float Radius)> _stones
        = new List<(float, float, float)>();

    private Palette.Key _look = Palette.At(12.0);
    private float _cameraX;

    /// <summary>The view's height, which is where the near bank's base
    /// sits.</summary>
    private float _viewHeight = 900f;

    /// <summary>The gust's phase and strength: the near bank moves most, so
    /// the wind reads strongest here.</summary>
    private float _windPhase;
    private float _windStrength;

    /// <summary>How much beyond the frame's edges a clump still draws, and
    /// the window onto the bank this frame.</summary>
    private const float CullMarginPx = 140.0f;
    private float _viewLeft;
    private float _viewRight;

    public void Build()
    {
        var Random = new Random(Seed);
        for (float X = FromX; X < ToX; X += ClumpSpacingPx
            * (0.4f + 0.9f * (float)Random.NextDouble()))
        {
            _clumps.Add((X,
                26f + 34f * (float)Random.NextDouble(),
                16f + 26f * (float)Random.NextDouble(),
                6 + Random.Next(7),
                (float)Random.NextDouble()));
        }
        for (float X = FromX; X < ToX; X += 560f
            * (0.6f + 1.2f * (float)Random.NextDouble()))
        {
            _stones.Add((X, 20f + 26f * (float)Random.NextDouble(),
                8f + 13f * (float)Random.NextDouble()));
        }
    }

    /// <summary>Every frame: the hour's light and where the camera stands.
    /// The near bank takes the camera's speed plus its own, which is what
    /// puts it in front.</summary>
    public void Update(float cameraX, Palette.Key look, float viewHeight,
        float windPhase, float windStrength)
    {
        _cameraX = cameraX;
        _look = look;
        _viewHeight = viewHeight;
        _windPhase = windPhase;
        _windStrength = windStrength;
        // The near bank is drawn under its own faster scroll, so the stretch
        // of it on screen is worked out from that same offset: only the clumps
        // the camera can see are worth drawing.
        float Half = (viewHeight * 16f / 9f) * 0.5f + CullMarginPx;
        float Centre = cameraX * (2.0f - ScrollFactor);
        _viewLeft = Centre - Half;
        _viewRight = Centre + Half;
        QueueRedraw();
    }

    public override void _Draw()
    {
        // The near bank sits below the strip's own ground line, so it reads
        // as ground the camera is passing over rather than as plants standing
        // on the walk.
        float BaseY = _viewHeight * 0.5f + 210f;
        float Offset = _cameraX * ScrollFactor - _cameraX;
        // In deep shade whatever the hour: near, unlit, and only a shape.
        Color Stem = Palette.Lit(new Color(0.13f, 0.16f, 0.12f), _look)
            .Lerp(Colors.Black, 0.45f);
        Color Stone = Palette.Lit(new Color(0.19f, 0.18f, 0.17f), _look)
            .Lerp(Colors.Black, 0.40f);

        DrawSetTransform(new Vector2(Offset, 0f), 0f, Vector2.One);
        foreach (var (X, Y, Radius) in _stones)
        {
            if (X < _viewLeft || X > _viewRight) continue;
            DrawCircle(new Vector2(X, BaseY + Y), Radius, Stone);
            DrawCircle(new Vector2(X - Radius * 0.3f, BaseY + Y - Radius * 0.3f),
                Radius * 0.5f, Stone.Lerp(Colors.White, 0.06f));
        }
        foreach (var (X, Height, Width, Blades, Tint) in _clumps)
        {
            if (X < _viewLeft || X > _viewRight) continue;
            Color Color = Stem.Lerp(Colors.Black, Tint * 0.45f);
            for (int Blade = 0; Blade < Blades; Blade++)
            {
                float Lean = (Blade / (float)(Blades - 1) - 0.5f) * 1.7f;
                var Root = new Vector2(X + Lean * Width * 0.30f, BaseY + 5f);
                float Tall = Height * (0.5f + 0.5f
                    * MathF.Abs(MathF.Cos(Lean * 1.5f)));
                float Bend = MathF.Sin(_windPhase * 1.15f + X * 0.008f)
                    * _windStrength * Tall * 0.70f;
                DrawLine(Root, Root + new Vector2(Lean * Tall * 0.5f + Bend,
                    -Tall), Color, 2.4f, true);
            }
        }
        DrawSetTransform(Vector2.Zero, 0f, Vector2.One);
    }
}
