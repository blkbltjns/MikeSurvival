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
/// advanced. The phase wraps at midnight; the elapsed total never does,
/// because the world's step grid is hung on it — a wrap must not reset the
/// grid.
///
/// <see cref="PendingSeconds"/> is world time that has arrived but is not yet
/// advanced: a frame lands wherever it lands, and the world advances whole
/// steps out of the pending time, so frames can never move the grid.
/// </summary>
public sealed class WorldState
{
    /// <summary>The phase of the day, [0, 24).</summary>
    public HourOfDay HourOfDay { get; set; } = HourOfDay.Hours(6.0);

    /// <summary>Monotonic advanced world time. The step grid hangs on this.</summary>
    public WorldSeconds ElapsedSeconds { get; set; } = WorldSeconds.Seconds(0.0);

    /// <summary>Metres from the route's near end, at the last advanced instant.</summary>
    public Meter PositionMeters { get; set; } = Meter.Zero;

    /// <summary>Distance walked, either direction, since the world began.</summary>
    public Meter OdometerMeters { get; set; } = Meter.Zero;

    /// <summary>+1 toward the far end, −1 toward the near end, 0 standing.</summary>
    public int Direction { get; set; }

    /// <summary>World time received and not yet advanced; always under one step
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
            ["HourOfDay"] = HourOfDay.Hours(),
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
            // Old saves store this value under the key "DayHours".
            HourOfDay = HourOfDay.Hours(Number(
                d.TryGetValue("HourOfDay", out object HourSaved)
                    ? HourSaved : d["DayHours"])),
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

/// <summary>One thing that happened: when, and what, in plain words.</summary>
public sealed record WorldEvent(WorldSeconds At, string What);

/// <summary>
/// The world the survivor moves through: a route, a clock, the body, and
/// what the survivor is doing.
///
/// Time is advanced in fixed steps of <see cref="StepLength"/>, never in
/// frame deltas: <see cref="Advance"/> adds the time a frame brought to
/// <see cref="WorldState.PendingSeconds"/> and then advances whole steps out
/// of it, so the same span of world time leaves the same state however it
/// was delivered. A step is shortened only to land exactly on an event —
/// the ground changing underfoot, the route's end, an hour an activity ends
/// at — and <see cref="SetIntent"/> advances the pending time to the frame's
/// own instant before the new activity opens, so input lands when it was
/// given rather than at the next step.
///
/// Between advanced steps the world is read, not advanced:
/// <see cref="PositionMeters"/> projects the pending time at the pace the
/// last step was credited, held at the route and at the next event,
/// while every body quantity stands at its last advanced value.
/// </summary>
public sealed class World
{
    /// <summary>The step the body is advanced in. A world minute is the
    /// harness timeline's own step, the smallest that keeps the fast refill
    /// pool honest, and what every recorded scenario runs on; the walk
    /// playground takes a finer step, because a step is also how long a
    /// decision waits before the body acts on it, and a minute of standing
    /// still after a key press is not a walk. Nothing advances a larger step
    /// into the body.</summary>
    public WorldSeconds StepLength { get; }

    private const int EventLogLimit = 400;

    private readonly Body _body;
    private readonly System.Collections.Generic.Queue<Activity> _queue = new();
    private readonly System.Collections.Generic.List<WorldEvent> _events = new();
    private Activity _current;
    private SpeedMps _creditedSpeed = SpeedMps.Zero;
    private SpeedMps _ratePace = SpeedMps.Zero;
    private PowerW _rateEffort = PowerW.Zero;
    private bool _rateCarrying;
    private bool _wasOutOfFuel;
    private readonly bool[] _wasExhausted = new bool[3];
    private bool _wasHypothermic;
    private bool _wasOverheated;
    private bool _wasDehydrated;
    private bool _wasHyponatremic;
    private bool _wasHypernatremic;
    private string _refusalReason = "";
    private int _stretchUnderfoot;

    public World(Route Route, BodyState BodyState, WorldState State, WorldClock Clock)
        : this(Route, BodyState, State, Clock,
            WorldSeconds.Seconds(60.0))
    {
    }

    /// <summary>A world stepping at the given length: the body is advanced in
    /// whole steps of it out of the pending time.</summary>
    public World(Route Route, BodyState BodyState, WorldState State,
        WorldClock Clock, WorldSeconds StepLength)
    {
        if (StepLength <= WorldSeconds.Zero)
            throw new System.ArgumentOutOfRangeException(nameof(StepLength),
                "World step length must be strictly positive.");
        this.Route = Route;
        this.State = State;
        this.Clock = Clock;
        this.StepLength = StepLength;
        _body = new Body(BodyState);
        _current = new Idling(LoadKg.Zero);
        _stretchUnderfoot = Route.Locate(State.PositionMeters, State.Direction).StretchIndex;
        // Initialize threshold edge flags from restored BodyState to avoid duplicate events on load.
        _wasOutOfFuel = BodyState.IsOutOfFuel;
        foreach (MuscleGroup Group in BodyState.Groups)
            _wasExhausted[(int)Group.Kind] = Group.Exhausted;
        _wasHypothermic = BodyState.Thermal.CoreTempC <= ThermalState.MildHypothermiaC;
        _wasOverheated = BodyState.Thermal.CoreTempC >= TempC.C(38.5);
        _wasDehydrated = BodyState.Hydration.DehydrationPct >= Fraction.Of(3.0);
        _wasHyponatremic = BodyState.Hydration.PlasmaSodiumMmolL <= ConcentrationMmolL.MmolL(132.0);
        _wasHypernatremic = BodyState.Hydration.PlasmaSodiumMmolL >= ConcentrationMmolL.MmolL(150.0);
    }

    /// <summary>A world with its own fresh body, empty state and a clock at
    /// 06:00 — what a test or the dev walk starts from.</summary>
    public World(Route Route)
        : this(Route, new BodyState(), new WorldState(),
            new WorldClock(HourOfDay.Hours(6.0)))
    {
    }

    /// <summary>The same, stepping at the given length: the walk playground
    /// wants a step short enough that a key press walks.</summary>
    public World(Route Route, WorldSeconds StepLength)
        : this(Route, new BodyState(), new WorldState(),
            new WorldClock(HourOfDay.Hours(6.0)), StepLength)
    {
    }

    public Route Route { get; private set; }

    public WorldState State { get; }

    public WorldClock Clock { get; }

    /// <summary>The body this world advances, over the state it was given.</summary>
    public Body Body => _body;

    /// <summary>What the survivor is doing now.</summary>
    public Activity CurrentActivity => _current;

    /// <summary>The reason the current activity's act was refused at the
    /// last step, in plain words — empty when nothing was refused. A
    /// refused act drains standing.</summary>
    public string RefusalReason => _refusalReason;

    /// <summary>The world's food availability, handed to the body every
    /// tick: full in a world that feeds its survivor ambiently, zero in
    /// one where eating is an act and the stomach is the only supply.</summary>
    public FoodFraction FoodFraction { get; set; } = FoodFraction.Full;

    /// <summary>Whether hydration is maintained ambiently (true for legacy
    /// scenarios) or strictly from drinking, food moisture, and metabolic
    /// water (false for survival mode).</summary>
    public bool AmbientHydration { get; set; } = true;

    /// <summary>Current ambient thermal conditions surrounding the survivor.</summary>
    public EnvironmentState Environment { get; set; } = EnvironmentState.TemperateDefault;

    /// <summary>What has happened, oldest first.</summary>
    public System.Collections.Generic.IReadOnlyList<WorldEvent> Events => _events;

    /// <summary>The last advanced step's read of the body, null before the
    /// world has advanced anything.</summary>
    public Snapshot? LastTick { get; private set; }

    /// <summary>The pace the last advanced step was credited, which is the pace
    /// the position read projects at.</summary>
    public SpeedMps CreditedSpeedMps => _creditedSpeed;

    // --- intent

    /// <summary>What the survivor decides to do, landing at this instant:
    /// the pending time is advanced at the old activity, the queue is
    /// cleared, and the new activity opens.</summary>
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

    /// <summary>Replaces the route underfoot without disturbing body state or
    /// clocks, advancing pending time first and clamping position to the new
    /// route.</summary>
    public void ReplaceRoute(Route newRoute)
    {
        AdvancePendingTime();
        Route = newRoute;
        if (State.PositionMeters > Route.TotalMeters)
            State.PositionMeters = Route.TotalMeters;
        else if (State.PositionMeters < Meter.Zero)
            State.PositionMeters = Meter.Zero;
        _stretchUnderfoot = Route.Locate(State.PositionMeters, State.Direction).StretchIndex;
        LoadKg Pack = _current is Locomotion Locomoting ? Locomoting.PackKg : LoadKg.Zero;
        string Surf = Route.SurfaceAt(State.PositionMeters, State.Direction);
        GradePct Grade = GradeUnderfoot();
        _refusalReason = CurrentRefusalReason(Surf, Grade);
        var (EstPace, EstEffort) =
            !_current.Sleeping && (_current.Moves || _current.HandCarryKg > LoadKg.Zero)
            && string.IsNullOrEmpty(_refusalReason)
                ? _body.EstimateLocomotion(_current.AskedPaceMps, Grade, Pack,
                    _current.HandCarryKg, Surf, AdvancedPhase)
                : (SpeedMps.Zero, PowerW.Zero);
        _creditedSpeed = EstPace;
        RefreshRates(EstPace, EstEffort, !_current.Sleeping && _current.HandCarryKg > LoadKg.Zero);
    }

    // --- time

    /// <summary>Hand the world the real seconds a frame took. The clock
    /// dilates while the current activity is sleep; the time becomes pending,
    /// and the world advances whole steps out of it.</summary>
    public void Advance(Second RealSeconds)
    {
        WorldHours Elapsed = Clock.Advance(RealSeconds, _current.Sleeping);
        // The state carries the phase with it, so a world saved and restored
        // knows what time it is without its clock.
        State.HourOfDay = Clock.HourOfDay;
        State.PendingSeconds += Elapsed.ToWorldSeconds();
        AdvanceStep();
    }

    /// <summary>Advance by whole steps out of the pending time, shortened
    /// only to land on an event.</summary>
    private void AdvanceStep()
    {
        WorldSeconds MinStep = WorldSeconds.Seconds(1e-4);
        // A safety bound on the loop, not a count of anything: each pass
        // advances a step or stops, so a run cannot spin here.
        for (int Pass = 0; Pass < 100000; Pass++)
        {
            WorldSeconds ToEvent = TimeToNextEvent();
            if (ToEvent <= WorldSeconds.Zero)
            {
                // The event is due at the advanced instant itself: settle it if
                // the activity has ended; otherwise advance MinStep so threshold
                // floating-point dust never stalls the world loop.
                if (LandOnEvent())
                    continue;
                ToEvent = MinStep;
            }

            WorldSeconds ToGrid = TimeToNextStep();
            WorldSeconds Want = ToGrid < ToEvent ? ToGrid : ToEvent;
            if (Want < MinStep)
                Want = State.PendingSeconds < MinStep ? State.PendingSeconds : MinStep;
            if (Want <= WorldSeconds.Zero || State.PendingSeconds < Want)
                break;

            AdvanceStep(Want);
            LandOnEvent();
        }
    }

    /// <summary>Advance the pending time up to now, splitting at any
    /// intermediate event (stretch boundary or activity end) before stepping
    /// the final sub-grid remainder so player intent lands accurately.</summary>
    private void AdvancePendingTime()
    {
        WorldSeconds MinStep = WorldSeconds.Seconds(1e-4);
        for (int Pass = 0; Pass < 1000 && State.PendingSeconds > WorldSeconds.Zero; Pass++)
        {
            WorldSeconds ToEvent = TimeToNextEvent();
            if (ToEvent <= WorldSeconds.Zero)
            {
                if (LandOnEvent())
                    continue;
                ToEvent = MinStep;
            }
            WorldSeconds Want = ToEvent < State.PendingSeconds ? ToEvent : State.PendingSeconds;
            if (Want <= WorldSeconds.Zero)
                break;
            AdvanceStep(Want);
            LandOnEvent();
        }
    }

    /// <summary>One step, advanced at whatever the current activity asks for on
    /// the ground underfoot. A refused act drains standing; the body's caps
    /// decide the pace actually credited, and the position moves by it.</summary>
    private void AdvanceStep(WorldSeconds Step)
    {
        WorldSeconds PendingAfter = State.PendingSeconds - Step;
        HourOfDay Phase = PhaseAt(PendingAfter);
        WorldHours Hours = Step.ToHours();
        string Surface = Route.SurfaceAt(State.PositionMeters, State.Direction);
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
        Meter OldPosition = State.PositionMeters;
        Meter Travel = Snap.SpeedMps * Step;
        Meter Moved = State.Direction < 0 ? -Travel
            : State.Direction > 0 ? Travel : Meter.Zero;
        Meter Position = OldPosition + Moved;
        if (Position < Meter.Zero)
            Position = Meter.Zero;
        if (Position > Route.TotalMeters)
            Position = Route.TotalMeters;
        State.PositionMeters = Position;
        State.OdometerMeters += (Position - OldPosition).Abs();
        State.ElapsedSeconds += Step;
        // Deduct Step from PendingSeconds BEFORE NoteThresholds so any thermal wake-interrupt
        // inside NoteThresholds undilates ONLY the truly unexecuted post-wake pending seconds.
        State.PendingSeconds = PendingAfter > WorldSeconds.Zero
            ? PendingAfter : WorldSeconds.Zero;
        LastTick = Snap;

        // The next piece's rates, derived at this event from the state it
        // left behind.
        RefreshRates(Snap.SpeedMps, Snap.EffortWatts,
            !_current.Sleeping && _current.HandCarryKg > LoadKg.Zero);

        // Threshold crossings land at the advanced step's end instant (matching
        // TimeToNextEvent's exact step cut and wake-interrupt timestamps).
        NoteThresholds(State.ElapsedSeconds);

        (int Index, _) = Route.Locate(State.PositionMeters, State.Direction);
        if (Index != _stretchUnderfoot)
        {
            _stretchUnderfoot = Index;
            Stretch Now = Route.StretchAt(State.PositionMeters, State.Direction);
            GradePct Facing = State.Direction != 0
                ? Route.GradeFacing(State.PositionMeters, State.Direction)
                : Now.GradePct;
            Record($"the ground becomes {Now.SurfaceName} at " +
                $"{Facing.Percent():+0.#;-0.#;0}%");
            // Re-derive refusal, capped speed, and effort for the new stretch via the body's
            // own cap solver so exhausted/refused survivors never rubber-band forward.
            LoadKg Pack = _current is Locomotion Loc ? Loc.PackKg : LoadKg.Zero;
            _refusalReason = CurrentRefusalReason(Now.SurfaceName, Facing);
            var (CappedPace, CappedEffort) = _current.Moves && string.IsNullOrEmpty(_refusalReason)
                ? _body.EstimateLocomotion(_current.AskedPaceMps, Facing, Pack,
                    _current.HandCarryKg, Now.SurfaceName, Phase)
                : (SpeedMps.Zero, PowerW.Zero);
            _creditedSpeed = CappedPace;
            RefreshRates(CappedPace, CappedEffort, !_current.Sleeping && _current.HandCarryKg > LoadKg.Zero);
        }
    }

    /// <summary>The act the current activity drains, lowered onto the body's
    /// own act records: a walk or a one-hand carry moving, a stand or the
    /// sustained hold standing still.</summary>
    private PerformResult PerformAct(string Surface, HourOfDay Phase, GradePct Grade,
        WorldHours Hours)
    {
        SimContext Ctx = Context(Surface, Phase);
        bool Carrying = !_current.Sleeping && _current.HandCarryKg > LoadKg.Zero;
        bool Moving = !_current.Sleeping && _current.Moves && _current.AskedPaceMps > SpeedMps.Zero;
        LoadKg PackKg = _current is Locomotion Locomoting
            ? Locomoting.PackKg : LoadKg.Zero;
        if (Moving)
            return Carrying
                ? _body.Perform(new HandCarry(_current.AskedPaceMps, Grade,
                    _current.HandCarryKg, PackKg), Ctx, Hours)
                : PackKg >= Energy.LoadedMarchThresholdKg
                    ? _body.Perform(new March(_current.AskedPaceMps, Grade, PackKg),
                        Ctx, Hours)
                    : _body.Perform(new Walk(_current.AskedPaceMps, Grade, PackKg),
                        Ctx, Hours);
        return Carrying
            ? _body.Perform(new HandCarry(SpeedMps.Zero, Grade, _current.HandCarryKg, PackKg),
                Ctx, Hours)
            : _body.Perform(new Stand(), Ctx, Hours);
    }

    private SimContext Context(string Surface, HourOfDay Phase) => new()
    {
        // Food and water availability are the world's own choice.
        FoodFraction = FoodFraction,
        AmbientHydration = AmbientHydration,
        Environment = Environment,
        SurfaceName = Surface,
        Sleeping = _current.Sleeping,
        HourOfDay = Phase,
    };

    // --- events

    /// <summary>The time to the next event at the current pace: the stretch
    /// edge ahead, or an hour an activity ends at, or a body threshold
    /// turning over.</summary>
    private WorldSeconds TimeToNextEvent()
    {
        WorldSeconds Smallest = WorldSeconds.Seconds(double.PositiveInfinity);
        SpeedMps EdgeSpeed = _creditedSpeed > _ratePace ? _creditedSpeed : _ratePace;
        // If previously refused for force, check whether recovery cleared the refusal
        // before predicting stretch edges — avoiding both spin-loop stalls while refused
        // and stretch-boundary overshoots on the first recovered step.
        if (EdgeSpeed <= SpeedMps.Zero && _current.Moves && !string.IsNullOrEmpty(_refusalReason))
        {
            string Surf = Route.SurfaceAt(State.PositionMeters, State.Direction);
            GradePct Grade = GradeUnderfoot();
            if (string.IsNullOrEmpty(CurrentRefusalReason(Surf, Grade)))
            {
                LoadKg Pack = _current is Locomotion Loc ? Loc.PackKg : LoadKg.Zero;
                EdgeSpeed = _body.EstimateLocomotion(_current.AskedPaceMps, Grade, Pack,
                    _current.HandCarryKg, Surf, AdvancedPhase).CappedPaceMps;
            }
        }
        if (_current.Moves && State.Direction != 0 && EdgeSpeed > SpeedMps.Zero)
        {
            WorldSeconds ToEdge = Route.DistanceToStretchEdge(
                State.PositionMeters, State.Direction) / EdgeSpeed;
            Smallest = ToEdge;
        }
        if (_current.EndsAt is { } EndsAt)
        {
            WorldSeconds ToEnd = EndsAt - State.ElapsedSeconds;
            Smallest = WorldSeconds.Min(Smallest, ToEnd);
        }

        // Ask the body for its next internal threshold at the settled phase
        // (independent of pending frame time) instead of duplicating organ
        // rate math inside World.
        WorldSeconds ToBody = _body.NextThresholdInSeconds(
            _ratePace, _rateEffort, _rateCarrying, AdvancedPhase, _current.HandCarryKg);
        return WorldSeconds.Min(Smallest, ToBody);
    }

    private string CurrentRefusalReason(string Surface, GradePct Grade)
    {
        if (_current.Sleeping) return "";
        bool Carrying = _current.HandCarryKg > LoadKg.Zero;
        bool Moving = _current.Moves && _current.AskedPaceMps > SpeedMps.Zero;
        LoadKg PackKg = _current is Locomotion Locomoting ? Locomoting.PackKg : LoadKg.Zero;
        if (Moving)
            return Carrying
                ? _body.RefusalReason(new HandCarry(_current.AskedPaceMps, Grade, _current.HandCarryKg, PackKg))
                : PackKg >= Energy.LoadedMarchThresholdKg
                    ? _body.RefusalReason(new March(_current.AskedPaceMps, Grade, PackKg))
                    : _body.RefusalReason(new Walk(_current.AskedPaceMps, Grade, PackKg));
        return Carrying
            ? _body.RefusalReason(new HandCarry(SpeedMps.Zero, Grade, _current.HandCarryKg, PackKg))
            : "";
    }

    /// <summary>Records the body's thresholds turning over — the store
    /// reaching the out-of-fuel floor, a tank reaching its exhaustion line and
    /// leaving it again — stamped with the instant the step that turned them
    /// over began at.</summary>
    private void NoteThresholds(WorldSeconds At)
    {
        BodyState Body = _body.State;
        bool OutOfFuel = Body.IsOutOfFuel;
        if (OutOfFuel && !_wasOutOfFuel)
            Record("the fuel store runs out — the pace drops to a slow walk",
                At);
        _wasOutOfFuel = OutOfFuel;
        foreach (MuscleGroup Group in Body.Groups)
        {
            int Index = (int)Group.Kind;
            string Part = Group.Kind.ToString().ToLowerInvariant();
            if (Group.Exhausted && !_wasExhausted[Index])
                Record($"the {Part} tank reaches the empty mark — " +
                    "the pace is held to what the tank supports", At);
            else if (!Group.Exhausted && _wasExhausted[Index])
                Record($"the {Part} tank climbs off the empty mark — " +
                    "the pace lifts", At);
            _wasExhausted[Index] = Group.Exhausted;
        }

        bool Hypo = Body.Thermal.CoreTempC <= ThermalState.MildHypothermiaC;
        if (Hypo && !_wasHypothermic)
            Record("core temperature drops below 35.0 °C — hypothermia setting in", At);
        _wasHypothermic = Hypo;

        bool Hot = Body.Thermal.CoreTempC >= TempC.C(38.5);
        if (Hot && !_wasOverheated)
            Record("core temperature climbs past 38.5 °C — overheating", At);
        _wasOverheated = Hot;

        bool Dehy = Body.Hydration.DehydrationPct >= Fraction.Of(3.0);
        if (Dehy && !_wasDehydrated)
            Record("fluid deficit reaches 3% of body weight — dehydrated", At);
        _wasDehydrated = Dehy;

        bool LowNa = Body.Hydration.PlasmaSodiumMmolL <= ConcentrationMmolL.MmolL(132.0);
        if (LowNa && !_wasHyponatremic)
            Record("blood sodium drops below 132 mmol/L — low-salt imbalance", At);
        _wasHyponatremic = LowNa;

        bool HighNa = Body.Hydration.PlasmaSodiumMmolL >= ConcentrationMmolL.MmolL(150.0);
        if (HighNa && !_wasHypernatremic)
            Record("blood sodium climbs past 150 mmol/L — high-salt strain", At);
        _wasHypernatremic = HighNa;

        // Wake-interrupt rule: dangerous cold, vigorous shivering, or heat wakes a sleeping survivor.
        if (_current.Sleeping)
        {
            if (Body.Thermal.LastShiveringWatts >= PowerW.W(Fraction.Of(80.0)))
            {
                Record("woke up shivering hard from the cold", State.ElapsedSeconds);
                Open(new Idling(_current.HandCarryKg));
            }
            else if (Body.Thermal.CoreTempC <= ThermalState.WakeColdInterruptC)
            {
                Record("woke up dangerously cold", State.ElapsedSeconds);
                Open(new Idling(_current.HandCarryKg));
            }
            else if (Body.Thermal.CoreTempC >= ThermalState.WakeHeatInterruptC)
            {
                Record("woke up overheated and drenched in sweat", State.ElapsedSeconds);
                Open(new Idling(_current.HandCarryKg));
            }
        }
    }

    /// <summary>Time to the next line of the step grid: the grid is hung on
    /// the world's own advanced time, so frames cannot move it.</summary>
    private WorldSeconds TimeToNextStep()
        => StepLength - State.ElapsedSeconds.Remainder(StepLength);

    /// <summary>End an activity that has finished, and open the next.
    /// Returns whether anything changed, so the advance loop cannot spin.</summary>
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

    /// <summary>Open an activity: it becomes the current piece, and the
    /// rates are derived for it from the pace asked for, since no step has
    /// yet told the body's answer. The first step re-derives them
    /// exactly.</summary>
    private void Open(Activity Activity)
    {
        bool WasSleeping = _current.Sleeping;
        _current = Activity;
        _current.Open(this);
        // Re-scale any leftover unexecuted pending time when sleep dilation flips mid-Advance.
        if (WasSleeping && !_current.Sleeping && State.PendingSeconds > WorldSeconds.Zero)
        {
            WorldSeconds Undilated = WorldSeconds.Seconds(
                State.PendingSeconds.Seconds() / Fraction.Of(WorldClock.FactorSleepDilation));
            WorldSeconds Excess = State.PendingSeconds - Undilated;
            Clock.HourOfDay = Clock.HourOfDay.HoursLater(-Excess.ToHours());
            State.HourOfDay = Clock.HourOfDay;
            State.PendingSeconds = Undilated;
        }
        else if (!WasSleeping && _current.Sleeping && State.PendingSeconds > WorldSeconds.Zero)
        {
            WorldSeconds Dilated = WorldSeconds.Seconds(
                State.PendingSeconds.Seconds() * Fraction.Of(WorldClock.FactorSleepDilation));
            WorldSeconds Added = Dilated - State.PendingSeconds;
            Clock.HourOfDay = Clock.HourOfDay.HoursLater(Added.ToHours());
            State.HourOfDay = Clock.HourOfDay;
            State.PendingSeconds = Dilated;
        }
        _creditedSpeed = SpeedMps.Zero;
        _stretchUnderfoot = Route.Locate(State.PositionMeters, State.Direction).StretchIndex;
        LoadKg Pack = Activity is Locomotion Locomoting ? Locomoting.PackKg : LoadKg.Zero;
        string OpenSurf = Route.SurfaceAt(State.PositionMeters, State.Direction);
        GradePct OpenGrade = GradeUnderfoot();
        _refusalReason = CurrentRefusalReason(OpenSurf, OpenGrade);
        (SpeedMps OpenPace, PowerW OpenEffort) =
            Activity.Sleeping || (!Activity.Moves && Activity.HandCarryKg <= LoadKg.Zero)
            || !string.IsNullOrEmpty(_refusalReason)
                ? (SpeedMps.Zero, PowerW.Zero)
                : _body.EstimateLocomotion(Activity.AskedPaceMps, OpenGrade, Pack,
                    Activity.HandCarryKg, OpenSurf, AdvancedPhase);
        RefreshRates(OpenPace, OpenEffort, !Activity.Sleeping && Activity.HandCarryKg > LoadKg.Zero);
        Record($"begins: {_current.Describe()}");
    }

    /// <summary>Records the pace, effort, and carry state for the current piece
    /// so the body can answer its own next-threshold query.</summary>
    private void RefreshRates(SpeedMps PaceMps, PowerW EffortWatts, bool Carrying)
    {
        _ratePace = PaceMps;
        _rateEffort = EffortWatts;
        _rateCarrying = Carrying;
    }

    /// <summary>The grade underfoot at the advanced position, facing the way
    /// the survivor is travelling.</summary>
    private GradePct GradeUnderfoot()
        => Route.GradeFacing(State.PositionMeters, State.Direction);

    /// <summary>Files an event in the log, keeping it bounded. The stamp is
    /// the instant the step that produced the event began at, passed by the
    /// callers that need it; the default is the advanced instant.</summary>
    private void Record(string What, WorldSeconds? At = null)
    {
        _events.Add(new WorldEvent(At ?? State.ElapsedSeconds, What));
        while (_events.Count > EventLogLimit)
            _events.RemoveAt(0);
    }

    // --- reads

    /// <summary>Where the survivor is now: the advanced position projected
    /// through the pending time at the credited pace, held at the route
    /// and at the next event. A read never advances anything.</summary>
    public Meter PositionMeters
    {
        get
        {
            if (State.PendingSeconds <= WorldSeconds.Zero
                || _creditedSpeed <= SpeedMps.Zero || State.Direction == 0)
                return State.PositionMeters;
            // A read never projects past the piece's next event: the held
            // rates describe motion only up to there.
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

    /// <summary>The surface under the advanced position — the ground the body
    /// is being drained on.</summary>
    public string SurfaceName => Route.SurfaceAt(State.PositionMeters, State.Direction);

    /// <summary>How much route is left in the direction of travel.</summary>
    public Meter DistanceToRouteEndMeters => State.Direction < 0
        ? PositionMeters
        : Route.TotalMeters - PositionMeters;

    /// <summary>The phase of the day at the read instant: what the clock says
    /// now, including time not yet advanced.</summary>
    public HourOfDay HourOfDay => Clock.HourOfDay;

    /// <summary>How long until the next event, as the world solves it
    /// now.</summary>
    internal WorldSeconds NextEventInSeconds => TimeToNextEvent();

    /// <summary>Whether the survivor is standing at an end of the route: a
    /// travelling direction asks about the end it is heading for, a
    /// standing direction about either.</summary>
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

    /// <summary>The phase of the day at the advanced instant: the clock's phase
    /// now, less the time still pending. This is the phase an activity opens
    /// on, and the phase a step ends at.</summary>
    internal HourOfDay AdvancedPhase => PhaseAt(State.PendingSeconds);

    private HourOfDay PhaseAt(WorldSeconds PendingAfter)
        => Clock.HourOfDay.HoursLater(-PendingAfter.ToHours());
}
