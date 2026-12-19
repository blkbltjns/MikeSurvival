using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace MikeSurvival.Model;

public sealed partial class TerrainWorld
{
    public sealed class WeatherWindSnapshot
    {
        public LocalWindSample LocalWind { get; }
        public MicroShelterSample MicroShelter { get; }
        public EnvironmentState Environment { get; }
        public SnowSupportSample SnowSupport { get; }
        public PrecipitationDynamicsSample Precipitation { get; }
        internal Meter BaseSnowDepthMeters { get; }

        internal WeatherWindSnapshot(
            LocalWindSample localWind,
            MicroShelterSample microShelter,
            EnvironmentState environment,
            SnowSupportSample snowSupport,
            PrecipitationDynamicsSample precipitation,
            Meter baseSnowDepthMeters)
        {
            LocalWind = localWind;
            MicroShelter = microShelter;
            Environment = environment;
            SnowSupport = snowSupport;
            Precipitation = precipitation;
            BaseSnowDepthMeters = baseSnowDepthMeters;
        }
    }

    private readonly record struct WeatherWindRequest(
        Meter PosXMeters,
        Meter PosZMeters,
        TerrainActivityKind ActivityKind,
        MassKg BodyMassKg,
        LoadKg PackKg,
        LoadKg HandCarryKg,
        TempDeltaC WeatherTempOffsetC,
        DynamicWaterObstacleSnapshot WaterObstacles);

    private struct CanopyShadeEvalCache
    {
        public bool HasCache;
        public Meter PosXMeters;
        public Meter PosZMeters;
        public int LocalCellsRevision;
        public int DayOfYearInt;
        public Fraction ShadeFrac;
    }

    private struct WindEvalCache
    {
        public bool HasCache;
        public Meter PosXMeters;
        public Meter PosZMeters;
        public int CellsRevision;
        public Fraction CanopyShadeFrac;
        public RockiesWeatherOverride Override;
        public RockiesWeatherRegime Regime;
        public Second SimTimeSeconds;
        public int SnowpackRevision;
        public int ResetRevision;
        public SpeedMps SynopticSpeedMps;
        public Fraction SynopticDirX;
        public Fraction SynopticDirZ;
        public Fraction CloudCoverFrac;
        public TempC BaseTempC;
        public LocalWindSample Sample;
    }

    private struct ObstacleEvalCache
    {
        public bool HasCache;
        public Meter PosXMeters;
        public Meter PosZMeters;
        public int CellsRevision;
        public int WaterObstacleRevision;
        public RockiesWeatherOverride Override;
        public Second SimTimeSeconds;
        public int SnowpackRevision;
        public int ResetRevision;
        public Meter FlatSweMeters;
        public List<MicroObstacle> Scratch;
    }

    private struct SnowSupportEvalCache
    {
        public bool HasSpatial;
        public Meter PosXMeters;
        public Meter PosZMeters;
        public int CellsRevision;
        public int WaterObstacleRevision;
        public RockiesWeatherOverride Override;
        public int SnowpackRevision;
        public int ResetRevision;
        public Meter FlatSweMeters;
        public Fraction CanopyShadeFrac;
        public Fraction SpringMeltFrac;
        public Second SimTimeSeconds;
        public Meter BaseSnowMeters;
        public Fraction TopoDriftFrac;
        public Fraction CanopyWellMultFrac;
        public Fraction ObsDriftMultFrac;
        public Fraction MaxWeaknessFrac;

        public bool HasEval;
        public TempC AirTempC;
        public Fraction EvalSpringMeltFrac;
        public MassKg BodyMassKg;
        public LoadKg PackKg;
        public LoadKg HandCarryKg;
        public LoadKg LoadKg;
        public SnowSupportSample Sample;
    }

    private struct PrecipEvalCache
    {
        public bool HasEval;
        public PrecipRateMmPerHour RateMmPerHour;
        public TempC AirTempC;
        public Fraction RelativeHumidityFrac;
        public SpeedMps WindSpeedMps;
        public Fraction TurbulenceFrac;
        public Meter SnowDepthMeters;
        public Fraction GraupelFrac;
        public PressureKpa StationPressureKpa;
        public Meter ElevationAslMeters;
        public PrecipitationDynamicsSample Sample;
    }

    private sealed class WeatherWindEvalCache
    {
        public int BedRevision;
        public int HydroRevision;
        public int InputRevision;
        public CanopyShadeEvalCache Canopy;
        public WindEvalCache Wind;
        public ObstacleEvalCache Obstacles;
        public SnowSupportEvalCache Snow;
        public PrecipEvalCache Precip;

        public WeatherWindEvalCache()
        {
            Wind.CellsRevision = -1;
            Wind.SnowpackRevision = -1;
            Wind.ResetRevision = -1;
            Obstacles.CellsRevision = -1;
            Obstacles.WaterObstacleRevision = -1;
            Obstacles.SnowpackRevision = -1;
            Obstacles.ResetRevision = -1;
            Obstacles.Scratch = new List<MicroObstacle>(64);
            Snow.CellsRevision = -1;
            Snow.WaterObstacleRevision = -1;
            Snow.SnowpackRevision = -1;
            Snow.ResetRevision = -1;
            Snow.TopoDriftFrac = Fraction.One;
            Snow.CanopyWellMultFrac = Fraction.One;
            Snow.ObsDriftMultFrac = Fraction.One;
        }

        // Partial attempts may update cache keys, never the committed cache.
        // Obstacle lists are replaced on a rebuild and otherwise read-only.
        public WeatherWindEvalCache Fork() => (WeatherWindEvalCache)MemberwiseClone();
    }

    private const int MaxTransientChurnRetries = 4;

    private readonly object _weatherSyncLock = new();
    private readonly object _weatherWorkerLock = new();
    private Thread? _weatherWorkerThread;
    private bool _weatherWorkerRunning;
    private volatile bool _weatherWorkerStop;
    private bool _weatherWorkerHasPending;
    private WeatherWindRequest _weatherPendingRequest;
    private ExceptionDispatchInfo? _weatherWorkerFault;
    private sealed record PendingPage(long X, long Z, Meter ObserverX, Meter ObserverZ);
    private sealed record PendingCoord(Meter XMeters, Meter ZMeters);
    private PendingPage? _pendingWeatherPage;
    private PendingCoord? _pendingPrepareCoord;
    private sealed record LocalReading(WeatherObservationKey Inputs, WeatherWindSnapshot Sample);
    private LocalReading? _preparedWeather;
    private StageBCoverageManager.PageRequiredException? _requestedPage;
    private int _weatherInputRevision;

    /// <summary>Public terrain page currently being prepared for a local observation.</summary>
    public (long X, long Z)? PendingWeatherPage =>
        Volatile.Read(ref _pendingWeatherPage) is { } p ? (p.X, p.Z) : null;

    // A completed observation establishes support for these inputs. It supplies
    // no cached heights or physiological state to a different simulation step.
    private sealed record WeatherObservationKey(
        Meter PosXMeters,
        Meter PosZMeters,
        int BedRevision,
        int HydroRevision,
        int ObstacleRevision,
        int ResetRevision,
        int SnowpackRevision,
        RockiesWeatherOverride Override,
        Second SimTimeSeconds,
        HourOfDay HourOfDay,
        int CellsRevision,
        int LocalCellsRevision,
        int CellFeatureRevision,
        int ResidentEcoCellMask,
        TerrainActivityKind ActivityKind,
        LoadKg HandCarryKg,
        LoadKg PackKg,
        MassKg BodyMassKg,
        TempDeltaC TemperatureOffsetC);

    private WeatherObservationKey BuildObservationKey(
        in WeatherWindRequest req,
        in RockiesWeatherModel.WeatherForecastHandle forecast)
    {
        Meter x = req.PosXMeters;
        Meter z = req.PosZMeters;
        CellCoord center = CellCoord.FromWorld(x, z);
        // Historical pages become visible independently of edits to live cells.
        int residentMask = 0;
        for (int dz = -1; dz <= 1; ++dz)
            for (int dx = -1; dx <= 1; ++dx)
                residentMask = (residentMask << 1) | (Terrain.HasEcohydrologyCell(center.CellX + dx, center.CellZ + dz) ? 1 : 0);

        return new WeatherObservationKey(
            x, z,
            Terrain.DynamicWater.BedRevision,
            Terrain.Unified2mHydrologyRevision,
            req.WaterObstacles.ObstacleRevision,
            forecast.ResetRevision,
            forecast.SnowpackRevision,
            forecast.Override,
            forecast.SimTimeSeconds,
            forecast.HourOfDay,
            Cells.Revision,
            ComputeLocal3x3CellRevision(x, z),
            Terrain.CellFeatureRevision,
            residentMask,
            req.ActivityKind,
            req.HandCarryKg,
            req.PackKg,
            req.BodyMassKg,
            req.WeatherTempOffsetC);
    }

    // Call under _weatherSyncLock. No page wait or weather mutation in this transaction.
    private bool TryObserveWeather(
        in WeatherWindRequest req,
        in RockiesWeatherModel.WeatherForecastHandle forecast,
        ref WeatherWindEvalCache cache,
        out WeatherWindSnapshot? sample,
        out StageBCoverageManager.PageRequiredException? missing,
        bool allowObstacleChurn = false)
    {
        sample = null;
        missing = null;
        using var read = new StageBCoverageManager.PublishedRead(Terrain.StageBCoverage);
        try
        {
            WeatherObservationKey inputs = BuildObservationKey(in req, in forecast);
            if (inputs.BedRevision != cache.BedRevision
                || inputs.HydroRevision != cache.HydroRevision
                || _weatherInputRevision != cache.InputRevision)
            {
                cache = new WeatherWindEvalCache
                {
                    BedRevision = inputs.BedRevision,
                    HydroRevision = inputs.HydroRevision,
                    InputRevision = _weatherInputRevision,
                };
            }

            WeatherWindSnapshot candidate = EvaluateWeatherWindSnapshot(in req, in forecast, cache);
            if (inputs.BedRevision != Terrain.DynamicWater.BedRevision
                || inputs.HydroRevision != Terrain.Unified2mHydrologyRevision
                || inputs.ObstacleRevision != Terrain.DynamicWater.ObstacleRevision)
            {
                cache = new WeatherWindEvalCache();
                bool onlyObstacleChurn = allowObstacleChurn
                    && inputs.BedRevision == Terrain.DynamicWater.BedRevision
                    && inputs.HydroRevision == Terrain.Unified2mHydrologyRevision;
                if (!onlyObstacleChurn)
                    return false;
                sample = candidate;
                return true;
            }

            sample = candidate;
            Volatile.Write(ref _preparedWeather, new LocalReading(inputs, candidate));
            return true;
        }
        catch (StageBCoverageManager.PageRequiredException page)
        {
            cache = new WeatherWindEvalCache();
            Volatile.Write(ref _preparedWeather, null);
            missing = page;
            return false;
        }
    }

    private bool IsWeatherWorkerBusyFor(Meter xMeters, Meter zMeters)
    {
        if (Volatile.Read(ref _pendingWeatherPage) is not null)
            return true;
        lock (_weatherWorkerLock)
        {
            if (_requestedPage is not null)
                return true;
            if (_weatherWorkerHasPending
                && _weatherPendingRequest.PosXMeters == xMeters
                && _weatherPendingRequest.PosZMeters == zMeters)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Check terrain support before committing time or an activity change.
    /// An exact miss queues real terrain work. Poll again while processing loading UI.
    /// </summary>
    public bool TryPrepareLocalWeather()
    {
        if (!UseDynamicWeather || !UseAsyncWeatherWindWorker) return true;
        Interlocked.Exchange(ref _weatherWorkerFault, null)?.Throw();
        if (!ResumeIntent()) return false;

        PendingCoord? blockedTarget = Volatile.Read(ref _pendingPrepareCoord);
        (Meter targetX, Meter targetZ) = blockedTarget is not null
            ? (blockedTarget.XMeters, blockedTarget.ZMeters)
            : ProjectedPositionMeters;

        if (IsWeatherWorkerBusyFor(targetX, targetZ))
            return false;

        if (!TryPrepareAt(targetX, targetZ, apply: blockedTarget is null, recordPendingCoordOnMiss: blockedTarget is not null))
            return false;

        if (blockedTarget is not null)
            Interlocked.CompareExchange(ref _pendingPrepareCoord, null, blockedTarget);
        return true;
    }

    private bool TryPrepareAt(Meter x, Meter z, bool apply, bool recordPendingCoordOnMiss = false)
    {
        for (int churnRetry = 0; churnRetry <= MaxTransientChurnRetries; churnRetry++)
        {
            WeatherWindRequest req = BuildWeatherWindRequest(x, z);
            RockiesWeatherModel.WeatherForecastHandle currentForecast = Weather.CaptureCurrentForecast();
            if (Volatile.Read(ref _preparedWeather) is { } ready
                && ready.Inputs == BuildObservationKey(in req, in currentForecast))
            {
                if (apply) ApplyWeatherWindSnapshot(ready.Sample);
                return true;
            }
            if (Volatile.Read(ref _pendingWeatherPage) is { } waiting
                && waiting.ObserverX == x && waiting.ObserverZ == z)
            {
                if (recordPendingCoordOnMiss)
                    Volatile.Write(ref _pendingPrepareCoord, new PendingCoord(x, z));
                return false;
            }

            StageBCoverageManager.PageRequiredException? missing;
            lock (_weatherSyncLock)
            {
                currentForecast = Weather.CaptureCurrentForecast();
                if (TryObserveWeather(in req, in currentForecast, ref _supportCache, out var sample, out missing,
                    allowObstacleChurn: churnRetry >= MaxTransientChurnRetries))
                {
                    if (apply) ApplyWeatherWindSnapshot(sample!);
                    return true;
                }
            }

            if (missing is not null)
            {
                if (recordPendingCoordOnMiss)
                    Volatile.Write(ref _pendingPrepareCoord, new PendingCoord(x, z));
                QueueWeather(in req, missing);
                return false;
            }
        }

        if (recordPendingCoordOnMiss)
            Volatile.Write(ref _pendingPrepareCoord, new PendingCoord(x, z));
        QueueWeather(BuildWeatherWindRequest(x, z), page: null);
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
        => Terrain.StageBCoverage.GetOrSolveL3Container(page.X, page.Z);

    /// <summary>True while the dedicated <c>Weather-Wind</c> background worker thread is active.</summary>
    public bool UseAsyncWeatherWindWorker { get; private set; }

    /// <summary>Thread-safely updates <see cref="Weather"/>.<see cref="RockiesWeatherModel.Override"/> under the weather synchronization lock.</summary>
    public void SetWeatherOverride(RockiesWeatherOverride weatherOverride)
    {
        lock (_weatherSyncLock)
        {
            Weather.Override = weatherOverride;
            ++_weatherInputRevision;
            Volatile.Write(ref _preparedWeather, null);
        }
    }

    /// <summary>Thread-safely resets <see cref="Weather"/> and synchronizes clock/state hour under the weather synchronization lock.</summary>
    public void ResetWeather(Fraction startDayOfYear, HourOfDay startHourOfDay)
    {
        lock (_weatherSyncLock)
        {
            Weather.Reset(startDayOfYear, startHourOfDay);
            Clock.HourOfDay = Weather.HourOfDay;
            State.HourOfDay = Weather.HourOfDay;
            ++_weatherInputRevision;
            Volatile.Write(ref _preparedWeather, null);
        }
    }

    /// <summary>Thread-safely sets the hour of day on <see cref="Weather"/> under the weather synchronization lock.</summary>
    public void SetWeatherHourOfDayWithinCurrentDay(HourOfDay targetHourOfDay)
    {
        lock (_weatherSyncLock)
        {
            Weather.SetHourOfDayWithinCurrentDay(targetHourOfDay);
            Clock.HourOfDay = Weather.HourOfDay;
            State.HourOfDay = Weather.HourOfDay;
            ++_weatherInputRevision;
            Volatile.Write(ref _preparedWeather, null);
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
            Volatile.Write(ref _pendingPrepareCoord, null);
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
    public void ShutdownAsyncWeatherWindWorker(bool rethrowFault = true)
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
        if (rethrowFault && fault is not null)
            fault.Throw();
    }

    /// <summary>Stops the async <c>Weather-Wind</c> background worker cleanly if active.</summary>
    public void Dispose() => ShutdownAsyncWeatherWindWorker(rethrowFault: false);

    private WeatherWindRequest BuildWeatherWindRequest(Meter posXMeters, Meter posZMeters)
        => new(
            posXMeters,
            posZMeters,
            _activityKind,
            _body.State.BodyMassKg,
            _packKg,
            _handCarryKg,
            WeatherTempOffsetC,
            Terrain.DynamicWater.SnapshotPlayerObstacles());

    private void ApplyWeatherWindSnapshot(WeatherWindSnapshot snap)
    {
        CurrentLocalWind = snap.LocalWind;
        CurrentMicroShelter = snap.MicroShelter;
        Environment = snap.Environment;
        CurrentSnowSupport = snap.SnowSupport;
        CurrentPrecipitation = snap.Precipitation;
        _lastAuthoritativeBaseSnowMeters = snap.BaseSnowDepthMeters;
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
                int churnRetries = 0;
                while (!Stopped())
                {
                    StageBCoverageManager.PageRequiredException? missing = required;
                    if (missing is null)
                    {
                        lock (_weatherSyncLock)
                        {
                            if (Stopped()) return;
                            RockiesWeatherModel.WeatherForecastHandle forecast = Weather.CaptureCurrentForecast();
                            if (TryObserveWeather(in req, in forecast, ref workerCache, out _, out missing,
                                allowObstacleChurn: churnRetries >= MaxTransientChurnRetries))
                                break;
                        }
                    }

                    required = null;
                    if (missing is null)
                    {
                        // Transient revision churn (not a missing page): refresh obstacle snapshot and retry cleanly.
                        if (++churnRetries > MaxTransientChurnRetries)
                            break;
                        req = req with { WaterObstacles = Terrain.DynamicWater.SnapshotPlayerObstacles() };
                        continue;
                    }

                    churnRetries = 0;
                    if (Stopped()) return;
                    var waiting = new PendingPage(missing.X, missing.Z, req.PosXMeters, req.PosZMeters);
                    Volatile.Write(ref _pendingWeatherPage, waiting);
                    try { AcquirePage(missing); }
                    finally { Interlocked.CompareExchange(ref _pendingWeatherPage, null, waiting); }

                    bool replacedRequest = false;
                    lock (_weatherWorkerLock)
                    {
                        if (Stopped()) return;
                        if (_weatherWorkerHasPending)
                        {
                            _weatherWorkerHasPending = false;
                            req = _weatherPendingRequest;
                            required = _requestedPage;
                            _requestedPage = null;
                            replacedRequest = true;
                        }
                    }
                    if (!replacedRequest)
                        req = req with { WaterObstacles = Terrain.DynamicWater.SnapshotPlayerObstacles() };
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
        (Meter x, Meter z) = ProjectedPositionMeters;
        WeatherWindRequest req = BuildWeatherWindRequest(x, z);
        RockiesWeatherModel.WeatherForecastHandle forecast = Weather.CaptureCurrentForecast();
        if (Volatile.Read(ref _preparedWeather) is { } ready
            && ready.Inputs == BuildObservationKey(in req, in forecast))
        {
            ApplyWeatherWindSnapshot(ready.Sample);
        }
        else
        {
            QueueWeather(in req);
        }
    }

    /// <summary>Evaluate the current local environment. A missing page is acquired outside
    /// the weather lock and only the observation is retried, never the clock or body step.</summary>
    public void ForceSyncDynamicEnvironmentNow()
    {
        if (!UseDynamicWeather) return;
        (Meter x, Meter z) = ProjectedPositionMeters;
        ObserveCurrentWeather(Second.Zero, x, z, wait: true);
    }

    private bool ObserveCurrentWeather(
        Second step,
        Meter x,
        Meter z,
        bool wait,
        bool recordPendingCoordOnMiss = false)
    {
        if (wait) Interlocked.Exchange(ref _weatherWorkerFault, null)?.Throw();
        else if (PendingWeatherPage.HasValue || Volatile.Read(ref _weatherWorkerFault) != null) return false;

        int churnRetries = 0;
        while (true)
        {
            WeatherWindRequest req = BuildWeatherWindRequest(x, z);
            StageBCoverageManager.PageRequiredException? missing = null;
            WeatherWindSnapshot? sample = null;
            lock (_weatherSyncLock)
            {
                WeatherWindEvalCache trial = (step == Second.Zero ? _supportCache : _mainEvalCache).Fork();
                bool OnForecast(RockiesWeatherModel.WeatherForecastHandle forecast)
                    => TryObserveWeather(in req, in forecast, ref trial, out sample, out missing,
                        allowObstacleChurn: churnRetries >= MaxTransientChurnRetries);

                if (Weather.TryAdvanceWithForecast(step, WeatherTempOffsetC, OnForecast))
                {
                    if (step == Second.Zero) _supportCache = trial;
                    else _mainEvalCache = trial;
                    ApplyWeatherWindSnapshot(sample!);
                    return true;
                }
            }

            if (missing is null)
            {
                // Transient hydrology/obstacle revision churn on already-resident pages: retry directly.
                churnRetries++;
                if (wait || churnRetries <= MaxTransientChurnRetries)
                    continue;
            }

            if (!wait)
            {
                if (recordPendingCoordOnMiss)
                    Volatile.Write(ref _pendingPrepareCoord, new PendingCoord(x, z));
                QueueWeather(in req, missing);
                return false;
            }

            if (missing is not null) AcquirePage(missing);
        }
    }

    private WeatherWindSnapshot EvaluateWeatherWindSnapshot(
        in WeatherWindRequest req,
        in RockiesWeatherModel.WeatherForecastHandle forecast,
        WeatherWindEvalCache cache)
    {
        Meter px = req.PosXMeters;
        Meter pz = req.PosZMeters;
        int local3x3Rev = ComputeLocal3x3CellRevision(px, pz);

        Terrain.SampleSite(px, pz, out Meter localElev, out _, out WaterSample water, out _);
        Meter elevAsl = Terrain.Geology.SampleEffectiveAslMeters(localElev);
        (Fraction dhdx, Fraction dhdz) = Terrain.GradientAt(px, pz);
        Fraction nx = -dhdx;
        Fraction ny = Fraction.One;
        Fraction nz = -dhdz;
        Fraction invLen = Fraction.One / (nx * nx + ny * ny + nz * nz).Sqrt();
        Fraction sunNx = nx * invLen;
        Fraction sunNy = ny * invLen;
        Fraction sunNz = nz * invLen;
        Fraction canopyShadeFrac = GetCachedLocalCanopyShadeFrac(
            ref cache.Canopy, px, pz, forecast.DayOfYear, local3x3Rev);

        // Single authoritative atmosphere evaluation for the candidate forecast instant (includes WeatherTempOffsetC).
        RockiesWeatherSample localSample = Weather.SampleAtForecast(
            in forecast, px, pz, elevAsl,
            out RockiesWeatherModel.ShortwaveRadiation shortwave,
            out SpeedMps gustedWindSpeedMps,
            out Fraction gustedWindDirXFrac,
            out Fraction gustedWindDirZFrac);

        (IrradianceWPerM2 directSlopeWPerM2, IrradianceWPerM2 diffuseSlopeWPerM2) =
            SolarGeometryAndIrradiance.ProjectShortwaveOntoSlope(
                shortwave.DirectNormalWPerM2,
                shortwave.DiffuseHorizontalWPerM2,
                shortwave.SunDirX,
                shortwave.SunDirY,
                shortwave.SunDirZ,
                sunNx,
                sunNy,
                sunNz);
        IrradianceWPerM2 globalHorizontalWPerM2 = shortwave.SunDirY > Fraction.Zero
            ? shortwave.DirectNormalWPerM2 * shortwave.SunDirY + shortwave.DiffuseHorizontalWPerM2
            : IrradianceWPerM2.Zero;
        IrradianceWPerM2 unmodulatedSlopeSolarWPerM2 = directSlopeWPerM2 + diffuseSlopeWPerM2;

        LocalWindSample localWind = EvaluateLocalWindIntoCache(
            ref cache.Wind, px, pz, canopyShadeFrac, local3x3Rev,
            in forecast, in localSample,
            gustedWindSpeedMps, gustedWindDirXFrac, gustedWindDirZFrac, unmodulatedSlopeSolarWPerM2);

        Meter flatSweSample = forecast.Override == RockiesWeatherOverride.Auto
            && Terrain.TrySampleWatershedSnowSweMeters(px, pz, out Meter wsFlatSwe)
                ? wsFlatSwe
                : Weather.SampleSnowSweAtForecast(in forecast, elevAsl, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero);

        UpdateObstacleCacheIfNeeded(
            ref cache.Obstacles, px, pz, req.WaterObstacles, in forecast, flatSweSample, local3x3Rev);

        // Evaluate drifted & shoreline-clipped snow surface depth BEFORE micro-shelter queryYMeters
        // so the observer's wind/solar sensor sits above the true local drifted snowpack surface.
        IrradianceWPerM2 approxSurfaceSolar = unmodulatedSlopeSolarWPerM2 * (Fraction.One - Fraction.Of(0.70) * canopyShadeFrac);
        Fraction approxSpringMeltFrac = ComputeSpringMeltFrac(localSample.AirTempC, approxSurfaceSolar);
        bool spatialUpdated = UpdateSnowSpatialCacheIfNeeded(
            ref cache.Snow, in req, in forecast,
            localElev, elevAsl, sunNx, sunNy, sunNz, in water, canopyShadeFrac,
            approxSpringMeltFrac, flatSweSample, local3x3Rev);
        Meter driftedSnowDepthMeters = ComputeCachedDriftedSnowDepthMeters(in cache.Snow);
        Meter queryYMeters = localElev + driftedSnowDepthMeters;

        Meter bodyHeightMeters = (req.ActivityKind == TerrainActivityKind.Sleeping || req.ActivityKind == TerrainActivityKind.Resting)
            ? Meter.Create(0.65)
            : Meter.Create(1.55);
        MicroShelterSample microShelter = MicroShelterField.Evaluate(
            px, queryYMeters, pz,
            bodyHeightMeters,
            localWind,
            shortwave.SunDirX, shortwave.SunDirY, shortwave.SunDirZ,
            cache.Obstacles.Scratch,
            skipTreeCanopyWind: true);

        IrradianceWPerM2 modulatedSolarWPerM2 = IrradianceWPerM2.Max(
            IrradianceWPerM2.Zero,
            directSlopeWPerM2 * microShelter.DirectSunTransmitFrac
                + diffuseSlopeWPerM2 * microShelter.SkyViewFactorFrac
                + globalHorizontalWPerM2 * microShelter.ReflectedSolarGainFrac);

        Fraction precipWettingFrac = RockiesWeatherModel.ComputeFabricWettingPrecipFrac(
            localSample.PrecipRateMmPerHour, localSample.RainFrac, localSample.GraupelFrac);
        EnvironmentState env = new()
        {
            AmbientTempC = localSample.AirTempC,
            WindSpeedMps = microShelter.EffectiveConvectiveWindMps,
            RelativeHumidityFrac = localSample.RelativeHumidityFrac,
            SolarRadiationWPerM2 = modulatedSolarWPerM2,
            PrecipitationFrac = precipWettingFrac,
            ElevationAslMeters = elevAsl,
            StationPressureOverrideKpa = localSample.StationPressureKpa,
        };

        Fraction springMeltFrac = ComputeSpringMeltFrac(env.AmbientTempC, modulatedSolarWPerM2);
        LoadKg totalLoadKg = req.PackKg + req.HandCarryKg;
        bool needSnowSupportEval = spatialUpdated
            || !cache.Snow.HasEval
            || env.AmbientTempC != cache.Snow.AirTempC
            || springMeltFrac != cache.Snow.EvalSpringMeltFrac
            || req.BodyMassKg != cache.Snow.BodyMassKg
            || req.PackKg != cache.Snow.PackKg
            || req.HandCarryKg != cache.Snow.HandCarryKg;
        SnowSupportSample snowSupport = needSnowSupportEval
            ? EvaluateSnowSupportFromSpatialCache(
                ref cache.Snow, forecast.DayOfYear, env.AmbientTempC, springMeltFrac,
                req.BodyMassKg, req.PackKg, req.HandCarryKg, totalLoadKg)
            : cache.Snow.Sample;

        PrecipitationDynamicsSample precipitation = EvaluatePrecipitationIntoCache(
            ref cache.Precip, in localSample, elevAsl,
            env.AmbientTempC, env.RelativeHumidityFrac,
            localWind.SpeedMps, microShelter.TurbulenceIntensityFrac, snowSupport.SnowDepthMeters);

        return new WeatherWindSnapshot(
            localWind,
            microShelter,
            env,
            snowSupport,
            precipitation,
            cache.Snow.BaseSnowMeters);
    }

    private LocalWindSample EvaluateLocalWindIntoCache(
        ref WindEvalCache wind,
        Meter px,
        Meter pz,
        Fraction canopyShadeFrac,
        int local3x3Rev,
        in RockiesWeatherModel.WeatherForecastHandle forecast,
        in RockiesWeatherSample localSample,
        SpeedMps gustedWindSpeedMps,
        Fraction gustedWindDirXFrac,
        Fraction gustedWindDirZFrac,
        IrradianceWPerM2 slopeSolarWPerM2)
    {
        Second simTime = forecast.SimTimeSeconds;
        Fraction windDx = (px - wind.PosXMeters).Meters();
        Fraction windDz = (pz - wind.PosZMeters).Meters();
        bool windWeatherReset = simTime < wind.SimTimeSeconds
            || forecast.ResetRevision != wind.ResetRevision
            || (simTime == wind.SimTimeSeconds && forecast.SnowpackRevision != wind.SnowpackRevision);

        bool needWindRecompute = !wind.HasCache
            || (windDx * windDx + windDz * windDz) >= Fraction.Of(1.50 * 1.50)
            || local3x3Rev != wind.CellsRevision
            || (canopyShadeFrac - wind.CanopyShadeFrac).Abs() > Fraction.Of(0.02)
            || forecast.Override != wind.Override
            || forecast.CurrentRegime != wind.Regime
            || windWeatherReset
            || (simTime - wind.SimTimeSeconds).Seconds().Abs() >= Fraction.Of(60.0)
            || (gustedWindSpeedMps - wind.SynopticSpeedMps).Mps().Abs() >= Fraction.Of(0.10)
            || (gustedWindDirXFrac * wind.SynopticDirX + gustedWindDirZFrac * wind.SynopticDirZ) < Fraction.Of(0.999)
            || (localSample.CloudCoverFrac - wind.CloudCoverFrac).Abs() >= Fraction.Of(0.03)
            || (localSample.AirTempC - wind.BaseTempC).Abs() >= Fraction.Of(0.5);

        if (needWindRecompute)
        {
            wind.Sample = RockiesWindField.SampleAtPrecomputedForcing(
                Terrain, px, pz,
                gustedWindSpeedMps, gustedWindDirXFrac, gustedWindDirZFrac,
                localSample.AirTempC, slopeSolarWPerM2, localSample.CloudCoverFrac, canopyShadeFrac);
            wind.HasCache = true;
            wind.PosXMeters = px;
            wind.PosZMeters = pz;
            wind.CellsRevision = local3x3Rev;
            wind.CanopyShadeFrac = canopyShadeFrac;
            wind.Override = forecast.Override;
            wind.Regime = forecast.CurrentRegime;
            wind.SimTimeSeconds = simTime;
            wind.SnowpackRevision = forecast.SnowpackRevision;
            wind.ResetRevision = forecast.ResetRevision;
            wind.SynopticSpeedMps = gustedWindSpeedMps;
            wind.SynopticDirX = gustedWindDirXFrac;
            wind.SynopticDirZ = gustedWindDirZFrac;
            wind.CloudCoverFrac = localSample.CloudCoverFrac;
            wind.BaseTempC = localSample.AirTempC;
        }

        return wind.Sample;
    }

    private void UpdateObstacleCacheIfNeeded(
        ref ObstacleEvalCache obs,
        Meter px,
        Meter pz,
        in DynamicWaterObstacleSnapshot waterObstacles,
        in RockiesWeatherModel.WeatherForecastHandle forecast,
        Meter flatSweSample,
        int local3x3Rev)
    {
        Second simTime = forecast.SimTimeSeconds;
        Fraction obsDx = (px - obs.PosXMeters).Meters();
        Fraction obsDz = (pz - obs.PosZMeters).Meters();
        int waterObsRev = waterObstacles.ObstacleRevision;
        bool obsWeatherReset = simTime < obs.SimTimeSeconds
            || forecast.ResetRevision != obs.ResetRevision
            || (simTime == obs.SimTimeSeconds && forecast.SnowpackRevision != obs.SnowpackRevision);

        bool needObsRecompute = !obs.HasCache
            || (obsDx * obsDx + obsDz * obsDz) >= Fraction.Of(2.50 * 2.50)
            || local3x3Rev != obs.CellsRevision
            || waterObsRev != obs.WaterObstacleRevision
            || forecast.Override != obs.Override
            || obsWeatherReset
            || (flatSweSample - obs.FlatSweMeters).Meters().Abs() >= Fraction.Of(0.005)
            || (simTime - obs.SimTimeSeconds).Seconds().Abs() >= Fraction.Of(300.0);

        if (!needObsRecompute)
            return;

        var list = new List<MicroObstacle>(64);
        Meter radius = Meter.Create(30.5);
        MicroShelterField.CollectWorldObstacles(Terrain, Cells, Weather, in forecast, px, pz, radius, list);
        AppendPlayerDynamicWaterObstacles(px, pz, radius, in forecast, in waterObstacles, list);
        obs.Scratch = list;
        obs.HasCache = true;
        obs.PosXMeters = px;
        obs.PosZMeters = pz;
        obs.CellsRevision = local3x3Rev;
        obs.WaterObstacleRevision = waterObsRev;
        obs.Override = forecast.Override;
        obs.SimTimeSeconds = simTime;
        obs.SnowpackRevision = forecast.SnowpackRevision;
        obs.ResetRevision = forecast.ResetRevision;
        obs.FlatSweMeters = flatSweSample;
    }

    private static PrecipitationDynamicsSample EvaluatePrecipitationIntoCache(
        ref PrecipEvalCache precip,
        in RockiesWeatherSample localSample,
        Meter elevAsl,
        TempC airTempC,
        Fraction rh,
        SpeedMps localWind,
        Fraction turbIntensity,
        Meter snowDepth)
    {
        PrecipRateMmPerHour precipRate = localSample.PrecipRateMmPerHour;
        Fraction graupelFrac = localSample.GraupelFrac;
        PressureKpa stationPressureKpa = localSample.StationPressureKpa;

        if (precip.HasEval
            && precipRate == precip.RateMmPerHour
            && airTempC == precip.AirTempC
            && rh == precip.RelativeHumidityFrac
            && localWind == precip.WindSpeedMps
            && turbIntensity == precip.TurbulenceFrac
            && snowDepth == precip.SnowDepthMeters
            && graupelFrac == precip.GraupelFrac
            && stationPressureKpa == precip.StationPressureKpa
            && elevAsl == precip.ElevationAslMeters)
            return precip.Sample;

        PrecipitationDynamicsSample evaluated = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: precipRate,
            airTempC: airTempC,
            relativeHumidityFrac: rh,
            localWindSpeedMps: localWind,
            turbulenceIntensityFrac: turbIntensity,
            groundSnowDepthMeters: snowDepth,
            graupelFrac: graupelFrac,
            stationPressureKpa: stationPressureKpa,
            elevationAslMeters: elevAsl);

        precip.HasEval = true;
        precip.RateMmPerHour = precipRate;
        precip.AirTempC = airTempC;
        precip.RelativeHumidityFrac = rh;
        precip.WindSpeedMps = localWind;
        precip.TurbulenceFrac = turbIntensity;
        precip.SnowDepthMeters = snowDepth;
        precip.GraupelFrac = graupelFrac;
        precip.StationPressureKpa = stationPressureKpa;
        precip.ElevationAslMeters = elevAsl;
        precip.Sample = evaluated;
        return evaluated;
    }

    private void AppendPlayerDynamicWaterObstacles(
        Meter centerXMeters,
        Meter centerZMeters,
        Meter searchRadiusMeters,
        in RockiesWeatherModel.WeatherForecastHandle forecast,
        in DynamicWaterObstacleSnapshot waterObstacles,
        List<MicroObstacle> destination)
    {
        DynamicWaterLogObstacle[] logs = waterObstacles.Logs;
        for (int i = 0; i < logs.Length; i++)
        {
            if (!DynamicWaterObstacleAdapter.TryProjectLogToBounds(
                    in logs[i], centerXMeters, centerZMeters, searchRadiusMeters,
                    out FeatureObstacleBounds bounds, out Meter bareBaseY))
                continue;

            Meter snowLiftM = SnowpackPhysics.ComputeAuthoritativeSnowSurfaceDepthAtForecastMeters(
                Terrain, Weather, in forecast, bounds.CenterXMeters, bounds.CenterZMeters, bareBaseY);
            destination.Add(new MicroObstacle(
                bounds.CenterXMeters,
                bounds.CenterZMeters,
                bareBaseY + snowLiftM,
                bounds.WidthMeters,
                bounds.LengthMeters,
                bounds.ExposedHeightMeters,
                bounds.ObsYawRadians,
                bounds.PorosityFrac,
                bounds.AlbedoFrac));
        }

        DynamicWaterBoulderObstacle[] boulders = waterObstacles.Boulders;
        for (int i = 0; i < boulders.Length; i++)
        {
            if (!DynamicWaterObstacleAdapter.TryProjectBoulderToBounds(
                    in boulders[i], centerXMeters, centerZMeters, searchRadiusMeters,
                    out FeatureObstacleBounds bounds, out Meter bareBaseY))
                continue;

            Meter snowLiftM = SnowpackPhysics.ComputeAuthoritativeSnowSurfaceDepthAtForecastMeters(
                Terrain, Weather, in forecast, bounds.CenterXMeters, bounds.CenterZMeters, bareBaseY);
            destination.Add(new MicroObstacle(
                bounds.CenterXMeters,
                bounds.CenterZMeters,
                bareBaseY + snowLiftM,
                bounds.WidthMeters,
                bounds.LengthMeters,
                bounds.ExposedHeightMeters,
                bounds.ObsYawRadians,
                bounds.PorosityFrac,
                bounds.AlbedoFrac));
        }
    }

    /// <summary>Estimates local canopy shade fraction [0, 1] at (<paramref name="xMeters"/>, <paramref name="zMeters"/>) from real cell-owned ecohydrology trees and committed cell features.</summary>
    public Fraction EstimateLocalCanopyShadeFracAt(Meter xMeters, Meter zMeters)
        => EstimateLocalCanopyShadeFrac(xMeters, zMeters, Weather.DayOfYear);

    private int ComputeLocal3x3CellRevision(Meter xMeters, Meter zMeters)
    {
        CellCoord center = CellCoord.FromWorld(xMeters, zMeters);
        unchecked
        {
            uint hash = 2166136261u;
            for (int cz = -1; cz <= 1; cz++)
            {
                for (int cx = -1; cx <= 1; cx++)
                {
                    int subX = center.CellX + cx;
                    int subZ = center.CellZ + cz;
                    var coord = new CellCoord(subX, subZ);
                    bool hasCell = Cells.TryGet(coord, out CellState? cell) && cell is not null;
                    bool hasEco = Terrain.HasEcohydrologyCell(subX, subZ);
                    uint slotTag = (uint)((cx + 1) | ((cz + 1) << 2) | (hasCell ? 16 : 0) | (hasEco ? 32 : 0));

                    hash = (hash ^ slotTag) * 16777619u;
                    if (hasCell)
                    {
                        hash = (hash ^ (uint)cell!.Version) * 16777619u;
                        hash = (hash ^ (uint)cell.EcoFeatureRevision) * 16777619u;
                    }
                    if (hasEco)
                    {
                        int ecoRev = Terrain.GetCellFeatures(subX, subZ, materializeIfCompacted: false).CellFeatureRevision;
                        hash = (hash ^ (uint)ecoRev) * 16777619u;
                    }
                }
            }
            return (int)hash;
        }
    }

    private Fraction GetCachedLocalCanopyShadeFrac(
        ref CanopyShadeEvalCache canopy,
        Meter xMeters,
        Meter zMeters,
        Fraction dayOfYear,
        int local3x3Rev)
    {
        int doyInt = dayOfYear.FloorToInt();
        Fraction dx = (xMeters - canopy.PosXMeters).Meters();
        Fraction dz = (zMeters - canopy.PosZMeters).Meters();
        if (canopy.HasCache
            && (dx * dx + dz * dz) < Fraction.Of(0.40 * 0.40)
            && local3x3Rev == canopy.LocalCellsRevision
            && doyInt == canopy.DayOfYearInt)
            return canopy.ShadeFrac;

        Fraction val = EstimateLocalCanopyShadeFrac(xMeters, zMeters, dayOfYear);
        canopy.HasCache = true;
        canopy.PosXMeters = xMeters;
        canopy.PosZMeters = zMeters;
        canopy.LocalCellsRevision = local3x3Rev;
        canopy.DayOfYearInt = doyInt;
        canopy.ShadeFrac = val;
        return val;
    }

    private Fraction EstimateLocalCanopyShadeFrac(Meter xMeters, Meter zMeters, Fraction dayOfYear)
    {
        LocalCanopySample canopy = SnowpackPhysics.EvaluateLocalCanopy(xMeters, zMeters, Cells, Terrain, dayOfYear);

        CellCoord center = CellCoord.FromWorld(xMeters, zMeters);
        bool hasLocalCell = Cells.TryGet(center, out CellState? cell) && cell is not null;
        if (hasLocalCell || Terrain.HasEcohydrologyCell(center.CellX, center.CellZ))
            return canopy.TotalShadeFrac.Limit01();

        // Fallback to emergent equilibrium woody LAI when the local L3 cell is not yet materialized.
        EcoCompactedCellSummary farSummary = Terrain.SampleFarCanopySummary(center.CellX, center.CellZ);
        LeafAreaIndex woodyLai = farSummary.ConiferLai + farSummary.AspenLai;
        Fraction farShade = woodyLai > LeafAreaIndex.Zero
            ? (Fraction.One - (-Fraction.Of(0.50) * woodyLai.Index()).Exp()).Limit01()
            : Fraction.Zero;
        return Fraction.Max(canopy.TotalShadeFrac, farShade).Limit01();
    }
}
