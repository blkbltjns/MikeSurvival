namespace EventField;

public enum Surface
{
    Forest,
    Rock,
    Grass,
    Road,
}

/// <summary>One uniform run of ground: a length, a slope, a surface. Every
/// advanced step of a walk lives inside exactly one stretch.</summary>
public sealed record Stretch(Meter LengthMeters, SlopePct SlopePercent, Surface Surface);

/// <summary>The route: an ordered list of stretches. Town is the end of the
/// last stretch.</summary>
public sealed record Map(IReadOnlyList<Stretch> Stretches)
{
    public Meter TotalMeters
    {
        get
        {
            Meter total = Meter.Zero;
            foreach (var stretch in Stretches)
                total += stretch.LengthMeters;
            return total;
        }
    }

    /// <summary>Ground height above the route's start, from the slopes: the
    /// profile the walker sees.</summary>
    public Meter ElevationAt(Meter position)
    {
        Meter walked = Meter.Zero;
        Meter elevation = Meter.Zero;
        foreach (var s in Stretches)
        {
            Meter stretchEnd = walked + s.LengthMeters;
            Meter run = position < stretchEnd ? position - walked : s.LengthMeters;
            elevation += run * s.SlopePercent.Fraction();
            if (position < stretchEnd)
                break;
            walked = stretchEnd;
        }
        return elevation;
    }
}

/// <summary>Where the survivor is on the map (which stretch, how many meters
/// into it) and what the world clock reads. This is the world's own state;
/// the body knows none of it.</summary>
public sealed record WorldState(Hour ClockHours, int StretchIndex, Meter OffsetMeters)
{
    public static WorldState Start(Hour startClockHours) =>
        new(startClockHours, 0, Meter.Zero);

    public Meter DistanceToTownMeters(Map map)
    {
        Meter remaining = Meter.Zero - OffsetMeters;
        for (int i = StretchIndex; i < map.Stretches.Count; i++)
            remaining += map.Stretches[i].LengthMeters;
        return remaining;
    }

    /// <summary>How far along the route this position is from its start.</summary>
    public Meter AbsoluteMeters(Map map)
    {
        Meter walked = Meter.Zero;
        for (int i = 0; i < StretchIndex; i++)
            walked += map.Stretches[i].LengthMeters;
        return walked + OffsetMeters;
    }
}

/// <summary>The body's own state. No world facts live here.</summary>
public sealed record BodyState(FuelPct FuelPercent, HungerRating HungerLevel, FatiguePct FatiguePercent)
{
    public static BodyState Fresh => new(
        FuelPct.Pct(100.0), HungerRating.Rating(0.0), FatiguePct.Pct(0.0));
}
