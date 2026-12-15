using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

/// <summary>
/// Unbounded, deterministic 1:1 Colorado Rockies wilderness geology field powered by
/// Stage A <see cref="VoronoiRockiesTerrain"/> and continuous 2 m Stage B sub-basin carving
/// (<see cref="StageBCoverageManager"/>): computes elevation, slope, aspect, hydrology,
/// and surface classification for any (X, Z) coordinate from a world seed so both the body
/// simulation and any streaming 3D shell read identical ground forever.
/// </summary>
public sealed class TerrainField : IDisposable
{
    private static readonly Fraction TrailMaxSlopePct = Fraction.Of(16.5);
    private static readonly Fraction TrailMaxLocalSlopePct = Fraction.Of(18.0);
    private static readonly Fraction FFluvialClearanceMaxWetnessFrac = EcohydrologySubCellState.SFc;
    private static readonly Fraction SnowMaxSlopePct = Fraction.Of(24.0);
    private static readonly Fraction SnowMaxLocalSlopePct = Fraction.Of(28.0);
    // Snow-line candidates above this elevation need the 1.5 m local slope before snow is assigned.
    private static readonly Meter TrueRockiesAlpineFineLowAslMeters = Meter.Create(3250.0);
    private static readonly Fraction F58 = Fraction.Of(58.0);
    private static readonly Fraction F78 = Fraction.Of(78.0);
    private static readonly Meter TrueRockiesTrailMaxAslMeters = Meter.Create(3320.0);

    // Climatic timberline [D]: the model's own GDD5 ~ 240 C-d krummholz limit (EcoClimatePhysics.ComputeAnnualSummary)
    // falls at ~3,450 m on flat ground; Front Range timberline 3,350-3,550 m (Arno & Hammerly 1984; Korner 2012).
    // Coupled invariant in TerrainWorldTests keeps this in step with the ecohydrology treeline.
    private static readonly Meter TrueRockiesTimberlineAslMeters = Meter.Create(3450.0);
    private static readonly Meter TalusBlendBelowTimberlineMeters = Meter.Create(100.0);
    private static readonly Meter TalusBlendAboveTimberlineMeters = Meter.Create(150.0);
    private static readonly Meter FellfieldBlendAboveTimberlineMeters = Meter.Create(300.0);

    // Hillslope soil retention (Roering et al. 1999 critical slope tan 38 deg = 0.78; Carson & Kirkby 1972):
    // regolith fades to a rock-pocket skin between tan 30 deg and tan 40 deg; bedrock is exposed once the fade >= 0.85.
    private static readonly Fraction HillslopeRetentionSlopeLowFrac = Fraction.Of(0.58);
    private static readonly Fraction HillslopeRetentionSlopeHighFrac = Fraction.Of(0.85);
    private static readonly Fraction BedrockExposureFadeThreshold = Fraction.Of(0.85);
    private static readonly Meter RockPocketRegolithMeters = Meter.Create(0.06);
    private static readonly Fraction FracturedFaceCoarseSlopePct = Fraction.Of(52.0);
    private static readonly Fraction FracturedFaceLocalSlopePct = Fraction.Of(100.0);
    private static readonly Fraction SaturatedBankWetnessFrac = Fraction.Of(0.60);
    private static readonly Fraction DirtPatchBaseMoisture = Fraction.Of(0.40);
    private static readonly Fraction DirtPatchSteepBonus = Fraction.Of(0.06);
    private static readonly Fraction DirtPatchFellfieldBonus = Fraction.Of(0.10);
    private static readonly Meter TrueRockiesSnowLineBaseAslMeters = Meter.Create(3820.0);
    private static readonly Meter TrueRockiesSnowLineNorthDropAslMeters = Meter.Create(120.0);
    private static readonly Fraction TrueRockiesSnowLineNoiseAmpMeters = Fraction.Of(50.0);
    private static readonly Fraction GradientCoarseStepMeters = Fraction.Of(4.0);
    private static readonly Fraction GradientFineStepMeters = Fraction.Of(1.5);
    private static readonly Fraction GradeSampleStepMeters = Fraction.One;
    private static readonly Fraction MaxReportedGradePct = Fraction.Of(65.0);

    private static readonly Fraction F0_0024 = Fraction.Of(0.0024);
    private static readonly Fraction F0_0035 = Fraction.Of(0.0035);
    private static readonly Fraction F0_010 = Fraction.Of(0.010);
    private static readonly Fraction F0_016 = Fraction.Of(0.016);
    private static readonly Fraction F0_02 = Fraction.Of(0.02);
    private static readonly Fraction F0_05 = Fraction.Of(0.05);
    private static readonly Fraction F0_5 = Fraction.Of(0.5);
    private static readonly Fraction F2 = Fraction.Of(2.0);
    private static readonly Fraction F2_03 = Fraction.Of(2.03);
    private static readonly Fraction F2_4 = Fraction.Of(2.4);
    private static readonly Fraction F6 = Fraction.Of(6.0);
    private static readonly Fraction F6_1 = Fraction.Of(6.1);
    private static readonly Fraction F10 = Fraction.Of(10.0);
    private static readonly Fraction F14 = Fraction.Of(14.0);
    private static readonly Fraction F15 = Fraction.Of(15.0);
    private static readonly Fraction F22_5 = Fraction.Of(22.5);
    private static readonly Fraction F25 = Fraction.Of(25.0);
    private static readonly Fraction F67_5 = Fraction.Of(67.5);
    private static readonly Fraction F100 = Fraction.Of(100.0);
    private static readonly Fraction F112_5 = Fraction.Of(112.5);
    private static readonly Fraction F157_5 = Fraction.Of(157.5);
    private static readonly Fraction F202_5 = Fraction.Of(202.5);
    private static readonly Fraction F247_5 = Fraction.Of(247.5);
    private static readonly Fraction F292_5 = Fraction.Of(292.5);
    private static readonly Fraction F337_5 = Fraction.Of(337.5);
    private static readonly Fraction F360 = Fraction.Of(360.0);
    private static readonly Fraction FRadToDeg = Fraction.Of(180.0 / Math.PI);
    private static readonly Fraction F1e_6 = Fraction.Of(1e-6);
    private static readonly Fraction FMaxElev = Fraction.Of(1e9);
    private static readonly Fraction FFbm2W0 = Fraction.Of(2.0 / 3.0);
    private static readonly Fraction FFbm2W1 = Fraction.Of(1.0 / 3.0);
    private static readonly Fraction HashScaleFrac = Fraction.Of(1.0 / (1UL << 53));
    private const int MaxEquilibriumCanopyCacheEntries = 8192;

    /// <summary>World seed governing all geological noise and surface patterns.</summary>
    public int Seed { get; }

    /// <summary>Canonical 64-bit unsigned world seed shared across hydrology, weather, and ecohydrology.</summary>
    public ulong WorldSeed => unchecked((ulong)(uint)Seed);
    private readonly EcoWindClimate _windClimate;

    /// <summary>Reference sea-level datum (m ASL) corresponding to local ground Y = 0 m.</summary>
    public Meter ValleyDatumAslMeters { get; }

    /// <summary>Infinite-world Delaunay/Voronoi 1:1 Colorado Rockies Stage A terrain engine.</summary>
    public VoronoiRockiesTerrain VoronoiTerrain { get; }

    /// <summary>Front Range structural geology, regolith thickness, and buried lag-boulder catalog.</summary>
    public RockiesGeologyField Geology { get; }


    /// <summary>Continuous 2 m Stage B two-layer (regolith + bedrock) fluvial erosion-to-equilibrium solver.</summary>
    public LocalFluvialErosionField LocalFluvialErosion { get; }

    /// <summary>Sparse active-block 2D shallow-water solver coupled to the live watershed for local obstacles and bed edits.</summary>
    public DynamicWaterField DynamicWater { get; }

    /// <summary>Shared Front Range weather model (attached by <see cref="TerrainWorld"/> / <see cref="DynamicWater"/> or lazily created from <see cref="Seed"/>).</summary>
    public RockiesWeatherModel Weather
    {
        get
        {
            RockiesWeatherModel? w = Volatile.Read(ref _attachedWeather);
            if (w is not null)
                return w;
            lock (_couplingLock)
            {
                w = Volatile.Read(ref _attachedWeather);
                if (w is null)
                {
                    w = new RockiesWeatherModel(Seed);
                    Volatile.Write(ref _attachedWeather, w);
                }
                return w;
            }
        }
    }

    /// <summary>
    /// Tier-1 L3 (54 m) cell-owned history-grown vegetation and two-way ecohydrology engine
    /// seeded from the single shared <see cref="WorldSeed"/>.
    /// </summary>
    public EcohydrologyField Ecohydrology
    {
        get
        {
            EcohydrologyField? eco = Volatile.Read(ref _ecohydrology);
            if (eco is not null)
                return eco;
            lock (_couplingLock)
            {
                eco = Volatile.Read(ref _ecohydrology);
                if (eco is null)
                {
                    RockiesWeatherModel weather = Volatile.Read(ref _attachedWeather) ?? CreateDefaultWeatherLocked();
                    (WorldTimeSeconds wyStart, EcoMetTickSampler metSampler) = CreateEcoWeatherAnchor(weather);
                    eco = new EcohydrologyField(
                        WorldSeed,
                        SampleEcoSiteCondition,
                        waterYearStartWorldTime: wyStart,
                        metSampler: metSampler,
                        stemPlacementFilter: IsEcoStemSiteClear) { WindClimate = _windClimate };
                    if (Volatile.Read(ref _unified2mHydrology) is { } unified)
                        BindUnified2mProvidersToEcohydrology(eco, unified);
                    Volatile.Write(ref _ecohydrology, eco);
                }
                return eco;
            }
        }
    }

    /// <summary>Returns the already-initialized <see cref="EcohydrologyField"/> without triggering creation.</summary>
    internal EcohydrologyField? TryGetEcohydrologyIfCreated() => Volatile.Read(ref _ecohydrology);

    private RockiesWeatherModel CreateDefaultWeatherLocked()
    {
        var weather = new RockiesWeatherModel(Seed);
        Volatile.Write(ref _attachedWeather, weather);
        return weather;
    }

    /// <summary>
    /// Optional authoritative 2 m full-watershed hydrology source (Godot GPU readback)
    /// overriding equilibrium hydrology queries wherever covered.
    /// </summary>
    public IUnified2mHydrologySource? Unified2mHydrology => Volatile.Read(ref _unified2mHydrology);

    /// <summary>
    /// Attaches or detaches the authoritative 2 m unified full-watershed hydrology source,
    /// automatically wiring/clearing <see cref="EcohydrologyField.SetLocal2mSoilSaturationProvider"/>
    /// and <see cref="EcohydrologyField.SetClimateSummary2mProvider"/>.
    /// Passing <c>null</c> restores default equilibrium providers on <see cref="Ecohydrology"/>.
    /// </summary>
    public void AttachUnified2mHydrology(IUnified2mHydrologySource? source)
    {
        lock (_couplingLock)
        {
            // Retire the source's publication count so detaching its first
            // publication cannot leave the same cache key as the dry state.
            int published = (_unified2mHydrology as IWaterSectionSource)?.PublicationRevision ?? 0;
            if (published != 0) Interlocked.Add(ref _unified2mHydrologyRevision, published);
            Volatile.Write(ref _unified2mHydrology, source);
            if (Volatile.Read(ref _ecohydrology) is { } eco)
                BindUnified2mProvidersToEcohydrology(eco, source);
        }
        Interlocked.Increment(ref _unified2mHydrologyRevision);
    }

    /// <summary>Attaches or detaches a GPU compute backend for continuous 2 m Stage B sub-basin landscape evolution.</summary>
    public void AttachStageBCompute(IStageBSubBasinCompute? compute)
        => LocalFluvialErosion.StageBCoverage.AttachGpuCompute(compute);

    /// <summary>Pre-warms Stage A L8 (13,122 m) Voronoi sectors centered on (<paramref name="xMeters"/>, <paramref name="zMeters"/>).</summary>
    public void EnsureStageACoverageAround(Meter xMeters, Meter zMeters)
        => VoronoiTerrain.EnsureL8CoverageAround(xMeters, zMeters);

    /// <summary>Pre-warms Stage A L9 (39,366 m) Voronoi sectors centered on (<paramref name="xMeters"/>, <paramref name="zMeters"/>).</summary>
    public void EnsureStageAL9CoverageAround(Meter xMeters, Meter zMeters)
        => VoronoiTerrain.EnsureL9CoverageAround(xMeters, zMeters);

    /// <summary>Non-blocking FIFO enqueue of Stage A L9 (39,366 m) coverage centered on (<paramref name="xMeters"/>, <paramref name="zMeters"/>).</summary>
    public void EnqueueStageAL9CoverageAround(Meter xMeters, Meter zMeters)
        => VoronoiTerrain.EnqueueL9CoverageAround(xMeters, zMeters);

    /// <summary>
    /// When true, every Stage B sub-basin committed into uniform L3 containers
    /// automatically runs Stage 4 (300-year Ecohydrology spin-up) across its interior L3 cells in parallel.
    /// </summary>
    public bool SpinUpEcohydrologyOnStageBCommit { get; set; }

    /// <summary>
    /// Ensure Stage A and the complete historical watershed containing the point.
    /// </summary>
    public StageBCoverageStatus EnsureStageBActiveSubBasinAround(
        Meter xMeters,
        Meter zMeters,
        bool waitForEcohydrologyIdle = true)
    {
        UpdateEcoSpinUpFocus(xMeters, zMeters);
        StageBCoverageStatus status = LocalFluvialErosion.StageBCoverage.EnsureActiveSubBasinAround(xMeters, zMeters);
        if (SpinUpEcohydrologyOnStageBCommit && waitForEcohydrologyIdle)
            WaitForEcohydrologyWorkerIdle();
        return status;
    }

    /// <summary>
    /// Solve every independent watershed in the point's fixed L8 sector.
    /// </summary>
    public StageBCoverageStatus EnsureStageBL8CoverageAround(
        Meter xMeters,
        Meter zMeters,
        Action<int, int>? progressCallback = null)
    {
        UpdateEcoSpinUpFocus(xMeters, zMeters);
        StageBCoverageStatus status = LocalFluvialErosion.StageBCoverage.EnsureL8CoverageAround(xMeters, zMeters, progressCallback);
        if (SpinUpEcohydrologyOnStageBCommit)
            WaitForEcohydrologyWorkerIdle();
        return status;
    }

    /// <summary>
    /// Queue the point's watershed and advance coverage of its fixed L8 sector.
    /// </summary>
    public void EnqueueStageBL8CoverageAround(Meter xMeters, Meter zMeters)
    {
        UpdateEcoSpinUpFocus(xMeters, zMeters);
        LocalFluvialErosion.StageBCoverage.EnqueueL8CoverageAround(xMeters, zMeters);
    }

    /// <summary>Advances Stage B L8 coverage around (<paramref name="xMeters"/>, <paramref name="zMeters"/>).</summary>
    public StageBCoverageStatus StepLazyStageBL8(Meter xMeters, Meter zMeters, int maxSubBasinsPerCall = 1)
    {
        UpdateEcoSpinUpFocus(xMeters, zMeters);
        return LocalFluvialErosion.StageBCoverage.StepLazyL8Expansion(xMeters, zMeters, maxSubBasinsPerCall);
    }

    /// <summary>
    /// Spins up Stage 4 (300-year Ecohydrology forest history) in parallel across all published core L3 (54 m)
    /// cells of <paramref name="basin"/>. Cells within near 3D streaming range of the focus remain
    /// materialized; distant L8 cells are compacted to exact <see cref="EcoCompactedCellSummary"/> storage.
    /// </summary>
    public void SpinUpEcohydrologyForSubBasin(UnifiedSubBasinDescriptor basin)
    {
        if (basin is null || _ecoWorkerStop)
            return;

        (long Ix, long Iz)[] cells = basin.InteriorL3Cells;
        if (cells.Length == 0)
            return;

        EcohydrologyField eco = Ecohydrology;
        bool hasFocus = Volatile.Read(ref _hasEcoSpinUpFocus) != 0;
        long focusX = Volatile.Read(ref _ecoSpinUpFocusL3X);
        long focusZ = Volatile.Read(ref _ecoSpinUpFocusL3Z);
        const long NearMaterializedRadiusL3 = 10L; // 540 m (matches near 3D streamer ceiling)
        var parallelOpts = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, Math.Min(2, Environment.ProcessorCount / 4)),
        };

        Parallel.For(0, cells.Length, parallelOpts, (i, loopState) =>
        {
            if (_ecoWorkerStop)
            {
                loopState.Stop();
                return;
            }

            long ix = cells[i].Ix;
            long iz = cells[i].Iz;
            // Outside contributors are private to this hydrological domain.
            // Their public ecology belongs to their own sector.
            if (!StageBCoverageManager.OwnsPublicPage(basin,ix,iz)) return;
            int l3x = checked((int)ix);
            int l3z = checked((int)iz);
            if (!eco.HasCell(l3x, l3z))
            {
                eco.GetOrSpinUpCell(l3x, l3z);
                if (hasFocus
                    && (Math.Abs(ix - focusX) > NearMaterializedRadiusL3
                        || Math.Abs(iz - focusZ) > NearMaterializedRadiusL3))
                {
                    eco.CompactCell(l3x, l3z);
                }
            }
        });
    }

    private void UpdateEcoSpinUpFocus(Meter xMeters, Meter zMeters)
    {
        Volatile.Write(ref _ecoSpinUpFocusL3X, WorldGrid.WorldToCoordLong(WorldGridLevel.L3, xMeters));
        Volatile.Write(ref _ecoSpinUpFocusL3Z, WorldGrid.WorldToCoordLong(WorldGridLevel.L3, zMeters));
        Volatile.Write(ref _hasEcoSpinUpFocus, 1);
    }

    private readonly object _ecoWorkerLock = new();
    private readonly Queue<UnifiedSubBasinDescriptor> _ecoPendingBasins = new();
    private readonly HashSet<UnifiedSubBasinId> _ecoQueuedIds = new();
    private Thread? _ecoWorkerThread;
    private bool _ecoWorkerStarted;
    private bool _ecoWorkerActive;
    private volatile bool _ecoWorkerStop;

    private void OnStageBSubBasinCommitted(UnifiedSubBasinDescriptor basin)
    {
        if (!SpinUpEcohydrologyOnStageBCommit || basin is null)
            return;
        EnqueueEcohydrologySpinUp(basin);
    }

    private void EnqueueEcohydrologySpinUp(UnifiedSubBasinDescriptor basin)
    {
        lock (_ecoWorkerLock)
        {
            if (_ecoWorkerStop)
                return;
            if (!_ecoQueuedIds.Add(basin.Id))
                return;
            _ecoPendingBasins.Enqueue(basin);
            if (!_ecoWorkerStarted)
            {
                _ecoWorkerStarted = true;
                _ecoWorkerThread = new Thread(EcohydrologyBackgroundWorkerLoop)
                {
                    IsBackground = true,
                    Priority = ThreadPriority.BelowNormal,
                    Name = "Ecohydrology-L8",
                };
                _ecoWorkerThread.Start();
            }
            Monitor.PulseAll(_ecoWorkerLock);
        }
    }

    private void EcohydrologyBackgroundWorkerLoop()
    {
        while (true)
        {
            UnifiedSubBasinDescriptor? next = null;
            lock (_ecoWorkerLock)
            {
                while (!_ecoWorkerStop && _ecoPendingBasins.Count == 0)
                {
                    _ecoWorkerActive = false;
                    Monitor.PulseAll(_ecoWorkerLock);
                    Monitor.Wait(_ecoWorkerLock);
                }
                if (_ecoWorkerStop)
                {
                    _ecoPendingBasins.Clear();
                    _ecoQueuedIds.Clear();
                    _ecoWorkerActive = false;
                    Monitor.PulseAll(_ecoWorkerLock);
                    return;
                }
                next = _ecoPendingBasins.Dequeue();
                _ecoQueuedIds.Remove(next.Id);
                _ecoWorkerActive = true;
            }

            if (next is not null)
            {
                try
                {
                    SpinUpEcohydrologyForSubBasin(next);
                }
                catch
                {
                    if (_ecoWorkerStop)
                        return;
                    throw;
                }
                finally
                {
                    lock (_ecoWorkerLock)
                    {
                        _ecoWorkerActive = false;
                        Monitor.PulseAll(_ecoWorkerLock);
                    }
                }
            }
        }
    }

    /// <summary>Waits until all queued Stage 4 Ecohydrology sub-basin spin-ups have completed.</summary>
    public void WaitForEcohydrologyWorkerIdle()
    {
        lock (_ecoWorkerLock)
        {
            while (!_ecoWorkerStop && (_ecoPendingBasins.Count > 0 || _ecoWorkerActive))
                Monitor.Wait(_ecoWorkerLock);
        }
    }

    /// <summary>Cleanly stops and joins all TerrainField background worker threads (StageB-L8, Ecohydrology-L8, StageA-L9).</summary>
    public void ShutdownBackgroundWorkers()
    {
        LocalFluvialErosion.StageBCoverage.SubBasinCommitted -= OnStageBSubBasinCommitted;

        if (_ownsSharedStaticTerrain)
            LocalFluvialErosion.StageBCoverage.Dispose();

        Thread? ecoWorker;
        lock (_ecoWorkerLock)
        {
            _ecoWorkerStop = true;
            _ecoPendingBasins.Clear();
            _ecoQueuedIds.Clear();
            ecoWorker = _ecoWorkerThread;
            Monitor.PulseAll(_ecoWorkerLock);
        }

        if (ecoWorker is not null && ecoWorker.IsAlive && Thread.CurrentThread != ecoWorker)
            ecoWorker.Join(TimeSpan.FromMilliseconds(5000));

        if (_ownsSharedStaticTerrain)
            VoronoiTerrain.Dispose();
    }

    /// <summary>Disposes this terrain field, shutting down owned background worker threads cleanly.</summary>
    public void Dispose() => ShutdownBackgroundWorkers();

    private void BindUnified2mProvidersToEcohydrology(EcohydrologyField eco, IUnified2mHydrologySource? source)
    {
        if (source is not null)
        {
            eco.SetLocal2mSoilSaturationProvider(SampleAuthoritative2mSoilSaturationFrac);
            eco.SetClimateSummary2mProvider(SampleUnified2mClimateSummaryOrDefault);
        }
        else
        {
            eco.SetLocal2mSoilSaturationProvider(null);
            eco.SetClimateSummary2mProvider(null);
        }
    }

    private UnifiedCell2mClimateSummary SampleUnified2mClimateSummaryOrDefault(Meter xMeters, Meter zMeters)
        => TrySampleUnified2mClimateSummary(xMeters, zMeters, out UnifiedCell2mClimateSummary s) ? s : default;

    /// <summary>Monotonic revision incremented whenever external 2 m GPU hydrology attachments or terrain deltas change (excludes <see cref="DynamicWater"/>'s own surface revision).</summary>
    public int Unified2mHydrologyRevision => unchecked(Volatile.Read(ref _unified2mHydrologyRevision)
        + (Volatile.Read(ref _unified2mHydrology) is IWaterSectionSource source ? source.PublicationRevision : 0));

    /// <summary>Monotonic revision incremented whenever 2 m hydrology attachments/deltas or dynamic water surface state changes.</summary>
    public int WaterStageRevision => DynamicWater.SurfaceStateRevision;

    /// <summary>Monotonic revision incremented whenever any L3 (54 m) ecohydrology cell adds, recruits, or fells features.</summary>
    public int CellFeatureRevision => Volatile.Read(ref _ecohydrology)?.GlobalCellFeatureRevision ?? 0;

    private static readonly WorldSeconds SecondsPerDay = WorldSeconds.Seconds(86400.0);
    private static readonly Fraction SecondsPerHourFrac = Fraction.Of(3600.0);
    private static readonly Fraction SecondsPerDayFrac = Fraction.Of(86400.0);

    private readonly object _couplingLock = new();
    private RockiesWeatherModel? _attachedWeather;
    private EcohydrologyField? _ecohydrology;
    private IUnified2mHydrologySource? _unified2mHydrology;
    private int _unified2mHydrologyRevision;
    private int _weatherResetRevision = -1;
    private long _ecoSpinUpFocusL3X;
    private long _ecoSpinUpFocusL3Z;
    private int _hasEcoSpinUpFocus;
    private WatershedTickWeatherFrameBuilder? _baselineAutoFrameBuilder;
    private int _baselineAutoResetRevision = -1;
    private readonly ConcurrentDictionary<(int SubX, int SubZ), EquilibriumCanopyProfile> _equilibriumCanopyCache = new();

    private readonly struct EquilibriumCanopyProfile
    {
        public readonly Meter RegolithDepthMeters;
        public readonly Fraction EquilSoilSaturationFrac;
        public readonly Fraction KrummholzFactor;
        public readonly DegreeDaysC AnnualGdd5;
        public readonly Fraction G0Base;
        public readonly Fraction G1Base;
        public readonly Fraction G2BaseFull;
        public readonly Fraction SuitRiparianShrub;
        public readonly Fraction SuitDryShrub;
        public readonly Fraction SuitGrass;
        public readonly bool IsViableWoody;

        public EquilibriumCanopyProfile(
            Meter regolithDepthMeters,
            Fraction equilSoilSaturationFrac,
            Fraction krummholzFactor,
            DegreeDaysC annualGdd5,
            Fraction g0Base,
            Fraction g1Base,
            Fraction g2BaseFull,
            Fraction suitRiparianShrub,
            Fraction suitDryShrub,
            Fraction suitGrass,
            bool isViableWoody)
        {
            RegolithDepthMeters = regolithDepthMeters;
            EquilSoilSaturationFrac = equilSoilSaturationFrac;
            KrummholzFactor = krummholzFactor;
            AnnualGdd5 = annualGdd5;
            G0Base = g0Base;
            G1Base = g1Base;
            G2BaseFull = g2BaseFull;
            SuitRiparianShrub = suitRiparianShrub;
            SuitDryShrub = suitDryShrub;
            SuitGrass = suitGrass;
            IsViableWoody = isViableWoody;
        }
    }

    private readonly int _seedMoisture;
    private readonly int _seedTrail;
    private readonly bool _ownsSharedStaticTerrain;
    private readonly Fraction _minSeaLevelLocalMeters;

    public TerrainField(int Seed = 20260412)
    {
        this.Seed = Seed;
        _windClimate = new EcoWindClimate(Seed);
        _ownsSharedStaticTerrain = true;
        VoronoiTerrain = new VoronoiRockiesTerrain(Seed, VoronoiRockiesTerrain.DefaultValleyDatumAslMeters);
        ValleyDatumAslMeters = VoronoiTerrain.ValleyDatumAslMeters;
        _minSeaLevelLocalMeters = -ValleyDatumAslMeters.Meters();
        _seedMoisture = MixSeed(Seed, 173);
        _seedTrail = MixSeed(Seed, 211);
        Geology = new RockiesGeologyField(
            Seed,
            SampleStaticElevationMeters,
            valleyDatumAslMeters: ValleyDatumAslMeters);
        LocalFluvialErosion = new LocalFluvialErosionField(this);
        LocalFluvialErosion.StageBCoverage.SubBasinCommitted += OnStageBSubBasinCommitted;
        DynamicWater = new DynamicWaterField(this, Geology);
    }

    internal TerrainField(TerrainField sharedStaticTemplate)
    {
        if (sharedStaticTemplate is null) throw new ArgumentNullException(nameof(sharedStaticTemplate));
        Seed = sharedStaticTemplate.Seed;
        _windClimate = sharedStaticTemplate._windClimate;
        _ownsSharedStaticTerrain = false;
        VoronoiTerrain = sharedStaticTemplate.VoronoiTerrain;
        ValleyDatumAslMeters = sharedStaticTemplate.ValleyDatumAslMeters;
        _minSeaLevelLocalMeters = sharedStaticTemplate._minSeaLevelLocalMeters;
        _seedMoisture = sharedStaticTemplate._seedMoisture;
        _seedTrail = sharedStaticTemplate._seedTrail;
        Geology = sharedStaticTemplate.Geology;
        LocalFluvialErosion = new LocalFluvialErosionField(sharedStaticTemplate.LocalFluvialErosion.StageBCoverage);
        DynamicWater = new DynamicWaterField(this, Geology);
    }

    /// <summary>Ground height above datum at horizontal coordinates (X, Z), including carved stream channels.</summary>
    public Meter ElevationAt(Meter XMeters, Meter ZMeters)
        => Meter.Meters(SampleHeight(XMeters.Meters(), ZMeters.Meters()));

    /// <summary>Uncarved Stage A geological elevation before Stage B 2 m fluvial channel carving.</summary>
    public Meter RawElevationAt(Meter XMeters, Meter ZMeters)
        => Meter.Meters(SampleRawHeight(XMeters.Meters(), ZMeters.Meters()));

    /// <summary>
    /// Fast macro-horizon Stage A elevation without invoking fine 2 m <see cref="LocalFluvialErosion"/>
    /// sub-basin solves; intended for distant far-horizon meshes (0.3–3.8 km) and far impostor placement.
    /// </summary>
    public Meter SampleMacroElevationMeters(Meter xMeters, Meter zMeters)
        => RawElevationAt(xMeters, zMeters);

    /// <summary>
    /// Strictly non-solving outer horizon elevation query: uses frozen Stage A L2 pages within
    /// covered L9 terrain and pure O(1) tectonic relief beyond L9 (never queues strip solves).
    /// </summary>
    public Meter SampleHorizonElevationMeters(Meter xMeters, Meter zMeters)
        => Meter.Meters(VoronoiTerrain.SampleHorizonElevationLocalMeters(xMeters, zMeters)
            .Meters().LimitTo(_minSeaLevelLocalMeters, FMaxElev));

    /// <summary>
    /// Strictly non-solving outer horizon surface classification using
    /// <see cref="SampleHorizonElevationMeters"/> gradients.
    /// </summary>
    public string SampleHorizonSurfaceAt(Meter xMeters, Meter zMeters, Meter? gradientStepMeters = null)
    {
        Fraction x = xMeters.Meters();
        Fraction z = zMeters.Meters();
        Meter elevM = SampleHorizonElevationMeters(xMeters, zMeters);
        Fraction h = elevM.Meters();
        Fraction step = (gradientStepMeters ?? Meter.Meters(GradientCoarseStepMeters)).Meters();
        Fraction twoStep = F2 * step;
        Fraction dhdx = (SampleHorizonElevationMeters(Meter.Meters(x + step), zMeters).Meters()
                       - SampleHorizonElevationMeters(Meter.Meters(x - step), zMeters).Meters()) / twoStep;
        Fraction dhdz = (SampleHorizonElevationMeters(xMeters, Meter.Meters(z + step)).Meters()
                       - SampleHorizonElevationMeters(xMeters, Meter.Meters(z - step)).Meters()) / twoStep;
        Fraction slope = (dhdx * dhdx + dhdz * dhdz).Sqrt();
        Fraction slopePct = slope * F100;
        Fraction northFacing = slope > F0_02 ? dhdz / slope : Fraction.Zero;
        WaterSample dry = WaterSample.Dry(elevM);
        return ClassifySurface(xMeters, zMeters, x, z, h, slopePct, slopePct, slopePct, northFacing, in dry, allowRoad: false);
    }

    /// <summary>
    /// Fast macro-horizon surface classification using Stage A elevation and raw gradients
    /// (zero <see cref="LocalFluvialErosion"/> sub-basin solves).
    /// </summary>
    public string SampleMacroSurfaceAt(Meter xMeters, Meter zMeters)
    {
        Fraction x = xMeters.Meters();
        Fraction z = zMeters.Meters();
        Meter elevM = SampleMacroElevationMeters(xMeters, zMeters);
        Fraction h = elevM.Meters();
        (Fraction dhdx, Fraction dhdz) = SampleRawGradient(x, z, GradientCoarseStepMeters);
        Fraction slope = (dhdx * dhdx + dhdz * dhdz).Sqrt();
        Fraction slopePct = slope * F100;
        Fraction northFacing = slope > F0_02 ? dhdz / slope : Fraction.Zero;
        WaterSample dry = WaterSample.Dry(elevM);
        return ClassifySurface(xMeters, zMeters, x, z, h, slopePct, slopePct, slopePct, northFacing, in dry, allowRoad: false);
    }

    /// <summary>
    /// Fast far-horizon open-water check using Stage A cirque tarns and standing lakes
    /// without triggering fine 2 m <see cref="LocalFluvialErosion"/> solves.
    /// </summary>
    public bool IsFarMacroWater(Meter xMeters, Meter zMeters)
        => VoronoiTerrain.TrySampleCirqueTarnSurfaceAslMeters(xMeters, zMeters, out _, out _);

    /// <summary>
    /// Single-pass effective elevation and water sample (including dynamic bed edits and active
    /// <see cref="DynamicWater"/> overrides) for batch cell mesh generation.
    /// </summary>
    public void SampleElevationAndWater(
        Meter xMeters,
        Meter zMeters,
        out Meter elevationMeters,
        out WaterSample water)
    {
        SampleEffectiveSiteState(xMeters, zMeters, xMeters.Meters(), zMeters.Meters(), out Fraction h, out water);
        elevationMeters = Meter.Meters(h);
    }

    /// <summary>
    /// Non-solving terrain and published water sample for distant cells whose
    /// Stage B 3x3 L3 neighborhood has not yet committed: uses solved Stage B cells where already
    /// available and otherwise falls back cleanly to raw terrain without assigning water
    /// without triggering synchronous Stage B solves.
    /// </summary>
    public void SampleAvailableBedAndWatershedWater(
        Meter xMeters,
        Meter zMeters,
        out Meter elevationMeters,
        out WaterSample staticWater)
    {
        if (LocalFluvialErosion.StageBCoverage.TrySampleSolvedAt(
                xMeters, zMeters, includeGeology: false, out LocalFluvialSample solved))
        {
            SampleWatershedCellCore(xMeters,zMeters,in solved,out Meter solvedBedM,out staticWater,out _);
            elevationMeters = solvedBedM;
            return;
        }

        Meter rawBedM = RawElevationAt(xMeters, zMeters);
        staticWater = WaterSample.Dry(rawBedM);
        Fraction h = rawBedM.Meters();
        if (DynamicWater.HasBedEdits)
            h = (h + DynamicWater.SampleBedDeltaMeters(xMeters, zMeters).Meters()).LimitTo(_minSeaLevelLocalMeters, FMaxElev);
        elevationMeters = Meter.Meters(h);
    }

    /// <summary>
    /// Single-pass effective bed elevation (including persisted dynamic bed edits) and authoritative
    /// watershed sample
    /// for terrain and watershed water-surface meshes.
    /// </summary>
    public void SampleElevationAndWatershedWater(
        Meter xMeters,
        Meter zMeters,
        out Meter elevationMeters,
        out WaterSample staticWater)
    {
        SampleWatershedCell(xMeters, zMeters, out Meter staticBedM, out staticWater);
        Fraction h = staticBedM.Meters();
        elevationMeters = Meter.Meters(h);
    }

    /// <summary>
    /// Classifies ground surface from pre-sampled height, water sample, and precomputed height-grid slopes
    /// (zero redundant <see cref="LocalFluvialErosion"/> gradient evaluations per cell vertex).
    /// </summary>
    public string ClassifySurfaceAtHeightAndSlopes(
        Meter xMeters,
        Meter zMeters,
        Meter heightMeters,
        in WaterSample water,
        Fraction coarseDhDx,
        Fraction coarseDhDz,
        Fraction fineSlopePct,
        Fraction oneMeterSlopePct)
    {
        Fraction x = xMeters.Meters();
        Fraction z = zMeters.Meters();
        Fraction h = heightMeters.Meters();
        Fraction slope = (coarseDhDx * coarseDhDx + coarseDhDz * coarseDhDz).Sqrt();
        Fraction slopePct = slope * F100;

        if (water.IsSubmerged || water.WetnessFrac >= SaturatedBankWetnessFrac)
            return ClassifySaturatedGround(xMeters,zMeters);

        Fraction northFacing = slope > F0_02 ? coarseDhDz / slope : Fraction.Zero;
        return ClassifySurface(xMeters, zMeters, x, z, h, slopePct, fineSlopePct, oneMeterSlopePct, northFacing, in water);
    }

    /// <summary>Hydrologic water sample (tarn, lake, rill, creek, river, depth, velocity, wetness) at (X, Z).</summary>
    public WaterSample WaterAt(Meter XMeters, Meter ZMeters)
    {
        return DynamicWater.SampleNaturalPointWater(XMeters, ZMeters);
    }

    /// <summary>Static carved elevation before dynamic bed edits (used by <see cref="DynamicWaterField"/>).</summary>
    internal Meter SampleStaticElevationMeters(Meter XMeters, Meter ZMeters)
        => Meter.Meters(SampleStaticHeight(XMeters.Meters(), ZMeters.Meters()));

    /// <summary>
    /// Attaches a shared <see cref="RockiesWeatherModel"/> to this terrain field so
    /// <see cref="Ecohydrology"/> and <see cref="DynamicWater"/> evaluate identical calendar forcing from one weather clock.
    /// </summary>
    public void AttachWeather(RockiesWeatherModel weather)
    {
        if (weather is null)
            throw new ArgumentNullException(nameof(weather));

        lock (_couplingLock)
        {
            RockiesWeatherModel? prevWeather = Volatile.Read(ref _attachedWeather);
            bool changed = !ReferenceEquals(prevWeather, weather)
                || _weatherResetRevision != weather.ResetRevision;
            Volatile.Write(ref _attachedWeather, weather);
            if (changed)
            {
                if (Volatile.Read(ref _ecohydrology) is { } eco)
                {
                    (WorldTimeSeconds wyStart, EcoMetTickSampler metSampler) = CreateEcoWeatherAnchor(weather);
                    eco.ReanchorWeather(wyStart, metSampler);
                }
                _weatherResetRevision = weather.ResetRevision;
            }
        }
    }

    /// <summary>True when the L3 (54 m) ecohydrology cell (<paramref name="subX"/>, <paramref name="subZ"/>) has been spun up.</summary>
    public bool HasEcohydrologyCell(int subX, int subZ)
        => Volatile.Read(ref _ecohydrology) is { } eco && eco.HasCell(subX, subZ);

    /// <summary>Returns the clean read-only L3 (54 m) cell feature and ecohydrology coupling view.</summary>
    public EcoCellFeaturesView GetCellFeatures(int subX, int subZ, bool materializeIfCompacted = true)
        => Ecohydrology.GetCellFeatures(subX, subZ, materializeIfCompacted);

    /// <summary>
    /// Fast O(1) far-ring canopy summary for distant unvisited L3 (54 m) cells (0.5–3.8 km billboard rings).
    /// Returns the exact live/compacted cell summary when the cell already exists in <see cref="Ecohydrology"/>;
    /// otherwise evaluates equilibrium Peet (1981) guild LAI and seasonal phenology/curing from a single
    /// center-point site stencil without triggering 300-yr spin-up, Stage B solves, or persistent allocations.
    /// </summary>
    public EcoCompactedCellSummary SampleFarCanopySummary(int subX, int subZ)
        => SampleFarCanopySummary(subX, subZ, useHorizonElevation: false);

    public EcoCompactedCellSummary SampleFarCanopySummary(int subX, int subZ, bool useHorizonElevation)
    {
        EcohydrologyField? eco = Volatile.Read(ref _ecohydrology);
        if (eco is not null && eco.TryGetCellSummary(subX, subZ, out EcoCompactedCellSummary liveSummary))
            return liveSummary;

        // A horizon estimate can precede Stage A coverage. Keep it out of the physical canopy cache.
        EquilibriumCanopyProfile prof = useHorizonElevation
            ? ComputeEquilibriumCanopyProfile(subX, subZ, useHorizonElevation: true)
            : GetOrComputeEquilibriumCanopyProfile(subX, subZ);
        Fraction doy = ComputeFractionalDayOfYearForAttachedWeather();
        EvaluateSeasonalGuildLais(
            in prof, doy,
            out Fraction g0, out Fraction g1, out Fraction g2,
            out Fraction g3, out Fraction g4, out Fraction g5,
            out Fraction decidPhen, out Fraction grassCuring);

        Fraction kf = prof.KrummholzFactor;
        var laiSlots = new EcoGuildSlots<LeafAreaIndex>(
            LeafAreaIndex.Of(g0), LeafAreaIndex.Of(g1), LeafAreaIndex.Of(g2),
            LeafAreaIndex.Of(g3), LeafAreaIndex.Of(g4), LeafAreaIndex.Of(g5));
        var heightSlots = new EcoGuildSlots<Meter>(
            EcoGuildCatalog.Specs[0].HMaxMeters * kf * Fraction.Of(0.65),
            EcoGuildCatalog.Specs[1].HMaxMeters * kf * Fraction.Of(0.65),
            EcoGuildCatalog.Specs[2].HMaxMeters * kf * Fraction.Of(0.65),
            EcoGuildCatalog.Specs[3].HMaxMeters * Fraction.Of(0.65),
            EcoGuildCatalog.Specs[4].HMaxMeters * Fraction.Of(0.65),
            EcoGuildCatalog.Specs[5].HMaxMeters);
        var phenSlots = new EcoGuildSlots<Fraction>(
            Fraction.One, Fraction.One, decidPhen, decidPhen, Fraction.One,
            (Fraction.One - grassCuring).LimitTo(Fraction.Of(0.08), Fraction.One));

        return new EcoCompactedCellSummary(
            guildLai: laiSlots,
            guildMeanHeight: heightSlots,
            guildPhenology: phenSlots,
            canopyLiquidWaterMeters: Meter.Zero,
            canopySnowSweMeters: Meter.Zero,
            grassLiveBiomass: BiomassKgPerM2.Zero,
            grassCuredBiomass: BiomassKgPerM2.Zero,
            grassCuringFrac: grassCuring,
            rootCohesionKpa: PressureKpa.Zero,
            effectiveRootDepthMeters: Meter.Zero,
            growingDegreeDays: prof.AnnualGdd5,
            chillDays: DegreeDaysC.Zero,
            daysSinceRain: WorldSeconds.Zero,
            coniferStemsPerHa: StemsPerHectare.Zero,
            aspenStemsPerHa: StemsPerHectare.Zero,
            cellFeatureRevision: 0,
            lastUpdatedWorldTime: WorldTimeSeconds.Epoch);
    }

    private EquilibriumCanopyProfile GetOrComputeEquilibriumCanopyProfile(int subX, int subZ)
    {
        var key = (subX, subZ);
        if (_equilibriumCanopyCache.TryGetValue(key, out EquilibriumCanopyProfile cached))
            return cached;

        if (_equilibriumCanopyCache.Count >= MaxEquilibriumCanopyCacheEntries)
            _equilibriumCanopyCache.Clear();

        EquilibriumCanopyProfile computed = ComputeEquilibriumCanopyProfile(subX, subZ);
        _equilibriumCanopyCache[key] = computed;
        return computed;
    }

    private EquilibriumCanopyProfile ComputeEquilibriumCanopyProfile(int subX, int subZ, bool useHorizonElevation = false)
    {
        Meter wxM = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, subX);
        Meter wzM = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, subZ);
        Fraction x = wxM.Meters();
        Fraction z = wzM.Meters();

        Fraction Height(Fraction sampleX, Fraction sampleZ) => useHorizonElevation
            ? SampleHorizonElevationMeters(Meter.Meters(sampleX), Meter.Meters(sampleZ)).Meters()
            : SampleRawHeight(sampleX, sampleZ);
        Fraction hC = Height(x, z);
        Meter rawElev = Meter.Meters(hC);
        Meter aslM = Geology.SampleEffectiveAslMeters(rawElev);

        Fraction stepM = GradientCoarseStepMeters;
        Fraction twoStep = F2 * stepM;
        Fraction hXp = Height(x + stepM, z);
        Fraction hXm = Height(x - stepM, z);
        Fraction hZp = Height(x, z + stepM);
        Fraction hZm = Height(x, z - stepM);
        Fraction dhdx = (hXp - hXm) / twoStep;
        Fraction dhdz = (hZp - hZm) / twoStep;
        Fraction slopeSq = dhdx * dhdx + dhdz * dhdz;
        Fraction slope = slopeSq.Sqrt();
        AngleRad slopeRad = AngleRad.Atan2(slope, Fraction.One);
        Fraction aspectNorthCos = slope > F0_02
            ? (dhdz / slope).LimitTo(-Fraction.One, Fraction.One)
            : Fraction.Zero;
        Fraction laplacian = (hXp + hXm + hZp + hZm - Fraction.Of(4.0) * hC) / (stepM * stepM);
        Fraction northness = dhdz / (slopeSq + Fraction.Of(0.04)).Sqrt();

        RockiesGeologySample geo = Geology.SampleAtPrecomputedSurface(wxM, wzM, rawElev, slope, laplacian, northness);
        Meter regolithM = geo.RegolithSoilThicknessMeters;
        Fraction rockFade = ComputeHillslopeRockFade(slope);
        if (rockFade > Fraction.Zero)
            regolithM = Meter.Meters(ModelMath.Lerp(regolithM.Meters(), RockPocketRegolithMeters.Meters(), rockFade));

        AreaM2 drainageArea = useHorizonElevation
            ? VoronoiTerrain.SampleKnownHorizonDrainageAreaM2(wxM, wzM)
            : VoronoiTerrain.SampleDrainageAreaM2(wxM, wzM);
        Fraction valleyMoist = ModelMath.SmoothStep(Fraction.Of(80_000.0), Fraction.Of(2_500_000.0), drainageArea.SquareMeters())
            * Fraction.Of(0.24);
        Fraction aspectMoist = Fraction.Of(0.11) * aspectNorthCos;
        Fraction slopeDrain = Fraction.Of(0.18) * ModelMath.SmoothStep(Fraction.Of(0.12), Fraction.Of(0.55), slope);
        Fraction moistureNoise = (Fbm2(x * F0_016, z * F0_016, _seedMoisture) - F0_5) * Fraction.Of(0.14);
        Fraction equilSat = (Fraction.Of(0.46) + aspectMoist + valleyMoist + moistureNoise - slopeDrain)
            .LimitTo(Fraction.Of(0.20), Fraction.Of(0.92));

        Fraction elevWindT = ModelMath.SmoothStep(Meter.Create(2900.0), Meter.Create(3600.0), aslM);
        SpeedMps meanWind = SpeedMps.Mps(ModelMath.Lerp(Fraction.Of(3.0), Fraction.Of(10.8), elevWindT));
        SpeedMps gustWind = SpeedMps.Mps(ModelMath.Lerp(Fraction.Of(15.5), Fraction.Of(34.0), elevWindT));
        Fraction horizonShade = (Fraction.Of(0.96)
            - Fraction.Of(0.08) * ModelMath.SmoothStep(Fraction.Zero, Fraction.Of(0.60), slope) * Fraction.Max(Fraction.Zero, aspectNorthCos))
            .LimitTo(Fraction.Of(0.65), Fraction.One);

        bool isBareRock = rockFade >= BedrockExposureFadeThreshold;
        var site = new EcoSiteCondition(
            elevationMeters: aslM,
            slopeRad: slopeRad,
            aspectNorthCos: aspectNorthCos,
            horizonShadeFrac: horizonShade,
            regolithDepthMeters: regolithM,
            equilSoilSaturationFrac: equilSat,
            meanWindSpeedMps: meanWind,
            gustWindSpeedMps: gustWind,
            prevailingWindYawRad: default, // Annual thermal summary does not depend on direction.
            isFluvialChannel: false,
            worldXMeters: wxM,
            worldZMeters: wzM);

        EcoAnnualClimateSummary cl = EcoClimatePhysics.ComputeAnnualSummary(in site);
        Fraction kf = cl.KrummholzHeightFactor;
        Fraction g0Base = Fraction.Zero, g1Base = Fraction.Zero, g2BaseFull = Fraction.Zero;
        Fraction suit3 = Fraction.Zero, suit4 = Fraction.Zero, suit5 = Fraction.Zero;

        if (!isBareRock)
        {
            Span<Fraction> suit = stackalloc Fraction[6];
            for (int g = 0; g < 6; g++)
            {
                ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[g];
                if (site.RegolithDepthMeters < sp.MinSoilDepthMeters
                    || site.SlopeFrac > sp.MaxSlopeFrac
                    || cl.AnnualGdd5 < sp.GddMin
                    || (sp.IsTree && kf <= Fraction.Of(0.02)))
                {
                    suit[g] = Fraction.Zero;
                    continue;
                }

                Fraction fGdd = ((cl.AnnualGdd5.DegreeDays() - sp.GddMin.DegreeDays())
                    / Fraction.Max(Fraction.One, (sp.GddOpt - sp.GddMin).DegreeDays())).Limit01();
                Fraction fTemp = EcoGuildCatalog.BetaThermal(in sp, cl.GrowingMeanTempC);
                Fraction fMoist = EcoGuildCatalog.FeddesMoisture(in sp, site.EquilSoilSaturationFrac, site.RegolithDepthMeters, site.WaterTableDepthMeters);
                Fraction treeFactor = sp.IsTree ? kf.Sqrt() : Fraction.One;
                suit[g] = (fGdd * fTemp * fMoist * treeFactor).Limit01();
            }

            Fraction treeSuitSum = suit[0] + suit[1] + suit[2];
            if (treeSuitSum > Fraction.Of(1e-4))
            {
                Fraction maxTreeSuit = Fraction.Max(suit[0], Fraction.Max(suit[1], suit[2]));
                Fraction targetTreeLai = (Fraction.Of(0.6) + Fraction.Of(4.2) * maxTreeSuit) * kf.Sqrt();
                Fraction invSum = Fraction.One / treeSuitSum;
                g0Base = (targetTreeLai * suit[0] * invSum).Min(EcoGuildCatalog.Specs[0].MaxLaiCap.Index());
                g1Base = (targetTreeLai * suit[1] * invSum).Min(EcoGuildCatalog.Specs[1].MaxLaiCap.Index());
                g2BaseFull = (targetTreeLai * suit[2] * invSum).Min(EcoGuildCatalog.Specs[2].MaxLaiCap.Index());
            }

            suit3 = suit[3];
            suit4 = suit[4];
            suit5 = suit[5];
        }

        return new EquilibriumCanopyProfile(
            regolithM, equilSat, kf, cl.AnnualGdd5,
            g0Base, g1Base, g2BaseFull, suit3, suit4, suit5, !isBareRock);
    }

    private static void EvaluateSeasonalGuildLais(
        in EquilibriumCanopyProfile prof,
        Fraction doy,
        out Fraction g0,
        out Fraction g1,
        out Fraction g2,
        out Fraction g3,
        out Fraction g4,
        out Fraction g5,
        out Fraction decidPhen,
        out Fraction grassCuring)
    {
        Fraction springLeaf = ModelMath.SmoothStep(Fraction.Of(128.0), Fraction.Of(168.0), doy);
        Fraction autumnDrop = Fraction.One - ModelMath.SmoothStep(Fraction.Of(255.0), Fraction.Of(296.0), doy);
        decidPhen = (springLeaf * autumnDrop).LimitTo(Fraction.Of(0.08), Fraction.One);
        Fraction springGreen = ModelMath.SmoothStep(Fraction.Of(115.0), Fraction.Of(165.0), doy);
        Fraction autumnCure = ModelMath.SmoothStep(Fraction.Of(215.0), Fraction.Of(282.0), doy);
        grassCuring = (Fraction.Of(0.90) - Fraction.Of(0.76) * springGreen + Fraction.Of(0.74) * autumnCure)
            .LimitTo(Fraction.Of(0.10), Fraction.Of(0.95));

        if (!prof.IsViableWoody)
        {
            g0 = g1 = g2 = g3 = g4 = g5 = Fraction.Zero;
            return;
        }

        g0 = prof.G0Base;
        g1 = prof.G1Base;
        g2 = prof.G2BaseFull * decidPhen;
        Fraction canopyShade = (-(Fraction.Of(0.45) * (g0 + g1 + g2))).Exp();
        g3 = (prof.SuitRiparianShrub * Fraction.Of(2.2) * canopyShade * decidPhen).Min(EcoGuildCatalog.Specs[3].MaxLaiCap.Index());
        g4 = (prof.SuitDryShrub * Fraction.Of(1.4) * canopyShade).Min(EcoGuildCatalog.Specs[4].MaxLaiCap.Index());
        g5 = (prof.SuitGrass * Fraction.Of(2.4) * canopyShade * (Fraction.One - grassCuring * Fraction.Of(0.85)))
            .Min(EcoGuildCatalog.Specs[5].MaxLaiCap.Index());
    }

    private Fraction ComputeFractionalDayOfYearForAttachedWeather()
    {
        RockiesWeatherModel? weather = Volatile.Read(ref _attachedWeather);
        if (weather is null)
            return Fraction.Of(121.0);

        Fraction totalDays = WatershedWeatherSamplers.ComputeImmutableStartTotalDays(weather)
            + weather.SimTimeSeconds.Seconds() / SecondsPerDayFrac;
        long dayFloor = totalDays.FloorToLong();
        return Fraction.Of(((dayFloor % 365L) + 365L) % 365L + 1L);
    }

    /// <summary>Persists a player tree felling stamp on L3 (54 m) sub-cell (<paramref name="subX"/>, <paramref name="subZ"/>).</summary>
    public bool ApplyPlayerTreeFelling(int subX, int subZ, PlayerFellingStamp stamp)
        => Ecohydrology.ApplyPlayerFelling(subX, subZ, stamp);

    /// <summary>Persists a player tree felling stamp at world coordinates (<paramref name="xMeters"/>, <paramref name="zMeters"/>).</summary>
    public bool ApplyPlayerTreeFelling(
        Meter xMeters,
        Meter zMeters,
        ulong treeStableId,
        WorldTimeSeconds worldTime,
        AngleRad fallYawRad)
    {
        int subX = WorldGrid.WorldToCoord(WorldGridLevel.L3, xMeters);
        int subZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, zMeters);
        return Ecohydrology.ApplyPlayerFelling(subX, subZ, new PlayerFellingStamp(worldTime, treeStableId, fallYawRad));
    }

    /// <summary>Persists a player stick pickup stamp on L3 (54 m) sub-cell (<paramref name="subX"/>, <paramref name="subZ"/>).</summary>
    public bool ApplyPlayerStickPickup(int subX, int subZ, PlayerStickPickupStamp stamp)
        => Ecohydrology.ApplyPlayerStickPickup(subX, subZ, stamp);

    /// <summary>Persists a player stick pickup stamp at world coordinates (<paramref name="xMeters"/>, <paramref name="zMeters"/>).</summary>
    public bool ApplyPlayerStickPickup(
        Meter xMeters,
        Meter zMeters,
        ulong stickStableId,
        WorldTimeSeconds worldTime)
    {
        int subX = WorldGrid.WorldToCoord(WorldGridLevel.L3, xMeters);
        int subZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, zMeters);
        return Ecohydrology.ApplyPlayerStickPickup(subX, subZ, new PlayerStickPickupStamp(worldTime, stickStableId));
    }

    /// <summary>
    /// Deterministically polls canonical 10-second live thunderstorm cloud-to-ground lightning slots in
    /// <c>(windowStart, windowEnd]</c> across loaded cells within <paramref name="cellRadius"/> of
    /// L3 (54 m) sub-cell <c>(centerSubX, centerSubZ)</c>.
    /// </summary>
    public int PollLiveThunderstormStrikes(
        int centerSubX,
        int centerSubZ,
        int cellRadius,
        WorldTimeSeconds windowStart,
        WorldTimeSeconds windowEnd,
        RockiesWeatherRegime weatherRegime,
        TempC airTempC,
        PrecipRateMmPerHour precipRate,
        List<EcoLightningStrikeEvent> eventsOut)
        => Ecohydrology.PollLiveThunderstormStrikes(
            centerSubX, centerSubZ, cellRadius, windowStart, windowEnd,
            weatherRegime, airTempC, precipRate, eventsOut);

    /// <summary>
    /// Deterministically polls live thunderstorm cloud-to-ground lightning slots in
    /// <c>(windowStart, windowEnd]</c> across loaded cells within <paramref name="cellRadius"/> of
    /// world coordinates <c>(centerXMeters, centerZMeters)</c>.
    /// </summary>
    public int PollLiveThunderstormStrikes(
        Meter centerXMeters,
        Meter centerZMeters,
        int cellRadius,
        WorldTimeSeconds windowStart,
        WorldTimeSeconds windowEnd,
        RockiesWeatherRegime weatherRegime,
        TempC airTempC,
        PrecipRateMmPerHour precipRate,
        List<EcoLightningStrikeEvent> eventsOut)
    {
        int centerSubX = WorldGrid.WorldToCoord(WorldGridLevel.L3, centerXMeters);
        int centerSubZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, centerZMeters);
        return Ecohydrology.PollLiveThunderstormStrikes(
            centerSubX, centerSubZ, cellRadius, windowStart, windowEnd,
            weatherRegime, airTempC, precipRate, eventsOut);
    }

    /// <summary>
    /// Deterministically polls live thunderstorm cloud-to-ground lightning slots in
    /// <c>(windowStart, windowEnd]</c> across loaded cells within <paramref name="cellRadius"/> of
    /// world coordinates <c>(centerXMeters, centerZMeters)</c> using the attached <see cref="Weather"/> state.
    /// </summary>
    public int PollLiveThunderstormStrikes(
        Meter centerXMeters,
        Meter centerZMeters,
        int cellRadius,
        WorldTimeSeconds windowStart,
        WorldTimeSeconds windowEnd,
        List<EcoLightningStrikeEvent> eventsOut)
    {
        RockiesWeatherModel weather = Weather;
        if (weather.Override == RockiesWeatherOverride.Auto)
        {
            int centerSubX = WorldGrid.WorldToCoord(WorldGridLevel.L3, centerXMeters);
            int centerSubZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, centerZMeters);
            return Ecohydrology.PollLiveThunderstormStrikes(
                centerSubX, centerSubZ, cellRadius, windowStart, windowEnd, eventsOut);
        }

        Meter elevAsl = Geology.SampleEffectiveAslMeters(SampleMacroElevationMeters(centerXMeters, centerZMeters));
        RockiesWeatherSample ws = weather.SampleAt(centerXMeters, centerZMeters, elevAsl, windowEnd);
        PrecipRateMmPerHour precipRate = PrecipRateMmPerHour.MmPerHour(ws.PrecipRateMmPerHour);
        return PollLiveThunderstormStrikes(
            centerXMeters, centerZMeters, cellRadius, windowStart, windowEnd,
            weather.CurrentRegime, ws.AirTempC, precipRate, eventsOut);
    }

    /// <summary>
    /// First-class queryable soil saturation fraction [0, 1] at world coordinates (<paramref name="xMeters"/>, <paramref name="zMeters"/>),
    /// reading live 2 m <see cref="Unified2mHydrology"/> when attached and covered, then
    /// <see cref="Ecohydrology"/> or deterministic terrain equilibrium saturation when uninitialized.
    /// </summary>
    public Fraction SampleSoilSaturationFrac(Meter xMeters, Meter zMeters)
    {
        IUnified2mHydrologySource? unified = Volatile.Read(ref _unified2mHydrology);
        if (unified is not null
            && unified.TrySampleAt(xMeters, zMeters, out _, out Fraction sat2m, out _, out _, out _, out _))
        {
            return sat2m.Limit01();
        }

        int subX = WorldGrid.WorldToCoord(WorldGridLevel.L3, xMeters);
        int subZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, zMeters);

        EcohydrologyField? eco = Volatile.Read(ref _ecohydrology);
        if (eco is not null && eco.TryGetCell(subX, subZ, out EcohydrologySubCellState? ecoCell) && ecoCell is not null)
            return ecoCell.SoilSaturationFrac;

        return SampleEcoSiteCondition(xMeters, zMeters).EquilSoilSaturationFrac;
    }

    /// <summary>
    /// Re-entrancy-safe authoritative soil saturation fraction [0, 1] at (<paramref name="xMeters"/>, <paramref name="zMeters"/>)
    /// intended for direct binding into <see cref="EcohydrologyField"/> per-tree/per-log/per-stick moisture queries:
    /// prefers 2 m <see cref="Unified2mHydrology"/>, then equilibrium site moisture
    /// without recursing back into <see cref="Ecohydrology"/>.
    /// </summary>
    public Fraction SampleAuthoritative2mSoilSaturationFrac(Meter xMeters, Meter zMeters)
    {
        IUnified2mHydrologySource? unified = Volatile.Read(ref _unified2mHydrology);
        if (unified is not null
            && unified.TrySampleAt(xMeters, zMeters, out _, out Fraction sat2m, out _, out _, out _, out _))
        {
            return sat2m.Limit01();
        }

        return SampleEcoSiteCondition(xMeters, zMeters).EquilSoilSaturationFrac;
    }

    /// <summary>
    /// Samples snow water equivalent (m) at (<paramref name="xMeters"/>, <paramref name="zMeters"/>)
    /// from 2 m <see cref="Unified2mHydrology"/> when attached and covered.
    /// </summary>
    public bool TrySampleWatershedSnowSweMeters(Meter xMeters, Meter zMeters, out Meter snowSweMeters)
    {
        IUnified2mHydrologySource? unified = Volatile.Read(ref _unified2mHydrology);
        if (unified is not null
            && unified.TrySampleAt(xMeters, zMeters, out Meter swe2m, out _, out _, out _, out _, out _))
        {
            snowSweMeters = swe2m;
            return true;
        }

        snowSweMeters = Meter.Zero;
        return false;
    }

    /// <summary>
    /// Samples authoritative 2 m surface water depth, flow speed, and flow direction directly from
    /// <see cref="Unified2mHydrology"/> when attached and covering (<paramref name="xMeters"/>, <paramref name="zMeters"/>).
    /// </summary>
    public bool TrySampleUnified2mSurfaceWater(
        Meter xMeters,
        Meter zMeters,
        out Meter surfaceDepthMeters,
        out SpeedMps flowSpeedMps,
        out Fraction flowDirXFrac,
        out Fraction flowDirZFrac)
    {
        IUnified2mHydrologySource? unified = Volatile.Read(ref _unified2mHydrology);
        if (unified is not null
            && unified.TrySampleAt(
                xMeters, zMeters,
                out _, out _,
                out surfaceDepthMeters, out flowSpeedMps, out flowDirXFrac, out flowDirZFrac))
        {
            return true;
        }

        surfaceDepthMeters = Meter.Zero;
        flowSpeedMps = SpeedMps.Zero;
        flowDirXFrac = Fraction.Zero;
        flowDirZFrac = Fraction.Zero;
        return false;
    }

    /// <summary>
    /// Samples the pre-Day-1 2 m climate-year moisture/snow/standing-water summary from
    /// <see cref="Unified2mHydrology"/> when attached and covering (<paramref name="xMeters"/>, <paramref name="zMeters"/>).
    /// </summary>
    public bool TrySampleUnified2mClimateSummary(
        Meter xMeters,
        Meter zMeters,
        out UnifiedCell2mClimateSummary summary)
    {
        IUnified2mHydrologySource? unified = Volatile.Read(ref _unified2mHydrology);
        if (unified is not null && unified.TrySampleClimateSummary(xMeters, zMeters, out summary))
            return true;

        summary = default;
        return false;
    }

    public Meter SampleSurfaceIceMeters(Meter xMeters, Meter zMeters)
        => Unified2mHydrology is ISurfaceWaterColumns columns
            ? columns.SampleSurfaceIceMeters(xMeters, zMeters) : Meter.Zero;

    internal void PublishWaterInputs()
    {
        if (Unified2mHydrology is ISurfaceWaterColumns columns)
            columns.PublishResidentHydrology();
    }

    internal void ApplyWaterDepth2m(Meter xMeters, Meter zMeters, Meter depthMeters,
        Meter? targetSurfaceMeters, Fraction? coverageFrac = null)
    {
        if (Unified2mHydrology is not ISurfaceWaterColumns columns ||
            !columns.ApplyWaterDepth2m(xMeters,zMeters,depthMeters,targetSurfaceMeters + ValleyDatumAslMeters,coverageFrac ?? Fraction.One))
            throw new InvalidOperationException("A water input requires a loaded watershed column.");
        Interlocked.Increment(ref _unified2mHydrologyRevision);
    }

    internal void ApplyObstacleHeight2m(Meter xMeters, Meter zMeters, Meter signedHeightMeters)
    {
        if (Unified2mHydrology is ISurfaceWaterColumns columns &&
            columns.ApplyObstacleHeight2m(xMeters, zMeters, signedHeightMeters))
            Interlocked.Increment(ref _unified2mHydrologyRevision);
    }

    /// <summary>
    /// Forwards a player-dug trench, berm, or log-dam 2 m terrain elevation edit into the attached
    /// <see cref="Unified2mHydrology"/> solver and increments <see cref="WaterStageRevision"/>.
    /// </summary>
    public void ApplyUnifiedTerrainDelta2m(Meter xMeters, Meter zMeters, Meter deltaElevMeters)
    {
        IUnified2mHydrologySource? unified = Volatile.Read(ref _unified2mHydrology);
        if (unified is null)
            return;

        unified.ApplyTerrainDelta2m(xMeters, zMeters, deltaElevMeters);
        Interlocked.Increment(ref _unified2mHydrologyRevision);
    }

    /// <summary>
    /// Samples the static physical site condition (ASL elevation, slope, northness aspect,
    /// regolith depth, equilibrium soil saturation, wind exposure, and standing-water mask)
    /// for <see cref="EcohydrologyField"/> without invoking fine 2 m erosion tiles on dry slopes.
    /// </summary>
    public EcoSiteCondition SampleEcoSiteCondition(Meter xMeters, Meter zMeters)
    {
        Fraction x = xMeters.Meters();
        Fraction z = zMeters.Meters();
        Fraction hC = SampleRawHeight(x, z);
        Meter rawElev = Meter.Meters(hC);
        Meter localElev = rawElev;
        Meter aslM = Geology.SampleEffectiveAslMeters(localElev);

        Fraction stepM = GradientCoarseStepMeters;
        Fraction twoStep = F2 * stepM;
        Fraction hXp = SampleRawHeight(x + stepM, z);
        Fraction hXm = SampleRawHeight(x - stepM, z);
        Fraction hZp = SampleRawHeight(x, z + stepM);
        Fraction hZm = SampleRawHeight(x, z - stepM);
        Fraction dhdx = (hXp - hXm) / twoStep;
        Fraction dhdz = (hZp - hZm) / twoStep;
        Fraction slopeSq = dhdx * dhdx + dhdz * dhdz;
        Fraction slope = slopeSq.Sqrt();
        AngleRad slopeRad = AngleRad.Atan2(slope, Fraction.One);
        Fraction aspectNorthCos = slope > F0_02
            ? (dhdz / slope).LimitTo(-Fraction.One, Fraction.One)
            : Fraction.Zero;
        Fraction laplacian = (hXp + hXm + hZp + hZm - Fraction.Of(4.0) * hC) / (stepM * stepM);
        Fraction northness = dhdz / (slopeSq + Fraction.Of(0.04)).Sqrt();

        RockiesGeologySample geo = Geology.SampleAtPrecomputedSurface(xMeters, zMeters, rawElev, slope, laplacian, northness);
        Meter regolithM = geo.RegolithSoilThicknessMeters;
        Fraction rockFade = ComputeHillslopeRockFade(slope);
        if (rockFade > Fraction.Zero)
            regolithM = Meter.Meters(ModelMath.Lerp(regolithM.Meters(), RockPocketRegolithMeters.Meters(), rockFade));

        bool isFluvial = TrySampleUnified2mClimateSummary(xMeters,zMeters,out var hydroperiod)
            && EcohydrologySpinupEngine.ExcludesTerrestrialStems(in hydroperiod);
        Fraction aspectMoist = Fraction.Of(0.11) * aspectNorthCos;
        Fraction slopeDrain = Fraction.Of(0.18) * ModelMath.SmoothStep(Fraction.Of(0.12), Fraction.Of(0.55), slope);
        Fraction moistureNoise = (Fbm2(x * F0_016, z * F0_016, _seedMoisture) - F0_5) * Fraction.Of(0.14);
        Fraction equilSat = (Fraction.Of(0.46) + aspectMoist + moistureNoise - slopeDrain)
            .LimitTo(Fraction.Of(0.20), Fraction.Of(0.92));
        if (hydroperiod.HasObservation)
            equilSat = hydroperiod.MeanGrowingSeasonSoilSatFrac;

        Fraction elevWindT = ModelMath.SmoothStep(Meter.Create(2900.0), Meter.Create(3600.0), aslM);
        SpeedMps meanWind = SpeedMps.Mps(ModelMath.Lerp(Fraction.Of(3.0), Fraction.Of(10.8), elevWindT));
        SpeedMps gustWind = SpeedMps.Mps(ModelMath.Lerp(Fraction.Of(15.5), Fraction.Of(34.0), elevWindT));
        Fraction horizonShade = (Fraction.Of(0.96)
            - Fraction.Of(0.08) * ModelMath.SmoothStep(Fraction.Zero, Fraction.Of(0.60), slope) * Fraction.Max(Fraction.Zero, aspectNorthCos))
            .LimitTo(Fraction.Of(0.65), Fraction.One);

        return new EcoSiteCondition(
            elevationMeters: aslM,
            slopeRad: slopeRad,
            aspectNorthCos: aspectNorthCos,
            horizonShadeFrac: horizonShade,
            regolithDepthMeters: regolithM,
            equilSoilSaturationFrac: equilSat,
            meanWindSpeedMps: meanWind,
            gustWindSpeedMps: gustWind,
            prevailingWindYawRad: _windClimate.At(xMeters, zMeters).PrevailingYawRad,
            isFluvialChannel: isFluvial,
            worldXMeters: xMeters,
            worldZMeters: zMeters);
    }

    private bool IsEcoStemSiteClear(Meter xMeters, Meter zMeters, Meter clearanceRadiusMeters)
    {
        Fraction x = xMeters.Meters();
        Fraction z = zMeters.Meters();
        Meter localElev = RawElevationAt(xMeters, zMeters);
        Fraction h = localElev.Meters();

        // 1. Pure static raw-surface gradients (zero DynamicWater bed edits).
        (Fraction dhdx, Fraction dhdz) = SampleRawGradient(x, z, GradientCoarseStepMeters);
        Fraction slope = (dhdx * dhdx + dhdz * dhdz).Sqrt();
        Fraction slopePct = slope * F100;

        // Bedrock is exposed only where hillslope soil retention fails (no altitude wall).
        if (ComputeHillslopeRockFade(slope) >= BedrockExposureFadeThreshold)
            return false;

        Fraction trailWave = (Fbm2(x * F0_0035 + F2_4, z * F0_0035 - F6_1, _seedTrail) - F0_5).Abs();
        bool onTrailBand = trailWave < F0_0024
            && IsElevationInTrailBand(h)
            && slopePct < TrailMaxSlopePct;

        Fraction northFacing = slope > F0_02 ? dhdz / slope : Fraction.Zero;
        bool isSnowCandidate = IsSnowLineSurface(x, z, h, northFacing, slopePct, Fraction.Zero);
        bool needFineGrad = onTrailBand || isSnowCandidate || slopePct >= FracturedFaceCoarseSlopePct;

        if (needFineGrad)
        {
            (Fraction fineDhDx, Fraction fineDhDz) = SampleRawGradient(x, z, GradientFineStepMeters);
            Fraction localSlopePct = (fineDhDx * fineDhDx + fineDhDz * fineDhDz).Sqrt() * F100;

            if (onTrailBand && localSlopePct < TrailMaxLocalSlopePct)
            {
                (Fraction step1DhDx, Fraction step1DhDz) = SampleRawGradient(x, z, GradeSampleStepMeters);
                Fraction oneMeterSlopePct = (step1DhDx * step1DhDx + step1DhDz * step1DhDz).Sqrt() * F100;
                if (oneMeterSlopePct < TrailMaxLocalSlopePct)
                    return false;
            }

            if (slopePct >= FracturedFaceCoarseSlopePct && localSlopePct >= FracturedFaceLocalSlopePct)
                return false;
        }

        // Read only committed pages during ecological generation. Sample the trunk
        // perimeter directly so a dry bar inside a meander remains available.
        bool Clear(Meter px, Meter pz)
        {
            return !TrySampleUnified2mClimateSummary(px,pz,out var history)
                || !EcohydrologySpinupEngine.ExcludesTerrestrialStems(in history);
        }
        Meter r = clearanceRadiusMeters;
        Meter d = r * DiagonalRootOffset;
        return Clear(xMeters,zMeters) && (r <= Meter.Zero ||
            (Clear(xMeters-r,zMeters) && Clear(xMeters+r,zMeters)
            && Clear(xMeters,zMeters-r) && Clear(xMeters,zMeters+r)
            && Clear(xMeters-d,zMeters-d) && Clear(xMeters+d,zMeters-d)
            && Clear(xMeters-d,zMeters+d) && Clear(xMeters+d,zMeters+d)));
    }

    private (Fraction DhDx, Fraction DhDz) SampleRawGradient(Fraction x, Fraction z, Fraction stepMeters)
    {
        Fraction hx1 = SampleRawHeight(x + stepMeters, z);
        Fraction hx0 = SampleRawHeight(x - stepMeters, z);
        Fraction hz1 = SampleRawHeight(x, z + stepMeters);
        Fraction hz0 = SampleRawHeight(x, z - stepMeters);
        Fraction twoStep = F2 * stepMeters;
        return ((hx1 - hx0) / twoStep, (hz1 - hz0) / twoStep);
    }

    private WatershedTickWeatherFrameBuilder GetOrCreateBaselineAutoFrameBuilderLocked(RockiesWeatherModel weather)
    {
        if (weather.ResetRevision != _baselineAutoResetRevision || _baselineAutoFrameBuilder is null)
        {
            _baselineAutoFrameBuilder = WatershedWeatherSamplers.CreateRockiesTickFrameBuilder(
                weather.CreateAutoBaselineClone());
            _baselineAutoResetRevision = weather.ResetRevision;
        }
        return _baselineAutoFrameBuilder;
    }

    private (WorldTimeSeconds WaterYearStart, EcoMetTickSampler MetSampler) CreateEcoWeatherAnchor(RockiesWeatherModel weather)
    {
        long wyStartDay = RockiesWeatherModel.ComputeWaterYearStartDay(
            WatershedWeatherSamplers.ComputeImmutableStartDayOfYear(weather));
        WorldTimeSeconds wyStart = WorldTimeSeconds.FromDays(Fraction.Of(wyStartDay));
        Fraction startTotalDays = WatershedWeatherSamplers.ComputeImmutableStartTotalDays(weather);
        Fraction sixHoursSec = Fraction.Of(6.0) * SecondsPerHourFrac;
        Fraction half = Fraction.Of(0.5);
        WatershedTickWeatherFrameBuilder baselineFrameBuilder = GetOrCreateBaselineAutoFrameBuilderLocked(weather);
        RockiesWeatherModel baselineAutoWeather = weather.CreateAutoBaselineClone();
        WatershedTickWeatherFrameBuilder frameBuilder = WatershedWeatherSamplers.CreateRockiesTickFrameBuilder(weather);

        EcoMetTickSampler sampler = (ulong _, WorldTimeSeconds worldTime, WorldSeconds durationSeconds, in EcoSiteCondition site, bool _) =>
        {
            Fraction totalDays = startTotalDays + worldTime.ToWorldDays();
            long dayFloor = totalDays.FloorToLong();
            int doy = (int)(((dayFloor % 365L) + 365L) % 365L) + 1;
            if (durationSeconds >= SecondsPerDay)
            {
                WatershedTickWeatherFrame frame = (worldTime < WorldTimeSeconds.Epoch ? baselineFrameBuilder : frameBuilder)(
                    worldTime, durationSeconds, true);
                Fraction ny = site.SlopeRad.Radians().Cos();
                Fraction nz = -site.AspectNorthCos * site.SlopeRad.Radians().Sin();
                WatershedWeatherForcing forcing = frame.EvaluateAt(
                    site.WorldXMeters,
                    site.WorldZMeters,
                    site.ElevationMeters,
                    Fraction.Zero,
                    ny,
                    nz);
                return EcohydrologyField.BuildDailyEcoMetTickFromForcing(in site, in forcing, doy);
            }

            RockiesWeatherModel activeWeather = worldTime < WorldTimeSeconds.Epoch ? baselineAutoWeather : weather;
            RockiesWeatherSample ws = activeWeather.SampleAt(
                site.WorldXMeters,
                site.WorldZMeters,
                site.ElevationMeters,
                worldTime + durationSeconds * half);
            WorldTimeSeconds dawnTime = WorldTimeSeconds.Seconds(
                Fraction.Of(worldTime.ToWorldDays().FloorToLong()) * SecondsPerDayFrac + sixHoursSec);
            RockiesWeatherSample dawnSample = activeWeather.SampleAt(
                site.WorldXMeters,
                site.WorldZMeters,
                site.ElevationMeters,
                dawnTime);
            TempC dailyMin = TempC.Min(ws.AirTempC, dawnSample.AirTempC);
            return EcoMetTick.FromWeatherSample(in ws, doy, dailyMin, site.ElevationMeters, durationSeconds);
        };
        return (wyStart, sampler);
    }

    public WaterSample SampleWatershedWater(Meter XMeters, Meter ZMeters)
    {
        SampleWatershedCell(XMeters, ZMeters, out _, out WaterSample hydroSample);
        return hydroSample;
    }

    /// <summary>Single-pass static terrain elevation and authoritative hydrology readout without 2D dynamic overrides.</summary>
    /// <returns>Whether the watershed supplied routed velocity at this point.</returns>
    internal bool SampleWatershedCell(Meter XMeters, Meter ZMeters, out Meter staticBedMeters, out WaterSample hydroSample)
        => SampleWatershedCell(XMeters, ZMeters, out staticBedMeters, out hydroSample, out _);

    internal bool SampleWatershedCell(Meter XMeters, Meter ZMeters, out Meter staticBedMeters, out WaterSample hydroSample,
        out Meter parentBedDeltaMeters, bool measureSection = true, ILiveWaterView? view = null)
    {
        var solved = LocalFluvialErosion.SampleSurfaceAndIncision(XMeters,ZMeters);
        return SampleWatershedCellCore(XMeters,ZMeters,in solved,out staticBedMeters,out hydroSample,out parentBedDeltaMeters,measureSection,view);
    }

    private Meter NaturalBedChange(Meter xMeters, Meter zMeters)
    {
        return Volatile.Read(ref _unified2mHydrology) is IMobileBedSource bed &&
            bed.TrySampleBedDeltaMeters(xMeters,zMeters,out Meter delta) ? delta : Meter.Zero;
    }

    private bool SampleWatershedCellCore(
        Meter XMeters,
        Meter ZMeters,
        in LocalFluvialSample fluvial,
        out Meter staticBedMeters,
        out WaterSample hydroSample,
        out Meter parentBedDeltaMeters, bool measureSection = true, ILiveWaterView? view = null)
    {
        var unified = Volatile.Read(ref _unified2mHydrology);
        Meter? stage = null;
        Fraction sat2m = Fraction.Zero, dirX2m = Fraction.Zero, dirZ2m = Fraction.Zero;
        SpeedMps speed2m = SpeedMps.Zero;
        bool covered;
        if ((view ?? unified as IMobileBedSource) is IMobileBedSource bed)
        {
            covered = bed.TrySampleColumn(XMeters, ZMeters, out parentBedDeltaMeters, out stage,
                out sat2m, out speed2m, out dirX2m, out dirZ2m);
        }
        else
        {
            parentBedDeltaMeters = Meter.Zero;
            covered = unified != null && unified.TrySampleAt(XMeters, ZMeters, out _, out sat2m,
                out _, out speed2m, out dirX2m, out dirZ2m);
            if (covered && unified!.TrySampleSurfaceStageAt(XMeters, ZMeters, out Meter eta))
                stage = eta;
        }
        staticBedMeters = fluvial.SurfaceElevMeters + parentBedDeltaMeters
            + DynamicWater.SampleBedDeltaMeters(XMeters, ZMeters);

        if (covered && unified != null)
        {
            // Compare the unrounded head in BuildUnified2mWaterSample. Meter.Max
            // rounds to micrometres and would erase a shallower physical film.
            Meter depth2m = stage is Meter asl
                ? (asl - ValleyDatumAslMeters) - staticBedMeters
                : Meter.Zero;
            hydroSample = BuildUnified2mWaterSample(
                view ?? unified as IWaterSectionSource, XMeters, ZMeters, staticBedMeters, in fluvial,
                sat2m, depth2m, speed2m, dirX2m, dirZ2m, measureSection);
            return true;
        }

        hydroSample = WaterSample.Dry(staticBedMeters,
            Meter.Max(Meter.Zero, fluvial.BedCarveMeters - parentBedDeltaMeters));
        return false;
    }

    private static WaterSample BuildUnified2mWaterSample(
        IWaterSectionSource? sections, Meter xMeters, Meter zMeters, Meter staticBedMeters,
        in LocalFluvialSample fluvial,
        Fraction sat2m,
        Meter depth2m,
        SpeedMps speed2m,
        Fraction dirX2m,
        Fraction dirZ2m, bool measureSection)
    {
        Meter bedCarve = Meter.Max(Meter.Zero, fluvial.BedCarveMeters + (fluvial.SurfaceElevMeters-staticBedMeters));
        if (depth2m.Meters() <= Fraction.Zero)
        {
            return new WaterSample(staticBedMeters, Meter.Zero, Meter.Zero,
                bedCarve, SpeedMps.Zero, DischargeM3PerSec.Zero, Fraction.Zero, Fraction.Zero,
                sat2m.Limit01(), ChannelSlope.Zero, FroudeNumber.Zero);
        }

        Fraction dLen = (dirX2m * dirX2m + dirZ2m * dirZ2m).Sqrt();
        Fraction fx = dLen > F1e_6 ? dirX2m / dLen : Fraction.Zero;
        Fraction fz = dLen > F1e_6 ? dirZ2m / dLen : Fraction.Zero;

        // Integrate the signed flux on the local normal, at the resolution of the
        // routed water. Opposing currents subtract. No preferred section at rest.
        Meter widthM = Meter.Zero;
        DischargeM3PerSec qEst = DischargeM3PerSec.Zero;
        ChannelSlope slope = ChannelSlope.Zero;
        if (speed2m > SpeedMps.Zero && dLen > F1e_6)
        {
            if (measureSection && sections != null)
                sections.MeasureSection(xMeters,zMeters,fx,fz,out widthM,out qEst);
            Fraction ratio = UnifiedWatershedConstants.ManningN.N() * speed2m.Mps()
                / depth2m.Meters().Pow(Fraction.Of(2.0 / 3.0));
            slope = ChannelSlope.Ratio(ratio * ratio);
        }

        FroudeNumber froude = FroudeNumber.From(speed2m, depth2m);

        return new WaterSample(
            staticBedMeters + depth2m,
            depth2m,
            widthM,
            bedCarve,
            speed2m,
            qEst,
            fx,
            fz,
            Fraction.One,
            slope,
            froude);
    }

    /// <summary>True when (X, Z) lies on the backcountry trail corridor, even where wet banks override SurfaceAt to gravel.</summary>
    public bool IsTrailAt(Meter XMeters, Meter ZMeters)
    {
        Fraction x = XMeters.Meters();
        Fraction z = ZMeters.Meters();
        Fraction trailWave = (Fbm2(x * F0_0035 + F2_4, z * F0_0035 - F6_1, _seedTrail) - F0_5).Abs();
        if (trailWave >= F0_0024)
            return false;
        Fraction h = SampleHeight(x, z);
        if (!IsElevationInTrailBand(h))
            return false;
        (Fraction dhdx, Fraction dhdz) = SampleGradient(x, z, GradientCoarseStepMeters);
        Fraction slopePct = (dhdx * dhdx + dhdz * dhdz).Sqrt() * F100;
        if (slopePct >= TrailMaxSlopePct)
            return false;
        (Fraction localDhDx, Fraction localDhDz) = SampleGradient(x, z, GradeSampleStepMeters);
        Fraction local1mSlopePct = (localDhDx * localDhDx + localDhDz * localDhDz).Sqrt() * F100;
        if (local1mSlopePct >= TrailMaxLocalSlopePct)
            return false;
        (Fraction fineDhDx, Fraction fineDhDz) = SampleGradient(x, z, GradientFineStepMeters);
        Fraction fineSlopePct = (fineDhDx * fineDhDx + fineDhDz * fineDhDz).Sqrt() * F100;
        return fineSlopePct < TrailMaxLocalSlopePct;
    }

    /// <summary>
    /// Tests current inundation over the circular footprint.
    /// </summary>
    public bool IsClearOfFluvialChannel(Meter xMeters, Meter zMeters, Meter footprintRadiusMeters)
    {
        Fraction r = footprintRadiusMeters.Meters().LimitTo(Fraction.Zero, FMaxElev);
        WaterSample ws = WaterAt(xMeters, zMeters);
        return IsClearOfFluvialChannelWithSample(xMeters, zMeters, in ws, r);
    }

    /// <summary>
    /// Returns true when a riparian-adapted plant (willow/alder shrub, sedge, rush) clears active
    /// submerged channel water by <paramref name="clearanceRadiusMeters"/> while permitting moist,
    /// carved creek banks right up to the wetted channel margin.
    /// </summary>
    public bool IsClearForRiparianPlant(Meter xMeters, Meter zMeters, Meter clearanceRadiusMeters)
    {
        return IsRootFootprintDry(xMeters, zMeters, clearanceRadiusMeters, allowWetBank: true);
    }

    /// <summary>Herbaceous upland plants need an exposed, unsaturated footprint. Past incision alone does not exclude them.</summary>
    public bool IsClearForUplandGroundCover(Meter xMeters, Meter zMeters, Meter footprintRadiusMeters)
    {
        return IsRootFootprintDry(xMeters, zMeters, footprintRadiusMeters, allowWetBank: false);
    }

    // [D] Eight perimeter probes resolve the small root zone independently of
    // mean reach width. Test the center too, including bars between two channels.
    private static readonly Fraction DiagonalRootOffset = Fraction.One / Fraction.Of(2).Sqrt();
    private static readonly Meter RootWaterThresholdMeters = Meter.Create(0.005);

    private bool IsRootFootprintDry(Meter x, Meter z, Meter radius, bool allowWetBank)
    {
        static bool Dry(in WaterSample s) => !s.IsSubmerged && s.WaterDepthMeters <= RootWaterThresholdMeters;
        bool Exposed(Meter px, Meter pz, out WaterSample live)
        {
            live = WaterAt(px,pz);
            return Dry(in live);
        }
        if (!Exposed(x, z, out WaterSample center) || (!allowWetBank && center.WetnessFrac > FFluvialClearanceMaxWetnessFrac))
            return false;
        if (radius <= Meter.Zero) return true;
        Meter d = radius * DiagonalRootOffset;
        return Exposed(x + radius, z, out _) && Exposed(x - radius, z, out _)
            && Exposed(x, z + radius, out _) && Exposed(x, z - radius, out _)
            && Exposed(x + d, z + d, out _) && Exposed(x - d, z + d, out _)
            && Exposed(x + d, z - d, out _) && Exposed(x - d, z - d, out _);
    }

    private bool IsClearOfFluvialChannelWithSample(
        Meter xMeters,
        Meter zMeters,
        in WaterSample ws,
        Fraction footprintRadiusFrac)
    {
        return !ws.IsSubmerged && (footprintRadiusFrac <= Fraction.Zero ||
            IsRootFootprintDry(xMeters,zMeters,Meter.Meters(footprintRadiusFrac),allowWetBank:true));
    }

    /// <summary>Ground surface name at (X, Z), keyed to the body's terrain table:
    /// grass, dirt, rock, snow, gravel, road, sand, or mud.</summary>
    public string SurfaceAt(Meter XMeters, Meter ZMeters)
    {
        Fraction x = XMeters.Meters();
        Fraction z = ZMeters.Meters();
        SampleEffectiveSiteState(XMeters, ZMeters, x, z, out Fraction h, out WaterSample water);
        return ClassifyAtSampled(XMeters, ZMeters, x, z, h, in water, needOneMeterSlope: false, out _);
    }

    /// <summary>Single-pass site evaluation returning carved elevation, water sample,
    /// surface classification, and 1 m ground steepness without re-evaluating raw height
    /// or hydrology redundantly.</summary>
    internal void SampleSite(
        Meter XMeters,
        Meter ZMeters,
        out Meter ElevationMeters,
        out GradePct SteepnessPct,
        out WaterSample Water,
        out string Surface)
    {
        Fraction x = XMeters.Meters();
        Fraction z = ZMeters.Meters();
        SampleEffectiveSiteState(XMeters, ZMeters, x, z, out Fraction h, out Water);
        ElevationMeters = Meter.Meters(h);
        Surface = ClassifyAtSampled(XMeters, ZMeters, x, z, h, in Water, needOneMeterSlope: true, out Fraction oneMeterSlopePct);
        if (oneMeterSlopePct < Fraction.Zero)
        {
            (Fraction dhdx, Fraction dhdz) = SampleGradient(x, z, GradeSampleStepMeters);
            oneMeterSlopePct = (dhdx * dhdx + dhdz * dhdz).Sqrt() * F100;
        }
        SteepnessPct = GradePct.Percent(oneMeterSlopePct.LimitTo(Fraction.Zero, MaxReportedGradePct));
    }

    private void SampleEffectiveSiteState(
        Meter xMeters,
        Meter zMeters,
        Fraction x,
        Fraction z,
        out Fraction heightMeters,
        out WaterSample water)
    {
        SampleWatershedCell(xMeters, zMeters, out Meter staticBedM, out WaterSample staticWater);
        Fraction h = staticBedM.Meters();
        heightMeters = h;
        water = DynamicWater.ResolveNaturalPointWater(xMeters, zMeters, staticBedM, in staticWater);
    }

    private string ClassifyAtSampled(
        Meter xMeters,
        Meter zMeters,
        Fraction x,
        Fraction z,
        Fraction h,
        in WaterSample water,
        bool needOneMeterSlope,
        out Fraction oneMeterSlopePct)
    {
        oneMeterSlopePct = Fraction.Of(-1.0);
        if (water.IsSubmerged || water.WetnessFrac >= SaturatedBankWetnessFrac)
            return ClassifySaturatedGround(xMeters,zMeters);
        (Fraction dhdx, Fraction dhdz) = SampleGradient(x, z, GradientCoarseStepMeters);
        Fraction slope = (dhdx * dhdx + dhdz * dhdz).Sqrt();
        Fraction slopePct = slope * F100;
        Fraction northFacing = slope > F0_02 ? dhdz / slope : Fraction.Zero;

        Fraction trailWave = (Fbm2(x * F0_0035 + F2_4, z * F0_0035 - F6_1, _seedTrail) - F0_5).Abs();
        bool onTrailCandidate = trailWave < F0_0024
            && IsElevationInTrailBand(h)
            && slopePct < TrailMaxSlopePct;
        bool needFineRockCheck = Geology.SampleEffectiveAslMeters(Meter.Meters(h)) >= TrueRockiesAlpineFineLowAslMeters;
        bool needFineSlope = onTrailCandidate || needFineRockCheck || slopePct >= F25;

        Fraction localSlopePct = slopePct;
        if (needFineSlope)
        {
            (Fraction localDhDx, Fraction localDhDz) = SampleGradient(x, z, GradientFineStepMeters);
            localSlopePct = (localDhDx * localDhDx + localDhDz * localDhDz).Sqrt() * F100;
        }
        if (needOneMeterSlope || onTrailCandidate)
        {
            (Fraction step1DhDx, Fraction step1DhDz) = SampleGradient(x, z, GradeSampleStepMeters);
            oneMeterSlopePct = (step1DhDx * step1DhDx + step1DhDz * step1DhDz).Sqrt() * F100;
        }
        Fraction effective1mSlopePct = oneMeterSlopePct >= Fraction.Zero ? oneMeterSlopePct : slopePct;
        return ClassifySurface(xMeters, zMeters, x, z, h, slopePct, localSlopePct, effective1mSlopePct, northFacing, in water);
    }

    /// <summary>Signed ground grade facing a horizontal travel vector (DirX, DirZ):
    /// positive climbing, negative descending.</summary>
    public GradePct GradeAlong(Meter XMeters, Meter ZMeters, Fraction DirX, Fraction DirZ)
    {
        Fraction len = (DirX * DirX + DirZ * DirZ).Sqrt();
        if (len < F1e_6)
            return GradePct.Pct(0.0);
        Fraction dx = DirX / len;
        Fraction dz = DirZ / len;

        Fraction x = XMeters.Meters();
        Fraction z = ZMeters.Meters();
        Fraction hAhead = SampleHeight(x + dx * GradeSampleStepMeters, z + dz * GradeSampleStepMeters);
        Fraction hBehind = SampleHeight(x - dx * GradeSampleStepMeters, z - dz * GradeSampleStepMeters);
        Fraction gradePct = ((hAhead - hBehind) / (F2 * GradeSampleStepMeters) * F100)
            .LimitTo(-MaxReportedGradePct, MaxReportedGradePct);
        return GradePct.Percent(gradePct);
    }

    /// <summary>Steepest local slope magnitude at (X, Z), always non-negative.</summary>
    public GradePct SteepnessPctAt(Meter XMeters, Meter ZMeters)
    {
        (Fraction dhdx, Fraction dhdz) = SampleGradient(XMeters.Meters(), ZMeters.Meters(), GradeSampleStepMeters);
        Fraction slopePct = ((dhdx * dhdx + dhdz * dhdz).Sqrt() * F100)
            .LimitTo(Fraction.Zero, MaxReportedGradePct);
        return GradePct.Percent(slopePct);
    }

    /// <summary>Local terrain partial derivatives (dY/dX, dY/dZ) for normals and posture.</summary>
    public (Fraction DhDx, Fraction DhDz) GradientAt(Meter XMeters, Meter ZMeters)
        => SampleGradient(XMeters.Meters(), ZMeters.Meters(), GradeSampleStepMeters);

    /// <summary>Plain-English compass aspect of the slope at (X, Z) ("north-facing", "level", etc.).</summary>
    public string AspectAt(Meter XMeters, Meter ZMeters)
    {
        (Fraction dhdx, Fraction dhdz) = SampleGradient(XMeters.Meters(), ZMeters.Meters(), GradeSampleStepMeters);
        Fraction slope = (dhdx * dhdx + dhdz * dhdz).Sqrt();
        if (slope < F0_05) return "level";
        // Downhill direction is (-dhdx, -dhdz); -Z is North, +X is East.
        Fraction angle = Fraction.Atan2(-dhdx, dhdz); // 0 = North (-Z), +pi/2 = East (+X)
        Fraction deg = angle * FRadToDeg + F360;
        deg = deg - (deg / F360).Floor() * F360;
        if (deg < F22_5 || deg >= F337_5) return "north-facing";
        if (deg < F67_5) return "northeast-facing";
        if (deg < F112_5) return "east-facing";
        if (deg < F157_5) return "southeast-facing";
        if (deg < F202_5) return "south-facing";
        if (deg < F247_5) return "southwest-facing";
        if (deg < F292_5) return "west-facing";
        return "northwest-facing";
    }

    private (Fraction DhDx, Fraction DhDz) SampleGradient(Fraction x, Fraction z, Fraction stepMeters)
    {
        Fraction hx1 = SampleHeight(x + stepMeters, z);
        Fraction hx0 = SampleHeight(x - stepMeters, z);
        Fraction hz1 = SampleHeight(x, z + stepMeters);
        Fraction hz0 = SampleHeight(x, z - stepMeters);
        Fraction twoStep = F2 * stepMeters;
        return ((hx1 - hx0) / twoStep, (hz1 - hz0) / twoStep);
    }

    private Fraction SampleStaticHeight(Fraction x, Fraction z)
        => (LocalFluvialErosion.SampleErodedElevationMeters(Meter.Meters(x), Meter.Meters(z))
            + NaturalBedChange(Meter.Meters(x), Meter.Meters(z))).Meters();

    private Fraction SampleHeight(Fraction x, Fraction z)
    {
        Fraction h = SampleStaticHeight(x, z);
        if (DynamicWater.HasBedEdits)
        {
            Fraction delta = DynamicWater.SampleBedDeltaMeters(Meter.Meters(x), Meter.Meters(z)).Meters();
            h = (h + delta).LimitTo(_minSeaLevelLocalMeters, FMaxElev);
        }
        return h;
    }

    private Fraction SampleRawHeight(Fraction x, Fraction z)
        => VoronoiTerrain.SampleLocalElevationMeters(Meter.Meters(x), Meter.Meters(z)).Meters().LimitTo(_minSeaLevelLocalMeters, FMaxElev);

    private string ClassifySurface(
        Meter xMeters,
        Meter zMeters,
        Fraction x,
        Fraction z,
        Fraction h,
        Fraction slopePct,
        Fraction localSlopePct,
        Fraction oneMeterSlopePct,
        Fraction northFacing,
        in WaterSample water,
        bool allowRoad = true)
    {
        // Winding valley-contour backcountry trail (narrow packed granite-grit footpath, never cutting across steep banks or stream beds).
        if (allowRoad)
        {
            Fraction trailWave = (Fbm2(x * F0_0035 + F2_4, z * F0_0035 - F6_1, _seedTrail) - F0_5).Abs();
            if (trailWave < F0_0024
                && IsElevationInTrailBand(h)
                && slopePct < TrailMaxSlopePct
                && localSlopePct < TrailMaxLocalSlopePct
                && oneMeterSlopePct < TrailMaxLocalSlopePct
                && IsClearOfFluvialChannelWithSample(xMeters, zMeters, in water, Fraction.Zero))
                return "road";
        }

        // Aspect-aware alpine snowline: shaded north-facing slopes hold snow lower than sunny south faces,
        // restricted to high alpine bowls and concave gullies so steep granite spires remain exposed rock.
        if (IsSnowLineSurface(x, z, h, northFacing, slopePct, localSlopePct))
            return "snow";

        // Bedrock is exposed only where hillslope soil retention fails (regolith fade >= 0.85, ~tan 38 deg) or on
        // fractured faces steep at both the 4 m and 1.5 m scale. Elevation never forces rock.
        if (IsBedrockExposed(slopePct, localSlopePct))
            return "rock";

        // Talus / scree: frost-shattered debris at the angle of repose, present only above timberline.
        Meter effAsl = Geology.SampleEffectiveAslMeters(Meter.Meters(h));
        if (slopePct >= ComputeTalusOnsetSlopePct(effAsl))
            return "gravel";

        // Vegetated ground: forest-floor / meadow / tundra turf with patchy bare soil. Bare patches grow with slope
        // (raveling, litter-free mineral soil) and with fellfield wind exposure above timberline.
        Fraction moisture = Fbm2(x * F0_016, z * F0_016, _seedMoisture);
        Fraction steepBare = ModelMath.SmoothStep(F14, F58, slopePct);
        Fraction fellfield = ModelMath.SmoothStep(
            TrueRockiesTimberlineAslMeters, TrueRockiesTimberlineAslMeters + FellfieldBlendAboveTimberlineMeters, effAsl);
        Fraction dirtThreshold = DirtPatchBaseMoisture + DirtPatchSteepBonus * steepBare + DirtPatchFellfieldBonus * fellfield;
        if (moisture < dirtThreshold)
            return "dirt";

        return "grass";
    }

    private bool IsElevationInTrailBand(Fraction h)
        => Geology.SampleEffectiveAslMeters(Meter.Meters(h)) < TrueRockiesTrailMaxAslMeters;

    private bool IsSnowLineSurface(
        Fraction x,
        Fraction z,
        Fraction h,
        Fraction northFacing,
        Fraction slopePct,
        Fraction localSlopePct)
    {
        if (slopePct >= SnowMaxSlopePct || localSlopePct >= SnowMaxLocalSlopePct)
            return false;
        Fraction noise01 = ValueNoise(x * F0_010, z * F0_010, _seedMoisture + 19) - F0_5;
        Meter effAsl = Geology.SampleEffectiveAslMeters(Meter.Meters(h));
        Meter snowLineAsl = TrueRockiesSnowLineBaseAslMeters
            - TrueRockiesSnowLineNorthDropAslMeters * northFacing
            + Meter.Meters(noise01 * TrueRockiesSnowLineNoiseAmpMeters);
        return effAsl >= snowLineAsl;
    }

    // Wentworth particle-size boundaries. Water classification does not assign substrate.
    private string ClassifySaturatedGround(Meter xMeters, Meter zMeters)
    {
        if (!LocalFluvialErosion.StageBCoverage.TrySampleSolvedAt(xMeters,zMeters,true,out var s))
            return "dirt";
        if (s.RegolithThicknessMeters + NaturalBedChange(xMeters,zMeters)
            + DynamicWater.SampleBedDeltaMeters(xMeters,zMeters) <= Meter.Zero) return "rock";
        if (s.BaseGrainD50Meters >= Meter.Create(0.002)) return "gravel";
        return s.BaseGrainD50Meters >= Meter.Create(0.0000625) ? "sand" : "mud";
    }

    /// <summary>
    /// Hillslope soil-retention fade shared by regolith depth, ecohydrology site conditions, and surface
    /// classification: 0 on stable ground, 1 where soil cannot be retained (Roering et al. 1999; Carson &amp; Kirkby 1972).
    /// </summary>
    private static Fraction ComputeHillslopeRockFade(Fraction slopeFrac)
        => ModelMath.SmoothStep(HillslopeRetentionSlopeLowFrac, HillslopeRetentionSlopeHighFrac, slopeFrac);

    private static bool IsBedrockExposed(Fraction slopePct, Fraction localSlopePct)
        => ComputeHillslopeRockFade(slopePct / F100) >= BedrockExposureFadeThreshold
           || (slopePct >= FracturedFaceCoarseSlopePct && localSlopePct >= FracturedFaceLocalSlopePct);

    /// <summary>Scree angle-of-repose onset slope (%): never below the rock threshold below timberline, easing to ~30 deg above it.</summary>
    private static Fraction ComputeTalusOnsetSlopePct(Meter effAsl)
        => ModelMath.Lerp(
            F78, F58,
            ModelMath.SmoothStep(
                TrueRockiesTimberlineAslMeters - TalusBlendBelowTimberlineMeters,
                TrueRockiesTimberlineAslMeters + TalusBlendAboveTimberlineMeters,
                effAsl));

    private static Fraction Fbm2(Fraction x, Fraction z, int seed)
        => ValueNoise(x, z, seed) * FFbm2W0
         + ValueNoise(x * F2_03, z * F2_03, seed + 37) * FFbm2W1;

    private static Fraction ValueNoise(Fraction x, Fraction z, int seed)
    {
        int x0 = x.FloorToInt();
        int z0 = z.FloorToInt();
        Fraction fx = x - Fraction.Of(x0);
        Fraction fz = z - Fraction.Of(z0);
        Fraction u = Fade(fx);
        Fraction v = Fade(fz);

        Fraction v00 = Hash01Frac(x0, z0, seed);
        Fraction v10 = Hash01Frac(x0 + 1, z0, seed);
        Fraction v01 = Hash01Frac(x0, z0 + 1, seed);
        Fraction v11 = Hash01Frac(x0 + 1, z0 + 1, seed);

        Fraction a = v00 + (v10 - v00) * u;
        Fraction b = v01 + (v11 - v01) * u;
        return a + (b - a) * v;
    }

    private static Fraction Fade(Fraction t) => t * t * t * (t * (t * F6 - F15) + F10);

    private static Fraction Hash01Frac(long x, long z, int seed)
    {
        unchecked
        {
            ulong h = (ulong)x * 0x9E3779B97F4A7C15UL
                ^ (ulong)z * 0xBF58476D1CE4E5B9UL
                ^ (ulong)(uint)seed * 0x94D049BB133111EBUL;
            return Fraction.Of(ModelMath.SplitMix64(h) >> 11) * HashScaleFrac;
        }
    }

    private static int MixSeed(int seed, int salt)
    {
        unchecked
        {
            int h = seed ^ (salt * 374761393);
            h = (h ^ (h >> 13)) * 1274126177;
            return h ^ (h >> 16);
        }
    }
}
