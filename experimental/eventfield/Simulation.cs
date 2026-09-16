namespace EventField;

public enum WalkStopReason
{
    StretchBoundaryReached,
    GoalDistanceReached,
    GoalDurationReached,
    HungerTargetReached,
    FuelFloorReached,
}

/// <summary>The walk's goal — any combination; each field is one attached
/// world- or body-owned threshold, and the walk ends when the first fires.</summary>
public sealed record WalkGoal(
    Meter? DistanceMeters = null,
    DurationHours? DurationHours = null,
    HungerRating? HungerTarget = null);

public sealed record WalkResult(
    WorldState World,
    BodyState Body,
    Meter DistanceMeters,
    DurationHours DurationHours,
    WalkStopReason Reason);

/// <summary>The event loop: stock the events, solve each for its crossing
/// time within the piece, take the minimum, cascade to that instant, apply
/// the effect, repeat. The world is only ever computed at its events.</summary>
public static class Simulation
{
    public static WalkResult Walk(
        Map map, WorldState world, BodyState body, WalkGoal goal)
    {
        Meter remainingMeters = goal.DistanceMeters ?? Meter.Create(double.PositiveInfinity);
        DurationHours remainingHours = goal.DurationHours ?? DurationHours.Hours(double.PositiveInfinity);
        Meter totalMeters = Meter.Zero;
        DurationHours totalHours = DurationHours.Hours(0.0);
        var reason = WalkStopReason.GoalDurationReached;

        while (true)
        {
            Stretch stretch = map.Stretches[world.StretchIndex];
            SpeedMps speedMps = Equations.WalkingSpeedMps(stretch.SlopePercent, body.FatiguePercent);
            MetersPerHour speedPerHour = MetersPerHour.From(speedMps);
            Meter remainingStretchMeters = stretch.LengthMeters - world.OffsetMeters;
            HungerPerHour hungerRate = Equations.HungerRatePerHour(body.FuelPercent);
            KcalPerHour kcalPerHour =
                Equations.FuelDrainPerHour(speedMps, stretch.SlopePercent);
            FuelPctPerHour fuelPctPerHour = kcalPerHour.ToFuelPctPerHour(Equations.FuelStore);

            // The piece: rates hold at their start-of-piece values across Δt —
            // the piecewise-constant reading of the cascade law. Every event
            // below solves in hours, and every solved crossing time is exact.
            //
            // Stock: in this walk every event changes the rates (fuel, hunger,
            // fatigue, position all flow), so every event re-solves each
            // step. An event whose ancestors stayed clean would keep its
            // cached crossing time instead — the trigger map decides which.
            (Func<DurationHours?> CrossingHours, WalkStopReason Effect)[] events =
            {
                (
                    () => remainingStretchMeters / speedPerHour,
                    WalkStopReason.StretchBoundaryReached
                ),
                (
                    () => goal.HungerTarget is HungerRating hungerTarget
                          && body.HungerLevel < hungerTarget
                        ? (hungerTarget - body.HungerLevel) / hungerRate
                        : null,
                    WalkStopReason.HungerTargetReached
                ),
                (
                    () => body.FuelPercent > FuelPct.Pct(0.0)
                        ? body.FuelPercent / fuelPctPerHour
                        : null,
                    WalkStopReason.FuelFloorReached
                ),
                (
                    () => remainingMeters.IsFinite
                        ? remainingMeters / speedPerHour
                        : null,
                    WalkStopReason.GoalDistanceReached
                ),
                (
                    () => remainingHours.IsFinite ? remainingHours : null,
                    WalkStopReason.GoalDurationReached
                ),
            };

            // Solve: an event yields a crossing inside the piece, or nothing —
            // beyond the horizon, or monotone away from the threshold.
            DurationHours? deltaHours = null;
            foreach (var (crossingHours, effect) in events)
            {
                if (crossingHours() is DurationHours hours
                    && hours.IsFinite
                    && hours > DurationHours.Zero
                    && (deltaHours is null || hours < deltaHours))
                {
                    deltaHours = hours;
                    reason = effect;
                }
            }

            if (deltaHours is not DurationHours stepHours)
                throw new InvalidOperationException(
                    "no event crossed: the walk has no end");

            Meter walkedMeters = speedPerHour * stepHours;
            totalMeters += walkedMeters;
            totalHours += stepHours;
            remainingMeters -= walkedMeters;
            remainingHours -= stepHours;

            world = Advance(map, world, walkedMeters, stepHours);
            body = body with
            {
                FuelPercent = Equations.FuelPercentAfter(
                    body.FuelPercent, kcalPerHour, stepHours),
                HungerLevel = Equations.HungerAfter(
                    body.HungerLevel, hungerRate, stepHours),
                FatiguePercent = Equations.FatigueAfterWalking(
                    body.FatiguePercent, speedMps, stepHours),
            };

            if (reason != WalkStopReason.StretchBoundaryReached)
                return new WalkResult(world, body, totalMeters, totalHours, reason);
        }
    }

    /// <summary>Resting: fatigue decays on its tau, fuel burns at resting
    /// metabolism, hunger keeps rising. One closed-form move.</summary>
    public static (WorldState World, BodyState Body) Rest(
        WorldState world, BodyState body, DurationHours hours)
    {
        return (
            world with { ClockHours = world.ClockHours + hours },
            body with
            {
                FuelPercent = Equations.FuelPercentAfter(
                    body.FuelPercent, Equations.RestingMetabolism, hours),
                HungerLevel = Equations.HungerAfter(
                    body.HungerLevel,
                    Equations.HungerRatePerHour(
                        Equations.FuelPercentAfter(
                            body.FuelPercent, Equations.RestingMetabolism, hours)),
                    hours),
                FatiguePercent = Equations.FatigueAfterResting(body.FatiguePercent, hours),
            });
    }

    /// <summary>Move the cursor by walked meters and the clock by walked
    /// hours. The cursor clamps at the end of the map — past town there is
    /// nowhere left to walk.</summary>
    public static WorldState Advance(
        Map map, WorldState world, Meter walkedMeters, DurationHours walkedHours)
    {
        Meter offset = world.OffsetMeters + walkedMeters;
        int index = world.StretchIndex;
        // The index bound is checked first: near the last boundary, floating
        // overshoot must roll into the next stretch, never off the map.
        while (index < map.Stretches.Count - 1
            && offset >= map.Stretches[index].LengthMeters)
        {
            offset -= map.Stretches[index].LengthMeters;
            index++;
        }
        if (offset > map.Stretches[index].LengthMeters)
            offset = map.Stretches[index].LengthMeters;
        return world with
        {
            ClockHours = world.ClockHours + walkedHours,
            StretchIndex = index,
            OffsetMeters = offset,
        };
    }
}
