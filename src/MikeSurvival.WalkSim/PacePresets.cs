namespace MikeSurvival.WalkSim;

/// <summary>The pace presets behind keys 1-5, in metres per second, with
/// stand at the bottom and fast-march at the top. The presets are the dev
/// walk's own data: the world takes a pace, it does not know about keys.</summary>
public static class PacePresets
{
    public const double StandMps = 0.0;
    public const double SlowMps = 1.0;
    public const double WalkMps = 1.4;
    public const double BriskMps = 1.8;
    public const double FastMarchMps = 2.4;

    /// <summary>The presets in HUD order, name and speed.</summary>
    public static readonly (string Name, double SpeedMps)[] Ordered =
    {
        ("stand", StandMps),
        ("slow", SlowMps),
        ("walk", WalkMps),
        ("brisk", BriskMps),
        ("fast-march", FastMarchMps),
    };
}
