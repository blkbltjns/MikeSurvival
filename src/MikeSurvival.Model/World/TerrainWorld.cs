using System;
using System.Collections.Generic;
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
/// Persisted state of the 3D terrain world: clock hour, monotonic elapsed time,
/// horizontal position (X, Z), facing yaw in radians (0 = north / -Z), total
/// walked odometer distance, and unstepped pending seconds.
/// </summary>
internal sealed class TerrainWorldState
{
    /// <summary>Hour of the day, [0, 24).</summary>
    public HourOfDay HourOfDay { get; set; } = HourOfDay.Hours(7.5);

    /// <summary>Monotonic advanced world time. The step grid hangs on this.</summary>
    public WorldSeconds ElapsedSeconds { get; set; } = WorldSeconds.Zero;

    /// <summary>East-west horizontal position in meters.</summary>
    public Meter PositionXMeters { get; set; } = Meter.Zero;

    /// <summary>North-south horizontal position in meters (-Z is north).</summary>
    public Meter PositionZMeters { get; set; } = Meter.Zero;

    /// <summary>Facing yaw (0 = -Z north, positive = counter-clockwise left).</summary>
    public AngleRad HeadingRadians { get; set; } = AngleRad.Zero;

    /// <summary>Total 3D ground distance walked since the world began.</summary>
    public Meter OdometerMeters { get; set; } = Meter.Zero;

    /// <summary>World time received and not yet stepped.</summary>
    public WorldSeconds PendingSeconds { get; set; } = WorldSeconds.Zero;

    public Dictionary<string, object> ToDictionary() => new()
    {
        ["HourOfDay"] = SaveCodec.Box(HourOfDay.Hours()),
        ["ElapsedSeconds"] = SaveCodec.Box(ElapsedSeconds.Seconds()),
        ["PositionXMeters"] = SaveCodec.Box(PositionXMeters.Meters()),
        ["PositionZMeters"] = SaveCodec.Box(PositionZMeters.Meters()),
        ["HeadingRadians"] = SaveCodec.Box(HeadingRadians.Radians()),
        ["OdometerMeters"] = SaveCodec.Box(OdometerMeters.Meters()),
        ["PendingSeconds"] = SaveCodec.Box(PendingSeconds.Seconds()),
    };

    public static TerrainWorldState FromDictionary(Dictionary<string, object> d) => new()
    {
        HourOfDay = HourOfDay.Hours(SaveCodec.ReadFractionOrDefault(d, "HourOfDay", Fraction.Of(7.5))),
        ElapsedSeconds = WorldSeconds.Seconds(SaveCodec.ReadFractionOrDefault(d, "ElapsedSeconds", Fraction.Zero)),
        PositionXMeters = Meter.Meters(SaveCodec.ReadFractionOrDefault(d, "PositionXMeters", Fraction.Zero)),
        PositionZMeters = Meter.Meters(SaveCodec.ReadFractionOrDefault(d, "PositionZMeters", Fraction.Zero)),
        HeadingRadians = AngleRad.Radians(SaveCodec.ReadFractionOrDefault(d, "HeadingRadians", Fraction.Zero)),
        OdometerMeters = Meter.Meters(SaveCodec.ReadFractionOrDefault(d, "OdometerMeters", Fraction.Zero)),
        PendingSeconds = WorldSeconds.Seconds(SaveCodec.ReadFractionOrDefault(d, "PendingSeconds", Fraction.Zero)),
    };
}

/// <summary>
/// Free-movement 3D terrain world stepping the same physiological <see cref="Body"/>
/// on a fixed monotonic step grid over a <see cref="TerrainField"/>. Between steps,
/// horizontal position and odometer project smoothly through pending time at the
/// last credited speed while body reserves stay strictly on the step grid.
/// </summary>
public sealed partial class TerrainWorld : IDisposable
{
    private const int MaxAdvanceZeroProgressIterations = 64;

    public TerrainField Terrain { get; }
    internal TerrainWorldState State { get; }
    public WorldClock Clock { get; }
    public WorldSeconds StepLengthSeconds { get; }
    public WorldCellStore Cells { get; } = new();
    public Body Body => _body;

    public WorldSeconds ElapsedSeconds => State.ElapsedSeconds;
    public WorldSeconds PendingSeconds => State.PendingSeconds;
    public Meter StepPositionXMeters => State.PositionXMeters;
    public Meter StepPositionZMeters => State.PositionZMeters;

    public FoodFraction FoodFraction { get; set; } = FoodFraction.Fraction(0.0);
    public bool AmbientHydration { get; set; } = false;
    public EnvironmentState Environment { get; set; } = EnvironmentState.TemperateDefault;

    /// <summary>Colorado Front Range weather engine seeded from <see cref="TerrainField.Seed"/> (starts May 1, matching <see cref="Clock"/> hour).</summary>
    public RockiesWeatherModel Weather { get; }

    /// <summary>When true, each simulation step advances <see cref="Weather"/> and updates <see cref="Environment"/> at player elevation.</summary>
    public bool UseDynamicWeather { get; set; }

    /// <summary>Additive air-temperature offset applied on top of dynamic weather (for interactive testing).</summary>
    public TempDeltaC WeatherTempOffsetC { get; set; } = TempDeltaC.Zero;

    /// <summary>Latest local topographic, thermal, and canopy-adjusted mountain wind sample at player position.</summary>
    public LocalWindSample CurrentLocalWind { get; private set; }

    /// <summary>Latest obstacle-scale wind shelter, wake turbulence, and solar shading sample at player position.</summary>
    public MicroShelterSample CurrentMicroShelter { get; private set; }

    /// <summary>Latest physical snowpack compressive strength, bulk density, boot sinkage, and terrain resistance at player position.</summary>
    public SnowSupportSample CurrentSnowSupport { get; private set; }

    /// <summary>Latest physical precipitation microphysics, snowflake flutter, blowing-snow transport, and optical visibility at player position.</summary>
    public PrecipitationDynamicsSample CurrentPrecipitation { get; private set; }

    /// <summary>Dynamic 3D snow footprints and postholes evolved by snowfall, wind drift, melt, and curvature vapor rounding.</summary>
    public SnowTrackField SnowTracks { get; } = new();

    public IReadOnlyList<WorldEvent> Events => _eventLog.Events;
    public Snapshot? LastTick { get; private set; }
    public SpeedMps CreditedSpeedMps => _creditedSpeedMps;
    public SpeedMps AskedPaceMps => _askedPaceMps;
    public LoadKg HandCarryKg => _handCarryKg;
    public LoadKg PackKg => _packKg;
    public TerrainActivityKind ActivityKind => _activityKind;
    public bool IsSleeping => _activityKind == TerrainActivityKind.Sleeping;
    public bool IsResting => _activityKind == TerrainActivityKind.Resting;
    public bool IsMoving => _activityKind == TerrainActivityKind.Moving;
    public string RefusalReason => _refusalReason;

    private readonly Body _body;
    private readonly WorldEventLog _eventLog = new();
    private readonly VitalThresholdTracker _vitalTracker;
    private readonly Func<WorldSeconds> _getElapsedSeconds;
    private readonly Func<WorldSeconds> _getPendingSeconds;
    private readonly Func<WorldSeconds> _timeToNextEvent;
    private readonly Func<bool> _checkActivityFinished;
    private readonly Action<WorldSeconds> _executeGridStep;
    private readonly Func<WorldSeconds, bool> _tryExecutePendingStep;
    private WeatherWindEvalCache _mainEvalCache = new();
    private WeatherWindEvalCache _supportCache = new();
    private Meter _lastAuthoritativeBaseSnowMeters = Meter.Zero;

    private TerrainActivityKind _activityKind = TerrainActivityKind.Idling;
    private SpeedMps _askedPaceMps = SpeedMps.Zero;
    private SpeedMps _creditedSpeedMps = SpeedMps.Zero;
    private Fraction _moveDirX = Fraction.Zero;
    private Fraction _moveDirZ = Fraction.Zero;
    private LoadKg _handCarryKg = LoadKg.Zero;
    private LoadKg _packKg = LoadKg.Zero;
    private HourOfDay _wakeHour = HourOfDay.Hours(6.0);
    private WorldSeconds? _sleepEndsAt;
    private GroupKind _restGroup = GroupKind.Legs;
    private ReserveTankPct _restTargetPct = ReserveTankPct.Pct(60.0);

    private SpeedMps _ratePaceMps = SpeedMps.Zero;
    private PowerW _rateEffortWatts = PowerW.Zero;
    private bool _rateCarrying;
    private string _refusalReason = "";
    private string _lastSurface = "";
    private GradePct _lastStepGrade = GradePct.Pct(0.0);

    private Meter _strideAccumMeters = Meter.Zero;
    private bool _nextFootIsRight;
    private long _snowStepCounter;
    private Second _snowTrackStepAccumSec = Second.Zero;

    private bool _hasCachedTimeToEvent;
    private TimeToEventKey _cachedTimeToEventKey;
    private WorldSeconds _cachedTimeToEvent;

    private bool _hasCachedProjectAt;
    private ProjectAtKey _cachedProjectAtKey;
    private (Meter XMeters, Meter ZMeters) _cachedProjectAtResult;

    private readonly record struct TimeToEventKey(
        TerrainActivityKind ActivityKind,
        GroupKind RestGroup,
        ReserveTankPct RestTargetPct,
        WorldSeconds? SleepEndsAt,
        WorldSeconds ElapsedSeconds,
        HourOfDay SettledHourOfDay,
        SpeedMps RatePaceMps,
        PowerW RateEffortWatts,
        bool RateCarrying,
        LoadKg HandCarryKg,
        Meter EnvironmentElevationAslMeters,
        GlycogenPct GlycogenStorePct,
        MassG LiverGlycogenMassG,
        MassKg LeanMassKg,
        MuscleDamagePct MuscleDamagePct,
        TempC CoreTempC,
        PowerW LastShiveringWatts,
        VolumeL TotalBodyWaterL,
        SoluteMmol TotalSodiumMmol,
        MassKg HydrationReferenceLeanMassKg,
        MassKg HydrationReferenceFatMassKg,
        Meter LastElevationAslMeters,
        ReserveTankPct LegsReservePct,
        StrengthPct LegsStrengthPct,
        ReserveTankPct ArmsReservePct,
        StrengthPct ArmsStrengthPct,
        ReserveTankPct BackReservePct,
        StrengthPct BackStrengthPct);

    private readonly record struct ProjectAtKey(
        Meter PositionXMeters,
        Meter PositionZMeters,
        WorldSeconds Pending,
        SpeedMps CreditedSpeedMps,
        GradePct LastStepGrade,
        Fraction MoveDirX,
        Fraction MoveDirZ,
        bool IsMoving,
        WorldSeconds ToEvent);

    public TerrainWorld(TerrainField terrain)
        : this(terrain, new BodyState(), new TerrainWorldState(),
            new WorldClock(HourOfDay.Hours(7.5)), WorldSeconds.Seconds(0.25))
    {
    }

    public TerrainWorld(TerrainField terrain, WorldSeconds stepLengthSeconds)
        : this(terrain, new BodyState(), new TerrainWorldState(),
            new WorldClock(HourOfDay.Hours(7.5)), stepLengthSeconds)
    {
    }

    public TerrainWorld(
        TerrainField terrain,
        Meter startXMeters,
        Meter startZMeters,
        WorldClock? clock = null,
        WorldSeconds? stepLengthSeconds = null,
        bool attachWeatherToTerrain = true)
        : this(
            terrain,
            new BodyState(),
            new TerrainWorldState
            {
                HourOfDay = (clock ??= new WorldClock(HourOfDay.Hours(7.5))).HourOfDay,
                PositionXMeters = startXMeters,
                PositionZMeters = startZMeters,
            },
            clock,
            stepLengthSeconds ?? WorldSeconds.Seconds(0.25),
            attachWeatherToTerrain)
    {
    }

    internal TerrainWorld(
        TerrainField terrain,
        BodyState bodyState,
        TerrainWorldState state,
        WorldClock clock,
        WorldSeconds stepLengthSeconds,
        bool attachWeatherToTerrain = true)
    {
        if (terrain is null)
            throw new ArgumentNullException(nameof(terrain));
        if (bodyState is null)
            throw new ArgumentNullException(nameof(bodyState));
        if (state is null)
            throw new ArgumentNullException(nameof(state));
        if (clock is null)
            throw new ArgumentNullException(nameof(clock));
        if (stepLengthSeconds <= WorldSeconds.Zero)
            throw new ArgumentOutOfRangeException(nameof(stepLengthSeconds),
                "World step length must be strictly positive.");

        Terrain = terrain;
        State = state;
        Clock = clock;
        State.HourOfDay = Clock.HourOfDay;
        StepLengthSeconds = stepLengthSeconds;

        Weather = new RockiesWeatherModel(Terrain.Seed);
        Weather.Reset(RockiesWeatherModel.DefaultStartDayOfYear, Clock.HourOfDay);
        if (attachWeatherToTerrain)
            Terrain.AttachWeather(Weather);

        _body = new Body(bodyState);
        _vitalTracker = new VitalThresholdTracker(_body.State);
        _getElapsedSeconds = () => State.ElapsedSeconds;
        _getPendingSeconds = () => State.PendingSeconds;
        _timeToNextEvent = TimeToNextEvent;
        _checkActivityFinished = CheckActivityFinished;
        _executeGridStep = ExecuteGridStep;
        _tryExecutePendingStep = TryExecutePendingStep;
        _lastSurface = Terrain.SurfaceAt(State.PositionXMeters, State.PositionZMeters);

        CurrentPrecipitation = PrecipitationPhysics.Evaluate(
            PrecipRateMmPerHour.Zero,
            Environment.AmbientTempC,
            Environment.RelativeHumidityFrac,
            Environment.WindSpeedMps,
            MicroShelterField.AmbientTurbulenceBase,
            Meter.Zero);
    }

    // --- intents

    /// <summary>Updates the survivor's facing yaw without disturbing the step grid.</summary>
    public void SetHeading(AngleRad headingRadians)
    {
        State.HeadingRadians = headingRadians;
    }

    /// <summary>
    /// Moves the survivor horizontally to the given coordinates while preserving <see cref="PendingSeconds"/>,
    /// refreshing local surface state, resetting stride accumulation, and invalidating all spatial weather,
    /// wind, shelter, and snow caches.
    /// </summary>
    public void TeleportTo(Meter? xMeters, Meter? zMeters)
    {
        if (xMeters.HasValue)
            State.PositionXMeters = xMeters.Value;
        if (zMeters.HasValue)
            State.PositionZMeters = zMeters.Value;

        _hasCachedProjectAt = false;
        _hasCachedTimeToEvent = false;
        _strideAccumMeters = Meter.Zero;
        _lastSurface = Terrain.SurfaceAt(State.PositionXMeters, State.PositionZMeters);
        CurrentSnowSupport = default;
        _lastAuthoritativeBaseSnowMeters = Meter.Zero;
        Volatile.Write(ref _pendingPrepareCoord, null);

        lock (_weatherSyncLock)
        {
            _mainEvalCache = new();
            _supportCache = new();
            Volatile.Write(ref _preparedWeather, null);
            ++_weatherInputRevision;
        }
    }

    /// <summary>
    /// Moves the survivor horizontally to (<paramref name="xMeters"/>, <paramref name="zMeters"/>) while preserving
    /// <see cref="PendingSeconds"/>, refreshing local surface state, and invalidating spatial weather and snow caches.
    /// </summary>
    public void TeleportTo(Meter xMeters, Meter zMeters) => TeleportTo((Meter?)xMeters, (Meter?)zMeters);

    /// <summary>
    /// Sets movement intent along horizontal direction (<paramref name="dirX"/>, <paramref name="dirZ"/>) at
    /// <paramref name="askedPaceMps"/>. Continuous steering while already moving updates the travel vector in place
    /// without breaking the fixed step grid; mode or load transitions commit pending time first.
    /// </summary>
    public void SetMovement(SpeedMps askedPaceMps, Fraction dirX, Fraction dirZ,
        LoadKg handCarryKg, LoadKg packKg)
    {
        Fraction len = (dirX * dirX + dirZ * dirZ).Sqrt();
        if (len < Fraction.Of(1e-6) || askedPaceMps <= SpeedMps.Zero)
        {
            SetIdle(handCarryKg, packKg);
            return;
        }
        Fraction nx = dirX / len;
        Fraction nz = dirZ / len;

        bool modeChanged = _activityKind != TerrainActivityKind.Moving;
        bool loadOrPaceChanged = _askedPaceMps != askedPaceMps
            || _handCarryKg != handCarryKg || _packKg != packKg;

        if (modeChanged || loadOrPaceChanged)
        {
            if (!AdvancePendingTime())
            {
                _deferredIntent = () => SetMovement(askedPaceMps, dirX, dirZ, handCarryKg, packKg);
                return;
            }
            _deferredIntent = null;
            Volatile.Write(ref _pendingPrepareCoord, null);
            bool wasSleeping = IsSleeping;
            _activityKind = TerrainActivityKind.Moving;
            _askedPaceMps = askedPaceMps;
            _handCarryKg = handCarryKg;
            _packKg = packKg;
            _moveDirX = nx;
            _moveDirZ = nz;
            _sleepEndsAt = null;
            RescalePendingOnSleepChange(wasSleeping, nowSleeping: false);
            RefreshProjectedRates();
            if (modeChanged)
                Record($"begins: {DescribeActivity()}");
        }
        else
        {
            // Cancels any deferred mode/load transition that was queued prior to steering in place.
            _deferredIntent = null;
            Volatile.Write(ref _pendingPrepareCoord, null);
            _moveDirX = nx;
            _moveDirZ = nz;
        }
    }

    /// <summary>Stops horizontal movement and holds whatever is in the hands.</summary>
    public void SetIdle(LoadKg handCarryKg, LoadKg packKg)
    {
        bool modeChanged = _activityKind != TerrainActivityKind.Idling;
        bool loadChanged = _handCarryKg != handCarryKg || _packKg != packKg;
        if (!modeChanged && !loadChanged)
        {
            // Cancels any deferred transition back to pre-deferred idle state.
            _deferredIntent = null;
            Volatile.Write(ref _pendingPrepareCoord, null);
            return;
        }

        if (!AdvancePendingTime())
        {
            _deferredIntent = () => SetIdle(handCarryKg, packKg);
            return;
        }
        _deferredIntent = null;
        Volatile.Write(ref _pendingPrepareCoord, null);
        bool wasSleeping = IsSleeping;
        _activityKind = TerrainActivityKind.Idling;
        _askedPaceMps = SpeedMps.Zero;
        _moveDirX = Fraction.Zero;
        _moveDirZ = Fraction.Zero;
        _handCarryKg = handCarryKg;
        _packKg = packKg;
        _sleepEndsAt = null;
        RescalePendingOnSleepChange(wasSleeping, nowSleeping: false);
        RefreshProjectedRates();
        if (modeChanged)
            Record($"begins: {DescribeActivity()}");
    }

    /// <summary>Opens a sleep activity ending at <paramref name="wakeHour"/> (with ×20 clock dilation and thermal wake interrupts).</summary>
    public void SleepUntil(HourOfDay wakeHour, LoadKg handCarryKg, LoadKg packKg)
    {
        if (!AdvancePendingTime())
        {
            _deferredIntent = () => SleepUntil(wakeHour, handCarryKg, packKg);
            return;
        }
        _deferredIntent = null;
        Volatile.Write(ref _pendingPrepareCoord, null);
        bool wasSleeping = IsSleeping;
        _activityKind = TerrainActivityKind.Sleeping;
        _askedPaceMps = SpeedMps.Zero;
        _moveDirX = Fraction.Zero;
        _moveDirZ = Fraction.Zero;
        _handCarryKg = handCarryKg;
        _packKg = packKg;
        _wakeHour = wakeHour;

        HourOfDay settled = SettledHourOfDay;
        WorldHours hours = wakeHour - settled;
        if (wakeHour <= settled)
            hours += WorldHours.Hours(24.0);
        _sleepEndsAt = State.ElapsedSeconds + hours.ToWorldSeconds();
        RescalePendingOnSleepChange(wasSleeping, nowSleeping: true);
        RefreshProjectedRates();
        Record($"begins: {DescribeActivity()}");
    }

    /// <summary>Rests awake until the specified muscle group's reserve reaches <paramref name="targetPct"/> (capped at its achievable ceiling).</summary>
    public void RestUntil(GroupKind group, ReserveTankPct targetPct, LoadKg packKg)
    {
        if (!AdvancePendingTime())
        {
            _deferredIntent = () => RestUntil(group, targetPct, packKg);
            return;
        }
        _deferredIntent = null;
        Volatile.Write(ref _pendingPrepareCoord, null);
        bool wasSleeping = IsSleeping;
        _activityKind = TerrainActivityKind.Resting;
        _askedPaceMps = SpeedMps.Zero;
        _moveDirX = Fraction.Zero;
        _moveDirZ = Fraction.Zero;
        _handCarryKg = LoadKg.Zero;
        _packKg = packKg;
        _restGroup = group;
        _restTargetPct = targetPct;
        _sleepEndsAt = null;
        RescalePendingOnSleepChange(wasSleeping, nowSleeping: false);
        RefreshProjectedRates();
        Record($"begins: {DescribeActivity()}");
    }

    /// <summary>Describes the current activity in plain words for the HUD and session log.</summary>
    public string DescribeActivity()
    {
        return _activityKind switch
        {
            TerrainActivityKind.Sleeping => $"asleep until {_wakeHour.ToClockText()}",
            TerrainActivityKind.Resting => FormattableString.Invariant(
                $"resting until the {_restGroup.ToString().ToLowerInvariant()} reserve is back to {_restTargetPct.Percent():0}%"),
            TerrainActivityKind.Moving when _askedPaceMps > SpeedMps.Zero => FormattableString.Invariant(
                $"walking at {_askedPaceMps.Kmh():0.0} km/h")
                + (_packKg > LoadKg.Zero ? FormattableString.Invariant($" with a {_packKg.Kg():0.#} kg pack") : "")
                + (_handCarryKg > LoadKg.Zero ? FormattableString.Invariant($" carrying {_handCarryKg.Kg():0.#} kg") : ""),
            _ => _handCarryKg > LoadKg.Zero
                ? FormattableString.Invariant($"standing, holding {_handCarryKg.Kg():0.#} kg")
                : "standing",
        };
    }

    // --- time

    /// <summary>Advances world time by <paramref name="realSeconds"/> (dilated ×20 while sleeping),
    /// stepping the body in whole grid steps of <see cref="StepLengthSeconds"/>.</summary>
    public void Advance(Second realSeconds)
    {
        WorldHours elapsed = Clock.Advance(realSeconds, IsSleeping);
        State.HourOfDay = Clock.HourOfDay;
        State.PendingSeconds += elapsed.ToWorldSeconds();
        AdvanceGridSteps();
    }

    /// <summary>
    /// Interactive advance. A terrain miss leaves the current step untouched and records the exact
    /// blocking coordinate for <see cref="TryPrepareLocalWeather"/>. On <c>false</c>, poll
    /// <see cref="TryPrepareLocalWeather"/> for readiness or a load failure, then retry only the
    /// returned <paramref name="remainingSeconds"/> before accepting further controls.
    /// </summary>
    public bool Advance(Second realSeconds, out Second remainingSeconds)
    {
        remainingSeconds = realSeconds;
        if (!UseDynamicWeather || !UseAsyncWeatherWindWorker)
        {
            Advance(realSeconds);
            remainingSeconds = Second.Zero;
            return true;
        }

        if (!ResumeIntent()) return false;
        // Keep the same frame endpoint and phase arithmetic as the clock advance.
        // Only the elapsed portion may become visible on a miss.
        var target = new WorldClock(Clock.HourOfDay);
        bool sleeping = IsSleeping;
        WorldSeconds available = State.PendingSeconds + target.Advance(realSeconds, sleeping).ToWorldSeconds();
        WorldSeconds lastElapsed = State.ElapsedSeconds;
        int zeroProgressIterations = 0;
        bool forwardEndpointChecked = false;
        Meter checkedForwardX = Meter.Zero;
        Meter checkedForwardZ = Meter.Zero;

        while (available > WorldSeconds.Zero)
        {
            if (Volatile.Read(ref _weatherWorkerFault) != null) return false;
            WorldSeconds toEvent = TimeToNextEvent();
            if (toEvent <= WorldSeconds.Zero)
            {
                if (CheckActivityFinished())
                {
                    if (sleeping != IsSleeping) Reproject(remainingSeconds);
                    if (++zeroProgressIterations > MaxAdvanceZeroProgressIterations)
                        throw new InvalidOperationException(
                            "TerrainWorld stepping loop exceeded zero-progress transition limit.");
                    continue;
                }
                toEvent = WorldStepClock.MinStepSeconds;
            }

            WorldSeconds want = WorldStepClock.ComputeNextStepSpan(State.ElapsedSeconds, StepLengthSeconds, toEvent);
            if (want <= WorldSeconds.Zero)
                break;

            if (available < want)
            {
                (Meter projX, Meter projZ) = ProjectAt(available);
                if (!forwardEndpointChecked || projX != checkedForwardX || projZ != checkedForwardZ)
                {
                    if (!TryPrepareAt(projX, projZ, apply: false, recordPendingCoordOnMiss: true))
                        return false;
                }
                Volatile.Write(ref _pendingPrepareCoord, null);
                Clock.HourOfDay = State.HourOfDay = target.HourOfDay;
                State.PendingSeconds = available;
                remainingSeconds = Second.Zero;
                break;
            }

            if (!forwardEndpointChecked)
            {
                (Meter projX, Meter projZ) = ProjectAt(available);
                if (projX != State.PositionXMeters || projZ != State.PositionZMeters)
                {
                    if (!TryPrepareAt(projX, projZ, apply: false, recordPendingCoordOnMiss: true))
                        return false;
                }
                forwardEndpointChecked = true;
                checkedForwardX = projX;
                checkedForwardZ = projZ;
            }

            if (!ObserveCurrentWeather(
                Second.Seconds(want.Seconds()),
                State.PositionXMeters,
                State.PositionZMeters,
                wait: false,
                recordPendingCoordOnMiss: true))
                return false;

            Volatile.Write(ref _pendingPrepareCoord, null);
            if (want > State.PendingSeconds)
            {
                WorldSeconds unspentWorld = available - want;
                remainingSeconds = WorldClock.RealSecondsFor(unspentWorld, sleeping);
                Clock.HourOfDay = State.HourOfDay = target.HourOfDay.HoursLater(-unspentWorld.ToHours());
                State.PendingSeconds = want;
            }
            available -= want;
            ExecuteStep(want, observed: true);
            CheckActivityFinished();
            if (sleeping != IsSleeping) Reproject(remainingSeconds);

            if (State.ElapsedSeconds > lastElapsed)
            {
                lastElapsed = State.ElapsedSeconds;
                zeroProgressIterations = 0;
            }
            else if (++zeroProgressIterations > MaxAdvanceZeroProgressIterations)
            {
                throw new InvalidOperationException(
                    "TerrainWorld stepping loop made no time progress.");
            }
        }
        return true;

        void Reproject(Second unspentRealSeconds)
        {
            sleeping = IsSleeping;
            target.HourOfDay = Clock.HourOfDay;
            available = State.PendingSeconds + target.Advance(unspentRealSeconds, sleeping).ToWorldSeconds();
            forwardEndpointChecked = false;
        }
    }

    private void AdvanceGridSteps()
        => WorldStepClock.AdvanceGridSteps(
            StepLengthSeconds, _getElapsedSeconds, _getPendingSeconds,
            _timeToNextEvent, _checkActivityFinished, _executeGridStep);

    private void ExecuteGridStep(WorldSeconds step) => ExecuteStep(step);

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
        => WorldStepClock.AdvancePendingTime(
            _getElapsedSeconds, _getPendingSeconds, _timeToNextEvent, _checkActivityFinished, _tryExecutePendingStep);

    private bool TryExecutePendingStep(WorldSeconds want)
    {
        if (UseDynamicWeather && UseAsyncWeatherWindWorker)
        {
            if (!ObserveCurrentWeather(
                Second.Seconds(want.Seconds()),
                State.PositionXMeters,
                State.PositionZMeters,
                wait: false,
                recordPendingCoordOnMiss: true))
                return false;
            ExecuteStep(want, observed: true);
        }
        else
        {
            ExecuteStep(want);
        }
        return true;
    }

    // --- smooth between-step reads

    /// <summary>Smoothly projected horizontal position (X, Z) at the current render instant.</summary>
    public (Meter XMeters, Meter ZMeters) ProjectedPositionMeters => ProjectAt(State.PendingSeconds);

    private (Meter XMeters, Meter ZMeters) ProjectAt(WorldSeconds pending)
    {
        if (pending <= WorldSeconds.Zero
            || _creditedSpeedMps <= SpeedMps.Zero || !IsMoving)
            return (State.PositionXMeters, State.PositionZMeters);
        WorldSeconds toEvent = TimeToNextEvent();
        var key = new ProjectAtKey(
            State.PositionXMeters,
            State.PositionZMeters,
            pending,
            _creditedSpeedMps,
            _lastStepGrade,
            _moveDirX,
            _moveDirZ,
            IsMoving,
            toEvent);
        if (_hasCachedProjectAt && key == _cachedProjectAtKey)
            return _cachedProjectAtResult;

        WorldSeconds bounded = toEvent < pending ? toEvent : pending;
        Meter pathDist = _creditedSpeedMps * bounded;
        Fraction slopeFrac = _lastStepGrade.Fraction();
        Meter horizDist = Meter.Meters(
            pathDist.Meters() / (Fraction.One + slopeFrac * slopeFrac).Sqrt());
        Meter px = State.PositionXMeters + horizDist * _moveDirX;
        Meter pz = State.PositionZMeters + horizDist * _moveDirZ;
        var result = (px, pz);
        _hasCachedProjectAt = true;
        _cachedProjectAtKey = key;
        _cachedProjectAtResult = result;
        return result;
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
                || _creditedSpeedMps <= SpeedMps.Zero || !IsMoving)
                return State.OdometerMeters;
            (Meter px, Meter pz) = ProjectedPositionMeters;
            Fraction dx = (px - State.PositionXMeters).Meters();
            Fraction dz = (pz - State.PositionZMeters).Meters();
            Fraction dy = (Terrain.ElevationAt(px, pz)
                - Terrain.ElevationAt(State.PositionXMeters, State.PositionZMeters)).Meters();
            return State.OdometerMeters + Meter.Meters((dx * dx + dy * dy + dz * dz).Sqrt());
        }
    }

    /// <summary>Settled surface name at the last stepped position (<see cref="StepPositionXMeters"/>, <see cref="StepPositionZMeters"/>).</summary>
    public string SurfaceName => Terrain.SurfaceAt(State.PositionXMeters, State.PositionZMeters);

    /// <summary>Settled travel grade evaluated at the start of the most recent step or activity open.</summary>
    public GradePct ActualGradePct => _lastStepGrade;

    /// <summary>Projected terrain grade evaluated at <see cref="ProjectedPositionMeters"/> along movement direction (or facing heading when stationary).</summary>
    public GradePct LiveGradePct
    {
        get
        {
            (Meter x, Meter z) = ProjectedPositionMeters;
            if (IsMoving)
                return Terrain.GradeAlong(x, z, _moveDirX, _moveDirZ);
            AngleRad yaw = State.HeadingRadians;
            return Terrain.GradeAlong(x, z, -yaw.Sin(), -yaw.Cos());
        }
    }

    public HourOfDay HourOfDay => Clock.HourOfDay;

    internal HourOfDay SettledHourOfDay => HourOfDayAt(State.PendingSeconds);

    private HourOfDay HourOfDayAt(WorldSeconds pendingAfterSeconds)
        => WorldStepClock.HourOfDayAt(Clock, pendingAfterSeconds);
}
