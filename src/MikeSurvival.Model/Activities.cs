namespace MikeSurvival.Model;

/// <summary>
/// What the survivor is doing, as an activity with its own end condition. An
/// activity is the world's unit of behaviour: it names the pace asked for, the
/// hand load carried, whether the body is moving, and — for the activities
/// that end on their own — the condition that ends it. The world maps an
/// activity onto the body's own act records (the walk, the one-hand carry, the
/// standing hold, the stand) and bills it step by step; the act vocabulary in
/// <c>Actions.cs</c> is untouched.
///
/// Activities sit in a queue, so they need one shared type; the body's own acts
/// stay immutable records with compile-time overload dispatch. An activity is
/// the survivor's intent, not the body's answer: the body's caps still decide
/// what the pace becomes, and a refused act is billed as standing.
/// </summary>
public abstract class Activity
{
    /// <summary>The activity in plain words, for the log and the HUD.</summary>
    public abstract string Describe();

    /// <summary>The pace asked for, before the body's caps.</summary>
    public abstract SpeedMps AskedPaceMps { get; }

    /// <summary>The mass carried in one hand — zero for free hands. Above
    /// zero the world bills the one-hand carry rather than the free walk.</summary>
    public abstract LoadKg HandCarryKg { get; }

    /// <summary>Whether this activity moves the survivor along the route.
    /// A standing activity holds position and never reaches a boundary.</summary>
    public abstract bool Moves { get; }

    /// <summary>Called when the activity opens, so it can set the world's
    /// direction of travel and any other intent-level state.</summary>
    internal virtual void Open(World World)
    {
    }

    /// <summary>Whether the activity has reached its own end. Read after
    /// every billed step and at every event.</summary>
    internal virtual bool Finished(World World) => false;

    /// <summary>The instant in world time this activity ends at, for the
    /// activities that end on the clock rather than on the body's state. The
    /// world lands a step exactly on it. Fixed when the activity opens, so an
    /// hour that has just gone by is sought in the day ahead rather than
    /// firing the moment it is reached.</summary>
    internal virtual WorldSeconds? EndsAt => null;

    /// <summary>Whether the body is asleep under this activity. Sleep is the
    /// clock's own dilation plus the body's sleep refill; the activity only
    /// names it.</summary>
    internal virtual bool Sleeping => false;

    /// <summary>The plain words an idle activity shares: a bare stand, or a
    /// sustained grip hold on the arms.</summary>
    internal static string IdleWords(LoadKg HandCarryKg)
        => HandCarryKg > LoadKg.Zero
            ? $"standing, holding {HandCarryKg.Kg():0.#} kg"
            : "standing";
}

/// <summary>Travelling at a pace in a direction, with whatever the hands
/// carry. It runs until the world is told otherwise or the route runs out —
/// walking has no distance goal of its own.</summary>
public sealed class Locomotion : Activity
{
    public Locomotion(SpeedMps AskedPaceMps, int Direction, LoadKg HandCarryKg)
    {
        this.AskedPaceMps = AskedPaceMps;
        this.Direction = Direction;
        this.HandCarryKg = HandCarryKg;
    }

    public override SpeedMps AskedPaceMps { get; }

    public override LoadKg HandCarryKg { get; }

    public override bool Moves => true;

    /// <summary>+1 toward the far end, −1 back toward the near end.</summary>
    public int Direction { get; }

    internal override void Open(World World)
        => World.State.Direction = Direction > 0 ? 1 : Direction < 0 ? -1 : 0;

    internal override bool Finished(World World)
    {
        // The end this activity is heading for, read off its own direction:
        // the world's direction is cleared by whatever activity opens next.
        // The comparisons round inside the units, so a landing on the last
        // micrometre counts as the end.
        if (Direction > 0)
            return World.State.PositionMeters >= World.Route.TotalMeters;
        if (Direction < 0)
            return World.State.PositionMeters <= Meter.Zero;
        return false;
    }

    public override string Describe()
        => AskedPaceMps > SpeedMps.Zero
            ? $"{(Direction < 0 ? "walking back" : "walking")} at " +
              $"{AskedPaceMps.Kmh():0.0} km/h" +
              (HandCarryKg > LoadKg.Zero
                  ? $" carrying {HandCarryKg.Kg():0.#} kg" : "")
            : IdleWords(HandCarryKg);
}

/// <summary>Standing still — idle at rest, or holding a load in one hand.
/// It has no end of its own, which is what makes it the activity the world
/// rests on with an empty queue.</summary>
public sealed class Idling : Activity
{
    public Idling(LoadKg HandCarryKg) => this.HandCarryKg = HandCarryKg;

    public override SpeedMps AskedPaceMps => SpeedMps.Zero;

    public override LoadKg HandCarryKg { get; }

    public override bool Moves => false;

    internal override void Open(World World) => World.State.Direction = 0;

    public override string Describe() => IdleWords(HandCarryKg);
}

/// <summary>Asleep until an hour of day, waking on it exactly. The hours
/// between are the body's sleep: the clock dilates and the tanks refill at
/// the sleep rates. Waking across midnight is the same rule — the hour is
/// sought in the day ahead.</summary>
public sealed class SleepingUntil : Activity
{
    public SleepingUntil(HourOfDay WakeHour, LoadKg HandCarryKg)
    {
        this.WakeHour = WakeHour;
        this.HandCarryKg = HandCarryKg;
    }

    /// <summary>The hour of day the sleep ends at.</summary>
    public HourOfDay WakeHour { get; }

    public override SpeedMps AskedPaceMps => SpeedMps.Zero;

    public override LoadKg HandCarryKg { get; }

    public override bool Moves => false;

    internal override bool Sleeping => true;

    internal override WorldSeconds? EndsAt => _endsAt;

    private WorldSeconds? _endsAt;

    internal override void Open(World World)
    {
        World.State.Direction = 0;
        // Waking is the next time that hour comes round: at the hour already
        // means tomorrow's. The wrap is the clock's own policy; the
        // comparison rounds, so dust never decides which day is meant.
        WorldHours Hours = WakeHour - World.AdvancePhase;
        if (WakeHour <= World.AdvancePhase)
            Hours = Hours + WorldHours.Hours(24.0);
        _endsAt = World.State.ElapsedSeconds + Hours.ToWorldSeconds();
    }

    internal override bool Finished(World World)
        => _endsAt is { } At && World.State.ElapsedSeconds >= At;

    public override string Describe() => $"asleep until {WakeHour.Hours():00}:00";
}

/// <summary>Resting, awake, until a group's tank is back at a target. The
/// end is the body's own state, read after every step, not a clock hour.</summary>
public sealed class RestingUntil : Activity
{
    public RestingUntil(GroupKind Group, ReserveTankPct Target)
    {
        this.Group = Group;
        this.Target = Target;
    }

    /// <summary>The group whose tank is being refilled.</summary>
    public GroupKind Group { get; }

    /// <summary>The tank level that ends the rest.</summary>
    public ReserveTankPct Target { get; }

    public override SpeedMps AskedPaceMps => SpeedMps.Zero;

    public override LoadKg HandCarryKg => LoadKg.Zero;

    public override bool Moves => false;

    internal override void Open(World World) => World.State.Direction = 0;

    internal override bool Finished(World World)
        => World.Body.State.ReservePctOf(Group) >= Target;

    public override string Describe()
        => $"resting until the {Group.ToString().ToLowerInvariant()} tank is " +
           $"back to {Target.Percent():0}%";
}
