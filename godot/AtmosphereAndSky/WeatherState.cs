using Godot;

namespace MikeSurvival.Godot;

/// <summary>Shell lighting and wind category mapped from <c>RockiesWeatherModel</c> or CLI overrides.</summary>
public enum WeatherKind { Clear, Wind, Rain, Snow, Storm }

/// <summary>Lightweight shell weather category and [0, 1] intensity used for wind animation and notices.</summary>
public sealed record WeatherState(WeatherKind Kind, float Intensity)
{
    public static readonly WeatherState Clear = new(WeatherKind.Clear, 0.0f);

    /// <summary>Normalized wind strength fraction in [0, 1] for shell wind phase animation.</summary>
    public float Wind => Kind switch
    {
        WeatherKind.Clear => 0.12f,
        WeatherKind.Wind => 0.85f,
        WeatherKind.Rain => 0.45f,
        WeatherKind.Snow => 0.40f,
        _ => 1.0f,
    } * Mathf.Max(Intensity, 0.3f);

    /// <summary>Plain-English label for logs and notices.</summary>
    public string Describe() => Kind switch
    {
        WeatherKind.Clear => "clear",
        WeatherKind.Wind => "windy",
        WeatherKind.Rain => "rain",
        WeatherKind.Snow => "snow",
        _ => "storm",
    };
}
