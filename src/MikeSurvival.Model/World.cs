namespace MikeSurvival.Model;

/// <summary>
/// Where the survivor is and what time it is: the world's own state, and the
/// whole of its persistence. Position is metres from the route's near end;
/// the odometer is the distance walked regardless of direction; the direction
/// is the way the current activity travels (+1 toward the far end, −1 back,
/// 0 holding still).
///
/// Two clocks, deliberately: <see cref="HourOfDay"/> is the phase of the day
/// (what the body's circadian term reads, and what a "wake at 06:00" means),
/// and <see cref="ElapsedSeconds"/> is the monotonic time this world has
/// billed. The phase wraps at midnight; the elapsed total never does, because
/// the world's step grid is hung on it — a wrap must not reset the grid.
///
/// <see cref="PendingSeconds"/> is world time that has arrived but is not yet
/// billed: a frame lands wherever it lands, and the world bills whole steps
/// out of the pending time, so frames can never move the grid.
/// </summary>
public sealed class WorldState
{
    /// <summary>The phase of the day, [0, 24).</summary>
    public HourOfDay HourOfDay { get; set; } = HourOfDay.Hours(6.0);

    /// <summary>Monotonic world time billed. The step grid hangs on this.</summary>
    public WorldSeconds ElapsedSeconds { get; set; } = WorldSeconds.Seconds(0.0);

    /// <summary>Metres from the route's near end, at the last billed instant.</summary>
    public Meter PositionMeters { get; set; } = Meter.Zero;

    /// <summary>Distance walked, either direction, since the world began.</summary>
    public Meter OdometerMeters { get; set; } = Meter.Zero;

    /// <summary>+1 toward the far end, −1 toward the near end, 0 standing.</summary>
    public int Direction { get; set; }

    /// <summary>World time received and not yet billed; always under one step
    /// once the world has caught up.</summary>
    public WorldSeconds PendingSeconds { get; set; } = WorldSeconds.Seconds(0.0);

    public WorldState Clone() => new()
    {
        HourOfDay = HourOfDay,
        ElapsedSeconds = ElapsedSeconds,
        PositionMeters = PositionMeters,
        OdometerMeters = OdometerMeters,
        Direction = Direction,
        PendingSeconds = PendingSeconds,
    };

    /// <summary>World-frozen persistence: the exact state values.</summary>
    public System.Collections.Generic.Dictionary<string, object> ToDictionary()
        => new()
        {
            ["DayHours"] = HourOfDay.Hours(),
            ["ElapsedSeconds"] = ElapsedSeconds.Seconds(),
            ["PositionMeters"] = PositionMeters.Meters(),
            ["OdometerMeters"] = OdometerMeters.Meters(),
            ["Direction"] = Direction,
            ["PendingSeconds"] = PendingSeconds.Seconds(),
        };

    /// <summary>Restore exactly what was saved — the world does not move
    /// while it is not being run.</summary>
    public static WorldState FromDictionary(
        System.Collections.Generic.Dictionary<string, object> d)
        => new()
        {
            HourOfDay = HourOfDay.Hours(Number(d["DayHours"])),
            ElapsedSeconds = WorldSeconds.Seconds(Number(d["ElapsedSeconds"])),
            PositionMeters = Meter.Meters(Number(d["PositionMeters"])),
            OdometerMeters = Meter.Meters(Number(d["OdometerMeters"])),
            Direction = System.Convert.ToInt32(d["Direction"]),
            PendingSeconds = WorldSeconds.Seconds(Number(d["PendingSeconds"])),
        };

    /// <summary>A saved figure: one of the unit types' own numbers.</summary>
    private static Fraction Number(object saved) => saved is Fraction Saved
        ? Saved
        : Fraction.Of(System.Convert.ToDouble(saved));
}

/// <summary>One thing that happened: when, and what, in plain words — the
/// session's own log, read by the recorder and by tests.</summary>
public sealed record WorldEvent(WorldSeconds At, string What);

/// <summary>
/// The rates in effect for the piece now running: the pace the body credits,
/// the effort it bills, each tank's drain rate, and the store's burn rate.
/// This is the piece's rule of motion — what an event inverts, and what the
/// next event re-derives. It is held, not recomputed per read, exactly as the
/// design's cache holds (value, rate) pairs at an event.
/// </summary>
internal sealed class SpanRates
{
    public SpeedMps CreditedPaceMps { get; init; } = SpeedMps.Zero;
    public PowerW EffortWatts { get; init; } = PowerW.Zero;

    /// <summary>Per group: the percent of its tank the surplus drains in one
    /// world hour — zero where the share sits under the group's own line.</summary>
    public PctPerHour[] DrainPctPerHour { get; init; }
        = { PctPerHour.Zero, PctPerHour.Zero, PctPerHour.Zero };

    /// <summary>The store's burn, in percent of store per world hour.</summary>
    public PctPerHour StoreBurnPctPerHour { get; init; } = PctPerHour.Zero;

    /// <summary>Whether the store already sits at the bonk floor.</summary>
    public bool OutOfFuel { get; init; }
}

/// <summary>
/// The world the survivor moves through: a route, a clock, the body, and what
/// the survivor is doing.
///
/// Time is billed in fixed steps of <see cref="StepLength"/>, never in frame
/// deltas: <see cref="Advance"/> adds the time a frame brought to
/// <see cref="WorldState.PendingSeconds"/> and then bills whole steps out of
/// it, so the same span of world time leaves the same state however it was
/// delivered. A step is shortened only to land exactly on an event — the
/// ground changing underfoot, the route's end, an hour an activity ends at —
/// and player intent <see cref="SetIntent"/> bills the pending time to the
/// frame's own instant before the new activity opens, so input lands when it
/// was given rather than at the next step.
///
/// Between billed steps the world is read, not advanced:
/// <see cref="PositionMeters"/> projects the pending time at the pace the last
/// step was credited, clamped at the route and at the next event, while every
/// body quantity stands at its last billed value — the body is stepped, never
/// solved.
/// </summary>
public sealed class World
{
    /// <summary>The step the body is billed in: one world-clock minute, the
    /// harness timeline's own step and the smallest that keeps the fast
    /// refill pool honest. Nothing bills a larger step into the body.</summary>
    public static WorldSeconds StepLength => WorldSeconds.Seconds(60.0);

    private const int EventLogLimit = 400;

    private readonly Body _body;
    private readonly System.Collections.Generic.Queue<Activity> _queue = new();
    private readonly System.Collections.Generic.List<WorldEvent> _events = new();
    private Activity _current;
    private SpeedMps _creditedSpeed = SpeedMps.Zero;
    private SpanRates _rates = new();
    private bool _wasOutOfFuel;
    private readonly bool[] _wasExhausted = new bool[3];
    private string _refusalReason = "";
    private int _stretchUnderfoot;

    public World(Route Route, BodyState BodyState, WorldState State, WorldClock Clock)
    {
        this.Route = Route;
        this.State = State;
        this.Clock = Clock;
        _body = new Body(BodyState);
        _current = new Idling(LoadKg.Zero);
        _stretchUnderfoot = Route.Locate(State.PositionMeters).StretchIndex;
    }

    /// <summary>A world with its own fresh body, empty state and a clock at
    /// 06:00 — what a test or the dev walk starts from.</summary>
    public World(Route Route)
        : this(Route, new BodyState(), new WorldState(),
            new WorldClock(HourOfDay.Hours(6.0)))
    {
    }

    public Route Route { get; }

    public WorldState State { get; }

    public WorldClock Clock { get; }

    /// <summary>The body this world bills, over the state it was given.</summary>
    public Body Body => _body;

    /// <summary>What the survivor is doing now.</summary>
    public Activity CurrentActivity => _current;

    /// <summary>The reason the current activity's act was refused at the last
    /// step, in plain words — empty when nothing was refused. A refused act
    /// bills standing; world time keeps moving.</summary>
    public string RefusalReason => _refusalReason;

    /// <summary>What has happened, oldest first.</summary>
    public System.Collections.Generic.IReadOnlyList<WorldEvent> Events => _events;

    /// <summary>The last billed step's read of the body, null before the
    /// world has billed anything.</summary>
    public Snapshot? LastTick { get; private set; }

    /// <summary>The pace the last billed step was credited, which is the pace
    /// the position read projects at.</summary>
    public SpeedMps CreditedSpeedMps => _creditedSpeed;

    // --- intent

    /// <summary>What the survivor decides to do, landing at this instant:
    /// the pending time is billed at the old activity, the queue is cleared,
    /// and the new activity opens.</summary>
    public void SetIntent(Activity Activity)
    {
        AdvancePendingTime();
        _queue.Clear();
        Open(Activity);
    }

    /// <summary>Append an activity to the queue: it opens when the one
    /// running ends. The scripted and NPC path — the player replaces the
    /// queue instead.</summary>
    public void Enqueue(Activity Activity) => _queue.Enqueue(Activity);

    // --- time

    /// <summary>Hand the world the real seconds a frame took. The clock
    /// dilates while the current activity is sleep; the time becomes pending,
    /// and the world bills whole steps out of it.</summary>
    public void Advance(Second RealSeconds)
    {
        WorldHours Elapsed = Clock.Advance(RealSeconds, _current.Sleeping);
        // The state carries the phase with it, so a world saved and restored
        // knows what time it is without its clock.
        State.HourOfDay = Clock.HourOfDay;
        State.PendingSeconds += Elapsed.ToWorldSeconds();
        AdvanceStep();
    }

    /// <summary>AdvanceStep every whole step the pending time covers, shortened only
    /// to land on an event.</summary>
    private void AdvanceStep()
    {
        // A safety bound on the loop, not a count of anything: each pass
        // bills a step or stops, so a run cannot spin here.
        for (int Pass = 0; Pass < 100000; Pass++)
        {
            WorldSeconds ToEvent = TimeToNextEvent();
            if (ToEvent <= WorldSeconds.Zero)
            {
                // The event is due at the billed instant itself: settle it,
                // and stop if settling changed nothing.
                if (!LandOnEvent())
                    break;
                continue;
            }

            WorldSeconds ToGrid = TimeToNextStep();
            WorldSeconds Want = ToGrid < ToEvent ? ToGrid : ToEvent;
            if (State.PendingSeconds < Want)
                break;

            BillStep(Want);
            State.PendingSeconds -= Want;
            LandOnEvent();
        }
    }

    /// <summary>AdvanceStep the pending time up to now, whatever it is: how player
    /// intent lands at the frame's instant rather than at the next step.</summary>
    private void AdvancePendingTime()
    {
        if (State.PendingSeconds <= WorldSeconds.Zero)
            return;
        BillStep(State.PendingSeconds);
        State.PendingSeconds = WorldSeconds.Zero;
        LandOnEvent();
    }

    /// <summary>One step, billed at whatever the current activity asks for on
    /// the ground underfoot. A refused act bills standing; the body's caps
    /// decide the pace actually credited, and the position moves by it.</summary>
    private void BillStep(WorldSeconds Step)
    {
        WorldSeconds StepStart = State.ElapsedSeconds;
        WorldSeconds PendingAfter = State.PendingSeconds - Step;
        HourOfDay Phase = PhaseAt(PendingAfter);
        WorldHours Hours = Step.ToHours();
        string Surface = Route.SurfaceAt(State.PositionMeters);
        GradePct Grade = Route.GradeFacing(State.PositionMeters, State.Direction);

        PerformResult Result = PerformAct(Surface, Phase, Grade, Hours);
        if (Result.Performed)
        {
            _refusalReason = "";
        }
        else
        {
            _refusalReason = Result.RefusalReason;
            Result = _body.Perform(new Stand(), Context(Surface, Phase), Hours);
        }

        Snapshot Snap = Result.Tick!;
        _creditedSpeed = Snap.SpeedMps;

        // How far the step carried the survivor, in the direction of travel.
        Meter Travel = Snap.SpeedMps * Step;
        Meter Moved = State.Direction < 0 ? -Travel
            : State.Direction > 0 ? Travel : Meter.Zero;
        Meter Position = State.PositionMeters + Moved;
        if (Position < Meter.Zero)
            Position = Meter.Zero;
        if (Position > Route.TotalMeters)
            Position = Route.TotalMeters;
        State.PositionMeters = Position;
        State.OdometerMeters += Moved.Abs();
        State.ElapsedSeconds += Step;
        LastTick = Snap;

        // The next piece's rates, derived at this event from the state it
        // left behind — the body's own answer for the pace and the effort.
        RefreshRates(Snap.SpeedMps, Snap.EffortWatts,
            _current.HandCarryKg > LoadKg.Zero);

        // A threshold that turned over during this step turned over at its
        // opening instant: the body's gate runs first in the tick, so the
        // step that began on the line is the step that latched. Recording it
        // at the step's end would file the event up to a minute late.
        NoteThresholds(StepStart);

        (int Index, _) = Route.Locate(State.PositionMeters);
        if (Index != _stretchUnderfoot)
        {
            _stretchUnderfoot = Index;
            Stretch Now = Route.StretchAt(State.PositionMeters);
            Record($"the ground becomes {Now.SurfaceName} at " +
                $"{Now.GradePct.Percent():+0.#;-0.#;0}%");
        }
    }

    /// <summary>The act the current activity bills, lowered onto the body's
    /// own act records: a walk or a one-hand carry moving, a stand or the
    /// sustained hold standing still.</summary>
    private PerformResult PerformAct(string Surface, HourOfDay Phase, GradePct Grade,
        WorldHours Hours)
    {
        SimContext Ctx = Context(Surface, Phase);
        bool Carrying = _current.HandCarryKg > LoadKg.Zero;
        bool Moving = _current.Moves && _current.AskedPaceMps > SpeedMps.Zero;
        if (Moving)
            return Carrying
                ? _body.Perform(new HandCarry(_current.AskedPaceMps, Grade,
                    _current.HandCarryKg), Ctx, Hours)
                : _body.Perform(new Walk(_current.AskedPaceMps, Grade, LoadKg.Zero),
                    Ctx, Hours);
        return Carrying
            ? _body.Perform(new HandCarry(SpeedMps.Zero, Grade, _current.HandCarryKg),
                Ctx, Hours)
            : _body.Perform(new Stand(), Ctx, Hours);
    }

    private SimContext Context(string Surface, HourOfDay Phase) => new()
    {
        // Fuel availability is the intake system's to supply; until it exists
        // the body is fed, which is what the dev walk has always assumed.
        FoodFraction = FoodFraction.Full,
        SurfaceName = Surface,
        Sleeping = _current.Sleeping,
        HourOfDay = Phase,
    };

    // --- events

    /// <summary>The time to the next event at the current pace: the stretch
    /// edge ahead (which is the route's end when there is none left), or an
    /// hour an activity ends at. The pace is the last step's credited pace —
    /// the same pace the step about to be billed will start from.</summary>
    private WorldSeconds TimeToNextEvent()
    {
        WorldSeconds Smallest = WorldSeconds.Seconds(double.PositiveInfinity);
        if (_current.Moves && _creditedSpeed > SpeedMps.Zero)
        {
            // Distance over pace is a time; both are the model's own units.
            WorldSeconds ToEdge = Route.DistanceToStretchEdge(
                State.PositionMeters, State.Direction) / _creditedSpeed;
            Smallest = ToEdge;
        }
        if (_current.EndsAt is { } EndsAt)
        {
            // An activity that ends on a clock hour carries the instant it
            // ends at, fixed when it opened: the world lands a step on it
            // rather than recomputing an hour that may have just passed.
            WorldSeconds ToEnd = EndsAt - State.ElapsedSeconds;
            Smallest = WorldSeconds.Min(Smallest, ToEnd);
        }

        // The body's own thresholds. Inside a piece every rate holds still,
        // so each crossing is one division — the design's first inversion —
        // and the step is cut there so the rates re-derive at the instant the
        // body's own bookkeeping turns over: the pace shuffles at the bonk,
        // and the tank's line arms the exhaustion latch and its pace cap.
        //
        // A threshold already reached is not an event: a zero-length crossing
        // could never be an event, and the commit owns the tie. The body's
        // next step is what turns the state over, so the event drops out and
        // the grid step stands.
        BodyState Body = _body.State;
        if (!_rates.OutOfFuel && _rates.StoreBurnPctPerHour > PctPerHour.Zero)
        {
            GlycogenPct Gap = Body.GlycogenStorePct - Energy.OutOfFuelFloorPct;
            if (Gap > GlycogenPct.Zero)
            {
                WorldHours ToFloor = Gap / _rates.StoreBurnPctPerHour;
                Smallest = WorldSeconds.Min(Smallest, ToFloor.ToWorldSeconds());
            }
        }
        foreach (MuscleGroup Group in Body.Groups)
        {
            PctPerHour Rate = _rates.DrainPctPerHour[(int)Group.Kind];
            if (Rate <= PctPerHour.Zero || Group.Exhausted)
                continue;
            ReserveTankPct Gap = Group.ReservePct - Energy.ExhaustionEntryPct;
            if (Gap <= ReserveTankPct.Zero)
                continue;
            WorldHours ToLine = Gap / Rate;
            Smallest = WorldSeconds.Min(Smallest, ToLine.ToWorldSeconds());
        }
        return Smallest;
    }

    /// <summary>Records the body's thresholds turning over — the store
    /// reaching the bonk floor, a tank reaching its exhaustion line and
    /// leaving it again — stamped with the instant the step that turned them
    /// over began at.</summary>
    private void NoteThresholds(WorldSeconds At)
    {
        BodyState Body = _body.State;
        bool OutOfFuel = Body.Glycogen.OutOfFuel;
        if (OutOfFuel && !_wasOutOfFuel)
            Note(At, "the fuel store reaches the bonk floor — the pace shuffles");
        _wasOutOfFuel = OutOfFuel;
        foreach (MuscleGroup Group in Body.Groups)
        {
            int Index = (int)Group.Kind;
            string Part = Group.Kind.ToString().ToLowerInvariant();
            if (Group.Exhausted && !_wasExhausted[Index])
                Note(At, $"the {Part} tank reaches the empty mark — " +
                    "the pace is held from here");
            else if (!Group.Exhausted && _wasExhausted[Index])
                Note(At, $"the {Part} tank recovers past the release mark — " +
                    "the held pace lifts");
            _wasExhausted[Index] = Group.Exhausted;
        }
    }

    /// <summary>Files an event at a given instant, keeping the log bounded.</summary>
    private void Note(WorldSeconds At, string What)
        => _events.Add(new WorldEvent(At, What));

    /// <summary>Time to the next line of the step grid: the grid is hung on
    /// the world's own billed time, so frames cannot move it.</summary>
    private WorldSeconds TimeToNextStep()
        => StepLength - State.ElapsedSeconds.Remainder(StepLength);

    /// <summary>End an activity that has finished, and open the next.
    /// Returns whether anything changed, so the billing loop cannot spin.</summary>
    private bool LandOnEvent()
    {
        if (!_current.Finished(this))
            return false;
        Record(_current.Moves && AtRouteEnd
            ? "reaches the end of the route"
            : $"{_current.Describe()} is over");
        Open(_queue.Count > 0 ? _queue.Dequeue() : new Idling(LoadKg.Zero));
        return true;
    }

    /// <summary>Open an activity: it becomes the piece's intent, and the
    /// rates are derived for it — from the pace asked for, since no step has
    /// yet told the body's answer. The first step re-derives them exactly.</summary>
    private void Open(Activity Activity)
    {
        _current = Activity;
        _current.Open(this);
        RefreshRates(Activity.AskedPaceMps,
            EffortFor(Activity.AskedPaceMps),
            Activity.HandCarryKg > LoadKg.Zero);
        Record($"begins: {_current.Describe()}");
    }

    /// <summary>Derives the piece's rates from the state as it stands and the
    /// pace and effort in force, and holds them: an event inverts one by a
    /// division, and the next event re-derives them.</summary>
    private void RefreshRates(SpeedMps PaceMps, PowerW EffortWatts, bool Carrying)
    {
        BodyState State = _body.State;
        bool OutOfFuel = State.Glycogen.OutOfFuel;
        ActClass Class = Carrying && PaceMps > SpeedMps.Zero
            ? ActClass.HandCarry : ActClass.Locomotion;
        PowerW[] Watts = BodyState.SplitWatts(EffortWatts, Class);
        var Drain = new PctPerHour[3];
        foreach (MuscleGroup Group in State.Groups)
        {
            PowerW Line = State.GroupLimitWattsNow(Group.Kind, Clock.HourOfDay);
            PowerW Surplus = OutOfFuel ? PowerW.Zero : Watts[(int)Group.Kind] - Line;
            Drain[(int)Group.Kind] = Surplus > PowerW.Zero
                ? Group.ReserveDrainPerHour(Surplus)
                : PctPerHour.Zero;
        }
        _rates = new SpanRates
        {
            CreditedPaceMps = PaceMps,
            EffortWatts = EffortWatts,
            DrainPctPerHour = Drain,
            StoreBurnPctPerHour = PaceMps > SpeedMps.Zero
                ? State.Glycogen.BurnPerHour(EffortWatts) : PctPerHour.Zero,
            OutOfFuel = OutOfFuel,
        };
    }

    /// <summary>The effort an act asks for at a pace, before any cap: the same
    /// locomotion law the tick bills, on the surface underfoot, so an event
    /// solved at an activity's open agrees with the step that follows. Past
    /// the first step the snapshot's own effort is used instead, exactly.</summary>
    private PowerW EffortFor(SpeedMps PaceMps)
    {
        // An unknown surface reads neutral ground, as it does in the tick.
        (TerrainFraction TerrainFrac, SpeedMps _) =
            Energy.Surfaces.TryGetValue(
                Route.SurfaceAt(State.PositionMeters), out var Surface)
                ? Surface : (TerrainFraction.Fraction(Fraction.One), SpeedMps.Zero);
        PowerW Effort = Gait.CostW(Energy.MassKg, LoadKg.Zero,
            PaceMps, GradeUnderfoot(), Fraction.One, _body.State.EimdPct, TerrainFrac);
        return Effort < Energy.RestWatts ? Energy.RestWatts : Effort;
    }

    /// <summary>The grade underfoot at the billed position, facing the way
    /// the survivor is travelling.</summary>
    private GradePct GradeUnderfoot()
        => Route.GradeFacing(State.PositionMeters, State.Direction);

    private void Record(string What)
    {
        _events.Add(new WorldEvent(State.ElapsedSeconds, What));
        while (_events.Count > EventLogLimit)
            _events.RemoveAt(0);
    }

    // --- reads

    /// <summary>Where the survivor is now: the billed position projected
    /// through the pending time at the credited pace, clamped at the route and
    /// at the next event. A read never advances anything.</summary>
    public Meter PositionMeters
    {
        get
        {
            if (State.PendingSeconds <= WorldSeconds.Zero
                || _creditedSpeed <= SpeedMps.Zero || State.Direction == 0)
                return State.PositionMeters;
            // A read never projects past the piece's next event: the rule of
            // motion holds only up to there, so the projection stops at the
            // horizon and the camera waits for the loop to land on it.
            WorldSeconds ToEvent = TimeToNextEvent();
            WorldSeconds Bounded = ToEvent < State.PendingSeconds
                ? ToEvent : State.PendingSeconds;
            Meter Travel = _creditedSpeed * Bounded;
            Meter Position = State.PositionMeters
                + (State.Direction < 0 ? -Travel : Travel);
            if (Position < Meter.Zero)
                Position = Meter.Zero;
            if (Position > Route.TotalMeters)
                Position = Route.TotalMeters;
            return Position;
        }
    }

    /// <summary>The height of the ground under the read position.</summary>
    public Meter ElevationMeters => Route.ElevationAt(PositionMeters);

    /// <summary>The surface under the billed position — the ground the body
    /// is being billed on, which is the ground that matters to the meters.</summary>
    public string SurfaceName => Route.SurfaceAt(State.PositionMeters);

    /// <summary>How much route is left in the direction of travel.</summary>
    public Meter DistanceToRouteEndMeters => State.Direction < 0
        ? PositionMeters
        : Route.TotalMeters - PositionMeters;

    /// <summary>The phase of the day at the read instant: what the clock says
    /// now, including time not yet billed.</summary>
    public HourOfDay HourOfDay => Clock.HourOfDay;

    /// <summary>How long until the next event, as the world solves it now:
    /// what the HUD counts down and what a test reads to see the event set.</summary>
    internal WorldSeconds NextEventInSeconds => TimeToNextEvent();

    /// <summary>Whether the survivor is standing at an end of the route. A
    /// travelling direction asks about the end it is heading for; a standing
    /// direction asks about either.</summary>
    public bool AtRouteEnd
    {
        get
        {
            bool AtFar = State.PositionMeters >= Route.TotalMeters;
            bool AtNear = State.PositionMeters <= Meter.Zero;
            if (State.Direction > 0)
                return AtFar;
            if (State.Direction < 0)
                return AtNear;
            return AtFar || AtNear;
        }
    }

    /// <summary>The phase of the day at the billed instant: the clock's phase
    /// now, less the time still pending. This is the phase an activity opens
    /// on, and the phase a step ends at.</summary>
    internal HourOfDay AdvancePhase => PhaseAt(State.PendingSeconds);

    /// <summary>The phase of the day at a billed instant: the clock's phase
    /// now, less the time still pending after that instant. The phase wraps at
    /// midnight; comparisons round, so dust never decides an event.</summary>
    private HourOfDay PhaseAt(WorldSeconds PendingAfter)
        => Clock.HourOfDay.HoursLater(-PendingAfter.ToHours());
}
