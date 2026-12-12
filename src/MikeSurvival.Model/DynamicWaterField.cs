using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

/// <summary>Thread-safe immutable snapshot of player-placed <see cref="DynamicWaterField"/> logs and boulders.</summary>
public readonly struct DynamicWaterObstacleSnapshot
{
    public static readonly DynamicWaterObstacleSnapshot Empty = new(
        Array.Empty<DynamicWaterLogObstacle>(),
        Array.Empty<DynamicWaterBoulderObstacle>(),
        0);

    public DynamicWaterLogObstacle[] Logs { get; }
    public DynamicWaterBoulderObstacle[] Boulders { get; }
    public int ObstacleRevision { get; }

    public DynamicWaterObstacleSnapshot(
        DynamicWaterLogObstacle[] logs,
        DynamicWaterBoulderObstacle[] boulders,
        int obstacleRevision)
    {
        Logs = logs ?? Array.Empty<DynamicWaterLogObstacle>();
        Boulders = boulders ?? Array.Empty<DynamicWaterBoulderObstacle>();
        ObstacleRevision = obstacleRevision;
    }
}

/// <summary>
/// World-scale sparse active-block 2D shallow-water solver (Audusse et al. 2004 hydrostatic
/// reconstruction + HLL Riemann flux + semi-implicit Manning bed friction) coupled directly to
/// <see cref="TerrainField"/> and <see cref="HydrologyField"/> across arbitrary signed (Bx, Bz)
/// 16 m × 16 m blocks.
/// </summary>
public sealed class DynamicWaterField
{
    public const int BlockCells = 64;
    public const float CellSizeMeters = 0.25f;
    public const float BlockSpanMeters = 16.0f;

    private const double GravityMps2 = 9.80665;
    private const double CellSizeD = 0.25;
    private const double BlockSpanD = 16.0;
    private const double DryEpsMeters = 1e-7;
    private const double DesingEpsMeters = 0.006;
    private const double DesingEps4 = DesingEpsMeters * DesingEpsMeters * DesingEpsMeters * DesingEpsMeters;
    private const double WakeDepthThresholdMeters = 0.0015;
    private const double SleepDeltaThresholdMeters = 3.5e-5;
    private const double SleepSettleSeconds = 2.2;
    private const double NoWeirSentinel = -1e9;
    private const double MaxStepDeltaSec = 0.15;
    private const int MaxSubstepsPerStep = 16;

    // Watershed hydrology & fluvial morphodynamics constants (grounded in primary literature):
    // Hock (1999, 2003) degree-day + radiation snowmelt parameters
    private const double DdfMmPerDayC = 4.5;
    private const double ASnowMeltMmPerDayCWPerM2 = 0.008;
    // Rawls et al. (1983) sandy loam Green-Ampt infiltration parameters
    private const double SoilKsMps = 1.09e-2 / 3600.0;
    private const double SoilEffectivePorosityFrac = 0.412;
    private const double SoilSuctionHeadMeters = 0.1101;
    // Freeze & Cherry (1979) / Wigmosta et al. (1994) DHSVM lateral Darcy conductivity
    private const double SoilKLatMps = 1.0 / 3600.0;
    // Wong & Parker (2006), Parker (1990), Wu & Wang (2006), Julien (2010) sediment parameters
    private const double DefaultBaseD50Meters = 0.008;
    private const double SedimentSpecificGravity = 2.65;
    private const double SedimentPorosityFrac = 0.35;
    private const double CriticalShieldsTauStar = 0.0495;
    private const double GeologyBoulderCellSpanMeters = 54.0;
    private static readonly double TanSoilRepose = Math.Tan(32.0 * Math.PI / 180.0);

    // Water sink parameters: Penman (1948) / Shuttleworth (1993); Hood et al. (1999);
    // Rosenberry et al. (2015) / Kahn et al. (2008); Priestley-Taylor (1972) / Blanken et al. (2009)
    private const double SecondsPerDayD = 86_400.0;
    private const double MmPerDayToMps = 0.001 / SecondsPerDayD;
    private const double LatentHeatVaporMjPerKg = 2.45;
    private const double AtmosScaleHeightMeters = 8434.5;
    private const double PsychrometricCoeffPerC = 0.000665;
    private const double WaterNetRadShortwaveFrac = 0.68;
    private const double SoilNetRadShortwaveFrac = 0.65;
    private const double SnowSublimationBaseMmPerDayKpa = 0.95;
    private const double SnowSublimationWindCoeffPerMps = 0.45;
    private const double SnowSublimationMaxMmPerDay = 2.2;
    private const double LakebedSeepageMedianMmPerDay = 6.0;
    private const double LakebedSeepageFullDepthMeters = 0.15;
    private const double DeepBedrockPercolationMmPerDay = 0.40;
    private const double PriestleyTaylorAlpha = 1.26;
    private const double EtTempDormancyCeilingC = 6.0;
    private const double EtSoilMoistureSaturationThresholdFrac = 0.60;

    // River & lake ice cover constants (grounded in primary literature):
    // Ashton (1986, 1989); Leppäranta (1993); Sturm et al. (1997);
    // Michel et al. (1982); Matousek (1984); Turcotte & Morse (2011, 2013);
    // Kivisild (1959) / Pariset & Hausser (1961); Bilello (1980).
    private const double IceConductivityWPerMK = 2.21;
    private const double IceDensityKgPerM3 = 917.0;
    private const double WaterLatentHeatFusionJPerKg = 334_000.0;
    private const double UnderIceHeatCoeff = 1_622.0;
    private const double BilelloMeltMetersPerDayC = 0.010;
    private const double BorderIceMaxSpeedMps = 1.20;
    private const double CriticalFroudeBridge = 0.12;
    private const double MaxRiverIceThicknessMeters = 0.85;

    private static readonly Meter DefaultActiveRadiusMeters = Meter.Create(44.0);
    private static readonly Meter DefaultUnloadRadiusMeters = WorldGrid.L3Meters;
    private static readonly Meter DefaultLogRadiusMeters = Meter.Create(0.24);
    private static readonly Meter DefaultBoulderRadiusMeters = Meter.Create(0.95);
    private static readonly Meter DefaultBoulderHeightMeters = Meter.Create(0.55);
    private static readonly Meter HydraulicObstacleMinRadiusMeters = Meter.Create(0.45);
    private static readonly Meter HydraulicObstacleMinHeightMeters = Meter.Create(0.38);
    private static readonly Meter DefaultRemoveRadiusMeters = Meter.Create(2.5);

    private readonly TerrainField _terrain;
    private readonly RockiesGeologyField? _geology;
    private readonly double _minBedElevationMeters;
    private readonly object _simLock = new();
    private readonly ConcurrentDictionary<(int Bx, int Bz), WaterBlock> _blocks = new();
    private readonly ConcurrentDictionary<(int Bx, int Bz), double[]> _persistedBedDeltas = new();
    private readonly ConcurrentDictionary<(int Bx, int Bz), int> _persistedBlockBedRevisions = new();
    private readonly HashSet<(int Bx, int Bz)> _knownDryStaticBlocks = new();
    private readonly HashSet<(int Bx, int Bz)> _playerEditedBlocks = new();
    private readonly HashSet<CellCoord> _dirtyBedCells = new();
    private readonly List<WaterBlock> _awakeList = new();
    private readonly HashSet<WaterBlock> _awakeSet = new();
    private readonly List<WaterBlock> _watershedList = new();
    private readonly HashSet<WaterBlock> _watershedSet = new();
    private readonly List<(int Bx, int Bz)> _pendingWakes = new();
    private readonly List<(int Bx, int Bz)> _evictQueue = new();
    private readonly List<StreamReachSegment> _probeSegments = new();
    private readonly Dictionary<(int Cx, int Cz), List<GeologyBuriedBoulder>> _cellBuriedBoulderCache = new();
    private readonly HashSet<long> _exhumedGeologyBoulderIds = new();
    private readonly HashSet<long> _liveExhumedGeologyBoulderIds = new();
    private readonly Dictionary<int, List<long>> _exhumedIdsByTag = new();
    private readonly List<DynamicWaterLogObstacle> _logs = new();
    private readonly List<DynamicWaterBoulderObstacle> _boulders = new();
    private readonly List<DynamicWaterBoulderObstacle> _geologyBoulders = new();
    private readonly object _geologyLock = new();
    private DynamicWaterObstacleSnapshot _cachedPlayerObstacleSnapshot = DynamicWaterObstacleSnapshot.Empty;
    private int _cachedPlayerObstacleSnapshotRev = -1;
    private readonly object _dirtyBedCellsLock = new();
    private readonly Action<int> _parallelStepBody;

    private RockiesWeatherModel? _weather;
    private bool _liveWatershedSourcesEnabled;
    private bool _liveDirtCarvingEnabled;
    private float _liveCarvingMorfac = 1.0f;
    private double _manningN = 0.042;
    private double _seasonalFlowScale = 1.0;
    private bool _hasExplicitSeasonalFlowScale;
    private static readonly Fraction SecondsPerHourFrac = Fraction.Of(3600.0);

    private int _lastWeatherResetRevision = -1;
    private long _lastWatershedSyncHourSlot = long.MinValue;
    private int _lastObservedWaterStageRevision = -1;
    private double _simTimeSeconds;
    private double _lastStepMs;
    private int _lastSubsteps;
    private int _nextObstacleId = 1;
    private int _bedRevision;
    private int _obstacleRevision;
    private int _surfaceStateRevision;
    private int _exhumedGeologyBoulderCount;
    private bool _hasFocus;
    private double _focusXMeters;
    private double _focusZMeters;
    private bool _hasFocusSubCell;
    private int _lastFocusSubX;
    private int _lastFocusSubZ;
    private double _activeRadiusMeters = 44.0;
    private float _slowPhysicsIntervalSec;
    private double _slowPhysicsAccumSec;
    private double _slowCrossBlockAccumSec;
    private int _slowPhysicsSliceIndex;
    private double _pendingSurfaceStateDeltaMeters;
    private Fraction _stepDtF;
    private Fraction _stepDtOverDxF;
    private Fraction _stepInvDxF;
    private Fraction _stepManningN2GF;
    private Fraction _stepWatershedDtF;
    private Fraction _stepWatershedSimNowF;
    private Fraction _stepMorfacF;
    private Fraction _stepSlumpAlphaF;
    private bool _stepAnyExternalBoulder;

    internal DynamicWaterField(
        TerrainField terrain,
        RockiesGeologyField? geology = null)
    {
        _terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        _geology = geology;
        _minBedElevationMeters = -_terrain.ValleyDatumAslMeters.Meters().ToDisplayDouble();
        _parallelStepBody = i => _awakeList[i].StepInterior(_stepDtF, _stepDtOverDxF, _stepInvDxF, _stepManningN2GF);
    }

    public bool HasActiveBlocks => !_blocks.IsEmpty;
    public int ActiveBlockCount => _blocks.Count;
    public bool HasBedEdits => !_persistedBedDeltas.IsEmpty;
    public int BedRevision => Volatile.Read(ref _bedRevision);
    public int ObstacleRevision => Volatile.Read(ref _obstacleRevision);
    public int SurfaceStateRevision => Volatile.Read(ref _surfaceStateRevision);

    /// <summary>
    /// Thread-safe query returning the highest per-block bed revision among active blocks
    /// intersecting [minXMeters, maxXMeters] × [minZMeters, maxZMeters] (or 0 if none are carved).
    /// </summary>
    public int GetMaxBedRevisionInBounds(
        Meter minXMeters,
        Meter maxXMeters,
        Meter minZMeters,
        Meter maxZMeters)
    {
        double minX = minXMeters.Meters().ToDisplayDouble();
        double maxX = maxXMeters.Meters().ToDisplayDouble();
        double minZ = minZMeters.Meters().ToDisplayDouble();
        double maxZ = maxZMeters.Meters().ToDisplayDouble();
        if (maxX < minX) (minX, maxX) = (maxX, minX);
        if (maxZ < minZ) (minZ, maxZ) = (maxZ, minZ);

        int bx0 = WorldToBlockCoord(minX);
        int bx1 = maxX - minX > 1e-6 ? WorldToBlockCoord(maxX - 1e-6) : bx0;
        int bz0 = WorldToBlockCoord(minZ);
        int bz1 = maxZ - minZ > 1e-6 ? WorldToBlockCoord(maxZ - 1e-6) : bz0;

        int maxRev = 0;
        for (int bz = bz0; bz <= bz1; bz++)
        {
            for (int bx = bx0; bx <= bx1; bx++)
            {
                if (_blocks.TryGetValue((bx, bz), out WaterBlock? blk))
                {
                    int rev = blk.BlockBedRevision;
                    if (rev > maxRev) maxRev = rev;
                }
            }
        }
        return maxRev;
    }
    public int ExhumedGeologyBoulderCount => Volatile.Read(ref _exhumedGeologyBoulderCount);
    public RockiesWeatherModel? ActiveWeather => Volatile.Read(ref _weather);
    public Second SimTimeSeconds => Second.Create(_simTimeSeconds);
    public IReadOnlyList<DynamicWaterLogObstacle> Logs
    {
        get { lock (_geologyLock) { return _logs.ToArray(); } }
    }
    public IReadOnlyList<DynamicWaterBoulderObstacle> Boulders
    {
        get { lock (_geologyLock) { return _boulders.ToArray(); } }
    }
    public IReadOnlyList<DynamicWaterBoulderObstacle> GeologyBoulders
    {
        get { lock (_geologyLock) { return _geologyBoulders.ToArray(); } }
    }

    /// <summary>Returns a thread-safe immutable snapshot of player-placed logs and boulders (<c>SourceTag == 0</c>).</summary>
    public DynamicWaterObstacleSnapshot SnapshotPlayerObstacles()
    {
        lock (_geologyLock)
        {
            int rev = ObstacleRevision;
            if (_cachedPlayerObstacleSnapshotRev == rev)
                return _cachedPlayerObstacleSnapshot;

            int logCount = 0;
            for (int i = 0; i < _logs.Count; i++)
            {
                if (_logs[i].SourceTag == 0)
                    logCount++;
            }

            DynamicWaterLogObstacle[] logs = logCount > 0
                ? new DynamicWaterLogObstacle[logCount]
                : Array.Empty<DynamicWaterLogObstacle>();
            if (logCount > 0)
            {
                int k = 0;
                for (int i = 0; i < _logs.Count; i++)
                {
                    if (_logs[i].SourceTag == 0)
                        logs[k++] = _logs[i];
                }
            }

            int boulderCount = 0;
            for (int i = 0; i < _boulders.Count; i++)
            {
                if (_boulders[i].SourceTag == 0)
                    boulderCount++;
            }

            DynamicWaterBoulderObstacle[] boulders = boulderCount > 0
                ? new DynamicWaterBoulderObstacle[boulderCount]
                : Array.Empty<DynamicWaterBoulderObstacle>();
            if (boulderCount > 0)
            {
                int k = 0;
                for (int i = 0; i < _boulders.Count; i++)
                {
                    if (_boulders[i].SourceTag == 0)
                        boulders[k++] = _boulders[i];
                }
            }

            _cachedPlayerObstacleSnapshot = new DynamicWaterObstacleSnapshot(logs, boulders, rev);
            _cachedPlayerObstacleSnapshotRev = rev;
            return _cachedPlayerObstacleSnapshot;
        }
    }

    /// <summary>Enables live precipitation, Hock snowmelt, Green-Ampt infiltration, and Darcy subsurface springs.</summary>
    public bool LiveWatershedSourcesEnabled
    {
        get => Volatile.Read(ref _liveWatershedSourcesEnabled);
        set
        {
            lock (_simLock)
            {
                if (_liveWatershedSourcesEnabled == value) return;
                Volatile.Write(ref _liveWatershedSourcesEnabled, value);
                if (value)
                {
                    InitializeExistingBlocksWatershed();
                    Second now = Second.Create(_simTimeSeconds);
                    foreach (KeyValuePair<(int, int), WaterBlock> kv in _blocks)
                        kv.Value.LastWatershedUpdateTimeSeconds = now;
                }
            }
        }
    }

    /// <summary>Enables live Wong-Parker/Exner dirt carving, Parker armoring, 32-degree slumping, and boulder exhumation.</summary>
    public bool LiveDirtCarvingEnabled
    {
        get => Volatile.Read(ref _liveDirtCarvingEnabled);
        set
        {
            lock (_simLock)
            {
                if (_liveDirtCarvingEnabled == value) return;
                Volatile.Write(ref _liveDirtCarvingEnabled, value);
                if (value)
                {
                    InitializeExistingBlocksWatershed();
                    Second now = Second.Create(_simTimeSeconds);
                    foreach (KeyValuePair<(int, int), WaterBlock> kv in _blocks)
                        kv.Value.LastCarvingUpdateTimeSeconds = now;
                }
            }
        }
    }

    /// <summary>Morphological acceleration factor (default 1.0 real-time; 50-250 for accelerated carving tests).</summary>
    public float LiveCarvingMorfac
    {
        get => Volatile.Read(ref _liveCarvingMorfac);
        set
        {
            float clamped = float.IsFinite(value) ? Math.Max(0.0f, value) : 0.0f;
            lock (_simLock)
            {
                bool resuming = _liveDirtCarvingEnabled && _liveCarvingMorfac <= 0.0f && clamped > 0.0f;
                Volatile.Write(ref _liveCarvingMorfac, clamped);
                if (resuming)
                {
                    Second now = Second.Create(_simTimeSeconds);
                    foreach (KeyValuePair<(int, int), WaterBlock> kv in _blocks)
                        kv.Value.LastCarvingUpdateTimeSeconds = now;
                }
            }
        }
    }

    /// <summary>Optional interval (seconds) to decouple slow watershed &amp; fluvial carving physics (0 = run every step).</summary>
    public float SlowPhysicsIntervalSec
    {
        get => Volatile.Read(ref _slowPhysicsIntervalSec);
        set
        {
            float clamped = float.IsFinite(value) ? Math.Max(0.0f, value) : 0.0f;
            lock (_simLock)
            {
                Volatile.Write(ref _slowPhysicsIntervalSec, clamped);
            }
        }
    }

    /// <summary>Attaches a live RockiesWeatherModel and couples flow, moisture, and snowpack to terrain weather state.</summary>
    public void AttachWeather(RockiesWeatherModel? weather)
    {
        if (weather != null)
            _terrain.AttachWeather(weather);

        lock (_simLock)
        {
            Volatile.Write(ref _weather, weather);
            if (weather != null)
            {
                _lastWeatherResetRevision = weather.ResetRevision;
                _lastWatershedSyncHourSlot = long.MinValue;
                if (!_hasExplicitSeasonalFlowScale && _hasFocus)
                    SyncSeasonalFlowScaleFromWeather(weather);

                Second now = Second.Create(_simTimeSeconds);
                foreach (WaterBlock blk in _blocks.Values)
                {
                    EnsureBlockWatershedInitialized(blk);
                    blk.SeedSnowFromWeather(weather, _terrain);
                    blk.SeedIceFromWeather(weather);
                    blk.LastWatershedUpdateTimeSeconds = now;
                }
                Interlocked.Increment(ref _surfaceStateRevision);
            }
            else
            {
                _lastWeatherResetRevision = -1;
                _lastWatershedSyncHourSlot = long.MinValue;
            }
        }
    }

    public ManningRoughness ManningN
    {
        get => ManningRoughness.Of(_manningN);
        set => _manningN = value.N().ToDisplayDouble();
    }

    internal bool HasExplicitSeasonalFlowScale => _hasExplicitSeasonalFlowScale;

    /// <summary>
    /// Authoritative seasonal runoff ratio Q(reach, t) / Q_ref clamped to [0.20, 2.50], driving
    /// unified watershed stage eta_watershed(t) and Manning open-channel equilibrium identically
    /// across both far static cells and near active 2D dynamic blocks.
    /// </summary>
    public Fraction SeasonalFlowScaleFrac
    {
        get => Fraction.Of(_seasonalFlowScale);
        set
        {
            lock (_simLock)
            {
                _hasExplicitSeasonalFlowScale = true;
                double next = Math.Clamp(value.ToDisplayDouble(), 0.20, 2.50);
                if (Math.Abs(next - _seasonalFlowScale) > 0.01)
                {
                    _seasonalFlowScale = next;
                    InvalidateAllBlockBoundaries();
                    _knownDryStaticBlocks.Clear();
                    WakeAllBlocks();
                    Interlocked.Increment(ref _surfaceStateRevision);
                }
                else
                {
                    _seasonalFlowScale = next;
                }
            }
        }
    }

    private void InvalidateAllBlockBoundaries()
    {
        foreach (WaterBlock blk in _blocks.Values)
            blk.InvalidateBoundaryStrips();
    }

    private void MarkPlayerHydraulicEditInBounds(double minX, double minZ, double maxX, double maxZ)
    {
        int bx0 = WorldToBlockCoord(minX) - 1;
        int bx1 = WorldToBlockCoord(maxX) + 1;
        int bz0 = WorldToBlockCoord(minZ) - 1;
        int bz1 = WorldToBlockCoord(maxZ) + 1;
        for (int bz = bz0; bz <= bz1; bz++)
        {
            for (int bx = bx0; bx <= bx1; bx++)
            {
                _playerEditedBlocks.Add((bx, bz));
                if (_blocks.TryGetValue((bx, bz), out WaterBlock? blk))
                    blk.HasPlayerHydraulicEdit = true;
            }
        }
    }

    private void SyncSeasonalFlowScaleFromWeather(RockiesWeatherModel weather)
    {
        WorldTimeSeconds targetTime = WorldTimeSeconds.Seconds(weather.SimTimeSeconds.Seconds());
        _lastWatershedSyncHourSlot = (targetTime.Seconds() / SecondsPerHourFrac).FloorToLong();
        int stageRev = _terrain.Unified2mHydrologyRevision;
        _lastObservedWaterStageRevision = stageRev;

        // Strict observer independence: inspect each allocated block's own flow scale and terrain stage revision.
        bool anyBlockUpdated = false;
        foreach (WaterBlock blk in _blocks.Values)
        {
            Meter blkCx = Meter.Create(blk.OriginXMeters + BlockSpanD * 0.5);
            Meter blkCz = Meter.Create(blk.OriginZMeters + BlockSpanD * 0.5);

            Fraction blkFlowScale = _terrain.SampleAuthoritativeFlowScaleFrac(blkCx, blkCz);
            bool revChanged = stageRev != blk.LastSeededWaterStageRevision;
            bool flowChanged = (blkFlowScale - blk.LastSeededFlowScale).Abs() > Fraction.Of(0.015);
            if (revChanged || flowChanged)
            {
                blk.InvalidateBoundaryStrips();
                blk.StampStageSync(stageRev, blkFlowScale);
                if (blk.IsAwake || blk.WetCellCount > 0)
                    blk.Wake();
                anyBlockUpdated = true;
            }
        }

        if (anyBlockUpdated)
        {
            _knownDryStaticBlocks.Clear();
            Interlocked.Increment(ref _surfaceStateRevision);
        }
    }

    private void SyncWeatherStateIfNeeded()
    {
        RockiesWeatherModel? weather = Volatile.Read(ref _weather);
        if (weather == null) return;

        int resetRev = weather.ResetRevision;
        if (resetRev != _lastWeatherResetRevision)
        {
            _lastWeatherResetRevision = resetRev;
            _lastWatershedSyncHourSlot = long.MinValue;
            if (!_hasExplicitSeasonalFlowScale)
                SyncSeasonalFlowScaleFromWeather(weather);

            foreach (WaterBlock blk in _blocks.Values)
            {
                ReseedExistingBlockPreservingObstacles(blk, weather);
                blk.Wake();
            }
            Interlocked.Increment(ref _surfaceStateRevision);
        }
        else if (!_hasExplicitSeasonalFlowScale)
        {
            WorldTimeSeconds targetTime = WorldTimeSeconds.Seconds(weather.SimTimeSeconds.Seconds());
            long hourSlot = (targetTime.Seconds() / SecondsPerHourFrac).FloorToLong();
            int wsRev = _terrain.Unified2mHydrologyRevision;
            if (hourSlot != _lastWatershedSyncHourSlot || wsRev != _lastObservedWaterStageRevision)
                SyncSeasonalFlowScaleFromWeather(weather);
        }
    }

    /// <summary>Updates the active simulation window around the player, warm-seeding wet blocks and evicting distant unedited blocks.</summary>
    public void UpdateFocus(Meter playerXMeters, Meter playerZMeters)
        => UpdateFocus(playerXMeters, playerZMeters, DefaultActiveRadiusMeters, DefaultUnloadRadiusMeters);

    /// <summary>Updates the active simulation window around the player with explicit active and unload radii.</summary>
    public void UpdateFocus(
        Meter playerXMeters,
        Meter playerZMeters,
        Meter activeRadiusMeters,
        Meter unloadRadiusMeters)
    {
        lock (_simLock)
        {
            UpdateFocusLocked(playerXMeters, playerZMeters, activeRadiusMeters, unloadRadiusMeters);
        }
    }

    private void UpdateFocusLocked(
        Meter playerXMeters,
        Meter playerZMeters,
        Meter activeRadiusMeters,
        Meter unloadRadiusMeters)
    {
        double px = playerXMeters.Meters().ToDisplayDouble();
        double pz = playerZMeters.Meters().ToDisplayDouble();
        double activeR = Math.Max(BlockSpanD, activeRadiusMeters.Meters().ToDisplayDouble());
        double unloadR = Math.Max(activeR + BlockSpanD, unloadRadiusMeters.Meters().ToDisplayDouble());

        _hasFocus = true;
        _focusXMeters = px;
        _focusZMeters = pz;
        _activeRadiusMeters = activeR;

        int focusSubX = WorldGrid.WorldToCoord(WorldGridLevel.L3, playerXMeters);
        int focusSubZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, playerZMeters);
        bool focusSubChanged = !_hasFocusSubCell || focusSubX != _lastFocusSubX || focusSubZ != _lastFocusSubZ;
        _hasFocusSubCell = true;
        _lastFocusSubX = focusSubX;
        _lastFocusSubZ = focusSubZ;

        int wsRevNow = _terrain.Unified2mHydrologyRevision;
        if (wsRevNow != _lastObservedWaterStageRevision)
        {
            _knownDryStaticBlocks.Clear();
            _lastObservedWaterStageRevision = wsRevNow;
        }

        RockiesWeatherModel? weather = Volatile.Read(ref _weather);
        if (weather != null && !_hasExplicitSeasonalFlowScale && focusSubChanged)
            SyncSeasonalFlowScaleFromWeather(weather);

        int bx0 = WorldToBlockCoord(px - activeR);
        int bx1 = WorldToBlockCoord(px + activeR);
        int bz0 = WorldToBlockCoord(pz - activeR);
        int bz1 = WorldToBlockCoord(pz + activeR);

        for (int bz = bz0; bz <= bz1; bz++)
        {
            for (int bx = bx0; bx <= bx1; bx++)
            {
                if (ClosestDistToBlock(px, pz, bx, bz) > activeR)
                    continue;

                bool shouldWake = CenterDistToBlock(px, pz, bx, bz) <= activeR + 4.0;
                if (_blocks.TryGetValue((bx, bz), out WaterBlock? existing))
                {
                    if (shouldWake && !existing.IsAwake && existing.SleptOutOfRange)
                    {
                        Meter blkCx = Meter.Create(existing.OriginXMeters + BlockSpanD * 0.5);
                        Meter blkCz = Meter.Create(existing.OriginZMeters + BlockSpanD * 0.5);
                        Fraction blkFlowScale = _terrain.SampleAuthoritativeFlowScaleFrac(blkCx, blkCz);
                        bool stageStale = _hasExplicitSeasonalFlowScale
                            ? (existing.LastSeededFlowScale - blkFlowScale).Abs() > Fraction.Of(0.015)
                            : (existing.LastSeededWaterStageRevision != _terrain.Unified2mHydrologyRevision
                                || (existing.LastSeededFlowScale - blkFlowScale).Abs() > Fraction.Of(0.015));
                        if (stageStale)
                        {
                            ReseedExistingBlockPreservingObstacles(existing, weather);
                            existing.Wake();
                        }
                        else if (existing.WetCellCount > 0)
                        {
                            existing.Wake();
                        }
                    }
                    continue;
                }

                bool shouldAllocate = _persistedBedDeltas.ContainsKey((bx, bz))
                    || HasAnyObstacleIntersectingBlock(bx, bz)
                    || ProbeBlockHasHydrology(bx, bz);

                if (shouldAllocate)
                    AllocateAndSeedBlock(bx, bz, wake: shouldWake);
            }
        }

        // Evict distant blocks with no player-placed obstacles; sleep blocks beyond active radius + 4 m.
        // Any bed deltas > 2 mm are already stored compactly in _persistedBedDeltas for re-hydration.
        _evictQueue.Clear();
        foreach (KeyValuePair<(int Bx, int Bz), WaterBlock> kv in _blocks)
        {
            double dist = ClosestDistToBlock(px, pz, kv.Key.Bx, kv.Key.Bz);
            if (dist > unloadR)
            {
                if (!HasPlayerObstacleIntersectingBlock(kv.Key.Bx, kv.Key.Bz)
                    && !(dist <= unloadR + unloadR && HasLiveExhumedBoulderInBlock(kv.Key.Bx, kv.Key.Bz)))
                    _evictQueue.Add(kv.Key);
                else
                    kv.Value.Sleep(outOfRange: true);
            }
            else if (CenterDistToBlock(px, pz, kv.Key.Bx, kv.Key.Bz) > activeR + 4.0)
            {
                kv.Value.Sleep(outOfRange: true);
            }
        }

        for (int i = 0; i < _evictQueue.Count; i++)
        {
            (int ebx, int ebz) = _evictQueue[i];
            _blocks.TryRemove((ebx, ebz), out _);
            if (_geology != null)
                RemoveObstaclesByTag(GeologyBlockTag(ebx, ebz));
        }

        // Prune dry probe cache well beyond unload radius so memory stays bounded over kilometers.
        if (_knownDryStaticBlocks.Count > 512)
        {
            double pruneR = unloadR + BlockSpanD * 2.0;
            _evictQueue.Clear();
            foreach ((int Bx, int Bz) coord in _knownDryStaticBlocks)
            {
                if (ClosestDistToBlock(px, pz, coord.Bx, coord.Bz) > pruneR)
                    _evictQueue.Add(coord);
            }
            for (int i = 0; i < _evictQueue.Count; i++)
                _knownDryStaticBlocks.Remove(_evictQueue[i]);
        }
    }

    /// <summary>Allocates and warm-seeds blocks covering a world rectangle.</summary>
    public void EnsureBlocksInBounds(Meter minXMeters, Meter minZMeters, Meter maxXMeters, Meter maxZMeters, bool wake = true)
    {
        lock (_simLock)
        {
            double minX = minXMeters.Meters().ToDisplayDouble();
            double minZ = minZMeters.Meters().ToDisplayDouble();
            double maxX = maxXMeters.Meters().ToDisplayDouble();
            double maxZ = maxZMeters.Meters().ToDisplayDouble();
            if (maxX < minX) (minX, maxX) = (maxX, minX);
            if (maxZ < minZ) (minZ, maxZ) = (maxZ, minZ);

            int bx0 = WorldToBlockCoord(minX);
            int bx1 = WorldToBlockCoord(maxX - 1e-6);
            int bz0 = WorldToBlockCoord(minZ);
            int bz1 = WorldToBlockCoord(maxZ - 1e-6);

            for (int bz = bz0; bz <= bz1; bz++)
            {
                for (int bx = bx0; bx <= bx1; bx++)
                {
                    WaterBlock blk = GetOrCreateBlock(bx, bz);
                    if (wake) blk.Wake();
                }
            }
        }
    }

    /// <summary>Wakes all currently allocated blocks.</summary>
    public void WakeAllBlocks()
    {
        foreach (WaterBlock blk in _blocks.Values)
            blk.Wake();
    }

    /// <summary>Smoothly digs (delta &lt; 0) or raises (delta &gt; 0) the terrain bed within a circular brush.</summary>
    public void ModifyBed(Meter centerXMeters, Meter centerZMeters, Meter radiusMeters, Meter deltaMeters)
    {
        double cx = centerXMeters.Meters().ToDisplayDouble();
        double cz = centerZMeters.Meters().ToDisplayDouble();
        double r = radiusMeters.Meters().ToDisplayDouble();
        double delta = deltaMeters.Meters().ToDisplayDouble();
        if (r <= 0.0 || Math.Abs(delta) < 1e-6) return;

        lock (_simLock)
        {
            double pad = r + 2.0;
            EnsureBlocksInBounds(
                Meter.Create(cx - pad), Meter.Create(cz - pad),
                Meter.Create(cx + pad), Meter.Create(cz + pad),
                wake: true);
            MarkPlayerHydraulicEditInBounds(cx - r, cz - r, cx + r, cz + r);

            int bx0 = WorldToBlockCoord(cx - r);
            int bx1 = WorldToBlockCoord(cx + r);
            int bz0 = WorldToBlockCoord(cz - r);
            int bz1 = WorldToBlockCoord(cz + r);
            double invR = 1.0 / r;
            double half = CellSizeD * 0.5;

            int stampedRev = 0;
            for (int bz = bz0; bz <= bz1; bz++)
            {
                for (int bx = bx0; bx <= bx1; bx++)
                {
                    if (!_blocks.TryGetValue((bx, bz), out WaterBlock? blk))
                        continue;

                    EnsureBlockWatershedInitialized(blk);
                    if (_geology != null && !blk.HasPopulatedBuriedBoulders)
                        PopulateAndExhumeBlockBoulders(blk, allowInitialExhume: true);

                    double ox = bx * BlockSpanD;
                    double oz = bz * BlockSpanD;
                    int lx0 = Math.Max(0, (int)Math.Floor((cx - r - ox) / CellSizeD));
                    int lx1 = Math.Min(BlockCells - 1, (int)Math.Floor((cx + r - ox) / CellSizeD));
                    int lz0 = Math.Max(0, (int)Math.Floor((cz - r - oz) / CellSizeD));
                    int lz1 = Math.Min(BlockCells - 1, (int)Math.Floor((cz + r - oz) / CellSizeD));

                    if (lx0 > lx1 || lz0 > lz1) continue;

                    bool touched = false;

                    for (int lz = lz0; lz <= lz1; lz++)
                    {
                        double wz = oz + lz * CellSizeD + half;
                        for (int lx = lx0; lx <= lx1; lx++)
                        {
                            double wx = ox + lx * CellSizeD + half;
                            double dist = Math.Sqrt((wx - cx) * (wx - cx) + (wz - cz) * (wz - cz));
                            if (dist >= r) continue;

                            double u = 1.0 - dist * invR;
                            double weight = u * u * (3.0 - 2.0 * u);
                            double dBed = delta * weight;
                            int idx = lz * BlockCells + lx;

                            blk.ApplyModifyBedCell(idx, Fraction.Of(dBed));
                            touched = true;
                        }
                    }

                    if (touched)
                    {
                        var newPersisted = new double[BlockCells * BlockCells];
                        blk.CopyBedDeltaTo(newPersisted);
                        _persistedBedDeltas[(bx, bz)] = newPersisted;

                        if (stampedRev == 0)
                            stampedRev = Interlocked.Increment(ref _bedRevision);
                        blk.HasPlayerBedEdits = true;
                        blk.StampBedRevision(stampedRev);
                        _persistedBlockBedRevisions[(bx, bz)] = stampedRev;
                        blk.UnreportedTerrainCellDeltaMeters = 0.0f;
                        blk.Wake();
                        WakeNeighborBlocks(bx, bz);
                        if (_geology != null)
                            ExhumeBlockBoulders(blk);
                    }
                }
            }

            MarkDirtyBedCellsInBounds(cx - r, cz - r, cx + r, cz + r);
            if (stampedRev == 0)
                Interlocked.Increment(ref _bedRevision);
            Interlocked.Increment(ref _surfaceStateRevision);
        }

        _terrain.ApplyUnifiedTerrainDelta2m(centerXMeters, centerZMeters, deltaMeters);
    }

    /// <summary>O(1) lookup of player bed elevation delta at (X, Z) without boulder lifts.</summary>
    public Meter SampleBedDeltaMeters(Meter xMeters, Meter zMeters)
    {
        if (_persistedBedDeltas.IsEmpty)
            return Meter.Zero;

        double x = xMeters.Meters().ToDisplayDouble();
        double z = zMeters.Meters().ToDisplayDouble();
        int bx = WorldToBlockCoord(x);
        int bz = WorldToBlockCoord(z);
        if (!_persistedBedDeltas.TryGetValue((bx, bz), out double[]? persisted))
            return Meter.Zero;

        int lx = Math.Clamp((int)Math.Floor((x - bx * BlockSpanD) / CellSizeD), 0, BlockCells - 1);
        int lz = Math.Clamp((int)Math.Floor((z - bz * BlockSpanD) / CellSizeD), 0, BlockCells - 1);
        return Meter.Create(persisted[lz * BlockCells + lx]);
    }

    /// <summary>Collects and clears the L3 (54 m) cell coordinates whose terrain mesh needs rebuilding after bed edits.</summary>
    public void GetAndClearDirtyBedCells(List<CellCoord> destination)
    {
        if (destination == null) throw new ArgumentNullException(nameof(destination));
        destination.Clear();
        lock (_dirtyBedCellsLock)
        {
            if (_dirtyBedCells.Count == 0) return;
            foreach (CellCoord coord in _dirtyBedCells)
                destination.Add(coord);
            _dirtyBedCells.Clear();
        }
    }

    /// <summary>Places a solid log obstacle across two endpoints with default radius and zero under-gap.</summary>
    public DynamicWaterLogObstacle AddLog(
        Meter startXMeters,
        Meter startZMeters,
        Meter endXMeters,
        Meter endZMeters,
        int sourceTag = 0)
        => AddLog(startXMeters, startZMeters, endXMeters, endZMeters, DefaultLogRadiusMeters, Fraction.Zero, sourceTag);

    /// <summary>Places a solid log obstacle across two endpoints, rasterizing onto cell edges with optional under-log leakage.</summary>
    public DynamicWaterLogObstacle AddLog(
        Meter startXMeters,
        Meter startZMeters,
        Meter endXMeters,
        Meter endZMeters,
        Meter radiusMeters,
        Fraction underGapFrac,
        int sourceTag = 0)
    {
        double sx = startXMeters.Meters().ToDisplayDouble();
        double sz = startZMeters.Meters().ToDisplayDouble();
        double ex = endXMeters.Meters().ToDisplayDouble();
        double ez = endZMeters.Meters().ToDisplayDouble();
        double r = Math.Max(0.05, radiusMeters.Meters().ToDisplayDouble());
        double gap = Math.Clamp(underGapFrac.ToDisplayDouble(), 0.0, 0.50);

        double pad = r + 2.0;
        double minX = Math.Min(sx, ex) - pad;
        double maxX = Math.Max(sx, ex) + pad;
        double minZ = Math.Min(sz, ez) - pad;
        double maxZ = Math.Max(sz, ez) + pad;

        DynamicWaterLogObstacle log;
        lock (_simLock)
        {
            if (sourceTag == 0)
            {
                EnsureBlocksInBounds(
                    Meter.Create(minX), Meter.Create(minZ),
                    Meter.Create(maxX), Meter.Create(maxZ),
                    wake: true);
                MarkPlayerHydraulicEditInBounds(minX, minZ, maxX, maxZ);
            }

            double minBed = double.MaxValue;
            const int samples = 9;
            for (int i = 0; i < samples; i++)
            {
                double f = i / (double)(samples - 1);
                double px = sx + (ex - sx) * f;
                double pz = sz + (ez - sz) * f;
                double b = SampleCurrentBedDouble(px, pz);
                if (b < minBed) minBed = b;
            }
            double centerY = minBed + r * 0.72 + gap * r * 0.55;

            lock (_geologyLock)
            {
                log = new DynamicWaterLogObstacle(
                    _nextObstacleId++,
                    sourceTag,
                    startXMeters,
                    startZMeters,
                    endXMeters,
                    endZMeters,
                    Meter.Create(r),
                    Fraction.Of(gap),
                    Meter.Create(centerY));
                _logs.Add(log);

                RasterizeLogOntoAllocatedBlocks(log);
                Interlocked.Increment(ref _obstacleRevision);
            }
        }
        if (sourceTag == 0)
        {
            _terrain.ApplyUnifiedTerrainDelta2m(
                Meter.Create(0.5 * (sx + ex)),
                Meter.Create(0.5 * (sz + ez)),
                Meter.Create(r * 1.4));
        }
        return log;
    }

    /// <summary>Places a solid boulder obstacle with default dimensions.</summary>
    public DynamicWaterBoulderObstacle AddBoulder(Meter centerXMeters, Meter centerZMeters, int sourceTag = 0)
        => AddBoulder(centerXMeters, centerZMeters, DefaultBoulderRadiusMeters, DefaultBoulderHeightMeters, sourceTag);

    /// <summary>Places a solid boulder obstacle raising the local bed smoothly within active blocks.</summary>
    public DynamicWaterBoulderObstacle AddBoulder(
        Meter centerXMeters,
        Meter centerZMeters,
        Meter radiusMeters,
        Meter heightMeters,
        int sourceTag = 0)
    {
        double cx = centerXMeters.Meters().ToDisplayDouble();
        double cz = centerZMeters.Meters().ToDisplayDouble();
        double r = Math.Max(0.1, radiusMeters.Meters().ToDisplayDouble());
        double h = Math.Max(0.05, heightMeters.Meters().ToDisplayDouble());
        double pad = r + 2.0;

        DynamicWaterBoulderObstacle boulder;
        lock (_simLock)
        {
            if (sourceTag == 0)
            {
                EnsureBlocksInBounds(
                    Meter.Create(cx - pad), Meter.Create(cz - pad),
                    Meter.Create(cx + pad), Meter.Create(cz + pad),
                    wake: true);
                MarkPlayerHydraulicEditInBounds(cx - r, cz - r, cx + r, cz + r);
            }

            double baseBed = SampleCurrentBedDouble(cx, cz);
            lock (_geologyLock)
            {
                boulder = new DynamicWaterBoulderObstacle(
                    _nextObstacleId++,
                    sourceTag,
                    centerXMeters,
                    centerZMeters,
                    Meter.Create(r),
                    Meter.Create(h),
                    Meter.Create(baseBed));
                _boulders.Add(boulder);

                RebuildBoulderLiftsInBounds(cx - r - 1.0, cz - r - 1.0, cx + r + 1.0, cz + r + 1.0);
                Interlocked.Increment(ref _obstacleRevision);
            }
        }
        if (sourceTag == 0)
        {
            _terrain.ApplyUnifiedTerrainDelta2m(
                centerXMeters,
                centerZMeters,
                Meter.Create(h * 0.65));
        }
        return boulder;
    }

    /// <summary>Removes all streamed or tagged obstacles matching <paramref name="sourceTag"/> without touching other obstacles.</summary>
    public int RemoveObstaclesByTag(int sourceTag)
    {
        int removedCount = 0;
        bool anyRenderedObstacleRemoved = false;
        bool needLogRebuild = false;
        bool needBoulderRebuild = false;
        double logMinX = double.MaxValue, logMinZ = double.MaxValue, logMaxX = double.MinValue, logMaxZ = double.MinValue;
        double bldMinX = double.MaxValue, bldMinZ = double.MaxValue, bldMaxX = double.MinValue, bldMaxZ = double.MinValue;

        lock (_simLock)
        lock (_geologyLock)
        {
            for (int i = _logs.Count - 1; i >= 0; i--)
            {
                if (_logs[i].SourceTag != sourceTag) continue;
                DynamicWaterLogObstacle log = _logs[i];
                _logs.RemoveAt(i);
                removedCount++;
                if (log.SourceTag == 0)
                    anyRenderedObstacleRemoved = true;
                needLogRebuild = true;
                double pad = log.RadiusMeters.Meters().ToDisplayDouble() + 2.0;
                double sx = log.StartXMeters.Meters().ToDisplayDouble();
                double sz = log.StartZMeters.Meters().ToDisplayDouble();
                double ex = log.EndXMeters.Meters().ToDisplayDouble();
                double ez = log.EndZMeters.Meters().ToDisplayDouble();
                logMinX = Math.Min(logMinX, Math.Min(sx, ex) - pad);
                logMinZ = Math.Min(logMinZ, Math.Min(sz, ez) - pad);
                logMaxX = Math.Max(logMaxX, Math.Max(sx, ex) + pad);
                logMaxZ = Math.Max(logMaxZ, Math.Max(sz, ez) + pad);
            }

            for (int i = _boulders.Count - 1; i >= 0; i--)
            {
                if (_boulders[i].SourceTag != sourceTag) continue;
                DynamicWaterBoulderObstacle b = _boulders[i];
                _boulders.RemoveAt(i);
                removedCount++;
                if (b.SourceTag == 0)
                    anyRenderedObstacleRemoved = true;
                needBoulderRebuild = true;
                double pad = b.RadiusMeters.Meters().ToDisplayDouble() + 1.5;
                double cx = b.CenterXMeters.Meters().ToDisplayDouble();
                double cz = b.CenterZMeters.Meters().ToDisplayDouble();
                bldMinX = Math.Min(bldMinX, cx - pad);
                bldMinZ = Math.Min(bldMinZ, cz - pad);
                bldMaxX = Math.Max(bldMaxX, cx + pad);
                bldMaxZ = Math.Max(bldMaxZ, cz + pad);
            }

            for (int i = _geologyBoulders.Count - 1; i >= 0; i--)
            {
                if (_geologyBoulders[i].SourceTag != sourceTag) continue;
                DynamicWaterBoulderObstacle b = _geologyBoulders[i];
                _geologyBoulders.RemoveAt(i);
                removedCount++;
                if (!b.IsStaticCellLagBoulder)
                    anyRenderedObstacleRemoved = true;
                needBoulderRebuild = true;
                double pad = b.RadiusMeters.Meters().ToDisplayDouble() + 1.5;
                double cx = b.CenterXMeters.Meters().ToDisplayDouble();
                double cz = b.CenterZMeters.Meters().ToDisplayDouble();
                bldMinX = Math.Min(bldMinX, cx - pad);
                bldMinZ = Math.Min(bldMinZ, cz - pad);
                bldMaxX = Math.Max(bldMaxX, cx + pad);
                bldMaxZ = Math.Max(bldMaxZ, cz + pad);
            }

            if (needLogRebuild)
                ReapplyLogsInBounds(logMinX, logMinZ, logMaxX, logMaxZ);
            if (needBoulderRebuild)
                RebuildBoulderLiftsInBounds(bldMinX, bldMinZ, bldMaxX, bldMaxZ);
            if (_exhumedIdsByTag.TryGetValue(sourceTag, out List<long>? exhumedIds))
            {
                for (int i = 0; i < exhumedIds.Count; i++)
                    _exhumedGeologyBoulderIds.Remove(exhumedIds[i]);
                _exhumedIdsByTag.Remove(sourceTag);
            }
            if (anyRenderedObstacleRemoved || (removedCount > 0 && sourceTag == 0))
                Interlocked.Increment(ref _obstacleRevision);
        }
        return removedCount;
    }

    /// <summary>Removes the nearest player-placed obstacle (SourceTag == 0) within default radius.</summary>
    public bool RemoveNearestPlayerObstacle(Meter xMeters, Meter zMeters)
        => RemoveNearestPlayerObstacle(xMeters, zMeters, DefaultRemoveRadiusMeters);

    /// <summary>Removes the nearest player-placed obstacle (SourceTag == 0) within <paramref name="maxRadiusMeters"/>.</summary>
    public bool RemoveNearestPlayerObstacle(Meter xMeters, Meter zMeters, Meter maxRadiusMeters)
    {
        double px = xMeters.Meters().ToDisplayDouble();
        double pz = zMeters.Meters().ToDisplayDouble();
        double bestDist = maxRadiusMeters.Meters().ToDisplayDouble();
        int bestLogIdx = -1;
        int bestBoulderIdx = -1;

        Meter deltaX = Meter.Zero;
        Meter deltaZ = Meter.Zero;
        Meter deltaY = Meter.Zero;
        bool removed = false;

        lock (_simLock)
        lock (_geologyLock)
        {
            for (int i = 0; i < _logs.Count; i++)
            {
                if (_logs[i].SourceTag != 0) continue;
                double d = DistPointToSegment(
                    _logs[i].StartXMeters.Meters().ToDisplayDouble(),
                    _logs[i].StartZMeters.Meters().ToDisplayDouble(),
                    _logs[i].EndXMeters.Meters().ToDisplayDouble(),
                    _logs[i].EndZMeters.Meters().ToDisplayDouble(),
                    px, pz);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestLogIdx = i;
                    bestBoulderIdx = -1;
                }
            }

            for (int i = 0; i < _boulders.Count; i++)
            {
                if (_boulders[i].SourceTag != 0) continue;
                double dx = _boulders[i].CenterXMeters.Meters().ToDisplayDouble() - px;
                double dz = _boulders[i].CenterZMeters.Meters().ToDisplayDouble() - pz;
                double d = Math.Sqrt(dx * dx + dz * dz);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestBoulderIdx = i;
                    bestLogIdx = -1;
                }
            }

            if (bestLogIdx >= 0)
            {
                DynamicWaterLogObstacle log = _logs[bestLogIdx];
                _logs.RemoveAt(bestLogIdx);
                double pad = log.RadiusMeters.Meters().ToDisplayDouble() + 2.0;
                double sx = log.StartXMeters.Meters().ToDisplayDouble();
                double sz = log.StartZMeters.Meters().ToDisplayDouble();
                double ex = log.EndXMeters.Meters().ToDisplayDouble();
                double ez = log.EndZMeters.Meters().ToDisplayDouble();
                ReapplyLogsInBounds(
                    Math.Min(sx, ex) - pad, Math.Min(sz, ez) - pad,
                    Math.Max(sx, ex) + pad, Math.Max(sz, ez) + pad);
                Interlocked.Increment(ref _obstacleRevision);
                deltaX = Meter.Create(0.5 * (sx + ex));
                deltaZ = Meter.Create(0.5 * (sz + ez));
                deltaY = -(log.RadiusMeters * Fraction.Of(1.4));
                removed = true;
            }
            else if (bestBoulderIdx >= 0)
            {
                DynamicWaterBoulderObstacle b = _boulders[bestBoulderIdx];
                _boulders.RemoveAt(bestBoulderIdx);
                double pad = b.RadiusMeters.Meters().ToDisplayDouble() + 1.5;
                double cx = b.CenterXMeters.Meters().ToDisplayDouble();
                double cz = b.CenterZMeters.Meters().ToDisplayDouble();
                RebuildBoulderLiftsInBounds(cx - pad, cz - pad, cx + pad, cz + pad);
                Interlocked.Increment(ref _obstacleRevision);
                deltaX = b.CenterXMeters;
                deltaZ = b.CenterZMeters;
                deltaY = -(b.HeightMeters * Fraction.Of(0.65));
                removed = true;
            }
        }

        if (removed)
        {
            _terrain.ApplyUnifiedTerrainDelta2m(deltaX, deltaZ, deltaY);
            return true;
        }

        return false;
    }

    /// <summary>Adds water volume uniformly over a circular footprint (useful for tests and pooling).</summary>
    public void AddWaterVolume(Meter centerXMeters, Meter centerZMeters, Meter radiusMeters, Meter depthMeters)
    {
        double cx = centerXMeters.Meters().ToDisplayDouble();
        double cz = centerZMeters.Meters().ToDisplayDouble();
        double r = radiusMeters.Meters().ToDisplayDouble();
        double depth = depthMeters.Meters().ToDisplayDouble();
        if (depth <= 0.0 || r <= 0.0) return;

        lock (_simLock)
        {
            EnsureBlocksInBounds(
                Meter.Create(cx - r - CellSizeD), Meter.Create(cz - r - CellSizeD),
                Meter.Create(cx + r + CellSizeD), Meter.Create(cz + r + CellSizeD),
                wake: true);
            MarkPlayerHydraulicEditInBounds(cx - r, cz - r, cx + r, cz + r);

            double rSq = r * r;
            int bx0 = WorldToBlockCoord(cx - r);
            int bx1 = WorldToBlockCoord(cx + r);
            int bz0 = WorldToBlockCoord(cz - r);
            int bz1 = WorldToBlockCoord(cz + r);
            double half = CellSizeD * 0.5;

            for (int bz = bz0; bz <= bz1; bz++)
            {
                for (int bx = bx0; bx <= bx1; bx++)
                {
                    if (_blocks.TryGetValue((bx, bz), out WaterBlock? blk))
                    {
                        blk.AddWaterInCircle(Fraction.Of(cx), Fraction.Of(cz), Fraction.Of(rSq), Fraction.Of(depth), Fraction.Of(half));
                        blk.Wake();
                    }
                }
            }
        }
    }

    /// <summary>Fills cells inside a rectangle up to a horizontal water surface elevation (for closed-basin verification).</summary>
    public void FillToSurfaceElevation(
        Meter minXMeters,
        Meter minZMeters,
        Meter maxXMeters,
        Meter maxZMeters,
        Meter surfaceElevationMeters)
    {
        double minX = minXMeters.Meters().ToDisplayDouble();
        double minZ = minZMeters.Meters().ToDisplayDouble();
        double maxX = maxXMeters.Meters().ToDisplayDouble();
        double maxZ = maxZMeters.Meters().ToDisplayDouble();
        double surfY = surfaceElevationMeters.Meters().ToDisplayDouble();

        lock (_simLock)
        {
            EnsureBlocksInBounds(minXMeters, minZMeters, maxXMeters, maxZMeters, wake: true);
            MarkPlayerHydraulicEditInBounds(minX, minZ, maxX, maxZ);

            int bx0 = WorldToBlockCoord(minX);
            int bx1 = WorldToBlockCoord(maxX);
            int bz0 = WorldToBlockCoord(minZ);
            int bz1 = WorldToBlockCoord(maxZ);

            for (int bz = bz0; bz <= bz1; bz++)
            {
                for (int bx = bx0; bx <= bx1; bx++)
                {
                    if (_blocks.TryGetValue((bx, bz), out WaterBlock? blk))
                    {
                        blk.FillToSurfaceElevation(Fraction.Of(minX), Fraction.Of(minZ), Fraction.Of(maxX), Fraction.Of(maxZ), Fraction.Of(surfY));
                        blk.Wake();
                    }
                }
            }
        }
    }

    /// <summary>Advances the active shallow-water blocks by <paramref name="deltaSec"/> using CFL-adaptive substeps.</summary>
    public void Step(Second deltaSec)
    {
        double rawDt = deltaSec.Seconds().ToDisplayDouble();
        if (rawDt <= 0.0 || _blocks.IsEmpty) return;

        lock (_simLock)
        {
            StepLocked(rawDt);
        }
    }

    private void StepLocked(double rawDt)
    {
        if (_blocks.IsEmpty) return;

        SyncWeatherStateIfNeeded();

        long startTs = Stopwatch.GetTimestamp();
        double stepSpan = Math.Min(rawDt, MaxStepDeltaSec);

        double hydroElapsedSec = RunHydroSubsteps(stepSpan, out int substeps);
        if (substeps == 0)
            _simTimeSeconds += stepSpan;

        bool runWatershed = _liveWatershedSourcesEnabled && Volatile.Read(ref _weather) != null;
        bool runCarving = _liveDirtCarvingEnabled && _liveCarvingMorfac > 0.0f;

        if (_slowPhysicsIntervalSec <= 0.0f)
        {
            _slowPhysicsAccumSec = 0.0;
            _slowCrossBlockAccumSec = 0.0;
            _slowPhysicsSliceIndex = 0;

            double elapsed = substeps > 0 ? hydroElapsedSec : stepSpan;
            if (substeps == 0)
            {
                if (runWatershed)
                    StepWatershedSourcesAll(elapsed);

                double wakeHydroElapsedSec = RunHydroSubsteps(stepSpan, out substeps, advanceSimTime: false);
                double morphDt = substeps > 0 ? wakeHydroElapsedSec : stepSpan;
                if (runCarving)
                    StepFluvialCarvingAll(morphDt);
            }
            else
            {
                if (runWatershed)
                    StepWatershedSourcesAll(elapsed);

                if (runCarving)
                    StepFluvialCarvingAll(elapsed);
            }
        }
        else if (runWatershed || runCarving)
        {
            double elapsedForSlow = substeps > 0 ? hydroElapsedSec : stepSpan;
            _slowPhysicsAccumSec += elapsedForSlow;
            _slowCrossBlockAccumSec += elapsedForSlow;

            double sliceInterval = _slowPhysicsIntervalSec * 0.125;
            if (_slowPhysicsAccumSec >= sliceInterval)
            {
                _slowPhysicsAccumSec = Math.Min(_slowPhysicsAccumSec - sliceInterval, sliceInterval);

                int slice = _slowPhysicsSliceIndex;
                _slowPhysicsSliceIndex = (_slowPhysicsSliceIndex + 1) & 7;

                if (runWatershed)
                    StepWatershedSourcesVertical(slice);

                if (substeps == 0)
                    RunHydroSubsteps(stepSpan, out substeps, advanceSimTime: false);

                if (runCarving)
                    StepFluvialCarvingVertical(slice);
            }

            if (_slowCrossBlockAccumSec >= _slowPhysicsIntervalSec - 1e-9)
            {
                double crossDt = _slowCrossBlockAccumSec;
                _slowCrossBlockAccumSec = 0.0;

                if (runWatershed)
                    StepDarcyCrossBlock(crossDt);

                if (substeps == 0)
                    RunHydroSubsteps(stepSpan, out substeps, advanceSimTime: false);

                if (runCarving)
                    StepFluvialCarvingCrossBlock(crossDt);
            }
        }
        else
        {
            _slowPhysicsAccumSec = 0.0;
            _slowCrossBlockAccumSec = 0.0;
            _slowPhysicsSliceIndex = 0;
        }

        _lastStepMs = (Stopwatch.GetTimestamp() - startTs) * (1000.0 / Stopwatch.Frequency);
        _lastSubsteps = substeps;
    }

    private double RunHydroSubsteps(double stepSpan, out int substeps, bool advanceSimTime = true)
    {
        double remaining = stepSpan;
        substeps = 0;

        while (remaining > 1e-6 && substeps < MaxSubstepsPerStep)
        {
            _awakeList.Clear();
            _awakeSet.Clear();
            foreach (KeyValuePair<(int, int), WaterBlock> kv in _blocks)
            {
                WaterBlock blk = kv.Value;
                if (!blk.IsAwake) continue;
                _awakeList.Add(blk);
                _awakeSet.Add(blk);
            }

            if (_awakeList.Count == 0)
                break;

            ExpandAndWakeNeighborsBeforeStep();

            double globalMaxWaveSpeed = 0.25;
            for (int i = 0; i < _awakeList.Count; i++)
            {
                double wave = _awakeList[i].MaxWaveSpeedMps;
                if (wave > globalMaxWaveSpeed)
                    globalMaxWaveSpeed = wave;
            }

            double cflDt = 0.24 * CellSizeD / Math.Max(0.25, globalMaxWaveSpeed);
            double dt = Math.Min(remaining, Math.Clamp(cflDt, 0.002, 0.05));

            StepAwakeBlocks(dt);

            if (advanceSimTime)
                _simTimeSeconds += dt;
            remaining -= dt;
            substeps++;
        }

        return stepSpan - remaining;
    }

    /// <summary>Attempts to sample dynamic water state at (X, Z) if the block is currently allocated.</summary>
    public bool TrySampleWater(Meter xMeters, Meter zMeters, out WaterSample sample)
    {
        double x = xMeters.Meters().ToDisplayDouble();
        double z = zMeters.Meters().ToDisplayDouble();
        int bx = WorldToBlockCoord(x);
        int bz = WorldToBlockCoord(z);

        if (!_blocks.TryGetValue((bx, bz), out WaterBlock? blk))
        {
            sample = default;
            return false;
        }

        sample = blk.SampleWaterSample(Fraction.Of(x), Fraction.Of(z));
        return true;
    }

    /// <summary>Attempts to sample detailed dynamic water telemetry at (X, Z).</summary>
    public bool TrySampleDynamic(Meter xMeters, Meter zMeters, out DynamicWaterSample sample)
    {
        double x = xMeters.Meters().ToDisplayDouble();
        double z = zMeters.Meters().ToDisplayDouble();
        int bx = WorldToBlockCoord(x);
        int bz = WorldToBlockCoord(z);

        if (!_blocks.TryGetValue((bx, bz), out WaterBlock? blk))
        {
            sample = default;
            return false;
        }

        sample = blk.SampleDynamicSample(Fraction.Of(x), Fraction.Of(z));
        return true;
    }

    /// <summary>Collects turbulent water cells across active blocks to drive 3D spray, splash, and foam particles.</summary>
    public void CollectTurbulenceEmitters(
        List<DynamicWaterTurbulenceEmitter> output,
        int maxCount = 512,
        float minIntensityFrac = 0.18f)
    {
        if (output == null) throw new ArgumentNullException(nameof(output));
        output.Clear();
        if (maxCount <= 0 || _blocks.Count == 0) return;

        foreach (WaterBlock blk in _blocks.Values)
        {
            if (blk.TurbulentCellCount == 0) continue;
            blk.AppendTurbulenceEmitters(output, maxCount, minIntensityFrac);
            if (output.Count >= maxCount)
                break;
        }
    }

    /// <summary>Collects turbulent water cells within <paramref name="maxRadiusMeters"/> of the given focus to drive nearby 3D spray and audio.</summary>
    public void CollectTurbulenceEmitters(
        List<DynamicWaterTurbulenceEmitter> output,
        Meter focusXMeters,
        Meter focusZMeters,
        Meter maxRadiusMeters,
        int maxCount = 512,
        float minIntensityFrac = 0.18f)
    {
        if (output == null) throw new ArgumentNullException(nameof(output));
        output.Clear();
        if (maxCount <= 0 || _blocks.Count == 0) return;

        double fx = focusXMeters.Meters().ToDisplayDouble();
        double fz = focusZMeters.Meters().ToDisplayDouble();
        double maxR = Math.Max(0.0, maxRadiusMeters.Meters().ToDisplayDouble());
        float fxF = (float)fx;
        float fzF = (float)fz;
        float maxRF = (float)maxR;

        foreach (WaterBlock blk in _blocks.Values)
        {
            if (blk.TurbulentCellCount == 0) continue;
            if (ClosestDistToBlock(fx, fz, blk.Bx, blk.Bz) > maxR) continue;
            blk.AppendTurbulenceEmitters(output, maxCount, minIntensityFrac, fxF, fzF, maxRF);
            if (output.Count >= maxCount)
                break;
        }
    }

    /// <summary>Writes metadata snapshots for all currently allocated blocks into <paramref name="destination"/> with zero heap allocations.</summary>
    public void CopyActiveBlockSnapshots(List<DynamicWaterBlockSnapshot> destination)
    {
        if (destination == null) throw new ArgumentNullException(nameof(destination));
        destination.Clear();
        foreach (WaterBlock blk in _blocks.Values)
        {
            destination.Add(new DynamicWaterBlockSnapshot(
                blk.Bx,
                blk.Bz,
                Meter.Create(blk.OriginXMeters),
                Meter.Create(blk.OriginZMeters),
                Meter.Create(BlockSpanMeters),
                Meter.Create(CellSizeMeters),
                BlockCells,
                blk.Version,
                blk.IsAwake,
                blk.WetCellCount > 0,
                blk.WetCellCount,
                blk.BlockBedRevision));
        }
    }

    /// <summary>
    /// Fills pre-allocated 4225-element (65 × 65) vertex grids for block (bx, bz) directly,
    /// sampling the East (vx == 64), South (vz == 64), and South-East (64, 64) seam vertices
    /// cleanly from adjacent allocated blocks with zero per-vertex lock overhead.
    /// </summary>
    public bool FillBlockVisualGrid65(
        int bx,
        int bz,
        float[] outSurfaceY,
        float[] outDepth,
        float[] outVelX,
        float[] outVelZ,
        float[] outFroude,
        float[] outTurb,
        float[]? outIceThicknessMeters = null)
    {
        if (!_blocks.TryGetValue((bx, bz), out WaterBlock? blk))
            return false;

        const int gridDim = BlockCells + 1;
        const int required = gridDim * gridDim;
        if (outSurfaceY.Length < required || outDepth.Length < required || outVelX.Length < required
            || outVelZ.Length < required || outFroude.Length < required || outTurb.Length < required
            || (outIceThicknessMeters != null && outIceThicknessMeters.Length < required))
        {
            throw new ArgumentException($"65x65 visual grid arrays must each have length >= {required}.");
        }

        _blocks.TryGetValue((bx + 1, bz), out WaterBlock? east);
        _blocks.TryGetValue((bx, bz + 1), out WaterBlock? south);
        _blocks.TryGetValue((bx + 1, bz + 1), out WaterBlock? southEast);

        blk.FillVisualGrid65(east, south, southEast, outSurfaceY, outDepth, outVelX, outVelZ, outFroude, outTurb, outIceThicknessMeters);
        return true;
    }

    /// <summary>Fills pre-allocated 4096-element float arrays with snow depth, soil thickness, armor, subsurface wetness, and sediment deposit for Godot terrain overlays.</summary>
    public bool FillBlockSurfaceStateArrays(
        int bx,
        int bz,
        float[] snowDepthMeters,
        float[] soilThicknessMeters,
        float[] armorFrac,
        float[] subsurfaceWetnessFrac,
        float[] depositMeters)
    {
        if (!_blocks.TryGetValue((bx, bz), out WaterBlock? blk) || !blk.HasWatershedData)
            return false;

        int required = BlockCells * BlockCells;
        if (snowDepthMeters.Length < required || soilThicknessMeters.Length < required
            || armorFrac.Length < required || subsurfaceWetnessFrac.Length < required
            || depositMeters.Length < required)
        {
            throw new ArgumentException($"Surface state arrays must each have length >= {required}.");
        }

        blk.FillSurfaceStateArrays(Volatile.Read(ref _weather), snowDepthMeters, soilThicknessMeters, armorFrac, subsurfaceWetnessFrac, depositMeters);
        return true;
    }

    /// <summary>Samples snow depth, subsurface wetness, armor fraction, and soil thickness at (X, Z) if the block is allocated and initialized.</summary>
    public bool TrySampleSurfaceState(
        Meter xMeters,
        Meter zMeters,
        out float snowDepthMeters,
        out float subsurfaceWetnessFrac,
        out float armorFrac,
        out float soilThicknessMeters)
    {
        double x = xMeters.Meters().ToDisplayDouble();
        double z = zMeters.Meters().ToDisplayDouble();
        int bx = WorldToBlockCoord(x);
        int bz = WorldToBlockCoord(z);

        if (!_blocks.TryGetValue((bx, bz), out WaterBlock? blk) || !blk.HasWatershedData)
        {
            snowDepthMeters = 0f;
            subsurfaceWetnessFrac = 0f;
            armorFrac = 0f;
            soilThicknessMeters = 0f;
            return false;
        }

        blk.SampleSurfaceState(
            Volatile.Read(ref _weather),
            Fraction.Of(x),
            Fraction.Of(z),
            out snowDepthMeters,
            out subsurfaceWetnessFrac,
            out armorFrac,
            out soilThicknessMeters,
            out _);
        return true;
    }

    /// <summary>Samples unit-typed snow, soil, armor, subsurface moisture, and deposit state at (X, Z) if the block is allocated and initialized.</summary>
    public bool TrySampleSurfaceState(Meter xMeters, Meter zMeters, out DynamicWaterSurfaceSample sample)
    {
        double x = xMeters.Meters().ToDisplayDouble();
        double z = zMeters.Meters().ToDisplayDouble();
        int bx = WorldToBlockCoord(x);
        int bz = WorldToBlockCoord(z);

        if (!_blocks.TryGetValue((bx, bz), out WaterBlock? blk) || !blk.HasWatershedData)
        {
            sample = default;
            return false;
        }

        blk.SampleSurfaceState(
            Volatile.Read(ref _weather),
            Fraction.Of(x),
            Fraction.Of(z),
            out float snowDepth,
            out float subWet,
            out float armor,
            out float soil,
            out float deposit);
        sample = new DynamicWaterSurfaceSample(
            Meter.Create(snowDepth),
            Fraction.Of(subWet),
            Fraction.Of(armor),
            Meter.Create(soil),
            Meter.Create(deposit));
        return true;
    }

    /// <summary>Samples live surface ice cover thickness (m) at (X, Z) if the block is allocated.</summary>
    public Meter SampleIceThicknessMeters(Meter xMeters, Meter zMeters)
    {
        double x = xMeters.Meters().ToDisplayDouble();
        double z = zMeters.Meters().ToDisplayDouble();
        int bx = WorldToBlockCoord(x);
        int bz = WorldToBlockCoord(z);

        if (!_blocks.TryGetValue((bx, bz), out WaterBlock? blk))
            return Meter.Zero;

        return blk.SampleIceThicknessMeters(xMeters, zMeters);
    }

    internal void ConfigureWatershedCircle(
        Meter centerXMeters,
        Meter centerZMeters,
        Meter radiusMeters,
        Meter? snowSweMeters = null,
        Meter? soilThicknessMeters = null,
        Fraction? subsurfaceSatFrac = null,
        Fraction? armorFrac = null)
    {
        double cx = centerXMeters.Meters().ToDisplayDouble();
        double cz = centerZMeters.Meters().ToDisplayDouble();
        double r = radiusMeters.Meters().ToDisplayDouble();
        if (r <= 0.0) return;

        lock (_simLock)
        {
            EnsureBlocksInBounds(
                Meter.Create(cx - r - CellSizeD), Meter.Create(cz - r - CellSizeD),
                Meter.Create(cx + r + CellSizeD), Meter.Create(cz + r + CellSizeD),
                wake: true);
            MarkPlayerHydraulicEditInBounds(cx - r, cz - r, cx + r, cz + r);

            int bx0 = WorldToBlockCoord(cx - r);
            int bx1 = WorldToBlockCoord(cx + r);
            int bz0 = WorldToBlockCoord(cz - r);
            int bz1 = WorldToBlockCoord(cz + r);
            double rSq = r * r;

            for (int bz = bz0; bz <= bz1; bz++)
            {
                for (int bx = bx0; bx <= bx1; bx++)
                {
                    if (!_blocks.TryGetValue((bx, bz), out WaterBlock? blk))
                        continue;
                    EnsureBlockWatershedInitialized(blk);
                    blk.ConfigureWatershedCircle(
                        Fraction.Of(cx),
                        Fraction.Of(cz),
                        Fraction.Of(rSq),
                        snowSweMeters,
                        soilThicknessMeters,
                        subsurfaceSatFrac,
                        armorFrac);
                }
            }
            Interlocked.Increment(ref _surfaceStateRevision);
        }
    }

    internal void ClearSnowOnAllocatedBlocks()
    {
        lock (_simLock)
        {
            foreach (WaterBlock blk in _blocks.Values)
                blk.ClearSnow();
            Interlocked.Increment(ref _surfaceStateRevision);
        }
    }

    internal void ClearIceOnAllocatedBlocks()
    {
        lock (_simLock)
        {
            foreach (WaterBlock blk in _blocks.Values)
                blk.ClearIce();
        }
    }

    internal void ClearSoilAndSubsurfaceOnAllocatedBlocks()
    {
        lock (_simLock)
        {
            foreach (WaterBlock blk in _blocks.Values)
            {
                EnsureBlockWatershedInitialized(blk);
                blk.ClearSoilAndSubsurface();
            }
            Interlocked.Increment(ref _surfaceStateRevision);
        }
    }

    internal Fraction ComputeSnowSweVolumeInCircleM3(Meter centerXMeters, Meter centerZMeters, Meter radiusMeters)
    {
        double cx = centerXMeters.Meters().ToDisplayDouble();
        double cz = centerZMeters.Meters().ToDisplayDouble();
        double r = radiusMeters.Meters().ToDisplayDouble();
        if (r <= 0.0) return Fraction.Zero;
        double rSq = r * r;
        int bx0 = WorldToBlockCoord(cx - r);
        int bx1 = WorldToBlockCoord(cx + r);
        int bz0 = WorldToBlockCoord(cz - r);
        int bz1 = WorldToBlockCoord(cz + r);
        Fraction sum = Fraction.Zero;
        for (int bz = bz0; bz <= bz1; bz++)
        {
            for (int bx = bx0; bx <= bx1; bx++)
            {
                if (_blocks.TryGetValue((bx, bz), out WaterBlock? blk))
                    sum = sum + blk.SumSnowSweMetersInCircle(Fraction.Of(cx), Fraction.Of(cz), Fraction.Of(rSq));
            }
        }
        return sum * Fraction.Of(CellSizeD * CellSizeD);
    }

    internal Fraction ComputeTotalSnowSweVolumeM3()
    {
        Fraction sum = Fraction.Zero;
        foreach (WaterBlock blk in _blocks.Values)
            sum = sum + blk.SumSnowSweMeters();
        return sum * Fraction.Of(CellSizeD * CellSizeD);
    }

    internal Fraction ComputeTotalSubsurfaceVolumeM3()
    {
        Fraction sum = Fraction.Zero;
        foreach (WaterBlock blk in _blocks.Values)
            sum = sum + blk.SumSubsurfaceWaterMeters();
        return sum * Fraction.Of(CellSizeD * CellSizeD);
    }

    internal Fraction ComputeTotalSoilVolumeM3()
    {
        Fraction sum = Fraction.Zero;
        foreach (WaterBlock blk in _blocks.Values)
            sum = sum + blk.SumSoilThicknessMeters();
        return sum * Fraction.Of(CellSizeD * CellSizeD);
    }

    /// <summary>Computes total water volume (m^3) across all currently allocated blocks.</summary>
    public Fraction ComputeTotalVolumeM3()
    {
        Fraction sum = Fraction.Zero;
        foreach (WaterBlock blk in _blocks.Values)
            sum = sum + blk.SumDepthMeters();
        return sum * Fraction.Of(CellSizeD * CellSizeD);
    }

    /// <summary>Computes aggregate diagnostic statistics across all currently allocated blocks.</summary>
    public DynamicWaterStats GetStats()
    {
        int awake = 0, wet = 0, turb = 0;
        Fraction volSum = Fraction.Zero, maxSpd = Fraction.Zero, maxFr = Fraction.Zero;

        foreach (WaterBlock blk in _blocks.Values)
        {
            if (blk.IsAwake) awake++;
            wet += blk.WetCellCount;
            turb += blk.TurbulentCellCount;
            blk.AccumulateStats(ref volSum, ref maxSpd, ref maxFr);
        }

        return new DynamicWaterStats(
            _blocks.Count,
            awake,
            wet,
            turb,
            volSum * Fraction.Of(CellSizeD * CellSizeD),
            SpeedMps.Mps(maxSpd),
            FroudeNumber.Of(maxFr),
            Second.Create(_simTimeSeconds),
            Fraction.Of(_lastStepMs),
            _lastSubsteps);
    }

    private void ExpandAndWakeNeighborsBeforeStep()
    {
        _pendingWakes.Clear();
        int awakeScanIdx = 0;

        while (true)
        {
            while (awakeScanIdx < _awakeList.Count)
            {
                WaterBlock blk = _awakeList[awakeScanIdx++];
                blk.HasWetBoundaryEdges(out bool wetW, out bool wetE, out bool wetN, out bool wetS);

                GetCardinalNeighbors(blk.Bx, blk.Bz, out WaterBlock? west, out WaterBlock? east, out WaterBlock? north, out WaterBlock? south);

                // Wake any allocated sleeping neighbor sharing a wet seam BEFORE StepInterior
                // so both blocks apply matching conservative fluxes across the seam in this substep.
                if (west != null && !west.IsAwake && (wetW || west.HasWetEastEdge()))
                {
                    west.Wake();
                    if (_awakeSet.Add(west)) _awakeList.Add(west);
                }
                if (east != null && !east.IsAwake && (wetE || east.HasWetWestEdge()))
                {
                    east.Wake();
                    if (_awakeSet.Add(east)) _awakeList.Add(east);
                }
                if (north != null && !north.IsAwake && (wetN || north.HasWetSouthEdge()))
                {
                    north.Wake();
                    if (_awakeSet.Add(north)) _awakeList.Add(north);
                }
                if (south != null && !south.IsAwake && (wetS || south.HasWetNorthEdge()))
                {
                    south.Wake();
                    if (_awakeSet.Add(south)) _awakeList.Add(south);
                }

                if (blk.WetCellCount == 0 && !wetW && !wetE && !wetN && !wetS)
                    continue;

                bool checkW = west == null && wetW && CanDynamicallyAllocate(blk.Bx - 1, blk.Bz);
                bool checkE = east == null && wetE && CanDynamicallyAllocate(blk.Bx + 1, blk.Bz);
                bool checkN = north == null && wetN && CanDynamicallyAllocate(blk.Bx, blk.Bz - 1);
                bool checkS = south == null && wetS && CanDynamicallyAllocate(blk.Bx, blk.Bz + 1);
                if (!checkW && !checkE && !checkN && !checkS)
                    continue;

                blk.CheckDryNeighborOverflow(
                    checkW, checkE, checkN, checkS,
                    _terrain,
                    _persistedBedDeltas,
                    out bool needW, out bool needE, out bool needN, out bool needS);

                if (needW) _pendingWakes.Add((blk.Bx - 1, blk.Bz));
                if (needE) _pendingWakes.Add((blk.Bx + 1, blk.Bz));
                if (needN) _pendingWakes.Add((blk.Bx, blk.Bz - 1));
                if (needS) _pendingWakes.Add((blk.Bx, blk.Bz + 1));
            }

            if (_pendingWakes.Count == 0)
                break;

            for (int i = 0; i < _pendingWakes.Count; i++)
            {
                (int nbx, int nbz) = _pendingWakes[i];
                if (!_blocks.ContainsKey((nbx, nbz)))
                {
                    WaterBlock nbr = AllocateAndSeedBlock(nbx, nbz, wake: true, wakeNeighbors: false);
                    if (_awakeSet.Add(nbr))
                        _awakeList.Add(nbr);
                }
            }
            _pendingWakes.Clear();
        }
    }

    private void StepAwakeBlocks(double dt)
    {
        double invDx = 1.0 / CellSizeD;
        double dtOverDx = dt * invDx;
        double manningN2G = GravityMps2 * _manningN * _manningN;

        // 1. Fill 1-cell halos from live neighbors or cached HydrologyField open boundaries.
        Fraction flowScaleFrac = Fraction.Of(_seasonalFlowScale);
        for (int i = 0; i < _awakeList.Count; i++)
        {
            WaterBlock blk = _awakeList[i];
            GetCardinalNeighbors(blk.Bx, blk.Bz, out WaterBlock? west, out WaterBlock? east, out WaterBlock? north, out WaterBlock? south);
            blk.FillHalo(west, east, north, south, _terrain, _persistedBedDeltas, flowScaleFrac);
        }

        // 2. Compute well-balanced hydrostatic-reconstructed HLL fluxes & friction in parallel.
        _stepDtF = Fraction.Of(dt);
        _stepDtOverDxF = Fraction.Of(dtOverDx);
        _stepInvDxF = Fraction.Of(invDx);
        _stepManningN2GF = Fraction.Of(manningN2G);
        if (_awakeList.Count == 1)
        {
            _awakeList[0].StepInterior(_stepDtF, _stepDtOverDxF, _stepInvDxF, _stepManningN2GF);
        }
        else
        {
            Parallel.For(0, _awakeList.Count, _parallelStepBody);
        }

        // 3. Propagate wakes to already-allocated sleeping neighbors and sleep calm blocks.
        for (int i = 0; i < _awakeList.Count; i++)
        {
            WaterBlock blk = _awakeList[i];
            if (blk.TouchWest && _blocks.TryGetValue((blk.Bx - 1, blk.Bz), out WaterBlock? west) && !west.IsAwake)
                west.Wake();
            if (blk.TouchEast && _blocks.TryGetValue((blk.Bx + 1, blk.Bz), out WaterBlock? east) && !east.IsAwake)
                east.Wake();
            if (blk.TouchNorth && _blocks.TryGetValue((blk.Bx, blk.Bz - 1), out WaterBlock? north) && !north.IsAwake)
                north.Wake();
            if (blk.TouchSouth && _blocks.TryGetValue((blk.Bx, blk.Bz + 1), out WaterBlock? south) && !south.IsAwake)
                south.Wake();

            if (blk.CalmDurationSeconds >= SleepSettleSeconds)
                blk.Sleep();
        }
    }

    private bool CanDynamicallyAllocate(int bx, int bz)
    {
        if (_hasFocus)
            return CenterDistToBlock(_focusXMeters, _focusZMeters, bx, bz) <= _activeRadiusMeters + 4.0;
        return _blocks.Count < 64;
    }

    private bool ProbeBlockHasHydrology(int bx, int bz)
    {
        if (_knownDryStaticBlocks.Contains((bx, bz)))
            return false;

        double ox = bx * BlockSpanD;
        double oz = bz * BlockSpanD;

        _probeSegments.Clear();
        _terrain.Hydrology.CollectStreamSegmentsInBounds(
            Meter.Create(ox - 2.0), Meter.Create(oz - 2.0),
            Meter.Create(ox + BlockSpanD + 2.0), Meter.Create(oz + BlockSpanD + 2.0),
            _probeSegments);
        if (_probeSegments.Count > 0)
            return true;

        // Coarse 2 m probe across block footprint to catch live 2 m GPU watershed water (puddles, creeks, diversions),
        // standing lakes, tarns, or wide basins.
        for (int pz = 0; pz <= 8; pz++)
        {
            Meter wz = Meter.Create(oz + pz * 2.0);
            for (int px = 0; px <= 8; px++)
            {
                Meter wx = Meter.Create(ox + px * 2.0);
                if (_terrain.TrySampleUnified2mSurfaceWater(wx, wz, out Meter depth2m, out _, out _, out _))
                {
                    if (depth2m > Meter.Create(0.001))
                        return true;
                }
                else
                {
                    WaterSample ws = _terrain.Hydrology.SampleAt(wx, wz);
                    if (ws.WaterDepthMeters > Meter.Create(0.001))
                        return true;
                }
            }
        }

        _knownDryStaticBlocks.Add((bx, bz));
        return false;
    }

    private WaterBlock GetOrCreateBlock(int bx, int bz)
    {
        if (_blocks.TryGetValue((bx, bz), out WaterBlock? blk))
            return blk;
        return AllocateAndSeedBlock(bx, bz, wake: true);
    }

    private WaterBlock AllocateAndSeedBlock(int bx, int bz, bool wake, bool wakeNeighbors = true)
    {
        double ox = bx * BlockSpanD;
        double oz = bz * BlockSpanD;
        var blk = new WaterBlock(bx, bz, (float)ox, (float)oz, _minBedElevationMeters);
        Second now = Second.Create(_simTimeSeconds);
        blk.LastWatershedUpdateTimeSeconds = now;
        blk.LastCarvingUpdateTimeSeconds = now;

        _persistedBedDeltas.TryGetValue((bx, bz), out double[]? persistedDelta);
        blk.SeedFromTerrain(_terrain, persistedDelta, Fraction.Of(_seasonalFlowScale));
        if (persistedDelta != null)
            blk.HasFluvialBedEdits = true;
        if (persistedDelta != null || _playerEditedBlocks.Contains((bx, bz)))
            blk.HasPlayerHydraulicEdit = true;
        if (_persistedBlockBedRevisions.TryGetValue((bx, bz), out int persistedRev) && persistedRev > 0)
            blk.StampBedRevision(persistedRev);

        // Apply any intersecting logs & boulders immediately upon allocation.
        lock (_geologyLock)
        {
            for (int i = 0; i < _logs.Count; i++)
            {
                if (LogIntersectsBlock(_logs[i], ox, oz))
                    blk.RasterizeLog(_logs[i]);
            }
            if (_boulders.Count > 0 || _geologyBoulders.Count > 0)
                blk.RebuildBoulders(_boulders, _geologyBoulders, preserveWaterSurface: true);
        }

        RockiesWeatherModel? weather = Volatile.Read(ref _weather);
        if (_liveWatershedSourcesEnabled || _liveDirtCarvingEnabled || weather != null)
            EnsureBlockWatershedInitialized(blk);

        if (_geology != null && !blk.HasPopulatedBuriedBoulders && (blk.WetCellCount > 0 || _liveDirtCarvingEnabled || blk.HasBedEdits))
            PopulateAndExhumeBlockBoulders(blk, allowInitialExhume: true);

        if (wake) blk.Wake();
        _blocks[(bx, bz)] = blk;

        if (wakeNeighbors)
            WakeNeighborBlocks(bx, bz);
        return blk;
    }

    private void ReseedExistingBlockPreservingObstacles(WaterBlock blk, RockiesWeatherModel? weather)
    {
        _persistedBedDeltas.TryGetValue((blk.Bx, blk.Bz), out double[]? persistedDelta);
        blk.SeedFromTerrain(_terrain, persistedDelta, Fraction.Of(_seasonalFlowScale));
        lock (_geologyLock)
        {
            if (_boulders.Count > 0 || _geologyBoulders.Count > 0)
                blk.RebuildBoulders(_boulders, _geologyBoulders, preserveWaterSurface: true);
        }
        EnsureBlockWatershedInitialized(blk);
        if (weather != null)
            blk.ReapplyWeatherMoistureAndSnow(weather, _terrain);
        blk.LastWatershedUpdateTimeSeconds = Second.Create(_simTimeSeconds);
    }

    private void InitializeExistingBlocksWatershed()
    {
        foreach (WaterBlock blk in _blocks.Values)
            EnsureBlockWatershedInitialized(blk);
    }

    private void EnsureBlockWatershedInitialized(WaterBlock blk)
    {
        RockiesWeatherModel? weather = Volatile.Read(ref _weather);
        if (!blk.HasWatershedData)
        {
            blk.EnsureWatershedInitialized(_geology, weather, _terrain);
            if (weather != null && !blk.HasSeededSnow)
                blk.SeedSnowFromWeather(weather, _terrain);
        }
        if (_geology != null && !blk.HasPopulatedBuriedBoulders && (_liveDirtCarvingEnabled || blk.WetCellCount > 0 || blk.HasBedEdits))
            PopulateAndExhumeBlockBoulders(blk, allowInitialExhume: blk.WetCellCount > 0 || _liveDirtCarvingEnabled || blk.HasBedEdits);
    }

    private List<GeologyBuriedBoulder> GetCellBuriedBoulders(int cx, int cz)
    {
        if (_cellBuriedBoulderCache.TryGetValue((cx, cz), out List<GeologyBuriedBoulder>? list))
            return list;

        list = new List<GeologyBuriedBoulder>(16);
        if (_geology != null)
        {
            double minX = cx * GeologyBoulderCellSpanMeters - GeologyBoulderCellSpanMeters * 0.5;
            double minZ = cz * GeologyBoulderCellSpanMeters - GeologyBoulderCellSpanMeters * 0.5;
            _geology.CollectBuriedBouldersInBounds(
                Meter.Create(minX),
                Meter.Create(minZ),
                Meter.Create(minX + GeologyBoulderCellSpanMeters),
                Meter.Create(minZ + GeologyBoulderCellSpanMeters),
                list,
                _terrain.RawElevationAt);
        }
        _cellBuriedBoulderCache[(cx, cz)] = list;
        if (_cellBuriedBoulderCache.Count > 256)
            _cellBuriedBoulderCache.Clear();
        return list;
    }

    private void PopulateAndExhumeBlockBoulders(WaterBlock blk, bool allowInitialExhume)
    {
        if (_geology == null || blk.HasPopulatedBuriedBoulders)
            return;

        lock (_geologyLock)
        {
            if (blk.HasPopulatedBuriedBoulders)
                return;
            blk.MarkBuriedBouldersPopulated();

            double ox = blk.Bx * BlockSpanD;
            double oz = blk.Bz * BlockSpanD;
            double halfSpan = GeologyBoulderCellSpanMeters * 0.5;
            int minCx = (int)Math.Floor((ox + halfSpan) / GeologyBoulderCellSpanMeters);
            int maxCx = (int)Math.Floor((ox + BlockSpanD - 1e-9 + halfSpan) / GeologyBoulderCellSpanMeters);
            int minCz = (int)Math.Floor((oz + halfSpan) / GeologyBoulderCellSpanMeters);
            int maxCz = (int)Math.Floor((oz + BlockSpanD - 1e-9 + halfSpan) / GeologyBoulderCellSpanMeters);

            int geoTag = GeologyBlockTag(blk.Bx, blk.Bz);
            double minGeoX = double.MaxValue, minGeoZ = double.MaxValue, maxGeoX = double.MinValue, maxGeoZ = double.MinValue;
            bool addedGeo = false;

            for (int cz = minCz; cz <= maxCz; cz++)
            {
                for (int cx = minCx; cx <= maxCx; cx++)
                {
                    List<GeologyBuriedBoulder> cellBoulders = GetCellBuriedBoulders(cx, cz);
                    for (int i = 0; i < cellBoulders.Count; i++)
                    {
                        GeologyBuriedBoulder gb = cellBoulders[i];
                        double gx = gb.XMeters.Meters().ToDisplayDouble();
                        double gz = gb.ZMeters.Meters().ToDisplayDouble();
                        if (gx < ox || gx >= ox + BlockSpanD || gz < oz || gz >= oz + BlockSpanD)
                            continue;
                        // Sub-boulder cobbles & medium stones (< 0.45 m radius or < 0.38 m height) are modeled
                        // hydraulically by Rickenmann & Recking (2011) bed roughness n_cell and rendered via WorldCells;
                        // rasterizing them as solid full-column 2D shallow-water wall obstacles double-counts drag and dams reaches.
                        if (gb.RadiusMeters < HydraulicObstacleMinRadiusMeters || gb.HeightMeters < HydraulicObstacleMinHeightMeters)
                            continue;
                        if (IsInNarrowFluvialChannel(gb.XMeters, gb.ZMeters, gb.RadiusMeters))
                            continue;

                        Meter localBed = Meter.Meters(blk.SampleBasePlusDeltaBedDouble(gb.XMeters.Meters(), gb.ZMeters.Meters()));
                        if (allowInitialExhume && (RockiesGeologyField.ShouldExhume(gb, localBed) || gb.TopElevMeters > localBed))
                        {
                            if (_exhumedGeologyBoulderIds.Add(gb.Id))
                            {
                                bool isStaticLag = !_liveExhumedGeologyBoulderIds.Contains(gb.Id);
                                AddGeologyBoulderObstacle(gb, geoTag, localBed, isStaticCellLagBoulder: isStaticLag, out double bMinX, out double bMinZ, out double bMaxX, out double bMaxZ);
                                minGeoX = Math.Min(minGeoX, bMinX);
                                minGeoZ = Math.Min(minGeoZ, bMinZ);
                                maxGeoX = Math.Max(maxGeoX, bMaxX);
                                maxGeoZ = Math.Max(maxGeoZ, bMaxZ);
                                addedGeo = true;
                            }
                        }
                        else if (!RockiesGeologyField.ShouldExhume(gb, localBed) && gb.TopElevMeters <= localBed)
                        {
                            blk.AddUnexhumedBoulder(gb);
                        }
                    }
                }
            }

            if (addedGeo)
            {
                blk.RebuildBoulders(_boulders, _geologyBoulders, preserveWaterSurface: true);
                RebuildBoulderLiftsInBounds(minGeoX, minGeoZ, maxGeoX, maxGeoZ, preserveWaterSurface: true);
            }
        }
    }

    private void ExhumeBlockBoulders(WaterBlock blk)
    {
        if (_geology == null || blk.UnexhumedBoulderCount == 0)
            return;

        bool anyExhumed = false;
        lock (_geologyLock)
        {
            int geoTag = GeologyBlockTag(blk.Bx, blk.Bz);
            double minGeoX = double.MaxValue, minGeoZ = double.MaxValue, maxGeoX = double.MinValue, maxGeoZ = double.MinValue;
            bool addedGeo = false;

            for (int i = blk.UnexhumedBoulderCount - 1; i >= 0; i--)
            {
                GeologyBuriedBoulder gb = blk.GetUnexhumedBoulder(i);
                if (gb.RadiusMeters < HydraulicObstacleMinRadiusMeters
                    || gb.HeightMeters < HydraulicObstacleMinHeightMeters
                    || IsInNarrowFluvialChannel(gb.XMeters, gb.ZMeters, gb.RadiusMeters))
                {
                    blk.RemoveUnexhumedBoulderAt(i);
                    continue;
                }
                Meter localBed = Meter.Meters(blk.SampleBasePlusDeltaBedDouble(gb.XMeters.Meters(), gb.ZMeters.Meters()));
                if (!RockiesGeologyField.ShouldExhume(gb, localBed))
                    continue;

                blk.RemoveUnexhumedBoulderAt(i);
                if (_exhumedGeologyBoulderIds.Add(gb.Id))
                {
                    _liveExhumedGeologyBoulderIds.Add(gb.Id);
                    AddGeologyBoulderObstacle(gb, geoTag, localBed, isStaticCellLagBoulder: false, out double bMinX, out double bMinZ, out double bMaxX, out double bMaxZ);
                    minGeoX = Math.Min(minGeoX, bMinX);
                    minGeoZ = Math.Min(minGeoZ, bMinZ);
                    maxGeoX = Math.Max(maxGeoX, bMaxX);
                    maxGeoZ = Math.Max(maxGeoZ, bMaxZ);
                    addedGeo = true;
                    anyExhumed = true;
                    Interlocked.Increment(ref _exhumedGeologyBoulderCount);
                }
            }

            if (addedGeo)
                RebuildBoulderLiftsInBounds(minGeoX, minGeoZ, maxGeoX, maxGeoZ);
            if (anyExhumed)
                Interlocked.Increment(ref _obstacleRevision);
        }
    }

    private bool IsInNarrowFluvialChannel(Meter xMeters, Meter zMeters, Meter boulderRadiusMeters)
    {
        double radiusM = Math.Max(0.1, boulderRadiusMeters.Meters().ToDisplayDouble());
        NearestStreamSample nearest = _terrain.Hydrology.FindNearestStream(
            xMeters, zMeters, Meter.Create(2.5 + radiusM));
        if (!nearest.Found)
            return false;

        double channelWidthM = nearest.ChannelWidthMeters.Meters().ToDisplayDouble();
        // Skip hydraulic bed-lift rasterization if the channel is narrow (< 2.2 m) or if the boulder's
        // diameter exceeds 35% of the active channel width (preventing un-eroded giant erratic dams in creeks).
        if (channelWidthM >= 2.2 && (2.0 * radiusM <= channelWidthM * 0.35))
            return false;

        double halfClearanceM = Math.Max(0.65, channelWidthM * 0.5) + radiusM + 0.25;
        return nearest.DistanceMeters.Meters().ToDisplayDouble() < halfClearanceM;
    }

    private void AddGeologyBoulderObstacle(
        GeologyBuriedBoulder gb,
        int geoTag,
        Meter localBed,
        bool isStaticCellLagBoulder,
        out double minX,
        out double minZ,
        out double maxX,
        out double maxZ)
    {
        double gx = gb.XMeters.Meters().ToDisplayDouble();
        double gz = gb.ZMeters.Meters().ToDisplayDouble();
        double maxH = Math.Max(0.05, gb.HeightMeters.Meters().ToDisplayDouble());
        double minProtrude = Math.Min(0.15, maxH);
        double protrudeH = Math.Clamp((gb.TopElevMeters - localBed).Meters().ToDisplayDouble(), minProtrude, Math.Min(0.75, maxH));
        double r = Math.Max(0.08, gb.RadiusMeters.Meters().ToDisplayDouble());

        _geologyBoulders.Add(new DynamicWaterBoulderObstacle(
            _nextObstacleId++,
            geoTag,
            gb.XMeters,
            gb.ZMeters,
            Meter.Create(r),
            Meter.Create(protrudeH),
            localBed,
            isStaticCellLagBoulder));

        if (!_exhumedIdsByTag.TryGetValue(geoTag, out List<long>? idList))
        {
            idList = new List<long>(4);
            _exhumedIdsByTag[geoTag] = idList;
        }
        idList.Add(gb.Id);

        minX = gx - r - 1.0;
        minZ = gz - r - 1.0;
        maxX = gx + r + 1.0;
        maxZ = gz + r + 1.0;
    }

    private void StepWatershedSourcesAll(double dt)
    {
        RockiesWeatherModel? weather = Volatile.Read(ref _weather);
        if (weather == null || dt <= 0.0 || _blocks.Count == 0)
            return;

        _watershedList.Clear();
        foreach (WaterBlock blk in _blocks.Values)
        {
            EnsureBlockWatershedInitialized(blk);
            _watershedList.Add(blk);
        }
        if (_watershedList.Count == 0)
            return;

        RunSurfaceSourcesOnList(weather, _watershedList, useBlockElapsed: false, fixedDt: dt);
        StepDarcyCrossBlockCore(_watershedList, dt);
        AccumulateSurfaceStateRevision(_watershedList);
    }

    private void StepWatershedSourcesVertical(int sliceIndex)
    {
        RockiesWeatherModel? weather = Volatile.Read(ref _weather);
        if (weather == null || _blocks.Count == 0)
            return;

        _watershedList.Clear();
        foreach (WaterBlock blk in _blocks.Values)
        {
            if (((blk.Bx * 31 + blk.Bz * 17) & 7) != sliceIndex)
                continue;
            EnsureBlockWatershedInitialized(blk);
            _watershedList.Add(blk);
        }
        if (_watershedList.Count == 0)
            return;

        RunSurfaceSourcesOnList(weather, _watershedList, useBlockElapsed: true, fixedDt: 0.0);
        AccumulateSurfaceStateRevision(_watershedList);
    }

    private void StepDarcyCrossBlock(double dt)
    {
        if (Volatile.Read(ref _weather) == null || dt <= 0.0 || _blocks.Count == 0)
            return;

        _watershedList.Clear();
        foreach (WaterBlock blk in _blocks.Values)
        {
            EnsureBlockWatershedInitialized(blk);
            _watershedList.Add(blk);
        }
        if (_watershedList.Count == 0)
            return;

        StepDarcyCrossBlockCore(_watershedList, dt);
        AccumulateSurfaceStateRevision(_watershedList);
    }

    private void RunSurfaceSourcesOnList(RockiesWeatherModel weather, List<WaterBlock> blocks, bool useBlockElapsed, double fixedDt)
    {
        bool hasPrecip = weather.PrecipRateMmPerHour.ToDisplayDouble() > 1e-6;

        // 1. Fill padded bed halos for blocks that need slope/aspect solar, rain/snow, ice, or ET/sink evaluation.
        for (int i = 0; i < blocks.Count; i++)
        {
            WaterBlock blk = blocks[i];
            if (!hasPrecip && !blk.HasAnySnow && !blk.HasAnyIce && blk.WetCellCount == 0 && !blk.HasThinSurfaceFilm && !blk.HasAnySubsurface)
                continue;

            GetCardinalNeighbors(blk.Bx, blk.Bz, out WaterBlock? west, out WaterBlock? east, out WaterBlock? north, out WaterBlock? south);
            blk.FillBedHalo(west, east, north, south);
        }

        // 2. Precipitation (rain/snow), Hock (1999/2003) snowmelt, Rawls (1983) Green-Ampt infiltration,
        //    river/lake ice thermodynamics, and atmospheric/subsurface water sinks.
        double simNow = _simTimeSeconds;
        _stepWatershedSimNowF = Fraction.Of(simNow);
        _stepWatershedDtF = Fraction.Of(fixedDt);

        if (blocks.Count == 1)
        {
            WaterBlock single = blocks[0];
            double blkDt = useBlockElapsed
                ? Math.Max(0.0, simNow - single.LastWatershedUpdateTimeSeconds.Seconds().ToDisplayDouble())
                : fixedDt;
            if (blkDt > 0.0 && (hasPrecip || single.HasAnySnow || single.HasAnyIce || single.WetCellCount > 0 || single.HasThinSurfaceFilm || single.HasAnySubsurface))
                single.StepSurfaceSourcesAndInfiltration(weather, Fraction.Of(blkDt), _terrain);
        }
        else
        {
            Parallel.For(0, blocks.Count, i =>
            {
                WaterBlock blk = blocks[i];
                double blkDt = useBlockElapsed
                    ? Math.Max(0.0, _stepWatershedSimNowF.ToDisplayDouble() - blk.LastWatershedUpdateTimeSeconds.Seconds().ToDisplayDouble())
                    : _stepWatershedDtF.ToDisplayDouble();
                if (blkDt > 0.0 && (hasPrecip || blk.HasAnySnow || blk.HasAnyIce || blk.WetCellCount > 0 || blk.HasThinSurfaceFilm || blk.HasAnySubsurface))
                    blk.StepSurfaceSourcesAndInfiltration(weather, Fraction.Of(blkDt), _terrain);
            });
        }

        Second nowSec = Second.Create(simNow);
        for (int i = 0; i < blocks.Count; i++)
            blocks[i].LastWatershedUpdateTimeSeconds = nowSec;
    }

    private void StepDarcyCrossBlockCore(List<WaterBlock> blocks, double dt)
    {
        // Wigmosta et al. (1994) / Dunne (1978) lateral Darcy seepage & saturation-excess springs across all active blocks.
        int darcySubsteps = Math.Clamp((int)Math.Ceiling(dt / 5.0), 1, 4);
        double dtDarcy = dt / darcySubsteps;
        Fraction dtDarcyF = Fraction.Of(dtDarcy);

        for (int s = 0; s < darcySubsteps; s++)
        {
            for (int i = 0; i < blocks.Count; i++)
                blocks[i].IsDarcyActive = false;

            bool anySubsurface = false;
            for (int i = 0; i < blocks.Count; i++)
            {
                WaterBlock blk = blocks[i];
                if (!blk.HasAnySubsurface) continue;
                anySubsurface = true;
                blk.IsDarcyActive = true;
                if (_blocks.TryGetValue((blk.Bx - 1, blk.Bz), out WaterBlock? w)) { EnsureBlockWatershedInitialized(w); w.IsDarcyActive = true; }
                if (_blocks.TryGetValue((blk.Bx + 1, blk.Bz), out WaterBlock? e)) { EnsureBlockWatershedInitialized(e); e.IsDarcyActive = true; }
                if (_blocks.TryGetValue((blk.Bx, blk.Bz - 1), out WaterBlock? n)) { EnsureBlockWatershedInitialized(n); n.IsDarcyActive = true; }
                if (_blocks.TryGetValue((blk.Bx, blk.Bz + 1), out WaterBlock? sb)) { EnsureBlockWatershedInitialized(sb); sb.IsDarcyActive = true; }
            }
            if (!anySubsurface) break;

            for (int i = 0; i < blocks.Count; i++)
            {
                WaterBlock blk = blocks[i];
                if (!blk.IsDarcyActive) continue;
                GetCardinalNeighbors(blk.Bx, blk.Bz, out WaterBlock? west, out WaterBlock? east, out WaterBlock? north, out WaterBlock? south);
                blk.FillDarcyHalo(
                    west != null && west.IsDarcyActive ? west : null,
                    east != null && east.IsDarcyActive ? east : null,
                    north != null && north.IsDarcyActive ? north : null,
                    south != null && south.IsDarcyActive ? south : null);
            }

            if (blocks.Count == 1)
            {
                if (blocks[0].IsDarcyActive)
                    blocks[0].StepDarcyAndExfiltration(dtDarcyF);
            }
            else
            {
                Parallel.For(0, blocks.Count, i =>
                {
                    if (blocks[i].IsDarcyActive)
                        blocks[i].StepDarcyAndExfiltration(dtDarcyF);
                });
            }
        }
    }

    private void AccumulateSurfaceStateRevision(List<WaterBlock> blocks)
    {
        double maxSurfChange = 0.0;
        for (int i = 0; i < blocks.Count; i++)
        {
            WaterBlock blk = blocks[i];
            if (blk.LastSurfaceChangeMeters > maxSurfChange)
                maxSurfChange = blk.LastSurfaceChangeMeters;
        }
        _pendingSurfaceStateDeltaMeters += maxSurfChange;
        if (_pendingSurfaceStateDeltaMeters >= 5e-4)
        {
            _pendingSurfaceStateDeltaMeters = 0.0;
            Interlocked.Increment(ref _surfaceStateRevision);
        }
    }

    private void StepFluvialCarvingAll(double dtMacro)
    {
        double morfac = Math.Max(0.0, (double)_liveCarvingMorfac);
        if (morfac <= 0.0 || dtMacro <= 0.0)
            return;

        if (!CollectActiveCarvingBlocksWithNeighbors(out double maxSpeed))
            return;

        RunSedimentAdvectionCrossBlock(dtMacro, maxSpeed);
        RunShieldsErosionOnList(morfac, useBlockElapsed: false, fixedDt: dtMacro);
        RunBankSlumpingCrossBlock(dtMacro, morfac);
        SyncFluvialCarvingPostStep(_watershedList);
    }

    private void StepFluvialCarvingVertical(int sliceIndex)
    {
        double morfac = Math.Max(0.0, (double)_liveCarvingMorfac);
        if (morfac <= 0.0)
            return;

        _watershedList.Clear();
        Second simNowSec = Second.Create(_simTimeSeconds);
        foreach (WaterBlock blk in _blocks.Values)
        {
            if (((blk.Bx * 31 + blk.Bz * 17) & 7) != sliceIndex)
                continue;
            // Strict observer independence: never passively scour, slump, or exhume unmodified natural channels
            // simply because the player stood within focus range; live morphodynamics act strictly on explicit
            // player hydraulic edits (digs, dams, diversions) and their carried sediment plumes.
            if (!blk.HasPlayerHydraulicEdit && !blk.HasBedEdits && !blk.HasAnySediment)
            {
                blk.LastCarvingUpdateTimeSeconds = simNowSec;
                continue;
            }
            if (!blk.IsAwake && blk.WetCellCount == 0 && !blk.HasThinSurfaceFilm
                && !blk.HasAnySediment && !blk.HasUnarmoredOrWetSoil && !blk.HasBedEdits)
            {
                blk.LastCarvingUpdateTimeSeconds = simNowSec;
                continue;
            }
            EnsureBlockWatershedInitialized(blk);
            _watershedList.Add(blk);
        }
        if (_watershedList.Count == 0)
            return;

        RunShieldsErosionOnList(morfac, useBlockElapsed: true, fixedDt: 0.0);
        SyncFluvialCarvingPostStep(_watershedList);
    }

    private void StepFluvialCarvingCrossBlock(double crossDt)
    {
        double morfac = Math.Max(0.0, (double)_liveCarvingMorfac);
        if (morfac <= 0.0 || crossDt <= 0.0)
            return;

        if (!CollectActiveCarvingBlocksWithNeighbors(out double maxSpeed))
            return;

        RunSedimentAdvectionCrossBlock(crossDt, maxSpeed);
        RunBankSlumpingCrossBlock(crossDt, morfac);
        SyncFluvialCarvingPostStep(_watershedList);
    }

    private bool CollectActiveCarvingBlocksWithNeighbors(out double maxSpeed)
    {
        _watershedList.Clear();
        _watershedSet.Clear();
        maxSpeed = 0.25;
        foreach (WaterBlock blk in _blocks.Values)
        {
            // Strict observer independence: restrict live Shields scour, bank slumping, and dynamic boulder
            // exhumation strictly to blocks with explicit player hydraulic edits or carried sediment plumes.
            if (!blk.HasPlayerHydraulicEdit && !blk.HasBedEdits && !blk.HasAnySediment)
                continue;
            EnsureBlockWatershedInitialized(blk);
            if (!blk.IsAwake && blk.WetCellCount == 0 && !blk.HasThinSurfaceFilm
                && !blk.HasAnySediment && !blk.HasUnarmoredOrWetSoil && !blk.HasBedEdits)
                continue;

            _watershedList.Add(blk);
            _watershedSet.Add(blk);
            if (blk.MaxWaveSpeedMps > maxSpeed)
                maxSpeed = blk.MaxWaveSpeedMps;
        }
        if (_watershedList.Count == 0)
            return false;

        // Include allocated neighbors bordering active blocks so sediment advection and bank slumping
        // apply matching conservative fluxes across every shared 16 m seam.
        int activeCount = _watershedList.Count;
        for (int i = 0; i < activeCount; i++)
        {
            WaterBlock blk = _watershedList[i];
            TryAddWatershedNeighbor(blk.Bx - 1, blk.Bz, ref maxSpeed);
            TryAddWatershedNeighbor(blk.Bx + 1, blk.Bz, ref maxSpeed);
            TryAddWatershedNeighbor(blk.Bx, blk.Bz - 1, ref maxSpeed);
            TryAddWatershedNeighbor(blk.Bx, blk.Bz + 1, ref maxSpeed);
        }
        return true;
    }

    private void RunSedimentAdvectionCrossBlock(double dtMacro, double maxSpeed)
    {
        // Conservative upwind advection of entrained sediment with water velocity across all active blocks.
        int advSubsteps = Math.Clamp((int)Math.Ceiling(maxSpeed * dtMacro / (0.20 * CellSizeD)), 1, 32);
        double dtAdv = dtMacro / advSubsteps;
        Fraction dtAdvF = Fraction.Of(dtAdv);

        for (int s = 0; s < advSubsteps; s++)
        {
            bool anySed = false;
            for (int i = 0; i < _watershedList.Count; i++)
            {
                WaterBlock blk = _watershedList[i];
                blk.IsSedimentAdvectActive = false;
                GetCardinalNeighbors(blk.Bx, blk.Bz, out WaterBlock? west, out WaterBlock? east, out WaterBlock? north, out WaterBlock? south);
                bool westIn = west != null && _watershedSet.Contains(west);
                bool eastIn = east != null && _watershedSet.Contains(east);
                bool northIn = north != null && _watershedSet.Contains(north);
                bool southIn = south != null && _watershedSet.Contains(south);

                if (blk.HasAnySediment
                    || (westIn && west!.HasAnySediment)
                    || (eastIn && east!.HasAnySediment)
                    || (northIn && north!.HasAnySediment)
                    || (southIn && south!.HasAnySediment))
                {
                    anySed = true;
                    blk.IsSedimentAdvectActive = true;
                    blk.FillSedimentAdvectionHalo(
                        westIn ? west : null,
                        eastIn ? east : null,
                        northIn ? north : null,
                        southIn ? south : null,
                        blockOutflowW: west != null && !westIn,
                        blockOutflowE: east != null && !eastIn,
                        blockOutflowN: north != null && !northIn,
                        blockOutflowS: south != null && !southIn);
                }
            }
            if (!anySed) break;

            if (_watershedList.Count == 1)
            {
                if (_watershedList[0].IsSedimentAdvectActive)
                    _watershedList[0].StepSedimentAdvection(dtAdvF);
            }
            else
            {
                Parallel.For(0, _watershedList.Count, i =>
                {
                    WaterBlock blk = _watershedList[i];
                    if (blk.IsSedimentAdvectActive)
                        blk.StepSedimentAdvection(dtAdvF);
                });
            }
        }
    }

    private void RunShieldsErosionOnList(double morfac, bool useBlockElapsed, double fixedDt)
    {
        // Shields + Wong-Parker (2006) + Parker (1990) armoring + Paola-Voller (2005) Exner + Sklar-Dietrich (2004).
        double simNow = _simTimeSeconds;
        _stepWatershedSimNowF = Fraction.Of(simNow);
        _stepWatershedDtF = Fraction.Of(fixedDt);
        _stepMorfacF = Fraction.Of(morfac);
        _stepManningN2GF = Fraction.Of(GravityMps2 * _manningN * _manningN);
        lock (_geologyLock)
            _stepAnyExternalBoulder = _boulders.Count > 0 || _geologyBoulders.Count > 0;

        if (_watershedList.Count == 1)
        {
            WaterBlock blk = _watershedList[0];
            double blkDt = useBlockElapsed
                ? Math.Max(0.0, simNow - blk.LastCarvingUpdateTimeSeconds.Seconds().ToDisplayDouble())
                : fixedDt;
            if (blkDt > 0.0)
                blk.StepShieldsErosionDeposition(Fraction.Of(blkDt), _stepMorfacF, _stepManningN2GF, _stepAnyExternalBoulder);
        }
        else
        {
            Parallel.For(0, _watershedList.Count, i =>
            {
                WaterBlock blk = _watershedList[i];
                double blkDt = useBlockElapsed
                    ? Math.Max(0.0, _stepWatershedSimNowF.ToDisplayDouble() - blk.LastCarvingUpdateTimeSeconds.Seconds().ToDisplayDouble())
                    : _stepWatershedDtF.ToDisplayDouble();
                if (blkDt > 0.0)
                    blk.StepShieldsErosionDeposition(Fraction.Of(blkDt), _stepMorfacF, _stepManningN2GF, _stepAnyExternalBoulder);
            });
        }

        Second nowSec = Second.Create(simNow);
        for (int i = 0; i < _watershedList.Count; i++)
            _watershedList[i].LastCarvingUpdateTimeSeconds = nowSec;
    }

    private void RunBankSlumpingCrossBlock(double dtMacro, double morfac)
    {
        // Julien (2010) 32-degree wet/disturbed soil bank slumping (3 passes) across all active blocks.
        double dtMorph = dtMacro * morfac;
        double slumpAlpha = 1.0 - Math.Exp(-0.85 * Math.Min(dtMorph, 20.0));
        _stepSlumpAlphaF = Fraction.Of(slumpAlpha);

        const int slumpPasses = 3;
        for (int pass = 0; pass < slumpPasses; pass++)
        {
            for (int i = 0; i < _watershedList.Count; i++)
            {
                WaterBlock blk = _watershedList[i];
                GetCardinalNeighbors(blk.Bx, blk.Bz, out WaterBlock? west, out WaterBlock? east, out WaterBlock? north, out WaterBlock? south);
                blk.FillSlumpHalo(
                    west != null && _watershedSet.Contains(west) ? west : null,
                    east != null && _watershedSet.Contains(east) ? east : null,
                    north != null && _watershedSet.Contains(north) ? north : null,
                    south != null && _watershedSet.Contains(south) ? south : null);
            }

            if (_watershedList.Count == 1)
            {
                _watershedList[0].StepBankSlumping(_stepSlumpAlphaF);
            }
            else
            {
                Parallel.For(0, _watershedList.Count, i => _watershedList[i].StepBankSlumping(_stepSlumpAlphaF));
            }
        }
    }

    private void SyncFluvialCarvingPostStep(List<WaterBlock> blocks)
    {
        // Sync persisted bed deltas for TerrainField.ElevationAt, throttle dirty cell rebuilds, and exhume boulders.
        double frameMaxDelta = 0.0;
        for (int i = 0; i < blocks.Count; i++)
        {
            WaterBlock blk = blocks[i];
            double blkDelta = blk.LastMaxCarveDeltaMeters;
            if (blkDelta > frameMaxDelta)
                frameMaxDelta = blkDelta;

            if (blkDelta > 0.0)
            {
                blk.HasFluvialBedEdits = true;
                if (blk.MaxAbsBedDeltaMeters > 0.002f || _persistedBedDeltas.ContainsKey((blk.Bx, blk.Bz)))
                {
                    var freshPersisted = new double[BlockCells * BlockCells];
                    blk.CopyBedDeltaTo(freshPersisted);
                    _persistedBedDeltas[(blk.Bx, blk.Bz)] = freshPersisted;
                }

                blk.UnreportedBedRevisionCarveMeters += (float)blkDelta;
                if (blk.UnreportedBedRevisionCarveMeters >= 0.03f)
                {
                    int rev = Interlocked.Increment(ref _bedRevision);
                    blk.StampBedRevision(rev);
                    _persistedBlockBedRevisions[(blk.Bx, blk.Bz)] = rev;
                }

                blk.UnreportedTerrainCellDeltaMeters += (float)blkDelta;
                if (blk.UnreportedTerrainCellDeltaMeters >= 0.05f)
                {
                    blk.UnreportedTerrainCellDeltaMeters = 0.0f;
                    MarkDirtyBedCellsInBounds(
                        blk.OriginXMeters, blk.OriginZMeters,
                        blk.OriginXMeters + BlockSpanD, blk.OriginZMeters + BlockSpanD);
                }

                if (_geology != null)
                    ExhumeBlockBoulders(blk);

                blk.ResetLastMaxCarveDelta();
            }
        }

        if (frameMaxDelta > 0.0)
        {
            _pendingSurfaceStateDeltaMeters += frameMaxDelta;
            if (_pendingSurfaceStateDeltaMeters >= 5e-4)
            {
                _pendingSurfaceStateDeltaMeters = 0.0;
                Interlocked.Increment(ref _surfaceStateRevision);
            }
        }
    }

    private void TryAddWatershedNeighbor(int bx, int bz, ref double maxSpeed)
    {
        if (_blocks.TryGetValue((bx, bz), out WaterBlock? nbr) && _watershedSet.Add(nbr))
        {
            EnsureBlockWatershedInitialized(nbr);
            _watershedList.Add(nbr);
            if (nbr.MaxWaveSpeedMps > maxSpeed)
                maxSpeed = nbr.MaxWaveSpeedMps;
        }
    }

    private static int GeologyBlockTag(int bx, int bz)
    {
        unchecked
        {
            int packed = ((bx + 16384) << 15) | ((bz + 16384) & 0x7FFF);
            return -1 - (packed & 0x3FFFFFFF);
        }
    }

    private void GetCardinalNeighbors(
        int bx, int bz,
        out WaterBlock? west, out WaterBlock? east, out WaterBlock? north, out WaterBlock? south)
    {
        _blocks.TryGetValue((bx - 1, bz), out west);
        _blocks.TryGetValue((bx + 1, bz), out east);
        _blocks.TryGetValue((bx, bz - 1), out north);
        _blocks.TryGetValue((bx, bz + 1), out south);
    }

    private void WakeNeighborBlocks(int bx, int bz)
    {
        if (_blocks.TryGetValue((bx - 1, bz), out WaterBlock? w)) w.Wake();
        if (_blocks.TryGetValue((bx + 1, bz), out WaterBlock? e)) e.Wake();
        if (_blocks.TryGetValue((bx, bz - 1), out WaterBlock? n)) n.Wake();
        if (_blocks.TryGetValue((bx, bz + 1), out WaterBlock? s)) s.Wake();
    }

    private void RasterizeLogOntoAllocatedBlocks(DynamicWaterLogObstacle log)
    {
        double pad = log.RadiusMeters.Meters().ToDisplayDouble() + CellSizeD * 1.5;
        double sx = log.StartXMeters.Meters().ToDisplayDouble();
        double sz = log.StartZMeters.Meters().ToDisplayDouble();
        double ex = log.EndXMeters.Meters().ToDisplayDouble();
        double ez = log.EndZMeters.Meters().ToDisplayDouble();

        int bx0 = WorldToBlockCoord(Math.Min(sx, ex) - pad);
        int bx1 = WorldToBlockCoord(Math.Max(sx, ex) + pad);
        int bz0 = WorldToBlockCoord(Math.Min(sz, ez) - pad);
        int bz1 = WorldToBlockCoord(Math.Max(sz, ez) + pad);

        for (int bz = bz0; bz <= bz1; bz++)
        {
            for (int bx = bx0; bx <= bx1; bx++)
            {
                if (_blocks.TryGetValue((bx, bz), out WaterBlock? blk))
                {
                    blk.RasterizeLog(log);
                    blk.Wake();
                }
            }
        }
    }

    private void ReapplyLogsInBounds(double minX, double minZ, double maxX, double maxZ)
    {
        int bx0 = WorldToBlockCoord(minX);
        int bx1 = WorldToBlockCoord(maxX);
        int bz0 = WorldToBlockCoord(minZ);
        int bz1 = WorldToBlockCoord(maxZ);

        for (int bz = bz0; bz <= bz1; bz++)
        {
            for (int bx = bx0; bx <= bx1; bx++)
            {
                if (!_blocks.TryGetValue((bx, bz), out WaterBlock? blk))
                    continue;
                blk.ClearLogWeirs();
                double ox = bx * BlockSpanD;
                double oz = bz * BlockSpanD;
                for (int i = 0; i < _logs.Count; i++)
                {
                    if (LogIntersectsBlock(_logs[i], ox, oz))
                        blk.RasterizeLog(_logs[i]);
                }
                blk.Wake();
            }
        }
    }

    private void RebuildBoulderLiftsInBounds(double minX, double minZ, double maxX, double maxZ, bool preserveWaterSurface = false)
    {
        int bx0 = WorldToBlockCoord(minX);
        int bx1 = WorldToBlockCoord(maxX);
        int bz0 = WorldToBlockCoord(minZ);
        int bz1 = WorldToBlockCoord(maxZ);

        for (int bz = bz0; bz <= bz1; bz++)
        {
            for (int bx = bx0; bx <= bx1; bx++)
            {
                if (_blocks.TryGetValue((bx, bz), out WaterBlock? blk))
                {
                    blk.RebuildBoulders(_boulders, _geologyBoulders, preserveWaterSurface);
                    blk.Wake();
                }
            }
        }
    }

    private bool HasAnyObstacleIntersectingBlock(int bx, int bz)
    {
        double ox = bx * BlockSpanD;
        double oz = bz * BlockSpanD;
        lock (_geologyLock)
        {
            for (int i = 0; i < _logs.Count; i++)
            {
                if (LogIntersectsBlock(_logs[i], ox, oz))
                    return true;
            }
            for (int i = 0; i < _boulders.Count; i++)
            {
                if (BoulderIntersectsBlock(_boulders[i], ox, oz))
                    return true;
            }
        }
        return false;
    }

    private bool HasLiveExhumedBoulderInBlock(int bx, int bz)
    {
        int geoTag = GeologyBlockTag(bx, bz);
        lock (_geologyLock)
        {
            for (int i = 0; i < _geologyBoulders.Count; i++)
            {
                DynamicWaterBoulderObstacle gb = _geologyBoulders[i];
                if (gb.SourceTag == geoTag && !gb.IsStaticCellLagBoulder)
                    return true;
            }
        }
        return false;
    }

    private bool HasPlayerObstacleIntersectingBlock(int bx, int bz)
    {
        double ox = bx * BlockSpanD;
        double oz = bz * BlockSpanD;
        lock (_geologyLock)
        {
            for (int i = 0; i < _logs.Count; i++)
            {
                if (_logs[i].SourceTag == 0 && LogIntersectsBlock(_logs[i], ox, oz))
                    return true;
            }
            for (int i = 0; i < _boulders.Count; i++)
            {
                if (_boulders[i].SourceTag == 0 && BoulderIntersectsBlock(_boulders[i], ox, oz))
                    return true;
            }
        }
        return false;
    }

    private static bool LogIntersectsBlock(in DynamicWaterLogObstacle log, double ox, double oz)
    {
        double pad = log.RadiusMeters.Meters().ToDisplayDouble() + CellSizeD * 2.0;
        double sx = log.StartXMeters.Meters().ToDisplayDouble();
        double sz = log.StartZMeters.Meters().ToDisplayDouble();
        double ex = log.EndXMeters.Meters().ToDisplayDouble();
        double ez = log.EndZMeters.Meters().ToDisplayDouble();
        return Math.Max(sx, ex) + pad >= ox
            && Math.Min(sx, ex) - pad <= ox + BlockSpanD
            && Math.Max(sz, ez) + pad >= oz
            && Math.Min(sz, ez) - pad <= oz + BlockSpanD;
    }

    private static bool BoulderIntersectsBlock(in DynamicWaterBoulderObstacle b, double ox, double oz)
    {
        double pad = b.RadiusMeters.Meters().ToDisplayDouble() + 1.0;
        double cx = b.CenterXMeters.Meters().ToDisplayDouble();
        double cz = b.CenterZMeters.Meters().ToDisplayDouble();
        return cx + pad >= ox && cx - pad <= ox + BlockSpanD
            && cz + pad >= oz && cz - pad <= oz + BlockSpanD;
    }

    private double SampleCurrentBedDouble(double x, double z)
    {
        int bx = WorldToBlockCoord(x);
        int bz = WorldToBlockCoord(z);
        if (_blocks.TryGetValue((bx, bz), out WaterBlock? blk))
            return blk.SampleBedDouble(Fraction.Of(x), Fraction.Of(z)).ToDisplayDouble();

        double staticBed = _terrain.SampleStaticElevationMeters(Meter.Create(x), Meter.Create(z)).Meters().ToDisplayDouble();
        if (_persistedBedDeltas.TryGetValue((bx, bz), out double[]? persisted))
        {
            int lx = Math.Clamp((int)Math.Floor((x - bx * BlockSpanD) / CellSizeD), 0, BlockCells - 1);
            int lz = Math.Clamp((int)Math.Floor((z - bz * BlockSpanD) / CellSizeD), 0, BlockCells - 1);
            staticBed = Math.Max(_minBedElevationMeters, staticBed + persisted[lz * BlockCells + lx]);
        }
        return staticBed;
    }

    private void MarkDirtyBedCellsInBounds(double minX, double minZ, double maxX, double maxZ)
    {
        double cellSize = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
        int cx0 = (int)Math.Floor((minX - 2.0) / cellSize);
        int cx1 = (int)Math.Floor((maxX + 2.0) / cellSize);
        int cz0 = (int)Math.Floor((minZ - 2.0) / cellSize);
        int cz1 = (int)Math.Floor((maxZ + 2.0) / cellSize);

        lock (_dirtyBedCellsLock)
        {
            for (int cz = cz0; cz <= cz1; cz++)
            {
                for (int cx = cx0; cx <= cx1; cx++)
                    _dirtyBedCells.Add(new CellCoord(cx, cz));
            }
        }
    }

    private static int WorldToBlockCoord(double w) => (int)Math.Floor(w / BlockSpanD);

    private static double ClosestDistToBlock(double px, double pz, int bx, int bz)
    {
        double minX = bx * BlockSpanD;
        double minZ = bz * BlockSpanD;
        double cx = Math.Clamp(px, minX, minX + BlockSpanD);
        double cz = Math.Clamp(pz, minZ, minZ + BlockSpanD);
        double dx = px - cx;
        double dz = pz - cz;
        return Math.Sqrt(dx * dx + dz * dz);
    }

    private static double CenterDistToBlock(double px, double pz, int bx, int bz)
    {
        double cx = (bx + 0.5) * BlockSpanD;
        double cz = (bz + 0.5) * BlockSpanD;
        double dx = px - cx;
        double dz = pz - cz;
        return Math.Sqrt(dx * dx + dz * dz);
    }

    private static double DistPointToSegment(double ax, double az, double bx, double bz, double px, double pz)
    {
        double dx = bx - ax;
        double dz = bz - az;
        double lenSq = dx * dx + dz * dz;
        double t = lenSq > 1e-9 ? Math.Clamp(((px - ax) * dx + (pz - az) * dz) / lenSq, 0.0, 1.0) : 0.0;
        double cx = ax + dx * t;
        double cz = az + dz * t;
        return Math.Sqrt((px - cx) * (px - cx) + (pz - cz) * (pz - cz));
    }

    /// <summary>
    /// Sparse 64 × 64 cell shallow-water block. All double arrays and double fields stay strictly
    /// private inside this type so the public/internal model contract holds zero bare doubles.
    /// </summary>
    private sealed class WaterBlock
    {
        public int Bx { get; }
        public int Bz { get; }
        public float OriginXMeters { get; }
        public float OriginZMeters { get; }
        public bool HasPlayerHydraulicEdit { get; set; }
        public int Version => Volatile.Read(ref _version);
        public int BlockBedRevision => Volatile.Read(ref _blockBedRevision);
        public bool IsAwake => _isAwake;
        public bool HasPlayerBedEdits { get; set; }
        public bool HasFluvialBedEdits { get; set; }
        public bool HasBedEdits => HasPlayerBedEdits || HasFluvialBedEdits;
        public bool IsDarcyActive { get; set; }
        internal bool IsSedimentAdvectActive;
        public float MaxAbsBedDeltaMeters => (float)_maxAbsBedDeltaMeters;
        public int WetCellCount { get => _wetCellCount; private set => _wetCellCount = value; }
        public int TurbulentCellCount { get => _turbulentCellCount; private set => _turbulentCellCount = value; }
        public float MaxWaveSpeedMps { get; private set; } = 1.0f;
        public bool TouchWest { get; private set; }
        public bool TouchEast { get; private set; }
        public bool TouchNorth { get; private set; }
        public bool TouchSouth { get; private set; }
        public float CalmDurationSeconds => (float)_calmDurationSeconds;
        public bool HasWatershedData => _hasWatershedData;
        public bool HasSeededSnow => _hasSeededSnow;
        public bool HasPopulatedBuriedBoulders => _hasPopulatedBuriedBoulders;
        public bool HasAnySnow => _hasAnySnow;
        public bool HasAnyIce => _hasAnyIce;
        public bool HasAnySediment => _hasAnySediment;
        public bool HasAnySubsurface => _hasAnySubsurface;
        public bool HasThinSurfaceFilm => _hasThinSurfaceFilm;
        public bool HasUnarmoredOrWetSoil => _hasUnarmoredOrWetSoil;
        public Second LastWatershedUpdateTimeSeconds
        {
            get => Second.Create(_lastWatershedUpdateTimeSeconds);
            set => _lastWatershedUpdateTimeSeconds = value.Seconds().ToDisplayDouble();
        }
        public Second LastCarvingUpdateTimeSeconds
        {
            get => Second.Create(_lastCarvingUpdateTimeSeconds);
            set => _lastCarvingUpdateTimeSeconds = value.Seconds().ToDisplayDouble();
        }
        public float LastMaxCarveDeltaMeters => (float)_lastMaxCarveDeltaMeters;
        public void ResetLastMaxCarveDelta() => _lastMaxCarveDeltaMeters = 0.0;
        public float UnreportedBedRevisionCarveMeters
        {
            get => (float)_unreportedBedRevisionCarveMeters;
            set => _unreportedBedRevisionCarveMeters = value;
        }
        public float UnreportedTerrainCellDeltaMeters
        {
            get => (float)_unreportedTerrainCellDeltaMeters;
            set => _unreportedTerrainCellDeltaMeters = value;
        }
        private void IncrementVersion() => Interlocked.Increment(ref _version);
        public void StampBedRevision(int revision)
        {
            while (true)
            {
                int cur = Volatile.Read(ref _blockBedRevision);
                if (revision <= cur) break;
                if (Interlocked.CompareExchange(ref _blockBedRevision, revision, cur) == cur) break;
            }
            _unreportedBedRevisionCarveMeters = 0.0;
        }
        public float LastSurfaceChangeMeters => (float)_lastSurfaceChangeMeters;
        public int UnexhumedBoulderCount => _unexhumedBoulders?.Count ?? 0;

        private readonly double _originXD;
        private readonly double _originZD;
        private readonly double _minBedElevMeters;

        private readonly double[] _baseBedMeters;
        private readonly Meter[] _baseCarveMeters;
        private readonly double[] _bedDeltaMeters;
        private readonly double[] _boulderLiftMeters;
        private readonly double[] _cellManningN2G;
        private double[] _bedMeters;
        private double[] _nextBedMeters;

        private double[] _depthMeters;
        private double[] _qxM2PerSec;
        private double[] _qzM2PerSec;
        private double[] _nextDepth;
        private double[] _nextQx;
        private double[] _nextQz;

        // Per-cell watershed, soil, snowpack, armoring, and sediment layers (allocated on demand).
        private int _version;
        private int _blockBedRevision;
        private volatile bool _isAwake = true;
        private volatile int _wetCellCount;
        private volatile int _turbulentCellCount;
        private volatile bool _hasWatershedData;
        private volatile bool _hasSeededSnow;
        private volatile bool _hasPopulatedBuriedBoulders;
        private volatile bool _hasAnySnow;
        private volatile bool _hasAnyIce;
        private volatile bool _hasAnySediment;
        private volatile bool _hasAnySubsurface;
        private volatile bool _hasThinSurfaceFilm;
        private volatile bool _hasUnarmoredOrWetSoil;
        private bool _hasAnySlumpEligibleInHalo;
        private double _lastWatershedUpdateTimeSeconds;
        private double _lastCarvingUpdateTimeSeconds;
        private double _lastMaxCarveDeltaMeters;
        private double _unreportedBedRevisionCarveMeters;
        private double _unreportedTerrainCellDeltaMeters;
        private double _lastSurfaceChangeMeters;
        private double _iceVersionAccumMeters;
        private byte[]? _disturbedMask;
        private double[]? _snowSweMeters;
        private double[]? _nextSnowSweMeters;
        private double[]? _iceThicknessMeters;
        private double[]? _nextIceThicknessMeters;
        private double[]? _soilThicknessMeters;
        private double[]? _initialSoilThicknessMeters;
        private double[]? _bedrockElevMeters;
        private double[]? _armorFrac;
        private double[]? _nextArmorFrac;
        private double[]? _baseGrainD50Meters;
        private double[]? _bedrockErodibilityFactor;
        private double[]? _fractureWeaknessFrac;
        private double[]? _subsurfaceWaterMeters;
        private double[]? _cumulativeInfiltrationMeters;
        private double[]? _sedimentDepthMeters;
        private double[]? _effectiveAslMeters;
        private double[]? _nextSubsurfaceWater;
        private double[]? _nextSedimentDepth;
        private double[]? _nextSoilThickness;
        private double[]? _padBedrock;
        private double[]? _padSoilThickness;
        private double[]? _padSubsurface;
        private double[]? _padSediment;
        private double[]? _padSlumpEligible;
        private byte[]? _padNarrowWetChannel;
        private double[]? _darcyFx, _darcyFz;
        private double[]? _sedFx, _sedFz;
        private double[]? _slumpFx, _slumpFz;
        private List<GeologyBuriedBoulder>? _unexhumedBoulders;

        private readonly double[] _faceXWeirMeters;
        private readonly double[] _faceXOpenFrac;
        private readonly double[] _faceZWeirMeters;
        private readonly double[] _faceZOpenFrac;
        private readonly double[] _haloRightWeirX;
        private readonly double[] _haloRightOpenX;
        private readonly double[] _haloBottomWeirZ;
        private readonly double[] _haloBottomOpenZ;

        private double[] _froude;
        private double[] _nextFroude;
        private double[] _turbulence;
        private double[] _nextTurbulence;
        private bool[] _isJumpCell;
        private bool[] _nextIsJumpCell;
        private int[] _rowMinX;
        private int[] _rowMaxX;
        private int[] _newRowMinX;
        private int[] _newRowMaxX;
        private readonly int[] _activeMinX;
        private readonly int[] _activeMaxX;
        private bool _northHaloWet;
        private bool _southHaloWet;

        // Pre-allocated scratch buffers (zero GC per step).
        private readonly double[] _padBed;
        private readonly double[] _padDepth;
        private readonly double[] _padQx;
        private readonly double[] _padQz;
        private readonly double[] _fxH, _fxQx, _fxQz, _sxLeft, _sxRight;
        private readonly double[] _fzH, _fzQx, _fzQz, _szLeft, _szRight;

        // Cached 64-element HydrologyField boundary strips (4 doubles per cell: Bed, Depth, VelX, VelZ).
        private double[]? _westBoundary;
        private double[]? _eastBoundary;
        private double[]? _northBoundary;
        private double[]? _southBoundary;

        private double _calmDurationSeconds;
        private double _maxAbsBedDeltaMeters;
        private bool _padBedInteriorDirty = true;
        private readonly object _sampleLock = new();
        private readonly object _watershedInitLock = new();

        public WaterBlock(int bx, int bz, float originXMeters, float originZMeters, double minBedElevMeters)
        {
            Bx = bx;
            Bz = bz;
            OriginXMeters = originXMeters;
            OriginZMeters = originZMeters;
            _originXD = bx * BlockSpanD;
            _originZD = bz * BlockSpanD;
            _minBedElevMeters = minBedElevMeters;

            const int n = BlockCells;
            const int count = n * n;
            const int padCount = (n + 2) * (n + 2);
            const int fxCount = n * (n + 1);
            const int fzCount = (n + 1) * n;

            _baseBedMeters = new double[count];
            _baseCarveMeters = new Meter[count];
            _bedDeltaMeters = new double[count];
            _boulderLiftMeters = new double[count];
            _cellManningN2G = new double[count];
            _bedMeters = new double[count];
            _nextBedMeters = new double[count];
            _depthMeters = new double[count];
            _qxM2PerSec = new double[count];
            _qzM2PerSec = new double[count];
            _nextDepth = new double[count];
            _nextQx = new double[count];
            _nextQz = new double[count];

            _faceXWeirMeters = new double[count];
            _faceXOpenFrac = new double[count];
            _faceZWeirMeters = new double[count];
            _faceZOpenFrac = new double[count];
            _haloRightWeirX = new double[n];
            _haloRightOpenX = new double[n];
            _haloBottomWeirZ = new double[n];
            _haloBottomOpenZ = new double[n];

            Array.Fill(_faceXWeirMeters, NoWeirSentinel);
            Array.Fill(_faceXOpenFrac, 1.0);
            Array.Fill(_faceZWeirMeters, NoWeirSentinel);
            Array.Fill(_faceZOpenFrac, 1.0);
            Array.Fill(_haloRightWeirX, NoWeirSentinel);
            Array.Fill(_haloRightOpenX, 1.0);
            Array.Fill(_haloBottomWeirZ, NoWeirSentinel);
            Array.Fill(_haloBottomOpenZ, 1.0);

            _froude = new double[count];
            _nextFroude = new double[count];
            _turbulence = new double[count];
            _nextTurbulence = new double[count];
            _isJumpCell = new bool[count];
            _nextIsJumpCell = new bool[count];
            _rowMinX = new int[n];
            _rowMaxX = new int[n];
            _newRowMinX = new int[n];
            _newRowMaxX = new int[n];
            _activeMinX = new int[n];
            _activeMaxX = new int[n];
            Array.Fill(_rowMinX, 0);
            Array.Fill(_rowMaxX, n - 1);

            _padBed = new double[padCount];
            _padDepth = new double[padCount];
            _padQx = new double[padCount];
            _padQz = new double[padCount];

            _fxH = new double[fxCount];
            _fxQx = new double[fxCount];
            _fxQz = new double[fxCount];
            _sxLeft = new double[fxCount];
            _sxRight = new double[fxCount];

            _fzH = new double[fzCount];
            _fzQx = new double[fzCount];
            _fzQz = new double[fzCount];
            _szLeft = new double[fzCount];
            _szRight = new double[fzCount];
        }

        public bool SleptOutOfRange { get; private set; }
        public int LastSeededWaterStageRevision { get; private set; } = -1;
        public Fraction LastSeededFlowScale { get; private set; } = Fraction.One;

        public void StampStageSync(int waterStageRevision, Fraction flowScale)
        {
            LastSeededWaterStageRevision = waterStageRevision;
            LastSeededFlowScale = flowScale;
        }

        public void Wake()
        {
            _isAwake = true;
            SleptOutOfRange = false;
            _calmDurationSeconds = 0.0;
        }

        public void Sleep(bool outOfRange = false)
        {
            _isAwake = false;
            SleptOutOfRange = outOfRange;
        }

        public void InvalidateBoundaryStrips()
        {
            _westBoundary = null;
            _eastBoundary = null;
            _northBoundary = null;
            _southBoundary = null;
        }

        public void SeedFromTerrain(TerrainField terrain, object? persistedDeltaObj, Fraction seasonalFlowScaleFrac)
        {
            double[]? persisted = persistedDeltaObj as double[];

            const int n = BlockCells;
            double half = CellSizeD * 0.5;
            int wetCount = 0;
            double maxWave = 0.25;
            double maxAbsDelta = 0.0;

            for (int lz = 0; lz < n; lz++)
            {
                Meter wzM = Meter.Create(_originZD + lz * CellSizeD + half);
                int row = lz * n;
                int minX = n, maxX = -1;
                for (int lx = 0; lx < n; lx++)
                {
                    Meter wxM = Meter.Create(_originXD + lx * CellSizeD + half);
                    // Authoritative watershed state: SampleStaticCell already reflects live
                    // flow-scaled stage eta_watershed(t) and Manning equilibrium velocity
                    // with zero uncoupled depthScale distortion.
                    terrain.SampleStaticCell(wxM, wzM, out Meter staticBedM, out WaterSample hydro);
                    int idx = row + lx;

                    double baseBed = staticBedM.Meters().ToDisplayDouble();
                    double delta = persisted != null ? persisted[idx] : 0.0;
                    _baseBedMeters[idx] = baseBed;
                    _baseCarveMeters[idx] = hydro.BedCarveMeters;
                    _bedDeltaMeters[idx] = delta;
                    double cellBed = Math.Max(_minBedElevMeters, baseBed + delta);
                    _bedMeters[idx] = cellBed;
                    double absDelta = Math.Abs(delta);
                    if (absDelta > maxAbsDelta) maxAbsDelta = absDelta;

                    double h = hydro.WaterDepthMeters.Meters().ToDisplayDouble();
                    if (h > 0.001 && Math.Abs(delta) > 1e-6)
                    {
                        double hydroWse = baseBed + h;
                        h = Math.Max(0.0, hydroWse - cellBed);
                    }

                    if (h > 0.001)
                    {
                        double spd = hydro.CurrentSpeedMps.Mps().ToDisplayDouble();
                        double vx = spd > 0.0 ? hydro.FlowDirX.ToDisplayDouble() * spd : 0.0;
                        double vz = spd > 0.0 ? hydro.FlowDirZ.ToDisplayDouble() * spd : 0.0;
                        _depthMeters[idx] = h;
                        _qxM2PerSec[idx] = h * vx;
                        _qzM2PerSec[idx] = h * vz;
                        _froude[idx] = spd > 0.0 ? hydro.FroudeNumber.Number().ToDisplayDouble() : 0.0;
                        double slope = hydro.SlopeFrac.RiseOverRun().ToDisplayDouble();
                        // Stash macro reach slope temporarily in _cellManningN2G (negative sentinel) so the
                        // post-pass below can combine it with the exact 2D water-surface gradient -grad(bed + h)
                        // along the flow vector without allocating any scratch array.
                        _cellManningN2G[idx] = (spd > 0.05 && slope > 1e-5) ? -slope : 0.0;
                        wetCount++;
                        if (lx < minX) minX = lx;
                        if (lx > maxX) maxX = lx;

                        double wave = spd + Math.Sqrt(GravityMps2 * h);
                        if (wave > maxWave) maxWave = wave;
                    }
                    else
                    {
                        _depthMeters[idx] = 0.0;
                        _qxM2PerSec[idx] = 0.0;
                        _qzM2PerSec[idx] = 0.0;
                        _froude[idx] = 0.0;
                        _cellManningN2G[idx] = 0.0;
                    }
                    _turbulence[idx] = 0.0;
                    _isJumpCell[idx] = false;
                    if (_sedimentDepthMeters != null)
                        _sedimentDepthMeters[idx] = 0.0;
                }
                _rowMinX[lz] = minX;
                _rowMaxX[lz] = maxX;
            }

            // Bridge 45-degree diagonal creek pinches (wet-dry / dry-wet 2x2 checkerboards) on narrow
            // steep channels so 4-connected orthogonal SWE fluxes maintain continuous wet flow without
            // artificial dry checkering across 2 m D8 diagonal bends.
            if (wetCount > 0)
            {
                for (int lz = 0; lz < n - 1; lz++)
                {
                    int row0 = lz * n;
                    int row1 = (lz + 1) * n;
                    for (int lx = 0; lx < n - 1; lx++)
                    {
                        int i00 = row0 + lx;
                        int i10 = i00 + 1;
                        int i01 = row1 + lx;
                        int i11 = i01 + 1;

                        bool w00 = _depthMeters[i00] > 0.005;
                        bool w10 = _depthMeters[i10] > 0.005;
                        bool w01 = _depthMeters[i01] > 0.005;
                        bool w11 = _depthMeters[i11] > 0.005;

                        int aIdx, bIdx, cIdx, dIdx;
                        int cX, cZ, dX, dZ;
                        if (w00 && w11 && !w10 && !w01)
                        {
                            aIdx = i00; bIdx = i11;
                            cIdx = i10; cX = lx + 1; cZ = lz;
                            dIdx = i01; dX = lx; dZ = lz + 1;
                        }
                        else if (w10 && w01 && !w00 && !w11)
                        {
                            aIdx = i10; bIdx = i01;
                            cIdx = i00; cX = lx; cZ = lz;
                            dIdx = i11; dX = lx + 1; dZ = lz + 1;
                        }
                        else
                        {
                            continue;
                        }

                        double wseA = _bedMeters[aIdx] + _depthMeters[aIdx];
                        double wseB = _bedMeters[bIdx] + _depthMeters[bIdx];
                        if (Math.Abs(wseA - wseB) > 0.85)
                            continue;

                        bool pickC = _bedMeters[cIdx] <= _bedMeters[dIdx];
                        int brIdx = pickC ? cIdx : dIdx;
                        int brX = pickC ? cX : dX;
                        int brZ = pickC ? cZ : dZ;

                        double targetBed = 0.5 * (_bedMeters[aIdx] + _bedMeters[bIdx]);
                        double targetWse = 0.5 * (wseA + wseB);
                        double newBed = Math.Min(_bedMeters[brIdx], targetBed);
                        double newH = Math.Max(0.015, targetWse - newBed);
                        double vx = 0.5 * (_qxM2PerSec[aIdx] / _depthMeters[aIdx] + _qxM2PerSec[bIdx] / _depthMeters[bIdx]);
                        double vz = 0.5 * (_qzM2PerSec[aIdx] / _depthMeters[aIdx] + _qzM2PerSec[bIdx] / _depthMeters[bIdx]);
                        double spd = Math.Sqrt(vx * vx + vz * vz);

                        _bedMeters[brIdx] = newBed;
                        _baseBedMeters[brIdx] = Math.Min(_baseBedMeters[brIdx], newBed);
                        _depthMeters[brIdx] = newH;
                        _qxM2PerSec[brIdx] = newH * vx;
                        _qzM2PerSec[brIdx] = newH * vz;
                        _froude[brIdx] = spd > 0.0 ? spd / Math.Sqrt(GravityMps2 * newH) : 0.0;
                        double sA = -_cellManningN2G[aIdx];
                        double sB = -_cellManningN2G[bIdx];
                        double avgSlope = sA > 0.0 && sB > 0.0 ? 0.5 * (sA + sB) : Math.Max(sA, sB);
                        _cellManningN2G[brIdx] = (spd > 0.05 && avgSlope > 1e-5) ? -avgSlope : 0.0;
                        wetCount++;
                        if (brX < _rowMinX[brZ]) _rowMinX[brZ] = brX;
                        if (brX > _rowMaxX[brZ]) _rowMaxX[brZ] = brX;
                        double wave = spd + Math.Sqrt(GravityMps2 * newH);
                        if (wave > maxWave) maxWave = wave;
                    }
                }
            }

            // Compute exact 2D uniform-flow equilibrium roughness n_2D = h^(2/3) * sqrt(S_eff) / v
            // using the actual discrete 2D water-surface slope -grad(bed + h) . u_hat along the channel
            // (bounded around the watershed reach slope) so StepInterior's pressure+bed-slope force
            // matches the authoritative watershed velocity & stage on both riffles and flat reaches.
            if (wetCount > 0)
            {
                for (int lz = 0; lz < n; lz++)
                {
                    int minX = _rowMinX[lz];
                    int maxX = _rowMaxX[lz];
                    if (minX > maxX) continue;
                    int row = lz * n;
                    for (int lx = minX; lx <= maxX; lx++)
                    {
                        int idx = row + lx;
                        double macroSlope = -_cellManningN2G[idx];
                        if (macroSlope <= 0.0) continue;

                        double h = _depthMeters[idx];
                        double vx = _qxM2PerSec[idx] / h;
                        double vz = _qzM2PerSec[idx] / h;
                        double spd = Math.Sqrt(vx * vx + vz * vz);
                        if (spd <= 0.05)
                        {
                            _cellManningN2G[idx] = 0.0;
                            continue;
                        }

                        double ux = vx / spd;
                        double uz = vz / spd;
                        double etaC = _bedMeters[idx] + h;

                        // Sample reach-scale water-surface gradient over a +/-4 cell (4.0 m) stencil
                        // (falling back to narrower wet neighbors near shore/edges) to filter 2 m grid
                        // triangle stair-stepping and recover the true physical channel energy slope.
                        int lxL = lx;
                        for (int step = 4; step >= 1; step--)
                        {
                            if (lx >= step && _depthMeters[idx - step] > 0.005) { lxL = lx - step; break; }
                        }
                        int lxR = lx;
                        for (int step = 4; step >= 1; step--)
                        {
                            if (lx + step < n && _depthMeters[idx + step] > 0.005) { lxR = lx + step; break; }
                        }
                        double dEtaDx = lxR > lxL
                            ? ((_bedMeters[row + lxR] + _depthMeters[row + lxR]) - (_bedMeters[row + lxL] + _depthMeters[row + lxL]))
                              / ((lxR - lxL) * CellSizeD)
                            : 0.0;

                        int lzT = lz;
                        for (int step = 4; step >= 1; step--)
                        {
                            if (lz >= step && _depthMeters[(lz - step) * n + lx] > 0.005) { lzT = lz - step; break; }
                        }
                        int lzB = lz;
                        for (int step = 4; step >= 1; step--)
                        {
                            if (lz + step < n && _depthMeters[(lz + step) * n + lx] > 0.005) { lzB = lz + step; break; }
                        }
                        double dEtaDz = lzB > lzT
                            ? ((_bedMeters[lzB * n + lx] + _depthMeters[lzB * n + lx]) - (_bedMeters[lzT * n + lx] + _depthMeters[lzT * n + lx]))
                              / ((lzB - lzT) * CellSizeD)
                            : 0.0;

                        double wseSlope = -(dEtaDx * ux + dEtaDz * uz);
                        double stepWseSlope = wseSlope;
                        bool isFlatReachCascadeDrop = false;
                        if (macroSlope <= 0.005)
                        {
                            double dEtaDx1 = 0.0;
                            int x1L = (lx > 0 && _depthMeters[idx - 1] > 0.005) ? lx - 1 : lx;
                            int x1R = (lx + 1 < n && _depthMeters[idx + 1] > 0.005) ? lx + 1 : lx;
                            if (x1R > x1L)
                                dEtaDx1 = ((_bedMeters[row + x1R] + _depthMeters[row + x1R]) - (_bedMeters[row + x1L] + _depthMeters[row + x1L]))
                                    / ((x1R - x1L) * CellSizeD);

                            double dEtaDz1 = 0.0;
                            int z1T = (lz > 0 && _depthMeters[(lz - 1) * n + lx] > 0.005) ? lz - 1 : lz;
                            int z1B = (lz + 1 < n && _depthMeters[(lz + 1) * n + lx] > 0.005) ? lz + 1 : lz;
                            if (z1B > z1T)
                                dEtaDz1 = ((_bedMeters[z1B * n + lx] + _depthMeters[z1B * n + lx]) - (_bedMeters[z1T * n + lx] + _depthMeters[z1T * n + lx]))
                                    / ((z1B - z1T) * CellSizeD);

                            double localWseSlope = -(dEtaDx1 * ux + dEtaDz1 * uz);
                            if (localWseSlope > 0.04)
                            {
                                stepWseSlope = Math.Max(wseSlope, localWseSlope);
                                isFlatReachCascadeDrop = true;
                            }
                        }

                        double effSlope;
                        if (stepWseSlope > macroSlope)
                        {
                            // Match exact local 2D step-pool / riffle energy slope (up to 25% on continuous mountain
                            // channels, up to 65% on >20% steep rocky canyon cascades) so sharp drops dissipate head
                            // in-place (Jarrett 1984 boulder roughness) instead of launching backwater surge waves.
                            double maxStepSlope = macroSlope > 0.20 ? 0.65 : 0.25;
                            effSlope = Math.Min(stepWseSlope, maxStepSlope);
                        }
                        else if (macroSlope <= 0.025)
                        {
                            // On flat alluvial reaches where macroSlope exceeds the local 2D WSE gradient,
                            // scale seeded momentum by sqrt(S_2D / S_macro) (floored at 0.4 m/km alluvial slope)
                            // so initial velocity matches the true 2D water-surface gradient without stagnating.
                            effSlope = Math.Max(4.0e-4, wseSlope);
                            double velScale = Math.Sqrt(effSlope / macroSlope);
                            _qxM2PerSec[idx] *= velScale;
                            _qzM2PerSec[idx] *= velScale;
                            spd *= velScale;
                        }
                        else
                        {
                            effSlope = macroSlope;
                        }

                        // Jarrett (1984) / Bathurst (1985) high-gradient step-pool boulder roughness reaches
                        // n ~ 0.30–0.75 on sharp cascade drops entering flat pools and on > 20% steep rocky canyon
                        // cascades, while continuous mountain channels stay within standard cobble-boulder n <= 0.30.
                        double maxManningN = isFlatReachCascadeDrop ? 0.75 : (macroSlope > 0.20 ? 0.65 : 0.30);
                        double nCell = Math.Clamp(Math.Pow(h, 2.0 / 3.0) * Math.Sqrt(effSlope) / Math.Max(0.05, spd), 0.022, maxManningN);
                        _cellManningN2G[idx] = GravityMps2 * nCell * nCell;
                    }
                }
            }

            InvalidateBoundaryStrips();
            _maxAbsBedDeltaMeters = maxAbsDelta;
            WetCellCount = wetCount;
            MaxWaveSpeedMps = (float)maxWave;
            LastSeededWaterStageRevision = terrain.Unified2mHydrologyRevision;
            LastSeededFlowScale = terrain.SampleAuthoritativeFlowScaleFrac(
                Meter.Create(_originXD + BlockSpanD * 0.5),
                Meter.Create(_originZD + BlockSpanD * 0.5));
            _padBedInteriorDirty = true;
            IncrementVersion();
        }

        public void AddWaterInCircle(
            Fraction centerXMeters,
            Fraction centerZMeters,
            Fraction radiusSqMeters,
            Fraction depthMeters,
            Fraction halfCellMeters)
            => AddWaterInCircle(
                centerXMeters.ToDisplayDouble(),
                centerZMeters.ToDisplayDouble(),
                radiusSqMeters.ToDisplayDouble(),
                depthMeters.ToDisplayDouble(),
                halfCellMeters.ToDisplayDouble());

        private void AddWaterInCircle(double cx, double cz, double rSq, double depth, double half)
        {
            const int n = BlockCells;
            lock (_sampleLock)
            {
                for (int lz = 0; lz < n; lz++)
                {
                    double wz = _originZD + lz * CellSizeD + half;
                    double dz = wz - cz;
                    double dzSq = dz * dz;
                    if (dzSq > rSq) continue;
                    int row = lz * n;
                    for (int lx = 0; lx < n; lx++)
                    {
                        double wx = _originXD + lx * CellSizeD + half;
                        double dx = wx - cx;
                        if (dx * dx + dzSq <= rSq)
                        {
                            int idx = row + lx;
                            _depthMeters[idx] += depth;
                            if (lx < _rowMinX[lz]) _rowMinX[lz] = lx;
                            if (lx > _rowMaxX[lz]) _rowMaxX[lz] = lx;
                        }
                    }
                }
                RecomputeHydroSummary();
            }
            IncrementVersion();
        }

        public void FillToSurfaceElevation(
            Fraction minXMeters,
            Fraction minZMeters,
            Fraction maxXMeters,
            Fraction maxZMeters,
            Fraction surfaceElevMeters)
            => FillToSurfaceElevation(
                minXMeters.ToDisplayDouble(),
                minZMeters.ToDisplayDouble(),
                maxXMeters.ToDisplayDouble(),
                maxZMeters.ToDisplayDouble(),
                surfaceElevMeters.ToDisplayDouble());

        private void FillToSurfaceElevation(double minX, double minZ, double maxX, double maxZ, double surfY)
        {
            const int n = BlockCells;
            double half = CellSizeD * 0.5;
            lock (_sampleLock)
            {
                for (int lz = 0; lz < n; lz++)
                {
                    double wz = _originZD + lz * CellSizeD + half;
                    int row = lz * n;
                    for (int lx = 0; lx < n; lx++)
                    {
                        double wx = _originXD + lx * CellSizeD + half;
                        int idx = row + lx;
                        if (wx >= minX && wx <= maxX && wz >= minZ && wz <= maxZ)
                        {
                            double d = surfY - _bedMeters[idx];
                            if (d > 0.0)
                            {
                                _depthMeters[idx] = d;
                                _qxM2PerSec[idx] = 0.0;
                                _qzM2PerSec[idx] = 0.0;
                                if (lx < _rowMinX[lz]) _rowMinX[lz] = lx;
                                if (lx > _rowMaxX[lz]) _rowMaxX[lz] = lx;
                            }
                        }
                    }
                }
                RecomputeHydroSummary();
            }
            IncrementVersion();
        }

        private void RecomputeHydroSummary()
        {
            const int n = BlockCells;
            int wet = 0;
            bool anyFilm = false;
            double maxWave = 0.25;
            for (int i = 0; i < n * n; i++)
            {
                double h = _depthMeters[i];
                if (h <= 1e-12) continue;
                if (h > WakeDepthThresholdMeters)
                    wet++;
                else
                    anyFilm = true;

                DesingularizeVel(h, _qxM2PerSec[i], _qzM2PerSec[i], out double vx, out double vz);
                double spd = Math.Sqrt(vx * vx + vz * vz);
                double wave = spd + Math.Sqrt(GravityMps2 * h);
                if (wave > maxWave) maxWave = wave;
            }
            WetCellCount = wet;
            _hasThinSurfaceFilm = anyFilm;
            MaxWaveSpeedMps = (float)maxWave;
        }

        public void HasWetBoundaryEdges(out bool west, out bool east, out bool north, out bool south)
        {
            const int n = BlockCells;
            west = east = north = south = false;
            for (int iz = 0; iz < n; iz++)
            {
                int row = iz * n;
                if (!west && _depthMeters[row] > DryEpsMeters) west = true;
                if (!east && _depthMeters[row + (n - 1)] > DryEpsMeters) east = true;
                if (west && east) break;
            }
            int lastRow = (n - 1) * n;
            for (int ix = 0; ix < n; ix++)
            {
                if (!north && _depthMeters[ix] > DryEpsMeters) north = true;
                if (!south && _depthMeters[lastRow + ix] > DryEpsMeters) south = true;
                if (north && south) break;
            }
        }

        public bool HasWetWestEdge()
        {
            const int n = BlockCells;
            for (int iz = 0; iz < n; iz++)
                if (_depthMeters[iz * n] > DryEpsMeters) return true;
            return false;
        }

        public bool HasWetEastEdge()
        {
            const int n = BlockCells;
            for (int iz = 0; iz < n; iz++)
                if (_depthMeters[iz * n + (n - 1)] > DryEpsMeters) return true;
            return false;
        }

        public bool HasWetNorthEdge()
        {
            const int n = BlockCells;
            for (int ix = 0; ix < n; ix++)
                if (_depthMeters[ix] > DryEpsMeters) return true;
            return false;
        }

        public bool HasWetSouthEdge()
        {
            const int n = BlockCells;
            int lastRow = (n - 1) * n;
            for (int ix = 0; ix < n; ix++)
                if (_depthMeters[lastRow + ix] > DryEpsMeters) return true;
            return false;
        }

        public void ClearLogWeirs()
        {
            lock (_sampleLock)
            {
                Array.Fill(_faceXWeirMeters, NoWeirSentinel);
                Array.Fill(_faceXOpenFrac, 1.0);
                Array.Fill(_faceZWeirMeters, NoWeirSentinel);
                Array.Fill(_faceZOpenFrac, 1.0);
                IncrementVersion();
            }
        }

        public void RasterizeLog(in DynamicWaterLogObstacle log)
        {
            double sx = log.StartXMeters.Meters().ToDisplayDouble();
            double sz = log.StartZMeters.Meters().ToDisplayDouble();
            double ex = log.EndXMeters.Meters().ToDisplayDouble();
            double ez = log.EndZMeters.Meters().ToDisplayDouble();
            double r = log.RadiusMeters.Meters().ToDisplayDouble();
            double gap = log.UnderGapFrac.ToDisplayDouble();
            double crestTopY = log.CenterYMeters.Meters().ToDisplayDouble() + r;
            double hitRadius = Math.Max(r, CellSizeD * 0.55);
            double pad = r + CellSizeD * 1.5;

            int lx0 = Math.Max(0, (int)Math.Floor((Math.Min(sx, ex) - pad - _originXD) / CellSizeD));
            int lx1 = Math.Min(BlockCells - 1, (int)Math.Floor((Math.Max(sx, ex) + pad - _originXD) / CellSizeD));
            int lz0 = Math.Max(0, (int)Math.Floor((Math.Min(sz, ez) - pad - _originZD) / CellSizeD));
            int lz1 = Math.Min(BlockCells - 1, (int)Math.Floor((Math.Max(sz, ez) + pad - _originZD) / CellSizeD));
            if (lx0 > lx1 || lz0 > lz1) return;

            double half = CellSizeD * 0.5;
            lock (_sampleLock)
            {
                bool changed = false;
                for (int lz = lz0; lz <= lz1; lz++)
                {
                    double wz = _originZD + lz * CellSizeD + half;
                    int row = lz * BlockCells;
                    for (int lx = lx0; lx <= lx1; lx++)
                    {
                        double wx = _originXD + lx * CellSizeD + half;
                        int idx = row + lx;

                        double dX = DistPointToSegment(sx, sz, ex, ez, wx - half, wz);
                        if (dX <= hitRadius)
                        {
                            if (crestTopY > _faceXWeirMeters[idx])
                                _faceXWeirMeters[idx] = crestTopY;
                            if (gap < _faceXOpenFrac[idx])
                                _faceXOpenFrac[idx] = gap;
                            changed = true;
                        }

                        double dZ = DistPointToSegment(sx, sz, ex, ez, wx, wz - half);
                        if (dZ <= hitRadius)
                        {
                            if (crestTopY > _faceZWeirMeters[idx])
                                _faceZWeirMeters[idx] = crestTopY;
                            if (gap < _faceZOpenFrac[idx])
                                _faceZOpenFrac[idx] = gap;
                            changed = true;
                        }
                    }
                }

                if (changed) IncrementVersion();
            }
        }

        public void RebuildBoulders(
            IReadOnlyList<DynamicWaterBoulderObstacle> boulders,
            IReadOnlyList<DynamicWaterBoulderObstacle>? geologyBoulders = null,
            bool preserveWaterSurface = false)
        {
            const int n = BlockCells;
            double half = CellSizeD * 0.5;

            lock (_sampleLock)
            {
                for (int i = 0; i < n * n; i++)
                    _boulderLiftMeters[i] = 0.0;

                AccumulateBoulderListLift(boulders, n, half);
                if (geologyBoulders != null && geologyBoulders.Count > 0)
                    AccumulateBoulderListLift(geologyBoulders, n, half);

                for (int i = 0; i < n * n; i++)
                {
                    double oldBed = _bedMeters[i];
                    double newBed = Math.Max(_minBedElevMeters, _baseBedMeters[i] + _bedDeltaMeters[i] + _boulderLiftMeters[i]);
                    _bedMeters[i] = newBed;
                    if (preserveWaterSurface && Math.Abs(newBed - oldBed) > 1e-9)
                    {
                        double oldH = _depthMeters[i];
                        if (oldH > DryEpsMeters)
                        {
                            double newH = Math.Max(0.0, (oldBed + oldH) - newBed);
                            if (newH > DryEpsMeters)
                            {
                                double ratio = newH / oldH;
                                _depthMeters[i] = newH;
                                _qxM2PerSec[i] *= ratio;
                                _qzM2PerSec[i] *= ratio;
                            }
                            else
                            {
                                _depthMeters[i] = 0.0;
                                _qxM2PerSec[i] = 0.0;
                                _qzM2PerSec[i] = 0.0;
                                _froude[i] = 0.0;
                            }
                        }
                    }
                }
                if (preserveWaterSurface)
                    RecomputeHydroSummary();
            }

            _padBedInteriorDirty = true;
            IncrementVersion();
        }

        private void AccumulateBoulderListLift(IReadOnlyList<DynamicWaterBoulderObstacle> boulders, int n, double half)
        {
            for (int bIdx = 0; bIdx < boulders.Count; bIdx++)
            {
                DynamicWaterBoulderObstacle b = boulders[bIdx];
                double cx = b.CenterXMeters.Meters().ToDisplayDouble();
                double cz = b.CenterZMeters.Meters().ToDisplayDouble();
                double r = b.RadiusMeters.Meters().ToDisplayDouble();
                double hMax = b.HeightMeters.Meters().ToDisplayDouble();
                if (cx + r < _originXD || cx - r > _originXD + BlockSpanD
                    || cz + r < _originZD || cz - r > _originZD + BlockSpanD)
                    continue;

                double rSq = r * r;
                int lx0 = Math.Max(0, (int)Math.Floor((cx - r - _originXD) / CellSizeD));
                int lx1 = Math.Min(n - 1, (int)Math.Floor((cx + r - _originXD) / CellSizeD));
                int lz0 = Math.Max(0, (int)Math.Floor((cz - r - _originZD) / CellSizeD));
                int lz1 = Math.Min(n - 1, (int)Math.Floor((cz + r - _originZD) / CellSizeD));

                for (int lz = lz0; lz <= lz1; lz++)
                {
                    double wz = _originZD + lz * CellSizeD + half;
                    double dz = wz - cz;
                    int row = lz * n;
                    for (int lx = lx0; lx <= lx1; lx++)
                    {
                        double wx = _originXD + lx * CellSizeD + half;
                        double dx = wx - cx;
                        double dSq = dx * dx + dz * dz;
                        if (dSq < rSq)
                        {
                            double u = 1.0 - dSq / rSq;
                            double lift = hMax * Math.Sqrt(u);
                            int idx = row + lx;
                            if (lift > _boulderLiftMeters[idx])
                                _boulderLiftMeters[idx] = lift;
                        }
                    }
                }
            }
        }

        public void CheckDryNeighborOverflow(
            bool checkWest,
            bool checkEast,
            bool checkNorth,
            bool checkSouth,
            TerrainField terrain,
            object persistedDeltasObj,
            out bool needWest,
            out bool needEast,
            out bool needNorth,
            out bool needSouth)
        {
            var persistedDeltas = (ConcurrentDictionary<(int Bx, int Bz), double[]>)persistedDeltasObj;
            const int n = BlockCells;
            needWest = needEast = needNorth = needSouth = false;

            if (checkWest)
            {
                double[] strip = GetOrBuildBoundaryStrip(ref _westBoundary, -1, 0, terrain, persistedDeltas);
                for (int iz = 0; iz < n; iz++)
                {
                    int c = iz * n;
                    int s = iz * 4;
                    double hIn = _depthMeters[c];
                    if (hIn > 0.002 && strip[s + 1] <= 0.002 && (_bedMeters[c] + hIn > strip[s] + 0.004))
                    {
                        needWest = true;
                        break;
                    }
                }
            }
            if (checkEast)
            {
                double[] strip = GetOrBuildBoundaryStrip(ref _eastBoundary, 1, 0, terrain, persistedDeltas);
                for (int iz = 0; iz < n; iz++)
                {
                    int c = iz * n + (n - 1);
                    int s = iz * 4;
                    double hIn = _depthMeters[c];
                    if (hIn > 0.002 && strip[s + 1] <= 0.002 && (_bedMeters[c] + hIn > strip[s] + 0.004))
                    {
                        needEast = true;
                        break;
                    }
                }
            }
            if (checkNorth)
            {
                double[] strip = GetOrBuildBoundaryStrip(ref _northBoundary, 0, -1, terrain, persistedDeltas);
                for (int ix = 0; ix < n; ix++)
                {
                    int c = ix;
                    int s = ix * 4;
                    double hIn = _depthMeters[c];
                    if (hIn > 0.002 && strip[s + 1] <= 0.002 && (_bedMeters[c] + hIn > strip[s] + 0.004))
                    {
                        needNorth = true;
                        break;
                    }
                }
            }
            if (checkSouth)
            {
                double[] strip = GetOrBuildBoundaryStrip(ref _southBoundary, 0, 1, terrain, persistedDeltas);
                for (int ix = 0; ix < n; ix++)
                {
                    int c = (n - 1) * n + ix;
                    int s = ix * 4;
                    double hIn = _depthMeters[c];
                    if (hIn > 0.002 && strip[s + 1] <= 0.002 && (_bedMeters[c] + hIn > strip[s] + 0.004))
                    {
                        needSouth = true;
                        break;
                    }
                }
            }
        }

        public void FillHalo(
            WaterBlock? west,
            WaterBlock? east,
            WaterBlock? north,
            WaterBlock? south,
            TerrainField terrain,
            object persistedDeltasObj,
            Fraction seasonalFlowScaleFrac)
        {
            _ = seasonalFlowScaleFrac;
            var persistedDeltas = (ConcurrentDictionary<(int Bx, int Bz), double[]>)persistedDeltasObj;
            const int n = BlockCells;
            const int pad = n + 2;

            // Only edge halos are copied serially; interior buffers copy in parallel inside StepInterior.

            // West halo (col 0).
            if (west != null)
            {
                for (int iz = 0; iz < n; iz++)
                {
                    int src = iz * n + (n - 1);
                    int dst = (iz + 1) * pad;
                    _padBed[dst] = west._bedMeters[src];
                    _padDepth[dst] = west._depthMeters[src];
                    _padQx[dst] = west._qxM2PerSec[src];
                    _padQz[dst] = west._qzM2PerSec[src];
                }
            }
            else
            {
                double[] strip = GetOrBuildBoundaryStrip(ref _westBoundary, -1, 0, terrain, persistedDeltas);
                for (int iz = 0; iz < n; iz++)
                {
                    FillOpenBoundaryHaloCell(
                        strip, iz * 4, iz * n, (iz + 1) * pad,
                        isXAxis: true, inwardSign: 1);
                }
            }

            // East halo (col n+1) + right boundary edge weir.
            if (east != null)
            {
                for (int iz = 0; iz < n; iz++)
                {
                    int src = iz * n;
                    int dst = (iz + 1) * pad + (n + 1);
                    _padBed[dst] = east._bedMeters[src];
                    _padDepth[dst] = east._depthMeters[src];
                    _padQx[dst] = east._qxM2PerSec[src];
                    _padQz[dst] = east._qzM2PerSec[src];
                    _haloRightWeirX[iz] = east._faceXWeirMeters[src];
                    _haloRightOpenX[iz] = east._faceXOpenFrac[src];
                }
            }
            else
            {
                double[] strip = GetOrBuildBoundaryStrip(ref _eastBoundary, 1, 0, terrain, persistedDeltas);
                for (int iz = 0; iz < n; iz++)
                {
                    _haloRightWeirX[iz] = NoWeirSentinel;
                    _haloRightOpenX[iz] = 1.0;
                    FillOpenBoundaryHaloCell(
                        strip, iz * 4, iz * n + (n - 1), (iz + 1) * pad + (n + 1),
                        isXAxis: true, inwardSign: -1);
                }
            }

            // North halo (row 0).
            bool northWet = false;
            if (north != null)
            {
                for (int ix = 0; ix < n; ix++)
                {
                    int src = (n - 1) * n + ix;
                    int dst = ix + 1;
                    double nh = north._depthMeters[src];
                    _padBed[dst] = north._bedMeters[src];
                    _padDepth[dst] = nh;
                    _padQx[dst] = north._qxM2PerSec[src];
                    _padQz[dst] = north._qzM2PerSec[src];
                    if (nh > DryEpsMeters) northWet = true;
                }
            }
            else
            {
                double[] strip = GetOrBuildBoundaryStrip(ref _northBoundary, 0, -1, terrain, persistedDeltas);
                for (int ix = 0; ix < n; ix++)
                {
                    if (FillOpenBoundaryHaloCell(
                            strip, ix * 4, ix, ix + 1,
                            isXAxis: false, inwardSign: 1))
                        northWet = true;
                }
            }
            _northHaloWet = northWet;

            // South halo (row n+1) + bottom boundary edge weir.
            bool southWet = false;
            if (south != null)
            {
                for (int ix = 0; ix < n; ix++)
                {
                    int src = ix;
                    int dst = (n + 1) * pad + ix + 1;
                    double sh = south._depthMeters[src];
                    _padBed[dst] = south._bedMeters[src];
                    _padDepth[dst] = sh;
                    _padQx[dst] = south._qxM2PerSec[src];
                    _padQz[dst] = south._qzM2PerSec[src];
                    _haloBottomWeirZ[ix] = south._faceZWeirMeters[src];
                    _haloBottomOpenZ[ix] = south._faceZOpenFrac[src];
                    if (sh > DryEpsMeters) southWet = true;
                }
            }
            else
            {
                double[] strip = GetOrBuildBoundaryStrip(ref _southBoundary, 0, 1, terrain, persistedDeltas);
                for (int ix = 0; ix < n; ix++)
                {
                    _haloBottomWeirZ[ix] = NoWeirSentinel;
                    _haloBottomOpenZ[ix] = 1.0;
                    if (FillOpenBoundaryHaloCell(
                            strip, ix * 4, (n - 1) * n + ix, (n + 1) * pad + ix + 1,
                            isXAxis: false, inwardSign: -1))
                        southWet = true;
                }
            }
            _southHaloWet = southWet;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool FillOpenBoundaryHaloCell(
            double[] strip,
            int stripIdx,
            int src,
            int dst,
            bool isXAxis,
            int inwardSign)
        {
            double bOut = strip[stripIdx], hOut = strip[stripIdx + 1], vxOut = strip[stripIdx + 2], vzOut = strip[stripIdx + 3];
            double spdOut = Math.Sqrt(vxOut * vxOut + vzOut * vzOut);
            double bIn = _bedMeters[src], hIn = _depthMeters[src], qxIn = _qxM2PerSec[src], qzIn = _qzM2PerSec[src];
            bool isPerchedOverDryInterior = hIn <= 0.005 && (bOut + hOut) > bIn + 0.20;
            bool isQuiescentLake = spdOut < 0.05 && hOut > 0.05 && !isPerchedOverDryInterior;

            if (hOut > 0.002)
            {
                double inwardVel = isXAxis
                    ? (inwardSign > 0 ? vxOut : -vxOut)
                    : (inwardSign > 0 ? vzOut : -vzOut);
                if (inwardVel > 0.02 || isQuiescentLake)
                {
                    _padBed[dst] = bOut;
                    _padDepth[dst] = hOut;
                    // Toro (2001) §5.4 characteristics-consistent subcritical open-channel inflow BC:
                    // For Fr_out < 0.95 with wet interior, compute inward normal velocity from the outgoing
                    // Riemann invariant u_in + 2*(sqrt(g*h_out) - sqrt(g*h_in)) (clamped to [0, inwardVel])
                    // so subcritical inflows track WSE_watershed cleanly without over-constraining stage+velocity
                    // and piling up hydraulic backwater waves over dry banks on flat reaches.
                    double frOutSq = spdOut * spdOut / (GravityMps2 * hOut);
                    if (!isQuiescentLake && hIn > 0.01 && frOutSq < 0.9025 && inwardVel > 0.02)
                    {
                        double uInNormal = isXAxis
                            ? (inwardSign > 0 ? qxIn / hIn : -qxIn / hIn)
                            : (inwardSign > 0 ? qzIn / hIn : -qzIn / hIn);
                        double etaDiff = (bOut + hOut) - (bIn + hIn);
                        double hRefOut = Math.Max(0.002, hIn + etaDiff);
                        double uChar = uInNormal + 2.0 * (Math.Sqrt(GravityMps2 * hRefOut) - Math.Sqrt(GravityMps2 * hIn));
                        double uNormal = Math.Clamp(uChar, 0.0, inwardVel);
                        double scale = uNormal / inwardVel;
                        _padQx[dst] = hOut * vxOut * scale;
                        _padQz[dst] = hOut * vzOut * scale;
                    }
                    else
                    {
                        _padQx[dst] = hOut * vxOut;
                        _padQz[dst] = hOut * vzOut;
                    }
                    return true;
                }

                // Characteristics-consistent open-channel outflow BC:
                // Subcritical outflow (Fr < 0.95) receives downstream watershed tailwater stage
                // (bOut, hOut) while transmitting outward momentum so active blocks neither pile up
                // nor artificially draw down at open exits. Supercritical outflow (Fr >= 0.95)
                // extrapolates interior depth & momentum (pure Neumann).
                double frInSq = hIn > 0.004
                    ? (qxIn * qxIn + qzIn * qzIn) / (GravityMps2 * hIn * hIn * hIn)
                    : 0.0;
                if (frInSq < 0.9025)
                {
                    _padBed[dst] = bOut;
                    _padDepth[dst] = hOut;
                }
                else
                {
                    _padBed[dst] = bIn;
                    _padDepth[dst] = hIn;
                }
                if (isXAxis)
                {
                    _padQx[dst] = inwardSign > 0 ? Math.Min(0.0, qxIn) : Math.Max(0.0, qxIn);
                    _padQz[dst] = qzIn;
                }
                else
                {
                    _padQx[dst] = qxIn;
                    _padQz[dst] = inwardSign > 0 ? Math.Min(0.0, qzIn) : Math.Max(0.0, qzIn);
                }
                return _padDepth[dst] > DryEpsMeters;
            }

            if (hIn > 0.002 && (bIn + hIn > bOut + 0.004))
            {
                _padBed[dst] = Math.Min(bIn, bOut);
                _padDepth[dst] = hIn;
                if (isXAxis)
                {
                    _padQx[dst] = inwardSign > 0 ? Math.Min(0.0, qxIn) : Math.Max(0.0, qxIn);
                    _padQz[dst] = qzIn;
                }
                else
                {
                    _padQx[dst] = qxIn;
                    _padQz[dst] = inwardSign > 0 ? Math.Min(0.0, qzIn) : Math.Max(0.0, qzIn);
                }
                return true;
            }

            _padBed[dst] = bOut;
            _padDepth[dst] = 0.0;
            _padQx[dst] = 0.0;
            _padQz[dst] = 0.0;
            return false;
        }

        public void StepInterior(Fraction dt, Fraction dtOverDx, Fraction invDx, Fraction manningN2G)
            => StepInterior(dt.ToDisplayDouble(), dtOverDx.ToDisplayDouble(), invDx.ToDisplayDouble(), manningN2G.ToDisplayDouble());

        private void StepInterior(double dt, double dtOverDx, double invDx, double manningN2G)
        {
            const int n = BlockCells;
            const int pad = n + 2;
            const int fxStride = n + 1;

            // Determine active column spans [minX..maxX] per row (wet cells ± 1 neighbor + wet halos).
            for (int iz = 0; iz < n; iz++)
            {
                int minX = _rowMinX[iz];
                int maxX = _rowMaxX[iz];
                if (iz > 0 && _rowMinX[iz - 1] <= _rowMaxX[iz - 1])
                {
                    if (_rowMinX[iz - 1] < minX) minX = _rowMinX[iz - 1];
                    if (_rowMaxX[iz - 1] > maxX) maxX = _rowMaxX[iz - 1];
                }
                if (iz < n - 1 && _rowMinX[iz + 1] <= _rowMaxX[iz + 1])
                {
                    if (_rowMinX[iz + 1] < minX) minX = _rowMinX[iz + 1];
                    if (_rowMaxX[iz + 1] > maxX) maxX = _rowMaxX[iz + 1];
                }
                if (minX <= maxX)
                {
                    minX = Math.Max(0, minX - 1);
                    maxX = Math.Min(n - 1, maxX + 1);
                }
                if ((iz == 0 && _northHaloWet) || (iz == n - 1 && _southHaloWet))
                {
                    minX = 0;
                    maxX = n - 1;
                }
                if (_padDepth[(iz + 1) * pad] > DryEpsMeters)
                {
                    minX = 0;
                    if (maxX < 1) maxX = 1;
                }
                if (_padDepth[(iz + 1) * pad + (n + 1)] > DryEpsMeters)
                {
                    maxX = n - 1;
                    if (minX > n - 2) minX = n - 2;
                }
                _activeMinX[iz] = minX;
                _activeMaxX[iz] = maxX;
            }

            // Copy interior state into padded buffers in parallel across blocks.
            if (_padBedInteriorDirty)
            {
                for (int iz = 0; iz < n; iz++)
                    Array.Copy(_bedMeters, iz * n, _padBed, (iz + 1) * pad + 1, n);
                _padBedInteriorDirty = false;
            }
            for (int iz = 0; iz < n; iz++)
            {
                int dstRow = (iz + 1) * pad + 1;
                if (_rowMinX[iz] <= _rowMaxX[iz])
                {
                    int srcRow = iz * n;
                    Array.Copy(_depthMeters, srcRow, _padDepth, dstRow, n);
                    Array.Copy(_qxM2PerSec, srcRow, _padQx, dstRow, n);
                    Array.Copy(_qzM2PerSec, srcRow, _padQz, dstRow, n);
                }
                else if (_activeMinX[iz] <= _activeMaxX[iz])
                {
                    Array.Clear(_padDepth, dstRow, n);
                    Array.Clear(_padQx, dstRow, n);
                    Array.Clear(_padQz, dstRow, n);
                }
            }

            // X-faces
            for (int iz = 0; iz < n; iz++)
            {
                int x0 = _activeMinX[iz];
                int x1 = _activeMaxX[iz];
                if (x0 > x1) continue;
                int pRow = (iz + 1) * pad;
                int fRow = iz * fxStride;
                int fxEnd = x1 + 1;
                for (int ix = x0; ix <= fxEnd; ix++)
                {
                    int idxL = pRow + ix;
                    int idxR = pRow + ix + 1;
                    int fIdx = fRow + ix;

                    double hL = _padDepth[idxL];
                    double hR = _padDepth[idxR];
                    if (hL <= DryEpsMeters && hR <= DryEpsMeters)
                    {
                        _fxH[fIdx] = _fxQx[fIdx] = _fxQz[fIdx] = _sxLeft[fIdx] = _sxRight[fIdx] = 0.0;
                        continue;
                    }

                    double weir = ix < n ? _faceXWeirMeters[iz * n + ix] : _haloRightWeirX[iz];
                    double openFrac = ix < n ? _faceXOpenFrac[iz * n + ix] : _haloRightOpenX[iz];

                    ComputeFaceFlux(
                        _padBed[idxL], hL, _padQx[idxL], _padQz[idxL],
                        _padBed[idxR], hR, _padQx[idxR], _padQz[idxR],
                        weir, openFrac,
                        out _fxH[fIdx], out _fxQx[fIdx], out _fxQz[fIdx],
                        out _sxLeft[fIdx], out _sxRight[fIdx]);
                }
            }

            // Z-faces
            for (int iz = 0; iz <= n; iz++)
            {
                int x0 = n, x1 = -1;
                if (iz > 0 && _activeMinX[iz - 1] <= _activeMaxX[iz - 1])
                {
                    x0 = _activeMinX[iz - 1];
                    x1 = _activeMaxX[iz - 1];
                }
                if (iz < n && _activeMinX[iz] <= _activeMaxX[iz])
                {
                    if (_activeMinX[iz] < x0) x0 = _activeMinX[iz];
                    if (_activeMaxX[iz] > x1) x1 = _activeMaxX[iz];
                }
                if (x0 > x1) continue;

                int pRowL = iz * pad;
                int pRowR = (iz + 1) * pad;
                int fRow = iz * n;
                for (int ix = x0; ix <= x1; ix++)
                {
                    int idxL = pRowL + ix + 1;
                    int idxR = pRowR + ix + 1;
                    int fIdx = fRow + ix;

                    double hL = _padDepth[idxL];
                    double hR = _padDepth[idxR];
                    if (hL <= DryEpsMeters && hR <= DryEpsMeters)
                    {
                        _fzH[fIdx] = _fzQx[fIdx] = _fzQz[fIdx] = _szLeft[fIdx] = _szRight[fIdx] = 0.0;
                        continue;
                    }

                    double weir = iz < n ? _faceZWeirMeters[iz * n + ix] : _haloBottomWeirZ[ix];
                    double openFrac = iz < n ? _faceZOpenFrac[iz * n + ix] : _haloBottomOpenZ[ix];

                    ComputeFaceFlux(
                        _padBed[idxL], hL, _padQz[idxL], _padQx[idxL],
                        _padBed[idxR], hR, _padQz[idxR], _padQx[idxR],
                        weir, openFrac,
                        out _fzH[fIdx], out _fzQz[fIdx], out _fzQx[fIdx],
                        out _szLeft[fIdx], out _szRight[fIdx]);
                }
            }

            // Conservative cell update + semi-implicit Manning bed friction.
            double maxWave = 0.25;
            double maxDeltaH = 0.0;
            double wakeRateThreshold = SleepDeltaThresholdMeters * 5.0;
            double invDt = dt > 1e-6 ? 1.0 / dt : 0.0;
            int wetCount = 0;
            int turbCount = 0;
            bool hasFilm = false;
            bool touchW = false, touchE = false, touchN = false, touchS = false;
            bool anyIceCleared = false;
            double[]? iceArr = _iceThicknessMeters;

            for (int iz = 0; iz < n; iz++)
            {
                int cRow = iz * n;
                int x0 = _activeMinX[iz];
                int x1 = _activeMaxX[iz];
                if (x0 > x1)
                {
                    Array.Clear(_nextDepth, cRow, n);
                    Array.Clear(_nextQx, cRow, n);
                    Array.Clear(_nextQz, cRow, n);
                    Array.Clear(_nextFroude, cRow, n);
                    _newRowMinX[iz] = n;
                    _newRowMaxX[iz] = -1;
                    continue;
                }

                if (x0 > 0)
                {
                    Array.Clear(_nextDepth, cRow, x0);
                    Array.Clear(_nextQx, cRow, x0);
                    Array.Clear(_nextQz, cRow, x0);
                    Array.Clear(_nextFroude, cRow, x0);
                }
                if (x1 < n - 1)
                {
                    int tailStart = cRow + x1 + 1;
                    int tailLen = n - 1 - x1;
                    Array.Clear(_nextDepth, tailStart, tailLen);
                    Array.Clear(_nextQx, tailStart, tailLen);
                    Array.Clear(_nextQz, tailStart, tailLen);
                    Array.Clear(_nextFroude, tailStart, tailLen);
                }

                int fxRow = iz * fxStride;
                int fzTopRow = iz * n;
                int fzBotRow = (iz + 1) * n;
                int newMinX = n, newMaxX = -1;

                for (int ix = x0; ix <= x1; ix++)
                {
                    int c = cRow + ix;
                    double hOld = _depthMeters[c];
                    double qxOld = _qxM2PerSec[c];
                    double qzOld = _qzM2PerSec[c];

                    int fxL = fxRow + ix;
                    int fxR = fxRow + ix + 1;
                    int fzT = fzTopRow + ix;
                    int fzB = fzBotRow + ix;

                    double hNew = hOld - dtOverDx * ((_fxH[fxR] - _fxH[fxL]) + (_fzH[fzB] - _fzH[fzT]));
                    if (hNew <= DryEpsMeters)
                    {
                        bool keepFilm = hNew > 1e-12;
                        _nextDepth[c] = keepFilm ? hNew : 0.0;
                        _nextQx[c] = 0.0;
                        _nextQz[c] = 0.0;
                        _nextFroude[c] = 0.0;
                        if (iceArr != null && iceArr[c] > 0.0)
                            anyIceCleared = true;
                        if (keepFilm)
                        {
                            hasFilm = true;
                            if (ix < newMinX) newMinX = ix;
                            if (ix > newMaxX) newMaxX = ix;
                        }
                        double dhDry = Math.Abs(hOld - (keepFilm ? hNew : 0.0));
                        if (dhDry > maxDeltaH) maxDeltaH = dhDry;
                        if (dhDry * invDt > wakeRateThreshold)
                        {
                            if (ix <= 1) touchW = true;
                            if (ix >= n - 2) touchE = true;
                            if (iz <= 1) touchN = true;
                            if (iz >= n - 2) touchS = true;
                        }
                        continue;
                    }

                    if (ix < newMinX) newMinX = ix;
                    if (ix > newMaxX) newMaxX = ix;

                    double qxStar = qxOld
                        - dtOverDx * ((_fxQx[fxR] - _fxQx[fxL]) + (_fzQx[fzB] - _fzQx[fzT]))
                        + dtOverDx * (_sxLeft[fxR] + _sxRight[fxL]);

                    double qzStar = qzOld
                        - dtOverDx * ((_fxQz[fxR] - _fxQz[fxL]) + (_fzQz[fzB] - _fzQz[fzT]))
                        + dtOverDx * (_szLeft[fzB] + _szRight[fzT]);

                    double qxNew = qxStar;
                    double qzNew = qzStar;
                    double qSq = qxStar * qxStar + qzStar * qzStar;
                    if (qSq > 1e-24)
                    {
                        double qMag = Math.Sqrt(qSq);
                        double hForDrag = hNew > 0.004 ? hNew : 0.004;
                        double h73 = hForDrag * hForDrag * Math.Cbrt(hForDrag);
                        double cellN2G = _cellManningN2G[c] > 0.0 ? _cellManningN2G[c] : manningN2G;
                        double dragDenom = 1.0 + dt * cellN2G * qMag / h73;
                        qxNew = qxStar / dragDenom;
                        qzNew = qzStar / dragDenom;
                    }

                    double spd = Math.Sqrt(qxNew * qxNew + qzNew * qzNew) / hNew;
                    if (spd > 12.0)
                    {
                        double sc = 12.0 / spd;
                        qxNew *= sc;
                        qzNew *= sc;
                        spd = 12.0;
                    }

                    _nextDepth[c] = hNew;
                    _nextQx[c] = qxNew;
                    _nextQz[c] = qzNew;

                    double cWave = Math.Sqrt(GravityMps2 * hNew);
                    double wave = spd + cWave;
                    if (wave > maxWave) maxWave = wave;

                    double dh = Math.Abs(hNew - hOld);
                    if (dh > maxDeltaH) maxDeltaH = dh;
                    if (hNew > WakeDepthThresholdMeters)
                        wetCount++;
                    else
                        hasFilm = true;

                    if (dh * invDt > wakeRateThreshold)
                    {
                        if (ix <= 1) touchW = true;
                        if (ix >= n - 2) touchE = true;
                        if (iz <= 1) touchN = true;
                        if (iz >= n - 2) touchS = true;
                    }

                    _nextFroude[c] = cWave > 1e-4 ? spd / cWave : 0.0;
                }
                _newRowMinX[iz] = newMinX;
                _newRowMaxX[iz] = newMaxX;
            }

            lock (_sampleLock)
            {
                (_depthMeters, _nextDepth) = (_nextDepth, _depthMeters);
                (_qxM2PerSec, _nextQx) = (_nextQx, _qxM2PerSec);
                (_qzM2PerSec, _nextQz) = (_nextQz, _qzM2PerSec);
                (_froude, _nextFroude) = (_nextFroude, _froude);
                if (anyIceCleared && _iceThicknessMeters != null)
                {
                    bool stillAnyIce = false;
                    for (int c = 0; c < _iceThicknessMeters.Length; c++)
                    {
                        if (_depthMeters[c] <= DryEpsMeters)
                            _iceThicknessMeters[c] = 0.0;
                        else if (_iceThicknessMeters[c] > 0.0)
                            stillAnyIce = true;
                    }
                    _hasAnyIce = stillAnyIce;
                }
            }
            (_rowMinX, _newRowMinX) = (_newRowMinX, _rowMinX);
            (_rowMaxX, _newRowMaxX) = (_newRowMaxX, _rowMaxX);

            // Second tiny pass: hydraulic jumps, submerged rock pour-overs, and steep turbulent rapids.
            Array.Clear(_nextTurbulence, 0, n);
            Array.Clear(_nextIsJumpCell, 0, n);
            Array.Clear(_nextTurbulence, (n - 1) * n, n);
            Array.Clear(_nextIsJumpCell, (n - 1) * n, n);
            for (int iz = 1; iz < n - 1; iz++)
            {
                int row = iz * n;
                int tx0 = Math.Max(1, _rowMinX[iz]);
                int tx1 = Math.Min(n - 2, _rowMaxX[iz]);
                if (tx0 > tx1)
                {
                    Array.Clear(_nextTurbulence, row, n);
                    Array.Clear(_nextIsJumpCell, row, n);
                    continue;
                }
                _nextTurbulence[row] = 0.0;
                _nextIsJumpCell[row] = false;
                _nextTurbulence[row + n - 1] = 0.0;
                _nextIsJumpCell[row + n - 1] = false;
                if (tx0 > 1)
                {
                    Array.Clear(_nextTurbulence, row + 1, tx0 - 1);
                    Array.Clear(_nextIsJumpCell, row + 1, tx0 - 1);
                }
                if (tx1 < n - 2)
                {
                    Array.Clear(_nextTurbulence, row + tx1 + 1, n - 1 - tx1);
                    Array.Clear(_nextIsJumpCell, row + tx1 + 1, n - 1 - tx1);
                }
                for (int ix = tx0; ix <= tx1; ix++)
                {
                    int c = row + ix;
                    double h = _depthMeters[c];
                    if (h < 0.012)
                    {
                        _nextTurbulence[c] = 0.0;
                        _nextIsJumpCell[c] = false;
                        continue;
                    }

                    double fr = _froude[c];
                    double invH = 1.0 / h;
                    double vx = _qxM2PerSec[c] * invH;
                    double vz = _qzM2PerSec[c] * invH;
                    double spd = Math.Sqrt(vx * vx + vz * vz);

                    double hR = _depthMeters[c + 1];
                    double hL = _depthMeters[c - 1];
                    double hB = _depthMeters[c + n];
                    double hT = _depthMeters[c - n];
                    double vxR = hR >= DesingEpsMeters ? _qxM2PerSec[c + 1] / hR : 0.0;
                    double vxL = hL >= DesingEpsMeters ? _qxM2PerSec[c - 1] / hL : 0.0;
                    double vzB = hB >= DesingEpsMeters ? _qzM2PerSec[c + n] / hB : 0.0;
                    double vzT = hT >= DesingEpsMeters ? _qzM2PerSec[c - n] / hT : 0.0;
                    double conv = -((vxR - vxL) + (vzB - vzT)) * (0.5 * invDx);

                    double wR = _bedMeters[c + 1] + _depthMeters[c + 1];
                    double wL = _bedMeters[c - 1] + _depthMeters[c - 1];
                    double wB = _bedMeters[c + n] + _depthMeters[c + n];
                    double wT = _bedMeters[c - n] + _depthMeters[c - n];
                    double gx = (wR - wL) * (0.5 * invDx);
                    double gz = (wB - wT) * (0.5 * invDx);
                    double surfSlope = Math.Sqrt(gx * gx + gz * gz);

                    double jumpTerm = SmoothStep(0.65, 3.2, conv) * SmoothStep(0.35, 1.1, spd);
                    double froudeTerm = SmoothStep(0.72, 1.45, fr);
                    double dropTerm = SmoothStep(0.14, 0.45, surfSlope) * SmoothStep(0.45, 1.3, spd);
                    double turb = Math.Clamp(Math.Max(jumpTerm, Math.Max(froudeTerm * 0.85, dropTerm * 0.92)), 0.0, 1.0);

                    _nextTurbulence[c] = turb;
                    _nextIsJumpCell[c] = jumpTerm > 0.35 || (dropTerm > 0.45 && fr > 0.85);
                    if (turb >= 0.18) turbCount++;
                }
            }

            lock (_sampleLock)
            {
                (_turbulence, _nextTurbulence) = (_nextTurbulence, _turbulence);
                (_isJumpCell, _nextIsJumpCell) = (_nextIsJumpCell, _isJumpCell);
            }

            MaxWaveSpeedMps = (float)maxWave;
            WetCellCount = wetCount;
            TurbulentCellCount = turbCount;
            _hasThinSurfaceFilm = hasFilm;
            TouchWest = touchW;
            TouchEast = touchE;
            TouchNorth = touchN;
            TouchSouth = touchS;

            double rate = dt > 1e-6 ? maxDeltaH / dt : 0.0;
            if (rate < SleepDeltaThresholdMeters * 10.0)
                _calmDurationSeconds += dt;
            else
                _calmDurationSeconds = 0.0;

            IncrementVersion();
        }

        public void EnsureWatershedInitialized(RockiesGeologyField? geology, RockiesWeatherModel? weather, TerrainField? terrain = null)
        {
            if (_hasWatershedData) return;

            lock (_watershedInitLock)
            {
                if (_hasWatershedData) return;

                const int n = BlockCells;
                const int count = n * n;
                const int padCount = (n + 2) * (n + 2);
                const int fxCount = n * (n + 1);
                const int fzCount = (n + 1) * n;

                _snowSweMeters = new double[count];
                _nextSnowSweMeters = new double[count];
                _iceThicknessMeters = new double[count];
                _nextIceThicknessMeters = new double[count];
                _disturbedMask = new byte[count];
                _soilThicknessMeters = new double[count];
                _initialSoilThicknessMeters = new double[count];
                _bedrockElevMeters = new double[count];
                _armorFrac = new double[count];
                _nextArmorFrac = new double[count];
                _baseGrainD50Meters = new double[count];
                _bedrockErodibilityFactor = new double[count];
                _fractureWeaknessFrac = new double[count];
                _subsurfaceWaterMeters = new double[count];
                _cumulativeInfiltrationMeters = new double[count];
                _sedimentDepthMeters = new double[count];
                _effectiveAslMeters = new double[count];

                _nextSubsurfaceWater = new double[count];
                _nextSedimentDepth = new double[count];
                _nextSoilThickness = new double[count];
                _padBedrock = new double[padCount];
                _padSoilThickness = new double[padCount];
                _padSubsurface = new double[padCount];
                _padSediment = new double[padCount];
                _padSlumpEligible = new double[padCount];
                _padNarrowWetChannel = new byte[padCount];
                _darcyFx = new double[fxCount];
                _darcyFz = new double[fzCount];
                _sedFx = new double[fxCount];
                _sedFz = new double[fzCount];
                _slumpFx = new double[fxCount];
                _slumpFz = new double[fzCount];

                // Sample equilibrated two-layer regolith/bedrock state on a 17 x 17 (1.0 m) grid when terrain is available
                // so steep scoured bedrock creeks initialize with h_reg ~ 0 and meadows keep graded till.
                const int gStride = 17;
                double[]? gSoil = null;
                double[]? gD50 = null;
                double[]? gErod = null;
                double[]? gFrac = null;

                if (terrain != null || geology != null)
                {
                    gSoil = new double[gStride * gStride];
                    gD50 = new double[gStride * gStride];
                    gErod = new double[gStride * gStride];
                    gFrac = new double[gStride * gStride];
                    for (int gz = 0; gz < gStride; gz++)
                    {
                        Meter wzM = Meter.Create(_originZD + gz);
                        int gRow = gz * gStride;
                        for (int gx = 0; gx < gStride; gx++)
                        {
                            Meter wxM = Meter.Create(_originXD + gx);
                            int gi = gRow + gx;
                            if (terrain != null)
                            {
                                terrain.LocalFluvialErosion.SampleGeologyState(
                                    wxM,
                                    wzM,
                                    out Meter regMeters,
                                    out _,
                                    out Meter d50Meters,
                                    out Fraction erodFrac,
                                    out Fraction fracWeakFrac);
                                gSoil[gi] = regMeters.Meters().ToDisplayDouble();
                                gD50[gi] = d50Meters.Meters().ToDisplayDouble();
                                gErod[gi] = erodFrac.ToDisplayDouble();
                                gFrac[gi] = fracWeakFrac.ToDisplayDouble();
                            }
                            else
                            {
                                RockiesGeologySample gs = geology!.SampleAt(wxM, wzM);
                                gSoil[gi] = gs.RegolithSoilThicknessMeters.Meters().ToDisplayDouble();
                                gD50[gi] = gs.BaseGrainD50Meters.Meters().ToDisplayDouble();
                                gErod[gi] = gs.BedrockErodibilityFactor.ToDisplayDouble();
                                gFrac[gi] = gs.FractureWeaknessFrac.ToDisplayDouble();
                            }
                        }
                    }
                }

                // 2-pass Manhattan distance from wet stream cells for initial bank subsurface saturation.
                var wetDist = new int[count];
                bool anyWet = WetCellCount > 0;
                if (anyWet)
                {
                    for (int lz = 0; lz < n; lz++)
                    {
                        int row = lz * n;
                        for (int lx = 0; lx < n; lx++)
                        {
                            int c = row + lx;
                            if (_depthMeters[c] > 0.002)
                            {
                                wetDist[c] = 0;
                            }
                            else
                            {
                                int d = 255;
                                if (lx > 0 && wetDist[c - 1] + 1 < d) d = wetDist[c - 1] + 1;
                                if (lz > 0 && wetDist[c - n] + 1 < d) d = wetDist[c - n] + 1;
                                wetDist[c] = d;
                            }
                        }
                    }
                    for (int lz = n - 1; lz >= 0; lz--)
                    {
                        int row = lz * n;
                        for (int lx = n - 1; lx >= 0; lx--)
                        {
                            int c = row + lx;
                            int d = wetDist[c];
                            if (lx < n - 1 && wetDist[c + 1] + 1 < d) d = wetDist[c + 1] + 1;
                            if (lz < n - 1 && wetDist[c + n] + 1 < d) d = wetDist[c + n] + 1;
                            wetDist[c] = d;
                        }
                    }
                }

                bool hasSub = false;
                bool hasUnarmored = false;
                double half = CellSizeD * 0.5;
                // Sample soil saturation per 2 m cell (8 x 8 per 16 m block) from terrain/2 m watershed.
                var satGrid2m = new double[8 * 8];
                if (terrain != null)
                {
                    for (int sz = 0; sz < 8; sz++)
                    {
                        Meter wz2 = Meter.Create(_originZD + sz * 2.0 + 1.0);
                        int sRow = sz * 8;
                        for (int sx = 0; sx < 8; sx++)
                        {
                            Meter wx2 = Meter.Create(_originXD + sx * 2.0 + 1.0);
                            satGrid2m[sRow + sx] = terrain.SampleSoilSaturationFrac(wx2, wz2).ToDisplayDouble();
                        }
                    }
                }
                else
                {
                    Array.Fill(satGrid2m, 0.35);
                }

                for (int lz = 0; lz < n; lz++)
                {
                    double tz = lz * CellSizeD + half;
                    int iz0 = Math.Min(15, (int)Math.Floor(tz));
                    double fz = tz - iz0;
                    int row = lz * n;
                    int sRow2m = (lz >> 3) * 8;
                    for (int lx = 0; lx < n; lx++)
                    {
                        int c = row + lx;
                        double soil = 1.0;
                        double d50 = DefaultBaseD50Meters;
                        double erod = 1.0;
                        double fracWeak = 0.0;
                        double effAsl = 3020.0;

                        if (gSoil != null && gD50 != null && gErod != null && gFrac != null)
                        {
                            double tx = lx * CellSizeD + half;
                            int ix0 = Math.Min(15, (int)Math.Floor(tx));
                            double fx = tx - ix0;

                            int i00 = iz0 * gStride + ix0;
                            int i10 = i00 + 1;
                            int i01 = i00 + gStride;
                            int i11 = i01 + 1;

                            soil = Bilerp(gSoil[i00], gSoil[i10], gSoil[i01], gSoil[i11], fx, fz);
                            d50 = Bilerp(gD50[i00], gD50[i10], gD50[i01], gD50[i11], fx, fz);
                            erod = Bilerp(gErod[i00], gErod[i10], gErod[i01], gErod[i11], fx, fz);
                            fracWeak = Bilerp(gFrac[i00], gFrac[i10], gFrac[i01], gFrac[i11], fx, fz);
                            if (geology != null)
                                effAsl = geology.SampleEffectiveAslMeters(Meter.Create(_baseBedMeters[c])).Meters().ToDisplayDouble();
                        }

                        _initialSoilThicknessMeters[c] = soil;
                        _baseGrainD50Meters[c] = d50;
                        _bedrockErodibilityFactor[c] = erod;
                        _fractureWeaknessFrac[c] = fracWeak;
                        _effectiveAslMeters[c] = effAsl;

                        double bedrock = _baseBedMeters[c] - soil;
                        double delta = _bedDeltaMeters[c];
                        if (Math.Abs(delta) > 1e-6)
                        {
                            _armorFrac[c] = 0.0;
                            _disturbedMask[c] = 1;
                            hasUnarmored = true;
                            if (delta < 0.0)
                            {
                                double dig = -delta;
                                double removeSoil = Math.Min(soil, dig);
                                soil -= removeSoil;
                                if (dig > removeSoil)
                                    bedrock -= (dig - removeSoil);
                            }
                            else
                            {
                                soil += delta;
                            }
                        }
                        else
                        {
                            _armorFrac[c] = _depthMeters[c] > 0.002 ? 0.82 : 0.15;
                        }

                        _bedrockElevMeters[c] = bedrock;
                        _soilThicknessMeters[c] = soil;

                        double cellSatBase = satGrid2m[sRow2m + (lx >> 3)];
                        double creekProx = anyWet ? (1.0 - SmoothStep(2.0, 16.0, wetDist[c])) : 0.0;
                        double sat = Math.Clamp(cellSatBase + 0.20 * creekProx, 0.15, 0.92);
                        double sub = soil > 0.01 ? SoilEffectivePorosityFrac * soil * sat : 0.0;
                        _subsurfaceWaterMeters[c] = sub;
                        _cumulativeInfiltrationMeters[c] = sub;
                        if (sub > 1e-8) hasSub = true;
                    }
                }

                _hasAnySubsurface = hasSub;
                _hasUnarmoredOrWetSoil = hasUnarmored || anyWet;

                if (weather != null)
                {
                    SeedSnowFromWeather(weather, terrain);
                    SeedIceFromWeather(weather);
                }

                _hasWatershedData = true;
            }
        }

        public void ReapplyWeatherMoistureAndSnow(RockiesWeatherModel weather, TerrainField? terrain = null)
        {
            if (_soilThicknessMeters != null && _subsurfaceWaterMeters != null && _cumulativeInfiltrationMeters != null && _effectiveAslMeters != null)
            {
                double minWetDist = double.PositiveInfinity;
                double[] wetDist = new double[BlockCells * BlockCells];
                const int n = BlockCells;
                for (int c = 0; c < n * n; c++)
                {
                    if (_depthMeters[c] > 0.002)
                    {
                        wetDist[c] = 0.0;
                        minWetDist = 0.0;
                    }
                    else
                    {
                        wetDist[c] = 32.0;
                    }
                }

                if (minWetDist == 0.0)
                {
                    for (int pass = 0; pass < 8; pass++)
                    {
                        for (int lz = 0; lz < n; lz++)
                        {
                            for (int lx = 0; lx < n; lx++)
                            {
                                int c = lz * n + lx;
                                double best = wetDist[c];
                                if (lx > 0) best = Math.Min(best, wetDist[c - 1] + CellSizeD);
                                if (lx < n - 1) best = Math.Min(best, wetDist[c + 1] + CellSizeD);
                                if (lz > 0) best = Math.Min(best, wetDist[c - n] + CellSizeD);
                                if (lz < n - 1) best = Math.Min(best, wetDist[c + n] + CellSizeD);
                                wetDist[c] = best;
                            }
                        }
                    }
                }

                bool hasSub = false;
                var satGrid2m = new double[8 * 8];
                if (terrain != null)
                {
                    for (int sz = 0; sz < 8; sz++)
                    {
                        Meter wz2 = Meter.Create(_originZD + sz * 2.0 + 1.0);
                        int sRow = sz * 8;
                        for (int sx = 0; sx < 8; sx++)
                        {
                            Meter wx2 = Meter.Create(_originXD + sx * 2.0 + 1.0);
                            satGrid2m[sRow + sx] = terrain.SampleSoilSaturationFrac(wx2, wz2).ToDisplayDouble();
                        }
                    }
                }
                else
                {
                    Array.Fill(satGrid2m, 0.35);
                }

                for (int lz = 0; lz < n; lz++)
                {
                    int row = lz * n;
                    int sRow2m = (lz >> 3) * 8;
                    for (int lx = 0; lx < n; lx++)
                    {
                        int c = row + lx;
                        double soil = _soilThicknessMeters[c];
                        double cellSatBase = satGrid2m[sRow2m + (lx >> 3)];
                        double creekProx = minWetDist == 0.0 ? (1.0 - SmoothStep(2.0, 16.0, wetDist[c])) : 0.0;
                        double sat = Math.Clamp(cellSatBase + 0.20 * creekProx, 0.15, 0.92);
                        double sub = soil > 0.01 ? SoilEffectivePorosityFrac * soil * sat : 0.0;
                        _subsurfaceWaterMeters[c] = sub;
                        _cumulativeInfiltrationMeters[c] = sub;
                        if (sub > 1e-8) hasSub = true;
                    }
                }
                _hasAnySubsurface = hasSub;
            }

            SeedSnowFromWeather(weather, terrain);
            SeedIceFromWeather(weather);
        }

        public void SeedSnowFromWeather(RockiesWeatherModel weather, TerrainField? terrain = null)
        {
            if (_snowSweMeters == null || _nextSnowSweMeters == null || _effectiveAslMeters == null)
                return;

            const int n = BlockCells;
            double blockDriftMult = 1.0;
            bool[]? hasWsSwe2m = null;
            double[]? wsSweMeters2m = null;
            double[]? wsSweScale2m = null;

            if (terrain != null)
            {
                Meter blockCenterX = Meter.Create(_originXD + BlockSpanD * 0.5);
                Meter blockCenterZ = Meter.Create(_originZD + BlockSpanD * 0.5);
                // Strict observer independence: compute topographic snow-drift shelter purely from
                // prevailing Colorado Rockies climatological winter WNW (285 deg) terrain geometry,
                // never from instantaneous wake-time wind gusts.
                Meter cElev = terrain.ElevationAt(blockCenterX, blockCenterZ);
                Meter upwindNear = terrain.ElevationAt(
                    blockCenterX - Meter.Create(38.6),
                    blockCenterZ - Meter.Create(10.4));
                Meter upwindFar = terrain.ElevationAt(
                    blockCenterX - Meter.Create(115.9),
                    blockCenterZ - Meter.Create(31.1));
                Meter downwindNear = terrain.ElevationAt(
                    blockCenterX + Meter.Create(38.6),
                    blockCenterZ + Meter.Create(10.4));
                double leeIndex = ((upwindNear - cElev) * Fraction.Of(0.65)
                    + (upwindFar - cElev) * Fraction.Of(0.25)
                    + (cElev - downwindNear) * Fraction.Of(0.10)).Meters().ToDisplayDouble() / 18.0;
                blockDriftMult = Math.Clamp(1.0 + leeIndex * 0.35, 0.55, 1.55);

                // Seed snow SWE per 2 m cell (8 x 8 per 16 m block) from live 2 m watershed SWE.
                hasWsSwe2m = new bool[8 * 8];
                wsSweMeters2m = new double[8 * 8];
                wsSweScale2m = new double[8 * 8];
                for (int sz = 0; sz < 8; sz++)
                {
                    Meter wz2 = Meter.Create(_originZD + sz * 2.0 + 1.0);
                    int sRow = sz * 8;
                    int midLz = sz * 8 + 4;
                    for (int sx = 0; sx < 8; sx++)
                    {
                        Meter wx2 = Meter.Create(_originXD + sx * 2.0 + 1.0);
                        int sIdx = sRow + sx;
                        if (terrain.TrySampleWatershedSnowSweMeters(wx2, wz2, out Meter wsSweM))
                        {
                            hasWsSwe2m[sIdx] = true;
                            double wsVal = wsSweM.Meters().ToDisplayDouble();
                            wsSweMeters2m[sIdx] = wsVal;
                            int midIdx = midLz * n + (sx * 8 + 4);
                            double refWeatherSwe = weather.SampleSnowSweMeters(
                                Meter.Create(_effectiveAslMeters[midIdx]),
                                Fraction.Zero,
                                Fraction.One,
                                Fraction.Zero,
                                Fraction.Zero).Meters().ToDisplayDouble();
                            if (wsVal <= 1e-6)
                                wsSweScale2m[sIdx] = 0.0;
                            else if (refWeatherSwe > 1e-6)
                                wsSweScale2m[sIdx] = Math.Clamp(wsVal / refWeatherSwe, 0.0, 2.5);
                            else
                                wsSweScale2m[sIdx] = -1.0; // Direct watershed SWE anchor when baseline weather snow is 0.
                        }
                    }
                }
            }

            bool anySnow = false;
            double[] snowNext = _nextSnowSweMeters;

            for (int lz = 0; lz < n; lz++)
            {
                int row = lz * n;
                int sRow2m = (lz >> 3) * 8;
                int lzPrev = lz > 0 ? lz - 1 : 0;
                int lzNext = lz < n - 1 ? lz + 1 : n - 1;
                double dz = (lzNext - lzPrev) * CellSizeD;

                for (int lx = 0; lx < n; lx++)
                {
                    int c = row + lx;
                    if (_depthMeters[c] > 0.015)
                    {
                        snowNext[c] = 0.0;
                        continue;
                    }

                    int lxPrev = lx > 0 ? lx - 1 : 0;
                    int lxNext = lx < n - 1 ? lx + 1 : n - 1;
                    double dx = (lxNext - lxPrev) * CellSizeD;

                    double hC = _baseBedMeters[c];
                    double hL = _baseBedMeters[row + lxPrev];
                    double hR = _baseBedMeters[row + lxNext];
                    double hN = _baseBedMeters[lzPrev * n + lx];
                    double hS = _baseBedMeters[lzNext * n + lx];

                    double dHdX = dx > 1e-6 ? (hR - hL) / dx : 0.0;
                    double dHdZ = dz > 1e-6 ? (hS - hN) / dz : 0.0;
                    double invNorm = 1.0 / Math.Sqrt(1.0 + dHdX * dHdX + dHdZ * dHdZ);
                    // Godot world normal (+X East, +Y Up, +Z South).
                    Fraction nxF = Fraction.Of(-dHdX * invNorm);
                    Fraction nyF = Fraction.Of(invNorm);
                    Fraction nzF = Fraction.Of(-dHdZ * invNorm);

                    int sIdx = sRow2m + (lx >> 3);
                    bool hasWsAnchor = hasWsSwe2m != null && hasWsSwe2m[sIdx];
                    double wsScale = hasWsAnchor ? wsSweScale2m![sIdx] : 1.0;
                    double baseSwe;
                    if (hasWsAnchor && wsScale == 0.0)
                    {
                        baseSwe = 0.0;
                    }
                    else if (hasWsAnchor && wsScale < 0.0)
                    {
                        baseSwe = wsSweMeters2m![sIdx];
                    }
                    else
                    {
                        baseSwe = weather.SampleSnowSweMeters(
                            Meter.Create(_effectiveAslMeters[c]),
                            nxF,
                            nyF,
                            nzF,
                            Fraction.Zero).Meters().ToDisplayDouble();
                        if (hasWsAnchor)
                            baseSwe *= wsScale;
                    }

                    double swe;
                    if (baseSwe <= 1e-6)
                    {
                        swe = 0.0;
                    }
                    else
                    {
                        double d2x = (lx > 0 && lx < n - 1) ? (hL + hR - 2.0 * hC) / (CellSizeD * CellSizeD) : 0.0;
                        double d2z = (lz > 0 && lz < n - 1) ? (hN + hS - 2.0 * hC) / (CellSizeD * CellSizeD) : 0.0;
                        double curvMod = Math.Clamp((d2x + d2z) * 0.22, -0.07, 0.08);
                        double driftMult = Math.Clamp(blockDriftMult * (1.0 + curvMod * 1.4), 0.35, 1.85);
                        swe = Math.Max(0.0, baseSwe * driftMult);
                    }

                    snowNext[c] = swe;
                    if (swe > 1e-8) anySnow = true;
                }
            }

            lock (_sampleLock)
            {
                (_snowSweMeters, _nextSnowSweMeters) = (_nextSnowSweMeters, _snowSweMeters);
            }
            _hasAnySnow = anySnow;
            _hasSeededSnow = true;
        }

        public void SeedIceFromWeather(RockiesWeatherModel weather)
        {
            if (_iceThicknessMeters == null || _nextIceThicknessMeters == null || _effectiveAslMeters == null)
                return;

            bool hadAnyIce = _hasAnyIce;
            double doyRaw = weather.DayOfYear.ToDisplayDouble();
            double doy = ((doyRaw - 1.0) % 365.0 + 365.0) % 365.0 + 1.0;
            bool isWinter = doy >= 305.0 || doy <= 85.0;
            bool isSpring = doy > 85.0 && doy <= 160.0;
            if (!isWinter && !isSpring)
            {
                lock (_sampleLock)
                {
                    Array.Clear(_iceThicknessMeters, 0, _iceThicknessMeters.Length);
                }
                _hasAnyIce = false;
                if (hadAnyIce)
                    IncrementVersion();
                return;
            }

            const int n = BlockCells;
            bool anyIce = false;
            double[] iceNext = _nextIceThicknessMeters;

            double winterFactor = 0.0;
            if (isWinter)
            {
                if (doy >= 305.0)
                    winterFactor = 0.35 + 0.65 * SmoothStep(305.0, 345.0, doy);
                else if (doy <= 50.0)
                    winterFactor = 1.0;
                else
                    winterFactor = 1.0 - 0.22 * SmoothStep(50.0, 85.0, doy);
            }
            double springRemain = isSpring ? (1.0 - SmoothStep(86.0, 158.0, doy)) : 0.0;

            for (int lz = 0; lz < n; lz++)
            {
                int row = lz * n;
                for (int lx = 0; lx < n; lx++)
                {
                    int c = row + lx;
                    double h = _depthMeters[c];
                    if (h <= 0.012)
                    {
                        iceNext[c] = 0.0;
                        continue;
                    }

                    DesingularizeVel(h, _qxM2PerSec[c], _qzM2PerSec[c], out double vx, out double vz);
                    double spd = Math.Sqrt(vx * vx + vz * vz);
                    double fr = _froude[c];
                    if (fr <= 1e-6 && spd > 1e-4)
                        fr = spd / Math.Sqrt(GravityMps2 * h);

                    bool bankAdj =
                        (lx > 0 && (_depthMeters[c - 1] <= 0.015 || _depthMeters[c - 1] < h * 0.45))
                        || (lx < n - 1 && (_depthMeters[c + 1] <= 0.015 || _depthMeters[c + 1] < h * 0.45))
                        || (lz > 0 && (_depthMeters[c - n] <= 0.015 || _depthMeters[c - n] < h * 0.45))
                        || (lz < n - 1 && (_depthMeters[c + n] <= 0.015 || _depthMeters[c + n] < h * 0.45));

                    double asl = _effectiveAslMeters[c];
                    double ice = 0.0;

                    if (isWinter)
                    {
                        if (spd > 1.05 || fr > 0.32)
                        {
                            ice = 0.0;
                        }
                        else if (spd < 0.25 && fr < 0.10)
                        {
                            double depthFactor = Math.Clamp(h / 0.35, 0.35, 1.0);
                            double elevBoost = Math.Clamp((asl - 2800.0) / 800.0, 0.0, 0.30);
                            double target = (0.24 + 0.18 * depthFactor + 0.06 * elevBoost) * winterFactor;
                            ice = Math.Clamp(target, 0.12, 0.48);
                            if (winterFactor > 0.85)
                                ice = Math.Max(ice, 0.22);
                        }
                        else if (spd < 0.75)
                        {
                            double bankMult = bankAdj ? 1.0 : 0.62;
                            double slowWeight = 1.0 - SmoothStep(0.18, 0.75, spd);
                            double target = (0.06 + 0.14 * slowWeight) * bankMult * winterFactor;
                            ice = Math.Clamp(target, 0.0, 0.20);
                        }
                    }
                    else if (isSpring && springRemain > 0.01)
                    {
                        double elevPersist = Math.Clamp((asl - 2780.0) / 520.0, 0.22, 1.0);
                        if (spd < 0.55 && fr < 0.20)
                        {
                            double calmWeight = 1.0 - SmoothStep(0.08, 0.55, spd);
                            double target = (0.030 + 0.095 * calmWeight) * springRemain * elevPersist;
                            if (bankAdj) target *= 1.15;
                            ice = target >= 0.014 ? Math.Clamp(target, 0.015, 0.12) : 0.0;
                        }
                        else if (bankAdj && spd < 0.85 && fr < 0.28 && elevPersist > 0.35)
                        {
                            double bankWeight = 1.0 - SmoothStep(0.35, 0.85, spd);
                            double target = (0.018 + 0.055 * bankWeight) * springRemain * elevPersist;
                            ice = target >= 0.014 ? Math.Clamp(target, 0.015, 0.09) : 0.0;
                        }
                    }

                    double maxIce = Math.Min(MaxRiverIceThicknessMeters, h);
                    if (ice > maxIce)
                        ice = maxIce;

                    iceNext[c] = ice;
                    if (ice > 0.0) anyIce = true;
                }
            }

            lock (_sampleLock)
            {
                (_iceThicknessMeters, _nextIceThicknessMeters) = (_nextIceThicknessMeters, _iceThicknessMeters);
            }
            _hasAnyIce = anyIce;
            if (anyIce || hadAnyIce)
                IncrementVersion();
        }

        public void ClearIce()
        {
            if (_iceThicknessMeters != null)
            {
                lock (_sampleLock)
                {
                    Array.Clear(_iceThicknessMeters, 0, _iceThicknessMeters.Length);
                }
                IncrementVersion();
            }
            _hasAnyIce = false;
        }

        public Meter SampleIceThicknessMeters(Meter xMeters, Meter zMeters)
        {
            int c = WorldToCellIndex(xMeters.Meters().ToDisplayDouble(), zMeters.Meters().ToDisplayDouble());
            lock (_sampleLock)
            {
                if (_iceThicknessMeters == null || _depthMeters[c] <= DryEpsMeters)
                    return Meter.Zero;
                return Meter.Create(_iceThicknessMeters[c]);
            }
        }

        public void ApplyModifyBedCell(int idx, Fraction deltaMeters)
            => ApplyModifyBedCell(idx, deltaMeters.ToDisplayDouble());

        private void ApplyModifyBedCell(int idx, double dBed)
        {
            lock (_sampleLock)
            {
                double actualDBed = dBed;
                if (actualDBed < 0.0)
                {
                    double minBasePlusDelta = _minBedElevMeters - _boulderLiftMeters[idx];
                    double maxDrop = Math.Max(0.0, (_baseBedMeters[idx] + _bedDeltaMeters[idx]) - minBasePlusDelta);
                    actualDBed = -Math.Min(-actualDBed, maxDrop);
                }

                _bedDeltaMeters[idx] += actualDBed;
                double absDelta = Math.Abs(_bedDeltaMeters[idx]);
                if (absDelta > _maxAbsBedDeltaMeters) _maxAbsBedDeltaMeters = absDelta;

                if (_hasWatershedData && _armorFrac != null && _soilThicknessMeters != null && _bedrockElevMeters != null)
                {
                    _armorFrac[idx] = 0.0;
                    if (_disturbedMask != null) _disturbedMask[idx] = 1;
                    _hasUnarmoredOrWetSoil = true;
                    if (actualDBed < 0.0)
                    {
                        double dig = -actualDBed;
                        double soilAvail = _soilThicknessMeters[idx];
                        double removeSoil = Math.Min(soilAvail, dig);
                        _soilThicknessMeters[idx] = soilAvail - removeSoil;
                        double remDig = dig - removeSoil;
                        if (remDig > 0.0)
                            _bedrockElevMeters[idx] -= remDig;
                    }
                    else if (actualDBed > 0.0)
                    {
                        _soilThicknessMeters[idx] += actualDBed;
                    }
                }
                _bedMeters[idx] = Math.Max(_minBedElevMeters, _baseBedMeters[idx] + _bedDeltaMeters[idx] + _boulderLiftMeters[idx]);
            }
            _padBedInteriorDirty = true;
            IncrementVersion();
        }

        public void MarkBuriedBouldersPopulated() => _hasPopulatedBuriedBoulders = true;

        public void AddUnexhumedBoulder(GeologyBuriedBoulder boulder)
        {
            _unexhumedBoulders ??= new List<GeologyBuriedBoulder>(4);
            _unexhumedBoulders.Add(boulder);
        }

        public GeologyBuriedBoulder GetUnexhumedBoulder(int index) => _unexhumedBoulders![index];

        public void RemoveUnexhumedBoulderAt(int index) => _unexhumedBoulders!.RemoveAt(index);

        public Fraction SampleBasePlusDeltaBedDouble(Fraction xMeters, Fraction zMeters)
        {
            int idx = WorldToCellIndex(xMeters.ToDisplayDouble(), zMeters.ToDisplayDouble());
            return Fraction.Of(Math.Max(_minBedElevMeters, _baseBedMeters[idx] + _bedDeltaMeters[idx]));
        }

        public void CopyBedDeltaTo(object destinationDoubleArray)
        {
            var dst = (double[])destinationDoubleArray;
            lock (_sampleLock)
            {
                Array.Copy(_bedDeltaMeters, dst, _bedDeltaMeters.Length);
            }
        }

        public void FillBedHalo(WaterBlock? west, WaterBlock? east, WaterBlock? north, WaterBlock? south)
        {
            const int n = BlockCells;
            const int pad = n + 2;

            for (int iz = 0; iz < n; iz++)
                Array.Copy(_bedMeters, iz * n, _padBed, (iz + 1) * pad + 1, n);

            if (west != null)
            {
                for (int iz = 0; iz < n; iz++)
                    _padBed[(iz + 1) * pad] = west._bedMeters[iz * n + (n - 1)];
            }
            else
            {
                for (int iz = 0; iz < n; iz++)
                    _padBed[(iz + 1) * pad] = _bedMeters[iz * n];
            }

            if (east != null)
            {
                for (int iz = 0; iz < n; iz++)
                    _padBed[(iz + 1) * pad + (n + 1)] = east._bedMeters[iz * n];
            }
            else
            {
                for (int iz = 0; iz < n; iz++)
                    _padBed[(iz + 1) * pad + (n + 1)] = _bedMeters[iz * n + (n - 1)];
            }

            if (north != null)
                Array.Copy(north._bedMeters, (n - 1) * n, _padBed, 1, n);
            else
                Array.Copy(_bedMeters, 0, _padBed, 1, n);

            if (south != null)
                Array.Copy(south._bedMeters, 0, _padBed, (n + 1) * pad + 1, n);
            else
                Array.Copy(_bedMeters, (n - 1) * n, _padBed, (n + 1) * pad + 1, n);

            _padBedInteriorDirty = false;
        }

        public void StepSurfaceSourcesAndInfiltration(RockiesWeatherModel weather, Fraction dtSec, TerrainField? terrain = null)
            => StepSurfaceSourcesAndInfiltration(weather, dtSec.ToDisplayDouble(), terrain);

        private void StepSurfaceSourcesAndInfiltration(RockiesWeatherModel weather, double dt, TerrainField? terrain)
        {
            const int n = BlockCells;
            const int pad = n + 2;
            const double inv2Dx = 0.5 / CellSizeD;
            const double mmPerHourToMps = 0.001 / 3600.0;

            double[] pb = _padBed;
            double[] depthOld = _depthMeters;
            double[] qxOld = _qxM2PerSec;
            double[] qzOld = _qzM2PerSec;
            double[] depthNext = _nextDepth;
            double[] qxNext = _nextQx;
            double[] qzNext = _nextQz;
            double[] snowOld = _snowSweMeters!;
            double[] snowNext = _nextSnowSweMeters!;
            double[] soil = _soilThicknessMeters!;
            double[] subOldArr = _subsurfaceWaterMeters!;
            double[] subNext = _nextSubsurfaceWater!;
            double[] fCumArr = _cumulativeInfiltrationMeters!;
            double[] effAsl = _effectiveAslMeters!;
            double[] fracWeakArr = _fractureWeaknessFrac!;

            double rh = Math.Clamp(weather.RelativeHumidityFrac.ToDisplayDouble(), 0.0, 1.0);
            double windMps = Math.Max(0.0, weather.WindSpeedMps.Mps().ToDisplayDouble());
            double snowDriftMult = 1.0;
            double blockEtVegFactor = 0.50;
            if (terrain != null)
            {
                Meter blkCx = Meter.Create(_originXD + BlockSpanD * 0.5);
                Meter blkCz = Meter.Create(_originZD + BlockSpanD * 0.5);
                LocalWindSample blockWind = RockiesWindField.SampleAt(
                    terrain,
                    weather,
                    blkCx,
                    blkCz,
                    Fraction.Zero);
                windMps = Math.Max(0.0, blockWind.SpeedMps.Mps().ToDisplayDouble());
                snowDriftMult = blockWind.SnowDriftMultiplierFrac.ToDisplayDouble();

                int subX = WorldGrid.WorldToCoord(WorldGridLevel.L3, blkCx);
                int subZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, blkCz);
                EcoCompactedCellSummary ecoSum = terrain.SampleFarCanopySummary(subX, subZ);
                double totalLai = Math.Max(0.0, ecoSum.TotalLiveLai.Index().ToDisplayDouble());
                double vegCover = Math.Clamp(1.0 - Math.Exp(-0.5 * totalLai), 0.0, 1.0);
                // Bare alpine soil evaporation floor (0.15) to full-canopy Priestley-Taylor transpiration (1.0)
                blockEtVegFactor = 0.15 + 0.85 * vegCover;
            }
            double rhDeficit = Math.Max(0.0, 1.0 - rh);
            bool hasPrecip = weather.PrecipRateMmPerHour.ToDisplayDouble() > 1e-6;

            double[]? iceOldArr = _iceThicknessMeters;
            double[]? iceNext = _nextIceThicknessMeters;
            bool hadAnyIce = _hasAnyIce;
            bool anySnow = false;
            bool anyIce = false;
            bool anySub = false;
            bool anyFilm = false;
            bool needWake = false;
            int wetCount = 0;
            double maxDepth = 0.0;
            double maxSurfaceDelta = 0.0;
            double maxIceDelta = 0.0;

            for (int lz = 0; lz < n; lz++)
            {
                int cRow = lz * n;
                int pRow = (lz + 1) * pad + 1;
                int minX = _rowMinX[lz];
                int maxX = _rowMaxX[lz];

                for (int lx = 0; lx < n; lx++)
                {
                    int c = cRow + lx;
                    double sweOld = snowOld[c];
                    double iceOld = iceOldArr != null ? iceOldArr[c] : 0.0;
                    double subOld = subOldArr[c];
                    double hCellOld = depthOld[c];
                    double qxCell = qxOld[c];
                    double qzCell = qzOld[c];
                    if (!hasPrecip && sweOld <= 1e-8 && iceOld <= 1e-8 && hCellOld <= 1e-12 && subOld <= 1e-8)
                    {
                        snowNext[c] = sweOld;
                        subNext[c] = subOld;
                        depthNext[c] = hCellOld;
                        qxNext[c] = qxCell;
                        qzNext[c] = qzCell;
                        if (iceNext != null) iceNext[c] = iceOld;
                        if (sweOld > 1e-8) anySnow = true;
                        if (iceOld > 1e-8) anyIce = true;
                        if (subOld > 1e-8) anySub = true;
                        continue;
                    }

                    int p = pRow + lx;
                    double dhdx = (pb[p + 1] - pb[p - 1]) * inv2Dx;
                    double dhdz = (pb[p + pad] - pb[p - pad]) * inv2Dx;
                    double invLen = 1.0 / Math.Sqrt(dhdx * dhdx + 1.0 + dhdz * dhdz);

                    RockiesWeatherSample wSample = weather.SampleCell(
                        Meter.Create(effAsl[c]),
                        Fraction.Of(-dhdx * invLen),
                        Fraction.Of(invLen),
                        Fraction.Of(-dhdz * invLen));

                    double tempC = wSample.AirTempC.Celsius().ToDisplayDouble();
                    double iSlope = wSample.SolarRadiationWPerM2.ToDisplayDouble();
                    double rainMps = wSample.RainRateMmPerHour.ToDisplayDouble() * mmPerHourToMps;
                    double rain = rainMps * dt;
                    double snowFall = wSample.SnowSweRateMmPerHour.ToDisplayDouble() * mmPerHourToMps * dt * snowDriftMult;

                    bool isOpenUnfrozenWater = hCellOld > 0.015 && iceOld <= 0.005;
                    double swe = isOpenUnfrozenWater ? sweOld : (sweOld + snowFall);
                    double addedSurface = 0.0;
                    if (rain > 0.0)
                        addedSurface += rain;
                    if (isOpenUnfrozenWater && snowFall > 0.0)
                        addedSurface += snowFall;

                    if (tempC > 0.0 && swe > 1e-8)
                    {
                        double meltRateMps = ((DdfMmPerDayC + ASnowMeltMmPerDayCWPerM2 * iSlope) * tempC) / (1000.0 * SecondsPerDayD);
                        double melt = Math.Min(swe, meltRateMps * dt);
                        swe -= melt;
                        addedSurface += melt;
                    }

                    // Hood, Williams & Cline (1999): aerodynamic snowpack sublimation (leaves basin to atmosphere).
                    double esWaterKpa = 0.6108 * Math.Exp(17.27 * tempC / (tempC + 237.3));
                    if (swe > 1e-6 && rainMps <= 1e-9)
                    {
                        double esIceKpa = tempC <= 0.0
                            ? 0.6108 * Math.Exp(21.875 * tempC / (tempC + 265.5))
                            : esWaterKpa;
                        double vpdIceKpa = Math.Max(0.0, esIceKpa - rh * esWaterKpa);
                        double sublimMmPerDay = Math.Clamp(
                            SnowSublimationBaseMmPerDayKpa * (1.0 + SnowSublimationWindCoeffPerMps * windMps) * vpdIceKpa,
                            0.0,
                            SnowSublimationMaxMmPerDay);
                        double sublim = Math.Min(swe, sublimMmPerDay * MmPerDayToMps * dt);
                        swe -= sublim;
                    }

                    snowNext[c] = swe;
                    if (swe > 1e-8) anySnow = true;
                    double dSnow = Math.Abs(swe - sweOld);
                    if (dSnow > maxSurfaceDelta) maxSurfaceDelta = dSnow;

                    double h = hCellOld + addedSurface;
                    double soilT = soil[c];
                    double subCur = subOld;
                    double infLoss = 0.0;
                    if (soilT > 0.01 && h > 1e-12)
                    {
                        double maxSub = SoilEffectivePorosityFrac * soilT;
                        double availPore = maxSub - subCur;
                        if (availPore > 1e-8)
                        {
                            double thetaDeficit = Math.Clamp(availPore / soilT, 0.01, SoilEffectivePorosityFrac);
                            double fCum = Math.Max(0.01, fCumArr[c]);
                            double infRate = SoilKsMps * (1.0 + SoilSuctionHeadMeters * thetaDeficit / fCum);
                            double inf = Math.Min(h, Math.Min(availPore, infRate * dt));
                            double hOldInf = h;
                            infLoss = inf;
                            h -= inf;
                            subCur += inf;
                            fCumArr[c] += inf;
                            if (h <= DryEpsMeters)
                            {
                                qxCell = 0.0;
                                qzCell = 0.0;
                                if (h <= 1e-12)
                                    h = 0.0;
                            }
                            else if (hOldInf > DryEpsMeters)
                            {
                                double ratio = h / hOldInf;
                                qxCell *= ratio;
                                qzCell *= ratio;
                            }
                        }
                    }

                    double asl = effAsl[c];
                    bool needOpenWaterEvap = h > 1e-6 && tempC > 0.0 && iceOld <= 0.005;
                    bool needLakeSeep = h > 0.01;
                    bool needSoilEt = tempC > 0.0 && soilT > 0.02 && subCur > 1e-6 && swe < 0.02;

                    double delta = 0.0;
                    double gamma = 0.0;
                    double vpdWaterKpa = 0.0;
                    if (needOpenWaterEvap || needSoilEt)
                    {
                        double tPlus237 = tempC + 237.3;
                        delta = 4098.0 * esWaterKpa / (tPlus237 * tPlus237);
                        double pKpa = 101.325 * Math.Exp(-asl / AtmosScaleHeightMeters);
                        gamma = PsychrometricCoeffPerC * pKpa;
                        vpdWaterKpa = esWaterKpa * rhDeficit;
                    }

                    // Penman (1948) / Shuttleworth (1993) open-water evaporation + Rosenberry et al. (2015) lakebed seepage.
                    double surfLoss = 0.0;
                    if (needOpenWaterEvap || needLakeSeep)
                    {
                        double surfSinkMps = 0.0;
                        if (needOpenWaterEvap)
                        {
                            double rnWaterMjPerM2Day = Math.Max(0.0, iSlope * 0.0864 * WaterNetRadShortwaveFrac);
                            double e0MmPerDay = (delta * rnWaterMjPerM2Day
                                + gamma * 6.43 * (1.0 + 0.536 * windMps) * vpdWaterKpa)
                                / (LatentHeatVaporMjPerKg * (delta + gamma));
                            if (e0MmPerDay > 0.0)
                                surfSinkMps += e0MmPerDay * MmPerDayToMps;
                        }
                        if (needLakeSeep)
                        {
                            double depthScale = Math.Min(1.0, h / LakebedSeepageFullDepthMeters);
                            surfSinkMps += LakebedSeepageMedianMmPerDay * MmPerDayToMps * depthScale;
                        }
                        if (surfSinkMps > 0.0)
                        {
                            double hOld = h;
                            surfLoss = Math.Min(hOld, surfSinkMps * dt);
                            h = hOld - surfLoss;
                            if (h <= DryEpsMeters)
                            {
                                qxCell = 0.0;
                                qzCell = 0.0;
                                if (h <= 1e-12) h = 0.0;
                            }
                            else
                            {
                                double ratio = h / hOld;
                                qxCell *= ratio;
                                qzCell *= ratio;
                            }
                        }
                    }

                    depthNext[c] = h;
                    qxNext[c] = qxCell;
                    qzNext[c] = qzCell;

                    // Kahn et al. (2008) deep crystalline bedrock percolation + Priestley-Taylor (1972) / Blanken et al. (2009) ET.
                    if (subCur > 0.0)
                    {
                        double maxSub = soilT > 0.01 ? SoilEffectivePorosityFrac * soilT : 0.0;
                        double satFrac = maxSub > 1e-8 ? Math.Clamp(subCur / maxSub, 0.0, 1.0) : 0.0;
                        double subSinkMps = 0.0;

                        if (satFrac > 0.0)
                        {
                            double fracWeak = fracWeakArr[c];
                            subSinkMps += DeepBedrockPercolationMmPerDay * MmPerDayToMps
                                * satFrac * (1.0 + 2.0 * fracWeak);
                        }

                        if (needSoilEt && satFrac > 0.0)
                        {
                            double rnSoilMjPerM2Day = Math.Max(0.0, iSlope * 0.0864 * SoilNetRadShortwaveFrac);
                            double etPotMmPerDay = PriestleyTaylorAlpha * (delta / (delta + gamma)) * rnSoilMjPerM2Day / LatentHeatVaporMjPerKg;
                            double tempGate = Math.Clamp(tempC / EtTempDormancyCeilingC, 0.0, 1.0);
                            double moistureFactor = Math.Clamp(satFrac / EtSoilMoistureSaturationThresholdFrac, 0.0, 1.0);
                            double actualEtMmPerDay = etPotMmPerDay * tempGate * blockEtVegFactor * moistureFactor;
                            if (actualEtMmPerDay > 0.0)
                                subSinkMps += actualEtMmPerDay * MmPerDayToMps;
                        }

                        if (subSinkMps > 0.0)
                        {
                            double subLoss = Math.Min(subCur, subSinkMps * dt);
                            subCur -= subLoss;
                            if (subCur <= 1e-12) subCur = 0.0;
                            if (fCumArr[c] > subCur + 0.005)
                                fCumArr[c] = subCur + 0.005;
                        }
                    }

                    subNext[c] = subCur;
                    double dSub = Math.Abs(subCur - subOld);
                    if (dSub > maxSurfaceDelta) maxSurfaceDelta = dSub;
                    if (subCur > 1e-8) anySub = true;

                    // River & lake ice cover thermodynamics: Ashton (1986, 1989), Leppäranta (1993),
                    // Sturm et al. (1997), Michel et al. (1982), Turcotte & Morse (2013), Bilello (1980).
                    if (iceOldArr != null && iceNext != null)
                    {
                        if (h <= 0.002)
                        {
                            iceNext[c] = 0.0;
                            if (iceOld > maxIceDelta) maxIceDelta = iceOld;
                        }
                        else if (h > 0.006 || iceOld > 0.0)
                        {
                            DesingularizeVel(h, qxCell, qzCell, out double vxIce, out double vzIce);
                            double speedIce = Math.Sqrt(vxIce * vxIce + vzIce * vzIce);
                            double frIce = _froude[c];
                            if (frIce <= 1e-6 && speedIce > 1e-4)
                                frIce = speedIce / Math.Sqrt(GravityMps2 * Math.Max(h, 0.01));

                            double hIa = Math.Clamp(10.0 + 2.2 * windMps, 10.0, 30.0);
                            double hsIce = 0.0;
                            double snowThermResist = 0.0;
                            if (swe > 1e-6)
                            {
                                double approxDepthIce = swe * 3.5;
                                double rhoS = weather.ComputeSnowBulkDensityKgPerM3(
                                    Meter.Create(approxDepthIce), weather.DayOfYear, wSample.AirTempC).ToDisplayDouble();
                                hsIce = swe * (1000.0 / Math.Max(100.0, rhoS));
                                double rhoGcm3 = rhoS * 0.001;
                                double kSnow = rhoGcm3 >= 0.156
                                    ? (0.138 - 1.01 * rhoGcm3 + 3.233 * rhoGcm3 * rhoGcm3)
                                    : (0.023 + 0.234 * rhoGcm3);
                                kSnow = Math.Clamp(kSnow, 0.04, 0.70);
                                snowThermResist = hsIce / kSnow;
                            }

                            double dIce = iceOld;
                            if (tempC < 0.0 && h > 0.006 && speedIce < BorderIceMaxSpeedMps && iceOld < h)
                            {
                                bool borderSupport =
                                    (lx > 0 && (depthOld[c - 1] <= 0.006 || iceOldArr[c - 1] > 0.01))
                                    || (lx < n - 1 && (depthOld[c + 1] <= 0.006 || iceOldArr[c + 1] > 0.01))
                                    || (lz > 0 && (depthOld[c - n] <= 0.006 || iceOldArr[c - n] > 0.01))
                                    || (lz < n - 1 && (depthOld[c + n] <= 0.006 || iceOldArr[c + n] > 0.01));
                                double flowFactor = speedIce <= 0.20
                                    ? 1.0
                                    : (speedIce <= 0.35
                                        ? 1.0 - 0.35 * SmoothStep(0.20, 0.35, speedIce)
                                        : 0.65 * (1.0 - SmoothStep(0.35, BorderIceMaxSpeedMps, speedIce)));
                                if (frIce > CriticalFroudeBridge && !borderSupport)
                                    flowFactor *= 1.0 - 0.70 * SmoothStep(CriticalFroudeBridge, 0.45, frIce);
                                if (borderSupport)
                                    flowFactor = Math.Clamp(flowFactor * 1.18 + 0.04 * (1.0 - speedIce / BorderIceMaxSpeedMps), 0.0, 1.0);

                                double rTherm = (iceOld / IceConductivityWPerMK) + snowThermResist + (1.0 / hIa);
                                dIce += (-tempC / (IceDensityKgPerM3 * WaterLatentHeatFusionJPerKg * rTherm)) * flowFactor * dt;
                            }

                            if (iceOld > 0.0)
                            {
                                double solarWarm = tempC > -3.0 ? Math.Max(0.0, iSlope - 60.0) / 800.0 * 0.25 : 0.0;
                                double waterTempC = tempC < -3.0
                                    ? 0.0
                                    : (tempC <= 0.0
                                        ? Math.Clamp(SmoothStep(-3.0, 0.0, tempC) * 0.04 + solarWarm, 0.0, 1.4)
                                        : Math.Clamp(0.04 + 0.08 * tempC + solarWarm, 0.0, 1.4));
                                if (waterTempC > 0.0 && speedIce > 0.02)
                                {
                                    double hWi = UnderIceHeatCoeff * Math.Pow(speedIce, 0.8) / Math.Pow(Math.Max(h, 0.03), 0.2);
                                    dIce -= (hWi * waterTempC / (IceDensityKgPerM3 * WaterLatentHeatFusionJPerKg)) * dt;
                                }
                                if (tempC > 0.0 || iSlope > 40.0)
                                {
                                    double albedo = hsIce > 0.005 ? 0.78 : 0.30;
                                    double absorbedSolarW = (1.0 - albedo) * Math.Max(0.0, iSlope);
                                    if (tempC > 0.0)
                                    {
                                        dIce -= (absorbedSolarW / (IceDensityKgPerM3 * WaterLatentHeatFusionJPerKg)) * dt;
                                        dIce -= (BilelloMeltMetersPerDayC / SecondsPerDayD) * tempC * dt;
                                    }
                                    else
                                    {
                                        double netSurfW = absorbedSolarW + hIa * tempC;
                                        if (netSurfW > 0.0)
                                            dIce -= (netSurfW / (IceDensityKgPerM3 * WaterLatentHeatFusionJPerKg)) * dt;
                                    }
                                }
                            }

                            double maxIceAllowed = Math.Min(MaxRiverIceThicknessMeters, h);
                            double iceNew = Math.Clamp(dIce, 0.0, maxIceAllowed);
                            if (iceNew <= 1e-12) iceNew = 0.0;
                            iceNext[c] = iceNew;
                            if (iceNew > 0.0) anyIce = true;
                            double deltaIce = Math.Abs(iceNew - iceOld);
                            if (deltaIce > maxIceDelta) maxIceDelta = deltaIce;
                        }
                        else
                        {
                            iceNext[c] = 0.0;
                        }
                    }

                    double loss = infLoss + surfLoss;
                    if (h > 1e-12)
                    {
                        if (lx < minX) minX = lx;
                        if (lx > maxX) maxX = lx;
                        if (h <= WakeDepthThresholdMeters) anyFilm = true;
                        if (h > WakeDepthThresholdMeters)
                        {
                            wetCount++;
                            if (!IsAwake && (addedSurface > 1e-6 || loss > 1e-5))
                                needWake = true;
                        }
                        else if (!IsAwake && addedSurface > 1e-6 && h > 0.0002)
                        {
                            needWake = true;
                        }
                        if (h > maxDepth) maxDepth = h;
                    }
                }

                _rowMinX[lz] = minX;
                _rowMaxX[lz] = maxX;
            }

            lock (_sampleLock)
            {
                (_depthMeters, _nextDepth) = (_nextDepth, _depthMeters);
                (_qxM2PerSec, _nextQx) = (_nextQx, _qxM2PerSec);
                (_qzM2PerSec, _nextQz) = (_nextQz, _qzM2PerSec);
                (_snowSweMeters, _nextSnowSweMeters) = (_nextSnowSweMeters, _snowSweMeters);
                (_subsurfaceWaterMeters, _nextSubsurfaceWater) = (_nextSubsurfaceWater, _subsurfaceWaterMeters);
                if (_iceThicknessMeters != null && _nextIceThicknessMeters != null)
                    (_iceThicknessMeters, _nextIceThicknessMeters) = (_nextIceThicknessMeters, _iceThicknessMeters);
            }

            _hasAnySnow = anySnow;
            _hasAnyIce = anyIce;
            _hasAnySubsurface = anySub;
            _hasThinSurfaceFilm = anyFilm;
            WetCellCount = wetCount;
            _lastSurfaceChangeMeters = maxSurfaceDelta;
            _iceVersionAccumMeters += maxIceDelta;
            if (_iceVersionAccumMeters >= 0.001 || anyIce != hadAnyIce)
            {
                IncrementVersion();
                _iceVersionAccumMeters = 0.0;
            }

            if (maxDepth > 1e-4)
            {
                double minWave = Math.Sqrt(GravityMps2 * maxDepth) + 1.5;
                if (minWave > MaxWaveSpeedMps)
                    MaxWaveSpeedMps = (float)minWave;
            }

            if (needWake)
                Wake();
        }

        public void FillDarcyHalo(WaterBlock? west, WaterBlock? east, WaterBlock? north, WaterBlock? south)
        {
            const int n = BlockCells;
            const int pad = n + 2;
            double[] pBed = _padBedrock!;
            double[] pSoil = _padSoilThickness!;
            double[] pSub = _padSubsurface!;

            for (int iz = 0; iz < n; iz++)
            {
                int srcRow = iz * n;
                int dstRow = (iz + 1) * pad + 1;
                Array.Copy(_bedrockElevMeters!, srcRow, pBed, dstRow, n);
                Array.Copy(_soilThicknessMeters!, srcRow, pSoil, dstRow, n);
                Array.Copy(_subsurfaceWaterMeters!, srcRow, pSub, dstRow, n);
            }

            if (west != null && west._hasWatershedData)
            {
                for (int iz = 0; iz < n; iz++)
                {
                    int src = iz * n + (n - 1);
                    int dst = (iz + 1) * pad;
                    pBed[dst] = west._bedrockElevMeters![src];
                    pSoil[dst] = west._soilThicknessMeters![src];
                    pSub[dst] = west._subsurfaceWaterMeters![src];
                }
            }
            else
            {
                for (int iz = 0; iz < n; iz++)
                {
                    int src = iz * n;
                    int dst = (iz + 1) * pad;
                    pBed[dst] = _bedrockElevMeters![src];
                    pSoil[dst] = _soilThicknessMeters![src];
                    pSub[dst] = -1.0;
                }
            }

            if (east != null && east._hasWatershedData)
            {
                for (int iz = 0; iz < n; iz++)
                {
                    int src = iz * n;
                    int dst = (iz + 1) * pad + (n + 1);
                    pBed[dst] = east._bedrockElevMeters![src];
                    pSoil[dst] = east._soilThicknessMeters![src];
                    pSub[dst] = east._subsurfaceWaterMeters![src];
                }
            }
            else
            {
                for (int iz = 0; iz < n; iz++)
                {
                    int src = iz * n + (n - 1);
                    int dst = (iz + 1) * pad + (n + 1);
                    pBed[dst] = _bedrockElevMeters![src];
                    pSoil[dst] = _soilThicknessMeters![src];
                    pSub[dst] = -1.0;
                }
            }

            if (north != null && north._hasWatershedData)
            {
                int srcRow = (n - 1) * n;
                Array.Copy(north._bedrockElevMeters!, srcRow, pBed, 1, n);
                Array.Copy(north._soilThicknessMeters!, srcRow, pSoil, 1, n);
                Array.Copy(north._subsurfaceWaterMeters!, srcRow, pSub, 1, n);
            }
            else
            {
                for (int ix = 0; ix < n; ix++)
                {
                    pBed[ix + 1] = _bedrockElevMeters![ix];
                    pSoil[ix + 1] = _soilThicknessMeters![ix];
                    pSub[ix + 1] = -1.0;
                }
            }

            if (south != null && south._hasWatershedData)
            {
                int dstRow = (n + 1) * pad + 1;
                Array.Copy(south._bedrockElevMeters!, 0, pBed, dstRow, n);
                Array.Copy(south._soilThicknessMeters!, 0, pSoil, dstRow, n);
                Array.Copy(south._subsurfaceWaterMeters!, 0, pSub, dstRow, n);
            }
            else
            {
                int dstRow = (n + 1) * pad + 1;
                int srcRow = (n - 1) * n;
                for (int ix = 0; ix < n; ix++)
                {
                    pBed[dstRow + ix] = _bedrockElevMeters![srcRow + ix];
                    pSoil[dstRow + ix] = _soilThicknessMeters![srcRow + ix];
                    pSub[dstRow + ix] = -1.0;
                }
            }
        }

        public void StepDarcyAndExfiltration(Fraction dtDarcySec)
            => StepDarcyAndExfiltration(dtDarcySec.ToDisplayDouble());

        private void StepDarcyAndExfiltration(double dtDarcy)
        {
            const int n = BlockCells;
            const int pad = n + 2;
            const int fxStride = n + 1;
            double dtOverDx = dtDarcy / CellSizeD;

            double[] pBed = _padBedrock!;
            double[] pSoil = _padSoilThickness!;
            double[] pSub = _padSubsurface!;
            double[] fx = _darcyFx!;
            double[] fz = _darcyFz!;

            for (int iz = 0; iz < n; iz++)
            {
                int pRow = (iz + 1) * pad;
                int fRow = iz * fxStride;
                for (int ix = 0; ix <= n; ix++)
                {
                    int idxL = pRow + ix;
                    int idxR = idxL + 1;
                    fx[fRow + ix] = ComputeDarcyFaceFlux(
                        pBed[idxL], pSoil[idxL], pSub[idxL],
                        pBed[idxR], pSoil[idxR], pSub[idxR],
                        CellSizeD, dtDarcy);
                }
            }

            for (int iz = 0; iz <= n; iz++)
            {
                int pRowL = iz * pad;
                int pRowR = (iz + 1) * pad;
                int fRow = iz * n;
                for (int ix = 0; ix < n; ix++)
                {
                    int idxL = pRowL + ix + 1;
                    int idxR = pRowR + ix + 1;
                    fz[fRow + ix] = ComputeDarcyFaceFlux(
                        pBed[idxL], pSoil[idxL], pSub[idxL],
                        pBed[idxR], pSoil[idxR], pSub[idxR],
                        CellSizeD, dtDarcy);
                }
            }

            double[] depthCur = _depthMeters;
            double[] depthNext = _nextDepth;
            double[] subCur = _subsurfaceWaterMeters!;
            double[] subNext = _nextSubsurfaceWater!;
            double[] soil = _soilThicknessMeters!;
            double[] fCum = _cumulativeInfiltrationMeters!;
            bool anySub = false;
            bool anyFilm = false;
            bool anyExfil = false;
            bool needWake = false;
            int wetCount = 0;
            double maxDeltaSub = _lastSurfaceChangeMeters;

            for (int iz = 0; iz < n; iz++)
            {
                int cRow = iz * n;
                int fxRow = iz * fxStride;
                int fzTop = iz * n;
                int fzBot = (iz + 1) * n;
                int minX = _rowMinX[iz];
                int maxX = _rowMaxX[iz];

                for (int ix = 0; ix < n; ix++)
                {
                    int c = cRow + ix;
                    double sVal = subCur[c] - dtOverDx * ((fx[fxRow + ix + 1] - fx[fxRow + ix]) + (fz[fzBot + ix] - fz[fzTop + ix]));
                    if (sVal < 0.0) sVal = 0.0;

                    double hSurf = depthCur[c];
                    double maxSub = soil[c] > 0.01 ? SoilEffectivePorosityFrac * soil[c] : 0.0;
                    if (sVal > maxSub)
                    {
                        double excess = sVal - maxSub;
                        sVal = maxSub;
                        hSurf += excess;
                        anyExfil = true;
                        if (ix < minX) minX = ix;
                        if (ix > maxX) maxX = ix;
                        if (hSurf > WakeDepthThresholdMeters || excess > 1e-5)
                            needWake = true;
                        if (excess > maxDeltaSub) maxDeltaSub = excess;
                    }
                    depthNext[c] = hSurf;

                    subNext[c] = sVal;
                    if (sVal > 1e-8) anySub = true;
                    if (fCum[c] > sVal + 0.005)
                        fCum[c] = sVal + 0.005;

                    if (hSurf > WakeDepthThresholdMeters)
                        wetCount++;
                    else if (hSurf > 1e-12)
                        anyFilm = true;
                }

                _rowMinX[iz] = minX;
                _rowMaxX[iz] = maxX;
            }

            lock (_sampleLock)
            {
                if (anyExfil)
                    (_depthMeters, _nextDepth) = (_nextDepth, _depthMeters);
                (_subsurfaceWaterMeters, _nextSubsurfaceWater) = (_nextSubsurfaceWater, _subsurfaceWaterMeters);
            }
            _hasAnySubsurface = anySub;
            _hasThinSurfaceFilm = anyFilm;
            WetCellCount = wetCount;
            _lastSurfaceChangeMeters = maxDeltaSub;
            if (needWake)
                Wake();
        }

        public void FillSedimentAdvectionHalo(
            WaterBlock? west, WaterBlock? east, WaterBlock? north, WaterBlock? south,
            bool blockOutflowW = false, bool blockOutflowE = false, bool blockOutflowN = false, bool blockOutflowS = false)
        {
            const int n = BlockCells;
            const int pad = n + 2;
            double[] pSed = _padSediment!;
            double[] pH = _padDepth;
            double[] pQx = _padQx;
            double[] pQz = _padQz;

            for (int iz = 0; iz < n; iz++)
            {
                int srcRow = iz * n;
                int dstRow = (iz + 1) * pad + 1;
                Array.Copy(_sedimentDepthMeters!, srcRow, pSed, dstRow, n);
                Array.Copy(_depthMeters, srcRow, pH, dstRow, n);
                Array.Copy(_qxM2PerSec, srcRow, pQx, dstRow, n);
                Array.Copy(_qzM2PerSec, srcRow, pQz, dstRow, n);
            }

            if (west != null && west._hasWatershedData)
            {
                for (int iz = 0; iz < n; iz++)
                {
                    int src = iz * n + (n - 1);
                    int dst = (iz + 1) * pad;
                    pSed[dst] = west._sedimentDepthMeters![src];
                    pH[dst] = west._depthMeters[src];
                    pQx[dst] = west._qxM2PerSec[src];
                    pQz[dst] = west._qzM2PerSec[src];
                }
            }
            else
            {
                for (int iz = 0; iz < n; iz++)
                {
                    int src = iz * n;
                    int dst = (iz + 1) * pad;
                    if (!blockOutflowW && _qxM2PerSec[src] < 0.0)
                    {
                        pSed[dst] = _sedimentDepthMeters![src];
                        pH[dst] = _depthMeters[src];
                        pQx[dst] = _qxM2PerSec[src];
                        pQz[dst] = _qzM2PerSec[src];
                    }
                    else
                    {
                        pSed[dst] = 0.0; pH[dst] = 0.0; pQx[dst] = 0.0; pQz[dst] = 0.0;
                    }
                }
            }

            if (east != null && east._hasWatershedData)
            {
                for (int iz = 0; iz < n; iz++)
                {
                    int src = iz * n;
                    int dst = (iz + 1) * pad + (n + 1);
                    pSed[dst] = east._sedimentDepthMeters![src];
                    pH[dst] = east._depthMeters[src];
                    pQx[dst] = east._qxM2PerSec[src];
                    pQz[dst] = east._qzM2PerSec[src];
                }
            }
            else
            {
                for (int iz = 0; iz < n; iz++)
                {
                    int src = iz * n + (n - 1);
                    int dst = (iz + 1) * pad + (n + 1);
                    if (!blockOutflowE && _qxM2PerSec[src] > 0.0)
                    {
                        pSed[dst] = _sedimentDepthMeters![src];
                        pH[dst] = _depthMeters[src];
                        pQx[dst] = _qxM2PerSec[src];
                        pQz[dst] = _qzM2PerSec[src];
                    }
                    else
                    {
                        pSed[dst] = 0.0; pH[dst] = 0.0; pQx[dst] = 0.0; pQz[dst] = 0.0;
                    }
                }
            }

            if (north != null && north._hasWatershedData)
            {
                int srcRow = (n - 1) * n;
                Array.Copy(north._sedimentDepthMeters!, srcRow, pSed, 1, n);
                Array.Copy(north._depthMeters, srcRow, pH, 1, n);
                Array.Copy(north._qxM2PerSec, srcRow, pQx, 1, n);
                Array.Copy(north._qzM2PerSec, srcRow, pQz, 1, n);
            }
            else
            {
                for (int ix = 0; ix < n; ix++)
                {
                    int dst = ix + 1;
                    if (!blockOutflowN && _qzM2PerSec[ix] < 0.0)
                    {
                        pSed[dst] = _sedimentDepthMeters![ix];
                        pH[dst] = _depthMeters[ix];
                        pQx[dst] = _qxM2PerSec[ix];
                        pQz[dst] = _qzM2PerSec[ix];
                    }
                    else
                    {
                        pSed[dst] = 0.0; pH[dst] = 0.0; pQx[dst] = 0.0; pQz[dst] = 0.0;
                    }
                }
            }

            if (south != null && south._hasWatershedData)
            {
                int dstRow = (n + 1) * pad + 1;
                Array.Copy(south._sedimentDepthMeters!, 0, pSed, dstRow, n);
                Array.Copy(south._depthMeters, 0, pH, dstRow, n);
                Array.Copy(south._qxM2PerSec, 0, pQx, dstRow, n);
                Array.Copy(south._qzM2PerSec, 0, pQz, dstRow, n);
            }
            else
            {
                int dstRow = (n + 1) * pad + 1;
                int srcRow = (n - 1) * n;
                for (int ix = 0; ix < n; ix++)
                {
                    int src = srcRow + ix;
                    int dst = dstRow + ix;
                    if (!blockOutflowS && _qzM2PerSec[src] > 0.0)
                    {
                        pSed[dst] = _sedimentDepthMeters![src];
                        pH[dst] = _depthMeters[src];
                        pQx[dst] = _qxM2PerSec[src];
                        pQz[dst] = _qzM2PerSec[src];
                    }
                    else
                    {
                        pSed[dst] = 0.0; pH[dst] = 0.0; pQx[dst] = 0.0; pQz[dst] = 0.0;
                    }
                }
            }
        }

        public void StepSedimentAdvection(Fraction dtAdvSec)
            => StepSedimentAdvection(dtAdvSec.ToDisplayDouble());

        private void StepSedimentAdvection(double dtAdv)
        {
            const int n = BlockCells;
            const int pad = n + 2;
            const int fxStride = n + 1;
            double dtAdvOverDx = dtAdv / CellSizeD;

            double[] pSed = _padSediment!;
            double[] pH = _padDepth;
            double[] pQx = _padQx;
            double[] pQz = _padQz;
            double[] fx = _sedFx!;
            double[] fz = _sedFz!;

            for (int iz = 0; iz < n; iz++)
            {
                int pRow = (iz + 1) * pad;
                int fRow = iz * fxStride;
                for (int ix = 0; ix <= n; ix++)
                {
                    int idxL = pRow + ix;
                    int idxR = idxL + 1;
                    if (pSed[idxL] <= 1e-10 && pSed[idxR] <= 1e-10)
                    {
                        fx[fRow + ix] = 0.0;
                        continue;
                    }
                    fx[fRow + ix] = ComputeSedimentFaceFlux(
                        pH[idxL], pQx[idxL], pSed[idxL],
                        pH[idxR], pQx[idxR], pSed[idxR],
                        CellSizeD, dtAdv);
                }
            }

            for (int iz = 0; iz <= n; iz++)
            {
                int pRowL = iz * pad;
                int pRowR = (iz + 1) * pad;
                int fRow = iz * n;
                for (int ix = 0; ix < n; ix++)
                {
                    int idxL = pRowL + ix + 1;
                    int idxR = pRowR + ix + 1;
                    if (pSed[idxL] <= 1e-10 && pSed[idxR] <= 1e-10)
                    {
                        fz[fRow + ix] = 0.0;
                        continue;
                    }
                    fz[fRow + ix] = ComputeSedimentFaceFlux(
                        pH[idxL], pQz[idxL], pSed[idxL],
                        pH[idxR], pQz[idxR], pSed[idxR],
                        CellSizeD, dtAdv);
                }
            }

            double[] sedCur = _sedimentDepthMeters!;
            double[] sedNext = _nextSedimentDepth!;
            bool anySed = false;
            for (int iz = 0; iz < n; iz++)
            {
                int cRow = iz * n;
                int fxRow = iz * fxStride;
                int fzTop = iz * n;
                int fzBot = (iz + 1) * n;
                for (int ix = 0; ix < n; ix++)
                {
                    int c = cRow + ix;
                    double fluxNet = (fx[fxRow + ix + 1] - fx[fxRow + ix]) + (fz[fzBot + ix] - fz[fzTop + ix]);
                    double next = fluxNet == 0.0 ? sedCur[c] : sedCur[c] - dtAdvOverDx * fluxNet;
                    if (next > 1e-12)
                    {
                        sedNext[c] = next;
                        anySed = true;
                    }
                    else
                    {
                        sedNext[c] = 0.0;
                    }
                }
            }

            (_sedimentDepthMeters, _nextSedimentDepth) = (_nextSedimentDepth, _sedimentDepthMeters);
            _hasAnySediment = anySed;
        }

        public void StepShieldsErosionDeposition(Fraction dtSec, Fraction morfac, Fraction manningN2G, bool hasAnyBoulder)
            => StepShieldsErosionDeposition(dtSec.ToDisplayDouble(), morfac.ToDisplayDouble(), manningN2G.ToDisplayDouble(), hasAnyBoulder);

        private void StepShieldsErosionDeposition(double dtMacro, double morfac, double manningN2G, bool hasAnyBoulder)
        {
            const int n = BlockCells;
            const int len = n * n;
            const double submergedRhoG = 1000.0 * (SedimentSpecificGravity - 1.0) * GravityMps2;
            const double submergedG = (SedimentSpecificGravity - 1.0) * GravityMps2;
            const double invOneMinusPorosity = 1.0 / (1.0 - SedimentPorosityFrac);
            double morfacSafe = Math.Max(1e-4, morfac);

            double[] soilOld = _soilThicknessMeters!;
            double[] soilNext = _nextSoilThickness!;
            double[] bedrock = _bedrockElevMeters!;
            double[] armorOld = _armorFrac!;
            double[] armorNext = _nextArmorFrac!;
            double[] bedOld = _bedMeters;
            double[] bedNext = _nextBedMeters;
            double[] sedArr = _sedimentDepthMeters!;
            double[] baseD50Arr = _baseGrainD50Meters!;
            double[] erodibilityArr = _bedrockErodibilityFactor!;
            double[] fractureArr = _fractureWeaknessFrac!;
            byte[] disturbedArr = _disturbedMask!;

            double blockMaxBedDelta = 0.0;
            bool anySed = false;
            bool anyUnarmoredOrWet = false;

            double dryRelaxFrac = 1.0 - Math.Exp(-dtMacro / 6.0);
            for (int c = 0; c < len; c++)
            {
                double h = _depthMeters[c];
                double sed = sedArr[c];
                double soilC = soilOld[c];
                double armorC = armorOld[c];
                double bedC = bedOld[c];

                if (h <= 0.004 && sed <= 1e-8)
                {
                    soilNext[c] = soilC;
                    armorNext[c] = armorC;
                    bedNext[c] = bedC;
                    if (sed > 1e-12) anySed = true;
                    if (armorC < 0.12) anyUnarmoredOrWet = true;
                    continue;
                }

                double speed = 0.0;
                double sedCap = 0.0;
                double tauStar = 0.0;

                if (h > 0.004)
                {
                    anyUnarmoredOrWet = true;
                    DesingularizeVel(h, _qxM2PerSec[c], _qzM2PerSec[c], out double vx, out double vz);
                    speed = Math.Sqrt(vx * vx + vz * vz);
                    if (speed > 0.05)
                    {
                        // Nitsche et al. (2011) / Rickenmann & Recking (2011) Eq. 15 mountain-stream stress partitioning:
                        // Total roughness n_tot governs momentum drag (boulder form + grain), while effective grain shear stress
                        // tau' = tau_tot * (n_grain / n_tot)^0.70 drives bedload transport on cobble/gravel reaches
                        // (so boulder form drag does not falsely multiply gravel scour while preserving incipient motion).
                        double cellN2G = _cellManningN2G[c] > 0.0 ? _cellManningN2G[c] : manningN2G;
                        double effGrainN2G = cellN2G > manningN2G
                            ? cellN2G * Math.Pow(manningN2G / cellN2G, 0.35)
                            : cellN2G;
                        double tau = 1000.0 * effGrainN2G * speed * speed / Math.Cbrt(Math.Max(h, 0.01));
                        tau *= 1.0 + 0.6 * _turbulence[c];
                        double d50Eff = baseD50Arr[c] * (1.0 + 1.8 * armorC);
                        tauStar = tau / (submergedRhoG * d50Eff);
                        if (tauStar > CriticalShieldsTauStar)
                        {
                            double qbStar = 3.97 * Math.Pow(tauStar - CriticalShieldsTauStar, 1.5);
                            double qb = qbStar * Math.Sqrt(submergedG * d50Eff * d50Eff * d50Eff);
                            sedCap = qb / Math.Max(speed, 0.1);
                        }
                    }
                }

                if (sedCap > sed)
                {
                    double relaxFrac = speed <= 0.25 ? dryRelaxFrac : (1.0 - Math.Exp(-dtMacro * speed / 1.5));
                    double dSedPotential = (sedCap - sed) * relaxFrac;
                    double bulkDemand = dSedPotential * morfac * invOneMinusPorosity;
                    double soilAvail = soilC;
                    bool shieldedByBoulder = hasAnyBoulder && _boulderLiftMeters[c] > 0.04;
                    double minBasePlusDelta = _minBedElevMeters - _boulderLiftMeters[c];
                    double maxDrop = Math.Max(0.0, (_baseBedMeters[c] + _bedDeltaMeters[c]) - minBasePlusDelta);

                    if (soilAvail > 0.0 && !shieldedByBoulder)
                    {
                        double erodedBulk = Math.Min(maxDrop, Math.Min(soilAvail, bulkDemand));
                        if (erodedBulk > 0.0)
                        {
                            double dSedActual = erodedBulk * (1.0 - SedimentPorosityFrac) / morfacSafe;
                            double remSoil = soilAvail - erodedBulk;
                            soilC = remSoil > 1e-12 ? remSoil : 0.0;
                            _bedDeltaMeters[c] -= erodedBulk;
                            double absDelta = Math.Abs(_bedDeltaMeters[c]);
                            if (absDelta > _maxAbsBedDeltaMeters) _maxAbsBedDeltaMeters = absDelta;
                            bedC = Math.Max(_minBedElevMeters, _baseBedMeters[c] + _bedDeltaMeters[c] + _boulderLiftMeters[c]);
                            sed = sed + dSedActual;
                            sedArr[c] = sed;
                            armorC = Math.Min(1.0, armorC + erodedBulk * 2.2);
                            disturbedArr[c] = 1;
                            if (erodedBulk > blockMaxBedDelta) blockMaxBedDelta = erodedBulk;
                        }
                    }
                    else if (!shieldedByBoulder && tauStar > CriticalShieldsTauStar)
                    {
                        double fracWeak = fractureArr[c];
                        if (sed > 1e-5 || fracWeak > 0.15)
                        {
                            double toolFactor = Math.Min(1.0, sed / 0.002);
                            double pluckFactor = 0.40 * fracWeak * (1.0 + 0.5 * _turbulence[c]);
                            double erodibility = erodibilityArr[c];
                            double abrasion = Math.Min(maxDrop, 0.002 * bulkDemand * (toolFactor + pluckFactor) * erodibility);
                            if (abrasion > 0.0)
                            {
                                bedrock[c] -= abrasion;
                                _bedDeltaMeters[c] -= abrasion;
                                double absDelta = Math.Abs(_bedDeltaMeters[c]);
                                if (absDelta > _maxAbsBedDeltaMeters) _maxAbsBedDeltaMeters = absDelta;
                                bedC = Math.Max(_minBedElevMeters, _baseBedMeters[c] + _bedDeltaMeters[c] + _boulderLiftMeters[c]);
                                disturbedArr[c] = 1;
                                if (abrasion > blockMaxBedDelta) blockMaxBedDelta = abrasion;
                            }
                        }
                    }
                }
                else if (sed > sedCap + 1e-8)
                {
                    double relaxFrac = speed <= 0.25 ? dryRelaxFrac : (1.0 - Math.Exp(-dtMacro * speed / 1.5));
                    double depositSolid = (sed - sedCap) * relaxFrac;
                    double bulkDeposit = depositSolid * morfac * invOneMinusPorosity;
                    double actualSolid = bulkDeposit * (1.0 - SedimentPorosityFrac) / morfacSafe;
                    sed = Math.Max(0.0, sed - actualSolid);
                    sedArr[c] = sed;
                    soilC += bulkDeposit;
                    _bedDeltaMeters[c] += bulkDeposit;
                    double absDelta = Math.Abs(_bedDeltaMeters[c]);
                    if (absDelta > _maxAbsBedDeltaMeters) _maxAbsBedDeltaMeters = absDelta;
                    bedC = Math.Max(_minBedElevMeters, _baseBedMeters[c] + _bedDeltaMeters[c] + _boulderLiftMeters[c]);
                    armorC = Math.Max(0.0, armorC - bulkDeposit * 3.0);
                    disturbedArr[c] = 1;
                    if (bulkDeposit > blockMaxBedDelta) blockMaxBedDelta = bulkDeposit;
                }

                soilNext[c] = soilC;
                armorNext[c] = armorC;
                bedNext[c] = bedC;
                if (sed > 1e-12) anySed = true;
                if (armorC < 0.12) anyUnarmoredOrWet = true;
            }

            if (blockMaxBedDelta > 0.0)
            {
                lock (_sampleLock)
                {
                    (_bedMeters, _nextBedMeters) = (_nextBedMeters, _bedMeters);
                    (_soilThicknessMeters, _nextSoilThickness) = (_nextSoilThickness, _soilThicknessMeters);
                    (_armorFrac, _nextArmorFrac) = (_nextArmorFrac, _armorFrac);
                }
                _lastMaxCarveDeltaMeters += blockMaxBedDelta;
                _padBedInteriorDirty = true;
                IncrementVersion();
            }

            _hasAnySediment = anySed;
            _hasUnarmoredOrWetSoil = anyUnarmoredOrWet;
        }

        public void FillSlumpHalo(WaterBlock? west, WaterBlock? east, WaterBlock? north, WaterBlock? south)
        {
            const int n = BlockCells;
            const int pad = n + 2;
            double[] pBed = _padBedrock!;
            double[] pSoil = _padSoilThickness!;
            double[] pSub = _padSubsurface!;
            double[] pElig = _padSlumpEligible!;
            byte[] pNarrow = _padNarrowWetChannel!;
            bool anyElig = false;

            for (int iz = 0; iz < n; iz++)
            {
                int srcRow = iz * n;
                int dstRow = (iz + 1) * pad + 1;
                Array.Copy(_bedrockElevMeters!, srcRow, pBed, dstRow, n);
                Array.Copy(_soilThicknessMeters!, srcRow, pSoil, dstRow, n);
                Array.Copy(_subsurfaceWaterMeters!, srcRow, pSub, dstRow, n);
                for (int ix = 0; ix < n; ix++)
                {
                    int c = srcRow + ix;
                    bool elig = IsSlumpEligibleCell(c);
                    if (elig) anyElig = true;
                    pElig[dstRow + ix] = elig ? 1.0 : 0.0;
                    pNarrow[dstRow + ix] = IsCellInNarrowWetChannel(ix, iz, west, east, north, south) ? (byte)1 : (byte)0;
                }
            }

            if (west != null && west._hasWatershedData)
            {
                for (int iz = 0; iz < n; iz++)
                {
                    int src = iz * n + (n - 1);
                    int dst = (iz + 1) * pad;
                    pBed[dst] = west._bedrockElevMeters![src];
                    pSoil[dst] = west._soilThicknessMeters![src];
                    pSub[dst] = west._subsurfaceWaterMeters![src];
                    bool elig = west.IsSlumpEligibleCell(src);
                    if (elig) anyElig = true;
                    pElig[dst] = elig ? 1.0 : 0.0;
                    pNarrow[dst] = IsCellInNarrowWetChannel(-1, iz, west, east, north, south) ? (byte)1 : (byte)0;
                }
            }
            else
            {
                for (int iz = 0; iz < n; iz++)
                {
                    int dst = (iz + 1) * pad;
                    pSoil[dst] = -1.0;
                    pElig[dst] = 0.0;
                    pNarrow[dst] = 0;
                }
            }

            if (east != null && east._hasWatershedData)
            {
                for (int iz = 0; iz < n; iz++)
                {
                    int src = iz * n;
                    int dst = (iz + 1) * pad + (n + 1);
                    pBed[dst] = east._bedrockElevMeters![src];
                    pSoil[dst] = east._soilThicknessMeters![src];
                    pSub[dst] = east._subsurfaceWaterMeters![src];
                    bool elig = east.IsSlumpEligibleCell(src);
                    if (elig) anyElig = true;
                    pElig[dst] = elig ? 1.0 : 0.0;
                    pNarrow[dst] = IsCellInNarrowWetChannel(n, iz, west, east, north, south) ? (byte)1 : (byte)0;
                }
            }
            else
            {
                for (int iz = 0; iz < n; iz++)
                {
                    int dst = (iz + 1) * pad + (n + 1);
                    pSoil[dst] = -1.0;
                    pElig[dst] = 0.0;
                    pNarrow[dst] = 0;
                }
            }

            if (north != null && north._hasWatershedData)
            {
                int srcRow = (n - 1) * n;
                Array.Copy(north._bedrockElevMeters!, srcRow, pBed, 1, n);
                Array.Copy(north._soilThicknessMeters!, srcRow, pSoil, 1, n);
                Array.Copy(north._subsurfaceWaterMeters!, srcRow, pSub, 1, n);
                for (int ix = 0; ix < n; ix++)
                {
                    bool elig = north.IsSlumpEligibleCell(srcRow + ix);
                    if (elig) anyElig = true;
                    pElig[ix + 1] = elig ? 1.0 : 0.0;
                    pNarrow[ix + 1] = IsCellInNarrowWetChannel(ix, -1, west, east, north, south) ? (byte)1 : (byte)0;
                }
            }
            else
            {
                for (int ix = 0; ix < n; ix++)
                {
                    pSoil[ix + 1] = -1.0;
                    pElig[ix + 1] = 0.0;
                    pNarrow[ix + 1] = 0;
                }
            }

            if (south != null && south._hasWatershedData)
            {
                int dstRow = (n + 1) * pad + 1;
                Array.Copy(south._bedrockElevMeters!, 0, pBed, dstRow, n);
                Array.Copy(south._soilThicknessMeters!, 0, pSoil, dstRow, n);
                Array.Copy(south._subsurfaceWaterMeters!, 0, pSub, dstRow, n);
                for (int ix = 0; ix < n; ix++)
                {
                    bool elig = south.IsSlumpEligibleCell(ix);
                    if (elig) anyElig = true;
                    pElig[dstRow + ix] = elig ? 1.0 : 0.0;
                    pNarrow[dstRow + ix] = IsCellInNarrowWetChannel(ix, n, west, east, north, south) ? (byte)1 : (byte)0;
                }
            }
            else
            {
                int dstRow = (n + 1) * pad + 1;
                for (int ix = 0; ix < n; ix++)
                {
                    pSoil[dstRow + ix] = -1.0;
                    pElig[dstRow + ix] = 0.0;
                    pNarrow[dstRow + ix] = 0;
                }
            }

            _hasAnySlumpEligibleInHalo = anyElig;
        }

        private bool IsCellInNarrowWetChannel(int ix, int iz, WaterBlock? west, WaterBlock? east, WaterBlock? north, WaterBlock? south)
        {
            if (SampleDepthRelative(ix, iz, west, east, north, south) <= 0.002)
                return false;

            ReadOnlySpan<(int Dx, int Dz)> axes = stackalloc (int, int)[] { (1, 0), (0, 1), (1, 1), (1, -1) };
            for (int a = 0; a < axes.Length; a++)
            {
                int dx = axes[a].Dx;
                int dz = axes[a].Dz;
                int span = 1;
                for (int s = 1; s <= 3; s++)
                {
                    if (SampleDepthRelative(ix + dx * s, iz + dz * s, west, east, north, south) > 0.002)
                        span++;
                    else
                        break;
                }
                for (int s = 1; s <= 3; s++)
                {
                    if (SampleDepthRelative(ix - dx * s, iz - dz * s, west, east, north, south) > 0.002)
                        span++;
                    else
                        break;
                }
                if (span <= 3)
                    return true;
            }
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private double SampleDepthRelative(int ix, int iz, WaterBlock? west, WaterBlock? east, WaterBlock? north, WaterBlock? south)
        {
            const int n = BlockCells;
            if ((uint)ix < (uint)n)
            {
                if ((uint)iz < (uint)n)
                    return _depthMeters[iz * n + ix];
                if (iz < 0 && north != null)
                    return north._depthMeters[(n + iz) * n + ix];
                if (iz >= n && south != null)
                    return south._depthMeters[(iz - n) * n + ix];
                return 0.0;
            }
            if ((uint)iz < (uint)n)
            {
                if (ix < 0 && west != null)
                    return west._depthMeters[iz * n + (n + ix)];
                if (ix >= n && east != null)
                    return east._depthMeters[iz * n + (ix - n)];
            }
            return 0.0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool IsSlumpEligibleCell(int c)
        {
            if (_disturbedMask![c] == 0) return false;
            if (_depthMeters[c] > 0.002) return true;
            if (_armorFrac![c] < 0.12) return true;
            double s = _soilThicknessMeters![c];
            return s > 0.01 && _subsurfaceWaterMeters![c] > 0.52 * SoilEffectivePorosityFrac * s;
        }

        public void StepBankSlumping(Fraction slumpAlpha)
            => StepBankSlumping(slumpAlpha.ToDisplayDouble());

        private void StepBankSlumping(double slumpAlpha)
        {
            if (!_hasAnySlumpEligibleInHalo)
                return;
            const int n = BlockCells;
            const int pad = n + 2;
            const int fxStride = n + 1;
            double maxAngleDelta = TanSoilRepose * CellSizeD;

            double[] pBed = _padBedrock!;
            double[] pSoil = _padSoilThickness!;
            double[] pSub = _padSubsurface!;
            double[] pElig = _padSlumpEligible!;
            byte[] pNarrow = _padNarrowWetChannel!;
            double[] fxSoil = _slumpFx!;
            double[] fzSoil = _slumpFz!;
            double[] fxSub = _darcyFx!;
            double[] fzSub = _darcyFz!;

            for (int iz = 0; iz < n; iz++)
            {
                int pRow = (iz + 1) * pad;
                int fRow = iz * fxStride;
                for (int ix = 0; ix <= n; ix++)
                {
                    int idxL = pRow + ix;
                    int idxR = idxL + 1;
                    if (pElig[idxL] <= 0.5 && pElig[idxR] <= 0.5)
                    {
                        fxSoil[fRow + ix] = 0.0;
                        fxSub[fRow + ix] = 0.0;
                        continue;
                    }
                    ComputeSlumpPair(
                        pBed[idxL], pSoil[idxL], pSub[idxL], pElig[idxL] > 0.5, pNarrow[idxL] != 0,
                        pBed[idxR], pSoil[idxR], pSub[idxR], pElig[idxR] > 0.5, pNarrow[idxR] != 0,
                        maxAngleDelta, slumpAlpha,
                        out fxSoil[fRow + ix], out fxSub[fRow + ix]);
                }
            }

            for (int iz = 0; iz <= n; iz++)
            {
                int pRowL = iz * pad;
                int pRowR = (iz + 1) * pad;
                int fRow = iz * n;
                for (int ix = 0; ix < n; ix++)
                {
                    int idxL = pRowL + ix + 1;
                    int idxR = pRowR + ix + 1;
                    if (pElig[idxL] <= 0.5 && pElig[idxR] <= 0.5)
                    {
                        fzSoil[fRow + ix] = 0.0;
                        fzSub[fRow + ix] = 0.0;
                        continue;
                    }
                    ComputeSlumpPair(
                        pBed[idxL], pSoil[idxL], pSub[idxL], pElig[idxL] > 0.5, pNarrow[idxL] != 0,
                        pBed[idxR], pSoil[idxR], pSub[idxR], pElig[idxR] > 0.5, pNarrow[idxR] != 0,
                        maxAngleDelta, slumpAlpha,
                        out fzSoil[fRow + ix], out fzSub[fRow + ix]);
                }
            }

            double[] soilCur = _soilThicknessMeters!;
            double[] soilNext = _nextSoilThickness!;
            double[] subCur = _subsurfaceWaterMeters!;
            double[] subNext = _nextSubsurfaceWater!;
            double[] armorOld = _armorFrac!;
            double[] armorNext = _nextArmorFrac!;
            double[] bedOld = _bedMeters;
            double[] bedNext = _nextBedMeters;
            double maxSlumpDelta = 0.0;

            for (int iz = 0; iz < n; iz++)
            {
                int cRow = iz * n;
                int fxRow = iz * fxStride;
                int fzTop = iz * n;
                int fzBot = (iz + 1) * n;
                for (int ix = 0; ix < n; ix++)
                {
                    int c = cRow + ix;
                    double dSoil = -((fxSoil[fxRow + ix + 1] - fxSoil[fxRow + ix]) + (fzSoil[fzBot + ix] - fzSoil[fzTop + ix]));
                    double dSub = -((fxSub[fxRow + ix + 1] - fxSub[fxRow + ix]) + (fzSub[fzBot + ix] - fzSub[fzTop + ix]));
                    double sOld = soilCur[c];
                    double aOld = armorOld[c];
                    double bOld = bedOld[c];
                    if (dSoil == 0.0 && dSub == 0.0)
                    {
                        soilNext[c] = sOld;
                        subNext[c] = subCur[c];
                        armorNext[c] = aOld;
                        bedNext[c] = bOld;
                        continue;
                    }
                    double sNext = Math.Max(0.0, sOld + dSoil);
                    double actualDSoil = sNext - sOld;
                    soilNext[c] = sNext;
                    subNext[c] = Math.Max(0.0, subCur[c] + dSub);

                    if (Math.Abs(actualDSoil) > 1e-12)
                    {
                        _bedDeltaMeters[c] += actualDSoil;
                        double absDelta = Math.Abs(_bedDeltaMeters[c]);
                        if (absDelta > _maxAbsBedDeltaMeters) _maxAbsBedDeltaMeters = absDelta;
                        bedNext[c] = Math.Max(_minBedElevMeters, _baseBedMeters[c] + _bedDeltaMeters[c] + _boulderLiftMeters[c]);
                        if (actualDSoil < -1e-4)
                        {
                            double aNew = Math.Max(0.0, aOld - (-actualDSoil) * 3.0);
                            armorNext[c] = aNew;
                            if (aNew < 0.12) _hasUnarmoredOrWetSoil = true;
                        }
                        else
                        {
                            armorNext[c] = aOld;
                        }
                        double absD = Math.Abs(actualDSoil);
                        if (absD > maxSlumpDelta) maxSlumpDelta = absD;
                    }
                    else
                    {
                        armorNext[c] = aOld;
                        bedNext[c] = bOld;
                    }
                }
            }

            lock (_sampleLock)
            {
                if (maxSlumpDelta > 0.0)
                {
                    (_bedMeters, _nextBedMeters) = (_nextBedMeters, _bedMeters);
                    (_armorFrac, _nextArmorFrac) = (_nextArmorFrac, _armorFrac);
                }
                (_soilThicknessMeters, _nextSoilThickness) = (_nextSoilThickness, _soilThicknessMeters);
                (_subsurfaceWaterMeters, _nextSubsurfaceWater) = (_nextSubsurfaceWater, _subsurfaceWaterMeters);
            }
            if (maxSlumpDelta > 0.0)
            {
                _lastMaxCarveDeltaMeters += maxSlumpDelta;
                _padBedInteriorDirty = true;
                IncrementVersion();
            }
        }

        public void FillSurfaceStateArrays(
            RockiesWeatherModel? weather,
            float[] snowDepthMeters,
            float[] soilThicknessMeters,
            float[] armorFrac,
            float[] subsurfaceWetnessFrac,
            float[] depositMeters)
        {
            int count = BlockCells * BlockCells;
            lock (_sampleLock)
            {
                double[] snow = _snowSweMeters!;
                double[] soilArr = _soilThicknessMeters!;
                double[] initSoilArr = _initialSoilThicknessMeters!;
                double[] armorArr = _armorFrac!;
                double[] subArr = _subsurfaceWaterMeters!;
                double[] effAslArr = _effectiveAslMeters!;

                double snowDepthScale = 0.0;
                if (_hasAnySnow)
                {
                    double sweSum = 0.0;
                    int sweCount = 0;
                    for (int i = 0; i < count; i++)
                    {
                        double s = snow[i];
                        if (s > 1e-6)
                        {
                            sweSum += s;
                            sweCount++;
                        }
                    }
                    if (sweCount > 0)
                    {
                        double meanSwe = sweSum / sweCount;
                        double centerAsl = effAslArr[(BlockCells / 2) * BlockCells + (BlockCells / 2)];
                        snowDepthScale = ConvertSweToVisualSnowDepthMeters(weather, meanSwe, centerAsl) / meanSwe;
                    }
                }

                for (int i = 0; i < count; i++)
                {
                    double soil = soilArr[i];
                    double maxSub = soil > 0.01 ? SoilEffectivePorosityFrac * soil : 0.0;
                    double satFrac = maxSub > 1e-8 ? Math.Clamp(subArr[i] / maxSub, 0.0, 1.0) : 0.0;
                    double swe = snow[i];
                    snowDepthMeters[i] = swe > 1e-6 ? (float)(swe * snowDepthScale) : 0f;
                    soilThicknessMeters[i] = (float)soil;
                    armorFrac[i] = (float)armorArr[i];
                    subsurfaceWetnessFrac[i] = (float)satFrac;
                    depositMeters[i] = (float)Math.Max(0.0, soil - initSoilArr[i]);
                }
            }
        }

        public void SampleSurfaceState(
            RockiesWeatherModel? weather,
            Fraction xMeters,
            Fraction zMeters,
            out float snowDepthMeters,
            out float subsurfaceWetnessFrac,
            out float armorFrac,
            out float soilThicknessMeters,
            out float depositMeters)
        {
            int c = WorldToCellIndex(xMeters.ToDisplayDouble(), zMeters.ToDisplayDouble());
            lock (_sampleLock)
            {
                double soil = _soilThicknessMeters![c];
                double maxSub = soil > 0.01 ? SoilEffectivePorosityFrac * soil : 0.0;
                double satFrac = maxSub > 1e-8 ? Math.Clamp(_subsurfaceWaterMeters![c] / maxSub, 0.0, 1.0) : 0.0;
                double swe = _snowSweMeters![c];
                snowDepthMeters = (float)ConvertSweToVisualSnowDepthMeters(weather, swe, _effectiveAslMeters![c]);
                subsurfaceWetnessFrac = (float)satFrac;
                armorFrac = (float)_armorFrac![c];
                soilThicknessMeters = (float)soil;
                depositMeters = (float)Math.Max(0.0, soil - _initialSoilThicknessMeters![c]);
            }
        }

        public void ConfigureWatershedCircle(
            Fraction centerXMeters,
            Fraction centerZMeters,
            Fraction radiusSqMeters,
            Meter? snowSweMeters,
            Meter? soilThicknessMeters,
            Fraction? subsurfaceSatFrac,
            Fraction? armorFrac)
        {
            double cx = centerXMeters.ToDisplayDouble();
            double cz = centerZMeters.ToDisplayDouble();
            double rSq = radiusSqMeters.ToDisplayDouble();
            const int n = BlockCells;
            double half = CellSizeD * 0.5;
            bool anySnow = _hasAnySnow;
            bool anySub = _hasAnySubsurface;

            lock (_sampleLock)
            {
                for (int lz = 0; lz < n; lz++)
                {
                    double wz = _originZD + lz * CellSizeD + half;
                    double dz = wz - cz;
                    double dzSq = dz * dz;
                    if (dzSq > rSq) continue;
                    int row = lz * n;
                    for (int lx = 0; lx < n; lx++)
                    {
                        double wx = _originXD + lx * CellSizeD + half;
                        double dx = wx - cx;
                        if (dx * dx + dzSq > rSq) continue;

                        int c = row + lx;
                        if (snowSweMeters.HasValue)
                        {
                            double swe = Math.Max(0.0, snowSweMeters.Value.Meters().ToDisplayDouble());
                            _snowSweMeters![c] = swe;
                            if (swe > 1e-8) anySnow = true;
                        }
                        if (soilThicknessMeters.HasValue)
                        {
                            double s = Math.Max(0.0, soilThicknessMeters.Value.Meters().ToDisplayDouble());
                            double oldBedrock = _bedrockElevMeters![c];
                            double curSurface = oldBedrock + _soilThicknessMeters![c];
                            _soilThicknessMeters[c] = s;
                            _initialSoilThicknessMeters![c] = s;
                            _bedrockElevMeters[c] = curSurface - s;
                        }
                        if (subsurfaceSatFrac.HasValue)
                        {
                            double sat = Math.Clamp(subsurfaceSatFrac.Value.ToDisplayDouble(), 0.0, 1.0);
                            double sub = SoilEffectivePorosityFrac * _soilThicknessMeters![c] * sat;
                            _subsurfaceWaterMeters![c] = sub;
                            _cumulativeInfiltrationMeters![c] = sub;
                            if (sub > 1e-8) anySub = true;
                        }
                        if (armorFrac.HasValue)
                        {
                            double a = Math.Clamp(armorFrac.Value.ToDisplayDouble(), 0.0, 1.0);
                            _armorFrac![c] = a;
                            if (a < 0.12) _hasUnarmoredOrWetSoil = true;
                        }
                    }
                }
            }

            _hasAnySnow = anySnow;
            _hasAnySubsurface = anySub;
            _hasSeededSnow = true;
        }

        public void ClearSnow()
        {
            lock (_sampleLock)
            {
                if (_snowSweMeters != null)
                    Array.Clear(_snowSweMeters, 0, _snowSweMeters.Length);
            }
            _hasAnySnow = false;
            _hasSeededSnow = true;
        }

        public void ClearSoilAndSubsurface()
        {
            lock (_sampleLock)
            {
                if (_soilThicknessMeters != null && _bedrockElevMeters != null)
                {
                    for (int i = 0; i < _soilThicknessMeters.Length; i++)
                    {
                        _bedrockElevMeters[i] += _soilThicknessMeters[i];
                        _soilThicknessMeters[i] = 0.0;
                    }
                }
                if (_initialSoilThicknessMeters != null)
                    Array.Clear(_initialSoilThicknessMeters, 0, _initialSoilThicknessMeters.Length);
                if (_subsurfaceWaterMeters != null)
                    Array.Clear(_subsurfaceWaterMeters, 0, _subsurfaceWaterMeters.Length);
                if (_cumulativeInfiltrationMeters != null)
                    Array.Clear(_cumulativeInfiltrationMeters, 0, _cumulativeInfiltrationMeters.Length);
            }
            _hasAnySubsurface = false;
        }

        public Fraction SumSnowSweMetersInCircle(Fraction cxM, Fraction czM, Fraction rSqM)
        {
            if (!_hasWatershedData || _snowSweMeters == null) return Fraction.Zero;
            double cx = cxM.ToDisplayDouble();
            double cz = czM.ToDisplayDouble();
            double rSq = rSqM.ToDisplayDouble();
            const int n = BlockCells;
            double half = CellSizeD * 0.5;
            double sum = 0.0;
            for (int lz = 0; lz < n; lz++)
            {
                double dz = _originZD + lz * CellSizeD + half - cz;
                double dzSq = dz * dz;
                if (dzSq > rSq) continue;
                int row = lz * n;
                for (int lx = 0; lx < n; lx++)
                {
                    double dx = _originXD + lx * CellSizeD + half - cx;
                    if (dx * dx + dzSq <= rSq)
                        sum += _snowSweMeters[row + lx];
                }
            }
            return Fraction.Of(sum);
        }

        public Fraction SumSnowSweMeters()
        {
            if (!_hasWatershedData || _snowSweMeters == null) return Fraction.Zero;
            double sum = 0.0;
            for (int i = 0; i < _snowSweMeters.Length; i++)
                sum += _snowSweMeters[i];
            return Fraction.Of(sum);
        }

        public Fraction SumSubsurfaceWaterMeters()
        {
            if (!_hasWatershedData || _subsurfaceWaterMeters == null) return Fraction.Zero;
            double sum = 0.0;
            for (int i = 0; i < _subsurfaceWaterMeters.Length; i++)
                sum += _subsurfaceWaterMeters[i];
            return Fraction.Of(sum);
        }

        public Fraction SumSoilThicknessMeters()
        {
            if (!_hasWatershedData || _soilThicknessMeters == null) return Fraction.Zero;
            double sum = 0.0;
            for (int i = 0; i < _soilThicknessMeters.Length; i++)
                sum += _soilThicknessMeters[i];
            return Fraction.Of(sum);
        }

        private static double ConvertSweToVisualSnowDepthMeters(
            RockiesWeatherModel? weather,
            double sweMeters,
            double elevAslMeters)
        {
            if (sweMeters <= 1e-6)
                return 0.0;
            if (weather == null)
                return sweMeters * 3.5;

            TempC airTempC = weather.SampleAirTempC(Meter.Create(elevAslMeters));
            Fraction doy = weather.DayOfYear;
            double approxDepth = sweMeters * 3.5;
            double rho = weather.ComputeSnowBulkDensityKgPerM3(Meter.Create(approxDepth), doy, airTempC).ToDisplayDouble();
            double depth = sweMeters * (1000.0 / Math.Max(50.0, rho));
            rho = weather.ComputeSnowBulkDensityKgPerM3(Meter.Create(depth), doy, airTempC).ToDisplayDouble();
            return sweMeters * (1000.0 / Math.Max(50.0, rho));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double Bilerp(double v00, double v10, double v01, double v11, double fx, double fz)
        {
            double a = v00 + (v10 - v00) * fx;
            double b = v01 + (v11 - v01) * fx;
            return a + (b - a) * fz;
        }

        private static double ComputeDarcyFaceFlux(
            double bedrockL, double soilL, double subL,
            double bedrockR, double soilR, double subR,
            double dx, double dtDarcy)
        {
            if (subL < 0.0 || subR < 0.0)
                return 0.0;

            double hSatL = soilL > 0.01 ? subL / SoilEffectivePorosityFrac : 0.0;
            double hSatR = soilR > 0.01 ? subR / SoilEffectivePorosityFrac : 0.0;
            double headL = bedrockL + hSatL;
            double headR = bedrockR + hSatR;
            double dH = headL - headR;

            double hSatUp = dH >= 0.0 ? hSatL : hSatR;
            double soilUp = dH >= 0.0 ? soilL : soilR;
            double subUp = dH >= 0.0 ? subL : subR;
            if (hSatUp <= 1e-7 || soilUp <= 0.01 || subUp <= 1e-8)
                return 0.0;

            double satFrac = Math.Clamp(hSatUp / soilUp, 0.0, 1.0);
            double kLatEff = SoilKLatMps * (1.0 + 3.0 * satFrac * satFrac);
            double flux = kLatEff * hSatUp * (dH / dx);
            double maxFlux = 0.20 * subUp * dx / dtDarcy;
            return Math.Clamp(flux, -maxFlux, maxFlux);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double ComputeSedimentFaceFlux(
            double hL, double qnL, double sedL,
            double hR, double qnR, double sedR,
            double dx, double dtAdv)
        {
            DesingularizeVel(hL, qnL, 0.0, out double uL, out _);
            DesingularizeVel(hR, qnR, 0.0, out double uR, out _);
            double uFace = 0.5 * (uL + uR);
            if (Math.Abs(uFace) < 1e-6) return 0.0;
            double sedUp = uFace >= 0.0 ? sedL : sedR;
            if (sedUp <= 1e-10) return 0.0;
            double flux = uFace * sedUp;
            double maxFlux = 0.20 * sedUp * dx / dtAdv;
            return Math.Clamp(flux, -maxFlux, maxFlux);
        }

        private static void ComputeSlumpPair(
            double bedL, double soilL, double subL, bool eligL, bool narrowWetL,
            double bedR, double soilR, double subR, bool eligR, bool narrowWetR,
            double maxAngleDelta, double slumpAlpha,
            out double soilFlux, out double subFlux)
        {
            if (soilL < 0.0 || soilR < 0.0 || (!eligL && !eligR))
            {
                soilFlux = 0.0;
                subFlux = 0.0;
                return;
            }

            double elevL = bedL + soilL;
            double elevR = bedR + soilR;
            double diff = elevL - elevR;
            if (Math.Abs(diff) <= maxAngleDelta)
            {
                soilFlux = 0.0;
                subFlux = 0.0;
                return;
            }

            if (diff > 0.0)
            {
                if (narrowWetR || soilL <= 0.001) { soilFlux = 0.0; subFlux = 0.0; return; }
                double excess = diff - maxAngleDelta;
                double transfer = Math.Min(0.22 * soilL, 0.22 * excess * slumpAlpha);
                soilFlux = transfer;
                subFlux = transfer * (subL / soilL);
            }
            else
            {
                if (narrowWetL || soilR <= 0.001) { soilFlux = 0.0; subFlux = 0.0; return; }
                double excess = -diff - maxAngleDelta;
                double transfer = Math.Min(0.22 * soilR, 0.22 * excess * slumpAlpha);
                soilFlux = -transfer;
                subFlux = -transfer * (subR / soilR);
            }
        }

        public WaterSample SampleWaterSample(Fraction xMeters, Fraction zMeters)
            => SampleWaterSample(xMeters.ToDisplayDouble(), zMeters.ToDisplayDouble());

        private WaterSample SampleWaterSample(double x, double z)
        {
            int idx = WorldToCellIndex(x, z);
            double bed, h, qx, qz, fr, bedDelta;
            Meter baseCarve;
            lock (_sampleLock)
            {
                bed = _bedMeters[idx];
                h = _depthMeters[idx];
                qx = _qxM2PerSec[idx];
                qz = _qzM2PerSec[idx];
                fr = _froude[idx];
                bedDelta = _bedDeltaMeters[idx];
                baseCarve = _baseCarveMeters[idx];
            }
            Meter carveM = Meter.Max(Meter.Zero, baseCarve + Meter.Create(Math.Max(0.0, -bedDelta)));
            if (h <= 0.002)
            {
                double wet = h > 0.0002 ? Math.Clamp((h / 0.002) * 0.5, 0.0, 0.5) : 0.0;
                return new WaterSample(
                    WaterKind.None,
                    Meter.Create(bed),
                    Meter.Zero,
                    Meter.Zero,
                    carveM,
                    SpeedMps.Zero,
                    DischargeM3PerSec.Zero,
                    Fraction.Zero,
                    Fraction.Zero,
                    Fraction.Of(wet),
                    ChannelSlope.Zero,
                    FroudeNumber.Zero);
            }

            DesingularizeVel(h, qx, qz, out double vx, out double vz);
            double spd = Math.Sqrt(vx * vx + vz * vz);
            double dirX = spd > 1e-6 ? vx / spd : 0.0;
            double dirZ = spd > 1e-6 ? vz / spd : 0.0;
            double qUnit = h * spd;

            WaterKind kind;
            if (spd < 0.06 && h > 0.18)
                kind = WaterKind.Lake;
            else if (qUnit >= 0.45)
                kind = WaterKind.River;
            else if (qUnit >= 0.05)
                kind = WaterKind.Creek;
            else
                kind = WaterKind.Rill;

            double estQ = Math.Max(0.005, qUnit * 2.5);
            double estW = kind == WaterKind.Lake ? 24.0 : Math.Max(0.6, 2.73 * Math.Sqrt(estQ));

            return new WaterSample(
                kind,
                Meter.Create(bed + h),
                Meter.Create(h),
                Meter.Create(estW),
                carveM,
                SpeedMps.Mps(Fraction.Of(spd)),
                DischargeM3PerSec.M3PerSec(estQ),
                Fraction.Of(dirX),
                Fraction.Of(dirZ),
                Fraction.One,
                ChannelSlope.Zero,
                FroudeNumber.Of(fr));
        }

        public DynamicWaterSample SampleDynamicSample(Fraction xMeters, Fraction zMeters)
            => SampleDynamicSample(xMeters.ToDisplayDouble(), zMeters.ToDisplayDouble());

        private DynamicWaterSample SampleDynamicSample(double x, double z)
        {
            int idx = WorldToCellIndex(x, z);
            double bed, h, qx, qz, fr, turb;
            lock (_sampleLock)
            {
                bed = _bedMeters[idx];
                h = _depthMeters[idx];
                qx = _qxM2PerSec[idx];
                qz = _qzM2PerSec[idx];
                fr = _froude[idx];
                turb = _turbulence[idx];
            }
            DesingularizeVel(h, qx, qz, out double vx, out double vz);
            double spd = Math.Sqrt(vx * vx + vz * vz);
            return new DynamicWaterSample(
                Meter.Create(bed),
                Meter.Create(h),
                SpeedMps.Mps(Fraction.Of(vx)),
                SpeedMps.Mps(Fraction.Of(vz)),
                SpeedMps.Mps(Fraction.Of(spd)),
                FroudeNumber.Of(fr),
                Fraction.Of(turb));
        }

        public Fraction SampleBedDouble(Fraction xMeters, Fraction zMeters)
            => Fraction.Of(SampleBedDouble(xMeters.ToDisplayDouble(), zMeters.ToDisplayDouble()));

        private double SampleBedDouble(double x, double z)
        {
            int idx = WorldToCellIndex(x, z);
            lock (_sampleLock)
            {
                return _bedMeters[idx];
            }
        }

        public void AppendTurbulenceEmitters(
            List<DynamicWaterTurbulenceEmitter> output,
            int maxCount,
            float minIntensityFrac,
            float focusXMeters = 0f,
            float focusZMeters = 0f,
            float maxRadiusMeters = -1f)
        {
            const int n = BlockCells;
            double half = CellSizeD * 0.5;
            bool filterRadius = maxRadiusMeters >= 0f;
            double maxRSq = filterRadius ? (double)maxRadiusMeters * maxRadiusMeters : 0.0;
            double fx = focusXMeters;
            double fz = focusZMeters;

            lock (_sampleLock)
            {
                double[] bed = _bedMeters;
                double[] hArr = _depthMeters;
                double[] qxArr = _qxM2PerSec;
                double[] qzArr = _qzM2PerSec;
                double[] turbArr = _turbulence;
                double[] frArr = _froude;
                double[]? iceArr = _iceThicknessMeters;
                bool[] jumpArr = _isJumpCell;

                for (int lz = 0; lz < n; lz++)
                {
                    int row = lz * n;
                    double wz = _originZD + lz * CellSizeD + half;
                    double dz = wz - fz;
                    if (filterRadius && dz * dz > maxRSq)
                        continue;
                    for (int lx = 0; lx < n; lx++)
                    {
                        int idx = row + lx;
                        float turb = (float)turbArr[idx];
                        if (turb < minIntensityFrac) continue;
                        double h = hArr[idx];
                        if (h < 0.012) continue;
                        if (iceArr != null && iceArr[idx] > 0.025) continue;

                        double wx = _originXD + lx * CellSizeD + half;
                        if (filterRadius)
                        {
                            double dx = wx - fx;
                            if (dx * dx + dz * dz > maxRSq)
                                continue;
                        }
                        double wy = bed[idx] + h;
                        DesingularizeVel(h, qxArr[idx], qzArr[idx], out double vx, out double vz);
                        double spd = Math.Sqrt(vx * vx + vz * vz);
                        double vy = 0.35 + 0.65 * spd * turb + (jumpArr[idx] ? 0.45 : 0.0);

                        output.Add(new DynamicWaterTurbulenceEmitter(
                            Meter.Create(wx), Meter.Create(wy), Meter.Create(wz),
                            SpeedMps.Mps(Fraction.Of(vx)), SpeedMps.Mps(Fraction.Of(vy)), SpeedMps.Mps(Fraction.Of(vz)),
                            Fraction.Of(turb),
                            FroudeNumber.Of(frArr[idx]),
                            Meter.Create(h),
                            SpeedMps.Mps(Fraction.Of(spd)),
                            jumpArr[idx]));

                        if (output.Count >= maxCount)
                            return;
                    }
                }
            }
        }

        public void FillVisualGrid65(
            WaterBlock? east,
            WaterBlock? south,
            WaterBlock? southEast,
            float[] outSurfaceY,
            float[] outDepth,
            float[] outVelX,
            float[] outVelZ,
            float[] outFroude,
            float[] outTurb,
            float[]? outIceThicknessMeters = null)
        {
            const int n = BlockCells;
            const int gridDim = n + 1;

            lock (_sampleLock)
            {
                for (int vz = 0; vz < n; vz++)
                {
                    int srcRow = vz * n;
                    int dstRow = vz * gridDim;
                    for (int vx = 0; vx < n; vx++)
                    {
                        WriteVisualVertex(
                            this, srcRow + vx, dstRow + vx,
                            outSurfaceY, outDepth, outVelX, outVelZ, outFroude, outTurb, outIceThicknessMeters);
                    }
                }
            }

            // East border column (vx == 64, vz = 0..63).
            if (east != null)
            {
                lock (east._sampleLock)
                {
                    for (int vz = 0; vz < n; vz++)
                    {
                        WriteVisualVertex(
                            east, vz * n, vz * gridDim + n,
                            outSurfaceY, outDepth, outVelX, outVelZ, outFroude, outTurb, outIceThicknessMeters);
                    }
                }
            }
            else
            {
                for (int vz = 0; vz < n; vz++)
                {
                    int dst = vz * gridDim + n;
                    CopyVisualVertex(dst - 1, dst, outSurfaceY, outDepth, outVelX, outVelZ, outFroude, outTurb, outIceThicknessMeters);
                }
            }

            // South border row (vz == 64, vx = 0..63).
            if (south != null)
            {
                lock (south._sampleLock)
                {
                    int dstRow = n * gridDim;
                    for (int vx = 0; vx < n; vx++)
                    {
                        WriteVisualVertex(
                            south, vx, dstRow + vx,
                            outSurfaceY, outDepth, outVelX, outVelZ, outFroude, outTurb, outIceThicknessMeters);
                    }
                }
            }
            else
            {
                int dstRow = n * gridDim;
                int prevRow = (n - 1) * gridDim;
                for (int vx = 0; vx < n; vx++)
                {
                    CopyVisualVertex(prevRow + vx, dstRow + vx, outSurfaceY, outDepth, outVelX, outVelZ, outFroude, outTurb, outIceThicknessMeters);
                }
            }

            // South-East corner vertex (64, 64).
            int seDst = n * gridDim + n;
            if (southEast != null)
            {
                lock (southEast._sampleLock)
                {
                    WriteVisualVertex(
                        southEast, 0, seDst,
                        outSurfaceY, outDepth, outVelX, outVelZ, outFroude, outTurb, outIceThicknessMeters);
                }
            }
            else
            {
                int fallback = south != null ? seDst - 1 : (east != null ? (n - 1) * gridDim + n : (n - 1) * gridDim + (n - 1));
                CopyVisualVertex(fallback, seDst, outSurfaceY, outDepth, outVelX, outVelZ, outFroude, outTurb, outIceThicknessMeters);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void WriteVisualVertex(
            WaterBlock srcBlock,
            int src,
            int dst,
            float[] outSurfaceY,
            float[] outDepth,
            float[] outVelX,
            float[] outVelZ,
            float[] outFroude,
            float[] outTurb,
            float[]? outIceThicknessMeters)
        {
            double h = srcBlock._depthMeters[src];
            outSurfaceY[dst] = (float)(srcBlock._bedMeters[src] + h);
            outDepth[dst] = (float)h;
            DesingularizeVel(h, srcBlock._qxM2PerSec[src], srcBlock._qzM2PerSec[src], out double velX, out double velZ);
            outVelX[dst] = (float)velX;
            outVelZ[dst] = (float)velZ;
            outFroude[dst] = (float)srcBlock._froude[src];
            outTurb[dst] = (float)srcBlock._turbulence[src];
            if (outIceThicknessMeters != null)
            {
                double[]? iceArr = srcBlock._iceThicknessMeters;
                outIceThicknessMeters[dst] = iceArr != null ? (float)iceArr[src] : 0f;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void CopyVisualVertex(
            int src,
            int dst,
            float[] outSurfaceY,
            float[] outDepth,
            float[] outVelX,
            float[] outVelZ,
            float[] outFroude,
            float[] outTurb,
            float[]? outIceThicknessMeters)
        {
            outSurfaceY[dst] = outSurfaceY[src];
            outDepth[dst] = outDepth[src];
            outVelX[dst] = outVelX[src];
            outVelZ[dst] = outVelZ[src];
            outFroude[dst] = outFroude[src];
            outTurb[dst] = outTurb[src];
            if (outIceThicknessMeters != null)
                outIceThicknessMeters[dst] = outIceThicknessMeters[src];
        }

        public Fraction SumDepthMeters()
        {
            double sum = 0.0;
            for (int i = 0; i < _depthMeters.Length; i++)
                sum += _depthMeters[i];
            return Fraction.Of(sum);
        }

        public void AccumulateStats(ref Fraction volSum, ref Fraction maxSpd, ref Fraction maxFr)
        {
            double v = volSum.ToDisplayDouble();
            double ms = maxSpd.ToDisplayDouble();
            double mf = maxFr.ToDisplayDouble();
            for (int i = 0; i < _depthMeters.Length; i++)
            {
                double h = _depthMeters[i];
                if (h <= DryEpsMeters) continue;
                v += h;
                if (_froude[i] > mf) mf = _froude[i];
                DesingularizeVel(h, _qxM2PerSec[i], _qzM2PerSec[i], out double vx, out double vz);
                double spd = Math.Sqrt(vx * vx + vz * vz);
                if (spd > ms) ms = spd;
            }
            volSum = Fraction.Of(v);
            maxSpd = Fraction.Of(ms);
            maxFr = Fraction.Of(mf);
        }

        private int WorldToCellIndex(double x, double z)
        {
            double fx = (x - _originXD) / CellSizeD - 0.5;
            double fz = (z - _originZD) / CellSizeD - 0.5;
            int lx = Math.Clamp((int)Math.Round(fx), 0, BlockCells - 1);
            int lz = Math.Clamp((int)Math.Round(fz), 0, BlockCells - 1);
            return lz * BlockCells + lx;
        }

        private double[] GetOrBuildBoundaryStrip(
            ref double[]? cache,
            int dxBlock,
            int dzBlock,
            TerrainField terrain,
            ConcurrentDictionary<(int Bx, int Bz), double[]> persistedDeltas)
        {
            if (cache != null) return cache;

            const int n = BlockCells;
            var strip = new double[n * 4];
            double half = CellSizeD * 0.5;
            persistedDeltas.TryGetValue((Bx + dxBlock, Bz + dzBlock), out double[]? nbrDelta);

            for (int i = 0; i < n; i++)
            {
                double wx, wz;
                int nbrLx, nbrLz;
                if (dxBlock < 0)
                {
                    wx = _originXD - half;
                    wz = _originZD + i * CellSizeD + half;
                    nbrLx = n - 1;
                    nbrLz = i;
                }
                else if (dxBlock > 0)
                {
                    wx = _originXD + BlockSpanD + half;
                    wz = _originZD + i * CellSizeD + half;
                    nbrLx = 0;
                    nbrLz = i;
                }
                else if (dzBlock < 0)
                {
                    wx = _originXD + i * CellSizeD + half;
                    wz = _originZD - half;
                    nbrLx = i;
                    nbrLz = n - 1;
                }
                else
                {
                    wx = _originXD + i * CellSizeD + half;
                    wz = _originZD + BlockSpanD + half;
                    nbrLx = i;
                    nbrLz = 0;
                }

                terrain.SampleStaticCell(Meter.Create(wx), Meter.Create(wz), out Meter bedM, out WaterSample hydro);
                double baseBed = bedM.Meters().ToDisplayDouble();
                double bed = baseBed;
                double h = hydro.WaterDepthMeters.Meters().ToDisplayDouble();
                if (nbrDelta != null)
                {
                    bed = Math.Max(_minBedElevMeters, baseBed + nbrDelta[nbrLz * n + nbrLx]);
                    if (h > 0.001)
                        h = Math.Max(0.0, (baseBed + h) - bed);
                }
                double spd = hydro.CurrentSpeedMps.Mps().ToDisplayDouble();
                double fx = hydro.FlowDirX.ToDisplayDouble();
                double fz = hydro.FlowDirZ.ToDisplayDouble();
                if (h > 0.005 && spd > 0.05)
                {
                    double macroSlope = hydro.SlopeFrac.RiseOverRun().ToDisplayDouble();
                    if (macroSlope > 1e-5 && macroSlope <= 0.025)
                    {
                        WaterSample upWs = terrain.SampleStaticWater(Meter.Create(wx - fx * 2.0), Meter.Create(wz - fz * 2.0));
                        WaterSample dnWs = terrain.SampleStaticWater(Meter.Create(wx + fx * 2.0), Meter.Create(wz + fz * 2.0));
                        Meter etaC = hydro.WaterSurfaceMeters;
                        Meter etaA = upWs.IsSubmerged ? upWs.WaterSurfaceMeters : etaC;
                        Meter etaB = dnWs.IsSubmerged ? dnWs.WaterSurfaceMeters : etaC;
                        double spanM = (upWs.IsSubmerged ? 2.0 : 0.0) + (dnWs.IsSubmerged ? 2.0 : 0.0);
                        if (spanM >= 1.5)
                        {
                            double wseSlope = (etaA - etaB).Meters().ToDisplayDouble() / spanM;
                            if (wseSlope < macroSlope)
                                spd *= Math.Sqrt(Math.Max(4.0e-4, wseSlope) / macroSlope);
                        }
                    }
                }
                double vx = fx * spd;
                double vz = fz * spd;

                int s = i * 4;
                strip[s] = bed;
                strip[s + 1] = h;
                strip[s + 2] = vx;
                strip[s + 3] = vz;
            }

            cache = strip;
            return strip;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ComputeFaceFlux(
            double bL, double hL, double qnL, double qtL,
            double bR, double hR, double qnR, double qtR,
            double weirElev, double openFrac,
            out double fh, out double fqn, out double fqt,
            out double sLeft, out double sRight)
        {
            DesingularizeVel(hL, qnL, qtL, out double unL, out double utL);
            DesingularizeVel(hR, qnR, qtR, out double unR, out double utR);

            double wL = bL + hL;
            double wR = bR + hR;
            double bBase = bL > bR ? bL : bR;

            if (weirElev <= bBase || openFrac >= 0.999)
            {
                double hLs = Math.Max(0.0, wL - bBase);
                double hRs = Math.Max(0.0, wR - bBase);
                HllFlux1D(hLs, unL, utL, hRs, unR, utR, out fh, out fqn, out fqt);
                sLeft = 0.5 * GravityMps2 * (hLs * hLs - hL * hL);
                sRight = 0.5 * GravityMps2 * (hR * hR - hRs * hRs);
                return;
            }

            double blockedFrac = 1.0 - openFrac;
            double hLw = Math.Max(0.0, wL - weirElev);
            double hRw = Math.Max(0.0, wR - weirElev);
            HllFlux1D(hLw, unL, utL, hRw, unR, utR, out double fhW, out double fqnW, out double fqtW);

            double fhO = 0.0, fqnO = 0.0, fqtO = 0.0;
            double hLo = 0.0, hRo = 0.0;
            if (openFrac > 1e-4)
            {
                hLo = Math.Max(0.0, wL - bBase);
                hRo = Math.Max(0.0, wR - bBase);
                HllFlux1D(hLo, unL * 0.65, utL * 0.65, hRo, unR * 0.65, utR * 0.65, out fhO, out fqnO, out fqtO);
            }

            fh = blockedFrac * fhW + openFrac * fhO;
            fqn = blockedFrac * fqnW + openFrac * fqnO;
            fqt = blockedFrac * fqtW + openFrac * fqtO;
            double hL2Eff = blockedFrac * (hLw * hLw) + openFrac * (hLo * hLo);
            double hR2Eff = blockedFrac * (hRw * hRw) + openFrac * (hRo * hRo);
            sLeft = 0.5 * GravityMps2 * (hL2Eff - hL * hL);
            sRight = 0.5 * GravityMps2 * (hR * hR - hR2Eff);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void HllFlux1D(
            double hL, double unL, double utL,
            double hR, double unR, double utR,
            out double fh, out double fqn, out double fqt)
        {
            if (hL <= 0.0 && hR <= 0.0)
            {
                fh = fqn = fqt = 0.0;
                return;
            }

            double cL = Math.Sqrt(GravityMps2 * hL);
            double cR = Math.Sqrt(GravityMps2 * hR);
            double sL = hL <= 0.0 ? (unR - 2.0 * cR) : (hR <= 0.0 ? (unL - cL) : Math.Min(unL - cL, unR - cR));
            double sR = hR <= 0.0 ? (unL + 2.0 * cL) : (hL <= 0.0 ? (unR + cR) : Math.Max(unL + cL, unR + cR));

            if (sL >= 0.0)
            {
                fh = hL * unL;
                fqn = hL * unL * unL + 0.5 * GravityMps2 * hL * hL;
                fqt = hL * unL * utL;
                return;
            }
            if (sR <= 0.0)
            {
                fh = hR * unR;
                fqn = hR * unR * unR + 0.5 * GravityMps2 * hR * hR;
                fqt = hR * unR * utR;
                return;
            }

            double fhL = hL * unL;
            double fqnL = hL * unL * unL + 0.5 * GravityMps2 * hL * hL;
            double fqtL = hL * unL * utL;

            double fhR = hR * unR;
            double fqnR = hR * unR * unR + 0.5 * GravityMps2 * hR * hR;
            double fqtR = hR * unR * utR;

            double invDenom = 1.0 / (sR - sL);
            double sProd = sL * sR;
            fh = (sR * fhL - sL * fhR + sProd * (hR - hL)) * invDenom;
            fqn = (sR * fqnL - sL * fqnR + sProd * (hR * unR - hL * unL)) * invDenom;
            fqt = (sR * fqtL - sL * fqtR + sProd * (hR * utR - hL * utL)) * invDenom;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void DesingularizeVel(double h, double qx, double qz, out double vx, out double vz)
        {
            if (h <= DryEpsMeters)
            {
                vx = 0.0;
                vz = 0.0;
                return;
            }
            if (h >= DesingEpsMeters)
            {
                double invH = 1.0 / h;
                vx = qx * invH;
                vz = qz * invH;
                return;
            }
            double h2 = h * h;
            double h4 = h2 * h2;
            double scale = (1.4142135623730951 * h) / Math.Sqrt(h4 + DesingEps4);
            vx = qx * scale;
            vz = qz * scale;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double SmoothStep(double e0, double e1, double x)
        {
            double u = Math.Clamp((x - e0) / (e1 - e0), 0.0, 1.0);
            return u * u * (3.0 - 2.0 * u);
        }
    }
}
