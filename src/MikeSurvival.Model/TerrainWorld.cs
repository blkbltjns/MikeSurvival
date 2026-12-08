using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>What the survivor is currently doing in the 3D terrain world.</summary>
public enum TerrainActivityKind
{
    Idling,
    Moving,
    Sleeping,
    Resting,
}

/// <summary>
/// Persisted state of the 3D terrain world: clock phase, monotonic elapsed time,
/// horizontal position (X, Z), facing yaw in radians (0 = north / -Z), total
/// walked odometer distance, and unstepped pending seconds.
/// </summary>
public sealed class TerrainWorldState
{
    /// <summary>Phase of the day, [0, 24).</summary>
    public HourOfDay HourOfDay { get; set; } = HourOfDay.Hours(7.5);

    /// <summary>Monotonic advanced world time. The step grid hangs on this.</summary>
    public WorldSeconds ElapsedSeconds { get; set; } = WorldSeconds.Zero;

    /// <summary>East-west horizontal position in metres.</summary>
    public Meter PositionXMeters { get; set; } = Meter.Zero;

    /// <summary>North-south horizontal position in metres (-Z is north).</summary>
    public Meter PositionZMeters { get; set; } = Meter.Zero;

    /// <summary>Facing yaw in radians (0 = -Z north, positive = counter-clockwise left).</summary>
    public Fraction HeadingRadians { get; set; } = Fraction.Zero;

    /// <summary>Total 3D ground distance walked since the world began.</summary>
    public Meter OdometerMeters { get; set; } = Meter.Zero;

    /// <summary>World time received and not yet stepped.</summary>
    public WorldSeconds PendingSeconds { get; set; } = WorldSeconds.Zero;

    public TerrainWorldState Clone() => new()
    {
        HourOfDay = HourOfDay,
        ElapsedSeconds = ElapsedSeconds,
        PositionXMeters = PositionXMeters,
        PositionZMeters = PositionZMeters,
        HeadingRadians = HeadingRadians,
        OdometerMeters = OdometerMeters,
        PendingSeconds = PendingSeconds,
    };

    public Dictionary<string, object> ToDictionary() => new()
    {
        ["HourOfDay"] = HourOfDay.Hours(),
        ["ElapsedSeconds"] = ElapsedSeconds.Seconds(),
        ["PositionXMeters"] = PositionXMeters.Meters(),
        ["PositionZMeters"] = PositionZMeters.Meters(),
        ["HeadingRadians"] = HeadingRadians,
        ["OdometerMeters"] = OdometerMeters.Meters(),
        ["PendingSeconds"] = PendingSeconds.Seconds(),
    };

    public static TerrainWorldState FromDictionary(Dictionary<string, object> d) => new()
    {
        HourOfDay = HourOfDay.Hours(Number(d["HourOfDay"])),
        ElapsedSeconds = WorldSeconds.Seconds(Number(d["ElapsedSeconds"])),
        PositionXMeters = Meter.Meters(Number(d["PositionXMeters"])),
        PositionZMeters = Meter.Meters(Number(d["PositionZMeters"])),
        HeadingRadians = Number(d["HeadingRadians"]),
        OdometerMeters = Meter.Meters(Number(d["OdometerMeters"])),
        PendingSeconds = WorldSeconds.Seconds(Number(d["PendingSeconds"])),
    };

    private static Fraction Number(object saved) => saved is Fraction f
        ? f
        : Fraction.Of(Convert.ToDouble(saved));
}

/// <summary>
/// Free-movement 3D terrain world stepping the same physiological <see cref="Body"/>
/// on a fixed monotonic step grid over a <see cref="TerrainField"/>. Between steps,
/// horizontal position and odometer project smoothly through pending time at the
/// last credited speed while body reserves stay strictly on the step grid.
/// </summary>
public sealed class TerrainWorld
{
    private const int EventLogLimit = 400;

    public TerrainField Terrain { get; }
    public TerrainWorldState State { get; }
    public WorldClock Clock { get; }
    public WorldSeconds StepLength { get; }
    public WorldChunkStore Chunks { get; } = new();
    public Body Body => _body;

    public FoodFraction FoodFraction { get; set; } = FoodFraction.Fraction(0.0);
    public bool AmbientHydration { get; set; } = false;
    public EnvironmentState Environment { get; set; } = EnvironmentState.TemperateDefault;

    public IReadOnlyList<WorldEvent> Events => _events;
    public Snapshot? LastTick { get; private set; }
    public SpeedMps CreditedSpeedMps => _creditedSpeed;
    public SpeedMps AskedPaceMps => _askedPaceMps;
    public LoadKg HandCarryKg => _handCarryKg;
    public LoadKg PackKg => _packKg;
    public TerrainActivityKind ActivityKind => _activityKind;
    public bool IsSleeping => _activityKind == TerrainActivityKind.Sleeping;
    public bool IsResting => _activityKind == TerrainActivityKind.Resting;
    public bool Moves => _activityKind == TerrainActivityKind.Moving;
    public string RefusalReason => _refusalReason;

    private readonly Body _body;
    private readonly List<WorldEvent> _events = new();

    private TerrainActivityKind _activityKind = TerrainActivityKind.Idling;
    private SpeedMps _askedPaceMps = SpeedMps.Zero;
    private SpeedMps _creditedSpeed = SpeedMps.Zero;
    private Fraction _moveDirX = Fraction.Zero;
    private Fraction _moveDirZ = Fraction.Zero;
    private LoadKg _handCarryKg = LoadKg.Zero;
    private LoadKg _packKg = LoadKg.Zero;
    private HourOfDay _wakeHour = HourOfDay.Hours(6.0);
    private WorldSeconds? _sleepEndsAt;
    private GroupKind _restGroup = GroupKind.Legs;
    private ReserveTankPct _restTargetPct = ReserveTankPct.Pct(60.0);

    private SpeedMps _ratePace = SpeedMps.Zero;
    private PowerW _rateEffort = PowerW.Zero;
    private bool _rateCarrying;
    private string _refusalReason = "";
    private string _lastSurface = "";
    private GradePct _lastStepGrade = GradePct.Pct(0.0);

    private bool _wasOutOfFuel;
    private readonly bool[] _wasExhausted = new bool[3];
    private bool _wasHypothermic;
    private bool _wasOverheated;
    private bool _wasDehydrated;
    private bool _wasHyponatremic;
    private bool _wasHypernatremic;

    public TerrainWorld(TerrainField Terrain)
        : this(Terrain, new BodyState(), new TerrainWorldState(),
            new WorldClock(HourOfDay.Hours(7.5)), WorldSeconds.Seconds(0.25))
    {
    }

    public TerrainWorld(TerrainField Terrain, WorldSeconds StepLength)
        : this(Terrain, new BodyState(), new TerrainWorldState(),
            new WorldClock(HourOfDay.Hours(7.5)), StepLength)
    {
    }

    public TerrainWorld(TerrainField Terrain, BodyState BodyState,
        TerrainWorldState State, WorldClock Clock, WorldSeconds StepLength)
    {
        if (StepLength <= WorldSeconds.Zero)
            throw new ArgumentOutOfRangeException(nameof(StepLength),
                "World step length must be strictly positive.");
        this.Terrain = Terrain;
        this.State = State;
        this.Clock = Clock;
        this.StepLength = StepLength;
        _body = new Body(BodyState);
        _lastSurface = Terrain.SurfaceAt(State.PositionXMeters, State.PositionZMeters);

        _wasOutOfFuel = BodyState.IsOutOfFuel;
        foreach (MuscleGroup group in BodyState.Groups)
            _wasExhausted[(int)group.Kind] = group.Exhausted;
        _wasHypothermic = BodyState.Thermal.CoreTempC <= ThermalState.MildHypothermiaC;
        _wasOverheated = BodyState.Thermal.CoreTempC >= TempC.C(38.5);
        _wasDehydrated = BodyState.Hydration.DehydrationPct >= Fraction.Of(3.0);
        _wasHyponatremic = BodyState.Hydration.PlasmaSodiumMmolL <= ConcentrationMmolL.MmolL(132.0);
        _wasHypernatremic = BodyState.Hydration.PlasmaSodiumMmolL >= ConcentrationMmolL.MmolL(150.0);
    }

    // --- intents

    /// <summary>Updates the survivor's facing yaw in radians without disturbing the step grid.</summary>
    public void SetHeading(Fraction HeadingRadians)
    {
        State.HeadingRadians = HeadingRadians;
    }

    /// <summary>Sets movement intent along horizontal direction (DirX, DirZ) at AskedPaceMps.
    /// Continuous steering while already moving updates the travel vector in place without
    /// breaking the fixed step grid; mode or load transitions commit pending time first.</summary>
    public void SetMovement(SpeedMps AskedPaceMps, Fraction DirX, Fraction DirZ,
        LoadKg HandCarryKg, LoadKg PackKg)
    {
        Fraction len = (DirX * DirX + DirZ * DirZ).Sqrt();
        if (len < Fraction.Of(1e-6) || AskedPaceMps <= SpeedMps.Zero)
        {
            SetIdle(HandCarryKg, PackKg);
            return;
        }
        Fraction nx = DirX / len;
        Fraction nz = DirZ / len;

        bool modeChanged = _activityKind != TerrainActivityKind.Moving;
        bool loadOrPaceChanged = _askedPaceMps != AskedPaceMps
            || _handCarryKg != HandCarryKg || _packKg != PackKg;

        if (modeChanged || loadOrPaceChanged)
        {
            AdvancePendingTime();
            bool wasSleeping = IsSleeping;
            _activityKind = TerrainActivityKind.Moving;
            _askedPaceMps = AskedPaceMps;
            _handCarryKg = HandCarryKg;
            _packKg = PackKg;
            _moveDirX = nx;
            _moveDirZ = nz;
            _sleepEndsAt = null;
            RescalePendingOnSleepFlip(wasSleeping, nowSleeping: false);
            RefreshOpenEstimate();
            if (modeChanged)
                Record($"begins: {DescribeActivity()}");
        }
        else
        {
            _moveDirX = nx;
            _moveDirZ = nz;
        }
    }

    /// <summary>Stops horizontal movement and holds whatever is in the hands.</summary>
    public void SetIdle(LoadKg HandCarryKg, LoadKg PackKg)
    {
        bool modeChanged = _activityKind != TerrainActivityKind.Idling;
        bool loadChanged = _handCarryKg != HandCarryKg || _packKg != PackKg;
        if (!modeChanged && !loadChanged) return;

        AdvancePendingTime();
        bool wasSleeping = IsSleeping;
        _activityKind = TerrainActivityKind.Idling;
        _askedPaceMps = SpeedMps.Zero;
        _moveDirX = Fraction.Zero;
        _moveDirZ = Fraction.Zero;
        _handCarryKg = HandCarryKg;
        _packKg = PackKg;
        _sleepEndsAt = null;
        RescalePendingOnSleepFlip(wasSleeping, nowSleeping: false);
        RefreshOpenEstimate();
        if (modeChanged)
            Record($"begins: {DescribeActivity()}");
    }

    /// <summary>Opens a sleep activity ending at WakeHour (with ×20 clock dilation and thermal wake interrupts).</summary>
    public void SleepUntil(HourOfDay WakeHour, LoadKg HandCarryKg, LoadKg PackKg)
    {
        AdvancePendingTime();
        bool wasSleeping = IsSleeping;
        _activityKind = TerrainActivityKind.Sleeping;
        _askedPaceMps = SpeedMps.Zero;
        _moveDirX = Fraction.Zero;
        _moveDirZ = Fraction.Zero;
        _handCarryKg = HandCarryKg;
        _packKg = PackKg;
        _wakeHour = WakeHour;

        WorldHours hours = WakeHour - AdvancedPhase;
        if (WakeHour <= AdvancedPhase)
            hours = hours + WorldHours.Hours(24.0);
        _sleepEndsAt = State.ElapsedSeconds + hours.ToWorldSeconds();
        RescalePendingOnSleepFlip(wasSleeping, nowSleeping: true);
        RefreshOpenEstimate();
        Record($"begins: {DescribeActivity()}");
    }

    /// <summary>Rests awake until the specified muscle group's reserve reaches TargetPct.</summary>
    public void RestUntil(GroupKind Group, ReserveTankPct TargetPct, LoadKg PackKg)
    {
        AdvancePendingTime();
        bool wasSleeping = IsSleeping;
        _activityKind = TerrainActivityKind.Resting;
        _askedPaceMps = SpeedMps.Zero;
        _moveDirX = Fraction.Zero;
        _moveDirZ = Fraction.Zero;
        _handCarryKg = LoadKg.Zero;
        _packKg = PackKg;
        _restGroup = Group;
        _restTargetPct = TargetPct;
        _sleepEndsAt = null;
        RescalePendingOnSleepFlip(wasSleeping, nowSleeping: false);
        RefreshOpenEstimate();
        Record($"begins: {DescribeActivity()}");
    }

    /// <summary>Describes the current activity in plain words for the HUD and session log.</summary>
    public string DescribeActivity()
    {
        return _activityKind switch
        {
            TerrainActivityKind.Sleeping => $"asleep until {_wakeHour.Hours():00}:00",
            TerrainActivityKind.Resting =>
                $"resting until the {_restGroup.ToString().ToLowerInvariant()} tank is back to {_restTargetPct.Percent():0}%",
            TerrainActivityKind.Moving when _askedPaceMps > SpeedMps.Zero =>
                $"walking at {_askedPaceMps.Kmh():0.0} km/h"
                + (_packKg > LoadKg.Zero ? $" with a {_packKg.Kg():0.#} kg pack" : "")
                + (_handCarryKg > LoadKg.Zero ? $" carrying {_handCarryKg.Kg():0.#} kg" : ""),
            _ => _handCarryKg > LoadKg.Zero
                ? $"standing, holding {_handCarryKg.Kg():0.#} kg"
                : "standing",
        };
    }

    // --- time

    /// <summary>Advances world time by RealSeconds (dilated ×20 while sleeping),
    /// stepping the body in whole grid steps of <see cref="StepLength"/>.</summary>
    public void Advance(Second RealSeconds)
    {
        WorldHours elapsed = Clock.Advance(RealSeconds, IsSleeping);
        State.HourOfDay = Clock.HourOfDay;
        State.PendingSeconds += elapsed.ToWorldSeconds();
        AdvanceGridSteps();
    }

    private void AdvanceGridSteps()
    {
        WorldSeconds minStep = WorldSeconds.Seconds(1e-4);
        for (int pass = 0; pass < 100000; pass++)
        {
            WorldSeconds toEvent = TimeToNextEvent();
            if (toEvent <= WorldSeconds.Zero)
            {
                if (CheckActivityFinished())
                    continue;
                toEvent = minStep;
            }

            WorldSeconds toGrid = StepLength - State.ElapsedSeconds.Remainder(StepLength);
            WorldSeconds want = toGrid < toEvent ? toGrid : toEvent;
            if (want < minStep)
                want = State.PendingSeconds < minStep ? State.PendingSeconds : minStep;
            if (want <= WorldSeconds.Zero || State.PendingSeconds < want)
                break;

            ExecuteStep(want);
            CheckActivityFinished();
        }
    }

    private void AdvancePendingTime()
    {
        WorldSeconds minStep = WorldSeconds.Seconds(1e-4);
        for (int pass = 0; pass < 1000 && State.PendingSeconds > WorldSeconds.Zero; pass++)
        {
            WorldSeconds toEvent = TimeToNextEvent();
            if (toEvent <= WorldSeconds.Zero)
            {
                if (CheckActivityFinished())
                    continue;
                toEvent = minStep;
            }
            WorldSeconds want = toEvent < State.PendingSeconds ? toEvent : State.PendingSeconds;
            if (want <= WorldSeconds.Zero)
                break;
            ExecuteStep(want);
            CheckActivityFinished();
        }
    }

    private void ExecuteStep(WorldSeconds step)
    {
        WorldSeconds pendingAfter = State.PendingSeconds - step;
        HourOfDay phase = PhaseAt(pendingAfter);
        WorldHours hours = step.ToHours();

        string surface = Terrain.SurfaceAt(State.PositionXMeters, State.PositionZMeters);
        GradePct grade = Moves
            ? Terrain.GradeAlong(State.PositionXMeters, State.PositionZMeters, _moveDirX, _moveDirZ)
            : GradePct.Pct(0.0);
        _lastStepGrade = grade;

        PerformResult result = PerformAct(surface, phase, grade, hours);
        if (result.Performed)
        {
            _refusalReason = "";
        }
        else
        {
            _refusalReason = result.RefusalReason;
            result = _body.Perform(new Stand(), Context(surface, phase), hours);
        }

        Snapshot snap = result.Tick!;
        _creditedSpeed = snap.SpeedMps;

        if (Moves && snap.SpeedMps > SpeedMps.Zero)
        {
            Meter pathDist = snap.SpeedMps * step;
            Fraction slopeFrac = grade.Fraction();
            Meter horizDist = Meter.Meters(
                pathDist.Meters() / (Fraction.One + slopeFrac * slopeFrac).Sqrt());

            Meter oldX = State.PositionXMeters;
            Meter oldZ = State.PositionZMeters;
            Meter oldY = Terrain.ElevationAt(oldX, oldZ);

            Meter nextX = oldX + horizDist * _moveDirX;
            Meter nextZ = oldZ + horizDist * _moveDirZ;

            Meter newY = Terrain.ElevationAt(nextX, nextZ);
            Fraction dxM = (nextX - oldX).Meters();
            Fraction dyM = (newY - oldY).Meters();
            Fraction dzM = (nextZ - oldZ).Meters();
            Meter moved3D = Meter.Meters((dxM * dxM + dyM * dyM + dzM * dzM).Sqrt());

            State.PositionXMeters = nextX;
            State.PositionZMeters = nextZ;
            State.OdometerMeters += moved3D;
        }

        State.ElapsedSeconds += step;
        State.PendingSeconds = pendingAfter > WorldSeconds.Zero ? pendingAfter : WorldSeconds.Zero;
        LastTick = snap;

        RefreshRates(snap.SpeedMps, snap.EffortWatts, !IsSleeping && _handCarryKg > LoadKg.Zero);
        NoteThresholds(State.ElapsedSeconds);

        string newSurface = Terrain.SurfaceAt(State.PositionXMeters, State.PositionZMeters);
        if (!string.Equals(newSurface, _lastSurface, StringComparison.Ordinal))
        {
            _lastSurface = newSurface;
            GradePct facing = Moves
                ? Terrain.GradeAlong(State.PositionXMeters, State.PositionZMeters, _moveDirX, _moveDirZ)
                : GradePct.Pct(0.0);
            Record($"the ground becomes {newSurface} at {facing.Percent():+0.#;-0.#;0}%");
        }
    }

    private PerformResult PerformAct(string surface, HourOfDay phase, GradePct grade, WorldHours hours)
    {
        SimContext ctx = Context(surface, phase);
        bool carrying = !IsSleeping && _handCarryKg > LoadKg.Zero;
        bool moving = !IsSleeping && Moves && _askedPaceMps > SpeedMps.Zero;
        if (moving)
            return carrying
                ? _body.Perform(new HandCarry(_askedPaceMps, grade, _handCarryKg, _packKg), ctx, hours)
                : _packKg >= Energy.LoadedMarchThresholdKg
                    ? _body.Perform(new March(_askedPaceMps, grade, _packKg), ctx, hours)
                    : _body.Perform(new Walk(_askedPaceMps, grade, _packKg), ctx, hours);
        return carrying
            ? _body.Perform(new HandCarry(SpeedMps.Zero, grade, _handCarryKg, _packKg), ctx, hours)
            : _body.Perform(new Stand(), ctx, hours);
    }

    private SimContext Context(string surface, HourOfDay phase) => new()
    {
        FoodFraction = FoodFraction,
        AmbientHydration = AmbientHydration,
        Environment = Environment,
        SurfaceName = surface,
        Sleeping = IsSleeping,
        HourOfDay = phase,
    };

    private WorldSeconds TimeToNextEvent()
    {
        WorldSeconds smallest = WorldSeconds.Seconds(double.PositiveInfinity);
        if (_sleepEndsAt is { } endsAt)
            smallest = WorldSeconds.Min(smallest, endsAt - State.ElapsedSeconds);

        WorldSeconds toBody = _body.NextThresholdInSeconds(
            _ratePace, _rateEffort, _rateCarrying, AdvancedPhase, _handCarryKg);
        return WorldSeconds.Min(smallest, toBody);
    }

    private bool CheckActivityFinished()
    {
        bool finished = _activityKind switch
        {
            TerrainActivityKind.Sleeping => _sleepEndsAt is { } at && State.ElapsedSeconds >= at,
            TerrainActivityKind.Resting => _body.State.ReservePctOf(_restGroup) >= _restTargetPct,
            _ => false,
        };
        if (!finished) return false;

        Record($"{DescribeActivity()} is over");
        bool wasSleeping = IsSleeping;
        _activityKind = TerrainActivityKind.Idling;
        _askedPaceMps = SpeedMps.Zero;
        _moveDirX = Fraction.Zero;
        _moveDirZ = Fraction.Zero;
        _sleepEndsAt = null;
        RescalePendingOnSleepFlip(wasSleeping, nowSleeping: false);
        RefreshOpenEstimate();
        return true;
    }

    private void NoteThresholds(WorldSeconds at)
    {
        BodyState body = _body.State;
        bool outOfFuel = body.IsOutOfFuel;
        if (outOfFuel && !_wasOutOfFuel)
            Record("the fuel store runs out — the pace drops to a slow walk", at);
        _wasOutOfFuel = outOfFuel;

        foreach (MuscleGroup group in body.Groups)
        {
            int idx = (int)group.Kind;
            string part = group.Kind.ToString().ToLowerInvariant();
            if (group.Exhausted && !_wasExhausted[idx])
                Record($"the {part} tank reaches the empty mark — the pace is held to what the tank supports", at);
            else if (!group.Exhausted && _wasExhausted[idx])
                Record($"the {part} tank climbs off the empty mark — the pace lifts", at);
            _wasExhausted[idx] = group.Exhausted;
        }

        bool hypo = body.Thermal.CoreTempC <= ThermalState.MildHypothermiaC;
        if (hypo && !_wasHypothermic)
            Record("core temperature drops below 35.0 °C — hypothermia setting in", at);
        _wasHypothermic = hypo;

        bool hot = body.Thermal.CoreTempC >= TempC.C(38.5);
        if (hot && !_wasOverheated)
            Record("core temperature climbs past 38.5 °C — overheating", at);
        _wasOverheated = hot;

        bool dehy = body.Hydration.DehydrationPct >= Fraction.Of(3.0);
        if (dehy && !_wasDehydrated)
            Record("fluid deficit reaches 3% of body weight — dehydrated", at);
        _wasDehydrated = dehy;

        bool lowNa = body.Hydration.PlasmaSodiumMmolL <= ConcentrationMmolL.MmolL(132.0);
        if (lowNa && !_wasHyponatremic)
            Record("blood sodium drops below 132 mmol/L — low-salt imbalance", at);
        _wasHyponatremic = lowNa;

        bool highNa = body.Hydration.PlasmaSodiumMmolL >= ConcentrationMmolL.MmolL(150.0);
        if (highNa && !_wasHypernatremic)
            Record("blood sodium climbs past 150 mmol/L — high-salt strain", at);
        _wasHypernatremic = highNa;

        if (IsSleeping)
        {
            if (body.Thermal.LastShiveringWatts >= PowerW.W(Fraction.Of(80.0)))
            {
                Record("woke up shivering hard from the cold", State.ElapsedSeconds);
                WakeToIdle();
            }
            else if (body.Thermal.CoreTempC <= ThermalState.WakeColdInterruptC)
            {
                Record("woke up dangerously cold", State.ElapsedSeconds);
                WakeToIdle();
            }
            else if (body.Thermal.CoreTempC >= ThermalState.WakeHeatInterruptC)
            {
                Record("woke up overheated and drenched in sweat", State.ElapsedSeconds);
                WakeToIdle();
            }
        }
    }

    private void WakeToIdle()
    {
        _activityKind = TerrainActivityKind.Idling;
        _askedPaceMps = SpeedMps.Zero;
        _sleepEndsAt = null;
        RescalePendingOnSleepFlip(wasSleeping: true, nowSleeping: false);
        RefreshOpenEstimate();
    }

    private void RescalePendingOnSleepFlip(bool wasSleeping, bool nowSleeping)
    {
        if (wasSleeping && !nowSleeping && State.PendingSeconds > WorldSeconds.Zero)
        {
            WorldSeconds undilated = WorldSeconds.Seconds(
                State.PendingSeconds.Seconds() / Fraction.Of(WorldClock.FactorSleepDilation));
            WorldSeconds excess = State.PendingSeconds - undilated;
            Clock.HourOfDay = Clock.HourOfDay.HoursLater(-excess.ToHours());
            State.HourOfDay = Clock.HourOfDay;
            State.PendingSeconds = undilated;
        }
        else if (!wasSleeping && nowSleeping && State.PendingSeconds > WorldSeconds.Zero)
        {
            WorldSeconds dilated = WorldSeconds.Seconds(
                State.PendingSeconds.Seconds() * Fraction.Of(WorldClock.FactorSleepDilation));
            WorldSeconds added = dilated - State.PendingSeconds;
            Clock.HourOfDay = Clock.HourOfDay.HoursLater(added.ToHours());
            State.HourOfDay = Clock.HourOfDay;
            State.PendingSeconds = dilated;
        }
    }

    private void RefreshOpenEstimate()
    {
        string surf = Terrain.SurfaceAt(State.PositionXMeters, State.PositionZMeters);
        GradePct grade = Moves
            ? Terrain.GradeAlong(State.PositionXMeters, State.PositionZMeters, _moveDirX, _moveDirZ)
            : GradePct.Pct(0.0);
        _refusalReason = CurrentRefusalReason(grade);
        (SpeedMps pace, PowerW effort) =
            IsSleeping || (!Moves && _handCarryKg <= LoadKg.Zero)
            || !string.IsNullOrEmpty(_refusalReason)
                ? (SpeedMps.Zero, PowerW.Zero)
                : _body.EstimateLocomotion(_askedPaceMps, grade, _packKg,
                    _handCarryKg, surf, AdvancedPhase);
        _creditedSpeed = pace;
        RefreshRates(pace, effort, !IsSleeping && _handCarryKg > LoadKg.Zero);
    }

    private string CurrentRefusalReason(GradePct grade)
    {
        if (IsSleeping) return "";
        bool carrying = _handCarryKg > LoadKg.Zero;
        bool moving = Moves && _askedPaceMps > SpeedMps.Zero;
        if (moving)
            return carrying
                ? _body.RefusalReason(new HandCarry(_askedPaceMps, grade, _handCarryKg, _packKg))
                : _packKg >= Energy.LoadedMarchThresholdKg
                    ? _body.RefusalReason(new March(_askedPaceMps, grade, _packKg))
                    : _body.RefusalReason(new Walk(_askedPaceMps, grade, _packKg));
        return carrying
            ? _body.RefusalReason(new HandCarry(SpeedMps.Zero, grade, _handCarryKg, _packKg))
            : "";
    }

    private void RefreshRates(SpeedMps paceMps, PowerW effortWatts, bool carrying)
    {
        _ratePace = paceMps;
        _rateEffort = effortWatts;
        _rateCarrying = carrying;
    }

    /// <summary>Appends an observation or external world event to the bounded world log.</summary>
    public void NoteEvent(string What)
    {
        if (!string.IsNullOrWhiteSpace(What))
            Record(What);
    }

    private void Record(string what, WorldSeconds? at = null)
    {
        _events.Add(new WorldEvent(at ?? State.ElapsedSeconds, what));
        while (_events.Count > EventLogLimit)
            _events.RemoveAt(0);
    }

    // --- smooth between-step reads

    /// <summary>Smoothly projected horizontal position (X, Z) at the current render instant.</summary>
    public (Meter XMeters, Meter ZMeters) ProjectedPositionMeters
    {
        get
        {
            if (State.PendingSeconds <= WorldSeconds.Zero
                || _creditedSpeed <= SpeedMps.Zero || !Moves)
                return (State.PositionXMeters, State.PositionZMeters);

            WorldSeconds toEvent = TimeToNextEvent();
            WorldSeconds bounded = toEvent < State.PendingSeconds ? toEvent : State.PendingSeconds;
            Meter pathDist = _creditedSpeed * bounded;
            Fraction slopeFrac = _lastStepGrade.Fraction();
            Meter horizDist = Meter.Meters(
                pathDist.Meters() / (Fraction.One + slopeFrac * slopeFrac).Sqrt());

            Meter px = State.PositionXMeters + horizDist * _moveDirX;
            Meter pz = State.PositionZMeters + horizDist * _moveDirZ;
            return (px, pz);
        }
    }

    public Meter PositionXMeters => ProjectedPositionMeters.XMeters;
    public Meter PositionZMeters => ProjectedPositionMeters.ZMeters;

    public Meter ElevationMeters
    {
        get
        {
            (Meter x, Meter z) = ProjectedPositionMeters;
            return Terrain.ElevationAt(x, z);
        }
    }

    public Meter ProjectedOdometerMeters
    {
        get
        {
            if (State.PendingSeconds <= WorldSeconds.Zero
                || _creditedSpeed <= SpeedMps.Zero || !Moves)
                return State.OdometerMeters;
            (Meter px, Meter pz) = ProjectedPositionMeters;
            Fraction dx = (px - State.PositionXMeters).Meters();
            Fraction dz = (pz - State.PositionZMeters).Meters();
            Fraction dy = (Terrain.ElevationAt(px, pz)
                - Terrain.ElevationAt(State.PositionXMeters, State.PositionZMeters)).Meters();
            return State.OdometerMeters + Meter.Meters((dx * dx + dy * dy + dz * dz).Sqrt());
        }
    }

    public string SurfaceName => Terrain.SurfaceAt(State.PositionXMeters, State.PositionZMeters);

    public GradePct ActualGradePct => _lastStepGrade;

    public GradePct LiveGradePct
    {
        get
        {
            (Meter x, Meter z) = ProjectedPositionMeters;
            if (Moves)
                return Terrain.GradeAlong(x, z, _moveDirX, _moveDirZ);
            // When standing still, report grade facing the survivor's look heading.
            Fraction yaw = State.HeadingRadians;
            return Terrain.GradeAlong(x, z, -yaw.Sin(), -yaw.Cos());
        }
    }

    public HourOfDay HourOfDay => Clock.HourOfDay;

    internal HourOfDay AdvancedPhase => PhaseAt(State.PendingSeconds);

    private HourOfDay PhaseAt(WorldSeconds pendingAfter)
        => Clock.HourOfDay.HoursLater(-pendingAfter.ToHours());
}
