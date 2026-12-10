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

    /// <summary>Whether what falls is snow rather than rain.</summary>
    public bool Falls => Kind is WeatherKind.Rain or WeatherKind.Snow
        or WeatherKind.Storm;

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
