namespace MikeSurvival.WalkSim;

/// <summary>The pace presets behind keys 1-5, in metres per second. Stand
/// brackets the bottom; brisk is the timeline's 6.5 km/h march pace; fast-march
/// sits beyond the Pandolf envelope, where the run curve starts winning. The
/// presets are the dev walk's own data: the world takes a pace, it does not
/// know about keys.</summary>
public static class PacePresetsMps
{
    public const double Stand = 0.0;
    public const double Shuffle = 1.0;
    public const double Walk = 1.4;
    public const double Brisk = 1.8;
    public const double FastMarch = 2.4;

    /// <summary>The presets in HUD order, name and speed.</summary>
    public static readonly (string Name, double SpeedMps)[] Ordered =
    {
        ("stand", Stand),
        ("shuffle", Shuffle),
        ("walk", Walk),
        ("brisk", Brisk),
        ("fast-march", FastMarch),
    };
}
