using System;
using System.Threading;

namespace MikeSurvival.Model;

/// <summary>
/// Unbounded, deterministic 1:1 Colorado Rockies wilderness geology field powered by
/// Stage A <see cref="VoronoiRockiesTerrain"/> and continuous 2 m Stage B sub-basin carving
/// (<see cref="StageBCoverageManager"/>): computes elevation, slope, aspect, hydrology,
/// and surface classification for any (X, Z) coordinate from a world seed so both the body
/// simulation and any streaming 3D shell read identical ground forever.
/// </summary>
public sealed partial class TerrainField : IDisposable
{
    private static readonly Fraction TrailMaxSlopePct = Fraction.Of(16.5);
    private static readonly Fraction TrailMaxLocalSlopePct = Fraction.Of(18.0);
    private static readonly Meter TrailMaxAslMeters = Meter.Create(3320.0);
    private static readonly Fraction FluvialClearanceMaxWetnessFrac = EcohydrologySubCellState.FieldCapacitySatFrac;
    private static readonly Fraction SnowMaxSlopePct = Fraction.Of(24.0);
    private static readonly Fraction SnowMaxLocalSlopePct = Fraction.Of(28.0);
    private static readonly Fraction AlpineTalusOnsetSlopePct = Fraction.Of(58.0);
    // Strictly above the 78.40% root of ComputeHillslopeRockFade == 0.85 so sub-timberline
    // hillslopes below the bedrock threshold never leak alpine gravel rims.
    private static readonly Fraction SubTimberlineTalusOnsetSlopePct = Fraction.Of(78.5);

    // Climatic timberline [D]: the model's own GDD5 ~ 240 C-d krummholz limit (EcoClimatePhysics.ComputeAnnualSummary)
    // falls at ~3,450 m on flat ground; Front Range timberline 3,350-3,550 m (Arno & Hammerly 1984; Korner 2012).
    // Coupled invariant in TerrainWorldTests keeps this in step with the ecohydrology treeline.
    internal static readonly Meter TimberlineAslMeters = Meter.Create(3450.0);
    private static readonly Meter TalusBlendBelowTimberlineMeters = Meter.Create(100.0);
    private static readonly Meter TalusBlendAboveTimberlineMeters = Meter.Create(150.0);
    private static readonly Meter FellfieldBlendAboveTimberlineMeters = Meter.Create(300.0);

    // Hillslope soil retention (Roering et al. 1999 critical slope tan 38 deg = 0.78; Carson & Kirkby 1972):
    // regolith fades to a rock-pocket skin between tan 30 deg and tan 40 deg; bedrock is exposed once the fade >= 0.85.
    private static readonly Fraction HillslopeRetentionSlopeLowFrac = Fraction.Of(0.58);
    private static readonly Fraction HillslopeRetentionSlopeHighFrac = Fraction.Of(0.85);
    internal static readonly Fraction BedrockExposureFadeThreshold = Fraction.Of(0.85);
    private static readonly Meter RockPocketRegolithMeters = Meter.Create(0.06);
    private static readonly Fraction FracturedFaceCoarseSlopePct = Fraction.Of(52.0);
    private static readonly Fraction FracturedFaceLocalSlopePct = Fraction.Of(100.0);
    private static readonly Fraction SaturatedBankWetnessFrac = Fraction.Of(0.60);
    private static readonly Fraction DirtPatchBaseMoisture = Fraction.Of(0.40);
    private static readonly Fraction DirtPatchSteepBonus = Fraction.Of(0.06);
    private static readonly Fraction DirtPatchFellfieldBonus = Fraction.Of(0.10);
    private static readonly Fraction DirtPatchSteepLowSlopePct = Fraction.Of(14.0);
    private static readonly Fraction DirtPatchSteepHighSlopePct = Fraction.Of(58.0);
    private static readonly Meter SnowLineBaseAslMeters = Meter.Create(3820.0);
    private static readonly Meter SnowLineNorthDropAslMeters = Meter.Create(120.0);
    private static readonly Meter SnowLineNoiseAmpMeters = Meter.Create(50.0);
    private static readonly Fraction HalfFrac = Fraction.Of(0.5);
    private static readonly Fraction TwoFrac = Fraction.Of(2.0);
    private static readonly Fraction PercentScale = Fraction.Of(100.0);
    private static readonly Meter MinPossibleSnowLineAslMeters =
        SnowLineBaseAslMeters - SnowLineNorthDropAslMeters - SnowLineNoiseAmpMeters * HalfFrac;
    private static readonly Meter GradientCoarseStepMeters = Meter.Create(4.0);
    private static readonly Meter GradientFineStepMeters = Meter.Create(1.5);
    private static readonly Meter GradeSampleStepMeters = Meter.Create(1.0);
    private static readonly Fraction MaxReportedGradePct = Fraction.Of(100.0);

    private static readonly Fraction MinSlopeForAspect = Fraction.Of(0.02);
    private static readonly Fraction MinSlopeForCompassAspect = Fraction.Of(0.05);
    private static readonly Fraction TinyVectorLength = Fraction.Of(1e-6);
    private static readonly Meter MaxLocalElevationMeters = Meter.Create(1e9);

    private static readonly Fraction TrailNoiseFreqPerMeter = Fraction.Of(0.0035);
    private static readonly Fraction TrailNoiseOffsetX = Fraction.Of(2.4);
    private static readonly Fraction TrailNoiseOffsetZ = Fraction.Of(6.1);
    private static readonly Fraction TrailCorridorHalfBand = Fraction.Of(0.0024);
    private static readonly Fraction SnowLineNoiseFreqPerMeter = Fraction.Of(0.010);
    private static readonly Fraction MoistureNoiseFreqPerMeter = Fraction.Of(0.016);
    private static readonly Fraction FbmOctaveScale = Fraction.Of(2.03);
    private static readonly Fraction FbmWeightPrimary = Fraction.Of(2.0 / 3.0);
    private static readonly Fraction FbmWeightSecondary = Fraction.Of(1.0 / 3.0);

    private static readonly Meter WindExposureLowAslMeters = Meter.Create(2900.0);
    private static readonly Meter WindExposureHighAslMeters = Meter.Create(3600.0);
    private static readonly SpeedMps ValleyMeanWindMps = SpeedMps.Mps(3.0);
    private static readonly SpeedMps AlpineMeanWindMps = SpeedMps.Mps(10.8);
    private static readonly SpeedMps ValleyGustWindMps = SpeedMps.Mps(15.5);
    private static readonly SpeedMps AlpineGustWindMps = SpeedMps.Mps(34.0);

    private static readonly WorldSeconds SecondsPerDay = WorldSeconds.Seconds(86400.0);

    // [D] Eight perimeter probes resolve the small root zone independently of
    // mean reach width. Test the center too, including bars between two channels.
    private static readonly Fraction DiagonalRootOffset = Fraction.One / Fraction.Of(2).Sqrt();
    private static readonly Meter RootWaterThresholdMeters = Meter.Create(0.005);

    /// <summary>World seed governing all geological noise and surface patterns.</summary>
    public int Seed { get; }

    /// <summary>Canonical 64-bit unsigned world seed shared across hydrology, weather, and ecohydrology.</summary>
    public ulong WorldSeed => unchecked((ulong)(uint)Seed);

    private readonly EcoWindClimate _windClimate;
    private readonly FarCanopyEstimator _farCanopy;

    /// <summary>Reference sea-level datum (m ASL) corresponding to local ground Y = 0 m.</summary>
    public Meter ValleyDatumAslMeters { get; }

    /// <summary>Infinite-world Delaunay/Voronoi 1:1 Colorado Rockies Stage A terrain engine.</summary>
    public VoronoiRockiesTerrain VoronoiTerrain { get; }

    /// <summary>Front Range structural geology, regolith thickness, and buried lag-boulder catalog.</summary>
    public RockiesGeologyField Geology { get; }

    /// <summary>Continuous 2 m Stage B two-layer (regolith + bedrock) fluvial erosion-to-equilibrium solver.</summary>
    public StageBCoverageManager StageBCoverage { get; }

    /// <summary>Sparse active-block 2D shallow-water solver coupled to the live watershed for local obstacles and bed edits.</summary>
    public DynamicWaterField DynamicWater { get; }

    /// <summary>Shared Front Range weather model (attached by <see cref="TerrainWorld"/> / <see cref="DynamicWater"/> or lazily created from <see cref="Seed"/>).</summary>
    public RockiesWeatherModel Weather
    {
        get
        {
            RockiesWeatherModel? weather = Volatile.Read(ref _attachedWeather);
            if (weather is not null)
                return weather;
            lock (_couplingLock)
            {
                weather = Volatile.Read(ref _attachedWeather);
                if (weather is null)
                {
                    weather = new RockiesWeatherModel(Seed);
                    Volatile.Write(ref _attachedWeather, weather);
                }
                return weather;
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
            EcohydrologyField? eco = TryGetOrCreateEcohydrologyIfNotDisposed();
            if (eco is null)
                throw new ObjectDisposedException(nameof(TerrainField));
            return eco;
        }
    }

    private EcohydrologyField? TryGetOrCreateEcohydrologyIfNotDisposed()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return null;
        EcohydrologyField? eco = Volatile.Read(ref _ecohydrology);
        if (eco is not null)
            return eco;
        lock (_couplingLock)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return null;
            eco = Volatile.Read(ref _ecohydrology);
            if (eco is null)
            {
                RockiesWeatherModel weather = Volatile.Read(ref _attachedWeather) ?? CreateDefaultWeatherLocked();
                (WorldTimeSeconds waterYearStart, EcoMetTickSampler metSampler, EcoConvectiveLightningProvider convectiveProvider) =
                    CreateEcoWeatherAnchor(weather);
                eco = new EcohydrologyField(
                    WorldSeed,
                    SampleEcoSiteCondition,
                    waterYearStartWorldTime: waterYearStart,
                    metSampler: metSampler,
                    stemPlacementFilter: IsEcoStemSiteClear,
                    convectiveLightningProvider: convectiveProvider)
                    { WindClimate = _windClimate, HistoricalWindow = _ecoWindow };
                if (Volatile.Read(ref _hydrologyAttachment).Source is { } unified)
                    BindUnified2mProvidersToEcohydrology(eco, unified);
                Volatile.Write(ref _ecohydrology, eco);
            }
            return eco;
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
    public IUnified2mHydrologySource? Unified2mHydrology => Volatile.Read(ref _hydrologyAttachment).Source;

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
            HydrologyAttachment previous = Volatile.Read(ref _hydrologyAttachment);
            int previousPublished = previous.Source?.PublicationRevision ?? 0;
            int previousTotal = unchecked(previous.BaseRevision + previousPublished);
            int observed = Volatile.Read(ref _maxObservedHydrologyRevision);
            int highWater = previousTotal > observed ? previousTotal : observed;
            int nextBase = unchecked(highWater + 1);
            AdvanceMaxObservedHydrologyRevision(nextBase);
            Volatile.Write(ref _hydrologyAttachment, new HydrologyAttachment(source, nextBase));
            if (Volatile.Read(ref _ecohydrology) is { } eco)
                BindUnified2mProvidersToEcohydrology(eco, source);
        }
    }

    private void BumpUnified2mHydrologyRevision()
    {
        lock (_couplingLock)
        {
            HydrologyAttachment current = Volatile.Read(ref _hydrologyAttachment);
            int published = current.Source?.PublicationRevision ?? 0;
            int currentTotal = unchecked(current.BaseRevision + published);
            int observed = Volatile.Read(ref _maxObservedHydrologyRevision);
            int nextTotal = unchecked((currentTotal > observed ? currentTotal : observed) + 1);
            int nextBase = unchecked(nextTotal - published);
            AdvanceMaxObservedHydrologyRevision(nextTotal);
            Volatile.Write(ref _hydrologyAttachment, new HydrologyAttachment(current.Source, nextBase));
        }
    }

    private int AdvanceMaxObservedHydrologyRevision(int candidate)
    {
        while (true)
        {
            int observed = Volatile.Read(ref _maxObservedHydrologyRevision);
            if (candidate <= observed)
                return observed;
            if (Interlocked.CompareExchange(ref _maxObservedHydrologyRevision, candidate, observed) == observed)
                return candidate;
        }
    }

    /// <summary>Attaches or detaches a GPU compute backend for continuous 2 m Stage B sub-basin landscape evolution.</summary>
    public void AttachStageBCompute(IStageBSubBasinCompute? compute)
        => StageBCoverage.AttachGpuCompute(compute);

    /// <summary>Pre-warms Stage A L9 (39,366 m) Voronoi sectors centered on (<paramref name="xMeters"/>, <paramref name="zMeters"/>).</summary>
    public void EnsureStageAL9CoverageAround(Meter xMeters, Meter zMeters)
        => VoronoiTerrain.EnsureL9CoverageAround(xMeters, zMeters);

    /// <summary>Non-blocking FIFO enqueue of Stage A L9 (39,366 m) coverage centered on (<paramref name="xMeters"/>, <paramref name="zMeters"/>).</summary>
    public void EnqueueStageAL9CoverageAround(Meter xMeters, Meter zMeters)
        => VoronoiTerrain.EnqueueL9CoverageAround(xMeters, zMeters);

    /// <summary>
    /// When true, every Stage B sub-basin committed into uniform L3 containers
    /// prepares 300 years of forest history on its public L3 pages in the requested neighborhood.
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
        StageBCoverageStatus status = StageBCoverage.EnsureActiveSubBasinAround(xMeters, zMeters);
        if (SpinUpEcohydrologyOnStageBCommit && waitForEcohydrologyIdle)
            WaitForEcohydrologyWorkerIdle();
        return status;
    }

    /// <summary>
    /// Solve every independent watershed in the point's fixed L7 sector.
    /// </summary>
    public StageBCoverageStatus EnsureStageBL7CoverageAround(
        Meter xMeters,
        Meter zMeters,
        Action<int, int>? progressCallback = null)
    {
        UpdateEcoSpinUpFocus(xMeters, zMeters);
        StageBCoverageStatus status = StageBCoverage.EnsureL7CoverageAround(xMeters, zMeters, progressCallback);
        if (SpinUpEcohydrologyOnStageBCommit)
            WaitForEcohydrologyWorkerIdle();
        return status;
    }

    /// <summary>
    /// Queue the point's watershed and advance coverage of its fixed L7 sector.
    /// </summary>
    public void EnqueueStageBL7CoverageAround(Meter xMeters, Meter zMeters)
    {
        UpdateEcoSpinUpFocus(xMeters, zMeters);
        StageBCoverage.EnqueueL7CoverageAround(xMeters, zMeters);
    }

    /// <summary>Advances Stage B L7 coverage around (<paramref name="xMeters"/>, <paramref name="zMeters"/>).</summary>
    public StageBCoverageStatus StepLazyStageBL7(Meter xMeters, Meter zMeters, int maxSubBasinsPerCall = 1)
    {
        UpdateEcoSpinUpFocus(xMeters, zMeters);
        return StageBCoverage.StepLazyL7Expansion(xMeters, zMeters, maxSubBasinsPerCall);
    }

    private readonly EcoBaselineWindow _ecoWindow = new();

    private void UpdateEcoSpinUpFocus(Meter xMeters, Meter zMeters)
        => _ecoWindow.Focus(WorldGrid.WorldToCoordLong(WorldGridLevel.L7, xMeters),
            WorldGrid.WorldToCoordLong(WorldGridLevel.L7, zMeters));

    /// <summary>Request progressive terrain and forest preparation across the surrounding nine L7 sectors.</summary>
    public void EnqueueStageBNeighborhoodAround(Meter xMeters, Meter zMeters)
    {
        UpdateEcoSpinUpFocus(xMeters, zMeters);
        StageBCoverage.QueueNeighborhoodCoverage(xMeters, zMeters);
    }

    private void OnStageBSubBasinCommitted(UnifiedSubBasinDescriptor basin)
    {
        if (!SpinUpEcohydrologyOnStageBCommit || Volatile.Read(ref _disposed) != 0)
            return;
        EcohydrologyField? eco = TryGetOrCreateEcohydrologyIfNotDisposed();
        if (eco is not null && Volatile.Read(ref _disposed) == 0)
            _ecoWindow.Request(eco, basin);
    }

    private void WaitForEcohydrologyWorkerIdle() => _ecoWindow.WaitForIdle();

    /// <summary>Temporary bytes occupied by complete historical population records.</summary>
    public long ForestBaselineBytes => _ecoWindow.StoredBytes;
    public Exception? ForestPreparationFailure => _ecoWindow.Failure;

    /// <summary>Cleanly stops and joins all TerrainField background worker threads (StageB-L7, Ecohydrology-L7, StageA-L9).</summary>
    public void ShutdownBackgroundWorkers()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        StageBCoverage.SubBasinCommitted -= OnStageBSubBasinCommitted;
        StageBCoverage.ResidentNeighborhoodBasinEntered -= OnStageBSubBasinCommitted;

        if (_ownsSharedStaticTerrain)
            StageBCoverage.Dispose();

        _ecoWindow.Dispose();

        EcohydrologyField? eco;
        lock (_couplingLock)
        {
            eco = _ecohydrology;
            _ecohydrology = null;
        }
        eco?.Dispose();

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
            eco.SetClimateSummary2mProvider(SampleUnified2mClimateSummaryOrDefault, source);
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
    public int Unified2mHydrologyRevision
    {
        get
        {
            HydrologyAttachment attachment = Volatile.Read(ref _hydrologyAttachment);
            int candidate = unchecked(attachment.BaseRevision + (attachment.Source?.PublicationRevision ?? 0));
            return AdvanceMaxObservedHydrologyRevision(candidate);
        }
    }

    /// <summary>Monotonic revision incremented whenever 2 m hydrology attachments/deltas or dynamic water surface state changes.</summary>
    public int WaterStageRevision => DynamicWater.SurfaceStateRevision;

    /// <summary>Monotonic revision incremented whenever any L3 (54 m) ecohydrology cell adds, recruits, or fells features.</summary>
    public int CellFeatureRevision => Volatile.Read(ref _ecohydrology)?.GlobalCellFeatureRevision ?? 0;

    private sealed class HydrologyAttachment
    {
        public readonly IUnified2mHydrologySource? Source;
        public readonly int BaseRevision;

        public HydrologyAttachment(IUnified2mHydrologySource? source, int baseRevision)
        {
            Source = source;
            BaseRevision = baseRevision;
        }
    }

    private readonly object _couplingLock = new();
    private RockiesWeatherModel? _attachedWeather;
    private EcohydrologyField? _ecohydrology;
    private HydrologyAttachment _hydrologyAttachment = new(null, 0);
    private int _maxObservedHydrologyRevision;
    private int _weatherResetRevision = -1;
    private RockiesWeatherModel? _baselineAutoSourceWeather;
    private RockiesWeatherModel? _baselineAutoWeather;
    private int _baselineAutoResetRevision = -1;
    private int _disposed;

    private readonly int _seedMoisture;
    private readonly int _seedTrail;
    private readonly bool _ownsSharedStaticTerrain;
    private readonly Meter _minSeaLevelLocalMeters;

    public TerrainField(int seed = 20260412)
    {
        Seed = seed;
        _windClimate = new EcoWindClimate(GetOrCreateBaselineAutoWeather);
        _farCanopy = new FarCanopyEstimator(this);
        _ownsSharedStaticTerrain = true;
        VoronoiTerrain = new VoronoiRockiesTerrain(seed, VoronoiRockiesTerrain.DefaultValleyDatumAslMeters);
        ValleyDatumAslMeters = VoronoiTerrain.ValleyDatumAslMeters;
        _minSeaLevelLocalMeters = -ValleyDatumAslMeters;
        _seedMoisture = MixSeed(seed, 173);
        _seedTrail = MixSeed(seed, 211);
        // Anchor geology strictly to carved Stage B static bed, excluding live GPU bedload and player bed edits.
        Geology = new RockiesGeologyField(
            seed,
            SampleStaticGeologicalElevationMeters,
            valleyDatumAslMeters: ValleyDatumAslMeters);
        StageBCoverage = new StageBCoverageManager(VoronoiTerrain, Geology, ValleyDatumAslMeters);
        StageBCoverage.SubBasinCommitted += OnStageBSubBasinCommitted;
        StageBCoverage.ResidentNeighborhoodBasinEntered += OnStageBSubBasinCommitted;
        DynamicWater = new DynamicWaterField(this, Geology);
    }

    internal TerrainField(TerrainField sharedStaticTemplate)
    {
        if (sharedStaticTemplate is null) throw new ArgumentNullException(nameof(sharedStaticTemplate));
        Seed = sharedStaticTemplate.Seed;
        _windClimate = new EcoWindClimate(GetOrCreateBaselineAutoWeather);
        _farCanopy = new FarCanopyEstimator(this);
        _ownsSharedStaticTerrain = false;
        VoronoiTerrain = sharedStaticTemplate.VoronoiTerrain;
        ValleyDatumAslMeters = sharedStaticTemplate.ValleyDatumAslMeters;
        _minSeaLevelLocalMeters = sharedStaticTemplate._minSeaLevelLocalMeters;
        _seedMoisture = sharedStaticTemplate._seedMoisture;
        _seedTrail = sharedStaticTemplate._seedTrail;
        Geology = sharedStaticTemplate.Geology;
        StageBCoverage = sharedStaticTemplate.StageBCoverage;
        StageBCoverage.SubBasinCommitted += OnStageBSubBasinCommitted;
        StageBCoverage.ResidentNeighborhoodBasinEntered += OnStageBSubBasinCommitted;
        DynamicWater = new DynamicWaterField(this, Geology);
    }

    /// <summary>Elevation-driven mean and gust wind exposure profile for Colorado Front Range site conditions.</summary>
    internal static (SpeedMps MeanWindMps, SpeedMps GustWindMps) ComputeElevationWindExposure(Meter elevationAslMeters)
    {
        Fraction elevationWindFrac = ModelMath.SmoothStep(WindExposureLowAslMeters, WindExposureHighAslMeters, elevationAslMeters);
        SpeedMps meanWind = SpeedMps.Mps(ModelMath.Lerp(ValleyMeanWindMps.Mps(), AlpineMeanWindMps.Mps(), elevationWindFrac));
        SpeedMps gustWind = SpeedMps.Mps(ModelMath.Lerp(ValleyGustWindMps.Mps(), AlpineGustWindMps.Mps(), elevationWindFrac));
        return (meanWind, gustWind);
    }

    /// <summary>Ground height above datum at horizontal coordinates (X, Z), including carved stream channels.</summary>
    public Meter ElevationAt(Meter xMeters, Meter zMeters) => SampleHeight(xMeters, zMeters);

    /// <summary>Uncarved Stage A geological elevation before Stage B 2 m fluvial channel carving.</summary>
    public Meter RawElevationAt(Meter xMeters, Meter zMeters) => SampleRawHeight(xMeters, zMeters);

    /// <summary>
    /// Fast macro-horizon Stage A elevation without invoking fine 2 m <see cref="StageBCoverage"/>
    /// sub-basin solves; intended for distant far-horizon meshes (0.3–3.8 km) and far impostor placement.
    /// </summary>
    public Meter SampleMacroElevationMeters(Meter xMeters, Meter zMeters)
        => RawElevationAt(xMeters, zMeters);

    /// <summary>
    /// Strictly non-solving outer horizon elevation query: uses frozen Stage A L2 pages within
    /// covered L9 terrain and pure O(1) tectonic relief beyond L9 (never queues strip solves).
    /// </summary>
    public Meter SampleHorizonElevationMeters(Meter xMeters, Meter zMeters)
        => ClampLocalElevation(VoronoiTerrain.SampleHorizonElevationLocalMeters(xMeters, zMeters));

    /// <summary>
    /// Strictly non-solving outer horizon surface classification using
    /// <see cref="SampleHorizonElevationMeters"/> gradients.
    /// </summary>
    public string SampleHorizonSurfaceAt(Meter xMeters, Meter zMeters, Meter? gradientStepMeters = null)
    {
        Meter elevationMeters = SampleHorizonElevationMeters(xMeters, zMeters);
        Meter stepMeters = gradientStepMeters ?? GradientCoarseStepMeters;
        Meter twoStepMeters = stepMeters * TwoFrac;
        Fraction dhdx = (SampleHorizonElevationMeters(xMeters + stepMeters, zMeters)
            - SampleHorizonElevationMeters(xMeters - stepMeters, zMeters)) / twoStepMeters;
        Fraction dhdz = (SampleHorizonElevationMeters(xMeters, zMeters + stepMeters)
            - SampleHorizonElevationMeters(xMeters, zMeters - stepMeters)) / twoStepMeters;
        Fraction slope = (dhdx * dhdx + dhdz * dhdz).Sqrt();
        Fraction slopePct = slope * PercentScale;
        Fraction northFacing = slope > MinSlopeForAspect ? dhdz / slope : Fraction.Zero;
        Meter effectiveAslMeters = Geology.SampleEffectiveAslMeters(elevationMeters);
        return ClassifySurface(
            xMeters, zMeters, effectiveAslMeters,
            slopePct, slopePct, slopePct, northFacing,
            allowRoad: false, precomputedTrailCandidate: false);
    }

    /// <summary>
    /// Fast macro-horizon surface classification using Stage A elevation and raw gradients
    /// (zero <see cref="StageBCoverage"/> sub-basin solves).
    /// </summary>
    public string SampleMacroSurfaceAt(Meter xMeters, Meter zMeters)
    {
        Meter elevationMeters = SampleMacroElevationMeters(xMeters, zMeters);
        (Fraction dhdx, Fraction dhdz) = SampleRawGradient(xMeters, zMeters, GradientCoarseStepMeters);
        Fraction slope = (dhdx * dhdx + dhdz * dhdz).Sqrt();
        Fraction slopePct = slope * PercentScale;
        Fraction northFacing = slope > MinSlopeForAspect ? dhdz / slope : Fraction.Zero;
        Meter effectiveAslMeters = Geology.SampleEffectiveAslMeters(elevationMeters);
        return ClassifySurface(
            xMeters, zMeters, effectiveAslMeters,
            slopePct, slopePct, slopePct, northFacing,
            allowRoad: false, precomputedTrailCandidate: false);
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
        if (StageBCoverage.TrySampleSolvedAt(
                xMeters, zMeters, includeGeology: false, out LocalFluvialSample solved))
        {
            SampleWatershedCellCore(xMeters, zMeters, in solved, out elevationMeters, out staticWater);
            return;
        }

        Meter bedMeters = RawElevationAt(xMeters, zMeters);
        if (DynamicWater.HasBedEdits)
            bedMeters = ClampLocalElevation(bedMeters + DynamicWater.SampleBedDeltaMeters(xMeters, zMeters));
        elevationMeters = bedMeters;
        staticWater = WaterSample.Dry(bedMeters);
    }

    /// <summary>
    /// Single-pass effective bed elevation (including persisted dynamic bed edits) and authoritative
    /// watershed sample for terrain and watershed water-surface meshes.
    /// </summary>
    public void SampleElevationAndWatershedWater(
        Meter xMeters,
        Meter zMeters,
        out Meter elevationMeters,
        out WaterSample staticWater)
        => SampleWatershedCell(xMeters, zMeters, out elevationMeters, out staticWater);

    /// <summary>
    /// Classifies ground surface from pre-sampled height, water sample, and precomputed height-grid slopes
    /// (zero redundant <see cref="StageBCoverage"/> gradient evaluations per cell vertex).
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
        Fraction slope = (coarseDhDx * coarseDhDx + coarseDhDz * coarseDhDz).Sqrt();
        if (water.IsSubmerged || water.WetnessFrac >= SaturatedBankWetnessFrac)
            return ClassifySaturatedGround(xMeters, zMeters, in water, precomputedCoarseSlopeFrac: slope);

        Fraction slopePct = slope * PercentScale;
        Fraction northFacing = slope > MinSlopeForAspect ? coarseDhDz / slope : Fraction.Zero;
        Meter effectiveAslMeters = Geology.SampleEffectiveAslMeters(heightMeters);
        return ClassifySurface(
            xMeters, zMeters, effectiveAslMeters,
            slopePct, fineSlopePct, oneMeterSlopePct, northFacing,
            allowRoad: true, precomputedTrailCandidate: null);
    }

    /// <summary>Hydrologic water sample (tarn, lake, rill, creek, river, depth, velocity, wetness) at (X, Z).</summary>
    public WaterSample WaterAt(Meter xMeters, Meter zMeters)
        => DynamicWater.SampleNaturalPointWater(xMeters, zMeters);

    /// <summary>
    /// Carved Stage B geological elevation strictly excluding live GPU bedload (<see cref="NaturalBedChange"/>)
    /// and <see cref="DynamicWater"/> player edits, used as the baseline sampler for <see cref="RockiesGeologyField"/>.
    /// </summary>
    private Meter SampleStaticGeologicalElevationMeters(Meter xMeters, Meter zMeters)
    {
        if (StageBCoverage is null)
            throw new InvalidOperationException("StageBCoverage is not initialized yet.");
        return StageBCoverage.SampleElevationLocalMeters(xMeters, zMeters);
    }

    private Meter ClampLocalElevation(Meter elevationMeters)
        => elevationMeters.LimitTo(_minSeaLevelLocalMeters, MaxLocalElevationMeters);
}
