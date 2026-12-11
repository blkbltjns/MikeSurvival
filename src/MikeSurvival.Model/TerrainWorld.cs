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
    private readonly List<MicroObstacle> _microObstacleScratch = new(64);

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

    private bool _hasWindCache;
    private double _cachedWindX;
    private double _cachedWindZ;
    private double _strideAccumMeters;
    private bool _nextFootIsRight;
    private long _snowStepCounter;
    private double _snowTrackStepAccumSec;
    private int _cachedWindCellsRevision = -1;
    private string _cachedWindSurface = "";
    private double _cachedWindCanopyShade;
    private RockiesWeatherOverride _cachedWindOverride;
    private RockiesWeatherRegime _cachedWindRegime;
    private double _cachedWindSimTimeSec;
    private int _cachedWindSnowpackRevision = -1;
    private int _cachedWindResetRevision = -1;
    private double _cachedWindSynSpeedMps;
    private double _cachedWindSynDirX;
    private double _cachedWindSynDirZ;
    private double _cachedWindCloudFrac;
    private double _cachedWindBaseTempC;

    private bool _hasObsCache;
    private double _cachedObsX;
    private double _cachedObsZ;
    private int _cachedObsCellsRevision = -1;
    private int _cachedObsWaterObstacleRevision = -1;
    private RockiesWeatherOverride _cachedObsOverride;
    private double _cachedObsSimTimeSec;
    private int _cachedObsSnowpackRevision = -1;
    private int _cachedObsResetRevision = -1;
    private double _cachedObsFlatSweM;

    private bool _hasSnowSpatialCache;
    private double _cachedSnowX;
    private double _cachedSnowZ;
    private int _cachedSnowCellsRevision = -1;
    private int _cachedSnowWaterObstacleRevision = -1;
    private RockiesWeatherOverride _cachedSnowOverride;
    private int _cachedSnowSnowpackRevision = -1;
    private int _cachedSnowResetRevision = -1;
    private double _cachedSnowFlatSweM;
    private double _cachedSnowCanopyShade;
    private double _cachedSnowSpringMeltFrac;
    private double _cachedSnowSimTimeSec;
    private double _cachedSnowBaseM;
    private double _cachedSnowTopoDrift;
    private double _cachedSnowCanopyWellMult;
    private double _cachedSnowObsDriftMult;
    private double _cachedSnowMaxWeakness;

    private bool _hasSnowSupportEval;
    private TempC _lastSnowSupportAirTempC;
    private Fraction _lastSnowSupportSpringMeltFrac;
    private MassKg _lastSnowSupportBodyMassKg;
    private LoadKg _lastSnowSupportPackKg;
    private LoadKg _lastSnowSupportHandCarryKg;
    private LoadKg _lastSnowSupportLoadKg;
    private DensityKgPerM3 _lastSnowSupportBulkDensityKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(250.0));

    private bool _hasPrecipitationEval;
    private PrecipRateMmPerHour _lastPrecipRateMmPerHour;
    private TempC _lastPrecipAirTempC;
    private Fraction _lastPrecipRelativeHumidityFrac;
    private SpeedMps _lastPrecipWindSpeedMps;
    private Fraction _lastPrecipTurbulenceFrac;
    private Meter _lastPrecipSnowDepthMeters;
    private Fraction _lastPrecipCanopyShelterFrac;

    private bool _hasWatershedSync;
    private int _lastWatershedSubX;
    private int _lastWatershedSubZ;
    private long _lastWatershedHourSlot;
    private int _lastWatershedResetRevision = -1;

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
        Weather = new RockiesWeatherModel(
            Terrain.Seed,
            startHourOfDay: (float)Clock.HourOfDay.Hours().ToDisplayDouble());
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

    /// <summary>Refreshes <see cref="Environment"/> immediately from <see cref="Weather"/> when <see cref="UseDynamicWeather"/> is enabled.</summary>
    public void SyncDynamicEnvironment()
    {
        if (!UseDynamicWeather)
            return;

        (Meter px, Meter pz) = ProjectedPositionMeters;
        SyncWatershedHistoryIfNeeded(px, pz, allowInitialActivate: false);
        int local3x3Rev = ComputeLocal3x3CellRevision(px, pz);
        double pxD = px.Meters().ToDisplayDouble();
        double pzD = pz.Meters().ToDisplayDouble();

        Terrain.SampleSite(px, pz, out Meter localElev, out _, out WaterSample water, out string surface);
        Meter elevAsl = Terrain.Geology.SampleEffectiveAslMeters(localElev);
        (Fraction dhdx, Fraction dhdz) = Terrain.GradientAt(px, pz);
        float nx = (float)(-dhdx.ToDisplayDouble());
        float ny = 1.0f;
        float nz = (float)(-dhdz.ToDisplayDouble());
        float invLen = 1.0f / MathF.Sqrt(nx * nx + ny * ny + nz * nz);
        float sunNx = nx * invLen;
        float sunNy = ny * invLen;
        float sunNz = nz * invLen;
        Fraction canopyShadeFrac = GetCachedLocalCanopyShadeFrac(px, pz, pxD, pzD, localElev, surface, local3x3Rev);

        double simTimeSec = Weather.SimTimeSeconds.Seconds().ToDisplayDouble();
        double synSpeedMps = Weather.WindSpeedMps.Mps().ToDisplayDouble();
        double synDirX = Weather.SynopticWindDirX;
        double synDirZ = Weather.SynopticWindDirZ;
        double cloudFrac = Weather.CloudCoverFrac.ToDisplayDouble();
        double baseTempC = Weather.SampleAirTempC(Weather.BaseElevAslMeters).Celsius().ToDisplayDouble();
        double shadeD = canopyShadeFrac.ToDisplayDouble();

        double windDx = pxD - _cachedWindX;
        double windDz = pzD - _cachedWindZ;
        bool windWeatherReset = simTimeSec < _cachedWindSimTimeSec
            || Weather.ResetRevision != _cachedWindResetRevision
            || (simTimeSec == _cachedWindSimTimeSec && Weather.SnowpackRevision != _cachedWindSnowpackRevision);
        bool needWindRecompute = !_hasWindCache
            || (windDx * windDx + windDz * windDz) >= 1.50 * 1.50
            || local3x3Rev != _cachedWindCellsRevision
            || !string.Equals(surface, _cachedWindSurface, StringComparison.Ordinal)
            || Math.Abs(shadeD - _cachedWindCanopyShade) > 0.02
            || Weather.Override != _cachedWindOverride
            || Weather.CurrentRegime != _cachedWindRegime
            || windWeatherReset
            || Math.Abs(simTimeSec - _cachedWindSimTimeSec) >= 60.0
            || Math.Abs(synSpeedMps - _cachedWindSynSpeedMps) >= 0.10
            || (synDirX * _cachedWindSynDirX + synDirZ * _cachedWindSynDirZ) < 0.999
            || Math.Abs(cloudFrac - _cachedWindCloudFrac) >= 0.03
            || Math.Abs(baseTempC - _cachedWindBaseTempC) >= 0.5;

        if (needWindRecompute)
        {
            CurrentLocalWind = RockiesWindField.SampleAt(Terrain, Weather, px, pz, canopyShadeFrac);
            _hasWindCache = true;
            _cachedWindX = pxD;
            _cachedWindZ = pzD;
            _cachedWindCellsRevision = local3x3Rev;
            _cachedWindSurface = surface;
            _cachedWindCanopyShade = shadeD;
            _cachedWindOverride = Weather.Override;
            _cachedWindRegime = Weather.CurrentRegime;
            _cachedWindSimTimeSec = simTimeSec;
            _cachedWindSnowpackRevision = Weather.SnowpackRevision;
            _cachedWindResetRevision = Weather.ResetRevision;
            _cachedWindSynSpeedMps = synSpeedMps;
            _cachedWindSynDirX = synDirX;
            _cachedWindSynDirZ = synDirZ;
            _cachedWindCloudFrac = cloudFrac;
            _cachedWindBaseTempC = baseTempC;
        }

        Meter flatSweSample = Terrain.TrySampleWatershedSnowSweMeters(px, pz, out Meter wsFlatSwe)
            ? wsFlatSwe
            : Weather.SampleSnowSweMeters(elevAsl, 0f, 1f, 0f, Fraction.Zero);
        double flatSweM = flatSweSample.Meters().ToDisplayDouble();
        double obsDx = pxD - _cachedObsX;
        double obsDz = pzD - _cachedObsZ;
        bool obsWeatherReset = simTimeSec < _cachedObsSimTimeSec
            || Weather.ResetRevision != _cachedObsResetRevision
            || (simTimeSec == _cachedObsSimTimeSec && Weather.SnowpackRevision != _cachedObsSnowpackRevision);
        bool needObsRecompute = !_hasObsCache
            || (obsDx * obsDx + obsDz * obsDz) >= 2.50 * 2.50
            || local3x3Rev != _cachedObsCellsRevision
            || Terrain.DynamicWater.ObstacleRevision != _cachedObsWaterObstacleRevision
            || Weather.Override != _cachedObsOverride
            || obsWeatherReset
            || Math.Abs(flatSweM - _cachedObsFlatSweM) >= 0.005
            || Math.Abs(simTimeSec - _cachedObsSimTimeSec) >= 300.0;

        if (needObsRecompute)
        {
            MicroShelterField.CollectWorldObstacles(
                Terrain, Cells, Weather, px, pz, Meter.Create(30.5), _microObstacleScratch);
            AppendPlayerDynamicWaterObstacles(px, pz, 30.5, _microObstacleScratch);
            _hasObsCache = true;
            _cachedObsX = pxD;
            _cachedObsZ = pzD;
            _cachedObsCellsRevision = local3x3Rev;
            _cachedObsWaterObstacleRevision = Terrain.DynamicWater.ObstacleRevision;
            _cachedObsOverride = Weather.Override;
            _cachedObsSimTimeSec = simTimeSec;
            _cachedObsSnowpackRevision = Weather.SnowpackRevision;
            _cachedObsResetRevision = Weather.ResetRevision;
            _cachedObsFlatSweM = flatSweM;
        }

        Meter snowSurfaceDepthMeters = water.WaterDepthMeters > SnowpackPhysics.OpenWaterSnowMeltDepthMeters
            ? Meter.Zero
            : SampleAuthoritativeSnowDepthMeters(px, pz, elevAsl, Fraction.Of(sunNx), Fraction.Of(sunNy), Fraction.Of(sunNz), canopyShadeFrac);
        Meter queryYMeters = localElev + snowSurfaceDepthMeters;

        Meter bodyHeightMeters = (_activityKind == TerrainActivityKind.Sleeping || _activityKind == TerrainActivityKind.Resting)
            ? Meter.Create(0.65)
            : Meter.Create(1.55);
        CurrentMicroShelter = MicroShelterField.Evaluate(
            px, queryYMeters, pz,
            bodyHeightMeters,
            CurrentLocalWind,
            Weather.SunDirX, Weather.SunDirY, Weather.SunDirZ,
            _microObstacleScratch,
            skipTreeCanopyWind: true);

        Weather.SampleSlopeSolarComponents(
            sunNx, sunNy, sunNz, elevAsl,
            out Fraction directSlopeWPerM2,
            out Fraction diffuseSlopeWPerM2,
            out Fraction globalHorizontalWPerM2);
        Fraction modulatedSolarWPerM2 =
            directSlopeWPerM2 * CurrentMicroShelter.DirectSunTransmitFrac
            + diffuseSlopeWPerM2 * CurrentMicroShelter.SkyViewFactorFrac
            + globalHorizontalWPerM2 * CurrentMicroShelter.ReflectedSolarGainFrac;

        ApplyDynamicEnvironment(
            px, pz, elevAsl, sunNx, sunNy, sunNz,
            CurrentMicroShelter.EffectiveConvectiveWindMps,
            modulatedSolarWPerM2);

        UpdateCurrentSnowSupport(
            px, pz, localElev, elevAsl, water, canopyShadeFrac,
            Environment.AmbientTempC, modulatedSolarWPerM2,
            flatSweM, simTimeSec, local3x3Rev);

        UpdateCurrentPrecipitation(px, pz, elevAsl, canopyShadeFrac);
    }

    /// <summary>Refreshes <see cref="Environment"/> from <see cref="Weather"/> using raw uncarved elevation
    /// before macro watershed carving has run.</summary>
    public void SyncDynamicEnvironmentFromRawElevation()
    {
        if (!UseDynamicWeather)
            return;

        (Meter px, Meter pz) = ProjectedPositionMeters;
        Meter localElev = Terrain.RawElevationAt(px, pz);
        Meter elevAsl = Terrain.Geology.SampleEffectiveAslMeters(localElev);
        Meter oneMeter = Meter.Meters(Fraction.One);
        double hx1 = Terrain.RawElevationAt(px + oneMeter, pz).Meters().ToDisplayDouble();
        double hx0 = Terrain.RawElevationAt(px - oneMeter, pz).Meters().ToDisplayDouble();
        double hz1 = Terrain.RawElevationAt(px, pz + oneMeter).Meters().ToDisplayDouble();
        double hz0 = Terrain.RawElevationAt(px, pz - oneMeter).Meters().ToDisplayDouble();
        float nx = (float)(-(hx1 - hx0) * 0.5);
        float ny = 1.0f;
        float nz = (float)(-(hz1 - hz0) * 0.5);
        float invLen = 1.0f / MathF.Sqrt(nx * nx + ny * ny + nz * nz);
        float sunNx = nx * invLen;
        float sunNy = ny * invLen;
        float sunNz = nz * invLen;
        Fraction canopyShadeFrac = EstimateLocalCanopyShadeFrac(px, pz, localElev, _lastSurface);
        CurrentLocalWind = RockiesWindField.SampleAt(Terrain.RawElevationAt, Weather, px, pz, canopyShadeFrac);
        Meter bodyHeightMeters = (_activityKind == TerrainActivityKind.Sleeping || _activityKind == TerrainActivityKind.Resting)
            ? Meter.Create(0.65)
            : Meter.Create(1.55);
        _microObstacleScratch.Clear();
        _hasObsCache = false;
        _hasWindCache = false;
        _hasSnowSpatialCache = false;
        CurrentMicroShelter = MicroShelterField.Evaluate(
            px, localElev, pz,
            bodyHeightMeters,
            CurrentLocalWind,
            Weather.SunDirX, Weather.SunDirY, Weather.SunDirZ,
            _microObstacleScratch,
            skipTreeCanopyWind: true);
        ApplyDynamicEnvironment(px, pz, elevAsl, sunNx, sunNy, sunNz, CurrentMicroShelter.EffectiveConvectiveWindMps, solarOverrideWPerM2: null);

        Meter rawSnowDepthM = SampleAuthoritativeSnowDepthMeters(
            px, pz, elevAsl, Fraction.Of(sunNx), Fraction.Of(sunNy), Fraction.Of(sunNz), canopyShadeFrac);
        Fraction springMeltFrac = ComputeSpringMeltFrac(Environment.AmbientTempC, Environment.SolarRadiationWPerM2);
        DensityKgPerM3 bulkDensity = DensityKgPerM3.KgPerM3(
            Weather.ComputeSnowBulkDensityKgPerM3(rawSnowDepthM, Weather.DayOfYear, Environment.AmbientTempC));
        LoadKg totalLoadKg = LoadKg.Kg(_packKg.Kg() + _handCarryKg.Kg());
        CurrentSnowSupport = SnowpackPhysics.EvaluateSnowSupport(
            rawSnowDepthM,
            bulkDensity,
            CurrentLocalWind.SnowDriftMultiplierFrac,
            Fraction.Zero,
            springMeltFrac,
            _body.State.BodyMassKg,
            totalLoadKg);
        _hasSnowSupportEval = true;
        _lastSnowSupportAirTempC = Environment.AmbientTempC;
        _lastSnowSupportSpringMeltFrac = springMeltFrac;
        _lastSnowSupportBodyMassKg = _body.State.BodyMassKg;
        _lastSnowSupportPackKg = _packKg;
        _lastSnowSupportHandCarryKg = _handCarryKg;
        _lastSnowSupportLoadKg = totalLoadKg;
        _lastSnowSupportBulkDensityKgPerM3 = bulkDensity;

        UpdateCurrentPrecipitation(px, pz, elevAsl, canopyShadeFrac);
    }

    private void UpdateCurrentPrecipitation(Meter px, Meter pz, Meter elevAsl, Fraction canopyShelterFrac)
    {
        PrecipRateMmPerHour precipRate = PrecipRateMmPerHour.MmPerHour(
            Weather.SampleAt(px, pz, elevAsl, WorldTimeSeconds.Seconds(Weather.SimTimeSeconds.Seconds())).PrecipRateMmPerHour);
        TempC airTempC = Environment.AmbientTempC;
        Fraction rh = Environment.RelativeHumidityFrac;
        // Path-scale wind drives blowing-snow visibility; a single obstacle's lee does not clear the air.
        // Micro-shelter turbulence intensity still drives local eddies.
        SpeedMps localWind = CurrentLocalWind.SpeedMps;
        Fraction turbIntensity = CurrentMicroShelter.TurbulenceIntensityFrac;
        Meter snowDepth = CurrentSnowSupport.SnowDepthMeters;

        if (_hasPrecipitationEval
            && precipRate == _lastPrecipRateMmPerHour
            && airTempC == _lastPrecipAirTempC
            && rh == _lastPrecipRelativeHumidityFrac
            && localWind == _lastPrecipWindSpeedMps
            && turbIntensity == _lastPrecipTurbulenceFrac
            && snowDepth == _lastPrecipSnowDepthMeters
            && canopyShelterFrac == _lastPrecipCanopyShelterFrac)
            return;

        CurrentPrecipitation = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: precipRate,
            airTempC: airTempC,
            relativeHumidityFrac: rh,
            localWindSpeedMps: localWind,
            turbulenceIntensityFrac: turbIntensity,
            groundSnowDepthMeters: snowDepth,
            canopyShelterFrac: canopyShelterFrac);

        _hasPrecipitationEval = true;
        _lastPrecipRateMmPerHour = precipRate;
        _lastPrecipAirTempC = airTempC;
        _lastPrecipRelativeHumidityFrac = rh;
        _lastPrecipWindSpeedMps = localWind;
        _lastPrecipTurbulenceFrac = turbIntensity;
        _lastPrecipSnowDepthMeters = snowDepth;
        _lastPrecipCanopyShelterFrac = canopyShelterFrac;
    }

    private void ApplyDynamicEnvironment(
        Meter px,
        Meter pz,
        Meter elevAsl,
        float nx,
        float ny,
        float nz,
        SpeedMps localWindSpeedMps,
        Fraction? solarOverrideWPerM2)
    {
        EnvironmentState env = Weather.SampleEnvironmentAt(
            px, pz, elevAsl,
            Fraction.Of(nx), Fraction.Of(ny), Fraction.Of(nz));
        env = env with
        {
            WindSpeedMps = localWindSpeedMps,
            SolarRadiationWPerM2 = solarOverrideWPerM2 ?? env.SolarRadiationWPerM2,
        };
        if (WeatherTempOffsetC != TempC.C(0.0))
            env = env with { AmbientTempC = env.AmbientTempC + WeatherTempOffsetC.Celsius() };
        Environment = env;
    }

    private void AppendPlayerDynamicWaterObstacles(
        Meter centerXMeters,
        Meter centerZMeters,
        double searchRadiusMeters,
        List<MicroObstacle> destination)
    {
        double cx = centerXMeters.Meters().ToDisplayDouble();
        double cz = centerZMeters.Meters().ToDisplayDouble();
        double radiusSq = searchRadiusMeters * searchRadiusMeters;

        IReadOnlyList<DynamicWaterLogObstacle> logs = Terrain.DynamicWater.Logs;
        for (int i = 0; i < logs.Count; i++)
        {
            DynamicWaterLogObstacle log = logs[i];
            if (log.SourceTag != 0)
                continue;

            double sx = log.StartXMeters.Meters().ToDisplayDouble();
            double sz = log.StartZMeters.Meters().ToDisplayDouble();
            double ex = log.EndXMeters.Meters().ToDisplayDouble();
            double ez = log.EndZMeters.Meters().ToDisplayDouble();
            double mx = 0.5 * (sx + ex);
            double mz = 0.5 * (sz + ez);
            double dx = mx - cx;
            double dz = mz - cz;
            if (dx * dx + dz * dz > radiusSq)
                continue;

            double segX = ex - sx;
            double segZ = ez - sz;
            double lengthM = Math.Max(0.25, Math.Sqrt(segX * segX + segZ * segZ));
            double diamM = Math.Max(0.15, log.RadiusMeters.Meters().ToDisplayDouble() * 2.0);
            double bareBaseY = log.CenterYMeters.Meters().ToDisplayDouble() - 0.5 * diamM;
            double snowLiftM = MicroShelterField.ComputeSnowSurfaceDepthMeters(
                Terrain, Weather, Meter.Create(mx), Meter.Create(mz), Meter.Create(bareBaseY))
                .Meters().ToDisplayDouble();
            double baseY = bareBaseY + snowLiftM;
            float yawRad = MathF.Atan2((float)(-segZ), (float)segX);

            destination.Add(new MicroObstacle(
                Meter.Create(mx),
                Meter.Create(mz),
                Meter.Create(baseY),
                Meter.Create(diamM),
                Meter.Create(lengthM),
                Meter.Create(diamM),
                yawRad,
                Fraction.Zero,
                Fraction.Of(0.18)));
        }

        IReadOnlyList<DynamicWaterBoulderObstacle> boulders = Terrain.DynamicWater.Boulders;
        for (int i = 0; i < boulders.Count; i++)
        {
            DynamicWaterBoulderObstacle boulder = boulders[i];
            if (boulder.SourceTag != 0)
                continue;

            double bx = boulder.CenterXMeters.Meters().ToDisplayDouble();
            double bz = boulder.CenterZMeters.Meters().ToDisplayDouble();
            double dx = bx - cx;
            double dz = bz - cz;
            if (dx * dx + dz * dz > radiusSq)
                continue;

            double diamM = Math.Max(0.25, boulder.RadiusMeters.Meters().ToDisplayDouble() * 2.0);
            double heightM = Math.Max(0.15, boulder.HeightMeters.Meters().ToDisplayDouble());
            Meter snowLift = MicroShelterField.ComputeSnowSurfaceDepthMeters(
                Terrain, Weather, boulder.CenterXMeters, boulder.CenterZMeters, boulder.BaseBedMeters);
            destination.Add(new MicroObstacle(
                boulder.CenterXMeters,
                boulder.CenterZMeters,
                boulder.BaseBedMeters + snowLift,
                Meter.Create(diamM),
                Meter.Create(diamM),
                Meter.Create(heightM),
                0.0f,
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

    private void SyncWatershedHistoryIfNeeded(Meter px, Meter pz, bool allowInitialActivate)
    {
        if (!UseDynamicWeather)
            return;

        int subX = WatershedHistoryConstants.WorldToSubCoord(px);
        int subZ = WatershedHistoryConstants.WorldToSubCoord(pz);
        WorldTimeSeconds targetTime = WorldTimeSeconds.Seconds(Weather.SimTimeSeconds.Seconds());
        long hourSlot = (targetTime.Seconds() / WatershedHistoryConstants.SecondsPerHourFrac).FloorToLong();

        if (!_hasWatershedSync)
        {
            _hasWatershedSync = true;
            _lastWatershedSubX = subX;
            _lastWatershedSubZ = subZ;
            _lastWatershedHourSlot = hourSlot;
            _lastWatershedResetRevision = Weather.ResetRevision;

            bool canAutoActivate = Terrain.TopographyProfile == TerrainTopographyProfile.ContinentalDivideSpine;
            if (Terrain.IsWatershedHistoryInitialized || (canAutoActivate && allowInitialActivate && hourSlot >= 1))
                Terrain.AdvanceWatershedAndEcohydrologyTo(px, pz, targetTime, materializeTargetEcoCell: false);
            return;
        }

        bool resetChanged = Weather.ResetRevision != _lastWatershedResetRevision;
        bool cellChanged = subX != _lastWatershedSubX || subZ != _lastWatershedSubZ;
        bool hourChanged = hourSlot != _lastWatershedHourSlot;

        if (resetChanged || cellChanged || hourChanged)
        {
            _lastWatershedSubX = subX;
            _lastWatershedSubZ = subZ;
            _lastWatershedHourSlot = hourSlot;
            _lastWatershedResetRevision = Weather.ResetRevision;

            bool canAutoActivate = Terrain.TopographyProfile == TerrainTopographyProfile.ContinentalDivideSpine;
            if (Terrain.IsWatershedHistoryInitialized || (canAutoActivate && (allowInitialActivate || resetChanged)))
                Terrain.AdvanceWatershedAndEcohydrologyTo(px, pz, targetTime, materializeTargetEcoCell: false);
        }
    }

    private bool _hasCanopyShadeCache;
    private double _cachedCanopyX;
    private double _cachedCanopyZ;
    private int _cachedCanopyLocalRev;
    private string _cachedCanopySurface = "";
    private Fraction _cachedCanopyShadeFrac;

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
        Meter xMeters, Meter zMeters, double pxD, double pzD, Meter localElevMeters, string surfaceName, int local3x3Rev)
    {
        double dx = pxD - _cachedCanopyX;
        double dz = pzD - _cachedCanopyZ;
        if (_hasCanopyShadeCache
            && (dx * dx + dz * dz) < 0.40 * 0.40
            && local3x3Rev == _cachedCanopyLocalRev
            && string.Equals(surfaceName, _cachedCanopySurface, StringComparison.Ordinal))
            return _cachedCanopyShadeFrac;

        Fraction val = EstimateLocalCanopyShadeFrac(xMeters, zMeters, localElevMeters, surfaceName);
        _hasCanopyShadeCache = true;
        _cachedCanopyX = pxD;
        _cachedCanopyZ = pzD;
        _cachedCanopyLocalRev = local3x3Rev;
        _cachedCanopySurface = surfaceName;
        _cachedCanopyShadeFrac = val;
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
                    Cells.SyncEcoFeaturesIfStale(Terrain, cell);
                    for (int i = 0; i < cell.Features.Count; i++)
                    {
                        WorldFeature f = cell.Features[i];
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
                    EcoCellFeaturesView view = Terrain.GetCellFeatures(subX, subZ);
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

        Fraction treelineGate;
        if (Terrain.IsTrueScaleRockies)
        {
            Meter elevAsl = Terrain.Geology.SampleEffectiveAslMeters(localElevMeters);
            treelineGate = Fraction.One - ((elevAsl - Meter.Create(3380.0)) / Meter.Create(170.0)).Limit01();
        }
        else
        {
            Fraction elevM = localElevMeters.Meters();
            treelineGate = Fraction.One - ((elevM - Fraction.Of(115.0)) / Fraction.Of(35.0)).Limit01();
        }
        Fraction surfaceBase = surfaceName switch
        {
            "duff" or "pine_duff" or "forest" => Fraction.Of(0.55) * treelineGate,
            "grass" => Fraction.Of(0.08) * treelineGate,
            _ => Fraction.Zero,
        };

        return Fraction.Max(surfaceBase, treeShade).Limit01();
    }

    private void ExecuteStep(WorldSeconds step)
    {
        if (UseDynamicWeather)
        {
            Weather.Advance(Second.Seconds(step.Seconds()), WeatherTempOffsetC);
            SyncWatershedHistoryIfNeeded(State.PositionXMeters, State.PositionZMeters, allowInitialActivate: true);
            SyncDynamicEnvironment();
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
            _snowTrackStepAccumSec += step.Seconds().ToDisplayDouble();
            if (_snowTrackStepAccumSec >= 2.0)
            {
                SnowTracks.Step(Second.Create(_snowTrackStepAccumSec), Terrain, Weather, Cells, WeatherTempOffsetC);
                _snowTrackStepAccumSec = 0.0;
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
            effSinkageMeters, _lastSnowSupportBulkDensityKgPerM3);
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
            _strideAccumMeters = 0.0;
            return;
        }

        double stepHorizM = horizDist.Meters().ToDisplayDouble();
        if (stepHorizM <= 1e-6)
            return;

        // Stride length shortens in deep snow sinkage (Richmond et al. 2015, 2019) [D].
        double sinkageM = sinkage.Meters().ToDisplayDouble();
        double baseStrideLengthM = Math.Clamp(0.74 - 0.40 * sinkageM, 0.44, 0.78);
        // Postholing breaks regular marching cadence above 0.12 m sinkage [D].
        double instability = SmoothStep01(0.12, 0.45, sinkageM);
        AngleRad yawRad = AngleRad.Atan2(-_moveDirX, -_moveDirZ);
        Fraction rightX = -_moveDirZ;
        Fraction rightZ = _moveDirX;
        Meter dxMove = nextX - oldX;
        Meter dzMove = nextZ - oldZ;

        DensityKgPerM3 bulkDensity = DensityKgPerM3.KgPerM3(Weather.ComputeSnowBulkDensityKgPerM3(
            CurrentSnowSupport.SnowDepthMeters, Weather.DayOfYear, Environment.AmbientTempC));

        _strideAccumMeters += stepHorizM;
        while (true)
        {
            double strideJitterFrac = instability > 0.0
                ? 0.18 * instability * StepHashSigned(_snowStepCounter, Terrain.Seed, 0, 0x1A2B3C4Du)
                : 0.0;
            double strideLengthM = baseStrideLengthM * (1.0 + strideJitterFrac);
            if (_strideAccumMeters < strideLengthM)
                break;

            _strideAccumMeters -= strideLengthM;
            Fraction backFrac = Fraction.Of(Math.Clamp(_strideAccumMeters / stepHorizM, 0.0, 1.0));
            Meter cx = nextX - dxMove * backFrac;
            Meter cz = nextZ - dzMove * backFrac;

            int cellX = (int)(cx.Meters() * Fraction.Of(10.0)).RoundToLong();
            int cellZ = (int)(cz.Meters() * Fraction.Of(10.0)).RoundToLong();
            double lateralWobbleM = instability > 0.0
                ? 0.065 * instability * StepHashSigned(_snowStepCounter, cellX, cellZ, 0x2F4E6D8Bu)
                : 0.0;
            Meter lateralOffset = Meter.Create((_nextFootIsRight ? 0.11 : -0.11) + lateralWobbleM); // [D] half stance width + posthole balance wobble
            Meter fx = cx + lateralOffset * rightX;
            Meter fz = cz + lateralOffset * rightZ;

            AngleRad yawSplay = instability > 0.0
                ? AngleRad.Radians(0.26 * instability * StepHashSigned(_snowStepCounter, cellX, cellZ, 0x3A5C7E91u))
                : AngleRad.Zero;
            AngleRad stepYaw = yawRad + yawSplay;

            SnowSupportSample stepSupport = CurrentSnowSupport;
            if (instability > 0.0)
            {
                double depthHash = StepHashSigned(_snowStepCounter, cellX, cellZ, 0x4B6D8FA3u);
                Fraction depthJitter = Fraction.Of(1.0 + 0.18 * instability * depthHash);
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

    private static double StepHashSigned(long stepIndex, int coordA, int coordB, uint channelSalt)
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
            double unit = (h >> 11) * (1.0 / (1UL << 53));
            return unit * 2.0 - 1.0;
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
        if (Terrain.TrySampleWatershedSnowSweMeters(px, pz, out Meter wsSwe))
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

    private void UpdateCurrentSnowSupport(
        Meter px,
        Meter pz,
        Meter localElev,
        Meter elevAsl,
        in WaterSample water,
        Fraction canopyShadeFrac,
        TempC localAirTempC,
        Fraction localSolarWPerM2,
        double flatSweM,
        double simTimeSec,
        int local3x3Rev)
    {
        Fraction springMeltFrac = ComputeSpringMeltFrac(localAirTempC, localSolarWPerM2);
        double pxD = px.Meters().ToDisplayDouble();
        double pzD = pz.Meters().ToDisplayDouble();
        double shadeD = canopyShadeFrac.ToDisplayDouble();
        double springMeltD = springMeltFrac.ToDisplayDouble();
        double snowDx = pxD - _cachedSnowX;
        double snowDz = pzD - _cachedSnowZ;

        bool needSpatialRecompute = !_hasSnowSpatialCache
            || (snowDx * snowDx + snowDz * snowDz) >= 1.00 * 1.00
            || local3x3Rev != _cachedSnowCellsRevision
            || Terrain.DynamicWater.ObstacleRevision != _cachedSnowWaterObstacleRevision
            || Weather.Override != _cachedSnowOverride
            || (simTimeSec == _cachedSnowSimTimeSec && Weather.SnowpackRevision != _cachedSnowSnowpackRevision)
            || Weather.ResetRevision != _cachedSnowResetRevision
            || Math.Abs(flatSweM - _cachedSnowFlatSweM) >= 0.005
            || Math.Abs(shadeD - _cachedSnowCanopyShade) >= 0.02
            || Math.Abs(springMeltD - _cachedSnowSpringMeltFrac) >= 0.02
            || simTimeSec < _cachedSnowSimTimeSec
            || Math.Abs(simTimeSec - _cachedSnowSimTimeSec) >= 300.0;

        if (needSpatialRecompute)
        {
            Meter baseSnowMeters;
            if (Terrain.TrySampleWatershedSnowSweMeters(px, pz, out Meter wsSwe))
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
                    if (water.WetnessFrac > Fraction.Zero || Terrain.Hydrology.FindNearestStream(px, pz, Meter.Create(4.5)).Found)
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
            double baseSnowM = baseSnowMeters.Meters().ToDisplayDouble();
            double topoDrift = 1.0;
            double canopyWellMult = 1.0;
            double obstacleWindDriftMult = 1.0;
            double maxObstacleWeakness = 0.0;

            if (baseSnowM > 1e-6)
            {
                topoDrift = SnowpackPhysics.ComputeTopographicDriftMultiplierFrac(
                    Terrain, Weather, px, pz, canopyShadeFrac).ToDisplayDouble();
                EvaluateLocalSnowFeatureEffects(
                    px, pz, canopyShadeFrac, springMeltFrac,
                    out canopyWellMult,
                    out obstacleWindDriftMult,
                    out maxObstacleWeakness);
            }
            else
            {
                baseSnowM = 0.0;
            }

            _hasSnowSpatialCache = true;
            _cachedSnowX = pxD;
            _cachedSnowZ = pzD;
            _cachedSnowCellsRevision = local3x3Rev;
            _cachedSnowWaterObstacleRevision = Terrain.DynamicWater.ObstacleRevision;
            _cachedSnowOverride = Weather.Override;
            _cachedSnowSnowpackRevision = Weather.SnowpackRevision;
            _cachedSnowResetRevision = Weather.ResetRevision;
            _cachedSnowFlatSweM = flatSweM;
            _cachedSnowCanopyShade = shadeD;
            _cachedSnowSpringMeltFrac = springMeltD;
            _cachedSnowSimTimeSec = simTimeSec;

            _cachedSnowBaseM = baseSnowM;
            _cachedSnowTopoDrift = topoDrift;
            _cachedSnowCanopyWellMult = canopyWellMult;
            _cachedSnowObsDriftMult = obstacleWindDriftMult;
            _cachedSnowMaxWeakness = maxObstacleWeakness;
        }

        LoadKg totalLoadKg = LoadKg.Kg(_packKg.Kg() + _handCarryKg.Kg());
        bool needEvalRecompute = needSpatialRecompute
            || !_hasSnowSupportEval
            || localAirTempC != _lastSnowSupportAirTempC
            || springMeltFrac != _lastSnowSupportSpringMeltFrac
            || _body.State.BodyMassKg != _lastSnowSupportBodyMassKg
            || _packKg != _lastSnowSupportPackKg
            || _handCarryKg != _lastSnowSupportHandCarryKg;

        if (needEvalRecompute)
            EvaluateSnowSupportFromSpatialCache(localAirTempC, springMeltFrac, _body.State.BodyMassKg, totalLoadKg);
    }

    private void EvaluateSnowSupportFromSpatialCache(
        TempC localAirTempC,
        Fraction springMeltFrac,
        MassKg bodyMassKg,
        LoadKg totalLoadKg)
    {
        if (_cachedSnowBaseM <= 1e-6)
        {
            DensityKgPerM3 zeroDensity = DensityKgPerM3.KgPerM3(
                Weather.ComputeSnowBulkDensityKgPerM3(Meter.Zero, Weather.DayOfYear, localAirTempC));
            CurrentSnowSupport = SnowpackPhysics.EvaluateSnowSupport(
                Meter.Zero,
                zeroDensity,
                Fraction.One,
                Fraction.Zero,
                springMeltFrac,
                bodyMassKg,
                totalLoadKg);
            _lastSnowSupportBulkDensityKgPerM3 = zeroDensity;
        }
        else
        {
            double emergentDepthMult = Math.Clamp(
                _cachedSnowTopoDrift * _cachedSnowObsDriftMult * _cachedSnowCanopyWellMult, 0.10, 2.20);
            Meter localSnowDepthM = Meter.Create(_cachedSnowBaseM * emergentDepthMult);
            // Wind-slab sintering comes from wind-packed topographic & obstacle drifts (not loose bough unloading).
            Fraction windDriftMultFrac = Fraction.Of(Math.Clamp(_cachedSnowTopoDrift * _cachedSnowObsDriftMult, 0.25, 2.0));
            DensityKgPerM3 bulkDensity = DensityKgPerM3.KgPerM3(
                Weather.ComputeSnowBulkDensityKgPerM3(localSnowDepthM, Weather.DayOfYear, localAirTempC));

            CurrentSnowSupport = SnowpackPhysics.EvaluateSnowSupport(
                localSnowDepthM,
                bulkDensity,
                windDriftMultFrac,
                Fraction.Of(_cachedSnowMaxWeakness),
                springMeltFrac,
                bodyMassKg,
                totalLoadKg);
            _lastSnowSupportBulkDensityKgPerM3 = bulkDensity;
        }

        _hasSnowSupportEval = true;
        _lastSnowSupportAirTempC = localAirTempC;
        _lastSnowSupportSpringMeltFrac = springMeltFrac;
        _lastSnowSupportBodyMassKg = bodyMassKg;
        _lastSnowSupportPackKg = _packKg;
        _lastSnowSupportHandCarryKg = _handCarryKg;
        _lastSnowSupportLoadKg = totalLoadKg;
    }

    private void EvaluateLocalSnowFeatureEffects(
        Meter px,
        Meter pz,
        Fraction canopyShadeFrac,
        Fraction springMeltFrac,
        out double canopyWellMult,
        out double obstacleWindDriftMult,
        out double maxObstacleWeakness)
    {
        canopyWellMult = 1.0;
        obstacleWindDriftMult = 1.0;
        maxObstacleWeakness = 0.0;

        double pxD = px.Meters().ToDisplayDouble();
        double pzD = pz.Meters().ToDisplayDouble();
        Fraction windDirX = SnowpackPhysics.PrevailingWinterWindDirXFrac;
        Fraction windDirZ = SnowpackPhysics.PrevailingWinterWindDirZFrac;

        CellCoord centerCoord = CellCoord.FromWorld(px, pz);
        Fraction wellMultF = Fraction.One;
        Fraction driftMultF = Fraction.One;
        Fraction maxWeakF = Fraction.Zero;
        Fraction maxDistSqF = Fraction.Of(17.5 * 17.5);
        Fraction coniferDistF = Fraction.Of(5.5);
        Fraction trunkDistF = Fraction.Of(2.2);

        for (int cz = -1; cz <= 1; cz++)
        {
            for (int cx = -1; cx <= 1; cx++)
            {
                int subX = centerCoord.CellX + cx;
                int subZ = centerCoord.CellZ + cz;
                var coord = new CellCoord(subX, subZ);
                if (Cells.TryGet(coord, out CellState? cell) && cell is not null)
                {
                    Cells.SyncEcoFeaturesIfStale(Terrain, cell);
                    List<WorldFeature> features = cell.Features;
                    for (int i = 0; i < features.Count; i++)
                    {
                        WorldFeature f = features[i];
                        double fx = f.XMeters.Meters().ToDisplayDouble();
                        double fz = f.ZMeters.Meters().ToDisplayDouble();
                        double dx = pxD - fx;
                        double dz = pzD - fz;
                        double distSq = dx * dx + dz * dz;
                        if (distSq > 17.5 * 17.5)
                            continue;

                        double distM = Math.Sqrt(distSq);
                        AngleRad yaw = AngleRad.Radians(f.YawRadians);

                        if (f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree)
                        {
                            if (f.Kind == FeatureKind.ConiferTree && distM < 5.5)
                            {
                                SnowpackPhysics.ComputeConiferCanopySnowFactors(
                                    f.HeightMeters,
                                    f.ScaleFrac,
                                    f.DeadnessFrac,
                                    Meter.Create(distM),
                                    out Fraction deficitFrac,
                                    out Fraction bermFrac);
                                wellMultF = wellMultF * (Fraction.One - deficitFrac + bermFrac).LimitTo(Fraction.Of(0.12), Fraction.Of(1.45));
                            }
                            if (distM < 2.2)
                            {
                                Meter trunkR = WorldCellStore.EstimateTreeTrunkClearanceRadiusMeters(f.HeightMeters);
                                Fraction trunkMelt = SnowpackPhysics.ComputeTrunkRadiativeMeltFrac(
                                    trunkR, Meter.Create(distM), springMeltFrac);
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
                            if (Meter.Create(distM) < bounds.WeaknessCheckRadiusMeters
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
                    EcoCellFeaturesView view = Terrain.GetCellFeatures(subX, subZ);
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
                        Meter diam = Meter.Max(Meter.Create(0.18), lg.RadiusMeters * Fraction.Of(2.0));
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
        canopyWellMult = wellMultF.ToDisplayDouble();
        obstacleWindDriftMult = driftMultF.ToDisplayDouble();
        maxObstacleWeakness = maxWeakF.ToDisplayDouble();

        IReadOnlyList<DynamicWaterLogObstacle> dynLogs = Terrain.DynamicWater.Logs;
        for (int i = 0; i < dynLogs.Count; i++)
        {
            DynamicWaterLogObstacle log = dynLogs[i];
            if (log.SourceTag != 0) continue;
            double sx = log.StartXMeters.Meters().ToDisplayDouble();
            double sz = log.StartZMeters.Meters().ToDisplayDouble();
            double ex = log.EndXMeters.Meters().ToDisplayDouble();
            double ez = log.EndZMeters.Meters().ToDisplayDouble();
            double mx = 0.5 * (sx + ex);
            double mz = 0.5 * (sz + ez);
            double dx = pxD - mx;
            double dz = pzD - mz;
            if (dx * dx + dz * dz > 17.5 * 17.5) continue;
            double segX = ex - sx;
            double segZ = ez - sz;
            Meter lenM = Meter.Create(Math.Max(0.25, Math.Sqrt(segX * segX + segZ * segZ)));
            Meter diamM = Meter.Create(Math.Max(0.15, log.RadiusMeters.Meters().ToDisplayDouble() * 2.0));
            AngleRad yawRad = AngleRad.Atan2(Fraction.Of(-segZ), Fraction.Of(segX));
            double weak = SnowpackPhysics.EvaluateObstacleSnowWeaknessFrac(
                px, pz, Meter.Create(mx), Meter.Create(mz), diamM, lenM, diamM,
                yawRad, isRockOrLog: true, springMeltFrac).ToDisplayDouble();
            maxObstacleWeakness = Math.Max(maxObstacleWeakness, weak);
        }

        IReadOnlyList<DynamicWaterBoulderObstacle> dynBoulders = Terrain.DynamicWater.Boulders;
        for (int i = 0; i < dynBoulders.Count; i++)
        {
            DynamicWaterBoulderObstacle boulder = dynBoulders[i];
            if (boulder.SourceTag != 0) continue;
            double bx = boulder.CenterXMeters.Meters().ToDisplayDouble();
            double bz = boulder.CenterZMeters.Meters().ToDisplayDouble();
            double dx = pxD - bx;
            double dz = pzD - bz;
            if (dx * dx + dz * dz > 17.5 * 17.5) continue;
            Meter diamM = Meter.Create(Math.Max(0.25, boulder.RadiusMeters.Meters().ToDisplayDouble() * 2.0));
            Meter heightM = Meter.Create(Math.Max(0.15, boulder.HeightMeters.Meters().ToDisplayDouble()));
            double weak = SnowpackPhysics.EvaluateObstacleSnowWeaknessFrac(
                px, pz, boulder.CenterXMeters, boulder.CenterZMeters, diamM, diamM, heightM,
                AngleRad.Zero, isRockOrLog: true, springMeltFrac).ToDisplayDouble();
            maxObstacleWeakness = Math.Max(maxObstacleWeakness, weak);
        }
    }

    private static Fraction ComputeSpringMeltFrac(TempC airTempC, Fraction solarWPerM2)
    {
        double tempD = airTempC.Celsius().ToDisplayDouble();
        double solarD = solarWPerM2.ToDisplayDouble();
        double tempMelt = SmoothStep01(-0.5, 4.5, tempD);
        double solarMelt = SmoothStep01(180.0, 620.0, solarD) * SmoothStep01(-4.0, 1.0, tempD);
        return Fraction.Of(Math.Clamp(Math.Max(tempMelt, 0.70 * solarMelt), 0.0, 1.0));
    }

    private static double SmoothStep01(double e0, double e1, double x)
    {
        double u = Math.Clamp((x - e0) / (e1 - e0), 0.0, 1.0);
        return u * u * (3.0 - 2.0 * u);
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
            if (!_hasSnowSupportEval || totalLoadKg != _lastSnowSupportLoadKg)
            {
                if (_hasSnowSpatialCache)
                {
                    Fraction springMeltFrac = ComputeSpringMeltFrac(Environment.AmbientTempC, Environment.SolarRadiationWPerM2);
                    EvaluateSnowSupportFromSpatialCache(
                        Environment.AmbientTempC,
                        springMeltFrac,
                        _body.State.BodyMassKg,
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
