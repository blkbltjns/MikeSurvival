using System;

namespace MikeSurvival.Model;

/// <summary>
/// What the survivor is doing, as an immutable activity with its own end condition: it
/// names the pace asked for, the hand and pack loads carried, whether the body moves,
/// and, for state-driven activities that end on their own, the condition that ends it.
/// The world maps an activity onto the body's act records and drains it step
/// by step. Activities sit in a queue, so they share this one type; the
/// body's caps still decide what the asked pace becomes, and a refused act
/// is drained as standing.
/// </summary>
public abstract class Activity
{
    /// <summary>The activity in plain words, for the log and the HUD.</summary>
    public abstract string Describe();

    /// <summary>The pace asked for, before the body's caps.</summary>
    public abstract SpeedMps AskedPaceMps { get; }

    /// <summary>The mass carried in one hand — zero for free hands. Above
    /// zero the world drains the one-hand carry rather than the free walk.</summary>
    public abstract LoadKg HandCarryKg { get; }

    /// <summary>The mass carried on the back as a pack.</summary>
    public virtual LoadKg PackKg => LoadKg.Zero;

    /// <summary>Whether this activity moves the survivor along the route.
    /// A standing activity holds position and never reaches a boundary.</summary>
    public abstract bool Moves { get; }

    /// <summary>Called when the activity opens, so it can set the world's
    /// direction of travel and any other intent-level state.</summary>
    internal virtual void Open(World world)
    {
    }

    /// <summary>Whether the activity has reached its own state-based end. Read after
    /// every advanced step and at every event. Clock-ended activities (such as
    /// <see cref="SleepingUntil"/>) are tracked on <see cref="World"/>.</summary>
    internal virtual bool Finished(World world) => false;

    /// <summary>Whether the body is asleep under this activity.</summary>
    internal virtual bool Sleeping => false;

    /// <summary>The plain words an idle activity shares: a bare stand, wearing a
    /// pack, or a sustained grip hold on the arms.</summary>
    internal static string IdleWords(LoadKg handCarryKg, LoadKg packKg = default)
    {
        string packSuffix = packKg > LoadKg.Zero
            ? FormattableString.Invariant($" with a {packKg.Kg():0.#} kg pack")
            : "";
        return handCarryKg > LoadKg.Zero
            ? FormattableString.Invariant($"standing{packSuffix}, holding {handCarryKg.Kg():0.#} kg")
            : $"standing{packSuffix}";
    }
}

/// <summary>Travelling at a pace in a direction, with a pack on the back
/// and whatever the hands carry. It runs until the world is told otherwise
/// or the route runs out.</summary>
public sealed class Locomotion : Activity
{
    public Locomotion(SpeedMps askedPaceMps, int direction, LoadKg handCarryKg)
        : this(askedPaceMps, direction, handCarryKg, LoadKg.Zero) { }

    public Locomotion(SpeedMps askedPaceMps, int direction, LoadKg handCarryKg,
        LoadKg packKg)
    {
        if (direction == 0)
            throw new ArgumentOutOfRangeException(
                nameof(direction), direction, "Locomotion direction must be non-zero (+1 or -1).");
        AskedPaceMps = askedPaceMps;
        Direction = direction > 0 ? 1 : -1;
        HandCarryKg = handCarryKg;
        PackKg = packKg;
    }

    public override SpeedMps AskedPaceMps { get; }

    public override LoadKg HandCarryKg { get; }

    /// <summary>The mass on the back: it raises the walk's metabolic cost
    /// and rides the loaded-carriage strength demand.</summary>
    public override LoadKg PackKg { get; }

    public override bool Moves => true;

    /// <summary>+1 toward the far end, -1 back toward the near end.</summary>
    public int Direction { get; }

    internal override void Open(World world)
        => world.State.Direction = Direction;

    internal override bool Finished(World world)
    {
        // Uses the activity's own direction: the world's is cleared by
        // whatever activity opens next. The comparisons round inside the
        // units, so a landing on the last micrometer counts as the end.
        return Direction > 0
            ? world.State.PositionMeters >= world.Route.TotalMeters
            : world.State.PositionMeters <= Meter.Zero;
    }

    public override string Describe()
        => AskedPaceMps > SpeedMps.Zero
            ? FormattableString.Invariant(
                $"{(Direction < 0 ? "walking back" : "walking")} at {AskedPaceMps.Kmh():0.0} km/h")
                + (PackKg > LoadKg.Zero
                    ? FormattableString.Invariant($" with a {PackKg.Kg():0.#} kg pack")
                    : "")
                + (HandCarryKg > LoadKg.Zero
                    ? FormattableString.Invariant($" carrying {HandCarryKg.Kg():0.#} kg")
                    : "")
            : IdleWords(HandCarryKg, PackKg);
}

/// <summary>Standing still, optionally wearing a pack or holding a load in one hand.
/// It has no end of its own, so it is the activity the world rests on with an empty queue.</summary>
public sealed class Idling : Activity
{
    public Idling(LoadKg handCarryKg, LoadKg packKg = default)
    {
        HandCarryKg = handCarryKg;
        PackKg = packKg;
    }

    public override SpeedMps AskedPaceMps => SpeedMps.Zero;

    public override LoadKg HandCarryKg { get; }

    public override LoadKg PackKg { get; }

    public override bool Moves => false;

    internal override void Open(World world) => world.State.Direction = 0;

    public override string Describe() => IdleWords(HandCarryKg, PackKg);
}

/// <summary>Asleep until an hour of day, waking on it exactly. In between,
/// the clock dilates and the reserves refill at the sleep rates. An hour that
/// has already passed this day means the same hour tomorrow. Immutable: active
/// wake-up timestamp state lives on <see cref="World"/>.</summary>
public sealed class SleepingUntil : Activity
{
    public SleepingUntil(HourOfDay wakeHour, LoadKg handCarryKg)
    {
        WakeHour = wakeHour;
        HandCarryKg = handCarryKg;
    }

    /// <summary>The hour of day the sleep ends at.</summary>
    public HourOfDay WakeHour { get; }

    public override SpeedMps AskedPaceMps => SpeedMps.Zero;

    public override LoadKg HandCarryKg { get; }

    public override bool Moves => false;

    internal override bool Sleeping => true;

    internal override void Open(World world) => world.State.Direction = 0;

    public override string Describe() => $"asleep until {WakeHour.ToClockText()}";
}

/// <summary>Resting, awake, until a group's anaerobic reserve reaches the requested
/// target (capped at the group's currently achievable refill ceiling). The end is
/// the body's own state, read after every step, not a clock hour.</summary>
public sealed class RestingUntil : Activity
{
    public RestingUntil(GroupKind group, ReserveTankPct targetReservePct)
    {
        Group = group;
        TargetReservePct = targetReservePct;
    }

    /// <summary>The group whose anaerobic reserve is being refilled.</summary>
    public GroupKind Group { get; }

    /// <summary>The requested reserve level that ends the rest.</summary>
    public ReserveTankPct TargetReservePct { get; }

    public override SpeedMps AskedPaceMps => SpeedMps.Zero;

    public override LoadKg HandCarryKg => LoadKg.Zero;

    public override bool Moves => false;

    internal override void Open(World world) => world.State.Direction = 0;

    internal override bool Finished(World world)
    {
        ReserveTankPct achievableTarget = ReserveTankPct.Min(
            TargetReservePct, world.Body.State.CeilingPct(Group));
        return world.Body.State.ReservePctOf(Group) >= achievableTarget;
    }

    public override string Describe()
        => FormattableString.Invariant(
            $"resting until the {Group.ToString().ToLowerInvariant()} reserve is back to {TargetReservePct.Percent():0}%");
}
