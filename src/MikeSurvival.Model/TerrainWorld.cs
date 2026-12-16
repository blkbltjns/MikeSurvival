using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;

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
public sealed class TerrainWorld : IDisposable
{
    private const int EventLogLimit = 400;

    public TerrainField Terrain { get; }
    public TerrainWorldState State { get; }
    public WorldClock Clock { get; }
    public WorldSeconds StepLength { get; }
    public WorldCellStore Cells { get; } = new();
    public Body Body => _body;

    public FoodFraction FoodFraction { get; set; } = FoodFraction.Fraction(0.0);
    public bool AmbientHydration { get; set; } = false;
    public EnvironmentState Environment { get; set; } = EnvironmentState.TemperateDefault;

    /// <summary>Colorado Front Range weather engine seeded from <see cref="TerrainField.Seed"/> (starts May 1, matching <see cref="Clock"/> hour).</summary>
    public RockiesWeatherModel Weather { get; }

    /// <summary>When true, each simulation step advances <see cref="Weather"/> and updates <see cref="Environment"/> at player elevation.</summary>
    public bool UseDynamicWeather { get; set; }

    /// <summary>Additive air-temperature offset applied on top of dynamic weather (for interactive testing).</summary>
    public TempC WeatherTempOffsetC { get; set; } = TempC.C(0.0);

    /// <summary>Latest local topographic, thermal, and canopy-adjusted mountain wind sample at player position.</summary>
    public LocalWindSample CurrentLocalWind { get; private set; }

    /// <summary>Latest obstacle-scale wind shelter, wake turbulence, and solar shading sample at player position.</summary>
    public MicroShelterSample CurrentMicroShelter { get; private set; }

    /// <summary>Latest physical snowpack compressive strength, boot sinkage, and Pandolf (1976) terrain factor at player position.</summary>
    public SnowSupportSample CurrentSnowSupport { get; private set; }

    /// <summary>Latest physical precipitation microphysics, snowflake flutter, blowing-snow transport, and optical visibility at player position.</summary>
    public PrecipitationDynamicsSample CurrentPrecipitation { get; private set; }

    /// <summary>Dynamic 3D snow footprints and postholes evolved by snowfall, wind drift, melt, and Kelvin rounding.</summary>
    public SnowTrackField SnowTracks { get; } = new();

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
    private WeatherWindEvalCache _mainEvalCache = new();
    private WeatherWindEvalCache _supportCache = new();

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

    private Meter _strideAccumMeters = Meter.Zero;
    private bool _nextFootIsRight;
    private long _snowStepCounter;
    private Second _snowTrackStepAccumSec = Second.Zero;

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
        Weather = new RockiesWeatherModel(Terrain.Seed);
        Weather.Reset(RockiesWeatherModel.DefaultStartDayOfYear, Clock.HourOfDay);
        Terrain.AttachWeather(Weather);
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
        CurrentPrecipitation = PrecipitationPhysics.Evaluate(
            PrecipRateMmPerHour.Zero,
            Environment.AmbientTempC,
            Environment.RelativeHumidityFrac,
            Environment.WindSpeedMps,
            Fraction.Of(0.12),
            Meter.Zero,
            Fraction.Zero);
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
            if (!AdvancePendingTime())
            {
                _deferredIntent = () => SetMovement(AskedPaceMps, DirX, DirZ, HandCarryKg, PackKg);
                return;
            }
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

        if (!AdvancePendingTime())
        {
            _deferredIntent = () => SetIdle(HandCarryKg, PackKg);
            return;
        }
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
        if (!AdvancePendingTime())
        {
            _deferredIntent = () => SleepUntil(WakeHour, HandCarryKg, PackKg);
            return;
        }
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
        if (!AdvancePendingTime())
        {
            _deferredIntent = () => RestUntil(Group, TargetPct, PackKg);
            return;
        }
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

    /// <summary>Interactive advance. A terrain miss leaves the current step untouched.
    /// On false, poll TryPrepareLocalWeather for readiness or a load failure,
    /// then retry only the returned real time before accepting further controls.</summary>
    public bool Advance(Second realSeconds, out Second remaining)
    {
        remaining = realSeconds;
        if (!UseDynamicWeather || !UseAsyncWeatherWindWorker)
        {
            Advance(realSeconds);
            remaining = Second.Zero;
            return true;
        }

        if (!ResumeIntent()) return false;
        // Keep the same frame endpoint and phase arithmetic as the clock
        // advance. Only the elapsed portion may become visible on a miss.
        var target = new WorldClock(Clock.HourOfDay);
        bool sleeping = IsSleeping;
        var available = State.PendingSeconds + target.Advance(realSeconds, sleeping).ToWorldSeconds();
        WorldSeconds minStep = WorldSeconds.Seconds(1e-4);
        while (available > WorldSeconds.Zero)
        {
            if (Volatile.Read(ref _weatherWorkerFault) != null) return false;
            WorldSeconds toEvent = TimeToNextEvent();
            if (toEvent <= WorldSeconds.Zero)
            {
                if (CheckActivityFinished())
                {
                    if (sleeping != IsSleeping) Reproject(remaining);
                    continue;
                }
                toEvent = minStep;
            }
            var toGrid = StepLength - State.ElapsedSeconds.Remainder(StepLength);
            var want = toGrid < toEvent ? toGrid : toEvent;
            if (want < minStep) want = WorldSeconds.Min(available, minStep);
            var (x, z) = ProjectAt(available);
            if (available < want)
            {
                if (!TryPrepareAt(x, z, apply: false)) return false;
                Clock.HourOfDay = State.HourOfDay = target.HourOfDay;
                State.PendingSeconds = available;
                remaining = Second.Zero;
                break;
            }
            if (!ObserveCurrentWeather(Second.Seconds(want.Seconds()), x, z, wait: false)) return false;
            if (want > State.PendingSeconds)
            {
                var unpaid = available - want;
                remaining = WorldClock.RealSecondsFor(unpaid, sleeping);
                Clock.HourOfDay = State.HourOfDay = target.HourOfDay.HoursLater(-unpaid.ToHours());
                State.PendingSeconds = want;
            }
            available -= want;
            ExecuteStep(want, observed: true);
            CheckActivityFinished();
            if (sleeping != IsSleeping) Reproject(remaining);
        }
        return true;

        void Reproject(Second unspent)
        {
            sleeping = IsSleeping;
            target.HourOfDay = Clock.HourOfDay;
            available = State.PendingSeconds + target.Advance(unspent, sleeping).ToWorldSeconds();
        }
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

    // Mode changes must first finish the old activity's pending interval.
    // A miss retains just this transition, never the preceding input actions.
    private Action? _deferredIntent;

    private bool ResumeIntent()
    {
        if (_deferredIntent is not { } action) return true;
        _deferredIntent = null;
        action();
        return _deferredIntent == null;
    }

    private bool AdvancePendingTime()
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
            if (UseDynamicWeather && UseAsyncWeatherWindWorker)
            {
                var (x, z) = ProjectedPositionMeters;
                if (!ObserveCurrentWeather(Second.Seconds(want.Seconds()), x, z, wait: false)) return false;
                ExecuteStep(want, observed: true);
            }
            else ExecuteStep(want);
            CheckActivityFinished();
        }
        return true;
    }

    public sealed class WeatherWindSnapshot
    {
        public LocalWindSample LocalWind { get; }
        public MicroShelterSample MicroShelter { get; }
        public EnvironmentState Environment { get; }
        public SnowSupportSample SnowSupport { get; }
        public PrecipitationDynamicsSample Precipitation { get; }

        internal bool HasSnowSpatialCache { get; }
        internal Meter CachedSnowX { get; }
        internal Meter CachedSnowZ { get; }
        internal int CachedSnowCellsRevision { get; }
        internal int CachedSnowWaterObstacleRevision { get; }
        internal RockiesWeatherOverride CachedSnowOverride { get; }
        internal int CachedSnowSnowpackRevision { get; }
        internal int CachedSnowResetRevision { get; }
        internal Meter CachedSnowFlatSweM { get; }
        internal Fraction CachedSnowCanopyShade { get; }
        internal Fraction CachedSnowSpringMeltFrac { get; }
        internal Second CachedSnowSimTimeSec { get; }
        internal Meter CachedSnowBaseMeters { get; }
        internal Fraction CachedSnowTopoDriftFrac { get; }
        internal Fraction CachedSnowCanopyWellMultFrac { get; }
        internal Fraction CachedSnowObsDriftMultFrac { get; }
        internal Fraction CachedSnowMaxWeaknessFrac { get; }

        internal bool HasSnowSupportEval { get; }
        internal TempC LastSnowSupportAirTempC { get; }
        internal Fraction LastSnowSupportSpringMeltFrac { get; }
        internal MassKg LastSnowSupportBodyMassKg { get; }
        internal LoadKg LastSnowSupportPackKg { get; }
        internal LoadKg LastSnowSupportHandCarryKg { get; }
        internal LoadKg LastSnowSupportLoadKg { get; }
        internal DensityKgPerM3 LastSnowSupportBulkDensityKgPerM3 { get; }

        public WeatherWindSnapshot(
            LocalWindSample localWind,
            MicroShelterSample microShelter,
            EnvironmentState environment,
            SnowSupportSample snowSupport,
            PrecipitationDynamicsSample precipitation)
            : this(
                localWind,
                microShelter,
                environment,
                snowSupport,
                precipitation,
                hasSnowSpatialCache: false,
                cachedSnowX: Meter.Zero,
                cachedSnowZ: Meter.Zero,
                cachedSnowCellsRevision: -1,
                cachedSnowWaterObstacleRevision: -1,
                cachedSnowOverride: RockiesWeatherOverride.Auto,
                cachedSnowSnowpackRevision: -1,
                cachedSnowResetRevision: -1,
                cachedSnowFlatSweM: Meter.Zero,
                cachedSnowCanopyShade: Fraction.Zero,
                cachedSnowSpringMeltFrac: Fraction.Zero,
                cachedSnowSimTimeSec: Second.Zero,
                cachedSnowBaseMeters: Meter.Zero,
                cachedSnowTopoDriftFrac: Fraction.One,
                cachedSnowCanopyWellMultFrac: Fraction.One,
                cachedSnowObsDriftMultFrac: Fraction.One,
                cachedSnowMaxWeaknessFrac: Fraction.Zero,
                hasSnowSupportEval: false,
                lastSnowSupportAirTempC: environment.AmbientTempC,
                lastSnowSupportSpringMeltFrac: Fraction.Zero,
                lastSnowSupportBodyMassKg: MassKg.Kg(Fraction.Of(70.0)),
                lastSnowSupportPackKg: LoadKg.Zero,
                lastSnowSupportHandCarryKg: LoadKg.Zero,
                lastSnowSupportLoadKg: LoadKg.Zero,
                lastSnowSupportBulkDensityKgPerM3: DensityKgPerM3.KgPerM3(Fraction.Of(250.0)))
        {
        }

        internal WeatherWindSnapshot(
            LocalWindSample localWind,
            MicroShelterSample microShelter,
            EnvironmentState environment,
            SnowSupportSample snowSupport,
            PrecipitationDynamicsSample precipitation,
            bool hasSnowSpatialCache,
            Meter cachedSnowX,
            Meter cachedSnowZ,
            int cachedSnowCellsRevision,
            int cachedSnowWaterObstacleRevision,
            RockiesWeatherOverride cachedSnowOverride,
            int cachedSnowSnowpackRevision,
            int cachedSnowResetRevision,
            Meter cachedSnowFlatSweM,
            Fraction cachedSnowCanopyShade,
            Fraction cachedSnowSpringMeltFrac,
            Second cachedSnowSimTimeSec,
            Meter cachedSnowBaseMeters,
            Fraction cachedSnowTopoDriftFrac,
            Fraction cachedSnowCanopyWellMultFrac,
            Fraction cachedSnowObsDriftMultFrac,
            Fraction cachedSnowMaxWeaknessFrac,
            bool hasSnowSupportEval,
            TempC lastSnowSupportAirTempC,
            Fraction lastSnowSupportSpringMeltFrac,
            MassKg lastSnowSupportBodyMassKg,
            LoadKg lastSnowSupportPackKg,
            LoadKg lastSnowSupportHandCarryKg,
            LoadKg lastSnowSupportLoadKg,
            DensityKgPerM3 lastSnowSupportBulkDensityKgPerM3)
        {
            LocalWind = localWind;
            MicroShelter = microShelter;
            Environment = environment;
            SnowSupport = snowSupport;
            Precipitation = precipitation;
            HasSnowSpatialCache = hasSnowSpatialCache;
            CachedSnowX = cachedSnowX;
            CachedSnowZ = cachedSnowZ;
            CachedSnowCellsRevision = cachedSnowCellsRevision;
            CachedSnowWaterObstacleRevision = cachedSnowWaterObstacleRevision;
            CachedSnowOverride = cachedSnowOverride;
            CachedSnowSnowpackRevision = cachedSnowSnowpackRevision;
            CachedSnowResetRevision = cachedSnowResetRevision;
            CachedSnowFlatSweM = cachedSnowFlatSweM;
            CachedSnowCanopyShade = cachedSnowCanopyShade;
            CachedSnowSpringMeltFrac = cachedSnowSpringMeltFrac;
            CachedSnowSimTimeSec = cachedSnowSimTimeSec;
            CachedSnowBaseMeters = cachedSnowBaseMeters;
            CachedSnowTopoDriftFrac = cachedSnowTopoDriftFrac;
            CachedSnowCanopyWellMultFrac = cachedSnowCanopyWellMultFrac;
            CachedSnowObsDriftMultFrac = cachedSnowObsDriftMultFrac;
            CachedSnowMaxWeaknessFrac = cachedSnowMaxWeaknessFrac;
            HasSnowSupportEval = hasSnowSupportEval;
            LastSnowSupportAirTempC = lastSnowSupportAirTempC;
            LastSnowSupportSpringMeltFrac = lastSnowSupportSpringMeltFrac;
            LastSnowSupportBodyMassKg = lastSnowSupportBodyMassKg;
            LastSnowSupportPackKg = lastSnowSupportPackKg;
            LastSnowSupportHandCarryKg = lastSnowSupportHandCarryKg;
            LastSnowSupportLoadKg = lastSnowSupportLoadKg;
            LastSnowSupportBulkDensityKgPerM3 = lastSnowSupportBulkDensityKgPerM3;
        }
    }

    private readonly struct WeatherWindRequest
    {
        public Meter Px { get; }
        public Meter Pz { get; }
        public TerrainActivityKind ActivityKind { get; }
        public MassKg BodyMassKg { get; }
        public LoadKg PackKg { get; }
        public LoadKg HandCarryKg { get; }
        public TempC WeatherTempOffsetC { get; }
        public WorldTimeSeconds WorldTimeSec { get; }
        public DynamicWaterObstacleSnapshot WaterObstacles { get; }

        public WeatherWindRequest(
            Meter px,
            Meter pz,
            TerrainActivityKind activityKind,
            MassKg bodyMassKg,
            LoadKg packKg,
            LoadKg handCarryKg,
            TempC weatherTempOffsetC,
            WorldTimeSeconds worldTimeSec,
            DynamicWaterObstacleSnapshot waterObstacles)
        {
            Px = px;
            Pz = pz;
            ActivityKind = activityKind;
            BodyMassKg = bodyMassKg;
            PackKg = packKg;
            HandCarryKg = handCarryKg;
            WeatherTempOffsetC = weatherTempOffsetC;
            WorldTimeSec = worldTimeSec;
            WaterObstacles = waterObstacles;
        }
    }

    private sealed class WeatherWindEvalCache
    {
        public int BedRevision, HydroRevision, InputRevision;
        // Partial attempts may update cache keys, never the committed cache.
        // Obstacle lists are replaced on a rebuild and otherwise read-only.
        public WeatherWindEvalCache Fork() => (WeatherWindEvalCache)MemberwiseClone();
        public List<MicroObstacle> MicroObstacleScratch = new(64);

        public bool HasCanopyShadeCache;
        public Meter CachedCanopyX;
        public Meter CachedCanopyZ;
        public int CachedCanopyLocalRev;
        public string CachedCanopySurface = "";
        public Fraction CachedCanopyShadeFrac;

        public bool HasWindCache;
        public Meter CachedWindX;
        public Meter CachedWindZ;
        public int CachedWindCellsRevision = -1;
        public string CachedWindSurface = "";
        public Fraction CachedWindCanopyShade;
        public RockiesWeatherOverride CachedWindOverride;
        public RockiesWeatherRegime CachedWindRegime;
        public Second CachedWindSimTimeSec;
        public int CachedWindSnowpackRevision = -1;
        public int CachedWindResetRevision = -1;
        public SpeedMps CachedWindSynSpeedMps;
        public Fraction CachedWindSynDirX;
        public Fraction CachedWindSynDirZ;
        public Fraction CachedWindCloudFrac;
        public TempC CachedWindBaseTempC;
        public LocalWindSample LocalWind;

        public bool HasObsCache;
        public Meter CachedObsX;
        public Meter CachedObsZ;
        public int CachedObsCellsRevision = -1;
        public int CachedObsWaterObstacleRevision = -1;
        public RockiesWeatherOverride CachedObsOverride;
        public Second CachedObsSimTimeSec;
        public int CachedObsSnowpackRevision = -1;
        public int CachedObsResetRevision = -1;
        public Meter CachedObsFlatSweM;

        public bool HasSnowSpatialCache;
        public Meter CachedSnowX;
        public Meter CachedSnowZ;
        public int CachedSnowCellsRevision = -1;
        public int CachedSnowWaterObstacleRevision = -1;
        public RockiesWeatherOverride CachedSnowOverride;
        public int CachedSnowSnowpackRevision = -1;
        public int CachedSnowResetRevision = -1;
        public Meter CachedSnowFlatSweM;
        public Fraction CachedSnowCanopyShade;
        public Fraction CachedSnowSpringMeltFrac;
        public Second CachedSnowSimTimeSec;
        public Meter CachedSnowBaseM;
        public Fraction CachedSnowTopoDrift = Fraction.One;
        public Fraction CachedSnowCanopyWellMult = Fraction.One;
        public Fraction CachedSnowObsDriftMult = Fraction.One;
        public Fraction CachedSnowMaxWeakness;

        public bool HasSnowSupportEval;
        public TempC LastSnowSupportAirTempC;
        public Fraction LastSnowSupportSpringMeltFrac;
        public MassKg LastSnowSupportBodyMassKg;
        public LoadKg LastSnowSupportPackKg;
        public LoadKg LastSnowSupportHandCarryKg;
        public LoadKg LastSnowSupportLoadKg;
        public DensityKgPerM3 LastSnowSupportBulkDensityKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(250.0));
        public SnowSupportSample SnowSupport;

        public bool HasPrecipitationEval;
        public PrecipRateMmPerHour LastPrecipRateMmPerHour;
        public TempC LastPrecipAirTempC;
        public Fraction LastPrecipRelativeHumidityFrac;
        public SpeedMps LastPrecipWindSpeedMps;
        public Fraction LastPrecipTurbulenceFrac;
        public Meter LastPrecipSnowDepthMeters;
        public Fraction LastPrecipCanopyShelterFrac;
        public PrecipitationDynamicsSample Precipitation;

        public void ResetSpatial()
        {
            MicroObstacleScratch = new(64);
            HasObsCache = false;
            HasWindCache = false;
            HasSnowSpatialCache = false;
        }
    }

    private readonly object _weatherSyncLock = new();
    private readonly object _weatherWorkerLock = new();
    private Thread? _weatherWorkerThread;
    private bool _weatherWorkerRunning;
    private volatile bool _weatherWorkerStop;
    private bool _weatherWorkerHasPending;
    private WeatherWindRequest _weatherPendingRequest;
    private ExceptionDispatchInfo? _weatherWorkerFault;
    private sealed record PendingPage(long X, long Z, Meter ObserverX, Meter ObserverZ);
    private PendingPage? _pendingWeatherPage;
    private sealed record LocalReading(WeatherSupport Inputs, WeatherWindSnapshot Sample);
    private LocalReading? _preparedWeather;
    private StageBCoverageManager.PageRequiredException? _requestedPage;
    private int _weatherInputRevision;

    /// <summary>Public terrain page currently being prepared for a local observation.</summary>
    public (long X, long Z)? PendingWeatherPage =>
        Volatile.Read(ref _pendingWeatherPage) is { } p ? (p.X, p.Z) : null;

    // A completed observation establishes support for these inputs. It supplies
    // no cached heights or physiological state to a different simulation step.
    private sealed record WeatherSupport(Meter X, Meter Z, int Bed, int Hydro, int Obstacles,
        int Epoch, int Snow, RockiesWeatherOverride Override, Second Time, HourOfDay Hour,
        int Cells, int Forest, int LocalPages, TerrainActivityKind Activity, LoadKg Hand,
        LoadKg Pack, MassKg BodyMass, TempC TemperatureOffset);

    private WeatherSupport InputsAt(in WeatherWindRequest req)
    {
        var x = req.Px;
        var z = req.Pz;
        CellCoord center = CellCoord.FromWorld(x, z);
        // Historical pages become visible independently of edits to live cells.
        int pages = 0;
        for (int dz = -1; dz <= 1; ++dz)
        for (int dx = -1; dx <= 1; ++dx)
            pages = (pages << 1) | (Terrain.HasEcohydrologyCell(center.CellX + dx, center.CellZ + dz) ? 1 : 0);
        return new WeatherSupport(x, z, Terrain.DynamicWater.BedRevision, Terrain.Unified2mHydrologyRevision,
            req.WaterObstacles.ObstacleRevision, Weather.ResetRevision, Weather.SnowpackRevision,
            Weather.Override, Weather.SimTimeSeconds, Weather.HourOfDay, Cells.Revision, Terrain.CellFeatureRevision, pages,
            req.ActivityKind, req.HandCarryKg, req.PackKg, req.BodyMassKg, req.WeatherTempOffsetC);
    }

    // Call under _weatherSyncLock. No page wait or weather mutation in this transaction.
    private bool TryObserveWeather(in WeatherWindRequest req, ref WeatherWindEvalCache cache,
        out WeatherWindSnapshot? sample, out StageBCoverageManager.PageRequiredException? missing)
    {
        sample = null;
        missing = null;
        using var read = new StageBCoverageManager.PublishedRead(Terrain.LocalFluvialErosion.StageBCoverage);
        try
        {
            var inputs = InputsAt(in req);
            if (inputs.Bed != cache.BedRevision || inputs.Hydro != cache.HydroRevision ||
                _weatherInputRevision != cache.InputRevision)
                cache = new WeatherWindEvalCache { BedRevision = inputs.Bed, HydroRevision = inputs.Hydro, InputRevision = _weatherInputRevision };
            var candidate = EvaluateWeatherWindSnapshot(in req, cache);
            if (inputs.Bed != Terrain.DynamicWater.BedRevision || inputs.Hydro != Terrain.Unified2mHydrologyRevision
                || inputs.Obstacles != Terrain.DynamicWater.ObstacleRevision)
            {
                cache = new();
                return false;
            }
            sample = candidate;
            Volatile.Write(ref _preparedWeather, new LocalReading(inputs, candidate));
            return true;
        }
        catch (StageBCoverageManager.PageRequiredException page)
        {
            cache = new();
            Volatile.Write(ref _preparedWeather, null);
            missing = page;
            return false;
        }
    }

    /// <summary>Check terrain support before committing time or an activity change.
    /// An exact miss queues real terrain work. Poll again while processing loading UI.</summary>
    public bool TryPrepareLocalWeather()
    {
        if (!UseDynamicWeather || !UseAsyncWeatherWindWorker) return true;
        Interlocked.Exchange(ref _weatherWorkerFault, null)?.Throw();
        if (!ResumeIntent()) return false;
        var (x, z) = ProjectedPositionMeters;
        return TryPrepareAt(x, z, apply: true);
    }

    private bool TryPrepareAt(Meter x, Meter z, bool apply)
    {
        var req = BuildWeatherWindRequest(x, z);
        if (Volatile.Read(ref _preparedWeather) is { } ready && ready.Inputs == InputsAt(in req))
        {
            if (apply) ApplyWeatherWindSnapshot(ready.Sample, updateBodyCache: false);
            return true;
        }
        if (Volatile.Read(ref _pendingWeatherPage) is { } waiting &&
            waiting.ObserverX == x && waiting.ObserverZ == z) return false;
        StageBCoverageManager.PageRequiredException? missing;
        lock (_weatherSyncLock)
        {
            if (TryObserveWeather(in req, ref _supportCache, out var sample, out missing))
            {
                if (apply) ApplyWeatherWindSnapshot(sample!, updateBodyCache: false);
                return true;
            }
        }
        QueueWeather(in req, missing);
        return false;
    }

    private void QueueWeather(in WeatherWindRequest req, StageBCoverageManager.PageRequiredException? page = null)
    {
        lock (_weatherWorkerLock)
        {
            if (Volatile.Read(ref _weatherWorkerFault) != null || _requestedPage != null) return;
            _requestedPage = page;
            _weatherPendingRequest = req;
            _weatherWorkerHasPending = true;
            Monitor.Pulse(_weatherWorkerLock);
        }
    }

    private void AcquirePage(StageBCoverageManager.PageRequiredException page)
        => Terrain.LocalFluvialErosion.StageBCoverage.GetOrSolveL3Container(page.X, page.Z);

    /// <summary>True while the dedicated <c>Weather-Wind</c> background worker thread is active.</summary>
    public bool UseAsyncWeatherWindWorker { get; private set; }

    /// <summary>Thread-safely updates <see cref="Weather"/>.<see cref="RockiesWeatherModel.Override"/> under the weather synchronization lock.</summary>
    public void SetWeatherOverride(RockiesWeatherOverride weatherOverride)
    {
        lock (_weatherSyncLock)
        {
            Weather.Override = weatherOverride;
        }
    }

    /// <summary>Thread-safely resets <see cref="Weather"/> under the weather synchronization lock.</summary>
    public void ResetWeather(Fraction startDayOfYear, HourOfDay startHourOfDay)
    {
        lock (_weatherSyncLock)
        {
            Weather.Reset(startDayOfYear, startHourOfDay);
        }
    }

    /// <summary>Thread-safely sets the hour of day on <see cref="Weather"/> under the weather synchronization lock.</summary>
    public void SetWeatherHourOfDayWithinCurrentDay(HourOfDay targetHourOfDay)
    {
        lock (_weatherSyncLock)
        {
            Weather.SetHourOfDayWithinCurrentDay(targetHourOfDay);
            ++_weatherInputRevision;
        }
    }

    /// <summary>Starts the dedicated <c>Weather-Wind</c> background worker thread (<c>BelowNormal</c>).</summary>
    public void StartAsyncWeatherWindWorker()
    {
        lock (_weatherWorkerLock)
        {
            if (_weatherWorkerRunning)
                return;
            _weatherWorkerStop = false;
            _requestedPage = null;
            _weatherWorkerHasPending = false;
            Volatile.Write(ref _pendingWeatherPage, null);
            Volatile.Write(ref _preparedWeather, null);
            _weatherWorkerRunning = true;
            Volatile.Write(ref _weatherWorkerFault, null);
            UseAsyncWeatherWindWorker = true;
            _weatherWorkerThread = new Thread(WeatherWindBackgroundLoop)
            {
                IsBackground = true,
                Priority = ThreadPriority.BelowNormal,
                Name = "Weather-Wind",
            };
            _weatherWorkerThread.Start();
        }
    }

    /// <summary>Stops and joins the dedicated <c>Weather-Wind</c> background worker thread cleanly.</summary>
    public void ShutdownAsyncWeatherWindWorker()
    {
        Thread? worker;
        lock (_weatherWorkerLock)
        {
            UseAsyncWeatherWindWorker = false;
            _weatherWorkerStop = true;
            worker = _weatherWorkerThread;
            _weatherWorkerRunning = false;
            Monitor.PulseAll(_weatherWorkerLock);
        }
        if (worker is not null && worker.IsAlive && Thread.CurrentThread != worker)
            worker.Join(TimeSpan.FromMilliseconds(5000));

        ExceptionDispatchInfo? fault = Interlocked.Exchange(ref _weatherWorkerFault, null);
        if (fault is not null)
            fault.Throw();
    }

    /// <summary>Stops the async <c>Weather-Wind</c> background worker cleanly if active.</summary>
    public void Dispose() => ShutdownAsyncWeatherWindWorker();

    private WeatherWindRequest BuildWeatherWindRequest(Meter px, Meter pz)
        => new WeatherWindRequest(
            px,
            pz,
            _activityKind,
            _body.State.BodyMassKg,
            _packKg,
            _handCarryKg,
            WeatherTempOffsetC,
            WorldTimeSeconds.Seconds(State.ElapsedSeconds.Seconds()),
            Terrain.DynamicWater.SnapshotPlayerObstacles());

    private void ApplyWeatherWindSnapshot(WeatherWindSnapshot snap, bool updateBodyCache = true)
    {
        CurrentLocalWind = snap.LocalWind;
        CurrentMicroShelter = snap.MicroShelter;
        Environment = snap.Environment;
        CurrentSnowSupport = snap.SnowSupport;
        CurrentPrecipitation = snap.Precipitation;
        if (!updateBodyCache) return;

        if (snap.HasSnowSpatialCache)
        {
            _mainEvalCache.HasSnowSpatialCache = true;
            _mainEvalCache.CachedSnowX = snap.CachedSnowX;
            _mainEvalCache.CachedSnowZ = snap.CachedSnowZ;
            _mainEvalCache.CachedSnowCellsRevision = snap.CachedSnowCellsRevision;
            _mainEvalCache.CachedSnowWaterObstacleRevision = snap.CachedSnowWaterObstacleRevision;
            _mainEvalCache.CachedSnowOverride = snap.CachedSnowOverride;
            _mainEvalCache.CachedSnowSnowpackRevision = snap.CachedSnowSnowpackRevision;
            _mainEvalCache.CachedSnowResetRevision = snap.CachedSnowResetRevision;
            _mainEvalCache.CachedSnowFlatSweM = snap.CachedSnowFlatSweM;
            _mainEvalCache.CachedSnowCanopyShade = snap.CachedSnowCanopyShade;
            _mainEvalCache.CachedSnowSpringMeltFrac = snap.CachedSnowSpringMeltFrac;
            _mainEvalCache.CachedSnowSimTimeSec = snap.CachedSnowSimTimeSec;
            _mainEvalCache.CachedSnowBaseM = snap.CachedSnowBaseMeters;
            _mainEvalCache.CachedSnowTopoDrift = snap.CachedSnowTopoDriftFrac;
            _mainEvalCache.CachedSnowCanopyWellMult = snap.CachedSnowCanopyWellMultFrac;
            _mainEvalCache.CachedSnowObsDriftMult = snap.CachedSnowObsDriftMultFrac;
            _mainEvalCache.CachedSnowMaxWeakness = snap.CachedSnowMaxWeaknessFrac;
        }
        if (snap.HasSnowSupportEval)
        {
            _mainEvalCache.HasSnowSupportEval = true;
            _mainEvalCache.LastSnowSupportAirTempC = snap.LastSnowSupportAirTempC;
            _mainEvalCache.LastSnowSupportSpringMeltFrac = snap.LastSnowSupportSpringMeltFrac;
            _mainEvalCache.LastSnowSupportBodyMassKg = snap.LastSnowSupportBodyMassKg;
            _mainEvalCache.LastSnowSupportPackKg = snap.LastSnowSupportPackKg;
            _mainEvalCache.LastSnowSupportHandCarryKg = snap.LastSnowSupportHandCarryKg;
            _mainEvalCache.LastSnowSupportLoadKg = snap.LastSnowSupportLoadKg;
            _mainEvalCache.LastSnowSupportBulkDensityKgPerM3 = snap.LastSnowSupportBulkDensityKgPerM3;
            _mainEvalCache.SnowSupport = snap.SnowSupport;
        }
    }

    private void WeatherWindBackgroundLoop()
    {
        var workerCache = new WeatherWindEvalCache();
        bool Stopped() => _weatherWorkerStop || Thread.CurrentThread != Volatile.Read(ref _weatherWorkerThread);
        while (!Stopped())
        {
            WeatherWindRequest req;
            StageBCoverageManager.PageRequiredException? required;
            lock (_weatherWorkerLock)
            {
                while (!Stopped() && !_weatherWorkerHasPending)
                    Monitor.Wait(_weatherWorkerLock);
                if (Stopped()) return;
                _weatherWorkerHasPending = false;
                req = _weatherPendingRequest;
                required = _requestedPage;
                _requestedPage = null;
            }

            try
            {
                while (!Stopped())
                {
                    var missing = required;
                    if (missing == null)
                    {
                        lock (_weatherSyncLock)
                        {
                            if (Stopped()) return;
                            if (TryObserveWeather(in req, ref workerCache, out _, out missing)) break;
                        }
                    }
                    required = null;
                    if (missing == null) break; // A different live publication needs a fresh request.
                    if (Stopped()) return;
                    var waiting = new PendingPage(missing.X, missing.Z, req.Px, req.Pz);
                    Volatile.Write(ref _pendingWeatherPage, waiting);
                    try { AcquirePage(missing); }
                    finally { Interlocked.CompareExchange(ref _pendingWeatherPage, null, waiting); }

                    lock (_weatherWorkerLock)
                    {
                        if (Stopped()) return;
                        if (_weatherWorkerHasPending)
                        {
                            _weatherWorkerHasPending = false;
                            req = _weatherPendingRequest;
                            required = _requestedPage;
                            _requestedPage = null;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (Stopped()) return;
                lock (_weatherWorkerLock)
                {
                    if (Stopped()) return;
                    _weatherWorkerHasPending = false;
                    _requestedPage = null;
                    Volatile.Write(ref _weatherWorkerFault, ExceptionDispatchInfo.Capture(ex));
                }
            }
        }
    }

    /// <summary>Prepare exact local observations on the weather worker when active.
    /// The body consumes only the authoritative evaluation at the committed step.</summary>
    public void SyncDynamicEnvironment()
    {
        if (!UseDynamicWeather) return;
        if (!UseAsyncWeatherWindWorker)
        {
            ForceSyncDynamicEnvironmentNow();
            return;
        }
        var (x, z) = ProjectedPositionMeters;
        var req = BuildWeatherWindRequest(x, z);
        if (Volatile.Read(ref _preparedWeather) is { } ready && ready.Inputs == InputsAt(in req))
            ApplyWeatherWindSnapshot(ready.Sample, updateBodyCache: false);
        else QueueWeather(in req);
    }

    /// <summary>Evaluate the current local environment. A missing page is acquired outside
    /// the weather lock and only the observation is retried, never the clock or body step.</summary>
    public void ForceSyncDynamicEnvironmentNow()
    {
        if (!UseDynamicWeather) return;
        var (x, z) = ProjectedPositionMeters;
        ObserveCurrentWeather(Second.Zero, x, z, wait: true);
    }

    private bool ObserveCurrentWeather(Second step, Meter x, Meter z, bool wait)
    {
        if (wait) Interlocked.Exchange(ref _weatherWorkerFault, null)?.Throw();
        else if (PendingWeatherPage.HasValue || Volatile.Read(ref _weatherWorkerFault) != null) return false;
        while (true)
        {
            var req = BuildWeatherWindRequest(x, z);
            StageBCoverageManager.PageRequiredException? missing = null;
            WeatherWindSnapshot? sample = null;
            lock (_weatherSyncLock)
            {
                var trial = (step == Second.Zero ? _supportCache : _mainEvalCache).Fork();
                bool Supported() => TryObserveWeather(in req, ref trial, out sample, out missing);
                if (Weather.AdvanceIf(step, WeatherTempOffsetC, Supported))
                {
                    if (step == Second.Zero) _supportCache = trial;
                    else _mainEvalCache = trial;
                    ApplyWeatherWindSnapshot(sample!, updateBodyCache: step != Second.Zero);
                    return true;
                }
            }
            if (!wait)
            {
                QueueWeather(in req, missing);
                return false;
            }
            if (missing != null) AcquirePage(missing);
        }
    }

    private WeatherWindSnapshot EvaluateWeatherWindSnapshot(
        in WeatherWindRequest req,
        WeatherWindEvalCache cache)
    {
        Meter px = req.Px;
        Meter pz = req.Pz;
        int local3x3Rev = ComputeLocal3x3CellRevision(px, pz);

        Terrain.SampleSite(px, pz, out Meter localElev, out _, out WaterSample water, out string surface);
        Meter elevAsl = Terrain.Geology.SampleEffectiveAslMeters(localElev);
        (Fraction dhdx, Fraction dhdz) = Terrain.GradientAt(px, pz);
        Fraction nx = -dhdx;
        Fraction ny = Fraction.One;
        Fraction nz = -dhdz;
        Fraction invLen = Fraction.One / (nx * nx + ny * ny + nz * nz).Sqrt();
        Fraction sunNx = nx * invLen;
        Fraction sunNy = ny * invLen;
        Fraction sunNz = nz * invLen;
        Fraction canopyShadeFrac = GetCachedLocalCanopyShadeFrac(cache, px, pz, localElev, surface, local3x3Rev);

        Second simTime = Weather.SimTimeSeconds;
        SpeedMps synSpeed = Weather.WindSpeedMps;
        Fraction synDirX = Weather.SynopticWindDirX;
        Fraction synDirZ = Weather.SynopticWindDirZ;
        Fraction cloudFrac = Weather.CloudCoverFrac;
        TempC baseTemp = Weather.SampleAirTempC(Weather.BaseElevAslMeters);

        Fraction windDx = (px - cache.CachedWindX).Meters();
        Fraction windDz = (pz - cache.CachedWindZ).Meters();
        bool windWeatherReset = simTime < cache.CachedWindSimTimeSec
            || Weather.ResetRevision != cache.CachedWindResetRevision
            || (simTime == cache.CachedWindSimTimeSec && Weather.SnowpackRevision != cache.CachedWindSnowpackRevision);
        bool needWindRecompute = !cache.HasWindCache
            || (windDx * windDx + windDz * windDz) >= Fraction.Of(1.50 * 1.50)
            || local3x3Rev != cache.CachedWindCellsRevision
            || !string.Equals(surface, cache.CachedWindSurface, StringComparison.Ordinal)
            || (canopyShadeFrac - cache.CachedWindCanopyShade).Abs() > Fraction.Of(0.02)
            || Weather.Override != cache.CachedWindOverride
            || Weather.CurrentRegime != cache.CachedWindRegime
            || windWeatherReset
            || (simTime - cache.CachedWindSimTimeSec).Seconds().Abs() >= Fraction.Of(60.0)
            || (synSpeed.Mps() - cache.CachedWindSynSpeedMps.Mps()).Abs() >= Fraction.Of(0.10)
            || (synDirX * cache.CachedWindSynDirX + synDirZ * cache.CachedWindSynDirZ) < Fraction.Of(0.999)
            || (cloudFrac - cache.CachedWindCloudFrac).Abs() >= Fraction.Of(0.03)
            || (baseTemp.Celsius() - cache.CachedWindBaseTempC.Celsius()).Abs() >= Fraction.Of(0.5);

        if (needWindRecompute)
        {
            cache.LocalWind = RockiesWindField.SampleAt(Terrain, Weather, px, pz, canopyShadeFrac);
            cache.HasWindCache = true;
            cache.CachedWindX = px;
            cache.CachedWindZ = pz;
            cache.CachedWindCellsRevision = local3x3Rev;
            cache.CachedWindSurface = surface;
            cache.CachedWindCanopyShade = canopyShadeFrac;
            cache.CachedWindOverride = Weather.Override;
            cache.CachedWindRegime = Weather.CurrentRegime;
            cache.CachedWindSimTimeSec = simTime;
            cache.CachedWindSnowpackRevision = Weather.SnowpackRevision;
            cache.CachedWindResetRevision = Weather.ResetRevision;
            cache.CachedWindSynSpeedMps = synSpeed;
            cache.CachedWindSynDirX = synDirX;
            cache.CachedWindSynDirZ = synDirZ;
            cache.CachedWindCloudFrac = cloudFrac;
            cache.CachedWindBaseTempC = baseTemp;
        }
        LocalWindSample localWind = cache.LocalWind;

        Meter flatSweSample = Terrain.TrySampleWatershedSnowSweMeters(px, pz, out Meter wsFlatSwe)
            ? wsFlatSwe
            : Weather.SampleSnowSweMeters(elevAsl, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero);
        Fraction obsDx = (px - cache.CachedObsX).Meters();
        Fraction obsDz = (pz - cache.CachedObsZ).Meters();
        int waterObsRev = req.WaterObstacles.ObstacleRevision;
        bool obsWeatherReset = simTime < cache.CachedObsSimTimeSec
            || Weather.ResetRevision != cache.CachedObsResetRevision
            || (simTime == cache.CachedObsSimTimeSec && Weather.SnowpackRevision != cache.CachedObsSnowpackRevision);
        bool needObsRecompute = !cache.HasObsCache
            || (obsDx * obsDx + obsDz * obsDz) >= Fraction.Of(2.50 * 2.50)
            || local3x3Rev != cache.CachedObsCellsRevision
            || waterObsRev != cache.CachedObsWaterObstacleRevision
            || Weather.Override != cache.CachedObsOverride
            || obsWeatherReset
            || (flatSweSample - cache.CachedObsFlatSweM).Meters().Abs() >= Fraction.Of(0.005)
            || (simTime - cache.CachedObsSimTimeSec).Seconds().Abs() >= Fraction.Of(300.0);

        if (needObsRecompute)
        {
            cache.MicroObstacleScratch = new(64);
            MicroShelterField.CollectWorldObstacles(
                Terrain, Cells, Weather, px, pz, Meter.Create(30.5), cache.MicroObstacleScratch);
            AppendPlayerDynamicWaterObstacles(px, pz, Meter.Create(30.5), req.WaterObstacles, cache.MicroObstacleScratch);
            cache.HasObsCache = true;
            cache.CachedObsX = px;
            cache.CachedObsZ = pz;
            cache.CachedObsCellsRevision = local3x3Rev;
            cache.CachedObsWaterObstacleRevision = waterObsRev;
            cache.CachedObsOverride = Weather.Override;
            cache.CachedObsSimTimeSec = simTime;
            cache.CachedObsSnowpackRevision = Weather.SnowpackRevision;
            cache.CachedObsResetRevision = Weather.ResetRevision;
            cache.CachedObsFlatSweM = flatSweSample;
        }

        Meter snowSurfaceDepthMeters = water.WaterDepthMeters > SnowpackPhysics.OpenWaterSnowMeltDepthMeters
            ? Meter.Zero
            : SampleAuthoritativeSnowDepthMeters(px, pz, elevAsl, sunNx, sunNy, sunNz, canopyShadeFrac);
        Meter queryYMeters = localElev + snowSurfaceDepthMeters;

        Meter bodyHeightMeters = (req.ActivityKind == TerrainActivityKind.Sleeping || req.ActivityKind == TerrainActivityKind.Resting)
            ? Meter.Create(0.65)
            : Meter.Create(1.55);
        Fraction sunDirX = Weather.SunDirX;
        Fraction sunDirY = Weather.SunDirY;
        Fraction sunDirZ = Weather.SunDirZ;
        MicroShelterSample microShelter = MicroShelterField.Evaluate(
            px, queryYMeters, pz,
            bodyHeightMeters,
            localWind,
            sunDirX, sunDirY, sunDirZ,
            cache.MicroObstacleScratch,
            skipTreeCanopyWind: true);

        SampleSlopeSolarComponentsFrac(
            sunNx, sunNy, sunNz, sunDirX, sunDirY, sunDirZ, elevAsl,
            out Fraction directSlopeWPerM2,
            out Fraction diffuseSlopeWPerM2,
            out Fraction globalHorizontalWPerM2);
        Fraction modulatedSolarWPerM2 =
            directSlopeWPerM2 * microShelter.DirectSunTransmitFrac
            + diffuseSlopeWPerM2 * microShelter.SkyViewFactorFrac
            + globalHorizontalWPerM2 * microShelter.ReflectedSolarGainFrac;

        EnvironmentState env = ComputeDynamicEnvironment(
            px, pz, elevAsl, sunNx, sunNy, sunNz,
            microShelter.EffectiveConvectiveWindMps,
            modulatedSolarWPerM2,
            req.WeatherTempOffsetC);

        SnowSupportSample snowSupport = EvaluateSnowSupportIntoCache(
            cache,
            in req,
            localElev, elevAsl, in water, canopyShadeFrac,
            env.AmbientTempC, modulatedSolarWPerM2,
            flatSweSample, simTime, local3x3Rev);

        PrecipitationDynamicsSample precipitation = EvaluatePrecipitationIntoCache(
            cache, px, pz, elevAsl, canopyShadeFrac,
            env.AmbientTempC, env.RelativeHumidityFrac,
            localWind.SpeedMps, microShelter.TurbulenceIntensityFrac, snowSupport.SnowDepthMeters);

        return new WeatherWindSnapshot(
            localWind,
            microShelter,
            env,
            snowSupport,
            precipitation,
            cache.HasSnowSpatialCache,
            cache.CachedSnowX,
            cache.CachedSnowZ,
            cache.CachedSnowCellsRevision,
            cache.CachedSnowWaterObstacleRevision,
            cache.CachedSnowOverride,
            cache.CachedSnowSnowpackRevision,
            cache.CachedSnowResetRevision,
            cache.CachedSnowFlatSweM,
            cache.CachedSnowCanopyShade,
            cache.CachedSnowSpringMeltFrac,
            cache.CachedSnowSimTimeSec,
            cache.CachedSnowBaseM,
            cache.CachedSnowTopoDrift,
            cache.CachedSnowCanopyWellMult,
            cache.CachedSnowObsDriftMult,
            cache.CachedSnowMaxWeakness,
            cache.HasSnowSupportEval,
            cache.LastSnowSupportAirTempC,
            cache.LastSnowSupportSpringMeltFrac,
            cache.LastSnowSupportBodyMassKg,
            cache.LastSnowSupportPackKg,
            cache.LastSnowSupportHandCarryKg,
            cache.LastSnowSupportLoadKg,
            cache.LastSnowSupportBulkDensityKgPerM3);
    }

    private void SampleSlopeSolarComponentsFrac(
        Fraction normalX,
        Fraction normalY,
        Fraction normalZ,
        Fraction sunDirX,
        Fraction sunDirY,
        Fraction sunDirZ,
        Meter elevAslMeters,
        out Fraction directSlopeWPerM2,
        out Fraction diffuseSlopeWPerM2,
        out Fraction globalHorizontalWPerM2)
    {
        if (sunDirY <= Fraction.Zero)
        {
            directSlopeWPerM2 = Fraction.Zero;
            diffuseSlopeWPerM2 = Fraction.Zero;
            globalHorizontalWPerM2 = Fraction.Zero;
            return;
        }

        Fraction slopeTotal = Weather.SampleSlopeSolarIrradiance(normalX, normalY, normalZ, elevAslMeters).WPerM2();
        globalHorizontalWPerM2 = Weather.SampleSlopeSolarIrradiance(Fraction.Zero, Fraction.One, Fraction.Zero, elevAslMeters).WPerM2();

        // Anti-sun vertical normal has cosInc = 0 and skyViewFrac = 0.5, isolating diffuseHorizontal exactly.
        Fraction hLen = (sunDirX * sunDirX + sunDirZ * sunDirZ).Sqrt();
        Fraction antiX = hLen > Fraction.Of(1e-4) ? -sunDirX / hLen : Fraction.One;
        Fraction antiZ = hLen > Fraction.Of(1e-4) ? -sunDirZ / hLen : Fraction.Zero;
        Fraction diffuseHorizontal = Fraction.Of(2.0)
            * Weather.SampleSlopeSolarIrradiance(antiX, Fraction.Zero, antiZ, elevAslMeters).WPerM2();
        Fraction skyViewFrac = Fraction.Of(0.5) * (Fraction.One + normalY.LimitTo(Fraction.Of(-1.0), Fraction.One));
        diffuseSlopeWPerM2 = diffuseHorizontal * skyViewFrac;
        directSlopeWPerM2 = Fraction.Max(Fraction.Zero, slopeTotal - diffuseSlopeWPerM2);
    }

    private PrecipitationDynamicsSample EvaluatePrecipitationIntoCache(
        WeatherWindEvalCache cache,
        Meter px,
        Meter pz,
        Meter elevAsl,
        Fraction canopyShelterFrac,
        TempC airTempC,
        Fraction rh,
        SpeedMps localWind,
        Fraction turbIntensity,
        Meter snowDepth)
    {
        PrecipRateMmPerHour precipRate = PrecipRateMmPerHour.MmPerHour(
            Weather.SampleAt(px, pz, elevAsl, WorldTimeSeconds.Seconds(Weather.SimTimeSeconds.Seconds())).PrecipRateMmPerHour);

        if (cache.HasPrecipitationEval
            && precipRate == cache.LastPrecipRateMmPerHour
            && airTempC == cache.LastPrecipAirTempC
            && rh == cache.LastPrecipRelativeHumidityFrac
            && localWind == cache.LastPrecipWindSpeedMps
            && turbIntensity == cache.LastPrecipTurbulenceFrac
            && snowDepth == cache.LastPrecipSnowDepthMeters
            && canopyShelterFrac == cache.LastPrecipCanopyShelterFrac)
            return cache.Precipitation;

        PrecipitationDynamicsSample evaluated = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: precipRate,
            airTempC: airTempC,
            relativeHumidityFrac: rh,
            localWindSpeedMps: localWind,
            turbulenceIntensityFrac: turbIntensity,
            groundSnowDepthMeters: snowDepth,
            canopyShelterFrac: canopyShelterFrac);

        cache.HasPrecipitationEval = true;
        cache.LastPrecipRateMmPerHour = precipRate;
        cache.LastPrecipAirTempC = airTempC;
        cache.LastPrecipRelativeHumidityFrac = rh;
        cache.LastPrecipWindSpeedMps = localWind;
        cache.LastPrecipTurbulenceFrac = turbIntensity;
        cache.LastPrecipSnowDepthMeters = snowDepth;
        cache.LastPrecipCanopyShelterFrac = canopyShelterFrac;
        cache.Precipitation = evaluated;
        return evaluated;
    }

    private EnvironmentState ComputeDynamicEnvironment(
        Meter px,
        Meter pz,
        Meter elevAsl,
        Fraction nx,
        Fraction ny,
        Fraction nz,
        SpeedMps localWindSpeedMps,
        Fraction? solarOverrideWPerM2,
        TempC weatherTempOffsetC)
    {
        WorldTimeSeconds nowT = WorldTimeSeconds.Seconds(Weather.SimTimeSeconds.Seconds());
        RockiesWeatherSample sample = Weather.SampleAt(px, pz, elevAsl, nowT, nx, ny, nz);
        EnvironmentState env = Weather.SampleEnvironmentAt(px, pz, elevAsl, nx, ny, nz);
        env = env with
        {
            WindSpeedMps = localWindSpeedMps,
            SolarRadiationWPerM2 = solarOverrideWPerM2 ?? env.SolarRadiationWPerM2,
            ElevationAslMeters = elevAsl,
            StationPressureKpa = sample.StationPressureKpa,
        };
        if (weatherTempOffsetC != TempC.C(0.0))
        {
            TempC adjustedTemp = env.AmbientTempC + weatherTempOffsetC.Celsius();
            env = env with
            {
                AmbientTempC = adjustedTemp,
                StationPressureKpa = RockiesWeatherModel.ComputeStationPressureKpa(
                    sample.SeaLevelPressureKpa, elevAsl, adjustedTemp),
            };
        }
        return env;
    }

    private void AppendPlayerDynamicWaterObstacles(
        Meter centerXMeters,
        Meter centerZMeters,
        Meter searchRadiusMeters,
        in DynamicWaterObstacleSnapshot waterObstacles,
        List<MicroObstacle> destination)
    {
        Fraction cx = centerXMeters.Meters();
        Fraction cz = centerZMeters.Meters();
        Fraction r = searchRadiusMeters.Meters();
        Fraction radiusSq = r * r;
        Fraction half = Fraction.Of(0.5);
        Fraction two = Fraction.Of(2.0);
        Fraction minLogLen = Fraction.Of(0.25);
        Fraction minLogDiam = Fraction.Of(0.15);
        Fraction minBoulderDiam = Fraction.Of(0.25);
        Fraction minBoulderHeight = Fraction.Of(0.15);

        DynamicWaterLogObstacle[] logs = waterObstacles.Logs;
        for (int i = 0; i < logs.Length; i++)
        {
            DynamicWaterLogObstacle log = logs[i];
            if (log.SourceTag != 0)
                continue;

            Fraction sx = log.StartXMeters.Meters();
            Fraction sz = log.StartZMeters.Meters();
            Fraction ex = log.EndXMeters.Meters();
            Fraction ez = log.EndZMeters.Meters();
            Fraction mx = half * (sx + ex);
            Fraction mz = half * (sz + ez);
            Fraction dx = mx - cx;
            Fraction dz = mz - cz;
            if (dx * dx + dz * dz > radiusSq)
                continue;

            Fraction segX = ex - sx;
            Fraction segZ = ez - sz;
            Fraction lengthM = Fraction.Max(minLogLen, (segX * segX + segZ * segZ).Sqrt());
            Fraction diamM = Fraction.Max(minLogDiam, log.RadiusMeters.Meters() * two);
            Meter mxM = Meter.Meters(mx);
            Meter mzM = Meter.Meters(mz);
            Meter bareBaseY = Meter.Meters(log.CenterYMeters.Meters() - half * diamM);
            Meter snowLiftM = MicroShelterField.ComputeSnowSurfaceDepthMeters(
                Terrain, Weather, mxM, mzM, bareBaseY);
            AngleRad yawRad = AngleRad.Atan2(-segZ, segX);

            destination.Add(new MicroObstacle(
                mxM,
                mzM,
                bareBaseY + snowLiftM,
                Meter.Meters(diamM),
                Meter.Meters(lengthM),
                Meter.Meters(diamM),
                yawRad,
                Fraction.Zero,
                Fraction.Of(0.18)));
        }

        DynamicWaterBoulderObstacle[] boulders = waterObstacles.Boulders;
        for (int i = 0; i < boulders.Length; i++)
        {
            DynamicWaterBoulderObstacle boulder = boulders[i];
            if (boulder.SourceTag != 0)
                continue;

            Fraction dx = (boulder.CenterXMeters - centerXMeters).Meters();
            Fraction dz = (boulder.CenterZMeters - centerZMeters).Meters();
            if (dx * dx + dz * dz > radiusSq)
                continue;

            Meter diamM = Meter.Meters(Fraction.Max(minBoulderDiam, boulder.RadiusMeters.Meters() * two));
            Meter heightM = Meter.Meters(Fraction.Max(minBoulderHeight, boulder.HeightMeters.Meters()));
            Meter snowLift = MicroShelterField.ComputeSnowSurfaceDepthMeters(
                Terrain, Weather, boulder.CenterXMeters, boulder.CenterZMeters, boulder.BaseBedMeters);
            destination.Add(new MicroObstacle(
                boulder.CenterXMeters,
                boulder.CenterZMeters,
                boulder.BaseBedMeters + snowLift,
                diamM,
                diamM,
                heightM,
                AngleRad.Zero,
                Fraction.Zero,
                Fraction.Of(0.22)));
        }
    }

    /// <summary>Estimates local canopy shade fraction [0, 1] at (<paramref name="xMeters"/>, <paramref name="zMeters"/>) from real cell-owned ecohydrology trees and committed cell features.</summary>
    public Fraction EstimateLocalCanopyShadeFracAt(Meter xMeters, Meter zMeters)
    {
        Terrain.SampleSite(xMeters, zMeters, out Meter localElev, out _, out _, out string surface);
        return EstimateLocalCanopyShadeFrac(xMeters, zMeters, localElev, surface);
    }

    private int ComputeLocal3x3CellRevision(Meter xMeters, Meter zMeters)
    {
        CellCoord center = CellCoord.FromWorld(xMeters, zMeters);
        int rev = 0;
        for (int cz = -1; cz <= 1; cz++)
        {
            for (int cx = -1; cx <= 1; cx++)
            {
                int subX = center.CellX + cx;
                int subZ = center.CellZ + cz;
                var coord = new CellCoord(subX, subZ);
                if (Cells.TryGet(coord, out CellState? cell) && cell is not null)
                {
                    rev = unchecked(rev * 31 + cell.Version * 17 + cell.EcoFeatureRevision);
                }
                if (Terrain.HasEcohydrologyCell(subX, subZ))
                {
                    int ecoRev = Terrain.GetCellFeatures(subX, subZ, materializeIfCompacted: false).CellFeatureRevision;
                    rev = unchecked(rev * 31 + ecoRev + 1);
                }
            }
        }
        return rev;
    }

    private Fraction GetCachedLocalCanopyShadeFrac(
        WeatherWindEvalCache cache,
        Meter xMeters, Meter zMeters, Meter localElevMeters, string surfaceName, int local3x3Rev)
    {
        Fraction dx = (xMeters - cache.CachedCanopyX).Meters();
        Fraction dz = (zMeters - cache.CachedCanopyZ).Meters();
        if (cache.HasCanopyShadeCache
            && (dx * dx + dz * dz) < Fraction.Of(0.40 * 0.40)
            && local3x3Rev == cache.CachedCanopyLocalRev
            && string.Equals(surfaceName, cache.CachedCanopySurface, StringComparison.Ordinal))
            return cache.CachedCanopyShadeFrac;

        Fraction val = EstimateLocalCanopyShadeFrac(xMeters, zMeters, localElevMeters, surfaceName);
        cache.HasCanopyShadeCache = true;
        cache.CachedCanopyX = xMeters;
        cache.CachedCanopyZ = zMeters;
        cache.CachedCanopyLocalRev = local3x3Rev;
        cache.CachedCanopySurface = surfaceName;
        cache.CachedCanopyShadeFrac = val;
        return val;
    }

    private Fraction EstimateLocalCanopyShadeFrac(Meter xMeters, Meter zMeters, Meter localElevMeters, string surfaceName)
    {
        Fraction treeShade = Fraction.Zero;
        CellCoord centerCoord = CellCoord.FromWorld(xMeters, zMeters);
        Fraction f5_2 = Fraction.Of(5.2);
        Fraction f4_2 = Fraction.Of(4.2);
        Fraction f2_5 = Fraction.Of(2.5);
        Fraction f0_65 = Fraction.Of(0.65);
        Fraction f0_35 = Fraction.Of(0.35);

        for (int cz = -1; cz <= 1; cz++)
        {
            for (int cx = -1; cx <= 1; cx++)
            {
                int subX = centerCoord.CellX + cx;
                int subZ = centerCoord.CellZ + cz;
                var coord = new CellCoord(subX, subZ);
                if (Cells.TryGet(coord, out CellState? cell) && cell is not null)
                {
                    // Strictly read-only query: never mutate WorldCellStore on Weather-Wind worker threads.
                    List<WorldFeature> features = cell.Features;
                    for (int i = 0; i < features.Count; i++)
                    {
                        WorldFeature f = features[i];
                        if (f.Kind != FeatureKind.ConiferTree && f.Kind != FeatureKind.DeciduousTree)
                            continue;
                        Fraction live = (Fraction.One - f.DeadnessFrac).Limit01();
                        if (live <= Fraction.Of(0.05))
                            continue;
                        Fraction dx = (f.XMeters - xMeters).Meters();
                        Fraction dz = (f.ZMeters - zMeters).Meters();
                        Fraction dSq = dx * dx + dz * dz;
                        Fraction r = f.Kind == FeatureKind.ConiferTree ? f5_2 : f4_2;
                        Fraction rSq = r * r;
                        if (dSq < rSq * f2_5)
                        {
                            Fraction w = f.Kind == FeatureKind.ConiferTree ? f0_65 : f0_35;
                            treeShade = treeShade + w * live * (-(dSq / rSq)).Exp();
                        }
                    }
                }
                else if (Terrain.HasEcohydrologyCell(subX, subZ))
                {
                    EcoCellFeaturesView view = Terrain.GetCellFeatures(subX, subZ, materializeIfCompacted: false);
                    ReadOnlySpan<EcoTree> ecoTrees = view.Trees.Span;
                    for (int i = 0; i < ecoTrees.Length; i++)
                    {
                        ref readonly EcoTree t = ref ecoTrees[i];
                        if (t.IsDead)
                            continue;
                        bool isConifer = t.Guild is PlantGuild.SubalpineConifer or PlantGuild.MontanePine;
                        Fraction dx = (t.XMeters - xMeters).Meters();
                        Fraction dz = (t.ZMeters - zMeters).Meters();
                        Fraction dSq = dx * dx + dz * dz;
                        Fraction r = isConifer ? f5_2 : f4_2;
                        Fraction rSq = r * r;
                        if (dSq < rSq * f2_5)
                        {
                            Fraction phen = isConifer ? Fraction.One : view.PhenologyFrac.Max(Fraction.Of(0.20));
                            Fraction w = (isConifer ? f0_65 : f0_35) * phen;
                            treeShade = treeShade + w * (-(dSq / rSq)).Exp();
                        }
                    }
                }
            }
        }

        Meter elevAsl = Terrain.Geology.SampleEffectiveAslMeters(localElevMeters);
        Fraction treelineGate = Fraction.One - ((elevAsl - Meter.Create(3380.0)) / Meter.Create(170.0)).Limit01();
        Fraction surfaceBase = surfaceName switch
        {
            "dirt" => Fraction.Of(0.55) * treelineGate,
            "grass" => Fraction.Of(0.08) * treelineGate,
            _ => Fraction.Zero,
        };

        return Fraction.Max(surfaceBase, treeShade).Limit01();
    }

    private void ExecuteStep(WorldSeconds step, bool observed = false)
    {
        if (UseDynamicWeather && !observed)
        {
            // Advance once. Worker timing cannot change the inputs to physiology.
            var (x, z) = ProjectedPositionMeters;
            ObserveCurrentWeather(Second.Seconds(step.Seconds()), x, z, wait: true);
        }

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

            if (UseDynamicWeather)
                RecordSnowFootstepsAlongSegment(oldX, oldZ, nextX, nextZ, horizDist, State.ElapsedSeconds + step);
        }

        if (UseDynamicWeather && SnowTracks.ActiveTrackCount > 0)
        {
            _snowTrackStepAccumSec += Second.Seconds(step.Seconds());
            if (_snowTrackStepAccumSec >= Second.Create(2.0))
            {
                SnowTracks.Step(_snowTrackStepAccumSec, Terrain, Weather, Cells, WeatherTempOffsetC);
                _snowTrackStepAccumSec = Second.Zero;
            }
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

    private SimContext Context(string surface, HourOfDay phase)
    {
        (TerrainMultiplier? terrainOverride, SpeedMps? maxSpeedOverride) = ActiveSnowLocomotionOverrides();
        return new()
        {
            FoodFraction = FoodFraction,
            AmbientHydration = AmbientHydration,
            Environment = Environment,
            SurfaceName = surface,
            Sleeping = IsSleeping,
            HourOfDay = phase,
            OverrideTerrainMultiplier = terrainOverride,
            OverrideMaxSpeedMps = maxSpeedOverride,
        };
    }

    private (TerrainMultiplier? TerrainMult, SpeedMps? MaxSpeedMps) ActiveSnowLocomotionOverrides()
    {
        if (!UseDynamicWeather || CurrentSnowSupport.SnowDepthMeters < Meter.Create(0.02))
            return (null, null);

        // Probe half a stride ahead along travel heading so breaking virgin snow never self-relieves
        // from the trailing footprint just stamped behind the survivor [D].
        Meter probeOffset = Moves ? Meter.Create(0.35) : Meter.Zero; // [D]
        Meter probeX = State.PositionXMeters + probeOffset * _moveDirX;
        Meter probeZ = State.PositionZMeters + probeOffset * _moveDirZ;
        Fraction packedTrailFrac = SnowTracks.SamplePackedTrailReliefFrac(probeX, probeZ);
        Meter effSinkageMeters = Meter.Max(
            Meter.Zero,
            CurrentSnowSupport.BootSinkageMeters * (Fraction.One - Fraction.Of(0.65) * packedTrailFrac));

        TerrainMultiplier terrainMult = packedTrailFrac > Fraction.Of(1e-6)
            ? SnowpackPhysics.ComputeSnowTerrainMultiplier(effSinkageMeters)
            : CurrentSnowSupport.PandolfTerrainMultiplier;
        SpeedMps maxSpeedMps = SnowpackPhysics.ComputeSnowKinematicMaxSpeedMps(
            effSinkageMeters, _mainEvalCache.LastSnowSupportBulkDensityKgPerM3);
        return (terrainMult, maxSpeedMps);
    }

    private void RecordSnowFootstepsAlongSegment(
        Meter oldX,
        Meter oldZ,
        Meter nextX,
        Meter nextZ,
        Meter horizDist,
        WorldSeconds worldTimeAtEnd)
    {
        Meter snowDepth = CurrentSnowSupport.SnowDepthMeters;
        Meter sinkage = CurrentSnowSupport.BootSinkageMeters;
        if (snowDepth < Meter.Create(0.02) || sinkage < Meter.Create(0.005))
        {
            _strideAccumMeters = Meter.Zero;
            return;
        }

        Fraction stepHorizM = horizDist.Meters();
        if (stepHorizM <= Fraction.Of(1e-6))
            return;

        // Stride length shortens in deep snow sinkage (Richmond et al. 2015, 2019) [D].
        Fraction sinkageM = sinkage.Meters();
        Fraction baseStrideLengthM = (Fraction.Of(0.74) - Fraction.Of(0.40) * sinkageM)
            .LimitTo(Fraction.Of(0.44), Fraction.Of(0.78));
        // Postholing breaks regular marching cadence above 0.12 m sinkage [D].
        Fraction instability = ModelMath.SmoothStep(Fraction.Of(0.12), Fraction.Of(0.45), sinkageM);
        AngleRad yawRad = AngleRad.Atan2(-_moveDirX, -_moveDirZ);
        Fraction rightX = -_moveDirZ;
        Fraction rightZ = _moveDirX;
        Meter dxMove = nextX - oldX;
        Meter dzMove = nextZ - oldZ;

        DensityKgPerM3 bulkDensity = DensityKgPerM3.KgPerM3(Weather.ComputeSnowBulkDensityKgPerM3(
            CurrentSnowSupport.SnowDepthMeters, Weather.DayOfYear, Environment.AmbientTempC));

        _strideAccumMeters += horizDist;
        Fraction halfStance = Fraction.Of(0.11);
        while (true)
        {
            Fraction strideJitterFrac = instability > Fraction.Zero
                ? Fraction.Of(0.18) * instability * StepHashSigned(_snowStepCounter, Terrain.Seed, 0, 0x1A2B3C4Du)
                : Fraction.Zero;
            Meter strideLengthM = Meter.Meters(baseStrideLengthM * (Fraction.One + strideJitterFrac));
            if (_strideAccumMeters < strideLengthM)
                break;

            _strideAccumMeters -= strideLengthM;
            Fraction backFrac = (_strideAccumMeters.Meters() / stepHorizM).Limit01();
            Meter cx = nextX - dxMove * backFrac;
            Meter cz = nextZ - dzMove * backFrac;

            int cellX = (int)(cx.Meters() * Fraction.Of(10.0)).RoundToLong();
            int cellZ = (int)(cz.Meters() * Fraction.Of(10.0)).RoundToLong();
            Fraction lateralWobbleM = instability > Fraction.Zero
                ? Fraction.Of(0.065) * instability * StepHashSigned(_snowStepCounter, cellX, cellZ, 0x2F4E6D8Bu)
                : Fraction.Zero;
            Meter lateralOffset = Meter.Meters((_nextFootIsRight ? halfStance : -halfStance) + lateralWobbleM); // [D] half stance width + posthole balance wobble
            Meter fx = cx + lateralOffset * rightX;
            Meter fz = cz + lateralOffset * rightZ;

            AngleRad yawSplay = instability > Fraction.Zero
                ? AngleRad.Radians(Fraction.Of(0.26) * instability * StepHashSigned(_snowStepCounter, cellX, cellZ, 0x3A5C7E91u))
                : AngleRad.Zero;
            AngleRad stepYaw = yawRad + yawSplay;

            SnowSupportSample stepSupport = CurrentSnowSupport;
            if (instability > Fraction.Zero)
            {
                Fraction depthHash = StepHashSigned(_snowStepCounter, cellX, cellZ, 0x4B6D8FA3u);
                Fraction depthJitter = Fraction.One + Fraction.Of(0.18) * instability * depthHash;
                Meter modulatedSinkage = (sinkage * depthJitter).LimitTo(Meter.Create(0.005), snowDepth);
                stepSupport = CurrentSnowSupport with { BootSinkageMeters = modulatedSinkage };
            }

            SnowTracks.StampFootstep(
                fx,
                fz,
                stepYaw,
                _nextFootIsRight,
                stepSupport,
                bulkDensity,
                worldTimeAtEnd);
            _nextFootIsRight = !_nextFootIsRight;
            _snowStepCounter++;
        }
    }

    private static readonly Fraction StepHashScaleFrac = Fraction.Of(1.0 / (1UL << 53));

    private static Fraction StepHashSigned(long stepIndex, int coordA, int coordB, uint channelSalt)
    {
        unchecked
        {
            ulong h = (ulong)stepIndex * 0x9E3779B97F4A7C15UL;
            h ^= (ulong)(uint)coordA * 0xBF58476D1CE4E5B9UL;
            h ^= (ulong)(uint)coordB * 0x94D049BB133111EBUL;
            h ^= (ulong)channelSalt * 0xD6E8FEB86659FD93UL;
            h = (h ^ (h >> 30)) * 0xBF58476D1CE4E5B9UL;
            h = (h ^ (h >> 27)) * 0x94D049BB133111EBUL;
            h ^= h >> 31;
            Fraction unit = Fraction.Of(h >> 11) * StepHashScaleFrac;
            return unit * Fraction.Of(2.0) - Fraction.One;
        }
    }

    private Meter SampleAuthoritativeSnowDepthMeters(
        Meter px,
        Meter pz,
        Meter elevAsl,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac,
        Fraction canopyShadeFrac)
    {
        if (Weather.Override == RockiesWeatherOverride.Auto
            && Terrain.TrySampleWatershedSnowSweMeters(px, pz, out Meter wsSwe))
        {
            if (wsSwe <= Meter.Create(1e-5))
                return Meter.Zero;

            TempC airTemp = Weather.SampleAt(
                px, pz, elevAsl,
                WorldTimeSeconds.Seconds(Weather.SimTimeSeconds.Seconds()),
                normalXFrac, normalYFrac, normalZFrac).AirTempC;
            Meter flatLutSwe = Weather.SampleSnowSweMeters(elevAsl, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero);
            Meter aspectLutSwe = Weather.SampleSnowSweMeters(
                elevAsl, normalXFrac, normalYFrac, normalZFrac, canopyShadeFrac);
            Fraction aspectCanopyMod = flatLutSwe > Meter.Create(1e-5)
                ? (aspectLutSwe.Meters() / flatLutSwe.Meters()).LimitTo(Fraction.Of(0.15), Fraction.Of(1.65))
                : Fraction.One;
            Meter modulatedSwe = wsSwe * aspectCanopyMod;
            Meter estDepth = modulatedSwe * Fraction.Of(3.5);
            Fraction bulkDensityFrac = Fraction.Max(
                Fraction.Of(85.0),
                Weather.ComputeSnowBulkDensityKgPerM3(estDepth, Weather.DayOfYear, airTemp));
            return Meter.Meters(modulatedSwe.Meters() * (Fraction.Of(1000.0) / bulkDensityFrac));
        }

        return MicroShelterField.ComputeSnowDepthFromSweMeters(
            Weather, elevAsl, normalXFrac, normalYFrac, normalZFrac, canopyShadeFrac);
    }

    private SnowSupportSample EvaluateSnowSupportIntoCache(
        WeatherWindEvalCache cache,
        in WeatherWindRequest req,
        Meter localElev,
        Meter elevAsl,
        in WaterSample water,
        Fraction canopyShadeFrac,
        TempC localAirTempC,
        Fraction localSolarWPerM2,
        Meter flatSweSample,
        Second simTime,
        int local3x3Rev)
    {
        Meter px = req.Px;
        Meter pz = req.Pz;
        Fraction springMeltFrac = ComputeSpringMeltFrac(localAirTempC, localSolarWPerM2);
        Fraction snowDx = (px - cache.CachedSnowX).Meters();
        Fraction snowDz = (pz - cache.CachedSnowZ).Meters();
        int waterObsRev = req.WaterObstacles.ObstacleRevision;

        bool needSpatialRecompute = !cache.HasSnowSpatialCache
            || (snowDx * snowDx + snowDz * snowDz) >= Fraction.One
            || local3x3Rev != cache.CachedSnowCellsRevision
            || waterObsRev != cache.CachedSnowWaterObstacleRevision
            || Weather.Override != cache.CachedSnowOverride
            || (simTime == cache.CachedSnowSimTimeSec && Weather.SnowpackRevision != cache.CachedSnowSnowpackRevision)
            || Weather.ResetRevision != cache.CachedSnowResetRevision
            || (flatSweSample - cache.CachedSnowFlatSweM).Meters().Abs() >= Fraction.Of(0.005)
            || (canopyShadeFrac - cache.CachedSnowCanopyShade).Abs() >= Fraction.Of(0.02)
            || (springMeltFrac - cache.CachedSnowSpringMeltFrac).Abs() >= Fraction.Of(0.02)
            || simTime < cache.CachedSnowSimTimeSec
            || (simTime - cache.CachedSnowSimTimeSec).Seconds().Abs() >= Fraction.Of(300.0);

        if (needSpatialRecompute)
        {
            Meter baseSnowMeters;
            if (Weather.Override == RockiesWeatherOverride.Auto
                && Terrain.TrySampleWatershedSnowSweMeters(px, pz, out Meter wsSwe))
            {
                if (water.WaterDepthMeters > SnowpackPhysics.OpenWaterSnowMeltDepthMeters || wsSwe <= Meter.Create(1e-5))
                {
                    baseSnowMeters = Meter.Zero;
                }
                else
                {
                    (Fraction dhdxFrac, Fraction dhdzFrac) = Terrain.GradientAt(px, pz);
                    Fraction slopeLenSq = dhdxFrac * dhdxFrac + Fraction.One + dhdzFrac * dhdzFrac;
                    Fraction invSlopeLen = Fraction.One / slopeLenSq.Sqrt();
                    Fraction slopeNx = -dhdxFrac * invSlopeLen;
                    Fraction slopeNy = invSlopeLen;
                    Fraction slopeNz = -dhdzFrac * invSlopeLen;
                    baseSnowMeters = SampleAuthoritativeSnowDepthMeters(px, pz, elevAsl, slopeNx, slopeNy, slopeNz, canopyShadeFrac);
                    if (water.WetnessFrac > Fraction.Zero)
                    {
                        Meter lutFull = MicroShelterField.ComputeSnowDepthFromSweMeters(
                            Weather, elevAsl, slopeNx, slopeNy, slopeNz, Fraction.Zero);
                        if (lutFull > Meter.Create(1e-5))
                        {
                            Meter lutShore = MicroShelterField.ComputeSnowSurfaceDepthMeters(
                                Terrain, Weather, px, pz, localElev);
                            baseSnowMeters = baseSnowMeters * (lutShore.Meters() / lutFull.Meters()).Limit01();
                        }
                    }
                }
            }
            else
            {
                baseSnowMeters = MicroShelterField.ComputeSnowSurfaceDepthMeters(
                    Terrain, Weather, px, pz, localElev);
            }
            Fraction topoDrift = Fraction.One;
            Fraction canopyWellMult = Fraction.One;
            Fraction obstacleWindDriftMult = Fraction.One;
            Fraction maxObstacleWeakness = Fraction.Zero;

            if (baseSnowMeters > Meter.Create(1e-6))
            {
                topoDrift = SnowpackPhysics.ComputeTopographicDriftMultiplierFrac(
                    Terrain, Weather, px, pz, canopyShadeFrac);
                EvaluateLocalSnowFeatureEffects(
                    px, pz, canopyShadeFrac, springMeltFrac, req.WaterObstacles,
                    out canopyWellMult,
                    out obstacleWindDriftMult,
                    out maxObstacleWeakness);
            }
            else
            {
                baseSnowMeters = Meter.Zero;
            }

            cache.HasSnowSpatialCache = true;
            cache.CachedSnowX = px;
            cache.CachedSnowZ = pz;
            cache.CachedSnowCellsRevision = local3x3Rev;
            cache.CachedSnowWaterObstacleRevision = waterObsRev;
            cache.CachedSnowOverride = Weather.Override;
            cache.CachedSnowSnowpackRevision = Weather.SnowpackRevision;
            cache.CachedSnowResetRevision = Weather.ResetRevision;
            cache.CachedSnowFlatSweM = flatSweSample;
            cache.CachedSnowCanopyShade = canopyShadeFrac;
            cache.CachedSnowSpringMeltFrac = springMeltFrac;
            cache.CachedSnowSimTimeSec = simTime;

            cache.CachedSnowBaseM = baseSnowMeters;
            cache.CachedSnowTopoDrift = topoDrift;
            cache.CachedSnowCanopyWellMult = canopyWellMult;
            cache.CachedSnowObsDriftMult = obstacleWindDriftMult;
            cache.CachedSnowMaxWeakness = maxObstacleWeakness;
        }

        LoadKg totalLoadKg = LoadKg.Kg(req.PackKg.Kg() + req.HandCarryKg.Kg());
        bool needEvalRecompute = needSpatialRecompute
            || !cache.HasSnowSupportEval
            || localAirTempC != cache.LastSnowSupportAirTempC
            || springMeltFrac != cache.LastSnowSupportSpringMeltFrac
            || req.BodyMassKg != cache.LastSnowSupportBodyMassKg
            || req.PackKg != cache.LastSnowSupportPackKg
            || req.HandCarryKg != cache.LastSnowSupportHandCarryKg;

        if (needEvalRecompute)
        {
            EvaluateSnowSupportFromSpatialCache(
                cache, localAirTempC, springMeltFrac, req.BodyMassKg, req.PackKg, req.HandCarryKg, totalLoadKg);
        }

        return cache.SnowSupport;
    }

    private SnowSupportSample EvaluateSnowSupportFromSpatialCache(
        WeatherWindEvalCache cache,
        TempC localAirTempC,
        Fraction springMeltFrac,
        MassKg bodyMassKg,
        LoadKg packKg,
        LoadKg handCarryKg,
        LoadKg totalLoadKg)
    {
        SnowSupportSample evaluated;
        if (cache.CachedSnowBaseM <= Meter.Create(1e-6))
        {
            DensityKgPerM3 zeroDensity = DensityKgPerM3.KgPerM3(
                Weather.ComputeSnowBulkDensityKgPerM3(Meter.Zero, Weather.DayOfYear, localAirTempC));
            evaluated = SnowpackPhysics.EvaluateSnowSupport(
                Meter.Zero,
                zeroDensity,
                Fraction.One,
                Fraction.Zero,
                springMeltFrac,
                bodyMassKg,
                totalLoadKg);
            cache.LastSnowSupportBulkDensityKgPerM3 = zeroDensity;
        }
        else
        {
            Fraction emergentDepthMult = (cache.CachedSnowTopoDrift * cache.CachedSnowObsDriftMult * cache.CachedSnowCanopyWellMult)
                .LimitTo(Fraction.Of(0.10), Fraction.Of(2.20));
            Meter localSnowDepthM = cache.CachedSnowBaseM * emergentDepthMult;
            // Wind-slab sintering comes from wind-packed topographic & obstacle drifts (not loose bough unloading).
            Fraction windDriftMultFrac = (cache.CachedSnowTopoDrift * cache.CachedSnowObsDriftMult)
                .LimitTo(Fraction.Of(0.25), Fraction.Of(2.0));
            DensityKgPerM3 bulkDensity = DensityKgPerM3.KgPerM3(
                Weather.ComputeSnowBulkDensityKgPerM3(localSnowDepthM, Weather.DayOfYear, localAirTempC));

            evaluated = SnowpackPhysics.EvaluateSnowSupport(
                localSnowDepthM,
                bulkDensity,
                windDriftMultFrac,
                cache.CachedSnowMaxWeakness,
                springMeltFrac,
                bodyMassKg,
                totalLoadKg);
            cache.LastSnowSupportBulkDensityKgPerM3 = bulkDensity;
        }

        cache.HasSnowSupportEval = true;
        cache.LastSnowSupportAirTempC = localAirTempC;
        cache.LastSnowSupportSpringMeltFrac = springMeltFrac;
        cache.LastSnowSupportBodyMassKg = bodyMassKg;
        cache.LastSnowSupportPackKg = packKg;
        cache.LastSnowSupportHandCarryKg = handCarryKg;
        cache.LastSnowSupportLoadKg = totalLoadKg;
        cache.SnowSupport = evaluated;
        return evaluated;
    }

    private void EvaluateLocalSnowFeatureEffects(
        Meter px,
        Meter pz,
        Fraction canopyShadeFrac,
        Fraction springMeltFrac,
        in DynamicWaterObstacleSnapshot waterObstacles,
        out Fraction canopyWellMult,
        out Fraction obstacleWindDriftMult,
        out Fraction maxObstacleWeakness)
    {
        Fraction windDirX = SnowpackPhysics.PrevailingWinterWindDirXFrac;
        Fraction windDirZ = SnowpackPhysics.PrevailingWinterWindDirZFrac;

        CellCoord centerCoord = CellCoord.FromWorld(px, pz);
        Fraction wellMultF = Fraction.One;
        Fraction driftMultF = Fraction.One;
        Fraction maxWeakF = Fraction.Zero;
        Fraction maxDistSqF = Fraction.Of(17.5 * 17.5);
        Fraction coniferDistF = Fraction.Of(5.5);
        Fraction trunkDistF = Fraction.Of(2.2);
        Fraction half = Fraction.Of(0.5);
        Fraction two = Fraction.Of(2.0);
        Fraction minLogLen = Fraction.Of(0.25);
        Fraction minLogDiam = Fraction.Of(0.15);
        Fraction minBoulderDiam = Fraction.Of(0.25);
        Fraction minBoulderHeight = Fraction.Of(0.15);

        for (int cz = -1; cz <= 1; cz++)
        {
            for (int cx = -1; cx <= 1; cx++)
            {
                int subX = centerCoord.CellX + cx;
                int subZ = centerCoord.CellZ + cz;
                var coord = new CellCoord(subX, subZ);
                if (Cells.TryGet(coord, out CellState? cell) && cell is not null)
                {
                    // Strictly read-only query: never mutate WorldCellStore on Weather-Wind worker threads.
                    List<WorldFeature> features = cell.Features;
                    for (int i = 0; i < features.Count; i++)
                    {
                        WorldFeature f = features[i];
                        Fraction dx = (px - f.XMeters).Meters();
                        Fraction dz = (pz - f.ZMeters).Meters();
                        Fraction distSq = dx * dx + dz * dz;
                        if (distSq > maxDistSqF)
                            continue;

                        Fraction distF = distSq.Sqrt();
                        Meter distM = Meter.Meters(distF);
                        AngleRad yaw = AngleRad.Radians(f.YawRadians);

                        if (f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree)
                        {
                            if (f.Kind == FeatureKind.ConiferTree && distF < coniferDistF)
                            {
                                SnowpackPhysics.ComputeConiferCanopySnowFactors(
                                    f.HeightMeters,
                                    f.ScaleFrac,
                                    f.DeadnessFrac,
                                    distM,
                                    out Fraction deficitFrac,
                                    out Fraction bermFrac);
                                wellMultF = wellMultF * (Fraction.One - deficitFrac + bermFrac).LimitTo(Fraction.Of(0.12), Fraction.Of(1.45));
                            }
                            if (distF < trunkDistF)
                            {
                                Meter trunkR = WorldCellStore.EstimateTreeTrunkClearanceRadiusMeters(f.HeightMeters);
                                Fraction trunkMelt = SnowpackPhysics.ComputeTrunkRadiativeMeltFrac(
                                    trunkR, distM, springMeltFrac);
                                wellMultF = wellMultF * (Fraction.One - Fraction.Of(0.85) * trunkMelt);
                                maxWeakF = Fraction.Max(maxWeakF, trunkMelt);
                            }
                        }
                        else if (MicroShelterField.TryGetFeatureObstacleBounds(f, out FeatureObstacleBounds bounds))
                        {
                            Fraction drift = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
                                px, pz, bounds.CenterXMeters, bounds.CenterZMeters,
                                bounds.WidthMeters, bounds.LengthMeters, bounds.HeightMeters,
                                yaw, bounds.PorosityFrac, windDirX, windDirZ, canopyShadeFrac);
                            driftMultF = (driftMultF * drift).LimitTo(Fraction.Of(0.20), Fraction.Of(2.20));
                            if (distM < bounds.WeaknessCheckRadiusMeters
                                && (bounds.IsRockOrLog || springMeltFrac > Fraction.Zero))
                            {
                                Fraction weak = SnowpackPhysics.EvaluateObstacleSnowWeaknessFrac(
                                    px, pz, bounds.CenterXMeters, bounds.CenterZMeters,
                                    bounds.WidthMeters, bounds.LengthMeters, bounds.HeightMeters,
                                    yaw, bounds.IsRockOrLog, springMeltFrac);
                                maxWeakF = Fraction.Max(maxWeakF, weak);
                            }
                        }
                    }
                }
                else if (Terrain.HasEcohydrologyCell(subX, subZ))
                {
                    EcoCellFeaturesView view = Terrain.GetCellFeatures(subX, subZ, materializeIfCompacted: false);
                    ReadOnlySpan<EcoTree> ecoTrees = view.Trees.Span;
                    for (int i = 0; i < ecoTrees.Length; i++)
                    {
                        ref readonly EcoTree t = ref ecoTrees[i];
                        Fraction dx = (px - t.XMeters).Meters();
                        Fraction dz = (pz - t.ZMeters).Meters();
                        Fraction distSq = dx * dx + dz * dz;
                        if (distSq > maxDistSqF)
                            continue;
                        Fraction distF = distSq.Sqrt();
                        if (distF < coniferDistF && !t.IsDead && t.Guild is PlantGuild.SubalpineConifer or PlantGuild.MontanePine)
                        {
                            SnowpackPhysics.ComputeEcoTreeCanopySnowFactors(
                                in t, Meter.Meters(distF), out Fraction deficitFrac, out Fraction bermFrac);
                            wellMultF = wellMultF * (Fraction.One - deficitFrac + bermFrac).LimitTo(Fraction.Of(0.12), Fraction.Of(1.45));
                        }
                        if (distF < trunkDistF)
                        {
                            Meter trunkR = WorldCellStore.EstimateTreeTrunkClearanceRadiusMeters(t.HeightMeters);
                            Fraction trunkMelt = SnowpackPhysics.ComputeTrunkRadiativeMeltFrac(
                                trunkR, Meter.Meters(distF), springMeltFrac);
                            wellMultF = wellMultF * (Fraction.One - Fraction.Of(0.85) * trunkMelt);
                            maxWeakF = Fraction.Max(maxWeakF, trunkMelt);
                        }
                    }

                    ReadOnlySpan<EcoFallenLog> ecoLogs = view.FallenLogs.Span;
                    for (int i = 0; i < ecoLogs.Length; i++)
                    {
                        ref readonly EcoFallenLog lg = ref ecoLogs[i];
                        Fraction dx = (px - lg.XMeters).Meters();
                        Fraction dz = (pz - lg.ZMeters).Meters();
                        if (dx * dx + dz * dz > maxDistSqF)
                            continue;
                        Meter diam = Meter.Max(Meter.Create(0.18), lg.RadiusMeters * two);
                        Fraction drift = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
                            px, pz, lg.XMeters, lg.ZMeters, diam, lg.LengthMeters, diam,
                            lg.FallYawRad, Fraction.Of(0.05), windDirX, windDirZ, canopyShadeFrac);
                        driftMultF = (driftMultF * drift).LimitTo(Fraction.Of(0.20), Fraction.Of(2.20));
                        Fraction weak = SnowpackPhysics.EvaluateObstacleSnowWeaknessFrac(
                            px, pz, lg.XMeters, lg.ZMeters, diam, lg.LengthMeters, diam,
                            lg.FallYawRad, isRockOrLog: true, springMeltFrac);
                        maxWeakF = Fraction.Max(maxWeakF, weak);
                    }
                }
            }
        }

        DynamicWaterLogObstacle[] dynLogs = waterObstacles.Logs;
        for (int i = 0; i < dynLogs.Length; i++)
        {
            DynamicWaterLogObstacle log = dynLogs[i];
            if (log.SourceTag != 0) continue;
            Fraction sx = log.StartXMeters.Meters();
            Fraction sz = log.StartZMeters.Meters();
            Fraction ex = log.EndXMeters.Meters();
            Fraction ez = log.EndZMeters.Meters();
            Fraction mx = half * (sx + ex);
            Fraction mz = half * (sz + ez);
            Fraction dx = px.Meters() - mx;
            Fraction dz = pz.Meters() - mz;
            if (dx * dx + dz * dz > maxDistSqF) continue;
            Fraction segX = ex - sx;
            Fraction segZ = ez - sz;
            Meter lenM = Meter.Meters(Fraction.Max(minLogLen, (segX * segX + segZ * segZ).Sqrt()));
            Meter diamM = Meter.Meters(Fraction.Max(minLogDiam, log.RadiusMeters.Meters() * two));
            AngleRad yawRad = AngleRad.Atan2(-segZ, segX);
            Fraction weak = SnowpackPhysics.EvaluateObstacleSnowWeaknessFrac(
                px, pz, Meter.Meters(mx), Meter.Meters(mz), diamM, lenM, diamM,
                yawRad, isRockOrLog: true, springMeltFrac);
            maxWeakF = Fraction.Max(maxWeakF, weak);
        }

        DynamicWaterBoulderObstacle[] dynBoulders = waterObstacles.Boulders;
        for (int i = 0; i < dynBoulders.Length; i++)
        {
            DynamicWaterBoulderObstacle boulder = dynBoulders[i];
            if (boulder.SourceTag != 0) continue;
            Fraction dx = (px - boulder.CenterXMeters).Meters();
            Fraction dz = (pz - boulder.CenterZMeters).Meters();
            if (dx * dx + dz * dz > maxDistSqF) continue;
            Meter diamM = Meter.Meters(Fraction.Max(minBoulderDiam, boulder.RadiusMeters.Meters() * two));
            Meter heightM = Meter.Meters(Fraction.Max(minBoulderHeight, boulder.HeightMeters.Meters()));
            Fraction weak = SnowpackPhysics.EvaluateObstacleSnowWeaknessFrac(
                px, pz, boulder.CenterXMeters, boulder.CenterZMeters, diamM, diamM, heightM,
                AngleRad.Zero, isRockOrLog: true, springMeltFrac);
            maxWeakF = Fraction.Max(maxWeakF, weak);
        }

        canopyWellMult = wellMultF;
        obstacleWindDriftMult = driftMultF;
        maxObstacleWeakness = maxWeakF;
    }

    private static Fraction ComputeSpringMeltFrac(TempC airTempC, Fraction solarWPerM2)
    {
        Fraction tempF = airTempC.Celsius();
        Fraction tempMelt = ModelMath.SmoothStep(Fraction.Of(-0.5), Fraction.Of(4.5), tempF);
        Fraction solarMelt = ModelMath.SmoothStep(Fraction.Of(180.0), Fraction.Of(620.0), solarWPerM2)
            * ModelMath.SmoothStep(Fraction.Of(-4.0), Fraction.One, tempF);
        return Fraction.Max(tempMelt, Fraction.Of(0.70) * solarMelt).Limit01();
    }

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
            string? wakeReason = body.Thermal.LastShiveringWatts >= PowerW.W(Fraction.Of(80.0))
                ? "woke up shivering hard from the cold"
                : body.Thermal.CoreTempC <= ThermalState.WakeColdInterruptC
                    ? "woke up dangerously cold"
                    : body.Thermal.CoreTempC >= ThermalState.WakeHeatInterruptC
                        ? "woke up overheated and drenched in sweat"
                        : null;
            if (wakeReason is not null)
            {
                Record(wakeReason, State.ElapsedSeconds);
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
        if (UseDynamicWeather)
        {
            LoadKg totalLoadKg = LoadKg.Kg(_packKg.Kg() + _handCarryKg.Kg());
            if (!_mainEvalCache.HasSnowSupportEval || totalLoadKg != _mainEvalCache.LastSnowSupportLoadKg)
            {
                if (_mainEvalCache.HasSnowSpatialCache)
                {
                    Fraction springMeltFrac = ComputeSpringMeltFrac(Environment.AmbientTempC, Environment.SolarRadiationWPerM2);
                    CurrentSnowSupport = EvaluateSnowSupportFromSpatialCache(
                        _mainEvalCache,
                        Environment.AmbientTempC,
                        springMeltFrac,
                        _body.State.BodyMassKg,
                        _packKg,
                        _handCarryKg,
                        totalLoadKg);
                }
                else
                {
                    SyncDynamicEnvironment();
                }
            }
        }

        string surf = Terrain.SurfaceAt(State.PositionXMeters, State.PositionZMeters);
        GradePct grade = Moves
            ? Terrain.GradeAlong(State.PositionXMeters, State.PositionZMeters, _moveDirX, _moveDirZ)
            : GradePct.Pct(0.0);
        _refusalReason = CurrentRefusalReason(grade);
        (TerrainMultiplier? terrainOverride, SpeedMps? maxSpeedOverride) = ActiveSnowLocomotionOverrides();
        (SpeedMps pace, PowerW effort) =
            IsSleeping || (!Moves && _handCarryKg <= LoadKg.Zero)
            || !string.IsNullOrEmpty(_refusalReason)
                ? (SpeedMps.Zero, PowerW.Zero)
                : _body.EstimateLocomotion(_askedPaceMps, grade, _packKg,
                    _handCarryKg, surf, AdvancedPhase, terrainOverride, maxSpeedOverride);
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
    public (Meter XMeters, Meter ZMeters) ProjectedPositionMeters => ProjectAt(State.PendingSeconds);

    private (Meter XMeters, Meter ZMeters) ProjectAt(WorldSeconds pending)
    {
        if (pending <= WorldSeconds.Zero
            || _creditedSpeed <= SpeedMps.Zero || !Moves)
            return (State.PositionXMeters, State.PositionZMeters);
        WorldSeconds toEvent = TimeToNextEvent();
        WorldSeconds bounded = toEvent < pending ? toEvent : pending;
        Meter pathDist = _creditedSpeed * bounded;
        Fraction slopeFrac = _lastStepGrade.Fraction();
        Meter horizDist = Meter.Meters(
            pathDist.Meters() / (Fraction.One + slopeFrac * slopeFrac).Sqrt());
        Meter px = State.PositionXMeters + horizDist * _moveDirX;
        Meter pz = State.PositionZMeters + horizDist * _moveDirZ;
        return (px, pz);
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
