namespace EventField;

public enum Dimension
{
    Clock,
    Position,
    Slope,
    Surface,
    Fuel,
    Hunger,
    Fatigue,
    WalkingSpeed,
    FuelDrainRate,
    HungerRate,
}

/// <summary>The sparse trigger matrix: an edge from A to B means B's update
/// function reads A, so a change to A dirties B. Only these edges exist;
/// anything not connected recomputes never.</summary>
public static class Triggers
{
    public static readonly (Dimension From, Dimension To)[] Edges =
    {
        (Dimension.Slope, Dimension.WalkingSpeed),
        (Dimension.Fatigue, Dimension.WalkingSpeed),
        (Dimension.WalkingSpeed, Dimension.Position),
        (Dimension.WalkingSpeed, Dimension.FuelDrainRate),
        (Dimension.Slope, Dimension.FuelDrainRate),
        (Dimension.Surface, Dimension.FuelDrainRate),
        (Dimension.FuelDrainRate, Dimension.Fuel),
        (Dimension.Fuel, Dimension.HungerRate),
        (Dimension.HungerRate, Dimension.Hunger),
        (Dimension.WalkingSpeed, Dimension.Fatigue),
        (Dimension.Clock, Dimension.Position),
    };

    /// <summary>A topological order over the edges: the order a cascade
    /// recomputes in, parents before children.</summary>
    public static readonly Dimension[] CascadeOrder =
    {
        Dimension.WalkingSpeed,
        Dimension.FuelDrainRate,
        Dimension.HungerRate,
        Dimension.Position,
        Dimension.Fuel,
        Dimension.Hunger,
        Dimension.Fatigue,
    };
}
