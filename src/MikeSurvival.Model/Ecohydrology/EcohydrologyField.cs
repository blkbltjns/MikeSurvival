using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace MikeSurvival.Model;

/// <summary>
/// 54 m unified cell ecohydrology field and two-way hydrology coupling engine
/// (design/ecohydrology-design.md):
/// - Rutter (1971) canopy rain interception
/// - Hedstrom &amp; Pomeroy (1998) / Pomeroy et al. (1998) snow interception, sublimation &amp; unloading
/// - Beer-Lambert shading into Hock (1999) snowmelt and Cionco (1978) wind attenuation
/// - Exact radiative energy conservation: sum(R_n,g) + R_n,soil == R_n,tot
/// - Jarvis-Stewart / Penman-Monteith multi-guild transpiration directly into SoilSaturationFrac
/// - Ritchie (1972) Stage-2 crusted bare-soil evaporation
/// - Wu et al. (1979) / Pollen &amp; Simon (2005) riparian root cohesion &amp; bank stability
/// - Midnight slow-ecology step: GDD_5 phenology, BIOME-BGC grass + curing, gap recruitment
/// - Distant-cell compaction, bit-exact deterministic re-materialization, and backward day-jump replay
/// </summary>
public sealed partial class EcohydrologyField : IDisposable
{
    private static readonly WorldSeconds SecondsPerDay = WorldSeconds.Seconds(86400.0);
    private static readonly WorldSeconds QuarterDaySeconds = WorldSeconds.Seconds(21600.0);
    private static readonly WorldSeconds MaxDryCrustDuration = WorldSeconds.Seconds(60.0 * 86400.0);
    private static readonly Fraction QuarterFrac = Fraction.Of(0.25);
    private static readonly Meter RainCapPerLaiMeters = Meter.Create(2.0e-4); // 0.2 mm / LAI (Rutter 1971)
    private static readonly LeafAreaIndex TinyLai = LeafAreaIndex.Of(1e-4);
    private static readonly TempC FreezingTempC = TempC.C(0.0);
    private static readonly TempDeltaC CanonicalDailyMinDropC = TempDeltaC.DeltaC(4.0);
    private static readonly Fraction DaysPerYear = Fraction.Of(365.0);
    private static readonly Fraction RefFreshSnowDensityFactor = Fraction.Of(0.8112); // Hedstrom-Pomeroy 0.27 + 46/85
    private static readonly Meter StemPlacementClearanceMeters = Meter.Create(0.5);

    private readonly ulong _worldSeed;
    private readonly Func<Meter, Meter, EcoSiteCondition> _siteSampler;
    private readonly Func<Meter, Meter, Meter, bool>? _stemPlacementFilter;
    private WorldTimeSeconds _waterYearStartWorldTime;
    private readonly int _spinupSteps;
    private EcoMetTickSampler _metSampler;
    private Func<Meter, Meter, Fraction>? _local2mSoilSaturationProvider;
    private Func<Meter, Meter, UnifiedCell2mClimateSummary>? _climateSummary2mProvider;
    private object? _climateSummary2mProviderIdentity;
    private EcoConvectiveLightningProvider? _convectiveLightningProvider;
    private readonly ConcurrentDictionary<(int SubX, int SubZ), EcohydrologySubCellState> _cells = new();
    private readonly Dictionary<(int SubX, int SubZ), List<PlayerFellingStamp>> _fellingStamps = new();
    private readonly Dictionary<(int SubX, int SubZ), List<PlayerStickPickupStamp>> _stickPickupStamps = new();
    private readonly Dictionary<(int SubX, int SubZ), List<EcoLightningStrikeStamp>> _lightningStrikeStamps = new();
    private readonly object _stampsLock = new();
    private readonly Dictionary<(int X, int Z), Initialization> _initializations = new();
    private int _configGeneration;
    internal EcoWindClimate? WindClimate { get; init; }
    private readonly ThreadLocal<EcoSpinupWorkspace> _threadWorkspace;
    private readonly ThreadLocal<List<EcoLightningStrikeStamp>> _lightningScheduleScratch = new(() => new List<EcoLightningStrikeStamp>(8));
    private int _globalCellFeatureRevision;
    private long _triggeredLightningSeq;

    public ulong WorldSeed => _worldSeed;

    public WorldTimeSeconds WaterYearStartWorldTime
    {
        get
        {
            lock (_initializations)
                return _waterYearStartWorldTime;
        }
    }

    public int GlobalCellFeatureRevision => Volatile.Read(ref _globalCellFeatureRevision);
    public Func<Meter, Meter, Fraction>? Local2mSoilSaturationProvider => Volatile.Read(ref _local2mSoilSaturationProvider);
    public Func<Meter, Meter, UnifiedCell2mClimateSummary>? ClimateSummary2mProvider => Volatile.Read(ref _climateSummary2mProvider);

    public EcohydrologyField(
        ulong worldSeed,
        Func<Meter, Meter, EcoSiteCondition> siteSampler,
        WorldTimeSeconds? waterYearStartWorldTime = null,
        int spinupSteps = EcohydrologySpinupEngine.DefaultSpinupSteps,
        EcoMetTickSampler? metSampler = null,
        Func<Meter, Meter, Meter, bool>? stemPlacementFilter = null,
        Func<Meter, Meter, Fraction>? local2mSoilSaturationProvider = null,
        Func<Meter, Meter, UnifiedCell2mClimateSummary>? climateSummary2mProvider = null,
        EcoConvectiveLightningProvider? convectiveLightningProvider = null)
    {
        if (spinupSteps < 1 || spinupSteps > EcohydrologySpinupEngine.MaxSpinupSteps)
            throw new ArgumentOutOfRangeException(nameof(spinupSteps), "Spin-up steps must be between 1 and 300.");

        _worldSeed = worldSeed;
        _threadWorkspace = new(() => new EcoSpinupWorkspace { WindClimate = WindClimate });
        _siteSampler = siteSampler ?? throw new ArgumentNullException(nameof(siteSampler));
        _stemPlacementFilter = stemPlacementFilter;
        _local2mSoilSaturationProvider = local2mSoilSaturationProvider;
        _climateSummary2mProvider = climateSummary2mProvider;
        _convectiveLightningProvider = convectiveLightningProvider;
        _waterYearStartWorldTime = waterYearStartWorldTime ?? EcohydrologySpinupEngine.DefaultWaterYearStartWorldTime;
        _spinupSteps = spinupSteps;
        _metSampler = metSampler ?? EcoClimatePhysics.SampleDeterministicTick;
    }

    public void Dispose()
    {
        _threadWorkspace.Dispose();
        _lightningScheduleScratch.Dispose();
    }

    internal EcoBaselineWindow? HistoricalWindow { get; init; }

    public bool HasCell(int subX, int subZ) => _cells.ContainsKey((subX, subZ))
        || HistoricalWindow?.TrySummary(subX, subZ, out _) == true;

    internal bool TryGetCellSoilSaturationFrac(int subX, int subZ, out Fraction soilSaturationFrac)
    {
        if (_cells.TryGetValue((subX, subZ), out EcohydrologySubCellState? cell))
        {
            lock (cell)
            {
                soilSaturationFrac = cell.SoilSaturationFrac;
                return true;
            }
        }
        if (HistoricalWindow is { } window && window.TryGetInitialSoilSaturation(subX, subZ, out soilSaturationFrac))
            return true;

        soilSaturationFrac = Fraction.Zero;
        return false;
    }

    /// <summary>Aligns water-year anchor, meteorological sampler, and convective lightning provider with an attached <see cref="RockiesWeatherModel"/>.</summary>
    public void ReanchorWeather(
        WorldTimeSeconds waterYearStartWorldTime,
        EcoMetTickSampler? metSampler = null,
        EcoConvectiveLightningProvider? convectiveLightningProvider = null)
    {
        bool changed;
        List<IDisposable>? detachedSectors = null;
        lock (_initializations)
        {
            changed = _waterYearStartWorldTime != waterYearStartWorldTime;
            _waterYearStartWorldTime = waterYearStartWorldTime;
            if (metSampler is not null)
                Volatile.Write(ref _metSampler, metSampler);
            if (convectiveLightningProvider is not null)
                Volatile.Write(ref _convectiveLightningProvider, convectiveLightningProvider);
            if (changed)
            {
                _initializations.Clear();
                _cells.Clear();
                Interlocked.Increment(ref _configGeneration);
                detachedSectors = HistoricalWindow?.DetachSectorsForDisposal();
            }
        }
        if (changed)
        {
            EcoBaselineWindow.DisposeDetachedSectors(detachedSectors);
            Interlocked.Increment(ref _globalCellFeatureRevision);
        }
    }

    /// <summary>
    /// Registers an optional exact 2 m soil saturation provider for live daily slow ecology
    /// (<see cref="EcoTree"/>, <see cref="EcoFallenLog"/>, <see cref="EcoStick"/>, recruitment) and
    /// <see cref="SampleLocalGrassMoistureAndCuringFrac"/>. Cell-wide herbaceous curing in daily slow ecology
    /// and deterministic <see cref="ReplayToWorldTime"/> still use the cell's 54 m hydrology column unless a
    /// caller explicitly passes a provider.
    /// </summary>
    public void SetLocal2mSoilSaturationProvider(Func<Meter, Meter, Fraction>? provider)
        => Volatile.Write(ref _local2mSoilSaturationProvider, provider);

    /// <summary>
    /// Registers an optional 1-climate-year 2 m climate summary provider driving 300-year
    /// <see cref="EcohydrologySpinupEngine"/> site moisture, snow-free length, and standing-water exclusion.
    /// When the provider or <paramref name="providerIdentity"/> changes, clears cached cells and in-flight
    /// baselines atomically with <see cref="HistoricalWindow"/> invalidation and increments
    /// <see cref="GlobalCellFeatureRevision"/>.
    /// </summary>
    public void SetClimateSummary2mProvider(
        Func<Meter, Meter, UnifiedCell2mClimateSummary>? provider,
        object? providerIdentity = null)
    {
        bool changed;
        List<IDisposable>? detachedSectors = null;
        lock (_initializations)
        {
            object? nextIdentity = provider is null ? null : providerIdentity;
            changed = !Equals(_climateSummary2mProvider, provider)
                || !ReferenceEquals(_climateSummary2mProviderIdentity, nextIdentity);
            if (changed)
            {
                Volatile.Write(ref _climateSummary2mProvider, provider);
                _climateSummary2mProviderIdentity = nextIdentity;
                _initializations.Clear();
                _cells.Clear();
                Interlocked.Increment(ref _configGeneration);
                detachedSectors = HistoricalWindow?.DetachSectorsForDisposal();
            }
        }
        if (changed)
        {
            EcoBaselineWindow.DisposeDetachedSectors(detachedSectors);
            Interlocked.Increment(ref _globalCellFeatureRevision);
        }
    }

    private (WorldTimeSeconds WyStart, EcoMetTickSampler MetSampler, Func<Meter, Meter, UnifiedCell2mClimateSummary>? ClimateProvider, int ConfigGeneration) SnapshotConfig()
    {
        lock (_initializations)
        {
            return (
                _waterYearStartWorldTime,
                Volatile.Read(ref _metSampler),
                Volatile.Read(ref _climateSummary2mProvider),
                Volatile.Read(ref _configGeneration));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction SampleLocalSoilSat(
        Meter xMeters,
        Meter zMeters,
        Func<Meter, Meter, Fraction>? local2mProvider,
        Fraction fallbackCellSat)
        => local2mProvider is not null ? local2mProvider(xMeters, zMeters).Limit01() : fallbackCellSat;

    /// <summary>
    /// Samples exact 2 m local herbaceous/grass soil moisture, Feddes drought stress, and effective
    /// local curing fraction at <c>(xMeters, zMeters)</c> within <paramref name="cell"/>.
    /// </summary>
    public Fraction SampleLocalGrassMoistureAndCuringFrac(
        EcohydrologySubCellState cell,
        Meter xMeters,
        Meter zMeters,
        out Fraction localSoilSatFrac,
        out Fraction localGrassDroughtStressFrac)
    {
        if (cell is null) throw new ArgumentNullException(nameof(cell));
        Fraction fallbackSat;
        Meter regolithDepthMeters;
        Fraction baseCuringFrac;
        lock (cell)
        {
            fallbackSat = cell.SoilSaturationFrac;
            regolithDepthMeters = cell.RegolithDepthMeters;
            baseCuringFrac = cell.GrassCuringFrac;
        }
        localSoilSatFrac = SampleLocalSoilSat(xMeters, zMeters, Volatile.Read(ref _local2mSoilSaturationProvider), fallbackSat);
        Meter localWaterTableMeters = EcohydrologySubCellState.ComputeWaterTableDepthMeters(regolithDepthMeters, localSoilSatFrac);
        ref readonly EcoGuildSpec grassSpec = ref EcoGuildCatalog.Specs[(int)PlantGuild.MeadowGrass];
        Fraction fTheta = EcoGuildCatalog.FeddesMoisture(in grassSpec, localSoilSatFrac, regolithDepthMeters, localWaterTableMeters);
        localGrassDroughtStressFrac = (Fraction.One - fTheta).Limit01();
        return Fraction.Max(baseCuringFrac, localGrassDroughtStressFrac * Fraction.Of(0.85)).Limit01();
    }

    /// <summary>
    /// Builds the canonical daily <see cref="EcoMetTick"/> from a 4-quarter averaged
    /// <see cref="WatershedWeatherForcing"/> so stay-present midnight stepping, late materialization,
    /// and compacted replay share identical thermodynamics and <c>DailyMinTempC = AirTempC - 4 °C</c>.
    /// </summary>
    public static EcoMetTick BuildDailyEcoMetTickFromForcing(
        in EcoSiteCondition site,
        in WatershedWeatherForcing forcing,
        int dayOfYear,
        WorldSeconds? durationSeconds = null)
    {
        WorldSeconds duration = durationSeconds ?? SecondsPerDay;
        PressureKpa es = EcoClimatePhysics.SatVaporPressure(forcing.AirTempC);
        PressureKpa vpd = es * (Fraction.One - forcing.RelativeHumidityFrac.Limit01());
        PressureKpa pressure = forcing.StationPressureKpa ?? EcoClimatePhysics.BarometricPressure(site.ElevationMeters);
        Meter rainM = forcing.RainRateMps * duration;
        Meter snowM = forcing.SnowSweRateMps * duration;
        return new EcoMetTick(
            dayOfYear: dayOfYear,
            airTempC: forcing.AirTempC,
            dailyMinTempC: forcing.AirTempC - CanonicalDailyMinDropC,
            solarOpenWPerM2: forcing.SolarIrradianceWPerM2,
            relativeHumidityFrac: forcing.RelativeHumidityFrac,
            vpdKpa: vpd,
            barometricPressureKpa: pressure,
            openWindSpeedMps: forcing.WindSpeedMps,
            rainDepthMeters: rainM,
            snowSweDepthMeters: snowM,
            durationSeconds: duration,
            windYawRadians: forcing.WindYawRadians);
    }

    /// <summary>
    /// Samples the canonical daily <see cref="EcoMetTick"/> for <paramref name="dayStart"/> so
    /// <see cref="ReplayToWorldTime"/> and live thunderstorm polling produce bit-identical daily forcing
    /// while preserving any custom sampler's <see cref="EcoMetTick.DailyMinTempC"/>.
    /// </summary>
    public static EcoMetTick SampleCanonicalDailyMet(
        EcoMetTickSampler sampler,
        ulong worldSeed,
        WorldTimeSeconds dayStart,
        in EcoSiteCondition site,
        bool drySummerSpell = false)
    {
        if (sampler is null) throw new ArgumentNullException(nameof(sampler));
        return sampler(worldSeed, dayStart, SecondsPerDay, in site, drySummerSpell);
    }

    /// <summary>
    /// Creates an <see cref="EcoMetTickSampler"/> adapter backed by <see cref="RockiesWeatherModel.SampleAt(Meter, Meter, Meter, WorldTimeSeconds)"/>
    /// using the canonical 4-quarter diurnal quadrature (<c>+3h, +9h, +15h, +21h</c>) on daily ticks
    /// and sampling at <see cref="EcoSiteCondition.WorldXMeters"/>/<see cref="EcoSiteCondition.WorldZMeters"/> when populated.
    /// </summary>
    public static EcoMetTickSampler CreateRockiesWeatherSampler(
        RockiesWeatherModel weatherModel,
        Meter xMeters,
        Meter zMeters)
    {
        if (weatherModel is null) throw new ArgumentNullException(nameof(weatherModel));
        Fraction half = Fraction.Of(0.5);
        Fraction onePointFive = Fraction.Of(1.5);
        Fraction twoPointFive = Fraction.Of(2.5);
        Fraction threePointFive = Fraction.Of(3.5);
        return (ulong _, WorldTimeSeconds worldTime, WorldSeconds dt, in EcoSiteCondition site, bool _) =>
        {
            Fraction startTotalDays = WatershedWeatherSamplers.ComputeImmutableStartTotalDays(weatherModel);
            Fraction absDays = startTotalDays + worldTime.Days();
            long yearIdx = (absDays / DaysPerYear).FloorToLong();
            Fraction daysInYear = absDays - Fraction.Of(yearIdx) * DaysPerYear;
            int doy = Math.Clamp(daysInYear.FloorToInt() + 1, 1, 365);

            bool hasSiteCoords = site.HasWorldCoords;
            Meter sampleX = hasSiteCoords ? site.WorldXMeters : xMeters;
            Meter sampleZ = hasSiteCoords ? site.WorldZMeters : zMeters;

            if (dt >= SecondsPerDay)
            {
                WorldSeconds qDt = dt * QuarterFrac;
                RockiesWeatherSample s0 = weatherModel.SampleAt(sampleX, sampleZ, site.ElevationMeters, worldTime + qDt * half);
                RockiesWeatherSample s1 = weatherModel.SampleAt(sampleX, sampleZ, site.ElevationMeters, worldTime + qDt * onePointFive);
                RockiesWeatherSample s2 = weatherModel.SampleAt(sampleX, sampleZ, site.ElevationMeters, worldTime + qDt * twoPointFive);
                RockiesWeatherSample s3 = weatherModel.SampleAt(sampleX, sampleZ, site.ElevationMeters, worldTime + qDt * threePointFive);

                WatershedWeatherForcing f0 = WatershedWeatherForcing.FromRockiesSample(in s0);
                WatershedWeatherForcing f1 = WatershedWeatherForcing.FromRockiesSample(in s1);
                WatershedWeatherForcing f2 = WatershedWeatherForcing.FromRockiesSample(in s2);
                WatershedWeatherForcing f3 = WatershedWeatherForcing.FromRockiesSample(in s3);
                WatershedWeatherForcing avgForcing = WatershedWeatherForcing.AverageFourQuarters(in f0, in f1, in f2, in f3);

                return BuildDailyEcoMetTickFromForcing(in site, in avgForcing, doy, dt);
            }

            RockiesWeatherSample sample = weatherModel.SampleAt(sampleX, sampleZ, site.ElevationMeters, worldTime + dt * half);
            return EcoMetTick.FromWeatherSample(
                in sample,
                dayOfYear: doy,
                dailyMinTempC: sample.AirTempC - CanonicalDailyMinDropC,
                elevationAslMeters: site.ElevationMeters,
                durationSeconds: dt);
        };
    }

    // Share the physical initialization across background and foreground work.
    // Lazy lets the first consumer start it, even if that is a foreground request.
    // Keep it indexed until publication so a delayed writer cannot start a second spin.
    internal sealed class Initialization
    {
        internal readonly Lazy<Prepared> Result;
        internal int Users;
        internal Initialization(Func<Prepared> load) => Result = new Lazy<Prepared>(load);
    }

    // Capture the frozen population and summary before the live cell can be edited.
    internal sealed class Prepared
    {
        internal readonly EcohydrologySubCellState Cell;
        internal readonly EcoSpinupBaseline Baseline;
        internal readonly EcoCompactedCellSummary Summary;
        internal Prepared(EcohydrologySubCellState cell)
        {
            Cell = cell;
            Baseline = cell.Baseline ?? throw new InvalidOperationException("Missing historical baseline.");
            Summary = cell.ToCompactedSummary();
        }
    }

    internal Initialization? Acquire((int X, int Z) page, out EcohydrologySubCellState? live)
    {
        lock (_initializations)
        {
            if (_cells.TryGetValue(page, out live)) return null;
            if (!_initializations.TryGetValue(page, out var job))
            {
                WorldTimeSeconds wyStart = _waterYearStartWorldTime;
                Func<Meter, Meter, UnifiedCell2mClimateSummary>? climateProvider = Volatile.Read(ref _climateSummary2mProvider);
                job = new Initialization(() => new Prepared(HistoricalWindow?.Restore(page.X, page.Z)
                    ?? SpinBaseline(page.X, page.Z, wyStart, climateProvider)));
                _initializations.Add(page, job);
            }
            job.Users++;
            return job;
        }
    }

    internal void Release((int X, int Z) page, Initialization job)
    {
        lock (_initializations)
            if (--job.Users == 0 && _initializations.TryGetValue(page, out var current) && current == job)
                _initializations.Remove(page);
    }

    /// <summary>Obtain the live cell, promoting the exact prepared page or its one in-flight initialization.</summary>
    public EcohydrologySubCellState GetOrSpinUpCell(int subX, int subZ)
    {
        var page = (subX, subZ);
        if (_cells.TryGetValue(page, out var hit)) return hit;
        while (true)
        {
            var job = Acquire(page, out var live);
            if (job == null) return live!;
            try
            {
                var result = job.Result.Value;
                lock (_initializations)
                    if (_initializations.TryGetValue(page, out var current) && current == job)
                        return _cells.GetOrAdd(page, result.Cell);
            }
            finally { Release(page, job); }
        }
    }

    private EcohydrologySubCellState SpinBaseline(
        int subX,
        int subZ,
        WorldTimeSeconds wyStart,
        Func<Meter, Meter, UnifiedCell2mClimateSummary>? climateProvider)
    {
        var cell = EcohydrologySpinupEngine.SpinUpCell(
            _worldSeed, subX, subZ, _siteSampler, _threadWorkspace.Value, _spinupSteps, wyStart,
            climateProvider);
        ApplyStemPlacementFilter(cell);
        return cell;
    }

    /// <summary>Compacts a distant cell outside the render horizon to its summary struct.</summary>
    public bool CompactCell(int subX, int subZ)
    {
        var key = (subX, subZ);
        while (true)
        {
            if (!_cells.TryGetValue(key, out EcohydrologySubCellState? cell))
                return false;
            lock (cell)
            {
                if (!_cells.TryGetValue(key, out EcohydrologySubCellState? current) || !ReferenceEquals(current, cell))
                    continue;
                cell.CompactForDistantStorage();
                return true;
            }
        }
    }

    /// <summary>
    /// Acquires <c>lock (cell)</c> on the current materialized <see cref="EcohydrologySubCellState"/>
    /// for <c>(subX, subZ)</c>, retrying transparently if a concurrent compaction or replacement raced.
    /// </summary>
    private T WithMaterializedCellLock<T>(
        int subX,
        int subZ,
        Func<EcohydrologySubCellState, T> action,
        bool drySummerSpell = false,
        bool groundwaterBuffered = false,
        EcoMetTickSampler? metSampler = null)
    {
        var key = (subX, subZ);
        while (true)
        {
            EcohydrologySubCellState cell = EnsureMaterialized(subX, subZ, drySummerSpell, groundwaterBuffered, metSampler);
            lock (cell)
            {
                if (cell.IsCompacted
                    || !_cells.TryGetValue(key, out EcohydrologySubCellState? cur)
                    || !ReferenceEquals(cur, cell))
                {
                    continue;
                }
                return action(cell);
            }
        }
    }

    /// <summary>
    /// Returns the clean read-only cell feature and ecohydrology coupling view for
    /// hydrology, dynamic water, wind shelter, and terrain streaming.
    /// </summary>
    public EcoCellFeaturesView GetCellFeatures(int subX, int subZ, bool materializeIfCompacted = true)
    {
        if (!materializeIfCompacted)
        {
            EcohydrologySubCellState cell = GetOrSpinUpCell(subX, subZ);
            lock (cell)
                return cell.CreateFeaturesView();
        }

        return WithMaterializedCellLock(subX, subZ, static cell => cell.CreateFeaturesView());
    }

    /// <summary>
    /// Returns the compacted/live canopy summary for an already-instantiated 54 m forest cell without
    /// spinning up or re-materializing distant cells (O(1), zero allocations).
    /// </summary>
    public bool TryGetCellSummary(int subX, int subZ, out EcoCompactedCellSummary summary)
    {
        if (!_cells.TryGetValue((subX, subZ), out EcohydrologySubCellState? cell))
        {
            summary = default;
            return HistoricalWindow?.TrySummary(subX, subZ, out summary) == true;
        }
        lock (cell)
        {
            summary = cell.CompactedSummary ?? cell.ToCompactedSummary();
            return true;
        }
    }

    /// <summary>
    /// Adapter matching <see cref="SubCellVegetationCouplingProvider"/> so unified 2 m hydrology
    /// reads live LAI, transmittance, wind attenuation, canopy conductance, and <see cref="EcohydrologySubCellState.TimeSinceRainSeconds"/>
    /// without split-brain soil water.
    /// </summary>
    public SubCellVegetationCoupling GetVegetationCoupling(
        int worldSubX,
        int worldSubZ,
        WorldTimeSeconds tickStartTime,
        Fraction soilSaturationFrac)
    {
        EcohydrologySubCellState cell = GetOrSpinUpCell(worldSubX, worldSubZ);
        lock (cell)
            return CreateVegetationCoupling(cell, soilSaturationFrac);
    }

    /// <summary>
    /// Builds a <see cref="SubCellVegetationCoupling"/> snapshot from a single 54 m forest cell
    /// so external 2 m hydrology remains the sole soil-water/SWE authority.
    /// </summary>
    public static SubCellVegetationCoupling CreateVegetationCoupling(
        EcohydrologySubCellState cell,
        Fraction? externalSoilSaturationFrac = null)
    {
        if (cell is null) throw new ArgumentNullException(nameof(cell));

        LeafAreaIndex overstoryLai = cell.ConiferLai + cell.AspenLai;
        LeafAreaIndex understoryLai = cell.GuildLai[(int)PlantGuild.RiparianShrub]
            + cell.GuildLai[(int)PlantGuild.DryShrub]
            + cell.GrassLai;
        LeafAreaIndex activeLai = cell.ActiveTranspirationLai;

        Fraction soilSatFrac = (externalSoilSaturationFrac ?? cell.SoilSaturationFrac).Limit01();
        Meter waterTableDepthMeters = EcohydrologySubCellState.ComputeWaterTableDepthMeters(cell.RegolithDepthMeters, soilSatFrac);

        ConductanceMps canopyCond = ConductanceMps.Zero;
        ReadOnlySpan<EcoGuildSpec> specs = EcoGuildCatalog.Specs;
        for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
        {
            LeafAreaIndex laiAct = cell.GuildLaiActive[g];
            if (laiAct <= TinyLai) continue;
            ref readonly EcoGuildSpec sp = ref specs[g];
            Fraction fTheta = EcoGuildCatalog.FeddesMoisture(in sp, soilSatFrac, cell.RegolithDepthMeters, waterTableDepthMeters);
            if (fTheta <= Fraction.Zero) continue;
            canopyCond = canopyCond + sp.GsMaxMps * (laiAct.Index() * fTheta);
        }

        return new SubCellVegetationCoupling(
            overstoryLai: overstoryLai,
            understoryLai: understoryLai,
            activeTranspirationLai: activeLai,
            overstoryCoverFrac: (Fraction.One - cell.WoodyTransmittanceFrac).Limit01(),
            canopyInterceptionFrac: (Fraction.One - cell.CanopyTransmittanceFrac).Limit01(),
            canopyTransmittanceFrac: cell.CanopyTransmittanceFrac,
            groundWindMultiplierFrac: cell.SubCanopyWindAttenuationFrac,
            bareGroundFrac: cell.CanopyTransmittanceFrac,
            rainInterceptionCapacityMeters: RainCapPerLaiMeters * cell.TotalLiveLai.Index(),
            snowInterceptionCapacityMeters: cell.SnowCapBaseImaxMeters * RefFreshSnowDensityFactor,
            canopyConductanceMps: canopyCond,
            timeSinceRainSeconds: cell.TimeSinceRainSeconds);
    }

    /// <summary>
    /// Synchronizes external authoritative soil saturation, ground SWE, and dry-crust duration from
    /// unified 2 m hydrology into <paramref name="cell"/> prior to running
    /// <see cref="StepDailySlowEcology"/> so slow ecology responds to coupled watershed hydrology
    /// with zero split-brain water state.
    /// </summary>
    public static void SyncExternalHydrology(
        EcohydrologySubCellState cell,
        Fraction soilSaturationFrac,
        Meter groundSweMeters,
        WorldSeconds timeSinceRainSeconds)
    {
        if (cell is null) throw new ArgumentNullException(nameof(cell));
        Fraction clampedSat = soilSaturationFrac.Limit01();
        cell.SubsurfaceWaterMeters = cell.RegolithDepthMeters * (EcohydrologySubCellState.SoilPorosityFrac * clampedSat);
        cell.GroundSweMeters = Meter.Max(Meter.Zero, groundSweMeters);
        cell.TimeSinceRainSeconds = WorldSeconds.Min(MaxDryCrustDuration, timeSinceRainSeconds);
    }

    private void ApplyStemPlacementFilter(EcohydrologySubCellState cell)
    {
        Func<Meter, Meter, Meter, bool>? filter = _stemPlacementFilter;
        if (filter is null || cell.IsCompacted)
            return;

        bool changed = false;
        Fraction[]? treeStress = cell.TreeDroughtStress;
        if (FilterStems(cell.Trees, static t => (t.XMeters, t.ZMeters), filter, StemPlacementClearanceMeters, out EcoTree[] filteredTrees, ref treeStress))
        {
            cell.Trees = filteredTrees;
            cell.TreeDroughtStress = treeStress;
            changed = true;
        }

        Fraction[]? noShrubStress = null;
        if (FilterStems(cell.Shrubs, static s => (s.XMeters, s.ZMeters), filter, StemPlacementClearanceMeters, out EcoShrubPatch[] filteredShrubs, ref noShrubStress))
        {
            cell.Shrubs = filteredShrubs;
            changed = true;
        }

        if (changed)
        {
            if (cell.Baseline is EcoSpinupBaseline b)
            {
                cell.Baseline = new EcoSpinupBaseline(
                    trees: cell.Trees is null ? Array.Empty<EcoTree>() : (EcoTree[])cell.Trees.Clone(),
                    shrubs: cell.Shrubs is null ? Array.Empty<EcoShrubPatch>() : (EcoShrubPatch[])cell.Shrubs.Clone(),
                    fallenLogs: b.FallenLogs,
                    sticks: b.Sticks,
                    stumps: b.Stumps,
                    grassLiveBiomassKgPerM2: b.GrassLiveBiomassKgPerM2,
                    grassCuredBiomassKgPerM2: b.GrassCuredBiomassKgPerM2,
                    grassCuringFrac: b.GrassCuringFrac,
                    initialSoilSaturationFrac: b.InitialSoilSaturationFrac,
                    regolithDepthMeters: b.RegolithDepthMeters,
                    waterYearStartWorldTime: b.WaterYearStartWorldTime,
                    coreSiteCondition: b.CoreSiteCondition);
            }
            RecomputeAggregates(cell);
        }
    }

    private static bool FilterStems<T>(
        T[]? stems,
        Func<T, (Meter XMeters, Meter ZMeters)> getPosition,
        Func<Meter, Meter, Meter, bool> filter,
        Meter clearance,
        out T[] filtered,
        ref Fraction[]? alignedStress)
    {
        filtered = stems ?? Array.Empty<T>();
        if (stems is null || stems.Length == 0)
            return false;

        Span<bool> keepMask = stems.Length <= 512 ? stackalloc bool[stems.Length] : new bool[stems.Length];
        int keep = 0;
        for (int i = 0; i < stems.Length; i++)
        {
            (Meter x, Meter z) = getPosition(stems[i]);
            bool ok = filter(x, z, clearance);
            keepMask[i] = ok;
            if (ok) keep++;
        }
        if (keep == stems.Length)
            return false;

        filtered = keep == 0 ? Array.Empty<T>() : new T[keep];
        bool filterStress = alignedStress is not null && alignedStress.Length == stems.Length;
        Fraction[]? nextStress = filterStress ? (keep == 0 ? Array.Empty<Fraction>() : new Fraction[keep]) : alignedStress;
        int writeIdx = 0;
        for (int i = 0; i < stems.Length; i++)
        {
            if (!keepMask[i]) continue;
            filtered[writeIdx] = stems[i];
            if (filterStress)
                nextStress![writeIdx] = alignedStress![i];
            writeIdx++;
        }
        alignedStress = nextStress;
        return true;
    }
}
