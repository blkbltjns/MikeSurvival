using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>
/// Where the survivor is and what time it is: the world's own state, and the
/// whole of its persistence. Position is meters from the route's near end;
/// the odometer is the distance walked regardless of direction; the direction
/// is the way the current activity travels (+1 toward the far end, -1 back,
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
internal sealed class WorldState
{
    /// <summary>The phase of the day, [0, 24).</summary>
    public HourOfDay HourOfDay { get; set; } = HourOfDay.Hours(6.0);

    /// <summary>Monotonic advanced world time. The step grid hangs on this.</summary>
    public WorldSeconds ElapsedSeconds { get; set; } = WorldSeconds.Zero;

    /// <summary>Meters from the route's near end, at the last advanced instant.</summary>
    public Meter PositionMeters { get; set; } = Meter.Zero;

    /// <summary>Distance walked, either direction, since the world began.</summary>
    public Meter OdometerMeters { get; set; } = Meter.Zero;

    /// <summary>+1 toward the far end, -1 toward the near end, 0 standing.</summary>
    public int Direction { get; set; }

    /// <summary>World time received and not yet advanced; always under one step
    /// once the world has caught up.</summary>
    public WorldSeconds PendingSeconds { get; set; } = WorldSeconds.Zero;

    /// <summary>World-frozen persistence: the exact state values.</summary>
    public Dictionary<string, object> ToDictionary()
        => new()
        {
            ["HourOfDay"] = SaveCodec.Box(HourOfDay.Hours()),
            ["ElapsedSeconds"] = SaveCodec.Box(ElapsedSeconds.Seconds()),
            ["PositionMeters"] = SaveCodec.Box(PositionMeters.Meters()),
            ["OdometerMeters"] = SaveCodec.Box(OdometerMeters.Meters()),
            ["Direction"] = Direction,
            ["PendingSeconds"] = SaveCodec.Box(PendingSeconds.Seconds()),
        };

    /// <summary>Restore exactly what was saved — the world does not move
    /// while it is not being run.</summary>
    public static WorldState FromDictionary(Dictionary<string, object> d)
        => new()
        {
            HourOfDay = HourOfDay.Hours(SaveCodec.ReadFractionOrDefault(d, "HourOfDay", HourOfDay.Hours(6.0).Hours())),
            ElapsedSeconds = WorldSeconds.Seconds(SaveCodec.ReadFractionOrDefault(d, "ElapsedSeconds", Fraction.Zero)),
            PositionMeters = Meter.Meters(SaveCodec.ReadFractionOrDefault(d, "PositionMeters", Fraction.Zero)),
            OdometerMeters = Meter.Meters(SaveCodec.ReadFractionOrDefault(d, "OdometerMeters", Fraction.Zero)),
            Direction = SaveCodec.ReadInt32OrDefault(d, "Direction", 0),
            PendingSeconds = WorldSeconds.Seconds(SaveCodec.ReadFractionOrDefault(d, "PendingSeconds", Fraction.Zero)),
        };
}

/// <summary>
/// One thing that happened: <see cref="AtSeconds"/> is the settled step-end elapsed world time
/// (<see cref="WorldState.ElapsedSeconds"/>) when the event was recorded, and <see cref="What"/>
/// describes the event in plain words.
/// </summary>
public sealed record WorldEvent(WorldSeconds AtSeconds, string What);

/// <summary>
/// The 1D route world the survivor moves through: a route, a clock, the body, and
/// what the survivor is doing.
///
/// Time is advanced in fixed steps of <see cref="StepLengthSeconds"/>, never in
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
    /// <summary>Fixed grid step length into the body.</summary>
    public WorldSeconds StepLengthSeconds { get; }

    private readonly Body _body;
    private readonly Queue<Activity> _queue = new();
    private readonly WorldEventLog _eventLog = new();
    private readonly VitalThresholdTracker _vitalTracker;
    private readonly Func<WorldSeconds> _getElapsedSeconds;
    private readonly Func<WorldSeconds> _getPendingSeconds;
    private readonly Func<WorldSeconds> _timeToNextEvent;
    private readonly Func<bool> _landOnEvent;
    private readonly Action<WorldSeconds> _advanceOneStep;
    private readonly Func<WorldSeconds, bool> _tryAdvanceOneStep;
    private Activity _current;
    private WorldSeconds? _sleepEndsAt;
    private SpeedMps _creditedSpeedMps = SpeedMps.Zero;
    private SpeedMps _ratePaceMps = SpeedMps.Zero;
    private PowerW _rateEffortWatts = PowerW.Zero;
    private bool _rateCarrying;
    private string _refusalReason = "";
    private int _stretchUnderfoot;
    private bool _hasCachedNextEvent;
    private TimeToNextEventKey _cachedNextEventKey;
    private WorldSeconds _cachedNextEvent;
    private bool _hasCachedPosition;
    private PositionProjectionKey _cachedPositionKey;
    private Meter _cachedPositionMeters;

    private readonly record struct TimeToNextEventKey(
        WorldSeconds ElapsedSeconds,
        Meter PositionMeters,
        int Direction,
        HourOfDay SettledHourOfDay,
        Route Route,
        Activity Current,
        WorldSeconds? SleepEndsAt,
        SpeedMps RatePaceMps,
        PowerW RateEffortWatts,
        bool RateCarrying,
        LoadKg HandCarryKg,
        SpeedMps CreditedSpeedMps,
        string RefusalReason,
        EnvironmentState Environment,
        GlycogenPct GlycogenStorePct,
        MassG LiverGlycogenMassG,
        MassKg LeanMassKg,
        MassKg FatMassKg,
        MassKg BodyMassKg,
        MuscleDamagePct MuscleDamagePct,
        TempC CoreTempC,
        TempC SkinTempC,
        PowerW LastShiveringWatts,
        VolumeL TotalBodyWaterL,
        SoluteMmol TotalSodiumMmol,
        MassKg HydrationReferenceLeanMassKg,
        MassKg HydrationReferenceFatMassKg,
        Meter LastElevationAslMeters,
        ReserveTankPct ReserveLegsPct,
        ReserveTankPct ReserveArmsPct,
        ReserveTankPct ReserveBackPct,
        StrengthPct StrengthLegsPct,
        StrengthPct StrengthArmsPct,
        StrengthPct StrengthBackPct);

    private readonly record struct PositionProjectionKey(
        TimeToNextEventKey EventKey,
        WorldSeconds PendingSeconds);

    internal World(Route route, BodyState bodyState, WorldState state, WorldClock clock)
        : this(route, new Body(bodyState), state, clock, WorldSeconds.Seconds(60.0))
    {
    }

    /// <summary>A world stepping at the given length: the body is advanced in
    /// whole steps of it out of the pending time.</summary>
    internal World(Route route, BodyState bodyState, WorldState state,
        WorldClock clock, WorldSeconds stepLengthSeconds)
        : this(route, new Body(bodyState), state, clock, stepLengthSeconds)
    {
    }

    /// <summary>A world stepping the given body at the given length: the body is
    /// advanced in whole steps of it out of the pending time.</summary>
    internal World(Route route, Body body, WorldState state,
        WorldClock clock, WorldSeconds stepLengthSeconds)
    {
        if (route is null)
            throw new ArgumentNullException(nameof(route));
        if (body is null)
            throw new ArgumentNullException(nameof(body));
        if (state is null)
            throw new ArgumentNullException(nameof(state));
        if (clock is null)
            throw new ArgumentNullException(nameof(clock));
        if (stepLengthSeconds <= WorldSeconds.Zero)
            throw new ArgumentOutOfRangeException(nameof(stepLengthSeconds),
                "World step length must be strictly positive.");

        Route = route;
        State = state;
        Clock = clock;
        State.HourOfDay = Clock.HourOfDay;
        StepLengthSeconds = stepLengthSeconds;
        _body = body;
        _vitalTracker = new VitalThresholdTracker(_body.State);
        _getElapsedSeconds = () => State.ElapsedSeconds;
        _getPendingSeconds = () => State.PendingSeconds;
        _timeToNextEvent = TimeToNextEvent;
        _landOnEvent = LandOnEvent;
        _advanceOneStep = AdvanceStep;
        _tryAdvanceOneStep = TryAdvanceOneStep;
        _current = new Idling(LoadKg.Zero);
        _stretchUnderfoot = Route.Locate(State.PositionMeters, State.Direction).StretchIndex;
    }

    /// <summary>A world with its own fresh body, empty state, and a clock at 06:00.</summary>
    public World(Route route)
        : this(route, new Body(), new WorldState(),
            new WorldClock(HourOfDay.Hours(6.0)), WorldSeconds.Seconds(60.0))
    {
    }

    /// <summary>A world with its own fresh body, empty state, clock at 06:00, and custom step length.</summary>
    public World(Route route, WorldSeconds stepLengthSeconds)
        : this(route, new Body(), new WorldState(),
            new WorldClock(HourOfDay.Hours(6.0)), stepLengthSeconds)
    {
    }

    public Route Route { get; }

    internal WorldState State { get; }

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

    /// <summary>Whether hydration is maintained ambiently (true for non-survival
    /// scenarios) or strictly from drinking, food moisture, and metabolic
    /// water (false for survival mode).</summary>
    public bool AmbientHydration { get; set; } = true;

    /// <summary>Current ambient thermal conditions surrounding the survivor.</summary>
    public EnvironmentState Environment { get; set; } = EnvironmentState.TemperateDefault;

    /// <summary>What has happened, oldest first.</summary>
    public IReadOnlyList<WorldEvent> Events => _eventLog.Events;

    /// <summary>The last advanced step's read of the body, null before the
    /// world has advanced anything.</summary>
    public Snapshot? LastTick { get; private set; }

    /// <summary>The pace the last advanced step was credited, which is the pace
    /// the position read projects at.</summary>
    public SpeedMps CreditedSpeedMps => _creditedSpeedMps;

    // --- intent

    /// <summary>What the survivor decides to do, landing at this instant:
    /// the pending time is advanced at the old activity, the queue is
    /// cleared, and the new activity opens.</summary>
    public void SetIntent(Activity activity)
    {
        if (activity is null)
            throw new ArgumentNullException(nameof(activity));
        AdvancePendingTime();
        _queue.Clear();
        Open(activity);
    }

    /// <summary>Append an activity to the queue: it opens when the one
    /// running ends. The scripted and NPC path — the player replaces the
    /// queue instead.</summary>
    public void Enqueue(Activity activity)
    {
        if (activity is null)
            throw new ArgumentNullException(nameof(activity));
        _queue.Enqueue(activity);
    }

    // --- time

    /// <summary>Hand the world the real seconds a frame took. The clock
    /// dilates while the current activity is sleep; the time becomes pending,
    /// and the world advances whole steps out of it.</summary>
    public void Advance(Second realSeconds)
    {
        WorldHours elapsed = Clock.Advance(realSeconds, _current.Sleeping);
        State.HourOfDay = Clock.HourOfDay;
        State.PendingSeconds += elapsed.ToWorldSeconds();
        AdvanceStep();
    }

    /// <summary>Advance by whole steps out of the pending time, shortened
    /// only to land on an event.</summary>
    private void AdvanceStep()
        => WorldStepClock.AdvanceGridSteps(
            StepLengthSeconds, _getElapsedSeconds, _getPendingSeconds,
            _timeToNextEvent, _landOnEvent, _advanceOneStep);

    /// <summary>Advance the pending time up to now, splitting at any
    /// intermediate event (stretch boundary or activity end) before stepping
    /// the final sub-grid remainder so player intent lands accurately.</summary>
    private void AdvancePendingTime()
        => WorldStepClock.AdvancePendingTime(
            _getElapsedSeconds, _getPendingSeconds, _timeToNextEvent, _landOnEvent, _tryAdvanceOneStep);

    private bool TryAdvanceOneStep(WorldSeconds step)
    {
        AdvanceStep(step);
        return true;
    }

    /// <summary>One step, advanced at whatever the current activity asks for on
    /// the ground underfoot. A refused act drains standing; the body's caps
    /// decide the pace actually credited, and the position moves by it.</summary>
    private void AdvanceStep(WorldSeconds step)
    {
        WorldSeconds pendingAfter = State.PendingSeconds - step;
        HourOfDay hourOfDay = HourOfDayAt(pendingAfter);
        WorldHours hours = step.ToHours();
        string surface = Route.SurfaceAt(State.PositionMeters, State.Direction);
        GradePct gradePct = Route.GradeFacingPct(State.PositionMeters, State.Direction);
        LoadKg packKg = _current.PackKg;

        PerformResult result = WorldActivityExecutor.PerformOrStand(
            _body, _current.Sleeping, _current.Moves, _current.AskedPaceMps,
            _current.HandCarryKg, packKg, gradePct, Context(surface, hourOfDay), hours,
            out _refusalReason);

        Snapshot snap = result.Tick!;
        _creditedSpeedMps = snap.SpeedMps;

        Meter oldPosition = State.PositionMeters;
        Meter travel = snap.SpeedMps * step;
        Meter moved = State.Direction < 0 ? -travel
            : State.Direction > 0 ? travel : Meter.Zero;
        Meter position = (oldPosition + moved).LimitTo(Meter.Zero, Route.TotalMeters);
        State.PositionMeters = position;
        State.OdometerMeters += (position - oldPosition).Abs();
        State.ElapsedSeconds += step;
        // Deduct step from PendingSeconds BEFORE NoteThresholds so any thermal wake-interrupt
        // inside NoteThresholds undilates ONLY the truly unexecuted post-wake pending seconds.
        State.PendingSeconds = pendingAfter > WorldSeconds.Zero
            ? pendingAfter : WorldSeconds.Zero;
        LastTick = snap;

        bool carryingThisStep = !_current.Sleeping
            && string.IsNullOrEmpty(_refusalReason)
            && _current.HandCarryKg > LoadKg.Zero;
        RefreshRates(snap.SpeedMps, snap.EffortWatts, carryingThisStep);

        // Threshold crossings land at the settled step-end instant.
        NoteThresholds(State.ElapsedSeconds);

        (int index, _) = Route.Locate(State.PositionMeters, State.Direction);
        if (index != _stretchUnderfoot)
        {
            _stretchUnderfoot = index;
            Stretch now = Route.StretchAt(State.PositionMeters, State.Direction);
            GradePct facingPct = State.Direction != 0
                ? Route.GradeFacingPct(State.PositionMeters, State.Direction)
                : now.GradePct;
            Record(FormattableString.Invariant(
                $"the ground becomes {now.SurfaceName} at {facingPct.Percent():+0.#;-0.#;0}%"));
            // Re-derive refusal, capped speed, and effort for the new stretch via the body's
            // own cap solver so exhausted/refused survivors never rubber-band forward.
            WorldActivityExecutor.EstimateOpenRates(
                _body, _current.Sleeping, _current.Moves, _current.AskedPaceMps,
                _current.HandCarryKg, _current.PackKg, facingPct, now.SurfaceName, hourOfDay,
                Environment, terrainOverride: null, maxSpeedOverride: null,
                overrideTerrainIncludesLoadSinkage: false,
                out _refusalReason, out SpeedMps cappedPaceMps, out PowerW cappedEffortWatts, out bool carrying);
            _creditedSpeedMps = cappedPaceMps;
            RefreshRates(cappedPaceMps, cappedEffortWatts, carrying);
        }
    }

    private SimContext Context(string surfaceName, HourOfDay hourOfDay) => new()
    {
        FoodFraction = FoodFraction,
        AmbientHydration = AmbientHydration,
        Environment = Environment,
        SurfaceName = surfaceName,
        Sleeping = _current.Sleeping,
        HourOfDay = hourOfDay,
    };

    // --- events

    /// <summary>The time to the next event at the current pace: the stretch
    /// edge ahead, an activity end, or a body threshold turning over.</summary>
    private WorldSeconds TimeToNextEvent()
    {
        TimeToNextEventKey key = CaptureTimeToNextEventKey();
        return TimeToNextEventCore(in key);
    }

    private WorldSeconds TimeToNextEventCore(in TimeToNextEventKey key)
    {
        if (_hasCachedNextEvent && _cachedNextEventKey == key)
            return _cachedNextEvent;

        if (_current is RestingUntil resting && resting.Finished(this))
        {
            _cachedNextEventKey = key;
            _cachedNextEvent = WorldSeconds.Zero;
            _hasCachedNextEvent = true;
            return WorldSeconds.Zero;
        }

        WorldSeconds smallest = WorldSeconds.PositiveInfinity;
        SpeedMps edgeSpeed = _creditedSpeedMps > _ratePaceMps ? _creditedSpeedMps : _ratePaceMps;
        // If previously refused for force, check whether recovery cleared the refusal
        // before predicting stretch edges — avoiding both spin-loop stalls while refused
        // and stretch-boundary overshoots on the first recovered step.
        if (edgeSpeed <= SpeedMps.Zero && _current.Moves && !string.IsNullOrEmpty(_refusalReason))
        {
            string surf = Route.SurfaceAt(State.PositionMeters, State.Direction);
            GradePct gradePct = GradeUnderfoot();
            LoadKg packKg = _current.PackKg;
            if (string.IsNullOrEmpty(WorldActivityExecutor.CurrentRefusalReason(
                _body, _current.Sleeping, _current.Moves, _current.AskedPaceMps,
                _current.HandCarryKg, packKg, gradePct)))
            {
                edgeSpeed = _body.EstimateLocomotion(_current.AskedPaceMps, gradePct, packKg,
                    _current.HandCarryKg, surf, SettledHourOfDay, environment: Environment).CappedPaceMps;
            }
        }
        if (_current.Moves && State.Direction != 0 && edgeSpeed > SpeedMps.Zero)
        {
            WorldSeconds toEdge = Route.DistanceToStretchEdgeMeters(
                State.PositionMeters, State.Direction) / edgeSpeed;
            smallest = toEdge;
        }
        if (_sleepEndsAt is { } endsAt)
        {
            WorldSeconds toEnd = endsAt - State.ElapsedSeconds;
            smallest = WorldSeconds.Min(smallest, toEnd);
        }

        WorldSeconds toBody = _body.NextThresholdInSeconds(
            _rateEffortWatts,
            _rateCarrying,
            SettledHourOfDay,
            _current.HandCarryKg,
            Environment.ElevationAslMeters,
            _body.State.Thermal.LastShiveringWatts);
        WorldSeconds result = WorldSeconds.Min(smallest, toBody);
        _cachedNextEventKey = key;
        _cachedNextEvent = result;
        _hasCachedNextEvent = true;
        return result;
    }

    private TimeToNextEventKey CaptureTimeToNextEventKey()
    {
        BodyState s = _body.State;
        return new TimeToNextEventKey(
            State.ElapsedSeconds,
            State.PositionMeters,
            State.Direction,
            SettledHourOfDay,
            Route,
            _current,
            _sleepEndsAt,
            _ratePaceMps,
            _rateEffortWatts,
            _rateCarrying,
            _current.HandCarryKg,
            _creditedSpeedMps,
            _refusalReason,
            Environment,
            s.GlycogenStorePct,
            s.Nutrition.LiverGlycogenMassG,
            s.Nutrition.LeanMassKg,
            s.Nutrition.FatMassKg,
            s.BodyMassKg,
            s.MuscleDamagePct,
            s.Thermal.CoreTempC,
            s.Thermal.SkinTempC,
            s.Thermal.LastShiveringWatts,
            s.Hydration.TotalBodyWaterL,
            s.Hydration.TotalSodiumMmol,
            s.Hydration.ReferenceLeanMassKg,
            s.Hydration.ReferenceFatMassKg,
            s.LastElevationAslMeters,
            s.Legs.ReservePct,
            s.Arms.ReservePct,
            s.Back.ReservePct,
            s.Legs.StrengthPct,
            s.Arms.StrengthPct,
            s.Back.StrengthPct);
    }

    /// <summary>Records vital threshold crossings and thermal wake-interrupts stamped at the
    /// settled step-end elapsed time (<paramref name="atSeconds"/>).</summary>
    private void NoteThresholds(WorldSeconds atSeconds)
    {
        if (_vitalTracker.CheckAndRecord(_body.State, _current.Sleeping, atSeconds, _eventLog) is not null)
        {
            _queue.Clear();
            Open(new Idling(LoadKg.Zero));
        }
    }

    /// <summary>End an activity that has finished, and open the next.
    /// Returns whether anything changed, so the advance loop cannot spin.</summary>
    private bool LandOnEvent()
    {
        bool finished = _current is SleepingUntil
            ? _sleepEndsAt is { } endsAt && State.ElapsedSeconds >= endsAt
            : _current.Finished(this);
        if (!finished)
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
    private void Open(Activity activity)
    {
        bool wasSleeping = _current.Sleeping;
        _current = activity;
        _current.Open(this);
        // Re-scale any leftover unexecuted pending time when sleep dilation flips mid-Advance.
        State.PendingSeconds = WorldStepClock.RescalePendingOnSleepChange(
            Clock, State.PendingSeconds, wasSleeping, _current.Sleeping, out HourOfDay syncedHour);
        State.HourOfDay = syncedHour;

        if (_current is SleepingUntil sleep)
        {
            HourOfDay nowPhase = SettledHourOfDay;
            WorldHours hours = sleep.WakeHour - nowPhase;
            if (sleep.WakeHour <= nowPhase)
                hours += WorldHours.Hours(24.0);
            _sleepEndsAt = State.ElapsedSeconds + hours.ToWorldSeconds();
        }
        else
        {
            _sleepEndsAt = null;
        }

        _stretchUnderfoot = Route.Locate(State.PositionMeters, State.Direction).StretchIndex;
        string openSurf = Route.SurfaceAt(State.PositionMeters, State.Direction);
        GradePct openGradePct = GradeUnderfoot();
        WorldActivityExecutor.EstimateOpenRates(
            _body, activity.Sleeping, activity.Moves, activity.AskedPaceMps,
            activity.HandCarryKg, activity.PackKg, openGradePct, openSurf, SettledHourOfDay,
            Environment, terrainOverride: null, maxSpeedOverride: null,
            overrideTerrainIncludesLoadSinkage: false,
            out _refusalReason, out SpeedMps openPaceMps, out PowerW openEffortWatts, out bool openCarrying);
        _creditedSpeedMps = openPaceMps;
        RefreshRates(openPaceMps, openEffortWatts, openCarrying);
        Record($"begins: {_current.Describe()}");
    }

    /// <summary>Records the pace, effort, and carry state for the current piece
    /// so the body can answer its own next-threshold query.</summary>
    private void RefreshRates(SpeedMps paceMps, PowerW effortWatts, bool carrying)
    {
        _ratePaceMps = paceMps;
        _rateEffortWatts = effortWatts;
        _rateCarrying = carrying;
    }

    /// <summary>The grade underfoot at the advanced position, facing the way
    /// the survivor is travelling.</summary>
    private GradePct GradeUnderfoot()
        => Route.GradeFacingPct(State.PositionMeters, State.Direction);

    /// <summary>Files an event in the bounded log stamped at the settled step-end elapsed time.</summary>
    private void Record(string what)
        => _eventLog.Record(State.ElapsedSeconds, what);

    // --- reads

    /// <summary>Where the survivor is now: the advanced position projected
    /// through the pending time at the credited pace, held at the route
    /// and at the next event. A read never advances anything.</summary>
    public Meter PositionMeters
    {
        get
        {
            if (State.PendingSeconds <= WorldSeconds.Zero
                || _creditedSpeedMps <= SpeedMps.Zero || State.Direction == 0)
                return State.PositionMeters;
            TimeToNextEventKey eventKey = CaptureTimeToNextEventKey();
            var posKey = new PositionProjectionKey(eventKey, State.PendingSeconds);
            if (_hasCachedPosition && _cachedPositionKey == posKey)
                return _cachedPositionMeters;
            // A read never projects past the piece's next event: the held
            // rates describe motion only up to there.
            WorldSeconds toEvent = TimeToNextEventCore(in eventKey);
            WorldSeconds bounded = toEvent < State.PendingSeconds
                ? toEvent : State.PendingSeconds;
            Meter travel = _creditedSpeedMps * bounded;
            Meter result = (State.PositionMeters
                + (State.Direction < 0 ? -travel : travel)).LimitTo(Meter.Zero, Route.TotalMeters);
            _cachedPositionKey = posKey;
            _cachedPositionMeters = result;
            _hasCachedPosition = true;
            return result;
        }
    }

    /// <summary>The height of the ground under the read position.</summary>
    public Meter ElevationMeters => Route.ElevationAtMeters(PositionMeters);

    /// <summary>The surface under the advanced position — the ground the body
    /// is being drained on.</summary>
    public string SurfaceName => Route.SurfaceAt(State.PositionMeters, State.Direction);

    /// <summary>How much route is left in the direction of travel. When stationary
    /// (<see cref="WorldState.Direction"/> == 0), defaults to the forward distance
    /// remaining toward the far end of the route.</summary>
    public Meter DistanceToRouteEndMeters => State.Direction < 0
        ? PositionMeters
        : Route.TotalMeters - PositionMeters;

    /// <summary>The phase of the day at the read instant: what the clock says
    /// now, including time not yet advanced.</summary>
    public HourOfDay HourOfDay => Clock.HourOfDay;

    /// <summary>Whether the survivor is standing at an end of the route: a
    /// travelling direction asks about the end it is heading for, a
    /// standing direction about either.</summary>
    public bool AtRouteEnd
    {
        get
        {
            bool atFar = State.PositionMeters >= Route.TotalMeters;
            bool atNear = State.PositionMeters <= Meter.Zero;
            if (State.Direction > 0)
                return atFar;
            if (State.Direction < 0)
                return atNear;
            return atFar || atNear;
        }
    }

    /// <summary>The hour of day at the settled (advanced) instant: the clock's hour
    /// now, less the time still pending. This is the hour an activity opens on and
    /// the hour a step ends at.</summary>
    internal HourOfDay SettledHourOfDay => HourOfDayAt(State.PendingSeconds);

    private HourOfDay HourOfDayAt(WorldSeconds pendingAfterSeconds)
        => WorldStepClock.HourOfDayAt(Clock, pendingAfterSeconds);
}
