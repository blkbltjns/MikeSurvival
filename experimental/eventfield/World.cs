namespace EventField;

public enum Mode
{
    Walking,
    Resting,
    Sleeping,
}

/// <summary>One act of the scripted brain: opens a piece (sets the horizon
/// that ends it) and may carry its own end conditions.</summary>
public abstract class Act
{
    public abstract void Open(World world);
    public abstract string Describe();
}

/// <summary>Walk this many more meters, then the act ends.</summary>
/// <summary>Walk a distance along the road — toward town, or back along
/// it. The body feels the same pace either way.</summary>
public sealed class WalkAct(Meter distance, int direction = 1) : Act
{
    public override void Open(World world)
    {
        world.Mode = Mode.Walking;
        world.PieceDirection = direction;
        world.ActDistanceLeft = distance;
        world.PieceHorizonWhat = null;
        world.HorizonAt = null;
        world.SleepWakeAt = null;
        world.ActWakeHunger = null;
    }

    public override string Describe() =>
        direction < 0 ? $"walk back {distance:0} m" : $"walk {distance:0} m";
}

/// <summary>Rest until fatigue falls to the target (or the cap passes).</summary>
public sealed class RestAct(FatiguePct target, DurationHours cap) : Act
{
    public override void Open(World world)
    {
        world.Mode = Mode.Resting;
        world.ActDistanceLeft = null;
        world.PieceHorizonWhat = "the rest ends on its own";
        world.HorizonAt = world.PieceStartClock + cap;
        world.SleepWakeAt = null;
        world.ActWakeHunger = null;
        world.RestFatigueTarget = target;
    }

    public override string Describe() => $"rest until fatigue {target:0}%";
}

/// <summary>A meal: rest while the store comes back to the given level.
/// Eating is the only way the store goes up.</summary>
public sealed class EatAct(FuelPct target, DurationHours spend) : Act
{
    public override void Open(World world)
    {
        world.Mode = Mode.Resting;
        world.ActDistanceLeft = null;
        world.PieceHorizonWhat = "the meal is eaten";
        world.HorizonAt = world.PieceStartClock + spend;
        world.SleepWakeAt = null;
        world.ActWakeHunger = null;
        world.RestFatigueTarget = null;
        if (world.PieceBody.FuelPercent < target)
            world.PieceBody = world.PieceBody with { FuelPercent = target };
    }

    public override string Describe() => $"eat until the store is {target:0}%";
}

/// <summary>Stop: no goal, no horizon — the world just rests on.</summary>
public sealed class StopAct : Act
{
    public override void Open(World world)
    {
        world.Mode = Mode.Resting;
        world.ActDistanceLeft = null;
        world.PieceHorizonWhat = null;
        world.HorizonAt = null;
        world.SleepWakeAt = null;
        world.ActWakeHunger = null;
        world.RestFatigueTarget = null;
    }

    public override string Describe() => "stop and rest on";
}

/// <summary>Sleep for a planned stretch; wakes early if hunger crosses.</summary>
public sealed class SleepAct(DurationHours planned, HungerRating wakeHunger) : Act
{
    public override void Open(World world)
    {
        world.Mode = Mode.Sleeping;
        world.ActDistanceLeft = null;
        world.PieceHorizonWhat = "the planned sleep is over";
        world.HorizonAt = world.PieceStartClock + planned;
        world.SleepWakeAt = world.PieceStartClock + planned;
        world.ActWakeHunger = wakeHunger;
    }

    public override string Describe() => $"sleep {planned:0.0} h";
}

/// <summary>The world as a calendar with a cache: state is committed at
/// events, each event opens a new piece (state + rates + horizon), and any
/// time inside a piece is answerable by formula. Frames read; the calendar
/// moves.</summary>
public sealed class World
{
    // Comparisons round before they decide: distances to the micrometer,
    // times to nine decimals of an hour (≈ 4 µs). Stored values keep full
    // precision; only the yes/no decisions absorb the arithmetic dust.

    public Map Map = null!;

    // --- the cache: committed at the last event, valid through the piece
    public Hour PieceStartClock;
    public WorldState PieceWorld = null!;
    public BodyState PieceBody = null!;
    public Meter PieceStartTotalMeters;

    // --- the piece: rates in effect until the next event
    public Mode Mode = Mode.Walking;
    public SpeedMps PieceSpeed = SpeedMps.Mps(0.0);
    public MetersPerHour SpeedPerHour = MetersPerHour.From(SpeedMps.Mps(0.0));
    public HungerPerHour PieceHungerRate = HungerPerHour.PerHour(0.0);
    public KcalPerHour PieceDrain = KcalPerHour.PerHour(0.0);
    public FuelPctPerHour PieceFuelRate = FuelPctPerHour.PerHour(0.0);
    public string? PieceHorizonWhat;
    /// <summary>When the current act ends, on the absolute clock. events
    /// offer horizons from this instant so intervening events cannot drift
    /// them.</summary>
    public Hour? HorizonAt;

    // --- the act's own end conditions
    public Meter? ActDistanceLeft;
    public Hour? SleepWakeAt;
    public HungerRating? ActWakeHunger;
    public FatiguePct? RestFatigueTarget;

    /// <summary>+1 walking toward town, −1 walking back along the road.</summary>
    public int PieceDirection;

    // --- the second cursor: a visibility prop, not an actor (no body, no brain)
    public Meter SightRadiusMeters;
    /// <summary>Separation at which a leaving bear drops out of the render
    /// set. Zero disables leave events.</summary>
    public Meter LeaveRadiusMeters;
    public Meter BearCachePosition;
    public Hour BearCacheClock;
    public SpeedMps BearSpeed = SpeedMps.Mps(1.0);
    public bool BearInSight;

    // --- the brain: acts queue; when one ends, the next opens
    public readonly Queue<Act> Brain = new();

    // --- the late arrival: an act whose landing time slipped
    public Hour? LateArrivalAt;
    public string LateArrivalWhat = "";
    public bool LateArrivalDone;

    // --- everything the calendar has done, in order
    public readonly List<string> Log = new();
    public int EventsProcessed;

    /// <summary>Replace the route. The cache stays where it is and the
    /// piece's rates re-derive from the new ground — an edit is an event
    /// like any other, and it lands at the current instant.</summary>
    public void Remap(Map map, string what)
    {
        Map = map;
        ReopenPiece();
        Log.Add($"[{Clock(PieceStartClock)}] the ground changes: {what}");
        EventsProcessed++;
    }

    /// <summary>Open the first piece.</summary>
    public void Begin(Hour start, WorldState world, BodyState body, Meter totalWalked)
    {
        PieceStartClock = start;
        PieceWorld = world;
        PieceBody = body;
        PieceStartTotalMeters = totalWalked;
        BearCacheClock = start;
        OpenNextAct();
    }

    private void OpenNextAct()
    {
        OpenNextActRaw();
        // Acts that open with nowhere to go end right there: a walk of
        // zero meters, a walk back from the road's start, a walk on from
        // town. A zero-length delta could never be an event, so the act
        // settles at its opening instant.
        while (Mode == Mode.Walking && ImmediateEnd(out string what))
        {
            Log.Add($"[{Clock(PieceStartClock)}] {what}");
            EventsProcessed++;
            ActDistanceLeft = null;
            OpenNextActRaw();
        }
    }

    private void OpenNextActRaw()
    {
        if (Brain.Count == 0)
        {
            Mode = Mode.Resting;
            ActDistanceLeft = null;
            PieceHorizonWhat = null;
            HorizonAt = null;
            SleepWakeAt = null;
            ActWakeHunger = null;
            RestFatigueTarget = null;
        }
        else
        {
            Brain.Dequeue().Open(this);
        }
        ReopenPiece();
    }

    /// <summary>Whether the walking act has already run out of road.</summary>
    private bool ImmediateEnd(out string what)
    {
        var last = Map.Stretches[Map.Stretches.Count - 1];
        if (ActDistanceLeft is Meter left && left <= Meter.Zero)
            what = "reaches the walk goal";
        else if (PieceDirection < 0 && PieceWorld.StretchIndex == 0
            && PieceWorld.OffsetMeters <= Meter.Zero)
            what = "reaches the road's start";
        else if (PieceDirection >= 0 && PieceWorld.StretchIndex == Map.Stretches.Count - 1
            && PieceWorld.OffsetMeters >= last.LengthMeters)
            what = "arrives at town";
        else
        {
            what = "";
            return false;
        }
        return true;
    }

    /// <summary>Re-derive the piece's rates from the committed state.</summary>
    private void ReopenPiece()
    {
        var stretch = Map.Stretches[PieceWorld.StretchIndex];
        if (Mode == Mode.Walking)
        {
            PieceSpeed = Equations.WalkingSpeedMps(stretch.SlopePercent, PieceBody.FatiguePercent);
            PieceDrain = Equations.FuelDrainPerHour(PieceSpeed, stretch.SlopePercent);
        }
        else
        {
            PieceSpeed = SpeedMps.Mps(0.0);
            PieceDrain = Equations.RestingMetabolism;
        }
        SpeedPerHour = MetersPerHour.From(PieceSpeed);
        PieceHungerRate = Equations.HungerRatePerHour(PieceBody.FuelPercent);
        PieceFuelRate = PieceDrain.ToFuelPctPerHour(Equations.FuelStore);
    }

    /// <summary>Next event inside the piece: earliest of every solved event,
    /// the act horizon, the bear's sight crossing, and the late arrival.</summary>
    public (DurationHours Delta, string What) NextEvent() => SolveNext();

    /// <summary>The same solve, label discarded: the piece's valid span.
    /// Reads clamp their projection here — past the next event the piece's
    /// rule of motion is no longer the truth.</summary>
    private DurationHours NextDelta() => SolveNext().Delta;

    private (DurationHours Delta, string What) SolveNext()
    {
        DurationHours? best = null;
        string what = "";
        void Offer(DurationHours hours, string label)
        {
            if (hours.IsFinite && hours > DurationHours.Zero
                && (best is null || hours < best))
            {
                best = hours;
                what = label;
            }
        }

        if (Mode == Mode.Walking)
        {
            var stretch = Map.Stretches[PieceWorld.StretchIndex];
            bool lastStretch = PieceWorld.StretchIndex == Map.Stretches.Count - 1;
            Meter remainingStretch = stretch.LengthMeters - PieceWorld.OffsetMeters;
            if (PieceDirection >= 0)
            {
                Offer(remainingStretch / SpeedPerHour,
                    lastStretch ? "arrives at town" : $"reaches the end of the {stretch.Surface} stretch");
            }
            else
            {
                Offer(PieceWorld.OffsetMeters / SpeedPerHour,
                    PieceWorld.StretchIndex == 0
                        ? "reaches the road's start"
                        : $"reaches the start of the {stretch.Surface} stretch");
            }
            if (ActDistanceLeft is Meter left)
                Offer(left / SpeedPerHour, "reaches the walk goal");
            Offer(PieceBody.FuelPercent / PieceFuelRate, "runs out of food");
        }

        if (Mode == Mode.Resting && RestFatigueTarget is FatiguePct target
            && PieceBody.FatiguePercent > target)
        {
            // tau decay inverted: t = −τ · ln(target / current)
            Offer(Equations.FatigueRecoveryTau
                * -Fraction.Log(target / PieceBody.FatiguePercent),
                "recovers enough to move on");
        }

        if (Mode == Mode.Sleeping)
        {
            if (SleepWakeAt is Hour wake)
                Offer(wake - PieceStartClock, "wakes at the planned hour");
            if (ActWakeHunger is HungerRating wh && PieceBody.HungerLevel < wh)
                Offer((wh - PieceBody.HungerLevel) / PieceHungerRate,
                    $"wakes because hunger hits {wh:0.#}");
        }

        if (HorizonAt is Hour horizon)
            Offer(horizon - PieceStartClock, PieceHorizonWhat ?? "the act horizon");

        if (!BearInSight)
        {
            // The bear walks toward the survivor: its position decreases as
            // the survivor's increases, so the separation closes at the sum
            // of both speeds; piecewise-linear, one division. Both positions
            // are absolute on the map.
            MetersPerHour closing = SpeedPerHour + MetersPerHour.From(BearSpeed);
            Meter separation = BearCachePosition - AbsolutePositionAt(PieceStartClock);
            if (closing > MetersPerHour.Zero && separation > SightRadiusMeters)
                Offer((separation - SightRadiusMeters) / closing,
                    "the bear comes into sight");
        }
        else if (BearSpeed > SpeedMps.Mps(0.0) && LeaveRadiusMeters > Meter.Zero)
        {
            // While the bear moves apart from the survivor (it is behind and
            // fleeing), the separation opens at the sum of both speeds; at
            // the leave radius it drops out of the render set.
            MetersPerHour opening = SpeedPerHour + MetersPerHour.From(BearSpeed);
            Meter separation = AbsolutePositionAt(PieceStartClock) - BearCachePosition;
            if (opening > MetersPerHour.Zero && separation < LeaveRadiusMeters)
                Offer((LeaveRadiusMeters - separation) / opening,
                    "the bear is lost from sight");
        }

        if (!LateArrivalDone && LateArrivalAt is Hour late)
            Offer(late - PieceStartClock, LateArrivalWhat);

        // The bear walks toward town's start; the road's start stops it,
        // the way the road's start stops the survivor.
        if (BearSpeed > SpeedMps.Mps(0.0) && BearCachePosition > Meter.Zero)
            Offer(BearCachePosition / MetersPerHour.From(BearSpeed),
                "the bear reaches the road's start");

        return (best ?? DurationHours.Hours(double.PositiveInfinity), what);
    }

    /// <summary>Apply an event's effect. The state commit happens in the
    /// caller; this is the consequence.</summary>
    private void ApplyEffect(string what)
    {
        // Advance the bear's cache to this event instant with the speed it
        // had until now, before any effect below changes that speed.
        BearCachePosition = ReadBearPositionAtRaw(PieceStartClock);
        BearCacheClock = PieceStartClock;

        switch (what)
        {
            case "the bear comes into sight":
                BearInSight = true;
                BearSpeed = SpeedMps.Mps(0.0);
                Log.Add("    effect: the bear joins the render set and halts");
                break;
            case "the bear is lost from sight":
                BearInSight = false;
                Log.Add("    effect: the bear leaves the render set");
                break;
            case "the bear reaches the road's start":
                BearSpeed = SpeedMps.Mps(0.0);
                Log.Add("    effect: the bear stops at the road's start");
                break;
            case "arrives at town":
            case "reaches the road's start":
            case "reaches the walk goal":
            case "runs out of food":
            case "recovers enough to move on":
            case "wakes at the planned hour":
            case "the planned sleep is over":
            case "the rest ends on its own":
            case "the meal is eaten":
                OpenNextAct();
                Log.Add(Brain.Count > 0 || Mode != Mode.Resting
                    ? $"    effect: the brain's next act — {DescribeCurrentAct()}"
                    : "    effect: no acts left — rests on");
                break;
            default:
                if (what.StartsWith("wakes because hunger", StringComparison.Ordinal))
                {
                    OpenNextAct();
                    Log.Add("    effect: hunger ends the sleep — the brain's next act");
                }
                else if (what.StartsWith("a wolf howls", StringComparison.Ordinal))
                {
                    LateArrivalDone = true;
                    BearSpeed = SpeedMps.Mps(2.0);
                    Log.Add("    effect: the late act lands — the bear, startled, trots off");
                }
                break;
        }
    }

    /// <summary>Bear rule of motion: it walks toward town's start, so its
    /// position decreases.</summary>
    private Meter ReadBearPositionAtRaw(Hour t) =>
        BearCachePosition - MetersPerHour.From(BearSpeed) * (t - BearCacheClock);

    /// <summary>What the survivor is doing right now, in words.</summary>
    public string DescribeCurrentAct() =>
        Mode switch
        {
            Mode.Walking => $"{(PieceDirection < 0 ? "walk back" : "walk")} {(ActDistanceLeft ?? Meter.Zero):0} m more",
            Mode.Resting => RestFatigueTarget is FatiguePct t
                ? $"rest until fatigue {t:0}%"
                : "rest on",
            _ => "sleep",
        };

    /// <summary>Process every event up to time t, in order, landing exactly
    /// on each. Past the last one, the clock simply moves; reads stay valid
    /// because the piece's rule of motion covers the whole stretch.</summary>
    public void AdvanceTo(Hour t)
    {
        while (true)
        {
            var (delta, what) = NextEvent();
            if (!delta.IsFinite || PieceStartClock + delta > t)
                break;

            // Land exactly on the event.
            Commit(delta);
            Log.Add($"[{Clock(PieceStartClock)}] {what}");
            EventsProcessed++;
            ApplyEffect(what);

            // A walk goal that coincided with this event's commit.
            if (PendingGoalReached && Mode == Mode.Walking
                && ActDistanceLeft is Meter left && left <= Meter.Zero)
            {
                PendingGoalReached = false;
                Log.Add($"[{Clock(PieceStartClock)}] reaches the walk goal");
                EventsProcessed++;
                OpenNextAct();
                Log.Add(Brain.Count > 0 || Mode != Mode.Resting
                    ? $"    effect: the brain's next act — {DescribeCurrentAct()}"
                    : "    effect: no acts left — rests on");
            }
            PendingGoalReached = false;
        }
    }

    /// <summary>Move the cache forward by delta using the piece's rules —
    /// the one cascade. Walking back along the road walks the body just as
    /// hard: the odometer and the goal burn distance, not direction.</summary>
    private void Commit(DurationHours delta)
    {
        Meter walked = SpeedPerHour * delta;
        if (PieceDirection < 0)
            walked = -walked;
        Meter advanced = walked.Abs();
        PieceWorld = AdvanceCursor(PieceWorld, walked);
        PieceBody = new BodyState(
            Equations.FuelPercentAfter(PieceBody.FuelPercent, PieceDrain, delta),
            Equations.HungerAfter(PieceBody.HungerLevel, PieceHungerRate, delta),
            Mode == Mode.Walking
                ? Equations.FatigueAfterWalking(
                    PieceBody.FatiguePercent, PieceSpeed, delta)
                : Equations.FatigueAfterResting(PieceBody.FatiguePercent, delta));
        PieceStartTotalMeters += advanced;
        if (ActDistanceLeft is Meter left)
        {
            ActDistanceLeft = Meter.Max(Meter.Zero, left - advanced);
            // When the goal lands on a boundary, the rounding comparison
            // sees the remainder as zero and no event will fire; the act
            // ends at this commit instead.
            PendingGoalReached = left <= Meter.Zero;
        }
        PieceStartClock += delta;
        ReopenPiece();
    }

    /// <summary>Set by Commit when a walk act's distance ran out exactly at
    /// the event just processed.</summary>
    private bool PendingGoalReached;

    /// <summary>A player decision lands as an event at the read instant:
    /// the in-flight piece is committed up to <paramref name="now"/> (no
    /// event can hide in that span — the loop would have landed on it),
    /// the brain's queue is replaced, and the chosen act opens. The
    /// calendar rules still apply — this is an ordinary event whose effect
    /// is an act.</summary>
    public void Interrupt(Hour now, Act act)
    {
        DurationHours delta = now - PieceStartClock;
        if (delta > DurationHours.Zero)
            Commit(delta);
        Brain.Clear();
        Log.Add($"[{Clock(PieceStartClock)}] the survivor decides: {act.Describe()}");
        EventsProcessed++;
        act.Open(this);
        ReopenPiece();
        Log.Add($"    effect: {DescribeCurrentAct()}");
        PendingGoalReached = false;
    }

    /// <summary>Clock as of the last event — the cache's timestamp.</summary>
    public Hour CacheClock => PieceStartClock;

    // ---------- reads: formulas over the cache, no state touched ----------

    /// <summary>Elapsed time as of t, clamped to the piece's valid span: a
    /// read never projects past the piece's next event. Up to there the
    /// rule of motion is a closed formula; past it the world simply does
    /// not know yet, so the camera holds still until the loop lands on
    /// that event.</summary>
    private DurationHours Elapsed(Hour t)
    {
        DurationHours raw = t - PieceStartClock;
        if (raw <= DurationHours.Zero)
            return DurationHours.Zero;
        DurationHours span = NextDelta();
        return raw > span ? span : raw;
    }

    public Meter ReadPositionAt(Hour t)
    {
        Meter walked = SpeedPerHour * Elapsed(t);
        Meter offset = PieceWorld.OffsetMeters + walked;
        var stretch = Map.Stretches[PieceWorld.StretchIndex];
        if (offset > stretch.LengthMeters)
            offset = stretch.LengthMeters; // a read never crosses a boundary
        return offset;
    }

    public Meter ReadTotalWalkedAt(Hour t) =>
        PieceStartTotalMeters + SpeedPerHour * Elapsed(t);

    public FuelPct ReadFuelAt(Hour t) =>
        Equations.FuelPercentAfter(PieceBody.FuelPercent, PieceDrain, Elapsed(t));

    public HungerRating ReadHungerAt(Hour t) =>
        Equations.HungerAfter(PieceBody.HungerLevel, PieceHungerRate, Elapsed(t));

    public FatiguePct ReadFatigueAt(Hour t) =>
        Mode == Mode.Walking
            ? Equations.FatigueAfterWalking(
                PieceBody.FatiguePercent, PieceSpeed, Elapsed(t))
            : Equations.FatigueAfterResting(PieceBody.FatiguePercent, Elapsed(t));

    /// <summary>The survivor's position measured from the map start:
    /// stretch prefix plus the within-stretch offset, plus the piece's
    /// motion up to t — in the direction being walked, clamped into the
    /// road.</summary>
    public Meter AbsolutePositionAt(Hour t)
    {
        Meter prefix = Meter.Zero;
        for (int i = 0; i < PieceWorld.StretchIndex; i++)
            prefix += Map.Stretches[i].LengthMeters;
        Meter motion = SpeedPerHour * Elapsed(t);
        if (PieceDirection < 0)
            motion = -motion;
        Meter position = prefix + PieceWorld.OffsetMeters + motion;
        if (position < Meter.Zero)
            return Meter.Zero;
        return position > Map.TotalMeters ? Map.TotalMeters : position;
    }

    /// <summary>The bear's position read: its own rule of motion, relative
    /// to the same cache clock.</summary>
    public Meter ReadBearPositionAt(Hour t) => ReadBearPositionAtRaw(t);

    /// <summary>The render set: what the camera would draw at time t.</summary>
    public string ReadCameraAt(Hour t)
    {
        Meter walked = ReadTotalWalkedAt(t);
        string line =
            $"[{Clock(t)}] walked {walked,7:0} m" +
            $" ({Mode.ToString().ToLower()}, speed {PieceSpeed:0.00} m/s" +
            $", fuel {ReadFuelAt(t):0.0}%" +
            $", fatigue {ReadFatigueAt(t):0.0}%" +
            $", hunger {ReadHungerAt(t):0.0})";
        if (BearInSight)
        {
            Meter bear = ReadBearPositionAt(t);
            line += $"  |  BEAR in sight at {bear:0} m";
        }
        return line;
    }

    private static string Clock(Hour t) =>
        t.ToTimeSpan().ToString(@"hh\:mm");

    private WorldState AdvanceCursor(WorldState world, Meter walked)
    {
        // The boundary comparisons round to the micrometer (the operator's
        // policy): a landing of 1,999.9999998 m counts as on the line, so a
        // piece never inherits the previous stretch's slope — rolling in
        // the direction of travel, and only that direction.
        Meter offset = world.OffsetMeters + walked;
        int index = world.StretchIndex;
        if (walked >= Meter.Zero)
        {
            while (index < Map.Stretches.Count - 1
                && offset >= Map.Stretches[index].LengthMeters)
            {
                offset = Meter.Max(Meter.Zero,
                    offset - Map.Stretches[index].LengthMeters);
                index++;
            }
            if (offset > Map.Stretches[index].LengthMeters)
                offset = Map.Stretches[index].LengthMeters;
        }
        else
        {
            while (index > 0 && offset <= Meter.Zero)
            {
                index--;
                offset = Map.Stretches[index].LengthMeters + offset;
            }
            if (offset < Meter.Zero)
                offset = Meter.Zero;
        }
        return world with
        {
            StretchIndex = index,
            OffsetMeters = offset,
        };
    }
}
