using System;
using System.Collections.Generic;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>What the sky is doing. The model knows nothing of weather; a
/// scenario picks it, and the shell's light, its haze, and what falls out of
/// the sky all follow from this.</summary>
public enum WeatherKind { Clear, Wind, Rain, Snow, Storm }

/// <summary>One stretch of weather: what it is and how hard it is going.
/// Intensity runs 0 to 1 and scales every effect the kind has.</summary>
public sealed record WeatherState(WeatherKind Kind, float Intensity)
{
    public static readonly WeatherState Clear = new(WeatherKind.Clear, 0.0f);

    /// <summary>How much of the sun the cloud takes.</summary>
    public float Overcast => Kind switch
    {
        WeatherKind.Clear => 0.0f,
        WeatherKind.Wind => 0.18f,
        WeatherKind.Rain => 0.62f,
        WeatherKind.Snow => 0.66f,
        _ => 0.90f,
    } * Mathf.Max(Intensity, Kind == WeatherKind.Clear ? 0f : 0.35f);

    /// <summary>How hard the wind blows, as a fraction of a gale: what bends
    /// the grass and slants the rain.</summary>
    public float Wind => Kind switch
    {
        WeatherKind.Clear => 0.12f,
        WeatherKind.Wind => 0.85f,
        WeatherKind.Rain => 0.45f,
        WeatherKind.Snow => 0.40f,
        _ => 1.0f,
    } * Mathf.Max(Intensity, 0.3f);

    /// <summary>How many raindrops or snowflakes the sky carries.</summary>
    public int ParticleCount => Kind switch
    {
        WeatherKind.Rain => (int)(260f + 440f * Intensity),
        WeatherKind.Storm => (int)(420f + 280f * Intensity),
        WeatherKind.Snow => (int)(200f + 320f * Intensity),
        _ => 0,
    };

    /// <summary>Whether what falls is snow rather than rain.</summary>
    public bool Falls => Kind is WeatherKind.Rain or WeatherKind.Snow
        or WeatherKind.Storm;

    public bool IsSnow => Kind == WeatherKind.Snow;

    /// <summary>The weather in the log's own words.</summary>
    public string Describe() => Kind switch
    {
        WeatherKind.Clear => "clear",
        WeatherKind.Wind => "windy",
        WeatherKind.Rain => "rain",
        WeatherKind.Snow => "snow",
        _ => "storm",
    };
}

/// <summary>What falls out of the sky: rain driven sideways by the wind, or
/// snow drifting down and swaying, drawn in screen space so it passes the
/// camera rather than sitting in the world. A hard rain also lays a grey veil
/// over the far country, which is what makes the depth read through it.</summary>
public partial class WeatherLayer : Node2D
{
    private const int Seed = 20260118;

    private readonly List<(float X, float Y, float Length, float Speed,
        float Alpha)> _drops = new List<(float, float, float, float, float)>();
    private readonly List<(float X, float Y, float Radius, float Speed,
        float Sway, float Phase)> _flakes
        = new List<(float, float, float, float, float, float)>();

    private WeatherState _weather = WeatherState.Clear;
    private Palette.Key _look = Palette.At(12.0);
    private Vector2 _viewSize = new Vector2(1600f, 900f);
    private float _windPhase;
    private float _intensity;   // how many of the pool are in play, eased


    /// <summary>Lays the particles out once; the slice in play follows the
    /// weather, so a shower can thicken and thin without rebuilding.</summary>
    public void Build()
    {
        var Random = new Random(Seed);
        for (int i = 0; i < 700; i++)
        {
            _drops.Add(((float)Random.NextDouble(),
                (float)Random.NextDouble(),
                7f + 15f * (float)Random.NextDouble(),
                680f + 560f * (float)Random.NextDouble(),
                0.18f + 0.34f * (float)Random.NextDouble()));
        }
        for (int i = 0; i < 520; i++)
        {
            _flakes.Add(((float)Random.NextDouble(),
                (float)Random.NextDouble(),
                1.1f + 2.3f * (float)Random.NextDouble(),
                38f + 74f * (float)Random.NextDouble(),
                12f + 30f * (float)Random.NextDouble(),
                (float)Random.NextDouble() * MathF.Tau));
        }
    }

    /// <summary>Advances what is falling and redraws it.</summary>
    public void Update(Palette.Key look, Vector2 viewSize, double deltaSec,
        WeatherState weather, float windPhase)
    {
        _look = look;
        _viewSize = viewSize;
        _weather = weather;
        _windPhase = windPhase;
        float Target = weather.ParticleCount / 700.0f;
        _intensity = Mathf.MoveToward(_intensity, Target,
            (float)deltaSec * 1.6f);
        Advance((float)deltaSec);
        QueueRedraw();
    }

    private void Advance(float deltaSec)
    {
        if (deltaSec <= 0f || (_intensity <= 0.01f && !_weather.Falls)) return;
        bool Snow = _weather.IsSnow;
        float Wind = _weather.Wind * (Snow ? 46f : 260f)
            * (0.8f + 0.2f * MathF.Sin(_windPhase * 0.6f));
        if (!Snow)
        {
            for (int i = 0; i < _drops.Count; i++)
            {
                var (X, Y, Length, Speed, Alpha) = _drops[i];
                // The drop's own speed is in pixels a second and its position is
                // a fraction of the view, so the fall is scaled by the view's
                // height: without that, every drop crosses the whole screen in a
                // single frame.
                Y += Speed * deltaSec / _viewSize.Y;
                X += Wind * deltaSec / _viewSize.X;
                if (Y > 1.12f) { Y -= 1.26f; X = (X + 0.37f) % 1f; }
                _drops[i] = (Wrap(X), Y, Length, Speed, Alpha);
            }
        }
        else
        {
            for (int i = 0; i < _flakes.Count; i++)
            {
                var (X, Y, Radius, Speed, Sway, Phase) = _flakes[i];
                Y += Speed * deltaSec / _viewSize.Y * 0.6f;
                X += (Wind * 0.10f + MathF.Sin(_windPhase * 1.7f + Phase) * Sway)
                    * deltaSec / _viewSize.X;
                if (Y > 1.08f) { Y -= 1.18f; X = (X + 0.61f) % 1f; }
                _flakes[i] = (Wrap(X), Y, Radius, Speed, Sway, Phase);
            }
        }
    }

    private static float Wrap(float x) => x - MathF.Floor(x);

    public override void _Draw()
    {
        if (_intensity <= 0.01f) return;
        float Width = _viewSize.X;
        float Height = _viewSize.Y;

        // The veil: a hard rain greys the far country, which is what makes
        // distance read through falling water.
        float Veil = _weather.Kind == WeatherKind.Storm ? 0.16f : 0.09f;
        if (_weather.Falls)
            DrawRect(new Rect2(0f, 0f, Width, Height),
                new Color(_look.Haze.R, _look.Haze.G, _look.Haze.B,
                    Veil * _weather.Intensity));

        if (_weather.IsSnow) DrawSnow(Width, Height);
        else DrawRain(Width, Height);
    }

    private void DrawRain(float width, float height)
    {
        // Rain reads by contrast, and it falls across two grounds: darker
        // than the pale sky above the horizon, lighter than the soil below
        // it. Each drop is drawn in the tone that shows where it is.
        Color AgainstSky = _look.Haze.Lerp(Colors.Black, 0.42f);
        Color AgainstLand = _look.Haze.Lerp(Colors.White, 0.55f);
        float HorizonY = height * 0.54f;
        float Slant = _weather.Wind * 0.34f;
        int Count = (int)(_intensity * _drops.Count);
        for (int i = 0; i < Count; i++)
        {
            var (X, Y, Length, _, Alpha) = _drops[i];
            var Top = new Vector2(X * width, Y * height);
            Color Drop = Top.Y < HorizonY ? AgainstSky : AgainstLand;
            DrawLine(Top, Top + new Vector2(Slant * Length, Length),
                new Color(Drop.R, Drop.G, Drop.B,
                    Alpha * (0.9f + 0.5f * _weather.Intensity)), 1.5f, true);
        }
    }

    private void DrawSnow(float width, float height)
    {
        Color Flake = _look.Haze.Lerp(Colors.White, 0.75f);
        int Count = (int)(_intensity * _flakes.Count);
        for (int i = 0; i < Count; i++)
        {
            var (X, Y, Radius, _, _, _) = _flakes[i];
            DrawCircle(new Vector2(X * width, Y * height), Radius,
                new Color(Flake.R, Flake.G, Flake.B, 0.72f));
        }
    }
}
